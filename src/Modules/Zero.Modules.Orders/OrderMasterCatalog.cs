using System.Text;

namespace Zero.Modules.Orders;

/// <summary>マスタの目録の1つの版（種類, 出典, 版, 公開日, 要約値）と、その版を持つ埋め込みのファイル（資源の名前）。</summary>
internal sealed record OrderMasterRelease(string Kind, string Source, string Version, DateOnly PublishedOn, string ContentSha256, string Resource);

/// <summary>
/// マスタの目録（docs/specs/tenant-export.md 15.3、ADR-0039 の決定2）。取り込み先の ZERO が持つマスタのファイルの一覧で、Orders のアセンブリに埋め込んだ
/// <c>Masters/*.json</c> だけを持つ。取り込みは、書き出しが参照する (種類, 出典, 版) をここから探し、要約値と公開日が同じことを確かめてから読み込む（15.5 の (M)）。
/// 設定・環境変数・コマンドの引数・試験のときだけ目録を差し替える口は作らない（同じ出典・版で中身の違うマスタを持ち込む道になるため）。
/// 一度埋め込んだ版のファイルは、中身を変えず、消さない（古い書き出しの取り込みが止まる。HZ-310。試験 OrderMasterCatalog_EmbeddedReleasesAreNeverChangedOrRemoved）。
/// </summary>
internal static class OrderMasterCatalog
{
    private const string ResourcePrefix = "Zero.Modules.Orders.Masters.";

    private static readonly Lazy<IReadOnlyList<OrderMasterRelease>> AllReleases = new(Load);

    /// <summary>目録の全部の版（種類・出典・版の順）。</summary>
    public static IReadOnlyList<OrderMasterRelease> Releases => AllReleases.Value;

    /// <summary>その (種類, 出典, 版) の版。目録になければ null。</summary>
    public static OrderMasterRelease? Find(string kind, string source, string version) =>
        Releases.FirstOrDefault(r => r.Kind == kind && r.Source == source && r.Version == version);

    /// <summary>埋め込みのファイルの中身（JSON の文字列）。</summary>
    public static string ReadJson(OrderMasterRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        return ReadResource(release.Resource);
    }

    private static List<OrderMasterRelease> Load()
    {
        var result = new List<OrderMasterRelease>();
        var assembly = typeof(OrderMasterCatalog).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
                     .Order(StringComparer.Ordinal))
        {
            foreach (var (kind, source, version, publishedOn, sha, _) in OrdersModule.MasterReleasesOf(ReadResource(resource)))
            {
                if (result.Any(r => r.Kind == kind && r.Source == source && r.Version == version))
                {
                    // 同じ (種類, 出典, 版) を2つのファイルに置かない（どちらを読むかが決まらない）。
                    throw new InvalidOperationException("マスタの目録に、同じ種類・出典・版のファイルが2つあります。");
                }

                result.Add(new OrderMasterRelease(kind, source, version, publishedOn, sha, resource));
            }
        }

        return result.OrderBy(r => r.Kind, StringComparer.Ordinal).ThenBy(r => r.Source, StringComparer.Ordinal).ThenBy(r => r.Version, StringComparer.Ordinal).ToList();
    }

    private static string ReadResource(string resource)
    {
        using var stream = typeof(OrderMasterCatalog).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("マスタの目録のファイルが見つかりません。");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
