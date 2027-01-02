// #820 の実装で決めた振る舞いの試験（実装者が書いたもの。受入テストは patientFrame.acceptance.test.tsx）。
// 「本日」の札の失敗の文を権限と登録の途中で分けること（HZ-001・HZ-204・UW-3-1）、主な操作を1つにすること（VD-2-1）、
// 受付をやめた後のフォーカス（UI-7-6）、結果が分からない後の 403 を「できなかった」と言い切らないこと（HZ-201）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { json, problem } from '../nextVisit/testkit'
import { Workspace } from '../shell/Workspace'
import { Button } from '../ui'

configure({ asyncUtilTimeout: 5000 })

type Json = Record<string, unknown>
const TODAY = '2026-12-06'
const staff = { staffId: 's-1', displayName: '試験 事務' }
const department = { id: 'dep-1', code: '01', name: '内科' }
const jiro = { patientId: 'p-5', patientNumber: '12381', name: '試験　次郎', nameKana: 'シケン　ジロウ', birthDate: '1960-07-07', age: 66, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false }
const detail = {
  ...jiro,
  demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: staff,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
}
const appt = (over: Json = {}): Json => ({
  ...jiro,
  appointmentId: 'a-1',
  serviceDate: TODAY,
  startTime: '10:00',
  durationMinutes: 15,
  department,
  attendingPhysician: null,
  kind: 'consultation',
  status: 'booked',
  overdue: false,
  encounterId: null,
  cancelReasonKind: null,
  hasMemo: false,
  lastSequence: 1,
  encounterMismatch: false,
  mismatchEncounterId: null,
  ...over,
})

/** appointments は、この患者の予約の読みへの答え。post は、書き込みへの答え（n は何回目か。0から）。 */
function fakeServer(appointments: () => Response, post: (url: string, n: number) => Response | Promise<Response> = () => json({}, 404), options: Json = { departments: [department], physicians: [] }) {
  let posts = 0
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url === '/api/patients/search') return json({ results: [jiro], truncated: false })
      if (init?.method === 'POST') return post(url, posts++)
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/reception/options') return json(options)
      if (url.startsWith('/api/patients/p-5/appointments')) return appointments()
      if (url.startsWith('/api/patients/p-5/encounters/today')) return json({ patientId: 'p-5', serviceDate: TODAY, items: [] }) // 今日の受付は0件（#1302）
      if (/^\/api\/patients\/p-5(\?|$)/.test(url)) return json(detail)
      return json({}, 404)
    }),
  )
}

const clerk = ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view', 'appointment.manage', 'appointment.manage.view']
const session: Session = { userId: 'dev-x', displayName: '試験 職員', roles: ['clerk'], permissions: clerk, idleTimeoutSeconds: 600, environment: null }
const renderWorkspace = (permissions: readonly string[] = clerk) =>
  render(<Workspace session={{ ...session, permissions: [...permissions] }} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)

const nav = (name: RegExp | string) => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name }))
const main = () => screen.getByRole('main')
const todayCard = () => screen.getByRole('region', { name: /^本日/ })
const bookingCard = () => screen.getByRole('region', { name: '予約' })
const settle = () => act(async () => {})
function press(b: HTMLElement) {
  b.focus()
  fireEvent.click(b, { detail: 1 })
}

async function openPatient() {
  nav(/患者を探す/)
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: jiro.patientNumber } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: /0012381/ }), { key: 'Enter' })
  await screen.findByRole('heading', { level: 1, name: /基本情報：試験　次郎/ })
  await settle()
}

function primaryClass(): string {
  const { container, unmount } = render(<Button variant="primary">見本</Button>)
  const c = (container.querySelector('button') as HTMLButtonElement).className
  unmount()
  return c
}
const primaries = (area: HTMLElement, c: string) =>
  within(area)
    .queryAllByRole('button')
    .filter((b) => b.className === c)
    .map((b) => b.textContent)

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('#820 「本日」の札の失敗の文：次にすることは、その職員の権限でできる操作だけにする（UW-3-1・HZ-204）', () => {
  for (const [who, permissions, text] of [
    ['管理栄養士（栄養指導の予約だけを見る）', ['patient.basic.read', 'appointment.manage.nutrition', 'appointment.manage.nutrition.view'], 'この患者の本日の栄養指導の予約を読み込めませんでした。時間をおいて、患者を開き直してください。'],
    ['予約は見られるが受付はできない職員', ['patient.basic.read', 'appointment.manage.view'], 'この患者の本日の予約を読み込めませんでした。時間をおいて、患者を開き直してください。'],
  ] as const) {
    it(`${who}には、受け付けるよう頼まず、開き直すよう出す。0件の文も出さない`, async () => {
      fakeServer(() => json({}, 500))
      renderWorkspace(permissions)
      await openPatient()
      expect(await within(todayCard()).findByText(text)).toBeTruthy()
      expect(main().textContent).not.toContain('受け付けて')
      expect(main().textContent).not.toMatch(/予約はありません/)
    })
  }

  it('UI-5-7・HZ-001：登録の途中（同じ人かを決める前）は、読めなかった事実と「先に決める」だけを出し、別人かもしれない患者の受付を頼まない。「同じ人」と決めた後は、予約一覧から受け付けるよう出す', async () => {
    fakeServer(
      () => json({}, 500),
      () => problem(409, 'duplicate-candidates', { candidates: [{ ...jiro, lastVisitDate: null }], truncated: false, visitInfoAvailable: false }),
    )
    renderWorkspace()
    nav('新しい患者を登録する')
    fireEvent.change(screen.getByLabelText('氏名（漢字またはアルファベット）*'), { target: { value: '試験 次郎' } })
    fireEvent.change(screen.getByLabelText('氏名（カナ）*'), { target: { value: 'シケン ジロウ' } })
    fireEvent.change(screen.getByLabelText('生年月日*'), { target: { value: '19600707' } })
    fireEvent.click(screen.getByRole('radio', { name: '男' }))
    press(screen.getByRole('button', { name: '登録する' }))
    press(await screen.findByRole('button', { name: /0012381 を開いて確かめる/ }))
    await screen.findByRole('region', { name: /登録の途中です/ })
    expect(await within(todayCard()).findByText('この患者の本日の予約を読み込めませんでした。')).toBeTruthy()
    expect(within(todayCard()).getByText('先に、同じ人かどうかを決めてください。')).toBeTruthy()
    expect(main().textContent).not.toContain('受け付けて')

    press(screen.getByRole('button', { name: '同じ人だった：登録をやめる' }))
    expect(await within(todayCard()).findByText('この患者の本日の予約を読み込めませんでした。予約のある患者は、予約一覧から受け付けてください。')).toBeTruthy()
    expect(within(todayCard()).queryByText('先に、同じ人かどうかを決めてください。')).toBeNull()
  })
})

