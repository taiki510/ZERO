// 診察・栄養指導の記録の下書きが別の画面の保存と重なり、両方で変わった欄の残す文を選ぶところ（#1598。docs/specs/visit-flow.md 14.6.1）を、画面から動かす部品。
import { expect, type Locator, type Page } from '@playwright/test'

export type Side = 'other' | 'mine'
const suffix = '：両方で変わった欄'

/** 両方で変わった欄の1つの組。label は欄の名前（「A（評価）」「診療の日時」）。 */
export const choiceOf = (page: Page, label: string): Locator => page.getByRole('group', { name: `${label}${suffix}`, exact: true })
/** その欄の［この文にする］。左が別の画面の文、右がこの画面の文。 */
export const sideOf = (page: Page, label: string, side: Side): Locator => choiceOf(page, label).locator('button[aria-pressed]').nth(side === 'other' ? 0 : 1)
/** その欄の文を終わりまで見てから選ぶ。見ていない文があると選ぶのを受けず、その文まで送られるので、受けるまで押す。 */
export async function choose(page: Page, label: string, side: Side): Promise<void> {
  const target = sideOf(page, label, side)
  for (let i = 0; i < 20 && (await target.getAttribute('aria-pressed')) !== 'true'; i++) await target.click()
  await expect(target, `「${label}」を選べた`).toHaveAttribute('aria-pressed', 'true')
}
export const resumeOf = (page: Page): Locator => page.getByRole('button', { name: '選んだ内容で書き続ける', exact: true })
