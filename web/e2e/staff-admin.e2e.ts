// #84 実装G1（職員の管理の画面 SM1〜SM5。リスクA）の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は docs/specs/staff-administration.md 20節。20.14 の確かめの表のうち「通し試験」の項目（G1 に当たるもの）：
//   - 決まった応答で見え方を測る：SM-V1（5つの窓）・SM-V12（一覧）
//   - 本物のサーバー：SM-V3・V6・V7・V13・V14・V16、管理者2人の流れで SM-V2・V4（代表の4つ）・V15（資格情報の順2通り）・V19（requester_changed）
// ほかの状態は画面の試験（web/src/staff/*.acceptance.test.tsx）と API の試験（tests/Zero.Api.Tests/Access/Issue84*.cs）。
// 開発用の種の管理者は dev-admin の1人で、申請と承認は同じ人が行える。DB は全部の通し試験で分け合うので、作った職員は終わりに必ず無効にする
// （2人目の管理者が残ると、ほかの試験で守る変更が別の管理者の承認待ちになる）。職員はすべて架空。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e staff-admin
import { createHmac } from 'node:crypto'
import type { Browser, Locator, Page } from '@playwright/test'
import { appUrl, devTenant, restrictToApp, unlockByScreen, type DevUserId } from './support/devApp.ts'
import { api, apiOk, band, button, expectText, main, nav, staffPage, suffix, type Json, type Staff } from './support/nutrition.ts'
import { decodeQr, modulesOf, readPng } from './support/qrReader.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

type Row = Json & { staffId: string; userId: string; displayName: string; isMe: boolean; roles: string[]; usageStatus: string; usageRevision: number; rolesRevision: number; usableAdmin: boolean }

// ---- 準備と後片付け（API） ----

const staffRows = async (admin: Page) => (await apiOk(admin, 'GET', '/api/admin/staff')).staff as Row[]
async function rowById(admin: Page, userId: string): Promise<Row> {
  const found = (await staffRows(admin)).filter((s) => s.userId === userId)
  expect(found, `${userId} の数`).toHaveLength(1)
  return found[0]!
}
const newUserId = (kind: string) => `e2e-${kind}-${suffix().toLowerCase()}`
const register = (admin: Page, userId: string, displayName: string, roles: string[]) =>
  apiOk(admin, 'POST', '/api/admin/staff', { userId, displayName, roles, reason: '架空の着任', requestId: crypto.randomUUID() })
const usage = async (admin: Page, userId: string, status: string, reason = '架空の理由') => {
  const s = await rowById(admin, userId)
  return api(admin, 'POST', `/api/admin/staff/${s.staffId}/usage`, { status, reason, usageRevision: s.usageRevision })
}
/** 管理者でない職員を、停止してから無効にする。 */
async function retire(admin: Page, userId: string): Promise<void> {
  const s = (await staffRows(admin)).find((x) => x.userId === userId)
  if (s === undefined || s.usageStatus === 'disabled') return
  if (s.usageStatus === 'active') expect((await usage(admin, userId, 'suspended')).status).toBe(200)
  expect((await usage(admin, userId, 'disabled')).status, `${userId} を無効にできない`).toBe(200)
}
/** 使い終わったら必ず閉じる、職員ごとのブラウザの枠。 */
async function withStaff(browser: Browser, run: (open: (user: DevUserId) => Promise<Page>) => Promise<void>): Promise<void> {
  const opened: Staff[] = []
  try {
    await run(async (user) => {
      const staff = await staffPage(browser, user)
      opened.push(staff)
      return staff.page
    })
  } finally {
    for (const s of opened) await s.close()
  }
}

// ---- 作った職員のログイン（仮のパスワードと、画面・API が出した鍵で） ----

function codeOf(secret: string): string {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'
  let bits = ''
  for (const c of secret.replace(/=+$/, '')) bits += alphabet.indexOf(c).toString(2).padStart(5, '0')
  const key = Buffer.from((bits.match(/.{8}/g) ?? []).map((b) => parseInt(b, 2)))
  const counter = Buffer.alloc(8)
  counter.writeBigInt64BE(BigInt(Math.floor(Date.now() / 30_000)))
  const h = createHmac('sha1', key).update(counter).digest()
  const o = h[h.length - 1]! & 15
  return String((h.readUInt32BE(o) & 0x7fffffff) % 1_000_000).padStart(6, '0')
}
const lastStep = new Map<string, number>()
/** 新しいブラウザの枠でログインする。password が仮のものなら next を渡し、自分のパスワードに変えて業務画面まで進む。 */
async function loginAs(browser: Browser, who: { userId: string; password: string; secret: string; next?: string }): Promise<Staff> {
  // 同じ30秒の刻みのコードは2回使えない。
  while (lastStep.get(who.userId) === Math.floor(Date.now() / 30_000)) await new Promise((r) => setTimeout(r, 500))
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  context.setDefaultTimeout(20_000)
  const page = await context.newPage()
  await page.goto('/')
  const form = page.getByRole('form', { name: 'ログイン' })
  await form.getByLabel('医療機関コード').fill(devTenant)
  await form.getByLabel('利用者ID').fill(who.userId)
  await form.getByLabel('パスワード').fill(who.password)
  await form.getByLabel('ワンタイムコード').fill(codeOf(who.secret))
  lastStep.set(who.userId, Math.floor(Date.now() / 30_000))
  await button(form, 'ログイン').click()
  if (who.next !== undefined) {
    const change = page.getByRole('form', { name: 'パスワードの変更' })
    await change.getByLabel(/^いまのパスワード/).fill(who.password)
    await change.getByLabel(/^新しいパスワード/).fill(who.next)
    await button(change, '変更する').click()
  }
  await expect(page.getByRole('banner')).toBeVisible()
  return { page, close: () => context.close() }
}

