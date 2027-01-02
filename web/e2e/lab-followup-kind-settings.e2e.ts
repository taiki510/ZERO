// #1670（検査結果への対応の設定。管理者）の通し試験。患者・検査会社・対応の種類はすべて架空。
//   - 画面で足した種類を、医師が対応を指示する窓で選んで指示できる（本物のサーバー）
//   - 30文字の名前の行で、名前の変更と「使わない」の注意が両方出ても、［保存する］が手で送らずに見える
// 種類は医療機関で共通の設定なので、足したものは終わりに「使わない」にする。種類が0件の場面は、画面の試験（kindSettings.test.tsx）と API の試験で確かめる。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-followup-kind-settings
import type { Page } from '@playwright/test'
import { apiHeaders } from './support/devApp.ts'
import { apiOk, button, nav, sameDay, staffPage, suffix, uniqueKana, type Json } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause } from './support/visible.ts'

const heading = '検査結果への対応の設定'

async function openSettings(admin: Page): Promise<void> {
  await button(nav(admin), heading).click()
  await expect(admin.getByRole('heading', { level: 1, name: heading })).toBeVisible()
}

for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
  test(`#1670：${size.width}×${size.height}、8件の最後の行の30文字の名前で、名前の変更と「使わない」の注意が出ても、［保存する］が見える`, async ({ browser }) => {
    const long = '架空の長い名前の対応の種類で三十文字まで入れる確かめ一一一' // 29文字
    const names = ['受診時に説明', '電話で連絡', '受診の案内', '受付から電話', '手紙で連絡', '説明の電話', '次回に説明', long]
    const items = names.map((name, i) => ({ kindId: `00000000-0000-4000-8000-00000000000${i + 1}`, code: `k_${i}`, name, handling: 'contact', assigneeRole: 'nurse', active: i === 7, displayOrder: (i + 1) * 10 }))
    const admin = await staffPage(browser, 'dev-admin')
    try {
      await admin.page.setViewportSize(size)
      await admin.page.route('**/api/admin/lab-followup-kinds', (route) => route.fulfill({ json: { items } }))
      await openSettings(admin.page)
      await button(admin.page.getByRole('row').filter({ hasText: long }), '変える').click()
      const group = admin.page.getByRole('group', { name: `「${long}」を変える` })
      await group.getByRole('textbox', { name: /^名前/ }).fill(`${long.slice(0, -1)}二`)
      await group.getByRole('combobox', { name: '状態' }).selectOption({ label: '使わない' })
      await expect(group).toContainText('使う種類がなくなり、医師は検査結果への対応を指示できなくなります。')
      await expect.poll(() => hiddenBecause(button(group, '保存する')), { message: '［保存する］が見える位置に出る' }).toBeNull()
      expect(await hiddenBecause(group.getByRole('checkbox', { name: '同じ対応で、呼び方だけを直す' })), 'チェックの全部が見えない').toBeNull()
    } finally {
      await admin.close()
    }
  })
}

