using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Patients.Background;

/// <summary>
/// 既往歴・他院の処方薬の記録（#89、REQ-206、リスクA）の受入試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト。
/// 設計メモ docs/specs/patient-background.md 4.3〜4.5・6・7.2・10.2節）。HZ-406 の表の名前はそのまま使う。実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue89MedicalBackgroundAcceptanceTests : BackgroundTestBase
{
    // ---------- 1・2：記録と出どころ ----------

    [Theory]
    [Trait("Req", "REQ-206-2")]
    [InlineData(K.History)]
    [InlineData(K.Outside)]
    public async Task REQ206_2_entry_without_source_is_rejected(K kind)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        foreach (var source in new string?[] { null, "", "gossip" })
        {
            var body = Content(kind, "架空病A", pid);
            body["source"] = source;
            body["requestId"] = Guid.NewGuid().ToString();
            Assert.Equal(HttpStatusCode.BadRequest, (await s.Doctor.PostAsync(CreatePath(pid, kind), body)).StatusCode);
        }
        Assert.Equal(0, await CountRowsAsync("patients.background_entry", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-206-1")]
    public async Task REQ206_1_institution_prescriber_requires_a_name_and_otc_does_not()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var noName = Content(K.Outside, "架空薬B", pid);
        noName["prescriber"] = new JsonObject { ["kind"] = "institution" };
        noName["requestId"] = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Doctor.PostAsync(CreatePath(pid, K.Outside), noName)).StatusCode);

        var otc = Content(K.Outside, "架空サプリ", pid);
        otc["prescriber"] = new JsonObject { ["kind"] = "otc_supplement" };
        otc["requestId"] = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.Created, (await s.Doctor.PostAsync(CreatePath(pid, K.Outside), otc)).StatusCode);
    }

    [Theory]
    [Trait("Req", "REQ-206-1")]
    [InlineData(K.History)]
    [InlineData(K.Outside)]
    public async Task REQ206_1_unrecorded_section_is_unconfirmed_and_an_entry_makes_it_present(K kind)
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        Assert.Equal("unconfirmed", await StatusAsync(s.Nurse, pid, kind));
        await CreateOkAsync(s.Nurse, pid, kind);
        Assert.Equal(kind == K.Outside ? "active_present" : "present", await StatusAsync(s.Nurse, pid, kind));
    }

    // ---------- 3：追記だけ・区分は変わらない ----------

    [Fact]
    [Trait("Req", "REQ-206-3")]
    public async Task REQ206_3_correction_changing_section_is_409_immutable_and_writes_nothing()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.History, "架空病A");
        var before = await BackgroundCountsAsync(tenant);

        var r = await CorrectEntryAsync(s.Doctor, pid, K.History, e.EntryId, e.VersionId, "架空薬B", asKind: K.Outside);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("background-section-immutable"), ProblemType(await JsonOf(r)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    [Theory]
    [Trait("Req", "REQ-206-3")]
    [InlineData(K.History)]
    [InlineData(K.Outside)]
    public async Task REQ206_3_correction_keeps_history_and_retraction_needs_a_reason(K kind)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, kind, "架空旧名");
        var c = await CorrectEntryAsync(s.Doctor, pid, kind, e.EntryId, e.VersionId, "架空新名");
        Assert.True(c.IsSuccessStatusCode);
        var v2 = (string)(await JsonOf(c))!["versionId"]!;
        Assert.Equal(2, await CountRowsAsync(VersionTable(kind), tenant));
        Assert.Contains("架空旧名", (await ReadMedicalAsync(s.Doctor, pid, "history"))["history"]!.ToJsonString());

        Assert.Equal(HttpStatusCode.BadRequest, (await RetractAsync(s.Doctor, pid, kind, e.EntryId, v2, "  ")).StatusCode);
        Assert.Equal(2, await CountRowsAsync(VersionTable(kind), tenant));
    }

    // ---------- 5・6：他院の薬の服用終了（HZ-406） ----------

    [Fact]
    [Trait("Req", "REQ-206-5")]
    [Trait("Hazard", "HZ-406")]
    public async Task REQ206_5_discontinuing_last_active_entry_returns_status_to_unconfirmed()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Outside);

        var r = await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId);
        Assert.True(r.IsSuccessStatusCode);
        Assert.Equal("unconfirmed", await StatusAsync(s.Doctor, pid, K.Outside)); // none_confirmed にならない
    }

    [Fact]
    [Trait("Req", "REQ-206-5")]
    [Trait("Hazard", "HZ-406")]
    public async Task REQ206_5_only_discontinued_entries_show_unconfirmed_with_discontinued_list()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬B");
        await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId);

        var section = (await ReadMedicalAsync(s.Doctor, pid))["outsideMedications"]!;
        Assert.Equal("unconfirmed", (string)section["status"]!);
        Assert.Empty(section["activeEntries"]!.AsArray());
        Assert.Equal("架空薬B", (string)section["discontinuedEntries"]![0]!["drugName"]!);
    }

    [Fact]
    [Trait("Req", "REQ-206-5")]
    [Trait("Hazard", "HZ-406")]
    public async Task REQ206_5_none_confirmation_can_be_recorded_while_discontinued_entries_exist()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Outside);
        await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId);

        await NoneOkAsync(s.Doctor, pid, K.Outside);
        var section = (await ReadMedicalAsync(s.Doctor, pid))["outsideMedications"]!;
        Assert.Equal("none_confirmed", (string)section["status"]!);
        Assert.Single(section["discontinuedEntries"]!.AsArray());
    }

    [Fact]
    [Trait("Req", "REQ-206-5")]
    public async Task REQ206_5_none_confirmation_with_an_active_other_hospital_drug_is_409()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Outside);
        var before = await BackgroundCountsAsync(tenant);
        var r = await NoneAsync(s.Doctor, pid, K.Outside, e.StateEventId);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("background-entries-exist"), ProblemType(await JsonOf(r)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    [Fact]
    [Trait("Req", "REQ-206-6")]
    [Trait("Hazard", "HZ-406")]
    public async Task REQ206_6_discontinued_entry_is_listed_apart_with_end_period()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var gone = await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬終了");
        await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬継続");
        await DiscontinueAsync(s.Doctor, pid, gone.EntryId, gone.VersionId, "2026年11月");

        var section = (await ReadMedicalAsync(s.Doctor, pid))["outsideMedications"]!;
        Assert.Equal("架空薬継続", (string)section["activeEntries"]!.AsArray().Single()!["drugName"]!);
        var done = section["discontinuedEntries"]!.AsArray().Single()!;
        Assert.Equal("架空薬終了", (string)done["drugName"]!);
        Assert.Equal("2026年11月", (string)done["endedPeriod"]!);
        Assert.Equal("active_present", (string)section["status"]!);
    }

    [Fact]
    [Trait("Req", "REQ-206-6")]
    [Trait("Hazard", "HZ-406")]
    public async Task REQ206_6_discontinued_entry_cannot_be_discontinued_again()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Outside);
        var d = await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId);
        var v2 = (string)(await JsonOf(d))!["versionId"]!;
        var before = await BackgroundCountsAsync(tenant);

        var again = await DiscontinueAsync(s.Nurse, pid, e.EntryId, v2);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(Urn("background-entry-discontinued"), ProblemType(await JsonOf(again)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    [Fact]
    [Trait("Req", "REQ-206-6")]
    [Trait("Hazard", "HZ-406")]
    public async Task REQ206_6_discontinued_entry_can_be_retracted_and_rerecorded_as_active()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬B");
        var d = await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId);
        var v2 = (string)(await JsonOf(d))!["versionId"]!;

        Assert.True((await RetractAsync(s.Doctor, pid, K.Outside, e.EntryId, v2, "服用終了の誤り")).IsSuccessStatusCode);
        await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬B");
        var section = (await ReadMedicalAsync(s.Doctor, pid))["outsideMedications"]!;
        Assert.Single(section["activeEntries"]!.AsArray());
        Assert.Empty(section["discontinuedEntries"]!.AsArray());
        Assert.True(await CountRowsAsync("patients.background_section_event", tenant) >= 4); // 作成・服用終了・取り消し・作成
    }

    [Fact]
    [Trait("Req", "REQ-206-6")]
    public async Task REQ206_6_discontinuation_of_a_history_entry_is_404_and_writes_nothing()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.History);
        var before = await BackgroundCountsAsync(tenant);
        var r = await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId);
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    // ---------- 7：変わりない ----------

    [Fact]
    [Trait("Req", "REQ-206-7")]
    [Trait("Hazard", "HZ-406")]
    public async Task REQ206_7_reconfirm_on_discontinued_entry_is_rejected_and_writes_nothing()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Outside);
        var d = await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId);
        var v2 = (string)(await JsonOf(d))!["versionId"]!;
        var before = await BackgroundCountsAsync(tenant);

        var r = await ReconfirmOutsideAsync(s.Doctor, pid, e.EntryId, v2);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("background-entry-discontinued"), ProblemType(await JsonOf(r)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    private static Task<HttpResponseMessage> ReconfirmOutsideAsync(Browser b, string pid, string entryId, string versionId) =>
        b.PostAsync($"{EntriesBase(pid, K.Outside)}/{entryId}/reconfirmation", new JsonObject { ["patientId"] = pid, ["expectedVersionId"] = versionId });

    [Theory]
    [Trait("Req", "REQ-206-7")]
    [Trait("Hazard", "HZ-406")]
    [InlineData(K.History)]
    [InlineData(K.Outside)]
    public async Task REQ206_7_reconfirm_on_retracted_entry_is_rejected_and_writes_nothing(K kind)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, kind);
        var r1 = await RetractAsync(s.Doctor, pid, kind, e.EntryId, e.VersionId, "誤り");
        var v2 = (string)(await JsonOf(r1))!["versionId"]!;
        var before = await BackgroundCountsAsync(tenant);

        var r = await ReconfirmKindAsync(s.Doctor, pid, kind, e.EntryId, v2);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("background-entry-retracted"), ProblemType(await JsonOf(r)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    private static Task<HttpResponseMessage> ReconfirmKindAsync(Browser b, string pid, K kind, string entryId, string versionId) =>
        b.PostAsync($"{EntriesBase(pid, kind)}/{entryId}/reconfirmation", new JsonObject { ["patientId"] = pid, ["expectedVersionId"] = versionId });

    [Theory]
    [Trait("Req", "REQ-206-7")]
    [InlineData(K.History)]
    [InlineData(K.Outside)]
    public async Task REQ206_7_reconfirm_on_lost_effect_none_confirmation_is_rejected_and_writes_nothing(K kind)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await NoneOkAsync(s.Doctor, pid, kind);
        var stateAtNone = await StateEventIdAsync(s.Doctor, pid, kind);
        await CreateOkAsync(s.Nurse, pid, kind); // 件を足して「なし」が効力を失う
        var before = await BackgroundCountsAsync(tenant);

        // 今の stateEventId（件の作成の行）での「なしの変わりない」
        var r = await NoneReconfirmAsync(s.Doctor, pid, kind, await StateEventIdAsync(s.Doctor, pid, kind));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("none-confirmation-not-effective"), ProblemType(await JsonOf(r)));
        // 古い画面（件を足す前）の stateEventId なら、版が先に照らされて version-conflict
        var stale = await NoneReconfirmAsync(s.Doctor, pid, kind, stateAtNone);
        Assert.Equal(Urn("version-conflict"), ProblemType(await JsonOf(stale)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    [Theory]
    [Trait("Req", "REQ-206-7")]
    [InlineData(K.History)]
    [InlineData(K.Outside)]
    public async Task REQ206_7_none_reconfirmation_is_recorded_and_the_none_stays_effective(K kind)
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await NoneOkAsync(s.Doctor, pid, kind);
        var r = await NoneReconfirmAsync(s.Nurse, pid, kind, await StateEventIdAsync(s.Doctor, pid, kind));
        Assert.True(r.IsSuccessStatusCode);
        var section = await SectionOfAsync(s.Doctor, pid, kind);
        Assert.Equal("none_confirmed", (string)section["status"]!);
        Assert.NotNull(section["noneConfirmation"]!["lastCheckedAt"]);
    }

    [Fact]
    [Trait("Req", "REQ-206-7")]
    public async Task REQ206_7_none_reconfirmation_with_no_prior_none_is_409_not_effective()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var r = await NoneReconfirmAsync(s.Doctor, pid, K.History, null);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("none-confirmation-not-effective"), ProblemType(await JsonOf(r)));
        Assert.Equal(0, await CountRowsAsync("patients.background_section_event", tenant));
    }

    [Theory]
    [Trait("Req", "REQ-206-7")]
    [InlineData(K.History)]
    [InlineData(K.Outside)]
    public async Task REQ206_7_last_checked_date_is_shown_for_each_entry_and_content_is_unchanged(K kind)
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, kind, "架空病A");
        var before = ActiveEntries(await SectionOfAsync(s.Doctor, pid, kind), kind).Single()!;
        var firstChecked = (string)before["lastCheckedAt"]!;
        await Task.Delay(50, Ct);

        var r = await ReconfirmKindAsync(s.Nurse, pid, kind, e.EntryId, e.VersionId);
        Assert.True(r.IsSuccessStatusCode);
        var after = ActiveEntries(await SectionOfAsync(s.Doctor, pid, kind), kind).Single()!;
        Assert.True(DateTimeOffset.Parse((string)after["lastCheckedAt"]!, System.Globalization.CultureInfo.InvariantCulture) > DateTimeOffset.Parse(firstChecked, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(kind == K.History ? (string)before["conditionName"]! : (string)before["drugName"]!, kind == K.History ? (string)after["conditionName"]! : (string)after["drugName"]!);
        Assert.Equal(2, (int)after["version"]!); // 変わりないも版になる
        Assert.NotNull(after["lastCheckedOn"]);
    }

    // ---------- 11：職種 ----------

    [Fact]
    [Trait("Req", "REQ-206-11")]
    public async Task REQ206_11_dietitian_is_403_on_all_medical_background_endpoints_and_clerk_is_403_on_writes()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Outside);
        var before = await BackgroundCountsAsync(tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await s.Dietitian.GetAsync($"{Api}/{pid}/medical-background")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Dietitian.GetAsync($"{Api}/{pid}/medical-background/entries/{e.EntryId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync(s.Dietitian, pid, K.History)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateAsync(s.Clerk, pid, K.Outside)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DiscontinueAsync(s.Clerk, pid, e.EntryId, e.VersionId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await NoneAsync(s.Clerk, pid, K.History, null)).StatusCode);
        Assert.Equal(before, await BackgroundCountsAsync(tenant));

        // 医事職員は見るだけ（読める）
        Assert.Equal(HttpStatusCode.OK, (await s.Clerk.GetAsync($"{Api}/{pid}/medical-background")).StatusCode);
    }

    // ---------- 4：読む口は台帳と件の数の食い違いで 500、既往・他院の薬はまとめない ----------

    [Fact]
    [Trait("Req", "REQ-206-4")]
    public async Task REQ206_4_medical_background_response_has_no_allergy_style_summary()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var json = await ReadMedicalAsync(s.Doctor, pid);
        Assert.Null(json["summary"]);
        Assert.NotNull(json["medicalHistory"]);
        Assert.NotNull(json["outsideMedications"]);
    }

    [Fact]
    [Trait("Req", "REQ-206-9")]
    public async Task REQ206_9_when_the_audit_cannot_be_written_the_read_is_503_without_content()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬B");
        await using (await HoldAuditLockAsync(tenant))
        {
            var r = await s.Doctor.GetAsync($"{Api}/{pid}/medical-background");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
            await AssertBodyHasNoContentAsync(r, "架空薬B", "unconfirmed");
        }
    }

    [Fact]
    [Trait("Req", "REQ-206-10")]
    public async Task REQ206_10_audit_has_patient_id_and_no_content_for_medical_background_writes_and_reads()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Outside, "架空薬秘密");
        await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId);
        await ReadMedicalAsync(s.Doctor, pid);
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.background_entry_created", pid));
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.background_entry_discontinued", pid));
        Assert.False(await AuditRowsContainAsync(tenant, "架空薬秘密"));
        AssertLogsDoNotContain("架空薬秘密");
    }
}
