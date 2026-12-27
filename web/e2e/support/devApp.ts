// ブラウザで画面を確かめる道具（#165、ADR-0019）と通し試験が共有する、手元で起動したアプリ（scripts/dev-app.sh、#164）の扱い。
// ブラウザのコンテナ（deploy/compose.yaml の browser）の中で動く。
//
// 架空の利用者のパスワードと2つ目の要素の鍵は開発専用の値（scripts/dev-app.sh、src/Zero.Api/DevelopmentSeed.cs と同じ）。
// 本番の構成では使えない（--seed-dev-data は開発・試験の環境名と開発用DBの資格情報のときだけ動く）。
import { createHmac } from 'node:crypto'
import type { BrowserContext, Locator, Page, Response } from '@playwright/test'

export const devTenant = 'kakuu-dev'
export const devPassword = 'Kakuu-Pass-Dev01'
const devSecondFactorText = 'Kakuu-Pass-Totp00001'

/** dev-doctor-b は代表症例の医師B（DevelopmentSeed.CaseUsers。#396）。予備の利用者への振り分けはしない。 */
export type DevUserId = 'dev-admin' | 'dev-doctor' | 'dev-nurse' | 'dev-dietitian' | 'dev-clerk' | 'dev-doctor-b'

/** 開くアプリのURL（末尾は /）。dev-app.sh が ZERO_APP_URL で渡す。 */
export function appUrl(): string {
  const value = process.env.ZERO_APP_URL
  if (value === undefined || value === '') {
    throw new Error('ZERO_APP_URL がありません。scripts/dev-app.sh browse か e2e から動かしてください')
  }
  return value.endsWith('/') ? value : `${value}/`
}

/**
 * 開ける先を手元で起動したアプリだけに限る（ページの中身に誘導されて外へ出ないように）。
 * アプリと別のオリジンへの通信は、ページの移動も読み込みも、すべて止める。
 * コンテナのネットワークも外へ出られない（deploy/compose.yaml の browser-only）ので、これは二重の守り。
 */
export async function restrictToApp(context: BrowserContext): Promise<void> {
  const origin = new URL(appUrl()).origin
  await context.route('**/*', (route) =>
    new URL(route.request().url()).origin === origin ? route.fallback() : route.abort('blockedbyclient'),
  )
}

/** RFC 6238（HMAC-SHA1、30秒、6桁）。src/Modules/Zero.Modules.Access/OneTimeCode.cs と同じ計算。 */
export function oneTimeCode(atMs: number = Date.now()): string {
  const step = Math.floor(atMs / 1000 / 30)
  const counter = Buffer.alloc(8)
  counter.writeBigInt64BE(BigInt(step))
  const h = createHmac('sha1', Buffer.from(devSecondFactorText, 'ascii')).update(counter).digest()
  const o = (h[h.length - 1] ?? 0) & 0x0f
  const b = (((h[o] ?? 0) & 0x7f) << 24) | ((h[o + 1] ?? 0) << 16) | ((h[o + 2] ?? 0) << 8) | (h[o + 3] ?? 0)
  return String(b % 1_000_000).padStart(6, '0')
}

/**
 * 同じ利用者が同じ30秒の刻みのコードを2回使うとログインできない（使い回しの防止）。
 * この道具の中で、利用者ごとに最後に使った刻みを覚え、同じ刻みなら次の刻みまで待つ。
 * 別の実行（前の通し試験、scripts/dev-app.sh login など）が同じ刻みで使ったかは分からないので、
 * 画面の操作では、断られたら次の刻みで1回だけ入れ直す（submitWithFreshCode）。
 */
const lastStepByUser = new Map<string, number>()
export async function freshCode(userId: string): Promise<string> {
  let step = Math.floor(Date.now() / 30_000)
  if ((lastStepByUser.get(userId) ?? -1) >= step) {
    await waitForNextStep()
    step = Math.floor(Date.now() / 30_000)
  }
  lastStepByUser.set(userId, step)
  return oneTimeCode()
}

async function waitForNextStep(): Promise<void> {
  const step = Math.floor(Date.now() / 30_000)
  await new Promise((resolve) => setTimeout(resolve, (step + 1) * 30_000 - Date.now() + 500))
}

/**
 * 回数の制限（429）で断られたときに、入れ直しを待ってよい時間の合計。
 * 通し試験は全部が1つのブラウザのコンテナ（同じ接続元）からログインするので、ログインの多い試験が続くと、
 * 接続元ごとの上限（既定 1分に30回、滑る窓。src/Modules/Zero.Modules.Access/LoginProtection.cs の L1）に当たる（#714）。
 * 窓の長さ（60秒）と1区切り（10秒）を待てば、窓の中の古い要求が抜けて必ず空く。
 * 試験ごとの持ち時間（playwright.config.ts の 120秒。長い試験は 240秒）の中に収まる長さにする。
 */
