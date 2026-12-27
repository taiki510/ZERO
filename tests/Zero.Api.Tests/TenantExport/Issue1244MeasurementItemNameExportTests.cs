using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using S = Zero.Api.Tests.Records.Issue1244Support;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 測定の項目の名前の書き出し・取り込み（#1244、リスクA。docs/specs/preinterview.md 17.6 の PI-26）の受入試験。実装より先に qa が書いた。
/// 往復しても過去の予診の名前が元と同じこと、#1244 の前の正しい操作でできた形を拒まないこと、項目の名前だけを書き換えた書き出しを
/// records.measurement_item_name_mismatch で何も書かずに拒むことを確かめる。架空のデータだけを使う。
/// 設計メモが決めていないので試験にしていないこと：変更の履歴はあるが、項目と同じ revision の行がない書き出しを拒むか（PR #1250 の臨床安全 R6 の後半）。
/// </summary>
[Trait("Issue", "1244")]
public sealed class Issue1244MeasurementItemNameExportTests : TenantExportTestBase
{
    private const string Rule = "records.measurement_item_name_mismatch";
    private const string ItemFile = "records/measurement_item.ndjson";
    private const string ChangeFile = "records/measurement_item_change.ndjson";
    private const string Waist = "腹囲";
    private const string WaistStanding = "腹囲（立位）";

    private static readonly string[] Tables =
    [
        "records.measurement_item", "records.measurement_item_change", "records.preinterview", "records.preinterview_version", "records.preinterview_measurement", "records.preinterview_voiding",
    ];

    /// <summary>場面。Admin は医師の職種も持つ管理者（取り込み先で戻して、予診を読む）。Items は場面の中の呼び名 → 項目の ID。</summary>
    private sealed record Scene(TestTenant Tenant, Browser Admin, TestStaff AdminStaff, Browser Nurse, S.Visit Visit, Dictionary<string, string> Items, List<S.Taken> Taken);

    /// <summary>PI-23 の場面：「腹囲」で2版、取消した予診、名前の変更を断られ、使わなくして「腹囲（立位）」を足し、持ち越した第3版と新しい予診。</summary>
    private async Task<Scene> SeedAsync()
    {
        var s = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var (admin, adminStaff) = await LoginStaffAsync(s.Tenant, "test-admin-01", "試験 管理者一", Role.Admin, Role.Physician);
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        var items = await S.AddStandardAsync(admin);
        items["waist"] = await S.AddItemAsync(admin, Waist);
        var patient = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var encounter = await CreateOkAsync(s.Clerk, CreateBody(patient, s));
        var visit = new S.Visit(patient, encounter, (await GetEncounterAsync(s.Clerk, encounter))["acceptedAt"]!.GetValue<DateTimeOffset>());

        var first = await S.RecordAsync(nurse, visit, (items["waist"], "cm", "85.0"), (items["body_weight"], "kg", "72.5"));
        first = await S.CorrectAsync(nurse, first, (items["waist"], "cm", "86.5"), (items["body_weight"], "kg", "72.5"));
        var voided = await S.RecordAsync(nurse, visit, (items["waist"], "cm", "99.0"));
        await S.VoidAsync(nurse, voided);
        await S.ExpectProblemAsync(await S.RenameAsync(admin, items["waist"], WaistStanding), HttpStatusCode.BadRequest, S.ImmutableField, "名前の変更");
        await S.SetActiveAsync(admin, items["waist"], false);
        items["standing"] = await S.AddItemAsync(admin, WaistStanding);
        first = await S.CorrectAsync(nurse, first, (items["waist"], "cm", "86.5"), (items["body_weight"], "kg", "72.9"));
        var fresh = await S.RecordAsync(nurse, visit, (items["standing"], "cm", "88.0"));
        return new Scene(s.Tenant, admin, adminStaff, nurse, visit, items, [first, voided, fresh]);
    }

