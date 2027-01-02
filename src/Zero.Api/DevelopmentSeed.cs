using System.Text;
using Npgsql;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Reception;
using Zero.Modules.Tenancy;

namespace Zero.Api;

/// <summary>
/// 運用者の手順 <c>--seed-dev-data</c>：作業コピーごとに起動したアプリ（scripts/dev-app.sh、#164）に、架空の医療機関と、
/// ログインできる架空の利用者を入れる。担当が作ったものを使う形で動かして確かめるための道具（ADR-0019、
/// docs/process/design-and-verification.md の4）。
/// <para>
/// パスワードと2つ目の要素の鍵は、リポジトリに書いた開発専用の値（秘密情報ではない）。gitleaks の決まりに合わせ、
/// どちらも <c>Kakuu-Pass-&lt;英数字&gt;</c> の形にする（2つ目の要素は、その文字列の ASCII の20バイトを鍵にする）。
/// </para>
/// <para>
/// 本番の構成では使えない：次のどちらかに当たれば、DBに触れる前に止める（<see cref="EnsureAllowed"/>）。
/// (1) 環境が Development・Testing・LocalCompose のどれでもない。(2) 所有者の接続文字列のパスワードが、開発用DBの値
/// （<see cref="DevelopmentCredentialGuard.DevelopmentPasswords"/>）でない。本番のDBは開発用の値で作れない
/// （<see cref="DevelopmentCredentialGuard"/>）ので、(2) で環境名を誤って Development にした本番のDBにも入らない。
/// </para>
/// <para>
/// (3) 患者を書き込む実行用の接続文字列（<c>Zero</c>）のパスワードも開発用の値でなければ止める（<see cref="EnsureAppConnectionAllowed"/>）。
/// </para>
/// <para>
/// 患者：架空患者データの生成器（Zero.SyntheticData、#91）が、患者の登録の公開の口（IPatientRegistrar）経由で
/// <see cref="PatientCount"/> 人を入れる（種は <see cref="PatientSeed"/>。登録した職員は「架空 データ生成」）。
/// </para>
/// </summary>
internal static class DevelopmentSeed
{
    public const string Command = "--seed-dev-data";

    /// <summary>運用者の手順：指定した医療機関に、同じ種から同じ架空の患者を入れる（<see cref="RunGenerateAsync"/>）。</summary>
    public const string GenerateCommand = "--generate-synthetic-patients";

    /// <summary>初期データの架空の患者の種と人数（固定の値。同じ種なら同じ患者になる。synthetic-patients.md 5.3節）。</summary>
    public const int PatientSeed = 91;

    public const int PatientCount = 30;

    /// <summary>生成器の登録者（登録した職員と監査の操作者が、生成したことの印になる。誰もログインできない）。<see cref="AllUsers"/> には入れない。</summary>
    public const string GeneratorLoginId = "dev-generator";

    public const string GeneratorDisplayName = "架空 データ生成";

    private const string AppLoginRole = "zero_app_login";

    /// <summary>架空の医療機関のコード（ログインの画面で入れる）。</summary>
    public const string TenantCodeText = "kakuu-dev";

    public const string TenantDisplayName = "架空開発クリニック";

    /// <summary>架空の利用者すべてに共通の、開発専用のパスワード。scripts/dev-app.sh と .claude/skills/dev-app/SKILL.md にも同じ値を書く（試験で照合）。</summary>
    public const string Password = "Kakuu-Pass-Dev01";

    /// <summary>2つ目の要素の鍵の元の文字列（ASCII の20バイトをそのまま鍵にする）。scripts/dev-app.sh の code が同じ値でコードを作る（試験で照合）。</summary>
    public const string SecondFactorText = "Kakuu-Pass-Totp00001";

