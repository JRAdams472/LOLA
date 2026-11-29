using Lola.Application.Applications;
using Lola.Application.Identity;
using Lola.Application.Security;
using Lola.Application.Tenancy;
using Lola.Application.Vendors;
using Lola.Domain.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lola.Api.Vendors;

/// Registry-scoped vendor outbox drain (MPE-227) — submits due
/// `vendor_outbox` rows through the configured adapter per tenant.
/// Same discipline as the fee/doc drains: explicit TenantContext
/// from the registry record, fresh DI scope per tenant, bounded
/// attempts, exponential backoff, DLQ on terminal failure.
///
/// After a successful submit the row is polled once opportunistically
/// — a vendor answering synchronously completes the whole lifecycle
/// in one drain. Poll vendors keep the outbox row pending as their
/// poll handle (PollInterval cadence, PollMaxAttempts bound →
/// timeout-fail); push vendors' rows close and complete via the
/// webhook ingress. Terminal adapter failures fail the order AND
/// write the service-step event.
public sealed class VendorOutboxProcessor(
    IServiceProvider services, ITenantRegistry registry,
    TimeProvider clock,
    ILogger<VendorOutboxProcessor>? log = null)
{
    private const int BatchSize = 25;
    private const int MaxAttempts = 5;
    private const int PollMaxAttempts = 120;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BaseBackoff = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    public async Task<int> DrainAsync(CancellationToken ct = default)
    {
        var drained = 0;
        foreach (var tenant in await registry.ListAsync(ct))
        {
            if (tenant.Status != "active" || tenant.DbKeyWrapped is null)
                continue;
            drained += await DrainTenantAsync(tenant, ct);
        }
        return drained;
    }

    public async Task<int> DrainTenantAsync(TenantRecord tenant,
        CancellationToken ct = default)
    {
        // Fresh scope per tenant — the scoped TenantConnectionFactory
        // caches the file key, so a shared scope would pin the FIRST
        // tenant's key forever.
        await using var scope = services.CreateAsyncScope();
        var repo = scope.ServiceProvider
            .GetRequiredService<IVendorOrderRepository>();
        var adapter = scope.ServiceProvider
            .GetRequiredService<IVendorAdapter>();
        var creds = scope.ServiceProvider
            .GetRequiredService<IVendorCredentialSource>();
        var cipher = scope.ServiceProvider
            .GetRequiredService<IFieldCipher>();
        var audit = scope.ServiceProvider
            .GetRequiredService<Lola.Application.Audit.ITenantAuditLog>();
        var ausStore = scope.ServiceProvider
            .GetRequiredService<Lola.Application.Aus.IAusResultsStore>();
        var conditions = scope.ServiceProvider
            .GetRequiredService<Lola.Application.Events.IConditionRepository>();
        var creditStore = scope.ServiceProvider
            .GetRequiredService<Lola.Application.Credit.ICreditReportStore>();
        var avmStore = scope.ServiceProvider
            .GetRequiredService<Lola.Application.Credit.IAvmResultsStore>();
        var apps = scope.ServiceProvider
            .GetRequiredService<Lola.Application.Applications.IApplicationRepository>();
        var locks = scope.ServiceProvider
            .GetRequiredService<Lola.Application.Pricing.IRateLockRepository>();
        var processed = 0;
        // TenantContext scopes the file; CipherContext scopes the
        // transit key — the drain decrypts request_json and encrypts
        // result_json, so both contexts must be set (same shape as
        // DocOutboxProcessor).
        using (TenantContext.Use(TenantScope.From(tenant)))
        using (CipherContext.Use(tenant.Id))
        {
            var rows = await repo.ListDueOutboxAsync(
                Now(), BatchSize, ct);
            ct.ThrowIfCancellationRequested();
            await Task.WhenAll(rows.Select(row => ProcessRowAsync(
                repo, adapter, creds, cipher, audit, ausStore,
                conditions, creditStore, avmStore, apps, locks,
                row, ct)));
            processed += rows.Count;
        }
        return processed;
    }

    private async Task ProcessRowAsync(IVendorOrderRepository repo,
        IVendorAdapter adapter, IVendorCredentialSource creds,
        IFieldCipher cipher,
        Lola.Application.Audit.ITenantAuditLog audit,
        Lola.Application.Aus.IAusResultsStore ausStore,
        Lola.Application.Events.IConditionRepository conditions,
        Lola.Application.Credit.ICreditReportStore creditStore,
        Lola.Application.Credit.IAvmResultsStore avmStore,
        Lola.Application.Applications.IApplicationRepository apps,
        Lola.Application.Pricing.IRateLockRepository locks,
        VendorOutboxRow row, CancellationToken ct)
    {
        var attempts = row.Attempts + 1;
        try
        {
            var order = await repo.GetAsync(row.OrderId, ct)
                ?? throw new VendorAdapterException(
                    VendorErrorKind.Contract,
                    "outbox row references a missing order");
            if (order.Status == "submitted")
            {
                await PollRowAsync(repo, adapter, creds, cipher, audit,
                    ausStore, conditions, creditStore, avmStore, apps,
                    locks, row, order, attempts, ct);
                return;
            }
            var kind = VendorGuards.Parse(order.Kind);
            var request = (VendorOrderRequest?)
                System.Text.Json.JsonSerializer.Deserialize(
                    await cipher.DecryptAsync(order.RequestJson, ct),
                    RequestType(kind), VendorRequestMapper.Json)
                ?? throw new VendorAdapterException(
                    VendorErrorKind.Contract,
                    "unparseable order payload");
            var credentials = await creds.ForAsync(kind, ct);
            var receipt = await adapter.SubmitAsync(
                request, credentials, ct);
            // Push vendors close the row at submit — the webhook is
            // their only completion channel; poll vendors keep it
            // pending as the poll handle (MPE-228).
            await repo.MarkSubmittedAsync(row.OrderId,
                receipt.ExternalId, row.OutboxId,
                adapter.SupportsPush ? null : NowPlus(PollInterval),
                ct);

            // Opportunistic completion — poll vendors answering in-band
            // finish here; a push vendor's sole channel is the webhook
            // (never PollAsync — the stub would short-circuit the very
            // ingress the push mode exists to exercise).
            var result = adapter.SupportsPush ? null
                : await adapter.PollAsync(receipt, credentials, ct);
            if (result is not null)
            {
                var resultJson = await cipher.EncryptAsync(
                    VendorRequestMapper.ResultJson(result), ct);
                await repo.CompleteAsync(row.OrderId,
                    order.ApplicationId, resultJson, row.OutboxId,
                    result.Outcome,
                    WorkflowPipeline.ServiceStep(kind),
                    order.OrderedBy, ct);
                await audit.WriteAsync(order.OrderedBy, "vendor_result",
                    "vendor_order", row.OrderId, ["VendorReport"],
                    "vendor order completed", ct);
                await Lola.Application.Aus.AusCompletionHook
                    .TryProcessAsync(kind, order.ApplicationId,
                        row.OrderId, result, order.OrderedBy,
                        ausStore, conditions, ct);
                await Lola.Application.Credit.CreditCompletionHook
                    .TryProcessAsync(kind, order.ApplicationId,
                        row.OrderId, result, order.OrderedBy,
                        creditStore, avmStore, apps, audit, locks, ct);
            }
        }
        catch (VendorAdapterException ex)
            when (!ex.Retryable || attempts >= MaxAttempts)
        {
            await Fail(repo, row, attempts,
                $"{ex.Kind}: {ex.Message}", ct);
        }
        catch (VendorAdapterException ex)
        {
            log?.LogWarning("vendor outbox row {OutboxId} retry {Attempts}: {Error}",
                row.OutboxId, attempts, $"{ex.Kind}: {ex.Message}");
            await repo.MarkOutboxRetryAsync(row.OutboxId, attempts,
                NowPlus(Backoff(attempts)),
                $"{ex.Kind}: {ex.Message}", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log?.LogWarning(ex,
                "vendor outbox row {OutboxId} attempt {Attempts} failed",
                row.OutboxId, attempts);
            if (attempts >= MaxAttempts)
                await Fail(repo, row, attempts,
                    $"unexpected: {ex.Message}", ct);
            else
                await repo.MarkOutboxRetryAsync(row.OutboxId, attempts,
                    NowPlus(Backoff(attempts)),
                    $"unexpected: {ex.Message}", ct);
        }
    }

    /// Poll channel (MPE-228): a `submitted` order's pending outbox
    /// row is its poll handle — each due tick polls once; a result
    /// completes atomically (which closes the row), an empty answer
    /// reschedules for PollInterval, and PollMaxAttempts empty
    /// answers fail the order as a timeout.
    private async Task PollRowAsync(IVendorOrderRepository repo,
        IVendorAdapter adapter, IVendorCredentialSource creds,
        IFieldCipher cipher,
        Lola.Application.Audit.ITenantAuditLog audit,
        Lola.Application.Aus.IAusResultsStore ausStore,
        Lola.Application.Events.IConditionRepository conditions,
        Lola.Application.Credit.ICreditReportStore creditStore,
        Lola.Application.Credit.IAvmResultsStore avmStore,
        Lola.Application.Applications.IApplicationRepository apps,
        Lola.Application.Pricing.IRateLockRepository locks,
        VendorOutboxRow row,
        VendorOrderRow order, long attempts, CancellationToken ct)
    {
        var kind = VendorGuards.Parse(order.Kind);
        var credentials = await creds.ForAsync(kind, ct);
        var result = await adapter.PollAsync(
            new VendorReceipt(order.ExternalId ?? "",
                order.SubmittedUtc ?? ""), credentials, ct);
        if (result is not null)
        {
            var resultJson = await cipher.EncryptAsync(
                VendorRequestMapper.ResultJson(result), ct);
            await repo.CompleteAsync(row.OrderId,
                order.ApplicationId, resultJson, row.OutboxId,
                result.Outcome, WorkflowPipeline.ServiceStep(kind),
                order.OrderedBy, ct);
            await audit.WriteAsync(order.OrderedBy, "vendor_result",
                "vendor_order", row.OrderId, ["VendorReport"],
                "vendor order completed", ct);
            await Lola.Application.Aus.AusCompletionHook
                .TryProcessAsync(kind, order.ApplicationId,
                    row.OrderId, result, order.OrderedBy,
                    ausStore, conditions, ct);
            await Lola.Application.Credit.CreditCompletionHook
                .TryProcessAsync(kind, order.ApplicationId,
                    row.OrderId, result, order.OrderedBy,
                    creditStore, avmStore, apps, audit, locks, ct);
            return;
        }
        if (attempts >= PollMaxAttempts)
        {
            await Fail(repo, row, attempts,
                "poll timeout: vendor never completed", ct);
            return;
        }
        await repo.MarkOutboxRetryAsync(row.OutboxId, attempts,
            NowPlus(PollInterval), null, ct);
    }

    private async Task Fail(IVendorOrderRepository repo,
        VendorOutboxRow row, long attempts, string error,
        CancellationToken ct)
    {
        var order = await repo.GetAsync(row.OrderId, ct);
        if (order is not null)
            await repo.FailAsync(row.OrderId, order.ApplicationId,
                error, row.OutboxId, attempts,
                WorkflowPipeline.ServiceStep(
                    VendorGuards.Parse(order.Kind)),
                order.OrderedBy, ct);
        else
            await repo.MarkOutboxDlqAsync(row.OutboxId, attempts,
                error, ct);
    }

    // internal for the mapping-completeness test — every concrete
    // order type must map here or the outbox dies at drain time
    // exactly like M26 P3's Avm miss. The reflection firewall guards
    // allowlist shape; this guard pins the runtime deserialization.
    internal static Type RequestType(VendorKind kind) => kind switch
    {
        VendorKind.Credit => typeof(CreditOrderRequest),
        VendorKind.Voe => typeof(VoeOrderRequest),
        VendorKind.Voi => typeof(VoiOrderRequest),
        VendorKind.Flood => typeof(FloodOrderRequest),
        VendorKind.Fraud => typeof(FraudOrderRequest),
        VendorKind.Aus => typeof(AusOrderRequest),
        VendorKind.Avm => typeof(AvmOrderRequest),
        _ => typeof(VendorOrderRequest)
    };

    private static TimeSpan Backoff(long attempts)
    {
        var scaled = TimeSpan.FromTicks(
            BaseBackoff.Ticks * (1L << (int)Math.Min(attempts - 1, 10)));
        return scaled > MaxBackoff ? MaxBackoff : scaled;
    }

    private string Now() => clock.GetUtcNow()
        .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    private string NowPlus(TimeSpan delta) => clock.GetUtcNow()
        .Add(delta).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
}
