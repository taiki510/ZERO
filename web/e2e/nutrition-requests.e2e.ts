// #752（栄養指導の依頼と管理栄養士の一覧の画面。リスクA。REQ-412）の画面の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は docs/specs/lab-orders-and-nutrition-requests.md 14節。画面の試験（vitest。偽の API）では見つからない、画面とサーバーの組み合わせと、送らずに見える項目を確かめる：
//   - V-23：医師が依頼を出し、管理栄養士が一覧から開いて引き受け、医師が［読み直す］と、引き受けた人と日時が出る。同じ読みの別の患者の依頼は変わらない（HZ-010）
//   - V-18・V-22・V-26・V-27：1366×660 と 1366×768 で、見落とすと困る項目と操作が送らずに見える
// 予約は置かない（case01.e2e.ts は本日の予約が0件であることを前提にする）。V-20（理由を選ばせる設定）は、この設定を通し試験から変える道がないので画面の試験で見る。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e nutrition-requests
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { appUrl, loginByScreen, restrictToApp, type DevUserId } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 } })

type Json = Record<string, unknown>
const sizes = [
  { width: 1366, height: 660 },
  { width: 1366, height: 768 },
]

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  return { status: response.status(), json: (text === '' ? {} : JSON.parse(text)) as Json }
}
async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const r = await api(page, method, path, body)
  expect(r.status, `${method} ${path}`).toBeLessThan(400)
  return r.json
}

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
function uniqueKana(length = 6): string {
  let given = ''
  for (let i = 0; i < length; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

/** 職員ごとに別のブラウザの枠（医師の画面を開いたまま、管理栄養士が操作する）。 */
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

type Visit = { name: string; kana: string; number: string; patientId: string; encounterId: string }

/** 準備（API。医事職員で）：架空の患者と、本日の受付（糖尿病内科、担当 架空 医師）を作る。 */
async function prepareVisit(clerk: Page, name: string, birthDate: string, kana: string): Promise<Visit> {
  const options = (await apiOk(clerk, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const body = { name, nameKana: kana, birthDate, sex: 'female', postalCode: null, address: null, phone: null }
  let created = await api(clerk, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body })
  if (created.status === 409) {
    const candidatePatientIds = (created.json.candidates as { patientId: string }[]).map((c) => c.patientId)
    created = await api(clerk, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(created.status).toBe(201)
  const patientId = String(created.json.patientId)
  const encounter = await apiOk(clerk, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId,
    departmentId: options.departments.find((d) => d.name === '糖尿病内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'return',
    identityLinkAcknowledged: false,
  })
  return { name, kana, number: String(created.json.patientNumber).padStart(7, '0'), patientId, encounterId: String(encounter.encounterId) }
}
/** 準備（API）：長い患者（氏名・カナが長く、「同じ読みの患者あり」「同一人物の疑い」の両方が付く）。 */
async function prepareLongPatient(clerk: Page): Promise<Visit> {
  const kana = `${uniqueKana(12)}ナガイナマエノコ`
  const twin = await prepareVisit(clerk, '架空 長名前花子左衛門尉子', '1957-02-03', kana)
  const long = await prepareVisit(clerk, '架空 長名前春子左衛門尉子', '1958-03-14', kana)
  await apiOk(clerk, 'POST', `/api/patients/${long.patientId}/identity-links`, { otherPatientId: twin.patientId, reason: '架空の確かめ' })
  return long
}

type Texts = { purpose: string; requestedGuidance: string; cautions: string }
type Request = { id: string; versionId: string }
const own = (v: Visit) => ({ patientId: v.patientId, encounterId: v.encounterId })
async function startExamination(doctor: Page, v: Visit): Promise<void> {
  await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId: v.patientId })
}
async function draftRequest(doctor: Page, v: Visit, texts: Texts): Promise<{ id: string; revision: number }> {
  const created = await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/nutrition-requests`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  const id = String(created.nutritionRequestId)
  const saved = await apiOk(doctor, 'PUT', `/api/nutrition-requests/${id}/draft`, { ...own(v), expectedRevision: created.revision, ...texts })
  return { id, revision: Number(saved.revision) }
}
async function finalizeRequest(doctor: Page, v: Visit, texts: Texts): Promise<Request> {
  const d = await draftRequest(doctor, v, texts)
  const r = await apiOk(doctor, 'POST', `/api/nutrition-requests/${d.id}/finalize`, { requestId: crypto.randomUUID(), ...own(v), expectedRevision: d.revision })
  return { id: d.id, versionId: String(r.versionId) }
}
const acceptRequest = (dietitian: Page, v: Visit, r: Request) =>
  apiOk(dietitian, 'POST', `/api/nutrition-requests/${r.id}/accept`, { requestId: crypto.randomUUID(), patientId: v.patientId, expectedVersionId: r.versionId })
const short = (n: string): Texts => ({ purpose: `${n}の目的`, requestedGuidance: `${n}の指導`, cautions: '' })

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const band = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
const rowOf = (page: Page, v: Visit) => page.getByRole('row').filter({ hasText: v.number })
const orders = (page: Page) => page.getByRole('region', { name: '今回の指示' })

/** 全体が画面の中にあること（一部だけ見えているのを数えない）。 */
async function expectWhole(item: Locator, what: string): Promise<void> {
  await expect(item, what).toBeInViewport({ ratio: 0.99 })
}
/** 覆われずに押せる位置にあること（中央の点に、その要素か中身が出ている）。 */
async function expectOnTop(item: Locator, what: string): Promise<void> {
  const onTop = await item.evaluate((el) => {
    const r = el.getBoundingClientRect()
    const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)
    return hit !== null && (el === hit || el.contains(hit))
  })
  expect(onTop, `${what}が覆われていない`).toBe(true)
}
/**
 * 画面の大きさを変えた後、配置の測り直しが済むまで待つ（#714）。
 * 診察画面は、段の高さと操作の行の留め方を ResizeObserver で測り直す。これは次の描画のときに動くので、大きさを変えた直後は前の大きさの配分のままである。
 * 欄・面・操作の行の位置が、続けて5回の描画で変わらなくなるのを待つ。合否は見ない（覆われたまま落ち着けば、後の確かめが落ちる）。
 */
async function layoutSettled(field: Locator): Promise<void> {
  await field.evaluate(async (el) => {
    const area = el.closest('[role="tabpanel"]')!
    const places = () => JSON.stringify([el, area, ...area.querySelectorAll('button')].map((n) => n.getBoundingClientRect()))
    let last = ''
    for (let same = 0; same < 5; ) {
      await new Promise(requestAnimationFrame)
      const now = places()
      same = now === last ? same + 1 : 0
      last = now
    }
  })
}
async function openList(page: Page): Promise<void> {
  const place = nav(page).getByRole('button', { name: /^栄養指導の一覧/ })
  await expect(place).toBeVisible()
  await place.click()
  await expect(page.getByRole('heading', { name: /^栄養指導の一覧/, level: 1 })).toBeVisible()
  await expect(page.getByText(/時点の内容/)).toBeVisible()
}
async function openExam(page: Page, v: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await rowOf(page, v).click()
  await rowOf(page, v).press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s+対象：患者ID ${v.number}`) })).toBeVisible()
  const requestTab = orders(page).getByRole('tab', { name: /^依頼（/ })
  await expect(requestTab).toBeVisible()
  await requestTab.click()
}

