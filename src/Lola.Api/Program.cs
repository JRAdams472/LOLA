using System.Net;
using System.Reflection;
using System.Threading.RateLimiting;
using HotChocolate.AspNetCore;
using Lola.Api.Admin;
using Lola.Api.Applications;
using Lola.Api.Identity;
using Lola.Api.Invites;
using Lola.Api.Middleware;
using Lola.Api.Tasks;
using Lola.Api.Observability;
using Lola.Application.Identity;
using Lola.Application.Security;
using Lola.Application.Tenancy;
using Lola.ControlPlane;
using Lola.ControlPlane.OpenIddict;
using Lola.DataPlane;
using Lola.Infrastructure;
using Lola.Infrastructure.Identity;
using Lola.Infrastructure.OpenBao;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.OpenApi;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Enrichers.Sensitive;
using Wolverine;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, lc) =>
{
    lc.ReadFrom.Configuration(ctx.Configuration)
        .Enrich.FromLogContext()
        .Enrich.WithSensitiveDataMasking(o => o.MaskingOperators = Logging.MaskingOperators)
        .WriteTo.Console();
    var seqUrl = ctx.Configuration["SEQ_URL"];
    if (!string.IsNullOrWhiteSpace(seqUrl)) lc.WriteTo.Seq(seqUrl);
});

// MPE-277 (security-remediation phase 8): fail-closed production
// profile — every unsafe Production configuration throws here, before
// a single service registers or a protected request can be served.
// No-op outside Production; Development/CI stay usable untouched.
Lola.Api.Hosting.ProductionProfile.Validate(
    builder.Configuration, builder.Environment);

// The lola.auth login cookie is sealed by Data Protection — persist
// the keyring to a mounted dir or every restart silently invalidates
// sessions. Required in Production (validated above).
var dpKeyDir = builder.Configuration["DP_KEY_DIR"];
if (!string.IsNullOrWhiteSpace(dpKeyDir))
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dpKeyDir));

// Forwarded headers are trusted ONLY from explicitly configured
// proxies (TRUSTED_PROXIES — IP/CIDR, strictly validated in
// Production). Unset → the middleware never runs and X-Forwarded-* is
// ignored: spoofed values can't rotate the rate-limit IP partition or
// forge the scheme OIDC transport checks see.
var trustedProxies = builder.Configuration["TRUSTED_PROXIES"];
if (!string.IsNullOrWhiteSpace(trustedProxies))
    builder.Services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor
            | ForwardedHeaders.XForwardedProto;
        foreach (var entry in trustedProxies.Split(',',
                     StringSplitOptions.RemoveEmptyEntries
                     | StringSplitOptions.TrimEntries))
        {
            var slash = entry.IndexOf('/');
            if (slash >= 0
                && IPAddress.TryParse(entry[..slash], out var net)
                && int.TryParse(entry[(slash + 1)..], out var bits))
                o.KnownIPNetworks.Add(new System.Net.IPNetwork(net, bits));
            else if (IPAddress.TryParse(entry, out var proxy))
                o.KnownProxies.Add(proxy);
        }
    });

var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService(builder.Configuration["OTEL_SERVICE_NAME"] ?? "lola"))
    .WithTracing(t =>
    {
        t.AddAspNetCoreInstrumentation(o =>
            // url.query can carry credentials (the vault capability's
            // sig) — strip it from every server span so no credential
            // ever reaches a trace backend.
            o.EnrichWithHttpRequest = (activity, _) =>
                activity.SetTag("url.query", null));
        // Exporter-free when the endpoint is unset — local runs emit nothing.
        if (!string.IsNullOrWhiteSpace(otlpEndpoint)) t.AddOtlpExporter();
    });

builder.Host.UseWolverine(opts =>
{
    opts.Discovery.IncludeAssembly(typeof(Lola.Application.Messaging.PingQuery).Assembly);
    opts.Policies.AddMiddleware<Lola.Application.Behaviors.LogExecution>();
    // Typed HttpClient registrations are opaque lambda factories to
    // codegen — the documented escape hatch (Refit/EF-style services)
    // routes just these through the locator while every other
    // dependency stays constructor-inlined. Without this, handlers
    // injecting the live adapters 500 under DOC_ADAPTER=isppr /
    // PRICING_ADAPTER=mpex / FEE_ADAPTER=zara.
    opts.CodeGeneration
        .AlwaysUseServiceLocationFor<Lola.Application.Documents.IDocumentService>();
    opts.CodeGeneration
        .AlwaysUseServiceLocationFor<Lola.Application.Pricing.IPricingService>();
    opts.CodeGeneration
        .AlwaysUseServiceLocationFor<Lola.Application.Fees.IFeeService>();
});

builder.Services.AddOpenApi();
builder.Services
    .AddGraphQLServer()
    .AddQueryType<Lola.Api.GraphQL.Query>()
    .AddMaxExecutionDepthRule(8)
    .AddCostAnalyzer()
    .ModifyCostOptions(o =>
    {
        // ADR-0011: depth 8 + enforced cost complexity limit 300.
        o.EnforceCostLimits = true;
        o.MaxFieldCost = 300;
    })
    .ModifyRequestOptions(o => o.IncludeExceptionDetails = builder.Environment.IsDevelopment());

