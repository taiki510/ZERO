// 栄養指導の下書きの入力（docs/specs/nutrition-records.md 15.5・15.6）：入力の値と、サーバーにある値の照らし方。部品でない関数だけを置く。
import { formatTime } from '../ui'
import type { EncounterView, Four, MyDraft, NutritionContent, RequestLink } from './api'
import { parseMinutes, parseTime } from './text'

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
  /** 別の画面で先に保存されていた（409 draft-revision-conflict）。latest は読み直した今の内容（読めなければ null）。 */
  readonly conflict: { readonly at: string | null; readonly latest: MyDraft | null } | null
  /** もう保存できない（別の画面で確定・破棄された、受付の取消など）。入力は写せるように残す。 */
  readonly ended: string | null
}

const savedTime = (saved: NutritionContent, outside: boolean): string => (outside ? '' : formatTime(saved.clinicalAt))

export function toEditing(d: MyDraft, encounter: EncounterView): Editing {
  const saved = { subjective: d.subjective, objective: d.objective, assessment: d.assessment, plan: d.plan, clinicalAt: d.clinicalAt, guidanceMinutes: d.guidanceMinutes, guidanceForm: d.guidanceForm, reason: d.correctionReason ?? '' }
  return {
    recordId: d.recordId,
    encounter,
    versionNumber: d.versionNumber,
    attemptNumber: d.attemptNumber,
    draftStartedAt: d.draftStartedAt,
    nutritionRequest: d.nutritionRequest,
    values: {
      subjective: d.subjective,
      objective: d.objective,
      assessment: d.assessment,
      plan: d.plan,
      time: savedTime(saved, d.clinicalAtOutsideServiceDate),
      minutes: d.guidanceMinutes === null ? '' : String(d.guidanceMinutes),
      form: d.guidanceForm,
      reason: saved.reason,
    },
    saved,
    outside: d.clinicalAtOutsideServiceDate,
    revision: d.revision,
    lastDraftedAt: d.lastDraftedAt,
    savedHere: false,
    saving: false,
    timeError: null,
    minutesError: null,
    failure: null,
    conflict: null,
    ended: null,
  }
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

/** 送る内容が、サーバーにある内容と同じか。 */
export const nothingToSend = (e: Editing): boolean => sameContent(contentToSave(e), e.saved)

/** 保存していない入力があるか（送れない入力を含む）。 */
export function isDirty(e: Editing | null): boolean {
  if (e === null) return false
  const errors = inputErrors(e)
  return !nothingToSend(e) || errors.timeError !== null || errors.minutesError !== null
}

/** 書き始めた時刻のままか（値だけで決める。訂正の下書きでは出さない。15.6 の3）。at は比べる時刻。 */
export function isStartTime(e: Editing, at: string | null): boolean {
  return e.versionNumber === 1 && !e.outside && at !== null && e.draftStartedAt !== null && formatTime(e.draftStartedAt) === at
}

const hasText = (four: Four) => letters.some((k) => four[k].trim() !== '')

/** 確定できない理由（帯に1つ。上から先に当たるもの。15.5）。確定できるなら null。 */
export function cannotFinalize(e: Editing): string | null {
  if (e.ended !== null || e.conflict !== null) return '上の知らせを確かめてください'
  if (e.versionNumber > 1 && e.values.reason.trim() === '') return '訂正の理由を入れてください'
  if (e.values.time.trim() === '') return '指導を始めた時刻を入れてください'
  if (e.values.minutes.trim() === '') return '時間（分）を入れてください'
  if (e.values.form === null) return '形を選んでください'
  if (!hasText(e.values)) return 'S・O・A・P のどれかを書いてください'
  if (isDirty(e)) return '保存できていない入力があります'
  return null
}
