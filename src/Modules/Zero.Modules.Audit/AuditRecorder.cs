using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Chain;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Audit;

/// <summary>監査の連鎖の項目の並び（3.2節の4：3.1 の表の occurred_at から correlation_id まで、表の順）。書き込みと検証の両方がここを使う。</summary>
internal static class AuditChainFields
{
    public static IReadOnlyList<ChainField> Of(
        DateTimeOffset occurredAt, string actorKind, Guid? actorUserId, string action, string outcome, Guid? patientId,
        string? targetType, Guid? targetId, string? purpose, string? accessReason, IPAddress? clientAddress, Guid correlationId) =>
    [
        ChainField.Timestamp(occurredAt),
        ChainField.Text(actorKind),
        ChainField.Uuid(actorUserId),
        ChainField.Text(action),
        ChainField.Text(outcome),
        ChainField.Uuid(patientId),
        ChainField.Text(targetType),
        ChainField.Uuid(targetId),
        ChainField.Text(purpose),
        ChainField.Text(accessReason),
        ChainField.Inet(clientAddress),
        ChainField.Uuid(correlationId),
    ];

    /// <summary>末尾の1行を返す照会（<see cref="HashChain.LockAndReadHeadAsync"/> に渡す。モジュールの定数）。</summary>
    public const string HeadQuery =
        "SELECT chain_seq, entry_hash FROM audit.audit_entry WHERE tenant_id = @tenant AND chain_kind = @kind ORDER BY chain_seq DESC LIMIT 1";
}

/// <summary>
/// 要求の中の、操作した者・接続元・相関ID。接続元は接続してきた相手のアドレス（RemoteIpAddress）を使う。中継のヘッダー（X-Forwarded-For）は、
/// 配置の設定で信頼する中継機（Zero:ReverseProxy）を挙げたときだけ、その機からの接続について ASP.NET Core が RemoteIpAddress に反映する（#146、認証の設計メモ12.2節）。設定がなければ使われない。
/// </summary>
internal sealed class AuditRequestContext(IServiceProvider services)
{
    private const string CorrelationKey = "zero.audit.correlation_id";
    private readonly Guid _fallbackCorrelation = Guid.CreateVersion7();

    private HttpContext? Http => services.GetService<IHttpContextAccessor>()?.HttpContext;

    public UserId? CurrentUser => services.GetService<ICurrentUser>()?.UserId;

    public IPAddress? ClientAddress =>
        Http?.Connection.RemoteIpAddress is { } address ? (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address) : null;

    /// <summary>アプリのログとの突き合わせ用。同じ HTTP 要求の中では、範囲（scope）が分かれても同じ値。</summary>
    public Guid CorrelationId
    {
        get
        {
            if (Http is not { } http)
            {
                return _fallbackCorrelation;
            }

            if (http.Items.TryGetValue(CorrelationKey, out var value) && value is Guid existing)
            {
                return existing;
            }

            var created = Guid.CreateVersion7();
            http.Items[CorrelationKey] = created;
            return created;
        }
    }
}

