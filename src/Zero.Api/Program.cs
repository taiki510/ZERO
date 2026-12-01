using Zero.Api;
using Zero.Kernel;
using Zero.Modules.Platform;
using Zero.Modules.Tenancy;

var builder = WebApplication.CreateBuilder(args);

// 運用者の手順（--bootstrap-db・--migrate・--create-tenant など）は、アプリを組み立てずに実行して終わる。
// 手順ごとに要る接続文字列だけを使う（ADR-0013）。
if (await OperatorCommands.TryRunAsync(args, builder.Configuration) is { } exitCode)
{
    return exitCode;
}

builder.Services.AddProblemDetails();
builder.Services.AddZeroKernel(builder.Configuration);
builder.Services.AddPlatformModule(builder.Configuration);
builder.Services.AddTenancyModule();

var app = builder.Build();

DatabaseRoleGuard.EnsureNoExtraCredentials(app.Configuration, app.Environment);

// 本番ではアプリ本体とは別の手順（--migrate）でスキーマを更新する。開発とテストでは起動時に更新してよい（移行用の接続で動く）。
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await DatabaseMigrator.MigrateAllAsync(app.Configuration);
}

// 実行用のDB利用者が、行単位のセキュリティの効く利用者であることを確かめる（ADR-0013・ADR-0015）。
await DatabaseRoleGuard.EnsureSafeAsync(app.Configuration.GetConnectionString("Zero")!, CancellationToken.None);

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSecurityHeaders();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/healthz", () => Results.Ok(new { status = "alive" }));

var api = app.MapGroup("/api");
api.MapPlatformEndpoints();

// 存在しないAPIは404を返す。それ以外の未知のパスは画面（SPA）に渡す。
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html");

await app.RunAsync();
return 0;

/// <summary>結合テスト（WebApplicationFactory）から参照するための宣言。</summary>
public partial class Program;
