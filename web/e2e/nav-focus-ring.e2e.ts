// 左の行き先の列のフォーカスの印（UI-7-3）の通し試験（#1365。PR #1422 の画面の確認の U1）。
// 印は outline で描く。項目の外側に出すと、送る区画の端で切れて線1本になり、どちらの項目にいるかが読めない。
// 受入テスト（nav-columns.e2e.ts）は項目の箱が見えることだけを見るので、印の4辺はここで見る。
// 確かめないこと：医師以外の職種、縦のスクロールバーが幅を取る場合（ヘッドレスの Chromium は描かない）、印の色。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e nav-focus-ring
import type { Locator } from '@playwright/test'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { button, nav, openPatient, prepareVisit, sameDay, staffPage, uniqueKana } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'

/** フォーカスの印の4辺のうち、送る区画の見える範囲の外に出ている辺。印がなければそのこと。端数のため 1px までのずれは許す（印の太さは 3px）。 */
const cutSides = (item: Locator) =>
  item.evaluate((el) => {
    const style = getComputedStyle(el)
    if (style.outlineStyle === 'none' || parseFloat(style.outlineWidth) < 3) return ['印がない']
    const out = parseFloat(style.outlineOffset) + parseFloat(style.outlineWidth)
    const area = el.closest('[role="group"]')!
    const a = area.getBoundingClientRect()
    const top = a.top + area.clientTop
    const left = a.left + area.clientLeft
    const r = el.getBoundingClientRect()
    const beyond = { 上: top - (r.top - out), 下: r.bottom + out - (top + area.clientHeight), 左: left - (r.left - out), 右: r.right + out - (left + area.clientWidth) }
    return Object.entries(beyond).filter(([, px]) => px > 1).map(([side]) => side)
  })

test('#1365・UI-7-3（左の列だけ）：患者を開いた医師が Tab で左の列を移ると、1366×768 と 1366×660 で、2つの区画の最初と最後を含むどの項目でも、フォーカスの印の4辺が区画の中に見える', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const c = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(c.page, '架空 左列印子', '1959-08-07', uniqueKana())
  await c.close()
  const d = await staffPage(browser, 'dev-doctor')
  const p = d.page
  await openPatient(p, v)
  await expect(nav(p), '前提：左の列の件数が届いている').not.toContainText('読み込み中')
  for (const height of [768, 660]) {
    await resizeAndSettle(p, { width: 1366, height })
    const items = nav(p).getByRole('button')
    const names = (await items.allInnerTexts()).map((t) => t.trim())
    expect([names[0], names.at(-1)], '前提：業務の最初の項目から、患者の組の最後の項目まで').toEqual(['受付一覧', '結果への対応'])
    // キーボードで入ったときの印（:focus-visible）にするため、2番目の項目から Shift+Tab で戻って始める
    await items.nth(1).focus()
    await p.keyboard.press('Shift+Tab')
    const focused = p.locator('*:focus')
    for (const [i, name] of names.entries()) {
      if (i > 0) await p.keyboard.press('Tab')
      await expect(focused, `${height}：Tab ${i}回目のフォーカス`).toHaveText(name)
      await layoutSettled(p)
      expect.soft(await cutSides(focused), `${height}：［${name}］のフォーカスの印で、区画の端で切れた辺`).toEqual([])
    }
  }
  await expect(button(nav(p), '結果への対応'), '最後の項目まで届いた').toBeFocused()
  await d.close()
})
