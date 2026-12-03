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
        services.AddScoped<IPatientDirectory, PatientDirectory>();
        return services;
    }

    /// <summary>患者のAPIを足す（/api の下に）。</summary>
    public static IEndpointRouteBuilder MapPatientsEndpoints(this IEndpointRouteBuilder api)
    {
        PatientEndpoints.Map(api);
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
        await unitOfWork.BeginAsync(cancellationToken);
        var rows = await queries.IdentityRowsAsync([id], cancellationToken);
        if (!rows.TryGetValue(id, out var row))
        {
            return null;
        }

        var links = await queries.LinkedPatientsAsync([id], cancellationToken);
        var others = links.TryGetValue(id, out var list) ? list.Select(l => l.Other).ToList() : [];
        var numbers = await queries.Db.Patients.AsNoTracking().Where(p => others.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.PatientNumber, cancellationToken);
        return new PatientBanner(
            id,
            new PatientNumber(long.Parse(row.PatientNumber, System.Globalization.CultureInfo.InvariantCulture)),
            row.Name,
            row.NameKana,
            DateOnly.ParseExact(row.BirthDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            row.Age,
            SexCodes.Parse(row.Sex),
            row.HasSameKana,
            others.Where(numbers.ContainsKey).Select(o => new LinkedPatient(o, new PatientNumber(numbers[o]))).ToList());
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
}
