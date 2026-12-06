// 担当が、手元で起動したアプリを画面を出さないブラウザで開いて操作し、撮影するための実行役（#165、ADR-0019）。
// 直接は動かさない。scripts/dev-app.sh browse <手順のファイル> が、ブラウザのコンテナ（deploy/compose.yaml の browser）の中で
// node /web/e2e/browse.ts /task/<ファイル> --size <幅>x<高さ> を動かす。使い方は .claude/skills/browser/SKILL.md。
//
// 手順のファイルは、次の形の関数を default で出す（.ts でも .mjs でもよい。import は要らない）：
//   export default async ({ page, app, shot, login, unlock, lock, code, context }) => { … }
// 撮影した画像は /out（ホストでは dev-app.sh が出す場所）に置く。リポジトリには置かない。
import { chromium, type BrowserContext, type Page } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
import { pathToFileURL } from 'node:url'
import { startForward } from './support/forward.ts'
import { appUrl, forceIdleLock, freshCode, loginByScreen, restrictToApp, unlockByScreen, type DevUserId } from './support/devApp.ts'

type ShotOptions = { fullPage?: boolean; size?: { width: number; height: number } }

export type BrowseTools = {
  page: Page
  context: BrowserContext
  /** 開くアプリのURL（末尾は /）。これ以外のオリジンは開けない。 */
  app: string
  /** 今の画面を撮って PNG に保存し、ホストでのパスを返す（Read で見る）。 */
  shot: (name: string, options?: ShotOptions) => Promise<string>
  /** ログイン画面に入力してログインする。 */
  login: (userId?: DevUserId) => Promise<void>
  /** ロック画面で再認証する。 */
  unlock: (userId?: DevUserId) => Promise<void>
  /** 無操作のロックを起こす（ページの時計を進める）。 */
  lock: () => Promise<void>
  /** 2つ目の要素のワンタイムコード（同じ利用者に同じ刻みのコードを2回出さない）。 */
  code: (userId?: DevUserId) => Promise<string>
}

function parseSize(text: string): { width: number; height: number } {
  const m = /^(\d{3,4})x(\d{3,4})$/.exec(text)
  if (m === null) throw new Error(`画面の大きさは <幅>x<高さ>（例 1280x800）で指定します: ${text}`)
  return { width: Number(m[1]), height: Number(m[2]) }
}

async function main(): Promise<void> {
  const args = process.argv.slice(2)
  const taskPath = args[0]
  if (taskPath === undefined) throw new Error('手順のファイルを指定してください')
  const sizeIndex = args.indexOf('--size')
  const viewport = parseSize(sizeIndex >= 0 ? (args[sizeIndex + 1] ?? '') : '1280x800')
  const outDir = process.env.ZERO_SCREENS_DIR ?? '/out'
  const hostOutDir = process.env.ZERO_SCREENS_HOST_DIR ?? outDir
  mkdirSync(outDir, { recursive: true })

  const task = (await import(pathToFileURL(taskPath).href)) as { default?: unknown }
  if (typeof task.default !== 'function') throw new Error('手順のファイルは、関数を default で出してください')
  const run = task.default as (tools: BrowseTools) => Promise<void>

  await startForward()
  const browser = await chromium.launch()
  let failed = false
  let count = 0
  let current: Page | undefined
  try {
    const context = await browser.newContext({ viewport, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
    await restrictToApp(context)
    const page = await context.newPage()
    current = page
    // ロックを起こせるように、ページの時計を差し替えておく（進めるまでは本物の時刻と同じに進む）。
    await page.clock.install()
    const shot = async (name: string, options: ShotOptions = {}): Promise<string> => {
      if (!/^[A-Za-z0-9._-]{1,64}$/.test(name)) throw new Error(`撮影の名前は英数字と . _ - だけ: ${name}`)
      if (options.size !== undefined) await page.setViewportSize(options.size)
      count += 1
      const file = `${String(count).padStart(2, '0')}-${name}.png`
      await page.screenshot({ path: join(outDir, file), fullPage: options.fullPage ?? false })
      const hostPath = join(hostOutDir, file)
      console.log(`撮影: ${hostPath}`)
      return hostPath
    }
    await run({
      page,
      context,
      app: appUrl(),
      shot,
      login: (userId) => loginByScreen(page, userId, { exact: true }),
      unlock: (userId) => unlockByScreen(page, userId),
      lock: () => forceIdleLock(page),
      code: (userId = 'dev-doctor') => freshCode(userId),
    })
  } catch (error: unknown) {
    failed = true
    console.error(`手順の途中で止まりました: ${error instanceof Error ? error.message : String(error)}`)
    // 止まったときの画面も残す（何が出ていたかを Read で見られるように）。
    if (current !== undefined) {
      count += 1
      const file = `${String(count).padStart(2, '0')}-failed.png`
      await current.screenshot({ path: join(outDir, file) }).then(
        () => console.log(`撮影（止まったときの画面）: ${join(hostOutDir, file)}`),
        () => undefined,
      )
    }
  } finally {
    await browser.close()
  }
  console.log(`撮影した枚数: ${count}（置き場所: ${hostOutDir}）`)
  if (failed) process.exitCode = 1
}

await main()
