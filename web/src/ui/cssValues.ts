// 色・文字の大きさ・余白などの見た目の値を、CSS に直接書いていないかを調べる（#664。visual-design.md の VD-7-1）。
// cssValues.test.ts が web/src の CSS のすべてに当てる（npm run test → npm run check → CI の「画面」）。
//
// 作り方：禁じる値を並べる（抜けられやすい）のではなく、許す書き方だけを並べる。見た目の値の性質（色・枠・余白・文字・角・影）を持つ
// 宣言の値は、var(--…) の参照と、単位のない数・0・決まった言葉（solid、none など）だけからできていなければならない。
// それ以外（#b00020、rgb()、red、13px、1rem、50% など）があれば違反にする。
// 配置の寸法（width・height・grid-template-columns・top など）は器の値（visual-design.md 7節の最後）で、対象にしない。

/** 見た目の値を持つ性質。前方一致（border-top-color など）で当てる。 */
const visualPrefixes = [
  'color',
  'background',
  'border',
  'outline',
  'box-shadow',
  'text-shadow',
  'text-decoration',
  'caret-color',
  'accent-color',
  'fill',
  'stroke',
  'font',
  'line-height',
  'letter-spacing',
  'margin',
  'padding',
  'gap',
  'row-gap',
  'column-gap',
  'border-radius',
  'filter',
]

/** 配置の性質（器の値）。前方一致の対象に入っても、ここに挙げたものは見ない。 */
const layoutExceptions = new Set(['border-collapse', 'border-spacing', 'background-repeat', 'background-position', 'background-size', 'background-attachment', 'background-clip', 'background-origin', 'font-variant-numeric', 'font-style', 'outline-style', 'border-style', 'text-decoration-line', 'text-decoration-style'])

/** 値の中で許す言葉（大文字・小文字は区別しない）。色の名前（red など）はここにないので違反になる。 */
const allowedWords = new Set([
  'none',
  'inherit',
  'initial',
  'unset',
  'revert',
  'transparent',
  'currentcolor',
  'auto',
  'solid',
  'dashed',
  'dotted',
  'double',
  'inset',
  'calc',
  'min',
  'max',
  'underline',
  'tabular-nums',
])

export type CssViolation = { line: number; property: string; value: string; reason: string }

/** 器の寸法の名前（visual-design.md 7節の最後）。この名前の独自の性質だけは、長さを直接書いてよい（色は書けない）。 */
const layoutCustomProperty = /^--layout-[a-z0-9-]+$/

