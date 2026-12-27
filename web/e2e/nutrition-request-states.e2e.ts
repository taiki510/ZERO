// #752 の画面の通し試験（開発担当）。画面の確認（PR #1089）で見つかった、受入テスト（nutrition-requests.e2e.ts）が測っていない状態を見る。
// 設計は docs/specs/lab-orders-and-nutrition-requests.md 14.3・14.6・14.11。
//   - 画面で書いて自動で保存された後（受入テストは API で作った下書きを開くので、保存の状態の文が短い）
//   - 引き受け済みの依頼を取消した後の知らせ
//   - 保存の失敗のまま別のタブへ移ったときの、記録の確定の帯（HZ-511）
//   - 一覧で選ぶ行を変えたときの［患者を開いて依頼を見る］の位置
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e nutrition-request-states
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { appUrl, loginByScreen, restrictToApp, type DevUserId } from './support/devApp.ts'
import { resizeAndSettle } from './support/layout.ts'

type Json = Record<string, unknown>
type Visit = { number: string; patientId: string; encounterId: string }
const sizes = [
  { width: 1366, height: 660 },
  { width: 1366, height: 768 },
]

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, { method, headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' }, data: body === undefined ? undefined : JSON.stringify(body) })
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  const text = await response.text()
  return (text === '' ? {} : JSON.parse(text)) as Json
}
async function staffPage(browser: Browser, userId: DevUserId): Promise<{ page: Page; close: () => Promise<void> }> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const page = await context.newPage()
  await page.goto('/')
  await loginByScreen(page, userId, { exact: true })
  return { page, close: () => context.close() }
}
/** 流している途中で日付をまたぐと、本日の受付が一覧から消える。日付の変わる前は、変わるまで待つ（caseClock.ts）。 */
async function sameDay(page: Page, baseMs: number): Promise<void> {
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(baseMs + wait)
  if (wait > 0) await page.waitForTimeout(wait)
}
const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
const kanaOf = (length: number) => `カクウ ${Array.from({ length }, () => letters[Math.floor(Math.random() * letters.length)]).join('')}`

