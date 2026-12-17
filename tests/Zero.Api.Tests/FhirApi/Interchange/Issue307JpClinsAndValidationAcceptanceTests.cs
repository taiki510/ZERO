using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using Zero.SyntheticData;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// #307 の受入試験：JP-CLINS 向けの患者（T-L1・T-L2。5.5、ADR-0029、HZ-012）と、製品の検証の試験（T-P4・T-D2・T-V1〜T-V4。7節、E1 2.5 の対照）。
/// 実装より先に qa が書いた。実装の PR で Status=Pending を外す。
/// 製品の検証器 ProductFhirValidator は試験の部品の1か所（7.2）で、実装の PR が作る（検証器とパッケージの部品は試験の部品だけの依存。3.2）。
/// ここでは名前で引く。推測した形（PR 本文にも書いた。実装で食い違えば、ここだけを直す。確かめる中身は変えない）：
/// V1 型は試験の部品の <c>Zero.Api.Tests.FhirApi.Interchange.ProductFhirValidator</c>（静的クラス）。
/// V2 <c>Validate(string json, bool loadOwnDefinitions = true, int maxExpansionSize = MaxExpansionSize, bool loadTerminology = true)</c> が、
///    <c>Errors</c>・<c>Warnings</c>（文字列の列）を持つ結果を返す。既定の引数が製品の検証器、引数を変えたものが対照。
///    警告の許す一覧（7.2）は Validate の中で当て、一覧にない警告だけを Warnings に返す。
/// V3 <c>CanResolve(string canonicalUrl, bool loadOwnDefinitions = true, bool loadTerminology = true)</c> が、解決器で引けるかを返す。
/// V4 T-V2 の対照のリソース（大きな値セットに束縛された符号に存在しない値）は、設計メモの例（JP Core の病名の値セットの Condition.code）に沿って
///    MEDIS の病名交換コードの OID を使った。束縛の強さが合わず対照にならなければ、実装の PR で国内の大きな値セットの別の要素に替えてよい（対照の形は変えない）。
///    【1つ目の実装の PR で替えた】JP_Condition の Condition.code は束縛が example で、OID の系の存在しない符号は上限を上げても誤りにならなかった（対照にならない）。
///    JP_Condition_Diagnosis の code.coding:medisExchange（束縛 required、値セット master-disease-exCode。用語集のコード体系 master-disease-exCode は 27,209件で 500 を超える）に替えた。
///    確かめる中身（上限 200,000 で誤り・上限 500 で誤りにならない）は変えていない。
/// </summary>
[Trait("Issue", "307")]
public sealed class Issue307JpClinsAndValidationAcceptanceTests : Issue307InterchangeTestBase
{
    private const string JpPatientEcsProfile = "http://jpfhir.jp/fhir/eCS/StructureDefinition/JP_Patient_eCS";

    // ---------- T-L1・T-L2：JP-CLINS 向けの患者（範囲と形の5） ----------

