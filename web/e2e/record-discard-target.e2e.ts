// #1173 のレビューの直し（HZ-187）：破棄の窓を開いた後に、開いている下書きが別のものに替わったら、替わった後の下書きを破棄しない。
// サーバーは、書き手と値がそろった破棄を断らないので、別の画面の下書きがサーバーに残ることを、本物のサーバーで見る。
// 細かい分かれ（残る下書きがない場合など）は web/src/records/discardRewrite.impl.test.tsx が受け持つ。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep 'HZ-187'
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
const uniqueKana = () => `カクウ ${Array.from({ length: 5 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')}`

type Json = Record<string, unknown>
type Draft = { recordId: string; revision: number; versionNumber: number; attemptNumber: number; clinicalAt: string; subjective: string }

async function api(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  return (await response.json()) as Json
}

const subjective = (page: Page) => page.getByLabel('S（患者の訴え）')
const draftsOf = async (page: Page, encounterId: string) => (await api(page, 'GET', `/api/encounters/${encounterId}/records`)).myDrafts as Draft[]

/** 医事職員として架空の患者と受付を作り、医師でログインし直して診察画面を開き、S に書いて保存する。 */
async function openWithDraft(page: Page, text: string): Promise<{ patientId: string; encounterId: string; draft: Draft }> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const options = (await api(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: '試験 太郎', nameKana: uniqueKana(), birthDate: '1975-04-05', sex: 'male', postalCode: null, address: null, phone: null })
  const encounter = await api(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: patient.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  const encounterId = String(encounter.encounterId)
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
  await loginByScreen(page, 'dev-doctor')

  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: String(patient.patientNumber).padStart(7, '0') })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(subjective(page)).toBeVisible()
  const start = page.getByRole('button', { name: '診察を始める' })
  await expect(start).toBeVisible()
  await start.click()
  await expect(subjective(page)).toBeEditable()
  await subjective(page).fill(text)
  await page.getByRole('button', { name: '下書きを保存する' }).click()
  await expect(page.getByText(/^保存しました（/)).toBeVisible()
  return { patientId: String(patient.patientId), encounterId, draft: (await draftsOf(page, encounterId))[0]! }
}

