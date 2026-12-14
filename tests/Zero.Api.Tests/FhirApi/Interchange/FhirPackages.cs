using System.Diagnostics;

namespace Zero.Api.Tests.FhirApi.Interchange;

/// <summary>
/// 製品の検証の試験が読む FHIR パッケージ（tgz）の置き場所（#307、docs/specs/fhir-interchange.md 7.1）。
/// パッケージはリポジトリにもコンテナにも入れず、試験の前に <c>scripts/fetch-fhir-packages.sh</c> で SHA-256 を照合して取得する。
/// CI のバックエンドのジョブは <c>scripts/verify.sh</c> を通らずに <c>dotnet test</c> を直接呼ぶので、取得の手順はこの部品が、
/// 試験の過程で1回だけ呼ぶ（取得済みで SHA-256 が合えば、手順は外に出ずに終わる）。
/// 取得できない・SHA-256 が合わないときは、検証の試験を飛ばさずに失敗させる（飛ばすと関門が黙って弱くなるため。7.1）。
/// 例外は、クラウドのセッション（環境変数 <c>CLAUDE_CODE_REMOTE=true</c>）で、取得が通信の理由で失敗したとき（手順の終了コード
/// <see cref="NetworkFailureExitCode"/>）だけで、理由を書いて飛ばす（#747。クラウドの環境の網の設定や提供元の都合で届かないことがあるため）。
/// CI と仮想マシン（印がない）、SHA-256 が合わないとき、クラウドでも通信以外の理由で失敗したときは、今までどおり失敗させる。
/// </summary>
internal static class FhirPackages
{
    /// <summary>FHIR 本体・JP Core 1.2.0（スナップショット）・JP の用語集。</summary>
    public const string Core = "hl7.fhir.r4.core-4.0.1.tgz";

    public const string JpCore = "jp-core.r4-1.2.0-snap.tgz";

    public const string Terminology = "jpfhir-terminology.r4-2.2611.0.tgz";

    /// <summary>取得の手順が「通信の理由で取れなかった」ときに返す終了コード（scripts/fetch-fhir-packages.sh）。</summary>
    private const int NetworkFailureExitCode = 3;

    private static readonly Lazy<string> Directory_ = new(EnsureFetched, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>パッケージの置き場所（環境変数 ZERO_FHIR_PACKAGES、既定 ~/.cache/zero-fhir/packages）。初回に取得の手順を呼ぶ。</summary>
    public static string Directory => Directory_.Value;

    private static string EnsureFetched()
    {
        var dest = Environment.GetEnvironmentVariable("ZERO_FHIR_PACKAGES") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "zero-fhir", "packages");
        var script = Path.Combine(RepositoryRoot(), "scripts", "fetch-fhir-packages.sh");
        var start = new ProcessStartInfo("bash")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(script);
        start.Environment["ZERO_FHIR_PACKAGES"] = dest;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("bash を起動できない");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(10)))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException("FHIR パッケージの取得（scripts/fetch-fhir-packages.sh）が10分で終わらない。");
        }

        if (process.ExitCode == NetworkFailureExitCode && Environment.GetEnvironmentVariable("CLAUDE_CODE_REMOTE") == "true")
        {
            Assert.Skip(
                "FHIR パッケージを通信の理由で取得できないクラウドのセッションなので、検証の試験を飛ばす（#747）。CI では流れる。"
                + "環境の網の設定で packages.fhir.org・jpfhir.jp が許されているかを確かめる（docs/process/host-setup.md の「クラウドの環境（ZERO env）」）。"
                + $"\n{stderr.Result}");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"FHIR パッケージを用意できない（scripts/fetch-fhir-packages.sh が {process.ExitCode} で終了）。検証の試験は飛ばさずに失敗させる（docs/specs/fhir-interchange.md 7.1）。"
                + $"外へ出られる所で scripts/fetch-fhir-packages.sh を実行し、{dest} に3つの tgz を置く（docs/process/host-setup.md の「FHIR パッケージ」）。"
                + $"\n{stdout.Result}{stderr.Result}");
        }

        foreach (var file in new[] { Core, JpCore, Terminology })
        {
            if (!File.Exists(Path.Combine(dest, file)))
                throw new InvalidOperationException($"取得の手順は成功したが {file} が {dest} にない。");
        }

        return dest;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Zero.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("リポジトリの根（Zero.slnx）が見つからない");
    }
}
