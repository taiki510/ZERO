using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 検査結果への対応の7表を、医療機関の書き出し・取り込みの範囲に入れる（#949、リスクA）受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた（実装前の受入テスト）。
/// 根拠：チケット #949 の受入条件、docs/specs/lab-result-followups.md 12節（取り込みで確かめること・入れる順）と 5節（表と制約）・6.6 の8・7.0（権限）、
/// docs/specs/tenant-export.md 5.4（版の決まり）・20.5（確かめの決まり）・20.8（失敗したときの出力）。
/// 実装の型は使わず、運用者の手順・HTTP の API・DB の表・書き出しのファイルだけを使う。架空のデータだけを使う。
///
/// 設計メモが決めていなくて推測した点（食い違えば、試験か設計メモのどちらかを直す。符号の合わせ込みは下の定数だけで済む）：
/// <list type="bullet">
/// <item>LX1 規則の符号。12節は「規則の符号は実装の PR で決める」とする。前からある決まりで決まるもの（reference.missing・reference.patient_mismatch・value.invalid・
///    value.duplicate・role.not_held_at_time・orders.time_out_of_order）はそのまま書き、対応に固有の構造の規則は、下の定数（<see cref="LinkMismatch"/> など）に仮の名前を1か所で置いた。
///    値の形の規則は、value.invalid・value.required・value.out_of_range のどれでもよい（「|」で並べた。Issue538 の NX1 と同じ形）。</item>
/// <item>LX2 2つの行の組み合わせで決まる規則（生きている完了が2つ、取り下げと生きている完了、同じ行への2つの誤記の印）は、どちらの行で報告するかを決めないので、ファイルだけを照らす。</item>
/// <item>LX3 訂正の印の確かめ（lab_followup_correction_ack）の職員の時点の操作は、12節では lab_result.respond だが、API（6.6 の4・8）は加えて record.history.read を求め、
///    医事職員を 403 にする（値を見ていない職種が「見た」と記録する偽の記録を作らせない。HZ-573）。チケットの受入条件「取り込みでも API と同じ確かめ」に従い、
///    医事職員の訂正の確かめは role.not_held_at_time で拒むと期待する。</item>
/// </list>
/// </summary>
public abstract class Issue949FollowUpExportTestBase : TenantExportTestBase
{
    // ---- 対応に固有の規則の符号（LX1。仮の名前。実装の PR で合わせ込んでよい） ----

    /// <summary>指示・確かめの報告（reportId）が、指す結び付け・指示の報告と違う。</summary>
    protected const string LinkMismatch = "orders.lab_followup_link_mismatch";

    /// <summary>根拠の確認が、指示の結び付けの確認でない。</summary>
    protected const string ReviewLinkMismatch = "orders.lab_followup_review_link_mismatch";

    protected const string RetractionOfRetraction = "orders.lab_followup_retraction_of_retraction";
    protected const string MultipleLiveCompletions = "orders.lab_followup_multiple_live_completions";
    protected const string WithdrawnWithLiveCompletion = "orders.lab_followup_withdrawn_with_live_completion";

    /// <summary>after_unlink = true の誤記の印なのに、指示の結び付けに取消の行がない。</summary>
    protected const string AfterUnlinkMismatch = "orders.lab_followup_after_unlink_mismatch";

    /// <summary>訂正・取り込めていない訂正の確かめが、取り消した結び付けの指示を指す。</summary>
    protected const string AckOnUnlinked = "orders.lab_followup_ack_on_unlinked";

    protected const string Missing = "reference.missing";
    protected const string PatientMismatch = "reference.patient_mismatch";
    protected const string Role_ = "role.not_held_at_time";
    protected const string Shape = "value.invalid|value.required|value.out_of_range";
    protected const string Duplicate = "value.duplicate";
    protected const string TimeOrder = "orders.time_out_of_order|value.invalid";

    /// <summary>#949 の前の形の版（7表が書き出しにない最後の版）。</summary>
    protected const int PreviousFormatVersion = 25;

    protected const string Ts = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";
    private const string LabMasterResource = "Zero.Modules.Orders.Masters.zero-fictional-lab-master-2026.12.1.json";
    private const string LabMasterVersion = "2026.12.1";
    private const string SourceCode = "LABX";

    protected const string KindFile = "orders/lab_followup_kind.ndjson";
    protected const string FollowUpFile = "orders/lab_followup.ndjson";
    protected const string ActionFile = "orders/lab_followup_action.ndjson";
    protected const string WithdrawalFile = "orders/lab_followup_withdrawal.ndjson";
    protected const string CorrectionAckFile = "orders/lab_followup_correction_ack.ndjson";
    protected const string UnlinkAckFile = "orders/lab_followup_unlink_ack.ndjson";
    protected const string BlockedAckFile = "orders/lab_followup_blocked_ack.ndjson";

