// 画面に描いた QR コードを、撮った画像から読み取る（#84 の SM-V7。docs/specs/staff-administration.md 20.14）。
// 画面が QR コードを描く部品とは別に、qa が ISO/IEC 18004 の決まりから書いた。画面の部品のコードを使わない（同じ誤りを見逃さないため）。
// 依存部品を足さない。画像はブラウザの撮影（PNG）だけを受け付ける。誤りは直さず、誤り訂正の符号が全部合うこと（シンドロームが0）まで確かめる：
// 撮影した升目に1つでも誤りがあれば「読めない」とするので、「直せる範囲の描き間違い」も見つかる。
import { inflateSync } from 'node:zlib'

type Image = { width: number; height: number; dark: (x: number, y: number) => boolean }

/** ブラウザの撮影の PNG（8ビット、RGB か RGBA、飛び越しなし）を、明るさの2値にする。 */
export function readPng(png: Buffer): Image {
  if (png.readUInt32BE(0) !== 0x89504e47) throw new Error('PNG ではない')
  let at = 8
  let width = 0
  let height = 0
  let channels = 0
  const parts: Buffer[] = []
  while (at < png.length) {
    const length = png.readUInt32BE(at)
    const type = png.toString('latin1', at + 4, at + 8)
    const data = png.subarray(at + 8, at + 8 + length)
    if (type === 'IHDR') {
      width = data.readUInt32BE(0)
      height = data.readUInt32BE(4)
      channels = { 2: 3, 6: 4 }[data[9]!] ?? 0
      if (data[8] !== 8 || channels === 0 || data[12] !== 0) throw new Error('撮影の PNG の形が違う')
    } else if (type === 'IDAT') parts.push(data)
    at += 12 + length
  }
  const raw = inflateSync(Buffer.concat(parts))
  const stride = width * channels
  const out = Buffer.alloc(stride * height)
  for (let y = 0; y < height; y++) {
    const filter = raw[y * (stride + 1)]!
    for (let i = 0; i < stride; i++) {
      const left = i >= channels ? out[y * stride + i - channels]! : 0
      const up = y > 0 ? out[(y - 1) * stride + i]! : 0
      const corner = i >= channels && y > 0 ? out[(y - 1) * stride + i - channels]! : 0
      const p = left + up - corner
      const [a, b, c] = [Math.abs(p - left), Math.abs(p - up), Math.abs(p - corner)]
      const paeth = a <= b && a <= c ? left : b <= c ? up : corner
      out[y * stride + i] = (raw[y * (stride + 1) + 1 + i]! + [0, left, up, (left + up) >> 1, paeth][filter]!) & 255
    }
  }
  return { width, height, dark: (x, y) => (out[y * stride + x * channels]! + out[y * stride + x * channels + 1]! + out[y * stride + x * channels + 2]!) / 3 < 128 }
}

/** 画像の中の QR コードを、升目（true が黒）にする。まわりに余白（白）があり、傾いていないこと。 */
export function modulesOf(image: Image): boolean[][] {
  let [left, top, right, bottom] = [image.width, image.height, -1, -1]
  for (let y = 0; y < image.height; y++)
    for (let x = 0; x < image.width; x++)
      if (image.dark(x, y)) [left, top, right, bottom] = [Math.min(left, x), Math.min(top, y), Math.max(right, x), Math.max(bottom, y)]
  if (right < 0) throw new Error('黒い升がない')
  if (left === 0 || top === 0 || right === image.width - 1 || bottom === image.height - 1) throw new Error('まわりに白い余白がない（スマートフォンで読めないことがある）')
  // 左上の目印の一番上の辺は、黒が7升続く。
  let run = 0
  while (image.dark(left + run, top)) run++
  const span = right - left + 1
  const size = Math.round((span / (run / 7) - 17) / 4) * 4 + 17
  if (size < 21 || size > 97 || Math.abs(bottom - top - (right - left)) > 2) throw new Error(`QR コードの大きさが読めない（${size} 升、${span}×${bottom - top + 1} 画素）`)
  const unit = span / size
  return Array.from({ length: size }, (_, r) => Array.from({ length: size }, (__, c) => image.dark(Math.floor(left + (c + 0.5) * unit), Math.floor(top + (r + 0.5) * unit))))
}

