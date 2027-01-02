using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.BillingLink;
using Zero.Modules.CareSupport;
using Zero.Modules.Documents;
using Zero.Modules.Orders;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;
using Zero.Modules.Tenancy;

namespace Zero.Api;

/// <summary>
/// 医療機関単位の書き出しと取り込みの運用者の手順（docs/specs/tenant-export.md 3.1節・6節、ADR-0028）。HTTP の API と画面は作らない。
/// 各モジュールの書き出し・取り込みの口（<see cref="ITenantPortableSection"/>）を依存の順に呼ぶ。読み書きは実行用の利用者（ConnectionStrings:Zero）で
/// 作業の単位を通して行い（行単位のセキュリティの内側）、医療機関の作成・有効化だけを移行用の利用者（ConnectionStrings:ZeroMigration）で行う。
/// 出力には件数・書き出しID・ハッシュ値・拒んだ理由（ファイル・行・項目・規則）だけを出し、患者の情報を出さない。
/// </summary>
internal static class TenantPortabilityCommands
{
    public const int FormatVersion = PortableFolderReader.CurrentVersion;

    /// <summary>
    /// 呼ぶ順（ADR-0023 の依存の向き。監査の記録庫は最後）。Tenancy は目録に書く。会計連携は Reception・Records を参照するので、その後（tenant-export.md 14.3）。
    /// 処方（Orders）は Records の後、会計連携の前（会計連携は Orders の公開の口で処方の版を確かめる。15.3）。
    /// 診療支援層（care）は職員（Access）のほかに依存しないが、本体の診療の部分をすべて入れた後に置く（失敗の出力が本体の規則を先に出す。17.3）。
    /// </summary>
    private static readonly string[] SectionOrder = ["access", "patients", "reception", "records", "orders", "documents", "billing_link", "care", "audit"];

    private static readonly string[] MigrationSchemas = ["tenancy", "access", "patients", "reception", "records", "orders", "documents", "billing_link", "care", "audit"];

    // ---- 書き出し（6.1節） ----

    public static async Task<int> ExportAsync(IConfiguration configuration, string tenantCodeText, string destinationText, TextWriter output, CancellationToken cancellationToken)
    {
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

        // 書き出し先と同じ親のフォルダの一時フォルダに書き、最後に名前を変える（6.1節の3・5）。前の書き出しの途中で残った一時フォルダは消す（10節）。
        var name = Path.GetFileName(destination);
        foreach (var stale in Directory.EnumerateDirectories(parent, $".{name}.export-tmp-*"))
        {
            Directory.Delete(stale, recursive: true);
        }

        var temporary = Path.Combine(parent, $".{name}.export-tmp-{Guid.NewGuid():N}");
        PortableFolderWriter.CreateOwnerOnlyDirectory(temporary);
        var exportId = Guid.NewGuid();
        PortableFolderWriter writer;
        try
        {
            await using var services = BuildServices(app, configuration);
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant.Id, cancellationToken);
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            writer = new PortableFolderWriter(temporary);

            // 全部の項目の種類を同じ時点で読む（REPEATABLE READ・読み取りだけ。6.1節の2）。
            await unitOfWork.BeginReadOnlySnapshotAsync(cancellationToken);
            foreach (var section in Sections(scope.ServiceProvider))
            {
                await section.ExportAsync(writer, cancellationToken);
            }

            await unitOfWork.RollbackAsync(cancellationToken);
            var manifest = Manifest(exportId, tenant, Sections(scope.ServiceProvider), writer, await MigrationsAsync(owner, cancellationToken));
            await writer.WriteManifestAsync(manifest, cancellationToken);

            // 別のトランザクションで「書き出した」を監査に残す。残せなければ一時フォルダを消して失敗にする（記録のない持ち出しを作らない。6.1節の4）。
            await unitOfWork.BeginAsync(cancellationToken);
            scope.ServiceProvider.GetRequiredService<IAuditRecorder>().Record(new AuditEvent(AuditAction.TenantExport, AuditOutcome.Succeeded)
            {
                Target = new AuditTarget(AuditTargetType.TenantExport, AuditTargetId.From(exportId)),
            });
            await unitOfWork.CommitAsync(cancellationToken);

            if (Directory.Exists(destination))
            {
                Directory.Delete(destination); // 空のフォルダ（上で確かめた）。名前を変えるために消す
            }

            Directory.Move(temporary, destination);
        }
        catch (PortableExportRefusedException ex)
        {
            // 作れないはずの行がある（tenant-export.md 14.2・14.8）。何も書き出さず、監査に書き出しを残さない。出力は規則の符号と件数だけ。
            TryDelete(temporary);
            await output.WriteLineAsync(ex.Message + "（何も書き出していません）");
            return 1;
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }

