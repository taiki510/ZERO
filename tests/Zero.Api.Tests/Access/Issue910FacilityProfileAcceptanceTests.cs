using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 医療機関の届け出た情報の記録と読み（#910、PS-27、設計メモ docs/specs/prescription-slips.md の 3.10・5.7・8.2・9.1・9.2）。
/// 実装前の受入テスト（qa が実装より先に書いた）。PS-27 のうち「医療機関の情報がない医療機関では刷れない」は処方箋の発行（M3-12c）の試験で確かめる。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "910")]
public sealed class Issue910FacilityProfileAcceptanceTests : Issue910FacilityProfileTestBase
{
    private const string Recorded = "facility.profile_recorded";

    [Fact]
    [Trait("Req", "REQ-511")]
    [Trait("Hazard", "HZ-566")]
    public async Task PS27_without_a_version_the_read_is_404_and_the_admin_records_version_1_then_2_and_reads_the_latest()
    {
        var w = await WorldAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await w.AdminA.GetAsync(ProfileApi)).StatusCode);

        var v1 = ProfileA(1);
        var v2 = ProfileA(2) with { Phone = null }; // 電話は省ける（5.7）
        var request1 = Guid.NewGuid();
        await RecordOkAsync(w.AdminA, v1, 0, request1);
        AssertShows(await CurrentTextAsync(w.AdminA), v1, "版1の後の読み");

        await RecordOkAsync(w.AdminA, v2, 1);
        var latest = await CurrentTextAsync(w.AdminA);
        AssertShows(latest, v2, "版2の後の読み");
        Assert.DoesNotContain(v1.Name, latest, StringComparison.Ordinal); // 今の版は版2だけ（医療機関コード・都道府県番号は版1と同じ値なので照らさない）
        Assert.DoesNotContain(v1.Address, latest, StringComparison.Ordinal);
        Assert.DoesNotContain(v1.Phone!, latest, StringComparison.Ordinal);

        // DB：版は 1・2 の追記で、版1は書き換わっていない。記録した職員・頼みの ID・値が版ごとに残る（5.7）
        Assert.Equal(2, await CountVersionsAsync(w.A));
        Assert.Equal(1, await CountAdminAsync($"""
            SELECT count(*) FROM {Table} WHERE tenant_id = @t AND version = 1 AND prev_version IS NULL AND name = @n AND address = @a AND phone = @p
              AND prefecture_code = '13' AND institution_code = '0000001' AND recorded_by = @s AND request_id = @r AND recorded_at IS NOT NULL
            """, ("t", w.A.Id), ("n", v1.Name), ("a", v1.Address), ("p", v1.Phone!), ("s", w.AdminAStaff.StaffId), ("r", request1)));
        Assert.Equal(1, await CountAdminAsync($"""
            SELECT count(*) FROM {Table} WHERE tenant_id = @t AND version = 2 AND prev_version = 1 AND name = @n AND phone IS NULL AND recorded_by = @s
            """, ("t", w.A.Id), ("n", v2.Name), ("s", w.AdminAStaff.StaffId)));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-511")]
    public async Task PS27_only_the_admin_can_read_or_record_and_a_refused_request_writes_nothing()
    {
        var w = await WorldAsync();
        foreach (var (who, browser) in new[] { ("医師", w.Physician), ("看護師", w.Nurse), ("管理栄養士", w.Dietitian), ("医事職員", w.Clerk) })
        {
            Assert.True(HttpStatusCode.Forbidden == (await RecordAsync(browser, ProfileA(1), 0)).StatusCode, $"{who}が記録できた");
            Assert.True(HttpStatusCode.Forbidden == (await browser.GetAsync(ProfileApi)).StatusCode, $"{who}が読めた");
        }

        // 未認証は 401、偽造リクエスト対策のトークンのない書き込みは 400（口ごとに置く。lessons の受入テスト (4)）
        var anonymous = NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(ProfileApi)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RecordAsync(anonymous, ProfileA(1), 0)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.AdminA.SendAsync(HttpMethod.Post, VersionsApi, Body(ProfileA(1), 0), withAntiforgery: false)).StatusCode);

        Assert.Equal(0, await CountVersionsAsync(w.A));
        Assert.Equal(0, await CountAuditAsync(w.A, Recorded, null));

        // 比べるため：管理者は記録できる（拒んだのが権限のためで、本文の誤りではない）
        await RecordOkAsync(w.AdminA, ProfileA(1), 0);
        Assert.Equal(1, await CountVersionsAsync(w.A));
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    public async Task PS27_an_expected_version_that_is_not_the_current_one_is_409_without_the_stored_values_and_writes_nothing()
    {
        var w = await WorldAsync();
        var v1 = ProfileA(1);
        await RecordOkAsync(w.AdminA, v1, 0);
        var before = await VersionRowsAsync(w.A);

        foreach (var stale in new[] { 0, 2 })
        {
            var response = await RecordAsync(w.AdminA, ProfileA(9), stale);
            var text = await response.Content.ReadAsStringAsync(Ct);
            await AssertProblemAsync(response, HttpStatusCode.Conflict, "facility-profile-version-conflict");
            Assert.DoesNotContain(v1.Name, text, StringComparison.Ordinal); // 書き込みの 409 は中身を返さない（8.2）
            Assert.DoesNotContain(v1.Address, text, StringComparison.Ordinal);
        }

        Assert.Equal(before, await VersionRowsAsync(w.A));
        Assert.Equal(1, await CountAuditAsync(w.A, Recorded, null));
        AssertShows(await CurrentTextAsync(w.AdminA), v1, "競合の後も版1のまま");
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    public async Task PS27_resending_the_same_request_id_returns_the_same_version_and_changing_its_content_is_409_request_id_reused()
    {
        var w = await WorldAsync();
        var request = Guid.NewGuid();
        var v1 = ProfileA(1);
        await RecordOkAsync(w.AdminA, v1, 0, request);
        var before = await VersionRowsAsync(w.A);

        // 二度押し・結果が分からないときの送り直し：同じ中身なら 200 で同じ版、行も監査も増えない
        var again = await RecordAsync(w.AdminA, v1, 0, request);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(before, await VersionRowsAsync(w.A));
        Assert.Equal(1, await CountAuditAsync(w.A, Recorded, null));

        // 同じ頼みの ID で中身（名称・期待の版）を変えると 409 request-id-reused
        await AssertProblemAsync(await RecordAsync(w.AdminA, v1 with { Name = "架空甲内科〈別〉" }, 0, request), HttpStatusCode.Conflict, "request-id-reused");
        await AssertProblemAsync(await RecordAsync(w.AdminA, v1, 1, request), HttpStatusCode.Conflict, "request-id-reused");
        Assert.Equal(before, await VersionRowsAsync(w.A));
        var current = await CurrentTextAsync(w.AdminA);
        AssertShows(current, v1, "送り直しの後も版1のまま");
        Assert.DoesNotContain("架空甲内科〈別〉", current, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    public async Task PS27_two_first_records_sent_at_the_same_time_leave_one_version_and_the_other_is_409()
    {
        var w = await WorldAsync();
        var second = w.AdminA.CopyCookies();
        var results = await Task.WhenAll(RecordAsync(w.AdminA, ProfileA(1), 0), RecordAsync(second, ProfileA(2), 0));

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.Conflict],
            results.Select(r => r.StatusCode).OrderBy(s => (int)s).ToArray());
        Assert.Equal(1, await CountVersionsAsync(w.A));
        Assert.Equal(1, await CountAuditAsync(w.A, Recorded, null));
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    [Trait("Hazard", "HZ-566")]
    public async Task PS27_malformed_values_unknown_fields_and_missing_fields_are_400_and_nothing_is_written()
    {
        var w = await WorldAsync();
        var longName = new string('架', 101);
        var longAddress = new string('架', 201);
        (string Field, JsonNode? Value, string Why)[] cases =
        [
            ("prefectureCode", "48", "都道府県番号 48（47 まで）"),
            ("prefectureCode", "00", "都道府県番号 00"),
            ("prefectureCode", "1", "都道府県番号 1桁"),
            ("prefectureCode", "13\n", "都道府県番号の末尾の改行"),
            ("institutionCode", "000001", "医療機関コード 6桁"),
            ("institutionCode", "00000001", "医療機関コード 8桁"),
            ("institutionCode", "0000001\n", "医療機関コードの末尾の改行（.NET の $ と改行。5.7）"),
            ("institutionCode", "000000a", "医療機関コードに数字でない文字"),
            ("institutionCode", "０００００01", "医療機関コードに全角の数字"),
            ("name", "架空甲内科\u0007", "名称の制御文字"),
            ("name", "架空甲\n内科", "名称の改行"),
            ("name", "架空甲​内科", "名称の書式の文字（patients.md 4.3 の共通の拒否）"),
            ("name", "", "名称が空"),
            ("name", "　 ", "名称が空白だけ"),
            ("name", longName, "名称が101文字"),
            ("address", "", "所在地が空"),
            ("address", longAddress, "所在地が201文字"),
            ("address", "架空県\u0007甲市", "所在地の制御文字"),
            ("phone", "0001001000", "電話にハイフンがない"),
            ("phone", "000-1001-0001\n", "電話の末尾の改行"),
            ("phone", "000-1001-00011", "電話の最後の区切りが5桁"),
            ("expectedVersion", -1, "期待の版が負"),
            ("requestId", "not-a-uuid", "頼みの ID が uuid でない"),
            ("unexpected", "x", "知らない項目（8.2）"),
            ("scoreTableCode", "1", "点数表番号は持たない（3.10。知らない項目として拒む）"),
        ];

        foreach (var (field, value, why) in cases)
        {
            var body = Body(ProfileA(1), 0);
            body[field] = value?.DeepClone();
            var response = await RecordAsync(w.AdminA, body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{why} が {(int)response.StatusCode}");
        }

        foreach (var missing in new[] { "name", "address", "prefectureCode", "institutionCode", "requestId", "expectedVersion" })
        {
            var body = Body(ProfileA(1), 0);
            body.Remove(missing);
            Assert.True((await RecordAsync(w.AdminA, body)).StatusCode == HttpStatusCode.BadRequest, $"{missing} がなくても通った");
        }

        Assert.Equal(0, await CountVersionsAsync(w.A));
        Assert.Equal(0, await CountAuditAsync(w.A, Recorded, null));

        // 比べるため：境界の内側（100文字の名称・200文字の所在地・都道府県番号 47・01、2桁と5桁の電話の区切り）は通る
        await RecordOkAsync(w.AdminA, new Profile(new string('架', 100), new string('架', 200), "00-0-000", "47", "0000001"), 0);
        await RecordOkAsync(w.AdminA, new Profile("架空甲内科〈境〉", "架空県甲市", "00000-0000-0000", "01", "0000001"), 1);
        Assert.Equal(2, await CountVersionsAsync(w.A));
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Req", "NFR-017-1")]
    public async Task PS27_recording_leaves_one_facility_profile_recorded_audit_on_the_version_without_the_name_address_or_phone()
    {
        var w = await WorldAsync();
        var v1 = ProfileA(1);
        await RecordOkAsync(w.AdminA, v1, 0);
        var versionId = await VersionIdAsync(w.A, 1);

        Assert.Equal(1, await CountAuditAsync(w.A, Recorded, null));
        Assert.Equal(1, await CountAdminAsync("""
            SELECT count(*) FROM audit.audit_entry
            WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a AND target_type = 'facility_profile_version' AND target_id = @v AND patient_id IS NULL
            """, ("t", w.A.Id), ("a", Recorded), ("v", versionId)));
        Assert.False(await AuditRowsContainAsync(w.A, v1.Name), "監査に名称が入った（9.2）");
        Assert.False(await AuditRowsContainAsync(w.A, v1.Address), "監査に所在地が入った（9.2）");
        Assert.False(await AuditRowsContainAsync(w.A, v1.Phone!), "監査に電話が入った（9.2）");
        AssertLogsDoNotContain(v1.Name, v1.Address, v1.Phone!);

        // 2つ目の版も1件ずつ。監査は B の医療機関には残らない
        await RecordOkAsync(w.AdminA, ProfileA(2), 1);
        Assert.Equal(2, await CountAuditAsync(w.A, Recorded, null));
        Assert.Equal(1, await CountAdminAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND target_id = @v",
            ("t", w.A.Id), ("a", Recorded), ("v", await VersionIdAsync(w.A, 2))));
        Assert.Equal(0, await CountAuditAsync(w.B, Recorded, null));
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    [Trait("Req", "NFR-017-1")]
    public async Task PS27_when_the_audit_cannot_be_written_the_version_is_not_recorded_and_the_same_request_can_be_sent_again()
    {
        var w = await WorldAsync();
        var request = Guid.NewGuid();
        HttpResponseMessage stopped;
        await using (await HoldAuditLockAsync(w.A)) // 監査に書けない間（途中で止まる）
        {
            stopped = await RecordAsync(w.AdminA, ProfileA(1), 0, request);
        }

        Assert.NotEqual(HttpStatusCode.Created, stopped.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, stopped.StatusCode);
        Assert.Equal(0, await CountVersionsAsync(w.A)); // 版と監査が片方だけ残らない
        Assert.Equal(0, await CountAuditAsync(w.A, Recorded, null));

        await RecordOkAsync(w.AdminA, ProfileA(1), 0, request); // 同じ頼みの ID で送り直せる
        Assert.Equal(1, await CountVersionsAsync(w.A));
        Assert.Equal(1, await CountAuditAsync(w.A, Recorded, null));
    }
}
