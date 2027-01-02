// #1636 の A（リスクA。HZ-106）の実装者の通し試験：レセコンの患者との照らしを、本物のサーバーと模擬のレセコンの台帳で通す（応答は差し替えない）。
// 受入テスト（patient-check.e2e.ts）が「台帳の架空データができてから」とした OA-V1 の目印・OA-V5 まで（来院の送信は flow.e2e.ts が通す）。
// 台帳の架空の患者：src/Zero.Api/DevelopmentSeed.cs の 01601（合う）・01602（3項目とも違う）・01609（いない）。氏名・番号はすべて架空。
// 01601 は医療機関の中で一人にしか対応づけられない。同じ環境で2回目に動かすときは、scripts/dev-app.sh destroy の後で up し直す（flow.e2e.ts の 99007 と同じ）。
// 通し（照らし）の受入テストが見る位置（OA-V2・V3・V7・V11）のうち、記録の確定した本物の受付で見るものもここに置く（来院の結果が分からない間と、合わない来院の応答だけは差し替える）。
import type { Locator, Page, Response } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { api, apiOk, nav, physicianRecord, soap, staffPage, startExamination, uniqueKana, type Visit } from './support/nutrition.ts'
import { expectSeen, unseen } from './support/visible.ts'

type Json = Record<string, unknown>
/** 01602 の患者のカナの目印（レセコンの側の値）。画面にも応答にも出てはならない。 */
const strangerMark = 'ベツジンメジルシ'
const address = '架空県架空市架空区架空町一丁目二番三号架空ハイツ架空棟四〇五号室（架空の長い住所の確かめ用。六十字まで入れる）架空'.padEnd(60, '架').slice(0, 60)
const sizes = [{ width: 1366, height: 660 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }]

/** 架空の患者と、今日の受付（担当は架空 医師）。医事職員でログインしておく。 */
async function prepare(page: Page, patient: { name: string; nameKana: string; birthDate: string; sex: string; address: string }): Promise<Visit> {
  const body = { ...patient, postalCode: null, phone: null }
  let created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body })
  if (created.status === 409) {
    const candidatePatientIds = (created.json.candidates as { patientId: string }[]).map((c) => c.patientId)
    created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(created.status, '準備：患者の登録').toBeLessThan(400)
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as unknown as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: created.json.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((d) => d.displayName === '架空 医師')!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  return { patientId: String(created.json.patientId), encounterId: String(encounter.encounterId), number: String(created.json.patientNumber).padStart(7, '0') } as Visit
}
async function openBilling(page: Page, v: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('main').getByRole('row').filter({ hasText: v.number })
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`会計連携\\s対象：患者ID ${v.number}`) })).toBeVisible()
  await layoutSettled(page)
}
const part = (page: Page, name: RegExp) => page.getByRole('main').getByRole('region', { name })
const allSeen = async (root: Locator, texts: (string | RegExp)[], when: string) => {
  for (const text of texts) expect.soft(await unseen(root, text), `${when}：「${String(text)}」の全部が見えない`).toBeNull()
}

