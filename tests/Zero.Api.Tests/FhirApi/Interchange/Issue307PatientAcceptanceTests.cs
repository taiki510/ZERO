using System.Text.Json.Nodes;
using Zero.SyntheticData;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// #307 の受入試験：患者の書き出し（JP_Patient＋版ごとの Patient＋Provenance）と、印・版の種類・郵便番号・氏名の分け目（T-P1・T-P2・T-P3・T-P5・T-P6）。
/// 設計メモ docs/specs/fhir-interchange.md v0.3 の 5.1・5.2・5.4・8節・9.1。実装より先に qa が書いた。実装の PR で Status=Pending を外す。
/// 期待値は DB の保存の形の行と、試験の中で書いた文字列から作る（共通部分の説明）。
/// </summary>
[Trait("Issue", "307")]
public sealed class Issue307PatientAcceptanceTests : Issue307InterchangeTestBase
{
    private const string NameRepresentationExtension = "http://hl7.org/fhir/StructureDefinition/iso21090-EN-representation";

    // ---------- T-P1：版ごとの Patient と Provenance、entry の並び（範囲と形の1） ----------

    [Fact]
    [Trait("Req", "T-P1")]
    public async Task AC1_T_P1_bundle_has_one_jp_patient_and_one_provenance_per_version_in_ascending_order()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var bundle = BundleOf(folder, s.P1.Id);
        var rows = await DemographicsRowsAsync(s.P1.Id);
        Assert.Equal(3, rows.Count); // 場面の前提：登録・連絡先の訂正・識別情報の訂正

        Assert.Equal("collection", (string?)bundle["type"]);
        var patients = Resources(bundle, "Patient");
        Assert.Equal(rows.Count, patients.Count);
        Assert.All(patients, p => Assert.Equal(s.P1.Id, (string?)p["id"]));
        Assert.Equal([1, 2, 3], patients.Select(VersionIdOf));
        Assert.All(patients, p => Assert.Contains(JpPatientProfile, p["meta"]!["profile"]!.AsArray().Select(x => (string?)x)));

        // entry の並び：Patient（版 k）→ その版の Provenance、を版の昇順に。最後の Patient が今の版（5.1）
        var entries = Entries(bundle);
        for (var k = 1; k <= 3; k++)
        {
            var patientEntry = entries[(2 * k) - 2];
            var provenanceEntry = entries[(2 * k) - 1];
            Assert.Equal("Patient", (string?)patientEntry["resource"]!["resourceType"]);
            Assert.Equal(k, VersionIdOf(patientEntry["resource"]!));
            Assert.Equal($"{InterchangeReflection.Base}/Patient/{s.P1.Id}", (string?)patientEntry["fullUrl"]);
            Assert.Equal("Provenance", (string?)provenanceEntry["resource"]!["resourceType"]);
            Assert.Equal($"Patient/{s.P1.Id}/_history/{k}", (string?)provenanceEntry["resource"]!["target"]![0]!["reference"]);
            // 患者の版の Provenance の id は版の行の ID（5.2・5.4）
            Assert.Equal(S(rows[k - 1]["id"]), (string?)provenanceEntry["resource"]!["id"]);
            Assert.Equal($"{InterchangeReflection.Base}/Provenance/{S(rows[k - 1]["id"])}", (string?)provenanceEntry["fullUrl"]);
        }

