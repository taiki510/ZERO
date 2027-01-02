using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>書き出し・取り込みの登録と、運用者の手順が呼ぶマスタの読み込み（docs/specs/tenant-export.md 15節、#447、ADR-0039）。</summary>
public static class OrdersPortability
{
    /// <summary>処方とマスタの版の参照の項目の種類を足した形の版（tenant-export.md 15.6、5.4節）。</summary>
    public const int SinceFormatVersion = 7;

    /// <summary>病名の4つの項目の種類を足した形の版（tenant-export.md 16.6、#554。版8は #542 が使ったので、その次）。</summary>
    public const int DiseaseSinceFormatVersion = 9;

    /// <summary>
    /// 処方の取消（orders.prescription_cancellation）と、訂正の下書き・版の列（試み・訂正の元・理由・作成の要求・作った時刻・置き換えた版の番号）を足した形の版
    /// （prescriptions.md 15.10、tenant-export.md 15節。#540）。実装の時点の main の版11（#560）の次。古い版は取消なし・新しい列は既定値として入れる。
    /// </summary>
    public const int CorrectionSinceFormatVersion = 12;

    /// <summary>
    /// 検査の指示・検査のセット・検査結果の15の項目の種類を足した形の版（tenant-export.md 20.6、#733）。実装の時点の main の版15（#548）の次。
    /// </summary>
    public const int LabSinceFormatVersion = 16;

    /// <summary>
    /// 検査結果の訂正・医師の確認・既読・拒んだ訂正の6つの項目の種類と、値の行の correctionId・取り込みの行の correctedReportCount を足した形の版
    /// （lab-results-review.md 12節、tenant-export.md 20.12、#534）。実装の時点の main の版17（#470）の次。
    /// 古い版は、訂正・確認・既読・拒んだ訂正を0件、correctedReportCount を0として読む（足すだけの変更。5.4）。
    /// </summary>
    public const int LabReviewSinceFormatVersion = 18;

    /// <summary>形の版15以下の書き出しには検査の指示・結果がない、の知らせの符号（20.6）。</summary>
    public const string LabNotInExportRule = "orders.lab_not_in_export";

    /// <summary>
    /// 栄養指導の依頼の5つの項目の種類を足した形の版（tenant-export.md 20.11、#733）。#537 の表が範囲の外のまま先に main に入ったので、検査と同じ版で足した。
    /// </summary>
    public const int NutritionRequestSinceFormatVersion = LabSinceFormatVersion;

    /// <summary>形の版15以下の書き出しには栄養指導の依頼がない、の知らせの符号（20.11。検査の知らせと別にして、依頼が欠けることを名指しする）。</summary>
    public const string NutritionRequestNotInExportRule = "orders.nutrition_request_not_in_export";

    /// <summary>取り消した受付に生きている依頼（開いた下書き、または取り消していない確定した版）がある、の規則の符号（20.11 の (O)）。</summary>
    public const string NutritionRequestOnCancelledEncounterRule = "orders.nutrition_request_on_cancelled_encounter";

    /// <summary>
    /// 病名の取消（orders.disease_cancellation）を足した形の版（diseases.md 15.9、#470）。実装の時点の main の版16（#733）の次。古い版は取消なしとして入れる。
    /// </summary>
    public const int DiseaseCancellationSinceFormatVersion = 17;

    /// <summary>
    /// 次回の目安と版（orders.next_visit_guide・orders.next_visit_guide_version）を足した形の版（next-visit-guide.md 5.5、tenant-export.md 21節。#539）。
    /// 版18（#534 の検査結果の確認）の次。古い版は目安0件として読む（目安はこの版と同時に作ったので、古い版の医療機関に目安はない）。
    /// </summary>
    public const int NextVisitGuideSinceFormatVersion = 19;

    /// <summary>
    /// 処方の行の投与総量（orders/prescription_line.ndjson の totalAmount・totalUnit・totalUnitDecimals）を足した形の版（prescription-slips.md 13節、#911）。
    /// 実装の時点の main の版22（#538）の次。古い版は投与総量なしとして入れる（足すだけの変更。5.4）。
    /// </summary>
    public const int TotalQuantitySinceFormatVersion = 23;

    /// <summary>
    /// 検査結果への対応の7つの項目の種類（種類・指示・記録・取り下げ・3つの確かめ）を足した形の版（lab-result-followups.md 12節、tenant-export.md 26節。#949）。
    /// 実装の時点の main の版25（#543）の次。古い版は7つを0件として読み、欠けることを知らせる（<see cref="LabFollowUpNotInExportRule"/>）。
    /// </summary>
    public const int LabFollowUpSinceFormatVersion = 26;

    /// <summary>
    /// 形の版16〜25の書き出しには検査結果への対応がない、の知らせの符号（lab-result-followups.md 12節、HZ-574）。元に対応があったかは古い目録から分からないので、
    /// いつも出す（件数なし）。版15以下は、検査の知らせ <see cref="LabNotInExportRule"/> がこれを含む。
    /// </summary>
    public const string LabFollowUpNotInExportRule = "orders.lab_followup_not_in_export";

    /// <summary>
    /// 処方箋の発行・交付・始末・出さないの記録（orders/prescription_slip*.ndjson）を足した形の版（prescription-slips.md 13節、tenant-export.md 27節。#541）。
    /// 古い版は発行0件として読む（発行はこの版と同時に作ったので、古い版の医療機関に発行はない）。
    /// </summary>
    public const int PrescriptionSlipSinceFormatVersion = 27;

    /// <summary>
    /// 検査の依頼番号と連番（orders/lab_order_number.ndjson・lab_order_number_counter.ndjson）を足した形の版（specimen-collection.md 8節、tenant-export.md 37節。#1629）。
    /// 古い版には番号がないので、取り込みで、移行と同じ決まり（最初の確定の順）で確定した指示に付ける。
    /// </summary>
    public const int LabOrderNumberSinceFormatVersion = 41;

    /// <summary>確定した版のない指示（下書きだけ）に依頼番号がある、の規則の符号（specimen-collection.md 8節）。</summary>
    public const string LabOrderNumberNotFinalizedRule = "orders.lab_order_number_not_finalized";

    /// <summary>確定した版のある指示に依頼番号がない、の規則の符号（8節）。</summary>
    public const string LabOrderNumberMissingRule = "orders.lab_order_number_missing";

    /// <summary>依頼番号の本体が、医療機関の中で1から欠けずに続いていない、の規則の符号（8節）。</summary>
    public const string LabOrderNumberSequenceBrokenRule = "orders.lab_order_number_sequence_broken";

    /// <summary>依頼番号の連番が、番号の本体の最大（番号の行の数）と違う、の規則の符号（8節）。</summary>
    public const string LabOrderNumberCounterMismatchRule = "orders.lab_order_number_counter_mismatch";

    /// <summary>発行・交付・始末の患者か、発行の版・医師が、処方の版と違う、の規則の符号（prescription-slips.md 13節）。</summary>
    public const string SlipMismatchRule = "orders.slip_mismatch";

    /// <summary>写しの要約値が、写しの文字列から作り直した値と違う、の規則の符号（13節）。</summary>
    public const string SlipContentDigestMismatchRule = "orders.slip_content_digest_mismatch";

    /// <summary>写しの形・型・長さ・ページの数か、文字（制御文字・書式の文字）が決まりに合わない、の規則の符号（13節）。</summary>
    public const string SlipContentInvalidRule = "orders.slip_content_invalid";

    /// <summary>写しの中の項目（発行の番号・交付年月日・患者番号など）が発行の行と違う、の規則の符号（13節）。</summary>
    public const string SlipContentMismatchRule = "orders.slip_content_mismatch";

    /// <summary>出さないの記録の患者・版が処方の版と違うか、書いた職員が医師でない、の規則の符号（13節）。</summary>
    public const string SlipWaiverMismatchRule = "orders.slip_waiver_mismatch";

    /// <summary>目安の患者・診療日が、目安の受付の患者・診療日と違う、の規則の符号（next-visit-guide.md 5.5・5.3 の1）。</summary>
    public const string NextVisitGuideEncounterMismatchRule = "orders.next_visit_guide_encounter_mismatch";

    /// <summary>取り消した受付に、今の版が「記録」の目安がある、の規則の符号（next-visit-guide.md 5.5・5.3 の2）。</summary>
    public const string NextVisitGuideOnCancelledEncounterRule = "orders.next_visit_guide_on_cancelled_encounter";

    /// <summary>形の版7・8の書き出しには病名がない、の知らせの符号（16.6）。版6以下は <see cref="NotInExportRule"/> がこれを含む。</summary>
    public const string DiseaseNotInExportRule = "orders.disease_not_in_export";

    /// <summary>古い版（版6以下）の書き出しには処方・病名がない、の知らせの符号（15.5 の最後）。</summary>
    public const string NotInExportRule = "orders.not_in_export";

