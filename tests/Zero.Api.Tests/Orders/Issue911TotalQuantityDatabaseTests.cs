using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 投与総量（#911、M3-12b、リスクA）の DB の守りの受入試験。実装より先に qa が、実装者とは独立に書いた。
/// 受入条件（docs/specs/prescription-slips.md）：
/// PS-43 の DB の側（投与総量の単位でない単位・桁を超える値・片方だけの投与総量の行・内服の薬の投与総量を、実行用の接続の直接の INSERT でも拒む。5.3 の CHECK と外部キー）、
/// PS-41 の DB の側（orders.drug_total_unit の UPDATE・DELETE・TRUNCATE が所有者でも拒まれる。5.1・5.2）、
/// 5.1（zero_app は drug_total_unit に SELECT だけ）・5節の冒頭（tenant_id と行単位のセキュリティ）・5.2 の表の CHECK。
/// SQLSTATE：CHECK 23514、外部キー 23503、一意 23505、権限 42501、マスタの書き換えの拒否 ZR002（prescriptions.md 3.2 の orders.master_row_immutable()）、
/// 指している表がある TRUNCATE の拒否 0A000（PostgreSQL の外部キーの検査）。
/// PostgreSQL は NOT NULL・CHECK → 一意 → 外部キーの順に確かめる（lessons の「試験」）ので、CHECK に当たる行は外部キーを満たす値で作ってある。
/// 推測した点：5.3 の CHECK 「揃っているか、すべてないか」の名前は照らさない（SQLSTATE だけを見る）。
/// </summary>
[Trait("Issue", "911")]
public sealed class Issue911TotalQuantityDatabaseTests : Issue911TotalQuantityTestBase
{
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Unique = "23505";
    private const string Privilege = "42501";
    private static readonly string[] TruncateRefused = ["0A000", "ZR002"]; // 外部キーの検査か、TRUNCATE を拒むトリガー

    private string App => Root.Database.ConnectionString;

