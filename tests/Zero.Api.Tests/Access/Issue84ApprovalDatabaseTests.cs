using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 承認者のない変更・承認していない申請を指す変更を、DB が拒むこと（#84 の実装B。docs/specs/staff-administration.md 5.3〜5.6、SA-11・SA-16・SA-18、NFR-009 の2）。
/// 実装前の受入テスト。アプリの誤りだけでは、承認を飛ばした記録が残らないことを、DB への直接の書き込みで確かめる。
/// どの表も、まず正しい行が通ることを対照にして、1つずつ崩し、拒まれた理由（SQLSTATE）まで見る。書いた行はすべて取り消す。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
public sealed class Issue84ApprovalDatabaseTests : Issue84ApprovalTestBase
{
    private const string Check = PostgresErrorCodes.CheckViolation;
    private const string ForeignKey = PostgresErrorCodes.ForeignKeyViolation;
    private const string Unique = PostgresErrorCodes.UniqueViolation;
    private const string RequestTable = "access.staff_change_request";
    private const string DecisionTable = "access.staff_change_decision";
    private const string RoleTable = "access.staff_role_change";
    private const string UsageTable = "access.user_usage_change";
    private const string PolicyTable = "access.approval_policy_change";

    /// <summary>種類によって、あるかないかが決まる列（5.3 の表）。</summary>
    private static readonly string[] KindColumns =
        ["staff_id", "base_roles", "base_roles_revision", "base_usage_revision", "requested_roles", "setting_key", "base_setting_revision", "base_setting_value", "requested_setting_value", "base_policy_revision"];

    /// <summary>1行の列と、SQL の値。</summary>
    private sealed class Row(string table, params (string Column, string Value)[] values)
    {
        private readonly Dictionary<string, string> _values = values.ToDictionary(v => v.Column, v => v.Value, StringComparer.Ordinal);

        public Row With(params (string Column, string Value)[] changes)
        {
            var copy = new Row(table, [.. _values.Select(p => (p.Key, p.Value))]);
            foreach (var (column, value) in changes) copy._values[column] = value;
            return copy;
        }

        public string Sql => $"INSERT INTO {table} ({string.Join(", ", _values.Keys)}) VALUES ({string.Join(", ", _values.Values)});";
    }

    private sealed record People(Admins W, TestStaff Nurse, Guid A, Guid B, Guid C, Guid NurseUser);

    private async Task<People> PeopleAsync()
    {
        var w = await TwoAdminsAsync();
        var c = await CreateStaffAsync(w.Tenant, "test-admin-03", "架空 管理三", Role.Admin);
        var nurse = await NurseAsync(w.Tenant);
        return new People(w, nurse, await UserIdOf(w.AStaff), await UserIdOf(w.BStaff), await UserIdOf(c), await UserIdOf(nurse));
    }

    private static string Q(Guid id) => $"'{id}'";

    private static Row Request(People p, Guid id, string kind)
    {
        var row = new Row(RequestTable,
        [
            ("id", Q(id)), ("tenant_id", Q(p.W.Tenant.Id)), ("kind", $"'{kind}'"), .. KindColumns.Select(c => (c, "NULL")), ("reason", "'試験'"),
            ("requester_usage_revision", "0"), ("requester_roles_revision", "0"), ("requester_credential_revision", "0"),
            ("requested_by", Q(p.A)), ("requested_at", "now()"), ("expires_at", "now() + interval '7 days'"),
        ]);
        return row.With([.. RequiredBy(kind).Select(c => (c, Filled(c, p)))]);
    }

    private static string[] RequiredBy(string kind) => kind switch
    {
        "roles" => ["staff_id", "base_roles", "base_roles_revision", "requested_roles"],
        "disable" or "reactivate" => ["staff_id", "base_roles", "base_roles_revision", "base_usage_revision"],
        "self_approval" => ["base_policy_revision"],
        _ => ["setting_key", "base_setting_revision", "requested_setting_value"],
    };

