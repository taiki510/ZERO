using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

// 模擬の会計連携（#246、リスクA）の受入試験：相手の障害・遅れ・不具合・途中の失敗でも、記録の確定と受付一覧が動き、二重に登録されないこと。
// 実装より先に qa が書いた（実装前なので全件失敗する）。設計メモ docs/specs/billing-link.md の 6.0・8・10.2・11.1（B-12・B-13・B-16・B-17・B-18・B-22・B-25）。
// 設定（部品の上限・プールの上限・部品の包み・コミットの差し込み）がクラスごとに違うので、クラスを分けている。
// 実装の PR（#246）で Status=Pending を外した。

/// <summary>B-12：トランザクション1のコミットの結果が分からない（ADR-0012）。</summary>
public sealed class Issue246BillingLinkCommitUnknownTests : BillingLinkTestBase
{
    protected override bool UsesCommitFault => true;

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task B12_when_the_first_commit_outcome_is_unknown_the_part_is_not_called_the_same_key_returns_the_state_and_the_way_back_goes_through_an_inquiry()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "ZQ7731X");
        var key = Guid.NewGuid();
        Fault.Armed = true; // 試行の行を足したトランザクションのコミットの後で、1回だけ接続が切れる

        var response = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId, key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(Problem("commit-outcome-unknown"), await ProblemTypeAsync(response));
        Assert.False(Fault.Armed, "差し込みが働いていない（試験の準備の誤り）");
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id)); // コミットの結果が分からないときは、部品を呼ばない（6.0 の1）
        Assert.Equal(1, await SubmissionsAsync(s.Tenant)); // 実際にはコミットは済んでいる
        Assert.Equal(1, await AttemptsAsync(s.Tenant));
        Assert.Equal(0, await ResultsAsync(s.Tenant));

        // 画面は同じ鍵で送り直す：試行を足さずに今の状態を返す。その試行は呼ばれていないので、期限の後に「不明」になる
        var again = await SubmitOkAsync(s.Clerk, v, key);
        Assert.Equal("sending", Status(again));
        Assert.Equal(1, await AttemptsAsync(s.Tenant));
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
        var submissionId = SubmissionIdOf(again);

        await MakeAttemptsOldAsync(s.Tenant, submissionId);
        Assert.Equal("unknown", Status(await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId)));
        var resendEarly = await ResendAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId);
        Assert.Equal(Problem("inquiry-required"), await ProblemTypeAsync(resendEarly)); // 不明の間は、照会が先

        var inquiry = await InquireOkAsync(s.Clerk, v, submissionId);
        Assert.Equal("not_submitted", Status(inquiry)); // 呼ばれていないので見つからない
        Assert.True((bool)inquiry["previousAttemptNotDelivered"]!);
        var resent = await ResendOkAsync(s.Clerk, v, submissionId);

        Assert.Equal("accepted", Status(resent));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
        Assert.Equal(3, await AttemptsAsync(s.Tenant));
    }
}

