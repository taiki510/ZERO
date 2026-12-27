using System.Globalization;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.Records.Issue1244Support;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 測定の項目の設定の画面（#531、リスクA。docs/specs/preinterview.md 15.8・15.9・17.5）のうち、API の受入試験。実装より先に qa が、実装者とは独立に書いた。
/// 変えた職員と日時（<c>lastChange</c>。17.5。実装は設定の画面の PR）と、書く3つの口の権限（V-MS-5）を確かめる。
/// 画面の試験は web/src/records/measurementItemSettings.acceptance.test.tsx、通し試験は web/e2e/measurement-items.e2e.ts。
/// 出てくる職員・項目・範囲はすべて架空。
/// </summary>
[Trait("Issue", "531")]
public sealed class Issue531MeasurementItemSettingsTests : RecordsTestBase
{
    private const string FirstName = "架空 管理一";
    private const string SecondName = "架空 管理二";

    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed record Clinic(TestTenant Tenant, Browser First, TestStaff FirstStaff, Browser Second, TestStaff SecondStaff);

    /// <summary>管理者が2人いる医療機関。</summary>
    private async Task<Clinic> ClinicAsync(string code = "kakuu-01", string first = FirstName, string second = SecondName, int slot = 0)
    {
        var tenant = await CreateTenantAsync(code, "架空の医療機関");
        var (a, staffA) = await LoginStaffAsync(tenant, $"test-user-{slot + 81}", first, Role.Admin);
        var (b, staffB) = await LoginStaffAsync(tenant, $"test-user-{slot + 82}", second, Role.Admin);
        return new Clinic(tenant, a, staffA, b, staffB);
    }

    /// <summary>履歴の、その revision の行の日時（UTC、マイクロ秒まで）。</summary>
    private Task<string> StoredChangedAtAsync(string itemId, int revision) => TextAsync(Root.Database,
        "SELECT to_char(changed_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US') FROM records.measurement_item_change WHERE item_id = @i AND revision = @r",
        ("i", Guid.Parse(itemId)), ("r", revision));

