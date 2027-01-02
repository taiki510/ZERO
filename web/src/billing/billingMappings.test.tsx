// 会計連携の診療科・医師の対応づけ（#1641）の画面の試験。職員・診療科はすべて架空。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PatientsEnvContext } from '../patients/env'
import { BillingSettingsScreen } from './BillingSettingsScreen'

type Linked = { code: string } | null
type Doctor = { staffId: string; displayName: string; userId: string; usageStatus: string; isPhysician: boolean; link: Linked }
type Department = { departmentId: string; name: string; active: boolean; link: Linked }
type Sent = { path: string; body: Record<string, unknown> }

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, errors?: Record<string, string[]>) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, errors }, status)
const dep = (departmentId: string, name: string, code: string | null = null, active = true): Department => ({ departmentId, name, active, link: code === null ? null : { code } })
const doc = (staffId: string, userId: string, code: string | null = null, usageStatus = 'active', isPhysician = true): Doctor => ({
  staffId, displayName: '架空 太郎', userId, usageStatus, isPhysician, link: code === null ? null : { code },
})
const linkJson = (link: Linked, key: string) => (link === null ? null : { [key]: link.code, linkedAt: '2027-01-02T01:00:00+00:00', linkedBy: { staffId: 's-9', displayName: '架空 管理者' } })

/** 偽のサーバー。answer が返す応答があれば、書き込みにはそれを使う。 */
function serve(start: { departments: Department[]; physicians?: Doctor[] }, answer: (sent: Sent) => Response | 'lost' | undefined = () => undefined) {
  const server = { departments: start.departments, physicians: start.physicians ?? [], sent: [] as Sent[], reads: 0, readFails: false }
  vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    if (url === '/api/billing/settings') return reply({ receiptVisitOwner: 'zero', receiptVisitOwnerRevision: 1 })
    if (url === '/api/billing/mappings') {
      server.reads += 1
      if (server.readFails) return reply({}, 500)
      return reply({
        departments: server.departments.map((d) => ({ ...d, link: linkJson(d.link, 'receiptDepartmentCode') })),
        physicians: server.physicians.map((p) => ({ ...p, link: linkJson(p.link, 'receiptPhysicianCode') })),
      })
    }
    if (method !== 'POST' || !url.endsWith('-links')) return reply({ token: 'test', headerName: 'X-Test' })
    const sent = { path: url, body: JSON.parse(String(init?.body)) as Record<string, unknown> }
    server.sent.push(sent)
    const other = answer(sent)
    if (other === 'lost') throw new TypeError('lost')
    if (other !== undefined) return other
    server.departments = server.departments.map((d) => (d.departmentId === sent.body.departmentId ? { ...d, link: { code: String(sent.body.receiptDepartmentCode) } } : d))
    server.physicians = server.physicians.map((p) => (p.staffId === sent.body.staffId ? { ...p, link: { code: String(sent.body.receiptPhysicianCode) } } : p))
    return reply({}, 201)
  })
  return server
}

const env = { onUnauthorized: () => undefined, onForbidden: vi.fn() }
const dirty = vi.fn()
const show = (canMap = true) =>
  render(
    <PatientsEnvContext.Provider value={env}>
      <BillingSettingsScreen canUpdate canMap={canMap} onDirtyChange={dirty} />
    </PatientsEnvContext.Provider>,
  )
const open = async (name: string, verb: '対応づける' | '変える') => {
  fireEvent.click(await screen.findByRole('button', { name: `「${name}」を${verb}` }))
  return screen.getByRole('group', { name: `「${name}」の対応` })
}
const type = (scope: HTMLElement, label: string, value: string) => fireEvent.change(within(scope).getByRole('textbox', { name: new RegExp(`^${label}`) }), { target: { value } })
const saveButton = () => screen.getByRole('button', { name: '保存する' }) as HTMLButtonElement
const save = () => fireEvent.click(saveButton())

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  env.onForbidden.mockClear()
  dirty.mockClear()
})

