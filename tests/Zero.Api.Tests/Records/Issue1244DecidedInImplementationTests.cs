using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.Records.Issue1244Support;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 測定の項目の名前（#1244、リスクA）で、受入テストが「設計が決めていない」として残し、実装で決めたことの試験（docs/specs/preinterview.md 17.4）。開発担当が書いた。
/// 409 に付く相手の項目、画面に出ない文字の扱い、標準と違う名前の標準の項目を「使う」に戻すとき、ほかの医療機関を待たせないロック。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1244")]
public sealed class Issue1244DecidedInImplementationTests : RecordsTestBase
{
    private const string Waist = "腹囲";

    private sealed record Clinic(TestTenant Tenant, Browser Admin, TestStaff AdminStaff, Dictionary<string, string> Items);

    private async Task<Clinic> ClinicAsync(string code = "kakuu-01", int slot = 0)
    {
        var tenant = await CreateTenantAsync(code, "架空の医療機関");
        var (admin, staff) = await LoginStaffAsync(tenant, $"test-user-{slot + 91}", "架空 管理一", Role.Admin);
        return new Clinic(tenant, admin, staff, await AddStandardAsync(admin));
    }

    /// <summary>断られ、項目・変更の履歴・監査が変わらない。</summary>
    private async Task<string?> SameNameAsync(Clinic c, string what, Func<Task<HttpResponseMessage>> action)
    {
        var before = await ItemsPrintAsync(Root.Database, c.Tenant.Id);
        var refused = await ExpectProblemAsync(await action(), HttpStatusCode.Conflict, NameExists, what);
        Assert.Equal(before, await ItemsPrintAsync(Root.Database, c.Tenant.Id));
        return (string?)refused["itemId"];
    }

    [Fact]
    [Trait("Req", "PI-25")]
    [Trait("Hazard", "HZ-189")]
    public async Task PI25_HZ189_the_409_names_the_standard_item_in_use_and_has_no_item_when_only_the_standard_name_is_reserved()
    {
        var c = await ClinicAsync();
        var weight = c.Items["body_weight"];

        Assert.Equal(weight, await SameNameAsync(c, "標準の体重を使っている", () => c.Admin.PostAsync(AdminItems, ItemBody("体重"))));

        await SetActiveAsync(c.Admin, weight, false);
        Assert.Null(await SameNameAsync(c, "標準の体重を使っていない", () => c.Admin.PostAsync(AdminItems, ItemBody("体重"))));
    }

    /// <summary>分類が書式の文字（Cf）でなく入口を通る、画面に出ない文字の違いだけの名前も、同じに見える名前として断る。そのような文字だけの名前は 400。</summary>
    [Theory]
    [Trait("Req", "PI-25")]
    [Trait("Hazard", "HZ-189")]
    [InlineData("腹囲\ufe0f")]
    [InlineData("腹\U000E0100囲")]
    [InlineData("腹囲\u3164")]
    [InlineData("\u2800腹囲")]
    [InlineData("腹\u034f囲")]
    public async Task PI25_HZ189_a_name_that_differs_only_by_a_mark_that_is_not_shown_is_409(string added)
    {
        var c = await ClinicAsync();
        var waist = await AddItemAsync(c.Admin, Waist);

        Assert.Equal(waist, await SameNameAsync(c, "画面に出ない文字だけの違い", () => c.Admin.PostAsync(AdminItems, ItemBody(added))));
    }

    [Fact]
    [Trait("Req", "PI-24")]
    public async Task PI24_a_name_with_nothing_to_show_is_400()
    {
        var c = await ClinicAsync();
        foreach (var name in new[] { "\u3164", "\ufe0f\u2800" })
        {
            var refused = await ExpectAsync(await c.Admin.PostAsync(AdminItems, ItemBody(name)), HttpStatusCode.BadRequest);
            Assert.NotNull(refused["errors"]?["name"]);
        }
    }

