using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// RL-20：手での戻しの行と状態の表示名の設定の行の書き出し・取り込み（#545、リスクA）。実装より先に、実装者とは別に qa が書いた。
/// PR #906 の臨床安全の実装前の確かめ（足りない 2）を受けて足した。
/// 設計メモ docs/specs/reception-list-remaining.md の 10節（取り込みの確かめを、業務の道の 7.2 の手順5a・7・8 から1つずつ写す）と 12.1 の RL-20。
/// 取り込みは、戻しの守り（今日の受付だけ・一度「診察終了」に進んだ受付は「診察中」より前へ戻らない・会計連携が止める・権限）を通らないもう1つの書き込みの道なので、
/// 細工ごとにファイル全体が拒まれ、行が1つも入らないことを確かめる（HZ-157・HZ-159・HZ-163・HZ-164）。
/// 元の DB の行は本物の API（戻し・設定・会計連携の送信・背景の処理の一回り）で作る。書き出し・取り込みの部品は #434 の試験（Issue434ExportTests）と同じ形。
/// 拒む理由の符号のうち設計メモに名前のないものは推測した（<see cref="Issue545Base.RevertImportRules"/>）。架空の値だけを使う。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue545ExportTests : Issue545Base, IAsyncLifetime
{
    private const string Changes = "reception/encounter_status_change.ndjson";
    private const string Settings = "reception/setting_change.ndjson";
    private const string Jobs = "billing_link/auto_send_request.ndjson";

    private readonly List<TargetSite> _targets = [];
    private readonly List<DirectoryInfo> _directories = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var target in _targets) await target.DisposeAsync();
        foreach (var directory in _directories)
        {
            try { directory.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        await base.DisposeAsync();
    }

    /// <summary>準備の医師・診療科の対応表を、対応表の権限を持つ管理者が作ったものにする（取り込みは時点の権限を確かめる。#433・#434 の試験と同じ）。</summary>
    protected override async Task OnReceptionSetUpAsync(Setup setup)
    {
        await base.OnReceptionSetUpAsync(setup);
        var (_, admin) = await AdminOfAsync(setup);
        await ExecAdminAsync("UPDATE billing_link.physician_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
        await ExecAdminAsync("UPDATE billing_link.department_link SET linked_by = @a WHERE tenant_id = @t", ("a", admin.StaffId), ("t", setup.Tenant.Id));
    }

    /// <summary>場面の受付（細工が読む）。</summary>
    private sealed record Scene(Setup S, string Sent, string Restarted, string PreReverted, string JobLater, string Reverted);

    /// <summary>
    /// 場面（すべて今日の受付）：
    /// Sent（1番）：記録を確定 →「診察終了」から戻す（医師）→ 記録を確定し直す → 来院を送る（会計待ち）。戻しの後に送信の行がある。
    /// Restarted（2番）：予診 → 診察を始める →「予診済み」へ戻す（医事職員）→ もう一度診察を始める（診察中）。
    /// PreReverted（3番）：予診 →「受付済み」へ戻す（看護師）。
    /// JobLater（4番）：確定と同時の送信を有効にした後に記録を確定 → 背景の処理の一回りの前に戻す → 確定し直す → 一回りで仕事ができて終わる。仕事は戻しの後に見つけたもの。
    /// Reverted（5番）：診察を始める → 記録を確定 →「診察終了」から戻した「診察中」のまま。
    /// 状態の表示名の設定：予診済みを「測定済み」にした。
    /// </summary>
    private async Task<Scene> SeedAsync()
    {
        var s = await SetUpReceptionAsync();
        var nurse = await NurseOfAsync(s);

        var sent = await Ready431Async(setup: s, person: 1, link: false);
        await RevertOkAsync(s.Physician, sent.EncounterId, sent.PatientId, "in_examination");
        await RefinishAsync(s.Physician, sent.EncounterId, sent.PatientId);
        var state = await StateAsync(await SubmitAsync(s.Clerk, sent.EncounterId, sent.PatientId), HttpStatusCode.OK);
        Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"来院の送信が受理にならない：{state.ToJsonString()}");

        var (restarted, p2) = await AcceptedAsync(s, 2);
        await PreExamineAsync(nurse, restarted, p2);
        await StartOkAsync(s.Physician, restarted, p2);
        await RevertOkAsync(s.Clerk, restarted, p2, "pre_examined");
        await StartOkAsync(s.Physician, restarted, p2);

        var (preReverted, p3) = await AcceptedAsync(s, 3);
        await PreExamineAsync(nurse, preReverted, p3);
        await RevertOkAsync(nurse, preReverted, p3, "accepted");

        var (reverted, p5) = await AcceptedAsync(s, 5);
        await StartOkAsync(s.Physician, reverted, p5);
        await FinishAsync(s.Physician, reverted, p5);
        await RevertOkAsync(s.Physician, reverted, p5, "in_examination");

        await UseOnFinalizeAsync(s);
        var job = await FinalizedAsync(s, 4);
        await RevertOkAsync(s.Physician, job.EncounterId, job.PatientId, "in_examination"); // 一回りの前（仕事はまだない）
        await RefinishAsync(s.Physician, job.EncounterId, job.PatientId);
        for (var i = 0; i < 4 && await JobOutcomeAsync(job.EncounterId) is null; i++) await RoundAsync(s);
        Assert.NotNull(await JobAsync(job.EncounterId)); // 仕事は戻しの後に見つけたもの

        await SetLabelsAsync(s, new JsonObject { ["pre_examined"] = "測定済み" });

        // 場面の前提：戻しの行が5つ、状態が思ったとおり
        Assert.Equal(5L, await ManualRevertsAsync(s.Tenant));
        Assert.Equal("awaiting_billing", await StatusAsync(sent.EncounterId));
        Assert.Equal("in_examination", await StatusAsync(restarted));
        Assert.Equal("accepted", await StatusAsync(preReverted));
        Assert.Equal("in_examination", await StatusAsync(reverted));
        return new Scene(s, sent.EncounterId, restarted, preReverted, job.EncounterId, reverted);
    }

    // ======================= 往復 =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Req", "REQ-105-4")]
    [Trait("Hazard", "HZ-157")]
    [Trait("Hazard", "HZ-164")]
    public async Task RL20_manual_reverts_and_the_status_label_setting_round_trip_unchanged()
    {
        var sc = await SeedAsync();
        var before = await ReceptionSnapshotAsync(Root.Database, sc.S.Tenant.Id);
        Assert.NotEmpty(before["reception.setting_change"]);

        var folder = await ExportOkAsync(sc.S.Tenant);
        Assert.True((int?)ManifestOf(folder)["formatVersion"] > 18, "書き出しの形の版を上げていない（10節。今は 18）");
        var changes = RowsOf(folder, Changes);
        Assert.Equal(5, changes.Count(r => (string?)r["cause"] == "manual_revert" && r["requestId"] is JsonValue && (string?)r["reason"] is { Length: > 0 }));
        Assert.All(changes.Where(r => (string?)r["cause"] != "manual_revert"), r => Assert.Null(r["requestId"])); // requestId は manual_revert だけ（10節）

        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit == 0, $"取り込みが失敗：{output}");

        var after = await ReceptionSnapshotAsync(target.Database, sc.S.Tenant.Id);
        foreach (var (table, rows) in before) Assert.Equal(rows, after[table]);
    }

    // ======================= 細工の拒否（10節の各行。RL-20） =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Req", "REQ-105-4")]
    [Trait("Hazard", "HZ-157")]
    [Trait("Hazard", "HZ-159")]
    [Trait("Hazard", "HZ-163")]
    [Trait("Hazard", "HZ-164")]
    public async Task RL20_an_export_that_bypasses_a_revert_guard_or_has_a_bad_status_label_is_refused_as_a_whole_and_writes_nothing()
    {
        var sc = await SeedAsync();
        var folder = await ExportOkAsync(sc.S.Tenant);
        var revertOf = (string e) => (Func<JsonObject, bool>)(r => (string?)r["encounterId"] == e && (string?)r["cause"] == "manual_revert");
        var sentRevertAt = At(RowsOf(folder, Changes).Single(revertOf(sc.Sent)));
        var sentLastAt = RowsOf(folder, Changes).Where(r => (string?)r["encounterId"] == sc.Sent).Max(At);
        var jobRevertAt = At(RowsOf(folder, Changes).Single(revertOf(sc.JobLater)));
        var sentRequestId = (string)RowsOf(folder, Changes).Single(revertOf(sc.Sent))["requestId"]!;
        var reverted = RowsOf(folder, Changes).Where(r => (string?)r["encounterId"] == sc.Reverted).OrderBy(r => (int)r["sequence"]!).ToList();
        Assert.True(sentLastAt > sentRevertAt, "場面の前提：送信の遷移が戻しより後");

        var cases = new (string Name, string File, Func<List<JsonObject>, List<JsonObject>> Edit, string Rule)[]
        {
            ("表にない組（予診済み → 診察中 を manual_revert にした）", Changes,
                rows => Each(rows, revertOf(sc.PreReverted), x => x["toStatus"] = "in_examination"), RevertImportRules.TransitionNotAllowed),
            ("「診察終了」から戻した「診察中」を、さらに受付済みへ戻した", Changes,
                rows => [.. rows, NextRevert(reverted[^1], "accepted")], RevertImportRules.RevertNotAllowed),
            ("診察中からの戻す先が、その前の開始の fromStatus（予診済み）と違う", Changes,
                rows =>
                {
                    Each(rows, revertOf(sc.Restarted), x => x["toStatus"] = "accepted");
                    var restartSequence = rows.Where(revertOf(sc.Restarted)).Select(x => (int)x["sequence"]!).Single() + 1;
                    return Each(rows, x => (string?)x["encounterId"] == sc.Restarted && (int?)x["sequence"] == restartSequence, x => x["fromStatus"] = "accepted");
                }, RevertImportRules.RevertTargetMismatch),
            ("理由のない戻し", Changes, rows => Each(rows, revertOf(sc.PreReverted), x => x["reason"] = null), RevertImportRules.RevertReasonMissing),
            ("requestId のない戻し", Changes, rows => Each(rows, revertOf(sc.PreReverted), x => x["requestId"] = null), RevertImportRules.RevertRequestIdMissing),
            ("同じ職員の requestId の重なり", Changes, rows => Each(rows, revertOf(sc.Reverted), x => x["requestId"] = sentRequestId), RevertImportRules.Duplicate),
            ("診療日と違う日の戻し", Changes, rows => Each(rows, revertOf(sc.PreReverted), x => x["changedAt"] = Text(At(x).AddDays(1))), RevertImportRules.RevertNotOnServiceDate),
            ("送信の行がある時点の「診察終了」からの戻し", Changes,
                rows => Each(rows, revertOf(sc.Sent), x => x["changedAt"] = Text(sentLastAt.AddMilliseconds(1))), RevertImportRules.RevertBlockedByBilling),
            ("終わっていない確定と同時の送信の仕事がある時点の「診察終了」からの戻し", Jobs,
                rows => Each(rows, x => (string?)x["encounterId"] == sc.JobLater, x => x["detectedAt"] = Text(jobRevertAt.AddMilliseconds(-1))), RevertImportRules.RevertBlockedByBilling),
            ("「診察終了」からの戻しを、その時点で医師の記録の権限のない職員（医事職員）にした", Changes,
                rows => Each(rows, revertOf(sc.Reverted), x => x["changedBy"] = sc.S.ClerkStaffId.ToString()), RevertImportRules.RoleNotHeld),
            ("表示名がほかの状態の既定の名前", Settings, rows => SetLabels(rows, new JsonObject { ["pre_examined"] = "診察中" }), RevertImportRules.ValueInvalid),
            ("表示名が11文字", Settings, rows => SetLabels(rows, new JsonObject { ["pre_examined"] = new string('測', 11) }), RevertImportRules.ValueInvalid),
            ("表示名の知らない符号", Settings, rows => SetLabels(rows, new JsonObject { ["examining"] = "測定済み" }), RevertImportRules.ValueInvalid),
        };

        foreach (var (name, file, edit, rule) in cases)
        {
            var tampered = Clone(folder);
            Rewrite(tampered, file, edit);
            var target = await NewTargetAsync();

            var (exit, output) = await ImportAsync(target, tampered);

            Assert.True(exit != 0, $"{name}：拒まれなかった");
            Assert.True(output.Contains(rule, StringComparison.Ordinal), $"{name}：規則 {rule} で拒まれなかった（出力：{output}）");
            Assert.True((await TextsOnAsync(target.Database, "SELECT id::text FROM tenancy.tenant WHERE status = 'active'")).Count == 0, $"{name}：医療機関が有効になった");
            Assert.True((await TextsOnAsync(target.Database,
                    "SELECT id::text FROM reception.encounter UNION ALL SELECT id::text FROM reception.encounter_status_change UNION ALL SELECT id::text FROM reception.setting_change")).Count == 0,
                $"{name}：受付の行が残った");
        }
    }

    // ======================= 補助 =======================

    /// <summary>row の次の番号に、row の行き先からの manual_revert の行を足す（同じ職員・新しい requestId・1ミリ秒後）。</summary>
    private static JsonObject NextRevert(JsonObject row, string to)
    {
        var next = (JsonObject)row.DeepClone();
        next["id"] = Guid.NewGuid().ToString();
        next["sequence"] = (int)row["sequence"]! + 1;
        next["fromStatus"] = (string)row["toStatus"]!;
        next["toStatus"] = to;
        next["cause"] = "manual_revert";
        next["reason"] = "架空の理由：細工した戻し";
        next["requestId"] = Guid.NewGuid().ToString();
        next["sourceId"] = null;
        next["changedAt"] = Text(At(row).AddMilliseconds(1));
        return next;
    }

    /// <summary>状態の表示名の設定の最新の行の値を差し替える（値が JSON の文字列として書かれていても、オブジェクトとして書かれていても）。</summary>
    private static List<JsonObject> SetLabels(List<JsonObject> rows, JsonObject value)
    {
        var latest = rows.Where(r => (string?)r["key"] == LabelsKey).OrderByDescending(r => (long)r["revision"]!).FirstOrDefault();
        Assert.NotNull(latest); // 細工の対象がない（場面の作り方の誤り）
        latest["value"] = latest["value"] is JsonValue v && v.TryGetValue<string>(out _) ? JsonValue.Create(value.ToJsonString()) : value;
        return rows;
    }

    private static List<JsonObject> Each(List<JsonObject> rows, Func<JsonObject, bool> when, Action<JsonObject> edit)
    {
        var hit = rows.Where(when).ToList();
        Assert.NotEmpty(hit); // 細工の対象がない（場面の作り方の誤り）
        foreach (var row in hit) edit(row);
        return rows;
    }

    private static DateTime At(JsonObject row) =>
        DateTime.Parse((string)row["changedAt"]!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    private static string Text(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary>受付の遷移・いまの状態・設定の変更の、その医療機関の全行（tenant_id を除く）。</summary>
    private static async Task<SortedDictionary<string, List<string>>> ReceptionSnapshotAsync(TestDatabase db, Guid tenant)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in new[] { "reception.encounter_status_change", "reception.encounter_state", "reception.setting_change" })
        {
            result[table] = await TextsOnAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM {table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenant));
        }

        return result;
    }

    private static async Task<List<string>> TextsOnAsync(TestDatabase db, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(db.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) result.Add(reader.GetString(0));
        return result;
    }

    private DirectoryInfo NewDirectory()
    {
        var directory = Directory.CreateTempSubdirectory("zero-export-545-");
        _directories.Add(directory);
        return directory;
    }

    private async Task<string> ExportOkAsync(TestTenant tenant)
    {
        var destination = Path.Combine(NewDirectory().FullName, "out");
        var (exit, output) = await TenantExportTestBase.RunAsync(Root.Database, "", "--export-tenant", tenant.Code, destination);
        Assert.True(exit == 0, $"書き出しが失敗：{output}");
        return destination;
    }

    private string Clone(string folder)
    {
        var destination = Path.Combine(NewDirectory().FullName, "copy");
        Copy(folder, destination);
        return destination;

        static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (var directory in Directory.GetDirectories(from)) Copy(directory, Path.Combine(to, Path.GetFileName(directory)));
        }
    }

    private async Task<TargetSite> NewTargetAsync()
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var target = new TargetSite(root, Clock);
        _targets.Add(target);
        Assert.Equal(0, (await TenantExportTestBase.RunAsync(root.Database, "", "--migrate")).Exit);
        return target;
    }
}
