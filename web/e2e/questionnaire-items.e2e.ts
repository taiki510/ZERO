// #546（画面QS：問診の項目の設定。リスクA。REQ-102 の2）の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は docs/specs/questionnaire-intake.md 17.19 の10。画面の試験（web/src/questionnaires/questionnaireItem*.acceptance.test.tsx。偽の API）では見つからない、
// 管理者の画面・書き写しの画面・本物のサーバーの組み合わせだけを確かめる：
//   - V-QS-11 の (a)（S1）：確かめた後に名前だけが変わった答え。画面Q の変更の表・確認済みにする窓・医師の［問診票を見る］
//   - V-QS-12 の (a)（S2）：書きかけの間に名前が変わり、［読み直す］→ 保存
//   - V-QS-5：書いている間に使わない項目になった入力
//   - V-QS-9：項目を足す応答が届かなかったとき、項目は1つ
// ほかの場合は画面の試験で見る。画面ができてから、見え方の V-QS-1・2・13、V-QS-3・4 の面ごと、V-QS-9 の直しと 409 を足した（実装のPR）。
// 見え方の V-QS-1・2 は、行の数と名前の長さをそろえるため、項目の一覧の応答だけを決まった中身にする（ほかの試験が残した項目で行の数が変わる）。
// 項目は医療機関で1つの設定なので、試験ごとに違う名前で足し、終わりに「使わない」にする（ほかの通し試験の書き写しの欄に出さない）。架空の患者と項目だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e questionnaire-items
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { appUrl, loginByScreen, restrictToApp, type DevUserId } from './support/devApp.ts'
import { expectSeen } from './support/visible.ts'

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

// ---- 画面ができてから足した試験（実装のPR） ----

const long40 = (head: string) => head.padEnd(40, 'あ')
const answersArea = (page: Page) => page.getByRole('region', { name: '患者の申告（書き写し）' })
async function writeFirst(clerk: Page, v: Visit, item: string, label: string): Promise<void> {
  await openQuestionnaire(clerk, v)
  await clerk.getByRole('button', { name: '書き写しだけで始める' }).click()
  await choose(clerk, item, label)
  await save(clerk).click()
  await saved(clerk)
}
async function openQuestionnaireDialog(doctor: Page, v: Visit): Promise<Locator> {
  await nav(doctor).getByRole('button', { name: '受付一覧' }).click()
  const row = doctor.getByRole('row').filter({ hasText: v.number })
  await row.click()
  await row.press('Enter')
  await doctor.getByRole('region', { name: '問診（患者の申告）' }).getByRole('button', { name: '問診票を見る' }).click()
  const dialog = doctor.getByRole('dialog', { name: '問診票を見る' })
  await expect(dialog).toBeVisible()
  return dialog
}

type ListedItem = { itemId: string; code: string; kind: string; standardKind: string | null; name: string; displayOrder: number; active: boolean; revision: number }
const listed = (code: string, name: string, kind: string, displayOrder: number, over: Partial<ListedItem> = {}): ListedItem => ({ itemId: `00000000-0000-7000-8000-00000000000${displayOrder % 10}`, code, name, kind, standardKind: null, displayOrder, active: true, revision: 1, ...over })
const standardList = [
  listed('chief_complaint', '主訴', 'text', 1, { standardKind: 'chief_complaint' }), listed('onset', '症状が始まった時期', 'text', 2, { standardKind: 'onset' }),
  listed('current_medications', '服用中の薬', 'presence', 3, { standardKind: 'current_medications' }), listed('allergies', 'アレルギー', 'presence', 4, { standardKind: 'allergies' }),
]
const facilityList = [listed('item_a', 'たばこを吸うか', 'presence', 15), listed('item_b', long40('家族の病気'), 'text', 26), listed('item_c', 'お酒を飲むか', 'presence', 37, { active: false }), listed('item_d', long40('仕事の内容'), 'text', 48)]
const serveList = (page: Page, items: ListedItem[] = [...standardList, ...facilityList]) => page.route('**/api/questionnaire-items?*', (route) => route.fulfill({ json: { items } }))
const kindName = (kind: string) => (kind === 'text' ? '文' : 'あり・なし・分からない')