    /// <summary>#949 で範囲に足す7つの表（lab-result-followups.md 5節・12節。項目の種類は表の名前、ファイルは orders/&lt;名前&gt;.ndjson）。</summary>
    protected static readonly string[] FollowUpTables =
    [
        "orders.lab_followup_kind", "orders.lab_followup", "orders.lab_followup_action", "orders.lab_followup_withdrawal",
        "orders.lab_followup_correction_ack", "orders.lab_followup_unlink_ack", "orders.lab_followup_blocked_ack",
    ];

    /// <summary>対応が指す検査の表（取り込みの入れる順を変えても、これらが変わらないことを一緒に見る）。</summary>
    private static readonly string[] ReferencedTables =
    [
        "orders.lab_result_link", "orders.lab_result_unlink", "orders.lab_result_review", "orders.lab_result_review_item", "orders.lab_result_unlink_ack",
        "orders.lab_report_correction", "orders.lab_result", "orders.lab_result_import_rejection_report", "orders.lab_result_blocked_correction_ack",
    ];

    protected static string FileOf(string table) => "orders/" + table["orders.".Length..] + ".ndjson";

    // ======================= 場面の土台（通常の API で作る） =======================

    /// <summary>共通の場面に、検査マスタ・検査会社・対応の種類・看護師・指示する医師・管理者だけの職員・今日の受付と検査の指示（p1・p2）を足したもの。</summary>
    protected sealed record Ground(
        Scenario S, TestStaff NurseStaff, Browser Nurse, TestStaff InstructorStaff, Browser Instructor, TestStaff AdminOnly, string EA, string EB, string OrderA, string OrderB,
        Guid Phone, Guid Explain, Guid Guide, Guid ClerkCall, Guid Letter)
    {
        public Guid Tenant => S.Tenant.Id;

        public string P1 => S.PatientIds[0];

        public string P2 => S.PatientIds[1];

        /// <summary>検査結果を確認する医師（指示する医師とは別）。</summary>
        public Browser Reviewer => S.Setup.Physician;

        public Browser Clerk => S.Setup.Clerk;
    }

