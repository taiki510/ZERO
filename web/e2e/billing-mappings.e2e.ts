// #1641（会計連携の診療科・医師の対応づけ。管理者）の通し試験。患者・診療科はすべて架空。
//   - 足した診療科の受付は、対応がないので会計へ送れない → 管理者が画面で対応づける → 同じ受付が送れる（本物のサーバー・レセコンの模擬）
//   - 別の管理者が先に変えた（409）直後の2回目の Enter・2度押しは送らない。［もう一度読み込む］で読めたら見出しへ移る
//   - 1366×660 と 1920×1080 で、開いた欄の入力欄・注意の全文・［保存する］が手で送らずに一緒に見える
// 診療科は医療機関で1つの設定なので、足したものは終わりに「使わない」にする。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e billing-mappings
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { api, apiOk, button, nav, physicianRecord, prepareVisit, sameDay, soap, staffPage, startExamination, suffix, uniqueKana, type Staff, type Visit } from './support/nutrition.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

type Mappings = { departments: { departmentId: string; name: string; link: { receiptDepartmentCode: string } | null }[] }
const departmentRows = async (admin: Page) => ((await apiOk(admin, 'GET', '/api/billing/mappings')) as unknown as Mappings).departments
const departmentCode = async (admin: Page, departmentId: string) => (await departmentRows(admin)).find((d) => d.departmentId === departmentId)?.link?.receiptDepartmentCode ?? null
async function relink(admin: Page, departmentId: string, receiptDepartmentCode: string): Promise<void> {
  const current = await departmentCode(admin, departmentId)
  if (current === receiptDepartmentCode) return
  await apiOk(admin, 'POST', '/api/billing/department-links', { departmentId, receiptDepartmentCode, reason: current === null ? null : '架空の理由：通し試験', expectedReceiptCode: current })
}
const relinkDiabetes = async (admin: Page, code: string) => relink(admin, (await departmentRows(admin)).find((d) => d.name === '糖尿病内科')!.departmentId, code)

for (const size of [{ width: 1366, height: 660 }, { width: 1920, height: 1080 }]) {
  test(`#1641：${size.width}×${size.height}、対応のない診療科の受付は、画面で対応づけると会計へ送れる`, async ({ browser, page: clock }) => {
    const name = `架空の科${suffix()}`
    const code = suffix()
    const accepted = '03'
    await sameDay(clock, 180_000)
    const opened: Staff[] = []
    const open = async (user: 'dev-admin' | 'dev-clerk' | 'dev-doctor') => {
      const staff = await staffPage(browser, user)
      opened.push(staff)
      await staff.page.setViewportSize(size)
      return staff.page
    }
    const admin = await open('dev-admin')
    const made = (await apiOk(admin, 'POST', '/api/admin/departments', { requestId: crypto.randomUUID(), name, displayOrder: 9100 })) as unknown as { departmentId: string; displayOrder: number; revision: number }
    try {
      const clerk = await open('dev-clerk')
      const doctor = await open('dev-doctor')

      // 内科の受付で患者を作り、足した診療科の受付を別の患者で作る
      const base = await prepareVisit(clerk, '架空 対応子', '1962-03-04', uniqueKana())
      const options = (await apiOk(clerk, 'GET', '/api/reception/options')) as { physicians: { staffId: string; displayName: string }[] }
      const encounter = await apiOk(clerk, 'POST', '/api/encounters', {
        requestId: crypto.randomUUID(), patientId: base.patientId, departmentId: made.departmentId, sameDayReason: '架空の2回目の受付',
        attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'return', identityLinkAcknowledged: false,
      })
      const visit: Visit = { ...base, encounterId: String(encounter.encounterId) }
      await startExamination(doctor, visit)
      await physicianRecord(doctor, visit, soap('医師'))
      const number = String((await apiOk(clerk, 'GET', `/api/patients/${visit.patientId}`)).patientNumber)
      await apiOk(clerk, 'POST', `/api/patients/${visit.patientId}/receipt-system-link`, { externalPatientNumber: `ZM${Date.now().toString(36).toUpperCase()}`, confirmedPatientNumber: number })
      const send = () => api(clerk, 'POST', `/api/encounters/${visit.encounterId}/billing-submissions`, { idempotencyKey: crypto.randomUUID(), patientId: visit.patientId })
      const refused = await send()
      expect(refused.json.type, '対応づける前は送れない').toBe('urn:zero:problem:department-link-missing')

      // 模擬のレセコンが受け付ける診療科コードは開発用の2つだけなので、糖尿病内科の「03」を一時のコードに移して、足した診療科へ画面で付ける（終わりに戻す）
      await relinkDiabetes(admin, `T${code.slice(0, 5)}`)

      // 管理者はログインの直後に会計連携の設定が出ている（診療科を足す前の一覧）ので、読み込み直す
      await admin.reload()
      await button(nav(admin), /^会計連携の設定/).click()
      await expect(admin.getByRole('heading', { level: 1, name: '会計連携の設定' })).toBeVisible()
      await button(admin, `「${name}」を対応づける`).click()
      const group = admin.getByRole('group', { name: `「${name}」の対応` })
      const input = group.getByRole('textbox', { name: 'レセコンの診療科コード' })
      await expect(input).toBeFocused()
      await input.fill(accepted)
      const notice = `「${name}」の受付を、レセコンの診療科コード「${accepted}」で送ります。レセコンで、このコードが同じ診療科であることを確かめてください。`
      await expect.poll(() => unseen(group, notice), { message: '注意の全文が見える' }).toBeNull()
      for (const [part, target] of [['入力欄', input], ['［保存する］', button(group, '保存する')], ['［やめる］', button(group, 'やめる')]] as const)
        expect.soft(await hiddenBecause(target), `${part}の全部が見えない`).toBeNull()
      await input.press('Enter')
      await expect(admin.getByText(`「${name}」をレセコンの診療科コード「${accepted}」に対応づけました。`)).toBeVisible()
      await expect(admin.getByRole('row').filter({ hasText: name }).first()).toContainText(accepted)

      const sent = await send()
      expect(sent.json.status, '対応づけた後は送れる').toBe('accepted')
    } finally {
      // 対応は外せないので、足した診療科を一時のコードに移してから、糖尿病内科を「03」に戻す
      if ((await departmentCode(admin, made.departmentId)) === '03') await relink(admin, made.departmentId, `U${code.slice(0, 5)}`)
      await relinkDiabetes(admin, '03')
      await apiOk(admin, 'PUT', `/api/admin/departments/${made.departmentId}`, { name, displayOrder: made.displayOrder, active: false, expectedRevision: made.revision })
      for (const s of opened) await s.close()
    }
  })
}

