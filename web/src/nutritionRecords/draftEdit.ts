// 栄養指導の下書きの入力（docs/specs/nutrition-records.md 15.5・15.6）：入力の値と、サーバーにある値の照らし方。部品でない関数だけを置く。
import { mergeFields, noPicks, viewOf, type Choosing, type FieldName, type MergeView, type Picks, type Stopped } from '../records/draftMerge'
import { formatTime } from '../ui'
import type { EncounterView, Four, MyDraft, NutritionContent, RequestLink } from './api'
import { formText, minutesText, parseMinutes, parseTime } from './text'

export type Letter = keyof Four
export const letters: readonly Letter[] = ['subjective', 'objective', 'assessment', 'plan']
/** 欄の名前。S・A・P は診察画面と同じ頭文字。O だけは、診察を行わないので言い換える（15.5）。 */
export const fieldLabels: Record<Letter, string> = {
  subjective: 'S（患者の訴え）',
  objective: 'O（食事・体重・検査で分かったこと）',
  assessment: 'A（評価）',
  plan: 'P（計画）',
}
export const letterNames: Record<Letter, string> = { subjective: 'S', objective: 'O', assessment: 'A', plan: 'P' }

export type Values = Four & { readonly time: string; readonly minutes: string; readonly form: string | null; readonly reason: string }

export type Editing = {
  /** 開いた回の印（閉じて開き直した・別の書きかけを開いた後に届いた応答を当てない）。 */
  readonly opened: symbol
  readonly recordId: string
  readonly encounter: EncounterView
  readonly versionNumber: number
  readonly attemptNumber: number
  readonly draftStartedAt: string | null
  readonly nutritionRequest: RequestLink | null
  readonly values: Values
  /** サーバーにある内容（最後に読んだ、または保存できた）。確定の窓に出すのは、いつもこれ（画面の入力でなく。#1129 の取り違え）。 */
  readonly saved: NutritionContent & { readonly reason: string }
  readonly outside: boolean
  readonly revision: number
  readonly lastDraftedAt: string
  /** この画面で保存できたか（帯の「保存しました」）。 */
  readonly savedHere: boolean
  readonly saving: boolean
  readonly timeError: string | null
  readonly minutesError: string | null
  /** 保存できなかったことの文（通信・断り）。 */
  readonly failure: string | null
  /** 別の画面で先に保存されていた（409 draft-revision-conflict）が、読み直せていない。欄は、この画面の入力のまま。 */
  readonly unread: { readonly at: string | null; readonly stopped: Stopped | null } | null
  /** 両方の画面で変わった欄を、職員が選ぶのを待っている（#1598。visit-flow.md 14.6.1）。タブを移っても、選びごと残す。 */
  readonly choosing: Choosing | null
  readonly picks: Picks
  /** 別の画面の内容を取り込んだことの知らせと、替えた欄の印。 */
  readonly view: MergeView | null
  /** 取り込んだ・選ばせた回数（前後で比べて、頼んだ操作を止める）。 */
  readonly merges: number
  /** ［入れる前に戻す］の控えを捨てた回数（別の画面の文を、入れる前の古い文に戻さない）。 */
  readonly drops: number
  /** 409 を受けてから、解き終えて保存できるまで。 */
  readonly unsettled: boolean
  /** 保存し直しもまた重なったときの入力。これが変わるまで、自動では送らない。 */
  readonly held: Values | null
  /** 保存できたか分からない送信の中身（画面に出すとおりの文字）。 */
  readonly unknown: readonly FieldTexts[]
  /** もう保存できない（別の画面で確定・破棄された、受付の取消など）。入力は写せるように残す。 */
  readonly ended: string | null
}

/** 重なったときに比べる欄と順（選ぶ欄もこの順に並べる。nutrition-records.md 15.11）。 */
export const mergeNames: readonly (FieldName & { readonly key: keyof Values })[] = [
  ...letters.map((k) => ({ key: k, label: fieldLabels[k], short: letterNames[k], noun: '文' }) as const),
  { key: 'time', label: '指導を始めた時刻', short: '時刻', noun: '時刻' },
  { key: 'minutes', label: '時間', short: '時間', noun: '時間' },
  { key: 'form', label: '形', short: '形', noun: '形' },
  { key: 'reason', label: '訂正の理由', short: '理由', noun: '理由' },
]
type FieldTexts = Readonly<Record<keyof Values, string>>
/** 欄の値を、画面に出すとおりの文字にそろえる（比べる・選ばせる・残すときに使う）。読めない時刻・分は、打った文字のまま。 */
function textsOf(v: Values): FieldTexts {
  const minutes = parseMinutes(v.minutes)
  return { ...v, time: parseTime(v.time) ?? v.time.trim(), minutes: minutes === 'empty' ? '' : minutes === null ? v.minutes.trim() : minutesText(minutes), form: v.form === null ? '' : formText(v.form) }
}

