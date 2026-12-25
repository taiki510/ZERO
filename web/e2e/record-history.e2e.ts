// 過去の記録の閲覧の通し試験（#424。リスクA。REQ-302 の1・2・4、HZ-006・007）。本物のブラウザと手元で起動したアプリで確かめる。
//   2つのタブで、同じ読みの別の患者 P1・P1'（カナが同じで生年月日が違う。docs/requirements/representative-cases.md）の過去の記録を開き、
//   それぞれのタブに、自分の患者の記録だけが出る。閲覧は P1' の記録・受付を何も変えない（CASE-01-S1）。
// 準備（流れの外。API）：医事職員が2人の患者と受付を作り、医師が1件ずつ記録を確定する。架空の患者だけを使う。画面の大きさは 1366×768。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e。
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

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })

type Visit = { kana: string; patientId: string; encounterId: string; text: string }

/** 準備：医事職員として、同じ読みで生年月日の違う2人の患者と、担当医 dev-doctor の受付を作る。 */
async function prepareVisits(page: Page): Promise<[Visit, Visit]> {
  const kana = uniqueKana()
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const physician = options.physicians.find((p) => p.displayName === '架空 医師')
  expect(physician, '担当医 dev-doctor が受付の選択肢にない').toBeDefined()
  const make = async (birthDate: string, text: string): Promise<Visit> => {
    const patient = await apiOk(page, 'POST', '/api/patients', {
      requestId: crypto.randomUUID(), name: '試験 太郎', nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null,
      duplicateDecision: null,
    })
    const encounter = await apiOk(page, 'POST', '/api/encounters', {
      requestId: crypto.randomUUID(),
      patientId: patient.patientId,
      departmentId: options.departments.find((d) => d.name === '内科')!.id,
      attendingPhysician: physician!.staffId,
      visitKind: 'first',
      identityLinkAcknowledged: false,
    })
    return { kana, patientId: String(patient.patientId), encounterId: String(encounter.encounterId), text }
  }
  const p1 = await make('1975-04-05', `P1の訴え-${Math.random().toString(36).slice(2, 8)}`)
  const p1b = await make('1975-04-06', `P1'の訴え-${Math.random().toString(36).slice(2, 8)}`)
  return [p1, p1b]
}

/** 準備：医師として、受付の記録を書いて確定する（診察の開始は受付の操作で、ここでは記録の確定だけを使う）。 */
async function finalizeRecord(page: Page, visit: Visit): Promise<void> {
  const created = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/records`, { requestId: crypto.randomUUID(), patientId: visit.patientId, recordType: 'physician_soap' })
  const encounter = await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}`)
  const saved = await apiOk(page, 'PUT', `/api/records/${String(created.recordId)}/draft`, {
    patientId: visit.patientId, encounterId: visit.encounterId, versionNumber: 1, attemptNumber: 1, expectedRevision: created.revision, clinicalAt: encounter.acceptedAt,
    subjective: visit.text, objective: '', assessment: '', plan: '',
  })
  await apiOk(page, 'POST', `/api/records/${String(created.recordId)}/finalize`, {
    requestId: crypto.randomUUID(), patientId: visit.patientId, encounterId: visit.encounterId, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision,
  })
}

/** 受付一覧から、その患者の受付の行（生年月日で、同じ読みのもう1人と見分ける）を開き、行き先の「過去の記録」を開く。 */
async function openHistory(page: Page, visit: Visit, birthText: string): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.kana }).filter({ hasText: birthText })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  // 行の Enter は、患者を開いて診察画面を出す。開いている患者の過去の記録は、左の行き先から開く（受付のある患者なので、理由は求められない）。
  await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(birthText)
  await nav(page).getByRole('button', { name: /過去の記録/ }).click()
  await expect(page.getByRole('heading', { level: 1, name: /過去の記録：/ })).toBeVisible()
}

test('REQ-302・HZ-006・007：2つのタブで P1 と P1\' の過去の記録を開くと、それぞれのタブに自分の患者の記録だけが出て、閲覧は記録・受付を変えない', async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const [p1, p1b] = await prepareVisits(page)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await finalizeRecord(page, p1)
  await finalizeRecord(page, p1b)
  const before = await apiOk(page, 'GET', `/api/encounters/${p1b.encounterId}/records`)
  const statusBefore = String((await apiOk(page, 'GET', `/api/encounters/${p1b.encounterId}`)).status)

  // タブ1で P1、タブ2で P1' の過去の記録を開く（同じ利用者・同じ Cookie の2つのタブ）。
  await openHistory(page, p1, '1975/04/05')
  const tab2 = await page.context().newPage()
  await tab2.goto('/')
  await openHistory(tab2, p1b, '1975/04/06')

  const list1 = page.getByRole('list', { name: /診療の日時の新しい順/ })
  await expect(list1).toContainText(p1.text)
  await expect(list1).not.toContainText(p1b.text)
  await expect(page.getByRole('heading', { level: 1, name: /過去の記録：/ })).toContainText('試験')
  const list2 = tab2.getByRole('list', { name: /診療の日時の新しい順/ })
  await expect(list2).toContainText(p1b.text)
  await expect(list2).not.toContainText(p1.text)
  // 行は、その患者の記録だけ（行に持たせた患者ID）。
  for (const [tab, visit] of [[page, p1], [tab2, p1b]] as const) {
    const ids = await tab.locator('.history-list article').evaluateAll((nodes) => nodes.map((n) => n.getAttribute('data-patient-id')))
    expect(ids).toEqual([visit.patientId])
  }

  // 閲覧は何も変えない（CASE-01-S1）：P1' の記録・受付の状態は読む前と同じ。
  const after = await apiOk(page, 'GET', `/api/encounters/${p1b.encounterId}/records`)
  expect(after).toEqual(before)
  expect(String((await apiOk(page, 'GET', `/api/encounters/${p1b.encounterId}`)).status)).toBe(statusBefore)
})
