// @vitest-environment node
// K の目標の写し（kTargets.ts）が、体験の設計 6節の表と合っていることと、出力の形を確かめる（#857）。
import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import { formatCounts, type SceneCount } from './caseMeter.ts'
import { K_TARGETS, targetForScene } from './kTargets.ts'

const doc = readFileSync(new URL('../../../docs/specs/experience-design.md', import.meta.url), 'utf8')
const section6 = doc.slice(doc.indexOf('## 6. 場面ごとの手数の目標'), doc.indexOf('## 7.'))
const rows = section6.split('\n').filter((l) => /^\| K-\d+ /.test(l))

const scene = (id: string, over: Partial<SceneCount> = {}): SceneCount => ({
  id,
  who: '医事職員A',
  operations: 6,
  clicks: 4,
  keys: 1,
  entries: 1,
  characters: 3,
  duplicateInZero: [],
  duplicateOutside: [],
  screenChanges: 2,
  dialogs: 0,
  waitsMs: [10],
  ...over,
})

describe('K の目標が体験の設計 6節の表と合う（#857）', () => {
  it('6節の表の K の ID がすべて写してある（過不足なし）', () => {
    expect(rows.map((r) => r.split('|')[1].trim())).toEqual(K_TARGETS.map((k) => k.id))
  })
  it.each(K_TARGETS)('$id の目標（操作／画面の移り変わり）が表と同じ', (k) => {
    const row = rows.find((r) => r.startsWith(`| ${k.id} `))
    expect(row).toBeDefined()
    // 目標の欄は「4 ／ 1（…）」「入力 4 を除いて 3 ／ 1（…）」の形。「／」の前の最後の数と、後ろの最初の数を読む。
    const cell = (row ?? '').split('|')[5]
    const [left, right] = cell.split('／')
    const ops = [...left.replace(/入力\s*\d+\s*を除いて/, '').matchAll(/\d+/g)].map((x) => Number(x[0]))
    expect(ops.at(-1)).toBe(k.operations)
    expect(Number(/\d+/.exec(right)?.[0])).toBe(k.screenChanges)
  })
})

describe('formatCounts が K の ID と目標を場面と並べて出す（#857）', () => {
  it('対応する場面に K の ID・目標・入力を除く操作が出る。目標を超えても例外にならない', () => {
    const out = formatCounts('CASE-01（T-02）', [scene('1 受付'), scene('2 その他')])
    const lines = out.split('\n')
    const k01 = lines.find((l) => l.startsWith('| 1 受付 '))
    expect(k01).toContain('K-01')
    expect(k01).toContain('目標 4 ／ 1')
    // 入力を除く操作 = 6 - 1 = 5（目標 4 を超えている）
    expect(k01).toContain('| 5 |')
    expect(lines.find((l) => l.startsWith('| 2 その他 '))).toContain('―')
  })
  it('場面の id と K の対応は 1→K-01、3→K-07、4→K-02、5の引用→K-04、7→K-06、9→K-08、10→K-10、11→K-09', () => {
    const ids = ['1 受付', '3 予診を記録する', '4 経過を見る', '5 診察し、記録を書く', '5の引用 予診', '5の続き', '7 確かめて確定する', '9 会計連携に送る', '9の後 会計', '10 処方箋を刷って渡す', '11 次の予約を取る'].map((s) => targetForScene(s)?.id ?? null)
    expect(ids).toEqual(['K-01', 'K-07', 'K-02', null, 'K-04', null, 'K-06', 'K-08', null, 'K-10', 'K-09'])
  })
})
