// 投与総量（#911、M3-12b。docs/specs/prescription-slips.md 3.4・7.6・17.11）の画面の側を、偽のAPIで確かめる。架空の患者・架空の薬だけを使う。
// 画面は投与総量を入れて送り、サーバーの review をそのまま並べるだけ（1日量×日数との比べ・計算はしない）。確定できるかの判断はサーバー。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { PrescriptionPanel } from './PrescriptionPanel'

configure({ asyncUtilTimeout: 3000 })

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

const usages = { items: [{ releaseId: 'u-4', source: 'ZERO架空マスタ', version: '2026.12.4', code: 'ZU0103', name: '1日3回 毎食後', timings: ['morning', 'noon', 'evening'], timesPerDay: 3, durationKind: 'days' }] }

const insulinDrug = {
  releaseId: 'r-4',
  source: 'ZERO架空マスタ',
  version: '2026.12.4',
  code: 'ZX0101',
  name: '架空インスリン注U',
  productUnit: 'unit',
  strength: null,
  route: 'injection',
  units: [{ code: 'unit', label: '単位', substance: 'product', decimals: 0 }],
  totalRequired: true,
  totalUnits: [{ code: 'kit', label: 'キット', decimals: 0 }],
}

const oralDrug = {
  releaseId: 'r-4',
  source: 'ZERO架空マスタ',
  version: '2026.12.4',
  code: 'ZX0001',
  name: '架空薬A錠 250',
  productUnit: 'tablet',
  strength: null,
  route: 'oral',
  units: [{ code: 'tablet', label: '錠', substance: 'product', decimals: 1 }],
  totalRequired: false,
  totalUnits: [],
}

const insulinLine = (total: { amount: string; unit: string; unitLabel: string } | null) => ({
  lineNo: 1,
  drugReleaseId: 'r-4',
  drugCode: 'ZX0101',
  drugName: '架空インスリン注U',
  drugSource: 'ZERO架空マスタ',
  drugVersion: '2026.12.4',
  dose: { mode: 'per_timing', unit: 'unit', substance: 'product', doses: [{ timing: 'morning', amount: '6' }, { timing: 'noon', amount: '4' }, { timing: 'evening', amount: '8' }] },
  unitLabel: '単位',
  usageReleaseId: 'u-4',
  usageCode: 'ZU0103',
  usageName: '1日3回 毎食後',
  duration: { kind: 'days', value: '28' },
  note: '',
  availability: 'ok',
  total,
  totalRequired: true,
  totalUnits: [{ code: 'kit', label: 'キット', decimals: 0 }],
})

const oralLine = {
  lineNo: 2,
  drugReleaseId: 'r-4',
  drugCode: 'ZX0001',
  drugName: '架空薬A錠 250',
  drugSource: 'ZERO架空マスタ',
  drugVersion: '2026.12.4',
  dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' },
  unitLabel: '錠',
  usageReleaseId: 'u-4',
  usageCode: 'ZU0103',
  usageName: '1日3回 毎食後',
  duration: { kind: 'days', value: '28' },
  note: '',
  availability: 'ok',
  total: null,
  totalRequired: false,
  totalUnits: [],
}

const timed = { timed: [{ timing: 'morning', amount: '6' }, { timing: 'noon', amount: '4' }, { timing: 'evening', amount: '8' }], unitLabel: '単位', substance: 'product', entered: true }
const reviewOf = (lineNo: number, extra: Record<string, unknown>) => ({
  lineNo,
  once: lineNo === 1 ? timed : { amount: '1', unitLabel: '錠', per: 'once', substance: 'product', entered: true },
  daily: lineNo === 1 ? { notConvertible: 'varies-by-timing' } : { amount: '3', unitLabel: '錠', per: 'daily', substance: 'product', entered: false },
  ingredient: { notConvertible: 'no-strength' },
  noteHasQuantity: false,
  blocking: [],
  total: null,
  totalRequired: false,
  totalQuantityCause: null,
  ...extra,
})

const draft = (lines: unknown[], review: unknown[], complete: boolean) => ({
  prescriptionId: 'rx-1',
  versionNumber: 1,
  revision: 3,
  lastDraftedAt: '2026-12-20T01:00:00Z',
  copiedFrom: null,
  dispensing: 'outside',
  complete,
  lines,
  review,
})

type Handler = (url: string, method: string, body: Record<string, unknown> | null) => Response | Promise<Response> | undefined

function serve(handler: Handler) {
  const calls: { url: string; method: string; body: Record<string, unknown> | null }[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ url, method, body })
      const r = await handler(url, method, body)
      if (r !== undefined) return r
      if (url === '/api/order-masters/usages') return json(usages)
      return json({ type: 'about:blank', status: 404 }, 404)
    }),
  )
  return calls
}

const list = (myDrafts: unknown[]) => json({ encounterId: 'e-1', patientId: 'p-1', finalized: [], myDrafts, otherDrafts: [] })

