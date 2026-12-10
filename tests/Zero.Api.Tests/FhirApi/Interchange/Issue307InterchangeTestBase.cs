using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// #307（FHIR / JP Core の往復変換。リスクA）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた
/// （設計メモ docs/specs/fhir-interchange.md v0.3、ADR-0040。試験の番号 T-P*・T-R*・T-C*・T-D*・T-X1・T-S1 は 9.1 の表）。
///
/// 書き出しは運用者の手順 <c>--export-fhir &lt;医療機関コード&gt; &lt;書き出し先&gt;</c>（6節）を、医療機関の書き出しの試験と同じ入口
/// （<see cref="OperatorCommands.TryRunAsync(string[], Microsoft.Extensions.Configuration.IConfiguration, Microsoft.Extensions.Hosting.IHostEnvironment, TextReader, TextWriter, CancellationToken)"/>）で呼ぶ。
/// 架空の患者・記録は、#91 の生成器がまだないので、製品の API（登録・訂正・印を付ける・外す・記録の確定・訂正・取消）で作る（9.1）。
/// 期待値は、変換を通した値どうしでなく、(a) 試験の中で書いた文字列（氏名・SOAP の本文）と、(b) 管理用の接続で読んだ DB の「保存の形」の行から作る
/// （往復の比べは、書き出しと読み直しが同じように誤る不具合を見つけられないため。10節）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す。PR 本文にも書いた）：
/// B1 書き出し先の中の患者の Bundle のファイル名は <c>bundles/&lt;PatientId&gt;.json</c>（6節の3）で、PatientId は Guid の小文字の既定の書式（"D"）。
/// B2 運用者の手順の失敗は終了コード 0 以外（医療機関の書き出しと同じ）。
/// B3 監査の行は audit.audit_entry の action = 'fhir_export'、actor_kind = 'system'、target_type = 'fhir_export'（6節）。
/// B4 FHIR の日時（recorded・date・creation・lastUpdated・period.start）は、DB の値と同じ時刻を表す（書式は問わず、DateTimeOffset として比べる）。
///    DB の timestamptz はマイクロ秒まで持つので、FHIR の instant もマイクロ秒まで落とさずに書く（落とすと往復で一致しない）。
/// B5 連絡先の訂正（郵便番号・住所・電話だけを変える）は理由なしで送れ、識別情報の訂正（氏名・カナ・生年月日・性別）は理由が要る（patients.md 4.3）。
/// 架空のデータだけ（「架空　太郎」、医療機関「架空第一クリニック」「架空第二クリニック」）。
/// </summary>
public abstract class Issue307InterchangeTestBase : Records.Issue422TestBase, IAsyncLifetime
{
    /// <summary>取消した記録の本文（別の患者 P2 の所見を、誤って P1 に書いた、という筋書き。T-R4・T-C1 で JSON のどこにも現れないことを見る）。</summary>
    protected const string VoidedBodyMarker = "架空P2所見ZQ8取消本文";

    /// <summary>訂正の後に取消した記録の、版2の本文。</summary>
    protected const string VoidedAfterCorrectionMarker = "架空P2所見KX4訂正後取消";

    /// <summary>下書きだけの記録の本文（T-R5）。</summary>
    protected const string DraftOnlyMarker = "架空下書きだけJW2";

    /// <summary>R1（訂正した記録）の各版の S。改行を含む（9.1）。</summary>
    protected const string R1V1Subjective = "咳が続く\n夜間に悪化する";
    protected const string R1V2Subjective = "咳が続く\n夜間に悪化する（版2で訂正）";
    protected const string R1V3Subjective = "咳が続く\n夜間に悪化する（版3で訂正）";

    protected const string ContentType = "text/plain;charset=UTF-8";

    protected const string JpPatientProfile = "http://jpfhir.jp/fhir/core/StructureDefinition/JP_Patient";
    protected const string JpDocumentReferenceProfile = "http://jpfhir.jp/fhir/core/StructureDefinition/JP_DocumentReference";
    protected const string DataOperationSystem = "http://terminology.hl7.org/CodeSystem/v3-DataOperation";

