// 問診の画面の文と、版の間の差（questionnaire-intake.md 17.5〜17.11）。文は設計の写し。差は文字の比べだけで、診療上の判断をしない。
import { roleLabel } from '../auth/roles'
import { staffName, type StaffRef } from '../patients/api'
import { formatDateTime, formatTime } from '../ui/format'
import {
  standardOrder, type Answer, type Change, type ChangeKind, type Confirmation, type Entry, type History, type HistoryEntry, type ImageKind, type Presence, type Questionnaire, type QuestionnaireImage, type RemovalReason, type StandardAnswer, type StandardKind,
} from './api'

export const standardNames: Record<StandardKind, string> = { allergies: 'アレルギー', current_medications: '服用中の薬', chief_complaint: '主訴', onset: '症状が始まった時期' }
export const presenceText: Record<Presence, string> = { yes: 'あり', no: 'なし', unknown: '分からない' }
export const imageKindText: Record<ImageKind, string> = { questionnaire: '問診票', brought_document: '持参の書類' }
export const removalText: Record<RemovalReason, string> = { wrong_patient: '別の患者のもの', unreadable: '読めない', duplicate: '同じ画像の重複', other: 'その他' }
export const unanswered = '未入力'
export const freeTextName = '自由記述'

const changeTexts: Record<ChangeKind, string> = {
  linked: '結び付けた', unlinked: '結び付けを取り消した', entry_saved: '書き写しを直した', image_attached: '画像を添付した', image_transferred: '画像を移した', image_removed: '画像を取り除いた',
}
/** 変更の言葉。最初の版の書き写しは「書き写した」（17.6）。 */
export const changeText = (kind: ChangeKind, versionNumber?: number): string => (kind === 'entry_saved' && versionNumber === 1 ? '書き写した' : changeTexts[kind])
export const lastChangeText = (q: Questionnaire): string => changeText(q.lastChangeKind, q.entry?.versionNumber)
/** 「10:06、画像を添付した」。 */
export const lastChange = (q: Questionnaire): string => `${formatTime(q.lastChangedAt)}、${lastChangeText(q)}`

export type StateText = { readonly text: string; readonly kind: 'unconfirmed' | 'acknowledged' }
type Content = { readonly entry: Entry | null; readonly images: readonly QuestionnaireImage[] }
/** 画像も書き写しもない（確認済みにできない）。 */
export const isBlank = (q: Content): boolean => q.entry === null && q.images.length === 0
/** 中身のない問診（17.6・17.8）：一度も確認済みにしておらず、画像も書き写しもない。確認済みにした後で空になった問診には当てはめない。 */
export const hasNoContent = (q: Content & { readonly confirmation: Confirmation }): boolean => q.confirmation.state === 'unconfirmed' && isBlank(q)
/** 確認の状態。変わった後は「確認済み」とだけ出さない（17.6、HZ-612）。中身のない問診は、確認待ちと読ませない。 */
export function stateText(q: Content & { readonly confirmation: Confirmation }): StateText {
  const { confirmation } = q
  if (hasNoContent(q)) return { text: '問診票（中身なし）', kind: 'unconfirmed' }
  if (confirmation.state === 'confirmed') return { text: '確認済み', kind: 'acknowledged' }
  return { text: confirmation.state === 'unconfirmed' ? '未確認' : '未確認（変更あり）', kind: 'unconfirmed' }
}
/** 左の行き先の列の「問診（…）」の括弧の中。中身のない問診は「問診（中身なし）」（括弧を重ねない）。 */
export const navText = (q: Content & { readonly confirmation: Confirmation }): string => (hasNoContent(q) ? '中身なし' : stateText(q).text)
/** 「確認済み：架空 看子（看護師）2026/12/17 10:04」「前の確認：架空 看子（看護師）10:04」。 */
export function confirmerText(c: Confirmation): string | null {
  if (c.state === 'unconfirmed') return null
  const who = `${staffName(c.confirmedBy)}${c.confirmedProfession === null ? '' : `（${roleLabel(c.confirmedProfession)}）`}`
  return c.state === 'confirmed' ? `確認済み：${who}${formatDateTime(c.confirmedAt)}` : `前の確認：${who}${formatTime(c.confirmedAt)}`
}
/** 「書き写しと同じ職員」の印。職員IDの一致だけで決める（17.6、HZ-613）。 */
export const sameStaff = (c: Confirmation): boolean => c.state !== 'unconfirmed' && (c.confirmedByAlsoChanged || c.confirmedEntryEnteredBy?.staffId === c.confirmedBy.staffId)