describe('#820 患者の基本情報：主な操作は1つ（VD-2-1）・やめた後のフォーカス（UI-7-6）', () => {
  it('ほかの札で入力の段を開いている間は、「本日」の札の受け付けるボタンを primary にせず、画面の primary はその段の1つだけにする。段を閉じると戻る', async () => {
    const c = primaryClass()
    fakeServer(() => json({ serverToday: TODAY, items: [appt()] }))
    renderWorkspace()
    await openPatient()
    await within(todayCard()).findByText(/10:00/)
    expect(primaries(main(), c)).toEqual(['この予約で受け付ける'])
    press(screen.getByRole('button', { name: '住所・電話番号を変更する' }))
    expect(primaries(main(), c)).toEqual(['保存する'])
    expect(within(todayCard()).getByRole('button', { name: 'この予約で受け付ける' })).toBeTruthy()
    press(within(screen.getByRole('region', { name: '患者の情報' })).getByRole('button', { name: 'やめる' }))
    expect(primaries(main(), c)).toEqual(['この予約で受け付ける'])
  })

  for (const name of ['この予約で受け付ける', '受付する']) {
    it(`［${name}］で開いた受付の段を［やめる］で閉じると、開いたボタンへフォーカスが戻る`, async () => {
      fakeServer(() => json({ serverToday: TODAY, items: [appt()] }))
      renderWorkspace()
      await openPatient()
      await within(todayCard()).findByText(/10:00/)
      press(within(todayCard()).getByRole('button', { name }))
      const panel = await within(todayCard()).findByRole('region', { name: /^受付を作る/ })
      press(within(panel).getByRole('button', { name: 'やめる' }))
      expect(within(todayCard()).queryByRole('region', { name: /^受付を作る/ })).toBeNull()
      expect(document.activeElement).toBe(within(todayCard()).getByRole('button', { name }))
    })
  }
})

describe('#1635 使わない診療科の予約を受け付ける', () => {
  it('診療科の欄を空にして始め、選ぶまで受け付けの要求を送らない（REQ-701）', async () => {
    let sent = 0
    const other = { id: 'dep-2', code: '02', name: '糖尿病内科' }
    const doctor = { staffId: 's-2', displayName: '試験 医師' }
    fakeServer(
      () => json({ serverToday: TODAY, items: [appt()] }),
      () => {
        sent += 1
        return json({}, 500)
      },
      { departments: [other], physicians: [doctor] },
    )
    renderWorkspace()
    await openPatient()
    await within(todayCard()).findByText(/10:00/)
    press(within(todayCard()).getByRole('button', { name: 'この予約で受け付ける' }))
    const panel = await within(todayCard()).findByRole('region', { name: /^受付を作る/ })
    const choice = await within(panel).findByRole('radio', { name: '糖尿病内科' })
    expect(choice).toHaveProperty('checked', false)
    press(within(panel).getByRole('button', { name: '受け付ける' }))
    expect(await within(panel).findByText('診療科を選んでください')).toBeTruthy()
    expect(sent).toBe(0)
  })
})

describe('#820 予約の窓：結果が分からない後の送り直しが断られても、できなかったと言い切らない（HZ-201）', () => {
  it('来院せずにする：500 の後に［来院せずにしたか確かめる］を押して閉じ、403 が届いたら、「確かめられませんでした」と患者・予約を知らせる（最初の送信は届いているかもしれない）', async () => {
    let answer: (r: Response) => void = () => undefined
    fakeServer(
      () => json({ serverToday: TODAY, items: [appt()] }),
      (_url, n) => (n === 0 ? json({}, 500) : new Promise<Response>((resolve) => (answer = resolve))),
    )
    renderWorkspace()
    await openPatient()
    fireEvent.click(await within(bookingCard()).findByRole('row', { name: /10:00/ }))
    press(within(bookingCard()).getByRole('button', { name: '来院せずにする' }))
    const dialog = await screen.findByRole('dialog', { name: '来院せずにする' })
    press(within(dialog).getByRole('button', { name: '来院せずにする' }))
    press(await within(dialog).findByRole('button', { name: '来院せずにしたか確かめる' }))
    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(screen.queryByRole('dialog')).toBeNull()
    await act(async () => answer(json({}, 403)))
    await waitFor(() => expect(bookingCard().textContent).toContain('来院せずにできたかどうか確かめられませんでした：'))
    expect(bookingCard().textContent).toContain('0012381')
    expect(main().textContent).not.toContain('来院せずにできませんでした')
    expect(document.activeElement).not.toBe(document.body)
  })
})
