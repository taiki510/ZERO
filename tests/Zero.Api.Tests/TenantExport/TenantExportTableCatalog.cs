namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// DB のすべての表の、医療機関の書き出しでの振り分け（#597。docs/specs/tenant-export.md 4.2節）。
/// <see cref="TenantExportTableCoverageTests"/> が、DB のカタログ（pg_class）の表と、実際の書き出しの目録（files・scope）の両方とこの一覧を突き合わせる。
/// 新しい表を作ったら、移行と権限の一覧（DatabasePrivilegeManifest）と同じPRで、ここにも振り分けを1行足す。足し忘れると、その表の名前を挙げて試験が落ちる。
/// 実装の定数は読まない（試験のデータとして書き写したもの）。
/// </summary>
internal static class TenantExportTableCatalog
{
    /// <summary>振り分けの種類。</summary>
    internal enum Kind
    {
        /// <summary>書き出す。<see cref="Disposition.Detail"/> は項目の種類（目録の files の itemType）。</summary>
        Exported,

        /// <summary>書き出さず、取り込みで書き出した行から作り直す（いまの状態の行など。4.1節）。</summary>
        Rebuilt,

        /// <summary>目録に書く（tenancy.tenant。目録の tenant）。</summary>
        Manifest,

        /// <summary>範囲の外。<see cref="Disposition.Detail"/> は目録の scope.excluded の area（書き出しを使う人に、欠けていることが見える）。</summary>
        Excluded,

        /// <summary>決めて書き出さない（認証のデータ・一時的な状態・マスタ）。<see cref="Disposition.Detail"/> は目録の scope.notExported の値。</summary>
        NotExported,

        /// <summary>医療機関のデータでない（移行の記録・システム全体の情報）。tenant_id の列を持たないこと（試験が確かめる）。</summary>
        NotTenantData,
    }

    internal sealed record Disposition(Kind Kind, string Detail);

    private static Disposition Exported(string itemType) => new(Kind.Exported, itemType);
    private static Disposition Same(string table) => new(Kind.Exported, table);
    private static readonly Disposition Rebuilt = new(Kind.Rebuilt, "");
    private static Disposition Excluded(string area) => new(Kind.Excluded, area);
    private static Disposition NotExported(string category) => new(Kind.NotExported, category);
    private static Disposition NotTenantData(string reason) => new(Kind.NotTenantData, reason);

    private const string Migrations = "移行の記録（目録の producer.migrations に名前だけ書く）";

