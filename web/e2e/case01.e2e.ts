// 代表症例 CASE-01（糖尿病の再診）を、今の版で通せる場面（1・2・4・5・7・9）だけ画面に当てて数える（#272。T-02 で予約からの受付と医師Bを足した。#396。場面2の資格確認は #667）。
// 症例：docs/requirements/representative-cases.md の CASE-01。数え方と、数えた結果の置き場：docs/requirements/case-comparison.md。
// 合否で判断するもの（R1、R2、R5 の前半・R9 の前半・S1 の書き込む向き。症例の3節の3）と、R12（場面9の後に会計済みまで。#542）は expect で確かめる。操作の回数などの数字は合否にせず、最後に表として出す。
// R13（操作の記録）・S2（職種の範囲）と、S1 の医師Aと医師Bを分けた判定は、流した後に DB で確かめる（case-comparison.md の4.3）。
// 医師A＝dev-doctor、医師B＝dev-doctor-b（開発用の初期データの2人目の医師。#396）。操作の記録で職員を分けるため、どちらも利用者IDを固定してログインする。
//
// 固定する条件は、まっさらな環境で1回だけ流すことを前提にする（同じ読みの患者が2人だけいること）。
// 同じ環境で2回目を流すと準備の確かめで止まる。scripts/dev-app.sh destroy の後で up し直してから流す（CI は毎回新しい環境）。
// 動かし方：scripts/dev-app.sh e2e --grep CASE-01
import type { Browser, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { appUrl, loginByScreen, restrictToApp } from './support/devApp.ts'
import { caseMeter, formatCounts } from './support/caseMeter.ts'
import { appointmentTimes, waitBeforeDayChange } from './support/caseClock.ts'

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

type EligibilityCheck = { checkId: string; checkedAt: string; checkedBy: { displayName: string } | null; outcome: string; method: string | null }

/** 受付1件の資格確認の記録（1件だけであることも確かめる）。 */
async function readEligibilityCheck(page: Page, encounterId: string): Promise<EligibilityCheck> {
  const r = await api(page, 'GET', `/api/encounters/${encounterId}`)
  expect(r.status).toBe(200)
  const checks = r.json.eligibilityChecks as EligibilityCheck[]
  expect(checks).toHaveLength(1)
  expect(checks[0]).toMatchObject({ outcome: 'verified', method: 'online_qualification', checkedBy: { displayName: '架空 事務' } })
  expect(Number.isNaN(Date.parse(checks[0].checkedAt)), '照会した日時がない').toBe(false)
  return checks[0]
}

/** 画面の表し方（HH:MM と YYYY/MM/DD。医療機関の地域の時刻）。 */
const tokyoTime = (iso: string): string => new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(new Date(iso))
const tokyoDate = (iso: string): string => new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(iso))

type Prepared = { patientId: string; number: string }
type Appointment = { appointmentId: string; startTime: string; lastSequence: number }
type Fixed = { p1: Prepared; p1x: Prepared; p1Visit: Appointment; p1Nutrition: Appointment; p1xVisit: Appointment }

/**
 * 固定する条件：P1（架空 春子）と、同じ読みの P1'（架空 晴子）。P1 は再診の患者なので、レセコンの患者番号は前から対応づけてある。
 * 当日の予約：P1 の再診（糖尿病内科・医師A）、P1 の栄養指導、P1' の再診（糖尿病内科・医師B）。P1' は症例の間に来院しない。
 */