for (const how of ['破棄', '確定'] as const) {
  for (const when of ['届く前', '届いた後'] as const) {
    test(`HZ-187：別の画面で下書きを${how}して新しい下書きを書いた。書き足しの保存の応答が${when}に［破棄する］を押しても、新しい下書きは破棄されずに残る`, async ({ page }) => {
      test.setTimeout(240000)
      const { patientId, encounterId, draft } = await openWithDraft(page, '最初の架空の訴え')
      const target = { patientId, encounterId }

      // 書き足しの保存を、別の画面の操作が終わるまでサーバーへ送らず、応答も合図まで返さない
      let send = () => {}
      let answer = () => {}
      const mayAnswer = new Promise<void>((resolve) => (answer = resolve))
      const maySend = new Promise<void>((resolve) => (send = resolve))
      const statuses: number[] = []
      await page.route(`**/api/records/${draft.recordId}/draft`, async (route) => {
        await maySend
        const response = await route.fetch()
        statuses.push(response.status())
        await mayAnswer
        await route.fulfill({ response })
      })
      const discards: string[] = []
      page.on('request', (r) => {
        if (r.url().endsWith('/discard')) discards.push(r.url())
      })

      await subjective(page).click()
      await page.keyboard.press('End')
      await page.keyboard.type('に書き足した文')
      const button = page.getByRole('button', { name: '下書きを破棄する' })
      await button.focus() // 欄を離れると保存が送られる
      await button.press('Enter')
      const dialog = page.getByRole('dialog', { name: '下書きを破棄する' })
      await dialog.getByLabel(/破棄の理由/).fill('架空の理由：最初の文を捨てる')

      // 別の画面（同じ医師）での操作
      if (how === '破棄')
        await api(page, 'POST', `/api/records/${draft.recordId}/discard`, { ...target, versionNumber: draft.versionNumber, attemptNumber: draft.attemptNumber, expectedRevision: draft.revision, reason: '架空の理由：別の画面' })
      else await api(page, 'POST', `/api/records/${draft.recordId}/finalize`, { requestId: crypto.randomUUID(), ...target, versionNumber: draft.versionNumber, attemptNumber: draft.attemptNumber, expectedRevision: draft.revision })
      const created = await api(page, 'POST', `/api/encounters/${encounterId}/records`, { requestId: crypto.randomUUID(), patientId, recordType: 'physician_soap' })
      await api(page, 'PUT', `/api/records/${String(created.recordId)}/draft`, { ...target, versionNumber: 1, attemptNumber: 1, expectedRevision: created.revision, clinicalAt: draft.clinicalAt, subjective: '別の画面で書いた残すべき文', objective: '', assessment: '', plan: '' })
      send()

      const press = () => dialog.getByRole('button', { name: '破棄する' }).click()
      if (when === '届く前') {
        await press()
        answer()
      } else {
        answer()
        // 窓の後ろの欄が、別の画面の下書きに替わるのを待ってから押す
        await expect(page.locator('textarea').filter({ hasText: '別の画面で書いた残すべき文' })).toHaveCount(1)
        await press()
      }

      await expect(dialog).toBeHidden()
      expect(statuses).toEqual([409])
      expect(discards, '画面が破棄を送らないこと').toEqual([])
      expect((await draftsOf(page, encounterId)).map((d) => [d.recordId, d.subjective])).toEqual([[created.recordId, '別の画面で書いた残すべき文']])
      await expect(page.getByText(/今の操作では何も破棄していません。今は別の下書きを開いています/)).toBeVisible()
      await expect(page.getByText(/下書きを破棄しました/)).toHaveCount(0)
      await expect(subjective(page)).toHaveValue('別の画面で書いた残すべき文')
    })
  }
}

// #1201（実装前の受入テスト。qa）：破棄の窓を開く「前」に替わる場面。細かい分かれは web/src/records/discardSeenDraft.acceptance.test.tsx。
for (const by of ['マウスで押している間', 'ボタンへ移って Enter を押す直前'] as const) {
  test(`HZ-187：別の画面で下書きを破棄して書き直した。［下書きを破棄する］を${by}に欄が替わっても、書き直した下書きは破棄されず、知らせが見える。開き直した窓で別の下書きだと分かる（#1201）`, async ({ page }) => {
    test.setTimeout(240000)
    const { patientId, encounterId, draft } = await openWithDraft(page, '頭が重いという架空の訴え')
    const target = { patientId, encounterId }
    const other = 'せきが続くという架空の訴え'

    // 書き足しの保存を、別の画面の操作が終わるまでサーバーへ送らない
    let send = () => {}
    const maySend = new Promise<void>((resolve) => (send = resolve))
    await page.route(`**/api/records/${draft.recordId}/draft`, async (route) => {
      await maySend
      await route.continue()
    })
    const discards: string[] = []
    page.on('request', (r) => {
      if (r.url().endsWith('/discard')) discards.push(r.url())
    })
    const button = page.getByRole('button', { name: '下書きを破棄する' })
    const dialog = page.getByRole('dialog', { name: '下書きを破棄する' })
    const mouse = by === 'マウスで押している間'

    await subjective(page).click()
    await page.keyboard.press('End')
    await page.keyboard.type('に書き足した文')
    const saveSent = page.waitForRequest((r) => r.method() === 'PUT' && r.url().endsWith(`/api/records/${draft.recordId}/draft`))
    if (mouse) {
      await button.hover()
      await page.mouse.down()
    } else await button.focus()
    await saveSent

    // 別の画面（同じ医師）：見ていた下書きを破棄し、新しい下書きを書いて保存する
    await api(page, 'POST', `/api/records/${draft.recordId}/discard`, { ...target, versionNumber: draft.versionNumber, attemptNumber: draft.attemptNumber, expectedRevision: draft.revision, reason: '架空の理由：別の画面' })
    const created = await api(page, 'POST', `/api/encounters/${encounterId}/records`, { requestId: crypto.randomUUID(), patientId, recordType: 'physician_soap' })
    await api(page, 'PUT', `/api/records/${String(created.recordId)}/draft`, { ...target, versionNumber: 1, attemptNumber: 1, expectedRevision: created.revision, clinicalAt: draft.clinicalAt, subjective: other, objective: '', assessment: '', plan: '' })
    send()
    await expect(subjective(page)).toHaveValue(other)

    if (mouse) {
      await button.hover() // 欄が替わると、隣の保存の状態の文が消えてボタンが横に動く。空振りで通らないよう、ボタンの上で離す
      await page.mouse.up()
    } else await page.keyboard.press('Enter')
    await page.waitForTimeout(500) // 窓が開くなら開ききる間
    if (await dialog.isVisible()) {
      // 窓が開いたら、文を読まずに最後まで進めても、替わった後の下書きは破棄されないこと
      await dialog.getByLabel(/破棄の理由/).fill('架空の理由')
      await dialog.getByRole('button', { name: '破棄する' }).click()
      await expect(dialog).toBeHidden()
    }
    expect(discards.filter((url) => url.includes(String(created.recordId))), '見ていない下書きへ破棄を送らないこと').toEqual([])
    expect((await draftsOf(page, encounterId)).map((d) => [d.recordId, d.subjective])).toEqual([[created.recordId, other]])
    await expect(page.getByText(/今は[^。]*下書き[^。]*を開いています/)).toBeInViewport({ ratio: 1 })

    // 知らせを読んだ後に押し直す：窓の文だけで、見ていた下書きとは別のものだと分かる
    await expect(async () => {
      if (!(await dialog.isVisible())) await button.click()
      await expect(dialog).toBeVisible({ timeout: 1000 })
    }).toPass({ timeout: 15000 })
    await expect(dialog).toContainText(/せきが続く|別の画面で|別の下書き/)
  })
}

