using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 対応の一覧（7.3）と件数（7.3a）を SQL の側で絞っても、出る指示・件数・並び・閲覧の記録が変わらないこと（#950。PR #940 のコードレビュー R2・R3・R6）。
/// 設計メモ docs/specs/lab-result-followups.md の 6.6 の3・6.6a の2と3・6.7・6.8・7.3・7.3a・8節。qa が、実装とは別に書いた。
/// 今の実装（医療機関の全部の指示を読んでからアプリで絞る）でも通る回帰試験で、絞り方を変えたときに、境界の指示が黙って落ちる・余分に出ることを見つけるためのもの。
/// 「SQL の側で絞っているか」そのものは、この試験では確かめない（差分のレビューで見る）。
/// </summary>
public sealed class Issue950FollowUpListTests : Issue536LabFollowUpTestBase
{
    /// <summary>6.8 の境界になる指示を1つずつ置いた場面。どれも看護師の種類で、指示した順に並ぶ（ClerkOpen・DoctorOpen だけ別の職種）。</summary>
    private sealed record Scene(
        LfCtx F, Guid Pending, Guid Unreached, Guid DoneCalm, Guid DoneCorrected, Guid DoneCorrectionAcked, Guid DoneBlocked, Guid DoneBlockedAcked,
        Guid WithdrawnCorrected, Guid Stopped, Guid StoppedAcked, Guid DoneUnlinked, Guid WithdrawnReachedUnlinked, Guid WithdrawnUnlinked, Guid OpenCorrected, Guid OpenBlockedAcked,
        Guid ClerkOpen, Guid DoctorOpen);

    private async Task<Scene> SceneAsync()
    {
        var f = await LfSetupAsync();
        var p1 = f.C.P1;
        async Task<(string Report, Guid Id)> NewAsync(string accession, int person = 1, Guid? kind = null)
        {
            var report = await ReviewedReportAsync(f, accession, person);
            return (report, await InstructOkAsync(f.DoctorA, report, person == 1 ? p1 : f.C.P2, kind ?? f.KindPhone));
        }

        async Task DoneAsync(Guid id, string patient) => await RecordOkAsync(q => CompleteAsync(f.Nurse, id, patient, requestId: q));
        async Task CorrectAsync(string accession) => await ImportOkAsync(f.Clerk, Batch(TwoItems(f.C, accession, hba1c: "8.80")));
        async Task BlockAsync(string accession) => Assert.Equal("report-identity-changed", CodeOf(await ImportAsync(f.Clerk, Batch(TwoItems(f.C, accession, number: f.C.N2)))));

        var pending = await NewAsync("F950-01");
        var unreached = await NewAsync("F950-02");
        await RecordOkAsync(q => AttemptAsync(f.Nurse, unreached.Id, p1, "not_reached", 30, q));
        var doneCalm = await NewAsync("F950-03");
        await DoneAsync(doneCalm.Id, p1);
        var doneCorrected = await NewAsync("F950-04");
        await DoneAsync(doneCorrected.Id, p1);
        await CorrectAsync("F950-04");
        var doneCorrectionAcked = await NewAsync("F950-05");
        await DoneAsync(doneCorrectionAcked.Id, p1);
        await CorrectAsync("F950-05");
        AssertSuccess(await CorrectionAckAsync(f.Nurse, doneCorrectionAcked.Id, p1, doneCorrectionAcked.Report));
        var doneBlocked = await NewAsync("F950-06");
        await DoneAsync(doneBlocked.Id, p1);
        await BlockAsync("F950-06");
        var doneBlockedAcked = await NewAsync("F950-07");
        await DoneAsync(doneBlockedAcked.Id, p1);
        await BlockAsync("F950-07");
        AssertSuccess(await FollowUpBlockedAckAsync(f.Nurse, doneBlockedAcked.Id, p1, doneBlockedAcked.Report));
        var withdrawnCorrected = await NewAsync("F950-08");
        AssertSuccess(await WithdrawAsync(f.DoctorA, withdrawnCorrected.Id, p1));
        await CorrectAsync("F950-08");
        var stopped = await NewAsync("F950-09");
        await UndoAndConfirmAsync(f, stopped.Report, p1);
        var stoppedAcked = await NewAsync("F950-10");
        await UndoAndConfirmAsync(f, stoppedAcked.Report, p1);
        AssertSuccess(await FollowUpUnlinkAckAsync(f.Nurse, stoppedAcked.Id, p1));
        var doneUnlinked = await NewAsync("F950-11", person: 2);
        await DoneAsync(doneUnlinked.Id, f.C.P2);
        await UndoAndConfirmAsync(f, doneUnlinked.Report, f.C.P2);
        var withdrawnReachedUnlinked = await NewAsync("F950-12");
        await RecordOkAsync(q => AttemptAsync(f.Nurse, withdrawnReachedUnlinked.Id, p1, "reached", 20, q));
        AssertSuccess(await WithdrawAsync(f.DoctorA, withdrawnReachedUnlinked.Id, p1));
        await UndoAndConfirmAsync(f, withdrawnReachedUnlinked.Report, p1);
        var withdrawnUnlinked = await NewAsync("F950-13");
        AssertSuccess(await WithdrawAsync(f.DoctorA, withdrawnUnlinked.Id, p1));
        await UndoAndConfirmAsync(f, withdrawnUnlinked.Report, p1);
        var openCorrected = await NewAsync("F950-14");
        await CorrectAsync("F950-14");
        var openBlockedAcked = await NewAsync("F950-15");
        await BlockAsync("F950-15");
        AssertSuccess(await FollowUpBlockedAckAsync(f.Nurse, openBlockedAcked.Id, p1, openBlockedAcked.Report));
        var clerkOpen = await NewAsync("F950-16", kind: f.KindClerk);
        await CorrectAsync("F950-16");
        var doctorOpen = await NewAsync("F950-17", kind: f.KindExplain);
        return new Scene(f, pending.Id, unreached.Id, doneCalm.Id, doneCorrected.Id, doneCorrectionAcked.Id, doneBlocked.Id, doneBlockedAcked.Id, withdrawnCorrected.Id,
            stopped.Id, stoppedAcked.Id, doneUnlinked.Id, withdrawnReachedUnlinked.Id, withdrawnUnlinked.Id, openCorrected.Id, openBlockedAcked.Id, clerkOpen.Id, doctorOpen.Id);
    }