/** 答えの文字：「あり」と「ペニシリン（発疹）」を並べる。separator は「あり：ペニシリン」のように変えられる。 */
export function valueText(presence: Presence | null, text: string | null, separator = '　'): string {
  if (presence === null) return text ?? ''
  return text === null || text === '' ? presenceText[presence] : `${presenceText[presence]}${separator}${text}`
}
export const answerText = (a: { presence: Presence | null; text: string | null }) => valueText(a.presence, a.text)

/**
 * 標準の項目の値。未入力かどうかはサーバーの unansweredStandardKinds だけで決める（HZ-610）。
 * 未入力でもなく答えもないとき（応答の食い違い）は、「未入力」とも「なし」とも書かずに null。
 */
export function standardValue(kind: StandardKind, answers: readonly Answer[], unansweredKinds: readonly StandardKind[], separator?: string): string | null {
  if (unansweredKinds.includes(kind)) return unanswered
  const a = answers.find((x) => x.standardKind === kind)
  return a === undefined ? null : valueText(a.presence, a.text, separator)
}
export const mismatch = '読み取れません（［読み直す］を押してください）'
export const confirmedValue = (a: StandardAnswer): string => (a.answered ? valueText(a.presence, a.text, '：') : unanswered)

/** 確認済みの時点から変わったアレルギー・服用中の薬の、前の値（読みだけで決める。履歴を読まない。17.8）。変わっていなければ null。 */
export function previousValue(q: Questionnaire, kind: 'allergies' | 'current_medications'): { at: string; text: string; before: StandardAnswer } | null {
  const c = q.confirmation
  if (c.state !== 'changed-after-confirmation') return null
  const before = c.confirmedStandardAnswers.find((a) => a.standardKind === kind)
  if (before === undefined) return null
  const now = standardValue(kind, q.entry?.answers ?? [], q.unansweredStandardKinds, '：')
  const text = confirmedValue(before)
  return now === text ? null : { at: formatTime(c.confirmedAt), text, before }
}

// ---- 項目の並び（標準の4つ → 医療機関の項目 → 自由記述） ----

export type Line = { readonly key: string; readonly name: string; readonly value: string; /** 答えを書き写したときの項目の名前。答えがなければ null。 */ readonly answeredAs: string | null }
type Version = { readonly answers: readonly Answer[]; readonly freeText: string | null; readonly unansweredStandardKinds: readonly StandardKind[] }
const empty: Version = { answers: [], freeText: null, unansweredStandardKinds: standardOrder }

/** 1つの版の内容の全部。標準の4つは答えがなくても出す。 */
export function linesOf(v: Version): Line[] {
  return [
    ...standardOrder.map((kind) => {
      const itemName = v.answers.find((a) => a.standardKind === kind)?.itemName
      return { key: kind, name: itemName ?? standardNames[kind], value: standardValue(kind, v.answers, v.unansweredStandardKinds) ?? mismatch, answeredAs: v.unansweredStandardKinds.includes(kind) ? null : (itemName ?? null) }
    }),
    ...v.answers.filter((a) => a.standardKind === null).map((a) => ({ key: a.itemId, name: a.itemName, value: answerText(a), answeredAs: a.itemName })),
    ...(v.freeText === null ? [] : [{ key: 'free', name: freeTextName, value: v.freeText, answeredAs: null }]),
  ]
}
export const versionOf = (q: { entry: Entry | null; unansweredStandardKinds: readonly StandardKind[] }): Version => ({ answers: q.entry?.answers ?? [], freeText: q.entry?.freeText ?? null, unansweredStandardKinds: q.unansweredStandardKinds })

