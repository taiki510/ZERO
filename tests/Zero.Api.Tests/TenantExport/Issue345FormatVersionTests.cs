using System.Text.Json.Nodes;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 書き出しの形の版（docs/specs/tenant-export.md 5.4節）。#345 で予約の表を足して版を2に、#368 で受付に appointmentId を足して版を3に上げた。
/// 古い版（1・2）の読みは残す（「古い版の読みは、リリースした版について残し続ける（試作の間は全部）」）。版1の書き出しには予約のファイルがないので、0件として読む。
/// 版1・2の受付の行には appointmentId がないので、null（予約なしの受付）として読む。
/// 実装者（#345・#368 の開発担当）が足した試験（受入テストではない）。
/// </summary>
[Trait("Issue", "345")]
public sealed class Issue345FormatVersionTests : TenantExportTestBase
{
    private static readonly string[] AppointmentFiles = ["reception/appointment.ndjson", "reception/appointment_event.ndjson"];

    private const string EncounterFile = "reception/encounter.ndjson";

    /// <summary>版5で足した会計連携の自動の処理のファイル（#434、billing-automation.md 15.3）。</summary>
    internal static readonly string[] AutomationFiles =
        ["billing_link/auto_send_request.ndjson", "billing_link/auto_send_outcome.ndjson", "billing_link/auto_resend_stop.ndjson"];

    /// <summary>版5で足した主体の種類の項目（ファイルごと）。</summary>
    internal static readonly (string File, string Field)[] ActorKindFields =
    [
        ("reception/encounter_status_change.ndjson", "changedByKind"),
        ("billing_link/submission.ndjson", "requestedByKind"),
        ("billing_link/submission_attempt.ndjson", "startedByKind"),
        ("billing_link/visit_link.ndjson", "linkedByKind"),
        ("billing_link/awaiting_billing_mark.ndjson", "triedByKind"),
        ("billing_link/reconciliation_run.ndjson", "initiator"),
    ];

    /// <summary>版6で足した会計連携の送った病名の明細のファイル（#467、billing-medical-data.md 4.3）。</summary>
    internal static readonly string[] DiseaseItemFiles = ["billing_link/submission_disease_item.ndjson"];

    /// <summary>版8で足した会計の結果の照会と会計済みのファイル（#542、billing-link-m3.md 14.11）。</summary>
    internal static readonly string[] SettlementFiles =
    [
        "billing_link/settlement_inquiry.ndjson", "billing_link/settlement_invoice.ndjson", "billing_link/settlement_confirmation.ndjson",
        "billing_link/settlement_confirmed_invoice.ndjson",
    ];

    /// <summary>版9で足した病名のファイル（#554、tenant-export.md 16.4）。</summary>
    internal static readonly string[] DiseaseFiles =
        ["orders/disease.ndjson", "orders/disease_content.ndjson", "orders/disease_content_modifier.ndjson", "orders/disease_version.ndjson"];

    /// <summary>版10で足した予診と測定の項目のファイル（#531、preinterview.md 14節）。</summary>
    internal static readonly string[] PreinterviewFiles =
    [
        "records/measurement_item.ndjson", "records/measurement_item_change.ndjson", "records/preinterview.ndjson", "records/preinterview_version.ndjson",
        "records/preinterview_measurement.ndjson", "records/preinterview_voiding.ndjson",
    ];

    /// <summary>版12で処方の下書きに足した訂正の項目（#540）。</summary>
    private static readonly string[] DraftCorrectionFields = ["attemptNumber", "baseVersionId", "baseVersionNumber", "correctionReason", "createRequestId", "createdAt"];

    /// <summary>版13で足した保険の4表と組合せ番号の対応の3表のファイル（#612、tenant-export.md 19.2）。</summary>
    internal static readonly string[] InsuranceFiles =
    [
        "patients/insurance.ndjson", "patients/insurance_version.ndjson", "patients/insurance_verification.ndjson", "patients/insurance_review_acknowledgement.ndjson",
        "billing_link/insurance_combination_link.ndjson", "billing_link/insurance_combination_member.ndjson", "billing_link/insurance_combination_link_removal.ndjson",
    ];

    /// <summary>版14で足した受付の保険の選択・選択の中身・受付の資格確認のファイル（#530、reception-insurance.md 8節）。</summary>
    internal static readonly string[] ReceptionInsuranceFiles =
    [
        "reception/encounter_insurance_selection.ndjson", "reception/encounter_insurance_selection_member.ndjson", "reception/encounter_eligibility_check.ndjson",
    ];

