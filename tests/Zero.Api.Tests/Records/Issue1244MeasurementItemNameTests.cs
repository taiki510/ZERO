using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.Records.Issue1244Support;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 測定の項目の名前の変更を断り、作るとき・「使う」に戻すときの名前を確かめる API（#1244、リスクA。docs/specs/preinterview.md 17.2〜17.4 の PI-20・PI-21・PI-24・PI-25）の
/// 受入試験。実装より先に qa が書いた（実装の PR で Status=Pending を外す）。DB の守りは Issue1244MeasurementItemNameDatabaseTests、過去の予診の表示は
/// Issue1244PastNameDisplayTests、書き出し・取り込みは Issue1244MeasurementItemNameExportTests。
///
/// 設計メモが決めていないので試験にしていないこと（PR の本文にも書いた）：相手が使っている標準の項目のとき 409 に itemId が付くか、異体字セレクタ・ハングルの埋め草の扱い、
/// 名前が標準と違う標準の種類の項目を「使う」に戻すときに名前を照らすか、名前の照らしのロックがほかの医療機関を待たせないか。
/// </summary>
[Trait("Issue", "1244")]
public sealed class Issue1244MeasurementItemNameTests : RecordsTestBase
{
    private const string Waist = "腹囲";
    private const string WaistStanding = "腹囲（立位）";

    /// <summary>標準の7つの名前（設計メモ 5.2 の表。実装の定数は読まない）。</summary>
    private static readonly (string Kind, string Name, string Unit, int Places)[] Standard =
    [
        ("systolic_bp", "血圧（上）", "mm[Hg]", 0), ("diastolic_bp", "血圧（下）", "mm[Hg]", 0), ("pulse_rate", "脈拍", "/min", 0), ("body_temperature", "体温", "Cel", 1),
        ("body_height", "身長", "cm", 1), ("body_weight", "体重", "kg", 1), ("spo2", "SpO2", "%", 0),
    ];

    private sealed record Clinic(TestTenant Tenant, Browser Admin, TestStaff AdminStaff, Dictionary<string, string> Items);

    /// <summary>管理者1人の医療機関。standard が false なら、標準の項目を1つも足さない。</summary>
    private async Task<Clinic> ClinicAsync(string code = "kakuu-01", int slot = 0, bool standard = true)
    {
        var tenant = await CreateTenantAsync(code, "架空の医療機関");
        var (admin, staff) = await LoginStaffAsync(tenant, $"test-user-{slot + 91}", "架空 管理一", Role.Admin);
        return new Clinic(tenant, admin, staff, standard ? await AddStandardAsync(admin) : []);
    }

    private Task<string> PrintAsync(Clinic c) => ItemsPrintAsync(Root.Database, c.Tenant.Id);

    /// <summary>断られる操作：前後で、項目・変更の履歴の全列と監査の件数が変わらない。操作は関数で受け取る（始まった要求を渡さない）。</summary>
    private async Task<JsonNode> RefusedAsync(Clinic c, HttpStatusCode status, string? type, string what, Func<Task<HttpResponseMessage>> action)
    {
        var before = await PrintAsync(c);
        var response = await action();
        var json = type is null ? await ExpectAsync(response, status, what) : await ExpectProblemAsync(response, status, type, what);
        Assert.True(before == await PrintAsync(c), $"{what}：断ったのに、項目・変更の履歴・監査のどれかが変わった");
        return json;
    }

    private static StringContent Raw(string json) => new(json, Encoding.UTF8, "application/json");

    // ---------- PI-20：名前の変更を断る（#1244 の受入条件1・2・3） ----------

