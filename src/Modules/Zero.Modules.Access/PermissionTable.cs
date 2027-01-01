namespace Zero.Modules.Access;

/// <summary>REQ-701 の表の欄。</summary>
internal enum Cell
{
    /// <summary>×：できない（―：当てはまらない、も同じ扱い）。</summary>
    No,

    /// <summary>○：できる。</summary>
    Yes,

    /// <summary>△：医療機関の設定で許せる。既定は許さない（NFR-008 の3）。</summary>
    BySetting,

    /// <summary>閲：見る操作だけできる。</summary>
    ViewOnly,
}

/// <summary>表の1行。書く操作と、あれば見る操作の組。欄は職種ごと。</summary>
internal sealed record PermissionRow(Operation Write, Operation? View, Cell Physician, Cell Nurse, Cell Dietitian, Cell Clerk, Cell Admin)
{
    public Cell For(StaffRole role) => role switch
    {
        StaffRole.Physician => Physician,
        StaffRole.Nurse => Nurse,
        StaffRole.Dietitian => Dietitian,
        StaffRole.Clerk => Clerk,
        StaffRole.Admin => Admin,
        _ => Cell.No,
    };

    /// <summary>この行で「△」の職種（設定の候補の上限）。</summary>
    public IReadOnlySet<StaffRole> BySettingRoles => StaffRoles.All.Where(r => For(r) == Cell.BySetting).ToHashSet();
}

/// <summary>
/// REQ-701 の既定の範囲の表をコードの定数にしたもの（tenant-settings.md 6.1 の3）。設定やDBから読まない。
/// 表を変えるのは要求の変更で、試験の写し（tests/Zero.Api.Tests/Authorization/AuthorizationTestSupport.cs の Req701Table）も変える必要がある。
/// 管理者は表の列にない職種で、診療の操作は持たない（確認事項 Q-17。管理の操作だけ「○」）。
/// </summary>
internal static class PermissionTable
{
    private const Cell O = Cell.Yes;
    private const Cell X = Cell.No;
    private const Cell D = Cell.BySetting;
    private const Cell V = Cell.ViewOnly;

    public static readonly IReadOnlyList<PermissionRow> Rows =
    [
        //                                                                                         医師 看護 栄養 医事 管理
        new(Operation.PatientRegister, Operation.PatientRegisterView, O, D, X, O, X),
        new(Operation.PatientDuplicateFlag, Operation.PatientDuplicateFlagView, O, O, X, O, X),
        new(Operation.PatientBasicRead, Operation.PatientBasicReadView, O, O, O, O, X), // 患者の検索・基本情報の閲覧（#87、patients.md 5節）
        new(Operation.InsuranceRecord, Operation.InsuranceRecordView, V, V, X, O, X),
        new(Operation.AllergyRecord, Operation.AllergyRecordView, O, O, X, V, X),
        new(Operation.FoodAllergyRecord, Operation.FoodAllergyRecordView, O, O, O, X, X),
        new(Operation.AppointmentManage, Operation.AppointmentManageView, O, O, X, O, X),
        new(Operation.NutritionAppointmentManage, Operation.NutritionAppointmentManageView, O, O, O, O, X),
        new(Operation.QuestionnaireImport, Operation.QuestionnaireImportView, O, O, V, O, X),
        new(Operation.PreinterviewRecord, Operation.PreinterviewRecordView, O, O, X, X, X),
        new(Operation.PreinterviewHeightWeightRecord, Operation.PreinterviewHeightWeightRecordView, O, O, O, X, X),
        new(Operation.PhysicianRecordWrite, Operation.PhysicianRecordWriteView, O, X, X, X, X),
        new(Operation.RecordHistoryRead, Operation.RecordHistoryReadView, O, O, O, X, X), // 過去の記録の閲覧（REQ-302。#424。医事職員・管理者は読めない【推測】）
        new(Operation.RecordVersionPrint, Operation.RecordVersionPrintView, O, X, X, X, X), // 確定した記録の版の印刷（#550、documents.md 7.4・8節）
        new(Operation.NursingRecordWrite, Operation.NursingRecordWriteView, V, O, V, X, X),
        new(Operation.NutritionRecordWrite, Operation.NutritionRecordWriteView, V, V, O, X, X),
        new(Operation.DelegatedEntryRecord, Operation.DelegatedEntryRecordView, X, D, X, D, X), // 医師は「―」
        new(Operation.DelegatedEntryPrescription, Operation.DelegatedEntryPrescriptionView, X, D, X, D, X),
        new(Operation.DelegatedEntryLabOrder, Operation.DelegatedEntryLabOrderView, X, D, X, D, X),
        new(Operation.DelegatedEntryProcedure, Operation.DelegatedEntryProcedureView, X, D, X, D, X),
        new(Operation.OrderConfirm, Operation.OrderConfirmView, O, X, X, X, X),
        new(Operation.DiseaseRead, Operation.DiseaseReadView, O, V, V, X, X), // 病名を見る（REQ-407。#470。看護師・管理栄養士は今の病名だけの口）
        new(Operation.NutritionRequestConfirm, Operation.NutritionRequestConfirmView, O, X, X, X, X),
        new(Operation.ProcedureExecutionRecord, Operation.ProcedureExecutionRecordView, O, O, X, X, X),
        new(Operation.VerbalOrderExecutionRecord, Operation.VerbalOrderExecutionRecordView, O, O, X, X, X),
        new(Operation.VerbalOrderConfirm, Operation.VerbalOrderConfirmView, O, X, X, X, X), // 指示した医師だけ（M3 の操作ごとの条件）
        new(Operation.SpecimenCollect, Operation.SpecimenCollectView, O, O, X, X, X),
        new(Operation.SpecimenSubmit, Operation.SpecimenSubmitView, O, O, X, O, X),
        new(Operation.BillingOperate, Operation.BillingOperateView, V, V, X, O, X),
        new(Operation.PrescriptionPrint, Operation.PrescriptionPrintView, O, D, X, O, X),
        new(Operation.DocumentWrite, Operation.DocumentWriteView, O, X, X, X, X), // 文書の作成・確定（#550、documents.md 8節）
        new(Operation.DocumentPrint, Operation.DocumentPrintView, O, O, X, O, X), // 文書の印刷・交付と一覧（同上）
        new(Operation.LabResultImport, Operation.LabResultImportView, O, O, X, O, X),
        new(Operation.LabResultConfirm, Operation.LabResultConfirmView, O, X, X, X, X),
        new(Operation.LabResultRespond, Operation.LabResultRespondView, O, O, O, O, X),

        // 継続管理（#273、care-followup.md 8.3節。職種の範囲は【推測】）
        new(Operation.CareTaskRead, Operation.CareTaskReadView, O, O, O, O, X),
        new(Operation.CareExtractionRun, Operation.CareExtractionRunView, O, O, O, O, X),
        new(Operation.CareTaskHandle, Operation.CareTaskHandleView, O, O, O, O, X),
        new(Operation.CareEnrollmentManage, Operation.CareEnrollmentManageView, O, O, X, X, X),

        // 医療機関の管理（管理者だけ）
        new(Operation.StaffRolesUpdate, Operation.StaffRolesRead, X, X, X, X, O),
        new(Operation.StaffManage, Operation.StaffRead, X, X, X, X, O), // 利用停止・解除・無効化と履歴（#84、staff-administration.md 6.1）
        new(Operation.StaffApprove, null, X, X, X, X, O), // 申請の承認・却下（#84、同上。閲覧は staff.read）
        new(Operation.UnfinalizedRecordReadAll, null, X, X, X, X, O), // 全職員の確定していない記録の一覧（#1599、unfinalized-records.md 3.3。医師に「△」を置かない：REQ-302 の4）
        new(Operation.SettingsUpdate, Operation.SettingsRead, X, X, X, X, O),
        new(Operation.SecurityReviewConfirm, null, X, X, X, X, O), // 安全設定の差を確かめた記録（#84、同 11章。閲覧は settings.read と staff.read）
        new(Operation.UserCredentialsUpdate, null, X, X, X, X, O),
        new(Operation.AuditVerify, Operation.AuditRead, X, X, X, X, O), // 監査ログ（NFR-017 の2。#86）
        new(Operation.BillingMappingManage, null, X, X, X, X, O), // 会計連携の医師・診療科の対応表（billing-link-m3.md 6.1。#427。閲覧は billing.operate.view）
    ];

