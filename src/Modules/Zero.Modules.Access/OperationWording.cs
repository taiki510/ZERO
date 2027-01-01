namespace Zero.Modules.Access;

/// <summary>
/// 操作の、人が読む言葉（#84 の実装E、docs/specs/staff-administration.md 10.2・10.3・20.10節）。職員と権限の棚卸し（NFR-007 の3、NFR-010 の2）の一覧と CSV に出す。
/// 言葉の表はここに1つだけ置き、画面は応答の <c>operationName</c> を出す（画面と紙で、同じ権限が別の名前にならないように）。
/// 管理者の操作は 20.10節の表、ほかは REQ-701 の表（docs/requirements/common.md）の行の名前から。操作を足して言葉を忘れると、アプリは起動しない（<see cref="EnsureComplete"/>）。
/// </summary>
internal static class OperationWording
{
    /// <summary>「できる操作」を並べるときの区切り。言葉の中には使わない。</summary>
    public const char Separator = '／';

    private static readonly Dictionary<Operation, string> Words = new()
    {
        [Operation.PatientRegister] = "患者の登録・基本情報の訂正",
        [Operation.PatientRegisterView] = "患者の登録・基本情報の訂正を見る",
        [Operation.PatientDuplicateFlag] = "同一人物の疑いの印を付ける・外す",
        [Operation.PatientDuplicateFlagView] = "同一人物の疑いの印を見る",
        [Operation.PatientBasicRead] = "患者の検索・基本情報の閲覧",
        [Operation.PatientBasicReadView] = "患者の基本情報を見る",
        [Operation.InsuranceRecord] = "保険の記録",
        [Operation.InsuranceRecordView] = "保険を見る",
        [Operation.AllergyRecord] = "アレルギー・既往・服薬歴の記録",
        [Operation.AllergyRecordView] = "アレルギー・既往・服薬歴を見る",
        [Operation.FoodAllergyRecord] = "食物アレルギーの記録",
        [Operation.FoodAllergyRecordView] = "食物アレルギーを見る",
        [Operation.AppointmentManage] = "予約・受付",
        [Operation.AppointmentManageView] = "予約・受付を見る",
        [Operation.NutritionAppointmentManage] = "栄養指導の予約",
        [Operation.NutritionAppointmentManageView] = "栄養指導の予約を見る",
        [Operation.QuestionnaireImport] = "問診の取込と確認",
        [Operation.QuestionnaireImportView] = "問診を見る",
        [Operation.PreinterviewRecord] = "予診の記録",
        [Operation.PreinterviewRecordView] = "予診を見る",
        [Operation.PreinterviewHeightWeightRecord] = "予診の身長・体重の記録",
        [Operation.PreinterviewHeightWeightRecordView] = "予診の身長・体重を見る",
        [Operation.PhysicianRecordWrite] = "医師の記録を書く・確定する",
        [Operation.PhysicianRecordWriteView] = "医師の記録を見る",
        [Operation.RecordHistoryRead] = "患者の過去の記録を読む",
        [Operation.RecordHistoryReadView] = "患者の過去の記録を見る",
        [Operation.RecordVersionPrint] = "確定した記録の版の印刷",
        [Operation.RecordVersionPrintView] = "確定した記録の版の印刷を見る",
        [Operation.NursingRecordWrite] = "看護記録を書く・確定する",
        [Operation.NursingRecordWriteView] = "看護記録を見る",
        [Operation.NutritionRecordWrite] = "栄養指導の記録を書く・確定する",
        [Operation.NutritionRecordWriteView] = "栄養指導の記録を見る",
        [Operation.DelegatedEntryRecord] = "記録の代行入力",
        [Operation.DelegatedEntryRecordView] = "記録の代行入力を見る",
        [Operation.DelegatedEntryPrescription] = "処方の代行入力",
        [Operation.DelegatedEntryPrescriptionView] = "処方の代行入力を見る",
        [Operation.DelegatedEntryLabOrder] = "検査の指示の代行入力",
        [Operation.DelegatedEntryLabOrderView] = "検査の指示の代行入力を見る",
        [Operation.DelegatedEntryProcedure] = "処置の代行入力",
        [Operation.DelegatedEntryProcedureView] = "処置の代行入力を見る",
        [Operation.OrderConfirm] = "病名・処方・検査・処置の指示の確定",
        [Operation.OrderConfirmView] = "病名・処方・検査・処置の指示を見る",
        [Operation.DiseaseRead] = "病名を見る",
        [Operation.DiseaseReadView] = "今の病名だけを見る",
        [Operation.DocumentWrite] = "文書を書く・確定する・取り消す",
        [Operation.DocumentWriteView] = "文書の下書き・古い版を見る",
        [Operation.DocumentPrint] = "確定した文書の印刷・交付の記録",
        [Operation.DocumentPrintView] = "確定した文書を見る",
        [Operation.NutritionRequestConfirm] = "栄養指導の依頼の確定",
        [Operation.NutritionRequestConfirmView] = "栄養指導の依頼を見る",
        [Operation.ProcedureExecutionRecord] = "処置・注射の実施の記録",
        [Operation.ProcedureExecutionRecordView] = "処置・注射の実施を見る",
        [Operation.VerbalOrderExecutionRecord] = "口頭指示による実施の記録",
        [Operation.VerbalOrderExecutionRecordView] = "口頭指示による実施を見る",
        [Operation.VerbalOrderConfirm] = "口頭指示の追認",
        [Operation.VerbalOrderConfirmView] = "口頭指示の追認を見る",
        [Operation.SpecimenCollect] = "検体の採取の記録",
        [Operation.SpecimenCollectView] = "検体の採取を見る",
        [Operation.SpecimenSubmit] = "検体の提出の記録",
        [Operation.SpecimenSubmitView] = "検体の提出を見る",
        [Operation.BillingOperate] = "会計連携の操作・照合",
        [Operation.BillingOperateView] = "会計連携を見る",
        [Operation.PrescriptionPrint] = "処方箋の印刷",
        [Operation.PrescriptionPrintView] = "処方箋の印刷の状況を見る",
        [Operation.LabResultImport] = "検査結果の取込・照合",
        [Operation.LabResultImportView] = "検査結果の取込・照合を見る",
        [Operation.LabResultConfirm] = "検査結果の確認",
        [Operation.LabResultConfirmView] = "検査結果の確認の状況を見る",
        [Operation.LabResultRespond] = "検査結果への対応の記録",
        [Operation.LabResultRespondView] = "検査結果への対応を見る",
        [Operation.CareTaskRead] = "継続管理の対応候補の一覧・詳細",
        [Operation.CareTaskReadView] = "継続管理の対応候補を見る",
        [Operation.CareExtractionRun] = "継続管理の抽出を動かす",
        [Operation.CareExtractionRunView] = "継続管理の抽出を見る",
        [Operation.CareTaskHandle] = "継続管理の割当・連絡の記録・引継ぎ",
        [Operation.CareTaskHandleView] = "継続管理の割当・連絡の記録を見る",
        [Operation.CareEnrollmentManage] = "継続管理の台帳の登録・主担当の変更",
        [Operation.CareEnrollmentManageView] = "継続管理の台帳を見る",

        // 医療機関の管理（20.10節の表）
        [Operation.StaffRolesUpdate] = "職種を変える申請",
        [Operation.StaffRolesRead] = "職種の履歴を見る",
        [Operation.StaffManage] = "職員の登録・利用の停止・無効化・申請",
        [Operation.StaffRead] = "職員を見る・CSVで保存する",
        [Operation.StaffApprove] = "申請の承認と却下",
        [Operation.UnfinalizedRecordReadAll] = "全職員の記録の下書きの一覧を見る",
        [Operation.SettingsUpdate] = "設定を変える",
        [Operation.SettingsRead] = "設定を見る",
        [Operation.SecurityReviewConfirm] = "安全設定の差を確かめた記録を残す",
        [Operation.UserCredentialsUpdate] = "パスワード・認証アプリ・ロックの操作",
        [Operation.AuditVerify] = "監査の記録を検証する",
        [Operation.AuditRead] = "監査の記録を見る",
        [Operation.BillingMappingManage] = "会計連携の医師・診療科の対応表",
    };

    public static string Of(Operation operation) => Words[operation];

    /// <summary>CSV の値「言葉（符号）」。言葉だけだと、似た操作を取り違える。符号だけだと、棚卸しで紙を読む人に分からない。</summary>
    public static string WithCode(Operation operation) => $"{Of(operation)}（{operation.Id}）";

    /// <summary>起動時の検査：すべての操作に、重ならず、区切りを含まない言葉がある。違えば <see cref="InvalidOperationException"/>（アプリを起動しない）。</summary>
    public static void EnsureComplete()
    {
        var missing = Operation.All.Where(o => !Words.TryGetValue(o, out var word) || string.IsNullOrWhiteSpace(word) || word.Contains(Separator, StringComparison.Ordinal)).Select(o => o.Id).ToList();
        if (missing.Count > 0 || Words.Values.Distinct(StringComparer.Ordinal).Count() != Words.Count)
        {
            throw new InvalidOperationException($"操作の言葉の表（OperationWording）が足りないか、同じ言葉が重なっています：{string.Join("、", missing)}");
        }
    }
}