// 誤り訂正の符号の数（1つの塊ごと）と、塊の数。版 1〜20（ISO/IEC 18004 の表 9）。並びは L・M・Q・H。
const eccPerBlock = [
  [7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28],
  [10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26],
  [13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30],
  [17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28],
]
const blockCount = [
  [1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8],
  [1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16],
  [1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20],
  [1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25],
]
const masks: ((r: number, c: number) => boolean)[] = [
  (r, c) => (r + c) % 2 === 0, (r) => r % 2 === 0, (_, c) => c % 3 === 0, (r, c) => (r + c) % 3 === 0,
  (r, c) => (Math.floor(r / 2) + Math.floor(c / 3)) % 2 === 0, (r, c) => ((r * c) % 2) + ((r * c) % 3) === 0,
  (r, c) => (((r * c) % 2) + ((r * c) % 3)) % 2 === 0, (r, c) => (((r + c) % 2) + ((r * c) % 3)) % 2 === 0,
]
const multiply = (a: number, b: number): number => {
  let z = 0
  for (let i = 7; i >= 0; i--) z = ((z << 1) ^ ((z >> 7) * 0x11d)) ^ (((b >> i) & 1) * a)
  return z & 255
}

/** 升目から、中の文字を読む。1升でも合わなければ止める。 */
export function decodeQr(modules: boolean[][]): string {
  const size = modules.length
  const version = (size - 17) / 4
  if (!Number.isInteger(version) || version < 1 || version > 20) throw new Error(`扱えない版（${version}）`)
  const at = (r: number, c: number) => (modules[r]![c]! ? 1 : 0)

  // 形の情報（15ビット）。左上のまわりと、右上・左下の写しが同じであること。
  const around: [number, number][] = [[8, 0], [8, 1], [8, 2], [8, 3], [8, 4], [8, 5], [8, 7], [8, 8], [7, 8], [5, 8], [4, 8], [3, 8], [2, 8], [1, 8], [0, 8]]
  const copy: [number, number][] = [...Array.from({ length: 7 }, (_, i) => [size - 1 - i, 8] as [number, number]), ...Array.from({ length: 8 }, (_, i) => [8, size - 8 + i] as [number, number])]
  const bits = (cells: [number, number][]) => cells.reduce((v, [r, c]) => (v << 1) | at(r, c), 0)
  const formats = Array.from({ length: 32 }, (_, data) => {
    let rest = data
    for (let i = 0; i < 10; i++) rest = (rest << 1) ^ ((rest >> 9) * 0x537)
    return ((data << 10) | rest) ^ 0x5412
  })
  const format = formats.indexOf(bits(around))
  if (format < 0 || formats[format] !== bits(copy)) throw new Error('形の情報（誤り訂正の強さとマスク）が読めない')
  const level = [1, 0, 3, 2][format >> 3]! // 01=L、00=M、11=Q、10=H
  const mask = masks[format & 7]!

  // データでない升。
  const fixed = modules.map((row) => row.map(() => false))
  const reserve = (r0: number, c0: number, h: number, w: number) => {
    for (let r = Math.max(0, r0); r < Math.min(size, r0 + h); r++) for (let c = Math.max(0, c0); c < Math.min(size, c0 + w); c++) fixed[r]![c] = true
  }
  reserve(0, 0, 9, 9)
  reserve(0, size - 8, 9, 8)
  reserve(size - 8, 0, 8, 9)
  reserve(6, 0, 1, size)
  reserve(0, 6, size, 1)
  if (version > 1) {
    const n = Math.floor(version / 7) + 2
    const step = Math.ceil((version * 4 + 4) / (n * 2 - 2)) * 2
    const centers = [6, ...Array.from({ length: n - 1 }, (_, i) => size - 7 - (n - 2 - i) * step)]
    for (const r of centers) for (const c of centers) if (!((r === 6 && (c === 6 || c === size - 7)) || (r === size - 7 && c === 6))) reserve(r - 2, c - 2, 5, 5)
  }
  if (version >= 7) {
    reserve(0, size - 11, 6, 3)
    reserve(size - 11, 0, 3, 6)
  }

  // 右下から2列ずつ、上下に折り返しながら読む。
  const stream: number[] = []
  let up = true
  for (let right = size - 1; right >= 1; right -= 2) {
    if (right === 6) right = 5
    for (let i = 0; i < size; i++) {
      const r = up ? size - 1 - i : i
      for (const c of [right, right - 1]) if (!fixed[r]![c]) stream.push(at(r, c) ^ (mask(r, c) ? 1 : 0))
    }
    up = !up
  }
  const words = Array.from({ length: Math.floor(stream.length / 8) }, (_, i) => stream.slice(i * 8, i * 8 + 8).reduce((v, b) => (v << 1) | b, 0))

  // 交互に並んだ塊をほどき、塊ごとに誤り訂正の符号が合うことを確かめる。
  const blocks = blockCount[level]![version - 1]!
  const ecc = eccPerBlock[level]![version - 1]!
  const short = Math.floor(words.length / blocks) - ecc
  const longs = words.length % blocks
  const lengths = Array.from({ length: blocks }, (_, i) => short + (i < blocks - longs ? 0 : 1))
  const data: number[][] = lengths.map(() => [])
  let k = 0
  for (let i = 0; i <= short; i++) for (let b = 0; b < blocks; b++) if (i < lengths[b]!) data[b]!.push(words[k++]!)
  const whole = data.map((d) => [...d])
  for (let i = 0; i < ecc; i++) for (let b = 0; b < blocks; b++) whole[b]!.push(words[k++]!)
  whole.forEach((block, b) => {
    let root = 1
    for (let i = 0; i < ecc; i++) {
      if (block.reduce((v, w) => multiply(v, root) ^ w, 0) !== 0) throw new Error(`誤り訂正の符号が合わない（${b + 1} つ目の塊）。描いた升目が違う`)
      root = multiply(root, 2)
    }
  })

  // 中身（数字・英数字・バイト）。
  const all = data.flat().flatMap((w) => Array.from({ length: 8 }, (_, i) => (w >> (7 - i)) & 1))
  let p = 0
  const take = (n: number) => {
    let v = 0
    for (let i = 0; i < n; i++) v = (v << 1) | all[p++]!
    return v
  }
  const alphabet = '0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:'
  const wide = version >= 10
  const bytes: number[] = []
  const put = (s: string) => bytes.push(...Buffer.from(s, 'latin1'))
  while (all.length - p >= 4) {
    const mode = take(4)
    if (mode === 0) break
    if (mode === 4) for (let n = take(wide ? 16 : 8); n > 0; n--) bytes.push(take(8))
    else if (mode === 2) {
      let n = take(wide ? 11 : 9)
      for (; n >= 2; n -= 2) {
        const v = take(11)
        put(alphabet[Math.floor(v / 45)]! + alphabet[v % 45]!)
      }
      if (n === 1) put(alphabet[take(6)]!)
    } else if (mode === 1) {
      let n = take(wide ? 12 : 10)
      for (; n >= 3; n -= 3) put(String(take(10)).padStart(3, '0'))
      if (n > 0) put(String(take(n === 2 ? 7 : 4)).padStart(n, '0'))
    } else if (mode === 7) take(8) // 文字の符号の指定（1バイトのもの。UTF-8 は 26）
    else throw new Error(`扱えない種類の中身（${mode}）`)
  }
  return Buffer.from(bytes).toString('utf8')
}
