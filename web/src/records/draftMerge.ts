// 下書きの保存が、別の画面の保存と重なったときの決め方と文（#1598。docs/specs/visit-flow.md 14.6.1、nutrition-records.md 15.11）。
// 診察の記録と栄養指導の記録で共用する。欄の値は、画面に出すとおりの文字で比べる（日時・時刻・形は、呼ぶ側が同じ書き方の文字にそろえて渡す）。
// 「元」はこの画面が最後に読んだ・保存できた内容、「保存」は読み直した内容、「画面」は読み直しが届いた時点の欄の値。

/** 欄の呼び方（見出し・ボタン・読み上げの名前に使う）。 */
export type FieldNoun = '文' | '日時' | '理由' | '時刻' | '時間' | '形'
export type FieldName = {
  readonly key: string
  /** 欄の名前（「A（評価）」「診療の日時」）。 */
  readonly label: string
  /** 見出しの行に2つか3つ並べるときの短い名前（「A」「日時」）。 */
  readonly short: string
  readonly noun: FieldNoun
}

/** same：同じ。server：別の画面の内容に替える。mine：この画面の入力を残す。choose：両方で変わったので、職員が選ぶ。 */
export type Decision = 'same' | 'server' | 'mine' | 'choose'

/**
 * 文を「。」か改行で区切り、前後の空白と空の文を除く。文の途中の空白はそのまま（数字の間の空白は読みが変わる）。
 * 「。」は文の一部として残す（「前の評価」と「前の評価。」は違う文）。
 */
export const sentencesOf = (text: string): readonly string[] =>
  text
    .split(/(?<=。)|\r?\n|\r/)
    .map((s) => s.trim())
    .filter((s) => s !== '')

const sameList = (a: readonly string[], b: readonly string[]) => a.length === b.length && a.every((x, i) => x === b[i])

/** 欄1つの決め方。sent：結果の分からない保存で送った値（前の保存が届いていたかもしれない。#1521）。 */
export function decide({ base, server, mine, sent = [], sentences }: { base: string; server: string; mine: string; sent?: readonly string[]; sentences: boolean }): Decision {
  if (server === mine) return 'same'
  // 保存されている値が、元のまま・自分が送った値のどれか：別の画面では変わっていない
  if (server === base || sent.includes(server)) return 'mine'
  // 元と違う値を送っていた欄は、今の値が元と同じでも触った欄（消したはずの文を戻さない）
  if (mine === base && sent.every((v) => v === base)) return 'server'
  // 改行・空行・行の前後の空白だけの違いは、違う所を示せないので選ばせない
  if (sentences && sameList(sentencesOf(server), sentencesOf(mine))) return 'mine'
  return 'choose'
}

/** 左右の違う所。head・tail は前と後ろで同じ文、server・mine はそれを除いた「違う文」。 */
export type Difference = { readonly head: readonly string[]; readonly tail: readonly string[]; readonly server: readonly string[]; readonly mine: readonly string[] }

export function differenceOf(server: string, mine: string): Difference {
  const a = sentencesOf(server)
  const b = sentencesOf(mine)
  let head = 0
  while (head < a.length && head < b.length && a[head] === b[head]) head++
  let tail = 0
  while (tail < a.length - head && tail < b.length - head && a[a.length - 1 - tail] === b[b.length - 1 - tail]) tail++
  return { head: a.slice(0, head), tail: a.slice(a.length - tail), server: a.slice(head, a.length - tail), mine: b.slice(head, b.length - tail) }
}

/** 片方に違う文がないときの言葉。元にあった文がないなら消した、そうでなければ、もう片方で足しただけ。 */
export function missingText(side: 'server' | 'mine', text: string, other: readonly string[], base: string): string {
  const before = sentencesOf(base)
  const erased = other.some((s) => before.includes(s)) || (sentencesOf(text).length === 0 && before.length > 0)
  if (!erased) return '（この文はありません）'
  return side === 'mine' ? '（この画面では、ここの文を消しています）' : '（別の画面では、ここの文を消しています）'
}

/**
 * 選ばなかった文を残すか。残さないのは、写すものがないとき（空か、選んだほうに同じ文が同じ並びで続けて入っている）だけ。
 * 並びが違えば残す（「右膝／腫脹あり／左膝／腫脹なし」と「右膝／腫脹なし／左膝／腫脹あり」は、文の集まりは同じでも意味が逆。PR #1605 の臨床安全 R3）。
 */
export function worthKeeping(unchosen: string, chosen: string, sentences: boolean): boolean {
  if (unchosen.trim() === '') return false
  if (!sentences) return unchosen !== chosen
  const left = sentencesOf(unchosen)
  const all = sentencesOf(chosen)
  for (let at = 0; at + left.length <= all.length; at++) if (left.every((s, i) => s === all[at + i])) return false
  return true
}

// ---- 選ぶ欄 ----

