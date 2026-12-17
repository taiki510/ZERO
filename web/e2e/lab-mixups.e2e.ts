// 検査の指示の画面の取り違えの通し試験（#532。リスクA。docs/specs/lab-orders-ui.md 3節・16節）。web/e2e/prescription-mixups.e2e.ts と同じ形。
// 本物のブラウザと手元で起動したアプリで、次を確かめる。
//   3節（LU-1・LU-5、HZ-101）：2つのタブで同じ読みの別の患者 P1・P1' の診察画面を開き、P1' のタブの検査の面で確定した指示は P1 にできず、逆も同じ。
//     確定の確かめ（画面L2）には、そのタブの患者の患者IDが出る。確定の要求がもう片方の患者・受付を名指ししてしまう（古い画面のまね）と、サーバーが断り（LU-4）、どちらにも指示が増えない。
//   LU-7・REQ-410 の5：看護師が予診の画面を開くと、段L5「本日の検査」の見出しに開いている患者が出て、その受付に当たる指示だけが出る。
//     同じ読みの P1' の予診の画面には P1 の検査が出ない。受付一覧の行の状態の列に「本日の検査あり」が、当たる受付の行にだけ出る。
// 架空の患者だけを使う（同じ読みのカナを2人に付け、ほかの試験と重ならないよう毎回ちがう値にする）。画面の大きさは 1366×768。
// 開発用の架空の検査マスタ（出典 ZERO架空マスタ）の検査を API（GET /api/order-masters/lab-tests）で選んで使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep LU（CI は ci.yml の e2e）。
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
  const text = await response.text()
  return { status: response.status(), json: (text === '' ? {} : JSON.parse(text)) as Json }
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

type Visit = { kana: string; number: string; patientId: string; encounterId: string }

/** 準備（流れの外。API）：医事職員として、架空の患者と、担当医 dev-doctor（架空 医師）の受付を作る。 */
async function prepareVisit(page: Page, kana: string, birthDate: string, name: string): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const first = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null })
  let patient = first.json
  if (first.status === 409) {
    const candidates = ((first.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
    patient = await apiOk(page, 'POST', '/api/patients', {
      requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null,
      duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds: candidates },
    })
  } else {
    expect(first.status).toBeLessThan(400)
  }
  const physician = options.physicians.find((p) => p.displayName === '架空 医師')
  expect(physician, '担当医 dev-doctor が受付の選択肢にない').toBeDefined()
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: patient.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: physician!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  return { kana, number: String(patient.patientNumber).padStart(7, '0'), patientId: String(patient.patientId), encounterId: String(encounter.encounterId) }
}

type LabTest = { name: string; code: string; releaseId: string; specimen: string }

/** 開発用の架空の検査マスタから、血液の検査を1つ選ぶ（名前は画面の検索に使う）。 */
async function pickTest(page: Page, skip: string[] = []): Promise<LabTest> {
  const items = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as LabTest[]
  const t = items.find((x) => x.specimen === 'blood' && !skip.includes(x.code))
  expect(t, '架空の検査マスタに血液の検査がない').toBeDefined()
  return t!
}