for (const height of [768, 660])
  test(`V-QS-1（1366×${height}。40文字の折り返しの見え方は画面の確認）：開いた直後に、標準の4行と医療機関の項目の最初の3行の、名前・答えの形・状態・操作がスクロールせずに見える`, async ({ browser }) => {
    const admin = await staffPage(browser, 'dev-admin')
    await admin.setViewportSize({ width: 1366, height })
    await serveList(admin)
    await openSettings(admin)
    const items: [string, Locator][] = []
    for (const i of [...standardList, ...facilityList.slice(0, 3)]) {
      const row = card(admin, i.standardKind === null ? '医療機関の項目' : '標準の項目').getByRole('row').filter({ has: admin.getByRole('rowheader', { name: i.name, exact: true }) })
      const always = i.standardKind === 'allergies' || i.standardKind === 'current_medications'
      items.push(
        [`${i.name}の名前`, row.getByRole('rowheader')], [`${i.name}の答えの形`, row.getByRole('cell', { name: kindName(i.kind), exact: true })],
        [`${i.name}の状態`, row.getByText(i.active ? '使う' : '使わない', { exact: true })], [`${i.name}の操作`, always ? row.getByText('いつも使います', { exact: true }) : row.getByRole('button', { name: '変える' })],
      )
    }
    await expectSeen(items)
    await admin.context().close()
  })

test('V-QS-7（1366×768。見え方。文と操作は画面の試験）：標準の項目が使わない・別の名前のとき、状態の文と、次に進む操作の全部が見える（操作が右の端で切れない）', async ({ browser }) => {
  const admin = await staffPage(browser, 'dev-admin')
  const [chief, onset, medications, allergies] = standardList as [ListedItem, ListedItem, ListedItem, ListedItem]
  await serveList(admin, [{ ...chief, active: false }, { ...onset, name: 'いつから' }, medications, { ...allergies, name: '花粉症', active: false }, ...facilityList])
  await openSettings(admin)
  const row = (name: string) => card(admin, '標準の項目').getByRole('row').filter({ has: admin.getByRole('rowheader', { name: new RegExp(`^${name}`) }) })
  await expectSeen([
    ['アレルギーの操作', row('アレルギー').getByRole('button', { name: '標準の名前に戻す' })], ['アレルギーの状態の文', row('アレルギー').getByText('書き写せません。診察画面と処方の画面は「未入力」と出ます。')],
    ['アレルギーの次の操作', row('アレルギー').getByText('標準の名前に戻すと、使うに戻せます。')], ['主訴の操作', row('主訴').getByRole('button', { name: '使うに戻す' })],
    ['主訴の状態の文', row('主訴').getByText(/^これから書き写す問診に、欄が出ません。/)], ['症状が始まった時期の操作', row('症状が始まった時期').getByRole('button', { name: '標準の名前に戻す' })],
    ['症状が始まった時期の今の名前', row('症状が始まった時期').getByText('書き写しの画面での名前：いつから')],
  ])
  await admin.context().close()
})

