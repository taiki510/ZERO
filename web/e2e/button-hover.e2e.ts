// 共通部品 Button にマウスを乗せたときの地の色と文字の読みやすさを、本物のブラウザで確かめる（#1007。UI-8-2）。
// CSS の優先順位（詳細度）の崩れは jsdom の試験では分からないので、ここで実際に乗せて、計算された色を読む。
// 主な操作のボタンは画面の状態によって出ないので、部品の CSS そのもの（src/ui/）を空のページに当てて、種類と状態の組を全部並べる。
import { readFileSync } from 'node:fs'
import { expect, test } from './support/test.ts'

const css = ['../src/ui/tokens.css', '../src/ui/Button.module.css'].map((path) => readFileSync(new URL(path, import.meta.url), 'utf8')).join('\n')

// tokens.css の値（accent・surface-muted・surface・disabled-bg と、それぞれの上の文字）。
const accent = 'rgb(28, 90, 184)'
const surfaceMuted = 'rgb(221, 227, 234)'
const disabledBackground = 'rgb(232, 236, 240)'
const disabledText = 'rgb(74, 85, 97)'
const white = 'rgb(255, 255, 255)'

const variants = ['normal', 'primary', 'quiet', 'heavy'] as const
const states = [
  { name: '押せる', attribute: '' },
  { name: '押せない（disabled）', attribute: 'disabled' },
  { name: '押せない（aria-disabled）', attribute: 'aria-disabled="true"' },
] as const

/** WCAG 2.2 の明るさの比。引数は不透明な rgb(r, g, b) の形。 */
function contrast(a: string, b: string): number {
  const luminance = (color: string): number => {
    const channels = /^rgb\((\d+), (\d+), (\d+)\)$/.exec(color)
    if (!channels) throw new Error(`不透明な rgb でない色: ${color}`)
    const [r, g, bl] = channels.slice(1).map((value) => {
      const c = Number(value) / 255
      return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4
    })
    return 0.2126 * r + 0.7152 * g + 0.0722 * bl
  }
  const [dark, light] = [luminance(a), luminance(b)].sort((x, y) => x - y)
  return (light + 0.05) / (dark + 0.05)
}

test('UI-8-2：どの種類・状態の Button も、マウスを乗せて 4.5:1 以上で読め、主な操作は強調の色の地のまま', async ({ page }) => {
  const buttons = variants.flatMap((variant) =>
    states.map((state) => `<p><button type="button" id="${variant}-${states.indexOf(state)}" class="button ${variant}" ${state.attribute}>下書きを保存する</button></p>`),
  )
  await page.setContent(`<!doctype html><html lang="ja"><head><style>${css}</style></head><body>${buttons.join('')}</body></html>`)

  for (const variant of variants) {
    for (const [index, state] of states.entries()) {
      const button = page.locator(`#${variant}-${index}`)
      await button.hover()
      const seen = await button.evaluate((element) => {
        const style = getComputedStyle(element)
        return { hovered: element.matches(':hover'), background: style.backgroundColor, color: style.color }
      })
      const label = `${variant}・${state.name}`
      const expected =
        state.attribute !== ''
          ? { hovered: true, background: disabledBackground, color: disabledText }
          : variant === 'primary'
            ? { hovered: true, background: accent, color: white }
            : { hovered: true, background: surfaceMuted, color: 'rgb(27, 31, 36)' }
      expect.soft(seen, label).toEqual(expected)
      expect.soft(contrast(seen.background, seen.color), `${label}の明るさの比`).toBeGreaterThanOrEqual(4.5)
    }
  }
})