/** 両方で変わった欄（選ばせる内容。文字は画面に出すとおり）。 */
export type Choice = FieldName & { readonly server: string; readonly mine: string; readonly base: string }
export type Side = 'server' | 'mine'
export type Picks = Readonly<Record<string, Side>>
export const noPicks: Picks = {}

const isProse = (noun: FieldNoun): boolean => noun === '文' || noun === '理由'
/** 文に分けて比べる欄か（日時・時刻・時間・形は1つの値として比べる）。 */
export const comparesSentences = isProse

/** 「選んでいない欄」に、1つだけでも全部の名前を出せる長さ（「O（診察・検査で分かったこと）」は、3列の幅でボタンを面の外へ押し出す。CF-V4）。 */
const longestLabel = 10
/** 見出しの行の「選んでいない欄：…」（全部選んだら空）。1段に収めるため、2つか3つと、名前の長い欄は短い名前、4つ以上は数だけにする。 */
export function unpickedText(choices: readonly Choice[], picks: Picks): string {
  const left = choices.filter((c) => picks[c.key] === undefined)
  if (left.length === 0) return ''
  const what = left.length === 1 && left[0].label.length <= longestLabel ? left[0].label : left.length < 4 ? left.map((c) => c.short).join('・') : `${left.length}つ`
  return `選んでいない欄：${what}`
}

/** 別の画面の文がどこから来たか。maybeMine：結果を確かめられなかった、この画面の保存かもしれない。 */
export const serverOrigin = (at: string, maybeMine: boolean): string => (maybeMine ? `${at} に保存されていたもの` : `別の画面で ${at} に保存したもの`)
export const mineOrigin = 'この画面で書いたもの'

/** 選ばなかった文の項目（出所ごと）。 */
export function unchosenOf(choices: readonly Choice[], picks: Picks): { readonly [side in Side]: readonly { readonly label: string; readonly text: string }[] } {
  const of = (side: Side) =>
    choices.filter((c) => picks[c.key] !== side && worthKeeping(c[side], c[side === 'server' ? 'mine' : 'server'], isProse(c.noun))).map((c) => ({ label: c.label, text: c[side] }))
  return { server: of('server'), mine: of('mine') }
}

// ---- 知らせの文 ----

/** 重なったことで止めた操作。 */
export type Stopped = 'finalize' | 'discard' | 'revert'
export const stoppedHead: Record<Stopped, string> = { finalize: 'まだ確定へ進んでいません。', discard: '何も破棄していません。', revert: '状態を戻していません。' }
const stoppedTail = (button: string) => `内容を確かめて、もう一度［${button}］を押してください。`
const checkReason = '訂正の理由が、直したところの全部に合っているか、確かめてください。'

/** 取り込んだ結果。names：替えた欄と引用の違い。left：残した欄。notes：引用の注記。reason：訂正の理由を確かめさせるか。 */
export type Taken = {
  /** 最後に読んだ、別の画面の保存の時刻。 */
  readonly at: string
  readonly taken: readonly { readonly at: string; readonly names: readonly string[] }[]
  readonly left: readonly string[]
  readonly notes: readonly string[]
  readonly reason: boolean
}

/**
 * 前の取り込みの知らせがまだ出ている間に重なった：前に取り込んだ欄も書き続ける（読む前に消さない）。
 * ownNow は、今回この画面の入力を残した欄と、職員が選ぶ欄の名前。今の値は別の画面のものと限らないので、前の「取り込みました」から外す。
 */
export function addTaken(before: Taken | null, next: Taken, ownNow: readonly string[] = []): Taken {
  if (before === null) return next
  const now = new Set([...next.taken.flatMap((t) => t.names), ...ownNow])
  const earlier = before.taken.map((t) => ({ at: t.at, names: t.names.filter((n) => !now.has(n)) })).filter((t) => t.names.length > 0)
  const notes = [...before.notes.filter((n) => !next.notes.includes(n)), ...next.notes]
  // 同じ時刻の分は1つの文にまとめる
  const taken: { at: string; names: readonly string[] }[] = []
  for (const t of [...earlier, ...next.taken]) {
    const same = taken.find((x) => x.at === t.at)
    if (same === undefined) taken.push({ ...t })
    else same.names = [...same.names, ...t.names]
  }
  return { ...next, taken, notes }
}

/** 取り込んだことの知らせ。替えた欄も引用の違いもなければ空（確定・破棄を止めたときは、いつも書く）。 */
export function takenText(t: Taken, stopped: Stopped | null, button: string): string {
  const something = t.taken.length > 0 || t.notes.length > 0
  const body = something
    ? [
        ...t.taken.map((x) => `別の画面であなたが ${x.at} に保存した内容を取り込みました：${x.names.join('、')}。`),
        t.left.length > 0 ? `この画面で書いた ${t.left.join('、')}は残っています。` : '',
        ...t.notes,
        t.reason ? checkReason : '',
      ].join('')
    : stopped === null
      ? ''
      : `この下書きは、あなたが ${t.at} に保存しています。`
  return stopped === null ? body : `${stoppedHead[stopped]}${body}${stoppedTail(button)}`
}

