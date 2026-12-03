// 実験 E1：FHIR / JP Core 1.2.0 の狭い往復変換（#248）。
// 架空の患者（#87 の型）と、短い記録（仮の型）を JP Core の形で書き出し、JSON にして読み直し、Firely の検証器で検証し、
// ZERO の形に取り込み直して項目ごとに比べる。結果は Markdown の表で標準出力に出す（値は出さず、結果の種類だけ）。
//
// 使い方：./fetch-packages.sh のあとで dotnet run [-- --out <書き出したJSONを置くフォルダ>]
// パッケージの置き場所は環境変数 ZERO_E1_PACKAGES（既定は ~/.cache/zero-e1/packages）。
using System.Globalization;
using System.Text.Json;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.Experiments.E1;

var packageDir = Environment.GetEnvironmentVariable("ZERO_E1_PACKAGES")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "zero-e1", "packages");
var missing = FhirValidation.PackageFiles.Where(f => !File.Exists(Path.Combine(packageDir, f))).ToList();
if (missing.Count > 0)
{
    Console.Error.WriteLine("FHIR パッケージがありません（" + string.Join(", ", missing) + "）。先に ./fetch-packages.sh を動かしてください。");
    return 2;
}

string? outDir = null;
if (args.Length == 2 && args[0] == "--out")
{
    outDir = args[1];
    Directory.CreateDirectory(outDir);
}

var json = new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector).Pretty();
var ownDefinitions = OwnDefinitions.Load();
var validatorStandard = new FhirValidation(packageDir, []);
var validatorOwn = new FhirValidation(packageDir, ownDefinitions);

// 対照用：用語集（jpfhir-terminology.r4）を読み込まない検証器。MimeType（urn:ietf:bcp:13）の検査が、
// FHIR 本体・Firely の規則でなく用語集の一覧から来ていることを確かめるために使う。
var validatorNoTerminology = new FhirValidation(packageDir, FhirValidation.PackageFilesWithoutTerminology, []);

T RoundTripJson<T>(T resource, string name)
    where T : Resource
{
    var text = JsonSerializer.Serialize(resource, json);
    if (outDir is not null)
    {
        File.WriteAllText(Path.Combine(outDir, name + ".json"), text);
    }

    // 既定の読み方は厳しい（知らない要素・形の誤りは例外）。
    return JsonSerializer.Deserialize<T>(text, json) ?? throw new InvalidOperationException("読み直せませんでした。");
}

var findings = new SortedDictionary<string, int>(StringComparer.Ordinal);
void Validate(FhirValidation validator, Resource resource, string label)
{
    var outcome = validator.Validate(resource);
    foreach (var issue in outcome.Issue.Where(i => i.Severity is OperationOutcome.IssueSeverity.Error or OperationOutcome.IssueSeverity.Fatal or OperationOutcome.IssueSeverity.Warning))
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"{label} | {issue.Severity} | {issue.Details?.Text} @ {string.Join(",", issue.Expression)}");
        findings[key] = findings.GetValueOrDefault(key) + 1;
    }

    var key0 = label + " | 検証した件数";
    findings[key0] = findings.GetValueOrDefault(key0) + 1;
}

var patients = FictionalData.Patients();
var levels = new[] { ExportLevel.JpPatientOnly, ExportLevel.WithStandardHistory, ExportLevel.WithZeroExtensions };
var table = new Dictionary<string, Dictionary<ExportLevel, List<Outcome>>>(StringComparer.Ordinal);
var order = new List<string>();

foreach (var level in levels)
{
    var validator = level == ExportLevel.WithZeroExtensions ? validatorOwn : validatorStandard;
    foreach (var patient in patients)
    {
        var bundle = PatientMapping.Export(patient, level, FictionalData.InstitutionCode10);
        var back = RoundTripJson(bundle, string.Create(CultureInfo.InvariantCulture, $"{level}-patient-{patient.PatientNumber}"));
        Validate(validator, back, level + " / Bundle（まとめ）");
        foreach (var resource in back.Entry.Select(e => e.Resource).OfType<Resource>())
        {
            Validate(validator, resource, level + " / " + resource.TypeName);
        }

        var imported = PatientMapping.Import(back);
        foreach (var (field, original, importedValue) in Comparison.PatientFields(patient, imported))
        {
            if (!table.TryGetValue(field, out var byLevel))
            {
                byLevel = [];
                table[field] = byLevel;
                order.Add(field);
            }

            if (!byLevel.TryGetValue(level, out var list))
            {
                list = [];
                byLevel[level] = list;
            }

            list.Add(Comparison.Compare(original, importedValue));
        }
    }
}

static string Summary(List<Outcome> outcomes)
{
    var same = outcomes.Count(o => o == Outcome.Same);
    var lost = outcomes.Count(o => o == Outcome.Lost);
    var changed = outcomes.Count(o => o == Outcome.Changed);
    var empty = outcomes.Count(o => o == Outcome.BothEmpty);
    var verdict = changed > 0 ? "変わる" : lost > 0 ? "失われる" : same > 0 ? "一致" : "確かめていない";
    return string.Create(CultureInfo.InvariantCulture, $"{verdict}（一致{same}・失{lost}・変{changed}・空{empty}）");
}

