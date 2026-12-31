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
import { expectSeen, unseen } from './support/visible.ts'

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
  /** 画面C の患者の予約の応答を、これが済むまで待たせる。 */
  appointmentsWait?: Promise<void>
  /** 画面C の患者の今日の受付（#1302）。n は何回目の読みか（0 から）。なければ0件。 */
  encounters?: (p: Person, n: number) => Answer
  /** 登録の POST。n は何回目か（0 から）。 */
  register?: (n: number, body: Json) => Answer
}

async function reply(route: Route, a: Answer): Promise<void> {
  await a.wait
  await route.fulfill({ status: a.status, contentType: a.status >= 400 ? 'application/problem+json' : 'application/json', body: JSON.stringify(a.body) })
}

/** 今日の受付の応答（docs/specs/patient-today-encounters.md 4節の形）。 */
const encountersToday = (p: Person, items: Json[], wait?: Promise<void>): Answer => ({ status: 200, body: { patientId: p.patientId, serviceDate: TODAY, items }, wait })
const encounter = (i: number, over: Json = {}): Json => ({
  encounterId: `e-${i}`,
  acceptedAt: `${TODAY}T01:0${i}:00Z`,
  department: { id: 'dep-1', code: '01', name: '糖尿病内科' },
  attendingPhysician: doctor,
  visitKind: 'return',
  status: 'accepted',
  appointmentId: null,
  ...over,
})

