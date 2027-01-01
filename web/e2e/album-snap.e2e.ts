// 撮影集の撮影（support/album.ts の snap）を、本物のブラウザで確かめる（#1343）。
// snap は撮影集を作るときだけ動くので、ふだんの通し試験では壊れても気づけない。ここでは撮影の置き場を試験の中だけで渡して動かす。
import { existsSync, mkdirSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import type { Browser, Page } from '@playwright/test'
import { albumDir, albumSizes, blankShotsIn, capture, lastScreenName, saveCapture, sizeLabel, snap } from './support/album.ts'
import { watchLastScreen } from './support/albumLast.ts'
import { appUrl, restrictToApp } from './support/devApp.ts'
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
  await withAlbum(dir, async () => {
    await snap(page, 'scene')
    await snap(page, lastScreenName)
  })
  const folder = join(dir, 'flows', 'album-snap')
  expect(existsSync(folder)).toBe(true)
  expect(readdirSync(folder).sort()).toEqual([
    ...albumSizes.map((s) => `01-01-scene-${sizeLabel(s)}.png`),
    '01-02-last-1366x768.png',
  ])
  expect(page.viewportSize()).toEqual(before)
})

/** 撮影集の置き場を試験の中だけで渡して、fn を動かす。後始末の「最後の画面」（support/test.ts）は、元の置き場を見る。 */
async function withAlbum(dir: string, fn: () => Promise<void>): Promise<void> {
  mkdirSync(dir, { recursive: true })
  const saved = albumDir()
  process.env.ZERO_ALBUM_DIR = dir
  try {
    await fn()
  } finally {
    if (saved === undefined) delete process.env.ZERO_ALBUM_DIR
    else process.env.ZERO_ALBUM_DIR = saved
  }
}
const loginForm = (page: Page) => page.getByRole('form', { name: 'ログイン' })
/** 別の枠で、職員の代わりに、欄に印を入れたログイン画面を開く。 */
async function openStaff(browser: Browser, mark: string): Promise<Page> {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 660 } })
  await restrictToApp(context)
  const staff = await context.newPage()
  await staff.goto('/')
  await loginForm(staff).getByLabel('利用者ID').fill(mark)
  return staff
}
const unexpected = (reason: string): void => {
  throw new Error(reason)
}

test('#1602：別の枠で職員を開いて閉じた試験の最後の画面は、白い既定のページでなく、最後に使っていた職員のページになる。ログイン画面は空白としない', async ({ page, browser }) => {
  const watch = watchLastScreen(page, browser, () => true, unexpected)
  try {
    const first = await openStaff(browser, 'kakuu-first')
    const second = await openStaff(browser, 'kakuu-second')
    const expected = await capture(second, lastScreenName)
    // 先に閉じても、後から閉じても、最後に使っていたほうが残る
    await second.context().close()
    await first.context().close()
    const shot = await watch.take()
    expect(shot?.map((s) => [s.size, s.blank])).toEqual([['1366x768', false]])
    expect(shot?.[0]?.image.equals(expected[0]?.image as Buffer), '最後に使っていた職員の画面でない').toBe(true)

    // 既定のページでもアプリを開けば、今までどおり既定のページを撮る
    await page.goto('/')
    await loginForm(page).getByLabel('利用者ID').fill('kakuu-default')
    const own = await capture(page, lastScreenName)
    expect((await watch.take())?.[0]?.image.equals(own[0]?.image as Buffer), '既定のページの画面でない').toBe(true)
  } finally {
    watch.stop()
  }
})

test('#1602：アプリを開いた後に白いページで終わると空白として記録し、画像は置かない。アプリを開かない試験の空のページは撮らない', async ({ page, browser }, testInfo) => {
  const watch = watchLastScreen(page, browser, () => true, unexpected)
  const dir = testInfo.outputPath('album')
  try {
    expect(await watch.take(), 'アプリを開いていない空のページ').toBeUndefined()
    const staff = await openStaff(browser, 'kakuu')
    await staff.goto('about:blank')
    await staff.context().close()
    const shot = await watch.take()
    await withAlbum(dir, async () => {
      saveCapture(shot ?? [], lastScreenName, testInfo)
      expect(blankShotsIn(testInfo)).toEqual([lastScreenName])
    })
    expect(readdirSync(join(dir, 'flows', 'album-snap'))).toEqual([])
  } finally {
    watch.stop()
  }
  // 撮影集を作る中でこの試験が流れるときに、後始末が本物の空白として失敗にしないよう、既定のページでアプリを開いて終える
  await page.goto('/')
  await loginForm(page).waitFor()
})