/// <summary>B-13・B-16：結果を書くトランザクション2の失敗、要求を途中で切る。</summary>
public sealed class Issue246BillingLinkResultWriteTests : BillingLinkTestBase
{
    [Theory]
    [Trait("Req", "REQ-503-6")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("send")]
    [InlineData("inquire")]
    [InlineData("resend")]
    public async Task B13_when_the_result_cannot_be_written_the_answer_is_503_attempt_result_not_recorded_the_attempt_stays_and_it_becomes_unknown_after_the_deadline_so_it_cannot_be_blindly_resent(string operation)
    {
        // 結果だけ書けなかった送信は、相手には届いている。「結果がない」を「届かなかった」と読んで送り直すと、二重に登録される
        var s = await SetUpReceptionAsync();
        var external = operation switch { "send" => "ZQ7731X", "inquire" => "99001", _ => "99004" };
        var v = await FinalizedVisitAsync(s, 1, external);
        string? submissionId = null;
        if (operation != "send") submissionId = SubmissionIdOf(await SubmitOkAsync(s.Clerk, v)); // inquire：不明（99001）、resend：未送信・前回届かなかった（99004）
        var attemptsBefore = await AttemptsAsync(s.Tenant);
        var resultsBefore = await ResultsAsync(s.Tenant);

        await BlockResultInsertsAsync(true);
        HttpResponseMessage response;
        try
        {
            response = operation switch
            {
                "send" => await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId),
                "inquire" => await InquireAsync(s.Clerk, submissionId!, v.PatientId, v.EncounterId),
                _ => await ResendAsync(s.Clerk, submissionId!, v.PatientId, v.EncounterId),
            };
        }
        finally
        {
            await BlockResultInsertsAsync(false);
        }

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(Problem("attempt-result-not-recorded"), await ProblemTypeAsync(response));
        var body = (await JsonOf(response))!;
        Assert.Null(body["needsInquiry"]); // 今の状態は返さない（DB が読めない場合があるため。6.0 の6）
        Assert.Null(body["lastAttempt"]);
        Assert.Equal(attemptsBefore + 1, await AttemptsAsync(s.Tenant)); // 試行の行はトランザクション1で残っている
        Assert.Equal(resultsBefore, await ResultsAsync(s.Tenant));

        // 画面が状態を読み直すと、期限の前は「送信中」、期限の後は「不明」
        var sending = await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId);
        Assert.Equal("sending", Status(sending));
        submissionId ??= SubmissionIdOf(sending);
        await MakeAttemptsOldAsync(s.Tenant, submissionId);
        var unknown = await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId);
        Assert.Equal("unknown", Status(unknown));
        var blindResend = await ResendAsync(s.Clerk, submissionId, v.PatientId, v.EncounterId);
        Assert.Equal(Problem("inquiry-required"), await ProblemTypeAsync(blindResend));

        // 照会で、届いていたことが分かる。二重に登録されない
        Assert.Equal("accepted", Status(await InquireOkAsync(s.Clerk, v, submissionId)));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-6")]
    [Trait("Hazard", "HZ-107")]
    public async Task B16_REQ503_6_when_the_client_aborts_the_request_the_call_and_the_result_write_still_finish_and_the_ledger_has_the_result()
    {
        // 99010 は、取り消しの合図まで応答しない。部品の取り消しは要求の中断とつながず、上限の時間だけで切る（6.0 の2）
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99010");
        var mock = Mock();
        using var abort = new CancellationTokenSource();
        var request = PostAbortableAsync(s.Clerk, $"{Enc}/{v.EncounterId}/billing-submissions",
            new JsonObject { ["idempotencyKey"] = Guid.NewGuid().ToString(), ["patientId"] = v.PatientId }, abort.Token);
        await WaitUntilAsync(() => mock.PendingCalls(s.Tenant.Id) == 1, "送信が相手で止まる");

        await abort.CancelAsync(); // 画面を閉じた
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

        await WaitUntilAsync(() => ResultsAsync(s.Tenant).GetAwaiter().GetResult() == 1, "結果が台帳に残る", 30);
        var ledger = await LedgerAsync(SubmissionIdOf((await GetBillingOkAsync(s.Clerk, v.EncounterId))["state"]!));
        var row = Assert.Single(ledger);
        Assert.Equal("unknown", row.Outcome);
        Assert.Equal("timeout", row.Cause); // 上限の時間で切れた（要求の中断で切れたのではない）
        // 要求を切ったのは、止まった直後。部品の呼び出しは要求の中断とつながっていないので、上限（AdapterTimeout）まで待ってから結果が書かれる。
        // 下限だけを見る（負荷は終わりを遅らせるだけで、早めることはない。lessons #204）。下限は上限から 0.5 秒を引いた値（#640 で上限を延ばしても、ほぼ上限まで待つことを確かめる）
        var limit = TimeSpan.Parse(AdapterTimeout, System.Globalization.CultureInfo.InvariantCulture).TotalSeconds;
        var waited = Convert.ToDouble(await ScalarAdminAsync(
            "SELECT extract(epoch FROM (r.finished_at - a.started_at)) FROM billing_link.submission_attempt a JOIN billing_link.submission_attempt_result r ON r.attempt_id = a.id WHERE a.tenant_id = @t", ("t", s.Tenant.Id)),
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(waited >= limit - 0.5, $"要求の中断で呼び出しが早く終わった：{waited} 秒（上限 {limit} 秒）");
        Assert.Equal(0, mock.PendingCalls(s.Tenant.Id));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.attempt_finished", v.PatientId));

        // 切れた要求の送信は台帳に残っているので、状態は「不明」（期限の前は「送信中」でなく、結果があるので不明）
        Assert.Equal("unknown", Status(await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId)));
    }
}

