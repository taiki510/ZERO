// 患者の画面で使う、表示の形と入力の直し方（docs/specs/patients-ui.md 4.1・4.2節）。
// 最後の判定はサーバー（docs/specs/patients.md 4.3・5.2節）。ここは、送る前に気づけるようにする補助。
import { formatDate } from '../ui/format'

// 日付・日時・患者IDの書式は、全画面で共通の関数（web/src/ui/format.ts）を使う（#664）。日時は日本時間で出す（UW-4-2）。
// 以前の formatDateTime は端末の時間帯で時刻を出していた（#659 の背景の6）。
export { formatDate, formatDateTime, formatPatientNumber } from '../ui/format'

export type Sex = 'male' | 'female' | 'other' | 'unknown'

export const sexLabels: Record<Sex, string> = { male: '男', female: '女', other: 'その他', unknown: '不明' }
export const sexOrder: readonly Sex[] = ['male', 'female', 'other', 'unknown']

export function isSex(value: unknown): value is Sex {
  return value === 'male' || value === 'female' || value === 'other' || value === 'unknown'
}

/** 生年月日と、サーバーが返した年齢（4.1節。表示の年齢は画面で数えない）。 */
export function formatBirth(birthDate: string, age?: number): string {
  return age === undefined ? formatDate(birthDate) : `${formatDate(birthDate)}（満${age}歳）`
}

/** 患者IDの入力：全角数字を半角に、空白・ハイフンを除く。数字以外が残れば null。 */
export function normalizePatientNumberInput(value: string): string | null {
  const text = value.normalize('NFKC').replace(/[\s\-‐−ー]/g, '')
  return /^\d+$/.test(text) ? text : null
}

const katakanaAllowed = /^[ァ-ヺー・ ]*$/

/**
 * カナの入力を直す：半角を全角に（NFKC）、ひらがなをカタカナに、空白を1つにそろえる。
 * 直した値と、カタカナ・長音・中黒・空白以外の文字（あれば）を返す。
 */
export function normalizeKana(value: string): { value: string; invalid: string } {
  const nfkc = value.normalize('NFKC')
  const converted = Array.from(nfkc)
    .map((ch) => {
      const code = ch.codePointAt(0) ?? 0
      return code >= 0x3041 && code <= 0x3096 ? String.fromCodePoint(code + 0x60) : ch
    })
    .join('')
    .replace(/\s+/g, ' ')
    .trim()
  const invalid = Array.from(converted)
    .filter((ch) => !katakanaAllowed.test(ch))
    .join('')
  return { value: converted, invalid }
}

/**
 * 氏名をサーバーの保存の形にそろえる（DemographicsInput.NormalizeName：前後の空白を除き、続く空白（半角・全角）を全角の空白1つに）。
 * 訂正で「変えたかどうか」をサーバーと同じ形で比べるために使う（4.6節）。
 */
export function storedName(value: string): string {
  return value.replace(/^[ 　]+|[ 　]+$/g, '').replace(/[ 　]+/g, '　')
}

/** カナをサーバーの保存の形にそろえる（DemographicsInput.NormalizeKana：NFKC の後、続く空白を全角の空白1つに）。ひらがなはカタカナに直す。 */
export function storedKana(value: string): string {
  return normalizeKana(value).value.replaceAll(' ', '　')
}

/** 郵便番号をサーバーの保存の形にそろえる（DemographicsInput.NormalizePostalCode：NFKC の後、空白とハイフンを除く。空なら null）。 */
export function storedPostalCode(value: string): string | null {
  return value.trim() === '' ? null : value.normalize('NFKC').replace(/[ 　-]/g, '')
}

/** 電話番号をサーバーの保存の形にそろえる（DemographicsInput.NormalizePhone：NFKC の後、空白・ハイフン・丸括弧を除く。空なら null）。 */
export function storedPhone(value: string): string | null {
  return value.trim() === '' ? null : value.normalize('NFKC').replace(/[ 　\-()]/g, '')
}

/** 地域（日本）の今日の日付（入力の確かめのためだけに使う。4.1節）。 */
export function todayInJapan(now: Date = new Date()): { y: number; m: number; d: number } {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Tokyo', year: 'numeric', month: '2-digit', day: '2-digit' })
    .format(now)
    .split('-')
  return { y: Number(parts[0]), m: Number(parts[1]), d: Number(parts[2]) }
}

export type BirthParse =
  | { kind: 'empty' }
  | { kind: 'ok'; iso: string; age: number }
  | { kind: 'error'; message: string }

/** 生年月日の入力（19800101 か 1980/01/01）を読む（4.2節）。年齢は入力の確かめのためだけに数える。 */
export function parseBirthDate(value: string, now: Date = new Date()): BirthParse {
  const text = value.normalize('NFKC').trim()
  if (text === '') return { kind: 'empty' }
  const m = /^(\d{4})(\d{2})(\d{2})$/.exec(text) ?? /^(\d{4})[/-](\d{1,2})[/-](\d{1,2})$/.exec(text)
  if (m === null) return { kind: 'error', message: '生年月日は 19800101 か 1980/01/01 の形で入れてください' }
  const y = Number(m[1])
  const mo = Number(m[2])
  const d = Number(m[3])
  const date = new Date(Date.UTC(y, mo - 1, d))
  if (mo < 1 || mo > 12 || date.getUTCMonth() !== mo - 1 || date.getUTCDate() !== d) {
    return { kind: 'error', message: '存在しない日付です（2月は28日か29日まで）' }
  }
  const today = todayInJapan(now)
  const key = (a: number, b: number, c: number) => a * 10000 + b * 100 + c
  if (key(y, mo, d) > key(today.y, today.m, today.d)) return { kind: 'error', message: '未来の日付は入れられません' }
  if (y < 1900) return { kind: 'error', message: '生年月日を正しい日付で入れてください' }
  const age = today.y - y - (key(0, today.m, today.d) < key(0, mo, d) ? 1 : 0)
  const p = (n: number) => String(n).padStart(2, '0')
  return { kind: 'ok', iso: `${y}-${p(mo)}-${p(d)}`, age }
}

/** 郵便番号・電話番号を、保存の形（数字だけ）にそろえて比べる（4.3節の「開いて確かめる段」）。 */
export function digitsOnly(value: string | null | undefined): string {
  return (value ?? '').normalize('NFKC').replace(/\D/g, '')
}

export function sameText(a: string | null | undefined, b: string | null | undefined): boolean {
  return (a ?? '').normalize('NFKC').trim().replace(/\s+/g, ' ') === (b ?? '').normalize('NFKC').trim().replace(/\s+/g, ' ')
}

/** 空の項目は「なし」と出す（4.5節）。 */
export function orNone(value: string | null | undefined): string {
  return value === null || value === undefined || value.trim() === '' ? 'なし' : value
}
