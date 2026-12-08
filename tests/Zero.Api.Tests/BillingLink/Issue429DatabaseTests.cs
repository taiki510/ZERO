using Npgsql;

using Zero.Api.Tests.BillingLink.ReceiptSystemContract;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #429（BL-3）の受入試験：DB の守り（設計メモ 4.1 の visit_link、4.2 の結果の表の列と CHECK、6.6 の unknown_cause。受入条件2、M3B-09・M3B-16 の CHECK）。
/// 所有者の接続と実行用の接続（zero_app）を、医療機関を設定したトランザクションで使い、どの試験も行を残さない（取り消す）。
/// CHECK は、NULL になれる列を NULL にした行を当てて拒まれることを確かめる（lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。
/// 結果の表の CHECK は、実際の流れで作った行を所有者の接続で UPDATE して当てる（CHECK は UPDATE にも効く。試行の行を手で作らないため）。
/// DatabasePrivilegeRules（関門のファイル）に visit_link を載せることは、既存の DatabasePrivilegeRulesGateTests が実装の PR で確かめる（この PR では関門のファイルに触らない）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue429DatabaseTests : Issue429Base
{
    private const string CheckViolation = "23514";
    private const string NotNullViolation = "23502";
    private const string UniqueViolation = "23505";
    private const string ForeignKeyViolation = "23503";
    private const string PrivilegeMissing = "42501";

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

    private static async Task<string?> SqlStateOfAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var savepoint = new NpgsqlCommand("SAVEPOINT qa429", connection, tx);
        await savepoint.ExecuteNonQueryAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            await using var release = new NpgsqlCommand("RELEASE SAVEPOINT qa429", connection, tx);
            await release.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            await using var rollback = new NpgsqlCommand("ROLLBACK TO SAVEPOINT qa429", connection, tx);
            await rollback.ExecuteNonQueryAsync(Ct);
            return ex.SqlState;
        }
    }

    private async Task<T> AdminScalarAsync<T>(string sql, params (string Name, object Value)[] parameters) =>
        (T)Convert.ChangeType((await ScalarAdminAsync(sql, parameters))!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>receipt_system の結び付けを1つ作った医療機関（visit_link の行が1行ある）。</summary>
    private async Task<(Setup S, Person429 P, string Number, DateOnly Today, string EncounterId, string VisitRef)> LinkedAsync()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId);
        var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate);
        Assert.True((await LinkVisitAsync(s.Clerk, e, p.PatientId, today, visitRef)).IsSuccessStatusCode);
        return (s, p, number, today, e, visitRef);
    }

    // ---------- 受入条件2：visit_link の性格と権限 ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_visit_link_has_forced_row_security_and_the_app_role_may_only_select_and_insert()
    {
        _ = await SetUpReceptionAsync();
        Assert.Equal("true/true", await AdminScalarAsync<string>("SELECT relrowsecurity::text || '/' || relforcerowsecurity::text FROM pg_class WHERE oid = to_regclass('billing_link.visit_link')"));
        foreach (var (privilege, expected) in new[] { ("SELECT", true), ("INSERT", true), ("UPDATE", false), ("DELETE", false), ("TRUNCATE", false) })
        {
            Assert.True(expected == await AdminScalarAsync<bool>("SELECT has_table_privilege('zero_app', 'billing_link.visit_link', @p)", ("p", privilege)), $"visit_link の {privilege}");
        }
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_the_app_role_cannot_update_or_delete_a_visit_link_and_cannot_see_the_links_of_another_clinic()
    {
        var a = await LinkedAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var states = await AsAppAsync(a.S.Tenant.Id, async (c, tx) => new[]
        {
            await SqlStateOfAsync(c, tx, "UPDATE billing_link.visit_link SET external_visit_ref = 'QAX1'"),
            await SqlStateOfAsync(c, tx, "DELETE FROM billing_link.visit_link"),
        });
        Assert.All(states, st => Assert.Equal(PrivilegeMissing, st));
        var seenFromB = await AsAppAsync(b.Tenant.Id, async (c, tx) =>
        {
            await using var command = new NpgsqlCommand("SELECT count(*) FROM billing_link.visit_link", c, tx);
            return (long)(await command.ExecuteScalarAsync(Ct))!;
        });
        Assert.Equal(0, seenFromB);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_visit_link_rejects_bad_owner_mismatched_source_attempt_bad_reference_both_way_duplicates_and_a_patient_link_of_another_number()
    {
        var a = await LinkedAsync();
        var states = await AsOwnerAsync(a.S.Tenant.Id, async (c, tx) =>
        {
            const string Insert = """
                INSERT INTO billing_link.visit_link (id, tenant_id, encounter_id, patient_id, patient_link_id, external_patient_number, service_date,
                  receipt_department_code, external_visit_ref, owner, source_attempt_id, linked_at, linked_by)
                SELECT gen_random_uuid(), tenant_id, @e, patient_id, patient_link_id, @n, @d, receipt_department_code, @r, @o, @src, now(), linked_by
                FROM billing_link.visit_link WHERE encounter_id = @orig
                """;
            var e2 = Guid.NewGuid();
            async Task<string?> Try(Guid encounter, string number, DateOnly date, string visitRef, object? owner, object? source) =>
                await SqlStateOfAsync(c, tx, Insert, ("e", encounter), ("n", number), ("d", date), ("r", visitRef), ("o", owner), ("src", source), ("orig", Guid.Parse(a.EncounterId)));
            return new Dictionary<string, string?>
            {
                ["owner が知らない値"] = await Try(e2, a.Number, a.Today, "QAREF1", "other", null),
                ["owner が NULL"] = await Try(e2, a.Number, a.Today, "QAREF2", null, null),
                ["zero で source_attempt_id が NULL"] = await Try(e2, a.Number, a.Today, "QAREF3", "zero", null),
                ["receipt_system で source_attempt_id あり"] = await Try(e2, a.Number, a.Today, "QAREF4", "receipt_system", Guid.NewGuid()),
                ["識別子の形（空白）"] = await Try(e2, a.Number, a.Today, "QA REF", "receipt_system", null),
                ["識別子の形（空）"] = await Try(e2, a.Number, a.Today, "", "receipt_system", null),
                ["同じ ZERO の受付に2つ目"] = await Try(Guid.Parse(a.EncounterId), a.Number, a.Today, "QAREF5", "receipt_system", null),
                ["同じ日・同じレセコンの受付に2つ目"] = await Try(e2, a.Number, a.Today, a.VisitRef, "receipt_system", null),
                ["患者の対応の記録と番号が違う"] = await Try(e2, "ZZ9999X", a.Today, "QAREF6", "receipt_system", null),
                ["別の日なら同じ識別子でよい"] = await Try(e2, a.Number, a.Today.AddDays(-1), a.VisitRef, "receipt_system", null),
            };
        });
        Assert.Equal(CheckViolation, states["owner が知らない値"]);
        Assert.Equal(NotNullViolation, states["owner が NULL"]);
        Assert.Equal(CheckViolation, states["zero で source_attempt_id が NULL"]);
        Assert.Equal(CheckViolation, states["receipt_system で source_attempt_id あり"]);
        Assert.Equal(CheckViolation, states["識別子の形（空白）"]);
        Assert.Equal(CheckViolation, states["識別子の形（空）"]);
        Assert.Equal(UniqueViolation, states["同じ ZERO の受付に2つ目"]);
        Assert.Equal(UniqueViolation, states["同じ日・同じレセコンの受付に2つ目"]);
        Assert.Equal(ForeignKeyViolation, states["患者の対応の記録と番号が違う"]);
        Assert.Null(states["別の日なら同じ識別子でよい"]); // ORCA の受付ID は日ごとの通し番号
    }

    // ---------- M3B-09：結果の表の CHECK ----------

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B09_the_result_table_rejects_found_different_without_valid_different_items_found_with_items_and_found_different_on_a_send()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var number = Means().Arrange(s.Tenant.Id, Issue428Fault.DifferentVisitAlreadyThere, today, "01");
        var v = await FinalizedVisitAsync(s, 1, number);
        var id = SubmissionIdOf(await SubmitOkAsync(s.Clerk, v));
        await MakeAttemptsOldAsync(s.Tenant, id);
        Assert.Equal("conflict", Status(await InquireOkAsync(s.Clerk, v, id)));
        var w = await FinalizedVisitAsync(s, 2, NewNumber());
        var accepted = SubmissionIdOf(await SubmitOkAsync(s.Clerk, w));

        var states = await AsOwnerAsync(s.Tenant.Id, async (c, tx) =>
        {
            const string Different = "SELECT r.attempt_id FROM billing_link.submission_attempt_result r WHERE r.outcome = 'found_different' AND r.tenant_id = @t";
            const string Send = "SELECT r.attempt_id FROM billing_link.submission_attempt_result r JOIN billing_link.submission_attempt a ON a.id = r.attempt_id WHERE a.submission_id = @s";
            async Task<string?> Update(string set, string where, (string, object?) p) =>
                await SqlStateOfAsync(c, tx, $"UPDATE billing_link.submission_attempt_result SET {set} WHERE attempt_id IN ({where})", ("t", s.Tenant.Id), p);
            var t = ("t", (object?)s.Tenant.Id);
            var sp = ("s", (object?)Guid.Parse(accepted));
            return new Dictionary<string, string?>
            {
                ["相違で項目が NULL"] = await Update("different_items = NULL", Different, t),
                ["相違で項目が空"] = await Update("different_items = '{}'::text[]", Different, t),
                ["相違で知らない項目"] = await Update("different_items = ARRAY['insurance']::text[]", Different, t),
                ["相違で項目に NULL を含む"] = await Update("different_items = ARRAY['physician', NULL]::text[]", Different, t),
                ["相違で識別子が NULL"] = await Update("external_visit_ref = NULL", Different, t),
                ["found で項目あり"] = await Update("outcome = 'found'", Different, t),
                ["送信の試行に相違"] = await Update("outcome = 'found_different', different_items = ARRAY['physician']::text[]", Send, sp),
                ["受理に項目あり"] = await Update("different_items = ARRAY['physician']::text[]", Send, sp),
                ["正しい相違（3項目）"] = await Update("different_items = ARRAY['physician','department','visit_time']::text[]", Different, t),
            };
        });
        Assert.Equal(CheckViolation, states["相違で項目が NULL"]);
        Assert.Equal(CheckViolation, states["相違で項目が空"]);
        Assert.Equal(CheckViolation, states["相違で知らない項目"]);
        Assert.Equal(CheckViolation, states["相違で項目に NULL を含む"]);
        Assert.Equal(CheckViolation, states["相違で識別子が NULL"]);
        Assert.Equal(CheckViolation, states["found で項目あり"]);
        Assert.Equal(CheckViolation, states["送信の試行に相違"]);
        Assert.Equal(CheckViolation, states["受理に項目あり"]);
        Assert.Null(states["正しい相違（3項目）"]);
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B16_the_unknown_cause_check_takes_ambiguous_match_and_encounter_already_linked_and_rejects_an_unknown_cause()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, "99001"); // 10.2：応答しない → 不明（時間切れ）
        var id = SubmissionIdOf(await SubmitOkAsync(s.Clerk, v));
        var states = await AsOwnerAsync(s.Tenant.Id, async (c, tx) =>
        {
            const string Where = "attempt_id IN (SELECT id FROM billing_link.submission_attempt WHERE submission_id = @s)";
            async Task<string?> Set(string cause) =>
                await SqlStateOfAsync(c, tx, $"UPDATE billing_link.submission_attempt_result SET unknown_cause = @c WHERE {Where}", ("c", cause), ("s", Guid.Parse(id)));
            return new Dictionary<string, string?>
            {
                ["ambiguous_match"] = await Set("ambiguous_match"),
                ["encounter_already_linked"] = await Set("encounter_already_linked"),
                ["知らない原因"] = await Set("no_such_cause"),
            };
        });
        Assert.Null(states["ambiguous_match"]);
        Assert.Null(states["encounter_already_linked"]);
        Assert.Equal(CheckViolation, states["知らない原因"]);
    }
}