/** 患者の API の応答を差し替える。差し替えていない患者の読みは 404（その札だけの失敗になる）。 */
async function servePatients(page: Page, server: Server = {}): Promise<Json[]> {
  const registrations: Json[] = []
  let encounterReads = 0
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
    if (m[2] === '/appointments') return reply(route, { status: 200, body: { serverToday: TODAY, items: server.appointments?.(p) ?? [] }, wait: server.appointmentsWait })
    if (m[2] === '/encounters/today') return reply(route, server.encounters?.(p, encounterReads++) ?? encountersToday(p, []))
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
      ['PT-V1：受付の有無', today(page).getByText('本日の受付はありません。', { exact: true })],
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
    // 画面の側からは行を選ばない（#1409）ので、先頭の行を選んでから帯を測る
    await main(page).locator('tbody tr').first().click()
    await expect(band(page)).toBeVisible()
    await check('G', longest, [['［患者を開く］', band(page).getByRole('button', { name: '患者を開く' })]])
    await nav(page, '同一人物の疑いの一覧').click()
    await expect(main(page).getByRole('button', { name: new RegExp(num7(people[17] as Person)) })).toHaveCount(1)
    await check('H', longest, [])
    await nav(page, /患者を探す/).click()
    await page.getByLabel('カナ（先頭から）').fill('シケン')
    await page.keyboard.press('Enter')
    // 画面の側からは行を選ばない（#1409）ので、先頭の行を選んでから帯を測る
    await main(page).locator('tbody tr').first().click()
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
    ['PT-V1：受付の有無', today(page).getByText('本日の受付はありません。', { exact: true })],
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
  // 画面の側からは行を選ばない（#1409）ので、先頭の行を選んでから帯を測る
  await main(page).locator('tbody tr').first().click()
  await expect(band(page)).toBeVisible()
  await check('G', longest, [['［患者を開く］', band(page).getByRole('button', { name: '患者を開く' })]])
  await nav(page, '同一人物の疑いの一覧').click()
  await expect(main(page).getByRole('button', { name: new RegExp(num7(people[17] as Person)) })).toHaveCount(1)
  await check('H', longest, [])
  await nav(page, /患者を探す/).click()
  await page.getByLabel('カナ（先頭から）').fill('シケン')
  await page.keyboard.press('Enter')
  // 画面の側からは行を選ばない（#1409）ので、先頭の行を選んでから帯を測る
  await main(page).locator('tbody tr').first().click()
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

// ───────────────────────── 画面の確認 U1・U2 と動作確認 M1 の直し（実装者が足した試験） ─────────────────────────

/** 書き込みへの答え。ok ならサーバーの中身を変えて 201、ほかは断る。 */
type Turn = 'ok' | 500
const allergyEntry = (id: string, cause: string): Json => ({ entryId: id, versionId: `v-${id}`, version: 1, cause, symptom: '全身の発疹', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff })
const drugEntry = (i: number): Json => ({
  entryId: `o-${i}`, versionId: `v-o-${i}`, version: 1, conditionName: null, period: null, note: null, drugName: `架空薬${i}番錠（試験用）`, dosage: '1日2回　朝夕食後', prescriber: { kind: 'institution', name: '架空第二クリニック' },
  source: 'self_report', endedPeriod: null, lastCheckedOn: null, discontinuedOn: null, discontinuedBy: null, recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff,
})

/** 薬のアレルギー2件と、他院の薬（服用中 drugs 件・服用終了1件）の患者。書き込みは turns の順に答え、読み直しは書き込みの後の中身を返す。 */
async function serveBackground(page: Page, turns: Turn[], drugs = 5): Promise<{ sent: () => number; reads: () => number }> {
  const allergies: Record<string, Json[]> = { drug: [allergyEntry('d-1', allergyCause), allergyEntry('d-2', '架空薬ビー錠（試験用）')], food: [], other: [] }
  let active = Array.from({ length: drugs }, (_, i) => drugEntry(i + 1))
  let sent = 0
  let reads = 0
  await page.route(new RegExp(`/api/patients/${plain.patientId}/(allergies|medical-background)`), async (route) => {
    const { pathname } = new URL(route.request().url())
    const allergy = pathname.includes('/allergies')
    if (route.request().method() === 'GET') {
      reads++
      if (!allergy)
        return reply(route, { status: 200, body: { ...medicalOf(plain), outsideMedications: { status: 'active_present', stateEventId: 's-o', noneConfirmation: null, activeEntries: active, discontinuedEntries: [{ ...drugEntry(9), endedPeriod: '2026年11月', discontinuedOn: '2026-12-01', discontinuedBy: staff }] } } })
      return reply(route, {
        status: 200,
        body: { ...allergiesOf(plain), categories: Object.entries(allergies).map(([category, entries]) => ({ category, status: entries.length > 0 ? 'present' : 'unconfirmed', stateEventId: entries.length > 0 ? `s-${category}` : null, noneConfirmation: null, entries })) },
      })
    }
    if (turns[sent++] !== 'ok') return reply(route, { status: 500, body: {} })
    const retracted = /\/entries\/([^/]+)\/retraction$/.exec(pathname)?.[1]
    if (retracted !== undefined) {
      for (const c of Object.keys(allergies)) allergies[c] = (allergies[c] ?? []).filter((e) => e.entryId !== retracted)
      active = active.filter((e) => e.entryId !== retracted)
    } else if (allergy) allergies.other?.push(allergyEntry('x-1', String((route.request().postDataJSON() as Json).cause)))
    return reply(route, { status: 201, body: { versionId: 'v-new', stateEventId: 's-new', recordedBy: staff } })
  })
  return { sent: () => sent, reads: () => reads }
}

/** 結果が届いてから1秒は続けての押しを受けない（pressGuard.ts）。次の操作は、職員が間を置いて押したものにする。 */
const pause = (page: Page) => page.waitForTimeout(1200)

async function openAsNurse(page: Page): Promise<void> {
  await page.goto('/')
  await loginByScreen(page, 'dev-nurse')
  await openPatient(page, plain)
}

for (const size of sizes) {
  test(`#820・UI-6-9・UI-4-7・UI-7-6（実装者が足した試験）：${size.width}×${size.height}、看護師が、アレルギーの札で記録に失敗・記録・取り消し、他院の薬の札で「変わりない」に失敗・記録・取り消しをした後、読み直しが終わっても、結果の知らせが全部見え、フォーカスは知らせにある。取り消しの窓の中で失敗したときは、窓を閉じた後に見える`, async ({ page }) => {
    await page.setViewportSize(size)
    await servePatients(page)
    const server = await serveBackground(page, [500, 'ok', 'ok', 500, 'ok', 'ok', 500])
    await openAsNurse(page)
    const allergy = page.getByRole('region', { name: /^アレルギー/ })
    const medical = page.getByRole('region', { name: /^既往歴・他院の処方薬/ })
    await expect(medical.getByText(/架空薬5番錠/)).toHaveCount(1)

    /** 操作し、結果の知らせと、その後の読み直しを待ってから照らす。 */
    const after = async (what: string, card: Locator, text: string, act: () => Promise<void>) => {
      await pause(page)
      const [sent, reads] = [server.sent(), server.reads()]
      await act()
      const notice = card.getByText(text, { exact: true })
      await expect(notice, what).toHaveCount(1)
      expect(server.sent(), what).toBe(sent + 1)
      await expect.poll(server.reads, { message: `${what}：読み直し` }).toBeGreaterThan(reads)
      await page.waitForTimeout(200) // 読み直した結果の描き直しと、フォーカスの後片付けを待つ
      await expectSeen([[`${what}の知らせ`, notice]])
      expect(await notice.evaluate((e) => document.activeElement?.contains(e) === true && document.activeElement !== document.body), `${what}の後のフォーカス`).toBe(true)
    }
    const failed = '記録できたかどうか分かりません。時間をおいて、もう一度同じ操作をしてください（二重には記録されません）。'
    const retract = async (item: Locator) => {
      await item.getByRole('button', { name: '取り消す' }).click()
      const dialog = page.getByRole('dialog')
      await dialog.getByLabel('取り消す理由（必須）').fill('試験の誤記')
      await dialog.getByRole('button', { name: '取り消す', exact: true }).click()
    }

    const other = allergy.getByRole('row').filter({ has: page.getByRole('rowheader', { name: 'その他', exact: true }) })
    await other.getByRole('button', { name: '＋その他のアレルギーを記録する' }).click()
    await other.getByLabel('原因（必須）').fill('架空の花粉')
    const record = () => other.getByRole('button', { name: '記録する', exact: true }).click()
    await after('アレルギーの記録に失敗', allergy, failed, record)
    await expect(other.getByLabel('原因（必須）')).toHaveValue('架空の花粉')
    await after('アレルギーの記録', allergy, 'その他のアレルギーを記録しました。', record)
    await after('アレルギーの取り消し', allergy, '取り消しました。', () => retract(other))

    const last = medical.getByRole('listitem').filter({ hasText: '架空薬5番錠' })
    const same = () => last.getByRole('button', { name: '変わりない' }).click()
    await after('「変わりない」に失敗', medical, failed, same)
    await after('「変わりない」', medical, '「架空薬5番錠（試験用）」の「変わりない」を記録しました。', same)
    await after('他院の薬の取り消し', medical, '取り消しました。', () => retract(last))

    // 窓の中で失敗すると、知らせは窓の中に出る（#1492）。窓を閉じたら札に出し、見える所まで送り、フォーカスは窓を開いたボタンに戻す
    await pause(page)
    const fourth = medical.getByRole('listitem').filter({ hasText: '架空薬4番錠' })
    await retract(fourth)
    await expect(medical.getByText(failed, { exact: true })).toHaveCount(1)
    await page.getByRole('dialog').getByRole('button', { name: 'やめる' }).click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await page.waitForTimeout(100)
    await expectSeen([['窓を閉じた後の、取り消しの失敗の知らせ', medical.getByText(failed, { exact: true })]])
    await expect(fourth.getByRole('button', { name: '取り消す' })).toBeFocused()
  })
}

test('#820・UI-7-6・UI-6-9（実装者が足した試験）：1366×660、アレルギーの記録の応答を待つ間に別の欄を書き始めたら、結果が届いても、フォーカスも画面も動かさない', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 660 })
  await servePatients(page)
  const server = await serveBackground(page, ['ok'])
  let open: () => void = () => undefined
  const wait = new Promise<void>((r) => (open = r))
  await page.route(`**/api/patients/${plain.patientId}/allergies/entries`, async (route) => {
    await wait
    return route.fallback()
  })
  await openAsNurse(page)
  const allergy = page.getByRole('region', { name: /^アレルギー/ })
  await allergy.getByRole('button', { name: '＋その他のアレルギーを記録する' }).click()
  await allergy.getByLabel('原因（必須）').fill('架空の花粉')
  await allergy.getByRole('button', { name: '記録する', exact: true }).click()
  const medical = page.getByRole('region', { name: /^既往歴・他院の処方薬/ })
  await medical.getByRole('button', { name: '＋他院の薬を記録する' }).click()
  const name = medical.getByLabel('薬の名前（必須）')
  await name.pressSequentially('架空')
  const reads = server.reads()
  open()
  await expect(allergy.getByText('その他のアレルギーを記録しました。')).toHaveCount(1)
  await expect.poll(server.reads).toBeGreaterThan(reads)
  await page.waitForTimeout(200)
  await page.keyboard.type('薬')
  await expect(name).toHaveValue('架空薬')
  await expectSeen([['書いている欄', name]])
})

