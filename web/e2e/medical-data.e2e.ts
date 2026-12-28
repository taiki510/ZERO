// 画面B の「3. 中途データ」（#543、docs/specs/billing-link-m3-ui.md 14節）を、本物のブラウザと手元で起動したアプリで通す。
//   MD-V7・MD-V12・K-16：来院の受理の後、フォーカスは［中途データを確かめて送る］。確かめの窓を開いている間に医師が病名を取消すと、送られず（409 contents-changed）、
//     読み直した内容をもう一度確かめて送れる。受理の後のフォーカスは知らせ。受付一覧の「中途データ：未送信」が消える（HZ-111・HZ-171）。
//   MD-V1・MD-V2・MD-V5：1366×660 と 1366×768 で、送る操作・依頼の知らせ・送らない検査・止まる理由・手で入れる案内が開いた直後に見え、
//     送る窓の患者・［やめる］・送る操作が、開いた直後・最後までスクロールした後・送信の間・結果が分からない間に見え続ける（HZ-106・HZ-168・HZ-170）。
//     内容の長い下見は、本物の応答の患者・受付のまま、中身だけを差し替える（実際の採番・マスタに頼らないため）。
// 準備（受付・病名・記録・来院の送信）は API で行う。架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e。
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { snap } from './support/album.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'
import { finalizedRecord, soap, voidRecord } from './support/nutrition.ts'

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(extra = ''): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}${extra}`
}

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  const text = await response.text()
  return (text === '' ? {} : JSON.parse(text)) as Json
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

type Visit = { name: string; number: string; patientId: string; encounterId: string; diseases: { diseaseId: string; versionId: string }[] }

/** 準備（API）：受付 → 病名と記録の確定 → レセコンの患者番号の対応 → 来院の送信（受理）。終わったときは医事職員でログインしている。 */
async function prepareAcceptedVisit(page: Page, name: string, kana: string, diseaseNames: string[]): Promise<Visit> {
  await loginByScreen(page, 'dev-clerk')
  const options = (await api(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate: '1958-04-02', sex: 'male', postalCode: null, address: null, phone: null })
  const patientId = String(patient.patientId)
  const encounter = await api(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  const encounterId = String(encounter.encounterId)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await api(page, 'POST', `/api/encounters/${encounterId}/start-examination`, { patientId })
  const diseases: Visit['diseases'] = []
  for (const [i, text] of diseaseNames.entries()) {
    const d = await api(page, 'POST', `/api/encounters/${encounterId}/diseases`, {
      requestId: crypto.randomUUID(),
      patientId,
      disease: { name: { coded: false, text }, modifiers: [], startedOn: '2026-01-01', suspected: false, primary: i === 0, outcome: { kind: 'none' } },
    })
    diseases.push({ diseaseId: String(d.diseaseId), versionId: String(d.versionId) })
  }
  const detail = await api(page, 'GET', `/api/encounters/${encounterId}`)
  const record = await api(page, 'POST', `/api/encounters/${encounterId}/records`, { requestId: crypto.randomUUID(), patientId, recordType: 'physician_soap' })
  const saved = await api(page, 'PUT', `/api/records/${String(record.recordId)}/draft`, {
    patientId,
    encounterId,
    versionNumber: 1,
    attemptNumber: 1,
    expectedRevision: record.revision,
    clinicalAt: detail.acceptedAt,
    subjective: '架空の訴え',
    objective: '架空の所見',
    assessment: '架空の評価',
    plan: '架空の計画',
  })
  await api(page, 'POST', `/api/records/${String(record.recordId)}/finalize`, { requestId: crypto.randomUUID(), patientId, encounterId, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })
  await logout(page)

  await loginByScreen(page, 'dev-clerk')
  await api(page, 'POST', `/api/patients/${patientId}/receipt-system-link`, {
    externalPatientNumber: `ZQ${Date.now().toString(36).toUpperCase()}`,
    confirmedPatientNumber: String(patient.patientNumber),
  })
  await api(page, 'POST', `/api/encounters/${encounterId}/billing-submissions`, { idempotencyKey: crypto.randomUUID(), patientId })
  return { name, number: String(patient.patientNumber).padStart(7, '0'), patientId, encounterId, diseases }
}

const listRow = (page: Page, v: Visit) => page.getByRole('row').filter({ hasText: v.number })
const section = (page: Page) => page.getByRole('region', { name: /^3\. 中途データ/ })
const sendButton = (page: Page) => section(page).getByRole('button', { name: '中途データを確かめて送る' })

async function openBilling(page: Page, v: Visit): Promise<void> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  await listRow(page, v).click()
  await listRow(page, v).press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`会計連携\\s対象：患者ID ${v.number}`) })).toBeVisible()
}

/** 項目の全体が、スクロールせずに見えている（一部だけ見えて通らないよう ratio: 1）。 */
async function wholeInView(items: [string, Locator][], when: string): Promise<void> {
  for (const [name, target] of items) await expect(target, `${when}：${name}`).toBeInViewport({ ratio: 1 })
}

test('MD-V7・MD-V12・K-16・HZ-111・HZ-171：来院の受理の後に中途データを確かめて送る。窓を開いている間に病名が取消されたら送られず、見直した内容をもう一度確かめて送ると受理になる', async ({ page, browser }) => {
  test.setTimeout(240000)
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.goto('/')
  const v = await prepareAcceptedVisit(page, '試験 太郎', uniqueKana(), ['架空の送る病名', '架空の取消す病名'])

  // 来院の送信は API で行ったので、一覧を読み直してから見る
  await page.reload()
  await expect(listRow(page, v)).toContainText('受理／中途データ：未送信')
  await openBilling(page, v)
  await expect(page.getByRole('heading', { name: /^2\. 来院：受理/ })).toBeVisible()
  await expect(section(page).getByRole('table')).toContainText('架空の取消す病名')

  // K-16：フォーカスは送る操作にある。Enter → 窓。Enter 1回では送らない（最初のフォーカスは見出し）
  await expect(sendButton(page)).toBeFocused()
  await page.keyboard.press('Enter')
  const dialog = page.getByRole('dialog', { name: '中途データを送る' })
  await expect(dialog).toContainText(v.number)
  await expect(dialog).toContainText('架空の取消す病名')
  await expect(dialog.getByRole('heading', { name: '中途データを送る' })).toBeFocused()
  await page.keyboard.press('Enter')
  await expect(dialog).toBeVisible()

  // 窓を開いている間に、医師が別の端末で病名を1つ取消す
  const doctor = await browser.newContext({ baseURL: new URL(page.url()).origin })
  const doctorPage = await doctor.newPage()
  await doctorPage.goto('/')
  await loginByScreen(doctorPage, 'dev-doctor')
  const cancelled = v.diseases[1]
  await api(doctorPage, 'POST', `/api/diseases/${cancelled.diseaseId}/cancel`, {
    requestId: crypto.randomUUID(),
    patientId: v.patientId,
    encounterId: v.encounterId,
    versionId: cancelled.versionId,
    cause: 'other',
    reason: '架空の理由：二重に付けた',
  })
  await doctor.close()

  await dialog.getByRole('button', { name: '中途データを送る' }).click()
  await expect(dialog).toBeHidden()
  const changed = section(page).getByText('確かめている間に内容が変わりました。1つも送っていません。内容を読み直しました。もう一度確かめてから送ってください。')
  await expect(changed).toBeFocused()
  await expect(section(page).getByRole('table')).not.toContainText('架空の取消す病名')
  // 自動で送り直していない
  const before = (await api(page, 'GET', `/api/encounters/${v.encounterId}/billing-submissions`)) as { medicalData: { status: string; submissionId: string | null } }
  expect(before.medicalData.status).toBe('not_submitted')
  expect(before.medicalData.submissionId).toBeNull()

  await sendButton(page).click()
  await expect(dialog).toContainText('架空の送る病名')
  await expect(dialog).not.toContainText('架空の取消す病名')
  await dialog.getByRole('button', { name: '中途データを送る' }).click()
  await expect(section(page).getByText(/^中途データを送りました（\d\d:\d\d）。レセコンが受理しました。$/)).toBeFocused()
  await expect(section(page).getByRole('heading', { name: /^3\. 中途データ/ })).toBeVisible()
  await expect(sendButton(page)).toHaveCount(0)

  await page.getByRole('button', { name: '受付一覧に戻る' }).click()
  await expect(listRow(page, v)).toContainText('受理／中途データ：受理')
})

// ---- 長い内容の下見（中身だけを差し替える） ----

const drugs = (n: number) =>
  Array.from({ length: n }, (_, i) => ({ versionId: `v-${i}`, lineNo: i + 1, drugName: `架空の長い名前の糖尿病薬${i + 1}錠500mg`, mode: 'uniform', amount: '2', unit: 'tablet', unitLabel: '錠', per: 'daily', timings: [], usageName: '1日2回 朝夕食後', timesPerDay: 2, durationKind: 'days', durationValue: 28, conversions: i === 0 ? ['daily_from_once'] : [] }))
const diseases = (n: number) =>
  Array.from({ length: n }, (_, i) => ({ versionId: `dv-${i}`, name: `架空の病名${i + 1}`, coded: true, modifiers: [], changeKind: 'added', primary: i === 0, suspected: false, startedOn: '2026-01-01', outcome: 'none', outcomeOn: null }))
const labs = (n: number) => Array.from({ length: n }, (_, i) => ({ versionId: 'lv-1', testName: `架空検査${i + 1}`, destination: 'outside' }))
const guidance = { itemNo: 1, guidedAt: '2026-12-18T01:35:00Z', guidanceMinutes: 30, guidanceForm: 'individual', requested: true, recordedByName: '架空 栄子', versionNumber: 1 }
const notSent = (k: number) => ({ labOrderId: `lo-${k}`, orderedOn: '2026-11-19', orderedByName: '架空 一郎', testNames: Array.from({ length: 9 }, (_, i) => `架空の前回の検査${k}-${i + 1}`) })

async function overridePreview(page: Page, over: Json): Promise<void> {
  await page.unroute('**/medical-data-preview*')
  await page.route('**/medical-data-preview*', async (route) => {
    const response = await route.fetch()
    await route.fulfill({ response, json: { ...((await response.json()) as Json), ...over } })
  })
}

test('MD-V1・MD-V2・MD-V5：1366×660 と 1366×768 で、送る操作・依頼の知らせ・送らない検査、止まる理由と手で入れる案内、送る窓の患者と操作が、スクロールせずに見える', async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  const v = await prepareAcceptedVisit(page, '試験 長い名前の太郎左衛門之助輔', uniqueKana('ナガイナマエノタロウザエモンノスケ'), ['架空の病名'])

  for (const height of [660, 768]) {
    await page.setViewportSize({ width: 1366, height })
    const at = `1366×${height}`

    // MD-V1：処方8行・病名6件・検査12件・栄養指導1件、送らない検査の指示2件（2行に折り返す長さ）、記録のない依頼1件
    await overridePreview(page, { drugs: drugs(8), diseases: diseases(6), labs: labs(12), nutrition: [guidance], labsNotSent: [notSent(1), notSent(2)], nutritionRequestsAwaitingRecord: 1 })
    await openBilling(page, v)
    await expect(sendButton(page)).toBeEnabled()
    await wholeInView(
      [
        ['節の見出しと状態', section(page).getByText('未送信', { exact: true })],
        ['送る操作', sendButton(page)],
        ['依頼の知らせ', section(page).getByText(/栄養指導の依頼が1件あり/)],
        ['送らない検査の見出し', section(page).getByText(/ZERO から送らない検査/).first()],
        ['送らない検査の1つ目の指示', section(page).getByText(/架空の前回の検査1-9/)],
        ['送らない検査の2つ目の指示', section(page).getByText(/架空の前回の検査2-9/)],
      ],
      `MD-V1 ${at}`,
    )

    // MD-V5：送る窓。4つの時点
    await sendButton(page).click()
    const d = page.getByRole('dialog', { name: '中途データを送る' })
    await expect(d).toContainText('架空の長い名前の糖尿病薬8錠500mg')
    const items = (action: string): [string, Locator][] => [
      ['患者ID', d.getByText(v.number).first()],
      ['氏名', d.getByText(v.name).first()],
      ['生年月日と年齢', d.getByText(/1958\/04\/02（満\d+歳）/).first()],
      ['対象の受付', d.getByText(/^対象の受付：/)],
      ['やめる', d.getByRole('button', { name: 'やめる' })],
      [action, d.getByRole('button', { name: action })],
    ]
    await wholeInView(items('中途データを送る'), `MD-V5 ${at} 開いた直後`)
    await d.getByText('架空検査12', { exact: true }).scrollIntoViewIfNeeded()
    await d.getByText(/行った事実だけを送ります/).scrollIntoViewIfNeeded()
    await wholeInView(items('中途データを送る'), `MD-V5 ${at} 最後までスクロールした後`)
    let release: () => void = () => undefined
    const held = new Promise<void>((r) => (release = r))
    await page.route('**/medical-data-submissions', async (route) => {
      await held
      await route.abort('connectionreset') // サーバーには届けない（この試験では送らない）
    })
    await d.getByRole('button', { name: '中途データを送る' }).click()
    await expect(d.getByText(/送っています…/)).toBeVisible()
    await wholeInView(items('中途データを送る'), `MD-V5 ${at} 送信の間`)
    release()
    await expect(d.getByRole('button', { name: '送られたか確かめる' })).toBeVisible()
    await wholeInView([...items('送られたか確かめる'), ['結果が分からない知らせ', d.getByText(/送れたかどうか確かめられませんでした/)]], `MD-V5 ${at} 結果が分からない間`)
    // 閉じると、確かめ直しだけが残り、そこにフォーカスがある
    await page.keyboard.press('Escape')
    await expect(section(page).getByRole('button', { name: '送られたか確かめる' })).toBeFocused()
    await expect(sendButton(page)).toHaveCount(0)
    await page.unroute('**/medical-data-submissions')
    await page.getByRole('button', { name: '受付一覧に戻る' }).click()

    // MD-V2：手で入れるしかない受付（見本 md-blocked-manual.html と同じ内容）
    await overridePreview(page, {
      contentsVersion: null,
      drugs: drugs(2),
      diseases: diseases(1),
      labs: labs(1),
      nutrition: [],
      labsNotSent: [notSent(1)],
      nutritionRequestsAwaitingRecord: 1,
      blockers: [{ code: 'lab-claim-code-missing', lines: [{ testName: '架空血糖' }, { testName: '架空クレアチニン' }] }],
    })
    await openBilling(page, v)
    await wholeInView(
      [
        ['1つも送っていない', section(page).getByText(/この受付の中途データは、1つも送っていません/)],
        ['理由', section(page).getByText(/請求用コードのない検査が2件あります/)],
        ['手で入れる案内', section(page).getByText(/レセコンで入れてください。/).first()],
        ['送る操作', sendButton(page)],
      ],
      `MD-V2 ${at}`,
    )
    await expect(section(page)).toContainText('下の表「この受付の内容」をすべて、レセコンで入れてください。')
    await expect(sendButton(page)).toBeDisabled()
    await page.getByRole('button', { name: '受付一覧に戻る' }).click()
  }
})

// #1327（画面の設計の2節・5節）：［レセコンで直した］の窓。3段落になり、患者を長い氏名・カナで出しても、ボタンが画面の外へ出ない。
// 「送った後に変わったところ」が5つ全部の状態は、本物の台帳の応答のその項目だけを差し替えて作る（受理した中途データと、受付・患者は本物）。
// 記録の要求はサーバーに届けず、本物が返す断り（409 contents-changed）で答える（この試験では何も記録しない）。
test('#1327・V-07（［レセコンで直した］の窓の開いた直後・記録中と、結果が分からない間の節）：1366×660 と 1366×768 で、患者・3つの段落・［やめる］・記録の操作がスクロールせずに見え、同じ場所の2度押しで2件送らず窓も開き直さない', async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  const v = await prepareAcceptedVisit(page, '試験 長い名前の太郎左衛門之助輔', uniqueKana('ナガイナマエノタロウザエモンノスケ'), ['架空の病名'])
  await openBilling(page, v)
  await sendButton(page).click()
  await page.getByRole('dialog', { name: '中途データを送る' }).getByRole('button', { name: '中途データを送る' }).click()
  await expect(section(page).getByText(/^中途データを送りました/)).toBeFocused()
  await page.getByRole('button', { name: '受付一覧に戻る' }).click()

  await page.route(`**/api/encounters/${v.encounterId}/billing-submissions`, async (route) => {
    const response = await route.fetch()
    const ledger = (await response.json()) as { state: Json }
    const changedAfterSubmission = { parts: ['records', 'prescriptions', 'diseases', 'lab_orders', 'nutrition'], lastChangedAt: new Date().toISOString() }
    await route.fulfill({ response, json: { ...ledger, state: { ...ledger.state, changedAfterSubmission } } })
  })

  for (const height of [660, 768]) {
    await page.setViewportSize({ width: 1366, height })
    const at = `1366×${height}`
    let sent = 0
    let release: () => void = () => undefined
    const held = new Promise<void>((r) => (release = r))
    await page.route('**/billing-manual-resolutions', async (route) => {
      sent++
      await held
      await route.fulfill({ status: 409, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:contents-changed', title: 'x', status: 409 }) })
    })

    await openBilling(page, v)
    await section(page).getByRole('button', { name: 'レセコンで直した', exact: true }).click()
    const d = page.getByRole('dialog')
    const run = d.getByRole('button', { name: 'レセコンで直したと記録する' })
    const items: [string, Locator][] = [
      ['患者ID', d.getByText(v.number).first()],
      ['氏名', d.getByText(v.name).first()],
      ['生年月日と年齢', d.getByText(/1958\/04\/02（満\d+歳）/).first()],
      ['変わったところ', d.getByText('送った後に変わったところ：診察の記録（表には出ません）、処方、病名、検査の指示、栄養指導の記録', { exact: true })],
      ['何を記録するか', d.getByText(/^レセコンの、この受付（.+）の中途データを、画面の表の内容（\d\d:\d\d 時点）に直したと記録します。送った後に変わった印が消えます。$/)],
      ['見比べていなければやめる', d.getByText(/^レセコンを直した後に、表の内容が変わっていることがあります。見比べていなければ、［やめる］を押して、表とレセコンを見比べてください。$/)],
      ['やめる', d.getByRole('button', { name: 'やめる' })],
      ['記録の操作', run],
    ]
    await wholeInView(items, `${at} 開いた直後`)

    const box = (await run.boundingBox())!
    const point = [box.x + box.width / 2, box.y + box.height / 2] as const
    await page.mouse.click(...point)
    await expect.poll(() => sent, `${at}：1回目の押しで送られる`).toBe(1)
    // 記録中は実行のボタンの文が［送っています…］に変わる。押せない形で、全体が見えていること（V-07）
    const sending = d.getByRole('button', { name: '送っています…', exact: true })
    await wholeInView([...items.filter(([name]) => name !== '記録の操作'), ['記録の操作（送っています…）', sending]], `${at} 記録中`)
    await expect(sending, `${at} 記録中：押せない形`).toBeDisabled()
    // 記録中に、同じ場所をもう一度押す。答えが返って窓が閉じた 150ms 後にも、もう一度押す
    await page.mouse.click(...point)
    release()
    await expect(d).toBeHidden()
    await page.waitForTimeout(150)
    await page.mouse.click(...point)
    await expect(section(page).getByText(/^表を読んだ後に ZERO の内容が変わったため、記録していません。/)).toBeVisible()
    await expect(d, `${at}：2度押しで窓が開き直さない`).toBeHidden()
    expect(sent, `${at}：記録の要求は1件`).toBe(1)

    // 結果が分からない間：窓は閉じ、節に知らせと確かめ直しの操作が見える。新しい記録の操作は出ない
    await page.unroute('**/billing-manual-resolutions')
    await page.route('**/billing-manual-resolutions', (route) => route.abort('connectionreset'))
    await section(page).getByRole('button', { name: 'レセコンで直した', exact: true }).click()
    await run.click()
    const retry = section(page).getByRole('button', { name: '記録されたか確かめる' })
    await expect(retry).toBeVisible()
    await expect(d).toBeHidden()
    await wholeInView([['知らせ', section(page).getByText(/^記録できたかどうか確かめられませんでした。/)], ['確かめ直し', retry]], `${at} 結果が分からない間`)
    await expect(section(page).getByRole('button', { name: 'レセコンで直した', exact: true })).toHaveCount(0)

    await page.unroute('**/billing-manual-resolutions')
    await page.getByRole('button', { name: '受付一覧に戻る' }).click()
  }
})

// #1327（HZ-111）：断りまで本物のサーバーで通す（上の試験は 409 を差し替えている）。
//   栄養指導の記録が確定 → 医事職員が窓を開く → その記録が取消され、内容が送ったときのものへ戻る：記録せず、足した内容をレセコンから消すよう知らせる（［レセコンで直した］は出ない）。
//   別の記録が確定 → 窓を開く → 医師が病名を取消す：記録せず、「送った後に変わった」の印が残り、見直してからもう一度押すと記録できる。
test('#1327・HZ-111：［レセコンで直した］の窓を開いている間に、足した栄養指導の記録が取消されて印が消えると、記録せず、レセコンから消すよう知らせる。病名が取消されて内容が変わると、記録せず知らせ、見直すと記録できる', async ({ page, browser }) => {
  test.setTimeout(240000)
  await page.setViewportSize({ width: 1366, height: 660 })
  await page.goto('/')
  const v = await prepareAcceptedVisit(page, '試験 太郎', uniqueKana(), ['架空の残る病名', '架空の取消す病名'])
  await openBilling(page, v)
  await sendButton(page).click()
  await page.getByRole('dialog', { name: '中途データを送る' }).getByRole('button', { name: '中途データを送る' }).click()
  await expect(section(page).getByText(/^中途データを送りました/)).toBeFocused()

  const other = async (user: 'dev-dietitian' | 'dev-doctor'): Promise<Page> => {
    const context = await browser.newContext({ baseURL: new URL(page.url()).origin })
    const opened = await context.newPage()
    await opened.goto('/')
    await loginByScreen(opened, user)
    return opened
  }
  const dietitian = await other('dev-dietitian')
  const doctor = await other('dev-doctor')
  const visit = { ...v, kana: '' }
  const changedParts = async () => {
    const ledger = (await api(page, 'GET', `/api/encounters/${v.encounterId}/billing-submissions`)) as { state: { changedAfterSubmission: { parts: string[] } | null } }
    return ledger.state.changedAfterSubmission?.parts ?? null
  }
  const reopen = async () => {
    await page.getByRole('button', { name: '受付一覧に戻る' }).click()
    await openBilling(page, v)
  }
  const fixed = section(page).getByRole('button', { name: 'レセコンで直した', exact: true })
  const table = section(page).getByRole('table').first()
  const dialog = page.getByRole('dialog')
  const run = dialog.getByRole('button', { name: 'レセコンで直したと記録する' })

  // 見た後に、足した記録が取消され、内容が送ったときのものへ戻る
  const taken = await finalizedRecord(dietitian, visit, null, soap('取消す記録'))
  await reopen()
  await expect(table).toContainText('30分')
  await fixed.click()
  await expect(dialog).toContainText('送った後に変わったところ：栄養指導の記録')
  await snap(page, 'fixed-at-receipt-dialog')
  await voidRecord(dietitian, visit, taken)
  await run.click()
  await expect(dialog).toBeHidden()
  const takeBack = section(page).getByText(/^表を読んだ後に ZERO の内容が変わったため、記録していません。.*レセコンから消してください。「送った後に変わった」の印は消えたので、直した後の記録は要りません。$/)
  await expect(takeBack).toBeFocused()
  await wholeInView([['知らせ', takeBack]], '1366×660 印が消えたとき')
  await expect(table).not.toContainText('30分')
  await expect(fixed).toHaveCount(0)
  expect(await changedParts()).toBeNull()
  await snap(page, 'fixed-at-receipt-taken-back')

  // 見た後に、病名が取消される
  await finalizedRecord(dietitian, visit, null, soap('残る記録'))
  await reopen()
  await expect(table).toContainText('架空の取消す病名')
  await fixed.click()
  const cancelled = v.diseases[1]
  await api(doctor, 'POST', `/api/diseases/${cancelled.diseaseId}/cancel`, {
    requestId: crypto.randomUUID(),
    patientId: v.patientId,
    encounterId: v.encounterId,
    versionId: cancelled.versionId,
    cause: 'other',
    reason: '架空の理由：二重に付けた',
  })
  await run.click()
  await expect(dialog).toBeHidden()
  const again = section(page).getByText(/^表を読んだ後に ZERO の内容が変わったため、記録していません。.*もう一度［レセコンで直した］を押してください/)
  await expect(again).toBeFocused()
  await wholeInView([['知らせ', again], ['レセコンで直した', fixed]], '1366×660 断られた後')
  await expect(table).not.toContainText('架空の取消す病名')
  expect(await changedParts(), '断られた後も、送った後に変わった印が残る').toEqual(['diseases', 'nutrition'])
  await snap(page, 'fixed-at-receipt-contents-changed')

  await fixed.click()
  await expect(dialog).toContainText('送った後に変わったところ：病名、栄養指導の記録')
  await run.click()
  await expect(section(page).getByText(/^レセコンで直したと記録しました（\d\d:\d\d）/)).toBeFocused()
  expect(await changedParts(), '見直して記録すると、印が消える').toBeNull()
  await dietitian.context().close()
  await doctor.context().close()
})

// #1330（画面の設計の6節）：送信が 409 で断られ、台帳も読み直せないとき。受付・患者は本物で、断りの答えと台帳の読みの失敗だけをブラウザの側で差し替える（何も送らない）。
// 画面の試験（jsdom）では分からない、見える位置（UI-6-2）と、本物のブラウザのフォーカス（押せなくなったボタンから外れる。UI-7-6）を確かめる。
test('#1330・HZ-107・UI-6-2・UI-7-6：1366×660 と 1366×768 で、断られた後に台帳を読めなくても、いちばん長い注意の全体と［状態を読み直す］がスクロールせずに見え、フォーカスは注意に置く。注意のない受付では［状態を読み直す］に置き、窓を開いている間の照会は窓の後ろへ奪わない', async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  const v = await prepareAcceptedVisit(page, '試験 長い名前の太郎左衛門之助輔', uniqueKana('ナガイナマエノタロウザエモンノスケ'), ['架空の病名'])
  const ledger = `**/api/encounters/${v.encounterId}/billing-submissions`
  const failLedger = () => page.route(ledger, (route) => route.fulfill({ status: 500, contentType: 'text/html', body: '' }))
  const reload = page.getByRole('button', { name: '状態を読み直す' })
  const loadFailed = page.getByText('会計連携の状態を読み込めませんでした。少し待ってから、［状態を読み直す］を押してください。')
  let sent = 0
  await page.route('**/medical-data-submissions', async (route) => {
    sent++
    await failLedger()
    await route.fulfill({ status: 409, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:receipt-medical-data-exists', title: 'x', status: 409 }) })
  })

  for (const height of [660, 768]) {
    await page.setViewportSize({ width: 1366, height })
    const at = `1366×${height}`
    await openBilling(page, v)

    // 注意のない受付（未送信）：読み直しに失敗したら［状態を読み直す］に、読み直せたら画面の中に置く
    await expect(sendButton(page)).toBeFocused()
    await failLedger()
    await reload.click()
    await expect(loadFailed).toBeVisible()
    await expect(section(page)).toHaveCount(0)
    await expect(reload).toBeFocused()
    await page.unroute(ledger)
    await page.keyboard.press('Enter')
    await expect(sendButton(page)).toBeFocused()

    // 窓を開いている間に会計の結果の照会の答えが届いても、フォーカスは窓の中
    let answer: () => void = () => undefined
    const waiting = new Promise<void>((r) => (answer = r))
    await page.route('**/settlement-inquiries', async (route) => {
      await waiting
      await route.fulfill({ status: 503, contentType: 'text/html', body: '' })
    })
    await page.getByRole('button', { name: '会計の結果を照会する' }).click()
    await sendButton(page).click()
    const d = page.getByRole('dialog', { name: '中途データを送る' })
    await d.getByRole('button', { name: 'やめる' }).focus()
    answer()
    await expect(page.getByText(/照会できませんでした。会計の結果を読み直しました。/)).toBeAttached()
    await expect(d.getByRole('button', { name: 'やめる' })).toBeFocused()
    await page.unroute('**/settlement-inquiries')

    // 断られて、台帳も読めない
    await d.getByRole('button', { name: '中途データを送る' }).click()
    await expect(d).toHaveCount(0)
    const caution = section(page).getByText(/中途データが既にあります（ZERO から送ったものではありません）。二重にしないよう、ここからは送っていません。中途データの状態も読み直せていません。レセコンで中身を確かめるまで、レセコンに手で入れないでください（二重になります）。$/)
    for (const when of ['断られた直後', '続けて失敗'] as const) {
      await expect(loadFailed).toBeVisible()
      await expect(reload).toBeEnabled()
      await expect(caution, `${at} ${when}`).toBeFocused()
      await wholeInView([['注意の全体', caution], ['状態の文字', section(page).getByText('状態を読めません')], ['読み込みの失敗', loadFailed], ['状態を読み直す', reload]], `${at} ${when}`)
      await expect(section(page).getByRole('table')).toHaveCount(0)
      await expect(page.getByText('未送信')).toHaveCount(0)
      if (when === '断られた直後') {
        if (height === 768) await snap(page, 'refused-ledger-unread')
        await reload.click()
      }
    }

    // 読み直せたら、台帳の状態に替わる
    await page.unroute(ledger)
    await reload.click()
    await expect(section(page).getByText('未送信', { exact: true })).toBeVisible()
    await expect(section(page).getByText(/1つも送っていません。レセコンで中身を確かめてください。$/)).toBeFocused()
    await page.getByRole('button', { name: '受付一覧に戻る' }).click()
  }
  expect(sent).toBe(2)
})