builder.Services.AddRateLimiter(options =>
{
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter("global", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 200,
            Window = TimeSpan.FromMinutes(1)
        }));
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Credential-bearing endpoints get a strict per-IP partition —
    // token grant + invite accept + login are the brute-force surface
    // (MPE-87/MPE-88). The path joins the key so each endpoint gets its
    // own budget: a burst of logins can't starve token grants.
    options.AddPolicy("auth-tight", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            $"{ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"}|{ctx.Request.Path}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1)
            }));
    // Intake surface (MPE-114) — per-tenant+actor budget so one
    // misbehaving token can't draft-spam a tenant file or starve the
    // tenant's other actors. Generous for PATCH-heavy intake traffic.
    // Vendor webhook ingress (MPE-228) — per-IP+path budget;
    // signature verification rejects junk fast, this just bounds
    // the pre-auth spend.
    options.AddPolicy("vendor-webhook", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            $"{ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"}|{ctx.Request.Path}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.AddPolicy("intake", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            $"{ctx.Request.RouteValues["id"]}|{ctx.User.FindFirst("sub")?.Value ?? "anon"}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1)
            }));
});

var corsOrigin = builder.Configuration["CORS_ORIGIN"];
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (!string.IsNullOrWhiteSpace(corsOrigin))
        p.WithOrigins(corsOrigin).WithMethods("GET", "POST").WithHeaders("content-type", "authorization");
}));

// Resolved lazily so test/config overrides (merged during Build) apply.
// The file key unwraps at first resolve (Migrate() at startup) — a
// wrapped blob + OpenBao outage fails the open, fail-closed (MPE-276).
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var keyHex = ControlPlaneKeyResolver.Resolve(config,
        sp.GetService<OpenBaoTransitClient>(),
        builder.Environment.IsProduction());
    return new ControlPlaneDb(
        ControlPlaneDb.ResolvePath(config["CONTROL_DB_PATH"]), keyHex);
});

builder.Services.AddLolaCrypto(builder.Configuration);
builder.Services.AddSingleton<ITenantRegistry, TenantRegistry>();
builder.Services.AddSingleton<IUserDirectory, UserDirectory>();
builder.Services.AddSingleton<BffSessionStore>();
builder.Services.AddHttpClient(BffSessionEndpoints.TokenClient);
builder.Services.AddSingleton<IGroupDirectory, GroupDirectory>();
builder.Services.AddSingleton<IInviteDirectory, InviteDirectory>();
builder.Services.AddSingleton<IInviteAcceptance, InviteAcceptance>();
builder.Services.AddSingleton<IInviteDelivery, DevInviteDelivery>();
builder.Services.AddSingleton<IServiceClientProvisioner, TenantServiceClientProvisioner>();
builder.Services.AddSingleton<IRoleVisibilityMap, RoleVisibilityMap>();
builder.Services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
builder.Services.AddSingleton<IMigrationTracker, TenantMigrationTracker>();
builder.Services.AddSingleton<ITenantMigrationRunner, TenantMigrationRunner>();
builder.Services.AddSingleton<ITenantBackup>(sp => new TenantBackupService(
    sp.GetRequiredService<IFieldCipher>(),
    builder.Configuration["TENANT_BACKUP_DIR"] ?? "data/backups"));
builder.Services.AddSingleton<IControlPlaneResiduals, ControlPlaneResiduals>();
builder.Services.AddSingleton<ITenantEraser>(sp => new TenantErasureService(
    sp.GetRequiredService<ITenantKeyManager>(),
    sp.GetRequiredService<ITenantRegistry>(),
    sp.GetRequiredService<IControlPlaneResiduals>(),
    builder.Configuration["TENANT_BACKUP_DIR"] ?? "data/backups"));

// Identity — OpenIddict (ADR-0005): cookie login + OIDC server issuing
// opaque access tokens + signed id_tokens; the api validates its own
// tokens via UseLocalServer. Stores are the custom Dapper impls.
builder.Services.AddAuthorization(LolaPolicies.Register);

// OIDC key material (MPE-277): Production takes only protected sources
// via OidcKeyMaterial — mounted PEM/RSAParameters files or
// vault:-wrapped transit blobs — never the dev auto-create path. Dev
// keeps DevSigningKey unless protected keys are explicitly configured
// (so the production shape is exercisable locally).
Microsoft.IdentityModel.Tokens.RsaSecurityKey oidcSigningKey,
    oidcEncryptionKey;
