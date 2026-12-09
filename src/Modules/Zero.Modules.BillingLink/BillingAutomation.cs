using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Tenancy;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 会計連携の背景の処理のシステムの構成の値（docs/specs/billing-automation.md 3節・5節の4、15.1 の (4)。医療機関の設定（ADR-0014）ではない）。範囲の外は起動を止める。
/// </summary>
internal sealed record BillingAutomationOptions(bool Enabled, TimeSpan Tick, TimeSpan ReconciliationTick, int MaxItemsPerTenant)
{
    internal const string EnabledKey = "BillingLink:Automation:Enabled";
    internal const string TickKey = "BillingLink:Automation:Tick";
    internal const string ReconciliationTickKey = "BillingLink:Automation:ReconciliationTick";
    internal const string MaxItemsPerTenantKey = "BillingLink:Automation:MaxItemsPerTenant";

    public static BillingAutomationOptions Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var enabledText = configuration[EnabledKey];
        bool enabled;
        if (enabledText is null)
        {
            enabled = true;
        }
        else if (!bool.TryParse(enabledText, out enabled))
        {
            throw new InvalidOperationException($"{EnabledKey} は true か false で設定してください（docs/specs/billing-automation.md 3節）。");
        }

        var maxText = configuration[MaxItemsPerTenantKey];
        var max = 20;
        if (maxText is not null && (!int.TryParse(maxText, NumberStyles.None, CultureInfo.InvariantCulture, out max) || max < 1 || max > 200))
        {
            throw new InvalidOperationException($"{MaxItemsPerTenantKey} は 1〜200 の整数で設定してください（docs/specs/billing-automation.md 5節の4）。");
        }

        return new BillingAutomationOptions(
            enabled,
            Span(configuration, TickKey, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(300)),
            Span(configuration, ReconciliationTickKey, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(60)),
            max);
    }

    private static TimeSpan Span(IConfiguration configuration, string key, TimeSpan fallback, TimeSpan min, TimeSpan max)
    {
        var text = configuration[key];
        if (text is null)
        {
            return fallback;
        }

        if (!TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
        {
            throw new InvalidOperationException(
                $"{key} は {min.TotalSeconds:0}〜{max.TotalSeconds:0} 秒の時間（例：00:00:30）で設定してください（docs/specs/billing-automation.md 3節）。");
        }

        return value;
    }
}

/// <summary>医療機関ごとの一回りの結果。<paramref name="FailedExceptionType"/> は受け止めた例外の型の名前（なければ null。billing-automation.md 15.1 の (1)）。</summary>
internal sealed record BillingAutomationTenantRun(TenantId Tenant, string? FailedExceptionType);

/// <summary>背景の処理の定数と小さな部品（billing-automation.md 6.2・7.1）。</summary>
internal static class BillingAutomation
{
    /// <summary>「他端末使用中」の結果をこれより前のものは自動で送り直さない（背景の処理が長く止まっていた後にまとめて送らない。7.1）。</summary>
    public static readonly TimeSpan BusyResultLifetime = TimeSpan.FromHours(24);

    /// <summary>24時間より前の「他端末使用中」の状態の符号（9節の stopped。待っているように見せない）。</summary>
    public const string BusyResultTooOldCode = "busy-result-too-old";

    /// <summary>自動の送り直しの試行の鍵の名前空間（UUID の版5。BillingLink の定数。6.2）。</summary>
    private static readonly Guid ResendNamespace = new("2f0b3c1e-6a43-4c55-9a0e-434b11a8e5d1");

    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    /// <summary>送信の ID と次の試行の番号から決まる試行の鍵（6.2。同じ送り直しを二度試みても同じ鍵になる）。</summary>
    public static Guid ResendAttemptKey(BillingSubmissionId submission, int nextAttemptNumber) =>
        NameBased(ResendNamespace, string.Create(CultureInfo.InvariantCulture, $"{submission.Value:D}:{nextAttemptNumber}"));

