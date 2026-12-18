// 受付の状態の名前の、画面での止め（docs/specs/reception-list-remaining.md 14.9。HZ-164）。
// 同じ規則はサーバーの検証にもある（6.3 の 2・6・7）。画面の止めは補助で、保存の前に欄の下に直し方を出すために使う。
import { encounterStatuses, type EncounterStatus } from './api'
import { statusLabels as defaultLabels } from './format'

export const STATUS_LABEL_MAX = 10

/** 絞り込みの組の名前（14.3）。状態の名前にしない（6.3 の7）。 */
const groupNames = ['予診待ち', '診察待ち'] as const

export type StatusLabelInputs = Record<EncounterStatus, string>

/** 前後の空白を除き NFC にした名前（サーバーの正規化と同じ。6.3 の2）。 */
export function normalizeStatusLabel(name: string): string {
  return name.trim().normalize('NFC')
}

/**
 * 1つの状態の新しい名前の誤り。ほかの6つの状態の既定の名前・新しい名前のどれかと同じ・含む・含まれるときと、
 * 組の名前と同じときに、直し方を書いた文を返す（14.9 の文）。誤りがなければ null。
 */
export function statusLabelError(status: EncounterStatus, names: StatusLabelInputs): string | null {
  const name = normalizeStatusLabel(names[status])
  const length = [...name].length
  if (length === 0 || length > STATUS_LABEL_MAX) return `名前は1〜${STATUS_LABEL_MAX}文字で入れてください。`
  if (/[\p{Cc}\p{Cf}]/u.test(name)) return '改行や制御文字は使えません。'
  for (const g of groupNames) {
    if (name === g) return `「${g}」は絞り込みの名前なので使えません。`
  }
  for (const other of encounterStatuses) {
    if (other === status) continue
    for (const otherName of [defaultLabels[other], normalizeStatusLabel(names[other])]) {
      if (otherName === '') continue
      const relation = name === otherName ? 'と同じ' : otherName.includes(name) ? 'に含まれる' : name.includes(otherName) ? 'を含む' : null
      if (relation !== null) return `「${otherName}」（ほかの状態の名前）${relation}ため使えません。別の名前を入れてください。`
    }
  }
  return null
}
