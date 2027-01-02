// ログイン画面とロック画面で出す、ログインの失敗の知らせ（#83・#146）。
import { EnvironmentNotOpenError, TooManyRequestsError, UnauthorizedError } from '../auth/session'
import type { NoticeKind } from '../ui'

/**
 * ログインに失敗したときの知らせ。利用者IDがないのか、パスワードが違うのかを分けて出さない
 * （利用者IDの有無を外から探れないようにするため）。
 */
export const loginFailedMessage =
  'ログインできませんでした。医療機関コードと利用者IDを確かめて、パスワードとワンタイムコードを入れ直してください。'
/** ロック画面の再認証の 401。利用者IDはこの画面では直せないので、文を分ける。 */
export const reauthFailedMessage = 'ログインできませんでした。パスワードとワンタイムコードを入れ直してください。'
export const loginUnavailableMessage = 'ログインできませんでした。時間をおいて、パスワードとワンタイムコードを入れ直してください。'

/**
 * ログインの入口の回数の上限に当たったとき（429。authentication.md 12.4節「画面」）。401 とは別の文にする（429 は利用者IDの実在の
 * 手がかりにならない）。受付や看護師が繰り返し押して上限を使い切るのを減らし、攻撃が続いていることに院内で早く気づけるよう、
 * 管理者に知らせることを添える。自動では送り直さない。
 */
export function tooManyRequestsMessage(retryAfterSeconds: number | null): string {
  const wait = retryAfterSeconds === null ? '' : `（約${retryAfterSeconds}秒）`
  return `しばらく待ってから試してください${wait}。続くときは管理者に知らせてください。`
}

/**
 * 戻した環境の確かめが終わっていないとき（#1643 の画面の設計 2節）。入力の誤りではないので、理由を注意の形で出す。見直し役の打ち間違いにも同じ答えが返る。
 * 「バックアップから戻した」とは書かない（移し替えの後などでも同じ門が閉じる）。1366×660 で［ログイン］まで見える長さなので、変えるときは測り直す。
 */
const environmentNotOpenParagraphs = [
  'いまは、確かめを行う管理者だけがログインできます。この ZERO は、使い始める前の確かめが終わっていません。いつ使えるようになるかは、管理者に尋ねてください。',
  '確かめを行う管理者は、パスワードとワンタイムコードを入れ直してください。',
]

/** ログインの失敗の知らせ。段落が2つ以上のことがある。 */
export type LoginFailure = { readonly kind: NoticeKind; readonly paragraphs: readonly string[] }

export const loginFailureOf = (e: unknown, unauthorizedMessage?: string): LoginFailure =>
  e instanceof EnvironmentNotOpenError ? { kind: 'warning', paragraphs: environmentNotOpenParagraphs } : { kind: 'error', paragraphs: [loginErrorMessage(e, unauthorizedMessage)] }

/** ログインの失敗を、画面に出す文にする（ログイン画面とロック画面で同じ。401 の文だけは画面ごと）。 */
export function loginErrorMessage(e: unknown, unauthorizedMessage: string = loginFailedMessage): string {
  if (e instanceof UnauthorizedError) return unauthorizedMessage
  if (e instanceof TooManyRequestsError) return tooManyRequestsMessage(e.retryAfterSeconds)
  return loginUnavailableMessage
}

