// #1636 の A（リスクA。HZ-106・HZ-107）の実装前の受入テスト（通し試験）：レセコンの患者と照らした結果の知らせと、照会の待ちの、見える位置・本物のフォーカス。
// 実装より先に、実装者とは別に qa が書いた。文と組の網羅は画面の試験（src/billing/patientCheck.acceptance.test.tsx）。ここは jsdom で測れないものだけを見る。
// 照らしたもの：docs/specs/billing-link-m3-ui.md 15.2〜15.4・15.8（OA-V2・V3・V7・V10・V11・V16）。
// 患者と受付は本物のサーバーに作る。照らしの答えと待ちは、ブラウザの中で応答だけを差し替える（書き込みはサーバーに届けない）。架空のデータだけを使う。
// 模擬のレセコンの台帳に置く4人（通る・違う・いない・性別を比べられない）が要るもの（OA-V1 の目印の値、OA-V5、OA-V17(b) の通し）は、台帳の架空データができる実装の PR で足す。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep 1636
import type { Browser, Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'
import { layoutSettled } from './support/layout.ts'
import { physicianRecord, soap, staffPage, startExamination } from './support/nutrition.ts'
import { expectSeen, unseen } from './support/visible.ts'
import { hiddenBecause as hiddenInWindow } from './support/visibleInWindow.ts'

type Json = Record<string, unknown>
const sizes = [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]
// 「ナ」「ハ」は使わない（ほかの通し試験の先頭一致の前提に当てない。#1567）
const letters = 'アイウエオカキクケコサシスセソタチツテトニヌネノヒフヘホマミムメモヤユヨラリルレロワ'
const random = (n: number) => Array.from({ length: n }, () => letters[Math.floor(Math.random() * letters.length)]).join('')
const address = '架空県架空市架空区架空町一丁目二番三号架空ハイツ架空棟四〇五号室（架空の長い住所の確かめ用。六十字まで入れる）架空'.padEnd(60, '架').slice(0, 60)

async function post(page: Page, path: string, body: unknown): Promise<{ status: number; json: Json }> {
  const response = await page.request.fetch(path, { method: 'POST', headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' }, data: JSON.stringify(body) })
  const text = await response.text()
  return { status: response.status(), json: (text.startsWith('{') ? JSON.parse(text) : {}) as Json }
}
type Visit = { patientId: string; encounterId: string; raw: string; number: string; name: string; birthDate: string }

/** 長い患者（氏名10字・カナ22字・同じ読みの印あり・住所60字）と、今日の受付。医事職員でログインしている。 */
async function prepare(page: Page, sex: 'male' | 'unknown' = 'male'): Promise<Visit> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = `カクウ　${random(18)}`
  const register = async (birthDate: string) => {
    const body = { requestId: crypto.randomUUID(), name: '試験　長名太郎左衛門', nameKana: kana, birthDate, sex, postalCode: null, address, phone: null }
    let r = await post(page, '/api/patients', body)
    if (r.status === 409) {
      const candidatePatientIds = ((r.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
      r = await post(page, '/api/patients', { ...body, requestId: crypto.randomUUID(), duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
    }
    expect(r.status, '準備：患者の登録').toBeLessThan(400)
    return r.json
  }
  const p = await register('1958-03-14')
  await register('1958-03-15') // 同じ読みの印
  const options = (await (await page.request.get('/api/reception/options', { headers: await apiHeaders(page) })).json()) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const encounter = await post(page, '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: p.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((d) => d.displayName === '架空 医師')!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  expect(encounter.status, '準備：受付').toBeLessThan(400)
  return { patientId: String(p.patientId), encounterId: String(encounter.json.encounterId), raw: String(p.patientNumber), number: String(p.patientNumber).padStart(7, '0'), name: '試験　長名太郎左衛門', birthDate: '1958-03-14' }
}

/** 医師が診察を始め、記録を確定する（来院を送れるのは「診察終了」の受付だけ。visit-flow.md）。 */
async function finishExamination(browser: Browser, v: Visit): Promise<void> {
  const doctor = await staffPage(browser, 'dev-doctor')
  const own = { ...v, kana: '' }
  await startExamination(doctor.page, own)
  await physicianRecord(doctor.page, own, soap('架空'))
  await doctor.close()
}

async function overlay(page: Page, url: string, change: (body: Json) => Json): Promise<void> {
  await page.route(url, async (route: Route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const response = await route.fetch()
    await route.fulfill({ response, json: change((await response.json()) as Json) })
  })
}
/** 書き込みの口を、サーバーに届けずに答える。 */
const answer = (page: Page, url: string, reply: (route: Route) => Promise<void>) =>
  page.route(url, (route) => (route.request().method() === 'GET' ? route.fallback() : reply(route)))
const refuse = (type: string, extra: Json = {}) => (route: Route) =>
  route.fulfill({ status: 409, contentType: 'application/problem+json', body: JSON.stringify({ type: `urn:zero:problem:${type}`, title: 'x', status: 409, ...extra }) })
const mismatch = refuse('receipt-patient-identity-mismatch', { differentItems: ['nameKana', 'birthDate', 'sex'], notComparableItems: [] })

const part = (page: Page, name: RegExp) => page.getByRole('main').getByRole('region', { name })
const link = (page: Page) => part(page, /レセコンの患者番号$/)
const visitPart = (page: Page) => part(page, /^\d\. 来院：/)
const medical = (page: Page) => part(page, /中途データ/)

async function openBilling(page: Page, v: Visit): Promise<void> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: v.number })
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`会計連携\\s対象：患者ID ${v.number}`) })).toBeVisible()
  await layoutSettled(page)
}
async function expectText(root: Locator, texts: (string | RegExp)[], when: string): Promise<void> {
  for (const text of texts) expect.soft(await unseen(root, text), `${when}：「${String(text)}」の全部が見えない`).toBeNull()
}
async function expectFocusNotBody(page: Page, when: string): Promise<void> {
  await expect.poll(() => page.evaluate(() => document.activeElement?.tagName ?? 'BODY'), { message: `${when}：フォーカスが body に落ちている` }).not.toBe('BODY')
}
/** 対応づけ済みにする（番号は 00123）。 */
const linked = (page: Page, v: Visit) =>
  page.route(`**/api/patients/${v.patientId}/receipt-system-link`, (route) =>
    route.fulfill({ json: { externalPatientNumber: '00123', linkedAt: new Date().toISOString(), linkedBy: { staffId: 'c-1', displayName: '架空 医事' }, verification: 'matched' } }))

