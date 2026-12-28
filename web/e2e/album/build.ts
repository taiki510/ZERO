// 撮影集（#665）のページを書く。直接は動かさない。scripts/dev-app.sh album が、ブラウザのコンテナの中で
//   node /web/e2e/album/build.ts /out
// を動かす。/out/mocks/*.png（mocks.ts が撮る）と /out/flows/index.jsonl（通し試験の snap が書く）から、
// /out/README.md（入口）・mocks.md・flows-<試験のファイル>.md を書く。組み立ては ../support/albumPages.ts。
import { existsSync, lstatSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import type { FlowRecord } from '../support/album.ts'
import { filePattern, IMAGE_BUDGET_BYTES, renderAlbum, trimToBudget, type MockShot } from '../support/albumPages.ts'

function readMocks(dir: string): MockShot[] {
  if (!existsSync(dir)) return []
  const byName = new Map<string, string[]>()
  for (const file of readdirSync(dir).sort()) {
    const m = /^([A-Za-z0-9_-]+)-(\d{3,4}x\d{3,4})\.png$/.exec(file)
    if (m === null) continue
    const name = m[1] as string
    byName.set(name, [...(byName.get(name) ?? []), `mocks/${file}`])
  }
  return [...byName].map(([name, files]) => ({ name, files }))
}

function readFlows(file: string): FlowRecord[] {
  if (!existsSync(file)) return []
  const records: FlowRecord[] = []
  for (const line of readFileSync(file, 'utf8').split('\n')) {
    if (line.trim() === '') continue
    try {
      records.push(JSON.parse(line) as FlowRecord)
    } catch {
      console.error('撮影の記録の読めない行を省きました')
    }
  }
  return records
}

const outDir = process.argv[2]
if (outDir === undefined) throw new Error('使い方: build.ts <撮影集のフォルダ>')
// 画像の合計が目安を超えたら、自動の「最後の画面」を省いて収める（#1343。選び方は albumPages.ts の trimToBudget）
const mocks = readMocks(join(outDir, 'mocks'))
const flows = readFlows(join(outDir, 'flows', 'index.jsonl'))
const sizeOf = (file: string): number => {
  const stat = filePattern.test(file) ? lstatSync(join(outDir, file), { throwIfNoEntry: false }) : undefined
  return stat?.isFile() === true ? stat.size : 0
}
const flowSizes = new Map(flows.flatMap((r) => (r.kind === 'shot' ? r.files : [])).map((f) => [f, sizeOf(f)]))
const mockBytes = mocks.flatMap((m) => m.files).reduce((n, f) => n + sizeOf(f), 0)
const trimmed = trimToBudget(flows, flowSizes, mockBytes, IMAGE_BUDGET_BYTES)
// 消すのは、撮影集の画像の名前の形に合い、大きさを数えた通常のファイルだけ
const omitted = trimmed.omitted.filter((f) => sizeOf(f) > 0)
for (const f of omitted) rmSync(join(outDir, f))
if (omitted.length > 0) console.log(`撮影集の大きさの目安を超えたので、最後の画面を ${omitted.length}枚省きました`)

const exit = process.env.ZERO_ALBUM_FLOWS_EXIT
const pages = renderAlbum(
  {
    createdAt: new Date().toISOString(),
    commit: process.env.ZERO_ALBUM_COMMIT || undefined,
    runUrl: process.env.ZERO_ALBUM_RUN_URL || undefined,
    flowsExitCode: exit === undefined || exit === '' ? undefined : Number(exit),
    omittedLast: omitted.length,
  },
  mocks,
  trimmed.records,
)
for (const [name, body] of pages) writeFileSync(join(outDir, name), body)
console.log(`撮影集のページを書きました: ${[...pages.keys()].join('、')}`)
