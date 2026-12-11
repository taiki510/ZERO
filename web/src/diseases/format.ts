// 病名の画面の文字（docs/specs/diseases-ui.md 4節）と、表示名の見込み・重なりの判定（5.1節）。
import type { ChangeKind, DiseaseAvailability, DiseaseVersion, ModifierPosition, Outcome } from './api'

/** 転帰の言葉（4.3節。レセプトの転帰の言葉に合わせた【推測：P-09】）。 */
export const outcomeLabels: Record<Outcome, string> = { none: '継続', cured: '治ゆ', discontinued: '中止', transferred: '転医', died: '死亡' }

/** 版の変わり方の言葉（4.2節）。 */
export const changeKindLabels: Record<ChangeKind, string> = { added: '付けた', outcome: '転帰', updated: '主病・疑いの変更', corrected: '訂正' }

/** マスタの印（4.1節）。release-outdated・ok は一覧に出さない。 */
export function availabilityMark(a: DiseaseAvailability): string | null {
  return a === 'disease-unavailable' || a === 'modifier-unavailable' ? 'マスタで廃止' : null
}

export const uncodedMark = 'マスタにない病名'

/** YYYY-MM-DD → YYYY/MM/DD（UI-8-7）。 */
export function formatDay(day: string | null): string {
  return day === null ? '' : day.replaceAll('-', '/')
}

const tokyo = new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false })

/** 確定日時（YYYY/MM/DD HH:mm）。 */
export function formatAt(iso: string): string {
  const parts = Object.fromEntries(tokyo.formatToParts(new Date(iso)).map((p) => [p.type, p.value]))
  return `${parts.year}/${parts.month}/${parts.day} ${parts.hour}:${parts.minute}`
}

/** 前後の空白を除く（サーバーの string.Trim() と同じく、全角の空白も除く）。 */
export function trimName(text: string): string {
  return text.replace(/^[\s　]+|[\s　]+$/gu, '')
}

/**
 * 表示名の見込み。サーバーの `DiseaseStore.DisplayName` と同じ規則。変えるときは両方（規則の正本はサーバー。diseases-ui.md 5.1）。
 * 接頭語（prefix）の名前を並びの順に区切りなしでつなぐ ＋ 病名 ＋ 接尾語（suffix）の名前を並びの順に区切りなしでつなぐ。
 * 病名は、コード化ならマスタの名前、未コード化なら入れた文字の前後の空白（全角を含む）を除いたもの。
 */
export function previewDisplayName(name: { coded: boolean; name: string }, modifiers: readonly { name: string; position: ModifierPosition }[]): string {
  const text = name.coded ? name.name : trimName(name.name)
  return (
    modifiers.filter((m) => m.position === 'prefix').map((m) => m.name).join('') + text + modifiers.filter((m) => m.position === 'suffix').map((m) => m.name).join('')
  )
}

/** 重なりの判定に使う病名の鍵（コード化は符号、未コード化は前後の空白を除いた名前。diseases.md 6.2 の4）。 */
export function sameDiseaseKey(name: { coded: true; code: string } | { coded: false; name: string }): string {
  return name.coded ? `c:${name.code}` : `u:${trimName(name.name)}`
}

/** 一覧の「版・変わり方」の文字（4.1節）。 */
export function versionText(v: DiseaseVersion): string {
  const parts = [`第${v.versionNumber}版`]
  if (v.lastCorrectedVersionNumber !== null) parts.push(`訂正あり（第${v.lastCorrectedVersionNumber}版）`)
  if (v.changedInThisEncounter) parts.push('この受付で確定')
  return parts.join(' ')
}

/** 印の列（4.1節）。文字で並べる。 */
export function marksOf(v: Pick<DiseaseVersion, 'primary' | 'suspected' | 'name' | 'availability'>): string[] {
  const marks: string[] = []
  if (v.primary) marks.push('主病')
  if (v.suspected) marks.push('疑い')
  if (!v.name.coded) marks.push(uncodedMark)
  const a = availabilityMark(v.availability)
  if (a !== null) marks.push(a)
  return marks
}

/** 一覧の並び（4.1節）：継続中を上に、主病 → 開始日の古い順。転帰済みは下に、同じ並び。 */
export function sortRows(rows: readonly DiseaseVersion[]): { open: DiseaseVersion[]; closed: DiseaseVersion[] } {
  const order = (a: DiseaseVersion, b: DiseaseVersion) => Number(b.primary) - Number(a.primary) || a.startedOn.localeCompare(b.startedOn)
  return { open: rows.filter((r) => r.outcome === 'none').sort(order), closed: rows.filter((r) => r.outcome !== 'none').sort(order) }
}
