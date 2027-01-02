using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携の台帳を、医療機関単位の書き出し・取り込みの範囲に足す（#433、BL-7、リスクA、HZ-306）。設計メモ docs/specs/tenant-export.md 14節。
/// 元の DB の台帳は、通常の API と模擬の相手（故障の値・応答の差し替え）で作る（7.3節の決まり）。API で作れない符号（結果・印・照合の行の値）は、
/// 通常の書き込みが作る行と同じ形の行を、管理用の接続で既存の行から写して足す（<see cref="TopUpCodesAsync"/>。取り込みの確かめを通る形に限る）。
/// 受入テストを実装より先に書くテスト担当のPRがなかったので、実装者が書いた（PR本文の「確かめていないこと」に書く）。
/// 架空のデータだけを使う。
/// 土台は <see cref="Issue543Base"/>（#543 の検査の指示・栄養指導の記録の補助を往復の場面で使うため。#543 の PR で Issue432Base から替えた。足した補助は設定・既定を変えない）。
/// </summary>
public sealed class Issue433BillingLinkExportTests : Issue543Base, IAsyncLifetime
{
    private const string ImportPassword = "Kakuu-Pass-Import2026x";
    private static readonly string[] AllDifferentItems = ["physician", "department", "visit_time", "registered_at"];
    private static readonly string[] PartialDrugs = ["drugs"];
    private static readonly string[] PartialDiseases = ["diseases"];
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

    /// <summary>準備の医師・診療科の対応表を、対応表の権限（billing.mapping.manage）を持つ管理者が作ったものにする（取り込みは時点の権限を確かめる。14.5 の (B)）。</summary>
    protected override async Task OnReceptionSetUpAsync(Setup setup)
    {
        await base.OnReceptionSetUpAsync(setup);
        var (_, admin) = await AdminOfAsync(setup);
        await ScalarAdminAsync("UPDATE billing_link.physician_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
        await ScalarAdminAsync("UPDATE billing_link.department_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
    }

    // ======================= 元の台帳（7.3節） =======================

    private sealed record Ledger(
        Setup S, TestStaff Admin1, TestStaff Admin2, DateOnly Today, Ready431 Accepted, string MdGeneration1, string MdGeneration2, Ready431 Unknown, Ready431 Rejected,
        Ready431 InFlight, Ready431 Cancelled, Ready431 ReceiptOwned, Ready431 Unsent, Ready431 LinkedOnly, Ready431 ReceiptLinkedOnly);

    /// <summary>
    /// 会計連携の全部の項目の種類が1件以上ある医療機関（14.9 の1）。医師・診療科の付け替え（鎖の長さ2）、持ち主の設定の変更（zero → receipt_system → 既定に戻す（NULL）
    /// → 最後の持ち主 <paramref name="finalOwner"/> の revision 4）、受理・不明・拒否・結果のない試行（送信中）、中途データの世代・削除・「直した」の記録、時点ごとの量と小数の量の明細、
    /// レセコンの受付の取消（zero）と、受付の取消をレセコンで行った記録（receipt_system）、照合と一覧の閲覧。
    /// LinkedOnly・ReceiptLinkedOnly は、中途データの送信・印・照合の行が指していない結び付け（細工の試験で、DB の外部キーでなく取り込みの確かめが止めることを見るため。#483 のレビュー）。
    /// </summary>
    /// <param name="settle">Accepted の受付を会計済みにする（形の版8の表。#542）。版7より前の形に直す試験は false（会計済みの遷移は版7にない）。</param>
    /// <param name="labNutrition">
    /// Accepted の受付に当日の検査の指示と、依頼を受けた栄養指導の記録を置き、送った中途データに検査・栄養指導の明細と「直した」の写しを持たせる（形の版25の表と列。#543）。
    /// 古い版に直す試験は false（版を下げる補助は栄養指導の記録のない場面に使う。<see cref="Issue345FormatVersionTests.MakeVersion21"/>）。
    /// </param>
    private async Task<Ledger> SeedLedgerAsync(string code = "kakuu-01", string name = "架空第一クリニック", int people = 0, string finalOwner = ReceiptSystemOwner, bool settle = true,
        bool labNutrition = false)
    {
        var s = await SetUpReceptionAsync(code, name);
        var (adminBrowser, admin1) = await AdminOfAsync(s);
        var (_, admin2) = await LoginStaffAsync(s.Tenant, "test-user-22", "架空 管理者二", Role.Admin);

        // 医師・診療科の付け替え（対応表の権限を持つ管理者の API）。付け替えた後の符号も模擬の相手が知る（D0002・08）
        await OkAsync(await adminBrowser.PostAsync("/api/billing/physician-links", new JsonObject
        {
            ["staffId"] = s.PhysicianStaff.StaffId.ToString(), ["receiptPhysicianCode"] = "D0002", ["reason"] = "架空の理由：医師コードの付け替え", ["expectedReceiptCode"] = "D0001",
        }));
        await OkAsync(await adminBrowser.PostAsync("/api/billing/department-links", new JsonObject
        {
            ["departmentId"] = s.Diabetes.ToString(), ["receiptDepartmentCode"] = "08", ["reason"] = "架空の理由：診療科コードの付け替え", ["expectedReceiptCode"] = "03",
        }));
        await OwnerAsync(adminBrowser, ZeroOwner, 0);

        // zero：来院の受理と結び付け、中途データ（時点ごとの量・小数の量・成分量からの換算・回数の処方）、訂正の後の「直した」、削除、新しい世代
        string? nutritionRequest = null;
        var accepted = await Ready431Async(setup: s, person: people + 1, prescriptions: m =>
            [[TimedLine(m), Line(m, 2, DrugA, Uniform("0.5"))], [PrnLine(m), IngredientDailyLine(m, 2)]],
            beforeFinalize: labNutrition
                ? async (setup, encounterId, patientId) =>
                {
                    // 検査の指示・栄養指導の依頼は「診察終了」の後には作れないので、記録の確定の前に作る（#543。請求用コードのある検査マスタの版で、当日の2検査）
                    await CreateLabOrderAsync(setup, encounterId, patientId, Lab(SameDay, Hba1c, Fpg), await LoadLabMasterAsync(setup.Tenant));
                    nutritionRequest = (await AcceptedRequestAsync(setup, encounterId, patientId)).Id;
                }
                : null);
        if (labNutrition)
        {
            await FinalizedNgAsync(s, accepted.EncounterId, accepted.PatientId, nutritionRequest);
        }

        var md1 = await SendMdIdAsync(accepted);
        await CorrectRecordAsync(accepted, accepted.RecordVersionId);
        await FixedAtReceiptOkAsync(accepted, md1, "架空のメモ：レセコンで数量を直した");
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(accepted, md1)).StatusCode);
        var md2 = SubmissionIdOf(await StateAsync(await ReplaceMdAsync(accepted, md1), HttpStatusCode.OK));

        // 会計の結果の照会と会計済み（形の版8。#542、billing-link-m3.md 14.11）：レセコンの患者の台帳に識別情報を登録し、会計を確定してから照会し、会計済みにする
        if (settle)
        {
            await SettleAcceptedAsync(s, accepted, people + 1);
        }

        // 不明（応答なし）・拒否・結果のない試行（結果の書き込みを止めて送る）
        var unknown = await UnsentUnknownAsync(s, people + 2);
        var rejected = await Ready431Async(setup: s, person: people + 3, link: false);
        Respond("SubmitVisitAsync", "Rejected", "90");
        Assert.Equal("rejected", Status(await StateAsync(await SubmitAsync(s.Clerk, rejected.EncounterId, rejected.PatientId), HttpStatusCode.OK)));
        var inFlight = await Ready431Async(setup: s, person: people + 4, link: false);
        await BlockResultInsertsAsync(true);
        try
        {
            using var _ = await SubmitAsync(s.Clerk, inFlight.EncounterId, inFlight.PatientId);
        }
        finally
        {
            await BlockResultInsertsAsync(false);
        }

        // レセコンの受付の取消（記録を取り消してから。#431）
        var cancelled = await Ready431Async(setup: s, person: people + 5, prescriptions: _ => []);
        await VoidRecordAsync(cancelled, cancelled.RecordVersionId);
        await OkAsync(await CancelReceiptVisitAsync(cancelled));

        // 送っていない受付（取り込み先で持ち主の設定を確かめる）
        var unsent = await Ready431Async(setup: s, person: people + 6, link: false);

        var today = await DbTodayAsync();
        await RunOkAsync(s.Clerk, today);

        // receipt_system：レセコンの受付の結び付けと中途データ（会計待ちの印）、レセコンで受付を取り消した記録
        await OwnerAsync(adminBrowser, ReceiptSystemOwner, 1);
        await ReceiptItemsOkAsync(s.Clerk, today); // レセコンの受付の一覧を見た記録（receipt_system だけで使う）
        var receiptOwned = await Ready431Async(ReceiptSystemOwner, setup: s, person: people + 7, beforeFinalize: AddUncodedDiseaseAsync); // 病名の明細も1行（形の版6。#467）
        await OkAsync(await SendMdAsync(receiptOwned.R));
        var receiptCancelled = await Ready431Async(ReceiptSystemOwner, setup: s, person: people + 8, prescriptions: _ => []);
        await VoidRecordAsync(receiptCancelled, receiptCancelled.RecordVersionId);
        await OkAsync(await CancelAsync(s.Clerk, receiptCancelled.EncounterId, receiptCancelled.PatientId, "架空の理由：別の患者で受け付けた"));
        await OkAsync(await ResolveAsync(s.Clerk, receiptCancelled.EncounterId, receiptCancelled.PatientId, "receipt_visit_cancelled_at_receipt", null));
        await RunOkAsync(s.Clerk, today);
        var receiptLinkedOnly = await Ready431Async(ReceiptSystemOwner, setup: s, person: people + 9, prescriptions: _ => []);

        // 既定に戻して（値が NULL の記録。既定は zero）から、zero の受理と結び付けだけの受付を作り、最後の持ち主にする
        await OwnerAsync(adminBrowser, null, 2);
        var linkedOnly = await Ready431Async(setup: s, person: people + 10, prescriptions: _ => []);
        await OwnerAsync(adminBrowser, finalOwner, 3);

        return new Ledger(s, admin1, admin2, today, accepted, md1, md2, unknown, rejected, inFlight, cancelled, receiptOwned, unsent, linkedOnly, receiptLinkedOnly);
    }

