using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Zero.Api.Tests;

/// <summary>
/// #303：試験で起動するアプリが設定ファイルを監視しない（ホストの inotify の上限を使い切らない）ことを確かめる。
/// </summary>
[TestClass(DisableParallelization = true)] // 1つのアプリ・DBをクラスの試験で共有するので、ほかの試験と重ねない（TestParallelization.cs、#380）
public sealed class ConfigurationWatchTests(ZeroApiFactory factory) : IClassFixture<ZeroApiFactory>
{
    [Fact]
    public void Issue303_test_app_reads_settings_files_without_watching_them()
    {
        var configuration = (IConfigurationRoot)factory.Services.GetRequiredService<IConfiguration>();

        var fileSources = configuration.Providers
            .OfType<FileConfigurationProvider>()
            .Select(provider => provider.Source)
            .ToList();

        // 設定ファイルを読んでいること自体は変えない（空の一覧で素通りしないように確かめる）。
        Assert.Contains(fileSources, source => source.Path == "appsettings.json");
        Assert.All(fileSources, source => Assert.False(source.ReloadOnChange, $"{source.Path} を監視している"));
    }
}