async function prepareVisit(clerk: Page, doctor: Page, name: string, kana: string): Promise<Visit> {
  const options = (await apiOk(clerk, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const created = await apiOk(clerk, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate: '1958-03-14', sex: 'female', postalCode: null, address: null, phone: null })
  const patientId = String(created.patientId)
  const encounter = await apiOk(clerk, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId,
    departmentId: options.departments.find((d) => d.name === '糖尿病内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'return',
    identityLinkAcknowledged: false,
  })
  const encounterId = String(encounter.encounterId)
  await apiOk(doctor, 'POST', `/api/encounters/${encounterId}/start-examination`, { patientId })
  return { number: String(created.patientNumber).padStart(7, '0'), patientId, encounterId }
}
async function finalizeRequest(doctor: Page, v: Visit): Promise<{ id: string; versionId: string }> {
  const own = { patientId: v.patientId, encounterId: v.encounterId }
  const created = await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/nutrition-requests`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  const id = String(created.nutritionRequestId)
  const saved = await apiOk(doctor, 'PUT', `/api/nutrition-requests/${id}/draft`, { ...own, expectedRevision: created.revision, purpose: '架空の目的', requestedGuidance: '架空の指導', cautions: '' })
  const r = await apiOk(doctor, 'POST', `/api/nutrition-requests/${id}/finalize`, { requestId: crypto.randomUUID(), ...own, expectedRevision: saved.revision })
  return { id, versionId: String(r.versionId) }
}
const rowOf = (page: Page, v: Visit) => page.getByRole('row').filter({ hasText: v.number })
const orders = (page: Page) => page.getByRole('region', { name: '今回の指示' })
async function openRequests(page: Page, v: Visit): Promise<Locator> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  await rowOf(page, v).click()
  await rowOf(page, v).press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s+対象：患者ID ${v.number}`) })).toBeVisible()
  await orders(page).getByRole('tab', { name: /^依頼（/ }).click()
  return orders(page).getByRole('tabpanel')
}
/** 目的の欄の先頭2行が画面の中にあり、何にも覆われていないこと（V-26）。 */
async function expectTwoLines(purpose: Locator, at: string): Promise<void> {
  const seen = await purpose.evaluate((el) => {
    const r = el.getBoundingClientRect()
    const s = getComputedStyle(el)
    const line = s.lineHeight === 'normal' ? parseFloat(s.fontSize) * 1.2 : parseFloat(s.lineHeight)
    const bottom = r.top + parseFloat(s.borderTopWidth) + parseFloat(s.paddingTop) + line * 2
    const on = (y: number) => document.elementFromPoint(r.left + 10, y) === el
    return { inside: r.top >= 0 && bottom <= window.innerHeight, top: on(r.top + 3), second: on(bottom - 2) }
  })
  expect(seen, `${at}目的の欄の2行`).toEqual({ inside: true, top: true, second: true })
}
/** 記録を確定して「診察終了」にした受付を、「診察中」に戻す。診察画面では、戻した受付の知らせの分だけ指示の面が低くなる。 */
async function finishAndRevert(doctor: Page, v: Visit): Promise<void> {
  const own = { patientId: v.patientId, encounterId: v.encounterId }
  const base = `/api/encounters/${v.encounterId}`
  const detail = await apiOk(doctor, 'GET', base)
  const record = await apiOk(doctor, 'POST', `${base}/records`, { requestId: crypto.randomUUID(), patientId: v.patientId, recordType: 'physician_soap' })
  const saved = await apiOk(doctor, 'PUT', `/api/records/${String(record.recordId)}/draft`, { ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: record.revision, clinicalAt: detail.acceptedAt, subjective: '架空の訴え', objective: '', assessment: '', plan: '架空の計画' })
  await apiOk(doctor, 'POST', `/api/records/${String(record.recordId)}/finalize`, { requestId: crypto.randomUUID(), ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })
  const finished = await apiOk(doctor, 'GET', base)
  await apiOk(doctor, 'POST', `${base}/status-reverts`, { requestId: crypto.randomUUID(), patientId: v.patientId, fromStatus: 'examination_finished', toStatus: 'in_examination', expectedSequence: finished.statusSequence, reason: '架空の理由' })
}
/** 目的の欄の1行目・2行目のそれぞれについて、行の全部が何にも覆われずに見える、面の送り方があること（V-26 の (d)(e)）。面の送りは元に戻す。 */
async function expectTwoLinesByScroll(purpose: Locator, at: string): Promise<void> {
  const seen = await purpose.evaluate((el) => {
    const area = el.closest('[role="tabpanel"]')!
    const kept = area.scrollTop
    const s = getComputedStyle(el)
    const line = parseFloat(s.lineHeight)
    const found = [false, false]
    for (let top = 0; top <= area.scrollHeight - area.clientHeight; top++) {
      area.scrollTop = top
      const r = el.getBoundingClientRect()
      const first = r.top + parseFloat(s.borderTopWidth) + parseFloat(s.paddingTop)
      for (const i of [0, 1]) {
        const from = first + i * line
        found[i] ||= [from + 1, from + line / 2, from + line - 1].every((y) => document.elementFromPoint(r.left + 10, y) === el)
      }
    }
    area.scrollTop = kept
    return found
  })
  expect(seen, `${at}面を送ったときの目的の欄の1行目・2行目`).toEqual([true, true])
}
/** 文の最初から最後までが画面の中にあり、何にも覆われていないこと。 */
async function expectReadable(root: Locator, words: string, at: string): Promise<void> {
  const seen = await root.evaluate((el, target) => {
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT)
    for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) {
      const from = n.textContent!.indexOf(target)
      if (from < 0) continue
      const range = document.createRange()
      range.setStart(n, from)
      range.setEnd(n, from + target.length)
      return [...range.getClientRects()].every((r) => {
        const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)
        return r.top >= 0 && r.bottom <= window.innerHeight && hit !== null && n.parentElement!.contains(hit)
      })
    }
    return 'なし'
  }, words)
  expect(seen, `${at}「${words}」`).toBe(true)
}

