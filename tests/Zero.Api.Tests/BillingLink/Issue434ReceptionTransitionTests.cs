using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）の受入試験：受付の遷移の主体（BL8-22。設計メモ docs/specs/billing-automation.md 8.2 の「受付の遷移の主体」、ADR-0038 決定4、受入条件3）。
/// 自動の送信で受付が「会計待ち」になった遷移は system（職員なし）、職員の送信の遷移は staff でその職員。DB の CHECK と、口の確かめ（範囲と主体の食い違いは例外）。
/// PR #486 は BL8-22 の試験を持たないので、実装者が書いた（#434 の PM の記録の推奨2：System の受け入れは背景の処理の中にいることを積極的に確かめる）。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "434")]
public sealed class Issue434ReceptionTransitionTests : Issue434Base
{
    private const string CheckFailed = "23514";

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_22_an_automatic_visit_send_moves_the_encounter_with_a_system_transition_and_a_staff_send_with_that_staff()
    {
        var s = await SetUpReceptionAsync();
        var staffSent = await SentAsync(s, 1); // 職員の送信（来院、zero）
        await UseOnFinalizeAsync(s);
        var auto = await FinalizedAsync(s, 2);
        for (var i = 0; i < 4 && await JobOutcomeAsync(auto.EncounterId) is null; i++) await RoundAsync(s);

        Assert.Equal(("system", (Guid?)null), await TransitionAsync(auto.EncounterId));
        var visit = Assert.Single(await SubmissionsOfAsync(staffSent.EncounterId), x => x.Kind == "visit_registration");
        Assert.Equal(("staff", visit.RequestedBy), await TransitionAsync(staffSent.EncounterId));
        Assert.Equal(s.ClerkStaffId, visit.RequestedBy);

        var audits = await AuditOfAsync(s.Tenant, "reception.status_changed");
        Assert.Contains(audits, a => a.ActorKind == "system" && a.Patient == Guid.Parse(auto.PatientId));
        Assert.DoesNotContain(audits, a => a.ActorKind == "system" && a.Patient == Guid.Parse(staffSent.PatientId));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_22_the_first_automatic_medical_data_send_of_a_receipt_system_clinic_moves_the_encounter_with_a_system_transition()
    {
        var s = await SetUpReceptionAsync();
        await SetSettingAsync(s, OwnerKey, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var r = await FinalizedAsync(s, 1);
        await RoundAsync(s);
        await LinkLaterAsync(r, 1);
        await RoundAsync(s);

        Assert.Equal("submitted", (await JobOutcomeAsync(r.EncounterId))?.Outcome);
        Assert.Equal(("system", (Guid?)null), await TransitionAsync(r.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_22_the_database_refuses_a_system_row_with_staff_a_staff_row_without_staff_and_a_system_row_of_another_cause()
    {
        var s = await SetUpReceptionAsync();
        var r = await FinalizedAsync(s, 1);
        var e = Guid.Parse(r.EncounterId);

        async Task<string?> TryInsertAsync(string kind, Guid? by, string cause)
        {
            await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using var command = new NpgsqlCommand("""
                INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, source_id, changed_by, changed_by_kind)
                VALUES (gen_random_uuid(), @t, @e, 90, 'examination_finished', 'awaiting_billing', @cause, gen_random_uuid(), @by, @kind)
                """, connection, tx);
            command.Parameters.AddWithValue("t", s.Tenant.Id);
            command.Parameters.AddWithValue("e", e);
            command.Parameters.AddWithValue("cause", cause);
            command.Parameters.AddWithValue("by", (object?)by ?? DBNull.Value);
            command.Parameters.AddWithValue("kind", kind);
            try
            {
                await command.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (PostgresException ex)
            {
                return ex.SqlState;
            }
            finally
            {
                await tx.RollbackAsync(Ct);
            }
        }

        Assert.Null(await TryInsertAsync("system", null, "billing_submitted")); // 対照：通る形
        Assert.Null(await TryInsertAsync("staff", s.ClerkStaffId, "billing_submitted"));
        Assert.Equal(CheckFailed, await TryInsertAsync("system", s.ClerkStaffId, "billing_submitted"));
        Assert.Equal(CheckFailed, await TryInsertAsync("staff", null, "billing_submitted"));
        Assert.Equal(CheckFailed, await TryInsertAsync("system", null, "record_finalized"));
        Assert.Equal(CheckFailed, await TryInsertAsync("robot", null, "billing_submitted"));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_22_passing_system_outside_the_background_or_staff_inside_it_throws_before_writing()
    {
        var s = await SetUpReceptionAsync();
        var r = await FinalizedAsync(s, 1);
        var before = await TransitionCountAsync(r.EncounterId);

        // 背景の処理の印のない範囲（ログインした職員もいない）で System を渡す
        await Assert.ThrowsAsync<InvalidOperationException>(() => WithLockedAsync(s, r.EncounterId, background: false,
            (progress, locked) => progress.BillingSubmittedAsync(locked, Guid.NewGuid(), EncounterTransitionActor.System, Ct)));

        // 背景の処理の範囲で Staff を渡す
        await Assert.ThrowsAsync<InvalidOperationException>(() => WithLockedAsync(s, r.EncounterId, background: true,
            (progress, locked) => progress.BillingSubmittedAsync(locked, Guid.NewGuid(), EncounterTransitionActor.Staff(new StaffId(s.ClerkStaffId)), Ct)));

        Assert.Equal(before, await TransitionCountAsync(r.EncounterId));
    }

    private async Task WithLockedAsync(Setup s, string encounterId, bool background, Func<IEncounterProgress, LockedEncounter, Task> body)
    {
        await using var scope = Services.CreateAsyncScope();
        if (background) scope.ServiceProvider.GetRequiredService<BackgroundExecution>().Enter();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(s.Tenant.Id), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        try
        {
            var progress = scope.ServiceProvider.GetRequiredService<IEncounterProgress>();
            var locked = await progress.LockAsync(new EncounterId(Guid.Parse(encounterId)), Ct);
            Assert.NotNull(locked);
            await body(progress, locked);
        }
        finally
        {
            await unitOfWork.RollbackAsync(Ct);
        }
    }

    private async Task<(string? Kind, Guid? By)> TransitionAsync(string encounterId)
    {
        var row = Assert.Single(await RowsAdminAsync(
            "SELECT changed_by_kind, changed_by FROM reception.encounter_status_change WHERE encounter_id = @e AND cause = 'billing_submitted'", ("e", Guid.Parse(encounterId))));
        return ((string?)row["changed_by_kind"], (Guid?)row["changed_by"]);
    }

    private async Task<int> TransitionCountAsync(string encounterId) =>
        (await RowsAdminAsync("SELECT id FROM reception.encounter_status_change WHERE encounter_id = @e", ("e", Guid.Parse(encounterId)))).Count;
}
