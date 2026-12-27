// #1287（リスクA）の実装前の受入テスト：web/src で通信を呼ぶ所は、出口（web/src/auth/http.ts）の1か所だけ
// （docs/specs/session-user-match.md 4.1・8.1 の SU-16。9節の「PR 1（準備）」の分。ADR-0067）。qa が書いた。
//
// 出口を通らない口があると、利用者のヘッダーが付かず、入れ替わりの知らせも受けられない。後から足した口も止めるため、ソースを走査する。
// 文字の並びでなく構文木で見る（コメントや文の中の「fetch」で落ちず、window['fetch'] のような書き方は見つけるため）。
//
// 見ないもの：試験（*.test.ts・*.test.tsx）、タグの src・リンクで API を直接読む書き方、部品のパッケージの中の通信。
import { describe, expect, it } from 'vitest'

type Fs = {
  readFileSync: (path: string, encoding: 'utf8') => string
  readdirSync: (path: string, options: { recursive: true }) => string[]
}
type Node = { readonly type: string; readonly start: number; readonly [key: string]: unknown }
type Vite = { parseSync: (filename: string, source: string) => { program: Node; errors: readonly unknown[] } }
// web の tsconfig.app.json は node: の型を持たないので、名前を変数にして読み込む（ui/cssValues.test.ts と同じ）。
const fsModule = 'node:fs'
const viteModule = 'vite'
const fs = (await import(/* @vite-ignore */ fsModule)) as Fs
const { parseSync } = (await import(/* @vite-ignore */ viteModule)) as Vite

const cwd = (globalThis as unknown as { process: { cwd: () => string } }).process.cwd()
const srcDir = `${cwd}/src/`

/** 通信を始められる、ブラウザの名前（4.1）。 */
const exits = new Set(['fetch', 'XMLHttpRequest', 'sendBeacon', 'EventSource', 'WebSocket'])
const exitFile = 'auth/http.ts'

const isNode = (value: unknown): value is Node => typeof value === 'object' && value !== null && typeof (value as Node).type === 'string'
const nameOf = (value: unknown): string | null => {
  if (!isNode(value)) return null
  if (value.type === 'Identifier') return value.name as string
  if (value.type === 'Literal' && typeof value.value === 'string') return value.value
  // `fetch` のように、値を差し込まないテンプレート文字列
  if (value.type === 'TemplateLiteral' && (value.quasis as Node[]).length === 1) return ((value.quasis as Node[])[0]!.value as { cooked: string }).cooked
  return null
}

/** ソースの中で、通信の名前を使っている所（「行番号 名前」）。 */
function findExits(filename: string, source: string): string[] {
  const { program, errors } = parseSync(filename, source)
  // 読めないファイルを「何もなかった」にしない
  if (errors.length > 0) throw new Error(`${filename} を読めません`)
  const found: { start: number; name: string }[] = []
  const add = (node: unknown, name: string | null) => {
    if (name !== null && exits.has(name)) found.push({ start: (node as Node).start, name })
  }
  const visit = (value: unknown): void => {
    if (Array.isArray(value)) return value.forEach(visit)
    if (!isNode(value)) return
    // 名前だけの所（オブジェクトの項目の名前、型の項目の名前、x.名前）は、下で要るものだけを見る
    const skipped = new Set<string>()
    if (value.type === 'Identifier') add(value, value.name as string)
    if (value.type === 'MemberExpression') {
      // x.fetch も x['fetch'] も、x が何であっても止める（window・globalThis・navigator の別名をたどらない）
      if (value.computed !== true || (value.property as Node).type !== 'Identifier') {
        add(value.property, nameOf(value.property))
        skipped.add('property')
      }
    } else if (value.type === 'ObjectPattern') {
      // const { fetch: send } = window
      for (const p of value.properties as Node[]) if (p.type === 'Property' && nameOf(p.value) !== nameOf(p.key)) add(p.key, nameOf(p.key))
    } else if ('key' in value && value.computed !== true) skipped.add('key')
    for (const [key, child] of Object.entries(value)) if (!skipped.has(key)) visit(child)
  }
  visit(program)
  return found.sort((a, b) => a.start - b.start).map((f) => `${source.slice(0, f.start).split('\n').length} ${f.name}`)
}