describe('#1641 会計連携の診療科・医師の対応づけ', () => {
  it('対応のない件数は使う診療科と有効な医師で数える。使わない診療科・停止の医師も行に出て、職種なしの職員にはボタンがない', async () => {
    serve({
      departments: [dep('d-1', '内科', '01'), dep('d-2', '糖尿病内科'), dep('d-3', '皮膚科', null, false)],
      physicians: [doc('s-1', 'doctor01'), doc('s-2', 'doctor02'), doc('s-3', 'doctor03', null, 'suspended'), doc('s-4', 'doctor04', '4', 'active', false)],
    })
    show()
    await screen.findByText('対応のない診療科が1件、医師が2件あります。対応づけるまで、その受付は会計連携で送れません。')
    expect(screen.getByRole('button', { name: '「皮膚科」を対応づける' })).toBeTruthy()
    expect(screen.getByRole('button', { name: '「内科」を変える' })).toBeTruthy()
    // 同じ氏名の2人は利用者ID で見分ける
    expect(screen.getByRole('button', { name: '「架空 太郎（利用者ID doctor01）」を対応づける' })).toBeTruthy()
    expect(screen.getByRole('button', { name: '「架空 太郎（利用者ID doctor02）」を対応づける' })).toBeTruthy()
    const former = screen.getByRole('rowheader', { name: '架空 太郎（利用者ID doctor04）' }).closest('tr')!
    expect(within(former).getByText('医師の職種なし')).toBeTruthy()
    expect(within(former).queryByRole('button')).toBeNull()
  })

  it('権限がないときは対応のカードを出さず、API も呼ばない', async () => {
    const server = serve({ departments: [dep('d-1', '内科')] })
    show(false)
    await screen.findByRole('heading', { name: 'レセコンの受付の持ち主' })
    expect(screen.queryByText('診療科の対応')).toBeNull()
    expect(server.reads).toBe(0)
  })

  it('最初の対応づけ：コードの誤りは欄の下に出し、注意で送る相手とコードを見せ、Enter で保存する（今のコードは null、理由なし）', async () => {
    const server = serve({ departments: [dep('d-2', '糖尿病内科')] })
    show()
    const edit = await open('糖尿病内科', '対応づける')
    expect(document.activeElement).toBe(within(edit).getByRole('textbox', { name: 'レセコンの診療科コード' }))
    expect(saveButton().disabled).toBe(true)
    type(edit, 'レセコンの診療科コード', '０２')
    expect(within(edit).getByText('半角の英数字1〜10文字で入れてください（例：01）')).toBeTruthy()
    expect(saveButton().disabled).toBe(true)
    type(edit, 'レセコンの診療科コード', ' 02 ')
    expect(within(edit).getByText('「糖尿病内科」の受付を、レセコンの診療科コード「02」で送ります。レセコンで、このコードが同じ診療科であることを確かめてください。')).toBeTruthy()
    await waitFor(() => expect(dirty).toHaveBeenLastCalledWith(true))
    fireEvent.submit(edit.querySelector('form')!)
    await screen.findByText('「糖尿病内科」をレセコンの診療科コード「02」に対応づけました。')
    expect(server.sent).toEqual([{ path: '/api/billing/department-links', body: { departmentId: 'd-2', receiptDepartmentCode: '02', reason: null, expectedReceiptCode: null } }])
    expect(screen.queryByRole('group', { name: '「糖尿病内科」の対応' })).toBeNull()
    await waitFor(() => expect(dirty).toHaveBeenLastCalledWith(false))
  })

  it('医師の付け替え：今のコードと理由が要り、見ていた今のコードを一緒に送る', async () => {
    const server = serve({ departments: [], physicians: [doc('s-1', 'doctor01', '10001')] })
    show()
    const edit = await open('架空 太郎（利用者ID doctor01）', '変える')
    expect(within(edit).getByText('今のコード：10001')).toBeTruthy()
    type(edit, 'レセコンの医師コード', '10002')
    expect(saveButton().disabled).toBe(true)
    expect(within(edit).getByText('変える理由を入れると押せます。')).toBeTruthy()
    type(edit, '変える理由', '架空の理由')
    expect(within(edit).getByText(/これから送る受付は、新しいコード「10002」で送ります（前は「10001」）。/)).toBeTruthy()
    save()
    await screen.findByText(/をレセコンの医師コード「10002」に対応づけました。/)
    expect(server.sent).toEqual([{ path: '/api/billing/physician-links', body: { staffId: 's-1', receiptPhysicianCode: '10002', reason: '架空の理由', expectedReceiptCode: '10001' } }])
  })

  it('別の管理者が先に変えていた（409）ときは、入力を残して今のコードを替え、次の保存は新しい今のコードを送る', async () => {
    let first = true
    const server = serve({ departments: [dep('d-1', '内科', '01')] }, () => {
      if (!first) return undefined
      first = false
      server.departments = [dep('d-1', '内科', '03')]
      return problem(409, 'department-link-changed')
    })
    show()
    const edit = await open('内科', '変える')
    type(edit, 'レセコンの診療科コード', '05')
    type(edit, '変える理由', '架空の理由')
    save()
    await screen.findByText('ほかの変更が先に保存されています。保存していません。')
    expect(screen.getByText('今のコードは「03」です。')).toBeTruthy()
    expect(screen.getByText('今のコード：03')).toBeTruthy()
    expect(screen.getByDisplayValue('05')).toBeTruthy()
    save()
    await screen.findByText(/に対応づけました。/)
    expect(server.sent.map((s) => s.body.expectedReceiptCode)).toEqual(['01', '03'])
  })

  it('ほかの診療科が使っているコード（409）は、相手の名前を出して保存していないと言う', async () => {
    serve({ departments: [dep('d-1', '内科', '01'), dep('d-2', '糖尿病内科')] }, () => problem(409, 'receipt-department-code-in-use'))
    show()
    type(await open('糖尿病内科', '対応づける'), 'レセコンの診療科コード', '01')
    save()
    await screen.findByText(/コード「01」は「内科」に対応づいているので、保存していません。/)
    expect(screen.getByDisplayValue('01')).toBeTruthy()
  })

  it('応答がないときは読み直して今のコードを言い、送った値と同じなら欄を閉じる', async () => {
    const server = serve({ departments: [dep('d-1', '内科')] }, (sent) => {
      server.departments = [dep('d-1', '内科', String(sent.body.receiptDepartmentCode))]
      return 'lost'
    })
    show()
    type(await open('内科', '対応づける'), 'レセコンの診療科コード', '01')
    save()
    await screen.findByText('保存できたかどうか確かめられませんでした。')
    expect(screen.getByText('「内科」の今のコードは「01」です。入力した内容になっています。')).toBeTruthy()
    expect(screen.queryByRole('group', { name: '「内科」の対応' })).toBeNull()
  })

  it('応答がなく読み直しもできないときは、今のコードを「読み込めていません」と出して保存を止め、読めたら照らす', async () => {
    const server = serve({ departments: [dep('d-1', '内科', '01')] }, () => {
      server.readFails = true
      return 'lost'
    })
    show()
    const edit = await open('内科', '変える')
    type(edit, 'レセコンの診療科コード', '05')
    type(edit, '変える理由', '架空の理由')
    save()
    await screen.findByText('今のコード：読み込めていません')
    expect(saveButton().disabled).toBe(true)
    server.readFails = false
    fireEvent.click(within(edit).getByRole('button', { name: 'もう一度読み込む' }))
    await screen.findByText('今のコードは「01」です。')
    expect(saveButton().disabled).toBe(false)
  })

  it('欄の誤り（400）は欄の下に出してフォーカスを移す。403 はセッションを問い直す', async () => {
    let status = 400
    serve({ departments: [dep('d-1', '内科')] }, () => (status === 400 ? problem(400, 'validation', { receiptDepartmentCode: ['欄の誤りの文'] }) : problem(403, 'forbidden')))
    show()
    const edit = await open('内科', '対応づける')
    type(edit, 'レセコンの診療科コード', '01')
    save()
    await screen.findByText('欄の誤りの文')
    expect(document.activeElement).toBe(within(edit).getByRole('textbox', { name: 'レセコンの診療科コード' }))
    status = 403
    type(edit, 'レセコンの診療科コード', '02')
    save()
    await screen.findByText('この操作をする権限がありません。必要なら管理者に頼んでください。')
    expect(env.onForbidden).toHaveBeenCalled()
  })

  it('対応の読み込みに失敗しても持ち主のカードは残り、「対応がないのではありません」と出して読み直せる', async () => {
    const server = serve({ departments: [dep('d-1', '内科', '01')] })
    server.readFails = true
    show()
    await screen.findByText('診療科と医師の対応を読み込めませんでした（対応がないのではありません）。')
    expect(screen.getByRole('heading', { name: 'レセコンの受付の持ち主' })).toBeTruthy()
    server.readFails = false
    fireEvent.click(screen.getByRole('button', { name: 'もう一度読み込む' }))
    await screen.findByRole('button', { name: '「内科」を変える' })
  })

  it('409 の後の2回目の Enter・押しは送らない（知らせが出たままもう一度 409 になる場面も）', async () => {
    let n = 0
    const server = serve({ departments: [dep('d-1', '内科', '01')] }, () => {
      n += 1
      if (n > 2) return undefined
      server.departments = [dep('d-1', '内科', `0${n + 6}`)]
      return problem(409, 'department-link-changed')
    })
    let clock = 10_000
    const now = vi.spyOn(performance, 'now').mockImplementation(() => clock)
    show()
    const edit = await open('内科', '変える')
    type(edit, 'レセコンの診療科コード', '05')
    type(edit, '変える理由', '架空の理由')
    const reason = within(edit).getByRole('textbox', { name: /^変える理由/ })
    for (const [round, code] of ['07', '08'].entries()) {
      clock += 5_000
      // Enter で送る：欄にフォーカスがある
      reason.focus()
      fireEvent.submit(edit.querySelector('form')!)
      await screen.findByText(`今のコードは「${code}」です。`)
      await waitFor(() => expect(saveButton().disabled).toBe(false))
      // 2回目の Enter が欄に届かないよう、知らせへ移っている
      expect(document.activeElement?.textContent).toContain('ほかの変更が先に保存されています')
      clock += 300
      fireEvent.click(saveButton(), { detail: 2 })
      clock += 600
      fireEvent.click(saveButton(), { detail: 1 })
      expect(server.sent).toHaveLength(round + 1)
    }
    clock += 5_000
    fireEvent.click(saveButton(), { detail: 1 })
    await screen.findByText(/に対応づけました。/)
    expect(server.sent.map((s) => s.body.expectedReceiptCode)).toEqual(['01', '07', '08'])
    now.mockRestore()
  })

  it('応答がなく読み直しもできない間に入力を直したら、読めても欄と入力を残し、今のコードだけを言う', async () => {
    const server = serve({ departments: [dep('d-1', '内科', '01')] }, (sent) => {
      server.departments = [dep('d-1', '内科', String(sent.body.receiptDepartmentCode))]
      server.readFails = true
      return 'lost'
    })
    show()
    const edit = await open('内科', '変える')
    type(edit, 'レセコンの診療科コード', '05')
    type(edit, '変える理由', '架空の理由')
    save()
    await screen.findByText('今のコード：読み込めていません')
    type(edit, 'レセコンの診療科コード', '06')
    server.readFails = false
    const button = within(edit).getByRole('button', { name: 'もう一度読み込む' })
    button.focus()
    fireEvent.click(button)
    await screen.findByText('今のコードは「05」です。')
    expect(screen.queryByText(/入力した内容になっています/)).toBeNull()
    expect(screen.getByDisplayValue('06')).toBeTruthy()
    // 押したボタンは消えるので、知らせへ移る
    await waitFor(() => expect(document.activeElement?.textContent).toContain('今のコードは「05」です。'))
  })

  it('409 の後に読み直せず、［もう一度読み込む］で読めても、保存していない理由を言う', async () => {
    const server = serve({ departments: [dep('d-1', '内科', '01'), dep('d-2', '糖尿病内科')] }, () => {
      server.readFails = true
      return problem(409, 'receipt-department-code-in-use')
    })
    show()
    const edit = await open('糖尿病内科', '対応づける')
    type(edit, 'レセコンの診療科コード', '01')
    save()
    await screen.findByText('今のコード：読み込めていません')
    server.readFails = false
    fireEvent.click(within(edit).getByRole('button', { name: 'もう一度読み込む' }))
    await screen.findByText(/コード「01」は「内科」に対応づいているので、保存していません。/)
  })

  it('開いたときに読めず、［もう一度読み込む］で読めたら、フォーカスは見出しへ移る', async () => {
    const server = serve({ departments: [dep('d-1', '内科', '01')] })
    server.readFails = true
    show()
    await screen.findByText(/読み込めませんでした/)
    server.readFails = false
    const button = screen.getByRole('button', { name: 'もう一度読み込む' })
    button.focus()
    fireEvent.click(button)
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { name: '診療科の対応' })))
  })

  it('保存の後の読み直しに失敗し、上の［もう一度読み込む］で読めたら、フォーカスは見出しへ移る', async () => {
    const server = serve({ departments: [dep('d-1', '内科')] }, () => {
      server.readFails = true
      return reply({}, 201)
    })
    show()
    type(await open('内科', '対応づける'), 'レセコンの診療科コード', '01')
    save()
    await screen.findByText(/下は、古い表示です/)
    server.readFails = false
    const button = screen.getByRole('button', { name: 'もう一度読み込む' })
    button.focus()
    fireEvent.click(button)
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { name: '診療科の対応' })))
  })

  it('一覧の読みが 403 ならセッションを問い直す', async () => {
    vi.stubGlobal('fetch', async (input: RequestInfo | URL) =>
      String(input) === '/api/billing/mappings' ? problem(403, 'forbidden') : reply({ receiptVisitOwner: 'zero', receiptVisitOwnerRevision: 1 }),
    )
    show()
    await screen.findByText('この画面を使う権限がありません。必要なら管理者に頼んでください。')
    expect(env.onForbidden).toHaveBeenCalled()
  })

  it('画面が消えた後に届いた応答では、読み直さない', async () => {
    let release: (r: Response) => void = () => undefined
    const server = serve({ departments: [dep('d-1', '内科')] })
    const original = globalThis.fetch
    vi.stubGlobal('fetch', (input: RequestInfo | URL, init?: RequestInit) =>
      String(input).endsWith('-links') ? new Promise<Response>((resolve) => (release = resolve)) : original(input, init),
    )
    const view = show()
    type(await open('内科', '対応づける'), 'レセコンの診療科コード', '01')
    save()
    await screen.findByRole('button', { name: '保存しています…' })
    await waitFor(() => expect(server.reads).toBe(1))
    view.unmount()
    release(reply({}, 201))
    await new Promise((resolve) => setTimeout(resolve, 0))
    expect(server.reads).toBe(1)
  })
})