    private static readonly Dictionary<string, (PermissionRow Row, bool IsView)> ByOperation = Index();

    /// <summary>操作の行と、見る操作かどうか。表にない操作は null（誰にも許さない）。</summary>
    public static (PermissionRow Row, bool IsView)? Find(Operation operation) =>
        ByOperation.TryGetValue(operation.Id, out var found) && ReferenceEquals(found.IsView ? found.Row.View : found.Row.Write, operation) ? found : null;

    private static Dictionary<string, (PermissionRow Row, bool IsView)> Index()
    {
        var index = new Dictionary<string, (PermissionRow, bool)>(StringComparer.Ordinal);
        foreach (var row in Rows)
        {
            index.Add(row.Write.Id, (row, false));
            if (row.View is { } view)
            {
                index.Add(view.Id, (row, true));
            }
        }

        return index;
    }
}

/// <summary>
/// 設定で変えられない、医師だけの操作（REQ-701 の2、tenant-settings.md 6.1）。設定やDBから読まない。
/// 医師の職種を持たない利用者は、どの設定でも、どの職種の組み合わせでも行えない。一覧を減らす変更は、試験の写し（T-F5）も変える必要がある。
/// 検査結果の確認（REQ-604）は REQ-701 の2の一覧にないので入れない（表のとおり医師以外は「×」。tenant-settings.md 11節の6）。
/// </summary>
internal static class PhysicianOnlyOperations
{
    public static readonly IReadOnlySet<Operation> All = new HashSet<Operation>
    {
        Operation.OrderConfirm, // 処方・検査・処置・病名の確定
        Operation.NutritionRequestConfirm, // 栄養指導の依頼の確定
        Operation.PhysicianRecordWrite, // 医師の記録の確定
        Operation.VerbalOrderConfirm, // 口頭指示の追認
        Operation.DocumentWrite, // 文書の作成・確定・訂正・取消・破棄（#550、documents.md 8節）
        Operation.RecordVersionPrint, // 確定した記録の版の印刷（#550、documents.md 7.4・8節）
    };

    public static bool Contains(Operation operation) => All.Contains(operation);
}
