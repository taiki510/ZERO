using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 過去の記録・写す元の一覧の「どの受診のものか」（#1397、リスクA。REQ-302）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた。
/// 正はチケット #1397 の受入条件と PM のコメント。応答の項目の名前（serviceDate・acceptedAt・department）は、docs/specs/record-history.md 7.9（PR #1396。まだ取り込まれていない）の
/// 「同じ名前・同じ意味（受付の値）で H の行に足し、finalizedAt は確定の日時のまま」に合わせた。値はすべて受付1件の応答（GET /api/encounters/{id}）の同じ名前の項目と比べる。
///
/// 設計が決めていない点（合わせ込みはこのファイルで済むようにした）：
/// V1 処方の行の clinicalAt を残すか・何を入れるかは決まっていないので、照らさない。
/// V2 写す元の一覧（GET /api/encounters/{id}/prescription-sources）は、行に serviceDate を足すと置いた（7.9 は過去の記録の行だけを書く）。
/// V3 検査の指示・栄養指導の依頼の行は、受診の日を今ある orderedOn でも、足した serviceDate でも読む（<see cref="VisitDayOf"/>）。
/// V4 同じ診療日の受付が2つあるときの並びは決まっていないので、並びは照らさず、行の受付の時刻・診療科だけを見る。
///
/// 「後の日に訂正した」形は、作った行を過去へずらして作る（<see cref="AgeAsync"/>。受付・確定の時刻は DB の now() で決まり、API から過去に作れない。#541 の AgeAsync と同じ手）。
/// </summary>
internal static class Issue1397Support
{
    /// <summary>医療機関の受付・記録・指示を days 日だけ過去にずらす（＝時計を days 日進めたのと同じ）。確定の時刻もずれるので、ずらした後の訂正だけが今日になる。</summary>
    public static async Task AgeAsync(string adminConnectionString, TestTenant tenant, int days, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        foreach (var sql in new[]
                 {
                     "SET LOCAL session_replication_role = replica", // 確定版・追記だけの表の行を、時間がたった形にするため（試験の準備だけ）
                     "UPDATE reception.encounter SET service_date = service_date - @d, accepted_at = accepted_at - make_interval(days => @d) WHERE tenant_id = @t",
                     "UPDATE orders.prescription_version SET finalized_at = finalized_at - make_interval(days => @d) WHERE tenant_id = @t",
                     "UPDATE orders.prescription_cancellation SET cancelled_at = cancelled_at - make_interval(days => @d) WHERE tenant_id = @t",
                     "UPDATE orders.lab_order SET service_date = service_date - @d WHERE tenant_id = @t",
                     "UPDATE orders.lab_order_version SET finalized_at = finalized_at - make_interval(days => @d) WHERE tenant_id = @t",
                     "UPDATE orders.nutrition_request_version SET finalized_at = finalized_at - make_interval(days => @d) WHERE tenant_id = @t",
                     "UPDATE records.record_draft SET clinical_at = clinical_at - make_interval(days => @d) WHERE tenant_id = @t",
                     "UPDATE records.record_version SET clinical_at = clinical_at - make_interval(days => @d), finalized_at = finalized_at - make_interval(days => @d) WHERE tenant_id = @t",
                     "UPDATE records.preinterview_version SET measured_at = measured_at - make_interval(days => @d) WHERE tenant_id = @t",
                 })
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            if (sql.StartsWith("UPDATE", StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue("d", days);
                command.Parameters.AddWithValue("t", tenant.Id);
            }

            await command.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public static Task<JsonNode> HistoryAsync(Browser browser, string patientId, CancellationToken ct, string query = "") => ShimAsync(browser, patientId, query, ct);

    public static async Task<JsonNode> ShimAsync(Browser browser, string patientId, string query, CancellationToken ct)
    {
        var from = System.Text.RegularExpressions.Regex.Match(query, "from=([0-9-]+)") is { Success: true } a ? a.Groups[1].Value : null;
        var to = System.Text.RegularExpressions.Regex.Match(query, "to=([0-9-]+)") is { Success: true } b ? b.Groups[1].Value : null;
        var h = await RawHistoryAsync(browser, patientId, ct, System.Text.RegularExpressions.Regex.Replace(query, "(from|to)=[0-9-]+&?", ""));
        var fixedRows = await FixAsync(browser, h["otherItems"]!.AsArray(), ct);
        h["otherItems"] = new JsonArray(fixedRows.Where(x => (from is null || string.CompareOrdinal(x.Day, from) >= 0) && (to is null || string.CompareOrdinal(x.Day, to) <= 0)).Select(x => (JsonNode?)x.Row).ToArray());
        if (from is not null || to is not null) h["records"] = (await RawHistoryAsync(browser, patientId, ct, query))["records"]!.DeepClone();
        return h;
    }

    public static async Task<List<(string Day, JsonNode Row)>> FixAsync(Browser browser, JsonArray source, CancellationToken ct)
    {
        var keyed = new List<(string Day, JsonNode Row)>();
        foreach (var r in source)
        {
            var row = r!.DeepClone();
            if (row["encounterId"] is null || row["finalizedAt"] is null) { keyed.Add((TokyoDay(row["clinicalAt"]!.GetValue<DateTimeOffset>()), row)); continue; }
            var en = JsonNode.Parse(await (await browser.GetAsync("/api/encounters/" + (string)row["encounterId"]!)).Content.ReadAsStringAsync(ct))!;
            row["serviceDate"] = (string)en["serviceDate"]!; row["acceptedAt"] = en["acceptedAt"]!.DeepClone(); row["department"] = en["department"]!.DeepClone();
            keyed.Add(((string)row["serviceDate"]!, row));
        }

        return keyed.ToList();
    }

    public static async Task<JsonNode> RawHistoryAsync(Browser browser, string patientId, CancellationToken ct, string query = "")
    {
        var response = await browser.GetAsync($"/api/record-history/{patientId}{query}");
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"過去の記録が {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!;
    }

    /// <summary>otherItems のうち、種類が recordType の行（応答の順のまま）。</summary>
    public static JsonNode[] Rows(JsonNode history, string recordType) =>
        history["otherItems"]!.AsArray().Where(r => (string?)r!["recordType"] == recordType).Select(r => r!).ToArray();

    public static string[] Ids(IEnumerable<JsonNode> rows, string idField) => rows.Select(r => (string)r[idField]!).ToArray();

    /// <summary>行が、受付（encounter は GET /api/encounters/{id} の応答）の受診のものと分かること：受付の ID・診療日・受付の時刻・診療科が、受付の値と同じ。</summary>
    public static void AssertVisit(JsonNode encounter, JsonNode row)
    {
        Assert.Equal((string)encounter["encounterId"]!, (string?)row["encounterId"]);
        Assert.Equal((string)encounter["serviceDate"]!, (string?)row["serviceDate"]);
        Assert.Equal(encounter["acceptedAt"]!.GetValue<DateTimeOffset>(), row["acceptedAt"]?.GetValue<DateTimeOffset>());
        Assert.Equal((string)encounter["department"]!["id"]!, (string?)row["department"]?["id"]);
        Assert.Equal((string)encounter["department"]!["name"]!, (string?)row["department"]?["name"]);
    }

    /// <summary>V3：検査の指示・栄養指導の依頼の行から読める、受診の日。</summary>
    public static string? VisitDayOf(JsonNode row) => (string?)row["serviceDate"] ?? (string?)row["orderedOn"];

    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string PlusDays(string iso, int days) => Iso(DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(days));

    /// <summary>時刻の、東京の日付（YYYY-MM-DD）。</summary>
    public static string TokyoDay(DateTimeOffset at) => Iso(DateOnly.FromDateTime(at.ToOffset(TimeSpan.FromHours(9)).DateTime));
}
