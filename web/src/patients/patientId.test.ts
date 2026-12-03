// #88：患者IDを専用の型（PatientId）で表す（CLAUDE.md「患者IDは専用の型で表す」、#88 のコメント）。
// 型の取り違え（患者番号や素の文字列を患者IDとして渡す）は型の検査（npm run typecheck）で止まる。
// ここでは、APIの応答から患者IDを作るところで、形の違う値を推測で補わずに断ることを確かめる。
import { describe, expect, it } from 'vitest'
import { UnexpectedResponseError } from '../auth/session'
import { parseIdentityRow } from './api'
import { parsePatientId } from './patientId'

const row = {
  patientNumber: '12340',
  name: '試験　太郎',
  nameKana: 'シケン　タロウ',
  birthDate: '1980-01-01',
  age: 46,
  sex: 'male',
}

describe('NFR-027・#88：患者IDの専用の型', () => {
  it('空でない文字列は患者IDとして受け取る', () => {
    expect(parsePatientId('0b6f2f3e-6c36-4f0e-9a8e-3d0f8f4f0a11')).toBe('0b6f2f3e-6c36-4f0e-9a8e-3d0f8f4f0a11')
  })

  it('空・空白だけ・文字列でない値は患者IDにしない', () => {
    expect(parsePatientId('')).toBeNull()
    expect(parsePatientId('  ')).toBeNull()
    expect(parsePatientId(12340)).toBeNull()
    expect(parsePatientId(null)).toBeNull()
    expect(parsePatientId(undefined)).toBeNull()
  })

  it('APIの応答の患者IDが無い・空なら、推測で補わずに応答の形の誤りにする', () => {
    expect(() => parseIdentityRow({ ...row })).toThrow(UnexpectedResponseError)
    expect(() => parseIdentityRow({ ...row, patientId: '' })).toThrow(UnexpectedResponseError)
    expect(parseIdentityRow({ ...row, patientId: 'p-1' }).patientId).toBe('p-1')
  })
})
