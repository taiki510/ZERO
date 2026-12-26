// #546（問診の取り込みと確認の画面。REQ-102）の、診察画面の側の通し試験。実装のPRで開発担当が足した（受入テストは questionnaire.e2e.ts）。
// 設計は docs/specs/questionnaire-intake.md 17.9・17.15 の V-QI-04・V-QI-11。V-QI-04 で確かめるのは次だけ：
//   - 処方の下書き2行・台帳のアレルギー「あり」・患者の申告の行が一番高い形（確認済みの時点が「あり」で今が「なし」）で、台帳の文・申告の行・SOAP の4欄の見出しが見え、
//     申告の行が2段に収まる（17.9）。V-03 のうち「処方の一覧の最初の2行」は、この変更の前から満たしておらず（#821 の受入条件）、ここでは確かめない
//   - 診察を始めた後の問診の変更が、開き直さずに60秒の読み直しで出て、その間に履歴の口（閲覧の記録が残る人の口）へ要求を送らない
//   - ［問診票を見る］の窓を開いても、背後の診察画面の高さが変わらない（窓を面の外に置くと、面が残りの高さを失ってつぶれた）
// V-QI-11 は、アレルギーと服用中の薬の両方が確認の後に変わった状態（まとまりが最も高い）まで、1366×660 と 1366×768 で確かめる。
// 薬の名前がいくつも並ぶような長い申告では、申告を切らずに折り返すので、血圧の値は面の外に出うる（申告を先に読ませる。17.8）。
// 申告の行を出す条件の表（17.9）の行ごとの確かめは、画面の試験（web/src/questionnaires/*.acceptance.test.tsx）にある。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e questionnaire-exam
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { appUrl, loginByScreen, restrictToApp, type DevUserId } from './support/devApp.ts'
import { resizeAndSettle } from './support/layout.ts'
import { png } from './support/png.ts'

test.use({ viewport: { width: 1366, height: 768 } })

type Json = Record<string, unknown>

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  const text = await response.text()
  return (text === '' ? {} : JSON.parse(text)) as Json
}

async function staffPage(browser: Browser, userId: DevUserId): Promise<{ page: Page; close: () => Promise<void> }> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const page = await context.newPage()
  await page.goto('/')
  await loginByScreen(page, userId, { exact: true })
  return { page, close: () => context.close() }
}

async function expectWhole(item: Locator, what: string): Promise<void> {
  await expect(item, what).toBeInViewport({ ratio: 0.99 })
  const onTop = await item.evaluate((el) => {
    const r = el.getBoundingClientRect()
    // 折り返した文は行ごとの箱を持つ。外接の箱の中央は行の外（隣の文の上）になりうるので、最初の行の箱の中央で見る
    const first = el.getClientRects()[0] ?? r
    const hit = document.elementFromPoint(first.left + first.width / 2, first.top + first.height / 2)
    return hit !== null && (el === hit || el.contains(hit))
  })
  expect(onTop, `${what}が覆われていない`).toBe(true)
}

