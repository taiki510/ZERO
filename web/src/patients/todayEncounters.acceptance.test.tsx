// #1302（患者の基本情報に「今日の受付」を出す。リスクA）の、画面の実装前の受入テスト。実装より先に、実装者とは別に qa が書いた。
// 照らしたもの：#1302 の受入条件、docs/specs/patient-today-encounters.md（v0.4）7節・8節・9節・10.1。試験の名前の頭の TE の番号は 10.1 の表。
// 受付を開く操作（TE-15・TE-28・TE-29）は todayEncountersOpen.acceptance.test.tsx、API（TE-1〜TE-10）は tests/Zero.Api.Tests/Reception/Issue1302TodayEncountersAcceptanceTests.cs、
// 見え方（PT-V）は web/e2e/（実装と一緒に developer が書く）。
// 前提：知らせが替わった直後の1秒は performance.now()、10秒の時間切れは setTimeout で測る（どちらも試験が時計を差し替える）。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  AGAIN, CHECKING, FAILED, FAILED_BOTH, FAILED_NEXT, TODAY, TODAY_TEXT, acceptButtons, akiko, all, appointmentTable, appointmentsOf, appt, banner, bookedReads, buttonClass, card, clerkPermissions, defaultDetail,
  deferred, diabetes, dietitianPermissions, enc, encounterTable, enter, enterOn, entries, expectNoNone, fakeServer, fakeTimeouts, fill, findPanel, flat, hanako, haruko, heading, ichiro, internal, jiro, json, lineOf,
  main, mulberry32, nav, niro, num7, openFromList, openPanel, openPatient, opened, opener, pass, press, problem, queryPanel, renderWorkspace, sends, settle, startOpening, stopClock, submit, taro, todayBody, todayOf,
  todayReads, type Json, type Patient,
} from './todayEncountersKit.test'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 30000 })

const accept = 'この予約で受け付ける'
const reread = '読み直す'
const created = (id = 'e-new') => json({ encounterId: id, status: 'accepted' }, 201)
/** 段の中の1行（「・10:05 受付 糖尿病内科 担当 試験 一郎 受付済み」）。 */
const line = (time: string, department = '糖尿病内科', physician = '試験一郎', status = '受付済み') => `${time}受付${department}担当${physician}${status}`
const panelNow = () => queryPanel() as HTMLElement
/** 札の中に、主な操作の形（青）のボタンがない。 */
const expectNoPrimary = (area: HTMLElement, where: string) =>
  expect(within(area).queryAllByRole('button').filter((b) => b.className === buttonClassOf.primary).map((b) => b.textContent), `${where}：主な操作の形のボタンがある`).toEqual([])
const buttonClassOf = { get primary() { return buttonClass('primary') }, get normal() { return buttonClass('normal') } }

describe('#1302 TE-11 今日の受付があると、押す前に分かる（REQ-103 の4・REQ-105。UI-6-10）', () => {
  it('TE-11：受付の時刻・診療科・担当医・来院の種類・状態と件数が出て、段を開くボタンは［受付をもう1つ作る］の通常の形。「本日の予約はありません。」は別の文で出る。知らせは role=status', async () => {
    fakeServer({ today: (p) => todayOf(p, [enc('e-1', '10:05', { status: 'pre_examined' })]) })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(encounterTable()).not.toBeNull())
    expect(within(encounterTable() as HTMLElement).getAllByRole('columnheader').map((h) => flat(h))).toEqual(['受付時刻', '診療科', '担当医', '来院の種類', '状態', '操作'])
    const text = flat(lineOf(encounterTable(), '10:05'))
    for (const value of ['糖尿病内科', '試験一郎', '再診', '予診済み']) expect(text).toContain(value)
    expect(flat(card())).toContain('本日の受付が1件あります。')
    expect(within(card()).getByText('本日の予約はありません。')).toBeTruthy()
    expectNoNone('受付あり')
    expect(within(card()).getAllByRole('status').map(flat).join()).toContain('本日の受付が1件あります。')
    const open = opener()
    expect(open.textContent).toBe('受付をもう1つ作る')
    expect(open.className).toBe(buttonClass('normal'))
    expectNoPrimary(card(), '受付あり')
    // 来院した方と受付を結び付けて言い切らない（8節の残る危険4。HZ-108）
    expect(flat(card())).not.toMatch(/この方は|受付済みです/)
  })

  it('TE-11：0件なら「本日の受付はありません。」と出し、［受付する］は今までどおり主な操作の形。取消だけなら取消の件数と行を出し、操作は「―」で、ボタンは0件と同じ', async () => {
    fakeServer({ today: (p) => (p === jiro ? todayOf(p, []) : todayOf(p, [enc('e-1', '09:40', { status: 'cancelled' })])) })
    renderWorkspace()
    await openPatient(jiro)
    expect(await within(card()).findByText('本日の受付はありません。')).toBeTruthy()
    expect(encounterTable()).toBeNull()
    expect([opener().textContent, opener().className]).toEqual(['受付する', buttonClass('primary')])

    await openPatient(akiko)
    expect(await within(card()).findByText('いま、本日の受付はありません（取消 1件）。')).toBeTruthy()
    const cancelled = lineOf(encounterTable(), '09:40')
    expect(flat(cancelled)).toContain('取消')
    expect(within(cancelled).queryAllByRole('button')).toHaveLength(0)
    expect(flat(within(cancelled).getAllByRole('cell').at(-1))).toBe('―')
    expect([opener().textContent, opener().className]).toEqual(['受付する', buttonClass('primary')])
  })

  it('TE-11：取消と取消でない受付があれば「本日の受付が2件あります（ほかに取消 1件）。」と出し、サーバーの順に3行とも出す', async () => {
    fakeServer({ today: (p) => todayOf(p, [enc('e-1', '09:40', { status: 'cancelled' }), enc('e-2', '10:05'), enc('e-3', '14:00', { department: internal, attendingPhysician: niro, status: 'in_examination' })]) })
    renderWorkspace()
    await openPatient(jiro)
    expect(await within(card()).findByText('本日の受付が2件あります（ほかに取消 1件）。')).toBeTruthy()
    const text = flat(encounterTable())
    const at = ['09:40', '10:05', '14:00'].map((t) => text.indexOf(t))
    expect(at.every((n) => n >= 0) && [...at].sort((a, b) => a - b).join() === at.join()).toBe(true)
  })

  it('TE-11：状態の名前は、医療機関の設定の名前で出す（札と段の両方）', async () => {
    const labels = { accepted: '来院受付', pre_examined: '測定済み', in_examination: '診察中', examination_finished: '診察終了', awaiting_billing: '会計待ち', settled: '会計済み', cancelled: '取消' }
    fakeServer({ labels, today: (p) => todayOf(p, [enc('e-1', '10:05', { status: 'pre_examined' })]) })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(flat(lineOf(encounterTable(), '10:05'))).toContain('測定済み'))
    const panel = await openPanel()
    await waitFor(() => expect(flat(panel)).toContain(line('10:05', '糖尿病内科', '試験一郎', '測定済み')))
  })

  it('TE-11：別の診療科の受付は理由なしで作れ、同じ診療科は今までどおりサーバーの 409 で理由を求める。受け付けた後は、受付と予約の両方を読み直し、知らせにフォーカスがある', async () => {
    const clock = stopClock()
    const items = [enc('e-1', '10:05')]
    const calls = fakeServer({
      today: (p) => todayOf(p, items),
      post: (url, body) => {
        if (url !== '/api/encounters') return undefined
        if (body.departmentId === diabetes.id && body.sameDayReason === undefined) return problem(409, 'same-day-encounter-exists', { existingEncounter: { encounterId: 'e-1', acceptedAt: items[0]?.acceptedAt } })
        items.push(enc(`e-${items.length + 1}`, `11:0${items.length}`, { department: body.departmentId === diabetes.id ? diabetes : internal }))
        return created(`e-${items.length}`)
      },
    })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(encounterTable()).not.toBeNull())
    let panel = await openPanel()
    await waitFor(() => expect(flat(panel)).toContain(line('10:05')))
    fill(panel, internal)
    clock.now += 1001
    expect(submit(panel).textContent).toBe('受付する')
    const before = [todayReads(calls).length, bookedReads(calls).length]
    press(submit(panel))
    const done = await within(card()).findByText(/^受付しました：患者ID 0012381/)
    expect(sends(calls)).toHaveLength(1)
    expect(sends(calls)[0]?.body).toMatchObject({ patientId: jiro.patientId, departmentId: internal.id })
    expect(sends(calls)[0]?.body).not.toHaveProperty('sameDayReason')
    expect(await within(card()).findByText('本日の受付が2件あります。')).toBeTruthy()
    expect([todayReads(calls).length, bookedReads(calls).length]).toEqual(before.map((n) => n + 1))
    expect((document.activeElement as HTMLElement).contains(done)).toBe(true)

    panel = await openPanel()
    await waitFor(() => expect(flat(panel)).toContain(line('11:01', '内科')))
    fill(panel, diabetes)
    clock.now += 1001
    press(submit(panel))
    expect(await within(panel).findByText(/本日すでに同じ診療科（糖尿病内科）の受付があります/)).toBeTruthy()
    const reason = within(panel).getByLabelText(/^二つ目の受付を作るときは、理由を入れてください/)
    fireEvent.change(reason, { target: { value: '架空の理由' } })
    await waitFor(() => expect(submit(panel).disabled).toBe(false))
    clock.now += 1001
    press(submit(panel))
    await waitFor(() => expect(sends(calls)).toHaveLength(3))
    expect(sends(calls)[2]?.body).toMatchObject({ departmentId: diabetes.id, sameDayReason: '架空の理由' })
  })
})

