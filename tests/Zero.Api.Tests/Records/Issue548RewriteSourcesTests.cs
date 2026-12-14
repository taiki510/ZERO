using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 書き直しの写す元の候補（GET /api/records/rewrite-sources）に、取消した追記の件数を足したこと（#548 の臨床安全のレビュー必須2、
/// record-addenda.md 12節の2・14節の8、HZ-150）。書き直しは追記を写さないので、段W1 が「取消した追記がN件ありました。追記は写されません」を出す材料。
/// 実装の PR で足した試験（受入テストではない）。
/// </summary>
public sealed class Issue548RewriteSourcesTests : Issue548TestBase
{
    [Fact]
    [Trait("Hazard", "HZ-150")]
    [Trait("Req", "REQ-323-4")]
    public async Task HZ150_rewrite_sources_carry_the_number_of_voided_addenda_of_each_voided_record()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p1b = await RegisterOkAsync(s.Clerk, Person(2));
        var p2 = await RegisterOkAsync(s.Clerk, Person(3));
        // P1' に誤って書いた記録（追記2件を付けて、どちらも取消してから元を取消す）と、P2 に誤って書いた記録（追記なし）
        var (e1b, wrong, wrongVersion) = await FinalizedRecordOnNewEncounterAsync(s, p1b.Id, "P1の診察：架空の訴え");
        var (e2, plain, plainVersion) = await FinalizedRecordOnNewEncounterAsync(s, p2.Id, "P1の診察：別の架空の訴え");
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));

        var (second, _) = await SecondPhysicianAsync(s);
        var (a1, a1Version) = await FinalizedAddendumAsync(second, wrong, p1b.Id, e1b, wrongVersion, "追記：電話で聞いたアレルギーの話（架空）");
        var (a2, a2Version) = await FinalizedAddendumAsync(s.Physician, wrong, p1b.Id, e1b, wrongVersion, "追記：架空の検査の結果");
        await VoidOkAsync(second, a1, p1b.Id, e1b, a1Version);
        await VoidOkAsync(s.Physician, a2, p1b.Id, e1b, a2Version);
        await VoidOkAsync(s.Physician, wrong, p1b.Id, e1b, wrongVersion);
        await VoidOkAsync(s.Physician, plain, p2.Id, e2, plainVersion);

        var response = await RewriteSourcesAsync(s.Physician, e1);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, raw);
        var items = JsonNode.Parse(raw)!["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Equal(2, (int)items.Single(i => (string)i!["recordId"]! == wrong)!["voidedAddendumCount"]!);
        Assert.Equal(0, (int)items.Single(i => (string)i!["recordId"]! == plain)!["voidedAddendumCount"]!);
        // 件数だけで、追記の中身は返さない
        Assert.DoesNotContain("アレルギー", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(a1, raw, StringComparison.Ordinal);
    }
}
