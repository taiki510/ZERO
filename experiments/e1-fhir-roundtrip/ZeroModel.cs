namespace Zero.Experiments.E1;

// ZERO の業務データの型を、実験のために写したもの（#248）。製品の型（src/Modules/Zero.Modules.Patients）は internal なので
// 参照せず、表の列（docs/specs/patients.md 4節）をそのまま写した。製品の型が変わったら、ここも合わせて実験をやり直す。

/// <summary>性別（patients.demographics_version.sex）。</summary>
internal enum ZeroSex
{
    Male,
    Female,
    Other,
    Unknown,
}

/// <summary>版の種類（patients.demographics_version.change_kind）。</summary>
internal enum ChangeKind
{
    Registration,
    ContactUpdate,
    IdentityCorrection,
}

/// <summary>基本情報の1つの版（patients.demographics_version。4.3節）。読みの鍵（name_kana_key）はカナから作るので持たない。</summary>
internal sealed record DemographicsVersion(
    Guid Id,
    int Version,
    ChangeKind ChangeKind,
    string Name,
    string NameKana,
    DateOnly BirthDate,
    ZeroSex Sex,
    string? PostalCode,
    string? Address,
    string? Phone,
    string? Reason,
    DateTimeOffset RecordedAt,
    Guid RecordedBy);

/// <summary>同一人物の疑いの印（patients.identity_link。4.6節）と、外した記録（4.7節）。</summary>
internal sealed record IdentityLink(
    Guid Id,
    Guid PatientLow,
    Guid PatientHigh,
    int Generation,
    string Reason,
    DateTimeOffset CreatedAt,
    Guid CreatedBy,
    LinkRemoval? Removal);

internal sealed record LinkRemoval(string Reason, DateTimeOffset RemovedAt, Guid RemovedBy);

/// <summary>訂正の後の確かめ終わり（patients.correction_review_acknowledgement。4.5節）。</summary>
internal sealed record ReviewAcknowledgement(Guid Id, int Version, DateTimeOffset AcknowledgedAt, Guid AcknowledgedBy);

/// <summary>患者（patients.patient。4.1節）と、その患者に属する行。</summary>
internal sealed record ZeroPatient(
    Guid Id,
    long PatientNumber,
    Guid RegistrationRequestId,
    string DuplicateCheck,
    DateTimeOffset RegisteredAt,
    Guid RegisteredBy,
    IReadOnlyList<DemographicsVersion> Versions,
    IReadOnlyList<Guid> DismissedCandidates,
    IReadOnlyList<ReviewAcknowledgement> Acknowledgements,
    IReadOnlyList<IdentityLink> IdentityLinks)
{
    public DemographicsVersion Current => Versions[^1];
}

/// <summary>
/// 短い記録（M2.5 の流れの段階3）の【仮の型】。まだ製品にないので、ROADMAP.md の「M2.5 の中身」の段階3の説明から作った。
/// SOAP の4欄の自由記述、下書き→確定、確定時点の患者の版（ADR-0022）、受付。製品の型ができたら、合わせてやり直す。
/// </summary>
internal sealed record ZeroShortRecord(
    Guid Id,
    int RecordVersion,
    Guid PatientId,
    int PatientDemographicsVersion,
    Guid ReceptionId,
    bool Confirmed,
    string Subjective,
    string Objective,
    string Assessment,
    string Plan,
    Guid AuthorStaffId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ConfirmedAt,
    Guid? ConfirmedBy);
