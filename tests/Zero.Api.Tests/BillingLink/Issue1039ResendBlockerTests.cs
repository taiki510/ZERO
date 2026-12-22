using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1039 の2（リスクA。PR #1020 のセキュリティ E2）の受入試験：同じ世代の送り直し（<c>/resends</c>）も、受付のロックの後に止まる理由を確かめ、
/// 当たれば何も書かずに 409 を返す。訂正の下書きは今の確定版を変えないので、<c>source-changed-since-submission</c> では止まらず、
/// 誤りと分かった訂正前の処方がレセコンに送られていた（prescriptions.md 15.8 の0「訂正の前の量がレセコンに届く道を作らない」）。
/// 確定した内容が変わった後の送り直しの 409 は既にある試験（Issue431DeletionTests・LN-07）が確かめている。
/// 危険事象：HZ-111（主）、HZ-106、HZ-170。
/// </summary>
public sealed class Issue1039ResendBlockerTests : Issue543ScreenBase
{
    private async Task<(Ready543 R, Ng543 Ng, string Md)> RejectedAsync()
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        var ng = await FinalizedNgAsync(r);
        return (r, ng, await RejectedMdAsync(r));
    }

    /// <summary>止まる理由を1つ作り、片付ける操作を返す（どれも、確定した版の集まりを変えない）。</summary>
    private async Task<Func<Task>> BlockAsync(Ready543 r, Ng543 ng, string reason)
    {
        switch (reason)
        {
            case "処方の訂正の下書き":
                var rx = await StartRxCorrectionAsync(r, r.R.Prescriptions[0]);
                return () => DiscardRxCorrectionAsync(r, rx);
            case "栄養指導の記録の下書き":
                var d = await NgDraftAsync(r.S, r.EncounterId, r.PatientId, null);
                return () => DiscardNgAsync(r.S, r.EncounterId, r.PatientId, d.RecordId, d.VersionNumber, d.AttemptNumber, d.Revision);
            case "栄養指導の記録の訂正の下書き":
                var c = await NgCorrectionDraftAsync(r.S, r.EncounterId, r.PatientId, ng, 45);
                return () => DiscardNgAsync(r.S, r.EncounterId, r.PatientId, ng.RecordId, c.VersionNumber, c.AttemptNumber, c.Revision);
            default:
                throw new ArgumentOutOfRangeException(nameof(reason), reason, null);
        }
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-405-3")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-170")]
    [InlineData("処方の訂正の下書き", "open-prescription-correction")]
    [InlineData("栄養指導の記録の下書き", "open-nutrition-record-drafts")]
    [InlineData("栄養指導の記録の訂正の下書き", "open-nutrition-record-drafts")]
    public async Task E2_a_resend_while_a_draft_is_open_is_409_with_the_reason_writes_and_sends_nothing_and_passes_after_it_is_discarded(string reason, string code)
    {
        var (r, ng, md) = await RejectedAsync();
        var clear = await BlockAsync(r, ng, reason);
        var before = await Written543Async(r.S.Tenant);
        var submits = CallsOf("SubmitMedicalDataAsync");

        var text = await AssertRefusedAsync(await ResendMdAsync(r, md), code, r, before, submits);

        // 中身を返さない（REQ-701。薬・検査の名前、栄養指導の記録の4欄と記録の ID）
        foreach (var word in NgSoap.Concat([DrugAName, DrugA, LabNames[Hba1c], ng.RecordId])) Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(ReceivedRaw(r.S.Tenant.Id));
        Assert.Single(await AttemptsOfAsync(md));

        await clear();
        Assert.Equal("accepted", Status(await StateAsync(await ResendMdAsync(r, md), HttpStatusCode.OK)));
        Assert.Single(ReceivedRaw(r.S.Tenant.Id));
        Assert.Equal(2, (await AttemptsOfAsync(md)).Count);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task E2_a_resend_after_the_patient_number_was_moved_to_another_patient_is_409_patient_link_changed_and_sends_nothing()
    {
        // 結び付けの後に、レセコンの患者番号の対応が別の患者へ付け替えられた（今は操作がないので、管理用の接続で作る）
        var (r, _, md) = await RejectedAsync();
        var other = await PatientAsync(r.S, 2, NewNumber());
        await MovePatientLinkAsOwnerAsync(r.S, r.R.Number, r.PatientId, NewNumber(), other.PatientId);
        var before = await Written543Async(r.S.Tenant);
        var submits = CallsOf("SubmitMedicalDataAsync");

        var text = await AssertRefusedAsync(await ResendMdAsync(r, md), "patient-link-changed", r, before, submits);

        Assert.DoesNotContain(other.PatientId, text, StringComparison.OrdinalIgnoreCase); // 別の患者の ID を返さない
        Assert.Empty(ReceivedRaw(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-405-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task E2_a_correction_draft_started_while_the_receipt_side_list_is_being_read_stops_the_resend_on_reentry()
    {
        // 送り直しの送る前の確かめでトランザクションを抜けて一覧を読んでいる間に、医師が訂正を始める（入り直しの後の確かめを外すと落ちる）
        var (r, _, md) = await RejectedAsync();
        var submits = CallsOf("SubmitMedicalDataAsync");
        var held = Hold("FindMedicalDataAsync");
        var request = ResendMdAsync(r, md);
        string before;
        try
        {
            await held.EnteredAsync(request);
            await StartRxCorrectionAsync(r, r.R.Prescriptions[0]);
            before = await Written543Async(r.S.Tenant);
        }
        finally
        {
            held.Release();
        }

        await AssertRefusedAsync(await request, "open-prescription-correction", r, before, submits);
        Assert.Empty(ReceivedRaw(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-405-3")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task E2_the_automatic_resend_also_stops_with_open_prescription_correction_and_is_not_repeated()
    {
        // 「他端末使用中」の自動の送り直しも同じ手順を通る（billing-automation.md 6.1・7.3：手順の中の確かめを1つも飛ばさない。ほかの 409 は auto_resend_stop に1行）
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        Respond("SubmitMedicalDataAsync", "OtherTerminalInUse", "90");
        var md = SubmissionIdOf(await SendMdOkAsync(r.R));
        await StartRxCorrectionAsync(r, r.R.Prescriptions[0]);
        var submits = CallsOf("SubmitMedicalDataAsync");

        await RoundAsync(r.S, await DueAsync(md));

        Assert.Equal(submits, CallsOf("SubmitMedicalDataAsync"));
        Assert.Empty(ReceivedRaw(r.S.Tenant.Id));
        Assert.Equal((1, "open-prescription-correction"), Assert.Single(await StopsAsync(md)));
        Assert.Single(await AttemptsOfAsync(md));
        await RoundAsync(r.S, (await DueAsync(md)).AddMinutes(10));
        Assert.Single(await StopsAsync(md));
        Assert.Equal(submits, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= 止めてはいけないもの（今も成り立つ。止まる理由を足した後も残る守り） =======================

    [Fact]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task E2_an_inquiry_of_an_unknown_send_is_not_stopped_by_an_open_correction_draft()
    {
        // 照会は中身を送らない。止めると「不明」が片付かず、医事職員がレセコンに手で入れて二重になる
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        ForwardThenRespond("SubmitMedicalDataAsync", "Unknown", "Timeout", null);
        var state = await SendMdOkAsync(r.R);
        Assert.Equal("unknown", Status(state));
        await StartRxCorrectionAsync(r, r.R.Prescriptions[0]);
        var submits = CallsOf("SubmitMedicalDataAsync");

        var inquired = await StateAsync(await InquireAsync(r.S.Clerk, SubmissionIdOf(state), r.PatientId, r.EncounterId), HttpStatusCode.OK);

        Assert.Equal("accepted", Status(inquired));
        Assert.Equal(submits, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Hazard", "HZ-106")]
    public async Task E2_the_same_attempt_key_returns_the_current_state_even_after_a_draft_opened_and_a_wrong_patient_is_record_context_mismatch_first()
    {
        var (r, _, md) = await RejectedAsync();
        var key = Guid.NewGuid();
        Assert.Equal("accepted", Status(await StateAsync(await ResendMdAsync(r, md, key), HttpStatusCode.OK)));
        await StartRxCorrectionAsync(r, r.R.Prescriptions[0]);
        var before = await Written543Async(r.S.Tenant);
        var submits = CallsOf("SubmitMedicalDataAsync");

        Assert.Equal("accepted", Status(await StateAsync(await ResendMdAsync(r, md, key), HttpStatusCode.OK))); // 結果が分からない後の確かめ直し
        Assert.Equal(before, await Written543Async(r.S.Tenant));

        var other = await PatientAsync(r.S, 2, NewNumber());
        var mismatch = await ResendAsync(r.S.Clerk, md, other.PatientId, r.EncounterId);
        await AssertStatusAsync(mismatch, HttpStatusCode.Conflict, "record-context-mismatch"); // 患者の照らしが、止まる理由（下書きがあること）より先
        Assert.Equal(submits, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(2, (await AttemptsOfAsync(md)).Count);
    }

    // ======================= 順番の試験（design-and-verification.md 3.5） =======================

    /// <summary>
    /// 拒否された送信に対して、処方の訂正・栄養指導の記録の下書きを作る／破棄する・送り直すを、種を固定した乱数で並べて流す。
    /// 送り直しがレセコンに届く ⇔ 下書きが1つもない。届かなかった送り直しは何も書かない。落ちたら、種と操作の列を失敗の文に出す。
    /// </summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1039")]
    [Trait("Req", "REQ-405-3")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(1039)]
    [InlineData(10391)]
    public async Task E2_in_any_order_of_opening_and_discarding_drafts_a_resend_reaches_the_receipt_system_only_when_no_draft_is_open(int seed)
    {
        var random = new Random(seed);
        var (r, ng, md) = await RejectedAsync();
        Func<Task>? rx = null, nutrition = null;
        int refused = 0, reached = 0;
        var ops = new List<string>();
        string Fail(string what) => $"種 {seed}、操作の列 [{string.Join(", ", ops)}]：{what}";

        async Task RunAsync(string op)
        {
            ops.Add(op);
            switch (op)
            {
                case "open_rx": rx = await BlockAsync(r, ng, "処方の訂正の下書き"); break;
                case "discard_rx": await rx!(); rx = null; break;
                case "open_nutrition": nutrition = await BlockAsync(r, ng, "栄養指導の記録の下書き"); break;
                case "discard_nutrition": await nutrition!(); nutrition = null; break;
                case "resend":
                    var before = await Written543Async(r.S.Tenant);
                    var submits = CallsOf("SubmitMedicalDataAsync");
                    var open = rx is not null || nutrition is not null;
                    if (!open) Respond("SubmitMedicalDataAsync", "Rejected", "90"); // もう一度拒否し、また送り直せる状態に戻す
                    var response = await ResendMdAsync(r, md);
                    if (open)
                    {
                        Assert.True(response.StatusCode == HttpStatusCode.Conflict, Fail($"下書きがあるのに {(int)response.StatusCode}"));
                        Assert.Contains((string?)(await JsonOf(response))!["type"], new[] { rx is null ? null : Problem("open-prescription-correction"), nutrition is null ? null : Problem("open-nutrition-record-drafts") });
                        Assert.True(submits == CallsOf("SubmitMedicalDataAsync"), Fail("下書きがあるのにレセコンへ送った"));
                        Assert.True(before == await Written543Async(r.S.Tenant), Fail("断られた送り直しが台帳か監査を変えた"));
                        refused++;
                    }
                    else
                    {
                        Assert.True(response.StatusCode == HttpStatusCode.OK, Fail($"下書きがないのに {(int)response.StatusCode}"));
                        Assert.True(submits + 1 == CallsOf("SubmitMedicalDataAsync"), Fail("送り直しがレセコンへ届いていない"));
                        reached++;
                    }

                    break;
            }
        }

        for (var step = 0; step < 12; step++)
        {
            string[] candidates = [rx is null ? "open_rx" : "discard_rx", nutrition is null ? "open_nutrition" : "discard_nutrition", "resend", "resend"];
            await RunAsync(candidates[random.Next(candidates.Length)]);
        }

        // どの種でも、断りと送り直しが1回ずつは入る
        if (rx is null) await RunAsync("open_rx");
        await RunAsync("resend");
        await RunAsync("discard_rx");
        if (nutrition is not null) await RunAsync("discard_nutrition");
        await RunAsync("resend");
        Assert.True(refused >= 1 && reached >= 1, Fail($"断り {refused}回・送り直し {reached}回"));
    }
}
