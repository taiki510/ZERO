// 撮影した画像が空白（全部の画素が同じ色）かを見る（#1602）。撮影集で、真っ白な画像を撮れたことにしないため。
// 「中身が少ない」では見ない：ログイン画面のように余白の多い画面も、文字や枠が1画素でもあれば空白ではない。
import { inflateSync } from 'node:zlib'

const signature = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])
/** 色の種類（灰色・RGB・RGBA）ごとの、1画素のバイト数。 */
const bytesPerPixel = new Map([[0, 1], [2, 3], [6, 4]])

/** PNG の全部の画素が同じ色か。PNG でないもの・読めない形の PNG は、空白でないことにせずに止める。 */
export function isBlankImage(image: Buffer): boolean {
  if (!image.subarray(0, 8).equals(signature)) throw new Error('撮影した画像が PNG ではありません')
  let width = 0
  let bpp: number | undefined
  const data: Buffer[] = []
  for (let at = 8; at + 8 <= image.length; ) {
    const length = image.readUInt32BE(at)
    const type = image.toString('latin1', at + 4, at + 8)
    const body = image.subarray(at + 8, at + 8 + length)
    if (type === 'IHDR') {
      width = body.readUInt32BE(0)
      // 1画素の1色が8ビットで、飛び越し（interlace）のないものだけを読む（ブラウザの撮影はこの形）
      if (body[8] === 8 && body[12] === 0) bpp = bytesPerPixel.get(body[9] as number)
    } else if (type === 'IDAT') data.push(body)
    at += length + 12
  }
  if (bpp === undefined || width === 0) throw new Error('撮影した画像の PNG の形を読めません')

  const raw = inflateSync(Buffer.concat(data))
  const stride = width * bpp
  let above = new Uint8Array(stride)
  let row = new Uint8Array(stride)
  let first: Uint8Array | undefined
  for (let start = 0; start + stride < raw.length; start += stride + 1) {
    const filter = raw[start]
    for (let i = 0; i < stride; i++) {
      const left = i < bpp ? 0 : (row[i - bpp] as number)
      const up = above[i] as number
      const corner = i < bpp ? 0 : (above[i - bpp] as number)
      row[i] = (raw[start + 1 + i] as number) + predicted(filter, left, up, corner)
    }
    first ??= row.slice(0, bpp)
    for (let i = 0; i < stride; i++) if (row[i] !== first[i % bpp]) return false
    ;[above, row] = [row, above]
  }
  if (first === undefined) throw new Error('撮影した画像に画素がありません')
  return true
}

/** PNG の行の予測（仕様の5つの種類）。 */
function predicted(filter: number | undefined, left: number, up: number, corner: number): number {
  switch (filter) {
    case 0: return 0
    case 1: return left
    case 2: return up
    case 3: return (left + up) >> 1
    case 4: {
      const p = left + up - corner
      const [a, b, c] = [Math.abs(p - left), Math.abs(p - up), Math.abs(p - corner)]
      return a <= b && a <= c ? left : b <= c ? up : corner
    }
    default: throw new Error('撮影した画像の PNG の行を読めません')
  }
}
