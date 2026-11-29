using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Lola.Application.Vendors;

namespace Lola.Infrastructure.Vendors;

/// Default verification provider (MPE-226): deterministic, realistic
/// normalized responses for all five kinds so the order seam, outbox,
/// webhook/poll, and registry flow are exercisable without a real
/// bureau. `VENDOR_ADAPTER=<vendor>` swaps a live adapter in behind
/// the same interface when vendor selection lands.
///
/// Determinism: the external id and report content derive from the
/// order payload's SHA-256 — a replay returns the same receipt,
/// matching real-vendor idempotency. PII never appears in the
/// receipt id (hash-only) and the reports are synthetic fixtures,
/// never echoing request fields (invariant 3).
public sealed class StubVendorAdapter : IVendorAdapter
{
    private readonly string? _webhookUrl;
    private static readonly HttpClient Http = new()
    { Timeout = TimeSpan.FromSeconds(10) };

    /// `webhookUrl` non-null puts the stub in push mode — after each
    /// submit it POSTs a signed completion to our own webhook
    /// ingress (`VENDOR_STUB_WEBHOOK_URL`, e.g.
    /// `http://localhost:8200/api/vendor-webhooks`) so e2e exercises
    /// the push channel without a real vendor.
    // Empty/whitespace env (e.g. a `${VAR:-}` compose passthrough)
    // means poll mode — only a real URL enables push.
    public StubVendorAdapter(string? webhookUrl = null)
        => _webhookUrl = string.IsNullOrWhiteSpace(webhookUrl)
            ? null
            : webhookUrl.TrimEnd('/');

    public string Adapter => "stub";

    public bool SupportsPush => _webhookUrl is not null;

    public IReadOnlySet<VendorKind> Kinds { get; } = new HashSet<VendorKind>
    {
        VendorKind.Credit, VendorKind.Voe, VendorKind.Voi,
        VendorKind.Flood, VendorKind.Fraud, VendorKind.Aus,
        VendorKind.Avm
    };

    private static readonly System.Collections.Concurrent
        .ConcurrentDictionary<string, string> PullTypes = new();

