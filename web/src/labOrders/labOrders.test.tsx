// 検査の指示の画面（#532、docs/specs/lab-orders-ui.md）を偽のAPIで確かめる。APIの形は lab-orders-and-nutrition-requests.md 7節。
// 試験の名前に守りの番号（LU-3 など。設計メモ 3節・16.1節）と受入条件（REQ-410 の番号）を入れる。架空の患者・架空の検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { LabOrderPanel, type LabSummary } from './LabOrderPanel'
import { LabDueStage } from './LabDueStage'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const other = { staffId: 'd-2', displayName: '架空 二郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

const taro = {
  patientId: 'p-1',
  patientNumber: '12340',
  name: '架空　太郎',
  nameKana: 'カクウ　タロウ',
  birthDate: '1980-01-01',
  sex: 'male',
  age: 46,
} as unknown as PatientDetail

const taro2 = { ...taro, patientId: 'p-2', patientNumber: '12357', name: '架空　太朗' } as unknown as PatientDetail

const test = (code: string, name: string, specimen: string) => ({ releaseId: 'rel-1', source: 'ZERO架空マスタ', version: '2026.12.1', code, name, nameKana: '', specimen })
const hba1c = test('ZL0001', 'HbA1c', 'blood')
const fpg = test('ZL0002', '空腹時血糖', 'blood')
const urine = test('ZL0003', '尿一般', 'urine')

const item = (no: number, t: ReturnType<typeof test>, availability = 'ok') => ({ itemNo: no, releaseId: t.releaseId, code: t.code, name: t.name, source: t.source, version: t.version, specimen: t.specimen, availability })

const finalizedOrder = (over: Record<string, unknown> = {}) => ({
  labOrderId: 'lo-9',
  versionId: 'lv-9',
  versionNumber: 1,
  author: doctor,
  finalizedAt: '2026-12-04T01:40:00Z',
  timing: 'same_day',
  scheduledOn: null,
  destination: 'inside',
  items: [item(1, urine)],
  progress: 'Ordered',
  authoredByMe: true,
  ...over,
})

const dueOrder = (over: Record<string, unknown> = {}) => ({
  labOrderId: 'lo-1',
  versionId: 'lv-1',
  orderEncounterId: 'e-old',
  author: doctor,
  orderedOn: '2026-11-06',
  finalizedAt: '2026-11-06T01:40:00Z',
  timing: 'next_visit',
  scheduledOn: null,
  destination: 'outside',
  items: [item(1, hba1c), item(2, fpg)],
  progress: 'Ordered',
  authoredByMe: true,
  ...over,
})

const draft = (over: Record<string, unknown> = {}) => ({
  labOrderId: 'lo-2',
  versionNumber: 1,
  revision: 1,
  lastDraftedAt: '2026-12-04T01:30:00Z',
  timing: null,
  scheduledOn: null,
  destination: null,
  complete: false,
  items: [],
  ...over,
})

const list = (over: Record<string, unknown> = {}, encounterId = 'e-1', patientId = 'p-1') =>
  json({ encounterId, patientId, finalized: [], cancelled: [], myDrafts: [], otherDrafts: [], due: [], ...over })

type Handler = (url: string, method: string, body: Record<string, unknown> | null) => Response | Promise<Response> | undefined
type Call = { url: string; method: string; body: Record<string, unknown> | null }

function serve(handler: Handler, sets: unknown[] = []) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ url, method, body })
      const r = await handler(url, method, body)
      if (r !== undefined) return r
      if (url === '/api/lab-sets') return json({ sets })
      if (url.startsWith('/api/order-masters/lab-tests?q=&limit=1')) return json({ items: [hba1c] })
      if (url.startsWith('/api/order-masters/lab-tests?q=')) return json({ items: [hba1c, fpg, urine] })
      return json({ type: 'about:blank', status: 404 }, 404)
    }),
  )
  return calls
}

function show(over: { patient?: PatientDetail; encounterId?: string; status?: 'in_examination' | 'accepted' | 'examination_finished'; onSummary?: (s: LabSummary) => void } = {}) {
  return render(
    <LabOrderPanel
      encounterId={over.encounterId ?? 'e-1'}
      patient={over.patient ?? taro}
      encounterStatus={over.status ?? 'in_examination'}
      serviceDate="2026-12-04"
      encounterLine="本日 09:02 受付　内科　担当 架空 一郎　再診"
      onSummary={over.onSummary ?? (() => undefined)}
      onDirtyChange={() => undefined}
      registerFlush={() => undefined}
    />,
  )
}

