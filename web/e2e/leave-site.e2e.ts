// 実装前の受入テスト（#1363。リスクA。テスト担当）の通し試験：【画面の設計】3節の 2・4（別のタブで利用者が替わった後の読み込み直しだけ）・7・10。
//   - 入力があるときの再読み込み・戻る・タブを閉じるで、実際のブラウザの確かめ（beforeunload）が出て、残ると患者・入力・フォーカスがそのまま
//   - 離れた後（と、入力のない再読み込みの後）の受付一覧では、行も帯の操作も選ばれておらず、Enter だけでは何も開かない
// 対象の画面の全部は画面の試験（web/src/shell/leaveSite.acceptance.test.tsx と、名前に #1363 の入った試験）で確かめる。ここは予診・診察・文書だけ。
// ブラウザの窓を出したまま自動ロックの時間を過ぎたとき（3節の5）と、アプリの外へ出て「進む」で戻ったとき（同6）は、実装の後の動作確認で見る。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e leave-site（CI は ci.yml の e2e）。
import type { Locator, Page } from '@playwright/test'
import { loginByScreen } from './support/devApp.ts'
import { apiOk, band, button, main, nav, openExam, orders, prepareVisit, rowOf, sameDay, staffPage, startExamination, suffix, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const typed = '架空の書きかけ'
const listTitle = (page: Page) => page.getByRole('heading', { name: '受付一覧', exact: true })
const patientBand = (page: Page) => page.getByRole('region', { name: '開いている患者' })
const loginForm = (page: Page) => page.getByRole('form', { name: 'ログイン' })

/** 戻る先のある履歴にする（新しいタブの最初のページからは、戻るが効かない）。 */
async function withHistory(page: Page): Promise<void> {
  await page.goto('/?before')
  await page.goto('/')
  await expect(page.getByRole('banner')).toBeVisible()
}
/** 離れる操作。確かめの窓が出ている間はページが止まるので、評価の応答を待たせないよう、後の番で始める。 */
const leave: [string, (page: Page) => Promise<void>][] = [
  ['再読み込み', (page) => page.evaluate(() => void setTimeout(() => location.reload(), 0))],
  ['戻る', (page) => page.evaluate(() => void setTimeout(() => history.back(), 0))],
  ['タブを閉じる', (page) => page.close({ runBeforeUnload: true })],
]
/** 欄を押して打つ（ブラウザは、職員が一度も操作していないページでは確かめを出さない）。 */
async function write(page: Page, box: Locator): Promise<void> {
  await box.click()
  await page.keyboard.type(typed)
  await expect(box).toHaveValue(typed)
}
/** 3つの離れ方のそれぞれで確かめが出て、残ると、患者・入力・フォーカスがそのまま。 */
async function expectAsksAndStays(page: Page, box: Locator, v: Visit): Promise<void> {
  for (const [name, go] of leave) {
    const asked = page.waitForEvent('dialog', { timeout: 10_000 })
    await go(page)
    const dialog = await asked
    expect(dialog.type(), `${name}：ブラウザの確かめ`).toBe('beforeunload')
    await dialog.dismiss() // 残る
    expect(page.isClosed(), `${name}：残ったのに、タブが閉じた`).toBe(false)
    await expect(patientBand(page), `${name}で残った後の患者`).toContainText(v.number)
    await expect(patientBand(page), `${name}で残った後の患者`).toContainText(v.name)
    await expect(box, `${name}で残った後の入力`).toHaveValue(typed)
    await expect(box, `${name}で残った後のフォーカス`).toBeFocused()
  }
}
/** 自動の保存を止めて、保存できていない入力のままにする（保存が終わると、確かめは出ないのが正しい）。 */
const stopSaving = (page: Page) =>
  page.route((url) => /^\/api\/(records|documents|encounters\/[^/]+\/records)(\/|$)/.test(url.pathname), (route) => (route.request().method() === 'GET' ? route.fallback() : route.abort('connectionreset')))

/** 受付一覧が開いていて、どの行も帯の操作も選ばれていない。Enter だけでは何も開かない。 */
async function expectNothingChosen(page: Page, visits: Visit[]): Promise<void> {
  await expect(listTitle(page)).toBeVisible()
  for (const v of visits) await expect(rowOf(page, v)).toHaveCount(1)
  const check = async (at: string) => {
    await expect(main(page).getByText('選択中', { exact: true }), `${at}：「選択中」`).toHaveCount(0)
    await expect(main(page).locator('tr[aria-selected="true"]'), `${at}：選ばれた行`).toHaveCount(0)
    await expect(band(page), at).toContainText('受付を選んでいません。一覧の行を選んでください。')
    await expect(band(page).getByRole('button'), `${at}：帯の操作のボタン`).toHaveCount(0)
  }
  await check('開いた後')
  await page.keyboard.press('Enter')
  await page.waitForTimeout(500)
  await expect(listTitle(page), 'Enter だけで患者が開いた').toBeVisible()
  await check('Enter の後')
}
/** 保存領域・URL・履歴に、患者・受付・入力がない。 */
async function expectNoTrace(page: Page, visits: Visit[]): Promise<void> {
  const left = await page.evaluate(() => JSON.stringify([decodeURIComponent(location.href), history.state, { ...localStorage }, { ...sessionStorage }]))
  for (const text of [typed, ...visits.flatMap((v) => [v.name, v.kana, v.number, v.patientId, v.encounterId])]) expect(left, `保存領域・URL・履歴に「${text}」が残っている`).not.toContain(text)
}

const openPreinterview = async (page: Page, v: Visit): Promise<Locator> => {
  await button(nav(page), '受付一覧').click()
  await rowOf(page, v).click()
  await button(band(page), '予診を開く').click()
  return page.getByRole('textbox', { name: '聞き取り' })
}
/** 同じ姓・同じ性別・同じ読みの2人の本日の受付。後に作ったほうが一覧の下の行になる。 */
async function twoVisits(clerk: Page): Promise<[Visit, Visit]> {
  const kana = uniqueKana()
  return [await prepareVisit(clerk, '架空 春子', '1958-03-14', kana), await prepareVisit(clerk, '架空 栄子', '1971-08-02', kana)]
}

test('#1363 3節の2（予診）・HZ-110：入力の途中で再読み込み・戻る・タブを閉じると、ブラウザの確かめが出る。残ると患者・入力・フォーカスがそのままで、勝手に記録を送らない', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const [, v] = await twoVisits(clerk.page)
  await clerk.close()
  const nurse = await staffPage(browser, 'dev-nurse')
  await withHistory(nurse.page)
  const box = await openPreinterview(nurse.page, v)
  await write(nurse.page, box)
  await expectAsksAndStays(nurse.page, box, v)
  expect(((await apiOk(nurse.page, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as Json[]).length, '確かめのときに、記録を送り始めた').toBe(0)
  await nurse.close()
})

test('#1363 3節の2（診察・文書）・HZ-110：保存できていない入力があるときの再読み込み・戻る・タブを閉じるで、ブラウザの確かめが出る。残ると患者・入力・フォーカスがそのまま', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const [clerk, admin] = [await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-admin')]
  const [, v] = await twoVisits(clerk.page)
  const name = `療養計画書（架空の離れる前 ${suffix()}）`
  const field = (fieldKey: string, kind: string, label: string, over: Json = {}): Json => ({ fieldKey, kind, label, role: null, required: false, ...over })
  await apiOk(admin.page, 'POST', '/api/document-templates', {
    requestId: crypto.randomUUID(), kind: 'care_plan', name, title: '療養計画書',
    fields: [
      field('patient', 'patient_identity', '患者'), field('entry_date', 'entry_date', '記入日'), field('round', 'plan_round', '回'),
      field('main_disease', 'single_choice', '主病', { role: 'primary_disease', choices: [{ choiceKey: 'diabetes', label: '糖尿病' }, { choiceKey: 'hypertension', label: '高血圧症' }] }),
      field('goal', 'text', '達成の目標', { role: 'goal', required: true }), field('behavior_goal', 'text', '行動の目標', { role: 'behavior_goal' }), field('physician', 'physician', '医師'),
    ],
  })
  await clerk.close()
  await admin.close()

  const doctor = await staffPage(browser, 'dev-doctor')
  const m = doctor.page
  await startExamination(m, v)
  await withHistory(m)
  await openExam(m, v)
  await stopSaving(m)
  const subjective = m.getByLabel('S（患者の訴え）')
  await write(m, subjective)
  await expectAsksAndStays(m, subjective, v)

  // 文書は、書いた診察の記録を持ち越さないよう、開き直してから作る（離れることを選ぶ）
  m.once('dialog', (d) => void d.accept())
  await m.reload()
  await m.unrouteAll({ behavior: 'ignoreErrors' })
  await openExam(m, v)
  await orders(m).getByRole('tab', { name: /^文書/ }).click()
  await button(orders(m), '療養計画書を作る').click()
  await orders(m).getByLabel('作る文書の様式').selectOption({ label: name })
  await button(orders(m), 'この様式で作る').click()
  const goal = m.getByRole('region', { name: '文書の欄' }).getByRole('textbox', { name: /行動の目標/ })
  await expect(goal).toBeVisible()
  await stopSaving(m)
  await write(m, goal)
  await expectAsksAndStays(m, goal, v)
  await doctor.close()
})

for (const size of [{ width: 1366, height: 768 }, { width: 1366, height: 660 }]) {
  for (const [who, user, action] of [['看護師', 'dev-nurse', '予診を開く'], ['医師', 'dev-doctor', '診察画面を開く'], ['医事職員', 'dev-clerk', '会計連携を開く']] as const) {
    test(`#1363 3節の7・10（${who}、${size.width}×${size.height}）：同じ姓・同じ性別の2人の後ろの行の患者を開いて再読み込みすると、どの行も操作も選ばれておらず、Enter だけでは何も開かない。入力がなければ確かめは出ない。保存領域・URL・履歴に患者がない`, async ({ browser, page }) => {
      await sameDay(page, 120_000)
      const clerk = await staffPage(browser, 'dev-clerk')
      const visits = await twoVisits(clerk.page)
      await clerk.close()
      const staff = await staffPage(browser, user)
      const p = staff.page
      await p.setViewportSize(size)
      const asked: string[] = []
      p.on('dialog', (d) => {
        asked.push(d.type())
        void d.accept()
      })
      await button(nav(p), '受付一覧').click()
      await rowOf(p, visits[1]).click()
      await button(band(p), action).click()
      await expect(patientBand(p)).toContainText(visits[1].number)
      await expect(listTitle(p)).toHaveCount(0)
      await p.evaluate(() => (document.documentElement.dataset.before = 'yes'))
      await p.evaluate(() => void setTimeout(() => location.reload(), 0))
      await expect.poll(() => p.evaluate(() => document.documentElement.dataset.before ?? 'なし').catch(() => '読み込み中'), { message: '再読み込みされていない' }).toBe('なし')
      await expectNothingChosen(p, visits)
      expect(asked, '入力がないのに、確かめが出た').toEqual([])
      await expectNoTrace(p, visits)
      await staff.close()
    })
  }
}

test('#1363 3節の7・10（離れることを選んだ後）：予診の入力の途中で再読み込みして離れると、入力も患者も残らず、どの行も操作も選ばれていない', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visits = await twoVisits(clerk.page)
  await clerk.close()
  const nurse = await staffPage(browser, 'dev-nurse')
  const box = await openPreinterview(nurse.page, visits[1])
  await write(nurse.page, box)
  const asked = nurse.page.waitForEvent('dialog', { timeout: 10_000 })
  await nurse.page.evaluate(() => void setTimeout(() => location.reload(), 0))
  await (await asked).accept() // 離れる
  await expectNothingChosen(nurse.page, visits)
  await expectNoTrace(nurse.page, visits)
  // 開き直しても、捨てた入力は出ない
  await expect(await openPreinterview(nurse.page, visits[1])).toHaveValue('')
  await nurse.close()
})

test('#1363 3節の4・NFR-012（別のタブで利用者が替わったとき）：予診の入力の途中で、別のタブで別の利用者がログインし、続けてこのタブでもログインしても、ブラウザの確かめは一度も出ず、読み込み直しが止まらない。前の利用者の患者と入力は残らない', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visits = await twoVisits(clerk.page)
  await clerk.close()
  const other = await page.context().newPage()
  await other.goto('/')
  await expect(loginForm(other)).toBeVisible()
  await page.goto('/')
  await loginByScreen(page, 'dev-nurse', { exact: true })
  const asked: string[] = []
  page.on('dialog', (d) => {
    asked.push(d.type())
    void d.dismiss() // 出たら「残る」：読み込み直しが止まることも、下の照らしで見える
  })
  await write(page, await openPreinterview(page, visits[1]))

  await loginByScreen(other, 'dev-clerk', { exact: true })
  await other.close()
  // このタブに戻ったときの問い合わせか、60秒ごとの読み直しで、前の利用者の画面が終わる
  await page.bringToFront()
  await page.evaluate(() => {
    document.dispatchEvent(new Event('visibilitychange'))
    window.dispatchEvent(new Event('focus'))
  })
  await expect(loginForm(page)).toBeVisible({ timeout: 90_000 })
  const left = () => page.evaluate(() => document.body.textContent + [...document.querySelectorAll('input, textarea')].map((e) => (e as HTMLInputElement).value).join())
  for (const text of [typed, visits[1].name, visits[1].number]) expect(await left(), 'ログイン画面に、前の利用者の内容が残っている').not.toContain(text)

  // 前と別の利用者がログインすると、ページを読み込み直す（session-user-match.md 4.3）
  await loginByScreen(page, 'dev-clerk', { exact: true })
  await expect(page.getByRole('banner')).toContainText('事務')
  await expectNothingChosen(page, visits)
  expect(await left()).not.toContain(typed)
  expect(asked, '利用者の切り替えで、ブラウザの確かめが出た').toEqual([])
  await expectNoTrace(page, visits)
})
