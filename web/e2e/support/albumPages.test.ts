// @vitest-environment node
// 撮影集のページの組み立て（albumPages.ts）を確かめる（#665）。
import { describe, expect, it } from 'vitest'
import { readFileSync } from 'node:fs'
import type { FlowRecord } from './album.ts'
import { escapeMarkdown, IMAGE_BUDGET_BYTES, renderAlbum, trimToBudget } from './albumPages.ts'

const meta = { createdAt: '2026-12-13T01:02:00Z', commit: 'a'.repeat(40), runUrl: 'https://github.com/o/r/actions/runs/123' }

const shot = (spec: string, test: string, seq: number, name: string): FlowRecord => ({
  kind: 'shot',
  spec,
  test,
  testId: `${spec}-${test}`,
  testIndex: 1,
  seq,
  name,
  files: [`flows/${spec}/01-0${seq}-${name}-1920x1080.png`, `flows/${spec}/01-0${seq}-${name}-1366x768.png`],
})

describe('Issue665 撮影集：見本とアプリの流れを、2つの画面の大きさで1つの撮影集にまとめる', () => {
  it('入口のページから、見本と試験のファイルごとのページへ辿れ、各場面に2つの大きさの画像が 1366×768 から並ぶ', () => {
    const pages = renderAlbum(
      meta,
      [{ name: 'exam', files: ['mocks/exam-1920x1080.png', 'mocks/exam-1366x768.png'] }],
      [shot('flow', '受付から会計まで', 1, 'search'), shot('flow', '受付から会計まで', 2, 'exam'), { kind: 'result', spec: 'flow', test: '受付から会計まで', status: 'passed' }],
    )
    expect([...pages.keys()].sort()).toEqual(['README.md', 'flows-flow.md', 'mocks.md'])
    const index = pages.get('README.md') ?? ''
    expect(index).toContain('2026/12/13 10:02（日本時間）')
    expect(index).toContain('`aaaaaaaaaaaa`')
    expect(index).toContain('[記録](https://github.com/o/r/actions/runs/123)')
    expect(index).toContain('[見本の一覧](mocks.md)（1件）')
    expect(index).toContain('[flow](flows-flow.md)（試験 1件・場面 2件）')
    const flow = pages.get('flows-flow.md') ?? ''
    expect(flow.indexOf('![search 1366×768](flows/flow/01-01-search-1366x768.png)')).toBeGreaterThan(0)
    expect(flow.indexOf('![search 1366×768]')).toBeLessThan(flow.indexOf('![search 1920×1080]'))
    expect(flow.indexOf('### 1. search')).toBeLessThan(flow.indexOf('### 2. exam'))
    expect(pages.get('mocks.md')).toContain('![exam 1366×768](mocks/exam-1366x768.png)')
  })

  it('通らなかった試験は、入口とページに「通らなかった」と出し、撮れたところまでを載せる', () => {
    const pages = renderAlbum({ ...meta, flowsExitCode: 1 }, [], [
      shot('billing', '会計', 1, 'last'),
      { kind: 'result', spec: 'billing', test: '会計', status: 'failed' },
    ])
    expect(pages.get('README.md')).toContain('通らなかった試験 1件')
    expect(pages.get('README.md')).toContain('通し試験の途中で止まったものがあります')
    expect(pages.get('README.md')).toContain('見本はまだありません。')
    expect(pages.has('mocks.md')).toBe(false)
    expect(pages.get('flows-billing.md')).toContain('## 会計（通らなかった：failed）')
    expect(pages.get('flows-billing.md')).toContain('### 1. 最後の画面')
  })

  it('想定の形でない画像のパス・試験のファイル名・コミット・URLは載せない（リンクで撮影集の外を指さない）', () => {
    const pages = renderAlbum({ createdAt: meta.createdAt, commit: 'zzz', runUrl: 'https://example.com/x' }, [
      { name: 'evil', files: ['../secret.png', 'mocks/ok-1366x768.png', 'https://example.com/a.png', 'mocks/a.svg'] },
    ], [
      { kind: 'shot', spec: '../x', test: 't', testId: 't', testIndex: 1, seq: 1, name: 'n', files: ['flows/../x/a.png'] },
    ])
    const all = [...pages.values()].join('\n')
    expect(all).not.toContain('secret')
    expect(all).not.toContain('example.com')
    expect(all).not.toContain('a.svg')
    expect(all).not.toContain('撮ったコミット')
    expect(all).toContain('mocks/ok-1366x768.png')
    expect([...pages.keys()]).not.toContain('flows-../x.md')
  })

  it('試験の名前の Markdown の記号は文字として出す', () => {
    expect(escapeMarkdown('[a](http://x) <b> *c*')).toBe('\\[a\\]\\(http://x\\) \\<b\\> \\*c\\*')
  })
})

