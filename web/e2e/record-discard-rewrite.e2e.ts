// 実装前の受入テスト（#1173、リスクA）：診察の記録の下書きを破棄した後、同じ画面で書き直した文が、新しい下書きとして残る。
// 画面の細かい分かれは web/src/records/discardRewrite.acceptance.test.tsx が受け持つ。ここでは本物のサーバーとつないで、
// 書いた文がどの記録の下書きに入ったかと、破棄した記録が破棄のまま残ることを見る。架空の患者だけを使う（カナは毎回ちがう値にする）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep '#1173'
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  return { status: response.status(), json: (await response.json()) as Json }
}

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const r = await api(page, method, path, body)
  expect(r.status, `${method} ${path}`).toBeLessThan(400)
  return r.json
}

type Visit = { number: string; patientId: string; encounterId: string }
type Draft = { recordId: string; revision: number; clinicalAt: string; subjective: string; objective: string; assessment: string; plan: string }

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const subjective = (page: Page) => page.getByLabel('S（患者の訴え）')

/** 準備（API）：医事職員として架空の患者と受付を作り、医師でログインし直す。 */
async function prepareAsDoctor(page: Page): Promise<Visit> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: '試験 太郎', nameKana: uniqueKana(), birthDate: '1975-04-05', sex: 'male', postalCode: null, address: null, phone: null })
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: patient.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
  await loginByScreen(page, 'dev-doctor')
  return { number: String(patient.patientNumber).padStart(7, '0'), patientId: String(patient.patientId), encounterId: String(encounter.encounterId) }
}

/** 受付一覧から、その患者の受付の診察画面を開き、まだなら診察を始める。 */
async function openExam(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${visit.number}`) })).toBeVisible()
  await expect(subjective(page)).toBeVisible()
  const start = page.getByRole('button', { name: '診察を始める' })
  if (await start.isVisible()) await start.click()
  await expect(subjective(page)).toBeEditable()
}

async function draftsOf(page: Page, visit: Visit): Promise<Draft[]> {
  return (await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)).myDrafts as Draft[]
}

/** S に書いて保存し、作られた下書きを返す。 */
async function writeFirstDraft(page: Page, visit: Visit, text: string): Promise<Draft> {
  await subjective(page).fill(text)
  await page.getByRole('button', { name: '下書きを保存する' }).click()
  await expect(page.getByText(/^保存しました（/)).toBeVisible()
  const drafts = await draftsOf(page, visit)
  expect(drafts.map((d) => d.subjective)).toEqual([text])
  return drafts[0]!
}

async function discardByScreen(page: Page): Promise<void> {
  await page.getByRole('button', { name: '下書きを破棄する' }).click()
  const dialog = page.getByRole('dialog', { name: '下書きを破棄する' })
  await expect(dialog).toContainText('試験 太郎')
  await dialog.getByLabel(/破棄の理由/).fill('架空の理由：書き直す')
  await dialog.getByRole('button', { name: '破棄する' }).click()
  await expect(dialog).toBeHidden()
}

/** 書いた文が、破棄した記録とは別の、ただ1つの下書きに入って欄に残り、開き直しても出る。破棄した記録は、保存しようとしても破棄のまま断られる。 */
async function expectKeptInNewDraft(page: Page, visit: Visit, old: Draft, text: string): Promise<void> {
  // 自動の保存（最後の入力から3秒）を待つ
  await expect.poll(async () => (await draftsOf(page, visit)).map((d) => d.subjective), { timeout: 15000 }).toEqual([text])
  await expect(subjective(page)).toHaveValue(text)
  await expect(page.getByText(/この下書きは破棄されています/)).toHaveCount(0)
  const kept = (await draftsOf(page, visit))[0]!
  expect(kept.recordId).not.toBe(old.recordId)

  const refused = await api(page, 'PUT', `/api/records/${old.recordId}/draft`, {
    patientId: visit.patientId,
    encounterId: visit.encounterId,
    versionNumber: 1,
    attemptNumber: 1,
    expectedRevision: old.revision,
    clinicalAt: old.clinicalAt,
    subjective: '破棄した記録への書き込み',
    objective: '',
    assessment: '',
    plan: '',
  })
  expect(refused.status).toBe(409)
  expect(String(refused.json.type)).toContain('draft-discarded')

  await page.reload()
  await openExam(page, visit)
  await expect(subjective(page)).toHaveValue(text)
  expect((await draftsOf(page, visit)).map((d) => [d.recordId, d.subjective])).toEqual([[kept.recordId, text]])
}

test('#1173 受入条件1・2（S の欄だけ。HZ-110）：下書きを破棄した後、画面を開き直さずに書くと、新しい下書きとして自動で保存され、書いた文が残る。破棄した記録は破棄のまま', async ({ page }) => {
  test.setTimeout(240000)
  const visit = await prepareAsDoctor(page)
  await openExam(page, visit)
  const old = await writeFirstDraft(page, visit, '破棄する前の架空の訴え')
  await discardByScreen(page)
  await expect(page.getByText(/下書きを破棄しました/)).toBeVisible()
  await expect(subjective(page)).toHaveValue('')
  expect(await draftsOf(page, visit)).toHaveLength(0)

  await subjective(page).click()
  await page.keyboard.type('破棄の後に書いた架空の訴え')
  await expectKeptInNewDraft(page, visit, old, '破棄の後に書いた架空の訴え')
})

test('#1173 受入条件3（サーバーでは破棄が終わり、応答だけ届かない場合。HZ-110）：その後に書いた文が、破棄した記録でなく新しい下書きに残る', async ({ page }) => {
  test.setTimeout(240000)
  const visit = await prepareAsDoctor(page)
  await openExam(page, visit)
  const old = await writeFirstDraft(page, visit, '破棄する前の架空の訴え')
  const url = `**/api/records/${old.recordId}/discard`
  await page.route(url, async (route) => {
    const response = await route.fetch()
    expect(response.status()).toBe(200) // サーバーでは破棄が終わっている
    await route.abort('connectionreset')
  })
  await discardByScreen(page)
  await page.unroute(url)
  await expect.poll(async () => (await draftsOf(page, visit)).length).toBe(0)
  // 画面は、読み直して空の欄にしても、前の文を出したままでもよい。職員が知らせを読むくらいの間をおいて書く
  await page.waitForTimeout(1000)
  await expect(subjective(page)).toBeEditable()

  await subjective(page).click()
  await page.keyboard.press('ControlOrMeta+a')
  await page.keyboard.type('応答のない破棄の後に書いた架空の訴え')
  await expectKeptInNewDraft(page, visit, old, '応答のない破棄の後に書いた架空の訴え')
})
