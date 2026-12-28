// #752（リスクA）の受入テスト：過去の記録（画面H）の時系列に出る栄養指導の依頼の行（recordType = nutrition-request。docs/specs/lab-orders-and-nutrition-requests.md 7.7・14.10 の5）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者だけを使う。
// 推測した点：S7 行は otherItems に入る（検査の指示・検査結果の行と同じ）。畳んだ中身を開くボタンの名前は、NQ1 と同じ［取り消された内容を見る］。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { HistoryScreen } from '../records/HistoryScreen'
import { doctor, json, p1 } from './testkit'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const soap = {
  patientId: 'p-1', recordId: 'r-1', versionId: 'ver-r-1', versionNumber: 1, encounterId: 'enc-1', recordType: 'physician_soap', profession: 'physician', status: 'finalized', author: doctor,
  clinicalAt: '2026-12-12T01:30:00Z', finalizedAt: '2026-12-12T01:30:00Z', finalizedBy: doctor, subjective: '架空の訴え', objective: '', assessment: '', plan: '',
}
const request = (over: Record<string, unknown> = {}) => ({
  patientId: 'p-1', nutritionRequestId: 'r-1', versionId: 'v-1', versionNumber: 1, encounterId: 'enc-1', recordType: 'nutrition-request', profession: 'physician', status: 'finalized', author: doctor,
  serviceDate: '2026-12-12', acceptedAt: '2026-12-12T01:21:00Z', department: { id: 'dep-1', code: '01', name: '内科' },
  clinicalAt: '2026-12-12T01:21:00Z', finalizedAt: '2026-12-12T01:21:00Z', finalizedBy: doctor, orderedOn: '2026-12-12', purpose: '架空の目的', requestedGuidance: '', cautions: '架空の注意', cancellation: null, ...over,
})
function open(item: unknown) {
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
    const h = /^\/api\/record-history\/([^/?]+)/.exec(String(input))
    return h ? json({ patientId: h[1], truncated: false, otherDrafts: [], records: [soap], otherItems: [item] }) : new Response('', { status: 404 })
  }))
  render(<HistoryScreen patient={p1 as unknown as PatientDetail} accessReason={null} />)
}
const items = async () => within(await screen.findByRole('list', { name: /診療の日時の新しい順/ })).getAllByRole('listitem')

describe('REQ-412-2 時系列の依頼の行（7.7・14.10 の5）', () => {
  it('依頼の行が混ざっても応答を読めなくせず、記録と並べて、依頼した医師・目的・注意点を出す。書かれていない欄は「記載なし」', async () => {
    open(request())
    const row = (await items()).find((i) => i.textContent.includes('架空の目的'))!
    for (const t of ['栄養指導の依頼', '架空 一郎', '架空の注意', '記載なし']) expect(row.textContent).toContain(t)
    expect(screen.getByText(/架空の訴え/)).toBeTruthy()
    expect(screen.queryByText(/読み込めませんでした|形が違います/)).toBeNull()
  })

  it('HZ-516・HZ-535 取消した依頼は中身を畳み、取消の日時・医師・区分だけを出す。理由が応答に入ってしまっても出さない', async () => {
    open(request({ status: 'cancelled', cancellation: { cause: 'mixup', cancelledAt: '2026-12-12T01:41:00Z', cancelledBy: doctor, reason: '架空の理由の文' } }))
    const row = (await items()).find((i) => i.textContent.includes('栄養指導の依頼'))!
    for (const t of ['取消', '10:41', '取り違え']) expect(row.textContent).toContain(t)
    expect(row.textContent).not.toContain('架空の目的')
    expect(row.textContent).not.toContain('架空の注意')
    fireEvent.click(within(row).getByRole('button', { name: '取り消された内容を見る' }))
    await waitFor(() => expect(row.textContent).toContain('架空の目的'))
    expect(document.body.textContent).not.toContain('架空の理由の文')
  })

  it('HZ-007 依頼の行の患者が開いている患者と違えば、何も出さない', async () => {
    open(request({ patientId: 'p-2' }))
    expect(await screen.findByText(/開いている患者と違う記録が返ったため、表示しません/)).toBeTruthy()
    expect(document.body.textContent).not.toContain('架空の目的')
  })
})
