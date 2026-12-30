// 通し試験の中で作った架空の職員の、登録・ログイン・後片付け（#84。staff-admin.e2e.ts・staff-admin-review.e2e.ts にある同じ部品を、staff-account.e2e.ts のために移した形）。
// 開発用の種の利用者（loginByScreen）と違い、2つ目の要素の鍵が職員ごとに違う。DB は全部の通し試験で分け合うので、作った職員は終わりに必ず無効にする。
import { createHmac } from 'node:crypto'
import type { Browser, Page } from '@playwright/test'
import { appUrl, devTenant, restrictToApp } from './devApp.ts'
import { api, apiOk, button, suffix, type Json, type Staff } from './nutrition.ts'
import { expect } from './test.ts'

export type MadeStaff = { userId: string; name: string; password: string; secret: string }

/** RFC 6238（30秒、6桁）。secret は Base32。 */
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

/** 管理者が職員を登録し、仮のパスワードと認証アプリの鍵を出したところまで。password は仮のもの。 */
export async function makeStaff(admin: Page, kind: string, name: string, roles: string[]): Promise<MadeStaff> {
  const userId = `e2e-${kind}-${suffix().toLowerCase()}`
  await apiOk(admin, 'POST', '/api/admin/staff', { userId, displayName: name, roles, reason: '架空の着任', requestId: crypto.randomUUID() })
  const verified = { identityVerificationMethod: '本人が目の前にいる' }
  const factor = await apiOk(admin, 'PUT', `/api/auth/second-factor/${userId}`, verified)
  const reset = await apiOk(admin, 'POST', `/api/admin/users/${userId}/password-reset`, verified)
  return { userId, name, password: String(reset.resetCode), secret: String(factor.secret) }
}

const lastStep = new Map<string, number>()
/** 新しいブラウザの枠でログインする。仮のパスワードなら next を渡し、自分のパスワードに変えて業務画面まで進む。 */
export async function loginAs(browser: Browser, who: MadeStaff, next?: string): Promise<Staff> {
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
  if (next !== undefined) {
    const change = page.getByRole('form', { name: 'パスワードの変更' })
    await change.getByLabel(/^いまのパスワード/).fill(who.password)
    await change.getByLabel(/^新しいパスワード/).fill(next)
    await button(change, '変更する').click()
  }
  await expect(page.getByRole('banner')).toBeVisible()
  return { page, close: () => context.close() }
}

/** 管理者でない職員を、停止してから無効にする。 */
export async function retire(admin: Page, userId: string): Promise<void> {
  const find = async () => ((await apiOk(admin, 'GET', '/api/admin/staff')).staff as (Json & { staffId: string; userId: string; usageStatus: string; usageRevision: number })[]).find((s) => s.userId === userId)
  for (const status of ['suspended', 'disabled']) {
    const s = await find()
    if (s === undefined || s.usageStatus === 'disabled') return
    if (s.usageStatus === status) continue
    const answer = await api(admin, 'POST', `/api/admin/staff/${s.staffId}/usage`, { status, reason: '架空の後片付け', usageRevision: s.usageRevision })
    expect(answer.status, `${userId} を ${status} にできない`).toBe(200)
  }
}
