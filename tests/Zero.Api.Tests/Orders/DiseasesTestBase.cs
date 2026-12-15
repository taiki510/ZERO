using System.Collections;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の確定と受付ごとの公開の読み（#466、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/diseases.md（4節の型と口、5節の表、6節の手順、7節の API、9節、11.1 の DZ-xx）。
/// 病名の型（DiseaseId・IEncounterDiseasesForBilling など）はまだないので、Orders のモジュールの病名の型は反射で引き、
/// HTTP の形と DB の表（設計メモ 5節の名前）だけを直接使う（実装前でも試験の部品全体がコンパイルできるように。#421 の受入試験と同じ作り）。
///
/// 架空の病名のマスタは、医療機関ごとに、所有者の接続で orders.master_release（kind = 'disease'）・disease_master・disease_modifier_master・
/// master_current に直接入れる（期待値を開発用のマスタのファイルに依存させない。出典は「ZERO試験マスタ」）。
/// ZERO の符号・傷病名コード・修飾語コードは架空の値（傷病名コードは 9 で始まる7桁、修飾語コードは 9 で始まる4桁。設計メモ 5.2）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す。名前の合わせ込みはここだけで済むようにしてある）：
/// D1 問題の type は「urn:zero:problem:&lt;符号&gt;」（処方・記録と同じ）。
/// D2 一覧（6.4）の応答は、先頭に encounterId・patientId、病名の配列は current。名前は name{coded,code,claimCode,name,source,version}。
/// D3 版の履歴（6.4）の応答は、先頭に encounterId・patientId、版の配列は versions（各要素に versionId・versionNumber・changeKind）。
/// D4 IEncounterDiseasesForBilling・FinalizedDiseaseForBilling などは名前空間 Zero.Modules.Orders、アセンブリ Zero.Modules.Orders（処方の口と同じ）。
///    UncodedDiseaseName の傷病名コードは、プロパティ ClaimCode があればそれを、なければ DiseaseClaimCode.Uncoded を読む。
/// D5 disease_content の created_at・created_by、disease_version の finalized_at に既定の now() があり、created_by などは DB の試験で明示して入れる。
/// D6 409 disease-duplicate の本文の重なる病名の ID の項目名は決まっていないので、本文の生の文字列に ID が出ていることだけを見る。
/// </summary>
public abstract class DiseasesTestBase : OrdersTestBase
{
    protected const string Dz = "/api/diseases";

    // ---------- 架空の病名のマスタ ----------

    protected const string T2dm = "ZD9001";        // 2型糖尿病（傷病名コード 9000001）
    protected const string Htn = "ZD9002";         // 本態性高血圧症（9000002）
    protected const string Dyslipidemia = "ZD9003"; // 脂質異常症（9000003）
    protected const string Uri = "ZD9004";         // 急性上気道炎（9000004）
    protected const string ModAcute = "ZM9001";    // 急性（接頭語、9101）
    protected const string ModRight = "ZM9002";    // 右（接頭語、9102）
    protected const string ModPostOp = "ZM9003";   // 術後（接尾語、9103）
    protected const string T2dmName = "2型糖尿病";
    protected const string HtnName = "本態性高血圧症";

    /// <summary>試験のマスタの1つの版（kind = 'disease'）。</summary>
    protected sealed record DiseaseMaster(Guid Release, string Version);

    protected static readonly (string Code, string Name, string Kana, string Claim)[] TestDiseases =
    [
        (T2dm, T2dmName, "ニガタトウニョウビョウ", "9000001"),
        (Htn, HtnName, "ホンタイセイコウケツアツショウ", "9000002"),
        (Dyslipidemia, "脂質異常症", "シシツイジョウショウ", "9000003"),
        (Uri, "急性上気道炎", "キュウセイジョウキドウエン", "9000004"),
    ];

    protected static readonly (string Code, string Name, string Kana, string Position, string Claim)[] TestModifiers =
    [
        (ModAcute, "急性", "キュウセイ", "prefix", "9101"),
        (ModRight, "右", "ミギ", "prefix", "9102"),
        (ModPostOp, "術後", "ジュツゴ", "suffix", "9103"),
    ];

