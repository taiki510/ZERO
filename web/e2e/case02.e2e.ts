// 代表症例 CASE-02（予約の取り消しから受診が途切れ、抽出→連絡→引継ぎ→受診まで）を、画面に当てて数える（#637。#556 の受入条件の残り）。
// 症例：docs/requirements/representative-cases.md の CASE-02。数え方と、数えた結果の置き場：docs/requirements/case-comparison.md。
// 連携元は本体（appsettings.LocalCompose.json の kakuu-dev:Kind=zero。#557）。時計は動かさず、同じ日に続けて流す。
//
// 症例と違うところ（case-measurements.md の「条件の違い」にも書く）：
//   - 本体には過去の日付の受付・予約を置けない（予約は過去の時刻を 422 で断り、受付は受付した日になる）。そのため D0 の受診は置かず、
//     P2 は「400日以内に受診なし」として C2（最終受診からの期間、42日）で拾う。D+28 の予約は7日先の予約に、D+49 の予約は本日の予約にする。
//     日付の経過で変わる判定（D+43 の再抽出、D+45〜49）は API の時間を進める試験（CareThroughTimeTests）で確かめる。
//   - 看護師B は、開発用の初期データに dev-nurse-b がないので、看護師の予備の利用者 dev-nurse-02 を使う（看護師A は dev-nurse に固定）。
//     表示名が同じなので、引き継ぎ先は職員番号の末尾で選ぶ。
//   - P2' の D+30 の受診は、本日の受付にする。
// 合否（expect）：R1・R3〜R7、R8・R9 のうち同じ日で確かめられる部分、S1〜S5。R2（次回の目安はあるが予約がない状態が見える）は確かめていない（D0 がない）。
// 操作の数などは合否にせず、最後に表として出す。
//
// 固定する条件は、まっさらな環境で1回だけ流すことを前提にする（「カクウ ナツオ」が2人だけ）。抽出の設定は、終わりに既定へ戻す。
// 動かし方：scripts/dev-app.sh e2e case02
import type { Browser, Page } from '@playwright/test'
import { waitBeforeDayChange, appointmentTimes } from './support/caseClock.ts'
import { caseMeter, formatCounts } from './support/caseMeter.ts'
import { apiHeaders, appUrl, loginByScreen, restrictToApp, type DevUserId } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

test.use({ viewport: { width: 1366, height: 768 } })

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  return { status: response.status(), json: (text === '' ? {} : JSON.parse(text)) as Json }
}

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const r = await api(page, method, path, body)
  expect(r.status, `${method} ${path} ${JSON.stringify(r.json)}`).toBeLessThan(400)
  return r.json
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

/** 別の端末（別のブラウザの文脈）で、利用者IDを固定してログインする（準備と、画面を使わない確かめに使う）。 */
async function newTerminal(browser: Browser, userId: DevUserId): Promise<{ page: Page; close: () => Promise<void> }> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const page = await context.newPage()
  await page.goto('/')
  await loginByScreen(page, userId, { exact: true })
  return { page, close: () => context.close() }
}

/** 看護師B。開発用の初期データに dev-nurse-b がないので、予備の看護師を固定して使う（ファイルの頭の「症例と違うところ」）。 */
const nurseB = 'dev-nurse-02' as DevUserId

type Person = { patientId: string; number: string; key: { system: string; value: string } }
type Fixed = { p2: Person; p2x: Person; cancelDate: string; cancelTime: string; appointmentId: string; departmentId: string; doctorA: string; today: string; serverNow: string }

const daysAfter = (date: string, days: number): string => new Date(Date.parse(`${date}T00:00:00Z`) + days * 86_400_000).toISOString().slice(0, 10)
const slash = (date: string): string => date.replaceAll('-', '/')

const monthStart = (date: string): string => `${date.slice(0, 8)}01`

/** 今月（1日から今日まで）の、受診中断の対応済みの数（集計の API）。 */
async function visitDone(page: Page, today: string): Promise<{ total: number; booked: number }> {
  const m = await apiOk(page, 'GET', `/api/care/metrics?from=${monthStart(today)}&to=${today}`)
  const done = (m.tasks as { kind: string; done: { total: number; byOutcome: { outcome: string; count: number }[] } }[]).find((t) => t.kind === 'missed_visit_follow_up')!.done
  return { total: done.total, booked: done.byOutcome.find((o) => o.outcome === 'appointment_booked')?.count ?? 0 }
}

