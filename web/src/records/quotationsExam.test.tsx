// O欄への引用（#535。docs/specs/record-quotations.md 14節）の画面の試験。偽のAPIの形は 7.1〜7.4。架空の患者・値だけを使う。
// 患者の照らし（QS）・保存で断られた後の流れ（14.5）・外す操作が必ず送られること・確定の窓の印（14.7）を、送る本文まで確かめる。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { ExamScreen } from './ExamScreen'
import { countStates, groupQuotations, parseQuotations, refusedText, sourceTag, stateMarks, valueText, type Quotation } from './quotations'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Json = Record<string, unknown>
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const nurse = { staffId: 'n-1', displayName: '架空 看子' }
const at = '2026-12-12T01:03:00Z' // 10:03（日本時間）
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as unknown as PatientDetail

const kinds: Record<string, [string, string, string, string]> = {
  'm-high': ['血圧（上）', '138', 'mm[Hg]', 'systolic_bp'],
  'm-low': ['血圧（下）', '82', 'mm[Hg]', 'diastolic_bp'],
  'm-pulse': ['脈拍', '72', '/min', 'pulse_rate'],
  'm-weight': ['体重', '64.2', 'kg', 'body_weight'],
  'm-weight-2': ['体重', '63.8', 'kg', 'body_weight'],
}
const measurement = (id: string, over: Json = {}): Json => {
  const [itemName, value, unit, standardKind] = kinds[id]
  return { sourceKind: 'preinterview_measurement', sourceId: id, preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: id.endsWith('-2') ? 2 : 1, encounterId: 'e-1', sameEncounter: true, standardKind, itemName, value, unit, measuredAt: at, recordedBy: nurse, quoted: false, ...over }
}
const quotation = (id: string, over: Json = {}): Json => ({
  ...measurement(id), quotationId: `q-${id}`, section: 'objective', position: 1, collectedOn: null, sourceName: null, reportId: null, linkNo: null, preinterviewVersionId: 'pv-1', preinterviewEncounterId: 'e-1',
  quotedAt: at, sourceState: 'current', blockedCorrection: false, currentSourceId: null, ...over,
})
const lab = (over: Json = {}): Json => ({
  quotationId: 'q-lab', section: 'objective', position: 1, sourceKind: 'lab_result', sourceId: 'l-1', itemName: 'HbA1c（NGSP）', value: '7.40', unit: '%', measuredAt: null, collectedOn: '2026-11-14', recordedBy: null,
  sourceName: '架空検査センター', reportId: 'rep-1', linkNo: 1, preinterviewId: null, preinterviewVersionId: null, preinterviewEncounterId: null, standardKind: null, sameEncounter: null, quotedAt: at, sourceState: 'current',
  blockedCorrection: false, currentSourceId: null, ...over,
})

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Json = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

type Server = {
  quotations?: Json[]
  candidates?: Json[] | null
  candidatePatient?: string
  truncated?: boolean
  measurements?: string[]
  /** 保存の応答を順に差し替える（undefined はふつうの保存）。 */
  saves?: (((body: Json) => Response | Promise<Response>) | undefined)[]
  finalize?: () => Response
}
type Source = { sourceKind: string; sourceId: string }
const template = { templateId: 't-1', scope: 'own', target: 'physician_soap', name: '定期受診（架空）', displayOrder: 1, active: true, revision: 1 }