    /// <summary>
    /// #1244 の前に「腹囲」と名付けた標準の「体重」の項目は、独自の「腹囲」を使っている間、「使う」に戻せない（戻すと「腹囲」の欄が2つ並び、標準の側に入れた腹囲が体重として扱われる）。
    /// ほかの標準の種類の名前（身長）のものも戻せない。標準の名前のままの項目は、前からある同じ名前の独自の項目があっても戻せる（標準の項目を使えなくしない）。
    /// </summary>
    [Fact]
    [Trait("Req", "PI-25")]
    [Trait("Hazard", "HZ-189")]
    public async Task PI25_HZ189_a_standard_item_with_another_name_is_checked_when_put_back_and_one_with_its_own_name_is_not()
    {
        var c = await ClinicAsync();
        var (weight, temperature, height) = (c.Items["body_weight"], c.Items["body_temperature"], c.Items["body_height"]);
        foreach (var item in new[] { weight, temperature, height }) await SetActiveAsync(c.Admin, item, false);
        await RenamedBefore1244Async(Root.Database, weight, Waist, c.AdminStaff.StaffId);
        await RenamedBefore1244Async(Root.Database, temperature, "身長", c.AdminStaff.StaffId);
        var waist = await AddItemAsync(c.Admin, Waist);
        var ownHeight = await AddItemAsync(c.Admin, "着衣の高さ");
        await RenamedBefore1244Async(Root.Database, ownHeight, "身長", c.AdminStaff.StaffId);

        Assert.Equal(waist, await SameNameAsync(c, "「腹囲」という名前の体重の項目", () => ChangeAsync(c.Admin, weight, b => b["active"] = true)));
        await SetActiveAsync(c.Admin, height, true); // 名前が標準のままの項目は照らさない

        await SetActiveAsync(c.Admin, height, false);
        await SetActiveAsync(c.Admin, ownHeight, false);
        Assert.Null(await SameNameAsync(c, "「身長」という名前の体温の項目", () => ChangeAsync(c.Admin, temperature, b => b["active"] = true)));

        await SetActiveAsync(c.Admin, waist, false);
        await SetActiveAsync(c.Admin, weight, true); // 相手を使わなくすれば戻せる
    }

    /// <summary>項目を足す・変えるロックは医療機関ごと。1つの医療機関の変更が途中でも、ほかの医療機関は待たずに足せて変えられる。同じ医療機関は待つ。</summary>
    [Fact]
    [Trait("Req", "PI-25")]
    [Trait("Req", "REQ-703")]
    public async Task PI25_a_change_still_open_in_one_clinic_does_not_make_another_clinic_wait()
    {
        var (a, b) = (await ClinicAsync(), await ClinicAsync("kakuu-02", slot: 1));
        Task<HttpResponseMessage> waiting;
        await using (var holder = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await holder.OpenAsync(Ct);
            await using var tx = await holder.BeginTransactionAsync(Ct);
            await using (var hold = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('records.measurement_item:' || @t::text, 0))", holder, tx))
            {
                hold.Parameters.AddWithValue("t", a.Tenant.Id);
                await hold.ExecuteNonQueryAsync(Ct);
            }

            waiting = Task.Run(() => a.Admin.PostAsync(AdminItems, ItemBody(Waist)), Ct);
            while (await TextAsync(Root.Database, "SELECT (count(*) > 0)::text FROM pg_stat_activity WHERE @p = ANY(pg_blocking_pids(pid))", ("p", holder.ProcessID)) != "true")
            {
                if (waiting.IsCompleted) Assert.Fail($"同じ医療機関の追加が待たなかった（{(int)(await waiting).StatusCode}）");
                await Task.Delay(20, Ct);
            }

            var other = await AddItemAsync(b.Admin, Waist);
            await SetActiveAsync(b.Admin, other, false);
            await ExpectAsync(await b.Admin.PostAsync($"{AdminItems}/standard", new System.Text.Json.Nodes.JsonObject()), HttpStatusCode.OK, "ほかの医療機関の標準の項目");
            Assert.False(waiting.IsCompleted);
            await tx.CommitAsync(Ct);
        }

        await ExpectAsync(await waiting, HttpStatusCode.Created, "待った後の追加");
    }
}
