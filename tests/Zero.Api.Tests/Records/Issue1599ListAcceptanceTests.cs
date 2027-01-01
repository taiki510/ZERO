using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Access;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 確定していない記録の一覧（#1599）の、何が出るか・どの患者のものか・書き手が片付けられるか（unfinalized-records.md 11節の UL-1〜UL-3・UL-8・UL-9・UL-13・UL-16・UL-17）。
/// 誰が何を読めるか・監査・医療機関の分離は Issue1599AccessAcceptanceTests、順番を変えた試験は Issue1599OrderIndependenceTests。推測した点は <see cref="Issue1599TestBase"/>。
/// </summary>
[Trait("Issue", "1599")]
[Trait("Status", "Pending")]
public sealed class Issue1599ListAcceptanceTests : Issue1599TestBase
{
    // ---------- UL-1：出すもの（4.1） ----------

    [Fact]
    [Trait("Req", "REQ-325-1")]
    public async Task UL1_a_physician_sees_every_kind_of_their_own_drafts_from_today_and_earlier_days_including_finished_encounters()
    {
        var w = await WorldAsync();
        // 版1（今日）、訂正（3日前。受付は「診察終了」）、追記の版1（10日前）、追記の訂正（40日前）、取消した記録の書き直し（今日。まだ確定していない。HZ-118）
        var (first, _) = await SoapDraftAsync(w, w.A, w.P1);
        var (correction, correctionEncounter) = await CorrectionDraftAsync(w, w.A, w.P1b);
        var (original1, addendumEncounter, version1) = await FinalizedSoapAsync(w, w.A, w.P1);
        var (addendum, _) = await CreateAddendumOkAsync(w.A.Browser, original1, w.P1.Id, addendumEncounter, version1);
        var (original2, addendumCorrectionEncounter, version2) = await FinalizedSoapAsync(w, w.A, w.P2);
        var (addendumCorrection, addendumVersion) = await FinalizedAddendumAsync(w.A.Browser, original2, w.P2.Id, addendumCorrectionEncounter, version2);
        await StartCorrectionOkAsync(w.A.Browser, addendumCorrection, w.P2.Id, addendumCorrectionEncounter, addendumVersion);
        var (voided, voidedEncounter, voidedVersion) = await FinalizedSoapAsync(w, w.A, w.P1b); // P1 の記録を P1b に書いてしまった
        await VoidOkAsync(w.A.Browser, voided, w.P1b.Id, voidedEncounter, voidedVersion);
        var (rewrite, _) = await RewriteOkAsync(w.A.Browser, await EncounterAsync(w, w.P1), w.P1.Id, voided);
        await MoveToPastAsync(correctionEncounter, 3);
        await MoveToPastAsync(addendumEncounter, 10);
        await MoveToPastAsync(addendumCorrectionEncounter, 40);
        Assert.Equal("examination_finished", await StatusOfAsync(w.S.Clerk, correctionEncounter));

        (string, string, int)[] expected = [(first, Soap, 1), (correction, Soap, 2), (addendum, Addendum, 1), (addendumCorrection, Addendum, 2), (rewrite, Soap, 1)];
        await AssertMineAsync(w.A.Browser, expected);
        await AssertAllAsync(w.Chief.Browser, expected);
        Assert.Equal(w.P1.Id, (string?)RowOfRecord((await ReadListAsync(w.A.Browser, Mine)).Json, rewrite)["patient"]!["patientId"]); // 書き直しは、写す元（P1b）でなく正しい患者のもの
    }

    [Fact]
    [Trait("Req", "REQ-325-1")]
    public async Task UL1_a_dietitian_sees_their_own_nutrition_guidance_drafts_and_corrections_and_they_are_not_mixed_into_the_physicians_list()
    {
        var w = await WorldAsync();
        var (soap, _) = await SoapDraftAsync(w, w.A, w.P1);
        var encounter = await EncounterAsync(w, w.P2);
        var (guidance, _) = await NutritionDraftAsync(w.D.Browser, encounter, w.P2.Id);
        var (correction, correctionEncounter, _) = await NutritionCorrectionDraftAsync(w, w.D, w.P1b);
        await MoveToPastAsync(correctionEncounter, 7);

        await AssertMineAsync(w.D.Browser, (guidance, Nutrition, 1), (correction, Nutrition, 2));
        await AssertMineAsync(w.A.Browser, (soap, Soap, 1));
        await AssertAllAsync(w.Admin.Browser, (soap, Soap, 1), (guidance, Nutrition, 1), (correction, Nutrition, 2));
        var (mine, _) = await ReadListAsync(w.D.Browser, Mine);
        await AssertPatientAsync(RowOfRecord(mine, guidance)["patient"], w.P2, sameKana: false, identityLink: false);
        await AssertPatientAsync(RowOfRecord(mine, correction)["patient"], w.P1b, sameKana: true, identityLink: false);
    }

