namespace Zero.Api.Tests.TenantIsolation;

/// <summary>
/// 表ごとの期待の権限の一覧（ADR-0013「試験の形」、docs/specs/db-roles.md 6.2節・7節）。テストのコードで、モジュールの移行とは別に書く。
/// 移行で権限を変える PR は、この一覧も変えることになり、レビューで権限の変更として見える。
/// 性格（監査ログ・確定版・保存期間あり）を持つ表の名前の正本は、ここではなく <c>DatabasePrivilegeRules</c>（関門のファイル）。
/// この一覧の <see cref="TableEntry.Characters"/> は規則のファイルの写しで、食い違えば試験が落ちる。
/// 調べる役割は zero_app・zero_app_login・PUBLIC。zero_app_login は zero_app の権限を受け継ぐので期待は同じ、PUBLIC は何もない。
/// </summary>
internal static class DatabasePrivilegeManifest
{
    internal const string Audit = "audit";
    internal const string Finalized = "finalized";
    internal const string Retention = "retention";

    /// <param name="AppPrivileges">zero_app に与える表の権限。</param>
    /// <param name="Characters">性格。空なら「その他」。</param>
    internal sealed record TableEntry(string[] AppPrivileges, string[] Characters)
    {
        public TableEntry(params string[] appPrivileges) : this(appPrivileges, []) { }
    }

