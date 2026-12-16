using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Patients.Background;

namespace Zero.Modules.Patients;

/// <summary>アレルギーの記録の識別子（二重送信の判定に使う）。空の GUID は作れない。</summary>
public readonly record struct BackgroundRequestId
{
    public BackgroundRequestId(Guid value)
    {
        GuidIdentifier.RequireNotEmpty(value, nameof(BackgroundRequestId));
        Value = value;
    }

    public Guid Value { get; }

    public override string ToString() => Value.ToString("D");
}

/// <summary>アレルギーの分類（患者の背景 patient-background.md 4節。薬・食物・その他）。</summary>
public enum AllergyCategory
{
    Drug,
    Food,
    Other,
}

/// <summary>記録するアレルギー。原因（必須）と症状（任意）は API と同じ検査を通る。</summary>
public sealed record NewAllergy
{
    public required AllergyCategory Category { get; init; }

    public required string Cause { get; init; }

    public string? Symptom { get; init; }

    /// <summary>原因・症状を出さない。</summary>
    public override string ToString() => $"NewAllergy({Category})";
}

/// <summary>アレルギーを作成した結果の種類。</summary>
public enum PatientAllergyCreateKind
{
    /// <summary>新しく記録した。</summary>
    Created,

    /// <summary>同じ識別子・同じ職員・同じ中身の記録がすでにある（二重送信）。</summary>
    AlreadyCreated,

    /// <summary>入力に誤りがある。</summary>
    Invalid,

    /// <summary>同じ識別子が別の中身（または別の職員・患者・分類）で使われている。</summary>
    RequestIdReused,

    /// <summary>患者がいない（その医療機関に）。</summary>
    PatientNotFound,

    /// <summary>同じ分類への同時の書き込みで、数回やり直しても書けなかった。</summary>
    Busy,
}

/// <summary>アレルギーを作成した結果。原因・症状は持たない（ID・版の番号・種類・誤りの文だけ）。</summary>
public sealed record PatientAllergyCreateResult
{
    private PatientAllergyCreateResult(PatientAllergyCreateKind kind) => Kind = kind;

    public PatientAllergyCreateKind Kind { get; }

    public Guid? EntryId { get; private init; }

    public Guid? VersionId { get; private init; }

    public int? Version { get; private init; }

    public IReadOnlyDictionary<string, string[]>? Errors { get; private init; }

    internal static PatientAllergyCreateResult Of(BackgroundEntryVersionRow v, bool already) => new(already ? PatientAllergyCreateKind.AlreadyCreated : PatientAllergyCreateKind.Created)
    {
        EntryId = v.EntryId,
        VersionId = v.Id,
        Version = v.Version,
    };

    internal static PatientAllergyCreateResult Of(PatientAllergyCreateKind kind) => new(kind);

    internal static PatientAllergyCreateResult WithErrors(IReadOnlyDictionary<string, string[]> errors) => new(PatientAllergyCreateKind.Invalid) { Errors = errors };

    public override string ToString() => $"PatientAllergyCreateResult({Kind})";
}

/// <summary>
/// アレルギーの件を作る公開の口（docs/specs/synthetic-patients.md 8節。架空患者データの生成器 #91 が使う）。処理は patient-background.md 6.1節の件の作成と同じ確かめ・監査
/// （<c>patient.background_entry_created</c>）。<c>allergy.record</c>・<c>allergy.record.food</c> を確かめない（呼ぶ側が確かめる）。
/// 読みの口は作らない（12節の「職種を照らさずにアレルギーを返す公開メソッドを作らない」）。呼んでよいアセンブリは Patients と Zero.SyntheticData だけ
/// （構造の試験が確かめる）。口が自分でトランザクションを始めて終える（呼んだ時点で開いていれば <see cref="InvalidOperationException"/>）。
/// </summary>
public interface IPatientAllergyRecorder
{
    Task<PatientAllergyCreateResult> CreateAsync(PatientId patient, BackgroundRequestId requestId, NewAllergy input, CancellationToken ct);
}

internal sealed class PatientAllergyRecorder(PatientsDbContext db, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user) : IPatientAllergyRecorder
{
    private const int MaxAttempts = 3;

    public async Task<PatientAllergyCreateResult> CreateAsync(PatientId patient, BackgroundRequestId requestId, NewAllergy input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (unitOfWork.IsActive)
        {
            throw new InvalidOperationException("アレルギーの記録の口は、トランザクションが開いている間は呼べません（口が自分で始めて終えます）。");
        }

        var staff = user.StaffId ?? throw new InvalidOperationException("職員でない利用者がアレルギーの操作を呼びました。");
        var section = input.Category switch
        {
            AllergyCategory.Drug => BackgroundSection.AllergyDrug,
            AllergyCategory.Food => BackgroundSection.AllergyFood,
            _ => BackgroundSection.AllergyOther,
        };
        var map = new Dictionary<string, string>(StringComparer.Ordinal) { ["cause"] = input.Cause ?? string.Empty };
        if (input.Symptom is not null)
        {
            map["symptom"] = input.Symptom;
        }

        var body = PatientBody.Read(JsonSerializer.SerializeToElement(map), "cause", "symptom");
        var content = BackgroundInput.Content(body, section);
        if (content is null || body.Errors.Count > 0)
        {
            return PatientAllergyCreateResult.WithErrors(body.Errors);
        }

        try
        {
            for (var attempt = 0; attempt < MaxAttempts; attempt++)
            {
                await unitOfWork.BeginAsync(ct);
                if (!await db.Patients.AsNoTracking().AnyAsync(p => p.Id == patient, ct))
                {
                    return PatientAllergyCreateResult.Of(PatientAllergyCreateKind.PatientNotFound);
                }

                var outcome = await BackgroundEndpoints.CreateCoreAsync(db, unitOfWork, recorder, patient, section, requestId.Value, content, staff, ct);
                switch (outcome.Kind)
                {
                    case BackgroundCreateKind.Created:
                        await unitOfWork.CommitAsync(ct);
                        return PatientAllergyCreateResult.Of(outcome.Version!, already: false);
                    case BackgroundCreateKind.Same:
                        return PatientAllergyCreateResult.Of(outcome.Version!, already: true);
                    case BackgroundCreateKind.Reused:
                        return PatientAllergyCreateResult.Of(PatientAllergyCreateKind.RequestIdReused);
                    default:
                        // 台帳の違反：取り消し済み。内容の行を作り直してやり直す。
                        content = BackgroundInput.Content(PatientBody.Read(JsonSerializer.SerializeToElement(map), "cause", "symptom"), section)!;
                        break;
                }
            }

            return PatientAllergyCreateResult.Of(PatientAllergyCreateKind.Busy);
        }
        finally
        {
            if (unitOfWork.IsActive)
            {
                await unitOfWork.RollbackAsync(CancellationToken.None);
            }
        }
    }
}
