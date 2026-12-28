// 見た目の値を CSS に直接書いていないかの検査（#664。visual-design.md の VD-7-1・VD-2-3）。
// npm run test（npm run check と CI の「画面」）で流れる。見た目の値のファイル（ui/tokens.css）と、載せ替えが済むまでの web/src/index.css は対象から外す。
//
// CSS は、試験の中では ?raw の import でも中身が空になる（vitest は CSS を空のモジュールにする）。そのため node:fs で読む。
// web の tsconfig.app.json は node: の型を持たないので、名前を変数にして読み込む（型は下の Fs だけを使う）。
import { describe, expect, it } from 'vitest'
import { definedNames, elementsWithoutSize, findCssValueViolations, findSmallFontSizes, findUndefinedNames, reddishTokens, tokenFontSizeViolations } from './cssValues'

type Fs = {
  readFileSync: (path: string, encoding: 'utf8') => string
  readdirSync: (path: string, options: { recursive: true }) => string[]
}
const fsModule = 'node:fs'
const fs = (await import(/* @vite-ignore */ fsModule)) as Fs

// 試験は web/ で動く（npm run test・vitest の root）。jsdom の中では import.meta.url が file: でないので、作業の場所から引く。
const cwd = (globalThis as unknown as { process: { cwd: () => string } }).process.cwd()
const srcDir = `${cwd}/src/`
const read = (path: string) => fs.readFileSync(`${srcDir}${path}`, 'utf8')

/** web/src の下の CSS のすべて（キーは /src/ からの場所）。 */
const sheets: Record<string, string> = Object.fromEntries(
  fs
    .readdirSync(srcDir, { recursive: true })
    .map((p) => p.replaceAll('\\', '/'))
    .filter((p) => p.endsWith('.css'))
    .map((p) => [`/src/${p}`, read(p)]),
)
const tokens = read('ui/tokens.css')
const mockTokensB = read('../../design/mocks/visual/tokens-b.css')

/** 対象から外すファイル：見た目の値のファイルと、載せ替え（T6a・段2）が済むまでの index.css。 */
const excluded = new Set(['/src/ui/tokens.css', '/src/index.css'])

