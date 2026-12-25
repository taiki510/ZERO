using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 自分の書きかけと、同僚の書きかけの見え方の受入試験（#1126 の頼み A8、NG-23・NG-24）と、順番を入れ替える試験。実装より先に qa が書いた。
/// 設計と、照らし方の書き分けは <see cref="Issue1126NutritionScreenTestBase"/>。
/// </summary>
[Trait("Issue", "1126")]
public sealed class Issue1126NutritionDraftListsTests : Issue1126NutritionScreenTestBase
{
    private const string Secret = "架空の書きかけの中身：ZQ1126";

    [Fact]
    [Trait("Req", "REQ-306-1")]
    [Trait("Req", "REQ-302-4")]
    [Trait("Hazard", "HZ-010")]
    public async Task NG23_my_open_drafts_are_all_of_mine_of_this_patient_oldest_saved_first_and_nothing_of_another_patient_or_a_colleague()
    {
        var c = await NgSetUpAsync();
        var today = await ServerTodayAsync(c.S.Clerk);
        var past = await OtherDayAsync(c.S, c.P1, -30); // 14日より前
        var second = await SameDayEncounterAsync(c.S, c.P1);
        var third = await SameDayEncounterAsync(c.S, c.P1);
        var fourth = await SameDayEncounterAsync(c.S, c.P1);
        var colleagueOnly = await OtherDayAsync(c.S, c.P1, -20); // 同僚だけが書いている、14日より前の受付
        var (request, requestVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, past);

        var (withRequest, withRequestRevision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, request);
        var (withoutRequest, _) = await CreateNgOkAsync(c.Dietitian, second, c.P1, null);
        var (corrected, correctedV1) = await FinalizedNgAsync(c.Dietitian, third, c.P1, request);
        await StartedCorrectionAsync(c.Dietitian, corrected, c.P1, third, correctedV1);
        var (oldOne, _) = await CreateNgOkAsync(c.Dietitian, past, c.P1, null);
        // 出ないもの：確定した記録・破棄した下書き
        var (finalized, _) = await FinalizedNgAsync(c.Dietitian, fourth, c.P1, null);
        var (discarded, discardedRevision) = await CreateNgOkAsync(c.Dietitian, fourth, c.P1, null);
        Assert.Equal(HttpStatusCode.OK, (await DiscardNgAsync(c.Dietitian, discarded, c.P1, fourth, 1, 1, discardedRevision)).StatusCode);
        // 同じ職員が同じ読みの別の患者に持つ下書き、同僚が同じ患者に持つ下書き（版1と、訂正）
        var (twin, _) = await CreateNgOkAsync(c.Dietitian, c.E2, c.P2, null);
        var (colleague, _) = await CreateNgOkAsync(c.Dietitian2, colleagueOnly, c.P1, request);
        var (colleagueCorrected, colleagueV1) = await FinalizedNgAsync(c.Dietitian2, second, c.P1, request);
        await StartedCorrectionAsync(c.Dietitian2, colleagueCorrected, c.P1, second, colleagueV1);
        // 最初に作った下書きを最後に保存する（並びが作成の順でなく、最後に保存した日時の順であること）
        await SaveNgOkAsync(c.Dietitian, withRequest, await SaveBodyOnAsync(c.P1, c.E1, withRequestRevision, Secret));

        var (json, raw) = await ReadOkAsync(LinkableAsync(c.Dietitian, c.P1));
        var rows = Rows(json, "myOpenDrafts", "linkable");
        Assert.Equal([withoutRequest, corrected, oldOne, withRequest], Values(rows, "recordId"));
        Assert.Equal(rows.Select(r => Time(r!["lastDraftedAt"], "lastDraftedAt")).Order(), rows.Select(r => Time(r!["lastDraftedAt"], "lastDraftedAt")));
        var places = new Dictionary<string, (string Encounter, DateOnly Date, int Version)>
        {
            [withRequest] = (c.E1, today, 1), [withoutRequest] = (second, today, 1), [corrected] = (third, today, 2), [oldOne] = (past, today.AddDays(-30), 1),
        };
        foreach (var row in rows)
        {
            var id = (string)row!["recordId"]!;
            var (encounter, date, version) = places[id];
            AssertKeys(OpenDraftKeys, row, "myOpenDrafts の行");
            AssertKeys(EncounterKeys, row["encounter"], "myOpenDrafts の encounter");
            Assert.Equal((encounter, Iso(date), version), ((string)row["encounter"]!["encounterId"]!, (string)row["encounter"]!["serviceDate"]!, (int)row["versionNumber"]!));
            if (id == corrected) Assert.Null(row["draftStartedAt"]);
            else Assert.Equal(await DbTimeAsync("SELECT created_at FROM records.clinical_record WHERE id = @r", ("r", Guid.Parse(id))), Time(row["draftStartedAt"], "draftStartedAt"));
            if (id == withRequest || id == corrected)
                AssertRequest(row["nutritionRequest"], request, c.S.PhysicianStaff.StaffId.ToString(), await RequestFinalizedAtAsync(requestVersion), "myOpenDrafts の行");
            else Assert.Null(row["nutritionRequest"]);
        }

        AssertAbsent(raw, Secret, "下書きの中身");
        AssertAbsent(raw, twin, "別の患者の下書き");
        AssertAbsent(raw, c.E2, "別の患者の受付");
        AssertAbsent(raw, discarded, "破棄した下書き");
        AssertAbsent(raw, finalized, "依頼なしで確定した記録");
        // 同僚：版1の下書きは ID も受付（14日より前なので encounters にも出ない）も、本文のどこにもない。
        // 訂正の下書きは、確定した記録として recordId が正しく出るので、自分の並びに混ざらないことで見る（PR #1136 のコード R1）
        AssertAbsent(raw, colleague, "同僚の版1の下書き");
        AssertAbsent(raw, colleagueOnly, "同僚だけが書いている受付");
        Assert.DoesNotContain(colleagueCorrected, Values(rows, "recordId"));

        // 同僚から見ると、同僚の2つだけ。別の患者を開けば、その患者の1つだけ
        Assert.Equal([colleague, colleagueCorrected], Values(Rows((await ReadOkAsync(LinkableAsync(c.Dietitian2, c.P1))).Json, "myOpenDrafts", "同僚の linkable"), "recordId"));
        Assert.Equal([twin], Values(Rows((await ReadOkAsync(LinkableAsync(c.Dietitian, c.P2))).Json, "myOpenDrafts", "別の患者の linkable"), "recordId"));
    }

