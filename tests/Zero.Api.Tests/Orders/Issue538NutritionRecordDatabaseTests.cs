using System.Net;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録の DB の守り（#538、設計メモ docs/specs/nutrition-records.md の 5節・11.1 の NG-1、ADR-0053）。実装より先に qa が書いた。
/// 実行用の接続（zero_app）で、記録・下書き・版・既読・取消の確かめ・依頼の取消の確かめの行を直接入れ、CHECK・トリガー・外部キー・権限が拒むことを見る。
///
/// 行の作り方：既存の行（API で作ったもの）を to_jsonb で写し、変える列だけ差し替えて jsonb_populate_record で入れ直す（列の一覧を試験に持たないため。
/// 実装で列が増えても、写した行がそのまま通る）。どの「拒む」試験も、同じ形で正しい値の行が通ること（対照）を同じ試験の中で確かめ、
/// 別の理由（足りない列など）で拒まれているのではないことを示す。どの試験も行を残さない（トランザクションを巻き戻す）。
/// 推測した点：トリガーの SQLSTATE は ZR002（設計メモ 5.3）、CHECK は 23514、外部キーは 23503、権限は 42501。
/// </summary>
public sealed class Issue538NutritionRecordDatabaseTests : Issue538NutritionRecordTestBase
{
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Privilege = "42501";
    private const string Trigger = "ZR002";

    private string App => Root.Database.ConnectionString;

    private sealed record Fx(
        NgCtx C, Guid Request, Guid Linked, Guid LinkedVersion, Guid Unlinked, Guid UnlinkedVersion, Guid NgDraftOnly, Guid SoapDraftOnly,
        Guid Voided, Guid AcceptedCancelled, Guid UnacceptedCancelled);

