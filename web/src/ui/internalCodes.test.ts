// @vitest-environment node
// 画面の文に、内部の番号や符号・設定の値の名前が出ていないかの検査（#1601。ui-writing.md の UW-1-2）。
// npm run test（npm run check と CI の「画面」）で流れる。web/src の .ts・.tsx（試験と見本帳を除く）を構文の木にして、
// 日本語を含む文字列・テンプレートの文字の部分・タグの間の文だけを見る。注は木に入らないので見ない。
// サーバーから届く文は、この検査では見えない。
//
// 構文の木は、vite が持つ parseSync（TypeScript・TSX を読める）で作る。依存部品は増やさない。
// web の tsconfig.app.json は node: の型を持たないので、cssValues.test.ts と同じく名前を変数にして読み込む。
import { describe, expect, it } from 'vitest'

type Fs = {
  readFileSync: (path: string, encoding: 'utf8') => string
  readdirSync: (path: string, options: { recursive: true }) => string[]
}
type Vite = { parseSync: (filename: string, source: string) => { program: unknown; errors: readonly unknown[] } }
const fsModule = 'node:fs'
const viteModule = 'vite'
const fs = (await import(/* @vite-ignore */ fsModule)) as Fs
const vite = (await import(/* @vite-ignore */ viteModule)) as Vite

const cwd = (globalThis as unknown as { process: { cwd: () => string } }).process.cwd()
const srcDir = `${cwd}/src/`

const japanese = /[\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Han}]/u
const forbidden: readonly { readonly name: string; readonly pattern: RegExp }[] = [
  { name: '文書の番号', pattern: /(ADR|REQ|HZ|UI|VD|UW|NFR)-\d+/ },
  // 単位（「身長（cm）」）は符号でないので通す。
  { name: 'かっこの中の符号', pattern: /[（(](?!(?:mm|cm|m|kg|g|mg|ml|kcal)[）)])[a-z_.]+[）)]/ },
  { name: '_ でつないだ名前', pattern: /[a-z]+(_[a-z]+)+/ },
]

type Node = Readonly<Record<string, unknown>>
const isNode = (v: unknown): v is Node => typeof v === 'object' && v !== null && typeof (v as Node).type === 'string'

/** 画面に出うる文（まとまりごと）。テンプレートは、式を除いた文字の部分をまとめて1つにする。 */
function texts(node: unknown, found: string[]): string[] {
  if (Array.isArray(node)) {
    for (const child of node) texts(child, found)
    return found
  }
  if (!isNode(node)) return found
  if (node.type === 'Literal' && typeof node.value === 'string') found.push(node.value)
  else if (node.type === 'JSXText') found.push(node.value as string)
  else if (node.type === 'TemplateLiteral') found.push((node.quasis as { value: { raw: string } }[]).map((q) => q.value.raw).join('\n'))
  for (const child of Object.values(node)) texts(child, found)
  return found
}

function findInternalCodes(path: string, source: string): string[] {
  const parsed = vite.parseSync(path, source)
  if (parsed.errors.length > 0) return [`${path}: 構文の木を作れない`]
  return texts(parsed.program, [])
    .filter((text) => japanese.test(text))
    .flatMap((text) => forbidden.filter((f) => f.pattern.test(text)).map((f) => `${path}: ${f.name}: ${text.trim()}`))
}

const targets = fs
  .readdirSync(srcDir, { recursive: true })
  .map((p) => p.replaceAll('\\', '/'))
  .filter((p) => /\.tsx?$/.test(p) && !/\.test\.tsx?$/.test(p) && !p.startsWith('ui/book/') && p !== 'test-setup.ts')

describe('#1601 画面の文に内部の番号・符号を出さない（UW-1-2）', () => {
  it('UW-1-2：web/src の日本語の文に、文書の番号・かっこの符号・_ でつないだ名前がない', () => {
    // 調べる対象が空になって、何も見ずに通ることがないように。
    for (const known of ['billing/BillingSettingsScreen.tsx', 'billing/receiptFormat.ts']) expect(targets).toContain(known)
    expect(targets.flatMap((p) => findInternalCodes(p, fs.readFileSync(`${srcDir}${p}`, 'utf8')))).toEqual([])
  })

  it.each([
    ['文字列の中の ADR の番号', "const a = 'その時の形で進みます（ADR-0035 決定7）。'"],
    ['タグの間の要求の番号', 'const a = <p>REQ-410 により出します</p>'],
    ['属性の危険事象の番号', 'const a = <input aria-label="確かめる（HZ-001）" />'],
    ['かっこの中の符号', "const a = 'ZERO で受付を作る（zero）'"],
    ['半角のかっこの中の符号', "const a = '受付を作る (receipt.system)'"],
    ['_ でつないだ設定の値', "const a = '設定は receipt_system です'"],
    ['テンプレートの文字の部分', 'const a = `${n}件（ADR-0035）を送ります`'],
  ])('止める（%s）', (_name, source) => {
    expect(findInternalCodes('a.tsx', source)).not.toEqual([])
  })

  it.each([
    ['注の中', "// 画面の決まり（ADR-0035・receipt_system）\nconst a = '受付' /* （zero） */"],
    ['日本語のない符号', "const a = { key: 'billing_link.receipt_visit_owner', v: 'receipt_system' }"],
    ['テンプレートの式の名前', 'const a = `${max_count}件を送ります`'],
    ['単位や英字の入る文', "const a = '身長（cm）と HbA1c（%）と ZERO（ORCA）'"],
  ])('通す（%s）', (_name, source) => {
    expect(findInternalCodes('a.tsx', source)).toEqual([])
  })
})