/** ボタンの間（横に並べば左右、折れれば上下）。 */
const gapOf = (a: { x: number; y: number; width: number; height: number }, b: { x: number; y: number; width: number; height: number }) =>
  Math.max(b.x - (a.x + a.width), a.x - (b.x + b.width), b.y - (a.y + a.height), a.y - (b.y + b.height))

for (const size of [{ width: 1366, height: 768 }, { width: 1024, height: 768 }]) {
  test(`#820・UI-2-6・VD-4-2・VD-5-1（実装者が足した試験）：${size.width}×${size.height}${size.width === 1024 ? '（札が細く、ボタンが折れる幅）' : ''}、アレルギーと他院の薬の1件ごとの［取り消す］は、同じ札のほかのどのボタンからも（上下も）24px 以上離れ、太い枠の重い操作の形で出る`, async ({ page }) => {
    await page.setViewportSize(size)
    await servePatients(page)
    await serveBackground(page, [])
    await openAsNurse(page)
    const items = [
      ['アレルギー', page.getByRole('region', { name: /^アレルギー/ }).getByRole('button', { name: '取り消す', exact: true }), 2, ['直す']],
      ['他院の薬', page.getByRole('region', { name: /^既往歴・他院の処方薬/ }).getByRole('button', { name: '取り消す', exact: true }), 6, ['変わりない', '直す', '服用終了にする']],
    ] as const
    let wrapped = 0
    for (const [card, retracts, count, usual] of items) {
      await expect(retracts).toHaveCount(count)
      for (let i = 0; i < count; i++) {
        const group = retracts.nth(i).locator('..')
        const own = await retracts.nth(i).boundingBox()
        for (const other of await page.getByRole('region', { name: card === 'アレルギー' ? /^アレルギー/ : /^既往歴・他院の処方薬/ }).getByRole('button').all()) {
          const text = await other.textContent()
          const box = await other.boundingBox()
          if (own === null || box === null) throw new Error('ボタンの位置が測れない')
          if (text !== '取り消す') expect(gapOf(box, own), `${card} ${i + 1}件目の［取り消す］と［${text}］の間`).toBeGreaterThanOrEqual(24)
        }
        const border = (l: Locator) => l.evaluate((e) => parseFloat(getComputedStyle(e).borderTopWidth))
        const names = card === '他院の薬' && i === count - 1 ? ['直す'] : usual // 最後の1件は服用終了
        await expect(group.getByRole('button')).toHaveCount(names.length + 1)
        for (const name of names) {
          const button = group.getByRole('button', { name, exact: true })
          const box = await button.boundingBox()
          if (own === null || box === null) throw new Error('ボタンの位置が測れない')
          expect(await border(retracts.nth(i)), `${card} ${i + 1}件目：［取り消す］の枠`).toBeGreaterThan(await border(button))
          if (own.y >= box.y + box.height) wrapped++
        }
      }
    }
    if (size.width === 1024) expect(wrapped, 'ボタンが折れていない（場面が空振り）').toBeGreaterThan(0)
  })
}

/** 予約の多い患者：今日の1件と、これからの9件。選んだ予約の操作は、表の下に出る。 */
const manyAppointments = (p: Person) => Array.from({ length: 10 }, (_, i) => appt(p, { appointmentId: `a-${i}`, serviceDate: `2026-12-${15 + i}` }))
const windows = [
  { opener: '来院せずにする', op: 'no-show', row: '2026/12/15', denied: /来院せずにできませんでした/, unknown: /来院せずにできたかどうか確かめられませんでした/ },
  { opener: '予約を取り消す', op: 'cancel', row: '2026/12/24', denied: /予約を取り消せませんでした/, unknown: /予約を取り消せたかどうか確かめられませんでした/ },
] as const

