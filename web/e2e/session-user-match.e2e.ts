// 実装前の受入テスト（#1287 の2つ目のPR。リスクA。テスト担当）の通し試験：SU-17。
// 正本：docs/specs/session-user-match.md の 4.2・6節・8.1 と、【画面の設計】（#1287 のコメント）。
// 1つのブラウザの2つのタブ（同じ Cookie）で、前の利用者Aのタブを開いたまま、もう片方のタブで後の利用者Bがログインする。
//   - Aのタブの操作（受付の作成・記録の確定・印刷）は断られ、ログイン画面と知らせになり、何も増えない。Bのタブは使い続けられる
//   - Aがそのタブでログインし直すと、保存済みの下書きから続けられる。その後は、Bのタブが同じ知らせで終わる
// Aの操作は、いつも画面から送る。support の apiHeaders は「いまの Cookie の持ち主」を申告するので、前のタブの再現には使わない
// （何も増えていないことを読むとき・準備にだけ使う）。
// Aのタブが60秒ごとの読み直しや、タブに戻ったときの問い合わせで先に気づくと、試したい操作を押せない。そこで、Bのログインの前から
// 押す操作の応答が返るまで、押す操作の要求だけを通し、ほかの要求は止めておく（気づく側の確かめは、画面の試験の SU-15）。
// Bのタブは、Aがログインする前からログイン画面を開いておく（ログアウトを挟むと、Aのタブが先に失効で終わる）。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e session-user-match（CI は ci.yml の e2e）。
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { api, apiOk, button, nav, openExam, openPatient, physicianDraft, prepareVisit, sameDay, soap, staffPage, startExamination, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { hiddenBecause } from './support/visibleInWindow.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const changed = [
  '別のタブで別の利用者がログインし、この画面は終わり、保存していない入力は消えました。',
  'ここでログインすると、その人の画面も終わり、保存していない入力が消えます。まだ使っていれば、先に保存を頼んでください。',
  '直前の操作（登録・確定・印刷など）は、やり直す前に済んだか確かめてください。',
]
const loginForm = (page: Page) => page.getByRole('form', { name: 'ログイン' })

/** 押す操作の要求だけをサーバーへ通し、ほかの API の要求は release まで止める。 */
async function holdExcept(page: Page, method: string, path: RegExp): Promise<{ release: () => void }> {
  let release: () => void = () => undefined
  let gate: Promise<void> | null = new Promise((resolve) => (release = resolve))
  await page.route((url) => url.pathname.startsWith('/api/'), async (route) => {
    const request = route.request()
    if (!(request.method() === method && path.test(new URL(request.url()).pathname)) && gate !== null) await gate
    await route.fallback().catch(() => undefined) // 画面が終わって、要求が取り消された後
  })
  return {
    release: () => {
      gate = null
      release()
    },
  }
}

/** 操作を押し、サーバーが利用者の違いで断ったこと（401 session-user-mismatch）まで見る。 */
async function pressRefused(page: Page, method: string, path: RegExp, target: Locator): Promise<void> {
  const answer = page.waitForResponse((r) => r.request().method() === method && path.test(new URL(r.url()).pathname))
  await target.click()
  const response = await answer
  expect([response.status(), ((await response.json()) as Json).type], '前の利用者のタブの操作が断られていない').toEqual([401, 'urn:zero:problem:session-user-mismatch'])
}

/** ログイン画面と知らせになり、患者の情報が画面にも印刷用の写しにも残らない。知らせ・4つの欄・［ログイン］が、送らずに全部見える（項目ごと）。 */
async function expectEnded(page: Page, v: Visit, typed: string): Promise<void> {
  const form = loginForm(page)
  await expect(form).toBeVisible()
  await expect(page.getByRole('status')).toHaveCount(1)
  const notice = form.getByRole('status')
  await expect(notice.locator('p')).toHaveText(changed)
  await expect(notice).toHaveText(/^注意/)
  await expect(nav(page)).toHaveCount(0)
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(form.getByLabel('医療機関コード')).toBeFocused()
  const left = await page.evaluate(() => document.body.textContent + [...document.querySelectorAll('input, textarea')].map((e) => (e as HTMLInputElement).value).join() + JSON.stringify([{ ...localStorage }, { ...sessionStorage }]))
  for (const text of [v.name, v.kana, v.number, v.patientId, typed]) expect(left, `終わった画面に「${text}」が残っている`).not.toContain(text)
  for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
    await page.setViewportSize(size)
    const items: [string, Locator][] = [
      ['見出し「注意」', notice.getByText('注意', { exact: true })],
      ...changed.map((_, i): [string, Locator] => [`知らせの${i + 1}つ目の文`, notice.locator('p').nth(i)]),
      ...['医療機関コード', '利用者ID', 'パスワード', 'ワンタイムコード'].map((label): [string, Locator] => [`${label}の欄`, form.getByLabel(label)]),
      ['［ログイン］', button(form, 'ログイン')],
    ]
    for (const [name, item] of items) {
      // 欄は中に文字の箱を持たないので、欄そのものの枠で測る
      const box = await item.boundingBox()
      expect(box, `${name}がない`).not.toBeNull()
      expect.soft(box!.y >= 0 && box!.y + box!.height <= size.height, `${size.width}×${size.height} ${name}の全部が画面の中にない（上${Math.round(box!.y)} 下${Math.round(box!.y + box!.height)}）`).toBe(true)
      expect.soft(await hiddenBecause(item), `${size.width}×${size.height} ${name}の全部が見えない`).toBeNull()
    }
    expect(await page.evaluate(() => window.scrollY), '送って見えたことにしない').toBe(0)
  }
}

