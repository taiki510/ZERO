using Microsoft.Extensions.Configuration;
using Npgsql;
using Zero.Api;

namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 表の性格ごとの禁止の規則と、性格を持つ表の名前（ADR-0013「試験の形」、docs/specs/db-roles.md 6.2節「性格ごとの禁止」）。
/// 関門のファイルにする（scripts/protected-paths.regex に載せるのは T-02c）。権限の一覧 <see cref="DatabasePrivilegeManifest"/> と分けてあるのは、
/// 同じPRで表の性格を「その他」に書き換えて禁止の権限を足すと、1つのファイルなら両方の試験が通ってしまうため。
/// このファイルを変えるのは、性格（監査ログ・確定版・保存期間あり）を持つ表を足すときと、規則を変えるときだけ。ふつうの表の追加では変えない。
/// </summary>
internal static class DatabasePrivilegeRules
{
    /// <summary>
    /// 性格を持つ表（キーは schema.table、値は "audit"・"finalized"・"retention" の部分集合）。性格のない「その他」の表は載せない。
    /// 一覧 <see cref="DatabasePrivilegeManifest.Tables"/> の性格は、この写しで、食い違えば試験が落ちる。
    /// 監査ログの表は #86（docs/specs/audit-integrity-chain.md 3.1・3.3・12節）。追記だけ（NFR-017 の1）。
    /// "audit" の表は、起動時の確かめの一覧 <see cref="Zero.Modules.Audit.AuditModule.AppendOnlyTables"/> にも載っていること
    /// （<see cref="DatabasePrivilegeRulesGateTests"/> が確かめる）。
    /// </summary>
    internal static IReadOnlyDictionary<string, string[]> Characters { get; } =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["audit.audit_entry"] = ["audit"],
            ["audit.chain_checkpoint"] = ["audit"],
            ["audit.setting_change"] = ["audit"],

            // 医療機関の届け出た情報の版（#910、docs/specs/prescription-slips.md 5.1・5.7、ADR-0056 の決定4）。追記だけで、確定版・保存期間あり
            // （移行 20261217163618_FacilityProfileVersions が zero_app に SELECT・INSERT だけを与える）。起動時の確かめの一覧 AccessModule.AppendOnlyTables にも載っている。
            ["access.facility_profile_version"] = ["finalized", "retention"],
            // 職員の利用状態（停止・解除・無効化）の変更の履歴（#84、docs/specs/staff-administration.md 5.5、ADR-0065）。追記だけで、確定版・保存期間あり
            // （移行 20261226073115_StaffUsageStatus が zero_app に SELECT・INSERT だけを与える）。起動時の確かめの一覧 AccessModule.AppendOnlyTables にも載っている。
            ["access.user_usage_change"] = ["finalized", "retention"],
            // 職種の変更の履歴・権限の変更の申請・その決定・兼務の設定の変更の履歴（#84 の実装B、docs/specs/staff-administration.md 5.3・5.4・5.6、ADR-0065）。
            // 追記だけで、確定版・保存期間あり（誰が申請し、誰が承認したかを書き換えさせない。移行 20261226211703_StaffChangeApproval と、職種の履歴は
            // 20261202014643_StaffRolesAndOperationAuthorization が zero_app に SELECT・INSERT だけを与える）。起動時の確かめの一覧 AccessModule.AppendOnlyTables にも載っている。
            // 兼務の今の値（access.approval_policy）は UPDATE のある「その他」なので載せない。
            ["access.staff_role_change"] = ["finalized", "retention"],
            ["access.staff_change_request"] = ["finalized", "retention"],
            ["access.staff_change_decision"] = ["finalized", "retention"],
            ["access.approval_policy_change"] = ["finalized", "retention"],
            // 2つ目の要素の登録・再登録・解除の記録（#84 の実装C、docs/specs/staff-administration.md 5.8）。追記だけで、確定版・保存期間あり（誰がどの方法で本人を確かめて登録したかを書き換えさせない。
            // 移行 20261227062006_StaffRegistration が zero_app に SELECT・INSERT だけを与える）。起動時の確かめの一覧 AccessModule.AppendOnlyTables にも載っている。
            ["access.second_factor_change"] = ["finalized", "retention"],
            // 運用者がロックを解いた・管理者を戻した理由（#84 の実装D、docs/specs/staff-administration.md 5.10）。追記だけで、確定版・保存期間あり。書くのは所有者の接続の運用者のコマンドだけ
            // （移行 20261227152225_OperatorAccountActions が zero_app に SELECT だけを与える）。起動時の確かめの一覧 AccessModule.AppendOnlyTables にも載っている。
            ["access.operator_account_action"] = ["finalized", "retention"],
            // 本人が知らせを確かめた記録（#84 の実装E、docs/specs/staff-administration.md 5.8・9節）。追記だけで、確定版・保存期間あり（いつ知らせを確かめたかを書き換えさせない。
            // 移行 20261228094358_UserNoticeAcks が zero_app に SELECT・INSERT だけを与える）。起動時の確かめの一覧 AccessModule.AppendOnlyTables にも載っている。
            ["access.user_notice_ack"] = ["finalized", "retention"],
            // 権限の設定と認証の設定の変更の履歴、安全設定を確かめた記録（#84 の実装F、docs/specs/staff-administration.md 5.8・5.9・11章）。追記だけで、確定版・保存期間あり
            // （だれが何を緩め、だれが承認し、いつ確かめたかを書き換えさせない。兼務の変更の履歴と同じ）。zero_app に SELECT・INSERT だけを与えるのは、移行 20261228170524_SecuritySettings と、
            // 権限の設定の履歴は 20261202014643_StaffRolesAndOperationAuthorization。起動時の確かめの一覧 AccessModule.AppendOnlyTables にも載っている。
            // 設定の今の値（access.permission_setting・access.auth_setting）は UPDATE のある「その他」なので載せない。
            ["access.permission_setting_change"] = ["finalized", "retention"],
            ["access.auth_setting_change"] = ["finalized", "retention"],
            ["access.security_review"] = ["finalized", "retention"],