/** 予約の札で窓を開いて実行を押す。応答は、返した関数を呼ぶまで届かない。 */
async function sendFromCard(page: Page, w: (typeof windows)[number], status: 403 | 500): Promise<() => void> {
  let open: () => void = () => undefined
  const wait = new Promise<void>((r) => (open = r))
  let sent = 0
  await page.unroute(`**/api/appointments/*/${w.op}`)
  await page.route(`**/api/appointments/*/${w.op}`, (route) => {
    sent++
    return reply(route, { status, body: {}, wait })
  })
  await bookings(page).getByRole('row').filter({ hasText: w.row }).click()
  await bookings(page).getByRole('button', { name: w.opener }).click()
  const dialog = page.getByRole('dialog', { name: w.opener })
  if (w.op === 'cancel') await dialog.getByRole('radio', { name: '患者の都合' }).check()
  await dialog.getByRole('button', { name: w.op === 'cancel' ? '取り消す' : '来院せずにする', exact: true }).click()
  await expect.poll(() => sent).toBe(1)
  return open
}

for (const size of sizes) {
  test(`#820・HZ-201・UI-6-9（実装者が足した試験）：${size.width}×${size.height}、予約が10件ある患者で、［来院せずにする］［予約を取り消す］を送信中に Esc で閉じた後に 403・500 が届くと（500 が出てから閉じたときも）、予約の札の先頭の失敗の知らせが全部見え、フォーカスは body に落ちない`, async ({ page }) => {
    await page.setViewportSize(size)
    await servePatients(page, { appointments: manyAppointments })
    await login(page)
    await openPatient(page, plain)
    await expect(bookings(page).getByRole('row')).toHaveCount(11)
    for (const w of windows)
      for (const how of ['送信中に閉じて 403', '送信中に閉じて 500', '500 が出てから閉じる'] as const) {
        const what = `${w.opener}・${how}`
        const open = await sendFromCard(page, w, how === '送信中に閉じて 403' ? 403 : 500)
        const dialog = page.getByRole('dialog')
        if (how === '500 が出てから閉じる') {
          open()
          await expect(dialog.getByRole('status')).toContainText('確かめられませんでした')
        }
        await page.keyboard.press('Escape')
        await expect(dialog).toHaveCount(0)
        open()
        const notice = bookings(page).getByText(how === '送信中に閉じて 403' ? w.denied : w.unknown)
        await expect(notice, what).toHaveCount(1)
        await page.waitForTimeout(200) // 予約の読み直しと、フォーカスの後片付けを待つ
        await expectSeen([[what, notice]])
        expect(await onBody(page), `${what}の後のフォーカス`).toBe(false)
      }
  })
}

test('#820・UI-6-9（実装者が足した試験）：1366×768、予約の窓を送信中に閉じ、別の予約の窓を開いている間に 403 が届いたら、その窓を閉じた後に、失敗の知らせが見える。ほかの札の欄を書いている間に届いたら、画面を動かさない', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await servePatients(page, { appointments: manyAppointments })
  await login(page)
  await openPatient(page, plain)
  const [noShow, cancel] = windows
  const first = await sendFromCard(page, noShow, 403)
  await page.keyboard.press('Escape')
  await bookings(page).getByRole('row').filter({ hasText: cancel.row }).click()
  await bookings(page).getByRole('button', { name: cancel.opener }).click()
  const dialog = page.getByRole('dialog', { name: cancel.opener })
  first()
  const notice = bookings(page).getByText(noShow.denied)
  await expect(notice).toHaveCount(1)
  await expect(dialog).toBeVisible()
  expect(await focusIn(dialog), '開いている窓からフォーカスを奪わない').toBe(true)
  await page.keyboard.press('Escape')
  await expect(dialog).toHaveCount(0)
  await page.waitForTimeout(100)
  await expectSeen([['窓を閉じた後の、前の予約の失敗の知らせ', notice]])

  const second = await sendFromCard(page, cancel, 403)
  await page.keyboard.press('Escape')
  await page.getByRole('button', { name: '住所・電話番号を変更する' }).click()
  const address = page.getByRole('form', { name: '住所・電話番号の変更' }).getByRole('textbox', { name: '住所' })
  await address.click()
  const before = await address.boundingBox()
  second()
  await expect(bookings(page).getByText(cancel.denied)).toHaveCount(1)
  await page.waitForTimeout(100)
  await expect(address).toBeFocused()
  expect(await address.boundingBox(), '書いている欄が動いた').toEqual(before)
})

// ───────────────────────── 動作確認 M2 の直し（実装者が足した試験） ─────────────────────────

