// 通信の出口（docs/specs/session-user-match.md 4.1・4.3、ADR-0067）。
//
// web/src で通信を呼ぶのは、このファイルの1か所だけにする（networkExit.acceptance.test.ts がソースを走査して止める）。
// 出口を通らない口があると、「この画面が表示している利用者」の申告が付かないため。
// ここでは要求に付けるものだけを決める。応答の読み方（401・403 など）は、呼び手に残す。
//
// 申告は認証の値ではない。誰の操作かは、サーバーが Cookie のセッションだけで決める。
// サーバーが申告とセッションを照らして断るのは、2つ目のPR（#1287 の照合）から。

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

/** 結び付きを消す。画面の試験だけが使い（共通の後始末は test-setup.ts に置く）、製品のコードからは呼ばない。 */
export function resetBoundUser(): void {
  boundUser = null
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
  readonly method?: 'GET' | 'POST' | 'PUT'
  /** 口ごとのヘッダー（本文の種類など）。トークンと利用者の申告は出口が付ける。 */
  readonly headers?: Readonly<Record<string, string>>
  readonly body?: BodyInit
  readonly signal?: AbortSignal
  /** ログインとセッションの確認だけが true にする：利用者を申告しない（利用者を替える口と、いまの Cookie の持ち主を尋ねる口のため）。 */
  readonly anonymous?: boolean
}

/** 要求を1つ送る。応答はそのまま返し、通信の失敗・取り消しの例外もそのまま投げる。 */
export function sendRequest(url: string, request: HttpRequest = {}): Promise<Response> {
  const { method = 'GET', headers, body, signal, anonymous = false } = request
  return fetch(url, {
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
}
