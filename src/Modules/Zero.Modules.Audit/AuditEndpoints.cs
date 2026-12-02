using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Chain;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Audit;

/// <summary>
/// 監査ログの検索・出力・条件による抽出・検証のAPI（REQ-704 の3・4、REQ-702 の3、NFR-017 の2・3、NFR-019 の1・2）。
/// 読み取り（GET）と検証の実行（POST /verify）だけを持ち、記録を変える・消す口は持たない（REQ-704 の4）。
/// 認可は名前つきの方針（<see cref="AuditModule.ReadPolicy"/>・<see cref="AuditModule.VerifyPolicy"/>）で、Access が管理者だけの操作として登録する。
/// 医療機関は認証済みの利用者の所属（ITenantContext）だけで決まり、要求の値（tenantId など）は読まない（REQ-703）。
/// 閲覧・出力・抽出・検証したこと自体も記録する（NFR-017 の2）。応答はコミットの成功の後に返す。
/// </summary>
internal static class AuditEndpoints
{
    /// <summary>1回の検索で返す件数の既定と上限。</summary>
    private const int DefaultLimit = 100;

    private const int MaxLimit = 1000;

    /// <summary>出力・抽出で読む件数の上限（応答を大きくしすぎない）。超えたら truncated を真にする。</summary>
    private const int MaxRows = 50_000;

