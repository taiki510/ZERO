using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Fhir;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Records;
using Zero.Modules.Tenancy;
using C = Zero.Modules.FhirApi.Interchange.FhirInterchangeConstants;

namespace Zero.Modules.FhirApi.Interchange;

/// <summary>
/// 運用者の手順 <c>--export-fhir &lt;医療機関コード&gt; &lt;書き出し先のフォルダ&gt;</c> の本体（#307、docs/specs/fhir-interchange.md 6節、ADR-0040）。
/// 1つの医療機関の全患者を、患者ごとの FHIR の Bundle に書き出す。医療機関の書き出し（tenant-export.md 3.1・6.1節）と同じ守りにする：
/// 自分だけの DI の容器（往復変換の読みの口はここにだけ登録する。サーバーの容器は使わない）、読み取りだけ・一貫した時点の作業の単位、
/// 同じ親のフォルダの一時フォルダ（0700・ファイルは 0600）に書いて最後に名前を変える、書き出したものをその場で読み直して元と比べる、別のトランザクションで監査に残す。
/// 呼んでよいのは Zero.Api の OperatorCommands だけ（HTTP の口から全患者の書き出しを起動させない。T-U3 の (f)）。
/// 出力は件数・書き出しID・規則の符号・患者ID（内部のID）だけで、氏名などの値は出さない。
/// </summary>
public static class FhirExport
{
    /// <summary>書き出しのページの大きさ（患者の数）。</summary>
    private const int PageSize = 100;

