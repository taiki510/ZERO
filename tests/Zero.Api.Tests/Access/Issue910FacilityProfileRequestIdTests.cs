using System.Net;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 頼みの ID（requestId）の送り直しの照合の範囲（#910、PS-27・PS-29、設計メモ docs/specs/prescription-slips.md 8.2）。
/// 受入テストの PR #914 のセキュリティの実装前の確かめが「実装のPRで足すとよいもの」とした2つを、実装の PR で足した（開発担当が書いた）。
/// <list type="bullet">
/// <item>照合は医療機関ごと：B の管理者が A の使った頼みの ID で記録すると、B の版1として 201 になる（A の版を 200 で返さない・409 にしない）。
///   照合の読みを照会の共通フィルタを外して書くなどの誤りを、API の側からも見られるようにする。</item>
/// <item>8.2 の「同じ職員の同じ requestId」：同じ医療機関の別の管理者が同じ頼みの ID を使うと、中身が同じでも 409 request-id-reused で、
///   前の版（別の職員の記録）を返さず、何も書かない（実装の判断。DB の一意は医療機関ごとなので、別の職員の同じ ID で新しい版も作れない）。</item>
/// </list>
/// </summary>
[Trait("Issue", "910")]
public sealed class Issue910FacilityProfileRequestIdTests : Issue910FacilityProfileTestBase
{
    private const string Recorded = "facility.profile_recorded";

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("Req", "REQ-511")]
    public async Task PS29_another_tenants_admin_reusing_this_tenants_request_id_records_its_own_version_1()
    {
        var w = await WorldAsync();
        var request = Guid.NewGuid();
        await RecordOkAsync(w.AdminA, ProfileA(1), 0, request);
        var beforeA = await VersionRowsAsync(w.A);

        // B の管理者が、A と同じ頼みの ID・A と同じ期待の版（0）で B の値を送る：B の版1として 201（A の版の 200・request-id-reused の 409 にならない）
        var response = await RecordAsync(w.AdminB, ProfileB(1), 0, request);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"B の記録が {(int)response.StatusCode}");
        AssertDoesNotShow(StringValuesOf(System.Text.Json.Nodes.JsonNode.Parse(text)), ProfileA(1), "B の 201 に A の値");
        Assert.Equal(1, await CountAdminAsync($"SELECT count(*) FROM {Table} WHERE tenant_id = @t AND version = 1 AND request_id = @r AND name = @n",
            ("t", w.B.Id), ("r", request), ("n", ProfileB(1).Name)));
        Assert.Equal(beforeA, await VersionRowsAsync(w.A));
        Assert.Equal(1, await CountAuditAsync(w.B, Recorded, null));

        // B の送り直しは B の版1を 200 で返し、A の値は出ない
        var again = await RecordAsync(w.AdminB, ProfileB(1), 0, request);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var againText = StringValuesOf(await JsonOf(again));
        AssertShows(againText, ProfileB(1), "B の送り直し");
        AssertDoesNotShow(againText, ProfileA(1), "B の送り直しに A の値");
        Assert.Equal(1, await CountVersionsAsync(w.B));
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    public async Task PS27_another_admin_of_the_same_tenant_reusing_a_request_id_is_409_request_id_reused_and_writes_nothing()
    {
        var w = await WorldAsync();
        var (otherAdmin, _) = await LoginAsStaffAsync(w.A, "test-admin-03", "試験 管理者三", Role.Admin);
        var request = Guid.NewGuid();
        var v1 = ProfileA(1);
        await RecordOkAsync(w.AdminA, v1, 0, request);
        var before = await VersionRowsAsync(w.A);

        // 中身も期待の版も同じでも、別の職員なら送り直しとみなさない（8.2 の「同じ職員の」）。前の版の中身は返さない
        var same = await RecordAsync(otherAdmin, v1, 0, request);
        var sameText = await same.Content.ReadAsStringAsync(Ct);
        await AssertProblemAsync(same, HttpStatusCode.Conflict, "request-id-reused");
        Assert.DoesNotContain(v1.Name, sameText, StringComparison.Ordinal);
        Assert.DoesNotContain(v1.Address, sameText, StringComparison.Ordinal);

        // 次の版として送っても（期待の版 1）、同じ頼みの ID なら 409 で、版2は作られない
        await AssertProblemAsync(await RecordAsync(otherAdmin, ProfileA(2), 1, request), HttpStatusCode.Conflict, "request-id-reused");

        Assert.Equal(before, await VersionRowsAsync(w.A));
        Assert.Equal(1, await CountAuditAsync(w.A, Recorded, null));

        // 比べるため：別の頼みの ID なら、別の管理者も次の版を記録できる
        await RecordOkAsync(otherAdmin, ProfileA(2), 1);
        Assert.Equal(2, await CountVersionsAsync(w.A));
    }
}