describe('#1302 TE-12 別の患者の今日の受付を出さない（HZ-001・HZ-007・UI-6-12）', () => {
  it.each(entries)('TE-12（%s）：患者A の応答を遅らせ、患者B を開いた後に届けても、A の受付が札にも段にも出ない', async (entry, under) => {
    const late = deferred<Response>()
    const calls = fakeServer({ list: [appt(jiro)], today: (p, n) => (n === under ? late.promise : todayOf(p, [])) })
    renderWorkspace()
    await enter(entry, jiro)
    expect(todayReads(calls, jiro)).toHaveLength(under + 1)
    await openPatient(akiko)
    await waitFor(() => expect(flat(card())).toContain('本日の受付はありません。'))
    await act(async () => late.resolve(todayOf(jiro, [enc('e-1', '10:05')])))
    await settle()
    expect(flat(banner())).toContain(num7(akiko))
    expect(flat(main())).not.toContain('10:05')
    expect(flat(card())).toContain('本日の受付はありません。')
    const panel = await openPanel()
    await waitFor(() => expect(submit(panel).disabled).toBe(false))
    expect(flat(panel)).toContain(num7(akiko))
    expect(flat(main())).not.toContain('10:05')
  })

  it.each(entries)('TE-12（%s）：応答の patientId が開いている患者と違えば、行を1件も出さず「読めなかった」にする', async (entry, under) => {
    fakeServer({ list: [appt(jiro)], today: (p, n) => (n === under ? json(todayBody(taro, [enc('e-1', '10:05'), enc('e-2', '14:00')])) : todayOf(p, [])) })
    renderWorkspace()
    const area = await enter(entry, jiro)
    await waitFor(() => expect(flat(area())).toContain(FAILED))
    for (const time of ['10:05', '14:00']) expect(flat(main())).not.toContain(time)
    expectNoNone(entry)
  })
})

describe('#1302 TE-13 読めないときに「受付はありません」と出さない（UI-6-10）', () => {
  const failures: [string, () => Response | Promise<Response>][] = [
    ['500', () => json({}, 500)],
    ['404', () => problem(404, 'not-found')],
    ['通信の失敗', () => Promise.reject(new TypeError('offline'))],
    ['形の誤り（items がない）', () => json({ patientId: jiro.patientId, serviceDate: TODAY })],
    ['形の誤り（1件の受付時刻がない）', () => json(todayBody(jiro, [enc('e-1', '10:05'), enc('e-2', '14:00', { acceptedAt: undefined })]))],
    ['知らない状態の符号が1件ある', () => json(todayBody(jiro, [enc('e-1', '10:05'), enc('e-2', '14:00', { status: 'archived' })]))],
  ]
  for (const [entry, under] of entries)
    it.each(failures)(`TE-13（${entry}）：%s では「読めなかった」と次にすることと［読み直す］を出し、受付なしと読める文も一部の行も主な操作も出さない`, async (_, fail) => {
      fakeServer({ list: [appt(jiro)], booked: (p) => (entry === '［受付する］で開いた段' ? undefined : appointmentsOf([appt(p)])), today: (p, n) => (n === under ? fail() : todayOf(p, [])) })
      renderWorkspace()
      const area = await enter(entry, jiro)
      await waitFor(() => expect(flat(area())).toContain(FAILED + FAILED_NEXT))
      expect(within(area()).getAllByRole('button', { name: reread })).toHaveLength(1)
      expectNoNone(entry)
      for (const time of ['10:05', '14:00']) expect(flat(area())).not.toContain(time)
      expectNoPrimary(area(), entry)
      if (entry === '「本日」の札') {
        expect(opener().textContent).toBe('受付する')
        expect((opener() as HTMLButtonElement).disabled).toBe(false) // 読みの失敗で窓口を止めない
        expect((await within(card()).findByRole('button', { name: accept })).className).toBe(buttonClass('normal'))
      }
    })

  it('TE-13（札の読み込み中）：読み込み中と出し、受付なしと読める文を出さず、主な操作の形にしない。受付が決まるまで予約の表も出さない', async () => {
    const late = deferred<Response>()
    fakeServer({ booked: (p) => appointmentsOf([appt(p)]), today: () => late.promise })
    renderWorkspace()
    await openPatient(jiro)
    expect(within(card()).getByText('本日の受付を読み込んでいます…')).toBeTruthy()
    expectNoNone('読み込み中')
    expect(appointmentTable()).toBeNull()
    expect([opener().textContent, opener().className]).toEqual(['受付する', buttonClass('normal')])
    await act(async () => late.resolve(todayOf(jiro, [])))
    expect((await within(card()).findByRole('button', { name: accept })).className).toBe(buttonClass('primary'))
  })

  it.each(entries)('TE-13（%s）：401 は onUnauthorized を、開く理由でない 403 は onForbidden を呼ぶ。理由の窓は出さず、受付なしと読める文も出さない', async (entry, under) => {
    for (const [status, type] of [[401, 'unauthenticated'], [403, 'forbidden']] as const) {
      fakeServer({ list: [appt(jiro)], today: (p, n) => (n === under ? problem(status, type) : todayOf(p, [])) })
      const signals = renderWorkspace()
      await enter(entry, jiro)
      await waitFor(() => expect(status === 401 ? signals.unauthorized : signals.forbidden, `${status}`).toHaveBeenCalled())
      expect(status === 401 ? signals.forbidden : signals.unauthorized, `${status}`).not.toHaveBeenCalled()
      expect(screen.queryByRole('dialog')).toBeNull()
      expectNoNone(`${status}`)
      cleanup()
      vi.unstubAllGlobals()
    }
  })
})

