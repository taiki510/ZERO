// #1601 見出しの行（visual-design.md の VD-6-3・VD-6-4）の通し試験。配置は jsdom で確かめられないので、本物のブラウザで見る。
//  (1) 継続管理の集計：1366×768 と 1920×1080 で、見出しの行が本体の端まで届き、ボタンと期間が重ならず切れない。
//  (2) 設定の3画面：行き先の列の項目と見出しが同じ文字。1366×660 で下まで送っても見出しが残り、最後の操作まで届く。
// 予診の画面の見出しの行は preinterview-record.e2e.ts。架空の利用者だけを使う。設定は書き換えない。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e screen-head
import type { Locator, Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { loginByScreen } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

const sizes = [
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
]

const open = (page: Page, name: string) => page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name, exact: true }).click()
const box = async (l: Locator) => (await l.boundingBox())!

test('#1601 VD-6-3：継続管理の集計の見出しの行は本体の端まで届き、期間の操作と右の操作が重ならず、切れない', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-admin', { exact: true })
  await open(page, '継続管理の集計')
  const main = page.getByRole('main')
  const title = main.getByRole('heading', { level: 1, name: '継続管理の集計' })
  await expect(title).toBeVisible()
  await expect(main.getByText('に数えた', { exact: false }).first()).toBeVisible()
  for (const size of sizes) {
    await page.setViewportSize(size)
    const head = title.locator('..')
    const m = await box(main)
    const h = await box(head)
    expect(Math.abs(h.x - m.x) + Math.abs(h.width - m.width), `${size.width}：見出しの行の幅`).toBeLessThan(2)
    const parts = [title, ...['前の月', '次の月', '期間を指定する', '数え直す'].map((n) => head.getByRole('button', { name: n }))]
    const boxes = await Promise.all(parts.map(box))
    boxes.forEach((a, i) => {
      expect(a.x + a.width, `${size.width}：${i}番目が右に切れた`).toBeLessThanOrEqual(m.x + m.width)
      boxes.slice(i + 1).forEach((b) => {
        const overlaps = a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height
        expect(overlaps, `${size.width}：見出しの行の中で重なった`).toBe(false)
      })
    })
    await snap(page, `screen-head-metrics-${size.width}`)
  }
})

test('#1601 VD-6-4：設定の画面の見出しは行き先の列の項目と同じ文字で、下まで送っても残り、最後の操作まで届く', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-admin', { exact: true })
  const screens = [
    ['受付の状態の名前の設定', '内容を確かめて保存する'],
    ['医療機関の情報の設定', '医療機関の情報を保存する'],
    ['継続管理の設定', '内容を確かめて保存する'],
  ] as const
  for (const size of [{ width: 1366, height: 660 }, ...sizes]) {
    await page.setViewportSize(size)
    for (const [name, action] of screens) {
      await open(page, name)
      const title = page.getByRole('main').getByRole('heading', { level: 1, name, exact: true })
      await expect(title).toBeVisible()
      const last = page.getByRole('main').getByRole('button', { name: action }).last()
      await expect(last).toBeAttached()
      const before = await box(title)
      await last.scrollIntoViewIfNeeded()
      await expect(last, `${name} ${size.height}：最後の操作に届かない`).toBeInViewport({ ratio: 1 })
      await expect(title).toBeInViewport({ ratio: 1 })
      expect((await box(title)).y, `${name} ${size.height}：見出しが動いた`).toBe(before.y)
      await snap(page, `screen-head-${screens.findIndex((s) => s[0] === name)}-${size.width}x${size.height}`)
    }
  }
})