    /// <summary>キーは schema.table。</summary>
    internal static readonly IReadOnlyDictionary<string, Disposition> Tables = new Dictionary<string, Disposition>(StringComparer.Ordinal)
    {
        ["platform.__ef_migrations_history"] = NotTenantData(Migrations),
        ["platform.instance"] = NotTenantData("システム全体の情報で、医療機関のデータではない（4.2節）"),
        ["platform.environment_event"] = Excluded("auth_history"), // #1643。この DB がどの環境のものかの記録。移した先の環境は、移した先の記録が表す（db-backup-restore.md 5.2）
        ["tenancy.__ef_migrations_history"] = NotTenantData(Migrations),
        ["tenancy.tenant"] = new(Kind.Manifest, "tenant"),
        ["tenancy.tenant_origin"] = Excluded("auth_history"), // #1643
        ["tenancy.import_event"] = NotTenantData("取り込み先の DB での取り込みの記録で、医療機関の記録ではない（tenant-import-retry.md 6.1節）"),

        ["access.__ef_migrations_history"] = NotTenantData(Migrations),
        ["access.user_account"] = Exported("access.user"), // 一部の列だけ（書き出さない列は TenantExportTestBase.InScope）
        ["access.staff"] = Same("access.staff"), // 登録の要求の番号は書き出さない（TenantExportTestBase.InScope）
        ["access.staff_role_change"] = Same("access.staff_role_change"),
        ["access.user_usage_change"] = Same("access.user_usage_change"),
        ["access.staff_change_request"] = Same("access.staff_change_request"),
        ["access.staff_change_decision"] = Same("access.staff_change_decision"),
        ["access.session"] = NotExported("sessions"),
        ["access.password_reset"] = NotExported("credentials"),
        ["access.login_source_state"] = NotExported("transient_state"),
        ["access.login_source_cleanup"] = NotExported("transient_state"),
        ["access.auth_event"] = Excluded("auth_history"),
        // #84 の実装C。書き出さない。鍵は持たず、認証の出来事の履歴（性格「確定版・保存期間あり」）なので、範囲の外として目録に見せる（staff-administration.md 14節、tenant-export.md 35節）
        ["access.second_factor_change"] = Excluded("auth_history"),
        ["access.operator_account_action"] = Excluded("auth_history"), // #84 の実装D。運用者の操作の理由と認めた接続元（staff-administration.md 14節）
        ["access.recovery_opening"] = Excluded("auth_history"), // #1643。環境ごとの門の記録。移した先では、その環境の記録から始める（db-backup-restore.md 5.2）
        ["access.recovery_reviewer"] = Excluded("auth_history"),
        ["access.user_notice_ack"] = Excluded("auth_history"), // #84 の実装E。本人が知らせを確かめた記録。知らせのもと（再設定・2つ目の要素・運用者の操作）も書き出さない（staff-administration.md 14節）
        ["access.authorization_denial"] = Excluded("auth_history"),
        ["access.auth_setting"] = Excluded("settings"),
        ["access.approval_policy"] = Excluded("settings"), // #84。取り込んだ先は「兼務を認めない」から始める（staff-administration.md 14節）
        ["access.approval_policy_change"] = Excluded("settings"),
        ["access.permission_setting"] = Excluded("settings"),
        ["access.permission_setting_change"] = Excluded("settings"),
        ["access.auth_setting_change"] = Excluded("settings"), // #84 の実装F。認証の設定の変更の履歴。今の値（access.auth_setting）も書き出さない（staff-administration.md 14節）
        ["access.security_review"] = Excluded("settings"), // #84 の実装F。確かめた記録は書き出さない設定の写しなので、移した先では一度も確かめていないことにする（同）
        // 医療機関の届け出た情報の版（#910、prescription-slips.md 13節。tenant-export.md 22節、形の版20）。全列を書き出す。
        ["access.facility_profile_version"] = Same("access.facility_profile_version"),

        ["audit.__ef_migrations_history"] = NotTenantData(Migrations),
        ["audit.audit_entry"] = Same("audit.audit_entry"), // 記録庫として（4.1節）
        ["audit.chain_checkpoint"] = Same("audit.chain_checkpoint"),
        ["audit.setting_change"] = Excluded("settings"),

        ["patients.__ef_migrations_history"] = NotTenantData(Migrations),
        ["patients.patient"] = Same("patients.patient"),
        ["patients.patient_number_counter"] = Same("patients.patient_number_counter"),
        ["patients.patient_number_recovery"] = Excluded("auth_history"), // #1643。移した先は、取り込んだ医療機関としてもう一度確かめる
        ["patients.demographics_version"] = Same("patients.demographics_version"),
        ["patients.registration_dismissed_candidate"] = Same("patients.registration_dismissed_candidate"),
        ["patients.correction_review_acknowledgement"] = Same("patients.correction_review_acknowledgement"),
        ["patients.identity_link"] = Same("patients.identity_link"),
        ["patients.identity_link_removal"] = Same("patients.identity_link_removal"),
        // 患者の背景（アレルギー・既往歴・他院の処方薬。#89）。#597 で見つけた漏れを #609 で範囲に足した（tenant-export.md 30節。形の版31）。全列を書き出す
        ["patients.background_entry"] = Same("patients.background_entry"),
        ["patients.allergy_entry_version"] = Same("patients.allergy_entry_version"),
        ["patients.medical_history_entry_version"] = Same("patients.medical_history_entry_version"),
        ["patients.outside_medication_entry_version"] = Same("patients.outside_medication_entry_version"),
        ["patients.background_section_event"] = Same("patients.background_section_event"),
        // 保険の記録（#90）。#612 で範囲に足した（目録の excluded から patient_insurance を外す。tenant-export.md 4.2節・insurance.md 8節）
        ["patients.insurance"] = Same("patients.insurance"),
        ["patients.insurance_version"] = Same("patients.insurance_version"),
        ["patients.insurance_verification"] = Same("patients.insurance_verification"),
        ["patients.insurance_review_acknowledgement"] = Same("patients.insurance_review_acknowledgement"),

        ["reception.__ef_migrations_history"] = NotTenantData(Migrations),
        ["reception.department"] = Same("reception.department"),
        ["reception.department_change"] = Same("reception.department_change"), // 診療科の変更の記録（#1635。形の版40）
        ["reception.encounter"] = Same("reception.encounter"),
        ["reception.encounter_status_change"] = Same("reception.encounter_status_change"),
        ["reception.encounter_state"] = Rebuilt,
        ["reception.patient_day"] = Rebuilt,
        ["reception.appointment"] = Same("reception.appointment"),
        ["reception.appointment_event"] = Same("reception.appointment_event"),
        ["reception.appointment_state"] = Rebuilt,
        ["reception.encounter_insurance_selection"] = Same("reception.encounter_insurance_selection"),
        ["reception.encounter_insurance_selection_member"] = Same("reception.encounter_insurance_selection_member"),
        ["reception.encounter_eligibility_check"] = Same("reception.encounter_eligibility_check"),
        ["reception.setting_change"] = Same("reception.setting_change"), // 受付の設定（状態の表示名）の変更の記録（#545。形の版21）
        // 問診（#546、questionnaire-intake.md 11節。形の版24）。今の変更の番号は変更の最大の番号から作り直す。画像のバイト列は1枚1ファイル（目録の files に1枚ごとの行）
        ["reception.questionnaire_item"] = Same("reception.questionnaire_item"),
        ["reception.questionnaire_item_change"] = Same("reception.questionnaire_item_change"),
        ["reception.questionnaire"] = Same("reception.questionnaire"),
        ["reception.questionnaire_change"] = Same("reception.questionnaire_change"),
        ["reception.questionnaire_state"] = Rebuilt,
        ["reception.questionnaire_link"] = Same("reception.questionnaire_link"),
        ["reception.questionnaire_unlink"] = Same("reception.questionnaire_unlink"),
        ["reception.questionnaire_entry_version"] = Same("reception.questionnaire_entry_version"),
        ["reception.questionnaire_answer"] = Same("reception.questionnaire_answer"),
        ["reception.questionnaire_image"] = Same("reception.questionnaire_image"),
        ["reception.questionnaire_image_content"] = Same("reception.questionnaire_image_content"),
        ["reception.questionnaire_image_removal"] = Same("reception.questionnaire_image_removal"),
        ["reception.questionnaire_confirmation"] = Same("reception.questionnaire_confirmation"),

        ["records.__ef_migrations_history"] = NotTenantData(Migrations),
        ["records.clinical_record"] = Same("records.clinical_record"),
        ["records.record_draft"] = Same("records.record_draft"),
        ["records.record_version"] = Same("records.record_version"),
        ["records.record_voiding"] = Same("records.record_voiding"),
        ["records.record_draft_discard"] = Same("records.record_draft_discard"),
        ["records.nutrition_record_read"] = Same("records.nutrition_record_read"), // #538（nutrition-records.md 10節）
        ["records.nutrition_record_void_ack"] = Same("records.nutrition_record_void_ack"),
        ["records.measurement_item"] = Same("records.measurement_item"), // #531（tenant-export.md 18節）
        ["records.measurement_item_change"] = Same("records.measurement_item_change"),
        ["records.preinterview"] = Same("records.preinterview"),
        ["records.preinterview_version"] = Same("records.preinterview_version"),
        ["records.preinterview_measurement"] = Same("records.preinterview_measurement"),
        ["records.preinterview_voiding"] = Same("records.preinterview_voiding"),
        ["records.record_template"] = Same("records.record_template"), // #547（record-templates.md 9節）
        ["records.record_template_item"] = Same("records.record_template_item"),
        ["records.record_template_choice"] = Same("records.record_template_choice"),
        ["records.record_draft_quotation"] = Same("records.record_draft_quotation"), // #535（tenant-export.md 29節）
        ["records.record_version_quotation"] = Same("records.record_version_quotation"),
        // 記録の版の印刷（#550 の D、documents.md 7.4.4）
        ["records.record_version_print"] = Same("records.record_version_print"),
        ["records.record_version_print_lab_link"] = Same("records.record_version_print_lab_link"),

        ["orders.__ef_migrations_history"] = NotTenantData(Migrations),
        ["orders.master_release"] = NotExported("order_masters"), // 版の参照（orders.master_reference）だけを書く（15.2）
        ["orders.master_current"] = NotExported("order_masters"),
        ["orders.drug"] = NotExported("order_masters"),
        ["orders.drug_unit"] = NotExported("order_masters"),
        ["orders.drug_total_unit"] = NotExported("order_masters"), // #911 投与総量の単位（drug_unit と同じく、出典・版で埋め込みのマスタから読み直す）
        ["orders.usage"] = NotExported("order_masters"),
        ["orders.disease_master"] = NotExported("order_masters"),
        ["orders.disease_modifier_master"] = NotExported("order_masters"),
        ["orders.lab_test"] = NotExported("order_masters"), // 検査マスタ（#532）。版の参照だけを書く（ADR-0039）
        // 検査の指示・検査のセット（#532）と検査結果（#533）。#733 で書き出しの範囲に入れた（tenant-export.md 20.4。形の版16）
        ["orders.lab_set"] = Same("orders.lab_set"),
        ["orders.lab_set_item"] = Same("orders.lab_set_item"),
        ["orders.lab_order"] = Same("orders.lab_order"),
        ["orders.lab_order_content"] = Same("orders.lab_order_content"),
        ["orders.lab_order_item"] = Same("orders.lab_order_item"),
        ["orders.lab_order_draft"] = Same("orders.lab_order_draft"),
        ["orders.lab_order_version"] = Same("orders.lab_order_version"),
        ["orders.lab_order_number"] = Same("orders.lab_order_number"), // 検査の依頼番号と連番（#1629、specimen-collection.md 8節。形の版41から）
        ["orders.lab_order_number_counter"] = Same("orders.lab_order_number_counter"),
        ["orders.lab_order_cancellation"] = Same("orders.lab_order_cancellation"),
        ["orders.lab_result_source"] = Same("orders.lab_result_source"),
        ["orders.lab_result_import"] = Same("orders.lab_result_import"),
        ["orders.lab_report"] = Same("orders.lab_report"),
        ["orders.lab_result"] = Same("orders.lab_result"),
        ["orders.lab_result_link"] = Same("orders.lab_result_link"),
        ["orders.lab_result_unlink"] = Same("orders.lab_result_unlink"),
        ["orders.lab_result_import_rejection"] = Same("orders.lab_result_import_rejection"),
        // 検査結果の訂正・医師の確認・既読・拒んだ訂正（#534、lab-results-review.md 12節。形の版18から）
        ["orders.lab_report_correction"] = Same("orders.lab_report_correction"),
        ["orders.lab_result_review"] = Same("orders.lab_result_review"),
        ["orders.lab_result_review_item"] = Same("orders.lab_result_review_item"),
        ["orders.lab_result_unlink_ack"] = Same("orders.lab_result_unlink_ack"),
        ["orders.lab_result_import_rejection_report"] = Same("orders.lab_result_import_rejection_report"),
        ["orders.lab_result_blocked_correction_ack"] = Same("orders.lab_result_blocked_correction_ack"),
        // 検査結果への対応の種類・指示・記録・取り下げ・3つの確かめ（#949、lab-result-followups.md 12節、tenant-export.md 26節。形の版26から）
        ["orders.lab_followup_kind"] = Same("orders.lab_followup_kind"),
        ["orders.lab_followup"] = Same("orders.lab_followup"),
        ["orders.lab_followup_action"] = Same("orders.lab_followup_action"),
        ["orders.lab_followup_withdrawal"] = Same("orders.lab_followup_withdrawal"),
        ["orders.lab_followup_correction_ack"] = Same("orders.lab_followup_correction_ack"),
        ["orders.lab_followup_unlink_ack"] = Same("orders.lab_followup_unlink_ack"),
        ["orders.lab_followup_blocked_ack"] = Same("orders.lab_followup_blocked_ack"),
        // Orders の設定（#534、lab-results-review.md 5.6・12節。継続管理の前例どおり、変更の記録を書き出し、いまの値は作り直す）
        ["orders.setting"] = Rebuilt,
        ["orders.setting_change"] = Same("orders.setting_change"),
        // 栄養指導の依頼（#537）。範囲の外のまま #733 より先に main に入ったので、#733 で検査と一緒に入れた（tenant-export.md 20節、#733 の受入条件1。PR #766 の PM の回答）
        ["orders.nutrition_request"] = Same("orders.nutrition_request"),
        ["orders.nutrition_request_draft"] = Same("orders.nutrition_request_draft"),
        ["orders.nutrition_request_version"] = Same("orders.nutrition_request_version"),
        ["orders.nutrition_request_cancellation"] = Same("orders.nutrition_request_cancellation"),
        ["orders.nutrition_request_acceptance"] = Same("orders.nutrition_request_acceptance"),
        ["orders.nutrition_request_cancellation_ack"] = Same("orders.nutrition_request_cancellation_ack"), // #538（nutrition-records.md 10節）
        ["orders.prescription"] = Same("orders.prescription"),
        ["orders.prescription_content"] = Same("orders.prescription_content"),
        ["orders.prescription_line"] = Same("orders.prescription_line"),
        ["orders.prescription_line_timing_dose"] = Same("orders.prescription_line_timing_dose"),
        ["orders.prescription_draft"] = Same("orders.prescription_draft"),
        ["orders.prescription_version"] = Same("orders.prescription_version"),
        ["orders.prescription_cancellation"] = Same("orders.prescription_cancellation"),
        ["orders.disease"] = Same("orders.disease"),
        ["orders.disease_content"] = Same("orders.disease_content"),
        ["orders.disease_content_modifier"] = Same("orders.disease_content_modifier"),
        ["orders.disease_version"] = Same("orders.disease_version"),
        ["orders.disease_cancellation"] = Same("orders.disease_cancellation"), // 病名の取消（#470、diseases.md 15.9）
        // 次回の目安と版（#539、next-visit-guide.md 5.5。tenant-export.md 21節、形の版19）。設定 orders.next_visit_guide.overdue_after_days の置き場所
        // orders.setting・orders.setting_change は #534 の行（上）のとおり書き出す。
        ["orders.next_visit_guide"] = Same("orders.next_visit_guide"),
        ["orders.next_visit_guide_version"] = Same("orders.next_visit_guide_version"),
        // 処方箋の発行・交付・始末・出さないの記録（#541、prescription-slips.md 13節。tenant-export.md 27節、形の版27）
        ["orders.prescription_slip"] = Same("orders.prescription_slip"),
        ["orders.prescription_slip_handover"] = Same("orders.prescription_slip_handover"),
        ["orders.prescription_slip_settlement"] = Same("orders.prescription_slip_settlement"),
        ["orders.prescription_slip_waiver"] = Same("orders.prescription_slip_waiver"),
        // 文書と様式（#550、documents.md 11節、tenant-export.md 31節。形の版33）
        ["documents.__ef_migrations_history"] = NotTenantData(Migrations),
        ["documents.template"] = Same("documents.template"),
        ["documents.template_version"] = Same("documents.template_version"),
        ["documents.template_field"] = Same("documents.template_field"),
        ["documents.template_choice"] = Same("documents.template_choice"),
        ["documents.template_field_lab_item"] = Same("documents.template_field_lab_item"),
        ["documents.document"] = Same("documents.document"),
        ["documents.document_draft"] = Same("documents.document_draft"),
        ["documents.draft_field"] = Same("documents.draft_field"),
        ["documents.draft_choice"] = Same("documents.draft_choice"),
        ["documents.draft_source"] = Same("documents.draft_source"),
        ["documents.document_version"] = Same("documents.document_version"),
        ["documents.version_field"] = Same("documents.version_field"),
        ["documents.version_choice"] = Same("documents.version_choice"),
        ["documents.version_source"] = Same("documents.version_source"),
        ["documents.draft_discard"] = Same("documents.draft_discard"),
        ["documents.document_cancellation"] = Same("documents.document_cancellation"),
        ["documents.document_notice_ack"] = Same("documents.document_notice_ack"),
        // 印刷・交付・渡し方・設定（#550 の C。形の版35）。いまの設定は、変更の記録から作り直す
        ["documents.document_print"] = Same("documents.document_print"),
        ["documents.document_handover"] = Same("documents.document_handover"),
        ["documents.handover_method"] = Same("documents.handover_method"),
        ["documents.setting"] = Rebuilt,
        ["documents.setting_change"] = Same("documents.setting_change"),

        ["billing_link.__ef_migrations_history"] = NotTenantData(Migrations),
        ["billing_link.patient_link"] = Same("billing_link.patient_link"),
        ["billing_link.patient_link_current"] = Rebuilt,
        ["billing_link.physician_link"] = Same("billing_link.physician_link"),
        ["billing_link.physician_link_current"] = Rebuilt,
        ["billing_link.department_link"] = Same("billing_link.department_link"),
        ["billing_link.department_link_current"] = Rebuilt,
        ["billing_link.submission"] = Same("billing_link.submission"),
        ["billing_link.submission_attempt"] = Same("billing_link.submission_attempt"),
        ["billing_link.submission_attempt_result"] = Same("billing_link.submission_attempt_result"),
        ["billing_link.submission_drug_item"] = Same("billing_link.submission_drug_item"),
        ["billing_link.submission_drug_item_timing"] = Same("billing_link.submission_drug_item_timing"),
        ["billing_link.submission_disease_item"] = Same("billing_link.submission_disease_item"),
        ["billing_link.submission_lab_item"] = Same("billing_link.submission_lab_item"), // #543（形の版25）
        ["billing_link.submission_nutrition_item"] = Same("billing_link.submission_nutrition_item"), // #543（形の版25）
        ["billing_link.visit_link"] = Same("billing_link.visit_link"),
        ["billing_link.awaiting_billing_mark"] = Same("billing_link.awaiting_billing_mark"),
        ["billing_link.manual_resolution"] = Same("billing_link.manual_resolution"),
        ["billing_link.setting_change"] = Same("billing_link.setting_change"),
        ["billing_link.reconciliation_run"] = Same("billing_link.reconciliation_run"),
        ["billing_link.reconciliation_item"] = Same("billing_link.reconciliation_item"),
        ["billing_link.receipt_visit_list_view"] = Same("billing_link.receipt_visit_list_view"),
        ["billing_link.auto_send_request"] = Same("billing_link.auto_send_request"),
        ["billing_link.auto_send_outcome"] = Same("billing_link.auto_send_outcome"),
        ["billing_link.auto_resend_stop"] = Same("billing_link.auto_resend_stop"),
        ["billing_link.settlement_inquiry"] = Same("billing_link.settlement_inquiry"),
        ["billing_link.settlement_invoice"] = Same("billing_link.settlement_invoice"),
        ["billing_link.settlement_confirmation"] = Same("billing_link.settlement_confirmation"),
        ["billing_link.settlement_confirmed_invoice"] = Same("billing_link.settlement_confirmed_invoice"),
        // 保険の組合せ番号の対応（#611、insurance.md 9節）。指す先の保険の4表と一緒に #612 で範囲に足した（tenant-export.md 4.2節）
        ["billing_link.insurance_combination_link"] = Same("billing_link.insurance_combination_link"),
        ["billing_link.insurance_combination_member"] = Same("billing_link.insurance_combination_member"),
        ["billing_link.insurance_combination_link_removal"] = Same("billing_link.insurance_combination_link_removal"),

        // 診療支援層の保存先（#273）。#560 で範囲に足した（17.4節。設定は変更の記録から作り直す）
        ["care.__ef_migrations_history"] = NotTenantData(Migrations),
        ["care.enrollment"] = Same("care.enrollment"),
        ["care.enrollment_primary_staff_change"] = Same("care.enrollment_primary_staff_change"), // #557（care-enrollment.md 8.4）
        ["care.extraction_run"] = Same("care.extraction_run"),
        ["care.task"] = Same("care.task"),
        ["care.task_trigger"] = Same("care.task_trigger"),
        ["care.task_assignment"] = Same("care.task_assignment"),
        ["care.contact_attempt"] = Same("care.contact_attempt"),
        ["care.setting"] = Rebuilt,
        ["care.setting_change"] = Same("care.setting_change"),
        ["care.source_patient_lookup"] = Same("care.source_patient_lookup"),
    };

    /// <summary>表に対応しない項目の種類（書き出しにあってよいもの）。マスタの版の参照（15.2）。</summary>
    /// <summary>
    /// 1件1ファイルのバイト列の項目の種類と、その親の行の項目の種類（#546、questionnaire-intake.md 11節）。目録の files にバイト列の1件ごとの行を持つので、
    /// 親の行が0件の書き出しには行がない（<see cref="TenantExportTableCoverageTests"/> が親の件数で見分ける）。
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> BlobItemTypes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["reception.questionnaire_image_content"] = "reception.questionnaire_image",
    };

    internal static readonly IReadOnlySet<string> ItemTypesWithoutTable =new HashSet<string>(StringComparer.Ordinal) { "orders.master_reference" };
}
