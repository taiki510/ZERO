using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1636 の A：書き方の違う同じ番号に2人以上が対応づいている組を、切り替えの前に見つける一覧（orca-adapter.md 4.4。OR-10・OR-11）。
/// 重なりは画面の確かめでは作れないので、所有者の接続で作る。推測した点は <see cref="Issue1636Base"/> の注。
/// </summary>
public sealed class Issue1636ReviewsTests : Issue1636Base
{
    private const string ViewedAudit = "billing_link.patient_link_reviews_viewed";

    /// <summary>1行の項目のすべて（番号・住所・電話番号はない）。</summary>
    private static readonly string[] Fields = ["linkId", "patientId", "reason", "group", "patientNumber", "name", "nameKana", "birthDate", "age", "sex"];

    /// <summary>ほかに現れない10桁の番号（応答に番号が出ないことを、生の本文で照らせるように）。</summary>
    private static string Digits(int group) => $"7{group:D3}040417";

    /// <summary>
    /// 応答の生の本文で照らすためのカナ（姓・名）。JSON は全角の空白を <c>\u3000</c> と書くので、空白を含むままの照らしは、値が漏れていても当たらない。
    /// 姓（シケン）はどの患者も同じで、患者を見分けるのは名。
    /// </summary>
    private static (string Family, string Given) KanaParts(Zero1636 p)
    {
        var parts = p.Kana.Split('　');
        Assert.Equal(2, parts.Length);
        return (parts[0], parts[1]);
    }

    private static async Task<(JsonNode Body, string Raw)> ReadAsync(Browser browser)
    {
        var response = await browser.GetAsync(LinkReviews);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"重なりの一覧が {(int)response.StatusCode}：{raw}");
        return (JsonNode.Parse(raw)!, raw);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR10_patients_sharing_one_number_are_listed_by_group_with_their_zero_identity_and_without_number_address_phone()
    {
        var s = await SetUpReceptionAsync();
        var p = new List<Zero1636>();
        for (var i = 1; i <= 6; i++) p.Add(await ZeroPatientAsync(s, i, i == 2 ? "female" : "male"));
        var digits = Digits(1);
        // 組A（数字。3人）：対応づけは 20・10・30 の順。組B（英字の大文字・小文字。2人）：いちばん新しい対応づけが組Aより後。1人だけの番号は出ない
        var a1 = await LinkAsOwnerAsync(s, p[0].Id, digits, 20);
        var a2 = await LinkAsOwnerAsync(s, p[1].Id, "0" + digits, 10);
        var a3 = await LinkAsOwnerAsync(s, p[2].Id, "000" + digits, 30);
        var b1 = await LinkAsOwnerAsync(s, p[3].Id, "QXMARK17", 5);
        var b2 = await LinkAsOwnerAsync(s, p[4].Id, "qxmark17", 40);
        await LinkAsOwnerAsync(s, p[5].Id, "0QXMARK17", 50); // 英字のある番号の先頭の 0 は除かないので、別の番号
        // 別の医療機関の同じ番号は組にならない
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var foreign = await ZeroPatientAsync(other, 60);
        await LinkAsOwnerAsync(other, foreign.Id, "00" + digits, 60);

        var (body, raw) = await ReadAsync(s.Clerk);

        var items = body["items"]!.AsArray();
        Assert.Equal([b1, b2, a2, a1, a3], items.Select(x => (string)x!["linkId"]!)); // 新しい対応づけのある組が先、組の中は古い順
        Assert.Equal([1, 1, 2, 2, 2], items.Select(x => (int)x!["group"]!));
        Assert.Equal(2, (int)body["groupCount"]!);
        Assert.False((bool)body["truncated"]!);
        Assert.All(items, x => Assert.Equal("same-number", (string?)x!["reason"]));
        Assert.All(items, x => Assert.Equal(
            Fields.Order(StringComparer.Ordinal),
            x!.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal)));
        foreach (var (row, who, i) in new[] { (items[2]!, p[1], 2), (items[3]!, p[0], 1) })
        {
            Assert.Equal((who.Id, who.Number, who.Kana), ((string?)row["patientId"], (string?)row["patientNumber"], (string?)row["nameKana"]));
            Assert.Equal(($"試験　{i}番", D(who.Birth), i == 2 ? "female" : "male"), ((string?)row["name"], (string?)row["birthDate"], (string?)row["sex"]));
            Assert.Equal(AgeOn(who.Birth, ServerClockTokyoToday()), (int)row["age"]!);
        }

