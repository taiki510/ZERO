// 問診の項目の設定（画面QS）の、入力の確かめと、読み直した今の内容の見分け（docs/specs/questionnaire-intake.md 17.19 の3〜5）。
// 画面は「保存した」「していない」を、送った要求の成り行きでなく、読み直した今の内容だけで言う。
import type { ItemContent, ItemSetting, StandardKind } from './api'
import { freeTextName, standardNames } from './text'

export const nameMax = 40
export const kindText = { presence: 'あり・なし・分からない', text: '文' } as const
export const activeText = (active: boolean) => (active ? '使う' : '使わない')

/** ［足す］が送る標準の項目（サーバーの StandardItems と同じ値。17.19 の5）。 */
export const standardItems: Record<StandardKind, { readonly kind: 'text' | 'presence'; readonly displayOrder: number }> = {
  chief_complaint: { kind: 'text', displayOrder: 1 },
  onset: { kind: 'text', displayOrder: 2 },
  current_medications: { kind: 'presence', displayOrder: 3 },
  allergies: { kind: 'presence', displayOrder: 4 },
}
/** 使わないにできない標準の項目（使わないと、どの患者も「未入力」になる。HZ-610）。 */
export const alwaysUsed = (kind: StandardKind) => kind === 'allergies' || kind === 'current_medications'
/** 標準の項目が、決まった名前か。1文字でも違えば別の名前とみなす（そろえて比べない）。 */
export const hasStandardName = (item: ItemSetting) => item.standardKind === null || item.name === standardNames[item.standardKind]

// ---- 入力の確かめ ----

/** 目に見えない文字：制御文字・書式の文字（ゼロ幅の空白、向きを変える印など）・行と段落の区切り。漢字の字形を選ぶ印は含まない。 */
const invisible = /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u
const everyInvisible = new RegExp(invisible.source, 'gu')
export const hasInvisible = (name: string) => invisible.test(name.trim())
export const invisibleText = '名前に、目に見えない文字が入っています。名前を消して、手で入れ直してください。'
/** 同じ名前かを比べる形：見えない文字を除き、全角と半角の違いをそろえ、前後の空白を落とす。 */
const comparable = (name: string) => name.replace(everyInvisible, '').normalize('NFKC').trim()

/** 名前の誤り。見えない文字を先に確かめ、誤りは1つだけ返す（17.19 の5）。self は、直している項目（自分とは比べない）。 */
export function nameError(raw: string, items: readonly ItemSetting[], self: string | null): string | null {
  const name = raw.trim()
  if (hasInvisible(name)) return invisibleText
  if (name === '') return '名前を入れてください。'
  if (name.length > nameMax) return `名前は ${nameMax}文字までで入れてください（今 ${name.length}文字）。`
  const key = comparable(name)
  // 書き写しの画面のいちばん下に、いつもある欄。同じ名前の項目があると、どちらに書くか見分けられない（HZ-629）
  if (key === comparable(freeTextName)) return `「${freeTextName}」は、書き写しの画面にいつもある欄の名前です。別の名前を入れてください。`
  const same = items.filter((i) => i.itemId !== self && comparable(i.name) === key)
  if (same.length > 0 && same.every((i) => !i.active)) return '同じ名前の項目があります（使わない）。その項目を「使う」に戻すか、別の名前を入れてください。'
  return same.length > 0 || Object.values(standardNames).some((n) => comparable(n) === key) ? '同じ名前の項目があります。別の名前を入れてください。' : null
}
/** 並び順（0〜9999）。読めなければ null。 */
export function parseOrder(raw: string): number | null {
  const digits = raw.normalize('NFKC').trim()
  return /^\d{1,4}$/.test(digits) ? Number(digits) : null
}
export const orderError = '並び順は 0〜9999 の数字で入れてください（例：20）。'
/** 標準の項目に書き写す申告の名前に見えるか（止めずに、欄の下に文を出す。QS-c）。 */
export const looksStandard = (name: string) => name.includes('アレルギー') || name.includes('薬')

/** 足す項目の並び順の始めの値：使わないものも含めた医療機関の項目の最大＋10（標準の項目は数えない）。 */
export const nextOrder = (items: readonly ItemSetting[]) => Math.min(9999, items.reduce((n, i) => (i.standardKind === null ? Math.max(n, i.displayOrder) : n), 0) + 10)
/** 標準の項目を足すときの符号：標準の種類の文字。使われていれば `_2` から番号を付ける。 */
export function standardCode(kind: StandardKind, items: readonly ItemSetting[]): string {
  let code: string = kind
  for (let n = 2; items.some((i) => i.code === code); n++) code = `${kind}_${n}`
  return code
}

