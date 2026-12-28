using System.Text.Json;
using Zero.Kernel.Identifiers;

namespace Zero.Kernel.Settings;

/// <summary>
/// 設定の表でなく自分のテーブルに持つ値のうち、安全設定の「前回確かめた時点との差」（NFR-013 の2）に載せるものを返す口
/// （docs/specs/tenant-settings.md 5.4。例：予診の入力の確かめの範囲）。差の一覧を作る側（Access）だけが呼ぶ。
/// 実装は、いまの医療機関（<c>ITenantContext</c>）の値だけを、作業の単位のトランザクションの中で読む。
/// 識別子の先頭は、実装した型のアセンブリの名前（<c>Zero.Modules.Records</c> なら <c>records.</c>）に限る。そうでない項目と、
/// ほかと重なる識別子の項目は、写しに入れず、差の一覧に不具合として出る（ほかのモジュールの行を上書き・隠すことを防ぐ）。
/// </summary>
public interface ISecurityReviewContributor
{
    ValueTask<IReadOnlyList<ReviewItem>> GetReviewItemsAsync(CancellationToken cancellationToken);
}

/// <summary>差の一覧に載せる1項目。</summary>
/// <param name="Key">識別子。<c>&lt;モジュール&gt;.&lt;名前&gt;.&lt;行の安定したID&gt;</c>。名前を変えても変わらず、消しても再利用しない ID を使う。</param>
/// <param name="Category">区分（<see cref="TenantSettingListItem.Category"/> と同じ列挙）。</param>
/// <param name="Value">表示用の値。患者・職員を指す値を入れない（写しは消せない表に残る）。</param>
/// <param name="LastChange">最後に変えた職員と時刻（変えていなければ null）。</param>
/// <param name="Revision">値を変えるたびに増える番号。値を元に戻しても戻らないので、間に緩めていたことが差に出る。</param>
public sealed record ReviewItem(string Key, string Category, JsonElement? Value, ReviewItemChange? LastChange = null, long Revision = 0);

/// <summary>項目の最後の変更。</summary>
public sealed record ReviewItemChange(StaffId ChangedBy, DateTimeOffset ChangedAt);