// ---- 確認済みのあとの変更 ----

/**
 * 変わり方。値が同じでも、書き写したときの項目の名前が違えば変わった項目に数える：確かめた後に問いが別の意味に変わっても、画面には見分けられないので、
 * 確かめる職員が紙と見比べて決める（17.19 の6の7、HZ-612）。
 */
export type ChangeWay = 'value' | 'name' | 'both'
export const changeWayText: Record<ChangeWay, string> = { value: '変わった', name: '名前が変わった', both: '名前と答えが変わった' }
export type ChangedLine = { readonly key: string; readonly name: string; readonly before: string; readonly now: string; readonly way: ChangeWay }
export type Difference = {
  readonly beforeVersion: number | null
  readonly nowVersion: number | null
  /** 変わった項目だけ（アレルギー・服用中の薬が先頭）。 */
  readonly lines: readonly ChangedLine[]
  /** 画像の集まりが変わったとき（枚数が同じ差し替えも）。 */
  readonly images: ChangedLine | null
  readonly unchanged: number
  readonly changes: readonly { readonly key: number; readonly at: string; readonly text: string; readonly by: StaffRef; readonly reason: string | null }[]
}
const count = (images: readonly { kind: ImageKind }[], kind: ImageKind) => images.filter((i) => i.kind === kind).length
/** 「問診票 2枚・持参の書類 0枚」。 */
export const imageCounts = (images: readonly { kind: ImageKind }[]): string => `問診票 ${count(images, 'questionnaire')}枚・持参の書類 ${count(images, 'brought_document')}枚`

const versionNumberOf = (history: History, c: Change) => history.entries.find((e) => e.changeNumber === c.changeNumber)
export const changeLine = (history: History, c: Change): string => changeText(c.kind, versionNumberOf(history, c)?.versionNumber)
/** 変更に付いた理由：書き写しを直した理由、画像を取り除いた種類と理由。 */
export function changeReason(history: History, c: Change): string | null {
  if (c.kind === 'entry_saved') return versionNumberOf(history, c)?.correctionReason ?? null
  if (c.kind !== 'image_removed') return null
  const r = history.images.find((i) => i.removal?.changeNumber === c.changeNumber)?.removal
  return r === null || r === undefined ? null : `${removalText[r.reasonKind]}${r.reason === null ? '' : `：${r.reason}`}`
}