    [Theory]
    [Trait("Req", "T-L1")]
    [InlineData(SyntheticPatientCatalog.P1CorrectedName, SyntheticPatientCatalog.P1CorrectedKana, SyntheticPatientCatalog.P1CorrectedFamily, SyntheticPatientCatalog.P1CorrectedGiven,
        SyntheticPatientCatalog.P1CorrectedKanaFamily, SyntheticPatientCatalog.P1CorrectedKanaGiven,
        SyntheticPatientCatalog.P1CorrectedNameHalfWidth, SyntheticPatientCatalog.P1CorrectedFamilyHalfWidth, SyntheticPatientCatalog.P1CorrectedGiven,
        SyntheticPatientCatalog.P1CorrectedKanaHalfWidth, SyntheticPatientCatalog.P1CorrectedKanaFamilyHalfWidth, SyntheticPatientCatalog.P1CorrectedKanaGiven)]
    [InlineData(SyntheticPatientCatalog.P2Name, SyntheticPatientCatalog.P2Kana, SyntheticPatientCatalog.P2Family, SyntheticPatientCatalog.P2Given,
        SyntheticPatientCatalog.P2KanaFamily, SyntheticPatientCatalog.P2KanaGiven,
        SyntheticPatientCatalog.P2Name, SyntheticPatientCatalog.P2Family, SyntheticPatientCatalog.P2Given,
        SyntheticPatientCatalog.P2KanaHalfWidth, SyntheticPatientCatalog.P2KanaFamily, SyntheticPatientCatalog.P2KanaGiven)]
    public async Task AC5_T_L1_jp_clins_patient_uses_half_width_spaces_and_family_given_in_place(
        string name, string kana, string family, string given, string kanaFamily, string kanaGiven,
        string expectedText, string expectedFamily, string expectedGiven, string expectedKanaText, string expectedKanaFamily, string expectedKanaGiven)
    {
        var snapshot = await SnapshotWithPartsAsync(name, kana, (family, given), (kanaFamily, kanaGiven));
        var (json, diagnostics) = InterchangeReflection.ToJpClinsPatient(snapshot);
        Assert.True(json is not null, $"JP-CLINS 向けに書き出されなかった：{diagnostics}");
        var patient = JsonNode.Parse(json)!;

        Assert.Contains(JpPatientEcsProfile, patient["meta"]!["profile"]!.AsArray().Select(x => (string?)x));
        var names = patient["name"]!.AsArray();
        var ide = names[0]!;
        var syl = names[1]!;
        Assert.Equal(expectedText, (string?)ide["text"]);
        Assert.Equal(expectedFamily, (string?)ide["family"]);
        Assert.Equal(expectedGiven, (string?)Assert.Single(ide["given"]!.AsArray()));
        Assert.Equal(expectedKanaText, (string?)syl["text"]);
        Assert.Equal(expectedKanaFamily, (string?)syl["family"]);
        Assert.Equal(expectedKanaGiven, (string?)Assert.Single(syl["given"]!.AsArray()));
        Assert.DoesNotContain('　', json); // 全角空白が残らない
        Assert.DoesNotContain("  ", (string?)ide["text"], StringComparison.Ordinal); // 空白が2つにならない

        // 過去の版・Provenance・独自の拡張・相手の患者IDを出さない（5.5）
        Assert.Equal("Patient", (string?)patient["resourceType"]);
        Assert.DoesNotContain(InterchangeReflection.SuspicionExtension, json, StringComparison.Ordinal);
        Assert.DoesNotContain(InterchangeReflection.ChangeKindSystem, json, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "T-L2")]
    public async Task AC5_T_L2_patient_without_name_parts_is_not_written_for_jp_clins_and_reports_name_parts_missing()
    {
        var snapshot = await SnapshotWithPartsAsync(SyntheticPatientCatalog.P1CorrectedName, SyntheticPatientCatalog.P1CorrectedKana, null, null);
        var (json, diagnostics) = InterchangeReflection.ToJpClinsPatient(snapshot);
        Assert.Null(json); // 推し量って分けない（ADR-0029 の決定3）
        Assert.Contains("name-parts-missing", diagnostics, StringComparison.Ordinal);
    }

