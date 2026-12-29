// 処方の面（面P1。#421、docs/specs/prescriptions-ui.md 3節の PU-1・PU-3、13.1節）を、偽のAPIで確かめる。APIの形は prescriptions.md 7節。
// 画面の守り：応答の先頭の encounterId・patientId が開いた受付と違えば「読み込めませんでした」にし、別の患者の処方を出さない（PU-3・HZ-007）。
// 遅れて届いたマスタ（薬の検索）の応答で、後から打った検索の候補を上書きしない。書き込みの本文には開いた受付の値だけを入れる（PU-1）。
// 臨床安全のレビュー（PR #443）の推奨8：マスタの読みを遅らせる試験と、応答の患者・受付が違うときの「読み込めませんでした」の試験（一覧・写す元の候補）。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { PrescriptionPanel } from './PrescriptionPanel'

configure({ asyncUtilTimeout: 5000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const patient = {
  patientId: 'p-1',
  patientNumber: '12340',
  name: '架空　太郎',
  nameKana: 'カクウ　タロウ',
  birthDate: '1980-01-01',
  sex: 'male',
  age: 46,
} as unknown as PatientDetail

const line = (drugName: string) => ({
  lineNo: 1,
  drugReleaseId: 'r-1',
  drugCode: 'ZX0001',
  drugName,
  drugSource: 'ZERO架空マスタ',
  drugVersion: '2026.12.1',
  dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' },
  unitLabel: '錠',
  usageReleaseId: 'u-1',
  usageCode: 'ZU0103',
  usageName: '1日3回 毎食後',
  duration: { kind: 'days', value: '28' },
  note: '',
})

const finalized = (drugName: string) => ({
  prescriptionId: 'rx-9',
  versionId: 'v-9',
  versionNumber: 1,
  finalizedAt: '2026-11-06T01:00:00Z',
  finalizedBy: doctor,
  author: doctor,
  dispensing: 'outside',
  copiedFrom: null,
  lines: [{ ...line(drugName), availability: 'ok' }],
  acknowledgedNoteLines: [],
})

/** 写す元の候補の行（確定した処方に、元の受診の受付の値が付く）。 */
const sourceRow = (drugName: string) => ({ ...finalized(drugName), encounterId: 'e-9', serviceDate: '2026-11-06', acceptedAt: '2026-11-06T00:40:00Z', department: { id: 'dep-1', code: '01', name: '内科' } })

const usages = { items: [{ releaseId: 'u-1', source: 'ZERO架空マスタ', version: '2026.12.1', code: 'ZU0103', name: '1日3回 毎食後', timings: ['morning', 'noon', 'evening'], timesPerDay: 3, durationKind: 'days' }] }

const drug = (code: string, name: string) => ({
  releaseId: 'r-1',
  source: 'ZERO架空マスタ',
  version: '2026.12.1',
  code,
  name,
  productUnit: 'tablet',
  strength: null,
  route: 'oral',
  units: [{ code: 'tablet', label: '錠', substance: 'product', decimals: 1 }],
})

type Handler = (url: string, method: string, body: Record<string, unknown> | null) => Response | Promise<Response> | undefined

function serve(handler: Handler) {
  const calls: { url: string; method: string; body: Record<string, unknown> | null }[] = []
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
    calls.push({ url, method, body })
    const r = await handler(url, method, body)
    if (r !== undefined) return r
    if (url === '/api/order-masters/usages') return json(usages)
    return json({ type: 'about:blank', status: 404 }, 404)
  })
  vi.stubGlobal('fetch', fetchMock)
  return calls
}

function show(status: 'in_examination' | 'accepted' = 'in_examination') {
  return render(
    <PrescriptionPanel
      encounterId="e-1"
      patient={patient}
      encounter={{ encounterId: 'e-1', patientId: 'p-1', status, serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: { staffId: 's-1', displayName: '架空 一郎' } } as never}
      allergyText="アレルギー：未確認"
      onRereadAllergy={() => undefined}
      onSummary={() => undefined}
      onDirtyChange={() => undefined}
      registerFlush={() => undefined}
    />,
  )
}