    /// <summary>
    /// 結び付けを取り消し、その場で、残りの報告も確認している医師Bが取消の知らせを確かめる。場面の報告はどれも同じ患者・同じ指示・同じ採取日なので、確かめないと、
    /// 残りの指示のすべてに同じ検体の疑い（#1169 の 6.6b）が付いて、6.8 の並びのほかの境界を見分けられない。疑いの付いた指示の並びと件数は、
    /// Issue950FollowUpListSqlTests（種 951）と Issue1169SpecimenDoubt*Tests が確かめる。
    /// </summary>
    private async Task UndoAndConfirmAsync(LfCtx f, string report, string patient)
    {
        var linkNo = await LiveLinkNoAsync(report);
        await UnlinkLiveAsync(f, report, patient);
        AssertSuccess(await UnlinkAckAsync(f.DoctorB, report, linkNo, patient));
    }

    private static string[] Ids(params Guid[] ids) => ids.Select(i => i.ToString()).ToArray();

    private static string[] IdsOf(JsonNode list, string name = "items") => Items(list, name).Select(i => (string)i["followUpId"]!).ToArray();

    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Req", "REQ-605-4")]
    [Trait("Hazard", "HZ-574")]
    [Trait("Hazard", "HZ-576")]
    public async Task R2_R3_every_boundary_instruction_is_in_exactly_the_list_6_8_says_in_the_order_it_says_and_the_counts_match()
    {
        var s = await SceneAsync();
        var f = s.F;

        // 開いているもの：開いた指示と、確かめを待つ閉じた指示（完了の後の訂正・取り込めていない訂正）。並びは、印のあるものが先、その中で指示の古い順。
        // 取り下げた指示は印が付いても出さない（6.6 の3・6.6a の2）。確かめ済みの印は「確かめを待つ」に入れない（6.6a の3）
        var open = await ListOkAsync(f.Nurse);
        Assert.Equal(Ids(s.DoneCorrected, s.DoneBlocked, s.OpenCorrected, s.Pending, s.Unreached, s.OpenBlockedAcked), IdsOf(open));
        Assert.Equal(6, (int)open["totalCount"]!);
        Assert.Equal(2, (int)open["correctionMarkCount"]!);
        Assert.Equal(1, (int)open["blockedCorrectionCount"]!);
        Assert.True((bool)RowOf(open, s.OpenBlockedAcked)!["blockedCorrection"]!["acknowledged"]!);

        // 取消の知らせ：中止と、連絡した事実のあるもの（完了・つながってから取り下げ）。確かめ済み・連絡せずに取り下げたものは出ない。取消の古い順
        Assert.Equal(Ids(s.Stopped, s.DoneUnlinked, s.WithdrawnReachedUnlinked), IdsOf(open, "unlinkNotices"));
        Assert.Equal([false, true, true], Items(open, "unlinkNotices").Select(n => (bool)n["contactedPatient"]!));
        Assert.Equal(3, (int)open["unlinkNoticeCount"]!);

        // 閉じたもの：完了・取り下げ・確かめ済みの中止。確かめていない中止は出ない。並びは指示の古い順
        var closed = await ListOkAsync(f.Nurse, include: "closed");
        Assert.Equal(
            Ids(s.DoneCalm, s.DoneCorrected, s.DoneCorrectionAcked, s.DoneBlocked, s.DoneBlockedAcked, s.WithdrawnCorrected, s.StoppedAcked, s.DoneUnlinked, s.WithdrawnReachedUnlinked, s.WithdrawnUnlinked),
            IdsOf(closed));

        // 件数（7.3a）は、同じ範囲の一覧と同じ
        var count = await CountOkAsync(f.Nurse);
        Assert.Equal((6, 0, 8, 2, 1, 3), Counts(count));

        // 担当の職種ごと：医事職員・医師には自分の職種の種類だけ。指示した医師の scope=instructed は職種によらず自分の指示すべて
        Assert.Equal(Ids(s.ClerkOpen), IdsOf(await ListOkAsync(f.Clerk)));
        Assert.Empty(Items(await ListOkAsync(f.Clerk), "unlinkNotices"));
        Assert.Equal((1, 0, 8, 1, 0, 0), Counts(await CountOkAsync(f.Clerk)));
        Assert.Equal(Ids(s.DoctorOpen), IdsOf(await ListOkAsync(f.DoctorA)));
        Assert.Equal(Ids(s.DoneCorrected, s.DoneBlocked, s.OpenCorrected, s.ClerkOpen, s.Pending, s.Unreached, s.OpenBlockedAcked, s.DoctorOpen), IdsOf(await ListOkAsync(f.DoctorA, "instructed")));
        Assert.Equal((1, 8, 8, 0, 0, 0), Counts(await CountOkAsync(f.DoctorA)));
        Assert.Equal((1, 0, 8, 0, 0, 0), Counts(await CountOkAsync(f.DoctorB))); // 指示していない医師の instructed は0
    }

