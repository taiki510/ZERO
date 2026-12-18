// #848 の受入テスト（実装前。リスクA）：病名の取消の画面 U-5 と看護師の病名の読みを、本物のブラウザと手元で起動したアプリで通す。
// 画面の設計の正本は docs/specs/diseases-ui.md 14節（14.14 の DC-V1・DC-V2 の (d)・DC-V4・DC-V6・DC-V9）。API の形の正本は diseases.md 15.5。
//   DC-V2 (d)・S1：ブラウザの時計を翌日にして、前の日の受付（サーバーの今日の受付）を開き、その受付で付けた病名を取消す。前からある病名の注意とチェックが出て、
//     窓に「本日」が出ない（#928 の臨床安全 S1、HZ-152）。キーボードだけで取消し、フォーカスが完了の知らせにある（DC-V4）。
//   DC-V9・DU-8：2つのタブで同じ読みの P1・P1' を開き、P1' のタブの取消の前の読みに P1 の応答が届いても内容を出さない。取消の要求は開いている受付・患者を持ち、
//     名指しを取り違えた要求はサーバーが断り（409 disease-context-mismatch）、どちらの病名も取消にならない（HZ-125）。
//   DC-V1：1366×660 で、最も長い窓（前の受付から付いて版が3つ・送った受付が2つ・付け直せる受付なし・同じ読みの患者あり・長い氏名）の
//     患者の識別の項目・受付の行・操作の列が、開いた直後・内容を最後までスクロールした後・送信の間・結果が分からない間の4つの時点で見え続ける。
//   DC-V6・REQ-407 の6・3：看護師の予診の画面の段D6 に、取消した病名・版・操作が出ない。予診の入力の最初の欄が 1366×660 で見える。看護師の取消・取消の前の読みは 403。
// 準備（受付・病名・取消）は API で行う（同じ利用者・同じ Cookie）。架空の患者だけを使う（同じ読みのカナは毎回ちがう値）。
// 管理栄養士の段D6 は栄養指導の画面（M3-09）がまだないので範囲の外（14.15 の3）。DC-V5・DC-V7・DC-V8 は画面の試験（web/src/diseases/diseases.*.test.tsx・web/src/billing/billing.diseaseCancel.test.tsx）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(extra = ''): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}${extra}`
}

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json; text: string }> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  return { status: response.status(), json: (text === '' ? {} : JSON.parse(text)) as Json, text }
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
const panel = (page: Page) => page.getByRole('tabpanel')

type Visit = { kana: string; name: string; number: string; patientId: string; encounterId: string }

/** 準備（流れの外。API）：医事職員として、架空の患者と、担当医 dev-doctor（架空 医師）の受付を作る。kana を渡すと同じ読みの患者を作る。 */
async function prepareVisit(page: Page, kana: string, birthDate: string, name: string): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const body = { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null }
  const first = await api(page, 'POST', '/api/patients', body)
  let patient = first.json
  if (first.status === 409) {
    const candidates = ((first.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
    patient = await apiOk(page, 'POST', '/api/patients', { ...body, requestId: crypto.randomUUID(), duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds: candidates } })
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
  return { kana, name, number: String(patient.patientNumber).padStart(7, '0'), patientId: String(patient.patientId), encounterId: String(encounter.encounterId) }
}

async function serviceDateOf(page: Page, visit: Visit): Promise<string> {
  return String((await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}`)).serviceDate)
}

const slash = (date: string) => date.replaceAll('-', '/')

function daysBefore(date: string, days: number): string {
  const d = new Date(`${date}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() - days)
  return d.toISOString().slice(0, 10)
}

type Added = { diseaseId: string; versionId: string }

/** 準備（API。医師で）：マスタにない病名（架空の名前）を受付に付ける。 */
async function addDisease(page: Page, visit: Visit, text: string, o: { primary?: boolean; suspected?: boolean; outcomeOn?: string } = {}): Promise<Added> {
  const r = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/diseases`, {
    requestId: crypto.randomUUID(),
    patientId: visit.patientId,
    disease: {
      name: { coded: false, text },
      modifiers: [],
      startedOn: '2026-01-01',
      suspected: o.suspected ?? false,
      primary: o.primary ?? false,
      outcome: o.outcomeOn === undefined ? { kind: 'none' } : { kind: 'cured', on: o.outcomeOn },
    },
  })
  return { diseaseId: String(r.diseaseId), versionId: String(r.versionId) }
}

type DoctorList = { patientId: string; current: { diseaseId: string; displayName: string }[]; cancelled: { diseaseId: string; cancellation: { cause: string; encounterId: string } }[] }

async function doctorList(page: Page, visit: Visit): Promise<DoctorList> {
  return (await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/diseases`)) as unknown as DoctorList
}

