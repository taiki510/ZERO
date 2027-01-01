// 通し試験の共通の土台（#165）。どの試験でも、開ける先を手元で起動したアプリだけに限る（自動で効く）。
// 試験は @playwright/test ではなく、ここの test を使う。
import { test as base } from '@playwright/test'
import { albumDir, blankShotsIn, lastScreenName, recordResult, saveCapture, shotsIn } from './album.ts'
import { watchLastScreen } from './albumLast.ts'
import { restrictToApp } from './devApp.ts'

export { expect } from '@playwright/test'

export const test = base.extend<{ restrictedToApp: void; settledRoutes: void; albumLastScreen: void }>({
  // 試験の本体が終わった後も、画面の読み直しを受けた応答の差し替え（page.route）が途中のことがある。そのままコンテキストが閉じると
  // route.fetch() の応答が捨てられ、差し替えの中の json() が落ちて、通った試験が失敗になる（#1567）。
  // 閉じる前に差し替えを外し、途中のものの失敗は捨てる（本体の間に起きた失敗は、今までどおり試験が落ちる）。待たないのは、
  // 試験が放すまで返さない差し替えがあると終わらないため。コンテキストの差し替え（開ける先の限定）は外さない。
  // browser.newContext で自分で作ったコンテキストは、ここには入らないので、閉じる側で同じことをする。
  settledRoutes: [
    async ({ context }, use) => {
      await use()
      for (const page of context.pages()) await page.unrouteAll({ behavior: 'ignoreErrors' })
    },
    { auto: true },
  ],
  restrictedToApp: [
    async ({ context }, use) => {
      await restrictToApp(context)
      await use()
    },
    { auto: true },
  ],
  // 撮影集を作るとき（scripts/dev-app.sh album。#665）だけ：途中を撮っていない試験は最後の画面を（1366×768 だけ）撮り、どの試験も結果を記録する。
  // 撮るのは職員が使っていたページ（選び方は albumLast.ts）。空白の画像が撮れたら、試験を失敗にして、撮影集を作る処理を失敗で終える（#1602）。
  // ふだんの通し試験では何もしない。page に頼るので、page より先に後始末される（page が閉じる前に撮れる）。
  albumLastScreen: [
    // settledRoutes に頼るのは順番のため：後始末は逆順なので、最後の画面を撮った後に差し替えを外す
    async ({ page, browser, settledRoutes }, use, testInfo) => {
      void settledRoutes
      if (albumDir() === undefined) {
        await use()
        return
      }
      // 撮れなくても試験の結果は変えない（撮影集の欠けとして残る）。撮れなかった理由は記録に出す（黙って欠かさない）。
      const warn = (reason: string): void => console.error(`撮影集：最後の画面を撮れませんでした（${testInfo.title}）: ${reason}`)
      const watch = watchLastScreen(page, browser, () => shotsIn(testInfo) === 0, warn)
      await use()
      watch.stop()
      if (shotsIn(testInfo) === 0 && testInfo.status !== 'skipped') {
        try {
          const shot = await watch.take()
          if (shot !== undefined) saveCapture(shot, lastScreenName, testInfo)
        } catch (e) {
          warn(e instanceof Error ? e.message : String(e))
        }
      }
      recordResult(testInfo)
      const blank = blankShotsIn(testInfo)
      if (blank.length > 0) throw new Error(`撮影集：空白（全部が同じ色）の画面が撮れました（場面：${blank.join('、')}）`)
    },
    { auto: true },
  ],
})
