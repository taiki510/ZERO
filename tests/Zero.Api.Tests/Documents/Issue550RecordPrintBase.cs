using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 記録の版の印刷（#550、M3-20b の D、REQ-324 の3・5、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/documents.md の 7.4（口・確かめる順・引用の確かめ・紙・刷った事実と取消の知らせ）、13.1 の DOC-26・28・30〜34・37・38、23節（23.2 の R1〜R20）。
/// Records・Orders の新しい型は参照せず、HTTP の形と DB の表（設計メモ 7.4.4 の名前）だけを使う（実装前でも全体がコンパイルできるように）。
///
/// 検査の報告の呼び方は設計メモと同じ：A＝後で取り消す報告、X＝A と同じ採取日の送り直し（同じ検体かもしれない）、Y＝採取日も指示も違う別の報告。
///
/// 設計メモが決めていなくて推測した点（名前の合わせ込みは、このファイルの定数と補助関数だけで済むようにした）：
/// Q1 知らせの recordVersions[] の finalizedBy は {staffId, displayName}（documentVersions[] と同じ形）。recordType は physician_soap・physician_addendum・nutrition_guidance（記録の表の符号）。
/// Q2 紙の診療日時・追記の元の日付・栄養指導の時間と形は、日付の区切りと言い回しを決めず、数字・「個別」などの言葉があることだけを照らす。
/// Q3 引用の段は、項目の名前か値の段に「値 単位」（例「7.45 %」）が続けて出る（20.11 の「7.4 %（2026/11/20 採取）」）。
/// Q4 印刷の行の lab_report_id・lab_link_id は、orders.lab_report と orders.lab_result_link の id。
/// Q5 400 の符号は決まっていないので、状態だけを照らす。
/// Q6 刷った日（lastPrintedOn・myLastPrintedOn）は yyyy-MM-dd の日本の日付（documentVersions[] の copies と同じ）。
/// </summary>
public abstract class Issue550RecordPrintBase : Issue550PrintBase
{
    protected const string PrintTable = "records.record_version_print";
    protected const string PrintLinkTable = "records.record_version_print_lab_link";
    protected const string QuotationUnreadable = "quotation-source-unreadable";
    protected const string RecordMismatch = "record-context-mismatch";

    protected const string AnotherPatient = "※別の患者の値だった";
    protected const string SourceCorrected = "※出所が訂正された";
    protected const string SourceVoided = "※出所が取消された";
    protected const string BlockedState = "※取り込めていない訂正あり";

    protected const string ByReview = "reviewed-or-instructed";
    protected const string ByPrint = "record-printed";

    /// <summary>止めたときの応答に現れてはいけない言葉：紙と、場面で書いた文・氏名・引用の項目の名前（場面の文には「架空の」か「目印」を入れる）。</summary>
    private static readonly string[] HiddenInStops = ["\"paper\"", "\"pages\"", "\"lines\"", "\"printId\"", "架空の", "目印", "太郎", "HbA1c", "HBA1C", "空腹時血糖", "\"reportId\"", "\"sourceId\"", "\"value\""];

    // ---------- 記録の版 ----------

    /// <summary>確定した記録の版。Draft は記録と患者・受付。</summary>
    protected sealed record Rv(Draft Draft, string VersionId, string Api = Rec)
    {
        public string RecordId => Draft.RecordId;
        public string PatientId => Draft.PatientId;
        public string EncounterId => Draft.EncounterId;
    }

    /// <summary>検査結果の出所（記録の引用の形）。</summary>
    protected Task<Src> ValueAsync(string report, string item = "HBA1C", int version = 1) => LabValueAsync(report, item, version);

    /// <summary>医師が、引用つきの記録を書いて確定する。</summary>
    protected async Task<Rv> QuotedAsync(World w, Browser doctor, params Src[] quotes) => await QuotedAtAsync(doctor, w.P1, w.E1, quotes);

    protected async Task<Rv> QuotedAtAsync(Browser doctor, string patientId, string encounterId, params Src[] quotes)
    {
        var draft = await NewDraftAsync(doctor, patientId, encounterId);
        (draft, _) = await QuoteAsync(doctor, draft, quotes);
        return new Rv(draft, await FinalizeOkAsync(doctor, draft));
    }

