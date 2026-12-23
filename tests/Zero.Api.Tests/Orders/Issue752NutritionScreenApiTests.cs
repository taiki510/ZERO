using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の依頼と管理栄養士の一覧の画面（#752、M3-08b、リスクA）が要る API の受入試験。実装より先に qa が、実装者とは独立に書いた（実装前の受入テスト。実装の PR で Status=Pending を外す）。
/// 設計は docs/specs/lab-orders-and-nutrition-requests.md の 6.7（「空」の判定）・7.5（earlierOpen）・7.6・7.7・11.1 の NR-9〜NR-13・14.10・14.13 と、
/// #752 の申し送り（PR #1044 のセキュリティの推奨 R2：一覧の応答で、取消した依頼の中身も null にする）。NR-12 の取り込みの側は TenantExport/Issue752BlankPurposeRoundTripTests.cs。
/// Pending の付いていない試験は、今の main でも通るもの（変えてはいけない振る舞い）。
/// 推測した点：時系列の行は、ほかのモジュールの項目と同じく record-history の otherItems に出る（T1）。
/// </summary>
[Trait("Issue", "752")]
public sealed class Issue752NutritionScreenApiTests : Issue538NutritionRecordTestBase
{
    /// <summary>取消の理由。取り違えた別の患者のことが書かれた形。どの読みにも出てはいけない（14.5、HZ-535）。</summary>
    private const string SecretReason = "架空の理由：取り違えた相手は別棟の架空さん";

    private static JsonArray EarlierOpen(JsonNode list)
    {
        Assert.True(list["earlierOpen"] is JsonArray, "応答に earlierOpen がない（7.5）");
        return list["earlierOpen"]!.AsArray();
    }

    private static string[] Ids(JsonArray rows) => rows.Select(r => (string)r!["nutritionRequestId"]!).ToArray();

    /// <summary>同じ患者の、別の日の受付（今の受付のほかに作り、診療日をずらす）。</summary>
    private async Task<string> OtherDayEncounterAsync(Setup s, string patientId, int days)
    {
        var id = await SameDayEncounterAsync(s, patientId);
        await ShiftServiceDateAsync(id, days);
        return id;
    }

    private static async Task CancelOkAsync(Browser physician, string id, string patientId, string encounterId, string versionId, string cause = "mixup", string reason = "架空の理由") =>
        await OkJsonAsync(await CancelNrAsync(physician, id, patientId, encounterId, versionId, cause: cause, reason: reason));

