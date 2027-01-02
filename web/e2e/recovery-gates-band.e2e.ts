// #1643 の【画面の設計】7節の E-4（実装者の分）：戻した環境の札を足しても、帯1は1段（40px。experience-design.md 3.1）のまま。札は隣のボタンと同じく 28px 以上（VD-4-3）。
// ほかの E は recovery-gates.e2e.ts。セッションの environment と、知らせの件数だけを差し替える。架空のデータだけを使う。
import { expect, test } from './support/test.ts'
import { loginByScreen, type DevUserId } from './support/devApp.ts'

const MIN_HEIGHT = 28 // 押せる部品の高さの下限（visual-design.md VD-4-3）
const USERS: readonly DevUserId[] = ['dev-doctor', 'dev-nurse', 'dev-clerk', 'dev-admin']

for (const user of USERS) {
  for (const [name, environment, badge] of [
    ['全員が使う段', { phase: 'open', restoredTo: '2026-12-30T17:00:00Z' }, '戻した環境：2026/12/31 02:00 の時点'],
    ['見直し中', { phase: 'reviewing', restoredTo: '2026-12-30T17:00:00Z' }, '使い始める前の確かめ中'],
  ] as const) {
    if (name === '見直し中' && user !== 'dev-admin') continue // 見直し役は管理者だけ
    test(`#1643 E-4：札（${name}）は 28px 以上で押せ、知らせの件数が出ている ${user} の帯1は 1366×660 で 40px のまま`, async ({ page }) => {
      await page.setViewportSize({ width: 1366, height: 660 })
      await page.route(/\/api\/auth\/notices\/count$/, (route) => route.fulfill({ json: { unacknowledged: 3, pendingApprovals: 0 } }))
      await page.route(/\/api\/auth\/(session|login)$/, async (route) => {
        const response = await route.fetch()
        const text = await response.text()
        if (!response.ok() || !text.startsWith('{')) return route.fulfill({ response, body: text })
        await route.fulfill({ response, json: { ...(JSON.parse(text) as object), environment } })
      })
      await page.goto('/')
      await loginByScreen(page, user)
      const banner = page.getByRole('banner') // 帯1と帯2の両方
      const shown = banner.getByRole('button', { name: badge, exact: true })
      await expect(shown).toBeVisible()
      await expect(banner.getByRole('button', { name: /知らせ 3件/ })).toBeVisible()
      const band1 = shown.locator('..') // 札は帯1の直下にある
      await expect(band1.getByRole('button', { name: 'ログアウト', exact: true })).toBeVisible()
      await expect.poll(async () => Math.round((await band1.boundingBox())!.height)).toBe(40)
      expect((await shown.boundingBox())!.height, '札の高さ').toBeGreaterThanOrEqual(MIN_HEIGHT)
    })
  }
}
