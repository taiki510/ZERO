// #1409・#1476（HZ-015・HZ-001。リスクA）の実装者の通し試験：患者を選ぶ一覧で、画面の側から行を選ばない。応答を待つ間に打ち直したら、前の条件の結果へ進めない。
// 画面の試験（jsdom。src/shell/unchosenRow.acceptance.test.tsx）では測れない、本物のフォーカス・Enter の続けての押し・帯の高さと行の見え方を、本物のブラウザで確かめる。
// レセコンの受付・予約・訂正の一覧は、応答だけをブラウザの中で差し替える（書き込みはしない）。患者を探すは本物のサーバーに患者を2人作る。架空のデータだけを使う。
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { api, band, button, hiddenBecause, main, nav, uniqueKana } from './support/nutrition.ts'

type Json = Record<string, unknown>

const sizes = [
  { width: 1366, height: 660 },
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
]
const today = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
const bodyRows = (page: Page) => main(page).getByRole('table').locator('tbody tr')
const chosen = (page: Page) => main(page).locator('tbody tr[aria-selected="true"]')

/** 同じ姓・同じ読み・同じ性別の患者が並ぶ一覧の患者。0番と1番は、氏名も読みも同じ。 */
const person = (i: number): Json => ({
  patientId: `00000000-0000-4000-8000-0000014090${String(i).padStart(2, '0')}`,
  patientNumber: String(140_900 + i),
  name: i < 2 ? '架空　春子' : `架空　患者${i}`,
  nameKana: i < 2 ? 'カクウ　ハルコ' : 'カクウ　カンジャ',
  birthDate: `19${50 + (i % 40)}-03-14`,
  age: 76 - (i % 40),
  sex: 'female',
  hasSameKana: i < 2,
  hasActiveIdentityLink: false,
})

/** 選んでいない形：選ばれた行がなく、文が全部見え、操作の帯がなく、フォーカスは行の外で body でもない。 */
async function expectNotChosen(page: Page, text: string, at: string): Promise<void> {
  await expect(main(page).getByText(text, { exact: true }), at).toBeVisible()
  expect(await hiddenBecause(main(page).getByText(text, { exact: true })), `${at}：帯の文の全部が見えない`).toBeNull()
  await expect(chosen(page), at).toHaveCount(0)
  expect(await page.evaluate(() => (document.activeElement === document.body ? 'body' : document.activeElement?.closest('tr') ? '行' : 'ほか')), `${at}：フォーカス`).toBe('ほか')
}

/** Enter を続けて押しても、画面が変わらず、患者の要求も出ない。 */
async function enterOpensNothing(page: Page, title: string | RegExp, opened: string[], at: string): Promise<void> {
  for (let i = 0; i < 4; i++) {
    await page.keyboard.press('Enter')
    await page.waitForTimeout(120)
  }
  await expect(page.getByRole('heading', { level: 1, name: title }), at).toBeVisible()
  await expect(chosen(page), at).toHaveCount(0)
  expect(opened, `${at}：患者を開く要求`).toEqual([])
}

/** 見えている中で一番下の行を押しても、選んだ行が帯の下に隠れず（選んだ後に一覧が縮まない）、同じ所をもう一度押しても同じ行に当たる。 */
async function lastVisibleRowStaysVisible(page: Page, at: string): Promise<void> {
  const rows = bodyRows(page)
  const index = await rows.evaluateAll((all) => {
    let area = all[0].closest('table')?.parentElement ?? null
    while (area !== null && !/auto|scroll/.test(getComputedStyle(area).overflowY)) area = area.parentElement
    const bottom = area === null ? 0 : area.getBoundingClientRect().top + area.clientHeight
    return all.findLastIndex((r) => r.getBoundingClientRect().bottom <= bottom)
  })
  expect(index, `${at}：見えている行がない`).toBeGreaterThan(0)
  const row: Locator = rows.nth(index)
  const box = (await row.boundingBox())!
  const point = { x: box.x + box.width / 2, y: box.y + box.height / 2 }
  await page.mouse.click(point.x, point.y)
  await layoutSettled(page)
  await expect(row, at).toHaveAttribute('aria-selected', 'true')
  expect(await hiddenBecause(row.locator('td').first()), `${at}：選んだ行が帯の下に隠れた`).toBeNull()
  expect(await row.evaluate((r, p) => document.elementFromPoint(p.x, p.y)?.closest('tr') === r, point), `${at}：押した所が別の行に替わった`).toBe(true)
}

const watchPatients = (page: Page): string[] => {
  const opened: string[] = []
  page.on('request', (r) => {
    if (/\/api\/patients\/[0-9a-f-]{36}/.test(r.url())) opened.push(r.url())
  })
  return opened
}

