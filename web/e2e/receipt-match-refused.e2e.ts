// #1407（リスクA。HZ-108）の実装前の受入テスト（通し試験）：レセコンの受付を照らし合わせる画面（L2）で、断られた直後の続けての押しと、本物のフォーカスを、本物のブラウザで確かめる。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1407 の受入条件と【画面の設計】#1407 の5節の表の 1・4(b)・6（1行目だけ）・7。
// 2・3・4(a)・5・6（全部の行）は web/src/billing/receiptMatchRefused.acceptance.test.tsx。10（知らせの全文とボタンが同時に見える）は開発担当・画面設計担当の分で、ここにはない。
// 患者と、別の職員が先に作った ZERO の受付は、本物のサーバーに作る。レセコンの受付の一覧・設定・作る口の 409・結び付ける口の 200 は、ブラウザの中で応答だけを差し替える
// （画面を開いた後に別の職員が受付を作った、という順番を決まった形で起こすため。形と符号は ReceiptVisitOperations.cs・EncounterCreation.cs の今の形）。架空のデータだけを使う。
// 名前の頭の【回帰】は、実装の前から通る試験。
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { layoutSettled } from './support/layout.ts'
import { button, main, nav, prepareVisit, suffix, uniqueKana, type Json, type Visit } from './support/nutrition.ts'

const today = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
const existingTime = '09:05'
const linkButton = (page: Page) => button(main(page), `${existingTime} の受付に結び付ける`)
const createButton = (page: Page) => button(main(page), 'ZERO の受付を作る')
const reason = (page: Page) => main(page).getByText(/注意：この患者には、本日すでに同じ診療科の ZERO の受付があります/)

type Match = { visit: Visit; ref: string; day: string; creates: Json[]; links: { url: string; body: Json }[]; answer: () => void }

/** 照らし合わせる画面を開き、確かめの欄・担当医・来院の種類を入れたところまで。作る要求の答え（409）は answer() まで返さない。 */
async function openMatch(page: Page): Promise<Match> {
  const birthDate = '1958-03-14'
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, '試験 照合', birthDate, uniqueKana())
  const number = `RS${suffix()}`
  const day = today()
  let answer: () => void = () => undefined
  const wait = new Promise<void>((r) => (answer = r))
  const m: Match = { visit, ref: `ref-1407-${number}`, day, creates: [], links: [], answer: () => answer() }

  await page.route('**/api/billing/settings', (route) => route.fulfill({ json: { receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 } }))
  await page.route('**/api/billing/receipt-visits?*', (route) =>
    route.fulfill({
      json: {
        date: day,
        items: [
          {
            externalVisitRef: m.ref,
            externalPatientNumber: number,
            serviceDate: day,
            receiptDepartmentCode: '01',
            receiptPhysicianCode: 'D0001',
            visitTime: '09:10',
            receiptIdentity: { nameKana: visit.kana, birthDate },
            receiptDepartment: { code: '01', departmentId: 'dep-1407', name: '糖尿病内科' },
            receiptPhysician: { code: 'D0001', staffId: null, displayName: null },
            zeroPatient: { patientId: visit.patientId, patientNumber: String(Number(visit.number)), name: visit.name, nameKana: visit.kana, birthDate, hasSameKana: false, hasActiveIdentityLink: false },
            zeroEncounters: [],
            identityMatch: 'match',
            linkedEncounterId: null,
            linkedToOtherPatient: false,
          },
        ],
      },
    }),
  )
  await page.route('**/api/billing/receipt-visits/encounters', async (route) => {
    m.creates.push(route.request().postDataJSON() as Json)
    await wait
    await route.fulfill({
      status: 409,
      contentType: 'application/problem+json',
      body: JSON.stringify({ type: 'urn:zero:problem:same-day-encounter-exists', title: 'x', status: 409, existingEncounter: { encounterId: visit.encounterId, acceptedAt: `${day}T00:05:00Z` }, existingEncounterLinked: false }),
    })
  })
  await page.route('**/api/encounters/*/receipt-visit-link', async (route) => {
    m.links.push({ url: new URL(route.request().url()).pathname, body: route.request().postDataJSON() as Json })
    await route.fulfill({ json: { encounterId: visit.encounterId, patient: { patientId: visit.patientId, patientNumber: String(Number(visit.number)), name: visit.name }, physicianDiffers: false } })
  })

  await page.reload()
  await button(nav(page), 'レセコンの受付').click()
  await main(page).getByRole('row').filter({ hasText: number }).click()
  await button(main(page), '照らし合わせる').click()
  await main(page).getByRole('checkbox', { name: /同じ人であることを、上の表で確かめました/ }).check()
  await main(page).getByLabel('担当医*').selectOption({ label: '架空 医師' })
  await main(page).getByRole('radio', { name: '再診' }).check()
  // 本日の予約を読み終える前に押すと、画面は「どの予約で受け付けるかを選んでください」と出して何も送らない（作るボタンは読み込み中も押せる。#1580）
  await expect(main(page).getByText('本日の予約を読み込んでいます…')).toBeHidden()
  await expect(createButton(page)).toBeEnabled()
  return m
}

