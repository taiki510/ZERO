using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Contracts.FhirRead;
using Zero.Kernel.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Tenancy;

namespace Zero.Modules.CareSupport;

/// <summary>連携元の構成（医療機関ごとに1つ。docs/specs/care-followup.md 4.3節）。</summary>
/// <param name="TenantCode">医療機関コード（構成のキー）。</param>
/// <param name="Kind">種類。fixture（架空の連携元）か zero（本体そのもの。#308、fhir-read-api.md 10.1節）。</param>
/// <param name="PatientIdentifierSystem">患者番号の識別子の system。</param>
internal sealed record CareSourceConfiguration(string TenantCode, string Kind, string PatientIdentifierSystem)
{
    /// <summary>
    /// 台帳の登録に関わる入口（確かめ・登録・台帳の検索）で受けた患者の鍵を、連携元の形に直す（docs/specs/care-enrollment.md 7節）。
    /// 本体（zero）の患者番号は、画面では0で埋めて見せるが、番号そのものに先頭の0はない。半角の数字1〜18桁だけを受け、先頭の0を落とす。数字以外・全部0は false。
    /// ほかの種類の連携元では、先頭の0にも意味がありうるので何も直さない。保存した鍵と比べる口（作業への書き込みなど）では使わない。
    /// </summary>
    public bool TryNormalizeKey(SourcePatientKey key, out SourcePatientKey normalized)
    {
        normalized = key;
        if (!string.Equals(Kind, CareSourceConfigurations.ZeroKind, StringComparison.Ordinal))
        {
            return true;
        }

        var digits = key.Value.TrimStart('0');
        return key.Value.Length <= 18 && key.Value.All(char.IsAsciiDigit) && digits.Length > 0 && SourcePatientKey.TryCreate(key.System, digits, out normalized);
    }
}

/// <summary>
/// 連携元の構成を読む（appsettings の CareSupport:Sources:&lt;医療機関コード&gt;:Kind と :PatientIdentifierSystem。4.3節）。
/// ADR-0014 の設定の保存先には入れない（URI は自由入力の文字列で、設定の保存先に入れない値のため）。
/// 種類 fixture は環境が Development か Testing のときだけ選べ、それ以外では起動を止める（4.3節、ADR-0027）。
/// </summary>
internal static class CareSourceConfigurations
{
    public const string Section = "CareSupport:Sources";
    public const string FixtureKind = "fixture";

    /// <summary>本体を連携元にする（本体の標準 API の読みの口から読む。#308、fhir-read-api.md 10.1節）。どの環境でも選べる（架空のデータでない）。</summary>
    public const string ZeroKind = "zero";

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
            if (string.Equals(kind, ZeroKind, StringComparison.Ordinal))
            {
                // 患者番号の system は本体の名前空間に決まる。書かれていて違えば起動を止める（10.1節）。資格情報は要らない（同じプロセス）。
                if (system is not null && !string.Equals(system, ZeroFhirNamespaces.PatientNumber, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"{Section}:<医療機関コード>:PatientIdentifierSystem は、種類 {ZeroKind} では省くか本体の患者番号の名前空間にしてください（docs/specs/fhir-read-api.md 10.1節）。");
                }

                result[source.Key] = new CareSourceConfiguration(source.Key, ZeroKind, ZeroFhirNamespaces.PatientNumber);
                continue;
            }

            if (!string.Equals(kind, FixtureKind, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"{Section}:<医療機関コード>:Kind に使えない種類が設定されています。使えるのは {FixtureKind}（架空の連携元）と {ZeroKind}（本体）です（docs/specs/care-followup.md 4.3節、fhir-read-api.md 10.1節）。");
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
    IReadOnlyDictionary<string, CareSourceConfiguration> configurations, FixtureClinicalSourceStore fixtures, ITenantContext tenant, ITenantDirectory tenants,
    IServiceProvider services)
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

        if (string.Equals(configuration.Kind, CareSourceConfigurations.ZeroKind, StringComparison.Ordinal))
        {
            // 本体の読みの口（内蔵のクライアント zero-care-support に結び付いたもの）。医療機関と職員は口の側が呼んだ側の要求のスコープから読む（fhir-read-api.md 4.2節）。
            var port = services.GetService(typeof(IFhirReadPort)) as IFhirReadPort
                       ?? throw new InvalidOperationException("連携元の種類 zero には、本体の読みの口（FhirApi のモジュール）の登録が要ります。");
            return new CareSource(configuration, Wrap(new FhirRestClinicalSource(port, configuration.PatientIdentifierSystem)), null);
        }

        var fixture = fixtures.For(configuration.TenantCode);
        return new CareSource(configuration, Wrap(fixture), fixture);
    }

    /// <summary>
    /// 連携元の包み（<c>Func&lt;IClinicalSource, IClinicalSource&gt;</c>）が DI にあれば、作った連携元をそれで包む。宿主は登録しない（本番では素通し）。
    /// 試験が、結果を偽る連携元を抽出に差し込み、抽出の側の照らし（fhir-read-batch.md 8.4 の (2)。T-BB8）を確かめるための口。
    /// 包みを登録できるのは同じプロセスの DI の構成だけで、要求の値からは差し込めない。
    /// </summary>
    private IClinicalSource Wrap(IClinicalSource source) =>
        services.GetService(typeof(Func<IClinicalSource, IClinicalSource>)) is Func<IClinicalSource, IClinicalSource> wrap ? wrap(source) : source;
}