describe('#1302 TE-14・TE-19・TE-20 古い読みを今の状態として出さない（HZ-007）', () => {
  it('TE-14：受け付ける前に始めた読み（0件）が、受け付けた後の読みの後に届いても、受付ありの表示が消えない', async () => {
    const first = deferred<Response>()
    const items: Json[] = []
    const calls = fakeServer({
      today: (p, n) => (n === 0 ? first.promise : todayOf(p, [...items])),
      post: () => {
        items.push(enc('e-1', '10:05', { department: internal, attendingPhysician: niro }))
        return created('e-1')
      },
    })
    renderWorkspace()
    await openPatient(jiro)
    const panel = await openPanel()
    await waitFor(() => expect(submit(panel).disabled).toBe(false))
    fill(panel)
    press(submit(panel))
    expect(await within(card()).findByText('本日の受付が1件あります。')).toBeTruthy()
    expect(sends(calls)).toHaveLength(1)
    await act(async () => first.resolve(todayOf(jiro, [])))
    await settle()
    expect(flat(card())).toContain('本日の受付が1件あります。')
    expect(flat(lineOf(encounterTable(), '10:05'))).toContain('内科')
    expectNoNone('古い読みの後')
    expect(opener().textContent).toBe('受付をもう1つ作る')
  })

  it.each(['受付する', accept])('TE-19：札で0件と読んだ後に、別の職員が別の診療科で受け付ける。画面を離れずに［%s］で段を開くと、読み直した受付が段の中に出る', async (name) => {
    const items: Json[] = []
    const calls = fakeServer({ booked: (p) => appointmentsOf([appt(p)]), today: (p) => todayOf(p, [...items]) })
    renderWorkspace()
    await openPatient(jiro)
    expect(await within(card()).findByText('本日の受付はありません。')).toBeTruthy()
    items.push(enc('e-1', '10:05'))
    press(await within(card()).findByRole('button', { name }))
    const panel = await findPanel()
    await waitFor(() => expect(flat(panel)).toContain(`この患者には、本日の受付が1件あります。・${line('10:05')}`))
    expect(flat(panel)).toContain(AGAIN)
    expect(todayReads(calls)).toHaveLength(2)
  })

  for (const [entry] of entries.slice(1)) {
    it(`TE-20（${entry}）：取消した受付だけなら段の中に「受付がある」と出さず、受付なしとも書かず、主な操作の形ですぐ送れる`, async () => {
      const calls = fakeServer({ list: [appt(jiro)], today: (p) => todayOf(p, [enc('e-1', '09:40', { status: 'cancelled' })]), post: () => created() })
      renderWorkspace()
      if (entry === '予約一覧から開いた段') await openFromList(jiro)
      else {
        await openPatient(jiro)
        await within(card()).findByText('いま、本日の受付はありません（取消 1件）。')
        await openPanel()
      }
      const panel = panelNow()
      fill(panel)
      await waitFor(() => expect(submit(panel).disabled).toBe(false))
      for (const t of ['本日の受付が', '09:40', '受付はありません', FAILED]) expect(flat(panel)).not.toContain(t)
      expect(submit(panel).className).toBe(buttonClass('primary'))
      press(submit(panel))
      await waitFor(() => expect(sends(calls)).toHaveLength(1))
    })

    it(`TE-20（${entry}）：取消した受付と取消でない受付があれば、段の中には取消でない方だけを出す`, async () => {
      fakeServer({ list: [appt(jiro)], today: (p) => todayOf(p, [enc('e-1', '09:40', { status: 'cancelled' }), enc('e-2', '10:05')]) })
      renderWorkspace()
      if (entry === '予約一覧から開いた段') await openFromList(jiro)
      else {
        await openPatient(jiro)
        await waitFor(() => expect(encounterTable()).not.toBeNull())
        await openPanel()
      }
      await waitFor(() => expect(flat(panelNow())).toContain(`この患者には、本日の受付が1件あります。・${line('10:05')}`))
      expect(flat(panelNow())).not.toContain('09:40')
      expect(submit(panelNow()).className).toBe(buttonClass('normal'))
    })
  }
})

describe('#1302 TE-16 受付を見る・受け付ける権限と、登録の途中（NFR-011・UI-5-7。HZ-001）', () => {
  const todayText = /受付/
  it('TE-16：管理栄養士では、今日の受付を読む要求を送らず、札に受付の有無に触れる文も、受け付けるボタンも出ない', async () => {
    const calls = fakeServer({ booked: (p) => appointmentsOf([appt(p, { kind: 'nutrition_guidance' })]), today: (p) => todayOf(p, [enc('e-1', '10:05')]) })
    renderWorkspace(dietitianPermissions)
    await openPatient(hanako) // 同一人物の疑いの印があっても、受付の文（9.6）は出さない
    await within(card()).findByText(/10:00/)
    expect(todayReads(calls)).toHaveLength(0)
    expect(flat(card())).not.toMatch(todayText)
    expect(acceptButtons()).toHaveLength(0)
  })

  it('TE-16（9.7：職種の名前でなく権限で決める）：管理栄養士と受付の権限を兼ねる職員には出る。見るだけの権限なら、受付は出るが受け付けるボタンがない', async () => {
    fakeServer({ today: (p) => todayOf(p, [enc('e-1', '10:05')]) })
    renderWorkspace([...dietitianPermissions, 'appointment.manage', 'appointment.manage.view'])
    await openPatient(jiro)
    expect(await within(card()).findByText('本日の受付が1件あります。')).toBeTruthy()
    expect(opener().textContent).toBe('受付をもう1つ作る')
    cleanup()
    renderWorkspace(['patient.basic.read', 'appointment.manage.view'])
    await openPatient(jiro)
    expect(await within(card()).findByText('本日の受付が1件あります。')).toBeTruthy()
    expect(acceptButtons()).toHaveLength(0)
  })

  it('TE-16：登録の途中（同じ人かを決める前）は、受付の行は出すが、受け付けるボタンも受付を開くボタンも画面のどこにもない。読めないときも受付を頼まない', async () => {
    let fail = false
    fakeServer({
      booked: (p) => appointmentsOf([appt(p)]),
      today: (p) => (fail ? json({}, 500) : todayOf(p, [enc('e-1', '10:05', { status: 'pre_examined' })])),
      post: (url) => (url === '/api/patients' ? problem(409, 'duplicate-candidates', { candidates: [{ ...hanako, hasSameKana: false, hasActiveIdentityLink: true, lastVisitDate: null }], truncated: false, visitInfoAvailable: false }) : undefined),
    })
    renderWorkspace([...clerkPermissions, 'billing.operate.view', 'preinterview.record', 'record.physician.write', 'record.physician.write.view'])
    nav('新しい患者を登録する')
    fireEvent.change(screen.getByLabelText('氏名（漢字またはアルファベット）*'), { target: { value: '試験 花子' } })
    fireEvent.change(screen.getByLabelText('氏名（カナ）*'), { target: { value: 'シケン ハナコ' } })
    fireEvent.change(screen.getByLabelText('生年月日*'), { target: { value: '19900202' } })
    fireEvent.click(screen.getByRole('radio', { name: '女' }))
    press(screen.getByRole('button', { name: '登録する' }))
    const compare = async () => {
      press(await screen.findByRole('button', { name: /0012365 を開いて確かめる/ }))
      await screen.findByRole('region', { name: /登録の途中です/ })
    }
    await compare()
    await waitFor(() => expect(encounterTable()).not.toBeNull())
    const row = lineOf(encounterTable(), '10:05')
    expect(flat(row)).toContain('予診済み')
    expect(within(row).queryAllByRole('button')).toHaveLength(0)
    expect(flat(within(row).getAllByRole('cell').at(-1))).toBe('―')
    expect(within(card()).queryAllByRole('button').map((b) => b.textContent)).toEqual([])
    expect(acceptButtons()).toHaveLength(0)
    expect(within(card()).getByText('先に、同じ人かどうかを決めてください。')).toBeTruthy()
    // 9.6：登録の途中は、相手の患者を開くことを頼まない
    expect(flat(card())).toContain(`この患者ID（${num7(hanako)}）の受付だけを出しています。同一人物の疑いの印の相手の受付は出ません。`)
    expect(flat(card())).not.toContain('相手の患者を開いて')

    press(screen.getByRole('button', { name: '別の人だった：登録に戻る' }))
    fail = true
    await compare()
    await waitFor(() => expect(flat(card())).toContain(FAILED))
    expect(flat(card())).not.toContain('受け付けて')
    expect(acceptButtons()).toHaveLength(0)
    expectNoNone('登録の途中の失敗')
  })
})

