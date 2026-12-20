using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;

namespace Zero.Modules.Reception.Questionnaires;

/// <summary>問診の口が使う部品をまとめたもの（要求ごと）。</summary>
internal sealed partial class QuestionnaireDeps(
    QuestionnaireStore store, QuestionnaireViews views, EncounterStore encounters, IAuditRecorder recorder, IStaffDirectory staff, ICurrentUser user,
    QuestionnaireOpenToken openToken, IPatientAccessAudit access, ILogger<QuestionnaireDeps> logger)
{
    /// <summary>拒否の記録の上限の時間。要求の取り消し（RequestAborted）とは切り離す（接続を切って記録を避けられないように）。</summary>
    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    public QuestionnaireStore Store => store;

    public QuestionnaireViews Views => views;

    public EncounterStore Encounters => encounters;

    public IAuditRecorder Recorder => recorder;

    public IStaffDirectory StaffDirectory => staff;

    public QuestionnaireOpenToken OpenToken => openToken;

    public ILogger Logger => logger;

    public Guid Me => (user.StaffId ?? throw new InvalidOperationException("職員でない利用者が問診の操作を呼びました。")).Value;

    public static IResult Problem(int status, string type, string title, Dictionary<string, object?>? extra = null) =>
        ReceptionEndpoints.Problem(status, type, title, extra);

    /// <summary>
    /// 取り違えの未遂（照合の食い違い・結び付いていない問診への操作）。開いていたトランザクションを取り消し、新しいトランザクションで拒否を記録して 409（6.1）。
    /// 何も書かない。患者IDは本文の患者。
    /// </summary>
    public async Task<IResult> DenyAsync(string type, string title, Guid? patient, AuditTarget target)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await store.UnitOfWork.RollbackAsync(timeout.Token);
        await recorder.RecordFailureAsync(
            new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied) { Patient = patient is { } p ? PatientId.From(p) : null, Target = target },
            timeout.Token);
        return Problem(StatusCodes.Status409Conflict, type, title);
    }

    public Task<IResult> MismatchAsync(Guid? patient, AuditTarget target) =>
        DenyAsync("questionnaire-context-mismatch", "開いている患者・受付と問診の患者・受付が違います。受付一覧から開き直してください", patient, target);

    public Task<IResult> UnlinkedAsync(Guid? patient, AuditTarget target) =>
        DenyAsync("questionnaire-unlinked", "この問診は受付から取り消されています。読み直してください", patient, target);

    /// <summary>トランザクションを取り消して、問題の応答を返す（何も書かない）。</summary>
    public async Task<IResult> RefuseAsync(int status, string type, string title, Dictionary<string, object?>? extra = null)
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await store.UnitOfWork.RollbackAsync(timeout.Token);
        return Problem(status, type, title, extra);
    }

    public Task<IResult> ChangedAsync(int current) =>
        RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-changed", "問診がほかの操作で変わりました。読み直してください", new() { ["changeNumber"] = current });

    public Task<IResult> RequestIdReusedAsync() =>
        RefuseAsync(StatusCodes.Status409Conflict, "request-id-reused", "同じ送信の番号で別の内容が送られました");

    public Task<IResult> EncounterCancelledAsync() =>
        RefuseAsync(StatusCodes.Status409Conflict, "encounter-cancelled", "取り消した受付には問診を足せません");

    public async Task<IResult> NotFoundAsync()
    {
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await store.UnitOfWork.RollbackAsync(timeout.Token);
        return Zero.Kernel.Http.NotFoundResults.NotFound();
    }

    public static AuditTarget Target(AuditTargetType type, Guid id) => new(type, AuditTargetId.From(id));

    /// <summary>受付が今日（DB の時刻の Asia/Tokyo の日付）で、取り消されていないか（閲覧の記録の「受付あり・なし」。予診の読みと同じ決め方）。</summary>
    public async Task<bool> IsTodayAsync(EncounterBrief encounter, CancellationToken ct)
    {
        var (_, today) = await encounters.ClockAsync(ct);
        return encounter.ServiceDate == today && encounter.Status != EncounterStatusCodes.Cancelled;
    }

    /// <summary>
    /// 患者の情報を返す読みの前に、閲覧の記録を共通の確かめ（<see cref="IPatientAccessAudit.OpenAsync(PatientId, bool, string?, AuditTarget?, CancellationToken)"/>）に通す
    /// （REQ-702 の1〜3。questionnaire-intake.md 6.9）。受付のない患者を開くときの理由の設定と、<c>patient.viewed_without_appointment</c> の記録はここで決まる。
    /// null なら続けてよい（閲覧の記録は積んである）。理由が要るのにないときは 403 <c>access-reason-required</c>（拒否は記録済み。トランザクションは取り消されている）、
    /// 理由の符号が誤りなら 400。
    /// </summary>
    public async Task<IResult?> OpenAsync(Guid patient, bool hasVisitToday, string? accessReason, AuditTarget target, CancellationToken ct)
    {
        switch (await access.OpenAsync(PatientId.From(patient), hasVisitToday, accessReason, target, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                using (var timeout = new CancellationTokenSource(DenialRecordTimeout))
                {
                    await store.UnitOfWork.RollbackAsync(timeout.Token);
                }

                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
            default:
                return null;
        }
    }

    /// <summary>確かめた職種（5.6）：看護師の職種を持てば nurse、なければ医事職員なら clerk、なければ physician。職種は職種で決まる操作で見分ける。</summary>
    public async Task<string> ProfessionAsync(CancellationToken ct)
    {
        var me = StaffId.From(Me);
        if (await staff.CanStaffPerformAsync(me, Operation.NursingRecordWrite, ct))
        {
            return "nurse";
        }

        return await staff.CanStaffPerformAsync(me, Operation.InsuranceRecord, ct) ? "clerk" : "physician";
    }

    [LoggerMessage(EventId = 5461, Level = LogLevel.Warning, Message = "問診の画像の確かめで想定外の例外 {ExceptionType} が出ました（大きさ {Length} バイト）。422 にしました。")]
    public static partial void LogInspectorFailure(ILogger logger, string exceptionType, int length);
}