            // 環境の記録（戻した環境かどうか）・医療機関を作った場所・職員を入れる門を開けた記録・見直し役・患者番号を確かめた記録
            // （#1643、docs/specs/db-backup-restore.md 5.2・5.3・6.2・6.3、ADR-0072）。どれも追記だけで、確定版・保存期間あり（書き換えや削除ができると、閉じている門が開く・
            // だれが何を確かめて開けたかが消える）。書くのは所有者の接続の運用者のコマンドと移行だけで、移行 20270102100730_EnvironmentEvents・20270102100734_TenantOrigins・
            // 20270102100740_RecoveryDoor・20270102100746_PatientNumberRecovery が zero_app に SELECT だけを与える。所有者の書き換え・削除・TRUNCATE もトリガーが拒む。
            // 起動時の確かめの一覧 PlatformModule・TenancyModule・AccessModule・PatientsModule の AppendOnlyTables にも載っている。
            ["platform.environment_event"] = ["finalized", "retention"],
            ["tenancy.tenant_origin"] = ["finalized", "retention"],
            ["access.recovery_opening"] = ["finalized", "retention"],
            ["access.recovery_reviewer"] = ["finalized", "retention"],
            ["patients.patient_number_recovery"] = ["finalized", "retention"],

            // 患者と基本情報の版・印などの記録（#87、docs/specs/patients.md 4節）。行を書き換え・削除させない（REQ-201 の2、REQ-208 の1・4、REQ-209 の6）。
            ["patients.patient"] = ["finalized", "retention"],
            ["patients.demographics_version"] = ["finalized", "retention"],
            ["patients.registration_dismissed_candidate"] = ["finalized", "retention"],
            ["patients.correction_review_acknowledgement"] = ["finalized", "retention"],
            ["patients.identity_link"] = ["finalized", "retention"],
            ["patients.identity_link_removal"] = ["finalized", "retention"],

            // アレルギー・既往歴・他院の処方薬の件・版・区分の台帳（#89、docs/specs/patient-background.md 4節）。追記だけで、行を書き換え・削除させない（REQ-205 の4、REQ-206 の3、HZ-404）。
            ["patients.background_entry"] = ["finalized", "retention"],
            ["patients.allergy_entry_version"] = ["finalized", "retention"],
            ["patients.medical_history_entry_version"] = ["finalized", "retention"],
            ["patients.outside_medication_entry_version"] = ["finalized", "retention"],
            ["patients.background_section_event"] = ["finalized", "retention"],
            // 保険の記録（#90、docs/specs/insurance.md 4節）。件・版・確かめた日と方法・確かめ終わりは追記だけ（REQ-207 の5、REQ-208 の5）。
            ["patients.insurance"] = ["finalized", "retention"],
            ["patients.insurance_version"] = ["finalized", "retention"],
            ["patients.insurance_verification"] = ["finalized", "retention"],
            ["patients.insurance_review_acknowledgement"] = ["finalized", "retention"],

            // 受付と状態の遷移（#244、docs/specs/visit-flow.md 5.1節）。受付と遷移は追記だけ（誰がいつ受け付け・取り消したか、その理由を書き換えさせない）。
            // いまの状態は遷移に合わせて UPDATE するが、消させない。
            ["reception.encounter"] = ["finalized", "retention"],
            ["reception.encounter_status_change"] = ["finalized", "retention"],
            ["reception.encounter_state"] = ["retention"],

            // 予約と予約の出来事（#345、docs/specs/appointments.md 5.1節）。予約と出来事は追記だけ（誰がいつ作り・変え・取り消したか、その理由を書き換えさせない）。
            // いまの状態は出来事に合わせて UPDATE するが、消させない。
            ["reception.appointment"] = ["finalized", "retention"],
            ["reception.appointment_event"] = ["finalized", "retention"],
            ["reception.appointment_state"] = ["retention"],

            // 受付の保険の選択・選択の中身・受付の資格確認（#530、docs/specs/reception-insurance.md 5節）。3つとも追記だけ（誰がいつどの保険を選び、
            // どう確かめたかを書き換えさせない。選び直し・誤りの直しは行を足す）。
            ["reception.encounter_insurance_selection"] = ["finalized", "retention"],
            ["reception.encounter_insurance_selection_member"] = ["finalized", "retention"],
            ["reception.encounter_eligibility_check"] = ["finalized", "retention"],

            // 受付の設定（状態の表示名）の変更の記録（#545、reception-list-remaining.md 6.3）。追記だけで、billing_link.setting_change・care.setting_change と
            // 同じく確定版だけ（保存期間は M5 の要求で決める）。
            ["reception.setting_change"] = ["finalized"],

            // 問診の取り込みと確認（#546、docs/specs/questionnaire-intake.md 5.0、移行 20261218100000_QuestionnaireIntake）。問診・変更・結び付け・外した記録・回答の版・
            // 回答・画像・画像の中身・画像の取り下げ・確認は追記だけ（SELECT・INSERT だけ）で、確定版・保存期間あり。
            // 項目の一覧（questionnaire_item）と今の変更の番号（questionnaire_state）は UPDATE まで与える「その他」なので載せない（書き換えさせない列はトリガーが拒む）。
            // DatabasePrivilegeManifest.Tables の問診の13表の行と同じ。
            ["reception.questionnaire_item_change"] = ["finalized", "retention"],
            ["reception.questionnaire"] = ["finalized", "retention"],
            ["reception.questionnaire_change"] = ["finalized", "retention"],
            ["reception.questionnaire_link"] = ["finalized", "retention"],
            ["reception.questionnaire_unlink"] = ["finalized", "retention"],
            ["reception.questionnaire_entry_version"] = ["finalized", "retention"],
            ["reception.questionnaire_answer"] = ["finalized", "retention"],
            ["reception.questionnaire_image"] = ["finalized", "retention"],
            ["reception.questionnaire_image_content"] = ["finalized", "retention"],
            ["reception.questionnaire_image_removal"] = ["finalized", "retention"],
            ["reception.questionnaire_confirmation"] = ["finalized", "retention"],