    private async Task<Fx> FixtureAsync()
    {
        var c = await NgSetUpAsync();
        var (request, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (linked, linkedVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        var (unlinked, unlinkedVersion) = await FinalizedNgAsync(c.Dietitian, c.E2, c.P2, null);
        // 下書きだけの栄養指導の記録（時間・形・4欄あり）と、下書きだけの医師の記録（4欄あり）。版を直接入れる試験に使う
        var (ngDraft, ngRevision) = await CreateNgOkAsync(c.Dietitian2, c.E1, c.P1, null);
        await SaveNgOkAsync(c.Dietitian2, ngDraft, NgSaveBody(c.P1, c.E1, ngRevision, await EncounterAcceptedAtAsync(c.E1), 20, "group"));
        var (soapDraft, soapRevision) = await CreateDraftOkAsync(c.S.Physician, c.E2, c.P2);
        await SaveOkAsync(c.S.Physician, soapDraft, c.P2, c.E2, soapRevision, "架空の訴え", "", "", "");
        // 依頼に結び付いて取消した記録
        var (voided, voidedVersion) = await FinalizedNgAsync(c.Dietitian, (await CreateOkAsync(c.S.Clerk, CreateBody(c.P1, c.S))), c.P1, request);
        var voidedEncounter = (string)(await ScalarAdminAsync("SELECT encounter_id::text FROM records.clinical_record WHERE id = @r", ("r", Guid.Parse(voided))))!;
        await VoidNgOkAsync(c.Dietitian, voided, c.P1, voidedEncounter, voidedVersion);
        // 受け付けてから取消した依頼と、受け付けずに取消した依頼
        var (acceptedCancelled, acVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P2, c.E2, "架空の目的：受け付け後に取消");
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, acceptedCancelled, c.P2, c.E2, acVersion)).StatusCode);
        var (unacceptedCancelled, ucVersion) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "架空の目的：受け付け前に取消");
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, unacceptedCancelled, c.P2, c.E2, ucVersion)).StatusCode);
        return new Fx(c, Guid.Parse(request), Guid.Parse(linked), Guid.Parse(linkedVersion), Guid.Parse(unlinked), Guid.Parse(unlinkedVersion),
            Guid.Parse(ngDraft), Guid.Parse(soapDraft), Guid.Parse(voided), Guid.Parse(acceptedCancelled), Guid.Parse(unacceptedCancelled));
    }

    private static async Task<PostgresException?> TryAsync(string connectionString, Guid tenant, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            var affected = await command.ExecuteNonQueryAsync(Ct);
            Assert.True(affected != 0 || !sql.TrimStart().StartsWith("INSERT", StringComparison.OrdinalIgnoreCase), $"入れる元の行がなかった：{sql}");
            return null;
        }
        catch (PostgresException e)
        {
            return e;
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    private async Task RejectedAsync(Fx f, string what, string sql, string[] allowed, params (string Name, object? Value)[] parameters)
    {
        var error = await TryAsync(App, f.C.S.Tenant.Id, sql, parameters);
        Assert.True(error is not null, $"{what}：拒まれなかった");
        if (allowed.Length > 0) Assert.True(allowed.Contains(error!.SqlState), $"{what}：{error.SqlState} {error.MessageText}");
    }

    private async Task AcceptedAsync(Fx f, string what, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await TryAsync(App, f.C.S.Tenant.Id, sql, parameters);
        Assert.True(error is null, $"{what}（対照）：拒まれた {error?.SqlState} {error?.MessageText}");
    }

    private static string Patch(params (string Column, object? Value)[] columns)
    {
        var o = new JsonObject();
        foreach (var (column, value) in columns) o[column] = value is null ? null : JsonValue.Create(value.ToString());
        return o.ToJsonString();
    }

    /// <summary>記録の行 @src を写し、id・create_request_id を新しくして @patch で差し替えて入れる。</summary>
    private const string CopyRecord = """
        INSERT INTO records.clinical_record
        SELECT (jsonb_populate_record(NULL::records.clinical_record,
                 to_jsonb(c) || jsonb_build_object('id', gen_random_uuid(), 'create_request_id', gen_random_uuid()) || @patch::jsonb)).*
        FROM records.clinical_record c WHERE c.id = @src
        """;

    /// <summary>下書きだけの記録 @src の下書きから版1を作って入れる（@patch で差し替え）。</summary>
    private const string VersionFromDraft = """
        INSERT INTO records.record_version
        SELECT (jsonb_populate_record(NULL::records.record_version,
                 to_jsonb(d) || jsonb_build_object('id', gen_random_uuid(), 'version_number', 1, 'supersedes_version_id', NULL, 'supersedes_version_number', NULL,
                   'correction_reason', NULL, 'finalized_by', d.author, 'finalized_at', now(), 'finalized_from_revision', d.revision,
                   'finalize_request_id', gen_random_uuid(), 'patient_demographics_version', 1) || @patch::jsonb)).*
        FROM records.record_draft d WHERE d.record_id = @src
        """;

    // ---------- 記録の行の CHECK（5.2） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-306-1")]
    public async Task NG1_a_record_row_refuses_an_unknown_type_request_columns_on_other_types_and_only_one_of_request_and_requester_including_null_pairs()
    {
        var f = await FixtureAsync();
        var src = ("src", (object?)f.Linked);
        await AcceptedAsync(f, "栄養指導の記録（依頼あり）の写し", CopyRecord, ("patch", Patch()), src);
        await AcceptedAsync(f, "栄養指導の記録（依頼なし）の写し", CopyRecord, ("patch", Patch(("nutrition_request_id", null), ("nutrition_requested_by", null))), src);

        await RejectedAsync(f, "決まっていない種類", CopyRecord, [Check], ("patch", Patch(("record_type", "nursing_note"))), src);
        await RejectedAsync(f, "医師の SOAP に依頼", CopyRecord, [Check], ("patch", Patch(("record_type", "physician_soap"))), src);
        await RejectedAsync(f, "追記に依頼", CopyRecord, [Check, ForeignKey, Trigger], ("patch", Patch(("record_type", "physician_addendum"))), src);
        await RejectedAsync(f, "依頼だけあって依頼した医師が NULL", CopyRecord, [Check], ("patch", Patch(("nutrition_requested_by", null))), src);
        await RejectedAsync(f, "依頼した医師だけあって依頼が NULL", CopyRecord, [Check], ("patch", Patch(("nutrition_request_id", null))), src);
        // 種類が NULL の行は既存の NOT NULL で止まる（CHECK を OR の NULL で素通りさせない）
        await RejectedAsync(f, "種類が NULL", CopyRecord, [], ("patch", Patch(("record_type", null))), src);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-306-2")]
    public async Task NG1_the_request_columns_checks_hold_for_every_null_combination_in_a_temporary_table_with_the_same_check_expressions()
    {
        var f = await FixtureAsync();
        // lessons.md の「CHECK は OR の片方が NULL で素通りする」：本物の表の CHECK の式を読み、NULL の組を一時表に当てる
        var expressions = new List<string>();
        await using (var connection = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("""
                SELECT pg_get_constraintdef(oid) FROM pg_constraint
                WHERE conrelid = 'records.clinical_record'::regclass AND contype = 'c'
                  AND (pg_get_constraintdef(oid) LIKE '%nutrition_request%')
                """, connection);
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct)) expressions.Add(reader.GetString(0));
        }

        Assert.True(expressions.Count >= 2, "依頼の列の CHECK が2つない");
        await using var tmp = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await tmp.OpenAsync(Ct);
        await using (var create = new NpgsqlCommand(
                         "CREATE TEMP TABLE ng1 (record_type text NOT NULL, nutrition_request_id uuid, nutrition_requested_by uuid, " + string.Join(", ", expressions) + ")", tmp))
            await create.ExecuteNonQueryAsync(Ct);

        var cases = new (string Type, bool Request, bool Requester, bool Ok)[]
        {
            ("nutrition_guidance", true, true, true), ("nutrition_guidance", false, false, true), ("nutrition_guidance", true, false, false), ("nutrition_guidance", false, true, false),
            ("physician_soap", false, false, true), ("physician_soap", true, true, false), ("physician_soap", true, false, false), ("physician_soap", false, true, false),
            ("physician_addendum", false, false, true), ("physician_addendum", true, true, false),
        };
        foreach (var (type, request, requester, ok) in cases)
        {
            await using var insert = new NpgsqlCommand("INSERT INTO ng1 VALUES (@t, @r, @b)", tmp);
            insert.Parameters.AddWithValue("t", type);
            insert.Parameters.AddWithValue("r", request ? Guid.NewGuid() : DBNull.Value);
            insert.Parameters.AddWithValue("b", requester ? Guid.NewGuid() : DBNull.Value);
            PostgresException? error = null;
            try { await insert.ExecuteNonQueryAsync(Ct); }
            catch (PostgresException e) { error = e; }
            Assert.True(ok == (error is null), $"{type}・依頼 {(request ? "あり" : "NULL")}・依頼した医師 {(requester ? "あり" : "NULL")}：{(ok ? "通るはずが拒まれた" : "拒むはずが通った")}");
        }
    }

    // ---------- 時間・形の CHECK と版のトリガー（5.3） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-306-2")]
    public async Task NG1_minutes_outside_1_to_600_and_unknown_forms_are_refused_on_drafts()
    {
        var f = await FixtureAsync();
        const string Update = "UPDATE records.record_draft SET guidance_minutes = @m, guidance_form = @g WHERE record_id = @r";
        await AcceptedAsync(f, "1分・集団", Update, ("m", (short)1), ("g", "group"), ("r", f.NgDraftOnly));
        await AcceptedAsync(f, "600分・個別", Update, ("m", (short)600), ("g", "individual"), ("r", f.NgDraftOnly));
        await AcceptedAsync(f, "書きかけの NULL", Update, ("m", null), ("g", null), ("r", f.NgDraftOnly));
        await RejectedAsync(f, "0分", Update, [Check], ("m", (short)0), ("g", "group"), ("r", f.NgDraftOnly));
        await RejectedAsync(f, "601分", Update, [Check], ("m", (short)601), ("g", "group"), ("r", f.NgDraftOnly));
        await RejectedAsync(f, "形 phone", Update, [Check], ("m", (short)30), ("g", "phone"), ("r", f.NgDraftOnly));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-306-2")]
    public async Task NG1_the_version_trigger_requires_minutes_and_form_on_nutrition_versions_and_forbids_them_on_physician_versions()
    {
        var f = await FixtureAsync();
        var ng = ("src", (object?)f.NgDraftOnly);
        var soap = ("src", (object?)f.SoapDraftOnly);

        await AcceptedAsync(f, "栄養指導の版（時間・形あり）", VersionFromDraft, ("patch", Patch()), ng);
        await RejectedAsync(f, "栄養指導の版で時間が NULL", VersionFromDraft, [Trigger], ("patch", Patch(("guidance_minutes", null))), ng);
        await RejectedAsync(f, "栄養指導の版で形が NULL", VersionFromDraft, [Trigger], ("patch", Patch(("guidance_form", null))), ng);
        await RejectedAsync(f, "栄養指導の版で両方 NULL", VersionFromDraft, [Trigger], ("patch", Patch(("guidance_minutes", null), ("guidance_form", null))), ng);

        await AcceptedAsync(f, "医師の版（時間・形なし）", VersionFromDraft, ("patch", Patch()), soap);
        await RejectedAsync(f, "医師の版に時間", VersionFromDraft, [Trigger], ("patch", Patch(("guidance_minutes", 30))), soap);
        await RejectedAsync(f, "医師の版に形", VersionFromDraft, [Trigger], ("patch", Patch(("guidance_form", "individual"))), soap);
    }

    // ---------- 既読・取消の確かめの外部キー（5.4） ----------

    private const string InsertRead = """
        INSERT INTO records.nutrition_record_read (tenant_id, version_id, read_by, record_id, version_number, patient_id, read_request_id)
        VALUES (@t, @v, @by, @r, @n, @p, gen_random_uuid())
        """;

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-306-3")]
    [Trait("Req", "REQ-412-3")]
    public async Task NG1_a_read_row_is_only_for_the_requesting_physician_on_a_requested_record_and_a_finalized_version_of_the_same_record_and_patient()
    {
        var f = await FixtureAsync();
        var t = f.C.S.Tenant.Id;
        var a = f.C.S.PhysicianStaff.StaffId;
        var p1 = Guid.Parse(f.C.P1);
        await AcceptedAsync(f, "依頼した医師の既読", InsertRead, ("t", t), ("v", f.LinkedVersion), ("by", a), ("r", f.Linked), ("n", 1), ("p", p1));
        await RejectedAsync(f, "依頼した医師でない医師", InsertRead, [ForeignKey], ("t", t), ("v", f.LinkedVersion), ("by", f.C.Physician2Staff.StaffId), ("r", f.Linked), ("n", 1), ("p", p1));
        await RejectedAsync(f, "依頼のない記録", InsertRead, [ForeignKey], ("t", t), ("v", f.UnlinkedVersion), ("by", a), ("r", f.Unlinked), ("n", 1), ("p", Guid.Parse(f.C.P2)));
        await RejectedAsync(f, "別の記録の版", InsertRead, [ForeignKey], ("t", t), ("v", f.UnlinkedVersion), ("by", a), ("r", f.Linked), ("n", 1), ("p", p1));
        await RejectedAsync(f, "版の番号の食い違い", InsertRead, [ForeignKey], ("t", t), ("v", f.LinkedVersion), ("by", a), ("r", f.Linked), ("n", 2), ("p", p1));
        await RejectedAsync(f, "別の患者", InsertRead, [ForeignKey], ("t", t), ("v", f.LinkedVersion), ("by", a), ("r", f.Linked), ("n", 1), ("p", Guid.Parse(f.C.P2)));
    }

    private const string InsertVoidAck = """
        INSERT INTO records.nutrition_record_void_ack (tenant_id, record_id, acked_by, patient_id, ack_request_id)
        VALUES (@t, @r, @by, @p, gen_random_uuid())
        """;

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-3")]
    public async Task NG1_a_void_acknowledgement_is_only_for_a_voided_record_and_only_by_the_requesting_physician()
    {
        var f = await FixtureAsync();
        var t = f.C.S.Tenant.Id;
        var p1 = Guid.Parse(f.C.P1);
        await AcceptedAsync(f, "取消した記録・依頼した医師", InsertVoidAck, ("t", t), ("r", f.Voided), ("by", f.C.S.PhysicianStaff.StaffId), ("p", p1));
        await RejectedAsync(f, "取消していない記録", InsertVoidAck, [ForeignKey], ("t", t), ("r", f.Linked), ("by", f.C.S.PhysicianStaff.StaffId), ("p", p1));
        await RejectedAsync(f, "依頼した医師でない職員", InsertVoidAck, [ForeignKey], ("t", t), ("r", f.Voided), ("by", f.C.Physician2Staff.StaffId), ("p", p1));
        await RejectedAsync(f, "別の患者", InsertVoidAck, [ForeignKey], ("t", t), ("r", f.Voided), ("by", f.C.S.PhysicianStaff.StaffId), ("p", Guid.Parse(f.C.P2)));
    }

    private const string InsertCancellationAck = """
        INSERT INTO orders.nutrition_request_cancellation_ack (tenant_id, nutrition_request_id, patient_id, acked_by, ack_request_id)
        VALUES (@t, @r, @p, @by, gen_random_uuid())
        """;

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "M3-09")]
    public async Task NG1_a_cancellation_acknowledgement_is_only_for_a_request_cancelled_after_acceptance()
    {
        var f = await FixtureAsync();
        var t = f.C.S.Tenant.Id;
        var by = f.C.DietitianStaff.StaffId;
        var p2 = Guid.Parse(f.C.P2);
        await AcceptedAsync(f, "受け付けてから取消した依頼", InsertCancellationAck, ("t", t), ("r", f.AcceptedCancelled), ("p", p2), ("by", by));
        await RejectedAsync(f, "受け付けずに取消した依頼", InsertCancellationAck, [ForeignKey], ("t", t), ("r", f.UnacceptedCancelled), ("p", p2), ("by", by));
        await RejectedAsync(f, "受け付けて取消していない依頼", InsertCancellationAck, [ForeignKey], ("t", t), ("r", f.Request), ("p", Guid.Parse(f.C.P1)), ("by", by));
        await RejectedAsync(f, "別の患者", InsertCancellationAck, [ForeignKey], ("t", t), ("r", f.AcceptedCancelled), ("p", Guid.Parse(f.C.P1)), ("by", by));
    }

    // ---------- 新しい3つの表は追記だけ・医療機関で分ける ----------

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-027")]
    [InlineData("UPDATE records.nutrition_record_read SET read_at = read_at")]
    [InlineData("DELETE FROM records.nutrition_record_read")]
    [InlineData("TRUNCATE records.nutrition_record_read")]
    [InlineData("UPDATE records.nutrition_record_void_ack SET acked_at = acked_at")]
    [InlineData("DELETE FROM records.nutrition_record_void_ack")]
    [InlineData("TRUNCATE records.nutrition_record_void_ack")]
    [InlineData("UPDATE orders.nutrition_request_cancellation_ack SET acked_at = acked_at")]
    [InlineData("DELETE FROM orders.nutrition_request_cancellation_ack")]
    [InlineData("TRUNCATE orders.nutrition_request_cancellation_ack")]
    [InlineData("UPDATE records.clinical_record SET nutrition_request_id = nutrition_request_id")]
    [InlineData("UPDATE records.record_version SET guidance_minutes = guidance_minutes")]
    public async Task NG1_the_application_role_cannot_update_delete_or_truncate_the_new_append_only_rows(string sql)
    {
        var f = await FixtureAsync();
        // 行を1つずつ入れてから試す（空の表への UPDATE が0行で通らないように）
        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(f.C.S.Physician, f.Linked.ToString(), f.C.P1, f.LinkedVersion.ToString())).StatusCode);
        await using (var admin = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var seed = new NpgsqlCommand("""
                INSERT INTO records.nutrition_record_read (tenant_id, version_id, read_by, record_id, version_number, patient_id, read_request_id)
                SELECT v.tenant_id, v.id, @by, v.record_id, v.version_number, v.patient_id, gen_random_uuid() FROM records.record_version v WHERE v.record_id = @r;
                INSERT INTO records.nutrition_record_void_ack (tenant_id, record_id, acked_by, patient_id, ack_request_id)
                SELECT tenant_id, record_id, @by, patient_id, gen_random_uuid() FROM records.record_voiding WHERE record_id = @r;
                INSERT INTO orders.nutrition_request_cancellation_ack (tenant_id, nutrition_request_id, patient_id, acked_by, ack_request_id)
                SELECT tenant_id, nutrition_request_id, patient_id, @d, gen_random_uuid() FROM orders.nutrition_request_cancellation WHERE nutrition_request_id = @q;
                """, admin);
            seed.Parameters.AddWithValue("by", f.C.S.PhysicianStaff.StaffId);
            seed.Parameters.AddWithValue("r", f.Voided);
            seed.Parameters.AddWithValue("d", f.C.DietitianStaff.StaffId);
            seed.Parameters.AddWithValue("q", f.AcceptedCancelled);
            await seed.ExecuteNonQueryAsync(Ct);
        }

        await RejectedAsync(f, sql, sql, [Privilege]);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-011")]
    public async Task NG1_the_new_tables_force_row_level_security_and_another_clinic_sees_none_of_their_rows()
    {
        var f = await FixtureAsync();
        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(f.C.S.Physician, f.Linked.ToString(), f.C.P1, f.LinkedVersion.ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AckCancellationAsync(f.C.Dietitian, f.AcceptedCancelled.ToString(), f.C.P2)).StatusCode);
        var tables = new[] { "records.nutrition_record_read", "records.nutrition_record_void_ack", "orders.nutrition_request_cancellation_ack" };
        foreach (var table in tables)
        {
            Assert.Equal(true, await ScalarAdminAsync("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = @c::regclass", ("c", table)));
        }

        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        foreach (var table in tables)
        {
            await using var connection = new NpgsqlConnection(App);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
            {
                set.Parameters.AddWithValue("t", other.Tenant.Id.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            await using var count = new NpgsqlCommand($"SELECT count(*) FROM {table}", connection, tx);
            Assert.True(0L == Convert.ToInt64(await count.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture), $"{table} が別の医療機関に見えた");
            await tx.RollbackAsync(Ct);
        }
    }
}
