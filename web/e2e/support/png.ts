// 問診の通し試験で添付する画像を、試験の中で作る（中身に文字はない。#546）。撮影集の試験では、ブラウザなしで使う架空の画面にする（#1602）。
import { crc32, deflateSync } from 'node:zlib'

/** 縦長の A4 の形の、灰色1色の PNG（中身に文字はない）。shade を変えて別の画像にする。 */
export const png = (shade: number, width = 620, height = 877): Buffer => grayPng(width, height, () => shade)

/** 灰色の PNG を、画素ごとの明るさ（0〜255）で作る。 */
export function grayPng(width: number, height: number, shade: (x: number, y: number) => number): Buffer {
  const chunk = (type: string, data: Buffer): Buffer => {
    const typed = Buffer.concat([Buffer.from(type, 'ascii'), data])
    const out = Buffer.alloc(typed.length + 8)
    out.writeUInt32BE(data.length, 0)
    typed.copy(out, 4)
    out.writeUInt32BE(crc32(typed), typed.length + 4)
    return out
  }
  const head = Buffer.alloc(13)
  head.writeUInt32BE(width, 0)
  head.writeUInt32BE(height, 4)
  head[8] = 8 // 1画素8ビット、灰色（種類 0）
  const rows = Buffer.alloc((width + 1) * height) // 行の先頭は 0（フィルタなし）
  for (let y = 0; y < height; y++) for (let x = 0; x < width; x++) rows[y * (width + 1) + 1 + x] = shade(x, y)
  return Buffer.concat([Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]), chunk('IHDR', head), chunk('IDAT', deflateSync(rows)), chunk('IEND', Buffer.alloc(0))])
}

/** 「どの試験の画面か」を画素に入れた、空白でない PNG（ブラウザを使わない撮影集の試験の、画面の代わり）。 */
export function labelPng(label: string): Buffer {
  const bytes = Buffer.from(label)
  return grayPng(bytes.length + 1, 1, (x) => bytes[x] ?? 0)
}
