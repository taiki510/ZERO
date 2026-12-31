// 日時と、数値と単位の書式（#664）。全画面でこの関数を使う。
// 決まり：docs/specs/ui-guidelines.md の UI-8-5・UI-8-7、docs/specs/ui-writing.md の4節（UW-4-1〜4-4）。
//
// 時刻は、医療機関の時間帯（今は日本時間）で出し、端末の時間帯で出さない（UW-4-2）。
// 端末の時間帯が日本以外でも同じ文字になることを、format.test.ts が時間帯を変えて確かめる。

/** 医療機関の時間帯。複数の時間帯の医療機関を扱うまでは日本時間だけ。 */
export const clinicTimeZone = 'Asia/Tokyo'

const parts = new Intl.DateTimeFormat('en-US', {
  timeZone: clinicTimeZone,
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  hour: '2-digit',
  minute: '2-digit',
  weekday: 'short',
  // 0時を「24」と出す処理系があるので、0〜23 に決める。
  hourCycle: 'h23',
})

const weekdays: Record<string, string> = { Sun: '日', Mon: '月', Tue: '火', Wed: '水', Thu: '木', Fri: '金', Sat: '土' }

type Fields = { year: string; month: string; day: string; hour: string; minute: string; weekday: string }

/** 時点（ISO 8601 の文字か Date か、1970年からのミリ秒）を、日本時間の年・月・日・時・分に分ける。読めなければ null。 */
function clinicFields(at: string | number | Date): Fields | null {
  const d = at instanceof Date ? at : new Date(at)
  if (Number.isNaN(d.getTime())) return null
  const map = Object.fromEntries(parts.formatToParts(d).map((p) => [p.type, p.value]))
  return {
    year: map.year ?? '',
    month: map.month ?? '',
    day: map.day ?? '',
    hour: map.hour === '24' ? '00' : (map.hour ?? ''),
    minute: map.minute ?? '',
    weekday: weekdays[map.weekday ?? ''] ?? '',
  }
}

const fallback = (at: string | number | Date): string => (typeof at === 'string' ? at : '')

/** 時点を「2026/12/12 09:55」（日本時間）にする（UW-4-1）。読めなければ受け取った文字をそのまま返す。 */
export function formatDateTime(at: string | number | Date): string {
  const f = clinicFields(at)
  return f === null ? fallback(at) : `${f.year}/${f.month}/${f.day} ${f.hour}:${f.minute}`
}

/** 時点の日付を「2026/12/12」（日本時間）にする。読めなければ受け取った文字をそのまま返す。 */
export function formatDateOf(at: string | number | Date): string {
  const f = clinicFields(at)
  return f === null ? fallback(at) : `${f.year}/${f.month}/${f.day}`
}

/** 時点の時刻を「09:55」（日本時間、24時間制）にする。日付が明らかな表（今日の受付一覧など）だけで使う（UW-4-1）。 */
export function formatTime(at: string | number | Date): string {
  const f = clinicFields(at)
  return f === null ? fallback(at) : `${f.hour}:${f.minute}`
}

/** 時点の日付を曜日つきの「2026/12/12（土）」（日本時間）にする。曜日が判断に効く場面（予約）で使う（UI-8-7）。 */
export function formatDateWithWeekday(at: string | number | Date): string {
  const f = clinicFields(at)
  return f === null ? fallback(at) : `${f.year}/${f.month}/${f.day}（${f.weekday}）`
}

/**
 * 日付だけの値（「2026-12-12」。生年月日・診療日など、時間帯を持たない日付）を「2026/12/12」にする（UW-4-1）。
 * 時間帯で日がずれないよう、Date に通さずに文字のまま直す。
 */
export function formatDate(date: string): string {
  return date.replaceAll('-', '/')
}

/** 患者ID（患者番号）を7桁にそろえて見せる（patients-ui.md 4.1節、UI-3-9）。7桁を超える番号はそのまま。 */
export function formatPatientNumber(patientNumber: string): string {
  return patientNumber.padStart(7, '0')
}

/**
 * 日付の入力（8桁の数字か YYYY/MM/DD・YYYY-MM-DD。全角も受ける）を YYYY-MM-DD にする。読めなければ null。
 * 値は推し量らない（年を省いた「12/15」、和暦、存在しない日は読まない。VD-5-9・UW-4-7、#777）。
 */
