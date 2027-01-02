using System.Globalization;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Portability;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 取り込みを1つのトランザクションにしたこと（#1634）の、実装者の試験。受入試験（Issue1634Import…Tests）が確かめない、次のことを確かめる
/// （docs/specs/tenant-import-retry.md。実装前の確かめの推奨の2件と、時計の幅の部品の境目）。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1634")]
public sealed class Issue1634ImportImplementationTests : Issue1634ImportRetryTestBase
{
    /// <summary>
    /// 有効にするのは取り込んだ医療機関だけ（T8）。使用中の医療機関だけが隣にあると、有効にする更新が相手を絞り忘れても何も変わらないので、無効の医療機関 D を置く。
    /// </summary>
    [Fact]
    [Trait("Req", "NFR-043")]
    [Trait("Req", "NFR-015")]
    [Trait("Hazard", "HZ-302")]
    public async Task ASuccessfulImport_DoesNotActivateOrChangeAnotherInactiveClinic()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var d = await SeedScenarioAsync("kakuu-04", "架空第四クリニック", MarkerC, 40);
        var folder = await ExportOkAsync(a.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(d.Tenant));
        Assert.Equal(0, (await RunAsync(target.Database, "", "--deactivate-tenant", d.Tenant.Code)).Exit);
        Assert.Equal("inactive", await StatusAsync(target.Database, d.Tenant.Id));
        var before = await WholeDatabaseAsync(target.Database);

        await ImportOkAsync(target, folder);

