using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using static Zero.Api.Tests.Orders.Issue1397Support;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 受診の日で並べ・切る決まり（#1397、リスクA。docs/specs/record-history.md 3節）のうち、受入テスト（Issue1397*AcceptanceTests）が照らしていないところ：
/// 200件の切り方、同じ日の2つの受付と同じ受付の2件の順、写した元の受診の日、受付が別の患者のもの・見えないとき。実装者が書いた。
/// </summary>
[Trait("Issue", "1397")]
public sealed class Issue1397VisitDateTests : Issue540Base
{
    private Task AgeAsync(TestTenant tenant, int days) => Issue1397Support.AgeAsync(Root.Database.AdminConnectionString, tenant, days, Ct);

    /// <summary>
    /// 確定した処方 rx と同じ受付に、処方を count 件足す（確定の時刻は rx の1秒後から1秒ずつ後。中身は rx のもの）。API で200件を作ると時間がかかるため、行を直に足す。
    /// 足した処方の ID を、確定した順に返す。
    /// </summary>
    private async Task<string[]> CloneRxAsync(string rx, int count)
    {
        var ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        foreach (var sql in new[]
                 {
                     "SET LOCAL session_replication_role = replica", // 試験の準備だけ（中身の行を共有するので、外部キーを通らない）
                     """
                     INSERT INTO orders.prescription
                     SELECT (jsonb_populate_record(p, jsonb_build_object('id', x.id, 'create_request_id', gen_random_uuid()))).*
                     FROM orders.prescription p, unnest(@ids) WITH ORDINALITY AS x(id, n) WHERE p.id = @rx
                     """,
                     """
                     INSERT INTO orders.prescription_version
                     SELECT (jsonb_populate_record(v, jsonb_build_object('id', gen_random_uuid(), 'prescription_id', x.id, 'finalize_request_id', gen_random_uuid(),
                                                                         'finalized_at', v.finalized_at + make_interval(secs => x.n)))).*
                     FROM orders.prescription_version v, unnest(@ids) WITH ORDINALITY AS x(id, n) WHERE v.prescription_id = @rx
                     """,
                 })
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            if (sql.StartsWith("INSERT", StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue("ids", ids);
                command.Parameters.AddWithValue("rx", Guid.Parse(rx));
                Assert.Equal(count, await command.ExecuteNonQueryAsync(Ct));
            }
            else
            {
                await command.ExecuteNonQueryAsync(Ct);
            }
        }

        await tx.CommitAsync(Ct);
        return ids.Select(i => i.ToString()).ToArray();
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Req", "REQ-302-5")]
    public async Task VR1_when_the_history_is_cut_at_200_rows_the_oldest_visits_go_first_even_if_one_of_them_was_corrected_today()
    {
        var (s, m, p, older, rxOlder, v1) = await OneFinalizedAsync("1.5");
        await AgeAsync(s.Tenant, 28);
        var previous = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        var (rxPrevious, _) = await FinalizedRxAsync(s, m, p, previous, "2");
        await AgeAsync(s.Tenant, 28);
        await CorrectOkAsync(s, m, rxOlder, p, older, v1, "3"); // 56日前の受診の処方を、今日訂正した

        // 前回の受診に199件：合わせて200件で、まだ切れない
        string[] ofPrevious = [rxPrevious, .. await CloneRxAsync(rxPrevious, 198)];
        var all = await HistoryAsync(s.Physician, p, Ct);
        Assert.False((bool)all["truncated"]!);
        Assert.Equal([.. ofPrevious, rxOlder], Ids(Rows(all, "prescription"), "prescriptionId"));

        // 前回の受診に201件（1件が集める側の上限から、もう1件が口の上限からもはみ出す）：いちばん古い受診の処方から落ち、前回の受診の中は最初に確定した順で切れる
        ofPrevious = [.. ofPrevious, .. await CloneRxAsync(ofPrevious[^1], 2)];
        var cut = await HistoryAsync(s.Physician, p, Ct);
        Assert.True((bool)cut["truncated"]!);
        Assert.Equal(ofPrevious.Take(200).ToArray(), Ids(Rows(cut, "prescription"), "prescriptionId"));
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Req", "REQ-403-1")]
    [Trait("Hazard", "HZ-136")]
    public async Task VR2_two_visits_on_one_day_are_ordered_by_accepted_time_and_two_prescriptions_of_one_visit_keep_their_first_finalized_order_after_corrections()
    {
        var (s, m, p, morning, rx1, v1) = await OneFinalizedAsync("1");
        var (rx2, _) = await FinalizedRxAsync(s, m, p, morning, "2");
        var later = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes)); // 同じ日の、後の受付
        var (rx3, v3) = await FinalizedRxAsync(s, m, p, later, "3");
        var (rx4, _) = await FinalizedRxAsync(s, m, p, later, "4");
        await AgeAsync(s.Tenant, 28);
        var today = await CreateOkAsync(s.Clerk, CreateBody(p, s));

        async Task AssertOrderAsync(string[] expected)
        {
            Assert.Equal(expected, Ids(Rows(await HistoryAsync(s.Physician, p, Ct), "prescription"), "prescriptionId"));
            Assert.Equal(expected, SourceIds(await SourcesOkAsync(s.Physician, today)));
        }

        await AssertOrderAsync([rx3, rx4, rx1, rx2]);
        await CorrectOkAsync(s, m, rx3, p, later, v3, "5");
        v1 = await CorrectOkAsync(s, m, rx1, p, morning, v1, "6"); // 先に確定した方を、後から訂正する
        await AssertOrderAsync([rx3, rx4, rx1, rx2]);
        // 取消した処方も、「取消を表示」のとき同じ場所に出る
        await CancelRxOkAsync(s.Physician, rx1, p, morning, v1);
        Assert.Equal([rx3, rx4, rx1, rx2], Ids(Rows(await HistoryAsync(s.Physician, p, Ct, "?includeVoided=true"), "prescription"), "prescriptionId"));
        await AssertOrderAsync([rx3, rx4, rx2]);
    }

