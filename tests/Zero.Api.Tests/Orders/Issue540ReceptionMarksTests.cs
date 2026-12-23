using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Zero.Api.Tests.Auth;
using Zero.Modules.Orders;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 受付一覧の処方の3つの印（prescriptionCorrectionInProgress・prescriptionsAllCancelled・prescriptionSlipReissueRequired）と、
/// 処方箋を印刷した後の知らせの口（訂正の確定・取消の応答の printedSlipAffected）の試験（#540、受入条件の3。prescriptions.md 15.7・15.9・15.15）。
/// 臨床安全レビューの M2 で足した（実装者が書いた）。同じ読みの2人の患者 P1・P1' の受付を並べ、印が対象の受付の行にだけ出て、別の受付の行に出ないことを見る（HZ-010 の形の取り違え）。
/// 印刷した処方箋そのものを使う確かめは #541 の試験（Issue541SlipHandoverTests など）にあるので、ここでは処方箋の判定（IPrescriptionSlipState）は試験用に「指定した処方は再発行が要る」と答えるものに差し替える。
/// 危険事象：HZ-141（置き去りの訂正の下書き）、HZ-108（取り違えた受付の後始末）、REQ-405 の2・4（古い処方箋の回収）。
/// </summary>
public sealed class Issue540ReceptionMarksTests : Issue540Base
{
    private readonly FakeSlips _slips = new();

