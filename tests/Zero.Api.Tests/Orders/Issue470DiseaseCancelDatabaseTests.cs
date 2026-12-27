using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の取消の DB の守り（#470、リスクA。diseases.md 15.3、15.12 の DZ-30・DZ-31。REQ-406 の1〜4）。実装より先に qa が書いた。
/// 実行用の接続（zero_app）で orders.disease_cancellation に直接書き、CHECK・複合の外部キー・主キー・権限・所有者のトリガーが拒むことを見る。
/// どの試験も行を残さない（トランザクションを取り消す）。トリガーの SQLSTATE は「Orders の次の空き」（15.3）で番号が決まっていないので、
/// 23xxx 以外の利用者定義の値（ZR で始まる）なら受ける。
/// </summary>
public sealed class Issue470DiseaseCancelDatabaseTests : Issue470DiseaseCancelBase
{
    private const string NotNull = "23502";
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Unique = "23505";
    private const string Privilege = "42501";

    private string App => Root.Database.ConnectionString;

    private static async Task<PostgresException?> TryAsync(string connectionString, Guid tenant, params (string Sql, Dictionary<string, object?> Parameters)[] statements)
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

            foreach (var (sql, parameters) in statements)
            {
                await using var command = new NpgsqlCommand(sql, connection, tx);
                foreach (var (name, value) in parameters)
                    if (sql.Contains("@" + name, StringComparison.Ordinal)) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
                await command.ExecuteNonQueryAsync(Ct);
            }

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

    private static void AssertRejected(PostgresException? error, string label, params string[] allowed)
    {
        Assert.True(error is not null, $"拒まれなかった（{label}）");
        Assert.True(allowed.Contains(error!.SqlState) || (allowed.Contains("ZR") && error.SqlState.StartsWith("ZR", StringComparison.Ordinal)),
            $"{label}：SQLSTATE {error.SqlState}（{error.MessageText}）。期待 {string.Join("・", allowed)}");
    }

    private const string Insert = """
        INSERT INTO orders.disease_cancellation (tenant_id, disease_id, patient_id, cancelled_version_id, cancelled_version_number, encounter_id, cause, reason,
                                                 cancelled_by, cancel_request_id)
        VALUES (@t, @d, @p, @v, @n, @e, @cause, @reason, @by, @key)
        """;

    /// <summary>P1 の病名 D1（版1・版2）と P1 の病名 D1b（版1）、P1' の病名 D2（版1）。</summary>
    private sealed record Fixture(Setup S, Guid P1, Guid E1, Guid P2, Guid E2, Guid D1, Guid D1V1, Guid D1V2, Guid D1b, Guid D1bV1, Guid D2, Guid D2V1);

