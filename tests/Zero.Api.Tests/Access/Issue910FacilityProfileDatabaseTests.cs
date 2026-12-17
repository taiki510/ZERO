using System.Collections;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 医療機関の届け出た情報の DB の守り（#910、PS-27 の「DB も拒む」「UPDATE・DELETE は実行用の接続で拒まれる」、設計メモ docs/specs/prescription-slips.md の 5.1・5.7）。
/// アプリの確かめを通さず、実行用の接続（zero_app_login。表の所有者ではない）から直接 SQL を流して、CHECK・一意・外部キー・権限が止めることを見る。
/// 実装前の受入テスト（qa が実装より先に書いた）。
/// 各場面は、正しい行（通る）と1か所だけ崩した行（拒まれる）を並べ、試験の SQL が別の理由で落ちていないことを確かめる。
/// SQLSTATE は、CHECK は 23514、一意は 23505、外部キーは 23503、NOT NULL は 23502、権限は 42501。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "910")]
public sealed class Issue910FacilityProfileDatabaseTests : Issue910FacilityProfileTestBase
{
    private const string Insert = $"""
        INSERT INTO {Table} (id, tenant_id, version, prev_version, name, address, phone, prefecture_code, institution_code, recorded_at, recorded_by, request_id)
        VALUES (gen_random_uuid(), @t, @version, @prev, @name, @address, @phone, @pref, @code, now(), @by, @request)
        """;