            // 診療録の記録・下書き・確定した版（#245、docs/specs/visit-flow.md 5.2節、ADR-0024）。記録と確定した版は追記だけ（REQ-320 の3）。
            // 下書きは書き換えるが消させない。
            ["records.clinical_record"] = ["finalized", "retention"],
            ["records.record_draft"] = ["retention"],
            ["records.record_version"] = ["finalized", "retention"],

            // 記録の取消と下書きの破棄（#422、docs/specs/record-corrections.md 5.1節、ADR-0037）。どちらも追記だけ（誰がいつ何の理由で取消・破棄したかを書き換えさせない）。
            // 起動時の確かめの一覧 RecordsModule.AppendOnlyTables と同じ。
            ["records.record_voiding"] = ["finalized", "retention"],
            ["records.record_draft_discard"] = ["finalized", "retention"],
            // O欄への引用（#535、record-quotations.md 5節）。下書きの引用は、外した印を付けるために UPDATE があるので "finalized" にしない（record_draft と同じ）。
            ["records.record_draft_quotation"] = ["retention"],
            ["records.record_version_quotation"] = ["finalized", "retention"],
            // 記録の版を刷った事実と、刷ったときに生きていた検査結果の結び付け（#550 の D、docs/specs/documents.md 7.4.4）。どちらも追記だけで、確定版・保存期間あり
            // （移行 20261226082542_RecordVersionPrints が zero_app に SELECT・INSERT だけを与え、所有者の書き換え・削除・TRUNCATE もトリガーが拒む）。
            // 起動時の確かめの一覧 RecordsModule.AppendOnlyTables と同じ。
            ["records.record_version_print"] = ["finalized", "retention"],
            ["records.record_version_print_lab_link"] = ["finalized", "retention"],

            // 予診（#531、docs/specs/preinterview.md 5.1節、ADR-0043）。予診・版・測定値・取消は追記だけ（訂正は新しい版、取消は追記の行。REQ-106、REQ-320 の3）。
            // 測定の項目の変更の履歴も追記だけ。設計メモ 5.1 は「監査ログ」とするが、性格 "audit" は監査モジュールの表（AuditModule.AppendOnlyTables）に限るので、
            // 設定の変更の記録（care.setting_change・billing_link.setting_change）と同じく "finalized" にする。測定の項目そのものは「その他」なので載せない。
            // 起動時の確かめの一覧 RecordsModule.AppendOnlyTables と同じ。
            ["records.preinterview"] = ["finalized", "retention"],
            ["records.preinterview_version"] = ["finalized", "retention"],
            ["records.preinterview_measurement"] = ["finalized", "retention"],
            ["records.preinterview_voiding"] = ["finalized", "retention"],
            ["records.measurement_item_change"] = ["finalized"],

            // 処方（#421、docs/specs/prescriptions.md 5.1節、ADR-0036）。処方・中身・行・時点ごとの量・確定した版は追記だけ（REQ-404 の2）。
            // 下書きは書き換えるが消させない。追記だけの5表は起動時の確かめの一覧 OrdersModule.AppendOnlyTables と同じ。マスタの表は「その他」なので載せない。
            ["orders.prescription"] = ["finalized", "retention"],
            ["orders.prescription_content"] = ["finalized", "retention"],
            ["orders.prescription_line"] = ["finalized", "retention"],
            ["orders.prescription_line_timing_dose"] = ["finalized", "retention"],
            ["orders.prescription_draft"] = ["retention"],
            ["orders.prescription_version"] = ["finalized", "retention"],
            // 処方の取消（#540、docs/specs/prescriptions.md 15.5）。追記だけ（誰がいつ何の理由で取り消したかを書き換えさせない）。起動時の確かめの一覧 OrdersModule.AppendOnlyTables と同じ。
            ["orders.prescription_cancellation"] = ["finalized", "retention"],

            // 病名（#466、docs/specs/diseases.md 5.1節）。病名・中身・修飾語・確定した版は追記だけ（UPDATE・DELETE を許さない）。
            // 起動時の確かめの一覧 OrdersModule.AppendOnlyTables と同じ。病名マスタ・修飾語マスタの表は「その他」なので載せない。
            ["orders.disease"] = ["finalized", "retention"],
            ["orders.disease_content"] = ["finalized", "retention"],
            ["orders.disease_content_modifier"] = ["finalized", "retention"],
            ["orders.disease_version"] = ["finalized", "retention"],
            // 病名の取消（#470、docs/specs/diseases.md 15.3）。病名ごとに1行、追記だけ（誰がいつ何の理由で取り消したかを書き換えさせない）。
            // 起動時の確かめの一覧 OrdersModule.AppendOnlyTables と同じ。
            ["orders.disease_cancellation"] = ["finalized", "retention"],