test('#1636 OA-V1・V5・HZ-106（本物のサーバーと模擬のレセコンの台帳）：別の患者の番号では対応づかず、レセコンの側の値が画面にも応答にも出ない。正しい番号なら、レセコンの形の番号で対応づく', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const v = await prepare(page, { name: '架空　照', nameKana: 'カクウ　テラシ', birthDate: '1961-06-30', sex: 'male', address })
  await openBilling(page, v)
  const link = part(page, /レセコンの患者番号$/)
  const field = link.getByLabel(/^レセコンの患者番号/)

  const linkWith = async (value: string): Promise<{ response: Response; body: string }> => {
    await field.fill(value)
    await link.getByRole('button', { name: '対応づける…' }).click()
    const answered = page.waitForResponse((r) => r.url().endsWith('/receipt-system-link') && r.request().method() === 'POST')
    await page.getByRole('dialog').getByRole('button', { name: '対応づける' }).click()
    const response = await answered
    return { response, body: await response.text() }
  }

  await test.step('OA-V1：3項目とも違う患者の番号', async () => {
    const { response, body } = await linkWith('1602')
    expect(response.status()).toBe(409)
    expect((JSON.parse(body) as Json).type).toBe('urn:zero:problem:receipt-patient-identity-mismatch')
    await expect(link).toContainText('この患者と合いません（違う項目：氏名カナ、生年月日、性別）。対応づけていません。')
    for (const text of [body, await page.locator('body').innerText()]) {
      expect(text.normalize('NFKC'), 'レセコンの側のカナ').not.toContain(strangerMark)
      expect(text, 'レセコンの側の生年月日').not.toMatch(/1971[-/]0?7[-/]0?7/)
    }
    await expect(field).toHaveValue('1602')
  })

  await test.step('レセコンにいない番号', async () => {
    const { response } = await linkWith('1609')
    expect(response.status()).toBe(409)
    await expect(link).toContainText('見つかりません')
    await expect(link).not.toContainText('合いません') // 前の番号の知らせが残らない
  })

  await test.step('OA-V5：先頭の 0 を省いた正しい番号は、レセコンの形の番号で記録される', async () => {
    const { response, body } = await linkWith('1601')
    if (body.includes('external-number-in-use')) throw new Error('01601 は、この環境で既に使われています。scripts/dev-app.sh destroy の後で up し直してください')
    expect(response.status()).toBe(201)
    await expect(link).toContainText('01601')
    await expect(link).toContainText('入れた番号は 1601 ですが、レセコンの形の 01601 で記録しました。')
    await expect(link).not.toContainText('未確認')
  })
})

test('#1636 OA-V2・V3・V16・HZ-106（本物のサーバーと模擬のレセコンの台帳。長い患者）：3つの大きさで、対応づけの窓の患者・住所・2つのボタンと、合わない知らせの全部・番号の欄・［対応づける…］が見える', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = `${uniqueKana(5)}ナガイナマエノタロウザエモンノスケ`.slice(0, 22)
  const long = { name: '試験　長名太郎左衛門', nameKana: kana, birthDate: '1958-03-14', sex: 'male', address }
  await prepare(page, { ...long, birthDate: '1958-03-15' }) // 同じ読みの印
  const v = await prepare(page, long)
  const link = part(page, /レセコンの患者番号$/)
  for (const size of sizes) {
    const when = `${size.width}×${size.height}`
    await resizeAndSettle(page, size)
    await openBilling(page, v)
    await link.getByLabel(/^レセコンの患者番号/).fill('1602')
    await link.getByRole('button', { name: '対応づける…' }).click()
    const dialog = page.getByRole('dialog')
    await layoutSettled(page)
    await allSeen(dialog, [long.name, v.number, /1958\/03\/14（満\d+歳）/, `住所（ZERO）：${address}`], `${when} 窓`)
    await expectSeen([[`${when}：［やめる］`, dialog.getByRole('button', { name: 'やめる' })], [`${when}：［対応づける］`, dialog.getByRole('button', { name: '対応づける' })]])
    await dialog.getByRole('button', { name: '対応づける' }).click()
    await expect(dialog).toHaveCount(0)
    await expect(link).toContainText('合いません')
    await layoutSettled(page)
    await allSeen(link, ['この患者と合いません（違う項目：氏名カナ、生年月日、性別）。対応づけていません。', '氏名（漢字）と住所も見て', 'この番号では対応づけないでください。'], `${when} 知らせ`)
    await expectSeen([[`${when}：番号の欄`, link.getByLabel(/^レセコンの患者番号/)], [`${when}：［対応づける…］`, link.getByRole('button', { name: '対応づける…' })]])
    expect(await page.evaluate(() => (document.activeElement?.tagName === 'BODY' ? '' : (document.activeElement?.textContent ?? '')).slice(0, 200)), `${when}：フォーカスが知らせにない`).toContain('この患者と合いません')
  }
})