describe('#1302 TE-17・TE-18 受付の段の中の知らせ（予約一覧から始まる道では、これだけが守り）', () => {
  for (const [entry, under] of entries.slice(1)) {
    it(`TE-17（${entry}）：読み込み中は、送信のボタンも Enter も送らない。届いて0件なら、何も出さずにすぐ送れる`, async () => {
      const late = deferred<Response>()
      const calls = fakeServer({ list: [appt(jiro)], today: (p, n) => (n === under ? late.promise : todayOf(p, [])), post: () => created() })
      renderWorkspace()
      const panel = (await enter(entry, jiro))()
      fill(panel)
      expect(flat(panel)).toContain(CHECKING)
      expect(flat(panel)).toContain('本日の受付を確かめ終わると押せます')
      expect(submit(panel).disabled).toBe(true)
      fireEvent.click(submit(panel))
      enterOn(within(panel).getByLabelText(/^担当医/))
      await settle()
      expect(sends(calls)).toHaveLength(0)
      await act(async () => late.resolve(todayOf(jiro, [])))
      expect(flat(panel)).not.toContain(CHECKING)
      expect(submit(panel).disabled).toBe(false)
      press(submit(panel))
      await waitFor(() => expect(sends(calls)).toHaveLength(1))
    })

    it(`TE-17（${entry}）：10秒で読めなければ、その旨を出して送れるようにする。その後に同じ回の応答が届けば、段の中に受付が出る`, async () => {
      const clock = stopClock()
      fakeTimeouts()
      const late = deferred<Response>()
      const calls = fakeServer({ list: [appt(jiro)], today: (p, n) => (n === under ? late.promise : todayOf(p, [])), post: () => created() })
      renderWorkspace()
      const panel = (await enter(entry, jiro))()
      fill(panel)
      await pass(7_000)
      expect(flat(panel)).toContain(CHECKING)
      expect(submit(panel).disabled).toBe(true)
      await pass(3_100)
      expect(flat(panel)).toContain(FAILED + FAILED_NEXT)
      expect(flat(panel)).not.toContain(CHECKING)
      expect(submit(panel).disabled).toBe(false)
      expect(submit(panel).className).toBe(buttonClass('normal'))
      await act(async () => late.resolve(todayOf(jiro, [enc('e-1', '10:05')])))
      await settle()
      expect(flat(panel)).toContain(line('10:05'))
      expect(flat(panel)).not.toContain(FAILED)
      expect(todayReads(calls)).toHaveLength(under + 1) // 時間切れの後に、勝手に読み直していない
      clock.now += 1001
      press(submit(panel))
      await waitFor(() => expect(sends(calls)).toHaveLength(1))
    })
  }

  it('TE-17（札）：札でも10秒で「読めなかった」とし、その後に同じ回の応答が届けば受付の表に替える。［読み直す］を押した後なら、前の回の応答は捨てる', async () => {
    fakeTimeouts()
    const held = [deferred<Response>(), deferred<Response>()]
    fakeServer({ today: (_p, n) => held[n]?.promise })
    renderWorkspace()
    await openPatient(jiro)
    await pass(10_100)
    expect(flat(card())).toContain(FAILED)
    press(within(card()).getByRole('button', { name: reread }))
    await settle()
    expect(flat(card())).toContain('本日の受付を読み込んでいます…')
    await act(async () => held[0]?.resolve(todayOf(jiro, [enc('e-old', '08:15')])))
    expect(flat(card())).not.toContain('08:15')
    await pass(10_100)
    expect(flat(card())).toContain(FAILED)
    await act(async () => held[1]?.resolve(todayOf(jiro, [enc('e-1', '10:05')])))
    await waitFor(() => expect(flat(lineOf(encounterTable(), '10:05'))).toContain('糖尿病内科'))
    expect(flat(card())).not.toContain(FAILED)
  })

  it.each([1, 2])('TE-18：糖尿病内科で受付済みの患者を、予約一覧の内科の予約から開く。段の中に今日の受付が %i件とも出て、始まるときの要求は1回。送信のボタンは主な操作の形でない', async (count) => {
    const items = [enc('e-1', '10:05', { status: 'pre_examined' }), enc('e-2', '14:00', { department: internal, attendingPhysician: niro })].slice(0, count)
    const calls = fakeServer({ list: [appt(jiro)], today: (p) => todayOf(p, items) })
    renderWorkspace()
    await openFromList(jiro)
    const panel = panelNow()
    await waitFor(() => expect(flat(panel)).toContain(`この患者には、本日の受付が${count}件あります。`))
    expect(flat(panel)).toContain(line('10:05', '糖尿病内科', '試験一郎', '予診済み'))
    if (count === 2) expect(flat(panel)).toContain(line('14:00', '内科', '試験二郎'))
    expect(flat(panel)).toContain(AGAIN)
    expect(within(panel).getAllByRole('status').map(flat).join()).toContain(`本日の受付が${count}件あります。`)
    expect(submit(panel).className).toBe(buttonClass('normal'))
    expect(todayReads(calls)).toHaveLength(1)
    // ［やめる］で札に戻ると、受付の表と、その受付を開くための行がある
    press(within(panel).getByRole('button', { name: 'やめる' }))
    expect(encounterTable()).not.toBeNull()
    expect(document.activeElement).not.toBe(document.body)
  })
})

describe('#1302 TE-21 どの順番で操作し、応答が届いても、出ている受付は、開いている患者の最後に始めた読みのものだけ（HZ-001・HZ-007。主な防御）', () => {
  it.each([1302, 820, 31])('TE-21（順番を変えても成り立つ。種 %i）', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(random() * xs.length)] as T
    type Read = { p: Patient; time: string; d: ReturnType<typeof deferred<Response>>; state: 'pending' | 'ok' | 'failed' }
    const reads: Read[] = []
    const booked: (() => void)[] = []
    // 受付の時刻は回ごとに違う値（10:00 から1分ずつ。60回を超えたら 11 時台）。予約は 07:30 だけで、受付の時刻と重ならない。
    const timeOf = (n: number) => `${10 + Math.floor(n / 60)}:${String(n % 60).padStart(2, '0')}`
    fakeServer({
      today: (p, n) => {
        const read: Read = { p, time: timeOf(n), d: deferred<Response>(), state: 'pending' }
        reads.push(read)
        return read.d.promise
      },
      booked: (p) => {
        const d = deferred<Response>()
        booked.push(() => d.resolve(appointmentsOf([appt(p, { startTime: '07:30' })])))
        return d.promise
      },
    })
    renderWorkspace()
    const people = [taro, jiro, akiko]
    const log: string[] = []
    const done: Record<string, number> = { 開く: 0, '応答（受付あり）': 0, '応答（失敗）': 0, 予約の応答: 0, 段を開く: 0, 段をやめる: 0, 読み直す: 0 }
    let now = pick(people)
    let since = 0
    await openPatient(now)

    const check = () => {
      const at = `種 ${seed}：${log.join(' → ')}`
      const last = reads.at(-1)
      expect(last?.p, `${at}（患者を開いた後に、その患者の読みが始まっていない）`).toBe(now)
      expect(reads.length, at).toBeGreaterThan(since)
      const shown = (flat(card()).match(/1[01]:\d\d/g) ?? []).filter((t, i, xs) => xs.indexOf(t) === i)
      expect(shown, at).toEqual(last?.state === 'ok' ? [last.time] : [])
      if (last?.state !== 'ok') expectNoNone(at)
      expect(flat(banner()), at).toContain(num7(now))
    }
    const steps: Record<string, { can: () => boolean; run: () => Promise<void> }> = {
      開く: {
        can: () => true,
        run: async () => {
          now = pick(people.filter((p) => p !== now))
          since = reads.length
          log.push(now.patientId)
          await openPatient(now)
        },
      },
      '応答（受付あり）': { can: () => reads.some((r) => r.state === 'pending'), run: () => deliver('ok') },
      '応答（失敗）': { can: () => reads.some((r) => r.state === 'pending'), run: () => deliver('failed') },
      予約の応答: { can: () => booked.length > 0, run: async () => void (await act(async () => booked.splice(Math.floor(random() * booked.length), 1)[0]?.())) },
      段を開く: { can: () => queryPanel() === null, run: async () => void (await openPanel()) },
      段をやめる: { can: () => queryPanel() !== null, run: async () => press(within(panelNow()).getByRole('button', { name: 'やめる' })) },
      読み直す: {
        can: () => within(card()).queryByRole('button', { name: reread }) !== null,
        run: async () => {
          press(within(card()).getByRole('button', { name: reread }))
          await settle()
        },
      },
    }
    async function deliver(state: 'ok' | 'failed') {
      const read = pick(reads.filter((r) => r.state === 'pending'))
      read.state = state
      log.push(`${read.p.patientId}の${read.time}`)
      await act(async () => read.d.resolve(state === 'ok' ? todayOf(read.p, [enc(`e-${read.time}`, read.time)]) : json({}, 500)))
      await settle()
    }

    check()
    for (let i = 0; i < 40; i++) {
      const names = Object.keys(steps).filter((k) => steps[k]?.can() === true)
      // まだ1度も通っていない操作を先に選び、残りを乱数で選ぶ
      const fresh = names.filter((k) => done[k] === 0)
      const name = fresh.length > 0 && random() < 0.5 ? pick(fresh) : pick(names)
      log.push(name)
      await steps[name]?.run()
      done[name] = (done[name] ?? 0) + 1
      check()
    }
    expect(Object.entries(done).filter(([, n]) => n === 0), '1度も通っていない操作がある').toEqual([])
    // 残りを全部、逆の順に届ける（最後に始めた読みが先に届く）
    for (const read of reads.filter((r) => r.state === 'pending').reverse()) {
      read.state = 'ok'
      await act(async () => read.d.resolve(todayOf(read.p, [enc(`e-${read.time}`, read.time)])))
      await settle()
      check()
    }
  })
})