if (builder.Environment.IsProduction()
    || (Lola.Api.Identity.OidcKeyMaterial.Configured(
            builder.Configuration, "OIDC_SIGNING_KEY")
        && Lola.Api.Identity.OidcKeyMaterial.Configured(
            builder.Configuration, "OIDC_ENCRYPTION_KEY")))
{
    // Ad-hoc transit client for vault:-wrapped key material — the DI
    // client isn't available this early in registration.
    OpenBaoTransitClient? oidcTransit = null;
    OpenBaoTransitClient Transit() => oidcTransit ??=
        new OpenBaoTransitClient(new HttpClient(),
            Microsoft.Extensions.Options.Options.Create(
                new Lola.Infrastructure.OpenBao.OpenBaoOptions
                {
                    Address = builder.Configuration["OPENBAO_ADDR"],
                    Token = builder.Configuration["OPENBAO_TOKEN"],
                    TokenFile = builder.Configuration["OPENBAO_TOKEN_FILE"],
                }));
    oidcSigningKey = Lola.Api.Identity.OidcKeyMaterial.Resolve(
        builder.Configuration, Transit(), "OIDC_SIGNING_KEY");
    oidcEncryptionKey = Lola.Api.Identity.OidcKeyMaterial.Resolve(
        builder.Configuration, Transit(), "OIDC_ENCRYPTION_KEY");
}
else
{
    oidcSigningKey = Lola.Api.Identity.DevSigningKey.LoadOrCreate(
        builder.Configuration["OIDC_SIGNING_KEY_PATH"]
            ?? "data/oidc/signing.json");
    oidcEncryptionKey = Lola.Api.Identity.DevSigningKey.LoadOrCreate(
        builder.Configuration["OIDC_ENCRYPTION_KEY_PATH"]
            ?? "data/oidc/encryption.json",
        "lola-dev-encryption");
}

builder.Services.AddAuthentication(
        OpenIddict.Validation.AspNetCore.OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)
    .AddCookie(ConnectEndpoints.LoginScheme, o =>
    {
        o.Cookie.Name = "lola.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        // The session cookie must never ride plain HTTP outside dev —
        // edge TLS (invariant 5) makes Always safe in deployed envs.
        o.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        o.SlidingExpiration = true;
    });
builder.Services.AddOpenIddict()
    .AddCore(options =>
    {
        options.SetDefaultApplicationEntity<LolaApplication>()
               .SetDefaultAuthorizationEntity<LolaAuthorization>()
               .SetDefaultScopeEntity<LolaScope>()
               .SetDefaultTokenEntity<LolaToken>();
        options.Services.AddScoped<IOpenIddictApplicationStore<LolaApplication>, DapperOpenIddictApplicationStore>();
        options.Services.AddScoped<IOpenIddictAuthorizationStore<LolaAuthorization>, DapperOpenIddictAuthorizationStore>();
        options.Services.AddScoped<IOpenIddictScopeStore<LolaScope>, DapperOpenIddictScopeStore>();
        options.Services.AddScoped<IOpenIddictTokenStore<LolaToken>, DapperOpenIddictTokenStore>();
    })
    .AddServer(options =>
    {
        // Canonical issuer (optional): request-host inference breaks when
        // browsers and server-side callers reach the api on different
        // hostnames (compose: localhost:8200 vs api:8200; prod: external
        // edge host vs internal service name). Unset → inferred, as today.
        if (builder.Configuration["OIDC_ISSUER"] is { Length: > 0 } iss)
            options.SetIssuer(new Uri(iss));
        options.SetAuthorizationEndpointUris("/connect/authorize")
               .SetTokenEndpointUris("/connect/token")
               .SetUserInfoEndpointUris("/connect/userinfo")
               .SetEndSessionEndpointUris("/connect/logout")
               .SetRevocationEndpointUris("/connect/revoke");
        options.RegisterScopes(
            OpenIddictConstants.Scopes.OpenId,
            OpenIddictConstants.Scopes.Profile,
            OpenIddictConstants.Scopes.Email,
            OpenIddictConstants.Scopes.Roles,
            OpenIddictConstants.Scopes.OfflineAccess,
            "lola-api",
            BffSessionEndpoints.Scope);
        options.AllowAuthorizationCodeFlow()
               .RequireProofKeyForCodeExchange()
               .AllowClientCredentialsFlow()
               .AllowRefreshTokenFlow();
        options.SetAccessTokenLifetime(TimeSpan.FromMinutes(30))
               .SetRefreshTokenLifetime(TimeSpan.FromDays(14))
               // Reuse detection is an M3 acceptance criterion — a
               // redeemed refresh token must be rejected immediately.
               // (OpenIddict's 30s default exists to absorb concurrent
               // SPA refresh races; LOLA clients retry instead.)
               .SetRefreshTokenReuseLeeway(TimeSpan.Zero);
        options.UseReferenceAccessTokens()
               .DisableAccessTokenEncryption();
        options.AddSigningKey(oidcSigningKey);
        // Codes and refresh tokens are always encrypted payloads —
        // OpenIddict requires an encryption credential even when
        // access tokens are opaque references. Same source rules as
        // the signing key; a distinct key id from it.
        options.AddEncryptionKey(oidcEncryptionKey);
        options.UseAspNetCore()
               .EnableAuthorizationEndpointPassthrough()
               .EnableTokenEndpointPassthrough()
               .EnableUserInfoEndpointPassthrough()
               .EnableEndSessionEndpointPassthrough()
               // Kestrel sees plain HTTP in dev/tests and behind a
               // TLS-terminating proxy — TLS is enforced at the edge
               // (invariant 5), not in the OIDC handler itself.
               .DisableTransportSecurityRequirement();
    })
    .AddValidation(options =>
    {
        options.UseLocalServer();
        options.UseAspNetCore();
    });
