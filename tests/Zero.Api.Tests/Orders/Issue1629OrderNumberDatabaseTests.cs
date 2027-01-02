using Npgsql;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Patients;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：依頼番号の DB の守り（SC-5 のうち番号の2つの表。採取・無効・取り違えの表は分け方の2つ目）と、検査用の数字の計算が
/// 3か所（orders の関数・patients の関数と患者番号・この試験の独立の計算）で同じであること、7桁から8桁に増える境目（SC-4）。実装より先に qa が書いた。
/// SQLSTATE：CHECK 23514、外部キー 23503、一意・主キー 23505、非NULL 23502、権限と行単位のセキュリティ 42501、追記だけの表のトリガー ZR005（検査結果の表と同じ関数。3節）。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1629")]
[Trait("Req", "REQ-411-2")]
public sealed class Issue1629OrderNumberDatabaseTests : Issue533LabResultTestBase
{
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Unique = "23505";
    private const string NotNull = "23502";
    private const string Privilege = "42501";
    private const string AppendOnly = "ZR005";

    /// <summary>医療機関を決めて1文を流し、拒まれたら SQLSTATE、通れば null。どちらでも取り消す。</summary>
    private static async Task<string?> StateAsync(string connectionString, Guid tenant, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await IsolationDb.BeginForAsync(connection, tenant.ToString());
        try
        {
            await IsolationDb.ExecAsync(connection, sql, tx, parameters);
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    [Fact]
    public async Task SC5_the_database_refuses_wrong_duplicated_and_out_of_range_numbers_and_numbers_for_another_clinics_order()
    {
        var c = await LrSetupAsync(); // O1・O2 が確定している
        var other = await LrSetupAsync("kakuu-02", "架空第二クリニック");
        var (order, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        // 3件目の番号だけを、追記だけのトリガーを止めて消し、番号のない確定した指示を作る（正しい行が通ることを対照にするため）
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_order_number WHERE lab_order_id = @o", ("o", Guid.Parse(order))));
        await using (var admin = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var tx = await admin.BeginTransactionAsync(Ct);
            await IsolationDb.ExecAsync(admin, "SET LOCAL session_replication_role = replica", tx);
            Assert.Equal(1, await IsolationDb.ExecAsync(admin, "DELETE FROM orders.lab_order_number WHERE lab_order_id = @o", tx, ("o", Guid.Parse(order))));
            await tx.CommitAsync(Ct);
        }

        Task<string?> Insert(string orderId, object number, Guid? tenant = null, string issuedAt = "now()") => StateAsync(Root.Database.ConnectionString, c.S.Tenant.Id,
            $"INSERT INTO orders.lab_order_number (tenant_id, lab_order_id, number, issued_at) VALUES (@t, @o, @n::bigint, {issuedAt})",
            ("t", tenant ?? c.S.Tenant.Id), ("o", Guid.Parse(orderId)), ("n", number));

        // 対照：正しい番号は、いちばん小さいものもいちばん大きいものも通る
        foreach (var body in new[] { 3, N.LastSevenDigitBody, N.LastSevenDigitBody + 1, N.LastBody }) Assert.Null(await Insert(order, N.OfBody(body)));

        Assert.Equal(Check, await Insert(order, N.WrongCheckDigit(N.OfBody(3))));
        Assert.Equal(Check, await Insert(order, 0L)); // 検査用の数字は合う（0）が、範囲の外
        Assert.Equal(Check, await Insert(order, N.OfBody(N.LastBody + 1))); // 11桁。検査用の数字は合う
        Assert.Equal(NotNull, await Insert(order, DBNull.Value));
        Assert.Equal(NotNull, await Insert(order, N.OfBody(3), issuedAt: "NULL"));
        Assert.Equal(Unique, await Insert(order, N.OfBody(1))); // O1 の番号
        Assert.Equal(Unique, await Insert(c.O1, N.OfBody(3))); // 1つの指示に2つ目
        Assert.Equal(ForeignKey, await Insert(other.O1, N.OfBody(3))); // 別の医療機関の指示
        Assert.Equal(ForeignKey, await Insert(Guid.NewGuid().ToString(), N.OfBody(3)));
        Assert.Equal(Privilege, await Insert(other.O1, N.OfBody(3), other.S.Tenant.Id)); // 別の医療機関の行として

        Assert.Null(await StateAsync(Root.Database.ConnectionString, c.S.Tenant.Id, "UPDATE orders.lab_order_number_counter SET last_body = last_body + 1"));
        Assert.Equal(Check, await StateAsync(Root.Database.ConnectionString, c.S.Tenant.Id, "UPDATE orders.lab_order_number_counter SET last_body = 0"));
        Assert.Equal(Unique, await StateAsync(Root.Database.ConnectionString, c.S.Tenant.Id, "INSERT INTO orders.lab_order_number_counter (tenant_id, last_body) VALUES (@t, 1)", ("t", c.S.Tenant.Id)));
        Assert.Equal(Privilege, await StateAsync(Root.Database.ConnectionString, c.S.Tenant.Id, "INSERT INTO orders.lab_order_number_counter (tenant_id, last_body) VALUES (@t, 1)", ("t", other.S.Tenant.Id)));
    }

    [Fact]
    public async Task SC5_numbers_can_be_added_but_never_changed_deleted_or_truncated_by_the_application_or_by_the_owner()
    {
        var c = await LrSetupAsync();
        var before = (await N.RowAsync(Root.Database, c.O1), await N.RowAsync(Root.Database, c.O2));
        string[] writes =
        [
            "UPDATE orders.lab_order_number SET number = 37 WHERE number = 13", "UPDATE orders.lab_order_number SET issued_at = now()",
            "DELETE FROM orders.lab_order_number", "TRUNCATE orders.lab_order_number",
        ];
        foreach (var sql in writes)
        {
            Assert.True(Privilege == await StateAsync(Root.Database.ConnectionString, c.S.Tenant.Id, sql), $"アプリの接続が権限で止まらない：{sql}");
            Assert.True(AppendOnly == await StateAsync(Root.Database.OwnerConnectionString, c.S.Tenant.Id, sql), $"所有者の接続がトリガーで止まらない：{sql}");
        }

        foreach (var sql in new[] { "DELETE FROM orders.lab_order_number_counter", "TRUNCATE orders.lab_order_number_counter" })
            Assert.Equal(Privilege, await StateAsync(Root.Database.ConnectionString, c.S.Tenant.Id, sql));
        Assert.Equal(before, (await N.RowAsync(Root.Database, c.O1), await N.RowAsync(Root.Database, c.O2)));
    }

    [Fact]
    [Trait("Req", "REQ-101-2")]
    public async Task SC4_the_check_digit_functions_of_both_schemas_and_the_patient_number_accept_exactly_the_same_numbers()
    {
        // 1桁から、7桁と8桁の境目、10桁の上限まで。どの範囲でも、合う番号は10個に1つ
        var ranges = new (long From, long To)[] { (0, 5_000), (9_999_000, 10_001_000), (99_999_500, 100_000_500), (9_999_999_000, 10_000_000_500) };
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        foreach (var (from, to) in ranges)
        {
            var expected = Enumerable.Range(0, (int)(to - from + 1)).Select(i => from + i).Where(N.IsValid).ToArray();
            Assert.InRange(expected.Length, (to - from) / 10, ((to - from) / 10) + 1);
            foreach (var schema in new[] { "orders", "patients" })
            {
                var accepted = (long[])(await IsolationDb.ScalarAsync(connection, $"SELECT array_agg(n ORDER BY n) FROM generate_series(@a, @b) n WHERE {schema}.damm_is_valid(n)", null, ("a", from), ("b", to)))!;
                Assert.Equal(expected, accepted);
            }

            // Damm の計算を Zero.Kernel に移しても、患者番号の振る舞いは変わらない（0 は患者番号にならない）
            Assert.Equal(expected.Where(n => n > 0), Enumerable.Range(0, (int)(to - from + 1)).Select(i => from + i)
                .Where(n => PatientNumber.TryParse(n.ToString(System.Globalization.CultureInfo.InvariantCulture), out _)));
        }
    }

    /// <summary>本体 999999（7桁）の次は 1000000（8桁）。その前後と10桁の上限の番号を、確定・DB・ファイルの照合（アプリの読み方）が同じに読む。</summary>
    [Fact]
    public async Task SC4_numbers_before_and_after_the_change_from_seven_to_eight_digits_and_at_the_ten_digit_limit_are_issued_and_read_back_from_a_file()
    {
        var c = await LrSetupAsync();
        var expected = new List<(string OrderId, long Body)>();
        foreach (var (startAfter, count) in new[] { (N.LastSevenDigitBody - 1, 3), (N.LastBody - 1, 1) })
        {
            Assert.Equal(1, await CountAsync("WITH u AS (UPDATE orders.lab_order_number_counter SET last_body = @b WHERE tenant_id = @t RETURNING 1) SELECT count(*) FROM u",
                ("b", startAfter), ("t", c.S.Tenant.Id)));
            for (var i = 1; i <= count; i++) expected.Add(((await FinalizedLabAsync(c.S, c.M, c.P1, c.E1)).LabOrderId, startAfter + i));
        }

        Assert.Equal([7, 8, 8, 10], expected.Select(e => N.TextOfBody(e.Body).Length - 1)); // 前提：境目をまたいでいる
        for (var i = 0; i < expected.Count; i++)
        {
            var (orderId, body) = expected[i];
            Assert.Equal(N.OfBody(body), await N.FindAsync(Root.Database, orderId));
            var imported = await ImportOkAsync(c.S.Clerk, File([R($"DG-{i}", N.TextOfBody(body), c.N1, c.Today)], batch: $"B-DG{i}"));
            Assert.True((int)imported["linkedCount"]! == 1, $"本体 {body} の番号で結び付かない：{await ReasonOfAsync(c, $"DG-{i}")}");
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_link l JOIN orders.lab_report r ON r.id = l.report_id WHERE r.accession_no = @a AND l.lab_order_id = @o",
                ("a", $"DG-{i}"), ("o", Guid.Parse(orderId))));
        }
    }
}