const emptyList = (encounterId = 'e-1', patientId = 'p-1', extra: Record<string, unknown> = {}) => json({ encounterId, patientId, finalized: [], myDrafts: [], otherDrafts: [], ...extra })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('PU-3・HZ-007：応答の患者・受付が開いた受付と違えば表示に使わない', () => {
  it('PU3_一覧の応答の patientId が別の患者なら「処方を読み込めませんでした」で、その処方の薬を出さない', async () => {
    serve((url) => (url === '/api/encounters/e-1/prescriptions' ? emptyList('e-1', 'p-2', { finalized: [finalized('別人の架空薬')] }) : undefined))
    show()
    expect(await screen.findByText(/処方を読み込めませんでした/)).toBeTruthy()
    expect(screen.queryByText(/別人の架空薬/)).toBeNull()
  })

  it('PU3_一覧の応答の encounterId が別の受付なら「処方を読み込めませんでした」', async () => {
    serve((url) => (url === '/api/encounters/e-1/prescriptions' ? emptyList('e-9', 'p-1', { finalized: [finalized('別の受付の架空薬')] }) : undefined))
    show()
    expect(await screen.findByText(/処方を読み込めませんでした/)).toBeTruthy()
    expect(screen.queryByText(/別の受付の架空薬/)).toBeNull()
  })

  it('PU3_写す元の候補の応答の patientId が別の患者なら「写す元を読み込めませんでした」で、候補を出さない', async () => {
    serve((url) => {
      if (url === '/api/encounters/e-1/prescriptions') return emptyList()
      if (url === '/api/encounters/e-1/prescription-sources') return json({ encounterId: 'e-1', patientId: 'p-2', items: [sourceRow('別人の架空薬')] })
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '前回の処方を写す' }))
    expect(await screen.findByText(/写す元を読み込めませんでした/)).toBeTruthy()
    expect(screen.queryByText(/別人の架空薬/)).toBeNull()
    expect(screen.queryByRole('button', { name: 'この処方を写す' })).toBeNull()
  })

  it('PU4_写す元の候補の見出しに開いている患者を書き、受付からだけ読む（患者IDを問い合わせに入れない）', async () => {
    const calls = serve((url) => {
      if (url === '/api/encounters/e-1/prescriptions') return emptyList()
      if (url === '/api/encounters/e-1/prescription-sources') return json({ encounterId: 'e-1', patientId: 'p-1', items: [sourceRow('架空薬A錠 250')] })
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '前回の処方を写す' }))
    expect(await screen.findByText(/患者ID .*さんの処方/)).toBeTruthy()
    expect(screen.getByText(/架空薬A錠 250/)).toBeTruthy()
    expect(calls.filter((c) => c.url.includes('prescription-sources')).every((c) => !c.url.includes('patientId'))).toBe(true)
  })
})

describe('PU-3：遅れて届いたマスタの応答', () => {
  it('PU3_薬の検索の古い応答が後から届いても、後から打った検索の候補を上書きしない', async () => {
    let releaseOld: (() => void) | null = null
    serve((url, method) => {
      if (url === '/api/encounters/e-1/prescriptions' && method === 'GET')
        return emptyList('e-1', 'p-1', {
          myDrafts: [{ prescriptionId: 'rx-1', versionNumber: 1, revision: 1, lastDraftedAt: '2026-12-04T01:00:00Z', copiedFrom: null, dispensing: 'outside', complete: false, lines: [], review: [] }],
        })
      if (url.startsWith('/api/order-masters/drugs?q=%E6%9E%B6%E7%A9%BA%E5%8F%A4')) {
        // 「架空古」の検索：試験が放すまで止める
        return new Promise<Response>((resolve) => {
          releaseOld = () => resolve(json({ items: [drug('ZX0901', '架空古い薬')] }))
        })
      }
      if (url.startsWith('/api/order-masters/drugs?q=')) return json({ items: [drug('ZX0002', '架空新しい薬')] })
      return undefined
    })
    show()
    const box = await screen.findByRole('combobox', { name: '薬' })
    fireEvent.change(box, { target: { value: '架空古' } })
    // 古い検索の要求が出るまで待つ（出る前に打ち直すと、遅れて届く応答がなく、何も確かめずに通る。#714）
    await waitFor(() => expect(releaseOld).not.toBeNull())
    fireEvent.change(box, { target: { value: '架空新' } })
    expect(await screen.findByRole('option', { name: /架空新しい薬/ })).toBeTruthy()
    await act(async () => {
      releaseOld?.()
      await new Promise((r) => setTimeout(r, 50))
    })
    expect(screen.queryByRole('option', { name: /架空古い薬/ })).toBeNull()
    expect(screen.getByRole('option', { name: /架空新しい薬/ })).toBeTruthy()
  })
})