for (const size of [...sizes, wide]) {
  for (const turn of ['ok', 500] as const) {
    test(`#820・UI-5-6・HZ-406（実装者が足した試験）：${size.width}×${size.height}、他院の薬の［変わりない］を押し、${turn === 'ok' ? '記録した' : '失敗した'}知らせを見せるために画面が送られて、押した場所に別の薬の［変わりない］が来ても、続けて押した2回目では送らない。間を置いて押せば、その薬に送る`, async ({ page }) => {
      await page.setViewportSize(size)
      await servePatients(page)
      await serveBackground(page, [turn, turn, 'ok'], 12)
      const sent: string[] = []
      page.on('request', (q) => {
        const id = /\/entries\/([^/]+)\/reconfirmation$/.exec(new URL(q.url()).pathname)?.[1]
        if (id !== undefined) sent.push(id)
      })
      await openAsNurse(page)
      const medical = page.getByRole('region', { name: /^既往歴・他院の処方薬/ })
      const same = (i: number) => medical.getByRole('listitem').filter({ hasText: `架空薬${i}番錠` }).getByRole('button', { name: '変わりない' })
      const middle = async (i: number) => {
        const b = await same(i).boundingBox()
        if (b === null) throw new Error('ボタンの位置が測れない')
        return { x: b.x + b.width / 2, y: b.y + b.height / 2 }
      }
      const notice = medical.getByText(turn === 'ok' ? '「架空薬8番錠（試験用）」の「変わりない」を記録しました。' : '記録できたかどうか分かりません。時間をおいて、もう一度同じ操作をしてください（二重には記録されません）。', { exact: true })

      // 1回押して、知らせを見せた後の並びを知る。知らせはいつも同じ高さに出るので、次に押したときも同じ並びになる
      await same(8).scrollIntoViewIfNeeded()
      await same(8).click()
      await expect(notice).toHaveCount(1)
      await pause(page)
      await expectSeen([['1回目の知らせ', notice]])
      const other = await middle(3)

      // 8件目の［変わりない］を、送られた後に3件目の［変わりない］が来る高さに置いて押す
      const from = (await middle(8)).y - other.y
      await medical.evaluate((e, by) => {
        let area: Element | null = e
        while (area !== null && !(area.scrollHeight > area.clientHeight + 1 && /(auto|scroll)/.test(getComputedStyle(area).overflowY))) area = area.parentElement
        area?.scrollBy(0, by)
      }, from)
      const at = await middle(8)
      expect(Math.abs(at.y - other.y), '8件目を、狙った高さに置けていない（場面が空振り）').toBeLessThan(3)
      await page.mouse.click(at.x, at.y)
      await expect.poll(() => sent).toEqual(['o-8', 'o-8'])
      await expect.poll(async () => Math.abs((await middle(3)).y - at.y), { message: '3件目が、押した場所に来ていない（場面が空振り）' }).toBeLessThan(10)

      // ダブルクリックの2回目（同じ点）と、続く Enter
      await page.mouse.click(at.x, at.y, { clickCount: 2 })
      await page.keyboard.press('Enter')
      await page.waitForTimeout(200)
      expect(sent, '別の薬に送った').toEqual(['o-8', 'o-8'])
      await expectSeen([['2回目を受けなかった後の知らせ', notice]])
      expect(await notice.evaluate((e) => document.activeElement?.contains(e) === true && document.activeElement !== document.body), 'フォーカスが知らせにない').toBe(true)

      await pause(page)
      await page.mouse.click(at.x, at.y)
      await expect(medical.getByText('「架空薬3番錠（試験用）」の「変わりない」を記録しました。', { exact: true })).toHaveCount(1)
      expect(sent).toEqual(['o-8', 'o-8', 'o-3'])
    })
  }
}

// ───────────────────────── #1302 本日の受付の見え方（docs/specs/patient-today-encounters.md 9.9。実装者が書いた） ─────────────────────────

/** 予約2件（10:00 は来院済みで1件目の受付と対応、14:30 は受け付けられる）と、受付2件。 */
const twoBookings = (p: Person) => [
  appt(p, { appointmentId: 'a-1', startTime: '10:00', status: 'arrived', encounterId: 'e-5' }),
  appt(p, { appointmentId: 'a-2', startTime: '14:30', kind: 'nutrition_guidance' }),
]
const twoEncounters = [
  encounter(5, { appointmentId: 'a-1', status: 'pre_examined' }),
  encounter(8, { department: { id: 'dep-2', code: '02', name: '内科' }, attendingPhysician: { staffId: 'd-821', displayName: '試験 医師次郎' } }),
]
const encounterTable = (page: Page) => today(page).getByRole('table', { name: '本日の受付（受付時刻の順）' })
const bookingTable = (page: Page) => today(page).getByRole('table', { name: '本日の予約（時刻の順）' })

/** 受付2件・予約2件の札の、見えていなければならない項目。 */
function todayItems(page: Page): [string, Locator][] {
  const e1 = encounterTable(page).getByRole('row').filter({ hasText: '10:05' })
  const e2 = encounterTable(page).getByRole('row').filter({ hasText: '10:08' })
  const b1 = bookingTable(page).getByRole('row').filter({ hasText: '10:00' })
  const b2 = bookingTable(page).getByRole('row').filter({ hasText: '14:30' })
  return [
    ['受付の有無', today(page).getByText('本日の受付が2件あります。', { exact: true })],
    ['［受付をもう1つ作る］', today(page).getByRole('button', { name: '受付をもう1つ作る' })],
    ['1件目の受付時刻', e1.getByText('10:05', { exact: true })],
    ['1件目の診療科', e1.getByText('糖尿病内科', { exact: true })],
    ['1件目の担当医', e1.getByText('試験 医師', { exact: true })],
    ['1件目の来院の種類', e1.getByText('再診（予約 10:00 から）', { exact: true })],
    ['1件目の状態', e1.getByText('予診済み', { exact: true })],
    ['1件目の［会計連携を開く］', e1.getByRole('button', { name: '会計連携を開く' })],
    ['1件目の［受付一覧で見る］', e1.getByRole('button', { name: '受付一覧で見る' })],
    ['2件目の受付時刻', e2.getByText('10:08', { exact: true })],
    ['2件目の診療科', e2.getByText('内科', { exact: true })],
    ['2件目の担当医', e2.getByText('試験 医師次郎', { exact: true })],
    ['2件目の状態', e2.getByText('受付済み', { exact: true })],
    ['2件目の［会計連携を開く］', e2.getByRole('button', { name: '会計連携を開く' })],
    ['2件目の［受付一覧で見る］', e2.getByRole('button', { name: '受付一覧で見る' })],
    ['10:00 の予約', b1.getByText(/10:00/).first()],
    ['10:00 の予約の受付', b1.getByText('10:05 の受付', { exact: true })],
    ['14:30 の予約', b2.getByText(/14:30/)],
    ['14:30 の［この予約で受け付ける］', b2.getByRole('button', { name: 'この予約で受け付ける' })],
  ]
}

