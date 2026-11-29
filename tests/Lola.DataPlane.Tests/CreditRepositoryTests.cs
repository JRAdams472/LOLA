using Lola.Application.Identity;
using Lola.Application.Tenancy;
using Lola.ControlPlane;
using Lola.DataPlane;
using Lola.Infrastructure.Crypto;
using Shouldly;
using SQLitePCL;

namespace Lola.DataPlane.Tests;

/// M26 P2 (MPE-322) acceptance on a real SQLCipher tenant file:
/// CreditRepository credit/AVM rows round-trip through real SQL —
/// append-only lineage, newest-first, queryable late counts, per-app
/// scoping, raw vendor payloads confined to the tenant file.
[Collection("openbao")]
public sealed class CreditRepositoryTests(OpenBaoFixture fixture)
{
    static CreditRepositoryTests() =>
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_e_sqlcipher());

    private async Task<(CreditRepository Repo,
            Lola.Domain.Identity.TenantRecord Rec)> ProvisionAsync()
    {
        var db = new ControlPlaneDb(
            Path.Combine(fixture.DataDir, $"control-{Guid.NewGuid():N}.db"), TestDbKeys.ControlFileKeyHex);
        db.Migrate();
        var registry = new TenantRegistry(db, TestCrypto.Cipher, TestCrypto.Index);
        var cipher = new TransitFieldCipher(fixture.Transit);
        var svc = new TenantProvisioningService(
            registry, new TransitKeyManager(fixture.Transit),
            new TenantDbProvisioner(cipher), new StubServiceClients(),
            new TenantMigrationRunner(cipher, registry,
                new TenantMigrationTracker(db)),
            fixture.DataDir);
        var id = fixture.NewTenant();
        await svc.ProvisionAsync(new ProvisionRequest(id, id, "T"));
        var rec = (await registry.FindByIdAsync(id))!;
        return (new CreditRepository(new TenantConnectionFactory(cipher)),
            rec);
    }

    [Fact]
    public async Task Credit_reports_append_and_list_newest_first()
    {
        var (repo, rec) = await ProvisionAsync();
        using var _ = TenantContext.Use(TenantScope.From(rec));
        var first = await repo.AddReportAsync("app-1", "vo-1", 3,
            724, 731, 718, "FICO 10T", "VantageScore 4.0", "FICO 10T",
            724, "FICO 10T", 1, 2, 0, "{}", "<xml/>", "h1", "soft",
            "system:vendor-completion", default);
        await Task.Delay(5);
        var second = await repo.AddReportAsync("app-1", "vo-2", 2,
            null, 731, 718, null, "VantageScore 4.0", "FICO 10T",
            731, "VantageScore 4.0", 0, 1, 1, "{}", null, "h2", "hard",
            "system:vendor-completion", default);

        var rows = await repo.ListReportsAsync("app-1", default);
        rows.Count.ShouldBe(2);
        rows[0].ReportId.ShouldBe(second.ReportId);
        rows[1].ReportId.ShouldBe(first.ReportId);
        rows[0].RepresentativeScore.ShouldBe(731);
        rows[0].RepresentativeModel.ShouldBe("VantageScore 4.0");
        rows[0].Lates30.ShouldBe(0);
        rows[0].Lates60.ShouldBe(1);
        rows[0].Lates90.ShouldBe(1);
        rows[0].PullType.ShouldBe("hard");
        rows[1].PullType.ShouldBe("soft");
        rows[1].BureausCount.ShouldBe(3);
    }

    [Fact]
    public async Task Credit_reports_are_scoped_per_application()
    {
        var (repo, rec) = await ProvisionAsync();
        using var _ = TenantContext.Use(TenantScope.From(rec));
        await repo.AddReportAsync("app-1", null, 1, null, null, null,
            null, null, null, 700, "FICO 10T", 0, 0, 0, "{}", null,
            "h", "soft", "sys", default);
        await repo.AddReportAsync("app-2", null, 1, null, null, null,
            null, null, null, 710, "FICO 10T", 0, 0, 0, "{}", null,
            "h", "soft", "sys", default);

        (await repo.ListReportsAsync("app-1", default)).Count.ShouldBe(1);
        (await repo.ListReportsAsync("app-2", default)).Count.ShouldBe(1);
        (await repo.ListReportsAsync("app-9", default)).Count.ShouldBe(0);
    }

    [Fact]
    public async Task Avm_results_append_and_round_trip()
    {
        var (repo, rec) = await ProvisionAsync();
        using var _ = TenantContext.Use(TenantScope.From(rec));
        var first = await repo.AddResultAsync("app-1", "vo-1",
            512000m, 94m, 0.08m, "2026-11-14", "hcavm 1.0",
            "{\"raw\":true}", "h1", "system:vendor-completion", default);
        await Task.Delay(5);
        var second = await repo.AddResultAsync("app-1", "vo-2",
            520000m, 91m, null, "2026-11-20", "hcavm 1.0",
            null, "h2", "system:vendor-completion", default);

        var rows = await repo.ListResultsAsync("app-1", default);
        rows.Count.ShouldBe(2);
        rows[0].ResultId.ShouldBe(second.ResultId);
        rows[0].Value.ShouldBe(520000m);
        rows[0].Confidence.ShouldBe(91m);
        rows[0].ValuationDate.ShouldBe("2026-11-20");
        rows[0].Model.ShouldBe("hcavm 1.0");
        rows[1].Value.ShouldBe(512000m);
        first.ResultId.ShouldNotBe(second.ResultId);
    }
}