/** 本日のその患者の受付の数（いまログインしている利用者として読む）。 */
const encountersOf = async (page: Page, patientId: string) =>
  ((await apiOk(page, 'GET', '/api/encounters')).items as { patientId: string }[]).filter((e) => e.patientId === patientId).length

/** 後の利用者Bのタブが、断られた操作の後も使い続けられる。 */
async function expectUsable(page: Page, role: string, v: Visit): Promise<void> {
  await expect(page.getByRole('banner')).toContainText(role)
  await openPatient(page, v)
  await expect(loginForm(page)).toHaveCount(0)
}

test('SU-17（受付の作成）・NFR-012：医事職員のタブを開いたまま、別のタブで看護師がログインした。医事職員のタブの［受付する］は断られ、受付は増えず、ログイン画面と知らせになる（1366×660・1366×768）。看護師のタブは使い続けられる', async ({ page, browser }) => {
  await sameDay(page, 180_000)
  const other = await page.context().newPage()
  await other.goto('/')
  await expect(loginForm(other)).toBeVisible()
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk', { exact: true })
  const v = await prepareVisit(page, '架空 替受付子', '1961-02-03', uniqueKana())
  // 受付のない患者をもう1人登録し、その受付を作りかける（作られていれば 0 → 1 に増える）
  const kana = uniqueKana()
  const created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: '架空 替受付男', nameKana: kana, birthDate: '1962-03-04', sex: 'male', postalCode: null, address: null, phone: null })
  expect(created.status).toBe(201)
  const target: Visit = { ...v, name: '架空 替受付男', kana, number: String(created.json.patientNumber).padStart(7, '0'), patientId: String(created.json.patientId), encounterId: '' }
  await openPatient(page, target)
  await button(page, '受付する').click()
  const panel = page.getByRole('region', { name: /受付を作る/ })
  await panel.getByRole('radio', { name: '内科', exact: true }).check()
  await panel.getByLabel('担当医*').selectOption({ index: 1 })
  await panel.getByRole('radio', { name: '初診' }).check()
  await expect(button(panel, '受付する')).toBeEnabled()

  const held = await holdExcept(page, 'POST', /^\/api\/encounters$/)
  await loginByScreen(other, 'dev-nurse', { exact: true })
  expect(await encountersOf(other, target.patientId)).toBe(0)
  await pressRefused(page, 'POST', /^\/api\/encounters$/, button(panel, '受付する'))
  held.release()
  await expectEnded(page, target, '受付を作る')
  expect(await encountersOf(other, target.patientId), '断られたのに、受付が増えた').toBe(0)
  await expectUsable(other, '看護師', v)

  // 比べる相手：同じ内容の受付を、医事職員本人が作れば増える（上の 0 が、作れない場面だったせいでない）
  const clerk = await staffPage(browser, 'dev-clerk')
  const options = (await apiOk(clerk.page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string }[] }
  await apiOk(clerk.page, 'POST', '/api/encounters', { requestId: crypto.randomUUID(), patientId: target.patientId, departmentId: options.departments.find((d) => d.name === '内科')!.id, attendingPhysician: options.physicians[0]!.staffId, visitKind: 'first', identityLinkAcknowledged: false })
  expect(await encountersOf(clerk.page, target.patientId)).toBe(1)
  await clerk.close()
})

type Records = { finalizedVersions: unknown[]; myDrafts: { recordId: string; revision: number; subjective: string }[] }