test('#1636 OA-V7・V11・V16・HZ-106・HZ-107（記録の確定した受付。来院の答えと待ちは差し替え）：3つの大きさで、止まった理由と「レセコンにも入れないで」の全部が見え、照会の待ちが終わってもボタンと次の節の位置とフォーカスが動かない', async ({ browser, page }) => {
  test.setTimeout(150_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const v = await prepare(page, { name: '試験　長名太郎左衛門', nameKana: `${uniqueKana(5)}ナガイナマエノタロウザエモンノスケ`.slice(0, 22), birthDate: '1958-03-14', sex: 'male', address })
  const doctor = await staffPage(browser, 'dev-doctor')
  await startExamination(doctor.page, v)
  await physicianRecord(doctor.page, v, soap('架空'))
  await doctor.close()
  await apiOk(page, 'POST', `/api/patients/${v.patientId}/receipt-system-link`, { externalPatientNumber: `ZK${Date.now().toString(36).toUpperCase()}`, confirmedPatientNumber: String(Number(v.number)) })
  const url = `**/api/encounters/${v.encounterId}/billing-submissions`
  const visit = part(page, /^\d\. 来院：/)
  for (const size of sizes) {
    const when = `${size.width}×${size.height}`
    await resizeAndSettle(page, size)
    await page.route(url, (route) =>
      route.request().method() === 'GET'
        ? route.fallback()
        : route.fulfill({ status: 409, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:receipt-patient-identity-mismatch', title: 'x', status: 409, differentItems: ['nameKana', 'birthDate', 'sex'], notComparableItems: [] }) }),
    )
    await openBilling(page, v)
    await visit.getByRole('button', { name: '送信の内容を確かめる…' }).click()
    await page.getByRole('dialog').getByRole('button', { name: '送信する' }).click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(visit).toContainText('違う項目：氏名カナ、生年月日、性別')
    await layoutSettled(page)
    await allSeen(visit, ['違う項目：氏名カナ、生年月日、性別', '確かめが済むまで、レセコンにも入れないでください。', '管理者に知らせてください。'], `${when} 止まった直後`)
    expect(await page.evaluate(() => (document.activeElement?.tagName === 'BODY' ? '' : (document.activeElement?.textContent ?? '')).slice(0, 200)), `${when}：フォーカスが知らせにない`).toContain('この患者と合わないため')
    await page.unroute(url)

    const until = Date.now() + 12_000
    await page.route(url, async (route) => {
      if (route.request().method() !== 'GET') return route.abort()
      const response = await route.fetch()
      const body = (await response.json()) as Json
      const last = { submissionId: '00000000-0000-4000-8000-000000001636', attemptNumber: 1, mode: 'send', startedAt: new Date().toISOString(), finishedAt: null, outcome: 'unknown', errorCode: null, unknownCause: 'timeout' }
      const left = Math.max(1, Math.ceil((until - Date.now()) / 1000))
      return route.fulfill({ response, json: { ...body, attempts: [last], state: { ...(body.state as Json), status: 'unknown', linked: false, submissionId: last.submissionId, lastAttempt: last, needsInquiry: true, unknownCause: 'timeout', serverNow: new Date().toISOString(), inquirableAt: new Date(until).toISOString(), inquiryWaitSeconds: left } } })
    })
    await openBilling(page, v)
    const button = visit.getByRole('button', { name: '照会する', exact: true })
    await expect(button).toHaveAttribute('aria-disabled', 'true')
    await button.focus()
    await layoutSettled(page)
    const places = async () => [await button.boundingBox(), await part(page, /会計の結果$/).boundingBox()]
    const before = await places()
    const noHand = '照会で結果が分かるまで、レセコンに手で入れないでください。'
    await allSeen(visit, [/\d\d:\d\d ?ごろから照会できます。/, noHand], `${when} 待つ間`)
    await expect(visit).toContainText('照会できるようになりました。', { timeout: 20_000 })
    await layoutSettled(page)
    expect(await places(), `${when}：待ちの前後で位置が動いた`).toEqual(before)
    await expect(button).toBeFocused()
    await expect(button).not.toHaveAttribute('aria-disabled', 'true')
    await allSeen(visit, [noHand], `${when} 待ちの後`)
    await page.unroute(url)
  }
})
