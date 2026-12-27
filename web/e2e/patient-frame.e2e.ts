// #820（段2-2 患者の基本情報・登録・検索を器に載せ替える。リスクA）の実装前の受入テスト（通し試験）。テスト担当が実装より先に書いた。
// 画面の試験（jsdom。src/patients/patientFrame.acceptance.test.tsx）では測れない、隠れ・本物のフォーカス・同じ座標の2度押しを、本物のブラウザで確かめる。
// 照らしたもの：#820 の受入条件と【画面の設計】の2・5・6・7・9・10節、experience-design.md 7節（V-01・V-06）、ui-guidelines.md（UI-3-1・3-7・5-2・5-6・6-9・7-6）。
// 患者・予約・アレルギーの並びと応答の遅れを決めて確かめるため、ブラウザの中で患者と予約の API の応答だけを差し替える
// （応答の形は今の形。このチケットは API を変えない）。患者は架空の値で、サーバーには書かない。
// 本物のサーバーとの組（登録・別人の登録・受付）は、今ある patients・case01 の通し試験が確かめる。
// 名前の頭の【回帰】は、載せ替えの前から通る試験。ほかは実装がないと落ちる。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep 820（CI は ci.yml の e2e）。
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { expectSeen } from './support/visible.ts'

type Json = Record<string, unknown>
type Person = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female'; hasSameKana: boolean; hasActiveIdentityLink: boolean }

/** サーバーの今日。試験を流す日と違う日にしておく（端末の日付で埋めていないことも分かる）。 */
const TODAY = '2026-12-15'
const staff = { staffId: 's-820', displayName: '試験 事務' }
const doctor = { staffId: 'd-820', displayName: '試験 医師' }

/** 架空の患者。患者番号は 0082001〜（実在しない架空の値）。 */
function person(i: number, over: Partial<Person> = {}): Person {
  return {
    patientId: `p820-${i}`,
    patientNumber: String(82000 + i),
    name: `試験　患者${i}`,
    nameKana: `シケン　カンジャ${'アイウエオカキクケコサシスセソタチツテト'[i] ?? 'ン'}`,
    birthDate: `19${50 + i}-0${(i % 9) + 1}-1${i % 10}`,
    age: 76 - i,
    sex: i % 2 === 0 ? 'female' : 'male',
    hasSameKana: false,
    hasActiveIdentityLink: false,
    ...over,
  }
}
/** 最も長い氏名（21字・カナ23字）で、同じ読みの患者がいる患者。 */
const longest = person(1, { name: '試験の長い名字　長い名前の患者その三十番目', nameKana: 'シケンノナガイミョウジ　ナガイナマエノカンジャ', hasSameKana: true })
const people = [longest, person(2, { nameKana: longest.nameKana, hasSameKana: true }), ...Array.from({ length: 16 }, (_, i) => person(i + 3))]
const plain = people[2] as Person

const num7 = (p: Person) => p.patientNumber.padStart(7, '0')
const birth = (p: Person) => `${p.birthDate.replaceAll('-', '/')}（満${p.age}歳）`