const rateLimitedWaitBudgetMs = 75_000

/** ログインの要求か（再認証も同じ入口。web/src/auth/session.ts の login）。 */
function isLoginRequest(response: Response): boolean {
  return response.request().method() === 'POST' && new URL(response.url()).pathname.endsWith('/api/auth/login')
}

/** 429 の Retry-After（秒）。読めない・ありえない値は 10秒（L1・L2 の既定の1区切り）として扱う。 */
function retryAfterMs(response: Response): number {
  const seconds = Number(response.headers()['retry-after'])
  return Number.isInteger(seconds) && seconds >= 1 && seconds <= 60 ? seconds * 1000 : 10_000
}

/**
 * パスワードとワンタイムコードを入れて送り、container（フォームやダイアログ）が消えるのを待つ。
 * 「ログインできませんでした」と断られたら、別の実行が同じ刻みのコードを使った見込みが高いので、次の刻みで1回だけ入れ直す。
 * 入れ直しても断られたら止める（失敗が続くと利用者がロックされるので、それ以上は試さない）。
 * 回数の制限（429）で断られたときは、サーバーはパスワードもコードも照合していない（AuthEndpoints.cs の LoginAsync で、
 * 照合の前に断る）ので、失敗の回数に数えず、コードの刻みも使っていないものとして、Retry-After だけ待って入れ直す（#714）。
 */
async function submitWithFreshCode(container: Locator, userId: string, submitName: string): Promise<void> {
  const failed = container.getByRole('alert')
  const page = container.page()
  let rateLimitedWaitedMs = 0
  for (let attempt = 1; ; attempt++) {
    const stepBefore = lastStepByUser.get(userId)
    await container.getByLabel('パスワード').fill(devPassword)
    await container.getByLabel('ワンタイムコード').fill(await freshCode(userId))
    // 応答の状態（429 かどうか）を見るために、押す前から待ち始める。値にして捨てられるよう、失敗は undefined にする。
    const responded = page.waitForResponse(isLoginRequest, { timeout: 30_000 }).catch(() => undefined)
    await container.getByRole('button', { name: submitName }).click()
    // 負けた側の待ちは、ページを閉じたときに失敗で終わる。拾わずに放っておくと処理されない失敗になるので、値にして捨てる。
    const outcome = await Promise.race([
      container.waitFor({ state: 'detached', timeout: 30_000 }).then(() => 'done' as const, () => 'timeout' as const),
      failed.waitFor({ timeout: 30_000 }).then(() => 'rejected' as const, () => 'timeout' as const),
    ])
    if (outcome === 'done') return
    if (outcome === 'timeout') throw new Error(`${userId} の認証の結果が30秒以内に画面に出ませんでした`)
    const response = await responded
    if (response?.status() === 429) {
      const wait = retryAfterMs(response) + 500
      if (rateLimitedWaitedMs + wait > rateLimitedWaitBudgetMs) {
        throw new Error(`${userId} のログインが回数の制限で断られ続けました（${Math.round(rateLimitedWaitedMs / 1000)}秒待った）: ${(await failed.textContent()) ?? ''}`)
      }
      // 照合されていないので、この刻みのコードは使っていない。覚えた刻みを戻し、入れ直しの回数にも数えない。
      if (stepBefore === undefined) lastStepByUser.delete(userId)
      else lastStepByUser.set(userId, stepBefore)
      rateLimitedWaitedMs += wait
      attempt--
      await page.waitForTimeout(wait)
      continue
    }
    if (attempt >= 2) throw new Error(`${userId} で認証できませんでした: ${(await failed.textContent()) ?? ''}`)
    // 断られた刻みは使えないものとして覚え、次の刻みまで待ってから入れ直す。
    lastStepByUser.set(userId, Math.floor(Date.now() / 30_000))
  }
}

/**
 * 医事職員・医師・看護師は、同じ職種の予備の利用者（dev-clerk-02 など。src/Zero.Api/DevelopmentSeed.cs の ExtraUsers）がいる。
 * 同じ利用者は同じ30秒の刻みのコードを2回使えないので、続けてログインする試験が次の刻みを待たずに済むよう、
 * ログインのたびに、最後に使った刻みがいちばん古い（まだ使っていないものを先に）利用者を選ぶ（#379）。
 * 権限は職種で決まるので、確かめる中身は変わらない。利用者IDそのものが要る試験は exact: true で本体の利用者を指す。
 */
