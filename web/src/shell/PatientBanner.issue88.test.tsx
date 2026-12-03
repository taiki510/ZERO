// #88（開いている患者の常時表示と、取り違えの防止。リスクA）の受入テスト：帯2（PatientBanner）の単体。
// 実装より先に書いた（実装前の受入テスト）。設計：docs/specs/ui-guidelines.md 3節（UI-3-x）、docs/specs/patients-ui.md 3節。
// 範囲：REQ-204 の1〜3（5のアレルギーの印は #89）、NFR-027 の1。アレルギーの印はここでは確かめない。
// 架空の患者だけを使う。
import { cleanup, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import type { PatientId } from '../patients/patientId'
import { PatientBanner } from './PatientBanner'

afterEach(cleanup)

const patient = {
  patientNumber: '12340',
  name: '試験 太郎',
  kana: 'シケン タロウ',
  birthDate: '1980-01-01',
  age: 46,
  sex: 'male' as const,
}

const region = () => screen.getByRole('region', { name: '開いている患者' })

describe('REQ-204-1：識別情報が常に出ている', () => {
  it('REQ-204-1・UI-3-1：患者ID・カナ・氏名・生年月日（年齢）・性別を、この順で出す', () => {
    render(<PatientBanner patient={patient} />)

    const text = region().textContent ?? ''
    const positions = ['0012340', 'シケン タロウ', '試験 太郎', '1980/01/01（満46歳）', '男'].map((s) => text.indexOf(s))
    expect(positions.every((p) => p >= 0)).toBe(true)
    expect([...positions].sort((a, b) => a - b)).toEqual(positions)
  })

  it('REQ-204-1・UI-3-2：年齢はサーバーが返した値を出し、画面では数えない（年齢がなければ「満○歳」を出さない）', () => {
    const withoutAge = { ...patient, age: undefined }
    render(<PatientBanner patient={withoutAge} />)

    expect(region().textContent).toContain('1980/01/01')
    expect(region().textContent).not.toMatch(/満\d+歳/)
  })

  it('REQ-204-1・UI-3-3：開いていないときは「患者を開いていません」と出し、領域は消さない', () => {
    render(<PatientBanner patient={null} />)

    expect(screen.getAllByRole('region', { name: '開いている患者' })).toHaveLength(1)
    expect(region().textContent).toContain('患者を開いていません')
  })

  it('REQ-204-1：患者の内部のID（uuid）は帯2に出さない。画面に出すのは患者ID（患者番号）だけ', () => {
    const internal = '0b6f2f3e-6c36-4f0e-9a8e-3d0f8f4f0a11'
    render(<PatientBanner patient={{ ...patient, linkedPatients: [{ patientId: internal as PatientId, patientNumber: '12357' }] }} />)

    expect(region().textContent).not.toContain(internal)
  })
})

describe('REQ-204-2：同姓同名（カナが同じ）の印', () => {
  it('REQ-204-2・UI-3-4：同じ読みの患者がいるときは、文字の印を帯2の中に出す', () => {
    render(<PatientBanner patient={{ ...patient, hasSameKana: true }} />)

    expect(within(region()).getByText('同じ読みの患者あり')).toBeTruthy()
  })

  it('REQ-204-2：同じ読みの患者がいないときは、印を出さない', () => {
    render(<PatientBanner patient={{ ...patient, hasSameKana: false }} />)

    expect(region().textContent).not.toContain('同じ読みの患者あり')
  })
})

describe('REQ-204-3：切り替えの知らせ（UI-3-6）', () => {
  it('REQ-204-3・UI-3-6：知らせは role="status" で出し、読み上げにも届く', () => {
    render(<PatientBanner patient={patient} notice="患者を切り替えました：試験 太郎" />)

    expect(within(region()).getByRole('status').textContent).toContain('患者を切り替えました：試験 太郎')
  })

  it('REQ-204-3・UI-3-6：知らせがないときも status の領域は残る（後から入る知らせを読み上げられるように）', () => {
    render(<PatientBanner patient={patient} />)

    expect(within(region()).getByRole('status').textContent).toBe('')
  })
})

describe('NFR-027-1：患者を取り違えやすい状態を作らない', () => {
  it('NFR-027-1・UI-3-7：新しい患者を登録している間は、前の患者の氏名・患者IDを帯2に残さない', () => {
    render(<PatientBanner patient={patient} registering />)

    expect(region().textContent).toContain('新しい患者を登録しています')
    expect(region().textContent).not.toContain('試験 太郎')
    expect(region().textContent).not.toContain('0012340')
  })

  it('NFR-027-1・UI-6-1：読み込んでいる間は、前の患者の氏名・患者IDを帯2に残さない', () => {
    render(<PatientBanner patient={patient} loading />)

    expect(region().textContent).not.toContain('試験 太郎')
    expect(region().textContent).not.toContain('0012340')
  })

  it('REQ-209-2・UI-3-1：同一人物の疑いの相手は患者IDだけを出し、相手の氏名は出さない（2人分の氏名が並ばない）', () => {
    render(<PatientBanner patient={{ ...patient, linkedPatients: [{ patientId: 'p-2' as PatientId, patientNumber: '12357' }] }} />)

    expect(region().textContent).toContain('0012357')
    expect(region().textContent?.match(/試験/g)).toHaveLength(1)
  })
})
