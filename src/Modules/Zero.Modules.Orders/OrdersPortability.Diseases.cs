using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>
/// 病名の版の事実（tenant-export.md 16.3・16.5 の (C)、#554）。値は送る明細を作る道（<see cref="IEncounterDiseasesForBilling.ListAsync"/> の結果から
/// 会計連携が明細を作る道）と同じ決め方：傷病名コード・修飾語コードは版の中身が指すマスタの行の値（今の版で引き直さない）、未コード化の名前は中身の名前。
/// <see cref="ToString"/> は版の ID だけを出す（病名はログに出さない。diseases.md 8節）。
/// </summary>
/// <param name="Encounter">その版を確定した受付（disease_version.encounter_id）。</param>
/// <param name="ClaimCode">傷病名コード。未コード化は <see cref="DiseaseClaimCode.Uncoded"/>。</param>
/// <param name="UncodedName">未コード化のときだけ中身の名前。コード化は null。</param>
/// <param name="ModifierClaimCodes">修飾語コード（並びの番号の順）。</param>
public sealed record PortableDiseaseVersionFacts(
    DiseaseVersionId Version,
    DiseaseId Disease,
    PatientId Patient,
    EncounterId Encounter,
    DiseaseClaimCode ClaimCode,
    string? UncodedName,
    IReadOnlyList<DiseaseModifierClaimCode> ModifierClaimCodes,
    DateOnly StartedOn,
    bool Suspected,
    bool Primary,
    DiseaseOutcomeOn Outcome)
{
    public override string ToString() => Version.ToString();
}

/// <summary>
/// 取り込みの中で、他のモジュール（会計連携）の行が指す病名の版を確かめる公開の口（tenant-export.md 16.2・16.3）。Orders の取り込みの後に呼ぶ。
/// 作業の単位のトランザクションの中で、アプリの接続（行単位のセキュリティの内側）で、いまの医療機関の中だけを引く。
/// </summary>
public interface IPortableDiseaseCheck
{
    /// <summary>
    /// いまの医療機関の病名の版の事実。見えない版（存在しない・別の医療機関の版）は結果に含めない（「見えない」と「実在しない」を区別せず、
    /// 別の医療機関の版があることを漏らさない）。
    /// </summary>
    Task<IReadOnlyDictionary<DiseaseVersionId, PortableDiseaseVersionFacts>> GetVersionsAsync(
        IReadOnlyCollection<DiseaseVersionId> versions, CancellationToken cancellationToken);
}

internal sealed class PortableDiseaseCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortableDiseaseCheck
{
    public async Task<IReadOnlyDictionary<DiseaseVersionId, PortableDiseaseVersionFacts>> GetVersionsAsync(
        IReadOnlyCollection<DiseaseVersionId> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var ids = versions.Select(v => v.Value).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<DiseaseVersionId, PortableDiseaseVersionFacts>();
        }

        // 版の ID だけで引かず、いまの医療機関（@tenant）の中だけを引く。行単位のセキュリティも別の医療機関の行を見せない（二重の守り。処方の口と同じ）。
        var rows = new List<(Guid Version, Guid Disease, Guid Patient, Guid Encounter, Guid Content, DiseaseContentRow Row)>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT v.id, v.disease_id, v.patient_id, v.encounter_id, c.id, c.disease_release_id, c.disease_code, c.disease_name, c.started_on, c.suspected,
                   c.is_primary, c.outcome, c.outcome_on
            FROM orders.disease_version v
            JOIN orders.disease_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            WHERE v.tenant_id = @tenant AND v.id = ANY (@ids)
            """))
        {
            command.Parameters.AddWithValue("ids", ids);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetGuid(4), new DiseaseContentRow(
                    reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetString(7), [],
                    reader.GetFieldValue<DateOnly>(8), reader.GetBoolean(9), reader.GetBoolean(10), reader.GetString(11),
                    reader.IsDBNull(12) ? null : reader.GetFieldValue<DateOnly>(12))));
            }
        }

        var modifiers = new List<(Guid Content, DiseaseModifierRef Ref)>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT content_id, modifier_release_id, modifier_code FROM orders.disease_content_modifier
            WHERE tenant_id = @tenant AND content_id = ANY (@contents) ORDER BY content_id, seq
            """))
        {
            command.Parameters.AddWithValue("contents", rows.Select(r => r.Content).Distinct().ToArray());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                modifiers.Add((reader.GetGuid(0), new DiseaseModifierRef(reader.GetGuid(1), reader.GetString(2))));
            }
        }

        var contents = rows.Select(r => r with { Row = r.Row with { Modifiers = modifiers.Where(m => m.Content == r.Content).Select(m => m.Ref).ToList() } }).ToList();
        var index = await MasterIndexAsync(contents.Select(c => c.Row).ToList(), cancellationToken);
        var result = new Dictionary<DiseaseVersionId, PortableDiseaseVersionFacts>();
        foreach (var c in contents)
        {
            // 値の決め方は、公開の読み（DiseaseStore.ListAsync）と同じ DiseaseMasterIndex.View に置く（2つの道で決め方がずれないように。16.3）。
            var (name, list) = index.View(c.Row);
            var version = DiseaseVersionId.From(c.Version);
            result[version] = new PortableDiseaseVersionFacts(version, DiseaseId.From(c.Disease), PatientId.From(c.Patient), EncounterId.From(c.Encounter),
                name.ClaimCodeOrUncoded, name is UncodedDiseaseName uncoded ? uncoded.Name : null, [.. list.Select(m => m.ClaimCode)], c.Row.StartedOn,
                c.Row.Suspected, c.Row.Primary, DiseaseCodes.OutcomeOf(c.Row.Outcome, c.Row.OutcomeOn));
        }

        return result;
    }

    /// <summary>中身が指すマスタの行を、いまの医療機関の中だけから読む。</summary>
    private async Task<DiseaseMasterIndex> MasterIndexAsync(IReadOnlyList<DiseaseContentRow> contents, CancellationToken cancellationToken)
    {
        var diseases = new List<DiseaseMasterRow>();
        var coded = contents.Where(c => c.Coded).ToList();
        if (coded.Count > 0)
        {
            await using var command = PortableSql.Command(unitOfWork, tenantContext, """
                SELECT release_id, code, name, name_kana, claim_code, available FROM orders.disease_master
                WHERE tenant_id = @tenant AND release_id = ANY (@releases) AND code = ANY (@codes)
                """);
            command.Parameters.AddWithValue("releases", coded.Select(c => c.ReleaseId!.Value).Distinct().ToArray());
            command.Parameters.AddWithValue("codes", coded.Select(c => c.Code!).Distinct().ToArray());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                diseases.Add(new DiseaseMasterRow(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetBoolean(5)));
            }
        }

        var modifiers = new List<ModifierMasterRow>();
        var refs = contents.SelectMany(c => c.Modifiers).ToList();
        if (refs.Count > 0)
        {
            await using var command = PortableSql.Command(unitOfWork, tenantContext, """
                SELECT release_id, code, name, name_kana, position, claim_code, available FROM orders.disease_modifier_master
                WHERE tenant_id = @tenant AND release_id = ANY (@releases) AND code = ANY (@codes)
                """);
            command.Parameters.AddWithValue("releases", refs.Select(m => m.ReleaseId).Distinct().ToArray());
            command.Parameters.AddWithValue("codes", refs.Select(m => m.Code).Distinct().ToArray());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                modifiers.Add(new ModifierMasterRow(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    reader.GetString(5), reader.GetBoolean(6)));
            }
        }

        return new DiseaseMasterIndex(diseases, modifiers);
    }
}

