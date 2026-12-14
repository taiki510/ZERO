namespace Zero.Api.Tests.Records;

/// <summary>
/// 一覧の追記の行の <c>writtenByMe</c>（追記を書いた職員が今の職員か。#548 の画面の確認の必須2）。画面は［この追記を取消にする］を書き手にだけ出す
/// （表示の補助。許可は取消の口の 403 が決める）。受付ごとの一覧（7.2）と過去の記録の一覧（7.3）の両方で、書き手と別の医師で値が分かれることを見る。
/// 実装の PR で足した試験（受入テストではない）。
/// </summary>
public sealed class Issue548AddendumWrittenByMeTests : Issue548TestBase
{
    [Fact]
    [Trait("Req", "REQ-322-2")]
    public async Task REQ322_2_addendum_rows_tell_whether_the_current_staff_wrote_them_in_the_encounter_and_history_lists()
    {
        var f = await OneFinalizedAsync("元の訴え");
        var (second, _) = await SecondPhysicianAsync(f.S);
        var (addendumId, _) = await FinalizedAddendumAsync(second, f.RecordId, f.PatientId, f.EncounterId, f.VersionId, "別の医師の追記");

        var byOther = Assert.Single(AddendaOfOriginal(await ListRecordsOkAsync(f.S.Physician, f.EncounterId), f.RecordId))!;
        Assert.Equal(addendumId, (string)byOther["recordId"]!);
        Assert.False((bool)byOther["writtenByMe"]!);
        var byAuthor = Assert.Single(AddendaOfOriginal(await ListRecordsOkAsync(second, f.EncounterId), f.RecordId))!;
        Assert.True((bool)byAuthor["writtenByMe"]!);

        var historyOther = Assert.Single(Assert.Single((await HistoryOkAsync(f.S.Physician, f.PatientId))["records"]!.AsArray())!["addenda"]!.AsArray())!;
        Assert.False((bool)historyOther["writtenByMe"]!);
        var historyAuthor = Assert.Single(Assert.Single((await HistoryOkAsync(second, f.PatientId))["records"]!.AsArray())!["addenda"]!.AsArray())!;
        Assert.True((bool)historyAuthor["writtenByMe"]!);
    }
}
