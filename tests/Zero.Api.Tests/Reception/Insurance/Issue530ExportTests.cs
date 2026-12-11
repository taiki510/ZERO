using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Reception.Insurance;

/// <summary>
/// 受付の保険の選択・資格確認の書き出しと取り込み（設計メモ 8節、11.1節。#530、リスクA）の受入試験。実装より先に qa が書いた。実装前なので Status=Pending。
/// 設計メモが決めていなくて推測した点：ファイルは reception/encounter_insurance_selection.ndjson・encounter_insurance_selection_member.ndjson・encounter_eligibility_check.ndjson。
/// 項目名は列名の lowerCamelCase（ほかの表と同じ）。取り込みで拒むときの規則の符号は見ず、終了コードと「何も入らない」だけを見る（Issue368 と同じ）。
/// </summary>
[Trait("Issue", "530")]
public sealed class Issue530ExportTests : TenantExportTestBase
{
    private const string SelFile = "reception/encounter_insurance_selection.ndjson";
    private const string MemberFile = "reception/encounter_insurance_selection_member.ndjson";
    private const string CheckFile = "reception/encounter_eligibility_check.ndjson";
    private const string VerificationFile = "patients/insurance_verification.ndjson";
    private static readonly string[] Tables = ["reception.encounter_insurance_selection", "reception.encounter_insurance_selection_member", "reception.encounter_eligibility_check"];

    private sealed record Seeded(Scenario S, string PatientId, string EncounterId, string OtherPatientId, string MedicalId, string MedicalVersionId, string PublicId, TestStaff Nurse);