    private static (int Role, int Instructed, int All, int Corrections, int Blocked, int Notices) Counts(JsonNode count) =>
        ((int)count["role"]!, (int)count["instructed"]!, (int)count["all"]!, (int)count["correctionMarks"]!, (int)count["blockedCorrections"]!, (int)count["unlinkNotices"]!);

    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Hazard", "HZ-574")]
    public async Task R2_a_limited_list_keeps_the_first_rows_the_whole_counts_and_every_unlink_notice()
    {
        var s = await SceneAsync();
        var limited = await ListOkAsync(s.F.Nurse, limit: 1);
        // 印のあるものが先の並びのまま先頭だけを出し、件数は切る前の全体（切った行から数えない）
        Assert.Equal(Ids(s.DoneCorrected), IdsOf(limited));
        Assert.Equal(6, (int)limited["totalCount"]!);
        Assert.Equal(2, (int)limited["correctionMarkCount"]!);
        Assert.Equal(1, (int)limited["blockedCorrectionCount"]!);
        // 取消の知らせは limit で切らない（黙って落とすと、伝えた患者への訂正の連絡の判断が抜ける。HZ-572）
        Assert.Equal(3, Items(limited, "unlinkNotices").Length);
        Assert.Equal(3, (int)limited["unlinkNoticeCount"]!);
    }

