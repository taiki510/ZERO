// 画面L1・L2（レセコンの受付の一覧と照らし合わせ）の表示の形（docs/specs/billing-link-m3-ui.md 3節・4節）。
// 照らし合わせの結果はサーバーの値（identityMatch）だけを使い、画面で比べ直さない（billing-link-m3.md 6.4）。
import type { AppointmentRow } from '../appointments/api'
import type { Problem } from '../patients/api'
import { formatDate, todayInJapan } from '../patients/format'
import type { PhysicianCandidate } from '../reception/api'
import { formatTime } from '../reception/format'
import { physicianLabel } from '../reception/physicianLabel'
import type { ReceiptVisitOwner, ReceiptVisitRow, ZeroEncounter } from './receiptVisitsApi'

export type Cell = { readonly text: string; readonly attention: boolean }

/** 照らし合わせの列（3節の表）。患者の対応がない行は「―」。 */
export function identityCell(row: Pick<ReceiptVisitRow, 'identityMatch'>): Cell {
  switch (row.identityMatch) {
    case null:
      return { text: '―', attention: false }
    case 'match':
      return { text: '合う', attention: false }
    case 'mismatch':
      return { text: '要対応：合わない', attention: true }
    case 'not_comparable':
      return { text: '要対応：比べられない（カナか生年月日がない、または読みの形が違う）', attention: true }
  }
}

/**
 * 結び付けの候補の ZERO の受付（4.3・10節の1）：同じ診療科・結び付けのない・来院の送信のない受付。
 * サーバーは取消の受付を返さない。
 */
export function linkCandidates(row: Pick<ReceiptVisitRow, 'zeroEncounters'>): ZeroEncounter[] {
  return row.zeroEncounters.filter((e) => e.sameDepartment && !e.linked && !e.submitted)
}

/** 候補でない、同じ患者のその日のほかの受付（選べない形で並べる）。 */
export function otherEncounters(row: Pick<ReceiptVisitRow, 'zeroEncounters'>): ZeroEncounter[] {
  const candidates = new Set(linkCandidates(row).map((e) => e.encounterId))
  return row.zeroEncounters.filter((e) => !candidates.has(e.encounterId))
}

/** 「ZERO の受付」の列（3節の表。上から順に当てる）。 */
export function zeroEncounterCell(row: ReceiptVisitRow, isToday: boolean): Cell {
  if (row.linkedToOtherPatient) {
    return { text: '要対応：結び付いた受付の患者が、今の対応の患者と違います。管理者に知らせてください', attention: true }
  }
  if (row.linkedEncounterId !== null) {
    const linked = row.zeroEncounters.find((e) => e.encounterId === row.linkedEncounterId)
    return { text: linked === undefined ? '結び付け済み' : `結び付け済み（${formatTime(linked.acceptedAt)} の受付）`, attention: false }
  }
  if (row.zeroPatient === null) return { text: '要対応：患者番号の対応づけが要る', attention: true }
  if (row.identityMatch !== 'match') return { text: '―（作れない・結び付けられない）', attention: false }
  const candidates = linkCandidates(row)
  if (candidates.length > 0) return { text: `要対応：未結び付けの受付あり（${candidates.map((c) => formatTime(c.acceptedAt)).join('・')}）`, attention: true }
  return isToday ? { text: '要対応：ZERO の受付なし', attention: true } : { text: 'ZERO の受付なし（過去の日は作れません）', attention: false }
}

/** 見出しの要対応の件数（3節）：ZERO の受付がない行（結び付いていない行）と、別の患者の受付に結び付いた行。0件でも出す。 */
export function receiptAttentionSummary(rows: readonly ReceiptVisitRow[]): string {
  let noPatient = 0
  let identity = 0
  let toDo = 0
  let other = 0
  for (const row of rows) {
    if (row.linkedToOtherPatient) other++
    else if (row.linkedEncounterId !== null) continue
    else if (row.zeroPatient === null) noPatient++
    else if (row.identityMatch !== 'match') identity++
    else toDo++
  }
  const total = noPatient + identity + toDo + other
  const parts = [
    noPatient > 0 ? `対応なし ${noPatient}` : null,
    identity > 0 ? `識別情報が合わない ${identity}` : null,
    toDo > 0 ? `作る・結び付ける ${toDo}` : null,
    other > 0 ? `別の患者の受付に結び付いている ${other}` : null,
  ].filter((p) => p !== null)
  return parts.length === 0 ? `要対応：${total}件` : `要対応：${total}件（${parts.join('・')}）`
}