// ───────────────────────── レセコンの受付 ─────────────────────────

const receiptRow = (i: number, date: string): Json => {
  const p = person(i)
  return {
    externalVisitRef: `ref-1409-${date}-${i}`,
    externalPatientNumber: `RS1409${String(i).padStart(2, '0')}`,
    serviceDate: date,
    receiptDepartmentCode: '01',
    receiptPhysicianCode: 'D0001',
    visitTime: `${String(9 + Math.floor(i / 6)).padStart(2, '0')}:${String((i % 6) * 10).padStart(2, '0')}`,
    receiptIdentity: { nameKana: p.nameKana, birthDate: p.birthDate },
    receiptDepartment: { code: '01', departmentId: 'dep-1409', name: '内科' },
    receiptPhysician: { code: 'D0001', staffId: 'd-1409', displayName: '架空 医師' },
    zeroPatient: { patientId: p.patientId, patientNumber: p.patientNumber, name: p.name, nameKana: p.nameKana, birthDate: p.birthDate, hasSameKana: p.hasSameKana, hasActiveIdentityLink: false },
    zeroEncounters: [],
    identityMatch: 'match',
    linkedEncounterId: null,
    linkedToOtherPatient: false,
  }
}

test('#1409・HZ-015・HZ-001（レセコンの受付）：開いた直後・日付の欄の Enter・［日付を変える］の後に、どの行も選ばれず、Enter を続けても患者が開かない。↓で入った行が初めて選ばれる。読み直しの間、［一覧を読み直す］は動かない', async ({ page }) => {
  test.setTimeout(90_000)
  let hold: Promise<void> | undefined
  await page.route('**/api/billing/settings', (route) => route.fulfill({ json: { receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 } }))
  await page.route('**/api/billing/receipt-visits?*', async (route) => {
    const date = new URL(route.request().url()).searchParams.get('date') ?? today()
    await hold
    await route.fulfill({ json: { date, items: Array.from({ length: 30 }, (_, i) => receiptRow(i, date)) } })
  })
  const opened = watchPatients(page)
  const text = '受付を選んでいません。一覧の行を選んでください。'
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const loaded = main(page).getByText(/時点の内容（レセコンから読んだ時刻）/)
  for (const size of sizes) {
    const at = `${size.width}×${size.height}`
    await resizeAndSettle(page, size)
    await button(nav(page), '受付一覧').click()
    await button(nav(page), 'レセコンの受付').click()
    await expect(loaded).toBeVisible()
    await expectNotChosen(page, text, `${at} 開いた直後`)
    await enterOpensNothing(page, 'レセコンの受付', opened, `${at} 開いた直後`)

    // 日付の欄の Enter。続けて打った Enter が、読み終えた一覧の行に当たらない
    const field = main(page).getByLabel('日付', { exact: true })
    await field.fill('2026/12/01')
    await page.keyboard.press('Enter')
    await expect(main(page).getByText(/（過去の日）/)).toBeVisible()
    await expect(loaded).toBeVisible()
    await expectNotChosen(page, text, `${at} 日付の欄の Enter の後`)
    await enterOpensNothing(page, 'レセコンの受付', opened, `${at} 日付の欄の Enter の後`)

    await field.fill('2026/12/02')
    await button(main(page), '日付を変える').click()
    await expect(loaded).toBeVisible()
    await expectNotChosen(page, text, `${at} ［日付を変える］の後`)
    await page.keyboard.press('ArrowDown')
    await expect(bodyRows(page).first()).toBeFocused()
    await expect(chosen(page)).toHaveCount(1)
    await expect(band(page)).toContainText('RS140900')

    await lastVisibleRowStaysVisible(page, at)

    // 読み直しの間、ボタンが動かない（動くと、続けて押した2回目が別の所に当たる）
    const reload = button(main(page), '一覧を読み直す')
    const place = await reload.boundingBox()
    let release: () => void = () => undefined
    hold = new Promise<void>((r) => (release = r))
    await reload.click()
    await expect(main(page).getByText('レセコンから読み込んでいます…', { exact: true })).toBeVisible()
    await layoutSettled(page)
    expect((await reload.boundingBox())?.x, `${at}：読んでいる間に［一覧を読み直す］が動いた`).toBeCloseTo(place?.x ?? -1, 0)
    release()
    hold = undefined
    await expect(loaded).toBeVisible()
    expect((await reload.boundingBox())?.x, `${at}：読んだ後に［一覧を読み直す］が動いた`).toBeCloseTo(place?.x ?? -1, 0)
  }
})

