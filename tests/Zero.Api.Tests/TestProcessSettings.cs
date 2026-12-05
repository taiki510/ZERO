using System.Runtime.CompilerServices;

namespace Zero.Api.Tests;

/// <summary>
/// 試験のプロセス全体に効かせる設定。試験のどのコードよりも先に動く（モジュールの初期化）。
/// </summary>
internal static class TestProcessSettings
{
    /// <summary>
    /// 試験で起動するアプリに、設定ファイル（appsettings*.json）の変更を監視させない（#303）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 既定の WebApplication.CreateBuilder は、設定ファイルを reloadOnChange つきで読み、アプリ1つごとに
    /// ファイル監視（Linux では inotify のインスタンス）を作る。試験はアプリを数十個並行して起動するので、
    /// 1回の試験だけで数十個を使い、並行する担当が verify.sh を流すと、ホストの利用者ごとの上限
    /// （fs.inotify.max_user_instances、既定128）に届いて大量に落ちた（#292・#303）。
    /// </para>
    /// <para>
    /// 試験の中で設定ファイルを書き換えて再読み込みを確かめるものはないので、監視は要らない。
    /// 監視を止める口は .NET の host の設定 hostBuilder:reloadConfigOnChange で、環境変数
    /// DOTNET_hostBuilder__reloadConfigOnChange で渡せる（CreateBuilder がアプリの設定を組み立てる前に
    /// 読むので、WebApplicationFactory の UseSetting では間に合わない）。製品のアプリの既定は変えない。
    /// 効いていることは ConfigurationWatchTests が確かめる。
    /// </para>
    /// </remarks>
    [ModuleInitializer]
    internal static void DisableConfigurationReload()
        => Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
}
