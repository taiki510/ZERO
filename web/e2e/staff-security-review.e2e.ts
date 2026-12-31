// #84 実装G3（安全設定の確かめ SM6・P9。リスクA）の、実装前の受入テスト（通し試験。qa）。本物のサーバーと、本物の大きさで確かめる。
// 設計は docs/specs/staff-administration.md 20.11・20.14（SM-V11・SM-V13）と、#84 の【画面の設計】実装G3 のコメントの8節。文と状態の全部は web/src/staff/securityReview*.acceptance.test.tsx。
// 職員はすべて架空。DB は全部の通し試験で分け合うので、前回の有無や差の数は決めつけず、作った職員は終わりに無効にする。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e staff-security-review
import type { Page } from '@playwright/test'
import type { DevUserId } from './support/devApp.ts'
import { makeStaff, retire } from './support/madeStaff.ts'
import { api, apiOk, button, main, nav, staffPage, suffix, type Json } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

const title = '安全設定の確かめ'
const diffPath = '/api/settings/security-review/diff'
const confirmLabel = '確かめたと記録する'
type Diff = Json & { snapshotHash: string; previous: { reviewedAt: string; reviewedBy: { userId: string } } | null; differences: unknown[] }
const readDiff = async (admin: Page) => (await apiOk(admin, 'GET', diffPath)) as Diff

async function openReview(admin: Page): Promise<void> {
  await nav(admin).getByRole('button', { name: title, exact: true }).click()
  await expect(admin.getByRole('heading', { level: 1, name: title })).toBeVisible()
  await expect(boxes(admin).first()).toBeVisible()
}
const boxes = (admin: Page) => main(admin).getByRole('checkbox', { name: /^この\s*\d+\s*[件人]を見た$|^前回から変わっていないことを見た$/ })
async function checkAll(admin: Page): Promise<void> {
  const count = await boxes(admin).count()
  expect(count).toBeGreaterThan(0)
  for (let i = 0; i < count; i++) await boxes(admin).nth(i).check()
}
const squeezed = async (admin: Page) => ((await main(admin).textContent()) ?? '').replace(/\s/g, '')