    /// <summary>架空の利用者（利用者ID、氏名、職種）。職種ごとに1人ずつ、権限の違いを試せるようにする。</summary>
    public static readonly IReadOnlyList<(string LoginId, string DisplayName, StaffRole Role)> Users =
    [
        ("dev-admin", "架空 管理者", StaffRole.Admin),
        ("dev-doctor", "架空 医師", StaffRole.Physician),
        ("dev-nurse", "架空 看護師", StaffRole.Nurse),
        ("dev-dietitian", "架空 栄養士", StaffRole.Dietitian),
        ("dev-clerk", "架空 事務", StaffRole.Clerk),
    ];

    /// <summary>
    /// 画面の通し試験（web/e2e）が、ワンタイムコードの30秒の刻みを待たずに続けてログインするための、同じ職種の予備の利用者（医事職員・医師・看護師）。
    /// 同じ利用者は同じ刻みのコードを2回使えない（使い回しの防止）ので、試験は医事職員・医師・看護師のログインを、この利用者に順に分ける（#379）。
    /// 氏名は、事務は同じ、医師は担当医の選択肢で本体（dev-doctor）が先頭になる並びにする。権限は本体と同じ職種のもの。
    /// 使い方は web/e2e/support/devApp.ts。ほかの目的には使わない（scripts/dev-app.sh と SKILL.md の「職種ごとに1人」の説明は本体の5人の話）。
    /// </summary>
    public static readonly IReadOnlyList<(string LoginId, string DisplayName, StaffRole Role)> ExtraUsers =
    [
        .. Enumerable.Range(2, 7).Select(n => ($"dev-clerk-{n:00}", "架空 事務", StaffRole.Clerk)),
        .. Enumerable.Range(2, 7).Select(n => ($"dev-doctor-{n:00}", $"架空 医師{n:00}", StaffRole.Physician)),
        .. Enumerable.Range(2, 3).Select(n => ($"dev-nurse-{n:00}", "架空 看護師", StaffRole.Nurse)),
    ];

    /// <summary>
    /// 代表症例の2人目の医師（医師B。docs/requirements/representative-cases.md の CASE-01・CASE-03 の「出てくる人」、#396）。
    /// 医師Aは本体の dev-doctor。医師Bを別の職員にして、操作の記録で医師Aと医師Bを職員で分けて安全の条件（CASE-01-S1）を判定する。
    /// 予備の利用者（<see cref="ExtraUsers"/>）と違い、通し試験のログインの振り分けには入れない（症例の手順が利用者IDで指す）。
    /// 氏名は架空で、担当医の選択肢では本体（dev-doctor）と予備の医師の後に並ぶ。
    /// </summary>
    public static readonly IReadOnlyList<(string LoginId, string DisplayName, StaffRole Role)> CaseUsers =
    [
        ("dev-doctor-b", "架空 医師B", StaffRole.Physician),
    ];

    /// <summary>本体の利用者・予備の利用者・代表症例の利用者のすべて（入れるもの）。</summary>
    public static IReadOnlyList<(string LoginId, string DisplayName, StaffRole Role)> AllUsers { get; } = [.. Users, .. ExtraUsers, .. CaseUsers];

    public static byte[] SecondFactorSecret() => Encoding.ASCII.GetBytes(SecondFactorText);

