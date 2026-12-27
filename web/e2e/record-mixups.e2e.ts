// 記録の画面の取り違えの通し試験（#309。リスクB）。本物のブラウザと手元で起動したアプリで、次の3つを確かめる。
//   HZ-101（NFR-027 の4）：2つのタブで別の患者の受付を開いたままの保存・確定が、もう片方の患者の記録に書かれない
//   HZ-102（NFR-012 の3。前の医師の残ったタブからの保存・確定だけ）：ロックの後に別の医師が認証したとき、残ったタブの操作は、画面の利用者とセッションの利用者が
//     違うので断られ（401 session-user-mismatch。#1287）、前の医師の下書きは変わらず版もできない。別の医師が自分の画面から前の医師の下書きを書こうとした場合の
//     作成者の照らし（403 not-draft-author）は、ここでは確かめない。API の試験（NFR012_3_a_second_physician_…）と、画面の試験（session-user-match.md の SU-19）が受け持つ
//   HZ-104（REQ-320 の5）：確定の応答だけが落ちたとき、同じ requestId・同じ revision での送り直しだけが出て、版は1つのまま
// 記録の書き込みのAPIの形は API の受入テスト（Issue245RecordsAcceptanceTests）が受け持つ。ここでは「画面から出る要求」が守られることを見る。
// 架空の患者だけを使う（カナは毎回ちがう値にする）。画面の大きさは 1366×768（診療所の標準の端末）。
// 医師が1人しか入っていない開発用のデータで「別の医師」を作るため、HZ-102 の試験は管理者の職種の変更の操作（PUT /api/admin/staff/{id}/roles）で
// 架空の看護師（dev-nurse）を一時的に医師の職種にし、試験の最後に必ず看護師に戻す（ほかの試験の担当医の選択肢を変えないため）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import type { Page, Request } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiHeaders, appUrl, loginByScreen, restrictToApp } from './support/devApp.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const response = await page.request.fetch(path, {
    method,
    headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  return { status: response.status(), json: (await response.json()) as Json }
}

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const r = await api(page, method, path, body)
  expect(r.status, `${method} ${path}`).toBeLessThan(400)
  return r.json
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })

function patientBody(name: string, kana: string): Json {
  return { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate: '1975-04-05', sex: 'male', postalCode: null, address: null, phone: null }
}

type Visit = { kana: string; number: string; patientId: string; encounterId: string }

/** 準備（流れの外。API）：医事職員として、架空の患者と、担当医 dev-doctor（架空 医師）の受付を作る。ログイン中の利用者は医事職員。 */
async function prepareVisit(page: Page): Promise<Visit> {
  const kana = uniqueKana()
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await apiOk(page, 'POST', '/api/patients', patientBody('試験 太郎', kana))
  const physician = options.physicians.find((p) => p.displayName === '架空 医師')
  expect(physician, '担当医 dev-doctor が受付の選択肢にない').toBeDefined()
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: patient.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: physician!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  return {
    kana,
    number: String(patient.patientNumber).padStart(7, '0'),
    patientId: String(patient.patientId),
    encounterId: String(encounter.encounterId),
  }
}

