using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #467（BL-4b）の受入試験：病名の明細の表 <c>billing_link.submission_disease_item</c> の DB の守り（設計メモ billing-medical-data.md 4.3。受入条件1）。HZ-111。
/// #430 の DB の試験と同じく、実際の流れで作った行を管理用の接続で一時表に写し、1か所だけ変えて入れ直す（<see cref="Issue430Base.InsertCopyAsync"/>）。
/// 変えない写し（item_no だけ空いている番号にしたもの）が通ることを先に確かめる。CHECK は NULL を当てた行も確かめる（lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。
/// 表を DatabasePrivilegeRules（関門のファイル）に載せることは、既存の DatabasePrivilegeRulesGateTests が実装の PR で確かめる。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue467DatabaseTests : Issue467Base
{
    private const string Table = "billing_link.submission_disease_item";

    /// <summary>zero の医療機関で、病名2つ（2型糖尿病・主病・修飾語2つ、本態性高血圧症・疑い）と処方の中途データを受理まで進める。</summary>
    private async Task<(Ready467 R, string Md, string Visit)> AcceptedAsync()
    {
        var r = await Ready467Async();
        var md = await SendMdIdAsync(r);
        Assert.Equal(2, (await DiseaseItemRowsAsync(r.EncounterId)).Count);
        return (r, md, r.R.VisitSubmissionId!);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_AC1_the_disease_item_table_has_forced_row_security_and_the_app_role_may_only_select_and_insert()
    {
        _ = await SetUpReceptionAsync();
        Assert.Equal("true/true", (string?)await ScalarAdminAsync($"SELECT relrowsecurity::text || '/' || relforcerowsecurity::text FROM pg_class WHERE oid = to_regclass('{Table}')"));
        foreach (var (privilege, expected) in new[] { ("SELECT", true), ("INSERT", true), ("UPDATE", false), ("DELETE", false), ("TRUNCATE", false) })
            Assert.True(expected == (bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', '{Table}', @p)", ("p", privilege)))!, $"{privilege}");
        Assert.False((bool)(await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app', '{Table}', 'UPDATE')"))!);
    }

    [Fact]
    [Trait("Req", "NFR-012")]
    public async Task BL4b_AC1_the_app_role_of_another_clinic_sees_no_disease_item_rows()
    {
        var (a, _, _) = await AcceptedAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", b.Tenant.Id.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {Table}", connection, tx);
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(Ct))!);
        Assert.Equal(2, await DiseaseItemsAsync(a.S.Tenant));
        await tx.RollbackAsync(Ct);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_AC1_disease_item_checks_reject_bad_codes_bad_outcome_pairs_out_of_range_numbers_nulls_and_a_visit_submission()
    {
        var (r, md, visit) = await AcceptedAsync();
        var primary = (string?)await ScalarAdminAsync("""
            SELECT column_name FROM information_schema.columns
            WHERE table_schema = 'billing_link' AND table_name = 'submission_disease_item' AND column_name IN ('primary','is_primary') LIMIT 1
            """) ?? throw new Xunit.Sdk.XunitException("主病の列（primary か is_primary）がない（推測 (P1)）");
        var states = await AsAdminAsync(r.S.Tenant.Id, async (c, tx) =>
        {
            var where = "submission_id = @s AND item_no = 1";
            Task<string?> Copy(string set, params (string Name, object? Value)[] extra) =>
                InsertCopyAsync(c, tx, Table, where, set, [("s", Guid.Parse(md)), .. extra]);
            var result = new Dictionary<string, string?>
            {
                ["基準（item_no だけ空き番号）"] = await Copy("item_no = 9"),
                ["同じ item_no"] = await Copy("disease_version_id = gen_random_uuid()"),
                ["傷病名コード6桁"] = await Copy("item_no = 10, disease_claim_code = '900001'"),
                ["傷病名コード8桁"] = await Copy("item_no = 10, disease_claim_code = '90000011'"),
                ["傷病名コードに英字"] = await Copy("item_no = 10, disease_claim_code = '900000a'"),
                ["傷病名コードに改行"] = await Copy("item_no = 10, disease_claim_code = E'9000001\\n'"),
                ["傷病名コード NULL"] = await Copy("item_no = 10, disease_claim_code = NULL"),
                ["修飾語コード3桁"] = await Copy("item_no = 10, modifier_codes = ARRAY['910']"),
                ["修飾語コードに英字"] = await Copy("item_no = 10, modifier_codes = ARRAY['9101','91x1']"),
                ["修飾語コードに NULL の要素"] = await Copy("item_no = 10, modifier_codes = ARRAY['9101', NULL]"),
                ["転帰なしで転帰日"] = await Copy("item_no = 10, outcome = 'none', outcome_on = DATE '2025-10-01'"),
                ["転帰ありで転帰日なし"] = await Copy("item_no = 10, outcome = 'cured', outcome_on = NULL"),
                ["知らない転帰"] = await Copy("item_no = 10, outcome = 'unknown', outcome_on = DATE '2025-10-01'"),
                ["転帰 NULL"] = await Copy("item_no = 10, outcome = NULL, outcome_on = DATE '2025-10-01'"),
                ["item_no 0"] = await Copy("item_no = 0"),
                ["item_no 51"] = await Copy("item_no = 51"),
                ["開始日 NULL"] = await Copy("item_no = 10, started_on = NULL"),
                ["疑い NULL"] = await Copy("item_no = 10, suspected = NULL"),
                ["主病 NULL"] = await Copy($"item_no = 10, \"{primary}\" = NULL"),
                ["病名の版 NULL"] = await Copy("item_no = 10, disease_version_id = NULL"),
                ["病名 NULL"] = await Copy("item_no = 10, disease_id = NULL"),
                ["来院の送信を指す（種類も来院）"] = await Copy("submission_id = @v, submission_kind = 'visit_registration'", ("v", Guid.Parse(visit))),
                ["来院の送信を指す（種類は中途データ）"] = await Copy("submission_id = @v", ("v", Guid.Parse(visit))),
                ["種類 NULL"] = await Copy("item_no = 10, submission_kind = NULL"),
            };
            return result;
        });

        Assert.Null(states["基準（item_no だけ空き番号）"]);
        var expected = new Dictionary<string, string[]>
        {
            ["同じ item_no"] = [UniqueViolation],
            ["傷病名コード6桁"] = [CheckViolation],
            ["傷病名コード8桁"] = [CheckViolation],
            ["傷病名コードに英字"] = [CheckViolation],
            ["傷病名コードに改行"] = [CheckViolation],
            ["傷病名コード NULL"] = [NotNullViolation, CheckViolation],
            ["修飾語コード3桁"] = [CheckViolation],
            ["修飾語コードに英字"] = [CheckViolation],
            ["修飾語コードに NULL の要素"] = [CheckViolation],
            ["転帰なしで転帰日"] = [CheckViolation],
            ["転帰ありで転帰日なし"] = [CheckViolation],
            ["知らない転帰"] = [CheckViolation],
            ["転帰 NULL"] = [NotNullViolation, CheckViolation],
            ["item_no 0"] = [CheckViolation],
            ["item_no 51"] = [CheckViolation],
            ["開始日 NULL"] = [NotNullViolation],
            ["疑い NULL"] = [NotNullViolation],
            ["主病 NULL"] = [NotNullViolation],
            ["病名の版 NULL"] = [NotNullViolation],
            ["病名 NULL"] = [NotNullViolation],
            ["来院の送信を指す（種類も来院）"] = [CheckViolation, ForeignKeyViolation],
            ["来院の送信を指す（種類は中途データ）"] = [ForeignKeyViolation],
            ["種類 NULL"] = [NotNullViolation, CheckViolation],
        };
        foreach (var (name, codes) in expected)
            Assert.True(codes.Contains(states[name]), $"{name}：期待 {string.Join("/", codes)}、実際 {states[name] ?? "通った"}");
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task BL4b_AC1_the_app_role_cannot_update_or_delete_a_sent_disease_item()
    {
        var (r, md, _) = await AcceptedAsync();
        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        foreach (var sql in new[]
                 {
                     $"UPDATE {Table} SET disease_claim_code = '9000003' WHERE submission_id = @s",
                     $"DELETE FROM {Table} WHERE submission_id = @s",
                 })
        {
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
            {
                set.Parameters.AddWithValue("t", r.S.Tenant.Id.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            await using var command = new NpgsqlCommand(sql, connection, tx);
            command.Parameters.AddWithValue("s", Guid.Parse(md));
            var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.Equal("42501", ex.SqlState); // 権限がない
            await tx.RollbackAsync(Ct);
        }

        Assert.Equal([T2dmClaim, HtnClaim], (await DiseaseItemRowsAsync(r.EncounterId)).Select(x => x.ClaimCode).Order().ToArray());
    }
}