    /// <summary>
    /// 医療機関に試験の病名のマスタの1つの版を入れ、今の版（master_current の kind = 'disease'）にする。
    /// unavailable に挙げた病名・修飾語の符号は available = false。claimOverride は版ごとに傷病名コードを変えるとき（DZ-15：版が指すマスタの行の値を返すこと）。
    /// </summary>
    protected async Task<DiseaseMaster> SeedDiseaseMasterAsync(TestTenant tenant, string version = "2026.12.1", IReadOnlyDictionary<string, string>? claimOverride = null,
        params string[] unavailable)
    {
        var release = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Exec("SELECT set_config('zero.tenant_id', @t, true)", ("t", tenant.Id.ToString()));
        await Exec("""
            INSERT INTO orders.master_release (id, tenant_id, kind, source, version, published_on, content_sha256)
            VALUES (@id, @t, 'disease', @s, @v, DATE '2026-12-01', @sha)
            """, ("id", release), ("t", tenant.Id), ("s", MasterSource), ("v", version),
            ("sha", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(release.ToByteArray()))));
        foreach (var d in TestDiseases)
        {
            await Exec("""
                INSERT INTO orders.disease_master (tenant_id, release_id, release_kind, code, name, name_kana, claim_code, available)
                VALUES (@t, @r, 'disease', @c, @n, @k, @cc, @av)
                """, ("t", tenant.Id), ("r", release), ("c", d.Code), ("n", d.Name), ("k", d.Kana),
                ("cc", claimOverride is not null && claimOverride.TryGetValue(d.Code, out var cc) ? cc : d.Claim), ("av", !unavailable.Contains(d.Code)));
        }

        foreach (var mo in TestModifiers)
        {
            await Exec("""
                INSERT INTO orders.disease_modifier_master (tenant_id, release_id, release_kind, code, name, name_kana, position, claim_code, available)
                VALUES (@t, @r, 'disease', @c, @n, @k, @p, @cc, @av)
                """, ("t", tenant.Id), ("r", release), ("c", mo.Code), ("n", mo.Name), ("k", mo.Kana), ("p", mo.Position), ("cc", mo.Claim),
                ("av", !unavailable.Contains(mo.Code)));
        }