test('#1670：画面で足した対応の種類を、医師が指示の窓で選んで指示でき、「使わない」にすると選べなくなる（本物のサーバー）', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  const name = `架空の説明${suffix()}`
  const admin = await staffPage(browser, 'dev-admin')
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  try {
    await openSettings(admin.page)
    await admin.page.getByRole('textbox', { name: /^名前/ }).fill(name)
    await admin.page.getByRole('combobox', { name: '対応のしかた' }).selectOption({ label: '受診のときに医師が説明する' })
    await button(admin.page, '対応の種類を足す').click()
    await expect(admin.page.getByText(`「${name}」（受診のときに医師が説明する）を足しました`)).toBeVisible()

    // 架空の患者・本日の受付・結び付けた検査結果（API で用意する）
    const source = `K${suffix()}`
    await apiOk(admin.page, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
    const options = (await apiOk(clerk.page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
    const reviewer = options.physicians.find((x) => x.displayName === '架空 医師')!.staffId
    const kana = uniqueKana(8)
    const patientName = '試験 対応'
    const made = await apiOk(clerk.page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: patientName, nameKana: kana, birthDate: '1961-07-02', sex: 'male', postalCode: null, address: null, phone: null })
    const patientId = String(made.patientId)
    const number = String(made.patientNumber).padStart(7, '0')
    await apiOk(clerk.page, 'POST', '/api/encounters', { requestId: crypto.randomUUID(), patientId, departmentId: options.departments.find((x) => x.name === '内科')!.id, attendingPhysician: reviewer, visitKind: 'first', identityLinkAcknowledged: false })
    const versionId = String(((await apiOk(clerk.page, 'GET', `/api/patients/${patientId}`)).demographicsVersion as Json).versionId)
    const day = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(Date.now() - 3 * 24 * 3600_000))
    const accession = `${source}-1`
    const file = [`H,ZLR,1,${source},B-${accession},${day}T09:00:00+09:00`, ['R', accession, '', '', patientName, kana, '1961-07-02', 'M', day, day, 'HBA1C', 'HbA1c', 'N', '7.40', '%', '4.6', '6.2', '', 'H'].join(','), 'T,1', ''].join('\n')
    const imported = await clerk.page.request.fetch('/api/lab-result-imports', {
      method: 'POST',
      headers: await apiHeaders(clerk.page),
      multipart: { requestId: crypto.randomUUID(), file: { name: `${accession}.csv`, mimeType: 'text/csv', buffer: Buffer.from(file, 'utf8') } },
    })
    expect(imported.status(), '架空の検査結果の取り込み').toBeLessThan(400)
    const reportId = ((await apiOk(clerk.page, 'POST', '/api/lab-reports/search', { accessionNo: accession })) as { items: { reportId: string }[] }).items[0]!.reportId
    await apiOk(clerk.page, 'POST', `/api/lab-reports/${reportId}/links`, { requestId: crypto.randomUUID(), patientId, expectedDemographicsVersionId: versionId, expectedLinkNo: 1, labOrderId: null, reviewerStaffId: reviewer, reason: null })
    const resultIds = ((await apiOk(doctor.page, 'GET', `/api/lab-reports/${reportId}`)).items as { resultId: string }[]).map((i) => i.resultId)
    await apiOk(doctor.page, 'POST', `/api/lab-reports/${reportId}/reviews`, { requestId: crypto.randomUUID(), patientId, linkNo: 1, resultIds })

    // 医師：診察画面の検査結果から、足した種類を選んで指示する
    const d = doctor.page
    await nav(d).getByRole('button', { name: '受付一覧' }).click()
    await d.getByRole('row').filter({ hasText: number }).click()
    await d.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '診察画面を開く' }).click()
    await expect(d.getByRole('heading', { name: new RegExp(`診察\\s*対象：患者ID ${number}`) })).toBeVisible()
    await nav(d).getByRole('button', { name: '検査結果', exact: true }).click()
    await d.getByRole('article', { name: `検査結果 採取 ${day.replaceAll('-', '/')}` }).getByRole('button', { name: '対応を指示する' }).click()
    const instruct = d.getByRole('dialog', { name: '対応を指示する' })
    await expect(instruct).toContainText(number)
    await instruct.getByRole('combobox', { name: /対応の種類/ }).selectOption({ label: name })
    await instruct.getByRole('button', { name: '指示する', exact: true }).click()
    await expect(instruct).toHaveCount(0)
    const mine = (await apiOk(d, 'GET', `/api/patients/${patientId}/lab-followups`)).reports as { followUps: { state: string }[] }[]
    expect(mine.flatMap((r) => r.followUps)).toHaveLength(1)

    // 管理者：使わないにすると、医師の選ぶ一覧から消える
    await button(admin.page.getByRole('row').filter({ hasText: name }), '変える').click()
    const group = admin.page.getByRole('group', { name: `「${name}」を変える` })
    await group.getByRole('combobox', { name: '状態' }).selectOption({ label: '使わない' })
    await button(group, '保存する').click()
    await expect(admin.page.getByText(`「${name}」を保存しました`)).toBeVisible()
    const choices = (await apiOk(d, 'GET', '/api/lab-followup-kinds')).items as { name: string }[]
    expect(choices.map((k) => k.name)).not.toContain(name)
  } finally {
    await admin.close()
    await clerk.close()
    await doctor.close()
  }
})