const appt = (p: Person, over: Json = {}): Json => ({
  ...p,
  appointmentId: `a-${p.patientId}`,
  serviceDate: TODAY,
  startTime: '10:00',
  durationMinutes: 15,
  department: { id: 'dep-1', code: '01', name: '糖尿病内科' },
  attendingPhysician: doctor,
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

const detailOf = (p: Person): Json => ({
  ...p,
  demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
  postalCode: '1000001',
  address: '架空県架空市架空町1-2-3',
  phone: '000-0000-0000',
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: staff,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})

const allergyCause = '架空薬エー錠（試験用）'
const allergiesOf = (p: Person): Json => ({
  patientId: p.patientId,
  visibleCategories: ['drug', 'food', 'other'],
  hiddenCategories: [],
  summary: { overall: 'present', presentCategories: ['drug'], unconfirmedCategories: ['food', 'other'], oldestConfirmedOn: null },
  categories: [
    { category: 'drug', status: 'present', stateEventId: 's-1', noneConfirmation: null, entries: [{ entryId: 'en-1', versionId: 'ev-1', version: 1, cause: allergyCause, symptom: '全身の発疹', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff }] },
    { category: 'food', status: 'unconfirmed', stateEventId: null, noneConfirmation: null, entries: [] },
    { category: 'other', status: 'unconfirmed', stateEventId: null, noneConfirmation: null, entries: [] },
  ],
  linkedPatients: [],
  history: null,
  openToken: null,
})
const medicalOf = (p: Person): Json => ({
  patientId: p.patientId,
  medicalHistory: { status: 'unconfirmed', stateEventId: null, noneConfirmation: null, entries: [] },
  outsideMedications: { status: 'unconfirmed', stateEventId: null, noneConfirmation: null, activeEntries: [], discontinuedEntries: [] },
  history: null,
  openToken: null,
})

type Answer = { status: number; body: Json; wait?: Promise<void> }
type Server = {
  /** 画面C の患者の予約。 */
  appointments?: (p: Person) => Json[]
  /** 登録の POST。n は何回目か（0 から）。 */
  register?: (n: number, body: Json) => Answer
}

async function reply(route: Route, a: Answer): Promise<void> {
  await a.wait
  await route.fulfill({ status: a.status, contentType: a.status >= 400 ? 'application/problem+json' : 'application/json', body: JSON.stringify(a.body) })
}

/** 患者の API の応答を差し替える。差し替えていない患者の読みは 404（その札だけの失敗になる）。 */
async function servePatients(page: Page, server: Server = {}): Promise<Json[]> {
  const registrations: Json[] = []
  await page.route('**/api/patients**', async (route) => {
    const url = new URL(route.request().url())
    if (url.pathname !== '/api/patients' || route.request().method() !== 'POST') return route.fallback()
    const body = route.request().postDataJSON() as Json
    registrations.push(body)
    return reply(route, server.register?.(registrations.length - 1, body) ?? { status: 500, body: {} })
  })
  await page.route('**/api/patients/**', async (route) => {
    const { pathname } = new URL(route.request().url())
    if (pathname === '/api/patients/search') {
      const q = route.request().postDataJSON() as { patientNumber?: string }
      const found = q.patientNumber === undefined ? people : people.filter((p) => Number(p.patientNumber) === Number(q.patientNumber))
      return reply(route, { status: 200, body: { results: found, truncated: false } })
    }
    if (pathname === '/api/patients/correction-reviews') {
      const items = people.map((p) => ({ kind: 'demographics', patient: p, versionId: `v-${p.patientId}`, changedFields: ['birthDate'], recordedAt: '2026-12-05T01:00:00Z', recordedBy: staff }))
      return reply(route, { status: 200, body: { items, truncated: false } })
    }
    if (pathname === '/api/patients/identity-links') {
      const items = Array.from({ length: 9 }, (_, i) => ({ linkId: `l-${i}`, createdAt: '2026-12-05T01:00:00Z', createdBy: staff, patients: [people[i * 2], people[i * 2 + 1]] }))
      return reply(route, { status: 200, body: { items, total: items.length } })
    }
    const m = /^\/api\/patients\/(p820-\d+)(\/.*)?$/.exec(pathname)
    const p = people.find((x) => x.patientId === m?.[1])
    if (m === null || p === undefined) return route.fallback()
    if (m[2] === undefined) return reply(route, { status: 200, body: detailOf(p) })
    if (m[2] === '/appointments') return reply(route, { status: 200, body: { serverToday: TODAY, items: server.appointments?.(p) ?? [] } })
    if (m[2].startsWith('/allergies')) return reply(route, { status: 200, body: allergiesOf(p) })
    if (m[2].startsWith('/medical-background')) return reply(route, { status: 200, body: medicalOf(p) })
    return reply(route, { status: 404, body: {} })
  })
  return registrations
}

const main = (page: Page) => page.getByRole('main')
const nav = (page: Page, name: string | RegExp) => page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name })
const openBanner = (page: Page) => page.getByRole('region', { name: '開いている患者' })
const today = (page: Page) => page.getByRole('region', { name: /^本日/ })
const bookings = (page: Page) => page.getByRole('region', { name: '予約', exact: true })
const band = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
const heading = (page: Page) => main(page).getByRole('heading', { level: 1 })
const b2Heading = (page: Page) => main(page).getByRole('heading', { name: /まだ登録していません/ })

async function login(page: Page): Promise<void> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
}

async function openPatient(page: Page, p: Person): Promise<void> {
  await nav(page, /患者を探す/).click()
  await page.getByLabel('患者ID', { exact: true }).fill(p.patientNumber)
  await page.keyboard.press('Enter')
  await page.getByRole('row', { name: new RegExp(num7(p)) }).press('Enter')
  await expect(heading(page)).toContainText(num7(p))
  await expect(openBanner(page)).toContainText(num7(p))
}

async function fillRegistration(page: Page): Promise<void> {
  await nav(page, '新しい患者を登録する').click()
  await page.getByLabel('氏名（漢字またはアルファベット）*').fill('試験 患者')
  await page.getByLabel('氏名（カナ）*').fill('シケン カンジャ')
  await page.getByLabel('生年月日*').fill('19510211')
  await page.getByRole('radio', { name: '男' }).check()
}

const candidates = (ps: Person[]): Answer => ({
  status: 409,
  body: { type: 'urn:zero:problem:duplicate-candidates', title: 'x', status: 409, candidates: ps.map((p) => ({ ...p, lastVisitDate: null })), truncated: false, visitInfoAvailable: false },
})

async function centerOf(l: Locator): Promise<[number, number]> {
  const b = await l.boundingBox()
  expect(b, '要素が画面にない').not.toBeNull()
  const r = b as { x: number; y: number; width: number; height: number }
  return [r.x + r.width / 2, r.y + r.height / 2]
}

