// 処方箋の画面（PS）と窓で共有する、小さな部品と決まり（docs/specs/prescription-slips.md 17節）。
import { useEffect, useRef, type ReactNode, type RefObject } from 'react'
import type { AccessReason, PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import type { EncounterDetail } from '../reception/api'
import { DialogContext, DialogPatient, formatDateOf, formatDate, formatTime, PatientNumber, type NoticeKind } from '../ui'
import type { EncounterSlips } from './slipsApi'
import { dateWithWeekday } from './slipText'

/** 知らせ。more は、続けて出す注意（始末の後の「有効なものがなくなりました」など）。n は出した回（同じ文でもフォーカスを移し直す）。 */
export type SlipMessage = { readonly kind: NoticeKind; readonly text: string; readonly more?: string }

/** 開く理由を選ばずに閉じた（読み・書きをやめる）。 */
export class ReasonDeclinedError extends Error {
  constructor() {
    super('開く理由を選びませんでした')
    this.name = 'ReasonDeclinedError'
  }
}

/** 開く理由を付けて呼ぶ。403 access-reason-required なら理由を選ばせ、選んだ理由で呼び直す（17.13）。 */
export type WithReason = <T>(call: (reason: AccessReason | null) => Promise<T>) => Promise<T>

/** PS が読んだもの。窓は開いたときの受付を持ち回る（受付は変わらない）。 */
export type SlipsLoad = () => Promise<EncounterSlips | null>

/** この画面・窓がまだ出ているか。閉じた後に届いた応答を当てないために見る（開いた回の印。17.3 の2）。 */
export function useAlive(): RefObject<boolean> {
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  return alive
}

export function SlipPatient({ patient }: { patient: PatientDetail }) {
  return (
    <DialogPatient
      label="対象の患者："
      name={patient.name}
      nameKana={patient.nameKana}
      patientNumber={<PatientNumber value={patient.patientNumber} />}
      birth={formatBirth(patient.birthDate, patient.age)}
      sex={sexLabels[patient.sex]}
    />
  )
}

/**
 * 対象の受付（日付・時刻・診療科・担当医）。今日の受付でなければ、日付を太字にして「（本日の受付ではありません）」を添える（17.2）。
 * 今日かどうかはサーバーの serviceDateIsToday で決め、画面で計算しない。
 */
export function EncounterText({ encounter, isToday }: { encounter: EncounterDetail; isToday: boolean }) {
  // 日付をまたいで受け付けた記録はないので、受付の日付は診療日で出す
  const date = formatDateOf(encounter.acceptedAt) === formatDate(encounter.serviceDate) ? dateWithWeekday(encounter.serviceDate) : formatDateOf(encounter.acceptedAt)
  return (
    <span>
      {isToday ? '本日' : <strong>{date}</strong>} {formatTime(encounter.acceptedAt)} 受付
      {!isToday && <strong>（本日の受付ではありません）</strong>}　{encounter.department.name}　担当 {encounter.attendingPhysician.displayName ?? '不明な職員'}
    </span>
  )
}

export function SlipContext({ encounter, isToday, children }: { encounter: EncounterDetail; isToday: boolean; children: ReactNode }) {
  return (
    <DialogContext>
      <EncounterText encounter={encounter} isToday={isToday} />
      <span>{children}</span>
    </DialogContext>
  )
}

/** 印刷用の要素（index.html の #slip-print。#root の外）。 */
export function slipPrintRoot(): HTMLElement {
  const found = document.getElementById('slip-print')
  if (found !== null) return found
  const made = document.createElement('div')
  made.id = 'slip-print'
  document.body.append(made)
  return made
}

export const NOTE_HINT = '患者の氏名・電話番号は書かないでください。'
export const CONTEXT_MISMATCH = 'この画面の患者と処方が合いません。何も記録していません。処方箋の画面を開き直してください。'
export const DENIED = 'この操作の権限がありません。必要なら管理者に頼んでください。'