    private async Task<Fixture> FixtureAsync()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d1, d1v1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm)));
        var d1v2 = await ChangeDiseaseOkAsync(s.Physician, d1, p1, e1, d1v1, "updated", Disease(Coded(m, T2dm), primary: true));
        var (d1b, d1bv1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, Htn)));
        var (d2, d2v1) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, T2dm)));
        return new Fixture(s, Guid.Parse(p1), Guid.Parse(e1), Guid.Parse(p2), Guid.Parse(e2), Guid.Parse(d1), Guid.Parse(d1v1), Guid.Parse(d1v2),
            Guid.Parse(d1b), Guid.Parse(d1bv1), Guid.Parse(d2), Guid.Parse(d2v1));
    }

    private static Dictionary<string, object?> Values(Fixture f, params (string Name, object? Value)[] overrides)
    {
        var values = new Dictionary<string, object?>
        {
            ["t"] = f.S.Tenant.Id, ["d"] = f.D1, ["p"] = f.P1, ["v"] = f.D1V2, ["n"] = 2, ["e"] = f.E1, ["cause"] = "mixup",
            ["reason"] = CancelReason, ["by"] = f.S.PhysicianStaff.StaffId, ["key"] = Guid.NewGuid(),
        };
        foreach (var (name, value) in overrides) values[name] = value;
        return values;
    }

    [Fact]
    [Trait("Req", "REQ-406-1")]
    [Trait("Req", "REQ-406-2")]
    [Trait("Req", "REQ-406-3")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ30_REQ406_1_2_3_the_app_role_cannot_insert_a_cancellation_with_a_bad_reason_or_cause_another_patient_another_disease_version_or_a_second_one()
    {
        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;

        Assert.Null(await TryAsync(App, t, (Insert, Values(f)))); // 正しい行は入る（比べの土台）

        AssertRejected(await TryAsync(App, t, (Insert, Values(f, ("reason", "")))), "理由が空", Check);
        AssertRejected(await TryAsync(App, t, (Insert, Values(f, ("reason", "　　")))), "理由が全角の空白だけ", Check);
        AssertRejected(await TryAsync(App, t, (Insert, Values(f, ("reason", " \t ")))), "理由が空白だけ", Check);
        AssertRejected(await TryAsync(App, t, (Insert, Values(f, ("reason", new string('あ', 501))))), "理由が501文字", Check);
        AssertRejected(await TryAsync(App, t, (Insert, Values(f, ("cause", "wrong_patient")))), "区分が値の外", Check);
        AssertRejected(await TryAsync(App, t, (Insert, Values(f, ("p", f.P2)))), "病名の患者と違う患者", ForeignKey);
        AssertRejected(await TryAsync(App, t, (Insert, Values(f, ("v", f.D2V1), ("n", 1)))), "別の患者の病名の版", ForeignKey);
        AssertRejected(await TryAsync(App, t, (Insert, Values(f, ("v", f.D1bV1), ("n", 1)))), "同じ患者の別の病名の版", ForeignKey);
        AssertRejected(await TryAsync(App, t, (Insert, Values(f, ("v", f.D1V2), ("n", 1)))), "版の番号と ID の組が合わない", ForeignKey);
        AssertRejected(await TryAsync(App, t, (Insert, Values(f)), (Insert, Values(f, ("key", Guid.NewGuid()), ("cause", "other")))), "同じ病名の2つ目の取消", Unique);
        var key = Guid.NewGuid();
        AssertRejected(await TryAsync(App, t, (Insert, Values(f, ("key", key))), (Insert, Values(f, ("key", key), ("d", f.D1b), ("v", f.D1bV1), ("n", 1)))),
            "同じ職員の同じ要求の識別子", Unique);
    }

    [Theory]
    [Trait("Req", "REQ-406-2")]
    [InlineData("p")]
    [InlineData("v")]
    [InlineData("n")]
    [InlineData("e")]
    [InlineData("by")]
    [InlineData("key")]
    [InlineData("reason")]
    [InlineData("cause")]
    public async Task DZ30_REQ406_2_a_null_in_a_required_or_composite_foreign_key_column_is_refused(string column)
    {
        var f = await FixtureAsync();
        // NULL でなければ外部キーで拒まれる値の組にしたうえで、1列を NULL にする（MATCH SIMPLE の穴）
        var values = column switch
        {
            "p" => Values(f, ("p", null), ("v", f.D2V1), ("n", 1)),
            "v" => Values(f, ("v", null), ("p", f.P2)),
            "n" => Values(f, ("n", null), ("p", f.P2)),
            _ => Values(f, (column, null)),
        };
        AssertRejected(await TryAsync(App, f.S.Tenant.Id, (Insert, values)), $"{column} が NULL", NotNull);
    }

    [Theory]
    [Trait("Req", "REQ-406-2")]
    [InlineData("UPDATE orders.disease_cancellation SET reason = '架空の書き換え'")]
    [InlineData("UPDATE orders.disease_cancellation SET patient_id = encounter_id")]
    [InlineData("DELETE FROM orders.disease_cancellation")]
    [InlineData("TRUNCATE orders.disease_cancellation")]
    public async Task DZ30_REQ406_2_the_app_role_cannot_update_delete_or_truncate_a_cancellation(string sql)
    {
        var f = await FixtureAsync();
        await CancelDiseaseOkAsync(f.S.Physician, f.D1.ToString(), f.P1.ToString(), f.E1.ToString(), f.D1V2.ToString());

        AssertRejected(await TryAsync(App, f.S.Tenant.Id, (sql, new Dictionary<string, object?>())), sql, Privilege);
        Assert.Equal(1, await CancellationRowsAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-406-4")]
    public async Task DZ31_REQ406_4_the_trigger_refuses_a_cancellation_pointing_to_a_version_that_is_not_the_latest()
    {
        var f = await FixtureAsync();
        AssertRejected(await TryAsync(App, f.S.Tenant.Id, (Insert, Values(f, ("v", f.D1V1), ("n", 1)))), "最新でない版の取消", "ZR");
    }

    [Theory]
    [Trait("Req", "REQ-406-3")]
    [InlineData("outcome")]
    [InlineData("updated")]
    [InlineData("corrected")]
    public async Task DZ31_REQ406_3_the_trigger_refuses_a_new_version_on_a_cancelled_disease(string changeKind)
    {
        var f = await FixtureAsync();
        await CancelDiseaseOkAsync(f.S.Physician, f.D1.ToString(), f.P1.ToString(), f.E1.ToString(), f.D1V2.ToString());
        var content = (Guid)(await ScalarAdminAsync("SELECT content_id FROM orders.disease_version WHERE id = @v", ("v", f.D1V2)))!;
        var finalizedBy = (Guid)(await ScalarAdminAsync("SELECT finalized_by FROM orders.disease_version WHERE id = @v", ("v", f.D1V2)))!;
        var demographics = await ScalarAdminAsync("SELECT patient_demographics_version FROM orders.disease_version WHERE id = @v", ("v", f.D1V2));

        // 版の中身は前の版と同じ中身を指す（中身の CHECK でなくトリガーで拒まれることを見るため、版の連なりとしては正しい行にする）
        var insertVersion = """
            INSERT INTO orders.disease_version (id, tenant_id, disease_id, patient_id, version_number, supersedes_version_id, supersedes_version_number,
                                                change_kind, correction_reason, content_id, encounter_id, finalized_by, finalized_at, finalize_request_id,
                                                patient_demographics_version)
            VALUES (gen_random_uuid(), @t, @d, @p, 3, @prev, 2, @kind, @why, @c, @e, @by, now(), gen_random_uuid(), @demo)
            """;
        var error = await TryAsync(App, f.S.Tenant.Id, (insertVersion, new Dictionary<string, object?>
        {
            ["t"] = f.S.Tenant.Id, ["d"] = f.D1, ["p"] = f.P1, ["prev"] = f.D1V2, ["kind"] = changeKind, ["why"] = changeKind == "corrected" ? "架空の訂正理由" : null,
            ["c"] = content, ["e"] = f.E1, ["by"] = finalizedBy, ["demo"] = demographics,
        }));
        AssertRejected(error, $"取消の後の {changeKind} の版", "ZR", Unique);
        Assert.NotEqual(Unique, error!.SqlState); // 中身の重なりでなく、取消のトリガーで拒まれること（Unique は列の形の合わせ込みの失敗を見分けるため）
        Assert.Equal(2, await VersionsOfDiseaseAsync(f.D1.ToString()));
    }

    [Fact]
    [Trait("Req", "REQ-406-3")]
    public async Task DZ31_the_app_role_gets_no_execute_on_a_new_orders_function()
    {
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'orders' AND p.proname ILIKE '%cancel%' AND has_function_privilege('zero_app', p.oid, 'EXECUTE')
            """, admin);
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(Ct))!);
    }
    /// <summary>OrdersModule の定数（15.3 の DiseaseLockPrefix・DiseaseLockSeed）。まだ型にないので名前で探す（内部の定数）。</summary>
    private static object OrdersConstant(string name) =>
        typeof(Zero.Modules.Orders.OrdersModule).GetField(name, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(null)
        ?? throw new Xunit.Sdk.XunitException($"OrdersModule.{name} がない（15.3：鍵の前置きと種を OrdersModule の定数に移し、移行の SQL とアプリの両方がそこから式を組む）");

    [Fact]
    [Trait("Req", "REQ-406-3")]
    [Trait("Req", "REQ-406-4")]
    public async Task DZ31_REQ406_3_4_the_triggers_and_the_cancel_api_take_the_same_patient_disease_lock_built_from_the_OrdersModule_constants()
    {
        // 鍵の値は 6.0 の今の鍵（前置き orders.patient-diseases:、種 0）のまま定数に移す（15.3）。値が変わると、移す前後の版を足す操作と鍵が分かれる
        var prefix = (string)OrdersConstant("DiseaseLockPrefix");
        var seed = Convert.ToInt64(OrdersConstant("DiseaseLockSeed"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("orders.patient-diseases:", prefix);
        Assert.Equal(0L, seed);

        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;
        const string LockTimeout = "SET LOCAL lock_timeout = '1s'";
        var none = new Dictionary<string, object?>();
        var nextVersion = """
            INSERT INTO orders.disease_version (id, tenant_id, disease_id, patient_id, version_number, supersedes_version_id, supersedes_version_number,
                                                change_kind, correction_reason, content_id, encounter_id, finalized_by, finalized_at, finalize_request_id,
                                                patient_demographics_version)
            SELECT gen_random_uuid(), tenant_id, disease_id, patient_id, 2, id, 1, 'updated', NULL, content_id, encounter_id, finalized_by, now(), gen_random_uuid(),
                   patient_demographics_version
            FROM orders.disease_version WHERE id = @v
            """;

        // 比べの土台：鍵を握っていなければ、取消の行は待たずに入る
        Assert.Null(await TryAsync(App, t, (LockTimeout, none), (Insert, Values(f))));

        // 定数から組んだ鍵（P1）を別の接続で握る
        await using var holder = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await holder.OpenAsync(Ct);
        var tx = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(@prefix || @t || ':' || @p, @seed))", holder, tx))
        {
            hold.Parameters.AddWithValue("prefix", prefix);
            hold.Parameters.AddWithValue("t", t.ToString());
            hold.Parameters.AddWithValue("p", f.P1.ToString());
            hold.Parameters.AddWithValue("seed", seed);
            await hold.ExecuteScalarAsync(Ct);
        }

        // 取消のトリガーと版のトリガーは、同じ鍵で待つ（lock_timeout で 55P03）
        AssertRejected(await TryAsync(App, t, (LockTimeout, none), (Insert, Values(f))), "鍵を握っている間の取消の行（トリガーが同じ鍵を取る）", "55P03");
        AssertRejected(await TryAsync(App, t, (LockTimeout, none), (nextVersion, new Dictionary<string, object?> { ["v"] = f.D1bV1 })),
            "鍵を握っている間の版の行（トリガーが同じ鍵を取る）", "55P03");
        // 別の患者（P1'）の鍵は別：待たずに入る（鍵が患者ごとであること）
        Assert.Null(await TryAsync(App, t, (LockTimeout, none), (Insert, Values(f, ("d", f.D2), ("p", f.P2), ("v", f.D2V1), ("n", 1), ("e", f.E2)))));

        // アプリの取消（15.5.1 の手順4）も同じ鍵で待ち、鍵を放すと進む
        var cancelling = CancelDiseaseAsync(f.S.Physician, f.D1.ToString(), f.P1.ToString(), f.E1.ToString(), f.D1V2.ToString());
        // 固定の時間でなく、取消が holder の鍵で待ちに入ったことを DB で見る（#714。混むと、鍵に届く前でも「終わっていない」で通ってしまう）
        var until = DateTime.UtcNow.AddSeconds(60);
        while (await CountAsync("SELECT count(*) FROM pg_stat_activity a WHERE a.datname = current_database() AND @p = ANY(pg_blocking_pids(a.pid))", ("p", holder.ProcessID)) == 0)
        {
            Assert.False(cancelling.IsCompleted, "取消の API が、定数から組んだ患者の病名の鍵で待たない");
            Assert.True(DateTime.UtcNow < until, "取消の API が、定数から組んだ患者の病名の鍵の待ちに入らない");
            await Task.Delay(20, Ct);
        }

        await tx.RollbackAsync(Ct);
        var response = await cancelling;
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }
}
