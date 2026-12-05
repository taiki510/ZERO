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