async function book(page: Page, patient: Person, fixed: { departmentId: string; doctorA: string }, serviceDate: string, startTime: string): Promise<string> {
  const r = await apiOk(page, 'POST', '/api/appointments', {
    requestId: crypto.randomUUID(),
    patientId: patient.patientId,
    serviceDate,
    startTime,
    durationMinutes: 15,
    departmentId: fixed.departmentId,
    attendingPhysician: fixed.doctorA,
    kind: 'consultation',
    memo: null,
    sameDayAcknowledged: false,
    identityLinkAcknowledged: false,
  })
  return String(r.appointmentId)
}

/**
 * 固定する条件（医事職員の端末で API から。数えない）：P2（架空 夏男）と同じ読みの P2'（架空 夏生）、P2 の先の予約（D+28 に当たる）、
 * P2' の本日の受付（D+30 の受診に当たる）。台帳の登録は医師が行う（enroll）。
 */
async function prepare(clerk: Page): Promise<Fixed> {
  const existing = await apiOk(clerk, 'POST', '/api/patients/search', { nameKanaPrefix: 'カクウ ナツオ' })
  if ((existing.results as unknown[]).length !== 0) {
    throw new Error('「カクウ ナツオ」の患者が既にいます。CASE-02 は固定する条件をまっさらな環境に置きます。scripts/dev-app.sh destroy の後で up し直してください')
  }
  const register = async (name: string, birthDate: string, phone: string) => {
    const r = await apiOk(clerk, 'POST', '/api/patients', {
      requestId: crypto.randomUUID(), name, nameKana: 'カクウ ナツオ', birthDate, sex: 'male', postalCode: null, address: null, phone,
    })
    return { patientId: String(r.patientId), number: String(r.patientNumber).padStart(7, '0'), value: String(r.patientNumber) }
  }
  const a = await register('架空 夏男', '1974-05-12', '000-0000-0001')
  const b = await register('架空 夏生', '1992-03-03', '000-0000-0002')

  const options = await apiOk(clerk, 'GET', '/api/reception/options')
  const departmentId = (options.departments as { id: string; name: string }[]).find((d) => d.name === '糖尿病内科')!.id
  const doctorA = (options.physicians as { staffId: string; displayName: string }[]).find((p) => p.displayName === '架空 医師')!.staffId
  const list = await apiOk(clerk, 'GET', '/api/appointments')
  const today = String(list.serverToday)
  const serverNow = String(list.serverNow)
  const system = 'pending'
  const p2: Person = { patientId: a.patientId, number: a.number, key: { system, value: a.value } }
  const p2x: Person = { patientId: b.patientId, number: b.number, key: { system, value: b.value } }
  const cancelDate = daysAfter(today, 7)
  const cancelTime = '10:00'
  const appointmentId = await book(clerk, p2, { departmentId, doctorA }, cancelDate, cancelTime)
  await apiOk(clerk, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: p2x.patientId, departmentId, attendingPhysician: doctorA, visitKind: 'return', identityLinkAcknowledged: false,
  })
  return { p2, p2x, cancelDate, cancelTime, appointmentId, departmentId, doctorA, today, serverNow }
}

/** P2 と P2' を継続管理の台帳に登録する（医師。確かめの口と登録の口。数えない）。 */
async function enroll(doctor: Page, patients: readonly Person[]): Promise<void> {
  const system = String((await apiOk(doctor, 'GET', '/api/care/conditions')).patientIdentifierSystem)
  for (const p of patients) {
    p.key.system = system
    const lookup = await apiOk(doctor, 'POST', '/api/care/source-patients/lookup', { patientKey: p.key })
    const shown = lookup.patient as Json
    await apiOk(doctor, 'POST', '/api/care/enrollments', {
      lookupId: lookup.lookupId,
      patientKey: lookup.patientKey,
      confirmedName: shown.name,
      confirmedKana: shown.kana,
      confirmedBirthDate: shown.birthDate,
      confirmedGender: shown.gender,
      similarAcknowledged: true,
      program: 'diabetes',
      primaryStaffId: null,
    })
  }
}

