using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 検査結果への対応の7表の書き出し・取り込みの受入試験（#949、リスクA）：往復、取り込みで働く確かめ、追記だけの表の守り、分離、古い版、操作の順番の入れ替え。
/// 実装より先に qa が書いた。場面・推測した点（LX1〜LX3）は <see cref="Issue949FollowUpExportTestBase"/>。
/// </summary>
[Trait("Issue", "949")]
public sealed class Issue949FollowUpExportTests : Issue949FollowUpExportTestBase
{
    private const string GuardSqlState = "ZR007"; // 指示・記録・取り下げ・確かめのトリガー（lab-result-followups.md 5節）
    private const string AppendOnlySqlState = "ZR005"; // 追記だけの表の書き換え・削除・TRUNCATE（#533 の関数を使う）

    /// <summary>指示の根拠（結び付け・報告・確認）を指す項目。</summary>
    private static readonly string[] BasisFields = ["linkId", "reportId", "reviewId"];

    /// <summary>指示 F1 に子の行があるファイル（細工 f1 で患者をそろえて変える）。</summary>
    private static readonly string[] ChildFilesOfF1 = [ActionFile, CorrectionAckFile, BlockedAckFile];

    /// <summary>同じ種類の指示のうち、開いている（生きている完了も取り下げも取消もない）指示の数。</summary>
    private const string OpenCount = """
        SELECT count(*) FROM orders.lab_followup x WHERE x.tenant_id = @t AND x.kind_id = @k
          AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_withdrawal w WHERE w.tenant_id = x.tenant_id AND w.followup_id = x.id)
          AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = x.tenant_id AND u.link_id = x.link_id)
          AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action a WHERE a.tenant_id = x.tenant_id AND a.followup_id = x.id AND a.entry_kind = 'completion'
                            AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action z WHERE z.tenant_id = a.tenant_id AND z.retracts_action_id = a.id))
        """;

    // ======================= 1. 往復（受入条件1・2） =======================