/// <summary>B-17：接続のプールの上限より多い送信が相手で止まっていても、確定と一覧が動く（REQ-501 の7）。</summary>
public sealed class Issue246BillingLinkPoolTests : BillingLinkTestBase
{
    protected override string? ConnectionStringSuffix => ";Maximum Pool Size=4;Timeout=5";

    protected override string AdapterTimeout => "00:00:10";

    [Fact]
    [Trait("Req", "REQ-501-7")]
    [Trait("Hazard", "HZ-110")]
    public async Task B17_REQ501_7_more_sends_than_the_pool_size_stopped_at_the_other_side_do_not_stop_a_record_from_being_finalized_or_the_list_from_being_read()
    {
        var s = await SetUpReceptionAsync();
        var stalled = new List<Visit>();
        for (var i = 0; i < 5; i++) stalled.Add(await FinalizedVisitAsync(s, i + 1, $"9901{i}")); // 99010〜99014：いつも、取り消しの合図まで応答しない
        var waiting = await FinalizedVisitAsync(s, 20, "ZQ7731X", finalize: false);
        var mock = Mock();
        Assert.Equal(5, stalled.Count); // プールの上限（4）より多い

        var sends = stalled.Select(x => SubmitAsync(s.Clerk.CopyCookies(), x.EncounterId, x.PatientId)).ToList(); // 同時の要求ごとに Cookie の入れ物を分ける
        await WaitUntilAsync(() => mock.PendingCalls(s.Tenant.Id) == 5, "5件の送信が相手で止まる（止めている呼び出しがプールの上限を超えた）", 30);

        // 別の受付の記録の確定と、受付一覧の読み取りが、止まっている間に通る
        var finalized = await FinalizeAsync(s.Physician, waiting.RecordId, waiting.PatientId, waiting.EncounterId, waiting.Revision);
        Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);
        var list = await ListAsync(s.Clerk);
        Assert.Equal("examination_finished", (string)RowOf(list, waiting.EncounterId)!["status"]!);
        Assert.All(stalled, x => Assert.Equal("sending", (string)RowOf(list, x.EncounterId)!["billing"]!["status"]!));

        // 判定は「確定と一覧が終わった後にも、止めている送信がまだ終わっていない」で行う（ミリ秒の閾値にしない。lessons #204）
        Assert.Equal(5, mock.PendingCalls(s.Tenant.Id));
        Assert.All(sends, t => Assert.False(t.IsCompleted));

        // 最後に、送信は部品の上限で unknown（timeout）になって終わる
        var done = await Task.WhenAll(sends);
        foreach (var response in done)
        {
            var state = await StateAsync(response, HttpStatusCode.OK);
            Assert.Equal("unknown", Status(state));
            Assert.Equal("timeout", (string)state["lastAttempt"]!["unknownCause"]!);
        }

        Assert.Equal(0, mock.PendingCalls(s.Tenant.Id));
    }
}