    private static string Filled(string column, People p) => column switch
    {
        "staff_id" => Q(p.Nurse.StaffId),
        "base_roles" => "ARRAY['nurse']",
        "requested_roles" => "ARRAY['clerk']",
        "setting_key" => "'staff.patient_registration_roles'",
        "base_setting_value" or "requested_setting_value" => "'[\"nurse\"]'::jsonb",
        _ => "0",
    };

    private static Row Decision(People p, Guid request, string outcome, Guid decidedBy, string? approvalKind) => new(DecisionTable,
        ("tenant_id", Q(p.W.Tenant.Id)), ("change_request_id", Q(request)), ("outcome", $"'{outcome}'"), ("requested_by", Q(p.A)), ("decided_by", Q(decidedBy)), ("decided_at", "now()"),
        ("approval_kind", approvalKind is null ? "NULL" : $"'{approvalKind}'"), ("reason", outcome == "rejected" ? "'試験'" : "NULL"));

    /// <summary>承認された変更の履歴の行（職種・利用状態・兼務）。どれも、A が申請し、<paramref name="approver"/> が承認した形。</summary>
    private static Row History(People p, string table, Guid? request, Guid? approver, string approvalKind)
    {
        (string, string)[] common =
        [
            ("tenant_id", Q(p.W.Tenant.Id)), ("changed_by", Q(p.A)), ("change_request_id", request is { } r ? Q(r) : "NULL"), ("approved_by", approver is { } a ? Q(a) : "NULL"),
            ("approval_kind", $"'{approvalKind}'"), ("reason", "'試験'"), ("changed_at", "now()"),
        ];
        return table switch
        {
            RoleTable => new Row(table, [.. common, ("staff_id", Q(p.Nurse.StaffId)), ("roles_before", "ARRAY['nurse']"), ("roles_after", "ARRAY['clerk']")]),
            UsageTable => new Row(table, [.. common, ("id", "gen_random_uuid()"), ("user_id", Q(p.NurseUser)), ("revision", "1"), ("status_before", "'active'"), ("status_after", "'disabled'"), ("actor_kind", "'user'")]),
            _ => new Row(table, [.. common, ("id", "gen_random_uuid()"), ("self_approval_before", "false"), ("self_approval_after", "true"), ("revision", "1"), ("actor_kind", "'user'")]),
        };
    }

    private static string KindOf(string table) => table switch { RoleTable => "roles", UsageTable => "disable", _ => "self_approval" };

    /// <summary>行を順に入れてみて、拒まれた理由を返す。全部通ったら null。どちらでも取り消す。最後の行より前で拒まれたら、準備の誤りとして落とす。</summary>
    private async Task<string?> TryAsync(params Row[] rows)
    {
        await using var connection = await StaffUsage.OpenAdminAsync(Root);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        for (var i = 0; i < rows.Length; i++)
        {
            try
            {
                await IsolationDb.ExecAsync(connection, rows[i].Sql, transaction);
                if (i == rows.Length - 1) await IsolationDb.ExecAsync(connection, "SET CONSTRAINTS ALL IMMEDIATE", transaction);
            }
            catch (PostgresException exception)
            {
                Assert.True(i == rows.Length - 1, $"準備の {i + 1} 行目が拒まれた：{exception.SqlState} {exception.ConstraintName}");
                return exception.SqlState;
            }
        }

        return null;
    }

    private async Task ExpectAsync(string? sqlState, string because, params Row[] rows)
    {
        var actual = await TryAsync(rows);
        Assert.True(sqlState == actual, $"{because}：{sqlState ?? "通る"} のはずが {actual ?? "通った"}");
    }

    // ---- 申請の行 ----