    [Fact]
    [Trait("Req", "#949-1")]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-574")]
    public async Task FollowUps_RoundTrip_AllSevenTablesSurviveExportAndImportWithEveryColumn()
    {
        var x = await SeedFxAsync();
        var db = Root.Database;
        var t = x.G.Tenant;
        foreach (var (table, atLeast) in FollowUpTables.Zip([5, 10, 17, 3, 3, 1, 3]))
            Assert.True(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)) >= atLeast, $"場面に {table} の行が {atLeast} 行ない");

        var original = await FollowUpSnapshotAsync(db, t);
        var (target, folder) = await RoundTripAsync(x.G.S.Tenant);
        AssertSnapshotsEqual(original, await FollowUpSnapshotAsync(target.Database, t), "往復の後");

        // 目録：7つのファイルが項目の種類（表の名前）つきで載り、件数が DB と同じ。項目は医療機関ID を除く全部の列（lowerCamelCase）
        var manifest = ManifestOf(folder);
        Assert.True((int)manifest["formatVersion"]! > PreviousFormatVersion, $"形の版が上がっていない：{(int)manifest["formatVersion"]!}");
        var listed = manifest["files"]!.AsArray().ToDictionary(f => (string)f!["path"]!, f => (string?)f!["itemType"]);
        foreach (var table in FollowUpTables)
        {
            var file = FileOf(table);
            Assert.True(listed.TryGetValue(file, out var itemType) && itemType == table, $"目録に {file}（{table}）がない");
            var rows = RowsOf(folder, file);
            Assert.Equal(await CountAsync(db, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", t)), rows.Count);
            var columns = (await TextsAsync(db, "SELECT column_name::text FROM information_schema.columns WHERE table_schema || '.' || table_name = @n AND column_name <> 'tenant_id'", ("n", table)))
                .Select(c => string.Concat(c.Split('_').Select((w, i) => i == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]))).Order(StringComparer.Ordinal).ToList();
            Assert.All(rows, r => Assert.Equal(columns, r.Select(p => p.Key).Order(StringComparer.Ordinal)));
            Assert.True(TenantExportTableCatalog.Tables[table] is { Kind: TenantExportTableCatalog.Kind.Exported } d && d.Detail == table, $"{table} が TenantExportTableCatalog で「書き出す」になっていない");
        }

        // 取り込み先からもう一度書き出すと、7つのファイルのバイト列が同じ
        var again = await ExportOkAsync(x.G.S.Tenant, target.Database);
        foreach (var file in FollowUpTables.Select(FileOf))
            Assert.True(File.ReadAllBytes(Path.Combine(folder, file)).SequenceEqual(File.ReadAllBytes(Path.Combine(again, file))), $"{file} を書き出し直すと、バイト列が元と違う");
    }

    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-570")]
    [Trait("Hazard", "HZ-572")]
    [Trait("Hazard", "HZ-574")]
    public async Task FollowUps_RoundTrip_ListsNoticesCountsAndDetailsLookTheSameAndTheApiKeepsRefusingInTheTarget()
    {
        var x = await SeedFxAsync();
        var g = x.G;
        await RefusesAsBeforeAsync(x, g.S.Admin1, Root.Database, "元"); // 比べる相手（元）で、同じ操作が同じ理由で拒まれる
        var target = await NewTargetAsync();
        await ImportOkAsync(target, await ExportOkAsync(g.S.Tenant));
        var (doctor, _) = await ReissueAndLoginAsync(target, g.S.Tenant, g.S.AdminStaff1.User.UserId, g.S.AdminStaff1.User.DisplayName); // 医師の職種も持つ管理者

        // 対応待ちの一覧・取消の知らせ・件数・患者ごとの読み・指示の詳細の本文が、元と同じ
        string[] paths =
        [
            "/api/lab-followups?scope=all&include=open", "/api/lab-followups?scope=all&include=closed", "/api/lab-followups?scope=role&include=open", "/api/lab-followups/count",
            "/api/lab-followup-kinds", "/api/admin/lab-followup-kinds", $"/api/patients/{g.P1}/lab-followups", $"/api/patients/{g.P2}/lab-followups",
            .. x.FollowUpIds.Select(f => $"/api/patients/{x.PatientOf(f)}/lab-followups/{f}"),
        ];
        foreach (var path in paths)
        {
            var before = await BodyOkAsync(g.S.Admin1, path);
            Assert.True(before == await BodyOkAsync(doctor, path), $"{path} の本文が元と違う");
        }

        // 開いた指示と、取消の時点で伝えていた知らせ（確かめていない G3）が、取り込み先の一覧に残っている
        var open = await BodyOkAsync(doctor, "/api/lab-followups?scope=all&include=open");
        foreach (var id in new[] { x.F4, x.F5, x.H1, x.G3 }) Assert.Contains(id, open, StringComparison.Ordinal);

        // 取り込み先でも、状態の移り・患者の照合が元と同じに働く（何も書かれない）
        await RefusesAsBeforeAsync(x, doctor, target.Database, "取り込み先");

        // 取り込み先で対応を続けられる：開いた指示に試みを足す、完了を誤記の印で開き直して記録し直す、残っていた取消の知らせを確かめる
        await OkJsonAsync(await ActionRawAsync(doctor, x.F5, g.P1, "attempt", result: "not_reached"));
        await OkJsonAsync(await ActionRawAsync(doctor, x.F2, g.P1, "retraction", note: "架空の理由：説明していなかった", retracts: x.C3));
        await OkJsonAsync(await UnlinkAckRawAsync(doctor, x.G3, g.P2));
        foreach (var (followUp, state) in new[] { (x.F5, "unreached"), (x.F2, "pending"), (x.G3, "withdrawn") })
            Assert.Equal(state, (string?)(await OkJsonAsync(await doctor.GetAsync($"/api/patients/{x.PatientOf(followUp)}/lab-followups/{followUp}")))["state"]);
    }

    /// <summary>対応の状態と患者の照合による拒否（元と取り込み先の両方に当てる。拒まれた操作は何も書かない）。</summary>
    private static async Task RefusesAsBeforeAsync(Fx x, Browser doctor, TestDatabase db, string where)
    {
        var (p1, p2) = (x.G.P1, x.G.P2);
        async Task RefusedAsync(HttpResponseMessage response, string code)
        {
            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(response.StatusCode == HttpStatusCode.Conflict && text.Contains($"urn:zero:problem:{code}\"", StringComparison.Ordinal), $"{where}：{code} で拒まれない：{(int)response.StatusCode} {text}");
            }
        }

        var snapshot = await FollowUpSnapshotAsync(db, x.G.Tenant);
        await RefusedAsync(await ActionRawAsync(doctor, x.F1, p1, "attempt", result: "reached"), "lab-followup-completed");
        await RefusedAsync(await ActionRawAsync(doctor, x.F3, p1, "completion"), "lab-followup-withdrawn");
        await RefusedAsync(await ActionRawAsync(doctor, x.G2, p2, "completion"), "lab-followup-stopped");
        await RefusedAsync(await ActionRawAsync(doctor, x.F5, p2, "attempt", result: "reached"), "lab-result-context-mismatch");
        await RefusedAsync(await ActionRawAsync(doctor, x.F5, p1, "completion"), "lab-followup-correction-unacknowledged"); // 訂正の印が残っている
        await RefusedAsync(await ActionRawAsync(doctor, x.F1, p1, "retraction", note: "架空の理由", retracts: x.C1), "already-retracted");
        AssertSnapshotsEqual(snapshot, await FollowUpSnapshotAsync(db, x.G.Tenant), $"{where}で拒まれた操作の後");
    }

    /// <summary>
    /// 同じ結び付け・同じ種類の指示が2つ開いた状態は、正しい操作で起きる（1つ目を対応済みにする → 2つ目を指示する → 1つ目の完了に誤記の印を付ける。API は誤記の印を拒まない）。
    /// 12節の「指示ごとに［…完了とその印を組で…］」の順をそのまま使うと、1つ目を開いた状態まで入れてから2つ目を足すことになり、5.2 のトリガー
    /// （同じ種類の開いた指示がある）に当たって、正しい書き出しが戻せない。入れる順は、指示をまたいで決める必要がある（受入条件2。復元の道で記録が失われる。HZ-574）。
    /// </summary>
    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-574")]
    public async Task FollowUps_RoundTrip_TwoOpenInstructionsOfTheSameKindReachedByRetractingACompletionAreImported()
    {
        var g = await SeedGroundAsync();
        await ImportReportAsync(g, "A-1", g.P1, g.OrderA, "7.40");
        var report = await ReportIdAsync(g, "A-1");
        await OkJsonAsync(await ReviewRawAsync(g.Reviewer, report));

        // 電話：1つ目 → 完了 → 2つ目 → 1つ目の完了に誤記の印（2つとも開いている）
        var first = await InstructAsync(g.Instructor, report, g.Phone);
        var completion = await CompleteAsync(g.Nurse, first, g.P1);
        await InstructAsync(g.Instructor, report, g.Phone);
        await RetractAsync(g.Nurse, first, g.P1, completion);
        // 受付から電話：1つ目 → 完了 → 2つ目 → 完了 → 1つ目の完了に誤記の印 → 1つ目をもう一度完了（2つとも対応済み）
        var third = await InstructAsync(g.Instructor, report, g.ClerkCall);
        var c3 = await CompleteAsync(g.Clerk, third, g.P1);
        var fourth = await InstructAsync(g.Instructor, report, g.ClerkCall);
        await CompleteAsync(g.Clerk, fourth, g.P1);
        await RetractAsync(g.Clerk, third, g.P1, c3);
        await CompleteAsync(g.Clerk, third, g.P1, 1, "letter");
        // 案内：1つ目 → 完了 → 2つ目（開いたまま）→ 1つ目の完了に誤記の印 → 1つ目を取り下げ
        var fifth = await InstructAsync(g.Instructor, report, g.Guide);
        var c5 = await CompleteAsync(g.Nurse, fifth, g.P1);
        await InstructAsync(g.Instructor, report, g.Guide);
        await RetractAsync(g.Nurse, fifth, g.P1, c5);
        await OkJsonAsync(await WithdrawRawAsync(g.Instructor, fifth, g.P1));

        Assert.Equal(2, await CountAsync(Root.Database, OpenCount, ("t", g.Tenant), ("k", g.Phone)));
        Assert.Equal(1, await CountAsync(Root.Database, OpenCount, ("t", g.Tenant), ("k", g.Guide)));
        var original = await FollowUpSnapshotAsync(Root.Database, g.Tenant);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, await ExportOkAsync(g.S.Tenant));
        Assert.True(exit == 0, $"正しい操作でできた書き出しが拒まれた：{output}");
        AssertSnapshotsEqual(original, await FollowUpSnapshotAsync(target.Database, g.Tenant), "同じ種類の開いた指示が2つある場面");
    }

    // ======================= 2. 追記だけの表の守り（受入条件2） =======================

    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-571")]
    [Trait("Hazard", "HZ-572")]
    public async Task FollowUps_Database_AfterImportTheAppendOnlyAndStateTriggersStillRefuseInTheTarget()
    {
        var x = await SeedFxAsync();
        var g = x.G;
        var (target, _) = await RoundTripAsync(g.S.Tenant);

        // 取り込みがトリガーを止めたまま残していない（7表のトリガーの名前と有効・無効が、取り込みをしていない DB と同じで、どれも有効）
        const string triggers = """
            SELECT c.relname || '.' || t.tgname || ':' || t.tgenabled::text FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'orders' AND c.relname LIKE 'lab\_followup%' AND NOT t.tgisinternal ORDER BY 1
            """;
        var expected = await TextsAsync(Root.Database, triggers);
        Assert.True(expected.Count >= 17 && expected.All(l => l.EndsWith(":O", StringComparison.Ordinal)), $"元の DB のトリガー：{string.Join("、", expected)}");
        Assert.Equal(expected, await TextsAsync(target.Database, triggers));

        await DatabaseRefusesAsync(x, Root.Database); // 比べる相手（元）で、同じ書き込みが同じ符号で拒まれる
        await DatabaseRefusesAsync(x, target.Database);
    }

    private static async Task DatabaseRefusesAsync(Fx x, TestDatabase db)
    {
        var g = x.G;
        // 取り込んだ行は、所有者の接続でも書き換え・削除・TRUNCATE できない（CHECK を満たす値で試す。拒んだのがトリガーであることを SQLSTATE で見る）
        foreach (var (table, column) in new[]
                 {
                     ("lab_followup", "instructed_at"), ("lab_followup_action", "recorded_at"), ("lab_followup_withdrawal", "withdrawn_at"),
                     ("lab_followup_correction_ack", "acked_at"), ("lab_followup_unlink_ack", "acked_at"), ("lab_followup_blocked_ack", "acked_at"),
                 })
        {
            await RefusedAsync(db, g.Tenant, AppendOnlySqlState, $"UPDATE orders.{table} SET {column} = {column} + interval '1 minute'");
            await RefusedAsync(db, g.Tenant, AppendOnlySqlState, $"DELETE FROM orders.{table}");
            await RefusedAsync(db, g.Tenant, AppendOnlySqlState, $"TRUNCATE orders.{table} CASCADE");
        }

        await RefusedAsync(db, g.Tenant, GuardSqlState, "UPDATE orders.lab_followup_kind SET assignee_role = 'clerk' WHERE code = 'phone'");
        await RefusedAsync(db, g.Tenant, GuardSqlState, "DELETE FROM orders.lab_followup_kind WHERE code = 'letter'");

        // 取り込んだ指示の状態の移り：閉じた（F1）・取り下げた（F3）・取り消した結び付けの（G2）指示には、試み・完了を足せない
        const string insertAction = """
            INSERT INTO orders.lab_followup_action (tenant_id, id, followup_id, patient_id, entry_kind, occurred_at, method, result, recorded_by, recorded_at, request_id)
            SELECT tenant_id, gen_random_uuid(), id, patient_id, @k, now() - interval '1 minute', 'phone', CASE WHEN @k = 'attempt' THEN 'reached' END, instructed_by, now(), gen_random_uuid()
            FROM orders.lab_followup WHERE id = @f
            """;
        foreach (var followUp in new[] { x.F1, x.F3, x.G2 })
            foreach (var kind in new[] { "attempt", "completion" })
                await RefusedAsync(db, g.Tenant, GuardSqlState, insertAction, ("k", kind), ("f", Guid.Parse(followUp)));
        // 閉じた指示（F1）・取り消した結び付けの指示（G2）は取り下げられない
        foreach (var followUp in new[] { x.F1, x.G2 })
            await RefusedAsync(db, g.Tenant, GuardSqlState, """
                INSERT INTO orders.lab_followup_withdrawal (tenant_id, followup_id, patient_id, reason, withdrawn_by, withdrawn_at, request_id)
                SELECT tenant_id, id, patient_id, '架空の理由', instructed_by, now(), gen_random_uuid() FROM orders.lab_followup WHERE id = @f
                """, ("f", Guid.Parse(followUp)));
        // 別の患者の記録は外部キーが拒む
        await RefusedAsync(db, g.Tenant, "23503", """
            INSERT INTO orders.lab_followup_action (tenant_id, id, followup_id, patient_id, entry_kind, occurred_at, method, result, recorded_by, recorded_at, request_id)
            SELECT tenant_id, gen_random_uuid(), id, @p, 'attempt', now() - interval '1 minute', 'phone', 'reached', instructed_by, now(), gen_random_uuid() FROM orders.lab_followup WHERE id = @f
            """, ("p", Guid.Parse(g.P2)), ("f", Guid.Parse(x.F5)));
    }

    private static async Task RefusedAsync(TestDatabase db, Guid tenant, string sqlState, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(db.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, connection, tx);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var error = await Record.ExceptionAsync(() => command.ExecuteNonQueryAsync(Ct));
        Assert.True((error as PostgresException)?.SqlState == sqlState, $"SQLSTATE {sqlState} で拒まれない：{sql}（{(error as PostgresException)?.SqlState ?? error?.GetType().Name ?? "通った"}）");
    }

    // ======================= 3. 細工を拒む（12節の「取り込みで確かめること」の行ごと） =======================

    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-308")]
    [Trait("Hazard", "HZ-570")]
    [Trait("Hazard", "HZ-572")]
    public async Task FollowUps_Import_RefusesInstructionsRecordsAndAcksThatPointToAnotherPatientReportLinkOrInstruction()
    {
        var x = await SeedFxAsync();
        var (g, p1, p2) = (x.G, x.G.P1, x.G.P2);
        await AssertEachTamperIsRefusedAsync(x,
        [
            // 指示（F）
            new("f1 指示と子の行の患者をそろえて別の患者にした（結び付けの患者と違う）", PatientMismatch, f =>
            {
                foreach (var child in ChildFilesOfF1) Edit(f, child, Of(x.F1), r => r["patientId"] = p2);
                return ([FollowUpFile], Edit(f, FollowUpFile, Id(x.F1), r => r["patientId"] = p2), "patientId");
            }),
            new("f2 指示を別の患者の結び付け・報告・確認に付け替えた", PatientMismatch, f =>
            {
                var other = One(f, FollowUpFile, Id(x.G2));
                return ([FollowUpFile], Edit(f, FollowUpFile, Id(x.F2), r =>
                {
                    foreach (var name in BasisFields) r[name] = (string)other[name]!;
                }), "patientId|linkId");
            }),
            Tampered("f3 指示の報告が結び付けの報告と違う", LinkMismatch, FollowUpFile, Id(x.F3), r => r["reportId"] = x.RE, "reportId"),
            new("f4 根拠の確認が、同じ患者の別の結び付けの確認", ReviewLinkMismatch, f =>
            {
                var review = (string)One(f, FollowUpFile, Id(x.H1))["reviewId"]!; // H1 も p1 の指示で、結び付けだけが違う
                return ([FollowUpFile], Edit(f, FollowUpFile, Id(x.F2), r => r["reviewId"] = review), "reviewId");
            }),
            Tampered("f5 結び付けが書き出しにない", Missing, FollowUpFile, Id(x.F2), r => r["linkId"] = Guid.NewGuid().ToString(), "linkId"),
            Tampered("f6 根拠の確認が書き出しにない", Missing, FollowUpFile, Id(x.F2), r => r["reviewId"] = Guid.NewGuid().ToString(), "reviewId"),
            Tampered("f7 種類が書き出しにない", Missing, FollowUpFile, Id(x.F2), r => r["kindId"] = Guid.NewGuid().ToString(), "kindId"),
            // 記録（A）
            Tampered("a1 記録の患者が指示の患者と違う", PatientMismatch, ActionFile, Id(x.C2), r => r["patientId"] = p2, "patientId"),
            Tampered("a2 記録を別の患者の指示に付け替えた", PatientMismatch, ActionFile, Id(x.C3), r => r["followupId"] = x.G2, "patientId|followupId"),
            Tampered("a3 記録の指示が書き出しにない", Missing, ActionFile, Id(x.C2), r => r["followupId"] = Guid.NewGuid().ToString(), "followupId"),
            Tampered("a4 誤記の印が別の指示の記録を指す", Missing, ActionFile, Id(x.X1), r => r["retractsActionId"] = x.GA2, "retractsActionId"),
            Tampered("a5 受診時に説明の受付が別の患者の受付", PatientMismatch, ActionFile, Id(x.C3), r => r["encounterId"] = g.EB, "encounterId|patientId"),
            Tampered("a6 受診時に説明の受付が書き出しにない", Missing, ActionFile, Id(x.C3), r => r["encounterId"] = Guid.NewGuid().ToString(), "encounterId"),
            // 取り下げ（W）
            Tampered("w1 取り下げの患者が指示の患者と違う", PatientMismatch, WithdrawalFile, Of(x.F3), r => r["patientId"] = p2, "patientId"),
            Tampered("w2 取り下げの指示が書き出しにない", Missing, WithdrawalFile, Of(x.F3), r => r["followupId"] = Guid.NewGuid().ToString(), "followupId"),
            // 確かめ（C・U・B）
            Tampered("c1 訂正の確かめの患者が指示の患者と違う", PatientMismatch, CorrectionAckFile, Of(x.F1), r => r["patientId"] = p2, "patientId"),
            new("c2 訂正の確かめが別の報告の訂正を指す", Missing, f =>
            {
                var other = (string)One(f, CorrectionAckFile, Of(x.H1))["correctionId"]!;
                return ([CorrectionAckFile], Edit(f, CorrectionAckFile, Of(x.F1), r => r["correctionId"] = other), "correctionId");
            }),
            Tampered("c3 訂正の確かめの報告が指示の報告と違う", $"{LinkMismatch}|{Missing}", CorrectionAckFile, Of(x.F1), r => r["reportId"] = x.RE, "reportId|correctionId"),
            Tampered("c4 訂正の確かめの指示が書き出しにない", Missing, CorrectionAckFile, Of(x.F1), r => r["followupId"] = Guid.NewGuid().ToString(), "followupId"),
            Tampered("u1 取消の知らせの確かめの患者が指示の患者と違う", PatientMismatch, UnlinkAckFile, Of(x.G1), r => r["patientId"] = p1, "patientId"),
            new("u2 取消の知らせの確かめが、取り消していない結び付けの指示を指す", Missing, f =>
            {
                var link = (string)One(f, FollowUpFile, Id(x.F5))["linkId"]!;
                return ([UnlinkAckFile], Edit(f, UnlinkAckFile, Of(x.G1), r => (r["followupId"], r["linkId"], r["patientId"]) = (x.F5, link, p1)), "linkId|followupId");
            }),
            Tampered("u3 取消の知らせの確かめの結び付けは取り消されているが、指示の結び付けと違う", $"{LinkMismatch}|{PatientMismatch}", UnlinkAckFile, Of(x.G1),
                r => r["followupId"] = x.F5, "linkId|followupId|patientId"),
            Tampered("b1 取り込めていない訂正の確かめの患者が指示の患者と違う", PatientMismatch, BlockedAckFile, Of(x.F1), r => r["patientId"] = p2, "patientId"),
            new("b2 取り込めていない訂正の確かめが別の報告の拒否を指す", Missing, f =>
            {
                var other = (string)One(f, BlockedAckFile, Of(x.H1))["rejectionId"]!;
                return ([BlockedAckFile], Edit(f, BlockedAckFile, Of(x.F1), r => r["rejectionId"] = other), "rejectionId|reportId");
            }),
        ]);
    }

    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-571")]
    [Trait("Hazard", "HZ-572")]
    public async Task FollowUps_Import_RefusesRowsThatBreakTheStateTransitionsOfAnInstruction()
    {
        var x = await SeedFxAsync();
        await AssertEachTamperIsRefusedAsync(x,
        [
            new("s1 完了の誤記の印を別の試みに付け替え、生きている完了を2つにした", MultipleLiveCompletions, f =>
            {
                Edit(f, ActionFile, Id(x.X2), r => r["retractsActionId"] = x.A2);
                return ([ActionFile, FollowUpFile], null, null);
            }),
            new("s2 対応済みの指示に取り下げがある", WithdrawnWithLiveCompletion, f =>
            {
                Edit(f, WithdrawalFile, Of(x.F3), r => r["followupId"] = x.F1);
                return ([WithdrawalFile, ActionFile, FollowUpFile], null, null);
            }),
            Tampered("s3 誤記の印が誤記の印を指す", RetractionOfRetraction, ActionFile, Id(x.X1), r => r["retractsActionId"] = x.X2, "retractsActionId"),
            new("s4 1つの記録に誤記の印が2つある", Duplicate, f =>
            {
                Edit(f, ActionFile, Id(x.X1), r => r["retractsActionId"] = x.C1);
                return ([ActionFile], null, "retractsActionId");
            }),
            Tampered("s5 取消のない結び付けの指示に、取消の後の誤記の印がある", AfterUnlinkMismatch, ActionFile, Id(x.X1), r => r["afterUnlink"] = true, "afterUnlink"),
            new("s6 訂正の確かめが、取り消した結び付けの指示を指す（患者・報告はそろえた）", AckOnUnlinked, f =>
                ([CorrectionAckFile], Edit(f, CorrectionAckFile, Of(x.H1), r => (r["followupId"], r["patientId"]) = (x.G2, x.G.P2)), "followupId")),
            new("s7 取り込めていない訂正の確かめが、取り消した結び付けの指示を指す（患者・報告はそろえた）", AckOnUnlinked, f =>
                ([BlockedAckFile], Edit(f, BlockedAckFile, Of(x.H1), r => (r["followupId"], r["patientId"]) = (x.G2, x.G.P2)), "followupId")),
            new("s8 同じ指示の取り下げが2行ある", Duplicate, f =>
            {
                var line = 0;
                Rewrite(f, WithdrawalFile, rows =>
                {
                    var copy = rows.Single(r => Of(x.F3)(r)).DeepClone().AsObject();
                    copy["requestId"] = Guid.NewGuid().ToString();
                    rows.Add(copy);
                    line = rows.Count;
                    return rows;
                });
                return ([WithdrawalFile], line, "followupId");
            }),
        ]);
    }

    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-573")]
    [Trait("Hazard", "HZ-308")]
    public async Task FollowUps_Import_RefusesRowsWrittenByStaffWithoutTheRoleAtThatTimeIncludingACorrectionAckByAClerk()
    {
        var x = await SeedFxAsync();
        var nurse = x.G.NurseStaff.StaffId.ToString();
        var clerk = x.G.S.Setup.ClerkStaffId.ToString();
        var admin = x.G.AdminOnly.StaffId.ToString(); // 診療の操作（lab_result.respond・confirm）を持たない
        var unknown = Guid.NewGuid().ToString();
        await AssertEachTamperIsRefusedAsync(x,
        [
            Tampered("r1 看護師が指示した", Role_, FollowUpFile, Id(x.F5), r => r["instructedBy"] = nurse, "instructedBy"),
            Tampered("r2 医師の職種を外されていた間に指示した", Role_, FollowUpFile, Id(x.F5), r => r["instructedAt"] = x.RoleGapAt, "instructedBy"),
            Tampered("r3 管理者だけの職員が連絡を記録した", Role_, ActionFile, Id(x.A2), r => r["recordedBy"] = admin, "recordedBy"),
            Tampered("r4 看護師が受診時に説明の完了を記録した", Role_, ActionFile, Id(x.C3), r => r["recordedBy"] = nurse, "recordedBy"),
            Tampered("r5 看護師が受診時に説明の完了に誤記の印を付けた", Role_, ActionFile, Id(x.X6), r => r["recordedBy"] = nurse, "recordedBy"),
            Tampered("r6 医師の職種を外されていた間に受診時に説明の完了を記録した", Role_, ActionFile, Id(x.C3), r => r["recordedAt"] = x.RoleGapAt, "recordedBy"),
            Tampered("r7 看護師が取り下げた", Role_, WithdrawalFile, Of(x.F3), r => r["withdrawnBy"] = nurse, "withdrawnBy"),
            Tampered("r8 医師の職種を外されていた間に取り下げた", Role_, WithdrawalFile, Of(x.F3), r => r["withdrawnAt"] = x.RoleGapAt, "withdrawnBy"),
            Tampered("r9 値を読めない医事職員が、訂正後の値を見たと記録した（LX3）", Role_, CorrectionAckFile, Of(x.F1), r => r["ackedBy"] = clerk, "ackedBy"),
            Tampered("r10 管理者だけの職員が訂正を確かめた", Role_, CorrectionAckFile, Of(x.F1), r => r["ackedBy"] = admin, "ackedBy"),
            Tampered("r11 管理者だけの職員が取消の知らせを確かめた", Role_, UnlinkAckFile, Of(x.G1), r => r["ackedBy"] = admin, "ackedBy"),
            Tampered("r12 管理者だけの職員が取り込めていない訂正を確かめた", Role_, BlockedAckFile, Of(x.F1), r => r["ackedBy"] = admin, "ackedBy"),
            Tampered("r13 看護師が種類を変えた", Role_, KindFile, Id(x.G.Letter.ToString()), r => r["updatedBy"] = nurse, "updatedBy"),
            Tampered("r14 指示した職員が書き出しにいない", Missing, FollowUpFile, Id(x.F5), r => r["instructedBy"] = unknown, "instructedBy"),
            Tampered("r15 記録した職員が書き出しにいない", Missing, ActionFile, Id(x.A2), r => r["recordedBy"] = unknown, "recordedBy"),
            Tampered("r16 取り下げた職員が書き出しにいない", Missing, WithdrawalFile, Of(x.F3), r => r["withdrawnBy"] = unknown, "withdrawnBy"),
            Tampered("r17 訂正を確かめた職員が書き出しにいない", Missing, CorrectionAckFile, Of(x.F1), r => r["ackedBy"] = unknown, "ackedBy"),
            Tampered("r18 取消の知らせを確かめた職員が書き出しにいない", Missing, UnlinkAckFile, Of(x.G1), r => r["ackedBy"] = unknown, "ackedBy"),
            Tampered("r19 取り込めていない訂正を確かめた職員が書き出しにいない", Missing, BlockedAckFile, Of(x.F1), r => r["ackedBy"] = unknown, "ackedBy"),
            Tampered("r20 種類を変えた職員が書き出しにいない", Missing, KindFile, Id(x.G.Letter.ToString()), r => r["updatedBy"] = unknown, "updatedBy"),
        ]);
    }

    [Fact]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-308")]
    public async Task FollowUps_Import_RefusesValuesTheApiWouldRefuseInKindsInstructionsRecordsAndReasons()
    {
        var x = await SeedFxAsync();
        var phone = Id(x.G.Phone.ToString());
        var letter = Id(x.G.Letter.ToString());
        const string rlo = "架空の\u202Eメモ";
        const string zeroWidth = "架空の\u200Bメモ";
        const string control = "架空の\u0007メモ";
        await AssertEachTamperIsRefusedAsync(x,
        [
            // 種類（5.1）
            Tampered("k1 符号の書式", Shape, KindFile, letter, r => r["code"] = "Letter-1", "code"),
            Tampered("k2 名前が31文字", Shape, KindFile, letter, r => r["name"] = new string('案', 31), "name"),
            Tampered("k3 名前に向きを変える文字", Shape, KindFile, letter, r => r["name"] = rlo, "name"),
            Tampered("k4 知らない扱い", Shape, KindFile, letter, r => r["handling"] = "visit", "handling"),
            Tampered("k5 知らない担当の職種", Shape, KindFile, letter, r => r["assigneeRole"] = "dietitian", "assigneeRole"),
            Tampered("k6 受診時に説明の担当が医師でない", Shape, KindFile, Id(x.G.Explain.ToString()), r => r["assigneeRole"] = "nurse", "assigneeRole|handling"),
            Tampered("k7 並びが0", Shape, KindFile, letter, r => r["displayOrder"] = 0, "displayOrder"),
            new("k8 同じ符号の種類が2つ", Duplicate, f =>
            {
                Edit(f, KindFile, letter, r => r["code"] = "phone");
                return ([KindFile], null, "code");
            }),
            Tampered("k9 名前が空白だけ", Shape, KindFile, phone, r => r["name"] = "　 ", "name"),
            // 指示のメモ（5.2）
            Tampered("m1 メモに見えない文字", Shape, FollowUpFile, Id(x.F1), r => r["memo"] = zeroWidth, "memo"),
            Tampered("m2 メモが501文字", Shape, FollowUpFile, Id(x.F1), r => r["memo"] = new string('あ', 501), "memo"),
            Tampered("m3 メモが空白だけ", Shape, FollowUpFile, Id(x.F1), r => r["memo"] = "　 ", "memo"),
            // 記録（5.3 の種類ごとの列の組。NULL を当てたものを含む）
            Tampered("n1 知らない記録の種類", Shape, ActionFile, Id(x.A2), r => r["entryKind"] = "note", "entryKind"),
            Tampered("n2 知らない方法", Shape, ActionFile, Id(x.A1), r => r["method"] = "email", "method"),
            Tampered("n3 知らない結果", Shape, ActionFile, Id(x.A1), r => r["result"] = "unknown", "result"),
            Tampered("n4 試みに結果がない", Shape, ActionFile, Id(x.A1), r => r["result"] = null, "result"),
            Tampered("n5 試みに日時がない", Shape, ActionFile, Id(x.A1), r => r["occurredAt"] = null, "occurredAt"),
            Tampered("n6 試みの方法が受診時に説明", Shape, ActionFile, Id(x.A1), r => r["method"] = "explained_at_visit", "method|encounterId"),
            Tampered("n7 方法がその他なのにメモがない", Shape, ActionFile, Id(x.A2), r => r["note"] = null, "note"),
            Tampered("n8 試みに取消の後の印がある", Shape, ActionFile, Id(x.A1), r => r["afterUnlink"] = false, "afterUnlink"),
            Tampered("n9 完了に結果がある", Shape, ActionFile, Id(x.C2), r => r["result"] = "reached", "result"),
            Tampered("n10 受診時に説明の完了に受付がない", Shape, ActionFile, Id(x.C3), r => r["encounterId"] = null, "encounterId"),
            Tampered("n11 電話・手紙の完了に受付がある", Shape, ActionFile, Id(x.C2), r => r["encounterId"] = x.G.EA, "encounterId"),
            Tampered("n12 誤記の印に理由がない", Shape, ActionFile, Id(x.X1), r => r["note"] = null, "note"),
            Tampered("n13 誤記の印に、取消の後かどうかがない", Shape, ActionFile, Id(x.X1), r => r["afterUnlink"] = null, "afterUnlink"),
            Tampered("n14 誤記の印が何も指さない", Shape, ActionFile, Id(x.X1), r => r["retractsActionId"] = null, "retractsActionId"),
            Tampered("n15 連絡した日時が記録した日時より後", TimeOrder, ActionFile, Id(x.A2), r => r["occurredAt"] = Shift(r["recordedAt"], TimeSpan.FromHours(1)), "occurredAt|recordedAt"),
            Tampered("n16 記録のメモに向きを変える文字", Shape, ActionFile, Id(x.A2), r => r["note"] = rlo, "note"),
            Tampered("n17 誤記の理由に制御文字", Shape, ActionFile, Id(x.X1), r => r["note"] = control, "note"),
            // 理由・確かめのメモ（5.4・5.6）
            Tampered("v1 取り下げの理由が空白だけ", Shape, WithdrawalFile, Of(x.F3), r => r["reason"] = "　 ", "reason"),
            Tampered("v2 取り下げの理由に見えない文字", Shape, WithdrawalFile, Of(x.F3), r => r["reason"] = zeroWidth, "reason"),
            Tampered("v3 取り下げの理由が501文字", Shape, WithdrawalFile, Of(x.F3), r => r["reason"] = new string('あ', 501), "reason"),
            Tampered("v4 取消の知らせの確かめのメモに向きを変える文字", Shape, UnlinkAckFile, Of(x.G1), r => r["note"] = rlo, "note"),
        ]);
    }

    // ======================= 4. 医療機関の分離 =======================

    [Fact]
    [Trait("Req", "#949-1")]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-302")]
    [Trait("Hazard", "HZ-308")]
    public async Task FollowUps_Export_ContainsNoRowOfAnotherTenantAndImportNeitherTouchesNorAcceptsIdsOfAnotherTenant()
    {
        var a = await SeedFxAsync();
        var c = await SeedFxAsync("kakuu-03", "架空第三クリニック", MarkerC, 40);

        // A の書き出しに C の対応の ID・メモが出ない
        var raw = RawOf(await ExportOkAsync(a.G.S.Tenant));
        foreach (var fragment in c.Ids.Append(MarkerC).Append(c.G.Tenant.ToString())) Assert.DoesNotContain(fragment, raw, StringComparison.OrdinalIgnoreCase);

        // C の入った取り込み先に A を取り込んでも、C の対応の行は変わらず、A の行は元と同じ
        var folderC = await ExportOkAsync(c.G.S.Tenant);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folderC);
        var before = await FollowUpSnapshotAsync(target.Database, c.G.Tenant);
        AssertSnapshotsEqual(await FollowUpSnapshotAsync(Root.Database, c.G.Tenant), before, "C の往復の後");
        await ImportOkAsync(target, await ExportOkAsync(a.G.S.Tenant));
        AssertSnapshotsEqual(before, await FollowUpSnapshotAsync(target.Database, c.G.Tenant), "A を取り込んだ後の C");
        AssertSnapshotsEqual(await FollowUpSnapshotAsync(Root.Database, a.G.Tenant), await FollowUpSnapshotAsync(target.Database, a.G.Tenant), "取り込み先の A");

        // 取り込み先にいる C の ID を指す A の行は、書き出しにないものとして拒む（C の行があることも出力に出さない）
        await AssertEachTamperIsRefusedAsync(a,
        [
            Tampered("t1 別の医療機関の種類", Missing, FollowUpFile, Id(a.F2), r => r["kindId"] = c.G.Phone.ToString(), "kindId"),
            Tampered("t2 別の医療機関の指示に付けた記録", Missing, ActionFile, Id(a.C2), r => r["followupId"] = c.F5, "followupId"),
            Tampered("t3 別の医療機関の受付で説明した", Missing, ActionFile, Id(a.C3), r => r["encounterId"] = c.G.EA, "encounterId"),
            Tampered("t4 別の医療機関の医師が指示した", Missing, FollowUpFile, Id(a.F5), r => r["instructedBy"] = c.G.InstructorStaff.StaffId.ToString(), "instructedBy"),
            Tampered("t5 別の医療機関の結び付け", Missing, FollowUpFile, Id(a.F2), r => r["linkId"] = (string)One(folderC, FollowUpFile, Id(c.F2))["linkId"]!, "linkId"),
        ], prepare: async t =>
        {
            await ImportOkAsync(t, folderC);
        }, foreignIds: c.Ids);
    }

    // ======================= 5. 形の版（受入条件3） =======================

    [Fact]
    [Trait("Req", "#949-3")]
    [Trait("Hazard", "HZ-310")]
    public async Task FollowUps_Import_AVersion25ExportIsReadWithNoFollowUpsAndAVersion25ExportCarryingTheNewFilesIsRefused()
    {
        var x = await SeedFxAsync();
        var folder = await ExportOkAsync(x.G.S.Tenant);
        Assert.True((int)ManifestOf(folder)["formatVersion"]! > PreviousFormatVersion, "形の版が上がっていない");

        // (i) 版25の書き出し：7表は0件、ほかの検査の行（訂正・確認・結び付け・取消・拒否）は元と同じに入る
        var old = Clone(folder);
        Issue345FormatVersionTests.MakeVersion25(old);
        Assert.Equal(PreviousFormatVersion, (int)ManifestOf(old)["formatVersion"]!);
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, old);
        Assert.True(exit == 0, $"版25の書き出しが取り込めない：{output}");
        var expected = await FollowUpSnapshotAsync(Root.Database, x.G.Tenant);
        foreach (var table in FollowUpTables) expected[table] = [];
        AssertSnapshotsEqual(expected, await FollowUpSnapshotAsync(target.Database, x.G.Tenant), "版25の取り込みの後");

        // (ii) 版25を名乗りながら7つのファイルを持つ書き出し：何も書かずに拒む。
        // 版26より後に足されたファイル（#535 の引用など）は先に除く。残すと、そちらが理由でも拒まれ、対応のファイルが拒まれることを確かめたことにならない。
        // (i) で取り込めた書き出しとの違いが7つのファイルだけであることを照らしてから、知らない項目の種類として拒まれることを見る。
        var lying = Clone(folder);
        Issue345FormatVersionTests.MakeVersion26(lying);
        RewriteManifest(lying, m => m["formatVersion"] = PreviousFormatVersion);
        Assert.Equal(FollowUpTables.Select(FileOf).Order(StringComparer.Ordinal), ListedFiles(lying).Except(ListedFiles(old), StringComparer.Ordinal).Order(StringComparer.Ordinal));
        Assert.Empty(ListedFiles(old).Except(ListedFiles(lying), StringComparer.Ordinal));
        var refused = await NewTargetAsync();
        var (refusedExit, refusedOutput) = await ImportAsync(refused, lying);
        Assert.True(refusedExit != 0, "版25を名乗って対応のファイルを持つ書き出しが取り込まれた");
        Assert.Contains("規則 manifest.unknown_item_type ", refusedOutput, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(refused.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t", ("t", x.G.Tenant)));
        foreach (var id in x.Ids) Assert.DoesNotContain(id, refusedOutput, StringComparison.OrdinalIgnoreCase);

        static string[] ListedFiles(string export) => ManifestOf(export)["files"]!.AsArray().Select(f => (string)f!["path"]!).ToArray();
    }

    // ======================= 6. 乱数で操作の順番を入れ替えても成り立つ（design-and-verification.md 3.5） =======================

    /// <summary>
    /// 主張：API が受けた操作の列なら、どの順番でも、書き出し → 取り込みで7表の全行が元と同じに戻り、取り込み先で患者・結び付けの組と状態の不変条件が成り立つ。
    /// 操作は API で送り、受け付けられなかったもの（4xx）は列に「×」で残す。5xx は落とす。
    /// </summary>
    [Theory]
    [Trait("Req", "#949-2")]
    [Trait("Hazard", "HZ-570")]
    [Trait("Hazard", "HZ-572")]
    [Trait("Hazard", "HZ-574")]
    [InlineData(9491)]
    [InlineData(9492)]
    [InlineData(9493)]
    public async Task FollowUps_RoundTrip_AnyOperationOrderAcceptedByTheApiIsImportedWithTheSamePatientsAndStates(int seed)
    {
        var random = new Random(seed);
        var trail = new StringBuilder().Append(CultureInfo.InvariantCulture, $"種 {seed}：");
        var g = await SeedGroundAsync();
        var db = Root.Database;
        (string Accession, string Owner, string Order)[] files = [("A-1", g.P1, g.OrderA), ("E-5", g.P2, g.OrderB)];
        var reports = new List<string>();
        foreach (var (accession, owner, order) in files)
        {
            await ImportReportAsync(g, accession, owner, order, "7.00");
            reports.Add(await ReportIdAsync(g, accession));
            await OkJsonAsync(await ReviewRawAsync(g.Reviewer, reports[^1]));
        }

        Guid[] kinds = [g.Phone, g.Guide, g.Explain]; // 少ない種類で、同じ種類の指示が重なる場合を作る
        var value = 0;
        string NextValue() => string.Create(CultureInfo.InvariantCulture, $"{7.10m + (++value * 0.10m):0.00}");
        // 戻り値は、同じ検体の疑い（#1169）で断られたか。断られた理由がこれなら、列に「×疑い」で残す
        async Task<bool> TryAsync(string label, Task<HttpResponseMessage> send)
        {
            using var response = await send;
            Assert.True((int)response.StatusCode < 500, $"{label}：{(int)response.StatusCode}\n{trail}");
            var doubt = response.StatusCode == HttpStatusCode.Conflict && (await response.Content.ReadAsStringAsync(Ct)).Contains("lab-followup-specimen-doubt", StringComparison.Ordinal);
            trail.Append(label).Append(response.IsSuccessStatusCode ? "、" : doubt ? "×疑い、" : "×、");
            return doubt;
        }

        // 「いま説明した」が同じ検体の疑いで止まったとき（#1169）の、画面が案内する手順（lab-result-followups.md 13.9）：指示だけを出す → 取消の知らせを確かめたと記録する → 説明を記録する。
        // どれも通るはずなので、断られたら落とす。乱数は引かない（操作の列は変わらない）
        async Task ExplainAfterReleasingTheDoubtAsync(string reportId, string patientId, string encounterId)
        {
            var followUp = await InstructAsync(g.Instructor, reportId, g.Explain);
            foreach (var undone in await TextsAsync(db, """
                         SELECT l.report_id::text || ' ' || l.link_no::text FROM orders.lab_result_link l JOIN orders.lab_result_unlink u ON u.tenant_id = l.tenant_id AND u.link_id = l.id
                         WHERE l.tenant_id = @t AND l.patient_id = @p AND l.report_id <> @r ORDER BY u.unlinked_at
                         """, ("t", g.Tenant), ("p", Guid.Parse(patientId)), ("r", Guid.Parse(reportId))))
            {
                var parts = undone.Split(' ');
                await OkJsonAsync(await g.Instructor.PostAsync($"/api/lab-reports/{parts[0]}/links/{parts[1]}/unlink-notices/ack", new JsonObject
                { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId }));
            }

            await OkJsonAsync(await ActionRawAsync(g.Instructor, followUp, patientId, "completion", method: "explained_at_visit", encounter: encounterId));
            trail.Append("（指示だけ → 知らせを確かめた → 説明を記録）、");
        }

        for (var step = 0; step < 90; step++)
        {
            var i = random.Next(reports.Count);
            var live = await LiveLinkAsync(reports[i]);
            var all = await TextsAsync(db, "SELECT x.id::text || ' ' || x.patient_id::text || ' ' || x.report_id::text FROM orders.lab_followup x WHERE x.tenant_id = @t ORDER BY x.instructed_at", ("t", g.Tenant));
            var pick = all.Count == 0 ? null : all[random.Next(all.Count)].Split(' ');
            var n = pick is null ? 0 : all.IndexOf(string.Join(' ', pick));
            var op = pick is null ? 0 : random.Next(15);
            switch (op)
            {
                case <= 2 when live is not null:
                    {
                        var kind = random.Next(kinds.Length);
                        var explained = kinds[kind] == g.Explain && random.Next(2) == 0 ? (live.Value.Patient == g.P1 ? g.EA : g.EB) : null;
                        var doubt = await TryAsync($"指示({i},{kind}{(explained is null ? "" : "説明")})", InstructRawAsync(g.Instructor, reports[i], kinds[kind], explainedAt: explained));
                        if (doubt) await ExplainAfterReleasingTheDoubtAsync(reports[i], live.Value.Patient, explained!);
                        break;
                    }

                case 3 or 4:
                    await TryAsync($"試み({n})", ActionRawAsync(g.Nurse, pick![0], pick[1], "attempt", result: random.Next(2) == 0 ? "reached" : "not_reached"));
                    break;
                case 5 or 6:
                    await TryAsync($"完了({n})", ActionRawAsync(g.Nurse, pick![0], pick[1], "completion"));
                    break;
                case 7 or 8:
                    {
                        var target = await TextsAsync(db, """
                            SELECT a.id::text FROM orders.lab_followup_action a WHERE a.followup_id = @f AND a.entry_kind <> 'retraction'
                              AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action z WHERE z.tenant_id = a.tenant_id AND z.retracts_action_id = a.id) ORDER BY a.recorded_at DESC LIMIT 1
                            """, ("f", Guid.Parse(pick![0])));
                        if (target.Count > 0) await TryAsync($"誤記({n})", ActionRawAsync(g.Instructor, pick[0], pick[1], "retraction", note: "架空の理由", retracts: target[0]));
                        break;
                    }

                case 9:
                    await TryAsync($"取り下げ({n})", WithdrawRawAsync(g.Instructor, pick![0], pick[1]));
                    break;
                case 10:
                    await ImportReportAsync(g, files[i].Accession, files[i].Owner, files[i].Order, NextValue());
                    trail.Append(CultureInfo.InvariantCulture, $"訂正({i})、");
                    break;
                case 11 when live is not null:
                    await TryAsync($"確認({i})", ReviewRawAsync(g.Reviewer, reports[i]));
                    break;
                case 12:
                    await TryAsync($"訂正の確かめ({n})", CorrectionAckRawAsync(g.Instructor, pick![0], pick[1], pick[2]));
                    break;
                case 13 when live is not null && random.Next(2) == 0:
                    await UnlinkAsync(g, reports[i]);
                    trail.Append(CultureInfo.InvariantCulture, $"取消({i})、");
                    break;
                case 13 when live is null:
                    await RelinkAsync(g, reports[i], random.Next(2) == 0 ? g.P1 : g.P2);
                    trail.Append(CultureInfo.InvariantCulture, $"結び直し({i})、");
                    await TryAsync($"確認({i})", ReviewRawAsync(g.Reviewer, reports[i]));
                    break;
                case 14:
                    await TryAsync($"取消の確かめ({n})", UnlinkAckRawAsync(g.Instructor, pick![0], pick[1]));
                    break;
            }
        }

        Assert.True(await CountAsync(db, "SELECT count(*) FROM orders.lab_followup WHERE tenant_id = @t", ("t", g.Tenant)) >= 4, $"指示が少なすぎる：{trail}");
        var original = await FollowUpSnapshotAsync(db, g.Tenant);
        var site = await NewTargetAsync();
        var (exit, output) = await ImportAsync(site, await ExportOkAsync(g.S.Tenant));
        Assert.True(exit == 0, $"API が受けた操作の書き出しが拒まれた：{output}\n{trail}");
        AssertSnapshotsEqual(original, await FollowUpSnapshotAsync(site.Database, g.Tenant), trail.ToString());

        // 取り込み先の不変条件：指示・記録の患者＝結び付けの患者、生きている完了は指示ごとに多くて1つ、取り下げた指示に生きている完了がない、取消の後の印は取り消した結び付けだけ
        foreach (var (what, sql) in new[]
                 {
                     ("結び付けと患者・報告が違う指示", "SELECT count(*) FROM orders.lab_followup x JOIN orders.lab_result_link l ON l.tenant_id = x.tenant_id AND l.id = x.link_id WHERE x.tenant_id = @t AND (l.patient_id <> x.patient_id OR l.report_id <> x.report_id)"),
                     ("指示と患者が違う記録", "SELECT count(*) FROM orders.lab_followup_action a JOIN orders.lab_followup x ON x.tenant_id = a.tenant_id AND x.id = a.followup_id WHERE a.tenant_id = @t AND a.patient_id <> x.patient_id"),
                     ("生きている完了が2つある指示", "SELECT count(*) FROM (SELECT 1 FROM orders.lab_followup_action a WHERE a.tenant_id = @t AND a.entry_kind = 'completion' AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action z WHERE z.tenant_id = a.tenant_id AND z.retracts_action_id = a.id) GROUP BY a.followup_id HAVING count(*) > 1) q"),
                     ("取り下げたのに生きている完了がある指示", "SELECT count(*) FROM orders.lab_followup_withdrawal w JOIN orders.lab_followup_action a ON a.tenant_id = w.tenant_id AND a.followup_id = w.followup_id AND a.entry_kind = 'completion' WHERE w.tenant_id = @t AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action z WHERE z.tenant_id = a.tenant_id AND z.retracts_action_id = a.id)"),
                     ("取り消していない結び付けの、取消の後の誤記の印", "SELECT count(*) FROM orders.lab_followup_action a JOIN orders.lab_followup x ON x.tenant_id = a.tenant_id AND x.id = a.followup_id WHERE a.tenant_id = @t AND a.after_unlink AND NOT EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = x.tenant_id AND u.link_id = x.link_id)"),
                 })
            Assert.True(await CountAsync(site.Database, sql, ("t", g.Tenant)) == 0, $"取り込み先に{what}がある：{trail}");
    }
}
