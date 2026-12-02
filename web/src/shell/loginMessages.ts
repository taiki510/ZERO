// ログイン画面とロック画面で出す、ログインの失敗の知らせ（#83・#146）。
import { TooManyRequestsError, UnauthorizedError } from '../auth/session'

/**
 * ログインに失敗したときの知らせ。利用者IDがないのか、パスワードが違うのかを分けて出さない
 * （利用者IDの有無を外から探れないようにするため）。
 */
export const loginFailedMessage = 'ログインできませんでした。入力した内容を確かめてください。'
export const loginUnavailableMessage = 'ログインできませんでした。時間をおいてもう一度試してください。'

/**
 * ログインの入口の回数の上限に当たったとき（429。authentication.md 12.4節「画面」）。401 とは別の文にする（429 は利用者IDの実在の
 * 手がかりにならない）。受付や看護師が繰り返し押して上限を使い切るのを減らし、攻撃が続いていることに院内で早く気づけるよう、
 * 管理者に知らせることを添える。自動では送り直さない。
 */
export function tooManyRequestsMessage(retryAfterSeconds: number | null): string {
  const wait = retryAfterSeconds === null ? '' : `（約${retryAfterSeconds}秒）`
  return `しばらく待ってから試してください${wait}。続くときは管理者に知らせてください。`
}

/** ログインの失敗を、画面に出す文にする（ログイン画面とロック画面で同じ）。 */
export function loginErrorMessage(e: unknown): string {
  if (e instanceof UnauthorizedError) return loginFailedMessage
  if (e instanceof TooManyRequestsError) return tooManyRequestsMessage(e.retryAfterSeconds)
  return loginUnavailableMessage
}

