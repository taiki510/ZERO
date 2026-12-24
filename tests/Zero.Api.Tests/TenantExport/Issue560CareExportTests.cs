using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.CareSupport;
using static Zero.Api.Tests.TenantExport.CareExportCatalog;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 診療支援層の保存先（care）を医療機関単位の書き出し・取り込みに入れる（#560、リスクA）の受入試験。
/// 設計メモ docs/specs/tenant-export.md 17節（特に 17.4・17.5・17.9）、ADR-0044。危険事象 HZ-313（取り込みで作業・連絡・割当が別の患者に結び付く）・HZ-203・HZ-213・HZ-302。
/// 実装より先に、実装者とは独立に qa が書いた。実装の前なので、ほとんどの試験は落ちる（実装の PR で Status=Pending を外す）。
///
/// 元のデータは、継続管理の通常の API ではなく、管理用の接続で care の表へ直接入れる（書き出し・取り込みの試験の基盤 <see cref="TenantExportTestBase"/> は
/// 連携元の構成を持たず、抽出と連携元の読みを通せないため）。入れる形は、通常の書き込みが作る形（開いた作業に子の行を入れてから閉じる、など）に合わせる。
/// 運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使い、実装の型は読まない。
///
/// 17.9 の4（使う形での確かめ）・5（移した後の最初の抽出）は、臨床安全レビューの必須の指摘を受けて足した。5 の場面だけは、閉じた作業の指紋を本物にするため、元の側で通常の API で作る。取り込み先に連携元の構成（CareSupport:Sources）を置く足場は、
/// 試験のコードだけで作る（TargetSite.App は設定を受けないので、target.Root.WithWebHostBuilder で UseSetting し、時計を差し替えた別のアプリを起動する）。元の側は、この試験の ConfigureHost で種類 zero にする。
/// この PR で書いていない 17.9 の項目（理由は PR 本文）：11（構成が別の実体を指す）は、実装の PR で足す。10 のうち「構成がない」の知らせだけを書いた。
///
/// 設計メモが決めていなくて推測した点：
/// Q1 拒んだときの出力は 447 と同じ「取り込みを拒みました：&lt;ファイル&gt; の &lt;行&gt; 行目 の項目 &lt;項目&gt; が規則 &lt;符号&gt; に反しています。」（Kernel の PortableImportException）。
///    行・項目は、複数の行にまたがる細工では照らさない。
/// Q2 care の項目名は camelCase（17.4 の表のとおり）。日時は "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'"。
/// Q3 c9・c17 の「操作を持たない職員」は、管理者だけの職員（Role.Admin のみ）・事務の職員で作る。care.task.handle を管理者・事務が持たないことは今の Operation の割り当てで確かめていない
///    （持っていれば、この2つは「拒まれない」で落ちる。そのときは職種を直す）。
/// Q4 版10を名乗る書き出しは、care/ を消し formatVersion を10にし、目録の care の行を戻したもの（<see cref="MakeVersion10"/>）。設計（17.6・17.9）の版8は、実装では版10（#554 が版9、#531 が版10を使った）。
/// Q5 取り込み先に構成がないとき、運用者の手順は CareSupport:Sources を読めない（ConfigOf に構成がない）ので、care.source_not_configured が出ると推測した。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "560")]
public sealed class Issue560CareExportTests : TenantExportTestBase
{
    private static readonly string ZeroPatientSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.SidBase + "patient-number";

