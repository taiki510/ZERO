using System.Net;

using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（M3-14、リスクA）の受入試験 LN-10：権限と見せる範囲、ログ・監査に検査・栄養指導の中身を出さないこと（billing-medical-data.md 12.10・12.11）。
/// 送信は billing.operate、下見は billing.operate.view（医師・看護師は閲覧だけ、管理栄養士・管理者はどちらもなし）。医事職員の下見に栄養指導の記録の中身（4欄）が出ない（REQ-701）。
/// ログの確かめで、栄養指導の時間（30 など）と形（individual など）の値は、ありふれた語・数でほかの行と重なるので照らさない（確かめていない項目。PR 本文）。
/// 記録・版の ID は GUID なので、GUID を除いて照らす <see cref="BillingLinkTestBase.AssertNoWordInLogs"/> でなく、行に直接含まれないかを見る。
/// 実装より先に qa が書いた。
/// </summary>
public sealed class Issue543AuthorizationAndLogTests : Issue543Base
{
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Physician, true)]
    [InlineData(Role.Nurse, true)]
    [InlineData(Role.Dietitian, false)]
    [InlineData(Role.Admin, false)]
    public async Task LN10_staff_without_billing_operate_get_403_on_send_and_the_preview_of_labs_and_nutrition_follows_billing_operate_view(Role role, bool canView)
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        await FinalizedNgAsync(r);
        var user = await LoginAsync(r.S.Tenant, "test-user-16", "架空 職員", role);
        var before = await Written543Async(r.S.Tenant);
        var calls = CallsOf("SubmitMedicalDataAsync");
        var denials = await DenialsAsync(r.S.Tenant, "billing.operate");

        Assert.Equal(HttpStatusCode.Forbidden, (await SendMdAsync(user, r.EncounterId, r.PatientId)).StatusCode);
        var preview = await PreviewAsync(user, r.EncounterId);
        var text = await preview.Content.ReadAsStringAsync(Ct);
        Assert.Equal(canView ? HttpStatusCode.OK : HttpStatusCode.Forbidden, preview.StatusCode);
        if (!canView)
        {
            Assert.DoesNotContain(LabNames[Hba1c], text, StringComparison.Ordinal);
            Assert.True(await DenialsAsync(r.S.Tenant, "billing.operate.view") >= 1);
        }

        foreach (var ng in new[] { NgS, NgO, NgA, NgP }) Assert.DoesNotContain(ng, text, StringComparison.Ordinal);
        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(calls, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(denials + 1, await DenialsAsync(r.S.Tenant, "billing.operate"));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-531")]
    public async Task LN10_the_clerk_preview_shows_lab_names_and_the_nutrition_facts_but_no_nutrition_record_content()
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)], request: true);
        await FinalizedNgAsync(r, withRequest: true);

        var text = await (await PreviewAsync(r.S.Clerk, r.EncounterId)).Content.ReadAsStringAsync(Ct);

        Assert.Contains(LabNames[Hba1c], text, StringComparison.Ordinal);
        foreach (var ng in NgSoap) Assert.DoesNotContain(ng, text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-6")]
    [Trait("Hazard", "HZ-531")]
    public async Task LN10_logs_and_audit_carry_neither_lab_names_claim_codes_nor_nutrition_record_ids()
    {
        // 送信・下見・409（栄養指導の記録の下書き）・削除・新しい世代の経路を通す
        var s = await SetUpReceptionAsync();
        var r = await Ready543Async(setup: s, labs: [Lab(SameDay, Hba1c, Ldl)], request: true);
        var ng = await FinalizedNgAsync(r, withRequest: true);
        _ = await PreviewAsync(s.Clerk, r.EncounterId);
        var md = await SendMdIdAsync(r.X);
        var corrected = await CorrectNgAsync(r, ng);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.X, md)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ReplaceMdAsync(r.X, md)).StatusCode);

        var drafted = await Ready543Async(setup: s, person: 2, labs: [Lab(SameDay, Hba1c)]);
        var draft = await NgDraftAsync(s, drafted.EncounterId, drafted.PatientId, null);
        await AssertStatusAsync(await SendMdAsync(drafted.R), HttpStatusCode.Conflict, "open-nutrition-record-drafts");

        var words = new List<string> { LabNames[Hba1c], LabNames[Ldl], Hba1c, Ldl };
        foreach (var code in new[] { Hba1c, Ldl }) words.Add((await ClaimCodeOfAsync(r.LabOf(Hba1c).Release, code))!);
        AssertNoWordInLogs([.. words]);
        foreach (var (_, _, line) in LevelLog.Lines)
            foreach (var word in words) IdentifierNoise.AssertDoesNotContainOutsideIds(word, line, "ログ");
        foreach (var id in new[] { ng.RecordId, ng.VersionId, corrected.VersionId, r.RequestId!, draft.RecordId })
        {
            Assert.DoesNotContain(Logs.Lines, l => l.Contains(id, StringComparison.OrdinalIgnoreCase));
            foreach (var (_, _, line) in LevelLog.Lines) Assert.DoesNotContain(id, line, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var word in words.Concat([NgS, NgO, NgA, NgP])) Assert.False(await AuditRowsContainAsync(s.Tenant, word), $"監査に {word} が出ている");
    }
}
