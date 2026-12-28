// 撮影集の撮影（support/album.ts の snap）を、本物のブラウザで確かめる（#1343）。
// snap は撮影集を作るときだけ動くので、ふだんの通し試験では壊れても気づけない。ここでは撮影の置き場を試験の中だけで渡して動かす。
import { existsSync, mkdirSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import { albumDir, albumSizes, lastScreenName, sizeLabel, snap } from './support/album.ts'
import { appUrl } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

test('#1343：ページの時計を止めたままでも、撮影が時間切れにならずに終わり、場面は2つの大きさ・最後の画面は 1366×768 だけが残り、画面の大きさは元に戻る', async ({ page }, testInfo) => {
  test.setTimeout(30_000)
  await page.clock.install()
  await page.goto(appUrl())
  await page.getByRole('form', { name: 'ログイン' }).waitFor()
  await page.clock.pauseAt(new Date(Date.now() + 60_000))
  // 前提：時計は止まっている（requestAnimationFrame は呼ばれない）。止まっていなければ、この試験は確かめたいことを確かめていない
  const ticked = await page.evaluate(
    () =>
      new Promise<boolean>((resolve) => {
        requestAnimationFrame(() => resolve(true))
        const observer = new IntersectionObserver((_, o) => {
          o.disconnect()
          resolve(false)
        })
        observer.observe(document.documentElement)
      }),
  )
  expect(ticked, '時計が止まっていない').toBe(false)

  const before = page.viewportSize()
  const dir = testInfo.outputPath('album')
  mkdirSync(dir, { recursive: true })
  const saved = albumDir()
  process.env.ZERO_ALBUM_DIR = dir
  try {
    await snap(page, 'scene')
    await snap(page, lastScreenName)
  } finally {
    // 後始末の「最後の画面」（support/test.ts）が、本物の撮影集の置き場を見るように戻す
    if (saved === undefined) delete process.env.ZERO_ALBUM_DIR
    else process.env.ZERO_ALBUM_DIR = saved
  }
  const folder = join(dir, 'flows', 'album-snap')
  expect(existsSync(folder)).toBe(true)
  expect(readdirSync(folder).sort()).toEqual([
    ...albumSizes.map((s) => `01-01-scene-${sizeLabel(s)}.png`),
    '01-02-last-1366x768.png',
  ])
  expect(page.viewportSize()).toEqual(before)
})