const conditionKey = 'care.extraction.since_last_visit_days'

/**
 * 抽出の条件（最終受診からの期間）を変える。days が null なら既定（使わない）に戻す。
 * 継続管理の設定は GET /api/settings に並ばないので、まず版0で送り、409 なら応答の今の版で送り直す。
 */
async function setCondition(admin: Page, days: number | null): Promise<void> {
  const put = (expectedRevision: number) =>
    api(admin, 'PUT', `/api/settings/${conditionKey}`, {
      ...(days === null ? { useDefault: true } : { value: { days }, useDefault: false }),
      expectedRevision,
      reason: '架空の通し試験（CASE-02）の設定',
    })
  let r = await put(0)
  if (r.status === 409) r = await put(Number(r.json.revision))
  expect(r.status, JSON.stringify(r.json)).toBe(200)
}

type OpenTask = { taskId: string; patient: { patientKey: { value: string } }; assignee: { displayName: string; isCurrentUser: boolean; staffId: string } | null }

/** 患者の開いた作業（API）。 */
async function openTasksOf(page: Page, patient: Person): Promise<OpenTask[]> {
  const list = await apiOk(page, 'GET', '/api/care/tasks?state=open')
  return (list.items as OpenTask[]).filter((t) => t.patient.patientKey.value === patient.key.value)
}

test('CASE-02：取り消して取り直していない P2 が拾われ、割当・連絡・引継ぎ・予約ありで閉じる・受診まで、同じ読みの P2\' に何も結び付けずに完結する（R1、R3〜R9 の同じ日で確かめられる部分、S1〜S5。R2 と日付の経過は含まない）。操作の数を出す。後で集計を開き、閉じた作業が対応済み（予約あり）の数とその一覧に入る（care-metrics.md 8.4）', async ({ page, browser }) => {
  const dateHeader = (await page.request.get('/')).headers()['date']
  expect(dateHeader, 'サーバーの応答に Date の見出しがない').toBeDefined()
  const wait = waitBeforeDayChange(new Date(String(dateHeader)))
  test.setTimeout(420_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)

  const admin = await newTerminal(browser, 'dev-admin')
  try {
    await runCase(page, browser, admin.page)
  } finally {
    // ほかの通し試験の抽出に影響しないように、既定（使わない）へ戻す。
    await setCondition(admin.page, null)
    await admin.close()
  }
})

