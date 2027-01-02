using System.Globalization;
using System.Text.Json.Nodes;
using Zero.SyntheticData;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// #307 の受入試験：往復（T-C1）、列の網羅（T-C2）、独自の拡張・コード体系が2つだけ（T-D1）、知らない拡張を拒む（T-D3）、
/// 操作の順番を乱数で変えても往復が成り立つ（T-S1。design-and-verification.md 3.5）。設計メモ docs/specs/fhir-interchange.md v0.3 の 4.3・5.4・8節・9.1。
/// 実装より先に qa が書いた。実装の PR で Status=Pending を外す。
/// 往復の比べは、書き出しと読み直しが同じように誤る不具合を見つけられないので、比べる相手は「書き出す前のスナップショット」でなく DB の保存の形の行にした（10節）。
/// </summary>
[Trait("Issue", "307")]
public sealed class Issue307RoundTripAcceptanceTests : Issue307InterchangeTestBase
{
    // ---------- T-C1：往復（検証の試験の2） ----------

    [Fact]
    [Trait("Req", "T-C1")]
    public async Task AC_roundtrip_T_C1_every_matching_item_round_trips_for_every_patient()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        foreach (var p in new[] { s.P1, s.P2, s.P3, s.P4 })
            await AssertRoundTripMatchesDatabaseAsync(folder, p);
    }

    [Fact]
    [Trait("Req", "T-C1")]
    public async Task AC_roundtrip_T_C1_items_not_exported_appear_nowhere_in_the_export()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var texts = ExportTexts(folder); // 生の本文でなく JSON の文字列の値と base64 を戻した文字列で探す（セキュリティレビューの必須 S1）
        var tenant = ("t", (object)s.S.Tenant.Id);

        var hidden = new List<string>();
        hidden.AddRange((await RowsAsync("SELECT registration_request_id AS v FROM patients.patient WHERE tenant_id = @t", tenant)).Select(r => S(r["v"])));
        hidden.AddRange((await RowsAsync("SELECT create_request_id AS v FROM records.clinical_record WHERE tenant_id = @t", tenant)).Select(r => S(r["v"])));
        hidden.AddRange((await RowsAsync("SELECT id AS v FROM records.record_version WHERE tenant_id = @t", tenant)).Select(r => S(r["v"])));
        hidden.AddRange((await RowsAsync("SELECT finalize_request_id AS v FROM records.record_version WHERE tenant_id = @t", tenant)).Select(r => S(r["v"])));
        hidden.AddRange((await RowsAsync("SELECT void_request_id AS v FROM records.record_voiding WHERE tenant_id = @t", tenant)).Select(r => S(r["v"])));
        hidden.AddRange((await RowsAsync("SELECT voided_version_id AS v FROM records.record_voiding WHERE tenant_id = @t", tenant)).Select(r => S(r["v"])));
        hidden.AddRange((await RowsAsync("SELECT id AS v FROM patients.correction_review_acknowledgement WHERE tenant_id = @t", tenant)).Select(r => S(r["v"])));
        hidden.Add(s.S.Tenant.Id.ToString("D"));
        Assert.True(hidden.Count >= 1 + 4 + 5 + 7 + 7 + 2 + 2, $"場面の前提が崩れた（{hidden.Count}）");
        foreach (var value in hidden)
            AssertNowhereInExport(texts, value, "書き出さない ID", StringComparison.OrdinalIgnoreCase);
        AssertFoundInExport(texts, "架空の理由：氏名の誤記"); // 対照：書き出す日本語は同じ集め方で見つかる
        foreach (var marker in new[] { VoidedBodyMarker, VoidedAfterCorrectionMarker, DraftOnlyMarker, CorrectionDraftMarker })
            AssertNowhereInExport(texts, marker, "取消した記録・下書きの本文");
        // 読みの鍵（name_kana_key）は書き出さない（文字列の値として丸ごと一致するものがない）。
        // 空白のないカナ（P3）は読みの鍵がカナと同じ文字列になり、カナとして正しく書き出されるので、カナと違う鍵だけを探す
        foreach (var key in (await RowsAsync("SELECT DISTINCT name_kana_key AS v FROM patients.demographics_version WHERE tenant_id = @t AND name_kana_key <> name_kana", tenant)).Select(r => S(r["v"])))
            Assert.DoesNotContain(key, texts);
    }

    [Fact]
    [Trait("Req", "T-C1")]
    public async Task AC_roundtrip_T_C1_two_exports_of_the_same_database_have_identical_ids_and_entry_order()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var first = await ExportFhirOkAsync(s.S.Tenant);
        var second = await ExportFhirOkAsync(s.S.Tenant);
        foreach (var p in new[] { s.P1, s.P2, s.P3, s.P4 })
        {
            Assert.Equal(Shape(BundleOf(first, p.Id)), Shape(BundleOf(second, p.Id)));
        }

        static List<string> Shape(JsonNode bundle) => Entries(bundle)
            .Select(e => $"{(string?)e["fullUrl"]}|{(string?)e["resource"]!["resourceType"]}|{(string?)e["resource"]!["id"]}|{(string?)e["resource"]?["meta"]?["versionId"]}")
            .ToList();
    }

    /// <summary>
    /// 読み直した値を DB の保存の形の行と、項目ごとに比べる（5.4 の「一致」）。T-S1 も使う。
    /// 5.4 の「一致」の行と1行ずつ突き合わせた（コードレビューの必須1）：患者ID・患者番号・氏名・カナ・生年月日・性別・郵便番号・住所・電話（全部の版）、
    /// 版の番号・版の行のID・版の種類・訂正の理由・記録日時・記録者、印（印の行のID・相手・世代・理由・付けた人と日時）と外した記録（理由・外した人と日時）、
    /// 記録ID・患者・受付・記録の種類・作成者・作成日時・記録の文脈、確定した版の番号・S/O/A/P・診療日時・確定日時・確定者・確定時点の患者の版・訂正の理由・置き換えた版の番号、
    /// 版の行と取消の行の record_id・patient_id・author、取消（取消した版の番号・理由・日時・取消した職員）。
    /// 氏名とカナの分け目は、列がまだ DB にないので比べない（4.4。列ができたら T-C2 が一覧への追加を求め、ここにも足す）。
    /// </summary>
    private async Task AssertRoundTripMatchesDatabaseAsync(string folder, Registered patient, string because = "")
    {
        var read = ReadOk(RawBundle(folder, patient.Id));
        var snapshot = read.Patient!;
        Assert.Equal(patient.Id, InterchangeReflection.Str(snapshot, "PatientId"));
        Assert.Equal(patient.Number, InterchangeReflection.Str(snapshot, "PatientNumber"));

        var rows = await DemographicsRowsAsync(patient.Id);
        var versions = InterchangeReflection.List(snapshot, "Versions");
        Assert.True(rows.Count == versions.Count, $"版の数 {because}");
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var v = versions[i];
            var at = $"版 {i + 1} {because}";
            Assert.True((int)row["version"]! == (int)InterchangeReflection.Get(v, "Version")!, at);
            Assert.True(S(row["id"]) == InterchangeReflection.Str(v, "VersionRowId"), at);
            Assert.True(InterchangeReflection.Code(row["change_kind"]) == InterchangeReflection.Code(InterchangeReflection.Get(v, "ChangeKind")), at);
            Assert.True(S(row["name"]) == InterchangeReflection.Str(v, "Name"), at);
            Assert.True(S(row["name_kana"]) == InterchangeReflection.Str(v, "NameKana"), at);
            Assert.True(S(row["birth_date"]) == ((DateOnly)InterchangeReflection.Get(v, "BirthDate")!).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), at);
            Assert.True(InterchangeReflection.Code(row["sex"]) == InterchangeReflection.Code(InterchangeReflection.Get(v, "Sex")), at);
            Assert.True(S(row["postal_code"]) == (InterchangeReflection.Str(v, "PostalCode7") ?? ""), at);
            Assert.True(S(row["address"]) == (InterchangeReflection.Str(v, "Address") ?? ""), at);
            Assert.True(S(row["phone"]) == (InterchangeReflection.Str(v, "Phone") ?? ""), at);
            Assert.True(S(row["reason"]) == (InterchangeReflection.Str(v, "Reason") ?? ""), at);
            Assert.True(At(row["recorded_at"]) == (DateTimeOffset)InterchangeReflection.Get(v, "RecordedAt")!, at);
            Assert.True(S(row["recorded_by"]) == InterchangeReflection.Str(v, "RecordedBy"), at);
        }

        var links = await LinkRowsAsync(patient.Id);
        var readLinks = InterchangeReflection.List(snapshot, "Links");
        Assert.True(links.Count == readLinks.Count, $"印の数 {because}");
        // 5.4 の「同一人物の疑いの印（印の行のID・相手・世代・理由・付けた人と日時）と外した記録（理由・外した人と日時）」を1項目ずつ
        // （コードレビューの必須1。相手の取り違え〈patient_low・patient_high のどちらが自分か〉は、全患者・T-S1 の全操作で落ちる）
        foreach (var row in links)
        {
            var link = readLinks.Single(l => InterchangeReflection.Str(l, "LinkId") == S(row["id"]));
            var other = S(row["patient_low"]) == patient.Id ? S(row["patient_high"]) : S(row["patient_low"]);
            Assert.True(other != patient.Id, $"場面の前提：印の片方が自分 {because}");
            Assert.True(other == InterchangeReflection.Str(link, "Other"), $"印の相手 {because}");
            Assert.True((int)row["generation"]! == (int)InterchangeReflection.Get(link, "Generation")!, $"印の世代 {because}");
            Assert.True(S(row["reason"]) == InterchangeReflection.Str(link, "Reason"), $"印の理由 {because}");
            Assert.True(At(row["created_at"]) == (DateTimeOffset)InterchangeReflection.Get(link, "CreatedAt")!, $"印を付けた日時 {because}");
            Assert.True(S(row["created_by"]) == InterchangeReflection.Str(link, "CreatedBy"), $"印を付けた人 {because}");
            var removal = InterchangeReflection.Get(link, "Removal");
            Assert.True((row["removed_at"] is null) == (removal is null), $"外した記録 {because}");
            if (removal is not null)
            {
                Assert.True(S(row["removal_reason"]) == InterchangeReflection.Str(removal, "Reason"), $"外した理由 {because}");
                Assert.True(At(row["removed_at"]) == (DateTimeOffset)InterchangeReflection.Get(removal, "RemovedAt")!, $"外した日時 {because}");
                Assert.True(S(row["removed_by"]) == InterchangeReflection.Str(removal, "RemovedBy"), $"外した人 {because}");
            }
        }

        var recordRows = await RowsAsync("""
            SELECT r.* FROM records.clinical_record r
            WHERE r.patient_id = @p AND EXISTS (SELECT 1 FROM records.record_version v WHERE v.record_id = r.id)
            ORDER BY r.created_at, r.id
            """, ("p", Guid.Parse(patient.Id)));
        Assert.True(recordRows.Count == read.Records.Count, $"記録の数 {because}");
        for (var i = 0; i < recordRows.Count; i++)
        {
            var row = recordRows[i];
            var record = read.Records[i]; // 記録の作成の順（同じ時刻なら記録IDの順。4.4・5.1）
            var id = S(row["id"]);
            Assert.True(id == InterchangeReflection.Str(record, "RecordId"), $"記録の並び {because}");
            Assert.True(patient.Id == InterchangeReflection.Str(record, "PatientId"), because);
            Assert.True(S(row["record_context"]) == "encounter", $"場面の前提：受付のある記録だけ {because}"); // 記録の文脈は context.encounter があることから戻す（5.4）
            Assert.True(S(row["encounter_id"]) == InterchangeReflection.Str(record, "EncounterId"), because);
            Assert.True(InterchangeReflection.Code(row["record_type"]) == InterchangeReflection.Code(InterchangeReflection.Get(record, "RecordType")), because);
            Assert.True(S(row["author"]) == InterchangeReflection.Str(record, "Author"), because);
            Assert.True(At(row["created_at"]) == (DateTimeOffset)InterchangeReflection.Get(record, "CreatedAt")!, because);
            var voiding = await VoidingRowAsync(id);
            var readVoiding = InterchangeReflection.Get(record, "Voiding");
            Assert.True((voiding is null) == (readVoiding is null), $"取消 {id} {because}");
            if (voiding is not null)
            {
                Assert.True((int)voiding["voided_version_number"]! == (int)InterchangeReflection.Get(readVoiding!, "VoidedVersionNumber")!, because);
                Assert.True(S(voiding["reason"]) == InterchangeReflection.Str(readVoiding!, "Reason"), because);
                Assert.True(At(voiding["voided_at"]) == (DateTimeOffset)InterchangeReflection.Get(readVoiding!, "VoidedAt")!, because);
                Assert.True(S(voiding["voided_by"]) == InterchangeReflection.Str(readVoiding!, "VoidedBy"), because);
                // 取消の行の record_id・patient_id・author は記録の行の写し（5.4。読み直しは記録の行の値から作る）
                Assert.True(S(voiding["record_id"]) == InterchangeReflection.Str(record, "RecordId"), because);
                Assert.True(S(voiding["patient_id"]) == InterchangeReflection.Str(record, "PatientId"), because);
                Assert.True(S(voiding["author"]) == InterchangeReflection.Str(record, "Author"), because);
            }

            var versionRows = await RecordVersionRowsAsync(id);
            var readVersions = InterchangeReflection.List(record, "Versions");
            Assert.True(versionRows.Count == readVersions.Count, $"記録の版の数 {because}");
            for (var k = 0; k < versionRows.Count; k++)
            {
                var vr = versionRows[k];
                var v = readVersions[k];
                Assert.True((int)vr["version_number"]! == (int)InterchangeReflection.Get(v, "VersionNumber")!, because);
                // 置き換えた版の番号（supersedes_version_number）は、版の番号が1から欠けなく続くことから決まる（4.4 の Versions の決まり）
                Assert.True((vr["supersedes_version_number"] is null ? 0 : (int)vr["supersedes_version_number"]!) == (int)vr["version_number"]! - 1, $"場面の前提：一つ前の版を置き換える {because}");
                Assert.True(S(vr["correction_reason"]) == (InterchangeReflection.Str(v, "CorrectionReason") ?? ""), because);
                Assert.True(At(vr["clinical_at"]) == (DateTimeOffset)InterchangeReflection.Get(v, "ClinicalAt")!, because);
                Assert.True(At(vr["finalized_at"]) == (DateTimeOffset)InterchangeReflection.Get(v, "FinalizedAt")!, because);
                Assert.True(S(vr["finalized_by"]) == InterchangeReflection.Str(v, "FinalizedBy"), because);
                Assert.True((int)vr["patient_demographics_version"]! == (int)InterchangeReflection.Get(v, "PatientDemographicsVersion")!, because);
                // 版の行の record_id・patient_id・author は記録の行の写し（5.4）
                Assert.True(S(vr["record_id"]) == InterchangeReflection.Str(record, "RecordId"), because);
                Assert.True(S(vr["patient_id"]) == InterchangeReflection.Str(record, "PatientId"), because);
                Assert.True(S(vr["author"]) == InterchangeReflection.Str(record, "Author"), because);
                if (voiding is null) // 取消した記録の S/O/A/P は書き出さない（3.5 の甲2）
                {
                    Assert.True(S(vr["subjective"]) == InterchangeReflection.Str(v, "Subjective"), because);
                    Assert.True(S(vr["objective"]) == InterchangeReflection.Str(v, "Objective"), because);
                    Assert.True(S(vr["assessment"]) == InterchangeReflection.Str(v, "Assessment"), because);
                    Assert.True(S(vr["plan"]) == InterchangeReflection.Str(v, "Plan"), because);
                }
            }
        }
    }

    // ---------- T-C2：列の網羅（黙って落ちる項目を作らない） ----------

    /// <summary>
    /// 5.4 の表を、列ごとに「一致」か「書き出さない」で写したもの。列を足して一覧に載せ忘れると T-C2 が落ちる。
    /// 設計メモ 5.4 に名指しのない列（下の【5.4 にない】）は、設計メモ 12節の申し送り (1) のとおり設計メモに戻して分け方を書く必要がある。qa の仮の分け方を書いた。
    /// </summary>
    private static readonly Dictionary<string, string> ColumnTreatment = new(StringComparer.Ordinal)
    {
        // patients.patient
        ["patients.patient.id"] = "一致", ["patients.patient.patient_number"] = "一致", ["patients.patient.tenant_id"] = "書き出さない",
        ["patients.patient.registration_request_id"] = "書き出さない", ["patients.patient.duplicate_check"] = "書き出さない",
        ["patients.patient.registered_at"] = "書き出さない【5.4 にない。版1の記録日時と同じ値なので版1の Provenance.recorded で伝わる、と仮に分けた】",
        ["patients.patient.registered_by"] = "書き出さない【5.4 にない。版1の記録者と同じ値なので版1の Provenance.agent で伝わる、と仮に分けた】",
        // patients.demographics_version
        ["patients.demographics_version.id"] = "一致", ["patients.demographics_version.tenant_id"] = "書き出さない",
        ["patients.demographics_version.patient_id"] = "一致", ["patients.demographics_version.version"] = "一致",
        ["patients.demographics_version.change_kind"] = "一致", ["patients.demographics_version.name"] = "一致",
        ["patients.demographics_version.name_kana"] = "一致", ["patients.demographics_version.name_kana_key"] = "書き出さない（読み直しでカナから作り直す）",
        ["patients.demographics_version.birth_date"] = "一致", ["patients.demographics_version.sex"] = "一致",
        ["patients.demographics_version.postal_code"] = "一致", ["patients.demographics_version.address"] = "一致",
        ["patients.demographics_version.phone"] = "一致", ["patients.demographics_version.reason"] = "一致",
        ["patients.demographics_version.recorded_at"] = "一致", ["patients.demographics_version.recorded_by"] = "一致",
        // patients.identity_link・identity_link_removal
        ["patients.identity_link.id"] = "一致", ["patients.identity_link.tenant_id"] = "書き出さない",
        ["patients.identity_link.patient_low"] = "一致", ["patients.identity_link.patient_high"] = "一致",
        ["patients.identity_link.generation"] = "一致", ["patients.identity_link.reason"] = "一致",
        ["patients.identity_link.created_at"] = "一致", ["patients.identity_link.created_by"] = "一致",
        ["patients.identity_link_removal.link_id"] = "一致", ["patients.identity_link_removal.tenant_id"] = "書き出さない",
        ["patients.identity_link_removal.patient_low"] = "一致", ["patients.identity_link_removal.patient_high"] = "一致",
        ["patients.identity_link_removal.reason"] = "一致", ["patients.identity_link_removal.removed_at"] = "一致",
        ["patients.identity_link_removal.removed_by"] = "一致",
        // patients の ZERO の中だけの表
        ["patients.registration_dismissed_candidate.*"] = "書き出さない",
        ["patients.correction_review_acknowledgement.*"] = "書き出さない",
        ["patients.patient_number_counter.*"] = "書き出さない",
        // 患者番号を確かめた記録（#1643。fhir-interchange.md 5.4）：その環境にだけ意味がある。列を足したら分け方を決めるよう、列ごとに書く
        ["patients.patient_number_recovery.environment_event_id"] = "書き出さない", ["patients.patient_number_recovery.tenant_id"] = "書き出さない",
        ["patients.patient_number_recovery.previous_body"] = "書き出さない", ["patients.patient_number_recovery.card_body"] = "書き出さない",
        ["patients.patient_number_recovery.paper_body"] = "書き出さない", ["patients.patient_number_recovery.previous_environment_body"] = "書き出さない",
        ["patients.patient_number_recovery.new_body"] = "書き出さない", ["patients.patient_number_recovery.confirmed_by"] = "書き出さない",
        ["patients.patient_number_recovery.confirmed_at"] = "書き出さない",
        // 背景の台帳（この設計の範囲外。11節）
        ["patients.allergy_entry_version.*"] = "書き出さない（範囲外）",
        ["patients.background_entry.*"] = "書き出さない（範囲外）",
        ["patients.background_section_event.*"] = "書き出さない（範囲外）",
        ["patients.medical_history_entry_version.*"] = "書き出さない（範囲外）",
        ["patients.outside_medication_entry_version.*"] = "書き出さない（範囲外）",
        // 保険の記録（#90。Coverage への変換は FHIR の書き出しを作るチケットで足す。insurance.md 12節の5）
        ["patients.insurance.*"] = "書き出さない（範囲外）",
        ["patients.insurance_version.*"] = "書き出さない（範囲外）",
        ["patients.insurance_verification.*"] = "書き出さない（範囲外）",
        ["patients.insurance_review_acknowledgement.*"] = "書き出さない（範囲外）",
        // records.clinical_record
        ["records.clinical_record.id"] = "一致", ["records.clinical_record.tenant_id"] = "書き出さない",
        ["records.clinical_record.patient_id"] = "一致", ["records.clinical_record.record_context"] = "一致",
        ["records.clinical_record.encounter_id"] = "一致", ["records.clinical_record.record_type"] = "一致",
        ["records.clinical_record.author"] = "一致", ["records.clinical_record.created_at"] = "一致",
        ["records.clinical_record.create_request_id"] = "書き出さない",
        ["records.clinical_record.rewrite_of_patient_id"] = "書き出さない", ["records.clinical_record.rewrite_of_record_id"] = "書き出さない",
        // 追記の元を指す列（#548）：追記は FHIR の読みから除く（record-addenda.md 12節の3、fhir-interchange.md 5.4）
        ["records.clinical_record.addendum_of_record_id"] = "書き出さない（範囲外）", ["records.clinical_record.addendum_of_version_id"] = "書き出さない（範囲外）",
        ["records.clinical_record.addendum_of_version_number"] = "書き出さない（範囲外）",
        // records.record_version
        ["records.record_version.id"] = "書き出さない", ["records.record_version.tenant_id"] = "書き出さない",
        ["records.record_version.record_id"] = "一致", ["records.record_version.patient_id"] = "一致",
        ["records.record_version.version_number"] = "一致", ["records.record_version.supersedes_version_id"] = "書き出さない",
        ["records.record_version.supersedes_version_number"] = "一致", ["records.record_version.correction_reason"] = "一致",
        ["records.record_version.subjective"] = "一致（取消した記録は書き出さない）", ["records.record_version.objective"] = "一致（取消した記録は書き出さない）",
        ["records.record_version.assessment"] = "一致（取消した記録は書き出さない）", ["records.record_version.plan"] = "一致（取消した記録は書き出さない）",
        ["records.record_version.clinical_at"] = "一致", ["records.record_version.last_drafted_at"] = "書き出さない",
        ["records.record_version.author"] = "一致", ["records.record_version.finalized_at"] = "一致",
        ["records.record_version.finalized_by"] = "一致", ["records.record_version.patient_demographics_version"] = "一致",
        ["records.record_version.finalized_from_revision"] = "書き出さない", ["records.record_version.finalize_request_id"] = "書き出さない",
        // records.record_voiding
        ["records.record_voiding.record_id"] = "一致", ["records.record_voiding.tenant_id"] = "書き出さない",
        ["records.record_voiding.patient_id"] = "一致", ["records.record_voiding.author"] = "一致",
        ["records.record_voiding.voided_version_id"] = "書き出さない", ["records.record_voiding.voided_version_number"] = "一致",
        ["records.record_voiding.reason"] = "一致", ["records.record_voiding.voided_by"] = "一致",
        ["records.record_voiding.voided_at"] = "一致", ["records.record_voiding.void_request_id"] = "書き出さない",
        // 栄養指導の記録（#538）：FHIR の往復変換の読みは医師の SOAP だけを返す（nutrition-records.md 4.3 の表の IFhirInterchangeRecordReads・範囲の外。
        // 変換は往復変換のチケットで足す。同 15節）。種類の列は医師の SOAP では NULL で、栄養指導の記録の版の列も医師の SOAP では NULL（版のトリガー）
        ["records.clinical_record.nutrition_request_id"] = "書き出さない（栄養指導の記録だけの列。#538）",
        ["records.clinical_record.nutrition_requested_by"] = "書き出さない（栄養指導の記録だけの列。#538）",
        ["records.record_version.guidance_minutes"] = "書き出さない（栄養指導の記録だけの列。#538）",
        ["records.record_version.guidance_form"] = "書き出さない（栄養指導の記録だけの列。#538）",
        ["records.nutrition_record_read.*"] = "書き出さない（栄養指導の記録の既読。#538）",
        ["records.nutrition_record_void_ack.*"] = "書き出さない（栄養指導の記録の取消の確かめ。#538）",
        // 下書き（確定した記録でない）
        ["records.record_draft.*"] = "書き出さない",
        ["records.record_draft_discard.*"] = "書き出さない",
        ["records.record_draft_quotation.*"] = "書き出さない",
        // 確定した版の引用（#535。fhir-interchange.md 5.3・5.4、record-quotations.md 6.5）：引用の行としては書き出さない（全量書き出しが受け持つ）。
        // 値と出所の写しは O の文の後に1件1行の文で出るが、読み直しで列の値には戻らない。列を足したら分け方を決めるよう、表ごとでなく列ごとに書く
        ["records.record_version_quotation.id"] = "書き出さない", ["records.record_version_quotation.tenant_id"] = "書き出さない",
        ["records.record_version_quotation.version_id"] = "書き出さない", ["records.record_version_quotation.record_id"] = "書き出さない",
        ["records.record_version_quotation.patient_id"] = "書き出さない", ["records.record_version_quotation.section"] = "書き出さない",
        ["records.record_version_quotation.position"] = "書き出さない（O の文の中の並びの順にだけ使う）",
        ["records.record_version_quotation.source_kind"] = "書き出さない", ["records.record_version_quotation.source_id"] = "書き出さない",
        ["records.record_version_quotation.preinterview_version_id"] = "書き出さない", ["records.record_version_quotation.lab_report_id"] = "書き出さない",
        ["records.record_version_quotation.lab_link_id"] = "書き出さない", ["records.record_version_quotation.lab_result_version"] = "書き出さない",
        ["records.record_version_quotation.item_name"] = "書き出さない（O の文に写して出す）",
        ["records.record_version_quotation.value_text"] = "書き出さない（O の文に写して出す）",
        ["records.record_version_quotation.unit"] = "書き出さない（O の文に写して出す）",
        ["records.record_version_quotation.measured_at"] = "書き出さない（O の文に分までを写して出す）",
        ["records.record_version_quotation.collected_on"] = "書き出さない（O の文に写して出す）",
        ["records.record_version_quotation.recorded_by"] = "書き出さない（O の文に職員の ID で写して出す）",
        ["records.record_version_quotation.quoted_at"] = "書き出さない", ["records.record_version_quotation.quoted_by"] = "書き出さない",
        // 記録の版を刷った事実と、そのときの検査結果の結び付け（#550 の D。documents.md 7.4.4）：記録の中身でなく、出力の記録。全量書き出しが受け持つ
        ["records.record_version_print.*"] = "書き出さない（記録を刷った事実。#550）",
        ["records.record_version_print_lab_link.*"] = "書き出さない（記録を刷った事実。#550）",
        // 予診（測定値・聞き取り）と測定の項目の台帳（この設計の範囲外。11節。#531）
        ["records.measurement_item.*"] = "書き出さない（範囲外）",
        ["records.measurement_item_change.*"] = "書き出さない（範囲外）",
        ["records.preinterview.*"] = "書き出さない（範囲外）",
        ["records.preinterview_version.*"] = "書き出さない（範囲外）",
        ["records.preinterview_measurement.*"] = "書き出さない（範囲外）",
        ["records.preinterview_voiding.*"] = "書き出さない（範囲外）",
        // 記録のひな形（患者の記録でない設定。#547）
        ["records.record_template.*"] = "書き出さない（範囲外）",
        ["records.record_template_item.*"] = "書き出さない（範囲外）",
        ["records.record_template_choice.*"] = "書き出さない（範囲外）",
    };

    [Fact]
    [Trait("Req", "T-C2")]
    public async Task AC_roundtrip_T_C2_every_column_of_patients_and_records_tables_is_classified_as_matching_or_not_exported()
    {
        // 移行済みの DB の表（パーティションの子と、移行の履歴の表は除く）の列をすべて。名前で絞らない
        var columns = (await RowsAsync("""
            SELECT c.table_schema || '.' || c.table_name || '.' || c.column_name AS col
            FROM information_schema.columns c
            JOIN pg_namespace n ON n.nspname = c.table_schema
            JOIN pg_class k ON k.relname = c.table_name AND k.relnamespace = n.oid
            WHERE c.table_schema IN ('patients', 'records') AND k.relkind IN ('r', 'p') AND NOT k.relispartition
              AND c.table_name <> '__ef_migrations_history'
            ORDER BY 1
            """)).Select(r => S(r["col"])).ToList();
        Assert.Contains("records.record_version.subjective", columns); // 集め方が壊れて何も見ずに通るのを防ぐ
        Assert.True(columns.Count > 100, $"列の数 {columns.Count}");

        var missing = columns.Where(c => !ColumnTreatment.ContainsKey(c) && !ColumnTreatment.ContainsKey(c[..c.LastIndexOf('.')] + ".*")).ToList();
        Assert.True(missing.Count == 0, $"5.4 の一覧に載っていない列（設計メモに戻して分け方を書く）：{string.Join("、", missing)}");
        var stale = ColumnTreatment.Keys.Where(k => k.EndsWith(".*", StringComparison.Ordinal)
            ? !columns.Any(c => c.StartsWith(k[..^1], StringComparison.Ordinal))
            : !columns.Contains(k)).ToList();
        Assert.True(stale.Count == 0, $"一覧にあるが DB にない列（一覧を直す）：{string.Join("、", stale)}");
    }

    // ---------- T-D1・T-D3：独自の拡張・コード体系（範囲と形の2） ----------

    [Fact]
    [Trait("Req", "T-D1")]
    public async Task AC2_T_D1_only_the_two_own_definitions_and_existing_namespaces_appear_under_the_canonical_base()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            Zero.Kernel.Fhir.ZeroFhirNamespaces.PatientNumber, InterchangeReflection.ChangeKindSystem, InterchangeReflection.SuspicionExtension,
        };
        var ownExtensions = new HashSet<string>(StringComparer.Ordinal);
        var ownSystems = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(folder, "bundles")))
            Collect(JsonNode.Parse(File.ReadAllText(file))!, ownExtensions, ownSystems);

        Assert.Equal([InterchangeReflection.SuspicionExtension], ownExtensions);
        Assert.Empty(ownSystems.Except(allowed));
        Assert.Contains(InterchangeReflection.ChangeKindSystem, ownSystems);
        Assert.Contains(Zero.Kernel.Fhir.ZeroFhirNamespaces.PatientNumber, ownSystems);
    }

    /// <summary>拡張の url（入れ子の部分の拡張の相対の名前を除く）と、system の値のうち Base で始まるものを集める。</summary>
    private static void Collect(JsonNode? node, HashSet<string> extensions, HashSet<string> systems)
    {
        var baseUrl = InterchangeReflection.Base;
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    if (key is "extension" or "modifierExtension" && value is JsonArray arr)
                        foreach (var ext in arr)
                            if ((string?)ext?["url"] is { } url && url.StartsWith(baseUrl, StringComparison.Ordinal)) extensions.Add(url);
                    if (key == "system" && value is JsonValue v && (string?)v is { } system && system.StartsWith(baseUrl, StringComparison.Ordinal)) systems.Add(system);
                    Collect(value, extensions, systems);
                }

                break;
            case JsonArray array:
                foreach (var item in array) Collect(item, extensions, systems);
                break;
        }
    }

    [Fact]
    [Trait("Req", "T-D3")]
    public async Task AC2_T_D3_reader_rejects_unknown_own_extensions_and_code_systems_instead_of_dropping_them()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);

        AssertRejected(Tamper(raw, b => AddExtension(b["entry"]![4]!["resource"]!, InterchangeReflection.StructureDefinition("registration-request-id"))), "extension");
        AssertRejected(Tamper(raw, b => AddExtension(b["entry"]![4]!["resource"]!, "http://example.invalid/fhir/StructureDefinition/other")), "extension");
        AssertRejected(Tamper(raw, b => b["entry"]![1]!["resource"]!["activity"]!["coding"]!.AsArray()
            .Add(new JsonObject { ["system"] = InterchangeReflection.CodeSystem("unknown-kind"), ["code"] = "x" })), "activity");
        // 版の種類のコード体系に知らない符号
        AssertRejected(Tamper(raw, b => b["entry"]![1]!["resource"]!["activity"]!["coding"]!.AsArray()
            .Single(c => (string?)c!["system"] == InterchangeReflection.ChangeKindSystem)!["code"] = "duplicate_check"), "activity");
    }

    private static void AddExtension(JsonNode resource, string url)
    {
        var obj = resource.AsObject();
        if (obj["extension"] is not JsonArray arr) obj["extension"] = arr = [];
        arr.Add(new JsonObject { ["url"] = url, ["valueString"] = "架空" });
    }

    // ---------- T-S1：順番を変えても成り立つか（design-and-verification.md 3.5） ----------

    private static readonly string[] SeedNames = [SyntheticPatientCatalog.P1Name, SyntheticPatientCatalog.P3Name, SyntheticPatientCatalog.P2Name];
    private static readonly string[] SeedKanas = [SyntheticPatientCatalog.P1Kana, SyntheticPatientCatalog.P3Kana, SyntheticPatientCatalog.P2Kana];
    private static readonly string[] SeedSexes = ["male", "female", "other"];

    private enum Op { ContactCorrection, IdentityCorrection, Link, Unlink, NewRecord, CorrectRecord, VoidRecord }

    /// <summary>
    /// 種 307 で、患者の訂正・印・外す・記録の確定・訂正・取消を乱数で並べた列を流し、操作のたびに書き出して、全患者の往復が DB の保存の形と一致し、
    /// 取消した記録の本文がどこにも出ないことを確かめる。落ちたら種と操作の列（種類と順番だけ。値は出さない）を失敗の文に出す。
    /// 検証器（誤り0件）は T-P4 が同じ場面の書き出しで確かめる（ここでは操作ごとに検証器を回さない：パッケージの読み込みが重いため。PR 本文に書いた）。
    /// </summary>
    [Theory]
    [Trait("Req", "T-S1")]
    [InlineData(307)]
    [InlineData(20261210)]
    public async Task AC_roundtrip_T_S1_round_trip_holds_after_every_operation_in_random_order_seed(int seed)
    {
        var s = await SetUpReceptionAsync();
        var random = new Random(seed);
        var patients = new List<Registered>();
        for (var i = 0; i < 3; i++)
            patients.Add(await RegisterOkAsync(s.Clerk, Body(SeedNames[i], SeedKanas[i], $"198{i}-02-2{i + 5}", SeedSexes[i], SyntheticPatientCatalog.P1Postal, SyntheticPatientCatalog.P4Address, $"000-0000-000{i}")));
        var encounters = new Dictionary<string, string>();
        foreach (var p in patients) encounters[p.Id] = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var live = new List<(string Patient, string Record, string LatestVersion)>();
        var activeLinks = new List<(string Patient, string Link)>();
        var voidedMarkers = new List<string>();
        var done = new List<string>();

        for (var step = 0; step < 14; step++)
        {
            var op = (Op)random.Next(Enum.GetValues<Op>().Length);
            var p = patients[random.Next(patients.Count)];
            switch (op)
            {
                case Op.ContactCorrection:
                    await CorrectPatientOkAsync(s.Clerk, p.Id, postalCode: $"{random.Next(100, 999)}{random.Next(1000, 9999)}", phone: $"000-2222-{random.Next(1000, 9999)}");
                    break;
                case Op.IdentityCorrection:
                    await CorrectPatientOkAsync(s.Clerk, p.Id, birthDate: $"19{random.Next(50, 99)}-0{random.Next(1, 9)}-1{random.Next(0, 9)}", reason: $"架空の理由：試験の訂正 {step}");
                    break;
                case Op.Link:
                {
                    var other = patients.FirstOrDefault(o => o.Id != p.Id && !activeLinks.Any(l => l.Patient == p.Id || l.Patient == o.Id));
                    if (other.Id is null) { op = Op.ContactCorrection; goto case Op.ContactCorrection; }
                    activeLinks.Add((p.Id, await LinkOkAsync(s.Clerk, p.Id, other.Id, $"架空の理由：疑い {step}")));
                    activeLinks.Add((other.Id, activeLinks[^1].Link));
                    break;
                }

                case Op.Unlink:
                {
                    if (activeLinks.Count == 0) { op = Op.NewRecord; goto case Op.NewRecord; }
                    var (owner, link) = activeLinks[0];
                    await UnlinkOkAsync(s.Clerk, owner, link, $"架空の理由：別人 {step}");
                    activeLinks.RemoveAll(l => l.Link == link);
                    break;
                }

                case Op.NewRecord:
                {
                    var (recordId, versionId) = await FinalizedRecordAsync(s.Physician, encounters[p.Id], p.Id, $"架空S{step}本文{seed}", "", $"架空A{step}", "");
                    live.Add((p.Id, recordId, versionId));
                    break;
                }

                case Op.CorrectRecord:
                {
                    if (live.Count == 0) { op = Op.NewRecord; goto case Op.NewRecord; }
                    var index = random.Next(live.Count);
                    var (pid, recordId, latest) = live[index];
                    var next = await CorrectOkAsync(s.Physician, recordId, pid, encounters[pid], latest, $"架空の理由：訂正 {step}", $"架空S{step}訂正{seed}");
                    live[index] = (pid, recordId, next);
                    break;
                }

                case Op.VoidRecord:
                {
                    if (live.Count == 0) { op = Op.NewRecord; goto case Op.NewRecord; }
                    var index = random.Next(live.Count);
                    var (pid, recordId, latest) = live[index];
                    voidedMarkers.AddRange((await RecordVersionRowsAsync(recordId)).Select(r => S(r["subjective"])));
                    await VoidOkAsync(s.Physician, recordId, pid, encounters[pid], latest, $"架空の理由：取消 {step}");
                    live.RemoveAt(index);
                    break;
                }
            }

            done.Add(op.ToString());
            var because = $"種 {seed.ToString(CultureInfo.InvariantCulture)}、操作の列 {string.Join(",", done)}";
            var folder = await ExportFhirOkAsync(s.Tenant);
            foreach (var patient in patients) await AssertRoundTripMatchesDatabaseAsync(folder, patient, because);
            var texts = ExportTexts(folder); // JSON の文字列の値と base64 を戻した文字列で探す（data に出た本文も見える。セキュリティレビューの必須 S1）
            foreach (var marker in voidedMarkers)
                AssertNowhereInExport(texts, marker, $"取消した記録の本文が書き出しに出た（{because}）");
        }
    }
}
