// #1521（リスクA）の実装者の通し試験：頼んだ操作（破棄・［状態を戻す］）をしていないことの知らせが、押した直後に面の中に見えること（画面の設計16節。UI-6-9・HZ-110）。
// 文と、面を送る順番は画面の試験（web/src/records/examOutcomeUnknown.impl.test.tsx「…画面の設計16節」）が見る。ここでは、本物のブラウザで
// 文の全部の行が隠れずに見えることと、上の知らせと衝突の見比べの知らせが一緒に入ることだけを見る。
// 結果の分からない保存は、要求を本物のサーバーに届けて応答だけを 500 に替える（届かない場面は、届けずに 500 を返す）。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e exam-not-done-notice
import type { Page } from '@playwright/test'
import { layoutSettled } from './support/layout.ts'
import { apiOk, button, field, openExam, prepareVisit, sameDay, staffPage, startExamination, uniqueKana } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { unseen } from './support/visible.ts'

const pane = (page: Page) => page.getByRole('region', { name: '記録（SOAP）' })
const state = (page: Page) => page.locator('footer .save-state')
const saved = /^保存しました（\d\d:\d\d）$/
const draftUrl = '**/api/records/*/draft'
const lines = (name: string) => Array.from({ length: 12 }, (_, i) => `架空の${name}の${i + 1}行目`).join('\n')
/** 記録の面（と、それを包む送れる区画）を一番下まで送る。 */
const scrollToEnd = (page: Page) =>
  pane(page).evaluate((el) => {
    const scrolls = (e: Element) => /auto|scroll/.test(getComputedStyle(e).overflowY) && e.tagName !== 'TEXTAREA'
    for (const e of [el, ...el.querySelectorAll('*')]) if (scrolls(e)) e.scrollTop = e.scrollHeight
    for (let e = el.parentElement; e !== null; e = e.parentElement) if (scrolls(e)) e.scrollTop = e.scrollHeight
  })

// 部品（unseen）は空白を除いて比べる
const conflictNotice = /この下書きは、あなたが\d\d:\d\dに保存しています（結果を確かめられなかった、この画面の保存かもしれません）。2つを見比べて、残すほうを選んでください。/
const notReverted = '診察の記録を下書きとして保存できたか確かめられませんでした。入力は残っています。状態を戻していません。［下書きを保存する］を押し、保存できてから、もう一度［状態を戻す］を押してください。'
const notRevertedConflict = '状態を戻していません。下に並べた2つの内容から残すほうを選び、保存できてから、もう一度［状態を戻す］を押してください。'
const notDiscarded = '何も破棄していません。下に並べた2つの内容から残すほうを選んでから、もう一度［下書きを破棄する］を押してください。'

for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
  test(`#1521・HZ-110（${size.width}×${size.height}、長い文、面を下まで送った後）：保存が 500 の後の［状態を戻す］、届いていた保存と衝突した［状態を戻す］・［下書きを破棄する］のどれも、「していません」の知らせの全文が面の中に見える。衝突では見比べの知らせの全文も一緒に見える`, async ({ browser, page: timer }) => {
    await sameDay(timer, 180_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareVisit(clerk.page, '架空 長名前冬左衛門尉子', '1958-03-14', uniqueKana(9))
    await clerk.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    await startExamination(page, visit)
    await page.setViewportSize(size)
    await openExam(page, visit)
    const save = button(page, '下書きを保存する')
    for (const [letter, name] of [['S', '訴え'], ['O', '所見'], ['A', '評価'], ['P', '計画']] as const) await field(page, letter).fill(lines(name))
    await save.focus()
    await expect(state(page)).toHaveText(saved, { timeout: 15_000 })

    /** P を書き足し、その保存を 500 で終わらせる（reach：サーバーには届いた）。続けて面を下まで送る。 */
    const failSave = async (added: string, reach: boolean) => {
      await page.route(draftUrl, async (route) => {
        if (reach) await route.fetch()
        await route.fulfill({ status: 500, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:internal-error', title: 'x', status: 500 }) })
      })
      await field(page, 'P').fill(`${lines('計画')}\n${added}`)
      await save.focus()
      await expect(state(page)).toHaveText('保存できたか不明（上の知らせを見てください）', { timeout: 15_000 })
    }
    const seen = async (where: string, texts: readonly (string | RegExp)[]) => {
      await expect(pane(page).getByText(/していません。/).first()).toBeVisible({ timeout: 15_000 })
      if (texts.length > 1) await expect(button(page, 'この画面の入力で保存する')).toBeVisible()
      await layoutSettled(page)
      for (const text of texts) expect.soft(await unseen(pane(page), text), `${where}：${String(text)}`).toBeNull()
      expect(await page.evaluate(() => document.activeElement === document.body), `${where}：フォーカスが body`).toBe(false)
    }
    const revert = button(page, '状態を戻す')

    // 1. 保存が 500 のまま、面を下まで送って［状態を戻す］
    await failSave('届かない続き', false)
    await scrollToEnd(page)
    expect(await unseen(pane(page), '保存できたか確かめられませんでした。'), '押す前は、保存の知らせが面の上に隠れている').not.toBeNull()
    await revert.click()
    await seen('保存が 500 の後の［状態を戻す］', [notReverted])
    await page.unroute(draftUrl)
    await save.click()
    await expect(state(page)).toHaveText(saved, { timeout: 15_000 })

    // 2. サーバーには届いていた保存の後に［状態を戻す］：その前の保存が衝突する
    await failSave('届いた続き', true)
    await page.unroute(draftUrl)
    await scrollToEnd(page)
    await revert.click()
    await seen('衝突した［状態を戻す］', [notRevertedConflict, conflictNotice])
    await button(page, 'この画面の入力で保存する').click()
    await expect(state(page)).toHaveText(saved, { timeout: 15_000 })

    // 3. サーバーには届いていた保存の後に破棄する：破棄が 409 で断られる
    await failSave('破棄の前の続き', true)
    await scrollToEnd(page)
    const discarded = page.waitForResponse((r) => r.url().endsWith('/discard'))
    await button(page, '下書きを破棄する').click()
    const dialog = page.getByRole('dialog', { name: '下書きを破棄する' })
    await dialog.getByLabel(/破棄の理由/).fill('架空の理由：別の患者の内容を書いた')
    await dialog.getByRole('button', { name: '破棄する', exact: true }).click()
    expect((await discarded).status()).toBe(409)
    await seen('衝突した破棄', [notDiscarded, conflictNotice])
    await page.unroute(draftUrl)
    const after = (await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)) as unknown as { myDrafts: { plan: string }[] }
    expect(after.myDrafts, '下書きは破棄されていない').toMatchObject([{ plan: `${lines('計画')}\n破棄の前の続き` }])
    await close()
  })
}