// ---- 画面の操作 ----

const heading = (page: Page, name: string | RegExp) => page.getByRole('heading', { level: 1, name })
async function openList(admin: Page): Promise<void> {
  await nav(admin).getByRole('button', { name: '職員の管理', exact: true }).click()
  await expect(heading(admin, '職員の管理')).toBeVisible()
}
async function openChanges(admin: Page): Promise<void> {
  await nav(admin).getByRole('button', { name: /^申請（/ }).click()
  await expect(heading(admin, '申請')).toBeVisible()
}
const line = (page: Page, text: string) => main(page).getByRole('row').filter({ hasText: text })
async function select(admin: Page, userId: string): Promise<void> {
  await button(main(admin), /^すべて（/).click()
  await line(admin, userId).click()
  await expect(band(admin)).toContainText(userId)
}
async function openStaff(admin: Page, userId: string): Promise<void> {
  await openList(admin)
  await select(admin, userId)
  await button(band(admin), '職員を開く').click()
  await expect(heading(admin, /^職員：/)).toBeVisible()
  await expect(main(admin)).toContainText(userId)
}
const card = (page: Page, name: string) => main(page).getByRole('region', { name, exact: true })
const step = (page: Page, name: string) => card(page, '最初のログインまで').getByRole('row').filter({ hasText: name })
const dialog = (page: Page, name?: string) => page.getByRole('dialog', name === undefined ? {} : { name })
const reason = (where: Locator) => where.getByRole('textbox', { name: /^理由/ })
const role = (where: Locator, name: string) => where.getByRole('checkbox', { name: new RegExp(`^${name}`) })
const noText = async (page: Page, text: string) => expect((await page.locator('body').innerText()).replace(/\s/g, '')).not.toContain(text.replace(/\s/g, ''))

// ---- SM-V1・SM-V12：決まった応答で、送らずに見えるもの ----

const longName = '架空　長名前左衛門尉子孫太郎兵衛之助右衛門佐渡守春日之丞権兵衛宗右衛門弥次郎左近'
const longId = `ck-${'nagai-riyousha-id.'.repeat(4)}`.slice(0, 64)
const longRoles = ['physician', 'nurse', 'clerk']
const fixed = (n: number, userId: string, displayName: string, roles: string[], over: Json = {}): Row => ({
  staffId: `00000000-0000-4000-8000-0000000000${String(n).padStart(2, '0')}`, userId, displayName, isMe: false, roles, rolesRevision: 1, permissions: [], usageStatus: 'active', usageRevision: 0,
  lastLoginAt: '2026-12-25T00:15:00+00:00', registeredAt: '2026-04-01T00:00:00+00:00', registeredBy: null, sharedUserIdSuspected: false, usableAdmin: roles.includes('admin'), countedAdmin: roles.includes('admin'),
  session: { state: 'none', lastActivityAt: null },
  credentials: { status: 'active', temporaryUntil: null, hasSecondFactor: true, lockedUntil: null, passwordIssued: null, secondFactorIssued: null },
  credentialActions: { resetPassword: 'ok', enrolSecondFactor: 'ok' }, pendingChanges: [], lastRolesRequest: null, ownPendingRequests: 0, ...over,
})
const me = fixed(1, 'dev-admin', '架空 管理者', ['admin'], { isMe: true, credentialActions: { resetPassword: 'self_target', enrolSecondFactor: 'self_target' } })
const longStaff = (over: Json = {}) => fixed(2, longId, longName, longRoles, { session: { state: 'active', lastActivityAt: '2026-12-25T23:50:00+00:00' }, ...over })
const sameName = fixed(3, 'ck-onaji', longName, ['clerk'])
const other = fixed(4, 'mamoru', '架空 守', ['admin'])
const listOf = (staff: Row[], approval = { guarded: 'other_admin', normal: 'other_admin' }) => ({ asOf: '2026-12-25T23:52:00+00:00', tenantCode: devTenant, tenantName: '架空内科', selfApproval: false, approversAvailable: 1, approval, staff })
/** 職員の管理の読みを決まった中身にし、書き込みは届かない（結果が分からない）ようにする。 */
async function serveFixed(admin: Page, staff: Row[], changes: Json[] = []): Promise<void> {
  await admin.unrouteAll({ behavior: 'ignoreErrors' })
  await admin.route('**/api/admin/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (route.request().method() !== 'GET') return route.abort('connectionreset')
    if (path === '/api/admin/staff') return route.fulfill({ json: listOf(staff) })
    if (path === '/api/admin/staff-changes') return route.fulfill({ json: { changes, selfApproval: false } })
    if (/\/staff-changes\/[^/]+$/.test(path)) return route.fulfill({ json: changes[0] })
    if (path.endsWith('/usage/history')) return route.fulfill({ json: { changes: [] } })
    if (path.endsWith('/roles/history')) return route.fulfill({ json: [] })
    return route.fallback()
  })
}
/** 枠の4つ・押せない理由・実行のボタンが、窓を送らずに全部見える。 */
async function seenAll(at: string, box: Locator, usageText: string, action: string, why: string | null): Promise<void> {
  const frame = box.getByRole('region', { name: '対象の職員' })
  for (const text of [longName, longId, '医師', '看護師', '医事職員', usageText]) expect.soft(await unseen(frame, text), `${at}枠の「${text.slice(0, 12)}」の全部が見えない`).toBeNull()
  expect.soft(await hiddenBecause(button(box, action)), `${at}［${action}］の全部が見えない`).toBeNull()
  if (why !== null) expect.soft(await unseen(box, why), `${at}「${why}」の全部が見えない`).toBeNull()
}