    [Theory]
    [Trait("Req", "PI-20")]
    [Trait("Hazard", "HZ-188")]
    [InlineData("body_weight", "体重（着衣）")]
    [InlineData("body_weight", "腹囲")]
    [InlineData("body_weight", "体重 ")]
    [InlineData("body_weight", "　体重")]
    [InlineData("body_weight", "体\u200b重")]
    [InlineData("spo2", "spo2")]
    [InlineData("spo2", "ＳｐＯ２")]
    [InlineData("systolic_bp", "血圧(上)")]
    [InlineData(Waist, WaistStanding)]
    [InlineData(Waist, " 腹囲")]
    [InlineData(Waist, "腹囲\t")]
    [InlineData(Waist, "体重")]
    [InlineData(Waist, "")]
    [InlineData(Waist, "この名前は四十文字を超える長さなので新しく足すときにも使えないが変更でも名前の違いとして断られるはずです")]
    public async Task PI20_put_refuses_any_other_name_of_a_standard_or_own_item_with_field_name_and_writes_nothing(string target, string name)
    {
        var c = await ClinicAsync();
        var item = c.Items.TryGetValue(target, out var standard) ? standard : await AddItemAsync(c.Admin, Waist);

        // 名前だけ
        var refused = await RefusedAsync(c, HttpStatusCode.BadRequest, ImmutableField, "名前だけ", () => RenameAsync(c.Admin, item, name));
        Assert.Equal("name", (string?)refused["field"]);

        // 正しい範囲・並び順・使わないと一緒でも、どれも保存しない（一部だけ通さない）
        refused = await RefusedAsync(c, HttpStatusCode.BadRequest, ImmutableField, "ほかの正しい変更と一緒", () => ChangeAsync(c.Admin, item, b =>
            (b["name"], b["displayOrder"], b["active"], b["rangeLow"], b["rangeHigh"]) = (name, 5, false, 1, 200)));
        Assert.Equal("name", (string?)refused["field"]);

        // 使わない項目でも同じ
        await SetActiveAsync(c.Admin, item, false);
        await RefusedAsync(c, HttpStatusCode.BadRequest, ImmutableField, "使わない項目", () => RenameAsync(c.Admin, item, name));
    }

    [Theory]
    [Trait("Req", "PI-20")]
    [Trait("Hazard", "HZ-188")]
    [InlineData("body_weight")]
    [InlineData(Waist)]
    public async Task PI20_put_with_the_same_name_still_changes_range_order_and_active(string target)
    {
        var c = await ClinicAsync();
        var name = target == Waist ? Waist : "体重";
        var item = target == Waist ? await AddItemAsync(c.Admin, Waist) : c.Items[target];

        var ranged = await ExpectAsync(await ChangeAsync(c.Admin, item, b => (b["rangeLow"], b["rangeHigh"]) = (JsonNode.Parse("10.5"), JsonNode.Parse("200.5"))), HttpStatusCode.OK, "範囲");
        Assert.Equal((name, "10.5", "200.5", 2), ((string)ranged["name"]!, (string)ranged["rangeLow"]!, (string)ranged["rangeHigh"]!, (int)ranged["revision"]!));
        var ordered = await ExpectAsync(await ChangeAsync(c.Admin, item, b => b["displayOrder"] = 7), HttpStatusCode.OK, "並び順");
        Assert.Equal((name, 7, "10.5", 3), ((string)ordered["name"]!, (int)ordered["displayOrder"]!, (string)ordered["rangeLow"]!, (int)ordered["revision"]!));
        await SetActiveAsync(c.Admin, item, false);
        Assert.False((bool)(await ReadItemAsync(c.Admin, item))["active"]!);
        await SetActiveAsync(c.Admin, item, true);
        Assert.True((bool)(await ReadItemAsync(c.Admin, item))["active"]!);

        Assert.Equal($"created:{name}:1,updated:{name}:2,updated:{name}:3,updated:{name}:4,updated:{name}:5", await HistoryAsync(Root.Database, item));
    }