/** 確認済みの時点と今の差。履歴が今の問診と同じ変更の番号のときだけ使う（呼ぶ側が確かめる）。確認がなければ null。 */
export function difference(q: Questionnaire, history: History): Difference | null {
  const c = q.confirmation
  if (c.state !== 'changed-after-confirmation') return null
  const through = c.confirmedThroughChangeNumber
  const before: HistoryEntry | undefined = c.confirmedEntryVersionNumber === null ? undefined : history.entries.find((e) => e.versionNumber === c.confirmedEntryVersionNumber)
  // 確かめた時点の版が履歴にないのに「未入力だった」と作らない
  if (c.confirmedEntryVersionNumber !== null && before === undefined) return null
  const was = new Map(linesOf(before ?? empty).map((l) => [l.key, l]))
  const now = new Map(linesOf(versionOf(q)).map((l) => [l.key, l]))
  const keys = [...new Set([...standardOrder, ...now.keys(), ...was.keys()])].sort((a, b) => Number(a === 'free') - Number(b === 'free'))
  const lines = keys.flatMap((key): ChangedLine[] => {
    const [a, b] = [was.get(key), now.get(key)]
    const values = { before: a?.value ?? unanswered, now: b?.value ?? unanswered }
    const common = { key, name: (b ?? a)!.name }
    // 前と今の両方に答えのある項目だけ、名前も比べる。違えば、前と今のどちらも「（名前）：（値）」と書く
    if (a !== undefined && b !== undefined && a.answeredAs !== null && b.answeredAs !== null && a.answeredAs !== b.answeredAs)
      return [{ ...common, before: `${a.answeredAs}：${a.value}`, now: `${b.answeredAs}：${b.value}`, way: values.before === values.now ? 'name' : 'both' }]
    return values.before === values.now ? [] : [{ ...common, ...values, way: 'value' }]
  })

  const joinedAfter = (i: History['images'][number]) => (i.changeNumber === null ? Date.parse(i.attachedAt) > Date.parse(c.confirmedAt) : i.changeNumber > through)
  const atConfirmed = history.images.filter((i) => !joinedAfter(i) && (i.removal === null || i.removal.changeNumber > through))
  const removed = atConfirmed.filter((i) => i.removal !== null).length
  const added = q.images.filter((i) => !atConfirmed.some((x) => x.imageId === i.imageId)).length
  const swapped = Math.min(removed, added)
  const what = [
    swapped > 0 ? `${swapped}枚を差し替え` : null,
    removed > swapped ? `${removed - swapped}枚を取り除き` : null,
    added > swapped ? `${added - swapped}枚を追加` : null,
  ].filter((x) => x !== null)
  const images = removed + added === 0 ? null : { key: 'images', name: '画像', way: 'value' as const, before: `${atConfirmed.length}枚（${imageCounts(atConfirmed)}）`, now: `${q.images.length}枚（${what.join('・')}。${imageCounts(q.images)}）` }
  return {
    beforeVersion: c.confirmedEntryVersionNumber, nowVersion: q.entry?.versionNumber ?? null, lines, images, unchanged: keys.length - lines.length + (images === null ? 1 : 0),
    changes: history.changes.filter((x) => x.changeNumber > through).map((x) => ({ key: x.changeNumber, at: x.at, text: changeLine(history, x), by: x.by, reason: changeReason(history, x) })),
  }
}

/** 確認済みにする窓：前の確認（なければ結び付け）のあとの変更のうち、自分が行ったもの（画像の添付と、今の版の書き写しは除く。17.6）。 */
export function ownChanges(q: Questionnaire, history: History, staffId: string | undefined): string | null {
  if (staffId === undefined) return null
  const c = q.confirmation
  const from = c.state === 'unconfirmed' ? history.changes.reduce((n, x) => (x.kind === 'linked' ? Math.max(n, x.changeNumber) : n), 0) : c.confirmedThroughChangeNumber
  const mine = history.changes.filter(
    (x) => x.changeNumber > from && x.by.staffId === staffId && (x.kind === 'image_removed' || x.kind === 'image_transferred' || (x.kind === 'entry_saved' && versionNumberOf(history, x)?.versionNumber !== q.entry?.versionNumber)),
  )
  if (mine.length === 0) return null
  return `この問診の、${c.state === 'unconfirmed' ? '結び付けた' : '前の確認の'}あとの変更（${mine.map((x) => `${changeLine(history, x)} ${formatTime(x.at)}`).join('、')}）`
}

// ---- 画像の名前 ----

export const nthText = (n: number) => `${n}枚目`
export const imageName = (i: QuestionnaireImage, n: number): string =>
  `${i.kind === 'questionnaire' ? '問診票の画像' : '持参の書類の画像'} ${nthText(n)}（添付 ${formatTime(i.attachedAt)} ${staffName(i.attachedBy)}）`
export const unseenText = (images: readonly QuestionnaireImage[], seen: ReadonlySet<string>): string => images.map((i, n) => (seen.has(i.imageId) ? null : nthText(n + 1))).filter((x) => x !== null).join('・')

// ---- 書き込みの結果の文 ----