test('SM-V1（1366×660。氏名40字・利用者ID64字・職種3つ、同じ氏名の人が1人。停止・無効・職種・承認・却下の窓）：開いた直後と「結果が分からない」の後に、対象の4項目・押せない理由・実行のボタンが、送らずに見える', async ({ browser }) => {
  test.setTimeout(180_000)
  expect([[...longName].length, longId.length]).toEqual([40, 64])
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    await admin.setViewportSize({ width: 1366, height: 660 })
    const change = (kind: string): Json => {
      const target = { staffId: longStaff().staffId, userId: longId, displayName: longName, roles: longRoles, usageStatus: 'active' }
      const value = { roles: longRoles, usageStatus: null, selfApproval: null, settingValue: null }
      return {
        id: '00000000-0000-4000-8000-0000000000aa', kind, status: 'pending', reason: '架空の長い理由です。'.repeat(50), requestedAt: '2026-12-25T23:40:00+00:00', expiresAt: '2027-01-01T23:40:00+00:00',
        requester: { staffId: other.staffId, userId: 'mamoru', displayName: '架空 守', roles: ['admin'], usageStatus: 'active' }, target, targetIsMe: false, settingKey: null, before: value, after: { ...value, roles: [...longRoles, 'admin'] },
        decision: null, targetLastUsageChange: null, approveBlockedBy: null, canApprove: true, canReject: true, canWithdraw: false, selfApproval: false,
      }
    }

    // 停止（一覧の帯から）
    await serveFixed(admin, [me, longStaff(), sameName, other])
    await openList(admin)
    await select(admin, longId)
    await button(band(admin), '利用を停止する').click()
    let box = dialog(admin)
    await expect(box).toContainText('同じ氏名の職員がほかに1人います')
    await seenAll('停止・開いた直後：', box, '有効', '利用を停止する', '理由を入れると［利用を停止する］を押せます。')
    await reason(box).fill('確認のため')
    await button(box, '利用を停止する').click()
    await expect(box).toContainText('確かめられませんでした')
    await seenAll('停止・結果が分からない後：', box, '有効', '利用を停止する', '停止できたか、確かめられませんでした。')

    // 無効（停止中の人。職員の画面から）
    await serveFixed(admin, [me, longStaff({ usageStatus: 'suspended', usageRevision: 1, session: { state: 'none', lastActivityAt: null } }), sameName, other])
    await admin.reload()
    await openStaff(admin, longId)
    await button(card(admin, '利用'), '無効にする').click()
    box = dialog(admin)
    await expect(box).toContainText('次のことは、本人にしかできません。')
    await seenAll('無効・開いた直後：', box, '利用停止中', '無効にする', '理由を入れると［無効にする］を押せます。')
    await reason(box).fill('退職')
    await box.getByRole('checkbox', { name: /残っていないことを確かめた/ }).check()
    await button(box, '無効にする').click()
    await expect(box).toContainText('確かめられませんでした')
    await seenAll('無効・結果が分からない後：', box, '利用停止中', '無効にする', '確かめられませんでした。')

    // 職種（職員の画面から）
    await serveFixed(admin, [me, longStaff(), sameName, other])
    await admin.reload()
    await openStaff(admin, longId)
    await button(card(admin, '職種'), '職種を変える').click()
    box = dialog(admin)
    await role(box, '管理者').check()
    await seenAll('職種・開いた直後：', box, '有効', '申請を出す', '理由を入れると［申請を出す］を押せます。')
    await reason(box).fill('架空の理由')
    await button(box, '申請を出す').click()
    await expect(box).toContainText('確かめられませんでした')
    await seenAll('職種・結果が分からない後：', box, '有効', '申請を出す', '確かめられませんでした。')

    // 承認と却下（申請の一覧から）
    for (const [openName, action, kind] of [['内容を確かめて承認する', '承認する', 'disable'], ['内容を確かめて承認する', '承認する', 'roles'], ['却下する', '却下する', 'roles']] as const) {
      const at = `${action}（${kind}）・`
      await serveFixed(admin, [me, longStaff(), sameName, other], [change(kind)])
      await admin.reload()
      await openChanges(admin)
      await line(admin, longId).click()
      await button(band(admin), openName).click()
      box = dialog(admin)
      await seenAll(`${at}開いた直後：`, box, '有効', action, null)
      if (action === '却下する') await reason(box).fill('架空の理由')
      if (kind === 'disable') await box.getByRole('checkbox', { name: /残っていないことを確かめた/ }).check()
      await button(box, action).click()
      await expect(box).toContainText('まだ決まっていません。')
      await seenAll(`${at}結果が分からない後：`, box, '有効', action, 'まだ決まっていません。')
    }
  })
})

