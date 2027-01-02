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

/// <summary>
/// 生成して登録した結果の人数（患者情報は持たない）。患者は <see cref="Registered"/>・<see cref="AlreadyRegistered"/>・<see cref="Skipped"/>、
/// 保険・アレルギーは件数で、入れた・すでにあった・入れられなかったに分ける。
/// </summary>
internal sealed record SyntheticRunResult(
    int Registered, int AlreadyRegistered, int Skipped,
    int InsurancesRecorded = 0, int InsurancesAlready = 0, int InsurancesSkipped = 0,
    int AllergiesCreated = 0, int AllergiesAlready = 0, int AllergiesSkipped = 0)
{
    public int Total => Registered + AlreadyRegistered + Skipped;

    public int BackgroundSkipped => InsurancesSkipped + AllergiesSkipped;

    /// <summary>この回で新しく書いた保険・アレルギーの件数。</summary>
    public int BackgroundWritten => InsurancesRecorded + AllergiesCreated;

    public SyntheticRunResult Plus(SyntheticRunResult other) => new(
        Registered + other.Registered, AlreadyRegistered + other.AlreadyRegistered, Skipped + other.Skipped,
        InsurancesRecorded + other.InsurancesRecorded, InsurancesAlready + other.InsurancesAlready, InsurancesSkipped + other.InsurancesSkipped,
        AllergiesCreated + other.AllergiesCreated, AllergiesAlready + other.AllergiesAlready, AllergiesSkipped + other.AllergiesSkipped);
}

/// <summary>
/// 架空患者データを公開の口（<see cref="IPatientRegistrar"/>・<see cref="IPatientInsuranceRecorder"/>・<see cref="IPatientAllergyRecorder"/>）経由で入れる
/// （docs/specs/synthetic-patients.md 5.3節・8節）。運用者の手順（Zero.Api の <c>OperatorCommands</c>）からだけ呼ぶ。
/// 本番の構成で止める確かめは呼ぶ側が DB に触れる前に行う（5.4節）。自分で DI の範囲を組み立てる（Kernel、Audit、登録の口、<see cref="SyntheticDataActor"/>）。
/// Access・Tenancy は参照しない。出力にも標準のログにも、氏名・カナ・生年月日・住所・電話番号・保険の番号・アレルギーの原因・患者ID・患者番号を出さない。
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
        var total = new SyntheticRunResult(0, 0, 0);
        var batch = new List<SyntheticPatient>(ScopeSize);
        foreach (var patient in SyntheticPatientGenerator.Generate(seed, count))
        {
            batch.Add(patient);
            if (batch.Count == ScopeSize)
            {
                total = total.Plus(await RegisterBatchAsync(services, tenantId, seed, batch, cancellationToken));
                batch.Clear();
            }
        }

        if (batch.Count > 0)
        {
            total = total.Plus(await RegisterBatchAsync(services, tenantId, seed, batch, cancellationToken));
        }

        return total;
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

    private static async Task<SyntheticRunResult> RegisterBatchAsync(
        ServiceProvider services, TenantId tenantId, int seed, List<SyntheticPatient> batch, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenantId, cancellationToken);
        var registrar = scope.ServiceProvider.GetRequiredService<IPatientRegistrar>();
        var insurances = scope.ServiceProvider.GetRequiredService<IPatientInsuranceRecorder>();
        var allergies = scope.ServiceProvider.GetRequiredService<IPatientAllergyRecorder>();
        var total = new SyntheticRunResult(0, 0, 0);
        foreach (var patient in batch)
        {
            // 候補がいたときは「別人として登録」を送らずに飛ばす（候補を見ずに「見せた候補」の記録を作らない。5.3節）。
            var result = await registrar.RegisterAsync(patient.RequestId, patient.Input, decision: null, cancellationToken);
            switch (result.Kind)
            {
                case PatientRegistrationKind.Registered:
                    total = total.Plus(new SyntheticRunResult(1, 0, 0));
                    break;
                case PatientRegistrationKind.AlreadyRegistered:
                    total = total.Plus(new SyntheticRunResult(0, 1, 0));
                    break;
                case PatientRegistrationKind.DuplicateCandidates:
                case PatientRegistrationKind.RequestIdReused:
                    total = total.Plus(new SyntheticRunResult(0, 0, 1));
                    continue; // 患者が入っていないので、保険・アレルギーも付けない
                case PatientRegistrationKind.PatientNumberNotConfirmed:
                    throw new InvalidOperationException("この医療機関では、患者番号の確かめが終わっていないため、患者を登録できません（戻した環境か、取り込んだ医療機関です）。--confirm-patient-number で開けてから使ってください。");
                default:
                    // 生成器の規則が登録の入力の検査と食い違っている（試験 T2 が落ちるはずの誤り）。値は出さない。
                    throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"生成した {patient.Index} 件目が登録の入力の検査を通りません。"));
            }

            total = total.Plus(await RecordBackgroundAsync(insurances, allergies, result.PatientId!.Value, SyntheticBackgroundGenerator.For(seed, patient.Index), cancellationToken));
        }

        return total;
    }

    /// <summary>患者1人の保険・アレルギーを公開の口で記録する。同じ種でもう一度流したときは、同じ識別子・同じ中身で「すでにあった」になる。</summary>
    private static async Task<SyntheticRunResult> RecordBackgroundAsync(
        IPatientInsuranceRecorder insurances, IPatientAllergyRecorder allergies, PatientId patient, SyntheticBackground background, CancellationToken cancellationToken)
    {
        int insRecorded = 0, insAlready = 0, insSkipped = 0, allCreated = 0, allAlready = 0, allSkipped = 0;
        foreach (var insurance in background.Insurances)
        {
            var result = await insurances.RecordAsync(patient, insurance.RequestId, insurance.Input, cancellationToken);
            switch (result.Kind)
            {
                case PatientInsuranceRecordKind.Recorded:
                    insRecorded++;
                    break;
                case PatientInsuranceRecordKind.AlreadyRecorded:
                    insAlready++;
                    break;
                case PatientInsuranceRecordKind.Duplicate:
                case PatientInsuranceRecordKind.RequestIdReused:
                    insSkipped++;
                    break;
                default:
                    // 生成器の規則が入力の検査と食い違っている（試験が落ちるはずの誤り）。値は出さない。
                    throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"生成した {background.Index} 件目の保険が記録の口で受け付けられません（{result.Kind}）。"));
            }
        }

        foreach (var allergy in background.Allergies)
        {
            var result = await allergies.CreateAsync(patient, allergy.RequestId, allergy.Input, cancellationToken);
            switch (result.Kind)
            {
                case PatientAllergyCreateKind.Created:
                    allCreated++;
                    break;
                case PatientAllergyCreateKind.AlreadyCreated:
                    allAlready++;
                    break;
                case PatientAllergyCreateKind.RequestIdReused:
                    allSkipped++;
                    break;
                default:
                    throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"生成した {background.Index} 件目のアレルギーが記録の口で受け付けられません（{result.Kind}）。"));
            }
        }

        return new SyntheticRunResult(0, 0, 0, insRecorded, insAlready, insSkipped, allCreated, allAlready, allSkipped);
    }
}
