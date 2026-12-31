// 基本情報の訂正・変更の欄（画面D・E1。docs/specs/patients-ui.md 4.6節）の入力と、読んだ内容の比べ方。
// 触った欄かどうかは、サーバーの保存の形（DemographicsInput）にそろえて決める。書き方だけの違いや、元の値に戻した欄は「触っていない」。
import type { Demographics } from './api'
import { formatDate, parseBirthDate, storedKana, storedName, storedPhone, storedPostalCode, type Sex } from './format'

type TextKey = 'name' | 'nameKana' | 'birthDate' | 'postalCode' | 'address' | 'phone'
export type CorrectionKey = TextKey | 'sex'
/** 欄に入っている文字。 */
export type CorrectionInput = Readonly<Record<TextKey, string>> & { readonly sex: Sex }

/** 読んだ内容を、欄に入れる形にする。 */
export function inputOf(d: Demographics): CorrectionInput {
  return { name: d.name, nameKana: d.nameKana, birthDate: formatDate(d.birthDate), sex: d.sex, postalCode: d.postalCode ?? '', address: d.address ?? '', phone: d.phone ?? '' }
}

function stored(input: CorrectionInput, key: CorrectionKey): string | null {
  switch (key) {
    case 'name':
      return storedName(input.name)
    case 'nameKana':
      return storedKana(input.nameKana)
    case 'birthDate': {
      const parsed = parseBirthDate(input.birthDate)
      return parsed.kind === 'ok' ? parsed.iso : input.birthDate
    }
    case 'sex':
      return input.sex
    case 'postalCode':
      return storedPostalCode(input.postalCode)
    case 'phone':
      return storedPhone(input.phone)
    case 'address':
      return input.address.trim() === '' ? null : input.address.trim()
  }
}

/** 職員が触った欄か（読んだ内容 read と、保存の形で違うか）。 */
export function isTouched(input: CorrectionInput, read: Demographics, key: CorrectionKey): boolean {
  return input[key] !== inputOf(read)[key] && stored(input, key) !== read[key]
}

/** 読み直して before が after に替わったときの欄：触っていない欄は after の内容に替え、触った欄の入力は残す（UI-6-7。#1391）。 */
export function carryInput(input: CorrectionInput, before: Demographics, after: Demographics): CorrectionInput {
  const latest = inputOf(after)
  const text = (key: TextKey) => (isTouched(input, before, key) ? input[key] : latest[key])
  return {
    name: text('name'),
    nameKana: text('nameKana'),
    birthDate: text('birthDate'),
    sex: isTouched(input, before, 'sex') ? input.sex : latest.sex,
    postalCode: text('postalCode'),
    address: text('address'),
    phone: text('phone'),
  }
}
