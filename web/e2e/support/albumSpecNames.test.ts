// 通し試験のファイルの名前が、撮影集の置き場の形に合うことを、PR の時点で確かめる（#1334）。
// 撮影集（Screen album）は main に取り込んだ後にしか動かないので、形に合わない名前（session-user-match.impl など）を
// ここで止める。形の正本は scripts/album-publish.sh（関門）で、そこから読み取って照らす。
import { readdirSync, readFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import type { TestInfo } from '@playwright/test'
import { describe, expect, it } from 'vitest'
import { specName } from './album.ts'

const e2eDir = join(dirname(fileURLToPath(import.meta.url)), '..')
const publishScript = readFileSync(join(e2eDir, '..', '..', 'scripts', 'album-publish.sh'), 'utf8')

/** scripts/album-publish.sh が流れの画像のパスに当てる正規表現（bash の形。この形は JavaScript でも同じ意味）。 */
function flowPathPattern(): RegExp {
  const source = /"\$rel" =~ (\^flows\/\S+\$) \]\]/.exec(publishScript)?.[1]
  if (source === undefined) throw new Error('scripts/album-publish.sh から、流れの画像の形を読み取れません')
  return new RegExp(source)
}

const pathOf = (file: string): string => `flows/${specName({ file } as TestInfo)}/01-01-last-1366x768.png`

describe('Issue1334 撮影集：通し試験のファイルの名前は、置き場の形に合う', () => {
  it('どの *.e2e.ts の流れの画像も、scripts/album-publish.sh が受け付けるパスになる', () => {
    const files = readdirSync(e2eDir, { recursive: true, encoding: 'utf8' }).filter((f) => f.endsWith('.e2e.ts'))
    expect(files.length).toBeGreaterThan(0)
    const pattern = flowPathPattern()
    const rejected = files.filter((f) => !pattern.test(pathOf(f)))
    expect(rejected, 'ファイル名の .e2e.ts より前は、英小文字・数字・- だけにしてください').toEqual([])
  })

  it('名前に . ・ _ ・大文字があると、受け付けない形になる', () => {
    const pattern = flowPathPattern()
    for (const file of ['a.impl.e2e.ts', 'a_b.e2e.ts', 'A.e2e.ts']) expect(pattern.test(pathOf(file)), file).toBe(false)
    expect(pattern.test(pathOf('a-b2.e2e.ts'))).toBe(true)
  })
})
