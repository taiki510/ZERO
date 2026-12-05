// 代表症例 CASE-01（糖尿病の再診）を、M2.5 の版で通せる場面（1・4・5・7・9）だけ画面に当てて数える（#272）。
// 症例：docs/requirements/representative-cases.md の CASE-01。数え方と、数えた結果の置き場：docs/requirements/case-comparison.md。
// 合否で判断するもの（R5 の前半・R9 の前半・S1 の書き込む向き。症例の3節の3）と、参考の R12（会計待ちまで）は expect で確かめる。操作の回数などの数字は合否にせず、最後に表として出す。
// R13（操作の記録）と S2（職種の範囲）は、流した後に DB で確かめる（case-comparison.md の4.3）。
//
// 固定する条件は、まっさらな環境で1回だけ流すことを前提にする（同じ読みの患者が2人だけいること）。
// 同じ環境で2回目を流すと準備の確かめで止まる。scripts/dev-app.sh destroy の後で up し直してから流す（CI は毎回新しい環境）。
// 動かし方：scripts/dev-app.sh e2e --grep CASE-01
import type { Browser, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { appUrl, loginByScreen, restrictToApp } from './support/devApp.ts'
import { caseMeter, formatCounts } from './support/caseMeter.ts'

test.use({ viewport: { width: 1366, height: 768 } })

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Record<string, unknown> }> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  return { status: response.status(), json: (await response.json()) as Record<string, unknown> }
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

type Prepared = { patientId: string; number: string }

/** 固定する条件：P1（架空 春子）と、同じ読みの P1'（架空 晴子）。P1 は再診の患者なので、レセコンの患者番号は前から対応づけてある。 */
async function prepare(page: Page): Promise<{ p1: Prepared; p1x: Prepared }> {
  const existing = await api(page, 'POST', '/api/patients/search', { nameKanaPrefix: 'カクウ ハルコ' })
  expect(existing.status).toBe(200)
  if ((existing.json.results as unknown[]).length !== 0) {
    throw new Error('「カクウ ハルコ」の患者が既にいます。CASE-01 は固定する条件をまっさらな環境に置きます。scripts/dev-app.sh destroy の後で up し直してください')
  }
  const register = async (name: string, birthDate: string): Promise<Prepared> => {
    const r = await api(page, 'POST', '/api/patients', {
      requestId: crypto.randomUUID(),
      name,
      nameKana: 'カクウ ハルコ',
      birthDate,
      sex: 'female',
      postalCode: null,
      address: null,
      phone: null,
    })
    expect(r.status).toBe(201)
    return { patientId: String(r.json.patientId), number: String(r.json.patientNumber).padStart(7, '0') }
  }
  const p1 = await register('架空 春子', '1958-06-10')
  const p1x = await register('架空 晴子', '1955-02-20')
  const link = await api(page, 'POST', `/api/patients/${p1.patientId}/receipt-system-link`, { externalPatientNumber: 'ZQC01P1', confirmedPatientNumber: p1.number })
  expect(link.status).toBe(201)
  return { p1, p1x }
}

/**
 * 固定する条件の「端末の状態」：医師Bの端末で P1' の患者の画面を開いておく（準備。数えない）。
 * M2.5 の開発用の医師は1人なので、医師Aと同じ利用者（dev-doctor）で、別のブラウザの文脈（別の端末に当たる）から開く。
 * P1' には本日の受付がないので、開く理由を求められたら「来院の準備」を選ぶ。
 */
