using System.Net;
using System.Reflection;

using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）の受入試験：職員の操作との順序（受付のロック）・医療機関の分離・ログ（受入条件1・2・3、ADR-0038 決定2・3。設計メモ billing-automation.md 5節・6節。HZ-107）。
/// 並び：BL8-03・09 同時の操作（管理用の接続で受付の行をロックし、職員の要求と背景の処理を両方待たせてから放す）→ BL8-12 医療機関の分離 → BL8-16 ログ。
/// コミットの結果が分からない場合（BL8-11）は、コミットの差し替えが要るので <see cref="Issue434CommitUnknownTests"/> に分けた。
/// </summary>
public sealed class Issue434ConcurrencyAndIsolationTests : Issue434Base
{
    // ======================= 受付の行のロックで並べる =======================

    /// <summary>受付のいまの状態の行を管理用の接続で FOR UPDATE で取り、トランザクションを返す（放すまで職員の要求と背景の処理を待たせる）。</summary>
    private async Task<(NpgsqlConnection Connection, NpgsqlTransaction Tx)> LockEncounterAsync(string encounterId)
    {
        var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        var tx = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT 1 FROM reception.encounter_state WHERE encounter_id = @e FOR UPDATE", connection, tx);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        Assert.Equal(1, Convert.ToInt32(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture));
        return (connection, tx);
    }

    private async Task<long> LockWaitersAsync() =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'"),
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>ロックを待つ接続が <paramref name="count"/> 本になるか、見張る仕事のどれかが先に終わるまで待つ（上限 15 秒。固定の待ちで合否を決めない）。</summary>
    private async Task WaitForWaitersAsync(int count, params Task[] watched)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (await LockWaitersAsync() < count && !watched.Any(t => t.IsCompleted))
        {
            if (DateTime.UtcNow > until) Assert.Fail($"受付のロックを待つ接続が {count} 本にならない");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_03_a_staff_resend_and_an_automatic_resend_racing_on_the_encounter_lock_never_send_twice_for_the_same_busy_result()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyVisitAsync(s, 1);
        var due = await DueAsync(id);
        var received = Received(s.Tenant.Id);
        Respond("SubmitVisitAsync", "OtherTerminalInUse", "90"); // 先に部品に着いた方の送り直しも「他端末使用中」。後の方は本物（受理）

        var (connection, tx) = await LockEncounterAsync(r.EncounterId);
        Task<HttpResponseMessage> staff;
        Task worker;
        await using (connection)
        {
            staff = ResendAsync(s.Clerk, id, r.PatientId, r.EncounterId);
            await WaitForWaitersAsync(1, staff);
            worker = RoundAsync(s, due); // 背景の処理は「最後の試行が 1 で他端末使用中」をロックの前に読み、ロックを待つ
            await WaitForWaitersAsync(2, staff, worker);
            await tx.CommitAsync(Ct);
        }

        var response = await staff;
        await worker;

        var attempts = await AttemptsOfAsync(id);
        var trace = string.Join(",", attempts.Select(a => $"{a.Number}:{a.Kind}:{a.Outcome}"));
        if (attempts[1].Kind == "staff")
        {
            // 職員が先：背景の処理は前提（最後の試行の番号 1）が変わったので手を引く。職員の試行2（他端末使用中）の直後に試行3を送らない（間隔を守る）
            Assert.True(attempts.Count == 2, $"職員の送り直しの直後に背景の処理が送った：{trace}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(received, Received(s.Tenant.Id)); // 職員の試行2 は台本の「他端末使用中」で、相手に届いていない
        }
        else
        {
            // 背景の処理が先：職員は背景の処理が書いた後の台帳を読む（試行2 は他端末使用中なので、職員の送り直しは試行3として通る）
            Assert.Equal("auto_terminal_busy_resend", attempts[1].Kind);
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                // 職員が読んだのが、背景の処理が試行2 を足してから結果を書くまでの間だった（設計メモ 6.3 の表の「送信中なら 409」）。
                // 送り直す前の確かめ（相手の一覧の読み）のあいだ受付のロックを放すので、ロックを待った順では決まらない（#714）。
                // 断られた要求は何も書かず、相手にも届いていない。結果が書かれた後の送り直しは、下と同じく試行3として通る
                await AssertStatusAsync(response, HttpStatusCode.Conflict, "submission-in-progress");
                Assert.True(attempts.Count == 2, $"断られた職員の送り直しが試行を足した：{trace}");
                Assert.Equal(received, Received(s.Tenant.Id));
                response = await ResendAsync(s.Clerk, id, r.PatientId, r.EncounterId);
                attempts = await AttemptsOfAsync(id);
                trace = string.Join(",", attempts.Select(a => $"{a.Number}:{a.Kind}:{a.Outcome}"));
            }

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(attempts.Count == 3 && attempts[2].Kind == "staff", $"順が読めない：{trace}");
            Assert.Equal(received + 1, Received(s.Tenant.Id)); // 相手に届いたのは職員の試行3 の1回だけ
        }

        Unscript();
    }

