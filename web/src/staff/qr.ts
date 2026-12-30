// QR コードを作る（docs/specs/staff-administration.md 20.8）。認証アプリの鍵を読み込ませるためだけに使う。
// 自分で書いた理由：部品を足すと、秘密（認証アプリの鍵）を扱う場所に外のコードが1つ増える。要るのは「短い文字を1つ、決まった強さで描く」だけで、
// 規格（JIS X 0510／ISO/IEC 18004）の一部（8ビットのバイト、誤り訂正 M、型番1〜20）で足りる。
// 読めることは、描いた升目を別に書いた読み取り（web/e2e/support/qrReader.ts）で照らす。

/** 型番ごとの、1つの塊の誤り訂正の符号の数と、塊の数（誤り訂正 M。規格の表）。 */
const eccPerBlock = [10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26]
const blockCount = [1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16]
const maxVersion = eccPerBlock.length

const bit = (value: number, i: number) => ((value >>> i) & 1) === 1

/** 位置合わせの印の中心の座標。 */
function alignmentAt(version: number): number[] {
  if (version === 1) return []
  const count = Math.floor(version / 7) + 2
  const step = Math.ceil((version * 4 + 4) / (count * 2 - 2)) * 2
  const result = [6]
  for (let at = version * 4 + 10; result.length < count; at -= step) result.splice(1, 0, at)
  return result
}

/** 型番に入る符号（データと誤り訂正）の数。 */
function totalCodewords(version: number): number {
  let modules = (16 * version + 128) * version + 64
  if (version >= 2) {
    const count = Math.floor(version / 7) + 2
    modules -= (25 * count - 10) * count - 55
    if (version >= 7) modules -= 36
  }
  return Math.floor(modules / 8)
}
const dataCodewords = (version: number) => totalCodewords(version) - eccPerBlock[version - 1] * blockCount[version - 1]

// ---- 誤り訂正（リード・ソロモン） ----

function multiply(a: number, b: number): number {
  let result = 0
  for (let i = 7; i >= 0; i--) {
    result = (result << 1) ^ ((result >>> 7) * 0x11d)
    result ^= ((b >>> i) & 1) * a
  }
  return result
}

function generator(degree: number): number[] {
  const result = new Array<number>(degree).fill(0)
  result[degree - 1] = 1
  let root = 1
  for (let i = 0; i < degree; i++) {
    for (let j = 0; j < degree; j++) {
      result[j] = multiply(result[j], root)
      if (j + 1 < degree) result[j] ^= result[j + 1]
    }
    root = multiply(root, 2)
  }
  return result
}

function remainder(data: readonly number[], divisor: readonly number[]): number[] {
  const result = divisor.map(() => 0)
  for (const b of data) {
    const factor = b ^ (result.shift() ?? 0)
    result.push(0)
    divisor.forEach((d, i) => {
      result[i] ^= multiply(d, factor)
    })
  }
  return result
}

/** 文字のバイトを、余りの埋め草までそろえたデータの符号にする。 */
function toCodewords(bytes: Uint8Array, version: number): number[] {
  const bits: number[] = []
  const push = (value: number, length: number) => {
    for (let i = length - 1; i >= 0; i--) bits.push((value >>> i) & 1)
  }
  push(0b0100, 4)
  push(bytes.length, version < 10 ? 8 : 16)
  for (const b of bytes) push(b, 8)
  const capacity = dataCodewords(version) * 8
  push(0, Math.min(4, capacity - bits.length))
  push(0, (8 - (bits.length % 8)) % 8)
  const result: number[] = []
  for (let i = 0; i < bits.length; i += 8) result.push(bits.slice(i, i + 8).reduce((acc, b) => (acc << 1) | b, 0))
  for (let pad = 0xec; result.length < dataCodewords(version); pad ^= 0xec ^ 0x11) result.push(pad)
  return result
}

/** 塊に分けて誤り訂正を付け、決まりの順に混ぜる。 */
function interleave(data: readonly number[], version: number): number[] {
  const [blocks, ecc, total] = [blockCount[version - 1], eccPerBlock[version - 1], totalCodewords(version)]
  const shortBlocks = blocks - (total % blocks)
  const shortData = Math.floor(total / blocks) - ecc
  const divisor = generator(ecc)
  const parts: { data: number[]; ecc: number[] }[] = []
  for (let i = 0, at = 0; i < blocks; i++) {
    const length = shortData + (i < shortBlocks ? 0 : 1)
    const part = data.slice(at, at + length)
    at += length
    parts.push({ data: part, ecc: remainder(part, divisor) })
  }
  const result: number[] = []
  for (let i = 0; i <= shortData; i++) for (const p of parts) if (i < p.data.length) result.push(p.data[i])
  for (let i = 0; i < ecc; i++) for (const p of parts) result.push(p.ecc[i])
  return result
}

// ---- 升目 ----

type Grid = boolean[][]
const empty = (size: number): Grid => Array.from({ length: size }, () => new Array<boolean>(size).fill(false))

const masks: readonly ((x: number, y: number) => boolean)[] = [
  (x, y) => (x + y) % 2 === 0,
  (_, y) => y % 2 === 0,
  (x) => x % 3 === 0,
  (x, y) => (x + y) % 3 === 0,
  (x, y) => (Math.floor(x / 3) + Math.floor(y / 2)) % 2 === 0,
  (x, y) => ((x * y) % 2) + ((x * y) % 3) === 0,
  (x, y) => (((x * y) % 2) + ((x * y) % 3)) % 2 === 0,
  (x, y) => (((x + y) % 2) + ((x * y) % 3)) % 2 === 0,
]