describe('#1302 TE-22・TE-34 日付：受付の serviceDate と予約の serverToday（日付が変わる時刻。端末の日付で埋めない）', () => {
  it('TE-22：食い違えば両方を1回だけ読み直し、合えばその日付で出す。読み直す前の行は出さない', async () => {
    const calls = fakeServer({
      today: (p, n) => (n === 0 ? todayOf(p, [enc('e-old', '08:15')]) : todayOf(p, [enc('e-1', '10:05')], { serviceDate: '2026-12-07' })),
      booked: () => appointmentsOf([], { serverToday: '2026-12-07' }),
    })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(flat(lineOf(encounterTable(), '10:05'))).toContain('糖尿病内科'))
    expect(heading()).toBe('本日2026/12/07（月）')
    expect(flat(card())).not.toContain('08:15')
    expect([todayReads(calls).length, bookedReads(calls).length]).toEqual([2, 2])
  })

  it('TE-22・TE-34：読み直してもまだ食い違えば、受付も予約も「読めなかった」（1つの知らせ）。見出しは「本日」だけで、要求を繰り返さない', async () => {
    const calls = fakeServer({ today: (p) => todayOf(p, [enc('e-1', '10:05')]), booked: (p) => appointmentsOf([appt(p, { serviceDate: '2026-12-07' })], { serverToday: '2026-12-07' }) })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(flat(card())).toContain(FAILED_BOTH))
    for (let i = 0; i < 5; i++) await settle()
    expect([todayReads(calls).length, bookedReads(calls).length]).toEqual([2, 2])
    expect(heading()).toBe('本日')
    expect(flat(card())).not.toContain('10:05')
    expect(within(card()).getAllByRole('button', { name: reread })).toHaveLength(1)
    expectNoNone('食い違いのまま')
  })

  it('TE-34：見出しの日付は、受付と予約のどちらか一方が読めれば出る。どちらも読めていない間と、両方の失敗では「本日」だけ', async () => {
    const [encounters, appointments] = [deferred<Response>(), deferred<Response>()]
    fakeServer({ today: (p) => (p === jiro ? encounters.promise : p === akiko ? json({}, 500) : todayOf(p, [])), booked: (p) => (p === jiro ? appointments.promise : p === akiko ? appointmentsOf([]) : json({}, 500)) })
    renderWorkspace()
    await openPatient(jiro)
    expect(heading()).toBe('本日')
    await act(async () => encounters.resolve(todayOf(jiro, [])))
    await waitFor(() => expect(heading()).toBe(`本日${TODAY_TEXT}`)) // 予約はまだ読み込み中
    await act(async () => appointments.resolve(json({}, 500)))
    expect(heading()).toBe(`本日${TODAY_TEXT}`)
    await openPatient(akiko) // 受付だけが読めない
    await waitFor(() => expect(flat(card())).toContain(FAILED))
    expect(heading()).toBe(`本日${TODAY_TEXT}`)
    await openPatient(haruko) // 予約だけが読めない
    await waitFor(() => expect(heading()).toBe(`本日${TODAY_TEXT}`))
  })
})

describe('#1302 TE-23 開く理由（REQ-702）：理由の窓で選んだ理由は、その患者の読み直しに1回だけ使う（HZ-006・HZ-007）', () => {
  const reasonDialog = () => screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
  const needsReason = () => problem(403, 'access-reason-required')
  const choose = async () => {
    const dialog = await reasonDialog()
    fireEvent.click(within(dialog).getByRole('radio', { name: '結果の確認と連絡' }))
    fireEvent.click(within(dialog).getByRole('button', { name: '開く' }))
  }

  it.each(entries)('TE-23（%s）：理由を選ぶと、その理由で1回だけ読み直して受付が出る', async (entry, under) => {
    const calls = fakeServer({ list: [appt(jiro)], today: (p, n, reason) => (n >= under ? (reason === null ? needsReason() : todayOf(p, [enc('e-1', '10:05')])) : todayOf(p, [])) })
    const signals = renderWorkspace()
    const area = await enter(entry, jiro)
    await reasonDialog()
    expectNoNone('理由の窓が出ている間')
    await choose()
    await waitFor(() => expect(flat(area())).toContain('10:05'))
    expect(todayReads(calls).map((c) => new URL(c.url, 'http://x').searchParams.get('accessReason')).slice(under)).toEqual([null, 'result_followup'])
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(signals.forbidden).not.toHaveBeenCalled()
  })

  it.each(entries)('TE-23（%s）：理由を選ばずに閉じれば「読めなかった」扱いにし、読み直しを送らない。選んでもまた理由を求められたら、窓を繰り返さない', async (entry, under) => {
    const calls = fakeServer({ list: [appt(jiro)], today: (p, n) => (n >= under ? needsReason() : todayOf(p, [])) })
    renderWorkspace()
    const area = await enter(entry, jiro)
    fireEvent.click(within(await reasonDialog()).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(flat(area())).toContain(FAILED))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(todayReads(calls)).toHaveLength(under + 1)
    expectNoNone('理由を選ばなかった後')
    // ［読み直す］でもう一度選べる。選んだ理由でも断られたら「読めなかった」で終わる
    press(within(area()).getByRole('button', { name: reread }))
    await choose()
    await waitFor(() => expect(flat(area())).toContain(FAILED))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(todayReads(calls)).toHaveLength(under + 3)
  })

  it.each(entries)('TE-23（%s）：理由の窓を待つ間に別の患者を開けば、窓を閉じ、理由も結果も当てない', async (entry, under) => {
    const asked = deferred<Response>()
    const detailOfB = deferred<Response>()
    const calls = fakeServer({ list: [appt(jiro)], detail: (p) => (p === akiko ? detailOfB.promise : undefined), today: (p, n) => (n === under ? asked.promise : todayOf(p, p === akiko ? [enc('e-b', '14:00')] : [])) })
    renderWorkspace()
    await enter(entry, jiro)
    await startOpening(akiko)
    await act(async () => asked.resolve(needsReason()))
    await act(async () => detailOfB.resolve(defaultDetail(akiko)))
    await opened(akiko)
    await waitFor(() => expect(flat(lineOf(encounterTable(), '14:00'))).toContain('糖尿病内科'))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(todayReads(calls, jiro)).toHaveLength(under + 1)
    expect(todayReads(calls).filter((c) => c.url.includes('accessReason'))).toHaveLength(0)
  })

  it.each(entries)('TE-23（%s）：理由を選んだ後の読み直しを待つ間に別の患者を開けば、その結果を当てない', async (entry, under) => {
    const again = deferred<Response>()
    const calls = fakeServer({ list: [appt(jiro)], today: (p, n, reason) => (p === akiko ? todayOf(p, []) : n < under ? todayOf(p, []) : reason === null ? needsReason() : again.promise) })
    renderWorkspace()
    await enter(entry, jiro)
    await choose()
    await waitFor(() => expect(todayReads(calls, jiro)).toHaveLength(under + 2))
    await openPatient(akiko)
    await act(async () => again.resolve(todayOf(jiro, [enc('e-1', '10:05')])))
    await settle()
    expect(flat(card())).toContain('本日の受付はありません。')
    expect(flat(main())).not.toContain('10:05')
    expect(todayReads(calls, akiko).filter((c) => c.url.includes('accessReason'))).toHaveLength(0)
  })
})