/** ページの時計を止める（続けての押しの1秒を、混んだ CI でも同じ長さで測る。performance.now() も止まる）。先に clock.install が要る。 */
async function stopClock(page: Page): Promise<void> {
  await page.clock.pauseAt((await page.evaluate(() => Date.now())) + 1000)
}

const focusIn = (l: Locator) => l.evaluate((e) => e === document.activeElement || e.contains(document.activeElement))
const onBody = (page: Page) => page.evaluate(() => document.activeElement === null || document.activeElement === document.body)

const sizes = [
  { width: 1366, height: 660 },
  { width: 1366, height: 768 },
]

// ───────────────────────── 患者の識別と配置（V-06・V-01） ─────────────────────────

for (const size of sizes) {
  test(`#820・V-06：${size.width}×${size.height}、医事職員が、最も長い氏名・アレルギー「あり」・本日の予約2件の患者を受付の前に開いた直後に、見出し・本日の予約の2行とそれぞれの［この予約で受け付ける］・氏名・生年月日・アレルギーの状態が、送らずに全部見える`, async ({ page }) => {
    await page.setViewportSize(size)
    await servePatients(page, { appointments: (p) => [appt(p, { appointmentId: 'a-1', startTime: '10:00' }), appt(p, { appointmentId: 'a-2', startTime: '14:30', kind: 'nutrition_guidance' })] })
    await login(page)
    await openPatient(page, longest)
    const line = (time: string) => today(page).getByRole('row').filter({ hasText: time })
    await expect(line('10:00')).toHaveCount(1)
    const info = page.getByRole('region', { name: '患者の情報' })
    const allergy = page.getByRole('region', { name: /^アレルギー/ })
    await expect(allergy).toContainText(allergyCause)
    await expectSeen([
      ['見出しの行', heading(page)],
      ['「本日」の見出し', today(page).getByRole('heading', { name: /2026\/12\/15（火）/ })],
      ['10:00 の予約の時刻', line('10:00').getByText(/10:00/)],
      ['14:30 の予約の時刻', line('14:30').getByText(/14:30/)],
      ['10:00 の［この予約で受け付ける］', line('10:00').getByRole('button', { name: 'この予約で受け付ける' })],
      ['14:30 の［この予約で受け付ける］', line('14:30').getByRole('button', { name: 'この予約で受け付ける' })],
      ['氏名', info.getByText(longest.name, { exact: true })],
      ['生年月日と年齢', info.getByText(birth(longest), { exact: true })],
      ['アレルギーの状態「あり」', allergy.getByText('あり', { exact: true })],
    ])
  })

  test(`#820・V-01（帯1の利用者の氏名を除く）：${size.width}×${size.height}、A・B1・B2・C・G・H のどれでも、中身を最後まで送った後に、帯1の職種とロック・帯2の患者の識別・列の現在の項目・見出しの行・操作の帯が全部見える`, async ({ page }) => {
    await page.setViewportSize(size)
    await servePatients(page, { appointments: (p) => Array.from({ length: 12 }, (_, i) => appt(p, { appointmentId: `a-${i}`, serviceDate: `2026-12-${16 + i}` })), register: () => candidates(people.slice(2, 14)) })
    await login(page)

    /** 本体の中の、スクロールする区画（とページ全体）を最後まで送る。 */
    const toEnd = () =>
      page.evaluate(() => {
        window.scrollTo(0, document.documentElement.scrollHeight)
        for (const e of [document.querySelector('main'), ...Array.from(document.querySelectorAll('main *'))]) if (e !== null && e.scrollHeight > e.clientHeight + 1 && /(auto|scroll)/.test(getComputedStyle(e).overflowY)) e.scrollTop = e.scrollHeight
      })
    const check = async (screen: string, patient: Person | null, extra: [string, Locator][]) => {
      await toEnd()
      await test.step(screen, () =>
        expectSeen(
          (
            [
              ['帯1の職種', page.getByRole('banner').getByText(/職種：/)],
              ['帯1の［ロック］', page.getByRole('banner').getByRole('button', { name: 'ロック' })],
              ['列の現在の項目', page.getByRole('navigation', { name: '業務の行き先' }).locator('[aria-current="page"]')],
              ['見出しの行', heading(page)],
              ...(patient === null
                ? []
                : ([
                    ['帯2の患者ID', openBanner(page).getByText(num7(patient), { exact: true })],
                    ['帯2の氏名', openBanner(page).getByText(patient.name, { exact: true })],
                    ['帯2の生年月日と年齢', openBanner(page).getByText(birth(patient))],
                  ] as [string, Locator][])),
              ...extra,
            ] as [string, Locator][]
          ).map(([name, l]) => [`${screen}：${name}`, l]),
        ),
      )
    }

    await openPatient(page, longest)
    await expect(bookings(page).getByRole('row')).toHaveCount(13)
    // C を開いている間は、列に現在の項目がない版もあるので、列は確かめない
    await toEnd()
    await test.step('C', () =>
      expectSeen([
        ['C：帯1の職種', page.getByRole('banner').getByText(/職種：/)],
        ['C：帯1の［ロック］', page.getByRole('banner').getByRole('button', { name: 'ロック' })],
        ['C：見出しの行', heading(page)],
        ['C：帯2の患者ID', openBanner(page).getByText(num7(longest), { exact: true })],
        ['C：帯2の氏名', openBanner(page).getByText(longest.name, { exact: true })],
        ['C：帯2の生年月日と年齢', openBanner(page).getByText(birth(longest))],
      ]))

    // 患者を開いたまま一覧へ移る。帯2は開いている患者、下の帯は選んだ行の患者
    await nav(page, /^訂正の確かめ待ち/).click()
    await expect(band(page)).toBeVisible()
    await check('G', longest, [['［患者を開く］', band(page).getByRole('button', { name: '患者を開く' })]])
    await nav(page, '同一人物の疑いの一覧').click()
    await expect(main(page).getByRole('button', { name: new RegExp(num7(people[17] as Person)) })).toHaveCount(1)
    await check('H', longest, [])
    await nav(page, /患者を探す/).click()
    await page.getByLabel('カナ（先頭から）').fill('シケン')
    await page.keyboard.press('Enter')
    await expect(band(page)).toBeVisible()
    await check('A', longest, [['［患者を開く］', band(page).getByRole('button', { name: '患者を開く' })]])

    await fillRegistration(page)
    await check('B1', null, [['［登録する］', main(page).getByRole('button', { name: '登録する', exact: true })]])
    await main(page).getByRole('button', { name: '登録する', exact: true }).click()
    await expect(b2Heading(page)).toBeVisible()
    await check('B2', null, [
      ['［入力に戻る］', main(page).getByRole('button', { name: '入力に戻る' })],
      ['［別人として登録する］', main(page).getByRole('button', { name: '別人として登録する' })],
    ])
  })
}