    /// <summary>
    /// 検証の結果の画面に書く (a) の範囲（ADR-0012 の4、#86 の受入条件）。
    /// </summary>
    internal const string OptionALimitation =
        "この検証は、アプリを通さない書き換えのうち、ハッシュ値まで書き直さないもの（誤操作・不完全な攻撃）を見つけます。" +
        "DB管理者など、DBを直接書き換えられる者が内容とハッシュ値・要約値をまとめて書き直した改ざんは対象外で、見つけられません（ADR-0012 の (a)）。" +
        "最後の要約値より後ろの末尾の削除と、末尾をその要約値ごと消す削除も見つけられません。";

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/admin/audit", SearchAsync).RequireAuthorization(AuditModule.ReadPolicy);
        api.MapGet("/admin/audit/export", ExportAsync).RequireAuthorization(AuditModule.ReadPolicy);
        api.MapGet("/admin/audit/screening", ScreeningAsync).RequireAuthorization(AuditModule.ReadPolicy);
        api.MapPost("/admin/audit/verify", VerifyAsync).RequireAuthorization(AuditModule.VerifyPolicy);
    }

    private static async Task<IResult> SearchAsync(HttpContext context, AuditDbContext db, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken cancellationToken)
    {
        if (!AuditQuery.TryRead(context.Request.Query, out var query, out var errors))
        {
            return Results.ValidationProblem(errors);
        }

        if (!TryReadPaging(context.Request.Query, out var limit, out var offset, errors))
        {
            return Results.ValidationProblem(errors);
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var filtered = query.Apply(db.Entries.AsNoTracking());
        var total = await filtered.LongCountAsync(cancellationToken);
        var rows = await filtered.OrderByDescending(e => e.ChainSeq).Skip(offset).Take(limit).ToListAsync(cancellationToken);
        recorder.Record(new AuditEvent(AuditAction.AuditViewed, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(cancellationToken);
        return Results.Ok(new { items = rows.Select(Item).ToList(), total, limit, offset });
    }

    private static async Task<IResult> ExportAsync(HttpContext context, AuditDbContext db, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken cancellationToken)
    {
        if (!AuditQuery.TryRead(context.Request.Query, out var query, out var errors))
        {
            return Results.ValidationProblem(errors);
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await query.Apply(db.Entries.AsNoTracking()).OrderBy(e => e.ChainSeq).Take(MaxRows + 1).ToListAsync(cancellationToken);
        recorder.Record(new AuditEvent(AuditAction.AuditExported, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(cancellationToken);

        var csv = new StringBuilder();
        csv.Append("chain_kind,chain_seq,entry_id,occurred_at,actor_kind,actor_user_id,action,outcome,patient_id,target_type,target_id,purpose,access_reason,client_address,correlation_id\r\n");
        foreach (var e in rows.Take(MaxRows))
        {
            csv.AppendJoin(',', [
                e.ChainKind, e.ChainSeq.ToString(CultureInfo.InvariantCulture), e.EntryId.ToString(), Iso(e.OccurredAt), e.ActorKind,
                e.ActorUserId?.ToString() ?? string.Empty, Cell(e.Action), e.Outcome, e.PatientId?.ToString() ?? string.Empty, Cell(e.TargetType),
                e.TargetId?.ToString() ?? string.Empty, Cell(e.Purpose), Cell(e.AccessReason), e.ClientAddress?.ToString() ?? string.Empty, e.CorrelationId.ToString(),
            ]);
            csv.Append("\r\n");
        }

        if (rows.Count > MaxRows)
        {
            context.Response.Headers["X-Zero-Truncated"] = "true";
        }

        return Results.Text(csv.ToString(), "text/csv; charset=utf-8", Encoding.UTF8);
    }

    private static async Task<IResult> ScreeningAsync(HttpContext context, AuditDbContext db, IUnitOfWork unitOfWork, IAuditRecorder recorder, AuditSettingStore settings, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var rule = context.Request.Query["rule"].ToString();
        if (!AuditScreening.Rules.Contains(rule))
        {
            errors["rule"] = [$"条件は {string.Join("・", AuditScreening.Rules)} のどれかを指定してください。"];
        }

        var from = AuditQuery.ReadTime(context.Request.Query, "from", errors);
        var to = AuditQuery.ReadTime(context.Request.Query, "to", errors);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var screening = new AuditScreening(db, settings, from, to, MaxRows);
        var (flagged, truncated) = await screening.RunAsync(rule, cancellationToken);
        recorder.Record(new AuditEvent(AuditAction.AuditScreened, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(cancellationToken);
        return Results.Ok(new { rule, items = flagged.Select(Item).ToList(), truncated });
    }

    private static async Task<IResult> VerifyAsync(JsonElement body, AuditChainVerifier verifier, IUnitOfWork unitOfWork, CancellationToken cancellationToken)
    {
        var kindText = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : "audit";
        if (!ChainKind.TryParse(kindText, out var kind) || kind.Equals(ChainKind.RecordVersion))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["連鎖の種類は audit か auth を指定してください。"] });
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var run = await verifier.VerifyAsync(kind, cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return Results.Ok(new
        {
            kind = kind.Code,
            anomalies = run.Result.Anomalies.Select(a => new { seq = a.Sequence, kind = a.Code }).ToList(),
            verifiedThroughSeq = run.Result.VerifiedThrough,
            checkpointSeq = run.CheckpointSequence,
            truncated = run.Result.Truncated,
            limitation = OptionALimitation,
        });
    }

    private static bool TryReadPaging(IQueryCollection query, out int limit, out int offset, Dictionary<string, string[]> errors)
    {
        limit = DefaultLimit;
        offset = 0;
        if (query.TryGetValue("limit", out var l) && (!int.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > MaxLimit))
        {
            errors["limit"] = [$"1〜{MaxLimit} で指定してください。"];
        }

        if (query.TryGetValue("offset", out var o) && (!int.TryParse(o, NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset < 0))
        {
            errors["offset"] = ["0 以上で指定してください。"];
        }

        return errors.Count == 0;
    }

    /// <summary>応答の1件。記録にある項目（IDと符号）だけで、患者の氏名などはもともと持たない（REQ-704 の2）。</summary>
    internal static object Item(AuditEntryRow e) => new
    {
        kind = e.ChainKind,
        seq = e.ChainSeq,
        entryId = e.EntryId,
        occurredAt = e.OccurredAt,
        actorKind = e.ActorKind,
        actorUserId = e.ActorUserId?.Value,
        action = e.Action,
        outcome = e.Outcome,
        patientId = e.PatientId?.Value,
        targetType = e.TargetType,
        targetId = e.TargetId,
        purpose = e.Purpose,
        accessReason = e.AccessReason,
        clientAddress = e.ClientAddress?.ToString(),
        correlationId = e.CorrelationId,
    };

    private static string Iso(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture);

    /// <summary>
    /// CSV の1つの欄。符号の列は英字の符号だけのはずだが、DBを直接書き換えられた値も安全に出す
    /// （区切り・引用符・改行を引用し、表計算ソフトで式として読まれる先頭の文字には ' を付ける）。
    /// </summary>
    private static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }
}

/// <summary>検索・出力の条件（患者・利用者・期間・操作の種類・連鎖の種類）。条件は AND でつなぐ。期間は [from, to)。</summary>
internal sealed record AuditQuery(string Kind, PatientId? Patient, UserId? Actor, DateTimeOffset? From, DateTimeOffset? To, string? Action)
{
    public static bool TryRead(IQueryCollection query, out AuditQuery result, out Dictionary<string, string[]> errors)
    {
        errors = [];
        var kind = query.TryGetValue("kind", out var k) ? k.ToString() : "audit";
        if (kind is not ("audit" or "auth"))
        {
            errors["kind"] = ["audit か auth を指定してください。"];
        }

        PatientId? patient = null;
        if (query.TryGetValue("patientId", out var p))
        {
            if (PatientId.TryParse(p, out var parsed))
            {
                patient = parsed;
            }
            else
            {
                errors["patientId"] = ["患者IDの形式が正しくありません。"];
            }
        }

        // 「職員」で絞る条件は、記録にある操作した利用者のID（actor_user_id）で受け取る。
        UserId? actor = null;
        if (query.TryGetValue("staffId", out var s))
        {
            if (Guid.TryParse(s, out var guid) && guid != Guid.Empty)
            {
                actor = UserId.From(guid);
            }
            else
            {
                errors["staffId"] = ["利用者のIDの形式が正しくありません。"];
            }
        }

        string? action = null;
        if (query.TryGetValue("action", out var a))
        {
            action = a.ToString();
            if (!AuditAction.IsWellFormedCode(action))
            {
                errors["action"] = ["操作の種類の符号の形が正しくありません。"];
            }
        }

        var from = ReadTime(query, "from", errors);
        var to = ReadTime(query, "to", errors);
        result = new AuditQuery(kind, patient, actor, from, to, action);
        return errors.Count == 0;
    }

    /// <summary>ISO 8601 の日時。時差（Z か +09:00）を必ず付ける（付けないと、どの時刻か決まらない）。</summary>
    public static DateTimeOffset? ReadTime(IQueryCollection query, string name, Dictionary<string, string[]> errors)
    {
        if (!query.TryGetValue(name, out var value) || string.IsNullOrEmpty(value))
        {
            return null;
        }

        var text = value.ToString();
        var hasOffset = text.EndsWith('Z') || text.EndsWith('z') || System.Text.RegularExpressions.Regex.IsMatch(text, "[+-]\\d{2}:?\\d{2}$");
        if (hasOffset && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed.ToUniversalTime(); // DB の timestamptz には協定世界時で渡す
        }

        errors[name] = ["ISO 8601 の日時を、時差（Z か +09:00）つきで指定してください。"];
        return null;
    }

    public IQueryable<AuditEntryRow> Apply(IQueryable<AuditEntryRow> entries)
    {
        var filtered = entries.Where(e => e.ChainKind == Kind);
        if (Patient is { } patient)
        {
            filtered = filtered.Where(e => e.PatientId == patient);
        }

        if (Actor is { } actor)
        {
            filtered = filtered.Where(e => e.ActorUserId == actor);
        }

        if (From is { } from)
        {
            filtered = filtered.Where(e => e.OccurredAt >= from);
        }

        if (To is { } to)
        {
            filtered = filtered.Where(e => e.OccurredAt < to);
        }

        if (Action is { } action)
        {
            filtered = filtered.Where(e => e.Action == action);
        }

        return filtered;
    }
}