    /// <summary>手順4b のマスタの読み込みに失敗した、の符号（15.8）。</summary>
    public const string MasterLoadFailedRule = "orders.master_load_failed";

    /// <summary>
    /// 処方の部分と、会計連携の取り込みが使う処方の版の口を登録する。AddZeroKernel と、Access・Patients・Reception の書き出し・取り込みの登録の後、
    /// 会計連携の登録の前に呼ぶ。
    /// </summary>
    public static IServiceCollection AddOrdersPortability(this IServiceCollection services)
    {
        services.AddScoped<ITenantPortableSection, OrdersPortableSection>();
        services.AddScoped<IPortablePrescriptionCheck, PortablePrescriptionCheck>();
        services.AddScoped<IPortableDiseaseCheck, PortableDiseaseCheck>();
        services.AddScoped<IPortableLabOrderCheck, PortableLabOrderCheck>(); // 会計連携の検査の明細の確かめ（billing-medical-data.md 12.10。#543）

        // 文書の取り込みが、差し込んだ検査結果・病名・処方と、様式の欄の検査の項目を照らす（documents.md 11節、#550）。
        services.AddScoped<IPrescriptionSlipState, PrescriptionSlipState>();
        services.AddScoped<PrescriptionStore>();
        services.AddScoped<DiseaseStore>();
        services.AddScoped<LabResultStore>();
        services.AddScoped<IQuotableOrders, QuotableOrders>();
        services.AddScoped<ILabItemCatalog, LabItemCatalog>();
        services.AddScoped<IPortableLabValueCheck, PortableLabValueCheck>();
        return services;
    }

    /// <summary>
    /// 取り込みのマスタの読み込み（tenant-export.md 15.7、tenant-import-retry.md 4節の T3）：作ったばかりの医療機関へ、書き出しが参照するマスタの版を、マスタの目録（<see cref="OrderMasterCatalog"/>）から
    /// 読み込み、書き出しで今の版だった版を種類ごとの今の版にする。取り込み全体の1つのトランザクションの中で、実行用の役割に切り替える前（所有者の役割の間）に呼ぶ
    /// （マスタの表に、実行用の役割は書けない。db-roles.md 6.1節）。自分では確定しないので、後で取り込みが失敗すればマスタも残らない。
    /// 参照は手順1〜3（<see cref="ITenantPortableSection.ValidateAsync"/>）で確かめたもの。要約値は読み込む直前にもう一度確かめる。
    /// 読み込んだ版の参照の数を返す（古い版の書き出しは 0）。失敗は <see cref="InvalidOperationException"/> か DB の例外（呼ぶ側が値を出さずに止める）。
    /// </summary>
    public static async Task<int> LoadImportedMastersAsync(IUnitOfWork unitOfWork, TenantId tenant, IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var references = OrdersPortableSection.ReadReferences(reader);
        foreach (var reference in references)
        {
            var release = OrderMasterCatalog.Find(reference.Kind, reference.Source, reference.Version)
                ?? throw new InvalidOperationException("書き出しが参照するマスタの版が、目録にありません。");
            var json = OrderMasterCatalog.ReadJson(release);
            var computed = OrdersModule.MasterReleasesOf(json).Single(r => r.Kind == reference.Kind);
            if (computed.Sha256 != reference.ContentSha256 || computed.PublishedOn != reference.PublishedOn
                || computed.Source != reference.Source || computed.Version != reference.Version)
            {
                throw new InvalidOperationException("マスタの目録のファイルの中身が、書き出しの要約値と違います。");
            }

            await OrdersModule.LoadReleasesAsync(unitOfWork, tenant, json, reference.Kind, makeCurrent: false, cancellationToken);
        }

        // 今の版は、全部を読み込んだ後に書き出しのとおりにする（読み込んだ順や、目録の新しい版で決めない。15.4 の master_current）。
        await OrdersModule.SetCurrentReleasesAsync(unitOfWork, tenant,
            references.Where(r => r.Current).Select(r => (r.Kind, r.Source, r.Version)).ToList(), cancellationToken);
        return references.Count;
    }
}

/// <summary>
/// 処方の版の事実（tenant-export.md 15.5 の (C)）。<paramref name="LineDrugCodes"/> は、版の中身の行の番号ごとの薬のコード。
/// </summary>
public sealed record PortablePrescriptionVersionFacts(
    PrescriptionVersionId Version, PrescriptionId Prescription, PatientId Patient, EncounterId Encounter, IReadOnlyDictionary<int, string> LineDrugCodes);

/// <summary>
/// 取り込みの中で、他のモジュール（会計連携）の行が指す処方の版を確かめる公開の口（tenant-export.md 15.3・15.5 の (C)、ADR-0016）。Orders の取り込みの後に呼ぶ。
/// 作業の単位のトランザクションの中で、アプリの接続（行単位のセキュリティの内側）で、いまの医療機関の中だけを引く。
/// </summary>
public interface IPortablePrescriptionCheck
{
    /// <summary>
    /// いまの医療機関の処方の版の事実。見えない版（存在しない・別の医療機関の版）は結果に含めない（「見えない」と「実在しない」を区別せず、
    /// 別の医療機関の版があることを漏らさない）。
    /// </summary>
    Task<IReadOnlyDictionary<PrescriptionVersionId, PortablePrescriptionVersionFacts>> GetVersionsAsync(
        IReadOnlyCollection<PrescriptionVersionId> versions, CancellationToken cancellationToken);
}

internal sealed class PortablePrescriptionCheck(IUnitOfWork unitOfWork, ITenantContext tenantContext) : IPortablePrescriptionCheck
{
    public async Task<IReadOnlyDictionary<PrescriptionVersionId, PortablePrescriptionVersionFacts>> GetVersionsAsync(
        IReadOnlyCollection<PrescriptionVersionId> versions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versions);
        var rows = new List<(Guid Version, Guid Prescription, Guid Patient, Guid Encounter, int? LineNo, string? DrugCode)>();
        // 版の ID だけで引かず、いまの医療機関（@tenant）の中だけを引く。行単位のセキュリティも別の医療機関の行を見せない（二重の守り）。
        await using (var command = PortableSql.Command(unitOfWork, tenantContext, """
            SELECT v.id, p.id, p.patient_id, p.encounter_id, l.line_no, l.drug_code
            FROM orders.prescription_version v
            JOIN orders.prescription p ON p.tenant_id = v.tenant_id AND p.id = v.prescription_id
            LEFT JOIN orders.prescription_line l ON l.tenant_id = v.tenant_id AND l.content_id = v.content_id
            WHERE v.tenant_id = @tenant AND v.id = ANY (@ids)
            """))
        {
            command.Parameters.AddWithValue("ids", versions.Select(v => v.Value).Distinct().ToArray());
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3),
                    reader.IsDBNull(4) ? null : reader.GetInt16(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
        }

        return rows.GroupBy(r => r.Version).ToDictionary(
            g => PrescriptionVersionId.From(g.Key),
            g =>
            {
                var first = g.First();
                return new PortablePrescriptionVersionFacts(PrescriptionVersionId.From(g.Key), PrescriptionId.From(first.Prescription), PatientId.From(first.Patient),
                    EncounterId.From(first.Encounter),
                    g.Where(r => r.LineNo is not null).ToDictionary(r => r.LineNo!.Value, r => r.DrugCode!));
            });
    }
}

