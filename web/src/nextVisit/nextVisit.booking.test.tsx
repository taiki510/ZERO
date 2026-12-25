// 受付一覧の目安の印と帯（14.4）、目安から予約を作る段（14.5。HZ-550）、「次回の目安・予約なし」の一覧（14.6。HZ-551・HZ-552・HZ-554）。
// docs/specs/next-visit-guide.md。枠（Workspace）ごと偽の API で確かめる。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { clerk, dietitian, doctor, encounterDetail, encounterRow, fakeApi, guideRead, haruko, haruko2, json, nutrition, problem, serviceDate, setVersion, type Call } from './testkit'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const department = { id: 'dep-1', code: '01', name: '糖尿病内科' }
const summary = { guideId: 'g-1', versionNumber: 1, basis: 'weeks', intervalCount: 4, targetDate: '2027-01-09', hasMemo: true }
const p3 = { ...haruko, patientId: 'p-3', patientNumber: '303', name: '架空 三子', nameKana: 'カクウ ミツコ', hasSameKana: false }
const p4 = { ...p3, patientId: 'p-4', patientNumber: '404', name: '架空 四郎', nameKana: 'カクウ シロウ' }
const p5 = { ...p3, patientId: 'p-5', patientNumber: '505', name: '架空 五月', nameKana: 'カクウ サツキ' }

const rows = [
  encounterRow('e-1', haruko, { status: 'awaiting_billing', nextVisitGuide: summary, nextVisitLabCount: 1, nextAppointment: nutrition }),
  encounterRow('e-2', haruko2, { status: 'awaiting_billing', nextVisitGuide: { ...summary, targetDate: '2028-01-15', basis: 'date', intervalCount: null, hasMemo: false } }),
  encounterRow('e-3', p3, { status: 'examination_finished' }),
  encounterRow('e-4', p4, { status: 'in_examination', nextVisitGuide: summary }),
  encounterRow('e-5', p5, { status: 'cancelled' }),
]

const unbookedRow = (id: string, p: typeof haruko, over: Record<string, unknown> = {}) => ({
  ...p,
  encounterId: id,
  baseDate: serviceDate,
  targetDate: '2027-01-09',
  basis: 'weeks',
  intervalCount: 4,
  hasMemo: false,
  daysPastTarget: 21,
  overdue: true,
  category: 'not_booked',
  latestCancellation: null,
  latestVisitAfterGuide: null,
  nextVisitLabCount: 0,
  ...over,
})
const rules = ['latest_guide_per_patient', 'same_day_set_over_withdrawn', 'appointment_after_guide_visit_date', 'noshow_counts_as_booked', 'visited_appointment_not_counted', 'any_appointment_kind']
const unbooked = (over: Record<string, unknown> = {}) => ({
  serverToday: '2027-01-30',
  condition: { overdueAfterDays: 14, settingState: 'set', rules },
  total: 2,
  overdueCount: 1,
  rows: [
    unbookedRow('e-1', haruko, { category: 'cancelled', latestCancellation: { appointmentId: 'a-1', appointmentDate: '2027-01-09', cancelledAt: '2027-01-06T01:00:00Z', cancelReasonKind: 'patient_request' } }),
    unbookedRow('e-2', haruko2, { daysPastTarget: -7, targetDate: '2027-02-06', overdue: false }),
  ],
  ...over,
})

type Server = { today?: string; guide?: () => unknown; create?: (call: Call) => Response | Promise<Response>; unbooked?: () => Response; detail?: (id: string) => unknown }
function server(s: Server = {}) {
  return fakeApi((call) => {
    const { url, method, body } = call
    if (url === '/api/encounters' && method === 'GET') return json({ serviceDate, serverNow: '2026-12-12T02:40:00Z', items: rows })
    if (url === '/api/next-visit-guides/unbooked') return s.unbooked?.() ?? json(unbooked())
    if (url === '/api/reception/options') return json({ departments: [{ id: 'dep-0', code: '00', name: '内科' }, department], physicians: [doctor] })
    if (url === '/api/appointments' && method === 'POST') {
      const own = s.create?.(call)
      if (own !== undefined) return own
      const p = body!.patientId === 'p-1' ? haruko : haruko2
      return json({ ...p, appointmentId: 'a-new', status: 'booked', lastSequence: 1 }, 201)
    }
    if (/^\/api\/patients\/p-\d\/appointments/.test(url)) return json({ serverToday: s.today ?? serviceDate, items: [] })
    const m = /^\/api\/encounters\/(e-\d)(\/next-visit-guide)?(\?|$)/.exec(url)
    if (m === null) return undefined
    const id = m[1]!
    if (m[2] !== undefined) return json(s.guide?.() ?? guideRead(id, { guide: setVersion({ memo: '架空のメモ' }), nextVisitLabCount: 1 }))
    return json(s.detail?.(id) ?? encounterDetail(id, id === 'e-1' ? haruko : haruko2, { status: 'awaiting_billing', nextAppointment: nutrition }))
  })
}

