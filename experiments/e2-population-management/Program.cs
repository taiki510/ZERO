// 実験 E2：標準の形式の架空データだけで動く患者集団管理の一例（#249）。
// 種を固定した架空の糖尿病の患者の集団を FHIR R4（JP Core 1.2.0 の形）の Bundle に書き出し、JSON にして読み直したものだけを入力にして、
// 「受診予定日を過ぎても受診のない患者を抽出し、担当に割り当てる」を動かす。受診予定日は2つの形（A：Appointment、B：JP_Encounter の planned）で試す。
// 割当は Task として、条件付きの作成（If-None-Exist）を使う transaction の Bundle に書き、手元でまねたサーバーに当てて、もう一度動かしても二重に作らないかを見る。
// 結果は Markdown で標準出力に出す。患者の値（氏名など）は出さず、筋書きの番号・件数・結果の種類だけを出す。
//
// 使い方：../e1-fhir-roundtrip/fetch-packages.sh のあとで dotnet run [-- --out <書き出したJSONを置くフォルダ>]
// パッケージの置き場所は環境変数 ZERO_E1_PACKAGES（既定は ~/.cache/zero-e1/packages）。E1 と同じものを使う。
using System.Globalization;
using System.Text.Json;
using Firely.Fhir.Packages;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.Experiments.E2;

var packageDir = Environment.GetEnvironmentVariable("ZERO_E1_PACKAGES")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "zero-e1", "packages");
var missing = FhirValidation.PackageFiles.Where(f => !File.Exists(Path.Combine(packageDir, f))).ToList();
if (missing.Count > 0)
{
    Console.Error.WriteLine("FHIR パッケージがありません（" + string.Join(", ", missing) + "）。先に ../e1-fhir-roundtrip/fetch-packages.sh を動かしてください。");
    return 2;
}

string? outDir = null;
if (args.Length == 2 && args[0] == "--out")
{
    outDir = args[1];
    Directory.CreateDirectory(outDir);
}

var settings = LoadSettings(Path.Combine(AppContext.BaseDirectory, "settings.e2.json"));
var json = new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector).Pretty();
var jsonOptions = new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);
var ownDefinitions = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "definitions"), "*.json")
    .Order(StringComparer.Ordinal)
    .Select(f => JsonSerializer.Deserialize<Resource>(File.ReadAllText(f), jsonOptions) ?? throw new InvalidOperationException("定義を読めません。"))
    .ToList();
var validator = new FhirValidation(packageDir, ownDefinitions);

var staff = FictionalPopulation.Staff();
var population = FictionalPopulation.Patients(settings.Seed, settings.RandomPatients);
var scenarios = population.Where(p => p.IsScenario).ToList();

Bundle RoundTrip(Bundle bundle, string name)
{
    var text = JsonSerializer.Serialize(bundle, json);
    if (outDir is not null)
    {
        File.WriteAllText(Path.Combine(outDir, name + ".json"), text);
    }

    // 既定の読み方は厳しい（知らない要素・形の誤りは例外）。ここから先は、この JSON から読んだものだけを使う。
    return JsonSerializer.Deserialize<Bundle>(text, json) ?? throw new InvalidOperationException("読み直せませんでした。");
}

var validation = new SortedDictionary<string, int>(StringComparer.Ordinal);
void ValidateAll(Bundle bundle, string label)
{
    foreach (var resource in new[] { (Resource)bundle }.Concat(bundle.Entry.Select(e => e.Resource).OfType<Resource>()))
    {
        var count = string.Create(CultureInfo.InvariantCulture, $"{label} / {resource.TypeName} | 検証した件数");
        validation[count] = validation.GetValueOrDefault(count) + 1;
        foreach (var issue in validator.Validate(resource).Issue.Where(i => i.Severity is OperationOutcome.IssueSeverity.Error or OperationOutcome.IssueSeverity.Fatal or OperationOutcome.IssueSeverity.Warning))
        {
            var key = string.Create(CultureInfo.InvariantCulture, $"{label} / {resource.TypeName} | {issue.Severity} | {issue.Details?.Text} @ {string.Join(",", issue.Expression)}");
            validation[key] = validation.GetValueOrDefault(key) + 1;
        }
    }
}