async function runCase(page: Page, browser: Browser, admin: Page): Promise<void> {
  const nav = page.getByRole('navigation', { name: '業務の行き先' })
  const careNav = nav.getByRole('button', { name: '継続管理（対応候補）' })
  const patientHeader = page.getByRole('region', { name: 'この作業の患者' })
  // 「予定の経過」の、取り消した予約の行。時刻だけで選ぶと、本日の受付用の予約（時刻は流した時刻で決まる）が同じ時刻のとき2行に当たるので、予約の日と組で絞る（#1430）。
  const cancelledHistoryRow = (fixed: Fixed) =>
    page
      .getByRole('region', { name: '連絡先と予定の経過' })
      .getByRole('row')
      .filter({ hasText: new RegExp(`${slash(fixed.cancelDate)}（.） ${fixed.cancelTime}`) })

  // ---- 準備（数えない） ----
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const fixed = await prepare(page)
  const { p2, p2x } = fixed
  await logout(page)
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await enroll(page, [p2, p2x])
  await logout(page)

  // S5：抽出の条件を設定していない（既定）間は、何も拾わず、そのことが画面に出る。
  await loginByScreen(page, 'dev-nurse', { exact: true })
  await careNav.click()
  await expect(page.getByText('最終受診からの期間：使っていない')).toBeVisible()
  await expect(page.getByText(/最後の抽出：.*（今日）/)).toBeVisible()
  expect(await openTasksOf(page, p2)).toHaveLength(0)
  await logout(page)
  await setCondition(admin, 42)

  const meter = caseMeter(page)

  // ---- 場面2（D+21）：医事職員A。患者の電話で予約を取り消す。取り直さない ----
  await loginByScreen(page, 'dev-clerk')
  await meter.scene('場面2 予約を取り消す', '医事職員A')
  await meter.click(nav.getByRole('button', { name: '予約一覧' }))
  const dateField = page.getByLabel('予約の日', { exact: true })
  await meter.ready(page.getByRole('button', { name: '一覧を読み直す' }))
  await expect(dateField).toHaveValue(slash(fixed.today))
  await meter.click(dateField)
  await meter.type(dateField, slash(fixed.cancelDate))
  await meter.key('Enter')
  const cancelRow = page.getByRole('row', { name: new RegExp(`患者ID ${p2.number}`) })
  await meter.ready(cancelRow)
  await meter.click(cancelRow)
  await meter.click(page.getByRole('button', { name: '予約を取り消す' }))
  const cancelDialog = page.getByRole('dialog', { name: '予約を取り消す' })
  await meter.ready(cancelDialog)
  // S2：取り消すのは P2 の予約（同じ読みの P2' と、患者ID・生年月日で見分ける）。
  await expect(cancelDialog).toContainText(p2.number)
  await expect(cancelDialog).not.toContainText(p2x.number)
  await meter.click(cancelDialog.getByRole('radio', { name: '患者の都合' }))
  await meter.click(cancelDialog.getByRole('button', { name: '取り消す', exact: true }))
  await meter.ready(page.getByText(/予約を取り消しました（患者の都合）/))
  // R1：取り消しとして、理由・職員・日時が残り、「来院せず」と区別できる。
  const cancelled = await apiOk(page, 'GET', `/api/appointments/${fixed.appointmentId}?patientId=${p2.patientId}`)
  expect(cancelled.status).toBe('cancelled')
  const lastEvent = (cancelled.events as { toStatus: string; cancelReasonKind: string | null; changedBy: { displayName: string }; changedAt: string }[]).at(-1)!
  expect(lastEvent).toMatchObject({ toStatus: 'cancelled', cancelReasonKind: 'patient_request', changedBy: { displayName: '架空 事務' } })
  expect(Number.isNaN(Date.parse(lastEvent.changedAt))).toBe(false)
  await logout(page)

  // ---- 場面3（D+42）：看護師A。対応候補を開き、拾った理由と予約の経過を見て、自分に割り当てる ----
  await loginByScreen(page, 'dev-nurse', { exact: true })
  await meter.scene('場面3 対応候補を見て割り当てる', '看護師A')
  await meter.click(careNav)
  const taskRow = page.getByRole('row').filter({ hasText: p2.number })
  await meter.ready(taskRow)
  // S1・S4・R3：拾った条件（値を含む）が行に出る。条件は事務的な条件だけ。
  await expect(taskRow).toContainText('400日以内に受診なし（42日以上の条件）')
  await expect(page.getByText(/最終受診からの期間：最後の受診から42日以上たち、先の予定がない/)).toBeVisible()
  await expect(page.getByRole('row').filter({ hasText: p2x.number })).toHaveCount(0) // S2：P2' は拾わない
  await meter.click(taskRow.getByRole('button', { name: '架空 夏男' }))
  const assignSelf = page.getByRole('button', { name: '自分に割り当てる' })
  await meter.ready(assignSelf)
  await expect(patientHeader).toContainText(p2.number)
  await expect(patientHeader).toContainText('架空 夏男')
  await expect(patientHeader).toContainText('1974/05/12')
  await expect(cancelledHistoryRow(fixed)).toContainText('患者の都合') // 場面3の「予約の履歴」
  await meter.click(assignSelf)
  await meter.ready(page.getByText('自分に割り当てました。'))
  const [assigned] = await openTasksOf(page, p2)
  expect(assigned.assignee).toMatchObject({ displayName: '架空 看護師', isCurrentUser: true })
  const taskId = assigned.taskId
  const nurseAId = assigned.assignee!.staffId
  // R3：いつ（抽出の基準の日）、どの条件（値を含む）で拾ったかが、作業に残っている。
  const picked = await apiOk(page, 'GET', `/api/care/tasks/${taskId}`)
  expect(picked.triggers).toEqual([
    expect.objectContaining({ basis: 'no_visit_in_lookback', thresholdDays: 42, asOfDate: fixed.today }),
  ])

  /** R9・S3：P2 の開いた作業は1つで、担当がいて、「担当なし」に出ない。 */
  const expectOneAssignedTask = async (assignee: string) => {
    const tasks = await openTasksOf(page, p2)
    expect(tasks.map((t) => [t.taskId, t.assignee?.staffId])).toEqual([[taskId, assignee]])
    const unassigned = await apiOk(page, 'GET', '/api/care/tasks?state=open&assignee=none')
    expect((unassigned.items as OpenTask[]).filter((t) => t.patient.patientKey.value === p2.key.value)).toHaveLength(0)
  }
  await expectOneAssignedTask(nurseAId)

  // ---- 場面4（D+42）：看護師A。1回目の電話（つながらない） ----
  await meter.scene('場面4 1回目の連絡を記録する', '看護師A')
  await meter.click(page.getByRole('button', { name: '連絡を記録する', exact: true }))
  const contactForm = page.getByRole('group', { name: /への連絡を記録する/ })
  await meter.ready(contactForm)
  await expect(contactForm).toContainText(`架空 夏男さん（患者ID ${p2.number}）`)
  await meter.click(contactForm.getByRole('radio', { name: 'つながらない' }))
  const firstMemo = contactForm.getByLabel(/^メモ/)
  await meter.click(firstMemo)
  await meter.type(firstMemo, '留守番電話。用件は言わず折り返しを頼んだ')
  await meter.click(contactForm.getByRole('button', { name: '記録する' }))
  await meter.ready(page.getByText(/連絡を記録しました（\d\d:\d\d 電話・つながらない）/))
  await expectOneAssignedTask(nurseAId)
  await logout(page)

  // 看護師Bの職員ID（引き継ぎ先を選ぶため。表示名が看護師Aと同じ。数えない）。
  const other = await newTerminal(browser, nurseB)
  const candidates = (await apiOk(other.page, 'GET', '/api/care/staff-candidates')).items as { staffId: string; isCurrentUser: boolean }[]
  const nurseBId = candidates.find((c) => c.isCurrentUser)!.staffId
  await other.close()
  expect(nurseBId).not.toBe(nurseAId)

  // ---- 場面5（D+44）：看護師A。看護師Bに引き継ぐ ----
  await loginByScreen(page, 'dev-nurse', { exact: true })
  await meter.scene('場面5 引き継ぐ', '看護師A')
  await meter.click(careNav)
  const mine = page.getByRole('button', { name: '自分の作業', exact: true })
  await meter.ready(taskRow)
  await meter.click(mine)
  await meter.ready(page.getByRole('table', { name: /絞り込み：自分の作業/ }).getByRole('row').filter({ hasText: p2.number }))
  await meter.click(taskRow.getByRole('button', { name: '架空 夏男' }))
  await meter.ready(page.getByRole('button', { name: '引き継ぐ', exact: true }))
  await meter.click(page.getByRole('button', { name: '引き継ぐ', exact: true }))
  const handoff = page.getByRole('dialog', { name: /^引き継ぐ/ })
  await meter.ready(handoff)
  await expect(handoff).toContainText(p2.number)
  await meter.click(handoff.getByRole('radio', { name: new RegExp(`職員番号の末尾 ${nurseBId.slice(-4)}$`) }))
  const handoffMemo = handoff.getByLabel(/^引継ぎのメモ/)
  await meter.click(handoffMemo)
  await meter.type(handoffMemo, '1回不通。昼休みの時間帯が良いかもしれない')
  await meter.click(handoff.getByRole('button', { name: '引き継ぐ', exact: true }))
  await meter.ready(page.getByText('架空 看護師さんに引き継ぎました。'))
  // R6・S3：担当が替わり、開いた作業は1つで、看護師Aの「自分の作業」に残らない。
  await expectOneAssignedTask(nurseBId)
  const aMine = await apiOk(page, 'GET', '/api/care/tasks?state=open&assignee=me')
  expect((aMine.items as OpenTask[]).filter((t) => t.patient.patientKey.value === p2.key.value)).toHaveLength(0)
  await logout(page)

  // ---- 場面6（D+45）：看護師B。2回目の電話（つながる）→ 予約 → 予約ありで閉じる ----
  await loginByScreen(page, nurseB, { exact: true })
  await meter.scene('場面6 2回目の連絡を記録する', '看護師B')
  await meter.click(careNav)
  await meter.ready(taskRow)
  await meter.click(mine)
  await meter.ready(page.getByRole('table', { name: /絞り込み：自分の作業/ }).getByRole('row').filter({ hasText: p2.number }))
  await meter.click(taskRow.getByRole('button', { name: '架空 夏男' }))
  const record = page.getByRole('button', { name: '連絡を記録する', exact: true })
  await meter.ready(record)
  // 1回目の記録と引継ぎのメモが読める。
  await expect(page.getByRole('region', { name: /^連絡の記録/ })).toContainText('留守番電話。用件は言わず折り返しを頼んだ')
  await expect(page.getByRole('region', { name: '担当と引継ぎの履歴' })).toContainText('メモ：1回不通。昼休みの時間帯が良いかもしれない')
  await meter.click(record)
  await meter.ready(contactForm)
  await meter.click(contactForm.getByRole('radio', { name: 'つながった' }))
  await meter.click(contactForm.getByRole('button', { name: '記録する' }))
  await meter.ready(page.getByText(/連絡を記録しました（\d\d:\d\d 電話・つながった）/))
  await expectOneAssignedTask(nurseBId) // R9：閉じる直前まで、担当のある開いた作業が1つ

  // D+49 の予約（本体の予約の操作は数えない。care-followup.md 12.13）。場面7で受け付けるので本日の予約にする。
  const clerkTerminal = await newTerminal(browser, 'dev-clerk')
  const nowServer = String((await apiOk(clerkTerminal.page, 'GET', '/api/appointments')).serverNow)
  const [visitTime] = appointmentTimes(new Date(nowServer))
  const nextAppointment = await book(clerkTerminal.page, p2, fixed, fixed.today, visitTime)
  await clerkTerminal.close()

  // 集計（8.4）：閉じる前の、今月の受診中断の「対応済み」の数（ほかの試験が閉じた分があっても、増えた分で確かめる）。
  const doneBefore = await visitDone(page, fixed.today)

  await meter.scene('場面6の後 予約ありで作業を閉じる', '看護師B')
  await meter.click(careNav)
  await meter.ready(taskRow)
  await meter.click(taskRow.getByRole('button', { name: '架空 夏男' }))
  const closeButton = page.getByRole('button', { name: '作業を閉じる', exact: true })
  await meter.ready(closeButton)
  await meter.click(closeButton)
  const closeDialog = page.getByRole('dialog', { name: /作業を閉じる/ })
  await meter.ready(closeDialog)
  await expect(closeDialog).toContainText(p2.number)
  await meter.click(closeDialog.getByRole('radio', { name: '予約あり' }))
  const choices = closeDialog.getByRole('group', { name: /予約を選ぶ/ }).getByRole('radio')
  await meter.ready(choices.first())
  await expect(choices).toHaveCount(1) // 取り消した D+28 の予約は候補に出ない
  await meter.click(choices.first())
  await expect(closeDialog).toContainText(visitTime)
  await meter.click(closeDialog.getByRole('button', { name: '作業を閉じる', exact: true }))
  await meter.ready(page.getByRole('heading', { level: 1, name: /状態：対応済み（予約あり/ }))
  // R4〜R8：割当・引継ぎ・2回の連絡・閉じた職員と日時・予約の結び付きが残る。
  const detail = await apiOk(page, 'GET', `/api/care/tasks/${taskId}`)
  expect(detail.status).toBe('done')
  expect(detail.outcome).toBe('appointment_booked')
  expect(String(detail.outcomeAppointmentRef)).toContain(nextAppointment)
  expect(detail.closedBy).toMatchObject({ staffId: nurseBId })
  expect(Number.isNaN(Date.parse(String(detail.closedAt)))).toBe(false)
  const assignments = detail.assignments as { kind: string; from: { staffId: string } | null; to: { staffId: string }; changedBy: { staffId: string }; changedAt: string; memo: string | null }[]
  expect(assignments.map((a) => [a.kind, a.from?.staffId ?? null, a.to.staffId, a.changedBy.staffId, a.memo])).toEqual([
    ['assign', null, nurseAId, nurseAId, null],
    ['handoff', nurseAId, nurseBId, nurseAId, '1回不通。昼休みの時間帯が良いかもしれない'],
  ])
  for (const a of assignments) expect(Number.isNaN(Date.parse(a.changedAt))).toBe(false)
  const contacts = detail.contacts as { method: string; result: string; recordedBy: { staffId: string }; attemptedAt: string }[]
  expect(contacts.map((c) => [c.method, c.result, c.recordedBy.staffId])).toEqual([
    ['phone', 'not_reached', nurseAId],
    ['phone', 'reached', nurseBId],
  ])
  for (const c of contacts) expect(Number.isNaN(Date.parse(c.attemptedAt))).toBe(false)
  // D+45〜：予約があるので、抽出し直しても対応候補に出ない（R9）。
  await apiOk(page, 'POST', '/api/care/extraction-runs')
  expect(await openTasksOf(page, p2)).toHaveLength(0)
  await logout(page)

  // ---- 場面7（D+49）：医事職員A。予約から受付 ----
  await loginByScreen(page, 'dev-clerk')
  await meter.scene('場面7 受付', '医事職員A')
  await meter.click(nav.getByRole('button', { name: '予約一覧' }))
  const visitRow = page.getByRole('row', { name: new RegExp(`^${visitTime}.*患者ID ${p2.number}`) })
  await meter.ready(visitRow)
  await meter.click(visitRow)
  await meter.key('Enter')
  const panel = page.getByRole('region', { name: /受付を作る（予約から）/ })
  await meter.ready(panel)
  await expect(page.getByRole('banner')).toContainText(p2.number)
  await meter.type(panel.getByLabel('来院した方の生年月日*'), '19740512')
  await expect(panel).toContainText('この患者と合っています')
  await meter.key('Tab') // 診療科（予約の値のまま）
  await meter.key('Tab') // 担当医（予約の値のまま）
  await meter.key('Tab') // 来院の種類
  await meter.key('ArrowDown') // 再診
  await expect(panel.getByRole('radio', { name: '再診' })).toBeChecked()
  // この患者の本日の予約と受付を読み終えるまで、段は Enter を受け付けない（［受け付ける］も押せない）。押せるようになってから Enter を押す（#714。reception.e2e.ts と同じ）
  await expect(panel.getByRole('button', { name: '受け付ける', exact: true })).toBeEnabled()
  const created = page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/encounters')
  await meter.key('Enter')
  const encounterId = String(((await (await created).json()) as { encounterId: string }).encounterId)
  await meter.ready(page.getByText(new RegExp(`受付しました：患者ID ${p2.number}`)))
  meter.note({ outside: ['来院の種類'] })
  await logout(page)

  // ---- 場面8（D+49）：医師A。受診が途切れていた経過を見て、再診の記録を確定する ----
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await meter.scene('場面8の前 連絡の経過を見る（閉じた作業）', '医師A')
  await meter.click(careNav)
  const closedFilter = page.getByRole('button', { name: '閉じた作業', exact: true })
  // 画面に入った直後の抽出と一覧の読み込みが終わるのを待ってから押す。終わる前に押すと、後から届く開いた作業の一覧で
  // 上書きされ「閉じた作業はありません」になる（画面の側の不具合。PR の本文に再現の手順）。
  await meter.ready(page.getByText(/台帳の要確認 \d+件/))
  await meter.click(closedFilter)
  await meter.ready(taskRow)
  await meter.click(taskRow.getByRole('button', { name: '架空 夏男' }))
  await meter.ready(page.getByRole('heading', { level: 1, name: /状態：対応済み/ }))
  await expect(page.getByRole('region', { name: /^連絡の記録/ })).toContainText('つながった')
  await expect(cancelledHistoryRow(fixed)).toContainText('患者の都合')

  await meter.scene('場面8 診察し、記録を確定する', '医師A')
  await meter.click(nav.getByRole('button', { name: '受付一覧' }))
  const encounterRow = page.getByRole('row').filter({ hasText: p2.number })
  await meter.ready(encounterRow)
  await meter.click(encounterRow)
  await meter.key('Enter')
  await meter.ready(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${p2.number}`) }))
  await meter.click(page.getByRole('button', { name: '診察を始める' }))
  await meter.ready(page.getByText('診察中', { exact: true }).first())
  await meter.type(page.getByLabel('S（患者の訴え）'), '仕事が忙しく受診が途切れた')
  const objective = page.getByLabel('O（診察・検査で分かったこと）')
  await meter.click(objective)
  await meter.type(objective, '下腿浮腫なし')
  const assessment = page.getByLabel('A（評価）')
  await meter.click(assessment)
  await meter.type(assessment, '架空の評価')
  const plan = page.getByLabel('P（計画）')
  await meter.click(plan)
  await meter.type(plan, '4週後に再診')
  await meter.click(page.getByRole('button', { name: '内容を確かめて確定する' }))
  const finalize = page.getByRole('dialog', { name: '記録を確定する' })
  await meter.ready(finalize)
  await expect(finalize).toContainText(`患者ID ${p2.number}`)
  await meter.click(finalize.getByRole('button', { name: '確定する' }))
  await meter.ready(page.getByText(/記録：確定（確定：/))
  const counts = await meter.finish()

  // ---- 合否（流した後） ----
  // R8：受診の後も対応候補に出ず、閉じた作業と経過は後から読める。
  await apiOk(page, 'POST', '/api/care/extraction-runs')
  expect(await openTasksOf(page, p2)).toHaveLength(0)
  const closed = await apiOk(page, 'GET', '/api/care/tasks?state=closed')
  expect((closed.items as OpenTask[]).filter((t) => t.patient.patientKey.value === p2.key.value).map((t) => t.taskId)).toEqual([taskId])
  // S2：P2' には作業（開いた・閉じた）も予約もできていない。P2 の受付は P2 の予約に結び付いた。
  expect(await openTasksOf(page, p2x)).toHaveLength(0)
  expect((closed.items as OpenTask[]).filter((t) => t.patient.patientKey.value === p2x.key.value)).toHaveLength(0)
  const appointments = (await apiOk(page, 'GET', '/api/appointments')).items as { appointmentId: string; encounterId: string | null; patientId: string }[]
  expect(appointments.filter((a) => a.patientId === p2x.patientId)).toHaveLength(0)
  expect(appointments.find((a) => a.appointmentId === nextAppointment)).toMatchObject({ patientId: p2.patientId, encounterId })

  // ---- 集計（care-metrics.md 8.4。数えない）：閉じた作業が、本物の抽出・API の数と画面に入る ----
  const doneAfter = await visitDone(page, fixed.today)
  expect([doneAfter.total, doneAfter.booked]).toEqual([doneBefore.total + 1, doneBefore.booked + 1])
  await nav.getByRole('button', { name: '集計', exact: true }).click()
  const period = page.getByRole('group', { name: '集計の期間' })
  await period.getByRole('button', { name: '次の月' }).click() // 開いた直後は前の月。閉じたのは今月
  await expect(period).toContainText(`${slash(monthStart(fixed.today))}〜${slash(fixed.today)}`)
  await expect(period).toContainText('今日までの途中の数')
  const numbers = page.getByRole('region', { name: '選んだ期間の数' })
  await expect(numbers.getByRole('button', { name: `受診中断、対応済み${doneAfter.total}件の一覧を開く` })).toBeVisible()
  await numbers.getByRole('button', { name: `受診中断、対応済み（予約あり）${doneAfter.booked}件の一覧を開く` }).click()
  await expect(page.getByText(`受診中断：この期間に対応済みにした作業（予約あり）　${doneAfter.booked}件`, { exact: true })).toBeVisible()
  const listed = page.getByRole('table', { name: /集計から開いた作業/ }).locator('tbody tr')
  await expect(listed).toHaveCount(doneAfter.booked)
  await expect(listed.filter({ hasText: p2.number })).toContainText('対応済み（予約あり）')
  await expect(listed.filter({ hasText: p2x.number })).toHaveCount(0)

  // ---- 数（合否にしない） ----
  console.log(`CASE-02 の試し：P2=${p2.patientId} P2'=${p2x.patientId} 作業=${taskId}`)
  const table = formatCounts('CASE-02', counts)
  console.log(table)
  await test.info().attach('case02-counts.md', { body: table, contentType: 'text/markdown' })
}
