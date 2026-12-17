using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.BillingLink;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 受付一覧の残り（#545、M3-16、リスクA）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた（実装前なので Status=Pending の試験は落ちる。実装の PR で外す）。
/// 設計メモ：docs/specs/reception-list-remaining.md（試験の番号 RL-01〜29 は 12.1 の表）、ADR-0055。危険事象：HZ-157〜166・HZ-109・HZ-010。
/// 会計連携の台帳（送信・照会・確定と同時の送信の仕事）で戻しが止まる場面を本物の API で作るため、会計連携の受入試験の部品（<see cref="Issue542Base"/>）の上に置く。
/// <para>
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、名前の合わせ込みはこのファイルだけで済むようにしてある。PR 本文にも挙げた）：
/// (1) 409 <c>encounter-status-changed</c> の本文の「いまの状態」の項目名は <c>status</c>・<c>statusSequence</c>（7.2 の手順6 は「いまの状態の符号と statusSequence」とだけ書く）。
/// (2) 409 <c>revert-target-changed</c> の本文の「いまの戻す先」の項目名は <c>to</c>（7.1 の <c>revert.to</c> にそろえた）。<see cref="CurrentTargetOf"/> で読む。
/// (3) 履歴（7.3）の遷移の並びの項目名は決まっていない。<c>transitions</c> か <c>items</c> のどちらでもよい（<see cref="HistoryRowsOf"/>）。
/// (4) 状態の表示名の設定の本文は、既存の設定の口（PUT /api/settings/{key}）の形（value・useDefault・expectedRevision・reason）。revision は reception.setting_change の最大。
/// (5) 拒否の記録の操作の名前（access.authorization_denial.operation）は、戻しに要る権限の名前（appointment.manage・record.physician.write）のどちらか。件数は医療機関の全体で数える。
/// </para>
/// 架空の値：患者は「試験　n番」、理由は「架空の理由：…」。
/// </summary>
public abstract class Issue545Base : Issue542Base
{
    protected const string LabelsKey = "reception.status_labels";
    protected const string StatusLabelsPath = "/api/reception/status-labels";

    /// <summary>7つの状態の符号と既定の名前（visit-flow.md 5.1、設計メモ 6.3 の既定値）。</summary>
    protected static readonly IReadOnlyDictionary<string, string> DefaultLabels = new Dictionary<string, string>
    {
        ["accepted"] = "受付済み",
        ["pre_examined"] = "予診済み",
        ["in_examination"] = "診察中",
        ["examination_finished"] = "診察終了",
        ["awaiting_billing"] = "会計待ち",
        ["settled"] = "会計済み",
        ["cancelled"] = "取消",
    };

    protected const string Reason = "架空の理由：別の患者の受付で診察を始めた";

    // ---------- API ----------

    protected static string RevertPath(string encounterId) => $"{Enc}/{encounterId}/status-reverts";

    protected static string HistoryPath(string encounterId) => $"{Enc}/{encounterId}/status-history";

