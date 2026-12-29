// #1397：過去の記録の処方・検査の指示・栄養指導の依頼の行の、見出し（受診の日）と確定の日時の文（画面の設計 1・5・6節）。実装者の試験。
// 並べる時刻 clinicalAt（受付の時刻）と確定の日時 finalizedAt を違う値にして、取り違えて出していないことを項目ごとに見る。
import { cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { HistoryScreen } from './HistoryScreen'

configure({ asyncUtilTimeout: 5000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46, versions: [], identityLinks: [] } as unknown as PatientDetail

type Row = Record<string, unknown>
/** 11/14 09:40 受付の受診。確定は 12/10 00:30（日本時間）。 */
const base: Row = {
  patientId: 'p-1', versionId: 'v-1', versionNumber: 1, encounterId: 'enc-1', profession: 'physician', status: 'finalized', author: doctor, finalizedBy: doctor, cancellation: null,
  serviceDate: '2026-11-14', acceptedAt: '2026-11-14T00:40:00Z', department: { id: 'dep-1', code: '02', name: '糖尿病内科' }, clinicalAt: '2026-11-14T00:40:00Z', finalizedAt: '2026-12-09T15:30:00Z',
}
const rx = (over: Row = {}): Row => ({
  ...base, prescriptionId: 'rx-1', recordType: 'prescription', dispensing: 'outside', correctionInProgress: null,
  lines: [{
    lineNo: 1, drugReleaseId: 'rel-1', drugCode: 'ZX0001', drugName: '架空薬A錠', drugSource: null, drugVersion: null, dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' },
    unitLabel: '錠', usageReleaseId: 'rel-2', usageCode: 'tid', usageName: '1日3回毎食後', duration: { kind: 'days', value: '14' }, note: '',
  }],
  ...over,
})
const lab = (over: Row = {}): Row => ({
  ...base, labOrderId: 'lo-1', recordType: 'lab-order', orderedOn: '2026-11-14', timing: 'next_visit', scheduledOn: null, destination: 'outside', items: [{ itemNo: 1, code: 'ZL0001', name: 'HbA1c', specimen: 'blood' }], ...over,
})
const request = (over: Row = {}): Row => ({ ...base, nutritionRequestId: 'nr-1', recordType: 'nutrition-request', orderedOn: '2026-11-14', purpose: '架空の目的', requestedGuidance: '', cautions: '', ...over })
const cancelled = { status: 'cancelled', cancellation: { cancelledAt: '2026-12-11T01:00:00Z', cancelledBy: doctor, cause: 'mixup', reason: '架空の理由' } }

function show(otherItems: Row[], records: Row[] = []) {
  vi.stubGlobal('fetch', vi.fn(async () =>
    new Response(JSON.stringify({ patientId: 'p-1', truncated: false, otherDrafts: [], omittedItemTypes: [], records, otherItems }), { status: 200, headers: { 'Content-Type': 'application/json' } })))
  render(<HistoryScreen patient={patient} accessReason={null} />)
}
async function open(row: Row): Promise<HTMLElement> {
  show([row])
  return (await screen.findByRole('list', { name: /新しい順/ })).querySelector('article')!
}
const headingOf = (a: HTMLElement) => within(a).getByRole('heading', { level: 3 }).textContent.replaceAll('　', ' ').trim()
const visit = '受診 2026/11/14（09:40 受付 糖尿病内科）'
const finalized = '架空 一郎 2026/12/10 00:30'

describe('#1397 過去の記録の見出しは受診の日、確定の日時は「確定」の後にだけ出す（REQ-302・HZ-113）', () => {
  it('訂正した処方（第2版）：見出しは受診の日で、2行目の確定の日時に「第2版。訂正の確定」と添える', async () => {
    const a = await open(rx({ versionNumber: 2 }))
    expect(headingOf(a)).toBe(`${visit} 処方 訂正あり（第2版）`)
    expect(a.textContent).toContain(`確定：${finalized}（第2版。訂正の確定）`)
  })

  it('後の日に初めて確定した処方（第1版）：確定の日時は後の日で、「訂正の確定」とは書かない', async () => {
    const a = await open(rx())
    expect(headingOf(a)).toBe(`${visit} 処方 確定`)
    expect(a.textContent).toContain(`確定：${finalized}`)
    expect(a.textContent).not.toContain('訂正')
  })

  it.each([['検査の指示', lab], ['栄養指導の依頼', request]] as const)('後の日に確定した%s：見出しは受診の日、かっこの中は確定の日時（受付の時刻ではない）', async (name, row) => {
    expect(headingOf(await open(row()))).toBe(`${visit} ${name} 確定（${finalized}）`)
  })

  it.each([['処方', rx], ['検査の指示', lab], ['栄養指導の依頼', request]] as const)('取消した%sも、見出しは受診の日', async (name, row) => {
    expect(headingOf(await open(row(cancelled)))).toMatch(new RegExp(`^${visit.replace(/[()（）]/g, '\\$&')} ${name} 取消`))
  })

  it('取消した依頼を開いた中の「確定」は、確定の日時（受付の時刻ではない）', async () => {
    const a = await open(request(cancelled))
    fireEvent.click(within(a).getByRole('button', { name: '取り消された内容を見る' }))
    expect(a.textContent).toContain('依頼した医師 架空 一郎　確定 2026/12/10 00:30')
  })

  it('同じ時刻（受付の時刻）の行は、記録 → 処方 → 検査の指示 → 栄養指導の依頼の順のまま出る', async () => {
    const soap = { ...base, recordId: 'r-1', recordType: 'physician_soap', subjective: '架空の訴え', objective: '', assessment: '', plan: '' }
    show([request(), lab(), rx()], [soap])
    const list = await screen.findByRole('list', { name: /新しい順/ })
    expect(Array.from(list.querySelectorAll('article')).map((a) => (['data-record-id', 'data-prescription-id', 'data-lab-order-id', 'data-nutrition-request-id'].map((n) => a.getAttribute(n)).find((v) => v !== null)))).toEqual(['r-1', 'rx-1', 'lo-1', 'nr-1'])
  })

  it.each(
    ([['処方', rx], ['検査の指示', lab], ['栄養指導の依頼', request]] as const).flatMap(([name, row]) =>
      (['serviceDate', 'acceptedAt', 'department', 'finalizedAt'] as const).map((key) => [name, key, row] as const)),
  )('%sの行に %s がない応答：ほかの日時で代わりにせず「過去の記録を読み込めませんでした」にする', async (_, key, row) => {
    show([row({ [key]: undefined })])
    await screen.findByText(/過去の記録を読み込めませんでした/)
    expect(screen.queryByRole('list', { name: /新しい順/ })).toBeNull()
  })
})
