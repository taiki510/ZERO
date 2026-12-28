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

/** 1つの CSS の文字を調べ、違反を返す（行の順）。 */
export function findCssValueViolations(css: string): CssViolation[] {
  // 注釈を、行の数を保ったまま消す。
  let text = css.replace(/\/\*[\s\S]*?\*\//g, (c) => c.replace(/[^\n]/g, ' '))
  const violations: CssViolation[] = []
  // 宣言の塊：中に「{}」を持たない一番内側の塊から調べ、調べた塊を、行の数と文字の位置を保ったまま空白に置き換える（閉じの「}」は「;」にする）。
  // これを「{」がなくなるまで繰り返すので、入れ子（.a { color: …; &:hover { … } }）の外側の宣言も、入れ子の前・後ろのどちらに書いても調べる。
  // 「;」にするのは、入れ子の後ろの宣言（.a { &:hover { … } color: … }）が、入れ子の選び方（&:hover）とつながって読まれないようにするため。
  // 選び方の残り（&:hover、@media (min-width: 1600px)）は「性質: 値」に見えても、見た目の値の性質の名前にならないので調べられない。
  const block = /\{([^{}]*)\}/g
  for (;;) {
    let found = false
    text = text.replace(block, (all: string, body: string, index: number) => {
      found = true
      checkBlock(text, body, index + 1, violations)
      return `${all.slice(0, -1).replace(/[^\n]/g, ' ')};`
    })
    if (!found) break
  }
  // 括弧の対応が取れずに残った塊は読めない。読めなかったものは通さない側に倒す。
  const unmatched = /[{}]/.exec(text)
  if (unmatched !== null) {
    violations.push({ line: text.slice(0, unmatched.index).split('\n').length, property: '', value: unmatched[0], reason: '括弧「{」「}」の対応が取れず、宣言を読めません' })
  }
  return violations.sort((a, b) => a.line - b.line)
}

/** 1つの塊（「{」と「}」の間）の宣言を調べる。bodyStart は text の中の塊の始まり（行の番号を出すため）。 */
function checkBlock(text: string, body: string, bodyStart: number, violations: CssViolation[]) {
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

/** 単位のない数も直接の値になる性質（太さ 700、行の高さ 1.5）。 */
const numberIsValue = new Set(['font', 'font-weight', 'line-height'])

function checkDeclaration(property: string, value: string): string | null {
  if (property.startsWith('--')) {
    // 独自の性質に値を置いて、var() で読ませる抜け道を塞ぐ。器の寸法の名前だけは長さを許す。
    const layout = layoutCustomProperty.test(property)
    // 器の寸法の名前でない独自の性質に器の寸法を入れると、その性質を見た目の値の性質（padding など）から読む形で、
    // 器の寸法（長さを直接書ける）を見た目の値に使えてしまう（#666。#724 の code 再確認の推奨1）。代わりの値の中も同じ。
    if (!layout && /var\(\s*--layout-/i.test(value)) return '器の寸法の名前（--layout-…）を、器の寸法でない独自の性質に入れています。見た目の値の名前（var(--zero-…)）を使うか、器の寸法の名前（--layout-…）の性質にしてください'
    return checkValue(value, { allowLengths: layout, allowNumbers: layout })
  }
  // ベンダー接頭辞（-webkit-text-fill-color など）は外してから当てる。
  const name = property.replace(/^-(webkit|moz|ms|o)-/, '')
  if (layoutExceptions.has(name)) return null
  // 名前に color・shadow を含む性質（text-fill-color、scrollbar-color、column-rule-color など）は、前方一致の一覧になくても見た目の値として調べる。
  if (!visualPrefixes.some((p) => name === p || name.startsWith(`${p}-`)) && !/color|shadow/.test(name)) return null
  // 器の寸法の名前（--layout-*）は長さを持てるので、見た目の値の性質から読むと、直接の値の抜け道になる。
  if (/var\(\s*--layout-/i.test(value)) return '器の寸法の名前（--layout-…）を、見た目の値に使っています。見た目の値の名前（var(--zero-…)）を使ってください'
  return checkValue(value, { allowLengths: false, allowNumbers: !numberIsValue.has(name) })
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

// ---- 定義のない名前を止める検査（#1318。VD-7-1）----

const withoutComments = (css: string) => css.replace(/\/\*[\s\S]*?\*\//g, (c) => c.replace(/[^\n]/g, ' '))

/** CSS の中で値を決めている独自の性質（--…）の名前。 */
export const definedNames = (css: string): string[] => [...withoutComments(css).matchAll(/(?:^|[;{}\s])(--[A-Za-z0-9_-]+)\s*:/g)].map((m) => m[1] ?? '')

/** var(--…) で読んでいるのに、どこにも値のない名前を返す（ブラウザは宣言ごと捨てるので、枠や色が知らせなく消える）。代わりの値があっても、名前の誤りとして返す。 */
export function findUndefinedNames(css: string, defined: ReadonlySet<string>): { line: number; name: string }[] {
  const text = withoutComments(css)
  return [...text.matchAll(/var\(\s*(--[A-Za-z0-9_-]+)/gi)].filter((m) => !defined.has(m[1] ?? '')).map((m) => ({ line: text.slice(0, m.index).split('\n').length, name: m[1] ?? '' }))
}

// ---- 14px 未満の文字を止める検査（#776。UI-8-1・VD-3-2）----

/** 文字の大きさの下限（px。visual-design.md 3.2節の sub）。 */
export const minFontSizePx = 14

/** ブラウザが 14px を割る大きさにする言葉（small、smaller、x-small など）。 */
const smallKeywords = new Set(['xx-small', 'x-small', 'small', 'smaller'])

/** 長さ1つが 14px 未満か。px と rem（1rem = 16px）は大きさで、em と % は親の 16px を基準にして比べる。 */
function lengthBelowMin(n: number, unit: string): boolean {
  if (unit === 'px') return n < minFontSizePx
  if (unit === 'rem' || unit === 'em') return n * 16 < minFontSizePx
  return n * 0.16 < minFontSizePx
}

/**
 * 14px 未満になる文字の大きさを返す（font-size と、font の一まとめの書き方）。
 * var(--…) の参照は、その名前の値を tokenFontSizeViolations が見る。代わりの値（var(--a, 12px) の 12px）はここで調べる。
 * index.css など、直接の値の検査から外れているファイルにも当てる。
 */
export function findSmallFontSizes(css: string): CssViolation[] {
  const text = css.replace(/\/\*[\s\S]*?\*\//g, (c) => c.replace(/[^\n]/g, ' '))
  const violations: CssViolation[] = []
  const decl = /(^|[;{}\s])(font-size|font)\s*:\s*([^;{}]+)/gi
  for (let m = decl.exec(text); m !== null; m = decl.exec(text)) {
    const property = (m[2] ?? '').toLowerCase()
    const raw = (m[3] ?? '').trim()
    const line = text.slice(0, m.index + (m[1] ?? '').length).split('\n').length
    let bad: string | null = null
    for (const token of stripVars(raw).split(/[\s(),*/+]+/)) {
      const length = /^(\d*\.?\d+)(px|rem|em|%)$/i.exec(token)
      if (length !== null) {
        if (lengthBelowMin(Number(length[1]), (length[2] ?? '').toLowerCase())) bad = token
        // font の一まとめでは、最初の長さが大きさ（その後の / の長さは行の高さ）。
        if (property === 'font') break
        continue
      }
      if (property === 'font-size' && smallKeywords.has(token.toLowerCase())) bad = token
    }
    if (bad !== null) {
      violations.push({ line, property, value: raw, reason: `文字の大きさが ${minFontSizePx}px 未満になります（${bad}）。var(--zero-font-size-sub) 以上の名前を使ってください` })
    }
  }
  return violations
}

/** 見た目の値のファイルの --zero-font-size-* のうち、14px 未満のもの（と、px で書かれていないもの）。 */
export function tokenFontSizeViolations(tokensCss: string): string[] {
  const found: string[] = []
  const decl = /(--zero-font-size-[a-z0-9-]+)\s*:\s*([^;]+);/g
  for (let m = decl.exec(tokensCss); m !== null; m = decl.exec(tokensCss)) {
    const px = /^(\d*\.?\d+)px$/.exec((m[2] ?? '').trim())
    if (px === null || Number(px[1]) < minFontSizePx) found.push(`${m[1]}: ${(m[2] ?? '').trim()}`)
  }
  return found
}

/** 大きさの決まりを持たなければ、ブラウザの既定の大きさ（h5 13.28px、h6 10.72px、small 13.33px）で出る要素。 */
export const browserSizedElements = ['h4', 'h5', 'h6', 'small'] as const

/**
 * 全体の決まり（ui/base.css）が、browserSizedElements のそれぞれに、見た目の値の名前の大きさを決めているか。
 * 決めていない要素の名前を返す。クラスで大きさを決める箇所は、クラスの決まりが要素の決まりより強いので、これで足りる。
 * 要素だけの選び方（h5）に限る。.x h5 のような絞った選び方は、ほかの h5 を守らない。
 */
export function elementsWithoutSize(baseCss: string): string[] {
  const text = baseCss.replace(/\/\*[\s\S]*?\*\//g, '')
  const sized = new Set<string>()
  for (const m of text.matchAll(/([^{}]+)\{([^{}]*)\}/g)) {
    if (!/(^|[;\s])font-size\s*:\s*var\(\s*--zero-font-size-[a-z0-9-]+\s*\)\s*(;|$)/.test(m[2] ?? '')) continue
    for (const selector of (m[1] ?? '').split(',')) sized.add(selector.trim().toLowerCase())
  }
  return browserSizedElements.filter((e) => !sized.has(e))
}
