// 予診（#531、docs/specs/preinterview.md）の画面の部品の試験。値はすべて架空。
import { describe, expect, it } from 'vitest'
import { encounterStatuses, isBeforeExamination, isBeforeExaminationFinished } from '../reception/api'
import { statusLabels } from '../reception/format'
import { measurementText, measurementUnits, outOfRangeItems, parsePreinterviewRow, unitLabels } from './preinterview'

describe('予診の表示の決まり（preinterview.md 15節・6.6）', () => {
  it('PI-11：受付の状態のすべての値に名前があり、予診済みは「予診済み」', () => {
    for (const s of encounterStatuses) expect(statusLabels[s]).toBeTruthy()
    expect(statusLabels.pre_examined).toBe('予診済み')
  })

  it('PI-11：測定の単位のすべての値に表示名があり、生の UCUM の符号（Cel・mm[Hg]・/min）を出さない', () => {
    expect(measurementUnits).toEqual(['mm[Hg]', '/min', 'Cel', 'cm', 'kg', '%', 'mg/dL'])
    for (const u of measurementUnits) expect(unitLabels[u]).toBeTruthy()
    expect(unitLabels.Cel).toBe('℃')
    expect(unitLabels['mm[Hg]']).toBe('mmHg')
    expect(unitLabels['/min']).toBe('回/分')
  })

  it('PI-19：予診済みは「診察を始める前」の側に入り、会計の表示で「診察の後」にならない', () => {
    expect(isBeforeExamination('accepted')).toBe(true)
    expect(isBeforeExamination('pre_examined')).toBe(true)
    expect(isBeforeExamination('in_examination')).toBe(false)
    expect(isBeforeExaminationFinished('pre_examined')).toBe(true)
    expect(isBeforeExaminationFinished('examination_finished')).toBe(false)
  })

  it('REQ-106-6・7：測定値の文は名前・値・単位だけで、比較の印・計算値を付けない', () => {
    expect(measurementText({ itemName: '体重', value: '58.4', unit: 'kg' })).toBe('体重 58.4 kg')
    expect(measurementText({ itemName: '血圧（上）', value: '138', unit: 'mm[Hg]' })).toBe('血圧（上） 138 mmHg')
  })

  it('管理栄養士の読み（withheld）は聞き取りなしで読め、範囲の外の答えは形の合うものだけを読む', () => {
    const row = parsePreinterviewRow({
      preinterviewId: 'pi-1', versionId: 'v-1', versionNumber: 1, measuredAt: '2026-12-04T01:00:00Z', recordedAt: '2026-12-04T01:01:00Z',
      recordedBy: { staffId: 's-1', displayName: '架空 看護一' }, profession: 'nurse',
      measurements: [{ measurementId: 'm-1', itemId: 'i-1', itemName: '体重', standardKind: 'body_weight', unit: 'kg', value: '58.4' }],
      withheld: true, voiding: null,
    })
    expect(row.withheld).toBe(true)
    expect(row.interview).toBeNull()
    expect(outOfRangeItems({ outOfRange: [{ itemId: 'i-1', value: '365.0', rangeLow: '34.0', rangeHigh: '42.0' }, { itemId: 3 }] })).toEqual([
      { itemId: 'i-1', value: '365.0', rangeLow: '34.0', rangeHigh: '42.0' },
    ])
  })
})