    /// <summary>判定の順（17.2）：項目がない（404）→ 変えられない欄（400）→ 本文の形（400）→ revision（409）→ 標準の種類の重なり（409）。</summary>
    [Fact]
    [Trait("Req", "PI-20")]
    [Trait("Hazard", "HZ-188")]
    public async Task PI20_a_changed_name_is_refused_before_the_shape_the_revision_and_the_standard_kind_and_after_the_missing_item()
    {
        var c = await ClinicAsync();
        var item = c.Items["body_weight"];

        await RefusedAsync(c, HttpStatusCode.BadRequest, ImmutableField, "古い revision", () => ChangeAsync(c.Admin, item, b => (b["name"], b["expectedRevision"]) = (Waist, 9)));
        await RefusedAsync(c, HttpStatusCode.BadRequest, ImmutableField, "並び順のない本文", () => ChangeAsync(c.Admin, item, b => { b["name"] = Waist; b.Remove("displayOrder"); }));
        await RefusedAsync(c, HttpStatusCode.Conflict, "urn:zero:problem:measurement-item-revision-conflict", "名前が同じで古い revision", () => ChangeAsync(c.Admin, item, b => b["expectedRevision"] = 9));

        var body = PutBodyOf(await ReadItemAsync(c.Admin, item));
        body["name"] = Waist;
        await RefusedAsync(c, HttpStatusCode.NotFound, null, "存在しない項目", () => c.Admin.SendAsync(HttpMethod.Put, $"{AdminItems}/{Guid.NewGuid()}", body));

        // 使わない「体重」の後に標準の「体重」を足し直した状態で、使わない側を別の名前で「使う」に戻す
        await SetActiveAsync(c.Admin, item, false);
        await AddStandardAsync(c.Admin);
        await RefusedAsync(c, HttpStatusCode.BadRequest, ImmutableField, "標準の種類の重なり", () => ChangeAsync(c.Admin, item, b => (b["name"], b["active"]) = (Waist, true)));
    }

    /// <summary>
    /// 名前がない・文字でない・対になっていないサロゲート、本文の項目の名前が読めない本文は、どれも 400（500 にしない）で、何も書かない。
    /// 名前がない・文字でないものは「本文の形の誤り」（17.2）。対になっていないサロゲートは、どちらの 400 でもよい（設計メモが符号を決めていない）。
    /// </summary>
    [Theory]
    [Trait("Req", "PI-20")]
    [Trait("Hazard", "HZ-188")]
    [InlineData("名前がない", """{"displayOrder":10,"active":true,"rangeLow":null,"rangeHigh":null,"expectedRevision":1}""", true)]
    [InlineData("名前が null", """{"name":null,"displayOrder":10,"active":true,"rangeLow":null,"rangeHigh":null,"expectedRevision":1}""", true)]
    [InlineData("名前が数", """{"name":12,"displayOrder":10,"active":true,"rangeLow":null,"rangeHigh":null,"expectedRevision":1}""", true)]
    [InlineData("名前が並び", """{"name":["体重"],"displayOrder":10,"active":true,"rangeLow":null,"rangeHigh":null,"expectedRevision":1}""", true)]
    [InlineData("名前が対でないサロゲート", """{"name":"体重\ud800","displayOrder":10,"active":true,"rangeLow":null,"rangeHigh":null,"expectedRevision":1}""", false)]
    [InlineData("名前が後ろだけのサロゲート", """{"name":"\udc00体重","displayOrder":10,"active":true,"rangeLow":null,"rangeHigh":null,"expectedRevision":1}""", false)]
    [InlineData("本文の項目の名前が対でないサロゲート", """{"name":"体重","\ud800":1,"displayOrder":10,"active":true,"rangeLow":null,"rangeHigh":null,"expectedRevision":1}""", false)]
    [InlineData("オブジェクトでない本文", """["体重"]""", false)]
    public async Task PI20_put_with_a_missing_or_unreadable_name_is_400_and_writes_nothing(string what, string json, bool shapeOfName)
    {
        var c = await ClinicAsync();

        var refused = await RefusedAsync(c, HttpStatusCode.BadRequest, null, what, () => PutRawAsync(c.Admin, c.Items["body_weight"], Raw(json)));

        if (!shapeOfName) return;
        Assert.NotEqual(ImmutableField, (string?)refused["type"]);
        Assert.NotNull(refused["errors"]?["name"]);
    }