    /// <summary>
    /// 入れて終わる。同じDBで2回目以降は、医療機関と利用者がすべてそろっていれば何もしない（終了コード0）。
    /// 途中で失敗したあとの再実行は、足りない分だけ入れる。ほかの医療機関があるDBには入れない（#180）。
    /// </summary>
    public static async Task<int> RunAsync(IConfiguration configuration, IHostEnvironment environment, TextWriter output, CancellationToken cancellationToken)
    {
        var owner = EnsureAllowed(configuration, environment);
        var appConnection = EnsureAppConnectionAllowed(configuration, owner, Command); // 患者を書き込む実行用の接続も、DB に触れる前に確かめる
        var code = TenantCode.Parse(TenantCodeText);

        // 設定の値だけに頼らない2つ目の守り：ほかの医療機関が1件でもあるDBは、開発用の資格情報で作ったものでも本物のDBかもしれないので入れない。
        var others = (await TenancyModule.ListTenantCodesAsync(owner, cancellationToken)).Where(c => c.Value != code.Value).ToList();
        if (others.Count > 0)
        {
            throw new InvalidOperationException(
                $"{Command} は、{TenantCodeText} のほかに医療機関があるDBには使えません（{others.Count} 件ある。#180）。作業コピーのDBを消して入れ直してください。");
        }

        // 医療機関と利用者は、足りない分だけ入れる（途中で失敗したあとの再実行で、足りないまま成功にしない）。
        var tenant = await TenancyModule.FindActiveTenantAsync(owner, code, cancellationToken)
            ?? await TenancyModule.CreateTenantAsync(owner, code, TenantDisplayName, cancellationToken);
        // 診療科（受付で選ぶ。visit-flow.md 5.1節、#244）：足りない符号だけ入れる。
        var departmentsAdded = await ReceptionModule.SeedDevelopmentDepartmentsAsync(owner, tenant, cancellationToken);
        // 架空の医薬品・用法のマスタ（処方で選ぶ。prescriptions.md 3.2節、#421）：同じ版がなければ読み込む。
        var mastersAdded = await Zero.Modules.Orders.OrdersModule.SeedDevelopmentMastersAsync(owner, tenant, cancellationToken);
        // 予診の標準の測定の項目（preinterview.md 5.2、#531）：有効な項目がない種類だけ、範囲なしで入れる。
        var itemsAdded = await Zero.Modules.Records.RecordsModule.SeedDevelopmentMeasurementItemsAsync(owner, tenant, cancellationToken);
        var existing = await AccessModule.ListLoginIdsAsync(owner, tenant, cancellationToken);
        var missing = AllUsers.Where(u => !existing.Contains(u.LoginId)).ToList();
        var secret = SecondFactorSecret();
        foreach (var (loginId, displayName, role) in missing)
        {
            await AccessModule.CreateDevelopmentUserAsync(owner, tenant, loginId, displayName, Password, [role], secret, cancellationToken);
        }

        // 兼務（申請した人が自分で承認すること。staff-administration.md 21節、#84）：開発用の医療機関は管理者が1人なので、認めた状態から始める。
        // 履歴には運用者として残る。開発の途中で画面や API でやめたら、次の投入でも戻さない。
        var selfApprovalAdded = await SelfApprovalOperator.SeedDevelopmentAsync(owner, tenant, cancellationToken);

        // 会計連携の医師・診療科の対応（billing-link-m3.md 6.1、#427）：来院の送信は対応がないと 409 なので、医師の利用者すべてと有効な診療科に入れる。
        var linksAdded = await SeedBillingLinksAsync(owner, tenant, cancellationToken);

        // 医療機関の届け出た情報（処方箋に刷る名称・所在地など。prescription-slips.md 5.7、#910）：版がなければ架空の値で版1を入れる。記録した職員は開発の管理者。
        var adminStaff = (await AccessModule.ListStaffIdsByLoginIdAsync(owner, tenant, cancellationToken)).TryGetValue(Users[0].LoginId, out var adminId)
            ? adminId
            : throw new InvalidOperationException("開発の管理者の職員が見つかりません。");
        var facilityProfileAdded = await AccessModule.SeedDevelopmentFacilityProfileAsync(owner, tenant, adminStaff, cancellationToken);
        // 検査結果への対応の種類（lab-result-followups.md 5.1、#536）：同じ符号がなければ架空の3つを入れる。
        var followUpKindsAdded = await Zero.Modules.Orders.OrdersModule.SeedDevelopmentFollowUpKindsAsync(owner, tenant, adminStaff, cancellationToken);
        // 架空の記録のひな形（record-templates.md、#547）：同じ使う場所と名前がなければ入れる。
        var templatesAdded = await Zero.Modules.Records.RecordsModule.SeedDevelopmentRecordTemplatesAsync(owner, tenant, adminStaff, cancellationToken);

        // 架空の文書の様式（documents.md 14節の8、#550）：同じ種類と名前がなければ入れる。
        var documentTemplatesAdded = await Zero.Modules.Documents.DocumentsModule.SeedDevelopmentTemplatesAsync(owner, tenant, adminStaff, cancellationToken);

        // 患者：生成器（Zero.SyntheticData）が、患者の登録の公開の口（IPatientRegistrar）経由で入れる（#91。synthetic-patients.md 5.3節）。
        // 同じ種からは同じ識別子になるので、2回目以降は既存の患者が返り、増えない。
        var generator = await EnsureGeneratorAsync(owner, tenant, cancellationToken);
        var patients = await SyntheticData.SyntheticPatients.RunAsync(appConnection, tenant, generator.User, generator.Staff, PatientSeed, PatientCount, cancellationToken);

        if (missing.Count == 0 && departmentsAdded == 0 && mastersAdded == 0 && linksAdded == 0 && itemsAdded == 0 && followUpKindsAdded == 0 && templatesAdded == 0 && documentTemplatesAdded == 0 && !facilityProfileAdded && !selfApprovalAdded && patients.Registered == 0 && patients.BackgroundWritten == 0)
        {
            await output.WriteLineAsync($"架空のデータはすでに入っています（医療機関コード {TenantCodeText}）。");
            return 0;
        }

        await output.WriteLineAsync(
            $"架空のデータを入れました：医療機関 {TenantCodeText}、利用者 {string.Join("・", Users.Select(u => u.LoginId))}" +
            $"（ほかに医師B {string.Join("・", CaseUsers.Select(u => u.LoginId))}）、" +
            $"診療科 {string.Join("・", ReceptionModule.DevelopmentDepartments.Select(d => d.Name))}、架空の医薬品・用法のマスタ、架空の医療機関の届け出た情報、架空の記録のテンプレート、架空の文書の様式、" +
            $"架空の患者 {patients.Registered + patients.AlreadyRegistered} 人（保険 {patients.InsurancesRecorded + patients.InsurancesAlready} 件、" +
            $"アレルギー {patients.AllergiesCreated + patients.AllergiesAlready} 件。登録した職員は「{GeneratorDisplayName}」）。");
        if (patients.Skipped > 0)
        {
            await output.WriteLineAsync($"架空の患者のうち {patients.Skipped} 人は、同じ読みと生年月日の患者がいたため入れていません。");
        }

        return 0;
    }

