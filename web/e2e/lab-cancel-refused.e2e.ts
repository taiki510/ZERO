// #821 (3)・HZ-503・UI-6-9：検査の指示が別のタブで先に取消されていたとき、断りの知らせが、面を手で送らなくても見える（PR #1587 の動作確認の再確認の「既存の問題1」）。
// 見えないと、取消せなかったと思い、「検査の指示1」に繰り上がった残りの指示を続けて取消しうる。開発担当が書いた。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-cancel-refused
import { layoutSettled } from './support/layout.ts'
import { apiOk, button, openExam, orders, own, prepareVisit, sameDay, staffPage, startExamination, uniqueKana, type Json } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }])
  test(`#821・HZ-503（${size.width}×${size.height}）：確定した検査の指示が2件あり、下まで送って1件目を取消そうとしたら、別のタブで先に取消されていた：「既に取消されています」の全文が見え、フォーカスは知らせにある。残りの1件は取消されない`, async ({ browser, page: timer }) => {
    await sameDay(timer, 120_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareVisit(clerk.page, '架空 先取花子', '1958-03-14', uniqueKana())
    await clerk.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    await page.setViewportSize(size)
    await startExamination(page, visit)
    const tests = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { code: string; releaseId: string }[]
    for (const t of tests.slice(0, 2)) {
      const made = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: visit.patientId })
      const path = `/api/lab-orders/${String(made.labOrderId)}`
      const saved = await apiOk(page, 'PUT', `${path}/draft`, { ...own(visit), expectedRevision: made.revision, timing: 'same_day', destination: 'outside', items: [{ itemNo: 1, testReleaseId: t.releaseId, testCode: t.code }] })
      await apiOk(page, 'POST', `${path}/finalize`, { requestId: crypto.randomUUID(), ...own(visit), expectedRevision: saved.revision })
    }
    await openExam(page, visit)
    await orders(page).getByRole('tab', { name: /^検査（/ }).click()
    const pane = orders(page).getByRole('tabpanel')
    const cancels = pane.getByRole('article', { name: /^確定した検査の指示/ }).getByRole('button', { name: '取消にする', exact: true })
    await expect(cancels).toHaveCount(2)
    await cancels.first().click()
    const dialog = page.getByRole('dialog', { name: '検査の指示を取消にする' })
    await dialog.getByRole('radio', { name: /^その他/ }).check()
    await dialog.getByRole('textbox', { name: /^取消の理由/ }).fill('架空の理由')

    // 別のタブで、同じ指示が先に取消された
    const listed = () => apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/lab-orders`)
    const first = ((await listed()).finalized as Json[])[0]!
    await apiOk(page, 'POST', `/api/lab-orders/${String(first.labOrderId)}/cancel`, { requestId: crypto.randomUUID(), ...own(visit), expectedVersionId: first.versionId, cause: 'other', reason: '架空の別のタブの理由' })
    await pane.evaluate((el) => (el.scrollTop = el.scrollHeight))
    await button(dialog, '取消にする').click()

    await expect(dialog).toHaveCount(0)
    await expect(cancels, '一覧の読み直しまで済んだ').toHaveCount(1)
    await layoutSettled(page)
    const text = 'この検査の指示は、既に取消されています。'
    await expect(pane.locator(':focus')).toContainText(text)
    expect(await unseen(pane, text)).toBeNull()
    expect((await listed()).finalized).toHaveLength(1)
    expect(await hiddenBecause(pane.locator(':focus'))).toBeNull()
    await close()
  })