builder.Services.AddHostedService<OidcClientSeeder>();
// Demo-tenant/user bootstrap is dev/e2e only — never registered in
// Production (MPE-277); the profile validator also rejects DEV_SEED_*.
if (!builder.Environment.IsProduction())
    builder.Services.AddHostedService<DevUserSeeder>();
builder.Services.AddSingleton<ITenantDbProvisioner, TenantDbProvisioner>();
builder.Services.AddScoped<TenantConnectionFactory>();
builder.Services.AddScoped<SchemaInfoRepository>();
// Typed (not lambda) interface registrations — Wolverine codegen
// refuses opaque factories (ServiceLocationPolicy) and every handler
// taking the interface would 500 at runtime. The concretes stay
// registered because ApplicationRepository injects the party repo.
builder.Services.AddScoped<ApplicationPartyRepository>();
builder.Services.AddScoped<Lola.Application.Applications.IApplicationPartyRepository,
    ApplicationPartyRepository>();
builder.Services.AddScoped<ApplicationRepository>();
builder.Services.AddScoped<Lola.Application.Applications.IApplicationRepository,
    ApplicationRepository>();
builder.Services.AddScoped<Lola.Application.Applications.IApplicationPartnerRepository,
    ApplicationPartnerRepository>();
builder.Services.AddScoped<Lola.Application.Applications.IWorkflowPipeline,
    Lola.Application.Applications.WorkflowPipeline>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<Lola.Application.Audit.ITenantAuditLog, TenantAuditLog>();
builder.Services.AddSingleton<Lola.Application.Audit.IControlPlaneAuditLog, ControlPlaneAuditLog>();
builder.Services.AddSingleton<Lola.Application.Tasks.ITaskRepository, TaskQueue>();
builder.Services.AddScoped<LoanEventLog>();
builder.Services.AddScoped<Lola.Application.Events.ILoanEventLog,
    LoanEventLog>();
builder.Services.AddScoped<ConditionRepository>();
builder.Services.AddScoped<Lola.Application.Events.IConditionRepository,
    ConditionRepository>();
builder.Services.AddScoped<Lola.Application.Vendors.IVendorFeedbackRepository,
    VendorFeedbackRepository>();
builder.Services.AddScoped<Lola.Application.Tasks.TaskEvaluator>();
// Pricing seam (MPE-71, ADR-0007): `PRICING_ADAPTER=mpex` selects the
// real MPEx adapter (Dex client-credentials + evaluate endpoints);
// anything else gets the deterministic stub.
builder.Services.AddScoped<Lola.Application.Pricing.IPricingRepository,
    PricingRepository>();
builder.Services.AddScoped<Lola.Application.Pricing.IRateLockRepository,
    RateLockRepository>();
builder.Services.AddSingleton<Lola.Api.Pricing.PricingOutboxProcessor>();
if (builder.Configuration["PRICING_ADAPTER"]?.Equals("mpex",
        StringComparison.OrdinalIgnoreCase) == true)
{
    string Require(string key) => builder.Configuration[key]
        ?? throw new InvalidOperationException(
            $"{key} is required when PRICING_ADAPTER=mpex");
    builder.Services.AddSingleton(
        new Lola.Infrastructure.Pricing.MpexPricingOptions(
            Require("MPEX_BASE_URL"), Require("MPEX_TOKEN_URL"),
            Require("MPEX_CLIENT_ID"), Require("MPEX_CLIENT_SECRET"),
            builder.Configuration["MPEX_AUDIENCE"]));
    builder.Services.AddHttpClient<Lola.Application.Pricing.IPricingService,
        Lola.Infrastructure.Pricing.MpexPricingAdapter>()
        // Eval calls must fail fast — the outbox retry/DLQ policy owns
        // recovery; a 100s default could stall a tenant's drain loop.
        .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(30));
}
else if ("disabled".Equals(builder.Configuration["PRICING_ADAPTER"],
        StringComparison.OrdinalIgnoreCase))
{
    // Explicitly off (MPE-277) — fail-closed 503, never simulated
    // financial results.
    builder.Services.AddSingleton<Lola.Application.Pricing.IPricingService,
        Lola.Infrastructure.Pricing.DisabledPricingService>();
}
else
{
    builder.Services.AddSingleton<Lola.Application.Pricing.IPricingService,
        Lola.Infrastructure.Pricing.StubPricingAdapter>();
}
// Fee adapter seam (MPE-75): FEE_ADAPTER=zara selects the live
// engine client (bearer token from ZARA_TOKEN_FILE|ZARA_TOKEN);
// anything else gets the deterministic stub.
builder.Services.AddScoped<Lola.Application.Fees.IFeeRepository,
    FeeRepository>();