Console.WriteLine("## 患者（架空の5人。各段の結果：一致・失われる・変わる・元も戻りも空の人数）");
Console.WriteLine();
Console.WriteLine("| 項目 | A：JP_Patient だけ | B：＋過去の版と Provenance | C：＋独自の拡張・コード |");
Console.WriteLine("| --- | --- | --- | --- |");
foreach (var field in order)
{
    if (Comparison.NotExportedFields.Contains(field))
    {
        // 書き出さないと決めた項目。戻りは常に空なので、往復の結果（失われる）ではない。どの段でも同じ。
        var outcomes = table[field][ExportLevel.JpPatientOnly];
        var note = string.Create(CultureInfo.InvariantCulture, $"書き出していない（往復を試していない。元に値あり{outcomes.Count(o => o != Outcome.BothEmpty)}・空{outcomes.Count(o => o == Outcome.BothEmpty)}）");
        Console.WriteLine($"| {field} | {note} | {note} | {note} |");
        continue;
    }

    Console.WriteLine($"| {field} | {Summary(table[field][ExportLevel.JpPatientOnly])} | {Summary(table[field][ExportLevel.WithStandardHistory])} | {Summary(table[field][ExportLevel.WithZeroExtensions])} |");
}

Console.WriteLine();
Console.WriteLine("## 短い記録（仮の型。JP_DocumentReference）");
Console.WriteLine();
var recordTable = new Dictionary<string, List<Outcome>>(StringComparer.Ordinal);
var recordOrder = new List<string>();
foreach (var record in FictionalData.Records())
{
    var doc = RecordMapping.Export(record);
    var back = RoundTripJson(doc, "record-" + record.Id.ToString("D"));
    Validate(validatorStandard, back, "記録 / DocumentReference");
    foreach (var (field, original, importedValue) in Comparison.RecordFields(record, RecordMapping.Import(back)))
    {
        if (!recordTable.TryGetValue(field, out var list))
        {
            list = [];
            recordTable[field] = list;
            recordOrder.Add(field);
        }

        list.Add(Comparison.Compare(original, importedValue));
    }
}

Console.WriteLine("| 項目 | 結果（2件：確定1・下書き1） |");
Console.WriteLine("| --- | --- |");
foreach (var field in recordOrder)
{
    Console.WriteLine($"| {field} | {Summary(recordTable[field])} |");
}

Console.WriteLine();
Console.WriteLine("## 検証の結果（Firely.Fhir.Validation。種類ごとの件数）");
Console.WriteLine();
foreach (var (key, count) in findings)
{
    Console.WriteLine($"- {key}：{count}");
}

Console.WriteLine();
Console.WriteLine("## 対照（わざと崩したデータで、検証器が検査していることを確かめる）");
Console.WriteLine();
foreach (var (label, resource, kind, expectation) in ControlCases.Build(patients[0], FictionalData.Records()[0]))
{
    var outcome = (kind switch
    {
        ControlValidator.Standard => validatorStandard,
        ControlValidator.WithOwnDefinitions => validatorOwn,
        ControlValidator.WithoutTerminology => validatorNoTerminology,
        _ => throw new InvalidOperationException("対照の検証器の種類が不明です。"),
    }).Validate(resource);
    var errors = outcome.Issue.Where(i => i.Severity is OperationOutcome.IssueSeverity.Error or OperationOutcome.IssueSeverity.Fatal).ToList();
    var warnings = outcome.Issue.Where(i => i.Severity == OperationOutcome.IssueSeverity.Warning).ToList();
    Console.WriteLine($"- {label}（期待：{expectation}）→ 誤り{errors.Count}・警告{warnings.Count}");
    foreach (var issue in errors.Concat(warnings).Take(3))
    {
        Console.WriteLine($"  - {issue.Severity}: {issue.Details?.Text} @ {string.Join(",", issue.Expression)}");
    }
}

if (FhirValidation.ClinsPackageFiles.All(f => File.Exists(Path.Combine(packageDir, f))))
{
    // 参考：同じ患者（A 段の形）を、JP-CLINS 1.13.0 の JP_Patient_eCS で検証する（./fetch-packages.sh --clins で取得したとき）。
    Console.WriteLine();
    Console.WriteLine("## 参考：JP-CLINS 1.13.0 の JP_Patient_eCS で検証した結果（A 段の形のまま、profile だけ差し替え）");
    Console.WriteLine();
    var clins = new FhirValidation(packageDir, FhirValidation.ClinsPackageFiles, []);
    var clinsFindings = new SortedDictionary<string, int>(StringComparer.Ordinal);
    foreach (var patient in patients)
    {
        var resource = PatientMapping.Export(patient, ExportLevel.JpPatientOnly, FictionalData.InstitutionCode10).Entry.Select(e => e.Resource).OfType<Patient>().Single();
        (resource.Meta ??= new Meta()).Profile = ["http://jpfhir.jp/fhir/eCS/StructureDefinition/JP_Patient_eCS"];
        var outcome = clins.Validate(resource);
        var errors = outcome.Issue.Where(i => i.Severity is OperationOutcome.IssueSeverity.Error or OperationOutcome.IssueSeverity.Fatal or OperationOutcome.IssueSeverity.Warning).ToList();
        var key0 = errors.Count == 0 ? "誤りも警告もなかった患者" : "誤りか警告のあった患者";
        clinsFindings[key0] = clinsFindings.GetValueOrDefault(key0) + 1;
        foreach (var issue in errors)
        {
            var key = string.Create(CultureInfo.InvariantCulture, $"{issue.Severity} | {issue.Details?.Text} @ {System.Text.RegularExpressions.Regex.Replace(string.Join(",", issue.Expression), @"\[\d+\]", "[n]")}");
            clinsFindings[key] = clinsFindings.GetValueOrDefault(key) + 1;
        }
    }

    foreach (var (key, count) in clinsFindings)
    {
        Console.WriteLine($"- {key}：{count}");
    }
}

return 0;
