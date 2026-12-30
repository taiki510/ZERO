using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 管理栄養士の一覧の (e)「?date= の日に確定した生きている記録が結び付いている」だけで出る日（#929、NG-9。設計メモ docs/specs/nutrition-records.md 6.8）。
/// #538 の試験は受け付けと確定が同じ日で、(c)「その日に受け付けた」と (e) を見分けられなかった。受け付け・確定の時刻は API から過去に作れないので、
/// 管理用の接続で時刻だけを過去にずらす（Issue1397Support.AgeAsync と同じ手。試験の準備だけ）。
/// </summary>
[Trait("Issue", "929")]
public sealed class Issue929NutritionWorklistDayTests : Issue538NutritionRecordTestBase
{
    private async Task AgeAsync(string sql, string id, int days)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var replica = new NpgsqlCommand("SET LOCAL session_replication_role = replica", connection, tx)) await replica.ExecuteNonQueryAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection, tx);
        command.Parameters.AddWithValue("d", days);
        command.Parameters.AddWithValue("i", Guid.Parse(id));
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        await tx.CommitAsync(Ct);
    }

    private Task AgeAcceptanceAsync(string requestId, int days) =>
        AgeAsync("UPDATE orders.nutrition_request_acceptance SET accepted_at = accepted_at - make_interval(days => @d) WHERE nutrition_request_id = @i", requestId, days);

    private Task AgeFinalizationAsync(string versionId, int days) =>
        AgeAsync("UPDATE records.record_version SET finalized_at = finalized_at - make_interval(days => @d) WHERE id = @i", versionId, days);

    private static async Task<string?> StateOnAsync(NgCtx c, DateOnly day, string requestId) =>
        (string?)RequestRow(await WorklistOkAsync(c.Dietitian, Iso(day)), requestId)?["record"]?["state"];

    [Fact]
    [Trait("Req", "M3-09")]
    [Trait("Hazard", "HZ-512")]
    public async Task NG9_HZ512_a_request_finalized_on_another_day_than_its_acceptance_is_on_the_list_of_both_days_and_of_no_other_day()
    {
        var c = await NgSetUpAsync();
        var today = await ServerTodayAsync(c.S.Clerk);

        // 甲：3日前に受け付け、今日確定。乙：3日前に受け付け、昨日確定（今日の一覧に出ない）。丙（別の患者）：3日前に受け付け、記録なし
        var (finalizedToday, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：今日確定する依頼");
        var (finalizedYesterday, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：昨日確定した依頼");
        var (open, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P2, c.E2, "架空の目的：記録のない依頼");
        var (record, version) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, finalizedToday);
        var (_, yesterdayVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, finalizedYesterday);
        foreach (var request in new[] { finalizedToday, finalizedYesterday, open }) await AgeAcceptanceAsync(request, 3);
        await AgeFinalizationAsync(yesterdayVersion, 1);

        foreach (var (day, first, second) in new (int, string?, string?)[]
                 {
                     (-4, null, null),
                     (-3, "finalized", "finalized"), // (c) 受け付けた日
                     (-2, null, null),
                     (-1, null, "finalized"),        // 乙は (e) だけ
                     (0, "finalized", null),         // 甲は (e) だけ
                     (1, null, null),
                 })
        {
            var date = today.AddDays(day);
            Assert.True(first == await StateOnAsync(c, date, finalizedToday), $"今日確定した依頼が、{day} 日の一覧で {first ?? "出ない"} でない");
            Assert.True(second == await StateOnAsync(c, date, finalizedYesterday), $"昨日確定した依頼が、{day} 日の一覧で {second ?? "出ない"} でない");
            Assert.True(await StateOnAsync(c, date, open) == "none", $"記録のない依頼が、{day} 日の一覧に「記録がまだ」で出ない"); // (b) は日付によらない
        }

        // (e) の行も、その依頼の患者のもので、件数と確定の時刻が入る
        var row = RequestRow(await WorklistOkAsync(c.Dietitian, Iso(today)), finalizedToday)!;
        Assert.Equal(c.P1, (string)row["patient"]!["patientId"]!);
        Assert.Equal(1, (int)row["record"]!["finalizedCount"]!);
        Assert.NotNull(row["record"]!["lastFinalizedAt"]);

        // 確定した記録を取消すと (e) では出ず、(b)「記録がまだ」に戻る（生きている記録だけを数える）
        await VoidNgOkAsync(c.Dietitian, record, c.P1, c.E1, version);
        Assert.Equal("none", await StateOnAsync(c, today, finalizedToday));
        Assert.Equal("none", await StateOnAsync(c, today.AddDays(1), finalizedToday));
    }

    [Fact]
    [Trait("Req", "M3-09")]
    public async Task NG9_a_correction_finalized_on_a_later_day_brings_the_request_back_only_to_the_list_of_that_day()
    {
        // 3日前に受け付け、昨日確定し、今日訂正した：昨日と今日の一覧に出る（どの版の確定でも、その日の仕事に入る）。明日は出ない
        var c = await NgSetUpAsync();
        var today = await ServerTodayAsync(c.S.Clerk);
        var (request, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (record, version) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, request);
        await AgeAcceptanceAsync(request, 3);
        await AgeFinalizationAsync(version, 1);
        Assert.Null(await StateOnAsync(c, today, request));

        await CorrectNgOkAsync(c.Dietitian, record, c.P1, c.E1, version);

        Assert.Equal("finalized", await StateOnAsync(c, today, request));
        Assert.Equal("finalized", await StateOnAsync(c, today.AddDays(-1), request));
        Assert.Null(await StateOnAsync(c, today.AddDays(-2), request));
        Assert.Null(await StateOnAsync(c, today.AddDays(1), request));
        JsonNode row = RequestRow(await WorklistOkAsync(c.Dietitian, Iso(today)), request)!;
        Assert.Equal(1, (int)row["record"]!["finalizedCount"]!); // 訂正の版を別の記録と数えない
    }
}
