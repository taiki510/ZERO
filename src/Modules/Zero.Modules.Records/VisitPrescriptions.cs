using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>処方の確定した版への参照（Orders の orders.prescription_version の ID。record-history.md 7.5）。Records は中身を知らずに受け渡す。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<PrescriptionVersionRef>))]
public readonly record struct PrescriptionVersionRef : IGuidIdentifier<PrescriptionVersionRef>
{
    public PrescriptionVersionRef(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(PrescriptionVersionRef));

    public Guid Value { get; }

    public static PrescriptionVersionRef From(Guid value) => new(value);

    public static bool TryParse(string? text, out PrescriptionVersionRef result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>訂正の途中の下書き（書き手と、確定するとなる版の番号だけ。中身は持たない）。</summary>
public sealed record VisitPrescriptionCorrection(StaffId Author, int VersionNumber);

/// <summary>受付1件の処方の状態（中身は持たない）。</summary>
/// <param name="CurrentVersions">今の確定版（取消を除く）。処方を最初に確定した順（HZ-136）。</param>
/// <param name="CancelledCount">取消した処方の件数。</param>
/// <param name="DraftAuthors">まだ一度も確定していない処方の下書きの書き手（下書きを作った順）。</param>
/// <param name="CorrectionsInProgress">
/// 今の版に対する訂正の下書き（番号が今の版より大きいものだけ）。今の版より前の照会で読むので、間に訂正が確定しても、古い版が訂正中の印なしで出ない（7.5）。
/// </param>
public sealed record VisitPrescriptionState(
    EncounterId Encounter, IReadOnlyList<PrescriptionVersionRef> CurrentVersions, int CancelledCount, IReadOnlyList<StaffId> DraftAuthors,
    IReadOnlyDictionary<PrescriptionVersionRef, VisitPrescriptionCorrection> CorrectionsInProgress);

/// <summary>確定した版1件の中身。<paramref name="Row"/> は画面にそのまま返す行で、集める側は中身を読まない（過去の記録の画面の処方の行と同じ変換で作る）。</summary>
public sealed record VisitPrescriptionItem(PatientId Patient, EncounterId Encounter, PrescriptionVersionRef Version, IReadOnlyDictionary<string, object?> Row);

/// <summary>
/// 前の受診の処方を、受付の集まりで読む公開の口（#1364、docs/specs/record-history.md 7.5）。Records が決め、Orders が実装する。読むだけ。
/// 口の側でも、呼んだ職員が処方を読めるかを確かめ、読めなければ空を返す（読みの権限を広げない）。作業の単位のトランザクションの中で呼ぶ。
/// </summary>
public interface IVisitPrescriptions
{
    /// <summary>呼んだ職員が処方を読めるか（order.confirm.view）。</summary>
    Task<bool> CanReadAsync(CancellationToken cancellationToken);

    /// <summary>その患者の、受付の集まりの処方の状態。中身は読まない。処方のない受付・別の患者の受付は含めない。</summary>
    Task<IReadOnlyList<VisitPrescriptionState>> StatesAsync(PatientId patient, IReadOnlyCollection<EncounterId> encounters, CancellationToken cancellationToken);

    /// <summary>その患者の、指した版の中身。別の患者の版は含めない。</summary>
    Task<IReadOnlyList<VisitPrescriptionItem>> ContentsAsync(PatientId patient, IReadOnlyCollection<PrescriptionVersionRef> versions, CancellationToken cancellationToken);
}
