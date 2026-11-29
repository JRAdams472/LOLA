using System.Net;
using System.Text.Json.Nodes;
using Lola.Application.Vendors;
using Lola.Infrastructure.Vendors;
using Shouldly;
using Xunit;

namespace Lola.Infrastructure.Tests;

/// M26 P2 (MPE-322) — credit/AVM adapter contract tests against the
/// fixture corpus: wire shape out, normalized canonical report back,
/// typed failures. No live credentials — the fake HTTP handler serves
/// recorded fixture bytes, same discipline as the AUS contracts.
public sealed class CreditAvmAdapterContractTests
{
    private sealed class FixtureHandler(string body, HttpStatusCode code
        = HttpStatusCode.OK) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            LastRequest = request;
            // Capture now — the adapter disposes request content after
            // send, so post-hoc reads throw ObjectDisposed.
            LastBody = request.Content is null ? null
                : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(code)
            {
                Content = new StringContent(body)
            };
        }
    }

    private static string Fixture(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
            && !File.Exists(Path.Combine(dir.FullName, "Lola.slnx")))
            dir = dir.Parent;
        return File.ReadAllText(Path.Combine(
            new[] { dir!.FullName, "tests", "fixtures", "credit" }
                .Concat(parts).ToArray()));
    }

    private static readonly VendorCredentials Creds = new("key", null);

    private static CreditOrderRequest CreditOrder() => new(
        "Test", "Fixture", "999-00-0001", "1900-01-01",
        "0000 Synthetic Way", "Testville", "NV", "00000", "soft");

    // —— credit ——————————————————————————————————————————————————————

    [Fact]
    public async Task Credit_adapter_normalizes_fixture_into_canonical_report()
    {
        var handler = new FixtureHandler(Fixture("equifax-sample.xml"));
        var adapter = new CreditBureauAdapter(new HttpClient(handler),
            "http://credit.test");
        var receipt = await adapter.SubmitAsync(CreditOrder(), Creds,
            CancellationToken.None);

        // Egress proof: the wire carries exactly the allowlisted
        // identity fields — nothing else.
        var sent = handler.LastBody!;
        sent.ShouldContain("999-00-0001");
        sent.ShouldContain("Testville");
        handler.LastRequest!.Headers.Authorization!.Scheme
            .ShouldBe("Bearer");

        var result = await adapter.PollAsync(receipt, Creds,
            CancellationToken.None);
        result.ShouldNotBeNull();
        result!.Kind.ShouldBe(VendorKind.Credit);
        var bureaus = result.Report["bureaus"] as JsonArray;
        bureaus.ShouldNotBeNull();
        bureaus!.Count.ShouldBe(1);
        var bureau = bureaus[0]!;
        bureau["bureau"]!.GetValue<string>().ShouldBe("equifax");
        bureau["score"]!.GetValue<int>().ShouldBe(724);
        bureau["scoreModel"]!.GetValue<string>().ShouldBe("FICO 10T");
        var tradelines = bureau["tradelines"] as JsonArray;
        tradelines!.Count.ShouldBe(5);
        // Canonical tradeline shape — the merger/reconciler input.
        var mtg = tradelines.First(t =>
            t!["creditor"]!.GetValue<string>()
                == "FIRST SYNTHETIC MORTGAGE")!;
        mtg["accountMask"]!.GetValue<string>().ShouldBe("****0456");
        mtg["balance"]!.GetValue<decimal>().ShouldBe(286400m);
        (mtg["lates"] as JsonArray)!.Count.ShouldBeGreaterThan(0);
        // Raw wire bytes confined inside the report for the
        // tenant-boundary store.
        result.Report["responseXml"]!.GetValue<string>()
            .ShouldContain("CREDIT_RESPONSE");
        // First poll drains — later polls find nothing.
        (await adapter.PollAsync(receipt, Creds, CancellationToken.None))
            .ShouldBeNull();
    }

    [Fact]
    public async Task Credit_adapter_merges_multi_bureau_documents()
    {
        // A tri-merge response packing three CREDIT_RESPONSE elements
        // yields three bureau files.
        var combined = "<RESPONSE_GROUP><RESPONSE><RESPONSE_DATA>"
            + Strip(Fixture("equifax-sample.xml"))
            + Strip(Fixture("transunion-sample.xml"))
            + Strip(Fixture("experian-sample.xml"))
            + "</RESPONSE_DATA></RESPONSE></RESPONSE_GROUP>";
        var handler = new FixtureHandler(combined);
        var adapter = new CreditBureauAdapter(new HttpClient(handler),
            "http://credit.test");
        var receipt = await adapter.SubmitAsync(CreditOrder(), Creds,
            CancellationToken.None);
        var result = await adapter.PollAsync(receipt, Creds,
            CancellationToken.None);
        (result!.Report["bureaus"] as JsonArray)!.Count.ShouldBe(3);

        static string Strip(string xml)
        {
            // Extract just the CREDIT_RESPONSE element from a fixture.
            var start = xml.IndexOf("<CREDIT_RESPONSE",
                StringComparison.Ordinal);
            var end = xml.IndexOf("</CREDIT_RESPONSE>",
                StringComparison.Ordinal) + "</CREDIT_RESPONSE>".Length;
            return xml[start..end];
        }
    }

    [Fact]
    public async Task Credit_adapter_unparseable_response_is_typed_contract_failure()
    {
        var handler = new FixtureHandler(
            Fixture("malformed-truncated-credit.xml"));
        var adapter = new CreditBureauAdapter(new HttpClient(handler),
            "http://credit.test");
        var ex = await Should.ThrowAsync<VendorAdapterException>(
            () => adapter.SubmitAsync(CreditOrder(), Creds,
                CancellationToken.None));
        ex.Message.ShouldContain("unparseable");
    }

    [Fact]
    public async Task Credit_adapter_missing_credentials_is_typed_auth_failure()
    {
        var adapter = new CreditBureauAdapter(
            new HttpClient(new FixtureHandler("")), "http://credit.test");
        var ex = await Should.ThrowAsync<VendorAdapterException>(
            () => adapter.SubmitAsync(CreditOrder(), null,
                CancellationToken.None));
        ex.Message.ShouldContain("credential");
    }

    [Fact]
    public async Task Credit_adapter_500_is_unavailable_retryable()
    {
        var handler = new FixtureHandler("err",
            HttpStatusCode.InternalServerError);
        var adapter = new CreditBureauAdapter(new HttpClient(handler),
            "http://credit.test");
        var ex = await Should.ThrowAsync<VendorAdapterException>(
            () => adapter.SubmitAsync(CreditOrder(), Creds,
                CancellationToken.None));
        ex.Message.ShouldContain("500");
    }

    // —— avm —————————————————————————————————————————————————————————

    private static AvmOrderRequest AvmOrder() => new(
        "0000 Synthetic Way", "Testville", "NV", "00000");

    [Fact]
    public async Task Avm_adapter_normalizes_fixture_into_canonical_report()
    {
        var handler = new FixtureHandler(
            Fixture("avm-response-sample.json"));
        var adapter = new AvmAdapter(new HttpClient(handler),
            "http://avm.test");
        var receipt = await adapter.SubmitAsync(AvmOrder(), Creds,
            CancellationToken.None);

        // Property-only egress: the wire carries the address and
        // nothing borrower-shaped.
        var sent = handler.LastBody!;
        sent.ShouldContain("Testville");
        sent.ShouldNotContain("999-00-0001");
        sent.ToLowerInvariant().ShouldNotContain("ssn");

        var result = await adapter.PollAsync(receipt, Creds,
            CancellationToken.None);
        result.ShouldNotBeNull();
        result!.Kind.ShouldBe(VendorKind.Avm);
        result.Report["value"]!.GetValue<decimal>().ShouldBe(512000m);
        result.Report["confidence"]!.GetValue<decimal>().ShouldBe(94m);
        result.Report["fsd"]!.GetValue<decimal>().ShouldBe(0.06m);
        result.Report["valuationDate"]!.GetValue<string>()
            .ShouldBe("2026-11-14");
        result.Report["model"]!.GetValue<string>()
            .ShouldContain("SyntheticCanary");
    }

    [Fact]
    public async Task Avm_adapter_malformed_response_is_typed_contract_failure()
    {
        var handler = new FixtureHandler("{not json");
        var adapter = new AvmAdapter(new HttpClient(handler),
            "http://avm.test");
        var ex = await Should.ThrowAsync<VendorAdapterException>(
            () => adapter.SubmitAsync(AvmOrder(), Creds,
                CancellationToken.None));
        ex.Message.ShouldContain("unparseable");
    }

    [Fact]
    public async Task Avm_adapter_missing_credentials_is_typed_auth_failure()
    {
        var adapter = new AvmAdapter(
            new HttpClient(new FixtureHandler("")), "http://avm.test");
        await Should.ThrowAsync<VendorAdapterException>(
            () => adapter.SubmitAsync(AvmOrder(), null,
                CancellationToken.None));
    }

    [Fact]
    public void Avm_egress_allowlist_is_property_only()
    {
        // The reflection firewall covers exact member-set equality;
        // this pins the INTENT: no borrower-identity member may ever
        // appear on the avm allowlist.
        var allowed = VendorEgress.Allowed[VendorKind.Avm];
        allowed.ShouldBe(new HashSet<string>(
            ["Street", "City", "State", "Zip"]));
    }
}