    [Fact]
    [Trait("Req", "NFR-tenant-isolation")]
    [Trait("Hazard", "HZ-570")]
    public async Task R2_R3_another_tenants_instructions_and_notices_never_enter_the_list_or_the_counts_and_each_row_keeps_its_own_patient()
    {
        var f = await LfSetupAsync();
        var g = await LfSetupAsync("kakuu-02", "架空第二クリニック");
        // 同じ受付番号・同じ種類の符号で、開いたもの・訂正の印・取消の知らせを両方の医療機関に作る（件数は変える）
        var own1 = await InstructOkAsync(f.DoctorA, await ReviewedReportAsync(f, "F950T-1"), f.C.P1, f.KindPhone);
        var own2 = await InstructOkAsync(f.DoctorA, await ReviewedReportAsync(f, "F950T-2", person: 2), f.C.P2, f.KindPhone);
        foreach (var accession in new[] { "F950T-1", "F950T-2", "F950T-3" })
        {
            await InstructOkAsync(g.DoctorA, await ReviewedReportAsync(g, accession), g.C.P1, g.KindPhone);
        }

        await ImportOkAsync(g.Clerk, Batch(TwoItems(g.C, "F950T-1", hba1c: "8.80")));
        var unlinked = await ReviewedReportAsync(g, "F950T-4");
        await InstructOkAsync(g.DoctorA, unlinked, g.C.P1, g.KindPhone);
        await UnlinkLiveAsync(g, unlinked, g.C.P1);

        foreach (var scope in new[] { "role", "all" })
        {
            var list = await ListOkAsync(f.Nurse, scope);
            Assert.Equal(Ids(own1, own2), IdsOf(list));
            Assert.Equal((2, 0, 0, 0), ((int)list["totalCount"]!, (int)list["correctionMarkCount"]!, (int)list["blockedCorrectionCount"]!, (int)list["unlinkNoticeCount"]!));
            Assert.Empty(Items(list, "unlinkNotices"));
            // 行の患者の組は、その指示の患者のもの（P1 と P2 を組み替えない）
            Assert.Equal((f.C.P1, f.C.N1), ((string)RowOf(list, own1)!["patientId"]!, (string)RowOf(list, own1)!["patientNumber"]!));
            Assert.Equal((f.C.P2, f.C.N2), ((string)RowOf(list, own2)!["patientId"]!, (string)RowOf(list, own2)!["patientNumber"]!));
        }

        Assert.Equal((2, 0, 2, 0, 0, 0), Counts(await CountOkAsync(f.Nurse)));
        Assert.Equal((3, 0, 3, 1, 0, 1), Counts(await CountOkAsync(g.Nurse)));
    }

    [Fact]
    [Trait("Req", "REQ-704-1")]
    [Trait("Hazard", "HZ-572")]
    public async Task R6_reading_the_list_records_one_list_view_and_one_patient_view_per_former_patient_in_the_notices_and_the_count_records_none()
    {
        var f = await LfSetupAsync();
        // P1 の知らせを2件、P2 の知らせを1件、開いた指示を P1 に1件
        foreach (var (accession, person) in new[] { ("F950A-1", 1), ("F950A-2", 1), ("F950A-3", 2) })
        {
            var patient = person == 1 ? f.C.P1 : f.C.P2;
            var report = await ReviewedReportAsync(f, accession, person);
            await InstructOkAsync(f.DoctorA, report, patient, f.KindPhone);
            await UnlinkLiveAsync(f, report, patient);
        }

        await InstructOkAsync(f.DoctorA, await ReviewedReportAsync(f, "F950A-4"), f.C.P1, f.KindPhone);
        async Task<long> ViewsAsync(string patient) => await CountAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'patient.viewed' AND outcome = 'succeeded' AND patient_id::text = @p",
            ("t", f.S.Tenant.Id), ("p", patient));
        async Task<(long Lists, long P1, long P2)> NowAsync() =>
            (await LfAuditCountAsync(f.S.Tenant, "lab_followups.viewed"), await ViewsAsync(f.C.P1), await ViewsAsync(f.C.P2));

        var before = await NowAsync();
        Assert.Equal(3, Items(await ListOkAsync(f.Nurse), "unlinkNotices").Length);
        var afterList = await NowAsync();
        Assert.Equal((before.Lists + 1, before.P1 + 1, before.P2 + 1), afterList);

