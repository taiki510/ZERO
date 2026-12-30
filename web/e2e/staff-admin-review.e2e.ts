// #84 実装G1（職員の管理の画面。リスクA）の、実装者の通し試験。PR #1449 のレビューで見つかったことを、本物のサーバーと本物の大きさで確かめる。
// 受入テスト（staff-admin.e2e.ts。qa が書いた）は変えずに、ここに足す。準備・後片付け・ログインの部品は、そこからの写し（通し試験のファイルは互いに読み込まない）。
// 職員はすべて架空。DB は全部の通し試験で分け合うので、申請と承認の決まり・権限の設定・作った職員を、終わりに必ず元へ戻す。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e staff-admin-review
import { createHmac } from 'node:crypto'
import type { Browser, Locator, Page, Route } from '@playwright/test'
import { appUrl, devTenant, restrictToApp, type DevUserId } from './support/devApp.ts'
import { api, apiOk, band, button, expectText, main, nav, staffPage, suffix, type Json, type Staff } from './support/nutrition.ts'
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
const dialog = (page: Page, name?: string) => page.getByRole('dialog', name === undefined ? {} : { name })
const reason = (where: Locator) => where.getByRole('textbox', { name: /^理由/ })

// ---- 決まった応答で、本物の大きさで測るもの ----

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
/** 職員の管理の読みを決まった中身にし、書き込みには answer で答える（既定は、届いたか分からない）。 */
async function serveFixed(admin: Page, staff: Row[], changes: Json[] = [], answer: (route: Route) => Promise<void> = (route) => route.abort('connectionreset')): Promise<void> {
  await admin.unrouteAll({ behavior: 'ignoreErrors' })
  await admin.route('**/api/admin/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (route.request().method() !== 'GET') return answer(route)
    if (path === '/api/admin/staff') return route.fulfill({ json: listOf(staff) })
    if (path === '/api/admin/staff-changes') return route.fulfill({ json: { changes, selfApproval: false } })
    if (/\/staff-changes\/[^/]+$/.test(path)) return route.fulfill({ json: changes[0] })
    if (path.endsWith('/usage/history')) return route.fulfill({ json: { changes: [] } })
    if (path.endsWith('/roles/history')) return route.fulfill({ json: [] })
    return route.fallback()
  })
}
const loggedIn = '今ログイン中です。保存していない入力は失われます。診察中でないかを確かめてください。'

test('1366×660・氏名40字・利用者ID64字・同じ氏名の人が1人：断られた知らせ（409 last-admin）が出た停止の窓と、ログイン中の注意と「結果が分からない」が出た仮のパスワードの窓で、知らせの全文と実行のボタンが送らずに見える', async ({ browser }) => {
  test.setTimeout(120_000)
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    await admin.setViewportSize({ width: 1366, height: 660 })

    const lastAdmin = JSON.stringify({ type: 'urn:zero:problem:last-admin', title: '使える管理者がいなくなります', status: 409 }) // AdminOperationGuard.cs の Problem と同じ形
    await serveFixed(admin, [me, longStaff(), sameName, other], [], (route) => route.fulfill({ status: 409, contentType: 'application/problem+json', body: lastAdmin }))
    await openStaff(admin, longId)
    await button(card(admin, '利用'), '利用を停止する').click()
    let box = dialog(admin)
    await reason(box).fill('確認のため')
    await button(box, '利用を停止する').click()
    const refused = 'エラー利用を停止できませんでした。ログインできる管理者が1人もいなくなるためです。先に、別の管理者がログインできるようにしてください。'
    await expect(box.getByRole('alert')).toContainText('ログインできる管理者が1人もいなくなるためです。')
    expect.soft(await unseen(box.getByRole('alert'), refused), '断られた知らせの全文').toBeNull()
    expect.soft(await hiddenBecause(button(box, '利用を停止する')), '［利用を停止する］').toBeNull()

    await serveFixed(admin, [me, longStaff(), sameName, other])
    await admin.reload()
    await openStaff(admin, longId)
    await button(card(admin, 'ログインに使うもの'), '仮のパスワードを出す').click()
    box = dialog(admin)
    await expect(box).toContainText(loggedIn)
    await box.getByRole('textbox', { name: /^本人確認の方法/ }).fill('本人が目の前にいる')
    await button(box, '仮のパスワードを出す').click()
    const unsure = '仮のパスワードを出せたか、確かめられませんでした。前のパスワードは、もう使えないかもしれません。もう一度［仮のパスワードを出す］を押すと、新しいものが出ます。'
    await expect(box).toContainText(unsure)
    expect.soft(await unseen(box, unsure), '「結果が分からない」の全文').toBeNull()
    expect.soft(await hiddenBecause(button(box, '仮のパスワードを出す')), '［仮のパスワードを出す］').toBeNull()
  })
})