// #1201（実装の試験。開発担当）：別の下書きに替わっていないときは、押し始めてから離すまでに保存の状態の文が変わっても、1回で窓が開く。
test('欄を書いていて［下書きを破棄する］をマウスで押す：押している間に保存が進んでもボタンが動かず、1回で窓が開く。破棄の後のフォーカスは「破棄しました」の知らせにある（#1201）', async ({ page }) => {
  test.setTimeout(240000)
  const { encounterId, draft } = await openWithDraft(page, '頭が重いという架空の訴え')
  let send = () => {}
  const maySend = new Promise<void>((resolve) => (send = resolve))
  await page.route(`**/api/records/${draft.recordId}/draft`, async (route) => {
    await maySend
    await route.continue()
  })
  const button = page.getByRole('button', { name: '下書きを破棄する' })
  const bar = page.locator('footer')
  await subjective(page).click()
  await page.keyboard.press('End')
  await page.keyboard.type('に書き足した文')
  await expect(bar.getByText('保存していない変更があります')).toBeVisible()
  const at = await button.boundingBox()
  await button.hover()
  await page.mouse.down()
  await expect(bar.getByText('保存しています…')).toBeVisible()
  expect(await button.boundingBox()).toEqual(at)
  send()
  await expect(bar.getByText(/^保存しました（/)).toBeVisible()
  expect(await button.boundingBox()).toEqual(at)
  await page.mouse.up()

  const dialog = page.getByRole('dialog', { name: '下書きを破棄する' })
  await expect(dialog).toBeVisible()
  await expect(dialog).not.toContainText('別の下書き')
  await dialog.getByLabel(/破棄の理由/).fill('架空の理由')
  await dialog.getByRole('button', { name: '破棄する' }).click()
  await expect(dialog).toBeHidden()
  await expect(page.getByText(/下書きを破棄しました（/)).toBeInViewport({ ratio: 1 })
  await expect(page.locator(':focus')).toContainText('下書きを破棄しました（')
  expect(await draftsOf(page, encounterId)).toEqual([])
})
