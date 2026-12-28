// #819（段2-1 受付一覧と受付を器に載せ替える。#775 を含む。リスクA）の実装前の受入テスト（通し試験）。テスト担当が実装より先に書いた。
// 画面の試験（jsdom）では測れない、配置・大きさ・行の数を、本物のブラウザで確かめる。
//   - V-05（experience-design.md 7節。#827 で直した数）：すべての行に2段目の印がある日に、1366×768 で8行以上、1366×660 で6行以上の一覧の行が、
//     見出しの行・列の見出し・選んだ行の帯と一緒に、ページをスクロールせずに見える。
//   - VD-3-2：一覧の文字は 16px（15px に下げない。#819 の PM の回答の2）。
//   - #775-1・VD-5-10：状態の列の2段目の「資格確認：…」「保険：未選択」は1行にまとまり（ほかの印とは印の単位で折り返し、2行まで。PR #872 の S1 で変えた）、
//     取り違えの印より強い形の印を同じ行に置かない。「資格確認：確認済み」は枠なしの 14px。
//   - #775-3・VD-5-8：選んだ行の帯のボタンの文字は折り返さず、取り消せない理由はボタンの並びの次の行。↑↓ で行を移っても帯のボタンの位置が動かない。
//   - #819 の PM の回答の2・UW-6-6・PR #828 の申し送り R1（HZ-010）：一覧が横にはみ出すときは一覧の区画の中だけを横にスクロールさせ、
//     横にスクロールしても患者ID・氏名（取り違えの印を含む）・カナの列が見えたまま。
//   - 3.5：本物のサーバーで、ログインの直後に職種ごとの最初の画面が出る。
// 受付一覧の中身は、行の数と印の混ざり方を決めて確かめるため、ブラウザの中で GET /api/encounters の応答だけを差し替える（応答の形は visit-flow.md 7.1節の今の形。
// このチケットは API を変えない）。患者は架空の値で、サーバーには書かない（行の患者を開く操作はしない）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep 819（CI は ci.yml の e2e）。
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen, type DevUserId } from './support/devApp.ts'

type Json = Record<string, unknown>

const notSubmitted = { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null }

/** 架空の受付の行。番号は 0081901〜（実在しない架空の値）。 */
function row(i: number, over: Json = {}): Json {
  const minutes = 9 * 60 + i * 7
  const at = new Date(Date.UTC(2026, 11, 15, Math.floor(minutes / 60) - 9, minutes % 60))
  return {
    encounterId: `e819-${String(i).padStart(2, '0')}`,
    status: 'accepted',
    patientId: `p819-${String(i).padStart(2, '0')}`,
    patientNumber: String(81900 + i),
    name: `試験　患者${i}`,
    nameKana: `シケン　カンジャ${'アイウエオカキクケコサシスセソ'[i] ?? 'ン'}`,
    birthDate: `19${50 + i}-0${(i % 9) + 1}-1${i % 10}`,
    age: 76 - i,
    sex: i % 2 === 0 ? 'female' : 'male',
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt: at.toISOString(),
    department: { id: 'dep-1', code: '01', name: i % 3 === 0 ? '糖尿病内科' : '内科' },
    attendingPhysician: { staffId: 'd-819', displayName: '試験 医師' },
    visitKind: i % 4 === 0 ? 'first' : 'return',
    billing: notSubmitted,
    recordsAllVoided: false,
    appointmentId: i % 2 === 0 ? `a819-${i}` : null,
    labDueCount: i % 3 === 0 ? 1 : 0,
    eligibility: (['verified', 'none', 'not_verified', 'incomplete'] as const)[i % 4],
    insuranceSelected: i % 5 !== 0,
    ...over,
  }
}

/** すべての行に2段目の印がある日（#530 の後のふつうの日。V-05 の数え方）。同じ読みの2人と、同一人物の疑いの行を含む。会計連携・取り消せない理由のある行も混ぜる。 */
function busyDay(): Json[] {
  const rows = Array.from({ length: 12 }, (_, i) => row(i + 1))
  // 同じ読みの2人（生年月日だけが違う）
  Object.assign(rows[1] as Json, { name: '試験　太郎', nameKana: 'シケン　タロウ', hasSameKana: true })
  Object.assign(rows[2] as Json, { name: '試験　太朗', nameKana: 'シケン　タロウ', hasSameKana: true, birthDate: '1975-05-05' })
  // 同一人物の疑い・いちばん印の多い行（要対応：記録はすべて取消・本日の検査あり・資格確認：確認が済んでいない保険がある（短い言葉）・保険：未選択）
  Object.assign(rows[3] as Json, { hasActiveIdentityLink: true, status: 'examination_finished', recordsAllVoided: true, labDueCount: 2, eligibility: 'incomplete', insuranceSelected: false })
  // 取り消せない理由のある行（会計済み・会計待ち・診察終了）と、会計連携の要対応
  Object.assign(rows[4] as Json, { status: 'settled', billing: { ...notSubmitted, status: 'accepted' } })
  Object.assign(rows[5] as Json, { status: 'awaiting_billing', billing: { ...notSubmitted, status: 'unknown', needsInquiry: true } })
  Object.assign(rows[6] as Json, { status: 'examination_finished' })
  return rows
}

