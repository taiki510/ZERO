using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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
/// 各モジュールの書き出し・取り込みの口（<see cref="ITenantPortableSection"/>）を依存の順に呼ぶ。書き出しは実行用の利用者（ConnectionStrings:Zero）で読む。
/// 取り込みは所有者の利用者（ConnectionStrings:ZeroMigration）の1つのトランザクションで行い、各部分がデータを入れる間だけ実行用の役割（zero_app）に切り替える
/// （docs/specs/tenant-import-retry.md、ADR-0069）。どちらも、医療機関のデータは行単位のセキュリティの内側で読み書きする。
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
            await using var services = BuildServices(app, configuration, new ImportClockTolerance(), configure: null);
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

    /// <summary>
    /// 取り込む（docs/specs/tenant-import-retry.md 4節、ADR-0069）。検証（何も書かない）と始める前の確かめの後、医療機関の作成・マスタ・データ・監査・有効化・成功の記録を
    /// 1つのトランザクションで行う。どの段階で失敗しても取り込みの記録（tenancy.import_event）のほかは何も残らず、同じ DB でもう一度取り込める。
    /// 終了コードは、入った 0、入らなかった 1、コミットの結果が分からない 2。
    /// </summary>
    /// <param name="configuration">接続文字列（使うのは ConnectionStrings:ZeroMigration だけ）と、連携元の構成。</param>
    /// <param name="folderText">書き出したフォルダ。</param>
    /// <param name="clockToleranceMinutes">2つの時計のずれの幅（分。10〜1440。7節）。</param>
    /// <param name="output">案内と結果の出力先。</param>
    /// <param name="cancellationToken">取り消し。</param>
    /// <param name="configure">組み立ての最後に登録を足す。試験だけが使う（運用者のコマンドからは渡せない）。</param>
    public static async Task<int> ImportAsync(
        IConfiguration configuration, string folderText, int clockToleranceMinutes, TextWriter output, CancellationToken cancellationToken,
        Action<IServiceCollection>? configure = null)
    {
        var owner = Required(configuration, "ZeroMigration");
        var folder = Path.GetFullPath(folderText);
        var tolerance = new ImportClockTolerance(clockToleranceMinutes);

        await using var services = BuildServices(owner, configuration, tolerance, services =>
        {
            services.AddImportUnitOfWork();
            configure?.Invoke(services);
        });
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
            await WriteWidenGuidanceAsync(tolerance, ex, output);
            return 1;
        }

        var attempt = new TenantImportAttempt(Guid.NewGuid(), exportId, reader.ManifestSha256, tenant.Id, tolerance.Minutes);

        // P1・P2. 始める前の確かめ（読むだけ）と、始めたことの記録（別のトランザクション）。
        if (await FindRoleProblemAsync(owner, cancellationToken) is { } problem)
        {
            await output.WriteLineAsync(problem + "（何も書いていません）");
            return 1;
        }

        if (await TenantImports.TenantExistsAsync(owner, tenant.Id, tenant.Code, cancellationToken))
        {
            await output.WriteLineAsync(TenantExistsMessage + "（何も書いていません）");
            await WriteWhatIsInAsync(owner, attempt, output, cancellationToken);
            return 1;
        }

        await WritePreviousAttemptAsync(owner, attempt, output, cancellationToken);
        try
        {
            await TenantImports.RecordStartedAsync(owner, attempt, cancellationToken);
        }
        catch (Exception ex) when (ex is NpgsqlException or IOException or TimeoutException)
        {
            await output.WriteLineAsync("取り込みを始めたことを DB に残せませんでした（何も書いていません）。");
            return 1;
        }

        // T1〜T9. 1つのトランザクションで、医療機関の作成から有効化までを行う。
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IImportUnitOfWork>();
        try
        {
            await WriteAllAsync(scope.ServiceProvider, unitOfWork, sections, reader, tenant, attempt, tolerance, cancellationToken);
        }
        catch (CommitOutcomeUnknownException)
        {
            // 全部入ったか、何も入っていないかのどちらか（1つのトランザクションなので）。入っていることがあるので、失敗の記録は書かない。
            await output.WriteLineAsync("コミットの結果が分かりません（接続が切れました）。同じコマンドをもう一度流してください。"
                                        + "入っていれば「取り込み済み」と出て何も変わらず、入っていなければ取り込みます。");
            return 2;
        }
        catch (Exception ex)
        {
            // 思わぬ例外でも、取り消して記録を残す。例外の本文は値を含みうるので、どこにも出さない（8節）。
            await unitOfWork.AbandonAsync();
            var rule = await WriteRefusalAsync(owner, attempt, tolerance, ex, output);
            await RecordFailedAsync(owner, attempt, rule, output);
            return 1;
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

        await WriteToleratedAsync(tolerance, output);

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

    private const string TenantExistsRule = "tenant.already_exists";

    private const string TenantExistsMessage =
        $"取り込みを拒みました：manifest.json の項目 tenant が規則 {TenantExistsRule} に反しています。取り込み先に、同じ医療機関IDか医療機関コードの医療機関がすでにあります。";

    /// <summary>取り込みの記録の rule に入れられる形（import_event の制約と同じ）。合わない符号は、値を含みうるので書かない。</summary>
    private static readonly Regex RuleFormat = new(@"^[a-z0-9_]+(\.[a-z0-9_]+)*\z", RegexOptions.CultureInvariant);

    /// <summary>取り込みの記録に書く符号。表の制約（形と200文字）に合わない符号は、代わりの符号にする（書けずに失敗の記録が抜けないように）。</summary>
    private static string RecordableRule(string rule) => rule.Length <= 200 && RuleFormat.IsMatch(rule) ? rule : "import.refused";

    private static readonly TimeZoneInfo Japan = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    /// <summary>T2 で、別の取り込みが同じ医療機関を作っている途中で、待ちの上限を超えた。</summary>
    private sealed class ImportInProgressException(Exception inner) : Exception("別の取り込みが進んでいます。", inner);

    /// <summary>T1〜T9（4節の表）。役割は、T4 で実行用（zero_app）に切り替え、T8 で所有者に戻す。</summary>
    private static async Task WriteAllAsync(
        IServiceProvider services, IImportUnitOfWork import, List<ITenantPortableSection> sections, IPortableReader reader,
        TenancyModule.TenantInfo tenant, TenantImportAttempt attempt, ImportClockTolerance tolerance, CancellationToken cancellationToken)
    {
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        await import.BeginAsOwnerAsync(cancellationToken); // T1

        // T2. 目録のID・コード・作った日時のまま、無効の状態で作る。有効にするのは最後（T8）：承認の仕組みより前の行は、医療機関が無効の間だけ入る（staff-administration.md 5.4）。
        try
        {
            await TenantImports.CreateInactiveTenantAsync(unitOfWork, tenant.Id, tenant.Code, tenant.DisplayName, tenant.CreatedAt, cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new ImportInProgressException(ex);
        }

        // T3. 書き出しが参照するマスタの版を、マスタの目録から読み込む。マスタの表は実行用の役割では書けないので、切り替える前に行う（ADR-0039）。
        try
        {
            await OrdersPortability.LoadImportedMastersAsync(unitOfWork, tenant.Id, reader, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NpgsqlException or IOException)
        {
            // 値（種類・出典・版の文字や DB の本文）は出さない（tenant-export.md 15.8）。
            throw new PortableImportException("orders/master_reference.ndjson", null, null, OrdersPortability.MasterLoadFailedRule);
        }

        await import.SwitchToAppRoleAsync(cancellationToken); // T4

        // T5. 依存の順に入れる。職種の変更の履歴の番号（DB 全体で1つの連番）は、取り込み先の連番で振り直す（AccessPortableSection。tenant-export.md 3.1節、#384）。
        foreach (var section in sections)
        {
            await section.ImportAsync(reader, cancellationToken);
        }

        // T6. 「取り込んだ」を監査に残す（この医療機関の連鎖の番号1）。幅を広げたときは、次に積む（分の値は tenancy.import_event にある）。
        var recorder = services.GetRequiredService<IAuditRecorder>();
        var target = new AuditTarget(AuditTargetType.TenantExport, AuditTargetId.From(attempt.ExportId));
        recorder.Record(new AuditEvent(AuditAction.TenantImport, AuditOutcome.Succeeded) { Target = target });
        if (tolerance.IsWidened)
        {
            recorder.Record(new AuditEvent(AuditAction.TenantImportClockToleranceWidened, AuditOutcome.Succeeded) { Target = target });
        }

        // T6 の後半〜T9. 監査の連鎖・遅らせた制約の照らし・役割の戻し・有効化と成功の記録・コミット。
        await import.CommitAsync(ct => TenantImports.ActivateAndRecordSucceededAsync(unitOfWork, attempt, ct), cancellationToken);
    }

    /// <summary>取り消した後に、拒んだ理由を出し、取り込みの記録に残す規則の符号を返す。値・例外の本文・患者や職員の情報は出さない（8節）。</summary>
    private static async Task<string> WriteRefusalAsync(string owner, TenantImportAttempt attempt, ImportClockTolerance tolerance, Exception exception, TextWriter output)
    {
        const string RolledBack = "取り消しました。取り込みの記録のほかは何も残っていません。";
        const string TryAgain = RolledBack + "原因を直せば、同じ DB でもう一度取り込めます。";
        switch (exception)
        {
            case PortableImportException refused:
                await output.WriteLineAsync(refused.Message + TryAgain);
                await WriteWidenGuidanceAsync(tolerance, refused, output);
                return RecordableRule(refused.Rule);

            case ImportInProgressException:
                const string InProgress = "tenant.import_in_progress";
                await output.WriteLineAsync($"取り込みを拒みました：規則 {InProgress}（同じ医療機関の別の取り込みが進んでいるか、途中で止まった取り込みを DB がまだ片付けていません）。"
                                            + RolledBack + "少し待って、もう一度流してください。");
                return InProgress;
        }

        if (FindPostgresException(exception) is not { } database)
        {
            const string Interrupted = "import.interrupted";
            await output.WriteLineAsync($"取り込みが途中で止まりました：規則 {Interrupted}。{TryAgain}");
            return Interrupted;
        }

        // 同時に2つ流したときの守りの本体は、医療機関の一意の制約（4節の P1 の4）。始める前の確かめと同じ文を出す。
        if (database is { SqlState: PostgresErrorCodes.UniqueViolation, SchemaName: "tenancy", TableName: "tenant" })
        {
            await output.WriteLineAsync(TenantExistsMessage + RolledBack);
            try
            {
                await WriteWhatIsInAsync(owner, attempt, output, CancellationToken.None);
            }
            catch (Exception ex) when (ex is NpgsqlException or IOException or TimeoutException)
            {
                await output.WriteLineAsync("何が入っているかを読めませんでした。もう一度流すと、入っている書き出しを確かめられます。");
            }

            return TenantExistsRule;
        }

        // 値を含みうる本文（MessageText・Detail）は出さない。制約と表の名前だけ。
        var rule = "db." + database.SqlState.ToLowerInvariant();
        await output.WriteLineAsync($"取り込みを拒みました：DB の制約に反しました（規則 {rule}、表 {database.SchemaName}.{database.TableName}、制約 {database.ConstraintName}）。{TryAgain}");
        return RecordableRule(rule);
    }

    private static PostgresException? FindPostgresException(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is PostgresException found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>失敗を残す。取り消された CancellationToken は渡さない。書けなくても取り込みは取り消されている（始まりの記録だけが残り、次の取り込みで知らせる）。</summary>
    private static async Task RecordFailedAsync(string owner, TenantImportAttempt attempt, string rule, TextWriter output)
    {
        try
        {
            await TenantImports.RecordFailedAsync(owner, attempt, rule, CancellationToken.None);
        }
        catch (Exception ex) when (ex is NpgsqlException or IOException or TimeoutException)
        {
            await output.WriteLineAsync("取り消したことを DB に残せませんでした（次の取り込みで「終わりの記録がない」と出ます）。");
        }
    }

    /// <summary>幅を最大にすれば通る行で拒んだときだけ、広げる指定を案内する（規則の符号では決めない。7.3節）。</summary>
    private static async Task WriteWidenGuidanceAsync(ImportClockTolerance tolerance, PortableImportException refusal, TextWriter output)
    {
        if (tolerance.WouldAcceptIfWidened(refusal))
        {
            await output.WriteLineAsync($"元の環境の時計がずれていたと分かっている場合は、幅を広げて取り込めます（--clock-tolerance-minutes <{ImportClockTolerance.DefaultMinutes}〜{ImportClockTolerance.MaximumMinutes}>。"
                                        + $"今の幅は {tolerance.Minutes} 分。tenant-import-retry.md 7.3節）。");
        }
    }

    /// <summary>時計のずれの幅で通った行の知らせ（値は出さない。7.3節）。</summary>
    private static async Task WriteToleratedAsync(ImportClockTolerance tolerance, TextWriter output)
    {
        if (tolerance.IsWidened)
        {
            await output.WriteLineAsync($"時計のずれの幅を {tolerance.Minutes} 分に広げて取り込みました（取り込みの記録と監査に残しました）。");
        }

        foreach (var row in tolerance.AcceptedByWidening())
        {
            await output.WriteLineAsync($"知らせ：{row.Path} の " + (row.Id is { } id ? $"{id:D}" : $"{row.Line} 行目")
                                        + $" は、幅を {ImportClockTolerance.DefaultMinutes} 分より広げたので通りました（広げなければ規則 {row.Rule} で拒んでいました）。書いた職員・日付を確かめてください。");
        }

        foreach (var (rule, rows) in tolerance.AcceptedByDefault())
        {
            await output.WriteLineAsync($"知らせ：時計のずれの幅 {ImportClockTolerance.DefaultMinutes} 分の中なので通した行があります（規則 {rule}、{rows} 件）。");
        }
    }

    /// <summary>
    /// 始める前の確かめの1〜3（4節の P1）：接続した利用者が所有者で、実行用の役割に切り替えられ、その役割が行単位のセキュリティを抜ける属性を持たないこと。
    /// 属性は所属では受け継がれないが、切り替えると効く。問題があれば、出す文を返す。
    /// </summary>
    private static async Task<string?> FindRoleProblemAsync(string owner, CancellationToken cancellationToken)
    {
        const string RunBootstrapAgain = "--bootstrap-db をもう一度流してください";
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT current_user = 'zero_owner',
                   coalesce((SELECT pg_has_role(current_user, oid, 'SET') FROM pg_roles WHERE rolname = 'zero_app'), false),
                   coalesce((SELECT rolsuper OR rolbypassrls OR rolcreaterole OR rolcreatedb OR rolreplication FROM pg_roles WHERE rolname = 'zero_app'), false)
            """, connection);
        await using var row = await command.ExecuteReaderAsync(cancellationToken);
        await row.ReadAsync(cancellationToken);
        return (row.GetBoolean(0), row.GetBoolean(1), row.GetBoolean(2)) switch
        {
            (false, _, _) => "取り込みは、DB の所有者 zero_owner の接続（ConnectionStrings:ZeroMigration）で行います。",
            (_, false, _) => $"DB の所有者 zero_owner が、実行用の役割 zero_app に切り替えられません。{RunBootstrapAgain}。",
            (_, _, true) => "DB の実行用の役割 zero_app に、医療機関の分離を抜けうる属性（SUPERUSER・BYPASSRLS・CREATEROLE・CREATEDB・REPLICATION のどれか）が付いています。"
                            + $"付いた経緯を確かめてから、{RunBootstrapAgain}（属性を外します）。",
            _ => null,
        };
    }

    /// <summary>
    /// 取り込み先にもう医療機関があるとき、それがこの書き出しかどうかを分けて出す（4節の P1 の4）。古い書き出しの入った DB を、最新を復元できたと読み違えさせないため（HZ-305）。
    /// 取り込みの記録がない（取り込みでなく作った医療機関、コードだけが同じ別の医療機関）なら何も出さない。
    /// </summary>
    private static async Task WriteWhatIsInAsync(string owner, TenantImportAttempt attempt, TextWriter output, CancellationToken cancellationToken)
    {
        if ((await TenantImports.FindPreviousAsync(owner, attempt.Tenant, cancellationToken)).FirstOrDefault(p => p.Succeeded) is not { } imported)
        {
            return;
        }

        if (imported.ExportId == attempt.ExportId && imported.ManifestSha256 == attempt.ManifestSha256)
        {
            await output.WriteLineAsync($"この書き出しは取り込み済みです（{JapanTime(imported.OccurredAt)}）。");
            return;
        }

        await output.WriteLineAsync($"別の書き出しが入っています。この書き出しは入っていません。入っているのは、書き出しID {imported.ExportId:D}（{JapanTime(imported.OccurredAt)} に取り込み）です。");
        if (imported.ExportId == attempt.ExportId)
        {
            await output.WriteLineAsync("書き出しIDは同じですが、ファイルの中身が違います。");
        }
    }

    /// <summary>同じ医療機関IDの前の取り込みが、失敗している・終わりの記録がないなら知らせる（4節の P1 の5）。取り込みは続ける。</summary>
    private static async Task WritePreviousAttemptAsync(string owner, TenantImportAttempt attempt, TextWriter output, CancellationToken cancellationToken)
    {
        if (await TenantImports.FindPreviousAsync(owner, attempt.Tenant, cancellationToken) is [{ Succeeded: false } previous, ..])
        {
            await output.WriteLineAsync(previous.Failed
                ? $"知らせ：この医療機関の前の取り込みは、{JapanTime(previous.OccurredAt)} に規則 {previous.Rule} で取り消されています。取り込みを続けます。"
                : $"知らせ：この医療機関の前の取り込み（{JapanTime(previous.OccurredAt)} に開始）には、終わりの記録がないので、途中で止まったと見られます。データは残っていません。取り込みを続けます。");
        }
    }

    private static string JapanTime(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, Japan).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "（日本時間）";

    /// <summary>無効にした医療機関を有効に戻す（tenant-export.md 10節）。取り込みは、データと同じトランザクションで有効にするので、この手順は要らない。</summary>
    public static async Task<int> ActivateAsync(IConfiguration configuration, string tenantCodeText, TextWriter output, CancellationToken cancellationToken)
    {
        var found = await TenancyModule.ActivateTenantAsync(Required(configuration, "ZeroMigration"), TenantCode.Parse(tenantCodeText), cancellationToken);
        await output.WriteLineAsync(found ? "医療機関を有効にしました。" : "その医療機関コードは見つかりません。");
        return found ? 0 : 1;
    }

    // ---- 部品 ----

    /// <param name="connectionString">書き出しは実行用の利用者、取り込みは所有者の接続（取り込みの作業の単位が、データを入れる間だけ実行用の役割に切り替える）。</param>
    /// <param name="operatorConfiguration">運用者の構成（連携元の構成の節だけを使う）。</param>
    /// <param name="tolerance">2つの時計のずれの幅（取り込みの確かめと、幅で通った行の知らせに使う）。</param>
    /// <param name="configure">最後に登録を足す・差し替える。</param>
    private static ServiceProvider BuildServices(
        string connectionString, IConfiguration operatorConfiguration, ImportClockTolerance tolerance, Action<IServiceCollection>? configure)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = connectionString })
            .Build();
        var services = new ServiceCollection();
        services.AddZeroKernel(configuration);
        services.AddLogging();
        services.AddSingleton(tolerance);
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
        configure?.Invoke(services);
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