describe('#664 見た目の値を直接書いた CSS を止める（VD-7-1）', () => {
  it('VD-7-1：web/src の CSS（見た目の値のファイルと index.css を除く）に、色・文字の大きさ・余白などの直接の値がない', () => {
    const targets = Object.keys(sheets).filter((path) => !excluded.has(path))
    // 調べる対象が空になって、何も見ずに通ることがないように（部品の CSS は少なくともこれだけある）。
    for (const known of ['/src/ui/Button.module.css', '/src/ui/Dialog.module.css', '/src/ui/StateLabel.module.css', '/src/ui/book/UiBook.module.css']) {
      expect(targets).toContain(known)
    }
    const found = targets.flatMap((path) => findCssValueViolations(sheets[path] ?? '').map((v) => `${path}:${v.line} ${v.property}: ${v.value} … ${v.reason}`))
    expect(found).toEqual([])
  })

  it.each([
    ['16進の色', '.a { color: #b00020; }'],
    ['短い16進の色', '.a { background: #fff; }'],
    ['色の関数 rgb', '.a { border-color: rgb(180 35 24); }'],
    ['色の関数 hsl', '.a { color: hsl(0 80% 40%); }'],
    ['色の関数 oklch', '.a { outline-color: oklch(0.5 0.2 30); }'],
    ['色の名前', '.a { color: red; }'],
    ['色の名前（枠の一部）', '.a { border: 1px solid crimson; }'],
    ['文字の大きさ px', '.a { font-size: 13px; }'],
    ['文字の大きさ rem', '.a { font-size: 0.875rem; }'],
    ['文字の大きさの言葉', '.a { font-size: larger; }'],
    ['文字の太さの数', '.a { font-weight: 600; }'],
    ['文字の太さの言葉', '.a { font-weight: bold; }'],
    ['行の高さの数', '.a { line-height: 1.6; }'],
    ['字体の名前', '.a { font-family: "Noto Sans JP", sans-serif; }'],
    ['余白 px', '.a { padding: 5px 10px; }'],
    ['余白 em', '.a { margin: 0.5em 0; }'],
    ['余白の一部だけ直接', '.a { padding: var(--zero-space-2) 10px; }'],
    ['間隔', '.a { gap: 0.25rem 1.5rem; }'],
    ['角', '.a { border-radius: 50%; }'],
    ['枠の太さ', '.a { border-left-width: 6px; }'],
    ['影', '.a { box-shadow: 0 1px 2px var(--zero-color-text); }'],
    ['var の代わりの値', '.a { color: var(--zero-color-text, #000); }'],
    ['@media の中', '@media (min-width: 1600px) { .a { padding: 3px; } }'],
    ['独自の性質に色', ':root { --my-red: #ff0000; } .a { color: var(--my-red); }'],
    ['独自の性質に余白', '.a { --gap: 12px; gap: var(--gap); }'],
    ['独自の性質に太さの数', '.a { --w: 700; font-weight: var(--w); }'],
    ['器の寸法の名前に色', ':root { --layout-band: #333333; }'],
    ['!important つき', '.a { color: #123456 !important; }'],
    ['入れ子の規則の前に書いた外側の宣言', '.a { color: red; padding: 3px; &:hover { color: var(--zero-color-text); } }'],
    ['入れ子の規則の後ろに書いた外側の宣言', '.a { &:hover { color: var(--zero-color-text); } color: #f00; }'],
    ['入れ子の @media の外側の宣言', '.a { @media (min-width: 1600px) { padding: var(--zero-space-1); } margin: 3px; }'],
    ['二重の入れ子の間の宣言', '.a { .b { &:focus-visible { outline: none; } border-width: 2px; } }'],
    ['括弧の対応が取れない（読めないものは通さない）', '.a { color: var(--zero-color-text);'],
    ['器の寸法の名前を見た目の値に使う', ':root { --layout-pad: 12px; } .a { padding: var(--layout-pad); }'],
    ['ベンダー接頭辞つきの性質', '.a { -webkit-text-fill-color: red; }'],
    ['ベンダー接頭辞つきの余白', '.a { -webkit-margin-start: 4px; }'],
    ['一覧にない色の性質', '.a { scrollbar-color: #888 transparent; }'],
  ])('VD-7-1：止める（%s）', (_name, css) => {
    expect(findCssValueViolations(css)).not.toEqual([])
  })

  it.each([
    ['見た目の値の名前', '.a { color: var(--zero-color-text); padding: var(--zero-space-1) var(--zero-space-2); }'],
    ['0 と言葉', '.a { margin: 0; border: 0; background: transparent; outline: none; }'],
    ['calc と名前', '.a { border-left-width: calc(var(--zero-indicator-width) + var(--zero-space-half)); outline-offset: calc(-1 * var(--zero-focus-width)); }'],
    ['影の inset', '.a { box-shadow: inset 0 calc(-1 * var(--zero-indicator-width)) 0 var(--zero-color-accent); }'],
    ['配置の寸法', '.a { width: min(720px, 92vw); max-height: 90vh; grid-template-columns: repeat(auto-fill, minmax(420px, 1fr)); z-index: 20; flex: 1; }'],
    ['器の寸法の名前', ':root { --layout-band1-h: 40px; } .a { height: var(--layout-band1-h); }'],
    ['注釈の中の値', '/* color: #ff0000; padding: 10px */ .a { color: var(--zero-color-text); }'],
    ['選び方の中のコロン', '.a:hover:not(:disabled) { background: var(--zero-color-surface-muted); } .b[aria-selected="true"] { font-weight: var(--zero-font-weight-bold); }'],
    ['等幅の数字', '.a { font-variant-numeric: tabular-nums; border-collapse: collapse; }'],
    ['入れ子の規則（外側も内側も名前だけ）', '.a { color: var(--zero-color-text); &:hover { background: var(--zero-color-surface-muted); } padding: var(--zero-space-1); }'],
    ['入れ子の @media（外側も内側も名前だけ）', '.a { gap: var(--zero-space-1); @media (min-width: 1600px) { gap: var(--zero-space-2); } }'],
  ])('VD-7-1：通す（%s）', (_name, css) => {
    expect(findCssValueViolations(css)).toEqual([])
  })

  it('UI-4-1・UI-6-9：部品の CSS は、状態・知らせの文字を CSS の生成内容（content）で出さない（文字は HTML に置く）', () => {
    const parts = Object.entries(sheets).filter(([path]) => path.startsWith('/src/ui/'))
    expect(parts.filter(([, css]) => /(^|[;{\s])content\s*:/.test(css.replace(/\/\*[\s\S]*?\*\//g, ''))).map(([path]) => path)).toEqual([])
  })

  it('違反の行の番号を出す（直す場所が分かるように）', () => {
    expect(findCssValueViolations('.a {\n  color: var(--zero-color-text);\n  padding: 10px;\n}').map((v) => [v.line, v.property])).toEqual([[3, 'padding']])
  })

  it('入れ子の外側の違反も、内側の違反も、行の番号つきで出す', () => {
    const css = '.a {\n  color: red;\n  &:hover {\n    padding: 3px;\n  }\n  margin: 4px;\n}'
    expect(findCssValueViolations(css).map((v) => [v.line, v.property])).toEqual([
      [2, 'color'],
      [4, 'padding'],
      [6, 'margin'],
    ])
  })
})

describe('#1318 定義のない見た目の値の名前を止める（VD-7-1）', () => {
  // 部品が style で値を入れる名前（ExamScreen の --quote-head-extra など）は、画面のソースから拾う。
  const fromStyles = fs
    .readdirSync(srcDir, { recursive: true })
    .filter((p) => p.endsWith('.tsx') && !p.endsWith('.test.tsx'))
    .flatMap((p) => [...read(p).matchAll(/'(--[A-Za-z0-9_-]+)'\s*:/g)].map((m) => m[1] ?? ''))
  const defined = new Set([...Object.values(sheets).flatMap(definedNames), ...fromStyles])
  /** この検査を足した時に既にあった違反（重なりの順の名前。栄養指導の記録の画面）。直したら、ここから外す。 */
  const known = new Set(['/src/nutritionRecords/nutrition.module.css --zero-z-screen-bar'])

  it('VD-7-1：web/src の CSS のすべてで、var(--…) の名前に値がある（--zero-color-danger のような、ない名前で枠と文が消えない）', () => {
    expect(defined).toContain('--zero-color-safety')
    const found = Object.entries(sheets).flatMap(([path, css]) => findUndefinedNames(css, defined).filter((v) => !known.has(`${path} ${v.name}`)).map((v) => `${path}:${v.line} ${v.name}`))
    expect(found).toEqual([])
  })

  it('ない名前を、行の番号つきで返す。値のある名前と注釈の中は返さない', () => {
    const css = '/* var(--a) */\n.a {\n  color: var(--zero-color-danger, #000);\n  border-color: var( --zero-color-safety );\n}'
    expect(findUndefinedNames(css, new Set(['--zero-color-safety']))).toEqual([{ line: 3, name: '--zero-color-danger' }])
    expect(definedNames(':root { --a: 1; /* --b: 2; */ --c:3 } .x { color: var(--d); }')).toEqual(['--a', '--c'])
  })
})

describe('#776 14px 未満の文字を止める（UI-8-1・VD-3-2）', () => {
  it('UI-8-1：web/src の CSS（見た目の値のファイルと index.css を含む）に、14px 未満の font-size がない', () => {
    const found = Object.entries(sheets).flatMap(([path, css]) => findSmallFontSizes(css).map((v) => `${path}:${v.line} ${v.property}: ${v.value}`))
    expect(found).toEqual([])
  })

  it('VD-3-2：見た目の値のファイルの --zero-font-size-* が、すべて 14px 以上', () => {
    expect(tokenFontSizeViolations(tokens)).toEqual([])
    expect(Object.keys(sheets)).toContain('/src/ui/base.css')
  })

  it('UI-8-1：h4〜h6 と small は、全体の決まり（ui/base.css）で見た目の値の大きさを持ち、ブラウザの既定の大きさで出ない', () => {
    expect(elementsWithoutSize(sheets['/src/ui/base.css'] ?? '')).toEqual([])
  })

  it('UI-8-1：main.tsx が ui/base.css を読む', () => {
    expect(read('main.tsx')).toMatch(/import '\.\/ui\/base\.css'/)
  })

  it.each([
    ['px', '.a { font-size: 13px; }'],
    ['13.99px', '.a { font-size: 13.99px; }'],
    ['rem（0.85rem は 13.6px）', '.a { font-size: 0.85rem; }'],
    ['em', '.a { font-size: 0.8em; }'],
    ['%', '.a { font-size: 80%; }'],
    ['言葉 small', '.a { font-size: small; }'],
    ['言葉 smaller', '.a { font-size: smaller; }'],
    ['var の代わりの値', '.a { font-size: var(--zero-font-size-sub, 12px); }'],
    ['!important つき', '.a { font-size: 0.5rem !important; }'],
    ['font の一まとめ', '.a { font: 700 12px/1.5 sans-serif; }'],
    ['入れ子の中', '.a { &:hover { font-size: 10px; } }'],
  ])('UI-8-1：止める（%s）', (_name, css) => {
    expect(findSmallFontSizes(css)).not.toEqual([])
  })

  it.each([
    ['14px', '.a { font-size: 14px; }'],
    ['0.875rem', '.a { font-size: 0.875rem; }'],
    ['1.25em', '.a { font-size: 1.25em; }'],
    ['見た目の値の名前', '.a { font-size: var(--zero-font-size-sub); }'],
    ['calc と名前', '.a { width: calc(var(--zero-font-size-sub) * 22.5); }'],
    ['font の一まとめ（行の高さ 0.5 倍の書き方は大きさでない）', '.a { font: 700 14px/0.9rem sans-serif; }'],
    ['font-weight など別の性質', '.a { font-weight: 700; font-family: sans-serif; }'],
    ['注釈の中', '/* font-size: 10px; */ .a { color: var(--zero-color-text); }'],
  ])('UI-8-1：通す（%s）', (_name, css) => {
    expect(findSmallFontSizes(css)).toEqual([])
  })

  it('違反の行の番号を出す', () => {
    expect(findSmallFontSizes('.a {\n  color: var(--zero-color-text);\n  font-size: 12px;\n}').map((v) => v.line)).toEqual([3])
  })

  it('見た目の値のファイルに 14px 未満の大きさがあれば止める', () => {
    expect(tokenFontSizeViolations(':root { --zero-font-size-sub: 13px; --zero-font-size-body: 16px; }')).toEqual(['--zero-font-size-sub: 13px'])
    expect(tokenFontSizeViolations(':root { --zero-font-size-sub: 0.8rem; }')).toEqual(['--zero-font-size-sub: 0.8rem'])
  })

  it('全体の決まりが要素の大きさを決めていなければ、その要素の名前を返す（h4〜h6・small）', () => {
    expect(elementsWithoutSize('')).toEqual(['h4', 'h5', 'h6', 'small'])
    expect(elementsWithoutSize('h4 { font-size: var(--zero-font-size-heading-3); } h5, h6 { font-size: var(--zero-font-size-sub); }')).toEqual(['small'])
    expect(elementsWithoutSize('h4, h5, h6, small { font-size: 13px; }')).toEqual(['h4', 'h5', 'h6', 'small'])
    expect(elementsWithoutSize('.a h5 { font-size: var(--zero-font-size-sub); }')).toContain('h5')
    expect(elementsWithoutSize('h4, h5, h6, small { margin: 0; font-size: var(--zero-font-size-sub); }')).toEqual([])
  })
})

describe('#664 見た目の値のファイル（tokens.css。VD-2-3・7節）', () => {
  it('VD-2-3：赤系の値は --zero-color-safety と --zero-color-safety-subtle の2つだけ', () => {
    expect(reddishTokens(tokens).sort()).toEqual(['--zero-color-safety', '--zero-color-safety-subtle'])
  })

  it('赤系の見分けが、注意（茶）・強調（青）・完了（緑）を赤と読まない（検査そのものの確かめ）', () => {
    expect(reddishTokens(':root { --a: #7a4a00; --b: #1c5ab8; --c: #1e6b34; --d: #fff3d6; --e: #e4e4e4; }')).toEqual([])
    expect(reddishTokens(':root { --a: #b42318; --b: rgb(220 20 60); --c: #fdecea; }')).toEqual(['--a', '--b', '--c'])
  })

  it('7節：値は、おすすめ案B の見本（design/mocks/visual/tokens-b.css）と名前も値も同じ', () => {
    const decls = (css: string) =>
      [...css.replace(/\/\*[\s\S]*?\*\//g, '').matchAll(/(--zero-[a-z0-9-]+)\s*:\s*([^;]+);/g)].map((m) => `${m[1]}: ${(m[2] ?? '').trim()}`).sort()
    expect(decls(tokens)).toEqual(decls(mockTokensB))
    expect(decls(tokens).length).toBeGreaterThanOrEqual(60)
  })
})
