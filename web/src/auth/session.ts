// 認証のAPIを呼ぶ部分（画面側）。
//
// 認証の処理そのもの（パスワードの照合、二要素、セッションの発行・失効・ロック）はサーバー（#83）が行う。
// ADR-0005 のとおり、セッションは ASP.NET Core の Cookie で持ち、ブラウザには長期のトークンもパスワードも残さない。
// ここで受け取る権限の一覧と自動ロックの時間は、画面の出し分けと画面のロックに使うだけで、
// 許可するかどうか・セッションが有効かどうか・ロック中かどうかの判断は、すべてサーバーが行う。
//
// API の形（docs/specs/authentication.md 7節）
//   GET  /api/auth/session ：ログイン済みなら 200 と Session（職種の名前 roles を含む）、ロック中は 200 と { locked: true, userId, tenantCode }、
//                            新しいパスワードが要る（管理者の再設定の後）なら 403 と { passwordChangeRequired: true, userId, tenantCode }、
//                            未ログイン・失効は 401。偽造リクエスト対策のトークンを Cookie（XSRF-TOKEN）で渡す
//   POST /api/auth/login   ：body { tenantCode, userId, password, secondFactorCode }。成功は 200 と Session、
//                            新しいパスワードが要るなら 403、失敗は 401。戻した環境の確かめが終わっていない医療機関では、
//                            見直し役の正しい入力のほかはすべて 403（type が environment-not-open。#1643）
//   POST /api/auth/lock    ：サーバーのセッションをロックする（204）
//   POST /api/auth/activity：画面で操作が続いていることを知らせ、サーバーの無操作の時刻を進める（204。失効なら 401、ロック中は 403）
//   POST /api/auth/logout  ：サーバーのセッションを終える（204）
//   POST /api/auth/password：body { currentPassword, newPassword }（204）
// POST にはヘッダー X-XSRF-TOKEN（Cookie の XSRF-TOKEN の値）を付ける（ログインの偽造の対策を含む）。
// このヘッダーと、画面が表示している利用者の申告（X-Zero-Screen-User）は、通信の出口（http.ts）が付ける。
// ログインとセッションの確認には、利用者を申告しない（docs/specs/session-user-match.md 4.1 の1）。
import { loginRound, sendRequest, startLoginRound } from './http'

/**
 * 写しから戻した環境であること（db-backup-restore.md 6.2、authentication.md 7.1節。#1643）。始めからの環境では null。
 * reviewing は使い始める前の見直しの間（見直し役の管理者だけが入れる）で、restoredTo（戻した時点）が分からないことがある。open は全員が使う段。
 */
export type RestoredEnvironment =
  | { readonly phase: 'reviewing'; readonly restoredTo: string | null }
  | { readonly phase: 'open'; readonly restoredTo: string }

/** ログイン中の利用者の情報。サーバーの応答を検証したものだけをこの型にする。 */
export type Session = {
  readonly userId: string
  readonly displayName: string
  /** 自分の職員ID（authentication.md 7.1節）。「あなたが入力しました」を、表示名でなくIDの一致で決めるため（#546）。ない応答もありうる。 */
  readonly staffId?: string
  /** ログインした医療機関のコード。ロック画面の再認証に使う。 */
  readonly tenantCode?: string
  /**
   * 利用者の職種の名前（physician・nurse・dietitian・clerk・admin。authentication.md 7.1節）。帯1に出す（UI-2-2）。
   * 権限の一覧から推し量らず、サーバーが返した職種だけを使う。職種のない利用者は空。
   */
  readonly roles: readonly string[]
  readonly permissions: readonly string[]
  /** 操作がないときに画面をロックするまでの秒数。医療機関ごとの設定でサーバーが決める。 */
  readonly idleTimeoutSeconds: number
  readonly environment: RestoredEnvironment | null
}

/** サーバーが「認証されていない」（401）と答えたことを表す。 */
export class UnauthorizedError extends Error {
  constructor() {
    super('認証されていません')
    this.name = 'UnauthorizedError'
  }
}

/**
 * 戻した環境の確かめが終わっていないので、この医療機関ではまだログインできない（403 environment-not-open。#1643）。
 * パスワードの正誤・利用者の有無によらず同じ答えなので、入力の誤りとしては知らせない。
 */
