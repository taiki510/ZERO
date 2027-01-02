using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Zero.Kernel.Chain;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Audit;

/// <summary>
/// 操作の種類（docs/specs/audit-integrity-chain.md 3.1節の action、#86 で決めた一覧は同 12節）。安定した英字の符号で、数値にしない。
/// どの連鎖（audit・auth）に入るかは種類ごとに固定する。業務のモジュールはここに種類を足して使う（足したら 12節の一覧も直す）。
/// 一覧は DB の CHECK 制約にしない（種類は増え続け、古い符号も検証のために読めなければならないため。12節）。
/// </summary>
public sealed partial class AuditAction
{
    private static readonly List<AuditAction> Defined = [];

    private AuditAction(string code, ChainKind chain, bool requiresPatient, bool requiresPurpose)
    {
        Code = code;
        Chain = chain;
        RequiresPatient = requiresPatient;
        RequiresPurpose = requiresPurpose;
    }

    public string Code { get; }

    /// <summary>入る連鎖（audit か auth）。</summary>
    public ChainKind Chain { get; }

    /// <summary>対象の患者IDを必ず持つ（業務の操作）。</summary>
    public bool RequiresPatient { get; }

    /// <summary>出力の目的を必ず持つ（REQ-704 の5）。</summary>
    public bool RequiresPurpose { get; }

    public static IReadOnlyList<AuditAction> All => Defined;

    public static AuditAction? Find(string? code) => Defined.Find(a => string.Equals(a.Code, code, StringComparison.Ordinal));

    public override string ToString() => Code;

    /// <summary>検索の条件に使う符号の形（記録にある古い符号も探せるよう、一覧に限らず形だけを確かめる）。</summary>
    public static bool IsWellFormedCode(string? code) => code is { Length: <= 100 } && CodePattern().IsMatch(code);

