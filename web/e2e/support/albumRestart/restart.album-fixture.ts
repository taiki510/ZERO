// 撮影集の番号の試験（../albumRestart.test.ts）が Playwright で流す3本（#665 のレビューの必須1）。
// 2本目がわざと落ちる。Playwright は落ちたワーカーのプロセスを捨て、3本目を新しいプロセスで流す。
// ブラウザを使わず、画面の代わりに「どの試験の画面か」を書いた中身を返すものを snap に渡す。
import { appendFileSync } from 'node:fs'
import { join } from 'node:path'
import { expect, test, type Page } from '@playwright/test'
import { snap } from '../album.ts'
import { labelPng } from '../png.ts'

const fakePage = (label: string): Page =>
  ({
    viewportSize: () => null,
    setViewportSize: async () => undefined,
    evaluate: async () => undefined,
    screenshot: async () => labelPng(label),
  }) as unknown as Page

const notePid = (title: string): void => {
  appendFileSync(join(process.env.ZERO_ALBUM_DIR ?? '', 'pids.txt'), `${title} ${process.pid}\n`)
}

test('a', async () => {
  notePid('a')
  await snap(fakePage('a'), 'last')
})

test('b', async () => {
  notePid('b')
  await snap(fakePage('b'), 'step')
  expect('わざと落ちる').toBe('')
})

test('c', async () => {
  notePid('c')
  await snap(fakePage('c'), 'last')
})
