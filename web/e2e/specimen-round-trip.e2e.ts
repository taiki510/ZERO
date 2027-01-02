// #1629（採取の記録・依頼番号の紙・番号で探す口。リスクA。REQ-411・CASE-04）の実装前の受入テスト（通し試験）。実装より先に、実装者とは別に qa が書いた。
// 設計：docs/specs/specimen-collection.md 11.2（一往復）・10.4（紙）・10.5・10.6・10.8（SC-V3・V5・V6・V7・V8・V13・V15 のうち、名前に書いた範囲）。
// いちばん守りたいこと：検査会社に渡る番号を、刷った紙に出た文字だけから読む。API と DB から番号を取らない（画面と紙だけで一往復できることを確かめるため）。
// 窓の大きさの総当たり（SC-V2）・最も長い氏名と検査50項目の紙（SC-V8 の (2)(3)）・医療機関が未登録の紙（同 (4)）は、ここでは確かめない（PR の本文に書いた）。
// 印刷の画面は開かず、window.print を差し替える。架空の患者・架空の検査会社・架空の検査だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e specimen-round-trip
import type { Locator, Page } from '@playwright/test'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { loginByScreen } from './support/devApp.ts'
import { afterPrint, apiOk, logout, nav, prepareVisit, printArea, printed, recordPrints, uniqueKana, type Json, type Visit } from './support/prescriptionSlips.ts'
import { expect, test } from './support/test.ts'
import { expectSeen, unseen } from './support/visible.ts'

test.use({ viewport: { width: 1366, height: 660 } })

const main = (page: Page) => page.getByRole('main')
const stage = (page: Page) => page.getByRole('region', { name: /^本日の検査/ })
const window_ = (page: Page, name: string) => page.getByRole('dialog', { name })
const daysAgo = (n: number) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(Date.now() - n * 24 * 3600_000))
const focusKept = (page: Page) => expect.poll(() => page.evaluate(() => document.activeElement !== null && document.activeElement !== document.body), { message: 'フォーカスがページの外（body）に落ちた' }).toBe(true)
const pick = (from: string, n: number) => Array.from({ length: n }, () => from[Math.floor(Math.random() * from.length)]).join('')

/** 日付をまたぐ時間帯をよける。どのログインよりも前に呼ぶ（採取も紙も今日の受付だけで、待ちが無操作の期限より長いため）。 */
async function sameDay(page: Page, budget: number): Promise<void> {
  const date = (await page.request.get('/')).headers()['date']
  expect(date, 'サーバーの応答に Date の見出しがない').toBeDefined()
  const wait = waitBeforeDayChange(new Date(String(date)))
  test.setTimeout(budget + wait)
  if (wait > 0) await page.waitForTimeout(wait)
}

/** 医事職員で、同じ読みの P4 と P4' の受付を作る（生年月日は1日違い）。 */
async function prepareTwo(page: Page): Promise<{ p4: Visit; p4dash: Visit; kana: string }> {
  const kana = uniqueKana()
  const p4 = await prepareVisit(page, kana, '1966-03-04', '試験 採取')
  const p4dash = await prepareVisit(page, kana, '1966-03-05', '試験 採取', [p4.patientId])
  return { p4, p4dash, kana }
}