    public Task<VendorReceipt> SubmitAsync(VendorOrderRequest order,
        VendorCredentials? creds, CancellationToken ct = default)
    {
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(
                System.Text.Json.JsonSerializer.Serialize(
                    (object)order, order.GetType()))))
            [..16].ToLowerInvariant();
        var receipt = new VendorReceipt(
            $"stub-{Token(order.Kind)}-{hash}",
            DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"));
        // MPE-324: remember what product was ordered so the completed
        // report can state it — exactly what real vendor responses do
        // with inquiry/product metadata. The id hash already differs
        // per pull type (pull type is payload data), so idempotency
        // semantics stay correct without any special casing.
        if (order is CreditOrderRequest credit)
            PullTypes[receipt.ExternalId] = credit.PullType;
        if (_webhookUrl is not null)
            _ = FireWebhookAsync(order.Kind, receipt, creds);
        return Task.FromResult(receipt);
    }

    /// Simulated vendor push — posts the same normalized payload a
    /// real vendor would, signed with the tenant's webhook secret.
    /// Fire-and-forget by design: a dead ingress never breaks submit
    /// (identical to the real-vendor contract — delivery is the
    /// vendor's problem).
    private async Task FireWebhookAsync(VendorKind kind,
        VendorReceipt receipt, VendorCredentials? creds)
    {
        try
        {
            // Vendor-side processing latency — real vendors can't
            // deliver before acknowledging the order. Without this the
            // fire-and-forget POST can beat our own MarkSubmittedAsync
            // and 404 on a not-yet-written external_id (orphaned
            // order: outbox closed, completion lost).
            await Task.Delay(500);

            var payload = new JsonObject
            {
                ["tenant"] = Lola.Application.Tenancy.TenantContext
                    .Current?.TenantId ?? "",
                ["external_id"] = receipt.ExternalId,
                ["outcome"] = "completed",
                ["report"] = Report(kind, receipt.ExternalId)
            }.ToJsonString();
            var signature = Convert.ToHexString(
                HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(
                        creds?.WebhookSecret ?? ""),
                    Encoding.UTF8.GetBytes(payload)))
                .ToLowerInvariant();
            var req = new HttpRequestMessage(HttpMethod.Post,
                $"{_webhookUrl}/{Token(kind)}")
            {
                Content = new StringContent(payload,
                    Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation(
                "X-Vendor-Signature", $"sha256={signature}");
            using var resp = await Http.SendAsync(req);
        }
        catch { /* dead ingress in dev — the poll path is absent in push mode by contract */ }
    }

    public Task<VendorResult?> PollAsync(VendorReceipt receipt,
        VendorCredentials? creds, CancellationToken ct = default)
    {
        var kind = KindFromReceipt(receipt.ExternalId);
        return Task.FromResult<VendorResult?>(new VendorResult(
            kind, "completed", null, Report(kind, receipt.ExternalId)));
    }

    /// Build the normalized per-kind report for a completed order —
    /// also used by the P3 webhook simulator so both channels emit
    /// identical shapes.
    public static JsonObject Report(VendorKind kind, string externalId)
        => kind switch
        {
            VendorKind.Credit => CreditReport(externalId),
            VendorKind.Voe => new JsonObject
            {
                ["verificationType"] = "employment",
                ["externalId"] = externalId,
                ["employerVerified"] = true,
                ["employmentStatus"] = "active",
                ["startDate"] = "2021-03-15",
                ["tenureMonths"] = 56,
                ["positionTitle"] = "Senior Analyst",
                ["verificationMethod"] = "instant-database"
            },
            VendorKind.Voi => new JsonObject
            {
                ["verificationType"] = "income",
                ["externalId"] = externalId,
                ["incomeVerified"] = true,
                ["annualizedBaseIncome"] = 118500m,
                ["ytdGrossIncome"] = 98750m,
                ["incomeType"] = "base-salary",
                ["verificationMethod"] = "payroll-database"
            },
            VendorKind.Flood => new JsonObject
            {
                ["certificationType"] = "life-of-loan",
                ["externalId"] = externalId,
                ["floodZone"] = "X",
                ["sfha"] = false,
                ["insuranceRequired"] = false,
                ["communityParticipates"] = true,
                ["mapNumber"] = "STUB-48001C",
                ["determinationDate"] = "2026-11-17"
            },
            VendorKind.Fraud => new JsonObject
            {
                ["screeningType"] = "ofac-identity",
                ["externalId"] = externalId,
                ["ofacMatch"] = false,
                ["identityScore"] = 92,
                ["alerts"] = new JsonArray(),
                ["ssnValid"] = true,
                ["addressHistoryMonths"] = 48
            },
            VendorKind.Aus => new JsonObject
            {
                // Canonical completion shape (M25 P2) — the stub IS the
                // normalized shape real adapters convert into, so the
                // live stack exercises the same downstream path. One
                // required finding seeds a demo condition; the rest are
                // informational.
                ["ausVendor"] = "du",
                ["ausEngine"] = "stub-du-compatible",
                ["externalId"] = externalId,
                ["caseId"] = $"CASE-{externalId[(externalId.Length - System.Math.Min(8, externalId.Length))..]}",
                ["recommendation"] = "approve-eligible",
                ["riskClassification"] = "accept",
                ["findings"] = new JsonArray(
                    CanonicalFinding("DU-1001", "documentation", "required",
                        "Verbal verification of employment outstanding"),
                    CanonicalFinding("DU-0420", "credit", "warning",
                        "Credit score within acceptable range"),
                    CanonicalFinding("DU-0102", "eligibility", "info",
                        "LTV within program limits")),
                ["documentationLevel"] = "standard"
            },
            VendorKind.Avm => AvmReport(externalId),
            _ => new JsonObject { ["externalId"] = externalId }
        };

    /// Canonical credit completion shape (M26) — per-bureau files
    /// with tradelines rich enough for tri-merge + liability
    /// reconciliation: creditor/mask/type/balance/payment/status/
    /// reported month + month-tagged late events. The stub IS the
    /// normalized shape real adapters convert into (M25 discipline).
    /// Cross-bureau conflicts are intentional: the merge's
    /// most-recent-reporting rule should pick TransUnion's numbers
    /// (2026-11) for the shared revolving account.
    private static JsonObject CreditReport(string externalId)
        => new()
        {
            ["reportType"] = "tri-merge",
            ["externalId"] = externalId,
            ["pullType"] = PullTypes.TryGetValue(externalId, out var pt)
                ? pt : "soft",
            ["bureaus"] = new JsonArray(
                CreditBureau("equifax", 724, "FICO 10T",
                    CreditTradeline("FIRST SYNTHETIC MORTGAGE", "****0456",
                        "mortgage", 286400m, 1875m, "current", "2026-10"),
                    CreditTradeline("CAPITAL ONE", "****7788", "revolving",
                        4125m, 121m, "current", "2026-10",
                        ("2025-06", 30))),
                CreditBureau("transunion", 731, "VantageScore 4.0",
                    CreditTradeline("FIRST SYNTHETIC MORTGAGE", "****0456",
                        "mortgage", 285975m, 1875m, "current", "2026-11"),
                    CreditTradeline("CAPITAL ONE NA", "****7788", "revolving",
                        3890m, 118m, "current", "2026-11",
                        ("2025-06", 30))),
                CreditBureau("experian", 718, "FICO 10T",
                    CreditTradeline("FIRST SYNTHETIC MTG", "****0456",
                        "mortgage", 287105m, 1880m, "current", "2026-09"),
                    CreditTradeline("CAPITAL ONE BANK", "****7788",
                        "revolving", 4302m, 125m, "current", "2026-09"),
                    CreditTradeline("SYNTHETIC STUDENT LOAN", "****6505",
                        "student", 24500m, 210m, "current", "2026-10",
                        ("2025-08", 30), ("2025-09", 60)))),
        };

    private static JsonObject CreditBureau(string name, int score,
        string model, params JsonObject[] tradelines)
        => new()
        {
            ["bureau"] = name,
            ["score"] = score,
            ["scoreModel"] = model,
            ["tradelines"] = new JsonArray(
                tradelines.Select(t => (JsonNode)t).ToArray())
        };

    private static JsonObject CreditTradeline(string creditor,
        string mask, string type, decimal balance, decimal payment,
        string status, string reported,
        params (string month, int severity)[] lates)
        => new()
        {
            ["creditor"] = creditor,
            ["accountMask"] = mask,
            ["type"] = type,
            ["balance"] = balance,
            ["monthlyPayment"] = payment,
            ["status"] = status,
            ["reportedDate"] = reported,
            ["lates"] = new JsonArray(lates.Select(l => (JsonNode)
                new JsonObject
                {
                    ["month"] = l.month,
                    ["severity"] = l.severity
                }).ToArray())
        };

    /// Canonical AVM completion shape (M26) — normalized value/
    /// confidence/fsd/model exactly as the real adapter produces
    /// from the HouseCanary-shaped vendor response.
    private static JsonObject AvmReport(string externalId)
        => new()
        {
            ["reportType"] = "avm",
            ["externalId"] = externalId,
            ["value"] = 512000m,
            ["confidence"] = 94m,
            ["fsd"] = 0.06m,
            ["valueLow"] = 481280m,
            ["valueHigh"] = 542720m,
            ["valuationDate"] = "2026-11-14",
            ["model"] = "stub-avm fixture-1.0"
        };

    private static JsonObject CanonicalFinding(string code,
        string category, string severity, string message)
        => new()
        {
            ["code"] = code,
            ["category"] = category,
            ["severity"] = severity,
            ["message"] = message
        };

    private static JsonObject Finding(string area, string result)
        => new() { ["area"] = area, ["result"] = result };

    private static string Token(VendorKind kind) => kind switch
    {
        VendorKind.Credit => "credit",
        VendorKind.Voe => "voe",
        VendorKind.Voi => "voi",
        VendorKind.Flood => "flood",
        VendorKind.Fraud => "fraud",
        VendorKind.Aus => "aus",
        VendorKind.Avm => "avm",
        _ => "unknown"
    };

    private static VendorKind KindFromReceipt(string externalId)
        => externalId.Split('-') is { Length: >= 2 } parts
            ? parts[1] switch
            {
                "credit" => VendorKind.Credit,
                "voe" => VendorKind.Voe,
                "voi" => VendorKind.Voi,
                "flood" => VendorKind.Flood,
                "fraud" => VendorKind.Fraud,
                "aus" => VendorKind.Aus,
                "avm" => VendorKind.Avm,
                _ => VendorKind.Credit
            }
            : VendorKind.Credit;
}