// ───────────────────────── 患者を探す ─────────────────────────

async function register(page: Page, kana: string, birthDate: string): Promise<string> {
  const body = { name: '架空 春子', nameKana: kana, birthDate, sex: 'female', postalCode: null, address: null, phone: null }
  let r = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body })
  if (r.status === 409) {
    const candidatePatientIds = (r.json.candidates as { patientId: string }[]).map((c) => c.patientId)
    r = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(r.status, '架空の患者の登録').toBe(201)
  return String(r.json.patientNumber).padStart(7, '0')
}

test('#1409・HZ-001（患者を探す）：同じ氏名・同じ読みの2人が出ても、どの行も選ばれず、Enter を続けても患者が開かない。↓↓ で2人目を選んで Enter を押すと、2人目だけが開く。1人だけのときは、その行が選ばれ、次の Enter で開く', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  await register(page, kana, '1955-02-20')
  await register(page, kana, '1958-06-10')
  const opened = watchPatients(page)
  await page.keyboard.press('F2')
  await page.getByLabel('カナ（先頭から）').fill(kana)
  await page.keyboard.press('Enter')
  await expect(bodyRows(page)).toHaveCount(2)
  await expectNotChosen(page, '患者を選んでいません。一覧の行を選んでください。', '2人')
  await enterOpensNothing(page, /患者を探す/, opened, '2人')
  await page.keyboard.press('ArrowDown')
  await page.keyboard.press('ArrowDown')
  await expect(chosen(page)).toHaveCount(1)
  const second = /\d{7}/.exec(await bodyRows(page).nth(1).innerText())?.[0] ?? '（なし）'
  await expect(band(page)).toContainText(second)
  await page.keyboard.press('Enter')
  await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(second)

  // 1人だけのとき（患者IDで探す）
  await page.keyboard.press('F2')
  await page.getByLabel('患者ID', { exact: true }).fill(second)
  await page.keyboard.press('Enter')
  await expect(bodyRows(page)).toHaveCount(1)
  await expect(bodyRows(page).first()).toBeFocused()
  await expect(band(page)).toContainText(second)
  await expect(page.getByRole('heading', { level: 1, name: '患者を探す' })).toBeVisible() // 自動では開かない
  await page.keyboard.press('Enter')
  await expect(page.getByRole('heading', { level: 1, name: /^基本情報：/ })).toContainText(second)
})

// #1476：応答を待つ間に打ち直した。応答は本物のサーバーのもので、届くのだけを遅らせる
test('#1476・HZ-015・HZ-001（患者を探す）：応答を待つ間に別の患者IDへ打ち直すと、前の患者の結果が届いても、フォーカスも打った番号も欄に残り、誰も選ばれない。続けての Enter は打ち直した番号で探し、その患者だけが開く', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const before = await register(page, kana, '1955-02-20')
  const after = await register(page, kana, '1958-06-10')
  let hold: Promise<void> | undefined
  let release: () => void = () => undefined
  await page.route('**/api/patients/search', async (route) => {
    const response = await route.fetch()
    await hold
    await route.fulfill({ response })
  })
  const opened = watchPatients(page)
  await page.keyboard.press('F2')
  const field = page.getByLabel('患者ID', { exact: true })
  await field.fill(before)
  hold = new Promise<void>((r) => (release = r))
  await page.keyboard.press('Enter')
  await expect(main(page).getByText('探しています…', { exact: true })).toBeVisible()
  await page.keyboard.press('ControlOrMeta+a')
  await page.keyboard.type(after)
  release()
  hold = undefined

  await expect(bodyRows(page)).toHaveCount(1)
  await expect(bodyRows(page).first()).toContainText(before) // 届いたのは、前の番号の患者
  await expect(field).toBeFocused()
  await expect(field).toHaveValue(after)
  await expect(chosen(page)).toHaveCount(0)
  await expect(main(page).getByText('患者を選んでいません。一覧の行を選んでください。', { exact: true })).toBeVisible()
  await expect(button(main(page), '患者を開く')).toHaveCount(0)

  await page.keyboard.press('Enter')
  await expect(bodyRows(page).first()).toContainText(after)
  await expect(bodyRows(page).first()).toBeFocused()
  expect(opened, '行の Enter の前に患者を開いた').toEqual([])
  await page.keyboard.press('Enter')
  await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(after)
  await expect(page.getByRole('region', { name: '開いている患者' })).not.toContainText(before)
})

