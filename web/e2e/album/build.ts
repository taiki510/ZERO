// 撮影集（#665）のページを書く。直接は動かさない。scripts/dev-app.sh album が、ブラウザのコンテナの中で
//   node /web/e2e/album/build.ts /out
// を動かす。/out/mocks/*.png（mocks.ts が撮る）と /out/flows/index.jsonl（通し試験の snap が書く）から、
// /out/README.md（入口）・mocks.md・flows-<試験のファイル>.md を書く。組み立ては ../support/albumPages.ts。
import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import type { FlowRecord } from '../support/album.ts'
import { renderAlbum, type MockShot } from '../support/albumPages.ts'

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
const exit = process.env.ZERO_ALBUM_FLOWS_EXIT
const pages = renderAlbum(
  {
    createdAt: new Date().toISOString(),
    commit: process.env.ZERO_ALBUM_COMMIT || undefined,
    runUrl: process.env.ZERO_ALBUM_RUN_URL || undefined,
    flowsExitCode: exit === undefined || exit === '' ? undefined : Number(exit),
  },
  readMocks(join(outDir, 'mocks')),
  readFlows(join(outDir, 'flows', 'index.jsonl')),
)
for (const [name, body] of pages) writeFileSync(join(outDir, name), body)
console.log(`撮影集のページを書きました: ${[...pages.keys()].join('、')}`)
