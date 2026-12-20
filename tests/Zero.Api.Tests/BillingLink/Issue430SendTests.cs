using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #430（BL-4）の受入試験：中途データの送信と明細の表（設計メモ billing-medical-data.md 4.1・4.3〜4.5・6.1・6.7。MD-01〜MD-03・MD-05・MD-12）。
/// 受入条件2（確定したものだけ、結び付けがなければ 409）、3（対応・変換できない量）、HZ-106・HZ-111。
/// 並び：正常（zero・receipt_system、明細の量）→ 結び付けがない → 患者の取り違え・取消 → 確定していない → 対応がない・変換できない
/// → 二重送信（同じ鍵・別の鍵・同じ日の2つ目・同時）→ 下見。
/// </summary>
public sealed class Issue430SendTests : Issue430Base
{
    private readonly CallCounter _calls = new();

    /// <summary>部品の呼ばれた回数を数える（相手に照会しない・送らないことを確かめる）。中身は本物の模擬の相手。</summary>
    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => _calls.Forward;

    // ======================= 正常 =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-501-8")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD02_MD03_zero_owner_sends_the_finalized_prescription_as_drug_items_with_the_dose_basis_kept_and_the_mock_receives_the_same_items()
    {
        var r = await ReadyAsync(prescriptions: m => [[OnceLine(m, 1), IngredientDailyLine(m, 2)], [TimedLine(m, 1), PrnLine(m, 2), IngredientOnceLine(m, 3)]]);
        var before = await AttemptsAsync(r.S.Tenant);

        var state = await SendMdOkAsync(r);
        Assert.Equal("accepted", Status(state));

        var items = await DrugItemRowsAsync(r.EncounterId);
        Assert.Equal(5, items.Count);
        // 元の処方の確定版と行を指す（BL-5 の比べの土台。HZ-111）
        Assert.Equal(
            r.Prescriptions.SelectMany((rx, i) => Enumerable.Range(1, i == 0 ? 2 : 3).Select(line => (Guid.Parse(rx.VersionId), line))).OrderBy(x => x).ToList(),
            items.Select(i => (i.VersionId, i.LineNo)).OrderBy(x => x).ToList());
        Assert.All(items, i => Assert.Equal("product", i.Substance));

        var once = items.Single(i => i.VersionId == Guid.Parse(r.Prescriptions[0].VersionId) && i.LineNo == 1);
        Assert.Equal((ClaimA, DrugAName, "uniform", "4.5", "tablet", "daily", "days", 28), (once.ClaimCode, once.DrugName, once.DoseMode, N(once.Amount!.Value), once.Unit, once.Per, once.DurationKind, once.DurationValue));
        Assert.Equal(["daily_from_once"], once.Conversions);

        var ingredientDaily = items.Single(i => i.VersionId == Guid.Parse(r.Prescriptions[0].VersionId) && i.LineNo == 2);
        Assert.Equal(("3", "tablet", "daily"), (N(ingredientDaily.Amount!.Value), ingredientDaily.Unit, ingredientDaily.Per));
        Assert.Equal(["product_from_ingredient"], ingredientDaily.Conversions);

        var timed = items.Single(i => i.DrugCode == DrugInsulin);
        Assert.Equal(("per_timing", (decimal?)null, "unit", "once", ClaimInsulin), (timed.DoseMode, timed.Amount, timed.Unit, timed.Per, timed.ClaimCode));
        Assert.Equal(new Dictionary<string, decimal> { ["evening"] = 8m, ["morning"] = 4m, ["noon"] = 6m }, timed.Timings); // 足して18単位にしない
        Assert.Empty(timed.Conversions);

        var prn = items.Single(i => i.UsageCode == Prn);
        Assert.Equal(("1", "once", "times", 5), (N(prn.Amount!.Value), prn.Per, prn.DurationKind, prn.DurationValue));
        Assert.Empty(prn.Conversions);

        var ingredientOnce = items.Single(i => i.VersionId == Guid.Parse(r.Prescriptions[1].VersionId) && i.LineNo == 3);
        Assert.Equal(("3", "tablet", "daily"), (N(ingredientOnce.Amount!.Value), ingredientOnce.Unit, ingredientOnce.Per));
        Assert.Equal(["daily_from_once", "product_from_ingredient"], ingredientOnce.Conversions.Order().ToArray());

        // 送信の行：件数、持ち主、結び付け、受付・患者は結び付けのもの
        var row = await ScalarAdminAsync("""
            SELECT s.drug_item_count || '/' || s.disease_item_count || '/' || s.owner || '/' || (s.visit_link_id = v.id)::text || '/' || s.external_patient_number
            FROM billing_link.submission s JOIN billing_link.visit_link v ON v.encounter_id = s.encounter_id WHERE s.encounter_id = @e AND s.kind = 'medical_data'
            """, ("e", Guid.Parse(r.EncounterId)));
        Assert.Equal($"5/0/zero/true/{r.Number}", row);
        Assert.Equal(before + 1, await AttemptsAsync(r.S.Tenant));

        // 模擬の相手に届いたものが、明細の行と同じ（量・単位・基準を変えない。C15）
        var received = Assert.Single(Md().Received(r.S.Tenant.Id));
        Assert.Contains(r.Number, received);
        foreach (var expected in new[] { ClaimA, ClaimInsulin, "4.5", "3", "4", "6", "8" }) Assert.Contains(expected, received);
        Assert.DoesNotContain("18", received);
        Assert.DoesNotContain("1.5", received); // 1回量のまま送らない
        Assert.DoesNotContain("750", received); // 成分量のまま送らない

        // 中途データの受理で visit_link は増えない（来院の受理で1つできたまま。MD-06）
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "billing_link.medical_data_submitted", r.PatientId));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD02_receipt_system_owner_sends_after_the_receipt_visit_is_linked_and_the_encounter_moves_to_awaiting_billing()
    {
        var r = await ReadyAsync(ReceiptSystemOwner);
        Assert.Equal("examination_finished", (string?)(await GetEncounterAsync(r.S.Clerk, r.EncounterId))["status"]);

        var state = await SendMdOkAsync(r);

        Assert.Equal("accepted", Status(state));
        Assert.Equal("awaiting_billing", (string?)(await GetEncounterAsync(r.S.Clerk, r.EncounterId))["status"]); // 6.1 の手順10
        Assert.Equal("receipt_system", (string?)await ScalarAdminAsync("SELECT owner FROM billing_link.submission WHERE encounter_id = @e AND kind = 'medical_data'", ("e", Guid.Parse(r.EncounterId))));
        Assert.Equal("accepted", await ListedMdStatusAsync(r.S.Clerk, r.EncounterId));
        Assert.Equal("accepted", (string?)(await ScreenMdStateAsync(r.S.Clerk, r.EncounterId))["status"]);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD02_a_draft_prescription_or_a_discarded_one_is_not_sent_only_the_current_finalized_version_is()
    {
        // 確定した処方 A と、確定しないで破棄した処方 B。B の行は送られない
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var e = await EncounterAsync(s, p.PatientId);
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.PatientId);
        revision = await SaveOkAsync(s.Physician, recordId, p.PatientId, e, revision, "咳", "所見", "評価", "計画");
        var kept = await FinalizedRxAsync(s, e, p.PatientId, OnceLine(m));
        var (discarded, discardedRevision) = await DraftRxAsync(s, e, p.PatientId, TimedLine(m));
        Assert.Equal(HttpStatusCode.OK, (await s.Physician.PostAsync($"/api/prescriptions/{discarded}/discard", new System.Text.Json.Nodes.JsonObject
        {
            ["patientId"] = p.PatientId,
            ["encounterId"] = e,
            ["expectedRevision"] = discardedRevision,
            ["versionNumber"] = 1,
            ["attemptNumber"] = 1,
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, p.PatientId, e, revision)).StatusCode);
        Assert.Equal("accepted", Status(await StateAsync(await SubmitAsync(s.Clerk, e, p.PatientId), HttpStatusCode.OK)));

        Assert.Equal("accepted", Status(await StateAsync(await SendMdAsync(s.Clerk, e, p.PatientId), HttpStatusCode.OK)));

        var item = Assert.Single(await DrugItemRowsAsync(e));
        Assert.Equal(Guid.Parse(kept.VersionId), item.VersionId);
        Assert.DoesNotContain(ClaimInsulin, Assert.Single(Md().Received(s.Tenant.Id)));
    }

    // ======================= 結び付けがない（MD-01） =======================

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("zero")]
    [InlineData("receipt_system")]
    public async Task MD01_an_encounter_without_a_visit_link_is_409_visit_link_missing_and_nothing_is_written_or_asked(string owner)
    {
        var r = await ReadyAsync(owner, link: false);
        var before = await MdWrittenAsync(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "visit-link-missing");
        await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "visit-link-missing"); // 二度押し

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(0, _calls["FindMedicalDataAsync"]);
        Assert.Equal(0, _calls["SubmitMedicalDataAsync"]);
        Assert.Empty(Md().Received(r.S.Tenant.Id));
        Assert.Equal("examination_finished", (string?)(await GetEncounterAsync(r.S.Clerk, r.EncounterId))["status"]); // 状態は変わらない
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD01_a_zero_encounter_whose_visit_send_is_rejected_has_no_visit_link_and_medical_data_is_409()
    {
        // 来院の送信が拒否（模擬の 99003：患者がいない）なら結び付けはできず、中途データは送らない
        var r = await ReadyAsync(number: "99003", link: false);
        Assert.Equal("rejected", Status(await StateAsync(await SubmitAsync(r.S.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK)));

        await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "visit-link-missing");
        Assert.Equal(0, await MdSubmissionsAsync(r.S.Tenant));
    }

    // ======================= 患者の取り違え・取消（MD-01・MD-05） =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD01_a_body_patient_different_from_the_encounter_patient_is_409_record_context_mismatch_before_the_other_side_is_asked_even_with_a_manual_entry_there()
    {
        var a = await ReadyAsync();
        var b = await ReadyAsync(setup: a.S, masters: a.M, person: 2);
        // レセコンの側に、a の鍵で職員が手で入れた中途データがある（照会を先にすると receipt-medical-data-exists を返してしまう形）
        Md().Place(a.S.Tenant.Id, a.Number, a.Today, "01", "D0001", DateTimeOffset.UtcNow.AddHours(-1));
        var before = await MdWrittenAsync(a.S.Tenant);

        // a の受付に b の患者IDで送る
        var body = await AssertStatusAsync(await SendMdAsync(a.S.Clerk, a.EncounterId, b.PatientId), HttpStatusCode.Conflict, "record-context-mismatch");

        Assert.Equal(before, await MdWrittenAsync(a.S.Tenant));
        Assert.Equal(0, _calls["FindMedicalDataAsync"]);
        Assert.Equal(0, _calls["SubmitMedicalDataAsync"]);
        Assert.DoesNotContain(a.Number, Plain(body!), StringComparison.Ordinal);
        Assert.DoesNotContain(b.Number, Plain(body!), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD01_a_cancelled_encounter_is_409_encounter_cancelled_before_the_other_side_is_asked()
    {
        // 処方・記録のある受付は取り消せない。受付だけを作って取り消し、結び付けの行を所有者の接続で置いてから送る
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId);
        var cancelled = await CancelAsync(s.Clerk, e, p.PatientId, "試験の取消");
        Assert.True(cancelled.IsSuccessStatusCode, $"取消が {(int)cancelled.StatusCode}: {await cancelled.Content.ReadAsStringAsync(Ct)}");
        // 取り消した受付に結び付けが残っている形（トランザクションの前の素早い確かめを通り、ロックの後の取消の確かめで止まることを見る）
        await InsertVisitLinkAsOwnerAsync(s, e, p.PatientId, number, today, ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate));
        Md().Place(s.Tenant.Id, number, today, "01", "D0001", DateTimeOffset.UtcNow.AddHours(-1));
        var r = new Ready(s, new Masters(Guid.Empty, Guid.Empty), p.PatientId, p.ZeroNumber, number, today, e, [], ReceiptSystemOwner, null);

        await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "encounter-cancelled");
        Assert.Equal(0, _calls["FindMedicalDataAsync"]);
        Assert.Equal(0, await MdSubmissionsAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD05_after_the_patient_link_is_moved_following_the_visit_link_the_send_is_409_patient_link_changed_and_nothing_reaches_the_mock()
    {
        var r = await ReadyAsync(ReceiptSystemOwner);
        var other = await PatientAsync(r.S, 2, null);
        // 結び付けの後に、患者番号の対応を別の患者へ付け替えた（r の患者には別の番号）
        await MovePatientLinkAsOwnerAsync(r.S, r.Number, r.PatientId, NewNumber(), other.PatientId);
        var before = await MdWrittenAsync(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "patient-link-changed");

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Empty(Md().Received(r.S.Tenant.Id));
    }

    // ======================= 確定していない（MD-02） =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD02_an_encounter_whose_record_is_not_finalized_is_409_and_nothing_is_written()
    {
        // receipt_system は記録の確定の前でも結び付けられる。確定した医師の記録がなければ送らない
        var r = await ReadyAsync(ReceiptSystemOwner, finalizeRecord: false);
        var before = await MdWrittenAsync(r.S.Tenant);

        var response = await SendMdAsync(r);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(await ProblemTypeAsync(response), new[] { Problem("no-finalized-record"), Problem("encounter-not-finished") });
        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Empty(Md().Received(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    public async Task MD02_an_encounter_with_no_prescription_is_409_medical_data_empty()
    {
        var r = await ReadyAsync(prescriptions: _ => []);
        var before = await MdWrittenAsync(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "medical-data-empty");
        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Empty(Md().Received(r.S.Tenant.Id));
    }

    // ======================= 対応がない・変換できない（MD-03） =======================

    [Fact]
    [Trait("Req", "REQ-501-8")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD03_a_line_whose_dose_cannot_be_converted_stops_the_whole_encounter_with_409_dose_not_convertible_and_nothing_is_written()
    {
        // 変換できる行と変換できない行を同じ受付に置く。変換できる行も送らない（受付ごと送らない）
        var r = await ReadyAsync(prescriptions: m => [[OnceLine(m, 1), NotConvertibleLine(m, 2)]]);
        var before = await MdWrittenAsync(r.S.Tenant);

        var body = await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "dose-not-convertible");

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Empty(Md().Received(r.S.Tenant.Id));
        Assert.Equal(0, _calls["SubmitMedicalDataAsync"]);
        var lines = body!["lines"]?.AsArray() ?? throw new Xunit.Sdk.XunitException($"本文に lines がない（推測 (3)）：{body.ToJsonString()}");
        var hit = Assert.Single(lines);
        Assert.Equal(2, (int?)hit!["lineNo"]);
        Assert.Contains(DrugAName, Plain(hit), StringComparison.Ordinal);
        // 受付は止まらない（記録・受付一覧は今のまま）
        Assert.Equal("awaiting_billing", (string?)(await GetEncounterAsync(r.S.Clerk, r.EncounterId))["status"]);
        Assert.Equal("not_submitted", await ListedMdStatusAsync(r.S.Clerk, r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-501-8")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD03_a_prn_usage_line_with_a_daily_dose_is_refused_when_saved_400_as_needed_requires_once_and_never_reaches_the_send()
    {
        // 頓用（1日の回数がない用法）の行に1日量（per=daily）が入っている。1回量にも製剤量にも直せない。
        // #911（prescription-slips.md 3.5）から、処方の保存がこの形を 400 as-needed-requires-once で拒む（保存の側の守り）。
        // 保存で拒んでも、#911 の前に確定した版・書き出しから取り込んだ版・それを写した下書き（保存せずに確定できる）には残りうるので、
        // 送信の側の守り（MedicalDataDoseBasis の頓用の枝）は、次の試験 MD03_a_prn_usage_line_with_a_daily_dose_left_from_before_911_… が確かめる。
        var r = await ReadyAsync(link: false, finalizeRecord: false); // 記録の確定の前（処方を足せる）。来院の送信もしない
        var created = await r.S.Physician.PostAsync($"{Enc}/{r.EncounterId}/prescriptions", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var draft = (await JsonOf(created))!;

        var saved = await r.S.Physician.SendAsync(HttpMethod.Put, $"/api/prescriptions/{(string)draft["prescriptionId"]!}/draft", new JsonObject
        {
            ["patientId"] = r.PatientId,
            ["encounterId"] = r.EncounterId,
            ["expectedRevision"] = (int)draft["revision"]!,
            ["dispensing"] = "outside",
            ["lines"] = new JsonArray(Line(r.M, 1, DrugA, Uniform("3", "tablet", "daily"), Prn, "5", "times")),
        });

        Assert.Equal(HttpStatusCode.BadRequest, saved.StatusCode);
        var errors = (await JsonOf(saved))!["errors"]!.AsArray();
        Assert.Contains(errors, e => (string?)e!["code"] == "as-needed-requires-once" && (int?)e["lineNo"] == 1 && (string?)e["field"] == "dose.per");
        Assert.Equal(0, await MdSubmissionsAsync(r.S.Tenant));
        Assert.Empty(Md().Received(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-501-8")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD03_a_prn_usage_line_with_a_daily_dose_left_from_before_911_is_409_dose_not_convertible_and_nothing_is_written_nor_sent()
    {
        // 頓用（1日の回数がない用法）の行に1日量（per=daily）が入った確定版。#911 の前に確定した版（取り込んだ版・それを写して保存せずに確定した版も同じ形）は、
        // 新しい実装の API の保存では作れないので、所有者の接続で入れる（Issue911TotalQuantityAcceptanceTests.InsertLegacyInsulinVersionAsync と同じ道）。
        // 1回量にも製剤量にも直せないので、変換できる行（1行目）があっても受付ごと送らない（MedicalDataDoseBasis の頓用の枝。HZ-111）。
        var r = await ReadyAsync(prescriptions: _ => [], beforeRecordFinalized: InsertLegacyPrnDailyVersionAsync);
        var before = await MdWrittenAsync(r.S.Tenant);

        var body = await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "dose-not-convertible");

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(0, await MdSubmissionsAsync(r.S.Tenant));
        Assert.Empty(Md().Received(r.S.Tenant.Id));
        Assert.Equal(0, _calls["FindMedicalDataAsync"]);
        Assert.Equal(0, _calls["SubmitMedicalDataAsync"]);
        var lines = body!["lines"]?.AsArray() ?? throw new Xunit.Sdk.XunitException($"本文に lines がない（推測 (3)）：{body.ToJsonString()}");
        Assert.Equal(2, (int?)Assert.Single(lines)!["lineNo"]);
    }

    /// <summary>
    /// 1行目：架空薬A錠 1回 1.5錠・1日3回・28日（変換できる）、2行目：架空薬A錠 1日量 3錠・頓用・5回（変換できない）の確定版を、所有者の接続で入れる。
    /// 書き手・確定者は準備の医師。
    /// </summary>
    private async Task InsertLegacyPrnDailyVersionAsync(Setup s, Masters m, string patientId, string encounterId)
    {
        var (rx, content, version) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new Npgsql.NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", s.Tenant.Id.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using var insert = new Npgsql.NpgsqlCommand("""
            INSERT INTO orders.prescription (id, tenant_id, patient_id, encounter_id, author, create_request_id)
            VALUES (@rx, @t, @p, @e, @a, gen_random_uuid());
            INSERT INTO orders.prescription_content (id, tenant_id, prescription_id, patient_id, dispensing, complete, created_by)
            VALUES (@c, @t, @rx, @p, 'outside', true, @a);
            INSERT INTO orders.prescription_line (tenant_id, content_id, content_complete, line_no, drug_release_id, drug_code, drug_name,
                dose_mode, dose_amount, dose_unit, dose_substance, dose_unit_decimals, dose_per, usage_release_id, usage_code, duration_kind, duration_value, note)
            VALUES (@t, @c, true, 1, @dr, @drug, @name, 'uniform', 1.5, 'tablet', 'product', 1, 'once', @ur, @tid, 'days', 28, ''),
                   (@t, @c, true, 2, @dr, @drug, @name, 'uniform', 3, 'tablet', 'product', 1, 'daily', @ur, @prn, 'times', 5, '');
            INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, correction_reason, content_id,
                content_complete, author, finalized_by, finalized_from_revision, finalize_request_id, patient_demographics_version)
            VALUES (@v, @t, @rx, @p, 1, NULL, NULL, @c, true, @a, @a, 1, gen_random_uuid(), 1);
            INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at, finalized_version_id)
            VALUES (@t, @rx, 1, @p, @a, @c, 1, now(), @v);
            """, connection, tx);
        foreach (var (name, value) in new (string, object)[]
                 {
                     ("rx", rx), ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("e", Guid.Parse(encounterId)), ("a", s.PhysicianStaff.StaffId),
                     ("c", content), ("v", version), ("dr", m.DrugRelease), ("drug", DrugA), ("name", DrugAName), ("ur", m.UsageRelease), ("tid", Tid), ("prn", Prn),
                 })
        {
            insert.Parameters.AddWithValue(name, value);
        }

        await insert.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
    }

    [Fact]
    [Trait("Req", "REQ-501-8")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD03_a_drug_without_a_claim_code_is_409_drug_claim_code_missing_listing_every_hit_line()
    {
        var r = await ReadyAsync(prescriptions: m => [[NoClaimLine(m, 1), OnceLine(m, 2), NoClaimLine(m, 3)]]);
        var before = await MdWrittenAsync(r.S.Tenant);

        var body = await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, "drug-claim-code-missing");

        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        var lines = body!["lines"]?.AsArray() ?? throw new Xunit.Sdk.XunitException($"本文に lines がない（推測 (3)）：{body.ToJsonString()}");
        Assert.Equal([1, 3], lines.Select(l => (int)l!["lineNo"]!).Order().ToArray());
        Assert.Contains(DrugNoClaimName, Plain(body), StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("physician")]
    [InlineData("department")]
    public async Task MD03_without_the_physician_or_department_link_the_send_is_409_and_nothing_reaches_the_mock(string missing)
    {
        var r = await ReadyAsync(ReceiptSystemOwner);
        // 結び付けの後に、対応を所有者の接続で外す（今の対応の行を消す）
        var table = missing == "physician" ? "physician_link_current" : "department_link_current";
        await ScalarAdminAsync($"DELETE FROM billing_link.{table} WHERE tenant_id = @t", ("t", r.S.Tenant.Id));
        var before = await MdWrittenAsync(r.S.Tenant);

        await AssertStatusAsync(await SendMdAsync(r), HttpStatusCode.Conflict, missing == "physician" ? "physician-link-missing" : "department-link-missing");
        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Empty(Md().Received(r.S.Tenant.Id));
    }

    // ======================= 二重に送った（MD-12） =======================

    [Fact]
    [Trait("Req", "REQ-503-4")]
    public async Task MD12_the_same_idempotency_key_returns_the_current_state_and_a_different_key_is_409_already_submitted()
    {
        var r = await ReadyAsync();
        var key = Guid.NewGuid();
        var first = await SendMdOkAsync(r, key);

        var again = await SendMdOkAsync(r, key);
        Assert.Equal(SubmissionIdOf(first), SubmissionIdOf(again));
        await AssertStatusAsync(await SendMdAsync(r, Guid.NewGuid()), HttpStatusCode.Conflict, "already-submitted");

        Assert.Equal(1, await MdSubmissionsAsync(r.S.Tenant));
        Assert.Single(Md().Received(r.S.Tenant.Id));
        Assert.Equal(1, _calls["SubmitMedicalDataAsync"]);

        // 同じ鍵を別の受付で使うと 409 idempotency-key-reused
        var other = await ReadyAsync(setup: r.S, masters: r.M, person: 2);
        await AssertStatusAsync(await SendMdAsync(other, key), HttpStatusCode.Conflict, "idempotency-key-reused");
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD12_a_second_encounter_linked_to_another_receipt_visit_on_the_same_key_is_409_same_day_medical_data_submitted()
    {
        // receipt_system：同じ患者・同じ日・同じ診療科の2つのレセコンの受付を、2つの ZERO の受付に結び付けた
        var first = await ReadyAsync(ReceiptSystemOwner);
        var s = first.S;
        var e2 = await EncounterAsync(s, first.PatientId, sameDayReason: "同じ日の再診（試験）");
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e2, first.PatientId);
        revision = await SaveOkAsync(s.Physician, recordId, first.PatientId, e2, revision, "咳", "所見", "評価", "計画");
        _ = await FinalizedRxAsync(s, e2, first.PatientId, OnceLine(first.M));
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, first.PatientId, e2, revision)).StatusCode);
        var nameKana = (string)Distinct(1)["nameKana"]!;
        var birth = DateOnly.ParseExact((string)Distinct(1)["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var secondRef = ReceiptSide(s.Tenant.Id, first.Number, first.Today, nameKana, birth, "01", time: new TimeOnly(14, 0));
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e2, first.PatientId, first.Today, secondRef), HttpStatusCode.OK);

        Assert.Equal("accepted", Status(await SendMdOkAsync(first)));
        var body = await AssertStatusAsync(await SendMdAsync(s.Clerk, e2, first.PatientId), HttpStatusCode.Conflict, "same-day-medical-data-submitted");

        Assert.Contains(first.EncounterId, body!.ToJsonString(), StringComparison.Ordinal); // 同じ患者のときだけ受付IDを返す
        Assert.Equal(1, await MdSubmissionsAsync(s.Tenant));
        Assert.Single(Md().Received(s.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    public async Task MD12_two_sends_at_the_same_time_with_different_keys_make_one_submission_and_one_received_and_the_other_is_409()
    {
        var r = await ReadyAsync();
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendMdAsync(r, Guid.NewGuid())));

        Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.OK));
        Assert.All(responses.Where(x => x.StatusCode != HttpStatusCode.OK), x => Assert.Equal(HttpStatusCode.Conflict, x.StatusCode));
        Assert.Equal(1, await MdSubmissionsAsync(r.S.Tenant));
        Assert.Single(Md().Received(r.S.Tenant.Id));
    }

    // ======================= 下見（6.1 の GET） =======================

    [Fact]
    [Trait("Req", "REQ-501-8")]
    [Trait("Hazard", "HZ-106")]
    public async Task Preview_shows_the_patient_the_receipt_key_and_the_items_to_be_sent_and_writes_nothing_and_does_not_call_the_adapter()
    {
        var r = await ReadyAsync(ReceiptSystemOwner, prescriptions: m => [[OnceLine(m, 1), TimedLine(m, 2)]]);
        var before = await MdWrittenAsync(r.S.Tenant);

        var response = await PreviewAsync(r.S.Clerk, r.EncounterId);
        var body = await AssertStatusAsync(response, HttpStatusCode.OK);

        Assert.Equal(r.PatientId, (string?)body!["patientId"]);
        Assert.Equal(r.EncounterId, (string?)body["encounterId"]);
        var text = Plain(body);
        foreach (var expected in new[] { r.Number, "01", ClaimA, ClaimInsulin, DrugAName, "4.5" }) Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(0, _calls["FindMedicalDataAsync"]);
        Assert.Equal(0, _calls["SubmitMedicalDataAsync"]);
    }

    [Fact]
    [Trait("Req", "REQ-501-8")]
    public async Task Preview_shows_the_reason_and_the_hit_line_when_the_send_would_stop()
    {
        var r = await ReadyAsync(prescriptions: m => [[NotConvertibleLine(m, 1)]]);
        var body = await AssertStatusAsync(await PreviewAsync(r.S.Clerk, r.EncounterId), HttpStatusCode.OK);
        Assert.Contains("dose-not-convertible", body!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(0, await MdSubmissionsAsync(r.S.Tenant));
    }

    // ======================= 別の医療機関 =======================

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task Another_clinic_cannot_send_or_preview_the_encounter_of_this_clinic_and_gets_the_same_answer_as_for_a_missing_encounter()
    {
        var a = await ReadyAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        var send = await SendMdAsync(b.Clerk, a.EncounterId, a.PatientId);
        var missing = await SendMdAsync(b.Clerk, Guid.NewGuid().ToString(), a.PatientId);
        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
        Assert.Equal(missing.StatusCode, send.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PreviewAsync(b.Clerk, a.EncounterId)).StatusCode);
        Assert.Equal(0, await MdSubmissionsAsync(a.S.Tenant));
        Assert.Equal(0, _calls["SubmitMedicalDataAsync"]);
    }
}