const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
function open(session: Session, place: string) {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(nav()).getByRole('button', { name: place }))
}
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
const panel = () => screen.findByRole('region', { name: /^予約を作る　対象/ })
async function bookFrom(name: RegExp, birth: string) {
  fireEvent.click(await screen.findByRole('row', { name }))
  fireEvent.click(within(band()).getByRole('button', { name: '次の予約を取る' }))
  const p = await panel()
  await within(p).findByLabelText('予約の日*')
  fireEvent.change(within(p).getByLabelText(/聞いた生年月日/), { target: { value: birth } })
  return p
}
function fillTime(p: HTMLElement) {
  fireEvent.change(within(p).getByLabelText('開始*'), { target: { value: '10:00' } })
  fireEvent.change(within(p).getByLabelText('長さ*（分）'), { target: { value: '15' } })
  fireEvent.click(within(p).getByRole('radio', { name: '診察' }))
}
const created = (calls: Call[]) => calls.filter((c) => c.method === 'POST' && c.url === '/api/appointments')

describe('REQ-513 受付一覧の次回の目安（14.4）', () => {
  it('診察の後の行だけに、目安の日と予約の日を並べて出し、予約がない行だけを注意の形にする。1年を超える日には年を付ける', async () => {
    server()
    open(clerk, '受付一覧')
    const e1 = await screen.findByRole('row', { name: /架空 春子/ })
    const booked = within(e1).getByText('次回の目安：01/09・予約 12/26')
    expect(booked.closest('[data-mark]')!.getAttribute('data-mark')).toBe('muted')
    expect(within(e1).getByText('次回の検査あり')).toBeTruthy()
    const none = within(screen.getByRole('row', { name: /架空 晴子/ })).getByText('次回の目安：2028/01/15・予約なし')
    expect(none.closest('[data-mark]')!.getAttribute('data-mark')).toBe('caution')
    expect(within(screen.getByRole('row', { name: /架空 三子/ })).getByText('次回の目安：未記録')).toBeTruthy()
    for (const name of [/架空 四郎/, /架空 五月/]) expect(screen.getByRole('row', { name }).textContent).not.toContain('次回の目安')
    expect(screen.getByText('状態の列の注意：1件')).toBeTruthy()
  })

  it('選んだ行の帯に、状態によらず目安・次回の検査・次の予約の種類と状態まで出す。取消の行には［次の予約を取る］を出さない', async () => {
    server()
    open(clerk, '受付一覧')
    fireEvent.click(await screen.findByRole('row', { name: /架空 春子/ }))
    expect(band().textContent).toContain('次回の目安：4週後 → 2027/01/09（土）　メモあり')
    expect(band().textContent).toContain('次回の検査あり：1件')
    expect(band().textContent).toContain('次の予約：2026/12/26（土）10:00 栄養指導（予約済み）')
    fireEvent.click(screen.getByRole('row', { name: /架空 四郎/ }))
    expect(band().textContent).toContain('次の予約：なし')
    expect(within(band()).getByRole('button', { name: '次の予約を取る' })).toBeTruthy()
    fireEvent.click(screen.getByRole('row', { name: /架空 五月/ }))
    expect(within(band()).queryByRole('button', { name: '次の予約を取る' })).toBeNull()
  })
})

