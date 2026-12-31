// #821(2) の画面の試験（開発担当）：同じ名前の病名が並ぶ表（治ゆした後の再発、二重に付けた病名）で、行を取り違えない（HZ-125・HZ-152）。
// 病名の表は列を「病名」「開始日」にまとめたので、見分けの手がかり（開始日・確定の日時）が行と読み上げの名前に残っていることと、
// 押した行の病名だけが変わることを確かめる。名前の違う病名が並ぶ場面は diseasePanelLayout.acceptance.test.tsx。架空の患者・架空の病名だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { DiseasePanel } from './DiseasePanel'

configure({ asyncUtilTimeout: 5000 })

type Json = Record<string, unknown>
const NAME = '架空の同じ名前の病名'
const TODAY = '2026-12-18'
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const make = (id: string, startedOn: string, finalizedAt: string, outcomeOn: string | null = null) => ({
  diseaseId: id, versionId: `${id}-v1`, versionNumber: 1, changeKind: 'added', correctionReason: null,
  name: { coded: true, code: 'Z-1', claimCode: '9000003', name: NAME, releaseId: 'rel-cur', source: 'ZERO架空マスタ', version: '2026.12.2' },
  modifiers: [], displayName: NAME, startedOn, suspected: false, primary: false, outcome: outcomeOn === null ? 'none' : 'cured', outcomeOn,
  finalizedBy: doctor, finalizedAt, encounterId: 'e-0', availability: 'ok', changedInThisEncounter: false, lastCorrectedVersionNumber: null,
})
/** 継続中3件（うち2件は開始日も同じで、確定の日時だけが違う）と、転帰済み1件。どれも同じ名前。 */
const rows = [
  make('dz-1', '2026-04-01', '2026-04-01T01:12:00Z'),
  make('dz-2', '2026-11-06', '2026-11-06T01:12:00Z'),
  make('dz-3', '2026-11-06', '2026-11-20T02:34:00Z'),
  make('dz-4', '2024-05-10', '2024-05-10T01:12:00Z', '2025-01-15'),
]
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

let writes: { url: string; body: Json }[] = []
beforeEach(async () => {
  writes = []
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-12-18T01:30:00Z'))
  const context = { encounterId: 'e-1', patientId: 'p-1' }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const [, id, action] = /^\/api\/diseases\/([^/]+)\/(versions|cancellation-preview|cancel)(?:\?|$)/.exec(url) ?? []
      const d = rows.find((x) => x.diseaseId === id)
      if (init?.method === 'POST') {
        writes.push({ url, body: JSON.parse(String(init.body)) as Json })
        return action === 'cancel' ? json({ diseaseId: id, cancelledAt: '2026-12-18T01:30:00Z', cause: 'other', encounterId: 'e-1', sentEncounterCount: 0 }) : json({ diseaseId: id, versionId: `${id}-v2`, versionNumber: 2, finalizedAt: '2026-12-18T01:30:00Z' })
      }
      if (url.startsWith('/api/encounters/e-1/diseases')) return json({ ...context, current: rows, cancelled: [] })
      if (d === undefined) return json({ type: 'urn:zero:problem:not-found', title: 'x', status: 404 }, 404)
      if (action === 'versions') return json({ ...context, diseaseId: d.diseaseId, versions: [d], cancellation: null })
      return json({
        ...context,
        encounter: { serviceDate: TODAY, acceptedAt: '2026-12-18T00:55:00Z', status: 'in_examination' },
        disease: { diseaseId: d.diseaseId, versionId: d.versionId, versionNumber: 1, displayName: NAME, coded: true, startedOn: d.startedOn, suspected: false, primary: false, outcome: d.outcome, outcomeOn: d.outcomeOn },
        createdEncounter: { encounterId: 'e-1', serviceDate: TODAY, createdInThisEncounter: true },
        versions: [{ versionNumber: 1, changeKind: 'added', encounterId: 'e-1', serviceDate: TODAY, finalizedAt: d.finalizedAt }],
        addableEncounters: [{ encounterId: 'e-1', serviceDate: TODAY, status: 'in_examination' }],
        sentEncounters: [],
      })
    }),
  )
  const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail
  render(
    <DiseasePanel
      encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate={TODAY} encounterLine="本日 09:55 受付　内科" accessReason={null}
      onSummary={() => undefined} onDirtyChange={() => undefined}
    />,
  )
  await settle()
  await press(screen.getByRole('button', { name: '表示する' }))
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

