// #546（問診の取り込みと確認の画面。リスクA。REQ-102）の画面の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は docs/specs/questionnaire-intake.md 17節（使う要素は 17.13、確かめる状態は 17.15）。画面の試験（vitest。偽の API。web/src/questionnaires/*.acceptance.test.tsx）では
// 見つからない、画面とサーバーの組み合わせと、送らずに見える項目を確かめる：
//   - QI-20（CASE-04-R3）：医事職員が2枚を添付して書き写し、看護師が確かめ、医師の診察画面に「患者の申告」として出る。別の患者（P1）の画面には出ない
//   - QI-20 の取消と V-QI-08（移す窓は画面の試験だけ）：P1 の受付から取り消し、P4 の受付へ結び付け直す
//   - QI-04 の画面の側（PR #1125 の動作確認 M1）：問診のない受付で断られた最初の画像が、問診を残さない（6.2a）。診察画面・受付の取消まで通す
//   - V-QI-01（帯1・帯2・向き6の写真・1920×1080 は除く）、V-QI-06 の (a)(b) と窓のボタン（(c)〜(f) は画面の試験）
//   - V-QI-10（K-29〜K-31 の手数。画像1枚の問診）
// 予約は置かない（case01.e2e.ts は本日の予約が0件であることを前提にする）。架空の患者と、この試験の中で作る画像だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e questionnaire
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { caseMeter, formatCounts, type SceneCount } from './support/caseMeter.ts'
import { appUrl, loginByScreen, restrictToApp, type DevUserId } from './support/devApp.ts'
import { K_TARGETS } from './support/kTargets.ts'
import { png } from './support/png.ts'

test.use({ viewport: { width: 1366, height: 768 } })

type Json = Record<string, unknown>
const sizes = [
  { width: 1366, height: 660 },
  { width: 1366, height: 768 },
]
const notEntered = '未入力（まだ書き写していません）'
const ackName = '画像の氏名・生年月日が、上の患者と合っていることを確かめた'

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

