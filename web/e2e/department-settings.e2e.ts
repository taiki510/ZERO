// #1635（診療科の設定。管理者）の通し試験。患者・診療科はすべて架空。
//   - 最も長い名前の行を直すとき、知らせの全文・チェック・［保存する］が手で送らずに一緒に見える（HZ-905）
//   - 使わないにした診療科が、受付と予約の選ぶ欄から消え、今までの受付と予約には名前が残る
// 診療科は医療機関で1つの設定なので、足したものは終わりに「使わない」にする。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e department-settings
import type { Browser, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiOk, button, nav, sameDay, staffPage, suffix, uniqueKana, type Staff } from './support/nutrition.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

const heading = '診療科の設定'
type Item = { departmentId: string; name: string; displayOrder: number; active: boolean; revision: number; lastChange: null }

async function withStaff(browser: Browser, run: (open: (user: 'dev-admin' | 'dev-clerk') => Promise<Page>) => Promise<void>): Promise<void> {
  const opened: Staff[] = []
  try {
    await run(async (user) => {
      const staff = await staffPage(browser, user)
      opened.push(staff)
      return staff.page
    })
  } finally {
    for (const s of opened) await s.close()
  }
}

async function openSettings(admin: Page): Promise<void> {
  await button(nav(admin), heading).click()
  await expect(admin.getByRole('heading', { level: 1, name: heading })).toBeVisible()
}

const before = '架空の長い名前の診療科で四十文字まで入れられることを確かめるためのものです一' // 39文字
const after = '架空の長い名前の診療科で四十文字まで入れられることを確かめるためのものです二' // 39文字

for (const size of [{ width: 1366, height: 660 }, { width: 1920, height: 1080 }]) {
  test(`#1635・HZ-905：${size.width}×${size.height}、8件の最後の行の、長い名前を直すとき、知らせの全文・チェック・［保存する］が手で送らずに一緒に見える`, async ({ browser }) => {
    const names = ['内科', '糖尿病内科', '循環器内科', '消化器内科', '呼吸器内科', '皮膚科', '眼科', before]
    const departments: Item[] = names.map((name, i) => ({ departmentId: `00000000-0000-4000-8000-00000000000${i + 1}`, name, displayOrder: (i + 1) * 10, active: true, revision: 1, lastChange: null }))
    await withStaff(browser, async (open) => {
      const admin = await open('dev-admin')
      await admin.setViewportSize(size)
      await admin.route('**/api/admin/departments', (route) => route.fulfill({ json: { departments } }))
      await openSettings(admin)
      await button(admin.getByRole('row').filter({ hasText: before }), '変える').click()
      const group = admin.getByRole('group', { name: `「${before}」を変える` })
      await group.getByRole('textbox', { name: /^名前/ }).fill(after)
      const texts = [`名前を「${before}」から「${after}」に変えます。`, '今までの受付と予約も、新しい名前で出ます。', 'レセコンへ送る診療科コードは変わりません。', '別の診療科にするときは、名前を変えずに、この診療科を「使わない」にして、新しい診療科を足してください。']
      await expect.poll(() => unseen(group, texts[0]!), { message: '知らせが見える位置に出る' }).toBeNull()
      for (const t of texts) expect.soft(await unseen(group, t), `「${t}」の全部が見えない`).toBeNull()
      for (const [part, target] of [
        ['名前の欄', group.getByRole('textbox', { name: /^名前/ })],
        ['チェック', group.getByRole('checkbox', { name: '同じ診療科で、呼び方だけを直す' })],
        ['［保存する］', button(group, '保存する')],
        ['［やめる］', button(group, 'やめる')],
      ] as const)
        expect.soft(await hiddenBecause(target), `${part}の全部が見えない`).toBeNull()
    })
  })
}

test('#1635：使わないにした診療科は、受付と予約の選ぶ欄から消え、今までの受付と予約には名前が残る（本物のサーバー）', async ({ browser, page: clock }) => {
  const name = `架空の科${suffix()}`
  await sameDay(clock, 180_000)
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    const clerk = await open('dev-clerk')
    const made = (await apiOk(admin, 'POST', '/api/admin/departments', { requestId: crypto.randomUUID(), name, displayOrder: 9000 })) as unknown as Item
    let stopped = false
    try {
      const kana = uniqueKana()
      const patient = await apiOk(clerk, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: '架空 科子', nameKana: kana, birthDate: '1961-06-07', sex: 'female', postalCode: null, address: null, phone: null })
      const options = (await apiOk(clerk, 'GET', '/api/reception/options')) as { physicians: { staffId: string; displayName: string }[] }
      await apiOk(clerk, 'POST', '/api/encounters', {
        requestId: crypto.randomUUID(), patientId: patient.patientId, departmentId: made.departmentId,
        attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'return', identityLinkAcknowledged: false,
      })
      const later = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(Date.now() + 14 * 24 * 3600_000))
      await apiOk(clerk, 'POST', '/api/appointments', {
        requestId: crypto.randomUUID(), patientId: patient.patientId, serviceDate: later, startTime: '10:30', durationMinutes: 15, departmentId: made.departmentId, attendingPhysician: null,
        kind: 'consultation', memo: null, sameDayAcknowledged: false, identityLinkAcknowledged: false, sourceEncounterId: null,
      })

      await openSettings(admin)
      const line = admin.getByRole('row').filter({ hasText: name })
      await button(line, '変える').click()
      const group = admin.getByRole('group', { name: `「${name}」を変える` })
      await group.getByRole('combobox', { name: '状態' }).selectOption({ label: '使わない' })
      await expect(group).toContainText('今までの受付と予約は消えません。')
      await button(group, '保存する').click()
      await expect(admin.getByText(`「${name}」を保存しました`)).toBeVisible()
      stopped = true

      const now = (await apiOk(clerk, 'GET', '/api/reception/options')) as { departments: { name: string }[] }
      expect(now.departments.map((d) => d.name)).not.toContain(name)
      // 受付一覧の今までの受付は、名前が残る
      await clerk.reload()
      await button(nav(clerk), '受付一覧').click()
      await expect(clerk.getByRole('row').filter({ hasText: kana })).toContainText(name)
      // 今までの予約も、名前が残る（予約一覧が読む口）
      const booked = (await apiOk(clerk, 'GET', `/api/appointments?date=${later}`)) as { items: { patientId: string; department: { name: string } }[] }
      expect(booked.items.filter((a) => a.patientId === patient.patientId).map((a) => a.department.name)).toEqual([name])
    } finally {
      if (!stopped) await apiOk(admin, 'PUT', `/api/admin/departments/${made.departmentId}`, { name, displayOrder: made.displayOrder, active: false, expectedRevision: made.revision })
    }
  })
})
