// #1386 受入条件1・HZ-110（UI-5-4・UI-5-6）の通し試験：離れる前の確かめが2つ続けて出るとき、1つ目への続けての押しが、読まれないまま2つ目に当たっても入力を捨てない。
// 窓の幅は文の長さで変わり、ボタンの位置もずれる。jsdom では位置が分からず、短い氏名では2回目の押しが外れて守りがなくても通るので、
// 長い氏名の患者で、2回目の押しが2つ目の窓の同じボタンに当たっていることも確かめる（PR #1489 の動作確認 M1）。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e leave-twice。
import type { Page } from '@playwright/test'
import { button, nav, openExam, prepareVisit, sameDay, staffPage, startExamination, uniqueKana } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'

const disease = '架空の書きかけの病名'
const complaint = '架空の書きかけの訴え'
// 1つ目は、診察の記録を保存できたか分からない（500）ときの名前（#1521）。2つ目より短いので、押す位置のずれも確かめに入る
const firstName = 'このまま移る'
const leaveName = '入力を捨てて移る'
const dialog = (page: Page) => page.getByRole('dialog', { name: '画面を移る前に確かめてください' })
const history = (page: Page) => page.getByRole('region', { name: /^既往歴・他院の処方薬/ })
const boxes = (page: Page) => [page.getByLabel('S（患者の訴え）'), history(page).getByRole('textbox', { name: /^病名/ })] as const

/** 左の列で受付一覧へ移ろうとして、1つ目の確かめ（診察の下書き）を出す。 */
async function askFirst(page: Page): Promise<void> {
  await button(nav(page), '受付一覧').click()
  await expect(dialog(page)).toBeVisible()
  await expect(dialog(page)).not.toContainText('既往歴・他院の処方薬')
}
/** 2つ目の確かめ（既往歴の書きかけ）が残り、最初のフォーカスが［この画面に残る］にあり、入力も残っている。 */
async function expectSecondStays(page: Page, how: string): Promise<void> {
  await expect(dialog(page), `${how}：2つ目の確かめが残っていない`).toContainText('既往歴・他院の処方薬に、記録していない入力があります')
  await expect(button(dialog(page), 'この画面に残る'), `${how}：フォーカス`).toBeFocused()
  const [s, name] = boxes(page)
  await expect(s, how).toHaveValue(complaint)
  await expect(name, how).toHaveValue(disease)
}

test('#1386 受入条件1・HZ-110：長い氏名の患者で、1つ目の確かめの［このまま移る］を続けて2回押しても（マウスの中央・右寄り、Enter）、2つ目の確かめと入力が残る。間を置いて押し直せば移れる', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 長名前春子左衛門尉子', '1958-03-14', uniqueKana())
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  const m = doctor.page
  await m.setViewportSize({ width: 1366, height: 768 })
  await startExamination(m, v)
  await openExam(m, v)
  await m.route((url) => /^\/api\/(records|encounters\/[^/]+\/records)(\/|$)/.test(url.pathname), (route) => (route.request().method() === 'GET' ? route.fallback() : route.fulfill({ status: 500, contentType: 'application/json', body: '{}' })))
  await m.getByRole('region', { name: '参照' }).getByRole('tab', { name: /^病名・既往歴/ }).click()
  await button(history(m), '＋既往を記録する').click()
  const [s, name] = boxes(m)
  await name.fill(disease)
  await s.fill(complaint)

  for (const size of [{ width: 1366, height: 768 }, { width: 1920, height: 1080 }]) {
    await m.setViewportSize(size)
    for (const [where, across] of [['中央', 0.5], ['右寄り', 0.85]] as const) {
      const how = `${size.width}×${size.height} マウス2回（${where}）`
      await test.step(how, async () => {
        await askFirst(m)
        const at = (await button(dialog(m), firstName).boundingBox())!
        const [x, y] = [at.x + at.width * across, at.y + at.height / 2]
        await m.mouse.click(x, y)
        await m.waitForTimeout(200)
        // この押しが2つ目の窓の同じボタンに当たることを確かめておく（外れていれば、守りがなくても残る）
        const hit = await m.evaluate(([px, py]) => document.elementFromPoint(px!, py!)?.closest('button')?.textContent ?? null, [x, y])
        expect(hit, `${how}：2回目の押しが、2つ目の窓のボタンに当たっていない`).toBe(leaveName)
        await m.mouse.click(x, y, { clickCount: 1 })
        await expectSecondStays(m, how)
        await button(dialog(m), 'この画面に残る').click()
        await expect(dialog(m)).toHaveCount(0)
      })
    }
    const how = `${size.width}×${size.height} Enter 2回`
    await test.step(how, async () => {
      await askFirst(m)
      await button(dialog(m), firstName).focus()
      await m.keyboard.press('Enter')
      await m.waitForTimeout(300)
      await m.keyboard.press('Enter')
      await expectSecondStays(m, how)
      await button(dialog(m), 'この画面に残る').click()
      await expect(dialog(m)).toHaveCount(0)
    })
  }

  await test.step('間を置いて押し直すと、2つ目にも答えて移れる', async () => {
    await askFirst(m)
    await button(dialog(m), firstName).click()
    await expect(dialog(m)).toContainText('既往歴・他院の処方薬')
    await m.waitForTimeout(1_200)
    await button(dialog(m), leaveName).click()
    await expect(m.getByRole('heading', { name: '受付一覧', exact: true })).toBeVisible()
    await expect(dialog(m)).toHaveCount(0)
  })
  await doctor.close()
})