async function openExam(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${visit.number}`) })).toBeVisible()
}

async function startExamination(page: Page): Promise<void> {
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
}

/** 画面の検査の面で、新しい指示を書き、検査を1つ足し、次回の受診時・外注を選び、確かめて確定する。確かめの画面に visit の患者IDが出ることを確かめる（LU-5）。 */
async function orderAndFinalize(page: Page, visit: Visit, labTest: LabTest): Promise<void> {
  await page.getByRole('tab', { name: /^検査(（|$)/ }).click()
  const panel = page.getByRole('tabpanel')
  await panel.getByRole('button', { name: '新しい検査の指示を書く' }).click()
  const box = panel.getByRole('combobox', { name: '検査を足す' })
  await box.fill(labTest.code)
  await page.getByRole('option', { name: new RegExp(labTest.code) }).first().click()
  await expect(panel.getByRole('cell', { name: labTest.name, exact: true }).last()).toBeVisible()
  await panel.getByRole('radio', { name: '次回の受診時' }).last().check()
  await panel.getByRole('radio', { name: '外注' }).last().check()
  await panel.getByRole('button', { name: '内容を確かめて確定する' }).last().click()
  const dialog = page.getByRole('dialog', { name: '検査の指示を確定する' })
  await expect(dialog).toContainText(`患者ID ${visit.number}`)
  await expect(dialog).toContainText(labTest.name)
  await dialog.getByRole('button', { name: '確定する' }).click()
}

type LabList = { finalized: { labOrderId: string; items: { code: string }[] }[]; myDrafts: { labOrderId: string }[] }

async function labOf(page: Page, encounterId: string): Promise<LabList> {
  return (await apiOk(page, 'GET', `/api/encounters/${encounterId}/lab-orders`)) as unknown as LabList
}

test("LU-1・LU-5・HZ-101・REQ-410 の3：2つのタブで同じ読みの P1・P1' の診察画面を開き、P1' のタブで確定した検査の指示は P1 にできず、逆も同じ。名指しを取り違えた確定はどちらにも書かれない", async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, '1972-04-05', '試験 検査')
  const p1dash = await prepareVisit(page, kana, '1972-04-06', '試験 検査')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const a = await pickTest(page)
  const b = await pickTest(page, [a.code])
  await openExam(page, p1)
  await startExamination(page)
  const tab2 = await page.context().newPage()
  await tab2.goto('/')
  await openExam(tab2, p1dash)
  await startExamination(tab2)

  // ① P1' のタブで確定する。P1 の受付には指示ができない
  await orderAndFinalize(tab2, p1dash, a)
  await expect(tab2.getByText(/検査の指示を確定しました/)).toBeVisible()
  expect((await labOf(page, p1dash.encounterId)).finalized).toHaveLength(1)
  expect((await labOf(page, p1.encounterId)).finalized).toHaveLength(0)
  expect((await labOf(page, p1.encounterId)).myDrafts).toHaveLength(0)

  // ② 逆：開いたままの P1 のタブで確定する。P1' の指示は増えない
  await orderAndFinalize(page, p1, b)
  await expect(page.getByText(/検査の指示を確定しました/)).toBeVisible()
  expect((await labOf(page, p1.encounterId)).finalized.map((f) => f.items[0].code)).toEqual([b.code])
  expect((await labOf(page, p1dash.encounterId)).finalized.map((f) => f.items[0].code)).toEqual([a.code])

  // ③ P1 のタブの確定の要求が P1' の患者・受付を名指ししてしまう（古い画面のまね）：サーバーが断り（LU-4 の文）、どちらにも増えない
  await page.route('**/api/lab-orders/*/finalize', async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    const body = route.request().postDataJSON() as Json
    await route.continue({ postData: JSON.stringify({ ...body, patientId: p1dash.patientId, encounterId: p1dash.encounterId }) })
  })
  await orderAndFinalize(page, p1, a)
  await expect(page.getByText(/この画面は、開いている患者・受付と合いません/).first()).toBeVisible()
  await page.unroute('**/api/lab-orders/*/finalize')
  expect((await labOf(page, p1.encounterId)).finalized).toHaveLength(1)
  expect((await labOf(page, p1dash.encounterId)).finalized).toHaveLength(1)
})

test("LU-7・REQ-410 の5：看護師の予診の画面の「本日の検査」は開いている患者の受付に当たる指示だけを出し、同じ読みの P1' には P1 の検査が出ない。受付一覧の「本日の検査あり」は当たる行にだけ出る", async ({ page }) => {
  test.setTimeout(180000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, '1972-05-05', '試験 採血')
  const p1dash = await prepareVisit(page, kana, '1972-05-06', '試験 採血')
  await logout(page)

  // 準備（流れの外。API。医師で）：P1 の受付に「当日」の指示を確定する（この受付に当たる）
  await loginByScreen(page, 'dev-doctor')
  const t = await pickTest(page)
  const created = await apiOk(page, 'POST', `/api/encounters/${p1.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: p1.patientId })
  const saved = await apiOk(page, 'PUT', `/api/lab-orders/${String(created.labOrderId)}/draft`, {
    patientId: p1.patientId, encounterId: p1.encounterId, expectedRevision: created.revision, timing: 'same_day', destination: 'inside',
    items: [{ itemNo: 1, testReleaseId: t.releaseId, testCode: t.code }],
  })
  await apiOk(page, 'POST', `/api/lab-orders/${String(created.labOrderId)}/finalize`, { requestId: crypto.randomUUID(), patientId: p1.patientId, encounterId: p1.encounterId, expectedRevision: saved.revision })
  await logout(page)

  await loginByScreen(page, 'dev-nurse')
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row1 = page.getByRole('row').filter({ hasText: p1.number })
  const row2 = page.getByRole('row').filter({ hasText: p1dash.number })
  await expect(row1.getByText('本日の検査あり', { exact: true })).toBeVisible()
  await expect(row2.getByText('本日の検査あり', { exact: true })).toHaveCount(0)

  // P1 の予診：段の見出しに P1 の患者ID、P1 の検査が出る
  await row1.click()
  await page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '予診を開く' }).click()
  const stage1 = page.getByRole('heading', { name: /^本日の検査/ })
  await expect(stage1).toContainText(`対象：患者ID ${p1.number}`)
  await expect(stage1).toContainText('1件')
  await expect(page.getByText(new RegExp(`血液：.*${t.name}`))).toBeVisible()

  // P1' の予診：P1 の検査は出ず、0件の文が出る
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await page.getByRole('row').filter({ hasText: p1dash.number }).click()
  await page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '予診を開く' }).click()
  const stage2 = page.getByRole('heading', { name: /^本日の検査/ })
  await expect(stage2).toContainText(`対象：患者ID ${p1dash.number}`)
  await expect(page.getByText('この受付に当たる検査の指示はありません')).toBeVisible()
  await expect(page.getByText(new RegExp(`血液：.*${t.name}`))).toHaveCount(0)
})
