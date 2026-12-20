// 面D1 の取消の後・結果が分からない取消の窓を閉じた後のフォーカスと、完了の知らせの形（実装の試験。PR #934 の画面 M1・M2、動作確認 M2）。
// 画面の設計：docs/specs/diseases-ui.md 14.2・14.4・14.13（UI-7-6：body に落とさない）。受入テストは diseases.cancel.test.tsx（中身は変えない）。
// 架空の患者・架空の病名だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { DiseasePanel } from './DiseasePanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 't', status }, status)

const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46, hasSameKana: false } as unknown as PatientDetail

function row(diseaseId: string, name: string) {
  return {
    diseaseId,
    versionId: `v-${diseaseId}`,
    versionNumber: 1,
    changeKind: 'added',
    correctionReason: null,
    name: { coded: true, code: 'ZD9003', claimCode: '9000003', name, releaseId: 'rel-cur', source: 'ZERO架空マスタ', version: '2026.12.2' },
    modifiers: [],
    displayName: name,
    startedOn: '2026-12-10',
    suspected: false,
    primary: false,
    outcome: 'none',
    outcomeOn: null,
    finalizedBy: doctor,
    finalizedAt: '2026-12-10T01:12:00Z',
    encounterId: 'e-1',
    availability: 'ok',
    changedInThisEncounter: false,
    lastCorrectedVersionNumber: null,
  }
}

const preview = {
  encounterId: 'e-1',
  patientId: 'p-1',
  encounter: { serviceDate: '2026-12-18', acceptedAt: '2026-12-18T00:55:00Z', status: 'in_examination' },
  disease: { diseaseId: 'dz-1', versionId: 'v-cur', versionNumber: 1, displayName: '脂質異常症', coded: true, startedOn: '2026-12-10', suspected: false, primary: false, outcome: 'none', outcomeOn: null },
  createdEncounter: { encounterId: 'e-1', serviceDate: '2026-12-18', createdInThisEncounter: true },
  versions: [{ versionNumber: 1, changeKind: 'added', encounterId: 'e-1', serviceDate: '2026-12-18', finalizedAt: '2026-12-18T01:12:00Z' }],
  addableEncounters: [{ encounterId: 'e-1', serviceDate: '2026-12-18', status: 'in_examination' }],
  sentEncounters: [],
}

function serve(cancelReplies: (() => Response | 'network')[]) {
  let cancels = 0
  let done = false
  const rows = [row('dz-1', '脂質異常症'), row('dz-2', '本態性高血圧症')]
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      if (/^\/api\/encounters\/e-1\/diseases(\?|$)/.test(url)) return json({ encounterId: 'e-1', patientId: 'p-1', current: done ? rows.slice(1) : rows, cancelled: [] })
      if (url.startsWith('/api/diseases/dz-1/cancellation-preview')) return json(preview)
      if (url === '/api/diseases/dz-1/cancel' && method === 'POST') {
        const r = cancelReplies[Math.min(cancels, cancelReplies.length - 1)]()
        cancels += 1
        if (r === 'network') throw new TypeError('network')
        if (r.ok) done = true
        return r
      }
      return json({ type: 'about:blank', status: 404 }, 404)
    }),
  )
}

function show() {
  render(
    <DiseasePanel
      encounterId="e-1"
      patient={patient}
      encounterStatus="in_examination"
      serviceDate="2026-12-18"
      encounterLine="本日 09:55 受付　糖尿病内科　担当 架空 一郎　再診"
      accessReason={null}
      onSummary={() => undefined}
      onDirtyChange={() => undefined}
    />,
  )
}

async function openAndSend() {
  const cell = await screen.findByText('脂質異常症', { selector: 'td *, td' })
  const b = within(cell.closest('tr') as HTMLElement).getByRole('button', { name: '取消にする' })
  await waitFor(() => expect(b.hasAttribute('disabled')).toBe(false))
  fireEvent.click(b)
  const d = await screen.findByRole('dialog')
  fireEvent.click(await within(d).findByRole('radio', { name: /取り違え/ }))
  fireEvent.change(within(d).getByLabelText(/理由（1〜500文字/), { target: { value: '架空の理由：同じ読みの別の患者に付けた' } })
  fireEvent.click(within(d).getByRole('button', { name: '取消にする' }))
  return d
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-12-18T01:30:00Z'))
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('14.2・14.13 UI-7-6：結果が分からない取消の窓を閉じた後のフォーカス', () => {
  it('14.13_UI-7-6_結果が分からない（503）まま Esc で閉じると、フォーカスは面D1 に残した［取消にできたか確かめる］（body でない）', async () => {
    serve([() => problem(503, 'commit-outcome-unknown'), () => json({ diseaseId: 'dz-1', cancelledAt: '2026-12-18T01:34:00Z', cause: 'mixup', encounterId: 'e-1', sentEncounterCount: 0 })])
    show()
    const d = await openAndSend()
    await within(d).findByRole('button', { name: '取消にできたか確かめる' })
    fireEvent.keyDown(d, { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const retry = screen.getByRole('button', { name: '取消にできたか確かめる' })
    await waitFor(() => expect(document.activeElement).toBe(retry))
    expect(document.activeElement).not.toBe(document.body)
  })

  it('14.13_UI-7-6_通信の失敗のまま［やめる］で閉じても、フォーカスは［取消にできたか確かめる］。押すと完了の知らせにフォーカスが移る', async () => {
    serve([() => 'network', () => json({ diseaseId: 'dz-1', cancelledAt: '2026-12-18T01:34:00Z', cause: 'mixup', encounterId: 'e-1', sentEncounterCount: 0 })])
    show()
    const d = await openAndSend()
    await within(d).findByRole('button', { name: '取消にできたか確かめる' })
    fireEvent.click(within(d).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const retry = screen.getByRole('button', { name: '取消にできたか確かめる' })
    await waitFor(() => expect(document.activeElement).toBe(retry))
    fireEvent.click(retry)
    const done = await screen.findByText(/さんの病名「脂質異常症」を取消にしました/)
    await waitFor(() => expect(document.activeElement).toBe(done))
  })
})

describe('14.4 UI-6-9：取消の後の完了の知らせは共通部品の Notice（完了）', () => {
  it('14.4_完了の知らせは「完了」の見出しつきの Notice（role=status）で、フォーカスは知らせの文', async () => {
    serve([() => json({ diseaseId: 'dz-1', cancelledAt: '2026-12-18T01:34:00Z', cause: 'other', encounterId: 'e-1', sentEncounterCount: 0 })])
    show()
    await openAndSend()
    const done = await screen.findByText(/さんの病名「脂質異常症」を取消にしました（10:34）。/)
    await waitFor(() => expect(document.activeElement).toBe(done))
    const box = done.closest('[role="status"]')
    expect(box).not.toBeNull()
    expect(within(box as HTMLElement).getByText(/^完了/)).toBeTruthy()
  })
})
