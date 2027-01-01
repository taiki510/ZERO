// 撮影集（#665。#659 の段1 の T5）の撮影の道具。通し試験の流れの途中を、決まった画面の大きさで撮る。
// 撮影集を作るとき（scripts/dev-app.sh album）だけ動く。ふだんの通し試験（scripts/dev-app.sh e2e、CI の e2e）では何もしない。
//
// 使い方（通し試験の中で）：
//   import { snap } from './support/album.ts'
//   await snap(page, 'reception-list')   // 名前は英小文字・数字・- だけ
// 撮った画像と記録は ZERO_ALBUM_DIR（コンテナの中。dev-app.sh が撮影の置き場の下を渡す）に置く。リポジトリには置かない。
// 撮影集のまとめ方は e2e/album/build.ts と albumPages.ts。
import { appendFileSync, existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { basename, join } from 'node:path'
import { test, type Page, type TestInfo } from '@playwright/test'
import { isBlankImage } from './blankImage.ts'
import { waitForFrames } from './layout.ts'

/** 撮影集の画面の大きさ（受入条件。1366×768 は診療所の標準の端末、1920×1080 は大きな画面）。 */
export const albumSizes = [
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
] as const

/** 途中を撮っていない試験の後に自動で撮る「最後の画面」の名前（test.ts の albumLastScreen）。 */
export const lastScreenName = 'last'

/**
 * 場面を撮る大きさ。名前を付けて撮る場面は2つとも、自動の「最後の画面」は 1366×768 だけ（#1343）。
 * 最後の画面は通し試験を足すたびに増え、2つの大きさでは撮影集の6割近くを占めて大きさの上限に当たったため。
 * 1920×1080 でも見たい画面は、試験の中で snap を呼ぶ。
 */
export const sizesFor = (name: string) => (name === lastScreenName ? albumSizes.slice(0, 1) : albumSizes)

export const sizeLabel = (s: { width: number; height: number }): string => `${s.width}x${s.height}`

const namePattern = /^[a-z0-9][a-z0-9-]{0,47}$/

/** 撮影集を作っている最中か（dev-app.sh album が ZERO_ALBUM_DIR を渡す）。 */
export function albumDir(): string | undefined {
  const dir = process.env.ZERO_ALBUM_DIR
  return dir === undefined || dir === '' ? undefined : dir
}

/**
 * 記録の1行（flows/index.jsonl）。albumPages.ts が読む。
 * testId は Playwright の試験の ID、testIndex は試験のファイルの中で何番目に撮った試験か（画像の名前の先頭の番号）。
 * blank は、空白（全部が同じ色）の画像が撮れたこと（#1602）。その画像は files に入れない。
 */
export type FlowRecord =
  | { kind: 'shot'; spec: string; test: string; testId: string; testIndex: number; seq: number; name: string; files: string[]; blank?: true }
  | { kind: 'result'; spec: string; test: string; status: string }

/**
 * 試験のファイルの名前（flow.e2e.ts → flow）。撮影集のフォルダ名になるので、英小文字・数字・- だけにする
 * （置き場の形は scripts/album-publish.sh。albumSpecNames.test.ts が確かめる。#1334）。
 */
export const specName = (info: TestInfo): string => basename(info.file).replace(/\.e2e\.ts$/, '')

const indexFile = (dir: string): string => join(dir, 'flows', 'index.jsonl')

function record(dir: string, line: FlowRecord): void {
  appendFileSync(indexFile(dir), `${JSON.stringify(line)}\n`)
}

/** 撮影の記録を読む。読めない行があれば止める（番号を数え違えて、前の画像に重ねないため）。 */
function readShots(dir: string): Extract<FlowRecord, { kind: 'shot' }>[] {
  const file = indexFile(dir)
  if (!existsSync(file)) return []
  const shots: Extract<FlowRecord, { kind: 'shot' }>[] = []
  for (const line of readFileSync(file, 'utf8').split('\n')) {
    if (line.trim() === '') continue
    const r = JSON.parse(line) as FlowRecord
    if (r.kind !== 'shot') continue
    if (typeof r.testId !== 'string' || !Number.isInteger(r.testIndex) || !Number.isInteger(r.seq)) {
      throw new Error(`撮影の記録に、試験の ID・番号のない行があります: ${file}`)
    }
    shots.push(r)
  }
  return shots
}

/**
 * 次に撮る画像の番号（試験の並びの番号と場面の番号）を、記録（flows/index.jsonl）から決める。
 * Playwright は、試験が1つ落ちるとワーカーのプロセスを捨て、新しいプロセスで次の試験から流し直す。
 * プロセスの中の記憶で数えると、落ちた試験より後ろの試験が 01 から数え直し、前の試験の画像に重ねて撮る（#665 のレビュー）。
 * そのため、番号はプロセスをまたいで残る記録から数える（試験は1つずつ順に流れる。playwright.config.ts の workers: 1）。
 */
export function nextShotNumbers(
  shots: readonly Extract<FlowRecord, { kind: 'shot' }>[],
  spec: string,
  testId: string,
): { testIndex: number; seq: number } {
  const inSpec = shots.filter((s) => s.spec === spec)
  const mine = inSpec.filter((s) => s.testId === testId)
  const first = mine[0]
  if (first !== undefined) return { testIndex: first.testIndex, seq: Math.max(...mine.map((s) => s.seq)) + 1 }
  return { testIndex: Math.max(0, ...inSpec.map((s) => s.testIndex)) + 1, seq: 1 }
}

/** 今の試験で撮った枚数（自動の「最後の画面」を撮るかの判断に使う）。 */
export function shotsIn(info: TestInfo): number {
  const dir = albumDir()
  if (dir === undefined) return 0
  return readShots(dir).filter((s) => s.testId === info.testId).length
}

/** 今の試験で、空白の画像が撮れた場面の名前（#1602。あれば、撮影集を作る処理を失敗にする）。 */
export function blankShotsIn(info: TestInfo): string[] {
  const dir = albumDir()
  if (dir === undefined) return []
  return readShots(dir).flatMap((s) => (s.testId === info.testId && s.blank === true ? [s.name] : []))
}

/** 1つの場面を、大きさごとに撮ったもの。blank は、全部の画素が同じ色（空白）か。 */
export type Capture = { size: string; image: Buffer; blank: boolean }[]

/**
 * 空白が撮れたときに、撮り直すまでの待ち（ミリ秒）と回数（#1602）。ブラウザは、離れる前の確かめ（beforeunload）で「残る」を選んだ
 * 直後などに、中身があるのに一瞬だけ何も描かない（1秒後には描いていた）。待っても空白のままのものだけを、空白として扱う。
 */
const blankRetry = { waitMs: 500, times: 4 }

/** 今の画面を、撮影集の大きさごと（sizesFor）に撮る。ファイルには書かない。撮り終えたら元の大きさに戻す。 */
export async function capture(page: Page, name: string): Promise<Capture> {
  const original = page.viewportSize()
  const shot: Capture = []
  try {
    for (const size of sizesFor(name)) {
      await page.setViewportSize(size)
      // 大きさを変えた後の配置が落ち着くまで、描画を2回待つ（時計を止めた試験でも終わる待ち方）。
      await waitForFrames(page, 2)
      let image = await page.screenshot({ animations: 'disabled' })
      let blank = isBlankImage(image)
      for (let i = 0; blank && i < blankRetry.times; i++) {
        // ページの時計を止めた試験でも進むよう、ページの外で待つ
        await new Promise((resolve) => setTimeout(resolve, blankRetry.waitMs))
        image = await page.screenshot({ animations: 'disabled' })
        blank = isBlankImage(image)
      }
      shot.push({ size: sizeLabel(size), image, blank })
    }
  } finally {
    if (original !== null) await page.setViewportSize(original)
  }
  return shot
}

/**
 * 今の画面を、撮影集の大きさごと（sizesFor）に撮る（画面に見えている範囲。スクロールしないと見えないものは写らない）。
 * 撮り終えたら元の大きさに戻す。撮影集を作っていないときは何もしない。
 */
export async function snap(page: Page, name: string, info?: TestInfo): Promise<void> {
  if (albumDir() === undefined) return
  if (!namePattern.test(name)) throw new Error(`撮影の名前は英小文字・数字・- だけ（48文字まで）: ${name}`)
  // 試験の外（手順のファイルなど）からは呼ばない。test.info() は試験の中でしか取れない。
  const testInfo = info ?? test.info()
  saveCapture(await capture(page, name), name, testInfo)
}

/**
 * 撮ったものを、撮影集の置き場と記録に書く。空白の画像は置かず、空白だったことを記録する（#1602）。
 * 同じ名前の画像が既にあれば、上書きせずに止める（ほかの試験の画面を、別の試験の見出しの下に出さないため）。
 */
export function saveCapture(shot: Capture, name: string, testInfo: TestInfo): void {
  const dir = albumDir()
  if (dir === undefined) return
  const spec = specName(testInfo)
  const folder = join(dir, 'flows', spec)
  mkdirSync(folder, { recursive: true })
  // 同じ試験のファイルに試験が複数あるので、試験の並びの番号（ファイルの中で何番目に撮ったか）を名前に入れる。
  const { testIndex, seq } = nextShotNumbers(readShots(dir), spec, testInfo.testId)
  const prefix = `${String(testIndex).padStart(2, '0')}-${String(seq).padStart(2, '0')}-${name}`
  const files: string[] = []
  for (const { size, image, blank } of shot) {
    if (blank) continue
    const file = `${prefix}-${size}.png`
    // flag 'wx'：同じ名前のファイルがあれば書かずに止める（上書きしない）。
    try {
      writeFileSync(join(folder, file), image, { flag: 'wx' })
    } catch (e) {
      if ((e as NodeJS.ErrnoException).code === 'EEXIST') {
        throw new Error(`撮影集の画像が既にあります。上書きせずに止めます: flows/${spec}/${file}`)
      }
      throw e
    }
    files.push(`flows/${spec}/${file}`)
  }
  const blank = shot.some((s) => s.blank) ? { blank: true as const } : {}
  record(dir, { kind: 'shot', spec, test: testInfo.title, testId: testInfo.testId, testIndex, seq, name, files, ...blank })
}

/** 試験の結果を記録する（撮影集に、通らなかった試験を出すため）。 */
export function recordResult(info: TestInfo): void {
  const dir = albumDir()
  if (dir === undefined) return
  mkdirSync(join(dir, 'flows'), { recursive: true })
  record(dir, { kind: 'result', spec: specName(info), test: info.title, status: info.status ?? 'unknown' })
}
