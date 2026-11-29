using System.Text.Json.Nodes;
using Lola.Application.Applications;
using Lola.Application.Audit;
using Lola.Application.Credit;
using Lola.Application.Errors;
using Lola.Application.Pricing;
using Lola.Domain.Applications;
using Shouldly;
using Xunit;

namespace Lola.Application.Tests;

/// M26 P2 (MPE-322) — credit/AVM completion wiring: canonical report
/// → merge → append-only report row → liability reconciliation into
/// ONE doc version + late-count normalization; AVM normalization;
/// rate-freeze rejection; posture reads.
public sealed class CreditWiringTests
{
    // -- fakes ------------------------------------------------------

    private sealed class FakeCreditStore : ICreditReportStore
    {
        public List<CreditReportRow> Rows { get; } = [];
        public string? LastMergedJson { get; private set; }

        public string? LastPullType { get; private set; }

        public Task<CreditReportRow> AddReportAsync(string appId,
            string? orderId, int bureausCount, int? eq, int? tu, int? xp,
            string? meq, string? mtu, string? mxp, int? repScore,
            string? repModel, int l30, int l60, int l90,
            string mergedJson, string? rawJson, string hash,
            string pullType, string actor, CancellationToken ct)
        {
            LastMergedJson = mergedJson;
            LastPullType = pullType;
            var row = new CreditReportRow($"cr-{Rows.Count + 1}", appId,
                orderId, bureausCount, repScore, repModel, l30, l60, l90,
                pullType, $"2026-01-01T00:00:{Rows.Count:00}.000Z", actor);
            Rows.Add(row);
            return Task.FromResult(row);
        }

        public Task<IReadOnlyList<CreditReportRow>> ListReportsAsync(
            string appId, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<CreditReportRow>>(
                Rows.Where(r => r.ApplicationId == appId)
                    .OrderByDescending(r => r.CreatedUtc).ToList());

        public Task<string?> GetLatestMergedJsonAsync(string appId,
            CancellationToken ct)
            => Task.FromResult(Rows.Count > 0 ? LastMergedJson : null);
    }

    private sealed class FakeAvmStore : IAvmResultsStore
    {
        public List<AvmResultRow> Rows { get; } = [];

        public Task<AvmResultRow> AddResultAsync(string appId,
            string? orderId, decimal? value, decimal? confidence,
            decimal? fsd, string? valuationDate, string? model,
            string? rawJson, string hash, string actor,
            CancellationToken ct)
        {
            var row = new AvmResultRow($"avm-{Rows.Count + 1}", appId,
                orderId, value, confidence, valuationDate, model,
                $"2026-01-01T00:00:{Rows.Count:00}.000Z", actor);
            Rows.Add(row);
            return Task.FromResult(row);
        }

        public Task<IReadOnlyList<AvmResultRow>> ListResultsAsync(
            string appId, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<AvmResultRow>>(
                Rows.Where(r => r.ApplicationId == appId)
                    .OrderByDescending(r => r.CreatedUtc).ToList());
    }

    private sealed class FakeApps : IApplicationRepository
    {
        public ApplicationDocument Doc = ApplicationDocument.Empty();
        public int Versions;

        public Task<ApplicationRecord?> GetAsync(string id,
            CancellationToken ct = default)
            => Task.FromResult<ApplicationRecord?>(new(id, "submitted",
                "intake", null, Versions + 1, null, null, Doc));

        public Task<int> WriteVersionAsync(string id,
            ApplicationDocument doc, string status, string writtenBy,
            bool submitted, CancellationToken ct)
        {
            Doc = doc;
            Versions++;
            return Task.FromResult(Versions);
        }

