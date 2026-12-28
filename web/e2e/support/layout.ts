// 画面の大きさを変えた後、配置が落ち着いてから位置や重なりを測るための部品（#714。nutrition-requests.e2e.ts の V-26 の待ち方を共通にした）。
// 診察画面の段の高さ・操作の行の留め方・表の留める列などは、ResizeObserver で測り直してから決まる。これは次の描画のときに動くので、
// 大きさを変えた直後に1回だけ測ると、前の大きさの配分のままの位置を読んで、時々落ちる（直前の配分で通ってしまうこともある）。
import type { Page } from '@playwright/test'

/**
 * 次の描画を count 回待つ。ページの時計を止めた試験（page.clock.pauseAt）でも終わる：requestAnimationFrame は page.clock.install() で
 * 偽物に替わり、時計を進めるまで呼ばれないので使わない（撮影のときだけ、時計を止めたまま終わる試験が時間切れになっていた。#1343）。
 */
export async function waitForFrames(page: Page, count: number): Promise<void> {
  await page.evaluate(async (n) => {
    for (let i = 0; i < n; i += 1) {
      await new Promise<void>((resolve) => {
        const observer = new IntersectionObserver(() => {
          observer.disconnect()
          resolve()
        })
        observer.observe(document.documentElement)
      })
    }
  }, count)
}

/**
 * 画面の中の要素すべての位置と大きさが、続けて5回の描画で変わらなくなるまで待つ。
 * 合否は見ない：重なり・はみ出しのまま落ち着けば、後の確かめが落ちる。落ち着かなければ、試験の持ち時間で落ちる。
 */
export async function layoutSettled(page: Page): Promise<void> {
  await page.evaluate(async () => {
    // 描画を1回待つ。requestAnimationFrame は page.clock.install() で偽物に替わるので、替わらない IntersectionObserver の
    // 最初の知らせ（次の描画で、ResizeObserver の後に必ず1回届く）で待つ。
    const nextFrame = () =>
      new Promise<void>((resolve) => {
        const observer = new IntersectionObserver(() => {
          observer.disconnect()
          resolve()
        })
        observer.observe(document.documentElement)
      })
    const places = () =>
      Array.from(document.querySelectorAll('body *'), (el) => {
        const r = el.getBoundingClientRect()
        return `${r.x},${r.y},${r.width},${r.height}`
      }).join(' ')
    let last = ''
    for (let same = 0; same < 5; ) {
      await nextFrame()
      const now = places()
      same = now === last ? same + 1 : 0
      last = now
    }
  })
}

/** 開いている画面の大きさを変え、配置が落ち着くまで待つ。変えた後に位置や重なりを1回だけ測るときは、setViewportSize でなくこれを使う。 */
export async function resizeAndSettle(page: Page, size: { width: number; height: number }): Promise<void> {
  await page.setViewportSize(size)
  await layoutSettled(page)
}