/**
 * busyDay の診察の後の行に、次回の目安の印（#539。next-visit-guide.md 14.4）を足した日：予約なし（注意の形）・予約あり・未記録。
 * いちばん印の多い行（要対応・本日の検査あり）の代わりに、目安と資格確認・保険だけの行を置く。目安の印は1行の幅を取るので、
 * それらと重なる行は3段以上になりうる（3段になる日は行の数の下限の対象にしない。本日の検査ありだけが重なる2段の日は guideLabDay）。
 */
function guideDay(): Json[] {
  const guide = (targetDate: string): Json => ({ guideId: 'g819', versionNumber: 1, basis: 'weeks', intervalCount: 4, targetDate, hasMemo: true })
  const near = new Date(Date.now() + 28 * 86_400_000).toISOString().slice(0, 10)
  const appointment: Json = { appointmentId: 'a819', serviceDate: near, startTime: '10:00', kind: 'consultation', status: 'booked' }
  const rows = busyDay()
  Object.assign(rows[3] as Json, { recordsAllVoided: false, labDueCount: 0, nextVisitGuide: guide(near), nextVisitLabCount: 0, nextAppointment: null })
  Object.assign(rows[4] as Json, { nextVisitGuide: guide(near), nextVisitLabCount: 0, nextAppointment: appointment })
  Object.assign(rows[5] as Json, { labDueCount: 0, nextVisitGuide: guide(near), nextVisitLabCount: 0, nextAppointment: appointment })
  Object.assign(rows[6] as Json, { nextVisitGuide: null, nextVisitLabCount: 0, nextAppointment: null })
  return rows
}

/**
 * 診察の後の10行のすべてに、次回の目安（予約なし）・本日の検査あり・資格確認：確認済みの印が重なる日（印は2段）。糖尿病の外来では受診のたびに
 * 検査があるのはふつうなので、行の数の下限を求める（PR #999 の画面の確認の M4）。
 * さらに「次回の検査あり」「要対応」「保険：未選択」などが重なって3段になる日は、下限の対象にしない（同じ確認の答え）。
 */
function guideLabDay(): Json[] {
  const near = new Date(Date.now() + 28 * 86_400_000).toISOString().slice(0, 10)
  const rows = busyDay()
  for (const r of rows.slice(0, 10)) {
    Object.assign(r, {
      status: 'examination_finished', billing: notSubmitted, recordsAllVoided: false, labDueCount: 1, nextVisitLabCount: 0, nextAppointment: null, eligibility: 'verified', insuranceSelected: true,
      nextVisitGuide: { guideId: 'g819', versionNumber: 1, basis: 'weeks', intervalCount: 4, targetDate: near, hasMemo: true },
    })
  }
  return rows
}

/**
 * 診察の後の10行のすべてに、処方箋の印（古い紙の始末が要る・刷り待ちを交互に）と資格確認：確認済みの印がある日（印は2段。#996。PR #1082 の臨床安全 R4）。
 * 次回の目安・本日の検査ありも重なって3段になる日は、下限の対象にしない（guideLabDay と同じ決め方）。
 */
function slipDay(): Json[] {
  const rows = busyDay()
  rows.slice(0, 10).forEach((r, i) =>
    Object.assign(r, {
      status: 'examination_finished', billing: notSubmitted, recordsAllVoided: false, labDueCount: 0, nextVisitLabCount: 0, nextAppointment: null, eligibility: 'verified', insuranceSelected: true,
      prescriptionSlipSettlementRequired: i % 2 === 0, prescriptionSlipReissueRequired: true,
    }),
  )
  return rows
}

/**
 * 診察の後の10行に、「処方はすべて取消」と「処方の訂正中」（#1071。prescriptions-ui.md 14.11）を交互に、資格確認：確認済みの印と一緒に置いた日（印は2段）。
 * 帯の文が増える「処方の訂正中」の行を選んだときの高さは測らない（測るときに選ぶ先頭の行は「処方はすべて取消」）。
 */