        // 記録の組は患者の組の後ろ
        Assert.All(entries.Skip(6), e => Assert.NotEqual("Patient", (string?)e["resource"]!["resourceType"]));
        // 書き出しの医療機関の患者はすべて Bundle になる
        foreach (var p in new[] { s.P1, s.P2, s.P3, s.P4 }) Assert.True(File.Exists(BundlePath(folder, p.Id)), $"{p.Id} の Bundle がない");
    }

    [Fact]
    [Trait("Req", "T-P1")]
    public async Task AC1_T_P1_reader_rejects_bundles_whose_patient_versions_are_reordered_or_whose_pairs_are_shifted()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);
        ReadOk(raw); // 細工しないものは通る（対照）

        // 版の組（Patient＋Provenance）の並びを降順にする（最初の entry が今の版になる）。受け手の取り違え（HZ-312）の形
        var descending = Tamper(raw, b =>
        {
            var e = b["entry"]!.AsArray();
            var items = e.Select(x => x!.DeepClone()).ToList();
            var reordered = items.Skip(4).Take(2).Concat(items.Skip(2).Take(2)).Concat(items.Take(2)).Concat(items.Skip(6)).ToList();
            e.Clear();
            foreach (var item in reordered) e.Add(item);
        });
        AssertRejected(descending, "entry");

        // 組をずらす：版1の Provenance を版2の Patient の後ろに置く
        var shifted = Tamper(raw, b =>
        {
            var e = b["entry"]!.AsArray();
            var items = e.Select(x => x!.DeepClone()).ToList();
            (items[1], items[2]) = (items[2], items[1]);
            e.Clear();
            foreach (var item in items) e.Add(item);
        });
        AssertRejected(shifted, "entry");

        // 版の番号が欠ける（版2を抜く）
        var gap = Tamper(raw, b =>
        {
            var e = b["entry"]!.AsArray();
            e.RemoveAt(3);
            e.RemoveAt(2);
        });
        AssertRejected(gap, "versionId");
    }

    /// <summary>
    /// 読み直しの患者の識別の規則（8節）：患者番号の検査用の数字が合わない Bundle と、版の途中で Patient の id が別の患者になる Bundle を拒む
    /// （臨床安全レビューの推奨 R3）。場所の断片は、実装が規則の符号を決めたら符号に替える（コードレビューの推奨1。PR 本文の申し送り）。
    /// </summary>
    [Fact]
    [Trait("Req", "T-P1")]
    public async Task AC1_T_P1_reader_rejects_wrong_patient_number_check_digit_and_a_second_patient_id()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);
        var system = Zero.Kernel.Fhir.ZeroFhirNamespaces.PatientNumber;

        // 患者番号の検査用の数字（最後の1桁）を変える（Damm は1桁の誤りをすべて見つける。patients.md 3.1）
        AssertRejected(Tamper(raw, b =>
        {
            var identifier = b["entry"]![0]!["resource"]!["identifier"]!.AsArray().Single(i => (string?)i!["system"] == system)!;
            var value = (string)identifier["value"]!;
            Assert.Equal(s.P1.Number, value); // 場面の前提
            var last = (char)('0' + ((value[^1] - '0' + 1) % 10));
            identifier["value"] = value[..^1] + last;
        }), "identifier");

        // 患者番号の system の識別子が2つ
        AssertRejected(Tamper(raw, b =>
        {
            var identifiers = b["entry"]![0]!["resource"]!["identifier"]!.AsArray();
            identifiers.Add(identifiers.Single(i => (string?)i!["system"] == system)!.DeepClone());
        }), "identifier");

        // 版2 の Patient の id を P2 にする（患者は1人。8節）
        AssertRejected(Tamper(raw, b => b["entry"]![2]!["resource"]!["id"] = s.P2.Id), "id");
    }

    // ---------- T-P2：版の種類（範囲と形の1・2） ----------

    [Fact]
    [Trait("Req", "T-P2")]
    public async Task AC2_T_P2_change_kinds_are_written_as_two_codings_and_read_back_with_recorder_time_and_reason()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var bundle = BundleOf(folder, s.P1.Id);
        var rows = await DemographicsRowsAsync(s.P1.Id);
        string[] expectedKinds = ["registration", "contact_update", "identity_correction"];
        string[] expectedOperations = ["CREATE", "UPDATE", "UPDATE"];

        for (var k = 1; k <= 3; k++)
        {
            var row = rows[k - 1];
            Assert.Equal(expectedKinds[k - 1], S(row["change_kind"])); // 場面の前提
            var provenance = Assert.Single(ProvenancesTargeting(bundle, $"Patient/{s.P1.Id}/_history/{k}"));
            Assert.Equal(expectedOperations[k - 1], ActivityCode(provenance, DataOperationSystem));
            Assert.Equal(expectedKinds[k - 1], ActivityCode(provenance, InterchangeReflection.ChangeKindSystem));
            Assert.Equal(At(row["recorded_at"]), Instant(provenance["recorded"]));
            Assert.Equal($"Practitioner/{S(row["recorded_by"])}", (string?)provenance["agent"]![0]!["who"]!["reference"]);
            Assert.Equal("author", (string?)provenance["agent"]![0]!["type"]!["coding"]![0]!["code"]);
            Assert.Equal(S(row["reason"]), (string?)provenance["reason"]?[0]?["text"] ?? "");
            // 版の記録日時は Patient の meta.lastUpdated にも同じ値（5.1）
            var patient = Resources(bundle, "Patient").Single(p => VersionIdOf(p) == k);
            Assert.Equal(At(row["recorded_at"]), Instant(patient["meta"]!["lastUpdated"]));
        }

        Assert.Equal("架空の理由：氏名の誤記", S(rows[2]["reason"]));
        // 「誰が」：識別情報の訂正（版3）は、登録した職員と別の職員 Clerk2 が行った。版ごとの記録者が出る（版1の記録者をすべての版に入れる誤りを落とす。
        // 臨床安全レビューの必須 S2、lessons の受入テストの (3)）
        Assert.Equal(s.Clerk2StaffId.ToString("D"), S(rows[2]["recorded_by"])); // 場面の前提
        Assert.NotEqual(S(rows[0]["recorded_by"]), S(rows[2]["recorded_by"]));
        Assert.Equal($"Practitioner/{s.Clerk2StaffId:D}", (string?)Assert.Single(ProvenancesTargeting(bundle, $"Patient/{s.P1.Id}/_history/3"))["agent"]![0]!["who"]!["reference"]);
        Assert.Equal($"Practitioner/{s.S.ClerkStaffId:D}", (string?)Assert.Single(ProvenancesTargeting(bundle, $"Patient/{s.P1.Id}/_history/1"))["agent"]![0]!["who"]!["reference"]);

        // 読み直し：版ごとに、版の行のID・版の種類・理由・記録日時・記録者が戻る
        var read = ReadOk(RawBundle(folder, s.P1.Id));
        var versions = InterchangeReflection.List(read.Patient!, "Versions");
        Assert.Equal(3, versions.Count);
        for (var k = 1; k <= 3; k++)
        {
            var v = versions[k - 1];
            var row = rows[k - 1];
            Assert.Equal(k, (int)InterchangeReflection.Get(v, "Version")!);
            Assert.Equal(S(row["id"]), InterchangeReflection.Str(v, "VersionRowId"));
            Assert.Equal(InterchangeReflection.Code(row["change_kind"]), InterchangeReflection.Code(InterchangeReflection.Get(v, "ChangeKind")));
            Assert.Equal(S(row["reason"]), InterchangeReflection.Str(v, "Reason") ?? "");
            Assert.Equal(At(row["recorded_at"]), (DateTimeOffset)InterchangeReflection.Get(v, "RecordedAt")!);
            Assert.Equal(S(row["recorded_by"]), InterchangeReflection.Str(v, "RecordedBy"));
        }
    }

    [Fact]
    [Trait("Req", "T-P2")]
    public async Task AC2_T_P2_reader_rejects_mismatched_or_missing_change_kind_codings()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);
        var system = InterchangeReflection.ChangeKindSystem;

        // 版1 なのに連絡先の訂正（版1 ⇔ 登録 ⇔ CREATE の組が合わない）
        AssertRejected(Tamper(raw, b => SetCoding(b, 1, system, "contact_update")), "activity");
        // 版3（識別情報の訂正）の CREATE
        AssertRejected(Tamper(raw, b => SetCoding(b, 5, DataOperationSystem, "CREATE")), "activity");
        // 版の種類の符号がない（2つ目の符号を出さない誤り。壊して確かめる (a) と同じ形）
        AssertRejected(Tamper(raw, b =>
        {
            var codings = b["entry"]![3]!["resource"]!["activity"]!["coding"]!.AsArray();
            var own = codings.Single(c => (string?)c!["system"] == system);
            codings.Remove(own);
        }), "activity");
        // 知らない版の種類
        AssertRejected(Tamper(raw, b => SetCoding(b, 3, system, "merge")), "activity");
        // 識別情報の訂正に理由がない
        AssertRejected(Tamper(raw, b => b["entry"]![5]!["resource"]!.AsObject().Remove("reason")), "reason");
    }

    private static void SetCoding(JsonNode bundle, int entryIndex, string system, string code)
    {
        var codings = bundle["entry"]![entryIndex]!["resource"]!["activity"]!["coding"]!.AsArray();
        codings.Single(c => (string?)c!["system"] == system)!["code"] = code;
    }

    // ---------- T-P3：同一人物の疑いの印（範囲と形の2） ----------

    [Fact]
    [Trait("Req", "T-P3")]
    public async Task AC2_T_P3_identity_link_suspicion_is_only_on_the_current_version_and_round_trips_including_removals()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var bundle = BundleOf(folder, s.P1.Id);
        var links = await LinkRowsAsync(s.P1.Id);
        Assert.Equal(4, links.Count); // P2 有効、P3 外した、P4 外した（世代1）と付け直した（世代2）

        var patients = Resources(bundle, "Patient");
        foreach (var old in patients.Where(p => VersionIdOf(p) < 3))
            Assert.Empty(SuspicionsOf(old));
        var current = patients.Single(p => VersionIdOf(p) == 3);
        var extensions = SuspicionsOf(current);
        Assert.Equal(links.Count, extensions.Count);

        foreach (var row in links)
        {
            var ext = extensions.Single(e => ValueOf(Sub(e, "linkId")) == S(row["id"]));
            var other = S(row["patient_low"]) == s.P1.Id ? S(row["patient_high"]) : S(row["patient_low"]);
            Assert.Equal($"Patient/{other}", (string?)Sub(ext, "other")!["valueReference"]!["reference"]);
            Assert.Equal((int)row["generation"]!, (int)Sub(ext, "generation")!["valuePositiveInt"]!);
            Assert.Equal(S(row["reason"]), (string?)Sub(ext, "reason")!["valueString"]);
            Assert.Equal(At(row["created_at"]), Instant(Sub(ext, "created")!["valueDateTime"]));
            Assert.Equal($"Practitioner/{S(row["created_by"])}", (string?)Sub(ext, "createdBy")!["valueReference"]!["reference"]);
            if (row["removed_at"] is null)
            {
                Assert.Null(Sub(ext, "removed"));
                Assert.Null(Sub(ext, "removalReason"));
                Assert.Null(Sub(ext, "removedBy"));
            }
            else
            {
                Assert.Equal(At(row["removed_at"]), Instant(Sub(ext, "removed")!["valueDateTime"]));
                Assert.Equal(S(row["removal_reason"]), (string?)Sub(ext, "removalReason")!["valueString"]);
                Assert.Equal($"Practitioner/{S(row["removed_by"])}", (string?)Sub(ext, "removedBy")!["valueReference"]!["reference"]);
            }
        }

        // 「誰が」：P1–P3 の印は Clerk が付け、Clerk2 が外した。外した人に付けた人を入れる誤りを落とす（臨床安全レビューの必須 S2）
        var removedByOther = links.Single(r => S(r["patient_low"]) == s.P3.Id || S(r["patient_high"]) == s.P3.Id);
        Assert.Equal(s.Clerk2StaffId.ToString("D"), S(removedByOther["removed_by"])); // 場面の前提
        Assert.NotEqual(S(removedByOther["created_by"]), S(removedByOther["removed_by"]));
        var removedExt = extensions.Single(e => ValueOf(Sub(e, "linkId")) == S(removedByOther["id"]));
        Assert.Equal($"Practitioner/{s.Clerk2StaffId:D}", (string?)Sub(removedExt, "removedBy")!["valueReference"]!["reference"]);
        Assert.Equal($"Practitioner/{s.S.ClerkStaffId:D}", (string?)Sub(removedExt, "createdBy")!["valueReference"]!["reference"]);

        // 相手の側（P2：有効な印1つ）にも付く
        Assert.Single(SuspicionsOf(Resources(BundleOf(folder, s.P2.Id), "Patient").OrderBy(VersionIdOf).Last()));

        // 読み直し：印の行のID・相手・世代・理由・付けた人と日時、外した記録が戻る（外した記録の欠けは、壊して確かめる (b) の形）
        var read = ReadOk(RawBundle(folder, s.P1.Id));
        var readLinks = InterchangeReflection.List(read.Patient!, "Links");
        Assert.Equal(links.Count, readLinks.Count);
        foreach (var row in links)
        {
            var link = readLinks.Single(l => InterchangeReflection.Str(l, "LinkId") == S(row["id"]));
            var other = S(row["patient_low"]) == s.P1.Id ? S(row["patient_high"]) : S(row["patient_low"]);
            Assert.Equal(other, InterchangeReflection.Str(link, "Other"));
            Assert.Equal((int)row["generation"]!, (int)InterchangeReflection.Get(link, "Generation")!);
            Assert.Equal(S(row["reason"]), InterchangeReflection.Str(link, "Reason"));
            Assert.Equal(At(row["created_at"]), (DateTimeOffset)InterchangeReflection.Get(link, "CreatedAt")!);
            Assert.Equal(S(row["created_by"]), InterchangeReflection.Str(link, "CreatedBy"));
            var removal = InterchangeReflection.Get(link, "Removal");
            if (row["removed_at"] is null)
            {
                Assert.Null(removal);
            }
            else
            {
                Assert.NotNull(removal);
                Assert.Equal(S(row["removal_reason"]), InterchangeReflection.Str(removal, "Reason"));
                Assert.Equal(At(row["removed_at"]), (DateTimeOffset)InterchangeReflection.Get(removal, "RemovedAt")!);
                Assert.Equal(S(row["removed_by"]), InterchangeReflection.Str(removal, "RemovedBy"));
            }
        }
    }

    [Fact]
    [Trait("Req", "T-P3")]
    public async Task AC2_T_P3_reader_rejects_suspicion_on_past_version_missing_required_part_or_partial_removal()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);
        var url = InterchangeReflection.SuspicionExtension;

        // 過去の版の Patient に印を写す（印は版に属さない。5.1）
        AssertRejected(Tamper(raw, b =>
        {
            var current = b["entry"]![4]!["resource"]!;
            var first = current["extension"]!.AsArray().First(e => (string?)e!["url"] == url)!.DeepClone();
            var v1 = b["entry"]![0]!["resource"]!.AsObject();
            if (v1["extension"] is not JsonArray arr) v1["extension"] = arr = [];
            arr.Add(first);
        }), "extension");
        // 必須の部分（reason）を除く
        AssertRejected(Tamper(raw, b => RemoveSub(b, url, "reason", onlyRemoved: false)), "extension");
        // 外した記録の3つのうち removalReason だけを除く（全部あるか全部ないか）
        AssertRejected(Tamper(raw, b => RemoveSub(b, url, "removalReason", onlyRemoved: true)), "extension");
    }

    private static void RemoveSub(JsonNode bundle, string url, string part, bool onlyRemoved)
    {
        var current = bundle["entry"]![4]!["resource"]!;
        var ext = current["extension"]!.AsArray().First(e => (string?)e!["url"] == url && (!onlyRemoved || Sub(e!, "removed") is not null))!;
        var parts = ext["extension"]!.AsArray();
        parts.Remove(parts.First(p => (string?)p!["url"] == part));
    }

    private static List<JsonNode> SuspicionsOf(JsonNode patient) =>
        patient["extension"] is JsonArray arr ? arr.Where(e => (string?)e!["url"] == InterchangeReflection.SuspicionExtension).Select(e => e!).ToList() : [];

    private static JsonNode? Sub(JsonNode extension, string url) =>
        extension["extension"]?.AsArray().FirstOrDefault(e => (string?)e!["url"] == url);

    // ---------- T-P5：郵便番号（範囲と形の5） ----------

    [Fact]
    [Trait("Req", "T-P5")]
    public async Task AC5_T_P5_postal_code_is_written_as_3_4_digits_and_address_only_when_present()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);

        var p1 = Resources(BundleOf(folder, s.P1.Id), "Patient").OrderBy(VersionIdOf).ToList();
        Assert.Equal(Hyphenated(SyntheticPatientCatalog.P1Postal), (string?)p1[0]["address"]![0]!["postalCode"]);
        Assert.Equal(SyntheticPatientCatalog.P1Address, (string?)p1[0]["address"]![0]!["text"]);
        Assert.Equal(Hyphenated(SyntheticPatientCatalog.P1ContactPostal), (string?)p1[1]["address"]![0]!["postalCode"]);
        Assert.Equal(SyntheticPatientCatalog.P1ContactAddress, (string?)p1[1]["address"]![0]!["text"]);
        Assert.Equal(SyntheticPatientCatalog.P1ContactPhoneStored, (string?)p1[2]["telecom"]![0]!["value"]); // 電話は区切りを除いた保存の形（patients.md 4.3、DB の CHECK）で書く
        Assert.Equal("phone", (string?)p1[2]["telecom"]![0]!["system"]);
        Assert.Null(p1[2]["telecom"]![0]!["use"]); // ZERO は用途を持たない（5.1）

        // 郵便番号・住所・電話のない患者は address・telecom を出さない
        var p2 = Resources(BundleOf(folder, s.P2.Id), "Patient").Single();
        Assert.Null(p2["address"]);
        Assert.Null(p2["telecom"]);
        // 郵便番号だけの患者は postalCode だけの address を1つ
        var p3 = Resources(BundleOf(folder, s.P3.Id), "Patient").Single();
        Assert.Equal(Hyphenated(SyntheticPatientCatalog.P3Postal), (string?)Assert.Single(p3["address"]!.AsArray())!["postalCode"]);
        Assert.Null(p3["address"]![0]!["text"]);

        // 読み直しはハイフンを除いた7桁に戻す（保存の形）
        var read = ReadOk(RawBundle(folder, s.P1.Id));
        Assert.Equal(
            [SyntheticPatientCatalog.P1Postal, SyntheticPatientCatalog.P1ContactPostal, SyntheticPatientCatalog.P1ContactPostal],
            InterchangeReflection.List(read.Patient!, "Versions").Select(v => InterchangeReflection.Str(v, "PostalCode7")));
    }

    /// <summary>7桁の郵便番号を「3桁-4桁」にする（FHIR の書式）。</summary>
    private static string Hyphenated(string postal7) => $"{postal7[..3]}-{postal7[3..]}";

    [Theory]
    [Trait("Req", "T-P5")]
    [InlineData("1000001")]
    [InlineData("100-001")]
    [InlineData("1000-001")]
    [InlineData("１００-０００１")]
    public async Task AC5_T_P5_reader_rejects_postal_code_without_hyphen_or_with_wrong_digits(string postal)
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);
        AssertRejected(Tamper(raw, b => b["entry"]![0]!["resource"]!["address"]![0]!["postalCode"] = postal), "postalCode", postal);
    }

    // ---------- T-P6：氏名とカナ、分け目（範囲と形の5、HZ-012） ----------

    [Fact]
    [Trait("Req", "T-P6")]
    public async Task AC5_T_P6_names_without_parts_are_written_as_text_only_with_full_width_spaces_kept()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        var raw = RawBundle(folder, s.P1.Id);
        var patients = Resources(BundleOf(folder, s.P1.Id), "Patient").OrderBy(VersionIdOf).ToList();
        string[] names = [SyntheticPatientCatalog.P1Name, SyntheticPatientCatalog.P1Name, SyntheticPatientCatalog.P1CorrectedName];
        string[] kanas = [SyntheticPatientCatalog.P1Kana, SyntheticPatientCatalog.P1Kana, SyntheticPatientCatalog.P1CorrectedKana];
        for (var i = 0; i < 3; i++)
        {
            var name = patients[i]["name"]![0]!;
            var kana = patients[i]["name"]![1]!;
            Assert.Equal(names[i], (string?)name["text"]); // 全角空白のまま（半角に直っていない）
            Assert.Equal(kanas[i], (string?)kana["text"]);
            Assert.Equal("official", (string?)name["use"]);
            Assert.Equal("official", (string?)kana["use"]);
            Assert.Equal("IDE", Representation(name));
            Assert.Equal("SYL", Representation(kana));
            // 分け目がない患者は family・given を出さない（推し量って分けない。ADR-0029）
            Assert.Null(name["family"]);
            Assert.Null(name["given"]);
            Assert.Null(kana["family"]);
            Assert.Null(kana["given"]);
        }

        Assert.DoesNotContain(SyntheticPatientCatalog.P1Name.Replace('　', ' '), raw, StringComparison.Ordinal); // 半角空白の形が混ざっていない
        Assert.DoesNotContain("name_kana_key", raw, StringComparison.Ordinal);

        // 英字・空白なし・中黒と長音の氏名も、保存された文字列のまま
        Assert.Equal(SyntheticPatientCatalog.P2NameStored, (string?)Resources(BundleOf(folder, s.P2.Id), "Patient").Single()["name"]![0]!["text"]); // 登録で語の間の空白は全角1つになる（保存の形）
        Assert.Equal(SyntheticPatientCatalog.P3Name, (string?)Resources(BundleOf(folder, s.P3.Id), "Patient").Single()["name"]![0]!["text"]);
        Assert.Equal(SyntheticPatientCatalog.P4Kana, (string?)Resources(BundleOf(folder, s.P4.Id), "Patient").Single()["name"]![1]!["text"]);

        // 読み直しは保存の形と完全に一致する文字列を戻し、分け目は null のまま
        var read = ReadOk(raw);
        var versions = InterchangeReflection.List(read.Patient!, "Versions");
        Assert.Equal(names, versions.Select(v => InterchangeReflection.Str(v, "Name")));
        Assert.Equal(kanas, versions.Select(v => InterchangeReflection.Str(v, "NameKana")));
        Assert.All(versions, v => Assert.Null(InterchangeReflection.Get(v, "NameParts")));
    }

    [Fact]
    [Trait("Req", "T-P6")]
    public async Task AC5_T_P6_reader_does_not_normalize_half_width_spaces_in_round_trip()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);
        // 書き出しが誤って半角で出したら、読み直しで全角に戻して一致に見せず、拒む（8節）
        AssertRejected(Tamper(raw, b => b["entry"]![4]!["resource"]!["name"]![0]!["text"] = SyntheticPatientCatalog.P1CorrectedName.Replace('　', ' ')), "name", SyntheticPatientCatalog.P1CorrectedName.Replace('　', ' '));
    }

    /// <summary>
    /// 分け目のある患者：書き出した JSON の family・given を、試験の中で書いた姓・名の文字列と直接比べる（往復では入れ替わりが打ち消し合って見えないため。HZ-012 の (b)）。
    /// 分け目の列がまだ DB にない間は製品の API で作れないので、読み直したスナップショットに分け目を差し込み、変換を直接呼ぶ（推測 X4・X6）。
    /// </summary>
    [Theory]
    [Trait("Req", "T-P6")]
    [InlineData(SyntheticPatientCatalog.P1CorrectedName, SyntheticPatientCatalog.P1CorrectedKana, SyntheticPatientCatalog.P1CorrectedFamily, SyntheticPatientCatalog.P1CorrectedGiven,
        SyntheticPatientCatalog.P1CorrectedKanaFamily, SyntheticPatientCatalog.P1CorrectedKanaGiven)]
    [InlineData(SyntheticPatientCatalog.P2NameStored, SyntheticPatientCatalog.P2Kana, SyntheticPatientCatalog.P2Family, SyntheticPatientCatalog.P2Given,
        SyntheticPatientCatalog.P2KanaFamily, SyntheticPatientCatalog.P2KanaGiven)] // 保存の形（語の間は全角空白1つ）で登録する
    public async Task AC5_T_P6_names_with_parts_put_family_and_given_in_place_without_swapping(
        string name, string kana, string family, string given, string kanaFamily, string kanaGiven)
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Body(name, kana, "1980-04-02", "male", null, null, null));
        var raw = RawBundle(await ExportFhirOkAsync(s.Tenant), patient.Id);
        var snapshot = InterchangeReflection.WithNameParts(ReadOk(raw).Patient!, (family, given), (kanaFamily, kanaGiven));

        var bundle = JsonNode.Parse(InterchangeReflection.ToBundleJson(snapshot, []))!;
        var current = Resources(bundle, "Patient").Single();
        Assert.Equal(name, (string?)current["name"]![0]!["text"]);
        Assert.Equal(family, (string?)current["name"]![0]!["family"]);
        Assert.Equal(given, (string?)Assert.Single(current["name"]![0]!["given"]!.AsArray()));
        Assert.Equal(kana, (string?)current["name"]![1]!["text"]);
        Assert.Equal(kanaFamily, (string?)current["name"]![1]!["family"]);
        Assert.Equal(kanaGiven, (string?)Assert.Single(current["name"]![1]!["given"]!.AsArray()));
    }

    /// <summary>部分の拡張の値（value[x] の型は問わない。印の行のIDの型を設計メモが決めていないため）。</summary>
    private static string? ValueOf(JsonNode? sub) =>
        sub?.AsObject().Where(p => p.Key.StartsWith("value", StringComparison.Ordinal)).Select(p => (string?)p.Value).FirstOrDefault();

    private static string? Representation(JsonNode humanName) =>
        (string?)humanName["extension"]?.AsArray().FirstOrDefault(e => (string?)e!["url"] == NameRepresentationExtension)?["valueCode"];
}
