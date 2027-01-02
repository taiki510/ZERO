using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>書き出し・取り込みの登録（運用者の手順が組み立てる。docs/specs/tenant-export.md 3節）。</summary>
public static class ReceptionPortability
{
    /// <summary>受付の部分と、受付の確かめの口を登録する。AddZeroKernel・AddAccessPortability・AddPatientsPortability の後に呼ぶ。</summary>
    public static IServiceCollection AddReceptionPortability(this IServiceCollection services)
    {
        services.AddScoped<ITenantPortableSection, ReceptionPortableSection>();
        services.AddScoped<IPortableEncounterCheck, PortableEncounterCheck>();
        services.AddScoped<IPortableDepartmentCheck, PortableDepartmentCheck>();

        // 文書の取り込みが使う Orders の読みの口（処方を出した日）が、受付の診療日を読む（documents.md 11節、#550）。
        services.AddTenantScopedDbContext<ReceptionDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", ReceptionModule.Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddScoped<IEncounterDirectory, EncounterStore>();
        return services;
    }
}

/// <summary>
/// 取り込みで他のモジュールが確かめる、受付の事実（tenant-export.md 3.3節の (A)(B)）。担当医と診療科は、会計連携の送信の行が受付から写した値と
/// 同じかを確かめるために足した（14.5節の (A)。#433）。<paramref name="Status"/> は受付のいまの状態の符号（accepted・in_examination・examination_finished・
/// awaiting_billing・cancelled）で、処方の取り込みが「記録の確定の後の受付に開いた下書きがない」を確かめるために足した（15.5 の (B)。#447）。
/// </summary>
public sealed record PortableEncounterFacts(PatientId Patient, DateOnly ServiceDate, bool Cancelled, StaffId AttendingPhysician, DepartmentId Department, string Status);

/// <summary>
/// 取り込んだ受付の遷移のうち、会計連携へ送った遷移（cause = billing_submitted）。<paramref name="Submission"/> は遷移の sourceId で、その送信の ID を指す（14.5節の (A)）。
/// <paramref name="ChangedBy"/> は遷移を行った職員（<paramref name="ChangedByKind"/> が staff のときだけ値を持つ。system は背景の処理の自動の送信。billing-automation.md 8.2・15.3）で、
/// 会計連携の取り込みが、送信の主体の種類と対応すること・staff なら送信の requestedBy と同じことを確かめる（3.3節・14.5節の (B)）。
/// 送信の ID の型は会計連携のモジュールにあるので、素の Guid で渡す（<see cref="IEncounterProgress.BillingSubmittedAsync"/> の submissionId と同じ例外。#244 の設計メモ 4.2）。
/// </summary>
public sealed record PortableBillingSubmittedTransition(EncounterId Encounter, int Sequence, Guid? Submission, StaffId? ChangedBy, string ChangedByKind);

/// <summary>取り込んだ受付のうち、いまの状態が診察終了のもの（billing-automation.md 15.3。取り込みで確定と同時の送信を止める行を足すために会計連携が読む）。</summary>
/// <summary>
/// 取り込んだ受付の遷移のうち、会計済みにした遷移（cause = settlement_confirmed。billing-link-m3.md 14.3・14.11、#542）。<paramref name="Confirmation"/> は遷移の sourceId で、
/// 会計連携の会計済みの記録（billing_link.settlement_confirmation）の ID を指す。型は会計連携のモジュールにあるので素の Guid で渡す（送信の ID と同じ例外）。
/// </summary>
public sealed record PortableSettlementConfirmedTransition(EncounterId Encounter, Guid? Confirmation, StaffId? ChangedBy);

/// <summary>
/// 取り込んだ受付の遷移のうち、予診を記録した遷移（cause = preinterview_recorded。preinterview.md 6.6・14節、#531）。<paramref name="Source"/> は遷移の sourceId で、
/// Records の予診の版1の ID を指す（Reception の側の型 <see cref="PreinterviewVersionRef"/>）。Records の取り込みが、同じ受付の予診の版1を指すこと・
/// <paramref name="ChangedBy"/> がその版の recordedBy と同じことを確かめる（billing_submitted の (w) と同じ形）。
/// </summary>
public sealed record PortablePreinterviewRecordedTransition(EncounterId Encounter, PreinterviewVersionRef? Source, StaffId? ChangedBy);

/// <summary>
/// 取り込んだ受付のうち、いまの状態が「診察終了」「会計待ち」「会計済み」のもの（billing-automation.md 15.3、#1061）。
/// <paramref name="ExaminationFinished"/> は、いまの状態が「診察終了」か。<paramref name="RecordFinalizedAt"/> は、記録の確定で「診察終了」になった最後の時刻。
/// </summary>
public sealed record PortableFinishedEncounter(EncounterId Encounter, PatientId Patient, DateOnly ServiceDate, bool ExaminationFinished, DateTime? RecordFinalizedAt);

/// <summary>
/// 取り込んだ受付の遷移のうち、「診察終了」からの手での戻し（cause = manual_revert、fromStatus = examination_finished。#545、reception-list-remaining.md 10節）。
/// 会計連携の取り込みが、戻しの時点で送信・照会・会計済みの行か、終わっていない確定と同時の送信の仕事がなかったことを確かめる（7.2 の手順8）。
/// </summary>
public sealed record PortableExaminationFinishedRevert(EncounterId Encounter, DateTime ChangedAt);

/// <summary>取り込みの中で、他のモジュールの行の受付を確かめる公開の口（ADR-0016）。Reception の取り込みの後に呼ぶ。</summary>
public interface IPortableEncounterCheck
{
    /// <summary>いまの医療機関の受付の事実。見えない受付（存在しない・別の医療機関）は結果に含めない。</summary>
    Task<IReadOnlyDictionary<EncounterId, PortableEncounterFacts>> GetAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken);

    /// <summary>
    /// いまの医療機関の受付の遷移のうち、会計連携へ送った遷移（cause = billing_submitted）のすべて（受付・番号の順）。Reception の取り込みが入れた行を、
    /// 会計連携の取り込みが確かめるために読む（tenant-export.md 14.5節の (A)）。
    /// </summary>
    Task<IReadOnlyList<PortableBillingSubmittedTransition>> GetBillingSubmittedTransitionsAsync(CancellationToken cancellationToken);

    /// <summary>いまの医療機関の受付の遷移のうち、会計済みにした遷移（cause = settlement_confirmed）のすべて（受付・番号の順。billing-link-m3.md 14.11、#542）。</summary>
    Task<IReadOnlyList<PortableSettlementConfirmedTransition>> GetSettlementConfirmedTransitionsAsync(CancellationToken cancellationToken);

    /// <summary>いまの医療機関の受付のうち、いまの状態が「診察終了」「会計待ち」「会計済み」のもの（受付の ID の順。billing-automation.md 15.3）。</summary>
    Task<IReadOnlyList<PortableFinishedEncounter>> GetFinishedAsync(CancellationToken cancellationToken);

    /// <summary>いまの医療機関の受付の遷移のうち、予診を記録した遷移（cause = preinterview_recorded）のすべて（受付・番号の順。preinterview.md 14節、#531）。</summary>
    Task<IReadOnlyList<PortablePreinterviewRecordedTransition>> GetPreinterviewRecordedTransitionsAsync(CancellationToken cancellationToken);

    /// <summary>いまの医療機関の受付の遷移のうち、「診察終了」からの手での戻しのすべて（受付・番号の順。#545、reception-list-remaining.md 10節）。</summary>
    Task<IReadOnlyList<PortableExaminationFinishedRevert>> GetExaminationFinishedRevertsAsync(CancellationToken cancellationToken);
}

/// <summary>取り込みの中で、他のモジュールの行の診療科を確かめる公開の口（tenant-export.md 14.5節の (A)、ADR-0016）。Reception の取り込みの後に呼ぶ。</summary>
public interface IPortableDepartmentCheck
{
    /// <summary>いまの医療機関にない診療科（行単位のセキュリティにより、別の医療機関の診療科も「ない」）。</summary>
    Task<IReadOnlySet<DepartmentId>> FindMissingAsync(IReadOnlyCollection<DepartmentId> departments, CancellationToken cancellationToken);
}

internal sealed class PortableDepartmentCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableDepartmentCheck
{
    public async Task<IReadOnlySet<DepartmentId>> FindMissingAsync(IReadOnlyCollection<DepartmentId> departments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(departments);
        var found = new HashSet<Guid>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, "SELECT id FROM reception.department WHERE id = ANY (@ids)");
        command.Parameters.AddWithValue("ids", departments.Select(d => d.Value).Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            found.Add(reader.GetGuid(0));
        }