describe('#1302 TE-24 受付と予約の片方だけが読めないとき、読めた方を出し、読めない方だけを知らせる', () => {
  it('TE-24：受付は読めず予約は読めた：予約の行と、受付だけの知らせ。受け付ける操作は通常の形。［読み直す］は受付だけを読む', async () => {
    let fail = true
    const calls = fakeServer({ booked: (p) => appointmentsOf([appt(p)]), today: (p) => (fail ? json({}, 500) : todayOf(p, [enc('e-1', '10:05')])) })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(flat(card())).toContain(FAILED + FAILED_NEXT))
    expect(flat(card())).not.toContain(FAILED_BOTH)
    expect(within(lineOf(appointmentTable(), '10:00')).getByRole('button', { name: accept }).className).toBe(buttonClass('normal'))
    expect(opener().className).toBe(buttonClass('normal'))
    const before = [todayReads(calls).length, bookedReads(calls).length] as [number, number]
    fail = false
    press(within(card()).getByRole('button', { name: reread }))
    await waitFor(() => expect(encounterTable()).not.toBeNull())
    expect([todayReads(calls).length, bookedReads(calls).length]).toEqual([before[0] + 1, before[1]])
    expect(flat(card())).not.toContain(FAILED)
    await waitFor(() => expect(document.activeElement).not.toBe(document.body))
  })

  it('TE-24：受付は読めて予約は読めない：受付の行は残り、予約だけを知らせる。受付があるときは、もう一度の受付を頼まない。［読み直す］は予約だけを読む', async () => {
    let fail = true
    const calls = fakeServer({ booked: (p) => (fail ? json({}, 500) : appointmentsOf([appt(p)])), today: (p) => todayOf(p, p === jiro ? [enc('e-1', '10:05')] : []) })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(flat(card())).toContain('この患者の本日の予約を読み込めませんでした。予約は予約一覧で確かめてください。'))
    expect(flat(card())).not.toContain('受け付けてください')
    expect(flat(lineOf(encounterTable(), '10:05'))).toContain('糖尿病内科')
    expect(flat(card())).not.toContain('本日の予約はありません')
    expect([opener().textContent, opener().className]).toEqual(['受付をもう1つ作る', buttonClass('normal')])
    await openPatient(akiko) // 0件のときは今の文のまま
    await waitFor(() => expect(flat(card())).toContain('この患者の本日の予約を読み込めませんでした。予約のある患者は、予約一覧から受け付けてください。'))
    expect(flat(card())).toContain('本日の受付はありません。')
    expect(opener().className).toBe(buttonClass('normal'))
    const before = [todayReads(calls).length, bookedReads(calls).length] as [number, number]
    fail = false
    press(within(card()).getByRole('button', { name: reread }))
    await waitFor(() => expect(appointmentTable()).not.toBeNull())
    expect([todayReads(calls).length, bookedReads(calls).length]).toEqual([before[0], before[1] + 1])
  })

  it('TE-24：どちらも読めなければ、知らせは1つで［読み直す］も1つ。両方を読む', async () => {
    let fail = true
    const calls = fakeServer({ booked: (p) => (fail ? json({}, 500) : appointmentsOf([appt(p)])), today: (p) => (fail ? json({}, 500) : todayOf(p, [enc('e-1', '10:05')])) })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(flat(card())).toContain(FAILED_BOTH))
    expect(flat(card())).not.toContain('この患者の本日の予約を読み込めませんでした')
    expectNoNone('両方の失敗')
    expect(flat(card())).not.toContain('本日の予約はありません')
    expectNoPrimary(card(), '両方の失敗')
    fail = false
    press(within(card()).getByRole('button', { name: reread }))
    await waitFor(() => expect(encounterTable()).not.toBeNull())
    await waitFor(() => expect(appointmentTable()).not.toBeNull())
    expect([todayReads(calls).length, bookedReads(calls).length]).toEqual([2, 2])
  })
})

describe('#1302 TE-25〜TE-27 出ている受付が、来院した方のものかを確かめる手がかり（HZ-108・HZ-004）', () => {
  it('TE-25：札の行と段の行の両方で、受付ごとの受付時刻・診療科・担当医が入れ替わらない。担当医の名前がなければ「（名前のない職員）」とし、行を落とさない', async () => {
    fakeServer({ today: (p) => todayOf(p, [enc('e-1', '10:05'), enc('e-2', '14:00', { department: internal, attendingPhysician: niro, status: 'in_examination' }), enc('e-3', '15:30', { attendingPhysician: { staffId: 'd-9', displayName: null } })]) })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(encounterTable()).not.toBeNull())
    const cells = (time: string) => within(lineOf(encounterTable(), time)).getAllByRole('cell').slice(0, 3).map(flat)
    expect(cells('10:05')).toEqual(['10:05', '糖尿病内科', '試験一郎'])
    expect(cells('14:00')).toEqual(['14:00', '内科', '試験二郎'])
    expect(cells('15:30')).toEqual(['15:30', '糖尿病内科', '（名前のない職員）'])
    const panel = await openPanel()
    await waitFor(() => expect(flat(panel)).toContain('この患者には、本日の受付が3件あります。'))
    for (const text of [line('10:05'), line('14:00', '内科', '試験二郎', '診察中'), line('15:30', '糖尿病内科', '（名前のない職員）')]) expect(flat(panel)).toContain(text)
  })

  const LINKED = (p: Patient) => `この患者ID（${num7(p)}）の受付だけを出しています。同一人物の疑いの印の相手の受付は、相手の患者を開いて確かめてください。`
  const states: [string, (p: Patient) => Response | Promise<Response>, string][] = [
    ['受付が1件', (p) => todayOf(p, [enc('e-1', '10:05')]), '本日の受付が1件あります。'],
    ['0件', (p) => todayOf(p, []), '本日の受付はありません。'],
    ['取消だけ', (p) => todayOf(p, [enc('e-1', '09:40', { status: 'cancelled' })]), 'いま、本日の受付はありません（取消1件）。'],
    ['読み込み中', () => new Promise<Response>(() => undefined), '本日の受付を読み込んでいます…'],
    ['読めなかった', () => json({}, 500), FAILED],
  ]
  it.each(states)('TE-26：有効な同一人物の疑いの印がある患者では、%s でも、開いている患者の患者IDでその文が出る。相手の患者の受付は読まない', async (_, answer, shown) => {
    const calls = fakeServer({ today: (p) => answer(p) })
    renderWorkspace()
    await openPatient(hanako)
    await waitFor(() => expect(flat(card())).toContain(shown))
    expect(flat(card())).toContain(LINKED(hanako))
    expect(todayReads(calls, haruko)).toHaveLength(0)
    expect(flat(card())).not.toContain(num7(haruko))
    await openPatient(haruko) // 相手を開けば、相手の患者IDになる
    await waitFor(() => expect(flat(card())).toContain(LINKED(haruko)))
    expect(flat(card())).not.toContain(num7(hanako))
  })

  it('TE-26：印のない患者と、外した印だけの患者では出ない', async () => {
    fakeServer({ today: (p) => todayOf(p, [enc('e-1', '10:05')]) })
    renderWorkspace()
    for (const p of [jiro, akiko]) {
      await openPatient(p)
      await waitFor(() => expect(encounterTable()).not.toBeNull())
      expect(flat(card())).not.toContain('の受付だけを出しています')
    }
  })

  it.each(states)('TE-27：同じ読みの患者がいるとき、「来院した方の話と合うか」の文は、取消でない受付があるときだけ出る（%s）', async (state, answer, shown) => {
    fakeServer({ today: (p) => answer(p) })
    renderWorkspace()
    await openPatient(taro)
    await waitFor(() => expect(flat(card())).toContain(shown))
    const text = '同じ読みの患者がいます。受付の時刻・診療科・担当医が、来院した方の話と合うかを確かめてください。'
    if (state === '受付が1件') expect(flat(card())).toContain(text)
    else expect(flat(card())).not.toContain('来院した方の話と合うか')
    await openPatient(jiro) // 同じ読みの患者がいなければ出ない
    await waitFor(() => expect(flat(card())).toContain(shown))
    expect(flat(card())).not.toContain('来院した方の話と合うか')
  })
})

