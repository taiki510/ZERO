// #822 実装者の通し試験：レセコンの受付（L1）の一覧の列が、長い値・状態の文のどれでも隣の列に重ならない（PR #1076 の M1 と同じ形を防ぐ。HZ-001・HZ-108）。
// 一覧の応答だけをブラウザの中で差し替え、書き込みはしない。架空のデータだけを使う。
// 会計連携（B）は、文書の件数の1行（documents.md 20.6 の2）が注意の枠になっても、会計の結果が送らずに見えること。#822 の2面と #550 の1行は別々に作られ、重ねた高さは、どちらの受入テストも測っていない。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { cellsOverflowing } from './support/cells.ts'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { addAllergy, apiOk, nav, own, physicianRecord, prepareVisit, soap, staffPage, startExamination, uniqueKana, type Visit } from './support/nutrition.ts'
import { expectSeen, unseen } from './support/visible.ts'

const today = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
const longName = '試験　長い名前の太郎左衛門之助輔'
const longKana = 'シケン　ナガイナマエノタロウザエモンノスケ'

function row(i: number, over: Record<string, unknown> = {}, patient: Record<string, unknown> | null = {}): Record<string, unknown> {
  return {
    externalVisitRef: `ref-822i-${i}`,
    externalPatientNumber: `RS8220${i}`,
    serviceDate: today(),
    receiptDepartmentCode: '01',
    receiptPhysicianCode: 'D0001',
    visitTime: `09:0${i}`,
    receiptIdentity: { nameKana: longKana, birthDate: '1958-03-14' },
    receiptDepartment: { code: '01', departmentId: 'dep-822', name: '糖尿病内科' },
    receiptPhysician: { code: 'D0001', staffId: 'd-822', displayName: '架空　医師の長い表示名' },
    zeroPatient: patient === null ? null : { patientId: `p-822i-${i}`, patientNumber: String(9_999_990 + i), name: longName, nameKana: longKana, birthDate: '1958-03-14', hasSameKana: true, hasActiveIdentityLink: true, ...patient },
    zeroEncounters: patient === null ? null : [],
    identityMatch: patient === null ? 'not_comparable' : 'match',
    linkedEncounterId: null,
    linkedToOtherPatient: false,
    ...over,
  }
}
const encounter = (over: Record<string, unknown>) => ({ encounterId: 'e-822i', acceptedAt: `${today()}T00:05:00Z`, department: { id: 'dep-822', code: '01', name: '糖尿病内科' }, attendingPhysician: { staffId: 'd-822', displayName: '架空　医師の長い表示名' }, visitKind: 'return', status: 'accepted', linked: false, submitted: false, sameDepartment: true, ...over })
const items = () => [
  row(0),
  row(1, { zeroEncounters: [encounter({})] }),
  row(2, { linkedToOtherPatient: true }),
  row(3, { identityMatch: 'mismatch' }),
  row(4, { identityMatch: 'not_comparable', receiptIdentity: { nameKana: null, birthDate: null } }),
  row(5, {}, null),
  row(6, { receiptDepartment: { code: '01', departmentId: null, name: null }, receiptPhysician: { code: 'D0009', staffId: null, displayName: null } }),
]

async function openList(page: Page): Promise<void> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  await page.route('**/api/billing/settings', (route) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 }) }))
  await page.route('**/api/billing/receipt-visits?*', (route) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ date: today(), items: items() }) }))
  await page.reload()
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: 'レセコンの受付' }).click()
  await expect(page.getByRole('row').filter({ hasText: 'RS82200' })).toBeVisible()
}

test('#822 HZ-001・HZ-108：レセコンの受付の一覧は、長い氏名・カナ、印が2つの行、比べられない・合わない・別の患者に結び付いた・対応のない行が並んでも、1366 と 1920 の幅で文字が隣の列に重ならず、横に送れない', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await openList(page)
  const rows = page.getByRole('row').filter({ hasText: /RS8220\d/ })
  await expect(rows).toHaveCount(items().length)
  for (const size of [{ width: 1366, height: 768 }, { width: 1920, height: 1080 }]) {
    await resizeAndSettle(page, size)
    expect.soft(await cellsOverflowing(rows), `${size.width}：文字が列からはみ出している`).toEqual([])
    const wide = await page.getByRole('main').getByRole('table').evaluate((t) => {
      let n = t.parentElement
      while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowX)) n = n.parentElement
      return n === null ? 0 : n.scrollWidth - n.clientWidth
    })
    expect.soft(wide, `${size.width}：一覧が横に送れる`).toBeLessThanOrEqual(1)
  }
})