export type OperationName = 'attach' | 'confirm' | 'unlink' | 'remove' | 'link' | 'transfer' | 'create' | 'save'
type OperationText = {
  /** 結果が分からないときの前半の文と、確かめ直すボタン（コメント 3-C）。 */
  readonly unknown: string
  readonly check: string
  readonly twice: string
  /** 確かめ直した答えが 409 だったときの文。 */
  readonly notDone: string
}
export const operations: Record<Exclude<OperationName, 'save'>, OperationText> = {
  attach: { unknown: '画像を添付できたか確かめられませんでした。', check: '添付されたか確かめる', twice: '同じ画像をもう一度送ります。二重には添付しません', notDone: '画像は添付されていませんでした。' },
  confirm: { unknown: '確認済みにできたか確かめられませんでした。', check: '確認済みになったか確かめる', twice: '同じ内容でもう一度送ります。二重には記録しません', notDone: '確認済みになっていませんでした。' },
  unlink: { unknown: '結び付けを取り消せたか確かめられませんでした。', check: '取り消されたか確かめる', twice: '同じ内容でもう一度送ります。二重には取り消しません', notDone: '結び付けは取り消されていませんでした。' },
  remove: { unknown: '画像を取り除けたか確かめられませんでした。', check: '取り除かれたか確かめる', twice: '同じ内容でもう一度送ります。二重には記録しません', notDone: '画像は取り除かれていませんでした。' },
  link: { unknown: '問診を結び付けられたか確かめられませんでした。', check: '結び付いたか確かめる', twice: '同じ内容でもう一度送ります。二重には結び付けません', notDone: '問診は結び付いていませんでした。' },
  transfer: { unknown: '画像を移せたか確かめられませんでした。', check: '移されたか確かめる', twice: '同じ内容でもう一度送ります。二重には移しません', notDone: '画像は移されていませんでした。' },
  create: { unknown: '問診を始められたか確かめられませんでした。', check: '始められたか確かめる', twice: '同じ内容でもう一度送ります。二重には作りません', notDone: '問診は始まっていませんでした。' },
}
export const unknownText = (name: keyof typeof operations): string => `${operations[name].unknown}［${operations[name].check}］を押してください（${operations[name].twice}）。`
export const closedUnknownText = (name: keyof typeof operations): string => `${operations[name].unknown}［読み直す］を押して、今の状態を見てください。`

// ---- 書き写しの保存の結果が分からないとき（17.11・17.17 の 3-C）。できた・できなかったと言い切らない ----

const saveUnknown = '書き写しを保存できたか確かめられませんでした。入力は残っています。'
export const saveUnknownText = `${saveUnknown}通信を確かめて、もう一度［書き写しを保存する］を押してください（二重には保存しません）。`
/** 送り直しが断られ、今の状態も読めない。 */
export const saveUnknownRereadText = `${saveUnknown}［読み直す］を押して、今の状態を見てください。`
export const savePreviousText = '前の保存ができたかは、［読み直す］で確かめてください。'
export const sameAsInputText = '今の内容は、あなたの入力と同じです。もう一度保存しなくてかまいません。'
export const inputSavedText = '書き写しは保存されています。'
export const overwrittenText = (entry: Entry) => `あなたの書き写しは保存されましたが、その後に別の職員（${staffName(entry.enteredBy)}）が書き写しを直しています（${formatTime(entry.enteredAt)}）。今の内容を見てください。`
/** 保存していない書き写しがロックで消えた後に、業務の枠が出す。どの患者の問診かは書かない（17.16 の Q3）。 */
export const lostOnLockText = '問診の画面に、保存していない入力がありました。画面のロックで消えています。問診を開き直して、直した内容が入っているか確かめてください。'

// ---- 項目の設定が変わったとき（17.19 の6） ----