test('#1641：別の管理者が先に変えた直後の2回目の Enter・2度押しは、上書きしない。読み直した後のフォーカスは見出し', async ({ browser }) => {
  const name = `架空の科${suffix()}`
  const code = suffix().slice(0, 5)
  const admin = await staffPage(browser, 'dev-admin')
  const page = admin.page
  await page.setViewportSize({ width: 1366, height: 660 })
  const made = (await apiOk(page, 'POST', '/api/admin/departments', { requestId: crypto.randomUUID(), name, displayOrder: 9100 })) as unknown as { departmentId: string; displayOrder: number; revision: number }
  try {
    await relink(page, made.departmentId, `A${code}`)
    await page.reload()
    await button(nav(page), /^会計連携の設定/).click()
    await button(page, `「${name}」を変える`).click()
    const group = page.getByRole('group', { name: `「${name}」の対応` })
    await group.getByRole('textbox', { name: 'レセコンの診療科コード' }).fill(`E${code}`)
    const reason = group.getByRole('textbox', { name: /^変える理由/ })
    await reason.fill('架空の理由')
    const notice = group.getByText('ほかの変更が先に保存されています。保存していません。')

    await relink(page, made.departmentId, `B${code}`)
    await reason.press('Enter')
    await expect(group.getByText(`今のコードは「B${code}」です。`)).toBeVisible()
    await expect(button(group, '保存する')).toBeEnabled()
    await expect.poll(() => notice.evaluate((el) => document.activeElement?.contains(el) ?? false), { message: '知らせへ移る' }).toBe(true)
    await page.keyboard.press('Enter')

    // 知らせが出たままのもう一度の 409 は、ボタンの位置が動かないので、2度押しが同じボタンに届く
    await relink(page, made.departmentId, `C${code}`)
    await page.waitForTimeout(1_100) // 応答から1秒の内の押しは受けない
    await button(group, '保存する').click()
    await expect(group.getByText(`今のコードは「C${code}」です。`)).toBeVisible()
    await relink(page, made.departmentId, `D${code}`)
    await button(group, '保存する').scrollIntoViewIfNeeded()
    const box = (await button(group, '保存する').boundingBox())!
    await page.waitForTimeout(1_100)
    await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2)
    await expect(group.getByText(`今のコードは「D${code}」です。`)).toBeVisible()
    await expect(button(group, '保存する')).toBeEnabled()
    await page.mouse.click(box.x + box.width / 2, box.y + box.height / 2)
    await page.waitForTimeout(500)
    expect(await departmentCode(page, made.departmentId), '2回目は送らない').toBe(`D${code}`)

    await page.route('**/api/billing/mappings', (route) => route.fulfill({ status: 500, body: '' }))
    await page.reload()
    await button(nav(page), /^会計連携の設定/).click()
    await expect(page.getByText('診療科と医師の対応を読み込めませんでした（対応がないのではありません）。')).toBeVisible()
    await page.unroute('**/api/billing/mappings')
    await button(page, 'もう一度読み込む').press('Enter')
    await expect(page.getByRole('heading', { name: '診療科の対応' })).toBeFocused()
  } finally {
    await apiOk(page, 'PUT', `/api/admin/departments/${made.departmentId}`, { name, displayOrder: made.displayOrder, active: false, expectedRevision: made.revision })
    await admin.close()
  }
})