    /// <summary>A に版1を API で入れ、版2の正しい行の値を返す（1か所ずつ崩して使う）。</summary>
    private async Task<(World W, Dictionary<string, object?> Row)> OneVersionAsync()
    {
        var w = await WorldAsync();
        await RecordOkAsync(w.AdminA, ProfileA(1), 0);
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["t"] = w.A.Id, ["version"] = 2, ["prev"] = 1, ["name"] = "架空甲内科〈DB〉", ["address"] = "架空県甲市架空町〈DB〉番地", ["phone"] = "000-0000-0000",
            ["pref"] = "13", ["code"] = "0000001", ["by"] = w.AdminAStaff.StaffId, ["request"] = Guid.NewGuid(),
        };
        return (w, row);
    }

    /// <summary>row の column だけを value に変えた行を、A の文脈で実行用の接続から入れる（取り消す）。拒まれたら SQLSTATE。</summary>
    private Task<string?> InsertAsync(World w, Dictionary<string, object?> row, string column, object? value)
    {
        var changed = new Dictionary<string, object?>(row, StringComparer.Ordinal) { [column] = value };
        return AppSqlStateAsync(w.A.Id, Insert, [.. changed.Select(p => (p.Key, p.Value))]);
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    [Trait("Hazard", "HZ-566")]
    public async Task PS27_the_database_refuses_malformed_prefecture_institution_code_phone_name_and_address_from_the_app_connection()
    {
        var (w, row) = await OneVersionAsync();
        Assert.Null(await InsertAsync(w, row, "name", row["name"])); // 正しい行は通る（取り消す）
        Assert.Null(await InsertAsync(w, row, "phone", null)); // 電話は省ける

        (string Column, object? Value, string Expected, string Why)[] cases =
        [
            ("pref", "48", PostgresErrorCodes.CheckViolation, "都道府県番号 48"),
            ("pref", "00", PostgresErrorCodes.CheckViolation, "都道府県番号 00"),
            ("pref", "1", PostgresErrorCodes.CheckViolation, "都道府県番号 1桁"),
            ("code", "000001", PostgresErrorCodes.CheckViolation, "医療機関コード 6桁"),
            ("code", "00000001", PostgresErrorCodes.CheckViolation, "医療機関コード 8桁"),
            ("code", "0000001\n", PostgresErrorCodes.CheckViolation, "医療機関コードの末尾の改行"),
            ("code", "000000a", PostgresErrorCodes.CheckViolation, "医療機関コードの数字でない文字"),
            ("phone", "0000000000", PostgresErrorCodes.CheckViolation, "電話にハイフンがない"),
            ("phone", "000-0000-00000", PostgresErrorCodes.CheckViolation, "電話の最後の区切りが5桁"),
            ("phone", "000-0000-0000\n", PostgresErrorCodes.CheckViolation, "電話の末尾の改行"),
            ("name", "", PostgresErrorCodes.CheckViolation, "名称が空"),
            ("name", "   ", PostgresErrorCodes.CheckViolation, "名称が空白だけ（前後の空白を除いて1文字以上。5.7）"),
            ("name", new string('架', 101), PostgresErrorCodes.CheckViolation, "名称が101文字"),
            ("name", "架空甲内科\u0007", PostgresErrorCodes.CheckViolation, "名称の制御文字（PS-27 の「DB も拒む」）"),
            ("address", "", PostgresErrorCodes.CheckViolation, "所在地が空"),
            ("address", new string('架', 201), PostgresErrorCodes.CheckViolation, "所在地が201文字"),
            ("name", null, PostgresErrorCodes.NotNullViolation, "名称が NULL"),
            ("address", null, PostgresErrorCodes.NotNullViolation, "所在地が NULL"),
            ("pref", null, PostgresErrorCodes.NotNullViolation, "都道府県番号が NULL"),
            ("code", null, PostgresErrorCodes.NotNullViolation, "医療機関コードが NULL"),
            ("by", null, PostgresErrorCodes.NotNullViolation, "記録した職員が NULL"),
            ("request", null, PostgresErrorCodes.NotNullViolation, "頼みの ID が NULL"),
        ];

        foreach (var (column, value, expected, why) in cases)
        {
            Assert.True(expected == await InsertAsync(w, row, column, value), $"{why} が {expected} で拒まれない");
        }

        // 境界の内側は通る
        Assert.Null(await InsertAsync(w, row, "pref", "47"));
        Assert.Null(await InsertAsync(w, row, "pref", "01"));
        Assert.Null(await InsertAsync(w, row, "name", new string('架', 100)));
        Assert.Null(await InsertAsync(w, row, "address", new string('架', 200)));
        Assert.Equal(1, await CountVersionsAsync(w.A));
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    public async Task PS27_the_database_keeps_the_version_chain_consecutive_and_unique_per_tenant()
    {
        var (w, row) = await OneVersionAsync();
        Task<string?> As(Guid tenant, params (string Column, object? Value)[] changes)
        {
            var changed = new Dictionary<string, object?>(row, StringComparer.Ordinal);
            foreach (var (column, value) in changes) changed[column] = value;
            return AppSqlStateAsync(tenant, Insert, [.. changed.Select(p => (p.Key, p.Value))]);
        }

        Assert.Equal(PostgresErrorCodes.UniqueViolation, await As(w.A.Id, ("version", 1), ("prev", null))); // 版1の重複
        Assert.Equal(PostgresErrorCodes.CheckViolation, await As(w.A.Id, ("version", 0), ("prev", null))); // 版は1から
        Assert.Equal(PostgresErrorCodes.CheckViolation, await As(w.A.Id, ("prev", null))); // 版2で前の版がない
        Assert.Equal(PostgresErrorCodes.CheckViolation, await As(w.A.Id, ("version", 1), ("prev", 1))); // 版1に前の版がある
        Assert.Equal(PostgresErrorCodes.CheckViolation, await As(w.A.Id, ("prev", 0))); // 前の版が版−1でない
        Assert.Equal(PostgresErrorCodes.CheckViolation, await As(w.A.Id, ("version", 3), ("prev", 1))); // 版の飛び（前の版が版−1でない）
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await As(w.A.Id, ("version", 3), ("prev", 2))); // 版2がないのに版3
        var used = (Guid)(await AppScalarAsync(w.A.Id, $"SELECT request_id FROM {Table} WHERE version = 1"))!;
        Assert.Equal(PostgresErrorCodes.UniqueViolation, await As(w.A.Id, ("request", used))); // 頼みの ID の重複

        // 別の医療機関なら、同じ版の番号・同じ頼みの ID で版1を作れる（一意は医療機関ごと）
        Assert.Null(await As(w.B.Id, ("t", w.B.Id), ("version", 1), ("prev", null), ("request", used), ("by", w.AdminBStaff.StaffId)));
        Assert.Null(await As(w.A.Id)); // 比べるため：版2の正しい行は通る
    }

    [Fact]
    [Trait("Req", "REQ-511")]
    [Trait("Req", "NFR-015-2")]
    public async Task PS27_the_app_connection_cannot_update_delete_or_truncate_a_recorded_version()
    {
        var (w, _) = await OneVersionAsync();
        var before = await VersionRowsAsync(w.A);

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSqlStateAsync(w.A.Id, $"UPDATE {Table} SET name = '架空甲内科〈改〉' WHERE version = 1"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSqlStateAsync(w.A.Id, $"UPDATE {Table} SET institution_code = '0000009' WHERE version = 1"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSqlStateAsync(w.A.Id, $"DELETE FROM {Table} WHERE version = 1"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSqlStateAsync(w.A.Id, $"TRUNCATE {Table}"));
        Assert.Equal(before, await VersionRowsAsync(w.A));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task PS27_zero_app_has_only_select_and_insert_on_the_table_including_column_and_inherited_privileges()
    {
        await WorldAsync(); // 起動して移行を当てる
        await using var owner = await new IsolationDb(Root).OpenOwnerAsync();
        foreach (var role in new[] { "zero_app", "zero_app_login" })
        {
            foreach (var privilege in new[] { "SELECT", "INSERT" })
            {
                Assert.True(true.Equals(await IsolationDb.ScalarAsync(owner, $"SELECT has_table_privilege('{role}', '{Table}', '{privilege}')")), $"{role} に {privilege} がない");
            }

            foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE", "TRIGGER", "REFERENCES" })
            {
                Assert.True(false.Equals(await IsolationDb.ScalarAsync(owner, $"SELECT has_table_privilege('{role}', '{Table}', '{privilege}')")), $"{role} に {privilege} がある");
            }

            // 列単位の付与と、既定の役割（pg_write_all_data など）を経由する付与も数える（lessons の試験の節）
            Assert.True(false.Equals(await IsolationDb.ScalarAsync(owner, $"SELECT has_any_column_privilege('{role}', '{Table}', 'UPDATE')")), $"{role} に列の UPDATE がある");
            Assert.True(false.Equals(await IsolationDb.ScalarAsync(owner, $"SELECT has_any_column_privilege('{role}', '{Table}', 'REFERENCES')")), $"{role} に列の REFERENCES がある");
        }

        Assert.Equal(0L, await IsolationDb.ScalarAsync(owner, $"""
            SELECT count(*) FROM information_schema.role_table_grants WHERE table_schema = 'access' AND table_name = 'facility_profile_version' AND grantee = 'PUBLIC'
            """));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("Req", "REQ-511")]
    public void PS27_the_table_is_finalized_with_retention_in_the_gate_rules_and_checked_at_startup_through_a_new_access_append_only_list()
    {
        // 関門のファイル（DatabasePrivilegeRules。基盤担当が実装の PR で足す）に、性格「確定版・保存期間あり」で載る（5.1）
        Assert.True(DatabasePrivilegeRules.Characters.TryGetValue(Table, out var characters), "関門のファイルに access.facility_profile_version がない");
        Assert.Equal(["finalized", "retention"], characters.Order(StringComparer.Ordinal).ToArray());

        // Access に追記だけの表の一覧（AccessModule.AppendOnlyTables）を新しく作り、宿主の起動時の確かめ（DatabaseRoleGuard の7）につなぐ（5.1）
        var member = (System.Reflection.MemberInfo?)typeof(AccessModule).GetField("AppendOnlyTables") ?? typeof(AccessModule).GetProperty("AppendOnlyTables");
        Assert.True(member is not null, "AccessModule.AppendOnlyTables がない（設計メモ 5.1）");
        var value = member is System.Reflection.FieldInfo f ? f.GetValue(null) : ((System.Reflection.PropertyInfo)member).GetValue(null);
        var accessList = ((IEnumerable)value!).Cast<string>().ToArray();
        Assert.Contains(Table, accessList);
        Assert.Contains(Table, Zero.Api.DatabaseRoleGuard.AppendOnlyTables);
        Assert.All(accessList, t => Assert.Contains(t, Zero.Api.DatabaseRoleGuard.AppendOnlyTables));

        // 関門のファイルで「確定版」とした access の表は、すべて Access の一覧に載っている（次に足す表の載せ忘れを防ぐ。Issue430ImplementationTests と同じ形）
        var finalizedInRules = DatabasePrivilegeRules.Characters
            .Where(pair => pair.Key.StartsWith(AccessModule.Schema + ".", StringComparison.Ordinal) && pair.Value.Contains("finalized", StringComparer.Ordinal))
            .Select(pair => pair.Key)
            .ToArray();
        Assert.Empty(finalizedInRules.Except(accessList, StringComparer.Ordinal));
    }
}