function serve(server: Server = {}) {
  let revision = 3
  let live = server.quotations ?? []
  let soap = { subjective: '架空の訴え', objective: '', assessment: '', plan: '' }
  const saves: Json[] = []
  const reads: string[] = []
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
    if (url === '/api/encounters/e-1') return reply({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-12', acceptedAt: '2026-12-12T00:55:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
    if (url === '/api/encounters/e-1/records') return reply({ encounterId: 'e-1', patientId: 'p-1', finalizedVersions: [], otherDrafts: [], myDrafts: [{ recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision, clinicalAt: '2026-12-12T00:55:00Z', clinicalAtOutsideServiceDate: false, lastDraftedAt: at, ...soap, quotations: live }] })
    if (url.startsWith('/api/encounters/e-1/preinterviews')) return reply({ patientId: 'p-1', encounterId: 'e-1', preinterviews: [{ preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: 1, measuredAt: at, recordedAt: at, recordedBy: nurse, profession: 'nurse', interview: null, withheld: false, voiding: null, measurements: (server.measurements ?? ['m-high', 'm-low', 'm-pulse', 'm-weight']).map((id) => ({ ...measurement(id), measurementId: id, itemId: `i-${id}` })) }] })
    if (url.startsWith('/api/records/r-1/quotation-candidates')) {
      reads.push(url)
      return reply({ patientId: server.candidatePatient ?? 'p-1', preinterviewMeasurements: server.candidates === undefined ? ['m-high', 'm-low', 'm-pulse', 'm-weight'].map((id) => measurement(id)) : server.candidates, labValues: [], preinterviewTruncated: server.truncated === true, labTruncated: false })
    }
    if (url === '/api/records/r-1/draft' && method === 'PUT') {
      saves.push(body)
      const next = server.saves?.shift()
      if (next !== undefined) return next(body)
      revision++
      soap = { subjective: String(body.subjective), objective: String(body.objective), assessment: String(body.assessment), plan: String(body.plan) }
      if (body.quotations !== undefined) live = (body.quotations as Source[]).map((s, i) => live.find((q) => q.sourceId === s.sourceId) ?? (s.sourceKind === 'lab_result' ? lab({ position: i + 1 }) : quotation(s.sourceId, { position: i + 1 })))
      return reply({ revision, lastDraftedAt: '2026-12-12T01:12:00Z', clinicalAtOutsideServiceDate: false, quotations: live })
    }
    if (url === '/api/records/r-1/finalize') return server.finalize?.() ?? reply({}, 500)
    if (url === '/api/record-templates?target=physician_soap') return reply({ templates: [template] })
    if (url === '/api/record-templates/t-1') return reply({ ...template, items: [{ section: 'objective', kind: 'text', body: '胸部：ラ音なし（架空）', label: null, selection: null, choices: [], unit: null, decimalPlaces: null }] })
    return new Response('', { status: 404 })
  }))
  return { saves, reads }
}

