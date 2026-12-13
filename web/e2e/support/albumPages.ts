// 撮影集（#665）のページ（Markdown）を組み立てる。ファイルを読み書きしない（e2e/album/build.ts が読み書きする）。
// 撮影集は GitHub のブランチ screen-album に置き、github.com でそのまま表示する（スマートフォンのブラウザでも、リンクを開くだけで見られる）。
// GitHub は Markdown の中の相対パスの画像をそのまま表示する。HTML のファイルは表示せず中身の文字を見せるので、ページは Markdown にする。
import type { FlowRecord } from './album.ts'

export type AlbumMeta = {
  /** 作った日時（ISO 8601）。日本時間で出す。 */
  createdAt: string
  /** 撮ったコミット（40桁の16進）。分からなければ undefined。 */
  commit?: string
  /** 作った CI の実行のURL（https://github.com/<持ち主>/<リポジトリ>/actions/runs/<番号>）。 */
  runUrl?: string
  /** 撮影の途中で止まったか（通し試験の終了コード）。 */
  flowsExitCode?: number
}

export type MockShot = { name: string; files: string[] }

const sizeOrder = ['1366x768', '1920x1080']
const filePattern = /^(mocks|flows\/[a-z0-9-]+)\/[A-Za-z0-9._-]+\.png$/
const specPattern = /^[a-z0-9-]+$/
const commitPattern = /^[0-9a-f]{40}$/
const runUrlPattern = /^https:\/\/github\.com\/[A-Za-z0-9-]+\/[A-Za-z0-9._-]+\/actions\/runs\/[0-9]+(\/attempts\/[0-9]+)?$/

/** Markdown で意味を持つ文字を打ち消す（試験の名前などを、そのまま文字として出す）。 */
export function escapeMarkdown(text: string): string {
  return text.replace(/[\\`*_{}[\]()<>#+!|~-]/g, (c) => `\\${c}`).replace(/\r?\n/g, ' ')
}

const sizeText = (label: string): string => label.replace('x', '×')

function sizeOf(file: string): string {
  const m = /-(\d{3,4}x\d{3,4})\.png$/.exec(file)
  return m?.[1] ?? '?'
}

function images(files: string[], alt: string): string[] {
  const safe = files.filter((f) => filePattern.test(f))
  safe.sort((a, b) => sizeOrder.indexOf(sizeOf(a)) - sizeOrder.indexOf(sizeOf(b)))
  return safe.flatMap((f) => [`${sizeText(sizeOf(f))}`, '', `![${escapeMarkdown(alt)} ${sizeText(sizeOf(f))}](${f})`, ''])
}

const tokyo = new Intl.DateTimeFormat('ja-JP', {
  timeZone: 'Asia/Tokyo',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  hour: '2-digit',
  minute: '2-digit',
})

type FlowTest = { title: string; status?: string; shots: { seq: number; name: string; files: string[] }[] }

function groupFlows(records: FlowRecord[]): Map<string, FlowTest[]> {
  const bySpec = new Map<string, FlowTest[]>()
  for (const r of records) {
    if (!specPattern.test(r.spec)) continue
    const tests = bySpec.get(r.spec) ?? []
    bySpec.set(r.spec, tests)
    let t = tests.find((x) => x.title === r.test)
    if (t === undefined) {
      t = { title: r.test, shots: [] }
      tests.push(t)
    }
    if (r.kind === 'shot') t.shots.push({ seq: r.seq, name: r.name, files: r.files })
    else t.status = r.status
  }
  for (const tests of bySpec.values()) for (const t of tests) t.shots.sort((a, b) => a.seq - b.seq)
  return bySpec
}

const notPassed = (t: FlowTest): boolean => t.status !== undefined && t.status !== 'passed'

/** 撮影集のページ（ファイル名 → 中身）。README.md が入口。 */
export function renderAlbum(meta: AlbumMeta, mocks: MockShot[], records: FlowRecord[]): Map<string, string> {
  const pages = new Map<string, string>()
  const flows = groupFlows(records)
  const specs = [...flows.keys()].sort()

  const head: string[] = ['# ZERO の撮影集', '']
  head.push(`- 作った日時：${tokyo.format(new Date(meta.createdAt))}（日本時間）`)
  if (meta.commit !== undefined && commitPattern.test(meta.commit)) head.push(`- 撮ったコミット：\`${meta.commit.slice(0, 12)}\``)
  if (meta.runUrl !== undefined && runUrlPattern.test(meta.runUrl)) head.push(`- 作った CI の実行：[記録](${meta.runUrl})`)
  head.push('- 画面の大きさ：1366×768（診療所の標準の端末）と 1920×1080。画面に見えている範囲だけを撮る（スクロールしないと見えないものは写らない）')
  head.push('- 写っているのは架空のデータだけ')
  if (meta.flowsExitCode !== undefined && meta.flowsExitCode !== 0) {
    head.push('', '> 通し試験の途中で止まったものがあります。止まった試験は、そのページに「通らなかった」と出し、撮れたところまでを載せています。')
  }
  head.push('', '## 見本（design/mocks）', '')
  head.push(mocks.length === 0 ? '見本はまだありません。' : `- [見本の一覧](mocks.md)（${mocks.length}件）`)
  head.push('', '## アプリの主な流れ（ブラウザの通し試験 web/e2e）', '')
  if (specs.length === 0) head.push('撮れた流れはありません。')
  for (const spec of specs) {
    const tests = flows.get(spec) ?? []
    const shots = tests.reduce((n, t) => n + t.shots.length, 0)
    const failed = tests.filter(notPassed).length
    head.push(`- [${spec}](flows-${spec}.md)（試験 ${tests.length}件・場面 ${shots}件${failed > 0 ? `・通らなかった試験 ${failed}件` : ''}）`)
  }
  pages.set('README.md', `${head.join('\n')}\n`)

  if (mocks.length > 0) {
    const body: string[] = ['# 見本（design/mocks）', '', '[撮影集の入口へ戻る](README.md)', '']
    for (const m of [...mocks].sort((a, b) => a.name.localeCompare(b.name))) {
      body.push(`## ${escapeMarkdown(m.name)}`, '', ...images(m.files, m.name))
    }
    pages.set('mocks.md', `${body.join('\n')}\n`)
  }

  for (const spec of specs) {
    const body: string[] = [`# アプリの流れ：${spec}（web/e2e/${spec}.e2e.ts）`, '', '[撮影集の入口へ戻る](README.md)', '']
    for (const t of flows.get(spec) ?? []) {
      body.push(`## ${escapeMarkdown(t.title)}${notPassed(t) ? `（通らなかった：${escapeMarkdown(t.status ?? '')}）` : ''}`, '')
      if (t.shots.length === 0) body.push('撮れた場面はありません。', '')
      for (const s of t.shots) {
        body.push(`### ${s.seq}. ${s.name === 'last' ? '最後の画面' : escapeMarkdown(s.name)}`, '', ...images(s.files, s.name))
      }
    }
    pages.set(`flows-${spec}.md`, `${body.join('\n')}\n`)
  }
  return pages
}
