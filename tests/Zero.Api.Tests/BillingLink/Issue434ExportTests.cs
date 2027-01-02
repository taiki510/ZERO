using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantExport;
using Zero.Kernel.Identifiers;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）の書き出し・取り込み（BL8-21。設計メモ docs/specs/billing-automation.md 15.3、受入条件2・3・4、HZ-306・HZ-307）。
/// 形の版5で足した自動の処理の行・主体の種類・受付の遷移の主体・新しい設定のキーが往復し、版4の行は staff として読み、取り込みで自動の処理が止まり、
/// 組の合わない行・範囲の外の設定の値を拒むこと。PR #486（受入テスト）はこの部分の試験を持たないので、実装者が書いた（15.3 の最後）。
/// 元の DB の行は、通常の API と背景の処理の一回り（<see cref="Issue434Base.RoundAsync"/>）で作る。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "434")]
public sealed class Issue434ExportTests : Issue434Base, IAsyncLifetime
{
    private readonly List<TargetSite> _targets = [];
    private readonly List<DirectoryInfo> _directories = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var target in _targets) await target.DisposeAsync();
        foreach (var directory in _directories)
        {
            try { directory.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        await base.DisposeAsync();
    }

    /// <summary>準備の医師・診療科の対応表を、対応表の権限を持つ管理者が作ったものにする（取り込みは時点の権限を確かめる。#433 の試験と同じ）。</summary>
    protected override async Task OnReceptionSetUpAsync(Setup setup)
    {
        await base.OnReceptionSetUpAsync(setup);
        var (_, admin) = await AdminOfAsync(setup);
        await ExecAdminAsync("UPDATE billing_link.physician_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
        await ExecAdminAsync("UPDATE billing_link.department_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
    }

    // ======================= 1. 往復 =======================

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-307")]
    public async Task BL8_21_1_automation_rows_actor_kinds_system_transitions_and_new_setting_keys_survive_export_and_import()
    {
        var s = await SetUpReceptionAsync();
        // 職員の送信が「他端末使用中」→ 自動の送り直し（試行2）→ もう一度「他端末使用中」→ 回数を使い切って止まる（止まった記録はない）
        await SetSettingAsync(s, ResendMaxKey, 1);
        await SetSettingAsync(s, ResendIntervalKey, 300);
        var (busy, busyId) = await BusyVisitAsync(s, 1);
        Respond("SubmitVisitAsync", "OtherTerminalInUse", "90");
        await RoundAsync(s, await DueAsync(busyId, 300));
        Assert.Equal(1, await AutoResendsAsync(busyId));

        // 確定と同時の送信（zero：来院と中途データを自動で送る）
        await UseOnFinalizeAsync(s);
        var auto = await FinalizedAsync(s, 2);
        for (var i = 0; i < 4 && await JobOutcomeAsync(auto.EncounterId) is null; i++) await RoundAsync(s); // 来院の受理の後の一回りで中途データへ
        Assert.Equal("submitted", (await JobOutcomeAsync(auto.EncounterId))?.Outcome);

        // 定時の照合（主体なし）。新しい5つのキーは既定でない値（送信のきっかけは on_physician_finalize のまま）
        await SetSettingAsync(s, ScheduleKey, true);
        await SetSettingAsync(s, ReconTimeKey, 0);
        await ReconRoundAsync(s);
        Assert.Contains(await RunsOfAsync(s.Tenant), r => r.Initiator == "scheduled");

        var before = await SnapshotAsync(Root.Database, s.Tenant.Id);
        var folder = await ExportOkAsync(s.Tenant);
        Assert.Equal(41, (int?)ManifestOf(folder)["formatVersion"]); // #1629（検査の依頼番号）で版41、#1635（診療科の版番号と変更の記録）で版40、#84 の実装C（職員を登録した人）で版39、#84 の実装B（申請と決定、承認）で版38、#550 の D（記録の版の印刷）で版37、#84（利用状態と変更の履歴）で版36、#550 の C（文書の印刷・交付・渡し方・設定）で版35、#550（文書と様式）で版34、#561（次回の目安による抽出の列）で版33、#557（台帳の登録の確かめと主担当の履歴）で版32、#609（患者の背景）で版31、#562（検査漏れの列）で版30、#535 で版29（O欄への引用）、#547 で版28（記録のひな形）、#541 で版27（処方箋の発行・交付・始末・出さないの記録）、#949 で版26（検査結果への対応）、#543 で版25（会計連携の検査・栄養指導の明細）、#546 で版24（問診）、#911 で版23（処方の行の投与総量）、#538 で版22（栄養指導の記録）、#545 で版21（手での戻しと受付の設定）、#910 で版20（医療機関の届け出た情報）、#539 で版19（次回の目安）、#534 で版18（検査結果の訂正・確認）、#470 で版17（病名の取消）、#733 で版16（検査の指示・セット・結果）、#548 で版15（記録の追記）、#530 で版14（受付の保険の選択と資格確認）。#467 で版6（送った病名の明細）、#447 で版7（処方）、#542 で版8（会計済み）、#554 で版9（病名）、#531 で版10（予診）、#560 で版11（継続管理）、#540 で版12（処方の取消）、#612 で版13（保険）に上げた。版5の項目はそのまま書く
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var after = await SnapshotAsync(target.Database, s.Tenant.Id);

        // 取り込みが足す行（imported の終わり・仕事、tenant-imported の止まった記録）を除いて、行が同じ
        foreach (var (table, rows) in before)
        {
            var extra = after[table].Except(rows, StringComparer.Ordinal).ToList();
            Assert.True(rows.All(after[table].Contains), $"表 {table} の元の行が取り込み先にない");
            Assert.True(extra.All(e => e.Contains("\"imported\"", StringComparison.Ordinal) || e.Contains("\"tenant-imported\"", StringComparison.Ordinal)
                                       || table == "billing_link.auto_send_request"),
                $"表 {table} に取り込みが足す行のほかの行がある：{extra.Count} 行");
        }

        // 自動で送った受付の遷移 billing_submitted は system のまま（職員なし）
        var transition = await TextsOnAsync(target.Database,
            "SELECT changed_by_kind || '/' || coalesce(changed_by::text, '-') FROM reception.encounter_status_change WHERE encounter_id = @e AND cause = 'billing_submitted'",
            ("e", Guid.Parse(auto.EncounterId)));
        Assert.Equal(["system/-"], transition);
        Assert.Equal(["auto_on_finalize"], await TextsOnAsync(target.Database,
            "SELECT DISTINCT requested_by_kind FROM billing_link.submission WHERE encounter_id = @e", ("e", Guid.Parse(auto.EncounterId))));
        Assert.Contains("auto_terminal_busy_resend", await TextsOnAsync(target.Database,
            "SELECT started_by_kind FROM billing_link.submission_attempt WHERE submission_id = @s", ("s", Guid.Parse(busyId))));

        // 新しいキーの値が取り込み先でも同じに読める
        foreach (var (key, value) in new[] { (SendTriggerKey, "\"on_physician_finalize\""), (ResendMaxKey, "1"), (ResendIntervalKey, "300"), (ScheduleKey, "true"), (ReconTimeKey, "0") })
        {
            Assert.Equal([value], await TextsOnAsync(target.Database,
                "SELECT value FROM billing_link.setting_change WHERE tenant_id = @t AND key = @k ORDER BY revision DESC LIMIT 1", ("t", s.Tenant.Id), ("k", key)));
        }

        _ = busy;
    }

    // ======================= 2. 取り込みで止まる =======================

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_21_2_after_import_no_open_job_finalized_encounter_or_busy_submission_is_sent_automatically()
    {
        var s = await SetUpReceptionAsync();
        var (_, busyId) = await BusyVisitAsync(s, 1); // 24時間以内の「他端末使用中」
        await SetSettingAsync(s, OwnerKey, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var waiting = await FinalizedAsync(s, 2);
        await RoundAsync(s); // 仕事ができ、結び付けを待つ
        Assert.NotNull(await JobAsync(waiting.EncounterId));
        Assert.Null(await JobOutcomeAsync(waiting.EncounterId));
        await LinkLaterAsync(waiting, 2); // 元では次の一回りで送られる形（ここでは回さない）
        var noJob = await FinalizedAsync(s, 3); // 仕事のまだない診察終了の受付

        var folder = await ExportOkAsync(s.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);

        Assert.Equal(["imported"], await TextsOnAsync(target.Database,
            "SELECT o.outcome FROM billing_link.auto_send_request r JOIN billing_link.auto_send_outcome o ON o.tenant_id = r.tenant_id AND o.request_id = r.id WHERE r.encounter_id = @e",
            ("e", Guid.Parse(waiting.EncounterId))));
        Assert.Equal(["imported"], await TextsOnAsync(target.Database,
            "SELECT o.outcome FROM billing_link.auto_send_request r JOIN billing_link.auto_send_outcome o ON o.tenant_id = r.tenant_id AND o.request_id = r.id WHERE r.encounter_id = @e",
            ("e", Guid.Parse(noJob.EncounterId))));
        Assert.Equal(["1/tenant-imported"], await TextsOnAsync(target.Database,
            "SELECT after_attempt_number || '/' || stop_code FROM billing_link.auto_resend_stop WHERE submission_id = @s", ("s", Guid.Parse(busyId))));

        // 取り込み先の一回り（送り直しの時刻を過ぎた時刻でも）で、試行も送信も増えない（部品を呼ぶ前に試行の行を足すので、行が増えないことは部品を呼ばないこと）
        const string Count = "SELECT (SELECT count(*) FROM billing_link.submission_attempt WHERE tenant_id = @t) || '/' || (SELECT count(*) FROM billing_link.submission WHERE tenant_id = @t)";
        var counts = await TextsOnAsync(target.Database, Count, ("t", s.Tenant.Id));
        var worker = target.App.Services.GetServices<IHostedService>().OfType<Zero.Modules.BillingLink.BillingAutomationWorker>().Single();
        var now = DateTimeOffset.Parse((await TextsOnAsync(target.Database, "SELECT now()::text"))[0], System.Globalization.CultureInfo.InvariantCulture);
        var run = await worker.RunTenantOnceAsync(new TenantId(s.Tenant.Id), now.AddMinutes(10), Ct);
        Assert.Null(run.FailedExceptionType);
        Assert.Equal(counts, await TextsOnAsync(target.Database, Count, ("t", s.Tenant.Id)));
    }

    /// <summary>
    /// 取り込みが足す imported の範囲（#1061 で「会計待ち」「会計済み」に広げた。設計メモ 15.3）：職員が中途データまで送り終えた受付と、設定を変える前に確定した受付には足さない
    /// （送ってあるのに「医事職員が手で送る」意味の imported を出さない）。取り込み先の一回りでは、どちらも送らない。
    /// </summary>
    [Fact]
    [Trait("Issue", "1061")]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_21_2_import_does_not_mark_as_imported_an_encounter_whose_medical_data_staff_had_sent_or_that_was_finalized_before_the_switch()
    {
        var s = await SetUpReceptionAsync();
        var before = await FinalizedAsync(s, 1); // 設定を変える前に確定
        await UseOnFinalizeAsync(s);
        var sent = await FinalizedAsync(s, 2);
        var notSent = await FinalizedAsync(s, 3);
        foreach (var r in new[] { before, sent, notSent }) await AssertStatusAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        await AssertStatusAsync(await SendMdAsync(s.Clerk, sent.EncounterId, sent.PatientId), HttpStatusCode.OK);
        foreach (var r in new[] { before, sent, notSent })
        {
            Assert.Null(await JobAsync(r.EncounterId));
            Assert.Equal("awaiting_billing", await EncounterStatusAsync(r.EncounterId));
        }

        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(s.Tenant));

        const string Outcome = "SELECT o.outcome FROM billing_link.auto_send_request r JOIN billing_link.auto_send_outcome o ON o.tenant_id = r.tenant_id AND o.request_id = r.id WHERE r.encounter_id = @e";
        Assert.Equal(["imported"], await TextsOnAsync(target.Database, Outcome, ("e", Guid.Parse(notSent.EncounterId))));
        Assert.Empty(await TextsOnAsync(target.Database, Outcome, ("e", Guid.Parse(sent.EncounterId))));
        Assert.Empty(await TextsOnAsync(target.Database, Outcome, ("e", Guid.Parse(before.EncounterId))));

        const string Count = "SELECT (SELECT count(*) FROM billing_link.submission_attempt WHERE tenant_id = @t) || '/' || (SELECT count(*) FROM billing_link.submission WHERE tenant_id = @t)";
        var counts = await TextsOnAsync(target.Database, Count, ("t", s.Tenant.Id));
        var worker = target.App.Services.GetServices<IHostedService>().OfType<Zero.Modules.BillingLink.BillingAutomationWorker>().Single();
        for (var i = 0; i < 2; i++) Assert.Null((await worker.RunTenantOnceAsync(new TenantId(s.Tenant.Id), null, Ct)).FailedExceptionType);

        Assert.Equal(counts, await TextsOnAsync(target.Database, Count, ("t", s.Tenant.Id)));
        Assert.Equal(["imported"], await TextsOnAsync(target.Database, Outcome, ("e", Guid.Parse(notSent.EncounterId))));
        Assert.Equal(["superseded"], await TextsOnAsync(target.Database, Outcome, ("e", Guid.Parse(sent.EncounterId))));
        Assert.Empty(await TextsOnAsync(target.Database, Outcome, ("e", Guid.Parse(before.EncounterId))));
    }

    // ======================= 3. 古い版 =======================

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-307")]
    public async Task BL8_21_3_a_version_4_export_is_read_with_every_actor_kind_as_staff()
    {
        var s = await SetUpReceptionAsync();
        var sent = await SentAsync(s, 1);
        Assert.Equal(HttpStatusCode.Created, (await s.Clerk.PostAsync(Recon, new JsonObject { ["serviceDate"] = sent.R.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) })).StatusCode);
        var folder = Clone(await ExportOkAsync(s.Tenant));
        Issue345FormatVersionTests.MakeVersion4(folder);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);

        foreach (var sql in new[]
        {
            "SELECT DISTINCT requested_by_kind FROM billing_link.submission WHERE tenant_id = @t",
            "SELECT DISTINCT started_by_kind FROM billing_link.submission_attempt WHERE tenant_id = @t",
            "SELECT DISTINCT linked_by_kind FROM billing_link.visit_link WHERE tenant_id = @t",
            "SELECT DISTINCT initiator FROM billing_link.reconciliation_run WHERE tenant_id = @t",
            "SELECT DISTINCT changed_by_kind FROM reception.encounter_status_change WHERE tenant_id = @t",
        })
        {
            Assert.Equal(["staff"], await TextsOnAsync(target.Database, sql, ("t", s.Tenant.Id)));
        }
    }

    // ======================= 4. 拒む =======================

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-307")]
    public async Task BL8_21_4_mismatched_automation_rows_and_out_of_range_setting_values_are_refused_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, ResendMaxKey, 5);
        await UseOnFinalizeAsync(s);
        var auto = await FinalizedAsync(s, 1);
        for (var i = 0; i < 4 && await JobOutcomeAsync(auto.EncounterId) is null; i++) await RoundAsync(s);
        Assert.Equal("submitted", (await JobOutcomeAsync(auto.EncounterId))?.Outcome);
        var other = await SentAsync(s, 2); // 職員の送信（遷移は staff）
        var folder = await ExportOkAsync(s.Tenant);
        var e = auto.EncounterId;

        const string Submissions = "billing_link/submission.ndjson";
        const string Changes = "reception/encounter_status_change.ndjson";
        const string Requests = "billing_link/auto_send_request.ndjson";
        const string Outcomes = "billing_link/auto_send_outcome.ndjson";
        const string Settings = "billing_link/setting_change.ndjson";
        var cases = new (string Name, string File, Func<List<JsonObject>, List<JsonObject>> Edit, string Rule)[]
        {
            ("自動の種類の送信に職員を入れた", Submissions, rows => Each(rows, x => (string?)x["encounterId"] == e, x => x["requestedBy"] = s.ClerkStaffId.ToString()), "billing_link.actor_kind_invalid"),
            ("存在しない仕事を指す終わり", Outcomes, rows => Each(rows, _ => true, x => x["requestId"] = Guid.NewGuid().ToString()), "reference.missing"),
            ("自動の送信の遷移を staff にした", Changes, rows => Each(rows, x => (string?)x["encounterId"] == e && (string?)x["cause"] == "billing_submitted",
                x => { x["changedByKind"] = "staff"; x["changedBy"] = s.ClerkStaffId.ToString(); }), "billing_link.status_changed_by_mismatch"),
            ("職員の送信の遷移を system にした", Changes, rows => Each(rows, x => (string?)x["encounterId"] == other.EncounterId && (string?)x["cause"] == "billing_submitted",
                x => { x["changedByKind"] = "system"; x["changedBy"] = null; }), "billing_link.status_changed_by_mismatch"),
            ("billing_submitted でない遷移を system にした", Changes, rows => Each(rows, x => (string?)x["encounterId"] == e && (string?)x["cause"] == "accepted",
                x => { x["changedByKind"] = "system"; x["changedBy"] = null; }), "reception.changed_by_kind_invalid"),
            ("仕事の診療日を受付と違えた", Requests, rows => Each(rows, _ => true, x => x["serviceDate"] = "2020-01-01"), "billing_link.encounter_mismatch"),
            ("submitted の終わりに仕事の鍵の中途データの送信がない", Requests, rows => Each(rows, _ => true, x => x["medicalDataIdempotencyKey"] = Guid.NewGuid().ToString()), "billing_link.auto_send_outcome_mismatch"),
            ("送り直しの上限を範囲の外にした", Settings, rows => Each(rows, x => (string?)x["key"] == ResendMaxKey, x => x["value"] = "11"), "value.invalid"),
            ("送り直しの上限を文字列にした", Settings, rows => Each(rows, x => (string?)x["key"] == ResendMaxKey, x => x["value"] = "\"5\""), "value.invalid"),
        };

        foreach (var (name, file, edit, rule) in cases)
        {
            var tampered = Clone(folder);
            Rewrite(tampered, file, edit);
            var target = await NewTargetAsync();

            var (exit, output) = await ImportAsync(target, tampered);

            Assert.True(exit != 0, $"{name}：拒まれなかった");
            Assert.True(output.Contains(rule, StringComparison.Ordinal), $"{name}：規則 {rule} で拒まれなかった（出力：{output}）");
            Assert.True((await TextsOnAsync(target.Database, "SELECT id::text FROM tenancy.tenant WHERE status = 'active'")).Count == 0, $"{name}：医療機関が有効になった");
            Assert.True((await TextsOnAsync(target.Database, "SELECT id::text FROM billing_link.submission UNION ALL SELECT id::text FROM billing_link.auto_send_request")).Count == 0,
                $"{name}：会計連携の行が残った");
        }
    }

    // ======================= 補助 =======================

    private static List<JsonObject> Each(List<JsonObject> rows, Func<JsonObject, bool> when, Action<JsonObject> edit)
    {
        var hit = rows.Where(when).ToList();
        Assert.NotEmpty(hit); // 細工の対象がない（場面の作り方の誤り）
        foreach (var row in hit) edit(row);
        return rows;
    }

    /// <summary>billing_link の全部の表と受付の遷移の、その医療機関の全行（tenant_id を除く。manual_resolution の seq は使わない場面）。</summary>
    private static async Task<SortedDictionary<string, List<string>>> SnapshotAsync(TestDatabase db, Guid tenant)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in BillingLinkExportCatalog.Tables.Select(t => t.Table).Append("reception.encounter_status_change"))
        {
            result[table] = await TextsOnAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenant));
        }

        return result;
    }

    private static async Task<List<string>> TextsOnAsync(TestDatabase db, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(db.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) result.Add(reader.GetString(0));
        return result;
    }

    private DirectoryInfo NewDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("zero-export-434-");
        _directories.Add(directory);
        return directory;
    }

    private async Task<string> ExportOkAsync(TestTenant tenant)
    {
        var destination = Path.Combine(NewDirectory().FullName, "out");
        var (exit, output) = await TenantExportTestBase.RunAsync(Root.Database, "", "--export-tenant", tenant.Code, destination);
        Assert.True(exit == 0, $"書き出しが失敗：{output}");
        return destination;
    }

    private string Clone(string folder)
    {
        var destination = Path.Combine(NewDirectory().FullName, "copy");
        Copy(folder, destination);
        return destination;

        static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (var directory in Directory.GetDirectories(from)) Copy(directory, Path.Combine(to, Path.GetFileName(directory)));
        }
    }

    private async Task<TargetSite> NewTargetAsync()
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var target = new TargetSite(root, Clock);
        _targets.Add(target);
        Assert.Equal(0, (await TenantExportTestBase.RunAsync(root.Database, "", "--migrate")).Exit);
        return target;
    }

    private static async Task ImportOkAsync(TargetSite target, string folder)
    {
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"取り込みが失敗：{output}");
    }
}