    private async Task<Seeded> SeedAsync()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var clerk = s.Setup.Clerk;
        // 受付済み（記録のない受付）を使う。取消と同じ時刻の行の試験が、この受付を取り消すため（場面の最初の受付は確定した記録があり取り消せない）。
        var encounterId = ((Guid)(await ScalarAdminAsync("""
            SELECT e.id FROM reception.encounter e JOIN reception.encounter_state st ON st.tenant_id = e.tenant_id AND st.encounter_id = e.id
            WHERE e.tenant_id = @t AND st.status = 'accepted' ORDER BY e.accepted_at LIMIT 1
            """, ("t", s.Tenant.Id)))!).ToString();
        var patientId = ((Guid)(await ScalarAdminAsync("SELECT patient_id FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(encounterId))))!).ToString();
        var other = s.PatientIds.First(p => p != patientId);
        var m = await RecordAsync(clerk, patientId, "medical", "06000003");
        var p = await RecordAsync(clerk, patientId, "public_expense", "54000004");
        var sel = await clerk.PostAsync($"{Enc}/{encounterId}/insurance-selections", new JsonObject
        {
            ["patientId"] = patientId, ["requestId"] = Guid.NewGuid().ToString(), ["expectedSelectionId"] = null, ["medical"] = m.Version,
            ["publicExpenses"] = new JsonArray(JsonValue.Create(p.Version)),
        });
        Assert.Equal(HttpStatusCode.Created, sel.StatusCode);
        var nurse = await CreateStaffAsync(s.Tenant, "test-user-52", "架空 看護五二", Role.Nurse);
        var nurseBrowser = NewBrowser();
        Assert.Equal(HttpStatusCode.OK, (await nurseBrowser.LoginAsync(nurse.User, Clock.GetUtcNow())).StatusCode);
        // 医事職員の確認済み（Patients の確かめの記録つき）と、看護師の確認済み（記録なし）
        Assert.Equal(HttpStatusCode.Created, (await Check(clerk, encounterId, patientId, "verified", "online_qualification", m.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Check(nurseBrowser, encounterId, patientId, "verified", "recipient_certificate", p.Id)).StatusCode);
        return new Seeded(s, patientId, encounterId, other, m.Id, m.Version, p.Id, nurse);
    }

    private static Task<HttpResponseMessage> Check(Browser b, string encounterId, string patientId, string outcome, string method, string insuranceId) =>
        b.PostAsync($"{Enc}/{encounterId}/eligibility-checks", new JsonObject
        {
            ["patientId"] = patientId, ["requestId"] = Guid.NewGuid().ToString(), ["outcome"] = outcome, ["method"] = method, ["insuranceId"] = insuranceId, ["targetKind"] = null,
        });

    private static async Task<(string Id, string Version)> RecordAsync(Browser b, string patientId, string kind, string number)
    {
        var body = kind == "medical"
            ? new JsonObject { ["kind"] = kind, ["insurerNumber"] = number, ["insuredSymbol"] = "カクウ１", ["insuredNumber"] = "1234", ["insuredBranch"] = "00", ["insuredRelationship"] = "insured", ["validFrom"] = "2026-04-01", ["validTo"] = null }
            : new JsonObject { ["kind"] = kind, ["payerNumber"] = number, ["recipientNumber"] = "0000004", ["validFrom"] = null, ["validTo"] = null };
        body["patientId"] = patientId;
        body["requestId"] = Guid.NewGuid().ToString();
        var r = await b.PostAsync($"/api/patients/{patientId}/insurances", body);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var j = (await JsonOf(r))!;
        return ((string)j["insuranceId"]!, (string)j["version"]!["versionId"]!);
    }

    private async Task AssertRejectedAndNothingImportedAsync(Seeded x, string tampered)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);
        Assert.NotEqual(0, exit);
        foreach (var table in Tables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        Assert.NotEqual(x.S.Tenant.Id, (await TenancyModule.FindActiveTenantAsync(target.Database.OwnerConnectionString, TenantCode.Parse(x.S.Tenant.Code), Ct))?.Value);
        Assert.DoesNotContain("06000003", output, StringComparison.Ordinal); // 拒んだ理由に保険の番号を出さない
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task Issue530_書き出しと取り込みの往復で選択と中身と資格確認が元どおりに戻る()
    {
        var x = await SeedAsync();
        var (target, folder) = await RoundTripAsync(x.S.Tenant);
        Assert.Equal(1, RowsOf(folder, SelFile).Count(r => (string)r["encounterId"]! == x.EncounterId));
        Assert.Equal(2, RowsOf(folder, MemberFile).Count);
        Assert.Equal(2, RowsOf(folder, CheckFile).Count);
        foreach (var table in Tables)
            Assert.Equal(await CountAsync(Root.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.S.Tenant.Id)),
                await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
        Assert.Equal(1, await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter_eligibility_check WHERE tenant_id = @t AND patient_verification_id IS NOT NULL", ("t", x.S.Tenant.Id)));
    }

    [Fact]
    [Trait("Hazard", "HZ-143")]
    public async Task Issue530_別の患者の保険の版を指す選択の中身を細工した書き出しは拒まれ何も取り込まれない()
    {
        var x = await SeedAsync();
        var otherIns = await RecordAsync(x.S.Setup.Clerk, x.OtherPatientId, "medical", "06000009");
        var tampered = Clone(await ExportOkAsync(x.S.Tenant));
        Rewrite(tampered, MemberFile, rows =>
        {
            var medical = rows.Single(r => (int)r["position"]! == 0);
            medical["insuranceId"] = otherIns.Id; // 受付の患者でない別の患者の件・版（同じ医療機関）にする
            medical["insuranceVersionId"] = otherIns.Version;
            return rows;
        });
        await AssertRejectedAndNothingImportedAsync(x, tampered);
    }

    [Fact]
    [Trait("Hazard", "HZ-143")]
    public async Task Issue530_資格確認のtarget_kindを件の種類と違えた書き出しは拒まれ何も取り込まれない()
    {
        var x = await SeedAsync();
        var tampered = Clone(await ExportOkAsync(x.S.Tenant));
        Rewrite(tampered, CheckFile, rows =>
        {
            var row = rows.First(r => (string)r["insuranceId"]! == x.MedicalId);
            row["targetKind"] = "public_expense"; // 主保険の件を公費についての確認にする
            return rows;
        });
        await AssertRejectedAndNothingImportedAsync(x, tampered);
    }

    [Fact]
    [Trait("Hazard", "HZ-144")]
    public async Task Issue530_insurance_recordを持たない職員の資格確認にpatient_verification_idを付けた書き出しは拒まれ何も取り込まれない()
    {
        var x = await SeedAsync();
        var tampered = Clone(await ExportOkAsync(x.S.Tenant));
        // 場面（SeedScenarioAsync）にも別の患者の確かめの記録があるので、医事職員の資格確認が指す行を選ぶ
        var verificationId = (string)RowsOf(tampered, CheckFile).Single(r => r["patientVerificationId"] is not null)["patientVerificationId"]!;
        var nurse = x.Nurse.StaffId.ToString();
        // 他の確かめ（患者・件・方法・職員の一致）は合わせ、権限の判断（8節の (B)）だけが破れる形にする：看護師が確かめを記録したことにする
        Rewrite(tampered, VerificationFile, rows => { rows.Single(r => (string)r["id"]! == verificationId)["recordedBy"] = nurse; return rows; });
        Rewrite(tampered, CheckFile, rows =>
        {
            var row = rows.Single(r => (string?)r["patientVerificationId"] == verificationId);
            row["checkedBy"] = nurse;
            return rows;
        });
        await AssertRejectedAndNothingImportedAsync(x, tampered);
    }

    [Fact]
    [Trait("Hazard", "HZ-144")]
    public async Task Issue530_実装_資格確認の職員だけを確かめの記録の職員と違えた書き出しは受付の側の規則で拒まれる()
    {
        // 臨床安全の【実装前の確かめ】の「実装のPRで見る点」：Patients の側は変えず、受付の側の行だけを細工して、受付の側の確かめ（8節の (A)）が単独で働くことを示す。
        var x = await SeedAsync();
        var tampered = Clone(await ExportOkAsync(x.S.Tenant));
        var nurse = x.Nurse.StaffId.ToString();
        Rewrite(tampered, CheckFile, rows =>
        {
            rows.Single(r => r["patientVerificationId"] is not null)["checkedBy"] = nurse;
            return rows;
        });
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);
        Assert.NotEqual(0, exit);
        Assert.Contains("reception.eligibility_check_verification_mismatch", output, StringComparison.Ordinal);
        foreach (var table in Tables)
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task Issue530_取消と同じ時刻か後の時刻の選択と資格確認の行を含む書き出しも取り込める()
    {
        var x = await SeedAsync();
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(x.S.Setup.Clerk, x.EncounterId, x.PatientId, "架空の理由")).StatusCode);
        var tampered = Clone(await ExportOkAsync(x.S.Tenant));
        var cancelledAt = (string)RowsOf(tampered, "reception/encounter_status_change.ndjson").Last(r => (string)r["encounterId"]! == x.EncounterId)["changedAt"]!;
        Rewrite(tampered, SelFile, rows => { rows.ForEach(r => r["selectedAt"] = cancelledAt); return rows; });
        Rewrite(tampered, CheckFile, rows => { rows.ForEach(r => r["checkedAt"] = cancelledAt); return rows; });
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, tampered);
        Assert.True(exit == 0, output); // 時刻の比べは取り込みで確かめない（8節の (B)）
        Assert.Equal(2, await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter_eligibility_check WHERE tenant_id = @t", ("t", x.S.Tenant.Id)));
    }
}