    [Fact]
    [Trait("Req", "PI-20")]
    [Trait("Hazard", "HZ-188")]
    [Trait("Req", "REQ-703")]
    public async Task PI20_other_professions_get_403_and_another_clinic_gets_404_for_a_rename_and_nothing_changes()
    {
        var c = await ClinicAsync();
        var other = await ClinicAsync("kakuu-02", slot: 1);
        var own = await AddItemAsync(c.Admin, Waist);
        var body = PutBodyOf(await ReadItemAsync(c.Admin, own));
        body["name"] = WaistStanding;
        Task<HttpResponseMessage> Rename(Browser browser) => browser.SendAsync(HttpMethod.Put, $"{AdminItems}/{own}", body);

        var slot = 21;
        foreach (var role in new[] { Role.Nurse, Role.Physician, Role.Dietitian, Role.Clerk })
        {
            var (browser, _) = await LoginStaffAsync(c.Tenant, $"test-user-{slot++}", "架空 職員", role);
            await RefusedAsync(c, HttpStatusCode.Forbidden, null, $"{role} の変更", () => Rename(browser));
            await RefusedAsync(c, HttpStatusCode.Forbidden, null, $"{role} の追加", () => browser.PostAsync(AdminItems, ItemBody("足囲")));
        }

        // 別の医療機関の項目は、名前が違っても（400 でなく）存在しない項目と同じ 404。名前が同じでも 404
        var missing = await RefusedAsync(c, HttpStatusCode.NotFound, null, "別の医療機関・違う名前", () => Rename(other.Admin));
        Assert.DoesNotContain(Waist, missing.ToString(), StringComparison.Ordinal);
        body["name"] = Waist;
        await RefusedAsync(c, HttpStatusCode.NotFound, null, "別の医療機関・同じ名前", () => Rename(other.Admin));
    }

    // ---------- PI-21：「変えていない名前」を断らない（#1244 の受入条件2） ----------

    /// <summary>#1244 の前にできた名前の項目も、読んだ名前をそのまま送れば、範囲を変えられ、使わないにできる。名前は1文字も変わらない（前後の空白も削らない）。</summary>
    [Theory]
    [Trait("Req", "PI-21")]
    [Trait("Hazard", "HZ-188")]
    [InlineData("body_weight", "着衣の体重", "体重")]
    [InlineData("body_weight", " 体重", "体重")]
    [InlineData("body_weight", "体\u200b重", "体重")]
    [InlineData(Waist, " 腹囲　", Waist)]
    [InlineData(Waist, "腹\u200b囲", Waist)]
    [InlineData(Waist, "\ufeff腹囲", Waist)]
    public async Task PI21_an_item_with_an_old_name_is_changed_by_sending_the_name_as_read_but_not_back_to_the_clean_name(string target, string oldName, string cleanName)
    {
        var c = await ClinicAsync();
        var item = c.Items.TryGetValue(target, out var standard) ? standard : await AddItemAsync(c.Admin, Waist);
        await RenamedBefore1244Async(Root.Database, item, oldName, c.AdminStaff.StaffId);
        Assert.Equal(oldName, (string)(await ReadItemAsync(c.Admin, item))["name"]!); // 読みは保存のとおりに返す（画面はこれをそのまま送る）

        var ranged = await ExpectAsync(await ChangeAsync(c.Admin, item, b => (b["rangeLow"], b["rangeHigh"]) = (20, 200)), HttpStatusCode.OK, "範囲");
        Assert.Equal((oldName, "20.0"), ((string)ranged["name"]!, (string)ranged["rangeLow"]!));

        // きれいな名前・標準の名前へ戻すのも、名前の変更（過去の予診の名前が変わる）
        var refused = await RefusedAsync(c, HttpStatusCode.BadRequest, ImmutableField, "元の名前へ戻す", () => RenameAsync(c.Admin, item, cleanName));
        Assert.Equal("name", (string?)refused["field"]);

        await SetActiveAsync(c.Admin, item, false);
        await SetActiveAsync(c.Admin, item, true); // 同じに見える名前の項目がほかにないので、戻せる
        Assert.Equal(oldName, await StoredNameAsync(Root.Database, item));
        Assert.EndsWith($"updated:{oldName}:2,updated:{oldName}:3,updated:{oldName}:4,updated:{oldName}:5", await HistoryAsync(Root.Database, item), StringComparison.Ordinal);
    }