    /// <summary>
    /// 生成器の登録者「架空 データ生成」（<see cref="GeneratorLoginId"/>、医事職員と看護師）を、なければ作り、利用者IDと職員IDを返す
    /// （synthetic-patients.md 3.2節）。登録・保険は医事職員、アレルギーは看護師の操作で、どちらの行も書き出し・取り込みの時点の職種の確かめを通る（tenant-export.md 30.7、#609）。パスワードと2つ目の要素の鍵はその都度作る乱数で、どこにも出さない（誰もログインできない職員）。
    /// 本番の構成で呼ばせない確かめ（<see cref="EnsureAllowed"/>）は、呼ぶ側が先に通す。
    /// </summary>
    internal static async Task<(UserId User, StaffId Staff)> EnsureGeneratorAsync(string owner, TenantId tenant, CancellationToken cancellationToken)
    {
        if (await AccessModule.FindUserAndStaffByLoginIdAsync(owner, tenant, GeneratorLoginId, cancellationToken) is { } existing)
        {
            return existing;
        }

        var password = "Kakuu-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var secret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(SecondFactorSecret().Length);
        await AccessModule.CreateDevelopmentUserAsync(owner, tenant, GeneratorLoginId, GeneratorDisplayName, password, [StaffRole.Clerk, StaffRole.Nurse], secret, cancellationToken);
        return await AccessModule.FindUserAndStaffByLoginIdAsync(owner, tenant, GeneratorLoginId, cancellationToken)
               ?? throw new InvalidOperationException("作ったはずの生成器の登録者が見つかりません。");
    }