        // Unused surface — the completion write-path only reads and
        // appends versions.
        public Task InsertAsync(string id, ApplicationDocument doc,
            string status, string? borrowerUserId, string writtenBy,
            CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<(int Version, ApplicationDocument Doc)>
            PatchDraftAsync(string id,
                IReadOnlyDictionary<string, string> patch,
                string writtenBy, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task UpdateStatusAsync(string id, string status,
            CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task EnsureTridClockStartAsync(string id,
            CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task UpdatePipelineStepAsync(string id, string step,
            CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task RecordStepEventAsync(string id, string step,
            string event_, string actor, string? reason,
            CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<IReadOnlyList<StepEventDto>> ListStepEventsAsync(
            string id, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<IReadOnlyList<ApplicationRetentionRow>>
            RetentionWindowsAsync(CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<IReadOnlyList<ApplicationMeta>> ListAsync(
            CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<bool> IsPartnerLinkedAsync(string appId,
            string partnerUserId, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<IReadOnlyList<string>>
            LinkedAppIdsForPartnerAsync(string partnerUserId,
                CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<ApplicationPage> ListScopedAsync(
            ActorScope scope, string? actorId, int skip, int take,
            bool includeNames, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<ScopedApplicationMeta?> GetScopedMetaAsync(
            string id, ActorScope scope, string? actorId,
            CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<string?> GetDocValueAsync(string id, string path,
            CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task LinkAsync(PartnerLink link,
            CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<bool> RevokeAsync(string appId,
            string partnerUserId, string revokedUtc,
            CancellationToken ct = default)
            => throw new NotImplementedException();
    }

    private sealed class FakeAudit : ITenantAuditLog
    {
        public List<(string Actor, string Action)> Entries { get; } = [];
        public Task WriteAsync(string actor, string action,
            string entity, string? entityId,
            IReadOnlyList<string> fieldClasses, string? reason,
            CancellationToken ct = default)
        {
            Entries.Add((actor, action));
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<AuditEvent>> QueryAsync(
            AuditFilter filter, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AuditEvent>>([]);
        public Task<AuditVerifyResult> VerifyChainAsync(
            CancellationToken ct = default)
            => Task.FromResult(new AuditVerifyResult(true, null, 0));
    }

    private sealed class FakeLocks(bool active)
        : IRateLockRepository
    {
        public Task<RateLockRecord?> GetActiveAsync(string appId,
            CancellationToken ct = default)
            => Task.FromResult(active
                ? new RateLockRecord("lock-1", appId, "eval-1",
                    "prod-1", 6.5m, null, 30, null,
                    "2026-01-01", "2026-02-01", "system", "active",
                    ["credit.lates_30", "credit.lates_60",
                     "credit.lates_90"],
                    null, null, null)
                : null);
        public Task InsertAsync(RateLockRecord row,
            CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<IReadOnlyList<RateLockRecord>> ListAsync(
            string appId, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task UnlockAsync(string lockId, string reason,
            string unlockedBy, string unlockedUtc,
            CancellationToken ct = default)
            => throw new NotImplementedException();
    }

    // -- canonical report builder ------------------------------------

    private static JsonObject CanonicalReport()
        => new()
        {
            ["reportType"] = "tri-merge",
            ["pullType"] = "soft",
            ["externalId"] = "cb-test",
            ["bureaus"] = new JsonArray(
                Bureau("equifax", 724, "FICO 10T",
                    Tradeline("FIRST SYNTHETIC MORTGAGE", "****0456",
                        "mortgage", 286400m, 1875m, "current", "2026-10"),
                    Tradeline("CAPITAL ONE", "****7788", "revolving",
                        4125m, 121m, "current", "2026-10")),
                Bureau("transunion", 731, "VantageScore 4.0",
                    Tradeline("FIRST SYNTHETIC MORTGAGE", "****0456",
                        "mortgage", 285975m, 1875m, "current", "2026-11"),
                    Tradeline("CAPITAL ONE NA", "****7788", "revolving",
                        3890m, 118m, "current", "2026-11")),
                Bureau("experian", 718, "FICO 10T",
                    Tradeline("SYNTHETIC STUDENT LOAN", "****6505",
                        "student", 24500m, 210m, "current", "2026-10",
                        (RecentMonth(2), 30), (RecentMonth(3), 60)))),
        };

    private static string RecentMonth(int back)
        => DateTime.UtcNow.AddMonths(-back).ToString("yyyy-MM");

    private static JsonObject Bureau(string name, int score,
        string model, params JsonObject[] tls)
        => new()
        {
            ["bureau"] = name,
            ["score"] = score,
            ["scoreModel"] = model,
            ["tradelines"] = new JsonArray(
                tls.Select(t => (JsonNode)t).ToArray())
        };

    private static JsonObject Tradeline(string creditor, string mask,
        string type, decimal balance, decimal payment, string status,
        string reported, params (string month, int severity)[] lates)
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

    // -- tests --------------------------------------------------------

    [Fact]
    public async Task Completion_merges_stores_and_reconciles_in_one_version()
    {
        var store = new FakeCreditStore();
        var apps = new FakeApps();
        // Borrower-entered Capital One liability — the exact account
        // match must UPDATE it, not append a duplicate.
        apps.Doc.Set("liability[0].liability_type", "revolving");
        apps.Doc.Set("liability[0].creditor", "Capital One");
        apps.Doc.Set("liability[0].account_number", "****7788");
        apps.Doc.Set("liability[0].monthly_payment", "100");
        apps.Doc.Set("liability[0].balance", "4500");
        var audit = new FakeAudit();

        var reportId = await ProcessCreditCompletion.Handle("app-1",
            "vo-1", CanonicalReport(), "system:vendor-completion",
            store, apps, audit, new FakeLocks(false),
            CancellationToken.None);

        reportId.ShouldBe("cr-1");
        // MPE-324: the pull type the vendor reported persists on the row.
        store.LastPullType.ShouldBe("soft");
        var row = store.Rows.Single();
        row.PullType.ShouldBe("soft");
        row.BureausCount.ShouldBe(3);
        // Mid-of-three: 718/724/731 → 724 with the chosen file's model.
        row.RepresentativeScore.ShouldBe(724);
        row.RepresentativeModel.ShouldBe("FICO 10T");
        // Late counts queryable on the row: 2 recents on the student
        // tradeline (30+60).
        row.Lates30.ShouldBe(1);
        row.Lates60.ShouldBe(1);
        row.Lates90.ShouldBe(0);

        // ONE new doc version carrying all writes.
        apps.Versions.ShouldBe(1);
        // Matched liability updated to bureau values — most-recent
        // reporting (TU 2026-11) wins: balance 3890, payment 118.
        apps.Doc.Get("liability[0].balance")!.GetValue<string>()
            .ShouldBe("3890");
        apps.Doc.Get("liability[0].monthly_payment")!.GetValue<string>()
            .ShouldBe("118");
        // Unmatched tradelines append with tri_merge provenance.
        apps.Doc.Get("liability[1].source")!.GetValue<string>()
            .ShouldBe("tri_merge");
        apps.Doc.Get("liability[2].source")!.GetValue<string>()
            .ShouldBe("tri_merge");
        // Late counts normalized into the doc for pricing.
        apps.Doc.Get("credit.lates_30")!.GetValue<string>().ShouldBe("1");
        apps.Doc.Get("credit.lates_60")!.GetValue<string>().ShouldBe("1");
        apps.Doc.Get("credit.lates_90")!.GetValue<string>().ShouldBe("0");
        // Audit attributed to the system actor.
        audit.Entries.ShouldContain(
            e => e.Actor == "system:vendor-completion");
    }

    [Fact]
    public async Task Completion_without_existing_liabilities_appends_all()
    {
        var store = new FakeCreditStore();
        var apps = new FakeApps();
        await ProcessCreditCompletion.Handle("app-1", "vo-1",
            CanonicalReport(), "system:vendor-completion", store, apps,
            new FakeAudit(), new FakeLocks(false), CancellationToken.None);
        apps.Doc.Get("liability[0].source")!.GetValue<string>()
            .ShouldBe("tri_merge");
        // No borrower entries exist — nothing deleted, all appended.
        apps.Doc.Get("liability[0].liability_type").ShouldNotBeNull();
    }

    [Fact]
    public async Task Rate_frozen_late_fields_reject_the_doc_write()
    {
        var store = new FakeCreditStore();
        var apps = new FakeApps();
        await Should.ThrowAsync<DomainException>(() =>
            ProcessCreditCompletion.Handle("app-1", "vo-1",
                CanonicalReport(), "system:vendor-completion", store,
                apps, new FakeAudit(), new FakeLocks(true),
                CancellationToken.None));
        // The report row STILL persisted — the data isn't lost when
        // the doc write is enforcement-rejected.
        store.Rows.Count.ShouldBe(1);
        apps.Versions.ShouldBe(0);
    }

    [Fact]
    public async Task Empty_report_yields_no_row_and_no_write()
    {
        var store = new FakeCreditStore();
        var apps = new FakeApps();
        var result = await ProcessCreditCompletion.Handle("app-1",
            "vo-1", new JsonObject(), "system:vendor-completion",
            store, apps, new FakeAudit(), new FakeLocks(false),
            CancellationToken.None);
        result.ShouldBeNull();
        store.Rows.ShouldBeEmpty();
        apps.Versions.ShouldBe(0);
    }

    [Fact]
    public async Task Avm_completion_normalizes_into_one_version()
    {
        var store = new FakeAvmStore();
        var apps = new FakeApps();
        var report = new JsonObject
        {
            ["value"] = 512000m,
            ["confidence"] = 94m,
            ["valuationDate"] = "2026-11-14",
            ["model"] = "stub-avm fixture-1.0"
        };
        var resultId = await ProcessAvmCompletion.Handle("app-1",
            "vo-2", report, "system:vendor-completion", store, apps,
            new FakeAudit(), new FakeLocks(false), CancellationToken.None);
        resultId.ShouldBe("avm-1");
        apps.Versions.ShouldBe(1);
        apps.Doc.Get("avm.value")!.GetValue<string>().ShouldBe("512000");
        apps.Doc.Get("avm.confidence")!.GetValue<string>().ShouldBe("94");
        apps.Doc.Get("avm.model")!.GetValue<string>()
            .ShouldBe("stub-avm fixture-1.0");
        apps.Doc.Get("avm.valuation_date")!.GetValue<string>()
            .ShouldBe("2026-11-14");
    }

    [Fact]
    public async Task Avm_completion_without_value_writes_nothing()
    {
        var store = new FakeAvmStore();
        var apps = new FakeApps();
        var result = await ProcessAvmCompletion.Handle("app-1", "vo-2",
            new JsonObject(), "system:vendor-completion", store, apps,
            new FakeAudit(), new FakeLocks(false), CancellationToken.None);
        result.ShouldBeNull();
        apps.Versions.ShouldBe(0);
    }

    [Fact]
    public void Scenario_mapper_flows_late_counts_into_pricing()
    {
        var doc = ApplicationDocument.Empty();
        doc.Set("credit.lates_30", "2");
        doc.Set("credit.lates_60", "1");
        doc.Set("credit.lates_90", "0");
        var scenario = ScenarioMapper.Map(doc);
        scenario.Borrower.Lates30.ShouldBe(2);
        scenario.Borrower.Lates60.ShouldBe(1);
        scenario.Borrower.Lates90.ShouldBe(0);
    }

    [Fact]
    public void Late_paths_are_rate_frozen()
    {
        ScenarioMapper.FrozenPaths.ShouldContain("credit.lates_30");
        ScenarioMapper.FrozenPaths.ShouldContain("credit.lates_60");
        ScenarioMapper.FrozenPaths.ShouldContain("credit.lates_90");
    }
}