test('改行の多い500文字の理由（1366×660 と 768）：申請の帯で改行のまま読め、［内容を確かめて承認する］［却下する］が、開いた直後も最後まで送った後も見える', async ({ browser }) => {
  test.setTimeout(120_000)
  const why = Array.from({ length: 50 }, (_, i) => `理由の行${String(i + 1).padStart(2, '0')}架空。`).join('\n').slice(0, 500)
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    const value = { roles: longRoles, usageStatus: null, selfApproval: null, settingValue: null }
    await serveFixed(admin, [me, longStaff(), sameName, other], [{
      id: '00000000-0000-4000-8000-0000000000aa', kind: 'roles', status: 'pending', reason: why, requestedAt: '2026-12-25T23:40:00+00:00', expiresAt: '2027-01-01T23:40:00+00:00',
      requester: { staffId: other.staffId, userId: 'mamoru', displayName: '架空 守', roles: ['admin'], usageStatus: 'active' }, target: { staffId: longStaff().staffId, userId: longId, displayName: longName, roles: longRoles, usageStatus: 'active' },
      targetIsMe: false, settingKey: null, before: value, after: { ...value, roles: [...longRoles, 'admin'] }, decision: null, targetLastUsageChange: null, approveBlockedBy: null, canApprove: true, canReject: true, canWithdraw: false, selfApproval: false,
    }])
    for (const height of [660, 768]) {
      const at = `1366×${height}：`
      await admin.setViewportSize({ width: 1366, height })
      await admin.reload()
      await openChanges(admin)
      await line(admin, longId).click()
      await expect(band(admin)).toContainText('理由の行01架空。')
      const operable = async (when: string) => {
        for (const name of ['内容を確かめて承認する', '却下する']) expect.soft(await hiddenBecause(button(band(admin), name)), `${at}${when}［${name}］`).toBeNull()
      }
      await operable('開いた直後の')
      expect(await band(admin).innerText(), `${at}改行が消えている`).toContain('理由の行01架空。\n理由の行02架空。\n理由の行03架空。')
      const last = why.split('\n').at(-1)!
      await band(admin).getByText('理由の行01架空。').evaluate((el) => el.scrollIntoView({ block: 'end' }))
      expect.soft(await unseen(band(admin), last), `${at}理由の最後の行まで送っても読めない`).toBeNull()
      await operable('最後まで送った後の')
    }
  })
})

// ---- 本物のサーバー ----

test('職員の画面を開いた後にログインした職員：仮のパスワード・認証アプリの窓が「ログイン中」と、診察中でないかの確かめを出す。やめれば、その職員はログインしたまま', async ({ browser }) => {
  test.setTimeout(180_000)
  const doctor = { userId: newUserId('dr'), name: `架空 途子${suffix()}` }
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    let session: Staff | null = null
    try {
      await register(admin, doctor.userId, doctor.name, ['physician'])
      const reset = await apiOk(admin, 'POST', `/api/admin/users/${doctor.userId}/password-reset`, { identityVerificationMethod: '架空' })
      const secret = String((await apiOk(admin, 'PUT', `/api/auth/second-factor/${doctor.userId}`, { identityVerificationMethod: '架空' })).secret)
      const own = `Kakuu-Pass-${suffix()}-4`
      for (const [n, action] of ['仮のパスワードを出す', '認証アプリを登録し直す'].entries()) {
        await test.step(action, async () => {
          await openStaff(admin, doctor.userId)
          await expect(card(admin, '利用')).toContainText('ログインしていない')
          session = await loginAs(browser, { userId: doctor.userId, secret, ...(n === 0 ? { password: String(reset.resetCode), next: own } : { password: own }) })
          await expect(card(admin, '利用'), '開いたままの画面は、まだ前の内容').toContainText('ログインしていない')
          await button(card(admin, 'ログインに使うもの'), action).click()
          const box = dialog(admin)
          await expect(box.getByRole('region', { name: '対象の職員' })).toContainText('ログイン中（最後の操作 ')
          await expect(box).toContainText(loggedIn)
          await button(box, 'やめる').click()
          await expect(dialog(admin)).toHaveCount(0)
          expect((await api(session.page, 'GET', '/api/auth/notices/count')).status, 'やめたのに、その職員のログインが終わった').toBe(200)
          await apiOk(session.page, 'POST', '/api/auth/logout')
          await session.close()
          session = null
        })
      }
    } finally {
      await (session as Staff | null)?.close()
      await admin.goto('/')
      await retire(admin, doctor.userId)
    }
  })
})