    /// <summary>東京の日付（visit-flow.md 13節の1）。</summary>
    public static DateOnly TokyoDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Tokyo).DateTime);

    /// <summary>東京のその日の0時からの分。</summary>
    public static int TokyoMinutes(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, Tokyo);
        return (local.Hour * 60) + local.Minute;
    }

    /// <summary>東京のその日の0時（の時刻）。</summary>
    public static DateTimeOffset TokyoMidnight(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Tokyo.GetUtcOffset(local));
    }

    /// <summary>
    /// 名前から決まる UUID（RFC 9562 の版8。SHA-256 の先頭16バイト）。設計メモ 6.2 は版5と書くが、版5が使う古いハッシュは認証の一度だけの符号の外で
    /// 使わない決まり（ADR-0005、AuthDesignTests）なので、同じ性質（名前空間と名前から必ず同じ値になる）の版8にした。暗号の用途ではない。
    /// </summary>
    internal static Guid NameBased(Guid space, string name)
    {
        var ns = space.ToByteArray(bigEndian: true);
        var bytes = new byte[ns.Length + Encoding.UTF8.GetByteCount(name)];
        ns.CopyTo(bytes, 0);
        Encoding.UTF8.GetBytes(name, 0, name.Length, bytes, ns.Length);
        var hash = SHA256.HashData(bytes);
        var result = hash.AsSpan(0, 16).ToArray();
        result[6] = (byte)((result[6] & 0x0F) | 0x80);
        result[8] = (byte)((result[8] & 0x3F) | 0x80);
        return new Guid(result, bigEndian: true);
    }

    /// <summary>手順の中心の結果（HTTP の応答の形）を、状態の符号と問題の種類に読み替える（6.1：背景の処理は結果を「止まった」「待つ」「次の一回り」に読み替えるだけ）。</summary>
    public static (int Status, string? Code) Read(IResult result)
    {
        var status = (result as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
        string? code = null;
        if (result is IValueHttpResult { Value: IDictionary<string, object?> body } && body.TryGetValue("type", out var type) && type is string text)
        {
            const string Prefix = "urn:zero:problem:";
            code = text.StartsWith(Prefix, StringComparison.Ordinal) ? text[Prefix.Length..] : null;
        }

        code ??= status switch
        {
            StatusCodes.Status404NotFound => "not-found",
            StatusCodes.Status400BadRequest => "invalid-request",
            _ => null,
        };
        return (status, code);
    }

    /// <summary>手順の中心に渡す本文（職員の要求の本文と同じ形。背景の処理が仕事・台帳の値から作る）。</summary>
    public static JsonElement Body(params (string Name, Guid Value)[] fields)
    {
        var map = fields.ToDictionary(f => f.Name, f => f.Value.ToString("D"));
        return JsonSerializer.SerializeToElement(map);
    }
}