function correctionDay(): Json[] {
  const rows = busyDay()
  rows.slice(0, 10).forEach((r, i) =>
    Object.assign(r, {
      status: 'examination_finished', billing: notSubmitted, recordsAllVoided: false, labDueCount: 0, nextVisitLabCount: 0, nextAppointment: null, eligibility: 'verified', insuranceSelected: true,
      prescriptionsAllCancelled: i % 2 === 0, prescriptionCorrectionInProgress: i % 2 === 1,
    }),
  )
  return rows
}

/** 見出しの「処方箋の対応：N件」の件数（17.9）。ready が終わるまで答えない（件数が届く前の見え方を確かめるとき）。 */
async function serveSlipCount(page: Page, count: number, ready: Promise<void> = Promise.resolve()): Promise<void> {
  await page.route('**/api/prescription-slips/attention/count', async (route: Route) => {
    await ready
    await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ count }) })
  })
}

async function serveList(page: Page, items: Json[]): Promise<void> {
  await page.route('**/api/encounters', async (route: Route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const now = new Date()
    const serviceDate = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(now)
    return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ serviceDate, serverNow: now.toISOString(), items }) })
  })
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const band = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
const table = (page: Page) => page.getByRole('table', { name: /本日の受付/ })
const bodyRows = (page: Page) => table(page).locator('tbody tr')

async function openReception(page: Page, user: DevUserId = 'dev-clerk'): Promise<void> {
  await page.goto('/')
  await loginByScreen(page, user)
  // ログインの直後の行き先（3.5）で受付一覧が出ているはずだが、ここでは配置を確かめたいので、出ていなくても行き先から開く
  if (!(await page.getByRole('heading', { name: '受付一覧', exact: true }).isVisible())) {
    await nav(page).getByRole('button', { name: '受付一覧' }).click()
  }
  await expect(page.getByText(/\d\d:\d\d 時点の内容/)).toBeVisible()
  await expect(bodyRows(page).first()).toBeVisible()
}

type Box = { x: number; y: number; width: number; height: number }

/** 一覧の区画（縦にスクロールする、表のいちばん近い祖先）の、見えている範囲。 */
async function listViewport(page: Page): Promise<Box & { scrollWidth: number; clientWidth: number }> {
  return table(page).evaluate((t) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null) {
      const s = getComputedStyle(n)
      if (/(auto|scroll)/.test(s.overflowY) || /(auto|scroll)/.test(s.overflowX)) break
      n = n.parentElement
    }
    const el = n ?? document.documentElement
    const r = el.getBoundingClientRect()
    return { x: r.x, y: r.y, width: el.clientWidth, height: el.clientHeight, scrollWidth: el.scrollWidth, clientWidth: el.clientWidth }
  })
}

async function expectPageDoesNotScroll(page: Page): Promise<void> {
  const m = await page.evaluate(() => ({ y: window.scrollY, x: window.scrollX, h: document.documentElement.scrollHeight, w: document.documentElement.scrollWidth, innerH: window.innerHeight, innerW: window.innerWidth }))
  expect(m.y, 'ページがスクロールしている').toBe(0)
  expect(m.x, 'ページが横にスクロールしている').toBe(0)
  expect(m.h, 'ページ全体の高さが画面を超えている（一覧の区画だけがスクロールする器になっていない）').toBeLessThanOrEqual(m.innerH + 1)
  expect(m.w, 'ページ全体の幅が画面を超えている（横のはみ出しは一覧の区画の中だけにする。UW-6-6）').toBeLessThanOrEqual(m.innerW + 1)
}

async function boxOf(l: Locator): Promise<Box> {
  const b = await l.boundingBox()
  expect(b, '要素が画面にない').not.toBeNull()
  return b as Box
}

/** 要素の中の文字が何行に分かれて描かれているか（文字の行の上端の数）。 */
async function textLines(l: Locator): Promise<number> {
  return l.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const tops = new Set<number>()
    for (const r of Array.from(range.getClientRects())) if (r.width > 0 && r.height > 0) tops.add(Math.round(r.top / 4))
    return tops.size
  })
}

