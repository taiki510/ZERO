// #1302：実装者の試験（docs/specs/patient-today-encounters.md 7.1・9.3・9.5・9.8、14節）。受入テスト（todayEncounters.acceptance.test.tsx・todayEncountersOpen.acceptance.test.tsx）に
// ない順番と、実装で決めた細部を確かめる。偽のサーバーと操作は todayEncountersKit.test.tsx。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { encounterScreens } from '../reception/openActions'
import {
  AGAIN, FAILED, TODAY, acceptButtons, appointmentTable, appointmentsOf, appt, bookedReads, card, clerkPermissions, deferred, diabetes, enc, encounterTable, enterOn, fakeServer, fakeTimeouts, fill, findPanel, flat, heading, internal, jiro, json,
  lineOf, nav, openFromList, openPanel, openPatient, pass, press, problem, queryPanel, renderWorkspace, sends, settle, stopClock, submit, todayOf, todayReads, type Json,
} from './todayEncountersKit.test'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 30000 })

const created = (id = 'e-new') => json({ encounterId: id, status: 'accepted' }, 201)
const reread = '読み直す'
const NOTICE = 'この患者には、本日の受付が1件あります。'

describe('#1302 9.5：0件と読んだ段に、後から受付の知らせが出た直後の1秒は、押しを送らない（HZ-104・HZ-206。TE-32 の「0件から」の場合）', () => {
  /** 0件と読んだ段で糖尿病内科で送り、409 を受ける。読み直しの応答は待たせる。その間に、サーバーが止めない内科に変えておく。 */
  async function afterConflict() {
    const clock = stopClock()
    const again = deferred<Response>()
    const existing = enc('e-1', '10:05')
    const calls = fakeServer({
      today: (p, n) => (n < 2 ? todayOf(p, []) : again.promise),
      post: (_u, body) => (body.departmentId === diabetes.id ? problem(409, 'same-day-encounter-exists', { existingEncounter: { encounterId: 'e-1', acceptedAt: existing.acceptedAt } }) : created()),
    })
    renderWorkspace()
    await openPatient(jiro)
    await within(card()).findByText('本日の受付はありません。')
    const panel = await openPanel()
    await waitFor(() => expect(submit(panel).disabled).toBe(false))
    fill(panel, diabetes)
    press(submit(panel))
    await waitFor(() => expect(todayReads(calls)).toHaveLength(3))
    fireEvent.click(within(panel).getByRole('radio', { name: internal.name }))
    clock.now += 60_000 // 段を開いてから・409 が出てからは、十分にたっている
    const field = within(panel).getByLabelText(/^担当医/)
    const arrive = async () => {
      await act(async () => again.resolve(todayOf(jiro, [existing])))
      await waitFor(() => expect(flat(panel)).toContain(NOTICE))
    }
    return { clock, calls, panel, field, arrive }
  }

  it.each([
    ['マウスの押し', (panel: HTMLElement) => press(submit(panel))],
    ['欄の上の Enter', (_: HTMLElement, field: HTMLElement) => (field.focus(), enterOn(field))],
    ['ボタンの上のキーボードの押し', (panel: HTMLElement) => press(submit(panel), 0)],
  ])('409 の後の読み直しで知らせが出た直後の%sは送らず、フォーカスを知らせへ移して数え直す。1秒を過ぎた押しは送る', async (_, push) => {
    const { clock, calls, panel, field, arrive } = await afterConflict()
    push(panel, field) // 読み直しの間も送れない
    await settle()
    expect(sends(calls)).toHaveLength(1)
    await arrive()
    for (const passed of [0, 900, 900]) {
      clock.now += passed
      push(panel, field)
      await settle()
      expect(sends(calls), `${passed}ミリ秒後の押しで送られた`).toHaveLength(1)
      expect(flat(document.activeElement)).toContain(NOTICE)
      expect(document.activeElement?.contains(submit(panel))).toBe(false)
    }
    clock.now += 1_000
    push(panel, field)
    await waitFor(() => expect(sends(calls)).toHaveLength(2))
    expect(sends(calls)[1]?.body).toMatchObject({ departmentId: internal.id })
  })

  it('409 の後の読み直しも読めなければ、「読めなかった」が出た直後の押しも送らない', async () => {
    const clock = stopClock()
    const again = deferred<Response>()
    const calls = fakeServer({ today: (p, n) => (n < 2 ? todayOf(p, []) : again.promise), post: () => problem(409, 'same-day-encounter-exists', {}) })
    renderWorkspace()
    await openPatient(jiro)
    await within(card()).findByText('本日の受付はありません。')
    const panel = await openPanel()
    await waitFor(() => expect(submit(panel).disabled).toBe(false))
    fill(panel, diabetes)
    press(submit(panel))
    await waitFor(() => expect(todayReads(calls)).toHaveLength(3))
    fireEvent.click(within(panel).getByRole('radio', { name: internal.name }))
    clock.now += 60_000
    await act(async () => again.resolve(json({}, 500)))
    await waitFor(() => expect(flat(panel)).toContain(FAILED))
    clock.now += 999
    press(submit(panel))
    await settle()
    expect(sends(calls)).toHaveLength(1)
    clock.now += 1_000
    press(submit(panel))
    await waitFor(() => expect(sends(calls)).toHaveLength(2))
  })

  it('受付の選択肢が後から届いて段が出たときは、知らせが見えた時から数える（今日の受付が先に届いていても）', async () => {
    const clock = stopClock()
    const options = deferred<void>()
    const calls = fakeServer({ list: [appt(jiro)], today: (p) => todayOf(p, [enc('e-1', '10:05')]), post: () => created() })
    const server = globalThis.fetch
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === '/api/reception/options') await options.promise
      return server(input, init)
    })
    renderWorkspace()
    nav('予約一覧')
    fireEvent.click(await screen.findByRole('row', { name: /0012381/ }))
    fireEvent.click(screen.getByRole('button', { name: '患者を開いて受け付ける' }))
    await waitFor(() => expect(todayReads(calls)).toHaveLength(1))
    await settle()
    clock.now += 5_000
    await act(async () => options.resolve())
    const panel = await findPanel()
    fill(panel)
    clock.now += 500
    press(submit(panel))
    await settle()
    expect(sends(calls)).toHaveLength(0)
    expect(flat(panel)).toContain(AGAIN)
  })
})

