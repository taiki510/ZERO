// 台帳の窓（登録する・終える・主担当を変える）の、応答を待つ上限（docs/specs/care-enrollment.md 11.5・11.6、#825）。
import { NetworkError } from '../../patients/api'

/** 応答を待つ上限。これを過ぎたら「分かりません」にする（止まった通信で窓を閉じられないままにしない）。 */
const SEND_LIMIT_MS = 30_000

/** 上限までに答えがなければ、通信の失敗と同じ扱いにする。後から届いた答えは使われない。 */
export function limited<T>(promise: Promise<T>): Promise<T> {
  let timer = 0
  const limit = new Promise<never>((_, reject) => {
    timer = window.setTimeout(() => reject(new NetworkError()), SEND_LIMIT_MS)
  })
  return Promise.race([promise, limit]).finally(() => window.clearTimeout(timer))
}