for (const size of [
  { width: 1366, height: 768, rows: 8, day: 'すべての行に2段目の印がある日', items: busyDay },
  { width: 1366, height: 660, rows: 6, day: 'すべての行に2段目の印がある日', items: busyDay },
  { width: 1366, height: 768, rows: 8, day: 'すべての行に2段目の印があり、診察の後の行に次回の目安の印もある日（#539。3段になる行はない）', items: guideDay },
  { width: 1366, height: 660, rows: 6, day: 'すべての行に2段目の印があり、診察の後の行に次回の目安の印もある日（#539。3段になる行はない）', items: guideDay },
  { width: 1366, height: 768, rows: 8, day: '診察の後の10行に、次回の目安・本日の検査あり・資格確認：確認済みの印が重なる日（#539。3段になる行はない）', items: guideLabDay },
  { width: 1366, height: 660, rows: 6, day: '診察の後の10行に、次回の目安・本日の検査あり・資格確認：確認済みの印が重なる日（#539。3段になる行はない）', items: guideLabDay },
  { width: 1366, height: 768, rows: 8, day: '診察の後の10行に、処方箋の印と資格確認：確認済みの印がある日（#996。3段になる行はない）', items: slipDay },
  { width: 1366, height: 660, rows: 6, day: '診察の後の10行に、処方箋の印と資格確認：確認済みの印がある日（#996。3段になる行はない）', items: slipDay },
  { width: 1366, height: 768, rows: 8, day: '診察の後の10行に、処方の訂正中か処方はすべて取消の印と資格確認：確認済みの印がある日（#1071 PC-V9。3段になる行はない）', items: correctionDay },
  { width: 1366, height: 660, rows: 6, day: '診察の後の10行に、処方の訂正中か処方はすべて取消の印と資格確認：確認済みの印がある日（#1071 PC-V9。3段になる行はない）', items: correctionDay },
]) {
  test(`#819・V-05：${size.width}×${size.height} で、${size.day}に、一覧の行が${size.rows}行以上、見出しの行・列の見出し・選んだ行の帯と一緒にスクロールせずに見える`, async ({ page }) => {
    await page.setViewportSize({ width: size.width, height: size.height })
    await serveList(page, size.items())
    await serveSlipCount(page, 2)
    await openReception(page)
    // 見出しの「処方箋の対応」の件数が届いた後の配置で測る（届く前だけを測ると、届いて見出しが伸びる作りを見落とす。#996）
    await expect(page.getByRole('main').getByRole('button', { name: '処方箋の対応：2件（前の日を含む）' })).toBeVisible()
    if (size.items === correctionDay) {
      // 印が出ていない画面の行の数を測って通ったことにしない
      await expect(bodyRows(page).filter({ hasText: '処方の訂正中' })).toHaveCount(5)
      await expect(bodyRows(page).filter({ hasText: '処方はすべて取消' })).toHaveCount(5)
    }
    // 帯は、行を選んだときのほうが高い。画面の側からは行を選ばない（#1363）ので、先頭の行を選んでから測る
    await bodyRows(page).first().click()
    await expect(band(page).getByRole('button').first()).toBeVisible()
    await expectPageDoesNotScroll(page)

    const viewport = { x: 0, y: 0, width: size.width, height: size.height }
    const inside = (b: Box, area: Box) => b.y >= area.y - 1 && b.y + b.height <= area.y + area.height + 1
    // 見出しの行（件数・要対応の件数・何時時点）
    for (const l of [page.getByRole('heading', { name: '受付一覧', exact: true }), page.getByText(/受付 12件（うち取消 0件）/), page.getByText(/会計連携の要対応：\d+件/), page.getByText(/\d\d:\d\d 時点の内容/)]) {
      expect(inside(await boxOf(l), viewport), `見出しの行が画面の中にない：${await l.textContent()}`).toBe(true)
    }
    // 列の見出し・選んだ行の帯（識別情報と操作）
    expect(inside(await boxOf(table(page).getByRole('columnheader', { name: '患者ID' })), viewport)).toBe(true)
    const bandBox = await boxOf(band(page))
    expect(inside(bandBox, viewport), '選んだ行の帯が画面の中にない').toBe(true)
    expect(bandBox.y + bandBox.height, '選んだ行の帯が本体の下に留まっていない').toBeGreaterThan(size.height - 140)

    // 一覧の区画の中で、全体が見えている行の数
    const area = await listViewport(page)
    const header = await boxOf(table(page).locator('thead tr'))
    const visibleTop = Math.max(area.y, header.y + header.height)
    const boxes = await bodyRows(page).evaluateAll((trs) => trs.map((tr) => tr.getBoundingClientRect()).map((r) => ({ y: r.y, height: r.height })))
    const fully = boxes.filter((b) => b.y >= visibleTop - 1 && b.y + b.height <= Math.min(area.y + area.height, bandBox.y) + 1).length
    test.info().annotations.push({ type: 'V-05', description: `${size.width}×${size.height}：見えている行 ${fully}行（行の高さ ${boxes.map((b) => Math.round(b.height)).join('・')}px）` })
    console.log(`計測 V-05 ${size.width}×${size.height}（${size.day}）：${fully}行。区画の見える高さ ${Math.round(Math.min(area.y + area.height, bandBox.y) - visibleTop)}px、帯 ${Math.round(bandBox.height)}px、行の高さ ${boxes.map((b) => Math.round(b.height)).join('・')}px`)
    expect(fully, `${size.width}×${size.height} で見えている一覧の行の数`).toBeGreaterThanOrEqual(size.rows)
  })
}

