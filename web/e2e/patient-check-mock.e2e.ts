// #1636 の A（リスクA。HZ-106）の実装者の通し試験：レセコンの患者との照らしを、本物のサーバーと模擬のレセコンの台帳で通す（応答は差し替えない）。
// 受入テスト（patient-check.e2e.ts）が「台帳の架空データができてから」とした OA-V1 の目印・OA-V5 まで（来院の送信は flow.e2e.ts が通す）。
// 台帳の架空の患者：src/Zero.Api/DevelopmentSeed.cs の 01601（合う）・01602（3項目とも違う）・01609（いない）。氏名・番号はすべて架空。
// 01601 は医療機関の中で一人にしか対応づけられない。同じ環境で2回目に動かすときは、scripts/dev-app.sh destroy の後で up し直す（flow.e2e.ts の 99007 と同じ）。
import type { Page, Response } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'

type Json = Record<string, unknown>
/** 01602 の患者のカナの目印（レセコンの側の値）。画面にも応答にも出てはならない。 */
const strangerMark = 'ベツジンメジルシ'

async function post(page: Page, path: string, body: unknown): Promise<{ status: number; json: Json }> {
  const response = await page.request.fetch(path, { method: 'POST', headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' }, data: JSON.stringify(body) })
  const text = await response.text()
  return { status: response.status(), json: (text.startsWith('{') ? JSON.parse(text) : {}) as Json }
}

/** 台帳の 01601 と合う患者（カナは「カクウ」と「テラシ」・1961/06/30・男）と、今日の受付。 */
async function prepare(page: Page): Promise<{ number: string }> {
  const body = { requestId: crypto.randomUUID(), name: '架空　照', nameKana: 'カクウ　テラシ', birthDate: '1961-06-30', sex: 'male', postalCode: null, address: '架空県架空市1-6-36', phone: null }
  let patient = await post(page, '/api/patients', body)
  if (patient.status === 409) {
    const candidatePatientIds = ((patient.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
    patient = await post(page, '/api/patients', { ...body, requestId: crypto.randomUUID(), duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(patient.status, '準備：患者の登録').toBeLessThan(400)
  const options = (await (await page.request.get('/api/reception/options')).json()) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const encounter = await post(page, '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: patient.json.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((d) => d.displayName === '架空 医師')!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  expect(encounter.status, '準備：受付').toBeLessThan(400)
  return { number: String(patient.json.patientNumber).padStart(7, '0') }
}

test('#1636 OA-V1・V5・HZ-106（本物のサーバーと模擬のレセコンの台帳）：別の患者の番号では対応づかず、レセコンの側の値が画面にも応答にも出ない。正しい番号なら、レセコンの形の番号で対応づく', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const { number } = await prepare(page)
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: number })
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`会計連携\\s対象：患者ID ${number}`) })).toBeVisible()
  const link = page.getByRole('main').getByRole('region', { name: /レセコンの患者番号$/ })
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