async function centerOf(target: Locator): Promise<[number, number]> {
  const b = await target.boundingBox()
  expect(b, '要素が画面にない').not.toBeNull()
  return [b!.x + b!.width / 2, b!.y + b!.height / 2]
}
/** その座標を押すと、そのボタンに当たる。 */
const hits = (target: Locator, [x, y]: [number, number]) => target.evaluate((e, p) => e.contains(document.elementFromPoint(p[0]!, p[1]!)), [x, y])

/** フォーカスが、断りの理由の知らせにある（body でも、ボタンでも、ボタンや表まで含む大きな入れ物でもない）。 */
async function expectFocusOnReason(page: Page, when: string): Promise<void> {
  // soft：フォーカスが違っても、続けての押しで送られるか（患者の記録に残る害）まで見てから落とす
  await expect
    .configure({ soft: true })
    .poll(
      () =>
        page.evaluate(() => {
          const at = document.activeElement
          if (at === null || at === document.body) return 'フォーカスが body に落ちている'
          if (!/本日すでに同じ診療科の ZERO の受付があります/.test(at.textContent ?? '')) return `フォーカスが断りの理由にない（${at.tagName}）`
          return at.querySelector('button, input, select, table') === null ? null : 'フォーカスのある要素が、知らせより大きい'
        }),
      { message: when },
    )
    .toBeNull()
}

for (const size of [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
]) {
  test(`#1407・HZ-108・UI-5-6：${size.width}×${size.height}、［ZERO の受付を作る］が「同じ日の受付がある」（409。結び付けなし）で断られた 150ms 後に、1回目と同じ座標と、［…の受付に結び付ける］の真ん中を続けて押しても（1回の押し・ダブルクリック）、結び付けは送られず、知らせが残り、フォーカスは知らせにある。1秒あけた1回の押しは受ける`, async ({ page }) => {
    await page.setViewportSize(size)
    await page.clock.install()
    const m = await openMatch(page)
    await createButton(page).scrollIntoViewIfNeeded()
    await layoutSettled(page)
    // ページの時計を止める（続けての押しの1秒を、混んだ CI でも同じ長さで測る。performance.now() も止まる）
    await page.clock.pauseAt((await page.evaluate(() => Date.now())) + 1000)
    const first = await centerOf(createButton(page))
    await page.mouse.click(...first)
    await expect.poll(() => m.creates.length).toBe(1)
    m.answer()
    await expect(linkButton(page)).toBeVisible()
    await expectFocusOnReason(page, '断られた直後')
    await layoutSettled(page)
    await page.clock.runFor(150)

    // 1回目と同じ座標。知らせの長さで段の高さが変わり、この座標がボタンから外れることがあるので、続けてボタンの真ん中も押す
    // （そこがボタンに当たることを照らし、守りがなくても通る試験にしない）
    await page.mouse.click(...first)
    expect(m.links, '1回目と同じ座標の押しで、結び付けを送った').toEqual([])
    for (const [wait, clickCount] of [[0, 1], [600, 1], [100, 2]] as const) {
      await page.clock.runFor(wait)
      await layoutSettled(page)
      const at = await centerOf(linkButton(page))
      expect(await hits(linkButton(page), at), '押す所が［…の受付に結び付ける］に当たっていない').toBe(true)
      await page.mouse.click(...at, { clickCount })
      await page.clock.runFor(20)
      await expect(reason(page), '断りの知らせが消えた').toBeVisible()
      await expect(linkButton(page)).toBeEnabled()
      expect(m.links, `続けての押し（${wait}ms 後、${clickCount}回）で、結び付けを送った`).toEqual([])
      await expectFocusOnReason(page, `続けての押し（${wait}ms 後、${clickCount}回）の後`)
    }

    await page.clock.runFor(1_100)
    await page.mouse.click(...(await centerOf(linkButton(page))))
    await expect(main(page).getByText(/結び付けました：患者ID/)).toBeVisible()
    expect(m.links.map((l) => l.url)).toEqual([`/api/encounters/${m.visit.encounterId}/receipt-visit-link`])
    expect(m.creates).toHaveLength(1)
  })
}

