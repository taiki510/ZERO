using Zero.Api;
using Zero.Kernel;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.BillingLink;
using Zero.Modules.CareSupport;
using Zero.Modules.FhirApi;
using Zero.Modules.Patients;
using Zero.Modules.Platform;
using Zero.Modules.Reception;
using Zero.Modules.Documents;
using Zero.Modules.Orders;
using Zero.Modules.Records;
using Zero.Modules.Tenancy;

var builder = WebApplication.CreateBuilder(args);

// 運用者の手順（--bootstrap-db・--migrate・--create-tenant など）は、アプリを組み立てずに実行して終わる。
// 手順ごとに要る接続文字列だけを使う（ADR-0013）。
if (await OperatorCommands.TryRunAsync(args, builder.Configuration, builder.Environment, Console.In) is { } exitCode)
{
    return exitCode;
}

// 中継機の後ろに置いたときの接続元の決め方（#146、ADR-0018 の決定1）。設定が合わなければ起動しない。
var reverseProxy = ReverseProxy.Read(builder.Configuration);

builder.Services.AddProblemDetails();
builder.Services.AddZeroKernel(builder.Configuration);
builder.Services.AddPlatformModule();
builder.Services.AddAuditModule();
builder.Services.AddTenancyModule();
builder.Services.AddAccessModule();
builder.Services.AddPatientsModule();
builder.Services.AddReceptionModule();
builder.Services.AddRecordsModule(); // 受付の記録の有無（IEncounterRecordPresence）も登録する（#245）
builder.Services.AddOrdersModule(); // 処方（#421）。受付の取消の口（処方がある）と、記録の確定の口（処方の下書きがある。IEncounterOpenOrderDrafts）も登録する
builder.Services.AddDocumentsModule(); // 文書（#550）。受付の取消の口（生きている文書がある）と、結び付けの取消の知らせが挙げる文書の版の口も登録する
builder.Services.AddBillingLinkModule(builder.Configuration); // 受付一覧の連携の状態（IEncounterBillingStatusSource）も登録する（#246）

// 本体の標準 API の読みの基本形（#308、ADR-0033）。内蔵のクライアント zero-care-support に結び付けた読みの口を登録する（HTTP の口は開けない）。
builder.Services.AddFhirApiModule();

// 診療支援層（継続管理。#273、ADR-0027）。架空の連携元が Development・Testing 以外で構成されていれば、ここで起動を止める（care-followup.md 4.3節）。
builder.Services.AddCareSupportModule(builder.Configuration, builder.Environment);

// 会計連携の部品（M2.5 は模擬の相手だけ）。設定がない・許さない環境なら、ここで起動を止める（visit-flow.md 7.4）。
builder.Services.AddReceiptSystemAdapter(builder.Configuration, builder.Environment);

var app = builder.Build();

DatabaseRoleGuard.EnsureNoExtraCredentials(app.Configuration, app.Environment);
DevelopmentCredentialGuard.EnsureNotUsed(app.Configuration, app.Environment);
ReceptionModule.EnsureDependenciesRegistered(app.Services.GetRequiredService<IServiceProviderIsService>());
RecordsModule.EnsureDependenciesRegistered(app.Services.GetRequiredService<IServiceProviderIsService>());
OrdersModule.EnsureDependenciesRegistered(app.Services.GetRequiredService<IServiceProviderIsService>());
BillingLinkModule.EnsureAdapterRegistered(app.Services.GetRequiredService<IServiceProviderIsService>());
BillingLinkModule.EnsureAdapterTraits(app.Services, mock: ReceiptSystemAdapterRegistration.IsMock(app.Configuration));

// 本番ではアプリ本体とは別の手順（--migrate）でスキーマを更新する。開発とテストでは起動時に更新してよい（移行用の接続で動く）。
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await DatabaseMigrator.MigrateAllAsync(app.Configuration);
}

// 実行用のDB利用者が、行単位のセキュリティの効く利用者であることを確かめる（ADR-0013・ADR-0015）。
await DatabaseRoleGuard.EnsureSafeAsync(app.Configuration.GetConnectionString("Zero")!, CancellationToken.None);

// 接続元を決める（authentication.md 12.2節）。回数の制限・ロックの鍵と監査の記録の接続元が同じ値になるよう、ほかのどのミドルウェアよりも前に置く。
app.UseZeroForwardedHeaders(reverseProxy);
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSecurityHeaders();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();

// 認証なしの入口の上限（#147・#146）。ログインの入口の接続元ごとの制限（L1）と状態確認の同時実行数。セッションの確認（DB）・
// 偽造リクエスト対策・本文の読み取りより前に断るので、認証の前に置く（authentication.md 12.3節の3）。
app.UseRateLimiter();

// 認証・サーバーのセッションの確認・認可（docs/specs/authentication.md）。目印のないエンドポイントは、
// 業務画面に進めるセッションがなければ拒む。認証なしで応答してよいものは AllowAnonymous を付け、
// AccessModule.AnonymousEndpoints に載せる（NFR-001 の3）。
app.UseAccess();

app.MapGet("/healthz", () => Results.Ok(new { status = "alive" })).AllowAnonymous();

// GET 以外のAPIは、既定で偽造リクエスト対策のトークンを求める（ADR-0005。エンドポイントごとに付け忘れないため）。
var api = app.MapGroup("/api").RequireAntiforgeryForWrites();
api.MapPlatformEndpoints();
api.MapAccessEndpoints();
api.MapAuditEndpoints();
api.MapPatientsEndpoints();
api.MapReceptionEndpoints();
api.MapRecordsEndpoints();
api.MapOrdersEndpoints();
api.MapDocumentsEndpoints();
api.MapBillingLinkEndpoints();
api.MapCareSupportEndpoints(app.Environment);

// 存在しないAPIは404を返す。それ以外の未知のパスは画面（SPA）に渡す。
app.MapFallback("/api/{**path}", () => Results.NotFound()).AllowAnonymous().WithMetadata(DoesNotExtendSessionMetadata.Instance);
app.MapFallbackToFile("index.html").AllowAnonymous();

await app.RunAsync();
return 0;

/// <summary>結合テスト（WebApplicationFactory）から参照するための宣言。</summary>
public partial class Program;
