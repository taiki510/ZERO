// #821(2) の画面の試験（開発担当）：検査の下書きの「セット」と、取消の窓の「取消の理由」が共通の部品の欄であること（PR #1587 の画面の確認 U1）、
// 取消の窓で「取り違え」を選ぶと、出し直しの文が区分のすぐ下（理由の欄の前）に出て、区画がそこまで送られること（同じ PR の動作確認の推奨1）。
// 大きさと、低い画面で文の全部が見えることは web/e2e/lab-disease-fields.e2e.ts・lab-panel-rows.e2e.ts が本物のブラウザで測る。架空の患者・架空の検査だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import fieldStyles from '../ui/TextField.module.css'
import { reissueTexts } from './format'
import { LabOrderPanel } from './LabOrderPanel'

configure({ asyncUtilTimeout: 5000 })

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } })
const item = { itemNo: 1, releaseId: 'rel-1', code: 'ZL0001', name: '架空検査ア', source: 'ZERO架空マスタ', version: '2026.12.1', specimen: 'blood', availability: 'ok' }
const content = { timing: 'same_day', scheduledOn: null, destination: 'outside', items: [item] }
const scrolled = vi.fn()

beforeEach(async () => {
  Object.defineProperty(HTMLElement.prototype, 'scrollIntoView', { configurable: true, value(this: HTMLElement) { scrolled(this.textContent) } })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url === '/api/encounters/e-1/lab-orders')
        return json({
          encounterId: 'e-1', patientId: 'p-1', otherDrafts: [], due: [], cancelled: [],
          myDrafts: [{ labOrderId: 'lo-1', versionNumber: 1, revision: 1, lastDraftedAt: '2026-12-04T01:30:00Z', complete: true, ...content }],
          finalized: [{ labOrderId: 'lo-2', versionId: 'lo-2-v1', author: { staffId: 'd-1', displayName: '架空 一郎' }, authoredByMe: true, finalizedAt: '2026-12-04T01:40:00Z', progress: 'Ordered', ...content }],
        })
      if (url.includes('set')) return json({ sets: [{ setId: 'set-1', name: '架空セット', revision: 1, items: [item] }] })
      return json({ items: [] })
    }),
  )
  const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail
  render(
    <LabOrderPanel
      encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate="2026-12-04" encounterLine="本日 09:02 受付　内科"
      onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined}
    />,
  )
  await waitFor(() => expect(screen.getByRole('button', { name: '取消にする' })).toHaveProperty('disabled', false))
})
afterEach(() => {
  cleanup()
  Reflect.deleteProperty(HTMLElement.prototype, 'scrollIntoView')
  vi.unstubAllGlobals()
})

const openCancel = () => {
  fireEvent.click(screen.getByRole('button', { name: '取消にする' }))
  return screen.getByRole('dialog')
}
const before = (a: Element, b: Element) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0

describe('#821(2) 検査の面と取消の窓の欄（visual-design.md 5.2節）', () => {
  it('「セットから足す」と「取消の理由」は共通の部品の欄', async () => {
    const set = await screen.findByRole('combobox', { name: 'セットから足す' })
    expect(set.classList.contains(fieldStyles.input!)).toBe(true)
    const reason = within(openCancel()).getByRole('textbox', { name: /^取消の理由\*（500文字まで）/ })
    expect(reason.classList.contains(fieldStyles.input!)).toBe(true)
    expect(reason).toHaveProperty('maxLength', 500)
  })

  it('取り違えた相手の患者の氏名・患者IDを書かない注意は、理由の欄の名前の行（欄の上）にあり、欄を読み上げたときにも読まれる', () => {
    const d = openCancel()
    const reason = within(d).getByRole('textbox', { name: /取り違えた相手の患者の氏名・患者IDを書かないでください/ })
    expect(before(within(d).getByText(/患者IDを書かないでください/), reason)).toBe(true)
  })
})

describe('#821(2)・HZ-503 検査の取消の窓の「出し直しの文」（lab-orders-ui.md 6節）', () => {
  it('「取り違え」を選ぶと、文の全部が区分のすぐ下・理由の欄の前に出て、区画がそこまで送られる。「その他」に替えると消える', () => {
    const d = openCancel()
    expect(within(d).queryByText(reissueTexts[0]!)).toBeNull()
    scrolled.mockClear()
    fireEvent.click(within(d).getByRole('radio', { name: /^取り違え/ }))
    const reason = within(d).getByRole('textbox', { name: /^取消の理由/ })
    for (const text of reissueTexts) {
      const shown = within(d).getByText(text)
      expect([before(within(d).getByRole('radio', { name: /^その他/ }), shown), before(shown, reason)]).toEqual([true, true])
    }
    expect(scrolled.mock.calls).toEqual([[reissueTexts.join('')]])
    fireEvent.click(within(d).getByRole('radio', { name: /^その他/ }))
    expect(within(d).queryByText(reissueTexts[0]!)).toBeNull()
    expect(scrolled).toHaveBeenCalledTimes(1)
  })
})
