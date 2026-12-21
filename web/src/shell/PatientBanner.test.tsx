// 受入条件（#93 の2つ目）：すべての業務画面に、開いている患者を示す領域がある。
// 患者を開いていないときは「患者を開いていません」と分かる（REQ-204 の表示の場所。文は #88 で UI-3-3 の形に直した）。
// #87：帯2に識別情報5つ（UI-3-1）と、同一人物の疑いの印（REQ-209 の2。相手の氏名は出さない）を出す。
//
// 形：src/shell/PatientBanner.tsx の named export `PatientBanner`。領域は role="region"、アクセシブル名は「開いている患者」。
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

describe('PatientBanner（#93 受入条件2）', () => {
  it('患者を開いていないとき、「患者を開いていません」と表示する', () => {
    render(<PatientBanner patient={null} />)

    const region = screen.getByRole('region', { name: '開いている患者' })
    expect(region.textContent).toContain('患者を開いていません')
  })

  it('患者を開いていないときも、領域そのものは消えない（画面の位置が変わらない）', () => {
    render(<PatientBanner patient={null} />)

    expect(screen.queryAllByRole('region', { name: '開いている患者' })).toHaveLength(1)
  })

  it('患者を開いているとき、「患者を開いていません」とは表示せず、患者の識別情報を出す（架空の患者）', () => {
    render(<PatientBanner patient={patient} />)

    const region = screen.getByRole('region', { name: '開いている患者' })
    expect(region.textContent).not.toContain('患者を開いていません')
    expect(region.textContent).toContain('試験 太郎')
    expect(region.textContent).toContain('0012340')
    expect(region.textContent).toContain('1980/01/01（満46歳）')
    expect(region.textContent).toContain('男')
  })
})

describe('PatientBanner の同一人物の疑い（#87、REQ-209 の2）', () => {
  it('REQ-209-2：相手の患者IDを「同一人物の疑い：患者ID」で出し、相手の氏名は出さない', () => {
    render(<PatientBanner patient={{ ...patient, linkedPatients: [{ patientId: 'p-2' as PatientId, patientNumber: '12357' }] }} />)

    const region = screen.getByRole('region', { name: '開いている患者' })
    expect(region.textContent).toContain('同一人物の疑い：')
    expect(screen.getByRole('button', { name: '患者ID 0012357' })).toBeTruthy()
  })

  it('新しい患者の登録中は、前の患者を出さずに「新しい患者を登録しています」と出す', () => {
    render(<PatientBanner patient={patient} registering />)

    const region = screen.getByRole('region', { name: '開いている患者' })
    expect(region.textContent).toContain('新しい患者を登録しています（まだ登録されていません）')
    expect(region.textContent).not.toContain('試験 太郎')
  })
})

describe('PatientBanner の識別の段の組（#966 の画面の設計 2.2）', () => {
  it('#966 2.2：識別の5項目は、項目名と値が1つの組の箱に入り（折り返しは組の切れ目でだけ起きる）、並びの順は 患者ID・カナ・氏名・生年月日・性別 のまま', () => {
    render(<PatientBanner patient={patient} />)

    const region = screen.getByRole('region', { name: '開いている患者' })
    const terms = within(region).getAllByRole('term')
    expect(terms.map((t) => t.textContent)).toEqual(['患者ID', 'カナ', '氏名', '生年月日', '性別'])
    const values = ['0012340', 'シケン タロウ', '試験 太郎', '1980/01/01（満46歳）', '男']
    terms.forEach((term, i) => {
      const pair = term.parentElement!
      expect(pair.tagName, `${term.textContent} の組が dl の直下の div でない`).toBe('DIV')
      expect(pair.parentElement!.tagName).toBe('DL')
      expect([...pair.children].map((c) => [c.tagName, c.textContent])).toEqual([
        ['DT', term.textContent],
        ['DD', values[i]],
      ])
    })
  })
})