test('#1407・HZ-108・UI-7-3・UI-7-6：1366×660、キーボードで［ZERO の受付を作る］を押して断られたら、フォーカスは印の見える形で知らせにあり、Tab 1回で［やめる］、2回で［…の受付に結び付ける］、Enter で、断りに出た受付へ、同じ患者・同じレセコンの受付の結び付けを1件だけ送り、完了の知らせが出る', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 660 })
  const m = await openMatch(page)
  m.answer()
  await createButton(page).focus()
  await page.keyboard.press('Enter')
  await expect(linkButton(page)).toBeVisible()
  await expectFocusOnReason(page, '断られた直後')
  expect(
    await page.evaluate(() => {
      const s = getComputedStyle(document.activeElement!)
      return (s.outlineStyle !== 'none' && parseFloat(s.outlineWidth) > 0) || s.boxShadow !== 'none'
    }),
    'フォーカスの印が見えない',
  ).toBe(true)
  await page.keyboard.press('Tab')
  await expect(button(main(page), 'やめる')).toBeFocused()
  await page.keyboard.press('Tab')
  await expect(linkButton(page)).toBeFocused()
  expect(m.links).toEqual([])
  await page.keyboard.press('Enter')
  await expect(main(page).getByText(new RegExp(`ZERO の受付（${existingTime}）を、レセコンの受付（09:10）に結び付けました：患者ID ${m.visit.number}`))).toBeVisible()
  expect(m.links).toEqual([
    { url: `/api/encounters/${m.visit.encounterId}/receipt-visit-link`, body: { patientId: m.visit.patientId, serviceDate: m.day, externalVisitRef: m.ref, identityConfirmed: true } },
  ])
  expect(m.creates).toHaveLength(1)
})

test('#1407・HZ-108：1366×660、［ZERO の受付を作る］を Enter で押したまま離さず、断られた後も Enter が続いても、結び付けは送られず、作る要求は1件で、フォーカスは知らせにある', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 660 })
  const m = await openMatch(page)
  await createButton(page).focus()
  const hold = async (times: number) => {
    for (let i = 0; i < times; i++) {
      await page.keyboard.down('Enter') // 2回目からは、押したままの繰り返し（repeat）として届く
      await page.waitForTimeout(40)
    }
  }
  await hold(5)
  await expect.poll(() => m.creates.length).toBeGreaterThan(0)
  const refused = page.waitForResponse((r) => r.url().endsWith('/api/billing/receipt-visits/encounters'))
  m.answer()
  await hold(3)
  await refused
  await hold(15) // 断りの段が出るまでと、出た後
  await page.keyboard.up('Enter')
  // 離した後に、押し直した Enter
  for (let i = 0; i < 3; i++) await page.keyboard.press('Enter')
  expect(m.links, 'Enter の続けての押しで、結び付けを送った').toEqual([])
  expect(m.creates).toHaveLength(1)
  await expect(linkButton(page)).toBeVisible()
  await expectFocusOnReason(page, 'Enter を続けた後')
  expect(m.links, 'Enter の続けての押しで、結び付けを送った').toEqual([])
})
