using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Patients;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Patients;
using Zero.SyntheticData;

namespace Zero.Api.Tests.SyntheticData;

/// <summary>
/// 保険・アレルギーの記録の公開の口と、生成器がそれを使うことの試験（docs/specs/synthetic-patients.md 8節 SD-2、#91 の受入条件2・4）。
/// 口の確かめは HTTP の記録と同じ処理を共有するので、既存の保険・アレルギーの API の試験（変えない）が振る舞いの根拠になる。
/// </summary>
public sealed class SyntheticBackgroundDatabaseTests : PatientsTestBase
{
    private const string Generate = DevelopmentSeed.GenerateCommand;
    private const int Seed = 7;
    private const int Count = 60;

    private async Task<(int? Exit, string Output)> RunAsync(params string[] args)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ZeroMigration"] = Root.Database.OwnerConnectionString,
            ["ConnectionStrings:Zero"] = Root.Database.ConnectionString,
        }).Build();
        var output = new StringWriter();
        var exit = await OperatorCommands.TryRunAsync(args, config, TestHostEnvironment.Testing, TextReader.Null, output, Ct);
        return (exit, output.ToString());
    }

    private async Task<long> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static (int Insurances, int Medical, int Public, int Allergies) Expected()
    {
        var all = Enumerable.Range(0, Count).Select(i => SyntheticBackgroundGenerator.For(Seed, i)).ToList();
        return (all.Sum(b => b.Insurances.Count), all.Sum(b => b.Insurances.Count(i => i.Input.Kind == InsuranceKind.Medical)),
            all.Sum(b => b.Insurances.Count(i => i.Input.Kind == InsuranceKind.PublicExpense)), all.Sum(b => b.Allergies.Count));
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public async Task Issue91_AC2_SD2_generate_records_insurances_and_allergies_through_the_ports_and_a_second_run_adds_none()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var expected = Expected();
        Assert.True(expected.Medical > 0 && expected.Public > 0 && expected.Allergies > 0, "60人の中に、主保険・公費・アレルギーがそれぞれ1件以上ある種を使う");

        var (exit, output) = await RunAsync(Generate, "kakuu-01", Count.ToString(System.Globalization.CultureInfo.InvariantCulture), Seed.ToString(System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(0, exit);
        Assert.Contains($"保険：入れた {expected.Insurances} 件、すでにあった 0 件、入れられなかった 0 件", output, StringComparison.Ordinal);
        Assert.Contains($"アレルギー：入れた {expected.Allergies} 件、すでにあった 0 件、入れられなかった 0 件", output, StringComparison.Ordinal);
        Assert.Equal(expected.Insurances, await CountRowsAsync("patients.insurance", tenant));
        Assert.Equal(expected.Insurances, await CountRowsAsync("patients.insurance_version", tenant));
        Assert.Equal(expected.Medical, await ScalarAsync("SELECT count(*) FROM patients.insurance WHERE tenant_id = @t AND kind = 'medical'", ("t", tenant.Id)));
        Assert.Equal(expected.Allergies, await CountRowsAsync("patients.background_entry", tenant));
        Assert.Equal(expected.Allergies, await CountRowsAsync("patients.allergy_entry_version", tenant));
        Assert.Equal(expected.Insurances, await CountAuditAsync(tenant, "patient.insurance_recorded", null));
        Assert.Equal(expected.Allergies, await CountAuditAsync(tenant, "patient.background_entry_created", null));

        // 値は架空の形（保険者番号・公費負担者番号の都道府県に当たる桁は 00、原因は「架空」で始まる）。
        Assert.Equal(0, await ScalarAsync(
            "SELECT count(*) FROM patients.insurance_version WHERE tenant_id = @t AND ((insurer_number IS NOT NULL AND substr(insurer_number, 3, 2) <> '00') OR (payer_number IS NOT NULL AND substr(payer_number, 3, 2) <> '00'))",
            ("t", tenant.Id)));
        Assert.Equal(0, await ScalarAsync("SELECT count(*) FROM patients.allergy_entry_version WHERE tenant_id = @t AND cause NOT LIKE '架空%'", ("t", tenant.Id)));

        // 記録した職員は「架空 データ生成」（患者の登録と同じ職員）。
        Assert.Equal(0, await ScalarAsync(
            "SELECT count(*) FROM patients.insurance_version v JOIN patients.patient p ON p.id = v.patient_id AND p.tenant_id = v.tenant_id WHERE v.tenant_id = @t AND v.recorded_by <> p.registered_by",
            ("t", tenant.Id)));

        // 出力に保険の番号・原因・患者情報を出さない。
        foreach (var forbidden in new[] { "カクウ", "架空県", "000-", "架空薬", "架空食品", "架空物質" })
        {
            Assert.DoesNotContain(forbidden, output, StringComparison.Ordinal);
        }

        var audits = await CountAuditAsync(tenant, "patient.insurance_recorded", null);
        var (exitAgain, outputAgain) = await RunAsync(Generate, "kakuu-01", Count.ToString(System.Globalization.CultureInfo.InvariantCulture), Seed.ToString(System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(0, exitAgain);
        Assert.Contains($"保険：入れた 0 件、すでにあった {expected.Insurances} 件、入れられなかった 0 件", outputAgain, StringComparison.Ordinal);
        Assert.Contains($"アレルギー：入れた 0 件、すでにあった {expected.Allergies} 件、入れられなかった 0 件", outputAgain, StringComparison.Ordinal);
        Assert.Equal(expected.Insurances, await CountRowsAsync("patients.insurance", tenant));
        Assert.Equal(expected.Allergies, await CountRowsAsync("patients.background_entry", tenant));
        Assert.Equal(audits, await CountAuditAsync(tenant, "patient.insurance_recorded", null)); // 二重送信の扱いで監査も増えない
    }

    [Fact]
    [Trait("Req", "#91-AC2")]
    public async Task Issue91_AC2_SD2_patients_registered_before_get_their_insurances_and_allergies_added_by_a_later_run_with_the_same_seed()
    {
        // SD-1 の版で入れた患者だけの DB に、同じ種でもう一度流すと、患者は増えず、保険・アレルギーだけが付く（基本情報の流れと別の流れで作るため）。
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var generator = await DevelopmentSeed.EnsureGeneratorAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), Ct);
        await using (var services = SyntheticPatients.BuildServices(Root.Database.ConnectionString, new SyntheticDataActor(generator.User, generator.Staff), validateOnBuild: true))
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
            var registrar = scope.ServiceProvider.GetRequiredService<IPatientRegistrar>();
            foreach (var p in SyntheticPatientGenerator.Generate(Seed, 10))
            {
                Assert.Equal(PatientRegistrationKind.Registered, (await registrar.RegisterAsync(p.RequestId, p.Input, null, Ct)).Kind);
            }
        }

        Assert.Equal(0, await CountRowsAsync("patients.insurance", tenant));

        var (exit, output) = await RunAsync(Generate, "kakuu-01", "10", Seed.ToString(System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(0, exit);
        Assert.Contains("入れた 0 人、すでにあった 10 人、入れられなかった 0 人", output, StringComparison.Ordinal);
        Assert.Equal(10, await CountRowsAsync("patients.patient", tenant));
        var expected = Enumerable.Range(0, 10).Sum(i => SyntheticBackgroundGenerator.For(Seed, i).Insurances.Count);
        Assert.Equal(expected, await CountRowsAsync("patients.insurance", tenant));
    }

    private sealed record Ports(IPatientRegistrar Registrar, IPatientInsuranceRecorder Insurance, IPatientAllergyRecorder Allergy, IUnitOfWork Unit);

    private async Task<T> WithPortsAsync<T>(TestTenant tenant, Func<Ports, Task<T>> body)
    {
        var generator = await DevelopmentSeed.EnsureGeneratorAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), Ct);
        await using var services = SyntheticPatients.BuildServices(Root.Database.ConnectionString, new SyntheticDataActor(generator.User, generator.Staff), validateOnBuild: true);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
        var p = scope.ServiceProvider;
        return await body(new Ports(p.GetRequiredService<IPatientRegistrar>(), p.GetRequiredService<IPatientInsuranceRecorder>(), p.GetRequiredService<IPatientAllergyRecorder>(), p.GetRequiredService<IUnitOfWork>()));
    }

    private static NewInsurance Medical(string insurer = "06000003", string number = "123") => new()
    {
        Kind = InsuranceKind.Medical,
        InsurerNumber = new InsurerNumber(insurer),
        InsuredSymbol = "カクウ01",
        InsuredNumber = number,
        InsuredRelationship = InsuredRelationship.Insured,
    };

    private static async Task<PatientId> RegisterAsync(Ports ports, CancellationToken ct)
    {
        var p = SyntheticPatientGenerator.Generate(1, 1).Single();
        return (await ports.Registrar.RegisterAsync(p.RequestId, p.Input, null, ct)).PatientId!.Value;
    }

    [Fact]
    [Trait("Req", "#91-AC4")]
    public async Task Issue91_AC4_SD2_the_insurance_port_checks_input_duplicates_and_request_ids_like_the_api()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await WithPortsAsync(tenant, async ports =>
        {
            var patient = await RegisterAsync(ports, Ct);
            var id = new InsuranceRequestId(Guid.NewGuid());

            var recorded = await ports.Insurance.RecordAsync(patient, id, Medical(), Ct);
            Assert.Equal(PatientInsuranceRecordKind.Recorded, recorded.Kind);
            Assert.Equal(1, recorded.Version);
            Assert.False(ports.Unit.IsActive); // 口が自分で終える

            // 二重送信：同じ識別子・同じ中身は同じ件を返し、増えない。
            var again = await ports.Insurance.RecordAsync(patient, id, Medical(), Ct);
            Assert.Equal(PatientInsuranceRecordKind.AlreadyRecorded, again.Kind);
            Assert.Equal(recorded.InsuranceId, again.InsuranceId);

            // 識別子の使い回し：同じ識別子で違う中身。
            Assert.Equal(PatientInsuranceRecordKind.RequestIdReused, (await ports.Insurance.RecordAsync(patient, id, Medical(number: "999"), Ct)).Kind);

            // 同じ番号の有効な保険が既にある。
            var duplicate = await ports.Insurance.RecordAsync(patient, new InsuranceRequestId(Guid.NewGuid()), Medical(), Ct);
            Assert.Equal(PatientInsuranceRecordKind.Duplicate, duplicate.Kind);
            Assert.Equal(recorded.InsuranceId, duplicate.InsuranceId);

            // 入力の検査（API と同じ）：主保険に公費の項目、被保険者証の番号がない、期間の前後。
            var invalid = await ports.Insurance.RecordAsync(patient, new InsuranceRequestId(Guid.NewGuid()), new NewInsurance
            {
                Kind = InsuranceKind.Medical,
                InsurerNumber = new InsurerNumber("06000003"),
                PayerNumber = new PublicExpensePayerNumber("54000004"),
                InsuredRelationship = InsuredRelationship.Dependent,
                ValidFrom = new DateOnly(2025, 5, 1),
                ValidTo = new DateOnly(2025, 4, 1),
            }, Ct);
            Assert.Equal(PatientInsuranceRecordKind.Invalid, invalid.Kind);
            Assert.Contains("payerNumber", invalid.Errors!.Keys);
            Assert.Contains("insuredNumber", invalid.Errors.Keys);
            Assert.Contains("validTo", invalid.Errors.Keys);

            // 患者がいない（別の医療機関の患者を含む）。
            Assert.Equal(PatientInsuranceRecordKind.PatientNotFound, (await ports.Insurance.RecordAsync(PatientId.New(), new InsuranceRequestId(Guid.NewGuid()), Medical("01000001", "5"), Ct)).Kind);

            // 公費
            var publicExpense = await ports.Insurance.RecordAsync(patient, new InsuranceRequestId(Guid.NewGuid()), new NewInsurance
            {
                Kind = InsuranceKind.PublicExpense,
                PayerNumber = new PublicExpensePayerNumber("54000004"),
                RecipientNumber = new PublicExpenseRecipientNumber("0000001"),
            }, Ct);
            Assert.Equal(PatientInsuranceRecordKind.Recorded, publicExpense.Kind);
            Assert.DoesNotContain("0000001", publicExpense.ToString(), StringComparison.Ordinal); // 番号を文字列に出さない
            return 0;
        });

        Assert.Equal(2, await CountRowsAsync("patients.insurance", tenant));
        Assert.Equal(2, await CountAuditAsync(tenant, "patient.insurance_recorded", null));
    }

    [Fact]
    [Trait("Req", "#91-AC4")]
    public async Task Issue91_AC4_SD2_the_allergy_port_checks_input_and_request_ids_like_the_api_and_keeps_one_ledger_row_per_entry()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await WithPortsAsync(tenant, async ports =>
        {
            var patient = await RegisterAsync(ports, Ct);
            var id = new BackgroundRequestId(Guid.NewGuid());
            var drug = new NewAllergy { Category = AllergyCategory.Drug, Cause = "架空薬A", Symptom = "発疹" };

            var created = await ports.Allergy.CreateAsync(patient, id, drug, Ct);
            Assert.Equal(PatientAllergyCreateKind.Created, created.Kind);
            Assert.Equal(1, created.Version);
            Assert.False(ports.Unit.IsActive);

            var again = await ports.Allergy.CreateAsync(patient, id, drug, Ct);
            Assert.Equal(PatientAllergyCreateKind.AlreadyCreated, again.Kind);
            Assert.Equal(created.EntryId, again.EntryId);

            Assert.Equal(PatientAllergyCreateKind.RequestIdReused, (await ports.Allergy.CreateAsync(patient, id, drug with { Cause = "架空薬B" }, Ct)).Kind);
            Assert.Equal(PatientAllergyCreateKind.RequestIdReused, (await ports.Allergy.CreateAsync(patient, id, drug with { Category = AllergyCategory.Food }, Ct)).Kind);

            var empty = await ports.Allergy.CreateAsync(patient, new BackgroundRequestId(Guid.NewGuid()), drug with { Cause = "  " }, Ct);
            Assert.Equal(PatientAllergyCreateKind.Invalid, empty.Kind);
            Assert.Contains("cause", empty.Errors!.Keys);
            var tooLong = await ports.Allergy.CreateAsync(patient, new BackgroundRequestId(Guid.NewGuid()), drug with { Cause = new string('あ', 201) }, Ct);
            Assert.Equal(PatientAllergyCreateKind.Invalid, tooLong.Kind);

            Assert.Equal(PatientAllergyCreateKind.PatientNotFound, (await ports.Allergy.CreateAsync(PatientId.New(), new BackgroundRequestId(Guid.NewGuid()), drug, Ct)).Kind);

            // 分類ごとの台帳：食物と薬は別の台帳で、それぞれ1件目。
            var food = await ports.Allergy.CreateAsync(patient, new BackgroundRequestId(Guid.NewGuid()), new NewAllergy { Category = AllergyCategory.Food, Cause = "架空食品A" }, Ct);
            Assert.Equal(PatientAllergyCreateKind.Created, food.Kind);
            Assert.DoesNotContain("架空食品A", food.ToString(), StringComparison.Ordinal);
            return 0;
        });

        Assert.Equal(2, await CountRowsAsync("patients.background_entry", tenant));
        Assert.Equal(2, await CountRowsAsync("patients.background_section_event", tenant));
        Assert.Equal(2, await CountAuditAsync(tenant, "patient.background_entry_created", null));
    }

    [Fact]
    [Trait("Req", "#91-AC4")]
    public async Task Issue91_AC4_SD2_the_ports_refuse_to_run_inside_an_open_transaction_and_without_a_staff_member()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await WithPortsAsync(tenant, async ports =>
        {
            var patient = await RegisterAsync(ports, Ct);
            await ports.Unit.BeginAsync(Ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => ports.Insurance.RecordAsync(patient, new InsuranceRequestId(Guid.NewGuid()), Medical(), Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => ports.Allergy.CreateAsync(patient, new BackgroundRequestId(Guid.NewGuid()), new NewAllergy { Category = AllergyCategory.Drug, Cause = "架空薬A" }, Ct));
            await ports.Unit.RollbackAsync(Ct);
            return 0;
        });

        Assert.Throws<ArgumentException>(() => new InsuranceRequestId(Guid.Empty));
        Assert.Throws<ArgumentException>(() => new BackgroundRequestId(Guid.Empty));

        var generator = await DevelopmentSeed.EnsureGeneratorAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), Ct);
        await using var services = SyntheticPatients.BuildServices(Root.Database.ConnectionString, new NoStaffActor(generator.User), validateOnBuild: false);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IPatientInsuranceRecorder>().RecordAsync(PatientId.New(), new InsuranceRequestId(Guid.NewGuid()), Medical(), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IPatientAllergyRecorder>().CreateAsync(PatientId.New(), new BackgroundRequestId(Guid.NewGuid()), new NewAllergy { Category = AllergyCategory.Drug, Cause = "架空薬A" }, Ct));
    }

    private sealed class NoStaffActor(UserId user) : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public UserId? UserId => user;

        public StaffId? StaffId => null;

        public Guid? SessionId => null;
    }
}