        await output.WriteLineAsync($"書き出しました。書き出しID {exportId}（形 {PortableFolderReader.Format} の版 {FormatVersion}）。");
        foreach (var file in writer.Files)
        {
            await output.WriteLineAsync($"  {file.ItemType}\t{file.Count} 件\tsha256 {file.Sha256}");
        }

        await output.WriteLineAsync("書き出したフォルダには全患者の情報が入っています。所有者だけが読めるフォルダにしてあります。運ぶ・置く・消す扱いに気をつけてください。");
        return 0;
    }

    // ---- 取り込み（6.2節） ----

    public static async Task<int> ImportAsync(IConfiguration configuration, string folderText, TextWriter output, CancellationToken cancellationToken)
    {
        var owner = Required(configuration, "ZeroMigration");
        var app = Required(configuration, "Zero");
        var folder = Path.GetFullPath(folderText);

        await using var services = BuildServices(app, configuration);
        await using var scope = services.CreateAsyncScope();
        var sections = Sections(scope.ServiceProvider);
        PortableFolderReader reader;
        TenancyModule.TenantInfo tenant;
        Guid exportId;
        try
        {
            // 1. 目録・版・ファイルの一覧・件数・ハッシュ値・各行の項目の名前（何も書かずに拒む）。
            reader = await PortableFolderReader.OpenAsync(folder, sections.SelectMany(s => s.ItemTypes).ToList(), cancellationToken);
            (tenant, exportId) = ReadManifestTenant(reader.Manifest);

            // 2〜3. 記録庫の検証、管理者の有無など（何も書かずに拒む）。
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant.Id, cancellationToken);
            foreach (var section in sections)
            {
                await section.ValidateAsync(reader, cancellationToken);
            }
        }
        catch (PortableImportException ex)
        {
            await output.WriteLineAsync(ex.Message + "（何も書いていません）");
            return 1;
        }

        // 4. 医療機関を、目録のID・コード・作った日時のまま、無効の状態で作る。同じIDかコードが既にあれば拒む（二重の取り込みもここで止まる）。
        try
        {
            await TenancyModule.CreateImportedTenantAsync(owner, tenant.Id, tenant.Code, tenant.DisplayName, tenant.CreatedAt, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            await output.WriteLineAsync($"取り込みを拒みました：manifest.json の項目 tenant が規則 tenant.already_exists に反しています。{ex.Message}（何も書いていません）");
            return 1;
        }

        // 4b. 書き出しが参照するマスタの版を、マスタの目録から作った医療機関へ読み込み、今の版を書き出しのとおりにする（所有者の接続。tenant-export.md 15.7）。
        // マスタの表は実行用の利用者では書けないので、5 のトランザクションには入れられない（ADR-0028 の決定7の例外。ADR-0039）。失敗しても読み込んだ版は残る。
        int masterReferences;
        try
        {
            masterReferences = await OrdersPortability.LoadImportedMastersAsync(owner, tenant.Id, reader, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NpgsqlException or IOException)
        {
            // 値（種類・出典・版の文字や DB の本文）は出さない（15.8）。
            await output.WriteLineAsync($"取り込みを拒みました：orders/master_reference.ndjson が規則 {OrdersPortability.MasterLoadFailedRule} に反しています（マスタの版を読み込めませんでした）。"
                                        + "医療機関は無効のまま、処方などのデータは0行です（途中まで読み込んだマスタの版は、無効の医療機関に残ります）。取り込み先の DB を作り直してやり直してください。");
            return 1;
        }

        var zeroRows = masterReferences > 0 ? "処方などのデータは0行です（読み込んだマスタの版は、無効の医療機関に残ります）" : "データは0行です";

        // 職種の変更の履歴の番号（DB 全体で1つの連番）は進めない。取り込みはその番号を取り込み先の連番で振り直す（AccessPortableSection。tenant-export.md 3.1節、#384）。

        // 5〜7. 1つのトランザクションで依存の順に入れ、同じトランザクションの最後に「取り込んだ」を監査に残し（この医療機関の連鎖の番号1）、コミットする。
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        try
        {
            await unitOfWork.BeginAsync(cancellationToken);
            foreach (var section in sections)
            {
                await section.ImportAsync(reader, cancellationToken);
            }

            scope.ServiceProvider.GetRequiredService<IAuditRecorder>().Record(new AuditEvent(AuditAction.TenantImport, AuditOutcome.Succeeded)
            {
                Target = new AuditTarget(AuditTargetType.TenantExport, AuditTargetId.From(exportId)),
            });
            await unitOfWork.CommitAsync(cancellationToken);
        }
        catch (PortableImportException ex)
        {
            await unitOfWork.RollbackAsync(CancellationToken.None);
            await output.WriteLineAsync(ex.Message + $"（取り消しました。医療機関は無効のまま、{zeroRows}。取り込み先の DB を作り直してやり直してください）");
            return 1;
        }
        catch (PostgresException ex)
        {
            // 値を含みうる本文（Detail）は出さない。制約と表の名前だけ。
            await unitOfWork.RollbackAsync(CancellationToken.None);
            await output.WriteLineAsync($"取り込みを拒みました：DB の制約に反しました（SQLSTATE {ex.SqlState}、表 {ex.SchemaName}.{ex.TableName}、制約 {ex.ConstraintName}）。"
                                        + $"取り消しました。医療機関は無効のまま、{zeroRows}。");
            return 1;
        }
        catch (CommitOutcomeUnknownException)
        {
            await output.WriteLineAsync("コミットの結果が分かりません（接続が切れました）。取り込み先の医療機関の件数を確かめてください。医療機関は無効のままです。");
            return 2;
        }

        if (!await TenancyModule.ActivateTenantAsync(owner, tenant.Code, cancellationToken))
        {
            await output.WriteLineAsync($"データは入りましたが、医療機関を有効にできませんでした。--activate-tenant {tenant.Code} で有効にしてください。");
            return 3;
        }

        await output.WriteLineAsync($"取り込みました。書き出しID {exportId}、医療機関コード {tenant.Code}（有効にしました）。");
        // 書き出しの形の版より後に足した項目の種類は、その書き出しにないので件数の行も出さない（#470。古い版の取り込みで、なかった項目を「0 件」と出さない）。
        var importedVersion = reader.ManifestEntry("formatVersion") is JsonValue v && v.TryGetValue<int>(out var fv) ? fv : PortableFolderReader.CurrentVersion;
        foreach (var section in sections)
        {
            foreach (var itemType in section.ItemTypes.Where(t => t.SinceFormatVersion <= importedVersion))
            {
                await output.WriteLineAsync($"  {itemType.Name}\t{(itemType.Blob ? reader.Blobs(itemType).Count : reader.Rows(itemType).Count)} 件" + (section.Section == "audit" ? "（記録庫として検証しただけで、表には入れていません）" : string.Empty));
            }
        }

        // 拒まずに入れた食い違い（3.1節）：行のIDと規則の符号だけを出す（値・患者の情報は出さない）。
        // 行に結び付かない知らせ（古い版の書き出しに処方がない、など。tenant-export.md 15.5 の最後）は、規則の符号と件数だけを出す。
        foreach (var notice in sections.SelectMany(s => s.Notices))
        {
            await output.WriteLineAsync(notice.Id is { } id
                ? $"知らせ：{notice.ItemType} の {id:D} が規則 {notice.Rule} に当たります（拒まずにそのまま入れました）。"
                : $"知らせ：{notice.ItemType} が規則 {notice.Rule} に当たります" + (notice.Count is { } count ? $"（{count} 件）" : string.Empty) + "（拒まずにそのまま入れました）。");
        }

        if (sections.SelectMany(s => s.Notices).Any(n => n.Rule == CareSupportPortableSection.SourceNotConfiguredRule))
        {
            await output.WriteLineAsync("継続管理：この医療機関コードの連携元の構成（CareSupport:Sources）がありません。構成を置くまで、継続管理の API は使えず、抽出もしません。");
        }

        if (sections.SelectMany(s => s.Notices).Any(n => n.Rule == CareSupportPortableSection.SourceIdentityNotVerifiedRule))
        {
            // tenant-export.md 17.6：知らせが出ないことは、鍵が同じ人を指すことを意味しない（取り込みは連携元を読まない）。
            await output.WriteLineAsync("継続管理：連携元の構成が元と同じ実体を指すことは確かめていません。最初の抽出の「台帳の要確認」を確かめてください。");
        }

        await output.WriteLineAsync("取り込んだ利用者は、パスワードと二要素認証の再発行を待つ状態で、まだログインできません。"
                                    + $"取り込んだ管理者を全員、本人と一緒に --reissue-imported-admin {tenant.Code} <利用者ID> で1人ずつ戻し、"
                                    + "管理者でない職員は、戻した2人の管理者が再設定と二要素認証の登録を分けて行って再発行してください（tenant-export.md 6.3節）。");
        return 0;
    }

    /// <summary>有効にし直す（取り込みの後に有効にできなかったとき。10節）。</summary>
    public static async Task<int> ActivateAsync(IConfiguration configuration, string tenantCodeText, TextWriter output, CancellationToken cancellationToken)
    {
        var found = await TenancyModule.ActivateTenantAsync(Required(configuration, "ZeroMigration"), TenantCode.Parse(tenantCodeText), cancellationToken);
        await output.WriteLineAsync(found ? "医療機関を有効にしました。" : "その医療機関コードは見つかりません。");
        return found ? 0 : 1;
    }

    // ---- 部品 ----

    private static ServiceProvider BuildServices(string appConnectionString, IConfiguration operatorConfiguration)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = appConnectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddLogging();
        services.AddAuditModule(); // 書き出し・取り込みの記録（操作した者は system）
        services.AddAccessPortability();
        services.AddPatientsPortability();
        services.AddReceptionPortability();
        services.AddRecordsPortability();
        services.AddOrdersPortability(); // 会計連携の前（会計連携が処方の版の口を使う。tenant-export.md 15.3）
        services.AddDocumentsPortability(); // 出所（予診・検査結果・病名・処方）の後（documents.md 11節）
        services.AddBillingLinkPortability();

        // 連携元の構成の節だけを渡す（所有者の資格情報 ZeroMigration などを部品に見せない）。取り込みの知らせ（tenant-export.md 17.6）に使う。
        services.AddCareSupportPortability(operatorConfiguration.GetSection(CareSourceConfigurations.Section));
        services.AddAuditPortability();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static List<ITenantPortableSection> Sections(IServiceProvider services)
    {
        var all = services.GetServices<ITenantPortableSection>().ToDictionary(s => s.Section, StringComparer.Ordinal);
        if (all.Count != SectionOrder.Length || SectionOrder.Any(s => !all.ContainsKey(s)))
        {
            throw new InvalidOperationException("書き出し・取り込みの部分の登録が、呼ぶ順の一覧と合いません。");
        }

        return SectionOrder.Select(s => all[s]).ToList();
    }

    private static JsonObject Manifest(Guid exportId, TenancyModule.TenantInfo tenant, IReadOnlyList<ITenantPortableSection> sections, PortableFolderWriter writer, JsonObject migrations)
    {
        var manifest = new JsonObject
        {
            ["format"] = PortableFolderReader.Format,
            ["formatVersion"] = FormatVersion,
            ["exportId"] = exportId.ToString("D"),
            ["createdAt"] = PortableJson.Timestamp(DateTimeOffset.UtcNow),
            ["producer"] = new JsonObject
            {
                ["application"] = "ZERO",
                ["version"] = typeof(TenantPortabilityCommands).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown",
                ["migrations"] = migrations,
            },
            ["tenant"] = new JsonObject
            {
                ["id"] = tenant.Id.Value.ToString("D"),
                ["code"] = tenant.Code.Value,
                ["displayName"] = tenant.DisplayName,
                ["createdAt"] = PortableJson.Timestamp(tenant.CreatedAt),
            },
            ["scope"] = new JsonObject
            {
                ["included"] = new JsonArray([.. sections.Select(s => (JsonNode?)JsonValue.Create(s.Section))]),
                ["excluded"] = new JsonArray(
                    new JsonObject { ["area"] = "settings", ["reason"] = "Access の権限・認証の設定（M4 で足す。会計連携の設定は billing_link に含む）" },
                    new JsonObject { ["area"] = "auth_history", ["reason"] = "v1 の範囲外（認証と認可の出来事の履歴。M4 で決める。戻した環境の門の記録も、環境に結び付くものなので含まない）" }),
                // 検査の指示・セット・結果と栄養指導の依頼は #733 で範囲に入った（tenant-export.md 20.6・20.11）。
                // order_masters：医薬品・用法・病名・検査のマスタの行。版の参照（orders/master_reference.ndjson）だけを書く（tenant-export.md 15.2、ADR-0039）。
                ["notExported"] = new JsonArray("credentials", "sessions", "transient_state", "order_masters"),
            },
            // 範囲の外の参照（tenant-export.md 14.6）。受付の遷移 billing_submitted の sourceId は会計連携を範囲に足して範囲の中の参照になった（14.5 で確かめる）。
            // 処方の版は #447 で範囲の中の参照になった（15.5 の (C) で確かめる）。病名の版は #554 で範囲の中の参照になった（16.5 の (C) で確かめる。16.6）。
            // ほかに範囲の外の参照はないので空の配列（項目は省かない。3.2節）。
            ["externalReferences"] = new JsonArray(),
        };
        foreach (var (name, value) in writer.ManifestEntries)
        {
            manifest[name] = value.DeepClone();
        }

        manifest["files"] = new JsonArray([.. writer.Files.Select(f => (JsonNode?)new JsonObject
        {
            ["path"] = f.Path,
            ["itemType"] = f.ItemType,
            ["count"] = f.Count,
            ["sha256"] = f.Sha256,
        })]);
        return manifest;
    }

    /// <summary>目録の producer.migrations（記録のため。取り込みの可否の判断には使わない。5.2節）。</summary>
    private static async Task<JsonObject> MigrationsAsync(string ownerConnectionString, CancellationToken cancellationToken)
    {
        var result = new JsonObject();
        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(cancellationToken);
        foreach (var schema in MigrationSchemas)
        {
// CA2100 抑制の理由：schema は固定の配列 MigrationSchemas の要素だけ（外からの入力は入らない）。識別子はパラメータにできないため、補間のまま。
#pragma warning disable CA2100
            await using var command = new NpgsqlCommand($"SELECT max(migration_id) FROM {schema}.__ef_migrations_history", connection);
#pragma warning restore CA2100
            result[schema] = await command.ExecuteScalarAsync(cancellationToken) as string;
        }

        return result;
    }

    private static (TenancyModule.TenantInfo Tenant, Guid ExportId) ReadManifestTenant(JsonObject manifest)
    {
        static string? Text(JsonNode? node, string name) => node?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        var tenant = manifest["tenant"];
        if (!Guid.TryParseExact(Text(tenant, "id"), "D", out var id) || id == Guid.Empty
            || !TenantCode.TryParse(Text(tenant, "code"), out var code)
            || Text(tenant, "displayName") is not { Length: > 0 } displayName
            || !DateTime.TryParseExact(Text(tenant, "createdAt"), "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var createdAt))
        {
            throw new PortableImportException("manifest.json", null, "tenant", "manifest.tenant_invalid");
        }

        if (!Guid.TryParseExact(Text(manifest, "exportId"), "D", out var exportId) || exportId == Guid.Empty)
        {
            throw new PortableImportException("manifest.json", null, "exportId", "manifest.export_id_invalid");
        }

        return (new TenancyModule.TenantInfo(TenantId.From(id), code, displayName, new DateTimeOffset(createdAt, TimeSpan.Zero), IsActive: false), exportId);
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // 消せなかった一時フォルダは、次の書き出しの前に消す（10節）。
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
