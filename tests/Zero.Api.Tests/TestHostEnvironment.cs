using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Zero.Api.Tests;

/// <summary>運用者のコマンドや起動時の確かめに渡す、環境の名前だけを持つ入れ物。</summary>
internal sealed class TestHostEnvironment(string name) : IHostEnvironment
{
    public static readonly TestHostEnvironment Testing = new("Testing");

    public string EnvironmentName { get; set; } = name;

    public string ApplicationName { get; set; } = "Zero.Api";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
