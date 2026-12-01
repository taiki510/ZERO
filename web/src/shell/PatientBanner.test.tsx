// 受入条件（#93 の2つ目）：すべての業務画面に、開いている患者を示す領域がある。
// 患者を開いていないときは「患者を開いていない」と分かる（REQ-204 の表示の場所）。
// 表示の中身（ID・氏名・カナ・生年月日・性別、同姓同名の印、アレルギー）は #88（T-16）の範囲。
//
// 【実装前の受入テスト】設計メモがないため、次の形を仮定している（実装担当は食い違いを報告すること）。
//   - src/shell/PatientBanner.tsx の named export `PatientBanner`。props は `patient: OpenPatient | null`。
//   - 領域は role="region"、アクセシブル名は「開いている患者」。
import { cleanup, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import { PatientBanner } from './PatientBanner'

afterEach(cleanup)

describe('PatientBanner（#93 受入条件2）', () => {
  it('患者を開いていないとき、「患者を開いていない」と表示する', () => {
    render(<PatientBanner patient={null} />)

    const region = screen.getByRole('region', { name: '開いている患者' })
    expect(region.textContent).toContain('患者を開いていない')
  })

  it('患者を開いていないときも、領域そのものは消えない（画面の位置が変わらない）', () => {
    render(<PatientBanner patient={null} />)

    expect(screen.queryAllByRole('region', { name: '開いている患者' })).toHaveLength(1)
  })

  it('患者を開いているとき、「患者を開いていない」とは表示せず、患者の識別情報を出す（架空の患者）', () => {
    render(
      <PatientBanner
        patient={{
          patientId: 'TEST-0000001',
          name: '試験 太郎',
          kana: 'シケン タロウ',
          birthDate: '1980-01-01',
          sex: 'male',
        }}
      />,
    )

    const region = screen.getByRole('region', { name: '開いている患者' })
    expect(region.textContent).not.toContain('患者を開いていない')
    expect(region.textContent).toContain('試験 太郎')
    expect(region.textContent).toContain('TEST-0000001')
  })
})