const wait = (ms: number) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('LU-3：遅れた応答・別の患者の応答を表示に使わない（HZ-007）', () => {
  it('LU3_一覧の応答の patientId・encounterId が開いた受付と違えば「読み込めませんでした」で、その検査を出さない', async () => {
    serve((url) => (url === '/api/encounters/e-1/lab-orders' ? list({ finalized: [finalizedOrder({ items: [item(1, test('ZL0099', '別人の架空検査', 'blood'))] })] }, 'e-1', 'p-2') : undefined))
    show()
    expect(await screen.findByText(/検査の指示を読み込めませんでした/)).toBeTruthy()
    expect(screen.queryByText(/別人の架空検査/)).toBeNull()
    cleanup()
    serve((url) => (url === '/api/encounters/e-1/lab-orders' ? list({ due: [dueOrder({ items: [item(1, test('ZL0099', '別の受付の架空検査', 'blood'))] })] }, 'e-9', 'p-1') : undefined))
    show()
    expect(await screen.findByText(/検査の指示を読み込めませんでした/)).toBeTruthy()
    expect(screen.queryByText(/別の受付の架空検査/)).toBeNull()
    // 照らせなかった応答の前の受付の指示には［取消にする］を出さない（6.1）
    expect(screen.queryByRole('button', { name: '取消にする' })).toBeNull()
  })

  it('LU3_P1 の一覧・セットの応答を遅らせ、P1 の面を閉じて P1′ を開いた後に返しても、P1′ の面に P1 の検査が出ない', async () => {
    let releaseP1: (() => void) | null = null
    serve((url) => {
      if (url === '/api/encounters/e-1/lab-orders')
        return new Promise<Response>((resolve) => {
          releaseP1 = () => resolve(list({ finalized: [finalizedOrder({ items: [item(1, test('ZL0098', 'P1の架空検査', 'blood'))] })] }))
        })
      if (url === '/api/encounters/e-2/lab-orders') return list({}, 'e-2', 'p-2')
      return undefined
    })
    show()
    cleanup() // 帯2で別の患者を開くと画面X ごと閉じる
    serve((url) => (url === '/api/encounters/e-2/lab-orders' ? list({}, 'e-2', 'p-2') : undefined))
    show({ patient: taro2, encounterId: 'e-2' })
    expect(await screen.findByText('この受付の検査の指示はまだありません')).toBeTruthy()
    await act(async () => {
      releaseP1?.()
      await new Promise((r) => setTimeout(r, 50))
    })
    expect(screen.queryByText(/P1の架空検査/)).toBeNull()
  })

  it('LU3_検査の検索の古い応答が後から届いても、後から打った検索の候補を上書きしない', async () => {
    let releaseOld: (() => void) | null = null
    serve((url, method) => {
      if (url === '/api/encounters/e-1/lab-orders' && method === 'GET') return list({ myDrafts: [draft()] })
      if (url.startsWith('/api/order-masters/lab-tests?q=%E5%8F%A4')) {
        return new Promise<Response>((resolve) => {
          releaseOld = () => resolve(json({ items: [test('ZL0097', '古い候補の架空検査', 'blood')] }))
        })
      }
      if (url.startsWith('/api/order-masters/lab-tests?q=%E6%96%B0')) return json({ items: [test('ZL0096', '新しい候補の架空検査', 'blood')] })
      return undefined
    })
    show()
    const box = await screen.findByRole('combobox', { name: '検査を足す' })
    fireEvent.change(box, { target: { value: '古' } })
    await wait(300)
    fireEvent.change(box, { target: { value: '新' } })
    expect(await screen.findByRole('option', { name: /新しい候補の架空検査/ })).toBeTruthy()
    await act(async () => {
      releaseOld?.()
      await new Promise((r) => setTimeout(r, 50))
    })
    expect(screen.queryByRole('option', { name: /古い候補の架空検査/ })).toBeNull()
  })

  it('LU6_開き直したとき、読み込みの間は前の患者の検査を出さない（読み込み中の文だけ）', async () => {
    serve((url) => (url === '/api/encounters/e-1/lab-orders' ? list({ finalized: [finalizedOrder()] }) : undefined))
    show()
    expect(await screen.findByText(/院内\s指示済み/)).toBeTruthy()
    cleanup()
    serve((url) => (url === '/api/encounters/e-2/lab-orders' ? new Promise<Response>(() => undefined) : undefined))
    show({ patient: taro2, encounterId: 'e-2' })
    expect(screen.getByText('検査の指示を読み込んでいます…')).toBeTruthy()
    expect(screen.queryByText(/尿一般/)).toBeNull()
  })
})