builder.Services.AddSingleton<Lola.Api.Fees.FeeOutboxProcessor>();
if ("zara".Equals(builder.Configuration["FEE_ADAPTER"],
        StringComparison.OrdinalIgnoreCase))
{
    string RequireZara(string key) => builder.Configuration[key]
        ?? throw new InvalidOperationException(
            $"{key} is required when FEE_ADAPTER=zara");
    builder.Services.AddSingleton(
        new Lola.Infrastructure.Fees.ZaraFeeOptions(
            RequireZara("ZARA_BASE_URL"),
            builder.Configuration["ZARA_ENV"] ?? "dev",
            RequireZara("ZARA_TENANT_ID"),
            builder.Configuration["ZARA_TOKEN_FILE"],
            builder.Configuration["ZARA_TOKEN"]));
    builder.Services.AddHttpClient<Lola.Application.Fees.IFeeService,
        Lola.Infrastructure.Fees.ZaraFeeAdapter>()
        // Eval calls must fail fast — the outbox retry/DLQ policy owns
        // recovery; a 100s default could stall a tenant's drain loop.
        .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(30));
}
else if ("disabled".Equals(builder.Configuration["FEE_ADAPTER"],
        StringComparison.OrdinalIgnoreCase))
{
    // Explicitly off (MPE-277) — fail-closed 503, never simulated fees.
    builder.Services.AddSingleton<Lola.Application.Fees.IFeeService,
        Lola.Infrastructure.Fees.DisabledFeeService>();
}
else
{
    builder.Services.AddSingleton<Lola.Application.Fees.IFeeService,
        Lola.Infrastructure.Fees.StubFeeService>();
}
// Document adapter seam (MPE-190, ADR-0007 amended): DOC_ADAPTER=isppr
// selects the live ISPPr tenant adapter (per-tenant X-API-Key from the
// registry's wrapped key, resolved per call); anything else gets the
// deterministic stub. Download redirects are surfaced, not followed —
// the registered client carries AllowAutoRedirect=false.
builder.Services.AddScoped<Lola.Application.Documents.IDocumentRepository,
    DocRepository>();
builder.Services.AddScoped<Lola.Application.Compliance.IToleranceRepository,
    ToleranceRepository>();
builder.Services.AddScoped<Lola.Application.Compliance.IAtrQmRepository,
    AtrQmRepository>();
builder.Services.AddScoped<Lola.Application.Compliance.IRespaRepository,
    RespaRepository>();
builder.Services.AddScoped<Lola.Application.Compliance.IHmdaRepository,
    HmdaRepository>();
builder.Services.AddScoped<Lola.Application.Aus.IAusResultsStore,
    AusRepository>();
builder.Services.AddScoped<Lola.Application.Credit.ICreditReportStore,
    CreditRepository>();
builder.Services.AddScoped<Lola.Application.Credit.IAvmResultsStore,
    CreditRepository>();
builder.Services.AddSingleton(new Lola.Application.Compliance.HmdaOptions
{
    Lei = builder.Configuration["HMDA__LEI"]
        ?? "10BX939C5543TQA1144M",
    NmlsId = builder.Configuration["HMDA__NMLSID"],
});
builder.Services.AddSingleton<Lola.Api.Documents.DocOutboxProcessor>();
builder.Services.AddSingleton<Lola.Application.Documents.IDocumentCredentialSource,
    Lola.Infrastructure.Documents.TenantDocCredentialSource>();