// ───────────────────────── 受付の段（画面の設計10節の3行目） ─────────────────────────

for (const size of sizes) {
  test(`【回帰】#820・HZ-204・HZ-205：${size.width}×${size.height}、予約一覧の［患者を開いて受け付ける］で開いた直後に、受付の段の患者・予約・実行のボタン（同じ読みの患者がいるときは、来院した方の生年月日の欄まで）が、送らずに見える`, async ({ page }) => {
    await page.setViewportSize(size)
    const rows = [appt(plain, { startTime: '10:00' }), appt(longest, { startTime: '14:30' })]
    await servePatients(page, { appointments: (p) => rows.filter((r) => r.patientId === p.patientId) })
    await page.route(/\/api\/appointments(\?.*)?$/, (route) =>
      route.request().method() === 'GET' ? reply(route, { status: 200, body: { serverToday: TODAY, serverNow: `${TODAY}T00:00:00Z`, date: TODAY, overdueCount: 0, mismatchCount: 0, items: rows } }) : route.fallback(),
    )
    await login(page)
    for (const p of [plain, longest]) {
      await nav(page, '予約一覧').click()
      await page.getByRole('row', { name: new RegExp(num7(p)) }).click()
      await band(page).getByRole('button', { name: '患者を開いて受け付ける' }).click()
      const panel = page.getByRole('region', { name: /^受付を作る（予約から）/ })
      await expect(panel).toBeVisible()
      await expect(panel.getByRole('radio', { name: '再診' })).toBeVisible()
      expect(await focusIn(panel), '段を開いた後のフォーカス').toBe(true)
      const title = panel.getByRole('heading', { name: /^受付を作る（予約から）/ })
      await expect(title).toContainText(num7(p))
      await expect(title).toContainText(p.name)
      await expect(title).toContainText(birth(p))
      await expectSeen([
        [`${num7(p)}：段の患者`, title],
        [`${num7(p)}：結び付ける予約`, panel.getByText(p === plain ? /10:00〜10:15/ : /14:30〜14:45/)],
        p === plain ? [`${num7(p)}：［受け付ける］`, panel.getByRole('button', { name: '受け付ける', exact: true })] : [`${num7(p)}：来院した方の生年月日`, panel.getByLabel(/来院した方の生年月日/)],
      ])
    }
  })
}

// ───────────────────────── B2 の続けての押し（画面の設計6節・10節） ─────────────────────────