/// <summary>B-18：相手が続けて失敗する間（つながらない・応答しない）も動く。</summary>
public sealed class Issue246BillingLinkOutageTests : BillingLinkTestBase
{
    protected override string AdapterTimeout => "00:00:05";

    [Fact]
    [Trait("Req", "REQ-501-7")]
    [Trait("Hazard", "HZ-110")]
    public async Task B18_REQ501_7_while_the_other_side_keeps_failing_to_deliver_the_send_stays_not_submitted_and_finalizing_and_the_list_keep_working()
    {
        var s = await SetUpReceptionAsync();
        var down = await FinalizedVisitAsync(s, 1, "99020"); // いつも NotDelivered（記憶に残さない）
        var other = await FinalizedVisitAsync(s, 2, "ZQ7731X", finalize: false);

        var state = await SubmitOkAsync(s.Clerk, down);
        Assert.Equal("not_submitted", Status(state));
        Assert.True((bool)state["previousAttemptNotDelivered"]!);
        for (var round = 0; round < 2; round++) // 送り直し → また未送信、を2回くり返す
        {
            state = await ResendOkAsync(s.Clerk, down, SubmissionIdOf(state));
            Assert.Equal("not_submitted", Status(state));
            Assert.True((bool)state["previousAttemptNotDelivered"]!);
            if (round == 0) // くり返しの間に、別の受付の確定と一覧が通る
            {
                Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, other.RecordId, other.PatientId, other.EncounterId, other.Revision)).StatusCode);
                Assert.Equal("examination_finished", (string)RowOf(await ListAsync(s.Clerk), other.EncounterId)!["status"]!);
            }
        }

        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id));
        Assert.Equal(3, await AttemptsAsync(s.Tenant));
        Assert.Equal("not_submitted", Status(await AssertListAndStateAgreeAsync(s.Clerk, down.EncounterId)));
    }

    [Fact]
    [Trait("Req", "REQ-501-7")]
    [Trait("Hazard", "HZ-110")]
    public async Task B18_REQ501_7_while_a_send_and_then_its_inquiry_are_stopped_at_the_other_side_the_list_shows_sending_then_unknown_and_finalizing_keeps_working()
    {
        var s = await SetUpReceptionAsync();
        var down = await FinalizedVisitAsync(s, 1, "99010"); // 送信も照会も、取り消しの合図まで応答しない
        var other = await FinalizedVisitAsync(s, 2, "ZQ7731X", finalize: false);
        var mock = Mock();

        var send = SubmitAsync(s.Clerk.CopyCookies(), down.EncounterId, down.PatientId);
        await WaitUntilAsync(() => mock.PendingCalls(s.Tenant.Id) == 1, "送信が相手で止まる");
        var row = RowOf(await ListAsync(s.Clerk), down.EncounterId)!["billing"]!;
        Assert.Equal("sending", (string)row["status"]!); // 止まっている間の受付一覧は、その受付を「送信中」と返す
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, other.RecordId, other.PatientId, other.EncounterId, other.Revision)).StatusCode);
        Assert.Equal(1, mock.PendingCalls(s.Tenant.Id)); // 確定と一覧が終わった後にも、止めている送信がまだ終わっていない
        Assert.False(send.IsCompleted);

        var sent = await StateAsync(await send, HttpStatusCode.OK);
        Assert.Equal("unknown", Status(sent));
        var inquiry = InquireAsync(s.Clerk.CopyCookies(), SubmissionIdOf(sent), down.PatientId, down.EncounterId);
        await WaitUntilAsync(() => mock.PendingCalls(s.Tenant.Id) == 1, "照会が相手で止まる");
        var another = await FinalizedVisitAsync(s, 3, "ZQ0003Z");
        Assert.Equal("examination_finished", (string)RowOf(await ListAsync(s.Clerk), another.EncounterId)!["status"]!);
        Assert.Equal(1, mock.PendingCalls(s.Tenant.Id));
        Assert.False(inquiry.IsCompleted);

        var inquired = await StateAsync(await inquiry, HttpStatusCode.OK);
        Assert.Equal("unknown", Status(inquired)); // 照会も相手が落ちている間は分からない
        Assert.Equal("inquire", (string)inquired["lastAttempt"]!["mode"]!);
        Assert.Equal("unknown", Status(await AssertListAndStateAgreeAsync(s.Clerk, down.EncounterId)));
    }
}

