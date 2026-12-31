// #1492・HZ-110（patient-background.md 13.7節、UI-5-10）の通し試験。本物のサーバーと本物のブラウザで確かめる。
// (1) 服用終了・取り消しの応答だけが切れたとき、窓の入力を書き換えられず、わけの文とボタンが窓の中に見え、送り直しても1回目の内容のまま1回だけ記録されている。
//     サーバーは2回目の取り消し・服用終了に、理由・時期を比べずに 200 を返す（6.3・6.6節）。偽のサーバーで 409 を返す試験だけでは、書き直した分が黙って捨てられることに気づけなかった（PR #1543）。
// (2) 直している件がほかの職員に取り消され、その知らせが見えないタブに出たとき、受付一覧へ移る前に確かめが出て、残れば中身を読める。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e background-record-wait。
import type { Locator, Page } from '@playwright/test'
import { apiOk, button, nav, openExam, prepareLongPatient, sameDay, staffPage, startExamination, type Json, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause } from './support/visibleInWindow.ts'

const history = (page: Page) => page.getByRole('region', { name: /^既往歴・他院の処方薬/ })
const reference = (page: Page) => page.getByRole('region', { name: '参照' })
const leaving = (page: Page) => page.getByRole('dialog', { name: '画面を移る前に確かめてください' })
const base = (v: Visit) => `/api/patients/${v.patientId}/medical-background`

const addDrug = (page: Page, v: Visit, drugName: string) =>
  apiOk(page, 'POST', `${base(v)}/outside-medications/entries`, { requestId: crypto.randomUUID(), patientId: v.patientId, drugName, dosage: '1日1回 朝食後', prescriber: { kind: 'institution', name: '架空の内科医院' }, source: 'self_report' })
const addDisease = (page: Page, v: Visit, conditionName: string) =>
  apiOk(page, 'POST', `${base(v)}/medical-history/entries`, { requestId: crypto.randomUUID(), patientId: v.patientId, conditionName, period: null, note: null, source: 'self_report' })

/** 1回目だけ、応答を画面に渡さない（reached：サーバーには届いて記録された。lost：サーバーにも届いていない）。送った本文をすべて覚える。 */
async function cutFirst(page: Page, path: RegExp, how: 'reached' | 'lost' = 'reached'): Promise<{ bodies: Json[]; statuses: number[] }> {
  const seen = { bodies: [] as Json[], statuses: [] as number[] }
  await page.route((url) => path.test(url.pathname), async (route) => {
    seen.bodies.push(route.request().postDataJSON() as Json)
    if (how === 'lost' && seen.bodies.length === 1) return route.abort('connectionreset')
    const answer = await route.fetch()
    seen.statuses.push(answer.status())
    await (seen.bodies.length === 1 ? route.abort('connectionreset') : route.fulfill({ response: answer }))
  })
  return seen
}

/** 結果が届いた直後の、続けての押しは受けない（UI-5-6・HZ-406）。人が結果を読んで次を押すまでの間を置く（patient-frame.e2e.ts の pause と同じ）。 */
const pause = (page: Page) => page.waitForTimeout(1200)

/** 分からない間の窓：欄は読むだけで、書いた文が残り、わけの文と2つのボタンの全部が見える。 */
async function expectLockedAndSeen(dialog: Locator, field: Locator, sent: string, action: string, at: string): Promise<void> {
  const reason = dialog.getByText(`もう一度［${action}］を押すと、同じ内容で確かめます`)
  await expect(reason, `${at}：わけの文`).toBeVisible()
  await expect(field, `${at}：欄`).not.toBeEditable()
  await field.focus()
  await field.press('End')
  await field.pressSequentially('書き直し')
  await expect(field, `${at}：欄の文`).toHaveValue(sent)
  for (const [name, target] of [['わけの文', reason], ['［やめる］', button(dialog, 'やめる')], [`［${action}］`, button(dialog, action)]] as const) {
    expect.soft(await hiddenBecause(target), `${at}：${name}の全部が見えない`).toBeNull()
  }
}