    [Fact]
    [Trait("Req", "SA-11")]
    [Trait("Req", "NFR-009-2")]
    public async Task SA11_a_request_row_has_exactly_the_columns_of_its_kind()
    {
        var p = await PeopleAsync();
        foreach (var kind in new[] { "roles", "disable", "reactivate", "self_approval", "permission_setting" })
        {
            var good = Request(p, Guid.NewGuid(), kind);
            await ExpectAsync(null, $"{kind} の正しい行", good);
            foreach (var column in KindColumns)
            {
                if (RequiredBy(kind).Contains(column)) await ExpectAsync(Check, $"{kind} で {column} がない", good.With((column, "NULL")));
                else await ExpectAsync(kind == "permission_setting" && column == "base_setting_value" ? null : Check, $"{kind} なのに {column} がある", good.With((column, Filled(column, p))));
            }
        }

        var roles = Request(p, Guid.NewGuid(), "roles");
        await ExpectAsync(Check, "知らない種類", roles.With(("kind", "'grant'")));
        await ExpectAsync(Check, "求めた職種が空", roles.With(("requested_roles", "ARRAY[]::text[]")));
        await ExpectAsync(Check, "前後が同じ", roles.With(("requested_roles", "ARRAY['nurse']")));
        await ExpectAsync(Check, "並びだけ違う同じ職種", roles.With(("base_roles", "ARRAY['nurse','clerk']"), ("requested_roles", "ARRAY['clerk','nurse']")));
        await ExpectAsync(Check, "空の理由", roles.With(("reason", "'  '")));
        await ExpectAsync(Check, "長すぎる理由", roles.With(("reason", "repeat('あ', 501)")));
        await ExpectAsync(null, "500文字の理由", roles.With(("reason", "repeat('あ', 500)")));
        await ExpectAsync(Check, "期限が申請より後でない", roles.With(("expires_at", "now()")));
        foreach (var revision in new[] { "requester_usage_revision", "requester_roles_revision", "requester_credential_revision" })
        {
            await ExpectAsync(Check, $"負の {revision}", roles.With((revision, "-1")));
            await ExpectAsync(PostgresErrorCodes.NotNullViolation, $"{revision} がない", roles.With((revision, "NULL")));
        }
    }

    // ---- 決定の行 ----

    [Fact]
    [Trait("Req", "SA-11")]
    [Trait("Req", "SA-15")]
    [Trait("Req", "NFR-009-2")]
    public async Task SA11_SA15_a_decision_row_must_match_its_outcome_and_a_request_has_only_one()
    {
        var p = await PeopleAsync();
        var id = Guid.NewGuid();
        var request = Request(p, id, "roles");
        await ExpectAsync(null, "別の管理者の承認", request, Decision(p, id, "approved", p.B, "other_admin"));
        await ExpectAsync(null, "自分の承認（兼務）", request, Decision(p, id, "approved", p.A, "self"));
        await ExpectAsync(null, "却下", request, Decision(p, id, "rejected", p.B, null));
        await ExpectAsync(null, "取り下げ", request, Decision(p, id, "withdrawn", p.A, null));

        await ExpectAsync(Check, "承認の種類のない承認", request, Decision(p, id, "approved", p.B, null));
        await ExpectAsync(Check, "申請者を「別の管理者」とした承認", request, Decision(p, id, "approved", p.A, "other_admin"));
        await ExpectAsync(Check, "別の人を「自分」とした承認", request, Decision(p, id, "approved", p.B, "self"));
        await ExpectAsync(Check, "知らない承認の種類", request, Decision(p, id, "approved", p.B, "operator"));
        await ExpectAsync(Check, "承認の種類のある却下", request, Decision(p, id, "rejected", p.B, "other_admin"));
        await ExpectAsync(Check, "理由のない却下", request, Decision(p, id, "rejected", p.B, null).With(("reason", "NULL")));
        await ExpectAsync(Check, "空の理由の却下", request, Decision(p, id, "rejected", p.B, null).With(("reason", "' '")));
        await ExpectAsync(Check, "理由のある承認", request, Decision(p, id, "approved", p.B, "other_admin").With(("reason", "'試験'")));
        await ExpectAsync(Check, "申請者でない人の取り下げ", request, Decision(p, id, "withdrawn", p.B, null));
        await ExpectAsync(Check, "知らない結果", request, Decision(p, id, "expired", p.B, null));
        await ExpectAsync(ForeignKey, "申請と違う申請者", request, Decision(p, id, "approved", p.B, "other_admin").With(("requested_by", Q(p.C))));
        await ExpectAsync(ForeignKey, "ない申請への決定", Decision(p, id, "approved", p.B, "other_admin"));
        await ExpectAsync(Unique, "2つ目の決定", request, Decision(p, id, "rejected", p.B, null), Decision(p, id, "approved", p.C, "other_admin"));
    }