/// <summary>B-22：時間の上限は started_at から数える。ロックの待ちで上限を超えていたら、部品を呼ばずに不明にする。</summary>
public sealed class Issue246BillingLinkDeadlineNotCalledTests : BillingLinkTestBase
{
    protected override string AdapterTimeout => "00:00:01";

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task B22_when_waiting_for_the_audit_lock_already_used_the_whole_limit_the_part_is_not_called_and_the_result_is_unknown_timeout()
    {
        // 時間の組み立て：部品の上限 < 待ち < 作業の単位のロックの待ちの上限。待ちがロックの上限を超えると 55P03 で 503 になり、試験にならない
        var limit = TimeSpan.FromSeconds(1);
        var hold = limit + TimeSpan.FromSeconds(1.5);
        Assert.True(limit < hold && hold < Zero.Kernel.Data.UnitOfWork.LockTimeout, "試験の時間の組み立て（上限 < 待ち < LockTimeout）が崩れた");
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "ZQ7731X");

        Task<HttpResponseMessage> send;
        await using (await HoldAuditLockAsync(s.Tenant)) // コミットの直前の監査の書き込みを待たせる
        {
            send = SubmitAsync(s.Clerk, v.EncounterId, v.PatientId);
            await Task.Delay(hold, Ct); // 時間そのものが条件の試験（待ちの長さを組み立てる）
        }

        var state = await StateAsync(await send, HttpStatusCode.OK);

        Assert.Equal("unknown", Status(state));
        Assert.Equal("timeout", (string)state["lastAttempt"]!["unknownCause"]!);
        Assert.Equal(0, Mock().ReceivedCount(s.Tenant.Id)); // 部品を呼んでいない（普通の番号なので、呼んでいれば相手に残る）
        // 台帳の読み出しから、呼ばなかった試行も他と同じく結果が残り、照会で未送信と分かり、送り直せる
        Assert.Equal("not_submitted", Status(await InquireOkAsync(s.Clerk, v, SubmissionIdOf(state))));
        Assert.Equal("accepted", Status(await ResendOkAsync(s.Clerk, v, SubmissionIdOf(state))));
        Assert.Equal(1, Mock().ReceivedCount(s.Tenant.Id));
    }
}

/// <summary>B-22（呼んだ送信）：残りの時間で切る。待った分を引かずにもう一度上限の時間を使わない。</summary>
public sealed class Issue246BillingLinkDeadlineCalledTests : BillingLinkTestBase
{
    protected override string AdapterTimeout => "00:00:06";

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task B22_when_waiting_for_the_audit_lock_used_part_of_the_limit_the_call_is_cut_at_started_at_plus_the_limit_not_after_a_whole_new_limit()
    {
        // 上限 6 秒、ロックの待ち 3 秒（< LockTimeout 5 秒）。残りで切る実装なら、結果は started_at の約 6 秒後。上限をもう一度使う実装なら約 9 秒後
        var limit = TimeSpan.FromSeconds(6);
        var hold = TimeSpan.FromSeconds(3);
        Assert.True(hold < Zero.Kernel.Data.UnitOfWork.LockTimeout - TimeSpan.FromSeconds(1) && hold < limit, "試験の時間の組み立てが崩れた");
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99010"); // 取り消しの合図まで応答しない
        Task<HttpResponseMessage> send;
        await using (await HoldAuditLockAsync(s.Tenant))
        {
            send = SubmitAsync(s.Clerk, v.EncounterId, v.PatientId);
            await Task.Delay(hold, Ct);
        }

        var state = await StateAsync(await send, HttpStatusCode.OK);

        Assert.Equal("unknown", Status(state));
        var started = (DateTime)(await ScalarAdminAsync("SELECT started_at FROM billing_link.submission_attempt WHERE tenant_id = @t", ("t", s.Tenant.Id)))!;
        var finished = (DateTime)(await ScalarAdminAsync("SELECT finished_at FROM billing_link.submission_attempt_result WHERE tenant_id = @t", ("t", s.Tenant.Id)))!;
        var elapsed = finished - started;
        Assert.True(elapsed >= limit - TimeSpan.FromSeconds(0.5), $"上限より早く切れた：{elapsed}");
        Assert.True(elapsed < limit + TimeSpan.FromSeconds(1.5), $"started_at から上限を超えて待った（待った分を引いていない）：{elapsed}");
    }
}

