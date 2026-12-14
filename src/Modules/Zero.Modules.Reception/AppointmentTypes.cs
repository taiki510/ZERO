using System.Text.Json.Serialization;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Reception;

/// <summary>予約ID（reception.appointment の行。docs/specs/appointments.md 4.2節）。素の Guid で受け渡さない。空の GUID は拒む。</summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<AppointmentId>))]
public readonly record struct AppointmentId : IGuidIdentifier<AppointmentId>
{
    public AppointmentId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(AppointmentId));

    public Guid Value { get; }

    public static AppointmentId From(Guid value) => new(value);

    public static AppointmentId New() => new(Guid.NewGuid());

    /// <summary>パスなどの文字列から変える。空の GUID・GUID でない値は失敗（Minimal API では 400）。</summary>
    public static bool TryParse(string? text, out AppointmentId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 予約の状態（appointments.md 6.1節）。来院せず（NoShow）と取り消し（Cancelled）は別の状態で、どちらも「予約済み」からだけ入る（HZ-201）。
/// DB では 5.2節の符号の文字列で持つ。
/// </summary>
public enum AppointmentStatus
{
    Booked,
    Arrived,
    Fulfilled,
    NoShow,
    Cancelled,
}

/// <summary>予約の種類（appointments.md 5.2節）。栄養指導だけは管理栄養士も扱える（REQ-107）。</summary>
public enum AppointmentKind
{
    Consultation,
    TestOnly,
    NutritionGuidance,
}

/// <summary>予約の取消の理由の種類（appointments.md 5.2節）。来院せずは取消の理由にせず、別の状態にする（HZ-201）。</summary>
public enum AppointmentCancelReasonKind
{
    PatientRequest,
    Clinic,
    EnteredInError,
    Other,
}

/// <summary>
/// 予約の要約（他のモジュール向け。患者の識別情報・メモは持たない）。<paramref name="EncounterId"/> は、予約に結び付いた受付（来院・受診済みのとき）。
/// </summary>
public sealed record AppointmentSummary(AppointmentId AppointmentId, PatientId PatientId, DateOnly ServiceDate, TimeOnly StartTime, AppointmentStatus Status, EncounterId? EncounterId);

/// <summary>
/// 予約を読む公開の口（読み取りだけ。docs/specs/lab-orders-and-nutrition-requests.md 4.2節、#537）。Reception が定め、Reception が実装する。
/// 設計メモの仮の名前 <c>IAppointmentDirectory</c> は、#417 で FHIR の読みの口を置き換えたときに「なくなった」ことを試験（Issue417 の AC7）が確かめている名前なので、別の名前にした。
/// 別の医療機関の予約は「ない」。作業の単位のトランザクションの中で呼ぶ。
/// </summary>
public interface IAppointmentSchedule
{
    /// <summary>その日の、種類「栄養指導」の予約（取り消した予約は除く。開始の時刻の順）。管理栄養士の一覧（6.8節）が使う。</summary>
    Task<IReadOnlyList<AppointmentSummary>> ListNutritionGuidanceOnDateAsync(DateOnly serviceDate, CancellationToken cancellationToken);
}

/// <summary>
/// 予約の状態の API・DB の符号（appointments.md 5節）。他のモジュールは状態の符号をここから得て、自分で switch を持たない（<see cref="EncounterStatusCodeNames"/> と同じ。#537）。
/// </summary>
public static class AppointmentStatusCodeNames
{
    /// <summary>状態の符号（例：<c>booked</c>）。</summary>
    public static string Of(AppointmentStatus status) => AppointmentCodes.Code(status);
}
