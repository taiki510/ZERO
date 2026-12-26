// 処方の訂正・取消の画面の知らせが、1366×768 で見える所に出ることの通し試験（#1071。docs/specs/prescriptions-ui.md 14.10・14.13。PR #1164 の画面の確認の U1・U2）。
// 画面の試験（jsdom）は配置を計算しないので、見えるかどうかはここで測る。実装者が足した試験（受入テストは prescription-corrections.e2e.ts）。
// 準備（患者・受付・処方・記録の確定）は API で行う。架空の患者だけを使う（同じ読みのカナは毎回ちがう値）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e prescription-corrections-notices
import type { Locator, Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { loginByScreen } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

test.use({ viewport: { width: 1366, height: 768 } })

type Json = Record<string, unknown>
type Visit = { number: string; patientId: string; encounterId: string }
type Drug = { name: string; code: string; releaseId: string; units: { code: string }[] }

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
const uniqueKana = () => `カクウ ${Array.from({ length: 6 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')}`

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, { method, headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' }, data: body === undefined ? undefined : JSON.stringify(body) })
  const text = await response.text()
  expect(response.status(), `${method} ${path} ${text}`).toBeLessThan(400)
  return (text === '' ? {} : JSON.parse(text)) as Json
}

/** 準備：受付1件と、行の多い確定した処方。終わると医師でログインしている。 */
async function prepare(page: Page, birthDate: string, count: number): Promise<{ v: Visit; prescriptionId: string }> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: '試験 太郎', nameKana: uniqueKana(), birthDate, sex: 'male', postalCode: null, address: null, phone: null })
  const patientId = String(patient.patientId)
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId, departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'first', identityLinkAcknowledged: false,
  })
  const v = { number: String(patient.patientNumber).padStart(7, '0'), patientId, encounterId: String(encounter.encounterId) }
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await loginByScreen(page, 'dev-doctor')

  const own = { patientId, encounterId: v.encounterId }
  const drugs = ((await apiOk(page, 'GET', '/api/order-masters/drugs?q=ZX&limit=50')).items as Drug[]).filter((d) => d.units.some((u) => u.code === 'tablet'))
  const usage = ((await apiOk(page, 'GET', '/api/order-masters/usages')).items as { code: string; releaseId: string; timesPerDay: number | null; durationKind: string }[]).find((u) => u.durationKind === 'days' && u.timesPerDay === 3)!
  const lines = Array.from({ length: count }, (_, i) => ({
    lineNo: i + 1, drugReleaseId: drugs[i % drugs.length].releaseId, drugCode: drugs[i % drugs.length].code, dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' },
    usageReleaseId: usage.releaseId, usageCode: usage.code, duration: { kind: 'days', value: '28' }, note: '',
  }))
  await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/start-examination`, { patientId })
  const created = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId })
  const path = `/api/prescriptions/${String(created.prescriptionId)}`
  const numbers = { versionNumber: 1, attemptNumber: 1 }
  const saved = await apiOk(page, 'PUT', `${path}/draft`, { ...own, ...numbers, expectedRevision: created.revision, dispensing: 'outside', lines })
  await apiOk(page, 'POST', `${path}/finalize`, { ...own, ...numbers, requestId: crypto.randomUUID(), expectedRevision: saved.revision, acknowledgedNoteLines: [] })
  return { v, prescriptionId: String(created.prescriptionId) }
}

async function openExam(page: Page, v: Visit): Promise<void> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: v.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${v.number}`) })).toBeVisible()
}

const rxPanel = (page: Page) => page.getByRole('tabpanel', { name: /^処方/ })
const box = async (l: Locator) => (await l.boundingBox())!

