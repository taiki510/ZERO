// #546（画面QS：問診の項目の設定。リスクA。REQ-102 の2）の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は docs/specs/questionnaire-intake.md 17.19 の10。画面の試験（web/src/questionnaires/questionnaireItem*.acceptance.test.tsx。偽の API）では見つからない、
// 管理者の画面・書き写しの画面・本物のサーバーの組み合わせだけを確かめる：
//   - V-QS-11 の (a)（S1）：確かめた後に名前だけが変わった答え。画面Q の変更の表・確認済みにする窓・医師の［問診票を見る］
//   - V-QS-12 の (a)（S2）：書きかけの間に名前が変わり、［読み直す］→ 保存
//   - V-QS-5：書いている間に使わない項目になった入力
//   - V-QS-9：項目を足す応答が届かなかったとき、項目は1つ
// ほかの場合は画面の試験で見る。見え方の V-QS-1・2・13 と、V-QS-3・4 の面ごとは、画面ができてから足す。
// 項目は医療機関で1つの設定なので、試験ごとに違う名前で足し、終わりに「使わない」にする（ほかの通し試験の書き写しの欄に出さない）。架空の患者と項目だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e questionnaire-items
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { appUrl, loginByScreen, restrictToApp, type DevUserId } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 } })

type Json = Record<string, unknown>
async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, { method, headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' }, data: body === undefined ? undefined : JSON.stringify(body) })
  const text = await response.text()
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  return (text === '' ? {} : JSON.parse(text)) as Json
}
async function staffPage(browser: Browser, userId: DevUserId): Promise<Page> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const page = await context.newPage()
  await page.goto('/')
  await loginByScreen(page, userId, { exact: true })
  return page
}
/** 流している途中で日付をまたぐと、本日の受付が一覧から消える。日付の変わる前は、変わるまで待つ（caseClock.ts）。 */
async function sameDay(page: Page): Promise<void> {
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(240_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
}
const suffix = () => String(Math.floor(Math.random() * 1_000_000)).padStart(6, '0')
const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const card = (page: Page, name: string) => page.getByRole('region', { name })
const editor = (page: Page, item: string) => page.getByRole('group', { name: `「${item}」を変える` })

// ---- 管理者の画面 ----

async function openSettings(page: Page): Promise<void> {
  await nav(page).getByRole('button', { name: '問診の項目の設定' }).click({ timeout: 10_000 })
  await expect(page.getByRole('heading', { level: 1, name: '問診の項目の設定' })).toBeVisible()
}
async function fillNew(page: Page, name: string): Promise<void> {
  const area = card(page, '項目を足す')
  await area.getByRole('textbox', { name: '名前' }).fill(name)
  await area.getByRole('combobox', { name: '答えの形' }).selectOption({ label: 'あり・なし・分からない' })
}
async function addItem(page: Page, name: string): Promise<void> {
  await fillNew(page, name)
  await card(page, '項目を足す').getByRole('button', { name: '項目を足す' }).click()
  await expect(page.getByText(`「${name}」を足しました（`)).toBeVisible()
}
const startEditing = (page: Page, name: string) => card(page, '医療機関の項目').getByRole('row').filter({ hasText: name }).first().getByRole('button', { name: '変える' }).click()
async function renameItem(page: Page, from: string, to: string): Promise<void> {
  await startEditing(page, from)
  const area = editor(page, from)
  await area.getByRole('textbox', { name: '名前' }).fill(to)
  await expect(area.getByRole('button', { name: '保存する' })).toBeDisabled()
  await area.getByRole('checkbox', { name: '聞くことは同じで、言い方だけを直す' }).check()
  await area.getByRole('button', { name: '保存する' }).click()
  await expect(page.getByText(`「${to}」を保存しました（`)).toBeVisible()
}
async function stopUsing(page: Page, name: string): Promise<void> {
  await startEditing(page, name)
  const area = editor(page, name)
  await area.getByRole('combobox', { name: '状態' }).selectOption({ label: '使わない' })
  await area.getByRole('button', { name: '保存する' }).click()
  await expect(page.getByText(`「${name}」を保存しました（`)).toBeVisible()
}
type Item = { itemId: string; name: string; displayOrder: number; active: boolean; revision: number }
const itemsWith = async (page: Page, mark: string) => ((await apiOk(page, 'GET', '/api/questionnaire-items?includeInactive=true')).items as Item[]).filter((i) => i.name.includes(mark))
/** 片付け：この試験の項目を使わないにする（画面を通さない）。 */
async function retire(admin: Page, mark: string): Promise<void> {
  for (const i of (await itemsWith(admin, mark)).filter((x) => x.active))
    await apiOk(admin, 'PUT', `/api/admin/questionnaire-items/${i.itemId}`, { name: i.name, displayOrder: i.displayOrder, active: false, expectedRevision: i.revision })
}

// ---- 患者と書き写しの画面 ----

type Visit = { number: string; patientId: string; encounterId: string }
async function prepareVisit(clerk: Page): Promise<Visit> {
  const options = (await apiOk(clerk, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモ'
  const kana = Array.from({ length: 6 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')
  const patient = await apiOk(clerk, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: `架空 ${kana}`, nameKana: `カクウ ${kana}`, birthDate: '1966-05-09', sex: 'female', postalCode: null, address: null, phone: null })
  const encounter = await apiOk(clerk, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: patient.patientId, departmentId: options.departments.find((d) => d.name === '糖尿病内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'return', identityLinkAcknowledged: false,
  })
  return { number: String(patient.patientNumber).padStart(7, '0'), patientId: String(patient.patientId), encounterId: String(encounter.encounterId) }
}
async function openQuestionnaire(page: Page, v: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await page.getByRole('row').filter({ hasText: v.number }).click()
  await page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '問診を開く' }).click()
  await expect(page.getByRole('heading', { name: new RegExp(`^問診\\s*対象：患者ID ${v.number}`) })).toBeVisible()
}
const group = (page: Page, name: string) => page.getByRole('group', { name, exact: true })
const choose = (page: Page, item: string, label: string) => group(page, item).getByRole('radio', { name: label, exact: true }).check()
const save = (page: Page) => page.getByRole('button', { name: '書き写しを保存する' })
const saved = (page: Page) => expect(page.getByText(/書き写しを保存しました（\d\d:\d\d）。/)).toBeVisible()
/** 行の中の文字を、空白を除いて読む。 */
const rowText = async (area: Locator, item: string) => (await area.getByRole('row').filter({ hasText: item }).first().innerText()).replace(/\s+/g, '')

test('V-QS-11 の (a)（S1。(b)〜(d) は画面の試験）：看護師が「たばこ：なし」を確認済みにした後、管理者が名前を「お酒」に変え、別の職員が主訴だけを直して保存すると、変更の表・確認済みにする窓・医師の［問診票を見る］に「名前が変わった」と前の名前つきで出て、変わっていない項目に数えられない', async ({ browser, page }) => {
  await sameDay(page)
  const mark = suffix()
  const [before, after] = [`架空たばこ${mark}`, `架空お酒${mark}`]
  const [admin, clerk, nurse, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-nurse'), await staffPage(browser, 'dev-doctor')]
  try {
    await apiOk(admin, 'POST', '/api/admin/questionnaire-items/standard')
    await openSettings(admin)
    await addItem(admin, before)
    const v = await prepareVisit(clerk)
    await openQuestionnaire(clerk, v)
    await clerk.getByRole('button', { name: '書き写しだけで始める' }).click()
    await choose(clerk, before, 'なし')
    await clerk.getByRole('textbox', { name: '主訴' }).fill('頭が痛い（架空）')
    await save(clerk).click()
    await saved(clerk)

    await openQuestionnaire(nurse, v)
    const confirm = nurse.getByRole('button', { name: '確認済みにする', exact: true })
    await confirm.click()
    let dialog = nurse.getByRole('dialog', { name: '問診を確認済みにする' })
    await dialog.getByRole('button', { name: '確認済みにする', exact: true }).click()
    await expect(nurse.getByText(/問診を確認済みにしました（/)).toBeVisible()

    await renameItem(admin, before, after)

    // 別の職員は主訴だけを直す。触っていない答えの名前が変わったことは、保存した後に知らされる
    await openQuestionnaire(doctor, v)
    await expect(group(doctor, after)).toContainText(`書き写したときの名前：${before}`)
    await doctor.getByRole('textbox', { name: '主訴' }).fill('頭が痛い。昨日から（架空）')
    await doctor.getByRole('textbox', { name: /^直す理由/ }).fill('主訴の書き足し（架空）')
    await save(doctor).click()
    await saved(doctor)
    await expect(doctor.getByText(`「${before}」の答えは、「${after}」という名前で保存されています。紙と見比べてください。`)).toBeVisible()

    await openQuestionnaire(nurse, v)
    const expectTable = async (area: Locator, where: string) => {
      await expect(area.getByRole('row').filter({ hasText: after }), where).toBeVisible()
      expect(await rowText(area, after), where).toBe(`${after}${before}：なし${after}：なし名前が変わった`)
      expect(await rowText(area, '主訴'), where).toBe('主訴頭が痛い（架空）頭が痛い。昨日から（架空）変わった')
      // アレルギー・服用中の薬・症状が始まった時期・画像
      await expect(area, where).toContainText(/ほか\s*4項目は変わっていません。/)
    }
    await expectTable(nurse.getByRole('region', { name: '確認済みのあとの変更' }), '画面Q')
    await confirm.click()
    dialog = nurse.getByRole('dialog', { name: '問診を確認済みにする' })
    await expect(dialog.getByRole('row').filter({ hasText: after })).toContainText(new RegExp(`名前が変わった\\s*前：${before}：なし`))
    await dialog.getByRole('button', { name: 'やめる' }).click()

    await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId: v.patientId })
    await nav(doctor).getByRole('button', { name: '受付一覧' }).click()
    const row = doctor.getByRole('row').filter({ hasText: v.number })
    await row.click()
    await row.press('Enter')
    await doctor.getByRole('region', { name: '問診（患者の申告）' }).getByRole('button', { name: '問診票を見る' }).click()
    await expectTable(doctor.getByRole('dialog', { name: '問診票を見る' }).getByRole('region', { name: '確認済みのあとの変更' }), '［問診票を見る］')
  } finally {
    await retire(admin, mark)
    for (const p of [admin, clerk, nurse, doctor]) await p.context().close()
  }
})

test('V-QS-12 の (a)（S2。(b)〜(f) は画面の試験）・V-QS-5（保存の道だけ）：書きかけの間に項目の名前が変わると、［読み直す］の後も保存の後も入力したときの名前で知らせる。別の書きかけが使わない項目になると、送らずに残し、捨てるとほかの入力を保存できる', async ({ browser, page }) => {
  await sameDay(page)
  const mark = suffix()
  const [before, after, dropped] = [`架空たばこ${mark}`, `架空お酒${mark}`, `架空サプリ${mark}`]
  const [admin, clerk] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk')]
  try {
    await apiOk(admin, 'POST', '/api/admin/questionnaire-items/standard')
    await openSettings(admin)
    await addItem(admin, before)
    await addItem(admin, dropped)
    const v = await prepareVisit(clerk)
    await openQuestionnaire(clerk, v)
    await clerk.getByRole('button', { name: '書き写しだけで始める' }).click()
    await choose(clerk, before, 'なし')

    await renameItem(admin, before, after)
    await clerk.getByRole('button', { name: '読み直す' }).first().click()
    await expect(group(clerk, after).getByRole('radio', { name: 'なし', exact: true })).toBeChecked()
    await expect(group(clerk, after)).toContainText(`入力したときの名前：${before}`)
    await expect(clerk.getByText(`「${before}」は「${after}」に名前が変わりました。紙と見比べてください。`)).toBeVisible()

    await choose(clerk, dropped, 'あり')
    await group(clerk, dropped).getByRole('textbox').fill('週に3回くらい（架空）')
    await stopUsing(admin, dropped)
    await save(clerk).click()
    await expect(clerk.getByText(new RegExp(`「${dropped}」は使わない項目になったので、書き写せません。`))).toBeVisible()
    await expect(clerk.getByText('週に3回くらい（架空）')).toBeVisible()
    await expect(save(clerk)).toBeDisabled()
    const path = `/api/encounters/${v.encounterId}/questionnaire?patientId=${v.patientId}`
    expect(((await apiOk(clerk, 'GET', path)).questionnaire as Json).entry, '断られた保存は何も残さない').toBeNull()
    await clerk.getByRole('button', { name: 'この入力を捨てる' }).click()
    await save(clerk).click()
    await saved(clerk)
    await expect(clerk.getByText(`「${before}」の答えは、「${after}」という名前で保存されています。紙と見比べてください。`)).toBeVisible()
    const entry = ((await apiOk(clerk, 'GET', path)).questionnaire as Json).entry as Json
    expect((entry.answers as Json[]).map((a) => [a.itemName, a.presence])).toEqual([[after, 'no']])
  } finally {
    await retire(admin, mark)
    for (const p of [admin, clerk]) await p.context().close()
  }
})

test('V-QS-9（足す送り直しだけ。直しと 409 は画面の試験）：項目を足す要求の応答が届かなくても、「足しました」と出て項目は1つだけ。要求が届いていなければ、もう一度押して1つだけ足せる', async ({ browser }) => {
  const mark = suffix()
  const [arrived, lost] = [`架空の体質${mark}`, `架空の習慣${mark}`]
  const admin = await staffPage(browser, 'dev-admin')
  try {
    await apiOk(admin, 'POST', '/api/admin/questionnaire-items/standard')
    await openSettings(admin)
    const add = card(admin, '項目を足す').getByRole('button', { name: '項目を足す' })

    await fillNew(admin, arrived)
    await admin.route('**/api/admin/questionnaire-items', async (route) => {
      await route.fetch() // サーバーは処理する
      await route.abort()
    }, { times: 1 })
    await add.click()
    await expect(admin.getByText(`「${arrived}」を足しました`)).toBeVisible()

    await fillNew(admin, lost)
    await admin.route('**/api/admin/questionnaire-items', (route) => route.abort(), { times: 1 })
    await add.click()
    await expect(admin.getByText(/まだ足されていません。入力は残っています。/)).toBeVisible()
    await add.click()
    await expect(admin.getByText(`「${lost}」を足しました`)).toBeVisible()
    expect((await itemsWith(admin, mark)).map((i) => i.name).sort()).toEqual([arrived, lost].sort())
  } finally {
    await retire(admin, mark)
    await admin.context().close()
  }
})