    // ---------- PI-24：作るときの名前（#1244 の受入条件2） ----------

    [Fact]
    [Trait("Req", "PI-24")]
    [Trait("Hazard", "HZ-188")]
    public async Task PI24_a_standard_kind_is_created_only_with_its_standard_name()
    {
        var c = await ClinicAsync(standard: false);
        foreach (var (kind, name, unit, places) in Standard)
        {
            foreach (var wrong in new[] { Waist, name + "（着衣）", name == "体重" ? "身長" : "体重" })
            {
                var refused = await RefusedAsync(c, HttpStatusCode.BadRequest, null, $"{kind} に「{wrong}」", () => c.Admin.PostAsync(AdminItems, ItemBody(wrong, unit: unit, places: places, kind: kind)));
                Assert.NotNull(refused["errors"]?["name"]);
            }

            var created = await ExpectAsync(await c.Admin.PostAsync(AdminItems, ItemBody(name, unit: unit, places: places, kind: kind)), HttpStatusCode.Created, $"{kind} に「{name}」");
            Assert.Equal((kind, name), ((string)created["standardKind"]!, (string)created["name"]!));
        }
    }

    [Theory]
    [Trait("Req", "PI-24")]
    [Trait("Hazard", "HZ-188")]
    [InlineData("幅のない空白", "腹\\u200b囲")]
    [InlineData("前の幅のない空白", "\\u200b腹囲")]
    [InlineData("後ろの幅のない空白", "腹囲\\u200b")]
    [InlineData("向きを変える文字", "腹囲\\u202e上")]
    [InlineData("つながない印（BOM）", "腹\\ufeff囲")]
    [InlineData("語の結合の印", "腹\\u2060囲")]
    [InlineData("行の区切り", "腹\\u2028囲")]
    [InlineData("段落の区切り", "腹\\u2029囲")]
    [InlineData("改行", "腹\\n囲")]
    [InlineData("制御文字", "腹\\u0001囲")]
    [InlineData("前だけのサロゲート", "腹囲\\ud800")]
    [InlineData("後ろだけのサロゲート", "腹\\udc00囲")]
    [InlineData("逆の順のサロゲート", "腹\\udc00\\ud800囲")]
    public async Task PI24_an_own_item_with_an_invisible_separator_or_lone_surrogate_name_is_400_and_nothing_is_added(string what, string escaped)
    {
        var c = await ClinicAsync();
        var json = $$"""{"requestId":"{{Guid.NewGuid()}}","code":"kakuu_waist","name":"{{escaped}}","unit":"cm","decimalPlaces":1,"displayOrder":90}""";

        var refused = await RefusedAsync(c, HttpStatusCode.BadRequest, null, what, () => c.Admin.PostAsync(AdminItems, Raw(json)));

        Assert.NotNull(refused["errors"]?["name"]);
    }

    /// <summary>断りすぎない：前後の空白は今のまま削って保存し、中の空白と、正しい組のサロゲート（追加の漢字）は使える。</summary>
    [Theory]
    [Trait("Req", "PI-24")]
    [Trait("Hazard", "HZ-188")]
    [InlineData(" 腹囲　", "腹囲")]
    [InlineData("腹囲 立位", "腹囲 立位")]
    [InlineData("𠮷野式 腹囲", "𠮷野式 腹囲")]
    public async Task PI24_surrounding_spaces_are_trimmed_and_ordinary_names_are_stored_as_sent(string sent, string stored)
    {
        var c = await ClinicAsync();
        Assert.Equal(stored, await StoredNameAsync(Root.Database, await AddItemAsync(c.Admin, sent)));
    }

