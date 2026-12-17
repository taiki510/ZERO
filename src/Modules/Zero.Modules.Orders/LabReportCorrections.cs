using Zero.LabResultFiles;

namespace Zero.Modules.Orders;

/// <summary>
/// 検査会社の訂正の受け方の規則（docs/specs/lab-results-review.md 6.4 の3、ADR-0050 の決定2）と、基準範囲との比べ（6.2 の LabReferenceComparison）。
/// どちらも Orders の中のこの1か所で決める。
/// </summary>
internal static class LabReportCorrections
{
    /// <summary>訂正を拒む理由（応答の符号・行・欄と、拒んだ訂正の子の行の reason）。</summary>
    public readonly record struct CorrectionViolation(string Code, string Reason, int Line, string Field);

    /// <summary>
    /// 訂正を受けられなければ、その理由（6.4 の3）。識別の欄（指示の識別子・患者番号・氏名・カナ・生年月日・性別・採取日）が届いた文字のまま同じでない
    /// → report-identity-changed。保存した項目が訂正にない → report-item-missing。報告日が今の改訂より前 → report-date-regressed。この順に見る。
    /// </summary>
    public static CorrectionViolation? Violation(LabResultFileReport report, ExistingReportState state)
    {
        var saved = state.Report;
        if (IdentityField(report, saved) is { } field)
        {
            return new CorrectionViolation("report-identity-changed", "identity-changed", report.FirstLine, field);
        }

        var codes = report.Items.Select(i => i.ItemCode).ToHashSet(StringComparer.Ordinal);
        if (state.CurrentValues.Keys.Any(code => !codes.Contains(code)))
        {
            return new CorrectionViolation("report-item-missing", "item-missing", report.FirstLine, "itemCode");
        }

        if (report.ReportedOn < state.CurrentReportedOn)
        {
            return new CorrectionViolation("report-date-regressed", "date-regressed", report.FirstLine, "reportedOn");
        }

        return null;
    }

    /// <summary>識別の欄のうち最初に違ったものの名前（値は返さない）。保存した報告は空の欄を null で持つ。</summary>
    private static string? IdentityField(LabResultFileReport report, LabReportRow saved)
    {
        if (!string.Equals(report.OrderRef.Length == 0 ? null : report.OrderRef, saved.OrderRefText, StringComparison.Ordinal))
        {
            return "orderRef";
        }

        if (!string.Equals(report.PatientNumber.Length == 0 ? null : report.PatientNumber, saved.PatientNumberText, StringComparison.Ordinal))
        {
            return "patientNumber";
        }

        if (!string.Equals(report.SubjectName, saved.SubjectName, StringComparison.Ordinal))
        {
            return "subjectName";
        }

        if (!string.Equals(report.SubjectNameKana, saved.SubjectNameKana, StringComparison.Ordinal))
        {
            return "subjectNameKana";
        }

        if (report.BirthDate != saved.SubjectBirthDate)
        {
            return "birthDate";
        }

        if (!string.Equals(report.Sex, saved.SubjectSex, StringComparison.Ordinal))
        {
            return "sex";
        }

        return report.CollectedOn != saved.CollectedOn ? "collectedOn" : null;
    }

    /// <summary>値の欄（取り込みメモ 4.3 の12〜19：項目の名前・値の種類・値・単位・基準範囲の下限・上限・文字・検査会社の印）が同じか（5.1）。</summary>
    public static bool SameValue(LabResultCurrentValue current, NewLabResult next) =>
        string.Equals(current.ItemName, next.ItemName, StringComparison.Ordinal)
        && string.Equals(current.ValueKind, next.ValueKind, StringComparison.Ordinal)
        && string.Equals(current.Value.Text, next.Value.Text, StringComparison.Ordinal)
        && current.Value.Numeric == next.Value.Numeric
        && string.Equals(current.Unit.Text, next.Unit.Text, StringComparison.Ordinal)
        && current.ReferenceLow == next.ReferenceLow
        && current.ReferenceHigh == next.ReferenceHigh
        && string.Equals(current.ReferenceText, next.ReferenceText, StringComparison.Ordinal)
        && string.Equals(current.LabFlag, next.LabFlag, StringComparison.Ordinal);

    /// <summary>
    /// 基準範囲との比べ（6.2）。その値に付いて届いた検査会社の基準範囲だけと、数どうしの正確な比べで比べる。境界の値は within。
    /// 下限も上限もない、または値が文字なら not-compared。検査会社の印・目標値とは比べない。
    /// </summary>
    public static string ReferenceComparison(string valueKind, decimal? value, decimal? low, decimal? high)
    {
        if (valueKind != "numeric" || value is not { } v || (low is null && high is null))
        {
            return "not-compared";
        }

        if (low is { } l && v < l)
        {
            return "below";
        }

        return high is { } h && v > h ? "above" : "within";
    }
}