/// <summary>
/// 病名（tenant-export.md 16節、#554）。病名の4つの表を書き出し、マスタの行は書き出さずに、中身・修飾語の版を出典と版の文字で書く（ADR-0039）。
/// 取り込みでは、16.5 の (M)(A)(V)(B) を 16.5 の確かめる順で確かめてから、病名 → 中身 → 修飾語 → 版 の順に入れる。
/// 拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（病名・患者・ID・出典・版の文字）は出さない。
/// </summary>
internal sealed partial class OrdersPortableSection
{
    private const int DiseaseSince = OrdersPortability.DiseaseSinceFormatVersion;

    /// <summary>未コード化の病名の長さの上限（DiseaseInput と DB の CHECK と同じ）。</summary>
    private const int MaxDiseaseNameLength = DiseaseInput.MaxNameLength;

    /// <summary>訂正の理由の長さの上限（DiseasesEndpoints と DB の CHECK と同じ）。</summary>
    private const int MaxCorrectionReasonLength = 500;

    internal const string DiseaseChainBrokenRule = "orders.disease_chain_broken";
    internal const string DiseaseContentMismatchRule = "orders.disease_content_mismatch";
    internal const string DiseaseOnCancelledEncounterRule = "orders.disease_on_cancelled_encounter";
    internal const string DiseaseFirstVersionMismatchRule = "orders.disease_first_version_mismatch";
    internal const string DiseaseWriterMismatchRule = "orders.disease_writer_mismatch";
    internal const string DiseaseChangeKindMismatchRule = "orders.disease_change_kind_mismatch";
    internal const string DiseaseNameMismatchRule = "orders.disease_name_mismatch";
    internal const string DiseaseModifierCountMismatchRule = "orders.disease_modifier_count_mismatch";
    internal const string DiseaseEntryUnavailableRule = "orders.disease_entry_unavailable";
    internal const string TimeOutOfOrderRule = "orders.time_out_of_order";
    internal const string DiseaseCancellationMismatchRule = "orders.disease_cancellation_mismatch";
    internal const string DiseaseCancellationNotLatestRule = "orders.disease_cancellation_not_latest";

    private const int DiseaseCancellationSince = OrdersPortability.DiseaseCancellationSinceFormatVersion;

    /// <summary>取消の区分（DB の CHECK と同じ）。</summary>
    private static readonly string[] DiseaseCancelCauses = ["mixup", "other"];

    /// <summary>空白とみなす文字（全角の空白を含む。DB の CHECK の btrim と同じ集まり）。</summary>
    private static readonly char[] CancelReasonBlank = [' ', '\t', '\n', '\r', '\f', '\v', '　'];

    private static readonly string[] ChangeKinds = ["added", "outcome", "updated", "corrected"];

    internal static readonly PortableItemType Disease = new("orders.disease", "orders/disease.ndjson",
        ["id", "patientId", "createdEncounterId", "createdBy", "createdAt", "createRequestId"], SinceFormatVersion: DiseaseSince);

    internal static readonly PortableItemType DiseaseContent = new("orders.disease_content", "orders/disease_content.ndjson",
    [
        "id", "diseaseId", "patientId", "diseaseMasterSource", "diseaseMasterVersion", "diseaseCode", "diseaseName", "startedOn", "suspected", "isPrimary", "outcome",
        "outcomeOn", "modifierCount", "createdAt", "createdBy",
    ], SinceFormatVersion: DiseaseSince);

    internal static readonly PortableItemType DiseaseContentModifier = new("orders.disease_content_modifier", "orders/disease_content_modifier.ndjson",
        ["contentId", "seq", "modifierMasterSource", "modifierMasterVersion", "modifierCode"], SinceFormatVersion: DiseaseSince);

    internal static readonly PortableItemType DiseaseVersion = new("orders.disease_version", "orders/disease_version.ndjson",
    [
        "id", "diseaseId", "patientId", "versionNumber", "supersedesVersionId", "changeKind", "correctionReason", "contentId", "encounterId", "finalizedBy",
        "finalizedAt", "finalizeRequestId", "patientDemographicsVersion",
    ], SinceFormatVersion: DiseaseSince);