test('SM-V12（1366×660 と 768。長い職員・印が2つの行・選んだ行がある）：一覧が横にはみ出さず、氏名と利用者ID の全部が見える。660 で6行以上見える', async ({ browser }) => {
  test.setTimeout(120_000)
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    const marks = { sharedUserIdSuspected: true, credentials: { status: 'active', temporaryUntil: null, hasSecondFactor: true, lockedUntil: '2026-12-26T00:07:00+00:00', passwordIssued: null, secondFactorIssued: null } }
    const nurses = Array.from({ length: 8 }, (_, i) => fixed(10 + i, `ns-kakuu${i}`, `架空 看護${i}`, ['nurse']))
    await serveFixed(admin, [me, longStaff(marks), sameName, other, ...nurses])
    for (const height of [660, 768]) {
      const at = `1366×${height}：`
      await admin.setViewportSize({ width: 1366, height })
      await admin.reload()
      await openList(admin)
      await line(admin, longId).click()
      await expect(band(admin)).toContainText(longId)
      const row = line(admin, longId)
      for (const text of [longName, longId, 'ロック中（09:07', '共用に見える利用者ID', '医師・看護師・医事職員']) expect.soft(await unseen(row, text), `${at}行の「${text.slice(0, 12)}」の全部が見えない`).toBeNull()
      expect.soft(await hiddenBecause(button(band(admin), '利用を停止する')), `${at}帯の［利用を停止する］の全部が見えない`).toBeNull()
      const wider = await main(admin).evaluate((el) => {
        const found: string[] = []
        for (let n: Element | null = el.querySelector('table'); n !== null; n = n.parentElement) if (n.scrollWidth > n.clientWidth + 1 && n.clientWidth > 0) found.push(`${n.tagName} ${n.scrollWidth} > ${n.clientWidth}`)
        return found
      })
      expect.soft(wider, `${at}横にはみ出している`).toEqual([])
      let seen = 0
      for (const s of [longStaff(), sameName, other, ...nurses]) if ((await unseen(line(admin, s.userId), s.userId)) === null && (await unseen(line(admin, s.userId), s.displayName)) === null) seen++
      expect.soft(seen, `${at}氏名と利用者ID の全部が見えている行の数`).toBeGreaterThanOrEqual(6)
    }
  })
})

// ---- 本物のサーバー（管理者1人） ----

test('SM-V13：医師・看護師・管理栄養士・医事職員の画面の左の列に職員の管理の項目が出ず、口を直接呼ぶと 403', async ({ browser }) => {
  test.setTimeout(240_000)
  await withStaff(browser, async (open) => {
    for (const user of ['dev-doctor', 'dev-nurse', 'dev-dietitian', 'dev-clerk'] as const) {
      const page = await open(user)
      await expect(nav(page).getByRole('button').first()).toBeVisible()
      await expect(nav(page).getByRole('button', { name: /職員の管理|^申請（|管理者権限の一覧/ })).toHaveCount(0)
      const id = crypto.randomUUID()
      for (const [method, path, body] of [
        ['GET', '/api/admin/staff', undefined], ['GET', '/api/admin/staff/export', undefined], ['GET', '/api/admin/staff-changes', undefined], ['GET', '/api/admin/privileges', undefined], ['GET', '/api/admin/privileges/export', undefined],
        ['POST', '/api/admin/staff', { userId: 'e2e-damedesu', displayName: '架空 駄目', roles: ['admin'], reason: '架空', requestId: id }],
        ['PUT', `/api/admin/staff/${id}/roles`, { roles: ['admin'], reason: '架空', rolesRevision: 0 }], ['POST', `/api/admin/staff/${id}/usage`, { status: 'suspended', reason: '架空', usageRevision: 0 }],
        ['POST', `/api/admin/staff-changes/${id}/approve`, undefined], ['PUT', '/api/admin/approval-policy', { selfApproval: true, reason: '架空', revision: 0 }],
        ['POST', '/api/admin/users/dev-admin/password-reset', { identityVerificationMethod: '架空' }], ['PUT', '/api/auth/second-factor/dev-admin', { identityVerificationMethod: '架空' }], ['POST', '/api/admin/users/dev-admin/unlock', undefined],
      ] as const) expect.soft((await api(page, method, path, body)).status, `${user} ${method} ${path}`).toBe(403)
    }
  })
})