export class EnvironmentNotOpenError extends Error {
  constructor() {
    super('使い始める前の確かめが終わっていません')
    this.name = 'EnvironmentNotOpenError'
  }
}

/**
 * サーバーが回数・同時実行数の上限に当たったと答えた（429。#146、authentication.md 12.4節）ことを表す。
 * どの上限に当たったか、利用者IDが実在するかは表さない。自動では送り直さない。
 */
export class TooManyRequestsError extends Error {
  /** 待つ秒数の目安（応答の Retry-After）。読めなければ null。 */
  readonly retryAfterSeconds: number | null
  constructor(retryAfterSeconds: number | null) {
    super('しばらく待ってから試してください')
    this.name = 'TooManyRequestsError'
    this.retryAfterSeconds = retryAfterSeconds
  }
}

/** Retry-After（秒の整数）を読む。日付の形や読めない値は null（推測で補わない）。 */
export function parseRetryAfter(value: string | null): number | null {
  if (value === null || !/^\d{1,6}$/.test(value.trim())) return null
  const seconds = Number.parseInt(value.trim(), 10)
  return seconds > 0 ? seconds : null
}

/** サーバーから想定外の応答が来たことを表す。中身は画面に出さない。 */
export class UnexpectedResponseError extends Error {
  constructor(message: string) {
    super(message)
    this.name = 'UnexpectedResponseError'
  }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

/**
 * 自動ロックの時間の上限（秒）。医療機関ごとの設定 `auth.idle_lock_after` の範囲（1〜60分、
 * docs/specs/tenant-settings.md）の上端に合わせる。これより長い値は設定として受け付けない値なので、
 * 応答の誤りとして扱う。上限がないと、setTimeout の上限（2^31−1 ミリ秒）を超えた値ですぐ発火し、
 * 業務画面に入った直後にロックし続けることにもなる。
 */
export const maxIdleTimeoutSeconds = 60 * 60

/** 戻した環境のこと。項目がない・知らない段・読めない時刻は誤りにする（黙って札を消すと、失われた記録をないものと読む）。 */
function parseEnvironment(value: unknown): RestoredEnvironment | null {
  if (value === null) return null
  if (isRecord(value)) {
    const { phase, restoredTo } = value
    if (typeof restoredTo === 'string' && !Number.isNaN(Date.parse(restoredTo)) && (phase === 'reviewing' || phase === 'open')) return { phase, restoredTo }
    if (restoredTo === null && phase === 'reviewing') return { phase, restoredTo }
  }
  throw new UnexpectedResponseError('セッションの応答の環境の形が違います')
}

/**
 * サーバーの応答を Session として検証する。形が違えば例外にし、推測で補わない。
 * 自動ロックの時間が読めないときに既定値で補うと、医療機関が短くした設定が黙って長くなるため。
 */
export function parseSession(value: unknown): Session {
  if (!isRecord(value)) throw new UnexpectedResponseError('セッションの応答の形が違います')
  const { userId, displayName, staffId, tenantCode, roles, permissions, idleTimeoutSeconds, environment } = value
  if (typeof userId !== 'string' || userId === '') {
    throw new UnexpectedResponseError('セッションの応答に利用者IDがありません')
  }
  if (typeof displayName !== 'string') {
    throw new UnexpectedResponseError('セッションの応答に表示名がありません')
  }
  if (staffId !== undefined && staffId !== null && typeof staffId !== 'string') {
    throw new UnexpectedResponseError('セッションの応答の職員IDの形が違います')
  }
  if (tenantCode !== undefined && typeof tenantCode !== 'string') {
    throw new UnexpectedResponseError('セッションの応答の医療機関コードの形が違います')
  }
  // 職種がない応答は誤りとして扱う（帯1に職種を出せないまま業務画面に進めない。UI-2-2）。空の配列は「職種なし」として受け取る。
  if (!Array.isArray(roles) || !roles.every((r): r is string => typeof r === 'string' && r !== '')) {
    throw new UnexpectedResponseError('セッションの応答の職種の形が違います')
  }
  if (!Array.isArray(permissions) || !permissions.every((p): p is string => typeof p === 'string')) {
    throw new UnexpectedResponseError('セッションの応答の権限の形が違います')
  }
  if (
    typeof idleTimeoutSeconds !== 'number' ||
    !Number.isInteger(idleTimeoutSeconds) ||
    idleTimeoutSeconds <= 0 ||
    idleTimeoutSeconds > maxIdleTimeoutSeconds
  ) {
    throw new UnexpectedResponseError('セッションの応答の自動ロックの時間が不正です')
  }
  return {
    userId,
    displayName,
    ...(typeof staffId === 'string' ? { staffId } : {}),
    ...(tenantCode === undefined ? {} : { tenantCode }),
    roles: [...roles],
    permissions: [...permissions],
    idleTimeoutSeconds,
    environment: parseEnvironment(environment),
  }
}

/** ロック中・新しいパスワードが要るときに、サーバーが答える利用者（氏名・権限は答えない）。 */
export type PendingUser = { readonly userId: string; readonly tenantCode?: string }

/** サーバーのセッションの状態。画面はこれだけに従う（ロックの強制はサーバー。web-shell.md 2.1節）。 */
export type SessionState =
  | { readonly kind: 'active'; readonly session: Session }
  | { readonly kind: 'locked'; readonly user: PendingUser }
  | { readonly kind: 'passwordChange'; readonly user: PendingUser }

/** サーバーが答えた、いまの Cookie の持ち主。 */
export function userOf(state: SessionState): PendingUser {
  return state.kind === 'active' ? state.session : state.user
}

/**
 * 画面が表示している利用者と、サーバーが答えた利用者が違うか（別のタブで別の利用者がログインすると、Cookie が全部のタブで入れ替わる）。
 * 医療機関コードも比べる（別の医療機関に同じ利用者ID がある）。セッションの問い合わせの答えは、どれもこの関数で照らす
 * （docs/specs/session-user-match.md 4.2）。
 */
export function isAnotherUser(shown: PendingUser, answered: PendingUser): boolean {
  return shown.userId !== answered.userId || shown.tenantCode !== answered.tenantCode
}

/** 管理者の再設定の後で、新しいパスワードを決める必要があることを表す（403）。 */
export class PasswordChangeRequiredError extends Error {
  readonly user: PendingUser
  constructor(user: PendingUser) {
    super('新しいパスワードを決める必要があります')
    this.name = 'PasswordChangeRequiredError'
    this.user = user
  }
}

function parsePendingUser(value: Record<string, unknown>): PendingUser {
  const { userId, tenantCode } = value
  if (typeof userId !== 'string' || userId === '') throw new UnexpectedResponseError('応答に利用者IDがありません')
  if (tenantCode !== undefined && typeof tenantCode !== 'string') throw new UnexpectedResponseError('応答の医療機関コードの形が違います')
  return tenantCode === undefined ? { userId } : { userId, tenantCode }
}

async function readState(response: Response): Promise<SessionState> {
  if (response.status === 401) throw new UnauthorizedError()
  if (response.status === 429) throw new TooManyRequestsError(parseRetryAfter(response.headers.get('Retry-After')))
  if (response.status === 403) {
    const body: unknown = await response.json().catch(() => null)
    if (isRecord(body) && body.passwordChangeRequired === true) return { kind: 'passwordChange', user: parsePendingUser(body) }
    if (isRecord(body) && body.type === 'urn:zero:problem:environment-not-open') throw new EnvironmentNotOpenError()
    throw new UnexpectedResponseError('HTTP 403')
  }
  if (!response.ok) throw new UnexpectedResponseError(`HTTP ${response.status}`)
  const body: unknown = await response.json()
  if (isRecord(body) && body.locked === true) return { kind: 'locked', user: parsePendingUser(body) }
  return { kind: 'active', session: parseSession(body) }
}

/** いまのセッションの状態を問い合わせる。未ログイン・失効なら UnauthorizedError。 */
export async function fetchSessionState(signal?: AbortSignal): Promise<SessionState> {
  const response = await sendRequest('/api/auth/session', { signal, anonymous: true })
  return readState(response)
}

/**
 * 出ている画面のために、いまのセッションの状態を尋ね直す。尋ねた後にログイン・再認証があれば、答え（401 を含む）は前の回のものなので
 * null を返し、呼び手は何もしない（docs/specs/session-user-match.md 4.1）。
 */
export async function askSessionState(): Promise<SessionState | null> {
  const askedIn = loginRound()
  try {
    const state = await fetchSessionState()
    return askedIn === loginRound() ? state : null
  } catch (error: unknown) {
    if (askedIn !== loginRound()) return null
    throw error
  }
}

function post(url: string, body: unknown = {}, anonymous = false): Promise<Response> {
  return sendRequest(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), anonymous })
}

