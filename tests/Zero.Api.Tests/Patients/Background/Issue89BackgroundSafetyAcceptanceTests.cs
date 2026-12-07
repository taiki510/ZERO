using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Patients.Background;

/// <summary>
/// アレルギー・既往・他院の処方薬（#89、リスクA）の受入試験のうち、危険事象の守り：HZ-402（患者の取り違え）、HZ-403（版の照らし合わせ）、
/// REQ-703（別の医療機関から届かない。ISO）、HZ-408 の自動の読み直しの口（openToken）、未認証、そして操作の順番を乱数で入れ替えても成り立つこと
/// （docs/process/design-and-verification.md 3.5。乱数の種は固定し、落ちたときは種と操作の列を失敗の文に出す）。
/// 設計メモ docs/specs/patient-background.md の5.1・5.2・7.1・8・10.2・10.4節。実装前の受入テスト（Status=Pending。実装の PR で外す）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue89BackgroundSafetyAcceptanceTests : BackgroundTestBase
{
    // ---------- HZ-402：別の患者 ----------

    public static TheoryData<string> EightOperations() => new() { "create", "correct", "retract", "discontinue", "reconfirm", "none", "none-reconfirm", "retract-discontinued" };

    /// <summary>他院の薬の区分で、8操作のどれでも使える準備。operation が必要とする件・版・台帳の行を整える。</summary>
    private sealed record Ready(string Pid, Entry? Entry, string VersionId, string? StateEventId);

    private static async Task<Ready> PrepareAsync(Staff s, string pid, string operation)
    {
        Entry? e = null;
        var versionId = "";
        switch (operation)
        {
            case "correct" or "retract" or "discontinue" or "reconfirm":
                e = await CreateOkAsync(s.Doctor, pid, K.Outside);
                versionId = e.VersionId;
                break;
            case "retract-discontinued":
                e = await CreateOkAsync(s.Doctor, pid, K.Outside);
                var d = await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId);
                versionId = (string)(await JsonOf(d))!["versionId"]!;
                break;
            case "none-reconfirm":
                await NoneOkAsync(s.Doctor, pid, K.Outside);
                break;
        }
        return new Ready(pid, e, versionId, await StateEventIdAsync(s.Doctor, pid, K.Outside));
    }

    private static Task<HttpResponseMessage> SendAsync(Browser b, string operation, string pathPid, Ready r, string bodyPid, string? entryOverride = null, string? stateOverride = null)
    {
        var entryId = entryOverride ?? r.Entry?.EntryId ?? Guid.NewGuid().ToString();
        return operation switch
        {
            "create" => CreateAsync(b, pathPid, K.Outside, "架空薬X", null, bodyPid),
            "correct" => CorrectEntryAsync(b, pathPid, K.Outside, entryId, r.VersionId, "架空薬X改", null, bodyPid),
            "retract" or "retract-discontinued" => RetractAsync(b, pathPid, K.Outside, entryId, r.VersionId, "試験の取り消し", bodyPid),
            "discontinue" => DiscontinueAsync(b, pathPid, entryId, r.VersionId, "2026年11月", bodyPid),
            "reconfirm" => ReconfirmAsync(b, pathPid, entryId, r.VersionId, bodyPid),
            "none" => NoneAsync(b, pathPid, K.Outside, stateOverride ?? r.StateEventId, "self_report", bodyPid),
            _ => NoneReconfirmAsync(b, pathPid, K.Outside, stateOverride ?? r.StateEventId, bodyPid),
        };
    }

    [Theory]
    [Trait("Hazard", "HZ-402")]
    [Trait("Req", "REQ-205-8")]
    [MemberData(nameof(EightOperations))]
    public async Task HZ402_write_with_body_patient_differing_from_path_is_rejected_and_writes_nothing(string operation)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        var ready = await PrepareAsync(s, a, operation);
        var before = await BackgroundCountsAsync(tenant);

        var r = await SendAsync(s.Doctor, operation, a, ready, bodyPid: b);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("patient-mismatch"), ProblemType(await JsonOf(r)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    [Theory]
    [Trait("Hazard", "HZ-402")]
    [InlineData("correct")]
    [InlineData("retract")]
    [InlineData("discontinue")]
    [InlineData("reconfirm")]
    [InlineData("retract-discontinued")]
    public async Task HZ402_write_to_other_patients_entry_is_not_found_and_writes_nothing(string operation)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        var readyB = await PrepareAsync(s, b, operation); // 件は患者Bのもの
        var before = await BackgroundCountsAsync(tenant);

        var r = await SendAsync(s.Doctor, operation, a, readyB, bodyPid: a); // 本文の患者とパスは患者Aで一致、件だけがB
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    [Theory]
    [Trait("Hazard", "HZ-402")]
    [InlineData("none")]
    [InlineData("none-reconfirm")]
    public async Task HZ402_state_event_id_of_other_patient_is_not_found(string operation)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        await NoneOkAsync(s.Doctor, a, K.Outside);
        await NoneOkAsync(s.Doctor, b, K.Outside);
        var stateOfB = await StateEventIdAsync(s.Doctor, b, K.Outside);
        var before = await BackgroundCountsAsync(tenant);

        var r = operation == "none"
            ? await NoneAsync(s.Doctor, a, K.Outside, stateOfB)
            : await NoneReconfirmAsync(s.Doctor, a, K.Outside, stateOfB);
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    [Theory]
    [Trait("Hazard", "HZ-402")]
    [InlineData(K.Drug)]
    [InlineData(K.History)]
    [InlineData(K.Outside)]
    public async Task HZ402_reading_other_patients_entry_is_not_found_and_not_audited_as_path_patient(K kind)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        var eb = await CreateOkAsync(s.Doctor, b, kind, "架空薬B専用");
        var viewsA = await CountAuditAsync(tenant, "patient.viewed", a);

        var r = await s.Doctor.GetAsync($"{EntriesBase(a, kind)}/{eb.EntryId}");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        await AssertBodyHasNoContentAsync(r, "架空薬B専用");
        Assert.Equal(viewsA, await CountAuditAsync(tenant, "patient.viewed", a));
        Assert.Equal(0, await CountAuditAsync(tenant, "patient.viewed", b)); // 患者Bを閲覧として残してもいない
    }

    [Fact]
    [Trait("Hazard", "HZ-402")]
    public async Task HZ402_entry_of_another_kind_under_the_wrong_path_is_not_found()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var allergy = await CreateOkAsync(s.Doctor, a, K.Drug);
        var med = await CreateOkAsync(s.Doctor, a, K.History);
        var before = await BackgroundCountsAsync(tenant);
        // アレルギーの件を medical-background のパスで、既往の件を allergies のパスで指す
        Assert.Equal(HttpStatusCode.NotFound, (await s.Doctor.GetAsync($"{Api}/{a}/medical-background/entries/{allergy.EntryId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await s.Doctor.GetAsync($"{Api}/{a}/allergies/entries/{med.EntryId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RetractAsync(s.Doctor, a, K.History, allergy.EntryId, allergy.VersionId)).StatusCode);
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    // ---------- HZ-403：版の照らし合わせ（5.2節の表） ----------

    /// <summary>件の版を進める操作を、別の職員（看護師）が行う。応答の versionId を返す。</summary>
    private static async Task<string> AdvanceEntryAsync(Browser b, string how, K kind, string pid, string entryId, string versionId)
    {
        var r = how switch
        {
            "correct" => await CorrectEntryAsync(b, pid, kind, entryId, versionId, "架空薬別の職員の訂正"),
            "reconfirm" => await ReconfirmAsync(b, pid, entryId, versionId),
            "discontinue" => await DiscontinueAsync(b, pid, entryId, versionId),
            _ => await RetractAsync(b, pid, kind, entryId, versionId, "別の職員の取り消し"),
        };
        Assert.True(r.IsSuccessStatusCode, $"{how}: {(int)r.StatusCode}");
        return (string)(await JsonOf(r))!["versionId"]!;
    }

    public static TheoryData<K, string, string> StaleEntryRows()
    {
        var d = new TheoryData<K, string, string>();
        var kinds = new (K Kind, string[] Ops, string[] Stale)[]
        {
            (K.Drug, ["correct", "retract"], ["correct", "retract"]),
            (K.History, ["correct", "retract", "reconfirm"], ["correct", "reconfirm", "retract"]),
            (K.Outside, ["correct", "retract", "discontinue", "reconfirm"], ["correct", "reconfirm", "discontinue", "retract"]),
        };
        foreach (var (kind, ops, stale) in kinds)
            foreach (var op in ops)
                foreach (var st in stale) d.Add(kind, op, st);
        return d;
    }

    [Theory]
    [Trait("Hazard", "HZ-403")]
    [MemberData(nameof(StaleEntryRows))]
    public async Task HZ403_stale_version_is_rejected_and_writes_nothing(K kind, string operation, string staleBy)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, kind);
        var seen = e.VersionId; // 医師の画面が読んだ版
        await AdvanceEntryAsync(s.Nurse, staleBy, kind, pid, e.EntryId, seen);
        var before = await BackgroundCountsAsync(tenant);

        var r = operation switch
        {
            "correct" => await CorrectEntryAsync(s.Doctor, pid, kind, e.EntryId, seen, "架空薬医師の訂正"),
            "retract" => await RetractAsync(s.Doctor, pid, kind, e.EntryId, seen, "医師の取り消し"),
            "discontinue" => await DiscontinueAsync(s.Doctor, pid, e.EntryId, seen),
            _ => await ReconfirmAsync(s.Doctor, pid, e.EntryId, seen),
        };
        // staleBy の後では operation がそもそも許されない組も、版の照らしが先なので version-conflict（5.1節の判定の順）
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("version-conflict"), ProblemType(await JsonOf(r)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    public static TheoryData<K, string, string> StaleStateRows()
    {
        var d = new TheoryData<K, string, string>();
        foreach (var kind in new[] { K.Drug, K.History, K.Outside })
        {
            var stale = new List<string> { "create", "retract", "none" };
            if (kind != K.Drug) stale.Add("none-reconfirm");
            if (kind == K.Outside) { stale.Add("discontinue"); stale.Add("retract-discontinued"); }
            foreach (var st in stale) d.Add(kind, "none", st);
            if (kind != K.Drug)
                foreach (var st in new[] { "create", "none", "none-reconfirm" }) d.Add(kind, "none-reconfirm", st);
        }
        return d;
    }

    [Theory]
    [Trait("Hazard", "HZ-403")]
    [MemberData(nameof(StaleStateRows))]
    public async Task HZ403_stale_state_version_is_rejected_and_writes_nothing(K kind, string operation, string staleBy)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        Entry? e = null;
        string? seen;
        // 準備：staleBy が「有効な」操作になるように整え、その後に医師の画面が台帳の先頭を読む
        switch (staleBy)
        {
            case "retract" or "discontinue":
                e = await CreateOkAsync(s.Doctor, pid, kind);
                seen = await StateEventIdAsync(s.Doctor, pid, kind);
                break;
            case "retract-discontinued":
                e = await CreateOkAsync(s.Doctor, pid, kind);
                var d = await DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId);
                var v2 = (string)(await JsonOf(d))!["versionId"]!;
                e = e with { VersionId = v2 };
                seen = await StateEventIdAsync(s.Doctor, pid, kind);
                break;
            default:
                if (operation == "none-reconfirm" || staleBy == "none-reconfirm") await NoneOkAsync(s.Doctor, pid, kind);
                seen = await StateEventIdAsync(s.Doctor, pid, kind);
                break;
        }

        var advance = staleBy switch
        {
            "create" => await CreateAsync(s.Nurse, pid, kind, "架空薬別の職員"),
            "retract" => await RetractAsync(s.Nurse, pid, kind, e!.EntryId, e.VersionId, "別の職員の取り消し"),
            "discontinue" => await DiscontinueAsync(s.Nurse, pid, e!.EntryId, e.VersionId),
            "retract-discontinued" => await RetractAsync(s.Nurse, pid, kind, e!.EntryId, e.VersionId, "服用終了の誤り"),
            "none" => await NoneAsync(s.Nurse, pid, kind, seen),
            _ => await NoneReconfirmAsync(s.Nurse, pid, kind, seen),
        };
        Assert.True(advance.IsSuccessStatusCode, $"{staleBy}: {(int)advance.StatusCode}");
        var before = await BackgroundCountsAsync(tenant);

        var r = operation == "none" ? await NoneAsync(s.Doctor, pid, kind, seen) : await NoneReconfirmAsync(s.Doctor, pid, kind, seen);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("version-conflict"), ProblemType(await JsonOf(r)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    [Theory]
    [Trait("Hazard", "HZ-403")]
    [InlineData(K.History, "correct")]
    [InlineData(K.History, "reconfirm")]
    [InlineData(K.Outside, "correct")]
    [InlineData(K.Outside, "reconfirm")]
    public async Task HZ403_operation_does_not_advance_state_version(K kind, string operation)
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, kind);
        var state = await StateEventIdAsync(s.Doctor, pid, kind);
        var r = operation == "correct"
            ? await CorrectEntryAsync(s.Doctor, pid, kind, e.EntryId, e.VersionId, "架空薬訂正")
            : await ReconfirmAsync(s.Doctor, pid, e.EntryId, e.VersionId);
        Assert.True(r.IsSuccessStatusCode);
        Assert.Equal(state, await StateEventIdAsync(s.Doctor, pid, kind));
    }

    [Theory]
    [Trait("Hazard", "HZ-403")]
    [InlineData("correct-correct")]
    [InlineData("discontinue-reconfirm")]
    [InlineData("none-none-other-staff")]
    public async Task HZ403_concurrent_writes_with_same_version_let_only_one_succeed(string scenario)
    {
        var (tenant, s) = await SetUpStaffAsync();
        for (var i = 0; i < 20; i++)
        {
            var pid = await NewPatientAsync(s.Clerk, 100 + i);
            HttpResponseMessage[] rs;
            if (scenario == "none-none-other-staff")
            {
                var seen = await StateEventIdAsync(s.Doctor, pid, K.Outside);
                rs = await Task.WhenAll(NoneAsync(s.Doctor, pid, K.Outside, seen), NoneAsync(s.Nurse, pid, K.Outside, seen, "family_report"));
            }
            else
            {
                var e = await CreateOkAsync(s.Doctor, pid, K.Outside);
                rs = scenario == "correct-correct"
                    ? await Task.WhenAll(CorrectEntryAsync(s.Doctor, pid, K.Outside, e.EntryId, e.VersionId, "架空薬甲"), CorrectEntryAsync(s.Nurse, pid, K.Outside, e.EntryId, e.VersionId, "架空薬乙"))
                    : await Task.WhenAll(DiscontinueAsync(s.Doctor, pid, e.EntryId, e.VersionId), ReconfirmAsync(s.Nurse, pid, e.EntryId, e.VersionId));
            }
            Assert.Equal(1, rs.Count(r => r.IsSuccessStatusCode));
            Assert.Equal(1, rs.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        }
        Assert.True(await CountRowsAsync("patients.background_section_event", tenant) > 0);
    }

    // ---------- REQ-703：別の医療機関から届かない ----------

    private const string OtherTenantMarker = "カクウビーヤク";

    private async Task<(TestTenant A, Staff SA, TestTenant B, Staff SB)> TwoTenantsAsync()
    {
        var (a, sa) = await SetUpStaffAsync("kakuu-01", 0);
        var (b, sb) = await SetUpStaffAsync("kakuu-02", 20);
        return (a, sa, b, sb);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task ISO_reads_of_another_tenants_patient_and_entries_are_404_identical_to_nonexistent()
    {
        var (_, sa, _, sb) = await TwoTenantsAsync();
        var pidB = await NewPatientAsync(sb.Clerk, 1);
        var drugB = await CreateOkAsync(sb.Doctor, pidB, K.Drug, OtherTenantMarker);
        var histB = await CreateOkAsync(sb.Doctor, pidB, K.History, OtherTenantMarker);
        var ghost = Guid.NewGuid().ToString();

        foreach (var (real, fake) in new[]
        {
            ($"{Api}/{pidB}/allergies", $"{Api}/{ghost}/allergies"),
            ($"{Api}/{pidB}/medical-background", $"{Api}/{ghost}/medical-background"),
            ($"{Api}/{pidB}/allergies/entries/{drugB.EntryId}", $"{Api}/{pidB}/allergies/entries/{ghost}"),
            ($"{Api}/{pidB}/medical-background/entries/{histB.EntryId}", $"{Api}/{pidB}/medical-background/entries/{ghost}"),
        })
        {
            var crossTenant = await sa.Doctor.GetAsync(real);
            var nonexistent = await sa.Doctor.GetAsync(fake);
            Assert.Equal(HttpStatusCode.NotFound, nonexistent.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, crossTenant.StatusCode);
            var text = await crossTenant.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(OtherTenantMarker, text);
            Assert.DoesNotContain(pidB, text);
        }
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task ISO_writes_to_another_tenants_patient_entry_and_state_are_404_and_change_nothing()
    {
        var (tenantA, sa, tenantB, sb) = await TwoTenantsAsync();
        var pidB = await NewPatientAsync(sb.Clerk, 1);
        var drugB = await CreateOkAsync(sb.Doctor, pidB, K.Drug, OtherTenantMarker);
        var outB = await CreateOkAsync(sb.Doctor, pidB, K.Outside, OtherTenantMarker);
        var pidA = await NewPatientAsync(sa.Clerk, 1);
        var beforeA = await BackgroundCountsAsync(tenantA);
        var beforeB = await BackgroundCountsAsync(tenantB);

        Assert.Equal(HttpStatusCode.NotFound, (await CreateAsync(sa.Doctor, pidB, K.Drug)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await NoneAsync(sa.Doctor, pidB, K.Food, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CorrectEntryAsync(sa.Doctor, pidB, K.Drug, drugB.EntryId, drugB.VersionId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RetractAsync(sa.Doctor, pidB, K.Drug, drugB.EntryId, drugB.VersionId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DiscontinueAsync(sa.Doctor, pidB, outB.EntryId, outB.VersionId)).StatusCode);
        // 自分の患者のパスに、Bの件の ID・版の ID・台帳の行の ID を入れても 404（Bの行は実在するが、見えない）
        Assert.Equal(HttpStatusCode.NotFound, (await RetractAsync(sa.Doctor, pidA, K.Drug, drugB.EntryId, drugB.VersionId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await NoneAsync(sa.Doctor, pidA, K.Outside, outB.StateEventId)).StatusCode);
        Assert.Equal(beforeA, await BackgroundCountsAsync(tenantA));
        Assert.Equal(beforeB, await BackgroundCountsAsync(tenantB));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task ISO_a_request_id_used_in_another_tenant_does_not_return_that_tenants_entry()
    {
        var (_, sa, _, sb) = await TwoTenantsAsync();
        var pidA = await NewPatientAsync(sa.Clerk, 1);
        var pidB = await NewPatientAsync(sb.Clerk, 1);
        var requestId = Guid.NewGuid();
        var b = await CreateOkAsync(sb.Doctor, pidB, K.Drug, OtherTenantMarker, requestId);
        var r = await CreateAsync(sa.Doctor, pidA, K.Drug, "架空薬A", requestId); // 別の医療機関で同じ requestId・別の中身
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(b.EntryId, text);
    }

    // ---------- 未認証 ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task unauthenticated_requests_are_401_on_every_read_and_write()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Drug);
        var anonymous = NewBrowser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Api}/{pid}/allergies")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Api}/{pid}/medical-background")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Api}/{pid}/allergies/entries/{e.EntryId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateAsync(anonymous, pid, K.Drug)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NoneAsync(anonymous, pid, K.Food, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RetractAsync(anonymous, pid, K.Drug, e.EntryId, e.VersionId)).StatusCode);
    }

    // ---------- HZ-408：自動の読み直しの口は、人が開いた患者についてだけ ----------

    private static async Task<string> OpenTokenAsync(Browser b, string pid, string kind)
    {
        var json = (await JsonOf(await b.GetAsync($"{Api}/{pid}/{kind}")))!;
        return (string)json["openToken"]!;
    }

    private static Task<HttpResponseMessage> RefreshAsync(Browser b, string pid, string kind, string? token) =>
        token is null
            ? b.GetAsync($"{Api}/{pid}/{kind}/refresh")
            : b.SendWithHeaderAsync(HttpMethod.Get, $"{Api}/{pid}/{kind}/refresh", null, "X-Zero-Open-Token", token);

    [Theory]
    [Trait("Hazard", "HZ-408")]
    [InlineData("allergies")]
    [InlineData("medical-background")]
    public async Task HZ408_refresh_without_open_token_is_forbidden_and_recorded(string kind)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await CreateOkAsync(s.Doctor, pid, kind == "allergies" ? K.Drug : K.History, "架空薬秘密");
        var viewed = await CountAuditAsync(tenant, "patient.viewed", null);
        var denied = await CountAuditAsync(tenant, "authorization.denied", null);

        var r = await RefreshAsync(s.Doctor, pid, kind, null);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(Urn("refresh-not-opened"), ProblemType(await JsonOf(r)));
        await AssertBodyHasNoContentAsync(r, "架空薬秘密");
        Assert.Equal(viewed, await CountAuditAsync(tenant, "patient.viewed", null)); // 閲覧として残さない
        Assert.Equal(denied + 1, await CountAuditAsync(tenant, "authorization.denied", null));
    }

    [Theory]
    [Trait("Hazard", "HZ-408")]
    [InlineData("allergies", "other-patient")]
    [InlineData("allergies", "other-kind")]
    [InlineData("allergies", "other-staff")]
    [InlineData("allergies", "tampered")]
    [InlineData("medical-background", "other-patient")]
    [InlineData("medical-background", "other-kind")]
    [InlineData("medical-background", "other-staff")]
    [InlineData("medical-background", "tampered")]
    public async Task HZ408_refresh_with_mismatched_open_token_is_forbidden_and_recorded(string kind, string mismatch)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        var otherKind = kind == "allergies" ? "medical-background" : "allergies";
        var token = mismatch switch
        {
            "other-patient" => await OpenTokenAsync(s.Doctor, b, kind),
            "other-kind" => await OpenTokenAsync(s.Doctor, a, otherKind),
            "other-staff" => await OpenTokenAsync(s.Nurse, a, kind),
            _ => (await OpenTokenAsync(s.Doctor, a, kind)) is var t ? t[..^2] + (t.EndsWith("AA", StringComparison.Ordinal) ? "BB" : "AA") : "",
        };
        var viewed = await CountAuditAsync(tenant, "patient.viewed", null);
        var denied = await CountAuditAsync(tenant, "authorization.denied", null);
        await OpenTokenAsync(s.Doctor, a, kind); // ここで人の閲覧が1件増える
        viewed++;

        var r = await RefreshAsync(s.Doctor, a, kind, token);
        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(Urn("refresh-not-opened"), ProblemType(await JsonOf(r)));
        Assert.Equal(viewed, await CountAuditAsync(tenant, "patient.viewed", null));
        Assert.Equal(denied + 1, await CountAuditAsync(tenant, "authorization.denied", null));
    }

    [Theory]
    [Trait("Hazard", "HZ-408")]
    [InlineData("allergies")]
    [InlineData("medical-background")]
    public async Task HZ408_refresh_after_open_in_same_session_is_recorded_as_refresh_and_has_no_token(string kind)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var token = await OpenTokenAsync(s.Doctor, pid, kind);
        var viewed = await CountAuditAsync(tenant, "patient.viewed", pid);

        var r = await RefreshAsync(s.Doctor, pid, kind, token);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Null((await JsonOf(r))!["openToken"]); // 印を延ばす道を作らない
        Assert.Equal(viewed + 1, await CountAuditAsync(tenant, "patient.viewed", pid)); // 読み直しも閲覧として1件
    }

    // ---------- 順番を乱数で入れ替えても成り立つ（design-and-verification 3.5。種は固定） ----------

    private sealed class ModelEntry(string id, string versionId) { public string Id { get; } = id; public string VersionId { get; set; } = versionId; }

    private sealed class SectionModel
    {
        public List<ModelEntry> Active { get; } = [];
        public int Discontinued { get; set; }
        public bool NoneEffective { get; set; }
        public string Expected(K k) => Active.Count > 0 ? (k == K.Outside ? "active_present" : "present") : NoneEffective ? "none_confirmed" : "unconfirmed";
    }

    /// <summary>
    /// 防御：「件があるのに『なし』が最後」「件がなくなっても自動で『なし』」「確定した版の書き換え」が、操作の順番によらず起きない。
    /// 種 89001。5つの区分に、作成・訂正・取り消し・服用終了・変わりない・なし・なしの変わりない・古い版での送信を乱数の順に流し、
    /// 1操作ごとに、読む口の状態が単純な模型（試験の中で別に書いた）と同じこと、版の行数・台帳の行数が減らないことを確かめる。
    /// </summary>
    [Theory]
    [Trait("Hazard", "HZ-401")]
    [Trait("Hazard2", "HZ-403")]
    [Trait("Hazard3", "HZ-404")]
    [InlineData(89001)]
    [InlineData(89002)]
    public async Task random_order_state_always_matches_the_model_and_rows_never_shrink(int seed)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var rng = new Random(seed);
        var models = AllKinds.ToDictionary(k => k, _ => new SectionModel());
        var log = new List<string>();
        var staffs = new[] { s.Doctor, s.Nurse };
        var lastCounts = await BackgroundCountsAsync(tenant);
        string Fail(string what) => $"種 {seed}、操作の列：{string.Join(" → ", log)}：{what}";

        for (var step = 0; step < 40; step++)
        {
            var k = AllKinds[rng.Next(AllKinds.Length)];
            var m = models[k];
            var actor = staffs[rng.Next(staffs.Length)];
            var ops = new List<string> { "create", "none", "stale-write" };
            if (m.Active.Count > 0) { ops.Add("correct"); ops.Add("retract"); }
            if (k is K.History or K.Outside) { ops.Add("none-reconfirm"); if (m.Active.Count > 0) ops.Add("reconfirm"); }
            if (k == K.Outside && m.Active.Count > 0) ops.Add("discontinue");
            var op = ops[rng.Next(ops.Count)];
            log.Add($"{k}:{op}");

            var section = await SectionOfAsync(s.Doctor, pid, k);
            var stateId = (string?)section["stateEventId"];
            var target = m.Active.Count > 0 ? m.Active[rng.Next(m.Active.Count)] : null;
            if (target is not null) target.VersionId = await CurrentVersionOfAsync(s.Doctor, pid, k, target.Id);

            switch (op)
            {
                case "create":
                    var c = await CreateAsync(actor, pid, k, $"架空薬{step}");
                    Assert.True(c.StatusCode == HttpStatusCode.Created, Fail($"作成が {(int)c.StatusCode}"));
                    var cj = (await JsonOf(c))!;
                    m.Active.Add(new ModelEntry((string)cj["entryId"]!, (string)cj["versionId"]!));
                    m.NoneEffective = false;
                    break;
                case "none":
                    var n = await NoneAsync(actor, pid, k, stateId);
                    if (m.Active.Count > 0) Assert.True(n.StatusCode == HttpStatusCode.Conflict, Fail($"有効な件があるのに「なし」が {(int)n.StatusCode}"));
                    else { Assert.True(n.IsSuccessStatusCode, Fail($"「なし」が {(int)n.StatusCode}")); m.NoneEffective = true; }
                    break;
                case "none-reconfirm":
                    var nr = await NoneReconfirmAsync(actor, pid, k, stateId);
                    if (m.NoneEffective) Assert.True(nr.IsSuccessStatusCode, Fail($"効力のある「なし」の変わりないが {(int)nr.StatusCode}"));
                    else Assert.True(nr.StatusCode == HttpStatusCode.Conflict, Fail($"効力のない「なし」の変わりないが {(int)nr.StatusCode}"));
                    break;
                case "correct":
                    var co = await CorrectEntryAsync(actor, pid, k, target!.Id, target.VersionId, $"架空薬訂正{step}");
                    Assert.True(co.IsSuccessStatusCode, Fail($"訂正が {(int)co.StatusCode}"));
                    break;
                case "reconfirm":
                    var rc = await ReconfirmAsync(actor, pid, target!.Id, target.VersionId);
                    Assert.True(rc.IsSuccessStatusCode, Fail($"変わりないが {(int)rc.StatusCode}"));
                    break;
                case "retract":
                    var rt = await RetractAsync(actor, pid, k, target!.Id, target.VersionId, "乱数の試験の取り消し");
                    Assert.True(rt.IsSuccessStatusCode, Fail($"取り消しが {(int)rt.StatusCode}"));
                    m.Active.Remove(target);
                    m.NoneEffective = false;
                    break;
                case "discontinue":
                    var dc = await DiscontinueAsync(actor, pid, target!.Id, target.VersionId);
                    Assert.True(dc.IsSuccessStatusCode, Fail($"服用終了が {(int)dc.StatusCode}"));
                    m.Active.Remove(target);
                    m.Discontinued++;
                    m.NoneEffective = false;
                    break;
                default: // stale-write：古い台帳の行で「なし」を送る。必ず 409（件があれば version-conflict か entries-exist、なければ version-conflict）
                    var staleState = Guid.NewGuid().ToString();
                    var sw = await NoneAsync(actor, pid, k, staleState);
                    Assert.True(sw.StatusCode == HttpStatusCode.NotFound || sw.StatusCode == HttpStatusCode.Conflict, Fail($"他の台帳の行の ID で {(int)sw.StatusCode}"));
                    break;
            }

            foreach (var kind in AllKinds)
                Assert.True(models[kind].Expected(kind) == await StatusAsync(s.Doctor, pid, kind), Fail($"{kind} の状態が模型と違う"));
            var counts = await BackgroundCountsAsync(tenant);
            for (var i = 0; i < counts.Length; i++) Assert.True(counts[i] >= lastCounts[i], Fail("追記だけの表の行数が減った"));
            lastCounts = counts;
        }
    }

    /// <summary>
    /// 防御：患者の取り違えの防止（HZ-402）。種 89003。3人の患者に、乱数で選んだ患者へ書き込み、ときどき本文の患者をわざと違えて送る。
    /// 1操作ごとに、どの患者の読みにも、その患者に書いた印だけがあり、別の患者に書いた印がないこと、違えた要求は 409 で何も書かれないことを確かめる。
    /// </summary>
    [Fact]
    [Trait("Hazard", "HZ-402")]
    public async Task random_order_writes_always_land_on_the_path_patient_only()
    {
        const int seed = 89003;
        var (tenant, s) = await SetUpStaffAsync();
        var pids = new[] { await NewPatientAsync(s.Clerk, 1), await NewPatientAsync(s.Clerk, 2), await NewPatientAsync(s.Clerk, 3) };
        var rng = new Random(seed);
        var written = new List<string>[] { [], [], [] };
        var log = new List<string>();
        string Fail(string what) => $"種 {seed}、操作の列：{string.Join(" → ", log)}：{what}";

        for (var step = 0; step < 30; step++)
        {
            var p = rng.Next(3);
            var k = AllKinds[rng.Next(AllKinds.Length)];
            var tag = $"架空印{step:D2}";
            var mismatch = rng.Next(4) == 0;
            log.Add($"患者{p}:{k}{(mismatch ? ":本文違い" : "")}");
            var before = await BackgroundCountsAsync(tenant);
            var r = await CreateAsync(s.Doctor, pids[p], k, tag, null, mismatch ? pids[(p + 1) % 3] : null);
            if (mismatch)
            {
                Assert.True(r.StatusCode == HttpStatusCode.Conflict, Fail($"本文の患者が違うのに {(int)r.StatusCode}"));
                Assert.True(Enumerable.SequenceEqual(before, await BackgroundCountsAsync(tenant)), Fail("拒んだのに行が増えた"));
            }
            else
            {
                Assert.True(r.StatusCode == HttpStatusCode.Created, Fail($"作成が {(int)r.StatusCode}"));
                written[p].Add(tag);
            }

            for (var i = 0; i < 3; i++)
            {
                var text = (await ReadAllergiesAsync(s.Doctor, pids[i])).ToJsonString() + (await ReadMedicalAsync(s.Doctor, pids[i])).ToJsonString();
                for (var j = 0; j < 3; j++)
                    foreach (var t in written[j])
                        Assert.True(text.Contains(t, StringComparison.Ordinal) == (i == j), Fail($"患者{i}の読みに患者{j}の印 {t} の有無が合わない"));
            }
        }
    }

    /// <summary>
    /// 防御：医療機関の分離（REQ-703）。種 89004。2つの医療機関の医師が、乱数の順で自分の患者に書き、ときどき相手の患者・件を指す。
    /// どの応答にも相手の医療機関の目印が現れず、相手を指した要求は 404 になり、相手の行数は自分の操作で変わらない。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task random_order_operations_never_expose_or_touch_the_other_tenants_rows()
    {
        const int seed = 89004;
        var (tenantA, sa, tenantB, sb) = await TwoTenantsAsync();
        var pidA = await NewPatientAsync(sa.Clerk, 1);
        var pidB = await NewPatientAsync(sb.Clerk, 1);
        var rng = new Random(seed);
        var log = new List<string>();
        string Fail(string what) => $"種 {seed}、操作の列：{string.Join(" → ", log)}：{what}";
        var (tagA, tagB) = ("カクウエーヤク", "カクウビーヤク");

        for (var step = 0; step < 24; step++)
        {
            var aSide = rng.Next(2) == 0;
            var (actor, pid, tag, other, otherPid) = aSide ? (sa.Doctor, pidA, tagA, tagB, pidB) : (sb.Doctor, pidB, tagB, tagA, pidA);
            var kind = AllKinds[rng.Next(AllKinds.Length)];
            switch (rng.Next(3))
            {
                case 0:
                    log.Add($"{(aSide ? "A" : "B")}が自分に書く:{kind}");
                    await CreateOkAsync(actor, pid, kind, tag + step);
                    break;
                case 1:
                    log.Add($"{(aSide ? "A" : "B")}が相手の患者を読む");
                    var rr = await actor.GetAsync($"{Api}/{otherPid}/allergies");
                    Assert.True(rr.StatusCode == HttpStatusCode.NotFound, Fail($"相手の患者の読みが {(int)rr.StatusCode}"));
                    Assert.DoesNotContain(other, await rr.Content.ReadAsStringAsync(Ct));
                    break;
                default:
                    log.Add($"{(aSide ? "A" : "B")}が相手の患者に書く");
                    var beforeOther = await BackgroundCountsAsync(aSide ? tenantB : tenantA);
                    var rw = await CreateAsync(actor, otherPid, kind, tag + step);
                    Assert.True(rw.StatusCode == HttpStatusCode.NotFound, Fail($"相手の患者への書き込みが {(int)rw.StatusCode}"));
                    Assert.True(Enumerable.SequenceEqual(beforeOther, await BackgroundCountsAsync(aSide ? tenantB : tenantA)), Fail("相手の医療機関の行が変わった"));
                    break;
            }

            var textA = (await ReadAllergiesAsync(sa.Doctor, pidA)).ToJsonString() + (await ReadMedicalAsync(sa.Doctor, pidA)).ToJsonString();
            var textB = (await ReadAllergiesAsync(sb.Doctor, pidB)).ToJsonString() + (await ReadMedicalAsync(sb.Doctor, pidB)).ToJsonString();
            Assert.True(!textA.Contains(tagB, StringComparison.Ordinal) && !textA.Contains(pidB, StringComparison.Ordinal), Fail("Aの読みにBの目印が出た"));
            Assert.True(!textB.Contains(tagA, StringComparison.Ordinal) && !textB.Contains(pidA, StringComparison.Ordinal), Fail("Bの読みにAの目印が出た"));
        }
    }
}