for (const n of [1, 12]) {
  test(`#820・UI-5-2・UI-5-6：候補${n}人の B2 が出た直後と、候補が増えて出し直された直後に、直前に押した同じ座標と帯の2つのボタンを押しても（応答の前・150ms 後・ダブルクリック）、登録も［入力に戻る］も起きず、フォーカスは見出しに戻る。1秒を超えた押しは受ける`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height: 660 })
    await page.clock.install()
    const gates = [0, 1].map(() => {
      let open: () => void = () => undefined
      const wait = new Promise<void>((r) => (open = r))
      return { wait, open: () => open() }
    })
    const first = people.slice(2, 2 + n)
    const more = people.slice(2, 3 + n)
    const sent = await servePatients(page, {
      register: (i) =>
        i === 0
          ? { ...candidates(first), wait: gates[0]?.wait }
          : i === 1
            ? { ...candidates(more), wait: gates[1]?.wait }
            : { status: 201, body: { patientId: plain.patientId, patientNumber: plain.patientNumber, demographicsVersionId: 'v-new', demographicsVersion: 1 } },
    })
    await login(page)
    await fillRegistration(page)
    await stopClock(page)

    /** 直前に押した座標と、いま出ている帯の2つのボタンの中央を、1回押し・ダブルクリックする。 */
    const pressAll = async (same: [number, number], count: number) => {
      const points = [same, await centerOf(main(page).getByRole('button', { name: '別人として登録する' })), await centerOf(main(page).getByRole('button', { name: '入力に戻る' }))]
      for (const [x, y] of points)
        for (const clickCount of [1, 2]) {
          await page.mouse.click(x, y, { clickCount })
          await page.clock.runFor(20)
          await expect(b2Heading(page), 'B2 から離れた').toBeVisible()
          expect(sent, '続けての押しで登録を送った').toHaveLength(count)
        }
      // 最後の2点は帯のボタンそのもの。受けなかった後は、見出しにフォーカスがある
      await expect(b2Heading(page)).toBeFocused()
    }

    const submit = await centerOf(main(page).getByRole('button', { name: '登録する', exact: true }))
    await page.mouse.click(...submit)
    await expect.poll(() => sent.length).toBe(1)
    await page.mouse.click(...submit) // 応答の前
    gates[0]?.open()
    await expect(b2Heading(page)).toBeVisible()
    await page.clock.runFor(150)
    await pressAll(submit, 1)

    await page.clock.runFor(1100)
    const distinct = await centerOf(main(page).getByRole('button', { name: '別人として登録する' }))
    await page.mouse.click(...distinct)
    await expect.poll(() => sent.length, { message: '1秒を超えた押しを受けていない' }).toBe(2)
    await page.mouse.click(...distinct) // 応答の前
    gates[1]?.open()
    await expect(main(page).getByRole('button', { name: `患者ID ${num7(more.at(-1) as Person)} を開いて確かめる（まだ登録しません）` })).toHaveCount(1)
    await page.clock.runFor(150)
    await pressAll(distinct, 2)

    await page.clock.runFor(1100)
    await main(page).getByRole('button', { name: '別人として登録する' }).click()
    await expect.poll(() => sent.length).toBe(3)
    expect(sent[2]?.duplicateDecision).toEqual({ kind: 'register_as_distinct', candidatePatientIds: more.map((p) => p.patientId) })
  })
}

// ───────────────────────── 予約の段：2件目を知らせなしで入れない（画面の設計9節） ─────────────────────────

test('#820・HZ-205・UI-6-9：1366×660、最も長い氏名の患者で、同じ日の予約の知らせとボタンが送らずに見え、替わった直後の押しの後の Enter・Space でも、日を変えた後でも、2件目が知らせなしで入らない', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 660 })
  await page.clock.install()
  await servePatients(page)
  const sent: [unknown, unknown][] = []
  const existing: Record<string, string> = { '2026-12-21': '09:00', '2026-12-22': '14:30' }
  await page.route(/\/api\/appointments$/, async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    const b = route.request().postDataJSON() as { serviceDate: string; sameDayAcknowledged: boolean }
    sent.push([b.serviceDate, b.sameDayAcknowledged])
    if (b.sameDayAcknowledged) return reply(route, { status: 201, body: { ...longest, appointmentId: 'a-new', status: 'booked', lastSequence: 1 } })
    return reply(route, { status: 409, body: { type: 'urn:zero:problem:same-day-appointment-exists', title: 'x', status: 409, existingAppointments: [{ appointmentId: 'a-x', startTime: existing[b.serviceDate], kind: 'consultation' }] } })
  })
  await login(page)
  await openPatient(page, longest)
  await bookings(page).getByRole('button', { name: '予約を作る' }).click()
  const panel = page.getByRole('region', { name: /^予約を作る/ })
  await panel.getByLabel(/聞いた生年月日/).fill(longest.birthDate.replaceAll('-', ''))
  await panel.getByLabel('予約の日*').fill('20261221')
  await panel.getByLabel('開始*').fill('10:00')
  await panel.getByLabel('長さ*（分）').fill('15')
  await panel.getByRole('group', { name: '診療科*' }).getByRole('radio').first().check()
  await panel.getByRole('radio', { name: '診察' }).check()
  await stopClock(page)

  const run = panel.getByRole('button', { name: '予約する', exact: true })
  const again = panel.getByRole('button', { name: 'それでも予約する' })
  const notice = (day: RegExp) => panel.getByText(day)
  const first = /この患者には、2026\/12\/21（月）にすでに予約があります：09:00/
  await run.click()
  await expect(again).toBeVisible()
  await expectSeen([
    ['同じ日の予約の知らせ', notice(first)],
    ['［やめる］', panel.getByRole('button', { name: 'やめる' })],
    ['［それでも予約する］', again],
  ])
  for (const key of ['Enter', 'Space']) {
    await page.clock.runFor(150)
    await page.mouse.click(...(await centerOf(again)))
    await page.keyboard.press(key)
    await page.clock.runFor(50)
    await page.waitForTimeout(200) // 誤って送られた要求が届くのを待つ
    expect(sent, `受けなかった押しの後の ${key} で送った`).toEqual([['2026-12-21', false]])
    expect(await onBody(page)).toBe(false)
  }

  // 日を変えると前の日の知らせが消え、変えた先の日は印なしで送って、その日の知らせを出す
  await page.clock.runFor(5000)
  await panel.getByLabel('予約の日*').fill('20261222')
  await expect(notice(first)).toHaveCount(0)
  await run.click()
  await expect(notice(/この患者には、2026\/12\/22（火）にすでに予約があります：14:30/)).toBeVisible()
  expect(sent).toEqual([['2026-12-21', false], ['2026-12-22', false]])
  await expect(page.getByText(/予約しました：/)).toHaveCount(0)
})