/** 読みにくさの点（同じ色の並び、2×2 の塊、位置の印に似た並び、黒の割合）。小さいほどよい。 */
function penalty(grid: Grid): number {
  const size = grid.length
  let score = 0
  let dark = 0
  const lines = [...grid, ...grid.map((_, x) => grid.map((row) => row[x]))]
  for (const line of lines) {
    let run = 1
    for (let i = 1; i <= size; i++) {
      if (i < size && line[i] === line[i - 1]) run++
      else {
        if (run >= 5) score += run - 2
        run = 1
      }
    }
    const text = line.map((m) => (m ? '1' : '0')).join('')
    for (let i = 0; i + 11 <= size; i++) {
      const part = text.slice(i, i + 11)
      if (part === '10111010000' || part === '00001011101') score += 40
    }
  }
  for (let y = 0; y < size; y++)
    for (let x = 0; x < size; x++) {
      if (grid[y][x]) dark++
      if (x + 1 < size && y + 1 < size && grid[y][x] === grid[y][x + 1] && grid[y][x] === grid[y + 1][x] && grid[y][x] === grid[y + 1][x + 1]) score += 3
    }
  return score + Math.floor(Math.abs((dark * 100) / (size * size) - 50) / 5) * 10
}

/** 文字を QR コードの升目（黒なら true。まわりの余白は含まない）にする。長すぎて入らなければ null。 */
export function qrModules(text: string): Grid | null {
  const bytes = new TextEncoder().encode(text)
  let version = 1
  while (version <= maxVersion && 4 + (version < 10 ? 8 : 16) + bytes.length * 8 > dataCodewords(version) * 8) version++
  if (version > maxVersion) return null
  const size = version * 4 + 17
  const base = empty(size)
  const fixed = empty(size)
  const set = (x: number, y: number, dark: boolean, grid = base) => {
    grid[y][x] = dark
    fixed[y][x] = true
  }

  for (let i = 0; i < size; i++) {
    set(6, i, i % 2 === 0)
    set(i, 6, i % 2 === 0)
  }
  for (const [cx, cy] of [
    [3, 3],
    [size - 4, 3],
    [3, size - 4],
  ])
    for (let dy = -4; dy <= 4; dy++)
      for (let dx = -4; dx <= 4; dx++) {
        const [x, y, far] = [cx + dx, cy + dy, Math.max(Math.abs(dx), Math.abs(dy))]
        if (x >= 0 && x < size && y >= 0 && y < size) set(x, y, far !== 2 && far !== 4)
      }
  const centers = alignmentAt(version)
  const last = centers.length - 1
  centers.forEach((cx, i) =>
    centers.forEach((cy, j) => {
      if ((i === 0 && j === 0) || (i === 0 && j === last) || (i === last && j === 0)) return
      for (let dy = -2; dy <= 2; dy++) for (let dx = -2; dx <= 2; dx++) set(cx + dx, cy + dy, Math.max(Math.abs(dx), Math.abs(dy)) !== 1)
    }),
  )
  const writeFormat = (mask: number, grid: Grid) => {
    let rem = mask
    for (let i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >>> 9) * 0x537)
    const bits = ((mask << 10) | rem) ^ 0x5412
    for (let i = 0; i <= 5; i++) set(8, i, bit(bits, i), grid)
    set(8, 7, bit(bits, 6), grid)
    set(8, 8, bit(bits, 7), grid)
    set(7, 8, bit(bits, 8), grid)
    for (let i = 9; i < 15; i++) set(14 - i, 8, bit(bits, i), grid)
    for (let i = 0; i < 8; i++) set(size - 1 - i, 8, bit(bits, i), grid)
    for (let i = 8; i < 15; i++) set(8, size - 15 + i, bit(bits, i), grid)
    set(8, size - 8, true, grid)
  }
  writeFormat(0, base)
  if (version >= 7) {
    let rem = version
    for (let i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >>> 11) * 0x1f25)
    const bits = (version << 12) | rem
    for (let i = 0; i < 18; i++) {
      const [a, b] = [size - 11 + (i % 3), Math.floor(i / 3)]
      set(a, b, bit(bits, i))
      set(b, a, bit(bits, i))
    }
  }

  const codewords = interleave(toCodewords(bytes, version), version)
  let at = 0
  for (let right = size - 1; right >= 1; right -= 2) {
    if (right === 6) right = 5
    for (let step = 0; step < size; step++)
      for (const x of [right, right - 1]) {
        const y = ((right + 1) & 2) === 0 ? size - 1 - step : step
        if (fixed[y][x] || at >= codewords.length * 8) continue
        base[y][x] = bit(codewords[at >>> 3], 7 - (at & 7))
        at++
      }
  }

  let best: Grid | null = null
  let lowest = Infinity
  masks.forEach((mask, n) => {
    const grid = base.map((row, y) => row.map((dark, x) => (fixed[y][x] ? dark : dark !== mask(x, y))))
    writeFormat(n, grid)
    const score = penalty(grid)
    if (score < lowest) [best, lowest] = [grid, score]
  })
  return best
}
