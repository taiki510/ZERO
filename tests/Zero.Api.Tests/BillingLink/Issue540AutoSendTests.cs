using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 処方の訂正（#540、リスクA）の、確定と同時の送信（背景の処理。ADR-0038、billing-automation.md 8.4）の受入試験。実装より先に qa が書いた。実装前なので Status=Pending。
/// 設計は docs/specs/prescriptions.md 15.8 の0・15.12・15.15：訂正の下書きがある受付では、背景の処理の中途データの送信も手順4を通り、
/// 「ほかの 409」として blocked（符号 open-prescription-correction）になる。臨床安全レビュー（PR #607）の M2 で足した。
/// 推測した点：blocked の種類（blockedKind）は、手で送るときの 409 と同じ中途データの送信なので medical_data。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue540AutoSendTests : Issue434Base
{
    [Fact]
    [Trait("Req", "REQ-405-3")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task B6_an_open_correction_draft_blocks_the_automatic_send_on_finalize_with_open_prescription_correction_and_nothing_is_sent()
    {
        // 場面：医師が送る前に量の誤りに気づいて訂正の下書きを作り、そのまま次の患者に移る。その後、背景の処理が中途データを送ろうとする。
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1); // 記録と処方を確定（送っていない）
        var rx = r.R.Prescriptions[0];
        var started = await r.S.Physician.PostAsync($"/api/prescriptions/{rx.PrescriptionId}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["baseVersionId"] = rx.VersionId,
        });
        Assert.True(started.StatusCode == HttpStatusCode.Created, $"訂正の作成が {(int)started.StatusCode}: {await started.Content.ReadAsStringAsync(Ct)}");
        await LinkLaterAsync(r, 1);
        var written = await Written431Async(s.Tenant);

        await RoundAsync(s);

        Assert.Equal(("blocked", "open-prescription-correction", "medical_data"), await JobOutcomeAsync(r.EncounterId));
        Assert.Empty(await SubmissionsOfAsync(r.EncounterId)); // 送信の行が増えない
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync")); // 誤りと分かっている元の版がレセコンに届かない
        var shown = await AutoSendAsync(s.Clerk, r.EncounterId);
        Assert.Equal(("blocked", "open-prescription-correction", "medical_data"), (StateName(shown), (string?)shown!["blockedCode"], (string?)shown["blockedKind"]));

        // 次の回りでも送らない（止まったまま。医事職員が、医師の訂正の確定か破棄の後に手で送る）
        await RoundAsync(s);
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        Assert.Empty(await SubmissionsOfAsync(r.EncounterId));
        Assert.Equal(written, await Written431Async(s.Tenant)); // 中途データの台帳も受付の状態（診察終了のまま。会計待ちに進まない）も変わらない
    }
}
