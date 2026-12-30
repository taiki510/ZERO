// 代表症例 CASE-01（糖尿病の再診）の場面1〜11 を画面に当てて数える（#272。T-02 で予約からの受付と医師B。#396。場面2の資格確認は #667、場面3の予診は #531、場面5の引用は #535。場面4・5の確認と対応、場面6〜9・11 は T-05 の #553）。
// 症例：docs/requirements/representative-cases.md の CASE-01。数え方と、数えた結果の置き場：docs/requirements/case-comparison.md。
// 合否で判断するもの（R1〜R12 と、S1 の書き込む向き・引用する向き・写す向き（写す元の候補が1件だけ））は expect で確かめる。操作の回数などの数字は合否にせず、最後に表として出す。
// R13（操作の記録）・S2（職種の範囲）と、S1 の医師Aと医師Bを分けた判定は、流した後に DB で確かめる（case-comparison.md の4.3）。
// 前回の受診（D-28）は過去の日付で置けないので、本日の別の受付（内科）で代える（preparePreviousVisit）。写す向きの S1 の「P1' の処方が候補に出ない」は、P1' に受付を作らない条件のためここでは置けない（web/e2e/prescription-mixups.e2e.ts と API の試験）。
// 前回の検査結果（D-27。P1 は HbA1c 7.4%、P1' は 8.3%）は、準備として API で入れる（数えない）。その前の値（D-56・D-84）と P1' の前回の記録・処方は置いていない。
// 医師A＝dev-doctor、医師B＝dev-doctor-b（開発用の初期データの2人目の医師。#396）、看護師A＝dev-nurse。操作の記録で職員を分けるため、どれも利用者IDを固定してログインする。
//
// 固定する条件は、まっさらな環境で1回だけ流すことを前提にする（同じ読みの患者が2人だけいること）。
// 同じ環境で2回目を流すと準備の確かめで止まる。scripts/dev-app.sh destroy の後で up し直してから流す（CI は毎回新しい環境）。
// 2本目の試験（場面3の範囲の外）は、CASE-01 の患者も数も使わない別の患者で流す。1本目の後に流れるので、1本目の「まっさらな環境」を崩さない。
// 動かし方：scripts/dev-app.sh e2e --grep CASE-01
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiHeaders, appUrl, loginByScreen, restrictToApp, type DevUserId } from './support/devApp.ts'
import { caseMeter, formatCounts } from './support/caseMeter.ts'
import { appointmentTimes, waitBeforeDayChange } from './support/caseClock.ts'

test.use({ viewport: { width: 1366, height: 768 } })

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Record<string, unknown> }> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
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

type Preinterview = {
  measuredAt: string
  recordedAt: string
  recordedBy: { displayName: string }
  profession: string
  interview: string | null
  measurements: { itemName: string; value: string; unit: string }[]
}

/** 場面3で看護師Aが入れる値（representative-cases.md の CASE-01 の場面3）と、画面での表し方。 */
const p1Interview = '低血糖の症状はなし。食事は間食が増えた'
const p1Measurements = ['血圧（上） 138 mmHg', '血圧（下） 82 mmHg', '脈拍 72 回/分', '体重 58.4 kg']
/** 医師の診察画面の参照の面と引用の行での表し方。引用の単位にそろえ、血圧の上と下を1行にする（record-quotations.md 14.3）。 */
const p1QuotableValues = ['血圧 138/82 mmHg', '脈拍 72 回/分', '体重 58.4 kg']

/** 受付1件の予診（API）。 */
async function readPreinterviews(page: Page, encounterId: string, patientId: string): Promise<Preinterview[]> {
  const r = await api(page, 'GET', `/api/encounters/${encounterId}/preinterviews?patientId=${patientId}`)
  expect(r.status).toBe(200)
  expect(r.json).toMatchObject({ patientId, encounterId })
  return r.json.preinterviews as Preinterview[]
}

/** 画面の予診1件に、P1 の値と単位（過不足なし）・聞き取り・測った日時・記録した日時・記録した看護師が出ている。 */
async function expectP1Preinterview(article: Locator, row: Preinterview, values: readonly string[] = p1Measurements): Promise<void> {
  await expect(article).toHaveCount(1)
  await expect(article.getByRole('listitem')).toHaveText([...values])
  await expect(article).toContainText(`聞き取り：${p1Interview}`)
  await expect(article).toContainText(`測った日時 ${tokyoDate(row.measuredAt)} ${tokyoTime(row.measuredAt)}`)
  await expect(article).toContainText(`記録した日時 ${tokyoDate(row.recordedAt)} ${tokyoTime(row.recordedAt)}`)
  await expect(article).toContainText('記録した職員：架空 看護師（看護師）')
}

