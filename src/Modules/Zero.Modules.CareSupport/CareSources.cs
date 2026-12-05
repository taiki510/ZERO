using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Tenancy;

namespace Zero.Modules.CareSupport;

/// <summary>連携元の構成（医療機関ごとに1つ。docs/specs/care-followup.md 4.3節）。</summary>
/// <param name="TenantCode">医療機関コード（構成のキー）。</param>
/// <param name="Kind">種類。#273 では fixture（架空の連携元）だけ。</param>
/// <param name="PatientIdentifierSystem">患者番号の識別子の system。</param>
internal sealed record CareSourceConfiguration(string TenantCode, string Kind, string PatientIdentifierSystem);

/// <summary>
/// 連携元の構成を読む（appsettings の CareSupport:Sources:&lt;医療機関コード&gt;:Kind と :PatientIdentifierSystem。4.3節）。
/// ADR-0014 の設定の保存先には入れない（URI は自由入力の文字列で、設定の保存先に入れない値のため）。
/// 種類 fixture は環境が Development か Testing のときだけ選べ、それ以外では起動を止める（4.3節、ADR-0027）。
/// </summary>
internal static class CareSourceConfigurations
{
    public const string Section = "CareSupport:Sources";
    public const string FixtureKind = "fixture";

    /// <summary>構成を読み、起動してよいかを確かめる。だめなら <see cref="InvalidOperationException"/>（アプリを起動しない）。</summary>
    public static IReadOnlyDictionary<string, CareSourceConfiguration> ReadAndValidate(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        var result = new Dictionary<string, CareSourceConfiguration>(StringComparer.Ordinal);
        foreach (var source in configuration.GetSection(Section).GetChildren())
        {
            var kind = source["Kind"];
            var system = source["PatientIdentifierSystem"];
            if (!string.Equals(kind, FixtureKind, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"{Section}:<医療機関コード>:Kind に使えない種類が設定されています。#273 で使えるのは {FixtureKind}（架空の連携元）だけです（docs/specs/care-followup.md 4.3節）。");
            }

            if (!AllowsFixture(environment))
            {
                // 架空の患者や e2e の口から入れた患者が、実在の患者の台帳と抽出に混ざらないようにする（HZ-001。ADR-0027）。
                throw new InvalidOperationException(
                    $"CareSupport の連携元の種類 {FixtureKind}（架空の連携元）は、Development と Testing の環境でだけ使えます。" +
                    $"いまの環境では {Section} から {FixtureKind} の構成を外してください（docs/specs/care-followup.md 4.3節、ADR-0027）。");
            }

            if (!SourcePatientKey.TryCreate(system, "0", out _))
            {
                throw new InvalidOperationException($"{Section}:<医療機関コード>:PatientIdentifierSystem が絶対 URI ではありません（docs/specs/care-followup.md 4.3節）。");
            }

            result[source.Key] = new CareSourceConfiguration(source.Key, kind!, system!);
        }

        return result;
    }

    /// <summary>架空の連携元と e2e の口を使ってよい環境か（Development・Testing だけ。環境名の大文字小文字は区別しない）。</summary>
    public static bool AllowsFixture(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsDevelopment() || environment.IsEnvironment("Testing");
    }
}

/// <summary>いまの医療機関の連携元（構成と口）。</summary>
internal sealed record CareSource(CareSourceConfiguration Configuration, IClinicalSource Source, FixtureClinicalSource? Fixture);

/// <summary>
/// いまの医療機関の連携元を決める。医療機関は ITenantContext（認証したセッション）からだけ決め、要求の値から決めない。
/// 構成のない医療機関では null（API は care-source-not-configured を返す）。
/// </summary>
internal sealed class CareSourceResolver(
    IReadOnlyDictionary<string, CareSourceConfiguration> configurations, FixtureClinicalSourceStore fixtures, ITenantContext tenant, ITenantDirectory tenants)
{
    private static readonly ConcurrentDictionary<TenantId, string> CodeCache = new();

    /// <summary>いまの医療機関の連携元。作業の単位のトランザクションの中で呼ぶ（医療機関コードを台帳から引くことがある）。</summary>
    public async Task<CareSource?> CurrentAsync(CancellationToken cancellationToken)
    {
        var current = tenant.Required;
        if (!CodeCache.TryGetValue(current, out var code))
        {
            var active = await tenants.ListActiveAsync(cancellationToken);
            var found = active.FirstOrDefault(t => t.Id == current);
            if (found.Code is null)
            {
                return null;
            }

            code = found.Code.Value;
            CodeCache[current] = code;
        }

        if (!configurations.TryGetValue(code, out var configuration))
        {
            return null;
        }

        var fixture = fixtures.For(configuration.TenantCode);
        return new CareSource(configuration, fixture, fixture);
    }
}