async function openOtherTerminal(browser: Browser, p1x: Prepared): Promise<{ page: Page; close: () => Promise<void> }> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const page = await context.newPage()
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  await page.keyboard.press('F2')
  await page.getByLabel('カナ（先頭から）').fill('カクウ ハルコ')
  await page.keyboard.press('Enter')
  await page.getByRole('row').filter({ hasText: '1955/02/20' }).getByRole('button', { name: '開く' }).click()
  // 受付のない患者を開くとき理由を求めるかは医療機関の設定による。求められたら「来院の準備」を選ぶ。
  const reason = page.getByRole('dialog', { name: /この患者を開く理由/ })
  const opened = page.getByRole('heading', { name: new RegExp(`患者ID ${p1x.number}`) }).first()
  await expect(reason.or(opened)).toBeVisible()
  if (await reason.isVisible()) {
    await reason.getByRole('radio', { name: '来院の準備' }).check()
    await reason.getByRole('button', { name: '開く' }).click()
  }
  await expect(opened).toBeVisible()
  await expect(page.getByRole('banner')).toContainText(p1x.number)
  return { page, close: () => context.close() }
}

test('CASE-01（M2.5 の範囲：場面1・4・5・7・9）：取り違えず、記録の確定と会計連携の受理まで完結する（R5・R9 の前半、S1 の書き込む向き）。操作の数を出す', async ({ page, browser }) => {
  test.setTimeout(300_000)
  const nav = page.getByRole('navigation', { name: '業務の行き先' })

  // ---- 準備（数えない） ----
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const { p1, p1x } = await prepare(page)
  const meter = caseMeter(page)

  // ---- 場面1：医事職員A。来院した P1 を探して選び、受付する ----
  // M2.5 には予約がないので、カナで探し、生年月日と氏名で P1 を選ぶ（症例では予約一覧から選ぶ。予約からの受付は「まだ作っていない」）。
  await meter.scene('1 受付', '医事職員A')
  await meter.key('F2')
  await meter.ready(page.getByLabel('カナ（先頭から）'))
  // 探す画面を開いたときのフォーカスは「患者ID」の欄。カナの欄へは Tab で移る。
  await meter.key('Tab')
  await meter.type(page.getByLabel('カナ（先頭から）'), 'カクウ ハルコ')
  await meter.key('Enter')
  const results = page.getByRole('row').filter({ hasText: 'カクウ' })
  await meter.ready(results.nth(1))
  await expect(results).toHaveCount(2) // 同じ読みの2人が並ぶ（固定する条件）
  await meter.click(page.getByRole('row').filter({ hasText: '1958/06/10' }).getByRole('button', { name: '開く' }))
  await meter.ready(page.getByRole('heading', { name: new RegExp(`患者ID ${p1.number}`) }).first())
  await expect(page.getByRole('banner')).toContainText(p1.number)
  await meter.click(page.getByRole('button', { name: '受付する', exact: true }))
  const panel = page.getByRole('region', { name: /受付を作る/ })
  await meter.ready(panel.getByRole('radio', { name: '糖尿病内科' }))
  await expect(panel).toContainText(`患者ID ${p1.number}`)
  // 開いたときのフォーカスは診療科。矢印で選び、Tab で次の欄へ（症例では予約から引き継ぐ3項目を、ここで選び直す）。
  await meter.key('ArrowDown') // 診療科：糖尿病内科
  await meter.key('Tab')
  await meter.key('ArrowDown') // 担当医：架空 医師（開発用の医師は1人）
  await meter.key('Tab')
  await meter.key('ArrowDown') // 来院の種類：再診
  await expect(panel.getByRole('radio', { name: '糖尿病内科' })).toBeChecked()
  await expect(panel.getByRole('radio', { name: '再診' })).toBeChecked()
  const created = page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/encounters')
  await meter.key('Enter')
  const p1Encounter = String(((await (await created).json()) as { encounterId: string }).encounterId)
  await meter.ready(page.getByText(new RegExp(`受付しました：患者ID ${p1.number}`)))
  // 二重入力（ZERO の外の元）：症例では予約にある診療科・担当医・来院の種類を、受付で選び直した。
  meter.note({ outside: ['診療科', '担当医', '来院の種類'] })

  await logout(page)

  // 医師Bの端末で P1' の画面を開いておく（準備。数えない）。場面7の確定まで開いたままにする。
  const otherTerminal = await openOtherTerminal(browser, p1x)

  // ---- 場面4・5・7：医師A。患者の検索から P1 を開いて経過を見て、受付一覧から P1 の診察画面を開き、診察を始め、記録を書いて確定する ----
  // 症例では、検索の結果に P1 と P1' が並び、開いた P1 の前回の記録・検査結果を見る。M2.5 の患者の画面は基本情報だけで、
  // 前回の記録・検査結果の閲覧と確認、場面5の値の引用・対応の記録はない（まだ作っていない）。
  // M2.5 では診察画面は受付一覧から開くので、検索で P1 を開いた後に受付一覧へ移る。
  await loginByScreen(page, 'dev-doctor')
  await meter.scene('4 経過を見る（P1 を探して開き、診察画面を開く）', '医師A')
  await meter.key('F2')
  await meter.ready(page.getByLabel('カナ（先頭から）'))
  // 探す画面を開いたときのフォーカスは「患者ID」の欄。カナの欄へは Tab で移る。
  await meter.key('Tab')
  await meter.type(page.getByLabel('カナ（先頭から）'), 'カクウ ハルコ')
  await meter.key('Enter')
  const doctorResults = page.getByRole('row').filter({ hasText: 'カクウ' })
  await meter.ready(doctorResults.nth(1))
  await expect(doctorResults).toHaveCount(2) // 医師Aの端末でも P1' が候補に出る（固定する条件）
  await meter.click(page.getByRole('row').filter({ hasText: '1958/06/10' }).getByRole('button', { name: '開く' }))
  await meter.ready(page.getByRole('heading', { name: new RegExp(`患者ID ${p1.number}`) }).first())
  await expect(page.getByRole('banner')).toContainText(p1.number)
  await meter.click(nav.getByRole('button', { name: '受付一覧' }))
  const p1Row = page.getByRole('row').filter({ hasText: p1.number })
  await meter.ready(p1Row)
  await meter.click(p1Row)
  await meter.key('Enter')
  await meter.ready(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${p1.number}`) }))

  await meter.scene('5 診察し、記録を書く', '医師A')
  await meter.click(page.getByRole('button', { name: '診察を始める' }))
  await meter.ready(page.getByText('診察中', { exact: true }).first())
  // 診察を始めると、フォーカスは S の欄に移る。欄の間は Tab で移る。
  await meter.type(page.getByLabel('S（患者の訴え）'), '低血糖の症状なし。間食が増えた')
  await meter.key('Tab')
  // O：症例では予診の値と検査結果を引用する。M2.5 には予診・検査結果がないので、紙や別の画面から写す。
  await meter.type(page.getByLabel('O（診察・検査で分かったこと）'), '血圧 138/82 mmHg、脈拍 72/分、体重 58.4 kg。HbA1c 7.4%（前回 7.6%）', {
    outside: ['血圧', '脈拍', '体重', 'HbA1c（今回）', 'HbA1c（前回）'],
  })
  await meter.key('Tab')
  await meter.type(page.getByLabel('A（評価）'), '架空の評価')
  await meter.key('Tab')
  await meter.type(page.getByLabel('P（計画）'), '処方は継続。次回 採血。栄養指導を依頼。4週後に再診')
  // 下書きの保存は押さない。［内容を確かめて確定する］が、保存していない変更を先に保存してから確かめの窓を開く（ExamScreen の openConfirm）。

  await meter.scene('7 確かめて確定する', '医師A')
  await meter.click(page.getByRole('button', { name: '内容を確かめて確定する' }))
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await meter.ready(dialog)
  await expect(dialog).toContainText(`患者ID ${p1.number}`)
  await meter.click(dialog.getByRole('button', { name: '確定する' }))
  await meter.ready(page.getByText(/記録：確定（確定：/))
  // R5：記録が確定し、確定した医師・日時が残る。
  await expect(page.getByText('診察終了', { exact: true }).first()).toBeVisible()
  // R5（API）：P1 の受付に確定した記録が1つ。記録を読めるのは医師なので、医師でログインしている間に確かめる（数えない）。
  const p1Records = await api(page, 'GET', `/api/encounters/${p1Encounter}/records`)
  expect(p1Records.status).toBe(200)
  expect(p1Records.json.finalizedVersions as unknown[]).toHaveLength(1)
  // 固定する条件：医師Bの端末は、場面7の確定まで P1' を開いたまま（別の患者の画面が開いていても、医師Aの操作は P1 にだけ結び付く。S1）。
  await expect(otherTerminal.page.getByRole('banner')).toContainText(p1x.number)
  await expect(otherTerminal.page.getByRole('heading', { name: new RegExp(`患者ID ${p1x.number}`) }).first()).toBeVisible()
  await otherTerminal.close()
  await logout(page)

  // ---- 場面9：医事職員A。会計連携に送り、受理を確かめる ----
  await loginByScreen(page, 'dev-clerk')
  await meter.scene('9 会計連携に送る', '医事職員A')
  await meter.click(nav.getByRole('button', { name: '受付一覧' }))
  const billingRow = page.getByRole('row').filter({ hasText: p1.number })
  await meter.ready(billingRow)
  await expect(billingRow).toContainText('未送信')
  await meter.click(billingRow)
  await meter.key('Enter')
  await meter.ready(page.getByRole('heading', { name: new RegExp(`会計連携\\s対象：患者ID ${p1.number}`) }))
  const state = page.getByRole('region', { name: /2\. 会計連携の状態/ })
  await meter.click(state.getByRole('button', { name: '送信の内容を確かめる…' }))
  const sendDialog = page.getByRole('dialog', { name: '会計連携に送信する' })
  await meter.ready(sendDialog)
  await expect(sendDialog).toContainText('レセコンの患者番号 ZQC01P1')
  await expect(sendDialog).toContainText('確定した記録：あり')
  await meter.click(sendDialog.getByRole('button', { name: '送信する' }))
  await meter.ready(state.getByText(/レセコンが受け付けました/))
  const counts = await meter.finish()

  // ---- 合否（R・S） ----
  // R5 は、場面7の後（医師でログインしている間）に画面と API で確かめた。
  // R9：送信が受理された。
  const ledger = await api(page, 'GET', `/api/encounters/${p1Encounter}/billing-submissions`)
  expect(ledger.status).toBe(200)
  expect((ledger.json.state as { status: unknown }).status).toBe('accepted')
  // R12（M2.5 の範囲）：P1 の受付は会計待ちまで進んだ。
  const p1Visit = await api(page, 'GET', `/api/encounters/${p1Encounter}`)
  expect(p1Visit.json.status).toBe('awaiting_billing')
  // S1（書き込む向き）：P1' には受付が作られていない（本日の受付一覧に P1' の行がない）。レセコンの患者番号の対応づけもない。
  const today = await api(page, 'GET', '/api/encounters')
  expect(today.status).toBe(200)
  const todayItems = today.json.items as { patientId: string; encounterId: string }[]
  expect(todayItems.filter((i) => i.patientId === p1x.patientId)).toHaveLength(0)
  expect(todayItems.filter((i) => i.patientId === p1.patientId).map((i) => i.encounterId)).toEqual([p1Encounter])
  const otherLink = await api(page, 'GET', `/api/patients/${p1x.patientId}/receipt-system-link`)
  expect(otherLink.status === 404 || otherLink.json === null || JSON.stringify(otherLink.json) === 'null').toBe(true)

  // ---- 数（合否にしない） ----
  console.log(`CASE-01 の試し：P1=${p1.patientId} P1'=${p1x.patientId} P1の受付=${p1Encounter}`)
  console.log(formatCounts('CASE-01（M2.5）', counts))
})
