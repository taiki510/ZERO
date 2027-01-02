using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Patients;

/// <summary>
/// 患者のモジュール（docs/specs/m2-modules.md、docs/specs/patients.md）。患者の登録・検索・基本情報の版・訂正の確かめ・同一人物の疑いの印を持つ。
/// 患者の統合（名寄せ）の操作は持たない（#61、OQ-06 の仮の方針）。
/// </summary>
public static class PatientsModule
{
    /// <summary>このモジュールが所有するDBスキーマ。</summary>
    public const string Schema = "patients";

    /// <summary>追記だけの表（起動時の確かめ <c>DatabaseRoleGuard</c> が、実行用の利用者に書き換え・削除の権限がないことを見る）。</summary>
    public static readonly IReadOnlyList<string> AppendOnlyTables =
    [
        "patients.patient_number_recovery", // 戻した環境・取り込んだ医療機関で、患者番号を確かめた記録（#1643、db-backup-restore.md 6.3。zero_app は SELECT だけ）
    ];

    /// <summary>Kernel の作業の単位の接続を使う。AddZeroKernel と AddAccessModule・AddAuditModule の後に呼ぶ。</summary>
    public static IServiceCollection AddPatientsModule(this IServiceCollection services)
    {
        // 医療機関の地域の時刻（Asia/Tokyo）を引けなければ起動しない（今日の判定を誤るより止める。patients.md 6節）。
        _ = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        services.AddTenantScopedDbContext<PatientsDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<PatientQueries>();
        services.AddPatientRegistrar(); // 登録の公開の口（#91。HTTP の登録もここを通る）
        services.AddScoped<IPatientDirectory, PatientDirectory>();
        services.AddScoped<IStandardApiPatientReads, StandardApiPatientReads>();
        services.AddScoped<IPatientIdentityMatching, PatientIdentityMatching>(); // 検査結果の照合（#533、lab-results-import.md 6.2・6.3）
        services.AddScoped<Background.BackgroundOpenToken>();
        services.AddScoped<Background.BackgroundEndpoints.Deps>();
        services.AddScoped<Insurance.InsuranceEndpoints.Deps>();
        services.AddScoped<IPatientInsuranceDirectory, Insurance.PatientInsuranceDirectory>();
        services.AddScoped<IPatientInsuranceVerificationRecorder, Insurance.PatientInsuranceVerificationRecorder>();
        return services;
    }

    /// <summary>患者のAPIを足す（/api の下に）。</summary>
    public static IEndpointRouteBuilder MapPatientsEndpoints(this IEndpointRouteBuilder api)
    {
        PatientEndpoints.Map(api);
        Background.BackgroundEndpoints.Map(api);
        Insurance.InsuranceEndpoints.Map(api);
        return api;
    }

    /// <summary>このモジュールのDBスキーマを最新にする。移行用の接続（zero_owner）で動く。</summary>
    public static async Task MigrateAsync(string migrationConnectionString, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnectionString);
        var options = new DbContextOptionsBuilder<PatientsDbContext>();
        PatientsDbContext.Configure(options, migrationConnectionString);
        await using var db = new PatientsDbContext(options.Options);
        await db.Database.MigrateAsync(cancellationToken);
    }
}

/// <summary>公開の読み取りの口（docs/specs/patients.md 7.1節）。監査の記録は積まない。</summary>
internal sealed class PatientDirectory(PatientQueries queries, IUnitOfWork unitOfWork) : IPatientDirectory
{
    public async Task<bool> ExistsAsync(PatientId id, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return await queries.Db.Patients.AnyAsync(p => p.Id == id, cancellationToken);
    }

    public async Task<PatientBanner?> GetBannerAsync(PatientId id, CancellationToken cancellationToken)
    {
        var banners = await GetBannersAsync([id], cancellationToken);
        return banners.TryGetValue(id, out var banner) ? banner : null;
    }

    public async Task<IReadOnlyDictionary<PatientId, PatientBanner>> GetBannersAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new Dictionary<PatientId, PatientBanner>();
        if (ids.Count == 0)
        {
            return result;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await queries.IdentityRowsAsync(ids, cancellationToken);
        var links = await queries.LinkedPatientsAsync(rows.Keys.ToList(), cancellationToken);
        var others = links.Values.SelectMany(l => l.Select(x => x.Other)).Distinct().ToList();
        var numbers = await queries.Db.Patients.AsNoTracking().Where(p => others.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PatientNumber, cancellationToken);

        // 行は患者IDを鍵にして組み立てる（並び順で組み合わせない。受付一覧の行の取り違え HZ-010・HZ-108）。
        foreach (var (id, row) in rows)
        {
            var linked = links.TryGetValue(id, out var list) ? list.Select(l => l.Other).ToList() : [];
            result[id] = new PatientBanner(
                id,
                new PatientNumber(long.Parse(row.PatientNumber, System.Globalization.CultureInfo.InvariantCulture)),
                row.Name,
                row.NameKana,
                DateOnly.ParseExact(row.BirthDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                row.Age,
                SexCodes.Parse(row.Sex),
                row.HasSameKana,
                linked.Where(numbers.ContainsKey).Select(o => new LinkedPatient(o, new PatientNumber(numbers[o]))).ToList());
        }

        return result;
    }

    public async Task<PatientDemographics?> GetDemographicsAsync(PatientId id, int version, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        var row = await queries.Db.Versions.AsNoTracking().SingleOrDefaultAsync(v => v.PatientId == id && v.Version == version, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var d = PatientQueries.ToDemographics(row);
        return new PatientDemographics(id, row.Version, d.Name, d.NameKana, d.BirthDate, d.Sex, d.PostalCode, d.Address, d.Phone);
    }

    public async Task<int?> GetCurrentDemographicsVersionAsync(PatientId id, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return (await queries.CurrentOfAsync(id, cancellationToken))?.Version;
    }

    public async Task<PatientIdentityKey?> GetIdentityKeyAsync(PatientId id, CancellationToken cancellationToken)
    {
        var keys = await GetIdentityKeysAsync([id], cancellationToken);
        return keys.TryGetValue(id, out var key) ? key : null;
    }

    public async Task<IReadOnlyDictionary<PatientId, PatientIdentityKey>> GetIdentityKeysAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new Dictionary<PatientId, PatientIdentityKey>();
        if (ids.Count == 0)
        {
            return result;
        }

        await unitOfWork.BeginAsync(cancellationToken);
        var list = ids.Distinct().ToList();
        var rows = await queries.Current.Where(v => list.Contains(v.PatientId)).Select(v => new { v.PatientId, v.NameKana, v.BirthDate }).ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            // 鍵は保存したカナから同じ規則で作り直す（保存の列 name_kana_key と同じ値になる）。
            result[row.PatientId] = new PatientIdentityKey(PatientReading.TryCreateKey(row.NameKana, out var key) ? key : null, row.BirthDate);
        }

        return result;
    }
}