/** ログインの入力。パスワードとワンタイムコードは送るだけで、保存領域（localStorage・sessionStorage・Cookie）には書かない。 */
export type Credentials = {
  readonly tenantCode: string
  readonly userId: string
  readonly password: string
  readonly secondFactorCode: string
}

/**
 * 偽造リクエスト対策のトークンを取り直す（GET /api/auth/session の応答の Cookie で渡る）。応答の中身は使わない。
 * トークンはサーバーのセッションに結びつくので、ロック画面を出している間にサーバーのセッションが失効すると、
 * 手元のトークンは合わなくなる（ログイン・ログアウトが 400 のまま通らない。PR #115 のコードレビュー必須1）。
 * 認証なしで受け付ける POST（ログイン・ログアウト）は、送る前に必ずこれを呼ぶ。認証が要る POST（ロック・操作の知らせ・
 * パスワードの変更）は、失効の後は認可が先に 401 にするので取り直さない（401 でログイン画面に移る）。
 */
async function refreshRequestToken(): Promise<void> {
  await sendRequest('/api/auth/session', { anonymous: true })
}

/**
 * ログインする。失敗（401）なら UnauthorizedError、新しいパスワードが要るなら PasswordChangeRequiredError。
 * ロック中の再認証も同じ入口で行う（同じ利用者ならロックが解ける。別の利用者なら新しいセッションになる）。
 * 送る前に、いまのサーバーのセッションに合ったトークンを取り直す。
 */
