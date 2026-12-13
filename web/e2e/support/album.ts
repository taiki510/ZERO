// 撮影集（#665。#659 の段1 の T5）の撮影の道具。通し試験の流れの途中を、決まった画面の大きさで撮る。
// 撮影集を作るとき（scripts/dev-app.sh album）だけ動く。ふだんの通し試験（scripts/dev-app.sh e2e、CI の e2e）では何もしない。
//
// 使い方（通し試験の中で）：
//   import { snap } from './support/album.ts'
//   await snap(page, 'reception-list')   // 名前は英小文字・数字・- だけ
// 撮った画像と記録は ZERO_ALBUM_DIR（コンテナの中。dev-app.sh が撮影の置き場の下を渡す）に置く。リポジトリには置かない。
// 撮影集のまとめ方は e2e/album/build.ts と albumPages.ts。
import { appendFileSync, mkdirSync } from 'node:fs'
import { basename, join } from 'node:path'
import { test, type Page, type TestInfo } from '@playwright/test'

/** 撮影集の画面の大きさ（受入条件。1366×768 は診療所の標準の端末、1920×1080 は大きな画面）。 */
export const albumSizes = [
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
] as const

export const sizeLabel = (s: { width: number; height: number }): string => `${s.width}x${s.height}`

const namePattern = /^[a-z0-9][a-z0-9-]{0,47}$/

/** 撮影集を作っている最中か（dev-app.sh album が ZERO_ALBUM_DIR を渡す）。 */
export function albumDir(): string | undefined {
  const dir = process.env.ZERO_ALBUM_DIR
  return dir === undefined || dir === '' ? undefined : dir
}

/** 記録の1行（flows/index.jsonl）。albumPages.ts が読む。 */
export type FlowRecord =
  | { kind: 'shot'; spec: string; test: string; seq: number; name: string; files: string[] }
  | { kind: 'result'; spec: string; test: string; status: string }

/** 試験のファイルの名前（flow.e2e.ts → flow）。 */
export const specName = (info: TestInfo): string => basename(info.file).replace(/\.e2e\.ts$/, '')

const seqByTest = new Map<string, number>()

/** 今の試験で撮った枚数（自動の「最後の画面」を撮るかの判断に使う）。 */
export const shotsIn = (info: TestInfo): number => seqByTest.get(info.testId) ?? 0

function record(dir: string, line: FlowRecord): void {
  appendFileSync(join(dir, 'flows', 'index.jsonl'), `${JSON.stringify(line)}\n`)
}

/**
 * 今の画面を、撮影集の大きさごとに撮る（画面に見えている範囲。スクロールしないと見えないものは写らない）。
 * 撮り終えたら元の大きさに戻す。撮影集を作っていないときは何もしない。
 */
export async function snap(page: Page, name: string, info?: TestInfo): Promise<void> {
  const dir = albumDir()
  if (dir === undefined) return
  if (!namePattern.test(name)) throw new Error(`撮影の名前は英小文字・数字・- だけ（48文字まで）: ${name}`)
  // 試験の外（手順のファイルなど）からは呼ばない。test.info() は試験の中でしか取れない。
  const testInfo = info ?? test.info()
  const spec = specName(testInfo)
  const seq = shotsIn(testInfo) + 1
  seqByTest.set(testInfo.testId, seq)
  const folder = join(dir, 'flows', spec)
  mkdirSync(folder, { recursive: true })
  const original = page.viewportSize()
  const files: string[] = []
  // 同じ試験のファイルに試験が複数あるので、試験の並びの番号（ファイルの中で何番目か）を名前に入れる。
  const testIndex = String(testIndexOf(testInfo)).padStart(2, '0')
  try {
    for (const size of albumSizes) {
      await page.setViewportSize(size)
      // 大きさを変えた後の配置が落ち着くまで、描画を2回待つ。
      await page.evaluate(() => new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))))
      const file = `${testIndex}-${String(seq).padStart(2, '0')}-${name}-${sizeLabel(size)}.png`
      await page.screenshot({ path: join(folder, file), animations: 'disabled' })
      files.push(`flows/${spec}/${file}`)
    }
  } finally {
    if (original !== null) await page.setViewportSize(original)
  }
  record(dir, { kind: 'shot', spec, test: testInfo.title, seq, name, files })
}

/** 試験の結果を記録する（撮影集に、通らなかった試験を出すため）。 */
export function recordResult(info: TestInfo): void {
  const dir = albumDir()
  if (dir === undefined) return
  mkdirSync(join(dir, 'flows'), { recursive: true })
  record(dir, { kind: 'result', spec: specName(info), test: info.title, status: info.status ?? 'unknown' })
}

const indexByTest = new Map<string, number>()
const testsBySpec = new Map<string, number>()
function testIndexOf(info: TestInfo): number {
  const known = indexByTest.get(info.testId)
  if (known !== undefined) return known
  // 同じファイルの中で、初めて撮った順に番号を振る（試験は1つずつ順に流れる。playwright.config.ts の workers: 1）。
  const spec = specName(info)
  const n = (testsBySpec.get(spec) ?? 0) + 1
  testsBySpec.set(spec, n)
  indexByTest.set(info.testId, n)
  return n
}