describe('REQ-513 次回の目安から予約を作る（14.5。HZ-550）', () => {
  it('受付一覧から：目安の患者・受付を並べて出し、日・種類は空、診療科・担当医はもとの受付から入れ、押した行の受付 ID を必ず送る。後に目安と予約を並べる', async () => {
    const calls = server()
    open(clerk, '受付一覧')
    const p = await bookFrom(/架空 春子/, '19580314')
    const frame = within(p).getByRole('group', { name: '次回の目安から' })
    await waitFor(() => expect(frame.textContent).toContain('12/12 09:55 の受付（糖尿病内科　担当 架空 一郎）'))
    expect(frame.textContent).toContain('目安の患者：患者ID 0000101 架空 春子')
    expect(frame.textContent).toContain('4週後 → 2027/01/09（土）　メモ：架空のメモ')
    expect(frame.textContent).toContain('次の予約：2026/12/26（土）10:00 栄養指導（予約済み）')
    const date = within(p).getByLabelText('予約の日*') as HTMLInputElement
    expect(date.value).toBe('')
    for (const kind of ['診察', '検査のみ', '栄養指導']) expect((within(p).getByRole('radio', { name: kind }) as HTMLInputElement).checked).toBe(false)
    expect((within(p).getByRole('radio', { name: '糖尿病内科' }) as HTMLInputElement).checked).toBe(true)
    expect((within(p).getByLabelText('担当医') as HTMLSelectElement).value).toBe('d-1')
    fireEvent.click(within(p).getByRole('button', { name: '2027/01/09（土）を入れる' }))
    expect(date.value).toBe('2027/01/09')
    fillTime(p)
    fireEvent.click(within(p).getByRole('button', { name: '予約する' }))
    await screen.findByText(/^予約しました：/)
    expect(created(calls)).toHaveLength(1)
    expect(created(calls)[0]!.body).toMatchObject({ patientId: 'p-1', sourceEncounterId: 'e-1', serviceDate: '2027-01-09', departmentId: 'dep-1', attendingPhysician: 'd-1', kind: 'consultation' })
    expect(await screen.findByRole('row', { name: /^次回の目安（\d\d:\d\d 時点） 4週後 → 2027\/01\/09（土） 12\/12 09:55 の受付$/ })).toBeTruthy()
    expect(screen.getByRole('row', { name: 'この予約 2027/01/09（土）10:00 診察' })).toBeTruthy()
    // 予約した後に画面を離れて戻っても、目安からの段を開き直さない（二重に予約させない）
    // 段が閉じて「保存していない入力はない」が枠に届くまで待つ（届く前に移ると、離れる前の確かめの窓が出る。lessons.md の #657・#715 と同じ形）
    await act(async () => undefined)
    fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
    await screen.findByRole('row', { name: /架空 春子/ })
    fireEvent.click(within(nav()).getByRole('button', { name: '基本情報' }))
    expect(await screen.findByRole('button', { name: '予約を作る' })).toBeTruthy()
    expect(screen.queryByRole('region', { name: /^予約を作る　対象/ })).toBeNull()
  })

  it('「次回の目安・予約なし」の一覧から：同じ読みの2人のうち、押した行の患者と受付 ID を送る', async () => {
    const calls = server({ today: '2027-01-30', guide: () => guideRead('e-2', { guide: setVersion({ targetDate: '2027-02-06', intervalCount: 8 }) }) })
    open(clerk, '次回の目安・予約なし')
    const p = await bookFrom(/架空 晴子/, '19550220')
    fireEvent.click(await within(p).findByRole('button', { name: '2027/02/06（土）を入れる' }))
    fillTime(p)
    fireEvent.click(within(p).getByRole('button', { name: '予約する' }))
    await screen.findByText(/^予約しました：/)
    expect(created(calls)[0]!.body).toMatchObject({ patientId: 'p-2', sourceEncounterId: 'e-2', serviceDate: '2027-02-06' })
  })

  it('409 appointment-source-patient-mismatch：予約していないことを出し、入力も送信も止める', async () => {
    const calls = server({ create: () => problem(409, 'appointment-source-patient-mismatch') })
    open(clerk, '受付一覧')
    const p = await bookFrom(/架空 春子/, '19580314')
    fireEvent.click(await within(p).findByRole('button', { name: '2027/01/09（土）を入れる' }))
    fillTime(p)
    fireEvent.click(within(p).getByRole('button', { name: '予約する' }))
    expect(await within(p).findByText(/予約していません。次回の目安の受付の患者と、予約の患者が違います。受付一覧から選び直してください。/)).toBeTruthy()
    for (const field of ['予約の日*', '開始*', '担当医', 'メモ']) expect(within(p).getByLabelText(field).matches(':disabled')).toBe(true)
    expect(within(p).getByRole('button', { name: '予約する' }).matches(':disabled')).toBe(true)
    fireEvent.keyDown(within(p).getByLabelText('開始*'), { key: 'Enter' })
    expect(created(calls)).toHaveLength(1)
  })

  it.each([
    [404, 'source-encounter-not-found', /次回の目安の受付が見つからないか、取り消されています。受付一覧を読み直してください。/],
    [409, 'source-encounter-cancelled', /次回の目安の受付が見つからないか、取り消されています。受付一覧を読み直してください。/],
    [422, 'appointment-not-after-source-encounter', /目安の受付の日（2026\/12\/12）より後の日にしてください/],
  ])('%i %s：予約していないことと、直し方を出す', async (status, type, text) => {
    server({ create: () => problem(status, type) })
    open(clerk, '受付一覧')
    const p = await bookFrom(/架空 春子/, '19580314')
    fireEvent.click(await within(p).findByRole('button', { name: '2027/01/09（土）を入れる' }))
    fillTime(p)
    fireEvent.click(within(p).getByRole('button', { name: '予約する' }))
    expect(await within(p).findByText(text)).toBeTruthy()
    expect(screen.queryByText(/^予約しました：/)).toBeNull()
  })

  it('未記録・読めないときは［目安の日を入れる］を出さず、見分けて出す。もとの受付が別の患者のものなら使わない。どれでも受付 ID は送る', async () => {
    let guide: unknown = guideRead('e-1')
    const calls = server({ guide: () => guide, detail: (id) => encounterDetail(id, haruko2) })
    open(clerk, '受付一覧')
    let p = await bookFrom(/架空 春子/, '19580314')
    const frame = () => within(p).getByRole('group', { name: '次回の目安から' })
    await waitFor(() => expect(frame().textContent).toContain('次回の目安：未記録'))
    expect(frame().textContent).toContain('受付の内容を読み込めませんでした。')
    expect(within(p).queryByRole('button', { name: /を入れる$/ })).toBeNull()
    expect((within(p).getByRole('radio', { name: '糖尿病内科' }) as HTMLInputElement).checked).toBe(false)
    guide = { bad: true }
    fireEvent.click(within(p).getByRole('button', { name: '読み直す' }))
    p = await panel()
    await waitFor(() => expect(frame().textContent).toContain('次回の目安を読み込めませんでした。'))
    expect(frame().textContent).not.toContain('未記録')
    fireEvent.change(within(p).getByLabelText('予約の日*'), { target: { value: '20270109' } })
    fireEvent.click(within(p).getByRole('radio', { name: '糖尿病内科' }))
    fillTime(p)
    fireEvent.click(within(p).getByRole('button', { name: '予約する' }))
    await screen.findByText(/^予約しました：/)
    expect(created(calls)[0]!.body).toMatchObject({ patientId: 'p-1', sourceEncounterId: 'e-1' })
  })

  it('目安からでない予約には、もとの受付を送らない', async () => {
    const calls = server()
    open(clerk, '受付一覧')
    fireEvent.click(await screen.findByRole('row', { name: /架空 春子/ }))
    fireEvent.click(within(band()).getByRole('button', { name: '患者を開く' }))
    fireEvent.click(await screen.findByRole('button', { name: '予約を作る' }))
    const p = await panel()
    fireEvent.change(await within(p).findByLabelText('予約の日*'), { target: { value: '20270109' } })
    fireEvent.change(within(p).getByLabelText(/聞いた生年月日/), { target: { value: '19580314' } })
    fireEvent.click(within(p).getByRole('radio', { name: '糖尿病内科' }))
    fillTime(p)
    fireEvent.click(within(p).getByRole('button', { name: '予約する' }))
    await screen.findByText(/^予約しました：/)
    expect(created(calls)[0]!.body).not.toHaveProperty('sourceEncounterId')
  })
})