    /// <summary>
    /// 運用者の手順 <c>--generate-synthetic-patients &lt;医療機関コード&gt; &lt;件数&gt; &lt;種&gt;</c>（#91 の受入条件2）。指定した医療機関に、同じ種から同じ架空の患者を入れる。
    /// 開発・試験の構成と開発用DBの資格情報（所有者・実行用）でだけ動く（DB に触れる前に確かめる。5.4節）。
    /// 終了コード：0 成功、1 何もせず終了（医療機関・引数の誤り）、2 入れられなかった件があった。
    /// </summary>
    public static async Task<int> RunGenerateAsync(IConfiguration configuration, IHostEnvironment environment, string[] values, TextWriter output, CancellationToken cancellationToken)
    {
        var owner = EnsureAllowed(configuration, environment, GenerateCommand);
        var appConnection = EnsureAppConnectionAllowed(configuration, owner, GenerateCommand);
        if (!int.TryParse(values[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count)
            || count is < 1 or > SyntheticData.SyntheticPatientGenerator.MaxCount
            || !int.TryParse(values[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seed))
        {
            await output.WriteLineAsync($"件数は 1〜{SyntheticData.SyntheticPatientGenerator.MaxCount}、種は 0〜{int.MaxValue} の整数で指定してください（何も入れていません）。");
            return 1;
        }

        var tenant = await TenancyModule.FindActiveTenantAsync(owner, TenantCode.Parse(values[0]), cancellationToken);
        if (tenant is null)
        {
            await output.WriteLineAsync("その医療機関コードの有効な医療機関は見つかりません（何も入れていません）。");
            return 1;
        }

        var generator = await EnsureGeneratorAsync(owner, tenant.Value, cancellationToken);
        var result = await SyntheticData.SyntheticPatients.RunAsync(appConnection, tenant.Value, generator.User, generator.Staff, seed, count, cancellationToken);
        await output.WriteLineAsync(
            $"架空の患者を生成しました：入れた {result.Registered} 人、すでにあった {result.AlreadyRegistered} 人、入れられなかった {result.Skipped} 人" +
            "（同じ読みと生年月日の患者がいた、または登録の識別子が別の中身で使われていた）。");
        await output.WriteLineAsync(
            $"保険：入れた {result.InsurancesRecorded} 件、すでにあった {result.InsurancesAlready} 件、入れられなかった {result.InsurancesSkipped} 件。" +
            $"アレルギー：入れた {result.AllergiesCreated} 件、すでにあった {result.AllergiesAlready} 件、入れられなかった {result.AllergiesSkipped} 件。");
        return result.Skipped > 0 || result.BackgroundSkipped > 0 ? 2 : 0;
    }

    /// <summary>
    /// 生成器が書き込む実行用の接続文字列を返す（synthetic-patients.md 5.4節の (3)）。<c>ConnectionStrings:Zero</c> があればそれを使い、
    /// パスワードが開発用の値でなければ、DB に触れる前に止める。なければ、所有者の接続（確かめ済みの開発用DB）の接続先に、実行用の開発用の資格情報で入る。
    /// </summary>
    internal static string EnsureAppConnectionAllowed(IConfiguration configuration, string owner, string command)
    {
        if (configuration.GetConnectionString("Zero") is not { Length: > 0 } configured)
        {
            // 設定がないときは、確かめ済みの開発用DB（所有者の接続が開発用）の接続先に、実行用の開発用の資格情報で入る（5.4節。compose の移行のサービスと同じ）。
            return new NpgsqlConnectionStringBuilder(owner)
            {
                Username = AppLoginRole,
                Password = DevelopmentCredentialGuard.AppDevelopmentPassword,
            }.ConnectionString;
        }

        string? user, password;
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(configured);
            (user, password) = (builder.Username, builder.Password);
        }
        catch (ArgumentException)
        {
            (user, password) = (null, null);
        }

        // 書き込みは実行用の役割（zero_app_login）と、その開発用のパスワードに限る。管理用（スーパーユーザー zero と zero_dev）や所有者は、
        // 行単位のセキュリティが効かない・効かせ方が違うので、パスワードが開発用の値でも通さない（#845 のレビュー セキュリティ R2）。
        if (!string.Equals(user?.Trim(), AppLoginRole, StringComparison.Ordinal)
            || !string.Equals(password?.Trim(), DevelopmentCredentialGuard.AppDevelopmentPassword, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{command} は開発用DB（deploy/compose.yaml の資格情報で作ったDB）にだけ使えます。ConnectionStrings:Zero が開発用の実行用の役割（{AppLoginRole}）の資格情報ではありません（#91）。");
        }

        return configured;
    }

    /// <summary>
    /// 会計連携の医師・診療科の対応を入れる（足りない分だけ）。医師コードは医師の利用者の並びで D0001 から、診療科コードは ZERO の符号と同じ値
    /// （架空。実際のレセコンの符号は医療機関ごとに管理者が入れる）。対応づけた職員は開発の管理者。
    /// </summary>
    private static async Task<int> SeedBillingLinksAsync(string owner, TenantId tenant, CancellationToken cancellationToken)
    {
        var staff = await AccessModule.ListStaffIdsByLoginIdAsync(owner, tenant, cancellationToken);
        var physicians = AllUsers.Where(u => u.Role == StaffRole.Physician && staff.ContainsKey(u.LoginId))
            .Select((u, i) => (staff[u.LoginId], PhysicianCodeText(i)))
            .ToList();
        var departments = await ReceptionModule.ListActiveDepartmentsAsync(owner, tenant, cancellationToken);
        var admin = staff.TryGetValue(Users[0].LoginId, out var a) ? a : throw new InvalidOperationException("開発の管理者の職員が見つかりません。");
        return await Zero.Modules.BillingLink.BillingLinkModule.SeedDevelopmentLinksAsync(
            owner, tenant, admin, physicians, [.. departments.Select(d => (d.Id, d.Code))], cancellationToken);
    }

    private static string PhysicianCodeText(int index) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"D{index + 1:D4}");

    /// <summary>
    /// 開発の初期データが対応表に入れうる医師コード（医師の利用者の数だけ D0001 から）。開発の環境の模擬の相手が知る医師コード（#428。
    /// <see cref="ReceiptSystemAdapterRegistration"/>）。
    /// </summary>
    internal static IReadOnlyList<Zero.Modules.BillingLink.ReceiptPhysicianCode> BillingPhysicianCodes() =>
    [
        .. AllUsers.Where(u => u.Role == StaffRole.Physician).Select((_, i) =>
            Zero.Modules.BillingLink.ReceiptPhysicianCode.TryParse(PhysicianCodeText(i), out var code) ? code : throw new InvalidOperationException("開発の医師コードの形が誤っています。")),
    ];

    /// <summary>
    /// 開発の環境の模擬の相手が、どの医療機関でも、ある日に初めて触れられたときに置くレセコンの側の受付（billing-link-m3.md 6.6。#429）。
    /// 患者番号 RS0001 は識別情報が開発の手引きの患者（<see cref="ReceiptPatientKanaMatching"/>・<see cref="ReceiptPatientBirthDate"/>）と合う受付、
    /// RS0002 は合わない受付（識別情報が合わないときの画面を見るため）。どちらも診療科 01、医師コード D0001、受付時刻は秒が0。架空の値だけ。
    /// RS で始まる番号は、ほかの初期データ・試験で使わない。
    /// </summary>
    internal const string ReceiptPatientNumberMatching = "RS0001";

    internal const string ReceiptPatientNumberNotMatching = "RS0002";

    /// <summary>開発の手引きの患者の氏名カナ（画面から、1960/04/01・男で登録して RS0001 を対応づける。性別も照らす。#1636）。</summary>
    internal const string ReceiptPatientKanaMatching = "カクウ　レセタロウ";

    internal const string ReceiptPatientBirthDateText = "1960-04-01";

    internal static readonly DateOnly ReceiptPatientBirthDate = new(1960, 4, 1);

    /// <summary>RS0002 の受付が返す識別情報（手引きの患者と合わない値）。</summary>
    internal const string ReceiptPatientKanaNotMatching = "カクウ　ベツジロウ";

    internal static IReadOnlyList<Zero.ReceiptSystem.Mock.MockPlacedVisit> ReceiptSideVisits()
    {
        static Zero.ReceiptSystem.Mock.MockPlacedVisit Visit(string number, string kana, DateOnly birth, Zero.Modules.BillingLink.ReceiptSex sex, TimeOnly time) => new(
            Zero.Modules.BillingLink.ExternalPatientNumber.TryParse(number, out var n) ? n : throw new InvalidOperationException("開発の患者番号の形が誤っています。"),
            Zero.Modules.BillingLink.ReceiptDepartmentCode.TryParse("01", out var d) ? d : throw new InvalidOperationException("開発の診療科コードの形が誤っています。"),
            time,
            Zero.Modules.BillingLink.ReceiptPhysicianCode.TryParse(PhysicianCodeText(0), out var p) ? p : throw new InvalidOperationException("開発の医師コードの形が誤っています。"),
            new Zero.Modules.BillingLink.ReceiptPatientIdentity(kana, birth, sex));
        return
        [
            Visit(ReceiptPatientNumberMatching, ReceiptPatientKanaMatching, ReceiptPatientBirthDate, Zero.Modules.BillingLink.ReceiptSex.Male, new TimeOnly(9, 0, 0)),
            Visit(ReceiptPatientNumberNotMatching, ReceiptPatientKanaNotMatching, new DateOnly(1971, 7, 7), Zero.Modules.BillingLink.ReceiptSex.Male, new TimeOnly(9, 30, 0)),
        ];
    }

    /// <summary>
    /// 開発の環境の模擬の相手が、どの医療機関でもレセコンの患者の台帳に置く患者（billing-link-m3.md 14.7。#542）。ZERO が持ち主の受付は来院の送信に
    /// 患者の識別情報を載せないので、台帳に識別情報がないと会計の結果の照会が「患者が一致しない」になる。通し試験 CASE-01 の P1（架空 春子。
    /// web/e2e/case01.e2e.ts がレセコンの患者番号 ZQC01P1 を対応づける）の識別情報を置き、場面9の後の照会で伝票を見つけられるようにする。架空の値だけ。
    /// </summary>
    internal const string CasePatientNumber = "ZQC01P1";

    internal static IReadOnlyList<Zero.ReceiptSystem.Mock.MockRegisteredPatient> ReceiptRegisteredPatients() =>
    [
        new(
            Zero.Modules.BillingLink.ExternalPatientNumber.TryParse(CasePatientNumber, out var n) ? n : throw new InvalidOperationException("開発の患者番号の形が誤っています。"),
            new Zero.Modules.BillingLink.ReceiptPatientIdentity("カクウ　ハルコ", new DateOnly(1958, 6, 10), Zero.Modules.BillingLink.ReceiptSex.Female)),
        CheckedPatient(CheckMatchingNumber, CheckKana, new DateOnly(1961, 6, 30), Zero.Modules.BillingLink.ReceiptSex.Male),
        CheckedPatient(CheckDifferentNumber, CheckDifferentKana, new DateOnly(1971, 7, 7), Zero.Modules.BillingLink.ReceiptSex.Female),
        CheckedPatient(CheckWithoutSexNumber, CheckKana, new DateOnly(1961, 6, 30), null),
    ];

    /// <summary>
    /// 患者の照会と照らしを開発の環境で見るための番号（#1636。orca-adapter.md 9.4、billing-link-m3-ui.md 15.8）。氏名カナ「カクウ　テラシ」・1961/06/30・男の患者を
    /// 画面で登録してから、01601（1601 と入れても通る）・01602（3項目とも違う）・01603（レセコンに性別がない）・01609（レセコンにいない）を対応づける。架空の値だけ。
    /// </summary>
    internal const string CheckMatchingNumber = "01601";
    internal const string CheckDifferentNumber = "01602";
    internal const string CheckWithoutSexNumber = "01603";
    internal const string CheckMissingNumber = "01609";
    internal const string CheckKana = "カクウ　テラシ";

    /// <summary>01602 の患者のカナ。画面と応答のどこにも出てはならない（レセコンの側の値。orca-adapter.md 4.1）ので、ほかに現れない目印にする。</summary>
    internal const string CheckDifferentKana = "カクウ　ベツジンメジルシ";

    internal static Zero.Modules.BillingLink.ExternalPatientNumber ReceiptMissingPatient() => CheckNumber(CheckMissingNumber);

    private static Zero.Modules.BillingLink.ExternalPatientNumber CheckNumber(string number) =>
        Zero.Modules.BillingLink.ExternalPatientNumber.TryParse(number, out var n) ? n : throw new InvalidOperationException("開発の患者番号の形が誤っています。");

    private static Zero.ReceiptSystem.Mock.MockRegisteredPatient CheckedPatient(string number, string kana, DateOnly birth, Zero.Modules.BillingLink.ReceiptSex? sex) =>
        new(CheckNumber(number), new Zero.Modules.BillingLink.ReceiptPatientIdentity(kana, birth, sex));

    /// <summary>開発の初期データが対応表に入れる診療科コード（ZERO の符号と同じ値）。開発の環境の模擬の相手が知る診療科コード（#428）。</summary>
    internal static IReadOnlyList<Zero.Modules.BillingLink.ReceiptDepartmentCode> BillingDepartmentCodes() =>
    [
        .. ReceptionModule.DevelopmentDepartments.Select(d =>
            Zero.Modules.BillingLink.ReceiptDepartmentCode.TryParse(d.Code, out var code) ? code : throw new InvalidOperationException("開発の診療科コードの形が誤っています。")),
    ];

    /// <summary>使ってよい構成か確かめ、所有者の接続文字列を返す。だめなら <see cref="InvalidOperationException"/>（DBには触れない）。</summary>
    internal static string EnsureAllowed(IConfiguration configuration, IHostEnvironment environment, string command = Command)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        if (!(environment.IsDevelopment() || environment.IsEnvironment("Testing") || environment.IsEnvironment(DevelopmentCredentialGuard.LocalComposeEnvironment)))
        {
            throw new InvalidOperationException(
                $"{command} は開発・試験の構成でだけ使えます（環境 {environment.EnvironmentName} では使えません。#164）。");
        }

        var owner = configuration.GetConnectionString("ZeroMigration") is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException("接続文字列 ConnectionStrings:ZeroMigration が設定されていません。");

        string? password;
        try
        {
            password = new NpgsqlConnectionStringBuilder(owner).Password;
        }
        catch (ArgumentException)
        {
            password = null;
        }

        if (password is null || !DevelopmentCredentialGuard.DevelopmentPasswords.Contains(password.Trim(), StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                $"{command} は開発用DB（deploy/compose.yaml の資格情報で作ったDB）にだけ使えます。ConnectionStrings:ZeroMigration が開発用の値ではありません（#164）。");
        }

        return owner;
    }
}