    /// <summary>一覧の <c>lastChange</c> が、その職員・その revision の履歴の行と同じで、ほかの項目を持たない。</summary>
    private async Task AssertLastChangeAsync(Browser reader, string itemId, TestStaff by, string displayName, int revision, string what)
    {
        var item = await ReadItemAsync(reader, itemId);
        Assert.Equal(revision, (int)item["revision"]!);
        var last = Assert.IsType<JsonObject>(item["lastChange"]);
        Assert.Equal(["changedAt", "changedBy"], last.Select(p => p.Key).Order(StringComparer.Ordinal));
        var person = Assert.IsType<JsonObject>(last["changedBy"]);
        Assert.Equal(["displayName", "staffId"], person.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.True((by.StaffId.ToString(), displayName) == ((string?)person["staffId"], (string?)person["displayName"]), $"{what}：変えた職員が違う：{person.ToJsonString(Readable)}");
        var at = DateTimeOffset.Parse((string)last["changedAt"]!, CultureInfo.InvariantCulture).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
        Assert.True(await StoredChangedAtAsync(itemId, revision) == at, $"{what}：日時が、履歴の第{revision}版の行と違う：{at}");
    }

    // ---------- 17.5：変えた職員と日時 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-106")]
    public async Task LastChange_is_the_admin_who_added_then_the_admin_who_changed_and_is_kept_when_a_change_is_refused()
    {
        var c = await ClinicAsync();
        var weight = (await AddStandardAsync(c.First))["body_weight"];
        var waist = await AddItemAsync(c.Second, "腹囲");
        await AssertLastChangeAsync(c.First, weight, c.FirstStaff, FirstName, 1, "標準の項目を足した後");
        await AssertLastChangeAsync(c.First, waist, c.SecondStaff, SecondName, 1, "医療機関の項目を足した後");

        // 読む人でなく、変えた人が出る
        var stale = PutBodyOf(await ReadItemAsync(c.First, weight));
        await ExpectAsync(await ChangeAsync(c.Second, weight, b => (b["rangeLow"], b["rangeHigh"]) = (JsonNode.Parse("10"), JsonNode.Parse("300"))), HttpStatusCode.OK, "範囲を変える");
        await AssertLastChangeAsync(c.First, weight, c.SecondStaff, SecondName, 2, "別の管理者が範囲を変えた後");
        await AssertLastChangeAsync(c.First, waist, c.SecondStaff, SecondName, 1, "変えていない項目");

        // 断られた変更（古い revision）では変わらない
        stale["displayOrder"] = 5;
        await ExpectProblemAsync(await c.First.SendAsync(HttpMethod.Put, $"{AdminItems}/{weight}", stale), HttpStatusCode.Conflict, "urn:zero:problem:measurement-item-revision-conflict");
        await AssertLastChangeAsync(c.First, weight, c.SecondStaff, SecondName, 2, "断られた後");

        // 使わない項目にも出る
        await SetActiveAsync(c.First, waist, false);
        await AssertLastChangeAsync(c.Second, waist, c.FirstStaff, FirstName, 2, "使わないにした後");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-106")]
    public async Task LastChange_comes_from_the_row_with_the_largest_revision_not_the_latest_time_and_is_null_without_history()
    {
        var c = await ClinicAsync();
        var weight = (await AddStandardAsync(c.First))["body_weight"];
        await ExpectAsync(await ChangeAsync(c.Second, weight, b => b["displayOrder"] = 61), HttpStatusCode.OK, "並び順を変える");
        var seeded = await AddItemAsync(c.First, "足囲");

        // 時計が戻った後の状態：古い版の行の日時が、新しい版より後になっている
        await AsBefore1244Async(Root.Database, "UPDATE records.measurement_item_change SET changed_at = changed_at + interval '1 day' WHERE item_id = @i AND revision = 1", ("i", Guid.Parse(weight)));
        await AssertLastChangeAsync(c.First, weight, c.SecondStaff, SecondName, 2, "古い版の日時が後");

        // 履歴の行がない項目（開発用の種で入れたもの）は null。欄がないのとは違う
        await AsBefore1244Async(Root.Database, "DELETE FROM records.measurement_item_change WHERE item_id = @i", ("i", Guid.Parse(seeded)));
        var item = await ReadItemAsync(c.First, seeded);
        Assert.True(item.ContainsKey("lastChange"), "履歴のない項目に lastChange の欄がない（null で返すはず）");
        Assert.Null(item["lastChange"]);
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-106")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Physician)]
    [InlineData(Role.Dietitian)]
    public async Task LastChange_is_not_returned_to_a_profession_without_settings_read(Role role)
    {
        // PR #1250 のセキュリティ R5：予診の入力のために項目を読む職員に、管理者の氏名・ID・変えた時刻を出さない
        var c = await ClinicAsync();
        var items = await AddStandardAsync(c.First);
        await ExpectAsync(await ChangeAsync(c.Second, items["body_weight"], b => b["displayOrder"] = 61), HttpStatusCode.OK, "並び順を変える");
        string[] secrets = ["lastChange", "changedBy", "changedAt", c.FirstStaff.StaffId.ToString(), c.SecondStaff.StaffId.ToString(), FirstName, SecondName];
        var (reader, _) = await LoginStaffAsync(c.Tenant, "test-user-71", "架空 読一", role);

        foreach (var path in new[] { "/api/measurement-items", "/api/measurement-items?includeInactive=true" })
        {
            // 対照：同じ照らしが、管理者の応答では全部当たる（空振りでない）
            var admin = await TextOfAsync(c.First, path);
            Assert.All(secrets, s => Assert.Contains(s, admin, StringComparison.OrdinalIgnoreCase));

            var text = await TextOfAsync(reader, path);
            Assert.Contains("体重", text, StringComparison.Ordinal);
            Assert.All(secrets, s => Assert.DoesNotContain(s, text, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-106")]
    public async Task LastChange_never_shows_a_staff_member_of_another_clinic()
    {
        var a = await ClinicAsync();
        var b = await ClinicAsync("kakuu-02", "架空 他院一", "架空 他院二", slot: 10);
        var mine = (await AddStandardAsync(a.First))["body_weight"];
        var theirs = (await AddStandardAsync(b.First))["body_weight"];
        await ExpectAsync(await ChangeAsync(b.Second, theirs, x => x["displayOrder"] = 61), HttpStatusCode.OK, "別の医療機関で変える");

        await AssertLastChangeAsync(a.Second, mine, a.FirstStaff, FirstName, 1, "自分の医療機関");
        await AssertLastChangeAsync(b.First, theirs, b.SecondStaff, "架空 他院二", 2, "別の医療機関");
        var text = await TextOfAsync(a.First, "/api/measurement-items?includeInactive=true");
        Assert.All(new[] { "他院", b.FirstStaff.StaffId.ToString(), b.SecondStaff.StaffId.ToString(), theirs }, s => Assert.DoesNotContain(s, text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>応答の生の本文と、日本語をそのまま読める形にした同じ本文（生の本文では \uXXXX になっていることがある）。</summary>
    private static async Task<string> TextOfAsync(Browser reader, string path)
    {
        using var response = await reader.GetAsync(path);
        var raw = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}：{(int)response.StatusCode}：{raw}");
        return raw + "\n" + JsonNode.Parse(raw)!.ToJsonString(Readable);
    }

    // ---------- V-MS-5：書く3つの口の権限（今の API で通る。画面を足しても開かないことの回帰） ----------

    [Theory]
    [Trait("Req", "REQ-106")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Physician)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    public async Task VMS5_a_profession_without_settings_manage_gets_403_from_all_three_writes_and_nothing_is_written(Role role)
    {
        var c = await ClinicAsync();
        var weight = (await AddStandardAsync(c.First))["body_weight"];
        await SetActiveAsync(c.First, weight, false); // 「標準の7つを足す」が、許されれば行を足す場面にする
        var (browser, _) = await LoginStaffAsync(c.Tenant, "test-user-71", "架空 読一", role);
        var body = PutBodyOf(await ReadItemAsync(c.First, weight));
        (body["active"], body["rangeLow"], body["rangeHigh"]) = (true, 10, 300);

        var before = await ItemsPrintAsync(Root.Database, c.Tenant.Id);
        await ExpectAsync(await browser.SendAsync(HttpMethod.Put, $"{AdminItems}/{weight}", body), HttpStatusCode.Forbidden, $"{role} の変更");
        await ExpectAsync(await browser.PostAsync(AdminItems, ItemBody("足囲")), HttpStatusCode.Forbidden, $"{role} の追加");
        await ExpectAsync(await browser.PostAsync($"{AdminItems}/standard", new JsonObject()), HttpStatusCode.Forbidden, $"{role} の標準の追加");
        Assert.True(before == await ItemsPrintAsync(Root.Database, c.Tenant.Id), "断ったのに、項目・変更の履歴・監査のどれかが変わった");

        // 対照：同じ本文が、管理者なら通る（本文の誤りで断られていたのではない）
        await ExpectAsync(await c.First.SendAsync(HttpMethod.Put, $"{AdminItems}/{weight}", body.DeepClone()), HttpStatusCode.OK, "管理者の変更");
        await ExpectAsync(await c.First.PostAsync(AdminItems, ItemBody("足囲")), HttpStatusCode.Created, "管理者の追加");
        await SetActiveAsync(c.First, weight, false);
        Assert.Equal(1, (int)(await ExpectAsync(await c.First.PostAsync($"{AdminItems}/standard", new JsonObject()), HttpStatusCode.OK, "管理者の標準の追加"))["added"]!);
    }
}