    /// <summary>受付を会計済みにする（レセコンの患者の台帳に識別情報を登録し、会計を確定してから照会し、会計済みにする。#542）。</summary>
    private async Task SettleAcceptedAsync(Setup s, Ready431 accepted, int person)
    {
        var acceptedBody = Distinct(person);
        SettlementMockMeans.RegisterPatient(AdapterObject(), s.Tenant.Id, accepted.R.Number, (string)acceptedBody["nameKana"]!,
            DateOnly.ParseExact((string)acceptedBody["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        SettlementMockMeans.Settle(AdapterObject(), s.Tenant.Id, await VisitRefOfAsync(accepted));
        var inquiry = await s.Clerk.PostAsync($"{Enc}/{accepted.EncounterId}/settlement-inquiries", new JsonObject { ["patientId"] = accepted.PatientId });
        var inquiryBody = JsonNode.Parse(await inquiry.Content.ReadAsStringAsync(Ct))!;
        Assert.True(inquiry.StatusCode == HttpStatusCode.Created && (string?)inquiryBody["settlement"]!["state"] == "found", inquiryBody.ToJsonString());
        await OkAsync(await s.Clerk.PostAsync($"{Enc}/{accepted.EncounterId}/settlement-confirmations", new JsonObject
        {
            ["patientId"] = accepted.PatientId, ["inquiryId"] = (string)inquiryBody["settlement"]!["inquiryId"]!, ["idempotencyKey"] = Guid.NewGuid().ToString(),
        }));
    }

    /// <summary>受付に未コード化の病名（転帰と転帰日つき）を付けて確定する（送った病名の明細の書き出し・取り込みを確かめるため。#467）。</summary>
    private static async Task AddUncodedDiseaseAsync(Setup s, string encounterId, string patientId)
    {
        await OkAsync(await s.Physician.PostAsync($"{Enc}/{encounterId}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["disease"] = new JsonObject
            {
                ["name"] = new JsonObject { ["coded"] = false, ["text"] = "架空の書き出し病名" },
                ["modifiers"] = new JsonArray(),
                ["startedOn"] = "2025-06-01",
                ["suspected"] = true,
                ["primary"] = false,
                ["outcome"] = new JsonObject { ["kind"] = "cured", ["on"] = "2025-06-20" },
            },
        }));
    }

    /// <summary>持ち主の設定を変える（null なら既定に戻す。値を送らない）。revision は変える前の revision。</summary>
    private static async Task OwnerAsync(Browser admin, string? owner, long revision)
    {
        var body = new JsonObject { ["useDefault"] = owner is null, ["expectedRevision"] = revision, ["reason"] = "架空の理由：試験の設定の変更" };
        if (owner is not null) body["value"] = owner;
        await OkAsync(await admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(OwnerKey), body));
    }

    private static async Task OkAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }

    // ======================= 書き出し・取り込みの補助 =======================

