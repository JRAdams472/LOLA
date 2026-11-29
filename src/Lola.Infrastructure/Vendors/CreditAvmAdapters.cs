using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Lola.Application.Vendors;
using Lola.Domain.Credit;

namespace Lola.Infrastructure.Vendors;

/// <summary>
/// Credit bureau adapter (M26 P2, ADR-0007) — Xactus-targeted
/// interface. The CRA reseller pattern is synchronous like the GSEs:
/// the POST returns the tri-merge response in-band. The adapter
/// parses each CREDIT_RESPONSE element as a bureau file via the
/// domain parser (MISMO v2.3.1), normalizes into the canonical
/// per-bureau JSON shape the stub emits, and caches the result
/// against the receipt id for the first poll to drain. Credentials
/// come from OpenBao KV per tenant; a missing binding is a typed
/// auth failure, never a shared-credential fallback.
/// </summary>
public sealed class CreditBureauAdapter(HttpClient http, string baseUrl)
    : IVendorAdapter
{
    private readonly ConcurrentDictionary<string, VendorResult> _completed = new();

    public string Adapter => "credit-bureau";
    public IReadOnlySet<VendorKind> Kinds { get; } =
        new HashSet<VendorKind> { VendorKind.Credit };

    public async Task<VendorReceipt> SubmitAsync(VendorOrderRequest order,
        VendorCredentials? creds, CancellationToken ct = default)
    {
        if (order is not CreditOrderRequest credit)
            throw new VendorAdapterException(VendorErrorKind.Contract,
                "credit-bureau adapter only accepts credit orders");
        if (creds?.ApiKey is not { Length: > 0 } apiKey)
            throw new VendorAdapterException(VendorErrorKind.Auth,
                "no credit-bureau credential binding for this tenant");

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"{baseUrl.TrimEnd('/')}/credit/v1/trimerge");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", apiKey);
        // Order payload — the identity set the egress allowlist
        // declares, nothing more.
        request.Content = new StringContent(new JsonObject
        {
            ["firstName"] = credit.FirstName,
            ["lastName"] = credit.LastName,
            ["ssn"] = credit.Ssn,
            ["dob"] = credit.Dob,
            ["address"] = new JsonObject
            {
                ["street"] = credit.Street,
                ["city"] = credit.City,
                ["state"] = credit.State,
                ["zip"] = credit.Zip,
            },
        }.ToJsonString(), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new VendorAdapterException(VendorErrorKind.Unavailable,
                $"credit submit transport failure: {ex.Message}");
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new VendorAdapterException(
                (int)response.StatusCode >= 500
                    ? VendorErrorKind.Unavailable : VendorErrorKind.Rejected,
                $"credit submit HTTP {(int)response.StatusCode}");

        var outcomes = CreditResponseParser.ParseAll(body);
        var files = outcomes.Where(o => o.Ok).Select(o => o.File!)
            .ToList();
        if (files.Count == 0)
            throw new VendorAdapterException(VendorErrorKind.Contract,
                $"credit response unparseable: {outcomes.FirstOrDefault()?.Error}");

        var externalId = $"cb-{Guid.NewGuid():N}"[..32];
        var report = NormalizeReport(files, externalId, body);
        // MPE-324: the normalized report states the product pulled —
        // completion persists it on the row without re-reading the
        // encrypted request payload.
        report["pullType"] = credit.PullType;
        _completed[externalId] = new VendorResult(VendorKind.Credit,
            "completed", null, report);
        return new VendorReceipt(externalId,
            DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
    }

    public Task<VendorResult?> PollAsync(VendorReceipt receipt,
        VendorCredentials? creds, CancellationToken ct = default)
        => Task.FromResult(
            _completed.TryRemove(receipt.ExternalId, out var result)
                ? result : null);

    /// Canonical report shape — identical to the stub's credit shape
    /// so downstream processing is uniform across adapters. Raw wire
    /// bytes ride inside `responseXml` for the tenant-boundary store
    /// only (never events/logs/egress).
    internal static JsonObject NormalizeReport(
        IReadOnlyList<BureauFile> files, string externalId, string rawXml)
    {
        var bureaus = new JsonArray();
        foreach (var f in files)
        {
            var tradelines = new JsonArray();
            foreach (var t in f.Tradelines)
            {
                tradelines.Add(new JsonObject
                {
                    ["creditor"] = t.Creditor,
                    ["accountMask"] = t.AccountMask,
                    ["type"] = t.Type,
                    ["balance"] = t.Balance,
                    ["monthlyPayment"] = t.MonthlyPayment,
                    ["status"] = t.Status,
                    ["reportedDate"] = t.LastReportedDate,
                    ["lates"] = new JsonArray(t.Lates.Select(l =>
                        (JsonNode)new JsonObject
                        {
                            ["month"] = l.Month,
                            ["severity"] = l.Severity,
                        }).ToArray()),
                });
            }
            bureaus.Add(new JsonObject
            {
                ["bureau"] = f.Bureau,
                ["score"] = f.Score,
                ["scoreModel"] = f.ScoreModel,
                ["tradelines"] = tradelines,
            });
        }
        return new JsonObject
        {
            ["reportType"] = "tri-merge",
            ["externalId"] = externalId,
            ["bureaus"] = bureaus,
            ["responseXml"] = rawXml,
        };
    }
}

/// <summary>
/// AVM adapter (M26 P2, ADR-0007) — HouseCanary-shaped valuation
/// service, synchronous like the others. Property-only egress: the
/// request carries exactly the flood-class address fields, never
/// borrower identity. Parse via the domain AVM parser; confidence
/// normalization happens in the parser (0-1 or 0-100 scales both
/// land on 0-100).
/// </summary>
public sealed class AvmAdapter(HttpClient http, string baseUrl)
    : IVendorAdapter
{
    private readonly ConcurrentDictionary<string, VendorResult> _completed = new();

    public string Adapter => "avm";
    public IReadOnlySet<VendorKind> Kinds { get; } =
        new HashSet<VendorKind> { VendorKind.Avm };

    public async Task<VendorReceipt> SubmitAsync(VendorOrderRequest order,
        VendorCredentials? creds, CancellationToken ct = default)
    {
        if (order is not AvmOrderRequest avm)
            throw new VendorAdapterException(VendorErrorKind.Contract,
                "avm adapter only accepts avm orders");
        if (creds?.ApiKey is not { Length: > 0 } apiKey)
            throw new VendorAdapterException(VendorErrorKind.Auth,
                "no avm credential binding for this tenant");

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"{baseUrl.TrimEnd('/')}/property/value");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", apiKey);
        request.Content = new StringContent(new JsonObject
        {
            ["address"] = avm.Street,
            ["city"] = avm.City,
            ["state"] = avm.State,
            ["zipcode"] = avm.Zip,
        }.ToJsonString(), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new VendorAdapterException(VendorErrorKind.Unavailable,
                $"avm submit transport failure: {ex.Message}");
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new VendorAdapterException(
                (int)response.StatusCode >= 500
                    ? VendorErrorKind.Unavailable : VendorErrorKind.Rejected,
                $"avm submit HTTP {(int)response.StatusCode}");

        var parsed = AvmResponseParser.Parse(body, Adapter);
        if (!parsed.Ok || parsed.Result is null)
            throw new VendorAdapterException(VendorErrorKind.Contract,
                $"avm response unparseable: {parsed.Error}");

        var externalId = $"avm-{Guid.NewGuid():N}"[..32];
        var r = parsed.Result;
        _completed[externalId] = new VendorResult(VendorKind.Avm,
            "completed", null, new JsonObject
            {
                ["reportType"] = "avm",
                ["externalId"] = externalId,
                ["value"] = r.Value,
                ["confidence"] = r.Confidence,
                ["fsd"] = r.Fsd,
                ["valueLow"] = r.ValueLow,
                ["valueHigh"] = r.ValueHigh,
                ["valuationDate"] = r.ValuationDate,
                ["model"] = r.Model,
                ["responseJson"] = body,
            });
        return new VendorReceipt(externalId,
            DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));
    }

    public Task<VendorResult?> PollAsync(VendorReceipt receipt,
        VendorCredentials? creds, CancellationToken ct = default)
        => Task.FromResult(
            _completed.TryRemove(receipt.ExternalId, out var result)
                ? result : null);
}