async function open(onDirtyChange: (dirty: boolean) => void = () => undefined) {
  const view = render(<ExamScreen encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={onDirtyChange} registerFlush={() => undefined} canReadPreinterview />)
  await screen.findByRole('textbox', { name: /^O（診察・検査で分かったこと）/ })
  return view
}
const quote = async (item: RegExp) => fireEvent.click(await screen.findByRole('button', { name: item }))
const sources = (body: Json) => (body.quotations as Source[] | undefined)?.map((s) => s.sourceId)
/** 描き直しと読み直しが終わっても、フォーカスが body に落ちていない（UI-7-6）。 */
const notOnBody = async () => {
  await act(async () => {})
  expect(document.activeElement).not.toBe(document.body)
}
const rows = () => within(screen.getByRole('group', { name: 'O欄に引用した値' })).getAllByRole('listitem')

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('REQ-303-4・#535：参照の面の［O欄に引用］', () => {
  it('血圧は1つのボタンで上と下の2つの出所を送り、1行で出る。値は送らず、O の文は変えない。フォーカスは押したボタンに残り、「引用済み」は二重に送らない', async () => {
    const { saves } = serve()
    await open()
    const button = await screen.findByRole('button', { name: /^O欄に引用　血圧 138\/82 mmHg$/ })
    button.focus()
    fireEvent.click(button)
    const done = await screen.findByRole('button', { name: /^引用済み　血圧/ })
    expect(document.activeElement).toBe(done)
    fireEvent.click(done)
    await act(async () => {})
    expect(saves).toHaveLength(1)
    expect(saves[0]).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: 3, objective: '', subjective: '架空の訴え' })
    expect(saves[0].quotations).toEqual([{ sourceKind: 'preinterview_measurement', sourceId: 'm-high' }, { sourceKind: 'preinterview_measurement', sourceId: 'm-low' }])
    expect(rows()).toHaveLength(1)
    expect(rows()[0].textContent).toContain('血圧 138/82 mmHg')
    expect(rows()[0].textContent).toContain('この受付の予診 10:03 測定　記録 架空 看子')
    expect(screen.getByText('O欄に引用しました：血圧 138/82 mmHg')).toBeTruthy()
  })

  it('引用を足さない4欄だけの保存には quotations を入れない（引用を変えない）', async () => {
    const { saves } = serve({ quotations: [quotation('m-pulse')] })
    await open()
    fireEvent.change(screen.getByRole('textbox', { name: /^A/ }), { target: { value: '架空の評価' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await screen.findByText(/^保存しました（/)
    expect('quotations' in saves[0]).toBe(false)
    expect(rows()).toHaveLength(1)
  })

  it('QS-1：候補の応答の患者が開いている患者と違えば、ボタンを出さず、［候補を読み直す］を出す', async () => {
    serve({ candidatePatient: 'p-2' })
    await open()
    expect(await screen.findByText(/引用の候補を読み込めませんでした。/)).toBeTruthy()
    expect(screen.getByRole('button', { name: '候補を読み直す' })).toBeTruthy()
    expect(screen.queryByRole('button', { name: /O欄に引用/ })).toBeNull()
  })

  it('14.8：権限のない種類（null）と、候補にない値と、候補の上限で切れた値を、違う文で示す', async () => {
    serve({ candidates: null })
    const first = await open()
    expect(await screen.findByText('予診の値を引用する権限がありません。')).toBeTruthy()
    first.unmount()
    serve({ candidates: [measurement('m-weight')] })
    const second = await open()
    expect(await screen.findAllByText('引用できません（今の値でありません。［読み直す］を押してください）')).toHaveLength(2) // 血圧・脈拍
    expect(screen.getByRole('button', { name: /^O欄に引用　体重/ })).toBeTruthy()
    second.unmount()
    serve({ candidates: [measurement('m-weight')], truncated: true })
    await open()
    expect(await screen.findAllByText('引用できません（候補の上限の外）')).toHaveLength(2)
    expect(screen.getByText('引用の候補が多いため、新しい 200件だけを読みました。')).toBeTruthy()
  })
})

describe('QU-3・HZ-006：引用の保存が断られても、4欄と［外す］は保存される', () => {
  const notCurrent = (position: number) => () => problem(409, 'quotation-source-not-current', { items: [{ position, state: 'superseded' }] })

  it('1回目は当たった引用だけを除いて送り直す。外した引用は送り直しでも外れたまま。知らせに値と理由と保存の時刻が出る', async () => {
    let release = (): void => undefined
    const first = () => new Promise<Response>((r) => { release = () => r(reply({ revision: 4, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [quotation('m-pulse')] })) })
    const { saves, reads } = serve({ quotations: [quotation('m-pulse')], saves: [first, notCurrent(1)] })
    await open()
    const text = screen.getByRole('textbox', { name: /^O（/ })
    fireEvent.change(text, { target: { value: '架空の所見' } })
    await screen.findByRole('button', { name: /^O欄に引用　体重/ })
    // 4欄の保存の途中に、外すと足すを続けて押す（重ねずに、終わってからまとめて送る）
    fireEvent.blur(text)
    fireEvent.click(screen.getByRole('button', { name: /^外す　脈拍/ }))
    fireEvent.click(screen.getByRole('button', { name: /^O欄に引用　体重/ }))
    await waitFor(() => expect(saves).toHaveLength(1))
    release()
    expect(await screen.findByText(/引用できませんでした：体重 64\.2 kg（引用の前に予診が訂正されていました）。ほかの入力は保存しました（10:12）。参照の面を読み直したので、今の値を引用してください。/)).toBeTruthy()
    expect(saves.map(sources)).toEqual([undefined, ['m-weight'], []]) // 4欄だけ、断られた回、送り直し（外す分は残る）
    expect(saves.map((s) => s.expectedRevision)).toEqual([3, 4, 4])
    expect(saves.every((s) => s.objective === '架空の所見')).toBe(true)
    await waitFor(() => expect(screen.queryByRole('group', { name: 'O欄に引用した値' })).toBeNull())
    await waitFor(() => expect(reads.length).toBeGreaterThan(1)) // 候補を読み直す
  })

  it('送り直しも断られたら、足す引用をすべてやめて4欄を保存する（外す分は送る）', async () => {
    const { saves } = serve({ quotations: [quotation('m-pulse')], saves: [() => problem(500, 'internal-error'), notCurrent(1), notCurrent(1)] })
    await open()
    await quote(/^O欄に引用　体重/) // 1つ目は通信の都合で保存できず、「保存していない引用」に残る
    expect(await screen.findByText(/保存していない引用（次の保存で一緒に送ります）/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: /^外す　脈拍/ }))
    await screen.findByText(/引用できませんでした：体重/)
    expect(saves.map(sources)).toEqual([['m-pulse', 'm-weight'], ['m-weight'], []])
    expect(screen.queryByText(/保存していない引用/)).toBeNull()
  })

  it('403（種類の権限がない）・400・503 でも、引用をやめて4欄を保存する', async () => {
    for (const [refusal, text] of [
      [() => problem(403, 'forbidden'), /予診の値を引用する権限がありません）。ほかの入力は保存しました/],
      [() => problem(400, 'quotation-too-many'), /引用できませんでした（引用の一覧が正しくありません）。ほかの入力は保存しました/],
      [() => problem(503, 'quotation-source-unreadable'), /体重 64\.2 kg（検査結果を読めませんでした）。ほかの入力は保存しました/],
      [() => problem(409, 'quotation-source-not-of-patient', { positions: [1] }), /引用できませんでした：開いている患者の値ではありません。ほかの入力は保存しました/],
    ] as const) {
      const { saves } = serve({ saves: [refusal] })
      const view = await open()
      await quote(/^O欄に引用　体重/)
      expect(await screen.findByText(text)).toBeTruthy()
      expect(saves).toHaveLength(2)
      expect('quotations' in saves[1]).toBe(false)
      view.unmount()
    }
  })

  it('UI-7-6：引用が断られ、参照の面を読み直して押したボタンが消えても、フォーカスは body でなく知らせにある。ほかの欄に入力しているときは動かさない', async () => {
    const server: Server = { saves: [notCurrent(1)] }
    serve(server)
    const view = await open()
    const button = await screen.findByRole('button', { name: /^O欄に引用　体重/ })
    server.candidates = ['m-high', 'm-low', 'm-pulse'].map((id) => measurement(id)) // 読み直すと、断られた値は候補から消えている
    button.focus()
    fireEvent.click(button)
    const notice = await screen.findByText(/引用できませんでした：体重/)
    await waitFor(() => expect(screen.queryByRole('button', { name: /^O欄に引用　体重/ })).toBeNull())
    await notOnBody()
    expect(document.activeElement?.contains(notice)).toBe(true)
    view.unmount()

    serve({ saves: [notCurrent(1)] })
    await open()
    await quote(/^O欄に引用　体重/)
    const text = screen.getByRole('textbox', { name: /^A/ })
    text.focus()
    await screen.findByText(/引用できませんでした：体重/)
    await notOnBody()
    expect(document.activeElement).toBe(text)
  })

  it('QS-2：画面が消えた後（患者の切り替えの後）に届いた断りでは、送り直さない', async () => {
    let release: (r: Response) => void = () => undefined
    const { saves } = serve({ saves: [() => new Promise<Response>((r) => { release = r })] })
    const view = await open()
    await quote(/^O欄に引用　体重/)
    await waitFor(() => expect(saves).toHaveLength(1))
    view.unmount()
    await act(async () => release(problem(409, 'quotation-source-not-current', { items: [{ position: 1, state: 'superseded' }] })))
    await act(async () => {})
    expect(saves).toHaveLength(1)
  })

  it('#1508：引用つきの保存も、引用を除いた送り直しも 403（ロック中など、保存そのものの断り）：引用の種類の権限のせいにせず、「保存していない引用」に残し、次の保存で送る', async () => {
    const { saves } = serve({ saves: [() => problem(403, 'forbidden'), () => problem(403, 'forbidden')] })
    await open()
    await quote(/^O欄に引用　体重/)
    expect(await screen.findByText(/保存していない引用（次の/)).toBeTruthy()
    expect(saves).toHaveLength(2)
    expect(document.body.textContent).not.toContain('引用する権限がありません')
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await screen.findByText(/^保存しました（/)
    expect(sources(saves[2])).toEqual(['m-weight'])
  })

  it('#1508：引用の保存がすべて 403 のとき、操作をしない間は自動の保存で送り直さない（断られる保存を繰り返さない）。書き足せば、また自動で保存する', async () => {
    const denied = () => problem(403, 'forbidden')
    const { saves } = serve({ saves: Array.from({ length: 20 }, () => denied) })
    await open()
    await quote(/^O欄に引用　体重/)
    await screen.findByText(/保存していない引用（次の/)
    expect(saves).toHaveLength(2) // 引用つきと、引用を除いた送り直し
    // 自動の保存は3秒。長い待ちを1つの act に入れると描き直しが止まるので、短く分ける
    for (let i = 0; i < 40; i++) await act(async () => void (await new Promise((r) => setTimeout(r, 200))))
    expect(saves).toHaveLength(2)
    fireEvent.change(document.getElementById('soap-plan')!, { target: { value: '架空の計画' } })
    await waitFor(() => expect(saves.length).toBeGreaterThan(2), { timeout: 8000 })
  })

  it('保存できなかった引用は、保存していない入力として数える（離れる前に確かめる）', async () => {
    serve({ saves: [() => problem(500, 'internal-error'), () => problem(500, 'internal-error')] })
    const dirty = vi.fn()
    await open(dirty)
    await quote(/^O欄に引用　体重/)
    await screen.findByText(/保存していない引用（次の/)
    expect(dirty).toHaveBeenLastCalledWith(true)
  })

  it('外した後のフォーカスは次の行の［外す］へ、なければ O の文へ移る', async () => {
    serve({ quotations: [quotation('m-pulse'), quotation('m-weight', { position: 2 })] })
    await open()
    fireEvent.click(await screen.findByRole('button', { name: /^外す　脈拍/ }))
    await waitFor(() => expect(document.activeElement?.getAttribute('aria-label')).toBe('外す　体重 64.2 kg'))
    fireEvent.click(document.activeElement!)
    await waitFor(() => expect(document.activeElement?.id).toBe('soap-objective'))
  })
})