test('V-QS-2（1366×660。見え方。押せない・外れるは画面の試験）：最後の行の名前を40文字から40文字へ変えると、何が起きるかの3文・チェック・［保存する］が、送らなくても全部見える', async ({ browser }) => {
  const admin = await staffPage(browser, 'dev-admin')
  await admin.setViewportSize({ width: 1366, height: 660 })
  await serveList(admin)
  await openSettings(admin)
  const [from, to] = [facilityList[3]!.name, long40('今の仕事')]
  await startEditing(admin, from)
  const area = editor(admin, from)
  await expect(area.getByRole('textbox', { name: '名前' })).toBeFocused()
  await area.getByRole('textbox', { name: '名前' }).fill(to)
  await expectSeen([
    ['名前の欄', area.getByRole('textbox', { name: '名前' })], ['前と後の名前', area.getByText(`名前を「${from}」から「${to}」に変えます。`)],
    ['今までの答え', area.getByText('今までに書き写した答えも、書き写しの欄では新しい名前で出ます。その問診を次に保存すると、新しい名前で残ります。')],
    ['違うことを聞くとき', area.getByText('違うことを聞くときは、名前を変えずに、この項目を「使わない」にして、新しい項目を足してください。')],
    ['チェック', area.getByText('聞くことは同じで、言い方だけを直す')], ['［保存する］', area.getByRole('button', { name: '保存する' })], ['押せない理由', area.getByText('上の欄にチェックを入れると［保存する］を押せます。')],
  ])
  await expect(area.getByRole('button', { name: '保存する' })).toBeDisabled()
  await admin.context().close()
})

for (const height of [768, 660])
  test(`V-QS-14（1366×${height}。見え方。HZ-628。止めないことは画面の試験）：項目を足す欄に「食べ物のアレルギー」と打つと、欄の下の文・札の文・［項目を足す］が、送らなくても全部見える`, async ({ browser }) => {
    const admin = await staffPage(browser, 'dev-admin')
    await admin.setViewportSize({ width: 1366, height })
    // 見本 qs-list と同じ数（標準4つと医療機関の項目4つ）。短い名前では、直す前は 1366×768 で2つの文が画面の外に出た
    await serveList(admin, [...standardList, ...facilityList.map((i, n) => ({ ...i, name: ['たばこを吸うか', '家族の病気', 'お酒を飲むか', '仕事の内容'][n]! }))])
    await openSettings(admin)
    const area = card(admin, '項目を足す')
    await area.getByRole('textbox', { name: '名前' }).click()
    await admin.keyboard.type('食べ物のアレルギー')
    await expect(area.getByRole('textbox', { name: '名前' })).toHaveValue('食べ物のアレルギー')
    await expectSeen([
      ['名前の欄', area.getByRole('textbox', { name: '名前' })], ['欄の下の文', area.locator('span').filter({ hasText: /^アレルギーと服用中の薬は、標準の項目に書き写します。$/ })],
      ['札の文', area.getByText(/^アレルギーと服用中の薬は、標準の項目に書き写します。足した項目の答えは、処方の画面に出ません。医師は、診察画面の［問診票を見る］で読めます。$/)],
      ['［項目を足す］', area.getByRole('button', { name: '項目を足す' })],
    ])
    await admin.context().close()
  })

test('V-QS-3：確認済みの「たばこ：あり」の名前を変えると、画面Q の欄に「書き写したときの名前」、［問診票を見る］は前の名前。別の欄を直して保存すると両方が新しい名前になり、履歴の前の版は前の名前のまま', async ({ browser, page }) => {
  await sameDay(page)
  const mark = suffix()
  const [before, after] = [`架空たばこ${mark}`, `架空お酒${mark}`]
  const [admin, clerk, nurse, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-nurse'), await staffPage(browser, 'dev-doctor')]
  try {
    await apiOk(admin, 'POST', '/api/admin/questionnaire-items/standard')
    await openSettings(admin)
    await addItem(admin, before)
    const v = await prepareVisit(clerk)
    await writeFirst(clerk, v, before, 'あり')
    await openQuestionnaire(nurse, v)
    await nurse.getByRole('button', { name: '確認済みにする', exact: true }).click()
    await nurse.getByRole('dialog', { name: '問診を確認済みにする' }).getByRole('button', { name: '確認済みにする', exact: true }).click()
    await expect(nurse.getByText(/問診を確認済みにしました（/)).toBeVisible()
    await renameItem(admin, before, after)

    await openQuestionnaire(clerk, v)
    await expect(group(clerk, after)).toContainText(`書き写したときの名前：${before}`)
    await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId: v.patientId })
    let dialog = await openQuestionnaireDialog(doctor, v)
    await expect(dialog.getByText(before, { exact: false }).first()).toBeVisible()
    await expect(dialog.getByText(after, { exact: false })).toHaveCount(0)
    await dialog.getByRole('button', { name: '閉じる' }).click()

    await clerk.getByRole('textbox', { name: '主訴' }).fill('頭が痛い（架空）')
    await clerk.getByRole('textbox', { name: /^直す理由/ }).fill('主訴の書き足し（架空）')
    await save(clerk).click()
    await saved(clerk)
    await expect(group(clerk, after)).not.toContainText('書き写したときの名前')
    dialog = await openQuestionnaireDialog(doctor, v)
    await expect(dialog.getByRole('definition').filter({ hasText: 'あり' })).toHaveCount(1)
    await expect(dialog.getByRole('term').filter({ hasText: after })).toBeVisible()
    await expect(dialog.getByRole('term').filter({ hasText: before })).toHaveCount(0)
    await clerk.getByRole('button', { name: '問診の履歴を開く' }).click()
    await expect(clerk.getByRole('region', { name: '第1版' })).toContainText(before)
    await expect(clerk.getByRole('region', { name: '第1版' })).not.toContainText(after)
    await expect(clerk.getByRole('region', { name: '第2版' })).toContainText(after)
  } finally {
    await retire(admin, mark)
    for (const p of [admin, clerk, nurse, doctor]) await p.context().close()
  }
})

