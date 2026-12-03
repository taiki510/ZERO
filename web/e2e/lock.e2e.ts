// 画面の土台のロックの流れを、本物のブラウザと手元で起動したアプリで確かめる通し試験（#165。NFR-012、docs/specs/web-shell.md 2.1節）。
// jsdom の試験（src/App.lock.test.tsx）は画面とサーバーの応答をまねるので、再読み込みしてもロックに戻ることは、ここで確かめる。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import { expect, test } from './support/test.ts'
import { forceIdleLock, loginByScreen, unlockByScreen } from './support/devApp.ts'

test('NFR-012：無操作でロックした後に再読み込みしても、業務画面ではなくロック画面に戻り、再認証で業務画面に戻る', async ({ page }) => {
  await page.clock.install()
  await page.goto('/')
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()

  await loginByScreen(page, 'dev-doctor')
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toHaveCount(0)

  await forceIdleLock(page)
  const lockDialog = page.getByRole('dialog', { name: '画面ロック' })
  await expect(lockDialog).toBeVisible()
  await expect(lockDialog).toContainText('dev-doctor')

  // サーバーのセッションもロック中になってから再読み込みする（画面はロックをサーバーに知らせる）。
  await expect.poll(async () => ((await (await page.request.get('/api/auth/session')).json()) as { locked?: boolean }).locked).toBe(true)
  await page.reload()
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  await expect(page.getByRole('form', { name: 'ログイン' })).toHaveCount(0)

  // 別のタブ（同じ Cookie を持つ新しいページ）で開いても、ロック画面になる。
  const other = await page.context().newPage()
  await other.goto('/')
  await expect(other.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  await other.close()

  await unlockByScreen(page, 'dev-doctor')
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toHaveCount(0)
  await expect(page.getByRole('form', { name: 'ログイン' })).toHaveCount(0)
})