// ───────────────────────── 予約の窓を送信中に閉じた後のフォーカス（画面の設計9節の6行目） ─────────────────────────

for (const place of ['予約一覧', 'C の予約の札'] as const) {
  test(`#820・UI-7-6：本物のブラウザで、${place}の［来院せずにする］を送信中に Esc で閉じた後と、403 が届いた後に、フォーカスが body に落ちず、${place === '予約一覧' ? '選んでいる行か帯' : '予約の札の中'}にある。失敗の知らせに送った予約の患者が出る`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height: 768 })
    const row = appt(plain)
    await servePatients(page, { appointments: () => [row] })
    await page.route(/\/api\/appointments(\?.*)?$/, (route) =>
      route.request().method() === 'GET' ? reply(route, { status: 200, body: { serverToday: TODAY, serverNow: `${TODAY}T00:00:00Z`, date: TODAY, overdueCount: 0, mismatchCount: 0, items: [row] } }) : route.fallback(),
    )
    let open: () => void = () => undefined
    const wait = new Promise<void>((r) => (open = r))
    let sent = 0
    await page.route('**/api/appointments/*/no-show', (route) => {
      sent++
      return reply(route, { status: 403, body: {}, wait })
    })
    await login(page)
    if (place === '予約一覧') await nav(page, '予約一覧').click()
    else await openPatient(page, plain)
    const area = place === '予約一覧' ? main(page) : bookings(page)
    await area.getByRole('row').filter({ hasText: '10:00' }).click()
    await area.getByRole('button', { name: '来院せずにする' }).click()
    const dialog = page.getByRole('dialog', { name: '来院せずにする' })
    await dialog.getByRole('button', { name: '来院せずにする' }).click()
    await expect.poll(() => sent).toBe(1)
    await page.keyboard.press('Escape')
    await expect(dialog).toHaveCount(0)
    const inPlace = async () => (place === '予約一覧' ? (await focusIn(main(page).locator('tr[aria-selected="true"]'))) || (await focusIn(band(page))) : await focusIn(bookings(page)))
    await page.waitForTimeout(100)
    expect(await onBody(page), '閉じた後').toBe(false)
    expect(await inPlace(), '閉じた後').toBe(true)
    open()
    const failed = area.getByRole('alert').filter({ hasText: '来院せずにできませんでした' })
    await expect(failed).toContainText(`患者ID ${num7(plain)}`)
    await expect(failed).toContainText('権限がありません')
    await page.waitForTimeout(100)
    expect(await onBody(page), '403 の後').toBe(false)
  })
}

// ───────────────────────── 実装者が足した試験（受入テストの中身は変えていない） ─────────────────────────

test('#820・HZ-205（実装者が足した試験）：1366×660、最も長い氏名・本日の予約で、予約を取り消す窓の「その他」を選んだ直後に、理由の欄・押せない理由・［取り消す］が、送らずに見える。フォーカスは選んだ種類のまま', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 660 })
  await servePatients(page, { appointments: (p) => [appt(p)] })
  await login(page)
  await openPatient(page, longest)
  await bookings(page).getByRole('row').filter({ hasText: '10:00' }).click()
  await bookings(page).getByRole('button', { name: '予約を取り消す' }).click()
  const dialog = page.getByRole('dialog', { name: '予約を取り消す' })
  await dialog.getByRole('radio', { name: 'その他' }).check()
  await expectSeen([
    ['理由の欄', dialog.getByRole('textbox', { name: /^理由/ })],
    ['押せない理由', dialog.getByText('「その他」のときは理由を入れると［取り消す］を押せます')],
    ['［取り消す］', dialog.getByRole('button', { name: '取り消す', exact: true })],
  ])
  await expect(dialog.getByRole('radio', { name: 'その他' })).toBeFocused()
})

