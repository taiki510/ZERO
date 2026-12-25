// 処方箋の画面（PS）・窓・一覧で共有する、知らせ・理由・「まだ出ているか」の決まり（docs/specs/prescription-slips.md 17節）。
import { useCallback, useEffect, useRef, type RefObject } from 'react'
import { ForbiddenError, type AccessReason } from '../patients/api'
import type { EncounterDetail } from '../reception/api'
import type { NoticeKind } from '../ui'
import type { EncounterSlips } from './slipsApi'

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

/**
 * 対象の受付。診療日と今日かどうかは 8.1 の値だけを使い、端末の時計で決めない（17.18 の「受付の項目をどこから読むか」）。
 * detail（時刻・診療科・担当医）は受付1件の口の値で、読めなければ null（刷る中身は 8.1 だけで決まるので、画面は止めない）。
 */
export type SlipVisit = { readonly detail: EncounterDetail | null; readonly serviceDate: string; readonly isToday: boolean }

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

/**
 * 開く理由を付けて呼ぶ口（PS と「この患者の処方箋」で共有）。患者を開いたときの理由から始め、選び直した理由は続く読みにも使う。
 * accessReason が変わっても呼ぶ口は作り直さない（理由を選んだ後に、同じ読みがもう一度走って閲覧の記録が2件残らないようにする）。
 */
export function useWithReason(accessReason: AccessReason | null, askReason: () => Promise<AccessReason | null>, alive: RefObject<boolean>): { withReason: WithReason; reasonRef: RefObject<AccessReason | null> } {
  const reasonRef = useRef(accessReason)
  useEffect(() => {
    reasonRef.current = accessReason
  }, [accessReason])
  const askRef = useRef(askReason)
  useEffect(() => {
    askRef.current = askReason
  })
  const withReason: WithReason = useCallback(
    async (call) => {
      try {
        return await call(reasonRef.current)
      } catch (e) {
        if (!(e instanceof ForbiddenError && e.reasonRequired) || !alive.current) throw e
        const chosen = await askRef.current()
        if (chosen === null || !alive.current) throw new ReasonDeclinedError()
        reasonRef.current = chosen
        return call(chosen)
      }
    },
    [alive],
  )
  return { withReason, reasonRef }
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
/** 一覧の画面を使えないとき。 */
export const DENIED_SCREEN = 'この画面を使う権限がありません。必要なら管理者に頼んでください。'