describe('LU-1・既定を置かない（4.4）・確定を押せなくする条件（4.5）', () => {
  it('LU1_REQ-410-2：新しい下書きは検査の日・外注院内が選ばれておらず、保存の本文に timing・destination が入らず、本文の患者・受付は開いた受付の値', async () => {
    let drafts: unknown[] = []
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/lab-orders' && method === 'GET') return list({ myDrafts: drafts })
      if (url === '/api/encounters/e-1/lab-orders' && method === 'POST') {
        drafts = [draft()]
        return json({ labOrderId: 'lo-2', revision: 1 }, 201)
      }
      if (url === '/api/lab-orders/lo-2/draft' && method === 'PUT') return json({ revision: 2, lastDraftedAt: '2026-12-04T01:31:00Z', complete: false, availability: [] })
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '新しい検査の指示を書く' }))
    const box = await screen.findByRole('combobox', { name: '検査を足す' })
    const post = calls.find((c) => c.method === 'POST')
    expect(post?.url).toBe('/api/encounters/e-1/lab-orders')
    expect(post?.body?.patientId).toBe('p-1')
    for (const r of screen.getAllByRole('radio')) expect((r as HTMLInputElement).checked).toBe(false)
    expect(screen.getByText(/確定できない理由：検査が1つもありません／検査の日を選んでいません／外注か院内かを選んでいません/)).toBeTruthy()
    expect(screen.getByRole('button', { name: '内容を確かめて確定する' }).hasAttribute('disabled')).toBe(true)

    fireEvent.change(box, { target: { value: 'h' } })
    fireEvent.keyDown(await screen.findByRole('combobox', { name: '検査を足す' }), { key: 'ArrowDown' })
    await screen.findByRole('option', { name: /HbA1c/ })
    fireEvent.keyDown(box, { key: 'ArrowUp' })
    fireEvent.keyDown(box, { key: 'Enter' })
    // 選ぶと行の最後に足し、検索の欄を空にする
    expect(await screen.findByRole('cell', { name: 'HbA1c' })).toBeTruthy()
    expect((box as HTMLInputElement).value).toBe('')
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await wait(50)
    const put = calls.find((c) => c.method === 'PUT')
    expect(put?.body).toEqual({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: 1, items: [{ itemNo: 1, testReleaseId: 'rel-1', testCode: 'ZL0001' }] })
    expect(screen.getByRole('button', { name: '内容を確かめて確定する' }).hasAttribute('disabled')).toBe(true)
  })

  it('REQ-410-2・UI-7-6（lab-orders-ui.md 2.2）：［新しい検査の指示を書く］の後、フォーカスは新しい下書きの「検査を足す」の欄にある。フォーカスのある所をもう一度押しても、2つ目の下書きは作られない', async () => {
    const drafts: unknown[] = []
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/lab-orders' && method === 'GET') return list({ myDrafts: [...drafts] })
      if (url === '/api/encounters/e-1/lab-orders' && method === 'POST') {
        const labOrderId = `lo-${drafts.length + 2}`
        drafts.push(draft({ labOrderId }))
        return json({ labOrderId, revision: 1 }, 201)
      }
      return undefined
    })
    show()
    const start = await screen.findByRole('button', { name: '新しい検査の指示を書く' })
    start.focus()
    fireEvent.click(start)
    const box = await screen.findByRole('combobox', { name: '検査を足す' })
    await waitFor(() => expect(document.activeElement).toBe(box))
    fireEvent.click(document.activeElement!)
    await wait(50)
    expect(calls.filter((c) => c.method === 'POST')).toHaveLength(1)
    expect(screen.getAllByRole('combobox', { name: '検査を足す' })).toHaveLength(1)
  })

  it('REQ-410-2：同じ検査を二度選ぶと足さずに「既に入っています」。「日付を決める」で日付が空なら確定できず理由が出る', async () => {
    serve((url, method) => (url === '/api/encounters/e-1/lab-orders' && method === 'GET' ? list({ myDrafts: [draft({ items: [item(1, hba1c)] })] }) : undefined))
    show()
    const box = await screen.findByRole('combobox', { name: '検査を足す' })
    fireEvent.change(box, { target: { value: 'h' } })
    fireEvent.click(await screen.findByRole('option', { name: /HbA1c/ }))
    expect(await screen.findByText('HbA1c は既に入っています（行1）')).toBeTruthy()
    expect(screen.getAllByRole('cell', { name: 'HbA1c' })).toHaveLength(1)
    fireEvent.click(screen.getByRole('radio', { name: '日付を決める' }))
    fireEvent.click(screen.getByRole('radio', { name: '外注' }))
    expect(screen.getByText(/確定できない理由：日付を入れていません/)).toBeTruthy()
    expect(screen.getByText(/指示の日（2026\/12\/04）より後の日を入れてください/)).toBeTruthy()
  })

  it('LU4：保存で 409 lab-order-context-mismatch を受けたら、カードを読むだけにして文を出し、時間が経っても保存の要求を出さない', async () => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/lab-orders' && method === 'GET') return list({ myDrafts: [draft({ items: [item(1, hba1c)] })] })
      if (url === '/api/lab-orders/lo-2/draft') return problem(409, 'lab-order-context-mismatch')
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('radio', { name: '当日' }))
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    expect(await screen.findByText(/この画面は、開いている患者・受付と合いません。保存していません。受付一覧から開き直してください/)).toBeTruthy()
    expect((screen.getByRole('radio', { name: '当日' }) as HTMLInputElement).checked).toBe(true) // 入力は残す
    expect(screen.getByRole('radio', { name: '院内' }).hasAttribute('disabled')).toBe(true)
    await wait(3500)
    expect(calls.filter((c) => c.method === 'PUT')).toHaveLength(1)
  })
})