for (const size of sizes) {
  const at = `${size.width}×${size.height}：`
  test(`V-26（画面で書いた後）${at}空の欄を開いた直後も、書いて自動で保存された後も、目的の欄の2行が操作の行に覆われない。保存された後は操作の3つのボタンも見える`, async ({ browser, page }) => {
    await sameDay(page, 120_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const doctor = await staffPage(browser, 'dev-doctor')
    const visit = await prepareVisit(clerk.page, doctor.page, '架空 春子', kanaOf(6))
    await clerk.close()
    await doctor.page.setViewportSize(size)
    const pane = await openRequests(doctor.page, visit)
    const purpose = pane.getByLabel(/依頼の目的/)
    await expect(purpose).toBeVisible()
    await expectTwoLines(purpose, `${at}空の`)
    await purpose.pressSequentially('架空の目的の1行目\n架空の目的の2行目')
    await expectTwoLines(purpose, `${at}書いている途中の`)
    await expect(pane.getByText(/^保存しました（\d\d:\d\d）$/)).toBeVisible({ timeout: 15_000 })
    await expectTwoLines(purpose, `${at}保存された後の`)
    for (const name of ['下書きを保存する', '下書きを破棄する', '内容を確かめて確定する']) await expect(pane.getByRole('button', { name }), `${at}［${name}］`).toBeInViewport({ ratio: 0.99 })
    await doctor.close()
  })

  // 氏名の長い患者は見出しの行が2段に折れる（#1106）
  for (const [who, name, kanaLength] of [['氏名の短い患者', '架空 春子', 6], ['氏名の長い患者', '架空 長名前春子左衛門尉子', 9]] as const) {
    test(`V-26（「診察終了」から戻した受付。${who}）${at}空の欄・書いている途中・保存された後のどれでも、面を送れば目的の欄の2行が読め、操作の3つのボタンにも届く`, async ({ browser, page }) => {
      await sameDay(page, 120_000)
      const clerk = await staffPage(browser, 'dev-clerk')
      const doctor = await staffPage(browser, 'dev-doctor')
      const visit = await prepareVisit(clerk.page, doctor.page, name, kanaOf(kanaLength))
      await clerk.close()
      await finishAndRevert(doctor.page, visit)
      await doctor.page.setViewportSize(size)
      const pane = await openRequests(doctor.page, visit)
      // 確かめる状態（知らせで指示の面が低くなっている）になっていること
      await expect(doctor.page.getByText(/この受付は「診察終了」から戻されています/)).toBeVisible()
      const purpose = pane.getByLabel(/依頼の目的/)
      await expect(purpose).toBeVisible()
      await expectTwoLinesByScroll(purpose, `${at}空の`)
      await purpose.pressSequentially('架空の目的の1行目\n架空の目的の2行目')
      await expect(pane.getByRole('button', { name: '内容を確かめて確定する' })).toBeEnabled()
      await expectTwoLinesByScroll(purpose, `${at}書いている途中の`)
      await expect(pane.getByText(/^保存しました（\d\d:\d\d）$/)).toBeVisible({ timeout: 15_000 })
      await expectTwoLinesByScroll(purpose, `${at}保存された後の`)
      for (const name of ['下書きを保存する', '下書きを破棄する', '内容を確かめて確定する']) {
        const button = pane.getByRole('button', { name })
        await button.scrollIntoViewIfNeeded()
        await expect(button, `${at}［${name}］`).toBeInViewport({ ratio: 0.8 })
      }
      await doctor.close()
    })
  }

  test(`HZ-516（取消の後の知らせ）${at}引き受け済みの依頼を取り違えで取消すと、引き受けた人に直接伝える文が、面を送らずに読める`, async ({ browser, page }) => {
    await sameDay(page, 120_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const doctor = await staffPage(browser, 'dev-doctor')
    const dietitian = await staffPage(browser, 'dev-dietitian')
    const visit = await prepareVisit(clerk.page, doctor.page, '架空 春子', kanaOf(6))
    const request = await finalizeRequest(doctor.page, visit)
    await apiOk(dietitian.page, 'POST', `/api/nutrition-requests/${request.id}/accept`, { requestId: crypto.randomUUID(), patientId: visit.patientId, expectedVersionId: request.versionId })
    await clerk.close()
    await dietitian.close()
    await doctor.page.setViewportSize(size)
    const pane = await openRequests(doctor.page, visit)
    await pane.getByRole('button', { name: '取消にする' }).click()
    const dialog = doctor.page.getByRole('dialog', { name: '栄養指導の依頼を取消にする' })
    await dialog.getByRole('radio', { name: /取り違え/ }).check()
    await dialog.getByRole('textbox').fill('架空の理由')
    await dialog.getByRole('button', { name: '取消にする' }).click()
    await expect(pane).toContainText(/依頼を取消しました（\d\d:\d\d）。架空 栄養士に、直接伝えてください。/)
    await expectReadable(pane, '架空 栄養士に、直接伝えてください。', at)
    await doctor.close()
  })
}

test('REQ-412-1・HZ-511：依頼の保存に失敗したまま処方のタブへ移っても、タブと確定の帯に出て、記録を確定できない。帯の高さは変わらない。保存できると失敗の文が消える', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const visit = await prepareVisit(clerk.page, doctor.page, '架空 春子', kanaOf(6))
  await clerk.close()
  const d = doctor.page
  const pane = await openRequests(d, visit)
  await d.getByRole('textbox', { name: /^S/ }).fill('架空の訴え')
  const footer = d.locator('footer').filter({ has: d.getByRole('button', { name: '内容を確かめて確定する' }) })
  const finalize = footer.getByRole('button', { name: '内容を確かめて確定する' })
  await expect(finalize).toBeEnabled()
  const height = (await footer.boundingBox())!.height

  const creating = (url: URL) => url.pathname.endsWith('/nutrition-requests')
  await d.route(creating, (route) => (route.request().method() === 'POST' ? route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{"status":500}' }) : route.fallback()))
  await pane.getByLabel(/依頼の目的/).fill('架空の目的')
  await orders(d).getByRole('tab', { name: /^処方/ }).click()
  await expect(orders(d).getByRole('tab', { name: '依頼（保存していない入力あり）' })).toBeVisible()
  await expect(footer).toContainText('先に、依頼の保存していない入力を保存か破棄してください')
  await expect(finalize).toBeDisabled()
  expect((await footer.boundingBox())!.height, '帯の高さ').toBe(height)

  await footer.getByRole('button', { name: '依頼の面を開く' }).click()
  await expect(pane).toContainText('保存できませんでした。入力は残っています。')
  await expect(pane.getByLabel(/依頼の目的/)).toHaveValue('架空の目的')
  await d.unroute(creating)
  await pane.getByRole('button', { name: '下書きを保存する' }).click()
  await expect(orders(d).getByRole('tab', { name: '依頼（下書き 1・確定 0）' })).toBeVisible()
  await expect(pane).not.toContainText('保存できませんでした')
  await expect(finalize).toBeDisabled()
  await doctor.close()
})

test('UI-2-5：栄養指導の一覧で、氏名の短い行を選んでも長い行を選んでも、［患者を開いて依頼を見る］の左の端の位置が同じ', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const short = await prepareVisit(clerk.page, doctor.page, '架空 甲子', kanaOf(6))
  const long = await prepareVisit(clerk.page, doctor.page, '架空 長名前春子左衛門尉子', `${kanaOf(12)}ナガイナマエノコ`)
  for (const v of [short, long]) await finalizeRequest(doctor.page, v)
  await clerk.close()
  await doctor.close()
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const d = dietitian.page
  for (const size of [...sizes, { width: 1920, height: 1080 }]) {
    await resizeAndSettle(d, size)
    const left: number[] = []
    for (const v of [short, long]) {
      await rowOf(d, v).click()
      const band = d.getByRole('region', { name: '選んだ行の操作' })
      await expect(band).toContainText(v.number)
      const open = band.getByRole('button', { name: '患者を開いて依頼を見る' })
      await expect(open).toBeInViewport({ ratio: 0.99 })
      left.push((await open.boundingBox())!.x - (await band.boundingBox())!.x)
    }
    expect(left[0], `${size.width}×${size.height}`).toBe(left[1])
  }
  await dietitian.close()
})
