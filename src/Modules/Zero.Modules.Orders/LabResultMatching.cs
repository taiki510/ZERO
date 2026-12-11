using Zero.Kernel.Identifiers;
using Zero.LabResultFiles;
using Zero.Modules.Patients;

namespace Zero.Modules.Orders;

/// <summary>
/// 検査結果の値（届いた文字と、数として読めた値。docs/specs/lab-results-import.md 5.3）。文字から数への変換は部品（Zero.LabResultFiles）の1か所だけで行い、
/// ここでは受け渡すだけ（数を読み違えて桁がずれる誤りを、変換の場所を1つに限って防ぐ）。
/// </summary>
internal readonly record struct LabResultValue(string Text, decimal? Numeric);

/// <summary>検査結果の単位（届いたとおり。空は「単位なし」。換算しない。REQ-603 の4）。</summary>
internal readonly record struct LabResultUnit(string Text);

/// <summary>
/// 照合の規則（6.2 の自動の照合と、6.3 の6 の違いの判定・7.4 の違いの印）。自動・手・並べの3か所がこの1か所を使う（画面の印とサーバーの判定を同じ規則にする）。
/// </summary>
internal static class LabResultMatching
{
    /// <summary>性別の対応（6.2）：M↔male、F↔female の2組だけを同じとする。U・unknown・other を「何にでも合う」と読まない。</summary>
    public static bool SameSex(string fileSex, Sex patientSex) =>
        (fileSex == "M" && patientSex == Sex.Male) || (fileSex == "F" && patientSex == Sex.Female);

    /// <summary>自動の照合の結果（結び付けるなら指示・患者、照合できなければ理由）。</summary>
    public sealed record AutoOutcome(string? Reason, LabOrderMatchFacts? Order, PatientMatchIdentity? Patient);

    /// <summary>
    /// 自動の照合（6.2 の表を上から順に確かめ、最初に当たった理由）。1〜7が「指示の識別子と患者番号の両方が合う」、8〜11は追加の照らし。
    /// </summary>
    public static AutoOutcome Auto(LabResultFileReport report, IReadOnlyDictionary<Guid, LabOrderMatchFacts> orders,
        IReadOnlyDictionary<PatientNumber, PatientMatchIdentity> patients)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.OrderRef.Length == 0)
        {
            return new("no-order-ref", null, null);
        }

        if (!LabOrderId.TryParse(report.OrderRef, out var orderId))
        {
            return new("order-ref-invalid", null, null);
        }

        if (report.PatientNumber.Length == 0)
        {
            return new("patient-number-missing", null, null);
        }

        if (!PatientNumber.TryParse(report.PatientNumber, out var number))
        {
            return new("patient-number-invalid", null, null);
        }

        if (!orders.TryGetValue(orderId.Value, out var order))
        {
            return new("order-not-found", null, null);
        }

        if (!patients.TryGetValue(number, out var patient))
        {
            return new("patient-not-found", null, null);
        }

        if (patient.PatientId.Value != order.PatientId)
        {
            return new("patient-order-mismatch", null, null);
        }

        if (!order.Finalized)
        {
            return new("order-not-finalized", null, null);
        }

        if (order.Cancelled || order.CurrentAuthor is null)
        {
            return new("order-cancelled", null, null);
        }

        if (report.BirthDate != patient.BirthDate || !SameSex(report.Sex, patient.Sex))
        {
            return new("demographics-mismatch", null, null);
        }

        if (report.CollectedOn < order.ServiceDate)
        {
            return new("collected-before-order", null, null);
        }

        return new(null, order, patient);
    }

    /// <summary>手の結び付け・並べで比べる欄（7.4 の欄ごとの違いの印。監査に入れる欄の名前と同じ）。</summary>
    public sealed record IdentityDifferences(bool PatientNumber, bool OrderRef, bool BirthDate, bool Sex, bool Kana)
    {
        public bool Any => PatientNumber || OrderRef || BirthDate || Sex || Kana;

        public IReadOnlyList<string> Fields =>
            new (bool, string)[] { (PatientNumber, "patientNumber"), (OrderRef, "orderRef"), (BirthDate, "birthDate"), (Sex, "sex"), (Kana, "kana") }
                .Where(x => x.Item1).Select(x => x.Item2).ToList();
    }

    /// <summary>
    /// 違いの判定（6.3 の6）。ファイルの患者番号・指示の識別子が空のときは、その欄は比べない。書式の誤りで比べられないものは「違う」。
    /// 患者番号は正規の表記の文字で比べ、指示の識別子は ID として比べる（大文字・小文字の違いだけの GUID は同じ指示）。カナは読みの鍵で比べ、鍵が作れなければ違う。
    /// </summary>
    public static IdentityDifferences Differences(string? fileOrderRef, string? filePatientNumber, string fileKana, DateOnly fileBirthDate, string fileSex,
        PatientMatchIdentity patient, LabOrderId? chosenOrder)
    {
        ArgumentNullException.ThrowIfNull(patient);
        var numberDiffers = !string.IsNullOrEmpty(filePatientNumber)
            && !string.Equals(filePatientNumber, patient.PatientNumber.ToString(), StringComparison.Ordinal);
        var orderDiffers = !string.IsNullOrEmpty(fileOrderRef)
            && (chosenOrder is null || !LabOrderId.TryParse(fileOrderRef, out var fileOrder) || fileOrder != chosenOrder.Value);
        var kanaDiffers = !(PatientReading.TryCreateKey(fileKana, out var fileKey) && patient.Reading is { } patientKey && PatientReading.SameReading(fileKey, patientKey));
        return new IdentityDifferences(numberDiffers, orderDiffers, fileBirthDate != patient.BirthDate, !SameSex(fileSex, patient.Sex), kanaDiffers);
    }

    /// <summary>報告の行から <see cref="Differences(string?, string?, string, DateOnly, string, PatientMatchIdentity, LabOrderId?)"/>。</summary>
    public static IdentityDifferences Differences(LabReportRow report, PatientMatchIdentity patient, LabOrderId? chosenOrder)
    {
        ArgumentNullException.ThrowIfNull(report);
        return Differences(report.OrderRefText, report.PatientNumberText, report.SubjectNameKana, report.SubjectBirthDate, report.SubjectSex, patient, chosenOrder);
    }
}
