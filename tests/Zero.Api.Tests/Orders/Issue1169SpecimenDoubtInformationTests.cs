using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1169（リスクA、HZ-572）の受入試験：担当に返すのは「疑いがある・医師が確かめた」だけで、取り消した報告 A のこと・ほかの患者のことを返さない（LF-25）。
/// 医師の知らせの remaining[] に、止めを外す記録かどうか（concernsMe）と、患者に伝えた記録があるか（toldPatient）を足す（LF-28）。
/// 関わった医師に頼めないときの抜け道：別の医師が X に指示すると知らせが出て、止めを外せる（画面の設計 FS-13 の API の側）。実装より先に qa が書いた。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1169")]
[Trait("Hazard", "HZ-572")]
public sealed class Issue1169SpecimenDoubtInformationTests : Issue1169SpecimenDoubtTestBase
{
    /// <summary>6.6b の8 の後の remaining[] の項目の全部（#1145 の項目に2つ足したもの）。</summary>
    private static readonly string[] FieldsWithConcern = [.. RemainingFields, "concernsMe", "toldPatient"];

    // ---------- LF-25 返す情報 ----------

    private static readonly string[] ListPaths =
        ["/api/lab-followups?scope=role&include=open", "/api/lab-followups?scope=role&include=closed", "/api/lab-followups?scope=all&include=open", "/api/lab-followups?scope=all&include=closed"];

    /// <summary>取消の前後で比べるため、足す項目（specimenDoubt・specimenDoubtCount）だけを除く。</summary>
    private static JsonNode? WithoutDoubt(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Where(kv => kv.Key is not ("specimenDoubt" or "specimenDoubtCount")).Select(kv => KeyValuePair.Create(kv.Key, WithoutDoubt(kv.Value)))),
        JsonArray a => new JsonArray(a.Select(WithoutDoubt).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };

    private sealed record Reading(string Role, string Path, string Raw, JsonNode Rest, long ViewsOfP1, long ViewsOfAnyone);

    private async Task<List<Reading>> ReadAllAsync(RlCtx x, Guid id)
    {
        var result = new List<Reading>();
        foreach (var (role, browser) in new[] { ("看護師", x.F.Nurse), ("医事職員", x.F.Clerk), ("管理栄養士", x.F.Dietitian), ("医師", x.F.DoctorB) })
        {
            foreach (var path in ListPaths.Append($"/api/patients/{x.P1}/lab-followups").Append($"/api/patients/{x.P1}/lab-followups/{id}"))
            {
                var (mine, all) = (await CountAuditAsync(x.S.Tenant, "patient.viewed", x.P1, "succeeded"), await LfAuditCountAsync(x.S.Tenant, "patient.viewed"));
                var response = await browser.GetAsync(path);
                if (role == "管理栄養士" && !response.IsSuccessStatusCode) continue; // 一覧を読めるかは決めない
                Assert.True(response.IsSuccessStatusCode, $"{role} {path}：{(int)response.StatusCode}");
                var raw = await RawAsync(response);
                result.Add(new Reading(role, path, raw, WithoutDoubt(JsonNode.Parse(raw))!,
                    await CountAuditAsync(x.S.Tenant, "patient.viewed", x.P1, "succeeded") - mine, await LfAuditCountAsync(x.S.Tenant, "patient.viewed") - all));
            }
        }

        return result;
    }

    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Req", "REQ-702")]
    public async Task LF25_the_undo_adds_nothing_but_the_doubt_and_its_count_and_never_tells_about_the_undone_report_or_the_other_patient()
    {
        var x = await SdSetupAsync();
        // A は X と採取日が違い、指示が同じ。A の値・X の値は、応答のほかの欄に現れない文字にする
        var a = await ImportOneAsync(x, AccA, Row1(x, AccA, day: 2, value: "77.7"));
        var resent = await ImportOneAsync(x, AccX, Row1(x, AccX, value: "88.8"));
        var id = await ReviewAndInstructAsync(x, x.F.DoctorB, resent);
        await RecordOkAsync(q => AttemptAsync(x.F.Nurse, id, x.P1, "reached", 10, q));
        var before = await ReadAllAsync(x, id);

        await UndoAsync(x, a, x.P1);
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        var unconfirmed = await ReadAllAsync(x, id);
        var other = Person(3);
        other["name"] = "試験　花子";
        other["nameKana"] = "シケン　ハナコ";
        var p3 = await RegisterOkAsync(x.S.Clerk, other);
        await LinkByHandAsync(x, a, p3.Id);
        var movedAway = await ReadAllAsync(x, id);
        await AckAsync(x, x.F.DoctorB, a);
        await AssertDoubtEverywhereAsync(x, resent, id, true);
        var confirmed = await ReadAllAsync(x, id);

        string[] secrets =
        [
            a, await LinkIdAsync(a, 1), await LinkIdAsync(a, 2), AccA, x.Day(2), "77.7", UnlinkReason, x.Clerk2Staff.StaffId.ToString(), x.Clerk2Staff.User.DisplayName,
            p3.Id, "試験　花子", "シケン　ハナコ", "1980-04-04", "検査会社に確かめた（試験）",
        ];
        foreach (var after in new[] { unconfirmed, movedAway, confirmed })
        {
            Assert.Equal(before.Select(r => (r.Role, r.Path)), after.Select(r => (r.Role, r.Path)));
            foreach (var (b, n) in before.Zip(after))
            {
                foreach (var secret in secrets) Assert.False(n.Raw.Contains(secret, StringComparison.Ordinal), $"{n.Role} {n.Path} に、取り消した報告かほかの患者のことが出た：{Array.IndexOf(secrets, secret)} 番目");
                Assert.True(JsonNode.DeepEquals(b.Rest, n.Rest), $"{n.Role} {n.Path} の応答が、疑いの項目のほかでも変わった");
                Assert.Equal((b.ViewsOfP1, b.ViewsOfAnyone), (n.ViewsOfP1, n.ViewsOfAnyone)); // 閲覧の記録は増えず、ほかの患者を開いたことにならない
                if (n.Role == "医事職員") Assert.DoesNotContain("88.8", n.Raw, StringComparison.Ordinal);
            }
        }
    }

