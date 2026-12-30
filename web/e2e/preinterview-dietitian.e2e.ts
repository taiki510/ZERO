// #531（管理栄養士が画面P に入る入口）の通し試験（実装者）：V-PI-17（docs/specs/preinterview.md 15.2・15.13）。
// 本物のサーバーとブラウザで確かめる：管理栄養士が栄養指導の一覧の行から本日の受付の予診に入り、身長・体重を記録できる。受付の状態は進まない（8節）。
// 同じ読みの別の患者を続けて開いても、それぞれの受付に書く（HZ-006・HZ-131）。1366×660 で、欄とボタンが送らずに見える。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e preinterview-dietitian
import type { Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { expect, test } from './support/test.ts'
import { apiOk, button, expectText, finalizeRequest, main, nav, openRequest, prepareVisit, sameDay, short, staffPage, uniqueKana, type Visit } from './support/nutrition.ts'

type Row = { interview: string | null; measurements: { standardKind: string | null; value: string; unit: string }[] }
const rowsOf = async (staff: Page, v: Visit) => (await apiOk(staff, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as Row[]
const valuesOf = (rows: Row[]) => rows.map((r) => [r.interview, ...r.measurements.map((m) => `${m.standardKind} ${m.value}${m.unit}`)])

/** 依頼の画面から、左の列の［予診］で、その患者の予診を開く。 */
async function openPreinterview(dietitian: Page, v: Visit): Promise<void> {
  await openRequest(dietitian, v)
  await button(nav(dietitian), '予診').click()
  await expect(dietitian.getByRole('heading', { name: new RegExp(`^予診\\s*対象：患者ID\\s*${v.number}`) })).toBeVisible()
}

test('V-PI-17（HZ-006・HZ-131）：管理栄養士が、栄養指導の一覧の行から本日の受付の予診に身長・体重を記録できる。続けて同じ読みの別の患者を開いても、それぞれの受付に書き、受付は「受付済み」のまま', async ({ browser, page: clock }) => {
  await sameDay(clock, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  try {
    const kana = uniqueKana()
    const first = await prepareVisit(clerk.page, '架空 長名前花子左衛門尉子', '1957-02-03', kana)
    const second = await prepareVisit(clerk.page, '架空 長名前春子左衛門尉子', '1958-03-14', kana)
    for (const v of [first, second]) await finalizeRequest(doctor.page, v, short(v.number))

    const page = dietitian.page
    await page.setViewportSize({ width: 1366, height: 660 })
    await openPreinterview(page, first)
    const form = page.getByRole('form', { name: '予診を記録する' })
    await expect(form.locator('input, textarea')).toHaveCount(4) // 身長・体重・測った日・時刻
    for (const item of [form.getByLabel(/^身長/), form.getByLabel(/^体重/), form.getByLabel('測った日', { exact: true }), form.getByLabel('時刻', { exact: true }), button(page, '予診を記録する')]) await expect(item).toBeInViewport({ ratio: 0.99 })
    await expectText(page, '身長・体重のほかの値と聞き取りは、この画面では扱いません。')
    await snap(page, 'dietitian-preinterview')
    await form.getByLabel(/^身長/).fill('158.2')
    await form.getByLabel(/^体重/).fill('58.4')
    await button(page, '予診を記録する').click()
    await expectText(page, '予診を記録しました。受付の状態：受付済み')

    await button(main(page), '栄養指導の一覧に戻る').click()
    await openPreinterview(page, second)
    await expectText(page, 'この受付に、身長・体重の記録はまだありません。')
    await form.getByLabel(/^体重/).fill('71.2')
    await button(page, '予診を記録する').click()
    await expectText(page, '予診を記録しました。受付の状態：受付済み')

    // 保存された中身は、絞られずに全部を読む医師で照らす（管理栄養士の読みには聞き取りの項目がない。8節）
    expect(valuesOf(await rowsOf(doctor.page, first))).toEqual([[null, 'body_height 158.2cm', 'body_weight 58.4kg']])
    expect(valuesOf(await rowsOf(doctor.page, second))).toEqual([[null, 'body_weight 71.2kg']])
    for (const v of [first, second]) expect((await apiOk(clerk.page, 'GET', `/api/encounters/${v.encounterId}`)).status).toBe('accepted')
  } finally {
    await dietitian.close()
    await doctor.close()
    await clerk.close()
  }
})
