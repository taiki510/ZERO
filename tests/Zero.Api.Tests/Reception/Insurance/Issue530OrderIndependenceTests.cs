using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception.Insurance;

/// <summary>
/// 受付の保険の選択・資格確認の操作の順番を乱数（種を固定）で入れ替えても成り立つべきことの試験（docs/process/design-and-verification.md 3.5。#530、リスクA）。
/// 防御ごとに1本：
///  (A) 患者の取り違えの防止（HZ-143）：別の患者・ない・別の医療機関の版や件を混ぜても、どの順番でも、選択・資格確認の中身の保険は受付の患者のものだけ。
///  (B) 追記だけの履歴：選択の番号は受付ごとに1から欠けず続き、前の番号がつながり、資格確認の番号も欠けない。
///  (C) 医療機関の分離：別の医療機関の職員の操作は、どの順番でも 404 で何も変えない。
/// どの場合も 5xx を返さない。落ちたら、種と操作の種類の列（値は出さない）を失敗の文に出す。
/// </summary>
[Trait("Issue", "530")]
[Trait("Status", "Pending")]
public sealed class Issue530OrderIndependenceTests : Issue530Base
{
    public enum Focus { WrongPatient, History, OtherTenant }

    [Theory]
    [Trait("Hazard", "HZ-143")]
    [InlineData(530001, Focus.WrongPatient)]
    [InlineData(530002, Focus.History)]
    [InlineData(530003, Focus.OtherTenant)]
    [InlineData(530004, Focus.WrongPatient)]
    [InlineData(530005, Focus.History)]
    public async Task Issue530_操作の順番を入れ替えても防御が成り立つ(int seed, Focus focus)
    {
        var c = await NewCtxAsync();
        var (otherPatient, otherEncounter) = await AddPatientWithEncounterAsync(c, 2);
        var mine = new[]
        {
            await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3)),
            await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(40)),
        };
        var minePublic = await RecordInsAsync(c.S.Clerk, c.PatientId, PublicBody(4));
        var theirs = await RecordInsAsync(c.S.Clerk, otherPatient, MedicalBody(6));
        var tenant2 = await CreateTenantAsync("kakuu-530b", "架空第五三〇別クリニック");
        var (clerk2, _) = await LoginStaffAsync(tenant2, "test-user-21", "架空 事務二一", Role.Clerk);
        var foreign = await RecordInsAsync(clerk2, (await RegisterOkAsync(clerk2, Person(1))).Id, MedicalBody(8));

        var random = new Random(seed);
        var kinds = new[] { "select-own", "select-theirs", "select-unknown", "select-foreign", "check-own", "check-theirs", "check-unknown", "check-none", "select-empty", "wrong-patient" };
        var weights = focus switch
        {
            Focus.WrongPatient => new[] { 1, 3, 2, 2, 1, 3, 2, 1, 1, 2 },
            Focus.History => new[] { 4, 1, 0, 0, 4, 0, 0, 3, 2, 0 },
            _ => new[] { 2, 1, 1, 1, 2, 1, 1, 2, 1, 1 },
        };
        var bag = kinds.SelectMany((k, i) => Enumerable.Repeat(k, weights[i])).ToArray();
        var log = new List<string>();
        string? current = null;
        for (var i = 0; i < 24; i++)
        {
            var op = bag[random.Next(bag.Length)];
            log.Add(op);
            var who = focus == Focus.OtherTenant && random.Next(2) == 0 ? clerk2 : c.S.Clerk;
            var foreignCaller = who == clerk2;
            HttpResponseMessage r;
            bool ownEntitled;
            switch (op)
            {
                case "select-own":
                    r = await SelectAsync(who, c, SelBody(c.PatientId, mine[random.Next(2)].VersionId, random.Next(2) == 0 ? [minePublic.VersionId] : [], current));
                    ownEntitled = true;
                    break;
                case "select-empty":
                    r = await SelectAsync(who, c, SelBody(c.PatientId, null, [], current));
                    ownEntitled = true;
                    break;
                case "select-theirs":
                    r = await SelectAsync(who, c, SelBody(c.PatientId, theirs.VersionId, [], current));
                    ownEntitled = false;
                    break;
                case "select-unknown":
                    r = await SelectAsync(who, c, SelBody(c.PatientId, Guid.NewGuid().ToString(), [], current));
                    ownEntitled = false;
                    break;
                case "select-foreign":
                    r = await SelectAsync(who, c, SelBody(c.PatientId, null, [foreign.VersionId], current));
                    ownEntitled = false;
                    break;
                case "check-own":
                    r = await CheckAsync(who, c, ChkBody(c.PatientId, random.Next(2) == 0 ? "verified" : "not_verified", random.Next(2) == 0 ? "insurance_card" : null, mine[0].InsuranceId));
                    ownEntitled = true;
                    if (r.StatusCode == HttpStatusCode.BadRequest) ownEntitled = false; // verified で方法がない形は 400 になる（書かれない）
                    break;
                case "check-theirs":
                    r = await CheckAsync(who, c, ChkBody(c.PatientId, "verified", "insurance_card", theirs.InsuranceId));
                    ownEntitled = false;
                    break;
                case "check-unknown":
                    r = await CheckAsync(who, c, ChkBody(c.PatientId, "not_verified", null, Guid.NewGuid().ToString()));
                    ownEntitled = false;
                    break;
                case "check-none":
                    r = await CheckAsync(who, c, ChkBody(c.PatientId, "not_verified", targetKind: random.Next(2) == 0 ? "medical" : "public_expense"));
                    ownEntitled = true;
                    break;
                default:
                    r = await SelectAsync(who, c, SelBody(otherPatient, mine[0].VersionId, [], current)); // 別の患者の画面から
                    ownEntitled = false;
                    break;
            }

            var trail = $"種 {seed}、操作 {string.Join(",", log)}";
            Assert.True((int)r.StatusCode < 500, $"5xx：{(int)r.StatusCode}。{trail}");
            if (foreignCaller) Assert.True(r.StatusCode == HttpStatusCode.NotFound, $"別の医療機関の職員は 404 のはず：{(int)r.StatusCode}。{trail}");
            else if (!ownEntitled) Assert.True(r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest, $"受付の患者のものでない操作は拒まれるはず：{(int)r.StatusCode}。{trail}");
            if (!foreignCaller && op.StartsWith("select", StringComparison.Ordinal) && r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK)
                current = (string)(await JsonOf(r))!["selectionId"]!;
            if (!foreignCaller && op.StartsWith("select", StringComparison.Ordinal) && r.StatusCode == HttpStatusCode.Conflict)
            {
                // 古い expected で止められたときは、今の選択を読み直す（画面と同じ）
                var now = await GetEncounterAsync(c.S.Clerk, c.EncounterId);
                current = (string?)now["insuranceSelection"]?["selectionId"];
            }
        }

        // (A) 選択の中身の件は、すべて受付の患者の保険（管理用の接続で、Patients の表と突き合わせる）
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM reception.encounter_insurance_selection_member m
            LEFT JOIN patients.insurance i ON i.tenant_id = m.tenant_id AND i.id = m.insurance_id
            WHERE m.tenant_id = @t AND (i.id IS NULL OR i.patient_id <> m.patient_id)
            """, ("t", c.S.Tenant.Id)));
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM reception.encounter_eligibility_check k
            JOIN patients.insurance i ON i.tenant_id = k.tenant_id AND i.id = k.insurance_id
            WHERE k.tenant_id = @t AND i.patient_id <> k.patient_id
            """, ("t", c.S.Tenant.Id)));
        // (A) 受付の患者でない受付に、選択も資格確認も付かない
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM reception.encounter_insurance_selection WHERE tenant_id = @t AND encounter_id = @e",
            ("t", c.S.Tenant.Id), ("e", Guid.Parse(otherEncounter))));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM reception.encounter_eligibility_check WHERE tenant_id = @t AND encounter_id = @e",
            ("t", c.S.Tenant.Id), ("e", Guid.Parse(otherEncounter))));
        // (B) 追記だけの履歴：番号は欠けず、前の番号がつながる
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM (
              SELECT encounter_id, count(*) AS n, max(sequence) AS mx, min(sequence) AS mn FROM reception.encounter_insurance_selection WHERE tenant_id = @t GROUP BY encounter_id) s
            WHERE s.mn <> 1 OR s.mx <> s.n
            """, ("t", c.S.Tenant.Id)));
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM (
              SELECT encounter_id, count(*) AS n, max(sequence) AS mx, min(sequence) AS mn FROM reception.encounter_eligibility_check WHERE tenant_id = @t GROUP BY encounter_id) s
            WHERE s.mn <> 1 OR s.mx <> s.n
            """, ("t", c.S.Tenant.Id)));
        // (B) 選択の件数と中身の組の数が合う（途中まで書かれた選択がない）。監査の成功の数と行の数が一致する
        Assert.Equal(await SelectionsAsync(c), await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", c.PatientId, "success"));
        Assert.Equal(await ChecksAsync(c), await CountAuditAsync(c.S.Tenant, "reception.eligibility_checked", c.PatientId, "success"));
        // (C) 別の医療機関の側には何も書かれていない
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM reception.encounter_insurance_selection WHERE tenant_id = @t", ("t", tenant2.Id)));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM reception.encounter_eligibility_check WHERE tenant_id = @t", ("t", tenant2.Id)));
        // 受付の状態は変わっていない（保険の操作は受付の状態を動かさない）
        Assert.Equal("accepted", (string)(await GetEncounterAsync(c.S.Clerk, c.EncounterId))["status"]!);
    }
}
