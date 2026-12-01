using Zero.Modules.Platform;

namespace Zero.Api;

internal static class DatabaseMigrator
{
    /// <summary>全モジュールのDBスキーマを最新にする。モジュールを追加したら、ここにそのモジュールの移行処理を足す。</summary>
    public static async Task MigrateAllAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await PlatformModule.MigrateAsync(services, cancellationToken);
    }
}
