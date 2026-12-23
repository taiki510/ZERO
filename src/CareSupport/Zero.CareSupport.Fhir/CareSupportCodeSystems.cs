using System.Text.Json;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using Zero.CareSupport.Core;

namespace Zero.CareSupport.Fhir;

/// <summary>
/// 作業の種類のコードと、作業の識別子の名前空間（docs/specs/care-followup.md 7.3節。#273 の範囲7）。FHIR の Coding との対応はこの1か所にだけ書く。
/// URL の値は Kernel の正規URL（<see cref="Zero.Kernel.Fhir.ZeroFhirCanonical"/>。#307、docs/specs/fhir-interchange.md 4.2）から組み立てる（値〈パスの形〉は変えていない）。
/// 受け取り側の確かめ：Coding から作業の種類に変える <see cref="TryParseTaskKind"/> は、既知の (system, code) の組だけを受け付ける
/// （束縛が example で検証器が守らないため。E2 の 2.3節）。書き戻し（拡張）や取り込みを作るチケットは、この関数を必ず通す。
/// </summary>
public static class CareSupportCodeSystems
{
    /// <summary>作業の種類のコード体系。</summary>
    public const string TaskKindSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.CodeSystemBase + "care-task-kind";

    /// <summary>受診中断の追跡のコード。</summary>
    public const string MissedVisitFollowUpCode = "missed-visit-follow-up";

    /// <summary>検査の結果がない指示の追跡のコード（docs/specs/missed-lab-follow-up.md 7.3）。</summary>
    public const string MissedLabFollowUpCode = "missed-lab-follow-up";

    /// <summary>
    /// 作業の識別子の名前空間（値は作業の uuid）。<c>/sid/</c> にそろえるのは、値が変わり読みの口の利用者に影響するので、
    /// 正規URLを決め直すとき（#77 の後）に一緒に行う（fhir-interchange.md 4.2 の表）。
    /// </summary>
    public const string TaskIdentifierSystem = Zero.Kernel.Fhir.ZeroFhirCanonical.NamingSystemBase + "care-task";

    private static readonly JsonSerializerOptions StrictFhir = new JsonSerializerOptions().ForFhir(ModelInfo.ModelInspector);

    /// <summary>作業の種類の Coding。</summary>
    public static Coding ToCoding(CareTaskKind kind) => kind switch
    {
        CareTaskKind.MissedVisitFollowUp => new Coding(TaskKindSystem, MissedVisitFollowUpCode),
        CareTaskKind.MissedLabFollowUp => new Coding(TaskKindSystem, MissedLabFollowUpCode),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>既知の (system, code) の組だけを作業の種類に変える。知らない組は false。</summary>
    public static bool TryParseTaskKind(string? system, string? code, out CareTaskKind kind)
    {
        kind = default;
        if (!string.Equals(system, TaskKindSystem, StringComparison.Ordinal))
        {
            return false;
        }

        switch (code)
        {
            case MissedVisitFollowUpCode:
                kind = CareTaskKind.MissedVisitFollowUp;
                return true;
            case MissedLabFollowUpCode:
                kind = CareTaskKind.MissedLabFollowUp;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// 作業を FHIR R4 の Task（status・intent=order・code・for＝患者の識別子・owner＝職員の表示・identifier）の JSON にする（8.1節の GET /tasks/{id}/fhir）。
    /// 書いた JSON は、厳しい読み方で読み直せる形にする（読み直しの試験で確かめる）。
    /// </summary>
    public static string ToFhirTaskJson(Guid taskId, CareTaskKind kind, CareTaskStatus status, SourcePatientKey patient, string? ownerDisplay, DateTimeOffset createdAt)
    {
        var task = new Hl7.Fhir.Model.Task
        {
            Id = taskId.ToString(),
            Identifier = [new Identifier(TaskIdentifierSystem, taskId.ToString())],
            Status = status switch
            {
                CareTaskStatus.Open => Hl7.Fhir.Model.Task.TaskStatus.Ready,
                CareTaskStatus.Done => Hl7.Fhir.Model.Task.TaskStatus.Completed,
                CareTaskStatus.Cancelled => Hl7.Fhir.Model.Task.TaskStatus.Cancelled,
                _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
            },
            Intent = Hl7.Fhir.Model.Task.TaskIntent.Order,
            Code = new CodeableConcept { Coding = [ToCoding(kind)] },
            For = new ResourceReference { Identifier = new Identifier(patient.System, patient.Value) },
            AuthoredOnElement = new FhirDateTime(createdAt),
        };
        if (ownerDisplay is not null)
        {
            task.Owner = new ResourceReference { Display = ownerDisplay };
        }

        return JsonSerializer.Serialize(task, StrictFhir);
    }

    /// <summary>Task の JSON を厳しい読み方で読み直し、作業の種類を取り出す。知らないコードなら false（読み直しの試験と、将来の取り込みの口で使う）。</summary>
    public static bool TryReadTaskKind(string taskJson, out CareTaskKind kind)
    {
        kind = default;
        Hl7.Fhir.Model.Task? task;
        try
        {
            task = JsonSerializer.Deserialize<Hl7.Fhir.Model.Task>(taskJson, StrictFhir);
        }
        catch (Exception ex) when (ex is DeserializationFailedException or JsonException or FormatException)
        {
            return false;
        }

        var coding = task?.Code?.Coding.SingleOrDefault();
        return coding is not null && TryParseTaskKind(coding.System, coding.Code, out kind);
    }
}