test('SU-17（記録の確定）・NFR-012 の4：医師のタブで下書きを保存して確定の窓を開いたまま、別のタブで看護師がログインした。［確定する］は断られ、版はできず、ログイン画面と知らせになる。医師がそのタブでログインし直すと下書きから続けられ、その後は看護師のタブが同じ知らせで終わる', async ({ page, browser }) => {
  await sameDay(page, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 替確定子', '1963-04-05', uniqueKana())
  await clerk.close()
  const other = await page.context().newPage()
  await other.goto('/')
  await expect(loginForm(other)).toBeVisible()
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await startExamination(page, v)
  const draft = await physicianDraft(page, v, soap('医師A'))
  await openExam(page, v)
  const subjective = page.getByLabel('S（患者の訴え）')
  await expect(subjective).toHaveValue('医師Aの訴え')
  await button(page, '内容を確かめて確定する').click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await expect(button(dialog, '確定する')).toBeEnabled()

  const finalize = /^\/api\/records\/[^/]+\/finalize$/
  const held = await holdExcept(page, 'POST', finalize)
  await loginByScreen(other, 'dev-nurse', { exact: true })
  await pressRefused(page, 'POST', finalize, button(dialog, '確定する'))
  held.release()
  await expectEnded(page, v, '医師Aの訴え')
  await expectUsable(other, '看護師', v)

  // 医師Aが、終わったそのタブでログインし直す：業務画面に戻り、保存済みの下書きから続けられる
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await expect(page.getByRole('banner')).toContainText('医師')
  const records = (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)) as unknown as Records
  expect(records.finalizedVersions, '断られたのに、版ができた').toEqual([])
  expect(records.myDrafts.map((d) => [d.recordId, d.revision, d.subjective])).toEqual([[draft.recordId, draft.revision, '医師Aの訴え']])
  expect((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}`)).status).toBe('in_examination')
  await openExam(page, v)
  await expect(subjective).toHaveValue('医師Aの訴え')
  const saved = page.waitForResponse((r) => r.request().method() === 'PUT' && r.url().endsWith(`/api/records/${draft.recordId}/draft`))
  await subjective.fill('医師Aの訴え。続き')
  await subjective.blur()
  expect((await saved).status(), '本人が、下書きから続けられない').toBe(200)

  // その後は、看護師のタブが断られ、同じ知らせで終わる（看護師の画面に、看護師の名前で何かが残ることもない）
  await other.bringToFront()
  await button(nav(other), '受付一覧').click({ timeout: 5_000 }).catch(() => undefined) // タブに戻った問い合わせで、先に終わっていてもよい
  await expectEnded(other, v, '医師Aの訴え')
  // 医師Aのタブは、そのまま使える
  await expect(subjective).toHaveValue('医師Aの訴え。続き')
})

test('SU-17（印刷。記録の版の写しだけ。処方箋は API の SU-3）：医師のタブで印刷の窓を開いたまま、別のタブで医事職員がログインした。［印刷する］は断られ、印刷の画面は開かず、ログイン画面と知らせになり、印刷用の写しも残らない', async ({ page, browser }) => {
  await sameDay(page, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 替印刷子', '1964-05-06', uniqueKana())
  await clerk.close()
  const other = await page.context().newPage()
  await other.goto('/')
  await expect(loginForm(other)).toBeVisible()
  // 印刷の画面は開かず、呼ばれた回数だけを数える
  await page.addInitScript(() => {
    const w = window as unknown as { zeroPrints: number }
    w.zeroPrints = 0
    window.print = () => {
      w.zeroPrints += 1
    }
  })
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await startExamination(page, v)
  const draft = await physicianDraft(page, v, soap('医師A'))
  await apiOk(page, 'POST', `/api/records/${draft.recordId}/finalize`, { requestId: crypto.randomUUID(), patientId: v.patientId, encounterId: v.encounterId, versionNumber: 1, attemptNumber: 1, expectedRevision: draft.revision })
  await openPatient(page, v)
  await button(nav(page), /^過去の記録/).click()
  await page.locator(`article[data-record-id="${draft.recordId}"]`).getByRole('button', { name: /版|引用した値を見る/ }).first().click()
  await page.getByRole('region', { name: /^版の一覧/ }).getByRole('row').filter({ hasText: '第1版' }).getByRole('button', { name: 'この版を開く' }).click()
  await button(page, 'この版を印刷する').click()
  const dialog = page.getByRole('dialog').filter({ has: page.getByRole('button', { name: '印刷する', exact: true }) })
  const radio = dialog.getByRole('radio', { name: /^紹介・情報提供/ })
  const select = dialog.getByRole('combobox')
  await expect(radio.or(select).first()).toBeVisible()
  if ((await radio.count()) > 0) await radio.check()
  else await select.selectOption({ label: '紹介・情報提供' })

  const prints = /^\/api\/records\/[^/]+\/versions\/[^/]+\/prints$/
  const held = await holdExcept(page, 'POST', prints)
  await loginByScreen(other, 'dev-clerk', { exact: true })
  await pressRefused(page, 'POST', prints, button(dialog, '印刷する'))
  held.release()
  await expectEnded(page, v, '医師Aの訴え')
  expect(await page.evaluate(() => (window as unknown as { zeroPrints: number }).zeroPrints), '断られたのに、印刷の画面を開いた').toBe(0)
  await page.emulateMedia({ media: 'print' })
  expect(await page.evaluate(() => document.body.innerText), '紙に患者の情報が写る').not.toMatch(new RegExp(`${v.name}|${v.number}|医師Aの`))
  await page.emulateMedia({ media: null })
  await expectUsable(other, '医事職員', v)
})
