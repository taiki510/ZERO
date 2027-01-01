// #1484（HZ-002・HZ-537。リスクA）の実装者の通し試験：打ち直した後に残った・遅れて届いた古い結果に、操作が当たらない。
// 画面の試験（retypedLink・retypedLabTest）では測れない、本物のキー入力・フォーカス・一覧の下のボタンの位置を、本物のブラウザで確かめる。
// 応答は本物のサーバーのもので、届くのだけを遅らせる。架空の患者だけを使う。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiOk, button, hiddenBecause, openExam, openPatient, orders, prepareVisit, sameDay, staffPage, startExamination, uniqueKana, type Json } from './support/nutrition.ts'

/** url の応答を、hold の間だけ届けない。release で届ける。 */
async function delayed(page: Page, url: string | RegExp): Promise<{ hold: () => void; release: () => void }> {
  let held: Promise<void> | undefined
  let open: () => void = () => undefined
  await page.route(url, async (route) => {
    const wait = held
    const response = await route.fetch()
    await wait
    await route.fulfill({ response })
  })
  return {
    hold: () => {
      held = new Promise<void>((r) => (open = r))
    },
    release: () => {
      open()
      held = undefined
    },
  }
}
/** 欄の文字を、全部選んで打ち直す（1字ずつ）。 */
async function retype(page: Page, value: string): Promise<void> {
  await page.keyboard.press('ControlOrMeta+a')
  await page.keyboard.type(value)
}

test('#1484・HZ-002・REQ-209-1：同一人物の疑いの印の窓で、相手の応答を待つ間に別の番号へ打ち直すと、前の番号の患者が届いても相手に出ず、印を付けられない。表示し直した患者にだけ印が付く', async ({ page, browser }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const c = clerk.page
  const kana = uniqueKana()
  const opened = await prepareVisit(c, '架空 試験', '1980-01-01', kana)
  const before = await prepareVisit(c, '架空 前試', '1980-01-02', kana)
  const after = await prepareVisit(c, '架空 後試', '1980-01-03', kana)
  await openPatient(c, opened)
  const lookup = await delayed(c, '**/api/patients/search')
  await button(c, '同一人物の疑いの印を付ける').click()
  const dialog = c.getByRole('dialog', { name: '同一人物の疑いの印を付ける' })
  await dialog.getByLabel('理由*').fill('架空の理由')
  const field = dialog.getByLabel('相手の患者ID')
  await field.click()
  await c.keyboard.type(before.number)
  lookup.hold()
  const asked = c.waitForRequest('**/api/patients/search')
  const answered = c.waitForResponse('**/api/patients/search')
  await c.keyboard.press('Enter')
  await asked
  await retype(c, after.number)
  lookup.release()
  await (await answered).finished()
  await c.waitForTimeout(300) // 届いた応答が画面に当たるのを待つ（出ないことを見るため、待つ相手がない）
  await expect(dialog.getByRole('table')).toHaveCount(0)
  await expect(button(dialog, '印を付ける')).toBeDisabled()
  await expect(dialog.getByText('相手の患者IDを入れて［表示する］を押すと、印を付けられます。')).toBeVisible()
  await expect(field).toBeFocused()
  await expect(field).toHaveValue(after.number)

  await c.keyboard.press('Enter')
  await expect(dialog.getByRole('table')).toContainText(after.number)
  await expect(dialog.getByRole('table')).not.toContainText(before.number)
  await button(dialog, '印を付ける').click()
  await expect(c.getByText(`同一人物の疑いの印を付けました（相手：患者ID ${after.number}）。`)).toBeVisible()
  const linksOf = async (patientId: string) => ((await apiOk(c, 'GET', `/api/patients/${patientId}`)).identityLinks as Json[]).length
  expect([await linksOf(before.patientId), await linksOf(after.patientId)], '印の数（前の番号の患者・打ち直した番号の患者）').toEqual([0, 1])
  await clerk.close()
})

test('#1484・HZ-537・REQ-410：検査を足す欄で文字を打ち直すと、次の候補が届くまで「探しています…」だけが出て、Enter・↓・前の候補のあった所の押しで何も入らず、下の操作は動かない。届いた候補は選べて、保存されるのもその検査だけ', async ({ page, browser }) => {
  await sameDay(page, 150_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 検査試', '1970-02-03', uniqueKana())
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  const d = doctor.page
  await startExamination(d, visit)
  const master = (await apiOk(d, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { code: string; name: string }[]
  const [first, second] = master
  expect(second, '架空の検査マスタに2つの検査がない').toBeDefined()
  await openExam(d, visit)
  await orders(d).getByRole('tab', { name: /^検査(（|$)/ }).click()
  const panel = orders(d).getByRole('tabpanel')
  await button(panel, '新しい検査の指示を書く').click()
  const search = await delayed(d, /\/api\/order-masters\/lab-tests\?/)
  const box = panel.getByRole('combobox', { name: '検査を足す' })
  // 続けて打てるように、フォーカスは新しい下書きの欄にある（lab-orders-ui.md 2.2）
  await expect(box).toBeFocused()
  const below = panel.getByRole('radio', { name: '当日' })
  const checked = () => panel.locator('input[type="radio"]:checked').count()
  /** 検査を足す欄から、下の操作（検査の日の選択）までの距離。面が送られても変わらない。 */
  const distance = async () => (await below.boundingBox())!.y - (await box.boundingBox())!.y

  for (const size of [{ width: 1366, height: 768 }, { width: 1920, height: 1080 }]) {
    const at = `${size.width}×${size.height}`
    await d.setViewportSize(size)
    await box.click()
    await retype(d, first.code)
    const old = panel.getByRole('option', { name: new RegExp(first.code) })
    await expect(old).toBeVisible()
    await old.scrollIntoViewIfNeeded() // 1366×768 では、候補が面の下に隠れている
    const distanceBefore = await distance()

    search.hold()
    await retype(d, second.code)
    await expect(panel.getByRole('listbox')).toHaveText('探しています…')
    expect(await distance(), `${at}：待つ間に、下の操作が動いた`).toBeCloseTo(distanceBefore, 0)
    const waiting = panel.getByRole('listbox')
    expect(await hiddenBecause(waiting), `${at}：待つ間の一覧が見えていない`).toBeNull()
    await d.keyboard.press('Enter')
    await d.keyboard.press('ArrowDown')
    await d.keyboard.press('Enter')
    await waiting.click({ position: { x: 40, y: 12 } })
    await expect(panel.getByRole('cell', { name: '検査はまだ入っていません' }), `${at}：前の文字の検査が入った`).toBeVisible()
    expect(await checked(), `${at}：前の候補のあった所の押しが、下の選択に当たった`).toBe(0)
    await box.click()
    search.release()
    await expect(panel.getByRole('option')).toHaveCount(1)
    await expect(panel.getByRole('option')).toContainText(second.code)
    await d.keyboard.press('Enter')
    await expect(panel.getByRole('cell', { name: second.code, exact: true })).toBeVisible()
    await expect(box).toHaveValue('')
    await expect(box).toBeFocused()
    if (size.width === 1366) await button(panel, '行を消す').click()
  }
  await button(panel, '下書きを保存する').click()
  await expect(panel.getByText(/^保存しました（/)).toBeVisible()
  const drafts = (await apiOk(d, 'GET', `/api/encounters/${visit.encounterId}/lab-orders`)).myDrafts as { items: { code: string }[] }[]
  expect(drafts.map((x) => x.items.map((i) => i.code))).toEqual([[second.code]])
  await doctor.close()
})