test('SM-V3・SM-V16・SM-V14：同じ氏名の2人の下の人だけが止まる。別のタブで停止して解除した人は、古い画面から止まらない。2度押し（150ms）で別の操作に当たらない', async ({ browser }) => {
  test.setTimeout(240_000)
  const name = `架空 同名${suffix()}`
  const base = newUserId('same')
  const [upper, lower, early] = [`${base}-m`, `${base}-z`, `${base}-a`]
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    try {
      await register(admin, upper, name, ['clerk'])
      await register(admin, lower, name, ['clerk'])

      await test.step('SM-V3：窓を開いたまま、一覧の読み直しで行の順が変わる', async () => {
        await openList(admin)
        await select(admin, lower)
        await button(band(admin), '利用を停止する').click()
        const box = dialog(admin)
        await expect(box.getByRole('region', { name: '対象の職員' })).toContainText(lower)
        await register(admin, early, name, ['clerk']) // 上に同じ氏名の人が増える
        await reason(box).fill('確認のため')
        const sent = admin.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/usage'))
        const wanted = (await rowById(admin, lower)).staffId
        // SM-V14：同じ場所を150ms の間隔で2回押す
        const at = (await button(box, '利用を停止する').boundingBox())!
        await admin.mouse.click(at.x + at.width / 2, at.y + at.height / 2)
        await admin.waitForTimeout(150)
        await admin.mouse.click(at.x + at.width / 2, at.y + at.height / 2)
        expect(new URL((await sent).url()).pathname).toBe(`/api/admin/staff/${wanted}/usage`)
        await expectText(admin, `${name}（${lower}）さんの利用を停止しました`)
        await expect(dialog(admin), '2回目の押しで別の窓が開いた').toHaveCount(0)
        const rows = await staffRows(admin)
        expect([upper, lower, early].map((id) => rows.find((s) => s.userId === id)!.usageStatus)).toEqual(['active', 'suspended', 'active'])
        expect(rows.find((s) => s.userId === lower)!.usageRevision, '止まったのは1回').toBe(1)
        expect(await admin.evaluate(() => document.activeElement?.tagName), 'フォーカスが body に落ちた').not.toBe('BODY')
      })

      await test.step('SM-V14：続けて停止を解除する。ボタンの端の点で2回押しても、また止まらない', async () => {
        await expect(band(admin)).toContainText(lower)
        await button(band(admin), '停止を解除する').click()
        await reason(dialog(admin)).fill('確かめが済んだ')
        const at = (await button(dialog(admin), '停止を解除する').boundingBox())!
        await admin.mouse.click(at.x + at.width - 4, at.y + at.height / 2)
        await admin.waitForTimeout(150)
        await admin.mouse.click(at.x + at.width - 4, at.y + at.height / 2)
        await expect.poll(async () => (await rowById(admin, lower)).usageStatus).toBe('active')
        await admin.waitForTimeout(500)
        expect((await rowById(admin, lower)).usageRevision).toBe(2)
        await expect(dialog(admin)).toHaveCount(0)
        expect(await admin.evaluate(() => document.activeElement?.tagName)).not.toBe('BODY')
      })

      await test.step('SM-V16：タブ1で一覧を開く → タブ2で停止・解除 → タブ1で［利用を停止する］', async () => {
        await openList(admin)
        await select(admin, upper)
        const second = await admin.context().newPage()
        await second.goto('/')
        await openList(second)
        for (const action of ['利用を停止する', '停止を解除する']) {
          await select(second, upper)
          await button(band(second), action).click()
          await reason(dialog(second)).fill('別のタブの理由')
          await button(dialog(second), action).click()
          await expect(dialog(second)).toHaveCount(0)
          await expect.poll(async () => (await rowById(admin, upper)).usageStatus).toBe(action === '利用を停止する' ? 'suspended' : 'active')
        }
        await second.close()
        await button(band(admin), '利用を停止する').click()
        const box = dialog(admin)
        await reason(box).fill('タブ1の理由')
        await button(box, '利用を停止する').click()
        await expectText(admin, 'あなたが別の画面で先に変更しました（', '：利用停止中 → 有効。今の操作は行っていません。理由の入力は残っています。今の内容を確かめてください。')
        await noText(admin, `${name}（${upper}）さんの利用を停止しました`)
        await expect(reason(box)).toHaveValue('タブ1の理由')
        expect(await rowById(admin, upper)).toMatchObject({ usageStatus: 'active', usageRevision: 2 })
      })
    } finally {
      for (const id of [upper, lower, early]) await retire(admin, id)
    }
  })
})