    private static AuditAction Define(string code, ChainKind chain, bool requiresPatient = false, bool requiresPurpose = false)
    {
        if (!CodePattern().IsMatch(code) || Find(code) is not null)
        {
            throw new InvalidOperationException($"操作の種類の符号が不正か重なっています：{code}");
        }

        var action = new AuditAction(code, chain, requiresPatient, requiresPurpose);
        Defined.Add(action);
        return action;
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$")]
    private static partial Regex CodePattern();

    // フィールドの順は定義の順（静的フィールドは書いた順に初期化される）。Defined は上に置く。

    // ---- 患者の記録の閲覧・業務の操作（REQ-704 の1、REQ-702、NFR-016 の2。audit の連鎖） ----
    public static readonly AuditAction PatientViewed = Define("patient.viewed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientViewedWithoutAppointment = Define("patient.viewed_without_appointment", ChainKind.Audit, requiresPatient: true);
    // 患者の登録・検索・訂正・同一人物の疑いの印（#87、docs/specs/patients.md 8節）。patient.searched は患者IDを持たない。
    public static readonly AuditAction PatientRegistered = Define("patient.registered", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientDemographicsCorrected = Define("patient.demographics_corrected", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientCorrectionReviewAcknowledged = Define("patient.correction_review_acknowledged", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientIdentityLinkAdded = Define("patient.identity_link_added", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientIdentityLinkRemoved = Define("patient.identity_link_removed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientSearched = Define("patient.searched", ChainKind.Audit);
    // アレルギー・既往歴・他院の処方薬（#89、docs/specs/patient-background.md 9節）。患者IDは書いた行・読んだ行の値から取る。
    // 原因・症状・病名・薬名・理由・出どころ・区分は入れない（REQ-704 の2）。linked_allergy_checked の患者IDは相手の患者。
    public static readonly AuditAction PatientBackgroundEntryCreated = Define("patient.background_entry_created", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientBackgroundEntryCorrected = Define("patient.background_entry_corrected", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientBackgroundEntryRetracted = Define("patient.background_entry_retracted", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientBackgroundEntryReconfirmed = Define("patient.background_entry_reconfirmed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientBackgroundEntryDiscontinued = Define("patient.background_entry_discontinued", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientBackgroundNoneConfirmed = Define("patient.background_none_confirmed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientBackgroundNoneReconfirmed = Define("patient.background_none_reconfirmed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientLinkedAllergyChecked = Define("patient.linked_allergy_checked", ChainKind.Audit, requiresPatient: true);
    // 保険の記録（#90、docs/specs/insurance.md 7.3節）。患者IDは書いた行・読んだ行の値から取る（patient-mismatch の拒否だけはパスの患者）。
    // 保険者番号・記号・番号・受給者番号・理由は入れない（REQ-704 の2）。
    public static readonly AuditAction PatientInsuranceRecorded = Define("patient.insurance_recorded", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientInsuranceUpdated = Define("patient.insurance_updated", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientInsuranceRetracted = Define("patient.insurance_retracted", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientInsuranceVerified = Define("patient.insurance_verified", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PatientInsuranceReviewAcknowledged = Define("patient.insurance_review_acknowledged", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction RecordCreated = Define("record.created", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction RecordUpdated = Define("record.updated", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction RecordConfirmed = Define("record.confirmed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction RecordCorrected = Define("record.corrected", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction RecordCancelled = Define("record.cancelled", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction OrderConfirmed = Define("order.confirmed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PrescriptionPrinted = Define("prescription.printed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction BillingSent = Define("billing.sent", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ResultLinked = Define("result.linked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction OutputPrinted = Define("output.printed", ChainKind.Audit, requiresPatient: true, requiresPurpose: true);
    public static readonly AuditAction DataExported = Define("data.exported", ChainKind.Audit, requiresPatient: true, requiresPurpose: true);

    // 受付（#244、docs/specs/visit-flow.md 8節）。患者IDは、書いた行・読んだ行が属する患者の値から取る。reception.list_viewed は患者IDを持たない。
    public static readonly AuditAction ReceptionEncounterCreated = Define("reception.encounter_created", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ReceptionEncounterCancelled = Define("reception.encounter_cancelled", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ReceptionStatusChanged = Define("reception.status_changed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ReceptionListViewed = Define("reception.list_viewed", ChainKind.Audit);

    // 受付一覧の残り（#545、docs/specs/reception-list-remaining.md 8.2節）。理由・表示名は入れない（遷移の行・設定の変更の記録に残る）。
    public static readonly AuditAction ReceptionStatusReverted = Define("reception.status_reverted", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ReceptionStatusHistoryViewed = Define("reception.status_history_viewed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ReceptionListRefreshed = Define("reception.list_refreshed", ChainKind.Audit);

    // 受付の保険の選択と資格確認（#530、docs/specs/reception-insurance.md 7.2節）。保険者番号・記号・番号、保険の ID の並びは入れない（中身は対象の行から辿る）。
    public static readonly AuditAction ReceptionInsuranceSelected = Define("reception.insurance_selected", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ReceptionEligibilityChecked = Define("reception.eligibility_checked", ChainKind.Audit, requiresPatient: true);

    // 予約（#345、docs/specs/appointments.md 8.2節）。患者IDは予約の行から取る。メモ・理由の文は入れない（8.3節）。
    // appointment_created は、作成の応答が患者の識別情報を返すので閲覧の記録を兼ねる（8.1節）。appointment_list_viewed は患者IDを持たない。
    public static readonly AuditAction ReceptionAppointmentCreated = Define("reception.appointment_created", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ReceptionAppointmentChanged = Define("reception.appointment_changed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ReceptionAppointmentStatusChanged = Define("reception.appointment_status_changed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ReceptionAppointmentListViewed = Define("reception.appointment_list_viewed", ChainKind.Audit);
    public static readonly AuditAction ReceptionAppointmentViewed = Define("reception.appointment_viewed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction ReceptionPatientAppointmentsViewed = Define("reception.patient_appointments_viewed", ChainKind.Audit, requiresPatient: true);

    // 予約と受付の食い違い（#368、appointments.md 6.4・6.5・8.2節）。受付の取消・記録の確定のときに予約が想定外の状態だった。予約は変えない。
    // 対象は予約。メモ・理由・取消の理由は入れない。
    public static readonly AuditAction ReceptionAppointmentInconsistencyDetected = Define("reception.appointment_inconsistency_detected", ChainKind.Audit, requiresPatient: true);

    // 診療録の下書きと確定（#245、docs/specs/visit-flow.md 8節）。患者IDは記録の行の値から取る。本文（4欄）は入れない（REQ-704 の2）。
    public static readonly AuditAction RecordDraftCreated = Define("record.draft_created", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction RecordDraftSaved = Define("record.draft_saved", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction RecordFinalized = Define("record.finalized", ChainKind.Audit, requiresPatient: true);

    // 記録の訂正・取消・下書きの破棄・書き直し（#422、docs/specs/record-corrections.md 8節）。患者IDは書いた行・読んだ行の患者から取る。理由・本文は入れない。
    // 訂正の確定は record.finalized と同じ符号（版の番号は対象の行から辿れる）。
    public static readonly AuditAction RecordCorrectionStarted = Define("record.correction_started", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction RecordVoided = Define("record.voided", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction RecordDraftDiscarded = Define("record.draft_discarded", ChainKind.Audit, requiresPatient: true);

    // 栄養指導の記録の既読と取消の確かめ（#538、docs/specs/nutrition-records.md 8節）。患者は記録の患者。対象は版（既読）・記録（取消の確かめ）。本文は入れない。
    public static readonly AuditAction RecordNutritionReadMarked = Define("record.nutrition_read_marked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction RecordNutritionVoidAcknowledged = Define("record.nutrition_void_acknowledged", ChainKind.Audit, requiresPatient: true);

    // 栄養指導の記録の未読の一覧を読んだ（6.7、patients.md 5節の表の行）。複数の患者を出すので患者を持たない（lab_reviews.pending_viewed と同じ）。
    public static readonly AuditAction RecordNutritionUnreadViewed = Define("record.nutrition_unread_viewed", ChainKind.Audit);

    // 確定していない記録の一覧を読んだ（#1599、docs/specs/unfinalized-records.md 8節）。複数の患者を出すので患者を持たない。管理者が全職員の分を読んだことを、医師・管理栄養士の毎日の読みから分けて探せるよう、符号を2つにする。
    public static readonly AuditAction RecordUnfinalizedViewed = Define("record.unfinalized_viewed", ChainKind.Audit);
    public static readonly AuditAction RecordUnfinalizedAllViewed = Define("record.unfinalized_all_viewed", ChainKind.Audit);

    /// <summary>確定した記録への追記の下書きを作った（#548、docs/specs/record-addenda.md 8節）。患者は元の記録の患者（＝追記の患者）、対象は追記の記録。本文は入れない。</summary>
    public static readonly AuditAction RecordAddendumCreated = Define("record.addendum_created", ChainKind.Audit, requiresPatient: true);

    // O欄への引用で、出所が記録の患者の値でない・開いている患者と記録の患者が違う・出所の種類の読みの操作がない（拒否だけ。#535、docs/specs/record-quotations.md 8節）。
    // 送られた出所の ID・出所の患者は入れない。
    public static readonly AuditAction RecordQuotationDenied = Define("record.quotation_denied", ChainKind.Audit, requiresPatient: true);

    /// <summary>書き直しで、写す元の患者の記録が別の患者の下書きに写された（写す元の患者の側から辿れるように。対象は写す元の記録）。</summary>
    public static readonly AuditAction RecordRewriteSourceCopied = Define("record.rewrite_source_copied", ChainKind.Audit, requiresPatient: true);

    /// <summary>書き直しの候補の一覧（返した候補の患者ごとに1行。0件なら患者なしの1行）。</summary>
    public static readonly AuditAction RecordRewriteSourcesListed = Define("record.rewrite_sources_listed", ChainKind.Audit);

    // 予診の記録・訂正・取消と測定の項目の変更（#531、docs/specs/preinterview.md 8節）。患者IDは書いた行の患者。値・聞き取り・理由は入れない（REQ-704 の2）。
    public static readonly AuditAction PreinterviewRecorded = Define("preinterview.recorded", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PreinterviewCorrected = Define("preinterview.corrected", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PreinterviewVoided = Define("preinterview.voided", ChainKind.Audit, requiresPatient: true);

    /// <summary>測定の項目の作成・変更（対象は records.measurement_item_change の行。患者IDなし）。</summary>
    public static readonly AuditAction MeasurementItemChanged = Define("measurement_item.changed", ChainKind.Audit);

    /// <summary>診療科の追加・変更（対象は reception.department_change の行。患者IDなし。#1635）。</summary>
    public static readonly AuditAction DepartmentChanged = Define("department.changed", ChainKind.Audit);

    // 問診の取り込みと確認（#546、docs/specs/questionnaire-intake.md 8節）。入力・理由・画像の中身・拒否の符号は入れない（REQ-704 の2）。
    public static readonly AuditAction QuestionnaireCreated = Define("questionnaire.created", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction QuestionnaireImageAttached = Define("questionnaire.image_attached", ChainKind.Audit, requiresPatient: true);

    /// <summary>画像の受け取りの拒否（形式・大きさ・構造）。この時点では問診の実在も医療機関も確かめていないので、患者IDを入れない。対象はパスの問診。</summary>
    public static readonly AuditAction QuestionnaireImageRejected = Define("questionnaire.image_rejected", ChainKind.Audit);
    public static readonly AuditAction QuestionnaireEntrySaved = Define("questionnaire.entry_saved", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction QuestionnaireConfirmed = Define("questionnaire.confirmed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction QuestionnaireImageRemoved = Define("questionnaire.image_removed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction QuestionnaireUnlinked = Define("questionnaire.unlinked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction QuestionnaireLinked = Define("questionnaire.linked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction QuestionnaireImageViewed = Define("questionnaire.image_viewed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction QuestionnaireImageTransferred = Define("questionnaire.image_transferred", ChainKind.Audit, requiresPatient: true);

    /// <summary>結び付いていない問診（持ち主のない申告）を読んだ。患者IDなし、対象は問診。</summary>
    public static readonly AuditAction QuestionnaireUnlinkedViewed = Define("questionnaire.unlinked_viewed", ChainKind.Audit);

    /// <summary>別の患者のものとして取り除いた画像（移す先を待つ画像）を読んだ。患者IDなし、対象は画像。</summary>
    public static readonly AuditAction QuestionnaireMisfiledImageViewed = Define("questionnaire.misfiled_image_viewed", ChainKind.Audit);

    /// <summary>問診の項目の作成・変更（対象は reception.questionnaire_item_change の行。患者IDなし）。</summary>
    public static readonly AuditAction QuestionnaireItemChanged = Define("questionnaire_item.changed", ChainKind.Audit);

    // 処方の下書き・確定・破棄（#421、docs/specs/prescriptions.md 8節）。患者IDは処方の行の値から取る。薬の名前・量・補足は入れない。
    public static readonly AuditAction PrescriptionDraftCreated = Define("prescription.draft_created", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PrescriptionDraftSaved = Define("prescription.draft_saved", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PrescriptionFinalized = Define("prescription.finalized", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PrescriptionDraftDiscarded = Define("prescription.draft_discarded", ChainKind.Audit, requiresPatient: true);

    // 処方の訂正の開始・取消（#540、docs/specs/prescriptions.md 15.11）。訂正の確定は prescription.finalized と同じ符号。理由・区分・薬は入れない。
    public static readonly AuditAction PrescriptionCorrectionStarted = Define("prescription.correction_started", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PrescriptionCancelled = Define("prescription.cancelled", ChainKind.Audit, requiresPatient: true);

    // 処方箋の交付・始末・出さないの記録と、日をまたぐ一覧（#541、docs/specs/prescription-slips.md 9.2）。発行は prescription.printed（上）。対象は発行（出さないの記録は処方の版）。
    // 患者IDは処方の行の値から取る。薬名・量・保険の番号・再発行の理由・補足は入れない。版の ID・第N回・区分は対象の行から辿れる。
    // 一覧の読みは医療機関全体の複数の患者を出すので患者を持たない（lab_reviews.pending_viewed と同じ）。
    public static readonly AuditAction PrescriptionSlipHandedOver = Define("prescription.slip_handed_over", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PrescriptionSlipSettled = Define("prescription.slip_settled", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PrescriptionSlipWaived = Define("prescription.slip_waived", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction PrescriptionSlipAttentionViewed = Define("prescription.slip_attention_viewed", ChainKind.Audit);

    // 検査の指示（#532、docs/specs/lab-orders-and-nutrition-requests.md 8節）。患者IDは指示の行の値から取る。検査の名前・取消の理由は入れない。
    public static readonly AuditAction LabOrderDraftCreated = Define("lab_order.draft_created", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabOrderDraftSaved = Define("lab_order.draft_saved", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabOrderFinalized = Define("lab_order.finalized", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabOrderDraftDiscarded = Define("lab_order.draft_discarded", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabOrderCancelled = Define("lab_order.cancelled", ChainKind.Audit, requiresPatient: true);

    // 栄養指導の依頼（#537、docs/specs/lab-orders-and-nutrition-requests.md 8節）。患者IDは依頼の行の値から取る。依頼の文字・取消の理由は入れない。
    public static readonly AuditAction NutritionRequestDraftCreated = Define("nutrition_request.draft_created", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction NutritionRequestDraftSaved = Define("nutrition_request.draft_saved", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction NutritionRequestFinalized = Define("nutrition_request.finalized", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction NutritionRequestDraftDiscarded = Define("nutrition_request.draft_discarded", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction NutritionRequestCancelled = Define("nutrition_request.cancelled", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction NutritionRequestAccepted = Define("nutrition_request.accepted", ChainKind.Audit, requiresPatient: true);

    /// <summary>受け付けた後に取消した依頼の取消を、管理栄養士が確かめた（#538、nutrition-records.md 6.8）。患者は依頼の患者、対象は依頼。</summary>
    public static readonly AuditAction NutritionRequestCancellationAcknowledged = Define("nutrition_request.cancellation_acknowledged", ChainKind.Audit, requiresPatient: true);

    /// <summary>管理栄養士の一覧を読んだ（#960。患者IDなし。一覧の単位の記録で、reception.appointment_list_viewed と同じ形）。患者ごとの patient.viewed は別に残る。</summary>
    public static readonly AuditAction NutritionRequestWorklistViewed = Define("nutrition_request.worklist_viewed", ChainKind.Audit);

    // 文書（#550、docs/specs/documents.md 9.2節）。患者IDは文書の行から取る。文書の中身・理由・出所の患者のIDは入れない。
    // DocumentSourceDenied（拒否）：別の患者の値・写した元を送った、画面が開いている患者・受付が文書の行と違う（読みと書き込み）。
    public static readonly AuditAction DocumentDraftCreated = Define("document.draft_created", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentDraftSaved = Define("document.draft_saved", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentDraftDiscarded = Define("document.draft_discarded", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentPreviousCopied = Define("document.previous_copied", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentFinalized = Define("document.finalized", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentCorrectionStarted = Define("document.correction_started", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentCancelled = Define("document.cancelled", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentNoticesAcknowledged = Define("document.notices_acknowledged", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentSourceDenied = Define("document.source_denied", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentTemplateSaved = Define("document.template_saved", ChainKind.Audit);

    // 印刷・交付（#550 の C）。DocumentPrinted は渡すための印刷だけで、写しは OutputPrinted（目的つき）。どの版を渡したかは交付の行からたどる。
    public static readonly AuditAction DocumentPrinted = Define("document.printed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentHandedOver = Define("document.handed_over", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DocumentHandoverMethodSaved = Define("document.handover_method_saved", ChainKind.Audit);

    // 次回の目安（#539、docs/specs/next-visit-guide.md 8.2節）。患者IDは目安の行（受付から写した値）から取る。メモ・取り除きの理由は入れない。
    public static readonly AuditAction NextVisitGuideRecorded = Define("next_visit_guide.recorded", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction NextVisitGuideRemoved = Define("next_visit_guide.removed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction NextVisitGuideViewed = Define("next_visit_guide.viewed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction NextVisitGuideUnbookedListViewed = Define("next_visit_guide.unbooked_list_viewed", ChainKind.Audit);

    // 医療機関の届け出た情報の版の記録（#910、docs/specs/prescription-slips.md 9.2）。患者を持たない。対象は版の行。名称・所在地・電話などの値は入れない。
    public static readonly AuditAction FacilityProfileRecorded = Define("facility.profile_recorded", ChainKind.Audit);

    // 記録のひな形（#547、docs/specs/record-templates.md 8節）。患者を持たない。対象はひな形。名前・中身は入れない（REQ-704 の2）。
    public static readonly AuditAction RecordTemplateCreated = Define("record_template.created", ChainKind.Audit);
    public static readonly AuditAction RecordTemplateUpdated = Define("record_template.updated", ChainKind.Audit);

    // 検査のセット（#532、8節）。患者を持たない。対象はセット（名前・項目はセットの行にある）。
    public static readonly AuditAction LabSetCreated = Define("lab_set.created", ChainKind.Audit);
    public static readonly AuditAction LabSetUpdated = Define("lab_set.updated", ChainKind.Audit);

    // 検査結果の取り込みと照合（#533、docs/specs/lab-results-import.md 8節）。ファイルの名前・結果の側の氏名・値・理由の文字は入れない。
    // 拒否（import_rejected）は、拒否の符号・行・欄を残した orders.lab_result_import_rejection の行を対象として指す。
    // 取り込み・拒否・同じファイル・一覧の読みは患者を持たない（照合できなかった報告は患者に結び付いていない）。結び付け・取消は結び付けの患者を持つ。
    public static readonly AuditAction LabResultImported = Define("lab_result.imported", ChainKind.Audit);
    public static readonly AuditAction LabResultImportRejected = Define("lab_result.import_rejected", ChainKind.Audit);
    public static readonly AuditAction LabResultImportDuplicate = Define("lab_result.import_duplicate", ChainKind.Audit);
    public static readonly AuditAction LabReportAutoLinked = Define("lab_report.auto_linked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabReportLinked = Define("lab_report.linked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabReportUnlinked = Define("lab_report.unlinked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabReportsUnmatchedViewed = Define("lab_reports.unmatched_viewed", ChainKind.Audit);

    /// <summary>生きている結び付けのない報告（一度も結び付いていない・取り消した後）を読んだ。患者IDなし、対象は報告（#1092。questionnaire.unlinked_viewed と同じ形）。</summary>
    public static readonly AuditAction LabReportUnlinkedViewed = Define("lab_report.unlinked_viewed", ChainKind.Audit);

    // 検査結果の確認（#534、docs/specs/lab-results-review.md 8節）。対象は報告。値・氏名・理由の文字は入れない。
    // 訂正は、生きている結び付けがあるときだけ患者を持つ（照合できなかった報告の訂正もある）。未確認の一覧の読みは複数の患者を出すので患者を持たない。
    public static readonly AuditAction LabReportReviewed = Define("lab_report.reviewed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabReportCorrected = Define("lab_report.corrected", ChainKind.Audit);
    public static readonly AuditAction LabReportUnlinkNoticeAcked = Define("lab_report.unlink_notice_acked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabReportBlockedCorrectionAcked = Define("lab_report.blocked_correction_acked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabReviewsPendingViewed = Define("lab_reviews.pending_viewed", ChainKind.Audit);
    public static readonly AuditAction LabResultSourceCreated = Define("lab_result_source.created", ChainKind.Audit);
    public static readonly AuditAction LabResultSourceUpdated = Define("lab_result_source.updated", ChainKind.Audit);
    // 検査結果への対応（#536、docs/specs/lab-result-followups.md 8節）。対象は指示。メモ・記録のメモ・理由・方法・結果の文字は入れない（5節の追記だけの表に残る）。
    // 一覧の読みは複数の患者を出すので患者を持たない。種類の登録・変更は患者を持たない。
    public static readonly AuditAction LabFollowUpInstructed = Define("lab_followup.instructed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabFollowUpCompleted = Define("lab_followup.completed", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabFollowUpActionRecorded = Define("lab_followup.action_recorded", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabFollowUpActionRetracted = Define("lab_followup.action_retracted", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabFollowUpWithdrawn = Define("lab_followup.withdrawn", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabFollowUpCorrectionAcked = Define("lab_followup.correction_acked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabFollowUpBlockedCorrectionAcked = Define("lab_followup.blocked_correction_acked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabFollowUpUnlinkAcked = Define("lab_followup.unlink_acked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction LabFollowUpsViewed = Define("lab_followups.viewed", ChainKind.Audit);
    public static readonly AuditAction LabFollowUpKindCreated = Define("lab_followup_kind.created", ChainKind.Audit);
    public static readonly AuditAction LabFollowUpKindUpdated = Define("lab_followup_kind.updated", ChainKind.Audit);

    // 病名の確定（#466、docs/specs/diseases.md 8節）。患者IDは病名の行・受付の値から取る。病名・修飾語・日付・訂正の理由は入れない。
    public static readonly AuditAction DiseaseAdded = Define("disease.added", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction DiseaseVersionFinalized = Define("disease.version_finalized", ChainKind.Audit, requiresPatient: true);

    /// <summary>病名の取消（#470、diseases.md 15.8）。対象は病名（取消した版と区分は取消の行から辿れる）。病名・理由は入れない。</summary>
    public static readonly AuditAction DiseaseCancelled = Define("disease.cancelled", ChainKind.Audit, requiresPatient: true);

    /// <summary>病名の取り違えの未遂（本文の患者・受付・前提の版が、受付・病名と合わない。書く操作と版の履歴の口。8節）。患者は受付か病名の行の値。</summary>
    public static readonly AuditAction DiseaseContextMismatch = Define("disease.context_mismatch", ChainKind.Audit, requiresPatient: true);

    // 会計連携（#246、docs/specs/visit-flow.md 8節）。患者IDは対応・送信の行の値から取る。レセコンの患者番号・送った内容・相手の応答は入れない（REQ-704 の2）。
    public static readonly AuditAction BillingLinkPatientLinked = Define("billing_link.patient_linked", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction BillingLinkAttemptStarted = Define("billing_link.attempt_started", ChainKind.Audit, requiresPatient: true);
    public static readonly AuditAction BillingLinkAttemptFinished = Define("billing_link.attempt_finished", ChainKind.Audit, requiresPatient: true);
    // 医師・診療科の対応表（#427、docs/specs/billing-link-m3.md 6.1）。患者を持たない。対象は足した対応の記録（対象の職員・診療科、符号、付け替えの理由は記録の行にある）。
    public static readonly AuditAction BillingLinkPhysicianLinked = Define("billing_link.physician_linked", ChainKind.Audit);
    public static readonly AuditAction BillingLinkDepartmentLinked = Define("billing_link.department_linked", ChainKind.Audit);
    // 受付の結び付け（#429、docs/specs/billing-link-m3.md 6.2・6.4）。患者IDは結び付けた ZERO の受付の患者。レセコンの患者番号・氏名カナ・生年月日は入れない。
    public static readonly AuditAction BillingLinkReceiptVisitLinked = Define("billing_link.receipt_visit_linked", ChainKind.Audit, requiresPatient: true);
    /// <summary>レセコンの受付の患者の識別情報が ZERO の患者と合わない・比べられないので止めた（誤った患者の対応を管理者が見つける手がかり。6.4）。</summary>
    public static readonly AuditAction BillingLinkReceiptIdentityMismatch = Define("billing_link.receipt_identity_mismatch", ChainKind.Audit, requiresPatient: true);
    /// <summary>受理・一致した照会を書くときに、ZERO の受付の側にすでに結び付けがあった（結び付けを足さず「不明」にした。6.2）。</summary>
    public static readonly AuditAction BillingLinkVisitLinkConflict = Define("billing_link.visit_link_conflict", ChainKind.Audit, requiresPatient: true);
    /// <summary>レセコンの受付の一覧を見た（示した ZERO の患者ごとに1行。対応のない行は件数の1行。6.4）。</summary>
    public static readonly AuditAction BillingLinkReceiptVisitsListed = Define("billing_link.receipt_visits_listed", ChainKind.Audit);
    /// <summary>台帳とレセコンを照合した（#432、billing-link-m3.md 13.5）。行に出た ZERO の患者ごとに1行と、患者なしの1行。対象は照合の実行。</summary>
    public static readonly AuditAction BillingLinkReconciled = Define("billing_link.reconciled", ChainKind.Audit);
    /// <summary>
    /// 医師の確定と同時の送信の仕事を作った（#434、billing-automation.md 8.3 の2）。背景の処理が書くので操作した者は system。患者IDはその受付の患者。対象は仕事の行。
    /// </summary>
    public static readonly AuditAction BillingLinkAutoSendRequested = Define("billing_link.auto_send_requested", ChainKind.Audit, requiresPatient: true);
    /// <summary>照合の結果を開いた（#432、13.5）。行に出た ZERO の患者ごとに1行と、患者なしの1行。対象は照合の実行。</summary>
    public static readonly AuditAction BillingLinkReconciliationViewed = Define("billing_link.reconciliation_viewed", ChainKind.Audit);
    // 中途データ（#430、docs/specs/billing-medical-data.md 6.1・6.6）。患者IDは送信の行の患者。明細の中身（薬の名前・量）・相手の識別子は入れない。
    /// <summary>中途データの送信の行を足した（対象は送信。明細の件数は台帳の行にある）。</summary>
    public static readonly AuditAction BillingLinkMedicalDataSubmitted = Define("billing_link.medical_data_submitted", ChainKind.Audit, requiresPatient: true);
    /// <summary>「会計待ち」の印を付けようとした（試みごとに1行。結果は印の記録の行にある）。</summary>
    public static readonly AuditAction BillingLinkAwaitingBillingMarkTried = Define("billing_link.awaiting_billing_mark_tried", ChainKind.Audit, requiresPatient: true);
    /// <summary>中途データの削除を送り始めた（billing-link-m3.md 12.4。#431）。対象は削除の送信。</summary>
    public static readonly AuditAction BillingLinkMedicalDataDeletionRequested = Define("billing_link.medical_data_deletion_requested", ChainKind.Audit, requiresPatient: true);
    /// <summary>「レセコンで直した」・「レセコンで受付を取り消した」を記録した（12.5）。対象は記録の行。メモは載せない。</summary>
    public static readonly AuditAction BillingLinkManualResolutionRecorded = Define("billing_link.manual_resolution_recorded", ChainKind.Audit, requiresPatient: true);
    /// <summary>レセコンの受付の取消を送り始めた（12.6）。対象は取消の送信。取消の理由は載せない。</summary>
    public static readonly AuditAction BillingLinkVisitCancellationRequested = Define("billing_link.visit_cancellation_requested", ChainKind.Audit, requiresPatient: true);
    // 会計の結果と「会計済み」（#542、billing-link-m3.md 14.4・14.6・14.9）。患者IDは受付の患者。レセコンの患者番号・伝票番号・金額は入れない。
    /// <summary>会計の結果を照会した（照会ごとに1行。対象は照会の行。照会そのものが金額を出す読みで、閲覧の記録を兼ねる）。</summary>
    public static readonly AuditAction BillingLinkSettlementInquired = Define("billing_link.settlement_inquired", ChainKind.Audit, requiresPatient: true);
    /// <summary>照会の応答が受付の患者と照らして合わなかった（共通の【患者の照合】の「拒んだことを残す」。対象は照会の行）。</summary>
    public static readonly AuditAction BillingLinkSettlementPatientMismatch = Define("billing_link.settlement_patient_mismatch", ChainKind.Audit, requiresPatient: true);
    /// <summary>受付を会計済みにした（対象は会計済みの記録）。拒んだ要求は denied で残す（対象は受付）。</summary>
    public static readonly AuditAction BillingLinkSettlementConfirmed = Define("billing_link.settlement_confirmed", ChainKind.Audit, requiresPatient: true);
    /// <summary>受付の会計の結果を読んだ（金額を出す読み。対象は受付）。</summary>
    public static readonly AuditAction BillingLinkSettlementViewed = Define("billing_link.settlement_viewed", ChainKind.Audit, requiresPatient: true);
    // 保険の組合せ番号の対応（#611、docs/specs/insurance.md 9節）。患者IDは対応の行の患者。組合せ番号・保険者番号・記号・番号・受給者番号は入れない。
    /// <summary>レセコンの組合せ番号と保険の件・版の組を対応づけた（付け替えも1行。対象は足した対応の記録）。</summary>
    public static readonly AuditAction BillingLinkInsuranceCombinationLinked = Define("billing_link.insurance_combination_linked", ChainKind.Audit, requiresPatient: true);
    /// <summary>組合せ番号の対応を外した（対象は外した対応の記録。理由は外した記録の行にある）。</summary>
    public static readonly AuditAction BillingLinkInsuranceCombinationRemoved = Define("billing_link.insurance_combination_removed", ChainKind.Audit, requiresPatient: true);
    /// <summary>本文の患者とパスの患者が違う対応づけ・外す要求を拒んだ（共通の【患者の照合】の「拒んだことを残す」。患者はパスの患者）。</summary>
    public static readonly AuditAction BillingLinkInsuranceCombinationPatientMismatch = Define("billing_link.insurance_combination_patient_mismatch", ChainKind.Audit, requiresPatient: true);

    // 継続管理（診療支援層。#273、docs/specs/care-followup.md 8.4節）。監査の患者の欄は本体の患者IDなので、診療支援層の患者（連携元の患者の鍵）は入れない。
    // どれも患者IDを持たない種類にし、対象（作業・台帳・抽出の実行のID）から患者の鍵をたどる。氏名・電話番号・メモの本文・患者番号は入れない。
    public static readonly AuditAction CareTasksListed = Define("care.tasks_listed", ChainKind.Audit);
    public static readonly AuditAction CareMetricsViewed = Define("care.metrics_viewed", ChainKind.Audit);
    public static readonly AuditAction CareTaskViewed = Define("care.task_viewed", ChainKind.Audit);
    public static readonly AuditAction CareEnrollmentCreated = Define("care.enrollment_created", ChainKind.Audit);
    public static readonly AuditAction CareEnrollmentPrimaryStaffChanged = Define("care.enrollment_primary_staff_changed", ChainKind.Audit);
    public static readonly AuditAction CareEnrollmentEnded = Define("care.enrollment_ended", ChainKind.Audit);
    public static readonly AuditAction CareEnrollmentsSearched = Define("care.enrollments_searched", ChainKind.Audit);
    public static readonly AuditAction CareExtractionRun = Define("care.extraction_run", ChainKind.Audit);
    public static readonly AuditAction CareSourcePatientLookedUp = Define("care.source_patient_looked_up", ChainKind.Audit);
    public static readonly AuditAction CareTaskAssigned = Define("care.task_assigned", ChainKind.Audit);
    public static readonly AuditAction CareTaskHandedOff = Define("care.task_handed_off", ChainKind.Audit);
    public static readonly AuditAction CareContactRecorded = Define("care.contact_recorded", ChainKind.Audit);
    public static readonly AuditAction CareContactRetracted = Define("care.contact_retracted", ChainKind.Audit);
    public static readonly AuditAction CareTaskClosed = Define("care.task_closed", ChainKind.Audit);
    public static readonly AuditAction CareTaskCancelled = Define("care.task_cancelled", ChainKind.Audit);
    public static readonly AuditAction CarePatientMismatchRejected = Define("care.patient_mismatch_rejected", ChainKind.Audit);

    // 本体の標準 API の読み（#308、docs/specs/fhir-read-api.md 8.1節）。患者IDは読んだ患者・検索の patient の患者（いまの医療機関にいるときだけ）。
    // 対象・検索の引数・件数・名前空間・患者番号は入れない。拒んだ要求で患者がいまの医療機関にいないときは患者の欄を空にする（記録の差で他の医療機関の患者の有無を見せない）ので、
    // 患者を必須の種類にしない。成功の記録には、FhirApi が必ず患者を入れる（patient_searched の0件だけが患者なし）。
    public static readonly AuditAction FhirPatientRead = Define("fhir.patient_read", ChainKind.Audit);
    public static readonly AuditAction FhirPatientSearched = Define("fhir.patient_searched", ChainKind.Audit);
    public static readonly AuditAction FhirPatientCounted = Define("fhir.patient_counted", ChainKind.Audit); // 件数だけの患者の検索（#557、ADR-0062）。患者・検索の値・件数は入れない
    public static readonly AuditAction FhirAppointmentsSearched = Define("fhir.appointments_searched", ChainKind.Audit);
    public static readonly AuditAction FhirEncountersSearched = Define("fhir.encounters_searched", ChainKind.Audit);
    public static readonly AuditAction FhirServiceRequestsSearched = Define("fhir.service_requests_searched", ChainKind.Audit); // 検査の指示（#562、missed-lab-follow-up.md 4.3）
    public static readonly AuditAction FhirFollowUpRequestsSearched = Define("fhir.follow_up_requests_searched", ChainKind.Audit); // 次回の目安（#561、next-visit-follow-up.md 4.4。検査の指示と同じ ServiceRequest なので、種類で見分ける）
    public static readonly AuditAction FhirDiagnosticReportsSearched = Define("fhir.diagnostic_reports_searched", ChainKind.Audit); // 検査結果の有無（同）

    // ---- 監査ログそのものの操作（NFR-017 の2・3。audit の連鎖） ----
    public static readonly AuditAction AuditViewed = Define("audit.viewed", ChainKind.Audit);
    public static readonly AuditAction AuditExported = Define("audit.exported", ChainKind.Audit);
    public static readonly AuditAction AuditScreened = Define("audit.screened", ChainKind.Audit);
    public static readonly AuditAction ChainVerified = Define("audit.chain_verified", ChainKind.Audit);

    // ---- 認可・管理の操作（REQ-701 の3・5、NFR-016 の2、tenant-settings.md 5.1。audit の連鎖） ----
    public static readonly AuditAction AuthorizationDenied = Define("authorization.denied", ChainKind.Audit);
    public static readonly AuditAction StaffRolesChanged = Define("staff.roles_changed", ChainKind.Audit);
    // 職員の登録（#84 の実装C、docs/specs/staff-administration.md 13節）。対象は職員。氏名・利用者ID・理由は入れない。
    public static readonly AuditAction StaffRegistered = Define("staff.registered", ChainKind.Audit);
    // 職員・管理者権限の一覧の読みと、その CSV の出力（#84 の実装E、同13節。NFR-010 の3・4）。対象は医療機関。だれの行が入っていたかは入れない（全員）。
    public static readonly AuditAction StaffListed = Define("staff.listed", ChainKind.Audit);
    public static readonly AuditAction StaffExported = Define("staff.exported", ChainKind.Audit);
    // 利用状態の変更（#84、docs/specs/staff-administration.md 13節）。対象は変更の行 access.user_usage_change。理由・前後の状態は入れない。
    public static readonly AuditAction StaffSuspended = Define("staff.suspended", ChainKind.Audit);
    public static readonly AuditAction StaffResumed = Define("staff.resumed", ChainKind.Audit);
    public static readonly AuditAction StaffDisabled = Define("staff.disabled", ChainKind.Audit);
    public static readonly AuditAction StaffReactivated = Define("staff.reactivated", ChainKind.Audit); // 無効から有効に戻した
    // 権限の変更の申請と決定（同13節）。対象は申請の行 access.staff_change_request。兼務の変更の対象は access.approval_policy_change の行。
    public static readonly AuditAction StaffChangeRequested = Define("staff.change_requested", ChainKind.Audit);
    public static readonly AuditAction StaffChangeApproved = Define("staff.change_approved", ChainKind.Audit);
    public static readonly AuditAction StaffChangeRejected = Define("staff.change_rejected", ChainKind.Audit);
    public static readonly AuditAction StaffChangeWithdrawn = Define("staff.change_withdrawn", ChainKind.Audit);
    public static readonly AuditAction ApprovalPolicyChanged = Define("approval_policy.changed", ChainKind.Audit);
    // 運用者のコマンド（同12・13節。操作した者は system）。対象は access.operator_account_action の行。理由と認めた接続元は、その行にだけ置く。
    // 接続元を認めたとき（--trust-source）は、ただの解除と符号だけで見分けられるよう、解除の記録に加えてもう1件残す。
    public static readonly AuditAction UserUnlockedByOperator = Define("user.unlocked_by_operator", ChainKind.Audit);
    public static readonly AuditAction UserSourceTrustedByOperator = Define("user.source_trusted_by_operator", ChainKind.Audit);
    public static readonly AuditAction AdminRecovered = Define("admin.recovered", ChainKind.Audit);
    public static readonly AuditAction SettingsChanged = Define("settings.changed", ChainKind.Audit);
    // 安全設定の差の一覧を確かめた（#84 の実装F、同11・13節）。対象は access.security_review の行。写しの中身は入れない。
    public static readonly AuditAction SecurityReviewed = Define("settings.security_reviewed", ChainKind.Audit);
    public static readonly AuditAction InitialAdminCreated = Define("initial_admin.created", ChainKind.Audit);

    // ---- 医療機関単位の書き出しと取り込み（#274、docs/specs/tenant-export.md 6.1・6.2・6.3.2節。操作した者は system。audit の連鎖） ----
    // 符号は設計メモの文字列のまま（点を含まない2つは、運用者の手順そのものを表す。12節の一覧にも足した）。対象は書き出しID・利用者。
    public static readonly AuditAction TenantExport = Define("tenant_export", ChainKind.Audit);
    public static readonly AuditAction TenantImport = Define("tenant_import", ChainKind.Audit);
    // 時計のずれの幅を既定より広げて取り込んだ（#1634、docs/specs/tenant-import-retry.md 7.3節）。tenant_import の次に積む。対象は書き出しID。分の値は tenancy.import_event にある。
    public static readonly AuditAction TenantImportClockToleranceWidened = Define("tenant_import.clock_tolerance_widened", ChainKind.Audit);
    public static readonly AuditAction ImportedAdminReissued = Define("imported_admin.reissued", ChainKind.Audit);

    // ---- マスタの版（#1668、docs/specs/order-master-loading.md 6.3節。運用者の手順 --load-master・--use-master。操作した者は system。audit の連鎖） ----
    // 符号は設計メモの文字列のまま。対象は版の行 orders.master_release。今の版でなくなった版も1件で残す（引っ越しの後の最初の切り替えでは、前の版を master_switch からたどれないため）。
    public static readonly AuditAction MasterLoad = Define("master_load", ChainKind.Audit);
    public static readonly AuditAction MasterSwitch = Define("master_switch", ChainKind.Audit);
    public static readonly AuditAction MasterReplaced = Define("master_replaced", ChainKind.Audit);

    /// <summary>
    /// FHIR / JP Core の書き出し（#307、docs/specs/fhir-interchange.md 6節の5。運用者の手順 --export-fhir。操作した者は system）。対象は書き出しID。
    /// 符号は医療機関の書き出しと同じ形（点を含まない、運用者の手順そのものを表す語）。
    /// </summary>
    public static readonly AuditAction FhirExport = Define("fhir_export", ChainKind.Audit);

    // ---- アプリの背後の定期処理（操作した者は system。audit の連鎖） ----
    /// <summary>ログインの接続元の記録の古い行の片付け（#188、docs/specs/login-source-cleanup.md 5.2節）。対象は access.login_source_cleanup の行。</summary>
    public static readonly AuditAction LoginSourcesCleaned = Define("login_sources.cleaned", ChainKind.Audit);

    // ---- 認証後の認証の出来事（NFR-016 の1。audit の連鎖） ----
    public static readonly AuditAction Logout = Define("session.logout", ChainKind.Audit);
    public static readonly AuditAction SessionLocked = Define("session.locked", ChainKind.Audit);
    public static readonly AuditAction SessionExpired = Define("session.expired", ChainKind.Audit);
    public static readonly AuditAction PasswordChanged = Define("password.changed", ChainKind.Audit);
    public static readonly AuditAction PasswordChangeFailed = Define("password.change_failed", ChainKind.Audit);
    public static readonly AuditAction PasswordChangeLockout = Define("password.change_lockout", ChainKind.Audit);
    public static readonly AuditAction PasswordChangeLockoutExpired = Define("password.change_lockout_expired", ChainKind.Audit);
    public static readonly AuditAction PasswordReset = Define("password.reset", ChainKind.Audit);
    public static readonly AuditAction AccountUnlock = Define("account.unlock", ChainKind.Audit);
    public static readonly AuditAction SecondFactorEnrol = Define("second_factor.enrol", ChainKind.Audit);
    public static readonly AuditAction SecondFactorReplace = Define("second_factor.replace", ChainKind.Audit);
    public static readonly AuditAction SecondFactorRemove = Define("second_factor.remove", ChainKind.Audit);

    // ---- 認証前の出来事（NFR-016 の1、NFR-005。auth の連鎖） ----
    public static readonly AuditAction LoginSucceeded = Define("login.succeeded", ChainKind.Auth);
    public static readonly AuditAction LoginFailed = Define("login.failed", ChainKind.Auth);
    public static readonly AuditAction AccountLockout = Define("account.lockout", ChainKind.Auth);
    public static readonly AuditAction AccountLockoutExpired = Define("account.lockout_expired", ChainKind.Auth);
}

/// <summary>成否（REQ-704 の1）。</summary>
public enum AuditOutcome
{
    Succeeded,
    Denied,
    Failed,
}

internal static class AuditOutcomes
{
    public static string Code(AuditOutcome outcome) => outcome switch
    {
        AuditOutcome.Succeeded => "succeeded",
        AuditOutcome.Denied => "denied",
        AuditOutcome.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };
}

/// <summary>対象の記録の種類（target_type）。業務のモジュールはここに足す。</summary>
public sealed class AuditTargetType
{
    public static readonly AuditTargetType Patient = new("patient");
    public static readonly AuditTargetType Record = new("record");
    public static readonly AuditTargetType User = new("user");
    public static readonly AuditTargetType Staff = new("staff");

    /// <summary>医療機関（tenancy.tenant の行。職員の全員の一覧・出力のように、1人を指せない操作の対象。#84 の実装E、docs/specs/staff-administration.md 13節）。</summary>
    public static readonly AuditTargetType Tenant = new("tenant");

    /// <summary>職員の利用状態の変更（access.user_usage_change の行。#84、docs/specs/staff-administration.md 13節）。</summary>
    public static readonly AuditTargetType UserUsageChange = new("user_usage_change");

    /// <summary>権限の変更の申請（access.staff_change_request の行。#84、同13節）。</summary>
    public static readonly AuditTargetType StaffChangeRequest = new("staff_change_request");

    /// <summary>兼務の変更（access.approval_policy_change の行。#84、同13節）。</summary>
    public static readonly AuditTargetType ApprovalPolicyChange = new("approval_policy_change");

    /// <summary>運用者がアカウントに行ったこと（access.operator_account_action の行。#84 の実装D、同13節）。</summary>
    public static readonly AuditTargetType OperatorAccountAction = new("operator_account_action");

    /// <summary>認証の設定（auth.*）の変更（access.auth_setting_change の行。#84 の実装F、同11.1・13節）。</summary>
    public static readonly AuditTargetType AuthSettingChange = new("auth_setting_change");

    /// <summary>安全設定を確かめた記録（access.security_review の行。#84 の実装F、同11.2・13節）。</summary>
    public static readonly AuditTargetType SecurityReview = new("security_review");

    public static readonly AuditTargetType AuditSettingChange = new("audit_setting_change");

    /// <summary>ログインの接続元の記録の片付けの記録（access.login_source_cleanup の行。#188）。</summary>
    public static readonly AuditTargetType LoginSourceCleanup = new("login_source_cleanup");

    /// <summary>患者の基本情報の版（patients.demographics_version の行。#87）。</summary>
    public static readonly AuditTargetType PatientDemographicsVersion = new("patient_demographics_version");

    /// <summary>マスタの版（orders.master_release の行。#1668、docs/specs/order-master-loading.md 6.3節）。</summary>
    public static readonly AuditTargetType OrderMasterRelease = new("order_master_release");

    /// <summary>同一人物の疑いの印（patients.identity_link の行。#87）。</summary>
    public static readonly AuditTargetType IdentityLink = new("identity_link");

    /// <summary>患者のアレルギーの閲覧（対象のIDは患者ID。#89、patient-background.md 9節）。</summary>
    public static readonly AuditTargetType PatientAllergies = new("patient_allergies");

    /// <summary>患者のアレルギーの自動の読み直し（対象のIDは患者ID。#89）。</summary>
    public static readonly AuditTargetType PatientAllergiesRefresh = new("patient_allergies_refresh");

    /// <summary>患者の既往歴・他院の処方薬の閲覧（対象のIDは患者ID。#89）。</summary>
    public static readonly AuditTargetType PatientMedicalBackground = new("patient_medical_background");

    /// <summary>患者の既往歴・他院の処方薬の自動の読み直し（対象のIDは患者ID。#89）。</summary>
    public static readonly AuditTargetType PatientMedicalBackgroundRefresh = new("patient_medical_background_refresh");

    /// <summary>アレルギー・既往・他院の薬の件（patients.background_entry の行。#89）。</summary>
    public static readonly AuditTargetType BackgroundEntry = new("background_entry");

    /// <summary>区分の台帳の行（patients.background_section_event の行。#89）。</summary>
    public static readonly AuditTargetType BackgroundSectionEvent = new("background_section_event");

    /// <summary>患者の保険の一覧の閲覧（対象のIDは患者ID。#90、insurance.md 7.2節）。</summary>
    public static readonly AuditTargetType PatientInsurances = new("patient_insurances");

    /// <summary>保険の件（patients.insurance の行。#90）。</summary>
    public static readonly AuditTargetType Insurance = new("insurance");

    /// <summary>保険の件の版（patients.insurance_version の行。#90）。</summary>
    public static readonly AuditTargetType InsuranceVersion = new("insurance_version");

    /// <summary>保険の確かめの記録（patients.insurance_verification の行。#90）。</summary>
    public static readonly AuditTargetType InsuranceVerification = new("insurance_verification");

    /// <summary>医療機関単位の書き出し（目録の exportId。#274）。</summary>
    public static readonly AuditTargetType TenantExport = new("tenant_export");

    /// <summary>FHIR / JP Core の書き出し（summary.json の書き出しID。#307、fhir-interchange.md 6節）。</summary>
    public static readonly AuditTargetType FhirExport = new("fhir_export");

    /// <summary>受付（reception.encounter の行。#244）。</summary>
    public static readonly AuditTargetType Encounter = new("encounter");

    /// <summary>受付の状態の遷移（reception.encounter_status_change の行。#244）。</summary>
    public static readonly AuditTargetType EncounterStatusChange = new("encounter_status_change");

    /// <summary>受付の保険の選択（reception.encounter_insurance_selection の行。#530）。</summary>
    public static readonly AuditTargetType EncounterInsuranceSelection = new("encounter_insurance_selection");

    /// <summary>受付の資格確認（reception.encounter_eligibility_check の行。#530）。</summary>
    public static readonly AuditTargetType EncounterEligibilityCheck = new("encounter_eligibility_check");

    /// <summary>登録の前の確かめで連携元の患者を引いた記録（care.source_patient_lookup の行。#308、fhir-read-api.md 3.6・8.2節）。</summary>
    public static readonly AuditTargetType CareSourcePatientLookup = new("care_source_patient_lookup");

    /// <summary>予約（reception.appointment の行。#345）。</summary>
    public static readonly AuditTargetType Appointment = new("appointment");

    /// <summary>予約の出来事（reception.appointment_event の行。#345）。</summary>
    public static readonly AuditTargetType AppointmentEvent = new("appointment_event");

    /// <summary>患者の過去の記録の一覧の閲覧（対象のIDは患者ID。#424）。</summary>
    public static readonly AuditTargetType PatientRecordHistory = new("patient_record_history");

    /// <summary>診療録の記録（records.clinical_record の行。#245）。</summary>
    public static readonly AuditTargetType ClinicalRecord = new("clinical_record");

    /// <summary>診療録の確定した版（records.record_version の行。#245）。</summary>
    public static readonly AuditTargetType RecordVersion = new("record_version");

    /// <summary>予診（records.preinterview の行。#531）。</summary>
    public static readonly AuditTargetType Preinterview = new("preinterview");

    /// <summary>予診の版（records.preinterview_version の行。#531）。</summary>
    public static readonly AuditTargetType PreinterviewVersion = new("preinterview_version");

    /// <summary>測定の項目の変更の履歴（records.measurement_item_change の行。#531）。</summary>
    public static readonly AuditTargetType MeasurementItemChange = new("measurement_item_change");

    /// <summary>処方（orders.prescription の行。#421）。</summary>
    public static readonly AuditTargetType Prescription = new("prescription");

    /// <summary>処方の確定した版（orders.prescription_version の行。#421）。</summary>
    public static readonly AuditTargetType PrescriptionVersion = new("prescription_version");

    /// <summary>処方箋の発行（orders.prescription_slip の行。#541、docs/specs/prescription-slips.md 9.2）。</summary>
    public static readonly AuditTargetType PrescriptionSlip = new("prescription_slip");

    /// <summary>検査の指示（orders.lab_order の行。#532）。</summary>
    public static readonly AuditTargetType LabOrder = new("lab_order");

    /// <summary>検査の指示の確定した版（orders.lab_order_version の行。#532）。</summary>
    public static readonly AuditTargetType LabOrderVersion = new("lab_order_version");

    /// <summary>栄養指導の依頼（orders.nutrition_request の行。#537）。</summary>
    public static readonly AuditTargetType NutritionRequest = new("nutrition_request");

    /// <summary>栄養指導の依頼の確定した版（orders.nutrition_request_version の行。#537）。</summary>
    public static readonly AuditTargetType NutritionRequestVersion = new("nutrition_request_version");

    /// <summary>次回の目安（orders.next_visit_guide の行。#539）。</summary>
    public static readonly AuditTargetType NextVisitGuide = new("next_visit_guide");

    /// <summary>次回の目安の版（orders.next_visit_guide_version の行。#539）。</summary>
    public static readonly AuditTargetType NextVisitGuideVersion = new("next_visit_guide_version");

    /// <summary>文書（documents.document の行。#550、docs/specs/documents.md 9.2）。</summary>
    public static readonly AuditTargetType Document = new("document");

    /// <summary>文書の確定した版（documents.document_version の行。#550）。</summary>
    public static readonly AuditTargetType DocumentVersion = new("document_version");

    /// <summary>文書の様式の版（documents.template_version の行。#550）。</summary>
    public static readonly AuditTargetType DocumentTemplateVersion = new("document_template_version");

    /// <summary>患者の文書の一覧の閲覧（対象のIDは患者ID。#550、documents.md 9.1）。</summary>
    public static readonly AuditTargetType PatientDocuments = new("patient_documents");

    /// <summary>
    /// 患者の文書の件数だけの読み（対象のIDは患者ID。#550、documents.md 9.1）。左の列・会計連携・処方箋が患者を開くたびに読むので、文書の一覧を開いた記録と分ける。
    /// 監査の検索・出力・抽出では人の閲覧と同じに数え、除く条件を作らない。
    /// </summary>
    public static readonly AuditTargetType PatientDocumentCounts = new("patient_document_counts");

    /// <summary>文書の印刷（documents.document_print の行。#550）。</summary>
    public static readonly AuditTargetType DocumentPrint = new("document_print");

    /// <summary>文書の渡し方（documents.handover_method の行。#550）。</summary>
    public static readonly AuditTargetType DocumentHandoverMethod = new("document_handover_method");

    /// <summary>文書の設定の変更の記録（documents.setting_change の行。#550）。</summary>
    public static readonly AuditTargetType DocumentsSettingChange = new("documents_setting_change");

    /// <summary>医療機関の届け出た情報の版（access.facility_profile_version の行。#910、docs/specs/prescription-slips.md 9.2）。</summary>
    public static readonly AuditTargetType FacilityProfileVersion = new("facility_profile_version");

    /// <summary>管理栄養士の一覧の閲覧（対象のIDは患者ID。中身を入れた行の患者ごとに1件。lab-orders-and-nutrition-requests.md 6.8 の6、#537）。</summary>
    public static readonly AuditTargetType NutritionWorklist = new("nutrition_worklist");

    /// <summary>検査のセット（orders.lab_set の行。#532）。</summary>
    public static readonly AuditTargetType LabSet = new("lab_set");

    /// <summary>記録のひな形（records.record_template の行。#547）。</summary>
    public static readonly AuditTargetType RecordTemplate = new("record_template");

    /// <summary>検査結果の取り込み（orders.lab_result_import の行。#533）。</summary>
    public static readonly AuditTargetType LabResultImport = new("lab_result_import");

    /// <summary>検査会社の報告（orders.lab_report の行。#533）。</summary>
    public static readonly AuditTargetType LabReport = new("lab_report");

    /// <summary>報告の結び付け（orders.lab_result_link の行。#533）。</summary>
    public static readonly AuditTargetType LabResultLink = new("lab_result_link");

    /// <summary>拒んだ検査結果の取り込み（orders.lab_result_import_rejection の行。拒否の符号・行・欄はこの行に残る。#533）。</summary>
    public static readonly AuditTargetType LabResultImportRejection = new("lab_result_import_rejection");

    /// <summary>検査会社（orders.lab_result_source の行。#533）。</summary>
    public static readonly AuditTargetType LabResultSource = new("lab_result_source");

    /// <summary>検査結果への対応の指示（orders.lab_followup の行。#536）。</summary>
    public static readonly AuditTargetType LabFollowUp = new("lab_followup");

    /// <summary>検査結果への対応の種類（orders.lab_followup_kind の行。#536）。</summary>
    public static readonly AuditTargetType LabFollowUpKind = new("lab_followup_kind");

    /// <summary>病名（orders.disease の行。#466）。</summary>
    public static readonly AuditTargetType Disease = new("disease");

    /// <summary>病名の確定した版（orders.disease_version の行。#466）。</summary>
    public static readonly AuditTargetType DiseaseVersion = new("disease_version");

    /// <summary>レセコンの患者の対応の記録（billing_link.patient_link の行。#246）。</summary>
    public static readonly AuditTargetType PatientLink = new("patient_link");

    /// <summary>レセコンの医師の対応の記録（billing_link.physician_link の行。#427）。</summary>
    public static readonly AuditTargetType PhysicianLink = new("physician_link");

    /// <summary>レセコンの診療科の対応の記録（billing_link.department_link の行。#427）。</summary>
    public static readonly AuditTargetType DepartmentLink = new("department_link");

    /// <summary>会計連携の試行（billing_link.submission_attempt の行。#246）。</summary>
    public static readonly AuditTargetType SubmissionAttempt = new("submission_attempt");

    /// <summary>会計連携の送信（billing_link.submission。中途データの送信の監査。#430）。</summary>
    public static readonly AuditTargetType BillingSubmission = new("billing_submission");

    /// <summary>「会計待ち」の印の試み（billing_link.awaiting_billing_mark。#430）。</summary>
    public static readonly AuditTargetType AwaitingBillingMark = new("awaiting_billing_mark");

    /// <summary>「レセコンで直した」の記録（billing_link.manual_resolution。#431）。</summary>
    public static readonly AuditTargetType ManualResolution = new("manual_resolution");

    /// <summary>会計連携の設定の変更の記録（billing_link.setting_change の行。#429）。</summary>
    public static readonly AuditTargetType BillingLinkSettingChange = new("billing_link_setting_change");

    /// <summary>受付の設定の変更の記録（reception.setting_change の行。#545）。</summary>
    public static readonly AuditTargetType ReceptionSettingChange = new("reception_setting_change");

    /// <summary>診療科の変更の記録（reception.department_change の行。#1635）。</summary>
    public static readonly AuditTargetType DepartmentChange = new("department_change");

    /// <summary>レセコンの受付の一覧を見た記録（billing_link.receipt_visit_list_view の行。見た日付と件数。#429）。</summary>
    public static readonly AuditTargetType ReceiptVisitListView = new("receipt_visit_list_view");

    /// <summary>台帳とレセコンの照合の実行（billing_link.reconciliation_run の行。#432）。</summary>
    public static readonly AuditTargetType ReconciliationRun = new("reconciliation_run");

    /// <summary>会計の結果の照会（billing_link.settlement_inquiry の行。#542）。</summary>
    public static readonly AuditTargetType SettlementInquiry = new("settlement_inquiry");

    /// <summary>会計済みの記録（billing_link.settlement_confirmation の行。#542）。</summary>
    public static readonly AuditTargetType SettlementConfirmation = new("settlement_confirmation");

    /// <summary>保険の組合せ番号の対応の記録（billing_link.insurance_combination_link の行。#611）。</summary>
    public static readonly AuditTargetType InsuranceCombinationLink = new("insurance_combination_link");

    /// <summary>医師の確定と同時の送信の仕事（billing_link.auto_send_request の行。#434）。</summary>
    public static readonly AuditTargetType AutoSendRequest = new("auto_send_request");

    /// <summary>継続管理の台帳の登録（care.enrollment の行。#273）。</summary>
    public static readonly AuditTargetType CareEnrollment = new("care_enrollment");

    /// <summary>継続管理の作業（care.task の行。#273）。</summary>
    public static readonly AuditTargetType CareTask = new("care_task");

    /// <summary>継続管理の抽出の実行（care.extraction_run の行。#273）。</summary>
    public static readonly AuditTargetType CareExtractionRun = new("care_extraction_run");

    /// <summary>継続管理の設定の変更の記録（care.setting_change の行。#273）。</summary>
    public static readonly AuditTargetType CareSettingChange = new("care_setting_change");

    /// <summary>Orders の設定の変更の記録（orders.setting_change の行。#534、docs/specs/lab-results-review.md 5.6。#539 の次回の目安の設定も同じ）。</summary>
    public static readonly AuditTargetType OrdersSettingChange = new("orders_setting_change");

    // 問診の取り込みと確認（#546、docs/specs/questionnaire-intake.md 8節）。
    public static readonly AuditTargetType Questionnaire = new("questionnaire");
    public static readonly AuditTargetType QuestionnaireImage = new("questionnaire_image");
    public static readonly AuditTargetType QuestionnaireEntryVersion = new("questionnaire_entry_version");
    public static readonly AuditTargetType QuestionnaireConfirmation = new("questionnaire_confirmation");
    public static readonly AuditTargetType QuestionnaireImageRemoval = new("questionnaire_image_removal");
    public static readonly AuditTargetType QuestionnaireLink = new("questionnaire_link");
    public static readonly AuditTargetType QuestionnaireUnlink = new("questionnaire_unlink");
    public static readonly AuditTargetType QuestionnaireItemChange = new("questionnaire_item_change");

    /// <summary>閲覧（patient.viewed）の対象の種類：問診の自動の読み直し・履歴・患者ごとの一覧（8節の表）。</summary>
    public static readonly AuditTargetType QuestionnaireRefresh = new("questionnaire_refresh");
    public static readonly AuditTargetType QuestionnaireHistory = new("questionnaire_history");
    public static readonly AuditTargetType QuestionnaireList = new("questionnaire_list");

    /// <summary>閲覧（patient.viewed）の対象の種類：患者ごとの今日の受付（ID は患者ID。#1302、docs/specs/patient-today-encounters.md 5節）。</summary>
    public static readonly AuditTargetType PatientTodayEncounters = new("patient_today_encounters");

    private AuditTargetType(string code) => Code = code;

    public string Code { get; }

    public override string ToString() => Code;
}

/// <summary>対象の記録のID（target_id）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<AuditTargetId>))]
public readonly record struct AuditTargetId : IGuidIdentifier<AuditTargetId>
{
    public AuditTargetId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(AuditTargetId));

    public Guid Value { get; }

    public static AuditTargetId From(Guid value) => new(value);

    public override string ToString() => Value.ToString();
}

/// <summary>対象（種類とIDの組。target_type と target_id は同時に NULL か非 NULL）。</summary>
public sealed record AuditTarget(AuditTargetType Type, AuditTargetId Id)
{
    public static AuditTarget OfUser(UserId user) => new(AuditTargetType.User, new AuditTargetId(user.Value));

    public static AuditTarget OfStaff(StaffId staff) => new(AuditTargetType.Staff, new AuditTargetId(staff.Value));

    public static AuditTarget OfTenant(TenantId tenant) => new(AuditTargetType.Tenant, new AuditTargetId(tenant.Value));

    public static AuditTarget OfPatient(PatientId patient) => new(AuditTargetType.Patient, new AuditTargetId(patient.Value));

    public static AuditTarget OfRecord(AuditTargetId record) => new(AuditTargetType.Record, record);
}

/// <summary>出力の目的（REQ-704 の5、REQ-324 の5）。符号の一覧から選ぶ。自由記述にしない。DB の CHECK と同じ一覧。</summary>
public sealed class OutputPurpose
{
    /// <summary>本人・家族などからの開示の求め。</summary>
    public static readonly OutputPurpose DisclosureRequest = new("disclosure_request");

    /// <summary>紹介（診療情報提供）。</summary>
    public static readonly OutputPurpose Referral = new("referral");

    /// <summary>その他。</summary>
    public static readonly OutputPurpose Other = new("other");

    internal static readonly OutputPurpose[] All = [DisclosureRequest, Referral, Other];

    private OutputPurpose(string code) => Code = code;

    public string Code { get; }

    public static bool TryParse(string? code, out OutputPurpose purpose)
    {
        purpose = All.FirstOrDefault(p => string.Equals(p.Code, code, StringComparison.Ordinal))!;
        return purpose is not null;
    }

    public override string ToString() => Code;
}

/// <summary>
/// 受付のない患者を開いた理由（REQ-702 の2【推測】）。符号の一覧から選ぶ。自由記述にしない（患者情報が入りうるため）。DB の CHECK と同じ一覧。
/// 一覧は #86 の仮定（docs/specs/audit-integrity-chain.md 12節）。医療機関の意見で見直す。
/// </summary>
public sealed class AccessReason
{
    /// <summary>電話の問い合わせ・緊急の連絡への対応。</summary>
    public static readonly AccessReason EmergencyContact = new("emergency_contact");

    /// <summary>検査結果・紹介の返書などへの対応。</summary>
    public static readonly AccessReason ResultFollowUp = new("result_followup");

    /// <summary>書類（診断書・紹介状など）の作成。</summary>
    public static readonly AccessReason DocumentPreparation = new("document_preparation");

    /// <summary>次回の受診の準備。</summary>
    public static readonly AccessReason VisitPreparation = new("visit_preparation");

    /// <summary>その他。</summary>
    public static readonly AccessReason Other = new("other");

    internal static readonly AccessReason[] All = [EmergencyContact, ResultFollowUp, DocumentPreparation, VisitPreparation, Other];

    private AccessReason(string code) => Code = code;

    public string Code { get; }

    public static bool TryParse(string? code, out AccessReason reason)
    {
        reason = All.FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.Ordinal))!;
        return reason is not null;
    }

    public override string ToString() => Code;
}

/// <summary>
/// 監査の出来事（docs/specs/audit-integrity-chain.md 5節の AuditEvent）。DB が付けるもの（番号・時刻・ハッシュ値）と、
/// 連鎖の種類（操作の種類から決まる）と、医療機関（ITenantContext から決まる）と、接続元・相関ID（要求から決まる）を含まない。
/// 記録の本文・検査値・氏名などの中身を入れる項目は持たない（REQ-704 の2）。
/// </summary>
/// <param name="Action">操作の種類。</param>
/// <param name="Outcome">成否。</param>
public sealed record AuditEvent(AuditAction Action, AuditOutcome Outcome)
{
    /// <summary>対象の患者。業務のモジュールは、対象の記録が属する患者と同じ値から取る（取り違え防止。12節）。</summary>
    public PatientId? Patient { get; init; }

    public AuditTarget? Target { get; init; }

    public OutputPurpose? Purpose { get; init; }

    public AccessReason? AccessReason { get; init; }

    /// <summary>
    /// 操作した利用者。ふつうは入れない（記録の側が ICurrentUser から読む）。認証の出来事（ログイン・ログアウト・セッションの失効など）で、
    /// まだ・もう業務画面に進めるセッションがないときだけ Access が入れる。いまの利用者がいて、それと違う値を入れると例外（なりすましの記録を作らせない）。
    /// </summary>
    public UserId? Actor { get; init; }
}

/// <summary>
/// 監査のモジュールの公開入口（docs/specs/audit-integrity-chain.md 5節、docs/specs/m2-modules.md 5節の Audit）。
/// 医療機関は常に ITenantContext から取り、引数で受け取らない。
/// </summary>
public interface IAuditRecorder
{
    /// <summary>
    /// 記録を積む。作業の単位のコミットの直前に、業務の書き込みと同じトランザクションでまとめて書く（ADR-0012 の決定1）。
    /// 作業の単位のトランザクションが開いていなければ例外。監査の書き込みに失敗したら、コミットは失敗し、業務の書き込みも残らない（NFR-016 の3）。
    /// </summary>
    void Record(AuditEvent auditEvent);

    /// <summary>
    /// 失敗・拒否を、開いているトランザクションを取り消した後の新しいトランザクションで書く（ADR-0012 の決定1）。
    /// 書けなければ例外（呼び出し側は応答を変えず、アプリのログに相関IDだけを出す。7節）。
    /// </summary>
    Task RecordFailureAsync(AuditEvent auditEvent, CancellationToken cancellationToken);
}