const sources: Record<string, string> = Object.fromEntries(
  fs
    .readdirSync(srcDir, { recursive: true })
    .map((p) => p.replaceAll('\\', '/'))
    .filter((p) => /\.[cm]?[jt]sx?$/.test(p) && !/\.test\.tsx?$/.test(p))
    .map((p) => [p, fs.readFileSync(`${srcDir}${p}`, 'utf8')]),
)

describe('SU-16（#1287）：通信の出口は auth/http.ts の1か所だけ', () => {
  it('web/src の製品のコード（試験を除く）は、auth/http.ts のほかで fetch・XMLHttpRequest・sendBeacon・EventSource・WebSocket を使わない', () => {
    const targets = Object.keys(sources).filter((p) => p !== exitFile)
    // 調べる対象が空になって、何も見ずに通ることがないように（いま fetch を呼んでいる6つと、画面の入口）。
    for (const known of ['auth/session.ts', 'patients/api.ts', 'patients/background/api.ts', 'questionnaires/api.ts', 'labMatching/api.ts', 'systemStatus.ts', 'main.tsx', 'App.tsx', 'shell/Workspace.tsx']) {
      expect(targets).toContain(known)
    }
    expect(targets.flatMap((p) => findExits(p, sources[p]!).map((f) => `${p}:${f}`))).toEqual([])
  })

  it('出口は auth/http.ts にあり、fetch だけを使う（走査が本物の出口を見つけられることの裏付けを兼ねる）', () => {
    expect(Object.keys(sources)).toContain(exitFile)
    const names = findExits(exitFile, sources[exitFile]!).map((f) => f.split(' ')[1])
    expect([...new Set(names)]).toEqual(['fetch'])
  })

  describe('走査そのものの確かめ', () => {
    it.each([
      ['そのまま呼ぶ', "await fetch('/api/x')", ['1 fetch']],
      ['window から', "window.fetch('/api/x')", ['1 fetch']],
      ['省略つき', "globalThis?.fetch?.('/api/x')", ['1 fetch']],
      ['文字の名前で', "window['fetch']('/api/x')", ['1 fetch']],
      ['テンプレート文字列の名前で', 'window[`fetch`]("/api/x")', ['1 fetch']],
      ['型を変えて', "(window as unknown as { x: 1 } & Window)['fetch']('/api/x')", ['1 fetch']],
      ['別名に取る', "const send = fetch\nsend('/api/x')", ['1 fetch']],
      ['分けて取る', 'const { fetch } = window', ['1 fetch']],
      ['分けて別名に取る', 'const { fetch: send } = window', ['1 fetch']],
      ['引数で渡す', 'run(fetch)', ['1 fetch']],
      ['省略した項目で渡す', 'run({ fetch })', ['1 fetch']],
      ['XMLHttpRequest', '\nconst r = new XMLHttpRequest()', ['2 XMLHttpRequest']],
      ['sendBeacon', "navigator.sendBeacon('/api/x')", ['1 sendBeacon']],
      ['EventSource', "new EventSource('/api/x')", ['1 EventSource']],
      ['WebSocket', "new window.WebSocket('ws://x')", ['1 WebSocket']],
      ['画面の部品の中', "const A = () => <button onClick={() => void fetch('/api/x')}>x</button>", ['1 fetch']],
    ])('止める：%s', (_, source, expected) => {
      expect([...new Set(findExits('x.tsx', source))]).toEqual(expected)
    })

    it.each([
      ['コメント', '// fetch を呼ばない\n/* new WebSocket() */'],
      ['文の中', "const a = 'fetch(1)'; const b = `new WebSocket ${a}`"],
      ['似た名前', "import { fetchSessionState, refetch } from './session'\nfetchSessionState(); refetch()"],
      ['項目の名前だけ', 'const a = { fetch: 1 }; type B = { fetch: number }'],
      ['試験の部品の差し替え', "vi.stubGlobal('fetch', reply)"],
    ])('通す：%s', (_, source) => {
      expect(findExits('x.tsx', source)).toEqual([])
    })

    it('読めないソースは「なし」にせず落とす', () => {
      expect(() => findExits('x.ts', 'const = fetch(')).toThrow('x.ts を読めません')
    })
  })
})
