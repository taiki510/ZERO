// 継続管理の画面に出す言葉（docs/specs/care-followup.md 12.9）と、日付・日時の形（UI-8-7）。英語の符号は画面に出さない。
import type { CarePatient, CareStaff, CareAppointment, PatientKey } from './api'
import { formatPatientNumber } from '../patients/format'

const label = (table: Readonly<Record<string, string>>, code: string | null, unknown: string): string =>
  code === null ? unknown : Object.hasOwn(table, code) ? (table[code] as string) : `${unknown}（${code}）`

export const methodLabels: Readonly<Record<string, string>> = { phone: '電話', letter: '郵送', in_person: '対面', other: 'その他' }
export const resultLabels: Readonly<Record<string, string>> = {
  reached: 'つながった',
  not_reached: 'つながらない',
  message_left: '伝言を残した',
  wrong_number: '番号が違う',
  other: 'その他',
}
const appointmentStatusLabels: Readonly<Record<string, string>> = {
  booked: '予約済み',
  pending: '仮の予約',
  noshow: '来院せず',
  cancelled: '取り消し',
  fulfilled: '受診済み',
  proposed: '提案',
  arrived: '来院',
  'checked-in': '受付済み',
  waitlist: '待ち',
  'entered-in-error': '誤って入れた予定',
}
export const outcomeLabels: Readonly<Record<string, string>> = {
  appointment_booked: '予約あり',
  visit_confirmed: '受診を確かめた',
  lab_resolved: '結果を確かめた（指示の取消を含む）',
  transferred: '他院へ移った',
  declined: '本人が受診を望まない',
  unreachable: '連絡がつかない',
  other: 'その他',
}
export const cancelReasonLabels: Readonly<Record<string, string>> = { created_in_error: '誤って作った', duplicate: '重複', other: 'その他' }
const genderLabels: Readonly<Record<string, string>> = { male: '男性', female: '女性', other: 'その他', unknown: '不明' }

/** 連携元での状態の文（サーバーの SourceStateText と同じ言葉。12.5）。「読める」は null。 */
const sourceStateLabels: Readonly<Record<string, string>> = {
  not_found: '連携元で患者が見つからない',
  ambiguous: '連携元で同じ番号の患者が複数いる',
  inactive: '連携元で使われていない記録',
  deceased: '連携元で死亡',
  key_system_mismatch: '連携元の構成と番号の種類が違う',
  malformed: '連携元の患者の記録の形が正しくない',
  identity_mismatch: '連携元の患者の生年月日が、登録のときに確かめた日と違う（別の人を指している可能性）',
  identity_unconfirmed: '登録のときの本人の確かめの記録がない',
}

/** 読めなかった理由（12.11 の8 の unreadableReason）。 */
const unreadableLabels: Readonly<Record<string, string>> = {
  'source-unavailable': '連携元が止まっているか、応答が時間切れでした',
  'not-found': '連携元でこの患者IDの患者が見つかりません',
  'key-system-mismatch': '連携元の構成と患者IDの種類が違います',
  'source-not-configured': '連携元が設定されていません',
  'identity-mismatch': '連携元の患者の生年月日が、登録のときに確かめた日と違います（別の人を指している可能性があります）',
  'identity-unconfirmed': '登録のときの本人の確かめの記録がありません',
  ambiguous: '連携元で同じ患者IDの患者が複数います',
  malformed: '連携元の患者の記録の形が正しくありません',
}

export const UNKNOWN_SOURCE = '分かりません（連携元を読めません）'

export const methodLabel = (code: string) => label(methodLabels, code, '不明な方法')
export const resultLabel = (code: string | null) => label(resultLabels, code, '不明な結果')
export const appointmentStatusLabel = (code: string) => label(appointmentStatusLabels, code, '不明な状態')
export const outcomeLabel = (code: string | null) => label(outcomeLabels, code, '不明な閉じ方')
export const cancelReasonLabel = (code: string | null) => label(cancelReasonLabels, code, '不明な理由')
export const genderLabel = (code: string | null) => label(genderLabels, code, '性別不明')
export const unreadableText = (code: string | null) => label(unreadableLabels, code, '読めなかった理由は分かりません')

