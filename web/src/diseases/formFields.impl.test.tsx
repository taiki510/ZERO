// #821(2) の画面の試験（開発担当）：病名の入力の段の「転帰」「訂正の理由」が共通の部品の欄であること、理由を断られたときの誤りの文とフォーカス、
// 面の上に残した［取消にできたか確かめる］の形（PR #1587 の画面の確認 U1・R3）。大きさは web/e2e/lab-disease-fields.e2e.ts が本物のブラウザで測る。
// 架空の患者・架空の病名だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import fieldStyles from '../ui/TextField.module.css'
import { DiseasePanel } from './DiseasePanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const TODAY = '2026-12-18'
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 't', status, errors: {} }, status)
const context = { encounterId: 'e-1', patientId: 'p-1' }
const disease = {
  diseaseId: 'dz-1', versionId: 'v-1', versionNumber: 1, changeKind: 'added', correctionReason: null,
  name: { coded: true, code: 'Z-1', claimCode: '9000003', name: '架空病名ア', releaseId: 'rel-cur', source: 'ZERO架空マスタ', version: '2026.12.2' },
  modifiers: [], displayName: '架空病名ア', startedOn: '2026-12-10', suspected: false, primary: false, outcome: 'none', outcomeOn: null,
  finalizedBy: { staffId: 'd-1', displayName: '架空 一郎' }, finalizedAt: '2026-12-10T01:12:00Z', encounterId: 'e-1', availability: 'ok',
  changedInThisEncounter: false, lastCorrectedVersionNumber: null,
}

beforeEach(async () => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-12-18T01:30:00Z'))
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url.startsWith('/api/encounters/e-1/diseases')) return json({ ...context, current: [disease], cancelled: [] })
      if (url.startsWith('/api/diseases/dz-1/cancellation-preview'))
        return json({
          ...context,
          encounter: { serviceDate: TODAY, acceptedAt: '2026-12-18T00:55:00Z', status: 'in_examination' },
          disease: { diseaseId: 'dz-1', versionId: 'v-1', versionNumber: 1, displayName: '架空病名ア', coded: true, startedOn: '2026-12-10', suspected: false, primary: false, outcome: 'none', outcomeOn: null },
          createdEncounter: { encounterId: 'e-1', serviceDate: TODAY, createdInThisEncounter: true },
          versions: [{ versionNumber: 1, changeKind: 'added', encounterId: 'e-1', serviceDate: TODAY, finalizedAt: '2026-12-18T01:12:00Z' }],
          addableEncounters: [{ encounterId: 'e-1', serviceDate: TODAY, status: 'in_examination' }],
          sentEncounters: [],
        })
      if (init?.method === 'POST' && url === '/api/diseases/dz-1/versions') return problem(400, 'correction-reason-required')
      if (init?.method === 'POST' && url === '/api/diseases/dz-1/cancel') return problem(503, 'commit-outcome-unknown')
      return json({ type: 'about:blank', title: 'x', status: 404 }, 404)
    }),
  )
  const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail
  render(
    <DiseasePanel
      encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate={TODAY} encounterLine="本日 09:55 受付　内科" accessReason={null}
      onSummary={() => undefined} onDirtyChange={() => undefined}
    />,
  )
  await waitFor(() => expect(button(document.body, '取消にする').disabled).toBe(false))
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

const button = (scope: HTMLElement, name: string) => within(scope).getByRole<HTMLButtonElement>('button', { name })

describe('#821(2) 病名の入力の段の欄（visual-design.md 5.2節、diseases-ui.md 5.3）', () => {
  it('「転帰」と「訂正の理由」は共通の部品の欄で、理由の欄の条件は入れる前から読める', () => {
    fireEvent.click(button(document.body, '訂正する'))
    const reason = screen.getByRole('textbox', { name: '訂正の理由' })
    for (const field of [screen.getByRole('combobox', { name: '転帰' }), reason]) expect(field.classList.contains(fieldStyles.input!)).toBe(true)
    expect(reason).toHaveProperty('maxLength', 500)
    expect(document.getElementById(reason.getAttribute('aria-describedby')!)?.textContent).toMatch(/理由が要ります（何を、なぜ直したか）。500文字まで/)
  })

  it('訂正の理由をサーバーが断ったら、窓を閉じ、欄のすぐ下に誤りの文を出して、フォーカスを理由の欄に移す（UI-6-5・UI-7-6）。書いた理由は残る', async () => {
    fireEvent.click(button(document.body, '訂正する'))
    fireEvent.change(screen.getByRole('textbox', { name: /^開始日/ }), { target: { value: '2026/12/09' } })
    fireEvent.change(screen.getByRole('textbox', { name: '訂正の理由' }), { target: { value: '架空の理由' } })
    fireEvent.click(button(document.body, '内容を確かめて確定する'))
    fireEvent.click(button(await screen.findByRole('dialog'), '確定する'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const reason = screen.getByRole<HTMLTextAreaElement>('textbox', { name: '訂正の理由' })
    await waitFor(() => expect(document.activeElement).toBe(reason))
    expect(reason.value).toBe('架空の理由')
    expect(reason.getAttribute('aria-invalid')).toBe('true')
    expect(document.getElementById(reason.getAttribute('aria-describedby')!.split(' ')[0]!)?.textContent).toBe('訂正の理由を1〜500文字で書いてください')
  })
})

describe('#821(2) 結果が分からない取消を確かめるボタンの形（VD-2-1・VD-5-1）', () => {
  it('［取消にできたか確かめる］は、窓の中でも、窓を閉じて面の上に残したものでも、重い操作の形（塗らない）', async () => {
    fireEvent.click(button(document.body, '取消にする'))
    const d = await screen.findByRole('dialog')
    fireEvent.click(await within(d).findByRole('radio', { name: /その他/ }))
    fireEvent.change(within(d).getByLabelText(/理由（1〜500文字/), { target: { value: '架空の理由' } })
    fireEvent.click(button(d, '取消にする'))
    const inWindow = await within(d).findByRole('button', { name: '取消にできたか確かめる' })
    expect(inWindow.dataset.variant).toBe('heavy')
    fireEvent.click(button(d, 'やめる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(button(document.body, '取消にできたか確かめる').dataset.variant).toBe('heavy')
  })
})
