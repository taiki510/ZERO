using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #542（M3-13）の受入試験：主な防御を、操作の順番を乱数で入れ替えても成り立つかで確かめる（design-and-verification.md 3.5）。
/// 守り：
/// D1 患者・照会の取り違えの防止（HZ-106・HZ-129）：照会・別の患者での頼み・古い照会の使い回し・会計済みを、どんな順で重ねても、
///    会計済みになるのは「その受付の最新の照会が found のときの、最新の照会での頼み」だけで、別の患者の応答の金額・伝票は一つも残らない。
///    期待は試験の中の小さな模型（受付ごとの、最新の照会と結果と会計済みの有無）で決める。
/// D2 1つの伝票は1つの受付の会計済みにだけ使われる（HZ-129）：同じ伝票が別々の受付に返る場面で、照会と会計済みをどんな順で重ねても、
///    会計済みになる受付は多くても1つで、使った伝票の行は会計済みの数と同じ。
/// 乱数の種は 542・5420（D1）、5421・54210（D2）。落ちたら種と操作の列（種類と番号だけ）を出す。
/// 実装前の受入テスト。Status=Pending。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue542OrderTests : Issue542Base
{
    private sealed class Model
    {
        public string? LatestId;
        public string? LatestOutcome;
        public string? OlderId;
        public bool Settled;
    }

    [Theory]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-129")]
    [InlineData(542)]
    [InlineData(5420)]
    public async Task D1_only_the_latest_found_inquiry_of_the_right_patient_settles_whatever_the_order(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        var cases = new[] { await CaseAsync(s, 1), await CaseAsync(s, 2) };
        foreach (var c in cases) await SettledAtReceiptAsync(c);
        var models = new[] { new Model(), new Model() };
        var trace = new List<string>();

        try
        {
            for (var step = 0; step < 16; step++)
            {
                var i = random.Next(2);
                var c = cases[i];
                var m = models[i];
                var other = cases[1 - i];
                switch (random.Next(5))
                {
                    case 0 or 1 when !m.Settled:
                        var mismatch = step % 2 == 1 && random.Next(2) == 0;
                        trace.Add($"inquire-{(mismatch ? "mismatch" : "found")}#{i + 1}");
                        if (mismatch) Listed(NewNumber(), c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice(), null, 99991, 99991, 0)]);
                        var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
                        m.OlderId = m.LatestId;
                        m.LatestId = InquiryIdOf(inquiry);
                        m.LatestOutcome = mismatch ? "patient_mismatch" : "found";
                        Assert.Equal(m.LatestOutcome, SettleState(inquiry));
                        break;
                    case 2 when m.LatestId is not null:
                        trace.Add($"confirm-latest#{i + 1}");
                        var latest = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, m.LatestId);
                        if (m.Settled) Assert.Equal(HttpStatusCode.Conflict, latest.StatusCode);
                        else if (m.LatestOutcome == "found") { Assert.Equal(HttpStatusCode.OK, latest.StatusCode); m.Settled = true; }
                        else Assert.Equal(HttpStatusCode.Conflict, latest.StatusCode);
                        break;
                    case 3 when m.OlderId is not null:
                        trace.Add($"confirm-older#{i + 1}");
                        Assert.Equal(HttpStatusCode.Conflict, (await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, m.OlderId)).StatusCode);
                        break;
                    case 4 when m.LatestId is not null:
                        trace.Add($"confirm-other-patient#{i + 1}");
                        var wrong = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, other.PatientId, m.LatestId);
                        await AssertProblemAsync(wrong, HttpStatusCode.Conflict, "record-context-mismatch");
                        break;
                    default:
                        trace.Add($"skip#{i + 1}");
                        break;
                }

                for (var k = 0; k < 2; k++)
                    Assert.Equal(models[k].Settled ? "settled" : "not-settled", (await EncounterStatusAsync(cases[k].EncounterId)) == "settled" ? "settled" : "not-settled");
            }

            Assert.Equal(models.Count(x => x.Settled), await ConfirmationsAsync(s.Tenant));
            Assert.Equal(0, await AdminCountAsync($"""
                SELECT count(*) FROM {ConfirmationTable} k JOIN {InquiryTable} q ON q.tenant_id = k.tenant_id AND q.id = k.inquiry_id
                WHERE k.tenant_id = @t AND q.outcome <> 'found'
                """, ("t", s.Tenant.Id)));
            Assert.Equal(0, await AdminCountAsync($"""
                SELECT count(*) FROM {InvoiceTable} v JOIN {InquiryTable} q ON q.tenant_id = v.tenant_id AND q.id = v.inquiry_id
                WHERE v.tenant_id = @t AND q.outcome <> 'found'
                """, ("t", s.Tenant.Id)));
        }
        catch (Exception ex) when (ex is Xunit.Sdk.XunitException or InvalidOperationException)
        {
            throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 [{string.Join(", ", trace)}]：{ex.Message}", ex);
        }
    }

    [Theory]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    [InlineData(5421)]
    [InlineData(54210)]
    public async Task D2_one_invoice_settles_at_most_one_encounter_whatever_the_order(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        var cases = new[] { await CaseAsync(s, 1), await CaseAsync(s, 2), await CaseAsync(s, 3) };
        var shared = NewInvoice();
        var latest = new string?[3];
        var latestOutcome = new string?[3];
        var settledBy = -1;
        var trace = new List<string>();

        try
        {
            for (var step = 0; step < 14; step++)
            {
                var i = random.Next(3);
                var c = cases[i];
                if (random.Next(2) == 0 && settledBy != i)
                {
                    trace.Add($"inquire#{i + 1}");
                    Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, shared)]); // 別々の患者の受付に、同じ伝票番号が返ってくる
                    var inquiry = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
                    latest[i] = InquiryIdOf(inquiry);
                    latestOutcome[i] = settledBy >= 0 ? "ambiguous" : "found";
                    Assert.Equal(latestOutcome[i], SettleState(inquiry));
                }
                else if (latest[i] is not null && settledBy != i)
                {
                    trace.Add($"confirm#{i + 1}");
                    var response = await ConfirmSettlementAsync(s.Clerk, c.EncounterId, c.PatientId, latest[i]!);
                    if (latestOutcome[i] != "found") Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                    else if (settledBy >= 0) await AssertProblemAsync(response, HttpStatusCode.Conflict, "invoice-settled-elsewhere"); // 照会の後に別の受付が先に使った
                    else { Assert.Equal(HttpStatusCode.OK, response.StatusCode); settledBy = i; }
                }
                else
                {
                    trace.Add($"skip#{i + 1}");
                }

                var settledNow = 0;
                foreach (var x in cases) if (await EncounterStatusAsync(x.EncounterId) == "settled") settledNow++;
                Assert.Equal(settledBy >= 0 ? 1 : 0, settledNow);
            }

            Assert.Equal(settledBy >= 0 ? 1 : 0, await ConfirmationsAsync(s.Tenant));
            Assert.Equal(settledBy >= 0 ? 1 : 0, await ConfirmedInvoicesAsync(s.Tenant));
        }
        catch (Exception ex) when (ex is Xunit.Sdk.XunitException or InvalidOperationException)
        {
            throw new Xunit.Sdk.XunitException($"種 {seed}、操作の列 [{string.Join(", ", trace)}]：{ex.Message}", ex);
        }
    }
}