test('V-23・REQ-412-1・2・3・HZ-010：医師が診察画面で依頼を出し、管理栄養士が一覧から引き受け、医師が［読み直す］と、引き受けた人と日時が3つの画面に出る。同じ読みの別の患者の依頼は引き受け待ちのまま', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const kana = uniqueKana()
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 春子', '1958-03-14', kana)
  const twin = await prepareVisit(clerk.page, '架空 晴子', '1961-07-02', kana)
  await clerk.close()

  // 医師：診察画面で依頼を書き、確定する
  const doctor = await staffPage(browser, 'dev-doctor')
  await startExamination(doctor.page, visit)
  await startExamination(doctor.page, twin)
  await finalizeRequest(doctor.page, twin, short('別の患者'))
  await openExam(doctor.page, visit)
  const pane = orders(doctor.page).getByRole('tabpanel')
  await pane.getByLabel(/依頼の目的/).fill('架空の目的：間食の量と時間')
  await pane.getByLabel(/注意点/).fill('架空の注意')
  await pane.getByRole('button', { name: '内容を確かめて確定する' }).click()
  const dialog = doctor.page.getByRole('dialog', { name: '栄養指導の依頼を確定する' })
  await expect(dialog).toContainText(visit.number)
  await expect(dialog).toContainText('架空の目的：間食の量と時間')
  await dialog.getByRole('button', { name: '確定する', exact: true }).click()
  await expect(pane).toContainText('引き受け待ち')

  // 管理栄養士：ログインの直後の一覧から、行を選んで開き、引き受ける
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const d = dietitian.page
  await expect(d.getByRole('heading', { name: /^栄養指導の一覧/, level: 1 })).toBeVisible()
  await expect(rowOf(d, visit)).toContainText('1958/03/14')
  await expect(rowOf(d, twin)).toContainText('1961/07/02')
  await expect(rowOf(d, visit)).toContainText('引き受け待ち')
  await rowOf(d, visit).click()
  await expect(band(d)).toContainText(visit.number)
  await band(d).getByRole('button', { name: '患者を開いて依頼を見る' }).click()
  await expect(d.getByRole('heading', { name: new RegExp(`^栄養指導の依頼\\s*対象：患者ID ${visit.number}`) })).toBeVisible()
  await expect(d.getByRole('main')).toContainText('架空の目的：間食の量と時間')
  await expect(d.getByRole('main')).not.toContainText('別の患者の目的')
  await d.getByRole('button', { name: '依頼を引き受ける' }).click()
  const done = d.getByText(/依頼を引き受けました（\d\d:\d\d）。/).first()
  await expect(done).toBeVisible()
  const at = /（(\d\d:\d\d)）/.exec(await done.innerText())![1]!
  await expect(d.getByRole('main')).toContainText('引き受け済み（記録なし）')
  await expect(d.getByRole('button', { name: '依頼を引き受ける' })).toHaveCount(0)
  await d.getByRole('button', { name: '栄養指導の一覧に戻る' }).click()
  await expect(rowOf(d, visit)).toContainText('引き受け済み（記録なし）')
  await expect(rowOf(d, visit)).toContainText('架空 栄養士')
  await expect(rowOf(d, visit)).toContainText(at)
  await expect(rowOf(d, twin)).toContainText('引き受け待ち')

  // 医師：開いたままの画面で読み直す
  await expect(pane).toContainText('引き受け待ち')
  await pane.getByRole('button', { name: '読み直す' }).click()
  await expect(pane).toContainText('引き受け済み（記録なし）')
  await expect(pane).toContainText('架空 栄養士')
  await expect(pane).toContainText(at)
  await dietitian.close()
  await doctor.close()
})