    /// <summary>#1244 の前の正しい操作でできた5つの形（17.6 の「拒まないもの」）を足し、どの項目も1回は予診に使う。</summary>
    private async Task AddOldShapesAsync(Scene c)
    {
        var db = Root.Database;
        // 履歴の行がない項目（開発用の種で入れたもの）
        c.Items["seeded"] = await S.AddItemAsync(c.Admin, "足囲");
        await S.AsBefore1244Async(db, "DELETE FROM records.measurement_item_change WHERE item_id = @i", ("i", Guid.Parse(c.Items["seeded"])));
        // 名前を変えたことのある項目（履歴の古い行の名前が違う）
        c.Items["renamed"] = await S.AddItemAsync(c.Admin, "首の太さ");
        await S.RenamedBefore1244Async(db, c.Items["renamed"], "頸囲", c.AdminStaff.StaffId);
        // 標準と違う名前の標準の項目
        await S.RenamedBefore1244Async(db, c.Items["body_temperature"], "わきの下の体温", c.AdminStaff.StaffId);
        // 同じ名前の、使っている項目
        c.Items["twin"] = await S.AddItemAsync(c.Admin, "頸の周り");
        await S.RenamedBefore1244Async(db, c.Items["twin"], "頸囲", c.AdminStaff.StaffId);
        // 見えない文字の入った名前
        c.Items["invisible"] = await S.AddItemAsync(c.Admin, "腰囲");
        await S.RenamedBefore1244Async(db, c.Items["invisible"], $"腰{S.Invisible}囲", c.AdminStaff.StaffId);

        c.Taken.Add(await S.RecordAsync(c.Nurse, c.Visit, (c.Items["seeded"], "cm", "24.5"), (c.Items["renamed"], "cm", "36.0"), (c.Items["body_temperature"], "Cel", "36.4"),
            (c.Items["twin"], "cm", "37.5"), (c.Items["invisible"], "cm", "91.0")));
    }