var output = new List<string>
{
    "# 実験 E2 の実行結果",
    string.Empty,
    string.Create(CultureInfo.InvariantCulture, $"設定（架空の値。製品の既定ではない）：基準日 {settings.ReferenceDate:yyyy-MM-dd}（{settings.Offset}）、超過日数 {settings.OverdueDays}、前倒しの許容 {settings.EarlyVisitDays} 日、受診に数える区分 {string.Join(",", settings.VisitClasses)}、担当の候補 {settings.AssigneePool.Count} 人、種 {settings.Seed}、種から作る患者 {settings.RandomPatients} 人"),
    string.Create(CultureInfo.InvariantCulture, $"架空の患者：{population.Count} 人（筋書き {scenarios.Count} 人、種から {population.Count - scenarios.Count} 人）。職員 {staff.Count} 人"),
    string.Empty,
};

var results = new Dictionary<ScheduleForm, IReadOnlyList<Decision>>();
var mismatches = 0;
foreach (var form in new[] { ScheduleForm.Appointment, ScheduleForm.PlannedEncounter })
{
    var tag = form == ScheduleForm.Appointment ? "A" : "B";
    var input = RoundTrip(FhirExport.Export(population, staff, form, settings.ReferenceDate, settings.Offset), "input-" + tag);
    ValidateAll(input, tag + " 入力");

    var decisions = PopulationManagement.Run(input, form, settings, out var writeBack);
    results[form] = decisions;
    var tasks = RoundTrip(writeBack, "writeback-" + tag);
    ValidateAll(tasks, tag + " 書き戻し");

    output.Add(string.Create(CultureInfo.InvariantCulture, $"## {tag}：{(form == ScheduleForm.Appointment ? "Appointment（FHIR 本体）" : "JP_Encounter の planned")}"));
    output.Add(string.Empty);
    output.Add("入力のリソースの数：" + string.Join("、", input.Entry.Where(e => e.Resource is not null).GroupBy(e => e.Resource!.TypeName).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + " " + g.Count().ToString(CultureInfo.InvariantCulture))));
    output.Add(string.Empty);
    output.Add("全員の結果の件数：" + string.Join("、", decisions.GroupBy(d => d.Outcome).OrderBy(g => g.Key).Select(g => g.Key + " " + g.Count().ToString(CultureInfo.InvariantCulture))));
    output.Add(string.Empty);
    output.Add("割当の先（新しく割り当てた分）：" + string.Join("、", decisions.Where(d => d.Outcome == Outcome.Assigned).GroupBy(d => d.Owner + (d.OwnerIsCareManager ? "（主担当）" : "（候補から）")).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + " " + g.Count().ToString(CultureInfo.InvariantCulture))));
    output.Add(string.Empty);
    output.Add(string.Create(CultureInfo.InvariantCulture, $"予定は fulfilled なのに受診の記録がない（食い違い）として抽出した件数：{decisions.Count(d => d.FulfilledWithoutVisit)}"));
    output.Add(string.Empty);
    output.Add("| 筋書き | 期待 | 結果 | 割当の先 | 一致 |");
    output.Add("| --- | --- | --- | --- | --- |");
    foreach (var s in scenarios)
    {
        var d = decisions.Single(x => x.PatientId == s.Id);
        var expected = form == ScheduleForm.Appointment ? s.ExpectedA : s.ExpectedB;
        var ownerOk = d.Outcome != Outcome.Assigned || s.ExpectedOwnerKind == ExpectedOwner.None
            || (s.ExpectedOwnerKind == ExpectedOwner.CareManager) == d.OwnerIsCareManager;
        var ok = expected == d.Outcome && ownerOk;
        if (!ok)
        {
            mismatches++;
        }

        var owner = d.Owner is null ? "－" : d.Owner + (d.Outcome == Outcome.Assigned ? (d.OwnerIsCareManager ? "（主担当）" : "（候補から）") : "（既存）");
        output.Add($"| {s.Label} | {expected} | {d.Outcome} | {owner} | {(ok ? "一致" : "**不一致**")} |");
    }

    output.Add(string.Empty);

    // 書き戻し：手元でまねたサーバーに当て、もう一度動かす。新しい作業が0件で、前に抽出した人が AlreadyAssigned になれば二重に作らない。
    var store = RoundTrip(input, "store-" + tag);
    var first = PopulationManagement.ApplyConditionalCreates(store, tasks);
    var again = PopulationManagement.ApplyConditionalCreates(store, tasks);
    var rerun = PopulationManagement.Run(RoundTrip(store, "store-after-" + tag), form, settings, out var writeBack2);
    output.Add(string.Create(CultureInfo.InvariantCulture,
        $"書き戻し（Task の条件付きの作成）：1回目 作成 {first.Created}・無視 {first.Ignored}・412 {first.PreconditionFailed}。同じ transaction の再送 作成 {again.Created}・無視 {again.Ignored}・412 {again.PreconditionFailed}。書き戻した後にもう一度抽出：新しい割当 {writeBack2.Entry.Count} 件、割当済み {rerun.Count(d => d.Outcome == Outcome.AlreadyAssigned)} 件（1回目の割当 {decisions.Count(d => d.Outcome == Outcome.Assigned)} 件＋既存 {decisions.Count(d => d.Outcome == Outcome.AlreadyAssigned)} 件）"));
    output.Add(string.Empty);

    // 判定（Assigned）と書き戻しの結果の照らし合わせ（PR #255 の臨床安全のレビューの必須1）。
    // Assigned と判定した予定について、書き戻した後のサーバーに開いた作業があるかを見る。ない患者は「割り当てた」と報告されるが、誰の作業にもなっていない。
    // 期待は、取り消した作業がある筋書き（S26）だけ。それ以外の患者が出たら不一致に数える。
    var openAfter = store.Entry.Select(e => e.Resource).OfType<Hl7.Fhir.Model.Task>()
        .Where(t => t.Status is Hl7.Fhir.Model.Task.TaskStatus.Draft or Hl7.Fhir.Model.Task.TaskStatus.Requested or Hl7.Fhir.Model.Task.TaskStatus.Received
            or Hl7.Fhir.Model.Task.TaskStatus.Accepted or Hl7.Fhir.Model.Task.TaskStatus.Ready or Hl7.Fhir.Model.Task.TaskStatus.InProgress or Hl7.Fhir.Model.Task.TaskStatus.OnHold)
        .SelectMany(t => t.Identifier.Where(i => i.System == FhirExport.TaskIdentifierSystem).Select(i => i.Value))
        .ToHashSet(StringComparer.Ordinal);
    var silentlyDropped = decisions.Where(d => d.Outcome == Outcome.Assigned && d.ScheduleReference is { } r && !openAfter.Contains(r)).Select(d => d.PatientId).ToList();
    var expectedDropped = new[] { "pt-S26" };
    var droppedOk = silentlyDropped.Order(StringComparer.Ordinal).SequenceEqual(expectedDropped);
    if (!droppedOk)
    {
        mismatches++;
    }

    output.Add(string.Create(CultureInfo.InvariantCulture,
        $"Assigned と判定したのに、書き戻した後に開いた作業がない患者：{silentlyDropped.Count} 人（{(silentlyDropped.Count == 0 ? "－" : string.Join("、", silentlyDropped.Select(id => population.Single(p => p.Id == id).Label)))}）。期待は S26 だけ：{(droppedOk ? "一致" : "**不一致**")}"));
    output.Add(string.Empty);
}