test('V-QS-4：使わないにした項目の答えが画面Q と［問診票を見る］に残り、画面Q に注記が出る。別の患者の新しい問診には欄が出ず、「使う」に戻すと出る', async ({ browser, page }) => {
  await sameDay(page)
  const mark = suffix()
  const item = `架空お酒${mark}`
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  try {
    await apiOk(admin, 'POST', '/api/admin/questionnaire-items/standard')
    await openSettings(admin)
    await addItem(admin, item)
    const [v, other] = [await prepareVisit(clerk), await prepareVisit(clerk)]
    await writeFirst(clerk, v, item, 'なし')
    await stopUsing(admin, item)

    await openQuestionnaire(clerk, v)
    await expect(group(clerk, item).getByRole('radio', { name: 'なし', exact: true })).toBeChecked()
    await expect(group(clerk, item)).toContainText('今は使わない項目です。未入力に戻して保存すると、入れ直せません。')
    await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId: v.patientId })
    const dialog = await openQuestionnaireDialog(doctor, v)
    await expect(dialog.getByRole('term').filter({ hasText: item })).toBeVisible()
    await expect(dialog.getByRole('term').filter({ hasText: item }).locator('xpath=following-sibling::dd[1]')).toHaveText(/^\s*なし/)

    await openQuestionnaire(clerk, other)
    await clerk.getByRole('button', { name: '書き写しだけで始める' }).click()
    await expect(group(clerk, 'アレルギー')).toBeVisible()
    await expect(group(clerk, item)).toHaveCount(0)

    await startEditing(admin, item)
    await editor(admin, item).getByRole('combobox', { name: '状態' }).selectOption({ label: '使う' })
    await editor(admin, item).getByRole('button', { name: '保存する' }).click()
    await expect(card(admin, '医療機関の項目').getByRole('row').filter({ hasText: item }).getByText('使う', { exact: true })).toBeVisible()
    await openQuestionnaire(clerk, v)
    await openQuestionnaire(clerk, other)
    await expect(group(clerk, item)).toBeVisible()
  } finally {
    await retire(admin, mark)
    for (const p of [admin, clerk, doctor]) await p.context().close()
  }
})

