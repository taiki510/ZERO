// #821 の (2)（リスクA）：検査と病名の面の入力欄の大きさを、本物のブラウザで測る（PR #1587 の画面の確認 U1）。開発担当が書いた。
//   「転帰」「訂正の理由」「セットから足す」「取消の理由」が、押せる高さ（28px 以上。VD-4-3）・16px の文字（VD-3-2）で、理由の2つは置いた枠の幅いっぱい。
// 共通の部品を使っていることと、名前・条件の文は画面の試験（formFields.impl・labFields.impl）が見る。架空の患者・架空の病名だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-disease-fields
import type { Locator, Page } from '@playwright/test'
import { loginByScreen } from './support/devApp.ts'
import { layoutSettled } from './support/layout.ts'
import { apiOk, button, openExam, orders, own, prepareVisit, sameDay, startExamination, uniqueKana } from './support/nutrition.ts'
import { logout } from './support/prescriptionSlips.ts'
import { expect, test } from './support/test.ts'

const pane = (page: Page) => orders(page).getByRole('tabpanel')
/** 欄の高さ・文字の大きさと、欄の右の端から、欄を置いた枠（親の中身の幅）の右の端までの空き。 */
const measure = async (field: Locator, frame: Locator) =>
  field.evaluate((el, box) => {
    const style = getComputedStyle(box!)
    const right = box!.getBoundingClientRect().left + box!.clientLeft + box!.clientWidth - parseFloat(style.paddingRight)
    const r = el.getBoundingClientRect()
    return { height: Math.round(r.height), font: getComputedStyle(el).fontSize, room: Math.round(right - r.right) }
  }, await frame.elementHandle())

for (const size of [{ width: 1366, height: 660 }, { width: 1920, height: 1080 }])
  test(`#821(2)・VD-4-3・VD-3-2（${size.width}×${size.height}）：「転帰」「訂正の理由」「セットから足す」「取消の理由」の欄は高さ28px以上・文字16px。理由の2つは幅いっぱいで、長い名前のセットがあっても面は横にはみ出さない`, async ({ page }) => {
    await page.setViewportSize(size)
    await page.goto('/')
    await sameDay(page, 240000)
    await loginByScreen(page, 'dev-clerk')
    const v = await prepareVisit(page, '試験 桃子', '1959-09-09', uniqueKana(6))
    await logout(page)
    await loginByScreen(page, 'dev-doctor')
    await startExamination(page, v)
    await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/diseases`, {
      requestId: crypto.randomUUID(), patientId: v.patientId,
      disease: { name: { coded: false, text: '架空の病名' }, modifiers: [], startedOn: '2026-01-01', suspected: false, primary: false, outcome: { kind: 'none' } },
    })
    const tests = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=5')).items as { code: string; releaseId: string }[]
    const content = { timing: 'same_day', destination: 'outside', items: [{ itemNo: 1, testReleaseId: tests[0]!.releaseId, testCode: tests[0]!.code }] }
    for (const finalize of [true, false]) {
      const made = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: v.patientId })
      const path = `/api/lab-orders/${String(made.labOrderId)}`
      const drafted = await apiOk(page, 'PUT', `${path}/draft`, { ...own(v), expectedRevision: made.revision, ...content })
      if (finalize) await apiOk(page, 'POST', `${path}/finalize`, { requestId: crypto.randomUUID(), ...own(v), expectedRevision: drafted.revision })
    }
    // 架空のデータにはセットがないので、一覧の応答だけを作る（形は GET /api/lab-sets）
    await page.route('**/api/lab-sets*', (route) =>
      route.fulfill({ json: { sets: [{ setId: crypto.randomUUID(), name: '架空の長い名前のセット'.repeat(6), items: [{ code: 'ZL0001', releaseId: tests[0]!.releaseId, name: '架空の検査', specimen: 'blood', availability: 'ok' }] }] } }),
    )
    const expectField = async (name: string, field: Locator, frame: Locator, fill = false) => {
      await field.scrollIntoViewIfNeeded()
      await layoutSettled(page)
      const m = await measure(field, frame)
      expect.soft(m.height, `${name}の高さ`).toBeGreaterThanOrEqual(28)
      expect.soft(m.font, `${name}の文字`).toBe('16px')
      expect.soft(m.room, `${name}の右のはみ出し`).toBeGreaterThanOrEqual(-1)
      if (fill) expect.soft(m.room, `${name}の右の空き`).toBeLessThanOrEqual(1)
    }

    await openExam(page, v)
    await orders(page).getByRole('tab', { name: /^検査（/ }).click()
    await expectField('セットから足す', pane(page).getByRole('combobox', { name: 'セットから足す' }), pane(page))
    expect.soft(await pane(page).evaluate((el) => el.scrollWidth - el.clientWidth), '検査の面の横のはみ出し').toBeLessThanOrEqual(1)
    await button(pane(page).getByRole('article', { name: /^確定した検査の指示/ }), '取消にする').click()
    const dialog = page.getByRole('dialog')
    await expectField('取消の理由', dialog.getByRole('textbox', { name: /^取消の理由/ }), dialog.getByRole('region', { name: '取消する検査の指示の内容' }), true)
    await button(dialog, 'やめる').click()

    await orders(page).getByRole('tab', { name: /^病名/ }).click()
    await pane(page).getByRole('row').filter({ hasText: '架空の病名' }).getByRole('button', { name: '訂正する' }).click()
    const form = pane(page).getByRole('region', { name: /^病名を訂正する/ })
    await expectField('転帰', form.getByRole('combobox', { name: '転帰' }), form)
    await expectField('訂正の理由', form.getByRole('textbox', { name: '訂正の理由' }), form, true)
    expect.soft(await pane(page).evaluate((el) => el.scrollWidth - el.clientWidth), '病名の面の横のはみ出し').toBeLessThanOrEqual(1)
  })
