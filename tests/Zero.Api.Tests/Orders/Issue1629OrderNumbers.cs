using System.Globalization;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査の依頼番号（#1629、リスクA、ADR-0068）の受入試験の共通の道具。実装より先に qa が、実装者とは独立に書いた（実装前の受入テスト）。
/// 設計は docs/specs/specimen-collection.md の 3.1・4.4.1・4.4.2・8・11.1・12節（実装の分け方の1つ目「番号」）。Orders の型は参照せず、HTTP の形・DB の表・書き出しのファイルだけを使う。
///
/// 番号は「医療機関ごとの連番の本体 × 10 ＋ 検査用の数字（Damm 方式）」。文字の形は K ＋ 7桁（足りなければ先頭に 0、7桁を超えたら桁が増える）。
/// 実装の計算をなぞらないよう、Damm の表（H. M. Damm, 2004 の位数10の準群）はここに独立に持つ。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す）：
/// N1 API の応答の orderNumber（5.1）を、分け方の1つ目と2つ目のどちらの PR で足すかは書かれていない。ここでは要求せず、番号は DB の表から読む。
/// N2 書き出しのファイルの名前と項目は決まっていないので、今ある表に倣って orders/lab_order_number.ndjson（labOrderId・number・issuedAt）と
///    orders/lab_order_number_counter.ndjson（lastBody）とした（Issue1629OrderNumberExportTests）。番号が JSON の数か文字かは問わない。
/// N3 確定の途中で DB が失敗したときの応答の形は問わない（版・番号・連番のどれも残らないことだけを見る）。
/// </summary>
internal static class Issue1629OrderNumbers
{
    /// <summary>7桁で書ける最大の本体（検査用の数字を足して7桁）。次の本体から8桁になる。</summary>
    public const long LastSevenDigitBody = 999_999;

    /// <summary>本体の上限（9桁。番号は10桁）。</summary>
    public const long LastBody = 999_999_999;

    private static readonly int[][] Damm =
    [
        [0, 3, 1, 7, 5, 9, 8, 6, 4, 2], [7, 0, 9, 2, 1, 5, 4, 8, 6, 3], [4, 2, 0, 6, 8, 7, 1, 3, 5, 9], [1, 7, 5, 0, 9, 8, 3, 4, 2, 6], [6, 1, 2, 3, 0, 4, 5, 9, 7, 8],
        [3, 6, 7, 4, 2, 0, 9, 5, 8, 1], [5, 8, 6, 9, 7, 2, 0, 1, 3, 4], [8, 9, 4, 5, 3, 6, 2, 0, 1, 7], [9, 4, 3, 8, 6, 1, 7, 2, 0, 5], [2, 5, 8, 1, 4, 3, 6, 7, 9, 0],
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static int Interim(long value) => value.ToString(CultureInfo.InvariantCulture).Aggregate(0, (interim, c) => Damm[interim][c - '0']);

    public static bool IsValid(long number) => number >= 0 && Interim(number) == 0;

    /// <summary>連番の本体から番号。</summary>
    public static long OfBody(long body) => (body * 10) + Interim(body);

    /// <summary>番号の文字の形（3.1）。</summary>
    public static string Text(long number) => "K" + number.ToString("D7", CultureInfo.InvariantCulture);

    public static string TextOfBody(long body) => Text(OfBody(body));

    /// <summary>検査用の数字だけを変えた、合わない番号。</summary>
    public static long WrongCheckDigit(long number) => ((number / 10) * 10) + (((number % 10) + 1) % 10);

    // ---------- DB から読む（管理用の接続） ----------

    private static async Task<object?> ScalarAsync(TestDatabase db, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(db.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return await command.ExecuteScalarAsync(Ct) is var result && result is DBNull ? null : result;
    }

    public static async Task<long?> FindAsync(TestDatabase db, string labOrderId) =>
        (long?)await ScalarAsync(db, "SELECT number FROM orders.lab_order_number WHERE lab_order_id = @o", ("o", Guid.Parse(labOrderId)));

    /// <summary>指示の番号の文字の形。番号がなければ落とす。</summary>
    public static async Task<string> TextOfAsync(TestDatabase db, string labOrderId) =>
        Text(await FindAsync(db, labOrderId) ?? throw new InvalidOperationException("確定した指示に番号がない"));

    /// <summary>医療機関の番号（小さい順）。</summary>
    public static async Task<long[]> AllAsync(TestDatabase db, Guid tenantId) =>
        (long[])(await ScalarAsync(db, "SELECT coalesce(array_agg(number ORDER BY number), '{}') FROM orders.lab_order_number WHERE tenant_id = @t", ("t", tenantId)))!;

    /// <summary>医療機関の連番（行がなければ null）。</summary>
    public static async Task<long?> CounterAsync(TestDatabase db, Guid tenantId) =>
        (long?)await ScalarAsync(db, "SELECT last_body FROM orders.lab_order_number_counter WHERE tenant_id = @t", ("t", tenantId));

    /// <summary>番号の行の全部の列（書き換わっていないことを比べるため）。</summary>
    public static async Task<string?> RowAsync(TestDatabase db, string labOrderId) =>
        (string?)await ScalarAsync(db, "SELECT to_jsonb(n)::text FROM orders.lab_order_number n WHERE lab_order_id = @o", ("o", Guid.Parse(labOrderId)));

    /// <summary>
    /// 医療機関の番号の不変条件（3.1・8節）：本体が1から欠けずに続き、どの番号も検査用の数字が合い、連番が本体の最大（＝行の数）と同じで、
    /// 番号のある指示が、確定した版のある指示（取消を含む）とちょうど同じ。
    /// </summary>
    public static async Task AssertContiguousAsync(TestDatabase db, Guid tenantId, int expected)
    {
        Assert.Equal(Enumerable.Range(1, expected).Select(b => OfBody(b)), await AllAsync(db, tenantId));
        Assert.Equal(expected == 0 ? null : expected, await CounterAsync(db, tenantId));
        Assert.Equal(0L, await ScalarAsync(db, """
            SELECT count(*) FROM (SELECT DISTINCT lab_order_id FROM orders.lab_order_version WHERE tenant_id = @t) v
            FULL JOIN (SELECT lab_order_id FROM orders.lab_order_number WHERE tenant_id = @t) n USING (lab_order_id)
            WHERE v.lab_order_id IS NULL OR n.lab_order_id IS NULL
            """, ("t", tenantId)));
    }
}
