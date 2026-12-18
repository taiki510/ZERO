using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 手での戻しの DB の守り（RL-14）、口の登録（RL-21）、主な防御を操作の順番を入れ替えて確かめる試験（RL-13。design-and-verification.md 3.5）。
/// 実装より先に、実装者とは別に qa が書いた（#545、リスクA）。設計メモ docs/specs/reception-list-remaining.md の 4.3・5.2・6.1・6.3、12.1。
/// DB の守りは、正しい組（通る）と1か所だけ崩した組（拒まれる）を並べ、SQL が別の理由で落ちていないことを確かめる。CHECK は 23514、権限は 42501。
/// </summary>
public sealed class Issue545RevertDatabaseTests : Issue545Base
{
    // ======================= RL-14：DB の守り =======================

    /// <summary>「診察中」の受付（番号 2）に、手での戻しの遷移の行を足す SQL（いまの状態も合わせて更新する）。</summary>
    private static string ManualRevertSql(string from, string to, string reason, string requestId, string changedByKind = "'staff'") => $"""
        INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, request_id, changed_by, changed_by_kind)
        VALUES (gen_random_uuid(), @t, @e, @next, {from}, {to}, 'manual_revert', {reason}, {requestId}, @by, {changedByKind});
        UPDATE reception.encounter_state SET status = {to}, last_sequence = @next, updated_at = now() WHERE tenant_id = @t AND encounter_id = @e;
        """;