const savedTime = (saved: NutritionContent, outside: boolean): string => (outside ? '' : formatTime(saved.clinicalAt))

type Saved = Editing['saved']
/** サーバーにある内容を、欄の値にする。 */
const valuesOf = (saved: Saved, outside: boolean): Values => ({
  subjective: saved.subjective,
  objective: saved.objective,
  assessment: saved.assessment,
  plan: saved.plan,
  time: savedTime(saved, outside),
  minutes: saved.guidanceMinutes === null ? '' : String(saved.guidanceMinutes),
  form: saved.guidanceForm,
  reason: saved.reason,
})

export function toEditing(d: MyDraft, encounter: EncounterView): Editing {
  const saved = { subjective: d.subjective, objective: d.objective, assessment: d.assessment, plan: d.plan, clinicalAt: d.clinicalAt, guidanceMinutes: d.guidanceMinutes, guidanceForm: d.guidanceForm, reason: d.correctionReason ?? '' }
  return {
    opened: Symbol(d.recordId),
    recordId: d.recordId,
    encounter,
    versionNumber: d.versionNumber,
    attemptNumber: d.attemptNumber,
    draftStartedAt: d.draftStartedAt,
    nutritionRequest: d.nutritionRequest,
    values: valuesOf(saved, d.clinicalAtOutsideServiceDate),
    saved,
    outside: d.clinicalAtOutsideServiceDate,
    revision: d.revision,
    lastDraftedAt: d.lastDraftedAt,
    savedHere: false,
    saving: false,
    timeError: null,
    minutesError: null,
    failure: null,
    unread: null,
    choosing: null,
    picks: noPicks,
    view: null,
    merges: 0,
    drops: 0,
    unsettled: false,
    held: null,
    unknown: [],
    ended: null,
  }
}

/** 保存できたか分からない送信の中身を覚える（前の保存が届いていたとき、別の画面の文と取り違えない。#1521）。 */
export const withUnknown = (e: Editing, sent: Saved): Editing => ({ ...e, unknown: [...e.unknown, textsOf(valuesOf(sent, e.outside && sent.clinicalAt === e.saved.clinicalAt))] })

/**
 * 別の画面の保存と重なった：読み直した下書きを、欄ごとに決めて当てる（#1598、HZ-110。visit-flow.md 14.6.1 の1）。
 * 触っていない欄は別の画面の内容に替え、この画面だけで変えた欄は残す。両方で変わった欄があれば、選ぶのを待つ。
 */
export function absorb(e: Editing, latest: MyDraft): Editing {
  const server = toEditing(latest, e.encounter)
  const base = textsOf(valuesOf(e.saved, e.outside))
  const theirs = textsOf(server.values)
  const mine = textsOf(e.values)
  const correction = latest.versionNumber > 1
  const merged = mergeFields(mergeNames.filter((n) => correction || n.key !== 'reason').map((n) => ({ ...n, base: base[n.key], server: theirs[n.key], mine: mine[n.key], sent: e.unknown.map((u) => u[n.key]) })))
  const takes = (k: string) => merged.decisions[k] === 'server'
  const values: Values = { ...e.values, ...Object.fromEntries(mergeNames.filter((n) => takes(n.key)).map((n) => [n.key, server.values[n.key]])) }
  const at = formatTime(latest.lastDraftedAt)
  const stopped = e.unread?.stopped ?? null
  const view = viewOf(merged, at, e.view, correction)
  const choosing = merged.choices.length > 0
  const next: Editing = {
    ...server,
    opened: e.opened,
    values,
    saving: e.saving,
    timeError: takes('time') ? null : e.timeError,
    minutesError: takes('minutes') ? null : e.minutesError,
    choosing: choosing ? { set: e.merges + 1, at, maybeMine: e.unknown.length > 0, choices: merged.choices, merged: view, stopped } : null,
    view: choosing ? e.view : { ...view, stopped },
    merges: e.merges + 1,
    drops: e.drops + (choosing || letters.some(takes) ? 1 : 0),
  }
  return { ...next, unsettled: isDirty(next) }
}

/** 選んだ内容を欄に入れる（選び終えていなければ null）。 */
export function withPicks(e: Editing): Editing | null {
  const c = e.choosing
  if (c === null || c.choices.some((x) => e.picks[x.key] === undefined)) return null
  const saved = valuesOf(e.saved, e.outside)
  const takes = (k: string) => e.picks[k] === 'server'
  return {
    ...e,
    values: { ...e.values, ...Object.fromEntries(mergeNames.filter((n) => takes(n.key)).map((n) => [n.key, saved[n.key]])) },
    timeError: takes('time') ? null : e.timeError,
    minutesError: takes('minutes') ? null : e.minutesError,
    choosing: null,
    picks: noPicks,
    view: c.merged,
  }
}