    /// <summary>上の競合のうち、背景の処理の送り直しが相手の答えを待っている間に職員が送り直す順を、毎回同じに作る（設計メモ 6.3 の表。#714）。</summary>
    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_03_a_staff_resend_while_the_automatic_resend_is_waiting_for_the_answer_gets_409_and_nothing_is_sent_twice()
    {
        var s = await SetUpReceptionAsync();
        var (r, id) = await BusyVisitAsync(s, 1);
        var due = await DueAsync(id);
        var received = Received(s.Tenant.Id);
        var calls = CallsOf("SubmitVisitAsync");
        var held = Hold("SubmitVisitAsync");

        var worker = RoundAsync(s, due);
        try
        {
            await Task.WhenAny(held.Entered.Task, worker).WaitAsync(TimeSpan.FromSeconds(15), Ct);
            Assert.True(held.Entered.Task.IsCompleted, "背景の処理が部品を呼ぶ前に終わった");

            await AssertStatusAsync(await ResendAsync(s.Clerk, id, r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "submission-in-progress");

            Assert.Equal(["staff", "auto_terminal_busy_resend"], (await AttemptsOfAsync(id)).Select(a => a.Kind));
            Assert.Equal(calls + 1, CallsOf("SubmitVisitAsync"));
        }
        finally
        {
            held.Release();
        }

        await worker;

        // 背景の処理の送り直しが受理されたので、その後の職員の送り直しも断られ、相手に届くのは1回だけ
        await AssertStatusAsync(await ResendAsync(s.Clerk, id, r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "already-accepted");
        var attempts = await AttemptsOfAsync(id);
        Assert.Equal([("staff", "other_terminal_in_use"), ("auto_terminal_busy_resend", "accepted")], attempts.Select(a => (a.Kind, a.Outcome)));
        Assert.Equal(calls + 1, CallsOf("SubmitVisitAsync"));
        Assert.Equal(received + 1, Received(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_an_automatic_and_a_staff_medical_data_send_racing_on_the_encounter_lock_make_one_submission()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        await LinkLaterAsync(r, 1);
        var live = Md().LiveCount(s.Tenant.Id);

        var (connection, tx) = await LockEncounterAsync(r.EncounterId);
        Task<HttpResponseMessage> staff;
        Task worker;
        await using (connection)
        {
            staff = SendMdAsync(s.Clerk, r.EncounterId, r.PatientId);
            await WaitForWaitersAsync(1, staff);
            worker = RoundAsync(s);
            await WaitForWaitersAsync(2, staff, worker);
            await tx.CommitAsync(Ct);
        }

        var response = await staff;
        await worker;
        await RoundAsync(s); // 背景の処理が先に仕事だけを作って手を放した場合も、次の一回りで読み直す

        var md = Assert.Single(await SubmissionsOfAsync(r.EncounterId));
        Assert.Equal(live + 1, Md().LiveCount(s.Tenant.Id));
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
        var outcome = await JobOutcomeAsync(r.EncounterId);
        if (md.RequestedByKind == "staff")
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("superseded", outcome?.Outcome);
        }
        else
        {
            Assert.Equal("auto_on_finalize", md.RequestedByKind);
            await AssertStatusAsync(response, HttpStatusCode.Conflict, "already-submitted");
            Assert.Equal("submitted", outcome?.Outcome);
        }
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_an_automatic_and_a_staff_visit_send_racing_on_the_encounter_lock_make_one_visit_registration()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        var received = Received(s.Tenant.Id);

        var (connection, tx) = await LockEncounterAsync(r.EncounterId);
        Task<HttpResponseMessage> staff;
        Task worker;
        await using (connection)
        {
            staff = SubmitAsync(s.Clerk, r.EncounterId, r.PatientId);
            await WaitForWaitersAsync(1, staff);
            worker = RoundAsync(s);
            await WaitForWaitersAsync(2, staff, worker);
            await tx.CommitAsync(Ct);
        }

        var response = await staff;
        await worker;
        for (var i = 0; i < 3; i++) await RoundAsync(s);

        Assert.Equal(1, await SubmissionCountAsync(r.EncounterId, "visit_registration"));
        Assert.Equal(received + 1, Received(s.Tenant.Id));
        Assert.Equal(1, await VisitLinksOfAsync(r.EncounterId));
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"職員の送信：{(int)response.StatusCode}");
        Assert.Equal(1, await SubmissionCountAsync(r.EncounterId, "medical_data")); // どちらが先でも、中途データは1つだけ送られる

        // 設計メモ 15.2 の組で絞る（どちらが先かは約束しない。職員の結果と、来院の送信・遷移の主体の組を確かめる。実装の PR で足した）
        var staffFirst = response.StatusCode == HttpStatusCode.OK;
        if (!staffFirst) await AssertStatusAsync(response, HttpStatusCode.Conflict, "already-submitted");
        var visit = Assert.Single(await SubmissionsOfAsync(r.EncounterId), x => x.Kind == "visit_registration");
        Assert.Equal(staffFirst ? "staff" : "auto_on_finalize", visit.RequestedByKind);
        Assert.Equal(staffFirst ? s.ClerkStaffId : null, visit.RequestedBy);
        Assert.Equal("auto_on_finalize", Assert.Single(await SubmissionsOfAsync(r.EncounterId), x => x.Kind == "medical_data").RequestedByKind);
        Assert.Equal("submitted", (await JobOutcomeAsync(r.EncounterId))?.Outcome);
        var transition = Assert.Single(await RowsAdminAsync(
            "SELECT changed_by_kind, changed_by FROM reception.encounter_status_change WHERE encounter_id = @e AND cause = 'billing_submitted'", ("e", Guid.Parse(r.EncounterId))));
        Assert.Equal((staffFirst ? "staff" : "system", staffFirst ? s.ClerkStaffId : (Guid?)null), ((string?)transition["changed_by_kind"], (Guid?)transition["changed_by"]));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_09_when_staff_sent_first_the_job_ends_as_superseded_and_when_the_worker_sent_first_staff_gets_409_already_submitted()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var staffFirst = await FinalizedAsync(s, 1);
        var workerFirst = await FinalizedAsync(s, 2);
        await RoundAsync(s); // 2つとも結び付けを待つ仕事になる
        await LinkLaterAsync(staffFirst, 1);
        await LinkLaterAsync(workerFirst, 2);

        Assert.Equal(HttpStatusCode.OK, (await SendMdAsync(s.Clerk, staffFirst.EncounterId, staffFirst.PatientId)).StatusCode);
        await RoundAsync(s);

        Assert.Equal("superseded", (await JobOutcomeAsync(staffFirst.EncounterId))?.Outcome);
        Assert.Single(await SubmissionsOfAsync(staffFirst.EncounterId));
        Assert.Equal("submitted", (await JobOutcomeAsync(workerFirst.EncounterId))?.Outcome);
        await AssertStatusAsync(await SendMdAsync(s.Clerk, workerFirst.EncounterId, workerFirst.PatientId), HttpStatusCode.Conflict, "already-submitted");
        Assert.Single(await SubmissionsOfAsync(workerFirst.EncounterId));
    }

    // ======================= BL8-12：医療機関の分離 =======================

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_12_a_round_for_one_clinic_never_resends_another_clinics_submission_and_passes_its_own_tenant_to_the_part()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (_, idA) = await BusyVisitAsync(a, 1);
        var (_, idB) = await BusyVisitAsync(b, 1);
        var receivedB = Received(b.Tenant.Id);
        var seen = new List<string>();
        Next("SubmitVisitAsync", (m, args, inner) =>
        {
            lock (seen) seen.AddRange(BillingReflection.FlatValues(args[0]!));
            return Pass(m, args, inner);
        });

        var late = new[] { await DueAsync(idA), await DueAsync(idB) }.Max();
        await RoundAsync(a, late);

        Assert.Equal(1, await AutoResendsAsync(idA));
        Assert.Equal(0, await AutoResendsAsync(idB));
        Assert.Equal(receivedB, Received(b.Tenant.Id));
        Assert.Contains(a.Tenant.Id.ToString("D"), seen);
        Assert.DoesNotContain(b.Tenant.Id.ToString("D"), seen);
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_12_each_clinic_uses_its_own_settings()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await SetSettingAsync(a, ResendMaxKey, 0);
        await UseOnFinalizeAsync(b);
        var (_, idA) = await BusyVisitAsync(a, 1);
        var (_, idB) = await BusyVisitAsync(b, 1);
        var finalizedA = await FinalizedAsync(a, 2); // 第一は既定（職員の操作）なので、確定しても自動では送らない

        var late = new[] { await DueAsync(idA), await DueAsync(idB) }.Max();
        await RoundAsync(a, late);
        await RoundAsync(b, late);

        Assert.Equal(0, await AutoResendsAsync(idA));
        Assert.Equal(1, await AutoResendsAsync(idB));
        Assert.Null(await JobAsync(finalizedA.EncounterId));
        Assert.Equal(0, await JobsAsync(a.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_12_a_failure_in_one_clinic_does_not_stop_the_round_for_another()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var (_, idA) = await BusyVisitAsync(a, 1);
        var (_, idB) = await BusyVisitAsync(b, 1);
        foreach (var id in new[] { idA, idB }) await MakeBusyResultOldAsync(id); // 全医療機関の一回りは DB の今の時刻で決めるので、間隔を過ぎた形にしておく
        await ExecAdminAsync($"""
            CREATE OR REPLACE FUNCTION public.qa434_fail_tenant() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW.tenant_id = '{a.Tenant.Id:D}'::uuid THEN RAISE EXCEPTION 'qa434: tenant failure'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER qa434_fail_tenant BEFORE INSERT ON billing_link.submission_attempt FOR EACH ROW EXECUTE FUNCTION public.qa434_fail_tenant();
            """);
        try
        {
            await RunOnceAllAsync();
        }
        finally
        {
            await ExecAdminAsync("DROP TRIGGER IF EXISTS qa434_fail_tenant ON billing_link.submission_attempt");
        }

        Assert.Equal(0, await AutoResendsAsync(idA));
        Assert.Equal(1, await AutoResendsAsync(idB));
    }

    /// <summary>送信の試行と結果の時刻を1時間前に動かす（所有者の接続。試験の準備だけ）。</summary>
    private async Task MakeBusyResultOldAsync(string submissionId)
    {
        await ExecAdminAsync("UPDATE billing_link.submission_attempt SET started_at = started_at - interval '1 hour' WHERE submission_id = @s", ("s", Guid.Parse(submissionId)));
        await ExecAdminAsync("""
            UPDATE billing_link.submission_attempt_result r SET finished_at = finished_at - interval '1 hour'
            FROM billing_link.submission_attempt a WHERE a.tenant_id = r.tenant_id AND a.id = r.attempt_id AND a.submission_id = @s
            """, ("s", Guid.Parse(submissionId)));
    }

    // ======================= BL8-16：背景の処理のログに患者の情報を出さない =======================

    [Fact]
    [Trait("Req", "REQ-501-6")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_16_the_worker_logs_no_patient_encounter_patient_number_or_receipt_identifier()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        await SetSettingAsync(s, ScheduleKey, true);
        await SetSettingAsync(s, ReconTimeKey, 0);
        // ZERO の患者番号は医療機関ごとの連番で、新しい医療機関では 13・21 のような2桁になる。2桁の値は、ログの所要時間「(13ms)」や
        // 例外の行番号「line 21」と偶然一致して、患者番号が出ていないことを確かめられない。連番を大きな値から始め、ほかの数と重ならない長さにする。
        await ExecAdminAsync("""
            INSERT INTO patients.patient_number_counter (tenant_id, last_body) VALUES (@t, 738204915)
            ON CONFLICT (tenant_id) DO UPDATE SET last_body = 738204915
            """, ("t", s.Tenant.Id));
        var blocked = await FinalizedAsync(s, 1, m => [[NotConvertibleLine(m)]]);
        await LinkLaterAsync(blocked, 1);
        var (busy, busyId) = await BusyMdAsync(s, 2, ReceiptSystemOwner);
        var mark = LevelLog.Lines.Count;
        var logMark = Logs.Lines.Count;

        await RoundAsync(s);
        await RoundAsync(s, await DueAsync(busyId));
        await ExecAdminAsync("CREATE OR REPLACE FUNCTION public.qa434_fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'qa434: fail'; END $$;"
            + "CREATE TRIGGER qa434_fail BEFORE INSERT ON billing_link.auto_send_outcome FOR EACH ROW EXECUTE FUNCTION public.qa434_fail();");
        try
        {
            var third = await FinalizedAsync(s, 3, m => [[NotConvertibleLine(m)]]);
            await LinkLaterAsync(third, 3);
            await RoundAsync(s, tolerateErrors: true); // 例外の経路のログも見る
        }
        finally
        {
            await ExecAdminAsync("DROP TRIGGER IF EXISTS qa434_fail ON billing_link.auto_send_outcome");
        }

        await ReconRoundAsync(s);

        var words = new List<string> { blocked.PatientId, blocked.EncounterId, blocked.R.ZeroNumber, blocked.R.Number, busy.PatientId, busy.EncounterId, busy.R.ZeroNumber, busy.R.Number };
        Assert.All(new[] { blocked.R.ZeroNumber, busy.R.ZeroNumber }, n => Assert.True(n.Length >= 10, $"患者番号 {n} が短い（この試験の前提）"));
        var link = await VisitLinkRowAsync(busy.EncounterId);
        if (link?["external_visit_ref"] is string visitRef) words.Add(visitRef);
        foreach (var (_, category, text) in LevelLog.Lines.Skip(mark))
        {
            foreach (var word in words)
            {
                Assert.False(System.Text.RegularExpressions.Regex.IsMatch(text, $@"\b{System.Text.RegularExpressions.Regex.Escape(word)}\b"), $"背景の処理の間のログ（{category}）に {word} が出ている：{text}");
            }
        }

        foreach (var line in Logs.Lines.Skip(logMark))
        {
            foreach (var word in words) Assert.DoesNotContain(word, line, StringComparison.Ordinal);
        }
    }
}

/// <summary>
/// #434（BL-8）の受入試験：コミットの結果が分からないまま止まった後の一回りで、同じ鍵で入り直して二つ目を作らない（BL8-11。設計メモ 6.2、ADR-0038 決定3）。
/// コミットの後に接続が切れた例外を出す差し替え（<see cref="BillingLinkTestBase.UsesCommitFault"/>）を使う。
/// </summary>
public sealed class Issue434CommitUnknownTests : Issue434Base
{
    protected override bool UsesCommitFault => true;

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_11_after_an_unknown_commit_of_the_automatic_send_the_next_round_reenters_with_the_same_key_and_makes_no_second_submission()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        await RoundAsync(s); // 結び付けの前に仕事だけができる（待つ）
        var key = (Guid)(await JobAsync(r.EncounterId))!["medical_data_idempotency_key"]!;
        await LinkLaterAsync(r, 1);

        Fault.Armed = true;
        await RoundAsync(s, tolerateErrors: true);
        Assert.False(Fault.Armed, "試行の行を足したトランザクションのコミットに差し込みが当たっていない");
        await RoundAsync(s, tolerateErrors: true);
        await RoundAsync(s, tolerateErrors: true);

        var md = Assert.Single(await SubmissionsOfAsync(r.EncounterId));
        Assert.Equal(key, md.Key);
        Assert.Single(await AttemptsOfAsync(md.Id.ToString()));
        Assert.True(Md().LiveCount(s.Tenant.Id) <= 1);
    }

    [Fact]
    [Trait("Req", "REQ-503-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_11_after_an_unknown_commit_of_the_automatic_resend_the_next_round_makes_no_second_attempt()
    {
        var s = await SetUpReceptionAsync();
        var (_, id) = await BusyVisitAsync(s, 1);
        var due = await DueAsync(id);
        var received = Received(s.Tenant.Id);

        Fault.Armed = true;
        await RoundAsync(s, due, tolerateErrors: true);
        Assert.False(Fault.Armed, "送り直しの試行を足したトランザクションのコミットに差し込みが当たっていない");
        await RoundAsync(s, due.AddSeconds(5), tolerateErrors: true);
        await RoundAsync(s, due.AddMinutes(10), tolerateErrors: true);

        var attempts = await AttemptsOfAsync(id);
        Assert.Equal(2, attempts.Count);
        Assert.Equal("auto_terminal_busy_resend", attempts[1].Kind);
        Assert.True(Received(s.Tenant.Id) - received <= 1);
    }
}