    /// <summary>病名の取消（diseases.md 15.9。#470）。病名ごとに1行。</summary>
    internal static readonly PortableItemType DiseaseCancellationItem = new("orders.disease_cancellation", "orders/disease_cancellation.ndjson",
    [
        "diseaseId", "patientId", "cancelledVersionId", "cancelledVersionNumber", "encounterId", "cause", "reason", "cancelledBy", "cancelledAt", "cancelRequestId",
    ], SinceFormatVersion: DiseaseCancellationSince);

    // ---- 書き出し（16.4） ----

    private async Task ExportDiseasesAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, Disease, """
            SELECT id, patient_id, created_encounter_id, created_by, created_at, create_request_id
            FROM orders.disease WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        // 病名の版は、版の ID ではなく出典と版の文字で書く（未コード化は3つとも null）。disease_release_kind は常に 'disease' なので書かない。
        await Write(writer, DiseaseContent, """
            SELECT c.id, c.disease_id, c.patient_id, r.source, r.version, c.disease_code, c.disease_name, c.started_on, c.suspected, c.is_primary, c.outcome,
                   c.outcome_on, c.modifier_count, c.created_at, c.created_by
            FROM orders.disease_content c
            LEFT JOIN orders.master_release r ON r.tenant_id = c.tenant_id AND r.id = c.disease_release_id
            WHERE c.tenant_id = @tenant ORDER BY c.id
            """, cancellationToken);
        await Write(writer, DiseaseContentModifier, """
            SELECT m.content_id, m.seq, r.source, r.version, m.modifier_code
            FROM orders.disease_content_modifier m
            JOIN orders.master_release r ON r.tenant_id = m.tenant_id AND r.id = m.modifier_release_id
            WHERE m.tenant_id = @tenant ORDER BY m.content_id, m.seq
            """, cancellationToken);
        // supersedes_version_number は置き換える版の番号の写しなので書かない（取り込みで置き換える版の行から入れる）。
        await Write(writer, DiseaseVersion, """
            SELECT id, disease_id, patient_id, version_number, supersedes_version_id, change_kind, correction_reason, content_id, encounter_id, finalized_by,
                   finalized_at, finalize_request_id, patient_demographics_version
            FROM orders.disease_version WHERE tenant_id = @tenant ORDER BY disease_id, version_number
            """, cancellationToken);
        await Write(writer, DiseaseCancellationItem, """
            SELECT disease_id, patient_id, cancelled_version_id, cancelled_version_number, encounter_id, cause, reason, cancelled_by, cancelled_at, cancel_request_id
            FROM orders.disease_cancellation WHERE tenant_id = @tenant ORDER BY disease_id
            """, cancellationToken);
    }

    // ---- 何かを書く前の確かめ：マスタの参照（16.5 の (M)） ----

    private static void ValidateDiseaseReferences(IPortableReader reader, HashSet<(string Kind, string Source, string Version)> known)
    {
        // 中身の病名の版は「全部 null か全部ある」（片方だけの null は取り込みで value.invalid にする）。両方あるときだけ、参照の中にあるかを見る。
        foreach (var row in reader.Rows(DiseaseContent))
        {
            if (row.NullableText("diseaseMasterSource") is { } source && row.NullableText("diseaseMasterVersion") is { } version
                && !known.Contains(("disease", source, version)))
            {
                throw row.Violation("diseaseMasterVersion", "reference.missing");
            }
        }

        foreach (var row in reader.Rows(DiseaseContentModifier))
        {
            if (!known.Contains(("disease", row.Text("modifierMasterSource"), row.Text("modifierMasterVersion"))))
            {
                throw row.Violation("modifierMasterVersion", "reference.missing");
            }
        }
    }

    // ---- 取り込み（16.5・16.7） ----

    private sealed record DzIn(PortableRow Row, DiseaseId Id, PatientId Patient, EncounterId Encounter, StaffId CreatedBy, DateTime CreatedAt, Guid RequestId);

    /// <summary>中身の行。<see cref="NameKey"/> は変わり方の比べ方（コード化は (出典, 版, 符号)、未コード化は名前。16.5 の (B)）。</summary>
    private sealed record DzContentIn(
        PortableRow Row, Guid Id, DiseaseId Disease, string? Source, string? Version, Guid? Release, string? Code, string Name, DateOnly StartedOn,
        bool Suspected, bool Primary, string Outcome, DateOnly? OutcomeOn, short ModifierCount, DateTime CreatedAt, StaffId CreatedBy)
    {
        public string NameKey => Code is null ? $"u\u001f{Name}" : $"c\u001f{Source}\u001f{Version}\u001f{Code}";
    }

    private sealed record DzModifierIn(PortableRow Row, Guid Content, short Seq, string Source, string Version, Guid Release, string Code)
    {
        public string Key => $"{Source}\u001f{Version}\u001f{Code}";
    }

    private sealed record DzVersionIn(
        PortableRow Row, DiseaseVersionId Id, DiseaseId Disease, int Number, DiseaseVersionId? Supersedes, string ChangeKind, string? Reason, Guid Content,
        EncounterId Encounter, StaffId FinalizedBy, DateTime FinalizedAt, Guid RequestId, int Demographics);

    private sealed record DzCancellationIn(
        PortableRow Row, DiseaseId Disease, PatientId Patient, DiseaseVersionId Version, int VersionNumber, EncounterId Encounter, string Cause, string Reason,
        StaffId CancelledBy, DateTime CancelledAt, Guid RequestId);

    private async Task ImportDiseasesAsync(
        IPortableReader reader, Dictionary<(string Kind, string Source, string Version), Guid> releases, CancellationToken cancellationToken)
    {
        // 古い版（版7・8）の書き出しには病名がない（0件として読む）。病名を持っていた医療機関でも黙って欠けないよう、いつも知らせる（16.6）。
        if (FormatVersionOf(reader) < DiseaseSince)
        {
            _notices.Add(new PortableNotice(Disease.Name, null, OrdersPortability.DiseaseNotInExportRule));
            return;
        }

        // ---- 行を型に読む（形の誤り・値の検査・ファイルの中の病名と患者の組） ----
        var diseases = new Dictionary<DiseaseId, DzIn>();
        var diseaseList = new List<DzIn>();
        foreach (var row in reader.Rows(Disease))
        {
            var disease = new DzIn(row, row.Id<DiseaseId>("id"), row.Id<PatientId>("patientId"), row.Id<EncounterId>("createdEncounterId"),
                row.Id<StaffId>("createdBy"), row.Timestamp("createdAt"), row.Uuid("createRequestId"));
            if (!diseases.TryAdd(disease.Id, disease))
            {
                throw row.Violation("id", "value.duplicate");
            }

            diseaseList.Add(disease);
        }

        DzIn DiseaseOf(PortableRow row)
        {
            var id = row.Id<DiseaseId>("diseaseId");
            var disease = diseases.TryGetValue(id, out var found) ? found : throw row.Violation("diseaseId", "reference.missing");
            // 子の行の患者は病名の患者（DB の複合の外部キーも守る。行の番号つきで先に確かめる）。
            return row.Id<PatientId>("patientId") == disease.Patient ? disease : throw row.Violation("patientId", "reference.patient_mismatch");
        }

        var contents = new Dictionary<Guid, DzContentIn>();
        var contentList = new List<DzContentIn>();
        foreach (var row in reader.Rows(DiseaseContent))
        {
            var disease = DiseaseOf(row);
            var content = ReadContent(row, disease.Id, releases);
            if (!contents.TryAdd(content.Id, content))
            {
                throw row.Violation("id", "value.duplicate");
            }

            contentList.Add(content);
        }

        var modifiers = new List<DzModifierIn>();
        foreach (var row in reader.Rows(DiseaseContentModifier))
        {
            var contentId = row.Uuid("contentId");
            if (!contents.ContainsKey(contentId))
            {
                throw row.Violation("contentId", "reference.missing");
            }

            var seq = row.Number16("seq");
            if (seq is < 1 or > DiseaseState.MaxModifiers)
            {
                throw row.Violation("seq", "value.out_of_range");
            }

            if (modifiers.Any(m => m.Content == contentId && m.Seq == seq))
            {
                throw row.Violation("seq", "value.duplicate");
            }

            var source = row.Text("modifierMasterSource");
            var version = row.Text("modifierMasterVersion");
            var release = releases.TryGetValue(("disease", source, version), out var r) ? r : throw row.Violation("modifierMasterVersion", "reference.missing");
            modifiers.Add(new DzModifierIn(row, contentId, seq, source, version, release, row.Text("modifierCode")));
        }

        var versions = new Dictionary<DiseaseVersionId, DzVersionIn>();
        var versionList = new List<DzVersionIn>();
        foreach (var row in reader.Rows(DiseaseVersion))
        {
            var disease = DiseaseOf(row);
            var number = row.Number32("versionNumber");
            if (number < 1)
            {
                throw row.Violation("versionNumber", "value.out_of_range");
            }

            var kind = row.Text("changeKind");
            if (!ChangeKinds.Contains(kind, StringComparer.Ordinal))
            {
                throw row.Violation("changeKind", "value.invalid");
            }

            // 訂正の理由は訂正のときだけで、前後の空白を除いた1〜500文字（API と DB の CHECK と同じ。API は前後の空白を除いて保存する）。
            var reason = row.NullableText("correctionReason");
            if ((kind == "corrected") != (reason is not null)
                || (reason is not null && (reason.Length == 0 || reason.Length > MaxCorrectionReasonLength || reason != reason.Trim())))
            {
                throw row.Violation("correctionReason", "value.invalid");
            }

            var version = new DzVersionIn(row, row.Id<DiseaseVersionId>("id"), disease.Id, number, row.NullableId<DiseaseVersionId>("supersedesVersionId"), kind, reason,
                row.Uuid("contentId"), row.Id<EncounterId>("encounterId"), row.Id<StaffId>("finalizedBy"), row.Timestamp("finalizedAt"), row.Uuid("finalizeRequestId"),
                row.Number32("patientDemographicsVersion"));
            if (!versions.TryAdd(version.Id, version))
            {
                throw row.Violation("id", "value.duplicate");
            }

            versionList.Add(version);
        }

        // 取消（15.9。形の版16より前の書き出しは0件として読む＝取消なしとして入れる）。
        var cancellationList = new List<DzCancellationIn>();
        foreach (var row in reader.Rows(DiseaseCancellationItem))
        {
            var cause = row.Text("cause");
            if (!DiseaseCancelCauses.Contains(cause, StringComparer.Ordinal))
            {
                throw row.Violation("cause", "value.invalid");
            }

            var reason = row.Text("reason");
            if (reason.Trim(CancelReasonBlank).Length == 0 || reason.Length > MaxCorrectionReasonLength)
            {
                throw row.Violation("reason", "value.invalid");
            }

            cancellationList.Add(new DzCancellationIn(row, row.Id<DiseaseId>("diseaseId"), row.Id<PatientId>("patientId"), row.Id<DiseaseVersionId>("cancelledVersionId"),
                row.Number32("cancelledVersionNumber"), row.Id<EncounterId>("encounterId"), cause, reason, row.Id<StaffId>("cancelledBy"), row.Timestamp("cancelledAt"),
                row.Uuid("cancelRequestId")));
        }

        if (diseaseList.Count == 0 && contentList.Count == 0 && versionList.Count == 0)
        {
            if (cancellationList.Count > 0)
            {
                throw cancellationList[0].Row.Violation("diseaseId", "reference.missing");
            }

            return;
        }

        // 取消の行がある病名（その版の受付が取消でも拒まない。15.9 の「今の確かめの直し」。取消の行そのものは下で確かめる）。
        var cancelledDiseases = cancellationList.Select(c => c.Disease).ToHashSet();

        // ---- 確かめに使う事実をまとめて引く（受付・基本情報の版・職員・取り込み先に 4b で読み込んだマスタの行） ----
        var encounters = await encounterCheck.GetAsync(
            diseaseList.Select(d => d.Encounter).Concat(versionList.Select(v => v.Encounter)).Concat(cancellationList.Select(c => c.Encounter)).Distinct().ToList(),
            cancellationToken);
        var demographics = await patientCheck.CheckDemographicsAsync(versionList
            .Select(v => (diseases[v.Disease].Patient, v.Demographics, new DateTimeOffset(v.FinalizedAt, TimeSpan.Zero))).ToList(), cancellationToken);
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        void Staff(PortableRow row, string field, StaffId staff, DateTime at) =>
            staffUses.Add((row, field, new PortableStaffUse(staff, new DateTimeOffset(at, TimeSpan.Zero), Operation.OrderConfirm)));
        foreach (var d in diseaseList)
        {
            Staff(d.Row, "createdBy", d.CreatedBy, d.CreatedAt);
        }

        foreach (var c in contentList)
        {
            Staff(c.Row, "createdBy", c.CreatedBy, c.CreatedAt);
        }

        foreach (var v in versionList)
        {
            Staff(v.Row, "finalizedBy", v.FinalizedBy, v.FinalizedAt);
        }

        var diseaseStaffUses = staffUses.Count;
        foreach (var c in cancellationList)
        {
            Staff(c.Row, "cancelledBy", c.CancelledBy, c.CancelledAt);
        }

        var staffResults = await staffCheck.CheckRowsAsync(staffUses, PortableStaffChecks.RoleNotHeld, cancellationToken);
        var staffOf = new Dictionary<(PortableRow Row, string Field), PortableStaffCheckResult>();
        for (var i = 0; i < staffUses.Count; i++)
        {
            staffOf[(staffUses[i].Row, staffUses[i].Field)] = staffResults[i];
        }

        var (diseaseMasters, modifierMasters) = await DiseaseMasterRowsAsync(cancellationToken);

        // ---- (A) モジュールをまたぐ参照の実在と組み合わせ：ファイルの順（病名 → 中身 → 修飾語 → 版）に、各ファイルの行の順で（16.5 の確かめる順の2） ----
        void StaffExists(PortableRow row, string field)
        {
            if (staffOf[(row, field)] == PortableStaffCheckResult.Missing)
            {
                throw row.Violation(field, "reference.missing");
            }
        }

        void EncounterOf(PortableRow row, string field, EncounterId encounter, PatientId patient)
        {
            if (!encounters.TryGetValue(encounter, out var facts))
            {
                throw row.Violation(field, "reference.missing");
            }

            if (facts.Patient != patient)
            {
                throw row.Violation(field, "reference.patient_mismatch");
            }
        }

        foreach (var d in diseaseList)
        {
            EncounterOf(d.Row, "createdEncounterId", d.Encounter, d.Patient);
            StaffExists(d.Row, "createdBy");
        }

        foreach (var c in contentList)
        {
            if (c.Release is { } release && !diseaseMasters.ContainsKey((release, c.Code!)))
            {
                throw c.Row.Violation("diseaseCode", "reference.missing");
            }

            StaffExists(c.Row, "createdBy");
        }

        foreach (var m in modifiers.Where(m => !modifierMasters.ContainsKey((m.Release, m.Code))))
        {
            throw m.Row.Violation("modifierCode", "reference.missing");
        }

        for (var i = 0; i < versionList.Count; i++)
        {
            var v = versionList[i];
            EncounterOf(v.Row, "encounterId", v.Encounter, diseases[v.Disease].Patient);
            if (demographics[i] != PortableDemographicsCheckResult.Ok)
            {
                throw v.Row.Violation("patientDemographicsVersion",
                    demographics[i] == PortableDemographicsCheckResult.Missing ? "reference.missing" : "orders.demographics_after_finalized");
            }

            StaffExists(v.Row, "finalizedBy");
        }

        // ---- (B) 時点の職種（order.confirm。医師だけ）：同じ順で（確かめる順の3） ----
        foreach (var (row, field, _) in staffUses.Take(diseaseStaffUses).Where(u => staffOf[(u.Row, u.Field)] != PortableStaffCheckResult.Ok))
        {
            throw row.Violation(field, "role.not_held_at_time");
        }

        // ---- (V) 版の連なりと中身、(B) のほかの行（確かめる順の4） ----
        foreach (var d in diseaseList.Where(d => encounters[d.Encounter].Cancelled && !cancelledDiseases.Contains(d.Id)))
        {
            throw d.Row.Violation("createdEncounterId", DiseaseOnCancelledEncounterRule);
        }

        var modifiersOf = modifiers.GroupBy(m => m.Content).ToDictionary(g => g.Key, g => g.OrderBy(m => m.Seq).ToList());
        List<DzModifierIn> ModifiersOf(Guid content) => modifiersOf.TryGetValue(content, out var list) ? list : [];
        foreach (var c in contentList)
        {
            // コード化の病名の名前は、選んだときのマスタの名前の写し（版の行は書き換えられないので、同じ版の病名の名前と同じ）。
            if (c.Release is { } release && diseaseMasters[(release, c.Code!)].Name != c.Name)
            {
                throw c.Row.Violation("diseaseName", DiseaseNameMismatchRule);
            }

            // 修飾語の並びの番号は1から欠けずに続き、行の数は modifierCount と同じ（DB の CHECK は他の行を数えられない）。
            var list = ModifiersOf(c.Id);
            if (list.Count != c.ModifierCount || list.Select((m, i) => m.Seq != i + 1).Any(x => x))
            {
                throw c.Row.Violation("modifierCount", DiseaseModifierCountMismatchRule);
            }

            // 中身が指す病名の行は使える（前の版から持ち越した行も、最初に選んだときに使えた行。版の行は書き換えられないので時刻によらない不変条件）。
            if (c.Release is { } r && !diseaseMasters[(r, c.Code!)].Available)
            {
                throw c.Row.Violation("diseaseCode", DiseaseEntryUnavailableRule);
            }

            // 中身は病名の後に作る（通常の書き込みは同じトランザクションの now()。中身の時刻だけを前にずらして時点の職種を職種を持つ前で判定させない）。
            if (c.CreatedAt < diseases[c.Disease].CreatedAt)
            {
                throw c.Row.Violation("createdAt", TimeOutOfOrderRule);
            }
        }

        foreach (var m in modifiers.Where(m => !modifierMasters[(m.Release, m.Code)]))
        {
            throw m.Row.Violation("modifierCode", DiseaseEntryUnavailableRule);
        }

        var superseded = new HashSet<DiseaseVersionId>();
        var pointed = new HashSet<Guid>();
        foreach (var v in versionList)
        {
            var disease = diseases[v.Disease];

            // 連なり：実在 → 同じ病名 → 枝分かれ → 番号。
            DzVersionIn? previous = null;
            if (v.Supersedes is { } s)
            {
                previous = versions.TryGetValue(s, out var p) ? p : throw v.Row.Violation("supersedesVersionId", "reference.missing");
                if (previous.Disease != v.Disease)
                {
                    throw v.Row.Violation("supersedesVersionId", DiseaseChainBrokenRule);
                }

                if (!superseded.Add(s))
                {
                    throw v.Row.Violation("supersedesVersionId", DiseaseChainBrokenRule);
                }
            }

            if (v.Number != (previous is null ? 1 : previous.Number + 1))
            {
                throw v.Row.Violation("versionNumber", DiseaseChainBrokenRule);
            }

            // 中身：書き出しの中の、同じ病名の中身で、ほかの版から指されていない。
            if (!contents.TryGetValue(v.Content, out var content))
            {
                throw v.Row.Violation("contentId", "reference.missing");
            }

            if (content.Disease != v.Disease || !pointed.Add(v.Content))
            {
                throw v.Row.Violation("contentId", DiseaseContentMismatchRule);
            }

            // 取り消した受付で病名を変えられない（取消は終わりの状態なので時計に頼らない）。ただし取消した病名の版は、受付の取消を止めないので確かめない
            // （REQ-406 の12。取消した病名の版しかない受付は取り消せる。15.9）。
            if (encounters[v.Encounter].Cancelled && !cancelledDiseases.Contains(v.Disease))
            {
                throw v.Row.Violation("encounterId", DiseaseOnCancelledEncounterRule);
            }

            // 版1は、病名を付けた操作で同じ受付・同じ職員・同じ要求IDで書く。
            if (v.Number == 1)
            {
                if (v.Encounter != disease.Encounter)
                {
                    throw v.Row.Violation("encounterId", DiseaseFirstVersionMismatchRule);
                }

                if (v.FinalizedBy != disease.CreatedBy)
                {
                    throw v.Row.Violation("finalizedBy", DiseaseFirstVersionMismatchRule);
                }

                if (v.RequestId != disease.RequestId)
                {
                    throw v.Row.Violation("finalizeRequestId", DiseaseFirstVersionMismatchRule);
                }
            }

            // 中身と版は同じ操作で同じ職員が書く。
            if (content.CreatedBy != v.FinalizedBy)
            {
                throw content.Row.Violation("createdBy", DiseaseWriterMismatchRule);
            }

            // 変わり方ごとに変えてよい項目（diseases.md 4.1。DiseasesEndpoints の確かめと同じ比べ方。病名・修飾語は (出典, 版, 符号) の文字の組で比べる）。
            var previousContent = previous is null ? null
                : contents.TryGetValue(previous.Content, out var pc) ? pc : throw previous.Row.Violation("contentId", "reference.missing");
            if (!ChangeKindAllowed(v, content, previousContent, ModifiersOf))
            {
                throw v.Row.Violation("changeKind", DiseaseChangeKindMismatchRule);
            }

            // 時刻の前後：版は病名・中身の後に、連なりの順に作る（どれも DB の時計の値。等しいことは求めない）。
            if (v.FinalizedAt < disease.CreatedAt || v.FinalizedAt < content.CreatedAt || (previous is not null && v.FinalizedAt < previous.FinalizedAt))
            {
                throw v.Row.Violation("finalizedAt", TimeOutOfOrderRule);
            }
        }

        // 版のない病名はない（通常の書き込みは、病名と版1を同じトランザクションで足す）。上の確かめで、版は版1から枝分かれせずに続いている。
        foreach (var d in diseaseList.Where(d => !versionList.Any(v => v.Disease == d.Id && v.Number == 1)))
        {
            throw d.Row.Violation("id", DiseaseChainBrokenRule);
        }

        // どの中身も、ちょうど1つの版から指される（下書きはない）。2つ目の版は上で拒んだ。
        foreach (var c in contentList.Where(c => !pointed.Contains(c.Id)))
        {
            throw c.Row.Violation("id", DiseaseContentMismatchRule);
        }

        // ---- 取消（15.9 の確かめる順）：病名の4つのファイルのすべての確かめの後に、(A) → (B) の時点の職種 → (V) → (B) の時刻 ----
        foreach (var c in cancellationList)
        {
            EncounterOf(c.Row, "encounterId", c.Encounter, c.Patient);
            StaffExists(c.Row, "cancelledBy");
        }

        foreach (var (row, field, _) in staffUses.Skip(diseaseStaffUses).Where(u => staffOf[(u.Row, u.Field)] != PortableStaffCheckResult.Ok))
        {
            throw row.Violation(field, "role.not_held_at_time");
        }

        var latestNumbers = versionList.GroupBy(v => v.Disease).ToDictionary(g => g.Key, g => g.Max(v => v.Number));
        var seenCancelled = new HashSet<DiseaseId>();
        var seenRequests = new HashSet<(StaffId, Guid)>();
        foreach (var c in cancellationList)
        {
            var disease = diseases.TryGetValue(c.Disease, out var found) ? found : throw c.Row.Violation("diseaseId", "reference.missing");
            if (disease.Patient != c.Patient)
            {
                throw c.Row.Violation("patientId", DiseaseCancellationMismatchRule);
            }

            var version = versions.TryGetValue(c.Version, out var v) ? v : throw c.Row.Violation("cancelledVersionId", "reference.missing");
            if (version.Disease != c.Disease || version.Number != c.VersionNumber)
            {
                throw c.Row.Violation("cancelledVersionId", DiseaseCancellationMismatchRule);
            }

            if (latestNumbers[c.Disease] != c.VersionNumber)
            {
                throw c.Row.Violation("cancelledVersionId", DiseaseCancellationNotLatestRule);
            }

            if (!seenCancelled.Add(c.Disease))
            {
                throw c.Row.Violation("diseaseId", "value.duplicate");
            }

            if (!seenRequests.Add((c.CancelledBy, c.RequestId)))
            {
                throw c.Row.Violation("cancelRequestId", "value.duplicate");
            }
        }

        foreach (var c in cancellationList.Where(c => c.CancelledAt < versions[c.Version].FinalizedAt))
        {
            throw c.Row.Violation("cancelledAt", TimeOutOfOrderRule);
        }

        // ---- 入れる（16.4）：病名 → 中身 → 修飾語 → 版（病名ごとに版の番号の順）。修飾語は、中身を版が指す前に入れる（封のトリガー） ----
        foreach (var d in diseaseList)
        {
            await Exec("""
                INSERT INTO orders.disease (id, tenant_id, patient_id, created_encounter_id, created_by, created_at, create_request_id)
                VALUES (@id, @tenant, @patient, @encounter, @by, @at, @request)
                """, cancellationToken, ("id", d.Id.Value), ("patient", d.Patient.Value), ("encounter", d.Encounter.Value), ("by", d.CreatedBy.Value),
                ("at", d.CreatedAt), ("request", d.RequestId));
        }

        foreach (var c in contentList)
        {
            await Exec("""
                INSERT INTO orders.disease_content (id, tenant_id, disease_id, patient_id, disease_release_id, disease_release_kind, disease_code, disease_name,
                    started_on, suspected, is_primary, outcome, outcome_on, modifier_count, created_at, created_by)
                VALUES (@id, @tenant, @disease, @patient, @release, 'disease', @code, @name, @started, @suspected, @primary, @outcome, @outcomeOn, @count, @at, @by)
                """, cancellationToken, ("id", c.Id), ("disease", c.Disease.Value), ("patient", diseases[c.Disease].Patient.Value), ("release", c.Release),
                ("code", c.Code), ("name", c.Name), ("started", c.StartedOn), ("suspected", c.Suspected), ("primary", c.Primary), ("outcome", c.Outcome),
                ("outcomeOn", c.OutcomeOn), ("count", c.ModifierCount), ("at", c.CreatedAt), ("by", c.CreatedBy.Value));
        }

        foreach (var m in modifiers)
        {
            await Exec("""
                INSERT INTO orders.disease_content_modifier (tenant_id, content_id, seq, modifier_release_id, modifier_release_kind, modifier_code)
                VALUES (@tenant, @content, @seq, @release, 'disease', @code)
                """, cancellationToken, ("content", m.Content), ("seq", m.Seq), ("release", m.Release), ("code", m.Code));
        }

        foreach (var v in versionList.OrderBy(v => v.Disease.Value).ThenBy(v => v.Number))
        {
            await Exec("""
                INSERT INTO orders.disease_version (id, tenant_id, disease_id, patient_id, version_number, supersedes_version_id, supersedes_version_number,
                    change_kind, correction_reason, content_id, encounter_id, finalized_by, finalized_at, finalize_request_id, patient_demographics_version)
                VALUES (@id, @tenant, @disease, @patient, @number, @supersedes, @supersedesNumber, @kind, @reason, @content, @encounter, @by, @at, @request,
                        @demographics)
                """, cancellationToken, ("id", v.Id.Value), ("disease", v.Disease.Value), ("patient", diseases[v.Disease].Patient.Value), ("number", v.Number),
                ("supersedes", v.Supersedes?.Value), ("supersedesNumber", v.Supersedes is null ? null : v.Number - 1), ("kind", v.ChangeKind),
                ("reason", v.Reason), ("content", v.Content), ("encounter", v.Encounter.Value), ("by", v.FinalizedBy.Value), ("at", v.FinalizedAt),
                ("request", v.RequestId), ("demographics", v.Demographics));
        }

        // 取消は版の後に入れる（15.9。DB のトリガーは取消の後の版を拒む）。
        foreach (var c in cancellationList)
        {
            await Exec("""
                INSERT INTO orders.disease_cancellation (tenant_id, disease_id, patient_id, cancelled_version_id, cancelled_version_number, encounter_id, cause, reason,
                    cancelled_by, cancelled_at, cancel_request_id)
                VALUES (@tenant, @disease, @patient, @version, @number, @encounter, @cause, @reason, @by, @at, @request)
                """, cancellationToken, ("disease", c.Disease.Value), ("patient", c.Patient.Value), ("version", c.Version.Value), ("number", c.VersionNumber),
                ("encounter", c.Encounter.Value), ("cause", c.Cause), ("reason", c.Reason), ("by", c.CancelledBy.Value), ("at", c.CancelledAt), ("request", c.RequestId));
        }
    }

    /// <summary>中身の行を型に読み、値を確かめる（16.4 の書き方。DB の CHECK に当たる値も、行の番号つきで先に拒む）。</summary>
    private static DzContentIn ReadContent(PortableRow row, DiseaseId disease, Dictionary<(string Kind, string Source, string Version), Guid> releases)
    {
        var source = row.NullableText("diseaseMasterSource");
        var version = row.NullableText("diseaseMasterVersion");
        var code = row.NullableText("diseaseCode");
        // 病名の版と符号は「全部 null（未コード化）か全部ある（コード化）」（ck_disease_content_coded と同じ）。
        if (source is null || version is null || code is null)
        {
            if (source is not null || version is not null || code is not null)
            {
                throw row.Violation(source is null ? "diseaseMasterSource" : version is null ? "diseaseMasterVersion" : "diseaseCode", "value.invalid");
            }
        }

        Guid? release = null;
        if (source is not null)
        {
            release = releases.TryGetValue(("disease", source, version!), out var r) ? r : throw row.Violation("diseaseMasterVersion", "reference.missing");
        }

        // 名前は1〜200文字。未コード化の名前は API の入力と同じ検査（前後の空白を除いた値・使えない文字なし）を通す（取り込み先の画面に細工した文字を出さない）。
        var name = row.Text("diseaseName");
        if (name.Length == 0 || name.Length > MaxDiseaseNameLength
            || (code is null && (name != name.Trim() || DiseaseInput.HasForbiddenCharacters(name))))
        {
            throw row.Violation("diseaseName", "value.invalid");
        }

        var outcome = row.Text("outcome");
        if (!DiseaseCodes.OutcomeCodes.Contains(outcome, StringComparer.Ordinal))
        {
            throw row.Violation("outcome", "value.invalid");
        }

        var startedOn = row.Date("startedOn");
        DateOnly? outcomeOn = row.IsNull("outcomeOn") ? null : row.Date("outcomeOn");
        if ((outcome == "none") != (outcomeOn is null) || (outcomeOn is { } on && on < startedOn))
        {
            throw row.Violation("outcomeOn", "value.invalid");
        }

        var count = row.Number16("modifierCount");
        if (count is < 0 or > DiseaseState.MaxModifiers)
        {
            throw row.Violation("modifierCount", "value.out_of_range");
        }

        return new DzContentIn(row, row.Uuid("id"), disease, source, version, release, code, name, startedOn, row.Bool("suspected"), row.Bool("isPrimary"), outcome,
            outcomeOn, count, row.Timestamp("createdAt"), row.Id<StaffId>("createdBy"));
    }

    /// <summary>
    /// 変わり方ごとに変えてよい項目（DiseasesEndpoints の「6. 変わり方ごとに変えてよい項目」と同じ）。版1は added だけ、版2以降は added でない。
    /// 前の版と同じ中身の版は作らない。outcome は転帰・転帰日だけ、updated は疑い・主病だけを変える（病名・修飾語はマスタの版まで同じ）。corrected は何でも。
    /// マスタの版だけが違う訂正（同じ病名を今の版で選び直す）は、(出典, 版, 符号) が違うので「変わった」になり、拒まない（HZ-310）。
    /// </summary>
    private static bool ChangeKindAllowed(DzVersionIn version, DzContentIn content, DzContentIn? previous, Func<Guid, List<DzModifierIn>> modifiersOf)
    {
        if (previous is null)
        {
            return version.ChangeKind == "added";
        }

        if (version.ChangeKind == "added")
        {
            return false;
        }

        var sameNameModifiersStart = content.NameKey == previous.NameKey
            && modifiersOf(content.Id).Select(m => m.Key).SequenceEqual(modifiersOf(previous.Id).Select(m => m.Key), StringComparer.Ordinal)
            && content.StartedOn == previous.StartedOn;
        var sameFlags = content.Suspected == previous.Suspected && content.Primary == previous.Primary;
        var sameOutcome = content.Outcome == previous.Outcome && content.OutcomeOn == previous.OutcomeOn;
        if (sameNameModifiersStart && sameFlags && sameOutcome)
        {
            return false;
        }

        return version.ChangeKind switch
        {
            "outcome" => sameNameModifiersStart && sameFlags,
            "updated" => sameNameModifiersStart && sameOutcome,
            _ => true,
        };
    }

    /// <summary>取り込み先に 4b で読み込んだ病名・修飾語のマスタの行（取り込む医療機関の中だけ）。</summary>
    private async Task<(Dictionary<(Guid Release, string Code), (string Name, bool Available)> Diseases, Dictionary<(Guid Release, string Code), bool> Modifiers)>
        DiseaseMasterRowsAsync(CancellationToken cancellationToken)
    {
        var diseases = new Dictionary<(Guid, string), (string, bool)>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext,
                         "SELECT release_id, code, name, available FROM orders.disease_master WHERE tenant_id = @tenant"))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                diseases[(reader.GetGuid(0), reader.GetString(1))] = (reader.GetString(2), reader.GetBoolean(3));
            }
        }

        var modifiers = new Dictionary<(Guid, string), bool>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext,
                         "SELECT release_id, code, available FROM orders.disease_modifier_master WHERE tenant_id = @tenant"))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                modifiers[(reader.GetGuid(0), reader.GetString(1))] = reader.GetBoolean(2);
            }
        }

        return (diseases, modifiers);
    }
}