for (const size of sizes) {
  const when = `${size.width}×${size.height}`

  test(`#1636 OA-V2・V16（対応づけ。長い患者・3項目とも違う。文書の件数の行はない）・HZ-106：${when} で、合わない知らせの全部と、番号の欄・［対応づける…］が同時に見え、フォーカスが残る`, async ({ page }) => {
    await page.setViewportSize(size)
    const v = await prepare(page)
    await answer(page, `**/api/patients/${v.patientId}/receipt-system-link`, mismatch)
    await openBilling(page, v)
    await link(page).getByLabel(/^レセコンの患者番号/).fill('123')
    await link(page).getByRole('button', { name: '対応づける…' }).click()
    await page.getByRole('dialog').getByRole('button', { name: '対応づける' }).click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(link(page)).toContainText('合いません')
    await layoutSettled(page)
    await expectText(link(page), ['この患者と合いません（違う項目：氏名カナ、生年月日、性別）。対応づけていません。', '氏名（漢字）と住所も見て', 'この番号では対応づけないでください。'], when)
    await expectSeen([
      [`${when}：番号の欄`, link(page).getByLabel(/^レセコンの患者番号/)],
      [`${when}：［対応づける…］`, link(page).getByRole('button', { name: '対応づける…' })],
    ])
    await expectFocusNotBody(page, when)
  })

  test(`#1636 OA-V3（長い患者。開いた直後・送っている間・性別を比べられない間）・HZ-106：${when} で、対応づけの窓の患者・番号・住所・［対応づける］・［やめる］が見える`, async ({ page }) => {
    await page.setViewportSize(size)
    const v = await prepare(page, 'unknown')
    let release: () => void = () => undefined
    const held = new Promise<void>((r) => (release = r))
    await answer(page, `**/api/patients/${v.patientId}/receipt-system-link`, async (route) => {
      await held
      await refuse('receipt-patient-sex-not-comparable')(route)
    })
    await openBilling(page, v)
    await link(page).getByLabel(/^レセコンの患者番号/).fill('123')
    await link(page).getByRole('button', { name: '対応づける…' }).click()
    const d = page.getByRole('dialog')
    const check = async (phase: string) => {
      await layoutSettled(page)
      await expectText(d, [v.name, v.number, new RegExp(`${v.birthDate.replaceAll('-', '/')}（満\\d+歳）`), `住所（ZERO）：${address}`], `${when} ${phase}`)
      // 実行のボタンは、送っている間に名前が替わってもよい
      const buttons = d.getByRole('button')
      await expect(buttons, `${when} ${phase}：操作の列のボタンの数`).toHaveCount(2)
      for (const i of [0, 1]) expect.soft(await hiddenInWindow(buttons.nth(i)), `${when} ${phase}：操作の列の ${i + 1} つ目のボタンの全部が見えない`).toBeNull()
    }
    await check('開いた直後')
    await d.getByRole('button', { name: '対応づける' }).click()
    await expect(d).toContainText('レセコンの患者と照らして、対応づけています…')
    await check('送っている間')
    release()
    await expect(d.getByRole('checkbox')).toBeVisible()
    await check('性別を比べられない間')
    await expectText(d, ['性別を比べられませんでした', '同じ人であることを確かめました', '確かめの欄を入れると押せます。'], `${when} 性別を比べられない間`)
    await expectSeen([[`${when}：確かめの欄`, d.getByRole('checkbox')]])
  })

  test(`#1636 OA-V7・V10・V16（来院。合わない）・HZ-106・HZ-107：${when} で、止まった直後と、応答なしの後の確かめ直しで止まり「未送信」と分かった後のどちらでも、理由と「レセコンにも入れないで」の全部が見え、フォーカスが残る`, async ({ browser, page }) => {
    await page.setViewportSize(size)
    const v = await prepare(page)
    await finishExamination(browser, v)
    await linked(page, v)
    let count = 0
    await answer(page, `**/api/encounters/${v.encounterId}/billing-submissions`, async (route) => {
      count += 1
      if (count === 2) return route.abort()
      return mismatch(route)
    })
    await openBilling(page, v)
    const stopped = async (phase: string) => {
      await expect(page.getByRole('dialog')).toHaveCount(0)
      await expect(visitPart(page)).toContainText('違う項目：氏名カナ、生年月日、性別')
      await layoutSettled(page)
      await expectText(visitPart(page), ['違う項目：氏名カナ、生年月日、性別', '確かめが済むまで、レセコンにも入れないでください。', '管理者に知らせてください。'], `${when} ${phase}`)
      await expectFocusNotBody(page, `${when} ${phase}`)
    }
    const send = async () => {
      await visitPart(page).getByRole('button', { name: '送信の内容を確かめる…' }).click()
      await page.getByRole('dialog').getByRole('button', { name: '送信する' }).click()
    }
    await send()
    await stopped('止まった直後')
    await send()
    await page.getByRole('dialog').getByRole('button', { name: '送信されたか確かめる' }).click()
    await stopped('確かめ直しの後')
    expect(count).toBe(3)
  })

  test(`#1636 OA-V11（来院。位置とフォーカス）・HZ-107：${when} で、照会の待ちが終わっても、［照会する］・次の節の位置とフォーカスが動かず、手で入れないよう言う文が見え続ける`, async ({ browser, page }) => {
    await page.setViewportSize(size)
    const v = await prepare(page)
    await finishExamination(browser, v)
    await linked(page, v)
    await overlay(page, `**/api/encounters/${v.encounterId}/billing-submissions`, (body) => {
      const last = { submissionId: '00000000-0000-4000-8000-000000001636', attemptNumber: 1, mode: 'send', startedAt: new Date().toISOString(), finishedAt: null, outcome: 'unknown', errorCode: null, unknownCause: 'timeout' }
      return {
        ...body,
        state: { ...(body.state as Json), status: 'unknown', linked: false, submissionId: last.submissionId, lastAttempt: last, needsInquiry: true, unknownCause: 'timeout', serverNow: new Date().toISOString(), inquirableAt: new Date(Date.now() + 10_000).toISOString(), inquiryWaitSeconds: 10 },
        attempts: [last],
      }
    })
    const inquiries: string[] = []
    await answer(page, '**/api/billing-submissions/*/inquiries', async (route) => {
      inquiries.push(route.request().url())
      await route.abort()
    })
    await openBilling(page, v)
    const button = visitPart(page).getByRole('button', { name: '照会する', exact: true })
    await expect(button).toHaveAttribute('aria-disabled', 'true')
    await button.focus()
    await page.keyboard.press('Enter')
    const places = async () => [await button.boundingBox(), await medical(page).boundingBox()]
    const before = await places()
    const noHand = '照会で結果が分かるまで、レセコンに手で入れないでください。'
    await expectText(visitPart(page), [/\d\d:\d\d ?ごろから照会できます。/, noHand], `${when} 待つ間`)
    await expect(visitPart(page)).toContainText('照会できるようになりました。', { timeout: 20_000 })
    await layoutSettled(page)
    expect(await places(), `${when}：待ちの前後で位置が動いた`).toEqual(before)
    await expect(button).toBeFocused()
    await expect(button).not.toHaveAttribute('aria-disabled', 'true')
    await expectText(visitPart(page), ['照会できるようになりました。', noHand], `${when} 待ちの後`)
    expect(inquiries, '待つ間の Enter と、時刻になった時に、照会を送った').toEqual([])
  })
}