function show() {
  return render(
    <PrescriptionPanel
      encounterId="e-1"
      patient={patient}
      encounter={{ encounterId: 'e-1', patientId: 'p-1', status: 'in_examination', serviceDate: '2026-12-15', acceptedAt: '2026-12-15T00:02:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: { staffId: 's-1', displayName: '架空 一郎' } } as never}
      allergyText="アレルギー：なし"
      onRereadAllergy={() => undefined}
      onSummary={() => undefined}
      onDirtyChange={() => undefined}
      registerFlush={() => undefined}
    />,
  )
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

async function pickDrug(name: RegExp) {
  const box = await screen.findByRole('combobox', { name: '薬' })
  fireEvent.change(box, { target: { value: '架空' } })
  fireEvent.click(await screen.findByRole('option', { name }))
}

describe('#911 投与総量の欄（prescription-slips.md 17.11 の入力）', () => {
  it('PS43_注射の薬を選ぶと「投与総量（製剤量）」の欄が出て、入れた数と単位を保存の本文の total で送る', async () => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/prescriptions' && method === 'GET') return list([draft([], [], false)])
      if (url.startsWith('/api/order-masters/drugs?q=')) return json({ items: [insulinDrug, oralDrug] })
      if (url === '/api/prescriptions/rx-1/draft' && method === 'PUT') return json({ revision: 4, lastDraftedAt: '2026-12-20T01:01:00Z', normalized: [], review: [], availability: [] })
      return undefined
    })
    show()
    await pickDrug(/架空インスリン注U/)
    const amount = await screen.findByRole('textbox', { name: '投与総量（製剤量）' })
    expect((screen.getByRole('combobox', { name: '投与総量の単位' }) as HTMLSelectElement).value).toBe('kit')
    // 投与総量の欄の中の桁の案内（キットは桁0）
    expect(amount.closest('span')?.textContent).toContain('整数で')
    fireEvent.change(amount, { target: { value: '3' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'PUT')).toBe(true))
    const lines = calls.find((c) => c.method === 'PUT')?.body?.lines as { total?: unknown }[]
    expect(lines[0].total).toEqual({ amount: '3', unit: 'kit' })
  })

  it('PS43_内服の薬を選んだ行には投与総量の欄を出さず、本文に total を入れない', async () => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/prescriptions' && method === 'GET') return list([draft([], [], false)])
      if (url.startsWith('/api/order-masters/drugs?q=')) return json({ items: [insulinDrug, oralDrug] })
      if (url === '/api/prescriptions/rx-1/draft' && method === 'PUT') return json({ revision: 4, lastDraftedAt: '2026-12-20T01:01:00Z', normalized: [], review: [], availability: [] })
      return undefined
    })
    show()
    await pickDrug(/架空薬A錠 250/)
    expect(screen.queryByRole('textbox', { name: '投与総量（製剤量）' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'PUT')).toBe(true))
    const lines = calls.find((c) => c.method === 'PUT')?.body?.lines as Record<string, unknown>[]
    expect('total' in lines[0]).toBe(false)
  })

  it('PS16_投与総量のない注射の行は、確定できない理由に行の番号と理由を出す（マスタの更新が要るときはその文）', async () => {
    serve((url, method) => {
      if (url === '/api/encounters/e-1/prescriptions' && method === 'GET')
        return list([
          draft(
            [insulinLine(null), oralLine],
            [reviewOf(1, { blocking: ['total-quantity-missing'], totalRequired: true, totalQuantityCause: 'master-update-required' }), reviewOf(2, {})],
            false,
          ),
        ])
      return undefined
    })
    show()
    expect(await screen.findByText(/行1：医薬品マスタにこの薬の投与総量の単位がありません。マスタの更新が要ります/)).toBeTruthy()
    expect(screen.getByRole('textbox', { name: '投与総量（製剤量）' })).toBeTruthy()
  })

  it('PS16_入れていないだけのときは「投与総量（製剤量）が入っていません」', async () => {
    serve((url, method) => {
      if (url === '/api/encounters/e-1/prescriptions' && method === 'GET')
        return list([draft([insulinLine(null)], [reviewOf(1, { blocking: ['total-quantity-missing'], totalRequired: true, totalQuantityCause: 'not-entered' })], false)])
      return undefined
    })
    show()
    expect(await screen.findByText(/行1：投与総量（製剤量）が入っていません/)).toBeTruthy()
  })
})

describe('#911 確定前の確認の投与総量の列（prescription-slips.md 7.6・17.11。比べ・計算はしない）', () => {
  it('PS43_投与総量の列は1日量の右・用法と日数の左にあり、注射は「3キット（製剤量）」、内服は「―」', async () => {
    serve((url, method) => {
      if (url === '/api/encounters/e-1/prescriptions' && method === 'GET')
        return list([
          draft(
            [insulinLine({ amount: '3', unit: 'kit', unitLabel: 'キット' }), oralLine],
            [reviewOf(1, { total: { amount: '3', unitLabel: 'キット' }, totalRequired: true }), reviewOf(2, {})],
            true,
          ),
        ])
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '内容を確かめて確定する' }))
    const dialog = await screen.findByRole('dialog')
    const headers = within(dialog)
      .getAllByRole('columnheader')
      .map((h) => h.textContent)
    expect(headers).toEqual(['行', '薬', '1回量', '1日量', '投与総量', '用法', '日数'])
    const rows = within(dialog).getAllByRole('row')
    const insulinRow = rows.find((r) => r.textContent?.includes('架空インスリン注U'))
    const oralRow = rows.find((r) => r.textContent?.includes('架空薬A錠 250'))
    expect(within(insulinRow!).getAllByRole('cell')[4].textContent).toBe('3キット（製剤量）')
    expect(within(oralRow!).getAllByRole('cell')[4].textContent).toBe('―')
    await act(async () => {})
  })
})