    [Fact]
    [Trait("Req", "REQ-403-1")]
    public async Task VR3_the_copied_from_summary_shows_the_source_prescriptions_visit_and_its_correction_time_apart_in_every_list()
    {
        var (s, m, p) = await SetUpPatientAsync();
        var older = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes));
        var (rxOlder, v1) = await FinalizedRxAsync(s, m, p, older, "1.5");
        await AgeAsync(s.Tenant, 28);
        var today = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        var v2 = await CorrectOkAsync(s, m, rxOlder, p, older, v1, "3");
        var visit = await GetEncounterAsync(s.Clerk, older);
        var todayDay = (string)(await GetEncounterAsync(s.Clerk, today))["serviceDate"]!;

        void AssertSource(JsonNode? copiedFrom)
        {
            Assert.Equal((v2, 2), ((string)copiedFrom!["versionId"]!, (int)copiedFrom["versionNumber"]!));
            AssertVisitValues(visit, copiedFrom);
            Assert.Equal(todayDay, TokyoDay(copiedFrom["finalizedAt"]!.GetValue<DateTimeOffset>())); // 確定（訂正）の日時は今日のまま
        }

        var (rx, revision) = await CreateRxOkAsync(s.Physician, today, p, v2);
        AssertSource((await ListRxOkAsync(s.Physician, today))["myDrafts"]![0]!["copiedFrom"]);
        await FinalizeRxOkAsync(s.Physician, rx, p, today, revision);
        AssertSource((await ListRxOkAsync(s.Physician, today))["finalized"]![0]!["copiedFrom"]);
        var item = SourceItems(await SourcesOkAsync(s.Physician, today)).Single(i => (string)i!["prescriptionId"]! == rx)!;
        AssertSource(item["copiedFrom"]);
        Assert.Equal(todayDay, (string)item["serviceDate"]!); // 行そのものは、写した先（今日）の受診
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Hazard", "HZ-139")]
    public async Task VR4_a_cancelled_prescription_of_a_cancelled_visit_is_still_shown_under_that_visit_with_include_voided()
    {
        var (s, _, p, e, rx, v1) = await OneFinalizedAsync("1.5");
        await CancelRxOkAsync(s.Physician, rx, p, e, v1);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e, p, "架空の理由：受付の誤り")).StatusCode);

        var row = Assert.Single(Rows(await HistoryAsync(s.Physician, p, Ct, "?includeVoided=true"), "prescription"));

        Assert.Equal("cancelled", (string)row["status"]!);
        AssertVisit(await GetEncounterAsync(s.Clerk, e), row);
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Req", "REQ-403-4")]
    [Trait("Hazard", "HZ-113")]
    public async Task VR7_a_prescription_whose_visit_belongs_to_another_patient_or_cannot_be_seen_fails_the_whole_read_instead_of_showing_a_wrong_or_missing_visit()
    {
        // 処方の受付の列は、モジュールをまたぐので外部キーがない。壊れた行を直に作り、読む側の照らしだけで止まることを見る
        var (s, _, p1, e1, rx, _) = await OneFinalizedAsync("1.5");
        var p2 = (await RegisterOkAsync(s.Clerk, Person(2))).Id;
        var otherVisit = await CreateOkAsync(s.Clerk, CreateBody(p2, s, s.Diabetes));
        Assert.Equal([rx], SourceIds(await SourcesOkAsync(s.Physician, e1))); // 準備の確かめ：壊す前は出る

        foreach (var wrong in new[] { otherVisit, Guid.NewGuid().ToString() })
        {
            await PointToVisitAsync(rx, wrong);
            foreach (var response in new[] { await HistoryRxAsync(s.Physician, p1), await SourcesAsync(s.Physician, e1) })
            {
                Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
                var raw = await response.Content.ReadAsStringAsync(Ct);
                Assert.DoesNotContain(rx, raw, StringComparison.Ordinal);
                Assert.DoesNotContain(wrong, raw, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    [Trait("Req", "REQ-302-1")]
    [Trait("Req", "REQ-403-1")]
    public async Task VR8_visits_accepted_at_the_same_moment_are_ordered_by_visit_id_so_that_every_list_agrees()
    {
        var (s, m, p, a) = await OneEncounterAsync();
        var b = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes));
        await SetSameAcceptedAtAsync(a, b);
        // ID の小さい受付に先に出す：受付の ID で並べないと、最初に確定した順（小さい方が上）になる
        var (small, large) = string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
        var (rxSmall, _) = await FinalizedRxAsync(s, m, p, small, "1");
        var (rxLarge, _) = await FinalizedRxAsync(s, m, p, large, "2");

        Assert.Equal([rxLarge, rxSmall], Ids(Rows(await HistoryAsync(s.Physician, p, Ct), "prescription"), "prescriptionId"));
        Assert.Equal([rxLarge, rxSmall], SourceIds(await SourcesOkAsync(s.Physician, small)));
    }

    /// <summary>試験の準備だけ：処方の受付を、直に書き換える。</summary>
    private Task PointToVisitAsync(string rx, string encounterId) =>
        ReplicaAsync("UPDATE orders.prescription SET encounter_id = @a WHERE id = @b", encounterId, rx);

    /// <summary>試験の準備だけ：受付 b の受付の時刻を、受付 a と同じにする。</summary>
    private Task SetSameAcceptedAtAsync(string a, string b) =>
        ReplicaAsync("UPDATE reception.encounter SET accepted_at = (SELECT x.accepted_at FROM reception.encounter x WHERE x.id = @a) WHERE id = @b", a, b);

    private async Task ReplicaAsync(string sql, string a, string b)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var replica = new NpgsqlCommand("SET LOCAL session_replication_role = replica", connection, tx))
        {
            await replica.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, connection, tx);
        command.Parameters.AddWithValue("a", Guid.Parse(a));
        command.Parameters.AddWithValue("b", Guid.Parse(b));
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        await tx.CommitAsync(Ct);
    }

    private async Task<(Setup S, MasterIds M, string P)> SetUpPatientAsync()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        return (s, m, (await RegisterOkAsync(s.Clerk, Person(1))).Id);
    }

    private static void AssertVisitValues(JsonNode encounter, JsonNode row)
    {
        var withId = row.DeepClone();
        withId["encounterId"] = (string)encounter["encounterId"]!; // 写した元の要約は受付の ID を持たない。残りの受付の値を比べる
        AssertVisit(encounter, withId);
    }
}