describe('セットの展開（4.3。REQ-410 の1）', () => {
  it('REQ-410-1：使えない・版にない項目は足さず、名前（なければ符号）と理由を知らせに出す。既に入っている検査も知らせる。知らせは保存の後も残る', async () => {
    const sets = [
      {
        setId: 'set-1',
        name: '糖尿病定期',
        displayOrder: 1,
        active: true,
        items: [
          { code: 'ZL0001', releaseId: 'rel-1', name: 'HbA1c', specimen: 'blood', availability: 'ok' },
          { code: 'ZL0002', releaseId: 'rel-1', name: '空腹時血糖', specimen: 'blood', availability: 'ok' },
          { code: 'ZL0003', releaseId: 'rel-1', name: '尿一般', specimen: 'urine', availability: 'unavailable' },
          { code: 'ZL0099', releaseId: null, name: null, specimen: null, availability: 'not-in-release' },
        ],
      },
    ]
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/lab-orders' && method === 'GET') return list({ myDrafts: [draft({ items: [item(1, hba1c)] })] })
      if (url === '/api/lab-orders/lo-2/draft') return json({ revision: 2, lastDraftedAt: '2026-12-04T01:31:00Z', complete: false, availability: [] })
      return undefined
    }, sets)
    show()
    const select = await screen.findByRole('combobox', { name: /セットから足す/ })
    expect(within(select).getByRole('option', { name: '糖尿病定期（4項目。うち今は使えない 2）' })).toBeTruthy()
    fireEvent.change(select, { target: { value: 'set-1' } })
    fireEvent.click(screen.getByRole('button', { name: 'セットを足す' }))
    const note = await screen.findByText(/セット「糖尿病定期」から 1件を足しました。/)
    expect(note.textContent).toContain('今の検査マスタで使えないため足していません：尿一般')
    expect(note.textContent).toContain('今の検査マスタにないため足していません：符号 ZL0099')
    expect(note.textContent).toContain('既に入っているため足していません：HbA1c')
    expect(screen.getAllByRole('cell', { name: /^(HbA1c|空腹時血糖|尿一般)$/ }).map((c) => c.textContent)).toEqual(['HbA1c', '空腹時血糖'])
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await wait(50)
    expect(calls.filter((c) => c.method === 'PUT')).toHaveLength(1)
    expect(screen.getByText(/セット「糖尿病定期」から 1件を足しました。/)).toBeTruthy()
  })
})

