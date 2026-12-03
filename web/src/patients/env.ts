// 患者の画面で共有する、部品でないもの：枠から渡す口、失敗の文、識別情報の文（docs/specs/ui-guidelines.md 3・6節）。
import { createContext, useCallback, useContext } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, type IdentityRow } from './api'
import { formatBirth, formatPatientNumber, sexLabels } from './format'

/** 業務画面の枠が患者の画面に渡すもの。 */
export type PatientsEnv = {
  onUnauthorized: () => void
  /** 403（開く理由でないもの）を受けた：セッションを問い直す。ロック中ならロック画面に移す（UI-6-6）。 */
  onForbidden: () => void
}

export const PatientsEnvContext = createContext<PatientsEnv>({ onUnauthorized: () => undefined, onForbidden: () => undefined })

/** 投げられた失敗を、職員に見せる文にする（UI-6-2。HTTP の番号・英語を出さない）。 */
export function useFailureText(): (error: unknown, what: string) => string {
  const env = useContext(PatientsEnvContext)
  return useCallback((error: unknown, what: string) => {
    if (error instanceof UnauthorizedError) {
      env.onUnauthorized()
      return ''
    }
    if (error instanceof ForbiddenError) {
      env.onForbidden()
      return 'この操作の権限がありません。必要なら管理者に頼んでください。'
    }
    if (error instanceof NetworkError) return `${what}。通信を確かめて、もう一度試してください。`
    return `${what}。時間をおいてもう一度試してください。`
  }, [env])
}

/** 検索の結果・一覧の行の印（文字で出す。UI-3-4・3-10）。 */
export function rowMarks(row: Pick<IdentityRow, 'hasSameKana' | 'hasActiveIdentityLink'>): string {
  const marks = [row.hasSameKana ? '同じ読みの患者あり' : null, row.hasActiveIdentityLink ? '同一人物の疑い' : null].filter((m) => m !== null)
  return marks.length === 0 ? '―' : marks.join('／')
}

export function identityText(row: Pick<IdentityRow, 'patientNumber' | 'name' | 'nameKana' | 'birthDate' | 'sex'> & { age?: number }): string {
  return `患者ID ${formatPatientNumber(row.patientNumber)}  ${row.name}  ${row.nameKana}  ${formatBirth(row.birthDate, row.age)}  ${sexLabels[row.sex]}`
}