test('SM-V6・SM-V7：仮のパスワードと鍵が、閉じた後・ロックの後・戻るボタンの後に画面のどこにもなく、保存領域に入らない。写しても空白が入らない。QR コードが読めて、鍵と同じ秘密を指す（1366×768）', async ({ browser }) => {
  test.setTimeout(240_000)
  const userId = newUserId('dr')
  const name = `架空 鍵子${suffix()}`
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    const everywhere = () =>
      admin.evaluate(() => [document.documentElement.outerHTML, document.body.innerText, document.body.textContent, JSON.stringify({ ...localStorage }), JSON.stringify({ ...sessionStorage }), JSON.stringify(history.state), location.href].join('\n').replace(/\s/g, ''))
    const gone = async (secret: string, when: string) => expect(await everywhere(), `${when}に値が残っている`).not.toContain(secret)
    try {
      await register(admin, userId, name, ['physician'])
      await openStaff(admin, userId)
      let password = ''
      const issue = async (action: string, title: string): Promise<{ box: Locator; json: Json }> => {
        await button(card(admin, 'ログインに使うもの'), action).click()
        const ask = dialog(admin)
        await expect(ask.getByRole('region', { name: '対象の職員' })).toContainText(userId)
        await ask.getByRole('textbox', { name: /^本人確認の方法/ }).fill('本人が目の前にいて、顔を知っている')
        const answered = admin.waitForResponse((r) => r.request().method() !== 'GET' && /password-reset$|\/second-factor\//.test(new URL(r.url()).pathname))
        await button(ask, action).click()
        const json = (await (await answered).json()) as Json
        const box = dialog(admin, title)
        await expect(box).toContainText('もう表示できません')
        return { box, json }
      }
      const seenAndCopied = async (box: Locator, secret: string) => {
        // 値の文字を全部選んで、選んだ文字に空白が入らないこと
        const copied = await box.evaluate((el, value) => {
          const holder = [...el.querySelectorAll('*')].reverse().find((e) => e.textContent === value)
          if (holder === undefined) return null
          getSelection()!.selectAllChildren(holder)
          return getSelection()!.toString()
        }, secret)
        expect(copied, '値を写したときの文字').toBe(secret)
      }

      await test.step('仮のパスワード：ロックの後', async () => {
        const { box, json } = await issue('仮のパスワードを出す', '仮のパスワードを出しました')
        password = String(json.resetCode)
        await seenAndCopied(box, password)
        expect(await admin.evaluate(() => JSON.stringify([{ ...localStorage }, { ...sessionStorage }]))).not.toContain(password)
        await apiOk(admin, 'POST', '/api/auth/lock') // サーバーの側でロックし、画面が読み直してロック画面になる
        await admin.reload()
        await expect(dialog(admin, '画面ロック')).toBeVisible()
        await gone(password, 'ロックの間')
        await unlockByScreen(admin, 'dev-admin')
        await gone(password, 'ロックの後')
      })

      await test.step('仮のパスワード：閉じた後・戻るボタンの後', async () => {
        await openStaff(admin, userId)
        const { box, json } = await issue('仮のパスワードを出す', '仮のパスワードを出しました')
        password = String(json.resetCode)
        await box.getByRole('checkbox', { name: '本人に伝えた' }).check()
        await button(box, '閉じる').click()
        await expect(dialog(admin)).toHaveCount(0)
        await gone(password, '閉じた後')
        await admin.goBack().catch(() => null)
        await admin.goForward().catch(() => null)
        await gone(password, '戻るボタンの後')
      })

      await test.step('認証アプリ：QR コードを画像から読む', async () => {
        await admin.goto('/')
        await openStaff(admin, userId)
        const { box, json } = await issue('認証アプリを登録する', '認証アプリに読み込んでください')
        const secret = String(json.secret)
        await seenAndCopied(box, secret)
        const code = box.locator('svg').first()
        const size = (await code.boundingBox())!
        expect(Math.min(size.width, size.height)).toBeGreaterThanOrEqual(176)
        expect(await hiddenBecause(code), 'QR コードの全部が見えない').toBeNull()
        const read = decodeQr(modulesOf(readPng(await code.screenshot({ animations: 'disabled' }))))
        expect(read).toBe(String(json.otpauthUri))
        expect(new URL(read).searchParams.get('secret')).toBe(secret)
        expect(decodeURIComponent(read)).toContain(userId)
        await box.getByRole('checkbox', { name: '本人の認証アプリに、6桁の数字が出た' }).check()
        await button(box, '閉じる').click()
        await gone(secret, '閉じた後')
        await admin.goBack().catch(() => null)
        await admin.goForward().catch(() => null)
        await gone(secret, '戻るボタンの後')
        // 出したものが本物で、本人がログインできる
        const doctor = await loginAs(browser, { userId, password, secret, next: `Kakuu-Pass-${suffix()}-1` })
        await doctor.close()
      })
    } finally {
      await admin.goto('/')
      await retire(admin, userId)
    }
  })
})

// ---- 本物のサーバー（管理者2人） ----