test('V-18（予約の行は置かない）・V-22・HZ-001：長い患者の依頼で、一覧の見出しの件数・行の見分け・［患者を開いて依頼を見る］と、開いた画面の依頼の全文・［依頼を引き受ける］が、送らずに見える', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const long = await prepareLongPatient(clerk.page)
  const others: Visit[] = []
  for (const n of ['甲子', '乙子', '丙子', '丁子']) others.push(await prepareVisit(clerk.page, `架空 ${n}`, '1960-04-05', uniqueKana()))
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  for (const v of [long, ...others]) await startExamination(doctor.page, v)
  // 先頭の組（確かめ待ちの取消）→ 長い患者（引き受け待ちで、確定がいちばん古い）→ 残り
  const sixty = (c: string) => `${c}${'あいうえおかきくけこ'.repeat(6)}`.slice(0, 60)
  const texts: Texts = { purpose: sixty('目'), requestedGuidance: sixty('導'), cautions: sixty('注') }
  await finalizeRequest(doctor.page, long, texts)
  const voided = await finalizeRequest(doctor.page, others[0]!, short('取消'))
  await acceptRequest(dietitian.page, others[0]!, voided)
  await apiOk(doctor.page, 'POST', `/api/nutrition-requests/${voided.id}/cancel`, { requestId: crypto.randomUUID(), ...own(others[0]!), expectedVersionId: voided.versionId, cause: 'other', reason: '架空の理由' })
  for (const v of others.slice(1)) await finalizeRequest(doctor.page, v, short(v.name))
  await doctor.close()

  const d = dietitian.page
  for (const size of sizes) {
    const at = `${size.width}×${size.height}：`
    await d.setViewportSize(size)
    await openList(d)
    await d.getByRole('button', { name: '一覧を読み直す' }).click()
    const row = rowOf(d, long)
    await expect(row).toContainText('引き受け待ち')
    await row.click()
    await expect(band(d)).toContainText(long.number)
    for (const t of [/引き受け待ち \d+件/, /記録がまだ \d+件/, /取消の確かめ待ち \d+件/]) await expectWhole(d.getByRole('main').getByText(t).first(), `${at}見出しの件数 ${String(t)}`)
    for (const t of [long.number, long.name, '引き受け待ち']) {
      const item = row.getByText(t).first()
      await expectWhole(item, `${at}行の ${t}`)
      await expectOnTop(item, `${at}行の ${t}`)
    }
    const open = band(d).getByRole('button', { name: '患者を開いて依頼を見る' })
    await expectWhole(open, `${at}［患者を開いて依頼を見る］`)
    await expectOnTop(open, `${at}［患者を開いて依頼を見る］`)

    // V-22：開いた画面
    await open.click()
    await expect(d.getByRole('heading', { name: new RegExp(`^栄養指導の依頼\\s*対象：患者ID ${long.number}`) })).toBeInViewport({ ratio: 0.99 })
    const main = d.getByRole('main')
    for (const t of ['架空 医師', texts.purpose, texts.requestedGuidance, texts.cautions]) await expectWhole(main.getByText(t).first(), `${at}依頼の ${t.slice(0, 6)}`)
    const accept = main.getByRole('button', { name: '依頼を引き受ける' })
    await expectWhole(accept, `${at}［依頼を引き受ける］`)
    await expectOnTop(accept, `${at}［依頼を引き受ける］`)
    await d.getByRole('button', { name: '栄養指導の一覧に戻る' }).click()
  }
  await dietitian.close()
})