/// <summary>検査の指示・栄養指導の依頼の行も、受付の時刻と診療科を受付の値で返すこと（#1397。受入テスト OK1・OK2 は受診の日だけを見る）。実装者が書いた。</summary>
[Trait("Issue", "1397")]
public sealed class Issue1397LabOrderVisitValuesTests : Issue532LabTestBase
{
    [Fact]
    [Trait("Req", "REQ-302-1")]
    public async Task VR5_a_lab_order_row_carries_the_accepted_time_and_department_of_its_visit()
    {
        var c = await TwoLabPatientsAsync();
        await AgeAsync(Root.Database.AdminConnectionString, c.S.Tenant, 28, Ct);
        await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);

        var row = Assert.Single(Rows(await HistoryAsync(c.S.Physician, c.P1, Ct), "lab-order"));

        AssertVisit(await GetEncounterAsync(c.S.Clerk, c.E1), row);
    }
}

/// <summary><see cref="Issue1397LabOrderVisitValuesTests"/> と同じ。栄養指導の依頼。</summary>
[Trait("Issue", "1397")]
public sealed class Issue1397NutritionRequestVisitValuesTests : Issue538NutritionRecordTestBase
{
    [Fact]
    [Trait("Req", "REQ-302-1")]
    public async Task VR6_a_nutrition_request_row_carries_the_accepted_time_and_department_of_its_visit()
    {
        var c = await TwoNutritionPatientsAsync();
        await AgeAsync(Root.Database.AdminConnectionString, c.S.Tenant, 28, Ct);
        await FinalizedNrAsync(c.S.Physician, c.P1, c.E1);

        var row = Assert.Single(Rows(await HistoryAsync(c.S.Physician, c.P1, Ct), "nutrition-request"));

        AssertVisit(await GetEncounterAsync(c.S.Clerk, c.E1), row);
    }
}