    /// <summary>キーは schema.table。移行の履歴表（__ef_migrations_history）には何も与えない。</summary>
    internal static readonly IReadOnlyDictionary<string, TableEntry> Tables = new Dictionary<string, TableEntry>(StringComparer.Ordinal)
    {
        ["platform.__ef_migrations_history"] = new(),
        ["platform.instance"] = new("SELECT"),
        ["platform.environment_event"] = new(["SELECT"], [Finalized, Retention]), // #1643。環境の記録。書くのは運用者のコマンドだけ（db-backup-restore.md 5.2）
        ["tenancy.__ef_migrations_history"] = new(),
        ["tenancy.tenant"] = new("SELECT"),
        ["tenancy.tenant_origin"] = new(["SELECT"], [Finalized, Retention]), // #1643。医療機関を作った場所
        ["tenancy.import_event"] = new(), // #1634。取り込みの記録。読み書きは所有者の運用者の手順だけ。追記だけであることはトリガーと IR-11 の試験で守る
        ["access.__ef_migrations_history"] = new(),
        ["access.user_account"] = new("SELECT", "INSERT", "UPDATE"),
        ["access.session"] = new("SELECT", "INSERT", "UPDATE"),
        ["access.auth_event"] = new("SELECT", "INSERT"),
        ["access.password_reset"] = new("SELECT", "INSERT"),
        ["access.auth_setting"] = new("SELECT", "INSERT", "UPDATE"), // #84 の実装F：設定の口（PUT /api/settings/{key}）から変える
        // #85（docs/specs/authorization.md 2.1〜2.4節）。職員は差し替えを UPDATE で行い、DELETE は与えない。記録の表は追記だけ。
        ["access.staff"] = new("SELECT", "INSERT", "UPDATE"),
        ["access.staff_role_change"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #84（docs/specs/staff-administration.md 5.5）。利用状態の変更の履歴は追記だけ（性格「確定版・保存期間あり」）。
        // 性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。起動時の確かめの一覧 AccessModule.AppendOnlyTables にも載っている。
        ["access.user_usage_change"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #84 の実装B（docs/specs/staff-administration.md 5.3・5.4・5.6）。申請・決定・兼務の変更の履歴は追記だけ（性格「確定版・保存期間あり」。上の職種の履歴も同じ。正本は DatabasePrivilegeRules）。兼務の今の値だけは書き換える。
        ["access.staff_change_request"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["access.staff_change_decision"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["access.approval_policy_change"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["access.approval_policy"] = new("SELECT", "INSERT", "UPDATE"),
        // #84 の実装C（docs/specs/staff-administration.md 5.8）。2つ目の要素の登録・再登録・解除の記録は追記だけ（性格「確定版・保存期間あり」。正本は DatabasePrivilegeRules）。
        ["access.second_factor_change"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #84 の実装D（docs/specs/staff-administration.md 5.10）。運用者がロックを解いた・管理者を戻した理由。書くのは所有者の接続の運用者のコマンドだけで、アプリは読むだけ。
        ["access.operator_account_action"] = new(["SELECT"], [Finalized, Retention]),
        ["access.recovery_opening"] = new(["SELECT"], [Finalized, Retention]), // #1643。戻した環境の、職員を入れる門を開けた記録
        ["access.recovery_reviewer"] = new(["SELECT"], [Finalized, Retention]), // #1643。この回の見直し役
        // #84 の実装E（docs/specs/staff-administration.md 5.8・9節）。本人が知らせを確かめた記録は追記だけ（性格「確定版・保存期間あり」。正本は DatabasePrivilegeRules）。
        ["access.user_notice_ack"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["access.authorization_denial"] = new("SELECT", "INSERT"),
        ["access.permission_setting"] = new("SELECT", "INSERT", "UPDATE"),
        // #84 の実装F（docs/specs/staff-administration.md 5.8・5.9・11章）。設定の変更の履歴と、安全設定を確かめた記録は追記だけ（性格「確定版・保存期間あり」。正本は DatabasePrivilegeRules）。AccessModule.AppendOnlyTables で起動時にも確かめる。
        ["access.permission_setting_change"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["access.auth_setting_change"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["access.security_review"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #146（docs/specs/authentication.md 12.9節）。接続元ごとの失敗の回数・ロック・最後の成功。性格は「その他」。
        // #188（docs/specs/login-source-cleanup.md 2・4.1節、ADR-0021）：古い行の片付けのために DELETE を足した。消せる行は
        // DELETE だけに効く RESTRICTIVE のポリシー（login_source_state_delete_only_stale）で、ロックが効いていない・なじみでない・最近の失敗がない行に絞る。
        ["access.login_source_state"] = new("SELECT", "INSERT", "UPDATE", "DELETE"),
        // #188。片付けの記録（件数と境目）。追記だけ。性格は「その他」（access.password_reset と同じ扱い）。
        ["access.login_source_cleanup"] = new("SELECT", "INSERT"),
        // #910（docs/specs/prescription-slips.md 5.1・5.7）。医療機関の届け出た情報の版は追記だけ（性格「確定版・保存期間あり」）。
        // 性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。起動時の確かめの一覧 AccessModule.AppendOnlyTables にも載っている。
        ["access.facility_profile_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #86（docs/specs/audit-integrity-chain.md 3.1・3.3・12節）。監査ログは追記だけ（NFR-017 の1）。
        // 性格「監査ログ」の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        ["audit.__ef_migrations_history"] = new(),
        ["audit.audit_entry"] = new(["SELECT", "INSERT"], [Audit]),
        ["audit.chain_checkpoint"] = new(["SELECT", "INSERT"], [Audit]),
        ["audit.setting_change"] = new(["SELECT", "INSERT"], [Audit]),
        // #87（docs/specs/patients.md 4節）。患者と、基本情報の版・印などの記録は追記だけ（性格「確定版・保存期間あり」）。
        // 性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。連番の表は患者の情報でない「その他」。
        ["patients.__ef_migrations_history"] = new(),
        ["patients.patient"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.patient_number_counter"] = new("SELECT", "INSERT", "UPDATE"),
        ["patients.patient_number_recovery"] = new(["SELECT"], [Finalized, Retention]), // #1643。患者番号を確かめた記録
        ["patients.demographics_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.registration_dismissed_candidate"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.correction_review_acknowledgement"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.identity_link"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.identity_link_removal"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #89（docs/specs/patient-background.md 4節）。アレルギー・既往歴・他院の処方薬の件・版・区分の台帳は追記だけ（REQ-205 の4、REQ-206 の3、HZ-404）。
        ["patients.background_entry"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.allergy_entry_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.medical_history_entry_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.outside_medication_entry_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.background_section_event"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 保険の記録（#90、docs/specs/insurance.md 4節）。どれも追記だけ。
        ["patients.insurance"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.insurance_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.insurance_verification"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["patients.insurance_review_acknowledgement"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #244（docs/specs/visit-flow.md 5.1節）。受付と状態の遷移は追記だけ（SELECT・INSERT）。いまの状態・同じ日のロック・診療科は UPDATE まで。
        // DELETE はどの表にも与えない。性格（encounter・encounter_status_change は「確定版・保存期間あり」、encounter_state は「保存期間あり」）の
        // 正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。同じ日のロック・診療科は「その他」。
        ["reception.__ef_migrations_history"] = new(),
        ["reception.department"] = new("SELECT", "INSERT", "UPDATE"),
        ["reception.encounter"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.encounter_status_change"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.encounter_state"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["reception.patient_day"] = new("SELECT", "INSERT", "UPDATE"),
        // #345（docs/specs/appointments.md 5.1節）。予約と予約の出来事は追記だけ（SELECT・INSERT）、いまの状態は UPDATE まで。DELETE はどの表にも与えない。
        // 性格（appointment・appointment_event は「確定版・保存期間あり」、appointment_state は「保存期間あり」）の正本は
        // DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        ["reception.appointment"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.appointment_event"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.appointment_state"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        // #530（docs/specs/reception-insurance.md 5節）。受付の保険の選択・選択の中身・受付の資格確認は追記だけ（SELECT・INSERT）。
        // 性格（3つとも「確定版・保存期間あり」）の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        ["reception.encounter_insurance_selection"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.encounter_insurance_selection_member"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.encounter_eligibility_check"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 受付の設定（状態の表示名）の変更の記録（#545、reception-list-remaining.md 6.3）。billing_link.setting_change と同じ「確定版」。
        // 性格の正本は関門のファイル DatabasePrivilegeRules.cs で、その行は基盤担当が同じブランチで足す
        ["reception.setting_change"] = new(["SELECT", "INSERT"], [Finalized]),
        // 診療科の変更の記録（#1635）。追記だけ（ReceptionModule.AppendOnlyTables で起動時にも確かめる）。性格「確定版」を付けるには、
        // 正本の関門のファイル DatabasePrivilegeRules.cs の行が要る（この PR では変えていない）。
        ["reception.department_change"] = new("SELECT", "INSERT"),
        // 問診の取り込みと確認（#546、questionnaire-intake.md 5.0）。項目の一覧と今の変更の番号は UPDATE まで（「その他」。書き換えさせない列はトリガーが拒む）。
        // ほかは追記だけで「確定版・保存期間あり」。DELETE はどの表にも与えない。性格の正本は関門のファイル DatabasePrivilegeRules.cs で、その行は基盤担当が同じブランチで足す。
        ["reception.questionnaire_item"] = new("SELECT", "INSERT", "UPDATE"),
        ["reception.questionnaire_item_change"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.questionnaire"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.questionnaire_change"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.questionnaire_state"] = new("SELECT", "INSERT", "UPDATE"),
        ["reception.questionnaire_link"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.questionnaire_unlink"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.questionnaire_entry_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.questionnaire_answer"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.questionnaire_image"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.questionnaire_image_content"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.questionnaire_image_removal"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["reception.questionnaire_confirmation"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #245（docs/specs/visit-flow.md 5.2節、ADR-0024）。記録と確定した版は追記だけ（SELECT・INSERT。確定した版を書き換え・削除させない。REQ-320 の3）。
        // 下書きは UPDATE まで（保存のたびに書き換える）。DELETE はどの表にも与えない（下書きの破棄は M3）。性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        ["records.__ef_migrations_history"] = new(),
        ["records.clinical_record"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["records.record_draft"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["records.record_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #422（docs/specs/record-corrections.md 5.1節、ADR-0037）。取消と下書きの破棄は行を足すだけ（SELECT・INSERT。下書きは消さず、破棄の行を足す）。
        // 性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        ["records.record_voiding"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["records.record_draft_discard"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 栄養指導の記録の既読と取消の確かめ（#538、docs/specs/nutrition-records.md 5.1・5.4）。追記だけ。
        ["records.nutrition_record_read"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["records.nutrition_record_void_ack"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // O欄への引用（#535、docs/specs/record-quotations.md 5節、ADR-0052）。下書きの引用は UPDATE まで（変えられるのは外した印だけ。トリガーが拒む）、
        // 確定した版の引用は追記だけ。性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        ["records.record_draft_quotation"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["records.record_version_quotation"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 記録の版の印刷（#550 の D、docs/specs/documents.md 7.4.4）。どちらも追記だけ。
        ["records.record_version_print"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["records.record_version_print_lab_link"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #531（docs/specs/preinterview.md 5.1節、ADR-0043）。予診の4つの表は追記だけ（SELECT・INSERT）。測定の項目は UPDATE まで（名前・範囲・順・有効）、
        // 項目の変更の履歴は追記だけ。DELETE はどの表にも与えない。性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        ["records.measurement_item"] = new(["SELECT", "INSERT", "UPDATE"]),
        ["records.measurement_item_change"] = new(["SELECT", "INSERT"], [Finalized]),
        ["records.preinterview"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["records.preinterview_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["records.preinterview_measurement"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["records.preinterview_voiding"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #547（docs/specs/record-templates.md 5節）。ひな形は記録でないので置き換えられる：台帳は UPDATE まで、項目と選択肢は丸ごと置き換えるので DELETE まで。
        ["records.record_template"] = new(["SELECT", "INSERT", "UPDATE"]),
        ["records.record_template_item"] = new(["SELECT", "INSERT", "DELETE"]),
        ["records.record_template_choice"] = new(["SELECT", "INSERT", "DELETE"]),
        // #421（docs/specs/prescriptions.md 5.1節、ADR-0036）。マスタは SELECT だけ（読み込みは所有者の接続。版の行は所有者も書き換えられない）。
        // 処方・中身・行・時点ごとの量・確定した版は追記だけ（SELECT・INSERT。確定した処方を書き換え・削除させない。REQ-404 の2）。下書きは UPDATE まで（DELETE は与えない）。
        // 性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        ["orders.__ef_migrations_history"] = new(),
        ["orders.master_release"] = new("SELECT"),
        ["orders.master_current"] = new("SELECT"),
        ["orders.drug"] = new("SELECT"),
        ["orders.drug_unit"] = new("SELECT"),
        ["orders.drug_total_unit"] = new("SELECT"), // #911 投与総量の単位のマスタ（drug_unit と同じく読むだけ）
        ["orders.usage"] = new("SELECT"),
        ["orders.prescription"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.prescription_content"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.prescription_line"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.prescription_line_timing_dose"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.prescription_draft"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["orders.prescription_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.prescription_cancellation"] = new(["SELECT", "INSERT"], [Finalized, Retention]), // 処方の取消（#540、prescriptions.md 15.5）。追記だけ
        // #466（docs/specs/diseases.md 5.1節）。病名・修飾語のマスタは SELECT だけ。病名・中身・修飾語・確定した版は追記だけ（UPDATE を与えない。同時の変更は勧告ロック）。
        ["orders.disease_master"] = new("SELECT"),
        ["orders.disease_modifier_master"] = new("SELECT"),
        ["orders.disease"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.disease_content"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.disease_content_modifier"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.disease_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.disease_cancellation"] = new(["SELECT", "INSERT"], [Finalized, Retention]), // 病名の取消（#470、diseases.md 15.3）。追記だけ
        // #532（docs/specs/lab-orders-and-nutrition-requests.md 5.1節）。検査マスタは SELECT だけ。セットは管理者が書き換える設定の表（性格「その他」）。
        // 指示・中身・行・確定した版・取消は追記だけ。下書きは書き換えるが消させない。
        ["orders.lab_test"] = new("SELECT"),
        ["orders.lab_set"] = new("SELECT", "INSERT", "UPDATE", "DELETE"),
        ["orders.lab_set_item"] = new("SELECT", "INSERT", "UPDATE", "DELETE"),
        ["orders.lab_order"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_order_content"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_order_item"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_order_draft"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["orders.lab_order_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_order_cancellation"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 検査の依頼番号と連番（#1629、docs/specs/specimen-collection.md 3節）。番号は追記だけ（OrdersModule.AppendOnlyTables と同じ。所有者の書き換え・削除・TRUNCATE も
        // トリガーが拒む）。連番は INSERT … ON CONFLICT DO UPDATE で進めるので UPDATE が要る。消させない。
        // 番号の性格「確定版・保存期間あり」の正本は関門のファイル DatabasePrivilegeRules.cs で、その行は基盤担当が同じPRで足す。
        ["orders.lab_order_number"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_order_number_counter"] = new("SELECT", "INSERT", "UPDATE"),
        // 検査結果（#533、docs/specs/lab-results-import.md 5節）。検査会社は設定の表（名前と active だけ変える。符号・形式・削除はトリガーが拒む）。
        // 取り込み・報告・値・結び付け・取消・拒んだ取り込みは追記だけ（OrdersModule.AppendOnlyTables と同じ。所有者の書き換え・削除・TRUNCATE もトリガーが拒む）。
        // 性格は「確定版・保存期間あり」（設計メモ 5節）。性格の正本は関門のファイル DatabasePrivilegeRules.cs で、ここはその写し（PR #655 で両方に載せた）。
        ["orders.lab_result_source"] = new("SELECT", "INSERT", "UPDATE"),
        ["orders.lab_result_import"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_report"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_result"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_result_link"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_result_unlink"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 検査結果の確認（#534、docs/specs/lab-results-review.md 5節）。訂正・確認・確認の項目・取消の知らせの既読・拒んだ訂正の報告・取り込めていない訂正の既読は追記だけ
        // （OrdersModule.AppendOnlyTables と同じ。所有者の書き換え・削除・TRUNCATE もトリガーが拒む）。設計メモの性格は「確定版・保存期間あり」だが、正本の関門のファイル
        // DatabasePrivilegeRules.cs にも同じ性格を載せてある（基盤担当が同じPRで両方に載せた。lessons の #259）。
        ["orders.lab_report_correction"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_result_review"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_result_review_item"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_result_unlink_ack"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_result_import_rejection_report"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_result_blocked_correction_ack"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 検査結果への対応（#536、docs/specs/lab-result-followups.md 5節）。対応の種類は設定の表（名前・扱い・担当の職種・active・並びを変える。符号・削除はトリガーが拒む）。
        // 指示・対応の記録・取り下げ・訂正の確かめ・取消の確かめ・取り込めていない訂正の確かめは追記だけ（OrdersModule.AppendOnlyTables と同じ。所有者の書き換え・削除・
        // TRUNCATE もトリガーが拒む）。性格は「確定版・保存期間あり」（設計メモ 5節）。正本の関門のファイル DatabasePrivilegeRules.cs の行は基盤担当が同じPRで足す。
        ["orders.lab_followup_kind"] = new("SELECT", "INSERT", "UPDATE"),
        ["orders.lab_followup"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_followup_action"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_followup_withdrawal"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_followup_correction_ack"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_followup_unlink_ack"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_followup_blocked_ack"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // Orders の設定（#534、lab-results-review.md 5.6。care.setting・care.setting_change と同じ形）。いまの値は書き換える。変更の記録は追記だけ（トリガーも拒む）。
        // 変更の記録の性格は care.setting_change・billing_link.setting_change と同じ「確定版」。性格の正本は関門のファイル DatabasePrivilegeRules.cs で、
        // ここはその写し（PR #874 で両方に載せた）。
        ["orders.setting"] = new("SELECT", "INSERT", "UPDATE"),
        ["orders.setting_change"] = new(["SELECT", "INSERT"], [Finalized]),
        // 栄養指導の依頼（#537、docs/specs/lab-orders-and-nutrition-requests.md 5.1・5.5節）。依頼・確定した版・取消・受け付けは追記だけ（OrdersModule.AppendOnlyTables と同じ）。
        // 下書きは書き換えるが消させない。性格（依頼・版・取消・受け付けは「確定版・保存期間あり」、下書きは「保存期間あり」）の正本は関門のファイル
        // DatabasePrivilegeRules.cs で、ここはその写し（PR #743 で両方に載せた）。
        ["orders.nutrition_request"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.nutrition_request_draft"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["orders.nutrition_request_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.nutrition_request_cancellation"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.nutrition_request_acceptance"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 受け付けた後に取消した依頼の取消の確かめ（#538、docs/specs/nutrition-records.md 5.5）。追記だけ。
        ["orders.nutrition_request_cancellation_ack"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.lab_result_import_rejection"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #539（docs/specs/next-visit-guide.md 5節）。目安と目安の版は追記だけ。設定の表は #534 の行（上）を共有する。性格の正本は DatabasePrivilegeRules で、ここはその写し。
        ["orders.next_visit_guide"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.next_visit_guide_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 処方箋の発行・交付・始末・出さないの記録（#541、prescription-slips.md 5.1）
        ["orders.prescription_slip"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.prescription_slip_handover"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.prescription_slip_settlement"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["orders.prescription_slip_waiver"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #246（docs/specs/visit-flow.md 5.3節、billing-link.md 5.3節）。会計連携の台帳と患者の対応は5つとも追記だけ（SELECT・INSERT。REQ-501 の4）。
        // いまの対応（patient_link_current）の付け替えは M3 で UPDATE を足す。性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        // #550（docs/specs/documents.md 5節）。確定した版・様式の版と、破棄・取消・確かめの記録は追記だけ。様式の今の値と書きかけだけ UPDATE（守る列と順はトリガーが止める）。
        // 性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        ["documents.__ef_migrations_history"] = new(),
        ["documents.template"] = new("SELECT", "INSERT", "UPDATE"),
        ["documents.template_version"] = new(["SELECT", "INSERT"], [Finalized]),
        ["documents.template_field"] = new(["SELECT", "INSERT"], [Finalized]),
        ["documents.template_choice"] = new(["SELECT", "INSERT"], [Finalized]),
        ["documents.template_field_lab_item"] = new(["SELECT", "INSERT"], [Finalized]),
        ["documents.document"] = new(["SELECT", "INSERT"], [Retention]),
        ["documents.document_draft"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["documents.draft_field"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["documents.draft_choice"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["documents.draft_source"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["documents.document_version"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["documents.version_field"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["documents.version_choice"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["documents.version_source"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["documents.draft_discard"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["documents.document_cancellation"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["documents.document_notice_ack"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 印刷・交付は追記だけの記録、設定の変更の記録も追記だけ（5.6）。渡し方と今の設定だけ UPDATE。
        ["documents.document_print"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["documents.document_handover"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["documents.handover_method"] = new("SELECT", "INSERT", "UPDATE"),
        ["documents.setting"] = new("SELECT", "INSERT", "UPDATE"),
        ["documents.setting_change"] = new(["SELECT", "INSERT"], [Finalized]),
        ["billing_link.__ef_migrations_history"] = new(),
        ["billing_link.patient_link"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.patient_link_current"] = new(["SELECT", "INSERT"], [Retention]),
        ["billing_link.submission"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.submission_attempt"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.submission_attempt_result"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 医師・診療科の対応表（#427、docs/specs/billing-link-m3.md 4.1）。記録は追記だけ、いまの対応は付け替えで UPDATE する（守る列はトリガーで止める）が消させない。
        ["billing_link.physician_link"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.physician_link_current"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["billing_link.department_link"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.department_link_current"] = new(["SELECT", "INSERT", "UPDATE"], [Retention]),
        ["billing_link.visit_link"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.setting_change"] = new(["SELECT", "INSERT"], [Finalized]),
        ["billing_link.receipt_visit_list_view"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // 中途データの明細と「会計待ち」の印の試み（#430、docs/specs/billing-medical-data.md 4.3）。追記だけで、確定版・保存期間あり。
        ["billing_link.submission_drug_item"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.submission_drug_item_timing"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #467（BL-4b、billing-medical-data.md 4.3）。送った病名の明細も追記だけで、確定版・保存期間あり。
        ["billing_link.submission_disease_item"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #543（billing-medical-data.md 12節）。送った検査・栄養指導の明細も追記だけで、確定版・保存期間あり。
        ["billing_link.submission_lab_item"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.submission_nutrition_item"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.awaiting_billing_mark"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #431（docs/specs/billing-link-m3.md 12.5）。「レセコンで直した」の記録は追記だけ（SELECT・INSERT）。
        ["billing_link.manual_resolution"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #432（docs/specs/billing-link-m3.md 13.2）。照合の実行と行は追記だけ（SELECT・INSERT）。
        ["billing_link.reconciliation_run"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.reconciliation_item"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #434（docs/specs/billing-automation.md 8節）。背景の処理の送信の仕事・終わり・送り直しの停止は追記だけ（SELECT・INSERT）。
        ["billing_link.auto_send_request"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.auto_send_outcome"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.auto_resend_stop"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #542（docs/specs/billing-link-m3.md 14.5）。照会・伝票・会計済みの記録・使った伝票は追記だけ（SELECT・INSERT）。
        ["billing_link.settlement_inquiry"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.settlement_invoice"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.settlement_confirmation"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.settlement_confirmed_invoice"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #611（docs/specs/insurance.md 9節）。組合せ番号の対応・組の中身・外した記録は追記だけ（SELECT・INSERT）。付け替えは前の対応を指す行を足す。
        ["billing_link.insurance_combination_link"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.insurance_combination_member"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        ["billing_link.insurance_combination_link_removal"] = new(["SELECT", "INSERT"], [Finalized, Retention]),
        // #273（docs/specs/care-followup.md 5.2節）。抽出の実行・拾った理由・割当と引継ぎ・連絡の試み・設定の変更の記録は追記だけ（SELECT・INSERT）。
        // 台帳・作業・設定のいまの値は UPDATE まで（閉じた作業・終えた台帳の書き換えはトリガーが拒む）。DELETE はどの表にも与えない。
        // 追記だけの5表の性格は「確定版」（UPDATE・DELETE を与えない。#335 のセキュリティレビュー必須1）。保存期間（retention）は M5 の要求で決める。
        // 性格の正本は DatabasePrivilegeRules（関門のファイル）で、ここはその写し。
        ["care.__ef_migrations_history"] = new(),
        ["care.enrollment"] = new("SELECT", "INSERT", "UPDATE"),
        ["care.enrollment_primary_staff_change"] = new(["SELECT", "INSERT"], [Finalized]), // #557（care-enrollment.md 8.3）。主担当の履歴。確定版、追記だけ
        ["care.extraction_run"] = new(["SELECT", "INSERT"], [Finalized]),
        ["care.task"] = new("SELECT", "INSERT", "UPDATE"),
        ["care.task_trigger"] = new(["SELECT", "INSERT"], [Finalized]),
        ["care.task_assignment"] = new(["SELECT", "INSERT"], [Finalized]),
        ["care.contact_attempt"] = new(["SELECT", "INSERT"], [Finalized]),
        ["care.setting"] = new("SELECT", "INSERT", "UPDATE"),
        ["care.setting_change"] = new(["SELECT", "INSERT"], [Finalized]),
        ["care.source_patient_lookup"] = new(["SELECT", "INSERT"], [Finalized, Retention]), // #308（fhir-read-api.md 9節）。確定版・保存期間あり、追記だけ
    };

    /// <summary>zero_app に USAGE を与えるスキーマ。ここにないスキーマ（public を含む）には何も与えない。CREATE はどこにも与えない。</summary>
    internal static readonly IReadOnlySet<string> SchemasWithAppUsage = new HashSet<string>(StringComparer.Ordinal) { "platform", "tenancy", "access", "audit", "patients", "reception", "records", "orders", "documents", "billing_link", "care" };

    /// <summary>
    /// EXECUTE を与える関数（schema.name）と、その役割。破棄の関数（NFR-063 の2）ができたら zero_purge だけで足す。
    /// この一覧にない関数は、zero_app・zero_app_login・PUBLIC のだれも実行できない。zero_app_login は zero_app の権限を受け継ぐので、zero_app に与えた関数は両方に書く。
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string[]> FunctionExecute = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        // #85（docs/specs/authorization.md 2.1節）。職種の配列の CHECK 制約の評価に要る。表を読まない不変の関数で、SECURITY DEFINER ではない。
        ["access.text_array_is_distinct"] = ["zero_app", "zero_app_login"],
        // #87（docs/specs/patients.md 4.1節）。患者番号の CHECK 制約の評価に要る。表を読まない不変の関数で、SECURITY DEFINER ではない。
        ["patients.damm_is_valid"] = ["zero_app", "zero_app_login"],
        ["orders.damm_is_valid"] = ["zero_app", "zero_app_login"], // 検査の依頼番号の CHECK（#1629。patients.damm_is_valid と同じ扱い）
    };

    /// <summary>SECURITY DEFINER にしてよい関数（schema.name）。M2 時点では空。</summary>
    internal static readonly IReadOnlySet<string> AllowedSecurityDefiner = new HashSet<string>(StringComparer.Ordinal);
}