export async function login(credentials: Credentials): Promise<Session> {
  await refreshRequestToken()
  const state = await readState(await post('/api/auth/login', credentials, true))
  startLoginRound()
  if (state.kind === 'passwordChange') throw new PasswordChangeRequiredError(state.user)
  if (state.kind !== 'active') throw new UnexpectedResponseError('ログインの応答の形が違います')
  return state.session
}

/** サーバーのセッションをロックする（web-shell.md 3節の必須事項1）。失敗は呼び出し側に例外で返す。 */
export async function lockSession(): Promise<void> {
  const response = await post('/api/auth/lock')
  if (!response.ok) throw new UnexpectedResponseError(`HTTP ${response.status}`)
}

/**
 * 画面で操作が続いていることをサーバーに知らせ、無操作の時刻を進める（authentication.md 3.3節の5）。
 * 失効していれば UnauthorizedError。そのほかの失敗（ロック中の 403、通信の失敗）は例外にする。
 */
export async function reportActivity(): Promise<void> {
  const response = await post('/api/auth/activity')
  if (response.status === 401) throw new UnauthorizedError()
  if (!response.ok) throw new UnexpectedResponseError(`HTTP ${response.status}`)
}

/**
 * サーバーのセッションを終える（「別の利用者でログインする」。必須事項2）。失敗は例外。
 * ロック画面を出している間にサーバーのセッションが失効していても終えられるように、送る前にトークンを取り直す
 * （ログインと同じ原因。PR #115 のコードレビュー2回目の必須1）。
 */
export async function logout(): Promise<void> {
  await refreshRequestToken()
  const response = await post('/api/auth/logout')
  if (!response.ok) throw new UnexpectedResponseError(`HTTP ${response.status}`)
}

/** 本人のパスワードを変える。いまの（仮の）パスワードが合わなければ UnauthorizedError、新しいパスワードが条件に合わなければ例外。 */
export async function changePassword(currentPassword: string, newPassword: string): Promise<void> {
  const response = await post('/api/auth/password', { currentPassword, newPassword })
  if (response.status === 403) throw new UnauthorizedError()
  if (!response.ok) throw new UnexpectedResponseError(`HTTP ${response.status}`)
}