test('SM-V11（本物のサーバー）：設定の全部に名前があり、チェックがそろうまで押せない。読んだ後に職種が変わっていたら、記録されずにチェックが外れ、変わった職員に印が付く。見直せば記録される', async ({ browser }) => {
  test.setTimeout(240_000)
  const staff = await staffPage(browser, 'dev-admin')
  const admin = staff.page
  let userId: string | null = null
  try {
    const made = await makeStaff(admin, 'review', `架空 見子${suffix()}`, ['nurse'])
    userId = made.userId
    const before = (await readDiff(admin)).previous
    await openReview(admin)

    // 応答の中の設定が全部、画面の対応表にある（閉じている「変わっていない設定」も開いて見る）
    const list = button(main(admin), '一覧を開く')
    if ((await list.count()) > 0) await list.click()
    await expect(main(admin)).toContainText('ロックまでの失敗の回数')
    await expect(main(admin)).toContainText(made.userId)
    expect(await squeezed(admin)).not.toMatch(/不明な設定|不明な種類|undefined|\[object/)

    const confirm = button(main(admin), confirmLabel)
    await expect(confirm).toBeDisabled()
    await checkAll(admin)
    await expect(confirm).toBeEnabled()

    // 画面を開いたまま、同じ管理者が別の所（API）で職種を変える
    const row = ((await apiOk(admin, 'GET', '/api/admin/staff')).staff as (Json & { staffId: string; userId: string; rolesRevision: number })[]).find((s) => s.userId === made.userId)!
    expect((await api(admin, 'PUT', `/api/admin/staff/${row.staffId}/roles`, { roles: ['clerk'], reason: '架空の異動', rolesRevision: row.rolesRevision })).status, 'はじめの決まり（同じ人が行える）では、すぐ変わる').toBe(200)

    await confirm.click()
    await expect(main(admin)).toContainText('読んだ後に、設定か職員が変わりました。まだ記録していません。変わったところを見て、もう一度チェックを入れてください。')
    for (const box of await boxes(admin).all()) await expect(box).not.toBeChecked()
    await expect(confirm).toBeDisabled()
    const changed = main(admin).getByRole('row').filter({ hasText: '読んだ後に変わった' })
    await expect(changed).toHaveCount(1)
    await expect(changed).toContainText(made.userId)
    expect((await readDiff(admin)).previous, '断られたのに記録された').toEqual(before)

    await checkAll(admin)
    await confirm.click()
    await expect(main(admin)).toContainText(/安全設定を確かめたと記録しました（\d{2}:\d{2}）。/)
    await expect(confirm).toBeDisabled()
    const after = (await readDiff(admin)).previous
    expect(after?.reviewedBy.userId).toBe('dev-admin')
    expect(after?.reviewedAt).not.toBe(before?.reviewedAt)

    // 読み込み直しても、記録は残っている
    await admin.reload()
    await openReview(admin)
    await expect(main(admin)).toContainText('前回：')
    expect(await squeezed(admin)).not.toContain('前回：まだありません')
  } finally {
    await admin.goto('/')
    if (userId !== null) await retire(admin, userId)
    await staff.close()
  }
})

test('2度押し（150ms）：本物のサーバーでも、記録は1回だけ送られる', async ({ browser }) => {
  test.setTimeout(120_000)
  const staff = await staffPage(browser, 'dev-admin')
  try {
    const admin = staff.page
    const sent: string[] = []
    admin.on('request', (r) => {
      if (r.method() === 'POST' && new URL(r.url()).pathname === '/api/settings/security-review') sent.push(r.url())
    })
    await openReview(admin)
    await checkAll(admin)
    const at = (await button(main(admin), confirmLabel).boundingBox())!
    const [x, y] = [at.x + at.width / 2, at.y + at.height / 2]
    await admin.mouse.click(x, y)
    await admin.waitForTimeout(150)
    await admin.mouse.click(x, y)
    await expect(main(admin)).toContainText('安全設定を確かめたと記録しました（')
    await admin.waitForTimeout(500)
    expect(sent).toHaveLength(1)
  } finally {
    await staff.close()
  }
})

test('SM-V13（安全設定の確かめの分）：医師・看護師・管理栄養士・医事職員の左の列に出ず、差の一覧と記録の口を直接呼ぶと 403', async ({ browser }) => {
  test.setTimeout(240_000)
  for (const user of ['dev-doctor', 'dev-nurse', 'dev-dietitian', 'dev-clerk'] as const satisfies readonly DevUserId[]) {
    const staff = await staffPage(browser, user)
    try {
      await expect(nav(staff.page).getByRole('button').first()).toBeVisible()
      await expect(nav(staff.page).getByRole('button', { name: title })).toHaveCount(0)
      expect.soft((await api(staff.page, 'GET', diffPath)).status, `${user} 差の一覧`).toBe(403)
      expect.soft((await api(staff.page, 'POST', '/api/settings/security-review', { snapshotHash: '0'.repeat(64) })).status, `${user} 記録`).toBe(403)
    } finally {
      await staff.close()
    }
  }
})

// ---- 決まった応答で、本物の大きさで測る（SM-V11 の「下の帯と知らせ」） ----

const longName = '架空　長名前左衛門尉子孫太郎兵衛之助右衛門佐渡守春日之丞権兵衛宗右衛門弥次郎左近'
const longStaff = { userId: `ck-${'nagai-riyousha-id.'.repeat(4)}`.slice(0, 64), displayName: longName }
const mamoru = { userId: 'mamoru', displayName: '架空 守' }
const longReason = '架空の長い理由。'.repeat(63).slice(0, 500)
const values = (over: Json) => ({ roles: null, usageStatus: null, selfApproval: null, settingValue: null, ...over })
const changes = [{ requestedBy: longStaff, approvedBy: mamoru, at: '2026-12-20T00:06:00+00:00', reason: longReason }]
const difference = (category: string, over: Json) => ({ category, settingKey: null, staff: null, before: null, after: null, unrecordedReason: null, auditDetail: null, changes: [], ...over })
const setting = (key: string, before: unknown, after: unknown) => difference('changed', { settingKey: key, before: values({ settingValue: before }), after: values({ settingValue: after }) })
const physician = { roles: ['physician', 'nurse', 'clerk'], usageStatus: 'active' }
/** 設計8節の状態：記録のない差1件・医師2件・そのほか10件。 */
const differences = [
  difference('unrecorded', { settingKey: 'auth.lockout_failure_count', before: values({ settingValue: 5 }), after: values({ settingValue: 10 }), unrecordedReason: 'audit_mismatch', auditDetail: 'actor_mismatch', changes }),
  difference('physician', { staff: longStaff, before: values({ roles: ['nurse', 'clerk'], usageStatus: 'active' }), after: values(physician), changes }),
  difference('physician', { staff: { ...longStaff, userId: `x${longStaff.userId.slice(1)}` }, before: values(physician), after: values({ ...physician, usageStatus: 'disabled' }), changes }),
  setting('auth.idle_lock_after', 10, 15), setting('billing_link.receipt_visit_owner', 'zero', 'receipt_system'), setting('billing_link.terminal_busy_resend_max', 3, 0), setting('billing_link.settle_on_invoice_found', false, true),
  setting('audit.screening.after_hours', { start: '08:30', end: '19:00', timeZone: 'Asia/Tokyo' }, null), setting('audit.screening.bulk_view', null, { patients: 20, minutes: 10 }), setting('care.visit_classes', ['AMB'], ['AMB', 'HH', 'VR']),
  setting('orders.prescription_slip.signature_mode', 'seal', 'signature'), setting('documents.care_plan.review_highlight_after_months', 6, null), setting('staff.patient_registration_roles', null, ['nurse', 'dietitian']),
]
const fixed = {
  asOf: '2026-12-25T23:53:00+00:00', snapshotHash: 'a'.repeat(64), previous: { reviewedAt: '2026-06-01T01:20:00+00:00', reviewedBy: longStaff }, differences,
  unchanged: [{ settingKey: 'auth.lockout_duration', staff: null, after: values({ settingValue: 15 }) }, { settingKey: null, staff: { ...longStaff, userId: `y${longStaff.userId.slice(1)}` }, after: values(physician) }],
}

for (const height of [660, 768])
  test(`1366×${height}・氏名40字・利用者ID64字・理由500字・差13件：一番下でボタンを押した後に、知らせの全文と、下の帯の理由・ボタンが同時に見える。表は横にはみ出さない`, async ({ browser }) => {
    test.setTimeout(120_000)
    const staff = await staffPage(browser, 'dev-admin')
    try {
      const admin = staff.page
      await admin.setViewportSize({ width: 1366, height })
      await admin.route('**/api/settings/security-review**', (route) =>
        route.request().method() === 'GET' ? route.fulfill({ json: fixed }) : route.fulfill({ status: 409, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:snapshot-changed', title: '変わりました', status: 409 }) }),
      )
      await openReview(admin)
      const waiting = '上の3つのまとまりにチェックを入れると、押せます。'
      expect.soft(await unseen(main(admin), waiting), '開いた直後の、押せない理由').toBeNull()
      expect.soft(await hiddenBecause(button(main(admin), confirmLabel)), '開いた直後のボタン').toBeNull()
      await button(main(admin), '一覧を開く').click()

      const wide = await main(admin).evaluate((root) =>
        [...root.querySelectorAll('table')].flatMap((t) => {
          const box = t.getBoundingClientRect()
          const out: string[] = box.right > root.getBoundingClientRect().right + 1 ? ['表が画面の右へ出ている'] : []
          for (let p = t.parentElement; p !== null && root.contains(p); p = p.parentElement) if (p.scrollWidth > p.clientWidth + 1 && getComputedStyle(p).display !== 'inline') out.push(`${p.tagName} が横に送れる（${p.scrollWidth} > ${p.clientWidth}）`)
          return out
        }),
      )
      expect.soft(wide).toEqual([])
      expect.soft(await main(admin).evaluate((root) => [...root.querySelectorAll('td, th')].filter((c) => c.scrollWidth > c.clientWidth + 1).map((c) => (c.textContent ?? '').slice(0, 20))), '列からはみ出す文字').toEqual([])

      await checkAll(admin)
      await boxes(admin).last().scrollIntoViewIfNeeded()
      await button(main(admin), confirmLabel).click()
      // 読み直した内容が同じなので、変わった行の印はない
      const refused = '読んだ後に、設定か職員が変わりました。まだ記録していません。全部を見て、もう一度チェックを入れてください。'
      await expect(main(admin)).toContainText(refused)
      expect.soft(await unseen(main(admin), refused), '知らせの全文').toBeNull()
      expect.soft(await unseen(main(admin), waiting), '下の帯の、押せない理由').toBeNull()
      expect.soft(await hiddenBecause(button(main(admin), confirmLabel)), '下の帯のボタン').toBeNull()
      await expect(button(main(admin), confirmLabel)).toBeDisabled()
    } finally {
      await staff.close()
    }
  })
