using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Patients;

namespace Zero.SyntheticData;

/// <summary>
/// 生成器の登録者（「架空 データ生成」。docs/specs/synthetic-patients.md 3.2節）。登録の口は登録した職員を <see cref="ICurrentUser.StaffId"/> から取り、
/// 監査は操作した利用者を <see cref="ICurrentUser.UserId"/> から取る。HTTP の外から呼ぶので、生成器が自分の範囲にだけこの実装を置く。
/// </summary>
internal sealed class SyntheticDataActor(UserId user, StaffId staff) : ICurrentUser
{
    public bool IsAuthenticated => true;

    public UserId? UserId => user;

    public StaffId? StaffId => staff;

    public Guid? SessionId => null;
}

/// <summary>生成して登録した結果の人数（患者情報は持たない）。</summary>
internal sealed record SyntheticRunResult(int Registered, int AlreadyRegistered, int Skipped)
{
    public int Total => Registered + AlreadyRegistered + Skipped;
}

/// <summary>
/// 架空患者データを登録の口 <see cref="IPatientRegistrar"/> 経由で入れる（docs/specs/synthetic-patients.md 5.3節）。
/// 運用者の手順（Zero.Api の <c>OperatorCommands</c>）からだけ呼ぶ。本番の構成で止める確かめは呼ぶ側が DB に触れる前に行う（5.4節）。
/// 自分で DI の範囲を組み立てる（Kernel、Audit、登録の口、<see cref="SyntheticDataActor"/>）。Access・Tenancy は参照しない。
/// 出力にも標準のログにも、氏名・カナ・生年月日・住所・電話番号・患者ID・患者番号を出さない。
/// </summary>
internal static class SyntheticPatients
{
    /// <summary>変更の追跡がふくらまないよう、範囲を作り直す件数。</summary>
    private const int ScopeSize = 100;

    public static async Task<SyntheticRunResult> RunAsync(
        string appConnectionString, TenantId tenantId, UserId user, StaffId staff, int seed, int count, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appConnectionString);
        await using var services = BuildServices(appConnectionString, new SyntheticDataActor(user, staff), validateOnBuild: false);
        int registered = 0, already = 0, skipped = 0;
        var batch = new List<SyntheticPatient>(ScopeSize);
        foreach (var patient in SyntheticPatientGenerator.Generate(seed, count))
        {
            batch.Add(patient);
            if (batch.Count == ScopeSize)
            {
                Add(await RegisterBatchAsync(services, tenantId, batch, cancellationToken), ref registered, ref already, ref skipped);
                batch.Clear();
            }
        }

        if (batch.Count > 0)
        {
            Add(await RegisterBatchAsync(services, tenantId, batch, cancellationToken), ref registered, ref already, ref skipped);
        }

        return new SyntheticRunResult(registered, already, skipped);
    }

    /// <summary>生成器と同じ組み立ての容器（試験が、Access の部品を要らずに口を解決できることを確かめる）。</summary>
    internal static ServiceProvider BuildServices(string appConnectionString, ICurrentUser actor, bool validateOnBuild)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = appConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddLogging();
        services.AddAuditModule();
        services.AddPatientRegistrar();
        services.AddScoped(_ => actor);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = validateOnBuild });
    }

    private static void Add(SyntheticRunResult part, ref int registered, ref int already, ref int skipped)
    {
        registered += part.Registered;
        already += part.AlreadyRegistered;
        skipped += part.Skipped;
    }

    private static async Task<SyntheticRunResult> RegisterBatchAsync(
        ServiceProvider services, TenantId tenantId, List<SyntheticPatient> batch, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenantId, cancellationToken);
        var registrar = scope.ServiceProvider.GetRequiredService<IPatientRegistrar>();
        int registered = 0, already = 0, skipped = 0;
        foreach (var patient in batch)
        {
            // 候補がいたときは「別人として登録」を送らずに飛ばす（候補を見ずに「見せた候補」の記録を作らない。5.3節）。
            var result = await registrar.RegisterAsync(patient.RequestId, patient.Input, decision: null, cancellationToken);
            switch (result.Kind)
            {
                case PatientRegistrationKind.Registered:
                    registered++;
                    break;
                case PatientRegistrationKind.AlreadyRegistered:
                    already++;
                    break;
                case PatientRegistrationKind.DuplicateCandidates:
                case PatientRegistrationKind.RequestIdReused:
                    skipped++;
                    break;
                default:
                    // 生成器の規則が登録の入力の検査と食い違っている（試験 T2 が落ちるはずの誤り）。値は出さない。
                    throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"生成した {patient.Index} 件目が登録の入力の検査を通りません。"));
            }
        }

        return new SyntheticRunResult(registered, already, skipped);
    }
}