/// <summary>
/// 処方（tenant-export.md 15節、#447）。処方の6つの表を書き出し、マスタの行は書き出さずに版の参照（orders.master_reference）だけを書く（ADR-0039）。
/// 行の版は出典と版の文字で書き、取り込み先で (種類, 出典, 版) から版の ID を引き直す。確定した版・下書きの行は書き出したまま入れる（下書きの UPDATE は使わない）。
/// 取り込みでは、マスタの参照（15.5 の (M)）、受付と患者の組・基本情報の版・職員（(A)）、写した元（(H)）、通常の書き込みがアプリで確かめている判断（(B)）を確かめる。
/// 拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（種類・出典・版の文字を含む）は出さない。
/// </summary>
internal sealed partial class OrdersPortableSection(
    IUnitOfWork unitOfWork, ITenantContext tenantContext, IPortableStaffCheck staffCheck, IPortablePatientCheck patientCheck, IPortableEncounterCheck encounterCheck,
    IPortableFacilityProfileCheck facilityCheck,
    Zero.Modules.Records.IPortableNutritionRecordLinks nutritionRecordLinks, Zero.Modules.Records.IPortableRecordQuotationCheck recordQuotations,
    Zero.Modules.Records.IPortableRecordPrintCheck recordPrints)
    : ITenantPortableSection
{
    private const int Since = OrdersPortability.SinceFormatVersion;

    internal static readonly PortableItemType MasterReference = new("orders.master_reference", "orders/master_reference.ndjson",
        ["kind", "source", "version", "publishedOn", "contentSha256", "current"], SinceFormatVersion: Since);

    internal static readonly PortableItemType Prescription = new("orders.prescription", "orders/prescription.ndjson",
        ["id", "patientId", "encounterId", "author", "copiedFromVersionId", "createdAt", "createRequestId"], SinceFormatVersion: Since);

    internal static readonly PortableItemType Content = new("orders.prescription_content", "orders/prescription_content.ndjson",
        ["id", "prescriptionId", "patientId", "dispensing", "complete", "createdAt", "createdBy"], SinceFormatVersion: Since);

    private const int TotalSince = OrdersPortability.TotalQuantitySinceFormatVersion;

    internal static readonly PortableItemType Line = new("orders.prescription_line", "orders/prescription_line.ndjson",
    [
        "contentId", "lineNo", "drugMasterSource", "drugMasterVersion", "drugCode", "drugName", "doseMode", "doseAmount", "doseUnit", "doseSubstance",
        "doseUnitDecimals", "dosePer", "usageMasterSource", "usageMasterVersion", "usageCode", "durationKind", "durationValue", "note",
        "totalAmount", "totalUnit", "totalUnitDecimals",
    ], SinceFormatVersion: Since, FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["totalAmount"] = TotalSince, ["totalUnit"] = TotalSince, ["totalUnitDecimals"] = TotalSince,
    });

    internal static readonly PortableItemType TimingDose = new("orders.prescription_line_timing_dose", "orders/prescription_line_timing_dose.ndjson",
        ["contentId", "lineNo", "timing", "amount"], SinceFormatVersion: Since);

    private const int CorrectionSince = OrdersPortability.CorrectionSinceFormatVersion;

    internal static readonly PortableItemType Draft = new("orders.prescription_draft", "orders/prescription_draft.ndjson",
    [
        "prescriptionId", "versionNumber", "patientId", "author", "contentId", "revision", "lastDraftedAt", "finalizedVersionId", "discardedAt", "discardedBy",
        "attemptNumber", "baseVersionId", "baseVersionNumber", "correctionReason", "createRequestId", "createdAt",
    ], SinceFormatVersion: Since, FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["attemptNumber"] = CorrectionSince, ["baseVersionId"] = CorrectionSince, ["baseVersionNumber"] = CorrectionSince, ["correctionReason"] = CorrectionSince,
        ["createRequestId"] = CorrectionSince, ["createdAt"] = CorrectionSince,
    });

    internal static readonly PortableItemType Version = new("orders.prescription_version", "orders/prescription_version.ndjson",
    [
        "id", "prescriptionId", "patientId", "versionNumber", "supersedesVersionId", "correctionReason", "contentId", "author", "finalizedBy", "finalizedAt",
        "finalizedFromRevision", "finalizeRequestId", "patientDemographicsVersion", "acknowledgedNoteLines", "supersedesVersionNumber",
    ], SinceFormatVersion: Since, FieldsSinceFormatVersion: new Dictionary<string, int>(StringComparer.Ordinal) { ["supersedesVersionNumber"] = CorrectionSince });

    /// <summary>処方の取消（prescriptions.md 15.10。#540）。処方ごとに1行。</summary>
    internal static readonly PortableItemType Cancellation = new("orders.prescription_cancellation", "orders/prescription_cancellation.ndjson",
    [
        "prescriptionId", "patientId", "author", "cancelledVersionId", "cancelledVersionNumber", "cause", "reason", "cancelledBy", "cancelledAt", "cancelRequestId",
    ], SinceFormatVersion: CorrectionSince);

    /// <summary>記録の確定の後の受付の状態（処方を作れず、開いた下書きが残らない。prescriptions.md 3.3 の不変条件）。</summary>
    private static readonly string[] FinishedStatuses = ["examination_finished", "awaiting_billing", "settled"];

    private readonly List<PortableNotice> _notices = [];

    public string Section => "orders";

    public IReadOnlyList<PortableItemType> ItemTypes { get; } =
    [
        MasterReference, Prescription, Content, Line, TimingDose, Draft, Version, Cancellation, Disease, DiseaseContent, DiseaseContentModifier, DiseaseVersion,
        DiseaseCancellationItem,
        LabSet, LabSetItem, LabOrder, LabContent, LabItem, LabDraft, LabVersion, LabNumber, LabNumberCounter, LabCancellation, LabSource, LabImport, LabReport, LabResult, LabLink, LabUnlink,
        LabRejection, LabCorrection, LabReview, LabReviewItem, LabUnlinkAck, LabRejectionReport, LabBlockedAck, SettingChange, NutritionRequest, NutritionDraft, NutritionVersion, NutritionCancellation, NutritionAcceptance,
        NextVisitGuide, NextVisitGuideVersion, NutritionCancellationAck,
        FollowUpKind, FollowUp, FollowUpAction, FollowUpWithdrawal, FollowUpCorrectionAck, FollowUpUnlinkAck, FollowUpBlockedAck,
        Slip, SlipHandover, SlipSettlement, SlipWaiver,
    ];

    public IReadOnlyList<PortableNotice> Notices => _notices;

    // ---- 書き出し（15.4） ----

    public async Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, MasterReference, """
            SELECT r.kind, r.source, r.version, r.published_on, r.content_sha256,
                   EXISTS (SELECT 1 FROM orders.master_current c WHERE c.tenant_id = r.tenant_id AND c.kind = r.kind AND c.release_id = r.id)
            FROM orders.master_release r WHERE r.tenant_id = @tenant
            ORDER BY r.kind COLLATE "C", r.source COLLATE "C", r.version COLLATE "C"
            """, cancellationToken);
        await Write(writer, Prescription, """
            SELECT id, patient_id, encounter_id, author, copied_from_version_id, created_at, create_request_id
            FROM orders.prescription WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, Content, """
            SELECT id, prescription_id, patient_id, dispensing, complete, created_at, created_by
            FROM orders.prescription_content WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        // 量は numeric(14,4) の文字列（小数点以下4桁。14.4・15.4）。行の版は、版の ID ではなく出典と版の文字で書く。
        await Write(writer, Line, """
            SELECT l.content_id, l.line_no, dr.source, dr.version, l.drug_code, l.drug_name, l.dose_mode, l.dose_amount::text, l.dose_unit, l.dose_substance,
                   l.dose_unit_decimals, l.dose_per, ur.source, ur.version, l.usage_code, l.duration_kind, l.duration_value, l.note,
                   l.total_amount::text, l.total_unit, l.total_unit_decimals
            FROM orders.prescription_line l
            JOIN orders.master_release dr ON dr.tenant_id = l.tenant_id AND dr.id = l.drug_release_id
            LEFT JOIN orders.master_release ur ON ur.tenant_id = l.tenant_id AND ur.id = l.usage_release_id
            WHERE l.tenant_id = @tenant ORDER BY l.content_id, l.line_no
            """, cancellationToken);
        await Write(writer, TimingDose, """
            SELECT content_id, line_no, timing, amount::text
            FROM orders.prescription_line_timing_dose WHERE tenant_id = @tenant ORDER BY content_id, line_no, timing COLLATE "C"
            """, cancellationToken);
        await Write(writer, Draft, """
            SELECT prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at, finalized_version_id, discarded_at, discarded_by,
                   attempt_number, base_version_id, base_version_number, correction_reason, create_request_id, created_at
            FROM orders.prescription_draft WHERE tenant_id = @tenant ORDER BY prescription_id, version_number, attempt_number
            """, cancellationToken);
        await Write(writer, Version, """
            SELECT id, prescription_id, patient_id, version_number, supersedes_version_id, correction_reason, content_id, author, finalized_by, finalized_at,
                   finalized_from_revision, finalize_request_id, patient_demographics_version, acknowledged_note_lines, supersedes_version_number
            FROM orders.prescription_version WHERE tenant_id = @tenant ORDER BY prescription_id, version_number
            """, cancellationToken);
        await Write(writer, Cancellation, """
            SELECT prescription_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id
            FROM orders.prescription_cancellation WHERE tenant_id = @tenant ORDER BY prescription_id
            """, cancellationToken);
        await ExportDiseasesAsync(writer, cancellationToken);
        await ExportLabAsync(writer, cancellationToken);
        await ExportFollowUpsAsync(writer, cancellationToken);
        await ExportSettingsAsync(writer, cancellationToken);
        await ExportNutritionAsync(writer, cancellationToken);
        await ExportNextVisitGuidesAsync(writer, cancellationToken);
        await ExportSlipsAsync(writer, cancellationToken);
    }

    // ---- 何かを書く前の確かめ：マスタの参照（15.5 の (M)） ----

    internal sealed record Reference(PortableRow Row, string Kind, string Source, string Version, DateOnly PublishedOn, string ContentSha256, bool Current);

    internal static List<Reference> ReadReferences(IPortableReader reader) =>
        reader.Rows(MasterReference).Select(r => new Reference(r, r.Text("kind"), r.Text("source"), r.Text("version"), r.Date("publishedOn"), r.Text("contentSha256"),
            r.Bool("current"))).ToList();

    public Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var references = ReadReferences(reader);
        var known = new HashSet<(string Kind, string Source, string Version)>();
        foreach (var r in references)
        {
            if (!known.Add((r.Kind, r.Source, r.Version)))
            {
                throw r.Row.Violation("version", "value.duplicate");
            }

            // 取り込み先の ZERO が持つマスタの目録に、同じ (種類, 出典, 版) で同じ中身（要約値と公開日）の版がある。なければ・違えば何も書かずに止める（15.2）。
            var release = OrderMasterCatalog.Find(r.Kind, r.Source, r.Version) ?? throw r.Row.Violation("version", "orders.master_release_unavailable");
            if (release.ContentSha256 != r.ContentSha256)
            {
                throw r.Row.Violation("contentSha256", "orders.master_content_mismatch");
            }

            if (release.PublishedOn != r.PublishedOn)
            {
                throw r.Row.Violation("publishedOn", "orders.master_content_mismatch");
            }
        }

        // 種類ごとに、今の版はちょうど1つ（通常の書き込みでは、版を読み込んだ種類には必ず今の版がある）。
        foreach (var kind in references.GroupBy(r => r.Kind))
        {
            var current = kind.Where(r => r.Current).ToList();
            if (current.Count > 1)
            {
                throw current[1].Row.Violation("current", "value.duplicate");
            }

            if (current.Count == 0)
            {
                throw kind.First().Row.Violation("current", "orders.master_current_missing");
            }
        }

        // 行の版は、同じ種類の参照の中にある（薬は drug、用法は usage）。
        foreach (var row in reader.Rows(Line))
        {
            if (!known.Contains(("drug", row.Text("drugMasterSource"), row.Text("drugMasterVersion"))))
            {
                throw row.Violation("drugMasterVersion", "reference.missing");
            }

            if (row.NullableText("usageMasterSource") is { } usageSource && row.NullableText("usageMasterVersion") is { } usageVersion
                && !known.Contains(("usage", usageSource, usageVersion)))
            {
                throw row.Violation("usageMasterVersion", "reference.missing");
            }
        }

        ValidateDiseaseReferences(reader, known);
        ValidateLabReferences(reader, known);
        return Task.CompletedTask;
    }

    // ---- 取り込み（15.5・15.7） ----

    private sealed record Rx(PortableRow Row, PrescriptionId Id, PatientId Patient, EncounterId Encounter, StaffId Author, PrescriptionVersionId? CopiedFrom, DateTime CreatedAt);

    private sealed record ContentRow(PortableRow Row, Guid Id, PrescriptionId Prescription, string Dispensing, bool Complete, DateTime CreatedAt, StaffId CreatedBy);

    private sealed record LineIn(
        PortableRow Row, Guid Content, short LineNo, Guid DrugRelease, string DrugCode, string DrugName, string? DoseMode, decimal? DoseAmount, string? DoseUnit,
        string? DoseSubstance, short? DoseUnitDecimals, string? DosePer, Guid? UsageRelease, string? UsageCode, string? DurationKind, int? DurationValue, string Note)
    {
        /// <summary>投与総量（prescription-slips.md 5.3・13節。形の版23より前の書き出しは null）。</summary>
        public decimal? TotalAmount { get; init; }

        public string? TotalUnit { get; init; }

        public short? TotalUnitDecimals { get; init; }
    }

    private sealed record TimedIn(PortableRow Row, Guid Content, short LineNo, string Timing, decimal Amount);

    private sealed record DraftIn(
        PortableRow Row, PrescriptionId Prescription, int Number, StaffId Author, Guid Content, int Revision, DateTime LastDraftedAt,
        PrescriptionVersionId? Finalized, DateTime? DiscardedAt, StaffId? DiscardedBy)
    {
        public int Attempt { get; init; } = 1;

        public PrescriptionVersionId? Base { get; init; }

        public string? CorrectionReason { get; init; }

        public Guid? CreateRequestId { get; init; }

        public DateTime CreatedAt { get; init; }
    }

    private sealed record CancellationIn(
        PortableRow Row, PrescriptionId Prescription, PatientId Patient, StaffId Author, PrescriptionVersionId Version, int VersionNumber, string Cause, string Reason,
        StaffId CancelledBy, DateTime CancelledAt, Guid RequestId);

    private sealed record VersionIn(
        PortableRow Row, PrescriptionVersionId Id, PrescriptionId Prescription, int Number, Guid Content, StaffId Author, StaffId FinalizedBy, DateTime FinalizedAt,
        short[] Acknowledged);

    public async Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);

        // 古い版（版6以下）の書き出しには処方がない（0件として読み、マスタも読み込まない）。処方を持っていた医療機関でも黙って欠けないよう、いつも知らせる（15.5 の最後）。
        if (FormatVersionOf(reader) < Since)
        {
            _notices.Add(new PortableNotice("orders", null, OrdersPortability.NotInExportRule));
            return;
        }

        // 手順4b で読み込んだ版の ID を、(種類, 出典, 版) から引く（取り込む医療機関の中だけ）。
        var releases = await ReleasesAsync(cancellationToken);

        // ---- 行を型に読む（形の誤り・ファイルの中の参照） ----
        var prescriptions = new Dictionary<PrescriptionId, Rx>();
        foreach (var row in reader.Rows(Prescription))
        {
            var rx = new Rx(row, row.Id<PrescriptionId>("id"), row.Id<PatientId>("patientId"), row.Id<EncounterId>("encounterId"), row.Id<StaffId>("author"),
                row.NullableId<PrescriptionVersionId>("copiedFromVersionId"), row.Timestamp("createdAt"));
            _ = row.Uuid("createRequestId");
            if (!prescriptions.TryAdd(rx.Id, rx))
            {
                throw row.Violation("id", "value.duplicate");
            }
        }

        Rx PrescriptionOf(PortableRow row)
        {
            var id = row.Id<PrescriptionId>("prescriptionId");
            var rx = prescriptions.TryGetValue(id, out var found) ? found : throw row.Violation("prescriptionId", "reference.missing");
            // 子の行の患者は処方の患者（DB の複合の外部キーも守る。行の番号つきで先に確かめる）。
            return row.Id<PatientId>("patientId") == rx.Patient ? rx : throw row.Violation("patientId", "reference.patient_mismatch");
        }

        var contents = new Dictionary<Guid, ContentRow>();
        foreach (var row in reader.Rows(Content))
        {
            var rx = PrescriptionOf(row);
            var content = new ContentRow(row, row.Uuid("id"), rx.Id, row.Text("dispensing"), row.Bool("complete"), row.Timestamp("createdAt"), row.Id<StaffId>("createdBy"));
            if (!contents.TryAdd(content.Id, content))
            {
                throw row.Violation("id", "value.duplicate");
            }
        }

        ContentRow ContentOf(PortableRow row, PrescriptionId? prescription = null)
        {
            var id = row.Uuid("contentId");
            return contents.TryGetValue(id, out var content) && (prescription is null || content.Prescription == prescription)
                ? content
                : throw row.Violation("contentId", "reference.missing");
        }

        var lines = new Dictionary<(Guid Content, short LineNo), LineIn>();
        foreach (var row in reader.Rows(Line))
        {
            var content = ContentOf(row);
            var lineNo = row.Number16("lineNo");
            var drugRelease = releases.TryGetValue(("drug", row.Text("drugMasterSource"), row.Text("drugMasterVersion")), out var dr)
                ? dr
                : throw row.Violation("drugMasterVersion", "reference.missing");
            var usageSource = row.NullableText("usageMasterSource");
            var usageVersion = row.NullableText("usageMasterVersion");
            var usageCode = row.NullableText("usageCode");
            // 用法の版と符号は「全部 null か全部ある」（ck_prescription_line_usage_set と同じ。版だけ落として用法を黙って外さない）。
            if ((usageSource is null) != (usageVersion is null) || (usageSource is null) != (usageCode is null))
            {
                throw row.Violation("usageMasterSource", "value.invalid");
            }

            Guid? usageRelease = null;
            if (usageSource is not null)
            {
                usageRelease = releases.TryGetValue(("usage", usageSource, usageVersion!), out var ur) ? ur : throw row.Violation("usageMasterVersion", "reference.missing");
            }

            var line = new LineIn(row, content.Id, lineNo, drugRelease, row.Text("drugCode"), row.Text("drugName"), row.NullableText("doseMode"), Amount(row, "doseAmount"),
                row.NullableText("doseUnit"), row.NullableText("doseSubstance"), NullableNumber16(row, "doseUnitDecimals"), row.NullableText("dosePer"),
                usageRelease, usageCode, row.NullableText("durationKind"), row.IsNull("durationValue") ? null : row.Number32("durationValue"), row.Text("note"))
            {
                // 投与総量（13節）。形の版23より前の書き出しには項目がないので null（投与総量なしとして入れる）。
                TotalAmount = Amount(row, "totalAmount"),
                TotalUnit = row.NullableText("totalUnit"),
                TotalUnitDecimals = NullableNumber16(row, "totalUnitDecimals"),
            };
            // 3つの項目は揃っているか、すべてないか（ck_prescription_line_total_set と同じ。片方だけで外部キーを素通りさせない）。
            if ((line.TotalAmount is null) != (line.TotalUnit is null) || (line.TotalUnit is null) != (line.TotalUnitDecimals is null))
            {
                throw row.Violation("totalAmount", "orders.line_total_incomplete");
            }

            if (!lines.TryAdd((content.Id, lineNo), line))
            {
                throw row.Violation("lineNo", "value.duplicate");
            }
        }

        var timed = new List<TimedIn>();
        foreach (var row in reader.Rows(TimingDose))
        {
            var content = ContentOf(row);
            var lineNo = row.Number16("lineNo");
            if (!lines.ContainsKey((content.Id, lineNo)))
            {
                throw row.Violation("lineNo", "reference.missing");
            }

            var timing = row.Text("timing");
            if (timed.Any(t => t.Content == content.Id && t.LineNo == lineNo && t.Timing == timing))
            {
                throw row.Violation("timing", "value.duplicate");
            }

            timed.Add(new TimedIn(row, content.Id, lineNo, timing, Amount(row, "amount") ?? throw row.Violation("amount", "value.required")));
        }

        var versions = new Dictionary<PrescriptionVersionId, VersionIn>();
        foreach (var row in reader.Rows(Version))
        {
            var rx = PrescriptionOf(row);
            var content = ContentOf(row, rx.Id);
            var acknowledged = row.NumberArray("acknowledgedNoteLines")
                .Select(n => n is >= 1 and <= short.MaxValue ? (short)n : throw row.Violation("acknowledgedNoteLines", "value.out_of_range")).ToArray();
            var version = new VersionIn(row, row.Id<PrescriptionVersionId>("id"), rx.Id, row.Number32("versionNumber"), content.Id, row.Id<StaffId>("author"),
                row.Id<StaffId>("finalizedBy"), row.Timestamp("finalizedAt"), acknowledged);
            if (!versions.TryAdd(version.Id, version))
            {
                throw row.Violation("id", "value.duplicate");
            }
        }

        var drafts = new List<DraftIn>();
        foreach (var row in reader.Rows(Draft))
        {
            var rx = PrescriptionOf(row);
            var content = ContentOf(row, rx.Id);
            var finalized = row.NullableId<PrescriptionVersionId>("finalizedVersionId");
            if (finalized is { } f && (!versions.TryGetValue(f, out var fv) || fv.Prescription != rx.Id))
            {
                throw row.Violation("finalizedVersionId", "reference.missing");
            }

            // 形の版11以前の行は、試み1・訂正の元なし・作った時刻は最後に保存した時刻として読む（訂正の下書きはなかった。15.10）。
            var lastDrafted = row.Timestamp("lastDraftedAt");
            var draft = new DraftIn(row, rx.Id, row.Number32("versionNumber"), row.Id<StaffId>("author"), content.Id, row.Number32("revision"),
                lastDrafted, finalized, row.NullableTimestamp("discardedAt"), row.NullableId<StaffId>("discardedBy"))
            {
                Attempt = row.IsNull("attemptNumber") ? 1 : row.Number32("attemptNumber"),
                Base = row.NullableId<PrescriptionVersionId>("baseVersionId"),
                CorrectionReason = row.NullableText("correctionReason"),
                CreateRequestId = row.IsNull("createRequestId") ? null : row.Uuid("createRequestId"),
                CreatedAt = row.IsNull("createdAt") ? lastDrafted : row.Timestamp("createdAt"),
            };
            if (drafts.Any(d => d.Prescription == draft.Prescription && d.Number == draft.Number && d.Attempt == draft.Attempt))
            {
                throw row.Violation("attemptNumber", "value.duplicate");
            }

            // 訂正の下書きの元は、同じ処方の一つ前の版（版1の下書きは元なし・試み1）。
            var baseOk = draft.Number == 1
                ? draft.Base is null && draft.Attempt == 1 && row.IsNull("baseVersionNumber")
                : draft.Base is { } b && versions.TryGetValue(b, out var bv) && bv.Prescription == rx.Id && bv.Number == draft.Number - 1
                  && (row.IsNull("baseVersionNumber") || row.Number32("baseVersionNumber") == bv.Number) && draft.CreateRequestId is not null;
            if (!baseOk)
            {
                throw row.Violation("baseVersionId", "orders.correction_base_mismatch");
            }

            drafts.Add(draft);
        }

        // 生きている下書き（確定も破棄もしていない）は処方ごとに1つ。破棄していない下書きは版ごとに1つ（15.5 の索引）。
        foreach (var group in drafts.GroupBy(d => d.Prescription))
        {
            if (group.Count(d => d.Finalized is null && d.DiscardedAt is null) > 1)
            {
                throw group.Last(d => d.Finalized is null && d.DiscardedAt is null).Row.Violation("finalizedVersionId", "orders.live_draft_duplicate");
            }

            if (group.Where(d => d.DiscardedAt is null).GroupBy(d => d.Number).FirstOrDefault(g => g.Count() > 1) is { } twice)
            {
                throw twice.Last().Row.Violation("versionNumber", "value.duplicate");
            }
        }

        // 確定した版のつながり：版2以降は、同じ処方の一つ前の版を置き換える（15.5 の外部キーと二重）。
        foreach (var version in versions.Values)
        {
            var supersedes = version.Row.NullableId<PrescriptionVersionId>("supersedesVersionId");
            var chainOk = version.Number == 1
                ? supersedes is null
                : supersedes is { } sv && versions.TryGetValue(sv, out var prev) && prev.Prescription == version.Prescription && prev.Number == version.Number - 1
                  && (version.Row.IsNull("supersedesVersionNumber") || version.Row.Number32("supersedesVersionNumber") == prev.Number);
            if (!chainOk)
            {
                throw version.Row.Violation("supersedesVersionId", "orders.version_chain_broken");
            }
        }

        // 取消（15.10）：処方ごとに1行。患者・書き手は処方と同じ。取消した版はその処方の最後の版で、確定も破棄もしていない下書きがない。
        var cancellations = new Dictionary<PrescriptionId, CancellationIn>();
        foreach (var row in reader.Rows(Cancellation))
        {
            var rx = PrescriptionOf(row);
            var cancellation = new CancellationIn(row, rx.Id, row.Id<PatientId>("patientId"), row.Id<StaffId>("author"), row.Id<PrescriptionVersionId>("cancelledVersionId"),
                row.Number32("cancelledVersionNumber"), row.Text("cause"), row.Text("reason"), row.Id<StaffId>("cancelledBy"), row.Timestamp("cancelledAt"),
                row.Uuid("cancelRequestId"));
            if (!cancellations.TryAdd(rx.Id, cancellation))
            {
                throw row.Violation("prescriptionId", "value.duplicate");
            }

            if (cancellation.Patient != rx.Patient || cancellation.Author != rx.Author)
            {
                throw row.Violation("patientId", "orders.cancellation_mismatch");
            }

            var last = versions.Values.Where(v => v.Prescription == rx.Id).MaxBy(v => v.Number);
            if (last is null || last.Id != cancellation.Version || last.Number != cancellation.VersionNumber)
            {
                throw row.Violation("cancelledVersionId", "orders.cancellation_not_latest");
            }

            if (drafts.Any(d => d.Prescription == rx.Id && d.Finalized is null && d.DiscardedAt is null))
            {
                throw row.Violation("prescriptionId", "orders.cancellation_with_open_draft");
            }

            if (cancellation.Cause is not ("mixup" or "other"))
            {
                throw row.Violation("cause", "value.out_of_range");
            }

            if (string.IsNullOrWhiteSpace(cancellation.Reason) || cancellation.Reason.Length > 500)
            {
                throw row.Violation("reason", "value.out_of_range");
            }

            if (cancellation.CancelledBy != rx.Author)
            {
                throw row.Violation("cancelledBy", "orders.writer_not_author");
            }

            if (cancellation.CancelledAt < last.FinalizedAt)
            {
                throw row.Violation("cancelledAt", "orders.time_out_of_order");
            }
        }

        // ---- (A) 処方の受付と患者の組（受付の患者と同じ。スキーマをまたぐ外部キーはない） ----
        var encounters = await encounterCheck.GetAsync(prescriptions.Values.Select(r => r.Encounter).ToList(), cancellationToken);
        foreach (var rx in prescriptions.Values)
        {
            if (!encounters.TryGetValue(rx.Encounter, out var facts))
            {
                throw rx.Row.Violation("encounterId", "reference.missing");
            }

            if (facts.Patient != rx.Patient)
            {
                throw rx.Row.Violation("patientId", "reference.patient_mismatch");
            }
        }

        // ---- (H) 写した元（受入条件3。HZ-113）：書き出しの中の、同じ患者の、写す前に確定した版。つながりに輪がない ----
        foreach (var rx in prescriptions.Values.Where(r => r.CopiedFrom is not null))
        {
            if (!versions.TryGetValue(rx.CopiedFrom!.Value, out var source))
            {
                throw rx.Row.Violation("copiedFromVersionId", "reference.missing");
            }

            if (prescriptions[source.Prescription].Patient != rx.Patient)
            {
                throw rx.Row.Violation("copiedFromVersionId", "orders.copy_source_patient_mismatch");
            }

            if (source.FinalizedAt > rx.CreatedAt)
            {
                throw rx.Row.Violation("copiedFromVersionId", "orders.copy_source_finalized_after_copy");
            }
        }

        var order = CopyOrder(prescriptions, versions);

        // ---- (A)(B) 職員の実在と、その時点に処方を確定できる職種（order.confirm。医師だけ） ----
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        void Staff(PortableRow row, string field, StaffId staff, DateTime at) =>
            staffUses.Add((row, field, new PortableStaffUse(staff, new DateTimeOffset(at, TimeSpan.Zero), Operation.OrderConfirm)));
        foreach (var rx in prescriptions.Values)
        {
            Staff(rx.Row, "author", rx.Author, rx.CreatedAt);
        }

        foreach (var content in contents.Values)
        {
            Staff(content.Row, "createdBy", content.CreatedBy, content.CreatedAt);
        }

        foreach (var draft in drafts)
        {
            Staff(draft.Row, "author", draft.Author, draft.LastDraftedAt);
            if (draft.DiscardedBy is { } by)
            {
                Staff(draft.Row, "discardedBy", by, draft.DiscardedAt ?? throw draft.Row.Violation("discardedAt", "value.required"));
            }
        }

        foreach (var version in versions.Values)
        {
            Staff(version.Row, "author", version.Author, version.FinalizedAt);
            Staff(version.Row, "finalizedBy", version.FinalizedBy, version.FinalizedAt);
        }

        // 取消した職員は、取消の時点で処方を確定できる職種（医師）。
        foreach (var cancellation in cancellations.Values)
        {
            Staff(cancellation.Row, "cancelledBy", cancellation.CancelledBy, cancellation.CancelledAt);
        }

        await staffCheck.RequireAllAsync(staffUses, cancellationToken);

        // ---- (A) 確定した時点の患者の基本情報の版（その患者の版で、確定の時点以前に記録された。記録の版と同じ） ----
        var versionList = versions.Values.ToList();
        var demographics = await patientCheck.CheckDemographicsAsync(versionList
            .Select(v => (prescriptions[v.Prescription].Patient, v.Row.Number32("patientDemographicsVersion"), new DateTimeOffset(v.FinalizedAt, TimeSpan.Zero))).ToList(),
            cancellationToken);
        for (var i = 0; i < versionList.Count; i++)
        {
            if (demographics[i] != PortableDemographicsCheckResult.Ok)
            {
                throw versionList[i].Row.Violation("patientDemographicsVersion",
                    demographics[i] == PortableDemographicsCheckResult.Missing ? "reference.missing" : "orders.demographics_after_finalized");
            }
        }

        // ---- (B) 通常の書き込みがアプリで確かめている判断（15.5 の (B)） ----
        // 保存・確定・破棄は下書きの作成者だけで、下書きは処方の作成者が作る。確定者は作成者。
        foreach (var content in contents.Values.Where(c => c.CreatedBy != prescriptions[c.Prescription].Author))
        {
            throw content.Row.Violation("createdBy", "orders.writer_not_author");
        }

        foreach (var draft in drafts)
        {
            var author = prescriptions[draft.Prescription].Author;
            if (draft.Author != author)
            {
                throw draft.Row.Violation("author", "orders.writer_not_author");
            }

            if (draft.DiscardedBy is { } by && by != author)
            {
                throw draft.Row.Violation("discardedBy", "orders.writer_not_author");
            }
        }

        foreach (var version in versions.Values)
        {
            var author = prescriptions[version.Prescription].Author;
            if (version.Author != author)
            {
                throw version.Row.Violation("author", "orders.writer_not_author");
            }

            if (version.FinalizedBy != author)
            {
                throw version.Row.Violation("finalizedBy", "orders.writer_not_author");
            }
        }

        // 取り消した受付には処方を作れず、処方のある受付（破棄した下書きだけの処方も数える）は取り消せない。
        foreach (var rx in prescriptions.Values.Where(r => encounters[r.Encounter].Cancelled))
        {
            throw rx.Row.Violation("encounterId", "orders.prescription_on_cancelled_encounter");
        }

        // 記録の確定の後の受付（いまの状態が診察終了・会計待ち）に、確定も破棄もしていない下書きがない（いまの状態の不変条件。時計に頼らない）。
        // 訂正の下書き（版2以降）は、診察終了・会計待ちの受付にもありうる（prescriptions.md 15.3 の3、ADR-0041）。版1の下書きだけを見る。
        foreach (var draft in drafts.Where(d => d.Finalized is null && d.DiscardedAt is null && d.Number == 1))
        {
            if (FinishedStatuses.Contains(encounters[prescriptions[draft.Prescription].Encounter].Status, StringComparer.Ordinal))
            {
                throw draft.Row.Violation("finalizedVersionId", "orders.open_draft_on_finished_encounter");
            }
        }

        // 確定した版は、下書きのその時の中身・revision・版の番号を写したもので、版を指す下書きがちょうど1つある。
        foreach (var version in versions.Values)
        {
            var pointing = drafts.Where(d => d.Finalized == version.Id).ToList();
            if (pointing.Count != 1)
            {
                throw version.Row.Violation("id", "orders.version_without_draft");
            }

            var draft = pointing[0];
            if (draft.Content != version.Content || draft.Revision != version.Row.Number32("finalizedFromRevision") || draft.Number != version.Number)
            {
                throw version.Row.Violation("contentId", "orders.version_differs_from_draft");
            }
        }

        // マスタの行（取り込み先に読み込んだ版）で、時点・薬の名前・中身のそろい・確定した行の使える・確かめた行を見る。
        var (drugs, usages) = await MasterRowsAsync(cancellationToken);
        foreach (var t in timed)
        {
            var line = lines[(t.Content, t.LineNo)];
            if (line.UsageRelease is { } ur && usages.TryGetValue((ur, line.UsageCode!), out var usage) && !usage.Timings.Contains(t.Timing, StringComparer.Ordinal))
            {
                throw t.Row.Violation("timing", "orders.timing_not_in_usage");
            }
        }

        foreach (var line in lines.Values)
        {
            // 行の drugName は、選んだときの薬の名前の写し（版の行は書き換えられないので、同じ版の薬の名前と同じ）。
            if (!drugs.TryGetValue((line.DrugRelease, line.DrugCode), out var drug))
            {
                throw line.Row.Violation("drugCode", "reference.missing");
            }

            if (drug.Name != line.DrugName)
            {
                throw line.Row.Violation("drugName", "orders.drug_name_mismatch");
            }

            if (line.UsageRelease is { } ur && !usages.ContainsKey((ur, line.UsageCode!)))
            {
                throw line.Row.Violation("usageCode", "reference.missing");
            }
        }

        // 投与総量（prescription-slips.md 13節）：API の保存と同じ確かめを、行の外部キーと同じ形で当てる。行の版のその薬の投与総量の単位・桁だけで、
        // 値は正で、その桁に収まる（丸めない）。内服の薬（単位を持たない）の行・1回量の単位・別の薬の単位・桁の違いは拒む。
        var (routes, totalUnits) = await TotalMasterRowsAsync(cancellationToken);
        foreach (var line in lines.Values.Where(l => l.TotalAmount is not null))
        {
            if (!totalUnits.Contains((line.DrugRelease, line.DrugCode, line.TotalUnit!, line.TotalUnitDecimals!.Value)))
            {
                throw line.Row.Violation("totalUnit", "orders.line_total_unit_not_allowed");
            }

            if (!DoseAmount.TryCreate(line.TotalAmount!.Value, line.TotalUnitDecimals.Value, out _))
            {
                throw line.Row.Violation("totalAmount", "orders.line_total_decimals");
            }
        }

        // 中身の complete は、行が1つ以上あり、すべての行に量と用法・日数があり、時点ごとの量の行は用法の時点がすべて揃っているときだけ true（MasterIndex.IsComplete と同じ）。
        // 投与総量の要る薬（注射・外用）の行に投与総量がない中身は、complete が true でも false でも受ける（#911 の前に揃った中身は true のまま残り、
        // その後に保存した中身は false になる。どちらも元の DB にありうる。確定・印刷は MasterIndex が改めて止める。3.4）。
        // 確定で止めることは Issue911FinalizeRecheckTests が、complete = true のまま投与総量のない下書きで確かめる。
        foreach (var content in contents.Values)
        {
            var contentLines = lines.Values.Where(l => l.Content == content.Id).ToList();
            var complete = contentLines.Count > 0 && contentLines.All(l => IsComplete(l, timed, usages));
            var totalsMissing = contentLines.Any(l => l.TotalAmount is null && TotalQuantityRules.IsRequired(routes.GetValueOrDefault((l.DrugRelease, l.DrugCode)) ?? ""));
            if (complete != content.Complete && !(complete && totalsMissing))
            {
                throw content.Row.Violation("complete", "orders.content_complete_mismatch");
            }
        }

        foreach (var version in versions.Values)
        {
            var versionLines = lines.Values.Where(l => l.Content == version.Content).ToList();

            // 確定した版の中身の各行の薬・用法は、行の指す版の中で使える（版の行は書き換えられないので、時刻によらない不変条件）。
            foreach (var line in versionLines)
            {
                if (!drugs[(line.DrugRelease, line.DrugCode)].Available)
                {
                    throw line.Row.Violation("drugCode", "orders.finalized_line_unavailable");
                }

                if (line.UsageRelease is { } ur && !usages[(ur, line.UsageCode!)].Available)
                {
                    throw line.Row.Violation("usageCode", "orders.finalized_line_unavailable");
                }
            }

            // 確定の acknowledgedNoteLines は、その中身の行の番号で、重なりがない（prescriptions.md 13節の22）。
            if (version.Acknowledged.Distinct().Count() != version.Acknowledged.Length)
            {
                throw version.Row.Violation("acknowledgedNoteLines", "value.duplicate");
            }

            if (version.Acknowledged.Any(n => versionLines.All(l => l.LineNo != n)))
            {
                throw version.Row.Violation("acknowledgedNoteLines", "orders.acknowledged_line_unknown");
            }
        }

        // 時刻の前後（どれも DB の時計の値で、通常の書き込みでは必ず成り立つ。15.5 の (B) の最後の行）。
        foreach (var content in contents.Values.Where(c => c.CreatedAt < prescriptions[c.Prescription].CreatedAt))
        {
            throw content.Row.Violation("createdAt", "orders.time_out_of_order");
        }

        foreach (var version in versions.Values)
        {
            if (version.FinalizedAt < prescriptions[version.Prescription].CreatedAt || version.FinalizedAt < contents[version.Content].CreatedAt)
            {
                throw version.Row.Violation("finalizedAt", "orders.time_out_of_order");
            }
        }

        foreach (var draft in drafts.Where(d => d.DiscardedAt is { } at && at < d.LastDraftedAt))
        {
            throw draft.Row.Violation("discardedAt", "orders.time_out_of_order");
        }

        // ---- 入れる（15.2 の入れる順）：処方ごとに 処方 → 中身 → 行 → 時点ごとの量 → 確定した版 → 下書き。処方は写した元が先に来る順 ----
        foreach (var rx in order)
        {
            await Exec("""
                INSERT INTO orders.prescription (id, tenant_id, patient_id, encounter_id, author, copied_from_version_id, created_at, create_request_id)
                VALUES (@id, @tenant, @patient, @encounter, @author, @copied, @at, @request)
                """, cancellationToken, ("id", rx.Id.Value), ("patient", rx.Patient.Value), ("encounter", rx.Encounter.Value), ("author", rx.Author.Value),
                ("copied", rx.CopiedFrom?.Value), ("at", rx.CreatedAt), ("request", rx.Row.Uuid("createRequestId")));

            var rxContents = contents.Values.Where(c => c.Prescription == rx.Id).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToList();
            foreach (var content in rxContents)
            {
                await Exec("""
                    INSERT INTO orders.prescription_content (id, tenant_id, prescription_id, patient_id, dispensing, complete, created_at, created_by)
                    VALUES (@id, @tenant, @rx, @patient, @dispensing, @complete, @at, @by)
                    """, cancellationToken, ("id", content.Id), ("rx", rx.Id.Value), ("patient", rx.Patient.Value), ("dispensing", content.Dispensing),
                    ("complete", content.Complete), ("at", content.CreatedAt), ("by", content.CreatedBy.Value));
            }

            foreach (var content in rxContents)
            {
                foreach (var line in lines.Values.Where(l => l.Content == content.Id).OrderBy(l => l.LineNo))
                {
                    // content_complete は中身の complete を写す列（複合の外部キーで一致を DB が確かめる。15.4）。
                    await Exec("""
                        INSERT INTO orders.prescription_line
                          (tenant_id, content_id, content_complete, line_no, drug_release_id, drug_code, drug_name, dose_mode, dose_amount, dose_unit, dose_substance,
                           dose_unit_decimals, dose_per, usage_release_id, usage_code, duration_kind, duration_value, note, total_amount, total_unit, total_unit_decimals)
                        VALUES (@tenant, @content, @complete, @line, @drugRelease, @drugCode, @drugName, @mode, @amount, @unit, @substance, @decimals, @per,
                                @usageRelease, @usageCode, @durationKind, @durationValue, @note, @totalAmount, @totalUnit, @totalDecimals)
                        """, cancellationToken, ("content", content.Id), ("complete", content.Complete), ("line", line.LineNo), ("drugRelease", line.DrugRelease),
                        ("drugCode", line.DrugCode), ("drugName", line.DrugName), ("mode", line.DoseMode), ("amount", line.DoseAmount), ("unit", line.DoseUnit),
                        ("substance", line.DoseSubstance), ("decimals", line.DoseUnitDecimals), ("per", line.DosePer), ("usageRelease", line.UsageRelease),
                        ("usageCode", line.UsageCode), ("durationKind", line.DurationKind), ("durationValue", line.DurationValue), ("note", line.Note),
                        ("totalAmount", line.TotalAmount), ("totalUnit", line.TotalUnit), ("totalDecimals", line.TotalUnitDecimals));
                }

                foreach (var t in timed.Where(t => t.Content == content.Id).OrderBy(t => t.LineNo).ThenBy(t => t.Timing, StringComparer.Ordinal))
                {
                    // line_dose_mode・unit_decimals は行の dose_mode・dose_unit_decimals を写す列（15.4）。
                    var line = lines[(t.Content, t.LineNo)];
                    await Exec("""
                        INSERT INTO orders.prescription_line_timing_dose (tenant_id, content_id, line_no, line_dose_mode, unit_decimals, timing, amount)
                        VALUES (@tenant, @content, @line, @mode, @decimals, @timing, @amount)
                        """, cancellationToken, ("content", t.Content), ("line", t.LineNo), ("mode", line.DoseMode), ("decimals", line.DoseUnitDecimals),
                        ("timing", t.Timing), ("amount", t.Amount));
                }
            }

            foreach (var version in versions.Values.Where(v => v.Prescription == rx.Id).OrderBy(v => v.Number))
            {
                var row = version.Row;
                await Exec("""
                    INSERT INTO orders.prescription_version
                      (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason, content_id,
                       content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version, acknowledged_note_lines)
                    VALUES (@id, @tenant, @rx, @patient, @number, @supersedes, @supersedesNumber, @reason, @content, @complete, @author, @by, @at, @revision, @request, @demographics,
                            @acknowledged)
                    """, cancellationToken, ("id", version.Id.Value), ("rx", rx.Id.Value), ("patient", rx.Patient.Value), ("number", version.Number),
                    ("supersedes", row.NullableId<PrescriptionVersionId>("supersedesVersionId")?.Value), ("reason", row.NullableText("correctionReason")),
                    ("supersedesNumber", version.Number > 1 ? version.Number - 1 : null),
                    ("content", version.Content), ("complete", contents[version.Content].Complete), ("author", version.Author.Value), ("by", version.FinalizedBy.Value),
                    ("at", version.FinalizedAt), ("revision", row.Number32("finalizedFromRevision")), ("request", row.Uuid("finalizeRequestId")),
                    ("demographics", row.Number32("patientDemographicsVersion")), ("acknowledged", version.Acknowledged));
            }

            // 下書きは最後の状態の行をそのまま入れる（UPDATE は使わない。確定・破棄の印も入れたまま）。
            foreach (var draft in drafts.Where(d => d.Prescription == rx.Id).OrderBy(d => d.Number).ThenBy(d => d.Attempt))
            {
                await Exec("""
                    INSERT INTO orders.prescription_draft
                      (tenant_id, prescription_id, version_number, attempt_number, patient_id, author, content_id, revision, last_drafted_at, finalized_version_id,
                       discarded_at, discarded_by, base_version_id, base_version_number, correction_reason, create_request_id, created_at)
                    VALUES (@tenant, @rx, @number, @attempt, @patient, @author, @content, @revision, @drafted, @finalized, @discardedAt, @discardedBy,
                            @base, @baseNumber, @reason, @request, @created)
                    """, cancellationToken, ("rx", rx.Id.Value), ("number", draft.Number), ("attempt", (short)draft.Attempt), ("patient", rx.Patient.Value),
                    ("author", draft.Author.Value), ("content", draft.Content), ("revision", draft.Revision), ("drafted", draft.LastDraftedAt),
                    ("finalized", draft.Finalized?.Value), ("discardedAt", draft.DiscardedAt), ("discardedBy", draft.DiscardedBy?.Value), ("base", draft.Base?.Value),
                    ("baseNumber", draft.Base is null ? null : draft.Number - 1), ("reason", draft.CorrectionReason), ("request", draft.CreateRequestId),
                    ("created", draft.CreatedAt));
            }

            // 取消は版・下書きの後（DB のトリガーは、取消の後に版・下書きが入る書き出しを拒む。15.10）。
            if (cancellations.TryGetValue(rx.Id, out var cancelled))
            {
                await Exec("""
                    INSERT INTO orders.prescription_cancellation (tenant_id, prescription_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason,
                        cancelled_by, cancelled_at, cancel_request_id)
                    VALUES (@tenant, @rx, @patient, @author, @version, @number, @cause, @reason, @by, @at, @request)
                    """, cancellationToken, ("rx", rx.Id.Value), ("patient", rx.Patient.Value), ("author", rx.Author.Value), ("version", cancelled.Version.Value),
                    ("number", cancelled.VersionNumber), ("cause", cancelled.Cause), ("reason", cancelled.Reason), ("by", cancelled.CancelledBy.Value),
                    ("at", cancelled.CancelledAt), ("request", cancelled.RequestId));
            }
        }

        await ImportDiseasesAsync(reader, releases, cancellationToken);
        await ImportLabAsync(reader, releases, cancellationToken);
        await CheckRecordQuotationsAsync(reader, cancellationToken);
        await CheckRecordPrintsAsync(reader, cancellationToken);
        await ImportSettingsAsync(reader, cancellationToken);
        await ImportNutritionAsync(reader, cancellationToken);
        await ImportNextVisitGuidesAsync(reader, cancellationToken);
        await ImportSlipsAsync(reader, prescriptions, versions, cancellationToken);
    }

    /// <summary>
    /// 処方を入れる順：写した元の版の処方が先（写した元のつながりでの順序づけ。時刻の順に頼らない。15.2）。つながりに輪があれば拒む（orders.copy_cycle）。
    /// </summary>
    private static List<Rx> CopyOrder(Dictionary<PrescriptionId, Rx> prescriptions, Dictionary<PrescriptionVersionId, VersionIn> versions)
    {
        PrescriptionId? SourceOf(Rx rx) => rx.CopiedFrom is { } v ? versions[v].Prescription : null;
        var placed = new HashSet<PrescriptionId>();
        var result = new List<Rx>();
        var pending = prescriptions.Values.OrderBy(r => r.Id.Value).ToList();
        while (pending.Count > 0)
        {
            var ready = pending.Where(r => SourceOf(r) is not { } source || placed.Contains(source)).ToList();
            if (ready.Count == 0)
            {
                throw pending[0].Row.Violation("copiedFromVersionId", "orders.copy_cycle");
            }

            foreach (var rx in ready)
            {
                placed.Add(rx.Id);
                result.Add(rx);
                pending.Remove(rx);
            }
        }

        return result;
    }

    private static bool IsComplete(LineIn line, List<TimedIn> timed, Dictionary<(Guid Release, string Code), (string[] Timings, bool Available)> usages)
    {
        if (line.DoseMode is null || line.UsageCode is null || line.DurationValue is null)
        {
            return false;
        }

        if (line.DoseMode == "per_timing")
        {
            var timings = timed.Where(t => t.Content == line.Content && t.LineNo == line.LineNo).Select(t => t.Timing).ToHashSet(StringComparer.Ordinal);
            return line.UsageRelease is { } ur && usages.TryGetValue((ur, line.UsageCode), out var usage)
                && timings.Count > 0 && usage.Timings.Length > 0 && timings.SetEquals(usage.Timings);
        }

        return true;
    }

    private async Task<Dictionary<(string Kind, string Source, string Version), Guid>> ReleasesAsync(CancellationToken cancellationToken)
    {
        var result = new Dictionary<(string, string, string), Guid>();
        await using var command = PortableSql.Command(unitOfWork, tenantContext, "SELECT kind, source, version, id FROM orders.master_release WHERE tenant_id = @tenant");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[(reader.GetString(0), reader.GetString(1), reader.GetString(2))] = reader.GetGuid(3);
        }

        return result;
    }

    private async Task<(Dictionary<(Guid Release, string Code), (string Name, bool Available)> Drugs, Dictionary<(Guid Release, string Code), (string[] Timings, bool Available)> Usages)>
        MasterRowsAsync(CancellationToken cancellationToken)
    {
        var drugs = new Dictionary<(Guid, string), (string, bool)>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext, "SELECT release_id, code, name, available FROM orders.drug WHERE tenant_id = @tenant"))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                drugs[(reader.GetGuid(0), reader.GetString(1))] = (reader.GetString(2), reader.GetBoolean(3));
            }
        }

        var usages = new Dictionary<(Guid, string), (string[], bool)>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext, "SELECT release_id, code, timings, available FROM orders.usage WHERE tenant_id = @tenant"))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                usages[(reader.GetGuid(0), reader.GetString(1))] = (reader.GetFieldValue<string[]>(2), reader.GetBoolean(3));
            }
        }

        return (drugs, usages);
    }

    /// <summary>取り込み先に読み込んだ版の薬の投与経路と、投与総量の単位 (版, 薬, 単位, 桁)（prescription-slips.md 5.2・13節）。</summary>
    private async Task<(Dictionary<(Guid Release, string Code), string> Routes, HashSet<(Guid Release, string Drug, string Unit, short Decimals)> TotalUnits)>
        TotalMasterRowsAsync(CancellationToken cancellationToken)
    {
        var routes = new Dictionary<(Guid, string), string>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext, "SELECT release_id, code, route FROM orders.drug WHERE tenant_id = @tenant"))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                routes[(reader.GetGuid(0), reader.GetString(1))] = reader.GetString(2);
            }
        }

        var totals = new HashSet<(Guid, string, string, short)>();
        await using (var command = PortableSql.Command(unitOfWork, tenantContext,
                         "SELECT release_id, drug_code, unit_code, decimals FROM orders.drug_total_unit WHERE tenant_id = @tenant"))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                totals.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetInt16(3)));
            }
        }

        return (routes, totals);
    }

    /// <summary>
    /// 量（numeric(14,4)）。小数点以下4桁の10進の文字列を、量の専用の型（<see cref="DoseAmount"/> と同じ範囲・桁）に読んでから入れる（15.4）。
    /// JSON の数で書かれた量・形の違う文字列は value.invalid（読み手が2進の浮動小数に丸めうるため受けない）。
    /// </summary>
    private static decimal? Amount(PortableRow row, string field)
    {
        decimal? value;
        try
        {
            value = row.NullableDecimal4(field);
        }
        catch (PortableImportException ex) when (ex.Rule is "value.not_text" or "value.not_decimal")
        {
            throw row.Violation(field, "value.invalid");
        }

        if (value is not { } v)
        {
            return null;
        }

        return DoseAmount.TryCreate(v, 4, out var amount) ? amount.Value : throw row.Violation(field, "value.out_of_range");
    }

    private static short? NullableNumber16(PortableRow row, string field) => row.IsNull(field) ? null : row.Number16(field);

    private static int FormatVersionOf(IPortableReader reader) =>
        reader.ManifestEntry("formatVersion") is JsonValue v && v.TryGetValue<int>(out var version) ? version : PortableFolderReader.CurrentVersion;

    private Task Write(IPortableWriter writer, PortableItemType itemType, string sql, CancellationToken cancellationToken) =>
        PortableSql.WriteAsync(unitOfWork, tenantContext, writer, itemType, sql, cancellationToken);

    private Task Exec(string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        PortableSql.ExecuteAsync(unitOfWork, tenantContext, sql, cancellationToken, parameters);
}
