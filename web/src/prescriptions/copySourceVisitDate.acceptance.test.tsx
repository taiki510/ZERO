// #1397（リスクA。PM のコメントで足した受入条件）の受入テスト：［前回の処方を写す］の一覧の日付が、確定・訂正した日でなく受診の日であること。REQ-403・REQ-302。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者だけを使う。並び・件数の切り方はサーバーが決める（Issue1397CopySourceVisitDateAcceptanceTests）。
// 画面の設計（列の名前・訂正した日の置き場）はまだないので、文は決めず、受診の日が出る列が「確定」の列でないことと、訂正した日が受診の日と読める形で出ないことだけを見る。
// 推測した点：U3 候補の行に、受付の診療日 serviceDate（YYYY-MM-DD）が足される（record-history.md 7.9 の過去の記録の行と同じ名前）。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { PrescriptionPanel } from './PrescriptionPanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail

const source = (id: string, drugName: string, serviceDate: string, finalizedAt: string, versionNumber: number) => ({
  prescriptionId: `rx-${id}`, versionId: `v-${id}`, versionNumber, correctionReason: versionNumber > 1 ? '架空の理由' : null, correctionInProgress: null, encounterId: `enc-${id}`, serviceDate, acceptedAt: `${serviceDate}T00:40:00Z`, department: { id: 'dep-1', code: '01', name: '内科' },
  author: doctor, finalizedBy: doctor, finalizedAt, copiedFrom: null, dispensing: 'outside', acknowledgedNoteLines: [],
  lines: [{
    lineNo: 1, drugReleaseId: 'r-1', drugCode: 'ZX0001', drugName, drugSource: 'ZERO架空マスタ', drugVersion: '2026.12.1', dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' }, unitLabel: '錠',
    usageReleaseId: 'u-1', usageCode: 'ZU0103', usageName: '1日3回 毎食後', duration: { kind: 'days', value: '28' }, note: '', availability: 'ok',
  }],
})
// サーバーは受診の新しい順に返す：前回（11/14）、その前（10/16。12/15 の 00:30 に訂正した。UTC では前の日になる時刻）
const previous = source('prev', '架空前回薬', '2026-11-14', '2026-11-14T01:00:00Z', 1)
const older = source('old', '架空古い薬', '2026-10-16', '2026-12-14T15:30:00Z', 2)
const correctedDay = '2026/12/15'

async function openSources() {
  const posts: Record<string, unknown>[] = []
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    if (url === '/api/encounters/e-1/prescriptions' && init?.method === 'POST') {
      posts.push(JSON.parse(init.body as string) as Record<string, unknown>)
      return json({ prescriptionId: 'rx-new', revision: 1 }, 201)
    }
    if (url === '/api/encounters/e-1/prescriptions') return json({ encounterId: 'e-1', patientId: 'p-1', finalized: [], myDrafts: [], otherDrafts: [] })
    if (url === '/api/encounters/e-1/prescription-sources') return json({ encounterId: 'e-1', patientId: 'p-1', items: [previous, older] })
    if (url === '/api/order-masters/usages') return json({ items: [] })
    return json({ type: 'about:blank', status: 404 }, 404)
  }))
  render(
    <PrescriptionPanel
      encounterId="e-1"
      patient={patient}
      encounter={{ encounterId: 'e-1', patientId: 'p-1', status: 'in_examination', serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor } as never}
      allergyText="アレルギー：未確認"
      onRereadAllergy={() => undefined}
      onSummary={() => undefined}
      onDirtyChange={() => undefined}
      registerFlush={() => undefined}
    />,
  )
  fireEvent.click(await screen.findByRole('button', { name: '前回の処方を写す' }))
  const table = await screen.findByRole('table')
  const [head, ...rows] = within(table).getAllByRole('row')
  return { head: Array.from(head.children).map((c) => c.textContent), rows, posts }
}

describe('#1397 ［前回の処方を写す］の一覧の日付は受診の日（REQ-403・REQ-302）', () => {
  it('後の日に訂正した処方の行に、その受診の日が出る。受診の日の列は「確定」の列ではなく、訂正した日（今日）を受診の日として出さない', async () => {
    const { head, rows } = await openSources()
    expect(rows).toHaveLength(2)
    for (const [row, drug, day] of [[rows[0], '架空前回薬', '2026/11/14'], [rows[1], '架空古い薬', '2026/10/16']] as const) {
      expect(row.textContent).toContain(drug) // 並びはサーバーの順のまま
      const cells = Array.from(row.children).map((c) => c.textContent)
      const visitColumn = cells.findIndex((c) => c.includes(day))
      expect(visitColumn).toBeGreaterThanOrEqual(0)
      expect(head[visitColumn]).not.toContain('確定')
      expect(cells[visitColumn].replace(/（.*）/, '')).not.toContain(correctedDay)
    }
    // 訂正した日を別に出すなら、列の名前かその場所の文で、確定・訂正の日と分かること
    Array.from(rows[1].children).forEach((c, i) => {
      if (c.textContent.includes(correctedDay)) expect(`${head[i]}${c.textContent}`).toMatch(/確定|訂正/)
    })
  })

  it('1行目の［この処方を写す］は、前回の受診の処方の版を写す（後から訂正した古い処方ではない）', async () => {
    const { rows, posts } = await openSources()
    fireEvent.click(within(rows[0]).getByRole('button', { name: 'この処方を写す' }))
    await waitFor(() => expect(posts).toHaveLength(1))
    expect(posts[0].copyFromVersionId).toBe('v-prev')
    expect(posts[0].patientId).toBe('p-1')
  })
})