describe('Issue1602 撮影集：空白の画像は撮れたことにせず、入口に出す', () => {
  it('どの試験のどの場面かを入口に並べてそのページへつなぎ、場面には画像の代わりに空白だったと出す', () => {
    const blank: FlowRecord = { kind: 'shot', spec: 'staff-admin', test: '職員を足す', testId: 's1', testIndex: 1, seq: 1, name: 'last', files: [], blank: true }
    // 2つの大きさのうち片方だけが空白なら、もう片方は載せる
    const half: FlowRecord = { ...blank, spec: 'flow', test: '受付', testId: 'f1', name: 'scene', files: ['flows/flow/01-01-scene-1366x768.png'] }
    const pages = renderAlbum(meta, [], [blank, half, shot('flow', '会計', 2, 'ok')])
    const index = pages.get('README.md') ?? ''
    expect(index).toContain('の画面が 2件撮れました。失敗として扱い')
    expect(index).toContain('> - [staff-admin](flows-staff-admin.md)：職員を足す（最後の画面）')
    expect(index).toContain('> - [flow](flows-flow.md)：受付（scene）')
    expect(index).not.toContain('会計（')
    expect(pages.get('flows-staff-admin.md')).toContain('の画面が撮れました。失敗として扱い')
    expect(pages.get('flows-staff-admin.md')).not.toContain('大きさの上限')
    expect(pages.get('flows-flow.md')).toContain('01-01-scene-1366x768.png')
    expect(renderAlbum(meta, [], [shot('flow', '会計', 1, 'ok')]).get('README.md')).not.toContain('空白')
  })
})

describe('Issue1343 撮影集：画面が増えても、大きさの上限で全体が置けなくならない', () => {
  const last = (spec: string, testIndex: number, status = 'passed'): FlowRecord[] => [
    { kind: 'shot', spec, test: `t${testIndex}`, testId: `${spec}${testIndex}`, testIndex, seq: 1, name: 'last', files: [`flows/${spec}/0${testIndex}-01-last-1366x768.png`] },
    { kind: 'result', spec, test: `t${testIndex}`, status },
  ]
  const scene: FlowRecord = { kind: 'shot', spec: 'a', test: 't9', testId: 'a9', testIndex: 9, seq: 1, name: 'scene', files: ['flows/a/09-01-scene-1366x768.png'] }
  const records = [...last('a', 1), ...last('a', 2), ...last('a', 3, 'failed'), scene, ...last('b', 1), ...last('b', 2)]
  const sizes = new Map(records.flatMap((r) => (r.kind === 'shot' ? r.files : [])).map((f) => [f, 10]))

  it('目安に収まっていれば何も省かない（ちょうどでも）', () => {
    expect(trimToBudget(records, sizes, 40, 100)).toEqual({ records, omitted: [] })
  })

  it('超えたら、収まるまでだけ、試験のファイルの中で後ろの最後の画面から省く', () => {
    expect(trimToBudget(records, sizes, 40, 99).omitted).toEqual(['flows/a/02-01-last-1366x768.png'])
    expect(trimToBudget(records, sizes, 40, 80).omitted).toEqual(['flows/a/02-01-last-1366x768.png', 'flows/b/02-01-last-1366x768.png'])
  })

  it('それでも超えるときも、名前を付けて撮った場面と、通らなかった試験の最後の画面は省かない', () => {
    const { records: kept, omitted } = trimToBudget(records, sizes, 40, 0)
    expect(omitted).toHaveLength(4)
    expect(kept.flatMap((r) => (r.kind === 'shot' ? r.files : []))).toEqual(['flows/a/03-01-last-1366x768.png', 'flows/a/09-01-scene-1366x768.png'])
  })

  it('省いたことを、入口と、その試験のページに出す', () => {
    const { records: kept, omitted } = trimToBudget(records, sizes, 40, 80)
    const pages = renderAlbum({ ...meta, omittedLast: omitted.length }, [], kept)
    expect(pages.get('README.md')).toContain('最後の画面を 2枚省きました')
    expect(pages.get('flows-b.md')).toContain('大きさの上限に収めるため省きました。')
    expect(pages.get('flows-b.md')).toContain('01-01-last-1366x768.png')
    expect(pages.get('flows-b.md')).not.toContain('02-01-last-1366x768.png')
    expect(renderAlbum(meta, [], records).get('README.md')).not.toContain('省きました')
  })

  it('目安は、置き場の上限（scripts/album-publish.sh）より小さい', () => {
    const m = /^readonly MAX_TOTAL_BYTES=[$][(][(](\d+) [*] 1024 [*] 1024[)][)]$/m.exec(readFileSync(new URL('../../../scripts/album-publish.sh', import.meta.url), 'utf8'))
    expect(IMAGE_BUDGET_BYTES).toBeLessThan(Number(m?.[1]) * 1024 * 1024)
  })
})