    private string Owner => Root.Database.OwnerConnectionString;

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
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e;
        }
        finally
        {
            await tx.RollbackAsync(Ct); // どの試験も行を残さない
        }
    }

    private sealed record Fixture(Setup S, MasterIds Old, MasterIds New, Guid UnreferencedContent);

    /// <summary>
    /// 古い版（投与総量の単位なし）と今の版（あり）の試験のマスタ、処方の下書き（API）と、下書きも版も指していない揃っていない中身（行を足す先。ZR003 に当たらない）を用意する。
    /// </summary>
    private async Task<Fixture> FixtureAsync()
    {
        var s = await SetUpReceptionAsync();
        var old = await SeedTotalMastersAsync(s.Tenant, "2026.12.3", withTotalUnits: false);
        var current = await SeedTotalMastersAsync(s.Tenant, "2026.12.4");
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var encounter = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var (rx, _) = await CreateRxOkAsync(s.Physician, encounter, patient.Id);
        var content = (Guid)(await ScalarAdminAsync("""
            INSERT INTO orders.prescription_content (id, tenant_id, prescription_id, patient_id, dispensing, complete, created_at, created_by)
            VALUES (gen_random_uuid(), @t, @rx, @p, 'outside', false, now(), @by) RETURNING id
            """, ("t", s.Tenant.Id), ("rx", Guid.Parse(rx)), ("p", Guid.Parse(patient.Id)), ("by", s.PhysicianStaff.StaffId)))!;
        return new Fixture(s, old, current, content);
    }

    private const string InsertLine = """
        INSERT INTO orders.prescription_line (tenant_id, content_id, content_complete, line_no, drug_release_id, drug_code, drug_name, note,
            total_amount, total_unit, total_unit_decimals)
        VALUES (@t, @c, false, 1, @r, @drug, '架空の薬', '', @amount, @unit, @decimals)
        """;

    private Task<PostgresException?> InsertLineAsync(Fixture f, Guid release, string drug, decimal? amount, string? unit, int? decimals) =>
        TryAsync(App, f.S.Tenant.Id, InsertLine, ("t", f.S.Tenant.Id), ("c", f.UnreferencedContent), ("r", release), ("drug", drug),
            ("amount", amount), ("unit", unit), ("decimals", decimals is null ? null : (short)decimals.Value));

    // ======================= PS-43：行の投与総量の CHECK と外部キー（5.3） =======================

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-114")]
    [InlineData(Insulin, "3", "kit", 0)]
    [InlineData(Ointment, "12.5", "g", 1)]
    [InlineData(Patch, "14", "sheet", 0)]
    public async Task PS43_db_the_app_connection_can_insert_a_line_whose_total_unit_and_decimals_are_a_total_unit_of_its_drug(string drug, string amount, string unit, int decimals)
    {
        // 拒む試験が、別の理由（列がない・権限・行単位のセキュリティ）で拒まれているのでないことの確かめ
        var f = await FixtureAsync();
        Assert.Null(await InsertLineAsync(f, f.New.DrugRelease, drug, decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), unit, decimals));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    public async Task PS43_db_a_line_with_all_three_total_columns_null_is_accepted_for_both_an_injection_and_an_oral_drug()
    {
        // 3つの列が NULL の行は、どの CHECK も満たし、外部キーを確かめない（5.3。既存の行も同じ形。「要る」の判定はアプリが持つ）
        var f = await FixtureAsync();
        Assert.Null(await InsertLineAsync(f, f.New.DrugRelease, Insulin, null, null, null));
        Assert.Null(await InsertLineAsync(f, f.New.DrugRelease, DrugA, null, null, null));
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-402-2")]
    [Trait("Hazard", "HZ-114")]
    [InlineData(Insulin, "3", "unit", 0, ForeignKey)]     // 1回量の単位は投与総量の単位ではない
    [InlineData(Insulin, "3", "g", 1, ForeignKey)]        // 別の薬の投与総量の単位
    [InlineData(Insulin, "3", "kit", 1, ForeignKey)]      // 単位は合っているが桁がマスタと違う
    [InlineData(Ointment, "3", "g", 0, ForeignKey)]
    [InlineData(DrugA, "1", "kit", 0, ForeignKey)]        // 内服（投与総量の単位を持たない薬）
    [InlineData(DrugA, "1", "tablet", 1, ForeignKey)]
    [InlineData(Insulin, "1.5", "kit", 0, Check)]         // 桁を超える値（丸めない）
    [InlineData(Ointment, "12.55", "g", 1, Check)]
    [InlineData(Insulin, "0", "kit", 0, Check)]           // 正の数だけ
    [InlineData(Insulin, "-3", "kit", 0, Check)]
    [InlineData(Insulin, "3", null, null, Check)]         // 片方だけ（揃っているか、すべてないか）
    [InlineData(Insulin, null, "kit", 0, Check)]
    [InlineData(Insulin, null, null, 0, Check)]
    [InlineData(Insulin, "3", "kit", null, Check)]
    [InlineData(Insulin, null, "kit", null, Check)]
    public async Task PS43_db_the_app_connection_cannot_insert_a_total_outside_the_drugs_total_units_beyond_its_decimals_or_half_set(
        string drug, string? amount, string? unit, int? decimals, string sqlState)
    {
        var f = await FixtureAsync();
        var error = await InsertLineAsync(f, f.New.DrugRelease, drug, amount is null ? null : decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), unit, decimals);
        Assert.True(error is not null, "拒まれなかった");
        Assert.Equal(sqlState, error!.SqlState);
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS43_db_a_line_on_the_old_release_without_total_units_cannot_carry_a_total_even_for_insulin()
    {
        // 古い版（2026.12.3 にあたる）の薬の行には投与総量の単位がないので、古い版を指したままでは揃わない（3.4）
        var f = await FixtureAsync();
        var error = await InsertLineAsync(f, f.Old.DrugRelease, Insulin, 3m, "kit", 0);
        Assert.Equal(ForeignKey, error?.SqlState);
    }

    // ======================= orders.drug_total_unit（5.1・5.2。PS-41 の DB の側） =======================

    [Theory]
    [Trait("Req", "REQ-402-9")]
    [Trait("Hazard", "HZ-114")]
    [InlineData("UPDATE orders.drug_total_unit SET unit_label = '本' WHERE drug_code = 'ZXJ001'")]
    [InlineData("UPDATE orders.drug_total_unit SET decimals = 1 WHERE drug_code = 'ZXJ001'")]
    [InlineData("UPDATE orders.drug_total_unit SET unit_code = 'pen' WHERE drug_code = 'ZXJ001'")]
    [InlineData("DELETE FROM orders.drug_total_unit WHERE drug_code = 'ZXJ001'")]
    [InlineData("DELETE FROM orders.drug_total_unit")]
    [InlineData("TRUNCATE orders.drug_total_unit CASCADE")]
    public async Task PS41_even_the_owner_cannot_update_delete_or_truncate_a_loaded_total_unit_row_ZR002(string sql)
    {
        // TRUNCATE は CASCADE で当てる。処方の行がこの表を外部キー（5.3）で指すので、CASCADE なしの TRUNCATE は
        // トリガーより先に外部キーの検査（0A000）で拒まれ、トリガーが外れていても落ちない。CASCADE は外部キーでは止まらず
        // 指している表まで消すので、TRUNCATE を拒むトリガー（drug_total_unit_no_truncate）だけで止まる（Issue466 の DZ08 と同じ形）。
        var f = await FixtureAsync();
        var error = await TryAsync(Owner, f.S.Tenant.Id, sql);
        Assert.True(error is not null, $"拒まれなかった：{sql}");
        Assert.Equal("ZR002", error!.SqlState);
    }

    [Fact]
    [Trait("Req", "REQ-402-9")]
    public async Task PS41_even_the_owner_cannot_truncate_drug_total_unit_without_cascade_either()
    {
        // CASCADE なしの TRUNCATE も拒まれる。先に当たるのは外部キーの検査（0A000：指している表がある）で、
        // 外部キーがなくなってもトリガー（ZR002）が止める。どちらでも拒まれていれば足り、トリガーが効いていることは上の CASCADE の試験が確かめる。
        var f = await FixtureAsync();
        var error = await TryAsync(Owner, f.S.Tenant.Id, "TRUNCATE orders.drug_total_unit");
        Assert.True(error is not null, "拒まれなかった：TRUNCATE orders.drug_total_unit");
        Assert.Contains(error!.SqlState, TruncateRefused);
    }

    [Fact]
    [Trait("Req", "REQ-402-9")]
    public async Task PS41_the_app_role_can_only_select_from_drug_total_unit()
    {
        _ = await FixtureAsync(); // 移行を当てる
        Assert.True((bool)(await ScalarAdminAsync("SELECT has_table_privilege('zero_app_login', 'orders.drug_total_unit', 'SELECT')"))!);
        foreach (var privilege in new[] { "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER" })
            Assert.False((bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app_login', 'orders.drug_total_unit', '{privilege}')"))!, privilege);
        foreach (var privilege in new[] { "INSERT", "UPDATE" })
            Assert.False((bool)(await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app_login', 'orders.drug_total_unit', '{privilege}')"))!, $"列の {privilege}");
    }

    [Theory]
    [Trait("Req", "REQ-402-9")]
    [InlineData("INSERT INTO orders.drug_total_unit (tenant_id, release_id, drug_code, unit_code, unit_label, decimals) VALUES (@t, @r, 'ZXJ001', 'pen', 'ペン', 0)")]
    [InlineData("UPDATE orders.drug_total_unit SET unit_label = '本'")]
    [InlineData("DELETE FROM orders.drug_total_unit")]
    public async Task PS41_the_app_connection_cannot_write_drug_total_unit(string sql)
    {
        var f = await FixtureAsync();
        var error = await TryAsync(App, f.S.Tenant.Id, sql, ("t", f.S.Tenant.Id), ("r", f.New.DrugRelease));
        Assert.Equal(Privilege, error?.SqlState);
    }

    [Theory]
    [Trait("Req", "REQ-402-9")]
    [InlineData("ZXJ001", "pen", "ペン", 4, Check)]                    // 桁は 0〜3
    [InlineData("ZXJ001", "pen", "ペン", -1, Check)]
    [InlineData("ZXJ001", "pen", "", 0, Check)]                        // 表示名は 1〜20 文字
    [InlineData("ZXJ001", "pen", "あいうえおかきくけこさしすせそたちつてとな", 0, Check)]
    [InlineData("ZXJ001", "キット", "キット", 0, Check)]                // 符号は drug_unit.unit_code と同じ書式
    [InlineData("ZXJ001", "ki t", "キット", 0, Check)]
    [InlineData("ZX9999", "kit", "キット", 0, ForeignKey)]              // その版にない薬
    [InlineData("ZXJ001", "kit", "キット", 0, Unique)]                  // 同じ薬・同じ単位の2行目
    public async Task PS41_the_total_unit_master_rows_keep_the_code_label_decimals_and_drug_constraints(string drug, string unit, string label, int decimals, string sqlState)
    {
        var f = await FixtureAsync();
        var error = await TryAsync(Owner, f.S.Tenant.Id,
            "INSERT INTO orders.drug_total_unit (tenant_id, release_id, drug_code, unit_code, unit_label, decimals) VALUES (@t, @r, @d, @u, @l, @x)",
            ("t", f.S.Tenant.Id), ("r", f.New.DrugRelease), ("d", drug), ("u", unit), ("l", label), ("x", (short)decimals));
        Assert.True(error is not null, "拒まれなかった");
        Assert.Equal(sqlState, error!.SqlState);
    }

    [Fact]
    [Trait("Req", "REQ-402-9")]
    public async Task PS41_a_new_total_unit_row_within_the_constraints_is_accepted_by_the_owner()
    {
        var f = await FixtureAsync();
        Assert.Null(await TryAsync(Owner, f.S.Tenant.Id,
            "INSERT INTO orders.drug_total_unit (tenant_id, release_id, drug_code, unit_code, unit_label, decimals) VALUES (@t, @r, 'ZXJ001', 'pen', 'ペン', 0)",
            ("t", f.S.Tenant.Id), ("r", f.New.DrugRelease)));
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    public async Task PS41_drug_total_unit_is_isolated_per_tenant_with_forced_row_security()
    {
        // 5節の冒頭：tenant_id と行単位のセキュリティ（FORCE）。別の医療機関の文脈では、アプリの接続から行が見えない
        var f = await FixtureAsync();
        Assert.Equal(true, await ScalarAdminAsync("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'orders.drug_total_unit'::regclass"));
        Assert.Equal("uuid|NO", (string?)await ScalarAdminAsync("""
            SELECT data_type || '|' || is_nullable FROM information_schema.columns WHERE table_schema = 'orders' AND table_name = 'drug_total_unit' AND column_name = 'tenant_id'
            """));

        async Task<long> VisibleAsync(Guid tenant)
        {
            await using var connection = new NpgsqlConnection(App);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
            {
                set.Parameters.AddWithValue("t", tenant.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            await using var count = new NpgsqlCommand("SELECT count(*) FROM orders.drug_total_unit", connection, tx);
            return (long)(await count.ExecuteScalarAsync(Ct))!;
        }

        Assert.True(await VisibleAsync(f.S.Tenant.Id) > 0);
        Assert.Equal(0, await VisibleAsync(Guid.NewGuid()));
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        Assert.Equal(0, await VisibleAsync(other.Id));
    }
}
