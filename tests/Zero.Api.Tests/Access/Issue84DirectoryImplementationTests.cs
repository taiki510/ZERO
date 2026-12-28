using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 一覧・CSV・知らせ（#84 の実装E）のうち、実装で決めたことの試験（docs/specs/staff-administration.md 21.6節の「実装で決めたこと」）。実装者が、受入テストのほかに足した。
/// </summary>
[Trait("Issue", "84")]
public sealed class Issue84DirectoryImplementationTests : Issue84DirectoryTestBase
{
    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // ログインの回数の制限（実時間の1分ごと）は、この試験の対象でない
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    // ---- 知らせ ----

    [Fact]
    [Trait("Req", "SA-52")]
    public async Task SA52_an_approved_change_is_told_as_performed_by_the_admin_who_approved_it()
    {
        // 監査の行為者と同じ人。申請した人を「行った人」に出すと、自分が知らない間に通した人が誰かを取り違える
        var w = await ClinicAsync();
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, w.Doctor, Role.Physician, Role.Nurse));

        var notice = Assert.Single(await StaffDirectoryApi.NoticesAsync(await LoginAgainOkAsync(w.Doctor.User)));

        StaffDirectoryApi.AssertPerson(w.BStaff, notice.Json["performedBy"], "行った人");
        StaffDirectoryApi.AssertPerson(w.AStaff, notice.Json["requestedBy"], "申請した人");
        StaffDirectoryApi.AssertPerson(w.BStaff, notice.Json["approvedBy"], "承認した人");
    }

    [Theory]
    [InlineData(1000, HttpStatusCode.OK, 1)]
    [InlineData(1001, HttpStatusCode.BadRequest, 0)]
    [Trait("Req", "SA-52")]
    public async Task SA52_up_to_a_thousand_items_are_confirmed_in_one_sending_and_the_same_item_twice_is_one_record(int count, HttpStatusCode status, long kept)
    {
        var w = await ClinicAsync();
        await SuspendOkAsync(w.A, w.CStaff);
        var key = Assert.Single(await StaffDirectoryApi.NoticesAsync(w.B)).Key;

        using var response = await StaffDirectoryApi.AckAsync(w.B, [.. Enumerable.Repeat(key, count)]);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(kept, await NoticeAcksAsync(w.Tenant));
    }

    // ---- 一覧 ----

    [Fact]
    [Trait("Req", "SA-50")]
    public async Task SA50_a_lock_disappears_from_the_list_when_it_ends_and_when_an_admin_removes_it()
    {
        var w = await ClinicAsync();
        await LockByFailuresAsync(w.Doctor.User);
        var until = (await StaffDirectoryApi.RowAsync(w.A, w.Doctor))["credentials"]!["lockedUntil"]!.GetValue<DateTimeOffset>();
        Clock.Advance(until - Clock.GetUtcNow() + TimeSpan.FromSeconds(1));
        var a = await LoginAgainOkAsync(w.AStaff.User);
        Assert.Null((await StaffDirectoryApi.RowAsync(a, w.Doctor))["credentials"]!["lockedUntil"]);

        await LockByFailuresAsync(w.Doctor.User);
        Assert.NotNull((await StaffDirectoryApi.RowAsync(a, w.Doctor))["credentials"]!["lockedUntil"]);
        using (var unlocked = await UnlockAsync(a, w.Doctor)) Assert.True(unlocked.IsSuccessStatusCode);
        Assert.Null((await StaffDirectoryApi.RowAsync(a, w.Doctor))["credentials"]!["lockedUntil"]);
    }

    // ---- CSV ----

    [Theory]
    [InlineData("=1+1", "\"'=1+1\"")]
    [InlineData("\t=1+1", "\"'\t=1+1\"")]
    [InlineData("\r=1+1", "\"'\r=1+1\"")]
    [InlineData("\n=1+1", "\"'\n=1+1\"")]
    [InlineData("＝1+1", "\"'＝1+1\"")]
    [InlineData("＋81", "\"'＋81\"")]
    [InlineData("－試験", "\"'－試験\"")]
    [InlineData("＠試験", "\"'＠試験\"")]
    [InlineData("=\"試験\"", "\"'=\"\"試験\"\"\"")]
    [InlineData("試験=1", "\"試験=1\"")]
    [InlineData("", "\"\"")]
    [Trait("Req", "SA-50")]
    public void SA50_a_value_starting_with_a_half_or_full_width_formula_character_is_made_harmless(string value, string expected) => Assert.Equal(expected, StaffCsv.Quote(value));

    // ---- できることの言葉 ----

    [Fact]
    [Trait("Req", "SA-51")]
    public void SA51_every_operation_has_its_own_words_which_never_contain_the_separator_or_the_brackets_of_the_code()
    {
        var words = Operation.All.Select(OperationWording.Of).ToList();

        Assert.Equal(words.Count, words.Distinct(StringComparer.Ordinal).Count());
        Assert.All(words, w => Assert.False(w.AsSpan().IndexOfAny('／', '（', '）') >= 0 || string.IsNullOrWhiteSpace(w), w));
    }

    // ---- 氏名 ----

    [Theory]
    [InlineData("試験 太郎", true)]
    [InlineData("葛\uDB40\uDD00城 花子", true)] // 異体字の指定は、見える字の後なら受ける
    [InlineData("\uFE0F", false)]
    [InlineData("\uFDD0", false)]
    [InlineData("\u3000\u2800", false)]
    [Trait("Req", "SA-22")]
    public void SA22_a_name_needs_at_least_one_visible_character(string name, bool accepted) => Assert.Equal(accepted, StaffRegistrationEndpoints.IsPersonName(name));
}