test('SM-V2・V4（代表の4つ）・V14（承認）・V15・V19（requester_changed）：管理者2人と新しい医師。予告と応答が合い、「誰の番か」に従うだけで、資格情報のどちらの順でも最初のログインまで進める', async ({ browser }) => {
  test.setTimeout(600_000)
  const mate = { userId: newUserId('mate'), name: `架空 守${suffix()}`, password: `Kakuu-Pass-${suffix()}-2`, secret: '' }
  const nurse = { userId: newUserId('ns'), name: `架空 看子${suffix()}` }
  const nurse2 = { userId: newUserId('ns'), name: `架空 看美${suffix()}` }
  const doctors = [0, 1].map(() => ({ userId: newUserId('dr'), name: `架空 新太${suffix()}` }))
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    let second: Staff | null = null
    try {
      await test.step('準備：2人目の管理者を API で作り、本人としてログインする', async () => {
        await register(admin, mate.userId, mate.name, ['admin'])
        const reset = await apiOk(admin, 'POST', `/api/admin/users/${mate.userId}/password-reset`, { identityVerificationMethod: '架空' })
        mate.secret = String((await apiOk(admin, 'PUT', `/api/auth/second-factor/${mate.userId}`, { identityVerificationMethod: '架空' })).secret)
        second = await loginAs(browser, { userId: mate.userId, password: String(reset.resetCode), secret: mate.secret, next: mate.password })
        for (const n of [nurse, nurse2]) await register(admin, n.userId, n.name, ['nurse'])
        expect((await rowById(admin, mate.userId)).usableAdmin).toBe(true)
      })
      const mateScreen = () => second!.page

      await test.step('SM-V4・V2：守る変更（管理者を付ける）は申請の予告で、202。まだ変わっていない', async () => {
        await openStaff(admin, nurse.userId)
        await button(card(admin, '職種'), '職種を変える').click()
        const box = dialog(admin)
        await role(box, '管理者').check()
        await expect(box).toContainText('申請を出します。')
        await reason(box).fill('架空の理由')
        const answered = admin.waitForResponse((r) => r.request().method() === 'PUT' && r.url().endsWith('/roles'))
        await button(box, '申請を出す').click()
        expect((await answered).status()).toBe(202)
        await expectText(admin, `${nurse.name}（${nurse.userId}）さんの職種を変える申請を出しました（`, 'まだ変わっていません。', mate.name)
        await noText(admin, '職種を変えました')
        await expect(admin.getByRole('status').filter({ hasText: '完了' })).toHaveCount(0)
        await expect(card(admin, '職種')).toContainText('看護師')
        await expect(card(admin, '職種')).toContainText('承認待ち')
        expect((await rowById(admin, nurse.userId)).roles).toEqual(['nurse'])
      })

      await test.step('SM-V4：守る変更でない（医事職員を付ける）は、すぐ変わる予告で、200', async () => {
        await openStaff(admin, nurse2.userId)
        await button(card(admin, '職種'), '職種を変える').click()
        const box = dialog(admin)
        await role(box, '医事職員').check()
        await expect(box).toContainText('すぐに職種が変わります。')
        await reason(box).fill('架空の理由')
        const answered = admin.waitForResponse((r) => r.request().method() === 'PUT' && r.url().endsWith('/roles'))
        await button(box, '職種を変える').click()
        expect((await answered).status()).toBe(200)
        await expectText(admin, `${nurse2.name}（${nurse2.userId}）さんの職種を変えました（`, '看護師 → 看護師・医事職員')
      })

      await test.step('SM-V19：2人目の管理者が承認の窓を開いている間に、申請した人が変わる', async () => {
        // 申請した人が2人目、承認するのが dev-admin。dev-admin の申請は先に取り下げる。
        const own = ((await apiOk(admin, 'GET', '/api/admin/staff-changes?status=pending')).changes as { id: string; target: { userId: string } }[]).find((c) => c.target.userId === nurse.userId)!
        await apiOk(admin, 'POST', `/api/admin/staff-changes/${own.id}/withdraw`)
        const target = await rowById(admin, nurse.userId)
        expect((await api(mateScreen(), 'PUT', `/api/admin/staff/${target.staffId}/roles`, { roles: ['nurse', 'admin'], reason: '架空の申請', rolesRevision: target.rolesRevision })).status).toBe(202)
        await openChanges(admin)
        await line(admin, nurse.userId).click()
        await button(band(admin), '内容を確かめて承認する').click()
        const box = dialog(admin)
        await expect(box).toContainText(nurse.userId)
        expect((await usage(admin, mate.userId, 'suspended')).status).toBe(200)
        await button(box, '承認する').click()
        await expectText(admin, '承認していません。', `承認できません：申請した後に、申請した人（${mate.name}）の職種・利用・パスワードなどが変わりました。`)
        await expect(dialog(admin)).toHaveCount(0)
        await noText(admin, '承認しました')
        expect((await rowById(admin, nurse.userId)).roles).toEqual(['nurse'])
        expect((await usage(admin, mate.userId, 'active')).status).toBe(200)
        await second!.close()
        second = await loginAs(browser, { userId: mate.userId, password: mate.password, secret: mate.secret })
      })

      await test.step('SM-V14：承認で一覧から行が消える。同じ場所を150ms の間隔で2回押しても、次の申請に当たらない', async () => {
        const stale = ((await apiOk(admin, 'GET', '/api/admin/staff-changes')).changes as { id: string; canReject: boolean; target: { userId: string } | null }[]).filter((c) => c.canReject && c.target?.userId === nurse.userId)
        for (const c of stale) await apiOk(admin, 'POST', `/api/admin/staff-changes/${c.id}/reject`, { reason: '架空の却下' })
        for (const n of [nurse, nurse2]) {
          const target = await rowById(admin, n.userId)
          expect((await api(mateScreen(), 'PUT', `/api/admin/staff/${target.staffId}/roles`, { roles: [...target.roles, 'admin'], reason: '架空の申請', rolesRevision: target.rolesRevision })).status).toBe(202)
        }
        await openChanges(admin)
        await line(admin, nurse.userId).click()
        await button(band(admin), '内容を確かめて承認する').click()
        const at = (await button(dialog(admin), '承認する').boundingBox())!
        await admin.mouse.click(at.x + at.width / 2, at.y + at.height / 2)
        await admin.waitForTimeout(150)
        await admin.mouse.click(at.x + at.width / 2, at.y + at.height / 2)
        await expect(line(admin, nurse.userId)).toHaveCount(0)
        await admin.waitForTimeout(500)
        await expect(dialog(admin)).toHaveCount(0)
        await expect(line(admin, nurse2.userId)).toHaveCount(1)
        expect(await admin.evaluate(() => document.activeElement?.tagName)).not.toBe('BODY')
        expect((await rowById(admin, nurse.userId)).roles.toSorted()).toEqual(['admin', 'nurse'])
        expect((await rowById(admin, nurse2.userId)).roles).not.toContain('admin')
        // 後片付けで無効にできるように、管理者の職種を外し（2人目の承認）、残りの申請を却下する
        const rest = ((await apiOk(admin, 'GET', '/api/admin/staff-changes?status=pending')).changes as { id: string; target: { userId: string } }[]).find((c) => c.target.userId === nurse2.userId)!
        await apiOk(admin, 'POST', `/api/admin/staff-changes/${rest.id}/reject`, { reason: '架空の却下' })
        const granted = await rowById(admin, nurse.userId)
        const removed = await apiOk(admin, 'PUT', `/api/admin/staff/${granted.staffId}/roles`, { roles: ['nurse'], reason: '架空', rolesRevision: granted.rolesRevision })
        await apiOk(mateScreen(), 'POST', `/api/admin/staff-changes/${String((removed.change as Json).id)}/approve`)
      })

      for (const [n, order] of [['仮のパスワード', '認証アプリ'], ['認証アプリ', '仮のパスワード']].entries()) {
        const doctor = doctors[n]!
        await test.step(`SM-V15・V4：登録から本人の最初のログインまで（${order.join('→')}の順）`, async () => {
          await openList(admin)
          await button(main(admin), '職員を登録する').click()
          await expect(heading(admin, '職員を登録する')).toBeVisible()
          await main(admin).getByRole('textbox', { name: /^氏名/ }).fill(doctor.name)
          await main(admin).getByRole('textbox', { name: /^利用者ID/ }).fill(doctor.userId)
          await reason(main(admin)).fill('架空の着任')
          await role(main(admin), '医師').check()
          await button(main(admin), '内容を確かめて登録する').click()
          await button(dialog(admin), '登録する').click()
          await expectText(admin, `${doctor.name}（${doctor.userId}）さんを登録しました（`)

          // 1つ目は自分、2つ目は、画面が名前を出した別の管理者
          const parts = { 仮のパスワード: { row: '仮のパスワード', action: '仮のパスワードを出す', title: '仮のパスワードを出しました', check: '本人に伝えた' }, 認証アプリ: { row: '認証アプリの登録', action: '認証アプリを登録する', title: '認証アプリに読み込んでください', check: '本人の認証アプリに、6桁の数字が出た' } }
          const got: Json = {}
          const issue = async (page: Page, kind: keyof typeof parts) => {
            const part = parts[kind]
            await expect(step(page, part.row)).toContainText('あなた')
            await button(step(page, part.row), part.action).click()
            await dialog(page).getByRole('textbox', { name: /^本人確認の方法/ }).fill('本人が目の前にいる')
            const answered = page.waitForResponse((r) => r.request().method() !== 'GET' && /password-reset$|\/second-factor\//.test(new URL(r.url()).pathname))
            await button(dialog(page), part.action).click()
            const response = await answered
            expect(response.status(), '予告（あなた）と応答が合わない').toBe(200)
            Object.assign(got, await response.json())
            const box = dialog(page, part.title)
            await box.getByRole('checkbox', { name: part.check }).check()
            await button(box, '閉じる').click()
            await expect(dialog(page)).toHaveCount(0)
          }
          const [firstKind, secondKind] = order as [keyof typeof parts, keyof typeof parts]
          await issue(admin, firstKind)
          await expect(step(admin, parts[secondKind].row)).toContainText(mate.name)
          await expect(button(step(admin, parts[secondKind].row), parts[secondKind].action)).toHaveCount(0)
          await expect(button(card(admin, 'ログインに使うもの'), parts[secondKind].action)).toBeDisabled()
          const refused = secondKind === '仮のパスワード' ? await api(admin, 'POST', `/api/admin/users/${doctor.userId}/password-reset`, { identityVerificationMethod: '架空' }) : await api(admin, 'PUT', `/api/auth/second-factor/${doctor.userId}`, { identityVerificationMethod: '架空' })
          expect(refused.status, '予告（別の管理者）と応答が合わない').toBe(409)

          await openStaff(mateScreen(), doctor.userId)
          await issue(mateScreen(), secondKind)
          const login = await loginAs(browser, { userId: doctor.userId, password: String(got.resetCode), secret: String(got.secret), next: `Kakuu-Pass-${suffix()}-3` })
          await expect(nav(login.page).getByRole('button', { name: '受付一覧' })).toBeVisible()
          await login.close()
          await openStaff(admin, doctor.userId)
          await expect(card(admin, '履歴')).toBeVisible()
          await expect(card(admin, '最初のログインまで')).toHaveCount(0)
        })
      }
    } finally {
      await admin.goto('/')
      for (const id of [...doctors.map((d) => d.userId), nurse.userId, nurse2.userId]) await retire(admin, id).catch((e: unknown) => console.error(`${id} の後片付け：${String(e)}`))
      // 2人目の管理者は、本人の申請を dev-admin が承認して無効にする（ほかに管理者がいる間は、別の管理者の承認が要る）。
      const left = (await staffRows(admin)).find((s) => s.userId === mate.userId)
      if (left !== undefined && left.usageStatus !== 'disabled') {
        if (left.usageStatus === 'suspended') await usage(admin, mate.userId, 'active')
        const open_ = second as Staff | null
        const alive = open_ !== null && (await api(open_.page, 'GET', '/api/auth/notices/count').catch(() => ({ status: 0 }))).status === 200
        const page = alive ? open_! : await loginAs(browser, { userId: mate.userId, password: mate.password, secret: mate.secret })
        const now = await rowById(admin, mate.userId)
        const asked = await apiOk(page.page, 'POST', `/api/admin/staff/${now.staffId}/usage`, { status: 'disabled', reason: '架空の後片付け', usageRevision: now.usageRevision })
        await apiOk(admin, 'POST', `/api/admin/staff-changes/${String((asked.change as Json).id)}/approve`)
        await page.close()
      }
      expect((await staffRows(admin)).filter((s) => s.usableAdmin).map((s) => s.userId), '後片付けの後の管理者').toEqual(['dev-admin'])
    }
  })
})