    // ---------- UL-2：出なくなるもの・出し続けるもの ----------

    [Fact]
    [Trait("Req", "REQ-325-1")]
    public async Task UL2_a_record_leaves_the_lists_when_finalized_discarded_or_voided_and_a_restarted_correction_is_one_row()
    {
        var w = await WorldAsync();
        var a = w.A.Browser;
        var encounter = await EncounterAsync(w, w.P1);
        await AssertMineAsync(a);

        // 欄が全部空の書きかけも出る
        var (record, revision) = await CreateDraftOkAsync(a, encounter, w.P1.Id);
        await AssertMineAsync(a, (record, Soap, 1));

        // 保存しても1行のまま。確定すると消える
        revision = await SaveOkAsync(a, record, w.P1.Id, encounter, revision, "架空の訴え", "架空の所見", "架空の評価", "架空の計画");
        await AssertMineAsync(a, (record, Soap, 1));
        var version = (string)(await OkAsync(await FinalizeAsync(a, record, w.P1.Id, encounter, revision)))["versionId"]!;
        await AssertMineAsync(a);
        await AssertAllAsync(w.Admin.Browser);

        // 訂正を始めると版2で出る。破棄すると消え、やり直すと1行だけ出る（破棄した試みは出ない）
        var (second, correctionRevision) = await StartCorrectionOkAsync(a, record, w.P1.Id, encounter, version);
        await AssertMineAsync(a, (record, Soap, second));
        await DiscardOkAsync(a, record, w.P1.Id, encounter, second, 1, correctionRevision);
        await AssertMineAsync(a);
        await AssertAllAsync(w.Admin.Browser);
        var (again, againRevision) = await StartCorrectionOkAsync(a, record, w.P1.Id, encounter, version);
        await AssertMineAsync(a, (record, Soap, again));
        await AssertAllAsync(w.Admin.Browser, (record, Soap, again));

        // 訂正を確定すると消え、記録を取消しても出ない
        againRevision = await SaveCorrectionOkAsync(a, record, w.P1.Id, encounter, againRevision, "架空の理由", versionNumber: again, attemptNumber: 2);
        var corrected = (string)(await OkAsync(await FinalizeAsync(a, record, w.P1.Id, encounter, againRevision, versionNumber: again, attemptNumber: 2)))["versionId"]!;
        await AssertMineAsync(a);
        await VoidOkAsync(a, record, w.P1.Id, encounter, corrected);
        await AssertMineAsync(a);

        // 版1の書きかけを破棄しても消える
        var other = await EncounterAsync(w, w.P2);
        var (discarded, discardedRevision) = await CreateDraftOkAsync(a, other, w.P2.Id);
        await AssertMineAsync(a, (discarded, Soap, 1));
        await DiscardOkAsync(a, discarded, w.P2.Id, other, 1, 1, discardedRevision);
        await AssertMineAsync(a);
        await AssertAllAsync(w.Admin.Browser);
    }

    // ---------- UL-3：行の中身がその記録のもの（HZ-001・HZ-010） ----------