    private async Task<(Setup S, string E, (string, object?)[] Args)> InExaminationAsync()
    {
        var s = await SetUpReceptionAsync();
        var (e, p) = await AcceptedAsync(s, 1);
        await StartOkAsync(s.Physician, e, p);
        return (s, e, [("t", s.Tenant.Id), ("e", Guid.Parse(e)), ("next", await SequenceAsync(e) + 1), ("by", s.ClerkStaffId)]);
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-109")]
    [Trait("Hazard", "HZ-163")]
    public async Task RL14_a_manual_revert_row_without_reason_or_request_id_outside_the_table_with_null_from_or_by_the_system_is_refused_by_check()
    {
        var (s, _, args) = await InExaminationAsync();
        const string ok = "'架空の理由'";

        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, ManualRevertSql("'in_examination'", "'accepted'", "NULL", "gen_random_uuid()"), args)); // 理由なし
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, ManualRevertSql("'in_examination'", "'accepted'", "'　 '", "gen_random_uuid()"), args)); // 空白だけ
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, ManualRevertSql("'in_examination'", "'accepted'", $"'{new string('架', 201)}'", "gen_random_uuid()"), args));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, ManualRevertSql("'in_examination'", "'accepted'", ok, "NULL"), args)); // request_id なし
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, ManualRevertSql("'in_examination'", "'examination_finished'", ok, "gen_random_uuid()"), args)); // 表にない組
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, ManualRevertSql("'awaiting_billing'", "'examination_finished'", ok, "gen_random_uuid()"), args));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, ManualRevertSql("NULL", "'accepted'", ok, "gen_random_uuid()"), args)); // from が NULL（IN が NULL になって素通りしない）
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, ManualRevertSql("'in_examination'", "'accepted'", ok, "gen_random_uuid()", "'system'"), args)); // 職員でない主体
        Assert.Null(await AppSqlStateAsync(s.Tenant.Id, ManualRevertSql("'in_examination'", "'accepted'", ok, "gen_random_uuid()"), args)); // 正しい組は通る
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    public async Task RL14_other_causes_cannot_carry_a_request_id_or_a_reason_and_request_ids_are_unique_per_staff()
    {
        var (s, e, args) = await InExaminationAsync();
        // record_finalized は前からある出どころの CHECK（ck_encounter_status_change_source）で source_id が要る（設計メモ 6.1 で変えない）。
        // source_id を付けて、拒まれるのが理由・request_id の CHECK だけによるようにする（付けないと3つとも出どころの CHECK で落ちる）。
        const string started = """
            INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, request_id, changed_by, source_id)
            VALUES (gen_random_uuid(), @t, @e, @next, 'in_examination', 'examination_finished', 'record_finalized', {0}, {1}, @by, gen_random_uuid());
            UPDATE reception.encounter_state SET status = 'examination_finished', last_sequence = @next, updated_at = now() WHERE tenant_id = @t AND encounter_id = @e;
            """;
        Assert.Equal(PostgresErrorCodes.CheckViolation, await OwnerSqlStateAsync(s.Tenant.Id, string.Format(System.Globalization.CultureInfo.InvariantCulture, started, "NULL", "gen_random_uuid()"), args));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await OwnerSqlStateAsync(s.Tenant.Id, string.Format(System.Globalization.CultureInfo.InvariantCulture, started, "'架空の理由'", "NULL"), args));
        Assert.Null(await OwnerSqlStateAsync(s.Tenant.Id, string.Format(System.Globalization.CultureInfo.InvariantCulture, started, "NULL", "NULL"), args));

        // 同じ職員の同じ request_id は2つ目を一意の索引で拒む
        var p = (string)(await ScalarAdminAsync("SELECT patient_id::text FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(e))))!;
        var requestId = Guid.NewGuid();
        await RevertOkAsync(s.Clerk, e, p, "accepted", requestId: requestId);
        await StartOkAsync(s.Physician, e, p);
        var next = await SequenceAsync(e) + 1;
        var reused = ManualRevertSql("'in_examination'", "'accepted'", "'架空の理由'", "@rid");
        Assert.Equal(PostgresErrorCodes.UniqueViolation, await AppSqlStateAsync(s.Tenant.Id, reused, ("t", s.Tenant.Id), ("e", Guid.Parse(e)), ("next", next), ("by", s.ClerkStaffId), ("rid", requestId)));
        Assert.Null(await AppSqlStateAsync(s.Tenant.Id, reused, ("t", s.Tenant.Id), ("e", Guid.Parse(e)), ("next", next), ("by", s.PhysicianStaff.StaffId), ("rid", requestId))); // 別の職員なら通る
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Req", "REQ-105-4")]
    public async Task RL14_the_app_cannot_update_or_delete_manual_revert_rows_or_setting_changes()
    {
        var s = await SetUpReceptionAsync();
        var (e, p) = await AcceptedAsync(s, 1);
        await StartOkAsync(s.Physician, e, p);
        await RevertOkAsync(s.Clerk, e, p, "accepted");
        await SetLabelsAsync(s, new JsonObject { ["pre_examined"] = "測定済み" });
        (string, object?)[] args = [("t", s.Tenant.Id)];

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSqlStateAsync(s.Tenant.Id, "UPDATE reception.encounter_status_change SET reason = '架空の別の理由' WHERE tenant_id = @t AND cause = 'manual_revert';", args));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSqlStateAsync(s.Tenant.Id, "DELETE FROM reception.encounter_status_change WHERE tenant_id = @t AND cause = 'manual_revert';", args));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSqlStateAsync(s.Tenant.Id, "UPDATE reception.setting_change SET reason = '架空' WHERE tenant_id = @t;", args));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSqlStateAsync(s.Tenant.Id, "DELETE FROM reception.setting_change WHERE tenant_id = @t;", args));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await AppSqlStateAsync(s.Tenant.Id, "TRUNCATE reception.setting_change;", args));
        Assert.Null(await AppSqlStateAsync(s.Tenant.Id, "SELECT count(*) FROM reception.setting_change WHERE tenant_id = @t;", args)); // 読むのは通る（試験の SQL の誤りでない）
    }

    [Fact]
    [Trait("Req", "REQ-105-4")]
    public async Task RL14_setting_change_rows_need_a_reason_a_reception_key_and_a_positive_unique_revision()
    {
        var s = await SetUpReceptionAsync();
        const string insert = """
            INSERT INTO reception.setting_change (id, tenant_id, key, revision, old_value, value, reason, changed_by)
            VALUES (gen_random_uuid(), @t, {0}, {1}, NULL, '{{}}'::jsonb, {2}, @by);
            """;
        static string Sql(string key, string revision, string reason) => string.Format(System.Globalization.CultureInfo.InvariantCulture, insert, key, revision, reason);
        (string, object?)[] args = [("t", s.Tenant.Id), ("by", s.ClerkStaffId)];

        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, Sql("'billing_link.send_trigger'", "1", "'架空'"), args));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, Sql("'reception.status_labels'", "0", "'架空'"), args));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await AppSqlStateAsync(s.Tenant.Id, Sql("'reception.status_labels'", "1", "' '"), args));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, await AppSqlStateAsync(s.Tenant.Id, Sql("'reception.status_labels'", "1", "NULL"), args));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, await AppSqlStateAsync(s.Tenant.Id, Sql("'reception.status_labels'", "1", "'架空'") + Sql("'reception.status_labels'", "1", "'架空'"), args));
        Assert.Null(await AppSqlStateAsync(s.Tenant.Id, Sql("'reception.status_labels'", "1", "'架空'"), args));
    }

    // ======================= RL-21：口の登録 =======================

    private static Type ReceptionType(string name) =>
        Assembly.Load("Zero.Modules.Reception").GetTypes().SingleOrDefault(t => t.Name == name)
        ?? throw new Xunit.Sdk.XunitException($"Zero.Modules.Reception に {name} がない（設計メモ 5.2）");

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-157")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL21_the_billing_link_implements_the_revert_blockers_and_records_and_orders_implement_open_work()
    {
        await SetUpReceptionAsync(); // ホストを起動する
        var blockers = Services.GetServices(ReceptionType("IEncounterRevertBlockers")).Select(x => x!.GetType().Assembly.GetName().Name).ToArray();
        var openWork = Services.GetServices(ReceptionType("IEncounterOpenWork")).Select(x => x!.GetType().Assembly.GetName().Name).ToArray();

        Assert.Contains("Zero.Modules.BillingLink", blockers);
        Assert.Contains("Zero.Modules.Records", openWork);
        Assert.Contains("Zero.Modules.Orders", openWork);
        Assert.True(ReceptionType("IEncounterRevertBlockers").IsPublic);
        Assert.True(ReceptionType("IEncounterOpenWork").IsPublic);
        Assert.True(ReceptionType("EncounterRevertBlocker").IsEnum);
        Assert.Contains("BillingActivity", Enum.GetNames(ReceptionType("EncounterRevertBlocker")));
    }

    // ======================= RL-13：順番を入れ替えても成り立つべきこと =======================

    private const int Seed = 545;

    private sealed record Item(string EncounterId, string PatientId, string? AppointmentId);

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-157")]
    [Trait("Hazard", "HZ-161")]
    [Trait("Hazard", "HZ-163")]
    public async Task RL13_seed_545_random_orders_of_reception_records_billing_and_revert_keep_the_invariants_after_every_step()
    {
        var random = new Random(Seed);
        var s = await SetUpReceptionAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await UseOnFinalizeAsync(s); // 確定と同時の送信の仕事も混ぜる
        var nurse = await NurseOfAsync(s);
        var today = await DbTodayAsync();
        var items = new List<Item>();
        var ops = new List<string>();
        var person = 0;
        string[] kinds = ["create", "create_from_appointment", "pre_examine", "start", "finish", "revert", "send", "round", "void_record", "cancel", "foreign_read"];

        for (var step = 0; step < 45; step++)
        {
            var kind = items.Count < 2 ? "create" : kinds[random.Next(kinds.Length)];
            var target = items.Count == 0 ? null : items[random.Next(items.Count)];
            ops.Add(kind);
            var where = $"種 {Seed}、{step + 1} 手目、操作の列：{string.Join(" → ", ops)}";
            HttpResponseMessage? response = null;
            switch (kind)
            {
                case "create":
                case "create_from_appointment":
                {
                    var p = await PatientAsync(s, ++person, NewNumber()); // レセコンの患者番号の対応つき（送れる）
                    var body = CreateBody(p.PatientId, s);
                    string? appointment = null;
                    if (kind == "create_from_appointment")
                    {
                        appointment = await SeedBookedAsync(s, p.PatientId, today, "00:00");
                        body["appointmentId"] = appointment;
                    }

                    items.Add(new Item(await CreateOkAsync(s.Clerk, body), p.PatientId, appointment));
                    break;
                }

                case "pre_examine":
                    response = await nurse.PostAsync($"{Enc}/{target!.EncounterId}/preinterviews", new JsonObject
                    {
                        ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = target.PatientId,
                        ["measuredAt"] = (await GetEncounterAsync(nurse, target.EncounterId))["acceptedAt"]!.GetValue<DateTimeOffset>().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                        ["measurements"] = new JsonArray(), ["interview"] = "架空の聞き取り",
                    });
                    break;
                case "start":
                    response = await StartAsync(s.Physician, target!.EncounterId, target.PatientId);
                    break;
                case "finish":
                {
                    var created = await CreateRecordAsync(s.Physician, target!.EncounterId, target.PatientId);
                    if (created.StatusCode != HttpStatusCode.Created) { response = created; break; }
                    var json = (await JsonOf(created))!;
                    var acceptedAt = (await GetEncounterAsync(s.Physician, target.EncounterId))["acceptedAt"]!.GetValue<DateTimeOffset>();
                    var saved = await SaveAsync(s.Physician, (string)json["recordId"]!, SaveBody(target.PatientId, target.EncounterId, (int)json["revision"]!, "架空の訴え", "", "", "", acceptedAt));
                    response = saved.StatusCode != HttpStatusCode.OK
                        ? saved
                        : await FinalizeAsync(s.Physician, (string)json["recordId"]!, target.PatientId, target.EncounterId, (int)(await JsonOf(saved))!["revision"]!);
                    break;
                }

                case "revert":
                {
                    var one = await GetEncounterAsync(s.Physician, target!.EncounterId);
                    var to = RevertToOf(one) ?? new[] { "accepted", "pre_examined", "in_examination" }[random.Next(3)];
                    response = await RevertAsync(s.Physician, target.EncounterId, RevertBody(target.PatientId, (string)one["status"]!, to, (long)one["statusSequence"]!));
                    break;
                }

                case "send":
                    response = await SubmitAsync(s.Clerk, target!.EncounterId, target.PatientId);
                    break;
                case "round":
                    await RoundAsync(s, tolerateErrors: true);
                    break;
                case "void_record":
                {
                    var live = await RowsAdminAsync("""
                        SELECT c.id AS record_id, v.id AS version_id FROM records.clinical_record c
                        JOIN records.record_version v ON v.tenant_id = c.tenant_id AND v.record_id = c.id
                        WHERE c.encounter_id = @e AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.tenant_id = c.tenant_id AND x.record_id = c.id)
                        ORDER BY v.version_number DESC LIMIT 1
                        """, ("e", Guid.Parse(target!.EncounterId)));
                    if (live.Count == 0) break;
                    response = await s.Physician.PostAsync($"/api/records/{live[0]["record_id"]}/void", new JsonObject
                    {
                        ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = target.PatientId, ["encounterId"] = target.EncounterId,
                        ["versionId"] = live[0]["version_id"]!.ToString(), ["reason"] = "架空の理由：別の患者の受付に書いた",
                    });
                    break;
                }

                case "cancel":
                    response = await CancelAsync(s.Clerk, target!.EncounterId, target.PatientId, "架空の理由：来院していない");
                    break;
                default: // 別の医療機関の職員の読み
                {
                    var foreign = await other.Clerk.GetAsync(Enc);
                    var text = await foreign.Content.ReadAsStringAsync(Ct);
                    Assert.True(items.TrueForAll(i => !text.Contains(i.EncounterId, StringComparison.OrdinalIgnoreCase)), $"{where}：別の医療機関の一覧に受付が見えた");
                    Assert.Equal(HttpStatusCode.NotFound, (await other.Clerk.GetAsync($"{Enc}/{target!.EncounterId}")).StatusCode);
                    break;
                }
            }

            if (response is not null) Assert.True((int)response.StatusCode < 500, $"{where}：{(int)response.StatusCode}");
            Assert.True(await ViolationsAsync(s) == 0, $"{where}：不変条件が破れた（{await ViolationDetailAsync(s)}）");
        }
    }

    private const string ViolationParts = """
        SELECT
        -- 4.3 の1・2：会計連携の送信・照会の行のある受付は「診察終了」以後（取消を含む）
          (SELECT count(*) FROM reception.encounter_state st WHERE st.tenant_id = @t AND st.status IN ('accepted','pre_examined','in_examination')
             AND (EXISTS (SELECT 1 FROM billing_link.submission b WHERE b.tenant_id = st.tenant_id AND b.encounter_id = st.encounter_id)
               OR EXISTS (SELECT 1 FROM billing_link.settlement_inquiry q WHERE q.tenant_id = st.tenant_id AND q.encounter_id = st.encounter_id))) AS billing_before_finished,
        -- 4.3 の1：「会計待ち」には来院の送信がある
          (SELECT count(*) FROM reception.encounter_state st WHERE st.tenant_id = @t AND st.status = 'awaiting_billing'
             AND NOT EXISTS (SELECT 1 FROM billing_link.submission b WHERE b.tenant_id = st.tenant_id AND b.encounter_id = st.encounter_id)) AS awaiting_without_send,
        -- 終わりのない確定と同時の送信の仕事のある受付は「診察終了」以後
          (SELECT count(*) FROM billing_link.auto_send_request q JOIN reception.encounter_state st ON st.tenant_id = q.tenant_id AND st.encounter_id = q.encounter_id
             WHERE q.tenant_id = @t AND st.status IN ('accepted','pre_examined','in_examination')
               AND NOT EXISTS (SELECT 1 FROM billing_link.auto_send_outcome o WHERE o.tenant_id = q.tenant_id AND o.request_id = q.id)) AS open_job_before_finished,
        -- 4.3 の4：「受付済み」「予診済み」の受付は一度も記録の確定で進んでいない
          (SELECT count(*) FROM reception.encounter_state st WHERE st.tenant_id = @t AND st.status IN ('accepted','pre_examined')
             AND EXISTS (SELECT 1 FROM reception.encounter_status_change c WHERE c.tenant_id = st.tenant_id AND c.encounter_id = st.encounter_id AND c.to_status = 'examination_finished')) AS finished_then_before,
        -- 4.3 の5：いまの状態 = 最後の遷移の行き先、番号が欠けない
          (SELECT count(*) FROM reception.encounter_state st WHERE st.tenant_id = @t AND (
             st.last_sequence <> (SELECT count(*) FROM reception.encounter_status_change c WHERE c.tenant_id = st.tenant_id AND c.encounter_id = st.encounter_id)
             OR st.status IS DISTINCT FROM (SELECT c.to_status FROM reception.encounter_status_change c WHERE c.tenant_id = st.tenant_id AND c.encounter_id = st.encounter_id ORDER BY c.sequence DESC LIMIT 1))) AS state_mismatch,
        -- appointments.md 6.2 の1(c)：来院・受診済みの予約の最後の出来事の受付は、取り消していない受付
          (SELECT count(*) FROM reception.appointment_state a
             JOIN reception.appointment_event ev ON ev.tenant_id = a.tenant_id AND ev.appointment_id = a.appointment_id AND ev.sequence = a.last_sequence
             WHERE a.tenant_id = @t AND a.status IN ('arrived','fulfilled') AND NOT EXISTS (
               SELECT 1 FROM reception.encounter_state st WHERE st.tenant_id = a.tenant_id AND st.encounter_id = ev.encounter_id AND st.status <> 'cancelled')) AS appointment_link
        """;

    private async Task<long> ViolationsAsync(Setup s)
    {
        var row = (await RowsAdminAsync(ViolationParts, ("t", s.Tenant.Id)))[0];
        return row.Values.Sum(v => Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture));
    }

    private async Task<string> ViolationDetailAsync(Setup s) =>
        string.Join("、", (await RowsAdminAsync(ViolationParts, ("t", s.Tenant.Id)))[0].Select(kv => $"{kv.Key}={kv.Value}"));
}