// A と B で結果が分かれた患者（筋書きと種から作った患者の両方）。
var a = results[ScheduleForm.Appointment].ToDictionary(d => d.PatientId, StringComparer.Ordinal);
var b = results[ScheduleForm.PlannedEncounter].ToDictionary(d => d.PatientId, StringComparer.Ordinal);
var diffs = population.Where(p => a[p.Id].Outcome != b[p.Id].Outcome).ToList();
output.Add("## A と B の違い");
output.Add(string.Empty);
output.Add(string.Create(CultureInfo.InvariantCulture, $"結果が分かれた患者：{diffs.Count} 人（うち種から作った患者 {diffs.Count(p => !p.IsScenario)} 人）"));
output.Add(string.Empty);
output.Add("| 患者 | A | B | 最後の予定の状態（筋書きの値） |");
output.Add("| --- | --- | --- | --- |");
foreach (var p in diffs)
{
    output.Add($"| {p.Label} | {a[p.Id].Outcome} | {b[p.Id].Outcome} | {(p.Schedules.Count == 0 ? "－" : p.Schedules[^1].State.ToString())} |");
}

output.Add(string.Empty);

// 使う検索の口が、FHIR 本体の SearchParameter と JP Core のサーバーの CapabilityStatement にあるか。
var packageSource = new FhirPackageSource(ModelInfo.ModelInspector, FhirValidation.PackageFiles.Select(f => Path.Combine(packageDir, f)).ToArray());
var jpServer = await packageSource.ResolveByCanonicalUriAsync("http://jpfhir.jp/fhir/core/CapabilityStatement/JP_Server_CapabilityStatement") as CapabilityStatement
    ?? throw new InvalidOperationException("JP Core のサーバーの CapabilityStatement が見つかりません。");