    /// <summary>4欄の文を渡して、引用のない記録を確定する。</summary>
    protected async Task<Rv> WrittenAsync(Browser doctor, string patientId, string encounterId, string s, string o = "架空の所見")
    {
        var draft = await NewDraftAsync(doctor, patientId, encounterId);
        var json = await ReadAsync(await SaveAsync(doctor, draft.RecordId, await QuoteBodyAsync(draft, null, s, o)));
        draft = draft with { Revision = (int)json["revision"]! };
        return new Rv(draft, await FinalizeOkAsync(doctor, draft));
    }

    /// <summary>記録を訂正して確定する。quotes が null なら引用を変えない。</summary>
    protected async Task<Rv> CorrectedAsync(Browser doctor, Rv from, Src[]? quotes = null, string reason = "架空の理由：書き直し", string s = "架空の訴え（直した）", string o = "架空の所見")
    {
        var draft = await CorrectionDraftAsync(doctor, from.Draft, from.VersionId);
        var json = await ReadAsync(await SaveAsync(doctor, draft.RecordId, await QuoteBodyAsync(draft, quotes, s, o, reason)));
        draft = draft with { Revision = (int)json["revision"]! };
        return new Rv(draft, await FinalizeOkAsync(doctor, draft));
    }

    protected static Task VoidAsync(Browser doctor, Rv latest) => VoidRecordAsync(doctor, latest.Draft, latest.VersionId);

