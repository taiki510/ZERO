using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #427（BL-1）の受入試験：対応表の4つの表と、送信の表に足す列の、DB での守り（設計メモ 4.1・4.2、M3B-03、lessons の #259・「DBの CHECK は OR の片方が NULL で素通りする」）。
/// 所有者の接続と実行用の接続（zero_app）を、医療機関を設定したトランザクションで使い、どの試験も行を残さない（取り消す）。
/// SQLSTATE は制約の順（NOT NULL・CHECK → 一意 → 外部キー）に合わせて選ぶ（CHECK 違反の行は外部キー・一意にも違反しないように作る）。
/// 設計メモが決めていなくて推測した点：列名は設計メモ 4.1 のとおり（<c>linked_at</c>・<c>linked_by</c> の型は timestamptz・uuid）。付け替えの行の replaces_link_id は同じ表の id を指す外部キー。
/// 実装の PR で Status=Pending を外す。
/// </summary>
public sealed class Issue427LinkDatabaseTests : Issue427Base
{
    private const string CheckViolation = "23514";
    private const string UniqueViolation = "23505";
    private const string ForeignKeyViolation = "23503";
    private const string PrivilegeMissing = "42501";

    private static readonly string[] NewColumns = ["visit_time", "physician_code", "physician_link_id", "department_link_id", "department_id", "owner"];

    private static readonly string[] AllLinkTables = ["physician_link", "physician_link_current", "department_link", "department_link_current"];

    private static async Task<T> InTransactionAsync<T>(string connectionString, Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body)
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
            return await body(connection, tx);
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    private Task<T> AsOwnerAsync<T>(Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body) => InTransactionAsync(Root.Database.OwnerConnectionString, tenant, body);

    private Task<T> AsAppAsync<T>(Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body) => InTransactionAsync(Root.Database.ConnectionString, tenant, body);