    /// <summary>今の書き出しを、版13の形（受付の保険の選択・資格確認のファイルと目録の行がない。#530 より前）に直す。</summary>
    internal static void MakeVersion13(string folder)
    {
        MakeVersion14(folder);
        foreach (var path in ReceptionInsuranceFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 13;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => ReceptionInsuranceFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版24で足した問診のファイル（#546、questionnaire-intake.md 11節）。画像のバイト列のフォルダ（1枚1ファイル）は <see cref="QuestionnaireImageContentFolder"/>。</summary>
    internal static readonly string[] QuestionnaireFiles =
    [
        "reception/questionnaire_item.ndjson", "reception/questionnaire_item_change.ndjson", "reception/questionnaire.ndjson", "reception/questionnaire_change.ndjson",
        "reception/questionnaire_link.ndjson", "reception/questionnaire_unlink.ndjson", "reception/questionnaire_entry_version.ndjson",
        "reception/questionnaire_answer.ndjson", "reception/questionnaire_image.ndjson", "reception/questionnaire_image_removal.ndjson",
        "reception/questionnaire_confirmation.ndjson",
    ];

    /// <summary>画像のバイト列のフォルダ（版24。#546）。</summary>
    internal const string QuestionnaireImageContentFolder = "reception/questionnaire_image_content/";

    /// <summary>
    /// 今の書き出しを、版23の形（問診のファイル・画像のフォルダと目録の行がない。#546 より前）に直す。古い版を名乗りながら新しいファイルを持つ書き出しは
    /// 拒まれるので、除いてから版を下げる（#546 の PR で足した。問診のある場面では、問診なしとして読まれる。はじめ版21に下げる形で作ったが、
    /// #538 が版22、#911 が版23を先に使ったので版23に下げる形にした）。版25の分（#543）は先に <see cref="MakeVersion24"/> で戻す（#543 の PR で合わせた）。
    /// </summary>
    internal static void MakeVersion23(string folder)
    {
        MakeVersion24(folder);
        foreach (var path in QuestionnaireFiles)
            File.Delete(Path.Combine(folder, path));
        var images = Path.Combine(folder, QuestionnaireImageContentFolder);
        if (Directory.Exists(images))
            Directory.Delete(images, recursive: true);
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 23;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => QuestionnaireFiles.Contains((string?)f!["path"])
                                                   || ((string?)f!["path"])?.StartsWith(QuestionnaireImageContentFolder, StringComparison.Ordinal) == true).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版37で足した記録の版の印刷の2つのファイル（#550 の D、documents.md 7.4.4）。</summary>
    internal static readonly string[] RecordPrintFiles = ["records/record_version_print.ndjson", "records/record_version_print_lab_link.ndjson"];

    /// <summary>版38で足した申請と決定のファイル（#84 の実装B、staff-administration.md 14節）。</summary>
    internal static readonly string[] StaffChangeFiles = ["access/staff_change_request.ndjson", "access/staff_change_decision.ndjson"];

    /// <summary>版41で足した検査の依頼番号と連番のファイル（#1629、specimen-collection.md 8節）。</summary>
    internal static readonly string[] LabOrderNumberFiles = ["orders/lab_order_number.ndjson", "orders/lab_order_number_counter.ndjson"];

    /// <summary>
    /// 今の書き出しを、版40の形（検査の依頼番号と連番のファイルがない。#1629 より前。tenant-export.md 37節）に直す。
    /// </summary>
    internal static void MakeVersion40(string folder)
    {
        foreach (var path in LabOrderNumberFiles)
        {
            Assert.True(File.Exists(Path.Combine(folder, path)), $"書き出しに {path} がない");
            File.Delete(Path.Combine(folder, path));
        }

        RewriteManifest(folder, m =>
        {
            Assert.Equal(41, (int)m["formatVersion"]!);
            m["formatVersion"] = 40;
            var entries = m["files"]!.AsArray();
            foreach (var entry in entries.Where(f => LabOrderNumberFiles.Contains((string?)f!["path"])).ToList()) entries.Remove(entry);
        });
    }

    /// <summary>版40で足した診療科の変更の記録のファイル（#1635）。</summary>
    internal const string DepartmentChangeFile = "reception/department_change.ndjson";

    /// <summary>
    /// 今の書き出しを、版39の形（診療科の変更の記録のファイルと目録の行、診療科の版番号がない。#1635 より前）に直す。版41の分（#1629）は先に <see cref="MakeVersion40"/> で戻す。
    /// </summary>
    internal static void MakeVersion39(string folder)
    {
        MakeVersion40(folder);
        File.Delete(Path.Combine(folder, DepartmentChangeFile));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 39;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => (string?)f!["path"] == DepartmentChangeFile).ToList())
                files.Remove(entry);
        });
        Rewrite(folder, "reception/department.ndjson", rows =>
        {
            foreach (var row in rows)
                Assert.True(row.Remove("revision"), "診療科の行に revision がない");
            return rows;
        });
    }

    /// <summary>今の書き出しを、版38の形（職員の登録した人がない。#84 の実装Cより前。tenant-export.md 35節）に直す。</summary>
    internal static void MakeVersion38(string folder)
    {
        MakeVersion39(folder);
        RewriteManifest(folder, m => m["formatVersion"] = 38);
        Rewrite(folder, "access/staff.ndjson", rows =>
        {
            foreach (var row in rows)
                Assert.True(row.Remove("registeredBy"), "職員の行に registeredBy がない");
            return rows;
        });
    }

    /// <summary>
    /// 今の書き出しを、版37の形（申請・決定のファイルと目録の行、職員の職種の版番号、職種の変更の承認の3項目がない。#84 の実装Bより前。tenant-export.md 34節）に直す。
    /// 利用状態の履歴の承認の項目は版36からあるので残る：承認つきの無効化・戻しのある場面では、版37を名乗れない（申請がないので拒まれる）。
    /// 版39の分（#84 の実装C）は先に <see cref="MakeVersion38"/> で戻す。
    /// </summary>
    internal static void MakeVersion37(string folder)
    {
        MakeVersion38(folder);
        foreach (var path in StaffChangeFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 37;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => StaffChangeFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
        foreach (var (file, fields) in new (string, string[])[]
                 { ("access/staff.ndjson", ["rolesRevision"]), ("access/staff_role_change.ndjson", ["changeRequestId", "approvedBy", "approvalKind"]) })
        {
            Rewrite(folder, file, rows =>
            {
                foreach (var row in rows)
                    foreach (var field in fields)
                        Assert.True(row.Remove(field), $"{file} の行に {field} がない");
                return rows;
            });
        }
    }

    /// <summary>
    /// 今の書き出しを、版36の形（記録の版の印刷の2つのファイルと目録の行がない。#550 の D より前。tenant-export.md 33節）に直す。版38の分（#84 の実装B）は先に
    /// <see cref="MakeVersion37"/> で戻す。
    /// </summary>
    internal static void MakeVersion36(string folder)
    {
        MakeVersion37(folder);
        foreach (var path in RecordPrintFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 36;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => RecordPrintFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版36で利用者に足した項目（#84）。</summary>
    private static readonly string[] UsageFields = ["usageStatus", "usageRevision", "credentialRevision", "lastLoginAt"];

    /// <summary>
    /// 今の書き出しを、版35の形（利用状態の履歴のファイルと目録の行、利用者の4つの項目がない。#84 より前）に直す。止めた人のいる場面では、全員が有効として読まれる
    /// （#84 の PR で足した。tenant-export.md 5.4、staff-administration.md 14節）。版37の分（#550 の D）は先に <see cref="MakeVersion36"/> で戻す。
    /// </summary>
    internal static void MakeVersion35(string folder)
    {
        MakeVersion36(folder);
        const string changes = "access/user_usage_change.ndjson";
        File.Delete(Path.Combine(folder, changes));
        Rewrite(folder, "access/user.ndjson", rows =>
        {
            foreach (var row in rows)
                foreach (var field in UsageFields)
                    Assert.True(row.Remove(field), $"利用者の行に {field} がない");
            return rows;
        });
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 35;
            var files = m["files"]!.AsArray();
            files.Remove(files.Single(f => (string?)f!["path"] == changes));
        });
    }

    /// <summary>
    /// 今の書き出しを、版33の形（documents/ の17のファイルと目録の行がない。#550 より前）に直す。文書のある場面では、文書なしとして読まれる（#550 の PR で足した。tenant-export.md 31節）。
    /// </summary>
    internal static void MakeVersion33(string folder)
    {
        MakeVersion35(folder); // 版37・36の分（#550 の D・#84）
        Directory.Delete(Path.Combine(folder, "documents"), recursive: true);
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 33;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => ((string?)f!["path"])?.StartsWith("documents/", StringComparison.Ordinal) == true).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版32で足した主担当の履歴のファイル（#557、care-enrollment.md 8.4）。</summary>
    internal const string PrimaryStaffChangeFile = "care/enrollment_primary_staff_change.ndjson";

    /// <summary>今の書き出しを、版32の形（次回の目安による抽出の列がない。#561 より前。next-visit-follow-up.md 6.2）に直す。次回の目安で拾った作業のない場面に使う。</summary>
    internal static void MakeVersion32(string folder)
    {
        MakeVersion33(folder); // 版34の分（#550）
        foreach (var (file, field) in new[] { ("care/extraction_run.ndjson", "nextVisitOverdueDays"), ("care/task.ndjson", "visitOrBookingFound") })
        {
            Rewrite(folder, file, rows =>
            {
                foreach (var row in rows) row.Remove(field);
                return rows;
            });
        }

        RewriteManifest(folder, m => m["formatVersion"] = 32);
    }

    /// <summary>
    /// 今の書き出しを、版31の形（主担当の履歴のファイルと目録の行がない。#557 より前）に直す。登録の confirmedLookupId と確かめの数の列も除くので、
    /// care/ に行のある場面でも使える。
    /// </summary>
    internal static void MakeVersion31(string folder)
    {
        MakeVersion32(folder); // 版33の分（#561）
        File.Delete(Path.Combine(folder, PrimaryStaffChangeFile));
        foreach (var (file, fields) in new[]
                 {
                     ("care/enrollment.ndjson", new[] { "confirmedLookupId" }),
                     ("care/source_patient_lookup.ndjson", ["sameKanaCount", "sameBirthDateCount", "sameKanaAndBirthDateCount"]),
                 })
        {
            Rewrite(folder, file, rows =>
            {
                foreach (var row in rows)
                    foreach (var field in fields) row.Remove(field);
                return rows;
            });
        }

        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 31;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => (string?)f!["path"] == PrimaryStaffChangeFile).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版31で足した患者の背景（アレルギー・既往歴・他院の処方薬）の5つのファイル（#609、tenant-export.md 30節）。</summary>
    internal static readonly string[] PatientBackgroundFiles =
    [
        "patients/background_entry.ndjson", "patients/allergy_entry_version.ndjson", "patients/medical_history_entry_version.ndjson",
        "patients/outside_medication_entry_version.ndjson", "patients/background_section_event.ndjson",
    ];

    /// <summary>
    /// 今の書き出しを、版30の形（患者の背景の5つのファイルと目録の行がない。#609 より前）に直す。古い版を名乗りながら新しいファイルを持つ書き出しは拒まれるので、
    /// 除いてから版を下げる（患者の背景のある場面では、記録なし＝未確認として読まれる。#609 の PR で足した）。版32の分（#557）は先に <see cref="MakeVersion31"/> で戻す。
    /// </summary>
    internal static void MakeVersion30(string folder)
    {
        MakeVersion31(folder);
        foreach (var path in PatientBackgroundFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 30;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => PatientBackgroundFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版29で足したO欄への引用のファイル（#535、record-quotations.md 9.1）。</summary>
    internal static readonly string[] QuotationFiles = ["records/record_draft_quotation.ndjson", "records/record_version_quotation.ndjson"];

    /// <summary>
    /// 今の書き出しを、版28の形（O欄への引用の2つのファイルと目録の行がない。#535 より前）に直す。古い版を名乗りながら新しいファイルを持つ書き出しは拒まれるので、
    /// 除いてから版を下げる（引用のある場面では、引用なしとして読まれる。#535 の PR で足した。はじめ版25に下げる形で作ったが、#949 が版26、#541 が版27、#547 が版28を先に使ったので版28に下げる形にした）。
    /// 版31・32の分（#609・#557）は先に <see cref="MakeVersion30"/> で戻す。版30の検査漏れの列（#562）は除かない：care/ に行のある場面には使えない（この道具を使う場面に care/ の行はない）。
    /// </summary>
    internal static void MakeVersion28(string folder)
    {
        MakeVersion30(folder);
        foreach (var path in QuotationFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 28;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => QuotationFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版25の次の版で足す検査結果への対応の7つのファイル（#949、lab-result-followups.md 12節）。</summary>
    internal static readonly string[] LabFollowUpFiles =
    [
        "orders/lab_followup_kind.ndjson", "orders/lab_followup.ndjson", "orders/lab_followup_action.ndjson", "orders/lab_followup_withdrawal.ndjson",
        "orders/lab_followup_correction_ack.ndjson", "orders/lab_followup_unlink_ack.ndjson", "orders/lab_followup_blocked_ack.ndjson",
    ];

    /// <summary>
    /// 今の書き出しを、版25の形（検査結果への対応の7つのファイルと目録の行がない。#949 より前）に直す。#949 の実装の前の書き出し（今が版25）に当てても何も変わらない。
    /// 受入テスト（qa）が足した。処方箋の発行の分（#541、版27）は先に <see cref="MakeVersion26"/> で戻す（#541 の PR で合わせた）。
    /// </summary>
    internal static void MakeVersion25(string folder)
    {
        MakeVersion26(folder);
        foreach (var path in LabFollowUpFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 25;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => LabFollowUpFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版25で足した会計連携の送った検査・栄養指導の明細のファイル（#543、billing-medical-data.md 12.10。はじめ版23で作ったが、#911 が版23、#546 が版24を先に使ったので、その次）。</summary>
    internal static readonly string[] LabNutritionItemFiles =
    [
        "billing_link/submission_lab_item.ndjson", "billing_link/submission_nutrition_item.ndjson",
    ];

    /// <summary>版28で足した記録のひな形のファイル（#547、record-templates.md 9節）。</summary>
    internal static readonly string[] RecordTemplateFiles =
    [
        "records/record_template.ndjson", "records/record_template_item.ndjson", "records/record_template_choice.ndjson",
    ];

    /// <summary>今の書き出しを、版27の形（記録のひな形の3つのファイルと目録の行がない。#547 より前）に直す。古い版を名乗りながら持つ書き出しは拒まれる。版29の分（#535）は先に <see cref="MakeVersion28"/> で戻す。</summary>
    internal static void MakeVersion27(string folder)
    {
        MakeVersion28(folder);
        foreach (var path in RecordTemplateFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 27;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => RecordTemplateFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>
    /// 版27の形を経て、処方箋の発行の表がない版26の形に直す：#541 の4つのファイルと目録の行を除き、版を下げる
    /// （古い版を名乗りながら新しいファイルを持つ書き出しは拒まれるので、除いてから版を下げる。#541 の PR で足した）。版28・29の分（#547・#535）は先に <see cref="MakeVersion27"/> で戻す。
    /// </summary>
    internal static void MakeVersion26(string folder)
    {
        MakeVersion27(folder);
        foreach (var path in PrescriptionSlipFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 26;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(e => PrescriptionSlipFiles.Contains((string?)e!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>処方箋の発行・交付・始末・出さないの記録のファイル（#541。形の版27）。</summary>
    internal static readonly string[] PrescriptionSlipFiles =
    [
        "orders/prescription_slip.ndjson", "orders/prescription_slip_handover.ndjson", "orders/prescription_slip_settlement.ndjson", "orders/prescription_slip_waiver.ndjson",
    ];

    /// <summary>
    /// 今の書き出しを、版24の形（会計連携の検査・栄養指導の明細の2つのファイルと目録の行、送信の件数の2列、「直した」の写しの2列がない。#543 より前）に直す。
    /// 古い版を名乗りながら新しいファイル・項目を持つ書き出しは拒まれるので、除いてから版を下げる（検査・栄養指導を送っていない場面に使う。#543 の PR で足した。
    /// はじめ版23に下げる形で作ったが、#546 が版24を先に使ったので版24に下げる形にした）。検査結果への対応の分（#949）は先に <see cref="MakeVersion25"/> で戻す。
    /// </summary>
    internal static void MakeVersion24(string folder)
    {
        MakeVersion25(folder);
        foreach (var path in LabNutritionItemFiles)
            File.Delete(Path.Combine(folder, path));
        foreach (var (file, fields) in new[]
                 {
                     ("billing_link/submission.ndjson", new[] { "labItemCount", "nutritionItemCount" }),
                     ("billing_link/manual_resolution.ndjson", new[] { "labOrderVersions", "nutritionRecordVersions" }),
                 })
        {
            if (!File.Exists(Path.Combine(folder, file))) continue;
            Rewrite(folder, file, rows =>
            {
                foreach (var row in rows)
                    foreach (var field in fields)
                        row.Remove(field);
                return rows;
            });
        }

        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 24;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => LabNutritionItemFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版23で処方の行に足した投与総量の項目（#911、prescription-slips.md 13節）。</summary>
    internal static readonly string[] LineTotalFields = ["totalAmount", "totalUnit", "totalUnitDecimals"];

    /// <summary>
    /// 今の書き出しを、版22の形（処方の行の投与総量の3項目がない。#911 より前）に直す。古い版を名乗りながら新しい項目を持つ書き出しは拒まれるので、
    /// 除いてから版を下げる（prescription-slips.md 13節。#911 の PR で足した）。#546 の版24の分（と #543 の版25の分）は先に <see cref="MakeVersion23"/> で戻す（#546・#543 の PR で足した）。
    /// </summary>
    internal static void MakeVersion22(string folder)
    {
        MakeVersion23(folder);
        if (File.Exists(Path.Combine(folder, "orders/prescription_line.ndjson")))
        {
            Rewrite(folder, "orders/prescription_line.ndjson", rows =>
            {
                foreach (var row in rows)
                    foreach (var field in LineTotalFields)
                        row.Remove(field);
                return rows;
            });
        }

        RewriteManifest(folder, m => m["formatVersion"] = 22);
    }

    /// <summary>版22で足した栄養指導の記録の既読・取消の確かめと、依頼の取消の確かめのファイル（#538、nutrition-records.md 10節）。</summary>
    internal static readonly string[] NutritionRecordFiles =
    [
        "records/nutrition_record_read.ndjson", "records/nutrition_record_void_ack.ndjson", "orders/nutrition_request_cancellation_ack.ndjson",
    ];

    /// <summary>
    /// 今の書き出しを、版21の形（栄養指導の記録の3つのファイルと目録の行、記録の依頼の2列、下書き・版の時間・形の2列がない。#538 より前）に直す。
    /// 古い版を名乗りながら新しいファイル・項目を持つ書き出しは拒まれるので、除いてから版を下げる（栄養指導の記録のない場面に使う。#538 の PR で足した。
    /// はじめ版20に下げる MakeVersion20 として作ったが、#545 が先に版21を使ったので版21に下げる形にした）。
    /// #911 の版23・#546 の版24の分は先に <see cref="MakeVersion22"/> で戻す。
    /// </summary>
    internal static void MakeVersion21(string folder)
    {
        MakeVersion22(folder);
        foreach (var path in NutritionRecordFiles)
            File.Delete(Path.Combine(folder, path));
        foreach (var (file, fields) in new[]
                 {
                     ("records/clinical_record.ndjson", new[] { "nutritionRequestId", "nutritionRequestedBy" }),
                     ("records/record_draft.ndjson", new[] { "guidanceMinutes", "guidanceForm" }),
                     ("records/record_version.ndjson", new[] { "guidanceMinutes", "guidanceForm" }),
                 })
        {
            if (!File.Exists(Path.Combine(folder, file))) continue;
            Rewrite(folder, file, rows =>
            {
                foreach (var row in rows)
                    foreach (var field in fields)
                        row.Remove(field);
                return rows;
            });
        }

        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 21;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => NutritionRecordFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版21で足した受付の設定の変更の記録のファイル（#545、reception-list-remaining.md 10節）。</summary>
    internal static readonly string[] ReceptionSettingFiles = ["reception/setting_change.ndjson"];

    /// <summary>
    /// 今の書き出しを、版20の形（受付の設定の変更の記録のファイルと目録の行、受付の遷移の requestId がない。#545 より前）に直す。
    /// 古い版を名乗りながら新しいファイル・項目を持つ書き出しは拒まれるので、除いてから版を下げる（手での戻しのない場面に使う）。
    /// #538 の版22の分は先に <see cref="MakeVersion21"/> で戻す（#538 の PR で足した）。
    /// </summary>
    internal static void MakeVersion20(string folder)
    {
        MakeVersion21(folder);
        foreach (var path in ReceptionSettingFiles)
            File.Delete(Path.Combine(folder, path));
        if (File.Exists(Path.Combine(folder, "reception/encounter_status_change.ndjson")))
        {
            Rewrite(folder, "reception/encounter_status_change.ndjson", rows =>
            {
                foreach (var row in rows) row.Remove("requestId");
                return rows;
            });
        }

        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 20;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => ReceptionSettingFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版20で足した医療機関の届け出た情報の版のファイル（#910、prescription-slips.md 13節）。</summary>
    internal const string FacilityProfileFile = "access/facility_profile_version.ndjson";

    /// <summary>
    /// 今の書き出しを、版19の形（医療機関の届け出た情報の版のファイルと目録の行がない。#910 より前）に直す。古い版を名乗りながら新しいファイルを持つ書き出しは
    /// 拒まれるので、除いてから版を下げる（#910 の PR で足した。#545 の版21・#538 の版22の分は先に <see cref="MakeVersion20"/> で戻す）。
    /// </summary>
    internal static void MakeVersion19(string folder)
    {
        MakeVersion20(folder);
        File.Delete(Path.Combine(folder, FacilityProfileFile));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 19;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => (string?)f!["path"] == FacilityProfileFile).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版19で足した次回の目安と版のファイル（#539、next-visit-guide.md 5.5）。</summary>
    internal static readonly string[] NextVisitGuideFiles = ["orders/next_visit_guide.ndjson", "orders/next_visit_guide_version.ndjson"];

    /// <summary>
    /// 今の書き出しを、版18の形（次回の目安と版のファイルと目録の行がない。#539 より前）に直す。古い版を名乗りながら目安のファイルを持つ書き出しは拒まれるので、
    /// 除いてから版を下げる（目安のある場面では、目安なしとして読まれる）。
    /// </summary>
    internal static void MakeVersion18(string folder)
    {
        MakeVersion19(folder);
        foreach (var path in NextVisitGuideFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 18;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => NextVisitGuideFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版18で足した検査結果の訂正・医師の確認・既読・拒んだ訂正の6つのファイル（#534、lab-results-review.md 12節）。</summary>
    internal static readonly string[] LabReviewFiles =
    [
        "orders/lab_report_correction.ndjson", "orders/lab_result_review.ndjson", "orders/lab_result_review_item.ndjson", "orders/lab_result_unlink_ack.ndjson",
        "orders/lab_result_import_rejection_report.ndjson", "orders/lab_result_blocked_correction_ack.ndjson",
        // 同じ版18で足した Orders の設定の変更の履歴（#534。lab-results-review.md 5.6・12節）
        "orders/setting_change.ndjson",
    ];

    /// <summary>
    /// 今の書き出しを、版17の形（検査結果の訂正・確認・既読・拒んだ訂正の6つのファイルと Orders の設定の変更の履歴のファイルと目録の行、値の行の correctionId・取り込みの行の correctedReportCount がない。
    /// #534 より前）に直す。古い版を名乗りながら新しいファイル・項目を持つ書き出しは拒まれるので、除いてから版を下げる（訂正・確認のない場面に使う）。
    /// </summary>
    internal static void MakeVersion17(string folder)
    {
        MakeVersion18(folder);
        foreach (var path in LabReviewFiles)
            File.Delete(Path.Combine(folder, path));
        foreach (var (file, field) in new[]
                 {
                     ("orders/lab_result.ndjson", "correctionId"), ("orders/lab_result.ndjson", "itemNo"), ("orders/lab_result_import.ndjson", "correctedReportCount"),
                 })
        {
            if (!File.Exists(Path.Combine(folder, file))) continue;
            Rewrite(folder, file, rows =>
            {
                foreach (var row in rows) row.Remove(field);
                return rows;
            });
        }

        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 17;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => LabReviewFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>版17で足した病名の取消のファイル（#470、diseases.md 15.9）。</summary>
    internal static readonly string[] DiseaseCancellationFiles = ["orders/disease_cancellation.ndjson"];

    /// <summary>
    /// 今の書き出しを、版16の形（病名の取消のファイルと目録の行がない。#470 より前）に直す。古い版を名乗りながら取消のファイルを持つ書き出しは拒まれるので、
    /// 除いてから版を下げる（取消のある場面では、取消なしとして読まれる）。
    /// </summary>
    internal static void MakeVersion16(string folder)
    {
        MakeVersion17(folder);
        foreach (var path in DiseaseCancellationFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 16;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => DiseaseCancellationFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>
    /// 今の書き出しを、版14の形（記録の行に追記の3列がない。#548 より前。record-addenda.md 10節）に直す。版14以前には追記がないので、追記の行は場面に含めない。
    /// </summary>
    internal static void MakeVersion14(string folder)
    {
        MakeVersion15(folder);
        WithoutAddendumFields(folder);
        RewriteManifest(folder, m => m["formatVersion"] = 14);
    }

    /// <summary>版16で足した検査の指示・検査のセット・検査結果の15のファイル（#733、tenant-export.md 20.6）。</summary>
    internal static readonly string[] LabFiles =
    [
        "orders/lab_set.ndjson", "orders/lab_set_item.ndjson", "orders/lab_order.ndjson", "orders/lab_order_content.ndjson", "orders/lab_order_item.ndjson",
        "orders/lab_order_draft.ndjson", "orders/lab_order_version.ndjson", "orders/lab_order_cancellation.ndjson", "orders/lab_result_source.ndjson",
        "orders/lab_result_import.ndjson", "orders/lab_report.ndjson", "orders/lab_result.ndjson", "orders/lab_result_link.ndjson", "orders/lab_result_unlink.ndjson",
        "orders/lab_result_import_rejection.ndjson",
    ];

    /// <summary>版16で検査と一緒に足した栄養指導の依頼の5つのファイル（#733、tenant-export.md 20.11。#537 の表）。</summary>
    internal static readonly string[] NutritionRequestFiles =
    [
        "orders/nutrition_request.ndjson", "orders/nutrition_request_draft.ndjson", "orders/nutrition_request_version.ndjson",
        "orders/nutrition_request_cancellation.ndjson", "orders/nutrition_request_acceptance.ndjson",
    ];

    /// <summary>
    /// 今の書き出しを、版15の形（検査の15と栄養指導の依頼の5のファイルと目録の行がなく、scope.excluded に orders_lab がある。#733 より前）に直す。
    /// 古い版を名乗りながら検査・依頼のファイルを持つ書き出しは拒まれるので、除いてから版を下げる。
    /// </summary>
    internal static void MakeVersion15(string folder)
    {
        MakeVersion16(folder);
        var removed = LabFiles.Concat(NutritionRequestFiles).ToArray();
        foreach (var path in removed)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 15;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => removed.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
            var excluded = m["scope"]!["excluded"]!.AsArray();
            if (!excluded.Any(a => (string?)a!["area"] == "orders_lab"))
                excluded.Add(new JsonObject
                {
                    ["area"] = "orders_lab", ["reason"] = "検査の指示と検査のセット（Orders の lab_order など8表。#532）。範囲に足すのは後続のチケット（lab-orders-and-nutrition-requests.md 13節）",
                });
        });
    }

    private static readonly string[] AddendumFields = ["addendumOfRecordId", "addendumOfVersionId", "addendumOfVersionNumber"];

    /// <summary>記録の行から、版15（#548）で足した追記の3列を除く（版14以前を名乗る行にその項目があると、知らない項目として拒まれる）。</summary>
    internal static void WithoutAddendumFields(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "records", "clinical_record.ndjson")))
            return;
        Rewrite(folder, "records/clinical_record.ndjson", rows =>
        {
            Assert.DoesNotContain(rows, r => r["addendumOfRecordId"] is not null); // 版14以前の形に直す場面に追記はない
            foreach (var row in rows)
                foreach (var field in AddendumFields)
                    row.Remove(field);
            return rows;
        });
    }

    /// <summary>
    /// 今の書き出しを、版12の形（保険と組合せ番号の対応のファイルと目録の行がない。#612 より前。tenant-export.md 19.4）に直す。
    /// 古い版を名乗りながら保険のファイルを持つ書き出しは拒まれるので、除いてから版を下げる。
    /// </summary>
    internal static void MakeVersion12(string folder)
    {
        MakeVersion13(folder);
        foreach (var path in InsuranceFiles)
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 12;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => InsuranceFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>今の書き出しを、版11の形（処方の取消のファイルと目録の行がなく、処方の下書き・版に訂正の項目がない。#540 より前。tenant-export.md 5.4 の版12）に直す。</summary>
    internal static void MakeVersion11(string folder)
    {
        MakeVersion12(folder);
        var cancellation = Path.Combine(folder, "orders", "prescription_cancellation.ndjson");
        if (File.Exists(cancellation)) File.Delete(cancellation);
        if (File.Exists(Path.Combine(folder, "orders", "prescription_draft.ndjson")))
        {
            // 版11以前には訂正（版2以降）がないので、訂正の下書き・版の行も除く（中身の行は残す。誰も指していない中身は取り込める）
            Rewrite(folder, "orders/prescription_draft.ndjson", rows =>
            {
                rows = rows.Where(r => (int)r["versionNumber"]! == 1).ToList();
                foreach (var row in rows)
                    foreach (var field in DraftCorrectionFields)
                        row.Remove(field);
                return rows;
            });
        }

        if (File.Exists(Path.Combine(folder, "orders", "prescription_version.ndjson")))
        {
            Rewrite(folder, "orders/prescription_version.ndjson", rows =>
            {
                rows = rows.Where(r => (int)r["versionNumber"]! == 1).ToList();
                foreach (var row in rows)
                    row.Remove("supersedesVersionNumber");
                return rows;
            });
        }

        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 11;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => (string?)f!["path"] == "orders/prescription_cancellation.ndjson").ToList())
                files.Remove(entry);
        });
    }

    /// <summary>
    /// 今の書き出しを、版10の形（診療支援層の care/ のファイルと目録の行がなく、care は範囲の外。#560 より前。tenant-export.md 17.6・17.9 の「今ある試験で期待が変わるもの」。設計の版8は、実装では版10。17.6）に直す。
    /// 古い版を名乗りながら care/ を持つ書き出しは拒まれるので、除いてから版を下げる。
    /// </summary>
    internal static void MakeVersion10(string folder)
    {
        MakeVersion11(folder);
        var care = Path.Combine(folder, "care");
        if (Directory.Exists(care)) Directory.Delete(care, recursive: true);
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 10;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => ((string?)f!["path"] ?? "").StartsWith("care/", StringComparison.Ordinal)).ToList())
                files.Remove(entry);
            var scope = m["scope"]!.AsObject();
            var included = scope["included"]!.AsArray();
            foreach (var x in included.Where(x => (string?)x == "care").ToList()) included.Remove(x);
            scope["excluded"]!.AsArray().Add(new JsonObject { ["area"] = "care", ["reason"] = "v1 の範囲外（診療支援層の継続管理の台帳・作業・連絡の記録。M5 の区切りで決める）" });
            if (m["producer"]?["migrations"] is JsonObject migrations) migrations.Remove("care");
        });
    }

    /// <summary>
    /// 今の書き出しを、版9の形（予診と測定の項目のファイルと目録の行がない。#531 より前）に直す（care も除く。<see cref="MakeVersion10"/>）。予診のない場面で使う
    /// （予診の遷移 preinterview_recorded が残ると、出どころの版がないので Records の取り込みが拒む）。
    /// </summary>
    internal static void MakeVersion9(string folder)
    {
        MakeVersion10(folder);
        foreach (var path in PreinterviewFiles.Where(p => File.Exists(Path.Combine(folder, p))))
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 9;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => PreinterviewFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>
    /// 今の書き出しを、版8の形（病名が範囲の外。#554 より前。tenant-export.md 16.9 の「今ある試験の元と期待」）に直す：病名の4つのファイルと目録の files の行を除き、
    /// scope.excluded に orders_disease を戻し、externalReferences を病名の3行にする。master_reference の病名の版は残す（版7から）。
    /// </summary>
    internal static void MakeVersion8(string folder)
    {
        MakeVersion9(folder);
        foreach (var path in DiseaseFiles.Where(p => File.Exists(Path.Combine(folder, p))))
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 8;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => DiseaseFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
            var excluded = m["scope"]!["excluded"]!.AsArray();
            if (!excluded.Any(e => (string?)e!["area"] == "orders_disease"))
                excluded.Add(new JsonObject { ["area"] = "orders_disease", ["reason"] = "病名（Orders の病名の表）。別のチケットで足す" });
            m["externalReferences"] = new JsonArray(
                new JsonObject { ["itemType"] = "billing_link.submission_disease_item", ["field"] = "diseaseId", ["target"] = "orders.disease" },
                new JsonObject { ["itemType"] = "billing_link.submission_disease_item", ["field"] = "diseaseVersionId", ["target"] = "orders.disease_version" },
                new JsonObject { ["itemType"] = "billing_link.manual_resolution", ["field"] = "diseaseVersions", ["target"] = "orders.disease_version" });
        });
    }

    /// <summary>
    /// 今の書き出しを、版7の形（病名がなく（<see cref="MakeVersion8"/>）、会計の結果の照会と会計済みのファイルと目録の行がない。#542 より前）に直す。
    /// 会計済みの受付がない場面で使う（会計済みの遷移が残ると、版7では遷移の一覧にないので拒まれる）。
    /// </summary>
    internal static void MakeVersion7(string folder)
    {
        MakeVersion8(folder);
        foreach (var path in SettlementFiles.Where(p => File.Exists(Path.Combine(folder, p))))
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 7;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => SettlementFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>
    /// 今の書き出しを、版6の形（処方とマスタの版の参照のファイル orders/ と、目録の版7の項目がない。#447 より前。tenant-export.md 15.6・15.9 の (i)）に直す。
    /// 古い版を名乗りながら orders/ を持つ書き出しは拒まれる（15.6）ので、除いてから版を下げる。externalReferences は版6の形（処方の版の行あり）に戻す。
    /// #447 の受入試験として qa が足した（実装の前は、除くものがなく版の数字だけが変わる）。
    /// </summary>
    internal static void MakeVersion6(string folder)
    {
        MakeVersion7(folder);
        var orders = Path.Combine(folder, "orders");
        if (Directory.Exists(orders)) Directory.Delete(orders, recursive: true);
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 6;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => ((string?)f!["path"] ?? "").StartsWith("orders/", StringComparison.Ordinal)).ToList())
                files.Remove(entry);
            var scope = m["scope"]!.AsObject();
            var included = scope["included"]!.AsArray();
            foreach (var x in included.Where(x => (string?)x == "orders").ToList()) included.Remove(x);
            var excluded = scope["excluded"]!.AsArray();
            foreach (var x in excluded.Where(x => (string?)x!["area"] == "orders_disease").ToList()) excluded.Remove(x);
            var notExported = scope["notExported"]!.AsArray();
            foreach (var x in notExported.Where(x => (string?)x == "order_masters").ToList()) notExported.Remove(x);
            if (m["producer"]?["migrations"] is JsonObject migrations) migrations.Remove("orders");
            m["externalReferences"] = new JsonArray(
                new JsonObject { ["itemType"] = "billing_link.submission_drug_item", ["field"] = "prescriptionId", ["target"] = "orders.prescription" },
                new JsonObject { ["itemType"] = "billing_link.submission_drug_item", ["field"] = "prescriptionVersionId", ["target"] = "orders.prescription_version" },
                new JsonObject { ["itemType"] = "billing_link.submission_disease_item", ["field"] = "diseaseId", ["target"] = "orders.disease" },
                new JsonObject { ["itemType"] = "billing_link.submission_disease_item", ["field"] = "diseaseVersionId", ["target"] = "orders.disease_version" },
                new JsonObject { ["itemType"] = "billing_link.manual_resolution", ["field"] = "prescriptionVersions", ["target"] = "orders.prescription_version" },
                new JsonObject { ["itemType"] = "billing_link.manual_resolution", ["field"] = "diseaseVersions", ["target"] = "orders.disease_version" });
        });
    }

    /// <summary>
    /// 今の書き出しを、版5の形（送った病名の明細のファイルと目録の行がない。#467 より前）に直す。病名を送っていない場面で使う
    /// （病名の明細があると、版5では送信の行の病名の件数と明細が合わなくなる）。
    /// </summary>
    internal static void MakeVersion5(string folder)
    {
        MakeVersion6(folder);
        foreach (var path in DiseaseItemFiles.Where(p => File.Exists(Path.Combine(folder, p))))
            File.Delete(Path.Combine(folder, path));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 5;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => DiseaseItemFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>
    /// 今の書き出しを、版4の形（自動の処理のファイルと目録の行、主体の種類の項目がない。#434 より前）に直す。職員の操作だけの場面で使う
    /// （自動の主体の行を版4に直すと、職員の列が null の行が残り、版4の規則で拒まれる）。版6のファイルも先に除く（<see cref="MakeVersion5"/>）。
    /// </summary>
    internal static void MakeVersion4(string folder)
    {
        MakeVersion5(folder);
        foreach (var path in AutomationFiles)
            File.Delete(Path.Combine(folder, path));
        foreach (var (file, field) in ActorKindFields.Where(f => File.Exists(Path.Combine(folder, f.File))))
        {
            Rewrite(folder, file, rows =>
            {
                foreach (var row in rows)
                    row.Remove(field);
                return rows;
            });
        }

        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 4;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => AutomationFiles.Contains((string?)f!["path"])).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>
    /// 今の書き出しを、版3の形（会計連携の台帳のファイルと目録の行がない。#433 より前）に直す。版1・版2の試験は、版3から作る
    /// （版4の会計連携のファイルを残したまま古い版を名乗ると、知らない項目の種類として先に拒まれ、確かめたいことに届かないため）。
    /// </summary>
    internal static void MakeVersion3(string folder)
    {
        MakeVersion4(folder);
        foreach (var path in BillingLinkExportCatalog.Keys.Keys)
            File.Delete(Path.Combine(folder, path));
        Directory.Delete(Path.Combine(folder, "billing_link"));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 3;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => ((string?)f!["path"])!.StartsWith("billing_link/", StringComparison.Ordinal)).ToList())
                files.Remove(entry);
        });
    }

    /// <summary>今の書き出しを、版2の形（受付の行に appointmentId がない。#368 より前）に直す。</summary>
    private static void MakeVersion2(string folder)
    {
        MakeVersion3(folder);
        Rewrite(folder, EncounterFile, rows =>
        {
            foreach (var row in rows)
                row.Remove("appointmentId");
            return rows;
        });
        RewriteManifest(folder, m => m["formatVersion"] = 2);
    }

    /// <summary>今の書き出しを、版1の形（予約の2つのファイルと目録の行がなく、受付の行に appointmentId がない）に直す。</summary>
    private static void MakeVersion1(string folder, bool keepAppointmentFiles)
    {
        MakeVersion2(folder);
        if (!keepAppointmentFiles)
        {
            foreach (var file in AppointmentFiles)
                File.Delete(Path.Combine(folder, file));
        }

        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = 1;
            if (!keepAppointmentFiles)
            {
                var files = m["files"]!.AsArray();
                foreach (var entry in files.Where(f => AppointmentFiles.Contains((string?)f!["path"])).ToList())
                    files.Remove(entry);
            }
        });
    }

    [Fact]
    [Trait("Req", "#274-5.4")]
    public async Task A_version_1_export_without_appointment_files_is_still_imported_with_no_appointments()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);
        Assert.Equal(41, (int?)ManifestOf(folder)["formatVersion"]); // #1629（検査の依頼番号）で版41、#1635（診療科の版番号と変更の記録）で版40、#84 の実装C（職員を登録した人）で版39、#84 の実装B（申請と決定、承認）で版38、#550 の D（記録の版の印刷）で版37、#84（利用状態と変更の履歴）で版36、#550 の C（文書の印刷・交付・渡し方・設定）で版35、#550（文書と様式）で版34、#561（次回の目安による抽出の列）で版33、#557（台帳の登録の確かめと主担当の履歴）で版32、#609（患者の背景）で版31、#562（検査漏れの列）で版30、#535（O欄への引用）で版29、#547（記録のひな形）で版28、#541（処方箋の発行・交付・始末・出さないの記録）で版27、#949（検査結果への対応）で版26、#543（会計連携の検査・栄養指導の明細）で版25、#546（問診）で版24、#911（処方の行の投与総量）で版23、#538（栄養指導の記録）で版22、#545（手での戻しと受付の設定）で版21、#910（医療機関の届け出た情報）で版20、#539（次回の目安）で版19、#534（検査結果の訂正・確認）で版18、#470（病名の取消）で版17、#733（検査の指示・セット・結果）で版16、#548（記録の追記）で版15、#530（受付の保険の選択と資格確認）で版14、#612（保険）で版13。 // #434 で版5、#467 で版6、#447 で版7、#542 で版8、#554 で版9、#531 で版10、#560 で版11、#540 で版12に上げた
        var old = Clone(folder);
        MakeVersion1(old, keepAppointmentFiles: false);
        var target = await NewTargetAsync();

        var (exit, _) = await ImportAsync(target, old);

        Assert.Equal(0, exit);
        Assert.True(await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id)) > 0);
        foreach (var table in new[] { "reception.appointment", "reception.appointment_event", "reception.appointment_state" })
            Assert.Equal(0, await CountAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#554-5")]
    [Trait("Hazard", "HZ-305")]
    public async Task A_version_8_export_without_disease_files_is_imported_with_no_diseases_and_reports_diseases_not_in_export()
    {
        // 版8（#542 の会計済みまで。病名が範囲の外）の書き出しは、病名0件として取り込み、「病名は書き出しにない」をいつも知らせる（tenant-export.md 16.6）。
        // 版8を名乗りながら病名のファイルを持つ書き出しは、知らない項目の種類として拒む。
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);
        var old = Clone(folder);
        MakeVersion8(old);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit == 0, output);
        Assert.Contains("orders.disease_not_in_export", output, StringComparison.Ordinal);
        Assert.DoesNotContain("orders.not_in_export", output, StringComparison.Ordinal); // 版7以上は処方を持つ（版6以下の知らせではない）
        Assert.True(await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id)) > 0);

        var lying = Clone(folder);
        MakeVersion9(lying); // 後の版（予診・care）のファイルを除き、病名のファイルだけで拒まれるようにする
        RewriteManifest(lying, m => m["formatVersion"] = 8);
        var refused = await NewTargetAsync();
        var (refusedExit, _) = await ImportAsync(refused, lying);
        Assert.NotEqual(0, refusedExit);
        Assert.Equal(0, await CountAsync(refused.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "PI-17")]
    [Trait("Hazard", "HZ-135")]
    public async Task PI17_a_version_9_export_without_preinterview_files_is_imported_and_one_claiming_version_9_with_them_is_refused()
    {
        // 版9（#554 の病名まで。予診がない）の書き出しは、予診・測定の項目0件として取り込む。版9を名乗りながら予診のファイルを持つ書き出しは、
        // 知らない項目の種類として拒み、何も書かない（preinterview.md 14節、tenant-export.md 18節）。
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);
        var old = Clone(folder);
        MakeVersion9(old);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.True(exit == 0, output);
        Assert.True(await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id)) > 0);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM records.preinterview WHERE tenant_id = @t", ("t", s.Tenant.Id)));

        var lying = Clone(folder);
        MakeVersion10(lying); // 後の版（#560 の care）のファイルを除き、予診のファイルだけで拒まれるようにする
        RewriteManifest(lying, m => m["formatVersion"] = 9);
        var refused = await NewTargetAsync();
        var (refusedExit, _) = await ImportAsync(refused, lying);
        Assert.NotEqual(0, refusedExit);
        Assert.Equal(0, await CountAsync(refused.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#274-5.4")]
    public async Task A_version_1_export_that_lists_appointment_files_is_refused_and_imports_nothing()
    {
        // 版1には予約の項目の種類がない。版1を名乗りながら予約のファイルを持つ書き出しは、知らない種類として拒む。
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(s.Tenant);
        var old = Clone(folder);
        MakeVersion1(old, keepAppointmentFiles: true);
        var target = await NewTargetAsync();

        var (exit, _) = await ImportAsync(target, old);

        Assert.NotEqual(0, exit);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#274-5.4")]
    public async Task A_version_2_export_without_the_encounters_appointmentId_is_still_imported_with_null_links()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var old = Clone(await ExportOkAsync(s.Tenant));
        MakeVersion2(old);
        var target = await NewTargetAsync();

        var (exit, _) = await ImportAsync(target, old);

        Assert.Equal(0, exit);
        Assert.True(await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id)) > 0);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t AND appointment_id IS NOT NULL", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "#274-5.4")]
    public async Task A_version_2_export_whose_encounters_carry_appointmentId_is_refused_and_imports_nothing()
    {
        // 版2の受付には appointmentId がない。版2を名乗りながら受付の行に appointmentId を持つ書き出しは、知らない項目として拒む。
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var old = Clone(await ExportOkAsync(s.Tenant));
        MakeVersion3(old);
        RewriteManifest(old, m => m["formatVersion"] = 2);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, old);

        Assert.NotEqual(0, exit);
        Assert.Contains("field.unknown", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }
}
