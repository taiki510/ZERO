using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Authorization;

/// <summary>
/// NFR-011 の1（利用者の端末に必要なのは対応するブラウザだけで、専用ソフトのインストールや管理者権限を要求しない。ADR-0001 の構成で満たす）。
/// リポジトリのファイルだけを読むので、実装がなくても今から通る（Pending にしない）。#85 の受入条件1（NFR-011 のすべての条件に自動テスト）。
/// </summary>
public sealed class ClientRequirementsTests
{
    // 端末に入れる専用ソフトを作る部品（デスクトップの殻、ネイティブの拡張の組み立て）。画面の依存に入っていてはいけない。
    private static readonly string[] ClientShellPackages =
    [
        "electron", "electron-builder", "electron-forge", "@electron-forge/cli", "nw", "nw-builder", "@tauri-apps/cli", "@tauri-apps/api",
        "neutralino", "@neutralinojs/lib", "pkg", "nexe", "node-gyp", "node-pre-gyp", "cordova", "@capacitor/core",
    ];

    private static readonly string[] PackageSections = ["dependencies", "devDependencies", "optionalDependencies", "peerDependencies"];

    private static readonly string[] ShippedFolders = ["web", "deploy"];

    // 端末に配って入れさせる形式（Windows・macOS・Linux のインストーラや実行形式）。
    private static readonly string[] InstallerExtensions = [".msi", ".msix", ".exe", ".dmg", ".pkg", ".appimage", ".deb", ".rpm", ".apk"];

    [Fact]
    [Trait("Req", "NFR-011-1")]
    public void NFR011_1_the_screen_depends_on_no_package_that_builds_a_desktop_or_native_client()
    {
        var package = JsonNode.Parse(File.ReadAllText(Path.Combine(FindRepositoryRoot(), "web", "package.json")))!.AsObject();
        var names = PackageSections
            .SelectMany(section => package[section] is JsonObject o ? o.Select(kv => kv.Key) : [])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Empty(names.Intersect(ClientShellPackages, StringComparer.OrdinalIgnoreCase));
        Assert.Null(package["bin"]); // 端末で実行するコマンドを配らない
    }

    [Fact]
    [Trait("Req", "NFR-011-1")]
    public void NFR011_1_the_repository_ships_no_installer_or_executable_for_the_users_terminal()
    {
        var root = FindRepositoryRoot();
        var shipped = ShippedFolders
            .Select(d => Path.Combine(root, d))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => InstallerExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();

        Assert.Empty(shipped);
    }

    [Fact]
    [Trait("Req", "NFR-011-1")]
    public void NFR011_1_the_screen_entry_is_an_ordinary_page_a_browser_opens_and_does_not_ask_to_install_a_dedicated_app()
    {
        var root = FindRepositoryRoot();
        var index = File.ReadAllText(Path.Combine(root, "web", "index.html"));

        Assert.Contains("<script type=\"module\"", index, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(root, "web", "public", "manifest.json")), "専用アプリとして入れさせる定義を置かない");
        Assert.False(File.Exists(Path.Combine(root, "web", "public", "manifest.webmanifest")), "専用アプリとして入れさせる定義を置かない");
    }

    [Fact]
    [Trait("Req", "NFR-011-1")]
    public void NFR011_1_the_container_serves_the_screen_from_the_same_origin_and_the_clients_need_nothing_but_the_url()
    {
        // ADR-0001 の構成：Vite で静的にビルドし、ASP.NET Core が同じオリジンで配信する。配布物に端末向けの手順を含めない。
        var root = FindRepositoryRoot();
        var dockerfile = File.ReadAllText(Path.Combine(root, "deploy", "Dockerfile"));

        Assert.Contains("npm run build", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("choco install", dockerfile, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("msiexec", dockerfile, StringComparison.OrdinalIgnoreCase);
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("リポジトリの根が見つからない");
    }
}