    /// <summary>追記の下書きを作って4欄を保存する（診療の日時は送らない。record-addenda.md 3.5）。</summary>
    protected static async Task<Draft> AddendumDraftAsync(Browser doctor, Rv original, string s = "架空の追記の文")
    {
        var created = await ReadAsync(await doctor.PostAsync($"{Rec}/{original.RecordId}/addenda", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = original.PatientId, ["encounterId"] = original.EncounterId, ["baseVersionId"] = original.VersionId,
        }));
        var draft = new Draft((string)created["recordId"]!, original.PatientId, original.EncounterId, (int)created["revision"]!);
        return await SaveAddendumAsync(doctor, draft, s);
    }

    private static async Task<Draft> SaveAddendumAsync(Browser doctor, Draft draft, string s, string? correctionReason = null)
    {
        var body = SaveBody(draft.PatientId, draft.EncounterId, draft.Revision, s, "", "", "", DateTimeOffset.UnixEpoch, draft.VersionNumber, draft.AttemptNumber);
        body.Remove("clinicalAt");
        if (correctionReason is not null) body["correctionReason"] = correctionReason;
        return draft with { Revision = (int)(await ReadAsync(await SaveAsync(doctor, draft.RecordId, body)))["revision"]! };
    }

    protected static async Task<Rv> AddendumAsync(Browser doctor, Rv original, string s = "架空の追記の文")
    {
        var draft = await AddendumDraftAsync(doctor, original, s);
        return new Rv(draft, await FinalizeOkAsync(doctor, draft));
    }

    protected static async Task<Rv> CorrectedAddendumAsync(Browser doctor, Rv from, string reason, string s = "架空の追記の文（直した）")
    {
        var draft = await SaveAddendumAsync(doctor, await CorrectionDraftAsync(doctor, from.Draft, from.VersionId), s, reason);
        return new Rv(draft, await FinalizeOkAsync(doctor, draft));
    }

    // ---------- 栄養指導の記録（nutrition-records.md 7.1。依頼なし） ----------

    private const string Nutrition = "/api/nutrition-records";

    protected async Task<Rv> NutritionAsync(World w, int minutes = 30, string form = "individual", string s = "架空の聞き取り：間食が多い")
    {
        var created = await ReadAsync(await w.Dietitian.PostAsync($"{Enc}/{w.E1}/nutrition-records", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = w.P1, ["nutritionRequestId"] = null,
        }));
        return await FinishNutritionAsync(w, new Draft((string)created["recordId"]!, w.P1, w.E1, (int)created["revision"]!), minutes, form, s, null);
    }

    protected async Task<Rv> CorrectedNutritionAsync(World w, Rv from, string reason, int minutes = 45, string form = "individual", string s = "架空の聞き取り（直した）")
    {
        var json = await ReadAsync(await w.Dietitian.PostAsync($"{Nutrition}/{from.RecordId}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = from.PatientId, ["encounterId"] = from.EncounterId, ["baseVersionId"] = from.VersionId,
        }));
        return await FinishNutritionAsync(w, from.Draft with { Revision = (int)json["revision"]!, VersionNumber = (int)json["versionNumber"]! }, minutes, form, s, reason);
    }

    private async Task<Rv> FinishNutritionAsync(World w, Draft draft, int minutes, string form, string s, string? reason)
    {
        var body = new JsonObject
        {
            ["patientId"] = draft.PatientId, ["encounterId"] = draft.EncounterId, ["versionNumber"] = draft.VersionNumber, ["attemptNumber"] = 1, ["expectedRevision"] = draft.Revision,
            ["clinicalAt"] = (await AcceptedAtAsync(draft.EncounterId)).ToString("O", CultureInfo.InvariantCulture), ["guidanceMinutes"] = minutes, ["guidanceForm"] = form,
            ["subjective"] = s, ["objective"] = "架空の所見", ["assessment"] = "架空の評価", ["plan"] = "架空の計画",
        };
        if (reason is not null) body["correctionReason"] = reason;
        var revision = (int)(await ReadAsync(await w.Dietitian.SendAsync(HttpMethod.Put, $"{Nutrition}/{draft.RecordId}/draft", body)))["revision"]!;
        var done = await ReadAsync(await w.Dietitian.PostAsync($"{Nutrition}/{draft.RecordId}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = draft.PatientId, ["encounterId"] = draft.EncounterId, ["versionNumber"] = draft.VersionNumber, ["attemptNumber"] = 1,
            ["expectedRevision"] = revision,
        }));
        return new Rv(draft with { Revision = revision }, (string)done["versionId"]!, Nutrition);
    }

    /// <summary>どの種類の記録でも、理由を書いて取り消す。</summary>
    protected static async Task VoidWithReasonAsync(World w, Rv latest, string reason) =>
        await ReadAsync(await (latest.Api == Nutrition ? w.Dietitian : w.Doctor).PostAsync($"{latest.Api}/{latest.RecordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = latest.PatientId, ["encounterId"] = latest.EncounterId, ["versionId"] = latest.VersionId, ["reason"] = reason,
        }));

    // ---------- 印刷 ----------

    protected static string PrintUrl(Rv version) => $"{Rec}/{version.RecordId}/versions/{version.VersionId}/prints";

    protected static JsonObject PrintBodyOf(Rv version, string? purpose = "referral", string[]? unlinked = null, string? reason = null)
    {
        var body = new JsonObject { ["patientId"] = version.PatientId, ["encounterId"] = version.EncounterId };
        if (purpose is not null) body["purpose"] = purpose;
        if (unlinked is not null) body["acknowledgedUnlinkedQuotationIds"] = new JsonArray(unlinked.Select(i => (JsonNode?)i).ToArray());
        if (reason is not null) body["accessReason"] = reason;
        return body;
    }

    protected static Task<HttpResponseMessage> RecordPrintRawAsync(Browser browser, Rv version, string purpose = "referral", string[]? unlinked = null) =>
        browser.PostAsync(PrintUrl(version), PrintBodyOf(version, purpose, unlinked));

    /// <summary>刷れた（201）ことを確かめ、応答（printId・printedAt・paper）を返す。</summary>
    protected static async Task<JsonNode> RecordPrintOkAsync(Browser browser, Rv version, string purpose = "referral", string[]? unlinked = null) =>
        await RecordPrintedAsync(await RecordPrintRawAsync(browser, version, purpose, unlinked));

    protected static async Task<JsonNode> RecordPrintedAsync(HttpResponseMessage response)
    {
        var (status, noStore) = (response.StatusCode, response.Headers.CacheControl?.NoStore);
        var json = await ReadAsync(response);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.True(noStore == true, "紙の中身の応答に no-store がない");
        foreach (var name in new[] { "printId", "printedAt", "paper" }) Assert.True(json[name] is not null, $"印刷の応答に {name} がない");
        return json;
    }

    protected async Task<JsonObject[]> RecordPrintRowsAsync(string versionId) =>
        [.. JsonNode.Parse((string)(await ScalarAdminAsync($"SELECT coalesce(json_agg(to_jsonb(x) ORDER BY x.printed_at, x.id), '[]')::text FROM {PrintTable} x WHERE x.version_id = @v", ("v", Guid.Parse(versionId))))!)!
            .AsArray().Select(r => r!.AsObject())];

    /// <summary>その印刷に残った「刷ったときに生きていた結び付け」。(報告, 結び付け) の並び。</summary>
    protected async Task<(string Report, string Link)[]> PrintedLinksAsync(JsonNode printed) =>
        [.. JsonNode.Parse((string)(await ScalarAdminAsync($"SELECT coalesce(json_agg(json_build_array(x.lab_report_id, x.lab_link_id) ORDER BY x.lab_report_id), '[]')::text FROM {PrintLinkTable} x WHERE x.print_id = @p",
            ("p", Guid.Parse((string)printed["printId"]!))))!)!.AsArray().Select(r => ((string)r![0]!, (string)r[1]!))];

    protected static (string Report, string Link)[] LinkRows(params (string Report, Guid Link)[] rows) =>
        [.. rows.Select(r => (r.Report, r.Link.ToString())).OrderBy(r => Guid.Parse(r.Report).ToString(), StringComparer.Ordinal)];

    protected async Task<string> LinkIdAsync(string report, int linkNo) =>
        ((Guid)(await ScalarAdminAsync("SELECT id FROM orders.lab_result_link WHERE report_id = @r AND link_no = @n", ("r", Guid.Parse(report)), ("n", linkNo)))!).ToString();

    /// <summary>印刷の2つの表の全列（その医療機関）。</summary>
    protected Task<string> RecordPrintsAsync(World w) => DocumentsFingerprintAsync(w.Tenant, PrintTable, PrintLinkTable);

    protected async Task<long> RecordPrintDeniedAsync(World w, Rv version, string? purpose = null) => await CountAsync("""
        SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'output.printed' AND outcome = 'denied' AND target_id = @r AND (@u::text IS NULL OR purpose = @u::text)
        """, ("t", w.Tenant), ("r", Guid.Parse(version.RecordId)), ("u", purpose is null ? DBNull.Value : purpose));

    /// <summary>
    /// 記録の印刷が止まることの確かめの形：状態と符号、応答は符号（と、順6だけ <c>quotationIds</c>）だけ、印刷の2つの表の行も「刷った」監査も増えない。
    /// 操作は関数で受け取る（始まった要求を渡すと、前の数と競合するため）。
    /// </summary>
    protected async Task StopsAsync(World w, string code, Func<Task<HttpResponseMessage>> action, string[]? quotationIds = null, HttpStatusCode? status = null)
    {
        var (rows, audits) = (await RecordPrintsAsync(w), await DoneAsync(w, "output.printed"));
        var expected = status ?? (code == QuotationUnreadable ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Conflict);
        var (raw, json) = await FailAsync(await action(), expected, code);
        foreach (var word in HiddenInStops) Assert.False(Regex.Unescape(raw).Contains(word, StringComparison.Ordinal), $"{code} の応答に {word} がある：{raw}");
        Assert.True(rows == await RecordPrintsAsync(w), $"{code} で止めたのに、印刷の行が変わった");
        Assert.Equal(audits, await DoneAsync(w, "output.printed"));
        if (quotationIds is null) Assert.DoesNotContain("quotationIds", raw, StringComparison.OrdinalIgnoreCase);
        else Assert.Equal(quotationIds.Order(StringComparer.Ordinal), json["quotationIds"]!.AsArray().Select(x => (string)x!).Order(StringComparer.Ordinal));
    }

    /// <summary>C が刷ろうとすると、未確認で止まる（当たる引用はちょうど <paramref name="quotes"/>）。</summary>
    protected async Task StopsUnreviewedAsync(World w, Browser doctor, Rv version, params Src[] quotes)
    {
        var ids = new List<string>();
        foreach (var quote in quotes) ids.Add(await QuotationIdAsync(version, quote));
        await StopsAsync(w, Unreviewed, () => RecordPrintRawAsync(doctor, version), [.. ids]);
    }

    protected async Task<string> QuotationIdAsync(Rv version, Src source) => (string)(await QuoteRowAsync(VersionTable, source.Id, version.VersionId))["id"]!;

    /// <summary>1つの版の読み（画面が刷る前の窓で使う）。</summary>
    protected static async Task<JsonNode> ReadVersionAsync(Browser browser, Rv version) => await ReadAsync(await browser.GetAsync($"{version.Api}/{version.RecordId}/versions/{version.VersionId}"));

    /// <summary>1つの版の読みの、その引用の (sourceState, sameSpecimenUnlinkExists)。</summary>
    protected static async Task<(string State, bool Unlinked)> QuoteStateAsync(Browser doctor, Rv version, Src source)
    {
        var quote = QuoteOf(QuotesOf(await ReadVersionAsync(doctor, version)), source);
        Assert.True(quote["sameSpecimenUnlinkExists"] is not null, "医師の版の読みの検査結果の引用に sameSpecimenUnlinkExists がない");
        return ((string)quote["sourceState"]!, (bool)quote["sameSpecimenUnlinkExists"]!);
    }

    // ---------- 取消の知らせ ----------

    /// <summary>読んでいる医師に出ている、その報告・その結び付けの取消の知らせ。出ていなければ null。</summary>
    protected static async Task<JsonObject?> NoticeAsync(Browser browser, string report, int linkNo = 1) =>
        Items(await PendingOkAsync(browser), "unlinkNotices").SingleOrDefault(n => (string)n["reportId"]! == report && (int)n["linkNo"]! == linkNo)?.AsObject();

    protected static async Task<JsonObject> NoticeOkAsync(Browser browser, string report, int linkNo = 1) =>
        await NoticeAsync(browser, report, linkNo) ?? throw new Xunit.Sdk.XunitException($"取消の知らせ（結び付け{linkNo}）が出ていない");

    protected static async Task<int> NoticeCountAsync(Browser browser) => (int)(await PendingCountOkAsync(browser))["unlinkNotices"]!;

    protected static JsonObject RemainingOf(JsonNode notice, string report) =>
        notice["remaining"]!.AsArray().Select(r => r!.AsObject()).SingleOrDefault(r => (string)r["reportId"]! == report) ?? throw new Xunit.Sdk.XunitException("remaining にその報告の行がない");

    /// <summary>recordVersions[]（A の側か、remaining の行の側）。</summary>
    protected static JsonObject[] VersionsOf(JsonNode node) =>
        [.. (node["recordVersions"] as JsonArray ?? throw new Xunit.Sdk.XunitException("取消の知らせに recordVersions がない")).Select(v => v!.AsObject())];

    protected static JsonObject VersionRowOf(JsonNode node, Rv version) =>
        VersionsOf(node).SingleOrDefault(v => (string)v["versionId"]! == version.VersionId) ?? throw new Xunit.Sdk.XunitException("recordVersions に、その版がちょうど1つない");

    protected static string[] InvolvementOf(JsonNode notice) =>
        [.. (notice["myInvolvement"] as JsonArray ?? throw new Xunit.Sdk.XunitException("取消の知らせに myInvolvement がない")).Select(x => (string)x!).Order(StringComparer.Ordinal)];

    /// <summary>copies[] を (目的, 最後の日, 自分の最後の日) で。</summary>
    protected static (string Purpose, string Last, string? Mine)[] CopiesOf(JsonNode version) =>
        [.. version["copies"]!.AsArray().Select(c => ((string)c!["purpose"]!, (string)c["lastPrintedOn"]!, (string?)c["myLastPrintedOn"])).OrderBy(c => c.Item1, StringComparer.Ordinal)];

    /// <summary>刷っただけの医師に出る知らせの形：確認していない扱いのまま、刷ったことだけで自分に出ている。</summary>
    protected static void AssertOnlyPrinted(JsonNode notice)
    {
        Assert.Equal([ByPrint], InvolvementOf(notice));
        Assert.True(notice.AsObject().ContainsKey("reviewedAt") && notice["reviewedAt"] is null, "刷っただけの医師の reviewedAt が null でない");
        foreach (var row in notice["remaining"]!.AsArray())
            Assert.Equal((false, false), ((bool)row!["reviewedByMe"]!, (bool)row["concernsMe"]!));
    }

    /// <summary>関わりのない医師：知らせが出ず、既読の口は 403 で、既読の行もできない。</summary>
    protected async Task AssertNotConcernedAsync(World w, Browser doctor, string report, int linkNo = 1)
    {
        Assert.Null(await NoticeAsync(doctor, report, linkNo));
        var before = await AckRowsAsync(w);
        await FailAsync(await UnlinkAckAsync(doctor, report, linkNo, w.P1), HttpStatusCode.Forbidden, "not-reviewer");
        Assert.Equal(before, await AckRowsAsync(w));
    }

    protected Task<long> AckRowsAsync(World w) => CountAsync("SELECT count(*) FROM orders.lab_result_unlink_ack WHERE tenant_id = @t", ("t", w.Tenant));

    /// <summary>刷った日を過去へ置く（追記だけの表なので、管理用の接続でトリガーを止めて直す。日の並びの場面の準備だけに使う）。</summary>
    protected Task SetPrintedAtAsync(JsonNode printed, DateTimeOffset at) => ExecAdminAsync(
        $"SET session_replication_role = replica; UPDATE {PrintTable} SET printed_at = @a WHERE id = @p", ("a", at.ToUniversalTime()), ("p", Guid.Parse((string)printed["printId"]!)));

    /// <summary>採取日も指示も A・X と違う別の報告 Y（2日前の採取）を、手で P1 に結び付ける。</summary>
    protected async Task<string> OtherSpecimenAsync(World w, string accession, string hba1c = "7.40")
    {
        await ImportOkAsync(w.Clerk, Batch(TwoItems(w.Q.C, accession, 1, hba1c, collected: DaysFrom(w.Today, -2), reported: Yesterday(w.Q.C), viaOrder: false)));
        var report = await ReportIdAsync(w.Q.C, accession);
        AssertSuccess(await LinkSeeingUnlinksAsync(w.Clerk, report, w.P1, await DemographicsVersionOfAsync(w.Clerk, w.P1), reviewer: w.Q.C.S.PhysicianStaff.StaffId));
        return report;
    }

    /// <summary>
    /// 報告の今の値を確認し、電話で連絡する対応（担当は看護師）を指示する（対応の一覧に載る報告を作るため）。
    /// 同じ医療機関で2件目を指示するときは、1件目が返した種類の ID を渡す（種類の符号は医療機関に1つ）。
    /// </summary>
    protected async Task<Guid> ReviewAndInstructAsync(World w, Browser doctor, string report, Guid? existingKind = null)
    {
        await ReviewCurrentOkAsync(doctor, report, w.P1);
        var kind = existingKind ?? Guid.NewGuid();
        if (existingKind is null) await ExecAdminAsync("""
            INSERT INTO orders.lab_followup_kind (tenant_id, id, code, name, handling, assignee_role, active, display_order, updated_at, updated_by)
            VALUES (@t, @i, 'phone', '電話で連絡', 'contact', 'nurse', true, 1, now(), @s)
            """, ("t", w.Tenant), ("i", kind), ("s", Guid.Parse(w.DoctorId)));
        var review = (Guid)(await ScalarAdminAsync("SELECT id FROM orders.lab_result_review WHERE link_id = @l ORDER BY reviewed_at DESC LIMIT 1", ("l", await LiveLinkIdAsync(report))))!;
        await ReadAsync(await doctor.PostAsync($"{Reports}/{report}/follow-ups", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = w.P1, ["linkNo"] = await LiveLinkNoAsync(report), ["reviewId"] = review.ToString(),
            ["resultIds"] = new JsonArray((await CurrentResultIdsAsync(report)).Select(id => (JsonNode?)id).ToArray()), ["kindId"] = kind.ToString(),
            ["memo"] = null, ["encounterId"] = null, ["completeAtVisit"] = false, ["occurredAt"] = null, ["note"] = null,
        }));
        return kind;
    }

    /// <summary>P1 のどの報告にも関わっていない、新しい医師。n は 71〜79。</summary>
    protected async Task<(Browser Browser, string Id)> AnotherDoctorAsync(World w, int n)
    {
        var (browser, staff) = await StaffOfAsync(w.Q.S.Tenant, Role.Physician, n);
        return (browser, staff.StaffId.ToString());
    }
}