        await Exec("""
            INSERT INTO orders.master_current (tenant_id, kind, release_id) VALUES (@t, 'disease', @r)
            ON CONFLICT (tenant_id, kind) DO UPDATE SET release_id = EXCLUDED.release_id
            """, ("t", tenant.Id), ("r", release));
        await tx.CommitAsync(Ct);
        return new DiseaseMaster(release, version);
    }

    // ---------- 本文の部品（7.2） ----------

    protected const string Started = "2025-04-01";
    protected const string OutcomeDay = "2025-10-01";

    protected static JsonObject Coded(DiseaseMaster m, string code) => new() { ["coded"] = true, ["releaseId"] = m.Release.ToString(), ["code"] = code };

    protected static JsonObject Uncoded(string text) => new() { ["coded"] = false, ["text"] = text };

    protected static JsonObject Mod(DiseaseMaster m, string code) => new() { ["releaseId"] = m.Release.ToString(), ["code"] = code };

    protected static JsonObject Outcome(string kind = "none", string? on = null)
    {
        var o = new JsonObject { ["kind"] = kind };
        if (on is not null) o["on"] = on;
        return o;
    }

    /// <summary>病名の状態の全体（7.2 の disease）。</summary>
    protected static JsonObject Disease(JsonObject name, JsonObject[]? modifiers = null, string startedOn = Started, bool suspected = false, bool primary = false,
        JsonObject? outcome = null) => new()
    {
        ["name"] = name,
        ["modifiers"] = new JsonArray((modifiers ?? []).Select(x => (JsonNode?)x).ToArray()),
        ["startedOn"] = startedOn,
        ["suspected"] = suspected,
        ["primary"] = primary,
        ["outcome"] = outcome ?? Outcome(),
    };

    // ---------- 呼び出し（6.2〜6.4、7節） ----------

    protected static Task<HttpResponseMessage> AddDiseaseAsync(Browser browser, string encounterId, string patientId, JsonObject disease, Guid? requestId = null,
        params string[] acknowledgedDuplicateOf)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["disease"] = disease.DeepClone(),
        };
        if (acknowledgedDuplicateOf.Length > 0)
            body["acknowledgedDuplicateOf"] = new JsonArray(acknowledgedDuplicateOf.Select(x => (JsonNode?)x).ToArray());
        return browser.PostAsync($"{Enc}/{encounterId}/diseases", body);
    }

    /// <summary>付けて、(病名ID, 版ID) を返す。</summary>
    protected static async Task<(string DiseaseId, string VersionId)> AddDiseaseOkAsync(Browser browser, string encounterId, string patientId, JsonObject disease)
    {
        var response = await AddDiseaseAsync(browser, encounterId, patientId, disease);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        var json = (await JsonOf(response))!;
        Assert.Equal(1, (int)json["versionNumber"]!);
        return ((string)json["diseaseId"]!, (string)json["versionId"]!);
    }

    protected static JsonObject ChangeBody(string patientId, string encounterId, string expectedVersionId, string changeKind, JsonObject disease,
        string? correctionReason = null, Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedVersionId"] = expectedVersionId,
            ["changeKind"] = changeKind,
            ["disease"] = disease.DeepClone(),
        };
        if (correctionReason is not null) body["correctionReason"] = correctionReason;
        return body;
    }

    protected static Task<HttpResponseMessage> ChangeDiseaseAsync(Browser browser, string diseaseId, JsonObject body) =>
        browser.PostAsync($"{Dz}/{diseaseId}/versions", body);

    /// <summary>変えて、新しい版の ID を返す。</summary>
    protected static async Task<string> ChangeDiseaseOkAsync(Browser browser, string diseaseId, string patientId, string encounterId, string expectedVersionId,
        string changeKind, JsonObject disease, string? correctionReason = null)
    {
        var response = await ChangeDiseaseAsync(browser, diseaseId, ChangeBody(patientId, encounterId, expectedVersionId, changeKind, disease, correctionReason));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return (string)(await JsonOf(response))!["versionId"]!;
    }

    protected static Task<HttpResponseMessage> ListDiseasesAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/diseases");

    protected static async Task<JsonNode> ListDiseasesOkAsync(Browser browser, string encounterId)
    {
        var response = await ListDiseasesAsync(browser, encounterId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static Task<HttpResponseMessage> HistoryAsync(Browser browser, string diseaseId, string encounterId) =>
        browser.GetAsync($"{Dz}/{diseaseId}/versions?encounterId={encounterId}");

    protected static Task<HttpResponseMessage> SearchDiseaseMasterAsync(Browser browser, string q) =>
        browser.GetAsync($"{Masters}/diseases?q={System.Uri.EscapeDataString(q)}");

    protected static Task<HttpResponseMessage> SearchModifierMasterAsync(Browser browser, string q) =>
        browser.GetAsync($"{Masters}/disease-modifiers?q={System.Uri.EscapeDataString(q)}");

    // ---------- 受付の状態を進める ----------

    /// <summary>医師の SOAP の記録を作って確定し、受付を「診察終了」（examination_finished）にする（記録の確定。visit-flow.md）。</summary>
    protected static async Task FinishExaminationAsync(Setup s, string patientId, string encounterId)
    {
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, "架空の訴え", "", "", "");
        var response = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, encounterId));
    }

    /// <summary>会計連携の送信からの遷移の代わりに、管理用の接続で「会計待ち」（awaiting_billing）にする（#421 の試験と同じ形）。</summary>
    protected async Task ForceAwaitingBillingAsync(Setup s, string encounterId)
    {
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            WITH last AS (SELECT sequence, to_status FROM reception.encounter_status_change WHERE tenant_id = @t AND encounter_id = @e ORDER BY sequence DESC LIMIT 1),
            ins AS (
              INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by)
              SELECT gen_random_uuid(), @t, @e, sequence + 1, to_status, 'awaiting_billing', 'billing_submitted', NULL, gen_random_uuid(), now(), @by FROM last
              RETURNING sequence, changed_at)
            UPDATE reception.encounter_state st SET status = 'awaiting_billing', last_sequence = ins.sequence, updated_at = ins.changed_at
            FROM ins WHERE st.tenant_id = @t AND st.encounter_id = @e
            """, admin);
        command.Parameters.AddWithValue("t", s.Tenant.Id);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        command.Parameters.AddWithValue("by", s.ClerkStaffId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    // ---------- 準備 ----------

    /// <summary>1人の患者の受付と、試験の病名のマスタまで用意する（受付は accepted のまま。設計メモ 3.4 は accepted・in_examination で確定できる）。</summary>
    protected async Task<(Setup S, DiseaseMaster M, string PatientId, string EncounterId)> OneDiseaseEncounterAsync(int person = 1)
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedDiseaseMasterAsync(s.Tenant);
        var patient = await RegisterOkAsync(s.Clerk, Person(person));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        return (s, m, patient.Id, encounterId);
    }

    /// <summary>同じ医療機関に、同じ読み（カクウ　タロウ）の P1・P1'（Person(1)・Person(2)）と、それぞれの受付を作る。</summary>
    protected async Task<(Setup S, DiseaseMaster M, string P1, string E1, string P2, string E2)> TwoDiseasePatientsAsync()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedDiseaseMasterAsync(s.Tenant);
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        return (s, m, p1.Id, e1, p2.Id, e2);
    }

    /// <summary>同じ患者の、次の受付を作る（同じ日の2回目の受付なので、理由を付ける）。</summary>
    protected static async Task<string> NextEncounterAsync(Setup s, string patientId) =>
        await CreateOkAsync(s.Clerk, CreateBody(patientId, s, sameDayReason: "架空の理由：試験の再受付"));

    // ---------- DB を数える・指紋（管理用の接続） ----------

    /// <summary>その患者に属する病名・中身・修飾語・版の行の数（取り違えで増えていないことを見る）。</summary>
    protected async Task<(long Diseases, long Contents, long Modifiers, long Versions)> DiseaseRowsOfPatientAsync(string patientId)
    {
        var p = Guid.Parse(patientId);
        return (
            await CountAsync("SELECT count(*) FROM orders.disease WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.disease_content WHERE patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.disease_content_modifier m JOIN orders.disease_content c ON c.tenant_id = m.tenant_id AND c.id = m.content_id WHERE c.patient_id = @p", ("p", p)),
            await CountAsync("SELECT count(*) FROM orders.disease_version WHERE patient_id = @p", ("p", p)));
    }

    protected Task<long> CountDiseaseVersionsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>
    /// 確定した版の指紋：版の行（番号・前の版・変わり方・訂正の理由・受付・確定した人と時刻・患者の基本情報の版）と、中身のすべての列、修飾語の行（並びの順）。
    /// 確定した版の中身が変わらないこと（受入条件5、DZ-11・DZ-25）を見る。
    /// </summary>
    protected async Task<string> DiseaseVersionFingerprintAsync(string versionId) =>
        (string?)await ScalarAdminAsync("""
            SELECT v.disease_id || '|' || v.patient_id || '|' || v.version_number || '|' || coalesce(v.supersedes_version_id::text, '-') || '|' ||
                   v.change_kind || '|' || coalesce(v.correction_reason, '-') || '|' || v.encounter_id || '|' || v.finalized_by || '|' ||
                   v.finalized_at::text || '|' || v.patient_demographics_version || '|' || v.content_id || '|' ||
                   coalesce(c.disease_release_id::text, '-') || ':' || coalesce(c.disease_code, '-') || ':' || c.disease_name || ':' || c.started_on || ':' ||
                   c.suspected || ':' || c.is_primary || ':' || c.outcome || ':' || coalesce(c.outcome_on::text, '-') || ':' || c.modifier_count || ':[' ||
                   coalesce((SELECT string_agg(m.seq || '=' || m.modifier_release_id || '/' || m.modifier_code, ';' ORDER BY m.seq)
                             FROM orders.disease_content_modifier m WHERE m.tenant_id = c.tenant_id AND m.content_id = c.id), '') || ']'
            FROM orders.disease_version v
            JOIN orders.disease_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            WHERE v.id = @v
            """, ("v", Guid.Parse(versionId))) ?? throw new InvalidOperationException("病名の版がない");

    /// <summary>この医療機関の拒否の記録（access.authorization_denial）の数。同時に流れるほかの試験の拒否を数えない（#789）。</summary>
    protected Task<long> CountDenialsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t", ("t", tenant.Id));

    // ---------- 公開の読み IEncounterDiseasesForBilling（4.3。反射で呼ぶ） ----------

    protected sealed record BillingModifier(string Code, string Name, string ClaimCode, string Position, Guid Release);

    /// <summary>FinalizedDiseaseForBilling の1件を、試験の中で比べやすい形に写したもの。</summary>
    protected sealed record BillingDisease(
        Guid DiseaseId, Guid VersionId, int VersionNumber, Guid PatientId, string ChangeKind,
        bool Coded, Guid? Release, string? Code, string Name, string ClaimCode, IReadOnlyList<BillingModifier> Modifiers,
        DateOnly StartedOn, bool Suspected, bool Primary, string Outcome, DateOnly? OutcomeOn, bool IsCurrent, DateTimeOffset FinalizedAt)
    {
        /// <summary>IsCurrent を除いた版の指紋（4.4 の不変条件）。</summary>
        public string FingerprintWithoutIsCurrent =>
            string.Join("|", DiseaseId, VersionId, VersionNumber, PatientId, ChangeKind, Coded, Release, Code, Name, ClaimCode,
                string.Join(";", Modifiers.Select(x => $"{x.Release}/{x.Code}/{x.Name}/{x.ClaimCode}/{x.Position}")),
                StartedOn.ToString("O", CultureInfo.InvariantCulture), Suspected, Primary, Outcome, OutcomeOn?.ToString("O", CultureInfo.InvariantCulture) ?? "-",
                FinalizedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
    }

    protected static Type OrdersType(string name) =>
        Type.GetType($"Zero.Modules.Orders.{name}, Zero.Modules.Orders", throwOnError: false)
        ?? throw new InvalidOperationException($"#466 の実装前：型 Zero.Modules.Orders.{name} がまだない");

    /// <summary>
    /// 医療機関 tenant の作業の単位（トランザクション）の中で IEncounterDiseasesForBilling.ListAsync(受付) を呼ぶ（4.3：作業の単位の中で呼ぶ、
    /// 行単位のセキュリティで今の医療機関の行だけを読む）。読みだけなので最後に取り消す。
    /// </summary>
    protected async Task<IReadOnlyList<BillingDisease>> ListForBillingAsync(TestTenant tenant, string encounterId)
    {
        var portType = OrdersType("IEncounterDiseasesForBilling");
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        try
        {
            var port = scope.ServiceProvider.GetRequiredService(portType);
            var method = portType.GetMethod("ListAsync") ?? throw new InvalidOperationException("ListAsync がない");
            var task = (Task)method.Invoke(port, [EncounterId.From(Guid.Parse(encounterId)), Ct])!;
            await task;
            var items = (IEnumerable)task.GetType().GetProperty("Result")!.GetValue(task)!;
            return items.Cast<object>().Select(ToBillingDisease).ToList();
        }
        finally
        {
            await unitOfWork.RollbackAsync(Ct);
        }
    }

    private static object? Prop(object target, string name) =>
        (target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public) ?? throw new InvalidOperationException($"{target.GetType().Name}.{name} がない"))
        .GetValue(target);

    /// <summary>ID の型（IGuidIdentifier）なら Value を、Guid ならそのまま返す。</summary>
    private static Guid IdOf(object? value) => value switch
    {
        Guid g => g,
        null => throw new InvalidOperationException("ID が null"),
        _ => (Guid)Prop(value, "Value")!,
    };

    private static string Lower(object? enumValue) => enumValue!.ToString()!.ToLowerInvariant();

    private static BillingDisease ToBillingDisease(object x)
    {
        var name = Prop(x, "Name")!;
        var coded = name.GetType().Name == "CodedDiseaseName";
        string claim;
        if (name.GetType().GetProperty("ClaimCode") is { } claimProp) claim = claimProp.GetValue(name)!.ToString()!;
        else
        {
            var claimType = OrdersType("DiseaseClaimCode");
            var uncoded = (object?)claimType.GetProperty("Uncoded", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                          ?? claimType.GetField("Uncoded", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            claim = uncoded?.ToString() ?? throw new InvalidOperationException("DiseaseClaimCode.Uncoded がない");
        }

        var outcome = Prop(x, "Outcome")!;
        var modifiers = ((IEnumerable)Prop(x, "Modifiers")!).Cast<object>()
            .Select(mo => new BillingModifier(Prop(mo, "Code")!.ToString()!, (string)Prop(mo, "Name")!, Prop(mo, "ClaimCode")!.ToString()!,
                Lower(Prop(mo, "Position")), IdOf(Prop(mo, "Release")))).ToList();
        return new BillingDisease(
            IdOf(Prop(x, "DiseaseId")), IdOf(Prop(x, "VersionId")), (int)Prop(x, "VersionNumber")!, IdOf(Prop(x, "PatientId")), Lower(Prop(x, "ChangeKind")),
            coded, coded ? IdOf(Prop(name, "Release")) : null, coded ? Prop(name, "Code")!.ToString() : null, (string)Prop(name, "Name")!, claim, modifiers,
            (DateOnly)Prop(x, "StartedOn")!, (bool)Prop(x, "Suspected")!, (bool)Prop(x, "Primary")!, Lower(Prop(outcome, "Outcome")), (DateOnly?)Prop(outcome, "On"),
            (bool)Prop(x, "IsCurrent")!, (DateTimeOffset)Prop(x, "FinalizedAt")!);
    }
}
