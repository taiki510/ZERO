// #1363（リスクA）の実装前の受入テストの共通の部品：再読み込み・タブを閉じる・戻るのときの、ブラウザの確かめ（beforeunload）。qa が書いた。
// ブラウザは、beforeunload の受け手が既定の動きを止めた（preventDefault）ときだけ確かめの窓を出す。jsdom は窓を出さないので、止めたかどうかを見る。
// 設計（#1363 の【画面の設計】1節）は「preventDefault」とは書いていないが、標準（HTML の beforeunload）で確かめを出す方法はこれである（文字の returnValue は古い書き方で、数えない）。
// 実際のブラウザの窓は web/e2e/leave-site.e2e.ts で確かめる。
// ファイルの名前が *.test.ts なのは questionnaires/testkit.test.tsx と同じ理由（CI が、ほかの名前の試験の部品を実装と数えるため）。
import { act, waitFor } from '@testing-library/react'
import { describe, expect, it } from 'vitest'

/** 今この瞬間に再読み込み・閉じる・戻るをしたら、ブラウザの確かめが出るか。 */
export function asksBeforeUnload(): boolean {
  const event = new Event('beforeunload', { cancelable: true })
  window.dispatchEvent(event)
  return event.defaultPrevented
}

/** 確かめが出る（入力を枠に知らせるのが描画の後でもよいように待つ）。 */
export const expectAsks = (where: string) => waitFor(() => expect(asksBeforeUnload(), `${where}：再読み込み・閉じる・戻るで、ブラウザの確かめが出ない`).toBe(true))

/** 確かめが出ない（遅れて出るようにもならない）。 */
export async function expectNoAsk(where: string): Promise<void> {
  await waitFor(() => expect(asksBeforeUnload(), `${where}：入力がないのに、ブラウザの確かめが出る`).toBe(false))
  await act(async () => new Promise((r) => setTimeout(r, 30)))
  expect(asksBeforeUnload(), `${where}：入力がないのに、後からブラウザの確かめが出るようになった`).toBe(false)
}

if (expect.getState().testPath?.endsWith('leaveSite.test.ts') === true)
  describe('試験の部品：ブラウザの確かめが出るかを、受け手が既定の動きを止めたかで見分ける', () => {
    it('受け手がなければ出ない。読むだけの受け手でも出ない。止める受け手があれば出て、外せば出ない', async () => {
      const read = () => undefined
      const stop = (e: Event) => e.preventDefault()
      await expectNoAsk('受け手なし')
      window.addEventListener('beforeunload', read)
      await expectNoAsk('読むだけ')
      window.addEventListener('beforeunload', stop)
      await expectAsks('止める')
      window.removeEventListener('beforeunload', stop)
      await expectNoAsk('外した後')
      window.removeEventListener('beforeunload', read)
    })
  })