/** 準備（数えない。医師で）：受付に、開発用の架空のマスタの錠の薬1行・28日分の院外の処方を作って確定する。 */
async function finalizeOutsidePrescription(page: Page, patientId: string, encounterId: string): Promise<string> {
  const ok = async (method: string, path: string, body?: unknown) => {
    const r = await api(page, method, path, body)
    expect(r.status, `${method} ${path} ${JSON.stringify(r.json)}`).toBeLessThan(400)
    return r.json
  }
  const drug = ((await ok('GET', '/api/order-masters/drugs?q=ZX&limit=50')).items as { code: string; releaseId: string; units: { code: string }[] }[]).find((d) => d.units.some((u) => u.code === 'tablet'))
  const usage = ((await ok('GET', '/api/order-masters/usages')).items as { code: string; releaseId: string; timesPerDay: number | null; durationKind: string }[]).find((u) => u.durationKind === 'days' && u.timesPerDay === 3)
  if (drug === undefined || usage === undefined) throw new Error('架空のマスタに、錠の薬か1日3回の用法がない')
  const created = await ok('POST', `/api/encounters/${encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId })
  const path = `/api/prescriptions/${String(created.prescriptionId)}`
  const saved = await ok('PUT', `${path}/draft`, {
    patientId, encounterId, expectedRevision: created.revision, dispensing: 'outside',
    lines: [{
      lineNo: 1, drugReleaseId: drug.releaseId, drugCode: drug.code,
      dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' },
      usageReleaseId: usage.releaseId, usageCode: usage.code, duration: { kind: 'days', value: '28' }, note: '',
    }],
  })
  const done = await ok('POST', `${path}/finalize`, { requestId: crypto.randomUUID(), patientId, encounterId, expectedRevision: saved.revision, acknowledgedNoteLines: [] })
  return String(done.versionId)
}

/**
 * 固定する条件の「前回の受診（D-28）」の代わり（準備。数えない）：過去の日付の受付は画面からも API からも作れないので、本日の別の受付（内科）に、
 * 病名（2型糖尿病・高血圧症）、院外の処方1剤の確定、確定した記録を置く。場面6の「前回の処方を写す」の元になる。受付の作成は医事職員、残りは医師A。
 */
async function preparePreviousVisit(clerk: Page, patientId: string, doctorA: string): Promise<string> {
  const options = await api(clerk, 'GET', '/api/reception/options')
  const internal = (options.json.departments as { id: string; name: string }[]).find((d) => d.name === '内科')
  expect(internal, '内科がない').toBeDefined()
  const encounter = await api(clerk, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId, departmentId: internal!.id, attendingPhysician: doctorA, visitKind: 'return', identityLinkAcknowledged: false, sameDayReason: '架空の前回の受診の代わり',
  })
  expect(encounter.status, JSON.stringify(encounter.json)).toBe(201)
  return String(encounter.json.encounterId)
}

async function finishPreviousVisit(doctor: Page, patientId: string, encounterId: string): Promise<string> {
  const ok = async (method: string, path: string, body?: unknown) => {
    const r = await api(doctor, method, path, body)
    expect(r.status, `${method} ${path} ${JSON.stringify(r.json)}`).toBeLessThan(400)
    return r.json
  }
  await ok('POST', `/api/encounters/${encounterId}/start-examination`, { patientId })
  for (const [query, primary] of [['糖尿病', true], ['高血圧', false]] as const) {
    const found = ((await ok('GET', `/api/order-masters/diseases?q=${encodeURIComponent(query)}&limit=20`)).items as { releaseId: string; code: string }[])[0]
    if (found === undefined) throw new Error(`架空の病名のマスタに「${query}」がない`)
    await ok('POST', `/api/encounters/${encounterId}/diseases`, {
      requestId: crypto.randomUUID(), patientId,
      disease: { name: { coded: true, releaseId: found.releaseId, code: found.code }, modifiers: [], startedOn: '2026-01-01', suspected: false, primary, outcome: { kind: 'none' } },
    })
  }
  const versionId = await finalizeOutsidePrescription(doctor, patientId, encounterId)
  const detail = await ok('GET', `/api/encounters/${encounterId}`)
  const own = { patientId, encounterId }
  const record = await ok('POST', `/api/encounters/${encounterId}/records`, { requestId: crypto.randomUUID(), patientId, recordType: 'physician_soap' })
  const saved = await ok('PUT', `/api/records/${String(record.recordId)}/draft`, { ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: record.revision, clinicalAt: detail.acceptedAt, subjective: '架空の前回の訴え', objective: '', assessment: '', plan: '4週後、次回 栄養指導' })
  await ok('POST', `/api/records/${String(record.recordId)}/finalize`, { requestId: crypto.randomUUID(), ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })
  return versionId
}

/** P1・P1' の氏名の、保存と表示・紙の形（語の間は全角の空白1つ。patients.md 4.3）。登録は半角の空白で送る。空白をそろえない照らし（紙の生の文字など）にはこちらを使う。 */
const p1StoredName = '架空　春子'
const p1xStoredName = '架空　晴子'

type Prepared = { patientId: string; number: string; versionId: string }
type Appointment = { appointmentId: string; startTime: string; lastSequence: number }
type Fixed = { p1: Prepared; p1x: Prepared; p1Visit: Appointment; p1Nutrition: Appointment; p1xVisit: Appointment; today: string; doctorA: string; doctorB: string }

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
    return { patientId: String(r.json.patientId), number: String(r.json.patientNumber).padStart(7, '0'), versionId: String(r.json.demographicsVersionId) }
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
  const both = await api(page, 'POST', '/api/patients/search', { nameKanaPrefix: 'カクウ ハルコ' })
  expect(both.status).toBe(200)
  // 紙に「別の患者が現れない」を照らす氏名が、実際に保存されている形であること（違うと、場面10の照らしが必ず通る空振りになる）
  const storedNames = new Map((both.json.results as { patientId: string; name: string }[]).map((r) => [r.patientId, r.name]))
  expect([storedNames.get(p1.patientId), storedNames.get(p1x.patientId)]).toEqual([p1StoredName, p1xStoredName])
  return { p1, p1x, p1Visit, p1Nutrition, p1xVisit, today, doctorA: doctorA!.staffId, doctorB: doctorB!.staffId }
}

/** 別の端末（別のブラウザの文脈）で、利用者IDを固定してログインする。 */
async function newTerminal(browser: Browser, userId: DevUserId): Promise<{ page: Page; close: () => Promise<void> }> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const page = await context.newPage()
  await page.goto('/')
  await loginByScreen(page, userId, { exact: true })
  return { page, close: () => context.close() }
}

const labSource = { code: 'CASE01', name: '架空検査センター' }
/** YYYY-MM-DD の days 日前。 */
const daysBefore = (date: string, days: number): string => new Date(Date.parse(`${date}T00:00:00Z`) - days * 86_400_000).toISOString().slice(0, 10)

/**
 * 固定する条件の前回の検査結果（採取 D-27。P1 は HbA1c 7.4%、P1' は 8.3%）。API で入れる（準備。数えない）。
 * 管理者が検査会社を登録し、医事職員が架空の形式（lab-results-import.md 4節）のファイルを取り込んで、指示のない報告を、番号・生年月日・性別・カナの合う患者に手で結び付ける
 * （前回の受診の検査の指示は置けないので、自動では結び付かない）。欄が違うと理由を求められて断られるので、理由なしで通ることが「その患者の報告」であることの確かめになる。
 */
async function prepareLabResults(clerk: Page, browser: Browser, { p1, p1x, today, doctorA, doctorB }: Fixed): Promise<void> {
  const admin = await newTerminal(browser, 'dev-admin')
  const source = await api(admin.page, 'POST', '/api/admin/lab-result-sources', { ...labSource, format: 'zero-fictional-v1', active: true })
  expect(source.status, JSON.stringify(source.json)).toBe(201)
  await admin.close()

  const reports = [
    { accession: 'C01-P1', patient: p1, name: '架空　春子', birthDate: '1958-06-10', hba1c: '7.4', reviewer: doctorA },
    { accession: 'C01-P1X', patient: p1x, name: '架空　晴子', birthDate: '1955-02-20', hba1c: '8.3', reviewer: doctorB },
  ]
  const lines = [
    `H,ZLR,1,${labSource.code},C01-0001,${daysBefore(today, 26)}T09:00:00+09:00`,
    ...reports.map((r) =>
      ['R', r.accession, '', String(Number(r.patient.number)), r.name, 'カクウ　ハルコ', r.birthDate, 'F', daysBefore(today, 27), daysBefore(today, 26), 'HBA1C', 'HbA1c（NGSP）', 'N', r.hba1c, '%', '4.6', '6.2', '', 'H'].join(','),
    ),
    `T,${reports.length}`,
  ]
  const imported = await clerk.request.fetch('/api/lab-result-imports', {
    method: 'POST',
    headers: await apiHeaders(clerk),
    multipart: { requestId: crypto.randomUUID(), file: { name: 'case01.csv', mimeType: 'text/csv', buffer: Buffer.from(`${lines.join('\n')}\n`, 'utf8') } },
  })
  expect(imported.status(), await imported.text()).toBe(201)
  const unmatched = (await api(clerk, 'GET', '/api/lab-reports/unmatched')).json.items as { reportId: string; accessionNo: string }[]
  for (const r of reports) {
    const report = unmatched.find((u) => u.accessionNo === r.accession)
    expect(report, `取り込んだ報告 ${r.accession} が一覧にない`).toBeDefined()
    const linked = await api(clerk, 'POST', `/api/lab-reports/${report!.reportId}/links`, {
      requestId: crypto.randomUUID(), patientId: r.patient.patientId, expectedDemographicsVersionId: r.patient.versionId, expectedLinkNo: 1, labOrderId: null, reviewerStaffId: r.reviewer, reason: null,
    })
    expect(linked.status, JSON.stringify(linked.json)).toBeLessThan(300)
  }
}

type LabPoint = { resultId: string; valueText: string; collectedOn: string }

/** 患者の検査結果の今の値（医師として読む）。reason は、本日の受付がない患者を開く理由。 */
async function labPoints(doctor: Page, patient: Prepared, reason?: string): Promise<LabPoint[]> {
  const r = await api(doctor, 'GET', `/api/patients/${patient.patientId}/lab-results${reason === undefined ? '' : `?accessReason=${reason}`}`)
  expect(r.status, JSON.stringify(r.json)).toBe(200)
  return (r.json.series as { points: LabPoint[] }[]).flatMap((s) => s.points)
}

type Quotation = {
  sourceKind: string
  sourceId: string
  itemName: string
  value: string
  unit: string
  measuredAt: string | null
  collectedOn: string | null
  sourceName: string | null
  recordedBy: { displayName: string } | null
  sourceState: string
}
type RecordRow = { recordId: string; revision: number; objective: string; quotations: Quotation[] }

/**
 * 固定する条件の「端末の状態」：医師Bの端末で P1' の患者の画面を開いておく（準備。数えない）。
 * 医師B（dev-doctor-b。医師Aと別の職員）で、別のブラウザの文脈（別の端末に当たる）から開く。
 * P1' には本日の受付がないので、開く理由を求められたら「来院の準備」を選ぶ。
 */
async function openOtherTerminal(browser: Browser, p1x: Prepared): Promise<{ page: Page; close: () => Promise<void> }> {
  const { page, close } = await newTerminal(browser, 'dev-doctor-b')
  await page.keyboard.press('F2')
  await page.getByLabel('カナ（先頭から）').fill('カクウ ハルコ')
  await page.keyboard.press('Enter')
  // 行を選び、選んだ行の帯の［患者を開く］で開く（#820）
  await page.getByRole('row').filter({ hasText: '1955/02/20' }).click()
  await page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '患者を開く' }).click()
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
  return { page, close }
}

/** S1・PI-14：同じ読みの P1' の患者の画面と過去の記録に、P1 の予診が出ない。過去の記録にあるのは、準備で置いた P1' 自身の検査結果の1件だけ。見た後は患者の画面に戻しておく（場面7の後に、開いたままであることを確かめるため）。 */
async function expectNoP1PreinterviewOnP1x(page: Page, p1x: Prepared): Promise<void> {
  const main = page.getByRole('main')
  const noP1Values = async () => {
    await expect(main).not.toContainText('58.4')
    await expect(main).not.toContainText(p1Interview)
  }
  const nav = page.getByRole('navigation', { name: '業務の行き先' })
  await noP1Values()
  await nav.getByRole('button', { name: '過去の記録' }).click()
  await expect(page.getByRole('heading', { level: 1, name: /過去の記録：/ })).toContainText(p1x.number)
  // 時系列の全部の件（記録・予診・処方・指示・検査結果）が、P1' 自身の検査結果の1件だけであることを、読み終わった後の一覧で確かめる。
  const entries = main.getByRole('list', { name: /診療の日時の新しい順/ }).locator('article')
  await expect(entries).toHaveCount(1)
  await expect(entries).toHaveAttribute('data-lab-report-id', /.+/)
  await expect(entries).toHaveAttribute('data-patient-id', p1x.patientId)
  await expect(main.locator('[data-preinterview-id]')).toHaveCount(0)
  await noP1Values()
  await nav.getByRole('button', { name: '基本情報' }).click()
  await expect(page.getByRole('heading', { name: new RegExp(`患者ID ${p1x.number}`) }).first()).toBeVisible()
}

test('CASE-01（場面1〜11）：取り違えず、予約からの受付、資格確認、予診、検査結果の確認と対応、引用、指示（処方の写し・検査・栄養指導の依頼・次回の目安）、確定、栄養指導の記録、会計連携と会計済み、処方箋、次の予約まで完結する（R1〜R12、S1。R13・S2 は流した後に DB で確かめる）。操作の数を出す', async ({ page, browser }) => {
  // 流している途中で日付をまたぐと、予約の日と受付の日がずれ、23:40 より後は本日の予約を置けない。
  // 23:38 から後に流し始めたときは、ログインの前に日付が変わるまで待ち（最長22分30秒。CI の e2e ジョブの持ち時間に収まる数え方は caseClock.ts の LAST_START_SECONDS）、持ち時間をその分延ばす。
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
  const fixed = await prepare(page)
  const { p1, p1x, p1Visit, p1Nutrition, p1xVisit } = fixed
  await prepareLabResults(page, browser, fixed)
  const meter = caseMeter(page)

  // ---- 場面1：医事職員A。来院した P1 を予約一覧で見つけ、予約から受付する ----
  await meter.scene('1 受付', '医事職員A')
  await meter.click(nav.getByRole('button', { name: '予約一覧' }))
  const p1Appointment = page.getByRole('row', { name: new RegExp(`^${p1Visit.startTime}.*${p1.number}`) })
  await meter.ready(p1Appointment)
  // 当日の予約一覧に、同じ読みの P1'（医師B）の行が P1 と並ぶ（固定する条件）。
  await expect(page.getByRole('row', { name: new RegExp(`^${p1xVisit.startTime}.*${p1x.number}`) })).toContainText('架空 医師B')
  await expect(p1Appointment).toContainText('架空 医師')
  // 一覧を開いたときは、どの行も選ばれていない（#1409）。P1 の行を選ぶ。Enter の既定は［患者を開いて受け付ける］。
  await expect(page.getByRole('main').locator('tbody tr[aria-selected="true"]')).toHaveCount(0)
  await meter.click(p1Appointment)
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
  // この患者の本日の予約と受付を読み終えるまで、段は Enter を受け付けない（［受け付ける］も押せない）。押せるようになってから Enter を押す（#714。reception.e2e.ts と同じ）
  await expect(panel.getByRole('button', { name: '受け付ける', exact: true })).toBeEnabled()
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
  await expect(receptionRow).toContainText('受付済み')
  await logout(page)

  // ---- 場面3：看護師A。受付一覧から P1 の予診を開き、測定値と聞き取りを記録する（CASE-01-R3。PI-14。#531） ----
  // 看護師がログインした直後の画面は受付一覧なので、行き先の［受付一覧］は押さない（K-07 の始まりと同じ）。
  await loginByScreen(page, 'dev-nurse', { exact: true })
  const nurseRow = page.getByRole('row').filter({ hasText: p1.number })
  await expect(nurseRow).toContainText('受付済み')
  await meter.scene('3 予診を記録する', '看護師A')
  await meter.click(nurseRow)
  await meter.key('Enter') // 看護師の既定の操作は［予診を開く］
  const preinterviewForm = page.getByRole('form', { name: '予診を記録する' })
  await meter.ready(preinterviewForm)
  await expect(page.getByRole('heading', { name: new RegExp(`予診\\s対象：患者ID ${p1.number}`) })).toContainText('架空　春子')
  await expect(page.getByRole('banner')).toContainText(p1.number)
  await expect(page.getByText('この受付の予診はまだありません。')).toBeVisible()
  // 予診の画面を開いた直後のフォーカスは最初の欄にある（#1362）ので、押さずに打ち始める。離れた欄（体重・聞き取り）と［予診を記録する］へは、Tab を重ねるより押すほうが少ない。
  const systolic = preinterviewForm.getByLabel('血圧（上）')
  await expect(systolic).toBeFocused()
  await meter.type(systolic, '138')
  await meter.key('Tab')
  await meter.type(preinterviewForm.getByLabel('血圧（下）'), '82')
  await meter.key('Tab')
  await meter.type(preinterviewForm.getByLabel('脈拍'), '72')
  const weight = preinterviewForm.getByLabel('体重')
  await meter.click(weight)
  await meter.type(weight, '58.4')
  const interview = preinterviewForm.getByLabel('聞き取り')
  await meter.click(interview)
  await meter.type(interview, p1Interview)
  const measuredField = `${await preinterviewForm.getByLabel('測った日', { exact: true }).inputValue()} ${await preinterviewForm.getByLabel('時刻', { exact: true }).inputValue()}`
  await meter.click(page.getByRole('button', { name: '予診を記録する' }))
  await meter.ready(page.getByText('予診を記録しました。受付の状態：予診済み'))
  // R3：P1 の受付に、値と単位・測った日時（欄に出ていた日本時間のまま）・記録した看護師の予診が1件だけ残る。画面にも同じものが出る。
  const p1Preinterviews = await readPreinterviews(page, p1Encounter, p1.patientId)
  expect(p1Preinterviews).toHaveLength(1)
  const p1Preinterview = p1Preinterviews[0]
  expect(p1Preinterview).toMatchObject({ profession: 'nurse', recordedBy: { displayName: '架空 看護師' }, interview: p1Interview })
  expect(p1Preinterview.measurements.map((m) => [m.itemName, m.value, m.unit])).toEqual([
    ['血圧（上）', '138', 'mm[Hg]'],
    ['血圧（下）', '82', 'mm[Hg]'],
    ['脈拍', '72', '/min'],
    ['体重', '58.4', 'kg'],
  ])
  expect(`${tokyoDate(p1Preinterview.measuredAt)} ${tokyoTime(p1Preinterview.measuredAt)}`).toBe(measuredField)
  await expectP1Preinterview(page.getByRole('region', { name: '予診', exact: true }).getByRole('article'), p1Preinterview)
  // 受付一覧に戻ると、P1 の行が「予診済み」になる（次の患者へ進む移り変わりなので、数えない）。P1' の行は無い。
  await nav.getByRole('button', { name: '受付一覧' }).click()
  await expect(nurseRow).toContainText('予診済み')
  await expect(nurseRow).not.toContainText('受付済み')
  await expect(page.getByRole('row').filter({ hasText: p1x.number })).toHaveCount(0)
  await logout(page)

  // 前回の受診の代わりの受付（準備。数えない）。場面1の後に作る（同じ日の2つ目の受付になるので、先に作ると場面1の操作が変わる）。
  const previousClerk = await newTerminal(browser, 'dev-clerk')
  const previousEncounter = await preparePreviousVisit(previousClerk.page, p1.patientId, fixed.doctorA)
  await previousClerk.close()

  // 医師Bの端末で P1' の画面を開いておく（準備。数えない）。場面7の確定まで開いたままにする。
  const otherTerminal = await openOtherTerminal(browser, p1x)
  await expectNoP1PreinterviewOnP1x(otherTerminal.page, p1x)
  // 医師Bが見ている P1' の前回の検査結果（HbA1c 8.3%）。この値の ID を、後で医師Aの P1 の記録に送って断られることを見る（S1）。
  const theirLab = await labPoints(otherTerminal.page, p1x, 'visit_preparation')
  expect(theirLab.map((x) => x.valueText)).toEqual(['8.3'])

  // ---- 場面4・5・7：医師A。患者の検索から P1 を開いて経過を見て、受付一覧から P1 の診察画面を開き、診察を始め、記録を書いて確定する ----
  // 症例では、検索の結果に P1 と P1' が並び、開いた P1 の前回の記録・検査結果を見て、検査結果を「確認済み」にする。
  // 検査結果の「確認済み」（場面4）と対応の記録「受診時に説明」（場面5）は、診察を始めて記録を書き始めた後にまとめて行う。
  // 今の版では診察画面は受付一覧から開くので、検索で P1 を開いた後に受付一覧へ移る。
  await loginByScreen(page, 'dev-doctor', { exact: true })
  const previousVersion = await finishPreviousVisit(page, p1.patientId, previousEncounter)
  // R4 の前の状態：P1 に未確認の検査結果がある（後で 0 件になることを確かめる）
  expect((await api(page, 'GET', `/api/patients/${p1.patientId}/lab-results`)).json.pendingCount, 'R4：確認の前').toBe(1)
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
  // 行を選び、選んだ行の帯の［患者を開く］で開く（#820。2件目以降をマウスで開くときは、行ごとの［開く］より1手増える）
  await meter.click(page.getByRole('row').filter({ hasText: '1958/06/10' }))
  await meter.click(page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '患者を開く' }))
  await meter.ready(page.getByRole('heading', { name: new RegExp(`患者ID ${p1.number}`) }).first())
  await expect(page.getByRole('banner')).toContainText(p1.number)
  await meter.click(nav.getByRole('button', { name: '受付一覧' }))
  const p1Row = page.getByRole('row').filter({ hasText: p1.number }).filter({ hasText: '糖尿病内科' })
  await meter.ready(p1Row)
  await meter.click(p1Row)
  await meter.key('Enter')
  await meter.ready(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${p1.number}`) }))
  // R3：医師Aの診察画面の予診の面（読むだけ）に、看護師Aの記録がそのまま出る。
  const examPreinterview = page.getByRole('region', { name: '予診', exact: true })
  await expectP1Preinterview(examPreinterview.getByRole('article'), p1Preinterview, p1QuotableValues)
  await expect(preinterviewForm).toHaveCount(0)

  const draftBodies: Record<string, unknown>[] = []
  page.on('request', (r) => {
    if (r.method() === 'PUT' && /\/api\/records\/[^/]+\/draft$/.test(r.url())) draftBodies.push(r.postDataJSON() as Record<string, unknown>)
  })
  await meter.scene('5 診察し、記録を書く', '医師A')
  await meter.click(page.getByRole('button', { name: '診察を始める' }))
  await meter.ready(page.getByText('診察中', { exact: true }).first())
  // 診察を始めると、フォーカスは S の欄に移る。欄の間は Tab で移る。
  await meter.type(page.getByLabel('S（患者の訴え）'), '低血糖の症状なし。間食が増えた')
  await meter.key('Tab') // 欄を離れると下書きが自動で保存され、記録ができて、引用の候補が読まれる（record-quotations.md 14.3）

  // O：予診の値と検査結果を、値ごとに［O欄に引用］で引用する。文に写さない（二重入力 0）。
  const todayPanel = page.getByRole('tabpanel', { name: /本日と前回/ })
  // 前回の受診の代わりの受付は P1 の受付より後なので、「後の受付がある」の注意が予診の上に入り、予診の行が下へ動く。動いてから1秒のマウスの押しは、
  // 動く前の場所を押した分として受けない（#1364。record-history.md 6.11 の PV-29）。手順は診察画面を開いてから1秒たたずにここへ来るので、注意が出てから間を置く（操作にも待ちにも数えない）
  await expect(todayPanel.getByText('本日、この受付より後の受付があります')).toBeVisible()
  await page.waitForTimeout(1_200)
  await meter.scene('5の引用 予診の血圧・脈拍・体重を O欄に引用する', '医師A')
  for (const value of p1QuotableValues) {
    const button = (label: string) => todayPanel.getByRole('button', { name: `${label}　${value}`, exact: true })
    await expect(button('O欄に引用')).toBeVisible()
    await meter.click(button('O欄に引用'))
    await meter.ready(button('引用済み'))
  }

  await meter.scene('4の確認と5の対応 前回の検査結果を確認済みにし、受診時に説明を記録する', '医師A')
  await meter.click(page.getByRole('tab', { name: /^検査結果/ }))
  const confirmLab = page.getByRole('article', { name: /^検査結果 採取/ }).getByRole('button', { name: '確認済みにする' })
  await meter.ready(confirmLab)
  await meter.click(confirmLab)
  const confirmWindow = page.getByRole('dialog', { name: '検査結果を確認済みにする' })
  await meter.ready(confirmWindow)
  await expect(confirmWindow).toContainText(p1.number)
  await meter.click(confirmWindow.getByRole('button', { name: '確認済みにする', exact: true }))
  const followUp = page.getByRole('dialog', { name: '検査結果を確認済みにしました' })
  await meter.ready(followUp)
  // 一覧から選ぶ操作は、マウスで開く・選ぶの2回と数える（case-comparison.md の3.1）。ブラウザの選択の欄は開いた一覧を操作できないので、欄を押す1回を数え、選ぶ1回は selectOption で行って足す
  const kind = followUp.getByRole('combobox', { name: /対応の種類/ })
  await meter.click(kind)
  await meter.select(kind, '受診時に説明')
  await meter.click(followUp.getByRole('checkbox', { name: /いま説明した/ }))
  await meter.click(followUp.getByRole('button', { name: '説明したと記録する', exact: true }))
  await expect(followUp).toHaveCount(0)
  await meter.ready(page.getByText(/説明したと記録しました（\d\d:\d\d）。/).first())

  await meter.scene('5の続き 前回の検査結果を引用し、O・A・P を書く', '医師A')
  const collected = daysBefore(fixed.today, 27).replaceAll('-', '/')
  const report = page.getByRole('article', { name: `検査結果 採取 ${collected}` })
  const quoteLab = report.getByRole('button', { name: 'O欄に引用　HbA1c（NGSP） 7.4 %', exact: true })
  await meter.ready(quoteLab)
  await meter.click(quoteLab)
  await meter.ready(report.getByRole('button', { name: '引用済み　HbA1c（NGSP） 7.4 %', exact: true }))

  // S1（引用する向き。数えない）：検査結果の値は P1 自身のものだけで、同じ読みの P1' の HbA1c 8.3% は画面にも候補にも出ない。
  const objectiveBox = page.getByRole('group', { name: 'O欄に引用した値' })
  await expect(objectiveBox.getByRole('listitem')).toHaveCount(4)
  await expect(page.getByRole('main')).not.toContainText('8.3 %')
  const p1Draft = async (): Promise<RecordRow> => {
    const r = await api(page, 'GET', `/api/encounters/${p1Encounter}/records`)
    expect(r.status).toBe(200)
    expect(r.json.myDrafts as unknown[]).toHaveLength(1)
    return (r.json.myDrafts as RecordRow[])[0]
  }
  const ownLab = await labPoints(page, p1)
  expect(ownLab.map((x) => [x.valueText, x.collectedOn])).toEqual([['7.4', daysBefore(fixed.today, 27)]])
  const draft = await p1Draft()
  const candidates = await api(page, 'GET', `/api/records/${draft.recordId}/quotation-candidates?patientId=${p1.patientId}&encounterId=${p1Encounter}`)
  expect(candidates.status).toBe(200)
  expect(candidates.json.patientId).toBe(p1.patientId)
  expect((candidates.json.labValues as { sourceId: string; valueText: string }[]).map((v) => [v.sourceId, v.valueText])).toEqual([[ownLab[0].resultId, '7.4']])
  for (const foreign of [p1x.patientId, theirLab[0].resultId]) expect(JSON.stringify(candidates.json)).not.toContain(foreign)
  // 古い画面・細工した要求のまね：画面が最後に送った本文に、P1' の HbA1c の ID を足して送る。サーバーが断り、下書き（4欄・番号・引用）は変わらない。
  expect(draftBodies.length, '下書きの保存の要求が見つからない').toBeGreaterThan(0)
  const refused = await api(page, 'PUT', `/api/records/${draft.recordId}/draft`, {
    ...draftBodies[draftBodies.length - 1],
    expectedRevision: draft.revision,
    quotations: [...draft.quotations.map((q) => ({ sourceKind: q.sourceKind, sourceId: q.sourceId })), { sourceKind: 'lab_result', sourceId: theirLab[0].resultId }],
  })
  expect([refused.status, refused.json.type]).toEqual([409, 'urn:zero:problem:quotation-source-not-of-patient'])
  expect(await p1Draft()).toEqual(draft)

  await meter.click(page.getByLabel('O（診察・検査で分かったこと）'))
  await meter.type(page.getByLabel('O（診察・検査で分かったこと）'), '足背動脈 触知良好。下腿浮腫なし')
  await meter.click(page.getByLabel('A（評価）')) // O の欄の中の Tab は、引用の行の［外す］を順に通る
  await meter.type(page.getByLabel('A（評価）'), '架空の評価')
  await meter.key('Tab')
  await meter.type(page.getByLabel('P（計画）'), '処方は継続。次回 採血。栄養指導を依頼。4週後に再診')
  // 下書きの保存は押さない。［内容を確かめて確定する］が、保存していない変更を先に保存してから確かめの窓を開く（ExamScreen の openConfirm）。

  // ---- 場面6：指示を出す（医師A）。処方は前回（の代わりの受付）から写し、次回の検査の指示、栄養指導の依頼、次回の目安を出す ----
  await meter.scene('6の処方 前回の処方を写して確定する', '医師A')
  await meter.click(page.getByRole('tab', { name: /^処方/ }))
  const copyPrevious = page.getByRole('button', { name: '前回の処方を写す' })
  await meter.ready(copyPrevious)
  await meter.click(copyPrevious)
  const copyButton = page.getByRole('button', { name: 'この処方を写す' })
  await meter.ready(copyButton.first())
  await expect(copyButton).toHaveCount(1) // 写す元の候補は P1 の確定した処方だけ
  await meter.click(copyButton)
  const rxConfirm = page.getByRole('tabpanel').getByRole('button', { name: '内容を確かめて確定する' })
  await meter.ready(rxConfirm)
  await meter.click(rxConfirm)
  const rxDialog = page.getByRole('dialog', { name: '処方を確定する' })
  await meter.ready(rxDialog)
  await expect(rxDialog).toContainText(p1.number)
  await meter.click(rxDialog.getByRole('button', { name: '確定する', exact: true }))
  await meter.ready(page.getByText(/処方を確定しました/).first())

  await meter.scene('6の検査 次回の受診時の採血を指示する', '医師A')
  await meter.click(page.getByRole('tab', { name: /^検査(（|$)/ }))
  const newLabOrder = page.getByRole('button', { name: '新しい検査の指示を書く' })
  await meter.ready(newLabOrder)
  await meter.click(newLabOrder)
  const testBox = page.getByRole('combobox', { name: '検査を足す' })
  await meter.ready(testBox)
  for (const code of ['ZL0001', 'ZL0002']) {
    await meter.click(testBox)
    await meter.type(testBox, code)
    const option = page.getByRole('option', { name: new RegExp(code) }).first()
    await meter.ready(option)
    await meter.click(option)
  }
  await meter.click(page.getByRole('radio', { name: '次回の受診時' }).last())
  await meter.click(page.getByRole('radio', { name: '外注' }).last())
  await meter.click(page.getByRole('tabpanel').getByRole('button', { name: '内容を確かめて確定する' }).last())
  const labDialog = page.getByRole('dialog', { name: '検査の指示を確定する' })
  await meter.ready(labDialog)
  await expect(labDialog).toContainText(p1.number)
  await expect(labDialog).toContainText('HbA1c')
  await expect(labDialog).toContainText('空腹時血糖')
  await meter.click(labDialog.getByRole('button', { name: '確定する' }))
  await meter.ready(page.getByText(/検査の指示を確定しました/).first())

  await meter.scene('6の依頼 栄養指導の依頼を書いて確定する', '医師A')
  await meter.click(page.getByRole('tab', { name: /^依頼（/ }))
  const purpose = page.getByLabel(/依頼の目的/)
  await meter.ready(purpose)
  await meter.click(purpose)
  await meter.type(purpose, '架空の目的：間食の量と時間')
  const cautions = page.getByLabel(/注意点/)
  await meter.click(cautions)
  await meter.type(cautions, '架空の注意：低血糖の症状の確認')
  await meter.click(page.getByRole('tabpanel').getByRole('button', { name: '内容を確かめて確定する' }))
  const nqDialog = page.getByRole('dialog', { name: '栄養指導の依頼を確定する' })
  await meter.ready(nqDialog)
  await expect(nqDialog).toContainText(p1.number)
  await meter.click(nqDialog.getByRole('button', { name: '確定する', exact: true }))
  await meter.ready(page.getByText(/依頼を確定しました/).first())

  await meter.scene('6の目安 次回の目安（4週後）を指示する', '医師A')
  await meter.click(page.getByRole('tab', { name: '次回の目安（未記録）' }))
  const guidePane = page.getByRole('region', { name: /^次回の目安（本日 / })
  await meter.click(guidePane.getByRole('radio', { name: '何週間後' }))
  const weeks = guidePane.getByLabel('週の数*')
  await meter.click(weeks)
  await meter.type(weeks, '4')
  await meter.click(guidePane.getByRole('button', { name: '目安を保存する' }))
  await meter.ready(guidePane.getByText(/次回の目安を保存しました/))

  await meter.scene('7 確かめて確定する', '医師A')
  await meter.click(page.getByRole('button', { name: '内容を確かめて確定する' }))
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await meter.ready(dialog)
  await expect(dialog).toContainText(`患者ID ${p1.number}`)
  // 確定される引用が、出所の札とともに全部出る。
  const confirmed = dialog.getByRole('group', { name: 'O欄に引用した値' }).getByRole('listitem')
  await expect(confirmed).toHaveCount(4)
  for (const [i, value] of p1QuotableValues.entries()) {
    await expect(confirmed.nth(i)).toContainText(value)
    await expect(confirmed.nth(i)).toContainText('この受付の予診')
  }
  await expect(confirmed.nth(3)).toContainText('HbA1c（NGSP） 7.4 %')
  await expect(confirmed.nth(3)).toContainText(`検査結果 採取 ${collected}`)
  await meter.click(dialog.getByRole('button', { name: '確定する' }))
  await meter.ready(page.getByText(/記録：確定（確定：/))
  // R5：記録が確定し、確定した医師・日時が残る。
  await expect(page.getByText('診察終了', { exact: true }).first()).toBeVisible()
  // R5（API）：P1 の受付に確定した記録が1つ。記録を読めるのは医師なので、医師でログインしている間に確かめる（数えない）。
  const p1Records = await api(page, 'GET', `/api/encounters/${p1Encounter}/records`)
  expect(p1Records.status).toBe(200)
  expect(p1Records.json.finalizedVersions as unknown[]).toHaveLength(1)
  // R5・S1（引用する向き）：確定した版の引用の出所は、どれも P1 自身の D0 の予診と D-27 の検査結果で、測った日時・記録した看護師・採取日・検査会社を持つ。O の文に値は写っていない。
  const version = (p1Records.json.finalizedVersions as RecordRow[])[0]
  expect(version.objective).toBe('足背動脈 触知良好。下腿浮腫なし')
  const own = (await api(page, 'GET', `/api/encounters/${p1Encounter}/preinterviews?patientId=${p1.patientId}`)).json.preinterviews as {
    measuredAt: string
    recordedBy: { displayName: string }
    measurements: { measurementId: string; standardKind: string }[]
  }[]
  expect(own).toHaveLength(1)
  expect(own[0].recordedBy.displayName).toBe('架空 看護師')
  const measured = (kind: string, itemName: string, value: string, unit: string) => ({
    sourceKind: 'preinterview_measurement', sourceId: own[0].measurements.find((m) => m.standardKind === kind)?.measurementId, itemName, value, unit,
    measuredAt: Date.parse(own[0].measuredAt), collectedOn: null, sourceName: null, recordedBy: '架空 看護師', sourceState: 'current',
  })
  expect(
    version.quotations.map((q) => ({
      sourceKind: q.sourceKind, sourceId: q.sourceId, itemName: q.itemName, value: q.value, unit: q.unit,
      measuredAt: q.measuredAt === null ? null : Date.parse(q.measuredAt), collectedOn: q.collectedOn, sourceName: q.sourceName, recordedBy: q.recordedBy?.displayName ?? null, sourceState: q.sourceState,
    })),
  ).toEqual([
    measured('systolic_bp', '血圧（上）', '138', 'mm[Hg]'),
    measured('diastolic_bp', '血圧（下）', '82', 'mm[Hg]'),
    measured('pulse_rate', '脈拍', '72', '/min'),
    measured('body_weight', '体重', '58.4', 'kg'),
    {
      sourceKind: 'lab_result', sourceId: ownLab[0].resultId, itemName: 'HbA1c（NGSP）', value: '7.4', unit: '%',
      measuredAt: null, collectedOn: daysBefore(fixed.today, 27), sourceName: labSource.name, recordedBy: null, sourceState: 'current',
    },
  ])
  // R5（画面）：確定した記録の表示に、値と出所（予診の日付・測った時刻・看護師A、検査結果の採取日・検査会社）が出る。
  const shown = page.locator('article.finalized-record').filter({ hasText: '記録1' }).getByRole('group', { name: 'O欄に引用した値' }).getByRole('listitem')
  await expect(shown).toHaveCount(4)
  for (const [i, value] of p1QuotableValues.entries()) {
    await expect(shown.nth(i)).toContainText(value)
    await expect(shown.nth(i)).toContainText(`この記録の受付の予診 ${tokyoDate(own[0].measuredAt)}`)
    await expect(shown.nth(i)).toContainText(`${tokyoTime(own[0].measuredAt)} 測定`)
    await expect(shown.nth(i)).toContainText('架空 看護師')
  }
  await expect(shown.nth(3)).toContainText('HbA1c（NGSP） 7.4 %')
  await expect(shown.nth(3)).toContainText(`検査結果 採取 ${collected}`)
  await expect(shown.nth(3)).toContainText(labSource.name)
  // 固定する条件：医師Bの端末は、場面7の確定まで P1' を開いたまま（別の患者の画面が開いていても、医師Aの操作は P1 にだけ結び付く。S1）。
  await expect(otherTerminal.page.getByRole('banner')).toContainText(p1x.number)
  await expect(otherTerminal.page.getByRole('heading', { name: new RegExp(`患者ID ${p1x.number}`) }).first()).toBeVisible()
  await otherTerminal.close()
  // R3：確定の後、医師Aが見る P1 の時系列（過去の記録）にも、同じ予診が1件だけ出る（数えない。症例の場面4で見る過去の記録は、確定の後でも同じ画面）。
  await nav.getByRole('button', { name: '過去の記録' }).click()
  await expect(page.getByRole('heading', { level: 1, name: /過去の記録：/ })).toContainText(p1.number)
  await expectP1Preinterview(page.getByRole('list', { name: /診療の日時の新しい順/ }).locator('article[data-preinterview-id]'), p1Preinterview)
  await logout(page)

  // ---- 場面8：管理栄養士A。一覧から依頼を引き受け、記録を書いて確定する（REQ-107・306） ----
  await loginByScreen(page, 'dev-dietitian', { exact: true })
  await expect(page.getByRole('heading', { name: /^栄養指導の一覧/, level: 1 })).toBeVisible()
  await meter.scene('8 栄養指導', '管理栄養士A')
  const nqRow = page.getByRole('main').getByRole('row').filter({ hasText: p1.number }).filter({ hasText: '引き受け待ち' })
  await meter.ready(nqRow)
  await meter.click(nqRow)
  await meter.click(page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '患者を開いて依頼を見る' }))
  await meter.ready(page.getByRole('heading', { name: new RegExp(`^栄養指導の依頼\\s*対象：患者ID ${p1.number}`) }))
  await expect(page.getByRole('main')).toContainText('架空の目的：間食の量と時間')
  await meter.click(page.getByRole('button', { name: '依頼を引き受ける' }))
  await meter.ready(page.getByText(/依頼を引き受けました（\d\d:\d\d）。/).first())
  await meter.click(page.getByRole('button', { name: '栄養指導の記録を書く' }))
  const startWriting = page.getByRole('main').getByRole('button', { name: '栄養指導の記録を書き始める' })
  await meter.ready(startWriting)
  // 前回の代わりの受付があるので、本日の受付が2つになり、指導した受付を選ぶ欄が出る。症例の条件（本日の受付は1つ）なら出ない操作なので、数えない。
  await page.getByRole('radio', { name: /糖尿病内科/ }).check()
  await meter.click(startWriting)
  const nutritionField = (letter: string) => page.getByRole('main').getByRole('textbox', { name: new RegExp(`^${letter}（`) })
  await meter.ready(nutritionField('S'))
  await expect(nutritionField('S')).toBeFocused()
  // S4：記録は自動で作られない（書き始めた直後の欄は空で、人が書いて確定する）
  for (const letter of ['S', 'O', 'A', 'P']) await expect(nutritionField(letter)).toHaveValue('')
  await meter.type(nutritionField('S'), '間食が増えた')
  await meter.key('Tab')
  await meter.type(nutritionField('O'), '架空の聞き取り')
  await meter.key('Tab')
  await meter.type(nutritionField('A'), '架空の評価')
  await meter.key('Tab')
  await meter.type(nutritionField('P'), '架空の計画：間食の時刻を決める')
  const minutes = page.getByRole('main').getByLabel(/^時間/)
  await meter.click(minutes)
  await meter.type(minutes, '30')
  await meter.click(page.getByRole('main').getByRole('radio', { name: '個別' }))
  await meter.click(page.getByRole('main').getByRole('button', { name: '内容を確かめて確定する' }))
  const nrDialog = page.getByRole('dialog')
  await meter.ready(nrDialog)
  await expect(nrDialog).toContainText(p1.number)
  await meter.click(nrDialog.getByRole('button', { name: '確定する', exact: true }))
  await meter.ready(page.getByText(/栄養指導の記録を確定しました/).first())
  await logout(page)

  // ---- 場面9：医事職員A。会計連携に送り、受理を確かめる ----
  await loginByScreen(page, 'dev-clerk')
  await meter.scene('9 会計連携に送る', '医事職員A')
  await meter.click(nav.getByRole('button', { name: '受付一覧' }))
  const billingRow = page.getByRole('row').filter({ hasText: p1.number }).filter({ hasText: '糖尿病内科' })
  await meter.ready(billingRow)
  await expect(billingRow).toContainText('未送信')
  await meter.click(billingRow)
  await meter.key('Enter')
  await meter.ready(page.getByRole('heading', { name: new RegExp(`会計連携\\s対象：患者ID ${p1.number}`) }))
  const state = page.getByRole('region', { name: /2\. 来院/ })
  await meter.click(state.getByRole('button', { name: '送信の内容を確かめる…' }))
  const sendDialog = page.getByRole('dialog', { name: '会計連携に送信する' })
  await meter.ready(sendDialog)
  await expect(sendDialog).toContainText('レセコンの患者番号 ZQC01P1')
  await expect(sendDialog).toContainText('確定した記録：あり')
  await meter.click(sendDialog.getByRole('button', { name: '送信する' }))
  await meter.ready(state.getByText(/レセコンが受け付けました/))
  // 中途データ（病名・処方・検査の指示・栄養指導）を確かめて送る。R9：送る内容が確定した記録・指示と食い違わない
  const medicalData = page.getByRole('region', { name: /^3\. 中途データ/ })
  await meter.click(medicalData.getByRole('button', { name: '中途データを確かめて送る' }))
  const medicalDialog = page.getByRole('dialog', { name: '中途データを送る' })
  await meter.ready(medicalDialog)
  await expect(medicalDialog).toContainText(p1.number)
  await expect(medicalDialog).not.toContainText(p1x.number)
  // R9：確定した処方（前回から写した1剤）と、確定した栄養指導の記録が入る。次回の受診時の検査の指示は、この受付の中途データには入らない。病名はこの受付で足していない
  await expect(medicalDialog).toContainText('処方 1行・病名 0件・検査 0件・栄養指導 1件')
  await expect(medicalDialog).toContainText(/架空経口血糖降下薬X.*3錠.*28日分/)
  await expect(medicalDialog).toContainText('30分 個別依頼あり')
  await meter.click(medicalDialog.getByRole('button', { name: '中途データを送る' }))
  await meter.ready(medicalData.getByText(/中途データを送りました（\d\d:\d\d）。レセコンが受理しました。/))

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

  // ---- 場面10：医事職員A。処方箋を刷って渡し、交付を記録する（#996 の実装前の受入テスト。REQ-511、prescription-slips.md 12.2・17.14 の K-10） ----
  // K-10 の始まりは「受付一覧を開いた状態」なので、受付一覧へ移る操作は場面の外で行う。印刷の画面の［印刷］は、ブラウザの外の操作なので数えない。
  await nav.getByRole('button', { name: '受付一覧' }).click()
  const slipRow = page.getByRole('row').filter({ hasText: p1.number }).filter({ hasText: '糖尿病内科' })
  await expect(slipRow).toHaveCount(1)
  await page.evaluate(() => {
    window.print = () => {
      document.documentElement.dataset.printed = document.querySelector('#slip-print')?.textContent ?? ''
    }
  })
  await meter.scene('10 処方箋を刷って渡す', '医事職員A')
  await meter.click(slipRow)
  const openSlips = page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '処方箋を印刷する' })
  await expect(openSlips).toBeVisible()
  await meter.click(openSlips)
  await meter.ready(page.getByRole('button', { name: '内容を確かめて印刷する' }))
  await meter.click(page.getByRole('button', { name: '内容を確かめて印刷する' }))
  const printDialog = page.getByRole('dialog', { name: '処方箋を印刷する' })
  await meter.ready(printDialog.getByRole('button', { name: '印刷する' }))
  await expect(printDialog).toContainText(p1.number)
  await expect(printDialog).toContainText(p1StoredName)
  await expect(printDialog).not.toContainText(p1x.number)
  await expect(printDialog.getByRole('button', { name: '印刷する' })).toBeEnabled()
  await meter.click(printDialog.getByRole('button', { name: '印刷する' }))
  await expect(page.locator('html')).toHaveAttribute('data-printed', new RegExp(p1StoredName))
  expect(await page.locator('html').getAttribute('data-printed')).not.toContain(p1xStoredName)
  await page.evaluate(() => window.dispatchEvent(new Event('afterprint')))
  const printedDialog = page.getByRole('dialog', { name: '処方箋を印刷しました' })
  await meter.ready(printedDialog)
  await meter.click(printedDialog.getByRole('button', { name: '渡したと記録する' }))
  await meter.ready(page.getByText(/交付：\s*記録あり/).first())
  // REQ-511：P1 の処方箋は1枚だけで、今の紙として渡した記録がある。
  const p1Slips = await api(page, 'GET', `/api/encounters/${p1Encounter}/prescription-slips`)
  expect(p1Slips.status).toBe(200)
  const p1Papers = (p1Slips.json.prescriptions as { slips: { issueNumber: number; status: string; handover: { handedBy: { displayName: string } } | null }[] }[]).flatMap((x) => x.slips)
  expect(p1Papers).toHaveLength(1)
  expect(p1Papers[0]).toMatchObject({ issueNumber: 1, status: 'current', handover: { handedBy: { displayName: '架空 事務' } } })

  // ---- 場面11：医事職員A。受付一覧から次回の目安をもとに次の予約を取る（R11。#539） ----
  await nav.getByRole('button', { name: '受付一覧' }).click()
  const nextRow = page.getByRole('row').filter({ hasText: p1.number }).filter({ hasText: '糖尿病内科' })
  await expect(nextRow).toContainText('次回の目安：')
  await expect(nextRow).toContainText('予約なし')
  await meter.scene('11 次の予約を取る', '医事職員A')
  await meter.click(nextRow)
  const rowBand = page.getByRole('region', { name: '選んだ行の操作' })
  await expect(rowBand).toContainText('次回の目安：4週後')
  await expect(rowBand).toContainText('次の予約：なし')
  await meter.click(rowBand.getByRole('button', { name: '次の予約を取る' }))
  const booking = page.getByRole('region', { name: new RegExp(`^予約を作る\\s対象：患者ID ${p1.number}`) })
  const useGuideDate = booking.getByRole('button', { name: /を入れる$/ })
  await meter.ready(useGuideDate)
  await expect(booking.getByRole('group', { name: '次回の目安から' })).toContainText('次回の検査')
  await meter.click(booking.getByRole('radio', { name: '診察', exact: true }))
  await meter.click(useGuideDate)
  await meter.type(booking.getByLabel('開始*'), '10:00')
  await meter.key('Tab')
  await meter.type(booking.getByLabel(/^長さ/), '15')
  const memo = booking.getByLabel(/^メモ/)
  await meter.click(memo)
  // 二重入力（ZERO の中）：次回に採血があることは場面6の検査の指示として ZERO にあり、この予約の段にも「次回の検査」と出ているのに、メモに打ち直した。
  await meter.type(memo, '採血の準備', { inZero: ['次回の検査'] })
  // 同じ読みの患者がいるので、来院した方に聞いた生年月日を入れる（本人の確かめ。写す入力ではないので二重入力に数えない）
  const heard = booking.getByLabel('聞いた生年月日')
  await meter.click(heard)
  await meter.type(heard, '19580610')
  const posted = page.waitForRequest((r) => r.method() === 'POST' && new URL(r.url()).pathname === '/api/appointments')
  await meter.click(booking.getByRole('button', { name: '予約する', exact: true }))
  const bookingBody = (await posted).postDataJSON() as { serviceDate: string }
  expect(bookingBody).toMatchObject({ patientId: p1.patientId, sourceEncounterId: p1Encounter })
  const target = bookingBody.serviceDate
  await meter.ready(page.getByText(/^予約しました：/))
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
  // R3 は、場面3・4・7の後に、予診を読める職員（看護師・医師）でログインしている間に確かめた（医事職員は予診を読めない）。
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
  expect(todayItems.filter((i) => i.patientId === p1.patientId).map((i) => i.encounterId).sort()).toEqual([p1Encounter, previousEncounter].sort())
  // R12：症例の患者（P1・P1'）の本日の受付は、どれも「会計済み」か「取消」で、途中の状態の受付が残っていない。
  // 数えるのは症例の患者の受付だけ（同じ環境でほかの通し試験が作った受付は、この症例の日の終わりの見直しの対象でない）。
  // 前回の受診の代わりの受付（過去の日付で置けないので本日にある）は、D-28 に済んだ受診の代わりなので除く。
  const caseEncounters = (today.json.items as { encounterId: string; patientId: string; status: string; billing: { settlement?: { state: string } | null } }[]).filter(
    (i) => (i.patientId === p1.patientId || i.patientId === p1x.patientId) && i.encounterId !== previousEncounter,
  )
  expect(caseEncounters.length).toBeGreaterThan(0)
  expect(caseEncounters.filter((i) => i.status !== 'settled' && i.status !== 'cancelled')).toEqual([])
  // REQ-502 の3：受付一覧の行の会計連携は「会計確定済み」（最新の照会が伝票を見つけた）。金額は一覧に出さない。
  expect(caseEncounters.find((i) => i.patientId === p1.patientId)?.billing.settlement?.state).toBe('found')
  expect(JSON.stringify(today.json)).not.toMatch(/invoice|billed|unpaid/)
  // S1：P1' には受付もレセコンの患者番号の対応もないので、会計の結果は照会されず、P1 の画面に出るのは P1 の受付の伝票だけ（上の照会・会計済みは P1 の受付と患者で行った）。
  // R1：P1 の再診の予約は受診済みになり、P1 の受付に結び付いた。P1 の栄養指導の予約（場面8の記録は受付に結び付けず、予約の状態も変えない）と P1' の予約は、始まりと同じ「予約済み」のまま、番号も変わらない。
  const appointments = await api(page, 'GET', '/api/appointments')
  expect(appointments.status).toBe(200)
  const byId = new Map((appointments.json.items as { appointmentId: string; status: string; encounterId: string | null; lastSequence: number }[]).map((i) => [i.appointmentId, i]))
  expect(byId.get(p1Visit.appointmentId)).toMatchObject({ status: 'fulfilled', encounterId: p1Encounter })
  expect(byId.get(p1Nutrition.appointmentId)).toMatchObject({ status: 'booked', encounterId: null, lastSequence: p1Nutrition.lastSequence })
  expect(byId.get(p1xVisit.appointmentId)).toMatchObject({ status: 'booked', encounterId: null, lastSequence: p1xVisit.lastSequence })
  expect(todayItems.find((i) => i.encounterId === p1Encounter)).toMatchObject({ appointmentId: p1Visit.appointmentId })
  const otherLink = await api(page, 'GET', `/api/patients/${p1x.patientId}/receipt-system-link`)
  expect(otherLink.status === 404 || otherLink.json === null || JSON.stringify(otherLink.json) === 'null').toBe(true)

  // R6・R7・R4・R8・R11（医師と事務の読み）。
  const doctor = await newTerminal(browser, 'dev-doctor')
  const rx = await api(doctor.page, 'GET', `/api/encounters/${p1Encounter}/prescriptions`)
  expect(rx.status).toBe(200)
  expect(JSON.stringify(rx.json), 'R6：写した元は P1 自身の前回の代わりの確定版').toContain(previousVersion)
  const labOrders = await api(doctor.page, 'GET', `/api/encounters/${p1Encounter}/lab-orders`)
  expect(labOrders.status).toBe(200)
  expect(labOrders.json.finalized as unknown[], 'R7').toHaveLength(1)
  const followups = await api(doctor.page, 'GET', `/api/patients/${p1.patientId}/lab-followups`)
  expect(followups.status).toBe(200)
  const followUps = (followups.json.reports as { followUps: { state: string; completion: unknown }[] }[]).flatMap((r) => r.followUps)
  expect(followUps, 'R4').toHaveLength(1)
  expect(followUps[0].completion, 'R4：受診時に説明は対応済み').not.toBeNull()
  expect((await api(doctor.page, 'GET', `/api/patients/${p1.patientId}/lab-results`)).json.pendingCount, 'R4：確認した結果は未確認から消える').toBe(0)
  // R8：依頼した医師の左の列に、未読の栄養指導の記録がある
  await expect(doctor.page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: /^栄養指導の記録・未読/ })).toContainText('1')
  await doctor.close()
  const appointmentsAfter = await api(page, 'GET', `/api/patients/${p1.patientId}/appointments`)
  expect(appointmentsAfter.status).toBe(200)
  expect((appointmentsAfter.json.items as { serviceDate: string; status: string }[]).filter((a) => a.serviceDate === target), 'R11：目安の日の予約').toMatchObject([{ status: 'booked' }])
  expect(target).toBe(daysBefore(fixed.today, -28))

  // ---- 数（合否にしない） ----
  console.log(`CASE-01 の試し：P1=${p1.patientId} P1'=${p1x.patientId} P1の受付=${p1Encounter}`)
  const countsTable = formatCounts('CASE-01（T-05。場面1〜11）', counts)
  console.log(countsTable)
  // 通し点検で読めるように、試験の報告（CI の成果物）にも付ける。K の目標は合否にしない（体験の設計 6節。#857）。
  await test.info().attach('case01-counts.md', { body: countsTable, contentType: 'text/markdown' })
})