/** 帯2が最も高くなる患者（長い氏名・カナ、同じ読み、薬のアレルギー、同一人物の疑い3人）の、来院が受理された今日の受付。 */
async function prepareTallBand(clerk: Page, doctor: Page): Promise<Visit> {
  const kana = `${uniqueKana(5)}ナガイナマエノタロウザエモンノスケ`
  const v = await prepareVisit(clerk, longName, '1958-03-14', kana)
  await prepareVisit(clerk, longName, '1958-03-15', kana)
  for (const [i, name] of ['試験　一郎', '試験　二郎', '試験　三郎'].entries()) {
    const other = await prepareVisit(clerk, name, `1960-01-0${i + 1}`, uniqueKana())
    await apiOk(clerk, 'POST', `/api/patients/${v.patientId}/identity-links`, { otherPatientId: other.patientId, reason: '架空の理由：同じ保険証の番号で別の番号に受付がある' })
  }
  await startExamination(doctor, v)
  await addAllergy(doctor, v)
  await physicianRecord(doctor, v, soap('架空'))
  await apiOk(clerk, 'POST', `/api/patients/${v.patientId}/receipt-system-link`, { externalPatientNumber: `ZG${Date.now().toString(36).toUpperCase()}`, confirmedPatientNumber: String(Number(v.number)) })
  const submitted = await apiOk(clerk, 'POST', `/api/encounters/${v.encounterId}/billing-submissions`, { idempotencyKey: crypto.randomUUID(), patientId: v.patientId })
  expect(submitted.status, '準備：来院の送信が受理されていない（手元では、DB を残したままアプリを起動し直すと起きる）').toBe('accepted')
  return v
}

test('#822・#550 V-01（会計連携。帯2が最も高くなる患者に、渡していない文書がある・文書の件数を読めない。「患者を切り替えました」の知らせが消えた後）：1366×768 で、文書の件数の注意の全文とボタン、来院の状態、会計の結果の伝票（1件）と2つの操作が、送らずに全部見える。1366×660 でも、件数の注意と見出しの行は見え、ページ全体は送れない', async ({ browser, page }) => {
  test.setTimeout(120_000)
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const v = await prepareTallBand(page, doctor.page)
  await doctor.close()
  await page.route(`**/api/encounters/${v.encounterId}/settlement`, (route) =>
    route.request().method() !== 'GET'
      ? route.abort()
      : route.fulfill({
          json: {
            settlement: {
              state: 'found', inquiryId: '00000000-0000-4000-8000-000000000823', inquiredAt: new Date().toISOString(), inquiredBy: { staffId: 'c-822', displayName: '架空 医事' }, cause: null, candidateCount: null, confirmation: null, allowedActions: ['inquire', 'confirm'],
              invoices: [{ invoiceNumber: '0012345', groupInvoiceNumber: null, billed: { obtained: true, yen: 1250 }, paid: { obtained: true, yen: 300 }, unpaid: { obtained: false, yen: null } }],
            },
          },
        }),
  )
  const countsUrl = `**/api/patients/${v.patientId}/document-counts*`
  const main = page.getByRole('main')
  const settlement = main.getByRole('region', { name: /会計の結果$/ })
  const cases = [
    { name: '渡していない文書がある', fulfill: { status: 200, json: { ...own(v), counts: { undelivered: 12, undeliveredPreviousEncounters: 10, inProgress: 3 } } }, text: /この患者に、渡していない文書が12件あります（うち前の受付10件）。書いている途中の文書が3件あります。（\d\d:\d\d時点）/, button: '文書を開く' },
    { name: '文書の件数を読めない', fulfill: { status: 503, json: {} }, text: '渡す文書：読み込めませんでした。ないとは限りません。', button: '読み直す' },
  ]
  for (const c of cases) {
    await page.unroute(countsUrl)
    await page.route(countsUrl, (route) => route.fulfill(c.fulfill))
    await page.reload() // 文書の件数は、患者を開いた回ごとに読む
    for (const size of [{ width: 1366, height: 768 }, { width: 1366, height: 660 }]) {
      const when = `${c.name} ${size.width}×${size.height}`
      await page.setViewportSize(size)
      await nav(page).getByRole('button', { name: '受付一覧' }).click()
      const row = page.getByRole('row').filter({ hasText: v.number })
      await row.click()
      await row.press('Enter')
      await expect(settlement.getByRole('button', { name: '会計の結果を照会する' })).toBeEnabled()
      await expect(main.getByRole('button', { name: c.button, exact: true })).toBeVisible()
      // 開いてから8秒の間は、帯2に「患者を切り替えました」が1行足される（UI-3-6）。消えた後の形で測る
      await expect(page.getByText(/^患者を切り替えました/)).toHaveCount(0, { timeout: 15_000 })
      await layoutSettled(page)
      expect.soft(await unseen(main, c.text), `${when}：文書の件数の注意の全部が見えない`).toBeNull()
      await expectSeen([
        [`${when}：見出し`, main.getByRole('heading', { name: /^会計連携/ })],
        [`${when}：［受付一覧に戻る］`, main.getByRole('button', { name: '受付一覧に戻る' })],
        [`${when}：［${c.button}］`, main.getByRole('button', { name: c.button, exact: true })],
      ])
      expect.soft(await page.evaluate(() => document.documentElement.scrollHeight - window.innerHeight), `${when}：ページ全体が縦に送れる`).toBeLessThanOrEqual(1)
      if (size.height !== 768) continue
      expect.soft(await unseen(main, /来院：受理/), `${when}：来院の状態の全部が見えない`).toBeNull()
      for (const text of [/伝票番号.*?0012345/, '1,250円', '300円', '取得できなかった']) expect.soft(await unseen(settlement, text), `${when}：会計の結果の ${String(text)} の全部が見えない`).toBeNull()
      await expectSeen([
        [`${when}：［会計済みにする…］`, settlement.getByRole('button', { name: '会計済みにする…' })],
        [`${when}：［会計の結果を照会する］`, settlement.getByRole('button', { name: '会計の結果を照会する' })],
      ])
    }
  }
})
