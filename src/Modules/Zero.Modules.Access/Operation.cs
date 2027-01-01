using System.Text.RegularExpressions;

namespace Zero.Modules.Access;

/// <summary>操作の種類（NFR-008 の1：参照・作成・更新・確定）。</summary>
public enum OperationAction
{
    Read,
    Create,
    Update,
    Confirm,
}

/// <summary>
/// 認可の単位になる操作（NFR-008 の1：「操作」と「情報の区分」の組み合わせ）。エンドポイントには
/// <see cref="OperationAuthorization.RequireOperation{TBuilder}"/> で付ける。どの職種に許すかは、
/// このモジュールの内側の表（<see cref="PermissionTable"/>）だけが決める。表に行のない操作は、誰にも許さない。
/// M3 以降のモジュールは、ここに操作を足し、<see cref="PermissionTable"/> に行を足す（#85 の受入条件6）。
/// 見るだけの操作（REQ-701 の表の「閲」）は、書く操作とは別の操作（識別子の末尾 <c>.view</c>、種類 <see cref="OperationAction.Read"/>）にする。
/// </summary>
public sealed partial class Operation
{
    private static readonly List<Operation> Defined = [];

    internal Operation(string id, string informationCategory, OperationAction action)
    {
        if (!IdPattern().IsMatch(id) || id.Length > 100)
        {
            throw new ArgumentException($"操作の識別子の形が正しくありません：{id}", nameof(id));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(informationCategory);
        Id = id;
        InformationCategory = informationCategory;
        Action = action;
    }

    /// <summary>操作の識別子（拒否の記録にも残す。患者情報を含めない）。</summary>
    public string Id { get; }

    /// <summary>情報の区分（例：<c>patient.basic</c>、<c>order</c>）。</summary>
    public string InformationCategory { get; }

    public OperationAction Action { get; }

    /// <summary>定義済みのすべての操作（書く操作と見る操作の両方）。</summary>
    public static IReadOnlyList<Operation> All => Defined;

    public override string ToString() => Id;

    internal static Operation? Find(string id) => Defined.Find(o => string.Equals(o.Id, id, StringComparison.Ordinal));

    private static Operation Define(string id, string informationCategory, OperationAction action)
    {
        var operation = new Operation(id, informationCategory, action);
        if (Find(id) is not null)
        {
            throw new InvalidOperationException($"操作の識別子が重なっています：{id}");
        }

        Defined.Add(operation);
        return operation;
    }

    private static Operation View(Operation write) => Define(write.Id + ".view", write.InformationCategory, OperationAction.Read);

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$")]
    private static partial Regex IdPattern();

    // ---- REQ-701 の表の行（docs/requirements/common.md）。限定つきの欄（「食物アレルギーのみ○」など）は、限定の中身を別の操作に分けた ----
    // フィールドの順は定義の順（静的フィールドは書いた順に初期化される）。Defined は上に置く。

    public static readonly Operation PatientRegister = Define("patient.register", "patient.basic", OperationAction.Create);
    public static readonly Operation PatientRegisterView = View(PatientRegister);
    public static readonly Operation PatientDuplicateFlag = Define("patient.duplicate_flag", "patient.identity", OperationAction.Update);
    public static readonly Operation PatientDuplicateFlagView = View(PatientDuplicateFlag);

    /// <summary>
    /// 患者の検索・基本情報の閲覧（docs/specs/patients.md 5節。REQ-701 の表に #87 で足した参照の行）。書く操作はないが、
    /// 表の行の形（書く操作と見る操作の組）にそろえるため、見る操作（.view）も同じ欄で定義する。患者のAPIはこの操作（.view でない方）を求める。
    /// </summary>
    public static readonly Operation PatientBasicRead = Define("patient.basic.read", "patient.basic", OperationAction.Read);
    public static readonly Operation PatientBasicReadView = View(PatientBasicRead);
    public static readonly Operation InsuranceRecord = Define("insurance.record", "patient.insurance", OperationAction.Create);
    public static readonly Operation InsuranceRecordView = View(InsuranceRecord);
    public static readonly Operation AllergyRecord = Define("allergy.record", "patient.history", OperationAction.Create);
    public static readonly Operation AllergyRecordView = View(AllergyRecord);
    public static readonly Operation FoodAllergyRecord = Define("allergy.record.food", "patient.history.food_allergy", OperationAction.Create);
    public static readonly Operation FoodAllergyRecordView = View(FoodAllergyRecord);
    public static readonly Operation AppointmentManage = Define("appointment.manage", "reception.appointment", OperationAction.Create);
    public static readonly Operation AppointmentManageView = View(AppointmentManage);
    public static readonly Operation NutritionAppointmentManage = Define("appointment.manage.nutrition", "reception.appointment.nutrition", OperationAction.Create);
    public static readonly Operation NutritionAppointmentManageView = View(NutritionAppointmentManage);
    public static readonly Operation QuestionnaireImport = Define("questionnaire.import", "reception.questionnaire", OperationAction.Create);
    public static readonly Operation QuestionnaireImportView = View(QuestionnaireImport);
    public static readonly Operation PreinterviewRecord = Define("preinterview.record", "reception.preinterview", OperationAction.Create);
    public static readonly Operation PreinterviewRecordView = View(PreinterviewRecord);
    public static readonly Operation PreinterviewHeightWeightRecord = Define("preinterview.record.height_weight", "reception.preinterview.height_weight", OperationAction.Create);
    public static readonly Operation PreinterviewHeightWeightRecordView = View(PreinterviewHeightWeightRecord);
    public static readonly Operation PhysicianRecordWrite = Define("record.physician.write", "record.physician", OperationAction.Confirm);
    public static readonly Operation PhysicianRecordWriteView = View(PhysicianRecordWrite);
    /// <summary>患者の過去の記録（受付をまたぐ時系列）を読む（REQ-302。#424）。書く操作はない（読むだけの行）。</summary>
    public static readonly Operation RecordHistoryRead = Define("record.history.read", "record.history", OperationAction.Read);
    public static readonly Operation RecordHistoryReadView = View(RecordHistoryRead);

    /// <summary>
    /// 確定した記録の版の印刷（REQ-324 の3・5。#550、docs/specs/documents.md 7.4・8節）。医師だけ（設定で広げられない）。画面で読める職員でも、版を院外へ出せる形にする操作は別にする。
    /// 見る操作（.view）を求める口はない（表の行の形にそろえるための組）。版を読む口は <see cref="RecordHistoryReadView"/>。
    /// </summary>
    public static readonly Operation RecordVersionPrint = Define("record.version.print", "record.version", OperationAction.Create);
    public static readonly Operation RecordVersionPrintView = View(RecordVersionPrint);
    public static readonly Operation NursingRecordWrite = Define("record.nursing.write", "record.nursing", OperationAction.Confirm);
    public static readonly Operation NursingRecordWriteView = View(NursingRecordWrite);
    public static readonly Operation NutritionRecordWrite = Define("record.nutrition.write", "record.nutrition", OperationAction.Confirm);
    public static readonly Operation NutritionRecordWriteView = View(NutritionRecordWrite);
    public static readonly Operation DelegatedEntryRecord = Define("delegated_entry.record", "record.delegated", OperationAction.Create);
    public static readonly Operation DelegatedEntryRecordView = View(DelegatedEntryRecord);
    public static readonly Operation DelegatedEntryPrescription = Define("delegated_entry.prescription", "order.prescription.delegated", OperationAction.Create);
    public static readonly Operation DelegatedEntryPrescriptionView = View(DelegatedEntryPrescription);
    public static readonly Operation DelegatedEntryLabOrder = Define("delegated_entry.lab_order", "order.lab.delegated", OperationAction.Create);
    public static readonly Operation DelegatedEntryLabOrderView = View(DelegatedEntryLabOrder);
    public static readonly Operation DelegatedEntryProcedure = Define("delegated_entry.procedure", "order.procedure.delegated", OperationAction.Create);
    public static readonly Operation DelegatedEntryProcedureView = View(DelegatedEntryProcedure);
    public static readonly Operation OrderConfirm = Define("order.confirm", "order", OperationAction.Confirm);
    public static readonly Operation OrderConfirmView = View(OrderConfirm);

    /// <summary>病名を見る（REQ-407。#470、diseases.md 15.5.3）。看護師・管理栄養士は今の病名だけを読む口（閲）。取消した病名と版の履歴は order.confirm.view（医師だけ）。</summary>
    public static readonly Operation DiseaseRead = Define("disease.read", "order.disease", OperationAction.Read);
    public static readonly Operation DiseaseReadView = View(DiseaseRead);

    /// <summary>文書（療養計画書・紹介状など。#550、docs/specs/documents.md 8節）の作成・確定・訂正・取消・破棄。医師だけ（設定で広げられない）。</summary>
    public static readonly Operation DocumentWrite = Define("document.write", "document", OperationAction.Create);

    /// <summary>文書の下書き・古い版・取消した版の中身と、写しの印刷（医師だけ）。</summary>
    public static readonly Operation DocumentWriteView = View(DocumentWrite);

    /// <summary>確定した文書の今の版の印刷と交付の記録。看護師・医事職員も行う（documents.md 8節）。</summary>
    public static readonly Operation DocumentPrint = Define("document.print", "document.print", OperationAction.Create);

    /// <summary>文書の一覧と、渡せる今の版を開くこと（返す項目は職種で違う。documents.md 8.1）。</summary>
    public static readonly Operation DocumentPrintView = View(DocumentPrint);
    public static readonly Operation NutritionRequestConfirm = Define("order.nutrition_request.confirm", "order.nutrition_request", OperationAction.Confirm);
    public static readonly Operation NutritionRequestConfirmView = View(NutritionRequestConfirm);
    public static readonly Operation ProcedureExecutionRecord = Define("procedure.execution.record", "order.execution", OperationAction.Create);
    public static readonly Operation ProcedureExecutionRecordView = View(ProcedureExecutionRecord);
    public static readonly Operation VerbalOrderExecutionRecord = Define("verbal_order.execution.record", "order.verbal.execution", OperationAction.Create);
    public static readonly Operation VerbalOrderExecutionRecordView = View(VerbalOrderExecutionRecord);
    public static readonly Operation VerbalOrderConfirm = Define("verbal_order.confirm", "order.verbal", OperationAction.Confirm);
    public static readonly Operation VerbalOrderConfirmView = View(VerbalOrderConfirm);
    public static readonly Operation SpecimenCollect = Define("specimen.collect", "lab.specimen", OperationAction.Create);
    public static readonly Operation SpecimenCollectView = View(SpecimenCollect);
    public static readonly Operation SpecimenSubmit = Define("specimen.submit", "lab.specimen.submission", OperationAction.Create);
    public static readonly Operation SpecimenSubmitView = View(SpecimenSubmit);
    public static readonly Operation BillingOperate = Define("billing.operate", "billing", OperationAction.Update);
    public static readonly Operation BillingOperateView = View(BillingOperate);

    /// <summary>
    /// 会計連携の医師・診療科の対応表を作る・付け替える（docs/specs/billing-link-m3.md 6.1、#427）。既定は管理者だけ。閲覧は <see cref="BillingOperateView"/>。
    /// </summary>
    public static readonly Operation BillingMappingManage = Define("billing.mapping.manage", "billing.mapping", OperationAction.Update);
    public static readonly Operation PrescriptionPrint = Define("prescription.print", "order.prescription.document", OperationAction.Create);
    public static readonly Operation PrescriptionPrintView = View(PrescriptionPrint);
    public static readonly Operation LabResultImport = Define("lab_result.import", "lab.result", OperationAction.Create);
    public static readonly Operation LabResultImportView = View(LabResultImport);
    public static readonly Operation LabResultConfirm = Define("lab_result.confirm", "lab.result.review", OperationAction.Confirm);
    public static readonly Operation LabResultConfirmView = View(LabResultConfirm);
    public static readonly Operation LabResultRespond = Define("lab_result.respond", "lab.result.response", OperationAction.Create);
    public static readonly Operation LabResultRespondView = View(LabResultRespond);

    // ---- 継続管理（診療支援層。#273、docs/specs/care-followup.md 8.3節）。職種の範囲は【推測】で、M5 の要求で analyst が確かめる ----

    /// <summary>継続管理の作業の一覧・詳細・条件・台帳の検索を読む。</summary>
    public static readonly Operation CareTaskRead = Define("care.task.read", "care.task", OperationAction.Read);
    public static readonly Operation CareTaskReadView = View(CareTaskRead);

    /// <summary>受診中断の抽出を動かす。</summary>
    public static readonly Operation CareExtractionRun = Define("care.extraction.run", "care.extraction", OperationAction.Create);
    public static readonly Operation CareExtractionRunView = View(CareExtractionRun);

    /// <summary>作業の割当・引継ぎ・連絡の記録・閉じる・取消。</summary>
    public static readonly Operation CareTaskHandle = Define("care.task.handle", "care.task", OperationAction.Update);
    public static readonly Operation CareTaskHandleView = View(CareTaskHandle);

    /// <summary>管理対象の台帳の登録・主担当の変更・終了（管理対象を決めること）。</summary>
    public static readonly Operation CareEnrollmentManage = Define("care.enrollment.manage", "care.enrollment", OperationAction.Create);
    public static readonly Operation CareEnrollmentManageView = View(CareEnrollmentManage);

    // ---- 医療機関の管理（REQ-701「医療機関の管理者」。表の列にない管理者だけの操作） ----

    /// <summary>職員の職種を変える（REQ-701 の3）。</summary>
    public static readonly Operation StaffRolesUpdate = Define("staff.roles.update", "staff.roles", OperationAction.Update);

    /// <summary>職員の職種と、その変更の記録を見る。</summary>
    public static readonly Operation StaffRolesRead = Define("staff.roles.read", "staff.roles", OperationAction.Read);

    /// <summary>職員の管理：利用停止・解除・無効化、申請の取り下げ、兼務の設定（#84、docs/specs/staff-administration.md 6.1）。登録は後の実装で足す。</summary>
    public static readonly Operation StaffManage = Define("staff.manage", "staff", OperationAction.Update);

    /// <summary>職員の利用状態の履歴と、権限の変更の申請を見る（#84。職員の一覧・出力は後の実装で足す）。</summary>
    public static readonly Operation StaffRead = Define("staff.read", "staff", OperationAction.Read);

    /// <summary>
    /// 権限の変更の申請を承認・却下する（NFR-009、#84）。自分の申請を自分で承認してよいかは、操作の権限とは別に、兼務の設定と管理者の数で決める（4.4）。
    /// </summary>
    public static readonly Operation StaffApprove = Define("staff.approve", "staff.change", OperationAction.Confirm);

    /// <summary>
    /// 全職員の、確定していない記録の一覧を見る（REQ-325 の2、#1599、docs/specs/unfinalized-records.md 3.3）。中身は返さず、患者の氏名などは
    /// <see cref="PatientBasicRead"/> も持つ職員にだけ返す。自分の分は、記録を書く操作で見る。
    /// </summary>
    public static readonly Operation UnfinalizedRecordReadAll = Define("record.unfinalized.read_all", "record.unfinalized", OperationAction.Read);

    /// <summary>医療機関の設定（権限に関わるもの）を変える（tenant-settings.md 5.2）。</summary>
    public static readonly Operation SettingsUpdate = Define("settings.update", "settings", OperationAction.Update);

    /// <summary>医療機関の設定を見る。</summary>
    public static readonly Operation SettingsRead = Define("settings.read", "settings", OperationAction.Read);

    /// <summary>安全設定と職種の「前回確かめた時点との差」を確かめたと記録する（NFR-013 の2、#84 の実装F）。差を見るのは settings.read と staff.read の両方。</summary>
    public static readonly Operation SecurityReviewConfirm = Define("security_review.confirm", "settings.security_review", OperationAction.Confirm);

    /// <summary>利用者のパスワードの再設定、2つ目の要素の登録・解除（NFR-002 の2、NFR-006）。</summary>
    public static readonly Operation UserCredentialsUpdate = Define("user.credentials.update", "user.credentials", OperationAction.Update);

    /// <summary>監査ログの検索・出力・条件による抽出（NFR-017 の2：専用の権限を持つ利用者だけ。#86）。</summary>
    public static readonly Operation AuditRead = Define("audit.read", "audit", OperationAction.Read);

    /// <summary>監査ログの連鎖の検証（NFR-017 の3。要約値を作り、検証の実行を記録に残す。#86）。</summary>
    public static readonly Operation AuditVerify = Define("audit.verify", "audit", OperationAction.Confirm);
}