/// <summary>
/// 監査の記録（docs/specs/audit-integrity-chain.md 4節の手順）。要求の範囲ごとに1つ。
/// 積んだ記録は、作業の単位のコミットの直前に、ロック → 末尾とDBの時計の読み取り → 番号を進めてハッシュ値を計算して INSERT の順で書く。
/// ログには患者IDも記録の中身も出さず、相関IDと操作の種類だけを出す（NFR-016 の4）。
/// </summary>
internal sealed partial class AuditRecorder(IUnitOfWork unitOfWork, ITenantContext tenantContext, AuditRequestContext request, ILogger<AuditRecorder> logger)
    : IAuditRecorder
{
    private const string InsertSql = """
        INSERT INTO audit.audit_entry
          (tenant_id, chain_kind, chain_seq, entry_id, occurred_at, actor_kind, actor_user_id, action, outcome, patient_id, target_type, target_id,
           purpose, access_reason, client_address, correlation_id, format_version, prev_hash, entry_hash)
        VALUES (@tenant, @kind, @seq, @entry, @at, @actor_kind, @actor, @action, @outcome, @patient, @target_type, @target, @purpose, @reason, @client, @correlation, @version, @prev, @hash)
        """;

    private readonly List<PendingEntry> _pending = [];
    private long _pendingTransaction;

    public void Record(AuditEvent auditEvent)
    {
        var entry = Prepare(auditEvent);
        if (!unitOfWork.IsActive)
        {
            throw new InvalidOperationException("監査の記録は、作業の単位のトランザクションの中で積みます（IUnitOfWork.BeginAsync の後）。");
        }

        var transaction = unitOfWork.TransactionNumber;
        if (transaction != _pendingTransaction)
        {
            // 新しいトランザクション。前のトランザクションで積んだもの（取り消されたもの）は捨て、コミットの直前の書き出しを登録し直す。
            _pending.Clear();
            _pendingTransaction = transaction;
            unitOfWork.OnBeforeCommit(FlushAsync);
        }

        _pending.Add(entry);
    }

    public async Task RecordFailureAsync(AuditEvent auditEvent, CancellationToken cancellationToken)
    {
        var entry = Prepare(auditEvent);
        try
        {
            await unitOfWork.RunInNewTransactionAsync((_, _, ct) => WriteAsync([entry], ct), cancellationToken);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or OperationCanceledException)
        {
            LogFailureRecordFailed(logger, entry.Correlation, entry.Action.Code);
            throw;
        }
        finally
        {
            _pending.Clear();
            _pendingTransaction = 0;
        }
    }

    private async Task FlushAsync(CancellationToken cancellationToken)
    {
        var entries = _pending.ToList();
        _pending.Clear();
        _pendingTransaction = 0;
        if (entries.Count == 0)
        {
            return;
        }

        try
        {
            await WriteAsync(entries, cancellationToken);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or OperationCanceledException)
        {
            LogWriteFailed(logger, entries[0].Correlation, entries[0].Action.Code);
            throw;
        }
    }

    private PendingEntry Prepare(AuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        var action = auditEvent.Action ?? throw new ArgumentException("操作の種類がありません。", nameof(auditEvent));
        if (AuditAction.Find(action.Code) is null)
        {
            throw new ArgumentException($"定義されていない操作の種類です：{action.Code}", nameof(auditEvent));
        }

        if (action.RequiresPatient && auditEvent.Patient is null)
        {
            throw new ArgumentException($"操作 {action.Code} には対象の患者が要ります。", nameof(auditEvent));
        }

        if (action.RequiresPurpose && auditEvent.Purpose is null)
        {
            throw new ArgumentException($"操作 {action.Code} には出力の目的が要ります（REQ-704 の5）。", nameof(auditEvent));
        }

        if (auditEvent.Target is { } target && !target.Type.Code.IsNormalized(NormalizationForm.FormC))
        {
            throw new ArgumentException("対象の種類の符号が正規化されていません。", nameof(auditEvent));
        }

        var current = request.CurrentUser;
        if (auditEvent.Actor is { } given && current is { } signedIn && given != signedIn)
        {
            throw new InvalidOperationException("いまの利用者と違う利用者を、操作した者として記録することはできません。");
        }

        var actor = auditEvent.Actor ?? current;
        var actorKind = actor is not null ? "staff" : action.Chain.Equals(ChainKind.Auth) ? "anonymous" : "system";
        return new PendingEntry(
            action, AuditOutcomes.Code(auditEvent.Outcome), actorKind, actor, auditEvent.Patient, auditEvent.Target, auditEvent.Purpose,
            auditEvent.AccessReason, request.ClientAddress, request.CorrelationId);
    }

    /// <summary>4節の手順3（ロック → 末尾とDBの時計の読み取り → 番号を進めて INSERT）。</summary>
    private async Task WriteAsync(IReadOnlyList<PendingEntry> entries, CancellationToken cancellationToken)
    {
        var kinds = entries.Select(e => e.Action.Chain).Distinct().ToList();
        if (kinds.Count != 1)
        {
            // 1つのトランザクションに audit と auth の両方を積まない。ロックを取る前に不具合として止める（4節の手順3の1）。
            throw new InvalidOperationException("1つのトランザクションに audit と auth の両方の連鎖の記録が積まれました。");
        }

        var kind = kinds[0];
        var tenant = tenantContext.Required;
        var head = await HashChain.LockAndReadHeadAsync(unitOfWork, kind, tenant, AuditChainFields.HeadQuery, cancellationToken);
        var previous = head.LastHash;
        var sequence = head.LastSequence;
        foreach (var e in entries)
        {
            sequence++;
            var targetType = e.Target?.Type.Code;
            var targetId = e.Target?.Id.Value;
            var fields = AuditChainFields.Of(
                head.DatabaseNow, e.ActorKind, e.Actor?.Value, e.Action.Code, e.Outcome, e.Patient?.Value, targetType, targetId,
                e.Purpose?.Code, e.AccessReason?.Code, e.Client, e.Correlation);
            var hash = HashChain.ComputeEntryHash(kind, tenant, sequence, previous, ChainFormatVersion.Current, fields);

            await using var command = new NpgsqlCommand(InsertSql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
            command.Parameters.AddWithValue("tenant", tenant.Value);
            command.Parameters.AddWithValue("kind", kind.Code);
            command.Parameters.AddWithValue("seq", sequence);
            command.Parameters.AddWithValue("entry", Guid.CreateVersion7());
            command.Parameters.AddWithValue("at", head.DatabaseNow);
            command.Parameters.AddWithValue("actor_kind", e.ActorKind);
            command.Parameters.Add(Nullable("actor", NpgsqlDbType.Uuid, e.Actor?.Value));
            command.Parameters.AddWithValue("action", e.Action.Code);
            command.Parameters.AddWithValue("outcome", e.Outcome);
            command.Parameters.Add(Nullable("patient", NpgsqlDbType.Uuid, e.Patient?.Value));
            command.Parameters.Add(Nullable("target_type", NpgsqlDbType.Text, targetType));
            command.Parameters.Add(Nullable("target", NpgsqlDbType.Uuid, targetId));
            command.Parameters.Add(Nullable("purpose", NpgsqlDbType.Text, e.Purpose?.Code));
            command.Parameters.Add(Nullable("reason", NpgsqlDbType.Text, e.AccessReason?.Code));
            command.Parameters.Add(Nullable("client", NpgsqlDbType.Inet, e.Client));
            command.Parameters.AddWithValue("correlation", e.Correlation);
            command.Parameters.AddWithValue("version", ChainFormatVersion.Current);
            command.Parameters.AddWithValue("prev", previous.ToArray());
            command.Parameters.AddWithValue("hash", hash.ToArray());
            await command.ExecuteNonQueryAsync(cancellationToken);
            previous = hash;
        }
    }

    private static NpgsqlParameter Nullable(string name, NpgsqlDbType type, object? value) => new(name, type) { Value = value ?? DBNull.Value };

    private sealed record PendingEntry(
        AuditAction Action, string Outcome, string ActorKind, UserId? Actor, PatientId? Patient, AuditTarget? Target,
        OutputPurpose? Purpose, AccessReason? AccessReason, IPAddress? Client, Guid Correlation);

    [LoggerMessage(EventId = 8601, Level = LogLevel.Error, Message = "監査の書き込みに失敗しました（相関ID {CorrelationId}、操作の種類 {Action}）。操作は完了していません。")]
    private static partial void LogWriteFailed(ILogger logger, Guid correlationId, string action);

    [LoggerMessage(EventId = 8602, Level = LogLevel.Error, Message = "失敗・拒否の監査の書き込みに失敗しました（相関ID {CorrelationId}、操作の種類 {Action}）。")]
    private static partial void LogFailureRecordFailed(ILogger logger, Guid correlationId, string action);
}