    /// <summary>
    /// 元の側のアプリを、連携元の種類 zero（本体そのもの）にする。
    /// 注意：この型のすべての試験で、元の側は zero の構成で動く。鍵の system が example.invalid の場面（SeedCareAsync の既定）で元の側の API を読むと、
    /// 鍵の system の違いで「読めない」の結果になる。元の側で API を読む試験を足すときは、鍵を <see cref="ZeroPatientSystem"/> にするか、その結果を前提に書く（空の一致を防ぐ）。
    /// </summary>
    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("CareSupport:Sources:kakuu-01:Kind", "zero");
    }

    private const string Timestamp = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";
    private const string PatientSystem = "https://example.invalid/fhir/sid/kakuu-patient-number";
    private static readonly string[] CareTableNames = [.. Tables.Select(t => t.Table)];

    // ======================= 場面（17.9 の1。管理用の接続で入れる） =======================

    /// <summary>場面の中の ID（細工の試験が読む）。</summary>
    private sealed record CareScenario(
        Scenario S, string[] Numbers, Guid RunA, Guid RunB, Guid RunFailed,
        Guid EnrollP1, Guid EnrollP2Ended, Guid EnrollP2, Guid EnrollP3,
        Guid TaskDoneP1, Guid TaskCancelledP2, Guid TaskDoneP2, Guid TaskOpenP2, Guid TaskOpenP3,
        Guid AttemptP1, Guid AttemptP1Late, Guid RetractionP1, Guid AttemptOpenP2,
        Guid AssignP1Auto, Guid AssignP1Handoff1, Guid AssignP1Handoff2, Guid AssignOpenP2,
        Guid StaffA, Guid StaffB, Guid StaffC, Guid UserA)
    {
        public string P1 => S.PatientIds[0];
    }

    private static string G(Guid id) => id.ToString("D");

    /// <summary>
    /// 場面：患者3人（鍵はその医療機関の患者番号）。
    /// 患者1：登録（閉じた後も条件に当たり続けている）。対応済みの作業（連絡の試み2件、閉じた後の誤記の印、自動の割当と引継ぎ2回）。
    /// 患者2：終えた登録と、同じ鍵の新しい登録。取り消した作業 → 対応済みの作業 → 開いた作業（連絡と割当つき）。
    /// 患者3：開いた作業。設定の変更2回。抽出の実行3件（うち1件は連携元の失敗）。照会の記録。
    /// <paramref name="marker"/> は連絡・割当・閉じたメモに入れる目印（分離の試験で、別の医療機関の書き出しに出ないことを見る）。
    /// </summary>
    private async Task<CareScenario> SeedCareAsync(string code = "kakuu-01", string name = "架空第一クリニック", string marker = "", int slot = 0, string keySystem = PatientSystem)
    {
        var zero = keySystem != PatientSystem;
        var s = await SeedScenarioAsync(code, name, marker, slot);
        var t = s.Tenant.Id;
        var numbers = new List<string>();
        foreach (var p in s.PatientIds.Take(3))
            numbers.Add((await TextsAsync(Root.Database, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(p)))).Single());
        var staffA = s.AdminStaff1.StaffId;
        var staffB = s.AdminStaff2.StaffId;
        var staffC = s.Setup.PhysicianStaff.StaffId;
        var userA = Guid.Parse((await TextsAsync(Root.Database, "SELECT user_id::text FROM access.staff WHERE id = @s", ("s", staffA))).Single());

        var (runA, runB, runF) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (e1, e2o, e2, e3) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (t1, t2c, t2d, t2o, t3) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (a1, a1l, r1, a2) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (s1a, s1h1, s1h2, s2) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        string n1 = numbers[0], n2 = numbers[1], n3 = numbers[2];
        string key(string n) => $"'{keySystem}', '{n}'";
        // 本体を連携元にする試験（17.9 の4・5）では、本人の照らしの値を、本体の患者の最新の生年月日にする（でなければ読むたびに identity-mismatch になる）
        string birth(string n, string? literal) => zero
            ? $"(SELECT d.birth_date FROM patients.demographics_version d JOIN patients.patient pp ON pp.id = d.patient_id WHERE pp.tenant_id = '{G(t)}' AND pp.patient_number::text = '{n}' ORDER BY d.version DESC LIMIT 1)"
            : literal is null ? "NULL" : $"date '{literal}'";
        string at(int day, int hour = 9) => $"timestamptz '2026-06-{day:D2} {hour:D2}:00:00+00'";
        var sql = new StringBuilder();
        void add(string text) => sql.AppendLine(text);
        string run(Guid id, int day, string outcome, string asOf, string counts) =>
            $"INSERT INTO care.extraction_run (id, tenant_id, run_at, as_of_date, run_by, overdue_days, since_last_visit_days, early_window_days, repick_after_close_days, failsafe_setting_keys, visit_classes, outcome, enrolled_count, created_count, already_open_count, suppressed_count, unreadable_count, out_of_scope_count, not_matching_count) VALUES ('{G(id)}', '{G(t)}', {at(day)}, date '{asOf}', '{G(staffA)}', 14, 42, 7, 30, '{{}}', '{{AMB}}', '{outcome}', {counts});";
        add(run(runA, 1, "completed", "2026-06-01", "3, 2, 0, 0, 0, 0, 1"));
        add(run(runB, 8, "completed", "2026-06-08", "3, 1, 1, 1, 0, 0, 0"));
        add(run(runF, 15, "source_failed", "2026-06-15", "0, 0, 0, 0, 0, 0, 0"));
        string enroll(Guid id, string n, string status, string extra) =>
            $"INSERT INTO care.enrollment (id, tenant_id, patient_key_system, patient_key_value, program, status, primary_staff_id, started_at, started_by, ended_at, ended_by, end_reason, end_note, last_run_id, last_source_state, source_state_since_run_id, still_matching_closed_task_id, version, identity_birth_date) VALUES ('{G(id)}', '{G(t)}', {key(n)}, 'diabetes', '{status}', {extra});";
        add(enroll(e1, n1, "active", $"'{G(staffC)}', {at(1)}, '{G(staffA)}', NULL, NULL, NULL, NULL, '{G(runB)}', 'readable', '{G(runA)}', NULL, 3, {birth(n1, "1975-06-15")}"));
        add(enroll(e2o, n2, "ended", $"NULL, {at(1)}, '{G(staffA)}', {at(3)}, '{G(staffB)}', 'transferred', '{marker}転院（架空）', NULL, NULL, NULL, NULL, 2, {birth(n2, "1980-01-20")}"));
        add(enroll(e2, n2, "active", $"'{G(staffB)}', {at(4)}, '{G(staffA)}', NULL, NULL, NULL, NULL, '{G(runB)}', 'readable', '{G(runA)}', NULL, 1, {birth(n2, "1980-01-20")}"));
        add(enroll(e3, n3, "active", $"NULL, {at(4)}, '{G(staffA)}', NULL, NULL, NULL, NULL, '{G(runB)}', 'not_found', '{G(runB)}', NULL, 1, {birth(n3, null)}"));
        string task(Guid id, Guid enrollment, string n, Guid assignee, int day, string fp) =>
            $"INSERT INTO care.task (id, tenant_id, kind, enrollment_id, patient_key_system, patient_key_value, status, assignee_staff_id, created_at, created_by_run_id, fact_fingerprint, outcome, outcome_appointment_ref, cancel_reason, closed_at, closed_by, close_note, last_run_id, last_match_state, version) VALUES ('{G(id)}', '{G(t)}', 'missed_visit_follow_up', '{G(enrollment)}', {key(n)}, 'open', '{G(assignee)}', {at(day)}, '{G(runA)}', '{fp}', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 1);";
        string trigger(Guid id, int seq, string kind, string basis, string? reference) =>
            $"INSERT INTO care.task_trigger (tenant_id, task_id, seq, condition_kind, reference_basis, reference_ref, reference_date, threshold_days, elapsed_days, as_of_date) VALUES ('{G(t)}', '{G(id)}', {seq}, '{kind}', '{basis}', {(reference is null ? "NULL" : $"'{reference}'")}, date '2026-04-20', 14, 43, date '2026-06-01');";
        string assign(Guid id, Guid taskId, Guid? from, Guid to, string kind, string? memo, int day, Guid by) =>
            $"INSERT INTO care.task_assignment (id, tenant_id, task_id, from_staff_id, to_staff_id, kind, memo, changed_at, changed_by) VALUES ('{G(id)}', '{G(t)}', '{G(taskId)}', {(from is null ? "NULL" : $"'{G(from.Value)}'")}, '{G(to)}', '{kind}', {(memo is null ? "NULL" : $"'{memo}'")}, {at(day)}, '{G(by)}');";
        string attempt(Guid id, Guid taskId, int day, int hour, string result) =>
            $"INSERT INTO care.contact_attempt (id, tenant_id, task_id, entry_kind, client_request_id, attempted_at, method, result, note, entered_in_error_of, recorded_at, recorded_by) VALUES ('{G(id)}', '{G(t)}', '{G(taskId)}', 'attempt', '{G(Guid.NewGuid())}', {at(day, hour)}, 'phone', '{result}', '{marker}連絡のメモ（架空）', NULL, {at(day, hour + 1)}, '{G(staffC)}');";
        string closeDone(Guid id, string outcome, string? appointment, int day, string note) =>
            $"UPDATE care.task SET status = 'done', outcome = '{outcome}', outcome_appointment_ref = {(appointment is null ? "NULL" : $"'{appointment}'")}, closed_at = {at(day)}, closed_by = '{G(staffC)}', close_note = '{marker}{note}', version = 2 WHERE id = '{G(id)}';";

        // 患者1：対応済みの作業
        add(task(t1, e1, n1, staffB, 2, "fp-p1-a"));
        add(trigger(t1, 1, "since_last_visit", "last_visit", "enc-p1-1"));
        add(assign(s1a, t1, null, staffC, "auto", null, 2, staffA));
        add(assign(s1h1, t1, staffC, staffA, "handoff", $"{marker}引継ぎのメモ（架空）", 3, staffC));
        add(assign(s1h2, t1, staffA, staffB, "handoff", null, 4, staffA));
        add(attempt(a1, t1, 3, 10, "not_reached"));
        add(attempt(a1l, t1, 5, 10, "reached"));
        add(closeDone(t1, "appointment_booked", "ap-p1-1", 6, "予約を取った（架空）"));
        add($"INSERT INTO care.contact_attempt (id, tenant_id, task_id, entry_kind, client_request_id, attempted_at, method, result, note, entered_in_error_of, recorded_at, recorded_by) VALUES ('{G(r1)}', '{G(t)}', '{G(t1)}', 'retraction', '{G(Guid.NewGuid())}', NULL, NULL, NULL, '{marker}誤記の訂正（架空）', '{G(a1)}', {at(7)}, '{G(staffC)}');");
        add($"UPDATE care.enrollment SET still_matching_closed_task_id = '{G(t1)}' WHERE id = '{G(e1)}';");

        // 患者2：取り消した作業 → 対応済みの作業 → 開いた作業
        add(task(t2c, e2, n2, staffC, 4, "fp-p2-a"));
        add(trigger(t2c, 1, "appointment_overdue", "appointment", "ap-p2-1"));
        add(assign(Guid.NewGuid(), t2c, null, staffC, "auto", null, 4, staffA));
        add($"UPDATE care.task SET status = 'cancelled', cancel_reason = 'duplicate', closed_at = {at(5)}, closed_by = '{G(staffC)}', close_note = '{marker}重複（架空）', version = 2 WHERE id = '{G(t2c)}';");
        add(task(t2d, e2, n2, staffC, 6, "fp-p2-b"));
        add(trigger(t2d, 1, "since_last_visit", "no_visit_in_lookback", null));
        add(assign(Guid.NewGuid(), t2d, null, staffC, "auto", null, 6, staffA));
        add(closeDone(t2d, "unreachable", null, 8, "連絡がつかない（架空）"));
        add(task(t2o, e2, n2, staffC, 9, "fp-p2-c"));
        add(trigger(t2o, 1, "since_last_visit", "last_visit", "enc-p2-1"));
        add(assign(s2, t2o, null, staffC, "auto", $"{marker}割当のメモ（架空）", 9, staffA));
        add(attempt(a2, t2o, 10, 10, "message_left"));

        // 患者3：開いた作業
        add(task(t3, e3, n3, staffA, 9, "fp-p3-a"));
        add(trigger(t3, 1, "since_last_visit", "last_visit", "enc-p3-1"));
        add(assign(Guid.NewGuid(), t3, null, staffA, "auto", null, 9, staffA));

        // 設定の変更2回と、いまの状態
        const string K = "care.extraction.since_last_visit_days";
        add($"INSERT INTO care.setting_change (id, tenant_id, key, revision, old_value, value, reason, changed_by, changed_at) VALUES ('{G(Guid.NewGuid())}', '{G(t)}', '{K}', 1, NULL, '{{\"days\": 42}}', '最初の設定（架空）', '{G(userA)}', {at(1, 8)}), ('{G(Guid.NewGuid())}', '{G(t)}', '{K}', 2, '{{\"days\": 42}}', '{{\"days\": 56}}', '見直し（架空）', '{G(userA)}', {at(2, 8)});");
        add($"INSERT INTO care.setting (tenant_id, key, value, revision, updated_at, updated_by) VALUES ('{G(t)}', '{K}', '{{\"days\": 56}}', 2, {at(2, 8)}, '{G(userA)}');");
        add($"INSERT INTO care.source_patient_lookup (id, tenant_id, patient_key_system, patient_key_value, looked_up_by, looked_up_at, result) VALUES ('{G(Guid.NewGuid())}', '{G(t)}', {key(n1)}, '{G(staffA)}', {at(1, 8)}, 'readable'), ('{G(Guid.NewGuid())}', '{G(t)}', {key(n3)}, '{G(staffA)}', {at(4, 8)}, 'not_found');");

        // 主担当の履歴（#557）：患者2の今の登録の、登録のときの行
        add($"INSERT INTO care.enrollment_primary_staff_change (id, tenant_id, enrollment_id, enrollment_version, from_staff_id, to_staff_id, changed_at, changed_by) VALUES ('{G(Guid.NewGuid())}', '{G(t)}', '{G(e2)}', 1, NULL, '{G(staffB)}', {at(4)}, '{G(staffA)}');");

        await ExecAsync(Root.Database, sql.ToString());
        return new CareScenario(s, [.. numbers], runA, runB, runF, e1, e2o, e2, e3, t1, t2c, t2d, t2o, t3, a1, a1l, r1, a2, s1a, s1h1, s1h2, s2, staffA, staffB, staffC, userA);
    }

    // ---- 比べる ----

    private static async Task<SortedDictionary<string, List<string>>> CareSnapshotAsync(TestDatabase db, Guid tenantId)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in Tables)
            result[table.Table] = await TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table.Table} t WHERE tenant_id = @t ORDER BY {table.OrderBy}", ("t", tenantId));
        return result;
    }

    /// <summary>患者の鍵に結び付いた形（作業→鍵、連絡・割当・拾った理由→作業→鍵、誤記の印→試み→作業→鍵、登録の stillMatching→作業の鍵）。</summary>
    private static async Task<List<string>> KeyBindingsAsync(TestDatabase db, Guid tenantId)
    {
        var p = ("t", (object)tenantId);
        var list = new List<string>();
        list.AddRange(await TextsAsync(db, "SELECT 'task|' || id || '|' || patient_key_system || '|' || patient_key_value || '|enrollment ' || enrollment_id FROM care.task WHERE tenant_id = @t ORDER BY 1", p));
        list.AddRange(await TextsAsync(db, "SELECT 'attempt|' || a.id || '|task ' || a.task_id || '|' || t.patient_key_value FROM care.contact_attempt a JOIN care.task t ON t.tenant_id = a.tenant_id AND t.id = a.task_id WHERE a.tenant_id = @t ORDER BY 1", p));
        list.AddRange(await TextsAsync(db, "SELECT 'assignment|' || a.id || '|task ' || a.task_id || '|' || t.patient_key_value FROM care.task_assignment a JOIN care.task t ON t.tenant_id = a.tenant_id AND t.id = a.task_id WHERE a.tenant_id = @t ORDER BY 1", p));
        list.AddRange(await TextsAsync(db, "SELECT 'trigger|' || a.task_id || '|' || a.seq || '|' || t.patient_key_value FROM care.task_trigger a JOIN care.task t ON t.tenant_id = a.tenant_id AND t.id = a.task_id WHERE a.tenant_id = @t ORDER BY 1", p));
        list.AddRange(await TextsAsync(db, "SELECT 'retraction|' || r.id || '|attempt ' || r.entered_in_error_of || '|task ' || a.task_id || '|' || t.patient_key_value FROM care.contact_attempt r JOIN care.contact_attempt a ON a.tenant_id = r.tenant_id AND a.id = r.entered_in_error_of JOIN care.task t ON t.tenant_id = a.tenant_id AND t.id = a.task_id WHERE r.tenant_id = @t AND r.entry_kind = 'retraction' ORDER BY 1", p));
        list.AddRange(await TextsAsync(db, "SELECT 'still_matching|' || e.id || '|' || e.patient_key_value || '|' || t.patient_key_value FROM care.enrollment e JOIN care.task t ON t.tenant_id = e.tenant_id AND t.id = e.still_matching_closed_task_id WHERE e.tenant_id = @t ORDER BY 1", p));
        return list;
    }

    private static string CareFilesOf(string folder) =>
        string.Concat(FilesOf(folder).Where(f => f.StartsWith("care/", StringComparison.Ordinal)).Select(f => f + "\n" + File.ReadAllText(Path.Combine(folder, f))));

    private static async Task AssertNoCareRowsAsync(TargetSite target, Guid tenantId)
    {
        foreach (var table in CareTableNames)
            Assert.True(await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenantId)) == 0, $"{table} に行が入った");
    }

    // ======================= 1. 目録と書き出しのファイル（17.4・17.6） =======================

    [Fact]
    [Trait("Req", "#560-1")]
    public async Task Care_Export_ManifestIncludesCareAndNoLongerExcludesIt()
    {
        var x = await SeedCareAsync();
        var manifest = ManifestOf(await ExportOkAsync(x.S.Tenant));

        Assert.Contains(manifest["scope"]!["included"]!.AsArray(), v => (string?)v == "care");
        Assert.DoesNotContain(manifest["scope"]!["excluded"]!.AsArray(), v => (string?)v!["area"] == "care");
        Assert.NotNull(manifest["producer"]!["migrations"]!["care"]);
    }

    [Fact]
    [Trait("Req", "#560-1")]
    [Trait("Hazard", "HZ-313")]
    public async Task Care_Export_WritesEveryCareItemTypeAndNoSettingFileAndNoSourcePatientDetails()
    {
        var x = await SeedCareAsync();
        var folder = await ExportOkAsync(x.S.Tenant);

        foreach (var table in Exported) Assert.True(RowsOf(folder, table.File!).Count >= 1, $"{table.File} に行がない");
        Assert.DoesNotContain(FilesOf(folder), f => f.StartsWith("care/setting.", StringComparison.Ordinal)); // care.setting は作り直すので書き出さない
        var raw = CareFilesOf(folder);
        foreach (var fragment in new[] { "試験 太郎", "太郎", "000-0000" }) // 連携元の患者の氏名・電話番号は、もともと care に持たない
            Assert.DoesNotContain(fragment, raw, StringComparison.Ordinal);
        Assert.DoesNotContain("tenant_id", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("tenantId", raw, StringComparison.Ordinal);
    }

    // ======================= 2. 往復（17.9 の2） =======================

    [Fact]
    [Trait("Req", "#560-1")]
    [Trait("Hazard", "HZ-313")]
    public async Task Care_RoundTrip_RowsAreIdenticalAndReExportIsByteIdentical()
    {
        var x = await SeedCareAsync();
        var folder = await ExportOkAsync(x.S.Tenant);
        var before = await CareSnapshotAsync(Root.Database, x.S.Tenant.Id);
        foreach (var table in Tables) Assert.True(before[table.Table].Count >= 1, $"場面に {table.Table} の行がない");
        var target = await NewTargetAsync();

        await ImportOkAsync(target, folder);

        var after = await CareSnapshotAsync(target.Database, x.S.Tenant.Id);
        foreach (var table in Tables) Assert.Equal(before[table.Table], after[table.Table]); // 作り直した care.setting も、全部の列
        var again = await ExportOkAsync(x.S.Tenant, target.Database);
        Assert.Equal(CareFilesOf(folder), CareFilesOf(again));
    }

    // ======================= 3. 同じ患者に結び付いたまま（17.9 の3。主） =======================

    [Fact]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-313")]
    public async Task Care_RoundTrip_EveryTaskContactAndAssignmentStaysWithTheSamePatientKey()
    {
        var x = await SeedCareAsync();
        var before = await KeyBindingsAsync(Root.Database, x.S.Tenant.Id);
        Assert.True(before.Count >= 15, "場面が小さい");
        var target = await NewTargetAsync();

        await ImportOkAsync(target, await ExportOkAsync(x.S.Tenant));

        Assert.Equal(before, await KeyBindingsAsync(target.Database, x.S.Tenant.Id));
        // 閉じた作業の状態も同じ（閉じた作業は閉じたまま、開いた作業は開いたまま。HZ-203）
        Assert.Equal(
            await TextsAsync(Root.Database, "SELECT id || '|' || status || '|' || coalesce(outcome, '-') || '|' || coalesce(closed_at::text, '-') FROM care.task WHERE tenant_id = @t ORDER BY 1", ("t", x.S.Tenant.Id)),
            await TextsAsync(target.Database, "SELECT id || '|' || status || '|' || coalesce(outcome, '-') || '|' || coalesce(closed_at::text, '-') FROM care.task WHERE tenant_id = @t ORDER BY 1", ("t", x.S.Tenant.Id)));
    }

    // ======================= 6. 細工した書き出しを拒む（17.9 の6） =======================

    [Theory]
    [InlineData("c1", "care.task_patient_key_mismatch")]
    [InlineData("c2", "reference.missing")]
    [InlineData("c3", "care.retraction_of_retraction")]
    [InlineData("c4", "care.still_matching_task_mismatch")]
    [InlineData("c5", "care.attempt_after_close")]
    [InlineData("c6", "care.assignment_after_close")]
    [InlineData("c7a", "care.assignment_history_inconsistent")]
    [InlineData("c7b", "care.assignment_history_inconsistent")]
    [InlineData("c8a", "reference.missing")]
    [InlineData("c8b", "reference.missing")]
    [InlineData("c9", "role.not_held_at_time")]
    [InlineData("c10", "value.duplicate")]
    [InlineData("c11a", "care.setting_invalid")]
    [InlineData("c11b", "care.setting_history_inconsistent")]
    [InlineData("c12", "care.trigger_mismatch")]
    [InlineData("c14", "care.time_out_of_order")]
    [InlineData("c15", "reference.missing")]
    [InlineData("c16a", "care.trigger_mismatch")]
    [InlineData("c16b", "care.trigger_mismatch")]
    [InlineData("c17", "role.not_held_at_time")]
    [InlineData("c18", "value.invalid")]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-313")]
    public async Task Care_Import_RejectsEachTamperForTheIntendedRule(string tamper, string rule)
    {
        var x = await SeedCareAsync();
        // 操作を持たない職員は、書き出しの前に作る（書き出しの access.staff に入っていないと、職種より先に実在の確かめで reference.missing になる）
        var onlyAdmin = tamper is "c9" or "c17"
            ? await CreateStaffAsync(x.S.Tenant, "test-admin-91", "試験 管理者のみ", Role.Admin)
            : null;
        var folder = await ExportOkAsync(x.S.Tenant);
        var tampered = Clone(folder);
        Scenario? c = null;
        Guid foreignStaff = Guid.Empty;
        var target = await NewTargetAsync();
        if (tamper is "c8a" or "c8b")
        {
            // 取り込み先にある別の医療機関 C の職員（care.task.handle を持つ職種）。C の行単位のセキュリティの内側からは見えない
            c = await SeedScenarioAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
            foreignStaff = c.AdminStaff1.StaffId;
            await ImportOkAsync(target, await ExportOkAsync(c.Tenant));
        }

        var noRightUser = tamper == "c17"
            ? Guid.Parse((await TextsAsync(Root.Database, "SELECT user_id::text FROM access.staff WHERE id = @s", ("s", x.S.Setup.ClerkStaffId))).Single()) // 事務の職員の利用者
            : Guid.Empty;
        var (files, line) = Tamper(tamper, x, tampered, foreignStaff, onlyAdmin, noRightUser);
        var cBefore = c is null ? null : await CareSnapshotAsync(target.Database, c.Tenant.Id);

        var (exit, output) = await ImportAsync(target, tampered);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(files.Any(f => output.Contains(f, StringComparison.Ordinal)), $"{tamper}：拒んだファイルが {string.Join("・", files)} でない（出力：{output}）");
        if (line is { } l) Assert.True(output.Contains($"{files[0]} の {l} 行目", StringComparison.Ordinal), $"{tamper}：行の番号 {l} が出ない（出力：{output}）");
        await AssertNoCareRowsAsync(target, x.S.Tenant.Id);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", x.S.Tenant.Id)));
        // 出力に値（患者の鍵・メモ・連絡の内容・患者の ID）を出さない（DB の例外の文も出さない）
        foreach (var fragment in x.Numbers.Select(n => $"'{n}'").Concat(["連絡のメモ", "引継ぎのメモ", "割当のメモ", "誤記の訂正", x.P1, "violates", "23503", "23514", "23505"]))
            Assert.True(!output.Contains(fragment, StringComparison.Ordinal), $"{tamper}：出力に値か DB の例外が出た：{fragment}");
        if (c is not null) Assert.Equal(cBefore!, await CareSnapshotAsync(target.Database, c.Tenant.Id)); // 拒んだ取り込みで C は変わらない
    }

    /// <summary>細工を当て、(報告されうるファイル（先頭が行の番号を照らすファイル）, 行の番号) を返す。</summary>
    private static (string[] Files, int? Line) Tamper(string tamper, CareScenario x, string f, Guid foreignStaff, TestStaff? onlyAdmin, Guid noRightUser)
    {
        const string Task = "care/task.ndjson", Enroll = "care/enrollment.ndjson", Attempt = "care/contact_attempt.ndjson", Assign = "care/task_assignment.ndjson",
            Trigger = "care/task_trigger.ndjson", Change = "care/setting_change.ndjson";
        string late = new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToString(Timestamp, CultureInfo.InvariantCulture);
        string early = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToString(Timestamp, CultureInfo.InvariantCulture);
        static int LineOf(string folder, string file, string id, string field = "id") => RowsOf(folder, file).FindIndex(r => (string?)r[field] == id) + 1;
        switch (tamper)
        {
            case "c1": // 作業の鍵を、同じ医療機関の別の登録の患者の鍵にした（登録はそのまま）
            {
                var line = LineOf(f, Task, G(x.TaskDoneP1));
                Rewrite(f, Task, rows => { rows.Single(r => (string?)r["id"] == G(x.TaskDoneP1))["patientKeyValue"] = x.Numbers[1]; return rows; });
                return ([Task], line);
            }
            case "c2": // 誤記の印の taskId を別の患者の作業にした（enteredInErrorOf は元の作業の試みのまま）
            {
                var line = LineOf(f, Attempt, G(x.RetractionP1));
                Rewrite(f, Attempt, rows => { rows.Single(r => (string?)r["id"] == G(x.RetractionP1))["taskId"] = G(x.TaskOpenP2); return rows; });
                return ([Attempt], line);
            }
            case "c3": // 誤記の印の enteredInErrorOf を印の行にした。印の行どうしを指す形にするため、もう1件の印を足して互いに指させる
            {
                var second = G(Guid.NewGuid());
                Rewrite(f, Attempt, rows =>
                {
                    var first = rows.Single(r => (string?)r["id"] == G(x.RetractionP1));
                    var copy = (JsonObject)first.DeepClone();
                    copy["id"] = second;
                    copy["clientRequestId"] = G(Guid.NewGuid());
                    copy["enteredInErrorOf"] = G(x.RetractionP1);
                    rows.Add(copy);
                    return [.. rows.OrderBy(r => (string?)r["taskId"], StringComparer.Ordinal).ThenBy(r => (string?)r["recordedAt"], StringComparer.Ordinal).ThenBy(r => (string?)r["id"], StringComparer.Ordinal)];
                });
                return ([Attempt], null);
            }
            case "c4": // 登録の stillMatchingClosedTaskId を、別の患者の登録の閉じた作業にした（DB の外部キーも拒む。#1019）
            {
                var line = LineOf(f, Enroll, G(x.EnrollP1));
                Rewrite(f, Enroll, rows => { rows.Single(r => (string?)r["id"] == G(x.EnrollP1))["stillMatchingClosedTaskId"] = G(x.TaskDoneP2); return rows; });
                return ([Enroll], line);
            }
            case "c5": // 閉じた作業に、recordedAt が closedAt より後の attempt を足した
            {
                Rewrite(f, Attempt, rows =>
                {
                    var copy = (JsonObject)rows.Single(r => (string?)r["id"] == G(x.AttemptP1Late)).DeepClone();
                    copy["id"] = G(Guid.NewGuid());
                    copy["clientRequestId"] = G(Guid.NewGuid());
                    copy["attemptedAt"] = late;
                    copy["recordedAt"] = late;
                    rows.Add(copy);
                    return [.. rows.OrderBy(r => (string?)r["taskId"], StringComparer.Ordinal).ThenBy(r => (string?)r["recordedAt"], StringComparer.Ordinal).ThenBy(r => (string?)r["id"], StringComparer.Ordinal)];
                });
                return ([Attempt], null);
            }
            case "c6": // 閉じた作業に、changedAt が closedAt より後の引継ぎを足した
            {
                Rewrite(f, Assign, rows =>
                {
                    var copy = (JsonObject)rows.Single(r => (string?)r["id"] == G(x.AssignP1Handoff2)).DeepClone();
                    copy["id"] = G(Guid.NewGuid());
                    copy["fromStaffId"] = G(x.StaffB);
                    copy["toStaffId"] = G(x.StaffA);
                    copy["changedAt"] = late;
                    rows.Add(copy);
                    return [.. rows.OrderBy(r => (string?)r["taskId"], StringComparer.Ordinal).ThenBy(r => (string?)r["changedAt"], StringComparer.Ordinal).ThenBy(r => (string?)r["id"], StringComparer.Ordinal)];
                });
                // 作業の担当も最後の割当に合わせて、履歴の不整合ではなく「閉じた後」で拒まれる形にする
                Rewrite(f, Task, rows => { rows.Single(r => (string?)r["id"] == G(x.TaskDoneP1))["assigneeStaffId"] = G(x.StaffA); return rows; });
                return ([Assign], null);
            }
            case "c7a": // 作業の assigneeStaffId を、最後の割当の toStaffId と違う職員にした
            {
                var line = LineOf(f, Task, G(x.TaskOpenP2));
                Rewrite(f, Task, rows => { rows.Single(r => (string?)r["id"] == G(x.TaskOpenP2))["assigneeStaffId"] = G(x.StaffB); return rows; });
                return ([Task], line);
            }
            case "c7b": // 引継ぎの fromStaffId を、前の担当と違う職員にした
            {
                var line = LineOf(f, Assign, G(x.AssignP1Handoff1));
                Rewrite(f, Assign, rows => { rows.Single(r => (string?)r["id"] == G(x.AssignP1Handoff1))["fromStaffId"] = G(x.StaffB); return rows; });
                return ([Assign, Task], line);
            }
            case "c8a": // 割当の toStaffId を、取り込み先にある医療機関 C の職員にした（作業の担当と履歴はそろえる）
            {
                Rewrite(f, Assign, rows => { rows.Single(r => (string?)r["id"] == G(x.AssignOpenP2))["toStaffId"] = G(foreignStaff); return rows; });
                Rewrite(f, Task, rows => { rows.Single(r => (string?)r["id"] == G(x.TaskOpenP2))["assigneeStaffId"] = G(foreignStaff); return rows; });
                return ([Assign, Task], null);
            }
            case "c8b": // 連絡の recordedBy を C の職員にした
            {
                var line = LineOf(f, Attempt, G(x.AttemptOpenP2));
                Rewrite(f, Attempt, rows => { rows.Single(r => (string?)r["id"] == G(x.AttemptOpenP2))["recordedBy"] = G(foreignStaff); return rows; });
                return ([Attempt], line);
            }
            case "c9": // 割当の toStaffId を、changedAt の時点で care.task.handle を持たない職員（管理者の職種だけ）にした
            {
                var id = onlyAdmin!.StaffId;
                Rewrite(f, Assign, rows => { rows.Single(r => (string?)r["id"] == G(x.AssignOpenP2))["toStaffId"] = G(id); return rows; });
                Rewrite(f, Task, rows => { rows.Single(r => (string?)r["id"] == G(x.TaskOpenP2))["assigneeStaffId"] = G(id); return rows; });
                return ([Assign, Task], null);
            }
            case "c10": // 同じ鍵・同じ種類の開いた作業を2つにした（患者3の開いた作業を複製）
            {
                Rewrite(f, Task, rows =>
                {
                    var copy = (JsonObject)rows.Single(r => (string?)r["id"] == G(x.TaskOpenP3)).DeepClone();
                    copy["id"] = G(Guid.NewGuid());
                    copy["factFingerprint"] = "fp-duplicate";
                    rows.Add(copy);
                    return [.. rows.OrderBy(r => (string?)r["id"], StringComparer.Ordinal)];
                });
                return ([Task], null);
            }
            case "c11a": // 設定の変更の value を、形は正しいまま範囲の外の日数（{"days": 366}。上限は365）にした
            {
                Rewrite(f, Change, rows => { rows.Last()["value"] = "{\"days\": 366}"; return rows; });
                return ([Change], null);
            }
            case "c11b": // 設定の変更の revision を飛ばした
            {
                Rewrite(f, Change, rows => { rows.Last()["revision"] = 3; return rows; });
                return ([Change], null);
            }
            case "c12": // 拾った理由の asOfDate を、作った実行の日と違う日にした
            {
                var line = LineOf(f, Trigger, G(x.TaskOpenP3), "taskId");
                Rewrite(f, Trigger, rows => { rows.Single(r => (string?)r["taskId"] == G(x.TaskOpenP3))["asOfDate"] = "2026-05-01"; return rows; });
                return ([Trigger], line);
            }
            case "c14": // 誤記の印の recordedAt を、印を付けた試みの recordedAt より前にした
            {
                Rewrite(f, Attempt, rows =>
                {
                    rows.Single(r => (string?)r["id"] == G(x.RetractionP1))["recordedAt"] = early;
                    return [.. rows.OrderBy(r => (string?)r["taskId"], StringComparer.Ordinal).ThenBy(r => (string?)r["recordedAt"], StringComparer.Ordinal).ThenBy(r => (string?)r["id"], StringComparer.Ordinal)];
                });
                return ([Attempt], null);
            }
            case "c15": // 作業の createdByRunId を、書き出しの中にない実行の ID にした
            {
                var line = LineOf(f, Task, G(x.TaskOpenP3));
                Rewrite(f, Task, rows => { rows.Single(r => (string?)r["id"] == G(x.TaskOpenP3))["createdByRunId"] = G(Guid.NewGuid()); return rows; });
                return ([Task], line);
            }
            case "c16a": // ある作業の拾った理由の seq を飛ばした（1・3）
            {
                Rewrite(f, Trigger, rows =>
                {
                    var existing = rows.Single(r => (string?)r["taskId"] == G(x.TaskOpenP2));
                    var copy = (JsonObject)existing.DeepClone();
                    copy["seq"] = 3;
                    rows.Add(copy);
                    return [.. rows.OrderBy(r => (string?)r["taskId"], StringComparer.Ordinal).ThenBy(r => (int)r["seq"]!)];
                });
                return ([Trigger], null);
            }
            case "c16b": // 別の作業の拾った理由を0行にした
            {
                Rewrite(f, Trigger, rows => [.. rows.Where(r => (string?)r["taskId"] != G(x.TaskOpenP3))]);
                return ([Trigger, Task], null);
            }
            case "c17": // 設定の変更の changedBy を、そのキーの区分の設定を変えられる操作を持たない職員の利用者にした
            {
                Rewrite(f, Change, rows => { rows.Last()["changedBy"] = G(noRightUser); return rows; });
                return ([Change], null);
            }
            case "c18": // 作業の鍵の形を壊した（空の患者番号）
            {
                var line = LineOf(f, Task, G(x.TaskOpenP3));
                Rewrite(f, Task, rows => { rows.Single(r => (string?)r["id"] == G(x.TaskOpenP3))["patientKeyValue"] = " "; return rows; });
                return ([Task], line);
            }
            default: throw new ArgumentOutOfRangeException(nameof(tamper), tamper, "知らない細工");
        }
    }

    [Fact]
    [Trait("Req", "#560-2")]
    public async Task Care_Import_RefusesAnOldFormatThatCarriesCareFiles()
    {
        // 17.6：古い版を名乗りながら care/ のファイルを持つ書き出しは、知らない項目の種類として拒む（何も書かない）。(c13)
        var x = await SeedCareAsync();
        var old = Clone(await ExportOkAsync(x.S.Tenant));
        RewriteManifest(old, m => m["formatVersion"] = 10);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit != 0, output);
        await AssertNoCareRowsAsync(target, x.S.Tenant.Id);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t", ("t", x.S.Tenant.Id)));
    }

    // ======================= 7. 分離（17.9 の7） =======================

    [Fact]
    [Trait("Req", "#560-3")]
    [Trait("Hazard", "HZ-302")]
    public async Task Care_Export_ContainsNoRowOfOtherTenantAndImportDoesNotTouchOtherTenants()
    {
        // A と B に、同じ患者番号（同じ鍵）の登録と作業を作り、B だけの目印を連絡・割当・閉じたメモに入れる
        var a = await SeedCareAsync("kakuu-01", "架空第一クリニック", "", 0);
        var b = await SeedCareAsync("kakuu-02", "架空第二クリニック", MarkerB, 20);
        Assert.Equal(a.Numbers, b.Numbers); // 鍵が同じ（取り違えの起きやすい形）
        var folder = await ExportOkAsync(a.S.Tenant);

        var raw = CareFilesOf(folder);
        Assert.DoesNotContain(MarkerB, raw, StringComparison.Ordinal);
        foreach (var id in new[] { b.TaskDoneP1, b.TaskOpenP2, b.EnrollP1, b.AttemptP1, b.AssignP1Handoff1, b.RunA, b.StaffA, b.StaffB, b.StaffC, b.UserA })
            Assert.DoesNotContain(G(id), raw, StringComparison.Ordinal);
        foreach (var table in Exported)
            Assert.DoesNotContain(RowsOf(folder, table.File!), r => r.ToJsonString().Contains(MarkerB, StringComparison.Ordinal));

        // C の入った DB に A を取り込む。C の care の行は変わらず、A の作業は C のものとして現れない
        var target = await NewTargetAsync();
        var c = await SeedCareAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);
        await ImportOkAsync(target, await ExportOkAsync(c.S.Tenant));
        var cBefore = await CareSnapshotAsync(target.Database, c.S.Tenant.Id);
        await ImportOkAsync(target, folder);

        Assert.Equal(cBefore, await CareSnapshotAsync(target.Database, c.S.Tenant.Id));
        Assert.Equal(await CareSnapshotAsync(Root.Database, a.S.Tenant.Id), await CareSnapshotAsync(target.Database, a.S.Tenant.Id));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @c AND id IN (SELECT id FROM care.task WHERE tenant_id = @a)", ("c", c.S.Tenant.Id), ("a", a.S.Tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @c AND close_note LIKE '%' || @m || '%'", ("c", a.S.Tenant.Id), ("m", MarkerB)));
    }

    // ======================= 4・5. 使う形での確かめと、移した後の最初の抽出（17.9 の4・5。連携元は種類 zero） =======================

    /// <summary>取り込み先に、連携元を種類 zero にした別のアプリを起動し、取り込んだ管理者（運用者が戻したもの）で入る。</summary>
    private async Task<(Browser Browser, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> App)> TargetWithZeroSourceAsync(TargetSite target, Scenario s)
    {
        var app = target.Root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting($"CareSupport:Sources:{s.Tenant.Code}:Kind", "zero");
            builder.ConfigureServices(services =>
            {
                Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.RemoveAll<TimeProvider>(services);
                Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<TimeProvider>(services, Clock);
            });
        });
        var admin = s.AdminStaff1.User;
        var (exit, _, secret) = await ReissueAsync(target, s.Tenant.Code, admin.UserId);
        Assert.Equal(0, exit);
        var user = new TestUser(s.Tenant, admin.UserId, admin.DisplayName, OperatorPassword, secret!, IsAdmin: true);
        var browser = new Browser(app.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false }));
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(System.Net.HttpStatusCode.OK, login.StatusCode);
        return (browser, app);
    }

    [Fact]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-313")]
    public async Task Care_AfterImport_TaskDetailShowsTheSamePatientFromTheZeroSource()
    {
        var x = await SeedCareAsync(keySystem: ZeroPatientSystem);
        var folder = await ExportOkAsync(x.S.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var (targetAdmin, app) = await TargetWithZeroSourceAsync(target, x.S);
        await using var _ = app;
        var sourceAdmin = x.S.Admin1;

        var paths = new List<string> { "/api/care/tasks?state=open", "/api/care/tasks?state=closed" };
        foreach (var id in new[] { x.TaskDoneP1, x.TaskCancelledP2, x.TaskDoneP2, x.TaskOpenP2, x.TaskOpenP3 })
            paths.Add($"/api/care/tasks/{G(id)}");
        foreach (var path in paths)
            Assert.Equal(await BodyOkAsync(sourceAdmin, path), await BodyOkAsync(targetAdmin, path));

        // 元で患者が読めている（本人の照らしが通り、連携元の氏名・生年月日・患者番号が出ている）ことを確かめる。読めていないと「一致」は空の一致になる
        foreach (var (id, number) in new[] { (x.TaskDoneP1, x.Numbers[0]), (x.TaskOpenP2, x.Numbers[1]) })
        {
            var detail = JsonNode.Parse(await BodyOkAsync(targetAdmin, $"/api/care/tasks/{G(id)}"))!;
            Assert.True((bool?)detail["patient"]?["readable"] == true, $"取り込み先で作業 {G(id)} の患者が読めない");
            Assert.Equal(number, (string?)detail["patient"]?["patientKey"]?["value"]);
        }

        foreach (var number in x.Numbers)
        {
            var body = new JsonObject { ["patientKey"] = new JsonObject { ["system"] = ZeroPatientSystem, ["value"] = number } };
            using var fromSource = await sourceAdmin.PostAsync("/api/care/enrollments/search", body.DeepClone());
            using var fromTarget = await targetAdmin.PostAsync("/api/care/enrollments/search", body.DeepClone());
            Assert.Equal(System.Net.HttpStatusCode.OK, fromSource.StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.OK, fromTarget.StatusCode);
            Assert.Equal(WithoutTrace(await fromSource.Content.ReadAsStringAsync(Ct)), WithoutTrace(await fromTarget.Content.ReadAsStringAsync(Ct)));
        }
    }

    private static async Task<List<string>> TaskAndEnrollmentFactsAsync(TestDatabase db, Guid tenantId) =>
    [
        .. await TextsAsync(db, "SELECT patient_key_value || '|' || kind || '|' || status || '|' || fact_fingerprint FROM care.task WHERE tenant_id = @t ORDER BY 1", ("t", tenantId)),
        .. await TextsAsync(db, "SELECT patient_key_value || '|' || status || '|' || coalesce(last_source_state, '-') || '|' || (still_matching_closed_task_id IS NOT NULL)::text FROM care.enrollment WHERE tenant_id = @t ORDER BY 1", ("t", tenantId)),
    ];

    private static string RunWithoutIdentity(string body)
    {
        var json = JsonNode.Parse(body)!.AsObject();
        json.Remove("runId");
        json.Remove("runAt");
        json.Remove("traceId");
        return json.ToJsonString();
    }

    /// <summary>
    /// 17.9 の5。場面は、元の側で通常の API で作る（閉じた作業の指紋を、連携元 zero が計算した本物にするため。管理用の接続で入れた作り物の指紋では、抑える分岐を通らない）。
    /// 患者5：受診も予約もない（遡る期間に数える受診がない＝すぐに C2 に当たる）。抽出で作業ができ、unreachable で閉じる（事実は変わらない）。閉じた後の誤記の印は付けない。
    ///        → 次の抽出は、新しい作業を作らず「閉じた後も条件に当たり続けている」に数える（care-followup.md 6.4 の表の3行目）。
    /// 患者6：同じく作業ができ、連絡の試み（つながった）を記録して閉じ、閉じた後にその試みに誤記の印を付ける
    ///        → 次の抽出は、指紋が同じでも新しい作業を作る（6.4 の表の下の1つ目。逆の分岐）。
    /// 書き出しの後、元の側の抽出で両方の分岐を通ったこと（抑えた件数・その患者の鍵・作った件数）を先に確かめ、通っていなければ「空の一致」として落とす。
    /// そのうえで取り込み先の最初の抽出を、元の抽出と比べる。
    /// </summary>
    [Fact]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-203")]
    [Trait("Hazard", "HZ-313")]
    public async Task Care_AfterImport_FirstExtractionDoesNotRecreateClosedTasksWithUnchangedFacts()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var tenantId = s.Tenant.Id;
        var admin = s.Admin1; // 管理者（設定）と医師（台帳・抽出・作業）の職種を持つ

        async Task<JsonNode> OkJsonAsync(HttpResponseMessage response, System.Net.HttpStatusCode expected)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == expected, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
            return JsonNode.Parse(text)!;
        }

        JsonObject KeyOf(string number) => new() { ["system"] = ZeroPatientSystem, ["value"] = number };

        // 条件 C2（最終受診からの期間）を使う。値は架空の試験の値
        using (var setting = await admin.SendAsync(HttpMethod.Put, "/api/settings/care.extraction.since_last_visit_days", new JsonObject
        {
            ["value"] = new JsonObject { ["days"] = 42 }, ["useDefault"] = false, ["expectedRevision"] = 0, ["reason"] = "試験の設定（架空）",
        }))
        {
            await OkJsonAsync(setting, System.Net.HttpStatusCode.OK);
        }

        // 受診も予約もない患者を2人登録し、台帳に載せる
        var people = new[] { Person(5), Person(6) };
        people[0]["name"] = "試験　五郎";
        people[1]["name"] = "試験　六郎";
        var p5 = await RegisterOkAsync(s.Setup.Clerk, people[0]);
        var p6 = await RegisterOkAsync(s.Setup.Clerk, people[1]);
        foreach (var (patient, body) in new[] { (p5, people[0]), (p6, people[1]) })
        {
            var lookup = await EnrollmentSteps.UsableLookupAsync(admin, KeyOf(patient.Number));
            Assert.Equal((string)body["birthDate"]!, (string?)lookup["patient"]!["birthDate"]);
            using var enrolled = await EnrollmentSteps.SendEnrollAsync(admin, EnrollmentSteps.BodyOf(lookup));
            await OkJsonAsync(enrolled, System.Net.HttpStatusCode.Created);
        }

        // 元の側の最初の抽出：2人とも作業ができる
        using (var first = await admin.PostAsync("/api/care/extraction-runs"))
        {
            Assert.Equal(2, (int)(await OkJsonAsync(first, System.Net.HttpStatusCode.OK))["createdCount"]!);
        }

        async Task<(Guid Id, int Version)> OnlyTaskOfAsync(string number)
        {
            var rows = await TextsAsync(Root.Database, "SELECT id::text || '|' || version::text FROM care.task WHERE tenant_id = @t AND patient_key_value = @n", ("t", tenantId), ("n", number));
            var parts = Assert.Single(rows).Split('|');
            return (Guid.Parse(parts[0]), int.Parse(parts[1], CultureInfo.InvariantCulture));
        }

        var (t5, v5) = await OnlyTaskOfAsync(p5.Number);
        var (t6, _) = await OnlyTaskOfAsync(p6.Number);
        Clock.Advance(TimeSpan.FromMinutes(1)); // ログインの無操作の失効（既定10分）より短く進める

        // 患者5：連絡がつかないまま閉じる（事実は変わらない。誤記の印は付けない）
        // 「連絡がつかない」は誤記の印のない連絡の試みが1件以上あるときだけ選べる（care-followup.md 12.11 の7、#556）ので、つながらなかった試みを先に記録する。
        using (var notReached = await admin.PostAsync($"/api/care/tasks/{G(t5)}/contacts", new JsonObject
        {
            ["patientKey"] = KeyOf(p5.Number), ["clientRequestId"] = G(Guid.NewGuid()),
            ["attemptedAt"] = Clock.GetUtcNow().AddSeconds(-30).ToString("o", CultureInfo.InvariantCulture), ["method"] = "phone", ["result"] = "not_reached",
        }))
        {
            await OkJsonAsync(notReached, System.Net.HttpStatusCode.Created);
        }

        using (var closed = await admin.PostAsync($"/api/care/tasks/{G(t5)}/close", new JsonObject
        {
            ["patientKey"] = KeyOf(p5.Number), ["expectedVersion"] = v5, ["outcome"] = "unreachable", ["note"] = "連絡がつかない（架空）",
        }))
        {
            await OkJsonAsync(closed, System.Net.HttpStatusCode.OK);
        }

        // 患者6：つながったと記録して閉じ、閉じた後にその試みに誤記の印を付ける
        using (var contact = await admin.PostAsync($"/api/care/tasks/{G(t6)}/contacts", new JsonObject
        {
            ["patientKey"] = KeyOf(p6.Number), ["clientRequestId"] = G(Guid.NewGuid()),
            ["attemptedAt"] = Clock.GetUtcNow().AddSeconds(-30).ToString("o", CultureInfo.InvariantCulture), ["method"] = "phone", ["result"] = "reached", ["note"] = "つながった（架空）",
        }))
        {
            await OkJsonAsync(contact, System.Net.HttpStatusCode.Created);
        }

        var attempt6 = Guid.Parse((await TextsAsync(Root.Database, "SELECT id::text FROM care.contact_attempt WHERE tenant_id = @t AND task_id = @k AND entry_kind = 'attempt'", ("t", tenantId), ("k", t6))).Single());
        var (_, v6) = await OnlyTaskOfAsync(p6.Number);
        using (var closed = await admin.PostAsync($"/api/care/tasks/{G(t6)}/close", new JsonObject
        {
            ["patientKey"] = KeyOf(p6.Number), ["expectedVersion"] = v6, ["outcome"] = "other", ["note"] = "つながったので閉じた（架空）",
        }))
        {
            await OkJsonAsync(closed, System.Net.HttpStatusCode.OK);
        }

        Clock.Advance(TimeSpan.FromMinutes(1)); // ログインの無操作の失効（既定10分）より短く進める
        using (var retracted = await admin.PostAsync($"/api/care/tasks/{G(t6)}/contacts/{G(attempt6)}/retraction", new JsonObject
        {
            ["patientKey"] = KeyOf(p6.Number), ["clientRequestId"] = G(Guid.NewGuid()), ["reason"] = "別の患者への電話だった（架空）",
        }))
        {
            await OkJsonAsync(retracted, System.Net.HttpStatusCode.Created);
        }

        // 書き出す（元の側の次の抽出より前の状態）
        var folder = await ExportOkAsync(s.Tenant);
        var closed56 = new[] { t5, t6 };
        const string ClosedRows = "SELECT id::text || '|' || status || '|' || coalesce(outcome, '-') || '|' || closed_at::text || '|' || version::text || '|' || fact_fingerprint FROM care.task WHERE id = ANY(@ids) ORDER BY 1";
        var closedBefore = await TextsAsync(Root.Database, ClosedRows, ("ids", closed56));
        Assert.Equal(2, closedBefore.Count);

        // 元の側の次の抽出：守る分岐を通ったことを先に確かめる（通っていなければ、下の比較は空の一致になる）
        using var fromSource = await admin.PostAsync("/api/care/extraction-runs");
        var sourceText = await fromSource.Content.ReadAsStringAsync(Ct);
        Assert.Equal(System.Net.HttpStatusCode.OK, fromSource.StatusCode);
        var sourceRun = JsonNode.Parse(sourceText)!;
        Assert.Equal(1, (int)sourceRun["suppressedCount"]!); // 患者5を抑えた
        Assert.Equal(1, (int)sourceRun["createdCount"]!); // 患者6を拾い直した
        var sourceOpen = JsonNode.Parse(await BodyOkAsync(admin, "/api/care/tasks?state=open"))!;
        var stillMatching = sourceOpen["stillMatchingAfterClose"]!.AsArray();
        var only = Assert.Single(stillMatching)!;
        Assert.Equal(ZeroPatientSystem, (string?)only["patientKey"]?["system"]);
        Assert.Equal(p5.Number, (string?)only["patientKey"]?["value"]);
        Assert.Equal(G(t5), (string?)only["closedTaskId"]);
        Assert.Equal(1, await CountAsync(Root.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @t AND patient_key_value = @n", ("t", tenantId), ("n", p5.Number)));
        Assert.Equal(2, await CountAsync(Root.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @t AND patient_key_value = @n", ("t", tenantId), ("n", p6.Number)));

        // 取り込み先の最初の抽出（同じ時刻）を、元の抽出と比べる
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        var (targetAdmin, app) = await TargetWithZeroSourceAsync(target, s);
        await using var _ = app;
        Assert.Equal(closedBefore, await TextsAsync(target.Database, ClosedRows, ("ids", closed56)));
        using var fromTarget = await targetAdmin.PostAsync("/api/care/extraction-runs");
        Assert.Equal(System.Net.HttpStatusCode.OK, fromTarget.StatusCode);
        Assert.Equal(RunWithoutIdentity(sourceText), RunWithoutIdentity(await fromTarget.Content.ReadAsStringAsync(Ct)));

        // 作られる作業、「閉じた後も条件に当たり続けている」、「台帳の要確認」の件数と鍵が同じ
        Assert.Equal(await TaskAndEnrollmentFactsAsync(Root.Database, tenantId), await TaskAndEnrollmentFactsAsync(target.Database, tenantId));
        Assert.Equal(WithoutTrace(sourceOpen["stillMatchingAfterClose"]!.ToJsonString()),
            WithoutTrace(JsonNode.Parse(await BodyOkAsync(targetAdmin, "/api/care/tasks?state=open"))!["stillMatchingAfterClose"]!.ToJsonString()));
        // 閉じた作業は変わらない・患者5に新しい作業ができない・患者6には新しい作業が1つだけできる
        Assert.Equal(closedBefore, await TextsAsync(target.Database, ClosedRows, ("ids", closed56)));
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @t AND patient_key_value = @n", ("t", tenantId), ("n", p5.Number)));
        Assert.Equal(2, await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @t AND patient_key_value = @n", ("t", tenantId), ("n", p6.Number)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM care.enrollment WHERE tenant_id = @t AND last_source_state = 'identity_mismatch'", ("t", tenantId)));
    }

    // ======================= 8. 乱数の列（17.9 の8。防御ごとに数本） =======================

    [Theory]
    [InlineData(560_001)]
    [InlineData(560_002)]
    [InlineData(560_003)]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-313")]
    public async Task Care_RoundTrip_RandomOperationOrderNeverBindsATaskToAnotherPatientOrTenant(int seed)
    {
        // 種を固定した乱数で、2つの医療機関（同じ鍵を持つ患者）の継続管理の書き込みの順番を入れ替え、A を書き出して取り込み、
        // 作業・連絡・割当が元と同じ患者の鍵に結び付いたまま・A の書き出しに B の行がない・C が変わらないことを確かめる
        // （3つの防御：患者の鍵との結び付き、閉じた作業の不変、医療機関の分離。tenant-export.md 17.9 の8と、design-and-verification.md 3.5）。
        var random = new Random(seed);
        var kinds = new List<string>();
        var a = await SeedCareAsync("kakuu-01", "架空第一クリニック", "", 0);
        var b = await SeedCareAsync("kakuu-02", "架空第二クリニック", MarkerB, 20);
        var order = new List<string> { "a-first", "b-first" }.OrderBy(_ => random.Next()).ToList();
        kinds.AddRange(order);
        // 追加の操作（種類と順番だけを失敗の文に出す）：A・B のどちらかの開いた作業に連絡・引継ぎ・閉じる、をランダムに足す
        var tenants = new[] { a, b };
        for (var i = 0; i < 12; i++)
        {
            var who = tenants[random.Next(2)];
            var kind = random.Next(3);
            kinds.Add($"{(who == a ? "A" : "B")}:{kind}");
            switch (kind)
            {
                case 0:
                    await ExecAsync(Root.Database, "INSERT INTO care.contact_attempt (id, tenant_id, task_id, entry_kind, client_request_id, attempted_at, method, result, note, entered_in_error_of, recorded_at, recorded_by) SELECT @i, @t, @k, 'attempt', @r, now() - interval '1 hour', 'phone', 'not_reached', '乱数の連絡（架空）', NULL, now() - interval '30 minutes', @s WHERE EXISTS (SELECT 1 FROM care.task WHERE tenant_id = @t AND id = @k AND status = 'open')",
                        ("i", Guid.NewGuid()), ("t", who.S.Tenant.Id), ("k", who.TaskOpenP3), ("r", Guid.NewGuid()), ("s", who.StaffC));
                    break;
                case 1:
                    await ExecAsync(Root.Database, "INSERT INTO care.task_assignment (id, tenant_id, task_id, from_staff_id, to_staff_id, kind, memo, changed_at, changed_by) SELECT @i, @t, @k, l.to_staff_id, @to, 'handoff', '乱数の引継ぎ（架空）', now() - interval '10 minutes', @s FROM (SELECT a.to_staff_id FROM care.task_assignment a JOIN care.task k ON k.tenant_id = a.tenant_id AND k.id = a.task_id AND k.status = 'open' WHERE a.tenant_id = @t AND a.task_id = @k ORDER BY a.changed_at DESC, a.id DESC LIMIT 1) l WHERE l.to_staff_id <> @to",
                        ("i", Guid.NewGuid()), ("t", who.S.Tenant.Id), ("k", who.TaskOpenP3), ("to", who.StaffB), ("s", who.StaffA));
                    await ExecAsync(Root.Database, "UPDATE care.task SET assignee_staff_id = @to, version = version + 1 WHERE tenant_id = @t AND id = @k AND status = 'open' AND EXISTS (SELECT 1 FROM care.task_assignment WHERE tenant_id = @t AND task_id = @k AND to_staff_id = @to)", ("to", who.StaffB), ("t", who.S.Tenant.Id), ("k", who.TaskOpenP3));
                    break;
                default:
                    await ExecAsync(Root.Database, "UPDATE care.task SET status = 'done', outcome = 'other', closed_at = now(), closed_by = @s, close_note = '乱数で閉じた（架空）', version = version + 1 WHERE tenant_id = @t AND id = @k AND status = 'open'",
                        ("s", who.StaffA), ("t", who.S.Tenant.Id), ("k", who.TaskOpenP3));
                    break;
            }
        }

        var because = $"種 {seed}、操作の列：{string.Join(" ", kinds)}";
        var folder = await ExportOkAsync(a.S.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);

        Assert.True((await KeyBindingsAsync(Root.Database, a.S.Tenant.Id)).SequenceEqual(await KeyBindingsAsync(target.Database, a.S.Tenant.Id)), $"患者の鍵への結び付きが変わった。{because}");
        var raw = CareFilesOf(folder);
        Assert.False(raw.Contains(MarkerB, StringComparison.Ordinal) || raw.Contains(G(b.TaskOpenP3), StringComparison.Ordinal), $"A の書き出しに B の行がある。{because}");
        Assert.True((await CareSnapshotAsync(Root.Database, a.S.Tenant.Id)).SelectMany(p => p.Value).SequenceEqual((await CareSnapshotAsync(target.Database, a.S.Tenant.Id)).SelectMany(p => p.Value)), $"行が元と違う。{because}");
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @b", ("b", b.S.Tenant.Id)));
    }

    // ======================= 9. 古い版（17.9 の9） =======================

    [Fact]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-305")]
    public async Task Care_Import_OlderFormatIsReadWithoutCareAndSaysSo()
    {
        var x = await SeedCareAsync();
        var old = Clone(await ExportOkAsync(x.S.Tenant));
        MakeVersion10(old);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit == 0, output);
        Assert.Contains("care.not_in_export", output, StringComparison.Ordinal);
        await AssertNoCareRowsAsync(target, x.S.Tenant.Id);
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", x.S.Tenant.Id)));
    }

    /// <summary>今の書き出しを、版10の形（care/ のファイルと目録の行がなく、care は範囲の外）に直す。</summary>
    private static void MakeVersion10(string folder)
    {
        Issue345FormatVersionTests.MakeVersion11(folder); // #540 で版12に上げた
        var care = Path.Combine(folder, "care");
        if (Directory.Exists(care)) Directory.Delete(care, recursive: true);
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 10;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(e => ((string?)e!["path"] ?? "").StartsWith("care/", StringComparison.Ordinal)).ToList()) files.Remove(entry);
            var scope = m["scope"]!.AsObject();
            var included = scope["included"]!.AsArray();
            foreach (var v in included.Where(v => (string?)v == "care").ToList()) included.Remove(v);
            scope["excluded"]!.AsArray().Add(new JsonObject { ["area"] = "care", ["reason"] = "v1 の範囲外（診療支援層の継続管理の台帳・作業・連絡の記録。M5 の区切りで決める）" });
            if (m["producer"]?["migrations"] is JsonObject migrations) migrations.Remove("care");
        });
    }

    // ======================= 10. 知らせ（17.9 の10。構成がないとき） =======================

    [Fact]
    [Trait("Req", "#560-2")]
    [Trait("Hazard", "HZ-213")]
    public async Task Care_Import_ReportsMissingSourceConfigurationAndIdentityNotVerifiedWithoutShowingKeys()
    {
        var x = await SeedCareAsync();
        var target = await NewTargetAsync(); // 運用者の手順は、連携元の構成（CareSupport:Sources）を持たない

        var (exit, output) = await ImportAsync(target, await ExportOkAsync(x.S.Tenant));

        Assert.True(exit == 0, output); // 拒まない
        Assert.Contains("care.source_not_configured", output, StringComparison.Ordinal);
        Assert.Contains("care.source_identity_not_verified", output, StringComparison.Ordinal);
        foreach (var n in x.Numbers) Assert.DoesNotContain($"'{n}'", output, StringComparison.Ordinal);
        foreach (var fragment in new[] { "連絡のメモ", "引継ぎのメモ", PatientSystem })
            Assert.DoesNotContain(fragment, output, StringComparison.Ordinal);
        Assert.True(await CountAsync(target.Database, "SELECT count(*) FROM care.task WHERE tenant_id = @t", ("t", x.S.Tenant.Id)) >= 5);
    }

    [Fact]
    [Trait("Req", "#560-2")]
    public async Task Care_Import_WithoutActiveEnrollmentsDoesNotWarnAboutIdentity()
    {
        // 有効な登録が1件もない医療機関では、連携元の知らせ・本人の確かめの文を出さない（いつも出す文ではなく、active の登録があるときだけ）
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, await ExportOkAsync(s.Tenant));

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("care.source_not_configured", output, StringComparison.Ordinal);
        Assert.DoesNotContain("care.source_identity_not_verified", output, StringComparison.Ordinal);
    }
}
