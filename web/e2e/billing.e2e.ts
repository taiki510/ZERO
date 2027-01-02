// 会計連携の画面B（#289。docs/specs/visit-flow.md 14.8節）を、本物のブラウザと手元で起動したアプリ（模擬の相手）で通す。
// 画面とAPIの形の食い違い（項目名・状態の符号）と、患者の対応づけ・送信の取り違え（HZ-106）を、本物のサーバーで確かめる。
// 受付と記録の確定は、画面の試験（reception・診察）で確かめているので、ここでは API で準備する（同じ利用者・同じ Cookie で呼ぶ）。
// レセコンの患者番号は毎回ちがう普通の値（模擬の相手が受け付ける）にする。故障の値（99001〜）は医療機関の中で一人にしか付けられず、
// 手元のアプリで何度も流すと使い切るため、ここでは使わない（状態ごとの文と操作は web/src/billing/billing.test.tsx が確かめる）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'

// 「ナ」「ハ」は使わない：症例の固定の読み（カクウ ナツオ・カクウ ハルコ）に先頭一致すると、後で流れる CASE-01・02 が落ちる（#1567）
const letters = 'アイウエオカキクケコサシスセソタチツテトニヌネノヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

async function api(page: Page, method: string, path: string, body?: unknown): Promise<Record<string, unknown>> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  return (await response.json()) as Record<string, unknown>
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