    // ---------- LF-28 医師の知らせ ----------

    private static async Task<JsonNode> RemainingRowAsync(Browser doctor, string undone, string resent)
    {
        var row = Assert.Single(ArrayOf(await NoticeAsync(doctor, undone), "remaining"), r => (string)r["reportId"]! == resent);
        AssertFields(FieldsWithConcern, row, "remaining");
        return row;
    }

    [Fact]
    [Trait("Req", "REQ-604-7")]
    public async Task LF28_concerns_me_is_true_for_the_reviewer_and_the_instructor_of_the_resend_false_for_the_undone_reports_reviewer_and_predicts_the_release()
    {
        var x = await SdSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorA, a, x.P1);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        var id = await InstructOkAsync(x.F.DoctorC, resent, x.P1, x.F.KindPhone);
        await UndoAsync(x, a, x.P1);
        foreach (var (doctor, concerns) in new[] { (x.F.DoctorA, false), (x.F.DoctorB, true), (x.F.DoctorC, true) })
            Assert.Equal(concerns, FlagOf(await RemainingRowAsync(doctor, a, resent), "concernsMe"));

        // 偽の医師の記録では外れず、真の医師の記録で外れる
        await AckAsync(x, x.F.DoctorA, a);
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AckAsync(x, x.F.DoctorC, a);
        await AssertDoubtEverywhereAsync(x, resent, id, true);
    }

    /// <summary>X を前の結び付けでだけ確認した医師は、今の結び付けに関わらない。A も確認しているので知らせは出るが、既読では外れない。</summary>
    [Fact]
    [Trait("Req", "REQ-604-7")]
    public async Task LF28_a_doctor_who_reviewed_only_the_previous_link_of_the_resend_is_not_concerned_and_does_not_release_it()
    {
        var x = await SdSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorB, a, x.P1);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        await UndoAsync(x, resent, x.P1);
        await LinkByHandAsync(x, resent, x.P1, x.C.O1);
        var id = await ReviewAndInstructAsync(x, x.F.DoctorC, resent);
        await UndoAsync(x, a, x.P1);

        Assert.False(FlagOf(await RemainingRowAsync(x.F.DoctorB, a, resent), "concernsMe"));
        Assert.True(FlagOf(await RemainingRowAsync(x.F.DoctorC, a, resent), "concernsMe"));
        await AckAsync(x, x.F.DoctorB, a);
        await AssertDoubtEverywhereAsync(x, resent, id, false);
        await AckAsync(x, x.F.DoctorC, a);
        await AssertDoubtEverywhereAsync(x, resent, id, true);
    }

    [Theory]
    [Trait("Req", "REQ-604-7")]
    [InlineData("no-instruction", false)]
    [InlineData("not-reached", false)]
    [InlineData("reached", true)]
    [InlineData("completed", true)]
    [InlineData("withdrawn-after-reached", true)]
    [InlineData("reached-marked-as-a-mistake", false)]
    [InlineData("completion-marked-as-a-mistake", false)]
    [InlineData("only-one-of-two-instructions-told", true)]
    [InlineData("told-about-another-report", false)]
    public async Task LF28_told_patient_says_whether_any_instruction_of_the_resend_has_a_live_record_of_telling_the_patient(string scene, bool told)
    {
        var x = await SdSetupAsync();
        var (a, resent) = await PairAsync(x);
        await ReviewCurrentOkAsync(x.F.DoctorB, resent, x.P1);
        if (scene == "told-about-another-report")
        {
            var another = await ReviewAndInstructAsync(x, x.F.DoctorB, await ImportUnrelatedAsync(x));
            await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, another, x.P1));
        }

        if (scene != "no-instruction")
        {
            var id = await InstructOkAsync(x.F.DoctorB, resent, x.P1, x.F.KindPhone);
            if (scene == "only-one-of-two-instructions-told") await InstructOkAsync(x.F.DoctorB, resent, x.P1, x.F.KindGuide);
            Guid? record = scene switch
            {
                "not-reached" => await RecordOkAsync(q => AttemptAsync(x.F.Nurse, id, x.P1, "not_reached", 10, q)),
                "completed" or "completion-marked-as-a-mistake" => await RecordOkAsync(q => CompleteAsync(x.F.Nurse, id, x.P1, requestId: q)),
                "told-about-another-report" => null,
                _ => await RecordOkAsync(q => AttemptAsync(x.F.Nurse, id, x.P1, "reached", 10, q)),
            };
            if (scene.EndsWith("marked-as-a-mistake", StringComparison.Ordinal)) await RecordOkAsync(q => RetractAsync(x.F.Nurse, id, x.P1, record!.Value, requestId: q));
            if (scene == "withdrawn-after-reached") await AssertCreatedAsync(await WithdrawAsync(x.F.DoctorB, id, x.P1));
            if (scene != "only-one-of-two-instructions-told") Assert.Equal(told, FlagOf(await FollowUpDetailOkAsync(x.F.DoctorB, x.P1, id), "toldPatient")); // 対応の詳細と同じ決め方
        }

        await UndoAsync(x, a, x.P1);
        Assert.Equal(told, FlagOf(await RemainingRowAsync(x.F.DoctorB, a, resent), "toldPatient"));
    }

    // ---------- FS-13（API の側）関わった医師に頼めないとき ----------

    [Theory]
    [Trait("Req", "REQ-605-3")]
    [Trait("Req", "REQ-604-7")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FS13_when_the_involved_doctor_is_away_another_doctor_who_instructs_on_the_resend_gets_the_notice_and_releases_the_stop(bool alreadyCompleted)
    {
        var x = await SdSetupAsync();
        var (a, resent, id) = await InstructedPairAsync(x);
        if (alreadyCompleted) await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, id, x.P1));
        await UndoAsync(x, a, x.P1);
        await AssertNoNoticeAsync(x.F.DoctorD, a);

        // 開いている指示は、取り下げてから指示し直す。対応済みの指示はそのまま新しく指示する
        if (!alreadyCompleted) await AssertCreatedAsync(await WithdrawAsync(x.F.DoctorD, id, x.P1));
        var again = await InstructOkAsync(x.F.DoctorD, resent, x.P1, x.F.KindPhone);
        await AssertDoubtEverywhereAsync(x, resent, again, false);
        await AssertStoppedByDoubtAsync(x, a, () => CompleteAsync(x.F.Nurse, again, x.P1));
        await AssertOpenListAsync(x.F.Nurse, alreadyCompleted ? 2 : 1, alreadyCompleted ? [id, again] : [again]);

        Assert.True(FlagOf(await RemainingRowAsync(x.F.DoctorD, a, resent), "concernsMe"));
        await AckAsync(x, x.F.DoctorD, a);
        await AssertDoubtEverywhereAsync(x, resent, again, true);
        await AssertDoubtEverywhereAsync(x, resent, id, true);
        await AssertOpenListAsync(x.F.Nurse, 0, again);
        await AssertCreatedAsync(await CompleteAsync(x.F.Nurse, again, x.P1));
    }
}