async function prepare(page: Page): Promise<Fixed> {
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
  // P1 の主保険（場面2で選んで資格を確かめる）。番号は架空（insurance.md 8.4節の作り方）。
  const insurance = await api(page, 'POST', `/api/patients/${p1.patientId}/insurances`, {
    patientId: p1.patientId,
    requestId: crypto.randomUUID(),
    kind: 'medical',
    insurerNumber: '06000003',
    insuredSymbol: 'カクウ１',
    insuredNumber: '1234',
    insuredBranch: '00',
    insuredRelationship: 'insured',
    payerNumber: null,
    recipientNumber: null,
    validFrom: '2026-04-01',
    validTo: null,
  })
  expect(insurance.status, JSON.stringify(insurance.json)).toBe(201)

  const options = await api(page, 'GET', '/api/reception/options')
  expect(options.status).toBe(200)
  const physicians = options.json.physicians as { staffId: string; displayName: string }[]
  const doctorA = physicians.find((p) => p.displayName === '架空 医師')
  const doctorB = physicians.find((p) => p.displayName === '架空 医師B')
  expect(doctorA, '医師A（dev-doctor、架空 医師）が担当医の選択肢にない').toBeDefined()
  expect(doctorB, '医師B（dev-doctor-b、架空 医師B）が担当医の選択肢にない。開発用の初期データを入れ直してください').toBeDefined()
  const diabetes = (options.json.departments as { id: string; name: string }[]).find((d) => d.name === '糖尿病内科')
  expect(diabetes).toBeDefined()
  const list = await api(page, 'GET', '/api/appointments')
  expect(list.status).toBe(200)
  expect(list.json.items as unknown[]).toHaveLength(0)
  const today = String(list.json.serverToday)
  const [visitAt, nutritionAt, otherAt] = appointmentTimes(new Date(String(list.json.serverNow)))
  const book = async (patient: Prepared, startTime: string, kind: string, durationMinutes: number, physician: string | null, sameDay: boolean): Promise<Appointment> => {
    const r = await api(page, 'POST', '/api/appointments', {
      requestId: crypto.randomUUID(),
      patientId: patient.patientId,
      serviceDate: today,
      startTime,
      durationMinutes,
      departmentId: diabetes?.id,
      attendingPhysician: physician,
      kind,
      memo: null,
      sameDayAcknowledged: sameDay,
      identityLinkAcknowledged: false,
    })
    expect(r.status, JSON.stringify(r.json)).toBe(201)
    return { appointmentId: String(r.json.appointmentId), startTime, lastSequence: Number(r.json.lastSequence) }
  }
  const p1Visit = await book(p1, visitAt, 'consultation', 15, doctorA?.staffId ?? null, false)
  const p1Nutrition = await book(p1, nutritionAt, 'nutrition_guidance', 30, null, true)
  const p1xVisit = await book(p1x, otherAt, 'consultation', 15, doctorB?.staffId ?? null, false)

  // 起動した直後の初回の遅れを数に入れない（case-comparison.md の2節「環境」）：場面で読む一覧と検索の口を、準備の利用者で1回ずつ読んでおく（何も書かない）。
  // 患者ごとの口（患者の画面・患者の予約）は読むと P1 の操作の記録に閲覧の行が増えるので、ここでは読まない。
  for (const path of ['/api/appointments', '/api/encounters']) {
    expect((await api(page, 'GET', path)).status).toBe(200)
  }
  expect((await api(page, 'POST', '/api/patients/search', { nameKanaPrefix: 'カクウ ハルコ' })).status).toBe(200)
  return { p1, p1x, p1Visit, p1Nutrition, p1xVisit }
}

/**
 * 固定する条件の「端末の状態」：医師Bの端末で P1' の患者の画面を開いておく（準備。数えない）。
 * 医師B（dev-doctor-b。医師Aと別の職員）で、別のブラウザの文脈（別の端末に当たる）から開く。
 * P1' には本日の受付がないので、開く理由を求められたら「来院の準備」を選ぶ。
 */
async function openOtherTerminal(browser: Browser, p1x: Prepared): Promise<{ page: Page; close: () => Promise<void> }> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const page = await context.newPage()
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor-b', { exact: true })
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