describe('#1302 TE-30 送信中・結果が分からない間は、今送った受付を「既にある受付」と読ませない（HZ-201・UI-6-8）', () => {
  const UNKNOWN = '受付できたかどうか確かめられませんでした。'
  /** 10秒で「読めなかった」になった段から送り、今日の受付の応答（late）と、受付の作成の応答（post の1回目）を待たせる。 */
  async function sendWhileUnread(second: () => Response = () => problem(400, 'validation')) {
    const clock = stopClock()
    fakeTimeouts()
    const late = deferred<Response>()
    const first = deferred<Response>()
    const calls = fakeServer({ list: [appt(jiro)], today: (p, n) => (n === 0 ? late.promise : todayOf(p, [enc('e-9', '12:34')])), post: (_u, _b, n) => (n === 0 ? first.promise : second()) })
    const signals = renderWorkspace()
    await openFromList(jiro)
    const panel = panelNow()
    fill(panel)
    await pass(10_100)
    expect(flat(panel)).toContain(FAILED + FAILED_NEXT)
    clock.now += 1001
    press(submit(panel))
    await settle()
    expect(sends(calls)).toHaveLength(1)
    return { calls, signals, panel, late, first, clock }
  }
  /** 読めなかった事実は残り、［読み直す］と受付を頼む文は出ない。 */
  const expectStill = (panel: HTMLElement, where: string) => {
    expect(flat(panel), where).toContain(FAILED)
    expect(flat(panel), where).not.toContain(FAILED_NEXT)
    expect(within(panel).queryAllByRole('button', { name: reread }), where).toHaveLength(0)
    expect(flat(panel), where).not.toContain('11:20')
    expect(flat(panel), where).not.toContain(AGAIN)
  }

  it('TE-30：送信中と結果が分からない間に今日の受付が届いても、知らせは変わらない。入力に戻ったら、届いていた分が出る。確かめ直しは同じ requestId・同じ中身で送る', async () => {
    const { calls, panel, late, first } = await sendWhileUnread()
    expectStill(panel, '送信中')
    await act(async () => late.resolve(todayOf(jiro, [enc('e-1', '11:20', { department: internal })])))
    await settle()
    expectStill(panel, '送信中に届いた後')
    await act(async () => first.reject(new TypeError('offline')))
    await waitFor(() => expect(flat(panel)).toContain(UNKNOWN))
    expectStill(panel, '結果が分からない間')
    press(within(panel).getByRole('button', { name: '受付されたか確かめる' }))
    await waitFor(() => expect(flat(panel)).toContain('受付できませんでした'))
    expect(sends(calls)).toHaveLength(2)
    expect(sends(calls)[1]?.body).toEqual(sends(calls)[0]?.body)
    await waitFor(() => expect(flat(panel)).toContain(line('11:20', '内科')))
    expect(flat(panel)).toContain(AGAIN)
    expect(flat(panel)).not.toContain(FAILED)
  })

  it('TE-30：受付がある知らせから送ると、送信中と結果が分からない間は受付の行は残り、［やめる］を頼む最後の1文だけが消える', async () => {
    const clock = stopClock()
    const first = deferred<Response>()
    fakeServer({ list: [appt(jiro)], today: (p) => todayOf(p, [enc('e-1', '10:05')]), post: () => first.promise })
    renderWorkspace()
    await openFromList(jiro)
    const panel = panelNow()
    await waitFor(() => expect(flat(panel)).toContain(AGAIN))
    fill(panel)
    clock.now += 1001
    press(submit(panel))
    await settle()
    for (const [where, step] of [['送信中', async () => undefined], ['結果が分からない間', async () => void (await act(async () => first.reject(new TypeError('offline'))))]] as const) {
      await step()
      await settle()
      expect(flat(panel), where).toContain(line('10:05'))
      expect(flat(panel), where).not.toContain('［やめる］を押し')
    }
    expect(flat(panel)).toContain(UNKNOWN)
  })

  it('TE-30：結果が分からない間に 401 が届いたら、入力に戻るのを待たずに onUnauthorized を呼ぶ（患者の情報を残さない）。開く理由でない 403 も同じ', async () => {
    for (const [status, type] of [[401, 'unauthenticated'], [403, 'forbidden']] as const) {
      const { signals, panel, late, first } = await sendWhileUnread()
      await act(async () => first.reject(new TypeError('offline')))
      await waitFor(() => expect(flat(panel)).toContain(UNKNOWN))
      expect(signals.unauthorized).not.toHaveBeenCalled()
      await act(async () => late.resolve(problem(status, type)))
      await settle()
      expect(status === 401 ? signals.unauthorized : signals.forbidden, `${status}`).toHaveBeenCalled()
      cleanup()
      vi.useRealTimers()
      vi.restoreAllMocks()
      vi.unstubAllGlobals()
    }
  })

  const queryReason = () => screen.queryByRole('dialog', { name: /この患者を開く理由を選んでください/ })
  it('TE-30：結果が分からない間に「開く理由が要る」と届いても窓を出さず、入力に戻ってから出す', async () => {
    const { panel, late, first } = await sendWhileUnread()
    await act(async () => late.resolve(problem(403, 'access-reason-required')))
    await act(async () => first.reject(new TypeError('offline')))
    await waitFor(() => expect(flat(panel)).toContain(UNKNOWN))
    expect(queryReason()).toBeNull()
    press(within(panel).getByRole('button', { name: '受付されたか確かめる' }))
    await waitFor(() => expect(queryReason()).not.toBeNull())
  })

  it('TE-30：その間に受け付けられて段が閉じたら、理由の窓は出さず、受け付けた後の読みだけが出る', async () => {
    const { late, first } = await sendWhileUnread()
    await act(async () => late.resolve(problem(403, 'access-reason-required')))
    await act(async () => first.resolve(created('e-9')))
    expect(await within(card()).findByText(/^受付しました：患者ID 0012381/)).toBeTruthy()
    await waitFor(() => expect(flat(lineOf(encounterTable(), '12:34'))).toContain('糖尿病内科'))
    expect(queryReason()).toBeNull()
  })
})

describe('#1302 TE-31 予約から作った受付を、別の来院に見せない（HZ-204・HZ-206）', () => {
  const arrived = (id: string, startTime: string, encounterId: string, over: Json = {}) => appt(jiro, { appointmentId: id, startTime, status: 'arrived', encounterId, ...over })
  const kindOf = (time: string) => flat(within(lineOf(encounterTable(), time)).getAllByRole('cell')[3])
  const actionOf = (time: string) => flat(within(lineOf(appointmentTable(), time)).getAllByRole('cell').at(-1))

  it('TE-31：受付2件・予約2件（受け付けた順と予約の順が逆）で、「再診（予約 10:00 から）」と「10:05 の受付」が入れ替わらない。受診済みの予約も同じ。予約でない受付には添えない', async () => {
    fakeServer({
      today: (p) => todayOf(p, [enc('e-1', '09:50', { appointmentId: 'a-1100' }), enc('e-2', '10:05', { appointmentId: 'a-1000', department: internal }), enc('e-3', '15:30', { visitKind: 'first' })]),
      booked: () => appointmentsOf([arrived('a-1000', '10:00', 'e-2'), arrived('a-1100', '11:00', 'e-1', { status: 'fulfilled', department: diabetes })]),
    })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(kindOf('09:50')).toBe('再診（予約11:00から）'))
    expect(kindOf('10:05')).toBe('再診（予約10:00から）')
    expect(kindOf('15:30')).toBe('初診')
    expect([actionOf('10:00'), actionOf('11:00')]).toEqual(['10:05の受付', '09:50の受付'])
    expect(within(appointmentTable() as HTMLElement).queryAllByRole('button')).toHaveLength(0)
    expect(within(appointmentTable() as HTMLElement).getAllByRole('columnheader').map(flat)[0]).toBe('予約時刻')
  })

  it('TE-31：同じ予約の受付が、取消したものと受け付け直したものの2件なら、予約の行には取消でない方の時刻を出す', async () => {
    fakeServer({ today: (p) => todayOf(p, [enc('e-1', '09:50', { appointmentId: 'a-1000', status: 'cancelled' }), enc('e-2', '10:05', { appointmentId: 'a-1000' })]), booked: () => appointmentsOf([arrived('a-1000', '10:00', 'e-2')]) })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(actionOf('10:00')).toBe('10:05の受付'))
  })

  it('TE-31：対応する受付が見つからない「来院」の予約は、今のまま［受付一覧で見る］。食い違いのある予約の行は「要確認：」のままで、「〇〇 の受付」にも、受付の行の「予約 〇〇 から」にもしない', async () => {
    let items: Json[] = []
    fakeServer({ today: (p) => todayOf(p, items), booked: (p) => appointmentsOf(p === jiro ? [arrived('a-1000', '10:00', 'e-7')] : [appt(akiko, { appointmentId: 'a-1000', status: 'arrived', encounterId: 'e-1', encounterMismatch: true })]) })
    renderWorkspace()
    await openPatient(jiro)
    expect(await within(await waitFor(() => lineOf(appointmentTable(), '10:00'))).findByRole('button', { name: '受付一覧で見る' })).toBeTruthy()
    items = [enc('e-1', '10:05', { appointmentId: 'a-1000' })]
    await openPatient(akiko)
    const mismatched = await waitFor(() => lineOf(appointmentTable(), '10:00'))
    expect(flat(mismatched)).toContain('要確認：')
    expect(actionOf('10:00')).toBe('―')
    expect(kindOf('10:05')).toBe('再診（予約から）')
  })

  it('TE-31：予約が読み込み中・読めなかった・一覧にない間は「再診（予約から）」とし、読めたら時刻を足す', async () => {
    const appointments = deferred<Response>()
    fakeServer({
      today: (p) => todayOf(p, [enc('e-1', '10:05', { appointmentId: 'a-1000' })]),
      booked: (p) => (p === jiro ? appointments.promise : p === akiko ? json({}, 500) : appointmentsOf([])),
    })
    renderWorkspace()
    await openPatient(jiro)
    await waitFor(() => expect(kindOf('10:05')).toBe('再診（予約から）'))
    expect(flat(card())).toContain('本日の予約を読み込んでいます…') // 受付の表を先に出す（9.3）
    await act(async () => appointments.resolve(appointmentsOf([arrived('a-1000', '10:00', 'e-1')])))
    await waitFor(() => expect(kindOf('10:05')).toBe('再診（予約10:00から）'))
    for (const p of [akiko, taro]) {
      await openPatient(p)
      await waitFor(() => expect(kindOf('10:05')).toBe('再診（予約から）'))
    }
  })

  it('TE-31（9.4）：ボタンが［受付をもう1つ作る］になるのは、取消でない受付があると読めたときだけ。どの名前でも同じ段が開く', async () => {
    const answers: [string, () => Response | Promise<Response>, string][] = [
      ['読み込み中', () => new Promise<Response>(() => undefined), '受付する'],
      ['読めなかった', () => json({}, 500), '受付する'],
      ['0件', () => todayOf(jiro, []), '受付する'],
      ['取消だけ', () => todayOf(jiro, [enc('e-1', '09:40', { status: 'cancelled' })]), '受付する'],
      ['受付あり', () => todayOf(jiro, [enc('e-1', '10:05')]), '受付をもう1つ作る'],
    ]
    for (const [where, answer, name] of answers) {
      fakeServer({ today: answer })
      renderWorkspace()
      await openPatient(jiro)
      await waitFor(() => expect(opener().textContent, where).toBe(name))
      expect(flat(await openPanel()), where).toContain('受付を作る')
      cleanup()
      vi.unstubAllGlobals()
    }
  })
})