        foreach (var part in new[] { KanaParts(p[1]).Family, KanaParts(p[1]).Given }) Assert.Contains(part, raw, StringComparison.Ordinal); // 生の本文のカナが逃がし書きでない（下の「出ない」が空振りでない）
        foreach (var word in new[] { digits, "QXMARK17", "qxmark17", "架空県", "000-0000-", "1000001", KanaParts(foreign).Given, foreign.Id })
            Assert.DoesNotContain(word, raw, StringComparison.Ordinal);
        Assert.Equal(0, AllCalls); // 相手に照会しない
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR10_only_the_current_link_of_each_patient_is_compared_and_links_of_the_same_moment_are_ordered_by_id()
    {
        var s = await SetUpReceptionAsync();
        var p = new List<Zero1636>();
        for (var i = 1; i <= 4; i++) p.Add(await ZeroPatientAsync(s, i));
        var ids = new List<string>();
        for (var i = 0; i < 4; i++) ids.Add(await LinkAsOwnerAsync(s, p[i].Id, new string('0', i) + Digits(1), 10));

        var all = (await ReadAsync(s.Clerk)).Body["items"]!.AsArray().Select(x => (string)x!["linkId"]!).ToList();
        Assert.Equal(ids.Order(StringComparer.Ordinal), all); // uuid の順は、小文字の文字の順と同じ

        // 前に同じ番号だった患者は、付け替えた後は出ない
        await RelinkAsOwnerAsync(s, p[0].Id, Digits(2));
        var left = (await ReadAsync(s.Clerk)).Body["items"]!.AsArray().Select(x => (string)x!["patientId"]!).ToList();
        Assert.Equal(3, left.Count);
        Assert.DoesNotContain(p[0].Id, left);
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR10_every_reading_leaves_one_audit_without_a_patient_even_for_no_group_and_nothing_is_shown_when_it_cannot_be_written()
    {
        var s = await SetUpReceptionAsync();
        var (body, _) = await ReadAsync(s.Clerk);
        Assert.Empty(body["items"]!.AsArray());
        Assert.Equal((0, false), ((int)body["groupCount"]!, (bool)body["truncated"]!));
        Assert.Equal(1L, await AuditCountAsync(s.Tenant, ViewedAudit));

        var (p, q) = (await ZeroPatientAsync(s, 1), await ZeroPatientAsync(s, 2));
        await LinkAsOwnerAsync(s, p.Id, Digits(1), 1);
        await LinkAsOwnerAsync(s, q.Id, "0" + Digits(1), 2);
        await ReadAsync(s.Clerk);
        var audits = await AuditOfAsync(s.Tenant, ViewedAudit);
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.Equal(((Guid?)null, (string?)null), (a.Patient, a.Target)));

        await using (await HoldAuditLockAsync(s.Tenant))
        {
            var response = await s.Clerk.GetAsync(LinkReviews);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync(Ct);
            foreach (var word in new[] { KanaParts(p).Family, KanaParts(p).Given, KanaParts(q).Given, p.Id, q.Id, "試験" }) Assert.DoesNotContain(word, raw, StringComparison.Ordinal);
        }

        Assert.Equal(2L, await AuditCountAsync(s.Tenant, ViewedAudit));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task OR10_exactly_100_groups_are_not_truncated_101_are_and_a_group_of_three_is_never_cut()
    {
        var s = await SetUpReceptionAsync();
        var person = 0;
        async Task Group(int group, int size, int at)
        {
            for (var i = 0; i < size; i++) await LinkAsOwnerAsync(s, (await ZeroPatientAsync(s, ++person)).Id, new string('0', i) + Digits(group), at + i);
        }

        for (var g = 1; g <= 99; g++) await Group(g, 2, 10_000 + (g * 10));
        await Group(100, 3, 5_000); // いちばん古い組＝最後に並ぶ3人

        var (body, _) = await ReadAsync(s.Clerk);
        Assert.Equal((100, false, 201), ((int)body["groupCount"]!, (bool)body["truncated"]!, body["items"]!.AsArray().Count));

        await Group(101, 2, 1_000); // さらに古い組は切られ、3人の組は途中で切れない
        (body, _) = await ReadAsync(s.Clerk);
        Assert.Equal((100, true, 201), ((int)body["groupCount"]!, (bool)body["truncated"]!, body["items"]!.AsArray().Count));
        Assert.Equal(3, body["items"]!.AsArray().Count(x => (int)x!["group"]! == 100));
    }

    [Theory]
    [InlineData(Role.Physician, true)]
    [InlineData(Role.Nurse, true)]
    [InlineData(Role.Clerk, true)]
    [InlineData(Role.Dietitian, false)]
    [InlineData(Role.Admin, false)]
    [Trait("Req", "REQ-701")]
    public async Task OR11_only_roles_that_may_view_billing_can_read_the_overlap_list(Role role, bool allowed)
    {
        var s = await SetUpReceptionAsync();
        var (p, q) = (await ZeroPatientAsync(s, 1), await ZeroPatientAsync(s, 2));
        await LinkAsOwnerAsync(s, p.Id, Digits(1), 1);
        await LinkAsOwnerAsync(s, q.Id, "0" + Digits(1), 2);
        var (browser, _) = await LoginStaffAsync(s.Tenant, "test-user-31", "架空 職員三一", role);
        var denials = await DenialsAsync(s.Tenant);

        var response = await browser.GetAsync(LinkReviews);

        Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(allowed ? denials : denials + 1, await DenialsAsync(s.Tenant));
        Assert.Equal(allowed ? 1L : 0L, await AuditCountAsync(s.Tenant, ViewedAudit));
        var raw = await response.Content.ReadAsStringAsync(Ct);
        foreach (var part in new[] { KanaParts(p).Family, KanaParts(p).Given, KanaParts(q).Given })
        {
            if (allowed) Assert.Contains(part, raw, StringComparison.Ordinal); // 同じ照らしが、読めるときは当たる（「出ない」が空振りでない）
            else Assert.DoesNotContain(part, raw, StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await NewBrowser().GetAsync(LinkReviews)).StatusCode);
    }
}
