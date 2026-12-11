using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 予診（#531）の試験のうち、PR #593 のレビュー（臨床安全の必須2、セキュリティの S3、コードの必須4）で足りないと指摘された中心の確かめ。
/// 名前の PI-xx は設計メモ preinterview.md 11.1 の番号（6.9 の引用の読みは 11.1 に番号がないので、HZ-133 の名前で呼ぶ）。出てくる患者・職員・値はすべて架空。
/// </summary>
public sealed partial class Issue531PreinterviewTests
{
    private static string WithoutTraceId(string body) => Regex.Replace(body, "\"traceId\"\\s*:\\s*\"[^\"]*\"", "\"traceId\":\"-\"");

    /// <summary>引用の読み（#535 への約束。PreinterviewStore.ListQuotableAsync）を、作業の単位の中で呼ぶ。</summary>
    private async Task<IReadOnlyList<QuotableMeasurement>> QuotableAsync(Guid tenant, string patientId)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        var result = await scope.ServiceProvider.GetRequiredService<PreinterviewStore>().ListQuotableAsync(new PatientId(Guid.Parse(patientId)), Ct);
        await unitOfWork.RollbackAsync(Ct);
        return result;
    }

    // ---- 6.9・HZ-133：引用の読み（#535 への約束） ----

    [Fact]
    [Trait("Req", "REQ-106")]
    [Trait("Hazard", "HZ-133")]
    public async Task HZ133_quotable_measurements_are_only_current_versions_of_live_preinterviews_of_that_patient()
    {
        var w = await WorldAsync();
        // 予診1：版1（血圧 138/82・体重 58.4）を、版2（血圧 136/80）に訂正する
        var first = await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null,
            M(w.Item["systolic_bp"], "mm[Hg]", 138), M(w.Item["diastolic_bp"], "mm[Hg]", 82), M(w.Item["body_weight"], "kg", JsonNode.Parse("58.4")!)));
        var firstId = (string)first["preinterviewId"]!;
        var corrected = await w.Nurse.PostAsync($"{Pre}/{firstId}/corrections", CorrectBody(w, firstId, 1, "測り直した",
            Body(w.PatientId, w.AcceptedAt, null, M(w.Item["systolic_bp"], "mm[Hg]", 136), M(w.Item["diastolic_bp"], "mm[Hg]", 80))));
        Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
        var version2 = Guid.Parse((string)(await JsonOf(corrected))!["versionId"]!);
        // 予診2：脈拍 99 を記録して取り消す
        var second = await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null, M(w.Item["pulse_rate"], "/min", 99)));
        Assert.Equal(HttpStatusCode.OK, (await w.Nurse.PostAsync($"{Pre}/{second["preinterviewId"]}/void", VoidBody(w, 1, "別の患者の値だった"))).StatusCode);
        // 別の患者（P1'）の予診：体重 70.0
        var other = await RegisterOkAsync(w.S.Clerk, Person(2));
        var otherEncounter = await CreateOkAsync(w.S.Clerk, CreateBody(other.Id, w.S));
        await RecordOkAsync(w.Nurse, otherEncounter, Body(other.Id, w.AcceptedAt, null, M(w.Item["body_weight"], "kg", JsonNode.Parse("70.0")!)));

        var quotable = await QuotableAsync(w.S.Tenant.Id, w.PatientId);

        // 今の版（版2）の2つの値だけ。版1の 138・82・58.4、取消した 99、別の患者の 70.0 は出ない
        Assert.Equal(["mm[Hg]:136", "mm[Hg]:80"], quotable.Select(q => $"{MeasurementCodes.Code(q.Unit)}:{q.Value}").Order(StringComparer.Ordinal));
        Assert.All(quotable, q => Assert.Equal(w.PatientId, q.PatientId.Value.ToString()));
        Assert.All(quotable, q => Assert.Equal(version2, q.VersionId.Value));
        Assert.All(quotable, q => Assert.Equal(w.NurseStaff.StaffId, q.RecordedBy.Value));

        var otherQuotable = await QuotableAsync(w.S.Tenant.Id, other.Id);
        Assert.Equal(["70.0"], otherQuotable.Select(q => q.Value));
    }

    // ---- PI-12：管理栄養士の版の一覧と、訂正の権限 ----

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task PI12_dietitian_version_list_hides_values_only_in_earlier_versions_and_preinterview_without_height_weight_is_404()
    {
        var w = await WorldAsync();
        var (dietitian, _) = await LoginStaffAsync(w.S.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        // 版1：血圧・体重・聞き取り → 版2：体重だけ（訂正の理由つき）。取り消す（理由つき）
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, "聞き取りの架空の文",
            M(w.Item["systolic_bp"], "mm[Hg]", 138), M(w.Item["body_weight"], "kg", JsonNode.Parse("58.4")!)));
        var id = (string)created["preinterviewId"]!;
        Assert.Equal(HttpStatusCode.OK, (await w.Nurse.PostAsync($"{Pre}/{id}/corrections", CorrectBody(w, id, 1, "架空の訂正の理由",
            Body(w.PatientId, w.AcceptedAt, null, M(w.Item["body_weight"], "kg", JsonNode.Parse("58.6")!))))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Nurse.PostAsync($"{Pre}/{id}/void", VoidBody(w, 2, "架空の取消の理由"))).StatusCode);

        var response = await dietitian.GetAsync($"{Pre}/{id}/versions?patientId={w.PatientId}&encounterId={w.EncounterId}");
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var versions = JsonNode.Parse(raw)!["versions"]!.AsArray();
        Assert.Equal(2, versions.Count);
        Assert.Equal(["58.4"], versions[0]!["measurements"]!.AsArray().Select(m => (string)m!["value"]!)); // 前の版にだけあった血圧は出ない
        Assert.Equal(["58.6"], versions[1]!["measurements"]!.AsArray().Select(m => (string)m!["value"]!));
        Assert.All(versions, v => Assert.True((bool)v!["withheld"]!));
        Assert.All(versions, v => Assert.Equal(["measuredAt", "measurements", "profession", "recordedAt", "recordedBy", "versionId", "versionNumber", "withheld"],
            v!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal)));
        Assert.DoesNotContain("\"interview\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("correctionReason", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("\"reason\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("架空の", raw, StringComparison.Ordinal);

        // 身長・体重を一度も持たない予診は、管理栄養士には存在しないときと同じ本文の 404
        var noHw = await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, "架空", M(w.Item["pulse_rate"], "/min", 72)));
        var hidden = await dietitian.GetAsync($"{Pre}/{noHw["preinterviewId"]}/versions?patientId={w.PatientId}&encounterId={w.EncounterId}");
        var missing = await dietitian.GetAsync($"{Pre}/{Guid.NewGuid()}/versions?patientId={w.PatientId}&encounterId={w.EncounterId}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(WithoutTraceId(await missing.Content.ReadAsStringAsync(Ct)), WithoutTraceId(await hidden.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task PI12_dietitian_cannot_correct_own_height_weight_preinterview_into_one_with_blood_pressure_or_interview()
    {
        var w = await WorldAsync();
        var (dietitian, _) = await LoginStaffAsync(w.S.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        var hw = await RecordOkAsync(dietitian, w.EncounterId, Body(w.PatientId, w.AcceptedAt, null, M(w.Item["body_weight"], "kg", JsonNode.Parse("58.4")!)));
        var id = (string)hw["preinterviewId"]!;

        var withBp = await dietitian.PostAsync($"{Pre}/{id}/corrections", CorrectBody(w, id, 1, "架空",
            Body(w.PatientId, w.AcceptedAt, null, M(w.Item["body_weight"], "kg", JsonNode.Parse("58.4")!), M(w.Item["systolic_bp"], "mm[Hg]", 120))));
        Assert.Equal(HttpStatusCode.Forbidden, withBp.StatusCode);
        var withInterview = await dietitian.PostAsync($"{Pre}/{id}/corrections", CorrectBody(w, id, 1, "架空",
            Body(w.PatientId, w.AcceptedAt, "架空の聞き取り", M(w.Item["body_weight"], "kg", JsonNode.Parse("58.4")!))));
        Assert.Equal(HttpStatusCode.Forbidden, withInterview.StatusCode);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM records.preinterview_version"));

        // 身長・体重だけの訂正と取消はできる。記録した職種は管理栄養士
        Assert.Equal(HttpStatusCode.OK, (await dietitian.PostAsync($"{Pre}/{id}/corrections", CorrectBody(w, id, 1, "架空",
            Body(w.PatientId, w.AcceptedAt, null, M(w.Item["body_weight"], "kg", JsonNode.Parse("58.6")!))))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await dietitian.PostAsync($"{Pre}/{id}/void", VoidBody(w, 2, "架空"))).StatusCode);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM records.preinterview_version WHERE recorded_profession = 'dietitian'"));
    }

    // ---- PI-06：受付だけが違う照合（同じ患者の別の受付） ----

    [Fact]
    [Trait("Req", "REQ-204")]
    public async Task PI06_correct_void_and_versions_with_another_encounter_of_the_same_patient_are_409_and_write_nothing()
    {
        var w = await WorldAsync();
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        var id = (string)created["preinterviewId"]!;
        var sameDay = await CreateOkAsync(w.S.Clerk, CreateBody(w.PatientId, w.S, department: w.S.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）"));
        var denialsBefore = await CountAsync("SELECT count(*) FROM access.authorization_denial");

        var correct = CorrectBody(w, id, 1, "架空", Case01Body(w));
        correct["encounterId"] = sameDay;
        Assert.Equal(HttpStatusCode.Conflict, (await w.Nurse.PostAsync($"{Pre}/{id}/corrections", correct)).StatusCode);
        var voidBody = VoidBody(w, 1, "架空");
        voidBody["encounterId"] = sameDay;
        Assert.Equal(HttpStatusCode.Conflict, (await w.Nurse.PostAsync($"{Pre}/{id}/void", voidBody)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await w.Nurse.GetAsync($"{Pre}/{id}/versions?patientId={w.PatientId}&encounterId={sameDay}")).StatusCode);

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM records.preinterview_version"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM records.preinterview_voiding"));
        Assert.Equal(denialsBefore + 3, await CountAsync("SELECT count(*) FROM access.authorization_denial"));
    }

    // ---- 監査（8節）：訂正・取消の行と患者ID、値・聞き取り・理由を入れない、照合の失敗 ----

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task PI_audit_records_correction_and_void_with_patient_and_no_values_interview_or_reasons_and_mismatch_is_audited_as_denied()
    {
        var w = await WorldAsync();
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Body(w.PatientId, w.AcceptedAt, "監査に出てはならない聞き取り",
            M(w.Item["systolic_bp"], "mm[Hg]", 147)));
        var id = (string)created["preinterviewId"]!;
        Assert.Equal(HttpStatusCode.OK, (await w.Nurse.PostAsync($"{Pre}/{id}/corrections", CorrectBody(w, id, 1, "監査に出てはならない訂正の理由",
            Body(w.PatientId, w.AcceptedAt, "監査に出てはならない聞き取り2", M(w.Item["systolic_bp"], "mm[Hg]", 146))))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await w.Nurse.PostAsync($"{Pre}/{id}/void", VoidBody(w, 2, "監査に出てはならない取消の理由"))).StatusCode);

        var patient = Guid.Parse(w.PatientId);
        foreach (var action in new[] { "preinterview.recorded", "preinterview.corrected", "preinterview.voided" })
        {
            Assert.Equal(1, await ScalarLongAsync2("SELECT count(*) FROM audit.audit_entry WHERE action = @a AND patient_id = @p AND outcome = 'succeeded'", ("a", action), ("p", patient)));
        }

        var all = await ScalarAdminAsync("SELECT string_agg(to_jsonb(e)::text, '\n') FROM audit.audit_entry e");
        var text = (string)all!;
        Assert.DoesNotContain("監査に出てはならない", text, StringComparison.Ordinal);

        // 照合の失敗（別の患者の patientId で訂正）は authorization.denied の監査と拒否の記録が残り、訂正の監査は増えない
        var other = await RegisterOkAsync(w.S.Clerk, Person(2));
        var deniedBefore = await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE action = 'authorization.denied'");
        var mismatch = CorrectBody(w, id, 2, "架空", Case01Body(w));
        mismatch["patientId"] = other.Id;
        Assert.Equal(HttpStatusCode.Conflict, (await w.Nurse.PostAsync($"{Pre}/{id}/corrections", mismatch)).StatusCode);
        Assert.Equal(deniedBefore + 1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE action = 'authorization.denied'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE action = 'preinterview.corrected'"));
    }

    private async Task<long> ScalarLongAsync2(string sql, params (string Name, object Value)[] parameters) =>
        Convert.ToInt64(await ScalarAdminAsync(sql, parameters), System.Globalization.CultureInfo.InvariantCulture);

    // ---- PI-11：状態を列挙して変換が漏れないこと（サーバー側） ----

    [Fact]
    [Trait("Req", "REQ-105")]
    public void PI11_every_encounter_status_has_a_code_that_round_trips_and_a_fhir_status()
    {
        var summaryOf = (EncounterStatus status) => new EncounterSummary(
            EncounterId.New(), PatientId.New(), new DateOnly(2026, 12, 4), new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero),
            DepartmentId.New(), "01", "内科", StaffId.New(), VisitKind.First, status);
        foreach (var status in Enum.GetValues<EncounterStatus>())
        {
            var code = EncounterStatusCodeNames.Of(status);
            Assert.False(string.IsNullOrEmpty(code), $"{status} に符号がない");
            Assert.Equal(status, EncounterStatusCodes.Parse(code));
            var fhir = Zero.Modules.FhirApi.FhirConversion.ToEncounter(summaryOf(status), new Dictionary<StaffId, string>());
            Assert.NotNull(fhir.Status);
        }

        Assert.Equal("pre_examined", EncounterStatusCodeNames.Of(EncounterStatus.PreExamined));
        Assert.Equal(Hl7.Fhir.Model.Encounter.EncounterStatus.Arrived,
            Zero.Modules.FhirApi.FhirConversion.ToEncounter(summaryOf(EncounterStatus.PreExamined), new Dictionary<StaffId, string>()).Status);
    }

    // ---- PI-16：同時の書き込み ----

    [Fact]
    [Trait("Req", "REQ-106")]
    public async Task PI16_concurrent_creates_on_the_same_encounter_both_succeed_one_by_one_and_same_request_id_on_two_encounters_is_409_not_500()
    {
        var w = await WorldAsync();
        var bodies = Enumerable.Range(0, 2).Select(_ => Case01Body(w)).ToArray();
        var both = await Task.WhenAll(bodies.Select(b => RecordAsync(w.Nurse, w.EncounterId, b)));
        Assert.All(both, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM records.preinterview"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM reception.encounter_status_change WHERE cause = 'preinterview_recorded'"));

        // 同じ職員・同じ requestId を、別々の受付へ同時に送る（受付のロックが別なので、一意制約で止まる）
        var other = await RegisterOkAsync(w.S.Clerk, Person(2));
        var e2 = await CreateOkAsync(w.S.Clerk, CreateBody(other.Id, w.S));
        var e3Patient = await RegisterOkAsync(w.S.Clerk, Person(3));
        var e3 = await CreateOkAsync(w.S.Clerk, CreateBody(e3Patient.Id, w.S));
        var requestId = Guid.NewGuid().ToString();
        var toE2 = Body(other.Id, w.AcceptedAt, "架空", M(w.Item["pulse_rate"], "/min", 70));
        toE2["requestId"] = requestId;
        var toE3 = Body(e3Patient.Id, w.AcceptedAt, "架空", M(w.Item["pulse_rate"], "/min", 70));
        toE3["requestId"] = requestId;
        var raced = await Task.WhenAll(RecordAsync(w.Nurse, e2, toE2), RecordAsync(w.Nurse, e3, toE3));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], raced.Select(r => r.StatusCode).Order());
        var conflict = raced.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.EndsWith("request-id-reused", await ProblemTypeAsync(conflict), StringComparison.Ordinal);
        Assert.Equal(3, await CountAsync("SELECT count(*) FROM records.preinterview"));
    }
}