    /// <summary>
    /// P1 と P1b（同じ読み）と P2 の書きかけを、医師2人（同じ氏名）が、受付の順と診療の日時の順が合わないように書く。
    /// 患者を受付や並び順で組み合わせる、書き手を取り違える実装なら、どれかの行が食い違う。
    /// </summary>
    private async Task<Dictionary<string, (Patient Patient, Person1599 Author)>> MixedDraftsAsync(World w)
    {
        var now = await DbNowAsync();
        var owners = new Dictionary<string, (Patient, Person1599)>(StringComparer.Ordinal);
        var plan = new (Person1599 Author, Patient Patient, int DaysAgo, int ClinicalMinutesAgo)[]
        {
            (w.A, w.P1, 2, 2 * 1440 + 5), (w.B, w.P1b, 0, 9), (w.A, w.P1b, 6, 6 * 1440 + 7), (w.B, w.P1, 1, 1440 + 3),
            (w.A, w.P2, 0, 4), (w.B, w.P2, 4, 4 * 1440 + 1), (w.A, w.P1, 9, 9 * 1440 + 2),
        };
        foreach (var (author, patient, daysAgo, minutes) in plan)
        {
            var (record, encounter) = await SoapDraftAsync(w, author, patient, now.AddMinutes(-minutes));
            if (daysAgo > 0) await MoveToPastAsync(encounter, daysAgo);
            owners.Add(record, (patient, author));
        }

        return owners;
    }

    [Fact]
    [Trait("Req", "REQ-325-1")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-010")]
    public async Task UL3_every_row_of_my_list_shows_the_patient_the_visit_day_and_the_times_of_its_own_record()
    {
        var w = await WorldAsync();
        var owners = await MixedDraftsAsync(w);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(w.S.Clerk, w.P1.Id, w.P2.Id, "架空の理由：同じ人の疑い")).StatusCode);