/// <summary>本文の JSON から値を読む（形の誤りは Errors に入れる）。</summary>
internal sealed class QuestionnaireBody(JsonElement body)
{
    public Dictionary<string, string[]> Errors { get; } = [];

    public bool IsObject => body.ValueKind == JsonValueKind.Object;

    public bool Has(string name) => IsObject && body.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    public JsonElement? Element(string name) => Has(name) ? body.GetProperty(name) : null;

    public Guid Guid(string name)
    {
        if (Element(name) is { ValueKind: JsonValueKind.String } v && System.Guid.TryParse(v.GetString(), out var g) && g != System.Guid.Empty)
        {
            return g;
        }

        Errors[name] = ["識別子が正しくありません"];
        return System.Guid.Empty;
    }

    public int Int(string name)
    {
        if (Element(name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var i) && i >= 1)
        {
            return i;
        }

        Errors[name] = ["番号が正しくありません"];
        return 0;
    }

    /// <summary>文字（なければ null）。文字でなければ誤り。</summary>
    public string? String(string name)
    {
        if (!Has(name))
        {
            return null;
        }

        if (body.GetProperty(name) is { ValueKind: JsonValueKind.String } v)
        {
            return v.GetString();
        }

        Errors[name] = ["文字で入れてください"];
        return null;
    }

    public IResult? ErrorResult() => Errors.Count > 0 ? Results.ValidationProblem(Errors) : null;

    /// <summary>1〜max 文字、空白だけでない、制御文字なし（改行も許さない）の理由の文。</summary>
    public static bool IsReason(string? text, int max = 200) =>
        text is not null && text.Length >= 1 && text.Length <= max && text.Trim(' ', '　').Length > 0 && !text.Any(char.IsControl);

    /// <summary>改行（LF・CR）とタブだけを許す文。</summary>
    public static bool HasForbiddenControl(string text) => text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));
}