/// <summary>B-25：取り消しの合図に従わない部品でも、要求は上限の少し後に終わり、警告のログが出る（6.0 の3）。</summary>
public sealed class Issue246BillingLinkUncooperativePartTests : BillingLinkTestBase
{
    private static readonly TimeSpan Stubborn = TimeSpan.FromSeconds(12);

    protected override string AdapterTimeout => "00:00:01";

    // 送る前の確かめの一覧（#429、billing-link-m3.md 6.1）と患者の照会・性質（#1636、orca-adapter.md 4節）は本物に回す。この試験が見るのは送信・照会の部品の振る舞い（一覧の故障は Issue429PreSendCheckTests、患者の照会の故障は Issue1636PreSendTests）。
    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior =>
        (method, args, inner) => method.Name is "ListVisitsAsync" or "FindPatientAsync" or "DescribeTraits" ? method.Invoke(inner, args) : FakeAdapterProxy.IgnoringCancellation(method, args, inner, Stubborn);

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Req", "REQ-501-7")]
    [Trait("Hazard", "HZ-107")]
    public async Task B25_a_part_that_ignores_the_cancel_signal_does_not_hold_the_request_beyond_the_limit_and_one_warning_with_only_a_classification_is_logged()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "ZQ7731X");
        var watch = Stopwatch.StartNew();

        var state = await StateAsync(await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId), HttpStatusCode.OK);
        watch.Stop();

        Assert.Equal("unknown", Status(state));
        Assert.Equal("timeout", (string)state["lastAttempt"]!["unknownCause"]!);
        Assert.True(watch.Elapsed < Stubborn - TimeSpan.FromSeconds(4), $"部品の応答（{Stubborn}）まで待った：{watch.Elapsed}"); // 待ちは BillingLink の WaitAsync で切る
        // 背景の処理（#434）を試験のホストで止めているという起動時の警告（ADR-0038 決定5）は、この試験の対象の外なので数えない
        var warnings = LevelLog.Lines.Where(l => l.Level == LogLevel.Warning && l.Category.Contains("BillingLink", StringComparison.OrdinalIgnoreCase)
                                                 && !l.Category.EndsWith("Worker", StringComparison.Ordinal)).ToList();
        var warning = Assert.Single(warnings);
        Assert.DoesNotContain("ZQ7731X", warning.Text, StringComparison.Ordinal); // 分類だけ（相関ID・試行のID・「合図に従わなかった」）
        AssertNoWordInLogs("ZQ7731X");
        // 要求の外でも、台帳には結果が残る
        Assert.Equal(1, await ResultsAsync(s.Tenant));
        Assert.Equal("unknown", Status(await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId)));
        // 記録の確定と一覧は、部品が合図に従わなくても動く
        Assert.NotNull(RowOf(await ListAsync(s.Clerk), v.EncounterId));
    }
}