        // 知らせを出さない読み（閉じたもの・別の職種）では、前の患者を見たことにしない
        await ListOkAsync(f.Nurse, include: "closed");
        await ListOkAsync(f.Clerk);
        Assert.Equal((afterList.Lists + 2, afterList.P1, afterList.P2), await NowAsync());

        // 件数だけの読みは、患者を見た記録も一覧を見た記録も残さない
        var beforeCount = await NowAsync();
        await CountOkAsync(f.Nurse);
        Assert.Equal(beforeCount, await NowAsync());
    }

    [Fact]
    [Trait("Req", "REQ-605-2")]
    [Trait("Hazard", "HZ-574")]
    public async Task R2_R3_seed_950_whatever_order_things_happen_in_the_counts_always_equal_the_lists_and_no_open_instruction_is_missing()
    {
        // 主な防御の、順番を変えた確かめ（design-and-verification.md 3.5）。種 950
        var random = new Random(950);
        var f = await LfSetupAsync();
        var all = new List<(string Report, string Accession, string Patient, Guid Id)>();
        var ops = new List<string>();
        for (var i = 0; i < 24; i++)
        {
            var op = all.Count < 2 ? 0 : random.Next(6);
            var target = all.Count == 0 ? default : all[random.Next(all.Count)];
            switch (op)
            {
                case 0:
                    var person = 1 + random.Next(2);
                    var patient = person == 1 ? f.C.P1 : f.C.P2;
                    var accession = $"F950S-{i}";
                    var report = await ReviewedReportAsync(f, accession, person);
                    all.Add((report, accession, patient, await InstructOkAsync(f.DoctorA, report, patient, random.Next(3) == 0 ? f.KindClerk : f.KindPhone)));
                    ops.Add($"指示 {i}");
                    break;
                case 1:
                    ops.Add($"試み {(await AttemptAsync(f.DoctorA, target.Id, target.Patient, "not_reached")).StatusCode}");
                    break;
                case 2:
                    ops.Add($"完了 {(await CompleteAsync(f.DoctorA, target.Id, target.Patient)).StatusCode}");
                    break;
                case 3:
                    ops.Add($"取り下げ {(await WithdrawAsync(f.DoctorA, target.Id, target.Patient)).StatusCode}");
                    break;
                case 4:
                    if (await CountAsync("SELECT count(*) FROM orders.lab_result_link l WHERE l.report_id = @r AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)", ("r", Guid.Parse(target.Report))) == 1)
                    {
                        await UndoAndConfirmAsync(f, target.Report, target.Patient);
                        ops.Add("結び付けの取消");
                    }

                    break;
                default:
                    ops.Add($"知らせの確かめ {(await FollowUpUnlinkAckAsync(f.DoctorA, target.Id, target.Patient)).StatusCode}");
                    break;
            }

            var trail = $"種 950、操作の列：{string.Join(" → ", ops)}";
            var expectedOpen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var x in all)
            {
                if (await ExpectedStateAsync(x.Id) is StatePending or StateUnreached)
                {
                    expectedOpen.Add(x.Id.ToString());
                }
            }

            var shown = new HashSet<string>(StringComparer.Ordinal);
            foreach (var browser in new[] { f.Nurse, f.Clerk })
            {
                var list = await ListOkAsync(browser);
                var count = await CountOkAsync(browser);
                Assert.True((int)count["role"]! == Items(list).Length && (int)list["totalCount"]! == Items(list).Length, trail);
                Assert.True((int)count["unlinkNotices"]! == Items(list, "unlinkNotices").Length, trail);
                foreach (var row in Items(list).Concat(Items(list, "unlinkNotices")))
                {
                    Assert.True((string)row["patientId"]! == all.Single(x => x.Id.ToString() == (string)row["followUpId"]!).Patient, trail);
                }

                foreach (var id in IdsOf(list))
                {
                    Assert.True(shown.Add(id), trail); // 2つの職種の一覧に同じ指示を出さない
                }
            }

            Assert.True(expectedOpen.SetEquals(shown), trail); // この列には訂正がないので、開いた指示とちょうど同じ
        }
    }
}