test('V-26（処方の確定は置かない）：依頼の下書きがある診察画面で、目的の欄の先頭2行と操作の3つのボタンが、送らずに見える', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 春子', '1958-03-14', uniqueKana())
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  await startExamination(doctor.page, visit)
  const detail = await apiOk(doctor.page, 'GET', `/api/encounters/${visit.encounterId}`)
  const record = await apiOk(doctor.page, 'POST', `/api/encounters/${visit.encounterId}/records`, { requestId: crypto.randomUUID(), patientId: visit.patientId, recordType: 'physician_soap' })
  const three = '架空の1行目\n架空の2行目\n架空の3行目'
  await apiOk(doctor.page, 'PUT', `/api/records/${String(record.recordId)}/draft`, { ...own(visit), versionNumber: 1, attemptNumber: 1, expectedRevision: record.revision, clinicalAt: detail.acceptedAt, subjective: three, objective: three, assessment: three, plan: three })
  await draftRequest(doctor.page, visit, { purpose: '架空の目的の1行目\n架空の目的の2行目', requestedGuidance: '架空の指導', cautions: '' })
  await openExam(doctor.page, visit)
  const pane = orders(doctor.page).getByRole('tabpanel')
  for (const size of sizes) {
    const at = `${size.width}×${size.height}：`
    await doctor.page.setViewportSize(size)
    const purpose = pane.getByLabel(/依頼の目的/)
    await expect(purpose).toHaveValue('架空の目的の1行目\n架空の目的の2行目')
    await layoutSettled(purpose)
    // 欄の上の端から2行分の下までが画面の中にあり、覆われていない
    const { where, ...seen } = await purpose.evaluate((el) => {
      const r = el.getBoundingClientRect()
      const s = getComputedStyle(el)
      const line = s.lineHeight === 'normal' ? parseFloat(s.fontSize) * 1.2 : parseFloat(s.lineHeight)
      const bottom = r.top + parseFloat(s.borderTopWidth) + parseFloat(s.paddingTop) + line * 2
      const on = (y: number) => document.elementFromPoint(r.left + 10, y) === el
      // 落ちたときに切り分けるための情報（合否には使わない）
      const hit = document.elementFromPoint(r.left + 10, bottom - 2)
      const buttons = [...el.closest('[role="tabpanel"]')!.querySelectorAll('button')].map((b) => `${b.textContent} 上${b.getBoundingClientRect().top.toFixed(1)}`)
      const where = `2行目の下端 ${bottom.toFixed(1)} にあるもの：${hit === null ? 'なし' : `${hit.tagName}.${hit.className}`}、欄 上${r.top.toFixed(1)} 下${r.bottom.toFixed(1)}、ボタン ${buttons.join('・')}`
      return { where, inside: r.top >= 0 && bottom <= Math.min(window.innerHeight, r.bottom + 1), top: on(r.top + 3), second: on(bottom - 2) }
    })
    expect(seen, `${at}目的の欄の2行（${where}）`).toEqual({ inside: true, top: true, second: true })
    for (const name of ['下書きを保存する', '下書きを破棄する', '内容を確かめて確定する']) {
      const b = pane.getByRole('button', { name })
      await expectWhole(b, `${at}［${name}］`)
      await expectOnTop(b, `${at}［${name}］`)
    }
  }
  await doctor.close()
})