    protected static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
            return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
        }
    }

    protected async Task<Ground> SeedGroundAsync(string code = "kakuu-01", string name = "架空第一クリニック", string marker = "", int slot = 0)
    {
        var s = await SeedScenarioAsync(code, name, marker, slot);
        var db = Root.Database;
        var t = s.Tenant.Id;
        using (var stream = typeof(Zero.Modules.Orders.OrdersModule).Assembly.GetManifestResourceStream(LabMasterResource)!)
        using (var reader = new StreamReader(stream))
            await Zero.Modules.Orders.OrdersModule.LoadMasterAsync(db.OwnerConnectionString, new TenantId(t), await reader.ReadToEndAsync(Ct), Ct);
        await OkJsonAsync(await s.Admin1.PostAsync("/api/admin/lab-result-sources", new JsonObject
        { ["code"] = SourceCode, ["name"] = "架空検査センター", ["format"] = "zero-fictional-v1", ["active"] = true }));

        var nurseStaff = await CreateStaffAsync(s.Tenant, $"test-user-{slot + 21:D2}", $"架空 看護師{marker}", Role.Nurse);
        var nurse = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await nurse.LoginAsync(nurseStaff.User, Clock.GetUtcNow())).StatusCode);
        var instructorStaff = await CreateStaffAsync(s.Tenant, $"test-user-{slot + 22:D2}", $"架空 医師二{marker}", Role.Physician);
        var instructor = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await instructor.LoginAsync(instructorStaff.User, Clock.GetUtcNow())).StatusCode);
        var adminOnly = await CreateStaffAsync(s.Tenant, $"test-admin-{slot + 3:D2}", $"試験 管理者三{marker}", Role.Admin); // 診療の操作を何も持たない職員

        var phone = await CreateKindAsync(s.Admin1, "phone", "電話で連絡", "contact", "nurse", 2);
        var explain = await CreateKindAsync(s.Admin1, "explain_at_visit", "受診時に説明", "explain_at_visit", "physician", 1);
        var guide = await CreateKindAsync(s.Admin1, "visit_guidance", string.Concat(Enumerable.Repeat("案", 30)), "contact", "nurse", 3); // 名前は入口の上限の30文字
        var clerkCall = await CreateKindAsync(s.Admin1, "clerk_phone", "受付から電話", "contact", "clerk", 4);
        var letter = await CreateKindAsync(s.Admin1, "letter", "手紙で連絡", "contact", "clerk", 5);
        await OkJsonAsync(await s.Admin1.SendAsync(HttpMethod.Put, $"/api/admin/lab-followup-kinds/{letter}", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["name"] = "手紙で連絡（使わない）", ["active"] = false, ["displayOrder"] = 9,
            ["expected"] = new JsonObject { ["name"] = "手紙で連絡", ["active"] = true, ["displayOrder"] = 5 },
        })); // 名前を変えて外した種類

        var release = Guid.Parse((await TextsAsync(db, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = 'lab' AND version = @v",
            ("t", t), ("v", LabMasterVersion))).Single());
        var (p1, p2) = (s.PatientIds[0], s.PatientIds[1]);
        var eA = await CreateOkAsync(s.Setup.Clerk, CreateBody(p1, s.Setup, department: s.Setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）"));
        var eB = await CreateOkAsync(s.Setup.Clerk, CreateBody(p2, s.Setup, department: s.Setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）", acknowledged: true));
        var oA = await FinalizedLabOrderAsync(s.Setup.Physician, release, eA, p1);
        var oB = await FinalizedLabOrderAsync(s.Setup.Physician, release, eB, p2);
        return new Ground(s, nurseStaff, nurse, instructorStaff, instructor, adminOnly, eA, eB, oA, oB, phone, explain, guide, clerkCall, letter);
    }

    private static async Task<Guid> CreateKindAsync(Browser admin, string code, string name, string handling, string assigneeRole, int displayOrder) =>
        Guid.Parse((string)(await OkJsonAsync(await admin.PostAsync("/api/admin/lab-followup-kinds", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["code"] = code, ["name"] = name, ["handling"] = handling, ["assigneeRole"] = assigneeRole, ["active"] = true,
            ["displayOrder"] = displayOrder,
        })))["kindId"]!);

    private static async Task<string> FinalizedLabOrderAsync(Browser doctor, Guid release, string encounterId, string patientId)
    {
        var created = await OkJsonAsync(await doctor.PostAsync($"{Enc}/{encounterId}/lab-orders", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId }));
        var id = (string)created["labOrderId"]!;
        var saved = await OkJsonAsync(await doctor.SendAsync(HttpMethod.Put, $"/api/lab-orders/{id}/draft", new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = (int)created["revision"]!, ["timing"] = "same_day", ["destination"] = "outside",
            ["items"] = new JsonArray(new JsonObject { ["itemNo"] = 1, ["testReleaseId"] = release.ToString(), ["testCode"] = "ZL0001" }),
        }));
        await OkJsonAsync(await doctor.PostAsync($"/api/lab-orders/{id}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = (int)saved["revision"]!,
        }));
        return id;
    }

    // ---- 検査結果（#533・#534 の API） ----

    private int _batch;

    /// <summary>
    /// 1項目（HbA1c）の報告のファイルを取り込む。識別の欄は <paramref name="patientId"/> の人と <paramref name="orderId"/> の指示（報告の持ち主。結び付け直しの後も変えない）。
    /// <paramref name="otherKana"/> なら、カナの違う送り直し（識別の欄が違うので拒まれる。取り込めていない訂正）。
    /// </summary>
    protected async Task ImportReportAsync(Ground g, string accession, string patientId, string orderId, string value, bool otherKana = false)
    {
        var db = Root.Database;
        var number = (await TextsAsync(db, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(patientId)))).Single();
        var birth = (await TextsAsync(db, "SELECT birth_date::text FROM patients.demographics_version WHERE patient_id = @p ORDER BY version DESC LIMIT 1", ("p", Guid.Parse(patientId)))).Single();
        var collected = (await TextsAsync(db, "SELECT service_date::text FROM orders.lab_order WHERE id = @o", ("o", Guid.Parse(orderId)))).Single();
        var batch = $"B-{++_batch:D4}";
        var row = string.Join(',', "R", accession, orderId, number, "架空　太郎", otherKana ? "カクウ　ジロウ" : "カクウ　タロウ", birth, "M", collected, collected, "HBA1C", "HbA1c", "N", value, "%",
            "4.6", "6.2", "", "");
        var file = new UTF8Encoding(false).GetBytes($"H,ZLR,1,{SourceCode},{batch},2026-12-12T09:00:00+09:00\n{row}\nT,1\n");
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(Guid.NewGuid().ToString()), "requestId");
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(part, "file", $"result-{batch}.csv");
        using var response = await g.Clerk.SendAsync(HttpMethod.Post, "/api/lab-result-imports", content);
        var text = await response.Content.ReadAsStringAsync(Ct);
        if (otherKana)
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest && text.Contains("report-identity-changed", StringComparison.Ordinal), $"識別の欄の違う訂正が拒まれなかった：{(int)response.StatusCode} {text}");
        else
            Assert.True(response.IsSuccessStatusCode, $"取り込み：{(int)response.StatusCode} {text}");
    }

    protected async Task<string> ReportIdAsync(Ground g, string accession) =>
        (await TextsAsync(Root.Database, "SELECT id::text FROM orders.lab_report WHERE tenant_id = @t AND accession_no = @a", ("t", g.Tenant), ("a", accession))).Single();

    /// <summary>生きている結び付けの番号と患者（なければ null）。</summary>
    protected async Task<(int No, string Patient)?> LiveLinkAsync(string reportId)
    {
        var rows = await TextsAsync(Root.Database, """
            SELECT l.link_no::text || ' ' || l.patient_id::text FROM orders.lab_result_link l
            WHERE l.report_id = @r AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """, ("r", Guid.Parse(reportId)));
        if (rows.Count == 0) return null;
        var parts = rows.Single().Split(' ');
        return (int.Parse(parts[0], CultureInfo.InvariantCulture), parts[1]);
    }

    private async Task<JsonArray> CurrentResultIdsAsync(string reportId) =>
        new((await TextsAsync(Root.Database, "SELECT DISTINCT ON (item_code) id::text FROM orders.lab_result WHERE report_id = @r ORDER BY item_code, version_number DESC", ("r", Guid.Parse(reportId))))
            .Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());

    protected async Task<HttpResponseMessage> ReviewRawAsync(Browser doctor, string reportId)
    {
        var live = (await LiveLinkAsync(reportId))!.Value;
        return await doctor.PostAsync($"/api/lab-reports/{reportId}/reviews", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = live.Patient, ["linkNo"] = live.No, ["resultIds"] = await CurrentResultIdsAsync(reportId) });
    }

    protected async Task UnlinkAsync(Ground g, string reportId)
    {
        var live = (await LiveLinkAsync(reportId))!.Value;
        await OkJsonAsync(await g.Clerk.PostAsync($"/api/lab-reports/{reportId}/links/{live.No}/unlink", new JsonObject
        { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = live.Patient, ["reason"] = "別の受診の検体だった（試験）" }));
    }

    /// <summary>取り消した報告を、指示なしで患者に手で結び付け直す（理由つき）。</summary>
    protected async Task RelinkAsync(Ground g, string reportId, string patientId)
    {
        var next = (int)await CountAsync(Root.Database, "SELECT count(*) FROM orders.lab_result_link WHERE report_id = @r", ("r", Guid.Parse(reportId))) + 1;
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId,
            ["expectedDemographicsVersionId"] = (string)(await OpenAsync(g.Clerk, patientId))["demographicsVersion"]!["versionId"]!,
            ["expectedLinkNo"] = next, ["labOrderId"] = null, ["reviewerStaffId"] = g.S.Setup.PhysicianStaff.StaffId.ToString(), ["reason"] = "検査会社に確かめた（試験）",
        };
        var first = await g.Clerk.PostAsync($"/api/lab-reports/{reportId}/links", body.DeepClone());
        if (!await Issue733LabExportTests.IsSameSpecimenConflictAsync(first))
        {
            await OkJsonAsync(first);
            return;
        }

        // 同じ検体と見なせる別の報告の取消を知らせずに 409 になった（#1133）。画面と同じに並べを読み直し、取消の ID を付けて送り直す
        body["sameSpecimenUnlinkIds"] = await Issue733LabExportTests.SameSpecimenUnlinkIdsAsync(g.Clerk, reportId, patientId);
        await OkJsonAsync(await g.Clerk.PostAsync($"/api/lab-reports/{reportId}/links", body));
    }

    // ---- 対応（#536 の API。lab-result-followups.md 6節・7.5） ----

    protected async Task<HttpResponseMessage> InstructRawAsync(Browser doctor, string reportId, Guid kind, string? memo = null, string? explainedAt = null, Guid? requestId = null)
    {
        var live = (await LiveLinkAsync(reportId))!.Value;
        var review = await TextsAsync(Root.Database, """
            SELECT r.id::text FROM orders.lab_result_review r JOIN orders.lab_result_link l ON l.tenant_id = r.tenant_id AND l.id = r.link_id
            WHERE l.report_id = @r AND l.link_no = @n ORDER BY r.reviewed_at DESC LIMIT 1
            """, ("r", Guid.Parse(reportId)), ("n", (short)live.No));
        return await doctor.PostAsync($"/api/lab-reports/{reportId}/follow-ups", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = live.Patient, ["linkNo"] = live.No, ["reviewId"] = review.SingleOrDefault() ?? Guid.NewGuid().ToString(),
            ["resultIds"] = await CurrentResultIdsAsync(reportId), ["kindId"] = kind.ToString(), ["memo"] = memo, ["encounterId"] = explainedAt, ["completeAtVisit"] = explainedAt is not null,
            ["note"] = explainedAt is null ? null : "架空：診察で説明した",
        });
    }

    /// <summary>指示して、指示の ID を返す。<paramref name="explainedAt"/>（受付）があれば、受診時に説明としてその場で閉じる。</summary>
    protected async Task<string> InstructAsync(Browser doctor, string reportId, Guid kind, string? memo = null, string? explainedAt = null)
    {
        var requestId = Guid.NewGuid();
        await OkJsonAsync(await InstructRawAsync(doctor, reportId, kind, memo, explainedAt, requestId));
        return (await TextsAsync(Root.Database, "SELECT id::text FROM orders.lab_followup WHERE request_id = @q", ("q", requestId))).Single();
    }

    protected static Task<HttpResponseMessage> ActionRawAsync(Browser browser, string followUp, string patient, string kind, int minutesAgo = 5, string? method = "phone", string? result = null,
        string? note = null, string? retracts = null, string? encounter = null, Guid? requestId = null) =>
        browser.PostAsync($"/api/lab-followups/{followUp}/actions", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(), ["patientId"] = patient, ["entryKind"] = kind,
            ["occurredAt"] = kind == "retraction" ? null : DateTimeOffset.UtcNow.AddMinutes(-minutesAgo).ToString("o", CultureInfo.InvariantCulture),
            ["method"] = kind == "retraction" ? null : method, ["result"] = result, ["note"] = note, ["encounterId"] = encounter, ["retractsActionId"] = retracts,
        });

    private async Task<string> ActionAsync(Func<Guid, Task<HttpResponseMessage>> send)
    {
        var requestId = Guid.NewGuid();
        await OkJsonAsync(await send(requestId));
        return (await TextsAsync(Root.Database, "SELECT id::text FROM orders.lab_followup_action WHERE request_id = @q", ("q", requestId))).Single();
    }

    protected Task<string> AttemptAsync(Browser by, string followUp, string patient, string result, int minutesAgo, string method = "phone", string? note = null) =>
        ActionAsync(q => ActionRawAsync(by, followUp, patient, "attempt", minutesAgo, method, result, note, requestId: q));

    protected Task<string> CompleteAsync(Browser by, string followUp, string patient, int minutesAgo = 3, string method = "phone") =>
        ActionAsync(q => ActionRawAsync(by, followUp, patient, "completion", minutesAgo, method, requestId: q));

    protected Task<string> RetractAsync(Browser by, string followUp, string patient, string action, string note = "別の行に記録した誤り（試験）") =>
        ActionAsync(q => ActionRawAsync(by, followUp, patient, "retraction", note: note, retracts: action, requestId: q));

    protected static Task<HttpResponseMessage> WithdrawRawAsync(Browser doctor, string followUp, string patient, string reason = "種類の選び誤り（試験）") =>
        doctor.PostAsync($"/api/lab-followups/{followUp}/withdrawal", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient, ["reason"] = reason });

    protected async Task<HttpResponseMessage> CorrectionAckRawAsync(Browser by, string followUp, string patient, string reportId) =>
        await by.PostAsync($"/api/lab-followups/{followUp}/correction-acks", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient, ["resultIds"] = await CurrentResultIdsAsync(reportId),
            ["correctionId"] = (await TextsAsync(Root.Database, """
                SELECT id::text FROM orders.lab_report_correction WHERE report_id = @r AND changed_item_count + added_item_count > 0 ORDER BY revision_no DESC LIMIT 1
                """, ("r", Guid.Parse(reportId)))).SingleOrDefault() ?? Guid.NewGuid().ToString(),
        });

    protected async Task<HttpResponseMessage> BlockedAckRawAsync(Browser by, string followUp, string patient, string reportId) =>
        await by.PostAsync($"/api/lab-followups/{followUp}/blocked-correction-acks", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient,
            ["rejectionId"] = (await TextsAsync(Root.Database, """
                SELECT rr.rejection_id::text FROM orders.lab_result_import_rejection_report rr JOIN orders.lab_result_import_rejection j ON j.tenant_id = rr.tenant_id AND j.id = rr.rejection_id
                WHERE rr.report_id = @r ORDER BY j.rejected_at DESC LIMIT 1
                """, ("r", Guid.Parse(reportId)))).SingleOrDefault() ?? Guid.NewGuid().ToString(),
        });

    protected static Task<HttpResponseMessage> UnlinkAckRawAsync(Browser by, string followUp, string patient, string? note = null) =>
        by.PostAsync($"/api/lab-followups/{followUp}/unlink-acks", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient, ["note"] = note });

    // ======================= 往復と細工の場面 =======================

    /// <summary>
    /// 7表のどれにも行があり、6.1 の5つの状態がそろう場面。
    /// 報告 RA（A-1、p1、結び付け1）：
    /// F1 電話（メモは500文字・改行つき）：試み A1（不通。誤記の印 X1）、試み A2（その他・つながった）、完了 C1（誤記の印 X2）、完了 C2（生きている）。訂正と、取り込めていない訂正を看護師が確かめた。
    /// F2 受診時に説明：その場で閉じた（完了 C3、受付 EA）。F3 案内：試み（伝言）の後に取り下げ。F4 案内（F3 の後に同じ種類で指示し直した）：番号違い（連絡がつかず残す）。訂正を医師が確かめた。
    /// F5 受付から電話：つながった（対応待ち）。取り込めていない訂正を医事職員が確かめた。F6 受診時に説明：その場で閉じた完了 C6 を誤記の印 X6 で打ち消し、取り下げた。
    /// 報告 RE（E-5、はじめ p2、結び付け1 → 取消 → p1 に結び付け直し、結び付け2）：
    /// G1 電話：つながった試み → 完了 GC1 → 取消の後に誤記の印（after_unlink = true）→ 取消の知らせを看護師が確かめた。G2 案内：不通の試み（取消の前の誤記の印）と伝言（中止）。
    /// G3 受付から電話：つながった試み GA3 → 取り下げ → 取消の後に GA3 へ誤記の印。H1（結び付け2、p1）電話：つながった。訂正と取り込めていない訂正を医師が確かめた。
    /// 最後に、指示した医師の職種を外して戻す（RoleGapAt はその間の時刻。時点の職種の細工に使う）。
    /// </summary>
    protected sealed record Fx(
        Ground G, string RA, string RE, string F1, string F2, string F3, string F4, string F5, string F6, string G1, string G2, string G3, string H1,
        string A1, string A2, string X1, string C1, string X2, string C2, string C3, string X6, string GC1, string GX1, string GA2, string RoleGapAt)
    {
        public IEnumerable<string> FollowUpIds => [F1, F2, F3, F4, F5, F6, G1, G2, G3, H1];

        /// <summary>指示の患者（結び付け1の RE は p2、ほかは p1）。</summary>
        public string PatientOf(string followUp) => followUp == G1 || followUp == G2 || followUp == G3 ? G.P2 : G.P1;

        /// <summary>出力に出してはならない ID（20.8）。</summary>
        public IEnumerable<string> Ids =>
            [.. FollowUpIds, RA, RE, A1, A2, X1, C1, X2, C2, C3, X6, GC1, GX1, GA2, G.EA, G.EB, G.Phone.ToString(), G.Explain.ToString(), G.Guide.ToString(), G.ClerkCall.ToString(), G.Letter.ToString(),
             G.NurseStaff.StaffId.ToString(), G.InstructorStaff.StaffId.ToString(), G.AdminOnly.StaffId.ToString(), G.S.Setup.ClerkStaffId.ToString(), .. G.S.PatientIds];
    }

    protected async Task<Fx> SeedFxAsync(string code = "kakuu-01", string name = "架空第一クリニック", string marker = "", int slot = 0)
    {
        var g = await SeedGroundAsync(code, name, marker, slot);
        var db = Root.Database;
        var (p1, p2) = (g.P1, g.P2);
        await ImportReportAsync(g, "A-1", p1, g.OrderA, "7.40");
        await ImportReportAsync(g, "E-5", p2, g.OrderB, "5.90");
        var (ra, re) = (await ReportIdAsync(g, "A-1"), await ReportIdAsync(g, "E-5"));
        await OkJsonAsync(await ReviewRawAsync(g.Reviewer, ra));
        await OkJsonAsync(await ReviewRawAsync(g.Reviewer, re));

        var head = $"架空の指示のメモ{marker}：\n結果を電話で伝える。";
        var f1 = await InstructAsync(g.Instructor, ra, g.Phone, head + string.Concat(Enumerable.Repeat("あ", 500 - head.Length)));
        var a1 = await AttemptAsync(g.Nurse, f1, p1, "not_reached", 30);
        var a2 = await AttemptAsync(g.Nurse, f1, p1, "reached", 20, "other", $"架空のメモ：ご家族の端末から折り返し{marker}");
        var x1 = await RetractAsync(g.Clerk, f1, p1, a1);
        var c1 = await CompleteAsync(g.Clerk, f1, p1, 15);
        var x2 = await RetractAsync(g.Nurse, f1, p1, c1);
        var c2 = await CompleteAsync(g.Nurse, f1, p1, 5, "letter");
        var f2 = await InstructAsync(g.Instructor, ra, g.Explain, null, g.EA);
        var f3 = await InstructAsync(g.Instructor, ra, g.Guide, "架空：受診を勧める");
        await AttemptAsync(g.Nurse, f3, p1, "message_left", 12);
        await OkJsonAsync(await WithdrawRawAsync(g.Instructor, f3, p1));
        var f4 = await InstructAsync(g.Instructor, ra, g.Guide);
        await AttemptAsync(g.Nurse, f4, p1, "wrong_number", 10);
        var f5 = await InstructAsync(g.Instructor, ra, g.ClerkCall);
        await AttemptAsync(g.Clerk, f5, p1, "reached", 9);
        var f6 = await InstructAsync(g.Instructor, ra, g.Explain, null, g.EA);
        async Task<string> CompletionOfAsync(string f) => (await TextsAsync(db, "SELECT id::text FROM orders.lab_followup_action WHERE followup_id = @f AND entry_kind = 'completion'", ("f", Guid.Parse(f)))).Single();
        var x6 = await RetractAsync(g.Instructor, f6, p1, await CompletionOfAsync(f6));
        await OkJsonAsync(await WithdrawRawAsync(g.Instructor, f6, p1, "説明していなかった（試験）"));

        // 訂正（値が変わる）→ 担当の看護師・医師が確かめ、医師が確認し直す → 識別の欄の違う訂正が拒まれ、看護師・医事職員が確かめる
        await ImportReportAsync(g, "A-1", p1, g.OrderA, "7.10");
        await OkJsonAsync(await CorrectionAckRawAsync(g.Nurse, f1, p1, ra));
        await OkJsonAsync(await CorrectionAckRawAsync(g.Instructor, f4, p1, ra));
        await OkJsonAsync(await ReviewRawAsync(g.Reviewer, ra));
        await ImportReportAsync(g, "A-1", p1, g.OrderA, "7.20", otherKana: true);
        await OkJsonAsync(await BlockedAckRawAsync(g.Nurse, f1, p1, ra));
        await OkJsonAsync(await BlockedAckRawAsync(g.Clerk, f5, p1, ra));

        // RE：対応の途中で結び付けを取り消し、取消の後に誤記の印を付け、別の患者（p1）に結び付け直す
        var g1 = await InstructAsync(g.Instructor, re, g.Phone);
        await AttemptAsync(g.Nurse, g1, p2, "reached", 25);
        var gc1 = await CompleteAsync(g.Nurse, g1, p2, 20);
        var g2 = await InstructAsync(g.Instructor, re, g.Guide);
        var ga2 = await AttemptAsync(g.Nurse, g2, p2, "not_reached", 18);
        await RetractAsync(g.Nurse, g2, p2, ga2);
        await AttemptAsync(g.Nurse, g2, p2, "message_left", 16);
        var g3 = await InstructAsync(g.Instructor, re, g.ClerkCall);
        var ga3 = await AttemptAsync(g.Clerk, g3, p2, "reached", 14);
        await OkJsonAsync(await WithdrawRawAsync(g.Reviewer, g3, p2));
        await UnlinkAsync(g, re);
        var gx1 = await RetractAsync(g.Nurse, g1, p2, gc1, "結果がこの患者のものではなかった（試験）");
        await RetractAsync(g.Clerk, g3, p2, ga3, "結果がこの患者のものではなかった（試験）");
        await OkJsonAsync(await UnlinkAckRawAsync(g.Nurse, g1, p2, "患者に訂正の連絡をした（試験）"));
        await RelinkAsync(g, re, p1);
        await OkJsonAsync(await ReviewRawAsync(g.Reviewer, re));
        var h1 = await InstructAsync(g.Instructor, re, g.Phone);
        await AttemptAsync(g.Nurse, h1, p1, "reached", 2);
        await ImportReportAsync(g, "E-5", p2, g.OrderB, "6.10");
        await OkJsonAsync(await CorrectionAckRawAsync(g.Instructor, h1, p1, re));
        await ImportReportAsync(g, "E-5", p2, g.OrderB, "6.30", otherKana: true);
        await OkJsonAsync(await BlockedAckRawAsync(g.Reviewer, h1, p1, re));

        await PutRolesAsync(g.S.Admin2, g.InstructorStaff.StaffId, "試験のため（医師の職種を外す）", Role.Clerk);
        var roleGapAt = await PassRoleGapAsync((g.S.Admin2, g.S.AdminStaff2), (g.S.Admin1, g.S.AdminStaff1));
        await PutRolesAsync(g.S.Admin2, g.InstructorStaff.StaffId, "試験のため（医師の職種を戻す）", Role.Physician);

        var x = new Fx(g, ra, re, f1, f2, f3, f4, f5, f6, g1, g2, g3, h1, a1, a2, x1, c1, x2, c2, await CompletionOfAsync(f2), x6, gc1, gx1, ga2, roleGapAt);

        // 場面がそろったこと（6.1 の状態。7表の行の数は使う試験が見る）
        foreach (var (followUp, state) in new[]
                 {
                     (f1, "completed"), (f2, "completed"), (f3, "withdrawn"), (f4, "unreached"), (f5, "pending"), (f6, "withdrawn"), (g1, "stopped_by_unlink"), (g2, "stopped_by_unlink"),
                     (g3, "withdrawn"), (h1, "pending"),
                 })
            Assert.Equal(state, (string?)(await OkJsonAsync(await g.S.Admin1.GetAsync($"/api/patients/{x.PatientOf(followUp)}/lab-followups/{followUp}")))["state"]);
        return x;
    }

    // ======================= 比べ・細工の共通部分 =======================

    /// <summary>7表と、対応が指す検査の表の、その医療機関の全行・全列。</summary>
    protected static async Task<SortedDictionary<string, List<string>>> FollowUpSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in FollowUpTables.Concat(ReferencedTables))
            result[table] = await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenantId));
        return result;
    }

    protected static JsonObject One(string folder, string file, Func<JsonObject, bool> when) => RowsOf(folder, file).Single(when);

    /// <summary>条件に合う行を書き換え、最初の行の番号（1から）を返す。</summary>
    protected static int Edit(string folder, string file, Func<JsonObject, bool> when, Action<JsonObject> edit)
    {
        var line = 0;
        Rewrite(folder, file, rows =>
        {
            var hits = rows.Select((r, i) => (r, i)).Where(p => when(p.r)).ToList();
            Assert.True(hits.Count > 0, $"{file} に細工の対象の行がない");
            foreach (var (r, _) in hits) edit(r);
            line = hits[0].i + 1;
            return rows;
        });
        return line;
    }

    protected static Func<JsonObject, bool> Id(string id) => r => (string?)r["id"] == id;

    protected static Func<JsonObject, bool> Of(string followUp) => r => (string?)r["followupId"] == followUp;

    protected static string Shift(JsonNode? timestamp, TimeSpan by) =>
        DateTime.ParseExact((string)timestamp!, Ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal).Add(by).ToString(Ts, CultureInfo.InvariantCulture);

    /// <summary>細工の1件：名前、期待する規則の符号（「|」のどれか）、細工。細工は、報告されるファイルの候補・行の番号（決めないなら null。LX2）・項目（「|」のどれか。決めないなら null）を返す。</summary>
    protected sealed record TamperCase(string Name, string Rules, Func<string, (string[] Files, int? Line, string? Fields)> Tamper);

    protected static TamperCase Tampered(string name, string rules, string file, Func<JsonObject, bool> when, Action<JsonObject> edit, string fields) =>
        new(name, rules, f => ([file], Edit(f, file, when, edit), fields));

    /// <summary>
    /// 細工した書き出しを1件ずつ新しい空の取り込み先に取り込み、目当ての規則で、ファイル・行・項目つきで拒まれ、何も書かれず、出力に値が出ないことを照らす。
    /// 場面づくりを細工の数だけ繰り返さないよう、1つの試験でまとめて照らし、外れた細工を全部挙げて落とす。
    /// </summary>
    protected async Task AssertEachTamperIsRefusedAsync(Fx x, IEnumerable<TamperCase> cases, Func<TargetSite, Task>? prepare = null, IEnumerable<string>? foreignIds = null)
    {
        var folder = await ExportOkAsync(x.G.S.Tenant);
        foreach (var file in FollowUpTables.Select(FileOf))
            Assert.True(File.Exists(Path.Combine(folder, file)), $"書き出しに {file} がない");
        var failures = new List<string>();
        foreach (var c in cases)
        {
            var tampered = Clone(folder);
            var (files, line, fields) = c.Tamper(tampered);
            var target = await NewTargetAsync();
            if (prepare is not null) await prepare(target);
            var (exit, output) = await ImportAsync(target, tampered);
            void Fail(string what) => failures.Add($"{c.Name}：{what}（出力：{output.Trim()}）");
            if (exit == 0)
            {
                Fail("拒まれなかった");
                continue;
            }

            if (!c.Rules.Split('|').Any(rule => output.Contains($"規則 {rule} ", StringComparison.Ordinal))) Fail($"規則 {c.Rules} で拒まれなかった");
            if (line is { } no ? !output.Contains($"{files[0]} の {no} 行目", StringComparison.Ordinal) : !files.Any(p => output.Contains($"{p} の ", StringComparison.Ordinal)))
                Fail($"ファイル {string.Join("・", files)} の行 {line?.ToString(CultureInfo.InvariantCulture) ?? "（どれか）"} が出ない");
            if (fields is not null && !fields.Split('|').Any(field => output.Contains($"項目 {field} ", StringComparison.Ordinal))) Fail($"項目 {fields} が出ない");
            if (output.Contains("PostgresException", StringComparison.Ordinal)) Fail("アプリの確かめより先に DB の例外で止まった");
            foreach (var table in FollowUpTables.Append("orders.lab_result_link").Append("orders.lab_result_review").Append("patients.patient"))
                if (await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.G.Tenant)) != 0) Fail($"{table} に行が入った");
            if (await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t", ("t", x.G.Tenant)) != 0) Fail("医療機関の行が残った");
            foreach (var value in x.Ids.Concat(foreignIds ?? []).Concat(ChangedValues(folder, tampered)).Distinct())
                if (output.Contains(value, StringComparison.OrdinalIgnoreCase)) Fail($"出力に値が出た：{value}");
        }

        Assert.True(failures.Count == 0, $"{failures.Count} 件：\n" + string.Join("\n", failures));
    }

    /// <summary>細工で書き換えた行（前と後）の、ID・日時・日本語を含む文字（見えない文字・制御文字を除いた形も）。出力に出てはならない。</summary>
    private static IEnumerable<string> ChangedValues(string original, string tampered)
    {
        foreach (var file in FilesOf(tampered).Where(p => p.EndsWith(".ndjson", StringComparison.Ordinal)))
        {
            var before = LinesOf(original, file);
            var after = LinesOf(tampered, file);
            foreach (var line in after.Except(before).Concat(before.Except(after)))
            {
                foreach (var (_, node) in JsonNode.Parse(line)!.AsObject())
                {
                    if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.String) continue;
                    var text = v.GetValue<string>();
                    var visible = new string(text.Where(ch => !char.IsControl(ch) && CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.Format).ToArray());
                    if (Guid.TryParse(text, out _) || (visible.Length >= 4 && (visible.Any(ch => ch > 0x7F) || char.IsAsciiDigit(visible[0]))))
                        yield return visible;
                }
            }
        }
    }
}