    [Fact]
    [Trait("Req", "REQ-302-4")]
    [Trait("Req", "REQ-306-1")]
    public async Task NG24_the_records_of_a_request_name_my_drafts_with_their_encounters_and_only_the_names_of_colleagues()
    {
        var c = await NgSetUpAsync();
        var today = await ServerTodayAsync(c.S.Clerk);
        var origin = await OtherDayAsync(c.S, c.P1, -25); // 依頼を出した受付
        var hidden = await OtherDayAsync(c.S, c.P1, -20); // 同僚の版1の下書きだけがある受付（linkable の encounters にも出ない）
        var second = await SameDayEncounterAsync(c.S, c.P1);
        var third = await SameDayEncounterAsync(c.S, c.P1);
        var (request, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, origin);
        var (mine, mineRevision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, request);
        var (mineCorrected, mineV1) = await FinalizedNgAsync(c.Dietitian, second, c.P1, request);
        await StartedCorrectionAsync(c.Dietitian, mineCorrected, c.P1, second, mineV1);
        await SaveNgOkAsync(c.Dietitian, mine, await SaveBodyOnAsync(c.P1, c.E1, mineRevision, Secret)); // 最後に保存したのは版1の下書き
        var (theirs, _) = await CreateNgOkAsync(c.Dietitian2, hidden, c.P1, request);
        var (theirsCorrected, theirsV1) = await FinalizedNgAsync(c.Dietitian2, third, c.P1, request);
        await StartedCorrectionAsync(c.Dietitian2, theirsCorrected, c.P1, third, theirsV1);
        var (a, b) = (c.DietitianStaff.StaffId.ToString(), c.Dietitian2Staff.StaffId.ToString());

        static void AssertAuthors(JsonNode records, string[] staffIds, string where)
        {
            var authors = Rows(records, "otherDraftAuthors", where);
            foreach (var author in authors) AssertKeys(StaffKeys, author, $"{where}の otherDraftAuthors の要素"); // 件数・受付・日時・recordId を足さない
            Assert.Equal(staffIds.Order(StringComparer.Ordinal), Values(authors, "staffId")); // 同じ人は1つ。staffId の順
            Assert.Equal(4, (int)records["openDraftCount"]!);
        }

        void AssertHidden(string raw, string where)
        {
            // 同僚の版1の下書きは、ID も受付も生の本文のどこにもない。訂正の下書きの recordId は finalized に正しく出るので、行とキーで見る（PR #1136 のコード R1）
            AssertAbsent(raw, theirs, $"{where}：同僚の版1の下書き");
            AssertAbsent(raw, hidden, $"{where}：同僚の下書きの受付");
            AssertAbsent(raw, Secret, $"{where}：下書きの中身");
        }

        // 管理栄養士A：依頼を開く読みと linkable の行
        foreach (var (where, sending) in new (string, Func<Task<HttpResponseMessage>>)[] { ("依頼を開く読み", () => OpenNrAsync(c.Dietitian, request)), ("linkable", () => LinkableAsync(c.Dietitian, c.P1)) })
        {
            var (json, raw) = await ReadOkAsync(sending());
            var records = Field(where == "linkable" ? Assert.Single(Rows(json, "items", where)) : json, "records", where)!;
            var drafts = Rows(records, "myDrafts", where);
            foreach (var draft in drafts) AssertKeys(MyDraftKeys, draft, $"{where}の myDrafts の行");
            Assert.Equal([(mineCorrected, second, Iso(today), 2), (mine, c.E1, Iso(today), 1)],
                drafts.Select(d => ((string)d!["recordId"]!, (string)d["encounterId"]!, (string)d["serviceDate"]!, (int)d["versionNumber"]!)));
            AssertAuthors(records, [b], where);
            AssertHidden(raw, where);
        }

        // 書き手でない職員：myDrafts は空、書き手は2人。版1の下書きの ID は、どちらの分も出ない
        async Task NotAuthorAsync(string where, Func<Task<HttpResponseMessage>> send, Func<JsonNode, JsonNode> recordsOf)
        {
            var (json, raw) = await ReadOkAsync(send());
            var records = recordsOf(json);
            Assert.Empty(Rows(records, "myDrafts", where));
            AssertAuthors(records, [a, b], where);
            AssertHidden(raw, where);
            AssertAbsent(raw, mine, $"{where}：版1の下書き");
        }

        JsonNode RowRecords(JsonNode json, string list) => Rows(json, list, "7.5").Single(r => (string)r!["nutritionRequestId"]! == request)!["records"]!;
        // 医師の依頼の一覧（7.5）は医師だけが読める。看護師・管理栄養士は 403（PR #1136 のセキュリティ R1）
        foreach (var (who, browser) in new[] { ("依頼した医師", c.S.Physician), ("別の医師", c.Physician2) })
            await NotAuthorAsync($"{who}の 7.5", () => ListNrAsync(browser, origin), json => RowRecords(json, "finalized"));
        foreach (var browser in new[] { c.Nurse, c.Dietitian }) Assert.Equal(HttpStatusCode.Forbidden, (await ListNrAsync(browser, origin)).StatusCode);
        foreach (var (who, browser) in new[] { ("依頼した医師", c.S.Physician), ("看護師", c.Nurse) })
            await NotAuthorAsync($"{who}の依頼を開く読み", () => OpenNrAsync(browser, request), json => json["records"]!);
        foreach (var browser in new[] { c.S.Physician, c.Nurse }) Assert.Equal(HttpStatusCode.Forbidden, (await LinkableAsync(browser, c.P1)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-412-3")]
    [Trait("Req", "REQ-302-4")]
    public async Task NG24_the_card_of_an_earlier_encounters_request_and_the_dietitians_readings_keep_the_two_roles_of_the_reader_apart()
    {
        var c = await NgSetUpAsync();
        var past = await OtherDayAsync(c.S, c.P1, -20);
        var (request, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, past);
        var (draft, _) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, request);
        // 前の受付の依頼の札（earlierOpen）：下書きの書き手の名前が出て（取消できない理由の文に使う。15.10）、ID は出ない
        var (list, raw) = await ReadOkAsync(ListNrAsync(c.S.Physician, c.E1));
        var records = Assert.Single(Rows(list, "earlierOpen", "7.5"))!["records"]!;
        Assert.Empty(Rows(records, "myDrafts", "前の受付の依頼の札"));
        Assert.Equal([c.DietitianStaff.StaffId.ToString()], Values(Rows(records, "otherDraftAuthors", "前の受付の依頼の札"), "staffId"));
        AssertAbsent(raw, draft, "書きかけの記録の ID");

        // 既読の状態の役：依頼を開く読み・linkable では、依頼した医師が読んでも null のまま。linkable は医師と管理栄養士を兼ねる職員で見る（医師だけでは 403。PR #1136 のセキュリティ R1）
        var (both, _) = await LoginStaffAsync(c.S.Tenant, "test-user-80", "試験 兼任", Role.Physician, Role.Dietitian);
        var (own, _) = await AcceptedNrAsync(both, c.Dietitian, c.P2, c.E2);
        var (written, _) = await FinalizedNgAsync(c.Dietitian, c.E2, c.P2, own);
        var row = Assert.Single(Rows((await ReadOkAsync(ListNrAsync(both, c.E2))).Json, "finalized", "7.5"))!;
        Assert.Equal("unread", (string)Assert.Single(row["records"]!["finalized"]!.AsArray())!["readStateForViewer"]!); // 照らし：7.5 では状態が出る人
        var opened = (await ReadOkAsync(OpenNrAsync(both, own))).Json["records"]!;
        var linkable = Assert.Single(Rows((await ReadOkAsync(LinkableAsync(both, c.P2))).Json, "items", "linkable"))!["records"]!;
        foreach (var (where, r) in new[] { ("依頼を開く読み", opened), ("linkable", linkable) })
        {
            var item = Assert.Single(Rows(r, "finalized", where));
            Assert.Equal(written, (string)item!["recordId"]!);
            Assert.Null(Field(item, "readStateForViewer", where));
            Assert.Empty(Rows(r, "myDrafts", where));
        }
    }

    // ---------- 順番を入れ替えても成り立つか（design-and-verification.md 3.5） ----------

    private sealed class Written(string id, string patient, string encounter, int writer, string? request, int revision)
    {
        public string Id => id;
        public string Patient => patient;
        public string Encounter => encounter;
        public int Writer => writer;
        public string? Request => request;
        public int? Draft { get; set; } = revision; // 生きている下書きの revision
        public int DraftVersion { get; set; } = 1;
        public string? Version { get; set; }
        public int VersionNumber { get; set; }
        public bool Voided { get; set; }
        public HashSet<string> Read { get; } = [];
        public bool Acked { get; set; }

        public string State => Voided
            ? Read.Count > 0 && !Acked ? "voided_unacknowledged" : "voided"
            : Read.Contains(Version!) ? "read" : Read.Count > 0 ? "unread_corrected" : "unread";
    }

    /// <summary>
    /// 種 1126 で、同じ読みの P1・P1' の2つずつの受付（今日と20日前）に、2人の管理栄養士が、書き始め（依頼あり・なし）・保存・確定・訂正・破棄・取消を、依頼した医師が既読・取消の確かめを乱数の順に行う。
    /// 1手ごとに、どの職員・どの患者で読んでも、次が成り立つことを見る：自分の書きかけの並びが、その患者の自分の生きている下書きと最後に保存した順に一致する（別の患者・同僚のものが混ざらない、欠けない）。
    /// 依頼の行の書きかけの分け方と件数が正しい。医師の時系列の状態・未読の件数・札の取消の並びが、操作から決まる値と同じ。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-306-1")]
    [Trait("Req", "REQ-412-3")]
    [Trait("Hazard", "HZ-010")]
    public async Task NG23_NG24_NG21_order_seed1126_drafts_and_states_stay_with_their_patient_and_writer_in_any_order_of_operations()
    {
        var c = await NgSetUpAsync();
        var places = new (string Patient, string Encounter)[] { (c.P1, c.E1), (c.P1, await OtherDayAsync(c.S, c.P1, -20)), (c.P2, c.E2), (c.P2, await OtherDayAsync(c.S, c.P2, -20)) };
        var requests = new Dictionary<string, string>
        {
            [c.P1] = (await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, places[1].Encounter)).Id,
            [c.P2] = (await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P2, places[3].Encounter)).Id,
        };
        var writers = new (Browser Browser, Guid StaffId)[] { (c.Dietitian, c.DietitianStaff.StaffId), (c.Dietitian2, c.Dietitian2Staff.StaffId) };
        var all = new List<Written>();
        var touched = new List<Written>(); // 最後に保存した順
        var random = new Random(1126);
        var log = new StringBuilder("種 1126：");
        var done = new int[8];
        void Touch(Written r)
        {
            touched.Remove(r);
            touched.Add(r);
        }

        // この種では、全部の操作が1回は起きるのが58手目（最後に出そろうのは、確定 → 既読 → 取消の後にだけできる取消の確かめ）。その後にも操作が続く長さにする
        for (var step = 0; step < 80; step++)
        {
            Written? Pick(Func<Written, bool> when)
            {
                var hits = all.Where(when).ToList();
                return hits.Count == 0 ? null : hits[random.Next(hits.Count)];
            }

            var op = random.Next(8);
            switch (op)
            {
                case 1 when Pick(r => r.Draft is not null) is { } r:
                    r.Draft = await SaveNgOkAsync(writers[r.Writer].Browser, r.Id, await SaveBodyOnAsync(r.Patient, r.Encounter, r.Draft!.Value, $"架空の記録 {step}", r.DraftVersion > 1 ? "架空の理由" : null, r.DraftVersion));
                    Touch(r);
                    break;
                case 2 when Pick(r => r.Draft is not null) is { } r:
                    r.Draft = await SaveNgOkAsync(writers[r.Writer].Browser, r.Id, await SaveBodyOnAsync(r.Patient, r.Encounter, r.Draft!.Value, $"架空の記録 {step}", r.DraftVersion > 1 ? "架空の理由" : null, r.DraftVersion));
                    r.Version = await FinalizeNgOkAsync(writers[r.Writer].Browser, r.Id, r.Patient, r.Encounter, r.Draft!.Value, r.DraftVersion);
                    r.VersionNumber = r.DraftVersion;
                    r.Draft = null;
                    break;
                case 3 when Pick(r => r is { Version: not null, Voided: false, Draft: null }) is { } r:
                    r.Draft = await StartedCorrectionAsync(writers[r.Writer].Browser, r.Id, r.Patient, r.Encounter, r.Version!);
                    r.DraftVersion = r.VersionNumber + 1;
                    Touch(r);
                    break;
                case 4 when Pick(r => r is { Version: not null, Voided: false, Draft: null }) is { } r:
                    await VoidNgOkAsync(writers[r.Writer].Browser, r.Id, r.Patient, r.Encounter, r.Version!);
                    r.Voided = true;
                    break;
                case 5 when Pick(r => r is { Version: not null, Voided: false, Request: not null }) is { } r:
                    await ReadOkByAsync(c.S.Physician, r.Id, r.Patient, r.Version!);
                    r.Read.Add(r.Version!);
                    break;
                case 6 when Pick(r => r is { Voided: true, Acked: false, Read.Count: > 0 }) is { } r:
                    Assert.Equal(HttpStatusCode.OK, (await AckVoidAsync(c.S.Physician, r.Id, r.Patient)).StatusCode);
                    r.Acked = true;
                    break;
                case 7 when Pick(r => r is { Draft: not null, DraftVersion: 1 }) is { } r:
                    Assert.Equal(HttpStatusCode.OK, (await DiscardNgAsync(writers[r.Writer].Browser, r.Id, r.Patient, r.Encounter, 1, 1, r.Draft!.Value)).StatusCode);
                    all.Remove(r);
                    touched.Remove(r);
                    break;
                default:
                    op = 0;
                    var (patient, encounter) = places[random.Next(places.Length)];
                    var writer = random.Next(2);
                    var request = random.Next(3) == 0 ? null : requests[patient];
                    if (all.Any(r => r.Writer == writer && r.Encounter == encounter && r.Draft is not null)) // その受付に自分の書きかけがある：作れない
                    {
                        await AssertProblemAsync(await CreateNgAsync(writers[writer].Browser, encounter, patient, request), HttpStatusCode.Conflict, "open-draft-exists");
                        break;
                    }

                    var (id, revision) = await CreateNgOkAsync(writers[writer].Browser, encounter, patient, request);
                    var created = new Written(id, patient, encounter, writer, request, revision);
                    all.Add(created);
                    Touch(created);
                    break;
            }

            done[op]++;
            log.Append(CultureInfo.InvariantCulture, $"{op} ");
            await CheckAsync();
        }

        Assert.True(done.All(n => n > 0), $"{log}：行われなかった操作がある");

        async Task CheckAsync()
        {
            foreach (var patient in requests.Keys)
            {
                for (var w = 0; w < 2; w++)
                {
                    var (json, raw) = await ReadOkAsync(LinkableAsync(writers[w].Browser, patient));
                    var expected = touched.Where(r => r.Draft is not null && r.Patient == patient && r.Writer == w).Select(r => (r.Id, r.Encounter, r.DraftVersion)).ToList();
                    var actual = Rows(json, "myOpenDrafts", "linkable").Select(r => ((string)r!["recordId"]!, (string)r["encounter"]!["encounterId"]!, (int)r["versionNumber"]!)).ToList();
                    Assert.True(expected.SequenceEqual(actual), $"{log}の後、書きかけの並びが期待（{expected.Count} 件）と違う（{actual.Count} 件）");
                    foreach (var r in all.Where(r => r.Patient != patient)) Assert.True(!raw.Contains(r.Id, StringComparison.OrdinalIgnoreCase), $"{log}の後、別の患者の記録が出た");
                    foreach (var r in all.Where(r => r.Writer != w && r.Version is null)) Assert.True(!raw.Contains(r.Id, StringComparison.OrdinalIgnoreCase), $"{log}の後、同僚の版1の下書きが出た");
                    var records = Assert.Single(Rows(json, "items", "linkable"))!["records"]!;
                    var linked = touched.Where(r => r.Draft is not null && r.Request == requests[patient]).ToList();
                    Assert.True(linked.Count == (int)records["openDraftCount"]!, $"{log}の後、openDraftCount が違う");
                    Assert.True(linked.Where(r => r.Writer == w).Select(r => r.Id).SequenceEqual(Values(Rows(records, "myDrafts", "linkable"), "recordId")), $"{log}の後、myDrafts が違う");
                    Assert.True(linked.Where(r => r.Writer != w).Select(r => writers[r.Writer].StaffId.ToString()).Distinct().SequenceEqual(Values(Rows(records, "otherDraftAuthors", "linkable"), "staffId")),
                        $"{log}の後、otherDraftAuthors が違う");
                }

                var history = (await ReadOkAsync(HistoryOfAsync(c.S.Physician, patient, "?recordType=nutrition_guidance&includeVoided=true"))).Json;
                foreach (var r in all.Where(r => r.Patient == patient && r.Version is not null))
                {
                    var state = (string?)Field(HistoryRow(history, r.Id), "readStateForViewer", "時系列の行");
                    Assert.True(state == (r.Request is null ? null : r.State), $"{log}の後、時系列の状態が {state}（期待 {(r.Request is null ? "null" : r.State)}）");
                }

                var today = patient == c.P1 ? c.E1 : c.E2;
                var card = Rows((await ReadOkAsync(ListNrAsync(c.S.Physician, today))).Json, "earlierOpen", "7.5").SingleOrDefault();
                var live = all.Any(r => r.Request == requests[patient] && r is { Version: not null, Voided: false });
                Assert.True(live == card is null, $"{log}の後、前の受付の依頼の札の有無が違う");
                if (card is not null)
                {
                    var voided = all.Where(r => r.Request == requests[patient] && r.Voided).Select(r => (r.Id, r.State)).Order().ToList();
                    var shown = Rows(card["records"], "voided", "札").Select(r => ((string)r!["recordId"]!, (string)r["readStateForViewer"]!)).Order().ToList();
                    Assert.True(voided.SequenceEqual(shown), $"{log}の後、札の取消した記録が違う");
                }
            }

            var pending = all.Count(r => r is { Version: not null, Request: not null } && r.State is "unread" or "unread_corrected" or "voided_unacknowledged");
            Assert.True(pending == await UnreadCountAsync(c.S.Physician), $"{log}の後、未読の件数が違う（期待 {pending}）");
        }
    }
}
