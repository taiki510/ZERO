// RT-08（docs/specs/record-templates.md 6.2・6.3・15節）：答えを文にする決まりと、欄の後ろに足す決まり。架空の項目・値だけを使う。
import { describe, expect, it } from 'vitest'
import type { Soap } from './api'
import type { TemplateItem } from './templateApi'
import { composedText, excludedItems, firstInvalid, hasAnswer, numberError, planInsert, type Answers } from './templateText'

const text = (section: TemplateItem['section'], body: string): TemplateItem => ({ section, kind: 'text', body, label: null, selection: null, choices: [], unit: null, decimalPlaces: null })
const choice = (section: TemplateItem['section'], label: string, choices: string[], selection: 'single' | 'multiple' = 'single'): TemplateItem => ({ section, kind: 'choice', body: null, label, selection, choices, unit: null, decimalPlaces: null })
const num = (section: TemplateItem['section'], label: string, unit: string, decimalPlaces = 0): TemplateItem => ({ section, kind: 'number', body: null, label, selection: null, choices: [], unit, decimalPlaces })

const items = [
  choice('subjective', '喫煙', ['なし', 'あり']),
  choice('subjective', '症状', ['口渇', '多尿', 'なし'], 'multiple'),
  num('subjective', '歩数', '{steps}/d'),
  num('objective', '体温', 'Cel', 1),
  text('plan', '食事の記録を続けることを確認した。\n次回、記録を一緒に見る。'),
]
const soap = (over: Partial<Soap> = {}): Soap => ({ subjective: '', objective: '', assessment: '', plan: '', ...over })
const answer = (a: Partial<Answers[number]>) => ({ choices: [], value: '', include: false, ...a })

describe('REQ-304・RT-08：答えを文にする', () => {
  it('3つの種類を項目の順に改行でつなぎ、複数選択は選択肢の順、7.0 は 7.0 のまま', () => {
    const answers: Answers = { 0: answer({ choices: [0] }), 1: answer({ choices: [1, 0] }), 2: answer({ value: '6000' }), 3: answer({ value: '7.0' }), 4: answer({ include: true }) }
    expect(composedText(items, answers)).toEqual({
      subjective: '喫煙：なし\n症状：口渇、多尿\n歩数：6000 歩/日',
      objective: '体温：7.0 ℃',
      plan: '食事の記録を続けることを確認した。\n次回、記録を一緒に見る。',
    })
    expect(excludedItems(items, answers)).toEqual([])
  })

  it('答えのない項目と、選んでいない決まった文は行ごと出さず、「なし」などを補わない', () => {
    const answers: Answers = { 2: answer({ value: '6000' }) }
    expect(composedText(items, answers)).toEqual({ subjective: '歩数：6000 歩/日' })
    expect(excludedItems(items, answers)).toEqual(['S：喫煙', 'S：症状', 'O：体温', 'P：文「食事の記録を続けるこ…」'])
    expect(hasAnswer(items, {})).toBe(false)
    expect(composedText(items, {})).toEqual({})
  })

  it('TV-8：全角・7桁・桁を超える小数・符号・指数の数値は誤りで、文にせず、直さない', () => {
    const steps = items[2]
    for (const bad of ['６０００', '1234567', '6.5', '-1', '1e3', ' 1', '1.', '.5']) {
      expect(numberError(steps, bad), bad).not.toBeNull()
      expect(composedText(items, { 2: answer({ value: bad }) })).toEqual({})
      expect(firstInvalid(items, { 2: answer({ value: bad }) })).toBe(2)
    }
    expect(numberError(items[3], '7.55')).toBe('体温は小数1桁までで入れてください（例：7.5）。')
    expect(numberError(steps, '999999')).toBeNull()
    expect(excludedItems(items, { 2: answer({ value: '-1' }) })).toContain('S：歩数（直してください）')
  })

  it('今の文の後ろに足す。空の欄はそのまま、改行で終わる欄には改行を足さず、入る文のない欄は触らない', () => {
    const plan = planInsert(soap({ subjective: '今の文', objective: '所見\n', assessment: '評価' }), { subjective: 'a\nb', objective: 'c', plan: 'd' })
    expect(plan).toEqual({ ok: true, next: soap({ subjective: '今の文\na\nb', objective: '所見\nc', assessment: '評価', plan: 'd' }), addedLines: { subjective: 2, objective: 1, plan: 1 } })
  })

  it('上限ちょうどは入り、1文字超えたらどの欄にも入れない', () => {
    expect(planInsert(soap({ subjective: 'あ'.repeat(19998) }), { subjective: 'い' }).ok).toBe(true)
    expect(planInsert(soap({ subjective: 'あ'.repeat(19999) }), { subjective: 'い', objective: 'う' })).toEqual({ ok: false, field: 'subjective', length: 20001 })
  })
})