describe('QU-4・HZ-308：確定の窓と、出所が変わった引用', () => {
  const candidates = [measurement('m-weight-2')]
  const superseded = quotation('m-weight', { sourceState: 'superseded', currentSourceId: 'm-weight-2' })

  it('確定が 409 で止まると、窓の中に理由と印が出て［確定する］を押せない。［やめる］の後は当たった行へ移り、引用し直しは古い出所を外して今の値を足す', async () => {
    const { saves } = serve({ quotations: [quotation('m-weight')], candidates, finalize: () => problem(409, 'quotation-source-changed', { items: [{ quotationId: 'q-m-weight', state: 'superseded', currentSourceId: 'm-weight-2' }] }) })
    await open()
    fireEvent.click(await screen.findByRole('button', { name: '内容を確かめて確定する' }))
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    expect(await within(dialog).findByText(/確定できませんでした。引用した値のうち 1件の出所が、引用の後に変わりました/)).toBeTruthy()
    expect(within(dialog).getByText('引用の後に予診が訂正された')).toBeTruthy()
    expect((within(dialog).getByRole('button', { name: '確定する' }) as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    // 止まった理由を直す操作が先に並び、フォーカスはそこに入る。［元の記録を開く］は出さない（14.6・14.9。PR #1016 の画面の M3）
    await waitFor(() => expect(document.activeElement?.textContent).toBe('今の値で引用し直す'))
    expect(within(rows()[0]).getAllByRole('button').map((b) => b.textContent)).toEqual(['今の値で引用し直す', '外す'])
    expect(rows()[0].textContent).toContain('今の値：63.8 kg（第2版）')
    fireEvent.click(document.activeElement!)
    const done = await screen.findByText('引用し直しました（10:12）：体重 63.8 kg。O欄の文に前の値を書いていないか確かめてください。')
    expect(saves.map(sources)).toEqual([['m-weight-2']])
    await notOnBody()
    expect(document.activeElement?.contains(done)).toBe(true) // 当たった行がなくなったので、完了の知らせへ（UI-7-6）
  })

  it('UI-7-6：引用し直した後のフォーカスは、body でなく、次の当たった行の［今の値で引用し直す］（なければ［外す］）へ移る', async () => {
    const pulse = quotation('m-pulse', { sourceState: 'superseded', currentSourceId: 'm-high', position: 2 })
    for (const [next, label] of [
      [pulse, /^今の値で引用し直す　脈拍/],
      [{ ...pulse, currentSourceId: null }, /^外す　脈拍/],
    ] as const) {
      serve({ quotations: [superseded, next], candidates: [...candidates, measurement('m-high')] })
      const view = await open()
      const button = await screen.findByRole('button', { name: /^今の値で引用し直す　体重/ })
      button.focus()
      fireEvent.click(button)
      await screen.findByText(/^引用し直しました（10:12）/)
      await notOnBody()
      expect(document.activeElement?.getAttribute('aria-label')).toMatch(label)
      view.unmount()
    }
  })

  it('#1508：引用し直した後の「O欄の文を確かめてください」は、ほかの保存では消えず、その引用を外すと消える（残っている引用の分は残る）', async () => {
    const pulse = quotation('m-pulse', { sourceState: 'superseded', currentSourceId: 'm-high', position: 2 })
    serve({ quotations: [superseded, pulse], candidates: [...candidates, measurement('m-high')] })
    await open()
    fireEvent.click(await screen.findByRole('button', { name: /^今の値で引用し直す　体重/ }))
    await screen.findByText(/^引用し直しました（10:12）：体重 63\.8 kg。/)
    fireEvent.click(screen.getByRole('button', { name: /^今の値で引用し直す　脈拍/ }))
    await screen.findByText(/^引用し直しました（10:12）：体重 63\.8 kg、血圧（上） 138 mmHg。/)
    fireEvent.change(screen.getByRole('textbox', { name: /^O（/ }), { target: { value: '直した文' } })
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(screen.getByRole<HTMLButtonElement>('button', { name: '下書きを保存する' }).disabled).toBe(true))
    expect(screen.getByText(/^引用し直しました（10:12）：体重 63\.8 kg、血圧（上） 138 mmHg。O欄の文に前の値を書いていないか確かめてください。$/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: /^外す　体重/ }))
    await screen.findByText(/^引用し直しました（10:12）：血圧（上） 138 mmHg。/)
    fireEvent.click(screen.getByRole('button', { name: /^外す　血圧/ }))
    await waitFor(() => expect(screen.queryByText(/^引用し直しました/)).toBeNull())
  })

  it('14.6・14.7：［元の記録を開く］は、出所を確かめられない行・取り込めていない訂正がある行だけに出す。予診の取消の行は［外す］だけ', async () => {
    serve({ quotations: [quotation('m-weight', { sourceState: 'withdrawn' }), quotation('m-pulse', { sourceState: 'unknown', position: 2 })] })
    await open()
    const buttons = (i: number) => within(rows()[i]).getAllByRole('button').map((b) => b.textContent)
    expect(buttons(0)).toEqual(['外す'])
    expect(buttons(1)).toEqual(['元の記録を開く', '外す'])
  })

  it('503（検査結果を読めない）は「確定できたか分からない」にせず、もう一度確定できる', async () => {
    serve({ quotations: [lab()], finalize: () => problem(503, 'quotation-source-unreadable') })
    await open()
    fireEvent.click(await screen.findByRole('button', { name: '内容を確かめて確定する' }))
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    expect(await within(dialog).findByText(/検査結果を読めないため、引用した値が今の値かを確かめられませんでした/)).toBeTruthy()
    expect((within(dialog).getByRole('button', { name: '確定する' }) as HTMLButtonElement).disabled).toBe(false)
    expect(screen.queryByText(/確定できたかどうか/)).toBeNull()
  })

  it('14.7：確定の窓でも、分からないだけの引用と「取り込めていない訂正あり」を印で出し、確定は止めない', async () => {
    serve({ quotations: [lab({ sourceState: 'unknown' }), lab({ quotationId: 'q-2', sourceId: 'l-2', itemName: 'LDLコレステロール', value: '112', unit: 'mg/dL', blockedCorrection: true, position: 2 })] })
    await open()
    fireEvent.click(await screen.findByRole('button', { name: '内容を確かめて確定する' }))
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(within(dialog).getByText('出所の状態を確かめられませんでした')).toBeTruthy()
    expect(within(dialog).getByText('取り込めていない訂正あり')).toBeTruthy()
    expect(within(dialog).getByText(/出所の状態を確かめられなかった引用が 1件あります（確定のときにサーバーが確かめます）/)).toBeTruthy()
    expect((within(dialog).getByRole('button', { name: '確定する' }) as HTMLButtonElement).disabled).toBe(false)
  })

  it('今の値がない・候補の上限の外・候補を読めないを、違う文で示し、どれにも引用し直しを出さない', async () => {
    for (const [server, text] of [
      [{ quotations: [quotation('m-weight', { sourceState: 'superseded' })], candidates }, '今の値はありません'],
      [{ quotations: [superseded], candidates: [], truncated: true }, '今の値は、引用の候補の上限の外にあります'],
      [{ quotations: [superseded], candidates, candidatePatient: 'p-2' }, '今の値を確かめられませんでした'],
    ] as const) {
      serve(server as unknown as Server)
      const view = await open()
      expect(await screen.findByText(text)).toBeTruthy()
      expect(screen.queryByRole('button', { name: /^今の値で引用し直す/ })).toBeNull()
      expect(screen.getByRole('button', { name: /^外す　体重/ })).toBeTruthy()
      view.unmount()
    }
  })
})