export const typedAsText = (name: string) => `入力したときの名前：${name}`
export const copiedAsText = (name: string) => `書き写したときの名前：${name}`
export const inactiveItemNote = '今は使わない項目です。未入力に戻して保存すると、入れ直せません。'
export const unlistedItemNote = 'この画面を開いた後に書き写された項目です。使う項目かどうかは、［読み直す］を押すと分かります。'
/** 項目の一覧を読んだ後に、問診ごと替わった（結び付け直した）。いつ書き写したかは言わず、入れ直せないおそれを残す（HZ-630）。 */
export const unknownItemNote = '使う項目かどうかは、［読み直す］を押すと分かります。使わない項目だったときは、未入力に戻して保存すると、入れ直せません。'
export const cannotSaveItemNote = 'この入力は保存できません。残すときは、自由記述に書いてください。'
export const renamedText = (before: string, now: string) => `「${before}」は「${now}」に名前が変わりました。紙と見比べてください。`
export const droppedText = (name: string) => `「${name}」は使わない項目になったので、書き写せません。`
export const savedAsText = (before: string, now: string) => `「${before}」の答えは、「${now}」という名前で保存されています。紙と見比べてください。`
export const itemsStaleText = '問診の項目を読み直せませんでした。欄の名前は、前に読んだものです。［読み直す］を押してください。'

export const noPermission = 'この操作の権限がありません。必要なら管理者に頼んでください。'
export const cancelledText = 'この受付は取消です。画像の取り除きと、結び付けの取消だけできます。'
/** 断られた理由の文（17.11）。409 questionnaire-changed・unlinked と 403 は呼ぶ側で扱う。 */
export function refusalText(code: string, status: number): string {
  switch (code) {
    case 'questionnaire-image-format-unsupported': return 'この形式の画像は添付できません。JPEG か PNG で添付してください（スキャナの保存形式を JPEG にしてください）。'
    case 'questionnaire-image-too-large': return '画像が 5 MB を超えています。スキャナの設定を JPEG・グレーにするか、解像度を下げて、もう一度添付してください。'
    case 'questionnaire-image-unreadable': return '画像を読み取れませんでした。壊れているか、途中で切れています。もう一度スキャンして添付してください。'
    case 'questionnaire-image-empty': return '選んだファイルが空です。もう一度スキャンして添付してください。'
    case 'questionnaire-image-dimensions-too-large': return '画像が大きすぎます（1辺 10,000 画素、1枚 3,000 万画素まで）。解像度を下げて、もう一度添付してください。'
    case 'questionnaire-image-limit': return 'この問診の画像は 10枚までです。不要な画像を取り除いてから、もう一度添付してください。'
    case 'encounter-cancelled': return cancelledText
    case 'questionnaire-already-linked': return '選んだ問診は、先に別の受付へ結び付けられていました。この受付には結び付けていません。'
    case 'encounter-has-questionnaire': return 'この受付には、別の職員が先に始めた問診があります。内容を読み直しました。見てから、もう一度操作してください。'
    case 'questionnaire-image-already-transferred': return '選んだ画像は、先に別の問診へ移されていました。この問診には移していません。'
    case 'questionnaire-misfiled-image-not-found': return '選んだ画像は、移す先を待つ画像の一覧にもうありません。この問診には移していません。'
    case 'questionnaire-image-removed':
    case 'questionnaire-image-misfiled': return 'この画像は、すでに取り除かれています。内容を読み直しました。'
    case 'questionnaire-empty': return '画像も書き写しもないので、確認済みにできません。'
    case 'correction-reason-required': return '別の職員が確認済みにしました。直す理由を入れてから、もう一度［書き写しを保存する］を押してください。'
    case 'questionnaire-entry-empty': return '1つ以上の項目を書き写してください。'
    default: return status === 404 ? '対象が見つかりませんでした。内容を読み直しました。見てから、もう一度操作してください。' : '操作できませんでした。内容を確かめて、もう一度操作してください。'
  }
}
export const blockedText = '問診を表示できません。この患者を開く理由が要ります。患者を開き直し、開く理由を選んでください。'
export const failedText = '問診を読み込めませんでした。問診がないのではありません。［読み直す］を押してください。'
