// #821 の (3) で実装者が足した通し試験。画面の試験（jsdom）では測れない2つを見る。
// 1. 確定の窓で長い記録を下まで送った後に注意が新しく現れたら、注意が見える位置へ戻る（HZ-115）。
// 2. 1度は保存した下書きに打った直後に［ロック］を押しても、打った文がサーバーの下書きに残る（HZ-110）。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e record-confirm-notice
import { unlockByScreen } from './support/devApp.ts'
import { layoutSettled } from './support/layout.ts'
import { apiOk, button, field, main, openExam, physicianDraft, prepareLongPatient, prepareVisit, sameDay, staffPage, startExamination, uniqueKana, type Json } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { unseen } from './support/visible.ts'

test('#821 HZ-115（1366×660。最も長い氏名）：確定の窓の内容を最後まで送った後に、この受付の処方の下書きがあると分かったら、内容の先頭に戻って注意の全文が見え、フォーカスは動かない', async ({ browser, page: timer }) => {
  await sameDay(timer, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareLongPatient(clerk.page)
  await clerk.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await page.setViewportSize({ width: 1366, height: 660 })
  await startExamination(page, visit)
  const long = (what: string) => `架空の長い${what}。`.repeat(60)
  await physicianDraft(page, visit, { subjective: long('訴え'), objective: long('所見'), assessment: long('評価'), plan: long('計画') })
  await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: visit.patientId })
  let answer: () => void = () => undefined
  const held = new Promise<void>((resolve) => (answer = resolve))
  await page.route(new RegExp(`/api/encounters/${visit.encounterId}/prescriptions(\\?|$)`), async (route) => {
    await held
    await route.continue()
  })
  await openExam(page, visit)
  await button(page.locator('footer'), '内容を確かめて確定する').click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await expect(dialog).toBeVisible()
  const region = dialog.getByRole('region', { name: '確定する記録の内容' })
  await region.focus()
  expect(await region.evaluate((el) => (el.scrollTop = el.scrollHeight) && el.scrollTop), '場面：内容を送れる').toBeGreaterThan(0)
  answer()
  const notice = dialog.locator('p').filter({ hasText: /^この受付の処方：.*下書き 1 件/ })
  await expect(notice).toBeVisible()
  await layoutSettled(page)
  expect(await region.evaluate((el) => el.scrollTop), '内容の先頭に戻る').toBe(0)
  expect(await unseen(dialog, '下書き 1 件。下書きを確定するか破棄するまで、記録は確定できません。'), '注意の全文').toBeNull()
  await expect(region).toBeFocused()
  await close()
})

// 1度も保存していない記録の最初の入力では、今は失われる（記録を作る応答を待つ間にサーバーがロックし、続く保存が断られる）。main から変わっていない。
// 直すのは別のチケット（docs/requirements/hazards.md の HZ-110 の残る危険）。
test('#821 HZ-110（1度は保存した下書きがある記録）：O に打った約200ミリ秒後に［ロック］を押すと、ロックの知らせより先に保存を送り、打った文が下書きに残って、再認証して開き直すと欄に出る', async ({ browser, page: timer }) => {
  await sameDay(timer, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 花', '1958-03-14', uniqueKana())
  await clerk.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await startExamination(page, visit)
  await physicianDraft(page, visit, { subjective: '架空の訴え', objective: '', assessment: '', plan: '' })
  await openExam(page, visit)
  const typed = '架空の所見を打った直後'
  await field(page, 'O').click()
  await page.keyboard.insertText(typed)
  await page.waitForTimeout(200)
  // 2つの要求はサーバーに並んで届くので、追い越しで落ちないよう、ロックは保存の応答の後に通す。順番は、画面が送った順で見る
  const sent: string[] = []
  page.on('request', (r) => {
    if (r.method() === 'PUT' && /\/api\/records\/[^/]+\/draft$/.test(r.url()) && (r.postData() ?? '').includes(typed)) sent.push('保存')
    if (r.method() === 'POST' && r.url().endsWith('/api/auth/lock')) sent.push('ロック')
  })
  const saved = page.waitForResponse((r) => r.request().method() === 'PUT' && /\/api\/records\/[^/]+\/draft$/.test(r.url()))
  await page.route('**/api/auth/lock', async (route) => {
    await saved
    await route.continue()
  })
  await page.getByRole('banner').getByRole('button', { name: 'ロック', exact: true }).click()
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  await expect.poll(async () => ((await (await page.request.get('/api/auth/session')).json()) as { locked?: boolean }).locked).toBe(true)
  expect(sent, '送った順').toEqual(['保存', 'ロック'])
  await unlockByScreen(page)
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toHaveCount(0)
  const drafts = (await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)).myDrafts as Json[]
  expect(drafts.map((d) => d.objective), 'サーバーの下書き').toEqual([typed])
  await openExam(page, visit)
  await expect(main(page).getByRole('textbox', { name: /^O（/ })).toHaveValue(typed)
  await close()
})