            // 検査の指示（#532、docs/specs/lab-orders-and-nutrition-requests.md 5.1節、ADR-0042）。指示・中身・行・確定した版・取消は追記だけ（REQ-410 の3）。
            // 下書きは書き換えるが消させない。追記だけの5表は起動時の確かめの一覧 OrdersModule.AppendOnlyTables と同じ。検査マスタ・セットの表は「その他」なので載せない。
            ["orders.lab_order"] = ["finalized", "retention"],
            ["orders.lab_order_content"] = ["finalized", "retention"],
            ["orders.lab_order_item"] = ["finalized", "retention"],
            ["orders.lab_order_draft"] = ["retention"],
            ["orders.lab_order_version"] = ["finalized", "retention"],
            ["orders.lab_order_cancellation"] = ["finalized", "retention"],
            // 検査の依頼番号（#1629、docs/specs/specimen-collection.md 3節、ADR-0068）。確定した指示1件に1行、追記だけ（取消しても消さず、使い回さない。
            // 移行 20270102100000_LabOrderNumbers が zero_app に SELECT・INSERT だけを与え、所有者の書き換え・削除・TRUNCATE もトリガーが拒む）。
            // 起動時の確かめの一覧 OrdersModule.AppendOnlyTables と同じ。連番の表（lab_order_number_counter。UPDATE で進める）は「その他」なので載せない。
            ["orders.lab_order_number"] = ["finalized", "retention"],
            // 検査結果（#533、docs/specs/lab-results-import.md 5節、ADR-0045）。取り込み・報告・値・結び付け・結び付けの取消・拒んだ取り込みは追記だけで、
            // 確定版・保存期間あり（移行 20261212010000_LabResults が zero_app に SELECT・INSERT だけを与え、所有者の書き換え・削除・TRUNCATE もトリガーが拒む）。
            // 結び付けの付け替えは UPDATE ではなく、取消と新しい番号の結び付けの追記で表す（設計メモ 3.4 の A）。
            // 起動時の確かめの一覧 OrdersModule.AppendOnlyTables と同じ。検査会社の表（lab_result_source。名前と active を書き換える設定の表）は「その他」なので載せない。
            ["orders.lab_result_import"] = ["finalized", "retention"],
            ["orders.lab_report"] = ["finalized", "retention"],
            ["orders.lab_result"] = ["finalized", "retention"],
            ["orders.lab_result_link"] = ["finalized", "retention"],
            ["orders.lab_result_unlink"] = ["finalized", "retention"],
            ["orders.lab_result_import_rejection"] = ["finalized", "retention"],
            // 検査結果の確認（#534、docs/specs/lab-results-review.md 5節）。訂正・確認・確認の項目・取消の知らせの既読・拒んだ訂正の報告・取り込めていない訂正の既読は
            // 確定版・保存期間あり。追記だけ（OrdersModule.AppendOnlyTables と同じ。所有者の書き換え・削除・TRUNCATE もトリガーが拒む）。
            ["orders.lab_report_correction"] = ["finalized", "retention"],
            ["orders.lab_result_review"] = ["finalized", "retention"],
            ["orders.lab_result_review_item"] = ["finalized", "retention"],
            ["orders.lab_result_unlink_ack"] = ["finalized", "retention"],
            ["orders.lab_result_import_rejection_report"] = ["finalized", "retention"],
            ["orders.lab_result_blocked_correction_ack"] = ["finalized", "retention"],
            // 検査結果への対応（#536、docs/specs/lab-result-followups.md 5節）。追記だけ（OrdersModule.AppendOnlyTables と同じ）。
            // 対応の種類（lab_followup_kind。名前・扱いの並び・active を書き換える設定の表）は lab_result_source と同じく「その他」なので載せない。
            ["orders.lab_followup"] = ["finalized", "retention"],
            ["orders.lab_followup_action"] = ["finalized", "retention"],
            ["orders.lab_followup_withdrawal"] = ["finalized", "retention"],
            ["orders.lab_followup_correction_ack"] = ["finalized", "retention"],
            ["orders.lab_followup_unlink_ack"] = ["finalized", "retention"],
            ["orders.lab_followup_blocked_ack"] = ["finalized", "retention"],
            // Orders の設定（#534、lab-results-review.md 5.6）。いまの値（orders.setting）は書き換える設定の表なので「その他」で載せない。
            // 変更の記録は追記だけで、care.setting_change・billing_link.setting_change と同じく確定版だけ（保存期間は M5 の要求で決める）。
            ["orders.setting_change"] = ["finalized"],
            // 栄養指導の依頼（#537、docs/specs/lab-orders-and-nutrition-requests.md 5.1・5.5節、ADR-0042）。依頼・確定した版・取消・受け付けは追記だけ（REQ-412 の1・2）。
            // 下書きは書き換えるが消させない。追記だけの4表は起動時の確かめの一覧 OrdersModule.AppendOnlyTables と同じ（移行 20261213010000_NutritionRequests が
            // zero_app に4表は SELECT・INSERT だけ、下書きは SELECT・INSERT・UPDATE を与える）。
            ["orders.nutrition_request"] = ["finalized", "retention"],
            ["orders.nutrition_request_draft"] = ["retention"],
            ["orders.nutrition_request_version"] = ["finalized", "retention"],
            ["orders.nutrition_request_cancellation"] = ["finalized", "retention"],
            ["orders.nutrition_request_acceptance"] = ["finalized", "retention"],
            // 栄養指導の記録（#538、docs/specs/nutrition-records.md 5.4・5.5・表の一覧、ADR-0053）。依頼した医師の既読・読んだ記録の取消の知らせの確かめ・
            // 受け付けた依頼の取消の確かめは追記だけ（SELECT・INSERT だけ。確定版・保存期間あり）。起動時の確かめの一覧 RecordsModule.AppendOnlyTables・OrdersModule.AppendOnlyTables と同じ。
            ["records.nutrition_record_read"] = ["finalized", "retention"],
            ["records.nutrition_record_void_ack"] = ["finalized", "retention"],
            ["orders.nutrition_request_cancellation_ack"] = ["finalized", "retention"],
            // 次回の目安（#539、docs/specs/next-visit-guide.md 5節、ADR-0051）。目安と目安の版は追記だけ（検査の指示・栄養指導の依頼と同じ）。
            ["orders.next_visit_guide"] = ["finalized", "retention"],
            ["orders.next_visit_guide_version"] = ["finalized", "retention"],
            ["orders.prescription_slip"] = ["finalized", "retention"],
            ["orders.prescription_slip_handover"] = ["finalized", "retention"],
            ["orders.prescription_slip_settlement"] = ["finalized", "retention"],
            ["orders.prescription_slip_waiver"] = ["finalized", "retention"],