test('#996・V-05：1366×660 で、見出しの「処方箋の対応」の件数が届く前と後で、一覧の区画の上端と高さ・［受付を作る］の位置が動かない（行を押そうとした所に別の行が来ない）', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 660 })
  await serveList(page, busyDay())
  let release: () => void = () => undefined
  await serveSlipCount(page, 128, new Promise<void>((resolve) => (release = resolve)))
  await openReception(page)
  const main = page.getByRole('main')
  await expect(main.getByRole('button', { name: '処方箋の対応：読み込んでいます…' })).toBeVisible()
  const place = async () => {
    const area = await listViewport(page)
    const create = await boxOf(main.getByRole('button', { name: '受付を作る（患者を探す）' }))
    return { top: area.y, height: area.height, createX: create.x, createY: create.y }
  }
  const before = await place()
  release()
  await expect(main.getByRole('button', { name: '処方箋の対応：128件（前の日を含む）' })).toBeVisible()
  expect(await place()).toEqual(before)
})

for (const size of [
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
]) {
  test(`#775-1・VD-3-2・VD-5-10：${size.width}×${size.height} で、一覧の文字は16px、状態の列の2段目の資格確認と保険の印は1行にまとまり（印の単位で折り返し2行まで）、取り違えの印より強い形の印がない`, async ({ page }) => {
    await page.setViewportSize(size)
    await serveList(page, busyDay())
    await openReception(page)

    const fontSizes = await bodyRows(page).first().locator('td').evaluateAll((tds) => tds.map((td) => getComputedStyle(td).fontSize))
    for (const f of fontSizes) expect(f, '一覧の文字の大きさ（VD-3-2）').toBe('16px')

    const count = await bodyRows(page).count()
    for (let i = 0; i < count; i++) {
      const r = bodyRows(page).nth(i)
      const statusCell = r.locator('td').nth(9)
      const marks = await statusCell.locator('[data-mark]').evaluateAll((ms) => ms.map((m) => ({ text: m.textContent ?? '', top: Math.round(m.getBoundingClientRect().top) })))
      expect(marks.length, `行 ${i + 1} の状態の列に2段目の印がない（#530 の後はすべての行に資格確認の印がある）`).toBeGreaterThan(0)
      // PR #872 の臨床安全の必須 S1 の直しで変えた（元は「すべての印が1行に並ぶ」）。状態の列を、1366 の幅でも横に送らずに見える幅（右の端に留める）に
      // 収めるため、2段目は印の単位で折り返す（#819 の画面の設計の④の元の指示）。#775 の1の「資格確認：…」「保険：未選択」は同じ1行にまとまる。
      const insurance = marks.filter((m) => m.text.startsWith('資格確認：') || m.text.startsWith('保険：')).map((m) => m.top)
      expect(Math.max(...insurance) - Math.min(...insurance), `行 ${i + 1} の「資格確認：…」「保険：未選択」が1行にまとまっていない（#775 の1）`).toBeLessThanOrEqual(2)
      const tops = marks.map((m) => m.top).sort((a, b) => a - b)
      const lines = tops.filter((t, k) => k === 0 || t - (tops[k - 1] as number) > 2).length
      expect(lines, `行 ${i + 1} の状態の列の2段目の印が3行以上に分かれている`).toBeLessThanOrEqual(2)
      for (const mark of await statusCell.locator('[data-mark]').all()) {
        expect(await textLines(mark), `行 ${i + 1} の印「${await mark.textContent()}」の中で文字が折り返している（印の単位で送る）`).toBe(1)
      }

      const styles = await r.locator('[data-mark]').evaluateAll((ms) =>
        ms.map((m) => {
          const s = getComputedStyle(m)
          return { kind: m.getAttribute('data-mark'), text: m.textContent, border: Math.max(parseFloat(s.borderTopWidth), parseFloat(s.borderLeftWidth)), font: parseFloat(s.fontSize), weight: Number(s.fontWeight), style: s.borderTopStyle }
        }),
      )
      for (const s of styles) {
        expect(s.kind, `行 ${i + 1}：アレルギーの形の印を受付一覧の行に置かない`).not.toBe('allergy')
        expect(s.border, `行 ${i + 1}：印「${s.text}」の枠が 2px を超える（VD-5-10）`).toBeLessThanOrEqual(2)
        expect(s.font, `行 ${i + 1}：印「${s.text}」の文字が 14px を超える（VD-5-10）`).toBeLessThanOrEqual(14)
      }
      const identity = styles.filter((s) => s.kind === 'identity')
      for (const id of identity) {
        expect(id.border, '取り違えの印は 2px の枠').toBe(2)
        for (const s of styles.filter((x) => x.kind !== 'identity' && x.kind !== 'caution')) {
          expect(s.border, `行 ${i + 1}：印「${s.text}」が取り違えの印より太い枠`).toBeLessThan(id.border)
        }
      }
      const verified = styles.filter((s) => s.text === '資格確認：確認済み')
      for (const v of verified) {
        expect(v.border === 0 || v.style === 'none', '「資格確認：確認済み」は枠なし（5.4節）').toBe(true)
        expect(v.font, '「資格確認：確認済み」は 14px').toBe(14)
      }
    }
    // 一覧の行の中だけの短い言葉（ui-writing.md 6.5）
    await expect(table(page).getByText('資格確認：一部未確認').first()).toBeVisible()
    await expect(table(page).getByText('資格確認：確認が済んでいない保険がある')).toHaveCount(0)
  })
}

