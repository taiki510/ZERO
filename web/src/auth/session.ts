// 認証のAPIを呼ぶ部分（画面側）。
//
// 認証の処理そのもの（パスワードの照合、二要素、セッションの発行・失効）は #83（T-11）でサーバーに作る。
// ADR-0005 のとおり、セッションは ASP.NET Core の Cookie で持ち、ブラウザには長期のトークンもパスワードも残さない。
// ここで受け取る権限の一覧と自動ロックの時間は、画面の出し分けと画面のロックに使うだけで、
// 許可するかどうか・セッションが有効かどうかの判断は、すべてサーバーが行う。
//
// API の形は #93 の受入テストで仮定したもの。#83 の設計で変われば、ここを合わせる。
//   GET  /api/auth/session ：ログイン済みなら 200 と Session、未ログイン・失効は 401
//   POST /api/auth/login   ：body { userId, password }。成功は 200 と Session、失敗は 401

/** ログイン中の利用者の情報。サーバーの応答を検証したものだけをこの型にする。 */
export type Session = {
  readonly userId: string
  readonly displayName: string
  readonly permissions: readonly string[]
  /** 操作がないときに画面をロックするまでの秒数。医療機関ごとの設定でサーバーが決める。 */
  readonly idleTimeoutSeconds: number
}

/** サーバーが「認証されていない」（401）と答えたことを表す。 */
export class UnauthorizedError extends Error {
  constructor() {
    super('認証されていません')
    this.name = 'UnauthorizedError'
  }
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

/**
 * サーバーの応答を Session として検証する。形が違えば例外にし、推測で補わない。
 * 自動ロックの時間が読めないときに既定値で補うと、医療機関が短くした設定が黙って長くなるため。
 */
export function parseSession(value: unknown): Session {
  if (!isRecord(value)) throw new UnexpectedResponseError('セッションの応答の形が違います')
  const { userId, displayName, permissions, idleTimeoutSeconds } = value
  if (typeof userId !== 'string' || userId === '') {
    throw new UnexpectedResponseError('セッションの応答に利用者IDがありません')
  }
  if (typeof displayName !== 'string') {
    throw new UnexpectedResponseError('セッションの応答に表示名がありません')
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
  return { userId, displayName, permissions: [...permissions], idleTimeoutSeconds }
}

async function readSession(response: Response): Promise<Session> {
  if (response.status === 401) throw new UnauthorizedError()
  if (!response.ok) throw new UnexpectedResponseError(`HTTP ${response.status}`)
  return parseSession(await response.json())
}

/** いまのセッションを問い合わせる。未ログイン・失効なら UnauthorizedError。 */
export async function fetchSession(signal?: AbortSignal): Promise<Session> {
  const response = await fetch('/api/auth/session', { signal, credentials: 'same-origin' })
  return readSession(response)
}

/**
 * ログインする。失敗（401）なら UnauthorizedError。
 * パスワードは送るだけで、保存領域（localStorage・sessionStorage・Cookie）には書かない。
 */
export async function login(userId: string, password: string): Promise<Session> {
  const response = await fetch('/api/auth/login', {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ userId, password }),
  })
  return readSession(response)
}
