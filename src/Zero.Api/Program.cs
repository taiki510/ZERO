using Zero.Api;
using Zero.Modules.Platform;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddPlatformModule(builder.Configuration);

var app = builder.Build();

// 本番ではアプリ本体とは別の手順（--migrate）でスキーマを更新する。開発とテストでは起動時に更新してよい。
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await DatabaseMigrator.MigrateAllAsync(app.Services);
    return;
}

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await DatabaseMigrator.MigrateAllAsync(app.Services);
}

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

/// <summary>結合テスト（WebApplicationFactory）から参照するための宣言。</summary>
public partial class Program;