for (const size of [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
]) {
  test(`#775-3・VD-5-8：${size.width}×${size.height} で、帯のボタンの文字は折り返さず、取り消せない理由はボタンの並びの次の行。↑↓ で行を移っても帯のボタンの位置が動かない`, async ({ page }) => {
    await page.setViewportSize(size)
    await serveList(page, busyDay())
    await openReception(page, 'dev-clerk')

    const rowsCount = await bodyRows(page).count()
    await bodyRows(page).first().click()
    let reference: Map<string, Box> | null = null
    let bandTop: number | null = null
    for (let i = 0; i < rowsCount; i++) {
      if (i > 0) await page.keyboard.press('ArrowDown')
      await expect(band(page)).toContainText(`患者ID 00${81900 + i + 1}`)
      const buttons = band(page).getByRole('button')
      const n = await buttons.count()
      expect(n, '帯にボタンがない').toBeGreaterThan(0)
      const now = new Map<string, Box>()
      let lowest = 0
      for (let b = 0; b < n; b++) {
        const button = buttons.nth(b)
        const name = (await button.textContent()) ?? ''
        expect(await textLines(button), `［${name}］の文字が折り返している（行 ${i + 1}）`).toBe(1)
        const box = await boxOf(button)
        now.set(name, box)
        lowest = Math.max(lowest, box.y + box.height)
      }
      // 取り消せない理由（あれば）は、ボタンの並びの下の行にある
      const hint = band(page).getByText(/取り消せません|取消されています/)
      if ((await hint.count()) > 0) {
        expect((await boxOf(hint.first())).y, `取り消せない理由がボタンの並びと同じ行にある（行 ${i + 1}）`).toBeGreaterThanOrEqual(lowest - 1)
      }
      // 行を移っても、同じ名前のボタンの位置と、帯の上端が動かない（押そうとした所に別のボタンが来ない）
      const top = (await boxOf(band(page))).y
      if (reference === null) {
        reference = now
        bandTop = top
      } else {
        expect(Math.abs(top - (bandTop as number)), `帯の高さが行 ${i + 1} で変わった`).toBeLessThanOrEqual(1)
        for (const [name, box] of now) {
          const before = reference.get(name)
          if (before === undefined) continue
          expect(Math.abs(box.x - before.x) + Math.abs(box.y - before.y), `［${name}］の位置が行 ${i + 1} で動いた`).toBeLessThanOrEqual(1)
        }
      }
    }
  })
}