/** 欄を選ばせるときの知らせ。 */
export function chooseText(c: { readonly at: string; readonly maybeMine: boolean; readonly taking: readonly string[]; readonly notes: readonly string[]; readonly reason: boolean }, stopped: Stopped | null): string {
  return [
    stopped === null ? '' : stoppedHead[stopped],
    c.maybeMine ? `この下書きは、あなたが ${c.at} に保存しています（結果を確かめられなかった、この画面の保存かもしれません）。` : `この下書きは、別の画面であなたが ${c.at} に保存しています。`,
    'この画面の入力は、まだ保存されていません。両方で変わった欄は、残す文を選んでください。選ばなかった文は、この画面に残ります（画面をロックすると消えます）。',
    c.taking.length > 0 ? `${c.taking.join('、')}は、別の画面の内容を取り込みます。` : '',
    ...c.notes,
    c.reason ? checkReason : '',
  ].join('')
}

// ---- 読み直した後の、欄の決め方のまとめと、画面が持つもの ----

export type FieldInput = FieldName & { readonly base: string; readonly server: string; readonly mine: string; readonly sent: readonly string[] }
export type FieldsMerged = { readonly decisions: Readonly<Record<string, Decision>>; readonly choices: readonly Choice[]; readonly taken: readonly FieldInput[]; readonly left: readonly FieldInput[] }

export function mergeFields(fields: readonly FieldInput[]): FieldsMerged {
  const decided = fields.map((f) => ({ f, how: decide({ ...f, sentences: isProse(f.noun) }) }))
  const of = (how: Decision) => decided.filter((d) => d.how === how).map((d) => d.f)
  return { decisions: Object.fromEntries(decided.map(({ f, how }) => [f.key, how])), choices: of('choose'), taken: of('server'), left: of('mine') }
}

/** 取り込んだことの知らせと、替えた欄の印（欄の key → 時刻）。知らせの文が空でも、重なったこと自体は持つ（確定・破棄を止めたときに書く）。 */
export type MergeView = { readonly taken: Taken; readonly marks: Readonly<Record<string, string>>; readonly stopped: Stopped | null }
/** 欄を選ぶのを待っているところ。set は読み直すたびに変わる番号。 */
export type Choosing = {
  readonly set: number
  readonly at: string
  readonly maybeMine: boolean
  readonly choices: readonly Choice[]
  readonly merged: MergeView
  readonly stopped: Stopped | null
}

/** 読み直した結果から、画面に出すもの（before は、まだ出ている前の取り込み）。quotes は引用の違い。 */
export function viewOf(f: FieldsMerged, at: string, before: MergeView | null, correction: boolean, quotes: { readonly changed: string | null; readonly notes: readonly string[] } = { changed: null, notes: [] }): MergeView {
  const names = [...f.taken.map((x) => x.label), ...(quotes.changed === null ? [] : [quotes.changed])]
  const taken = addTaken(before?.taken ?? null, { at, taken: names.length === 0 ? [] : [{ at, names }], left: f.left.map((x) => x.label), notes: quotes.notes, reason: correction }, [...f.left, ...f.choices].map((x) => x.label))
  const own = new Set([...f.left, ...f.choices].map((x) => x.key))
  const earlier = Object.entries(before?.marks ?? {}).filter(([key]) => !own.has(key))
  return { taken, marks: { ...Object.fromEntries(earlier), ...Object.fromEntries(f.taken.map((x) => [x.key, at])) }, stopped: null }
}

/** 欄を書き始めたら、その欄の印を外す（同じなら同じものを返す）。 */
export function withoutMark(view: MergeView | null, key: string): MergeView | null {
  if (view === null || view.marks[key] === undefined) return view
  return { ...view, marks: Object.fromEntries(Object.entries(view.marks).filter(([k]) => k !== key)) }
}

/** 選ぶときの知らせ（b の欄の名前は、今回の読み直しの分だけを書く）。 */
export const choosingText = (c: Choosing): string =>
  chooseText({ at: c.at, maybeMine: c.maybeMine, taking: c.merged.taken.taken.filter((t) => t.at === c.at).flatMap((t) => t.names), notes: c.merged.taken.notes, reason: c.merged.taken.reason }, c.stopped)

/** 選ばなかった文の、残すもの（出所ごとに1件。なければ空）。 */
export function unchosenInputs(c: Choosing, picks: Picks): readonly { readonly from: string; readonly items: readonly { readonly label: string; readonly text: string }[] }[] {
  const rest = unchosenOf(c.choices, picks)
  return [
    { from: serverOrigin(c.at, c.maybeMine), items: rest.server },
    { from: mineOrigin, items: rest.mine },
  ].filter((k) => k.items.length > 0)
}