/** 診療科の列：対応がなければ「対応なし（01）」。 */
export function receiptDepartmentText(row: Pick<ReceiptVisitRow, 'receiptDepartment'>): string {
  return row.receiptDepartment.name ?? `対応なし（${row.receiptDepartment.code}）`
}

/**
 * 担当医の列：対応がなければ「対応なし（D0009）」、医師コードがなければ「（なし）」。
 * candidates（担当医の候補）を渡すと、候補に同じ氏名の別の人がいるときに利用者ID を添える（#1451）。
 */
export function receiptPhysicianText(row: Pick<ReceiptVisitRow, 'receiptPhysician'>, candidates: readonly PhysicianCandidate[] = []): string {
  const p = row.receiptPhysician
  if (p === null) return '（なし）'
  if (p.staffId === null) return `対応なし（${p.code}）`
  return physicianLabel(candidates, { staffId: p.staffId, displayName: p.displayName })
}

/** 端末の時計の今日（Asia/Tokyo。YYYY-MM-DD）。画面L1 の初めの日付と「過去の日」の表示だけに使い、作れる日かはサーバーが決める。 */
export function todayIso(): string {
  const t = todayInJapan()
  return `${t.y}-${String(t.m).padStart(2, '0')}-${String(t.d).padStart(2, '0')}`
}

/** 行の識別情報の文（選んだ行の帯・aria-label）。 */
export function receiptRowText(row: ReceiptVisitRow): string {
  const kana = row.receiptIdentity.nameKana ?? '（カナなし）'
  const birth = row.receiptIdentity.birthDate === null ? '（生年月日なし）' : formatDate(row.receiptIdentity.birthDate)
  return `${row.visitTime ?? '（時刻なし）'} ${row.externalPatientNumber} ${kana} ${birth} ${receiptDepartmentText(row)}`
}