/// <summary>
/// 医療機関ごとに回す背景の処理の回し方（BillingLink の中の2つの背景の処理が共有する。ADR-0038 決定1・2・5、billing-automation.md 3節・5節）。
/// 一回りごとに有効な医療機関を読み、医療機関ごとに新しい DI の範囲を作って医療機関を1回だけ設定し、その範囲の作業の単位の中だけで読み書きする。
/// ある医療機関の失敗はその医療機関の分だけを止め、医療機関ID・処理の種類・例外の型の名前だけをログに出す。
/// </summary>
internal abstract partial class TenantRoundWorker(IServiceScopeFactory scopes, BillingAutomationOptions options, ILogger logger, TimeSpan tick, string kind)
    : BackgroundService
{
    protected BillingAutomationOptions Options => options;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            LogDisabled(logger, kind);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(null, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException or IOException)
            {
                // 医療機関の一覧が読めない（DB が止まっているなど）。その一回りを飛ばして、次の一回りで試す（5節の1）。
                LogListFailed(logger, kind, ex.GetType().Name);
            }

            // 一回りが終わってから次を始めるまでの待ち（実時間。重ならない。3節）。
            try
            {
                await Task.Delay(tick, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>有効な医療機関すべての一回り（5節の1）。医療機関の失敗では例外を出さず、医療機関ごとの結果を返す。</summary>
    internal async Task<IReadOnlyList<BillingAutomationTenantRun>> RunOnceAsync(DateTimeOffset? dbNow, CancellationToken cancellationToken)
    {
        IReadOnlyList<(TenantId Id, TenantCode Code)> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<BackgroundExecution>().Enter();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await unitOfWork.BeginAsync(cancellationToken);
            tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().ListActiveAsync(cancellationToken);
            await unitOfWork.RollbackAsync(cancellationToken); // 読むだけ
        }

        var results = new List<BillingAutomationTenantRun>(tenants.Count);
        foreach (var (tenant, _) in tenants)
        {
            cancellationToken.ThrowIfCancellationRequested(); // 止める合図は医療機関の間でだけ見る（3節）
            results.Add(await RunTenantOnceAsync(tenant, dbNow, cancellationToken));
        }

        return results;
    }

    /// <summary>
    /// その医療機関の一回り（15.1 の (1)）。<paramref name="dbNow"/> が null なら一回りのはじめのトランザクションで DB の now() を読む（null でない値を渡すのは試験だけ）。
    /// その医療機関の分の例外は受け止め（やりかけのトランザクションを取り消し、ログを出し）、外に出さない。外に出すのはアプリの停止の合図だけ。
    /// </summary>
    internal async Task<BillingAutomationTenantRun> RunTenantOnceAsync(TenantId tenant, DateTimeOffset? dbNow, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<BackgroundExecution>().Enter();
        try
        {
            await services.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
            await RunTenantCoreAsync(services, tenant, dbNow, cancellationToken);
            return new BillingAutomationTenantRun(tenant, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await RollbackQuietlyAsync(services.GetRequiredService<IUnitOfWork>());
            LogTenantFailed(logger, kind, tenant.Value, ex.GetType().Name);
            return new BillingAutomationTenantRun(tenant, ex.GetType().Name);
        }
    }

    protected abstract Task RunTenantCoreAsync(IServiceProvider services, TenantId tenant, DateTimeOffset? dbNow, CancellationToken cancellationToken);

    protected static async Task RollbackQuietlyAsync(IUnitOfWork unitOfWork)
    {
        try
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            // 接続が切れているなど。トランザクションはサーバーの側で終わっている。
        }
    }

    /// <summary>
    /// 候補を順に回す（5節の4）：前の一回りで最後に呼んだ候補の位置の次から始め、終わりまで行ったら先頭に戻る。並びは <paramref name="key"/> の順。
    /// </summary>
    protected static IReadOnlyList<T> Rotate<T>(IReadOnlyList<T> ordered, Func<T, (DateTimeOffset At, Guid Id)> key, (DateTimeOffset At, Guid Id)? cursor)
    {
        if (cursor is not { } c || ordered.Count == 0)
        {
            return ordered;
        }

        var start = 0;
        while (start < ordered.Count && Compare(key(ordered[start]), c) <= 0)
        {
            start++;
        }

        return [.. ordered.Skip(start), .. ordered.Take(start)];
    }

    private static int Compare((DateTimeOffset At, Guid Id) a, (DateTimeOffset At, Guid Id) b)
    {
        var byTime = a.At.CompareTo(b.At);
        return byTime != 0 ? byTime : a.Id.CompareTo(b.Id);
    }

    [LoggerMessage(EventId = 24620, Level = LogLevel.Warning, Message = "会計連携の背景の処理を止めています（構成 BillingLink:Automation:Enabled）：処理={Kind}")]
    private static partial void LogDisabled(ILogger logger, string kind);

    [LoggerMessage(EventId = 24621, Level = LogLevel.Warning, Message = "会計連携の背景の処理で有効な医療機関の一覧を読めなかったので、この一回りを飛ばした：処理={Kind} 例外の型={ExceptionType}")]
    private static partial void LogListFailed(ILogger logger, string kind, string exceptionType);

    [LoggerMessage(EventId = 24622, Level = LogLevel.Error, Message = "会計連携の背景の処理が医療機関の一回りで止まった：処理={Kind} 医療機関={TenantId} 例外の型={ExceptionType}")]
    private static partial void LogTenantFailed(ILogger logger, string kind, Guid tenantId, string exceptionType);
}
