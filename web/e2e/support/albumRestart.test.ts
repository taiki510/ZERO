// @vitest-environment node
// 撮影集の画像の番号（album.ts の snap）を確かめる（#665 のレビューの必須1）。
import { spawnSync } from 'node:child_process'
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import type { Page, TestInfo } from '@playwright/test'
import { afterEach, describe, expect, it } from 'vitest'
import { nextShotNumbers, snap, type FlowRecord } from './album.ts'

const here = dirname(fileURLToPath(import.meta.url))
const webDir = join(here, '..', '..')
const made: string[] = []
const tempDir = (): string => {
  const dir = mkdtempSync(join(tmpdir(), 'zero-album-test-'))
  made.push(dir)
  return dir
}
afterEach(() => {
  for (const dir of made.splice(0)) rmSync(dir, { recursive: true, force: true })
})

const shotRecords = (dir: string): Extract<FlowRecord, { kind: 'shot' }>[] =>
  readFileSync(join(dir, 'flows', 'index.jsonl'), 'utf8')
    .split('\n')
    .filter((l) => l.trim() !== '')
    .map((l) => JSON.parse(l) as FlowRecord)
    .filter((r): r is Extract<FlowRecord, { kind: 'shot' }> => r.kind === 'shot')

describe('Issue665 撮影集：試験が落ちても、ほかの試験の画像を上書きしない', () => {
  it('途中の試験が落ちてワーカーのプロセスが入れ替わっても、後ろの試験は続きの番号で撮り、前の試験の画像はそのまま残る', () => {
    const dir = tempDir()
    const run = spawnSync(
      process.execPath,
      [join(webDir, 'node_modules', '@playwright', 'test', 'cli.js'), 'test', '--config', join(here, 'albumRestart', 'playwright.config.ts')],
      { cwd: webDir, encoding: 'utf8', env: { ...process.env, ZERO_ALBUM_DIR: dir, CI: '' } },
    )
    // b がわざと落ちるので、Playwright は失敗で終わる
    expect(run.status, `${run.stdout}\n${run.stderr}`).toBe(1)

    // 前提：c は a と別のプロセスで流れた（Playwright が落ちたプロセスを捨てた）。同じなら、この試験は確かめたいことを確かめていない
    const pids = new Map(
      readFileSync(join(dir, 'pids.txt'), 'utf8')
        .trim()
        .split('\n')
        .map((l) => l.split(' ') as [string, string]),
    )
    expect(pids.get('c')).not.toBe(pids.get('a'))

    const shots = shotRecords(dir)
    expect(shots.map((s) => [s.test, s.testIndex, s.seq, s.name])).toEqual([
      ['a', 1, 1, 'last'],
      ['b', 2, 1, 'step'],
      ['c', 3, 1, 'last'],
    ])
    const files = shots.flatMap((s) => s.files)
    expect(new Set(files).size).toBe(6)
    // 画像の中身は、それぞれの試験が撮ったもの（a の画像が c に置き換わっていない）
    for (const s of shots) {
      for (const f of s.files) expect(readFileSync(join(dir, f), 'utf8')).toBe(s.test)
    }
    // 画像の名前の先頭の番号（試験の並び-場面）も、記録と同じく続きから振られる
    expect(files.map((f) => f.split('/').at(-1))).toEqual([
      '01-01-last-1366x768.png',
      '01-01-last-1920x1080.png',
      '02-01-step-1366x768.png',
      '02-01-step-1920x1080.png',
      '03-01-last-1366x768.png',
      '03-01-last-1920x1080.png',
    ])
  })

  it('同じ名前の画像が既にあれば、上書きせずに止め、記録にも書かない', async () => {
    const dir = tempDir()
    mkdirSync(join(dir, 'flows', 'restart'), { recursive: true })
    const existing = join(dir, 'flows', 'restart', '01-01-last-1366x768.png')
    writeFileSync(existing, 'before')
    const page = {
      viewportSize: () => null,
      setViewportSize: async () => undefined,
      evaluate: async () => undefined,
      screenshot: async () => Buffer.from('after'),
    } as unknown as Page
    const info = { file: '/web/e2e/restart.e2e.ts', testId: 't1', title: 't' } as unknown as TestInfo
    const saved = process.env.ZERO_ALBUM_DIR
    process.env.ZERO_ALBUM_DIR = dir
    try {
      await expect(snap(page, 'last', info)).rejects.toThrow('撮影集の画像が既にあります。上書きせずに止めます: flows/restart/01-01-last-1366x768.png')
    } finally {
      if (saved === undefined) delete process.env.ZERO_ALBUM_DIR
      else process.env.ZERO_ALBUM_DIR = saved
    }
    expect(readFileSync(existing, 'utf8')).toBe('before')
  })

  it('番号は記録から数える：撮ったことのある試験は同じ並びの番号で次の場面、初めての試験はそのファイルの最後の次', () => {
    const shot = (spec: string, testId: string, testIndex: number, seq: number): Extract<FlowRecord, { kind: 'shot' }> => ({
      kind: 'shot', spec, test: testId, testId, testIndex, seq, name: 'n', files: [],
    })
    const shots = [shot('flow', 'a', 1, 1), shot('flow', 'a', 1, 2), shot('flow', 'b', 2, 1), shot('lock', 'x', 1, 1)]
    expect(nextShotNumbers(shots, 'flow', 'a')).toEqual({ testIndex: 1, seq: 3 })
    expect(nextShotNumbers(shots, 'flow', 'c')).toEqual({ testIndex: 3, seq: 1 })
    expect(nextShotNumbers(shots, 'lock', 'y')).toEqual({ testIndex: 2, seq: 1 })
    expect(nextShotNumbers([], 'flow', 'a')).toEqual({ testIndex: 1, seq: 1 })
  })
})