    private readonly List<DirectoryInfo> _temporaryDirectories = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var directory in _temporaryDirectories)
        {
            try { directory.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        await base.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    // ---------- 場面 ----------

    /// <summary>
    /// 場面の ID。P1 は登録→連絡先の訂正→識別情報の訂正（版3、3語の氏名）、P2 は英字の氏名・2月29日生まれ・性別 other・住所と電話なし、
    /// P3 は空白のない氏名・1870-01-01 生まれ・性別 unknown、P4 は中黒と長音の氏名。
    /// 印：P1–P2 は有効（世代1）、P1–P3 は外した、P1–P4 は外して付け直した（世代2）。
    /// 記録（すべて P1）：R1 は版1→2→3 と訂正、R2 は版1で取消、R3 は版1→2 と訂正してから取消、R4 は下書きだけ。P2 にも確定した記録 R5（空の欄あり）。
    /// </summary>
    protected sealed record Scenario(
        Setup S, Registered P1, Registered P2, Registered P3, Registered P4,
        string R1, string R2, string R3, string R4, string R5, string E1, Guid VoiderStaffId);

    protected async Task<Scenario> SeedScenarioAsync(Setup s)
    {
        var p1 = await RegisterOkAsync(s.Clerk, Body("架空　太郎", "カクウ　タロウ", "1980-04-02", "male", "1000001", "架空県架空市1-2-3", "000-0000-0001"));
        var p2 = await RegisterOkAsync(s.Clerk, Body("Smith John", "スミス　ジョン", "2000-02-29", "other", null, null, null));
        var p3 = await RegisterOkAsync(s.Clerk, Body("架空花子", "カクウハナコ", "1870-01-01", "unknown", "0600001", null, null));
        var p4 = await RegisterOkAsync(s.Clerk, Body("架空・ルーシー", "カクウ・ルーシー", "1990-12-31", "female", null, "架空県架空町", "000-0000-0004"));

        // 記録（印を付ける前に受付を作る。有効な印のある患者の受付は確かめが要るため）
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var (r1, r1v1) = await FinalizedRecordAsync(s.Physician, e1, p1.Id, R1V1Subjective, "", "架空の評価", "架空の計画\n再診は2週後");
        var r1v2 = await CorrectOkAsync(s.Physician, r1, p1.Id, e1, r1v1, "架空の理由：症状の書き漏れ", R1V2Subjective);
        await CorrectOkAsync(s.Physician, r1, p1.Id, e1, r1v2, "架空の理由：再度の書き漏れ", R1V3Subjective);

        var (r2, r2v1) = await FinalizedRecordAsync(s.Physician, e1, p1.Id, VoidedBodyMarker, VoidedBodyMarker + "O", VoidedBodyMarker + "A", VoidedBodyMarker + "P");
        var voider = s.Physician; // 取消できるのは書き手の医師だけ（record-corrections.md 5.3 の CHECK (voided_by = author)）
        await VoidOkAsync(voider, r2, p1.Id, e1, r2v1, "架空の理由：別の患者の受付に書いた");

        var (r3, r3v1) = await FinalizedRecordAsync(s.Physician, e1, p1.Id, VoidedBodyMarker + "版1");
        var r3v2 = await CorrectOkAsync(s.Physician, r3, p1.Id, e1, r3v1, "架空の理由：数値の誤記", VoidedAfterCorrectionMarker);
        await VoidOkAsync(voider, r3, p1.Id, e1, r3v2, "架空の理由：別の患者の記録だった");

        var (r4, revision) = await CreateDraftOkAsync(s.Physician, e1, p1.Id);
        await SaveOkAsync(s.Physician, r4, p1.Id, e1, revision, DraftOnlyMarker);

        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        var (r5, _) = await FinalizedRecordAsync(s.Physician, e2, p2.Id, "架空の訴え（P2）", "", "", "");

        // 患者の版：連絡先の訂正 → 識別情報の訂正（3語の氏名）
        await CorrectPatientOkAsync(s.Clerk, p1.Id, postalCode: "0600002", address: "架空県架空市9-9-9", phone: "000-1111-2222");
        await CorrectPatientOkAsync(s.Clerk, p1.Id, name: "架空　太郎　次郎", nameKana: "カクウ　タロウ　ジロウ", reason: "架空の理由：氏名の誤記");

        // 印
        await LinkOkAsync(s.Clerk, p1.Id, p2.Id, "架空の理由：同じ人の疑い（有効）");
        var removed = await LinkOkAsync(s.Clerk, p1.Id, p3.Id, "架空の理由：同じ人の疑い（外す）");
        await UnlinkOkAsync(s.Clerk, p1.Id, removed, "架空の理由：別人と確認");
        var relinked = await LinkOkAsync(s.Clerk, p1.Id, p4.Id, "架空の理由：同じ人の疑い（世代1）");
        await UnlinkOkAsync(s.Clerk, p1.Id, relinked, "架空の理由：一度は別人とした");
        await LinkOkAsync(s.Clerk, p1.Id, p4.Id, "架空の理由：やはり同じ人の疑い（世代2）");

        return new Scenario(s, p1, p2, p3, p4, r1, r2, r3, r4, r5, e1, s.PhysicianStaff.StaffId);
    }

    protected static JsonObject Body(string name, string kana, string birthDate, string sex, string? postal, string? address, string? phone) => new()
    {
        ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birthDate, ["sex"] = sex,
        ["postalCode"] = postal, ["address"] = address, ["phone"] = phone, ["duplicateDecision"] = null,
    };

    /// <summary>今の版を開いて訂正する（変えない項目は開いた値のまま。PatientsTestBase.CorrectAsync）。</summary>
    protected static async Task CorrectPatientOkAsync(Browser browser, string patientId, string? name = null, string? nameKana = null, string? birthDate = null, string? sex = null,
        string? postalCode = null, string? address = null, string? phone = null, string? reason = null)
    {
        var opened = await OpenAsync(browser, patientId);
        using var response = await CorrectAsync(browser, patientId, opened, null, name, nameKana, birthDate, sex, postalCode, address, phone, reason);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"患者の訂正が {(int)response.StatusCode}: {body}");
    }

    protected static async Task<string> LinkOkAsync(Browser browser, string patientId, string otherId, string reason)
    {
        using var response = await LinkAsync(browser, patientId, otherId, reason);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"印を付けるのが {(int)response.StatusCode}: {body}");
        return (string)JsonNode.Parse(body)!["linkId"]!;
    }

    protected static async Task UnlinkOkAsync(Browser browser, string patientId, string linkId, string reason)
    {
        using var response = await browser.PostAsync($"{Api}/{patientId}/identity-links/{linkId}/removal", new JsonObject { ["reason"] = reason });
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"印を外すのが {(int)response.StatusCode}: {body}");
    }

    // ---------- 運用者の手順 --export-fhir（6節） ----------

    protected DirectoryInfo NewTemporaryParent()
    {
        var directory = Directory.CreateTempSubdirectory("zero-fhir-export-");
        _temporaryDirectories.Add(directory);
        return directory;
    }

    protected Task<(int Exit, string Output)> RunExportFhirAsync(string tenantCode, string destination) =>
        TenantExportTestBase.RunAsync(Root.Database, "", "--export-fhir", tenantCode, destination);

    /// <summary>書き出す（成功を確かめる）。書き出し先は、新しい一時フォルダの中の存在しないフォルダ。</summary>
    protected async Task<string> ExportFhirOkAsync(TestTenant tenant)
    {
        var destination = Path.Combine(NewTemporaryParent().FullName, "out");
        var (exit, output) = await RunExportFhirAsync(tenant.Code, destination);
        Assert.True(exit == 0, $"--export-fhir が {exit} で終わった：{output}");
        Assert.True(Directory.Exists(Path.Combine(destination, "bundles")), "bundles/ がない");
        return destination;
    }

    protected static string BundlePath(string folder, string patientId) => Path.Combine(folder, "bundles", $"{Guid.Parse(patientId):D}.json");

    /// <summary>患者の Bundle の生の本文（漏れを探す Contains はこちらに当てる。JsonNode.ToJsonString は日本語を \uXXXX にするため。lessons の #218）。</summary>
    protected static string RawBundle(string folder, string patientId) => File.ReadAllText(BundlePath(folder, patientId));

    protected static JsonNode BundleOf(string folder, string patientId) => JsonNode.Parse(RawBundle(folder, patientId))!;

    /// <summary>書き出し先のすべてのファイルの生の本文をつないだもの。</summary>
    protected static string RawAll(string folder) =>
        string.Join("\n", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(File.ReadAllText));

    protected static List<JsonNode> Entries(JsonNode bundle) => bundle["entry"]!.AsArray().Select(e => e!).ToList();

    protected static List<JsonNode> Resources(JsonNode bundle, string type) =>
        Entries(bundle).Select(e => e["resource"]!).Where(r => (string?)r["resourceType"] == type).ToList();

    protected static List<JsonNode> DocumentReferencesOf(JsonNode bundle, string recordId) =>
        Resources(bundle, "DocumentReference").Where(r => (string?)r["id"] == recordId).ToList();

    protected static List<JsonNode> ProvenancesTargeting(JsonNode bundle, string reference) =>
        Resources(bundle, "Provenance").Where(p => p["target"]!.AsArray().Any(t => (string?)t!["reference"] == reference)).ToList();

    protected static int VersionIdOf(JsonNode resource) => int.Parse((string)resource["meta"]!["versionId"]!, CultureInfo.InvariantCulture);

    protected static string ActivityCode(JsonNode provenance, string system) =>
        (string?)provenance["activity"]?["coding"]?.AsArray().FirstOrDefault(c => (string?)c!["system"] == system)?["code"] ?? "";

    protected static DateTimeOffset Instant(JsonNode? node) =>
        DateTimeOffset.Parse((string)node! ?? throw new InvalidOperationException("日時がない"), CultureInfo.InvariantCulture);

    /// <summary>JSON を書き換えた写しを作る（読み直しが拒むことを確かめる細工）。</summary>
    protected static string Tamper(string raw, Action<JsonNode> edit)
    {
        var node = JsonNode.Parse(raw)!;
        edit(node);
        return node.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>読み直しが拒み、問題の一覧のどれかに FHIR の場所の断片が現れることを確かめる（推測 X2）。値（氏名など）は問題に入らない。</summary>
    protected static void AssertRejected(string bundleJson, string locationFragment, params string[] valuesThatMustNotAppear)
    {
        var result = InterchangeReflection.Read(bundleJson);
        Assert.True(result.Rejected, $"読み直しが拒まなかった（{locationFragment}）");
        Assert.Null(result.Patient);
        Assert.Empty(result.Records);
        Assert.True(result.Problems.Any(p => p.Contains(locationFragment, StringComparison.Ordinal)),
            $"問題の一覧に {locationFragment} がない：{string.Join(" / ", result.Problems)}");
        foreach (var value in valuesThatMustNotAppear)
            Assert.DoesNotContain(result.Problems, p => p.Contains(value, StringComparison.Ordinal));
    }

    private protected static InterchangeReflection.ReadResult ReadOk(string bundleJson)
    {
        var result = InterchangeReflection.Read(bundleJson);
        Assert.False(result.Rejected, $"書き出した Bundle を読み直しが拒んだ：{string.Join(" / ", result.Problems)}");
        Assert.NotNull(result.Patient);
        return result;
    }

    // ---------- DB の保存の形（管理用の接続。行単位のセキュリティを越える） ----------

    protected async Task<List<Dictionary<string, object?>>> RowsAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(Ct))
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }

        return rows;
    }

    protected Task<List<Dictionary<string, object?>>> DemographicsRowsAsync(string patientId) =>
        RowsAsync("SELECT * FROM patients.demographics_version WHERE patient_id = @p ORDER BY version", ("p", Guid.Parse(patientId)));

    protected Task<List<Dictionary<string, object?>>> LinkRowsAsync(string patientId) =>
        RowsAsync("""
            SELECT l.id, l.patient_low, l.patient_high, l.generation, l.reason, l.created_at, l.created_by,
                   r.reason AS removal_reason, r.removed_at, r.removed_by
            FROM patients.identity_link l LEFT JOIN patients.identity_link_removal r ON r.link_id = l.id
            WHERE l.patient_low = @p OR l.patient_high = @p ORDER BY l.created_at, l.id
            """, ("p", Guid.Parse(patientId)));

    protected Task<List<Dictionary<string, object?>>> RecordVersionRowsAsync(string recordId) =>
        RowsAsync("SELECT * FROM records.record_version WHERE record_id = @r ORDER BY version_number", ("r", Guid.Parse(recordId)));

    protected async Task<Dictionary<string, object?>> RecordRowAsync(string recordId) =>
        (await RowsAsync("SELECT * FROM records.clinical_record WHERE id = @r", ("r", Guid.Parse(recordId)))).Single();

    protected async Task<Dictionary<string, object?>?> VoidingRowAsync(string recordId) =>
        (await RowsAsync("SELECT * FROM records.record_voiding WHERE record_id = @r", ("r", Guid.Parse(recordId)))).SingleOrDefault();

    protected static DateTimeOffset At(object? value) => value switch
    {
        DateTime dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)),
        DateTimeOffset dto => dto,
        _ => throw new InvalidOperationException($"日時でない：{value}"),
    };

    protected static string S(object? value) => value switch
    {
        null => "",
        Guid g => g.ToString("D"),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };
}
