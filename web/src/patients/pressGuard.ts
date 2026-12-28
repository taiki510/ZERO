// 表示が替わった直後の、続けての押しを受けない（#1273・#820。UI-5-2・UI-5-6）。
// 押したボタンの場所に別の意味のボタンが来たとき、読む前に2回目が当たって送られるのを止める。

/** 替わった後、続けて押した2回目を受けない長さ。 */
const REPLACED_GUARD_MS = 1000

/**
 * 押しを受けてよいか。続けての押し（ダブルクリックの2回目以降）と、替わってから1秒までのマウスの押しは受けず、受けなかった押しから数え直す。
 * キーボードの押し（detail が 0）は受ける。替わったときと、受けなかったときに、画面がフォーカスを読むべき文（知らせ・見出し）へ移すので、
 * そこからボタンまで職員が進んで押したものになる。
 * @param replacedAt 替わった時刻（performance.now()）。受けなかったら、その押しの時刻に書き換える。
 * @param clicks 押しの回数（MouseEvent の detail）。
 */
export function takesPress(replacedAt: { current: number | null }, clicks: number): boolean {
  if (clicks === 0 || replacedAt.current === null) return true
  const now = performance.now()
  if (clicks === 1 && now - replacedAt.current >= REPLACED_GUARD_MS) return true
  replacedAt.current = now
  return false
}