/** 1つの CSS の文字を調べ、違反を返す。 */
export function findCssValueViolations(css: string): CssViolation[] {
  // 注釈を、行の数を保ったまま消す。
  const text = css.replace(/\/\*[\s\S]*?\*\//g, (c) => c.replace(/[^\n]/g, ' '))
  const violations: CssViolation[] = []
  // 宣言の塊：「{」の後、次の「{」か「}」までの文字のうち、「}」で終わるもの（@media の前置きは「{」で終わるので外れる）。
  const block = /\{([^{}]*)\}/g
  for (let m = block.exec(text); m !== null; m = block.exec(text)) {
    const body = m[1] ?? ''
    const bodyStart = m.index + 1
    let offset = 0
    for (const piece of body.split(';')) {
      const at = bodyStart + offset
      offset += piece.length + 1
      const colon = piece.indexOf(':')
      if (colon < 0) continue
      const property = piece.slice(0, colon).trim().toLowerCase()
      const value = piece.slice(colon + 1).trim()
      if (property === '' || value === '') continue
      const line = text.slice(0, at + piece.length - piece.trimStart().length).split('\n').length
      const reason = checkDeclaration(property, value)
      if (reason !== null) violations.push({ line, property, value, reason })
    }
  }
  return violations
}

/** 単位のない数も直接の値になる性質（太さ 700、行の高さ 1.5）。 */
const numberIsValue = new Set(['font', 'font-weight', 'line-height'])

function checkDeclaration(property: string, value: string): string | null {
  if (property.startsWith('--')) {
    // 独自の性質に値を置いて、var() で読ませる抜け道を塞ぐ。器の寸法の名前だけは長さを許す。
    const layout = layoutCustomProperty.test(property)
    return checkValue(value, { allowLengths: layout, allowNumbers: layout })
  }
  if (layoutExceptions.has(property)) return null
  if (!visualPrefixes.some((p) => property === p || property.startsWith(`${p}-`))) return null
  return checkValue(value, { allowLengths: false, allowNumbers: !numberIsValue.has(property) })
}

function colorIn(value: string): string | null {
  const v = stripVars(value)
  if (/#[0-9a-f]{3,8}\b/i.test(v)) return '色を直接書いています（#…）'
  if (/\b(rgba?|hsla?|hwb|lab|lch|oklab|oklch|color|color-mix|light-dark)\s*\(/i.test(v)) return '色を直接書いています（色の関数）'
  return null
}

/** var(--…) の参照（入れ子の代わりの値を含む）を取り除く。代わりの値（var(--a, 12px) の 12px）も調べるため、2つ目の引数は残す。 */
function stripVars(value: string): string {
  let v = value
  for (let i = 0; i < 10; i += 1) {
    const next = v.replace(/var\(\s*--[A-Za-z0-9_-]+\s*(?:,([^()]*))?\)/g, (_all, fallback: string | undefined) => ` ${fallback ?? ''} `)
    if (next === v) break
    v = next
  }
  return v
}

function checkValue(value: string, options: { allowLengths: boolean; allowNumbers: boolean }): string | null {
  const color = colorIn(value)
  if (color !== null) return color
  const rest = stripVars(value).replace(/!important/gi, ' ')
  // 区切り（括弧・演算子・コンマ・空白）で分けた語を、許すものと照らす。
  for (const token of rest.split(/[\s(),*/+]+/)) {
    if (token === '') continue
    const t = token.replace(/^-(?=[\d.])/, '')
    // 単位のない数（calc の -1 など）。太さ・行の高さでは 0 のほかは値なので許さない。
    if (/^\d*\.?\d+$/.test(t) && (options.allowNumbers || Number(t) === 0)) continue
    if (allowedWords.has(t.toLowerCase())) continue
    if (options.allowLengths && /^\d*\.?\d+(px|rem|em|vh|vw|%)$/.test(t)) continue
    if (/^\d*\.?\d+[a-z%]*$/i.test(t)) return `値を直接書いています（${token}）。見た目の値の名前（var(--zero-…)）を使ってください`
    if (/^["']/.test(t)) return `字体などを直接書いています（${token}）。var(--zero-font-…) を使ってください`
    return `知らない言葉です（${token}）。色の名前などを直接書かず、見た目の値の名前（var(--zero-…)）を使ってください`
  }
  return null
}

/** 色の16進の値の色相・彩度（赤系かどうかを見る）。 */
function hueOf(hex: string): { hue: number; saturation: number } {
  const h = hex.replace('#', '')
  const full = h.length === 3 ? [...h].map((c) => c + c).join('') : h.slice(0, 6)
  const r = parseInt(full.slice(0, 2), 16) / 255
  const g = parseInt(full.slice(2, 4), 16) / 255
  const b = parseInt(full.slice(4, 6), 16) / 255
  const max = Math.max(r, g, b)
  const min = Math.min(r, g, b)
  const d = max - min
  if (d === 0) return { hue: 0, saturation: 0 }
  const l = (max + min) / 2
  const saturation = d / (1 - Math.abs(2 * l - 1))
  let hue = max === r ? ((g - b) / d) % 6 : max === g ? (b - r) / d + 2 : (r - g) / d + 4
  hue *= 60
  if (hue < 0) hue += 360
  return { hue, saturation }
}

/** 赤系の色か（色相が 345〜360・0〜20 度で、彩度が 0.3 以上）。 */
export function isReddish(hex: string): boolean {
  const { hue, saturation } = hueOf(hex)
  return saturation >= 0.3 && (hue >= 345 || hue <= 20)
}

/** 見た目の値のファイルで、赤系の値を持つ名前を返す（VD-2-3：safety と safety-subtle の2つだけのはず）。 */
export function reddishTokens(css: string): string[] {
  const names: string[] = []
  const decl = /(--[A-Za-z0-9-]+)\s*:\s*([^;]+);/g
  for (let m = decl.exec(css); m !== null; m = decl.exec(css)) {
    const hexes = (m[2] ?? '').match(/#[0-9a-f]{3,8}\b/gi) ?? []
    const rgbs = [...(m[2] ?? '').matchAll(/rgba?\(\s*(\d+)[\s,]+(\d+)[\s,]+(\d+)/gi)].map(
      (x) => `#${[x[1], x[2], x[3]].map((n) => Number(n).toString(16).padStart(2, '0')).join('')}`,
    )
    if ([...hexes, ...rgbs].some(isReddish)) names.push(m[1] ?? '')
  }
  return names
}