test('REQ-501・REQ-502-1：医事職員が受付一覧から会計連携を開き、患者番号を見比べて対応づけ、送る内容を確かめて送ると受理になる', async ({ page }) => {
  test.setTimeout(120000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const options = (await api(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string }[] }
  const patient = await api(page, 'POST', '/api/patients', {
    requestId: crypto.randomUUID(),
    name: '架空 会計',
    nameKana: kana,
    birthDate: '1990-02-02',
    sex: 'male',
    postalCode: null,
    address: null,
    phone: null,
  })
  const encounter = await api(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: patient.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians[0].staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  const encounterId = String(encounter.encounterId)
  await logout(page)

  // 医師が記録を確定する（受付は「診察終了」になる）。
  await loginByScreen(page, 'dev-doctor')
  await api(page, 'POST', `/api/encounters/${encounterId}/start-examination`, { patientId: patient.patientId })
  const detail = await api(page, 'GET', `/api/encounters/${encounterId}`)
  const record = await api(page, 'POST', `/api/encounters/${encounterId}/records`, { requestId: crypto.randomUUID(), patientId: patient.patientId, recordType: 'physician_soap' })
  const saved = await api(page, 'PUT', `/api/records/${String(record.recordId)}/draft`, {
    patientId: patient.patientId,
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
  await api(page, 'POST', `/api/records/${String(record.recordId)}/finalize`, { requestId: crypto.randomUUID(), patientId: patient.patientId, encounterId, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })
  await logout(page)

  // 医事職員：受付一覧の行の上の Enter で会計連携を開く（14.3節）。
  await loginByScreen(page, 'dev-clerk')
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: kana })
  await expect(row).toContainText('未送信')
  await row.click()
  await row.press('Enter')
  const number = String(patient.patientNumber).padStart(7, '0')
  await expect(page.getByRole('heading', { name: new RegExp(`会計連携\\s対象：患者ID ${number}`) })).toBeVisible()
  const state = page.getByRole('region', { name: /2\. 来院/ })
  await expect(state).toContainText('先にレセコンの患者番号を対応づけてください（上の1）')
  await expect(state.getByRole('button', { name: '送信の内容を確かめる…' })).toBeDisabled()

  // 対応づけ：確かめの画面に ZERO の患者と番号を出す（HZ-106）。
  const external = `ZQ${Date.now().toString(36).toUpperCase()}`
  const input = page.getByRole('textbox', { name: 'レセコンの患者番号' })
  await expect(input).toBeFocused()
  await input.fill(external)
  await page.getByRole('button', { name: '対応づける…' }).click()
  const linkDialog = page.getByRole('dialog', { name: 'レセコンの患者番号を対応づける' })
  await expect(linkDialog).toContainText(/ZERO の患者：.+/)
  await expect(linkDialog.locator('[data-part="dialog-patient"]')).toContainText(`患者ID ${number}`)
  await expect(linkDialog).toContainText(`レセコンの患者番号：${external}`)
  await linkDialog.getByRole('button', { name: '対応づける', exact: true }).click()
  await expect(page.getByText(/未確認：対応づけたときは、レセコンの患者と照らし終えていません/)).toBeVisible()
  await expect(page.getByText(/対応づけ：架空 事務/)).toBeVisible()
  // 対応づけの後は「次にすること」の最初の操作にフォーカスを置く（UI-7-6、14.11節。body に落とさない）。
  await expect(state.getByRole('button', { name: '送信の内容を確かめる…' })).toBeFocused()

  // 送信：送る内容の全体を確かめてから送る。Enter 1回では送らない（UI-5-4）。
  await state.getByRole('button', { name: '送信の内容を確かめる…' }).click()
  const sendDialog = page.getByRole('dialog', { name: '会計連携に送信する' })
  await expect(sendDialog).toContainText(`送る内容：レセコンの患者番号 ${external}（未確認）`)
  await expect(sendDialog).toContainText('確定した記録：あり')
  await page.keyboard.press('Enter')
  await expect(sendDialog).toBeVisible()

  // 応答が届かない送信（UI-7-6）：サーバーには届け、応答だけ落とす。送信の間も結果が分からないときも、フォーカスは確かめの画面の中にあり、
  // Tab で後ろの画面へ出ない。Esc で閉じると［送信されたか確かめる］に置く（同じ鍵で確かめ直すだけ）。
  const focusInDialog = () => page.evaluate(() => document.activeElement?.closest('[role="dialog"]') !== null)
  let release: () => void = () => undefined
  const held = new Promise<void>((r) => (release = r))
  const submitUrl = `**/api/encounters/${encounterId}/billing-submissions`
  await page.route(submitUrl, async (route) => {
    if (route.request().method() !== 'POST') return route.continue()
    const response = await route.fetch()
    await held
    expect(response.status()).toBeLessThan(500)
    await route.abort('connectionreset')
  })
  await sendDialog.getByRole('button', { name: '送信する' }).click()
  await expect(sendDialog.getByText(/送信しています…/)).toBeFocused()
  await page.keyboard.press('Tab')
  expect(await focusInDialog()).toBe(true)
  release()
  await expect(sendDialog).toContainText('送信できたかどうか確かめられませんでした')
  expect(await focusInDialog()).toBe(true)
  for (let i = 0; i < 4; i++) {
    await page.keyboard.press('Tab')
    expect(await focusInDialog()).toBe(true)
  }
  await page.keyboard.press('Escape')
  await expect(sendDialog).toBeHidden()
  await page.unroute(submitUrl)
  const check = state.getByRole('button', { name: '送信されたか確かめる' })
  await expect(check).toBeFocused()
  await expect(state.getByRole('button', { name: '送信の内容を確かめる…' })).toHaveCount(0)
  await page.keyboard.press('Enter')
  await expect(sendDialog).toBeVisible()
  await sendDialog.getByRole('button', { name: '送信されたか確かめる' }).click()
  await expect(state).toContainText(/レセコンが受け付けました（レセコンの受付：.+）。/)
  // 受理の後は来院に操作がないので、中途データの節へ移る。この受付には送る処方・病名・検査・栄養指導がないので、その知らせに置く（billing-link-m3-ui.md 14.11。body に落とさない）。
  await expect(page.getByRole('region', { name: /^3\. 中途データ/ }).locator(':focus')).toContainText('送る処方・病名・検査・栄養指導がありません。')
  // 送信の記録は1行だけ（同じ鍵で確かめたので二重にならない）。
  await expect(page.getByRole('table', { name: /送信と照会の記録/ }).getByRole('row')).toHaveCount(2)
  await expect(page.getByRole('table', { name: /送信と照会の記録/ }).getByRole('row').nth(1)).toContainText('受理')

  // 受付一覧に戻ると、会計連携の列が「受理」、状態が「会計待ち」。
  await page.getByRole('button', { name: '受付一覧に戻る' }).click()
  await expect(row).toContainText('会計待ち')
  await expect(row).toContainText('受理')
  await expect(page.getByText(/会計連携の要対応：\d+件/)).toBeVisible()
})