            // 文書（#550、docs/specs/documents.md 5.1節の表、ADR-0063。移行 20261225010000_InitialDocuments）。性格は 5.1節のとおりで、DELETE はどの表にも与えない。
            // 様式の版とその中身は追記だけの確定版（様式は患者の記録ではないので、保存期間は付けない）。様式の今の値（documents.template）は UPDATE のある「その他」なので載せない。
            ["documents.template_version"] = ["finalized"],
            ["documents.template_field"] = ["finalized"],
            ["documents.template_choice"] = ["finalized"],
            ["documents.template_field_lab_item"] = ["finalized"],
            // 文書と下書き・下書きの中身は保存期間あり。下書きの4表は書き換えるが消させない。文書（documents.document）は権限が SELECT・INSERT だけで、
            // UPDATE がないことは起動時の確かめの一覧 DocumentsModule.AppendOnlyTables と DatabasePrivilegeManifest が確かめる。
            ["documents.document"] = ["retention"],
            ["documents.document_draft"] = ["retention"],
            ["documents.draft_field"] = ["retention"],
            ["documents.draft_choice"] = ["retention"],
            ["documents.draft_source"] = ["retention"],
            // 確定した版とその中身、下書きの破棄・文書の取消・知らせを確かめた記録は追記だけ（SELECT・INSERT だけ。所有者の書き換え・削除・TRUNCATE もトリガーが拒む）。
            ["documents.document_version"] = ["finalized", "retention"],
            ["documents.version_field"] = ["finalized", "retention"],
            ["documents.version_choice"] = ["finalized", "retention"],
            ["documents.version_source"] = ["finalized", "retention"],
            ["documents.draft_discard"] = ["finalized", "retention"],
            ["documents.document_cancellation"] = ["finalized", "retention"],
            ["documents.document_notice_ack"] = ["finalized", "retention"],
            // 印刷と交付の記録（#550 の C、documents.md 5.1・5.6節。移行 20261226010000_DocumentPrints）。追記だけで、確定版・保存期間あり（所有者の書き換え・削除もトリガーが拒む）。
            // 文書の設定の変更の記録は、5.1節のとおり orders.setting_change と同じく確定版だけ（保存期間は M5 の要求で決める）。
            // 渡し方（documents.handover_method）と設定の今の値（documents.setting）は UPDATE のある「その他」なので載せない。
            ["documents.document_print"] = ["finalized", "retention"],
            ["documents.document_handover"] = ["finalized", "retention"],
            ["documents.setting_change"] = ["finalized"],

            // 会計連携の台帳と患者の対応（#246、docs/specs/visit-flow.md 5.3節）。追記だけ（REQ-501 の4）。いまの対応は M3 で付け替える（UPDATE を足す）が消させない。
            ["billing_link.patient_link"] = ["finalized", "retention"],
            ["billing_link.patient_link_current"] = ["retention"],
            ["billing_link.submission"] = ["finalized", "retention"],
            ["billing_link.submission_attempt"] = ["finalized", "retention"],
            ["billing_link.submission_attempt_result"] = ["finalized", "retention"],
            // 医師・診療科の対応表（#427）。履歴は追記だけ、いまの対応は付け替える（UPDATE）が消させない。
            ["billing_link.physician_link"] = ["finalized", "retention"],
            ["billing_link.physician_link_current"] = ["retention"],
            ["billing_link.department_link"] = ["finalized", "retention"],
            ["billing_link.department_link_current"] = ["retention"],
            // 受付の結び付けと、持ち主の設定の変更の記録（#429、docs/specs/billing-link-m3.md 4.1・4.3、ADR-0035 決定1・2）。どちらも追記だけ。
            // 結び付けは確定版・保存期間あり（設計メモ 3節の表）。設定の変更の記録は care.setting_change と同じく確定版だけ（保存期間は M5 の要求で決める）。
            ["billing_link.visit_link"] = ["finalized", "retention"],
            ["billing_link.setting_change"] = ["finalized"],
            // レセコンの受付の一覧を見た記録（#429、docs/specs/billing-link-m3.md 3節の表・4.1・6.4、M3B-13）。追記だけで、確定版・保存期間あり。
            ["billing_link.receipt_visit_list_view"] = ["finalized", "retention"],
            // 中途データ（処方）の送った薬の明細・時点ごとの量と、「会計待ち」の印の試み（#430、docs/specs/billing-medical-data.md 4.3 の表）。
            // どれも追記だけで、確定版・保存期間あり（移行 20261209020000_MedicalDataSubmission が zero_app に SELECT・INSERT だけを与える）。
            ["billing_link.submission_drug_item"] = ["finalized", "retention"],
            ["billing_link.submission_drug_item_timing"] = ["finalized", "retention"],
            // 中途データの送った病名の明細（#467、BL-4b、docs/specs/billing-medical-data.md 4.3 の表）。追記だけで、確定版・保存期間あり
            // （移行 20261213090000_MedicalDataDiseases が zero_app に SELECT・INSERT だけを与える。BillingLinkModule.AppendOnlyTables にも載っている）。
            ["billing_link.submission_disease_item"] = ["finalized", "retention"],
            // 中途データの送った検査・栄養指導の明細（#543、billing-medical-data.md 12節）。病名の明細と同じ性格（追記だけ。確定版・保存期間あり）。
            ["billing_link.submission_lab_item"] = ["finalized", "retention"],
            ["billing_link.submission_nutrition_item"] = ["finalized", "retention"],
            ["billing_link.awaiting_billing_mark"] = ["finalized", "retention"],
            ["billing_link.manual_resolution"] = ["finalized", "retention"],
            // 台帳とレセコンの照合（#432）。実行と項目はどちらも追記だけで、確定版・保存期間あり。
            ["billing_link.reconciliation_run"] = ["finalized", "retention"],
            ["billing_link.reconciliation_item"] = ["finalized", "retention"],
            // 会計連携の背景の処理（#434、docs/specs/billing-automation.md 8節）。確定と同時の送信の仕事・その終わり・自動の送り直しが止まった記録は、
            // どれも追記だけで、確定版・保存期間あり（移行 20261212090000_BillingAutomation が zero_app に SELECT・INSERT だけを与える）。
            // 起動時の確かめの一覧 BillingLinkModule.AppendOnlyTables にも載っている。
            ["billing_link.auto_send_request"] = ["finalized", "retention"],
            ["billing_link.auto_send_outcome"] = ["finalized", "retention"],
            ["billing_link.auto_resend_stop"] = ["finalized", "retention"],
            // 会計の結果の照会と会計済み（#542、docs/specs/billing-link-m3.md 14.5）。照会・伝票・会計済みの記録・使った伝票は、どれも追記だけで、確定版・保存期間あり
            // （移行 20261214090000_Settlement が zero_app に SELECT・INSERT だけを与える）。起動時の確かめの一覧 BillingLinkModule.AppendOnlyTables にも載っている。
            ["billing_link.settlement_inquiry"] = ["finalized", "retention"],
            ["billing_link.settlement_invoice"] = ["finalized", "retention"],
            ["billing_link.settlement_confirmation"] = ["finalized", "retention"],
            ["billing_link.settlement_confirmed_invoice"] = ["finalized", "retention"],
            // 保険の組合せ番号とレセコンの番号の対応（#611、docs/specs/insurance.md 9節）。対応の記録・組の中身・外した記録は、どれも追記だけで、確定版・保存期間あり
            // （移行 20261215090000_InsuranceCombinationLink が zero_app に SELECT・INSERT だけを与える）。起動時の確かめの一覧 BillingLinkModule.AppendOnlyTables にも載っている。
            ["billing_link.insurance_combination_link"] = ["finalized", "retention"],
            ["billing_link.insurance_combination_member"] = ["finalized", "retention"],
            ["billing_link.insurance_combination_link_removal"] = ["finalized", "retention"],