    /// <summary>
    /// 識別情報を訂正した患者では、JP-CLINS 向けは今の版（訂正後の氏名）だけを出す（5.5。最も古い版を取る誤りは HZ-312 と同じ形。臨床安全レビューの推奨 R4）。
    /// </summary>
    [Fact]
    [Trait("Req", "T-L1")]
    public async Task AC5_T_L1_jp_clins_patient_of_a_corrected_patient_uses_only_the_current_version()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Body(SyntheticPatientCatalog.OtherName, SyntheticPatientCatalog.OtherKana, "1980-04-02", "male", null, null, null));
        await CorrectPatientOkAsync(s.Clerk, p.Id, name: SyntheticPatientCatalog.P1CorrectedName, nameKana: SyntheticPatientCatalog.P1CorrectedKana, birthDate: "1981-05-03", reason: "架空の理由：氏名と生年月日の誤記");
        var read = ReadOk(RawBundle(await ExportFhirOkAsync(s.Tenant), p.Id));
        Assert.Equal(2, InterchangeReflection.List(read.Patient!, "Versions").Count); // 場面の前提
        var snapshot = InterchangeReflection.WithNameParts(
            read.Patient!, (SyntheticPatientCatalog.P1CorrectedFamily, SyntheticPatientCatalog.P1CorrectedGiven),
            (SyntheticPatientCatalog.P1CorrectedKanaFamily, SyntheticPatientCatalog.P1CorrectedKanaGiven));

        var (json, diagnostics) = InterchangeReflection.ToJpClinsPatient(snapshot);
        Assert.True(json is not null, $"JP-CLINS 向けに書き出されなかった：{diagnostics}");
        var patient = JsonNode.Parse(json)!;
        Assert.Equal(SyntheticPatientCatalog.P1CorrectedNameHalfWidth, (string?)patient["name"]![0]!["text"]);
        Assert.Equal(SyntheticPatientCatalog.P1CorrectedKanaHalfWidth, (string?)patient["name"]![1]!["text"]);
        Assert.Equal("1981-05-03", (string?)patient["birthDate"]);
        foreach (var old in new[] { "一郎", "イチロウ", "1980-04-02" })
            Assert.DoesNotContain(old, patient.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), StringComparison.Ordinal);
    }

    /// <summary>製品の API で登録し、書き出して読み直したスナップショットに、分け目を差し込む（分け目の列がまだ DB にないため。推測 X4）。</summary>
    private async Task<object> SnapshotWithPartsAsync(string name, string kana, (string, string)? parts, (string, string)? kanaParts)
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Body(name, kana, "1980-04-02", "male", null, null, null));
        var read = ReadOk(RawBundle(await ExportFhirOkAsync(s.Tenant), p.Id));
        return parts is null && kanaParts is null ? read.Patient! : InterchangeReflection.WithNameParts(read.Patient!, parts, kanaParts);
    }

    // ---------- 製品の検証器（7.2。推測 V1〜V3） ----------

    private sealed record Outcome(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
    {
        public override string ToString() => $"誤り {Errors.Count}：{string.Join(" / ", Errors)}；警告 {Warnings.Count}：{string.Join(" / ", Warnings)}";
    }

    private static Type ValidatorType =>
        typeof(Issue307JpClinsAndValidationAcceptanceTests).Assembly.GetType("Zero.Api.Tests.FhirApi.Interchange.ProductFhirValidator")
        ?? throw new InvalidOperationException("#307 の実装前：試験の部品の ProductFhirValidator がまだない（7.2）");

    private static Outcome Validate(string json, bool loadOwnDefinitions = true, int? maxExpansionSize = null, bool loadTerminology = true)
    {
        var method = ValidatorType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Single(m => m.Name == "Validate");
        var args = method.GetParameters().Select(p => p.Name switch
        {
            "json" => json,
            "loadOwnDefinitions" => loadOwnDefinitions,
            "maxExpansionSize" => maxExpansionSize ?? p.DefaultValue,
            "loadTerminology" => loadTerminology,
            _ => p.HasDefaultValue ? p.DefaultValue : throw new InvalidOperationException($"Validate の引数 {p.Name}（推測 V2）"),
        }).ToArray();
        var result = method.Invoke(null, args)!;
        static IReadOnlyList<string> Strings(object r, string name) =>
            ((IEnumerable)r.GetType().GetProperty(name)!.GetValue(r)!).Cast<object>().Select(x => x.ToString() ?? "").ToList();
        return new Outcome(Strings(result, "Errors"), Strings(result, "Warnings"));
    }

    private static bool CanResolve(string url, bool loadOwnDefinitions = true, bool loadTerminology = true)
    {
        var method = ValidatorType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Single(m => m.Name == "CanResolve");
        var args = method.GetParameters().Select(p => p.Name switch
        {
            "loadOwnDefinitions" => (object)loadOwnDefinitions,
            "loadTerminology" => loadTerminology,
            _ => url,
        }).ToArray();
        return (bool)method.Invoke(null, args)!;
    }

    private static int MaxExpansionSize =>
        Convert.ToInt32(ValidatorType.GetField("MaxExpansionSize", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null)
                        ?? ValidatorType.GetProperty("MaxExpansionSize", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null),
            System.Globalization.CultureInfo.InvariantCulture);

    private static string Json(JsonNode node) =>
        node.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    // ---------- T-P4：書き出した Bundle が誤り0件・警告0件 ----------

    [Fact]
    [Trait("Req", "T-P4")]
    public async Task AC_validation_T_P4_every_exported_bundle_has_no_errors_and_no_unlisted_warnings()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var folder = await ExportFhirOkAsync(s.S.Tenant);
        foreach (var p in new[] { s.P1, s.P2, s.P3, s.P4 })
        {
            var outcome = Validate(RawBundle(folder, p.Id));
            Assert.True(outcome.Errors.Count == 0 && outcome.Warnings.Count == 0, $"{p.Id}：{outcome}");
        }
    }

    // ---------- T-D2：公開できる形の定義 ----------

    [Fact]
    [Trait("Req", "T-D2")]
    public async Task AC2_T_D2_definitions_are_written_with_substituted_urls_and_validate_cleanly()
    {
        var s = await SetUpReceptionAsync();
        await RegisterOkAsync(s.Clerk, Body(SyntheticPatientCatalog.P1Name, SyntheticPatientCatalog.P1Kana, "1980-04-02", "male", null, null, null));
        var folder = await ExportFhirOkAsync(s.Tenant);
        var files = Directory.EnumerateFiles(Path.Combine(folder, "definitions")).ToList();
        Assert.Equal(2, files.Count);
        var byType = files.Select(f => JsonNode.Parse(File.ReadAllText(f))!).ToDictionary(n => (string)n["resourceType"]!, StringComparer.Ordinal);

        Assert.Equal(InterchangeReflection.ChangeKindSystem, (string?)byType["CodeSystem"]["url"]);
        Assert.Equal(["registration", "contact_update", "identity_correction"], byType["CodeSystem"]["concept"]!.AsArray().Select(c => (string?)c!["code"]));
        Assert.Equal("complete", (string?)byType["CodeSystem"]["content"]);
        Assert.Equal(InterchangeReflection.SuspicionExtension, (string?)byType["StructureDefinition"]["url"]);
        foreach (var file in files)
        {
            var raw = File.ReadAllText(file);
            Assert.DoesNotContain("{canonicalBase}", raw, StringComparison.Ordinal);
            var outcome = Validate(raw);
            Assert.True(outcome.Errors.Count == 0, $"{Path.GetFileName(file)}：{outcome}");
        }

        // 受け手への注意の文（6節の3）を定義の説明にも書く
        Assert.All(byType.Values, d => Assert.Contains("versionId", (string?)d["description"] ?? "", StringComparison.Ordinal));
    }

    // ---------- T-V1〜T-V4：E1 2.5 の対照（検証の試験の1） ----------

    [Fact]
    [Trait("Req", "T-V1")]
    public async Task AC_validation_T_V1_own_extension_definition_is_loaded_and_catches_errors_that_jp_core_alone_misses()
    {
        Assert.True(CanResolve(InterchangeReflection.SuspicionExtension));
        Assert.True(CanResolve(InterchangeReflection.ChangeKindSystem));
        Assert.False(CanResolve(InterchangeReflection.SuspicionExtension, loadOwnDefinitions: false)); // 対照

        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var current = Resources(BundleOf(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id), "Patient").OrderBy(VersionIdOf).Last();
        Assert.Empty(Validate(Json(current)).Errors); // 細工しないものは通る

        var missingReason = current.DeepClone();
        RemovePart(missingReason, "reason");
        var unknownPart = current.DeepClone();
        FirstSuspicion(unknownPart)["extension"]!.AsArray().Add(new JsonObject { ["url"] = "bogus", ["valueString"] = "架空" });

        foreach (var broken in new[] { missingReason, unknownPart })
        {
            var product = Validate(Json(broken));
            Assert.True(product.Errors.Count > 0, $"製品の検証器が拡張の誤りを見逃した：{product}");
            var withoutDefinitions = Validate(Json(broken), loadOwnDefinitions: false);
            Assert.True(withoutDefinitions.Errors.Count == 0, $"対照（定義なし）が誤りを出した＝この試験は定義の読み込みを確かめていない：{withoutDefinitions}");
        }
    }

    private static JsonNode FirstSuspicion(JsonNode patient) =>
        patient["extension"]!.AsArray().First(e => (string?)e!["url"] == InterchangeReflection.SuspicionExtension)!;

    private static void RemovePart(JsonNode patient, string part)
    {
        var parts = FirstSuspicion(patient)["extension"]!.AsArray();
        parts.Remove(parts.First(p => (string?)p!["url"] == part));
    }

    [Fact]
    [Trait("Req", "T-V2")]
    public void AC_validation_T_V2_value_set_expansion_limit_is_raised_and_large_value_sets_are_actually_checked()
    {
        Assert.True(MaxExpansionSize >= 200_000, $"展開の上限 {MaxExpansionSize}");
        var condition = new JsonObject
        {
            ["resourceType"] = "Condition",
            ["meta"] = new JsonObject { ["profile"] = new JsonArray("http://jpfhir.jp/fhir/core/StructureDefinition/JP_Condition_Diagnosis") },
            ["clinicalStatus"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://terminology.hl7.org/CodeSystem/condition-clinical", ["code"] = "active" }) },
            ["code"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://medis.or.jp/CodeSystem/master-disease-exCode", ["code"] = "ZZZZ9999" }) },
            ["subject"] = new JsonObject { ["reference"] = "Patient/00000000-0000-4000-8000-000000000001" },
        };
        var product = Validate(Json(condition));
        Assert.True(product.Errors.Count > 0, $"存在しない病名の符号が誤りにならない：{product}");
        var defaultLimit = Validate(Json(condition), maxExpansionSize: 500);
        Assert.True(defaultLimit.Errors.Count == 0, $"対照（上限 500）でも誤りになる＝この試験は上限を確かめていない：{defaultLimit}");
    }

    [Fact]
    [Trait("Req", "T-V3")]
    public async Task AC_validation_T_V3_terminology_is_loaded_so_content_type_outside_the_list_is_an_error()
    {
        Assert.True(CanResolve("urn:ietf:bcp:13"));
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var doc = DocumentReferencesOf(BundleOf(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id), s.R1).OrderBy(VersionIdOf).Last().DeepClone();
        Assert.Empty(Validate(Json(doc)).Errors);
        doc["content"]![0]!["attachment"]!["contentType"] = "text/plain;charset=utf-8";
        var product = Validate(Json(doc));
        Assert.True(product.Errors.Count > 0, $"一覧にない contentType が誤りにならない：{product}");
        var withoutTerminology = Validate(Json(doc), loadTerminology: false);
        Assert.True(withoutTerminology.Errors.Count == 0, $"対照（用語集なし）でも誤りになる＝この試験は用語集の読み込みを確かめていない：{withoutTerminology}");
    }

    [Fact]
    [Trait("Req", "T-V4")]
    public async Task AC_validation_T_V4_content_type_json_passes_the_validator_but_is_rejected_by_the_reader()
    {
        var s = await SeedScenarioAsync(await SetUpReceptionAsync());
        var raw = RawBundle(await ExportFhirOkAsync(s.S.Tenant), s.P1.Id);
        var tampered = Tamper(raw, b => b["entry"]!.AsArray().Select(e => e!["resource"]!)
            .First(r => (string?)r["resourceType"] == "DocumentReference" && (string?)r["id"] == s.R1)["content"]![0]!["attachment"]!["contentType"] = "json");
        var outcome = Validate(tampered);
        Assert.True(outcome.Errors.Count == 0, $"E1 の観察（json は一覧にあるので通る）と違う：{outcome}"); // 検証器の「誤り0件」は正しさを意味しない
        AssertRejected(tampered, "contentType");
    }
}