describe('#1302 9.5：知らせの全体が見えていない間の押しは、知らせが出てから1秒を過ぎていても送らない（HZ-193）', () => {
  /** jsdom は配置を計算しないので、知らせの箱の位置だけを決める（画面の高さは 768）。送った先（scrollIntoView）も控える。 */
  function placeNotice(at: { top: number; bottom: number }) {
    const isNotice = (e: Element) => e.tagName === 'DIV' && e.getAttribute('tabindex') === '-1' && (flat(e).includes(NOTICE) || flat(e).includes(FAILED))
    const original = HTMLElement.prototype.getBoundingClientRect
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
      return isNotice(this) ? new DOMRect(0, at.top, 100, at.bottom - at.top) : original.call(this)
    })
    const brought: Element[] = []
    const proto = Element.prototype as { scrollIntoView?: unknown }
    const before = proto.scrollIntoView
    proto.scrollIntoView = function (this: Element) {
      if (isNotice(this)) brought.push(this)
    }
    return { brought, restore: () => (before === undefined ? Reflect.deleteProperty(Element.prototype, 'scrollIntoView') : (proto.scrollIntoView = before)) }
  }

  const presses = [
    ['欄の上の Enter', (panel: HTMLElement) => {
      const field = within(panel).getByLabelText(/^担当医/)
      field.focus()
      enterOn(field)
    }],
    ['マウスの押し', (panel: HTMLElement) => press(submit(panel))],
    ['ボタンの上のキーボードの押し', (panel: HTMLElement) => press(submit(panel), 0)],
  ] as const
  const answers = [
    ['受付がある', NOTICE, () => todayOf(jiro, [enc('e-1', '10:05')])],
    ['読めなかった', FAILED, () => json({}, 500)],
  ] as const

  for (const [what, text, answer] of answers)
    it.each(presses)(`予約一覧から開いた段で、「${what}」の知らせが画面の下に切れている間の%sは送らず、知らせを見える所へ出してフォーカスを移し、そこから1秒を数える。一度出した後は、知らせが面より長くて全部は入らなくても送れる`, async (_, push) => {
      const clock = stopClock()
      const calls = fakeServer({ list: [appt(jiro)], today: answer, post: () => created() })
      renderWorkspace()
      await openFromList(jiro)
      const panel = queryPanel() as HTMLElement
      await waitFor(() => expect(flat(panel)).toContain(text))
      const { brought, restore } = placeNotice({ top: 740, bottom: 820 })
      try {
        fill(panel)
        clock.now += 60_000 // 知らせが出てからは、十分にたっている
        push(panel)
        await settle()
        expect(sends(calls), '見えていない知らせのまま送られた').toHaveLength(0)
        expect(brought, '知らせを見える所へ送っていない').toHaveLength(1)
        expect(flat(document.activeElement)).toContain(text)
        expect(document.activeElement?.contains(submit(panel))).toBe(false)
        clock.now += 999
        push(panel)
        await settle()
        expect(sends(calls), '見せてから1秒たっていない押しで送られた').toHaveLength(0)
        clock.now += 1_000
        push(panel)
        await waitFor(() => expect(sends(calls)).toHaveLength(1))
      } finally {
        restore()
      }
    })

  it('一度見える所へ出した後に、読み直して知らせが替わったら、替わった知らせの全体が見えているかをもう一度確かめる', async () => {
    const clock = stopClock()
    const calls = fakeServer({ list: [appt(jiro)], today: (p, n) => (n === 0 ? json({}, 500) : todayOf(p, [enc('e-1', '10:05')])), post: () => created() })
    renderWorkspace()
    await openFromList(jiro)
    const panel = queryPanel() as HTMLElement
    await waitFor(() => expect(flat(panel)).toContain(FAILED))
    const { brought, restore } = placeNotice({ top: 740, bottom: 820 })
    try {
      fill(panel)
      clock.now += 60_000
      press(submit(panel))
      expect(brought).toHaveLength(1)
      press(within(panel).getByRole('button', { name: reread }))
      await waitFor(() => expect(flat(panel)).toContain(NOTICE))
      clock.now += 60_000
      press(submit(panel))
      await settle()
      expect(sends(calls)).toHaveLength(0)
      expect(brought).toHaveLength(2)
      expect(flat(document.activeElement)).toContain(NOTICE)
    } finally {
      restore()
    }
  })

  it('知らせの全体が見えていれば、1秒を過ぎた最初の押しで送る（余計に止めない）', async () => {
    const clock = stopClock()
    const calls = fakeServer({ list: [appt(jiro)], today: (p) => todayOf(p, [enc('e-1', '10:05')]), post: () => created() })
    renderWorkspace()
    await openFromList(jiro)
    const panel = queryPanel() as HTMLElement
    await waitFor(() => expect(flat(panel)).toContain(NOTICE))
    const { brought, restore } = placeNotice({ top: 600, bottom: 700 })
    try {
      fill(panel)
      clock.now += 1_000
      press(submit(panel))
      await waitFor(() => expect(sends(calls)).toHaveLength(1))
      expect(brought).toHaveLength(0)
    } finally {
      restore()
    }
  })
})