/** 4.7 の表：409・失敗の文。null は画面の形を切り替えるもの（呼ぶ側で扱う）。 */
export function problemText(p: Problem, action: 'create' | 'link'): string | null {
  const verb = action === 'create' ? '作っていません' : '結び付けていません'
  if (p.status === 404) return 'この受付か患者が見つかりません。何も登録していません。一覧を読み直してください。'
  if (p.status === 503 && p.type === 'receipt-visit-list-unavailable') {
    return `レセコンから受付を読めなかったため、${verb}（何も登録していません）。${action === 'create' ? '入力は残っています。' : ''}レセコンが動いているか確かめ、もう一度押してください。`
  }
  if (p.status === 409) {
    switch (p.type) {
      case 'same-day-encounter-exists':
      case 'receipt-patient-identity-mismatch':
        return null
      case 'receipt-visit-already-linked':
        return typeof p.body.encounterId === 'string'
          ? 'このレセコンの受付は、既にこの患者の ZERO の受付に結び付いています。'
          : 'このレセコンの受付は、既に別の ZERO の受付に結び付いています。一覧を読み直してください。'
      case 'encounter-already-linked':
        return 'この ZERO の受付は、既に別のレセコンの受付に結び付いています。一覧に戻って読み直してください。'
      case 'encounter-cancelled':
        return 'この ZERO の受付は取り消されています（画面を開いた後に取り消されたかもしれません）。結び付けていません。一覧に戻って読み直してください。'
      case 'visit-registration-exists':
        return 'この ZERO の受付は、既に ZERO から来院を送っているため、結び付けられません。この受付は会計連携の画面で送信の形のまま進めてください（レセコンの側の受付を取り消して送り直す）。'
      case 'patient-link-missing':
        return 'レセコンの患者番号が、ZERO の患者に対応づけられていません（直前に変わりました）。一覧に戻って読み直してください。'
      case 'record-context-mismatch':
        return '開いている患者と、レセコンの患者番号から決まる患者が違います。レセコンの受付の一覧から開き直してください。'
      case 'receipt-visit-mismatch':
        return 'レセコンの受付と ZERO の受付で、患者番号・日付・診療科が合いません（直前に対応が変わったかもしれません）。一覧を読み直してください。'
      case 'receipt-visit-not-today':
        return '今日のレセコンの受付ではないため、ZERO の受付を作れません。この日の ZERO の受付に結び付けてください。'
      case 'receipt-visit-not-found':
        return 'このレセコンの受付が、レセコンの一覧にありません（レセコンで取り消されたかもしれません）。レセコンの画面で確かめてください。'
      case 'receipt-visit-link-not-used':
        return 'この医療機関は、ZERO で受付を持つ設定に変わりました。レセコンの受付からは作れません。管理者に設定を確かめてください。'
      case 'department-link-missing':
        return 'レセコンの診療科が ZERO の診療科に対応づけられていません。管理者に対応づけを頼んでください。'
      case 'department-unavailable':
        return '対応する ZERO の診療科が、今は使えない設定です。管理者に知らせてください。'
      case 'identity-link-acknowledgement-required':
        return 'この患者には同一人物の疑いの印があります。下の選択で、この患者で受け付けることを選んでから、もう一度押してください。'
      case 'request-id-reused':
        return 'この操作は、別の内容で既に使われています。レセコンの受付の一覧から開き直してください。'
      case 'appointment-patient-mismatch':
        return '選んだ予約は、この患者の予約ではありません。何も登録していません。一覧に戻って開き直してください。'
      default:
        return `${action === 'create' ? '作れませんでした' : '結び付けられませんでした'}（何も登録していません）。一覧を読み直して、もう一度試してください。`
    }
  }
  if (p.status === 400) {
    if (p.errors.attendingPhysician !== undefined) return 'この医師は選べません（無効になっています）。別の担当医を選んでください。'
    if (p.errors.identityConfirmed !== undefined) return '確かめの印を入れてください。'
    return '入力を確かめてください。'
  }
  return `${action === 'create' ? '作れたかどうか' : '結び付けられたかどうか'}確かめられませんでした。もう一度押してください（同じ内容でもう一度送ります。二重にはなりません）。`
}

/** 予約を初めから選んでおくのは、同じ診療科の予約済みがちょうど1件で、ほかに同じ診療科の予約（来院せずを含む）がないときだけ（4.2）。 */
export function preselectedAppointment(rows: readonly AppointmentRow[], departmentId: string | null): string | null {
  if (departmentId === null) return null
  const same = rows.filter((r) => r.department.id === departmentId)
  return same.length === 1 && same[0]!.status === 'booked' ? same[0]!.appointmentId : null
}

/** 持ち主の設定の表示（会計連携の設定の画面）。 */
export const ownerLabels: Record<ReceiptVisitOwner, string> = {
  zero: 'ZERO で受付を作り、来院を ZERO からレセコンへ送る（zero）',
  receipt_system: 'レセコンの受付画面で受付を作り、ZERO の受付を結び付ける（receipt_system）',
}

/** 持ち主ごとの運用の案内（受入条件1。ADR-0035 決定1）。 */
export const ownerGuidance: Record<ReceiptVisitOwner, string> = {
  zero:
    'この設定のあいだは、ORCA（レセコン）の受付画面で受付を作らない運用にしてください。受付は ZERO で作り、来院は ZERO から送ります。レセコンで受付を作ると、同じ来院の受付がレセコンに2つでき、ZERO は送る前に止めます（同じ患者・同じ日・同じ診療科の受付がレセコンに既にある）。',
  receipt_system:
    'この設定のあいだは、受付をレセコンの受付画面で作ります。ZERO からは来院を送りません。医事職員は［レセコンの受付］の画面で、レセコンの受付ごとに ZERO の受付を作るか、既にある ZERO の受付に結び付けてください。',
}