test('#820（実装者が足した試験）：1366×768、今の住所が長い患者でも、住所・電話番号を変更する段の欄は、入れた値を読める幅（表の4割より広い）がある', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await servePatients(page)
  await page.route(`**/api/patients/${longest.patientId}`, (route) => reply(route, { status: 200, body: { ...detailOf(longest), address: '架空県架空市架空町1-2-3 架空マンション架空館101号室' } }))
  await login(page)
  await openPatient(page, longest)
  await page.getByRole('button', { name: '住所・電話番号を変更する' }).click()
  const form = page.getByRole('form', { name: '住所・電話番号の変更' })
  const table = await form.getByRole('table').boundingBox()
  const input = await form.getByRole('textbox', { name: '住所' }).boundingBox()
  expect((input?.width ?? 0) / (table?.width ?? 1)).toBeGreaterThan(0.4)
})

for (const size of sizes) {
  test(`#820・UI-3-7（実装者が足した試験）：${size.width}×${size.height}、アレルギーを記録できる看護師で、分類ごとの状態の印（あり・なし（確認済み）・未確認）が全部見え、記録のボタンに隠れない`, async ({ page }) => {
    await page.setViewportSize(size)
    await servePatients(page)
    await page.route(`**/api/patients/${plain.patientId}/allergies**`, (route) => {
      const body = allergiesOf(plain)
      const categories = body.categories as Json[]
      categories[2] = { ...categories[2], status: 'none_confirmed', stateEventId: 's-3', noneConfirmation: { stateEventId: 's-3', confirmedAt: '2026-12-01T00:00:00Z', confirmedOn: '2026-12-01', source: 'self_report', confirmedBy: staff, lastCheckedOn: null } }
      return reply(route, { status: 200, body })
    })
    await page.goto('/')
    await loginByScreen(page, 'dev-nurse')
    await openPatient(page, plain)
    const card = page.getByRole('region', { name: /^アレルギー/ })
    await expect(card.getByRole('button', { name: '＋食物のアレルギーを記録する' })).toBeVisible()
    for (const [category, status] of [['薬', 'あり'], ['食物', '未確認（記録がありません）'], ['その他', 'なし（確認済み）']] as const) {
      const row = card.getByRole('row').filter({ has: page.getByRole('rowheader', { name: category, exact: true }) })
      const mark = row.getByText(status, { exact: true })
      const button = row.getByRole('button', { name: `＋${category}のアレルギーを記録する` })
      await button.scrollIntoViewIfNeeded()
      await mark.scrollIntoViewIfNeeded()
      await expectSeen([[`${category}の印`, mark]])
      const [m, b] = [await mark.boundingBox(), await button.boundingBox()]
      if (m === null || b === null) throw new Error('印かボタンの位置が測れない')
      expect(m.x + m.width <= b.x || m.y + m.height <= b.y, `${category}の印とボタンが重なる`).toBe(true)
    }
  })
}

// 1920×1080 は札が3列になる別の配置なので（PatientScreen.module.css の min-width: 1600px）、受入テストの2つの大きさ（どちらも幅 1366）とは別に確かめる。
const wide = { width: 1920, height: 1080 }

test('#820・V-06（実装者が足した試験）：1920×1080、医事職員が、最も長い氏名・アレルギー「あり」・本日の予約2件の患者を開いた直後に、見出し・本日の予約の2行と［この予約で受け付ける］・氏名・生年月日・アレルギーの状態が、送らずに全部見え、札が3列に並ぶ', async ({ page }) => {
  await page.setViewportSize(wide)
  await servePatients(page, { appointments: (p) => [appt(p, { appointmentId: 'a-1', startTime: '10:00' }), appt(p, { appointmentId: 'a-2', startTime: '14:30', kind: 'nutrition_guidance' })] })
  await login(page)
  await openPatient(page, longest)
  const line = (time: string) => today(page).getByRole('row').filter({ hasText: time })
  await expect(line('10:00')).toHaveCount(1)
  const info = page.getByRole('region', { name: '患者の情報' })
  const allergy = page.getByRole('region', { name: /^アレルギー/ })
  await expect(allergy).toContainText(allergyCause)
  await expectSeen([
    ['見出しの行', heading(page)],
    ['「本日」の見出し', today(page).getByRole('heading', { name: /2026\/12\/15（火）/ })],
    ['10:00 の予約の時刻', line('10:00').getByText(/10:00/)],
    ['14:30 の予約の時刻', line('14:30').getByText(/14:30/)],
    ['10:00 の［この予約で受け付ける］', line('10:00').getByRole('button', { name: 'この予約で受け付ける' })],
    ['14:30 の［この予約で受け付ける］', line('14:30').getByRole('button', { name: 'この予約で受け付ける' })],
    ['氏名', info.getByText(longest.name, { exact: true })],
    ['生年月日と年齢', info.getByText(birth(longest), { exact: true })],
    ['アレルギーの状態「あり」', allergy.getByText('あり', { exact: true })],
  ])
  // 3列：保険の札が、患者の情報・アレルギーと同じ段の右に並ぶ（2列なら次の段に落ちる）
  const [i, a, h] = [await info.boundingBox(), await allergy.boundingBox(), await page.getByRole('region', { name: /^保険/ }).first().boundingBox()]
  if (i === null || a === null || h === null) throw new Error('札の位置が測れない')
  expect([Math.abs(a.y - i.y) <= 1, Math.abs(h.y - i.y) <= 1, i.x + i.width <= a.x, a.x + a.width <= h.x, h.x + h.width <= wide.width], '3列に並んでいない').toEqual([true, true, true, true, true])
})