describe('#1302 9.8・9.3：［読み直す］の後', () => {
  it('段の［読み直す］：フォーカスは段の見出しへ移り、知らせが縮んで上がってきた［やめる］に続けての押しが当たっても、段と入力は残る。1秒を過ぎれば閉じる', async () => {
    const clock = stopClock()
    const again = deferred<Response>()
    fakeServer({ list: [appt(jiro)], today: (_p, n) => (n === 0 ? json({}, 500) : again.promise) })
    renderWorkspace()
    await openFromList(jiro)
    const panel = queryPanel() as HTMLElement
    fill(panel)
    press(await within(panel).findByRole('button', { name: reread }))
    expect(document.activeElement).toBe(within(panel).getAllByRole('heading')[0])
    clock.now += 600
    press(within(panel).getByRole('button', { name: 'やめる' }))
    await settle()
    expect(queryPanel()).toBe(panel)
    expect(within(panel).getByRole<HTMLInputElement>('radio', { name: '再診' }).checked).toBe(true)
    clock.now += 1_001
    press(within(panel).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(queryPanel()).toBeNull())
  })

  it('札の［読み直す］：フォーカスは札の見出しへ移る。ほかの所にフォーカスがあれば動かさない', async () => {
    fakeServer({ today: () => json({}, 500) })
    renderWorkspace()
    await openPatient(jiro)
    press(await within(card()).findByRole('button', { name: reread }))
    expect(document.activeElement).toBe(within(card()).getAllByRole('heading')[0])
    const elsewhere = screen.getByRole('button', { name: '患者を探す画面に戻る' })
    const button = await within(card()).findByRole('button', { name: reread })
    elsewhere.focus()
    fireEvent.click(button)
    await settle()
    expect(document.activeElement).toBe(elsewhere)
  })

  it('日付が食い違ったまま両方が読めないときも、［読み直す］は両方を1回ずつ読み、合えばその日付で出す', async () => {
    let date = '2026-12-07'
    const calls = fakeServer({ today: (p) => todayOf(p, [enc('e-1', '10:05')]), booked: () => appointmentsOf([], { serverToday: date }) })
    renderWorkspace()
    await openPatient(jiro)
    const button = await within(card()).findByRole('button', { name: reread })
    expect([todayReads(calls).length, bookedReads(calls).length]).toEqual([2, 2])
    date = TODAY
    press(button)
    await waitFor(() => expect(encounterTable()).not.toBeNull())
    expect(heading()).toBe('本日2026/12/06（日）')
    expect([todayReads(calls).length, bookedReads(calls).length]).toEqual([3, 3])
  })
})

