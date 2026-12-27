// 患者の基本情報（画面C）での、予約の状態ごとの操作（docs/specs/appointments.md 13.4 の表を、患者を開いた画面に当てはめたもの）。
// 受け付ける操作は「本日」の札だけに出し、ほかの操作は「予約」の札に出す（#820 の画面の設計2・3節）。
import type { AppointmentRow } from './api'

/** 13.4 の表を、画面Cの中（患者は開いている）に当てはめたもの。［患者を開く］は出さない（既に開いている）。 */
export function actionsOf(row: AppointmentRow, today: string, canAccept: boolean): { left: ('accept' | 'noshow' | 'revert')[]; right: 'cancel'[]; note: string | null } {
  const isToday = row.serviceDate === today
  if (row.encounterMismatch) {
    return {
      left: [],
      right: [],
      note: isToday
        ? 'この予約の状態は、受付と食い違っています。受診したかどうかは受付（受付一覧）で確かめてください。この予約は画面からは直せません。管理者に知らせてください。'
        : 'この予約の状態は、受付と食い違っています。受診したかどうかは、この患者の受付と記録で確かめてください（受付一覧は本日の分だけです）。この予約は画面からは直せません。管理者に知らせてください。',
    }
  }
  switch (row.status) {
    case 'booked':
      if (row.overdue || row.serviceDate < today) {
        return { left: ['noshow'], right: ['cancel'], note: '予約の日が過ぎているため、この予約からは受け付けられません。来院したときは、来院せずにしてから予約なしで受け付けます。' }
      }
      if (isToday) return { left: [...(canAccept ? (['accept'] as const) : []), 'noshow'], right: ['cancel'], note: null }
      return { left: [], right: ['cancel'], note: '予約の日の前は、来院せず・受付はできません' }
    case 'noshow':
      return { left: [...(isToday && canAccept ? (['accept'] as const) : []), 'revert'], right: [], note: null }
    case 'arrived':
      return { left: [], right: [], note: '来院した予約は取り消せません。受付が誤りなら、受付一覧で受付を取り消すと予約は予約済みに戻ります。' }
    default:
      return { left: [], right: [], note: null }
  }
}
