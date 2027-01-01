// @vitest-environment node
// 空白の画像の見分け（blankImage.ts）を確かめる（#1602）。本物のブラウザの画面では album-snap.e2e.ts が確かめる。
import { describe, expect, it } from 'vitest'
import { isBlankImage } from './blankImage.ts'
import { grayPng, png } from './png.ts'

describe('Issue1602 撮影集：空白（全部の画素が同じ色）の画像を見分ける', () => {
  it('1色だけの画像は、白でも灰色でも空白', () => {
    expect(isBlankImage(png(255, 1366, 768))).toBe(true)
    expect(isBlankImage(png(128, 1366, 768))).toBe(true)
  })

  it('1画素でも違えば、最初・最後の画素でも、空白ではない', () => {
    for (const [dx, dy] of [[0, 0], [700, 400], [1365, 767]]) {
      expect(isBlankImage(grayPng(1366, 768, (x, y) => (x === dx && y === dy ? 254 : 255))), `${dx},${dy}`).toBe(false)
    }
  })

  it('PNG でないもの・途中で切れたものは、空白でないことにせずに止める', () => {
    expect(() => isBlankImage(Buffer.from('<html>'))).toThrow('PNG ではありません')
    expect(() => isBlankImage(png(255).subarray(0, 20))).toThrow()
  })
})