        return departments.Where(d => !found.Contains(d.Value)).ToHashSet();
    }
}

internal sealed class PortableEncounterCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableEncounterCheck
{
    public async Task<IReadOnlyDictionary<EncounterId, PortableEncounterFacts>> GetAsync(IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encounters);
        var result = new Dictionary<EncounterId, PortableEncounterFacts>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT e.id, e.patient_id, e.service_date, s.status, e.attending_physician, e.department_id FROM reception.encounter e
            JOIN reception.encounter_state s ON s.tenant_id = e.tenant_id AND s.encounter_id = e.id
            WHERE e.id = ANY (@ids)
            """);
        command.Parameters.AddWithValue("ids", encounters.Select(e => e.Value).Distinct().ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[new EncounterId(reader.GetGuid(0))] = new PortableEncounterFacts(
                new PatientId(reader.GetGuid(1)), reader.GetFieldValue<DateOnly>(2), reader.GetString(3) == EncounterStatusCodes.Cancelled,
                new StaffId(reader.GetGuid(4)), new DepartmentId(reader.GetGuid(5)), reader.GetString(3));
        }

        return result;
    }

    public async Task<IReadOnlyList<PortableBillingSubmittedTransition>> GetBillingSubmittedTransitionsAsync(CancellationToken cancellationToken)
    {
        var result = new List<PortableBillingSubmittedTransition>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT encounter_id, sequence, source_id, changed_by, changed_by_kind FROM reception.encounter_status_change
            WHERE tenant_id = @tenant AND cause = @cause ORDER BY encounter_id, sequence
            """);
        command.Parameters.AddWithValue("cause", Causes.BillingSubmitted);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PortableBillingSubmittedTransition(new EncounterId(reader.GetGuid(0)), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.IsDBNull(3) ? null : new StaffId(reader.GetGuid(3)), reader.GetString(4)));
        }

        return result;
    }

    public async Task<IReadOnlyList<PortableSettlementConfirmedTransition>> GetSettlementConfirmedTransitionsAsync(CancellationToken cancellationToken)
    {
        var result = new List<PortableSettlementConfirmedTransition>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT encounter_id, source_id, changed_by FROM reception.encounter_status_change
            WHERE tenant_id = @tenant AND cause = @cause ORDER BY encounter_id, sequence
            """);
        command.Parameters.AddWithValue("cause", Causes.SettlementConfirmed);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PortableSettlementConfirmedTransition(new EncounterId(reader.GetGuid(0)), reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.IsDBNull(2) ? null : new StaffId(reader.GetGuid(2))));
        }

        return result;
    }

    public async Task<IReadOnlyList<PortablePreinterviewRecordedTransition>> GetPreinterviewRecordedTransitionsAsync(CancellationToken cancellationToken)
    {
        var result = new List<PortablePreinterviewRecordedTransition>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT encounter_id, source_id, changed_by FROM reception.encounter_status_change
            WHERE tenant_id = @tenant AND cause = @cause ORDER BY encounter_id, sequence
            """);
        command.Parameters.AddWithValue("cause", Causes.PreinterviewRecorded);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PortablePreinterviewRecordedTransition(new EncounterId(reader.GetGuid(0)), reader.IsDBNull(1) ? null : new PreinterviewVersionRef(reader.GetGuid(1)),
                reader.IsDBNull(2) ? null : new StaffId(reader.GetGuid(2))));
        }

        return result;
    }

    public async Task<IReadOnlyList<PortableFinishedEncounter>> GetFinishedAsync(CancellationToken cancellationToken)
    {
        var result = new List<PortableFinishedEncounter>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT e.id, e.patient_id, e.service_date, s.status = @finished,
                   (SELECT max(c.changed_at) FROM reception.encounter_status_change c
                    WHERE c.tenant_id = e.tenant_id AND c.encounter_id = e.id AND c.cause = @cause AND c.to_status = @finished)
            FROM reception.encounter e
            JOIN reception.encounter_state s ON s.tenant_id = e.tenant_id AND s.encounter_id = e.id
            WHERE e.tenant_id = @tenant AND s.status IN (@finished, @awaiting, @settled) ORDER BY e.id
            """);
        command.Parameters.AddWithValue("finished", EncounterStatusCodes.ExaminationFinished);
        command.Parameters.AddWithValue("awaiting", EncounterStatusCodes.AwaitingBilling);
        command.Parameters.AddWithValue("settled", EncounterStatusCodes.Settled);
        command.Parameters.AddWithValue("cause", Causes.RecordFinalized);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PortableFinishedEncounter(new EncounterId(reader.GetGuid(0)), new PatientId(reader.GetGuid(1)), reader.GetFieldValue<DateOnly>(2),
                reader.GetBoolean(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4)));
        }

        return result;
    }

    public async Task<IReadOnlyList<PortableExaminationFinishedRevert>> GetExaminationFinishedRevertsAsync(CancellationToken cancellationToken)
    {
        var result = new List<PortableExaminationFinishedRevert>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT encounter_id, changed_at FROM reception.encounter_status_change
            WHERE tenant_id = @tenant AND cause = @cause AND from_status = @from ORDER BY encounter_id, sequence
            """);
        command.Parameters.AddWithValue("cause", Causes.ManualRevert);
        command.Parameters.AddWithValue("from", EncounterStatusCodes.ExaminationFinished);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new PortableExaminationFinishedRevert(new EncounterId(reader.GetGuid(0)), reader.GetDateTime(1)));
        }

        return result;
    }
}