// 範囲の外の測定値の確かめ（PI-04 の (b)、HZ-132）。標準の測定の項目には範囲がないので、準備で管理者が API から脈拍に範囲を入れ、終わりに元に戻す。
// 範囲は架空（医療機関が設定する値）で、値の良し悪しの判断ではない。
test('CASE-01 の場面3で範囲の外の値を入れたとき（PI-04・HZ-132 の、範囲を設定した項目の画面の流れ）：［予診を記録する］では何も記録されず、［値を確かめたので保存する］で記録され、保存した後に印が付かない', async ({ page, browser }) => {
  test.setTimeout(240_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const options = await api(page, 'GET', '/api/reception/options')
  const patient = await api(page, 'POST', '/api/patients', {
    requestId: crypto.randomUUID(), name: '試験 桃子', nameKana: 'シケン モモコ', birthDate: '1961-03-04', sex: 'female', postalCode: null, address: null, phone: null,
  })
  expect(patient.status, JSON.stringify(patient.json)).toBe(201)
  const patientId = String(patient.json.patientId)
  const number = String(patient.json.patientNumber).padStart(7, '0')
  const encounter = await api(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId,
    departmentId: (options.json.departments as { id: string }[])[0].id,
    attendingPhysician: (options.json.physicians as { staffId: string }[])[0].staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  expect(encounter.status, JSON.stringify(encounter.json)).toBe(201)
  const encounterId = String(encounter.json.encounterId)
  await logout(page)

  const admin = await newTerminal(browser, 'dev-admin')
  const setPulseRange = async (rangeLow: number | null, rangeHigh: number | null): Promise<string> => {
    const list = await api(admin.page, 'GET', '/api/measurement-items')
    expect(list.status).toBe(200)
    const pulse = (list.json.items as { itemId: string; standardKind: string; name: string; displayOrder: number; active: boolean; revision: number }[]).find((i) => i.standardKind === 'pulse_rate')
    if (pulse === undefined) throw new Error('標準の測定の項目に脈拍がない')
    const { itemId, name, displayOrder, active, revision } = pulse
    const updated = await api(admin.page, 'PUT', `/api/admin/measurement-items/${itemId}`, { name, displayOrder, active, rangeLow, rangeHigh, expectedRevision: revision })
    expect(updated.status, JSON.stringify(updated.json)).toBe(200)
    return itemId
  }
  const pulseId = await setPulseRange(30, 200)
  try {
    await loginByScreen(page, 'dev-nurse', { exact: true })
    const row = page.getByRole('row').filter({ hasText: number })
    await row.click()
    await page.keyboard.press('Enter')
    const form = page.getByRole('form', { name: '予診を記録する' })
    await expect(page.getByRole('heading', { name: new RegExp(`予診\\s対象：患者ID ${number}`) })).toBeVisible()
    const submit = page.getByRole('button', { name: '予診を記録する' }) // form の外の、下に留めた帯にある（#1362）
    const confirm = page.getByRole('button', { name: '値を確かめたので保存する' })
    const posted = () => page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === `/api/encounters/${encounterId}/preinterviews`)
    const send = async (button: Locator) => {
      const response = posted()
      await button.click()
      return response
    }

    // 1. 打ち間違い（72 を 720）：422 で止まり、何も記録されない。
    await form.getByLabel('血圧（上）').fill('138')
    await form.getByLabel('血圧（下）').fill('82')
    await form.getByLabel('脈拍').fill('720')
    await expect(confirm).toHaveCount(0)
    expect((await send(submit)).status()).toBe(422)
    await expect(form).toContainText('入力の確かめ：範囲（30〜200）の外です。値を確かめてください')
    await expect(confirm).toBeVisible()
    expect(await readPreinterviews(page, encounterId, patientId)).toHaveLength(0)
    expect((await api(page, 'GET', `/api/encounters/${encounterId}`)).json.status).toBe('accepted')

    // 2. 値を変えると、項目ごとの答えと［値を確かめたので保存する］と上の知らせが消える（#1362）。変えた値も範囲の外なら、改めて 422 で確かめを求める。
    await form.getByLabel('脈拍').fill('28')
    await expect(confirm).toHaveCount(0)
    await expect(form).not.toContainText('の外です')
    await expect(page.getByText('範囲の外の値があります')).toHaveCount(0)
    await page.waitForTimeout(1_200) // 答えのすぐ後の押しは、2度押しの2回目として受けない（#1362 の画面の設計 2.3）。間を置く
    expect((await send(submit)).status()).toBe(422)
    expect(await readPreinterviews(page, encounterId, patientId)).toHaveLength(0)

    // 3. 測り直して確かめた値として保存する。確かめの印は、範囲の外の脈拍にだけ付けて送る。
    await page.waitForTimeout(1_200) // 上と同じ
    const saved = await send(confirm)
    expect(saved.status()).toBe(201)
    const sent = saved.request().postDataJSON() as { measurements: { itemId: string; confirmOutOfRange: boolean }[] }
    expect(sent.measurements).toHaveLength(3)
    expect(sent.measurements.filter((m) => m.confirmOutOfRange).map((m) => m.itemId)).toEqual([pulseId])
    await expect(page.getByText('予診を記録しました。受付の状態：予診済み')).toBeVisible()
    const stored = await readPreinterviews(page, encounterId, patientId)
    expect(stored).toHaveLength(1)
    expect(stored[0].measurements.map((m) => [m.itemName, m.value])).toEqual([['血圧（上）', '138'], ['血圧（下）', '82'], ['脈拍', '28']])

    // 4. 保存した後の表示は値と単位だけで、範囲・「異常」などの印を付けない（PI-05）。受付一覧は予診済みになる。
    const article = page.getByRole('region', { name: '予診', exact: true }).getByRole('article')
    await expect(article.getByRole('listitem')).toHaveText(['血圧（上） 138 mmHg', '血圧（下） 82 mmHg', '脈拍 28 回/分'])
    await expect(article).not.toContainText(/範囲|異常|高値|低値/)
    await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
    await expect(row).toContainText('予診済み')
  } finally {
    await setPulseRange(null, null)
    await admin.close()
  }
})