test('PC-V10（保存の失敗の見え方だけ）・14.10：1366×768 で、4行の訂正の下書きの［下書きを保存する］が失敗したら知らせが見えてフォーカスが移り、自動の保存の失敗は、書いている欄を隠さずフォーカスも奪わずに見える。保存できたら消える', async ({ page }) => {
  test.setTimeout(180000)
  const { v } = await prepare(page, '1975-07-01', 4)
  await openExam(page, v)
  await page.getByRole('tablist', { name: '指示の面' }).getByRole('tab', { name: /^処方/ }).click()
  await rxPanel(page).getByRole('button', { name: '訂正する' }).click()
  const reason = rxPanel(page).getByRole('textbox', { name: /訂正の理由/ })
  await reason.fill('架空の理由：1回量の入力の誤り')

  const drafts = '**/api/prescriptions/*/draft'
  await page.route(drafts, (route) => route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{"status":500}' }))
  const unsaved = rxPanel(page).getByText('保存できませんでした。この画面の入力は、まだ保存されていません。').and(rxPanel(page).locator('p'))

  // ① 押した失敗：カードの下のボタンを押した後に、理由の文が見える
  await rxPanel(page).getByRole('button', { name: '下書きを保存する' }).click()
  const told = rxPanel(page).getByText('保存できませんでした。時間をおいてもう一度試してください。')
  await expect(told).toBeInViewport({ ratio: 1 })
  await expect.poll(() => page.evaluate(() => document.activeElement?.textContent ?? '')).toContain('保存できませんでした')
  await snap(page, 'save-refused')

  // ② 自動の保存の失敗：どの行を書いていても、失敗が見え、書いている欄が隠れず、フォーカスが動かない
  const amounts = rxPanel(page).getByLabel('量', { exact: true })
  for (let i = 0; i < 4; i++) {
    const at = amounts.nth(i)
    await at.scrollIntoViewIfNeeded()
    const failedAgain = page.waitForResponse((r) => r.url().endsWith('/draft') && r.status() === 500, { timeout: 10000 })
    await at.fill(String(i + 2))
    await failedAgain
    await expect(unsaved, `行${i + 1}：保存の失敗が見えない`).toBeInViewport({ ratio: 1 })
    await expect(at).toBeFocused()
    await expect(at, `行${i + 1}：書いている欄が見えない`).toBeInViewport({ ratio: 1 })
    await expect.poll(async () => {
      const [line, field] = [await box(unsaved), await box(at)]
      return field.y + field.height <= line.y || field.y >= line.y + line.height
    }, `行${i + 1}：知らせが書いている欄を隠した`).toBe(true)
  }
  await snap(page, 'autosave-refused')

  // ③ 保存できたら、失敗の文が残らない
  await page.unroute(drafts)
  await amounts.nth(3).fill('6')
  await expect(rxPanel(page).getByText(/^保存しました（/)).toBeVisible({ timeout: 10000 })
  await expect(rxPanel(page).getByText(/保存できませんでした/)).toHaveCount(0)
})

test('HZ-140・14.13：1366×768 で、処方の残る「診察終了」の受付の記録を取消すと、残る処方を取消すよう頼む文と［処方の面を開く］の全体が見え、フォーカスがボタンに移り、Enter で処方の面が開く', async ({ page }) => {
  test.setTimeout(180000)
  const { v } = await prepare(page, '1975-07-02', 2)
  const own = { patientId: v.patientId, encounterId: v.encounterId }
  const detail = await apiOk(page, 'GET', `/api/encounters/${v.encounterId}`)
  const record = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/records`, { requestId: crypto.randomUUID(), patientId: v.patientId, recordType: 'physician_soap' })
  const saved = await apiOk(page, 'PUT', `/api/records/${String(record.recordId)}/draft`, { ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: record.revision, clinicalAt: detail.acceptedAt, subjective: '架空の訴え\n'.repeat(8), objective: '', assessment: '架空の評価', plan: '架空の計画' })
  await apiOk(page, 'POST', `/api/records/${String(record.recordId)}/finalize`, { requestId: crypto.randomUUID(), ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })

  await openExam(page, v)
  const card = page.getByRole('region', { name: '記録（SOAP）' }).getByRole('article').first()
  await card.getByRole('button', { name: '取消にする' }).click()
  const d = page.getByRole('dialog', { name: '記録を取消にする' })
  await d.getByLabel(/取消の理由/).fill('架空の理由：別の患者の受付で書いた')
  await d.getByRole('button', { name: '取消にする' }).click()
  await expect(d).toBeHidden()

  const open = page.getByRole('region', { name: '記録（SOAP）' }).getByRole('button', { name: '処方の面を開く' })
  await expect(open).toBeFocused()
  await expect(open).toBeInViewport({ ratio: 1 })
  await expect(page.getByText('別の患者のものなら、確定した処方は取消に、下書きは破棄してください。')).toBeInViewport({ ratio: 1 })
  await snap(page, 'record-voided-with-prescription')
  await page.keyboard.press('Enter')
  await expect(rxPanel(page)).toBeVisible()
  await expect.poll(() => page.evaluate(() => document.activeElement?.textContent ?? '')).toContain('処方1')
})
