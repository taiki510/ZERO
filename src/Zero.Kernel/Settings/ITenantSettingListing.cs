using System.Text.Json;

namespace Zero.Kernel.Settings;

/// <summary>
/// 医療機関の設定のうち、ほかのモジュールが持つ設定の定義と今の値を、設定の一覧（<c>GET /api/settings</c>）に並べる口
/// （docs/specs/tenant-settings.md 8節「定義ごとに並べる」。#534 の architect の答え https://github.com/taiki510/ZERO/issues/534#issuecomment-7790073872 ）。
/// <see cref="ITenantSettingWriter"/> と同じく、設定のモジュール（ADR-0014）ができるまでの仮の置き場所で、Access の設定の API だけが使う。
/// 設定を持つモジュールが自分の値を読むときは、この口を通さず自分の表を読む。ほかのモジュールがこの口から他人の設定を読まない（ADR-0014）。
/// 実装は、いまの医療機関（<c>ITenantContext</c>）の値だけを、作業の単位のトランザクションの中で読む。
/// </summary>
public interface ITenantSettingListing
{
    /// <summary>
    /// このモジュールの設定の定義ごとに、定義と今の値を返す（キーの順）。<see cref="ITenantSettingWriter.Keys"/> の全部を返す：安全設定の差の一覧
    /// （staff-administration.md 11.2）もこの口から集めるので、返さない設定は、変えても差に出ない。設定の画面にまだ並べないものは
    /// <see cref="TenantSettingListItem.ShownInSettings"/> を false にする。
    /// </summary>
    Task<IReadOnlyList<TenantSettingListItem>> ListAsync(CancellationToken cancellationToken);
}

/// <summary>設定の一覧の1行。</summary>
/// <param name="Key">設定のキー。</param>
/// <param name="Category">区分（<c>clinicalRule</c>・<c>operation</c> など。tenant-settings.md 3節）。</param>
/// <param name="ValueType">値の型（<c>integer</c> など）。</param>
/// <param name="Min">整数の下限（なければ null）。</param>
/// <param name="Max">整数の上限（なければ null）。</param>
/// <param name="Unit">単位（<c>day</c> など。なければ null）。</param>
/// <param name="DefaultValue">既定値（値なしなら null）。</param>
/// <param name="Value">有効な値（値なしなら null）。読めない保存値は、読めないときの値に倒したもの。</param>
/// <param name="Source">出どころ（<c>stored</c>・<c>default</c>・<c>failSafe</c>。tenant-settings.md 4.4）。</param>
/// <param name="Revision">今の revision（保存したことがなければ 0）。</param>
/// <param name="ShownInSettings">設定の一覧（<c>GET /api/settings</c>）に並べるか。false でも、安全設定の差の一覧には出る。</param>
public sealed record TenantSettingListItem(
    string Key, string Category, string ValueType, int? Min, int? Max, string? Unit, JsonElement? DefaultValue, JsonElement? Value, string Source, long Revision, bool ShownInSettings = true);