describe('#1302 7.1・7.3：受け付けた後・画面を離れた後', () => {
  it('受け付けた後、予約の読み直しが届くまで、受け付ける前の予約の行（［この予約で受け付ける］）を札に出さない（HZ-204）', async () => {
    const after = deferred<Response>()
    const items: Json[] = []
    fakeServer({
      booked: (p, n) => (n === 0 ? appointmentsOf([appt(p)]) : after.promise),
      today: (p) => todayOf(p, [...items]),
      post: () => (items.push(enc('e-1', '10:05', { appointmentId: 'a-p-5', department: internal })), created('e-1')),
    })
    renderWorkspace()
    await openPatient(jiro)
    press(await within(card()).findByRole('button', { name: 'この予約で受け付ける' }))
    const panel = await findPanel()
    await waitFor(() => expect(submit(panel).disabled).toBe(false))
    fireEvent.click(within(panel).getByRole('radio', { name: '再診' }))
    press(submit(panel))
    await waitFor(() => expect(encounterTable()).not.toBeNull())
    expect(appointmentTable()).toBeNull()
    expect(flat(card())).toContain('本日の予約を読み込んでいます…')
    expect(acceptButtons().map((b) => b.textContent)).toEqual(['受付をもう1つ作る'])
    await act(async () => after.resolve(appointmentsOf([appt(jiro, { status: 'arrived', encounterId: 'e-1' })])))
    await waitFor(() => expect(flat(lineOf(appointmentTable(), '10:00'))).toContain('10:05の受付'))
  })

  it('基本情報を離れた後に届いた応答では、401 でも画面の枠を動かさず、開く理由の窓も出さない', async () => {
    for (const answer of [() => problem(401, 'unauthenticated'), () => problem(403, 'access-reason-required')]) {
      const late = deferred<Response>()
      fakeServer({ today: () => late.promise })
      const signals = renderWorkspace()
      await openPatient(jiro)
      nav(/患者を探す/)
      await screen.findByLabelText('患者ID')
      await act(async () => late.resolve(answer()))
      await settle()
      expect(signals.unauthorized).not.toHaveBeenCalled()
      expect(screen.queryByRole('dialog')).toBeNull()
      cleanup()
      vi.unstubAllGlobals()
    }
  })

  it('結果が分からない間に「開く理由が要る」と届いたまま、入力を捨てて基本情報を離れても、理由の窓を出さない', async () => {
    const clock = stopClock()
    fakeTimeouts()
    const late = deferred<Response>()
    fakeServer({ list: [appt(jiro)], today: () => late.promise, post: () => Promise.reject(new TypeError('offline')) })
    renderWorkspace()
    await openFromList(jiro)
    const panel = queryPanel() as HTMLElement
    fill(panel)
    await pass(10_100)
    clock.now += 1_001
    press(submit(panel))
    await waitFor(() => expect(flat(panel)).toContain('受付できたかどうか確かめられませんでした。'))
    await act(async () => late.resolve(problem(403, 'access-reason-required')))
    nav(/患者を探す/)
    fireEvent.click(await screen.findByRole('button', { name: '入力を捨てて移る' }))
    await screen.findByLabelText('患者ID')
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
  })
})

describe('#1302 9.7：見る権限だけで、受け付ける権限のない職員', () => {
  it('受付を読めなかった知らせで、できない操作（受け付ける）を頼まない', async () => {
    fakeServer({ today: () => json({}, 500) })
    renderWorkspace(clerkPermissions.filter((p) => p !== 'appointment.manage'))
    await openPatient(jiro)
    await waitFor(() => expect(flat(card())).toContain('受付一覧で確かめてください。'))
    expect(flat(card())).toContain('受付が既にあるかどうかは分かっていません。')
    expect(flat(card())).not.toContain('受け付けて')
    expect(acceptButtons()).toHaveLength(0)
  })
})

describe('#1302 7.4：受付から開ける画面の規則（受付一覧と「本日」の札が同じ関数を使う）', () => {
  const all = { open: true, exam: true, preinterview: true, billing: true }
  it('並びは診察画面・予診・会計連携で固定。取消した受付と、患者を開く権限のない職員には何も出さない', () => {
    expect(encounterScreens('accepted', all)).toEqual(['exam', 'preinterview', 'billing'])
    expect(encounterScreens('settled', { ...all, exam: false })).toEqual(['preinterview', 'billing'])
    expect(encounterScreens('accepted', { ...all, exam: false, preinterview: false })).toEqual(['billing'])
    expect(encounterScreens('cancelled', all)).toEqual([])
    expect(encounterScreens('accepted', { ...all, open: false })).toEqual([])
  })
})