describe('確定（5節。LU-5、REQ-410 の3）', () => {
  it('LU5_REQ-410-3：確かめの画面に対象の患者と受付・どこに出るかの文・検査と版を出し、確定の expectedRevision は開いたときの読み。Enter を続けて押しても確定しない', async () => {
    const ready = draft({ revision: 3, timing: 'next_visit', destination: 'outside', complete: true, items: [item(1, hba1c), item(2, fpg)] })
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/lab-orders' && method === 'GET') return list({ myDrafts: [ready] })
      if (url === '/api/lab-orders/lo-2/finalize') return json({ labOrderId: 'lo-2', versionId: 'lv-2', finalizedAt: '2026-12-04T01:40:00Z' })
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '内容を確かめて確定する' }))
    const dialog = await screen.findByRole('dialog', { name: '検査の指示を確定する' })
    expect(dialog.querySelector('[data-part="dialog-patient"]')!.textContent).toMatch(/^対象の患者\s*架空\s太郎（カクウ\sタロウ）\s*患者ID 0012340\s*1980\/01\/01（満46歳）\s*男$/)
    expect(dialog.textContent).toContain('本日 09:02 受付　内科　担当 架空 一郎　再診')
    expect(dialog.textContent).toContain('この患者の次の受診日（2026/12/04 より後の最初の受付）に「本日の検査あり」と出ます')
    expect(dialog.textContent).toContain('血液：HbA1c（ZL0001）、空腹時血糖（ZL0002）')
    expect(dialog.textContent).toContain('一覧：ZERO架空マスタ 検査 2026.12.1')
    expect(within(dialog).getByRole('region', { name: '確定する検査の指示の内容' }).tabIndex).toBe(0) // UI-7-1：スクロールする中身に Tab で入れる
    fireEvent.keyDown(document.activeElement ?? dialog, { key: 'Enter' })
    fireEvent.keyDown(document.activeElement ?? dialog, { key: 'Enter' })
    await wait(50)
    expect(calls.filter((c) => c.url.endsWith('/finalize'))).toHaveLength(0)
    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    expect(await screen.findByText(/検査の指示を確定しました（10:40）。次回の受診時の受付/)).toBeTruthy()
    const fin = calls.find((c) => c.url.endsWith('/finalize'))
    expect(fin?.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: 3 })
  })
})