test('V-27：3つの欄が1000文字ずつ・長い患者・引き受け済みでも、確定の窓と取消の窓の［やめる］と実行のボタンが画面の中にある', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const long = await prepareLongPatient(clerk.page)
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  await startExamination(doctor.page, long)
  const thousand = (c: string) => c.repeat(1000)
  const taken = await finalizeRequest(doctor.page, long, { purpose: thousand('目'), requestedGuidance: thousand('導'), cautions: thousand('注') })
  const dietitian = await staffPage(browser, 'dev-dietitian')
  await acceptRequest(dietitian.page, long, taken)
  await dietitian.close()
  await draftRequest(doctor.page, long, { purpose: thousand('新'), requestedGuidance: thousand('導'), cautions: thousand('注') })
  await openExam(doctor.page, long)
  const pane = orders(doctor.page).getByRole('tabpanel')
  const check = async (dialog: Locator, buttons: string[], at: string) => {
    for (const name of buttons) {
      const b = dialog.getByRole('button', { name, exact: true })
      await expectWhole(b, `${at}［${name}］`)
      await expectOnTop(b, `${at}［${name}］`)
    }
  }
  for (const size of sizes) {
    const at = `${size.width}×${size.height}：`
    await doctor.page.setViewportSize(size)
    await pane.getByRole('button', { name: '内容を確かめて確定する' }).click()
    const confirm = doctor.page.getByRole('dialog', { name: '栄養指導の依頼を確定する' })
    await expect(confirm).toContainText(long.number)
    await check(confirm, ['やめる', '確定する'], `${at}確定の窓の`)
    await confirm.getByRole('button', { name: 'やめる' }).click()

    await pane.getByRole('button', { name: '取消にする' }).click()
    const cancel = doctor.page.getByRole('dialog', { name: '栄養指導の依頼を取消にする' })
    await expect(cancel).toContainText('直接伝えてください')
    await check(cancel, ['やめる', '取消にする'], `${at}取消の窓の`)
    // 「取り違え」を選ぶと出し直しの文が増える。増えた後も画面の中にある
    await cancel.getByRole('radio', { name: /取り違え/ }).check()
    await check(cancel, ['やめる', '取消にする'], `${at}取り違えを選んだ取消の窓の`)
    await cancel.getByRole('button', { name: 'やめる' }).click()
  }
  await doctor.close()
})