    // ---- 履歴の行は、実際の承認を指す（職種・利用状態・兼務の3つの表） ----

    [Theory]
    [InlineData(RoleTable)]
    [InlineData(UsageTable)]
    [InlineData(PolicyTable)]
    [Trait("Req", "SA-11")]
    [Trait("Req", "SA-18")]
    [Trait("Req", "NFR-009-2")]
    public async Task SA11_the_database_refuses_an_applied_change_that_no_other_admin_really_approved(string table)
    {
        var p = await PeopleAsync();
        var id = Guid.NewGuid();
        var request = Request(p, id, KindOf(table));
        var approved = Decision(p, id, "approved", p.B, "other_admin");
        var good = History(p, table, id, p.B, "other_admin");
        await ExpectAsync(null, "正しい行", request, approved, good);

        await ExpectAsync(ForeignKey, "決定のない申請を指す", request, good);
        await ExpectAsync(ForeignKey, "却下された申請を指す", request, Decision(p, id, "rejected", p.B, null), good);
        await ExpectAsync(ForeignKey, "決めた人と違う承認者", request, approved, good.With(("approved_by", Q(p.C))));
        await ExpectAsync(ForeignKey, "申請した人と違う申請者", request, approved, good.With(("changed_by", Q(p.C))));
        await ExpectAsync(ForeignKey, "ない申請を指す", request, approved, good.With(("change_request_id", Q(Guid.NewGuid()))));

        await ExpectAsync(Check, "承認者がない", request, approved, good.With(("approved_by", "NULL")));
        await ExpectAsync(Check, "申請がない", request, approved, good.With(("change_request_id", "NULL")));
        await ExpectAsync(Check, "どちらもない", request, approved, good.With(("change_request_id", "NULL"), ("approved_by", "NULL")));
        await ExpectAsync(Check, "申請者と承認者が同じ「別の管理者」", request, approved, good.With(("approved_by", Q(p.A))));
        await ExpectAsync(Check, "知らない承認の種類", request, approved, good.With(("approval_kind", "'unknown'")));
        await ExpectAsync(PostgresErrorCodes.NotNullViolation, "承認の種類がない", request, approved, good.With(("approval_kind", "NULL")));
    }

    [Theory]
    [InlineData(RoleTable)]
    [InlineData(UsageTable)]
    [Trait("Req", "SA-11")]
    [Trait("Req", "SA-12")]
    public async Task SA11_a_self_approved_change_must_be_a_self_approved_request_of_the_same_person(string table)
    {
        var p = await PeopleAsync();
        var id = Guid.NewGuid();
        var request = Request(p, id, KindOf(table));
        var self = Decision(p, id, "approved", p.A, "self");
        await ExpectAsync(null, "自分の承認（兼務）", request, self, History(p, table, id, p.A, "self"));
        await ExpectAsync(Check, "別の人なのに「自分」", request, self, History(p, table, id, p.B, "self"));
        await ExpectAsync(Check, "承認者のない「自分」", request, self, History(p, table, id, null, "self"));
        await ExpectAsync(ForeignKey, "自分の承認の申請を「別の管理者」と書く", request, self, History(p, table, id, p.B, "other_admin"));
        await ExpectAsync(ForeignKey, "別の管理者の承認の申請を「自分」と書く", request, Decision(p, id, "approved", p.B, "other_admin"), History(p, table, id, p.A, "self"));
        await ExpectAsync(ForeignKey, "取り下げた申請を「自分」で承認したと書く", request, Decision(p, id, "withdrawn", p.A, null), History(p, table, id, p.A, "self"));
    }

    [Fact]
    [Trait("Req", "SA-11")]
    [Trait("Req", "SA-15")]
    public async Task SA11_SA15_one_approved_request_can_be_applied_to_the_roles_only_once()
    {
        var p = await PeopleAsync();
        var id = Guid.NewGuid();
        var row = History(p, RoleTable, id, p.B, "other_admin");
        await ExpectAsync(Unique, "同じ申請の2つ目の適用", Request(p, id, "roles"), Decision(p, id, "approved", p.B, "other_admin"), row, row.With(("roles_before", "ARRAY['clerk']"), ("roles_after", "ARRAY['nurse']")));
    }