/** 受付一覧から、その患者の受付の診察画面を開く（行の上の Enter）。 */
async function openExam(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.kana })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${visit.number}`) })).toBeVisible()
}

async function startExamination(page: Page): Promise<void> {
  await page.getByRole('button', { name: '診察を始める' }).click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
}

const soapLabels = ['S（患者の訴え）', 'O（診察・検査で分かったこと）', 'A（評価）', 'P（計画）'] as const

async function fillSoap(page: Page, texts: readonly [string, string, string, string]): Promise<void> {
  for (let i = 0; i < soapLabels.length; i++) await page.getByLabel(soapLabels[i]!).fill(texts[i]!)
}

/** 保存されていない変更がなくなるまで、保存の操作を押す（自動の保存が先に済んでいれば押さない）。 */
async function saveDraftByScreen(page: Page): Promise<void> {
  const saveButton = page.getByRole('button', { name: '下書きを保存する' })
  await expect(async () => {
    if (await saveButton.isEnabled()) await saveButton.click({ timeout: 1000 })
    await expect(page.locator('.save-state')).toContainText('保存しました', { timeout: 2000 })
  }).toPass({ timeout: 30000 })
  await expect(saveButton).toBeDisabled()
}

/**
 * 残すタブの読み込みを見張り、止めるためのもの。タブを作った直後に呼ぶ。
 * hold：出した API の要求に全部答えが返り、1秒のあいだ新しい要求がなくなるまで待ち、その時点から後の API の要求をサーバーへ送らずに
 *   ためる（pass に合う要求だけは通す）。本文の欄が出た時点では、後に続く読み込みがまだ残っていることがある。読み込みが終わった後も、画面は60秒ごとに自動で読み直す。
 * release：ためた要求をサーバーへ送り、その後の要求は止めない。
 */
async function holdableApiRequests(page: Page): Promise<{ hold: (pass: { method: string; path: RegExp }) => Promise<void>; release: () => void }> {
  const pending = new Set<Request>()
  let lastChange = Date.now()
  let held: Promise<void> | undefined
  let passing: { method: string; path: RegExp } | undefined
  let release: () => void = () => undefined
  await page.route((url) => url.pathname.startsWith('/api/'), async (route) => {
    const request = route.request()
    const passes = passing !== undefined && request.method() === passing.method && passing.path.test(new URL(request.url()).pathname)
    if (!passes) await held
    await route.fallback().catch(() => undefined) // 画面が終わって、要求が取り消された後
  })
  const track = (request: Request, done: boolean) => {
    if (!new URL(request.url()).pathname.startsWith('/api/')) return
    if (done) pending.delete(request)
    else pending.add(request)
    lastChange = Date.now()
  }
  page.on('request', (r) => track(r, false))
  page.on('requestfinished', (r) => track(r, true))
  page.on('requestfailed', (r) => track(r, true))
  const hold = async (pass: { method: string; path: RegExp }) => {
    passing = pass
    // 「終わった」と判定したその場で止め始める（判定と止めの間に、自動の読み直しが入らないように）。
    const holdIfIdle = () => {
      if (pending.size > 0 || Date.now() - lastChange < 1000) return false
      held = new Promise((resolve) => {
        release = resolve
      })
      return true
    }
    await expect.poll(holdIfIdle, { message: 'タブの読み込みが終わらない', timeout: 30000 }).toBe(true)
  }
  return {
    hold,
    release: () => {
      held = undefined
      release()
    },
  }
}

async function expectReadOnly(page: Page): Promise<void> {
  for (const label of soapLabels) await expect(page.getByLabel(label)).toHaveAttribute('readonly', '')
  await expect(page.getByRole('button', { name: '下書きを保存する' })).toBeDisabled()
  await expect(page.getByRole('button', { name: '内容を確かめて確定する' })).toBeDisabled()
}

interface RecordsView {
  finalizedVersions: { recordId: string; versionNumber: number; versionId: string; subjective: string }[]
  myDrafts: { recordId: string; revision: number; subjective: string }[]
  otherDrafts: { recordId: string }[]
}

async function recordsOf(page: Page, encounterId: string): Promise<RecordsView> {
  return (await apiOk(page, 'GET', `/api/encounters/${encounterId}/records`)) as unknown as RecordsView
}

async function statusOf(page: Page, encounterId: string): Promise<string> {
  return String((await apiOk(page, 'GET', `/api/encounters/${encounterId}`)).status)
}

/** 保存・確定の要求の本文の患者と受付を、別のもの（もう片方のタブの患者・受付）に書き換える。古い画面・取り違えた画面のまねをする。 */
async function rewriteBodyTo(page: Page, urlPattern: string, method: string, other: Visit): Promise<void> {
  await page.route(urlPattern, async (route) => {
    if (route.request().method() !== method) return route.fallback()
    const body = route.request().postDataJSON() as Json
    await route.continue({ postData: JSON.stringify({ ...body, patientId: other.patientId, encounterId: other.encounterId }) })
  })
}

test('NFR-027 の4・HZ-101：2つのタブで別の患者の受付を開き、片方で保存・確定しても、もう片方の患者の記録に書かれず、開いていない受付は確定されない', async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const a = await prepareVisit(page)
  const b = await prepareVisit(page)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  // タブ1で患者Aの診察、タブ2で患者Bの診察を開く（同じ利用者・同じ Cookie の2つのタブ）。
  await openExam(page, a)
  await startExamination(page)
  const tab2 = await page.context().newPage()
  await tab2.goto('/')
  await openExam(tab2, b)
  await startExamination(tab2)
  await expect(tab2.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${b.number}`) })).toBeVisible()

  // ① タブ1の保存の要求が、患者Bの患者・受付を名指ししてしまう（古い画面のまね）：サーバーが断り、画面は読むだけになる。
  await rewriteBodyTo(page, '**/api/records/*/draft', 'PUT', b)
  // 欄を離れると保存の要求が出る。最初の欄で断られて読むだけになるので、書くのは1欄だけ。
  await page.getByLabel('S（患者の訴え）').fill('A宛の訴え：A')
  await page.getByLabel('S（患者の訴え）').blur()
  await expect(page.getByText(/この画面は、開いている患者・受付と合いません。保存していません/)).toBeVisible()
  await expectReadOnly(page)
  // 入力は消えず（読むだけで残る）、どちらの患者の記録にも書かれていない。
  await expect(page.getByLabel('S（患者の訴え）')).toHaveValue('A宛の訴え：A')
  for (const visit of [a, b]) {
    const records = await recordsOf(page, visit.encounterId)
    expect(records.finalizedVersions).toHaveLength(0)
    for (const d of records.myDrafts) expect(d.subjective).toBe('')
    expect(await statusOf(page, visit.encounterId)).toBe('in_examination')
  }
  // 自動の保存も止まっている：3秒より長く待っても、要求は増えず、どちらの記録にも書かれない。
  await page.waitForTimeout(4000)
  expect((await recordsOf(page, b.encounterId)).myDrafts.every((d) => d.subjective === '')).toBe(true)
  await page.unroute('**/api/records/*/draft')

  // ② 読み直して、今度は保存を正しく行い、確定の要求だけが患者Bを名指しする：確定されない（A もBも）。
  await page.reload()
  await openExam(page, a)
  await fillSoap(page, ['Aの訴え：数日前からのだるさ', 'Aの所見：特記なし', 'Aの評価：経過をみる', 'Aの計画：1週間後に再診'])
  await saveDraftByScreen(page)
  await rewriteBodyTo(page, '**/api/records/*/finalize', 'POST', b)
  await page.getByRole('button', { name: '内容を確かめて確定する' }).click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await expect(dialog).toContainText(`患者ID ${a.number}`)
  await dialog.getByRole('button', { name: '確定する' }).click()
  await expect(page.getByText(/この画面は、開いている患者・受付と合いません。保存していません/)).toBeVisible()
  await expect(dialog).toBeHidden()
  for (const visit of [a, b]) {
    expect((await recordsOf(page, visit.encounterId)).finalizedVersions).toHaveLength(0)
    expect(await statusOf(page, visit.encounterId)).toBe('in_examination')
  }
  await page.unroute('**/api/records/*/finalize')

  // ③ 正しい要求で、タブ1が患者Aの記録を確定する。患者Bの記録は書かれず、確定もされない。
  await page.reload()
  await openExam(page, a)
  await expect(page.getByLabel('S（患者の訴え）')).toHaveValue('Aの訴え：数日前からのだるさ')
  await page.getByRole('button', { name: '内容を確かめて確定する' }).click()
  await page.getByRole('dialog', { name: '記録を確定する' }).getByRole('button', { name: '確定する' }).click()
  await expect(page.getByText(/記録：確定（確定：/)).toBeVisible()
  const recordsA = await recordsOf(page, a.encounterId)
  expect(recordsA.finalizedVersions).toHaveLength(1)
  expect(recordsA.finalizedVersions[0]!.subjective).toBe('Aの訴え：数日前からのだるさ')
  expect(await statusOf(page, a.encounterId)).toBe('examination_finished')
  const recordsB = await recordsOf(page, b.encounterId)
  expect(recordsB.finalizedVersions).toHaveLength(0)
  expect(recordsB.myDrafts.every((d) => d.subjective === '')).toBe(true)
  expect(await statusOf(page, b.encounterId)).toBe('in_examination')
  // タブ2（患者Bの画面）は、Aの内容を持たず、確定した記録もない。
  await tab2.reload()
  await openExam(tab2, b)
  await expect(tab2.getByRole('region', { name: 'この受付の確定した記録' }).getByText('まだありません。', { exact: true })).toBeVisible()
  await expect(tab2.getByText('Aの訴え')).toHaveCount(0)
  await expect(tab2.getByText('診察終了', { exact: true })).toHaveCount(0)
})