for (const size of [...sizes, wide]) {
  test(`#1302・PT-V2・HZ-108・HZ-204：${size.width}×${size.height}、医事職員が、最も長い氏名・同じ読みあり・アレルギー「あり」・本日の受付2件と予約2件の患者を開いた直後に、受付と予約の2行ずつとその操作・氏名・生年月日・アレルギーの状態が、送らずに全部見え、2つの表の列がそろう`, async ({ page }) => {
    await page.setViewportSize(size)
    await servePatients(page, { appointments: twoBookings, encounters: (p) => encountersToday(p, twoEncounters) })
    await login(page)
    await openPatient(page, longest)
    const info = page.getByRole('region', { name: '患者の情報' })
    const allergy = page.getByRole('region', { name: /^アレルギー/ })
    await expect(allergy).toContainText(allergyCause)
    await expect(bookingTable(page).getByRole('row')).toHaveCount(3)
    await expect(encounterTable(page).getByRole('row')).toHaveCount(3)
    await expectSeen([
      ['見出しの行', heading(page)],
      ...todayItems(page),
      ['氏名', info.getByText(longest.name, { exact: true })],
      ['生年月日と年齢', info.getByText(birth(longest), { exact: true })],
      ['アレルギーの状態「あり」', allergy.getByText('あり', { exact: true })],
    ])
    const columns = async (table: Locator) => table.getByRole('columnheader').evaluateAll((cells) => cells.map((c) => Math.round(c.getBoundingClientRect().left)))
    const left = await columns(encounterTable(page))
    expect(left).toHaveLength(6)
    expect(await columns(bookingTable(page)), '受付と予約の列がずれている').toEqual(left)
    // どのボタンも1行（折り返さない）
    for (const b of await today(page).getByRole('button').all()) expect((await b.evaluate((e) => {
      const r = document.createRange()
      r.selectNodeContents(e)
      return new Set([...r.getClientRects()].map((x) => Math.round(x.top))).size
    })), 'ボタンの名前が折り返している').toBe(1)
  })
}

test('#1302・PT-V3・HZ-001・HZ-108：1366×660、同じ読みと同一人物の疑いの印の2つで文が2行出ても、受付と予約の2行ずつとその操作・2つの文・帯2の生年月日とアレルギーの印が、送らずに全部見える', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 660 })
  await servePatients(page, { appointments: twoBookings, encounters: (p) => encountersToday(p, twoEncounters) })
  const linked = { ...detailOf(longest), hasActiveIdentityLink: true, identityLinks: [{ linkId: 'l-1', createdAt: '2026-12-05T01:00:00Z', createdBy: staff, reason: '架空の理由', otherPatient: people[1] }] }
  // 詳細の読みは ?include=… が付くので、問い合わせの付いた形も差し替える
  await page.route((url) => url.pathname === `/api/patients/${longest.patientId}`, (route) => reply(route, { status: 200, body: linked }))
  await login(page)
  await openPatient(page, longest)
  await expect(bookingTable(page).getByRole('row')).toHaveCount(3)
  await expect(encounterTable(page).getByRole('row')).toHaveCount(3)
  await expect(openBanner(page)).toContainText('アレルギー')
  await expectSeen([
    ...todayItems(page),
    ['同一人物の疑いの印の文', today(page).getByText(/^この患者ID（0082001）の受付だけを出しています。同一人物の疑いの印の相手の受付は、相手の患者を開いて確かめてください。$/)],
    ['同じ読みの文', today(page).getByText(/^同じ読みの患者がいます。/)],
    ['帯2の生年月日と年齢', openBanner(page).getByText(birth(longest))],
    ['帯2のアレルギーの印', openBanner(page).getByText(/アレルギー/).first()],
  ])
})

