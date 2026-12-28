// #1397（リスクA）の受入テスト：過去の記録（画面H）の処方などの行の見出しが、確定・訂正した日時でなく受診の日（受付の診療日）を示すこと。REQ-302。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者だけを使う。正はチケット #1397 の受入条件。
// 画面の設計（文言・置き場）はまだないので、文の全体は決めず、「見出しに受診の日がある・訂正した日がない」「訂正した日時は、確定か訂正の語と同じ段落にある」だけを見る。
// 推測した点：
// U1 応答の行は、受付の値の serviceDate・acceptedAt・department を今の項目に足した形（record-history.md 7.9、PR #1396）。clinicalAt・finalizedAt は今のサーバーが返すとおり、どちらも今の版の確定の日時とした。
//    実装が clinicalAt の中身を変えたら、ここの偽の応答も本物に合わせる（下の at の1か所）。
// U2 検査の指示・栄養指導の依頼の行にも、同じ3つの項目を足すと置いた。受診の日は今ある orderedOn にも同じ値で入れてある。
import { cleanup, configure, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { HistoryScreen } from './HistoryScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } })
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46, versions: [], identityLinks: [] } as unknown as PatientDetail

// 受診は 11/14、訂正した確定は 12/10（日本時間 00:30。UTC では前の日になる時刻にして、日付の直し方の誤りも見る）
const visit = { encounterId: 'enc-1', serviceDate: '2026-11-14', acceptedAt: '2026-11-14T00:12:00Z', department: { id: 'dep-1', code: '01', name: '内科' } }
const visitDay = '2026/11/14'
const correctedAt = '2026-12-09T15:30:00Z'
const correctedDay = '2026/12/10'
const correctedTime = '2026/12/10 00:30'
const at = (finalizedAt: string) => ({ clinicalAt: finalizedAt, finalizedAt }) // U1

const base = { patientId: 'p-1', versionId: 'v-2', versionNumber: 2, profession: 'physician', status: 'finalized', author: doctor, finalizedBy: doctor }
const rx = (over: Record<string, unknown> = {}) => ({
  ...base, ...visit, ...at(correctedAt), prescriptionId: 'rx-1', recordType: 'prescription', correctionReason: '架空の理由', correctionInProgress: null, cancellation: null, dispensing: 'outside',
  lines: [{
    lineNo: 1, drugReleaseId: 'rel-1', drugCode: 'ZX0001', drugName: '架空薬A錠', drugSource: null, drugVersion: null,
    dose: { mode: 'uniform', amount: '1.5', unit: 'tablet', per: 'once', substance: 'product' }, unitLabel: '錠', usageReleaseId: 'rel-2', usageCode: 'tid', usageName: '1日3回毎食後', duration: { kind: 'days', value: '14' }, note: '',
  }],
  ...over,
})
const lab = {
  ...base, ...visit, ...at(correctedAt), versionId: 'lo-v1', versionNumber: 1, labOrderId: 'lo-1', recordType: 'lab-order', orderedOn: '2026-11-14', timing: 'next_visit', scheduledOn: null, destination: 'outside',
  items: [{ itemNo: 1, code: 'ZL0001', name: 'HbA1c', specimen: 'blood' }], cancellation: null,
}
const request = {
  ...base, ...visit, ...at(correctedAt), versionId: 'nr-v1', versionNumber: 1, nutritionRequestId: 'nr-1', recordType: 'nutrition-request', orderedOn: '2026-11-14', purpose: '架空の目的', requestedGuidance: '', cautions: '', cancellation: null,
}
const soap = (recordId: string, text: string, clinicalAt: string) => ({
  patientId: 'p-1', recordId, versionId: `v-${recordId}`, versionNumber: 1, encounterId: `enc-${recordId}`, recordType: 'physician_soap', profession: 'physician', status: 'finalized', author: doctor,
  clinicalAt, finalizedAt: clinicalAt, finalizedBy: doctor, subjective: text, objective: '', assessment: '', plan: '',
})

async function open(otherItems: unknown[], records: unknown[] = []) {
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) =>
    String(input).startsWith('/api/record-history/p-1') ? json({ patientId: 'p-1', truncated: false, otherDrafts: [], omittedItemTypes: [], records, otherItems }) : new Response('', { status: 404 })))
  render(<HistoryScreen patient={patient} accessReason={null} />)
  const list = await screen.findByRole('list', { name: /新しい順/ })
  return Array.from(list.querySelectorAll('article'))
}
const headingOf = (article: Element) => within(article as HTMLElement).getByRole('heading', { level: 3 }).textContent

/** 日時を、その日時が出ている要素のうち、いちばん内側の段落・見出し・項目の文で読む。確定か訂正の語と一緒に出ていること。 */
function expectCorrectionTimeIsLabelled(article: Element) {
  const blocks = Array.from(article.querySelectorAll('p, h3, li, dd, td')).filter((e) => e.textContent.includes(correctedTime))
  expect(blocks.length).toBeGreaterThan(0)
  for (const b of blocks) expect(b.textContent).toMatch(/確定|訂正/)
}

describe('#1397 過去の記録の行は、どの受診のものかを受診の日で示す（REQ-302）', () => {
  it('後の日に訂正した処方：見出しは受診の日で、訂正した日を見出しに出さない。訂正した日時・職員・「訂正あり（第2版）」は別に出る', async () => {
    const [article] = await open([rx()])
    expect(headingOf(article)).toContain(visitDay)
    expect(headingOf(article)).not.toContain(correctedDay)
    expectCorrectionTimeIsLabelled(article)
    expect(article.textContent).toContain('訂正あり（第2版）')
    expect(article.textContent).toContain('架空 一郎')
    expect(article.textContent).toContain('架空薬A錠 1回量 1.5錠 1日3回毎食後 14日分') // 中身は変えない
  })

  it('並び：11/14 の受診の処方を 12/10 に訂正しても、12/01 の受診の記録より上に来ない（11/14 より前の記録よりは上）', async () => {
    const articles = await open([rx()], [soap('r-2', '12月1日の訴え', '2026-12-01T01:00:00Z'), soap('r-1', '11月6日の訴え', '2026-11-06T01:00:00Z')])
    expect(articles.map((a) => a.getAttribute('data-record-id') ?? a.getAttribute('data-prescription-id'))).toEqual(['r-2', 'rx-1', 'r-1'])
  })

  it('訂正した後に取消した処方（「取消を表示」のとき）：見出しは受診の日で、「取消」と出る', async () => {
    const [article] = await open([rx({ status: 'cancelled', cancellation: { cancelledAt: '2026-12-11T01:00:00Z', cancelledBy: doctor, cause: 'mixup', reason: '架空の理由' } })])
    expect(headingOf(article)).toContain(visitDay)
    expect(headingOf(article)).not.toContain(correctedDay)
    expect(headingOf(article)).toContain('取消')
    expect(article.textContent).toContain('取消した処方です。有効な処方ではありません')
  })

  it.each([['検査の指示', lab], ['栄養指導の依頼', request]])('後の日に確定した%s：「診療の日時」として確定した日を出さず、受診の日を見出しに出す。確定した日時は「確定」と一緒に出る', async (name, row) => {
    const [article] = await open([row])
    const heading = headingOf(article)
    expect(heading).toContain(name)
    expect(heading).toContain(visitDay)
    expect(heading).not.toMatch(new RegExp(`診療の日時?\\s*${correctedDay}`))
    expectCorrectionTimeIsLabelled(article)
  })
})
