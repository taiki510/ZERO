// 通信の出口（docs/specs/session-user-match.md 4.1・4.3、ADR-0067）。
//
// web/src で通信を呼ぶのは、このファイルの1か所だけにする（networkExit.acceptance.test.ts がソースを走査して止める）。
// 出口を通らない口があると、「この画面が表示している利用者」の申告が付かないため。
// ここでは要求に付けるものだけを決める。応答の読み方（401・403 など）は、呼び手に残す。
//
// 申告は認証の値ではない。誰の操作かは、サーバーが Cookie のセッションだけで決める。サーバーは申告とセッションの利用者を照らし、
// 違えば（別のタブで別の利用者がログインして Cookie が入れ替わった）401 session-user-mismatch で断る。出口はそれを App に知らせる。

/** ページに結び付けた利用者。値は「医療機関コード/利用者ID」。まだ決まっていなければ null。 */
let boundUser: string | null = null

/**
 * ページを利用者に結び付ける。起動時のセッションの確認と、その後の最初のログインで App が呼ぶ。
 *
 * 一度結び付けたら書き換えない。書き換えると、同じタブで前の利用者の処理の続き（保存してから確定する、など）が
 * 後の利用者の申告で送られ、サーバーの照合を通る（4.3）。
 * 医療機関コードのない応答では結び付けない（推し量って補わない）。
 */
export function bindUser(user: { readonly tenantCode?: string; readonly userId: string }): void {
  if (boundUser !== null || user.tenantCode === undefined) return
  boundUser = `${user.tenantCode}/${user.userId}`
}

/**
 * ページが結び付いた利用者と違うか。ログイン・再認証が成功した利用者について App が尋ね、違えばページを読み込み直す（4.3）。
 * まだ誰にも結び付いていなければ false（最初のログイン）。医療機関コードのない応答は、同じ人と確かめられないので違うとみなす。
 */
export function isBoundToAnother(user: { readonly tenantCode?: string; readonly userId: string }): boolean {
  return boundUser !== null && boundUser !== `${user.tenantCode ?? ''}/${user.userId}`
}

/** 結び付きを消す。画面の試験だけが使い（共通の後始末は test-setup.ts に置く）、製品のコードからは呼ばない。 */
export function resetBoundUser(): void {
  boundUser = null
}

/** ログインの回。ログイン・再認証が成功するたびに進む（4.1）。前の回に送った要求の答えを、今の画面に当てないために使う。 */
let round = 0

export function loginRound(): number {
  return round
}

/** ログイン・再認証が成功した。session.ts の login だけが呼ぶ。 */
export function startLoginRound(): void {
  round += 1
}

/** 「利用者が替わった」と断られたときの受け手（App が1つだけ登録する）。 */
let notifyUserSwitched: (() => void) | null = null

/** 受け手を登録する。戻り値で外す。 */
export function onUserSwitched(listener: () => void): () => void {
  notifyUserSwitched = listener
  return () => {
    if (notifyUserSwitched === listener) notifyUserSwitched = null
  }
}

const mismatchType = 'urn:zero:problem:session-user-mismatch'

async function isUserMismatch(response: Response): Promise<boolean> {
  // 応答の本文は呼び手も読むので、写しを読む。
  const body: unknown = await response.clone().json().catch(() => null)
  return typeof body === 'object' && body !== null && (body as { type?: unknown }).type === mismatchType
}

/** 偽造リクエスト対策のトークン（サーバーが Cookie の XSRF-TOKEN で渡す）。なければ空。送るたびに読み直す。 */
function requestToken(): string {
  for (const part of document.cookie.split(';')) {
    const [name, ...rest] = part.trim().split('=')
    if (name === 'XSRF-TOKEN') return decodeURIComponent(rest.join('='))
  }
  return ''
}

export type HttpRequest = {
  /** 省くと GET。 */
  readonly method?: 'GET' | 'POST' | 'PUT' | 'PATCH'
  /** 口ごとのヘッダー（本文の種類など）。トークンと利用者の申告は出口が付ける。 */
  readonly headers?: Readonly<Record<string, string>>
  readonly body?: BodyInit
  readonly signal?: AbortSignal
  /** ログインとセッションの確認だけが true にする：利用者を申告しない（利用者を替える口と、いまの Cookie の持ち主を尋ねる口のため）。 */
  readonly anonymous?: boolean
}

/**
 * 要求を1つ送る。応答はそのまま返し、通信の失敗・取り消しの例外もそのまま投げる。
 *
 * 認証の要る口の 401 だけは、返す前に見る。
 * - 前のログインの回に送った要求の 401 は、通信の失敗と同じく例外にする。呼び手に 401 として渡すと、消えた画面の onUnauthorized が、
 *   ログインし直した後の正しい画面をログイン画面に戻し、入力が消える（HZ-110）。入れ替わりは、次の要求が今の Cookie で確かめるので見逃さない。
 *   type のない 401（前のセッションの失効）も同じ。
 * - 今の回の session-user-mismatch は、受け手（App）に知らせてから返す。401 を受ける所は画面に散らばっているので、ここで1回だけ知らせる。
 */
export async function sendRequest(url: string, request: HttpRequest = {}): Promise<Response> {
  const { method = 'GET', headers, body, signal, anonymous = false } = request
  const sentIn = round
  const response = await fetch(url, {
    method,
    credentials: 'same-origin',
    headers: {
      ...headers,
      ...(method === 'GET' ? {} : { 'X-XSRF-TOKEN': requestToken() }),
      ...(anonymous || boundUser === null ? {} : { 'X-Zero-Screen-User': boundUser }),
    },
    ...(body === undefined ? {} : { body }),
    ...(signal === undefined ? {} : { signal }),
  })
  if (anonymous || response.status !== 401) return response
  const mismatch = await isUserMismatch(response)
  if (sentIn !== round) throw new Error('前のログインの回に送った要求の応答です')
  if (mismatch) notifyUserSwitched?.()
  return response
}