describe('14.2・14.7：並べ方と文', () => {
  const parsed = (...list: Json[]): Quotation[] => parseQuotations(list)

  it('血圧は、同じ予診の版・同じ状態の上と下だけを1行にする', () => {
    const high = quotation('m-high')
    const low = quotation('m-low', { position: 2 })
    expect(groupQuotations(parsed(low, high)).map(valueText)).toEqual(['血圧 138/82 mmHg'])
    expect(groupQuotations(parsed(high, { ...low, preinterviewVersionId: 'pv-2' })).map(valueText)).toEqual(['血圧（上） 138 mmHg', '血圧（下） 82 mmHg'])
    expect(groupQuotations(parsed(high, { ...low, sourceState: 'superseded' }))).toHaveLength(2)
    expect(groupQuotations(parsed({ ...high, preinterviewVersionId: null }, { ...low, preinterviewVersionId: null }))).toHaveLength(2)
  })

  it('検査結果の値と単位は届いた文字のまま、予診の単位は表示名で出す。知らない状態は「確かめられない」にする', () => {
    expect(valueText(parsed(lab()))).toBe('HbA1c（NGSP） 7.40 %')
    expect(valueText(parsed(quotation('m-pulse')))).toBe('脈拍 72 回/分')
    expect(() => parsed(quotation('m-pulse', { unit: '{score}' }))).toThrow()
    expect(parsed(lab({ sourceState: 'later-added' }))[0].sourceState).toBe('unknown')
  })

  it('見出しの2つの札の数：変わっただけ・確かめられないだけ・両方', () => {
    const changed = quotation('m-pulse', { sourceState: 'superseded' })
    const withdrawn = quotation('m-weight', { sourceState: 'withdrawn' })
    const unknown = lab({ sourceState: 'unknown' })
    expect(countStates(groupQuotations(parsed(changed, withdrawn)))).toEqual({ changed: 2, unknown: 0 })
    expect(countStates(groupQuotations(parsed(unknown)))).toEqual({ changed: 0, unknown: 1 })
    expect(countStates(groupQuotations(parsed(changed, unknown, lab({ blockedCorrection: true }))))).toEqual({ changed: 1, unknown: 1 })
  })

  it('日付のない「この受付の予診」は下書きと確定の窓だけ。ほかの画面の札は太い枠で日付が入る', () => {
    const [own] = parsed(quotation('m-weight'))
    expect(sourceTag(own, 'draft')).toEqual({ text: 'この受付の予診', strong: false })
    expect(sourceTag(own, 'own')).toEqual({ text: 'この記録の受付の予診 2026/12/12', strong: false })
    expect(sourceTag(own, 'other')).toEqual({ text: 'この記録の受付の予診 2026/12/12', strong: true })
    expect(sourceTag({ ...own, sameEncounter: false }, 'draft')).toEqual({ text: '前の受付の予診 2026/12/12', strong: true })
    expect(sourceTag({ ...own, sameEncounter: null }, 'draft').text).not.toContain('この受付')
  })

  it('検査結果の取消は札にしない（囲みで出す）。予診の取消とは違う言葉になる', () => {
    expect(stateMarks(parsed(lab({ sourceState: 'withdrawn' }))[0])).toEqual([])
    expect(stateMarks(parsed(quotation('m-weight', { sourceState: 'withdrawn' }))[0])).toEqual(['引用の後に予診が取消された'])
    const [value] = parsed(lab())
    expect(refusedText([{ values: [value], why: { kind: 'not-current', state: 'withdrawn' } }], '10:12').text).toContain('この患者の結果として取り消されていました')
    expect(refusedText([{ values: [value], why: { kind: 'not-current', state: 'superseded' } }], null).text).not.toContain('保存しました')
  })
})