// ---- 直している欄 ----

type EditField = 'name' | 'order' | 'active'
export type Edit = {
  /** 直し始めたとき（409 の後は読み直したとき）の内容。送る revision のもと。 */
  readonly base: ItemSetting
  readonly name: string
  readonly order: string
  readonly active: boolean
  /** 「聞くことは同じで、言い方だけを直す」。名前を書き換えるたびに外す。 */
  readonly agreed: boolean
  /** 「今保存されている内容」を添える欄（先に変えられていて、読み直しをまたいだ欄）。 */
  readonly compare: readonly EditField[]
}
export const startEdit = (item: ItemSetting): Edit => ({ base: item, name: item.name, order: String(item.displayOrder), active: item.active, agreed: false, compare: [] })
/** 触った欄（今の内容と違うもの）。前後の空白だけの違いは数えない。 */
export function touchedFields(e: Edit): EditField[] {
  return [
    ...(e.name !== e.base.name && e.name.trim() !== e.base.name.trim() ? ['name' as const] : []),
    ...(e.order !== String(e.base.displayOrder) && parseOrder(e.order) !== e.base.displayOrder ? ['order' as const] : []),
    ...(e.active !== e.base.active ? ['active' as const] : []),
  ]
}
/** 送る内容。触っていない欄は、今の内容をそのまま送る（前から決まりに合わない値があっても、ほかの欄の変更を止めない）。 */
export function contentOf(e: Edit): ItemContent {
  const touched = touchedFields(e)
  return { name: touched.includes('name') ? e.name.trim() : e.base.name, displayOrder: touched.includes('order') ? (parseOrder(e.order) ?? e.base.displayOrder) : e.base.displayOrder, active: e.active }
}
const sameContent = (a: ItemContent, b: ItemContent) => a.name === b.name && a.displayOrder === b.displayOrder && a.active === b.active
/** 送った後に書き換えた欄（読み直せない間も欄は書ける）。読めない並び順も、書き換えたうちに数える。 */
function changedSince(e: Edit, sent: ItemContent): EditField[] {
  const touched = touchedFields(e)
  return [
    ...((touched.includes('name') ? e.name.trim() : e.base.name) !== sent.name ? ['name' as const] : []),
    ...((touched.includes('order') ? parseOrder(e.order) : e.base.displayOrder) !== sent.displayOrder ? ['order' as const] : []),
    ...(e.active !== sent.active ? ['active' as const] : []),
  ]
}
/** 読み直した今の内容に、触った欄だけを載せ替える（送った後に元の内容へ戻した欄も、触った欄）。同じになった欄は、触っていない扱いに戻す。 */
function rebaseEdit(e: Edit, sent: ItemContent, now: ItemSetting): Edit {
  const touched = [...touchedFields(e), ...changedSince(e, sent)]
  const next: Edit = {
    base: now, agreed: false, compare: [],
    name: touched.includes('name') ? e.name : now.name, order: touched.includes('order') ? e.order : String(now.displayOrder), active: touched.includes('active') ? e.active : now.active,
  }
  return { ...next, compare: touchedFields(next) }
}

/**
 * 保存が断られた・結果が分からないときに、読み直した今の内容から分かること。
 * unknown は、前に送った要求が届いたか分からないこと（届いて済んでいれば saved。送った後に入力を直していれば sentOnly：保存されたのは前の内容だけ）。
 * e は、読み直しを待った後の、今の入力。
 */
export type EditFinding =
  | { readonly kind: 'saved' | 'unchanged' | 'renamed' | 'already' }
  | { readonly kind: 'changed' | 'sentOnly'; readonly edit: Edit }
export function findEdit(e: Edit, sent: ItemContent, now: ItemSetting, unknown: boolean): EditFinding {
  const arrived = unknown && sameContent(now, sent)
  if (arrived && changedSince(e, sent).length === 0) return { kind: 'saved' }
  if (now.revision === e.base.revision) return { kind: 'unchanged' }
  // 標準の項目が別の名前になっていたら、状態だけの直しを続けさせない（違う名前のまま使うにしない。QS-b）
  if (!hasStandardName(now)) return { kind: 'renamed' }
  const edit = rebaseEdit(e, sent, now)
  return edit.compare.length === 0 ? { kind: 'already' } : { kind: arrived ? 'sentOnly' : 'changed', edit }
}
/** 「今の内容：名前「たばこを吸うか」、並び順 10、「使う」。」。標準の項目は状態だけ。 */
export const nowText = (i: ItemSetting) => (i.standardKind === null ? `今の内容：名前「${i.name}」、並び順 ${i.displayOrder}、「${activeText(i.active)}」。` : `今の内容：「${activeText(i.active)}」。`)