const settingKey = 'staff.delegated_entry.prescription'
type Setting = Json & { key: string; value: string[]; source: string; revision: number }
const setting = async (admin: Page) => ((await apiOk(admin, 'GET', '/api/settings')) as unknown as Setting[]).find((s) => s.key === settingKey)!
/** 自分の申請を自分で承認できる決まりにするか。別の人が行う決まりから戻すのは、申請と、別の管理者（mate）の承認。 */
async function policy(admin: Page, selfApproval: boolean, mate: Page): Promise<void> {
  const now = await apiOk(admin, 'GET', '/api/admin/approval-policy')
  if (now.selfApproval === selfApproval) return
  const r = await api(admin, 'PUT', '/api/admin/approval-policy', { selfApproval, reason: '架空の理由', revision: now.revision })
  expect([200, 202], `決まりを変えられない（${r.status}）`).toContain(r.status)
  if (r.status === 202) await apiOk(mate, 'POST', `/api/admin/staff-changes/${String((r.json.change as Json).id)}/approve`)
  expect((await apiOk(admin, 'GET', '/api/admin/approval-policy')).selfApproval).toBe(selfApproval)
}

test('権限の設定：初めて広げる申請と、既定に戻す申請（サーバーは前・後を null で返す）を、別の管理者が画面で確かめて承認でき、できる職種が変わる', async ({ browser }) => {
  test.setTimeout(300_000)
  const mate = { userId: newUserId('mate'), name: `架空 守${suffix()}`, password: `Kakuu-Pass-${suffix()}-5`, secret: '' }
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    let second: Staff | null = null
    try {
      await register(admin, mate.userId, mate.name, ['admin'])
      const reset = await apiOk(admin, 'POST', `/api/admin/users/${mate.userId}/password-reset`, { identityVerificationMethod: '架空' })
      mate.secret = String((await apiOk(admin, 'PUT', `/api/auth/second-factor/${mate.userId}`, { identityVerificationMethod: '架空' })).secret)
      second = await loginAs(browser, { userId: mate.userId, password: String(reset.resetCode), secret: mate.secret, next: mate.password })
      await policy(admin, false, second.page)
      const before = await setting(admin)
      expect(before, 'はじめは、だれにも広げていない').toMatchObject({ value: [], source: 'default' })

      for (const step of [
        { name: '初めて広げる', body: { value: ['nurse'] }, values: '（なし → 看護師）', now: 'なし', next: '看護師', diff: 'できるようになる：看護師', done: 'できるようになった職種：看護師。', after: ['nurse'] },
        { name: '既定に戻す', body: { useDefault: true }, values: '（看護師 → なし）', now: '看護師', next: 'なし', diff: 'できなくなる：看護師', done: 'できなくなった職種：看護師。', after: [] },
      ]) {
        await test.step(step.name, async () => {
          const asked = await api(second!.page, 'PUT', `/api/settings/${settingKey}`, { ...step.body, expectedRevision: (await setting(admin)).revision, reason: `架空の理由（${step.name}）` })
          expect(asked.status, '別の管理者の承認を待つ').toBe(202)
          await openChanges(admin)
          await line(admin, '代行入力（処方）').click()
          await expect(band(admin)).toContainText(step.values)
          await button(band(admin), '内容を確かめて承認する').click()
          const box = dialog(admin)
          for (const text of [`今できる職種${step.now}`, `承認した後${step.next}`, step.diff]) await expect.poll(async () => (await box.innerText()).replace(/\s/g, '')).toContain(text)
          await button(box, '承認する').click()
          await expect(dialog(admin)).toHaveCount(0)
          await expectText(admin, '権限の設定「代行入力（処方）」を変える申請を承認しました（', step.done)
          expect((await setting(admin)).value).toEqual(step.after)
        })
      }
    } finally {
      await admin.goto('/')
      if (second !== null) {
        const page = second.page
        const pending = (await apiOk(admin, 'GET', '/api/admin/staff-changes?status=pending')).changes as { id: string; settingKey: string | null }[]
        for (const c of pending.filter((x) => x.settingKey === settingKey)) await apiOk(admin, 'POST', `/api/admin/staff-changes/${c.id}/reject`, { reason: '架空の後片付け' })
        const left = await setting(admin)
        if (left.value.length > 0) {
          const back = await apiOk(page, 'PUT', `/api/settings/${settingKey}`, { useDefault: true, expectedRevision: left.revision, reason: '架空の後片付け' })
          if (back.change !== undefined) await apiOk(admin, 'POST', `/api/admin/staff-changes/${String((back.change as Json).id)}/approve`)
        }
        await policy(admin, true, page)
        const now = await rowById(admin, mate.userId)
        const asked = await apiOk(page, 'POST', `/api/admin/staff/${now.staffId}/usage`, { status: 'disabled', reason: '架空の後片付け', usageRevision: now.usageRevision })
        await apiOk(admin, 'POST', `/api/admin/staff-changes/${String((asked.change as Json).id)}/approve`)
        await second.close()
      }
      expect((await staffRows(admin)).filter((s) => s.usableAdmin).map((s) => s.userId), '後片付けの後の管理者').toEqual(['dev-admin'])
      expect((await apiOk(admin, 'GET', '/api/admin/approval-policy')).selfApproval, '後片付けの後の決まり').toBe(true)
    }
  })
})