async function openExam(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${visit.number}`) })).toBeVisible()
}

async function openDiseaseTab(page: Page): Promise<Locator> {
  const orderTabs = page.getByRole('tablist', { name: '指示の面' })
  await orderTabs.getByRole('tab', { name: /^病名/ }).click()
  await expect(orderTabs.getByRole('tab', { name: /^病名/ })).toHaveAttribute('aria-selected', 'true')
  return panel(page)
}

const cancelDialog = (page: Page) => page.getByRole('dialog', { name: '病名を取消にする' })

/** 病名の面の、その病名の行の［取消にする］を押し、取消の前の読みの内容が出るまで待つ。 */
async function openCancel(page: Page, name: string): Promise<Locator> {
  const p = await openDiseaseTab(page)
  await p.getByRole('row').filter({ hasText: name }).getByRole('button', { name: '取消にする' }).click()
  const d = cancelDialog(page)
  await expect(d).toBeVisible()
  return d
}

/** Tab を押して、target にフォーカスが来るまで進める（最大 max 回）。 */
async function tabUntil(page: Page, target: Locator, max = 12): Promise<void> {
  for (let i = 0; i < max; i++) {
    if (await target.evaluate((el) => el === document.activeElement)) return
    await page.keyboard.press('Tab')
  }
  await expect(target).toBeFocused()
}

const focusText = (page: Page) =>
  page.evaluate(() => {
    const a = document.activeElement
    return a === null || a === document.body ? '(body)' : (a.textContent ?? '')
  })

test('DC-V2 (d)（後の受付の版がない形。版がある形は画面の試験）・S1・DC-V4（取り違えだけ。その他と 409 の後は画面の試験）：ブラウザの時計を翌日にして前の日の受付を開き、その受付で付けた病名を取消す。前からある病名の注意とチェックが出て窓に「本日」が出ず、キーボードだけで取消でき、フォーカスは完了の知らせ', async ({ page }) => {
  test.setTimeout(240000)
  // 画面の「今日」をサーバーの今日の翌日にする（サーバーの今日の受付が、画面にとって前の日の受付になる）
  await page.clock.install({ time: new Date(Date.now() + 24 * 3600 * 1000) })
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareVisit(page, uniqueKana(), '1975-05-09', '試験 太郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const date = slash(await serviceDateOf(page, v))
  const added = await addDisease(page, v, '架空の取消を試す病名')
  await openExam(page, v)
  const p = await openDiseaseTab(page)
  const rowButton = p.getByRole('row').filter({ hasText: '架空の取消を試す病名' }).getByRole('button', { name: '取消にする' })
  await rowButton.focus()
  await page.keyboard.press('Enter')
  const d = cancelDialog(page)
  const mixup = d.getByRole('radio', { name: /取り違え/ })
  await expect(mixup).toBeVisible()
  await expect(d).toContainText(`${date} の受付で付いた病名です（今日付けた病名ではありません）。取消にすると、ほかの受付の版も含めて病名ごと外れます。`)
  await expect(d).toContainText(`この受付（${date}）`)
  await expect(d).toContainText(new RegExp(`操作している受付：${date} \\d\\d:\\d\\d 受付`))
  await expect(d).not.toContainText('本日')
  const ack = d.getByRole('checkbox', { name: '前の日・ほかの受付の版がある病名を、その版も含めて病名ごと取消にすることを確かめた' })
  await expect(ack).toBeVisible()

  // キーボードだけで：見出し → 区分 → 理由 → チェック → ［やめる］→［取消にする］（14.3）
  await expect(d.getByRole('heading', { name: '病名を取消にする' })).toBeFocused()
  await page.keyboard.press('Enter')
  await expect(d).toBeVisible()
  await tabUntil(page, mixup)
  await page.keyboard.press('Space')
  await expect(mixup).toBeChecked()
  const reason = d.getByLabel(/理由（1〜500文字/)
  await tabUntil(page, reason)
  await page.keyboard.type('架空の理由：同じ読みの別の患者に付けた')
  await tabUntil(page, ack)
  await page.keyboard.press('Space')
  await expect(ack).toBeChecked()
  const send = d.getByRole('button', { name: '取消にする' })
  await tabUntil(page, send)
  await page.keyboard.press('Enter')
  await expect(d).toBeHidden()

  await expect(panel(page).getByText(/さんの病名「架空の取消を試す病名」を取消にしました（\d\d:\d\d）。/)).toBeVisible()
  await expect(panel(page).getByText('正しい患者の病名は、まだ付いていません。ほかの患者へは写されません。正しい患者の受付を開いて、病名を付けてください。')).toBeVisible()
  await expect.poll(() => focusText(page)).toContain('を取消にしました')
  await expect(p.getByRole('row').filter({ hasText: '架空の取消を試す病名' }).getByRole('button', { name: '取消にする' })).toHaveCount(0)

  // サーバーに取消が1つ（区分は取り違え、操作した受付はこの受付）
  const list = await doctorList(page, v)
  expect(list.current.map((x) => x.diseaseId)).not.toContain(added.diseaseId)
  expect(list.cancelled.map((x) => ({ diseaseId: x.diseaseId, cause: x.cancellation.cause, encounterId: x.cancellation.encounterId }))).toEqual([
    { diseaseId: added.diseaseId, cause: 'mixup', encounterId: v.encounterId },
  ])
})

test("DC-V9（切り替えで窓が閉じ requestId が新しくなることは画面の試験）・DU-8・HZ-125：2つのタブで同じ読みの P1・P1' を開き、P1' のタブに P1 の取消の前の読みが届いても出さない。取消の要求は開いている患者・受付を持ち、名指しを取り違えた要求はどちらも取消にしない", async ({ page }) => {
  test.setTimeout(240000)
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, '1975-05-10', '試験 太郎')
  const p1dash = await prepareVisit(page, kana, '1975-05-11', '試験 太郎')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const d1 = await addDisease(page, p1, 'P1の架空病名')
  const d2 = await addDisease(page, p1dash, 'P1dashの架空病名')
  await openExam(page, p1)
  const tab2 = await page.context().newPage()
  await tab2.setViewportSize({ width: 1366, height: 768 })
  await tab2.goto('/')
  await openExam(tab2, p1dash)

  // ① P1' のタブの取消の前の読みを、P1 の病名・P1 の受付への読みにすり替える（古い画面・遅れた応答のまね）。内容を出さず［取消にする］を出さない
  await tab2.route('**/api/diseases/*/cancellation-preview*', async (route) => {
    const url = route.request().url().replace(d2.diseaseId, d1.diseaseId).replace(p1dash.encounterId, p1.encounterId)
    await route.continue({ url })
  })
  let d = await openCancel(tab2, 'P1dashの架空病名')
  await expect(d).toContainText('取消の前の確認を読み込めませんでした。［やめる］を押して、もう一度やり直してください。')
  await expect(d).not.toContainText('P1の架空病名')
  await expect(d.getByRole('button', { name: '取消にする' })).toHaveCount(0)
  await d.getByRole('button', { name: 'やめる' }).click()
  await expect(d).toBeHidden()
  await tab2.unroute('**/api/diseases/*/cancellation-preview*')

  // ② P1' のタブで P1' の病名を取消す。要求の URL・本文は P1' の病名・患者・受付。P1 の病名は残る
  d = await openCancel(tab2, 'P1dashの架空病名')
  await expect(d).toContainText(`患者ID ${p1dash.number}`)
  await d.getByRole('radio', { name: /取り違え/ }).check()
  await d.getByLabel(/理由（1〜500文字/).fill('架空の理由：同じ読みの別の患者に付けた')
  const sent = tab2.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/cancel'))
  await d.getByRole('button', { name: '取消にする' }).click()
  const req = await sent
  expect(new URL(req.url()).pathname).toBe(`/api/diseases/${d2.diseaseId}/cancel`)
  expect(req.postDataJSON()).toMatchObject({ patientId: p1dash.patientId, encounterId: p1dash.encounterId, versionId: d2.versionId, cause: 'mixup' })
  await expect(panel(tab2).getByText(/を取消にしました/)).toBeVisible()
  expect((await doctorList(page, p1)).current.map((x) => x.diseaseId)).toEqual([d1.diseaseId])
  expect((await doctorList(page, p1dash)).cancelled.map((x) => x.diseaseId)).toEqual([d2.diseaseId])

  // ③ P1 のタブの取消の要求が P1' の患者を名指ししてしまう：サーバーが断り、画面は「取消にしていません」と出して操作を止める。P1 の病名は残る
  await page.route('**/api/diseases/*/cancel', async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    const body = route.request().postDataJSON() as Json
    await route.continue({ postData: JSON.stringify({ ...body, patientId: p1dash.patientId }) })
  })
  d = await openCancel(page, 'P1の架空病名')
  await d.getByRole('radio', { name: /その他/ }).check()
  await d.getByLabel(/理由（1〜500文字/).fill('架空の理由：二重に付けた')
  await d.getByRole('button', { name: '取消にする' }).click()
  await expect(panel(page).getByText('この画面は、開いている患者・受付と合いません。病名は取消にしていません。受付一覧から開き直してください。')).toBeVisible()
  await expect(panel(page).getByRole('row').filter({ hasText: 'P1の架空病名' }).getByRole('button', { name: '取消にする' })).toBeDisabled()
  await page.unroute('**/api/diseases/*/cancel')
  expect((await doctorList(page, p1)).current.map((x) => x.diseaseId)).toEqual([d1.diseaseId])
  expect((await doctorList(page, p1)).cancelled).toHaveLength(0)
  expect((await doctorList(page, p1dash)).cancelled.map((x) => x.diseaseId)).toEqual([d2.diseaseId])
})

test('DC-V1：1366×660 と 1366×768 で、最も長い窓D5 の患者ID・氏名・生年月日と年齢・受付の行・［やめる］と送る操作が、開いた直後・最後までスクロールした後・送信の間・結果が分からない間に見え続ける（「確定できない理由」は押せない間の2つの時点）', async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana('ナガイナマエノタロウザエモンノスケ')
  const longName = '試験 長い名前の太郎左衛門之助輔'
  const v = await prepareVisit(page, kana, '1975-05-12', longName)
  await prepareVisit(page, kana, '1975-05-13', longName) // 同じ読みの患者ありの印を付ける
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const today = await serviceDateOf(page, v)
  await addDisease(page, v, '架空の長い形の病名')
  // 取消の前の読みを、最も長い形にする（前の受付から付き、版が3つ、送った受付が2つ、付け直せる受付なし）。患者・受付の値は本物の応答のまま
  const other1 = '00000000-0000-4000-8000-00000000a001'
  const other2 = '00000000-0000-4000-8000-00000000a002'
  await page.route('**/api/diseases/*/cancellation-preview*', async (route) => {
    const response = await route.fetch()
    const j = (await response.json()) as Json
    const at = (date: string) => `${date}T01:00:00Z`
    j.createdEncounter = { encounterId: other1, serviceDate: daysBefore(today, 38), createdInThisEncounter: false }
    j.versions = [
      { versionNumber: 1, changeKind: 'added', encounterId: other1, serviceDate: daysBefore(today, 38), finalizedAt: at(daysBefore(today, 38)) },
      { versionNumber: 2, changeKind: 'updated', encounterId: other2, serviceDate: daysBefore(today, 24), finalizedAt: at(daysBefore(today, 24)) },
      { versionNumber: 3, changeKind: 'outcome', encounterId: String(j.encounterId), serviceDate: today, finalizedAt: at(today) },
    ]
    j.addableEncounters = []
    j.sentEncounters = [
      { encounterId: other1, serviceDate: daysBefore(today, 38) },
      { encounterId: other2, serviceDate: daysBefore(today, 24) },
    ]
    await route.fulfill({ response, json: j })
  })
  await openExam(page, v)

  for (const height of [660, 768]) {
    await page.setViewportSize({ width: 1366, height })
    const d = await openCancel(page, '架空の長い形の病名')
    await expect(d.getByRole('radio', { name: /取り違え/ })).toBeVisible()
    await expect(d).toContainText('同じ読みの患者あり')
    const items = (phase: 'input' | 'sending' | 'unknown') => {
      const list: [string, Locator][] = [
        ['患者ID', d.getByText(v.number).first()],
        ['氏名', d.getByText(longName).first()],
        ['生年月日と年齢', d.getByText(/1975\/05\/12（満\d+歳）/).first()],
        ['受付の行', d.getByText(/^操作している受付：/).first()],
        ['やめる', d.getByRole('button', { name: 'やめる' })],
      ]
      if (phase === 'input') list.push(['取消にする', d.getByRole('button', { name: '取消にする' })], ['確定できない理由', d.getByText(/^確定できない理由：/)])
      if (phase === 'sending') list.push(['取消にしています…', d.getByRole('button', { name: '取消にしています…' })])
      if (phase === 'unknown') list.push(['取消にできたか確かめる', d.getByRole('button', { name: '取消にできたか確かめる' })])
      return list
    }
    const seen = async (phase: 'input' | 'sending' | 'unknown', when: string) => {
      for (const [label, loc] of items(phase)) await expect(loc, `1366×${height}・${when}：${label}が見えない`).toBeInViewport({ ratio: 1 })
      expect(await page.evaluate(() => window.scrollY), `1366×${height}・${when}：ページがスクロールした`).toBe(0)
      const box = await d.boundingBox()
      expect(box !== null && box.y >= 0 && box.y + box.height <= height + 0.5, `1366×${height}・${when}：窓が画面からはみ出た`).toBe(true)
    }
    // 開いた直後：注意の知らせ（前からある病名）は最初に見える範囲に入る（14.3 の窓の高さ）
    await seen('input', '開いた直後')
    await expect(d.getByText(/の受付で付いた病名です（操作している受付で付けた病名ではありません）/)).toBeInViewport({ ratio: 1 })
    // 内容を最後までスクロールした後
    await d.getByRole('checkbox').last().scrollIntoViewIfNeeded()
    await d.getByRole('table', { name: /版の履歴/ }).scrollIntoViewIfNeeded()
    await seen('input', '最後までスクロールした後')
    // 入れて、送信の間（応答を止める）
    await d.getByRole('radio', { name: /取り違え/ }).check()
    await d.getByLabel(/理由（1〜500文字/).fill('架空の理由：'.repeat(20))
    for (const c of await d.getByRole('checkbox').all()) await c.check()
    let release: () => void = () => undefined
    const held = new Promise<void>((r) => (release = r))
    await page.route('**/api/diseases/*/cancel', async (route) => {
      await held
      await route.abort('connectionreset')
    })
    await d.getByRole('button', { name: '取消にする' }).click()
    await expect(d.getByRole('button', { name: '取消にしています…' })).toBeDisabled()
    await seen('sending', '送信の間')
    // 結果が分からない間（応答が届かない）
    release()
    await expect(d).toContainText('取消にできたかどうか確かめられませんでした')
    await seen('unknown', '結果が分からない間')
    await page.unroute('**/api/diseases/*/cancel')
    await d.getByRole('button', { name: 'やめる' }).click()
    await expect(d).toBeHidden()
    // 次の大きさのために、残った［取消にできたか確かめる］で送り直して取消を済ませ、病名を付け直す
    if (height === 660) {
      await panel(page).getByRole('button', { name: '取消にできたか確かめる' }).click()
      await expect(panel(page).getByText(/を取消にしました/)).toBeVisible()
      await addDisease(page, v, '架空の長い形の病名')
      await page.reload()
      await openExam(page, v)
    }
  }
})

test('DC-V6（看護師だけ。管理栄養士は M3-09 の後）・DC-V7（看護師の段D6。破線の枠は画面の確認）・REQ-407 の6・3・8：段D6 に取消した病名・版・操作が出ず、予診の入力の最初の欄が 1366×660 でも見え、3分を超えると古い表示になり読み直すと消え、読み直しの失敗も示す。看護師の取消・取消の前の読みは 403', async ({ page }) => {
  test.setTimeout(240000)
  // 偽の時計（今の時刻から進めるだけ）。古い表示の3分を待たずに確かめる（DC-V7）
  await page.clock.install()
  await page.setViewportSize({ width: 1366, height: 660 })
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareVisit(page, uniqueKana(), '1975-05-14', '試験 花子')
  await logout(page)

  // 準備（API。医師で）：継続中6件（主病・疑いを含む）・転帰済み3件・取消した病名1件
  await loginByScreen(page, 'dev-doctor')
  const today = await serviceDateOf(page, v)
  const openNames = ['架空の継続病名一', '架空の継続病名二', '架空の継続病名三', '架空の継続病名四', '架空の継続病名五', '架空の継続病名六']
  for (const [i, n] of openNames.entries()) await addDisease(page, v, n, { primary: i === 0, suspected: i === 1 })
  for (const n of ['架空の転帰病名一', '架空の転帰病名二', '架空の転帰病名三']) await addDisease(page, v, n, { outcomeOn: today })
  const gone = await addDisease(page, v, '架空の取消した病名')
  await apiOk(page, 'POST', `/api/diseases/${gone.diseaseId}/cancel`, {
    requestId: crypto.randomUUID(),
    patientId: v.patientId,
    encounterId: v.encounterId,
    versionId: gone.versionId,
    cause: 'mixup',
    reason: '架空の理由：同じ読みの別の患者に付けた',
  })
  await logout(page)

  await loginByScreen(page, 'dev-nurse')
  // 看護師の読みの応答に、取消した病名・版・確定した医師が無い（応答の側）
  const read = await api(page, 'GET', `/api/encounters/${v.encounterId}/diseases/current`)
  expect(read.status).toBe(200)
  expect(read.text).not.toContain('架空の取消した病名')
  const items = (read.json.current ?? []) as Json[]
  expect(items).toHaveLength(9)
  for (const it of items) for (const key of ['versionId', 'versionNumber', 'finalizedBy', 'changeKind', 'lastCorrectedVersionNumber', 'availability']) expect(Object.keys(it)).not.toContain(key)
  expect(Object.keys(read.json)).not.toContain('cancelled')
  // 看護師の取消・取消の前の読みは 403 で何も書かれない（REQ-407 の3）
  const live = items.find((x) => x.displayName === '架空の継続病名一')
  expect(live).toBeDefined()
  expect((await api(page, 'GET', `/api/diseases/${String(live!.diseaseId)}/cancellation-preview?encounterId=${v.encounterId}`)).status).toBe(403)
  const nurseCancel = await api(page, 'POST', `/api/diseases/${String(live!.diseaseId)}/cancel`, {
    requestId: crypto.randomUUID(),
    patientId: v.patientId,
    encounterId: v.encounterId,
    versionId: gone.versionId,
    cause: 'mixup',
    reason: '架空の理由：看護師が送った',
  })
  expect(nurseCancel.status).toBe(403)
  expect(((await api(page, 'GET', `/api/encounters/${v.encounterId}/diseases/current`)).json.current as Json[]).map((x) => x.displayName)).toContain('架空の継続病名一')

  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await page.getByRole('row').filter({ hasText: v.number }).click()
  await page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '予診を開く' }).click()
  const heading = page.getByRole('heading', { name: /病名（今の病名）/ })
  await expect(heading).toContainText(`対象：患者ID ${v.number}`)
  // 段D6：見出しのいちばん近い区画
  const stage = heading.locator('xpath=ancestor::*[self::section or @role="region"][1]')
  await expect(stage).toContainText('継続中（6件）')
  await expect(stage).toContainText('医師が確定した今の病名です。')
  await expect(stage).toContainText('転帰済み（3件）')
  for (const n of openNames) await expect(stage.getByText(n)).toBeVisible()
  await expect(page.getByText('架空の取消した病名')).toHaveCount(0)
  await expect(stage).not.toContainText('取消')
  await expect(stage).not.toContainText(/第\d+版/)
  await expect(stage.getByRole('button', { name: /取消にする|病名を付ける|転帰を付ける|主病・疑いを変える|訂正する|履歴を見る/ })).toHaveCount(0)

  // 予診の入力の最初の欄が、ページをスクロールせずに見える（14.1。見えなければ置き場を右の面へ移す）
  for (const height of [660, 768]) {
    await page.setViewportSize({ width: 1366, height })
    await page.evaluate(() => window.scrollTo(0, 0))
    const firstInput = page.getByRole('form', { name: '予診を記録する' }).locator('input, textarea, select').first()
    await expect(firstInput, `1366×${height}：予診の入力の最初の欄が見えない`).toBeInViewport()
  }

  // DC-V7：最後に読めてから3分を超えると古い表示（印と注意の知らせ。表の中身は残す）。読み直すと消える
  await expect(stage).toContainText(/\d\d:\d\d 時点/)
  await expect(stage.getByText('古い表示')).toHaveCount(0)
  await page.clock.fastForward('03:05')
  await expect(stage.getByText('古い表示')).toBeVisible()
  await expect(stage).toContainText(/この病名は \d\d:\d\d に読んだ内容です（3分以上前）。医師が病名を取消・訂正していても、まだ反映されていません。［読み直す］を押してください。/)
  await expect(stage.getByText(openNames[0])).toBeVisible()
  await stage.getByRole('button', { name: '読み直す' }).click()
  await expect(stage.getByText('古い表示')).toHaveCount(0)
  // 読み直しの失敗（サーバーに届かない）：エラーの知らせと古い表示の印が出て、表の中身は残る
  await page.route('**/api/encounters/*/diseases/current*', (route) => route.abort('connectionrefused'))
  await stage.getByRole('button', { name: '読み直す' }).click()
  await expect(stage).toContainText(/病名を読み直せませんでした（\d\d:\d\d）。表示は \d\d:\d\d の内容です。通信を確かめて、もう一度［読み直す］を押してください。/)
  await expect(stage.getByText('古い表示')).toBeVisible()
  await expect(stage.getByText(openNames[0])).toBeVisible()
  await page.unroute('**/api/encounters/*/diseases/current*')
})