test('#1476・HZ-015（レセコンの受付・予約一覧）：一覧を待つ間に日付の欄を打ち直すと、前の日付の一覧が届いても、フォーカスは欄に残り、どの行も選ばれず、Enter を続けても患者が開かない', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  let hold: Promise<void> | undefined
  await page.route('**/api/billing/settings', (route) => route.fulfill({ json: { receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 } }))
  await page.route('**/api/billing/receipt-visits?*', async (route) => {
    const date = new URL(route.request().url()).searchParams.get('date') ?? today()
    await hold
    await route.fulfill({ json: { date, items: Array.from({ length: 5 }, (_, i) => receiptRow(i, date)) } })
  })
  await page.route(/\/api\/appointments(\?.*)?$/, async (route) => {
    const response = await route.fetch()
    await hold
    await route.fulfill({ response })
  })
  const opened = watchPatients(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const lists = [
    { list: 'レセコンの受付', label: '日付', loaded: /時点の内容（レセコンから読んだ時刻）/ },
    { list: '予約一覧', label: '予約の日', loaded: /^\d\d:\d\d 時点の内容$/ },
  ]
  for (const { list, label, loaded } of lists) {
    await button(nav(page), list).click()
    await expect(main(page).getByText(loaded), list).toBeVisible()
    const field = main(page).getByLabel(label, { exact: true })
    await field.fill('2026/12/01')
    let release: () => void = () => undefined
    hold = new Promise<void>((r) => (release = r))
    await page.keyboard.press('Enter')
    await expect(main(page).getByText(loaded), list).toHaveCount(0)
    await page.keyboard.press('Backspace')
    release()
    hold = undefined
    await expect(main(page).getByText(loaded), list).toBeVisible()
    await expect(field, list).toBeFocused()
    await expect(chosen(page), list).toHaveCount(0)
    await enterOpensNothing(page, list, opened, list)
  }
})

// ───────────────────────── 予約一覧・訂正の確かめ待ち ─────────────────────────

test('#1409・HZ-015（予約一覧・訂正の確かめ待ち）：開いた直後に、どの行も選ばれず、Enter を続けても患者が開かない。下の端の行を押しても、選んだ行は帯の下に隠れない', async ({ page }) => {
  test.setTimeout(90_000)
  await page.route(/\/api\/appointments(\?.*)?$/, (route) =>
    route.fulfill({
      json: {
        serverToday: today(),
        serverNow: new Date().toISOString(),
        date: today(),
        overdueCount: 0,
        mismatchCount: 0,
        items: Array.from({ length: 30 }, (_, i) => ({
          appointmentId: `00000000-0000-4000-9000-0000014090${String(i).padStart(2, '0')}`,
          serviceDate: today(),
          startTime: `${String(9 + Math.floor(i / 6)).padStart(2, '0')}:${String((i % 6) * 10).padStart(2, '0')}`,
          durationMinutes: 10,
          ...person(i),
          department: { id: 'dep-1409', code: '01', name: '内科' },
          attendingPhysician: { staffId: 'd-1409', displayName: '架空 医師' },
          kind: 'consultation',
          status: 'booked',
          overdue: false,
          encounterId: null,
          cancelReasonKind: null,
          hasMemo: false,
          lastSequence: 1,
          encounterMismatch: false,
          mismatchEncounterId: null,
        })),
      },
    }),
  )
  await page.route('**/api/patients/correction-reviews', (route) =>
    route.fulfill({
      json: {
        items: Array.from({ length: 30 }, (_, i) => ({ kind: 'demographics', patient: person(i), versionId: `v-1409-${i}`, changedFields: ['birthDate'], recordedAt: '2026-12-05T01:00:00Z', recordedBy: { staffId: 'c-1409', displayName: '架空 医事' } })),
        truncated: false,
      },
    }),
  )
  const opened = watchPatients(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  for (const size of sizes) {
    const at = `予約一覧 ${size.width}×${size.height}`
    await resizeAndSettle(page, size)
    await button(nav(page), '受付一覧').click()
    await button(nav(page), '予約一覧').click()
    await expect(main(page).getByText(/^\d\d:\d\d 時点の内容$/)).toBeVisible()
    await expectNotChosen(page, '予約を選んでいません。一覧の行を選んでください。', at)
    await enterOpensNothing(page, '予約一覧', opened, at)
    await lastVisibleRowStaysVisible(page, at)

    const reviews = `訂正の確かめ待ち ${size.width}×${size.height}`
    await button(nav(page), /^訂正の確かめ待ち/).click()
    await expect(bodyRows(page)).toHaveCount(30)
    await expect(main(page).getByText('訂正を選んでいません。一覧の行を選んでください。', { exact: true })).toBeVisible()
    await enterOpensNothing(page, /^訂正の確かめ待ち/, opened, reviews)
    await lastVisibleRowStaysVisible(page, reviews)
  }
})