describe('#1302 TE-32 段の知らせが出た・替わった直後の押しで、読む前に2つ目の受付を作らない（UI-5-2・UI-5-6）', () => {
  const triggers: [string, string][] = [
    ['読み込み中から「受付がある」に替わった', '本日の受付が1件あります。'],
    ['読み込み中から「読めなかった」に替わった', FAILED],
    ['「読めなかった」の後に、遅れて届いた応答で「受付がある」に替わった', '本日の受付が1件あります。'],
  ]
  it.each(triggers)('TE-32：%s とき、1秒の間は、マウスもキーボードも、続けての押しも送らず、フォーカスが知らせへ移る。受けなかった押しから数え直し、1秒を過ぎた押しは送る', async (what, text) => {
    const clock = stopClock()
    fakeTimeouts()
    const late = deferred<Response>()
    const calls = fakeServer({ list: [appt(jiro)], today: () => late.promise, post: () => created() })
    renderWorkspace()
    await openFromList(jiro)
    const panel = panelNow()
    fill(panel)
    if (what.startsWith('「読めなかった」')) {
      await pass(10_100)
      expect(flat(panel)).toContain(FAILED)
      clock.now += 5_000 // 「読めなかった」が出てからは十分にたっている
    }
    await act(async () => late.resolve(text === FAILED ? json({}, 500) : todayOf(jiro, [enc('e-1', '10:05')])))
    await waitFor(() => expect(flat(panel)).toContain(text))
    const field = within(panel).getByLabelText(/^担当医/)
    const refused = async (where: string) => {
      await settle()
      expect(sends(calls), `${where}：送られた`).toHaveLength(0)
      const focused = document.activeElement as HTMLElement
      expect(flat(focused), `${where}：フォーカスが知らせにない`).toContain(text)
      expect(focused.contains(submit(panel)), `${where}：フォーカスが知らせでなく段の全体にある`).toBe(false)
    }
    clock.now += 500
    press(submit(panel))
    await refused('0.5秒後のマウス')
    clock.now += 900 // 替わってから 1.4秒。受けなかった押しからは 0.9秒
    field.focus()
    enterOn(field)
    await refused('数え直しの0.9秒後の、欄の Enter')
    clock.now += 900
    press(submit(panel), 0)
    await refused('さらに0.9秒後の、ボタンのキーボードの押し')
    clock.now += 1_100
    press(submit(panel), 2)
    await refused('1.1秒後の、続けての押しの2回目')
    clock.now += 1_100
    enterOn(document.activeElement as HTMLElement)
    await settle()
    expect(sends(calls), '知らせの上の Enter で送られた').toHaveLength(0)
    clock.now += 1_100
    press(submit(panel))
    await waitFor(() => expect(sends(calls)).toHaveLength(1))
  })

  it('TE-32：1秒を過ぎれば、欄の Enter でも送れる', async () => {
    const clock = stopClock()
    const calls = fakeServer({ list: [appt(jiro)], today: (p) => todayOf(p, [enc('e-1', '10:05')]), post: () => created() })
    renderWorkspace()
    await openFromList(jiro)
    await waitFor(() => expect(flat(panelNow())).toContain(AGAIN))
    fill(panelNow())
    clock.now += 1_001
    enterOn(within(panelNow()).getByLabelText(/^担当医/))
    await waitFor(() => expect(sends(calls)).toHaveLength(1))
  })

  it('TE-32：0件で知らせを出さないときは、届いた直後の押しも送る', async () => {
    stopClock()
    const late = deferred<Response>()
    const calls = fakeServer({ list: [appt(jiro)], today: () => late.promise, post: () => created() })
    renderWorkspace()
    await openFromList(jiro)
    fill(panelNow())
    await act(async () => late.resolve(todayOf(jiro, [])))
    await waitFor(() => expect(submit(panelNow()).disabled).toBe(false))
    press(submit(panelNow()))
    await waitFor(() => expect(sends(calls)).toHaveLength(1))
  })
})

describe('#1302 TE-33 同じ診療科の 409 を受けたら、今日の受付を読み直して段に出す（8節の残る危険1のうち、画面が気づける場合）', () => {
  it('TE-33：0件と読んだ段で 409 を受けると読み直し、診療科を変えて 409 の知らせが消えても、受付がある知らせは残る。入力と理由は消えず、読み直しの間は送れない', async () => {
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
    expect(await within(panel).findByText(/本日すでに同じ診療科（糖尿病内科）の受付があります/)).toBeTruthy()
    await waitFor(() => expect(todayReads(calls)).toHaveLength(3))
    const reason = within(panel).getByLabelText<HTMLInputElement>(/^二つ目の受付を作るときは、理由を入れてください/)
    fireEvent.change(reason, { target: { value: '架空の理由' } })
    expect(submit(panel).disabled).toBe(true) // 読み直しの間
    clock.now += 5_000
    enterOn(reason)
    await settle()
    expect(sends(calls)).toHaveLength(1)

    await act(async () => again.resolve(todayOf(jiro, [existing])))
    await waitFor(() => expect(flat(panel)).toContain(line('10:05')))
    expect(within(panel).getByLabelText<HTMLInputElement>(/^二つ目の受付を作るときは、理由を入れてください/).value).toBe('架空の理由')
    expect(within(panel).getByLabelText<HTMLSelectElement>(/^担当医/).value).toBe(niro.staffId)
    expect(within(panel).getByRole<HTMLInputElement>('radio', { name: '再診' }).checked).toBe(true)

    fireEvent.click(within(panel).getByRole('radio', { name: '内科' }))
    expect(within(panel).queryByText(/本日すでに同じ診療科/)).toBeNull()
    expect(flat(panel)).toContain(`この患者には、本日の受付が1件あります。・${line('10:05')}`)
    expect(flat(panel)).toContain(AGAIN)
    clock.now += 1_001
    press(submit(panel))
    await waitFor(() => expect(sends(calls)).toHaveLength(2))
    expect(sends(calls)[1]?.body).toMatchObject({ departmentId: internal.id })
    expect(sends(calls)[1]?.body).not.toHaveProperty('sameDayReason')
    expect(sends(calls)[1]?.body?.requestId).not.toBe(sends(calls)[0]?.body?.requestId)
  })
})

// 場面の値が重なって「出ない」の確かめが空振りしないこと：患者番号・予約の時刻・受付の時刻は、互いに含まれない。
it('試験の値：患者番号どうし・時刻どうしが重ならない', () => {
  const values = [...all.map(num7), '10:05', '14:00', '15:30', '09:40', '09:50', '08:15', '11:20', '12:34']
  expect(values.filter((v, i) => values.some((w, j) => i !== j && w.includes(v)))).toEqual([])
  expect(ichiro.displayName).not.toBe(niro.displayName)
})