/// <summary>
/// 受付（tenant-export.md 4.2節・5.3節）。受付のいまの状態（encounter_state）と、同じ患者・同じ日のロックの行（patient_day）は書き出さず、
/// 状態の遷移の履歴と受付から、決まった規則で作り直す（4.2節、ADR-0028 の決定6）。
/// </summary>
internal sealed partial class ReceptionPortableSection(
    IUnitOfWork unitOfWork, ITenantContext tenantContext, IPortableStaffCheck staffCheck, IPortablePatientCheck patientCheck, IPortableInsuranceCheck insuranceCheck)
    : ITenantPortableSection
{
    internal static readonly PortableItemType Department = new("reception.department", "reception/department.ndjson",
        ["id", "code", "name", "displayOrder", "active", "revision"],
        FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal) { ["revision"] = DepartmentChangeSinceVersion });

    /// <summary>診療科の版番号と変更の記録を足した形の版（#1635）。前の版の診療科は版1で、記録を持たない。</summary>
    internal const int DepartmentChangeSinceVersion = 40;

    /// <summary>診療科の変更の記録（誰が・いつ・前の名前。形の版40）。</summary>
    internal static readonly PortableItemType DepartmentChange = new("reception.department_change", "reception/department_change.ndjson",
        ["id", "departmentId", "kind", "name", "previousName", "displayOrder", "active", "revision", "changedAt", "changedBy"],
        SinceFormatVersion: DepartmentChangeSinceVersion);

    /// <summary>診療科の版番号と変更の記録が合わない（最後の記録が今の内容と違う、記録がないのに版が1でない、版の番号が範囲の外）。</summary>
    internal const string DepartmentHistoryRule = "reception.department_history_mismatch";

    /// <summary>受付。appointmentId（予約への結び付き。NULL 可）は形の版3で足した（#368、appointments.md 5.3節）。版1・2の行は null として読む。</summary>
    internal static readonly PortableItemType Encounter = new("reception.encounter", "reception/encounter.ndjson",
    [
        "id", "patientId", "serviceDate", "acceptedAt", "acceptedBy", "departmentId", "attendingPhysician", "visitKind", "sameDayReason",
        "identityLinkAcknowledged", "createRequestId", "appointmentId",
    ], FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal) { ["appointmentId"] = 3 });

    /// <summary>
    /// 拒まずに入れて知らせる規則（appointments.md 5.3節、6.2節の 1(c)、14節の8）：いまの状態が来院・受診済みで、最後の出来事の受付が取り消されている予約。
    /// </summary>
    internal const string AppointmentEncounterCancelledRule = "reception.appointment_encounter_cancelled";

    private readonly List<PortableNotice> _notices = [];

    /// <summary>
    /// 受付の状態の遷移。changedByKind（遷移の主体の種類。staff・system）は形の版5で足した（#434、billing-automation.md 15.3）。版1〜4の行は staff として読む。
    /// changedBy は staff のときだけ値を持つ。
    /// </summary>
    internal static readonly PortableItemType StatusChange = new("reception.encounter_status_change", "reception/encounter_status_change.ndjson",
        ["id", "encounterId", "sequence", "fromStatus", "toStatus", "cause", "reason", "sourceId", "changedAt", "changedBy", "changedByKind", "requestId"],
        FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal) { ["changedByKind"] = ChangedByKindSinceVersion, ["requestId"] = ManualRevertSinceVersion });

    /// <summary>遷移の主体の種類を足した形の版。</summary>
    internal const int ChangedByKindSinceVersion = 5;

    /// <summary>手での戻しの二重送信の鍵（requestId）と受付の設定の変更の記録を足した形の版（#545、reception-list-remaining.md 10節）。前の版は戻しの行を持たない。</summary>
    internal const int ManualRevertSinceVersion = 21;

    /// <summary>受付の設定の変更の記録（6.3。billing_link.setting_change と同じ形。形の版21）。</summary>
    internal static readonly PortableItemType SettingChange = new("reception.setting_change", "reception/setting_change.ndjson",
        ["id", "key", "revision", "oldValue", "value", "reason", "changedBy", "changedAt"], SinceFormatVersion: ManualRevertSinceVersion);

    // 手での戻しの行を拒む理由（10節。業務の道の 7.2 の手順を1つずつ写す）。
    internal const string RevertNotAllowedRule = "reception.revert_not_allowed";
    internal const string RevertTargetMismatchRule = "reception.revert_target_mismatch";
    internal const string RevertReasonMissingRule = "reception.revert_reason_missing";
    internal const string RevertRequestIdMissingRule = "reception.revert_request_id_missing";
    internal const string RevertNotOnServiceDateRule = "reception.revert_not_on_service_date";

    /// <summary>遷移の主体の種類が範囲の外か、CHECK の組（system は原因 billing_submitted だけ・system なら changedBy が null・staff なら changedBy がある）に合わない。</summary>
    internal const string ChangedByKindRule = "reception.changed_by_kind_invalid";

    /// <summary>遷移の主体の種類（版4以下は staff。版5は必須）。範囲と CHECK の組を確かめる（billing-automation.md 8.2・15.3）。</summary>
    private static string ChangedByKindOf(PortableRow row, int formatVersion)
    {
        var kind = formatVersion >= ChangedByKindSinceVersion ? row.Text("changedByKind") : "staff";
        var valid = kind switch
        {
            "staff" => !row.IsNull("changedBy"),
            "system" => row.IsNull("changedBy") && row.NullableText("cause") == Causes.BillingSubmitted,
            _ => false,
        };
        return valid ? kind : throw row.Violation("changedByKind", ChangedByKindRule);
    }

    /// <summary>手での戻しの二重送信の鍵（版18以下には項目がなく、戻しの行もない）。</summary>
    private static Guid? RequestIdOf(PortableRow row, int formatVersion) =>
        formatVersion >= ManualRevertSinceVersion ? row.NullableUuid("requestId") : null;

    /// <summary>
    /// 手での戻しの行（10節）。業務の道（EncounterRevertEndpoints、7.2）の手順を、取り込みで確かめられるものだけ写す：理由（1〜200字）と requestId があり、
    /// 職員ごとに requestId が重ならず、戻した日（Asia/Tokyo）が受付の診療日で、「診察中」からの戻しは「診察終了」に進んだことがない受付で、
    /// 戻す先が最も新しい診察の開始の直前の状態（手順7）。会計連携の止め（手順8）は会計連携の取り込みが、時点の権限は職員の確かめが見る。
    /// </summary>
    private static void ValidateRevert(
        PortableRow row, string from, string to, DateTime at, DateOnly serviceDate, bool everFinished, string? latestStartFrom, int formatVersion,
        HashSet<(Guid By, Guid Request)> requests)
    {
        var reason = row.NullableText("reason");
        if (RevertRules.NormalizeReason(reason) is not { } normalized || normalized != reason)
        {
            throw row.Violation("reason", RevertReasonMissingRule);
        }

        if (RequestIdOf(row, formatVersion) is not { } request)
        {
            throw row.Violation("requestId", RevertRequestIdMissingRule);
        }

        if (!row.IsNull("changedBy") && !requests.Add((row.Uuid("changedBy"), request)))
        {
            throw row.Violation("requestId", "value.duplicate");
        }

        if (DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(at, Tokyo)) != serviceDate)
        {
            throw row.Violation("changedAt", RevertNotOnServiceDateRule);
        }

        if (from == EncounterStatusCodes.InExamination)
        {
            if (everFinished)
            {
                throw row.Violation("fromStatus", RevertNotAllowedRule);
            }

            if (to != latestStartFrom)
            {
                throw row.Violation("toStatus", RevertTargetMismatchRule);
            }
        }
    }

    private static int FormatVersionOf(IPortableReader reader) =>
        reader.ManifestEntry("formatVersion") is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out var version) ? version : PortableFolderReader.CurrentVersion;

    /// <summary>予約（docs/specs/appointments.md 5.3節。形の版2で足した）。</summary>
    internal static readonly PortableItemType Appointment = new("reception.appointment", "reception/appointment.ndjson",
        ["id", "patientId", "createdAt", "createdBy", "identityLinkAcknowledged", "createRequestId"], SinceFormatVersion: 2);

    /// <summary>予約の出来事（5.3節。形の版2で足した）。startTime は Asia/Tokyo の「時:分」の文字列。</summary>
    internal static readonly PortableItemType AppointmentEvent = new("reception.appointment_event", "reception/appointment_event.ndjson",
    [
        "id", "appointmentId", "sequence", "previousSequence", "fromStatus", "toStatus", "cause", "serviceDate", "startTime", "durationMinutes",
        "departmentId", "attendingPhysician", "kind", "memo", "encounterId", "cancelReasonKind", "reason", "changedAt", "changedBy",
    ], SinceFormatVersion: 2);

    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    /// <summary>受付の保険の選択・選択の中身・受付の資格確認を足した形の版（#530、reception-insurance.md 8節）。前の版は3つとも0件として読む（知らせない）。</summary>
    internal const int InsuranceSinceVersion = 14;

    internal static readonly PortableItemType InsuranceSelection = new("reception.encounter_insurance_selection", "reception/encounter_insurance_selection.ndjson",
        ["id", "encounterId", "patientId", "sequence", "prevSequence", "requestId", "selectedAt", "selectedBy"], SinceFormatVersion: InsuranceSinceVersion);

    internal static readonly PortableItemType InsuranceSelectionMember = new("reception.encounter_insurance_selection_member", "reception/encounter_insurance_selection_member.ndjson",
        ["selectionId", "patientId", "position", "kind", "insuranceId", "insuranceVersionId"], SinceFormatVersion: InsuranceSinceVersion);

    internal static readonly PortableItemType EligibilityCheck = new("reception.encounter_eligibility_check", "reception/encounter_eligibility_check.ndjson",
    [
        "id", "encounterId", "patientId", "sequence", "outcome", "method", "insuranceId", "targetKind", "patientVerificationId", "requestId", "checkedAt", "checkedBy",
    ], SinceFormatVersion: InsuranceSinceVersion);

    /// <summary>選択の中身の版が、受付の患者の版でない・件や種類が版と合わない（8節の (A)。HZ-143）。</summary>
    internal const string InsuranceSelectionReferenceRule = "reception.insurance_selection_reference_invalid";

    /// <summary>資格確認の件が、受付の患者の件でない・種類が件と合わない（8節の (A)）。</summary>
    internal const string EligibilityCheckReferenceRule = "reception.eligibility_check_reference_invalid";

    /// <summary>資格確認が指す確かめの記録の患者・件・方法・職員が、資格確認の行と合わない（8節の (A)）。</summary>
    internal const string EligibilityCheckVerificationRule = "reception.eligibility_check_verification_mismatch";

    /// <summary>公費の位置が1から欠けずに続かない・位置と種類が合わない（8節の (B)）。</summary>
    internal const string InsuranceSelectionPositionRule = "reception.insurance_selection_position_gap";

    /// <summary>受付ごとの選択・資格確認の番号が1から欠けずに続かない、前の番号が1つ前でない。</summary>
    internal const string InsuranceSequenceRule = "reception.insurance_sequence_broken";

    /// <summary>
    /// 通常の書き込みが作る遷移（前の状態、次の状態、きっかけ）の一覧（visit-flow.md 5節、EncounterStore・ReceptionEndpoints）。
    /// これ以外の遷移の並びは、通常の書き込みでは作れないので拒む。
    /// </summary>
    private static readonly HashSet<(string? From, string To, string Cause)> Transitions =
    [
        (null, EncounterStatusCodes.Accepted, Causes.Accepted),
        (EncounterStatusCodes.Accepted, EncounterStatusCodes.InExamination, Causes.ExaminationStarted),
        (EncounterStatusCodes.Accepted, EncounterStatusCodes.PreExamined, Causes.PreinterviewRecorded), // 予診（#531、preinterview.md 6.6）
        (EncounterStatusCodes.PreExamined, EncounterStatusCodes.InExamination, Causes.ExaminationStarted),
        (EncounterStatusCodes.PreExamined, EncounterStatusCodes.ExaminationFinished, Causes.RecordFinalized),
        (EncounterStatusCodes.Accepted, EncounterStatusCodes.ExaminationFinished, Causes.RecordFinalized),
        (EncounterStatusCodes.InExamination, EncounterStatusCodes.ExaminationFinished, Causes.RecordFinalized),
        (EncounterStatusCodes.ExaminationFinished, EncounterStatusCodes.AwaitingBilling, Causes.BillingSubmitted),

        // 会計済み（billing-link-m3.md 14.3。#542）。「診察終了」「会計待ち」からだけ進む。会計済みの受付は記録があるので取り消せない。
        (EncounterStatusCodes.ExaminationFinished, EncounterStatusCodes.Settled, Causes.SettlementConfirmed),
        (EncounterStatusCodes.AwaitingBilling, EncounterStatusCodes.Settled, Causes.SettlementConfirmed),
        (EncounterStatusCodes.Accepted, EncounterStatusCodes.Cancelled, Causes.Cancelled),
        (EncounterStatusCodes.InExamination, EncounterStatusCodes.Cancelled, Causes.Cancelled),
        (EncounterStatusCodes.PreExamined, EncounterStatusCodes.Cancelled, Causes.Cancelled), // 予診を取消した後の受付の取消（#531）

        // 記録を取り消した後の受付の取消（record-corrections.md、EncounterCancellation.CancelCoreAsync）と、レセコンの受付の取消の口（#431。会計待ちの受付を取り消す）。
        // #433 で会計連携の取消の送信を往復させて見つけた（一覧に無く、取消のある医療機関を取り込めなかった）。
        (EncounterStatusCodes.ExaminationFinished, EncounterStatusCodes.Cancelled, Causes.Cancelled),
        (EncounterStatusCodes.AwaitingBilling, EncounterStatusCodes.Cancelled, Causes.Cancelled),

        // 手での戻し（#545、reception-list-remaining.md 4.2 の表）。戻した後に通常の操作で進む組（受付済み・予診済みからの診察の開始、予診、
        // 診察中からの確定・取消）は上にある。
        (EncounterStatusCodes.PreExamined, EncounterStatusCodes.Accepted, Causes.ManualRevert),
        (EncounterStatusCodes.InExamination, EncounterStatusCodes.Accepted, Causes.ManualRevert),
        (EncounterStatusCodes.InExamination, EncounterStatusCodes.PreExamined, Causes.ManualRevert),
        (EncounterStatusCodes.ExaminationFinished, EncounterStatusCodes.InExamination, Causes.ManualRevert),
    ];

    public string Section => "reception";

    public IReadOnlyList<PortableNotice> Notices => _notices;

    public IReadOnlyList<PortableItemType> ItemTypes { get; } =
        [Department, DepartmentChange, Encounter,StatusChange, Appointment, AppointmentEvent, InsuranceSelection, InsuranceSelectionMember, EligibilityCheck, SettingChange,
         .. QuestionnaireItemTypes];

    public async Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Department,
            "SELECT id, code, name, display_order, active, revision FROM reception.department WHERE tenant_id = @tenant ORDER BY id", cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, DepartmentChange, """
            SELECT id, department_id, kind, name, previous_name, display_order, active, revision, changed_at, changed_by
            FROM reception.department_change WHERE tenant_id = @tenant ORDER BY department_id, revision
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Encounter, """
            SELECT id, patient_id, service_date, accepted_at, accepted_by, department_id, attending_physician, visit_kind, same_day_reason,
                   identity_link_acknowledged, create_request_id, appointment_id
            FROM reception.encounter WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, StatusChange, """
            SELECT id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by, changed_by_kind, request_id
            FROM reception.encounter_status_change WHERE tenant_id = @tenant ORDER BY encounter_id, sequence
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, SettingChange, """
            SELECT id, key, revision, old_value::text AS old_value, value::text AS value, reason, changed_by, changed_at
            FROM reception.setting_change WHERE tenant_id = @tenant ORDER BY key, revision
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Appointment, """
            SELECT id, patient_id, created_at, created_by, identity_link_acknowledged, create_request_id
            FROM reception.appointment WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, AppointmentEvent, """
            SELECT id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, to_char(start_time, 'HH24:MI') AS start_time,
                   duration_minutes, department_id, attending_physician, kind, memo, encounter_id, cancel_reason_kind, reason, changed_at, changed_by
            FROM reception.appointment_event WHERE tenant_id = @tenant ORDER BY appointment_id, sequence
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, InsuranceSelection, """
            SELECT id, encounter_id, patient_id, sequence, prev_sequence, request_id, selected_at, selected_by
            FROM reception.encounter_insurance_selection WHERE tenant_id = @tenant ORDER BY encounter_id, sequence
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, InsuranceSelectionMember, """
            SELECT selection_id, patient_id, position, kind, insurance_id, insurance_version_id
            FROM reception.encounter_insurance_selection_member WHERE tenant_id = @tenant ORDER BY selection_id, position
            """, cancellationToken);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, EligibilityCheck, """
            SELECT id, encounter_id, patient_id, sequence, outcome, method, insurance_id, target_kind, patient_verification_id, request_id, checked_at, checked_by
            FROM reception.encounter_eligibility_check WHERE tenant_id = @tenant ORDER BY encounter_id, sequence
            """, cancellationToken);
        await ExportQuestionnairesAsync(writer, cancellationToken);
    }

    public Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var formatVersion = FormatVersionOf(reader);
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        var departments = reader.Rows(Department).Select(d => d.Id<DepartmentId>("id")).ToHashSet();
        ValidateDepartmentHistory(reader, formatVersion, departments, staffUses);

        var encounters = new Dictionary<EncounterId, (PortableRow Row, PatientId Patient, DateOnly ServiceDate, AppointmentId? Appointment)>();
        foreach (var row in reader.Rows(Encounter))
        {
            var id = row.Id<EncounterId>("id");
            var acceptedAt = row.Timestamp("acceptedAt");
            var serviceDate = row.Date("serviceDate");
            if (!departments.Contains(row.Id<DepartmentId>("departmentId")))
            {
                throw row.Violation("departmentId", "reference.missing");
            }

            // 診療日は、受け付けた時刻の Asia/Tokyo の日付（EncounterStore.ClockAsync。同じトランザクションの now() から決まる）。
            if (DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(acceptedAt, Tokyo)) != serviceDate)
            {
                throw row.Violation("serviceDate", "reception.service_date_mismatch");
            }

            if (!encounters.TryAdd(id, (row, row.Id<PatientId>("patientId"), serviceDate, row.NullableId<AppointmentId>("appointmentId"))))
            {
                throw row.Violation("id", "value.duplicate");
            }

            var at = new DateTimeOffset(acceptedAt, TimeSpan.Zero);
            staffUses.Add((row, "acceptedBy", new PortableStaffUse(row.Id<StaffId>("acceptedBy"), at, Operation.AppointmentManage)));
            // 担当医は、受け付けた時点で医師の職種の職員（IStaffDirectory.IsActivePhysicianAsync の、時点での確かめ）。
            staffUses.Add((row, "attendingPhysician", new PortableStaffUse(row.Id<StaffId>("attendingPhysician"), at, Operation.PhysicianRecordWrite)));
        }

        // 受付の患者が、いまの医療機関の患者として実在する（3.3節の (A)。別の医療機関の患者は、行単位のセキュリティで見えず「いない」）。
        var missing = await patientCheck.FindMissingAsync(encounters.Values.Select(e => e.Patient).ToList(), cancellationToken);
        if (encounters.Values.FirstOrDefault(e => missing.Contains(e.Patient)) is { Row: not null } orphan)
        {
            throw orphan.Row.Violation("patientId", "reference.missing");
        }

        // 状態の遷移の履歴：受付ごとに番号が1から欠けずに続き、通常の書き込みが作る遷移だけでできている。
        var changes = reader.Rows(StatusChange)
            .Select(r => (Row: r, Encounter: r.Id<EncounterId>("encounterId"), Sequence: r.Number32("sequence")))
            .ToList();
        foreach (var change in changes.Where(c => !encounters.ContainsKey(c.Encounter)))
        {
            throw change.Row.Violation("encounterId", "reference.missing");
        }

        var last = new Dictionary<EncounterId, (int Sequence, string Status, DateTime At)>();
        var revertRequests = new HashSet<(Guid By, Guid Request)>();
        foreach (var group in changes.GroupBy(c => c.Encounter))
        {
            string? previous = null;
            var expected = 1;
            var everFinished = false;
            string? latestStartFrom = null;
            foreach (var (row, _, sequence) in group.OrderBy(c => c.Sequence))
            {
                var from = row.NullableText("fromStatus");
                var to = row.Text("toStatus");
                var cause = row.Text("cause");
                if (sequence != expected)
                {
                    throw row.Violation("sequence", "reception.status_sequence_broken");
                }

                if (from != previous || !Transitions.Contains((from, to, cause)))
                {
                    throw row.Violation("toStatus", "reception.transition_not_allowed");
                }

                var at = row.Timestamp("changedAt");
                if (cause == Causes.ManualRevert)
                {
                    ValidateRevert(row, from!, to, at, encounters[group.Key].ServiceDate, everFinished, latestStartFrom, formatVersion, revertRequests);
                }
                else if (RequestIdOf(row, formatVersion) is not null)
                {
                    // requestId は手での戻しの行だけが持つ（10節。DB の CHECK でも止まる）。
                    throw row.Violation("requestId", "value.invalid");
                }

                everFinished |= to == EncounterStatusCodes.ExaminationFinished;
                if (cause == Causes.ExaminationStarted)
                {
                    latestStartFrom = from;
                }

                var operation = cause switch
                {
                    Causes.ExaminationStarted or Causes.RecordFinalized => Operation.PhysicianRecordWrite,
                    Causes.Accepted or Causes.Cancelled => Operation.AppointmentManage,
                    // 手での戻し：業務の道（7.2 の手順4）と同じ操作。「診察終了」からは医師の記録、ほかは受付の操作。
                    Causes.ManualRevert => RevertRules.RequiredOperation(from!),
                    // 予診の記録の遷移：予診を記録できる職員は、少なくとも身長・体重の予診を記録できる（#531、preinterview.md 8節。中身に要る操作は Records の版で確かめる）。
                    Causes.PreinterviewRecorded => Operation.PreinterviewHeightWeightRecord,
                    _ => null, // 会計連携へ送った遷移：ここでは職員の実在だけを確かめる。会計連携の取り込みが、sourceId が同じ受付の送信を指すことと、changedBy がその送信の requestedBy（時点の billing.operate を確かめた職員）と同じことを確かめる（3.3節・14.5節）
                };
                // 背景の処理の自動の送信の遷移（system）は職員を持たない。staff の行だけ職員の実在を確かめる（billing-automation.md 15.3）。
                if (ChangedByKindOf(row, formatVersion) == "staff")
                {
                    staffUses.Add((row, "changedBy", new PortableStaffUse(row.Id<StaffId>("changedBy"), new DateTimeOffset(at, TimeSpan.Zero), operation)));
                }

                previous = to;
                expected++;
                last[group.Key] = (sequence, to, at);
            }
        }

        if (encounters.Keys.FirstOrDefault(e => !last.ContainsKey(e)) is var withoutHistory && withoutHistory != default)
        {
            throw encounters[withoutHistory].Row.Violation("id", "reception.status_history_missing");
        }

        var appointments = ValidateAppointments(reader, departments, encounters, staffUses, out var appointmentEvents, out var appointmentLast);
        var appointmentMissing = await patientCheck.FindMissingAsync(appointments.Values.Select(a => a.Patient).ToList(), cancellationToken);
        if (appointments.Values.FirstOrDefault(a => appointmentMissing.Contains(a.Patient)) is { Row: not null } orphanAppointment)
        {
            throw orphanAppointment.Row.Violation("patientId", "reference.missing");
        }

        // 受付の予約は、書き出しの中の予約で、患者が受付の患者と同じ（5.3節。DB の外部キー (tenant_id, appointment_id, patient_id) でも止まる）。
        foreach (var (_, e) in encounters)
        {
            if (e.Appointment is { } linked && (!appointments.TryGetValue(linked, out var a) || a.Patient != e.Patient))
            {
                throw e.Row.Violation("appointmentId", "reference.missing");
            }
        }

        // 拒まずに入れて知らせる（5.3節、14節の8）：来院・受診済みで、最後の出来事の受付が取り消されている予約。予約も受付もファイルのとおりに入れる。
        foreach (var (appointment, final) in appointmentLast.OrderBy(a => a.Key.Value))
        {
            if (final.Status is AppointmentCodes.Arrived or AppointmentCodes.Fulfilled && final.Encounter is { } encounterId
                && last.TryGetValue(new EncounterId(encounterId), out var encounterState) && encounterState.Status == EncounterStatusCodes.Cancelled)
            {
                _notices.Add(new PortableNotice(Appointment.Name, appointment.Value, AppointmentEncounterCancelledRule));
            }
        }

        var insurance = await ValidateInsuranceAsync(reader, encounters, staffUses, cancellationToken);
        var settings = await ValidateSettingsAsync(reader, staffUses, cancellationToken);

        await staffCheck.RequireAllAsync(staffUses, cancellationToken);

        foreach (var row in reader.Rows(Department))
        {
            await Exec("INSERT INTO reception.department (id, tenant_id, code, name, display_order, active, revision) VALUES (@id, @tenant, @code, @name, @order, @active, @revision)",
                cancellationToken, ("id", row.Id<DepartmentId>("id").Value), ("code", row.Text("code")), ("name", row.Text("name")),
                ("order", row.Number32("displayOrder")), ("active", row.Bool("active")), ("revision", DepartmentRevisionOf(row, formatVersion)));
        }

        foreach (var row in reader.Rows(DepartmentChange))
        {
            await Exec("""
                INSERT INTO reception.department_change (id, tenant_id, department_id, kind, name, previous_name, display_order, active, revision, changed_at, changed_by)
                VALUES (@id, @tenant, @department, @kind, @name, @previous, @order, @active, @revision, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("department", row.Id<DepartmentId>("departmentId").Value), ("kind", row.Text("kind")),
                ("name", row.Text("name")), ("previous", row.NullableText("previousName")), ("order", row.Number32("displayOrder")),
                ("active", row.Bool("active")), ("revision", row.Number32("revision")), ("at", row.Timestamp("changedAt")), ("by", row.Id<StaffId>("changedBy").Value));
        }

        // 予約（appointments.md 5.3節の取り込みの順：予約 → 受付（受付が予約を指すので先に入れる）→ 予約の出来事 → いまの状態の作り直し）。
        foreach (var (id, a) in appointments)
        {
            await Exec("""
                INSERT INTO reception.appointment (id, tenant_id, patient_id, created_at, created_by, identity_link_acknowledged, create_request_id)
                VALUES (@id, @tenant, @patient, @at, @by, @ack, @request)
                """, cancellationToken, ("id", id.Value), ("patient", a.Patient.Value), ("at", a.Row.Timestamp("createdAt")), ("by", a.Row.Id<StaffId>("createdBy").Value),
                ("ack", a.Row.Bool("identityLinkAcknowledged")), ("request", a.Row.Uuid("createRequestId")));
        }

        foreach (var (id, e) in encounters)
        {
            var row = e.Row;
            await Exec("""
                INSERT INTO reception.encounter
                  (id, tenant_id, patient_id, service_date, accepted_at, accepted_by, department_id, attending_physician, visit_kind, same_day_reason,
                   identity_link_acknowledged, create_request_id, appointment_id)
                VALUES (@id, @tenant, @patient, @date, @at, @by, @department, @physician, @kind, @reason, @ack, @request, @appointment)
                """, cancellationToken, ("id", id.Value), ("patient", e.Patient.Value), ("date", e.ServiceDate), ("at", row.Timestamp("acceptedAt")),
                ("by", row.Id<StaffId>("acceptedBy").Value), ("department", row.Id<DepartmentId>("departmentId").Value),
                ("physician", row.Id<StaffId>("attendingPhysician").Value), ("kind", row.Text("visitKind")), ("reason", row.NullableText("sameDayReason")),
                ("ack", row.Bool("identityLinkAcknowledged")), ("request", row.Uuid("createRequestId")), ("appointment", e.Appointment?.Value));
        }

        foreach (var (row, encounter, sequence) in changes)
        {
            await Exec("""
                INSERT INTO reception.encounter_status_change
                  (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by, changed_by_kind, request_id)
                VALUES (@id, @tenant, @encounter, @sequence, @from, @to, @cause, @reason, @source, @at, @by, @byKind, @request)
                """, cancellationToken, ("id", row.Uuid("id")), ("encounter", encounter.Value), ("sequence", sequence), ("from", row.NullableText("fromStatus")),
                ("to", row.Text("toStatus")), ("cause", row.Text("cause")), ("reason", row.NullableText("reason")), ("source", row.NullableUuid("sourceId")),
                ("at", row.Timestamp("changedAt")), ("by", row.NullableUuid("changedBy")), ("byKind", ChangedByKindOf(row, formatVersion)),
                ("request", RequestIdOf(row, formatVersion)));
        }

        foreach (var row in settings)
        {
            await Exec("""
                INSERT INTO reception.setting_change (id, tenant_id, key, revision, old_value, value, reason, changed_by, changed_at)
                VALUES (@id, @tenant, @key, @revision, @old::jsonb, @value::jsonb, @reason, @by, @at)
                """, cancellationToken, ("id", row.Uuid("id")), ("key", row.Text("key")), ("revision", row.Number("revision")), ("old", row.NullableText("oldValue")),
                ("value", row.NullableText("value")), ("reason", row.Text("reason")), ("by", row.Uuid("changedBy")), ("at", row.Timestamp("changedAt")));
        }

        // 作り直す（4.2節）：いまの状態 ＝ 遷移の番号が最大の行。同じ患者・同じ日の件数 ＝ 受付の件数（取り消した受付も含む）。
        foreach (var (encounter, state) in last)
        {
            await Exec("INSERT INTO reception.encounter_state (tenant_id, encounter_id, status, last_sequence, updated_at) VALUES (@tenant, @encounter, @status, @sequence, @at)",
                cancellationToken, ("encounter", encounter.Value), ("status", state.Status), ("sequence", state.Sequence), ("at", state.At));
        }

        foreach (var day in encounters.Values.GroupBy(e => (e.Patient, e.ServiceDate)))
        {
            await Exec("INSERT INTO reception.patient_day (tenant_id, patient_id, service_date, encounter_count) VALUES (@tenant, @patient, @date, @count)",
                cancellationToken, ("patient", day.Key.Patient.Value), ("date", day.Key.ServiceDate), ("count", day.Count()));
        }

        // 番号の順に入れる（つながりの外部キーが前の出来事を指すため）。
        foreach (var row in appointmentEvents.OrderBy(r => r.Uuid("appointmentId")).ThenBy(r => r.Number32("sequence")))
        {
            await Exec("""
                INSERT INTO reception.appointment_event
                  (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time, duration_minutes,
                   department_id, attending_physician, kind, memo, encounter_id, cancel_reason_kind, reason, changed_at, changed_by)
                VALUES (@id, @tenant, @appointment, @sequence, @previous, @from, @to, @cause, @date, @time::time, @duration,
                        @department, @physician, @kind, @memo, @encounter, @cancelKind, @reason, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("appointment", row.Uuid("appointmentId")), ("sequence", row.Number32("sequence")),
                ("previous", row.NullableNumber("previousSequence") is null ? null : row.Number32("previousSequence")),
                ("from", row.NullableText("fromStatus")), ("to", row.Text("toStatus")), ("cause", row.Text("cause")), ("date", row.Date("serviceDate")),
                ("time", row.Text("startTime")), ("duration", row.Number32("durationMinutes")), ("department", row.Uuid("departmentId")),
                ("physician", row.NullableUuid("attendingPhysician")), ("kind", row.Text("kind")), ("memo", row.NullableText("memo")),
                ("encounter", row.NullableUuid("encounterId")), ("cancelKind", row.NullableText("cancelReasonKind")), ("reason", row.NullableText("reason")),
                ("at", row.Timestamp("changedAt")), ("by", row.Id<StaffId>("changedBy").Value));
        }

        // 作り直す（ADR-0028 の決定6）：いまの状態 ＝ 予約ごとに番号が最大の出来事（状態・予約の日・番号・時刻）。
        foreach (var (appointment, final) in appointmentLast)
        {
            await Exec("""
                INSERT INTO reception.appointment_state (tenant_id, appointment_id, status, service_date, last_sequence, updated_at)
                VALUES (@tenant, @appointment, @status, @date, @sequence, @at)
                """, cancellationToken, ("appointment", appointment.Value), ("status", final.Status), ("date", final.ServiceDate), ("sequence", final.Sequence), ("at", final.At));
        }

        await InsertInsuranceAsync(insurance, cancellationToken);

        // 問診（#546）。受付と状態を入れた後（結び付けが受付と患者の組を外部キーで指し、取り消した受付を状態で数えるため）
        await ImportQuestionnairesAsync(reader, encounters, cancellationToken);
    }

    private sealed record InsuranceRows(List<PortableRow> Selections, List<PortableRow> Members, List<PortableRow> Checks);

    /// <summary>
    /// 受付の保険の選択・資格確認の確かめ（reception-insurance.md 8節）。何かを書く前に行う。値は出さない（規則の符号と項目名だけ）。
    /// (A) 選択の中身の版・資格確認の件・確かめの記録が受付の患者のもので、件・種類・方法・職員が合う。(B) 時点の職種、公費の位置、番号のつながり。
    /// 取消の後の行かは確かめない（時刻はロックの順と逆になりうる。8節の (B) の表）。選ぶときに今の版だったかも確かめない。
    /// </summary>
    private async Task<InsuranceRows> ValidateInsuranceAsync(
        IPortableReader reader, Dictionary<EncounterId, (PortableRow Row, PatientId Patient, DateOnly ServiceDate, AppointmentId? Appointment)> encounters,
        List<(PortableRow Row, string Field, PortableStaffUse Use)> staffUses, CancellationToken cancellationToken)
    {
        void RequireEncounter(PortableRow row)
        {
            if (!encounters.TryGetValue(row.Id<EncounterId>("encounterId"), out var e) || e.Patient != row.Id<PatientId>("patientId"))
            {
                throw row.Violation("encounterId", "reference.missing");
            }
        }

        static void RequireSequences(IEnumerable<PortableRow> rows, bool withPrevious)
        {
            foreach (var group in rows.GroupBy(r => r.Uuid("encounterId")))
            {
                var expected = 1;
                foreach (var row in group.OrderBy(r => r.Number32("sequence")))
                {
                    var previous = withPrevious ? row.NullableNumber("prevSequence") : null;
                    if (row.Number32("sequence") != expected || (withPrevious && previous != (expected == 1 ? null : expected - 1)))
                    {
                        throw row.Violation("sequence", InsuranceSequenceRule);
                    }

                    expected++;
                }
            }
        }

        var selections = reader.Rows(InsuranceSelection).ToList();
        var selectionPatients = new Dictionary<Guid, PatientId>();
        foreach (var row in selections)
        {
            RequireEncounter(row);
            if (!selectionPatients.TryAdd(row.Uuid("id"), row.Id<PatientId>("patientId")))
            {
                throw row.Violation("id", "value.duplicate");
            }

            var at = new DateTimeOffset(row.Timestamp("selectedAt"), TimeSpan.Zero);
            // 時点の職種（8節の (B)）：書く操作の appointment.manage を確かめる。insurance.record.view は見る操作で、取り込みの職種の確かめ（StaffRoleTimeline）は
            // 書く操作だけを見る。既定の表では appointment.manage を持つ職種はみな insurance.record.view も持つ。
            staffUses.Add((row, "selectedBy", new PortableStaffUse(row.Id<StaffId>("selectedBy"), at, Operation.AppointmentManage)));
        }

        RequireSequences(selections, withPrevious: true);

        var members = reader.Rows(InsuranceSelectionMember).ToList();
        foreach (var row in members)
        {
            if (!selectionPatients.TryGetValue(row.Uuid("selectionId"), out var patient) || patient != row.Id<PatientId>("patientId"))
            {
                throw row.Violation("selectionId", "reference.missing");
            }
        }

        // (B) 位置0は主保険、公費は1から欠けずに続く（DB の CHECK は位置と種類の組だけを守る）。
        foreach (var group in members.GroupBy(r => r.Uuid("selectionId")))
        {
            var publics = group.Where(r => r.Number32("position") != 0).OrderBy(r => r.Number32("position")).ToList();
            for (var i = 0; i < publics.Count; i++)
            {
                if (publics[i].Number32("position") != i + 1)
                {
                    throw publics[i].Violation("position", InsuranceSelectionPositionRule);
                }
            }

            foreach (var row in group)
            {
                if ((row.Number32("position") == 0) != (row.Text("kind") == EligibilityCodes.Medical) || !EligibilityCodes.TryParseKind(row.Text("kind"), out _))
                {
                    throw row.Violation("position", InsuranceSelectionPositionRule);
                }
            }
        }

        // (A) 選択の中身の版は、受付の患者の版で、件が insuranceId、種類が kind と一致する（今の版である必要はない）。
        var versions = await insuranceCheck.GetVersionsAsync(members.Select(r => r.Id<InsuranceVersionId>("insuranceVersionId")).ToList(), cancellationToken);
        foreach (var row in members)
        {
            if (!versions.TryGetValue(row.Id<InsuranceVersionId>("insuranceVersionId"), out var v) || v.PatientId != row.Id<PatientId>("patientId")
                || v.InsuranceId != row.Id<InsuranceId>("insuranceId") || EligibilityCodes.Kind(v.Kind) != row.Text("kind"))
            {
                throw row.Violation("insuranceVersionId", InsuranceSelectionReferenceRule);
            }
        }

        var checks = reader.Rows(EligibilityCheck).ToList();
        foreach (var row in checks)
        {
            RequireEncounter(row);
            var at = new DateTimeOffset(row.Timestamp("checkedAt"), TimeSpan.Zero);
            // 時点の職種（8節の (B)）：書く操作の appointment.manage を確かめる。insurance.record.view は見る操作で、取り込みの職種の確かめ（StaffRoleTimeline）は
            // 書く操作だけを見る。既定の表では appointment.manage を持つ職種はみな insurance.record.view も持つ。
            staffUses.Add((row, "checkedBy", new PortableStaffUse(row.Id<StaffId>("checkedBy"), at, Operation.AppointmentManage)));
            if (!row.IsNull("patientVerificationId"))
            {
                // (B) Patients の確かめの記録を足した行の職員は、その時点で insurance.record を持つ（Patients の側の 8.2節の (B) と同じ規則を両側で）。
                staffUses.Add((row, "checkedBy", new PortableStaffUse(row.Id<StaffId>("checkedBy"), at, Operation.InsuranceRecord)));
            }
        }

        RequireSequences(checks, withPrevious: false);

        var insurances = await insuranceCheck.GetInsurancesAsync(
            checks.Where(r => !r.IsNull("insuranceId")).Select(r => r.Id<InsuranceId>("insuranceId")).ToList(), cancellationToken);
        var verifications = await insuranceCheck.GetVerificationsAsync(
            checks.Where(r => !r.IsNull("patientVerificationId")).Select(r => r.Uuid("patientVerificationId")).ToList(), cancellationToken);
        foreach (var row in checks)
        {
            var patient = row.Id<PatientId>("patientId");
            if (row.NullableId<InsuranceId>("insuranceId") is { } insurance
                && (!insurances.TryGetValue(insurance, out var facts) || facts.PatientId != patient || EligibilityCodes.Kind(facts.Kind) != row.Text("targetKind")))
            {
                throw row.Violation("insuranceId", EligibilityCheckReferenceRule);
            }

            if (row.NullableUuid("patientVerificationId") is { } verification
                && (!verifications.TryGetValue(verification, out var pv) || pv.PatientId != patient || pv.InsuranceId.Value != row.NullableUuid("insuranceId")
                    || !EligibilityCodes.Methods.TryGetValue(row.NullableText("method") ?? string.Empty, out var method) || pv.Method != method
                    || pv.RecordedBy != row.Id<StaffId>("checkedBy")))
            {
                throw row.Violation("patientVerificationId", EligibilityCheckVerificationRule);
            }
        }

        return new InsuranceRows(selections, members, checks);
    }

    private async Task InsertInsuranceAsync(InsuranceRows rows, CancellationToken cancellationToken)
    {
        // 番号の順に入れる（つながりの外部キーが前の選択を指すため）。
        foreach (var row in rows.Selections.OrderBy(r => r.Uuid("encounterId")).ThenBy(r => r.Number32("sequence")))
        {
            await Exec("""
                INSERT INTO reception.encounter_insurance_selection (id, tenant_id, encounter_id, patient_id, sequence, prev_sequence, request_id, selected_at, selected_by)
                VALUES (@id, @tenant, @encounter, @patient, @sequence, @prev, @request, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("encounter", row.Uuid("encounterId")), ("patient", row.Uuid("patientId")),
                ("sequence", row.Number32("sequence")), ("prev", row.NullableNumber("prevSequence") is null ? null : row.Number32("prevSequence")),
                ("request", row.Uuid("requestId")), ("at", row.Timestamp("selectedAt")), ("by", row.Id<StaffId>("selectedBy").Value));
        }

        foreach (var row in rows.Members)
        {
            await Exec("""
                INSERT INTO reception.encounter_insurance_selection_member (tenant_id, selection_id, patient_id, position, kind, insurance_id, insurance_version_id)
                VALUES (@tenant, @selection, @patient, @position, @kind, @insurance, @version)
                """, cancellationToken, ("selection", row.Uuid("selectionId")), ("patient", row.Uuid("patientId")), ("position", (short)row.Number32("position")),
                ("kind", row.Text("kind")), ("insurance", row.Uuid("insuranceId")), ("version", row.Uuid("insuranceVersionId")));
        }

        foreach (var row in rows.Checks)
        {
            await Exec("""
                INSERT INTO reception.encounter_eligibility_check
                  (id, tenant_id, encounter_id, patient_id, sequence, outcome, method, insurance_id, target_kind, patient_verification_id, request_id, checked_at, checked_by)
                VALUES (@id, @tenant, @encounter, @patient, @sequence, @outcome, @method, @insurance, @kind, @verification, @request, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("encounter", row.Uuid("encounterId")), ("patient", row.Uuid("patientId")),
                ("sequence", row.Number32("sequence")), ("outcome", row.Text("outcome")), ("method", row.NullableText("method")),
                ("insurance", row.NullableUuid("insuranceId")), ("kind", row.Text("targetKind")), ("verification", row.NullableUuid("patientVerificationId")),
                ("request", row.Uuid("requestId")), ("at", row.Timestamp("checkedAt")), ("by", row.Id<StaffId>("checkedBy").Value));
        }
    }

    /// <summary>
    /// 予約と出来事の確かめ（appointments.md 5.3節の取り込みで確かめること）。何かを書く前に行う。値は出さない（規則の符号と項目名だけ）。
    /// 出来事の番号が予約ごとに1から欠けずに続き、前の出来事の「次」がこの出来事の「前」で、組が 6.1節の8つのどれか（DB の CHECK・外部キーでも止まる）。
    /// 来院・受診済みの出来事の受付は、書き出しの中の、その予約から作った同じ患者の受付。
    /// </summary>
    private static Dictionary<AppointmentId, (PortableRow Row, PatientId Patient)> ValidateAppointments(
        IPortableReader reader, HashSet<DepartmentId> departments,
        Dictionary<EncounterId, (PortableRow Row, PatientId Patient, DateOnly ServiceDate, AppointmentId? Appointment)> encounters,
        List<(PortableRow Row, string Field, PortableStaffUse Use)> staffUses, out List<PortableRow> events,
        out Dictionary<AppointmentId, (int Sequence, string Status, DateOnly ServiceDate, DateTime At, Guid? Encounter)> lastEvents)
    {
        var last = new Dictionary<AppointmentId, (int Sequence, string Status, DateOnly ServiceDate, DateTime At, Guid? Encounter)>();
        var appointments = new Dictionary<AppointmentId, (PortableRow Row, PatientId Patient)>();
        foreach (var row in reader.Rows(Appointment))
        {
            if (!appointments.TryAdd(row.Id<AppointmentId>("id"), (row, row.Id<PatientId>("patientId"))))
            {
                throw row.Violation("id", "value.duplicate");
            }

            // 予約は、作った時点で予約の権限（どちらか）を持つ職員が作る。栄養指導の権限は予約を作れる職種のすべてが持つ（PermissionTable）。
            staffUses.Add((row, "createdBy", new PortableStaffUse(row.Id<StaffId>("createdBy"), new DateTimeOffset(row.Timestamp("createdAt"), TimeSpan.Zero),
                Operation.NutritionAppointmentManage)));
        }

        events = reader.Rows(AppointmentEvent).ToList();
        lastEvents = last;
        foreach (var row in events.Where(r => !appointments.ContainsKey(r.Id<AppointmentId>("appointmentId"))))
        {
            throw row.Violation("appointmentId", "reference.missing");
        }

        foreach (var group in events.GroupBy(r => r.Id<AppointmentId>("appointmentId")))
        {
            string? previous = null;
            var expected = 1;
            foreach (var row in group.OrderBy(r => r.Number32("sequence")))
            {
                var sequence = row.Number32("sequence");
                var previousSequence = row.NullableNumber("previousSequence");
                if (sequence != expected || previousSequence != (expected == 1 ? null : expected - 1))
                {
                    throw row.Violation("sequence", "reception.appointment_sequence_broken");
                }

                var from = row.NullableText("fromStatus");
                var to = row.Text("toStatus");
                if (from != previous || !AppointmentCodes.Transitions.Contains((row.Text("cause"), from, to)))
                {
                    throw row.Violation("toStatus", "reception.appointment_transition_not_allowed");
                }

                if (!departments.Contains(row.Id<DepartmentId>("departmentId")))
                {
                    throw row.Violation("departmentId", "reference.missing");
                }

                // 来院・受診済みの出来事の受付は、書き出しの中の、その予約から作った受付（同じ患者。5.3節。DB の外部キー
                // (tenant_id, encounter_id, appointment_id) → 受付でも止まる）。
                if (row.NullableUuid("encounterId") is { } encounterId
                    && (!encounters.TryGetValue(new EncounterId(encounterId), out var encounter) || encounter.Patient != appointments[group.Key].Patient
                        || encounter.Appointment != group.Key))
                {
                    throw row.Violation("encounterId", "reference.missing");
                }

                var at = new DateTimeOffset(row.Timestamp("changedAt"), TimeSpan.Zero);
                staffUses.Add((row, "changedBy", new PortableStaffUse(row.Id<StaffId>("changedBy"), at, null)));
                if (row.NullableId<StaffId>("attendingPhysician") is { } physician)
                {
                    // 担当医は、その出来事の時点で医師の職種の職員（作成・変更で IStaffDirectory.IsActivePhysicianAsync が確かめた）。
                    staffUses.Add((row, "attendingPhysician", new PortableStaffUse(physician, at, Operation.PhysicianRecordWrite)));
                }

                previous = to;
                expected++;
                last[group.Key] = (sequence, to, row.Date("serviceDate"), row.Timestamp("changedAt"), row.NullableUuid("encounterId"));
            }
        }

        if (appointments.Keys.FirstOrDefault(a => !last.ContainsKey(a)) is var withoutHistory && withoutHistory != default)
        {
            throw appointments[withoutHistory].Row.Violation("id", "reception.appointment_history_missing");
        }

        return appointments;
    }

    /// <summary>
    /// 受付の設定の変更の記録（10節。billing_link.setting_change の取り込みと同じ形）。キーは定義のあるものだけ、値（と1つ前の値）は PUT の口と同じ検証
    /// （<see cref="StatusLabelRules.TryParseStored"/>）に通る（null は既定に戻した記録）。revision はキーごとに1から欠けずに続き、oldValue は1つ前の value、
    /// 変えた利用者の職員はその時点で settings.update を持つ。入れる順（キー・revision の順）で返す。
    /// </summary>
    private async Task<List<PortableRow>> ValidateSettingsAsync(
        IPortableReader reader, List<(PortableRow Row, string Field, PortableStaffUse Use)> staffUses, CancellationToken cancellationToken)
    {
        var rows = reader.Rows(SettingChange);
        foreach (var row in rows)
        {
            if (row.Text("key") != StatusLabelRules.Key)
            {
                throw row.Violation("key", "value.unknown_setting_key");
            }

            foreach (var field in new[] { "value", "oldValue" })
            {
                if (row.NullableText(field) is { } stored && !StatusLabelRules.TryParseStored(stored, out _))
                {
                    throw row.Violation(field, "value.invalid");
                }
            }
        }

        var ordered = new List<PortableRow>();
        foreach (var group in rows.GroupBy(r => r.Text("key")).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            string? previous = null;
            var expected = 1L;
            foreach (var row in group.OrderBy(r => r.Number("revision")))
            {
                if (row.Number("revision") != expected++)
                {
                    throw row.Violation("revision", "reception.setting_revision_broken");
                }

                // 1つ前の値と同じ中身か（jsonb の書き出しの文字の形に頼らず、読んだ中身で比べる）。
                if (!SameStoredValue(row.NullableText("oldValue"), previous))
                {
                    throw row.Violation("oldValue", "reception.setting_revision_broken");
                }

                previous = row.NullableText("value");
                ordered.Add(row);
            }
        }

        var staffOf = await staffCheck.StaffOfUsersAsync(rows.Select(r => r.Id<UserId>("changedBy")).ToList(), cancellationToken);
        foreach (var row in rows)
        {
            if (!staffOf.TryGetValue(row.Id<UserId>("changedBy"), out var staff))
            {
                throw row.Violation("changedBy", "reference.missing");
            }

            staffUses.Add((row, "changedBy", new PortableStaffUse(staff, new DateTimeOffset(row.Timestamp("changedAt"), TimeSpan.Zero), Operation.SettingsUpdate)));
        }

        return ordered;
    }

    private static bool SameStoredValue(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(a), System.Text.Json.Nodes.JsonNode.Parse(b));
    }

    /// <summary>診療科の版番号。版39以下の診療科は版1（変更の記録がない）。</summary>
    private static int DepartmentRevisionOf(PortableRow row, int formatVersion) =>
        formatVersion >= DepartmentChangeSinceVersion ? row.Number32("revision") : 1;

    /// <summary>
    /// 診療科の変更の記録（#1635）：書き出しの中の診療科を指し、版の番号は診療科ごとに重ならず今の版以下。最後の記録は今の版で、今の内容と同じ。
    /// 記録がない診療科は版1。版1の記録（作成）は created、ほかは updated。番号の抜けは拒まない（開発用データの診療科は、作成の記録を持たない）。
    /// </summary>
    private static void ValidateDepartmentHistory(
        IPortableReader reader, int formatVersion, HashSet<DepartmentId> departments, List<(PortableRow Row, string Field, PortableStaffUse Use)> staffUses)
    {
        var changes = reader.Rows(DepartmentChange).ToList();
        if (changes.FirstOrDefault(c => !departments.Contains(c.Id<DepartmentId>("departmentId"))) is { } orphan)
        {
            throw orphan.Violation("departmentId", "reference.missing");
        }

        var byDepartment = changes.ToLookup(c => c.Id<DepartmentId>("departmentId"));
        var seen = new HashSet<(DepartmentId, int)>();
        foreach (var department in reader.Rows(Department))
        {
            var id = department.Id<DepartmentId>("id");
            var revision = DepartmentRevisionOf(department, formatVersion);
            var history = byDepartment[id].OrderBy(c => c.Number32("revision")).ToList();
            if (revision < 1 || (history.Count == 0 && revision != 1))
            {
                throw department.Violation("revision", DepartmentHistoryRule);
            }

            foreach (var change in history)
            {
                var number = change.Number32("revision");
                if (number < 1 || number > revision || !seen.Add((id, number)) || (change.Text("kind") == "created") != (number == 1)
                    || change.Text("kind") is not ("created" or "updated"))
                {
                    throw change.Violation("revision", DepartmentHistoryRule);
                }

                var at = new DateTimeOffset(change.Timestamp("changedAt"), TimeSpan.Zero);
                staffUses.Add((change, "changedBy", new PortableStaffUse(change.Id<StaffId>("changedBy"), at, Operation.SettingsUpdate)));
            }

            if (history.Count > 0)
            {
                var latest = history[^1];
                if (latest.Number32("revision") != revision || latest.Text("name") != department.Text("name")
                    || latest.Number32("displayOrder") != department.Number32("displayOrder") || latest.Bool("active") != department.Bool("active"))
                {
                    throw latest.Violation("revision", DepartmentHistoryRule);
                }
            }
        }
    }

    private Task Exec(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        PortableSql.ExecuteAsync(unitOfWork, tenantContext, sql, cancellationToken, parameters);
}
