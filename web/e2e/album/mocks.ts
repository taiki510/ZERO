// 撮影集（#665）の見本（design/mocks/*.html）を撮る。直接は動かさない。scripts/dev-app.sh album が、ブラウザのコンテナの中で
//   node /web/e2e/album/mocks.ts /design /out/mocks
// を動かす（design/ は読み取り専用で渡る）。アプリは要らない（見本は静的な HTML）。
//
// 見本は、コンテナの中の 127.0.0.1 だけで聞く小さな配信役から開く（file:// で開くと、外への読み込みを止める守りが効かないため）。
// 配信するのは design/ の下のファイルだけ。開けるのはこの配信役のオリジンだけで、それ以外への通信（外の字体・CDN など）は止める。
// コンテナのネットワークも外へ出られない（deploy/compose.yaml の browser-only）ので、これは二重の守り。
import { chromium } from '@playwright/test'
import { createReadStream, mkdirSync, readdirSync, realpathSync, statSync } from 'node:fs'
import { createServer } from 'node:http'
import { extname, join, sep } from 'node:path'
import { albumSizes, sizeLabel } from '../support/album.ts'

const types: Record<string, string> = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.webp': 'image/webp',
  '.woff2': 'font/woff2',
  '.json': 'application/json',
}

/** 見本の名前（ファイル名から .html を除いたもの）。撮影集のファイル名に使うので、英数字と _ - に限る。 */
function mockName(file: string): string | undefined {
  const m = /^([A-Za-z0-9_-]{1,64})\.html$/.exec(file)
  return m?.[1]
}

async function main(): Promise<void> {
  const [designArg, outArg] = process.argv.slice(2)
  if (designArg === undefined || outArg === undefined) throw new Error('使い方: mocks.ts <design のフォルダ> <出力のフォルダ>')
  const root = realpathSync(designArg)
  const mocksDir = join(root, 'mocks')
  const files = (() => {
    try {
      return readdirSync(mocksDir).filter((f) => f.endsWith('.html')).sort()
    } catch {
      return []
    }
  })()
  if (files.length === 0) {
    console.log('見本はまだありません（design/mocks/*.html）。見本の撮影は省きます')
    return
  }
  mkdirSync(outArg, { recursive: true })

  const server = createServer((req, res) => {
    try {
      const path = decodeURIComponent(new URL(req.url ?? '/', 'http://127.0.0.1').pathname)
      const real = realpathSync(join(root, path))
      // design/ の外（.. やリンクで外を指すもの）は配らない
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
  let count = 0
  let failed = 0
  try {
    const context = await browser.newContext({ locale: 'ja-JP', timezoneId: 'Asia/Tokyo', viewport: albumSizes[0] })
    await context.route('**/*', (route) =>
      new URL(route.request().url()).origin === origin ? route.fallback() : route.abort('blockedbyclient'),
    )
    const page = await context.newPage()
    for (const file of files) {
      const name = mockName(file)
      if (name === undefined) {
        console.error(`見本のファイル名は英数字と _ - だけにしてください（省きます）: ${file}`)
        failed += 1
        continue
      }
      try {
        await page.goto(`${origin}/mocks/${file}`, { waitUntil: 'load' })
        for (const size of albumSizes) {
          await page.setViewportSize(size)
          await page.evaluate(() => new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))))
          const out = join(outArg, `${name}-${sizeLabel(size)}.png`)
          await page.screenshot({ path: out, animations: 'disabled' })
          count += 1
        }
      } catch (error: unknown) {
        failed += 1
        console.error(`見本を撮れませんでした: ${file}: ${error instanceof Error ? error.message : String(error)}`)
      }
    }
  } finally {
    await browser.close()
    server.close()
  }
  console.log(`見本を撮った枚数: ${count}（見本 ${files.length}件。撮れなかったもの ${failed}件）`)
  if (failed > 0) process.exitCode = 1
}

await main()