    // ---------- PI-25：同じに見える名前（17.4） ----------

    [Theory]
    [Trait("Req", "PI-25")]
    [Trait("Hazard", "HZ-189")]
    [InlineData("腹囲A1（上）", "腹囲A1（上）")]
    [InlineData("腹囲A1（上）", "腹囲Ａ１(上)")]
    [InlineData("腹囲A1（上）", "腹囲 A1 （上）")]
    [InlineData("腹囲A1（上）", "腹囲　A1（上）")]
    [InlineData("腹囲A1（上）", "腹囲a1（上）")]
    [InlineData("腹囲A1（上）", "腹 囲ａ１(上)")]
    [InlineData("ピーク値", "ﾋﾟｰｸ値")]
    public async Task PI25_an_own_item_that_looks_the_same_as_one_in_use_is_409_with_the_other_item(string existing, string added)
    {
        var c = await ClinicAsync();
        var item = await AddItemAsync(c.Admin, existing);

        var refused = await RefusedAsync(c, HttpStatusCode.Conflict, NameExists, "足す", () => c.Admin.PostAsync(AdminItems, ItemBody(added)));

        Assert.Equal(item, (string?)refused["itemId"]);
    }

    /// <summary>#1244 の前にできた、見えない文字の入った名前の項目と同じに見える名前も断る（比べるときに見えない文字を除く）。</summary>
    [Fact]
    [Trait("Req", "PI-25")]
    [Trait("Hazard", "HZ-189")]
    public async Task PI25_an_old_name_with_an_invisible_character_in_use_blocks_the_clean_name()
    {
        var c = await ClinicAsync();
        var item = await AddItemAsync(c.Admin, Waist);
        await RenamedBefore1244Async(Root.Database, item, $"腹{Invisible}囲", c.AdminStaff.StaffId);

        var refused = await RefusedAsync(c, HttpStatusCode.Conflict, NameExists, "足す", () => c.Admin.PostAsync(AdminItems, ItemBody(Waist)));

        Assert.Equal(item, (string?)refused["itemId"]);
    }

    /// <summary>標準の7つの名前は、標準の項目を使っているときも、使わなくしたときも、一度も足していないときも断る。</summary>
    [Theory]
    [Trait("Req", "PI-25")]
    [Trait("Hazard", "HZ-189")]
    [InlineData("使っている")]
    [InlineData("使わない")]
    [InlineData("足していない")]
    public async Task PI25_the_seven_standard_names_are_409_for_an_own_item_whether_or_not_the_standard_item_exists(string state)
    {
        var c = await ClinicAsync(standard: state != "足していない");
        if (state == "使わない")
            foreach (var item in c.Items.Values) await SetActiveAsync(c.Admin, item, false);

        foreach (var name in Standard.Select(s => s.Name).Concat(["血圧(上)", "ＳＰＯ２", "spo2", "体 重", "体　温"]))
            await RefusedAsync(c, HttpStatusCode.Conflict, NameExists, $"「{name}」を足す", () => c.Admin.PostAsync(AdminItems, ItemBody(name)));
    }