            // 継続管理の追記だけの記録（#273、docs/specs/care-followup.md 5.2節）。抽出の実行・拾った理由・割当と引継ぎ・連絡の試み（誤記は印で直す）・
            // 設定の変更の記録は、行を書き換え・削除させない（#335 のセキュリティレビュー必須1）。保存期間（retention）は M5 の要求で決める。
            ["care.extraction_run"] = ["finalized"],
            ["care.task_trigger"] = ["finalized"],
            ["care.task_assignment"] = ["finalized"],
            ["care.contact_attempt"] = ["finalized"],
            ["care.setting_change"] = ["finalized"],
            // 台帳の主担当の変更の履歴（#557、docs/specs/care-enrollment.md 8.3）。追記だけ（誰がいつ主担当を誰に変えたかを書き換えさせない）。
            // 移行 20261224042415_EnrollmentConfirmationAndPrimaryStaffHistory が zero_app に SELECT・INSERT だけを与え、所有者の書き換え・削除もトリガーが拒む。
            // 保存期間（retention）は、ほかの継続管理の記録と同じく M5 の要求で決める。
            ["care.enrollment_primary_staff_change"] = ["finalized"],
            // 登録の前の確かめで連携元の患者を引いた記録（#308、docs/specs/fhir-read-api.md 9節）。追記だけで、性格は「確定版・保存期間あり」。
            ["care.source_patient_lookup"] = ["finalized", "retention"],
        };

    /// <summary>どの表（ビューなどを含む）にも、zero_app・zero_app_login・PUBLIC へ与えない権限。</summary>
    internal static readonly string[] ForbiddenOnEveryTable = ["TRUNCATE", "REFERENCES", "TRIGGER", "MAINTAIN"];

    // 性格ごとに、上の「どの表にも与えない権限」に重ねて与えない権限。複数の性格があれば重ねる。

    /// <summary>監査ログ・確定版の表：INSERT・SELECT だけ（UPDATE・DELETE を与えない。TRUNCATE などは上で禁止）。</summary>
    internal static readonly string[] ForbiddenOnAuditOrFinalized = ["UPDATE", "DELETE"];

    /// <summary>保存期間のある表：DELETE を与えない（TRUNCATE は上で禁止）。</summary>
    internal static readonly string[] ForbiddenOnRetention = ["DELETE"];

    /// <summary>この名前で終わる表（EF Core の移行の履歴表）には、何も与えない。</summary>
    internal const string MigrationHistoryTableSuffix = ".__ef_migrations_history";
}

/// <summary>
/// 規則と、モジュールのコードの側の守りが食い違わないことを確かめる試験（#86 のセキュリティレビュー S-1）。
/// 関門のファイルの中に置くのは、この試験を消す・弱める変更を gate-guard に検知させるため（ほかの試験のファイルは関門の一覧にない）。
/// </summary>
public sealed class DatabasePrivilegeRulesGateTests
{
    /// <summary>
    /// 性格 "audit" の表と、起動時の確かめ（Zero.Api の DatabaseRoleGuard の条件7）の対象の一覧
    /// <see cref="Zero.Modules.Audit.AuditModule.AppendOnlyTables"/> は、同じ表の集まりである。
    /// モジュールの一覧から表を消すと落ちる。モジュールの一覧にだけ表を足しても落ちる
    /// （追記だけの表を足す変更は、必ずこの関門のファイルに触れ、独立レビューを通る）。
    /// </summary>
    [Fact]
    [Trait("Req", "NFR-017-1")]
    public void NFR017_1_audit_tables_in_the_rules_are_exactly_the_tables_checked_at_startup_as_append_only()
    {
        var auditTables = DatabasePrivilegeRules.Characters
            .Where(pair => pair.Value.Contains("audit", StringComparer.Ordinal))
            .Select(pair => pair.Key)
            .ToArray();
        var appendOnlyTables = Zero.Modules.Audit.AuditModule.AppendOnlyTables;

        Assert.NotEmpty(auditTables);
        Assert.Empty(auditTables.Except(appendOnlyTables, StringComparer.Ordinal));
        Assert.Empty(appendOnlyTables.Except(auditTables, StringComparer.Ordinal));
    }
}

