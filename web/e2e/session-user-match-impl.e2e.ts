// #1287 の2つ目のPRで、実装の担当が足した通し試験（docs/specs/session-user-match.md 8.1 の SU-18、#1287 の【画面の設計】4節の2行目）。
// 2つのタブの流れ（SU-17）は session-user-match.e2e.ts。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e session-user-match（CI は ci.yml の e2e）。
import { expect, test } from './support/test.ts'
import { devTenant, loginByScreen } from './support/devApp.ts'
import { apiOk, button, openExam, physicianDraft, prepareVisit, sameDay, soap, staffPage, startExamination, uniqueKana } from './support/nutrition.ts'
import { hiddenBecause } from './support/visibleInWindow.ts'

test.use({ viewport: { width: 1366, height: 768 } })

type Records = { finalizedVersions: unknown[]; myDrafts: { recordId: string; revision: number; subjective: string }[]; otherDrafts: { recordId: string }[] }

// 補助：画面の側の確かめ（#1173・#1201。順番を待っていた保存は、画面が消えたら送らない）でも止まるので、ページの読み込み直し（4.3）を外しても通る。
// 4.3 の根拠は、画面の試験の SU-14。
test('SU-18（補助。1つのタブ・ロックを通る道だけ）・HZ-102：医師Aの保存の応答を止め、次の保存を待たせたままロックし、［別の利用者でログインする］で医師Bが入った後に応答が届いても、Bの名前の書き込みは送られず、Aの下書きが残る', async ({ page, browser }) => {
  await sameDay(page, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 替保存子', '1965-06-07', uniqueKana())
  await clerk.close()
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await startExamination(page, v)
  const draft = await physicianDraft(page, v, soap('医師A'))
  await openExam(page, v)
  const subjective = page.getByLabel('S（患者の訴え）')
  await expect(subjective).toHaveValue('医師Aの訴え')

  // 1つ目の保存はサーバーで終わり、応答だけが止まる
  const path = `/api/records/${draft.recordId}/draft`
  let release: () => void = () => undefined
  const gate = new Promise<void>((resolve) => (release = resolve))
  let reached: () => void = () => undefined
  const saved = new Promise<void>((resolve) => (reached = resolve))
  await page.route((url) => url.pathname === path, async (route) => {
    const response = await route.fetch()
    expect(response.status(), 'Aの保存が通っていない').toBe(200)
    reached()
    await gate
    await route.fulfill({ response }).catch(() => undefined) // ページを読み込み直した後
  }, { times: 1 })
  await subjective.fill('医師Aの訴え。1つ目')
  await button(page, '下書きを保存する').click()
  await saved
  // 2つ目の保存は、1つ目の応答を待っている
  await subjective.fill('医師Aの訴え。1つ目。2つ目')
  await subjective.blur()

  await button(page.getByRole('banner'), 'ロック').click()
  await button(page.getByRole('dialog', { name: '画面ロック' }), '別の利用者でログインする').click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
  const writes: string[] = []
  page.on('request', (r) => {
    const { pathname } = new URL(r.url())
    if (r.method() !== 'GET' && pathname.startsWith('/api/') && !pathname.startsWith('/api/auth/')) writes.push(`${r.method()} ${pathname}`)
  })
  // Bのログインが成功した応答を見た時点で、止めていた応答を届ける（ページが読み込み直される前に届きうる、いちばん早い時点）
  page.on('response', (r) => {
    if (r.url().endsWith('/api/auth/login') && r.ok()) release()
  })
  await loginByScreen(page, 'dev-doctor-b', { exact: true })
  await expect(page.getByRole('banner')).toContainText('架空 医師B')
  await openExam(page, v)
  await expect(page.getByText(/下書き（未確定）があります。中身は書いた医師だけが見られます/)).toBeVisible()
  await page.waitForTimeout(4_000) // 自動の保存（3秒）より長く待つ
  expect(writes, '医師Bのログインの後に、書き込みが送られた').toEqual([])
  const ofB = (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)) as unknown as Records
  expect([ofB.finalizedVersions, ofB.myDrafts, ofB.otherDrafts.map((d) => d.recordId)]).toEqual([[], [], [draft.recordId]])

  const a = await staffPage(browser, 'dev-doctor')
  const ofA = (await apiOk(a.page, 'GET', `/api/encounters/${v.encounterId}/records`)) as unknown as Records
  expect(ofA.myDrafts.map((d) => [d.recordId, d.revision, d.subjective])).toEqual([[draft.recordId, draft.revision + 1, '医師Aの訴え。1つ目']])
  await a.close()
})

test('【画面の設計】4節（#1287）：利用者が替わった知らせのあるログイン画面でログインに失敗すると、1366×660 でも誤りの全文と［ログイン］が見え、フォーカスは「パスワード」にあり、上の知らせも消えていない', async ({ page }) => {
  const other = await page.context().newPage()
  await other.goto('/')
  await expect(other.getByRole('form', { name: 'ログイン' })).toBeVisible()
  await page.setViewportSize({ width: 1366, height: 660 })
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  await loginByScreen(other, 'dev-nurse')
  await button(page.getByRole('banner'), 'ロック').click()
  const form = page.getByRole('form', { name: 'ログイン' })
  await expect(form.getByRole('status').locator('p')).toHaveCount(3)

  // 登録のない利用者ID で失敗させる（実在する架空の利用者を、失敗の回数でロックさせない）
  await form.getByLabel('医療機関コード').fill(devTenant)
  await form.getByLabel('利用者ID').fill('kakuu-inai-hito')
  await form.getByLabel('パスワード').fill('kakuu-wrong')
  await form.getByLabel('ワンタイムコード').fill('000000')
  await button(form, 'ログイン').click()
  const error = form.getByRole('alert')
  await expect(error).toHaveText(/^エラーログインできませんでした。医療機関コードと利用者IDを確かめて、パスワードとワンタイムコードを入れ直してください。$/)
  await expect(form.getByLabel('パスワード')).toBeFocused()
  for (const [name, item] of [['誤りの文', error], ['パスワードの欄', form.getByLabel('パスワード')], ['［ログイン］', button(form, 'ログイン')]] as const) {
    expect.soft(await hiddenBecause(item), `${name}の全部が見えない`).toBeNull()
    const box = (await item.boundingBox())!
    expect.soft(box.y >= 0 && box.y + box.height <= 660, `${name}が画面の外（上${Math.round(box.y)} 下${Math.round(box.y + box.height)}）`).toBe(true)
  }
  await expect(form.getByRole('status').locator('p')).toHaveCount(3)
})
