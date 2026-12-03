// 入力の直し方と表示の形（#87。docs/specs/patients-ui.md 4.1・4.2節）。架空の値だけを使う。
import { describe, expect, it } from 'vitest'
import { formatBirth, formatPatientNumber, normalizeKana, normalizePatientNumberInput, parseBirthDate, storedKana, storedName } from './format'

const now = new Date('2026-12-03T03:00:00Z')

describe('カナの入力（REQ-201 の3、REQ-203）', () => {
  it('REQ-201-3：ひらがな・半角カナを全角カタカナに直し、空白を1つにそろえる', () => {
    expect(normalizeKana('かくう　たろう')).toEqual({ value: 'カクウ タロウ', invalid: '' })
    expect(normalizeKana('ｶｸｳ  ﾀﾛｳ')).toEqual({ value: 'カクウ タロウ', invalid: '' })
  })

  it('REQ-201-3：カタカナ・長音・中黒・空白以外の文字を返す（送らずに欄の近くに出すため）', () => {
    expect(normalizeKana('架空 タロウ').invalid).toBe('架空')
  })
})

describe('生年月日の入力（REQ-201 の4）', () => {
  it('REQ-201-4：19800101 と 1980/01/01 を読み、入力の確かめの年齢を数える', () => {
    expect(parseBirthDate('19800101', now)).toEqual({ kind: 'ok', iso: '1980-01-01', age: 46 })
    expect(parseBirthDate('1980/1/1', now)).toEqual({ kind: 'ok', iso: '1980-01-01', age: 46 })
  })

  it('REQ-201-4：未来の日付と存在しない日付を、それぞれの文で弾く', () => {
    expect(parseBirthDate('20270101', now)).toEqual({ kind: 'error', message: '未来の日付は入れられません' })
    expect(parseBirthDate('2025/02/30', now)).toEqual({ kind: 'error', message: '存在しない日付です（2月は28日か29日まで）' })
    expect(parseBirthDate('S55.1.1', now).kind).toBe('error')
  })
})

describe('患者IDの見せ方と入力（REQ-203 の1、UI-3-9）', () => {
  it('REQ-203-1：患者IDを7桁にそろえて見せ、全角数字・ハイフンの入力を直す', () => {
    expect(formatPatientNumber('12340')).toBe('0012340')
    expect(formatPatientNumber('123456789')).toBe('123456789')
    expect(normalizePatientNumberInput('００１２３-４０')).toBe('0012340')
    expect(normalizePatientNumberInput('12a')).toBeNull()
  })

  it('生年月日は YYYY/MM/DD と満年齢で見せる（UI-3-2）', () => {
    expect(formatBirth('1980-01-01', 46)).toBe('1980/01/01（満46歳）')
  })
})

describe('サーバーの保存の形にそろえる（REQ-208 の2。画面のレビューの必須1）', () => {
  it('REQ-208-2：氏名・カナは、前後の空白を除き、続く空白（半角・全角）を全角の空白1つにする', () => {
    expect(storedName('  架空 　太郎 ')).toBe('架空　太郎')
    expect(storedName('架空　太郎')).toBe('架空　太郎')
    expect(storedKana('かくう  たろう')).toBe('カクウ　タロウ')
    expect(storedKana('カクウ　タロウ')).toBe('カクウ　タロウ')
    expect(storedKana('ｶｸｳ ﾀﾛｳ')).toBe('カクウ　タロウ')
  })
})
