// #1464 の画面の通し試験（開発担当）。検査の指示の確定へ進む準備で、別の画面の保存に気づいたら、窓を開かずに止め、その内容を上書きしない（HZ-186）。
// 知らせが本物のブラウザの配置で読めること（UI-6-9）もここで見る。細かい分かれは web/src/labOrders/labConfirmWait.acceptance.test.tsx。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-confirm-conflict
import type { Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { layoutSettled } from './support/layout.ts'
import { apiOk, openExam, orders, own, prepareVisit, sameDay, staffPage, startExamination, uniqueKana, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { unseen } from './support/visible.ts'

const pane = (page: Page) => orders(page).getByRole('tabpanel')
const radio = (page: Page, name: string) => pane(page).getByRole('radio', { name, exact: true })
const press = (page: Page, name: string) => pane(page).getByRole('button', { name, exact: true }).click()

async function openLab(page: Page, visit: Visit): Promise<void> {
  await openExam(page, visit)
  await orders(page).getByRole('tab', { name: /^検査（/ }).click()
  await expect(radio(page, '当日')).toBeChecked()
}

for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
  test(`HZ-186・UI-6-9 ${size.width}×${size.height}：同じ医師の別の画面で検査の日を替えて保存した。書きかけのない画面で確定へ進むと、窓を開かずに止まり、知らせの全文が見え、別の画面の内容が残る。切り替えると、その内容から続けて確定できる`, async ({ browser, page: timer }) => {
    await sameDay(timer, 180_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareVisit(clerk.page, '架空 春子', '1958-03-14', uniqueKana(9))
    await clerk.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    await startExamination(page, visit)
    const tests = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { code: string; releaseId: string }[]
    const lab = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: visit.patientId })
    await apiOk(page, 'PUT', `/api/lab-orders/${String(lab.labOrderId)}/draft`, { ...own(visit), expectedRevision: lab.revision, timing: 'same_day', destination: 'outside', items: [{ itemNo: 1, testReleaseId: tests[0]!.releaseId, testCode: tests[0]!.code }] })
    const orderNow = () => apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/lab-orders`)

    // 同じ医師が、同じ受付を2つの画面で開く
    await page.setViewportSize(size)
    await openLab(page, visit)
    const other = await page.context().newPage()
    await other.goto('/')
    await openLab(other, visit)
    await radio(other, '次回の受診時').check()
    await press(other, '下書きを保存する')
    await expect(pane(other).getByText(/^保存しました（/)).toBeVisible()
    await other.close()

    await press(page, '内容を確かめて確定する')
    const notice = pane(page).getByRole('alert')
    await expect(notice).toHaveText(/この下書きは、別の画面で保存されています（\d+:\d+）。［保存されている内容に切り替える］で読み直してください。$/)
    await layoutSettled(page)
    expect(await unseen(pane(page), /この下書きは、別の画面で保存されています.*読み直してください。/)).toBeNull()
    await expect(page.locator(':focus').getByRole('alert')).toHaveCount(1)
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(radio(page, '当日')).toBeChecked()
    await expect(radio(page, '院内')).toBeDisabled()
    if (size.height === 768) await snap(page, 'stopped')
    expect((await orderNow()).myDrafts).toMatchObject([{ timing: 'next_visit', destination: 'outside' }])

    await press(page, '保存されている内容に切り替える')
    await expect(radio(page, '次回の受診時')).toBeChecked()
    await radio(page, '院内').check()
    await press(page, '内容を確かめて確定する')
    const dialog = page.getByRole('dialog', { name: '検査の指示を確定する' })
    await expect(dialog).toContainText('次回の受診時')
    await expect(dialog).toContainText('院内')
    await dialog.getByRole('button', { name: '確定する', exact: true }).click()
    await expect(pane(page).getByText(/検査の指示を確定しました/)).toBeVisible()
    expect(await orderNow()).toMatchObject({ myDrafts: [], finalized: [{ timing: 'next_visit', destination: 'inside' }] })
    await close()
  })
}