    private static async Task<string> RawAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return text;
    }

    // ---------- NR-9：ほかの受付で出した、記録がまだの依頼（7.5 の earlierOpen。HZ-533・HZ-010） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Hazard", "HZ-533")]
    [Trait("Hazard", "HZ-010")]
    public async Task NR9_earlier_open_lists_only_this_patients_unfinished_requests_of_other_encounters_newest_first_with_their_own_encounter_and_version()
    {
        var c = await NgSetUpAsync();
        var past = await OtherDayEncounterAsync(c.S, c.P1, -30);
        var today = await ServerTodayAsync(c.S.Clerk);

        var (plain, plainVersion) = await FinalizedNrAsync(c.S.Physician, c.P1, past, "架空の目的：引き受け待ち", "架空の指導：減塩", "架空の注意：なし");
        var (drafting, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, past, "架空の目的：記録中");
        await CreateNgOkAsync(c.Dietitian2, c.E1, c.P1, drafting);
        var (voided, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, past, "架空の目的：記録を取消した");
        var (voidedRecord, voidedRecordVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, voided);
        await VoidNgOkAsync(c.Dietitian, voidedRecord, c.P1, c.E1, voidedRecordVersion);

        // 出てはいけないもの
        var hidden = new Dictionary<string, string>();
        var (done, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, past, "架空の目的：記録が済んだ");
        await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, done);
        hidden[done] = "確定した記録のある依頼";
        var (cancelled, cancelledVersion) = await FinalizedNrAsync(c.S.Physician, c.P1, past, "架空の目的：取消した");
        await CancelOkAsync(c.S.Physician, cancelled, c.P1, past, cancelledVersion);
        hidden[cancelled] = "取消した依頼";
        var (draft, _) = await CreateNrOkAsync(c.S.Physician, past, c.P1);
        hidden[draft] = "下書きだけの依頼";
        var (own, _) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "架空の目的：開いている受付の依頼");
        hidden[own] = "パスの受付の依頼（finalized に出る）";
        var pastOfSameKana = await OtherDayEncounterAsync(c.S, c.P2, -30);
        var (sameKana, _) = await FinalizedNrAsync(c.S.Physician, c.P2, pastOfSameKana, "架空の目的：同じ読みの別の患者");
        hidden[sameKana] = "同じ読みの別の患者の依頼";
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherPatient = await RegisterOkAsync(other.Clerk, Person(1)); // P1 と同じ氏名・カナ・生年月日
        var otherEncounter = await CreateOkAsync(other.Clerk, CreateBody(otherPatient.Id, other));
        var (otherTenant, _) = await FinalizedNrAsync(other.Physician, otherPatient.Id, otherEncounter, "架空の目的：別の医療機関");
        hidden[otherTenant] = "別の医療機関の依頼";

        var viewed = await CountAuditAsync(c.S.Tenant, "patient.viewed", c.P1);
        var response = await ListNrAsync(c.S.Physician, c.E1);
        var raw = await RawAsync(response);
        var list = JsonNode.Parse(raw)!;
        Assert.Equal(c.E1, (string)list["encounterId"]!);
        Assert.Equal(c.P1, (string)list["patientId"]!);
        var rows = EarlierOpen(list);
        foreach (var (id, what) in hidden) Assert.True(!Ids(rows).Contains(id), $"earlierOpen に{what}が出た");
        Assert.Equal([voided, drafting, plain], Ids(rows)); // 確定の新しい順
        Assert.False((bool)list["earlierOpenTruncated"]!);
        foreach (var text in new[] { "同じ読みの別の患者", "別の医療機関" }) Assert.DoesNotContain(text, raw, StringComparison.Ordinal);
        Assert.Equal(viewed + 1, await CountAuditAsync(c.S.Tenant, "patient.viewed", c.P1)); // 閲覧の記録は1件のまま

        // 行の中身：依頼を出した受付（開いている受付ではない）・その診療日・版・受け付け・記録
        var row = rows.Single(r => (string)r!["nutritionRequestId"]! == plain)!;
        Assert.Equal(past, (string)row["encounterId"]!);
        Assert.Equal(Iso(today.AddDays(-30)), (string)row["serviceDate"]!);
        Assert.Equal(plainVersion, (string)row["versionId"]!);
        Assert.Equal(c.S.PhysicianStaff.StaffId.ToString(), (string)row["requestedBy"]!["staffId"]!);
        Assert.False(string.IsNullOrEmpty((string?)row["requestedBy"]!["displayName"]));
        Assert.False(string.IsNullOrEmpty((string?)row["finalizedAt"]));
        Assert.Equal("架空の目的：引き受け待ち", (string)row["purpose"]!);
        Assert.Equal("架空の指導：減塩", (string)row["requestedGuidance"]!);
        Assert.Equal("架空の注意：なし", (string)row["cautions"]!);
        Assert.Null(row["acceptance"]);
        Assert.True((bool)row["authoredByMe"]!);
        Assert.Equal(0, (int)row["records"]!["openDraftCount"]!);
        var draftingRow = rows.Single(r => (string)r!["nutritionRequestId"]! == drafting)!;
        Assert.Equal(c.DietitianStaff.StaffId.ToString(), (string)draftingRow["acceptance"]!["acceptedBy"]!["staffId"]!);
        Assert.False(string.IsNullOrEmpty((string?)draftingRow["acceptance"]!["acceptedAt"]));
        Assert.Equal(1, (int)draftingRow["records"]!["openDraftCount"]!);
        Assert.Empty(draftingRow["records"]!["finalized"]!.AsArray());

        // 依頼した医師でなければ authoredByMe は偽。過ぎた受付を開いたときは、後の受付（今日）の依頼が出る
        var seenByOther = EarlierOpen(await ListNrOkAsync(c.Physician2, c.E1));
        Assert.All(seenByOther, r => Assert.False((bool)r!["authoredByMe"]!));
        Assert.Equal([own], Ids(EarlierOpen(await ListNrOkAsync(c.S.Physician, past))));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Hazard", "HZ-533")]
    public async Task NR9_a_request_of_another_encounter_can_be_cancelled_with_the_rows_encounter_and_version_and_a_409_does_not_return_the_list()
    {
        var c = await NgSetUpAsync();
        var past = await OtherDayEncounterAsync(c.S, c.P1, -7);
        var (id, _) = await FinalizedNrAsync(c.S.Physician, c.P1, past, "架空の目的：前の受付で取り違えた");
        var row = Assert.Single(EarlierOpen(await ListNrOkAsync(c.S.Physician, c.E1)))!;
        var (rowEncounter, rowVersion) = ((string)row["encounterId"]!, (string)row["versionId"]!);

        // 開いている受付の ID を送ると照合で止まり、何も書かれない。409 の本文に依頼の一覧・中身がない
        var before = await NgTablesFingerprintAsync(c.S.Tenant);
        var wrong = await CancelNrAsync(c.S.Physician, id, c.P1, c.E1, rowVersion);
        await AssertProblemAsync(wrong, HttpStatusCode.Conflict, "nutrition-request-context-mismatch");
        var body = await wrong.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("earlierOpen", body, StringComparison.Ordinal);
        Assert.DoesNotContain("前の受付で取り違えた", body, StringComparison.Ordinal);
        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));

        await CancelOkAsync(c.S.Physician, id, c.P1, rowEncounter, rowVersion);
        Assert.Empty(EarlierOpen(await ListNrOkAsync(c.S.Physician, c.E1)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Hazard", "HZ-533")]
    public async Task NR9_fifty_rows_are_counted_after_dropping_requests_with_a_finalized_record_and_the_cut_is_reported()
    {
        var c = await NgSetUpAsync();
        var past = await OtherDayEncounterAsync(c.S, c.P1, -7);
        var ids = new List<string>();
        for (var i = 0; i < 50; i++) ids.Add((await FinalizedNrAsync(c.S.Physician, c.P1, past, $"架空の目的：{i}")).Id);
        var (done, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, past, "架空の目的：いちばん新しいが記録が済んだ");
        await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, done);

        // ちょうど50件（記録の済んだ1件は数えない）：切れていない
        var exact = await ListNrOkAsync(c.S.Physician, c.E1);
        Assert.Equal(Enumerable.Reverse(ids), Ids(EarlierOpen(exact)));
        Assert.False((bool)exact["earlierOpenTruncated"]!);

        ids.Add((await FinalizedNrAsync(c.S.Physician, c.P1, past, "架空の目的：51件目")).Id);
        var over = await ListNrOkAsync(c.S.Physician, c.E1);
        Assert.Equal(Enumerable.Reverse(ids).Take(50), Ids(EarlierOpen(over)));
        Assert.True((bool)over["earlierOpenTruncated"]!);
    }

    /// <summary>
    /// 順番を変えても成り立つか（design-and-verification.md 3.5）。種 752 で、同じ読みの P1・P1' の2つずつの受付に、依頼の確定・引き受け・取消・記録の確定・記録の取消を乱数の順に行い、
    /// 1手ごとに、どの受付から読んでも earlierOpen が「その患者の、ほかの受付の、取消も記録の確定もない依頼」と確定の新しい順に一致し、行の受付・版が依頼のものであることを見る。
    /// </summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [Trait("Hazard", "HZ-010")]
    [Trait("Hazard", "HZ-533")]
    public async Task NR9_order_seed752_earlier_open_never_mixes_patients_or_loses_a_request_in_any_order_of_operations()
    {
        var c = await NgSetUpAsync();
        var past1 = await OtherDayEncounterAsync(c.S, c.P1, -14);
        var past2 = await OtherDayEncounterAsync(c.S, c.P2, -14);
        var encounters = new (string Patient, string Encounter, string Today)[] { (c.P1, c.E1, c.E1), (c.P1, past1, c.E1), (c.P2, c.E2, c.E2), (c.P2, past2, c.E2) };
        var requests = new List<Req>();
        var random = new Random(752);
        var log = new StringBuilder("種 752：");
        for (var step = 0; step < 36; step++)
        {
            var op = random.Next(6);
            Req? Pick(Func<Req, bool> when)
            {
                var hits = requests.Where(when).ToList();
                return hits.Count == 0 ? null : hits[random.Next(hits.Count)];
            }

            switch (op)
            {
                case 1 when Pick(r => r is { Accepted: false, Cancelled: false }) is { } r:
                    Assert.Equal(HttpStatusCode.OK, (await AcceptNrAsync(c.Dietitian, r.Id, r.Patient, r.Version)).StatusCode);
                    r.Accepted = true;
                    break;
                case 2 when Pick(r => r is { Cancelled: false, Record: null }) is { } r:
                    await CancelOkAsync(c.S.Physician, r.Id, r.Patient, r.Encounter, r.Version);
                    r.Cancelled = true;
                    break;
                case 3 when Pick(r => r is { Accepted: true, Cancelled: false, Record: null }) is { } r:
                    r.Record = await FinalizedNgAsync(c.Dietitian, r.Today, r.Patient, r.Id);
                    break;
                case 4 when Pick(r => r.Record is not null) is { } r:
                    await VoidNgOkAsync(c.Dietitian, r.Record!.Value.RecordId, r.Patient, r.Today, r.Record.Value.VersionId);
                    r.Record = null;
                    break;
                default:
                    op = 0;
                    var (patient, encounter, today) = encounters[random.Next(encounters.Length)];
                    var (id, version) = await FinalizedNrAsync(c.S.Physician, patient, encounter, $"架空の目的：{step}");
                    requests.Add(new Req(id, version, patient, encounter, today));
                    break;
            }

            log.Append(CultureInfo.InvariantCulture, $"{op} ");
            foreach (var (patient, encounter, _) in encounters)
            {
                var expected = requests.Where(r => r.Patient == patient && r.Encounter != encounter && !r.Cancelled && r.Record is null).Reverse().ToList();
                var rows = EarlierOpen(await ListNrOkAsync(c.S.Physician, encounter));
                Assert.True(expected.Select(r => (r.Id, r.Encounter, r.Version)).SequenceEqual(
                        rows.Select(r => ((string)r!["nutritionRequestId"]!, (string)r["encounterId"]!, (string)r["versionId"]!))),
                    $"{log}の後、earlierOpen が期待（{expected.Count} 件）と違う（{rows.Count} 件）");
            }
        }

        Assert.Contains(requests, r => r.Cancelled);
        Assert.Contains(requests, r => r.Accepted);
    }

    private sealed class Req(string id, string version, string patient, string encounter, string today)
    {
        public string Id => id;

        public string Version => version;

        public string Patient => patient;

        public string Encounter => encounter;

        public string Today => today;

        public bool Accepted { get; set; }

        public bool Cancelled { get; set; }

        public (string RecordId, string VersionId)? Record { get; set; }
    }

    // ---------- NR-10：取消の理由をどの読みでも返さない・時系列の行（7.6・7.7。HZ-535） ----------

    private static JsonNode? TimelineRow(JsonNode history, string requestId) => // T1
        (history["otherItems"] as JsonArray ?? []).FirstOrDefault(r => (string?)r!["nutritionRequestId"] == requestId);

    private static void AssertCancellation(JsonNode? cancellation, TestStaff physician, string where)
    {
        Assert.True(cancellation is JsonObject, $"{where}：cancellation がない");
        Assert.Equal("mixup", (string)cancellation!["cause"]!);
        Assert.False(string.IsNullOrEmpty((string?)cancellation["cancelledAt"]));
        Assert.Equal(physician.StaffId.ToString(), (string)cancellation["cancelledBy"]!["staffId"]!);
        Assert.False(string.IsNullOrEmpty((string?)cancellation["cancelledBy"]!["displayName"]));
        Assert.False(cancellation.AsObject().ContainsKey("reason"), $"{where}：cancellation に reason がある");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-2")]
    [Trait("Req", "REQ-302")]
    [Trait("Hazard", "HZ-535")]
    public async Task NR10_the_timeline_shows_requests_to_physicians_nurses_and_dietitians_and_a_cancelled_one_only_when_asked_and_never_with_the_reason()
    {
        var c = await NgSetUpAsync();
        var (live, liveVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：生きている依頼", "架空の注意：腎機能");
        var (gone, goneVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：取消した依頼");
        await CancelOkAsync(c.S.Physician, gone, c.P1, c.E1, goneVersion, reason: SecretReason);
        var (sameKana, _) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2, "架空の目的：同じ読みの別の患者");
        var (draft, _) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        var today = await ServerTodayAsync(c.S.Clerk);

        foreach (var (who, browser) in new[] { ("管理栄養士", c.Dietitian), ("看護師", c.Nurse), ("医師", c.S.Physician) })
        {
            var plain = JsonNode.Parse(await RawAsync(await HistoryOfAsync(browser, c.P1)))!;
            var row = TimelineRow(plain, live);
            Assert.True(row is not null, $"{who}の時系列に依頼の行がない");
            Assert.Equal("nutrition-request", (string)row!["recordType"]!);
            Assert.Equal("physician", (string)row["profession"]!);
            Assert.Equal("finalized", (string)row["status"]!);
            Assert.Equal(c.P1, (string)row["patientId"]!);
            Assert.Equal(c.E1, (string)row["encounterId"]!);
            Assert.Equal(liveVersion, (string)row["versionId"]!);
            Assert.Equal(1, (int)row["versionNumber"]!);
            Assert.Equal(c.S.PhysicianStaff.StaffId.ToString(), (string)row["author"]!["staffId"]!);
            Assert.False(string.IsNullOrEmpty((string?)row["finalizedAt"]));
            Assert.Equal(Iso(today), (string)row["orderedOn"]!);
            Assert.Equal("架空の目的：生きている依頼", (string)row["purpose"]!);
            Assert.Equal("架空の注意：腎機能", (string)row["cautions"]!);
            Assert.Null(row["cancellation"]);
            Assert.True(TimelineRow(plain, gone) is null, $"{who}：頼んでいないのに取消した依頼が出た");
            Assert.Null(TimelineRow(plain, draft));
            Assert.Null(TimelineRow(plain, sameKana));

            var raw = await RawAsync(await HistoryOfAsync(browser, c.P1, "?includeVoided=true"));
            var cancelledRow = TimelineRow(JsonNode.Parse(raw)!, gone);
            Assert.True(cancelledRow is not null, $"{who}：includeVoided で取消した依頼が出ない");
            Assert.Equal("cancelled", (string)cancelledRow!["status"]!);
            AssertCancellation(cancelledRow["cancellation"], c.S.PhysicianStaff, $"{who}の時系列");
            Assert.DoesNotContain(SecretReason, raw, StringComparison.Ordinal);
        }

        // 医事職員には出ない（時系列そのものが読めないか、依頼の行がない）
        var clerk = await HistoryOfAsync(c.S.Clerk, c.P1, "?includeVoided=true");
        var clerkBody = await clerk.Content.ReadAsStringAsync(Ct);
        foreach (var text in new[] { live, gone, "架空の目的", SecretReason }) Assert.DoesNotContain(text, clerkBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-2")]
    [Trait("Hazard", "HZ-535")]
    [Trait("Hazard", "HZ-516")]
    public async Task NR10_NR13_the_worklist_and_the_opened_request_tell_who_cancelled_when_and_why_kind_but_not_the_reason_and_the_worklist_drops_the_content_of_a_cancelled_row()
    {
        var c = await NgSetUpAsync();
        var (gone, goneVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：取消した依頼", "架空の注意：取消した依頼");
        var (live, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P2, c.E2, "架空の目的：生きている依頼");
        await CancelOkAsync(c.S.Physician, gone, c.P1, c.E1, goneVersion, reason: SecretReason);

        foreach (var browser in new[] { c.Dietitian, c.Nurse })
        {
            var raw = await RawAsync(await WorklistAsync(browser));
            var list = JsonNode.Parse(raw)!;
            var row = RequestRow(list, gone)!;
            Assert.True((bool)row["cancelled"]!);
            AssertCancellation(row["cancellation"], c.S.PhysicianStaff, "一覧");
            Assert.DoesNotContain(SecretReason, raw, StringComparison.Ordinal);
            // 今日の受付がある患者でも、取消した行の中身は届かない（PR #1044 のセキュリティ R2）。ほかの行の中身は今までどおり
            foreach (var field in new[] { "purpose", "requestedGuidance", "cautions" }) Assert.Null(row[field]);
            Assert.DoesNotContain("取消した依頼", raw, StringComparison.Ordinal);
            var liveRow = RequestRow(list, live)!;
            Assert.True(liveRow.AsObject().ContainsKey("cancellation"));
            Assert.Null(liveRow["cancellation"]);
            Assert.Equal("架空の目的：生きている依頼", (string)liveRow["purpose"]!);

            var openedRaw = await RawAsync(await OpenNrAsync(browser, gone));
            AssertCancellation(JsonNode.Parse(openedRaw)!["cancellation"], c.S.PhysicianStaff, "依頼を開く読み");
            Assert.DoesNotContain(SecretReason, openedRaw, StringComparison.Ordinal);
            var openedLive = JsonNode.Parse(await RawAsync(await OpenNrAsync(browser, live)))!.AsObject();
            Assert.True(openedLive.ContainsKey("cancellation"));
            Assert.Null(openedLive["cancellation"]);
        }
    }

    // ---------- NR-11：取消を確かめた人（7.6。HZ-516） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-2")]
    [Trait("Hazard", "HZ-516")]
    public async Task NR11_acknowledging_a_cancellation_that_a_colleague_already_acknowledged_returns_the_colleague_and_the_colleagues_time()
    {
        var c = await NgSetUpAsync();
        var (id, versionId) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        await CancelOkAsync(c.S.Physician, id, c.P1, c.E1, versionId);
        var request = Guid.NewGuid();

        var first = await OkJsonAsync(await AckCancellationAsync(c.Dietitian2, id, c.P1, request));
        Assert.Equal(c.Dietitian2Staff.StaffId.ToString(), (string?)first["ackedBy"]?["staffId"]);
        Assert.False(string.IsNullOrEmpty((string?)first["ackedBy"]!["displayName"]));
        var again = await OkJsonAsync(await AckCancellationAsync(c.Dietitian2, id, c.P1, request)); // 同じ requestId の送り直し
        Assert.Equal(c.Dietitian2Staff.StaffId.ToString(), (string?)again["ackedBy"]?["staffId"]);

        var late = await OkJsonAsync(await AckCancellationAsync(c.Dietitian, id, c.P1)); // 引き受けた本人が後から
        Assert.Equal(c.Dietitian2Staff.StaffId.ToString(), (string?)late["ackedBy"]?["staffId"]);
        Assert.Equal((string)first["ackedAt"]!, (string)late["ackedAt"]!);
        Assert.Equal(1, await CountCancellationAcksAsync(c.S.Tenant));
    }

    // ---------- NR-12：見える文字のない目的・理由（6.7。入口の側） ----------

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [InlineData("\u00A0")]
    [InlineData("\u200B")]
    [InlineData("\u00A0\u200B\u3000\n\t\u2060")]
    public async Task NR12_a_purpose_or_a_cancel_reason_without_a_visible_character_is_refused_and_nothing_is_written(string invisible)
    {
        var c = await NgSetUpAsync();
        var (id, revision) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1);
        var saved = await OkJsonAsync(await SaveNrAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, invisible, "架空の指導")));
        Assert.False((bool)saved["complete"]!);
        revision = (int)saved["revision"]!;
        var refused = await FinalizeNrAsync(c.S.Physician, id, c.P1, c.E1, revision);
        await AssertProblemAsync(refused, HttpStatusCode.BadRequest, "nutrition-request-incomplete");
        Assert.Equal(0, await CountNrVersionsAsync(c.S.Tenant));

        // 見える文字が1つでもあれば、見えない文字が混ざっていても確定でき、保存した文字のまま残る
        saved = await OkJsonAsync(await SaveNrAsync(c.S.Physician, id, NrSaveBody(c.P1, c.E1, revision, invisible + "架空の目的")));
        Assert.True((bool)saved["complete"]!);
        var versionId = await FinalizeNrOkAsync(c.S.Physician, id, c.P1, c.E1, (int)saved["revision"]!);
        Assert.Equal(invisible + "架空の目的", (string?)await ScalarAdminAsync("SELECT purpose FROM orders.nutrition_request_version WHERE id = @v", ("v", Guid.Parse(versionId))));

        var cancel = await CancelNrAsync(c.S.Physician, id, c.P1, c.E1, versionId, reason: invisible);
        Assert.Equal(HttpStatusCode.BadRequest, cancel.StatusCode);
        Assert.NotNull((await JsonOf(cancel))!["errors"]!["reason"]);
        Assert.Equal(0, await CountNrCancellationsAsync(c.S.Tenant));
    }

    // ---------- NR-13：一覧の行の見分けの項目・年齢・時点（7.6・14.10 の1〜3。HZ-001・HZ-010） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-107-1")]
    [Trait("Req", "REQ-412-2")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-010")]
    public async Task NR13_request_and_appointment_rows_carry_the_same_identity_as_the_opened_patient()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = (await StaffOfAsync(s.Tenant, Role.Dietitian, 60)).Browser;
        var today = await ServerTodayAsync(s.Clerk);
        static JsonObject Body(string name, string kana, string birth, string sex) => new()
        {
            ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birth, ["sex"] = sex, ["duplicateDecision"] = null,
        };
        // a と same は同じ読み。a と linked は「同一人物の疑い」。b はどちらの印もなく、作った後に氏名・カナ・生年月日・性別を直す
        var a = await RegisterOkAsync(s.Clerk, Body("架空　花子", "カクウ　ハナコ", "1962-03-03", "female"));
        var same = await RegisterOkAsync(s.Clerk, Body("架空　華子", "カクウ　ハナコ", "1990-10-10", "female"));
        var linked = await RegisterOkAsync(s.Clerk, Body("架空　花江", "カクウ　ハナエ", "1962-03-04", "female"));
        var b = await RegisterOkAsync(s.Clerk, Body("架空　次郎", "カクウ　ジロウ", "1975-07-07", "male"));
        var requests = new Dictionary<string, string>();
        var appointments = new Dictionary<string, string>();
        var minute = 0;
        foreach (var p in new[] { b, a, linked, same })
        {
            var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
            requests[(await FinalizedNrAsync(s.Physician, p.Id, e)).Id] = p.Id;
            appointments[await SeedNutritionAppointmentAsync(s, p.Id, today, $"09:{minute:D2}")] = p.Id;
            minute += 10;
        }

        Assert.True((await LinkAsync(s.Clerk, a.Id, linked.Id, "架空の理由：電話番号が同じ")).IsSuccessStatusCode);
        var opened = await OpenAsync(s.Clerk, b.Id);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(s.Clerk, b.Id, opened, name: "架空　三子", nameKana: "カクウ　サンコ", birthDate: "1975-07-08", sex: "female", reason: "試験：訂正")).StatusCode);

        var list = await WorklistOkAsync(dietitian);
        var rows = list["requests"]!.AsArray().Select(r => (Owner: requests[(string)r!["nutritionRequestId"]!], Patient: r["patient"]!, Where: "依頼"))
            .Concat(list["appointments"]!.AsArray().Select(r => (Owner: appointments[(string)r!["appointmentId"]!], Patient: r["patient"]!, Where: "予約"))).ToList();
        Assert.Equal(8, rows.Count);
        foreach (var (owner, patient, where) in rows)
        {
            var banner = await OpenAsync(s.Clerk, owner);
            foreach (var field in new[] { "patientId", "patientNumber", "name", "nameKana", "birthDate", "sex", "age", "hasSameKana", "hasActiveIdentityLink" })
            {
                Assert.True(patient.AsObject().ContainsKey(field), $"{where}の行の patient に {field} がない");
                Assert.True(banner[field]!.ToString() == patient[field]!.ToString(), $"{where}の行の {field} が、開いた患者の値と違う");
            }
        }

        // 印が本当に付く人と付かない人がいる（全部 false で通る試験にしない）
        JsonNode RowOfPatient(string id) => rows.First(r => r.Owner == id).Patient;
        Assert.True((bool)RowOfPatient(a.Id)["hasSameKana"]!);
        Assert.True((bool)RowOfPatient(same.Id)["hasSameKana"]!);
        Assert.False((bool)RowOfPatient(b.Id)["hasSameKana"]!);
        Assert.True((bool)RowOfPatient(a.Id)["hasActiveIdentityLink"]!);
        Assert.False((bool)RowOfPatient(same.Id)["hasActiveIdentityLink"]!);
        Assert.False((bool)RowOfPatient(b.Id)["hasActiveIdentityLink"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-107-1")]
    [Trait("Hazard", "HZ-001")]
    public async Task NR13_a_patient_born_on_february_29_turns_a_year_older_on_march_1_of_a_common_year_on_both_kinds_of_rows()
    {
        // 帯の年齢（DemographicsInput.Age。平年は3月1日に上がる）と同じ数え方。帯は今日の年齢しか出せないので、日ごとの値は決まりの値と照らす（帯との一致は上の試験の今日の一覧）
        var s = await SetUpReceptionAsync();
        var dietitian = (await StaffOfAsync(s.Tenant, Role.Dietitian, 60)).Browser;
        var body = Person(1);
        body["birthDate"] = "1960-02-29";
        var patient = await RegisterOkAsync(s.Clerk, body);
        var e = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var (id, _) = await FinalizedNrAsync(s.Physician, patient.Id, e);
        foreach (var (day, age) in new[] { (new DateOnly(2027, 2, 28), 66), (new DateOnly(2027, 3, 1), 67), (new DateOnly(2028, 2, 28), 67), (new DateOnly(2028, 2, 29), 68) })
        {
            await SeedNutritionAppointmentAsync(s, patient.Id, day);
            var list = await WorklistOkAsync(dietitian, Iso(day));
            Assert.True(age == (int)RequestRow(list, id)!["patient"]!["age"]!, $"{Iso(day)} の依頼の行の年齢が {age} でない");
            Assert.True(age == (int)Assert.Single(list["appointments"]!.AsArray())!["patient"]!["age"]!, $"{Iso(day)} の予約の行の年齢が {age} でない");
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-2")]
    [Trait("Hazard", "HZ-516")]
    public async Task NR13_the_worklist_and_the_opened_request_carry_the_time_of_this_read()
    {
        var c = await NgSetUpAsync();
        var (id, _) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1);
        async Task<DateTimeOffset> DbNowAsync() => (DateTimeOffset)(DateTime)(await ScalarAdminAsync("SELECT clock_timestamp()"))!;
        foreach (var read in new[] { () => WorklistOkAsync(c.Dietitian), async () => await OkJsonAsync(await OpenNrAsync(c.Dietitian, id)) })
        {
            var before = await DbNowAsync();
            var json = await read();
            var after = await DbNowAsync();
            Assert.True(DateTimeOffset.TryParse((string?)json["serverNow"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var now), "serverNow がない");
            Assert.InRange(now, before, after);
        }
    }

    // ---------- 14.13 の申し送り：拒否の記録の対象、NG-9 の (e) と取消した後の (b)、未読の一覧のカナ ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-008")]
    public async Task Handover_a_refused_record_creation_for_another_patient_is_audited_against_the_encounter_not_a_record()
    {
        var c = await NgSetUpAsync();
        await AssertProblemAsync(await CreateNgAsync(c.Dietitian, c.E1, c.P2, null), HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND outcome = 'denied' AND target_type = 'encounter' AND target_id = @e",
            ("t", c.S.Tenant.Id), ("e", Guid.Parse(c.E1))));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND target_type = 'clinical_record' AND target_id = @e",
            ("t", c.S.Tenant.Id), ("e", Guid.Parse(c.E1))));
    }

    [Fact]
    [Trait("Req", "REQ-412-2")]
    [Trait("Hazard", "HZ-517")]
    public async Task Handover_NG9e_a_request_accepted_earlier_shows_on_the_day_its_record_was_finalized_only_and_returns_for_any_day_after_the_record_is_voided()
    {
        var c = await NgSetUpAsync();
        var today = await ServerTodayAsync(c.S.Clerk);
        var (id, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        // 引き受けを3日前にずらす（(c)「その日に引き受けた」で今日の一覧に残らないように。(e) だけを見る）
        Assert.Equal(1, await CountAsync("WITH u AS (UPDATE orders.nutrition_request_acceptance SET accepted_at = accepted_at - interval '3 days' WHERE nutrition_request_id = @r RETURNING 1) SELECT count(*) FROM u",
            ("r", Guid.Parse(id))));
        var (recordId, versionId) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, id);

        Assert.Equal("finalized", (string?)RequestRow(await WorklistOkAsync(c.Dietitian), id)?["record"]?["state"]);
        foreach (var days in new[] { -1, 1, 7 })
            Assert.True(RequestRow(await WorklistOkAsync(c.Dietitian, Iso(today.AddDays(days))), id) is null, $"記録を確定した日から {days} 日の一覧に、記録の済んだ依頼が出た");

        await VoidNgOkAsync(c.Dietitian, recordId, c.P1, c.E1, versionId);
        foreach (var days in new[] { 0, 1, 7 })
            Assert.Equal("none", (string?)RequestRow(await WorklistOkAsync(c.Dietitian, Iso(today.AddDays(days))), id)?["record"]?["state"]);
    }

    [Fact]
    [Trait("Req", "REQ-412-3")]
    [Trait("Hazard", "HZ-010")]
    public async Task Handover_NG8_the_unread_row_carries_the_current_kana_of_its_own_patient()
    {
        var c = await NgSetUpAsync();
        var opened = await OpenAsync(c.S.Clerk, c.P2);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(c.S.Clerk, c.P2, opened, nameKana: "カクウ　ジロウ", reason: "試験：訂正")).StatusCode);
        var expected = new Dictionary<string, string>();
        foreach (var (patient, encounter, kana) in new[] { (c.P1, c.E1, "カクウ　タロウ"), (c.P2, c.E2, "カクウ　ジロウ") })
        {
            var (id, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, patient, encounter);
            expected[(await FinalizedNgAsync(c.Dietitian, encounter, patient, id)).RecordId] = kana;
        }

        var items = await UnreadItemsAsync(c.S.Physician);
        foreach (var (recordId, kana) in expected) Assert.Equal(kana, (string?)UnreadRow(items, recordId)?["patient"]?["nameKana"]);
    }
}
