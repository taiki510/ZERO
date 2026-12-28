// 通し試験の共通の土台（#165）。どの試験でも、開ける先を手元で起動したアプリだけに限る（自動で効く）。
// 試験は @playwright/test ではなく、ここの test を使う。
import { test as base } from '@playwright/test'
import { albumDir, lastScreenName, recordResult, shotsIn, snap } from './album.ts'
import { restrictToApp } from './devApp.ts'

export { expect } from '@playwright/test'

export const test = base.extend<{ restrictedToApp: void; albumLastScreen: void }>({
  restrictedToApp: [
    async ({ context }, use) => {
      await restrictToApp(context)
      await use()
    },
    { auto: true },
  ],
  // 撮影集を作るとき（scripts/dev-app.sh album。#665）だけ：途中を撮っていない試験は最後の画面を（1366×768 だけ）撮り、どの試験も結果を記録する。
  // ふだんの通し試験では何もしない。page に頼るので、page より先に後始末される（page が閉じる前に撮れる）。
  albumLastScreen: [
    async ({ page }, use, testInfo) => {
      await use()
      if (albumDir() === undefined) return
      if (shotsIn(testInfo) === 0 && testInfo.status !== 'skipped' && !page.isClosed()) {
        // 撮れなくても試験の結果は変えない（撮影集の欠けとして残る）。撮れなかった理由は記録に出す（黙って欠かさない）。
        await snap(page, lastScreenName, testInfo).catch((e: unknown) => {
          console.error(`撮影集：最後の画面を撮れませんでした（${testInfo.title}）: ${e instanceof Error ? e.message : String(e)}`)
        })
      }
      recordResult(testInfo)
    },
    { auto: true },
  ],
})