        await AssertImportedAsync(target, a.Tenant.Id);
        Assert.Equal("inactive", await StatusAsync(target.Database, d.Tenant.Id));
        AssertOnlyRowsOfTenantWereAdded(before, await WholeDatabaseAsync(target.Database), a.Tenant.Id);
    }

    /// <summary>DB 以外の例外で止まっても、何も残らず、例外の本文（値を含みうる）が出力にも取り込みの記録にも出ない（8節）。</summary>
    [Fact]
    [Trait("Req", "NFR-043")]
    [Trait("Hazard", "HZ-317")]
    public async Task AFailureThatIsNotFromTheDatabase_LeavesNothingAndItsTextIsShownNowhere()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);
        var target = await NewTargetAsync();
        var before = await WholeDatabaseAsync(target.Database);

        var (exit, output) = await ImportWithAsync(target, folder, Before("records", (_, _) => throw new InvalidOperationException($"{FailureText} 架空　太郎")));

        Assert.Equal(1, exit);
        Assert.Contains("規則 import.interrupted", output, StringComparison.Ordinal);
        Assert.Contains(RolledBack, output, StringComparison.Ordinal);
        AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), "DB 以外の例外の後");
        AssertOneImport(await EventsAsync(target.Database), folder, s.Tenant.Id, "failed", "import.interrupted");
        await AssertNoContentLeaksAsync(target, s, output);

        // 規則で拒んだときは、拒んだ行と規則に続けて、取り消したことと、やり直せることを1つの文章で出す（8節）
        var tampered = Clone(folder);
        TamperAttendingPhysician(tampered, s);
        var (refusedExit, refused) = await ImportAsync(target, tampered);
        Assert.Equal(1, refusedExit);
        Assert.Contains($"規則 role.not_held_at_time に反しています。{RolledBack}。原因を直せば、同じ DB でもう一度取り込めます。", refused, StringComparison.Ordinal);

        await ImportOkAsync(target, folder);
        await AssertImportedAsync(target, s.Tenant.Id);
    }

    /// <summary>
    /// 保険を確かめた日が昔の日付でも、製品が受け付けて書き出したものは取り込める。日本に夏時間があった年の始まりの日（下の4日）は 0:00 がなく、
    /// その日の 0:00 を UTC に直すと例外になって、医療機関の全体が入らなくなる（PR #1665 の M1）。生年月日を誤って入れた場面で起こる。
    /// </summary>
    [Fact]
    [Trait("Req", "NFR-043")]
    [Trait("Hazard", "HZ-317")]
    public async Task AnInsuranceCheckedOnADayWithoutMidnightOrTheEarliestDay_IsImportedWithoutUsingTheTolerance()
    {
        string[] days = ["0001-01-01", "1948-05-02", "1949-04-03", "1950-05-07", "1951-05-06"];
        // 前提：4日とも、日本の 0:00 がない（時間帯のデータが違う環境で、空振りに気づけるように）
        var japan = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        Assert.All(days[1..], d => Assert.True(japan.IsInvalidTime(DateTime.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture)), d));

        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        _ = await CreateStaffAsync(tenant, "test-admin-01", "試験 管理者一", Role.Admin); // 管理者のいない書き出しは別の規則で拒まれる
        var (clerk, _) = await LoginStaffAsync(tenant, "test-user-01", "架空 事務一", Role.Clerk);
        var patient = (await RegisterOkAsync(clerk, Person(1))).Id;
        async Task<string> PostAsync(string path, JsonObject body)
        {
            using var response = await clerk.PostAsync($"{Api}/{patient}/insurances{path}", body);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{path}：{(int)response.StatusCode} {text}");
            return text;
        }

        var insurance = (string)JsonNode.Parse(await PostAsync("", new JsonObject
        {
            ["patientId"] = patient, ["requestId"] = Guid.NewGuid().ToString(), ["kind"] = "medical", ["insurerNumber"] = "06000118", ["insuredSymbol"] = "カクウ３",
            ["insuredNumber"] = "3101", ["insuredBranch"] = "00", ["insuredRelationship"] = "insured", ["validFrom"] = "2026-04-01", ["validTo"] = null,
        }))!["insuranceId"]!;
        foreach (var day in days)
        {
            await PostAsync($"/{insurance}/verifications", new JsonObject
            {
                ["patientId"] = patient, ["requestId"] = Guid.NewGuid().ToString(), ["verifiedOn"] = day, ["method"] = "insurance_card",
            });
        }

        var folder = await ExportOkAsync(tenant);
        Assert.Equal(days, RowsOf(folder, "patients/insurance_verification.ndjson").Select(r => (string?)r["verifiedOn"]).Order(StringComparer.Ordinal)); // 前提：書き出しに、この5日がそのまま入っている
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("patients.insurance_verified_on_after_recorded", output, StringComparison.Ordinal); // 幅で通した行に数えない
        await AssertImportedAsync(target, tenant.Id); // 確かめの行も、元の DB と取り込み先で同じ
    }

    /// <summary>幅の部品：境目、覚える行、案内するかどうか。DB を使わない。</summary>
    [Fact]
    [Trait("Req", "NFR-043")]
    [Trait("Hazard", "HZ-303")]
    public void TheTolerance_AcceptsUpToItsWidthAndGuidesOnlyWhenWideningWouldPassEveryCheckOfTheRow()
    {
        static PortableRowSource Row(int line, string field = "confirmedBy") => new("records/version.ndjson", line, field, "role.not_held_at_time", null);
        static PortableImportException Refusal(int line, string? field = "confirmedBy") => new("records/version.ndjson", line, field, "role.not_held_at_time");
        var ten = TimeSpan.FromMinutes(10);
        var tolerance = new ImportClockTolerance();

        Assert.True(tolerance.Accepts(Row(1), TimeSpan.Zero)); // 幅がなくても満たす行は、知らせに数えない
        Assert.Empty(tolerance.AcceptedByDefault());
        Assert.True(tolerance.Accepts(Row(2), ten));
        Assert.Equal([("role.not_held_at_time", 1)], tolerance.AcceptedByDefault());
        Assert.False(tolerance.Accepts(Row(3), ten + Microsecond));
        Assert.True(tolerance.WouldAcceptIfWidened(Refusal(3)));
        Assert.False(tolerance.WouldAcceptIfWidened(Refusal(3, "attendingPhysician"))); // 拒んだ項目が違えば、幅の話ではない
        Assert.False(tolerance.Accepts(Row(4), ImportClockTolerance.Maximum + Microsecond));
        Assert.False(tolerance.Accepts(Row(5), null));
        Assert.False(tolerance.WouldAcceptIfWidened(Refusal(4)));
        Assert.False(tolerance.WouldAcceptIfWidened(Refusal(5)));

        // 同じ行に、広げても満たせない確かめがあれば、広げる案内をしない（広げて流し直しても通らない）
        Assert.False(tolerance.Accepts(Row(6), ten + ten));
        Assert.False(tolerance.Accepts(Row(6, "orderedBy"), null));
        Assert.False(tolerance.WouldAcceptIfWidened(Refusal(6)));

        // 広げると、既定では拒んだ行だけを1行ずつ知らせる
        var widened = new ImportClockTolerance(ImportClockTolerance.MaximumMinutes);
        Assert.True(widened.Accepts(Row(7), ten));
        Assert.True(widened.Accepts(Row(8), ten + Microsecond));
        Assert.Equal([8], widened.AcceptedByWidening().Select(r => r.Line));
        Assert.Equal([("role.not_held_at_time", 1)], widened.AcceptedByDefault());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImportClockTolerance(9));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImportClockTolerance(1441));
    }
}