/** 職員ごとに別のブラウザの枠。職員の名前と「同じ職員」の判定を確かめるので、本体の利用者（exact）でログインする。 */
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
function uniqueKana(length = 6): string {
  let given = ''
  for (let i = 0; i < length; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

type Visit = { name: string; birth: string; number: string; patientId: string; encounterId: string }

/** 準備（管理者で）：標準の4項目を足す。何度流しても同じ（7.4）。 */
async function prepareItems(browser: Browser): Promise<void> {
  const admin = await staffPage(browser, 'dev-admin')
  await apiOk(admin.page, 'POST', '/api/admin/questionnaire-items/standard')
  await admin.close()
}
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
  return { name, birth: birthDate.replaceAll('-', '/'), number: String(created.json.patientNumber).padStart(7, '0'), patientId, encounterId: String(encounter.encounterId) }
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const rowOf = (page: Page, v: Visit) => page.getByRole('row').filter({ hasText: v.number })
const state = (page: Page) => page.getByRole('region', { name: '確認の状態' })
const strip = (page: Page) => page.getByRole('region', { name: '見比べる患者' })
const group = (page: Page, name: string) => page.getByRole('group', { name, exact: true })
const picture = (root: Page | Locator, n: number) => root.getByRole('img', { name: new RegExp(`${n}枚目`) })

/** 受付一覧から画面Q（問診）を開く。見出しの行で対象の患者を確かめる。 */
async function openQuestionnaire(page: Page, v: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await rowOf(page, v).click()
  const open = page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '問診を開く' })
  await expect(open).toBeVisible() // ないときに試験の持ち時間（5分）いっぱいまで待たない
  await open.click()
  await expect(page.getByRole('heading', { name: new RegExp(`^問診\\s*対象：患者ID ${v.number}`) })).toBeVisible()
}
/** 診察画面（診察中にしてある受付）を開き、参照の面の問診のまとまりを返す。 */
async function openExam(page: Page, v: Visit): Promise<Locator> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await rowOf(page, v).click()
  await rowOf(page, v).press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s+対象：患者ID ${v.number}`) })).toBeVisible()
  return page.getByRole('region', { name: '問診（患者の申告）' })
}
/**
 * 画像を添付する。種類はラジオで選ぶ（【画面の設計】のコメント 2。初めは「問診票」）。
 * 初めの1枚は「問診票の画像を添付する」（空の状態）、2枚目からは「画像を添付する」。
 */
async function attach(page: Page, kind: '問診票' | '持参の書類', shade: number, n: number): Promise<void> {
  if (kind === '持参の書類') await page.getByRole('radio', { name: '持参の書類' }).check()
  const chooser = page.waitForEvent('filechooser')
  await page.getByRole('button', { name: /^(問診票の)?画像を添付する$/ }).click()
  await (await chooser).setFiles({ name: 'kakuu-scan.png', mimeType: 'image/png', buffer: png(shade) })
  await expect(page.getByText(/画像を添付しました（\d\d:\d\d）。/)).toBeVisible()
  await show(page, n)
}
/** n枚目を画像の枠に出し、読み込み終えるのを待つ。 */
async function show(root: Page | Locator, n: number): Promise<void> {
  const pick = root.getByRole('group', { name: '画像の選び' }).getByRole('button', { name: new RegExp(`${n}枚目`) })
  if ((await pick.count()) > 0 && (await pick.getAttribute('aria-pressed')) !== 'true') await pick.click()
  await loaded(picture(root, n))
}
async function loaded(img: Locator): Promise<void> {
  await expect(img).toBeVisible()
  await expect.poll(() => img.evaluate((el) => (el as HTMLImageElement).complete && (el as HTMLImageElement).naturalWidth > 0)).toBe(true)
}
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
/** 患者の識別（患者ID・氏名・生年月日と年齢）を、項目ごとに全体が見えて覆われていないことで確かめる。 */
async function expectIdentity(area: Locator, v: Visit, at: string): Promise<void> {
  // 氏名の間の空きは半角・全角のどちらでもよい
  for (const [what, text] of [['患者ID', v.number], ['氏名', new RegExp(v.name.replace(' ', '\\s'))], ['生年月日と年齢', new RegExp(`${v.birth}（満\\d+歳）`)]] as const) {
    const item = area.getByText(text).first()
    await expectWhole(item, `${at}${what}`)
    await expectOnTop(item, `${at}${what}`)
  }
}
/** 画像のうち、スクロールする枠と画面に切られずに見えている高さ（px）。 */
const visibleHeight = (img: Locator) =>
  img.evaluate((el) => {
    let { top, bottom } = el.getBoundingClientRect()
    for (let p = el.parentElement; p !== null; p = p.parentElement) {
      if (getComputedStyle(p).overflowY === 'visible') continue
      const r = p.getBoundingClientRect()
      top = Math.max(top, r.top)
      bottom = Math.min(bottom, r.bottom)
    }
    return Math.min(bottom, window.innerHeight) - Math.max(top, 0)
  })
/** 確認済みにする要求の数を数え始める（Enter の連打で送っていないことを、画面の文字とは別に確かめる）。 */
function countConfirmations(page: Page): () => number {
  let n = 0
  page.on('request', (r) => {
    if (r.method() === 'POST' && new URL(r.url()).pathname.endsWith('/confirmations')) n++
  })
  return () => n
}
async function openConfirm(page: Page): Promise<Locator> {
  await page.getByRole('button', { name: '確認済みにする', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: '問診を確認済みにする' })
  await expect(dialog).toBeVisible()
  return dialog
}

test('QI-20・REQ-102 の1〜5・HZ-604・HZ-610：医事職員が問診票と持参の書類を添付して書き写し、看護師が2枚とも見てから確認済みにし、医師の診察画面に「患者の申告」として確かめた看護師・日時つきで出る。服用中の薬の未入力はどの面でも「なし」と出ない。別の患者の診察画面には出ない', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  await prepareItems(browser)
  const clerk = await staffPage(browser, 'dev-clerk')
  const c = clerk.page
  const p4 = await prepareVisit(c, '架空 問診子', '1971-08-02', uniqueKana())
  const p1 = await prepareVisit(c, '架空 春子', '1958-03-14', uniqueKana())

  // 医事職員：添付して書き写す
  await openQuestionnaire(c, p4)
  await attach(c, '問診票', 0xe0, 1)
  await attach(c, '持参の書類', 0xa0, 2)
  await expectIdentity(strip(c), p4, '見比べる患者の')
  await expect(c.getByRole('img', { name: /持参の書類.*2枚目（添付 \d\d:\d\d 架空 事務）/ })).toBeVisible()
  await group(c, 'アレルギー').getByRole('radio', { name: 'あり', exact: true }).check()
  await group(c, 'アレルギー').getByRole('textbox').fill('架空抗菌薬Z（発疹）')
  await c.getByRole('textbox', { name: '主訴' }).fill('のどが渇く（架空）')
  await c.getByRole('button', { name: '書き写しを保存する' }).click()
  await expect(c.getByText(/書き写しを保存しました（\d\d:\d\d）。/)).toBeVisible()
  await expect(state(c)).toContainText('未確認')
  await clerk.close()

  // 看護師：開き直した画面でも、書き写していない項目は「未入力」で、「なし」は選ばれていない
  const nurse = await staffPage(browser, 'dev-nurse')
  const n = nurse.page
  const sent = countConfirmations(n)
  await openQuestionnaire(n, p4)
  await expect(group(n, 'アレルギー').getByRole('radio', { name: 'あり', exact: true })).toBeChecked()
  await expect(group(n, 'アレルギー').getByRole('textbox')).toHaveValue('架空抗菌薬Z（発疹）')
  await expect(group(n, '服用中の薬').getByText(notEntered)).toBeVisible()
  for (const name of ['あり', 'なし', '分からない']) await expect(group(n, '服用中の薬').getByRole('radio', { name, exact: true })).not.toBeChecked()
  await loaded(picture(n, 1))

  // 2枚目を見る前は、チェックが押せない
  let dialog = await openConfirm(n)
  await expectIdentity(dialog, p4, '確認済みにする窓の')
  await expect(dialog.getByRole('button', { name: 'やめる' })).toBeFocused()
  await expect(dialog.getByRole('checkbox', { name: ackName })).toBeDisabled()
  await expect(dialog).toContainText('まだ見ていない画像があります（2枚目）')
  await expect(dialog.getByRole('button', { name: '確認済みにする' })).toBeDisabled()
  const medication = dialog.getByRole('row').filter({ hasText: '服用中の薬' })
  await expect(medication).toContainText('未入力')
  await expect(medication).not.toContainText('なし')
  await expect(dialog.getByRole('row').filter({ hasText: 'アレルギー' })).toContainText('架空抗菌薬Z（発疹）')
  // 最初のフォーカスは［やめる］。Enter を続けて押しても、確認済みにならない
  for (let i = 0; i < 3; i++) await n.keyboard.press('Enter')
  await expect(state(n)).toContainText('未確認')
  expect(sent(), 'Enter の連打で確認済みにする要求を送らない').toBe(0)
  if (await dialog.isVisible()) await dialog.getByRole('button', { name: 'やめる' }).click()
  await expect(dialog).toBeHidden()

  // 2枚目を見てから開き直すと、チェックを入れて確認済みにできる
  await show(n, 2)
  dialog = await openConfirm(n)
  await expect(dialog.getByRole('button', { name: '確認済みにする' })).toBeDisabled()
  await dialog.getByRole('checkbox', { name: ackName }).check()
  await dialog.getByRole('button', { name: '確認済みにする' }).click()
  await expect(dialog).toBeHidden()
  await expect(state(n)).toContainText('確認済み')
  await expect(state(n)).toContainText(/架空 看護師（看護師）/)
  await expect(state(n)).not.toContainText('未確認')
  await expect(state(n)).not.toContainText('書き写しと同じ職員')
  expect(sent()).toBe(1)
  const at = /\d\d:\d\d/.exec(await state(n).innerText())![0]
  await nurse.close()

  // 医師：診察画面に「患者の申告」として出る
  const doctor = await staffPage(browser, 'dev-doctor')
  const d = doctor.page
  for (const v of [p4, p1]) await apiOk(d, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId: v.patientId })
  const area = await openExam(d, p4)
  for (const text of ['確認済み', '架空 看護師', at, '架空抗菌薬Z（発疹）', 'のどが渇く（架空）']) await expect(area).toContainText(text)
  await expect(area).toContainText(/服用中の薬（申告）[\s：:]*未入力/)
  await expect(area).not.toContainText(/服用中の薬（申告）[\s：:]*なし/)
  await area.getByRole('button', { name: '問診票を見る' }).click()
  const view = d.getByRole('dialog', { name: '問診票を見る' })
  await expectIdentity(view, p4, '問診票を見る窓の')
  await loaded(picture(view, 1))
  await view.getByRole('button', { name: '閉じる' }).click()
  await expect(view).toBeHidden()

  // 別の患者（P1）：問診はなく、画像を取りに行かない
  const imageReads: string[] = []
  d.on('request', (r) => {
    if (/\/images\/[^/]+\/content/.test(r.url())) imageReads.push(new URL(r.url()).pathname)
  })
  const other = await openExam(d, p1)
  await expect(other).toContainText('この受付に問診はありません。')
  await expect(d.getByRole('main')).not.toContainText('架空抗菌薬Z')
  await expect(d.getByRole('main')).not.toContainText('のどが渇く（架空）')
  await expect(d.getByRole('img', { name: /問診票|持参の書類/ })).toHaveCount(0)
  expect(imageReads).toEqual([])
  await doctor.close()
})

test('QI-04・HZ-610（6.2a。413・空・画素の多すぎる画像は API と画面の試験）：問診のない受付で PDF と途中で切れた PNG を選ぶと、断られて「この受付に問診はありません。」のまま。医師の診察画面にも処方の面にも問診が出ず、受付を取り消せる', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  await prepareItems(browser)
  const clerk = await staffPage(browser, 'dev-clerk')
  const c = clerk.page
  const seenByDoctor = await prepareVisit(c, '架空 断画子', '1971-08-02', uniqueKana())
  const toCancel = await prepareVisit(c, '架空 取消子', '1958-03-14', uniqueKana())
  const none = c.getByText('この受付に問診はありません。')
  const files = [
    { name: 'kakuu-scan.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4\n%架空の試験のファイル\n%%EOF\n'), text: /この形式の画像は添付できません。JPEG か PNG で添付してください/ },
    { name: 'kakuu-scan.png', mimeType: 'image/png', buffer: png(0xc0).subarray(0, 400), text: /画像を読み取れませんでした。壊れているか、途中で切れています。/ },
  ]
  for (const v of [seenByDoctor, toCancel]) {
    await openQuestionnaire(c, v)
    await expect(none).toBeVisible()
    for (const { text, ...file } of files) {
      const chooser = c.waitForEvent('filechooser')
      await c.getByRole('button', { name: '問診票の画像を添付する' }).click()
      await (await chooser).setFiles(file)
      await expect(c.getByText(text)).toBeVisible()
      await expect(none).toBeVisible()
      await expect(c.getByText(/画像を添付しました/)).toHaveCount(0)
    }
    expect((await apiOk(c, 'GET', `/api/encounters/${v.encounterId}/questionnaire?patientId=${v.patientId}`)).questionnaire, 'サーバーにも問診がない').toBeNull()
  }

  const doctor = await staffPage(browser, 'dev-doctor')
  await apiOk(doctor.page, 'POST', `/api/encounters/${seenByDoctor.encounterId}/start-examination`, { patientId: seenByDoctor.patientId })
  const area = await openExam(doctor.page, seenByDoctor)
  await expect(area).toContainText('この受付に問診はありません。')
  await expect(area).not.toContainText(/未確認|未入力|中身なし/)
  await doctor.page.getByRole('tablist', { name: '指示の面' }).getByRole('tab', { name: /^処方/ }).click()
  await expect(doctor.page.getByRole('region', { name: '今回の指示' })).not.toContainText('患者の申告：')
  await doctor.close()

  // 問診が残っていないので、受付を取り消せる
  await nav(c).getByRole('button', { name: '受付一覧' }).click()
  await rowOf(c, toCancel).click()
  await c.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '受付を取り消す' }).click()
  const dialog = c.getByRole('dialog', { name: '受付を取り消す' })
  await dialog.getByLabel(/取り消す理由/).fill('試験：受付の誤り')
  await dialog.getByRole('button', { name: '取消にする' }).click()
  await expect(c.getByText(new RegExp(`受付を取り消しました：患者ID ${toCancel.number}`))).toBeVisible()
  await clerk.close()
})

test('QI-20 の取消・V-QI-08（移す窓は画面の試験）・HZ-605・HZ-608：P1 の受付に入れた問診を理由つきで取り消すと、P1 には取り消した事実だけが残る。P4 の受付で、結び付け先の患者と画像を窓の中で見比べて結び付け直すと「未確認」から始まる', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  await prepareItems(browser)
  const clerk = await staffPage(browser, 'dev-clerk')
  const p1 = await prepareVisit(clerk.page, '架空 取違子', '1958-03-14', uniqueKana())
  const p4 = await prepareVisit(clerk.page, '架空 結付子', '1971-08-02', uniqueKana())
  await openQuestionnaire(clerk.page, p1)
  await attach(clerk.page, '問診票', 0xd0, 1)
  await attach(clerk.page, '持参の書類', 0x90, 2)
  await clerk.page.getByRole('textbox', { name: '主訴' }).fill('足がしびれる（架空）')
  await clerk.page.getByRole('button', { name: '書き写しを保存する' }).click()
  await expect(clerk.page.getByText(/書き写しを保存しました/)).toBeVisible()
  await clerk.close()

  // 看護師：P1 の問診を確認済みにしてから、取り違えに気づいて取り消す（確認が引き継がれないことを後で見るため）
  const nurse = await staffPage(browser, 'dev-nurse')
  const n = nurse.page
  await openQuestionnaire(n, p1)
  await show(n, 1)
  await show(n, 2)
  const confirm = await openConfirm(n)
  await confirm.getByRole('checkbox', { name: ackName }).check()
  await confirm.getByRole('button', { name: '確認済みにする' }).click()
  await expect(state(n)).toContainText('架空 看護師（看護師）')

  const reason = `受付の取り違え ${uniqueKana()}`
  await n.getByRole('button', { name: '結び付けを取り消す' }).click()
  const cancel = n.getByRole('dialog', { name: '問診の結び付けを取り消す' })
  await expectIdentity(cancel, p1, '取消の窓の')
  await expect(cancel.getByRole('button', { name: '結び付けを取り消す' })).toBeDisabled()
  await cancel.getByRole('textbox', { name: /^理由/ }).fill(reason)
  await cancel.getByRole('button', { name: '結び付けを取り消す' }).click()
  const main = n.getByRole('main')
  await expect(main).toContainText('この受付から取り消した問診')
  // 開き直しても（サーバーの読みからも）、事実と理由だけ
  await openQuestionnaire(n, p1)
  await expect(main).toContainText('この受付から取り消した問診')
  await expect(main).toContainText(reason)
  await expect(main).toContainText('架空 看護師')
  await expect(main).not.toContainText('足がしびれる（架空）')
  await expect(n.getByRole('img', { name: /枚目/ })).toHaveCount(0)
  await expect(group(n, 'アレルギー')).toHaveCount(0)

  // P4 の受付で結び付け直す
  await openQuestionnaire(n, p4)
  await n.getByRole('button', { name: '結び付けを待つ問診から選ぶ' }).click()
  const relink = n.getByRole('dialog', { name: '問診を結び付ける' })
  await relink.getByRole('option').filter({ hasText: reason }).click()
  await loaded(picture(relink, 1))
  await expectIdentity(relink, p4, '結び付ける窓の')
  expect(await visibleHeight(picture(relink, 1)), '患者の枠と同時に見えている画像の高さ').toBeGreaterThanOrEqual(160)
  // 前の患者がだれだったかは出さない（7.5）
  await expect(relink).not.toContainText('取違子')
  await expect(relink).not.toContainText(p1.number)
  await expect(relink.getByRole('checkbox', { name: ackName })).toBeDisabled()
  await expect(relink).toContainText('まだ見ていない画像があります（2枚目）')
  await show(relink, 2)
  const link = relink.getByRole('button', { name: '問診を結び付ける' })
  await expect(link).toBeDisabled()
  await relink.getByRole('checkbox', { name: ackName }).check()
  await link.click()
  await expect(n.getByText(/問診を結び付けました（\d\d:\d\d）。確認は引き継がれていません。/)).toBeVisible()
  await expect(state(n)).toContainText('未確認')
  await expect(n.getByRole('textbox', { name: '主訴' })).toHaveValue('足がしびれる（架空）')
  await expectIdentity(strip(n), p4, '見比べる患者の')
  await nurse.close()
})

test('V-QI-01（帯1・帯2・向き6の写真・1920×1080 は除く）・V-QI-06 の (a)(b)（5行の自由記述・項目10は置かない）：氏名の長い患者で、見比べる患者と画像が同時に見え、確認済みにする窓の患者・［やめる］・［確認済みにする］が、送らずに見える', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  await prepareItems(browser)
  const clerk = await staffPage(browser, 'dev-clerk')
  const c = clerk.page
  const long = await prepareVisit(c, '架空 長名前春子左衛門尉子', '1958-03-14', `${uniqueKana(12)}`)
  await openQuestionnaire(c, long)
  await attach(c, '問診票', 0xc0, 1)
  await group(c, 'アレルギー').getByRole('radio', { name: 'あり', exact: true }).check()
  await group(c, 'アレルギー').getByRole('textbox').fill('架空抗菌薬Z（発疹）')
  await c.getByRole('button', { name: '書き写しを保存する' }).click()
  await expect(c.getByText(/書き写しを保存しました/)).toBeVisible()
  await attach(c, '持参の書類', 0x80, 2)
  // 添付した直後（完了の知らせが出ている）に測る
  for (const size of sizes) {
    const at = `${size.width}×${size.height}：`
    await c.setViewportSize(size)
    await expectIdentity(strip(c), long, `${at}見比べる患者の`)
    expect(await visibleHeight(picture(c, 2)), `${at}見えている画像の高さ`).toBeGreaterThanOrEqual(160)
    const confirm = c.getByRole('button', { name: '確認済みにする', exact: true })
    await expectWhole(confirm, `${at}［確認済みにする］`)
    await expectOnTop(confirm, `${at}［確認済みにする］`)
  }

  // 開き直して、2枚目をまだ見ていない窓と、見た後の窓
  await openQuestionnaire(c, long)
  await loaded(picture(c, 1))
  const check = async (dialog: Locator, at: string) => {
    await expectIdentity(dialog, long, `${at}窓の`)
    for (const name of ['やめる', '確認済みにする']) {
      const b = dialog.getByRole('button', { name, exact: true })
      await expectWhole(b, `${at}窓の［${name}］`)
      await expectOnTop(b, `${at}窓の［${name}］`)
    }
  }
  for (const seen of [false, true]) {
    if (seen) await show(c, 2)
    for (const size of sizes) {
      const at = `${size.width}×${size.height}・2枚目を${seen ? '見た後' : '見る前'}：`
      await c.setViewportSize(size)
      const dialog = await openConfirm(c)
      const ack = dialog.getByRole('checkbox', { name: ackName })
      if (seen) await expect(ack, at).toBeEnabled()
      else {
        await expect(ack, at).toBeDisabled()
        await expect(dialog).toContainText('まだ見ていない画像があります（2枚目）')
      }
      await check(dialog, at)
      await dialog.getByRole('button', { name: 'やめる' }).click()
    }
  }
  await clerk.close()
})

/** 入力を除く操作と画面の移り変わりが、体験の設計 6節の目標（kTargets.ts）以下であること。 */
function expectWithinTarget(scene: SceneCount, k: string): void {
  const target = K_TARGETS.find((t) => t.id === k)!
  expect(scene.operations - scene.entries, `${k} の入力を除く操作`).toBeLessThanOrEqual(target.operations)
  expect(scene.screenChanges, `${k} の画面の移り変わり`).toBeLessThanOrEqual(target.screenChanges)
}

test('V-QI-10（K-29・K-30・K-31。画像1枚の問診）：受付一覧から、添付して主訴を書き写すまで4手、確認済みにするまで5手（どちらも画面の移り変わり1回）。診察を始めた医師は、操作なしでアレルギーと服用中の薬の申告（この場面ではどちらも「未入力」）が読め、画像は2手で開いて閉じる', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  await prepareItems(browser)
  const clerk = await staffPage(browser, 'dev-clerk')
  const c = clerk.page
  const v = await prepareVisit(c, '架空 手数子', '1971-08-02', uniqueKana())

  // K-29：始まりは受付一覧を開いた状態
  // 受付は API で作ったので、一覧を読み直してから数え始める
  await c.reload()
  await nav(c).getByRole('button', { name: '受付一覧' }).click()
  await expect(rowOf(c, v)).toBeVisible()
  const writing = caseMeter(c)
  await writing.scene('問診の書き写し', '医事職員')
  await writing.click(rowOf(c, v))
  await writing.click(c.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '問診を開く' }))
  const add = c.getByRole('button', { name: '問診票の画像を添付する' })
  await writing.ready(add)
  const chooser = c.waitForEvent('filechooser')
  await writing.click(add) // ファイルを選ぶ操作は、この1手に含める（体験の設計の K-29）
  await (await chooser).setFiles({ name: 'kakuu-scan.png', mimeType: 'image/png', buffer: png(0xe0) })
  await writing.ready(c.getByText(/画像を添付しました（\d\d:\d\d）。/))
  // 添付の後、最初の未入力の標準の項目（アレルギー）にフォーカスがある（UI-7-4）。欄への入力と欄の間の移動は、手数の目標の外なので、数える道具を通さない
  await expect(group(c, 'アレルギー').getByRole('radio', { name: 'あり', exact: true })).toBeFocused()
  await c.getByRole('textbox', { name: '主訴' }).fill('のどが渇く（架空）')
  await writing.click(c.getByRole('button', { name: '書き写しを保存する' }))
  await writing.ready(c.getByText(/書き写しを保存しました（\d\d:\d\d）。/))
  const written = await writing.finish()
  console.log(formatCounts('問診（K-29）', written))
  expectWithinTarget(written[0], 'K-29')
  await clerk.close()

  // K-30：看護師。画像が1枚なので、画像の選びの操作はない
  const nurse = await staffPage(browser, 'dev-nurse')
  const n = nurse.page
  await nav(n).getByRole('button', { name: '受付一覧' }).click()
  await expect(rowOf(n, v)).toBeVisible()
  const confirming = caseMeter(n)
  await confirming.scene('問診の確認', '看護師')
  await confirming.click(rowOf(n, v))
  await confirming.click(n.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '問診を開く' }))
  await confirming.ready(picture(n, 1))
  await loaded(picture(n, 1))
  await confirming.click(n.getByRole('button', { name: '確認済みにする', exact: true }))
  const dialog = n.getByRole('dialog', { name: '問診を確認済みにする' })
  await confirming.click(dialog.getByRole('checkbox', { name: ackName }))
  await confirming.click(dialog.getByRole('button', { name: '確認済みにする' }))
  await confirming.ready(state(n).getByText(/架空 看護師（看護師）/))
  const confirmed = await confirming.finish()
  console.log(formatCounts('問診（K-30）', confirmed))
  expectWithinTarget(confirmed[0], 'K-30')
  await nurse.close()

  // K-31：始まりは、診察を始めた診察画面。読むための操作はない
  const doctor = await staffPage(browser, 'dev-doctor')
  const d = doctor.page
  await apiOk(d, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId: v.patientId })
  const area = await openExam(d, v)
  await expect(area).toContainText('確認済み')
  for (const size of sizes) {
    await d.setViewportSize(size)
    for (const label of ['アレルギー（申告）', '服用中の薬（申告）']) {
      // 見出し（dt）と値（dd）の両方が、送らずに見える
      const term = area.getByRole('term').filter({ hasText: label })
      for (const item of [term, term.locator('xpath=following-sibling::dd[1]')]) {
        await expectWhole(item, `${size.width}×${size.height}：${label}`)
        await expectOnTop(item, `${size.width}×${size.height}：${label}`)
      }
      // 書き写したのは主訴だけ。答えのない項目が、空欄や「なし」でなく「未入力」と読める（問診を見ていないのに「なし」と受け取らせない）
      await expect(term.locator('xpath=following-sibling::dd[1]'), `${size.width}×${size.height}：${label} の値`).toHaveText('未入力')
    }
  }
  const reading = caseMeter(d)
  await reading.scene('問診の画像を見る', '医師')
  await reading.click(area.getByRole('button', { name: '問診票を見る' }))
  const view = d.getByRole('dialog', { name: '問診票を見る' })
  await reading.ready(picture(view, 1))
  await reading.click(view.getByRole('button', { name: '閉じる' }))
  await expect(view).toBeHidden()
  const read = await reading.finish()
  console.log(formatCounts('問診（K-31 の画像）', read))
  expect(read[0].operations, '画像を開いて閉じる手数').toBeLessThanOrEqual(2)
  expect(read[0].screenChanges).toBe(0)
  await doctor.close()
})