const settle = async () => {
  for (let i = 0; i < 8; i++) await act(async () => void (await new Promise((r) => setTimeout(r, 0))))
}
const press = async (el: HTMLElement) => {
  fireEvent.click(el)
  await settle()
}
const row = (id: string) => document.querySelector<HTMLElement>(`table tbody tr[data-row-key="${id}"]`)!
const button = (scope: HTMLElement, name: string) => within(scope).getByRole('button', { name })

describe('#821(2)・HZ-125・HZ-152 同じ名前の病名が並ぶ表', () => {
  it('どの行にも、その病名の開始日と確定の日時が出る。転帰済みの行には転帰日も出る', () => {
    const seen = [
      ['dz-1', '2026/04/01', /確定 架空 一郎 2026\/04\/01 10:12/],
      ['dz-2', '2026/11/06', /確定 架空 一郎 2026\/11\/06 10:12/],
      ['dz-3', '2026/11/06', /確定 架空 一郎 2026\/11\/20 11:34/],
      ['dz-4', '2024/05/10', /治ゆ 2025\/01\/15/],
    ] as const
    for (const [id, startedOn, own] of seen) {
      expect(within(row(id)).getByRole('cell', { name: startedOn }), id).toBeTruthy()
      expect(row(id).textContent, id).toMatch(own)
    }
  })

  it('読み上げの名前だけでも、4つの行を見分けられる。開始日も同じ2つは、確定の日時が違う', () => {
    const labels = rows.map((r) => row(r.diseaseId).getAttribute('aria-label') ?? '')
    for (const l of labels) expect(l).toContain(NAME)
    expect(new Set(labels).size, labels.join(' ／ ')).toBe(rows.length)
    expect(labels[0]).toContain('開始日 2026/04/01')
    expect(labels[1]).toContain('開始日 2026/11/06')
    expect(labels[1]).toContain('確定 2026/11/06 10:12')
    expect(labels[2]).toContain('確定 2026/11/20 11:34')
    expect(labels[3]).toContain('治ゆ 2025/01/15')
  })

  it.each(['dz-1', 'dz-2', 'dz-3', 'dz-4'])('%s の行の［取消にする］：窓にその行の開始日が出て、その病名だけを取消す', async (id) => {
    const d = rows.find((r) => r.diseaseId === id)!
    await press(button(row(id), '取消にする'))
    const w = screen.getByRole('dialog')
    expect(w.textContent).toContain(d.startedOn.replaceAll('-', '/'))
    fireEvent.click(within(w).getByRole('radio', { name: /その他/ }))
    fireEvent.change(within(w).getByLabelText(/理由（1〜500文字/), { target: { value: '架空の理由' } })
    for (const c of within(w).queryAllByRole<HTMLInputElement>('checkbox')) if (!c.checked) fireEvent.click(c)
    await press(button(w, '取消にする'))
    expect(writes.map((x) => [x.url, x.body.versionId])).toEqual([[`/api/diseases/${id}/cancel`, `${id}-v1`]])
  })

  it.each(['dz-1', 'dz-2', 'dz-3'])('%s の行の［主病・疑いを変える］：確かめの窓にその行の開始日が出て、その病名だけに版を足す', async (id) => {
    const d = rows.find((r) => r.diseaseId === id)!
    await press(button(row(id), '主病・疑いを変える'))
    fireEvent.click(screen.getByRole('checkbox', { name: /主病/ }))
    await press(screen.getByRole('button', { name: '内容を確かめて確定する' }))
    const w = screen.getByRole('dialog')
    expect(w.textContent).toContain(d.startedOn.replaceAll('-', '/'))
    await press(button(w, '確定する'))
    expect(writes.map((x) => [x.url, x.body.expectedVersionId])).toEqual([[`/api/diseases/${id}/versions`, `${id}-v1`]])
  })
})