for (const size of [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
]) {
  for (const user of ['dev-doctor', 'dev-clerk'] as const) {
    test(`#996・PR #1082 の M3（VD-4-2・UI-2-6・P-11）：${size.width}×${size.height} の${user === 'dev-doctor' ? '医師' : '医事職員'}で、「受付済み」と「診察中」（［状態を戻す］が出る）の行を続けて選んでも、帯の高さと開くボタン・［受付を取り消す］の位置が変わらず、［受付を取り消す］は開くボタンと24px以上離れ、長い氏名でも識別の文と［状態を戻す］が重ならない`, async ({ page }) => {
      await page.setViewportSize(size)
      const near = new Date(Date.now() + 28 * 86_400_000).toISOString().slice(0, 10)
      const after: Json = {
        nextVisitGuide: { guideId: 'g996', versionNumber: 1, basis: 'weeks', intervalCount: 4, targetDate: near, hasMemo: true },
        nextVisitLabCount: 3,
        nextAppointment: { appointmentId: 'a996', serviceDate: near, startTime: '10:00', kind: 'consultation', status: 'booked' },
      }
      const inExam: Json = { status: 'in_examination', statusSequence: 2, manualRevertCount: 0, revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null }, ...after }
      const rows = busyDay()
      Object.assign(rows[0] as Json, { status: 'accepted', statusSequence: 1, revert: null })
      Object.assign(rows[1] as Json, inExam)
      // 氏名21字・カナ23字の患者（識別の文がいちばん長くなる行）
      Object.assign(rows[2] as Json, inExam, { name: '試験の長い名字　長い名前の患者その三十番目', nameKana: 'シケンノナガイミョウジ　ナガイナマエノカンジャ', department: { id: 'dep-1', code: '01', name: '糖尿病内科' } })
      await serveList(page, rows)
      await openReception(page, user)

      const revert = band(page).getByRole('button', { name: '状態を戻す' })
      const openers = [user === 'dev-doctor' ? '診察画面を開く' : '会計連携を開く', '患者を開く', '保険と資格確認', '処方箋を印刷する', '次の予約を取る']
      const measure = async (i: number) => {
        await bodyRows(page).nth(i).click()
        await expect(band(page)).toContainText(`患者ID 00${81901 + i}`)
        const boxes = new Map<string, Box>()
        for (const name of [...openers, '受付を取り消す']) boxes.set(name, await boxOf(band(page).getByRole('button', { name })))
        return { band: await boxOf(band(page)), boxes }
      }
      /** ［受付を取り消す］と、同じ高さの範囲にある・上下に隣り合う開くボタンとの間（横と縦の空きの大きい方）。 */
      const gaps = (boxes: Map<string, Box>) => {
        const c = boxes.get('受付を取り消す') as Box
        return openers.map((name) => {
          const o = boxes.get(name) as Box
          return { name, gap: Math.max(c.x - (o.x + o.width), o.x - (c.x + c.width), c.y - (o.y + o.height), o.y - (c.y + c.height)) }
        })
      }

      const accepted = await measure(0)
      await expect(revert).toHaveCount(0)
      const examining = await measure(1)
      await expect(revert).toBeVisible()
      console.log(`計測 M3 ${size.width}×${size.height} ${user}：帯 ${accepted.band.height}px → ${examining.band.height}px、［受付を取り消す］ ${JSON.stringify(accepted.boxes.get('受付を取り消す'))} → ${JSON.stringify(examining.boxes.get('受付を取り消す'))}`)

      // 1. 開くボタンと［受付を取り消す］の位置
      for (const [name, before] of accepted.boxes) {
        const now = examining.boxes.get(name) as Box
        expect(Math.abs(now.x - before.x), `［${name}］の横の位置が動いた`).toBeLessThanOrEqual(1)
        expect(Math.abs(now.y - before.y), `［${name}］の縦の位置が動いた`).toBeLessThanOrEqual(1)
      }
      // 2. 帯の高さ
      expect(Math.abs(examining.band.height - accepted.band.height), '帯の高さが変わった').toBeLessThanOrEqual(1)
      // 3. ［受付を取り消す］と開くボタンの間
      for (const m of [accepted, examining]) for (const g of gaps(m.boxes)) expect(g.gap, `［受付を取り消す］と［${g.name}］の間`).toBeGreaterThanOrEqual(24)

      // 4. 長い氏名：識別の文・次回の目安の行が［状態を戻す］と重ならず、識別の文は全部読める。下のボタンの位置も変わらない
      const long = await measure(2)
      await expect(revert).toBeVisible()
      const revertBox = await boxOf(revert)
      for (const text of [/選んだ行：患者ID/, /次回の目安：/, /次の予約：/]) {
        const right = await band(page).getByText(text).first().evaluate((el) => {
          const range = document.createRange()
          range.selectNodeContents(el)
          return Math.max(...Array.from(range.getClientRects()).map((r) => r.right))
        })
        expect(right, `「${text.source}」の文が［状態を戻す］に掛かっている`).toBeLessThanOrEqual(revertBox.x)
      }
      await expect(band(page)).toContainText('試験の長い名字　長い名前の患者その三十番目（シケンノナガイミョウジ　ナガイナマエノカンジャ）')
      for (const [name, before] of accepted.boxes) {
        const now = long.boxes.get(name) as Box
        expect(Math.abs(now.x - before.x) + Math.abs(now.y - before.y), `長い氏名の行で［${name}］の位置が動いた`).toBeLessThanOrEqual(1)
      }
      expect(long.band.y + long.band.height, '帯が画面の下にはみ出している').toBeLessThanOrEqual(size.height + 1)
      console.log(`計測 M3 長い氏名 ${size.width}×${size.height} ${user}：帯 ${long.band.height}px`)
    })
  }
}