test('#820・V-01（帯1の利用者の氏名を除く。実装者が足した試験）：1920×1080、A・B1・B2・C・G・H のどれでも、中身を最後まで送った後に、帯1の職種とロック・帯2の患者の識別・列の現在の項目（C を除く）・見出しの行・操作の帯が全部見える', async ({ page }) => {
  await page.setViewportSize(wide)
  await servePatients(page, { appointments: (p) => Array.from({ length: 12 }, (_, i) => appt(p, { appointmentId: `a-${i}`, serviceDate: `2026-12-${16 + i}` })), register: () => candidates(people.slice(2, 14)) })
  await login(page)
  /** 本体の中の、スクロールする区画（とページ全体）を最後まで送ってから照らす。送れた区画の数を返す。 */
  const check = async (screen: string, patient: Person | null, extra: [string, Locator][]): Promise<number> => {
    const moved = await page.evaluate(() => {
      window.scrollTo(0, document.documentElement.scrollHeight)
      const areas = [...document.querySelectorAll('main, main *')].filter((e) => e.scrollHeight > e.clientHeight + 1 && /(auto|scroll)/.test(getComputedStyle(e).overflowY))
      for (const e of areas) e.scrollTop = e.scrollHeight
      return areas.filter((e) => e.scrollTop > 0).length
    })
    const items: [string, Locator][] = [
      ['帯1の職種', page.getByRole('banner').getByText(/職種：/)],
      ['帯1の［ロック］', page.getByRole('banner').getByRole('button', { name: 'ロック' })],
      ['見出しの行', heading(page)],
      ...extra,
    ]
    // C を開いている間は、列に現在の項目がない版もあるので、列は確かめない（受入テストと同じ）
    if (screen !== 'C') items.push(['列の現在の項目', page.getByRole('navigation', { name: '業務の行き先' }).locator('[aria-current="page"]')])
    if (patient !== null)
      items.push(
        ['帯2の患者ID', openBanner(page).getByText(num7(patient), { exact: true })],
        ['帯2の氏名', openBanner(page).getByText(patient.name, { exact: true })],
        ['帯2の生年月日と年齢', openBanner(page).getByText(birth(patient))],
      )
    await test.step(screen, () => expectSeen(items.map(([name, l]): [string, Locator] => [`${screen}：${name}`, l])))
    return moved
  }

  await openPatient(page, longest)
  await expect(bookings(page).getByRole('row')).toHaveCount(13)
  expect(await check('C', longest, []), 'C の中身が送られていない（場面が空振り）').toBeGreaterThan(0)
  await nav(page, /^訂正の確かめ待ち/).click()
  await expect(band(page)).toBeVisible()
  await check('G', longest, [['［患者を開く］', band(page).getByRole('button', { name: '患者を開く' })]])
  await nav(page, '同一人物の疑いの一覧').click()
  await expect(main(page).getByRole('button', { name: new RegExp(num7(people[17] as Person)) })).toHaveCount(1)
  await check('H', longest, [])
  await nav(page, /患者を探す/).click()
  await page.getByLabel('カナ（先頭から）').fill('シケン')
  await page.keyboard.press('Enter')
  await expect(band(page)).toBeVisible()
  await check('A', longest, [['［患者を開く］', band(page).getByRole('button', { name: '患者を開く' })]])
  await fillRegistration(page)
  await check('B1', null, [['［登録する］', main(page).getByRole('button', { name: '登録する', exact: true })]])
  await main(page).getByRole('button', { name: '登録する', exact: true }).click()
  await expect(b2Heading(page)).toBeVisible()
  await check('B2', null, [
    ['［入力に戻る］', main(page).getByRole('button', { name: '入力に戻る' })],
    ['［別人として登録する］', main(page).getByRole('button', { name: '別人として登録する' })],
  ])
})
