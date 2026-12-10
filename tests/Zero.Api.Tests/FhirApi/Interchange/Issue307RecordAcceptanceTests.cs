using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// #307 の受入試験：確定した記録（records.record_version）の JP_DocumentReference への書き出し、訂正・取消の表し方、contentType、
/// 下書きと別の患者の記録の扱い（T-R1〜T-R5）。設計メモ docs/specs/fhir-interchange.md v0.3 の 3.5・5.3・5.4・8節・9.1・10節。
/// 実装より先に qa が書いた。実装の PR で Status=Pending を外す。
/// 臨床上とくに重いのは T-R4（取消した記録の本文を出さない。取消のよくある理由は「別の患者に書いた」で、その本文が院外で別の患者の記録として読まれうる。HZ-311）と
/// T-R5（別の患者の記録を受け付けない）。
/// 推測した点（PR 本文にも書いた）：
/// R1 取消の Provenance の activity は v3-DataOperation の NULLIFY（5.3）。設計メモの【要確認】のとおり検証で通らなければ DELETE に替えてよいとされているので、どちらも受ける。
/// R2 記録の Provenance の id の名前空間 UUID は FhirInterchangeConstants.ProvenanceIdNamespace（Guid）。UUID の版5（RFC 9562。SHA-1）は試験の中で独立に計算する。
/// </summary>
[Trait("Issue", "307")]
public sealed class Issue307RecordAcceptanceTests : Issue307InterchangeTestBase
{
    private const string Loinc = "http://loinc.org";
    private static readonly string[] Titles = ["S", "O", "A", "P"];
    private static readonly string[] VoidingOperations = ["NULLIFY", "DELETE"];
    private static readonly string[] Columns = ["subjective", "objective", "assessment", "plan"];

    // ---------- T-R1：確定した版ごとの DocumentReference（範囲と形の4） ----------

    [Fact]
    [Trait("Req", "T-R1")]
    public async Task AC4_T_R1_each_finalized_version_becomes_a_jp_document_reference_with_all_recorded_items()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var bundle = BundleOf(folder, s.P1.Id);
        var record = await RecordRowAsync(s.R1);
        var versions = await RecordVersionRowsAsync(s.R1);
        Assert.Equal(3, versions.Count);

        var docs = DocumentReferencesOf(bundle, s.R1).OrderBy(VersionIdOf).ToList();
        Assert.Equal([1, 2, 3], docs.Select(VersionIdOf));
        for (var k = 1; k <= 3; k++)
        {
            var doc = docs[k - 1];
            var row = versions[k - 1];
            Assert.Contains(JpDocumentReferenceProfile, doc["meta"]!["profile"]!.AsArray().Select(x => (string?)x));
            var typeCoding = doc["type"]!["coding"]!.AsArray().Single(c => (string?)c!["system"] == Loinc)!;
            Assert.Equal("11506-3", (string?)typeCoding["code"]);
            Assert.Equal($"Patient/{s.P1.Id}/_history/{S(row["patient_demographics_version"])}", (string?)doc["subject"]!["reference"]);
            Assert.Equal($"Encounter/{s.E1}", (string?)doc["context"]!["encounter"]![0]!["reference"]);
            Assert.Equal(At(row["clinical_at"]), Instant(doc["context"]!["period"]!["start"]));
            Assert.Equal($"Practitioner/{S(record["author"])}", (string?)doc["author"]![0]!["reference"]);
            Assert.Equal($"Practitioner/{S(row["finalized_by"])}", (string?)doc["authenticator"]!["reference"]);
            Assert.Equal(At(row["finalized_at"]), Instant(doc["date"]));

            var content = doc["content"]!.AsArray();
            Assert.Equal(Titles, content.Select(c => (string?)c!["attachment"]!["title"]));
            for (var i = 0; i < 4; i++)
            {
                var attachment = content[i]!["attachment"]!;
                Assert.Equal(ContentType, (string?)attachment["contentType"]);
                Assert.Equal(At(record["created_at"]), Instant(attachment["creation"]));
                var text = S(row[Columns[i]]);
                if (text.Length == 0)
                    Assert.Null(attachment["data"]); // 空の欄は data を付けない
                else
                    Assert.Equal(text, Encoding.UTF8.GetString(Convert.FromBase64String((string)attachment["data"]!)));
            }
        }