test('NFR-012 の3・HZ-102（前の医師の残ったタブからの操作だけ。作成者の照らし 403 not-draft-author は API の試験と SU-19）：医師Aが下書きを書いたままロックし、医師Bが認証した後は、残っていたAのタブの保存・確定が断られ（401 session-user-mismatch）、ログイン画面で終わり、Aの下書きは変わらず版もできない', async ({ page, browser }) => {
  test.setTimeout(360000)
  await page.goto('/')

  // 準備：架空の看護師（dev-nurse）の職員IDを知り、管理者がその職種を一時的に医師にする。
  // 職員IDを知らせる画面・APIがないので、看護師が架空の2人の患者に「同一人物の疑い」の印を付け（看護師に許された操作）、
  // その印の一覧に出る作成者の職員IDを使う。印は架空の患者どうしで、後始末は要らない。
  await loginByScreen(page, 'dev-clerk')
  const first = await apiOk(page, 'POST', '/api/patients', patientBody('試験 職員一', uniqueKana()))
  const second = await apiOk(page, 'POST', '/api/patients', patientBody('試験 職員二', uniqueKana()))
  await logout(page)
  await loginByScreen(page, 'dev-nurse', { exact: true })
  await apiOk(page, 'POST', `/api/patients/${String(first.patientId)}/identity-links`, { otherPatientId: second.patientId, reason: '試験：職員IDを知るための印（#309）' })
  let nurseStaffId: string | undefined
  for (let offset = 0; nurseStaffId === undefined; offset += 100) {
    const links = (await apiOk(page, 'GET', `/api/patients/identity-links?offset=${offset}&limit=100`)) as { items: { createdBy: { staffId: string }; patients: { patientId: string }[] }[]; total: number }
    nurseStaffId = links.items.find((i) => i.patients.some((p) => p.patientId === String(first.patientId)))?.createdBy.staffId
    if (offset + 100 >= links.total) break
  }
  expect(nurseStaffId, '看護師が付けた印が一覧に見つからない').toBeDefined()
  await logout(page)
  // 管理者による職種の変更。試験が途中で止まっても看護師に戻せるよう、後始末は新しいブラウザの文脈（Cookie の別の窓）で行う。
  const changeRoles = async (roles: string[], reason: string) => {
    const context = await browser.newContext({ baseURL: appUrl(), locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
    try {
      await restrictToApp(context)
      const admin = await context.newPage()
      await admin.goto('/')
      await loginByScreen(admin, 'dev-admin')
      // 見ている職種の版番号（履歴の行数と同じ）を添える。開発用の医療機関は兼務を認めているので、管理者が自分で承認した形ですぐ変わる（#84）。
      const path = `/api/admin/staff/${nurseStaffId!}/roles`
      const history = (await apiOk(admin, 'GET', `${path}/history`)) as unknown as unknown[]
      const changed = await apiOk(admin, 'PUT', path, { roles, reason, rolesRevision: history.length })
      expect(changed.rolesRevision, '職種の変更が承認待ちのままになっている').toBe(history.length + 1)
    } finally {
      await context.close()
    }
  }

  await changeRoles(['physician'], '試験：別の医師の役を作る（#309）')
  try {
    await loginByScreen(page, 'dev-clerk')
    const visit = await prepareVisit(page)
    await logout(page)

    // 医師Aは同じ利用者（下書きの作成者）で2回ログインするので、本体の dev-doctor に固定する。
    // 医師A（dev-doctor）：診察を始め、書いて保存する。同じ端末の別のタブにも、同じ画面が開いたまま残っている（共用の端末）。
    await loginByScreen(page, 'dev-doctor', { exact: true })
    await openExam(page, visit)
    await startExamination(page)
    await fillSoap(page, ['Aの訴え：数日前からのだるさ', 'Aの所見：特記なし', 'Aの評価：経過をみる', 'Aの計画：1週間後に再診'])
    await saveDraftByScreen(page)
    const draftOfA = (await recordsOf(page, visit.encounterId)).myDrafts[0]!
    const staleSave = await page.context().newPage()
    const staleSaveRequests = await holdableApiRequests(staleSave)
    await staleSave.goto('/')
    await openExam(staleSave, visit)
    await expect(staleSave.getByLabel('S（患者の訴え）')).toHaveValue('Aの訴え：数日前からのだるさ')
    const staleFinalize = await page.context().newPage()
    const staleFinalizeRequests = await holdableApiRequests(staleFinalize)
    await staleFinalize.goto('/')
    await openExam(staleFinalize, visit)
    await expect(staleFinalize.getByLabel('S（患者の訴え）')).toHaveValue('Aの訴え：数日前からのだるさ')

    // 残すタブの読み込みが終わってからロックし、医師Bのログインが済むまで、残すタブの自動の読み直しも止めておく。
    // ロックからログインまでの間に読みがサーバーへ届くと、403・401 になってそのタブがログイン画面になり、下の①②の操作ができない（#714）。
    // 止めるのは、下の①②の応答が返るまで。①の保存と②の確定の要求だけは通す。ほかの要求（自動の読み直し、タブに戻ったときの問い合わせ）が
    // 先に届くと、そこで利用者の違いに気づいてログイン画面になり、確かめたい操作ができない（#1287）。②の確かめの窓は、止める前に開いておく。
    await staleFinalize.getByRole('button', { name: '内容を確かめて確定する' }).click()
    const staleDialog = staleFinalize.getByRole('dialog', { name: '記録を確定する' })
    await expect(staleDialog.getByRole('button', { name: '確定する' })).toBeEnabled()
    await staleSaveRequests.hold({ method: 'PUT', path: /^\/api\/records\/[^/]+\/draft$/ })
    await staleFinalizeRequests.hold({ method: 'POST', path: /^\/api\/records\/[^/]+\/finalize$/ })

    // ロック → 別の利用者でログインする → 医師B（dev-nurse。今は医師の職種）が認証する。
    // 帯1の［ロック］（手動のロック）。別のタブ（上の2つ）は、ロックを知らないまま前の画面が残る（共用の端末で起こりうる）。
    await page.getByRole('banner').getByRole('button', { name: 'ロック' }).click()
    const lockDialog = page.getByRole('dialog', { name: '画面ロック' })
    await expect(lockDialog).toBeVisible()
    await lockDialog.getByRole('button', { name: '別の利用者でログインする' }).click()
    await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
    await loginByScreen(page, 'dev-nurse', { exact: true })
    await expect(page.getByRole('banner')).toContainText('医師')

    // Bが同じ受付の診察画面を開く：Aの下書きは読めず（書いた医師がいることだけ分かる）、Bが書くと別の記録になる。
    await openExam(page, visit)
    await expect(page.getByText(/下書き（未確定）があります。中身は書いた医師だけが見られます/)).toBeVisible()
    await expect(page.getByText('Aの訴え')).toHaveCount(0)
    await expect(page.getByLabel('S（患者の訴え）')).toHaveValue('')
    const recordsForB = await recordsOf(page, visit.encounterId)
    expect(recordsForB.myDrafts).toHaveLength(0)
    expect(recordsForB.otherDrafts.map((d) => d.recordId)).toEqual([draftOfA.recordId])
    expect(JSON.stringify(recordsForB)).not.toContain('Aの訴え')

    // 終わった前の医師のタブ：ログイン画面と「利用者が替わった」の知らせだけで、Aの下書きもBの書き足しも残らない。
    const expectEnded = async (stale: Page) => {
      await expect(stale.getByRole('form', { name: 'ログイン' })).toBeVisible()
      await expect(stale.getByRole('status')).toHaveCount(1)
      await expect(stale.getByRole('status')).toContainText('別のタブで別の利用者がログインし、この画面は終わり、保存していない入力は消えました。')
      await expect(stale.getByLabel('S（患者の訴え）')).toHaveCount(0)
      await expect(stale.locator('body')).not.toContainText(/Aの訴え|Bが書き足した訴え/)
    }

    // ① Aの画面（残っていたタブ）が、今のセッション（B）のまま保存する：画面の利用者（A）と違うので断られ、ログイン画面で終わる。
    const saves: number[] = []
    staleSave.on('response', (r) => {
      if (r.request().method() === 'PUT' && /\/api\/records\/[^/]+\/draft$/.test(new URL(r.url()).pathname)) saves.push(r.status())
    })
    await staleSave.getByLabel('S（患者の訴え）').fill('Bが書き足した訴え')
    await staleSave.getByLabel('S（患者の訴え）').blur()
    await expectEnded(staleSave)
    expect(saves).toEqual([401])
    staleSaveRequests.release()

    // ② 別の残っていたタブで、確定する：同じく断られ、版はできず、ログイン画面で終わる。
    const finalizes: number[] = []
    staleFinalize.on('response', (r) => {
      if (r.request().method() === 'POST' && /\/api\/records\/[^/]+\/finalize$/.test(new URL(r.url()).pathname)) finalizes.push(r.status())
    })
    await staleDialog.getByRole('button', { name: '確定する' }).click()
    await expectEnded(staleFinalize)
    expect(finalizes).toEqual([401])
    staleFinalizeRequests.release()
    // Bのタブは、そのまま使える（Bのセッションは終わっていない）。
    await expect(page.getByRole('form', { name: 'ログイン' })).toHaveCount(0)

    // Aの下書きは変わらず、版はできず、受付は診察中のまま（Bの側から見ても、Aの側から見ても）。
    expect((await recordsOf(page, visit.encounterId)).finalizedVersions).toHaveLength(0)
    expect(await statusOf(page, visit.encounterId)).toBe('in_examination')
    await staleSave.close()
    await staleFinalize.close()
    await logout(page)
    await loginByScreen(page, 'dev-doctor', { exact: true })
    const recordsForA = await recordsOf(page, visit.encounterId)
    expect(recordsForA.finalizedVersions).toHaveLength(0)
    expect(recordsForA.myDrafts).toHaveLength(1)
    expect(recordsForA.myDrafts[0]!.recordId).toBe(draftOfA.recordId)
    expect(recordsForA.myDrafts[0]!.revision).toBe(draftOfA.revision)
    expect(recordsForA.myDrafts[0]!.subjective).toBe('Aの訴え：数日前からのだるさ')
    await logout(page)
  } finally {
    // 試験の後始末：必ず看護師に戻す。
    await changeRoles(['nurse'], '試験の後始末：看護師に戻す（#309）')
  }
})

test('REQ-320 の5・HZ-104：確定の要求がサーバーに届いて応答だけ落ちたとき、同じ requestId・同じ revision での送り直しだけが出て、送り直しても版は1つのまま', async ({ page }) => {
  test.setTimeout(240000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await openExam(page, visit)
  await startExamination(page)
  await fillSoap(page, ['架空の訴え：数日前からのだるさ', '架空の所見：特記なし', '架空の評価：経過をみる', '架空の計画：1週間後に再診'])
  await saveDraftByScreen(page)
  const saved = (await recordsOf(page, visit.encounterId)).myDrafts[0]!

  // 確定の要求は、サーバーに届けて応答だけ落とす（billing.e2e.ts の送信と同じ形）。画面が出した要求の本文を覚える。
  const finalizeUrl = `**/api/records/${saved.recordId}/finalize`
  const sent: Json[] = []
  page.on('request', (r) => {
    if (r.method() === 'POST' && new URL(r.url()).pathname === `/api/records/${saved.recordId}/finalize`) sent.push(r.postDataJSON() as Json)
  })
  await page.route(finalizeUrl, async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    const response = await route.fetch()
    expect(response.status()).toBe(200) // サーバーでは確定している（COMMIT の後に接続が切れた状態）
    await route.abort('connectionreset')
  })
  await page.getByRole('button', { name: '内容を確かめて確定する' }).click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await dialog.getByRole('button', { name: '確定する' }).click()
  await expect(dialog).toContainText('確定できたかどうか確かめられませんでした')
  // 出るのは同じ内容で送り直す操作だけ：新しく確定する操作はなく、書き換えもできない。
  await expect(dialog.getByRole('button', { name: '確定されたか確かめる' })).toBeVisible()
  await expect(dialog.getByRole('button', { name: '確定する', exact: true })).toHaveCount(0)
  expect(sent).toHaveLength(1)
  // サーバーでは確定していて、版は1つ。
  expect((await recordsOf(page, visit.encounterId)).finalizedVersions).toHaveLength(1)
  const firstVersion = (await recordsOf(page, visit.encounterId)).finalizedVersions[0]!

  // 画面を「やめる」で閉じても、4欄は読むだけのまま、送り直す操作だけが出る。
  await dialog.getByRole('button', { name: 'やめる' }).click()
  await expect(dialog).toBeHidden()
  await expectReadOnly(page)
  await expect(page.getByRole('button', { name: '確定されたか確かめる' })).toBeVisible()
  await expect(page.getByRole('button', { name: '内容を確かめて確定する' })).toBeDisabled()

  // 通信が戻ってから確かめ直す：同じ requestId・同じ revision で送られ、サーバーは同じ版を返す（版は増えない）。
  await page.unroute(finalizeUrl)
  const retry = page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === `/api/records/${saved.recordId}/finalize`)
  await page.getByRole('button', { name: '確定されたか確かめる' }).click()
  await page.getByRole('dialog', { name: '記録を確定する' }).getByRole('button', { name: '確定されたか確かめる' }).click()
  const answer = await retry
  expect(answer.status()).toBe(200)
  expect(((await answer.json()) as Json).versionId).toBe(firstVersion.versionId)
  expect(sent).toHaveLength(2)
  expect(sent[1]!.requestId).toBe(sent[0]!.requestId)
  expect(sent[1]!.expectedRevision).toBe(sent[0]!.expectedRevision)
  expect(sent[0]!.expectedRevision).toBe(saved.revision)
  await expect(page.getByText(/記録：確定（確定：/)).toBeVisible()
  await expect(page.getByText('診察終了', { exact: true }).first()).toBeVisible()
  const after = await recordsOf(page, visit.encounterId)
  expect(after.finalizedVersions).toHaveLength(1)
  expect(after.finalizedVersions[0]!.versionNumber).toBe(1)
  expect(after.finalizedVersions[0]!.versionId).toBe(firstVersion.versionId)
  expect(after.myDrafts).toHaveLength(0)
})
