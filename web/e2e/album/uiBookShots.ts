// 部品の見本帳（#664）を撮る。直接は動かさない。scripts/dev-app.sh ui-book が、ブラウザのコンテナの中で
//   node /web/e2e/album/uiBookShots.ts /site /out
// を動かす（/site は buildUiBook.ts がビルドしたもの。読み取り専用で渡る）。アプリは要らない。
// 撮るもの：1366×768 と 1920×1080 で、見本帳の全体（ページの全体）と、確かめのダイアログを開いたところ。
// 配信は mocks.ts と同じく、コンテナの中の 127.0.0.1 だけで聞く小さな配信役から行い、それ以外への通信は止める。
import { chromium } from '@playwright/test'
import { createReadStream, mkdirSync, realpathSync, statSync } from 'node:fs'
import { createServer } from 'node:http'
import { extname, join, sep } from 'node:path'
import { albumSizes, sizeLabel } from '../support/album.ts'

const types: Record<string, string> = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.svg': 'image/svg+xml',
}

async function main(): Promise<void> {
  const [siteArg, outArg] = process.argv.slice(2)
  if (siteArg === undefined || outArg === undefined) throw new Error('使い方: uiBookShots.ts <ビルドしたフォルダ> <出力のフォルダ>')
  const root = realpathSync(siteArg)
  mkdirSync(outArg, { recursive: true })
  const server = createServer((req, res) => {
    try {
      const path = decodeURIComponent(new URL(req.url ?? '/', 'http://127.0.0.1').pathname)
      const real = realpathSync(join(root, path))
      if (!(real === root || real.startsWith(root + sep)) || !statSync(real).isFile()) throw new Error('対象外')
      res.writeHead(200, { 'Content-Type': types[extname(real).toLowerCase()] ?? 'application/octet-stream' })
      createReadStream(real).pipe(res)
    } catch {
      res.writeHead(404).end()
    }
  })
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', () => resolve()))
  const address = server.address()
  if (address === null || typeof address === 'string') throw new Error('配信役のポートが分かりません')
  const origin = `http://127.0.0.1:${address.port}`

  const browser = await chromium.launch()
  const shots: string[] = []
  try {
    const context = await browser.newContext({ locale: 'ja-JP', timezoneId: 'Asia/Tokyo', viewport: albumSizes[0] })
    await context.route('**/*', (route) => (new URL(route.request().url()).origin === origin ? route.fallback() : route.abort('blockedbyclient')))
    const page = await context.newPage()
    await page.goto(`${origin}/ui-book.html`, { waitUntil: 'load' })
    await page.getByRole('heading', { name: '部品の見本帳（開発用）' }).waitFor()
    for (const size of albumSizes) {
      await page.setViewportSize(size)
      await page.evaluate(() => new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))))
      const full = join(outArg, `ui-book-${sizeLabel(size)}-full.png`)
      await page.screenshot({ path: full, fullPage: true, animations: 'disabled' })
      shots.push(full)
      await page.getByRole('button', { name: '確かめのダイアログを開く' }).click()
      await page.getByRole('dialog', { name: '処方を確定する' }).waitFor()
      const dialog = join(outArg, `ui-book-dialog-${sizeLabel(size)}.png`)
      await page.screenshot({ path: dialog, animations: 'disabled' })
      shots.push(dialog)
      await page.keyboard.press('Escape')
      await page.getByRole('dialog').waitFor({ state: 'detached' })
    }
  } finally {
    await browser.close()
    server.close()
  }
  const hostDir = process.env.ZERO_SCREENS_HOST_DIR
  for (const shot of shots) console.log(`撮影: ${hostDir === undefined ? shot : shot.replace(/^\/out/, hostDir)}`)
}

await main()