test('#819 PM の回答の2・UW-6-6・R1（HZ-010）：1366×768 で一覧が横にはみ出すなら一覧の区画の中だけが横にスクロールし、右端まで送っても患者ID・氏名（取り違えの印）・カナが見えたまま', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await serveList(page, busyDay())
  await openReception(page)
  await expectPageDoesNotScroll(page)

  const area = await listViewport(page)
  const overflow = area.scrollWidth - area.clientWidth
  test.info().annotations.push({ type: '横のはみ出し', description: `一覧の区画：${overflow}px` })
  // 同じ読みの患者の行（2行目）を選んでおく
  await bodyRows(page).nth(1).click()
  if (overflow > 0) {
    await table(page).evaluate((t) => {
      let n: HTMLElement | null = t.parentElement
      while (n !== null && !(n.scrollWidth > n.clientWidth && /(auto|scroll)/.test(getComputedStyle(n).overflowX))) n = n.parentElement
      if (n !== null) n.scrollLeft = n.scrollWidth
    })
    await expectPageDoesNotScroll(page)
  }
  const after = await listViewport(page)
  const visibleX = (b: Box) => b.x >= after.x - 1 && b.x + b.width <= after.x + after.width + 1
  const r = bodyRows(page).nth(1)
  for (const [label, index] of [['患者ID', 1], ['氏名', 2], ['カナ', 3]] as const) {
    const box = await boxOf(r.locator('td').nth(index))
    expect(visibleX(box), `右端まで送ると「${label}」の列が一覧の区画から外れる（R1。HZ-010）`).toBe(true)
  }
  const mark = r.getByText('同じ読みの患者あり')
  expect(visibleX(await boxOf(mark)), '右端まで送ると取り違えの印が見えなくなる').toBe(true)
  // 列の見出しは、一覧を下まで送っても留まる
  await table(page).evaluate((t) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowY)) n = n.parentElement
    if (n !== null) n.scrollTop = n.scrollHeight
  })
  const th = await boxOf(table(page).getByRole('columnheader', { name: '患者ID' }))
  expect(th.y, '一覧を下まで送ると列の見出しが区画の上から外れる').toBeGreaterThanOrEqual(after.y - 1)
})

test('#819 受入条件・3.5：ログインの直後に、医事職員・医師・看護師は受付一覧、管理栄養士は栄養指導の一覧（#752）、管理者は会計連携の設定が出る。［システムの状態］で今のシステムの状態が開く', async ({ page }) => {
  test.setTimeout(300_000)
  const expected: { user: DevUserId; heading: RegExp }[] = [
    { user: 'dev-clerk', heading: /^受付一覧$/ },
    { user: 'dev-doctor', heading: /^受付一覧$/ },
    { user: 'dev-nurse', heading: /^受付一覧$/ },
    { user: 'dev-dietitian', heading: /^栄養指導の一覧/ },
    { user: 'dev-admin', heading: /^会計連携の設定$/ },
  ]
  for (const e of expected) {
    await page.goto('/')
    await loginByScreen(page, e.user)
    await expect(page.getByRole('main').getByRole('heading', { level: 1 }).first(), `${e.user} のログインの直後の画面`).toHaveText(e.heading)
    await expect(nav(page).locator('[aria-current="page"]')).toHaveCount(1)
    // ［システムの状態］は帯1にあり、押すと今のシステムの状態が開く（左の列の項目は選ばれていない形）
    await page.getByRole('banner').getByRole('button', { name: 'システムの状態' }).click()
    await expect(page.getByRole('heading', { name: 'システム状態' })).toBeVisible()
    await expect(nav(page).locator('[aria-current="page"]')).toHaveCount(0)
    await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
    await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
  }
})