        foreach (var person in new[] { w.A, w.B })
        {
            var expected = (await LiveDraftsInDbAsync(w.Tenant)).Where(d => d.Author == person.Staff.StaffId).ToList();
            var (json, _) = await ReadListAsync(person.Browser, Mine);
            Assert.Equal(expected.Select(d => d.RecordId), Ids(json)); // 診療の日時の古い順（6.4）
            foreach (var draft in expected)
            {
                var row = RowOfRecord(json, draft.RecordId);
                var patient = owners[draft.RecordId].Patient;
                Assert.Equal(patient.Id, draft.PatientId);
                await AssertPatientAsync(row["patient"], patient, sameKana: patient != w.P2, identityLink: patient != w.P1b);
                Assert.Equal(draft.EncounterId, (string?)row["encounter"]!["encounterId"]);
                Assert.Equal(draft.ServiceDate, (string?)row["encounter"]!["serviceDate"]);
                Assert.Equal(draft.ClinicalAt, row["clinicalAt"]!.GetValue<DateTimeOffset>());
                Assert.Equal(draft.LastDraftedAt, row["lastDraftedAt"]!.GetValue<DateTimeOffset>());
            }
        }
    }

    [Fact]
    [Trait("Req", "REQ-325-2")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-010")]
    public async Task UL3_UL6_every_row_of_the_list_of_all_staff_pairs_the_patient_number_and_the_author_with_their_own_record_even_when_two_physicians_share_a_name()
    {
        var w = await WorldAsync();
        Assert.Equal(w.A.Staff.User.DisplayName, w.B.Staff.User.DisplayName);
        var owners = await MixedDraftsAsync(w);
        var expected = await LiveDraftsInDbAsync(w.Tenant);

        // 氏名を伏せた行（管理者だけ）でも、番号と書き手の組が記録ごとに正しい。氏名が出ないので、画面では入れ替わりに気づけない
        foreach (var viewer in new[] { w.Admin, w.Chief })
        {
            var (json, _) = await ReadListAsync(viewer.Browser, All);
            Assert.Equal(expected.Select(d => d.RecordId), Ids(json));
            foreach (var draft in expected)
            {
                var row = RowOfRecord(json, draft.RecordId);
                var (patient, author) = owners[draft.RecordId];
                Assert.Equal(patient.Number, (string?)row["patientNumber"]);
                if (viewer == w.Chief) await AssertPatientAsync(row["patient"], patient, sameKana: patient != w.P2, identityLink: false);
                Assert.Equal(author.Staff.StaffId.ToString(), (string?)row["author"]!["staffId"]);
                Assert.Equal(author.Staff.User.UserId, (string?)row["author"]!["userId"]);
                Assert.Equal(author.Staff.User.DisplayName, (string?)row["author"]!["displayName"]);
                Assert.Equal("active", (string?)row["author"]!["usageStatus"]);
                Assert.Equal(draft.ServiceDate, (string?)row["serviceDate"]);
                Assert.Equal(draft.ClinicalAt, row["clinicalAt"]!.GetValue<DateTimeOffset>());
                Assert.Equal(draft.LastDraftedAt, row["lastDraftedAt"]!.GetValue<DateTimeOffset>());
            }
        }
    }

    [Fact]
    [Trait("Req", "REQ-325-1")]
    public async Task UL3_saving_moves_the_last_saved_time_of_that_row_only_and_a_corrected_name_is_shown_at_the_next_reading()
    {
        var w = await WorldAsync();
        var encounter = await EncounterAsync(w, w.P1);
        var (record, revision) = await CreateDraftOkAsync(w.A.Browser, encounter, w.P1.Id);
        var (untouched, _) = await SoapDraftAsync(w, w.A, w.P2);
        var (before, _) = await ReadListAsync(w.A.Browser, Mine);
        await SaveOkAsync(w.A.Browser, record, w.P1.Id, encounter, revision, "架空の書き足し");
        var opened = await OpenAsync(w.S.Clerk, w.P1.Id);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(w.S.Clerk, w.P1.Id, opened, name: "架空　花代", reason: "架空の理由：改名")).StatusCode);

        var (after, _) = await ReadListAsync(w.A.Browser, Mine);
        Assert.True(RowOfRecord(after, record)["lastDraftedAt"]!.GetValue<DateTimeOffset>() > RowOfRecord(before, record)["lastDraftedAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(RowOfRecord(before, untouched)["lastDraftedAt"]!.GetValue<DateTimeOffset>(), RowOfRecord(after, untouched)["lastDraftedAt"]!.GetValue<DateTimeOffset>());
        await AssertPatientAsync(RowOfRecord(after, record)["patient"], w.P1 with { Name = "架空　花代" }, sameKana: true, identityLink: false); // 今の基本情報（6.1）
    }

    // ---------- UL-8：書き手が片付けられるか（6.3） ----------

    private static async Task<(string Usage, bool CanFinalize)> AuthorStateAsync(World w, string recordId)
    {
        var row = RowOfRecord((await ReadListAsync(w.Admin.Browser, All)).Json, recordId);
        return ((string)row["author"]!["usageStatus"]!, (bool)row["authorCanFinalize"]!);
    }

    [Fact]
    [Trait("Req", "REQ-325-2")]
    public async Task UL8_the_rows_of_a_suspended_or_disabled_author_stay_and_say_that_the_author_cannot_finalize()
    {
        var w = await WorldAsync();
        var (ofA, _) = await SoapDraftAsync(w, w.A, w.P1);
        var (ofB, _) = await SoapDraftAsync(w, w.B, w.P1b); // B は A と同じ氏名。状態は氏名でなく職員ごと
        var (ofD, _) = await NutritionDraftAsync(w.D.Browser, await EncounterAsync(w, w.P2), w.P2.Id);
        foreach (var record in new[] { ofA, ofB, ofD }) Assert.Equal(("active", true), await AuthorStateAsync(w, record));

        await StaffUsage.SuspendOkAsync(Root, w.Admin.Browser, w.A.Staff.StaffId);
        await StaffUsage.DisableOkAsync(Root, w.Admin.Browser, w.D.Staff.StaffId);
        Assert.Equal(("suspended", false), await AuthorStateAsync(w, ofA));
        Assert.Equal(("active", true), await AuthorStateAsync(w, ofB));
        Assert.Equal(("disabled", false), await AuthorStateAsync(w, ofD));

        await StaffUsage.ResumeOkAsync(Root, w.Admin.Browser, w.A.Staff.StaffId);
        Assert.Equal(("active", true), await AuthorStateAsync(w, ofA));
    }

    [Fact]
    [Trait("Req", "REQ-325-2")]
    public async Task UL8_whether_the_author_can_finalize_is_decided_for_the_kind_of_the_record_after_the_role_is_changed()
    {
        var w = await WorldAsync();
        var (soap, _) = await SoapDraftAsync(w, w.A, w.P1);
        var (original, encounter, version) = await FinalizedSoapAsync(w, w.A, w.P1b);
        var (addendum, _) = await CreateAddendumOkAsync(w.A.Browser, original, w.P1b.Id, encounter, version);

        var guidanceEncounter = await EncounterAsync(w, w.P2); // 担当医が要るので、職種を変える前に受け付けておく

        // 医師 → 管理栄養士：書く権限は1つ持つが、医師の記録と追記は片付けられない。自分の一覧には出続ける（9節）
        await PutRolesAsync(w.Admin.Browser, w.A.Staff.StaffId, "架空の理由：配置の変更", Role.Dietitian);
        var (guidance, _) = await NutritionDraftAsync(w.A.Browser, guidanceEncounter, w.P2.Id);
        Assert.Equal(("active", false), await AuthorStateAsync(w, soap));
        Assert.Equal(("active", false), await AuthorStateAsync(w, addendum));
        Assert.Equal(("active", true), await AuthorStateAsync(w, guidance));
        await AssertMineAsync(w.A.Browser, (soap, Soap, 1), (addendum, Addendum, 1), (guidance, Nutrition, 1));

        // 管理栄養士 → 看護師：どれも片付けられず、自分の一覧も開けない。全職員の分には残る
        await PutRolesAsync(w.Admin.Browser, w.A.Staff.StaffId, "架空の理由：配置の変更", Role.Nurse);
        foreach (var record in new[] { soap, addendum, guidance }) Assert.Equal(("active", false), await AuthorStateAsync(w, record));
        Assert.Equal(HttpStatusCode.Forbidden, (await w.A.Browser.GetAsync(Mine)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.A.Browser.GetAsync(MineCount)).StatusCode);
    }

    // ---------- UL-9：中身を返さない（6.4） ----------

    private static readonly string[] PatientKeys = ["age", "birthDate", "hasActiveIdentityLink", "hasSameKana", "name", "nameKana", "patientId", "patientNumber", "sex"];

    [Fact]
    [Trait("Req", "REQ-302-4")]
    [Trait("Req", "REQ-325-2")]
    public async Task UL9_no_list_returns_the_text_the_reason_of_the_correction_or_the_time_and_form_of_the_guidance()
    {
        var w = await WorldAsync();
        const string Marker = "ひみつの目印";
        // 医師の訂正（確定した版にも、訂正の書きかけにも、理由にも目印を入れる）と、栄養指導の訂正
        var encounter = await EncounterAsync(w, w.P1);
        var (soap, version) = await FinalizedRecordAsync(w.A.Browser, encounter, w.P1.Id, Marker + "1", Marker + "2", Marker + "3", Marker + "4");
        var (versionNumber, revision) = await StartCorrectionOkAsync(w.A.Browser, soap, w.P1.Id, encounter, version);
        await SaveCorrectionOkAsync(w.A.Browser, soap, w.P1.Id, encounter, revision, Marker + "理由", Marker + "5", versionNumber);
        var (guidance, guidanceEncounter, guidanceRevision) = await NutritionCorrectionDraftAsync(w, w.D, w.P2);
        await OkAsync(await SaveNutritionAsync(w.D.Browser, guidance,
            await NutritionSaveBodyAsync(w.P2.Id, guidanceEncounter, guidanceRevision, version: 2, text: Marker, minutes: 47, reason: Marker + "理由")));

        foreach (var (browser, path) in new[] { (w.A.Browser, Mine), (w.D.Browser, Mine), (w.Chief.Browser, All), (w.Admin.Browser, All) })
        {
            var (json, raw) = await ReadListAsync(browser, path);
            Assert.NotEmpty(Ids(json));
            Assert.DoesNotContain(Marker, raw, StringComparison.Ordinal);
            Assert.DoesNotContain("individual", raw, StringComparison.Ordinal);
            // 行の項目は設計メモ 6.1・6.3 の表のとおり（値の短いもの（指導の時間など）は部分一致で確かめられないので、項目の名前で見る）
            foreach (var row in json["items"]!.AsArray())
            {
                if (path == Mine)
                {
                    Assert.Equal(["clinicalAt", "encounter", "lastDraftedAt", "patient", "recordId", "recordType", "versionNumber"], Keys(row!));
                    Assert.Equal(["encounterId", "serviceDate"], Keys(row!["encounter"]!));
                }
                else
                {
                    Assert.Equal(["author", "authorCanFinalize", "clinicalAt", "lastDraftedAt", "patient", "patientNumber", "recordId", "recordType", "serviceDate", "versionNumber"], Keys(row!));
                    Assert.Equal(["displayName", "staffId", "usageStatus", "userId"], Keys(row!["author"]!));
                }

                if (row["patient"] is { } patient) Assert.Equal(PatientKeys, Keys(patient));
            }

            Assert.Equal(path == Mine ? ["items", "total", "truncated"] : ["items", "patientIdentityWithheld", "total", "truncated"], Keys(json));
        }

        AssertLogsDoNotContain(Marker, w.P1.Name, w.P1.Kana, w.P2.Name);
    }

    // ---------- UL-13：上限と並び（6.4） ----------

    /// <summary>
    /// 書きかけ <paramref name="recordId"/> の写しを、記録ごと <paramref name="minutesBefore"/> の数だけ作る（診療の日時だけを、元より前にずらす）。201件を API で作ると長くかかるため、管理用の接続で入れる。
    /// </summary>
    private async Task CloneDraftsAsync(string recordId, params int[] minutesBefore)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            WITH n AS MATERIALIZED (SELECT gen_random_uuid() AS id, m FROM unnest(@m) AS m),
            r AS (
                INSERT INTO records.clinical_record
                SELECT (jsonb_populate_record(c, jsonb_build_object('id', n.id, 'create_request_id', gen_random_uuid()))).* FROM records.clinical_record c, n WHERE c.id = @r)
            INSERT INTO records.record_draft
            SELECT (jsonb_populate_record(d, jsonb_build_object('record_id', n.id, 'clinical_at', d.clinical_at - make_interval(mins => n.m)))).* FROM records.record_draft d, n WHERE d.record_id = @r
            """, connection);
        command.Parameters.AddWithValue("m", minutesBefore);
        command.Parameters.AddWithValue("r", Guid.Parse(recordId));
        Assert.Equal(minutesBefore.Length, await command.ExecuteNonQueryAsync(Ct));
    }

    [Fact]
    [Trait("Req", "REQ-325-3")]
    public async Task UL13_the_two_lists_return_the_oldest_200_and_say_so_while_the_total_and_the_count_include_every_draft()
    {
        var w = await WorldAsync();
        var (newest, _) = await SoapDraftAsync(w, w.A, w.P1, await DbNowAsync());
        // 199件の写し。診療の日時が同じ組（5件ずつ）を混ぜ、同じときの順（記録IDの順）も見る
        await CloneDraftsAsync(newest, Enumerable.Range(0, 199).Select(i => 10 + i / 5).ToArray());
        foreach (var (browser, path) in new[] { (w.A.Browser, Mine), (w.Admin.Browser, All) })
        {
            var (json, _) = await ReadListAsync(browser, path);
            Assert.Equal((await LiveDraftsInDbAsync(w.Tenant)).Select(d => d.RecordId), Ids(json)); // ちょうど200件は切れていない
            Assert.Equal(200, (int)json["total"]!);
            Assert.False((bool)json["truncated"]!);
        }

        await CloneDraftsAsync(newest, 100_000);
        foreach (var (browser, path) in new[] { (w.A.Browser, Mine), (w.Admin.Browser, All) })
        {
            var (json, _) = await ReadListAsync(browser, path);
            Assert.Equal((await LiveDraftsInDbAsync(w.Tenant)).Take(200).Select(d => d.RecordId), Ids(json)); // 切れるのは新しい側
            Assert.DoesNotContain(newest, Ids(json));
            Assert.Equal(201, (int)json["total"]!);
            Assert.True((bool)json["truncated"]!);
        }

        Assert.Equal(201, await CountOfAsync(w.A.Browser));
    }

    // ---------- UL-16：欠けた行を黙って落とさない（6.4） ----------

    [Theory]
    [Trait("Req", "REQ-325-2")]
    [InlineData("patient")]
    [InlineData("encounter")]
    [InlineData("author")]
    public async Task UL16_when_the_patient_the_encounter_or_the_author_of_a_row_cannot_be_read_the_list_fails_instead_of_dropping_the_row(string missing)
    {
        var w = await WorldAsync();
        var (kept, _) = await SoapDraftAsync(w, w.A, w.P2);
        var (broken, encounter) = await SoapDraftAsync(w, w.B, w.P1);
        await AssertAllAsync(w.Chief.Browser, (kept, Soap, 1), (broken, Soap, 1));

        // 外部キーで起きないはずの食い違いを、外部キーを止めた接続で作る
        await using (var connection = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await connection.OpenAsync(Ct);
            var (sql, id) = missing switch
            {
                "patient" => ("DELETE FROM patients.demographics_version WHERE patient_id = @i; DELETE FROM patients.patient WHERE id = @i", Guid.Parse(w.P1.Id)),
                "encounter" => ("DELETE FROM reception.encounter WHERE id = @i", Guid.Parse(encounter)),
                _ => ("DELETE FROM access.staff WHERE id = @i", w.B.Staff.StaffId),
            };
            await using var command = new NpgsqlCommand("SET session_replication_role = replica; " + sql, connection);
            command.Parameters.AddWithValue("i", id);
            Assert.True(await command.ExecuteNonQueryAsync(Ct) > 0);
        }

        var logged = Logs.Lines.Count;
        var failures = new List<HttpResponseMessage> { await w.Chief.Browser.GetAsync(All), await w.Admin.Browser.GetAsync(All) };
        if (missing != "author") failures.Add(await w.B.Browser.GetAsync(Mine)); // 書き手の行がなければ、その人はもう入れない
        foreach (var response in failures)
        {
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.InternalServerError, $"{missing} を引けないときは 500 のはずが {(int)response.StatusCode}");
            foreach (var value in new[] { kept, broken, w.P1.Name, w.P2.Name, w.P1.Id }) Assert.DoesNotContain(value, raw, StringComparison.Ordinal);
        }

        foreach (var line in Logs.Lines.Skip(logged))
            foreach (var value in new[] { w.P1.Name, w.P1.Kana, w.P2.Name, w.P2.Kana })
                Assert.False(line.Contains(value, StringComparison.Ordinal), "失敗のログに患者の氏名・カナが出ている");

        await AssertMineAsync(w.A.Browser, (kept, Soap, 1)); // 食い違いのない人の一覧は読める
    }

    // ---------- UL-17：一覧から開いて片付ける（1節・6.1） ----------

    [Fact]
    [Trait("Req", "REQ-325-1")]
    [Trait("Hazard", "HZ-010")]
    public async Task UL17_a_correction_left_on_an_earlier_day_can_be_opened_from_its_row_finalized_and_then_leaves_the_list()
    {
        var w = await WorldAsync();
        var (record, encounter) = await CorrectionDraftAsync(w, w.A, w.P1b);
        var (_, otherEncounter) = await CorrectionDraftAsync(w, w.A, w.P1); // 同じ読みの別の患者の書きかけ
        await MoveToPastAsync(encounter, 1);
        await MoveToPastAsync(otherEncounter, 1);
        Assert.Equal(2, await CountOfAsync(w.A.Browser));

        // 行が持つ受付と患者だけを使って開く
        var row = RowOfRecord((await ReadListAsync(w.A.Browser, Mine)).Json, record);
        var rowEncounter = (string)row["encounter"]!["encounterId"]!;
        var rowPatient = (string)row["patient"]!["patientId"]!;
        var opened = await ListRecordsOkAsync(w.A.Browser, rowEncounter);
        Assert.Equal(rowPatient, (string?)opened["patientId"]);
        var draft = Assert.Single(opened["myDrafts"]!.AsArray())!;
        Assert.Equal(record, (string?)draft["recordId"]);
        Assert.Equal((int)row["versionNumber"]!, (int)draft["versionNumber"]!);

        var revision = await SaveCorrectionOkAsync(w.A.Browser, record, rowPatient, rowEncounter, (int)draft["revision"]!, "架空の理由：書き残し");
        using var finalized = await FinalizeAsync(w.A.Browser, record, rowPatient, rowEncounter, revision, versionNumber: 2);
        Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);
        Assert.Equal(1, await CountOfAsync(w.A.Browser));
        Assert.DoesNotContain(record, Ids((await ReadListAsync(w.A.Browser, Mine)).Json));
    }
}