/// <summary>
/// 6.0 の4：部品の戻り値・例外の読み替え。BillingLink が malformed_response にするのは、検証を経ていない戻り値（null、default の値の型）だけ。
/// 例外は adapter_fault。どれも要求は 200 で終わり、結果の書き込みで CHECK 違反（503）にならない（PR #282 の code の推奨2、B-15 の(b)）。
/// </summary>
public sealed class Issue246BillingLinkPartMisbehaviourTests : BillingLinkTestBase
{
    private string _mode = "";

    // 送る前の確かめの一覧（#429、billing-link-m3.md 6.1）と患者の照会・性質（#1636、orca-adapter.md 4節）は本物に回す。この試験が見るのは送信・照会の部品の戻り値（一覧の故障は Issue429PreSendCheckTests、患者の照会の故障は Issue1636PreSendTests）。
    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => (method, args, inner) => method.Name is "ListVisitsAsync" or "FindPatientAsync" or "DescribeTraits" ? method.Invoke(inner, args) : _mode switch
    {
        "null" => FakeAdapterProxy.CompletedNull(method),
        "default-value" => CompletedDefault(method),
        "throws-synchronously" => throw new InvalidOperationException("QA246SECRET ZQ9906W 患者番号を含む例外の文言（試験）"),
        "faulted-task" => FromException(method),
        _ => throw new InvalidOperationException(_mode),
    };

    private static object CompletedDefault(MethodInfo method)
    {
        // Accepted(default)（相手の識別子が default の値の型）。照会は Found(default)
        var isSubmit = method.Name.StartsWith("Submit", StringComparison.Ordinal);
        var derived = BillingReflection.Find(isSubmit ? "Accepted" : "Found");
        var visitRef = Activator.CreateInstance(BillingReflection.Find("ExternalVisitRef"))!;
        var outcome = Activator.CreateInstance(derived, [visitRef])!;
        var resultType = method.ReturnType.GetGenericArguments()[0];
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType).Invoke(null, [outcome])!;
    }

    private static object FromException(MethodInfo method) =>
        typeof(Task).GetMethod(nameof(Task.FromException), 1, [typeof(Exception)])!
            .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, [new InvalidOperationException("QA246SECRET ZQ9906W 失敗した Task の例外（試験）")])!;

    [Theory]
    [Trait("Req", "REQ-503-1")]
    [Trait("Req", "REQ-501-6")]
    [InlineData("null", "malformed_response")]
    [InlineData("default-value", "malformed_response")]
    [InlineData("throws-synchronously", "adapter_fault")]
    [InlineData("faulted-task", "adapter_fault")]
    public async Task REQ503_1_a_part_that_returns_nothing_usable_or_throws_becomes_unknown_with_the_cause_and_the_request_ends_with_200_and_no_secret_in_answer_or_log(string mode, string cause)
    {
        _mode = mode;
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "ZQ7731X");

        var response = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // 503 attempt-result-not-recorded（結果の CHECK 違反）にしない
        var state = StateOf(JsonNode.Parse(text)!);
        Assert.Equal("unknown", Status(state));
        Assert.Equal(cause, (string)state["lastAttempt"]!["unknownCause"]!);
        var ledger = await LedgerAsync(SubmissionIdOf(state));
        Assert.Equal(("send", "unknown", cause), (ledger[0].Mode, ledger[0].Outcome, ledger[0].Cause));
        // 目印は英字を混ぜる。数字だけだと、応答の時刻の小数部（00:48:32.499006 など）に一致して落ちる（#714）
        foreach (var secret in new[] { "QA246SECRET", "ZQ9906W", "ZQ7731X", "患者番号を含む" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Logs.Lines, l => l.Contains(secret, StringComparison.Ordinal)); // 例外の型の名前だけを出す（9節）
        }

        // 記録の確定と一覧は影響を受けない
        Assert.Equal("unknown", Status(await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId)));
    }
}
