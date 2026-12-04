using System.Net;
using Npgsql;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Records;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 実装の PR（#245）で足した試験。受入試験（Issue245RecordsAcceptanceTests・Issue245RecordsDatabaseTests、qa が先に書いた）のレビューで
/// 実装の PR に申し送られた点（PR #261 の本文「実装のPRへの申し送り」）を確かめる。
/// </summary>
public sealed class Issue245RecordsImplementationTests : RecordsTestBase
{
    private async Task RevokeAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var revoke = new NpgsqlCommand(sql, admin);
        await revoke.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    [Trait("Req", "REQ-320-6")]
    [Trait("Hazard", "HZ-109")]
    public async Task stopped_midway_when_only_the_version_cannot_be_written_the_encounter_does_not_move_to_examination_finished()
    {
        // 受入試験 stopped_midway_when_only_the_encounter_transition_… の逆向き（PR #261 のコードレビューの推奨2）。
        // 受付の遷移を先にコミットし、版を後で書く作りは、版の書き込みだけを止めると「確定していないのに診察終了」が残る。ここで落ちる。
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("確定前の訴え", "", "", "");
        var transitions = await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", Guid.Parse(encounterId)));
        await RevokeAsync("REVOKE INSERT ON records.record_version FROM zero_app");

        var finalize = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);

        Assert.True((int)finalize.StatusCode >= 500, $"{(int)finalize.StatusCode}");
        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        Assert.Equal("accepted", await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @i", ("i", Guid.Parse(encounterId))));
        Assert.Equal(transitions, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", Guid.Parse(encounterId))));
        Assert.Equal(0L, await CountAuditAsync(s.Tenant, "reception.status_changed", patientId));
        Assert.Equal(0L, await CountAuditAsync(s.Tenant, "record.finalized", patientId));
        Assert.Null(await ScalarAdminAsync("SELECT finalized_version_id FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(recordId))));
        AssertLogsDoNotContain("確定前の訴え");
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-102")]
    public async Task the_soap_text_does_not_reach_the_logs_or_the_answers_on_refused_and_failed_paths()
    {
        // ログに SOAP の文が出ないことを、失敗の経路の後にも確かめる（PR #261 の申し送り。9.3節：例外の文言に値を入れない）。
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("秘匿SOAP-元", "", "", "");
        var other = await RegisterOkAsync(s.Clerk, Person(2));
        var otherEncounter = await CreateOkAsync(s.Clerk, CreateBody(other.Id, s));
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-15", "架空 医師二", Role.Physician);
        var answers = new List<HttpResponseMessage>
        {
            // 400：字数の超過（入力の値を誤りの文に写さない）
            await SaveAsync(s.Physician, recordId, SaveBody(patientId, encounterId, revision, "秘匿SOAP-長" + new string('あ', 20000), "", "", "")),
            // 409：別の患者・受付の本文
            await SaveAsync(s.Physician, recordId, SaveBody(other.Id, otherEncounter, revision, "秘匿SOAP-取り違え", "", "", "", RememberedAcceptedAt(encounterId))),
            // 409：古い revision
            await SaveAsync(s.Physician, recordId, SaveBody(patientId, encounterId, revision + 5, "秘匿SOAP-古い画面", "", "", "")),
            // 403：作成者でない医師
            await SaveAsync(second, recordId, SaveBody(patientId, encounterId, revision, "秘匿SOAP-二人目", "", "", "")),
        };

        // 5xx：下書きの UPDATE を止めて、DB の誤り（例外）の経路を通す
        await RevokeAsync("REVOKE UPDATE ON records.record_draft FROM zero_app");
        answers.Add(await SaveAsync(s.Physician, recordId, SaveBody(patientId, encounterId, revision, "秘匿SOAP-DB誤り", "", "", "")));

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.Forbidden], answers.Take(4).Select(a => a.StatusCode));
        Assert.True((int)answers[4].StatusCode >= 500, $"{(int)answers[4].StatusCode}");
        foreach (var answer in answers)
            Assert.DoesNotContain("秘匿SOAP", await answer.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        AssertLogsDoNotContain("秘匿SOAP", "架空　太郎", "カクウ");
        Assert.Equal("秘匿SOAP-元", await ScalarAdminAsync("SELECT subjective FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(recordId))));
    }

    [Fact]
    [Trait("Req", "REQ-320-3")]
    [Trait("Hazard", "HZ-103")]
    public void REQ320_3_the_records_append_only_tables_are_checked_at_startup_and_match_the_finalized_tables_of_the_gate_rules()
    {
        // 起動時の確かめ（DatabaseRoleGuard の条件7）の対象に、記録と確定した版が入っている（visit-flow.md 5.2節）。
        Assert.Contains("records.clinical_record", Zero.Api.DatabaseRoleGuard.AppendOnlyTables);
        Assert.Contains("records.record_version", Zero.Api.DatabaseRoleGuard.AppendOnlyTables);
        Assert.All(Zero.Modules.Audit.AuditModule.AppendOnlyTables, t => Assert.Contains(t, Zero.Api.DatabaseRoleGuard.AppendOnlyTables));

        // モジュールの一覧と、関門のファイルの性格の一覧（records スキーマの「確定版」の表）は両方向に同じ。
        var finalizedInRules = DatabasePrivilegeRules.Characters
            .Where(pair => pair.Key.StartsWith(RecordsModule.Schema + ".", StringComparison.Ordinal) && pair.Value.Contains("finalized", StringComparer.Ordinal))
            .Select(pair => pair.Key)
            .ToArray();
        Assert.Empty(finalizedInRules.Except(RecordsModule.AppendOnlyTables, StringComparer.Ordinal));
        Assert.Empty(RecordsModule.AppendOnlyTables.Except(finalizedInRules, StringComparer.Ordinal));
    }
}