describe('PU-1：書き込みの本文には開いた受付の値だけ', () => {
  it('PU1_新しい処方の作成の本文の patientId は開いた受付の患者、URL は開いた受付', async () => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/prescriptions' && method === 'GET') return emptyList()
      if (url === '/api/encounters/e-1/prescriptions' && method === 'POST') return json({ prescriptionId: 'rx-1', revision: 1 }, 201)
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '新しい処方を書く' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST')).toBe(true))
    const post = calls.find((c) => c.method === 'POST')
    expect(post?.url).toBe('/api/encounters/e-1/prescriptions')
    expect(post?.body?.patientId).toBe('p-1')
  })

  it('PU1_受付済みの受付では、新しい処方を書く操作を押せない（写す元の候補は見られる）', async () => {
    serve((url) => (url === '/api/encounters/e-1/prescriptions' ? emptyList() : undefined))
    show('accepted')
    expect((await screen.findByRole('button', { name: '新しい処方を書く' })).hasAttribute('disabled')).toBe(true)
    expect(screen.getByRole('button', { name: '前回の処方を写す' }).hasAttribute('disabled')).toBe(false)
  })
})

describe('#545 14.8・PR #924 の臨床安全の S1：記録を確定した後の受付の案内は、［状態を戻す］が押せる形で出ているときだけ［状態を戻す］へ向ける', () => {
  const showFinished = (status: 'examination_finished' | 'awaiting_billing', revertable: boolean) =>
    render(
      <PrescriptionPanel
        encounterId="e-1"
        patient={patient}
        encounter={{ encounterId: 'e-1', patientId: 'p-1', status, serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: { staffId: 's-1', displayName: '架空 一郎' } } as never}
        allergyText="アレルギー：未確認"
        onRereadAllergy={() => undefined}
        onSummary={() => undefined}
        onDirtyChange={() => undefined}
        registerFlush={() => undefined}
        revertable={revertable}
      />,
    )
  const toRevert = '足すときは、見出しの［状態を戻す］で受付を「診察中」に戻してください。'
  const correctionWay = 'この受付は状態を戻せないため、直すときは、記録・処方の訂正と、会計連携の訂正の送信で行います。'

  it('今日の「診察終了」で戻せる受付（revertable）：［状態を戻す］で「診察中」に戻すよう案内する', async () => {
    serve((url) => (url === '/api/encounters/e-1/prescriptions' ? emptyList() : undefined))
    showFinished('examination_finished', true)
    expect(await screen.findByText(/記録を確定した後の受付には処方を足せません/)).toBeTruthy()
    expect(document.body.textContent).toContain(toRevert)
    expect(document.body.textContent).not.toContain(correctionWay)
  })

  it('「診察終了」でも戻せない受付（会計連携の止め・前の日・要る操作がない）：［状態を戻す］へ案内せず、訂正の道を示す', async () => {
    serve((url) => (url === '/api/encounters/e-1/prescriptions' ? emptyList() : undefined))
    showFinished('examination_finished', false)
    expect(await screen.findByText(/記録を確定した後の受付には処方を足せません/)).toBeTruthy()
    expect(document.body.textContent).toContain(correctionWay)
    expect(document.body.textContent).not.toContain('［状態を戻す］')
  })

  it('「会計待ち」の受付：［状態を戻す］へ案内せず、訂正の道を示す', async () => {
    serve((url) => (url === '/api/encounters/e-1/prescriptions' ? emptyList() : undefined))
    showFinished('awaiting_billing', false)
    expect(await screen.findByText(/記録を確定した後の受付には処方を足せません/)).toBeTruthy()
    expect(document.body.textContent).toContain(correctionWay)
    expect(document.body.textContent).not.toContain('［状態を戻す］')
  })
})