(string Resource, string Param, string Sp, string Use)[] searches =
[
    ("EpisodeOfCare", "status", "EpisodeOfCare-status", "A・B：管理中の登録を集める"),
    ("EpisodeOfCare", "type", "clinical-type", "A・B：糖尿病の管理（diab）に絞る"),
    ("EpisodeOfCare", "care-manager", "EpisodeOfCare-care-manager", "A・B：主担当（_include で一緒に取る）"),
    ("Appointment", "patient", "Appointment-patient", "A：患者ごとの予定"),
    ("Appointment", "status", "Appointment-status", "A：数える予定の状態"),
    ("Appointment", "date", "Appointment-date", "A：予定日"),
    ("Encounter", "patient", "clinical-patient", "A・B：患者ごとの受診"),
    ("Encounter", "status", "Encounter-status", "A・B：受診の状態（B では planned で予定も）"),
    ("Encounter", "class", "Encounter-class", "A・B：受診に数える区分"),
    ("Encounter", "date", "clinical-date", "A・B：受診日・予定日"),
    ("Encounter", "appointment", "Encounter-appointment", "A：受診が果たした予定"),
    ("Task", "identifier", "Task-identifier", "A・B：二重に作らない（If-None-Exist）"),
    ("Task", "code", "Task-code", "A・B：この作業の種類"),
    ("Task", "status", "Task-status", "A・B：開いている作業"),
    ("Task", "owner", "Task-owner", "A・B：担当ごとの作業の数"),
];
output.Add("## 使う検索の口");
output.Add(string.Empty);
output.Add("| リソース | 検索の口 | 使い道 | FHIR R4 本体の SearchParameter | JP Core のサーバーの CapabilityStatement |");
output.Add("| --- | --- | --- | --- | --- |");
foreach (var (resource, param, sp, use) in searches)
{
    var spFound = await packageSource.ResolveByCanonicalUriAsync("http://hl7.org/fhir/SearchParameter/" + sp) is SearchParameter def && def.Code == param;
    var csResource = jpServer.Rest.SelectMany(r => r.Resource).FirstOrDefault(r => r.Type == resource);
    var inCs = csResource is null ? "リソースなし" : csResource.SearchParam.Any(x => x.Name == param) ? "あり" : "口なし";
    output.Add($"| {resource} | {param} | {use} | {(spFound ? "あり" : "**なし**")} | {inCs} |");
}

output.Add(string.Empty);
var taskInCs = jpServer.Rest.SelectMany(r => r.Resource).FirstOrDefault(r => r.Type == "Task");
output.Add("JP Core のサーバーの CapabilityStatement に載っているリソース：" + string.Join("、", jpServer.Rest.SelectMany(r => r.Resource).Select(r => r.Type)));
output.Add(string.Empty);
output.Add("Task の作成（書き戻し）が JP Core のサーバーの CapabilityStatement にあるか：" + (taskInCs is null ? "なし（Task が載っていない）" : "あり"));
output.Add(string.Empty);

output.Add("## 検証（Firely、FHIR R4 本体・JP Core 1.2.0・用語集 2.2611.0・実験の独自のコード体系）");
output.Add(string.Empty);
output.Add("| 対象 | 件数 |");
output.Add("| --- | --- |");
foreach (var (key, count) in validation)
{
    output.Add($"| {key.Replace("|", "／", StringComparison.Ordinal)} | {count.ToString(CultureInfo.InvariantCulture)} |");
}

output.Add(string.Empty);

