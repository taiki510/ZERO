// 安全設定の確かめ（SM6）の、設定の名前と値の対応表（docs/specs/staff-administration.md 20.11 の「設定の名前と値」）。画面の部品を持たない計算だけを置く。
// 値の形が思ったものと違うときと、知らない設定は、届いた値をそのままの文字で出す（隠さない・画面全体を止めない）。値の良し悪しは書かない。
// サーバーに設定が増えて、ここへの追加が漏れると、通し試験 staff-security-review が「不明な設定」を見つけて落ちる。
import { ownerLabels } from '../billing/receiptFormat'
import { careDayTitles } from '../care/settingsApi'
import { encounterStatuses } from '../reception/api'
import { statusLabels } from '../reception/format'
import { unitLabels } from '../records/preinterview'
import { formatNumber } from '../ui'
import { allowedRolesText, authSettings } from './noticeText'
import { settingName } from './rules'

/** 値を画面の言葉にする。思った形でなければ null（届いた文字のまま出す）。 */
type Wording = { readonly name: string; readonly value: (value: unknown) => string | null }

type Rec = Readonly<Record<string, unknown>>
const isRec = (v: unknown): v is Rec => typeof v === 'object' && v !== null && !Array.isArray(v)
const isNumber = (v: unknown): v is number => typeof v === 'number' && Number.isFinite(v)
const lookUp = <T>(table: Readonly<Record<string, T>>, key: unknown): T | null => (typeof key === 'string' && Object.hasOwn(table, key) ? table[key] : null)

const notUsed = '使わない'
const quantity = (unit: string) => (v: unknown) => (isNumber(v) ? `${v}${unit}` : null)
const orNotUsed = (unit: string) => (v: unknown) => (v === null ? notUsed : quantity(unit)(v))
const flag = (yes: string, no: string) => (v: unknown) => (typeof v === 'boolean' ? (v ? yes : no) : null)
const choice = (table: Readonly<Record<string, string>>) => (v: unknown) => lookUp(table, v)

const visitClasses: Readonly<Record<string, string>> = { AMB: '外来', VR: '電話', HH: '訪問' }
/** 設定の画面では符号をかっこで添える。ここでは符号を出さない。 */
const owners = Object.fromEntries(Object.entries(ownerLabels).map(([key, label]) => [key, label.replace(`（${key}）`, '')]))

const settings: Readonly<Record<string, Wording>> = {
  ...Object.fromEntries(Object.entries(authSettings).map(([key, s]) => [key, { name: s.name, value: quantity(s.unit) }])),
  'audit.access_reason_required': { name: '受付のない患者を開くときに理由を選ばせる', value: flag('選ばせる', '選ばせない') },
  'audit.screening.after_hours': {
    name: '業務時間外の閲覧を拾う条件',
    value: (v) => {
      if (v === null) return notUsed
      if (!isRec(v) || typeof v.start !== 'string' || typeof v.end !== 'string') return null
      return `業務時間 ${v.start}〜${v.end}`
    },
  },
  'audit.screening.bulk_view': {
    name: '短い時間に多くの患者を開いた閲覧を拾う条件',
    value: (v) => {
      if (v === null) return notUsed
      return isRec(v) && isNumber(v.minutes) && isNumber(v.patients) ? `${v.minutes}分の間に${v.patients}人以上` : null
    },
  },
  'billing_link.receipt_visit_owner': { name: 'レセコンの受付の持ち主', value: choice(owners) },
  'billing_link.send_trigger': { name: '会計へ送るきっかけ', value: choice({ staff_operation: '医事職員の操作で送る', on_physician_finalize: '医師の確定と同時に送る' }) },
  'billing_link.terminal_busy_resend_max': { name: 'レセコンが他端末で使用中のときに、自動で送り直す回数', value: (v) => (v === 0 ? '0回（自動で送り直さない）' : quantity('回')(v)) },
  'billing_link.terminal_busy_resend_interval': { name: 'レセコンが他端末で使用中のときに、自動で送り直すまでの間隔', value: quantity('秒') },
  'billing_link.reconciliation_schedule': { name: '会計連携の照合を、決まった時刻に行う', value: flag('行う', '行わない') },
  'billing_link.reconciliation_time': {
    name: '会計連携の照合の時刻',
    value: (v) => (isNumber(v) && Number.isInteger(v) && v >= 0 && v < 24 * 60 ? `${String(Math.floor(v / 60)).padStart(2, '0')}:${String(v % 60).padStart(2, '0')}` : null),
  },
  'billing_link.settle_on_invoice_found': { name: 'レセコンに伝票が見つかったら、自動で会計済みにする', value: flag('する', 'しない') },
  'care.extraction.overdue_days': { name: '予約の日を過ぎた患者を拾う日数', value: orNotUsed('日') },
  'care.extraction.since_last_visit_days': { name: '最終受診からの日数で患者を拾う日数', value: orNotUsed('日') },
  ...Object.fromEntries(Object.entries(careDayTitles).map(([key, name]) => [key, { name, value: orNotUsed('日') }])),
  'care.extraction.early_window_days': { name: '予定より早い受診を数える日数', value: orNotUsed('日') },
  'care.visit_classes': {
    name: '受診に数える区分',
    value: (v) => {
      if (!Array.isArray(v)) return null
      const names = v.map((c) => lookUp(visitClasses, c))
      return names.length === 0 ? 'なし' : names.includes(null) ? null : names.join('・')
    },
  },
  'orders.lab_review.highlight_after_days': { name: '未確認の検査結果を目立たせるまでの日数', value: orNotUsed('日') },
  'orders.next_visit_guide.overdue_after_days': { name: '次回の目安を「過ぎた」と示すまでの日数', value: orNotUsed('日') },
  'orders.prescription_slip.signature_mode': { name: '処方箋の医師の氏名の刷り方', value: choice({ seal: '押印の枠を刷る', signature: '手書きの署名の場所を空ける' }) },
  'documents.care_plan.review_highlight_after_months': { name: '療養計画書の見直しを目立たせるまでの月数', value: orNotUsed('か月') },
  'reception.status_labels': {
    name: '受付の状態の名前',
    value: (v) => {
      if (v === null) return '標準の名前'
      if (!isRec(v) || !Object.entries(v).every(([status, name]) => Object.hasOwn(statusLabels, status) && typeof name === 'string')) return null
      const changed = encounterStatuses.filter((s) => typeof v[s] === 'string' && v[s] !== statusLabels[s]).map((s) => `${statusLabels[s]} → ${v[s] as string}`)
      return changed.length === 0 ? '標準の名前' : changed.join('、')
    },
  },
}