describe('取消（6節・6.1。REQ-410 の3）', () => {
  it('取消_区分と理由が揃うまで押せない。「当日」の取消は古い表示の文を出し、「取り違え」のときだけ出し直しの文を出す。取消の後の知らせにも残る', async () => {
    let cancelled = false
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/lab-orders' && method === 'GET') return cancelled ? list() : list({ finalized: [finalizedOrder()] })
      if (url === '/api/lab-orders/lo-9/cancel') {
        cancelled = true
        return json({ labOrderId: 'lo-9', cancelledAt: '2026-12-04T02:02:00Z' })
      }
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '検査の指示を取消にする' })
    const send = within(dialog).getByRole('button', { name: '取消にする' })
    expect(send.hasAttribute('disabled')).toBe(true)
    expect(within(dialog).getByText(/看護師の画面（本日の検査）と受付一覧は、読み直すまで前の内容のままです/)).toBeTruthy()
    expect(within(dialog).getByText(/取り違えた相手の患者の氏名・患者IDを書かないでください/)).toBeTruthy()
    fireEvent.click(within(dialog).getByRole('radio', { name: 'その他' }))
    expect(within(dialog).queryByText(/正しい患者への検査の指示は、まだ出ていません/)).toBeNull()
    fireEvent.click(within(dialog).getByRole('radio', { name: /取り違え/ }))
    expect(within(dialog).getByText(/ZERO の外で控え、次の受診のときに出してください/)).toBeTruthy()
    expect(send.hasAttribute('disabled')).toBe(true)
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '別の受付に出した（試験）' } })
    expect(send.hasAttribute('disabled')).toBe(false)
    fireEvent.click(send)
    expect(await screen.findByText(/検査の指示を取消しました（11:02）。/)).toBeTruthy()
    expect(screen.getByText(/看護師の画面（本日の検査）と受付一覧は、読み直すまで前の内容のままです/)).toBeTruthy()
    expect(screen.getByText(/今の ZERO には、その患者の次の受診に向けて指示を出す方法がありません/)).toBeTruthy()
    expect(calls.find((c) => c.url.endsWith('/cancel'))?.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedVersionId: 'lv-9', cause: 'mixup' })
  })

  it('取消_「次回の受診時」の指示の取消では古い表示の文を出さない。指示した医師でなければ［取消にする］を出さず文を出す', async () => {
    serve((url) =>
      url === '/api/encounters/e-1/lab-orders'
        ? list({ finalized: [finalizedOrder({ timing: 'next_visit' }), finalizedOrder({ labOrderId: 'lo-8', versionId: 'lv-8', author: other, authoredByMe: false })] })
        : undefined,
    )
    show()
    expect(await screen.findByText('取消できるのは指示した医師（架空 二郎）だけです')).toBeTruthy()
    const buttons = screen.getAllByRole('button', { name: '取消にする' })
    expect(buttons).toHaveLength(1)
    fireEvent.click(buttons[0])
    const dialog = await screen.findByRole('dialog', { name: '検査の指示を取消にする' })
    expect(within(dialog).queryByText(/読み直すまで前の内容のままです/)).toBeNull()
  })

  it('取消_request-id-reused では「取消しました」と出さない', async () => {
    serve((url) => {
      if (url === '/api/encounters/e-1/lab-orders') return list({ finalized: [finalizedOrder()] })
      if (url === '/api/lab-orders/lo-9/cancel') return problem(409, 'request-id-reused')
      return undefined
    })
    show()
    fireEvent.click(await screen.findByRole('button', { name: '取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '検査の指示を取消にする' })
    fireEvent.click(within(dialog).getByRole('radio', { name: 'その他' }))
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '試験の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    expect(await screen.findByText(/同じ操作が別の内容で送られています/)).toBeTruthy()
    expect(screen.queryByText(/取消しました/)).toBeNull()
  })

  it('6.1：前の受付の指示の取消は patientId に開いた患者、encounterId に応答の orderEncounterId、expectedVersionId に応答の versionId。画面L4 に前の受付の日付を出し、取消の後は行が消えて文と古い表示の文が残り、タブの「本日」が減る', async () => {
    let cancelled = false
    const summaries: LabSummary[] = []
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/lab-orders' && method === 'GET') return cancelled ? list() : list({ due: [dueOrder()] })
      if (url === '/api/lab-orders/lo-1/cancel') {
        cancelled = true
        return json({ labOrderId: 'lo-1', cancelledAt: '2026-12-04T02:02:00Z' })
      }
      return undefined
    })
    show({ onSummary: (s) => summaries.push(s) })
    // 「確定」は共通の札（別の要素）なので、行の文字を続けて読む（#821）
    const dueLine = (await screen.findByText(/^指示の日 2026\/11\/06（金）/)).textContent
    expect(dueLine).toMatch(/^指示の日 2026\/11\/06（金）\s架空 一郎\s確定\s次回の受診時\s外注\s指示済み$/)
    expect(screen.getByText('血液：HbA1c、空腹時血糖')).toBeTruthy()
    // タブの件数はパネルの effect（描画の後に走る）から届く。findBy* は DOM が変わった時点で終わり、effect はその後の
    // 別のタスクで走ることがあるので、描画の直後に読まず待って確かめる（CI で 'loading' を読んで落ちた。#657・#715）
    await waitFor(() => expect(summaries.at(-1)).toMatchObject({ kind: 'ok', due: 1 }))
    fireEvent.click(screen.getByRole('button', { name: '取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '検査の指示を取消にする' })
    expect(within(dialog).getByText('指示を出した受付：2026/11/06（金）（前の受付。今日の受付ではありません）')).toBeTruthy()
    expect(within(dialog).getByText(/読み直すまで前の内容のままです/)).toBeTruthy()
    fireEvent.click(within(dialog).getByRole('radio', { name: 'その他' }))
    expect(within(dialog).queryByText(/正しい患者への検査の指示は、まだ出ていません/)).toBeNull()
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '試験の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    expect(await screen.findByText('2026/11/06（金）の受付で出した検査の指示を取消しました（11:02）。この受付の「本日の検査あり」には出なくなりました。')).toBeTruthy()
    expect(screen.getByText(/看護師の画面（本日の検査）と受付一覧は、読み直すまで前の内容のままです/)).toBeTruthy()
    // 取消の知らせは応答のすぐ後に出し、一覧はその後の読み直しで変わる（別の描画になりうる）ので、読み直しの結果は待って確かめる（#715）
    expect(await screen.findByText('この受付に当たる、前の受付で出した検査の指示はありません')).toBeTruthy()
    expect(screen.queryByText(/指示の日 2026\/11\/06（金）/)).toBeNull()
    await waitFor(() => expect(summaries.at(-1)).toMatchObject({ kind: 'ok', due: 0 }))
    expect(calls.find((c) => c.url.endsWith('/cancel'))?.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-old', expectedVersionId: 'lv-1', cause: 'other' })
  })
})

describe('段L5：本日の検査（9節。LU-7、REQ-410 の5）', () => {
  it('LU7_REQ-410-5：見出しに開いている患者を書き、受付からだけ読み、指示の日と指示した医師・検体ごとの検査を古い順に出す', async () => {
    const calls = serve((url) =>
      url === '/api/encounters/e-1/lab-orders/due'
        ? json({
            encounterId: 'e-1',
            patientId: 'p-1',
            items: [dueOrder({ labOrderId: 'lo-3', orderedOn: '2026-11-20', finalizedAt: '2026-11-20T01:00:00Z', items: [item(1, urine)] }), dueOrder()],
          })
        : undefined,
    )
    render(<LabDueStage encounterId="e-1" patient={taro} />)
    const heading = await screen.findByRole('heading', { name: /本日の検査（この受付に当たる検査の指示 2件）　対象：患者ID 0012340　架空　太郎/ })
    expect(heading).toBeTruthy()
    const items = screen.getAllByRole('listitem').map((li) => li.textContent)
    expect(items[0]).toContain('指示の日 2026/11/06（金）　架空 一郎 医師')
    expect(items[0]).toContain('血液：HbA1c、空腹時血糖')
    expect(items[1]).toContain('指示の日 2026/11/20（金）')
    expect(items[1]).toContain('尿：尿一般')
    expect(calls.every((c) => !c.url.includes('patientId'))).toBe(true)
  })

  it('#1601 VD-6-5：読み込み中と0件は見出しの件数を出さずに文で示し、［読み直す］と対象の患者を残す', async () => {
    serve((url) => (url === '/api/encounters/e-1/lab-orders/due' ? json({ encounterId: 'e-1', patientId: 'p-1', items: [] }) : undefined))
    render(<LabDueStage encounterId="e-1" patient={taro} />)
    expect(screen.getByRole('status').textContent).toBe('本日の検査を読み込んでいます…')
    expect(screen.getByRole('button', { name: '読み直す' })).toBeTruthy()
    expect(await screen.findByText('この受付に当たる検査の指示はありません')).toBeTruthy()
    const heading = screen.getByRole('heading', { name: /^本日の検査　対象：患者ID 0012340　架空　太郎　\d\d:\d\d 時点$/ })
    expect(heading.textContent).not.toContain('件')
    expect(screen.queryByRole('status')).toBeNull()
    expect(screen.getByRole('button', { name: '読み直す' })).toBeTruthy()
  })

  it('REQ-410-5：0件と読み込みの失敗を別の文で出す。応答の患者が違えば失敗として扱い、中身を出さない', async () => {
    serve((url) => (url === '/api/encounters/e-1/lab-orders/due' ? json({ encounterId: 'e-1', patientId: 'p-1', items: [] }) : undefined))
    render(<LabDueStage encounterId="e-1" patient={taro} />)
    expect(await screen.findByText('この受付に当たる検査の指示はありません')).toBeTruthy()
    cleanup()
    serve((url) => (url === '/api/encounters/e-1/lab-orders/due' ? json({ encounterId: 'e-1', patientId: 'p-2', items: [dueOrder()] }) : undefined))
    render(<LabDueStage encounterId="e-1" patient={taro} />)
    expect(await screen.findByText(/本日の検査を読み込めませんでした（検査がないという意味ではありません）/)).toBeTruthy()
    expect(screen.queryByText(/HbA1c/)).toBeNull()
    expect(screen.queryByText('この受付に当たる検査の指示はありません')).toBeNull()
  })
})

describe('#545 14.8・PR #924 の臨床安全の S1：記録を確定した後の受付の案内は、［状態を戻す］が押せる形で出ているときだけ［状態を戻す］へ向ける', () => {
  const showFinished = (status: 'examination_finished' | 'awaiting_billing', revertable: boolean) =>
    render(
      <LabOrderPanel
        encounterId="e-1"
        patient={taro}
        encounterStatus={status}
        serviceDate="2026-12-04"
        encounterLine="本日 09:02 受付　内科　担当 架空 一郎　再診"
        onSummary={() => undefined}
        onDirtyChange={() => undefined}
        registerFlush={() => undefined}
        revertable={revertable}
      />,
    )
  const toRevert = '足すときは、見出しの［状態を戻す］で受付を「診察中」に戻してください。'
  const correctionWay = 'この受付は状態を戻せないため、直すときは、記録・処方の訂正と、会計連携の訂正の送信で行います。'

  it('今日の「診察終了」で戻せる受付（revertable）：［状態を戻す］で「診察中」に戻すよう案内する', async () => {
    serve((url) => (url === '/api/encounters/e-1/lab-orders' ? list() : undefined))
    showFinished('examination_finished', true)
    expect(await screen.findByText(/記録を確定した後の受付には検査の指示を足せません/)).toBeTruthy()
    expect(document.body.textContent).toContain(toRevert)
    expect(document.body.textContent).not.toContain(correctionWay)
  })

  it('「診察終了」でも戻せない受付：［状態を戻す］へ案内せず、訂正の道を示す', async () => {
    serve((url) => (url === '/api/encounters/e-1/lab-orders' ? list() : undefined))
    showFinished('examination_finished', false)
    expect(await screen.findByText(/記録を確定した後の受付には検査の指示を足せません/)).toBeTruthy()
    expect(document.body.textContent).toContain(correctionWay)
    expect(document.body.textContent).not.toContain('［状態を戻す］')
  })

  it('「会計待ち」の受付：［状態を戻す］へ案内せず、訂正の道を示す', async () => {
    serve((url) => (url === '/api/encounters/e-1/lab-orders' ? list() : undefined))
    showFinished('awaiting_billing', false)
    expect(await screen.findByText(/記録を確定した後の受付には検査の指示を足せません/)).toBeTruthy()
    expect(document.body.textContent).toContain(correctionWay)
    expect(document.body.textContent).not.toContain('［状態を戻す］')
  })
})

describe('#777：検査の日付は文字の欄（UW-4-7）', () => {
  it('読めない日付は保存を送らず、保存した日付を消さない。「確定できない理由」に出し、読める形に直すと YYYY-MM-DD で送る', async () => {
    const calls = serve((url, method) => {
      if (url === '/api/encounters/e-1/lab-orders' && method === 'GET') return list({ myDrafts: [draft({ items: [item(1, hba1c)], timing: 'date', scheduledOn: '2026-12-20', destination: 'outside', complete: true })] })
      if (url === '/api/lab-orders/lo-2/draft' && method === 'PUT') return json({ revision: 2, lastDraftedAt: '2026-12-04T01:31:00Z', complete: true, availability: [] })
      return undefined
    })
    show()
    const day = await screen.findByLabelText<HTMLInputElement>('検査の日付')
    expect([day.type, day.value]).toEqual(['text', '2026/12/20'])
    fireEvent.change(day, { target: { value: '2026/12' } })
    fireEvent.blur(day)
    expect(screen.getByText('検査の日付は 2026/12/15 の形で入れてください。')).toBeTruthy()
    expect(screen.getByText(/確定できない理由：検査の日付は 2026\/12\/15 の形で入れてください/)).toBeTruthy()
    expect(screen.getByRole('button', { name: '内容を確かめて確定する' }).hasAttribute('disabled')).toBe(true)
    expect(screen.getByText('保存していない変更があります')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    fireEvent.keyDown(day, { key: 'Enter' })
    await wait(3500) // 自動の保存の間も送らない
    expect(calls.filter((c) => c.method === 'PUT')).toEqual([])
    fireEvent.change(day, { target: { value: '２０２６１２２４' } })
    fireEvent.blur(day)
    await wait(50)
    expect(day.value).toBe('2026/12/24')
    expect(calls.filter((c) => c.method === 'PUT').map((c) => c.body?.scheduledOn)).toEqual(['2026-12-24'])
  }, 10_000)
})