// 対照：わざと崩したリソース。「誤り0件」が、検証器が何も検査せずに通しただけではないことを確かめる。
var start = FhirExport.LocalDateTime(settings.ReferenceDate, settings.Offset, -20, 10, 0);
var noStart = new Appointment { Status = Appointment.AppointmentStatus.Booked };
noStart.Participant.Add(new Appointment.ParticipantComponent { Actor = new ResourceReference("Patient/pt-S01"), Status = ParticipationStatus.Accepted });
var noIntent = FhirExport.NewTask("pt-S01", "Appointment/x", FictionalPopulation.NurseB, start, settings.OverdueDays);
noIntent.Intent = null;
var unknownTaskCode = FhirExport.NewTask("pt-S01", "Appointment/x", FictionalPopulation.NurseB, start, settings.OverdueDays);
unknownTaskCode.Code = new CodeableConcept(FhirExport.TaskCodeSystem, "no-such-code");
var unknownEpisodeType = new EpisodeOfCare { Status = EpisodeOfCare.EpisodeOfCareStatus.Active, Patient = new ResourceReference("Patient/pt-S01") };
unknownEpisodeType.Type.Add(new CodeableConcept(FhirExport.EpisodeTypeSystem, "no-such-type"));
var badClass = new Encounter
{
    Meta = new Meta { Profile = [FhirExport.JpEncounter] },
    Status = Encounter.EncounterStatus.Planned,
    Class = new Coding(FhirExport.EncounterClassSystem, "NO-SUCH-CLASS"),
    Subject = new ResourceReference("Patient/pt-S01"),
};
var noIdentifier = new Patient { Meta = new Meta { Profile = [FhirExport.JpPatient] }, Gender = AdministrativeGender.Female };
(string Label, Resource Resource)[] controls =
[
    ("Appointment：booked なのに start・end がない（制約 app-3）", noStart),
    ("Task：intent がない（必須）", noIntent),
    ("Task：独自のコード体系にないコード（Task.code の束縛は example）", unknownTaskCode),
    ("EpisodeOfCare：episodeofcare-type にないコード（束縛は example）", unknownEpisodeType),
    ("JP_Encounter：class が v3-ActCode にないコード（束縛は extensible）", badClass),
    ("JP_Patient：identifier がない（JP Core で必須）", noIdentifier),
];
output.Add("## 対照（わざと崩したリソース）");
output.Add(string.Empty);
output.Add("| 崩し方 | 誤り | 警告 | 主な文言 |");
output.Add("| --- | --- | --- | --- |");
foreach (var (label, resource) in controls)
{
    var issues = validator.Validate(resource).Issue;
    var errors = issues.Where(i => i.Severity is OperationOutcome.IssueSeverity.Error or OperationOutcome.IssueSeverity.Fatal).ToList();
    var warnings = issues.Where(i => i.Severity == OperationOutcome.IssueSeverity.Warning).ToList();
    var first = errors.Concat(warnings).Select(i => i.Details?.Text).FirstOrDefault() ?? "－";
    output.Add(string.Create(CultureInfo.InvariantCulture, $"| {label} | {errors.Count} | {warnings.Count} | {first.Replace("|", "／", StringComparison.Ordinal)} |"));
}

output.Add(string.Empty);
output.Add(string.Create(CultureInfo.InvariantCulture, $"筋書きの期待との不一致：{mismatches} 件"));

foreach (var line in output)
{
    Console.WriteLine(line);
}

return mismatches == 0 ? 0 : 1;

static E2Settings LoadSettings(string path)
{
    using var doc = JsonDocument.Parse(File.ReadAllText(path));
    var r = doc.RootElement;
    return new E2Settings(
        DateOnly.ParseExact(r.GetProperty("referenceDate").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeSpan.Parse(r.GetProperty("timeZone").GetString()!.TrimStart('+'), CultureInfo.InvariantCulture),
        r.GetProperty("overdueDays").GetInt32(),
        r.GetProperty("earlyVisitDays").GetInt32(),
        r.GetProperty("visitClasses").EnumerateArray().Select(e => e.GetString()!).ToList(),
        r.GetProperty("assigneePool").EnumerateArray().Select(e => e.GetString()!).ToList(),
        r.GetProperty("seed").GetUInt64(),
        r.GetProperty("randomPatients").GetInt32());
}