test('V-QI-04・V-03（処方の一覧の最初の2行は #821。申告の行の条件の表は画面の試験）・HZ-408：診察を始めた後に問診が変わると、開き直さずに60秒の読み直しで医師の面と処方の面に前の値つきで出る。申告の行は2段に収まり、台帳の文・SOAP の4欄の見出しと一緒にスクロールせずに見える', async ({ browser, page }) => {
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(240_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)

  const admin = await staffPage(browser, 'dev-admin')
  await apiOk(admin.page, 'POST', '/api/admin/questionnaire-items/standard')
  await admin.close()

  const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモ'
  const kana = Array.from({ length: 6 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')
  const clerk = await staffPage(browser, 'dev-clerk')
  const c = clerk.page
  const options = (await apiOk(c, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await apiOk(c, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: `架空 ${kana}`, nameKana: `カクウ ${kana}`, birthDate: '1958-03-14', sex: 'female', postalCode: null, address: null, phone: null })
  const patientId = String(patient.patientId)
  const number = String(patient.patientNumber).padStart(7, '0')
  const encounter = await apiOk(c, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId, departmentId: options.departments.find((d) => d.name === '糖尿病内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'return', identityLinkAcknowledged: false,
  })
  const encounterId = String(encounter.encounterId)

  // 問診：アレルギー「あり」を書き写し、看護師が確認済みにする
  const items = (await apiOk(c, 'GET', '/api/questionnaire-items')).items as { itemId: string; standardKind: string | null }[]
  const allergies = items.find((i) => i.standardKind === 'allergies')!.itemId
  const created = await apiOk(c, 'POST', `/api/encounters/${encounterId}/questionnaires`, { requestId: crypto.randomUUID(), patientId })
  const path = `/api/questionnaires/${String(created.questionnaireId)}`
  const entry = (n: unknown, answer: Json, reason?: string) =>
    apiOk(c, 'POST', `${path}/entries`, {
      requestId: crypto.randomUUID(), patientId, encounterId, expectedChangeNumber: n, freeText: '', answers: [{ itemId: allergies, ...answer }], ...(reason === undefined ? {} : { correctionReason: reason }),
    })
  const first = await entry(1, { presence: 'yes', text: '架空薬A（発疹）' })
  const nurse = await staffPage(browser, 'dev-nurse')
  const confirmed = await apiOk(nurse.page, 'POST', `${path}/confirmations`, { requestId: crypto.randomUUID(), patientId, encounterId, expectedChangeNumber: first.changeNumber })
  await nurse.close()

  // 医師：台帳のアレルギー「あり」、処方の下書き2行。60秒の時計を進められるようにして開く
  const doctor = await staffPage(browser, 'dev-doctor')
  const d = doctor.page
  await apiOk(d, 'POST', `/api/patients/${patientId}/allergies/entries`, { requestId: crypto.randomUUID(), patientId, category: 'drug', cause: '架空抗菌薬K（試験）', symptom: '全身の発疹' })
  await apiOk(d, 'POST', `/api/encounters/${encounterId}/start-examination`, { patientId })
  const list = async (url: string) => {
    const body = (await apiOk(d, 'GET', url)) as unknown
    return (Array.isArray(body) ? body : (body as Json).items) as Json[]
  }
  const drugs = (await list('/api/order-masters/drugs?q=ZX&limit=50')).filter((x) => (x.units as { code: string }[]).some((u) => u.code === 'tablet')).slice(0, 2)
  expect(drugs.length, '架空のマスタの錠の薬が2つ要る').toBe(2)
  const usage = (await list('/api/order-masters/usages')).find((u) => u.durationKind === 'days' && ((u.timesPerDay as number | null) ?? 0) >= 1)!
  const rx = await apiOk(d, 'POST', `/api/encounters/${encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId })
  await apiOk(d, 'PUT', `/api/prescriptions/${String(rx.prescriptionId)}/draft`, {
    patientId, encounterId, expectedRevision: rx.revision, dispensing: 'outside',
    lines: drugs.map((x, i) => ({
      lineNo: i + 1, drugReleaseId: x.releaseId, drugCode: x.code, dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' },
      usageReleaseId: usage.releaseId, usageCode: usage.code, duration: { kind: 'days', value: '28' }, note: '',
    })),
  })
  await d.clock.install()
  await d.reload()
  const history: string[] = []
  d.on('request', (r) => {
    if (/\/api\/questionnaires\/[^/]+\/history/.test(r.url())) history.push(r.url())
  })
  await d.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = d.getByRole('row').filter({ hasText: number })
  await row.click()
  await row.press('Enter')
  const area = d.getByRole('region', { name: '問診（患者の申告）' })
  await expect(area).toContainText('架空薬A（発疹）')
  await expect(area).not.toContainText('診察を始めた後に問診が変わりました')
  const orders = d.getByRole('region', { name: '今回の指示' })
  await d.getByRole('tablist', { name: '指示の面' }).getByRole('tab', { name: /^処方/ }).click()
  const declared = orders.getByRole('paragraph').filter({ hasText: '患者の申告：' })
  await expect(declared).toContainText('あり')
  await expect(declared).not.toContainText('なし')

  // 医事職員が「なし」に直す（診察を始めた後）。開き直さず、60秒の読み直しだけで出る
  await entry(confirmed.changeNumber, { presence: 'no' }, '紙の丸の読み違い')
  await clerk.close()
  await d.clock.fastForward(61_000)
  await expect(area).toContainText('診察を始めた後に問診が変わりました')
  await expect(declared).toContainText('なし')
  await expect(declared).toContainText(/確認済みの時点は\s*あり/)
  expect(history, '読み直しの間に、履歴の口を読まない').toEqual([])

  for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
    const at = `${size.width}×${size.height} `
    await resizeAndSettle(d, size)
    await expectWhole(d.getByText(/^アレルギー[：:]\s*あり/).first(), `${at}台帳のアレルギー`)
    await expectWhole(declared, `${at}患者の申告の行`)
    // 2段（14px の文字 × 2行と、印の枠・上下の余白）まで。3段になると、処方の一覧をさらに下へ押し出す
    expect((await declared.boundingBox())!.height, `${at}申告の行の高さ`).toBeLessThanOrEqual(56)
    for (const label of ['S（患者の訴え）', 'O（診察・検査で分かったこと）', 'A（評価）', 'P（計画）']) await expectWhole(d.getByText(label, { exact: true }).first(), `${at}SOAP の見出し ${label}`)
  }

  // ［問診票を見る］の窓を開いても、背後の指示の面の高さは変わらない
  const before = (await orders.boundingBox())!.height
  await area.getByRole('button', { name: '問診票を見る' }).click()
  const view = d.getByRole('dialog', { name: '問診票を見る' })
  await expect(view).toBeVisible()
  await expectWhole(view.getByRole('button', { name: '閉じる' }), '窓の［閉じる］')
  expect(Math.abs((await orders.boundingBox())!.height - before)).toBeLessThanOrEqual(1)
  await doctor.close()
})

test('V-QI-11・V-04（血圧の値だけ）・HZ-408：確認済みのあとにアレルギーの申告が変わり（続けて服用中の薬の申告も変わり）、診察を始めた後の変更もあるまとまり（長い氏名、画像1枚）で、まとまりの見出し（本日の日時・状態）・アレルギー・服用中の薬と、予診の見出し・血圧の値が、スクロールせずに見える', async ({ browser, page }) => {
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(180_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)

  const admin = await staffPage(browser, 'dev-admin')
  await apiOk(admin.page, 'POST', '/api/admin/questionnaire-items/standard')
  await admin.close()
  const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモ'
  const kana = Array.from({ length: 6 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')
  const clerk = await staffPage(browser, 'dev-clerk')
  const c = clerk.page
  const options = (await apiOk(c, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await apiOk(c, 'POST', '/api/patients', {
    requestId: crypto.randomUUID(), name: '架空小路左衛門 金之助太郎丸', nameKana: `カクウコウジサエモン ${kana}タロウマル`, birthDate: '1958-03-14', sex: 'male', postalCode: null, address: null, phone: null,
  })
  const patientId = String(patient.patientId)
  const encounter = await apiOk(c, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId, departmentId: options.departments.find((d) => d.name === '糖尿病内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'return', identityLinkAcknowledged: false,
  })
  const encounterId = String(encounter.encounterId)
  const items = (await apiOk(c, 'GET', '/api/questionnaire-items')).items as { itemId: string; standardKind: string | null }[]
  const itemOf = (kind: string) => items.find((i) => i.standardKind === kind)!.itemId
  const created = await apiOk(c, 'POST', `/api/encounters/${encounterId}/questionnaires`, { requestId: crypto.randomUUID(), patientId })
  const path = `/api/questionnaires/${String(created.questionnaireId)}`
  // 長い主訴は1行で切れる（高さを足さない）
  const chief = { itemId: itemOf('chief_complaint'), text: 'のどが渇く。体がだるい。夜中に何度もトイレに起きる。足の先がしびれて、階段を上るとふらつく' }
  const medication = itemOf('current_medications')
  // 画像を1枚添付する（まとまりの「画像 1枚・問診票を見る」の行を出す）
  const token = (await c.context().cookies()).find((x) => x.name === 'XSRF-TOKEN')?.value ?? ''
  const attached = await c.request.fetch(`${path}/images?${String(new URLSearchParams({ patientId, encounterId, expectedChangeNumber: '1', kind: 'questionnaire', requestId: crypto.randomUUID() }))}`, {
    method: 'POST', headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'image/png' }, data: png(0xc0),
  })
  expect(attached.status(), '画像の添付').toBe(201)

  // 看護師が自分で書き写して確認済みにし（「書き写しと同じ職員」の印が付く）、予診（血圧・脈拍・体重）を記録する
  const nurse = await staffPage(browser, 'dev-nurse')
  const n = nurse.page
  const first = await apiOk(n, 'POST', `${path}/entries`, {
    requestId: crypto.randomUUID(), patientId, encounterId, expectedChangeNumber: 2, freeText: '', answers: [{ itemId: itemOf('allergies'), presence: 'yes', text: 'ペニシリン（発疹）' }, { itemId: medication, presence: 'yes', text: '架空の血圧の薬（朝1錠）' }, chief],
  })
  const confirmed = await apiOk(n, 'POST', `${path}/confirmations`, { requestId: crypto.randomUUID(), patientId, encounterId, expectedChangeNumber: first.changeNumber })
  const measured = (await apiOk(n, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null; unit: string }[]
  await apiOk(n, 'POST', `/api/encounters/${encounterId}/preinterviews`, {
    requestId: crypto.randomUUID(), patientId, measuredAt: new Date().toISOString(),
    measurements: Object.entries({ systolic_bp: 138, diastolic_bp: 82, pulse_rate: 72, body_weight: 58.4 }).map(([kind, value]) => {
      const item = measured.find((i) => i.standardKind === kind)!
      return { itemId: item.itemId, unit: item.unit, value, confirmOutOfRange: false }
    }),
  })
  await nurse.close()

  // 医師が診察を始めた後に、医事職員がアレルギーを「なし」に直す
  const doctor = await staffPage(browser, 'dev-doctor')
  const d = doctor.page
  await apiOk(d, 'POST', `/api/encounters/${encounterId}/start-examination`, { patientId })
  const allergyChanged = await apiOk(c, 'POST', `${path}/entries`, {
    requestId: crypto.randomUUID(), patientId, encounterId, expectedChangeNumber: confirmed.changeNumber, freeText: '', answers: [{ itemId: itemOf('allergies'), presence: 'no' }, { itemId: medication, presence: 'yes', text: '架空の血圧の薬（朝1錠）' }, chief], correctionReason: '紙の丸の読み違い',
  })

  await d.reload()
  await d.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = d.getByRole('row').filter({ hasText: String(patient.patientNumber).padStart(7, '0') })
  await row.click()
  await row.press('Enter')
  const area = d.getByRole('region', { name: '問診（患者の申告）' })
  await expect(area).toContainText('診察を始めた後に問診が変わりました')
  const pre = d.getByRole('region', { name: '予診', exact: true })
  await expect(pre).toContainText('138')
  for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
    const at = `${size.width}×${size.height} `
    await resizeAndSettle(d, size)
    for (const [what, item] of [
      ['まとまりの見出し', area.getByRole('heading', { name: '問診（患者の申告）' })],
      ['書いた日時（本日）', area.getByText(/^本日 \d\d:\d\d$/)],
      ['確認の状態', area.getByText('未確認（変更あり）')],
      ['診察を始めた後の変更の印', area.getByText(/診察を始めた後に問診が変わりました/)],
      ['アレルギーの申告', area.getByText('アレルギー（申告）')],
      ['確認済みの時点の値', area.getByText(/確認済みの時点（\d\d:\d\d）は あり：ペニシリン（発疹）/)],
      ['服用中の薬の申告', area.getByText('服用中の薬（申告）')],
      ['服用中の薬の値', area.getByText(/^あり\s*架空の血圧の薬（朝1錠）$/)],
      ['予診の見出し', pre.getByRole('heading', { name: '予診', exact: true })],
      ['血圧の値', pre.getByText(/138.*82/)],
    ] as const) await expectWhole(item, `${at}${what}`)
  }

  // 服用中の薬も確認の後に変わると、まとまりがさらに高くなる。それでも、2つの前の値と血圧の値が見える
  await apiOk(c, 'POST', `${path}/entries`, {
    requestId: crypto.randomUUID(), patientId, encounterId, expectedChangeNumber: allergyChanged.changeNumber, freeText: '', answers: [{ itemId: itemOf('allergies'), presence: 'no' }, { itemId: medication, presence: 'no' }, chief], correctionReason: '紙の丸の読み違い',
  })
  await clerk.close()
  await d.reload()
  await d.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  await row.click()
  await row.press('Enter')
  await expect(area).toContainText('架空の血圧の薬')
  await expect(pre).toContainText('138')
  for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
    const at = `${size.width}×${size.height}・2つ変わった `
    await resizeAndSettle(d, size)
    for (const [what, item] of [
      ['アレルギーの確認済みの時点の値', area.getByText(/確認済みの時点（\d\d:\d\d）は あり：ペニシリン（発疹）/)],
      ['服用中の薬の確認済みの時点の値', area.getByText(/確認済みの時点（\d\d:\d\d）は あり：架空の血圧の薬（朝1錠）/)],
      ['血圧の値', pre.getByText(/138.*82/)],
    ] as const) await expectWhole(item, `${at}${what}`)
  }
  await doctor.close()
})
