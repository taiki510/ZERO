// 登録の画面を離れた後の、登録の結果の知らせ（docs/specs/patients-ui.md 4.4節の3。#1539。HZ-003・HZ-007、UI-6-12）。
// 登録は、画面を移っても取り消されない。結果は、登録ごとに1件、送った時刻で名指しして知らせる。前の人の氏名は、どの画面でも出さない。
import type { ReactNode } from 'react'
import { formatTime, PatientNumber, type NoticeKind } from '../ui'
import type { PatientId, Registered } from './api'
import { formatBirth, storedKana } from './format'
import { validateForm, type RegState } from './registration'

/** 送った登録。sentAt は最後に送った時刻。カナと生年月日は、結果が分からないときの［患者を探す］での手がかりに使う。 */
export type SentRegistration = { readonly requestId: string; readonly sentAt: string; readonly nameKana: string; readonly birthDate: string }

/** 登録の結果。unclear は、できたかどうか分からない。 */
export type RegistrationResult =
  | { readonly kind: 'registered'; readonly patient: Registered }
  | { readonly kind: 'candidates' | 'failed' | 'forbidden' | 'stopped' | 'unclear' }
  | { readonly kind: 'reused'; readonly patient: Registered | null }

export type LateRegistration = SentRegistration & { readonly result: RegistrationResult | { readonly kind: 'waiting' } }

/** 登録の途中で離れたときに、結果を知らせる登録（送っていない・候補が出た・誤りで戻ったなら null。登録されていないことは、離れる前の確かめに書いてある）。 */
export function leftRegistration(reg: RegState): LateRegistration | null {
  const { body } = validateForm(reg.form)
  if (reg.sentAt === null || body === null) return null
  const sent = { requestId: reg.requestId, sentAt: reg.sentAt, nameKana: body.nameKana, birthDate: body.birthDate }
  if (reg.phase === 'sending') return { ...sent, result: { kind: 'waiting' } }
  if (reg.phase === 'unknown') return { ...sent, result: { kind: 'unclear' } }
  if (reg.phase === 'reused') return { ...sent, result: { kind: 'reused', patient: reg.reused } }
  return null
}

/** 登録ごとに1件。結果は、待っている知らせと同じ場所で置き換える（送った順に並ぶ）。 */
export function putLateRegistration(all: readonly LateRegistration[], late: LateRegistration): readonly LateRegistration[] {
  return all.some((l) => l.requestId === late.requestId) ? all.map((l) => (l.requestId === late.requestId ? late : l)) : [...all, late]
}

/** 知らせに患者IDを出す患者（分からなければ null）。 */
export const latePatientId = ({ result }: LateRegistration): PatientId | null =>
  result.kind === 'registered' ? result.patient.patientId : result.kind === 'reused' ? (result.patient?.patientId ?? null) : null

export const lateRegistrationKind = ({ result }: LateRegistration): NoticeKind =>
  ({ waiting: 'info', registered: 'done', candidates: 'warning', failed: 'error', forbidden: 'error', stopped: 'warning', reused: 'warning', unclear: 'warning' } as const)[result.kind]

const strongNumber = (patient: Registered) => (
  <strong>
    <PatientNumber value={patient.patientNumber} />
  </strong>
)

/** 知らせの文。openedId は開いている患者、onSearch は［患者を探す］の画面か（カナと生年月日は、その画面でだけ出す）。 */
export function lateRegistrationText(late: LateRegistration, openedId: PatientId | null, onSearch: boolean): ReactNode {
  const { result } = late
  const at = `${formatTime(late.sentAt)} に送った前の登録`
  const id = latePatientId(late)
  const other = id !== null && openedId !== null && openedId !== id ? 'いま開いている患者とは別の人です。' : ''
  const cue = onSearch ? `（カナ「${storedKana(late.nameKana)}」、生年月日 ${formatBirth(late.birthDate)}）` : 'カナと生年月日は、［患者を探す］の画面に出ます。'
  switch (result.kind) {
    case 'waiting':
      return `${at}の結果を待っています。分かったら、ここに出します。`
    case 'registered':
      return (
        <>
          {at}は、登録できました。患者ID {strongNumber(result.patient)}。開くときは、［患者を探す］でこの患者IDを入れてください。{other}
        </>
      )
    case 'candidates':
      return `${at}は、まだ登録していません。同じカナ・生年月日の患者がいて、同じ人かどうかの確かめが要ります。入力は残っていません。［新しい患者を登録する］からもう一度入れて、確かめてください。`
    case 'failed':
      return `${at}は、できませんでした。入力は残っていません。［新しい患者を登録する］からもう一度入れてください。`
    case 'forbidden':
      return `${at}は、登録する権限がないため、できませんでした。入力は残っていません。必要なら管理者に頼んでください。`
    case 'stopped':
      return `${at}は、していません。いまは新しい患者を登録できないためです。入力は残っていません。紙で受け付け、管理者に知らせてください。`
    case 'reused':
      return result.patient === null ? (
        `${at}の画面から、既に患者が登録されています。入れ直さずに、［患者を探す］で探して、登録された内容を確かめてください。${cue}`
      ) : (
        <>
          {at}の画面から、既に患者が登録されています（患者ID {strongNumber(result.patient)}）。最後に送った内容とは違います。［患者を探す］でこの患者IDを入れて開き、登録された内容を確かめてください。{other}
        </>
      )
    case 'unclear':
      return `${at}は、できたかどうか分かっていません。入れ直す前に、［患者を探す］で、登録されているかを確かめてください。${cue}`
  }
}