/// <summary>
/// 監査ログ・確定版の表に、実DBで UPDATE（列単位の付与を含む）・DELETE がないことを確かめる試験（#152、#140 のセキュリティ再レビューの推奨）。
/// 関門のファイルの中に置くのは、関門の外にある2つの守り（試験の調べ方 <see cref="DatabasePrivilegeAudit"/> と、
/// 起動時の確かめ Zero.Api の DatabaseRoleGuard の条件7）を同じPRでいっしょに弱めても、関門に触れずには素通りできないようにするため。
/// そのため調べ方（SQL）もこのファイルに書き、関門の外のコードに頼らない。
/// 調べる役割は zero_app・zero_app_login・PUBLIC。列単位を持てる権限は has_table_privilege に加えて has_any_column_privilege でも見る
/// （has_table_privilege は GRANT UPDATE (action) ON audit.audit_entry のような列単位の付与を見落とす）。
/// </summary>
[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
public sealed class DatabasePrivilegeRulesDatabaseGateTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Roles = ["zero_app", "zero_app_login", "public"];

    /// <summary>
    /// 違反を「表：役割 に 権限 がある」の形で返す（空なら適合）。列単位を持てる権限（SELECT・INSERT・UPDATE・REFERENCES）は
    /// 表単位か、どれか1列にでも付与があれば違反にする。DBにない表は、権限を調べる前に違反として返す（空振りを防ぐ）。
    /// </summary>
    private const string ViolationSql = """
        SELECT t || '：DBにない表' FROM unnest(@tables::text[]) AS t WHERE to_regclass(t) IS NULL
        UNION ALL
        SELECT t || '：' || r || ' に ' || p || ' がある'
        FROM unnest(@tables::text[]) AS t CROSS JOIN unnest(@roles::text[]) AS r CROSS JOIN unnest(@privileges::text[]) AS p
        WHERE to_regclass(t) IS NOT NULL
          AND (has_table_privilege(r, t, p)
               OR (p IN ('SELECT', 'INSERT', 'UPDATE', 'REFERENCES') AND has_any_column_privilege(r, t, p)))
        """;

    /// <summary>規則で性格 "audit" か "finalized" を持つ表。</summary>
    private static string[] AppendOnlyTablesInTheRules() =>
        DatabasePrivilegeRules.Characters
            .Where(pair => pair.Value.Contains("audit", StringComparer.Ordinal) || pair.Value.Contains("finalized", StringComparer.Ordinal))
            .Select(pair => pair.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static async Task<List<string>> ViolationsAsync(NpgsqlConnection connection, string[] tables)
    {
        await using var command = new NpgsqlCommand(ViolationSql, connection);
        command.Parameters.AddWithValue("tables", tables);
        command.Parameters.AddWithValue("roles", Roles);
        command.Parameters.AddWithValue("privileges", DatabasePrivilegeRules.ForbiddenOnAuditOrFinalized);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var found = new List<string>();
        while (await reader.ReadAsync(Ct)) found.Add(reader.GetString(0));
        return found;
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    public void NFR017_1_rules_forbid_update_and_delete_on_audit_or_finalized_tables()
    {
        Assert.Contains("UPDATE", DatabasePrivilegeRules.ForbiddenOnAuditOrFinalized);
        Assert.Contains("DELETE", DatabasePrivilegeRules.ForbiddenOnAuditOrFinalized);
        Assert.NotEmpty(AppendOnlyTablesInTheRules());
    }

    [Fact]
    [Trait("Req", "NFR-017-1")]
    public async Task NFR017_1_audit_tables_have_no_update_including_column_level_and_no_delete_on_the_migrated_database()
    {
        using var client = factory.CreateClient(); // 起動時の移行を当てる
        await using var admin = new NpgsqlConnection(factory.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);

        Assert.Empty(await ViolationsAsync(admin, AppendOnlyTablesInTheRules()));
    }

    /// <summary>調べ方が空振りしていないこと。使い捨てのDBを移行してからわざと崩し、上の調べ方が当たることを確かめる。</summary>
    [Theory]
    [Trait("Req", "NFR-017-1")]
    [InlineData("GRANT UPDATE (action) ON audit.audit_entry TO zero_app", "audit.audit_entry：zero_app に UPDATE がある")]
    [InlineData("GRANT UPDATE (entry_hash) ON audit.chain_checkpoint TO zero_app_login", "audit.chain_checkpoint：zero_app_login に UPDATE がある")]
    [InlineData("GRANT UPDATE (action) ON audit.audit_entry TO PUBLIC", "audit.audit_entry：public に UPDATE がある")]
    [InlineData("GRANT UPDATE ON audit.setting_change TO zero_app", "audit.setting_change：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON audit.audit_entry TO zero_app", "audit.audit_entry：zero_app に DELETE がある")]
    [InlineData("GRANT DELETE ON audit.chain_checkpoint TO PUBLIC", "audit.chain_checkpoint：public に DELETE がある")]
    [InlineData("ALTER TABLE audit.setting_change RENAME TO setting_change_renamed", "audit.setting_change：DBにない表")]
    // 確定版の表（#84 の職員の利用状態の変更の履歴）も同じ調べ方に載っていること。誰がいつ止めたかを後から書き換えられる変更を止める。
    [InlineData("GRANT UPDATE ON access.user_usage_change TO zero_app", "access.user_usage_change：zero_app に UPDATE がある")]
    // 確定版の表（#84 の実装B の職種の履歴・申請・決定・兼務の変更の履歴）も同じ調べ方に載っていること。申請の中身や承認した人を後から書き換えられる変更を止める。
    [InlineData("GRANT UPDATE ON access.staff_change_request TO zero_app", "access.staff_change_request：zero_app に UPDATE がある")]
    [InlineData("GRANT UPDATE (decided_by) ON access.staff_change_decision TO zero_app", "access.staff_change_decision：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON access.approval_policy_change TO zero_app_login", "access.approval_policy_change：zero_app_login に DELETE がある")]
    [InlineData("GRANT UPDATE (approved_by) ON access.staff_role_change TO zero_app", "access.staff_role_change：zero_app に UPDATE がある")]
    // 確定版の表（#84 の実装F の設定の変更の履歴と、安全設定を確かめた記録）も同じ調べ方に載っていること。承認した人・変えた後の値・確かめた写しを後から書き換えられる変更を止める。
    [InlineData("GRANT UPDATE (approved_by) ON access.permission_setting_change TO zero_app", "access.permission_setting_change：zero_app に UPDATE がある")]
    [InlineData("GRANT UPDATE ON access.auth_setting_change TO zero_app", "access.auth_setting_change：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON access.auth_setting_change TO zero_app_login", "access.auth_setting_change：zero_app_login に DELETE がある")]
    [InlineData("GRANT UPDATE (snapshot) ON access.security_review TO zero_app", "access.security_review：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON access.security_review TO zero_app", "access.security_review：zero_app に DELETE がある")]
    // 確定版の表（#244 の受付と遷移）も同じ調べ方に載っていること。
    [InlineData("GRANT UPDATE ON reception.encounter_status_change TO zero_app", "reception.encounter_status_change：zero_app に UPDATE がある")]
    [InlineData("GRANT UPDATE (same_day_reason) ON reception.encounter TO zero_app_login", "reception.encounter：zero_app_login に UPDATE がある")]
    [InlineData("GRANT DELETE ON reception.encounter TO zero_app", "reception.encounter：zero_app に DELETE がある")]
    // 確定版の表（#245 の記録と確定した版）も同じ調べ方に載っていること。
    [InlineData("GRANT UPDATE ON records.record_version TO zero_app", "records.record_version：zero_app に UPDATE がある")]
    [InlineData("GRANT UPDATE, DELETE ON records.preinterview_version TO zero_app", "records.preinterview_version：zero_app に UPDATE がある")] // #531 のレビュー（S1）の場面
    [InlineData("GRANT UPDATE (value) ON records.preinterview_measurement TO zero_app", "records.preinterview_measurement：zero_app に UPDATE がある")]
    [InlineData("GRANT UPDATE (author) ON records.clinical_record TO zero_app_login", "records.clinical_record：zero_app_login に UPDATE がある")]
    [InlineData("GRANT DELETE ON records.record_version TO PUBLIC", "records.record_version：public に DELETE がある")]
    // 確定版の表（#273 の継続管理の追記だけの記録）も同じ調べ方に載っていること。
    [InlineData("GRANT UPDATE (result) ON care.contact_attempt TO zero_app", "care.contact_attempt：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON care.task_assignment TO zero_app_login", "care.task_assignment：zero_app_login に DELETE がある")]
    // 確定版の表（#434 の会計連携の背景の処理の記録）も同じ調べ方に載っていること。
    [InlineData("GRANT UPDATE (outcome) ON billing_link.auto_send_outcome TO zero_app", "billing_link.auto_send_outcome：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON billing_link.auto_resend_stop TO zero_app_login", "billing_link.auto_resend_stop：zero_app_login に DELETE がある")]
    // 確定版の表（#533 の検査結果の結び付けと拒んだ取り込み）も同じ調べ方に載っていること。結び付けの患者を UPDATE で付け替える変更を止める。
    [InlineData("GRANT UPDATE (patient_id) ON orders.lab_result_link TO zero_app", "orders.lab_result_link：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON orders.lab_result_import_rejection TO zero_app_login", "orders.lab_result_import_rejection：zero_app_login に DELETE がある")]
    // 確定版の表（#550 の文書の確定した版・様式の版・取消）も同じ調べ方に載っていること。
    [InlineData("GRANT UPDATE (content_sha256) ON documents.document_version TO zero_app", "documents.document_version：zero_app に UPDATE がある")]
    [InlineData("GRANT UPDATE ON documents.template_version TO zero_app", "documents.template_version：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON documents.document_cancellation TO zero_app_login", "documents.document_cancellation：zero_app_login に DELETE がある")]
    // 確定版の表（#550 の C の印刷・交付・設定の変更の記録）も同じ調べ方に載っていること。
    [InlineData("GRANT UPDATE (print_kind) ON documents.document_print TO zero_app", "documents.document_print：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON documents.document_handover TO zero_app_login", "documents.document_handover：zero_app_login に DELETE がある")]
    [InlineData("GRANT UPDATE ON documents.setting_change TO zero_app", "documents.setting_change：zero_app に UPDATE がある")]
    // 確定版の表（#550 の D の記録の版の印刷と、刷ったときの結び付け）も同じ調べ方に載っていること。
    [InlineData("GRANT UPDATE (purpose) ON records.record_version_print TO zero_app", "records.record_version_print：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON records.record_version_print TO zero_app_login", "records.record_version_print：zero_app_login に DELETE がある")]
    [InlineData("GRANT UPDATE (lab_link_id) ON records.record_version_print_lab_link TO zero_app", "records.record_version_print_lab_link：zero_app に UPDATE がある")]
    [InlineData("GRANT DELETE ON records.record_version_print_lab_link TO zero_app_login", "records.record_version_print_lab_link：zero_app_login に DELETE がある")]
    public async Task NFR017_1_the_gate_check_catches_update_including_column_level_or_delete_on_an_audit_table(string breakIt, string expected)
    {
        await using var db = new TestDatabase();
        await db.CreateAsync();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:ZeroMigration"] = db.OwnerConnectionString })
            .Build();
        await DatabaseMigrator.MigrateAllAsync(configuration, Ct);
        await using var admin = new NpgsqlConnection(db.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await IsolationDb.ExecAsync(admin, breakIt);

        Assert.Contains(expected, await ViolationsAsync(admin, AppendOnlyTablesInTheRules()));
    }
}
