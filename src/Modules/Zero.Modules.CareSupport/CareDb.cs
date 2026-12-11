using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.CareSupport;

/// <summary>
/// 作業の単位のトランザクションの中で使う共通の部品。条件つきの更新・INSERT … ON CONFLICT・行のロックは、EF Core の補間つきの SQL
/// （値はすべてパラメータになる）で流す。医療機関はいまの医療機関から取り、パラメータで渡す（行単位のセキュリティの WITH CHECK も別の医療機関の行を拒む）。
/// </summary>
internal sealed class CareDb(CareSupportDbContext db, IUnitOfWork unitOfWork, ITenantContext tenant, ICurrentUser user, TimeProvider clock)
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    public CareSupportDbContext Db => db;

    public IUnitOfWork UnitOfWork => unitOfWork;

    public Guid Tenant => tenant.Required.Value;

    public StaffId CurrentStaff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が継続管理の操作を呼びました。");

    /// <summary>いまの時刻（マイクロ秒に丸める。DB の timestamptz と同じ細かさにして、再送の照らしで食い違わないため）。</summary>
    public DateTimeOffset Now() => TruncateToMicroseconds(clock.GetUtcNow());

    /// <summary>今日（日本時間の日付）。</summary>
    public DateOnly Today() => JapanDate(clock.GetUtcNow());

    public static DateOnly JapanDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Tokyo).DateTime);

    /// <summary>日時を日本時間のオフセットつきの ISO 8601（例 2026-12-14T10:00:00+09:00）にする（予定の開始の日時。12.11 の2）。</summary>
    public static string JapanIso(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, Tokyo).ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>満年齢（表示の年齢は画面で数えない。patients-ui.md 4.1節と同じ考え方）。</summary>
    public static int Age(DateOnly birth, DateOnly today)
    {
        var age = today.Year - birth.Year;
        return today < birth.AddYears(age) ? age - 1 : age;
    }

    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset at) => new(at.UtcTicks - (at.UtcTicks % 10), TimeSpan.Zero);

    /// <summary>履歴の時刻を、同じ対象の直前の行より必ず後にする（同じ時刻の続けての操作でも「最後の行」が一つに決まるように）。</summary>
    public static DateTimeOffset After(DateTimeOffset? latest, DateTimeOffset now) => latest is { } at && at >= now ? at.AddTicks(10) : now;

    public Task<int> ExecuteAsync(FormattableString sql, CancellationToken ct) => db.Database.ExecuteSqlAsync(sql, ct);

    /// <summary>作業の行をロックする（同じ作業への書き込みを1つずつにする）。行がなければ何もしない。</summary>
    public Task LockTaskAsync(Guid taskId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM care.task WHERE tenant_id = {Tenant} AND id = {taskId} FOR UPDATE", ct);

    /// <summary>台帳の登録の行をロックする。</summary>
    public Task LockEnrollmentAsync(Guid enrollmentId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT 1 FROM care.enrollment WHERE tenant_id = {Tenant} AND id = {enrollmentId} FOR UPDATE", ct);
}