        // 患者の識別情報の訂正の後に確定した R6 は、確定した時点の患者の版3 を指す（「いつも版1」の誤りを落とす。臨床安全レビューの推奨 R1）
        var r6Version = Assert.Single(await RecordVersionRowsAsync(s.R6));
        Assert.Equal(3, (int)r6Version["patient_demographics_version"]!); // 場面の前提
        Assert.Equal($"Patient/{s.P1.Id}/_history/3", (string?)Assert.Single(DocumentReferencesOf(bundle, s.R6))["subject"]!["reference"]);
        Assert.All(docs, d => Assert.Equal($"Patient/{s.P1.Id}/_history/1", (string?)d["subject"]!["reference"])); // R1 は訂正の前に確定（版1）

        Assert.Equal(R1V1Subjective, S(versions[0]["subjective"])); // 場面の前提（改行を含む）
        Assert.Equal("", S(versions[0]["objective"]));

        // 読み直し：記録の行と、版ごとの項目が戻る
        var read = ReadOk(RawBundle(folder, s.P1.Id));
        var r1 = read.Records.Single(r => InterchangeReflection.Str(r, "RecordId") == s.R1);
        Assert.Equal(s.P1.Id, InterchangeReflection.Str(r1, "PatientId"));
        Assert.Equal(s.E1, InterchangeReflection.Str(r1, "EncounterId"));
        Assert.Equal(InterchangeReflection.Code(record["record_type"]), InterchangeReflection.Code(InterchangeReflection.Get(r1, "RecordType")));
        Assert.Equal(S(record["author"]), InterchangeReflection.Str(r1, "Author"));
        Assert.Equal(At(record["created_at"]), (DateTimeOffset)InterchangeReflection.Get(r1, "CreatedAt")!);
        Assert.Null(InterchangeReflection.Get(r1, "Voiding"));
        var readVersions = InterchangeReflection.List(r1, "Versions");
        Assert.Equal(3, readVersions.Count);
        for (var k = 1; k <= 3; k++)
        {
            var v = readVersions[k - 1];
            var row = versions[k - 1];
            Assert.Equal(k, (int)InterchangeReflection.Get(v, "VersionNumber")!);
            Assert.Equal(S(row["correction_reason"]), InterchangeReflection.Str(v, "CorrectionReason") ?? "");
            Assert.Equal(S(row["subjective"]), InterchangeReflection.Str(v, "Subjective"));
            Assert.Equal(S(row["objective"]), InterchangeReflection.Str(v, "Objective"));
            Assert.Equal(S(row["assessment"]), InterchangeReflection.Str(v, "Assessment"));
            Assert.Equal(S(row["plan"]), InterchangeReflection.Str(v, "Plan"));
            Assert.Equal(At(row["clinical_at"]), (DateTimeOffset)InterchangeReflection.Get(v, "ClinicalAt")!);
            Assert.Equal(At(row["finalized_at"]), (DateTimeOffset)InterchangeReflection.Get(v, "FinalizedAt")!);
            Assert.Equal(S(row["finalized_by"]), InterchangeReflection.Str(v, "FinalizedBy"));
            Assert.Equal((int)row["patient_demographics_version"]!, (int)InterchangeReflection.Get(v, "PatientDemographicsVersion")!);
        }
    }

    // ---------- T-R2：訂正の版 ----------

    [Fact]
    [Trait("Req", "T-R2")]
    public async Task AC4_T_R2_corrections_are_amended_replacing_the_previous_version_with_reason_in_provenance()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var bundle = BundleOf(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);
        var versions = await RecordVersionRowsAsync(s.R1);
        var docs = DocumentReferencesOf(bundle, s.R1).OrderBy(VersionIdOf).ToList();

        Assert.Equal(["final", "amended", "amended"], docs.Select(d => (string?)d["docStatus"]));
        Assert.Equal(["superseded", "superseded", "current"], docs.Select(d => (string?)d["status"]));
        Assert.Null(docs[0]["relatesTo"]);
        for (var k = 2; k <= 3; k++)
        {
            var relates = Assert.Single(docs[k - 1]["relatesTo"]!.AsArray())!;
            Assert.Equal("replaces", (string?)relates["code"]);
            Assert.Equal($"DocumentReference/{s.R1}/_history/{k - 1}", (string?)relates["target"]!["reference"]);
        }

        var ns = ProvenanceNamespace();
        for (var k = 1; k <= 3; k++)
        {
            var row = versions[k - 1];
            var provenance = Assert.Single(ProvenancesTargeting(bundle, $"DocumentReference/{s.R1}/_history/{k}"));
            Assert.Equal(Uuid5(ns, $"record-version/{s.R1}/{k}").ToString("D"), (string?)provenance["id"]);
            Assert.NotEqual(S(row["id"]), (string?)provenance["id"]); // 内部の版の行のIDを外に出さない（5.4）
            Assert.Equal(k == 1 ? "CREATE" : "UPDATE", ActivityCode(provenance, DataOperationSystem));
            Assert.Equal(At(row["finalized_at"]), Instant(provenance["recorded"]));
            Assert.Equal($"Practitioner/{S(row["finalized_by"])}", (string?)provenance["agent"]![0]!["who"]!["reference"]);
            Assert.Equal(S(row["correction_reason"]), (string?)provenance["reason"]?[0]?["text"] ?? "");
        }

        Assert.Equal("架空の理由：症状の書き漏れ", S(versions[1]["correction_reason"]));
    }

    // ---------- T-R3：contentType（範囲と形の6） ----------

    [Theory]
    [Trait("Req", "T-R3")]
    [InlineData("text/plain;charset=utf-8")]
    [InlineData("json")]
    [InlineData("text/plain")]
    [InlineData("text/plain; charset=UTF-8")]
    public async Task AC6_T_R3_every_attachment_uses_the_fixed_content_type_and_reader_rejects_any_other(string other)
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        foreach (var p in new[] { s.P1, s.P2 })
        {
            var attachments = Resources(BundleOf(folder, p.Id), "DocumentReference").SelectMany(d => d["content"]!.AsArray()).Select(c => c!["attachment"]!).ToList();
            Assert.NotEmpty(attachments);
            Assert.All(attachments, a => Assert.Equal(ContentType, (string?)a["contentType"]));
        }

        var raw = RawBundle(folder, s.P1.Id);
        AssertRejected(Tamper(raw, b => FirstDoc(b, s.R1)["content"]![2]!["attachment"]!["contentType"] = other), "contentType");
    }

    [Fact]
    [Trait("Req", "T-R3")]
    public async Task AC6_T_R3_reader_rejects_attachments_out_of_order_or_not_four()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);
        // S と O の title を入れ替える（欄の取り違え）
        AssertRejected(Tamper(raw, b =>
        {
            var content = FirstDoc(b, s.R1)["content"]!;
            content[0]!["attachment"]!["title"] = "O";
            content[1]!["attachment"]!["title"] = "S";
        }), "title");
        // 添付を3つにする
        AssertRejected(Tamper(raw, b => FirstDoc(b, s.R1)["content"]!.AsArray().RemoveAt(3)), "content");
    }

    // ---------- T-R4：取消した記録（3.5 の甲2、HZ-311） ----------

    [Fact]
    [Trait("Req", "T-R4")]
    public async Task AC4_T_R4_voided_records_are_entered_in_error_on_all_versions_without_any_body_and_with_voiding_provenance()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var raw = RawBundle(folder, s.P1.Id);
        var bundle = JsonNode.Parse(raw)!;
        var ns = ProvenanceNamespace();

        foreach (var (recordId, versionCount) in new[] { (s.R2, 1), (s.R3, 2) })
        {
            var voiding = (await VoidingRowAsync(recordId))!;
            var docs = DocumentReferencesOf(bundle, recordId).OrderBy(VersionIdOf).ToList();
            Assert.Equal(versionCount, docs.Count); // 取り消した記録も全版を出す（丙を採らない）
            Assert.All(docs, d => Assert.Equal("entered-in-error", (string?)d["status"])); // 院内の superseded にそろえない（5.3）
            foreach (var doc in docs)
            {
                var content = doc["content"]!.AsArray();
                Assert.Equal(Titles, content.Select(c => (string?)c!["attachment"]!["title"]));
                Assert.All(content, c =>
                {
                    Assert.Null(c!["attachment"]!["data"]);
                    Assert.Equal(ContentType, (string?)c["attachment"]!["contentType"]);
                });
            }

            // docStatus・relatesTo・版ごとの Provenance は取消していない記録と同じに出す
            Assert.Equal("final", (string?)docs[0]["docStatus"]);
            if (versionCount == 2)
            {
                Assert.Equal("amended", (string?)docs[1]["docStatus"]);
                Assert.Equal($"DocumentReference/{recordId}/_history/1", (string?)docs[1]["relatesTo"]![0]!["target"]!["reference"]);
            }

            // 取消の Provenance：取消した版を指し、理由・日時・職員
            var voidId = Uuid5(ns, $"record-voiding/{recordId}").ToString("D");
            var voidProvenance = Resources(bundle, "Provenance").Single(p => (string?)p["id"] == voidId);
            Assert.Equal($"DocumentReference/{recordId}/_history/{S(voiding["voided_version_number"])}", (string?)voidProvenance["target"]![0]!["reference"]);
            Assert.Contains(ActivityCode(voidProvenance, DataOperationSystem), VoidingOperations); // 推測 R1
            Assert.Equal(S(voiding["reason"]), (string?)voidProvenance["reason"]![0]!["text"]);
            Assert.Equal(At(voiding["voided_at"]), Instant(voidProvenance["recorded"]));
            Assert.Equal($"Practitioner/{s.VoiderStaffId:D}", (string?)voidProvenance["agent"]![0]!["who"]!["reference"]);
            Assert.Equal($"Practitioner/{S(voiding["voided_by"])}", (string?)voidProvenance["agent"]![0]!["who"]!["reference"]);

            // entry の並び：その記録の版の組の後ろに取消の Provenance（5.1 の2）
            var entries = Entries(bundle).Select(e => e["resource"]!).ToList();
            var lastVersionIndex = entries.FindLastIndex(r => (string?)r["resourceType"] == "DocumentReference" && (string?)r["id"] == recordId);
            Assert.Equal("Provenance", (string?)entries[lastVersionIndex + 1]["resourceType"]);
            Assert.Equal(voidId, (string?)entries[lastVersionIndex + 2]["id"]);
        }

        // 取消した記録の本文（別の患者 P2 の所見として試験で書いた文字列）が、Bundle にも書き出し先のどのファイルにも現れない。
        // 生の本文でなく、JSON の文字列の値と base64 を戻した文字列で探す（日本語が \uXXXX になっても、data 以外の欄に base64 で出ても見える）
        var texts = ExportTexts(folder);
        AssertFoundInExport(texts, "架空の理由：別の患者の受付に書いた"); // 対照：取消の理由（日本語）は書き出され、同じ集め方で見つかる
        AssertFoundInExport(texts, R1V3Subjective); // 対照：取消していない記録の本文は base64 を戻して見つかる
        foreach (var marker in new[] { VoidedBodyMarker, VoidedAfterCorrectionMarker })
            AssertNowhereInExport(texts, marker, "取消した記録の本文");
        // DB の取消した版の各欄の値そのもの（印に O・A・P・版1 を足した値を含む）も探す。
        // ただし、取消していない記録の版にも同じ文字列がある値は除く（訂正の試験の補助は O・A・P を既定の文字列に戻すので、R3 の版2 の O・A・P は
        // 取消していない R6 の O・A・P と同じ文字列になり、R6 の本文として正しく書き出される）。
        var liveTexts = (await RowsAsync("""
            SELECT v.subjective, v.objective, v.assessment, v.plan FROM records.record_version v
            WHERE v.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.record_id = v.record_id)
            """, ("t", s.S.Tenant.Id))).SelectMany(r => Columns.Select(c => S(r[c]))).ToHashSet(StringComparer.Ordinal);
        var checkedValues = 0;
        foreach (var recordId in new[] { s.R2, s.R3 })
            foreach (var row in await RecordVersionRowsAsync(recordId))
                foreach (var column in Columns)
                    if (S(row[column]) is { Length: > 0 } text && !liveTexts.Contains(text))
                    {
                        AssertNowhereInExport(texts, text, $"取消した記録の {column}");
                        checkedValues++;
                    }

        Assert.True(checkedValues >= 9, $"場面の前提：取消した記録に固有の本文 {checkedValues} 件"); // R2 の4欄・R3 の版1 の4欄・R3 の版2 の S

        // 読み直し：取消（取消した版の番号・理由・日時・職員）が戻る
        var read = ReadOk(raw);
        foreach (var recordId in new[] { s.R2, s.R3 })
        {
            var voiding = (await VoidingRowAsync(recordId))!;
            var snapshot = read.Records.Single(r => InterchangeReflection.Str(r, "RecordId") == recordId);
            var v = InterchangeReflection.Get(snapshot, "Voiding");
            Assert.NotNull(v);
            Assert.Equal((int)voiding["voided_version_number"]!, (int)InterchangeReflection.Get(v, "VoidedVersionNumber")!);
            Assert.Equal(S(voiding["reason"]), InterchangeReflection.Str(v, "Reason"));
            Assert.Equal(At(voiding["voided_at"]), (DateTimeOffset)InterchangeReflection.Get(v, "VoidedAt")!);
            Assert.Equal(S(voiding["voided_by"]), InterchangeReflection.Str(v, "VoidedBy"));
        }
    }

    [Fact]
    [Trait("Req", "T-R4")]
    public async Task AC4_T_R4_reader_rejects_entered_in_error_without_voiding_and_body_on_voided_record()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);

        // 取消していない記録 R1 に entered-in-error
        AssertRejected(Tamper(raw, b => FirstDoc(b, s.R1)["status"] = "entered-in-error"), "status");
        // 取消した記録 R2 の添付に data（本文）を付ける（壊して確かめる (h) の形）
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes("架空の本文"));
        AssertRejected(Tamper(raw, b => FirstDoc(b, s.R2)["content"]![0]!["attachment"]!["data"] = body), "data");
        // 取消した記録を current に戻す（取消の Provenance があるのに current。壊して確かめる (c) の形）
        AssertRejected(Tamper(raw, b => FirstDoc(b, s.R2)["status"] = "current"), "status");
        // 取消の Provenance を抜く（entered-in-error だけが残る）
        var voidId = Uuid5(ProvenanceNamespace(), $"record-voiding/{s.R2}").ToString("D");
        AssertRejected(Tamper(raw, b =>
        {
            var e = b["entry"]!.AsArray();
            e.Remove(e.Single(x => (string?)x!["resource"]!["id"] == voidId));
        }), "status");
    }

    // ---------- T-R5：下書き・別の患者の記録 ----------

    [Fact]
    [Trait("Req", "T-R5")]
    public async Task AC4_T_R5_draft_only_records_are_not_exported_and_records_stay_in_their_own_patients_bundle()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var p1 = BundleOf(folder, s.P1.Id);
        var p2 = BundleOf(folder, s.P2.Id);

        var texts = ExportTexts(folder);

        Assert.Empty(DocumentReferencesOf(p1, s.R4));
        AssertNowhereInExport(texts, s.R4, "下書きだけの記録の ID", StringComparison.OrdinalIgnoreCase);
        AssertNowhereInExport(texts, DraftOnlyMarker, "下書きだけの記録の本文");

        // P1 の Bundle は P1 の記録だけ、P2 の Bundle は P2 の記録だけ
        Assert.Equal(new[] { s.R1, s.R2, s.R3, s.R6 }.Order(StringComparer.Ordinal), Resources(p1, "DocumentReference").Select(d => (string)d["id"]!).Distinct().Order(StringComparer.Ordinal));
        Assert.All(Resources(p1, "DocumentReference"), d => Assert.StartsWith($"Patient/{s.P1.Id}/_history/", (string?)d["subject"]!["reference"], StringComparison.Ordinal));
        Assert.Equal(new[] { s.R5, s.R7 }.Order(StringComparer.Ordinal), Resources(p2, "DocumentReference").Select(d => (string)d["id"]!).Distinct().Order(StringComparer.Ordinal));
        Assert.DoesNotContain(s.R5, RawBundle(folder, s.P1.Id), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 確定した記録 R1（版3）に、確定していない訂正の下書き（版4 になるはずのもの）が残っている。その本文は書き出されず、
    /// R1 の DocumentReference は確定した版の数（DB の record_version）だけで、最新の確定した版3 が current のまま（臨床安全レビューの必須 S1）。
    /// 変換が record_draft も読むと、医師がまだ確定していない内容が、受け手にその患者の最新の記録として渡る。
    /// </summary>
    [Fact]
    [Trait("Req", "T-R5")]
    public async Task AC4_T_R5_unfinalized_correction_draft_of_a_finalized_record_is_not_exported_and_the_last_finalized_version_stays_current()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var drafts = await RowsAsync("SELECT version_number FROM records.record_draft WHERE record_id = @r AND version_number = 4", ("r", Guid.Parse(s.R1)));
        Assert.NotEmpty(drafts); // 場面の前提：版4 の訂正の下書きがある（確定していない）
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var texts = ExportTexts(folder);

        AssertFoundInExport(texts, R1V3Subjective); // 対照：確定した版3 の本文は見つかる
        AssertNowhereInExport(texts, CorrectionDraftMarker, "確定していない訂正の下書きの本文");
        AssertNowhereInExport(texts, "架空の理由：確定していない訂正", "確定していない訂正の理由");

        var versions = await RecordVersionRowsAsync(s.R1);
        Assert.Equal(3, versions.Count);
        var docs = DocumentReferencesOf(BundleOf(folder, s.P1.Id), s.R1).OrderBy(VersionIdOf).ToList();
        Assert.Equal(versions.Select(v => (int)v["version_number"]!), docs.Select(VersionIdOf));
        Assert.Equal(["superseded", "superseded", "current"], docs.Select(d => (string?)d["status"]));
        Assert.Empty(ProvenancesTargeting(BundleOf(folder, s.P1.Id), $"DocumentReference/{s.R1}/_history/4"));

        // 読み直しでも版は3つ
        var read = ReadOk(RawBundle(folder, s.P1.Id));
        var r1 = read.Records.Single(r => InterchangeReflection.Str(r, "RecordId") == s.R1);
        Assert.Equal(3, InterchangeReflection.List(r1, "Versions").Count);
    }

    /// <summary>
    /// 書き直しの結び付き（rewrite_of_record_id・rewrite_of_patient_id）は書き出さない（3.5・5.4。別の患者の記録を指すため。臨床安全レビューの推奨 R2）。
    /// P1 に書いて取消した R2 を、P2 の受付に R7 として書き直した。P2 の Bundle に R2 の ID が現れず、R7 の DocumentReference と Provenance に P1 の ID が現れない
    /// （P2 の Bundle には P1–P2 の印の相手として P1 の ID が正しく出るので、Bundle 全体ではなく R7 の資源で見る）。
    /// </summary>
    [Fact]
    [Trait("Req", "T-R5")]
    public async Task AC4_T_R5_rewrite_link_to_the_voided_record_of_another_patient_is_not_exported()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var row = await RecordRowAsync(s.R7);
        Assert.Equal(s.R2, S(row["rewrite_of_record_id"])); // 場面の前提
        Assert.Equal(s.P1.Id, S(row["rewrite_of_patient_id"]));
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var p2Raw = RawBundle(folder, s.P2.Id);
        var p2 = JsonNode.Parse(p2Raw)!;

        Assert.DoesNotContain(s.R2, p2Raw, StringComparison.OrdinalIgnoreCase);
        var r7Resources = DocumentReferencesOf(p2, s.R7)
            .Concat(Resources(p2, "Provenance").Where(p => p["target"]!.AsArray().Any(t => ((string?)t!["reference"] ?? "").StartsWith($"DocumentReference/{s.R7}/", StringComparison.Ordinal))))
            .ToList();
        Assert.Equal(2, r7Resources.Count); // 版1 の DocumentReference と Provenance
        foreach (var resource in r7Resources)
        {
            var text = resource.ToJsonString();
            Assert.DoesNotContain(s.P1.Id, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(s.R2, text, StringComparison.OrdinalIgnoreCase);
        }

        var doc = Assert.Single(DocumentReferencesOf(p2, s.R7));
        Assert.Equal(RewrittenBody, Encoding.UTF8.GetString(Convert.FromBase64String((string)doc["content"]![0]!["attachment"]!["data"]!)));
        Assert.Null(doc["relatesTo"]); // 書き直しの元を relatesTo で指さない
    }

    [Fact]
    [Trait("Req", "T-R5")]
    public async Task AC4_T_R5_reader_rejects_a_document_reference_whose_subject_is_another_patient()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var raw = RawBundle(folder, s.P1.Id);

        // P1 の記録の subject を P2 に書き換える
        AssertRejected(Tamper(raw, b => FirstDoc(b, s.R1)["subject"]!["reference"] = $"Patient/{s.P2.Id}/_history/1"), "subject");

        // P2 の記録（DocumentReference と Provenance）を P1 の Bundle の終わりに混ぜる
        var p2Entries = Entries(BundleOf(folder, s.P2.Id)).Where(e => (string?)e["resource"]!["resourceType"] != "Patient"
            && !((string?)e["resource"]!["target"]?[0]?["reference"] ?? "").StartsWith("Patient/", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(p2Entries);
        AssertRejected(Tamper(raw, b =>
        {
            var e = b["entry"]!.AsArray();
            foreach (var entry in p2Entries) e.Add(entry.DeepClone());
        }), "subject");
    }

    // ---------- 補助 ----------

    private static JsonNode FirstDoc(JsonNode bundle, string recordId) =>
        bundle["entry"]!.AsArray().Select(e => e!["resource"]!).First(r => (string?)r["resourceType"] == "DocumentReference" && (string?)r["id"] == recordId);

    private static Guid ProvenanceNamespace()
    {
        var type = InterchangeReflection.FindInterchange("FhirInterchangeConstants");
        var value = type.GetField("ProvenanceIdNamespace", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null)
                    ?? type.GetProperty("ProvenanceIdNamespace", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null);
        return value is Guid g ? g : Guid.Parse(value?.ToString() ?? throw new InvalidOperationException("#307 の実装前：FhirInterchangeConstants.ProvenanceIdNamespace がない"));
    }

    /// <summary>名前から作る UUID（RFC 9562 の版5。SHA-1）。製品の実装とは別に、試験の中で計算する。</summary>
    internal static Guid Uuid5(Guid ns, string name)
    {
        var nsBytes = ns.ToByteArray(bigEndian: true);
        var nameBytes = Encoding.UTF8.GetBytes(name);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1); // RFC 9562 の版5の定義が SHA-1 を使う（暗号の用途ではない）
        sha1.AppendData(nsBytes);
        sha1.AppendData(nameBytes);
        var hash = sha1.GetHashAndReset();
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