describe('REQ-304・#547：テンプレートの［入れる前に戻す］は引用の行に触れない', () => {
  it('TV-4(4)：O に引用があり、テンプレートを入れた後にもう1つ引用を足してから戻すと、O の文は戻り、引用の行は2つとも残る（HZ-176）', async () => {
    const { saves } = serve({ quotations: [quotation('m-pulse')] })
    await open()
    fireEvent.click(screen.getByRole('button', { name: 'テンプレート' }))
    const dialog = within(await screen.findByRole('dialog', { name: 'テンプレートを記録に入れる' }))
    fireEvent.click(await dialog.findByRole('option', { name: /定期受診（架空）/ }))
    fireEvent.click(await dialog.findByRole('checkbox', { name: 'この文を入れる' }))
    fireEvent.click(dialog.getByRole('button', { name: '記録に入れる' }))
    const objective = screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^O（/ })
    expect(objective.value).toBe('胸部：ラ音なし（架空）')
    await quote(/^O欄に引用　体重/)
    await waitFor(() => expect(rows()).toHaveLength(2))
    fireEvent.click(screen.getByRole('button', { name: '入れる前に戻す' }))
    expect(objective.value).toBe('')
    expect(rows()).toHaveLength(2)
    fireEvent.blur(objective)
    await waitFor(() => expect(saves.at(-1)?.objective).toBe(''))
    expect(rows()).toHaveLength(2)
    expect(sources(saves.at(-1)!)).toBeUndefined()
  })
})
