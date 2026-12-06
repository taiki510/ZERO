[assembly: AssemblyFixture(typeof(Zero.Api.Tests.TemplateCleanup))]

namespace Zero.Api.Tests;

/// <summary>
/// 試験のひな形のDB（<see cref="TestDatabase.FromMigratedTemplate"/>、#357）を、テストの処理の終わりに片付ける。
/// xUnit v3 のアセンブリ単位の部品で、すべての試験が終わった後に1回だけ DisposeAsync が呼ばれる。
/// 処理が途中で殺されたときは残る（試験1件ごとのDBと同じ。名前は zero_test_template_ で始まる）。
/// </summary>
public sealed class TemplateCleanup : IAsyncDisposable
{
    private static string? _created;

    internal static void Created(string name) => _created = name;

    public async ValueTask DisposeAsync()
    {
        if (_created is { } name)
        {
            await TestDatabase.DropTemplateAsync(name);
        }
    }
}
