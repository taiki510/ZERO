using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Reception;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 医療機関単位の書き出しと、空の DB への取り込み（#274、リスクA）の受入試験の共通部分。実装より先に qa が書いた（設計メモ docs/specs/tenant-export.md、ADR-0028）。
/// 書き出し・取り込みは運用者の手順（起動の引数 --export-tenant / --import-tenant / --activate-tenant / --reissue-imported-admin。3.1節・6.3.2）で呼ぶ。
/// 実装の型はまだないので、運用者の手順の入口（OperatorCommands.TryRunAsync。今ある）・HTTP の API・DB の表と書き出しのファイルだけを使う。
/// 元の DB は <see cref="AuthTestBase.Root"/>（試験ごとの使い捨て）、取り込み先は <see cref="NewTarget"/> で作る別の使い捨ての DB。
/// 設計メモが決めていなくて推測した点（実装のとき食い違えば、設計メモか試験のどちらかを直す。最終報告にも書いた）：
/// (1) 運用者の手順は ConnectionStrings:Zero（実行用）と ConnectionStrings:ZeroMigration（移行用）の両方を設定から読む。
/// (2) 失敗は終了コード 0 以外で表す（標準エラーの文は捕まえない。値が出ないことは標準出力と書き出したファイルで見る）。
/// (3) 取り込みの前に、取り込み先は --migrate 済みで、かつ起動はしていない（起動時の移行で空の DB に変わりはない）。
/// (4) 取り込み先で管理者を戻す --reissue-imported-admin は、パスワードを標準入力の1行で受け、鍵は出力の otpauth:// の行（--create-initial-admin と同じ）。
/// (5) 監査の記録の行為の名前は tenant_export・tenant_import・imported_admin.reissued（設計メモ 6.1・6.2・6.3.2節の文字列そのまま）。
/// (6) 目録の項目名は 5.2節の例のまま（format・formatVersion・exportId・tenant・files[path,itemType,count,sha256]・auditArchive.chains）。
/// 架空のデータだけを使う。
/// </summary>
public abstract partial class TenantExportTestBase : Records.RecordsTestBase, IAsyncLifetime
{
    /// <summary>取り込んだ管理者に運用者が設定するパスワード（架空）。</summary>
    protected const string OperatorPassword = "Kakuu-Pass-Import2026x";

    protected const string MarkerB = "架空B印ZQ7";
    protected const string MarkerC = "架空C印XK3";