    private DirectoryInfo NewDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("zero-export-433-");
        _directories.Add(directory);
        return directory;
    }

    private async Task<string> ExportOkAsync(TestTenant tenant, TestDatabase? from = null)
    {
        var destination = Path.Combine(NewDirectory().FullName, "out");
        var (exit, output) = await TenantExportTestBase.RunAsync(from ?? Root.Database, "", "--export-tenant", tenant.Code, destination);
        Assert.True(exit == 0, $"書き出しが失敗：{output}");
        return destination;
    }

    private string Clone(string folder)
    {
        var destination = Path.Combine(NewDirectory().FullName, "tampered");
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
        var target = new TargetSite(root, Clock, new Dictionary<string, string?> { ["BillingLink:InquiryHold"] = InquiryHold }); // 照会の待ちも元と同じにする（#1636）
        _targets.Add(target);
        Assert.Equal(0, (await TenantExportTestBase.RunAsync(root.Database, "", "--migrate")).Exit);
        return target;
    }

    private static async Task ImportOkAsync(TargetSite target, string folder)
    {
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"取り込みが失敗：{output}");
    }

    /// <summary>billing_link の全部の表の、その医療機関の全行（tenant_id を除く全部の列）。manual_resolution の seq は医療機関の中の順位に置き換える（14.4）。</summary>
    private static async Task<SortedDictionary<string, List<string>>> LedgerSnapshotAsync(TestDatabase db, Guid tenant)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (table, _, _, ranked) in BillingLinkExportCatalog.Tables)
        {
            var rank = ranked ? " || jsonb_build_object('seq', row_number() OVER (ORDER BY t.seq))" : "";
            result[table] = await TextsAsync(db, $"SELECT ((to_jsonb(t) - 'tenant_id'){rank})::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenant));
        }

        return result;
    }

    private static async Task<long> LedgerRowsAsync(TestDatabase db)
    {
        long total = 0;
        foreach (var (table, _, _, _) in BillingLinkExportCatalog.Tables)
            total += long.Parse((await TextsAsync(db, $"SELECT count(*) FROM {table}")).Single(), System.Globalization.CultureInfo.InvariantCulture);
        return total;
    }

    // ======================= 往復（受入条件4、14.9 の1） =======================

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    public async Task BillingLink_RoundTrip_AllItemTypesAndCodesSurviveExportAndImport()
    {
        var l = await SeedLedgerAsync(labNutrition: true);
        await TopUpCodesAsync(l);
        await AddInsuranceCombinationsAsync(l);
        var tenant = l.S.Tenant.Id;

        // 場面の作り方の誤りは先に落とす：全部の表に行があり、DB の CHECK の符号がそろっている
        var before = await LedgerSnapshotAsync(Root.Database, tenant);
        foreach (var (table, rows) in before) Assert.True(rows.Count > 0, $"場面に {table} の行がない");
        await AssertEveryCodeAsync(tenant);

        var folder = await ExportOkAsync(l.S.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);

        // (1) 行の比較（作り直した *_current と previous_generation も、manual_resolution.seq は順位で）
        var after = await LedgerSnapshotAsync(target.Database, tenant);
        foreach (var (table, rows) in before)
            Assert.True(rows.SequenceEqual(after[table]), $"表 {table} の行が元と違う（元 {rows.Count} 行、取り込み先 {after[table].Count} 行）");

        // (2) 目録の網羅：billing_link の全部の表の全部の列が、書き出すか作り直すかに割り当てられている
        var tables = await TextsAsync(Root.Database, "SELECT table_schema || '.' || table_name FROM information_schema.tables WHERE table_schema = 'billing_link' AND table_name <> '__ef_migrations_history'");
        // 範囲の外に置いた表（BillingLinkExportCatalog.ExcludedTables）も含めて、すべての表をどちらかに振り分ける。範囲の外の表のファイルは書き出さない
        Assert.Equal(tables.Order(StringComparer.Ordinal), BillingLinkExportCatalog.Tables.Select(t => t.Table).Concat(BillingLinkExportCatalog.ExcludedTables).Order(StringComparer.Ordinal));
        foreach (var excluded in BillingLinkExportCatalog.ExcludedTables)
            Assert.False(File.Exists(Path.Combine(folder, "billing_link", excluded.Split('.')[1] + ".ndjson")), $"範囲の外の {excluded} が書き出されている");
        foreach (var (table, file, notExported, _) in BillingLinkExportCatalog.Tables.Where(t => t.File.Length > 0))
        {
            var parts = table.Split('.');
            var columns = await TextsAsync(Root.Database, "SELECT column_name FROM information_schema.columns WHERE table_schema = @s AND table_name = @n", ("s", parts[0]), ("n", parts[1]));
            var exported = RowsOf(folder, file).First().Select(p => System.Text.RegularExpressions.Regex.Replace(p.Key, "([A-Z])", m => "_" + m.Value.ToLowerInvariant())).ToList();
            var unassigned = columns.Where(c => c != "tenant_id" && !notExported.Contains(c) && !exported.Contains(c)).ToList();
            Assert.True(unassigned.Count == 0, $"{table} の列 {string.Join(",", unassigned)} が書き出しに割り当てられていない");
            foreach (var row in RowsOf(folder, file))
                Assert.Equal(BillingLinkExportCatalog.Keys[file].Order(StringComparer.Ordinal), row.Select(p => p.Key).Order(StringComparer.Ordinal));
        }

        // 量は JSON の数でなく、小数点以下4桁の10進の文字列（14.4）
        var amounts = RowsOf(folder, "billing_link/submission_drug_item.ndjson").Where(r => r["doseAmount"] is not null).Select(r => (string)r["doseAmount"]!).ToList();
        Assert.All(amounts, a => Assert.Matches(@"^\d+\.\d{4}$", a));
        Assert.Contains(amounts, a => !a.EndsWith(".0000", StringComparison.Ordinal)); // 小数の量（0.5 錠を1日3回の 1.5 など）が丸まらずに文字列で出る
        Assert.All(RowsOf(folder, "billing_link/submission_drug_item_timing.ndjson"), r => Assert.Matches(@"^\d+\.\d{4}$", (string)r["amount"]!));

        // (3) 取り込み先から書き出し直すと、会計連携のファイルはバイトで一致する
        var again = await ExportOkAsync(l.S.Tenant, target.Database);
        foreach (var path in BillingLinkExportCatalog.Keys.Keys)
            Assert.True(File.ReadAllBytes(Path.Combine(folder, path)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, path))), $"{path} が書き出し直しで変わった");
    }

    /// <summary>DB の CHECK の符号の一覧の値が、元の台帳に1回以上出ている（14.9 の1。出ていなければ、往復の比較がその符号を見逃す）。</summary>
    private async Task AssertEveryCodeAsync(Guid tenant)
    {
        async Task Has(string what, string sql, params string[] expected)
        {
            var actual = (await TextsAsync(Root.Database, sql, ("t", tenant))).ToHashSet(StringComparer.Ordinal);
            var missing = expected.Where(e => !actual.Contains(e)).ToList();
            Assert.True(missing.Count == 0, $"{what} の符号 {string.Join(",", missing)} が場面にない");
        }

        await Has("送信の種類", "SELECT DISTINCT kind FROM billing_link.submission WHERE tenant_id = @t", "visit_registration", "medical_data", "medical_data_deletion", "visit_cancellation");
        await Has("試行の種類", "SELECT DISTINCT submission_kind || '/' || mode FROM billing_link.submission_attempt WHERE tenant_id = @t",
            "visit_registration/send", "visit_registration/inquire", "medical_data/send", "medical_data/inquire", "medical_data_deletion/send", "medical_data_deletion/inquire",
            "visit_cancellation/send", "visit_cancellation/inquire");
        await Has("結果", "SELECT DISTINCT outcome FROM billing_link.submission_attempt_result WHERE tenant_id = @t",
            "accepted", "accepted_with_warning", "partial", "rejected", "auth_failure", "other_terminal_in_use", "not_delivered", "unknown", "found", "found_different",
            "not_found", "deleted", "still_present", "cancelled");
        await Has("不明の原因", "SELECT DISTINCT unknown_cause FROM billing_link.submission_attempt_result WHERE tenant_id = @t AND unknown_cause IS NOT NULL",
            "timeout", "duplicate_suspected", "adapter_fault", "malformed_response", "transport", "ambiguous_match", "encounter_already_linked", "unrecognized_warning");
        await Has("相違の項目", "SELECT DISTINCT unnest(different_items) FROM billing_link.submission_attempt_result WHERE tenant_id = @t",
            "physician", "department", "visit_time", "registered_at");
        await Has("一部だけの部分", "SELECT DISTINCT unnest(partial_registered) FROM billing_link.submission_attempt_result WHERE tenant_id = @t", "drugs", "diseases");
        await Has("印の結果", "SELECT DISTINCT outcome FROM billing_link.awaiting_billing_mark WHERE tenant_id = @t", "marked", "rejected", "not_delivered", "unknown");
        await Has("「直した」の種類", "SELECT DISTINCT kind FROM billing_link.manual_resolution WHERE tenant_id = @t", "fixed_at_receipt", "receipt_visit_cancelled_at_receipt");
        await Has("照合の結果", "SELECT DISTINCT outcome FROM billing_link.reconciliation_run WHERE tenant_id = @t", "completed", "could_not_reconcile");
        await Has("照合の種類", "SELECT DISTINCT kind FROM billing_link.reconciliation_item WHERE tenant_id = @t", "match", "mismatch", "zero_only", "receipt_only");
        await Has("照合の理由", "SELECT DISTINCT unnest(reasons) FROM billing_link.reconciliation_item WHERE tenant_id = @t",
            "patient_number", "department", "physician", "visit_time", "receipt_visit_missing", "zero_encounter_cancelled", "medical_data_missing", "medical_data_extra",
            "medical_data_left", "medical_data_unsettled", "medical_data_fixed_at_receipt", "medical_data_deletion_not_done");
        await Has("照合の ZERO の状態", "SELECT DISTINCT zero_visit_state FROM billing_link.reconciliation_item WHERE tenant_id = @t AND zero_visit_state IS NOT NULL",
            "none", "sending", "accepted", "accepted_with_warning", "partial", "rejected", "auth_failure", "other_terminal_in_use", "not_delivered", "unknown", "found",
            "found_different", "not_found", "linked");
        await Has("持ち主（結び付け）", "SELECT DISTINCT owner FROM billing_link.visit_link WHERE tenant_id = @t", "zero", "receipt_system");
        await Has("持ち主（照合）", "SELECT DISTINCT owner FROM billing_link.reconciliation_run WHERE tenant_id = @t", "zero", "receipt_system");
        await Has("持ち主の設定の値", "SELECT DISTINCT coalesce(value, 'NULL') FROM billing_link.setting_change WHERE tenant_id = @t", "\"zero\"", "\"receipt_system\"", "NULL");
        await Has("明細の量の形", "SELECT DISTINCT dose_mode FROM billing_link.submission_drug_item WHERE tenant_id = @t", "uniform", "per_timing");
        await Has("明細の量の単位", "SELECT DISTINCT dose_per FROM billing_link.submission_drug_item WHERE tenant_id = @t", "once", "daily");
        await Has("明細の日数・回数", "SELECT DISTINCT duration_kind FROM billing_link.submission_drug_item WHERE tenant_id = @t", "days", "times");
        await Has("明細の換算", "SELECT DISTINCT unnest(conversions) FROM billing_link.submission_drug_item WHERE tenant_id = @t", "daily_from_once", "product_from_ingredient");
        await Has("明細の院内・院外", "SELECT DISTINCT dispensing FROM billing_link.submission_drug_item WHERE tenant_id = @t", "outside", "inside");
        await Has("明細の経路", "SELECT DISTINCT route FROM billing_link.submission_drug_item WHERE tenant_id = @t", "oral", "injection", "external");
        await Has("時点", "SELECT DISTINCT timing FROM billing_link.submission_drug_item_timing WHERE tenant_id = @t", "morning", "noon", "evening", "bedtime");
        await Has("鎖の長さ2", "SELECT 'physician' FROM billing_link.physician_link WHERE tenant_id = @t AND replaces_link_id IS NOT NULL UNION SELECT 'department' FROM billing_link.department_link WHERE tenant_id = @t AND replaces_link_id IS NOT NULL",
            "physician", "department");
        await Has("結果のない試行", "SELECT 'in_flight' FROM billing_link.submission_attempt a WHERE tenant_id = @t AND NOT EXISTS (SELECT 1 FROM billing_link.submission_attempt_result r WHERE r.tenant_id = a.tenant_id AND r.attempt_id = a.id)",
            "in_flight");
    }

    // ======================= 取り込み先で二重に送らない（受入条件2、14.9 の2） =======================

    /// <summary>
    /// 取り込み先で、取り込んだ管理者2人を運用者の口で戻し、医事職員（billing.operate を持つ）を再設定と二要素の登録（別々の管理者）で再発行してログインする
    /// （tenant-export.md 6.3節の手順）。
    /// </summary>
    private Task<Browser> RestoreClerkAsync(TargetSite target, Ledger l) => RestoreClerkAsync(target, l.S, l.Admin1, l.Admin2);

    private async Task<Browser> RestoreClerkAsync(TargetSite target, Setup s, TestStaff firstAdmin, TestStaff secondAdmin)
    {
        var admin1 = await ReissueLoginAsync(target, firstAdmin);
        var admin2 = await ReissueLoginAsync(target, secondAdmin);
        using var reset = await admin1.PostAsync(AuthApi.AdminResetPassword("test-user-01"), new { identityVerificationMethod = "窓口で確認（試験）" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var resetCode = (await JsonOf(reset))!["resetCode"]!.GetValue<string>();
        using var enrol = await admin2.SendAsync(HttpMethod.Put, AuthApi.EnrollSecondFactor + "/test-user-01", AuthApi.EnrollSecondFactorBody);
        Assert.Equal(HttpStatusCode.OK, enrol.StatusCode);
        var user = new TestUser(s.Tenant, "test-user-01", "架空 事務一", resetCode, Base32Decode((string)(await JsonOf(enrol))!["secret"]!), IsAdmin: false);
        var clerk = target.NewBrowser();
        using (var first = await clerk.LoginAsync(user, Clock.GetUtcNow(), password: resetCode))
            Assert.Equal(HttpStatusCode.Forbidden, first.StatusCode); // 仮のパスワード：変えるまで使えない
        using (var choose = await clerk.PostAsync(AuthApi.ChangePassword, new { currentPassword = resetCode, newPassword = NewOne }))
            Assert.Equal(HttpStatusCode.NoContent, choose.StatusCode);
        return clerk;
    }

    private async Task<Browser> ReissueLoginAsync(TargetSite target, TestStaff admin)
    {
        var (exit, output, secret) = await ReissueAsync(target, admin.User.Tenant.Code, admin.User.UserId, ImportPassword);
        Assert.True(exit == 0, output);
        var browser = target.NewBrowser();
        using var login = await browser.LoginAsync(admin.User with { Password = ImportPassword, SecondFactorSecret = secret! }, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return browser;
    }

    private static int ReceivedIn(TargetSite target, Guid tenant) =>
        new MockHandle(target.App.Services.GetRequiredService(BillingReflection.Find("IReceiptSystemAdapter"))).ReceivedCount(tenant);

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-107")]
    public async Task BillingLink_Import_AcceptedVisitCannotBeSentAgainInTargetAndUnsettledOnesAreNotUnsent()
    {
        var l = await SeedLedgerAsync(finalOwner: ZeroOwner);
        var folder = await ExportOkAsync(l.S.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var clerk = await RestoreClerkAsync(target, l);
        var tenant = l.S.Tenant.Id;

        // 受理・不明・拒否・取消の送信の状態（API の state と試行の一覧）が、元と同じ（受付一覧の連携の状態も同じ。7.3 の最後の項目）。
        // 処方（Orders）は #447 で書き出しの範囲に入ったので、送った後に変わった印も含めて元と比べる（tenant-export.md 15.9 の (ii)。この5つの受付は病名の明細を持たない。
        // 病名も #554 で範囲に入った（16.5 の (C) で確かめる）ので、病名の明細を持つ受付でも除かずに比べられる。HZ-306）
        foreach (var r in new[] { l.Accepted, l.Unknown, l.Rejected, l.Cancelled, l.LinkedOnly })
        {
            Assert.Equal(await BodyOkAsync(l.S.Clerk, $"{Enc}/{r.EncounterId}/billing-submissions"), await BodyOkAsync(clerk, $"{Enc}/{r.EncounterId}/billing-submissions"));
            await AssertListAndStateAgreeAsync(clerk, r.EncounterId);
        }

        // 処方が取り込み先にあるので、受理した受付の送った処方の印は「変わった」に出ない（処方が見えない版6の書き出しの取り込みは、
        // BillingLink_Import_OldFormatWithoutPrescriptionsCannotDeleteAcceptedMedicalData が見る。15.9 の (ii)）
        var acceptedState = await GetBillingOkAsync(clerk, l.Accepted.EncounterId);
        Assert.DoesNotContain("prescriptions", acceptedState["state"]!["changedAfterSubmission"]?["parts"]?.AsArray().Select(x => (string?)x) ?? []);

        Assert.Equal("accepted", Status((await GetBillingOkAsync(clerk, l.Accepted.EncounterId))["state"]!));
        Assert.Equal("unknown", Status((await GetBillingOkAsync(clerk, l.Unknown.EncounterId))["state"]!));

        // 送ったはずの受付は、取り込み先で送れない（送信のある受付への 409）。模擬の相手は呼ばれない
        await AssertStatusAsync(await SubmitAsync(clerk, l.Accepted.EncounterId, l.Accepted.PatientId), HttpStatusCode.Conflict, "already-submitted");
        await AssertStatusAsync(await SubmitAsync(clerk, l.Unknown.EncounterId, l.Unknown.PatientId), HttpStatusCode.Conflict, "already-submitted");
        await AssertStatusAsync(await SubmitAsync(clerk, l.InFlight.EncounterId, l.InFlight.PatientId), HttpStatusCode.Conflict, "already-submitted");
        Assert.Equal(0, ReceivedIn(target, tenant));

        // 結果のない試行：期限の前は「送信中」、期限の後は「不明」で、どちらも「未送信」でない。照会を受け付ける
        Assert.Equal("sending", Status((await GetBillingOkAsync(clerk, l.InFlight.EncounterId))["state"]!));
        Assert.True(await ExecOnAsync(target.Database, "UPDATE billing_link.submission_attempt SET started_at = started_at - interval '1 hour' WHERE tenant_id = @t AND submission_id = @s",
            ("t", tenant), ("s", await SubmissionOfAsync(l.InFlight.EncounterId, "visit_registration"))) >= 1);
        var inFlight = await GetBillingOkAsync(clerk, l.InFlight.EncounterId);
        Assert.Equal("unknown", Status(inFlight["state"]!));
        using var inquiry = await InquireAsync(clerk, SubmissionIdOf(inFlight["state"]!), l.InFlight.PatientId, l.InFlight.EncounterId);
        Assert.Equal(HttpStatusCode.OK, inquiry.StatusCode);
    }

    /// <summary>
    /// 処方が見えない取り込み先（処方を含まない版6の書き出しの取り込み）では、送った処方の印は「変わった」に出るが、受理した中途データの削除は送れない
    /// （削除の後に送り直せず、レセコンの中途データだけが消えるため。#433）。#447 で処方が範囲に入り、上の試験から外した期待を、版6の書き出しの場面へ移した
    /// （tenant-export.md 15.9 の (ii)）。模擬の相手は呼ばれない。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Req", "#447-1")]
    [Trait("Hazard", "HZ-306")]
    public async Task BillingLink_Import_OldFormatWithoutPrescriptionsCannotDeleteAcceptedMedicalData()
    {
        var l = await SeedLedgerAsync(finalOwner: ZeroOwner, settle: false); // 版6の形に直す（会計済みの遷移は版8から）
        var folder = await ExportOkAsync(l.S.Tenant);
        TenantExport.Issue345FormatVersionTests.MakeVersion6(folder);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var clerk = await RestoreClerkAsync(target, l);
        var tenant = l.S.Tenant.Id;

        var acceptedState = await GetBillingOkAsync(clerk, l.Accepted.EncounterId);
        Assert.Contains("prescriptions", acceptedState["state"]!["changedAfterSubmission"]!["parts"]!.AsArray().Select(x => (string?)x));
        await AssertStatusAsync(await DeleteMdAsync(clerk, l.MdGeneration2, l.Accepted.PatientId, l.Accepted.EncounterId), HttpStatusCode.Conflict, "no-prescriptions-to-resend");
        Assert.Equal("accepted", Status((await GetBillingOkAsync(clerk, l.Accepted.EncounterId))["state"]!));
        Assert.Equal(0, ReceivedIn(target, tenant));
    }

    /// <summary>
    /// 元の環境で処方を送り、削除まで終えた（deleted）中途データを、処方を含まない版6の書き出しで取り込むと、取り込み先でも送り直しが要る（resendRequired = true）
    /// ままで、「レセコンで直した」は今のまま 409 resend-required（prescriptions.md 15.8 の4・5。#540）。取り込み先では今の処方が0件に見えるが、
    /// 送った処方の版が「取消した処方の版」と分からないので、「送り直すものなし」にしない（HZ-306。臨床安全レビューの M3 の「わざと壊す確かめ」の5つ目を拾う試験）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "#540")]
    [Trait("Hazard", "HZ-306")]
    public async Task HZ306_Import_OldFormatDeletedMedicalDataStillNeedsAResendAndFixedAtReceiptIsRefused()
    {
        var l = await SeedLedgerAsync(finalOwner: ZeroOwner, settle: false); // 版6の形に直す（会計済みの遷移は版8から）
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(l.Accepted, l.MdGeneration2)).StatusCode); // 生きている処方があるので、元の環境で削除できる
        var source = await ScreenMdStateAsync(l.S.Clerk, l.Accepted.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(source));
        Assert.True((bool)source["resendRequired"]!);

        var folder = await ExportOkAsync(l.S.Tenant);
        TenantExport.Issue345FormatVersionTests.MakeVersion6(folder);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var clerk = await RestoreClerkAsync(target, l);

        var imported = await ScreenMdStateAsync(clerk, l.Accepted.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(imported));
        Assert.True((bool)imported["resendRequired"]!); // 今の処方が0件に見えても、送り直しが要る
        await AssertStatusAsync(await ResolveAsync(clerk, l.Accepted.EncounterId, l.Accepted.PatientId, "fixed_at_receipt", l.MdGeneration2), HttpStatusCode.Conflict, "resend-required");
        Assert.Equal(0, ReceivedIn(target, l.S.Tenant.Id));
    }

    /// <summary>
    /// 病名だけを送った世代（処方の明細0件）を、病名が範囲の外の版8の書き出しで取り込んだ先（送った病名の明細の版が Orders に見えない）では、今のまま
    /// 「送り直すものなし」にならない（#470、diseases.md 15.7 の3 の「#433 の守りは残る」、15.12 の DZ-42 の (d)、HZ-156 の (b)）。
    /// 受理した世代の削除は 409 no-prescriptions-to-resend、元の環境で削除まで終えた世代は resendRequired = true のままで、「レセコンで直した」は 409 resend-required。
    /// 取り込み先では今の処方も病名も0件に見えるが、送った病名の版が「取消した病名の版」と分からないので、レセコンから正しい病名を消して送り直しも求めない形にしない。
    /// 上の2つの試験（版6）は処方の明細が残る場面なので、「送り直すものなし」の病名の条件を「今の病名が0なら許す」に変える誤りを拾えない。それを拾うための試験
    /// （15.12 の「わざと壊す確かめ」の6つ目）。#767 の実装前の確かめ（臨床安全）の3 で足した。今の main でも通り、#470 の実装の後も通り続けるべき試験なので Pending にしない。
    /// 病名は未コード化にする（試験の病名のマスタは書き出しで止まるため）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-156")]
    [Trait("Hazard", "HZ-306")]
    public async Task DZ42d_REQ406_14_Import_OldFormatWithoutDiseasesKeepsADiseaseOnlyGenerationUndeletableAndStillNeedingAResend()
    {
        var s = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var (_, admin1) = await AdminOfAsync(s);
        var (_, admin2) = await LoginStaffAsync(s.Tenant, "test-user-22", "架空 管理者二", Role.Admin);
        // 受理のままの世代と、元の環境で削除まで終えた世代（今の病名があるので、元の環境では削除できる）。どちらも病名だけを送る
        var kept = await Ready431Async(setup: s, person: 1, prescriptions: _ => [], beforeFinalize: AddUncodedDiseaseAsync);
        var keptMd = await SendMdIdAsync(kept, "accepted", "accepted_with_warning");
        var deleted = await Ready431Async(setup: s, person: 2, prescriptions: _ => [], beforeFinalize: AddUncodedDiseaseAsync);
        var deletedMd = await SendMdIdAsync(deleted, "accepted", "accepted_with_warning");
        Assert.Equal(0, (await CurrentPrescriptionVersionsAsync(kept.EncounterId)).Count + (await CurrentPrescriptionVersionsAsync(deleted.EncounterId)).Count);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(deleted, deletedMd)).StatusCode);
        var source = await ScreenMdStateAsync(s.Clerk, deleted.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(source));
        Assert.True((bool)source["resendRequired"]!);

        var folder = await ExportOkAsync(s.Tenant);
        WithoutDiseaseCancellations(folder);
        TenantExport.Issue345FormatVersionTests.MakeVersion8(folder);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var clerk = await RestoreClerkAsync(target, s, admin1, admin2);

        // 受理した世代：送った病名が見えないので印は「変わった」に出るが、削除は送れない（送り直すものがなく、レセコンの中途データだけが消えるため）
        var keptState = await GetBillingOkAsync(clerk, kept.EncounterId);
        Assert.Contains("diseases", keptState["state"]!["changedAfterSubmission"]!["parts"]!.AsArray().Select(x => (string?)x));
        await AssertStatusAsync(await DeleteMdAsync(clerk, keptMd, kept.PatientId, kept.EncounterId), HttpStatusCode.Conflict, "no-prescriptions-to-resend");
        Assert.Equal("accepted", Status((await GetBillingOkAsync(clerk, kept.EncounterId))["state"]!));

        // 削除まで終えた世代：送り直しが要るままで、「レセコンで直した」で閉じられない
        var imported = await ScreenMdStateAsync(clerk, deleted.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(imported));
        Assert.True((bool)imported["resendRequired"]!);
        await AssertStatusAsync(await ResolveAsync(clerk, deleted.EncounterId, deleted.PatientId, "fixed_at_receipt", deletedMd), HttpStatusCode.Conflict, "resend-required");
        Assert.Equal(0, ReceivedIn(target, s.Tenant.Id));
    }

    /// <summary>
    /// 病名の取消のファイル（#470。取消を含む形の版から書き出される orders/disease_cancellation.ndjson）があれば、ファイルと目録の行を除く
    /// （版8を名乗りながら取消のファイルを持つ書き出しは、知らない項目の種類として拒まれる。diseases.md 15.9。今の MakeVersion… の連なりは取消のファイルを知らない）。
    /// </summary>
    private static void WithoutDiseaseCancellations(string folder)
    {
        const string file = "orders/disease_cancellation.ndjson";
        if (!File.Exists(Path.Combine(folder, file))) return;
        File.Delete(Path.Combine(folder, file));
        RewriteManifest(folder, m =>
        {
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => (string?)f!["path"] == file).ToList())
                files.Remove(entry);
        });
    }

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    public async Task BillingLink_Import_LinkedEncounterCannotBeLinkedAgainAndTheSameKeysCannotBeSentAgainInTarget()
    {
        var l = await SeedLedgerAsync(finalOwner: ZeroOwner);
        var folder = await ExportOkAsync(l.S.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var t = l.S.Tenant.Id;

        // 取り込んだ行に、元と同じ一意の索引が効く（管理用の接続で、取り込んだ行を写した2つ目の行を入れて確かめる）
        async Task<string?> RefusedAsync(string table, string where, string set, params (string Name, object Value)[] p)
        {
            try
            {
                await ExecOnAsync(target.Database, $"""
                    CREATE TEMP TABLE qa433_copy AS SELECT * FROM {table} WHERE {where};
                    UPDATE pg_temp.qa433_copy SET {set};
                    INSERT INTO {table} SELECT * FROM pg_temp.qa433_copy;
                    """, p);
                return null;
            }
            catch (PostgresException ex)
            {
                return ex.ConstraintName;
            }
        }

        var accepted = Guid.Parse(l.Accepted.EncounterId);
        var other = Guid.Parse(l.Unsent.EncounterId);
        // 結び付けた受付を、別のレセコンの受付に結び付けられない（zero・receipt_system の両方）
        Assert.Equal("ux_visit_link_encounter", await RefusedAsync("billing_link.visit_link", "tenant_id = @t AND encounter_id = @e", "id = gen_random_uuid(), external_visit_ref = 'RVOTHER1'", ("t", t), ("e", accepted)));
        Assert.Equal("ux_visit_link_encounter", await RefusedAsync("billing_link.visit_link", "tenant_id = @t AND encounter_id = @e", "id = gen_random_uuid(), external_visit_ref = 'RVOTHER2'",
            ("t", t), ("e", Guid.Parse(l.ReceiptLinkedOnly.EncounterId))));
        // 同じレセコンの受付を、別の ZERO の受付に結び付けられない
        Assert.Equal("ux_visit_link_receipt_visit", await RefusedAsync("billing_link.visit_link", "tenant_id = @t AND encounter_id = @e", "id = gen_random_uuid(), encounter_id = @o", ("t", t), ("e", accepted), ("o", other)));
        // 同じ患者・日・診療科の来院を、別の受付から送れない（来院の鍵）
        Assert.StartsWith("ux_submission_visit_", await RefusedAsync("billing_link.submission", "tenant_id = @t AND encounter_id = @e AND kind = 'visit_registration'",
            "id = gen_random_uuid(), encounter_id = @o, idempotency_key = gen_random_uuid()", ("t", t), ("e", accepted), ("o", other)) ?? "", StringComparison.Ordinal);
        // 中途データの同じ世代をもう一度送れない（世代の一意と中途データの鍵）
        Assert.NotNull(await RefusedAsync("billing_link.submission", "tenant_id = @t AND id = @s", "id = gen_random_uuid(), idempotency_key = gen_random_uuid()", ("t", t), ("s", Guid.Parse(l.MdGeneration2))));
        Assert.Equal("ux_submission_medical_data_key", await RefusedAsync("billing_link.submission", "tenant_id = @t AND id = @s",
            "id = gen_random_uuid(), idempotency_key = gen_random_uuid(), encounter_id = @o", ("t", t), ("s", Guid.Parse(l.MdGeneration1)), ("o", other)));

        // 医師の対応の付け替えは、同じ職員の前の行だけを指し、1つの行は1回だけ置き換えられる（14.7。移行 MappingReplacesSameOwner）
        const string Latest = "tenant_id = @t AND id NOT IN (SELECT replaces_link_id FROM billing_link.physician_link WHERE tenant_id = @t AND replaces_link_id IS NOT NULL) AND replaces_link_id IS NOT NULL";
        Assert.Equal("fk_physician_link_replaces_same_staff", await RefusedAsync("billing_link.physician_link", Latest,
            "replaces_link_id = id, id = gen_random_uuid(), staff_id = @o", ("t", t), ("o", l.Admin1.StaffId)));
        Assert.Equal("ux_physician_link_replaced_once", await RefusedAsync("billing_link.physician_link", Latest, "id = gen_random_uuid()", ("t", t)));

        // 世代・削除・取消の送信と、その結果がそろって移っている（12.4 の判定が使う行）
        Assert.Equal(
            await TextsAsync(Root.Database, "SELECT kind || '/' || generation || '/' || coalesce(previous_generation::text, '-') FROM billing_link.submission WHERE tenant_id = @t ORDER BY 1", ("t", t)),
            await TextsAsync(target.Database, "SELECT kind || '/' || generation || '/' || coalesce(previous_generation::text, '-') FROM billing_link.submission WHERE tenant_id = @t ORDER BY 1", ("t", t)));
    }

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    public async Task BillingLink_Import_ReceiptSystemOwnerIsKept()
    {
        var l = await SeedLedgerAsync(finalOwner: ReceiptSystemOwner);
        var folder = await ExportOkAsync(l.S.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var clerk = await RestoreClerkAsync(target, l);

        // 既定の zero に戻らない：取り込み先で、送っていない受付から来院を送ろうとすると receipt_system の 409（ADR-0035 決定2）
        await AssertStatusAsync(await SubmitAsync(clerk, l.Unsent.EncounterId, l.Unsent.PatientId), HttpStatusCode.Conflict, "visit-registration-not-used");
        Assert.Equal(0, ReceivedIn(target, l.S.Tenant.Id));
    }

    // ======================= M2.5 の形の送信の行（受入条件3、14.9 の3） =======================

    /// <summary>
    /// 送信の行を M2.5 の形にする（来院：受付時刻・医師の対応・診療科の対応・持ち主が NULL。中途データ：記録の変化の数が NULL）。所有者の接続で NOT VALID の CHECK を
    /// 一度外し、同じ定義（NOT VALID）で付け直す（Issue427LinkApiTests.MakeSubmissionsLegacyShapedAsync と同じ作り方。BL-1・BL-5 より前の DB の形）。
    /// </summary>
    private Task MakeLegacyAsync(Guid tenant, Guid visitSubmission, Guid medicalDataSubmission) =>
        ExecAdminAsync($"""
            DO $$
            DECLARE d text;
            BEGIN
              SELECT pg_get_constraintdef(oid) INTO d FROM pg_constraint WHERE conrelid = 'billing_link.submission'::regclass AND conname = 'ck_submission_new_visit_registration_required';
              ALTER TABLE billing_link.submission DROP CONSTRAINT ck_submission_new_visit_registration_required;
              UPDATE billing_link.submission SET visit_time = NULL, physician_link_id = NULL, department_link_id = NULL, department_id = NULL, owner = NULL, physician_code = NULL
               WHERE tenant_id = '{tenant:D}' AND id = '{visitSubmission:D}';
              UPDATE billing_link.submission SET record_change_count = NULL WHERE tenant_id = '{tenant:D}' AND id = '{medicalDataSubmission:D}';
              EXECUTE 'ALTER TABLE billing_link.submission ADD CONSTRAINT ck_submission_new_visit_registration_required ' || d;
            END $$;
            """);

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    public async Task BillingLink_Export_RefusesATenantWithALegacySubmissionAndWritesNothing()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1);
        var md = await SendMdIdAsync(r);
        await MakeLegacyAsync(s.Tenant.Id, await SubmissionOfAsync(r.EncounterId, "visit_registration"), Guid.Parse(md));
        var parent = NewDirectory().FullName;
        var destination = Path.Combine(parent, "out");
        var audits = await ScalarAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE action = 'tenant_export'");

        var (exit, output) = await TenantExportTestBase.RunAsync(Root.Database, "", "--export-tenant", s.Tenant.Code, destination);

        Assert.NotEqual(0, exit);
        Assert.Contains("billing_link.legacy_submission_present", output, StringComparison.Ordinal);
        Assert.Contains("2 件", output, StringComparison.Ordinal); // 来院の行と中途データの行の両方を数える
        Assert.DoesNotContain(r.PatientId, output, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(parent)); // 書き出し先も一時フォルダも残さない
        Assert.Equal(audits, await ScalarAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE action = 'tenant_export'"));
    }

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    public async Task BillingLink_Import_RejectsALegacySubmissionRowAndImportsNothing()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1);
        var folder = await ExportOkAsync(s.Tenant);
        var target = await NewTargetAsync();
        var tampered = Clone(folder);
        Rewrite(tampered, "billing_link/submission.ndjson", rows =>
        {
            foreach (var row in rows.Where(x => (string?)x["kind"] == "visit_registration")) row["physicianLinkId"] = null;
            return rows;
        });

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.NotEqual(0, exit);
        Assert.Contains("billing_link.legacy_submission_present", output, StringComparison.Ordinal);
        Assert.Empty(await TextsAsync(target.Database, "SELECT id::text FROM tenancy.tenant"));
        Assert.Equal(0, await LedgerRowsAsync(target.Database));
    }

    // ======================= 細工した書き出しを拒む（14.9 の4） =======================

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-107")]
    public async Task BillingLink_Import_RefusesTamperedLedgersAndWritesNothing()
    {
        var l = await SeedLedgerAsync(finalOwner: ZeroOwner);
        var folder = await ExportOkAsync(l.S.Tenant);

        string Visit(Ready431 r) => RowsOf(folder, "billing_link/submission.ndjson").Single(x => (string?)x["encounterId"] == r.EncounterId && (string?)x["kind"] == "visit_registration")["id"]!.ToString();
        string FirstAttempt(string submission) => RowsOf(folder, "billing_link/submission_attempt.ndjson").Single(x => (string?)x["submissionId"] == submission && (long)x["attemptNumber"]! == 1)["id"]!.ToString();
        const string Submissions = "billing_link/submission.ndjson";
        const string VisitLinks = "billing_link/visit_link.ndjson";
        var physician = l.S.PhysicianStaff.StaffId.ToString();
        var cases = new (string Name, string File, Func<List<JsonObject>, List<JsonObject>> Edit, string Rule)[]
        {
            ("(r) 送信の患者を同じ医療機関の別の患者にした", Submissions, rows => Each(rows, x => (string?)x["id"] == Visit(l.Accepted), x => x["patientId"] = l.Rejected.PatientId), "billing_link.encounter_mismatch"),
            ("(s) zero の結び付けの試行を別の受付の送信の試行にした", VisitLinks, rows => Each(rows, x => (string?)x["encounterId"] == l.LinkedOnly.EncounterId, x => x["sourceAttemptId"] = FirstAttempt(Visit(l.Unknown))), "billing_link.visit_link_source_mismatch"),
            ("(s2) zero の結び付けの診療日を別の日にした", VisitLinks, rows => Each(rows, x => (string?)x["encounterId"] == l.LinkedOnly.EncounterId, x => x["serviceDate"] = D(l.Today.AddDays(-1))), "billing_link.encounter_mismatch"),
            ("(s2) receipt_system の結び付けの診療日と識別子を別の日のものにした", VisitLinks, rows => Each(rows, x => (string?)x["encounterId"] == l.ReceiptLinkedOnly.EncounterId, x =>
            {
                x["serviceDate"] = D(l.Today.AddDays(-1));
                x["externalVisitRef"] = "RVYESTERDAY";
            }), "billing_link.encounter_mismatch"),
            ("(s3) receipt_system の結び付けの診療科の符号を別の診療科の対応の符号にした", VisitLinks, rows => Each(rows, x => (string?)x["encounterId"] == l.ReceiptLinkedOnly.EncounterId, x => x["receiptDepartmentCode"] = "08"), "billing_link.visit_link_department_mismatch"),
            ("(t) 受理の結果があるのに結び付けの行を消した", VisitLinks, rows => [.. rows.Where(x => (string?)x["encounterId"] != l.LinkedOnly.EncounterId)], "billing_link.visit_link_missing"),
            ("(u) 医師の対応の付け替え元を書き出しにない行にした", "billing_link/physician_link.ndjson", rows => Each(rows, x => x["replacesLinkId"] is not null, x => x["replacesLinkId"] = Guid.NewGuid().ToString()), "billing_link.link_chain_broken"),
            ("(v) 医師の対応の鎖の根を同じ職員に2つ作った", "billing_link/physician_link.ndjson", rows => Each(rows, x => x["replacesLinkId"] is not null, x =>
            {
                x["replacesLinkId"] = null;
                x["reason"] = null;
            }), "billing_link.link_chain_broken"),
            ("(w) 遷移の sourceId を書き出しにない UUID にした", "reception/encounter_status_change.ndjson", rows => Each(rows, x => (string?)x["encounterId"] == l.Accepted.EncounterId && (string?)x["cause"] == "billing_submitted", x => x["sourceId"] = Guid.NewGuid().ToString()), "billing_link.status_source_mismatch"),
            ("(w) 遷移の sourceId を別の受付の送信にした", "reception/encounter_status_change.ndjson", rows => Each(rows, x => (string?)x["encounterId"] == l.Accepted.EncounterId && (string?)x["cause"] == "billing_submitted", x => x["sourceId"] = Visit(l.Unknown)), "billing_link.status_source_mismatch"),
            ("(w) 遷移 billing_submitted の changedBy を billing.operate を持たない医師にした", "reception/encounter_status_change.ndjson", rows => Each(rows, x => (string?)x["encounterId"] == l.Accepted.EncounterId && (string?)x["cause"] == "billing_submitted", x => x["changedBy"] = physician), "billing_link.status_changed_by_mismatch"),
            ("(w) 来院の送信のある受付の遷移を消した", "reception/encounter_status_change.ndjson", rows => [.. rows.Where(x => !((string?)x["encounterId"] == l.LinkedOnly.EncounterId && (string?)x["cause"] == "billing_submitted"))], "billing_link.status_transition_missing"),
            ("(x) 設定の変更に知らないキーの行を足した", "billing_link/setting_change.ndjson", rows =>
            {
                var added = rows[0].DeepClone().AsObject();
                added["id"] = Guid.NewGuid().ToString();
                added["key"] = "billing_link.unknown_key";
                added["revision"] = 1;
                added["oldValue"] = null;
                return [.. rows, added];
            }, "value.unknown_setting_key"),
            ("(x) 設定の値を読めない文字列にした", "billing_link/setting_change.ndjson", rows => Each(rows, x => (long)x["revision"]! == 1, x => x["value"] = "\"other_owner\""), "value.invalid"),
            ("(x) 設定の revision を欠けさせた", "billing_link/setting_change.ndjson", rows => [.. rows.Where(x => (long)x["revision"]! != 2)], "billing_link.setting_revision_broken"),
            ("(y) 「直した」の記録の seq を範囲の外にした", "billing_link/manual_resolution.ndjson", rows => Each(rows, _ => true, x => x["seq"] = 1L << 53), "value.out_of_range"),
            ("(z) 送信の職員を、その時点で billing.operate を持たない職員にした", Submissions, rows => Each(rows, x => (string?)x["id"] == Visit(l.Accepted), x => x["requestedBy"] = physician), "role.not_held_at_time"),
            ("試行の番号を欠けさせた", "billing_link/submission_attempt.ndjson", rows => Each(rows, x => (string?)x["submissionId"] == Visit(l.Unknown), x => x["attemptNumber"] = (long)x["attemptNumber"]! + 1), "billing_link.attempt_sequence_broken"),
            ("照合の実行の件数を行の数と違えた", "billing_link/reconciliation_run.ndjson", rows => Each(rows, x => (long)x["itemCount"]! > 0, x => x["itemCount"] = (long)x["itemCount"]! + 1), "billing_link.reconciliation_count_mismatch"),
            ("患者の対応を同じ患者に2行にした", "billing_link/patient_link.ndjson", rows =>
            {
                var added = rows[0].DeepClone().AsObject();
                added["id"] = Guid.NewGuid().ToString();
                added["externalPatientNumber"] = "ZQDUP01";
                return [.. rows, added];
            }, "billing_link.patient_link_duplicate"),
        };

        // 取り込みの段（トランザクションの中）で拒むと、医療機関の行も残らない（#1634）。場合ごとに新しい取り込み先を使い、ほかの場合の影響を受けない形で見る
        foreach (var (name, file, edit, rule) in cases)
        {
            var target = await NewTargetAsync();
            var tampered = Clone(folder);
            Rewrite(tampered, file, edit);

            var (exit, output) = await ImportAsync(target, tampered);

            Assert.True(exit != 0, $"{name}：拒まれなかった");
            Assert.True(output.Contains(rule, StringComparison.Ordinal), $"{name}：規則 {rule} で拒まれなかった（出力：{output}）");
            Assert.True((await TextsAsync(target.Database, "SELECT id::text FROM tenancy.tenant")).Count == 0, $"{name}：医療機関の行が残った");
            Assert.True(await LedgerRowsAsync(target.Database) == 0, $"{name}：会計連携の行が残った");
            Assert.True((await TextsAsync(target.Database, "SELECT id::text FROM patients.patient")).Count == 0, $"{name}：患者の行が残った");
            Assert.True(!output.Contains(l.Accepted.PatientId, StringComparison.Ordinal) && !output.Contains("ZQ7731X", StringComparison.Ordinal), $"{name}：出力に値が出た");
        }
    }

    private static List<JsonObject> Each(List<JsonObject> rows, Func<JsonObject, bool> when, Action<JsonObject> edit)
    {
        var hit = rows.Where(when).ToList();
        Assert.NotEmpty(hit); // 細工の対象がない（場面の作り方の誤り）
        foreach (var row in hit) edit(row);
        return rows;
    }

    // ======================= 古い版（14.6、14.9 の5） =======================

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-307")]
    public async Task BillingLink_Import_OldFormatWithBillingSubmittedReportsTheEncounters()
    {
        var l = await SeedLedgerAsync(finalOwner: ZeroOwner);
        var old = Clone(await ExportOkAsync(l.S.Tenant));
        Issue345FormatVersionTests.MakeVersion3(old);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit == 0, output);
        Assert.Equal(0, await LedgerRowsAsync(target.Database));
        var expected = await TextsAsync(Root.Database, "SELECT DISTINCT encounter_id::text FROM reception.encounter_status_change WHERE tenant_id = @t AND cause = 'billing_submitted'", ("t", l.S.Tenant.Id));
        Assert.NotEmpty(expected);
        foreach (var encounter in expected)
            Assert.Contains($"{encounter} が規則 billing_link.submitted_without_ledger", output, StringComparison.Ordinal);
        Assert.DoesNotContain(l.Accepted.PatientId, output, StringComparison.Ordinal); // 受付のIDと規則の符号だけ
    }

    // ======================= 分離（14.9 の6） =======================

    [Fact]
    [Trait("Req", "REQ-501-4")]
    [Trait("Hazard", "HZ-306")]
    public async Task BillingLink_Export_ContainsNoLedgerRowOfOtherTenantAndImportDoesNotTouchOtherTenants()
    {
        var a = await SeedLedgerAsync("kakuu-01", "架空第一クリニック", 0, ZeroOwner);
        var b = await SeedLedgerAsync("kakuu-02", "架空第二クリニック", 20, ZeroOwner);

        var folderA = await ExportOkAsync(a.S.Tenant);
        var raw = string.Concat(BillingLinkExportCatalog.Keys.Keys.Select(p => File.ReadAllText(Path.Combine(folderA, p))));
        var otherIds = new List<string>();
        foreach (var (table, file, _, _) in BillingLinkExportCatalog.Tables.Where(x => x.File.Length > 0))
        {
            var key = table.EndsWith("_attempt_result", StringComparison.Ordinal) ? "attempt_id"
                : table.Contains("drug_item", StringComparison.Ordinal) || table.Contains("disease_item", StringComparison.Ordinal) // 明細の表は id の列を持たない（#467 で病名を足した）
                  || table.Contains("lab_item", StringComparison.Ordinal) || table.Contains("nutrition_item", StringComparison.Ordinal) // #543 の検査・栄養指導の明細も
                  || table.EndsWith("auto_resend_stop", StringComparison.Ordinal) ? "submission_id"
                : table.EndsWith("auto_send_outcome", StringComparison.Ordinal) ? "request_id" // 版5の2つの表は id の列を持たない（#434）
                : table.EndsWith("settlement_invoice", StringComparison.Ordinal) ? "inquiry_id"
                : table.EndsWith("settlement_confirmed_invoice", StringComparison.Ordinal) ? "confirmation_id" // 版8の伝票の2つの表は id の列を持たない（#542）
                : table.EndsWith("insurance_combination_member", StringComparison.Ordinal) || table.EndsWith("insurance_combination_link_removal", StringComparison.Ordinal)
                  ? "link_id" : "id"; // 組合せ番号の対応の中身と外した記録は id の列を持たない（#612）
            otherIds.AddRange(await TextsAsync(Root.Database, $"SELECT {key}::text FROM {table} WHERE tenant_id = @t", ("t", b.S.Tenant.Id)));
        }

        Assert.NotEmpty(otherIds);
        foreach (var id in otherIds.Distinct()) Assert.DoesNotContain(id, raw, StringComparison.Ordinal);

        // B を入れた取り込み先に A を取り込んでも、B の台帳は変わらない（一意の索引は医療機関ごと）
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(b.S.Tenant));
        var beforeB = await LedgerSnapshotAsync(target.Database, b.S.Tenant.Id);
        await ImportOkAsync(target, folderA);
        var afterB = await LedgerSnapshotAsync(target.Database, b.S.Tenant.Id);
        foreach (var (table, rows) in beforeB) Assert.True(rows.SequenceEqual(afterB[table]), $"A の取り込みで B の {table} が変わった");
        Assert.Equal(await LedgerSnapshotAsync(Root.Database, a.S.Tenant.Id), await LedgerSnapshotAsync(target.Database, a.S.Tenant.Id));
    }

    // ======================= API で作れない符号を足す（通常の書き込みと同じ形の行） =======================

    /// <summary>
    /// 保険の組合せ番号の対応の3表（#612 で会計連携の範囲に入った。tenant-export.md 19節）に行を置く：受理した受付の患者（レセコンの患者番号の対応あり）に、
    /// 主保険と公費を記録し、対応・付け替え・外した対応を通常の API で作る。番号は架空の値（都道府県の桁が 00）。
    /// </summary>
    private static async Task AddInsuranceCombinationsAsync(Ledger l)
    {
        var clerk = l.S.Clerk;
        var pid = l.Accepted.PatientId;
        async Task<JsonNode> PostOkAsync(string path, JsonObject body)
        {
            using var response = await clerk.PostAsync(path, body);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{path}：{(int)response.StatusCode} {text}");
            return JsonNode.Parse(text)!;
        }

        async Task<(string Insurance, string Version)> RecordAsync(JsonObject content)
        {
            content["patientId"] = pid;
            content["requestId"] = Guid.NewGuid().ToString();
            var j = await PostOkAsync($"/api/patients/{pid}/insurances", content);
            return ((string)j["insuranceId"]!, (string)j["version"]!["versionId"]!);
        }

        var medical = await RecordAsync(new JsonObject
        {
            ["kind"] = "medical", ["insurerNumber"] = "06000126", ["insuredSymbol"] = "カクウ４", ["insuredNumber"] = "4301", ["insuredBranch"] = null,
            ["insuredRelationship"] = "dependent", ["validFrom"] = null, ["validTo"] = null,
        });
        var other = await RecordAsync(new JsonObject
        {
            ["kind"] = "medical", ["insurerNumber"] = "06000134", ["insuredSymbol"] = null, ["insuredNumber"] = "4302", ["insuredBranch"] = null,
            ["insuredRelationship"] = "insured", ["validFrom"] = null, ["validTo"] = null,
        });
        var publicExpense = await RecordAsync(new JsonObject { ["kind"] = "public_expense", ["payerNumber"] = "54000046", ["recipientNumber"] = null, ["validFrom"] = null, ["validTo"] = null });

        JsonObject Link(string number, params (int Position, (string Insurance, string Version) Member)[] members) => new()
        {
            ["patientId"] = pid, ["combinationNumber"] = number,
            ["members"] = new JsonArray(members.Select(m => (JsonNode)new JsonObject { ["position"] = m.Position, ["insuranceId"] = m.Member.Insurance, ["insuranceVersionId"] = m.Member.Version }).ToArray()),
        };

        _ = await PostOkAsync($"/api/patients/{pid}/insurance-combination-links", Link("6401", (0, medical)));
        _ = await PostOkAsync($"/api/patients/{pid}/insurance-combination-links", Link("6401", (0, medical), (1, publicExpense))); // 付け替え
        var removed = (string)(await PostOkAsync($"/api/patients/{pid}/insurance-combination-links", Link("6402", (0, other))))["linkId"]!;
        _ = await PostOkAsync($"/api/patients/{pid}/insurance-combination-links/{removed}/removal", new JsonObject { ["patientId"] = pid, ["reason"] = "架空の理由：付け違い" });
    }

    /// <summary>
    /// 通常の API で作るには場面が大きくなりすぎる符号を、既存の行から写した行で足す（管理用の接続）。足すのは、取り込みの確かめを通る形だけ：
    /// 試行は送信ごとの番号の続き、zero の来院の「受理・一致」は結び付けのある受付だけ、照合の実行は行の数と seq をそろえる。
    /// </summary>
    private async Task TopUpCodesAsync(Ledger l)
    {
        var t = l.S.Tenant.Id;
        static Guid Sub(string id) => Guid.Parse(id);
        var visitOfUnknown = await SubmissionOfAsync(l.Unknown.EncounterId, "visit_registration");
        var visitOfAccepted = await SubmissionOfAsync(l.Accepted.EncounterId, "visit_registration");
        var acceptedRef = await VisitRefOfAsync(l.Accepted);
        var deletion = await SubmissionOfAsync(l.Accepted.EncounterId, "medical_data_deletion");
        var cancellation = await SubmissionOfAsync(l.Cancelled.EncounterId, "visit_cancellation");

        // 来院（結び付けのない不明の送信）：拒否・認証・他端末・届かず・不明の各原因・照会の相違（4項目）と見つからず
        await AddAttemptsAsync(t, visitOfUnknown, "visit_registration",
        [
            ("send", "rejected", null, null, "90", null, null, null), ("send", "auth_failure", null, null, null, null, null, null),
            ("send", "other_terminal_in_use", null, null, null, null, null, null), ("send", "not_delivered", null, null, null, null, null, null),
            ("send", "unknown", null, null, null, "duplicate_suspected", null, null), ("send", "unknown", null, null, null, "adapter_fault", null, null),
            ("send", "unknown", null, null, null, "malformed_response", null, null), ("send", "unknown", null, null, null, "transport", null, null),
            ("inquire", "unknown", null, null, null, "ambiguous_match", null, null), ("inquire", "unknown", null, null, null, "encounter_already_linked", null, null),
            ("send", "unknown", null, null, "W01", "unrecognized_warning", null, null),
            ("inquire", "found_different", "RVDIFF01", null, null, null, AllDifferentItems, null),
            ("inquire", "not_found", null, null, null, null, null, null),
        ]);

        // 来院（結び付けのある受理の送信）：警告つきの受理と一致の照会（同じレセコンの受付）
        await AddAttemptsAsync(t, visitOfAccepted, "visit_registration",
        [
            ("send", "accepted_with_warning", acceptedRef, null, "W01", null, null, null), ("inquire", "found", acceptedRef, null, null, null, null, null),
        ]);

        // 中途データ：一部だけ（薬・病名）と照会の3つ
        await AddAttemptsAsync(t, Sub(l.MdGeneration2), "medical_data",
        [
            ("send", "partial", null, "MD-PARTIAL-1", null, null, null, PartialDrugs), ("send", "partial", null, "MD-PARTIAL-2", null, null, null, PartialDiseases),
            ("inquire", "found", null, "MD-FOUND-1", null, null, null, null), ("inquire", "found_different", null, "MD-DIFF-1", null, null, AllDifferentItems, null),
            ("inquire", "not_found", null, null, null, null, null, null),
        ]);

        // 削除と取消：照会（まだある）
        await AddAttemptsAsync(t, deletion, "medical_data_deletion", [("inquire", "still_present", null, null, null, null, null, null)]);
        await AddAttemptsAsync(t, cancellation, "visit_cancellation", [("inquire", "still_present", null, null, null, null, null, null)]);

        // 印の結果（receipt_system の中途データの印を写す）
        foreach (var (outcome, code) in new[] { ("rejected", "90"), ("not_delivered", (string?)null), ("unknown", null) })
        {
            await CopyAsync("billing_link.awaiting_billing_mark", "tenant_id = @t AND outcome = 'marked'", "id = gen_random_uuid(), outcome = @o, error_code = @c", ("t", t), ("o", outcome), ("c", (object?)code ?? DBNull.Value));
        }

        // 明細：院内・外用（既存の明細の符号を書き換える）。#447 から、明細の処方の版の行の番号は、版の中身にある行でないと取り込みで拒まれる
        // （tenant-export.md 15.5 の (C)）ので、版にない行の番号（150）の明細を写して足す形をやめた（同じ送信の版と行の組は一意なので、写すと足せない）
        await ExecAdminAsync("""
            UPDATE billing_link.submission_drug_item SET dispensing = 'inside', route = 'external'
            WHERE tenant_id = @t AND submission_id = @s AND dose_mode = 'uniform'
              AND item_no = (SELECT min(item_no) FROM billing_link.submission_drug_item WHERE tenant_id = @t AND submission_id = @s AND dose_mode = 'uniform')
            """, ("t", t), ("s", Sub(l.MdGeneration2)));
        // 時点：寝る前（時点ごとの量の明細に足す）
        await CopyAsync("billing_link.submission_drug_item_timing", "tenant_id = @t AND submission_id = @s AND timing = 'morning'", "timing = 'bedtime', amount = 0.2500", ("t", t), ("s", Sub(l.MdGeneration2)));

        // 照合：取り込みの確かめに合わせ、1回の実行に全部の種類・理由・状態の行を置く（行の数と seq をそろえる）。照合できなかった実行（行は0）も足す
        var run = Guid.NewGuid();
        var states = new[] { "none", "sending", "accepted", "accepted_with_warning", "partial", "rejected", "auth_failure", "other_terminal_in_use", "not_delivered", "unknown", "found", "found_different", "not_found", "linked" };
        string[] reasons = ["patient_number", "department", "physician", "visit_time", "receipt_visit_missing", "zero_encounter_cancelled", "medical_data_missing", "medical_data_extra", "medical_data_left", "medical_data_unsettled", "medical_data_fixed_at_receipt", "medical_data_deletion_not_done"];
        var encounter = Guid.Parse(l.Accepted.EncounterId);
        var patient = Guid.Parse(l.Accepted.PatientId);
        var by = l.S.ClerkStaffId;
        var items = new List<string>();
        var seq = 0;
        foreach (var state in states)
            items.Add($"(gen_random_uuid(), @t, @run, {++seq}, 'match', @e, @p, NULL, NULL, 'RV{seq:D4}', '{state}', false, '{{}}', false, false, NULL, NULL, NULL, NULL, NULL)");
        items.Add($"(gen_random_uuid(), @t, @run, {++seq}, 'mismatch', @e, @p, NULL, NULL, 'RVMIS', 'accepted', true, '{{{string.Join(",", reasons)}}}', false, true, 'ZQ1', '01', 'D0001', '09:30', NULL)");
        items.Add($"(gen_random_uuid(), @t, @run, {++seq}, 'zero_only', @e, @p, NULL, NULL, NULL, 'none', false, '{{}}', false, false, NULL, NULL, NULL, NULL, NULL)");
        items.Add($"(gen_random_uuid(), @t, @run, {++seq}, 'receipt_only', NULL, NULL, NULL, NULL, 'RVONLY', NULL, false, '{{}}', true, false, 'ZQ2', '01', 'D0001', '10:15:30', @e)");
        await ExecAdminAsync($"""
            INSERT INTO billing_link.reconciliation_run (id, tenant_id, service_date, owner, outcome, unknown_cause, item_count, reconciled_by)
            VALUES (@run, @t, @d, 'zero', 'completed', NULL, {seq}, @by), (gen_random_uuid(), @t, @d, 'zero', 'could_not_reconcile', 'transport', 0, @by);
            INSERT INTO billing_link.reconciliation_item
              (id, tenant_id, run_id, seq, kind, encounter_id, patient_id, submission_id, visit_link_id, external_visit_ref, zero_visit_state, zero_encounter_cancelled,
               reasons, owner_split_sign, encounter_already_linked_unknown, receipt_patient_number, receipt_department_code, receipt_physician_code, receipt_visit_time,
               related_encounter_id)
            VALUES {string.Join(",\n", items)};
            """, ("run", run), ("t", t), ("d", l.Today), ("by", by), ("e", encounter), ("p", patient));

        // 形の版5の表（#434、billing-automation.md 15.3）：確定と同時の送信の仕事と終わり（submitted は中途データの世代1の鍵、blocked）、止まった送り直しの記録。
        // 取り込みが足す行が出ない形にする（送信のきっかけは既定の staff_operation のまま。「他端末使用中」で終わった最新の世代には止まった記録を置く）。
        await ExecAdminAsync("""
            INSERT INTO billing_link.auto_send_request (tenant_id, id, encounter_id, patient_id, service_date, owner, visit_idempotency_key, medical_data_idempotency_key)
            SELECT e.tenant_id, gen_random_uuid(), e.id, e.patient_id, e.service_date, 'zero', gen_random_uuid(),
                   coalesce((SELECT s.idempotency_key FROM billing_link.submission s WHERE s.tenant_id = e.tenant_id AND s.encounter_id = e.id AND s.kind = 'medical_data' AND s.generation = 1), gen_random_uuid())
            FROM reception.encounter e WHERE e.tenant_id = @t AND e.id IN (@submitted, @blocked);
            INSERT INTO billing_link.auto_send_outcome (tenant_id, request_id, outcome, blocked_code, blocked_kind)
            SELECT tenant_id, id, CASE WHEN encounter_id = @submitted THEN 'submitted' ELSE 'blocked' END,
                   CASE WHEN encounter_id = @submitted THEN NULL ELSE 'medical-data-not-convertible' END,
                   CASE WHEN encounter_id = @submitted THEN NULL ELSE 'medical_data' END
            FROM billing_link.auto_send_request WHERE tenant_id = @t;
            INSERT INTO billing_link.auto_resend_stop (tenant_id, submission_id, after_attempt_number, stop_code)
            SELECT s.tenant_id, s.id, a.attempt_number, 'attempt-key-reused'
            FROM billing_link.submission s
            JOIN LATERAL (SELECT attempt_number, id FROM billing_link.submission_attempt WHERE tenant_id = s.tenant_id AND submission_id = s.id ORDER BY attempt_number DESC LIMIT 1) a ON true
            JOIN billing_link.submission_attempt_result r ON r.tenant_id = s.tenant_id AND r.attempt_id = a.id AND r.outcome = 'other_terminal_in_use'
            WHERE s.tenant_id = @t AND s.generation = (SELECT max(generation) FROM billing_link.submission x WHERE x.tenant_id = s.tenant_id AND x.encounter_id = s.encounter_id AND x.kind = s.kind);
            INSERT INTO billing_link.auto_resend_stop (tenant_id, submission_id, after_attempt_number, stop_code)
            VALUES (@t, @md1, 1, 'attempt-key-reused') ON CONFLICT DO NOTHING;
            """, ("t", t), ("submitted", Guid.Parse(l.Accepted.EncounterId)), ("blocked", Guid.Parse(l.Unsent.EncounterId)), ("md1", Sub(l.MdGeneration1)));
    }

    private async Task<Guid> SubmissionOfAsync(string encounterId, string kind) =>
        (Guid)(await ScalarAdminAsync("SELECT id FROM billing_link.submission WHERE encounter_id = @e AND kind = @k ORDER BY generation DESC LIMIT 1", ("e", Guid.Parse(encounterId)), ("k", kind)))!;

    /// <summary>送信に、番号の続きの試行と結果を足す（試行の職員は最初の試行と同じ。時刻は DB の時計）。</summary>
    private async Task AddAttemptsAsync(Guid tenant, Guid submission, string kind,
        (string Mode, string Outcome, string? VisitRef, string? DataRef, string? Code, string? Cause, string[]? Different, string[]? Partial)[] attempts)
    {
        foreach (var a in attempts)
        {
            await ExecAdminAsync("""
                WITH n AS (SELECT max(attempt_number) + 1 AS number, (array_agg(started_by ORDER BY attempt_number))[1] AS by
                           FROM billing_link.submission_attempt WHERE tenant_id = @t AND submission_id = @s),
                     a AS (INSERT INTO billing_link.submission_attempt (id, tenant_id, submission_id, submission_kind, attempt_number, mode, attempt_key, started_by)
                           SELECT gen_random_uuid(), @t, @s, @k, n.number, @m, gen_random_uuid(), n.by FROM n RETURNING id)
                INSERT INTO billing_link.submission_attempt_result
                  (attempt_id, tenant_id, submission_kind, mode, outcome, external_visit_ref, external_data_ref, error_code, unknown_cause, different_items, partial_registered)
                SELECT a.id, @t, @k, @m, @o, @vr, @dr, @c, @u, @di, @pr FROM a
                """, ("t", tenant), ("s", submission), ("k", kind), ("m", a.Mode), ("o", a.Outcome), ("vr", (object?)a.VisitRef ?? DBNull.Value),
                ("dr", (object?)a.DataRef ?? DBNull.Value), ("c", (object?)a.Code ?? DBNull.Value), ("u", (object?)a.Cause ?? DBNull.Value),
                ("di", (object?)a.Different ?? DBNull.Value), ("pr", (object?)a.Partial ?? DBNull.Value));
        }
    }

    private Task CopyAsync(string table, string where, string set, params (string Name, object Value)[] parameters) =>
        ExecAdminAsync($"""
            CREATE TEMP TABLE qa433_copy AS SELECT * FROM {table} WHERE {where};
            UPDATE pg_temp.qa433_copy SET {set};
            INSERT INTO {table} SELECT * FROM pg_temp.qa433_copy;
            DROP TABLE pg_temp.qa433_copy;
            """, parameters);

    private new async Task ExecAdminAsync(string sql, params (string Name, object Value)[] parameters) => await ExecOnAsync(Root.Database, sql, parameters);

    private static async Task<int> ExecOnAsync(TestDatabase db, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(db.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return await command.ExecuteNonQueryAsync(Ct);
    }
}