    [Fact]
    [Trait("Req", "PI-25")]
    [Trait("Hazard", "HZ-189")]
    public async Task PI25_putting_an_item_back_in_use_is_409_while_one_that_looks_the_same_is_in_use()
    {
        var c = await ClinicAsync();
        var old = await AddItemAsync(c.Admin, "腹囲A1");
        await SetActiveAsync(c.Admin, old, false);
        var remade = await AddItemAsync(c.Admin, "腹囲a１", unit: "kg"); // 単位を間違えた項目の作り直し：使わない項目との同名は通る

        var refused = await RefusedAsync(c, HttpStatusCode.Conflict, NameExists, "「使う」に戻す", () => ChangeAsync(c.Admin, old, b => b["active"] = true));
        Assert.Equal(remade, (string?)refused["itemId"]);

        // 使わないままの範囲の変更は通り、相手を使わなくすれば戻せる
        await ExpectAsync(await ChangeAsync(c.Admin, old, b => (b["rangeLow"], b["rangeHigh"]) = (20, 200)), HttpStatusCode.OK, "使わない項目の範囲");
        await SetActiveAsync(c.Admin, remade, false);
        await SetActiveAsync(c.Admin, old, true);

        // #1244 の前に足した独自の「体重」は、標準の「体重」を使わなくしても「使う」に戻せない
        var weight = await AddItemAsync(c.Admin, "着衣の重さ", unit: "kg");
        await SetActiveAsync(c.Admin, weight, false);
        await RenamedBefore1244Async(Root.Database, weight, "体重", c.AdminStaff.StaffId);
        await SetActiveAsync(c.Admin, c.Items["body_weight"], false);
        await RefusedAsync(c, HttpStatusCode.Conflict, NameExists, "独自の「体重」を「使う」に戻す", () => ChangeAsync(c.Admin, weight, b => b["active"] = true));
    }

    [Fact]
    [Trait("Req", "PI-25")]
    [Trait("Hazard", "HZ-189")]
    public async Task PI25_names_already_in_use_twice_another_clinic_and_the_standard_items_are_not_blocked()
    {
        var c = await ClinicAsync();
        var (first, second) = (await AddItemAsync(c.Admin, Waist), await AddItemAsync(c.Admin, WaistStanding));
        await RenamedBefore1244Async(Root.Database, second, Waist, c.AdminStaff.StaffId);

        // 既に同じ名前が並んでいる項目は、範囲を変えられ、片方を使わなくできる
        foreach (var item in new[] { first, second })
            await ExpectAsync(await ChangeAsync(c.Admin, item, b => (b["rangeLow"], b["rangeHigh"], b["displayOrder"]) = (20, 200, 3)), HttpStatusCode.OK, "並んだ項目の範囲");
        await SetActiveAsync(c.Admin, second, false);
        await RefusedAsync(c, HttpStatusCode.Conflict, NameExists, "片方を「使う」に戻す", () => ChangeAsync(c.Admin, second, b => b["active"] = true));

        // 別の医療機関の同じ名前は関係しない
        var other = await ClinicAsync("kakuu-02", slot: 1);
        await AddItemAsync(other.Admin, Waist);

        // 独自の「体重」「身長」を使っていても、標準の項目は足せる（1件ずつでも、まとめてでも）
        await RenamedBefore1244Async(Root.Database, await AddItemAsync(c.Admin, "着衣の重さ", unit: "kg"), "体重", c.AdminStaff.StaffId);
        await RenamedBefore1244Async(Root.Database, await AddItemAsync(c.Admin, "着衣の高さ"), "身長", c.AdminStaff.StaffId);
        await SetActiveAsync(c.Admin, c.Items["body_weight"], false);
        await SetActiveAsync(c.Admin, c.Items["body_height"], false);
        await ExpectAsync(await c.Admin.PostAsync(AdminItems, ItemBody("体重", unit: "kg", kind: "body_weight")), HttpStatusCode.Created, "標準の体重を足す");
        Assert.Equal(1, (int)(await ExpectAsync(await c.Admin.PostAsync($"{AdminItems}/standard", new JsonObject()), HttpStatusCode.OK))["added"]!);
    }