export function parseDateInput(value: string): string | null {
  const text = value.normalize('NFKC').trim()
  const m = /^(\d{4})(\d{2})(\d{2})$/.exec(text) ?? /^(\d{4})[/-](\d{1,2})[/-](\d{1,2})$/.exec(text)
  if (m === null) return null
  const y = Number(m[1])
  const mo = Number(m[2])
  const d = Number(m[3])
  const date = new Date(Date.UTC(y, mo - 1, d))
  if (y < 1900 || mo < 1 || mo > 12 || date.getUTCMonth() !== mo - 1 || date.getUTCDate() !== d) return null
  const p = (n: number) => String(n).padStart(2, '0')
  return `${y}-${p(mo)}-${p(d)}`
}

/** 24時間制の時刻の入力（HH:MM か 4桁の数字。全角も受ける）を HH:MM にする。読めなければ null。 */
export function parseTimeInput(value: string): string | null {
  const text = value.normalize('NFKC').trim()
  const m = /^(\d{1,2}):(\d{2})$/.exec(text) ?? /^(\d{2})(\d{2})$/.exec(text)
  if (m === null) return null
  const h = Number(m[1])
  const mi = Number(m[2])
  if (h > 23 || mi > 59) return null
  return `${String(h).padStart(2, '0')}:${String(mi).padStart(2, '0')}`
}

/** 日付の欄と時刻の欄に打った文字を、日本時間の「2026-12-12T09:55」にする（比べる・送るときに使う）。どちらかが読めなければ null。 */
export function joinClinicInput(date: string, time: string): string | null {
  const d = parseDateInput(date)
  const t = parseTimeInput(time)
  return d === null || t === null ? null : `${d}T${t}`
}

/** 時点を、日付の欄（YYYY/MM/DD）と時刻の欄（HH:MM）に入れる文字にする（日本時間）。読めなければどちらも空。 */
export function splitClinicInput(at: string | number | Date): { readonly date: string; readonly time: string } {
  const [date = '', time = ''] = (toClinicInputValue(at) ?? '').split('T')
  return { date: formatDate(date), time }
}

/** datetime-local の欄に入れる値（日本時間の「2026-12-12T09:55」）。読めなければ null。 */
export function toClinicInputValue(at: string | number | Date): string | null {
  const f = clinicFields(at)
  return f === null ? null : `${f.year}-${f.month}-${f.day}T${f.hour}:${f.minute}`
}

/** datetime-local の欄の値（日本時間として読む）を、時差つきの ISO 8601（「2026-12-12T09:55:00+09:00」）にする。読めなければ null。 */
export function fromClinicInputValue(value: string): string | null {
  return /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(value) ? `${value}:00+09:00` : null
}

/**
 * 数の書き方（UI-8-5、UW-4-4）：1より小さい数の小数点の前の0を省かない（「.5」→「0.5」）、整数に「.0」を付けない（「5.0」→「5」）。
 * 小数の桁はそのまま（「0.25」「7.25」は変えない）。数でない文字は、そのまま返す。
 * 検査結果の値（有効な桁に意味がある）にはまだ当てない（#720）。
 */
export function formatNumber(value: number | string): string {
  const text = typeof value === 'number' ? (Number.isFinite(value) ? String(value) : '') : value.trim()
  const m = /^([+-]?)(\d*)(?:\.(\d*))?$/.exec(text)
  if (m === null || (m[2] === '' && (m[3] ?? '') === '')) return text
  const sign = m[1] === '+' ? '' : m[1]
  const whole = m[2] === '' ? '0' : m[2].replace(/^0+(?=\d)/, '')
  const fraction = m[3] ?? ''
  return /^0*$/.test(fraction) ? `${sign}${whole}` : `${sign}${whole}.${fraction}`
}

/**
 * 数値に単位を添える（UW-4-3）。英字の単位（kg・mg・mmHg・%・mg/dL）は数値との間に半角の空白を1つ挟み、
 * 日本語の単位（錠・日分・回）は挟まない。数の書き方は formatNumber と同じ。
 */
export function formatQuantity(value: number | string, unit: string): string {
  const number = formatNumber(value)
  const u = unit.trim()
  if (u === '') return number
  return /^[぀-ヿ㐀-鿿ｦ-ﾟ]/.test(u) ? `${number}${u}` : `${number} ${u}`
}