    protected static JsonObject RevertBody(string patientId, string from, string to, long expectedSequence, string reason = Reason, Guid? requestId = null) => new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
        ["patientId"] = patientId,
        ["fromStatus"] = from,
        ["toStatus"] = to,
        ["expectedSequence"] = expectedSequence,
        ["reason"] = reason,
    };

    protected static Task<HttpResponseMessage> RevertAsync(Browser browser, string encounterId, JsonObject body) => browser.PostAsync(RevertPath(encounterId), body);

    /// <summary>いまの状態と番号（DB から読む）で本文を作って戻す。</summary>
    protected async Task<HttpResponseMessage> RevertNowAsync(Browser browser, string encounterId, string patientId, string to, string reason = Reason, Guid? requestId = null) =>
        await RevertAsync(browser, encounterId, RevertBody(patientId, await StatusAsync(encounterId), to, await SequenceAsync(encounterId), reason, requestId));

    protected async Task<JsonNode> RevertOkAsync(Browser browser, string encounterId, string patientId, string to, string reason = Reason, Guid? requestId = null)
    {
        var response = await RevertNowAsync(browser, encounterId, patientId, to, reason, requestId);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"戻しが {(int)response.StatusCode}（200 のはず）：{text}");
        return JsonNode.Parse(text)!;
    }

    protected static Task<HttpResponseMessage> RefreshAsync(Browser browser, DateOnly date, string? knownVersion) =>
        browser.GetAsync($"{Enc}/refresh?serviceDate={D(date)}" + (knownVersion is null ? "" : $"&knownVersion={Uri.EscapeDataString(knownVersion)}"));

    protected static Task<HttpResponseMessage> HistoryAsync(Browser browser, string encounterId) => browser.GetAsync(HistoryPath(encounterId));

    protected static JsonArray HistoryRowsOf(JsonNode history) => (history["transitions"] ?? history["items"])!.AsArray();

    protected static string? CurrentTargetOf(JsonNode problem) => (string?)(problem["to"] ?? problem["revert"]?["to"]);

    /// <summary>状態の表示名を設定する（管理者。応答をそのまま返す）。</summary>
    protected async Task<HttpResponseMessage> PutLabelsAsync(Setup s, JsonNode? value, Browser? browser = null, long? expectedRevision = null)
    {
        browser ??= (await AdminOfAsync(s)).Browser;
        return await browser.SendAsync(HttpMethod.Put, AuthzApi.Setting(LabelsKey), new JsonObject
        {
            ["value"] = value?.DeepClone(),
            ["useDefault"] = value is null,
            ["expectedRevision"] = expectedRevision ?? await LabelsRevisionAsync(s.Tenant),
            ["reason"] = "架空の理由：状態の名前を運用に合わせる",
        });
    }

    protected async Task SetLabelsAsync(Setup s, JsonNode? value)
    {
        var response = await PutLabelsAsync(s, value);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"表示名の設定が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    protected async Task<long> LabelsRevisionAsync(TestTenant tenant) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT coalesce(max(revision), 0) FROM reception.setting_change WHERE tenant_id = @t AND key = @k", ("t", tenant.Id), ("k", LabelsKey)),
            CultureInfo.InvariantCulture);

    // ---------- DB（管理用の接続で読む） ----------

    protected async Task<string> StatusAsync(string encounterId) =>
        (string)(await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @e", ("e", Guid.Parse(encounterId))))!;

    protected async Task<long> SequenceAsync(string encounterId) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT last_sequence FROM reception.encounter_state WHERE encounter_id = @e", ("e", Guid.Parse(encounterId))), CultureInfo.InvariantCulture);

    protected async Task<long> TransitionsAsync(string encounterId) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @e", ("e", Guid.Parse(encounterId))), CultureInfo.InvariantCulture);

    protected async Task<long> ManualRevertsAsync(TestTenant tenant) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE tenant_id = @t AND cause = 'manual_revert'", ("t", tenant.Id)),
            CultureInfo.InvariantCulture);

    /// <summary>その受付の最後の遷移の行（列名 → 値）。</summary>
    protected async Task<IReadOnlyDictionary<string, object?>> LastTransitionAsync(string encounterId) =>
        (await RowsAdminAsync("SELECT * FROM reception.encounter_status_change WHERE encounter_id = @e ORDER BY sequence DESC LIMIT 1", ("e", Guid.Parse(encounterId))))[0];

    /// <summary>「何も書かれていない」の確かめに使う数：その受付の遷移の行・いまの状態の番号・医療機関の戻しの行・戻しの監査。</summary>
    protected async Task<long[]> WrittenByRevertAsync(TestTenant tenant, string encounterId) =>
        [await TransitionsAsync(encounterId), await SequenceAsync(encounterId), await ManualRevertsAsync(tenant), await CountAuditAsync(tenant, "reception.status_reverted", null)];

    // ---------- 準備 ----------

    /// <summary>今日の「受付済み」の受付（患者は i 番目の架空の患者）。</summary>
    protected static async Task<(string EncounterId, string PatientId)> AcceptedAsync(Setup s, int person, Guid? physician = null)
    {
        var p = await RegisterOkAsync(s.Clerk, Distinct(person));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s, physician: physician));
        return (e, p.Id);
    }

    protected async Task<Browser> NurseOfAsync(Setup s, string userId = "test-user-31") =>
        (await LoginStaffAsync(s.Tenant, userId, "架空 看護一", Role.Nurse)).Browser;

    protected async Task<Browser> DietitianOfAsync(Setup s, string userId = "test-user-41") =>
        (await LoginStaffAsync(s.Tenant, userId, "架空 栄養一", Role.Dietitian)).Browser;

    /// <summary>予診を記録して「予診済み」にする（看護師。preinterview.md の口）。予診の ID を返す。</summary>
    protected static async Task<string> PreExamineAsync(Browser nurse, string encounterId, string patientId)
    {
        var acceptedAt = (await GetEncounterAsync(nurse, encounterId))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var recorded = await nurse.PostAsync($"{Enc}/{encounterId}/preinterviews", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["measuredAt"] = acceptedAt.ToString("O", CultureInfo.InvariantCulture),
            ["measurements"] = new JsonArray(),
            ["interview"] = "架空の聞き取り",
        });
        Assert.Equal(HttpStatusCode.Created, recorded.StatusCode);
        return (string)(await JsonOf(recorded))!["preinterviewId"]!;
    }

    protected static async Task StartOkAsync(Browser physician, string encounterId, string patientId) =>
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(physician, encounterId, patientId)).StatusCode);

    /// <summary>医師の SOAP を確定して「診察終了」にする（処方なし）。記録の ID と確定した版の ID を返す。</summary>
    protected static async Task<(string RecordId, string VersionId)> FinishAsync(Browser physician, string encounterId, string patientId)
    {
        var (recordId, revision) = await CreateDraftOkAsync(physician, encounterId, patientId);
        revision = await SaveOkAsync(physician, recordId, patientId, encounterId, revision, "架空の訴え", "架空の所見", "架空の評価", "架空の計画");
        var finalized = await FinalizeAsync(physician, recordId, patientId, encounterId, revision);
        var text = await finalized.Content.ReadAsStringAsync(Ct);
        Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"記録の確定が {(int)finalized.StatusCode}: {text}");
        return (recordId, (string)JsonNode.Parse(text)!["versionId"]!);
    }

    /// <summary>
    /// 記録の確定し直し（「診察終了」から戻した受付を、新しい記録の確定で再び「診察終了」にする。設計メモ 4.2 の注）。
    /// </summary>
    protected static Task<(string RecordId, string VersionId)> RefinishAsync(Browser physician, string encounterId, string patientId) =>
        FinishAsync(physician, encounterId, patientId);

    /// <summary>受付の診療日を n 日前にする（過去の日の受付を作る準備。管理者の接続。Issue424RecordHistoryTests と同じ形）。</summary>
    protected async Task MoveToPastAsync(string encounterId, int days = 1) =>
        Assert.Equal(1L, await ScalarAdminAsync(
            "WITH u AS (UPDATE reception.encounter SET service_date = service_date - @d WHERE id = @e RETURNING 1) SELECT count(*) FROM u",
            ("e", Guid.Parse(encounterId)), ("d", days)));

    // ---------- 応答 ----------

    protected static async Task<JsonNode> OkJsonAsync(HttpResponseMessage response, string what)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{what} が {(int)response.StatusCode}（200 のはず）：{text}");
        return JsonNode.Parse(text)!;
    }

    protected static async Task<JsonNode> RowOkAsync(Browser browser, string encounterId) =>
        RowOf(await ListAsync(browser), encounterId) ?? throw new Xunit.Sdk.XunitException("受付一覧に受付がない");

    protected static string? RevertToOf(JsonNode? holder) => (string?)holder?["revert"]?["to"];

    protected static string? BlockedByOf(JsonNode? holder) => (string?)holder?["revert"]?["blockedBy"];

    /// <summary>openWork を「種類/状態=件数」の並び（種類・状態の順）にする。null なら null。</summary>
    protected static string? OpenWorkOf(JsonNode? holder) =>
        holder?["openWork"] is JsonArray items
            ? string.Join(",", items.Select(i => $"{(string)i!["kind"]!}/{(string)i["state"]!}={(int)i["count"]!}").Order(StringComparer.Ordinal))
            : null;

    /// <summary>実行用の接続（zero_app_login）で、医療機関を設定したトランザクションの中で SQL を流し、拒まれた SQLSTATE を返す（通れば null）。必ず巻き戻す。</summary>
    protected async Task<string?> AppSqlStateAsync(Guid tenant, string sql, params (string Name, object? Value)[] parameters) =>
        await InTransactionAsync(Root.Database.ConnectionString, tenant, sql, parameters);

    /// <summary>所有者の接続で同じことをする（DB の CHECK・トリガーを、アプリの権限に先に止められずに確かめる。lessons の #874）。</summary>
    protected async Task<string?> OwnerSqlStateAsync(Guid tenant, string sql, params (string Name, object? Value)[] parameters) =>
        await InTransactionAsync(Root.Database.OwnerConnectionString, tenant, sql, parameters);

    private static async Task<string?> InTransactionAsync(string connectionString, Guid tenant, string sql, (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        try
        {
            await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
            {
                set.Parameters.AddWithValue("t", tenant.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            await using var commit = new NpgsqlCommand("SET CONSTRAINTS ALL IMMEDIATE", connection, tx); // 遅らせた制約もここで確かめる
            await commit.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
        finally
        {
            await tx.RollbackAsync(Ct); // どの試験も行を残さない
        }
    }
}