type LabTest = { name: string; code: string; specimen: string }
/** 医師の画面で、当日・外注の血液と尿の検査を確定する（CASE-04 の場面5）。 */
async function orderByScreen(page: Page, visit: Visit): Promise<LabTest[]> {
  const all = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as LabTest[]
  const tests = [all.find((t) => t.specimen === 'blood'), all.find((t) => t.specimen === 'urine')].filter((t): t is LabTest => t !== undefined)
  expect(tests, '架空の検査マスタに血液と尿の検査がない').toHaveLength(2)
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${visit.number}`) })).toBeVisible()
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
  await page.getByRole('tab', { name: /^検査(（|$)/ }).click()
  const panel = page.getByRole('tabpanel')
  await panel.getByRole('button', { name: '新しい検査の指示を書く' }).click()
  for (const t of tests) {
    await panel.getByRole('combobox', { name: '検査を足す' }).fill(t.code)
    await page.getByRole('option', { name: new RegExp(t.code) }).first().click()
    await expect(panel.getByRole('cell', { name: t.name, exact: true }).last()).toBeVisible()
  }
  await panel.getByRole('radio', { name: '当日' }).last().check()
  await panel.getByRole('radio', { name: '外注' }).last().check()
  await panel.getByRole('button', { name: '内容を確かめて確定する' }).last().click()
  const dialog = window_(page, '検査の指示を確定する')
  await expect(dialog).toContainText(`患者ID ${visit.number}`)
  await dialog.getByRole('button', { name: '確定する', exact: true }).click()
  await expect(page.getByText(/検査の指示を確定しました/).first()).toBeVisible()
  return tests
}

/** 準備（流れの外。API。医師で）：当日の血液と尿の指示を確定する。 */
async function orderByApi(page: Page, visit: Visit): Promise<void> {
  const all = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as (LabTest & { releaseId: string })[]
  const tests = [all.find((t) => t.specimen === 'blood')!, all.find((t) => t.specimen === 'urine')!]
  const created = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: visit.patientId })
  const saved = await apiOk(page, 'PUT', `/api/lab-orders/${String(created.labOrderId)}/draft`, {
    patientId: visit.patientId, encounterId: visit.encounterId, expectedRevision: created.revision, timing: 'same_day', destination: 'outside',
    items: tests.map((t, i) => ({ itemNo: i + 1, testReleaseId: t.releaseId, testCode: t.code })),
  })
  await apiOk(page, 'POST', `/api/lab-orders/${String(created.labOrderId)}/finalize`, { requestId: crypto.randomUUID(), patientId: visit.patientId, encounterId: visit.encounterId, expectedRevision: saved.revision })
}

/** 看護師で、予診の画面（段「本日の検査」）を開く。 */
async function openPreinterview(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await page.getByRole('row').filter({ hasText: visit.number }).click()
  await page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '予診を開く' }).click()
  await expect(page.getByRole('heading', { name: /^本日の検査/ })).toContainText(`対象：患者ID ${visit.number}`)
  await expect(stage(page)).toContainText(/\d\d:\d\d 時点/)
}

/** 氏名の間の空白は、全角でも半角でもよい（紙での出し方は設計メモが決めていない）。 */
const half = (text: string) => text.replaceAll('　', ' ')
/** 紙に出た文字から読んだもの。結果のファイルは、これだけで作る。 */
type Paper = { text: string; orderNumber: string; patientNumber: string; name: string; kana: string; birthDate: string; sex: string; collectedOn: string }

/** 紙を刷り、刷る面に出た文字を読む。印刷の画面を閉じて、段に知らせが出るまで。 */
async function printPaper(page: Page, visit: Visit): Promise<Paper> {
  await stage(page).getByRole('button', { name: /検査の紙を印刷する$/ }).click()
  const dialog = window_(page, '検査の紙を印刷する')
  await expect(dialog).toContainText(visit.number)
  const before = (await printed(page)).length
  await dialog.getByRole('button', { name: '印刷する', exact: true }).click()
  await expect.poll(async () => (await printed(page)).length).toBe(before + 1)
  await page.emulateMedia({ media: 'print' })
  const text = half(await page.locator('#slip-print').innerText())
  await page.emulateMedia({ media: null })
  await afterPrint(page)
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(stage(page)).toContainText(/検査の紙を印刷の画面に送りました（\d\d:\d\d）。出なかったときは、もう一度印刷してください。/)
  await focusKept(page)
  await expect.poll(() => printArea(page)).toBe('')
  const read = (name: string, pattern: RegExp): string => {
    const found = pattern.exec(text)?.[1]?.trim()
    if (found === undefined || found === '') throw new Error(`紙の文字から「${name}」を読めない`)
    return found
  }
  return {
    text,
    orderNumber: read('指示の番号', /指示の番号\s*(K\d{7,10})/),
    patientNumber: read('患者ID', /患者ID\s*(\d{7})/),
    name: read('氏名', /氏名\s+([^\n\t]+)/),
    kana: read('カナ', /カナ\s+([^\n\t]+)/),
    birthDate: read('生年月日', /生年月日\s*(\d{4}\/\d\d\/\d\d)/).replaceAll('/', '-'),
    sex: read('性別', /性別\s*(男|女)/),
    collectedOn: read('採取日', /採取日\s*(\d{4}\/\d\d\/\d\d)/).replaceAll('/', '-'),
  }
}

const times = (text: string, part: string) => text.split(part).length - 1

/** 紙の文字だけから、検査会社の結果のファイルを作る。 */
function fileFrom(source: string, papers: Paper[], accession: (i: number) => string): { name: string; mimeType: string; buffer: Buffer } {
  const lines = [
    `H,ZLR,1,${source},B1,${new Date().toISOString().slice(0, 19)}+00:00`,
    ...papers.map((p, i) => ['R', accession(i), p.orderNumber, p.patientNumber, p.name, p.kana, p.birthDate, p.sex === '男' ? 'M' : 'F', p.collectedOn, daysAgo(0), 'HBA1C', 'HbA1c', 'N', '7.40', '%', '4.6', '6.2', '', 'H'].join(',')),
    `T,${papers.length}`,
    '',
  ]
  return { name: `${source}-1.csv`, mimeType: 'text/csv', buffer: Buffer.from(lines.join('\n'), 'utf8') }
}

const numberBox = (dialog: Locator) => dialog.getByLabel(/^ラベルの指示の番号/)
const says = async (root: Locator, text: string) => expect.poll(async () => ((await root.textContent()) ?? '').replace(/\s/g, '')).toContain(text.replace(/\s/g, ''))

test("REQ-411・CASE-04・SC-V6・SC-V15・SC-V8（ふつうの指示で、6項目の数だけ）：紙に出た文字だけで番号を読み、P4' のラベルを P4 の画面で打つと止まって P4' を開き直せる。採取を記録し、結果のファイルを取り込むと P4 に自動で1件結び付いて医師の未確認の一覧に出る。取り違えを記録した P4' の結果は自動で結び付かない", async ({ page }) => {
  await sameDay(page, 480_000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-admin')
  const source = `S${pick('ABCDEFGHJKLMNPQRSTUVWXYZ23456789', 6)}`
  await apiOk(page, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  const { p4, p4dash } = await prepareTwo(page)
  await logout(page)

  // 1. 医師の画面で、当日の採血・尿を確定する
  await loginByScreen(page, 'dev-doctor', { exact: true })
  const tests = await orderByScreen(page, p4)
  await orderByScreen(page, p4dash)
  await logout(page)

  // 2. 看護師の画面で紙を刷り、刷る面に出た文字を読む
  await loginByScreen(page, 'dev-nurse')
  await openPreinterview(page, p4)
  expect((await stage(page).textContent()) ?? '', '段に指示の番号が出ている（SC-V1）').not.toMatch(/K\d{7}/)
  const paper = await printPaper(page, p4)
  expect(paper).toMatchObject({ patientNumber: p4.number, name: half(p4.name), birthDate: p4.birthDate, sex: '男', collectedOn: daysAgo(0) })
  // 依頼書1つとラベル4枚（血液3枚・尿1枚）のどれにも、番号・患者ID・氏名・カナ・生年月日がある。採取日は、ラベル4枚と依頼書の検体2行
  for (const [name, value, count] of [['指示の番号', paper.orderNumber, 5], ['患者ID', p4.number, 5], ['氏名', half(p4.name), 5], ['カナ', paper.kana, 5], ['生年月日', p4.birthDate.replaceAll('-', '/'), 5]] as const)
    expect(times(paper.text, value), `紙の中の${name}の数`).toBeGreaterThanOrEqual(count)
  expect(paper.text.match(/採取日\s*\d{4}\/\d\d\/\d\d/g) ?? []).toHaveLength(6)
  for (const t of tests) expect(paper.text).toContain(t.name)
  expect(paper.text).not.toContain(p4dash.number)
  await openPreinterview(page, p4dash)
  const paperDash = await printPaper(page, p4dash)
  expect(paperDash.patientNumber).toBe(p4dash.number)
  expect(paperDash.orderNumber).not.toBe(paper.orderNumber)

  // 3. P4' の正しいラベルを持ったまま、同じ読みの P4 の画面で打つ：止まり、採取の要求が1つも送られない
  const writes: string[] = []
  page.on('request', (r) => {
    if (r.method() === 'POST' && /\/(collections|void|specimen-mixups)$/.test(new URL(r.url()).pathname)) writes.push(new URL(r.url()).pathname)
  })
  await openPreinterview(page, p4)
  await stage(page).getByRole('button', { name: '採取を記録する' }).click()
  const collect = window_(page, '採取を記録する')
  await expect(numberBox(collect)).toBeFocused()
  await expect(numberBox(collect)).toHaveValue('')
  await page.keyboard.type(paperDash.orderNumber)
  await page.keyboard.press('Enter')
  await says(collect, `この番号は、${p4.name}さんの指示ではありません。採取は記録していません。画面で開いている患者が違うか、管のラベルが違います。患者さんに名乗ってもらい、画面の患者とラベルの両方と照らしてください。確かめられるまで、ラベルを貼り替えず、検査に出さないでください。`)
  await expect(collect).not.toContainText(p4dash.number)
  await expect(collect.getByRole('button', { name: '採取を記録する' })).toBeDisabled()
  await collect.getByRole('button', { name: 'やめる' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect(writes, '別の患者のラベルで、書く要求が送られた').toEqual([])

  // 正しい患者（P4'）を開き直すと、同じラベルで続けられる
  const record = async (visit: Visit, number: string): Promise<void> => {
    await openPreinterview(page, visit)
    await stage(page).getByRole('button', { name: '採取を記録する' }).click()
    await expect(numberBox(collect)).toBeFocused()
    await page.keyboard.type(number)
    // SC-V5：Enter を押し続けても（repeat）、検体が選ばれず、記録もされない
    for (let i = 0; i < 4; i++) await page.keyboard.down('Enter')
    await page.keyboard.up('Enter')
    await says(collect, 'この患者の指示です')
    const before = writes.length
    for (const box of await collect.getByRole('checkbox').all()) await expect(box).not.toBeChecked()
    await expect(collect).toContainText(visit.number)
    await collect.getByRole('checkbox', { name: /血液/ }).check()
    await collect.getByRole('checkbox', { name: /尿/ }).check()
    expect(writes).toHaveLength(before)
    await collect.getByRole('button', { name: '採取を記録する' }).click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(stage(page)).toContainText(/採取を記録しました（\d\d:\d\d）/)
    await expect(stage(page)).toContainText('検体採取済み')
    await focusKept(page)
    expect(writes).toHaveLength(before + 1)
  }
  await record(p4dash, paperDash.orderNumber)
  await record(p4, paper.orderNumber)
  // 採り終えたので、受付一覧の「本日の検査あり」が消える（REQ-411・HZ-501）
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: p4.number })
  await expect(row).toHaveCount(1)
  await expect(row.getByText('本日の検査あり', { exact: true })).toHaveCount(0)

  // P4' の血液は別の患者の検体だったと分かり、取り違えを記録する
  await openPreinterview(page, p4dash)
  await stage(page).getByRole('button', { name: /採取を取消にする$/ }).first().click()
  const voiding = window_(page, '採取を取消にする')
  await voiding.getByRole('radio', { name: /別の患者の検体だった/ }).check()
  await voiding.getByLabel(/理由（500文字まで）/).fill('架空の理由：別の患者の管に貼った')
  await voiding.getByRole('button', { name: '採取を取消にする' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(stage(page)).toContainText('取り違えの記録あり')
  await says(stage(page), 'この患者さんの検査は、まだ済んでいません。')
  await focusKept(page)
  await logout(page)

  // 4. 紙から読んだ文字だけで結果のファイルを作り、医事職員の画面で取り込む。P4 は自動で結び付き、P4' は手の確かめに回る
  await loginByScreen(page, 'dev-clerk')
  await nav(page).getByRole('button', { name: '検査結果の取り込み' }).click()
  await expect(page.getByRole('heading', { name: '検査結果の取り込み', level: 1 })).toBeVisible()
  const accession = (i: number) => `${source}-${i + 1}`
  await page.locator('input[type=file]').setInputFiles(fileFrom(source, [paper, paperDash], accession))
  await main(page).getByRole('button', { name: '取り込む', exact: true }).click()
  await says(main(page), '自動で結び付いた 1件、照合できなかった 1件')
  await nav(page).getByRole('button', { name: /^照合できなかった結果/ }).click()
  const unmatched = page.getByRole('row').filter({ hasText: accession(1) })
  await expect(unmatched).toHaveCount(1)
  await expect(unmatched).toContainText('検体の取り違えの記録がある指示')
  await expect(page.getByRole('row').filter({ hasText: accession(0) })).toHaveCount(0)
  await logout(page)

  // 5. 指示した医師の未確認の一覧に、P4 の結果だけが出る
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await nav(page).getByRole('button', { name: /^未確認の結果/ }).click()
  await expect(main(page).getByText(/\d\d:\d\d 時点の内容/)).toBeVisible()
  await expect(main(page).getByRole('row').filter({ hasText: p4.number })).toHaveCount(1)
  await expect(main(page).getByRole('row').filter({ hasText: p4dash.number })).toHaveCount(0)
})

test('SC-V7：窓を開いた後に氏名が訂正されたら、違いを知らせて紙を刷らず、確かめ直すと新しい氏名で刷る。中身を待つ間にロックしたら、応答が届いても刷らず、紙の中身を残さない', async ({ page, browser }) => {
  await sameDay(page, 360_000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const { p4, kana } = await prepareTwo(page)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await orderByApi(page, p4)
  await logout(page)
  await loginByScreen(page, 'dev-nurse')
  await openPreinterview(page, p4)
  const open = stage(page).getByRole('button', { name: /検査の紙を印刷する$/ })
  await open.click()
  const dialog = window_(page, '検査の紙を印刷する')
  await expect(dialog).toContainText(p4.number)
  await says(dialog, '使わなかったラベルは、その場で、患者の情報が読めないように（シュレッダーなどで）捨ててください（別の患者の管に貼らないため）。')

  // 別の端末で、医事職員が氏名を訂正する
  const other = await browser.newContext()
  const clerk = await other.newPage()
  await clerk.goto('/')
  await loginByScreen(clerk, 'dev-clerk')
  const detail = await apiOk(clerk, 'GET', `/api/patients/${p4.patientId}`)
  await apiOk(clerk, 'POST', `/api/patients/${p4.patientId}/demographics-versions`, {
    expectedVersionId: (detail.demographicsVersion as Json).versionId, name: '試験 改姓', nameKana: kana, birthDate: p4.birthDate, sex: 'male', postalCode: null, address: null, phone: null, reason: '架空の理由：保険証で確かめた',
  })
  await other.close()

  await dialog.getByRole('button', { name: '印刷する', exact: true }).click()
  await says(dialog, '紙はまだ印刷していません。')
  await says(dialog, '氏名')
  await says(dialog, 'もう一度確かめてください。')
  await expect(dialog).toContainText(/試験\s改姓/)
  expect(await printed(page)).toEqual([])
  expect(await printArea(page)).toBe('')
  await page.waitForTimeout(1100) // 続けての押しは受けない（UI-5-6）
  await dialog.getByRole('button', { name: '印刷する', exact: true }).click()
  await expect.poll(async () => (await printed(page)).length).toBe(1)
  expect((await printed(page))[0]).toMatch(/試験\s改姓/)
  expect((await printed(page))[0]).not.toMatch(/試験\s採取/)
  await afterPrint(page)
  await expect(page.getByRole('dialog')).toHaveCount(0)

  // 中身を待つ間に画面がロックされる（窓が背後の操作を止めているので、帯1の［ロック］を直に押した形にする）
  let release = (): void => undefined
  const held = new Promise<void>((resolve) => (release = resolve))
  let waiting = 0
  await page.route('**/api/lab-orders/*/label-prints', async (route) => {
    waiting += 1
    const response = await route.fetch()
    await held
    await route.fulfill({ response }).catch(() => undefined)
  })
  await page.waitForTimeout(1100)
  await open.click()
  await dialog.getByRole('button', { name: '印刷する', exact: true }).click()
  await expect.poll(() => waiting).toBe(1)
  await page.evaluate(() => [...document.querySelectorAll('button')].find((b) => b.textContent === 'ロック')?.click())
  await expect(window_(page, '画面ロック')).toBeVisible()
  release()
  await page.waitForTimeout(1000)
  expect(await printed(page), 'ロックの後に刷った').toHaveLength(1)
  expect(await printArea(page), 'ロックの後に紙の中身が残った').toBe('')
})

test('SC-V3（今日の採取で、区分「別の患者」を選んだときだけ）・SC-V13（1366×660）：採取を記録した知らせが出ても予診の最初の欄が見え、取消の窓で区分を選ぶと、患者・2つのボタン・取り違えの注意の全文が手で送らずに見える', async ({ page }) => {
  await sameDay(page, 300_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const { p4 } = await prepareTwo(page)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await orderByApi(page, p4)
  // この試験は大きさだけを見るので、番号は医師の画面 L1 に出た文字から読む（紙からの一往復は、この上の試験）
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const doctorRow = page.getByRole('row').filter({ hasText: p4.number })
  await doctorRow.click()
  await doctorRow.press('Enter')
  await page.getByRole('tab', { name: /^検査(（|$)/ }).click()
  await expect(page.getByRole('tabpanel')).toContainText(/K\d{7}/)
  const number = /K\d{7,10}/.exec((await page.getByRole('tabpanel').textContent()) ?? '')![0]
  await logout(page)

  await loginByScreen(page, 'dev-nurse')
  await openPreinterview(page, p4)
  await stage(page).getByRole('button', { name: '採取を記録する' }).click()
  const collect = window_(page, '採取を記録する')
  await numberBox(collect).fill(number)
  await numberBox(collect).press('Enter')
  await collect.getByRole('checkbox', { name: /血液/ }).check()
  await collect.getByRole('button', { name: '採取を記録する' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await says(stage(page), '尿はまだ採っていません。')
  const form = page.getByRole('form', { name: '予診を記録する' })
  await expectSeen([['予診の最初の欄', form.getByRole('textbox').first()]])

  await page.waitForTimeout(1100)
  await stage(page).getByRole('button', { name: /採取を取消にする$/ }).click()
  const dialog = window_(page, '採取を取消にする')
  await dialog.getByRole('radio', { name: /別の患者の検体だった/ }).check()
  await expectSeen([
    ['［やめる］', dialog.getByRole('button', { name: 'やめる' })],
    ['［採取を取消にする］', dialog.getByRole('button', { name: '採取を取消にする' })],
  ])
  for (const text of [
    p4.number,
    p4.name,
    'もう一方の患者の検体も確かめてください。入れ替わっているなら、その患者の画面でも取り違えを記録します。',
    'この患者さんの検査は、まだ済んでいません。今日のうちに採り直さないときは、指示した医師に伝えてください。',
    'この指示に届く結果は、採り直した分も「照合できなかった結果」に入ります。検査に出していたら、検査会社に連絡してください。',
  ])
    await expect.poll(() => unseen(dialog, text), { message: `「${text}」の全部が見えない` }).toBeNull()
})