    [Fact]
    [Trait("Req", "SA-11")]
    public async Task SA11_the_application_cannot_write_a_row_that_claims_to_be_older_than_approvals()
    {
        // before_approval（この仕組みより前の行）は、承認も申請も要らない。アプリの接続からは入れられず、表の所有者（取り込み）だけが入れられる
        var p = await PeopleAsync();
        var sql = History(p, RoleTable, null, null, "before_approval").Sql;
        await using (var app = await new IsolationDb(Root).OpenAppAsync())
        await using (var transaction = await IsolationDb.BeginForAsync(app, p.W.Tenant.Id.ToString()))
        {
            // 対照：同じ接続で、承認された申請の行は入る
            var id = Guid.NewGuid();
            foreach (var row in new[] { Request(p, id, "roles"), Decision(p, id, "approved", p.B, "other_admin"), History(p, RoleTable, id, p.B, "other_admin") })
                Assert.Equal(1, await IsolationDb.ExecAsync(app, row.Sql, transaction));
            await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app, sql, transaction));
        }

        await using (var owner = await new IsolationDb(Root).OpenOwnerAsync())
        await using (var transaction = await IsolationDb.BeginForAsync(owner, p.W.Tenant.Id.ToString()))
        {
            Assert.Equal(1, await IsolationDb.ExecAsync(owner, sql, transaction));
            var half = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(owner, History(p, RoleTable, null, p.B, "before_approval").Sql, transaction));
            Assert.Equal(Check, half.SqlState); // 承認者を持つ「この仕組みより前の行」は、所有者でも作れない
        }

        Assert.Null(await StaffUsage.ScalarAsync(Root,
            "SELECT column_default FROM information_schema.columns WHERE table_schema = 'access' AND table_name = 'staff_role_change' AND column_name = 'approval_kind'") as string); // 既定値で埋まらない
    }

    // ---- 兼務の履歴（T-S11：1人で true にした行は、DB にも残らない） ----

    [Fact]
    [Trait("Req", "SA-16")]
    [Trait("Req", "SA-18")]
    public async Task SA16_the_database_refuses_a_policy_change_to_true_without_another_admin_or_the_operator()
    {
        var p = await PeopleAsync();
        var id = Guid.NewGuid();
        var alone = History(p, PolicyTable, null, null, "not_required");
        var stop = alone.With(("self_approval_before", "true"), ("self_approval_after", "false"));
        var byOperator = alone.With(("actor_kind", "'operator'"), ("changed_by", "NULL"), ("approval_kind", "'operator'"));
        await ExpectAsync(null, "1人でやめる", stop);
        await ExpectAsync(null, "運用者が許す", byOperator);

        await ExpectAsync(Check, "1人で許す", alone);
        await ExpectAsync(Check, "自分で承認して許す", Request(p, id, "self_approval"), Decision(p, id, "approved", p.A, "self"), History(p, PolicyTable, id, p.A, "self"));
        await ExpectAsync(Check, "運用者を名乗る職員", byOperator.With(("changed_by", Q(p.A))));
        await ExpectAsync(Check, "職員なのに運用者の承認", byOperator.With(("actor_kind", "'user'"), ("changed_by", Q(p.A))));
        await ExpectAsync(Check, "だれがしたか分からない行", stop.With(("changed_by", "NULL")));
        await ExpectAsync(Check, "承認の要らない変更に承認者がある", stop.With(("approved_by", Q(p.B))));
        await ExpectAsync(Check, "運用者の変更に承認者がある", byOperator.With(("approved_by", Q(p.B))));
        await ExpectAsync(Check, "空の理由", stop.With(("reason", "' '")));
    }

    // ---- 医療機関の分離・書き換えの禁止 ----

    [Fact]
    [Trait("Req", "SA-9")]
    [Trait("Req", "NFR-007")]
    public async Task SA9_rows_that_point_to_another_clinic_are_refused_and_rows_of_another_clinic_are_invisible()
    {
        var p = await PeopleAsync();
        var other = await TwoAdminsAsync("kakuu-85", "架空八五医院");
        var outsider = await NurseAsync(other.Tenant);
        var foreignRequest = await RequestRolesAsync(other.A, outsider, Role.Clerk);
        var foreignAdmin = await UserIdOf(other.BStaff);
        await ApproveOkAsync(other.B, foreignRequest);
        await ApproveOkAsync(other.B, await RequestSelfApprovalAsync(other.Tenant, other.A));

        var id = Guid.NewGuid();
        var request = Request(p, id, "roles");
        await ExpectAsync(ForeignKey, "別の医療機関の職員への申請", request.With(("staff_id", Q(outsider.StaffId))));
        await ExpectAsync(ForeignKey, "別の医療機関の人の申請", request.With(("requested_by", Q(foreignAdmin))));
        await ExpectAsync(ForeignKey, "別の医療機関の人の決定", request, Decision(p, id, "approved", foreignAdmin, "other_admin"));
        await ExpectAsync(ForeignKey, "別の医療機関の申請への決定", Decision(p, foreignRequest, "rejected", p.B, null));
        await ExpectAsync(ForeignKey, "別の医療機関の承認を使う", History(p, RoleTable, foreignRequest, p.B, "other_admin"));

        await using var app = await new IsolationDb(Root).OpenAppAsync();
        foreach (var table in new[] { RequestTable, DecisionTable, "access.approval_policy", PolicyTable })
        {
            await using (var own = await IsolationDb.BeginForAsync(app, other.Tenant.Id.ToString()))
                Assert.True((long)(await IsolationDb.ScalarAsync(app, $"SELECT count(*) FROM {table}", own))! > 0, table);
            await using (var foreign = await IsolationDb.BeginForAsync(app, p.W.Tenant.Id.ToString()))
                Assert.Equal(0L, await IsolationDb.ScalarAsync(app, $"SELECT count(*) FROM {table}", foreign));
            Assert.Equal(true, await StaffUsage.ScalarAsync(Root, "SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = @n::regclass", ("n", table)));
        }

        // 別の医療機関を名乗る行は、アプリの接続からは書けない
        await using var transaction = await IsolationDb.BeginForAsync(app, other.Tenant.Id.ToString());
        var refused = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app, request.Sql, transaction));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Theory]
    [InlineData(RequestTable)]
    [InlineData(DecisionTable)]
    [InlineData(PolicyTable)]
    [InlineData(RoleTable)]
    [Trait("Req", "SA-11")]
    [Trait("Req", "NFR-009-2")]
    public async Task SA11_the_application_can_only_append_to_the_approval_records(string table)
    {
        var w = await TwoAdminsAsync();
        await ApproveOkAsync(w.B, await RequestRolesAsync(w.A, await NurseAsync(w.Tenant), Role.Clerk));
        await ApproveOkAsync(w.B, await RequestSelfApprovalAsync(w.Tenant, w.A));
        var counts = await RowCountsAsync(w.Tenant);

        await using var app = await new IsolationDb(Root).OpenAppAsync();
        foreach (var sql in new[] { $"DELETE FROM {table}", $"UPDATE {table} SET tenant_id = tenant_id", $"TRUNCATE {table} CASCADE" })
        {
            await using var transaction = await IsolationDb.BeginForAsync(app, w.Tenant.Id.ToString());
            var refused = await Assert.ThrowsAsync<PostgresException>(() => IsolationDb.ExecAsync(app, sql, transaction));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }

        Assert.Equal(false, await StaffUsage.ScalarAsync(Root, "SELECT has_any_column_privilege('zero_app', @n, 'UPDATE') OR has_table_privilege('zero_app', @n, 'DELETE, TRUNCATE, TRIGGER')", ("n", table)));
        Assert.Equal(false, await StaffUsage.ScalarAsync(Root, "SELECT has_table_privilege('zero_app', 'access.approval_policy', 'DELETE, TRUNCATE, TRIGGER')"));
        Assert.Equal(counts, await RowCountsAsync(w.Tenant));
    }
}