// ---- 測定の項目（キーに項目の ID が入る） ----

const measurementPrefix = 'records.measurement_item.'
const measurementName = (v: unknown) => (isRec(v) && typeof v.name === 'string' && v.name !== '' ? v.name : null)
const isBound = (v: unknown): v is number | string | null => v === null || isNumber(v) || typeof v === 'string'

function measurementValue(v: unknown): string | null {
  if (!isRec(v) || typeof v.active !== 'boolean' || typeof v.unit !== 'string') return null
  const { rangeLow: low = null, rangeHigh: high = null } = v
  if (!isBound(low) || !isBound(high)) return null
  const unit = lookUp(unitLabels as Readonly<Record<string, string>>, v.unit) ?? v.unit
  const range = low !== null && high !== null ? `${formatNumber(low)}〜${formatNumber(high)} ${unit}` : low !== null ? `${formatNumber(low)} ${unit} 以上` : high !== null ? `${formatNumber(high)} ${unit} 以下` : '範囲なし'
  return `${range}、${v.active ? '使う' : notUsed}`
}

function wordingOf(key: string): Wording | null {
  const permission = settingName(key)
  if (permission !== null) return { name: `${permission}を許す職種`, value: (v) => allowedRolesText(key, v) }
  return lookUp(settings, key)
}

export const isMeasurementItem = (key: string | null) => key !== null && key.startsWith(measurementPrefix)

/** 設定の名前。測定の項目の名前は、今の値、なければ前の値から取る。 */
export function reviewSettingName(key: string, before: unknown, after: unknown): string {
  if (isMeasurementItem(key)) {
    const name = measurementName(after) ?? measurementName(before)
    return name === null ? `測定の項目（${key.slice(measurementPrefix.length)}）の範囲` : `測定の項目「${name}」の範囲`
  }
  return wordingOf(key)?.name ?? `不明な設定（${key}）`
}

/** 届いた値の、そのままの文字。 */
export const rawText = (value: unknown): string => (value === null || value === undefined ? '値なし' : typeof value === 'string' ? value : JSON.stringify(value))

export function reviewSettingValue(key: string, value: unknown): string {
  return (isMeasurementItem(key) ? measurementValue(value) : (wordingOf(key)?.value(value) ?? null)) ?? rawText(value)
}

/** 測定の項目の、名前だけの変更（「体温 → 腋窩体温」）。名前が同じか、読めなければ null。 */
export function renamed(key: string | null, before: unknown, after: unknown): string | null {
  if (!isMeasurementItem(key)) return null
  const [from, to] = [measurementName(before), measurementName(after)]
  return from === null || to === null || from === to ? null : `${from} → ${to}`
}

/** キーの順によらない、値の比べ方（並びの順は意味があるので変えない）。 */
export function canonical(value: unknown): string {
  if (Array.isArray(value)) return `[${value.map(canonical).join(',')}]`
  if (isRec(value))
    return `{${Object.keys(value)
      .sort()
      .map((k) => `${JSON.stringify(k)}:${canonical(value[k])}`)
      .join(',')}}`
  return JSON.stringify(value ?? null)
}