    /// <summary>画面に出る過去の予診の全部：予診ごとの版の一覧、受付ごとの読み、時系列の「名前=値」。</summary>
    private static async Task<string> ShownAsync(Browser reader, Scene c)
    {
        var lines = new List<string>();
        foreach (var taken in c.Taken)
            lines.AddRange((await S.VersionsShownAsync(reader, taken)).Select(v => $"版の一覧 {taken.Id} 第{v.Key}版 {string.Join("、", v.Value)}"));
        lines.AddRange((await S.EncounterShownAsync(reader, c.Visit)).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"受付 {p.Key} {string.Join("、", p.Value)}"));
        lines.AddRange((await S.TimelineShownAsync(reader, c.Visit.PatientId)).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"時系列 {p.Key} {string.Join("、", p.Value)}"));
        return string.Join('\n', lines);
    }

    private static async Task<string> RowsAsync(TestDatabase db, Guid tenant)
    {
        var parts = new List<string>();
        foreach (var table in Tables) parts.Add($"{table}\n" + string.Join('\n', await TextsAsync(db, $"SELECT to_jsonb(t)::text FROM {table} t WHERE t.tenant_id = @t ORDER BY t.id", ("t", tenant))));
        return string.Join("\n--\n", parts);
    }

    // ---------- 往復 ----------

    [Theory]
    [Trait("Req", "PI-26")]
    [Trait("Hazard", "HZ-135")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PI26_names_in_past_preinterviews_are_the_same_after_a_round_trip_including_the_five_shapes_made_before_1244(bool withOldShapes)
    {
        var c = await SeedAsync();
        if (withOldShapes) await AddOldShapesAsync(c);
        var (shown, rows) = (await ShownAsync(c.Admin, c), await RowsAsync(Root.Database, c.Tenant.Id));
        // 場面が思ったとおり（比べる元に、前の名前・新しい名前・取消した予診がある）
        foreach (var expected in new[]
                 {
                     $"版の一覧 {c.Taken[0].Id} 第1版 体重=72.5、{Waist}=85.0", $"版の一覧 {c.Taken[0].Id} 第3版 体重=72.9、{Waist}=86.5", $"受付 {c.Taken[1].Id} {Waist}=99.0", $"時系列 {c.Taken[2].Id} {WaistStanding}=88.0",
                 })
            Assert.Contains(expected, shown, StringComparison.Ordinal);
        if (withOldShapes)
            foreach (var expected in new[] { "足囲=24.5", "頸囲=36.0", "頸囲=37.5", "わきの下の体温=36.4", $"腰{S.Invisible}囲=91.0" }) Assert.Contains(expected, shown, StringComparison.Ordinal);

        var (target, _) = await RoundTripAsync(c.Tenant);

        Assert.Equal(rows, await RowsAsync(target.Database, c.Tenant.Id));
        var (admin, _) = await ReissueAndLoginAsync(target, c.Tenant, "test-admin-01", "試験 管理者一");
        Assert.Equal(shown, await ShownAsync(admin, c));

        // 取り込んだ項目も、名前は変えられず、範囲は変えられる
        foreach (var item in withOldShapes ? new[] { c.Items["waist"], c.Items["renamed"], c.Items["invisible"] } : [c.Items["waist"]])
        {
            await S.ExpectProblemAsync(await S.RenameAsync(admin, item, "別の名前"), HttpStatusCode.BadRequest, S.ImmutableField, "取り込み先の名前の変更");
            await S.ExpectAsync(await S.ChangeAsync(admin, item, b => (b["rangeLow"], b["rangeHigh"]) = (1, 300)), HttpStatusCode.OK, "取り込み先の範囲の変更");
        }
    }

    // ---------- 項目の名前だけを書き換えた書き出し ----------

    private const string Forged = "偽の名前";

    /// <summary>項目の行の名前だけを書き換える。目録の件数とハッシュ値は直す（Rewrite）。</summary>
    private static void ForgeItem(string folder, string itemId, string name) => Rewrite(folder, ItemFile, rows =>
    {
        rows.Single(r => (string)r["id"]! == itemId)["name"] = name;
        return rows;
    });

    /// <summary>項目と同じ revision の履歴の行を1つ足す。before なら、元の行より前の並び（ID が小さい）、そうでなければ後。</summary>
    private static void AddSameRevisionChange(string folder, string itemId, string name, bool before) => Rewrite(folder, ChangeFile, rows =>
    {
        var last = rows.Where(r => (string)r["itemId"]! == itemId).MaxBy(r => (int)r["revision"]!)!;
        var copy = last.DeepClone().AsObject();
        copy["id"] = before ? "00000000-0000-4000-8000-000000001244" : "ffffffff-ffff-4fff-bfff-fffffffff244";
        copy["name"] = name;
        return before ? [copy, .. rows] : [.. rows, copy];
    });

    [Theory]
    [Trait("Req", "PI-26")]
    [Trait("Hazard", "HZ-135")]
    [InlineData("標準の項目の名前")]
    [InlineData("医療機関の項目の名前")]
    [InlineData("使わない項目の名前")]
    [InlineData("後ろに空白を足した名前")]
    [InlineData("見えない文字を足した名前")]
    [InlineData("半角にした名前")]
    [InlineData("前に持っていた名前へ戻す")]
    [InlineData("履歴の名前")]
    [InlineData("項目と、足した履歴の名前（元の履歴の前）")]
    [InlineData("項目と、足した履歴の名前（元の履歴の後）")]
    [InlineData("足した履歴の名前だけ（元の履歴の前）")]
    [InlineData("足した履歴の名前だけ（元の履歴の後）")]
    public async Task PI26_an_export_whose_item_name_disagrees_with_any_change_of_the_same_revision_is_refused_and_writes_nothing(string tamper)
    {
        var c = await SeedAsync();
        await AddOldShapesAsync(c);
        var folder = Clone(await ExportOkAsync(c.Tenant));
        var (item, forged) = (c.Items["standing"], Forged);
        switch (tamper)
        {
            case "標準の項目の名前": item = c.Items["body_weight"]; ForgeItem(folder, item, forged); break;
            case "医療機関の項目の名前": ForgeItem(folder, item, forged); break;
            case "使わない項目の名前": item = c.Items["waist"]; ForgeItem(folder, item, forged); break;
            case "後ろに空白を足した名前": forged = WaistStanding + " "; ForgeItem(folder, item, forged); break;
            case "見えない文字を足した名前": forged = WaistStanding + S.Invisible; ForgeItem(folder, item, forged); break;
            case "半角にした名前": forged = "腹囲(立位)"; ForgeItem(folder, item, forged); break;
            case "前に持っていた名前へ戻す": (item, forged) = (c.Items["renamed"], "首の太さ"); ForgeItem(folder, item, forged); break; // 履歴のどれかの行とは合う
            case "履歴の名前":
                Rewrite(folder, ChangeFile, rows =>
                {
                    rows.Single(r => (string)r["itemId"]! == item)["name"] = forged;
                    return rows;
                });
                break;
            case "項目と、足した履歴の名前（元の履歴の前）": ForgeItem(folder, item, forged); AddSameRevisionChange(folder, item, forged, before: true); break;
            case "項目と、足した履歴の名前（元の履歴の後）": ForgeItem(folder, item, forged); AddSameRevisionChange(folder, item, forged, before: false); break;
            case "足した履歴の名前だけ（元の履歴の前）": AddSameRevisionChange(folder, item, forged, before: true); break;
            case "足した履歴の名前だけ（元の履歴の後）": AddSameRevisionChange(folder, item, forged, before: false); break;
            default: throw new ArgumentException(tamper);
        }

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit != 0, $"{tamper}を書き換えた書き出しを受け入れた");
        Assert.Contains(Rule, output, StringComparison.Ordinal);
        foreach (var hidden in new[] { Forged, Waist, "首の太さ", "頸囲", item, c.Visit.PatientId }) Assert.DoesNotContain(hidden, output, StringComparison.Ordinal); // 値・ID を出さない
        Assert.Empty(await TenantsOfAsync(target.Database));
        foreach (var table in Tables.Append("patients.patient").Append("reception.encounter"))
            Assert.True(await CountAsync(target.Database, $"SELECT count(*) FROM {table}") == 0, $"拒んだのに {table} に行がある");
    }
}