    /// <summary>応答が届かず同じ本文を送り直したときは、自分が足した項目と「名前が重なった」とは答えない（17.4、15.9）。</summary>
    [Fact]
    [Trait("Req", "PI-25")]
    [Trait("Hazard", "HZ-189")]
    public async Task PI25_sending_the_same_item_again_answers_code_exists_with_the_item_already_added()
    {
        var c = await ClinicAsync();
        var body = ItemBody(Waist, code: "waist");
        var item = (string)(await ExpectAsync(await c.Admin.PostAsync(AdminItems, body), HttpStatusCode.Created))["itemId"]!;

        var refused = await RefusedAsync(c, HttpStatusCode.Conflict, CodeExists, "送り直し", () => c.Admin.PostAsync(AdminItems, body));

        Assert.Equal(item, (string?)refused["itemId"]);
    }

    /// <summary>
    /// 同時の2人：片方の変更がコミットの手前（変更の履歴を書く所）で止まっている間に、もう片方が同じに見える名前で足す・「使う」に戻す。通るのは片方だけ。
    /// 止めるのは試験のロックで、2つとも待ちに入ったことを pg_stat_activity で確かめてから放す（時間では待たない）。
    /// 照らしにロックがなければ、2人目は1人目のまだ見えない行を見落とし、両方が通る。
    /// </summary>
    [Theory]
    [Trait("Req", "PI-25")]
    [Trait("Hazard", "HZ-189")]
    [InlineData("足す", "足す")]
    [InlineData("足す", "戻す")]
    [InlineData("戻す", "足す")]
    [InlineData("戻す", "戻す")]
    public async Task PI25_two_admins_at_the_same_time_cannot_both_put_the_same_looking_name_in_use(string firstOp, string secondOp)
    {
        var c = await ClinicAsync();
        var (second, _) = await LoginStaffAsync(c.Tenant, "test-user-92", "架空 管理二", Role.Admin);
        async Task<Func<Task<HttpResponseMessage>>> PrepareAsync(Browser browser, string op, string name)
        {
            if (op == "足す") return () => browser.PostAsync(AdminItems, ItemBody(name));
            var item = await AddItemAsync(c.Admin, name);
            await SetActiveAsync(c.Admin, item, false);
            var body = PutBodyOf(await ReadItemAsync(c.Admin, item));
            body["active"] = true;
            return () => browser.SendAsync(HttpMethod.Put, $"{AdminItems}/{item}", body);
        }

        var (a, b) = (await PrepareAsync(c.Admin, firstOp, "腹囲A1"), await PrepareAsync(second, secondOp, "腹囲Ａ１"));
        Task<HttpResponseMessage>[] both;
        await using (var holder = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await holder.OpenAsync(Ct);
            await using var tx = await holder.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand("LOCK TABLE records.measurement_item_change IN SHARE MODE", holder, tx)) await hold.ExecuteNonQueryAsync(Ct);
            var one = Task.Run(a, Ct);
            await WaitForLockWaitersAsync(1, one);
            var two = Task.Run(b, Ct);
            await WaitForLockWaitersAsync(2, two);
            await tx.CommitAsync(Ct);
            both = [one, two];
        }

        var responses = await Task.WhenAll(both);
        var statuses = responses.Select(r => (int)r.StatusCode).Order().ToArray();
        Assert.True(statuses is [200 or 201, 409], $"片方だけが通るはずが {string.Join("・", statuses)}");
        await ExpectProblemAsync(responses.Single(r => r.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict, NameExists, "2人目");
        Assert.Equal("1", await TextAsync(Root.Database, "SELECT count(*) FROM records.measurement_item WHERE tenant_id = @t AND active AND standard_kind IS NULL", ("t", c.Tenant.Id)));
    }

    private async Task WaitForLockWaitersAsync(int count, Task<HttpResponseMessage> last)
    {
        while (await TextAsync(Root.Database, "SELECT (count(*) >= @n)::text FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", ("n", count)) != "true")
        {
            if (last.IsCompleted) Assert.Fail($"ほかの変更が途中なのに、待たずに終わった（{(int)(await last).StatusCode}）");
            await Task.Delay(20, Ct);
        }
    }
}
