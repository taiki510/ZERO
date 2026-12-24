// #546（問診の取り込みと確認の画面。REQ-102）の、診察画面の側の通し試験。実装のPRで開発担当が足した（受入テストは questionnaire.e2e.ts）。
// 設計は docs/specs/questionnaire-intake.md 17.9・17.15 の V-QI-04。確かめるのは次だけ：
//   - 処方の下書き2行・台帳のアレルギー「あり」・患者の申告の行が一番高い形（確認済みの時点が「あり」で今が「なし」）で、処方の2行目までと SOAP の4欄の見出しが見える（V-03）
//   - 診察を始めた後の問診の変更が、開き直さずに60秒の読み直しで出て、その間に履歴の口（閲覧の記録が残る人の口）へ要求を送らない
//   - ［問診票を見る］の窓を開いても、背後の診察画面の高さが変わらない（窓を面の外に置くと、面が残りの高さを失ってつぶれた）
// 申告の行を出す条件の表（17.9）の行ごとの確かめは、画面の試験（web/src/questionnaires/*.acceptance.test.tsx）にある。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e questionnaire-exam
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { appUrl, loginByScreen, restrictToApp, type DevUserId } from './support/devApp.ts'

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
    const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)
    return hit !== null && (el === hit || el.contains(hit))
  })
  expect(onTop, `${what}が覆われていない`).toBe(true)
}

test('V-QI-04・V-03・HZ-408（申告の行の条件の表は画面の試験）：診察を始めた後に問診が変わると、開き直さずに60秒の読み直しで医師の面と処方の面に前の値つきで出て、処方の2行目と SOAP の4欄の見出しがスクロールせずに見える', async ({ browser, page }) => {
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
  await expect(declared).toContainText('確認済みの時点は あり')
  expect(history, '読み直しの間に、履歴の口を読まない').toEqual([])

  for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
    const at = `${size.width}×${size.height} `
    await d.setViewportSize(size)
    await expectWhole(d.getByText(/^アレルギー[：:]\s*あり/).first(), `${at}台帳のアレルギー`)
    await expectWhole(declared, `${at}患者の申告の行`)
    for (const [i, x] of drugs.entries()) {
      const line = orders.getByRole('row').filter({ hasText: String(x.code) }).first()
      await expectWhole(line.getByText(new RegExp(String(x.name).slice(0, 6))).first(), `${at}処方の${i + 1}行目の薬`)
      await expectWhole(line.getByText(/1\s*錠/).first(), `${at}処方の${i + 1}行目の量`)
    }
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