for (const [height, count] of [[768, 1], [768, 2], [660, 1], [660, 2]] as const) {
  test(`#1302・PT-V4・HZ-204：1366×${height}、最も長い氏名・受け付けられる予約2件・本日の受付${count}件の患者で受付の段を開いた直後に、知らせの全文${height === 660 && count === 2 ? '' : 'と［やめる］［受け付ける］'}が、送らずに全部見える`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height })
    const items = [encounter(5, { status: 'pre_examined' }), encounter(8, { department: { id: 'dep-2', code: '02', name: '内科' } })].slice(0, count)
    await servePatients(page, {
      appointments: (p) => [appt(p, { appointmentId: 'a-1', startTime: '10:00' }), appt(p, { appointmentId: 'a-2', startTime: '14:30' })],
      encounters: (p) => encountersToday(p, items),
    })
    await login(page)
    await openPatient(page, longest)
    await today(page).getByRole('button', { name: '受付をもう1つ作る' }).click()
    const panel = page.getByRole('region', { name: /^受付を作る/ })
    await expect(panel.getByText(`この患者には、本日の受付が${count}件あります。`)).toBeVisible()
    await expect(panel.getByRole('group', { name: /予約/ })).toBeVisible()
    for (const text of [
      `この患者には、本日の受付が${count}件あります。`,
      '10:05 受付　糖尿病内科　担当 試験 医師　予診済み',
      ...(count === 2 ? ['10:08 受付　内科　担当 試験 医師　受付済み'] : []),
      '受け付けると別の受付がもう1つでき、予診・記録・会計が分かれます。続きの診療なら［やめる］を押し、上の受付を開いてください。',
    ])
      expect.soft(await unseen(panel, text), `「${text}」の全部が見えない`).toBeNull()
    if (height === 660 && count === 2) return // 送信のボタンの下は切れてよい（9.9）。知らせは上で全部を見た
    for (const name of ['やめる', '受け付ける']) await expect.soft(panel.getByRole('button', { name, exact: true }), `［${name}］の全部が見えない`).toBeInViewport({ ratio: 1 })
    await expectSeen(['やめる', '受け付ける'].map((name): [string, Locator] => [`［${name}］`, panel.getByRole('button', { name, exact: true })]))
  })
}

for (const failed of [false, true]) {
  test(`#1302・PT-V9・HZ-193：1366×660、同一人物の疑いの印と同じ読みのある患者を予約一覧の［患者を開いて受け付ける］で開き、キーボードだけで欄を埋めて1秒より後に Enter を押しても、画面の下に切れている「${failed ? '読み込めませんでした' : '本日の受付が1件あります'}」の知らせの全文を見せるまで受付を送らない。見せて1秒を過ぎた後の Enter は送る`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height: 660 })
    const p = people[1] as Person
    const diabetes = { id: 'dep-1', code: '01', name: '糖尿病内科' }
    const internal = { id: 'dep-2', code: '02', name: '内科' }
    const row = appt(p, { startTime: '14:30', department: internal, hasActiveIdentityLink: true })
    await servePatients(page, {
      appointments: () => [row],
      encounters: () => (failed ? { status: 500, body: {} } : encountersToday(p, [encounter(5, { department: diabetes })])),
    })
    const linked = { ...detailOf(p), hasActiveIdentityLink: true, identityLinks: [{ linkId: 'l-1', createdAt: '2026-12-05T01:00:00Z', createdBy: staff, reason: '架空の理由', otherPatient: longest }] }
    await page.route((url) => url.pathname === `/api/patients/${p.patientId}`, (route) => reply(route, { status: 200, body: linked }))
    await page.route(/\/api\/appointments(\?.*)?$/, (route) =>
      route.request().method() === 'GET' ? reply(route, { status: 200, body: { serverToday: TODAY, serverNow: `${TODAY}T00:00:00Z`, date: TODAY, overdueCount: 0, mismatchCount: 0, items: [row] } }) : route.fallback(),
    )
    await page.route('**/api/reception/options', (route) => reply(route, { status: 200, body: { departments: [diabetes, internal], physicians: [doctor] } }))
    const sent: Json[] = []
    await page.route(/\/api\/encounters$/, (route) => {
      if (route.request().method() !== 'POST') return route.fallback()
      sent.push(route.request().postDataJSON() as Json)
      return reply(route, { status: 201, body: { encounterId: 'e-new', status: 'accepted' } })
    })
    await login(page)
    await nav(page, '予約一覧').click()
    await page.getByRole('row', { name: new RegExp(num7(p)) }).click()
    await band(page).getByRole('button', { name: '患者を開いて受け付ける' }).click()
    const panel = page.getByRole('region', { name: /^受付を作る（予約から）/ })
    const texts = failed
      ? ['この患者の本日の受付を読み込めませんでした。', '受付が既にあるかどうかは分かっていません。', '受付一覧で確かめてから受け付けてください。', '読み直す']
      : [
          'この患者には、本日の受付が1件あります。',
          '10:05 受付　糖尿病内科　担当 試験 医師　受付済み',
          '受け付けると別の受付がもう1つでき、予診・記録・会計が分かれます。続きの診療なら［やめる］を押し、上の受付を開いてください。',
        ]
    await expect(panel.getByText(texts[0] as string)).toBeVisible()

    // キーボードだけで、面を送らずに埋める
    const birthField = panel.getByLabel(/来院した方の生年月日/)
    await birthField.focus()
    await page.keyboard.type(p.birthDate.replaceAll('-', ''))
    await panel.getByRole('checkbox', { name: /この患者.*で受け付ける/ }).focus()
    await page.keyboard.press('Space')
    const again = panel.getByRole('radio', { name: '再診' })
    await again.focus()
    await page.keyboard.press('Space')
    await expect(again).toBeChecked()
    await expect(panel.getByRole('button', { name: '受け付ける', exact: true })).toBeEnabled()
    const hidden = await Promise.all(texts.map((t) => unseen(panel, t)))
    expect(hidden.some((h) => h !== null), 'この場面で知らせが初めから全部見えているので、確かめになっていない').toBe(true)

    await pause(page)
    await page.keyboard.press('Enter')
    await expect.poll(async () => (await Promise.all(texts.map((t) => unseen(panel, t)))).filter((h) => h !== null), { message: '知らせの全文が見える所に出ていない' }).toEqual([])
    const notice = page.locator(':focus')
    await expect(notice, 'フォーカスが知らせにない').toContainText(texts[0] as string)
    await expect(notice.getByRole('button', { name: '受け付ける', exact: true })).toHaveCount(0)
    // 知らせの上で続けて押しても、欄へ戻ってすぐ押しても送らない
    await page.keyboard.press('Enter')
    await again.focus()
    await page.keyboard.press('Enter')
    await page.waitForTimeout(300)
    expect(sent, '知らせを見せる前・見せた直後の Enter で受付を送った').toEqual([])

    await pause(page)
    await again.focus()
    await page.keyboard.press('Enter')
    await expect.poll(() => sent.length, { message: '知らせを見せた後の Enter で送れない' }).toBe(1)
    expect(sent[0]).toMatchObject({ patientId: p.patientId, departmentId: internal.id, appointmentId: `a-${p.patientId}` })
  })
}