describe('#996 PS-V14 投与総量が、薬の選び直しと全角の数字で食い違わない（prescription-slips.md 17.11）', () => {
  const otherInsulin = { ...insulinDrug, code: 'ZX0099', name: '架空インスリン注V' }
  const field = () => screen.getByRole('textbox', { name: '投与総量（製剤量）' }) as HTMLInputElement
  function open(put: () => Response | Promise<Response>) {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/prescriptions' && method === 'GET') return list([draft([], [], false)])
      if (url.startsWith('/api/order-masters/drugs?q=')) return json({ items: [insulinDrug, otherInsulin, oralDrug] })
      if (url === '/api/prescriptions/rx-1/draft' && method === 'PUT') return put()
      return undefined
    })
    show()
    return calls
  }
  const saved = (total: string | null) => json({ revision: 4, lastDraftedAt: '2026-12-20T01:01:00Z', normalized: [{ lineNo: 1, amount: null, doses: null, duration: null, total }], review: [], availability: [] })

  it('PS-V14：別の注射の薬を選び直すと投与総量が空に戻り、保存の本文に前の薬の数が入らない', async () => {
    const calls = open(() => saved(null))
    await pickDrug(/架空インスリン注U/)
    await screen.findByRole('textbox', { name: '投与総量（製剤量）' })
    fireEvent.change(field(), { target: { value: '3' } })
    await pickDrug(/架空インスリン注V/)
    await waitFor(() => expect(field().value).toBe(''))
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'PUT')).toBe(true))
    const lines = calls.find((c) => c.method === 'PUT')?.body?.lines as Record<string, unknown>[]
    expect(lines[0].drugCode).toBe('ZX0099')
    expect('total' in lines[0]).toBe(false)
  })

  it('PS-V14：「３」を保存すると欄が「3」になり、直したことを欄の下に出す。書き換えたら知らせを消す', async () => {
    open(() => saved('3'))
    await pickDrug(/架空インスリン注U/)
    await screen.findByRole('textbox', { name: '投与総量（製剤量）' })
    fireEvent.change(field(), { target: { value: '３' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    const note = await screen.findByText('全角の数字を半角に直しました（３ → 3）')
    expect(field().value).toBe('3')
    expect(note.closest('span')?.parentElement?.contains(field())).toBe(true)
    fireEvent.change(field(), { target: { value: '4' } })
    expect(screen.queryByText(/全角の数字を半角に直しました/)).toBeNull()
  })

  it('PS-V14：半角に直した知らせが出たまま別の薬を選び直したら、前の薬の数の知らせを残さない', async () => {
    open(() => saved('3'))
    await pickDrug(/架空インスリン注U/)
    await screen.findByRole('textbox', { name: '投与総量（製剤量）' })
    fireEvent.change(field(), { target: { value: '３' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await screen.findByText('全角の数字を半角に直しました（３ → 3）')
    await pickDrug(/架空インスリン注V/)
    await waitFor(() => expect(field().value).toBe(''))
    expect(screen.queryByText(/全角の数字を半角に直しました/)).toBeNull()
  })

  it('PS-V14：保存の応答が届くまでに欄を書き換えたら、直した値を入れない', async () => {
    let answer: (r: Response) => void = () => undefined
    const calls = open(() => new Promise<Response>((resolve) => (answer = resolve)))
    await pickDrug(/架空インスリン注U/)
    await screen.findByRole('textbox', { name: '投与総量（製剤量）' })
    fireEvent.change(field(), { target: { value: '３' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'PUT')).toBe(true))
    fireEvent.change(field(), { target: { value: '5' } })
    await act(async () => answer(saved('3')))
    expect(field().value).toBe('5')
    expect(screen.queryByText(/全角の数字を半角に直しました（３/)).toBeNull()
  })

  it('PS-V14：投与総量のない注射の行は、確定前の確認の投与総量の列に「未入力」と出す', async () => {
    serve((url, method) => {
      if (url === '/api/encounters/e-1/prescriptions' && method === 'GET') return list([draft([insulinLine(null)], [reviewOf(1, { totalRequired: true })], true)])
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '内容を確かめて確定する' }))
    const dialog = await screen.findByRole('dialog')
    const row = within(dialog)
      .getAllByRole('row')
      .find((r) => r.textContent?.includes('架空インスリン注U'))
    expect(within(row!).getAllByRole('cell')[4].textContent).toBe('未入力')
    await act(async () => {})
  })
})
