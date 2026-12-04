// 業務画面の枠（帯1・システム状態）を、本物のブラウザと手元で起動したアプリで確かめる通し試験（#185、リスクA。qa が実装より先に書いた）。
// 根拠：docs/specs/ui-guidelines.md の UI-2-2・UI-2-3・UI-2-7・UI-7-1・10節、docs/specs/authentication.md 3.4・3.5節。
// 実装前なので、環境変数 ZERO_RUN_PENDING_185 があるときだけ動かす（既定では飛ばす。外すかどうかは PM の指示に従う）。実装の PR でこの条件を外す。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e。
import { expect, test } from './support/test.ts'
import { loginByScreen, unlockByScreen } from './support/devApp.ts'

test.skip(process.env.ZERO_RUN_PENDING_185 === undefined, '#185 の実装前の受入試験（ZERO_RUN_PENDING_185 で動かす）')

const sizes = [
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
]

test('UI-2-3・NFR-012：「ロック」を押して再読み込みしても、別のタブで開いても、ロック画面に戻り、再認証で業務画面に戻る', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-nurse')
  const header = page.getByRole('banner')
  await expect(header.getByRole('button', { name: 'ロック' })).toBeVisible()

  await header.getByRole('button', { name: 'ロック' }).click()
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  await expect.poll(async () => ((await (await page.request.get('/api/auth/session')).json()) as { locked?: boolean }).locked).toBe(true)

  await page.reload()
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  await expect(page.getByRole('form', { name: 'ログイン' })).toHaveCount(0)

  const other = await page.context().newPage()
  await other.goto('/')
  await expect(other.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  await other.close()

  await unlockByScreen(page, 'dev-nurse')
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toHaveCount(0)
  await expect(page.getByRole('banner').getByRole('button', { name: 'ログアウト' })).toBeVisible()
})

test('UI-2-2：帯1に利用者の氏名と、サーバーが返す職種が出る', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-nurse')

  const header = page.getByRole('banner')
  await expect(header).toContainText('架空 看護師')
  await expect(header).toContainText('看護師')
  await expect(header).not.toContainText('医師')
  const session = (await (await page.request.get('/api/auth/session')).json()) as { roles?: string[] }
  expect(session.roles).toEqual(['nurse'])
})

test('UI-2-3・UI-7-1：キーボードだけで「ログアウト」でき、サーバーのセッションが終わる（再読み込みしてもログイン画面）', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')

  const logout = page.getByRole('banner').getByRole('button', { name: 'ログアウト' })
  await logout.focus()
  await expect(logout).toBeFocused()
  await page.keyboard.press('Enter')

  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
  expect((await page.request.get('/api/auth/session')).status()).toBe(401)
  await page.reload()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
})

test('UI-7-1：Tab だけで帯1の「ロック」に届き、Space で押せる', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')

  const lock = page.getByRole('banner').getByRole('button', { name: 'ロック' })
  for (let i = 0; i < 30 && !(await lock.evaluate((el) => el === document.activeElement)); i++) await page.keyboard.press('Tab')
  await expect(lock).toBeFocused()
  await page.keyboard.press('Space')
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
})

for (const size of sizes) {
  test(`UI-2-7：${size.width}×${size.height} で、本体が帯と左端をそろえ、画面の幅を使い、帯が上に留まる`, async ({ page }) => {
    await page.setViewportSize(size)
    await page.goto('/')
    await loginByScreen(page, 'dev-doctor')

    const header = page.getByRole('banner')
    const main = page.getByRole('main')
    await expect(main).toBeVisible()
    const h = (await header.boundingBox())!
    const m = (await main.boundingBox())!
    const nav = (await page.getByRole('navigation', { name: '業務の行き先' }).boundingBox())!

    // 帯と、左端の部品（行き先の一覧）の左端がそろう。本体は残りの幅の大半を使う（中央に細く寄らない）。
    expect(Math.abs(nav.x - h.x)).toBeLessThanOrEqual(24)
    expect(m.x + m.width).toBeGreaterThan(size.width * 0.9)
    expect(m.width).toBeGreaterThan((size.width - nav.width) * 0.8)

    // 帯1と帯2（header 全体）の高さは、1366×768 で画面の高さの4分の1以下。
    if (size.width === 1366) expect(h.height).toBeLessThanOrEqual(768 / 4)

    // 下までスクロールしても帯は上に留まる。
    await page.mouse.wheel(0, 5000)
    const after = (await header.boundingBox())!
    expect(Math.abs(after.y)).toBeLessThanOrEqual(1)
  })
}

test('UI-6-2：システム状態の「状態」は日本語で出る', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  const panel = page.getByRole('region', { name: 'システム状態' })
  await expect(panel).toContainText('正常')
  await expect(panel).not.toContainText(/\bok\b/)
})
