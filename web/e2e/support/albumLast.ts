// 撮影集の「最後の画面」に、職員が使っていたページを選ぶ（#1602）。撮影集を作るときだけ、test.ts の albumLastScreen が使う。
// 職員ごとに別の枠（browser.newContext）を開く試験では、試験の既定のページ（page）は一度も使われずに白いまま残り、職員のページは
// 試験の中で閉じられる。既定のページだけを試験の後に撮ると真っ白になるので、別の枠のページは閉じる直前に撮って控えておく。
import type { Browser, BrowserContext, Page } from '@playwright/test'
import { capture, type Capture, lastScreenName } from './album.ts'

/** 1枚の撮影を待つ上限。閉じる直前の撮影が終わらなくても、試験の本体を止めない。 */
const captureLimitMs = 15_000

async function captureWithin(page: Page): Promise<Capture> {
  let timer: NodeJS.Timeout | undefined
  const shot = capture(page, lastScreenName)
  // 時間切れの後に撮影が失敗しても、処理されない失敗にしない
  shot.catch(() => undefined)
  try {
    return await Promise.race([
      shot,
      new Promise<never>((_, reject) => {
        timer = setTimeout(() => reject(new Error(`${captureLimitMs / 1000}秒待っても撮影が終わりません`)), captureLimitMs)
      }),
    ])
  } finally {
    clearTimeout(timer)
  }
}

export type LastScreenWatch = {
  /** 最後の画面を撮る。アプリを開いたページが1つもなく、既定のページも空なら undefined（撮る画面がない）。 */
  take: () => Promise<Capture | undefined>
  /** 見るのをやめ、browser を元に戻す。 */
  stop: () => void
}

/**
 * 試験の間に開かれたページを見ておく。撮るページは次の順に選ぶ。
 * 1. 既定のページ（page）が一度でもアプリを開き、まだ開いていれば、それ。
 * 2. ほかのページのうち、最後に使われた（移動か通信をした）もの。閉じられていれば、閉じる直前に撮った控え。
 */
export function watchLastScreen(
  page: Page,
  browser: Browser,
  /** 最後の画面が要るか（試験の途中で場面を撮っていれば要らない）。 */
  needed: () => boolean,
  warn: (reason: string) => void,
): LastScreenWatch {
  let clock = 0
  /** アプリを開いたページと、最後に使われた順番。アプリを開いていないページは入れない。 */
  const used = new Map<Page, number>()
  let kept: { shot: Capture; at: number } | undefined
  let watching = true

  const watchPage = (p: Page): void => {
    p.on('framenavigated', (frame) => {
      if (used.has(p) || /^https?:/.test(frame.url())) used.set(p, ++clock)
    })
    p.on('request', () => {
      if (used.has(p)) used.set(p, ++clock)
    })
  }
  const latest = (pages: readonly Page[]): Page | undefined =>
    pages.filter((p) => used.has(p) && !p.isClosed()).sort((a, b) => (used.get(b) as number) - (used.get(a) as number))[0]
  const defaultInUse = (): boolean => used.has(page) && !page.isClosed()

  /** 閉じようとしているページのうち最後に使われたものを、控えより後に使われていれば撮る。 */
  const keep = async (closing: readonly Page[]): Promise<void> => {
    const target = latest(closing)
    if (!watching || defaultInUse() || target === undefined || !needed()) return
    const at = used.get(target) as number
    if (kept !== undefined && kept.at > at) return
    try {
      kept = { shot: await captureWithin(target), at }
    } catch (e) {
      warn(e instanceof Error ? e.message : String(e))
    }
  }
  const watchContext = (context: BrowserContext): void => {
    const watchTab = (p: Page): void => {
      watchPage(p)
      const close = p.close.bind(p)
      p.close = async (options) => {
        // 離れる前の確かめを出す閉じ方では、ページが残って試験が続きうるので、ここでは触らない
        if (options?.runBeforeUnload !== true) await keep([p])
        await close(options)
      }
    }
    context.pages().forEach(watchTab)
    context.on('page', watchTab)
    const close = context.close.bind(context)
    context.close = async (options) => {
      await keep(context.pages())
      await close(options)
    }
  }

  const contexts = [page.context()]
  watchContext(page.context())
  const newContext = browser.newContext.bind(browser)
  browser.newContext = async (options) => {
    const context = await newContext(options)
    contexts.push(context)
    watchContext(context)
    return context
  }

  return {
    take: async () => {
      if (defaultInUse()) return captureWithin(page)
      const open = latest(contexts.flatMap((c) => c.pages()))
      if (open !== undefined && (kept === undefined || (used.get(open) as number) > kept.at)) return captureWithin(open)
      if (kept !== undefined) return kept.shot
      // アプリを開いていない試験（部品だけを確かめるもの）。中身を直接置いたページなら撮り、空のページは撮らない
      if (used.size > 0 || page.isClosed()) return undefined
      const shot = await captureWithin(page)
      return shot.some((s) => s.blank) ? undefined : shot
    },
    stop: () => {
      watching = false
      browser.newContext = newContext
    },
  }
}