test('#1302・PT-V6：1366×768、受付の段で、本日の受付が後から届いても（読み込み中 → 届いた、読み込み中 → 10秒 → その後に届いた）、診療科・担当医・来院の種類の欄の位置が変わらない', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.clock.install()
  const gates = [0, 1].map(() => {
    let open: () => void = () => undefined
    const wait = new Promise<void>((r) => (open = r))
    return { wait, open: () => open() }
  })
  // 札の読み（0）はすぐ0件を返し、段を開いたときの読み（1・2回目に開いたときの 2）を待たせる
  await servePatients(page, { encounters: (p, n) => (n === 0 ? encountersToday(p, []) : encountersToday(p, twoEncounters, gates[n - 1]?.wait)) })
  await login(page)
  await openPatient(page, longest)
  await today(page).getByRole('button', { name: '受付する' }).click()
  const panel = page.getByRole('region', { name: /^受付を作る/ })
  const fields: Locator[] = [panel.getByRole('group', { name: /^診療科/ }), panel.getByLabel(/^担当医/), panel.getByRole('group', { name: /^来院の種類/ })]
  const boxes = () => Promise.all(fields.map((f) => f.boundingBox()))
  const reading = panel.getByText('本日の受付を確かめています…')
  const found = panel.getByText('この患者には、本日の受付が2件あります。')

  await expect(reading).toBeVisible()
  const before = await boxes()
  expect(before.every((b) => b !== null)).toBe(true)
  gates[0]?.open()
  await expect(found).toBeVisible()
  expect(await boxes(), '届いた後').toEqual(before)

  await panel.getByRole('button', { name: 'やめる' }).click()
  await today(page).getByRole('button', { name: '受付をもう1つ作る' }).click()
  await expect(reading).toBeVisible()
  const again = await boxes()
  await page.clock.runFor(10_500)
  await expect(panel.getByText(/本日の受付を読み込めませんでした/)).toBeVisible()
  expect(await boxes(), '10秒の後').toEqual(again)
  gates[1]?.open()
  await expect(found).toBeVisible()
  expect(await boxes(), '10秒の後に届いた後').toEqual(again)
})

test('#1302・PT-V7：1366×768、受付が決まるまで予約の表を出さず（予約が先）、受付の表が出た後に予約が届いても受付の行と開くボタンが動かない（受付が先）', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  let openEncounters: () => void = () => undefined
  const encountersWait = new Promise<void>((r) => (openEncounters = r))
  await servePatients(page, { appointments: twoBookings, encounters: (p) => encountersToday(p, twoEncounters, encountersWait) })
  await login(page)
  const booked = page.waitForResponse((r) => new URL(r.url()).pathname === `/api/patients/${longest.patientId}/appointments`)
  await openPatient(page, longest)
  await (await booked).finished()
  await expect(today(page).getByText('本日の受付を読み込んでいます…')).toBeVisible()
  // 予約が届いたことを、下の「予約」の札で見る（札が空振りでない）
  await expect(bookings(page).getByRole('row').filter({ hasText: '14:30' })).toHaveCount(1)
  await expect(bookingTable(page)).toHaveCount(0)
  await expect(today(page).getByRole('button', { name: 'この予約で受け付ける' })).toHaveCount(0)
  openEncounters()
  await expect(encounterTable(page).getByRole('row')).toHaveCount(3)
  await expect(bookingTable(page).getByRole('row')).toHaveCount(3)
})

test('#1302・PT-V7：1366×768、受付の表が出た後に予約が届いて「再診（予約 10:00 から）」と時刻が足されても、受付の行と開くボタンが動かない', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  let openBookings: () => void = () => undefined
  const appointmentsWait = new Promise<void>((r) => (openBookings = r))
  await servePatients(page, { appointments: twoBookings, appointmentsWait, encounters: (p) => encountersToday(p, twoEncounters) })
  await login(page)
  await openPatient(page, longest)
  const rows = encounterTable(page).getByRole('row')
  await expect(rows).toHaveCount(3)
  await expect(today(page).getByText('再診（予約から）', { exact: true })).toBeVisible()
  await expect(today(page).getByText('本日の予約を読み込んでいます…')).toBeVisible()
  // 上の札（患者の情報・アレルギー）は「本日」の下にあるので、ここより上で後から動くものはない
  const boxes = async () => Promise.all([...(await rows.all()), ...(await encounterTable(page).getByRole('button').all())].map((l) => l.boundingBox()))
  const before = await boxes()
  expect(before).toHaveLength(7)
  openBookings()
  await expect(today(page).getByText('再診（予約 10:00 から）', { exact: true })).toBeVisible()
  await expect(bookingTable(page).getByRole('row')).toHaveCount(3)
  expect(await boxes()).toEqual(before)
})