test('#1492・HZ-110：取り消し・服用終了の応答だけが切れたら、1366×660 で窓の入力は読むだけになり、わけとボタンが見える。送り直すと、1回目の内容で1回だけ記録されている', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareLongPatient(clerk.page)
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  const m = doctor.page
  await startExamination(m, v)
  await addDrug(m, v, '架空の薬あ')
  await addDrug(m, v, '架空の薬い')
  await addDrug(m, v, '架空の薬う')
  await addDrug(m, v, '架空の薬え')
  await m.setViewportSize({ width: 1366, height: 660 })
  await openExam(m, v)
  await reference(m).getByRole('tab', { name: /^病名・既往歴/ }).click()
  const row = (name: string) => history(m).getByRole('listitem').filter({ hasText: name })

  for (const c of [
    { drug: '架空の薬あ', open: '服用終了にする', title: /^他院の薬を服用終了にする：/, label: /^服用終了の時期/, sent: '2026年11月', path: /\/discontinuation$/, key: 'endedPeriod', done: '服用終了にしました。', after: () => expect(row('架空の薬あ')).toContainText('終了の時期：2026年11月') },
    { drug: '架空の薬い', open: '取り消す', title: /の記録を取り消す：/, label: /^取り消す理由/, sent: '架空の書き誤りのため', path: /\/retraction$/, key: 'reason', done: '取り消しました。', after: () => expect(row('架空の薬い')).toHaveCount(0) },
  ]) {
    await test.step(c.open, async () => {
      const seen = await cutFirst(m, c.path)
      await button(row(c.drug), c.open).click()
      const dialog = m.getByRole('dialog', { name: c.title })
      const field = dialog.getByLabel(c.label)
      await field.fill(c.sent)
      await button(dialog, c.open).click()
      await expect(dialog).toContainText('記録できたかどうか分かりません')
      await expectLockedAndSeen(dialog, field, c.sent, c.open, c.open)
      await button(dialog, c.open).click()
      await expect(dialog).toHaveCount(0)
      await expect(history(m)).toContainText(c.done)
      // 読み直した一覧で行が組み替わるので、次の行を押す前に待つ
      await c.after()
      await pause(m)
      expect(seen.statuses, '1回目で記録され（201）、2回目は記録を足さずに 200 を返す').toEqual([201, 200])
      expect(seen.bodies[1], '同じ内容で送り直す').toEqual(seen.bodies[0])
      expect(seen.bodies[0]![c.key]).toBe(c.sent)
      await m.unrouteAll({ behavior: 'wait' })
    })
  }

  await test.step('サーバーに届いていなかったときは、窓を閉じて開き直しても書き換えられず、送り直せば記録される', async () => {
    const seen = await cutFirst(m, /\/retraction$/, 'lost')
    const dialog = m.getByRole('dialog', { name: /の記録を取り消す：/ })
    const field = dialog.getByLabel(/^取り消す理由/)
    await button(row('架空の薬う'), '取り消す').click()
    await field.fill('架空の届かない理由')
    await button(dialog, '取り消す').click()
    await expect(dialog).toContainText('記録できたかどうか分かりません')
    await button(dialog, 'やめる').click()
    await expect(dialog).toHaveCount(0)
    await pause(m)
    await button(row('架空の薬う'), '取り消す').click()
    await expectLockedAndSeen(dialog, field, '架空の届かない理由', '取り消す', '開き直し')
    await button(dialog, '取り消す').click()
    await expect(dialog).toHaveCount(0)
    await expect(row('架空の薬う')).toHaveCount(0)
    await pause(m)
    expect(seen.bodies[1]).toEqual(seen.bodies[0])
    await m.unrouteAll({ behavior: 'wait' })
  })

  await test.step('届いていたときに窓を閉じると、送った内容を知らせ、受付一覧へ移る前に確かめる', async () => {
    await cutFirst(m, /\/discontinuation$/)
    const dialog = m.getByRole('dialog', { name: /^他院の薬を服用終了にする：/ })
    await button(row('架空の薬え'), '服用終了にする').click()
    await dialog.getByLabel(/^服用終了の時期/).fill('2026年10月')
    await button(dialog, '服用終了にする').click()
    await expect(dialog).toContainText('記録できたかどうか分かりません')
    await button(dialog, 'やめる').click()
    await expect(history(m)).toContainText('送った内容：終了の時期 2026年10月')
    await expect(row('架空の薬え')).toContainText('終了の時期：2026年10月')
    await button(nav(m), '受付一覧').click()
    await expect(leaving(m)).toContainText('書いていた内容の知らせが残っています')
    await button(leaving(m), 'この画面に残る').click()
  })
  const all = (await apiOk(m, 'GET', `${base(v)}?include=history`)) as Json
  expect(JSON.stringify(all).split('架空の書き誤りのため').length - 1, '取り消しの理由は、履歴に1回だけ残る').toBe(1)
  await doctor.close()
})

test('#1492・HZ-110：直している既往歴がほかの職員に取り消され、知らせが別のタブの後ろに出ても、受付一覧へ移る前に確かめが出て、残れば中身を読める', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareLongPatient(clerk.page)
  await clerk.close()
  const nurse = await staffPage(browser, 'dev-nurse')
  const doctor = await staffPage(browser, 'dev-doctor')
  const m = doctor.page
  await startExamination(m, v)
  const made = await addDisease(m, v, '架空の既往')
  await openExam(m, v)
  await reference(m).getByRole('tab', { name: /^病名・既往歴/ }).click()
  await button(history(m).getByRole('listitem').filter({ hasText: '架空の既往' }), '直す').click()
  await history(m).getByLabel('補足').fill('架空の書きかけの補足')
  await reference(m).getByRole('tab', { name: '本日と前回' }).click()
  await expect(history(m)).toBeHidden()

  await apiOk(nurse.page, 'POST', `${base(v)}/entries/${String(made.entryId)}/retraction`, { patientId: v.patientId, expectedVersionId: made.versionId, reason: '架空の書き誤り' })
  await nurse.close()
  // 60秒ごとの自動の読み直しを待つ（隠れたタブの中なので、役割ではなく文で探す）
  const notice = m.getByText(/「架空の既往」を直している間に、この記録が取り消されました/)
  await expect(notice).toHaveCount(1, { timeout: 90_000 })
  await expect(notice).toBeHidden()

  await button(nav(m), '受付一覧').click()
  await expect(leaving(m)).toContainText('書いていた内容の知らせが残っています')
  await button(leaving(m), 'この画面に残る').click()
  await reference(m).getByRole('tab', { name: /^病名・既往歴/ }).click()
  await expect(notice).toBeVisible()
  await expect(notice).toContainText('架空の書きかけの補足')

  await test.step('知らせを閉じれば、確かめなしで移れる', async () => {
    await button(history(m), 'この知らせを閉じる').click()
    await button(nav(m), '受付一覧').click()
    await expect(m.getByRole('heading', { name: '受付一覧', exact: true })).toBeVisible()
  })
  await doctor.close()
})
