namespace Zero.Modules.Reception;

/// <summary>
/// 予約の状態・出来事の種類・予約の種類・取消の理由の種類の符号（docs/specs/appointments.md 5.2・6.1節）。DB の CHECK と同じ一覧。
/// 遷移の表（<see cref="Transitions"/>）は、DB の CHECK（<see cref="TransitionCheckSql"/>）・アプリの操作・取り込みの確かめで共通に使う。
/// </summary>
internal static class AppointmentCodes
{
    public const string Booked = "booked";
    public const string Arrived = "arrived";
    public const string Fulfilled = "fulfilled";
    public const string NoShow = "noshow";
    public const string Cancelled = "cancelled";

    public const string StatusSqlList = "'booked','arrived','fulfilled','noshow','cancelled'";

    public const string Consultation = "consultation";
    public const string TestOnly = "test_only";
    public const string NutritionGuidance = "nutrition_guidance";

    public const string KindSqlList = "'consultation','test_only','nutrition_guidance'";

    public const string CancelReasonKindSqlList = "'patient_request','clinic','entered_in_error','other'";

    /// <summary>出来事の種類（cause）。</summary>
    internal static class Causes
    {
        public const string Created = "created";
        public const string Changed = "changed";
        public const string Arrived = "arrived";
        public const string Fulfilled = "fulfilled";
        public const string MarkedNoShow = "marked_noshow";
        public const string NoShowReverted = "noshow_reverted";
        public const string Cancelled = "cancelled";
        public const string EncounterCancelled = "encounter_cancelled";
    }

    /// <summary>6.1節の8つの組（出来事の種類、前の状態、次の状態）。前の状態が null は1件目だけ。</summary>
    public static readonly IReadOnlySet<(string Cause, string? From, string To)> Transitions = new HashSet<(string, string?, string)>
    {
        (Causes.Created, null, Booked),
        (Causes.Changed, Booked, Booked),
        (Causes.Arrived, Booked, Arrived),
        (Causes.Fulfilled, Arrived, Fulfilled),
        (Causes.MarkedNoShow, Booked, NoShow),
        (Causes.NoShowReverted, NoShow, Booked),
        (Causes.Cancelled, Booked, Cancelled),
        (Causes.EncounterCancelled, Arrived, Booked),

        // 記録がすべて取消された「診察終了」の受付の取消で、受診済みを予約済みに戻す（#422、docs/specs/record-corrections.md 6.6、ADR-0037）。
        (Causes.EncounterCancelled, Fulfilled, Booked),
    };

    /// <summary>
    /// 出来事の組を 6.1節の8つに限る CHECK（5.2節の注の形）。1件目（from_status が NULL）を別の項に分け、2つ目の項の IN には NULL を含む組を入れない
    /// （行の比べに NULL が混じると結果が NULL になり、CHECK が素通りさせるため）。
    /// </summary>
    public static string TransitionCheckSql
    {
        get
        {
            var pairs = Transitions.Where(t => t.From is not null).OrderBy(t => t.Cause, StringComparer.Ordinal)
                .Select(t => $"('{t.Cause}', '{t.From}', '{t.To}')");
            return $"(from_status IS NULL AND cause = '{Causes.Created}' AND to_status = '{Booked}') "
                   + $"OR (from_status IS NOT NULL AND (cause, from_status, to_status) IN ({string.Join(", ", pairs)}))";
        }
    }

    public static string Code(AppointmentStatus status) => status switch
    {
        AppointmentStatus.Booked => Booked,
        AppointmentStatus.Arrived => Arrived,
        AppointmentStatus.Fulfilled => Fulfilled,
        AppointmentStatus.NoShow => NoShow,
        AppointmentStatus.Cancelled => Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    /// <summary>DB の状態の符号から列挙へ（読むときだけ。知らない符号は不具合として例外）。</summary>
    public static AppointmentStatus ParseStatus(string code) => code switch
    {
        Booked => AppointmentStatus.Booked,
        Arrived => AppointmentStatus.Arrived,
        Fulfilled => AppointmentStatus.Fulfilled,
        NoShow => AppointmentStatus.NoShow,
        Cancelled => AppointmentStatus.Cancelled,
        _ => throw new InvalidOperationException("予約の状態の符号が想定外です。"),
    };

    public static string Code(AppointmentKind kind) => kind switch
    {
        AppointmentKind.Consultation => Consultation,
        AppointmentKind.TestOnly => TestOnly,
        AppointmentKind.NutritionGuidance => NutritionGuidance,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static bool TryParseKind(string? code, out AppointmentKind kind)
    {
        (var ok, kind) = code switch
        {
            Consultation => (true, AppointmentKind.Consultation),
            TestOnly => (true, AppointmentKind.TestOnly),
            NutritionGuidance => (true, AppointmentKind.NutritionGuidance),
            _ => (false, default),
        };
        return ok;
    }

    public static string Code(AppointmentCancelReasonKind kind) => kind switch
    {
        AppointmentCancelReasonKind.PatientRequest => "patient_request",
        AppointmentCancelReasonKind.Clinic => "clinic",
        AppointmentCancelReasonKind.EnteredInError => "entered_in_error",
        AppointmentCancelReasonKind.Other => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static bool TryParseCancelReasonKind(string? code, out AppointmentCancelReasonKind kind)
    {
        (var ok, kind) = code switch
        {
            "patient_request" => (true, AppointmentCancelReasonKind.PatientRequest),
            "clinic" => (true, AppointmentCancelReasonKind.Clinic),
            "entered_in_error" => (true, AppointmentCancelReasonKind.EnteredInError),
            "other" => (true, AppointmentCancelReasonKind.Other),
            _ => (false, default),
        };
        return ok;
    }
}
