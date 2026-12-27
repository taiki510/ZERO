// 予約の状態の印（予約一覧・患者の「本日」と「予約」の札で同じ形）：来院せずは灰にしない。取り消しだけを灰系にし、要対応・要確認は注意の印にする（HZ-201・HZ-206）。
import { Mark, StateLabel } from '../ui'
import type { AppointmentRow } from './api'
import { statusCell } from './format'

export function StatusCell({ row }: { row: Pick<AppointmentRow, 'status' | 'overdue' | 'encounterMismatch' | 'cancelReasonKind'> }) {
  const state = statusCell(row)
  if (state.attention) return <Mark kind="caution">{state.text}</Mark>
  return row.status === 'cancelled' ? <StateLabel kind="voided">{state.text}</StateLabel> : <StateLabel kind="plain">{state.text}</StateLabel>
}
