// 診察・栄養指導の記録の下書きが別の画面の保存と重なり、両方で変わった欄の残す文を選ぶところ（#1598。docs/specs/visit-flow.md 14.6.1）を、画面から動かす部品。
import { expect, type Locator, type Page } from '@playwright/test'
import { layoutSettled } from './layout.ts'

export type Side = 'other' | 'mine'
const suffix = '：両方で変わった欄'

/** 両方で変わった欄の1つの組。label は欄の名前（「A（評価）」「診療の日時」）。 */
export const choiceOf = (page: Page, label: string): Locator => page.getByRole('group', { name: `${label}${suffix}`, exact: true })
/** その欄の［この文にする］。左が別の画面の文、右がこの画面の文。 */
export const sideOf = (page: Page, label: string, side: Side): Locator => choiceOf(page, label).locator('button[aria-pressed]').nth(side === 'other' ? 0 : 1)
/** 受けなかった押しの後、同じ所の続けての押しを受けない間（1秒）を過ぎるまでの待ち。 */
export const betweenPressesMs = 1_200
/**
 * その欄の文を終わりまで見てから選ぶ。見ていない文があると選ぶのを受けず、その文まで送られる。
 * most は、選べるまでの押しの回数の上限：短い文は2回まで（1回目で、知らせと見ていない文の先頭が見える所まで送られる）。上限なしに押し直すと、少しずつしか送られない不具合があっても通る（U1）。
 */
export async function choose(page: Page, label: string, side: Side, most = 2): Promise<number> {
  const target = sideOf(page, label, side)
  const picked = async () => (await target.getAttribute('aria-pressed')) === 'true'
  let presses = 0
  while (presses < most && !(await picked())) {
    if (presses > 0) await page.waitForTimeout(betweenPressesMs)
    await target.click()
    presses += 1
    await layoutSettled(page)
  }
  await expect(target, `「${label}」を${most}回までの押しで選べた`).toHaveAttribute('aria-pressed', 'true')
  return presses
}
export const resumeOf = (page: Page): Locator => page.getByRole('button', { name: '選んだ内容で書き続ける', exact: true })

const draftUrl = /\/api\/(nutrition-)?records\/[^/]+\/draft$/
/** 保存を止めている間に書き、書き終えてから送る（途中の自動の保存で、重なりが分かれない）。送った保存が片付くのは、呼ぶ側で待つ。 */
export async function writeHeld(page: Page, write: () => Promise<void>): Promise<void> {
  let release: () => void = () => undefined
  const held = new Promise<void>((resolve) => (release = resolve))
  await page.route(draftUrl, async (route) => {
    await held
    await route.continue()
  })
  await write()
  release()
}
/** writeHeld の差し替えを外す。 */
export const stopHolding = (page: Page): Promise<void> => page.unroute(draftUrl)