if ("isppr".Equals(builder.Configuration["DOC_ADAPTER"],
        StringComparison.OrdinalIgnoreCase))
{
    var ispprBase = builder.Configuration["ISPPR_BASE_URL"]
        ?? throw new InvalidOperationException(
            "ISPPR_BASE_URL is required when DOC_ADAPTER=isppr");
    builder.Services.AddSingleton(
        new Lola.Infrastructure.Documents.IspprDocOptions(ispprBase));
    builder.Services.AddHttpClient<Lola.Application.Documents.IDocumentService,
        Lola.Infrastructure.Documents.IspprDocumentAdapter>()
        .ConfigurePrimaryHttpMessageHandler(() =>
            new HttpClientHandler { AllowAutoRedirect = false })
        .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(30));
    // Admin session client — present only with operator env creds;
    // provisioning wires it into the tenant pipeline.
    var adminEmail = builder.Configuration["ISPPR_ADMIN_EMAIL"];
    var adminPassword = builder.Configuration["ISPPR_ADMIN_PASSWORD"];
    if (!string.IsNullOrWhiteSpace(adminEmail)
        && !string.IsNullOrWhiteSpace(adminPassword))
    {
        builder.Services.AddSingleton(
            new Lola.Infrastructure.Documents.IspprAdminOptions(
                ispprBase, adminEmail, adminPassword));
        // Typed client on the concrete type + Singleton interface map:
        // the interface->typedclient Transient-lambda form makes
        // Wolverine codegen require service location for the erase
        // handler, which NotAllowed policy rejects (MPE-234 drill
        // finding — DELETE /admin/tenants/{id} 500'd under DOC_ADAPTER=
        // isppr; typed-singleton fakes hid it in tests).
        builder.Services.AddHttpClient<Lola.Infrastructure.Documents.IspprSessionClient>()
            .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(30));
        builder.Services.AddSingleton<Lola.Application.Documents.IDocVendorAdmin>(
            sp => sp.GetRequiredService<Lola.Infrastructure.Documents.IspprSessionClient>());
        builder.Services.AddSingleton<Lola.Application.Documents.ITenantDocProvisioner,
            Lola.Infrastructure.Documents.IspprTenantProvisioner>();
    }
    else
    {
        // Fail-closed stand-in: erasure/republish must not silently
        // skip the vendor side when admin creds are absent.
        builder.Services.AddSingleton<Lola.Application.Documents.IDocVendorAdmin,
            Lola.Infrastructure.Documents.MissingDocVendorAdmin>();
    }
}
else if ("disabled".Equals(builder.Configuration["DOC_ADAPTER"],
        StringComparison.OrdinalIgnoreCase))
{
    // Explicitly off (MPE-277) — fail-closed 503 on both the document
    // and vendor-admin seams; erasure/republish never silently skip.
    builder.Services.AddSingleton<Lola.Application.Documents.IDocumentService,
        Lola.Infrastructure.Documents.DisabledDocumentService>();
    builder.Services.AddSingleton<Lola.Application.Documents.IDocVendorAdmin,
        Lola.Infrastructure.Documents.DisabledDocVendorAdmin>();
}
else
{
    builder.Services.AddSingleton<Lola.Application.Documents.IDocumentService,
        Lola.Infrastructure.Documents.StubDocumentService>();
    builder.Services.AddSingleton<Lola.Application.Documents.IDocVendorAdmin,
        Lola.Infrastructure.Documents.MissingDocVendorAdmin>();
}
// Vendor adapter seam (M13/MPE-77, ADR-0007): VENDOR_ADAPTER selects
// the verification provider for credit/VOE/VOI/flood/fraud/AUS
// orders; anything else gets the deterministic stub. Real vendors
// arrive behind the same IVendorAdapter contract — adding one is a
// new adapter class + one registration branch, zero core changes.
// Credentials resolve per-call from OpenBao KV via
// IVendorCredentialSource — never config/DB/repo.
builder.Services.AddScoped<Lola.Application.Vendors.IVendorOrderRepository,
    VendorRepository>();
builder.Services.AddSingleton<Lola.Application.Vendors.IVendorCredentialSource,
    Lola.Infrastructure.Vendors.OpenBaoVendorCredentialSource>();
var vendorAdapter = builder.Configuration["VENDOR_ADAPTER"] ?? "stub";
builder.Services.AddSingleton<Lola.Application.Vendors.IVendorAdapter>(
    vendorAdapter.ToLowerInvariant() switch
    {
        "stub" => (Lola.Application.Vendors.IVendorAdapter)
            new Lola.Infrastructure.Vendors.StubVendorAdapter(
                builder.Configuration["VENDOR_STUB_WEBHOOK_URL"]),
        // Explicitly off (MPE-277) — required value in Production until
        // a real vendor lands; fail-closed 503 on every call.
        "disabled" => new Lola.Infrastructure.Vendors.DisabledVendorAdapter(),
        // M25: real GSE adapters — synchronous underwriting behind the
        // same seam. Base URL from env; credentials resolve per-tenant
        // from OpenBao KV at call time (never config).
        "du" => new Lola.Infrastructure.Vendors.DuAdapter(
            new System.Net.Http.HttpClient(),
            builder.Configuration["AUS_DU_BASEURL"]
                ?? throw new InvalidOperationException(
                    "AUS_DU_BASEURL required when VENDOR_ADAPTER=du")),
        "lpa" => new Lola.Infrastructure.Vendors.LpaAdapter(
            new System.Net.Http.HttpClient(),
            builder.Configuration["AUS_LPA_BASEURL"]
                ?? throw new InvalidOperationException(
                    "AUS_LPA_BASEURL required when VENDOR_ADAPTER=lpa")),
        // M26: credit bureau (Xactus-targeted) + AVM adapters —
        // synchronous vendor shapes behind the same seam.
        "credit" => new Lola.Infrastructure.Vendors.CreditBureauAdapter(
            new System.Net.Http.HttpClient(),
            builder.Configuration["CREDIT_BUREAU_BASEURL"]
                ?? throw new InvalidOperationException(
                    "CREDIT_BUREAU_BASEURL required when VENDOR_ADAPTER=credit")),
        "avm" => new Lola.Infrastructure.Vendors.AvmAdapter(
            new System.Net.Http.HttpClient(),
            builder.Configuration["AVM_BASEURL"]
                ?? throw new InvalidOperationException(
                    "AVM_BASEURL required when VENDOR_ADAPTER=avm")),
        var other => throw new InvalidOperationException(
            $"unknown VENDOR_ADAPTER '{other}'")
    });