    /// <summary>SQL を流し、成功なら null、失敗なら SQLSTATE を返す。</summary>
    private static async Task<string?> SqlStateOfAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var savepoint = new NpgsqlCommand("SAVEPOINT qa427", connection, tx);
        await savepoint.ExecuteNonQueryAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            await using var rollback = new NpgsqlCommand("ROLLBACK TO SAVEPOINT qa427", connection, tx);
            await rollback.ExecuteNonQueryAsync(Ct);
            return ex.SqlState;
        }
    }

    private static async Task<long> CountVisibleAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string table)
    {
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM billing_link.{table}", connection, tx);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task<(Setup S, Visit V)> LinkedSubmittedAsync()
    {
        var s = await SetUpReceptionAsync();
        var (admin, _) = await AdminAsync(s);
        await LinkAllAsync(s, admin);
        var v = await FinalizedVisitAsync(s, 1, "ZQ7731X", s.Diabetes);
        await SubmitOkAsync(s.Clerk, v);
        return (s, v);
    }

    // ---------- 表の性格（4.1。lessons #259） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_the_link_tables_have_forced_row_security_and_the_app_role_has_only_the_privileges_of_its_kind()
    {
        _ = await SetUpReceptionAsync();
        foreach (var table in AllLinkTables)
        {
            var flags = await AdminValueAsync<string>("SELECT relrowsecurity::text || '/' || relforcerowsecurity::text FROM pg_class WHERE oid = to_regclass(@t)", ("t", $"billing_link.{table}"));
            Assert.True("true/true" == flags, $"{table}：行単位のセキュリティ（FORCE）が効いていない（{flags}）");
            Assert.True(await AdminValueAsync<bool>("SELECT has_table_privilege('zero_app', @t, 'SELECT')", ("t", $"billing_link.{table}")), $"{table} の SELECT");
            Assert.True(await AdminValueAsync<bool>("SELECT has_table_privilege('zero_app', @t, 'INSERT')", ("t", $"billing_link.{table}")), $"{table} の INSERT");
            Assert.False(await AdminValueAsync<bool>("SELECT has_table_privilege('zero_app', @t, 'DELETE')", ("t", $"billing_link.{table}")), $"{table} の DELETE があってはならない");
            Assert.False(await AdminValueAsync<bool>("SELECT has_table_privilege('zero_app', @t, 'TRUNCATE')", ("t", $"billing_link.{table}")), $"{table} の TRUNCATE があってはならない");
        }

        // 追記だけの表は UPDATE を持たず、いまの対応の表だけが UPDATE を持つ（付け替え）
        Assert.False(await AdminValueAsync<bool>("SELECT has_table_privilege('zero_app', 'billing_link.physician_link', 'UPDATE')"));
        Assert.False(await AdminValueAsync<bool>("SELECT has_table_privilege('zero_app', 'billing_link.department_link', 'UPDATE')"));
        Assert.True(await AdminValueAsync<bool>("SELECT has_table_privilege('zero_app', 'billing_link.physician_link_current', 'UPDATE')"));
        Assert.True(await AdminValueAsync<bool>("SELECT has_table_privilege('zero_app', 'billing_link.department_link_current', 'UPDATE')"));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_the_app_role_cannot_update_or_delete_the_append_only_link_rows_and_cannot_rewrite_the_owner_columns_of_the_current_rows()
    {
        var (s, _) = await LinkedSubmittedAsync();

        var cases = new (string Name, string Sql, Func<string?, bool> Ok)[]
        {
            ("追記の表の UPDATE（医師）", "UPDATE billing_link.physician_link SET receipt_physician_code = 'D9999'", st => st == PrivilegeMissing),
            ("追記の表の DELETE（医師）", "DELETE FROM billing_link.physician_link", st => st == PrivilegeMissing),
            ("追記の表の UPDATE（診療科）", "UPDATE billing_link.department_link SET receipt_department_code = '99'", st => st == PrivilegeMissing),
            ("追記の表の DELETE（診療科）", "DELETE FROM billing_link.department_link", st => st == PrivilegeMissing),
            ("いまの対応の DELETE（医師）", "DELETE FROM billing_link.physician_link_current", st => st == PrivilegeMissing),
            ("いまの対応の DELETE（診療科）", "DELETE FROM billing_link.department_link_current", st => st == PrivilegeMissing),
            ("いまの対応の staff_id の書き換え", "UPDATE billing_link.physician_link_current SET staff_id = gen_random_uuid()", st => st is not null),
            ("いまの対応の tenant_id の書き換え", "UPDATE billing_link.physician_link_current SET tenant_id = gen_random_uuid()", st => st is not null),
            ("いまの対応の department_id の書き換え", "UPDATE billing_link.department_link_current SET department_id = gen_random_uuid()", st => st is not null),
            ("いまの対応の tenant_id の書き換え（診療科）", "UPDATE billing_link.department_link_current SET tenant_id = gen_random_uuid()", st => st is not null),
        };

        foreach (var c in cases)
        {
            var state = await AsAppAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx, c.Sql));
            Assert.True(c.Ok(state), $"{c.Name}：実際 {state ?? "成功"}");
        }
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_a_clinic_sees_only_its_own_link_rows_through_the_app_role()
    {
        var (a, _) = await LinkedSubmittedAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        foreach (var table in AllLinkTables)
        {
            Assert.True(await AsAppAsync(a.Tenant.Id, (c, t) => CountVisibleAsync(c, t, table)) >= 1, $"{table}：自分の行が見えない");
            Assert.Equal(0, await AsAppAsync(b.Tenant.Id, (c, t) => CountVisibleAsync(c, t, table)));
        }

        // 別の医療機関の設定のまま、自分の医療機関でない tenant_id の行は入れられない
        var state = await AsAppAsync(b.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx,
            "INSERT INTO billing_link.department_link (id, tenant_id, department_id, receipt_department_code, linked_at, linked_by) VALUES (gen_random_uuid(), @a, gen_random_uuid(), '55', now(), gen_random_uuid())",
            ("a", a.Tenant.Id)));
        Assert.NotNull(state);
    }

    // ---------- 追記の表の列の制約（4.1） ----------

    private const string InsertPhysicianLink =
        $"INSERT INTO billing_link.physician_link (id, tenant_id, staff_id, receipt_physician_code, linked_at, linked_by, replaces_link_id, reason) VALUES (gen_random_uuid(), @t, {StaffOfReplaced}, @c, now(), gen_random_uuid(), @r, @why)";

    // 付け替えは同じ職員（診療科）の前の行だけを指す（#433 の移行 MappingReplacesSameOwner。tenant-export.md 14.7）。付け替えの場合は前の行の職員（診療科）で入れ、
    // 別の職員の行を指す場合は下の InsertPhysicianLinkOfOtherStaff で確かめる。
    private const string StaffOfReplaced = "coalesce((SELECT staff_id FROM billing_link.physician_link WHERE tenant_id = @t AND id = @r), gen_random_uuid())";

    private const string DepartmentOfReplaced = "coalesce((SELECT department_id FROM billing_link.department_link WHERE tenant_id = @t AND id = @r), gen_random_uuid())";

    private const string InsertPhysicianLinkOfOtherStaff =
        "INSERT INTO billing_link.physician_link (id, tenant_id, staff_id, receipt_physician_code, linked_at, linked_by, replaces_link_id, reason) VALUES (gen_random_uuid(), @t, gen_random_uuid(), @c, now(), gen_random_uuid(), @r, @why)";

    private const string InsertDepartmentLinkOfOtherDepartment =
        "INSERT INTO billing_link.department_link (id, tenant_id, department_id, receipt_department_code, linked_at, linked_by, replaces_link_id, reason) VALUES (gen_random_uuid(), @t, gen_random_uuid(), @c, now(), gen_random_uuid(), @r, @why)";

    private const string InsertDepartmentLink =
        $"INSERT INTO billing_link.department_link (id, tenant_id, department_id, receipt_department_code, linked_at, linked_by, replaces_link_id, reason) VALUES (gen_random_uuid(), @t, {DepartmentOfReplaced}, @c, now(), gen_random_uuid(), @r, @why)";

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_the_link_record_tables_refuse_a_bad_code_and_a_replacement_without_a_reason_and_a_reason_without_a_replacement()
    {
        var (s, _) = await LinkedSubmittedAsync();
        var existingPhysician = await AdminValueAsync<Guid>("SELECT id FROM billing_link.physician_link WHERE tenant_id = @t", ("t", s.Tenant.Id));
        var existingDepartment = await AdminValueAsync<Guid>("SELECT id FROM billing_link.department_link WHERE tenant_id = @t AND receipt_department_code = '01'", ("t", s.Tenant.Id));

        var cases = new (string Name, string Sql, string Code, Guid? Replaces, string? Reason, string? Expected)[]
        {
            ("医師：基準（最初の対応づけ）は入る", InsertPhysicianLink, "D7001", null, null, null),
            ("医師：付け替えは、前の行と理由があれば入る", InsertPhysicianLink, "D7002", existingPhysician, "架空の理由", null),
            ("医師：符号が空", InsertPhysicianLink, "", null, null, CheckViolation),
            ("医師：符号に空白", InsertPhysicianLink, "D 7001", null, null, CheckViolation),
            ("医師：符号の末尾が改行", InsertPhysicianLink, "D7001\n", null, null, CheckViolation),
            ("医師：符号が21文字", InsertPhysicianLink, "ABCDEFGHIJKLMNOPQRSTU", null, null, CheckViolation),
            ("医師：付け替えなのに理由がない", InsertPhysicianLink, "D7003", existingPhysician, null, CheckViolation),
            ("医師：最初の対応づけなのに理由がある", InsertPhysicianLink, "D7004", null, "架空の理由", CheckViolation),
            ("医師：付け替えの前の行が存在しない", InsertPhysicianLink, "D7005", Guid.NewGuid(), "架空の理由", ForeignKeyViolation),
            ("医師：付け替えの前の行が別の職員の行", InsertPhysicianLinkOfOtherStaff, "D7006", existingPhysician, "架空の理由", ForeignKeyViolation),
            ("診療科：基準は入る", InsertDepartmentLink, "71", null, null, null),
            ("診療科：符号が11文字", InsertDepartmentLink, "ABCDEFGHIJK", null, null, CheckViolation),
            ("診療科：符号の末尾が改行", InsertDepartmentLink, "71\n", null, null, CheckViolation),
            ("診療科：符号が空", InsertDepartmentLink, "", null, null, CheckViolation),
            ("診療科：付け替えなのに理由がない", InsertDepartmentLink, "72", existingDepartment, null, CheckViolation),
            ("診療科：最初の対応づけなのに理由がある", InsertDepartmentLink, "73", null, "架空の理由", CheckViolation),
            ("診療科：付け替えは、前の行と理由があれば入る", InsertDepartmentLink, "74", existingDepartment, "架空の理由", null),
            ("診療科：付け替えの前の行が別の診療科の行", InsertDepartmentLinkOfOtherDepartment, "75", existingDepartment, "架空の理由", ForeignKeyViolation),
        };

        foreach (var c in cases)
        {
            var state = await AsOwnerAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx, c.Sql, ("t", s.Tenant.Id), ("c", c.Code), ("r", c.Replaces), ("why", c.Reason)));
            Assert.True(c.Expected == state, $"{c.Name}：期待 {c.Expected ?? "成功"}、実際 {state ?? "成功"}");
        }
    }

    // ---------- いまの対応の表：両向きの一意制約と4列の外部キー（4.1） ----------

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task HZ106_the_current_tables_allow_one_code_per_person_and_one_person_per_code_and_must_point_at_a_record_of_the_same_person_and_code()
    {
        var (s, _) = await LinkedSubmittedAsync();
        const string InsertPhysicianCurrent = """
            INSERT INTO billing_link.physician_link_current (tenant_id, staff_id, link_id, receipt_physician_code)
            SELECT tenant_id, {STAFF}, id, {CODE} FROM billing_link.physician_link WHERE tenant_id = @t
            """;
        const string InsertDepartmentCurrent = """
            INSERT INTO billing_link.department_link_current (tenant_id, department_id, link_id, receipt_department_code)
            SELECT tenant_id, {DEPT}, id, {CODE} FROM billing_link.department_link WHERE tenant_id = @t AND receipt_department_code = '07'
            """;

        var cases = new (string Name, string Sql, string? Expected)[]
        {
            ("医師：同じ職員に2行目（主キー）", InsertPhysicianCurrent.Replace("{STAFF}", "staff_id", StringComparison.Ordinal).Replace("{CODE}", "receipt_physician_code", StringComparison.Ordinal), UniqueViolation),
            ("医師：別の職員に同じ医師コード（1つの医師コードに1人）", InsertPhysicianCurrent.Replace("{STAFF}", "gen_random_uuid()", StringComparison.Ordinal).Replace("{CODE}", "receipt_physician_code", StringComparison.Ordinal), UniqueViolation),
            ("医師：記録の職員と違う職員を指す（4列の外部キー）", InsertPhysicianCurrent.Replace("{STAFF}", "gen_random_uuid()", StringComparison.Ordinal).Replace("{CODE}", "'D8001'", StringComparison.Ordinal), ForeignKeyViolation),
            ("医師：記録の符号と違う符号（4列の外部キー）", InsertPhysicianCurrent.Replace("{STAFF}", "gen_random_uuid()", StringComparison.Ordinal).Replace("{CODE}", "'D8002'", StringComparison.Ordinal), ForeignKeyViolation),
            ("診療科：同じ診療科に2行目", InsertDepartmentCurrent.Replace("{DEPT}", "department_id", StringComparison.Ordinal).Replace("{CODE}", "receipt_department_code", StringComparison.Ordinal), UniqueViolation),
            ("診療科：別の診療科に同じ診療科コード（1つの符号に1科）", InsertDepartmentCurrent.Replace("{DEPT}", "gen_random_uuid()", StringComparison.Ordinal).Replace("{CODE}", "receipt_department_code", StringComparison.Ordinal), UniqueViolation),
            ("診療科：記録の診療科と違う診療科を指す", InsertDepartmentCurrent.Replace("{DEPT}", "gen_random_uuid()", StringComparison.Ordinal).Replace("{CODE}", "'88'", StringComparison.Ordinal), ForeignKeyViolation),
        };

        foreach (var c in cases)
        {
            var state = await AsOwnerAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx, c.Sql, ("t", s.Tenant.Id)));
            Assert.True(c.Expected == state, $"{c.Name}：期待 {c.Expected ?? "成功"}、実際 {state ?? "成功"}");
        }
    }

    // ---------- M3B-03：送信の行の必須（4.2）。NULL で素通りしない ----------

    private const string CopyNewSubmission = """
        INSERT INTO billing_link.submission
          (id, tenant_id, encounter_id, patient_id, kind, generation, idempotency_key, requested_by, patient_link_id,
           external_patient_number, service_date, department_code, attending_physician, physician_code, visit_kind, finalized_record_count,
           visit_time, physician_link_id, department_link_id, department_id, owner)
        SELECT gen_random_uuid(), tenant_id, encounter_id, patient_id, kind, generation + 1, gen_random_uuid(), requested_by, patient_link_id,
               external_patient_number, service_date, department_code, attending_physician, {PHYSICIAN_CODE}, visit_kind, finalized_record_count,
               {VISIT_TIME}, {PHYSICIAN_LINK}, {DEPARTMENT_LINK}, {DEPARTMENT_ID}, {OWNER}
        FROM billing_link.submission WHERE tenant_id = @t AND kind = 'visit_registration'
        """;

    private static string CopyNew(string physicianCode = "physician_code", string visitTime = "visit_time", string physicianLink = "physician_link_id",
        string departmentLink = "department_link_id", string departmentId = "department_id", string owner = "owner") =>
        CopyNewSubmission.Replace("{PHYSICIAN_CODE}", physicianCode, StringComparison.Ordinal).Replace("{VISIT_TIME}", visitTime, StringComparison.Ordinal)
            .Replace("{PHYSICIAN_LINK}", physicianLink, StringComparison.Ordinal).Replace("{DEPARTMENT_LINK}", departmentLink, StringComparison.Ordinal)
            .Replace("{DEPARTMENT_ID}", departmentId, StringComparison.Ordinal).Replace("{OWNER}", owner, StringComparison.Ordinal);

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B03_a_new_visit_registration_row_missing_the_accept_time_the_physician_code_or_a_link_id_is_refused_and_so_is_a_null_owner()
    {
        var (s, _) = await LinkedSubmittedAsync();

        var cases = new (string Name, string Sql, string? Expected)[]
        {
            ("基準：全部そろった新しい行（2世代目の複写）は入る", CopyNew(), null),
            ("受付時刻が NULL", CopyNew(visitTime: "NULL"), CheckViolation),
            ("医師コードが NULL", CopyNew(physicianCode: "NULL"), CheckViolation),
            ("医師の対応の記録の ID が NULL", CopyNew(physicianLink: "NULL"), CheckViolation),
            ("診療科の対応の記録の ID が NULL", CopyNew(departmentLink: "NULL"), CheckViolation),
            ("診療科の ID が NULL", CopyNew(departmentId: "NULL"), CheckViolation),
            ("持ち主が NULL（owner = 'zero' と書くと素通りする書き方の穴）", CopyNew(owner: "NULL"), CheckViolation),
            ("持ち主が receipt_system（来院の送信は zero だけ）", CopyNew(owner: "'receipt_system'"), CheckViolation),
            ("持ち主が知らない値", CopyNew(owner: "'bogus'"), CheckViolation),
            ("全部 NULL（M2.5 の形の新しい行）", CopyNew(physicianCode: "NULL", visitTime: "NULL", physicianLink: "NULL", departmentLink: "NULL", departmentId: "NULL", owner: "NULL"), CheckViolation),
            ("医師コードが形に合わない（空白）", CopyNew(physicianCode: "'D 001'"), CheckViolation),
            ("医師コードの末尾が改行", CopyNew(physicianCode: "E'D0001\\n'"), CheckViolation),
            ("医師コードが21文字", CopyNew(physicianCode: "'ABCDEFGHIJKLMNOPQRSTU'"), CheckViolation),
            ("医師の対応の記録が存在しない ID（4列の外部キー）", CopyNew(physicianLink: "gen_random_uuid()"), ForeignKeyViolation),
            ("診療科の対応の記録が存在しない ID（4列の外部キー）", CopyNew(departmentLink: "gen_random_uuid()"), ForeignKeyViolation),
            ("医師コードが対応の記録と違う（形は合う。4列の外部キー）", CopyNew(physicianCode: "'D5555'"), ForeignKeyViolation),
            ("診療科の ID が対応の記録と違う（4列の外部キー）", CopyNew(departmentId: "gen_random_uuid()"), ForeignKeyViolation),
        };

        foreach (var c in cases)
        {
            var state = await AsOwnerAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx, c.Sql, ("t", s.Tenant.Id)));
            Assert.True(c.Expected == state, $"{c.Name}：期待 {c.Expected ?? "成功"}、実際 {state ?? "成功"}");
        }
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B03_the_required_columns_check_is_not_valid_so_old_rows_stay_and_the_old_physician_code_must_be_null_check_is_gone()
    {
        var (s, _) = await LinkedSubmittedAsync();

        // 新しい来院の送信の必須を縛る CHECK は NOT VALID（既存の M2.5 の行を検証しない）で、1つだけある
        var notValid = await AdminValueAsync<long>("SELECT count(*) FROM pg_constraint WHERE conrelid = 'billing_link.submission'::regclass AND contype = 'c' AND NOT convalidated");
        Assert.Equal(1, notValid);
        var definition = await AdminValueAsync<string>("SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'billing_link.submission'::regclass AND contype = 'c' AND NOT convalidated");
        Assert.Contains("visit_time IS NOT NULL", definition, StringComparison.Ordinal);
        // owner = 'zero' と書かない（NULL で素通りする）。PostgreSQL は IS NOT DISTINCT FROM を
        // NOT (… IS DISTINCT FROM …) に書き直して保存するので、どちらの形でも NULL 安全な比較として認める
        Assert.True(
            definition.Contains("IS NOT DISTINCT FROM", StringComparison.Ordinal)
            || System.Text.RegularExpressions.Regex.IsMatch(definition, @"NOT \(\(?owner\)?(::\w+)? IS DISTINCT FROM", System.Text.RegularExpressions.RegexOptions.CultureInvariant),
            $"owner の比較が NULL 安全でない：{definition}");
        Assert.DoesNotMatch(@"owner\)?(::\w+)? = ", definition); // 素の等号の比較は無い

        // 古い「physician_code IS NULL」の CHECK は置き換わっている（医師コードのある行が入る。基準の複写が成功する）
        var state = await AsOwnerAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx, CopyNew(), ("t", s.Tenant.Id)));
        Assert.Null(state);

        // M2.5 の形の行は、種類が来院の送信でなければ（kind <> 'visit_registration'）残せる形で、来院の送信の新しい行は縛られる
        var legacyShape = await AsOwnerAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx,
            CopyNew(physicianCode: "NULL", visitTime: "NULL", physicianLink: "NULL", departmentLink: "NULL", departmentId: "NULL", owner: "NULL"), ("t", s.Tenant.Id)));
        Assert.Equal(CheckViolation, legacyShape);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task M3B03_a_submission_made_through_the_api_has_every_new_column_filled_and_the_app_role_cannot_leave_them_out()
    {
        var (s, v) = await LinkedSubmittedAsync();

        var row = await SubmissionRowAsync(v.EncounterId);

        Assert.All(NewColumns, name => Assert.NotNull(row[name]));
        // 実行用の接続（zero_app）でも、必須の列を外した新しい行は入らない
        var state = await AsAppAsync(s.Tenant.Id, (conn, tx) => SqlStateOfAsync(conn, tx, CopyNew(visitTime: "NULL"), ("t", s.Tenant.Id)));
        Assert.NotNull(state);
    }
}