    private static readonly JsonSerializerOptions SummaryJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    /// <summary>書き出す。終了コード（0 は成功）を返す。</summary>
    public static async Task<int> RunAsync(IConfiguration configuration, string tenantCodeText, string destinationText, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(output);
        var owner = Required(configuration, "ZeroMigration");
        var app = Required(configuration, "Zero");
        var code = TenantCode.Parse(tenantCodeText);
        var destination = Path.GetFullPath(destinationText);
        if (File.Exists(destination) || (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any()))
        {
            await output.WriteLineAsync("書き出し先は、空のフォルダか、まだないフォルダにしてください（何も書いていません）。");
            return 1;
        }

        var parent = Path.GetDirectoryName(destination);
        if (parent is null || !Directory.Exists(parent))
        {
            await output.WriteLineAsync("書き出し先の親のフォルダがありません（何も書いていません）。");
            return 1;
        }

        var tenant = await TenancyModule.FindTenantAsync(owner, code, cancellationToken);
        if (tenant is not { IsActive: true })
        {
            await output.WriteLineAsync("その医療機関コードの有効な医療機関は見つかりません（何も書いていません）。");
            return 1;
        }

        var name = Path.GetFileName(destination);
        foreach (var stale in Directory.EnumerateDirectories(parent, $".{name}.fhir-export-tmp-*"))
        {
            Directory.Delete(stale, recursive: true); // 前の書き出しの途中で残った一時フォルダ
        }

        var temporary = Path.Combine(parent, $".{name}.fhir-export-tmp-{Guid.NewGuid():N}");
        PortableFolderWriter.CreateOwnerOnlyDirectory(temporary);
        PortableFolderWriter.CreateOwnerOnlyDirectory(Path.Combine(temporary, "bundles"));
        PortableFolderWriter.CreateOwnerOnlyDirectory(Path.Combine(temporary, "definitions"));
        var exportId = Guid.NewGuid();
        var timestamp = DateTimeOffset.UtcNow;
        var counts = new Counts();
        try
        {
            await using var services = BuildServices(app);
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant.Id, cancellationToken);
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var patientReads = scope.ServiceProvider.GetRequiredService<IFhirInterchangePatientReads>();
            var recordReads = scope.ServiceProvider.GetRequiredService<IFhirInterchangeRecordReads>();

            // 全患者を同じ時点で読む（REPEATABLE READ・読み取りだけ。6節の2）。
            await unitOfWork.BeginReadOnlySnapshotAsync(cancellationToken);
            PatientId? after = null;
            while (true)
            {
                var page = await patientReads.ListPatientIdsAsync(after, PageSize, cancellationToken);
                if (page.Count == 0)
                {
                    break;
                }

                foreach (var id in page)
                {
                    var patient = await patientReads.GetAsync(id, cancellationToken)
                                  ?? throw new InvalidOperationException("一覧にあった患者を読めませんでした。");
                    var records = await recordReads.ListForPatientAsync(id, cancellationToken);
                    var json = FhirInterchangeWriter.Serialize(FhirInterchangeWriter.ToBundle(patient, records, timestamp));

                    // その場で読み直して元と比べる。1件でも食い違えば失敗にする（食い違う書き出しを渡さない。6節の4）。
                    var read = FhirInterchangeReader.Read(json);
                    var differences = read.Problems.Select(p => p.Rule).Concat(FhirInterchangeComparer.Differences(patient, records, read)).Distinct().ToList();
                    if (differences.Count > 0)
                    {
                        await unitOfWork.RollbackAsync(CancellationToken.None);
                        TryDelete(temporary);
                        await output.WriteLineAsync($"書き出した患者 {id} の Bundle が読み直しで元と一致しませんでした（規則 {string.Join(", ", differences)}）。何も書き出していません。");
                        return 1;
                    }

                    await WriteOwnerOnlyAsync(Path.Combine(temporary, "bundles", $"{id.Value:D}.json"), json, cancellationToken);
                    counts.Add(patient, records);
                }

                after = page[^1];
            }

            await unitOfWork.RollbackAsync(cancellationToken);

            foreach (var (fileName, definition) in OwnDefinitions.LoadJson())
            {
                await WriteOwnerOnlyAsync(Path.Combine(temporary, "definitions", fileName), definition, cancellationToken);
            }

            await WriteOwnerOnlyAsync(Path.Combine(temporary, "summary.json"), Summary(exportId, timestamp, counts), cancellationToken);

            // 別のトランザクションで「FHIR で書き出した」を監査に残す。残せなければ一時フォルダを消して失敗にする（記録のない持ち出しを作らない。6節の5）。
            await unitOfWork.BeginAsync(cancellationToken);
            scope.ServiceProvider.GetRequiredService<IAuditRecorder>().Record(new AuditEvent(AuditAction.FhirExport, AuditOutcome.Succeeded)
            {
                Target = new AuditTarget(AuditTargetType.FhirExport, AuditTargetId.From(exportId)),
            });
            await unitOfWork.CommitAsync(cancellationToken);

            if (Directory.Exists(destination))
            {
                Directory.Delete(destination); // 空のフォルダ（上で確かめた）。名前を変えるために消す
            }

            Directory.Move(temporary, destination);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }

        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"FHIR で書き出しました。書き出しID {exportId}。患者 {counts.Patients} 人、Patient {counts.PatientResources} 件、Provenance {counts.Provenances} 件、DocumentReference {counts.DocumentReferences} 件。"));
        await output.WriteLineAsync("書き出したフォルダには全患者の情報が入っています。所有者だけが読めるフォルダにしてあります。患者ごとの Bundle を切り出して他所に渡さないでください（fhir-interchange.md 10節）。");
        return 0;
    }

    private sealed class Counts
    {
        public int Patients { get; private set; }

        public int PatientResources { get; private set; }

        public int Provenances { get; private set; }

        public int DocumentReferences { get; private set; }

        public void Add(PatientInterchangeSnapshot patient, IReadOnlyList<RecordInterchangeSnapshot> records)
        {
            Patients++;
            PatientResources += patient.Versions.Count;
            DocumentReferences += records.Sum(r => r.Versions.Count);
            Provenances += patient.Versions.Count + records.Sum(r => r.Versions.Count + (r.Voiding is null ? 0 : 1));
        }
    }

    private static string Summary(Guid exportId, DateTimeOffset timestamp, Counts counts)
    {
        var summary = new JsonObject
        {
            ["exportId"] = exportId.ToString("D"),
            ["exportedAt"] = timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture),
            ["canonicalBase"] = ZeroFhirCanonical.Base,
            ["fhirVersion"] = C.FhirVersion,
            ["jpCoreVersion"] = C.JpCoreVersion,
            ["counts"] = new JsonObject
            {
                ["patients"] = counts.Patients,
                ["patientResources"] = counts.PatientResources,
                ["provenances"] = counts.Provenances,
                ["documentReferences"] = counts.DocumentReferences,
            },
            ["receiverNotice"] = OwnDefinitions.ReceiverNotice,
        };
        return summary.ToJsonString(SummaryJson);
    }

    private static ServiceProvider BuildServices(string appConnectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = appConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddLogging();
        services.AddAuditModule(); // 書き出しの記録（操作した者は system）
        services.AddPatientsFhirInterchange();
        services.AddRecordsFhirInterchange();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static async Task WriteOwnerOnlyAsync(string path, string text, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using var stream = new FileStream(path, options);
        await stream.WriteAsync(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text), cancellationToken);
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Required(IConfiguration configuration, string name) =>
        configuration.GetConnectionString(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"接続文字列 ConnectionStrings:{name} が設定されていません。");
}