/** 重なったために頼んだ操作を止めたことを、出す知らせに書き足す。 */
export function withStopped(e: Editing, stopped: Stopped): Editing {
  if (e.choosing !== null) return { ...e, choosing: { ...e.choosing, stopped } }
  if (e.unread !== null) return { ...e, unread: { ...e.unread, stopped } }
  return e.view === null ? e : { ...e, view: { ...e.view, stopped } }
}

/** 保存で送る内容。直していない時刻は、読んだ値をそのまま送る。読めない時刻・分は、サーバーにある値のまま送る（文を失わないため。欄の誤りは別に出す）。 */
export function contentToSave(e: Editing): NutritionContent & { readonly reason: string } {
  const time = parseTime(e.values.time)
  const minutes = parseMinutes(e.values.minutes)
  return {
    subjective: e.values.subjective,
    objective: e.values.objective,
    assessment: e.values.assessment,
    plan: e.values.plan,
    clinicalAt: time === null || time === savedTime(e.saved, e.outside) ? e.saved.clinicalAt : `${e.encounter.serviceDate}T${time}:00+09:00`,
    guidanceMinutes: minutes === 'empty' ? null : (minutes ?? e.saved.guidanceMinutes),
    guidanceForm: e.values.form,
    reason: e.values.reason,
  }
}

const sameContent = (a: ReturnType<typeof contentToSave>, b: ReturnType<typeof contentToSave>) =>
  letters.every((k) => a[k] === b[k]) && a.clinicalAt === b.clinicalAt && a.guidanceMinutes === b.guidanceMinutes && a.guidanceForm === b.guidanceForm && a.reason === b.reason

/** 欄の誤り（保存で送れない入力）。 */
export function inputErrors(e: Editing): { timeError: string | null; minutesError: string | null } {
  const time = e.values.time.trim()
  const unsentTime = time === '' ? savedTime(e.saved, e.outside) !== '' : parseTime(time) === null
  return {
    timeError: unsentTime ? '指導を始めた時刻を HH:MM の形で入れてください（例：10:40）。' : null,
    minutesError: parseMinutes(e.values.minutes) === null ? '1〜600 の整数で入れてください。' : null,
  }
}

/** 送る内容が、サーバーにある内容と同じか（保存できたか分からない送信があれば、同じとは言えない）。 */
export const nothingToSend = (e: Editing): boolean => e.unknown.length === 0 && sameContent(contentToSave(e), e.saved)

/** 保存していない入力があるか（送れない入力を含む）。 */
export function isDirty(e: Editing | null): boolean {
  if (e === null) return false
  const errors = inputErrors(e)
  return e.choosing !== null || !nothingToSend(e) || errors.timeError !== null || errors.minutesError !== null
}

/** 重なった後、保存するものがなくなった（保存し直しが断られた後に、書いた文を元に戻したなど）：確かめることも残っていないので、「確かめています」を終える。 */
export const settled = (e: Editing): Editing => (e.unsettled && e.unread === null && !isDirty(e) ? { ...e, unsettled: false } : e)

/** 書き始めた時刻のままか（値だけで決める。訂正の下書きでは出さない。15.6 の3）。at は比べる時刻。 */
export function isStartTime(e: Editing, at: string | null): boolean {
  return e.versionNumber === 1 && !e.outside && at !== null && e.draftStartedAt !== null && formatTime(e.draftStartedAt) === at
}

const hasText = (four: Four) => letters.some((k) => four[k].trim() !== '')

/** 確定できない理由（帯に1つ。上から先に当たるもの。15.5）。確定できるなら null。 */
export function cannotFinalize(e: Editing): string | null {
  if (e.choosing !== null) return '残す文を選んでください'
  if (e.ended !== null || e.unread !== null) return '上の知らせを確かめてください'
  if (e.versionNumber > 1 && e.values.reason.trim() === '') return '訂正の理由を入れてください'
  if (e.values.time.trim() === '') return '指導を始めた時刻を入れてください'
  if (e.values.minutes.trim() === '') return '時間（分）を入れてください'
  if (e.values.form === null) return '形を選んでください'
  if (!hasText(e.values)) return 'S・O・A・P のどれかを書いてください'
  if (isDirty(e)) return '保存できていない入力があります'
  if (e.unsettled) return '別の画面で保存した内容を確かめています'
  return null
}