    protected override void ConfigureHost(IWebHostBuilder builder) =>
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IPrescriptionSlipState>();
            services.AddSingleton<IPrescriptionSlipState>(_slips);
        });

    /// <summary>試験用の判定：Reissue に入れた処方だけを「印刷した処方箋が今の確定版でない」と答える。</summary>
    private sealed class FakeSlips : IPrescriptionSlipState
    {
        public ConcurrentDictionary<Guid, bool> Reissue { get; } = new();

        // 口の形は #541 で変わった（prescription-slips.md 4.2。確かめる中身は同じ）
        public Task<IReadOnlyDictionary<Guid, PrescriptionSlipFlags>> ReadAsync(IReadOnlyCollection<Guid> prescriptions, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, PrescriptionSlipFlags>>(
                prescriptions.Where(Reissue.ContainsKey).Distinct().ToDictionary(p => p, _ => new PrescriptionSlipFlags(true, false)));

        public Task<bool> AffectedAsync(Guid prescription, int endedVersion, DateTimeOffset? endedAt, CancellationToken cancellationToken) =>
            Task.FromResult(Reissue.ContainsKey(prescription));
    }

    private static async Task<(bool Correcting, bool AllCancelled, bool Reissue)> MarksAsync(Browser clerk, string encounterId)
    {
        var row = RowOf(await ListAsync(clerk), encounterId);
        Assert.NotNull(row);
        return (row["prescriptionCorrectionInProgress"]!.GetValue<bool>(), row["prescriptionsAllCancelled"]!.GetValue<bool>(),
            row["prescriptionSlipReissueRequired"]!.GetValue<bool>());
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-141")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ141_HZ108_correction_in_progress_and_all_cancelled_marks_appear_only_on_the_row_of_the_corrected_or_cancelled_encounter()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (_, rx1v1) = await FinalizedRxAsync(s, m, p1, e1);
        var (rx2, rx2v1) = await FinalizedRxAsync(s, m, p2, e2);
        Assert.NotEqual(rx1v1, rx2v1);
        Assert.Equal((false, false, false), await MarksAsync(s.Clerk, e1));
        Assert.Equal((false, false, false), await MarksAsync(s.Clerk, e2));

        // P1' の処方だけを訂正中にする：P1' の行にだけ「処方の訂正中」が出る
        var c = await StartCorrectionOkAsync(s.Physician, rx2, p2, e2, rx2v1);
        Assert.Equal((true, false, false), await MarksAsync(s.Clerk, e2));
        Assert.Equal((false, false, false), await MarksAsync(s.Clerk, e1));

        // 訂正の下書きを破棄すると、印は消える
        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(s.Physician, rx2, p2, e2, c)).StatusCode);
        Assert.Equal((false, false, false), await MarksAsync(s.Clerk, e2));

        // 両方の受付を診察終了にする（「処方はすべて取消」は診察終了・会計待ちの受付の印）
        await FinishExaminationAsync(s, p1, e1);
        await FinishExaminationAsync(s, p2, e2);
        Assert.Equal((false, false, false), await MarksAsync(s.Clerk, e2));

        // P1' の処方を取り違えで取消す：P1' の行にだけ「処方はすべて取消」が出る。P1 の行には出ない
        var cancelled = await CancelRxOkAsync(s.Physician, rx2, p2, e2, rx2v1, cause: "mixup");
        Assert.True((bool)cancelled["encounterPrescriptionsAllCancelled"]!);
        Assert.False((bool)cancelled["printedSlipAffected"]!);
        Assert.Equal((false, true, false), await MarksAsync(s.Clerk, e2));
        Assert.Equal((false, false, false), await MarksAsync(s.Clerk, e1));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-108")]
    public async Task HZ108_all_cancelled_mark_is_not_shown_while_another_prescription_of_the_same_encounter_is_live()
    {
        var (s, m, p, e) = await OneEncounterAsync();
        var (rxA, vA) = await FinalizedRxAsync(s, m, p, e);
        await FinalizedRxAsync(s, m, p, e, "2");
        await FinishExaminationAsync(s, p, e);

        var cancelled = await CancelRxOkAsync(s.Physician, rxA, p, e, vA);
        Assert.False((bool)cancelled["encounterPrescriptionsAllCancelled"]!);
        Assert.Equal((false, false, false), await MarksAsync(s.Clerk, e));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "NFR-016-4")]
    public async Task Logs_of_corrections_cancellations_and_their_refusals_carry_no_reason_drug_name_or_patient_name()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (rx1, rx1v1) = await FinalizedRxAsync(s, m, p1, e1);
        var (rx2, rx2v1) = await FinalizedRxAsync(s, m, p2, e2);
        var rx1v2 = await CorrectOkAsync(s, m, rx1, p1, e1, rx1v1, reason: "架空の理由：ログに出ない訂正の理由");
        Assert.Equal(HttpStatusCode.Conflict, (await CancelRxAsync(s.Physician, rx2, p1, e1, rx2v1, reason: "架空の理由：ログに出ない拒まれた取消")).StatusCode); // 照合で拒む
        Assert.Equal(HttpStatusCode.Conflict, (await CancelRxAsync(s.Physician, rx1, p1, e1, rx1v1, reason: "架空の理由：ログに出ない古い版の取消")).StatusCode);
        await CancelRxOkAsync(s.Physician, rx1, p1, e1, rx1v2, cause: "mixup");

        var lines = Logs.Lines;
        Assert.NotEmpty(lines);
        foreach (var secret in new[] { "架空の理由", "ログに出ない", "重複して確定した", DrugAName, "架空　太郎", "カクウ　タロウ" })
        {
            Assert.DoesNotContain(lines, l => l.Contains(secret, StringComparison.Ordinal));
        }
    }

    [Fact]
    [Trait("Req", "REQ-405-2")]
    [Trait("Req", "REQ-405-4")]
    [Trait("Hazard", "HZ-141")]
    public async Task REQ405_2_when_the_slip_state_says_reissue_required_the_list_row_and_the_correction_and_cancel_responses_carry_it_only_for_that_prescription()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (rx1, rx1v1) = await FinalizedRxAsync(s, m, p1, e1);
        var (rx2, rx2v1) = await FinalizedRxAsync(s, m, p2, e2);

        // 判定が P1' の処方だけを「再発行が要る」と答える：受付一覧の P1' の行にだけ印が出る
        _slips.Reissue[Guid.Parse(rx2)] = true;
        Assert.Equal((false, false, true), await MarksAsync(s.Clerk, e2));
        Assert.Equal((false, false, false), await MarksAsync(s.Clerk, e1));

        // 訂正の確定の応答：P1' の処方では printedSlipAffected が真、P1 の処方では偽
        var c2 = await StartAndSaveCorrectionAsync(s, m, rx2, p2, e2, rx2v1);
        var f2 = await FinalizeRxAsync(s.Physician, rx2, p2, e2, c2.Revision);
        Assert.Equal(HttpStatusCode.OK, f2.StatusCode);
        var f2Json = (await JsonOf(f2))!;
        Assert.True((bool)f2Json["printedSlipAffected"]!);
        var rx2v2 = (string)f2Json["versionId"]!;

        var c1 = await StartAndSaveCorrectionAsync(s, m, rx1, p1, e1, rx1v1);
        var f1 = await FinalizeRxAsync(s.Physician, rx1, p1, e1, c1.Revision);
        Assert.Equal(HttpStatusCode.OK, f1.StatusCode);
        var f1Json = (await JsonOf(f1))!;
        Assert.False((bool)f1Json["printedSlipAffected"]!);
        var rx1v2 = (string)f1Json["versionId"]!;

        // 取消の応答：P1' の処方では真、P1 の処方では偽
        Assert.True((bool)(await CancelRxOkAsync(s.Physician, rx2, p2, e2, rx2v2))["printedSlipAffected"]!);
        Assert.False((bool)(await CancelRxOkAsync(s.Physician, rx1, p1, e1, rx1v2))["printedSlipAffected"]!);
        Assert.True((await MarksAsync(s.Clerk, e2)).Reissue);
        Assert.False((await MarksAsync(s.Clerk, e1)).Reissue);
    }
}