describe('REQ-605 「次回の目安・予約なし」の一覧（14.6。HZ-551・HZ-552・HZ-554）', () => {
  it('条件・設定の日数・人数を一覧の上に出し、過ぎた患者とそのほかを分け、区分と取り消した予約を行の患者のものとして出す', async () => {
    server()
    open(clerk, '次回の目安・予約なし')
    const e1 = await screen.findByRole('row', { name: /架空 春子/ })
    const screenText = screen.getByRole('region', { name: '次回の目安があり、予約がない患者' }).textContent!
    expect(screenText).toContain('2人（うち目安の日から14日以上過ぎた 1人）')
    const condition = screen.getByRole('region', { name: '一覧の条件' })
    expect(condition.textContent).toContain('「過ぎた」の印：目安の日から14日以上（医療機関の設定）')
    expect(within(condition).getAllByRole('listitem', { hidden: true })).toHaveLength(6)
    const table = screen.getByRole('table')
    expect(within(table).getAllByRole('row').map((r) => r.textContent!.slice(0, 20)).filter((t) => t.includes('人）'))).toHaveLength(2)
    expect(within(table).getByText('目安の日から14日以上過ぎた（1人）')).toBeTruthy()
    expect(within(table).getByText('そのほか（1人）')).toBeTruthy()
    for (const text of ['14日以上過ぎた', '予約を取り消した', '0000101', '2027/01/09（21日前）', '予約 01/09', '01/06 取消（患者の都合）']) expect(e1.textContent).toContain(text)
    const e2 = screen.getByRole('row', { name: /架空 晴子/ })
    for (const text of ['予約を取らなかった', '0000202', '2027/02/06（あと7日）']) expect(e2.textContent).toContain(text)
    expect(e2.textContent).not.toContain('過ぎた')
    expect(e2.textContent).not.toContain('取消')
  })

  it.each([
    ['unset', '「過ぎた」の印：使っていません（医療機関の設定がありません）'],
    ['unreadable', '「過ぎた」の日数の設定を読めませんでした。印を付けずに、全員を出しています。管理者に知らせてください。'],
  ])('設定が %s：印もまとまりも付けず、使っていない・読めないを別の文で出し、全員を出す', async (settingState, text) => {
    const base = unbooked()
    server({ unbooked: () => json({ ...base, overdueCount: 0, condition: { overdueAfterDays: null, settingState, rules }, rows: base.rows.map((r) => ({ ...r, overdue: false })) }) })
    open(clerk, '次回の目安・予約なし')
    await screen.findByRole('row', { name: /架空 春子/ })
    expect(screen.getByRole('row', { name: /架空 晴子/ })).toBeTruthy()
    expect(screen.getByRole('region', { name: '一覧の条件' }).textContent).toContain(text)
    expect(screen.getByRole('table').textContent).not.toContain('そのほか')
    expect(screen.getByRole('table').textContent).not.toContain('以上過ぎた')
  })

  it('画面が知らない条件の符号は、欠けたまま出さず誤りとして知らせる', async () => {
    server({ unbooked: () => json(unbooked({ condition: { overdueAfterDays: 14, settingState: 'set', rules: [...rules, 'new_rule'] } })) })
    open(clerk, '次回の目安・予約なし')
    expect((await screen.findByRole('alert')).textContent).toContain('画面が知らない条件があります（new_rule）。管理者に知らせてください。')
  })

  it('空・失敗・権限なしを別の文で出す。読み直しで行が消えたら、選びを外す', async () => {
    let answer = () => json(unbooked())
    server({ unbooked: () => answer() })
    open(clerk, '次回の目安・予約なし')
    fireEvent.click(await screen.findByRole('row', { name: /架空 春子/ }))
    expect(band().textContent).toContain('区分：予約を取り消した（01/09 の予約を 01/06 に取消。患者の都合）')
    const reread = async () => {
      fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
      await act(async () => undefined)
    }
    answer = () => problem(500, 'x')
    await reread()
    expect((await screen.findByRole('alert')).textContent).toContain('一覧を読み込めませんでした。')
    expect(screen.queryByText(/予約がない患者はいません/)).toBeNull()
    answer = () => json(unbooked({ total: 0, overdueCount: 0, rows: [] }))
    await reread()
    expect(await screen.findByText(/次回の目安があり、予約がない患者はいません（2027\/01\/30（土）\d\d:\d\d 時点）。/)).toBeTruthy()
    expect(band().textContent).toContain('患者を選んでいません。')
    expect(within(band()).queryByRole('button')).toBeNull()
  })

  it('権限のない職種（管理栄養士）には、行き先の列に出さない', () => {
    server()
    render(<Workspace session={dietitian} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    expect(within(nav()).queryByRole('button', { name: '次回の目安・予約なし' })).toBeNull()
  })
})