test('CASE-01（場面1・2・4・5・7・9 と9の後）：取り違えず、予約からの受付、資格確認、記録の確定、会計連携の受理、会計の結果と会計済みまで完結する（R1、R2、R5・R9 の前半、R12、S1 の書き込む向き）。操作の数を出す', async ({ page, browser }) => {
  // 流している途中で日付をまたぐと、予約の日と受付の日がずれ、23:40 より後は本日の予約を置けない。
  // 23:38 から後に流し始めたときは、ログインの前に日付が変わるまで待ち（最長22分30秒。CI の e2e ジョブの持ち時間30分に収まる数え方は caseClock.ts の LAST_START_SECONDS）、持ち時間をその分延ばす。
  // サーバーの今の時刻は、ログインの要らない応答の Date の見出しで読む（待つ間にログインの期限が切れないよう、ログインの前に待つ）。
  const dateHeader = (await page.request.get('/')).headers()['date']
  expect(dateHeader, 'サーバーの応答に Date の見出しがない').toBeDefined()
  const wait = waitBeforeDayChange(new Date(String(dateHeader)))
  test.setTimeout(300_000 + wait)
  if (wait > 0) {
    console.log(`CASE-01：日付をまたぐ時間帯なので、日付が変わるまで ${Math.ceil(wait / 1000)} 秒待ってから流します`)
    await page.waitForTimeout(wait)
  }
  const nav = page.getByRole('navigation', { name: '業務の行き先' })

  // ---- 準備（数えない） ----
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const { p1, p1x, p1Visit, p1Nutrition, p1xVisit } = await prepare(page)
  const meter = caseMeter(page)

  // ---- 場面1：医事職員A。来院した P1 を予約一覧で見つけ、予約から受付する ----
  await meter.scene('1 受付', '医事職員A')
  await meter.click(nav.getByRole('button', { name: '予約一覧' }))
  const p1Appointment = page.getByRole('row', { name: new RegExp(`^${p1Visit.startTime}.*${p1.number}`) })
  await meter.ready(p1Appointment)
  // 当日の予約一覧に、同じ読みの P1'（医師B）の行が P1 と並ぶ（固定する条件）。
  await expect(page.getByRole('row', { name: new RegExp(`^${p1xVisit.startTime}.*${p1x.number}`) })).toContainText('架空 医師B')
  await expect(p1Appointment).toContainText('架空 医師')
  // 一覧を開いたときのフォーカスは1行目（時刻の順で P1 の再診）。Enter の既定は［患者を開いて受け付ける］。
  await expect(p1Appointment).toBeFocused()
  await meter.key('Enter')
  const panel = page.getByRole('region', { name: /受付を作る（予約から）/ })
  await meter.ready(panel)
  await expect(page.getByRole('banner')).toContainText(p1.number)
  await expect(panel).toContainText(`患者ID ${p1.number}`)
  // 本人の確かめ（HZ-205）：同じ読みの患者がいるので、来院した方の生年月日を入れる（フォーカスはその欄）。
  await meter.type(panel.getByLabel('来院した方の生年月日*'), '19580610')
  await expect(panel).toContainText('この患者と合っています')
  // 診療科・担当医は予約の値が入っている。来院の種類は予約が持たないので選ぶ。
  await expect(panel.getByRole('radio', { name: /糖尿病内科/ })).toBeChecked()
  await expect(panel.getByLabel('担当医*').locator('option:checked')).toHaveText(/^架空 医師(（予約の値）)?$/)
  // 結び付ける予約と、この患者の本日のほかの予約（栄養指導）が段に出る（HZ-204）。
  await expect(panel).toContainText(p1Visit.startTime)
  await expect(panel).toContainText(p1Nutrition.startTime)
  await meter.key('Tab') // 診療科（予約の値のまま）
  await meter.key('Tab') // 担当医（予約の値のまま）
  await meter.key('Tab') // 来院の種類
  await meter.key('ArrowDown') // 来院の種類：再診
  await expect(panel.getByRole('radio', { name: '再診' })).toBeChecked()
  const created = page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/encounters')
  await meter.key('Enter')
  const p1Encounter = String(((await (await created).json()) as { encounterId: string }).encounterId)
  await meter.ready(page.getByText(new RegExp(`受付しました：患者ID ${p1.number}`)))
  // 二重入力（ZERO の外の元）：症例では予約の種類「再診」から引き継ぐ来院の種類を、受付で選んだ（ZERO の予約は来院の種類を持たない。appointments.md 13.6）。
  // 生年月日は本人の確かめ（来院した方に言ってもらう値と照らす。HZ-205）で、写す入力ではないので二重入力に数えない。
  meter.note({ outside: ['来院の種類'] })

  // ---- 場面2：医事職員A。受付一覧の「保険と資格確認」から保険を選び、資格確認の結果を記録する（CASE-01-R2。#667） ----
  await meter.scene('2 資格確認', '医事職員A')
  await meter.click(nav.getByRole('button', { name: '受付一覧' }))
  const receptionRow = page.getByRole('row').filter({ hasText: p1.number })
  await meter.ready(receptionRow)
  await expect(receptionRow).toContainText('資格確認：未記録')
  await meter.click(receptionRow)
  await meter.click(page.getByRole('button', { name: '保険と資格確認' }))
  const insuranceDialog = page.getByRole('dialog', { name: '保険と資格確認' })
  const medicalChoice = insuranceDialog.getByRole('group', { name: '主保険（1つまで）' }).getByRole('radio', { name: /06000003/ })
  await meter.ready(medicalChoice)
  // 開いた窓が P1 のもの（同じ読みの P1' と取り違えない。UI-3-7）。
  await expect(insuranceDialog).toContainText(`患者ID ${p1.number}`)
  await expect(insuranceDialog).toContainText('架空 春子')
  await expect(insuranceDialog).not.toContainText(p1x.number)
  await meter.click(medicalChoice)
  await meter.click(insuranceDialog.getByRole('button', { name: 'この保険で受け付ける' }))
  await meter.ready(insuranceDialog.getByText('保険を選びました。'))
  await meter.click(insuranceDialog.getByRole('radio', { name: '確認できた' }))
  await meter.click(insuranceDialog.getByRole('radio', { name: '電子資格確認' }))
  await meter.click(insuranceDialog.getByRole('group', { name: 'どの保険について' }).getByRole('radio', { name: /06000003/ }))
  const checked = page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === `/api/encounters/${p1Encounter}/eligibility-checks`)
  await meter.click(insuranceDialog.getByRole('button', { name: '資格確認を記録する' }))
  expect((await checked).status()).toBe(201)
  await meter.ready(insuranceDialog.getByText('資格確認を記録しました。'))
  // R2：受付の資格確認の記録に、照会した職員と日時が残る。日時は、受付の診療日（窓の上）と記録の行の時刻で画面に出る。
  const p1Check = await readEligibilityCheck(page, p1Encounter)
  const records = insuranceDialog.getByRole('region', { name: '資格確認の記録' }).getByRole('listitem')
  await expect(records).toHaveCount(1)
  await expect(records).toContainText(`${tokyoTime(p1Check.checkedAt)}　確認できた　電子資格確認`)
  await expect(records).toContainText('06000003')
  await expect(records).toContainText('架空 事務')
  await expect(insuranceDialog).toContainText(`診療日 ${tokyoDate(p1Check.checkedAt)}`)
  await meter.click(insuranceDialog.getByRole('button', { name: '閉じる' }))
  await meter.ready(receptionRow.getByText('資格確認：確認済み'))
  await logout(page)

  // 医師Bの端末で P1' の画面を開いておく（準備。数えない）。場面7の確定まで開いたままにする。
  const otherTerminal = await openOtherTerminal(browser, p1x)

  // ---- 場面4・5・7：医師A。患者の検索から P1 を開いて経過を見て、受付一覧から P1 の診察画面を開き、診察を始め、記録を書いて確定する ----
  // 症例では、検索の結果に P1 と P1' が並び、開いた P1 の前回の記録・検査結果を見る。今の版の患者の画面は基本情報だけで、
  // 前回の記録・検査結果の閲覧と確認、場面5の値の引用・対応の記録はない（まだ作っていない）。
  // 今の版では診察画面は受付一覧から開くので、検索で P1 を開いた後に受付一覧へ移る。
  await loginByScreen(page, 'dev-doctor', { exact: true })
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
  // O：症例では予診の値と検査結果を引用する。今の版には予診・検査結果がないので、紙や別の画面から写す。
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

  // ---- 場面9の後：医事職員A。レセコンで会計を確定した後、会計の結果を照会して金額と照会日時を見て、受付を「会計済み」にする（R12。M3-13、#542） ----
  // 模擬の相手は、開発の環境では照会のときに会計の済んでいない受付の会計を架空の金額（請求 1,230 円・入金 1,230 円・未収 0 円）で確定させる
  // （レセコンで会計を確定した場面を模す。試験用の HTTP の口は作らない。billing-link-m3.md 14.7）。P1 の識別情報は開発の環境の模擬の患者の台帳にある。
  await meter.scene('9の後 会計の結果を照会し、会計済みにする', '医事職員A')
  const settlement = page.getByRole('region', { name: '4. 会計の結果' })
  await meter.click(settlement.getByRole('button', { name: '会計の結果を照会する' }))
  const invoices = settlement.getByRole('table')
  await meter.ready(invoices)
  // REQ-510 の1・2：伝票番号・請求額・入金額・未収と照会日時を、レセコンの値のまま出す（合計の行を作らない）。
  await expect(settlement).toContainText(/照会：\d{4}\/\d{2}\/\d{2} \d{2}:\d{2}（架空 事務）/)
  await expect(invoices.getByRole('row')).toHaveCount(2)
  await expect(invoices.getByRole('row').nth(1)).toContainText(/1,230 円\s*1,230 円\s*0 円/)
  await meter.click(settlement.getByRole('button', { name: '会計済みにする…' }))
  const settleDialog = page.getByRole('dialog', { name: '受付を会計済みにする' })
  await meter.ready(settleDialog)
  await expect(settleDialog).toContainText(`患者ID ${p1.number}`)
  await expect(settleDialog).toContainText('請求額 1,230 円')
  await meter.click(settleDialog.getByRole('button', { name: '会計済みにする' }))
  await meter.ready(settlement.getByText('受付を「会計済み」にしました。'))
  await expect(page.getByRole('heading', { name: new RegExp(`会計連携\\s対象：患者ID ${p1.number}`) })).toBeVisible()
  await expect(page.locator('.exam-header')).toContainText('受付の状態：会計済み')
  // UI-7-6：会計済みにした後（受付の読み直しで状態が変わり、会計の結果をもう一度読み直した後も）、フォーカスは［会計の結果を照会する］
  // （なければ節の見出し）にあり、body に落ちない。キーボードで操作する職員が、どこにいるかを見失わない。
  const inquireAgain = settlement.getByRole('button', { name: '会計の結果を照会する' })
  const afterSettle = (await inquireAgain.count()) > 0 ? inquireAgain : settlement.getByRole('heading', { name: '4. 会計の結果' })
  await expect(afterSettle).toBeFocused()
  if ((await inquireAgain.count()) > 0) await expect(inquireAgain).toBeEnabled()
  await expect(afterSettle).toBeFocused()
  expect(await page.evaluate(() => document.activeElement === document.body)).toBe(false)
  const counts = await meter.finish()

  // ---- 合否（R・S） ----
  // R5 は、場面7の後（医師でログインしている間）に画面と API で確かめた。
  // R9：送信が受理された。
  const ledger = await api(page, 'GET', `/api/encounters/${p1Encounter}/billing-submissions`)
  expect(ledger.status).toBe(200)
  expect((ledger.json.state as { status: unknown }).status).toBe('accepted')
  // R12：P1 の受付は「会計済み」まで進んだ。会計の結果は、照会で見つけた伝票（会計確定済み）と、会計済みにした職員を持つ。
  const p1EncounterState = await api(page, 'GET', `/api/encounters/${p1Encounter}`)
  expect(p1EncounterState.json.status).toBe('settled')
  // R2：会計済みまで進んだ後も、P1 の受付に場面2の資格確認（職員・日時）が同じ1件のまま残っている。
  expect(await readEligibilityCheck(page, p1Encounter)).toEqual(p1Check)
  const p1Settlement = await api(page, 'GET', `/api/encounters/${p1Encounter}/settlement`)
  expect(p1Settlement.status).toBe(200)
  expect(p1Settlement.json.settlement).toMatchObject({ state: 'found', confirmation: { mode: 'manual', confirmedBy: { displayName: '架空 事務' } } })
  // S1（書き込む向き）：P1' には受付が作られていない（本日の受付一覧に P1' の行がない）。レセコンの患者番号の対応づけもない。
  const today = await api(page, 'GET', '/api/encounters')
  expect(today.status).toBe(200)
  const todayItems = today.json.items as { patientId: string; encounterId: string; appointmentId: string | null }[]
  expect(todayItems.filter((i) => i.patientId === p1x.patientId)).toHaveLength(0)
  expect(todayItems.filter((i) => i.patientId === p1.patientId).map((i) => i.encounterId)).toEqual([p1Encounter])
  // R12：症例の患者（P1・P1'）の本日の受付は、どれも「会計済み」か「取消」で、途中の状態の受付が残っていない。
  // 数えるのは症例の患者の受付だけ（同じ環境でほかの通し試験が作った受付は、この症例の日の終わりの見直しの対象でない）。
  const caseEncounters = (today.json.items as { patientId: string; status: string; billing: { settlement?: { state: string } | null } }[]).filter(
    (i) => i.patientId === p1.patientId || i.patientId === p1x.patientId,
  )
  expect(caseEncounters.length).toBeGreaterThan(0)
  expect(caseEncounters.filter((i) => i.status !== 'settled' && i.status !== 'cancelled')).toEqual([])
  // REQ-502 の3：受付一覧の行の会計連携は「会計確定済み」（最新の照会が伝票を見つけた）。金額は一覧に出さない。
  expect(caseEncounters.find((i) => i.patientId === p1.patientId)?.billing.settlement?.state).toBe('found')
  expect(JSON.stringify(today.json)).not.toMatch(/invoice|billed|unpaid/)
  // S1：P1' には受付もレセコンの患者番号の対応もないので、会計の結果は照会されず、P1 の画面に出るのは P1 の受付の伝票だけ（上の照会・会計済みは P1 の受付と患者で行った）。
  // R1：P1 の再診の予約は受診済みになり、P1 の受付に結び付いた。P1 の栄養指導の予約（場面8はまだ作っていない）と P1' の予約は、始まりと同じ「予約済み」のまま、番号も変わらない。
  const appointments = await api(page, 'GET', '/api/appointments')
  expect(appointments.status).toBe(200)
  const byId = new Map((appointments.json.items as { appointmentId: string; status: string; encounterId: string | null; lastSequence: number }[]).map((i) => [i.appointmentId, i]))
  expect(byId.get(p1Visit.appointmentId)).toMatchObject({ status: 'fulfilled', encounterId: p1Encounter })
  expect(byId.get(p1Nutrition.appointmentId)).toMatchObject({ status: 'booked', encounterId: null, lastSequence: p1Nutrition.lastSequence })
  expect(byId.get(p1xVisit.appointmentId)).toMatchObject({ status: 'booked', encounterId: null, lastSequence: p1xVisit.lastSequence })
  expect(todayItems.find((i) => i.encounterId === p1Encounter)).toMatchObject({ appointmentId: p1Visit.appointmentId })
  const otherLink = await api(page, 'GET', `/api/patients/${p1x.patientId}/receipt-system-link`)
  expect(otherLink.status === 404 || otherLink.json === null || JSON.stringify(otherLink.json) === 'null').toBe(true)

  // ---- 数（合否にしない） ----
  console.log(`CASE-01 の試し：P1=${p1.patientId} P1'=${p1x.patientId} P1の受付=${p1Encounter}`)
  const countsTable = formatCounts('CASE-01（T-02 の手順に場面2を足したもの）', counts)
  console.log(countsTable)
  // 通し点検で読めるように、試験の報告（CI の成果物）にも付ける。K の目標は合否にしない（体験の設計 6節。#857）。
  await test.info().attach('case01-counts.md', { body: countsTable, contentType: 'text/markdown' })
})