/** 連携元での状態が「読める」以外なら、その文。 */
export function sourceStateText(patient: CarePatient): string | null {
  if (!patient.readable || patient.sourceState === null || patient.sourceState === 'readable') return null
  return label(sourceStateLabels, patient.sourceState, '連携元での状態が不明')
}

const weekdays = ['日', '月', '火', '水', '木', '金', '土']

/** YYYY-MM-DD を YYYY/MM/DD（曜）にする。 */
export function dateWithWeekday(iso: string): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(iso)
  if (m === null) return iso
  const day = new Date(Date.UTC(Number(m[1]), Number(m[2]) - 1, Number(m[3]))).getUTCDay()
  return `${m[1]}/${m[2]}/${m[3]}（${weekdays[day]}）`
}

export const slashDate = (iso: string) => iso.slice(0, 10).replaceAll('-', '/')

const tokyo = new Intl.DateTimeFormat('ja-JP', {
  timeZone: 'Asia/Tokyo',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
})

/** 日時を日本時間の部品に分ける（日付は YYYY-MM-DD、時刻は HH:MM）。 */
export function tokyoParts(iso: string): { date: string; time: string } | null {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return null
  const parts = Object.fromEntries(tokyo.formatToParts(d).map((p) => [p.type, p.value]))
  return { date: `${parts.year}-${parts.month}-${parts.day}`, time: `${parts.hour}:${parts.minute}` }
}

/** 日時を YYYY/MM/DD HH:MM（日本時間）で出す。 */
export function tokyoDateTime(iso: string): string {
  const p = tokyoParts(iso)
  return p === null ? iso : `${slashDate(p.date)} ${p.time}`
}

/** 予定の日付（曜）と時刻。開始の日時がなければ日付だけ。 */
export function appointmentWhen(a: CareAppointment): string {
  const p = a.start === null ? null : tokyoParts(a.start)
  return p === null ? dateWithWeekday(a.date) : `${dateWithWeekday(p.date)} ${p.time}`
}

export const staffText = (s: CareStaff | null) => (s === null ? '不明な職員' : (s.displayName ?? '不明な職員（この医療機関にいない）'))

/** 患者の呼び方（知らせ・ダイアログの見出しに使う）。読めなければ患者IDだけ。 */
export function patientCall(p: CarePatient): string {
  return p.readable && p.name !== null ? `${p.name}（患者ID ${p.patientKey.value}）` : `患者ID ${p.patientKey.value} の患者（氏名を読めません）`
}

/** 生年月日と年齢。 */
export function birthText(p: CarePatient): string {
  if (p.birthDate === null) return '生年月日不明'
  return p.age === null ? slashDate(p.birthDate) : `${slashDate(p.birthDate)}（満${p.age}歳）`
}

/** カナの比べ方（空白の違いを見ない）。 */
export const kanaKey = (kana: string | null) => (kana === null ? null : kana.normalize('NFKC').replace(/\s/g, ''))

/** 本体（ZERO）の患者番号の識別子の system（ZeroFhirCanonical.Sid("patient-number")）。 */
const ZERO_PATIENT_NUMBER_SYSTEM = 'https://zero-emr.invalid/fhir/sid/patient-number'

/**
 * 画面に出す患者ID。連携元が本体のときは、帯2・患者を探す画面と同じ形（0000045）にする（12.5・UI-3-1。照らす目印をそろえる）。
 * 本体でない連携元の鍵は、値のまま出す（連携元の患者番号の形は分からないため。12.12）。
 */
export function patientIdText(key: PatientKey): string {
  return key.system === ZERO_PATIENT_NUMBER_SYSTEM && /^[0-9]+$/.test(key.value) ? formatPatientNumber(key.value) : key.value
}