    private readonly List<DirectoryInfo> _temporaryDirectories = [];
    private readonly List<TargetSite> _targets = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var target in _targets) await target.DisposeAsync();
        foreach (var directory in _temporaryDirectories)
        {
            try { directory.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    // ---- 取り込み先 ----

    /// <summary>取り込み先（空の DB。--migrate 済み。アプリは必要になるまで起動しない）。</summary>
    protected internal sealed class TargetSite(ZeroApiFactory root, FakeClock clock, IReadOnlyDictionary<string, string?>? settings = null) : IAsyncDisposable
    {
        private WebApplicationFactory<Program>? _app;

        public ZeroApiFactory Root { get; } = root;

        /// <summary>
        /// 取り込み先の構成（例：継続管理の連携元 CareSupport:Sources。#560、tenant-export.md 17.9 の4・5・11）。アプリの起動と運用者の手順の両方に渡す
        /// （運用者が取り込み先に置く配置の構成）。既定は空。
        /// </summary>
        public IReadOnlyDictionary<string, string?> Settings { get; } = settings ?? new Dictionary<string, string?>();

        public TestDatabase Database => Root.Database;

        /// <summary>アプリを起動する（起動時の移行は、移行済みの DB には何もしない）。</summary>
        public WebApplicationFactory<Program> App => _app ??= Root.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            });
            foreach (var (name, value) in Settings) builder.UseSetting(name, value);
        });

        public Browser NewBrowser() =>
            new(App.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false })) { Database = Database };

        public async ValueTask DisposeAsync()
        {
            if (_app is not null) await _app.DisposeAsync();
            await Root.DisposeAsync();
        }
    }

    /// <summary>空の取り込み先を作り、運用者の手順 --migrate で移行まで済ませる。</summary>
    protected async Task<TargetSite> NewTargetAsync(IReadOnlyDictionary<string, string?>? settings = null)
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var target = new TargetSite(root, Clock, settings);
        _targets.Add(target);
        var (exit, _) = await RunAsync(root.Database, "", "--migrate");
        Assert.Equal(0, exit);
        return target;
    }

    // ---- 運用者の手順 ----

    private static IConfiguration ConfigOf(TestDatabase db, IReadOnlyDictionary<string, string?>? settings = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Zero"] = db.ConnectionString,
            ["ConnectionStrings:ZeroMigration"] = db.OwnerConnectionString,
        }.Concat(settings ?? new Dictionary<string, string?>())).Build();

    /// <summary>運用者の手順を呼ぶ。手順として認識されない（実装がまだない）ときは、その旨で落とす。</summary>
    protected internal static Task<(int Exit, string Output)> RunAsync(TestDatabase db, string standardInput, params string[] args) =>
        RunWithSettingsAsync(db, null, standardInput, args);

    /// <summary>運用者の手順を、接続文字列のほかの構成（<paramref name="settings"/>）つきで呼ぶ。</summary>
    protected internal static async Task<(int Exit, string Output)> RunWithSettingsAsync(
        TestDatabase db, IReadOnlyDictionary<string, string?>? settings, string standardInput, params string[] args)
    {
        var output = new StringWriter();
        var exit = await OperatorCommands.TryRunAsync(args, ConfigOf(db, settings), TestHostEnvironment.Testing, new StringReader(standardInput), output, Ct);
        Assert.True(exit.HasValue, $"運用者の手順 {args[0]} が認識されない（通常の起動に回った）");
        return (exit.Value, output.ToString());
    }

    protected DirectoryInfo NewTemporaryParent()
    {
        var directory = Directory.CreateTempSubdirectory("zero-export-");
        _temporaryDirectories.Add(directory);
        return directory;
    }

    /// <summary>書き出す（成功を確かめる）。書き出し先は、新しい一時フォルダの中の存在しないフォルダ。</summary>
    protected async Task<string> ExportOkAsync(TestTenant tenant, TestDatabase? from = null)
    {
        var destination = Path.Combine(NewTemporaryParent().FullName, "out");
        var (exit, _) = await RunAsync((from ?? Root.Database), "", "--export-tenant", tenant.Code, destination);
        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(destination, "manifest.json")));
        return destination;
    }

    protected internal static Task<(int Exit, string Output)> ImportAsync(TargetSite target, string folder) =>
        RunWithSettingsAsync(target.Database, target.Settings, "", "--import-tenant", folder);

    protected static async Task ImportOkAsync(TargetSite target, string folder)
    {
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"取り込みが {exit} で終わった：{output}");
    }

    /// <summary>取り込んだ管理者を運用者の口で戻す。成功なら鍵（バイト列）を返す。</summary>
    protected internal static async Task<(int Exit, string Output, byte[]? Secret)> ReissueAsync(TargetSite target, string tenantCode, string userId, string password = OperatorPassword)
    {
        var (exit, output) = await RunAsync(target.Database, password + "\n", "--reissue-imported-admin", tenantCode, userId);
        var uri = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("otpauth://totp/", StringComparison.Ordinal));
        byte[]? secret = null;
        if (uri is not null && Regex.Match(uri, @"[?&]secret=([A-Za-z2-7]+)") is { Success: true } match)
        {
            secret = Base32Decode(match.Groups[1].Value);
        }

        return (exit, output, secret);
    }

    protected async Task<(Browser Browser, TestUser User)> ReissueAndLoginAsync(TargetSite target, TestTenant tenant, string userId, string displayName)
    {
        var (exit, _, secret) = await ReissueAsync(target, tenant.Code, userId);
        Assert.Equal(0, exit);
        var user = new TestUser(tenant, userId, displayName, OperatorPassword, secret!, IsAdmin: true);
        var browser = target.NewBrowser();
        using var login = await browser.LoginAsync(user, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (browser, user);
    }

    protected internal static byte[] Base32Decode(string text)
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text.ToUpperInvariant())
        {
            buffer = (buffer << 5) | Alphabet.IndexOf(c, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }

        return [.. bytes];
    }

    protected static string Base32Encode(byte[] data)
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var sb = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0) sb.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    // ---- 書き出したフォルダの読み書き ----

    protected internal static readonly JsonSerializerOptions LineOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = false };

    protected internal static string[] LinesOf(string folder, string relative) =>
        File.ReadAllText(Path.Combine(folder, relative), new UTF8Encoding(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    protected internal static List<JsonObject> RowsOf(string folder, string relative) =>
        [.. LinesOf(folder, relative).Select(l => JsonNode.Parse(l)!.AsObject())];

    protected internal static JsonObject ManifestOf(string folder) => JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")))!.AsObject();

    /// <summary>フォルダの全ファイルの生のバイト列を、UTF-8 の文字列として1つにつなぐ（漏れの検査用。3.2節の日本語はそのまま書く）。</summary>
    protected internal static string RawOf(string folder) =>
        string.Concat(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => Encoding.UTF8.GetString(File.ReadAllBytes(f))));

    protected static IEnumerable<string> FilesOf(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal);

    /// <summary>書き出したフォルダを別の場所に複写する（細工の前）。</summary>
    protected string Clone(string folder)
    {
        var destination = Path.Combine(NewTemporaryParent().FullName, "tampered");
        CopyDirectory(folder, destination);
        return destination;
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var directory in Directory.GetDirectories(from)) CopyDirectory(directory, Path.Combine(to, Path.GetFileName(directory)));
    }

    /// <summary>
    /// ファイルの行を書き換え、目録の件数とハッシュ値を書き直す（目録の確かめを通した上で、中身の確かめを試すため。8節の5）。
    /// <paramref name="fixManifest"/> が false なら、目録は直さない（ハッシュ値の不一致の試験）。
    /// </summary>
    protected internal static void Rewrite(string folder, string relative, Func<List<JsonObject>, List<JsonObject>> edit, bool fixManifest = true)
    {
        var rows = edit(RowsOf(folder, relative));
        var text = string.Concat(rows.Select(r => r.ToJsonString(LineOptions) + "\n"));
        var bytes = new UTF8Encoding(false).GetBytes(text);
        File.WriteAllBytes(Path.Combine(folder, relative), bytes);
        if (!fixManifest) return;
        var manifest = ManifestOf(folder);
        var entry = manifest["files"]!.AsArray().Single(f => (string?)f!["path"] == relative)!;
        entry["count"] = rows.Count;
        entry["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes));
        File.WriteAllText(Path.Combine(folder, "manifest.json"), manifest.ToJsonString(LineOptions), new UTF8Encoding(false));
    }

    protected internal static void RewriteManifest(string folder, Action<JsonObject> edit)
    {
        var manifest = ManifestOf(folder);
        edit(manifest);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), manifest.ToJsonString(LineOptions), new UTF8Encoding(false));
    }

    // ---- DB の読み出し（管理用の接続。行単位のセキュリティを越える） ----

    protected internal static async Task<NpgsqlConnection> OpenAsync(TestDatabase db)
    {
        var connection = new NpgsqlConnection(db.AdminConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    protected internal static async Task<List<string>> TextsAsync(TestDatabase db, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAsync(db);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var list = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) list.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "");
        return list;
    }

    protected static async Task<long> CountAsync(TestDatabase db, string sql, params (string Name, object Value)[] parameters) =>
        long.Parse((await TextsAsync(db, sql, parameters)).Single(), CultureInfo.InvariantCulture);

    protected static Task<int> ExecAsync(TestDatabase db, string sql, params (string Name, object Value)[] parameters) =>
        ExecuteAsync(db, sql, parameters);

    private static async Task<int> ExecuteAsync(TestDatabase db, string sql, (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAsync(db);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>設計メモ 4.2節の v1 の範囲の表と、並べ方の鍵と、書き出さない列（列の割り当ての確かめと、行の比較に使う。実装の定数は読まない）。</summary>
    protected static readonly (string Table, string ItemType, string File, string[] NotExported)[] InScope =
    [
        ("access.user_account", "access.user", "access/user.ndjson",
            ["password_hash", "must_change_password", "temporary_until", "temporary_issued_by", "second_factor_secret", "second_factor_enrolled_by",
             "second_factor_last_step", "unfamiliar_failure_count", "unfamiliar_window_started_at", "unfamiliar_locked_until", "credential_status"]),
        ("access.staff", "access.staff", "access/staff.ndjson", ["register_request_id"]), // #84 の実装C：送り直しの照らしにだけ使う番号（staff-administration.md 14節）
        ("access.staff_role_change", "access.staff_role_change", "access/staff_role_change.ndjson", []),
        ("access.staff_change_request", "access.staff_change_request", "access/staff_change_request.ndjson", []), // #84 の実装B（staff-administration.md 14節）
        ("access.staff_change_decision", "access.staff_change_decision", "access/staff_change_decision.ndjson", []),
        ("access.user_usage_change", "access.user_usage_change", "access/user_usage_change.ndjson", []), // #84（staff-administration.md 14節）
        ("patients.patient", "patients.patient", "patients/patient.ndjson", []),
        ("patients.patient_number_counter", "patients.patient_number_counter", "patients/patient_number_counter.ndjson", []),
        ("patients.demographics_version", "patients.demographics_version", "patients/demographics_version.ndjson", ["name_kana_key"]),
        ("patients.registration_dismissed_candidate", "patients.registration_dismissed_candidate", "patients/registration_dismissed_candidate.ndjson", []),
        ("patients.correction_review_acknowledgement", "patients.correction_review_acknowledgement", "patients/correction_review_acknowledgement.ndjson", ["change_kind"]),
        ("patients.identity_link", "patients.identity_link", "patients/identity_link.ndjson", []),
        ("patients.identity_link_removal", "patients.identity_link_removal", "patients/identity_link_removal.ndjson", ["patient_low", "patient_high"]),
        // 保険の記録（#612。insurance.md 8節）。4表とも全列を書き出す（今の版は作り直さない。版の表が正本）
        ("patients.insurance", "patients.insurance", "patients/insurance.ndjson", []),
        ("patients.insurance_version", "patients.insurance_version", "patients/insurance_version.ndjson", []),
        ("patients.insurance_verification", "patients.insurance_verification", "patients/insurance_verification.ndjson", []),
        ("patients.insurance_review_acknowledgement", "patients.insurance_review_acknowledgement", "patients/insurance_review_acknowledgement.ndjson", []),
        // 患者の背景（#609。tenant-export.md 30節）。5表とも全列を書き出す（台帳も作り直さない）
        ("patients.background_entry", "patients.background_entry", "patients/background_entry.ndjson", []),
        ("patients.allergy_entry_version", "patients.allergy_entry_version", "patients/allergy_entry_version.ndjson", []),
        ("patients.medical_history_entry_version", "patients.medical_history_entry_version", "patients/medical_history_entry_version.ndjson", []),
        ("patients.outside_medication_entry_version", "patients.outside_medication_entry_version", "patients/outside_medication_entry_version.ndjson", []),
        ("patients.background_section_event", "patients.background_section_event", "patients/background_section_event.ndjson", []),
        ("reception.department", "reception.department", "reception/department.ndjson", []),
        ("reception.encounter", "reception.encounter", "reception/encounter.ndjson", []),
        ("reception.encounter_status_change", "reception.encounter_status_change", "reception/encounter_status_change.ndjson", []),
        ("reception.encounter_state", "(rebuilt)", "", []),
        ("reception.patient_day", "(rebuilt)", "", []),
        ("reception.appointment", "reception.appointment", "reception/appointment.ndjson", []), // #345（appointments.md 5.3）
        ("reception.appointment_event", "reception.appointment_event", "reception/appointment_event.ndjson", []),
        ("reception.appointment_state", "(rebuilt)", "", []),
        ("records.clinical_record", "records.clinical_record", "records/clinical_record.ndjson", []),
        ("records.record_draft", "records.record_draft", "records/record_draft.ndjson", []),
        ("records.record_version", "records.record_version", "records/record_version.ndjson", []),
        // #422（record-corrections.md 13節）：取消と下書きの破棄の表も書き出す。ファイル名は他の表と同じ形（推測）
        ("records.record_voiding", "records.record_voiding", "records/record_voiding.ndjson", []),
        ("records.record_draft_discard", "records.record_draft_discard", "records/record_draft_discard.ndjson", []),
        // #547（record-templates.md 9節）：記録のひな形の3つの表。全列を書き出す
        ("records.record_template", "records.record_template", "records/record_template.ndjson", []),
        ("records.record_template_item", "records.record_template_item", "records/record_template_item.ndjson", []),
        ("records.record_template_choice", "records.record_template_choice", "records/record_template_choice.ndjson", []),
        // #447（tenant-export.md 15.4）：処方の6つの表。書き出さない列は OrdersExportCatalog に1つだけ置く
        .. OrdersExportCatalog.Tables,
    ];

    /// <summary>
    /// 取り込み先で番号を振り直す表（設計メモ 3.1節。#384）。DB 全体で1つの連番の番号（id）は、値ではなく、その医療機関の中での並びの順（1から）で比べる。
    /// 番号を書き出したまま入れると、書き出した側が共有の連番を動かせるため（#394 のレビュー）。
    /// </summary>
    protected static readonly IReadOnlySet<string> RenumberedOnImport = new HashSet<string>(StringComparer.Ordinal) { "access.staff_role_change" };

    /// <summary>
    /// 書き出すが、取り込みで値を進める列（staff-administration.md 14節。取り込みは資格情報を捨てるので、資格情報の版を1つ進める。#84）。行の比較からは除き、
    /// 書き出しの値にちょうど1を足した値になることは Issue84UsageExportTests の SA70_part_A_the_usage_status_and_the_history_survive_the_round_trip_… が確かめる。
    /// </summary>
    private static readonly IReadOnlySet<(string Table, string Column)> AdvancedOnImport = new HashSet<(string, string)> { ("access.user_account", "credential_revision") };

    /// <summary>
    /// 取り込んだ先から書き出し直したときの、ファイルの中身。元のバイト列と同じで、違うのは <see cref="AdvancedOnImport"/> の1項目
    /// （利用者の credentialRevision がちょうど1つ増える。staff-administration.md 5.1）だけ。
    /// </summary>
    protected static byte[] ExpectedAfterImport(string folder, string path)
    {
        var bytes = File.ReadAllBytes(Path.Combine(folder, path));
        if (path != "access/user.ndjson") return bytes;
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        var advanced = System.Text.RegularExpressions.Regex.Replace(
            text, "\"credentialRevision\":([0-9]+)", m => $"\"credentialRevision\":{int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 1}");
        Assert.NotEqual(text, advanced);
        return System.Text.Encoding.UTF8.GetBytes(advanced);
    }

    /// <summary>
    /// 行の比較（7.1節の (1)）の対象の表の、その医療機関の全行を、全部の列で比べられる文字列にして読む。書き出さない列は除く（作り直した列は含める）。
    /// 取り込み先で番号を振り直す表（<see cref="RenumberedOnImport"/>）の id は、医療機関の中での番号の順位に置き換える（並びの順まで比べる）。
    /// </summary>
    protected static async Task<SortedDictionary<string, List<string>>> SnapshotAsync(TestDatabase db, Guid tenantId)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (table, _, _, notExported) in InScope)
        {
            // 書き出さないが取り込みで同じ値に入れ直す列（name_kana_key、処方の content_complete など。#447）は落とさずに比べる
            var drop = string.Concat(notExported.Where(c => c != "name_kana_key" && !OrdersExportCatalog.RebuiltColumns.Contains(c))
                .Concat(AdvancedOnImport.Where(c => c.Table == table).Select(c => c.Column)).Select(c => $" - '{c}'"));
            var rank = RenumberedOnImport.Contains(table) ? " || jsonb_build_object('id', row_number() OVER (ORDER BY t.id))" : "";
            var sql = $"SELECT ((to_jsonb(t) - 'tenant_id'{drop}){rank})::text AS j FROM {table} t WHERE t.tenant_id = @t ORDER BY 1";
            result[table] = await TextsAsync(db, sql, ("t", tenantId));
        }

        return result;
    }

    protected static void AssertSnapshotsEqual(SortedDictionary<string, List<string>> expected, SortedDictionary<string, List<string>> actual, string because = "")
    {
        Assert.Equal(expected.Keys, actual.Keys);
        foreach (var (table, rows) in expected)
        {
            Assert.True(rows.SequenceEqual(actual[table]), $"{because} 表 {table} の行が元と違う（元 {rows.Count} 行、取り込み先 {actual[table].Count} 行）"
                + (rows.Count == actual[table].Count ? "：" + FirstDifference(rows, actual[table]) : ""));
        }
    }

    private static string FirstDifference(List<string> expected, List<string> actual)
    {
        for (var i = 0; i < expected.Count; i++)
        {
            if (expected[i] != actual[i])
            {
                // 値は出さず、違う列の名前だけを出す
                var a = JsonNode.Parse(expected[i])!.AsObject();
                var b = JsonNode.Parse(actual[i])!.AsObject();
                return $"{i} 行目の列 " + string.Join(",", a.Select(p => p.Key).Where(k => a[k]?.ToJsonString() != b[k]?.ToJsonString()));
            }
        }

        return "";
    }

    protected static async Task<Dictionary<string, long>> CountsAsync(TestDatabase db, Guid tenantId)
    {
        var counts = new Dictionary<string, long>();
        foreach (var (table, _, _, _) in InScope) counts[table] = await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenantId));
        return counts;
    }

    protected static Task<List<string>> TenantsOfAsync(TestDatabase db) => TextsAsync(db, "SELECT id::text FROM tenancy.tenant ORDER BY 1");

    // ---- 架空の場面（7.3節。通常の API で作る） ----

    /// <summary>職種を外して戻すまでの間（アプリの時計）。時計のずれの幅（前後10分。#1634、tenant-import-retry.md 7.2節）の外にも、職種を持たない時点ができる長さにする。</summary>
    private static readonly TimeSpan RoleGap = TimeSpan.FromMinutes(30);

    /// <summary>
    /// 職種を外した後に時計を進め、職種を持たない間の真ん中の時刻（前後の変更のどちらからも15分）を返す。無操作の失効（既定10分）より長く進めるので、
    /// 後で使う職員はここでログインし直す。
    /// </summary>
    protected async Task<string> PassRoleGapAsync(params (Browser Browser, TestStaff Staff)[] stayLoggedIn)
    {
        var middle = Clock.GetUtcNow() + (RoleGap / 2);
        Clock.Advance(RoleGap);
        foreach (var (browser, staff) in stayLoggedIn)
        {
            await browser.VisitAsync(); // 前のセッションの利用者に結び付いた要求用トークンを、未ログインのものに替える
            Assert.Equal(HttpStatusCode.OK, (await browser.LoginAsync(staff.User, Clock.GetUtcNow())).StatusCode);
        }

        return middle.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
    }

    /// <summary>場面の中の ID（細工の試験と、使う形での確かめが読む）。</summary>
    protected sealed record Scenario(
        Setup Setup, TestTenant Tenant, string Marker, int Slot,
        Browser Admin1, Browser Admin2, TestStaff AdminStaff1, TestStaff AdminStaff2,
        string[] PatientIds, string[] EncounterIds, string[] RecordIds, string[]? AppointmentIds = null)
    {
        /// <summary>事務（<c>Setup.Clerk</c>）の職員。時計を進めた後にログインし直すときに使う。</summary>
        public TestStaff? ClerkStaff { get; init; }

        /// <summary>場面の職員（管理者2人・事務・医師）のブラウザ。</summary>
        public (Browser, TestStaff)[] Everyone => [(Admin2, AdminStaff2), (Admin1, AdminStaff1), (Setup.Clerk, ClerkStaff!), (Setup.Physician, Setup.PhysicianStaff)];
    }

    /// <summary>
    /// 7.3節の場面：患者 4 人（連絡先の訂正・識別情報の訂正・訂正後の確かめ終わり・別人として登録（候補つき）・同一人物の疑いの印と外した記録・有効な印）、
    /// 受付の 5 つの状態（受付済み・診察中（下書きあり）・診察終了（確定した記録）・会計待ち（会計連携へ送った）・取消（理由つき））、同じ患者・同じ日の 2 件目、確定前の下書き、確定した記録。
    /// 氏名に全角空白、SOAP の欄に改行と全角文字と長い欄。<paramref name="slot"/> は利用者IDの重複を避ける番号（医療機関ごとに違う値）。
    /// 管理者 2 人は職種に医師も持つ（取り込み先で管理者だけで API を読めるように。6.3.3 の試験で使う）。
    /// 設計メモが決めていないので推測した点：訂正後の確かめ終わりは医師が行う。有効な印のある患者の受付は identityLinkAcknowledged を true で送る。
    /// </summary>
    protected async Task<Scenario> SeedScenarioAsync(string code, string displayName, string marker, int slot)
    {
        var tenant = await CreateTenantAsync(code, displayName);
        var clerkStaff = await CreateStaffAsync(tenant, $"test-user-{slot + 1:D2}", $"架空 事務{marker}", Role.Clerk);
        var clerk = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await clerk.LoginAsync(clerkStaff.User, Clock.GetUtcNow())).StatusCode);
        var physicianStaff = await CreateStaffAsync(tenant, $"test-user-{slot + 11:D2}", $"架空 医師{marker}", Role.Physician);
        var physician = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await physician.LoginAsync(physicianStaff.User, Clock.GetUtcNow())).StatusCode);
        var admin1Staff = await CreateStaffAsync(tenant, $"test-admin-{slot + 1:D2}", $"試験 管理者一{marker}", Role.Admin, Role.Physician);
        var admin1 = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await admin1.LoginAsync(admin1Staff.User, Clock.GetUtcNow())).StatusCode);
        var admin2Staff = await CreateStaffAsync(tenant, $"test-admin-{slot + 2:D2}", $"試験 管理者二{marker}", Role.Admin, Role.Physician);
        var admin2 = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await admin2.LoginAsync(admin2Staff.User, Clock.GetUtcNow())).StatusCode);
        var internalId = await SeedDepartmentAsync(tenant, "01", "内科", 1);
        var diabetesId = await SeedDepartmentAsync(tenant, "03", "糖尿病内科", 2);
        var setup = new Setup(tenant, clerk, physician, physicianStaff, internalId, diabetesId, clerkStaff.StaffId);

        // 職種の変更の履歴（看護の職種を足して、外す）
        await PutRolesAsync(admin1, clerkStaff.StaffId, "試験のため（足す）", Role.Clerk, Role.Nurse);
        await PutRolesAsync(admin1, clerkStaff.StaffId, "試験のため（外す）", Role.Clerk);

        // 患者
        JsonObject P(int i, string suffix = "")
        {
            var p = Person(i);
            p["name"] = $"架空　太郎{marker}{suffix}";
            p["address"] = $"架空県架空市1-2-3 {marker}";
            return p;
        }

        var p1 = await RegisterOkAsync(clerk, P(1));
        var p2 = await RegisterOkAsync(clerk, P(2));
        var p3 = await RegisterOkAsync(clerk, P(3));
        var distinctBody = P(1); // p1 と同じ人に見える（同じカナ・生年月日・氏名のカナ）
        distinctBody["phone"] = "000-0000-9999";
        var p4 = await RegisterOkAsync(clerk, distinctBody, Decision(p1.Id));

        // 連絡先の訂正と識別情報の訂正と、訂正後の確かめ終わり
        var opened = await OpenAsync(clerk, p1.Id);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk, p1.Id, opened, phone: "000-0000-7777")).StatusCode);
        opened = await OpenAsync(clerk, p1.Id);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk, p1.Id, opened, name: $"架空　太朗{marker}", reason: "聞き間違い（試験の理由）")).StatusCode);
        var corrected = await OpenAsync(clerk, p1.Id);
        var versionId = (string)corrected["demographicsVersion"]!["versionId"]!;
        using (var ack = await physician.PostAsync($"{Api}/{p1.Id}/demographics-versions/{versionId}/review-acknowledgement", new JsonObject()))
        {
            Assert.True(ack.IsSuccessStatusCode, $"訂正後の確かめ終わり：{(int)ack.StatusCode}");
        }

        // 同一人物の疑いの印（p1-p3 は付けて外す。p2-p4 は有効なまま）
        using (var link = await LinkAsync(clerk, p1.Id, p3.Id, "同一人物の疑い（試験の理由）"))
        {
            Assert.Equal(HttpStatusCode.Created, link.StatusCode);
            var linkId = (string)(await JsonOf(link))!["linkId"]!;
            using var removal = await clerk.PostAsync($"{Api}/{p1.Id}/identity-links/{linkId}/removal", new JsonObject { ["reason"] = "別人だった（試験の理由）" });
            Assert.True(removal.IsSuccessStatusCode, $"印を外す：{(int)removal.StatusCode}");
        }

        using (var link = await LinkAsync(clerk, p2.Id, p4.Id, "同一人物の疑い（有効のまま）"))
        {
            Assert.Equal(HttpStatusCode.Created, link.StatusCode);
        }

        var longText = string.Concat(Enumerable.Repeat("あ", 19_000));

        // 受付：診察終了（p1。確定した記録）、会計待ち（p1 の同じ日の 2 件目）、診察終了（p3。基本情報が 1 版だけの患者の確定）、
        //      受付済み（p2）、取消（p2 の同じ日の 2 件目）、診察中（p4。下書きだけ）
        var eFinished1 = await CreateOkAsync(clerk, CreateBody(p1.Id, setup));
        // #447（tenant-export.md 15.9 の1）：処方。マスタは埋め込みの目録のファイル（2026.12.2）を読み込む。診察終了の受付（p1）に確定した処方（時点ごとの量の行つき）、
        // 診察中の受付（p4）に下書きの処方（記録の確定の前に作る。記録の確定の後の受付には処方を作れない）
        // #911：時点ごとの量の行は内服の錠にした（2026.12.2 の注射には投与総量の単位がなく、確定できないため。投与総量のある場面は Issue911TotalQuantityExportTests が 2026.12.4 で作る）
        var masters = await LoadCatalogMasterAsync(tenant, CatalogDrugVersion2);
        await FinalizedPrescriptionAsync(physician, eFinished1, p1.Id, [], CatalogLine(masters, 1, CatalogDrugA, CatalogUniform("1.5")),
            CatalogLine(masters, 2, CatalogTimedTablet, CatalogPerTimingIn("tablet", ("morning", "1"), ("noon", "0.5"), ("evening", "1")), days: "14"));
        // #540（prescriptions.md 15.10）：同じ受付に、訂正した処方（破棄した試み1と確定した版2）と取消した処方
        await SeedPrescriptionCorrectionsAsync(physician, eFinished1, p1.Id, CatalogLine(masters, 1, CatalogDrugA, CatalogUniform("1"), days: "7"));
        // #554（tenant-export.md 16節）：病名。同じ受付（p1。記録の確定の前）に、付けた版と疑いを付けた版（修飾語つき）
        await SeedBaseDiseaseAsync(tenant, physician, eFinished1, p1.Id, Root.Database);
        var r1 = await WriteAndFinalizeAsync(setup, p1.Id, eFinished1, $"咳が続く\n夜に悪化　{marker}", "胸部に雑音なし", longText, "架空の計画");
        var eBilling = await CreateOkAsync(clerk, CreateBody(p1.Id, setup, department: diabetesId, visitKind: "return", sameDayReason: "別の診療科の受診（試験）"));
        var r2 = await WriteAndFinalizeAsync(setup, p1.Id, eBilling, "血糖の相談", "架空の所見", "架空の評価", "架空の計画");
        await SubmitBillingAsync(setup, admin1Staff, p1.Id, p1.Number, eBilling);
        var eFinished3 = await CreateOkAsync(clerk, CreateBody(p3.Id, setup));
        var r3 = await WriteAndFinalizeAsync(setup, p3.Id, eFinished3, "頭痛", "架空の所見", "架空の評価", "架空の計画");
        var eAccepted = await CreateOkAsync(clerk, CreateBody(p2.Id, setup, acknowledged: true));
        var eCancelled = await CreateOkAsync(clerk, CreateBody(p2.Id, setup, department: diabetesId, visitKind: "return", sameDayReason: "別の診療科の受診（試験）", acknowledged: true));
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(clerk, eCancelled, p2.Id, "患者の都合（試験）")).StatusCode);
        var eExam = await CreateOkAsync(clerk, CreateBody(p4.Id, setup, acknowledged: true));
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(physician, eExam, p4.Id)).StatusCode);
        var (r4, rev4) = await CreateDraftOkAsync(physician, eExam, p4.Id);
        await SaveOkAsync(physician, r4, p4.Id, eExam, rev4, $"下書きの途中 {marker}", "", "", "");
        await DraftPrescriptionAsync(physician, eExam, p4.Id, CatalogLine(masters, 1, CatalogDrugA, CatalogUniform("1.5"), days: "28"));
        // #470（diseases.md 15.9）：病名の取消。診察中の受付（p4）に病名を付けて取消す（取消の表に行を置く。7.3節の場面がすべての項目の種類を持つ）
        await SeedBaseDiseaseCancellationAsync(tenant, physician, eExam, p4.Id, Root.Database);

        // #422（record-corrections.md 13節）：訂正した記録（r1 の版2）、破棄した訂正の下書き（r3 の版2の試み1）、取消した記録（r3）、
        // 取消から写した書き直しの下書き（p1 の受付。確定前）。取り込んだ先で取消が生きた記録として戻らないことを、元と比べる試験が確かめる
        var r5 = await SeedCorrectionsAsync(setup, p1.Id, eFinished1, r1, p3.Id, eFinished3, r3, marker);

        // 予約（#345。appointments.md 5.3）：変更した予約済み（p1）、取り消し（p2。理由つき）、来院せず（p3）、来院せずを戻した予約（p4）
        var appointmentIds = await SeedAppointmentsAsync(setup, [p1.Id, p2.Id, p3.Id, p4.Id], marker);

        // 保険（#612。insurance.md 8.3節）：p3 に、直した版と確かめ終わり・確かめの記録を持つ主保険。InScope の4表に行を置く（7.3節の場面がすべての項目の種類を持つ）。
        // 保険の細かな場面（公費・取り消し・組合せ番号の対応）は Issue612InsuranceExportTests が足す。番号はそこと重ならない架空の値（都道府県の桁が 00）
        await SeedBaseInsuranceAsync(clerk, p3.Id);

        // 患者の背景（#609。tenant-export.md 30節）：p3 に、アレルギー・既往歴・他院の処方薬の件を1つずつ。5表すべてに行を置く。細かな場面は Issue609PatientBackgroundExportTestBase が作る
        await SeedBaseBackgroundAsync(physician, p3.Id, marker);

        // 記録のひな形（#547）：医療機関のもの（文・選択・数値の項目）と医師のもの。3つの表すべてに行を置く
        await SeedRecordTemplatesAsync(admin1, setup.Physician, marker);

        // 利用状態の変更の履歴（#84。staff-administration.md 14節）：場面のほかの操作をしない職員を、止めて、解いて、また止める（停止中のまま書き出す）
        var stopped = await CreateStaffAsync(tenant, $"test-user-{slot + 19:D2}", $"架空 看護栄養{marker}", Role.Nurse, Role.Dietitian);
        await Access.StaffUsage.SuspendOkAsync(Root, admin1, stopped.StaffId);
        await Access.StaffUsage.ResumeOkAsync(Root, admin1, stopped.StaffId);
        await Access.StaffUsage.SuspendOkAsync(Root, admin1, stopped.StaffId);

        return new Scenario(setup, tenant, marker, slot, admin1, admin2, admin1Staff, admin2Staff,
            [p1.Id, p2.Id, p3.Id, p4.Id], [eFinished1, eBilling, eFinished3, eAccepted, eCancelled, eExam], [r1, r2, r3, r4, r5], appointmentIds) { ClerkStaff = clerkStaff };
    }

    private static async Task SeedRecordTemplatesAsync(Browser admin, Browser physician, string marker)
    {
        static JsonObject Body(string name, JsonArray items) => new()
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["target"] = "physician_soap", ["name"] = name, ["displayOrder"] = 1, ["active"] = true, ["items"] = items,
        };

        using var shared = await admin.PostAsync("/api/admin/record-templates", Body($"共通の型（架空）{marker}", new JsonArray(
            new JsonObject { ["section"] = "subjective", ["kind"] = "text", ["body"] = $"定型の文（架空）{marker}\n2行目" },
            new JsonObject { ["section"] = "subjective", ["kind"] = "choice", ["label"] = "喫煙（架空）", ["selection"] = "single", ["choices"] = new JsonArray("吸わない", "吸う") },
            new JsonObject { ["section"] = "objective", ["kind"] = "number", ["label"] = "歩数（架空）", ["unit"] = "{steps}/d", ["decimalPlaces"] = 0 })));
        Assert.Equal(HttpStatusCode.Created, shared.StatusCode);
        using var own = await physician.PostAsync("/api/record-templates", Body("私の型（架空）", new JsonArray(
            new JsonObject { ["section"] = "plan", ["kind"] = "text", ["body"] = "次回の予定（架空）" })));
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
    }

    /// <summary>場面の保険（#612）：主保険を記録して直し、直した版を確かめ終え、確かめを1件記録する。</summary>
    private async Task SeedBaseInsuranceAsync(Browser clerk, string patientId)
    {
        static async Task<JsonNode> OkAsync(HttpResponseMessage response)
        {
            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
                return JsonNode.Parse(text)!;
            }
        }

        var created = await OkAsync(await clerk.PostAsync($"{Api}/{patientId}/insurances", new JsonObject
        {
            ["patientId"] = patientId, ["requestId"] = Guid.NewGuid().ToString(), ["kind"] = "medical", ["insurerNumber"] = "06000118", ["insuredSymbol"] = "カクウ３",
            ["insuredNumber"] = "3101", ["insuredBranch"] = "00", ["insuredRelationship"] = "insured", ["validFrom"] = "2026-04-01", ["validTo"] = null,
        }));
        var insuranceId = (string)created["insuranceId"]!;
        var updated = await OkAsync(await clerk.PostAsync($"{Api}/{patientId}/insurances/{insuranceId}/versions", new JsonObject
        {
            ["patientId"] = patientId, ["expectedVersionId"] = (string)created["version"]!["versionId"]!, ["insurerNumber"] = "06000118", ["insuredSymbol"] = "カクウ３",
            ["insuredNumber"] = "3102", ["insuredBranch"] = "00", ["insuredRelationship"] = "insured", ["validFrom"] = "2026-04-01", ["validTo"] = "2027-03-31",
            ["reason"] = "番号の打ち間違い（試験の理由）",
        }));
        _ = await OkAsync(await clerk.PostAsync($"{Api}/{patientId}/insurances/{insuranceId}/versions/{(string)updated["version"]!["versionId"]!}/review-acknowledgement", new JsonObject()));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo")).DateTime);
        _ = await OkAsync(await clerk.PostAsync($"{Api}/{patientId}/insurances/{insuranceId}/verifications", new JsonObject
        {
            ["patientId"] = patientId, ["requestId"] = Guid.NewGuid().ToString(), ["verifiedOn"] = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["method"] = "online_qualification",
        }));
    }

    /// <summary>場面の患者の背景（#609）：医師が、薬のアレルギー・既往歴・他院の処方薬を1件ずつ記録する。</summary>
    private static async Task SeedBaseBackgroundAsync(Browser physician, string patientId, string marker)
    {
        async Task CreateAsync(string path, JsonObject body)
        {
            body["patientId"] = patientId;
            body["requestId"] = Guid.NewGuid().ToString();
            using var response = await physician.PostAsync($"{Api}/{patientId}/{path}/entries", body);
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{path}：{(int)response.StatusCode}");
        }

        await CreateAsync("allergies", new JsonObject { ["category"] = "drug", ["cause"] = $"架空の薬 {marker}", ["symptom"] = "発疹（架空）" });
        await CreateAsync("medical-background/medical-history", new JsonObject
        {
            ["conditionName"] = $"架空の病名 {marker}", ["period"] = "2015年頃", ["note"] = null, ["source"] = "self_report",
        });
        await CreateAsync("medical-background/outside-medications", new JsonObject
        {
            ["drugName"] = $"架空の他院の薬 {marker}", ["dosage"] = "1日1回", ["source"] = "medication_notebook",
            ["prescriber"] = new JsonObject { ["kind"] = "institution", ["name"] = "架空医院" },
        });
    }

    /// <summary>場面の訂正・破棄・取消・書き直し（#422。API は record-corrections.md 7.1）。書き直しの記録の ID を返す。</summary>
    private static async Task<string> SeedCorrectionsAsync(Setup s, string p1, string e1, string r1, string p3, string e3, string r3, string marker)
    {
        async Task<JsonNode> OkAsync(HttpResponseMessage response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
            return JsonNode.Parse(text)!;
        }

        async Task<string> LatestVersionAsync(string encounterId, string recordId) =>
            (string)(await ListRecordsOkAsync(s.Physician, encounterId))["finalizedVersions"]!.AsArray().Single(r => (string)r!["recordId"]! == recordId)!["versionId"]!;

        JsonObject Correction(string patientId, string encounterId, string baseVersionId) => new()
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["baseVersionId"] = baseVersionId,
        };

        // r1 を訂正して確定（版2。理由つき）
        var v1 = await LatestVersionAsync(e1, r1);
        var started = await OkAsync(await s.Physician.PostAsync($"{Rec}/{r1}/corrections", Correction(p1, e1, v1)));
        var body = SaveBody(p1, e1, (int)started["revision"]!, $"訂正した訴え {marker}", "胸部に雑音なし", "架空の評価", "架空の計画", versionNumber: 2);
        body["correctionReason"] = "数値の誤記（試験の理由）";
        var saved = await OkAsync(await SaveAsync(s.Physician, r1, body));
        await OkAsync(await FinalizeAsync(s.Physician, r1, p1, e1, (int)saved["revision"]!, versionNumber: 2));

        // r3 の訂正を始めて破棄し、r3 を取消す
        var v3 = await LatestVersionAsync(e3, r3);
        var started3 = await OkAsync(await s.Physician.PostAsync($"{Rec}/{r3}/corrections", Correction(p3, e3, v3)));
        await OkAsync(await s.Physician.PostAsync($"{Rec}/{r3}/discard", new JsonObject
        {
            ["patientId"] = p3, ["encounterId"] = e3, ["versionNumber"] = (int)started3["versionNumber"]!, ["attemptNumber"] = 1,
            ["expectedRevision"] = (int)started3["revision"]!, ["reason"] = "訂正をやめた（試験の理由）",
        }));
        await OkAsync(await s.Physician.PostAsync($"{Rec}/{r3}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p3, ["encounterId"] = e3, ["versionId"] = v3, ["reason"] = "別の患者の受付に書いた（試験の理由）",
        }));

        // 取消した r3 を、同じ日の p1 の受付へ写す（確定しない）
        var rewritten = await OkAsync(await s.Physician.PostAsync($"{Enc}/{e1}/records", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1, ["recordType"] = "physician_soap", ["rewriteOfRecordId"] = r3,
        }));
        return (string)rewritten["recordId"]!;
    }

    private static async Task<string> WriteAndFinalizeAsync(Setup s, string patientId, string encounterId, string subjective, string objective, string assessment, string plan)
    {
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, subjective, objective, assessment, plan);
        using var finalized = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);
        return recordId;
    }

    /// <summary>
    /// 会計連携へ送った受付（cause = billing_submitted）を、通常の API の来院の送信（模擬の相手が受理）で作る。#433 で会計連携の台帳を書き出しの範囲に
    /// 足したので、遷移の sourceId が書き出しの中の送信を指していないと取り込みが拒む（tenant-export.md 14.5 の (A)。#274 の時点では遷移だけを管理用の接続で足していた）。
    /// 医師・診療科の対応表は、対応表の権限（billing.mapping.manage）を持つ管理者が作ったものとして入れる（取り込みが時点の権限を確かめる）。
    /// レセコンの患者番号は医療機関ごとに一意なので、どの医療機関でも同じ値にする（分離の試験で、同じ値でも混ざらないことを見るため）。
    /// </summary>
    private async Task SubmitBillingAsync(Setup setup, TestStaff admin, string patientId, string patientNumber, string encounterId)
    {
        await LinkReceiptCodesForBillingAsync(setup, admin.StaffId);
        var adapter = Services.GetService(BillingLink.BillingReflection.Find("IReceiptSystemAdapter")) ?? throw new Xunit.Sdk.XunitException("IReceiptSystemAdapter が登録されていない。");
        new BillingLink.ReceiptSystemContract.MockTestMeans(adapter).Know(setup.Tenant.Id, ["D0001"], ["01", "03"]);
        using (var link = await setup.Clerk.PostAsync($"/api/patients/{patientId}/receipt-system-link", new JsonObject
               {
                   ["externalPatientNumber"] = "ZQ7731X", ["confirmedPatientNumber"] = patientNumber,
               }))
        {
            Assert.True(link.IsSuccessStatusCode, $"患者の対応づけ：{(int)link.StatusCode}");
        }

        using var sent = await setup.Clerk.PostAsync($"{Enc}/{encounterId}/billing-submissions", new JsonObject
        {
            ["idempotencyKey"] = Guid.NewGuid().ToString(), ["patientId"] = patientId,
        });
        Assert.True(sent.StatusCode == HttpStatusCode.OK, $"来院の送信：{(int)sent.StatusCode} {await sent.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>
    /// 場面の予約（#345）。先の日付の予約は API で作り、変更・取り消す。来院せずは過去の日付の予約にしか付けられず、作成の API では過去の日付を作れないので、
    /// 1件目の出来事といまの状態を管理用の接続で入れてから API で来院せず・戻しにする（AppointmentTestBase.SeedBookedAsync と同じ形）。
    /// </summary>
    private async Task<string[]> SeedAppointmentsAsync(Setup s, string[] patients, string marker)
    {
        static JsonObject Body(string patientId, Setup s, string day, string memo) => new()
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["serviceDate"] = day, ["startTime"] = "10:00", ["durationMinutes"] = 15,
            ["departmentId"] = s.Internal.ToString(), ["attendingPhysician"] = s.PhysicianStaff.StaffId.ToString(), ["kind"] = "consultation", ["memo"] = memo,
            ["sameDayAcknowledged"] = true, ["identityLinkAcknowledged"] = true,
        };

        using var list = await s.Clerk.GetAsync("/api/appointments");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var today = DateOnly.ParseExact((string)(await JsonOf(list))!["serverToday"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var future = today.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        async Task<string> CreateAsync(string patientId, string memo)
        {
            using var created = await s.Clerk.PostAsync("/api/appointments", Body(patientId, s, future, memo));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            return (string)(await JsonOf(created))!["appointmentId"]!;
        }

        async Task PostOkAsync(string path, JsonObject body)
        {
            using var response = await s.Clerk.PostAsync(path, body);
            Assert.True(response.IsSuccessStatusCode, $"{path}：{(int)response.StatusCode}");
        }

        var changed = await CreateAsync(patients[0], $"来院時に空腹で　{marker}");
        await PostOkAsync($"/api/appointments/{changed}/change", new JsonObject { ["patientId"] = patients[0], ["expectedSequence"] = 1, ["startTime"] = "11:30", ["reason"] = "患者の都合（試験）" });
        var cancelled = await CreateAsync(patients[1], "架空のメモ");
        await PostOkAsync($"/api/appointments/{cancelled}/cancel", new JsonObject { ["patientId"] = patients[1], ["expectedSequence"] = 1, ["cancelReasonKind"] = "other", ["reason"] = "その他の事情（試験）" });

        var past = new List<string>();
        foreach (var patientId in new[] { patients[2], patients[3] })
        {
            var id = Guid.NewGuid();
            const string Seed = """
                WITH a AS (INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id)
                           VALUES (@i, @t, @p, @by, false, gen_random_uuid()) RETURNING id),
                     e AS (INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time,
                                                                   duration_minutes, department_id, attending_physician, kind, memo, changed_by)
                           SELECT gen_random_uuid(), @t, a.id, 1, NULL, NULL, 'booked', 'created', @d, '09:00', 15, @dep, @ph, 'consultation', NULL, @by FROM a RETURNING appointment_id)
                INSERT INTO reception.appointment_state (tenant_id, appointment_id, status, service_date, last_sequence, updated_at) SELECT @t, appointment_id, 'booked', @d, 1, now() FROM e
                """;
            Assert.Equal(1, await ExecAsync(Root.Database, Seed, ("i", id), ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("by", s.ClerkStaffId), ("d", today.AddDays(-1)),
                ("dep", s.Internal), ("ph", s.PhysicianStaff.StaffId)));
            await PostOkAsync($"/api/appointments/{id}/no-show", new JsonObject { ["patientId"] = patientId, ["expectedSequence"] = 1 });
            past.Add(id.ToString());
        }

        await PostOkAsync($"/api/appointments/{past[1]}/revert-no-show", new JsonObject { ["patientId"] = patients[3], ["expectedSequence"] = 2, ["reason"] = "遅れて来院（試験）" });
        return [changed, cancelled, past[0], past[1]];
    }

    protected static string[] EveryStatus => ["accepted", "in_examination", "examination_finished", "awaiting_billing", "cancelled"];

    /// <summary>応答の本文から、トレースIDを除いた文字列（元と取り込み先の API の本文の比べ用）。</summary>
    protected internal static string WithoutTrace(string body) => Regex.Replace(body, "\"traceId\"\\s*:\\s*\"[^\"]*\"", "\"traceId\":\"-\"");

    /// <summary>
    /// 応答を作ったときの DB の時刻（<c>serverNow</c>。visit-flow.md の受付一覧）は呼ぶたびに変わるので、値だけを伏せる。
    /// 名前と位置は残すので、片方の応答にだけある・ないの違いは比べられる。
    /// </summary>
    protected internal static string WithoutServerNow(string body) => Regex.Replace(body, "\"serverNow\"\\s*:\\s*\"[^\"]*\"", "\"serverNow\":\"-\"");

    protected internal static async Task<string> BodyOkAsync(Browser browser, string path)
    {
        using var response = await browser.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WithoutServerNow(WithoutTrace(await response.Content.ReadAsStringAsync(Ct)));
    }

    /// <summary>
    /// 元の医療機関を書き出し、空の取り込み先に取り込む（成功を確かめる）。
    /// </summary>
    protected async Task<(TargetSite Target, string Folder)> RoundTripAsync(TestTenant tenant)
    {
        var folder = await ExportOkAsync(tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        return (target, folder);
    }

    /// <summary>管理者を 1〜2 人、医師、医事職員だけの軽い医療機関（6.3節の試験用）。管理者の職種は管理者だけ。</summary>
    protected async Task<(TestTenant Tenant, TestStaff Admin1, TestStaff? Admin2, TestStaff Physician, TestStaff Clerk)> SeedLightAsync(string code = "kakuu-01", int admins = 2)
    {
        var tenant = await CreateTenantAsync(code, "架空第一クリニック");
        var a1 = await CreateStaffAsync(tenant, "test-admin-01", "試験 管理者一", Role.Admin);
        var a2 = admins >= 2 ? await CreateStaffAsync(tenant, "test-admin-02", "試験 管理者二", Role.Admin) : null;
        var physician = await CreateStaffAsync(tenant, "test-user-11", "架空 医師一", Role.Physician);
        var clerk = await CreateStaffAsync(tenant, "test-user-01", "架空 事務一", Role.Clerk);
        return (tenant, a1, a2, physician, clerk);
    }
}