const poolSizes: Partial<Record<DevUserId, number>> = { 'dev-clerk': 8, 'dev-doctor': 8, 'dev-nurse': 4 }
function pooledIds(userId: DevUserId, size: number): string[] {
  return [userId, ...Array.from({ length: size - 1 }, (_, i) => `${userId}-${String(i + 2).padStart(2, '0')}`)]
}
function pickUser(userId: DevUserId): string {
  const size = poolSizes[userId]
  if (size === undefined) return userId
  const ids = pooledIds(userId, size)
  let best = ids[0] as string
  for (const id of ids) if ((lastStepByUser.get(id) ?? -1) < (lastStepByUser.get(best) ?? -1)) best = id
  return best
}

/** ページごとに、今ログインしている利用者ID（再認証は同じ利用者で行う）。 */
const loggedInAs = new WeakMap<Page, string>()

/** ログイン画面に入力してログインする（画面の操作として。APIを直接呼ばない）。 */
export async function loginByScreen(page: Page, userId: DevUserId = 'dev-doctor', options: { exact?: boolean } = {}): Promise<void> {
  const actual = options.exact === true ? userId : pickUser(userId)
  const form = page.getByRole('form', { name: 'ログイン' })
  await form.getByLabel('医療機関コード').fill(devTenant)
  await form.getByLabel('利用者ID').fill(actual)
  await submitWithFreshCode(form, actual, 'ログイン')
  // 前と別の利用者がログインすると、画面はページを読み込み直す（session-user-match.md 4.3）。その途中で戻ると、続く page.goto や
  // page.evaluate が読み込み直しとぶつかるので、業務画面の帯が出るまで待つ。
  await page.getByRole('banner').waitFor()
  loggedInAs.set(page, actual)
}

/** ロック画面で再認証する（そのページでログインした利用者で）。 */
export async function unlockByScreen(page: Page, userId: DevUserId = 'dev-doctor'): Promise<void> {
  const actual = loggedInAs.get(page)?.startsWith(userId) === true ? (loggedInAs.get(page) as string) : userId
  await submitWithFreshCode(page.getByRole('dialog', { name: '画面ロック' }), actual, '再認証')
}

/**
 * 通し試験が API を直接呼ぶとき（page.request）に付けるヘッダー：偽造リクエスト対策のトークンと、利用者の申告
 * （docs/specs/session-user-match.md 3.1。#1287）。読み（GET）にも申告が要るので、読むときも使う。
 * 申告に入れるのは、画面が表示している利用者ではなく、呼んだ時点の Cookie の持ち主（セッションの問い合わせの答え）。画面の出口
 * （web/src/auth/http.ts）は、ページに結び付いた利用者を申告する。2つは、別のタブで別の利用者がログインすると食い違う。
 * そのため、「前の利用者のタブ」からの操作の再現には使わない：サーバーの照合をいつも通ってしまい、断られることを確かめたことにならない。
 * 前のタブの操作は、画面から送る（例：session-user-match.e2e.ts）。
 * ログインしていなければ、申告は付かない。試験の側でヘッダーを組み立てず、必ずこれを使う。
 */
export async function apiHeaders(page: Page): Promise<Record<string, string>> {
  const response = await page.request.get(`${appUrl()}api/auth/session`)
  const user = (await response.json().catch(() => null)) as { tenantCode?: string; userId?: string } | null
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  return {
    'X-XSRF-TOKEN': token,
    ...(user?.tenantCode === undefined || user.userId === undefined ? {} : { 'X-Zero-Screen-User': `${user.tenantCode}/${user.userId}` }),
  }
}

/**
 * 無操作のロックを起こす。ページの時計（page.clock.install をページを開く前に呼んでおく）を、
 * サーバーが答えた自動ロックの時間より先へ進める。
 */
export async function forceIdleLock(page: Page): Promise<void> {
  const response = await page.request.get(`${appUrl()}api/auth/session`)
  if (!response.ok()) throw new Error(`セッションを読めません（HTTP ${response.status()}）`)
  const body = (await response.json()) as { idleTimeoutSeconds?: number }
  const seconds = body.idleTimeoutSeconds
  if (typeof seconds !== 'number' || seconds <= 0) throw new Error('自動ロックの時間（idleTimeoutSeconds）が分かりません')
  await page.clock.fastForward((seconds + 5) * 1000)
  await page.getByRole('dialog', { name: '画面ロック' }).waitFor()
}