builder.Services.AddSingleton<Lola.Api.Vendors.VendorOutboxProcessor>();
if (!"false".Equals(builder.Configuration["PRICING_OUTBOX_ENABLED"],
        StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<Lola.Api.Pricing.PricingOutboxWorker>();
if (!"false".Equals(builder.Configuration["FEE_OUTBOX_ENABLED"],
        StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<Lola.Api.Fees.FeeOutboxWorker>();
if (!"false".Equals(builder.Configuration["DOC_OUTBOX_ENABLED"],
        StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<Lola.Api.Documents.DocOutboxWorker>();
if (!"false".Equals(builder.Configuration["VENDOR_OUTBOX_ENABLED"],
        StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<Lola.Api.Vendors.VendorOutboxWorker>();
if (!"false".Equals(builder.Configuration["VAULT_SCAN_ENABLED"],
        StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<Lola.Api.Vault.VaultScanWorker>();

// Document vault seam (MPE-200/201, ADR-0007): VAULT_ADAPTER=minio
// selects the real MinIO object vault + ClamAV zINSTREAM scanner +
// the per-tenant bucket provisioning step; anything else gets the
// deterministic in-memory stubs. minio requires S3_ENDPOINT +
// S3_ACCESS_KEY + S3_SECRET_KEY + CLAMAV_ADDR — missing config fails
// fast at boot rather than silently keeping uploads in memory. The
// cipher wraps per-object DEKs under the ambient tenant transit key —
// the vault only ever holds ciphertext.
if ("minio".Equals(builder.Configuration["VAULT_ADAPTER"],
        StringComparison.OrdinalIgnoreCase))
{
    string Required(string key) => builder.Configuration[key]
        ?? throw new InvalidOperationException(
            $"{key} is required when VAULT_ADAPTER=minio");
    var s3 = new Amazon.S3.AmazonS3Client(
        new Amazon.Runtime.BasicAWSCredentials(
            Required("S3_ACCESS_KEY"), Required("S3_SECRET_KEY")),
        new Amazon.S3.AmazonS3Config
        {
            ServiceURL = Required("S3_ENDPOINT"),
            ForcePathStyle = true,
            // MinIO predates the SDK's default CRC32 trailer —
            // checksums only when the wire requires them.
            RequestChecksumCalculation =
                Amazon.Runtime.RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation =
                Amazon.Runtime.ResponseChecksumValidation.WHEN_REQUIRED
        });
    builder.Services.AddSingleton<Amazon.S3.IAmazonS3>(s3);
    builder.Services.AddSingleton<Lola.Application.Vault.IObjectVault>(
        new Lola.Infrastructure.Vault.MinioObjectVault(s3));
    builder.Services.AddSingleton<Lola.Application.Vault.IVirusScanner>(
        Lola.Infrastructure.Vault.ClamAvScanner.Parse(
            Required("CLAMAV_ADDR")));
    builder.Services.AddSingleton<
        Lola.Application.Vault.ITenantVaultProvisioner>(
        new Lola.Infrastructure.Vault.TenantVaultProvisioner(s3));
}
else if ("stub".Equals(
        builder.Configuration["VAULT_ADAPTER"] ?? "stub",
        StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<Lola.Application.Vault.IVirusScanner,
        Lola.Infrastructure.Vault.StubScanner>();
    builder.Services.AddSingleton<Lola.Application.Vault.IObjectVault,
        Lola.Infrastructure.Vault.StubObjectVault>();
}
else if ("disabled".Equals(
        builder.Configuration["VAULT_ADAPTER"],
        StringComparison.OrdinalIgnoreCase))
{
    // Explicitly off (MPE-277) — uploads/reads fail closed 503, the
    // scan verdict is Unavailable, and erasure's purge throws rather
    // than silently skipping object cleanup. No vault provisioner.
    builder.Services.AddSingleton<Lola.Application.Vault.IVirusScanner,
        Lola.Infrastructure.Vault.DisabledScanner>();
    builder.Services.AddSingleton<Lola.Application.Vault.IObjectVault,
        Lola.Infrastructure.Vault.DisabledObjectVault>();
}
else
{
    // Unknown adapters fail fast — a mistyped value must never
    // silently keep borrower uploads in process memory.
    throw new InvalidOperationException(
        $"Unsupported VAULT_ADAPTER '{builder.Configuration["VAULT_ADAPTER"]}'");
}
builder.Services.AddScoped<Lola.Application.Vault.IVaultDocRepository,
    VaultRepository>();
builder.Services.AddSingleton(
    new Lola.Application.Vault.VaultUploadOptions(
        long.TryParse(builder.Configuration["VAULT_MAX_BYTES"],
            out var vaultMax) ? vaultMax : 25L << 20));
builder.Services.AddSingleton<Lola.Application.Vault.VaultCipher>();
builder.Services.AddSingleton<Lola.Api.Vault.VaultScanProcessor>();
// Doc intelligence seam (M18, ADR-0007): DOC_CLASSIFIER selects the
// impl — `rule` (default, deterministic table) or `stub`. Runs inside
// the scan drain; classification is additive, never a second gate.
builder.Services.AddSingleton<Lola.Application.Vault.IDocClassifier>(
    Lola.Infrastructure.Vault.DocClassifierCatalog.Select(
        builder.Configuration["DOC_CLASSIFIER"], TimeProvider.System));
// Download-URL signer (MPE-202): transit hmac under the tenant's
// index key — a minted capability dies with the tenant's keys.
builder.Services.AddSingleton<Lola.Application.Vault.IVaultUrlSigner,
    Lola.Infrastructure.Vault.TransitVaultUrlSigner>();
builder.Services.AddSingleton(
    new Lola.Application.Vault.VaultUrlOptions(
        // Hard-clamped to the M10 contract — the signer caps at 15 min
        // even if ops sets a longer VAULT_URL_TTL_SECONDS.
        int.TryParse(builder.Configuration["VAULT_URL_TTL_SECONDS"],
            out var vaultTtl) ? Math.Clamp(vaultTtl, 60, 900) : 900));
builder.Services.AddSingleton<ITenantProvisioner>(sp => new TenantProvisioningService(
    sp.GetRequiredService<ITenantRegistry>(),
    sp.GetRequiredService<ITenantKeyManager>(),
    sp.GetRequiredService<ITenantDbProvisioner>(),
    sp.GetRequiredService<IServiceClientProvisioner>(),
    sp.GetRequiredService<ITenantMigrationRunner>(),
    builder.Configuration["TENANT_DATA_DIR"] ?? "data/tenants",
    sp.GetService<Lola.Application.Documents.ITenantDocProvisioner>(),
    sp.GetService<Lola.Application.Vault.ITenantVaultProvisioner>()));

var app = builder.Build();
app.Services.GetRequiredService<ControlPlaneDb>().Migrate();
// MPE-271 reconciliation: group_roles rows carrying machine authority
// predate the assignable-role restriction. Report them for operator
// reconciliation — the platform claim, not the row, is the enforcement
// point, so reporting never silently broadens or erases history.
foreach (var grant in InvalidRoleGrantScan.Run(
             app.Services.GetRequiredService<ControlPlaneDb>()))
    Log.Warning(
        "invalid group role grant requires operator reconciliation: {TenantId} {GroupId} {Role}",
        grant.TenantId, grant.GroupId, grant.Role);
var version = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";

// Trusted proxies only — when TRUSTED_PROXIES is unset this call is
// skipped entirely and X-Forwarded-* headers are ignored (MPE-277).
if (!string.IsNullOrWhiteSpace(trustedProxies))
    app.UseForwardedHeaders();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<ProblemDetailsMiddleware>();
app.UseRateLimiter();
app.UseCors();
app.UseAuthentication();
// Resolve `tid` → TenantContext/CipherContext/VisibilityContext once
// per request, before authorization and any endpoint runs (MPE-86).
app.UseMiddleware<TenantResolutionMiddleware>();
app.UseAuthorization();

// The API schema is dev-only — no reason to enumerate every route and
// shape publicly in deployed environments (MPE-89).
if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));
// Liveness vs readiness (MPE-277): /healthz is the process-level
// liveness probe; /readyz reports whether required dependencies
// (control-plane file + migrations, key service, scanner) are usable —
// sanitized component names only, never credentials or tenant data.
app.MapGet("/readyz", async (IServiceProvider sp, CancellationToken ct)
    => await Lola.Api.Hosting.Readiness.CheckAsync(
        sp, app.Environment.IsProduction(), ct));
app.MapGet("/api/health", async (ControlPlaneDb db, OpenBaoTransitClient bao, CancellationToken ct) =>
{
    var dbUp = db.Healthy();
    var baoStatus = await bao.SealProbeAsync(ct);
    var up = dbUp && baoStatus is "unsealed" or "unconfigured";
    return up
        ? Results.Ok(new { service = "lola", version, db = "up", bao = baoStatus })
        : Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
            title: dbUp ? $"openbao {baoStatus}" : "control-plane database unreachable");
});
app.MapGraphQL("/graphql");
app.MapConnectEndpoints();
app.MapBffSessionEndpoints();
app.MapAdminEndpoints();
app.MapApplicationEndpoints();
app.MapConditionEndpoints();
app.MapTaskEndpoints();
Lola.Api.Vendors.VendorEndpoints.MapVendorEndpoints(app);
Lola.Api.Vendors.VendorWebhookEndpoints.MapVendorWebhookEndpoints(app);
Lola.Api.Vault.VaultEndpoints.MapVaultEndpoints(app);
app.MapInviteEndpoints();

app.Run();

public partial class Program;