test('V-QS-9（直し。本物のサーバー）：保存の応答が届かなくても、読み直した内容で伝える。別の管理者が先に変えていれば 409 で止まり、入力を残して、次の保存で通る', async ({ browser }) => {
  const mark = suffix()
  const [before, after, others] = [`架空の体質${mark}`, `架空の習慣${mark}`, `架空の食事${mark}`]
  const admin = await staffPage(browser, 'dev-admin')
  try {
    await apiOk(admin, 'POST', '/api/admin/questionnaire-items/standard')
    await openSettings(admin)
    await addItem(admin, before)
    await startEditing(admin, before)
    await editor(admin, before).getByRole('textbox', { name: '並び順' }).fill('9001')
    await admin.route('**/api/admin/questionnaire-items/*', async (route) => {
      await route.fetch() // サーバーは処理する
      await route.abort()
    }, { times: 1 })
    await editor(admin, before).getByRole('button', { name: '保存する' }).click()
    await expect(admin.getByText(`「${before}」は、入力した内容になっています。`)).toBeVisible()

    await admin.setViewportSize({ width: 1366, height: 660 }) // 知らせの分だけ面が低くなる、低い画面で見る（PR #1238 の画面 R1）
    await startEditing(admin, before)
    const area = editor(admin, before)
    await area.getByRole('textbox', { name: '名前' }).fill(after)
    await area.getByRole('checkbox').check()
    const now = (await itemsWith(admin, mark))[0]!
    await apiOk(admin, 'PUT', `/api/admin/questionnaire-items/${now.itemId}`, { name: others, displayOrder: now.displayOrder, active: true, expectedRevision: now.revision })
    await area.getByRole('button', { name: '保存する' }).click()
    await expect(admin.getByText('この項目は、開いた後に変更されていました。まだ保存していません。')).toBeVisible()
    const next = editor(admin, others)
    await expect(next).toContainText(`今保存されている内容：${others}`)
    await expect(next.getByRole('textbox', { name: '名前' })).toHaveValue(after)
    // 知らせが出て下がった分だけ送り、断られた理由と［保存する］の両方が見える
    await expectSeen([['変更されていた注意', admin.getByText(/^この項目は、開いた後に変更されていました。/)], ['［保存する］', next.getByRole('button', { name: '保存する' })]])
    await next.getByRole('checkbox').check()
    await next.getByRole('button', { name: '保存する' }).click()
    await expect(admin.getByText(`「${after}」を保存しました（`)).toBeVisible()
    expect((await itemsWith(admin, mark)).map((i) => [i.name, i.displayOrder])).toEqual([[after, 9001]])
  } finally {
    await retire(admin, mark)
    await admin.context().close()
  }
})

test('V-QS-13（1366×660）：書きかけの項目の名前が40文字から40文字へ変わり、別の書きかけが使わない項目になって保存が断られたとき、面を下まで送ったままでも、注意の全文と［書き写しを保存する］が見える', async ({ browser, page }) => {
  await sameDay(page)
  const mark = suffix()
  const [before, after, dropped] = [long40(`架空たばこ${mark}`), long40(`架空お酒${mark}`), long40(`架空サプリ${mark}`)]
  const [admin, clerk] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk')]
  try {
    await clerk.setViewportSize({ width: 1366, height: 660 })
    await apiOk(admin, 'POST', '/api/admin/questionnaire-items/standard')
    await openSettings(admin)
    await addItem(admin, before)
    await addItem(admin, dropped)
    const v = await prepareVisit(clerk)
    await openQuestionnaire(clerk, v)
    await clerk.getByRole('button', { name: '書き写しだけで始める' }).click()
    await choose(clerk, before, 'なし')
    await choose(clerk, dropped, 'あり')
    await renameItem(admin, before, after)
    await stopUsing(admin, dropped)
    await answersArea(clerk).evaluate((el) => {
      for (const n of [el, ...el.querySelectorAll('*')]) n.scrollTop = n.scrollHeight
    })
    await save(clerk).click()
    const renamed = clerk.getByText(`「${before}」は「${after}」に名前が変わりました。紙と見比べてください。`)
    await expect(renamed).toBeVisible()
    await expectSeen([['名前が変わった注意', renamed], ['使わない項目の注意', clerk.getByText(new RegExp(`「${dropped}」は使わない項目になったので、書き写せません。`))], ['［書き写しを保存する］', save(clerk)]])
  } finally {
    await retire(admin, mark)
    for (const p of [admin, clerk]) await p.context().close()
  }
})
