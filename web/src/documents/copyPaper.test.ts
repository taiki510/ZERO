// 写しの紙の照らし（#550。docs/specs/documents.md 20.10）のうち、受入テスト（documentsCopyMarks・documentsCopy）の偽のサーバーが作らない形。架空の値だけを使う。
import { describe, expect, it } from 'vitest'
import type { DocumentContent, DocumentField } from './api'
import { comparePaper, markChanges, paperState } from './copyPaper'
import type { DocumentPaper, DocumentPaperLine, DocumentPaperPage, IssuedCopy } from './counterApi'

const ID = '0191aaaa-0000-7000-8000-00000000beef'
const line = (label: string, text: string): DocumentPaperLine => ({ label, text, isState: text.startsWith('※') })
const page = (lines: readonly DocumentPaperLine[], over: Partial<DocumentPaperPage> = {}): DocumentPaperPage => ({
  title: '療養計画書', versionText: '第1版', patientNameLines: ['架空 花子'], birthDateText: '1958年3月14日', copyText: '写し　最新', registrationChangeText: null, correctionText: null, lines, referenceText: null, issuedText: null, pageText: '1枚中1枚目', ...over,
})
const paper = (...pages: DocumentPaperPage[]): DocumentPaper => ({ layoutVersion: 1, pages })
const issued = (p: DocumentPaper, printNumber = 3): IssuedCopy => ({
  ...p, printId: 'p', printNumber, printedAt: '2026-12-12T01:20:00Z', pages: p.pages.map((x) => ({ ...x, referenceText: `0191AAAA-BEEF-${printNumber}`, issuedText: '出力 2026/12/12 10:20' })),
})
const content = (...fields: [string, string][]): DocumentContent => ({ entryDate: null, planRound: null, fields: fields.map(([label, kind]) => ({ label, kind }) as unknown as DocumentField) })
const base = paper(page([line('体重', '58.4 kg'), line('検査', 'LDL 142 mg/dL'), line('', 'CRE 0.83 mg/dL'), line('備考', '')]))

describe('REQ-331 HZ-588 comparePaper：窓で見せた紙と、版の状態のほかはちょうど同じときだけ刷る', () => {
  it('文書の番号・出力日時・版の状態だけの違いは同じ紙', () => {
    expect(comparePaper(base, issued(base), ID)).toBe('same')
    expect(comparePaper(base, issued(paper(page(base.pages[0]!.lines, { copyText: '写し　訂正済み（第2版に置き換え）' }))), ID)).toBe('same')
  })
  it.each<[string, DocumentPaper]>([
    ['紙の割り方の版', { ...base, layoutVersion: 2 }],
    ['空の段の数', paper(page([...base.pages[0]!.lines, line('', '')]))],
    ['ページの文', paper(page(base.pages[0]!.lines, { pageText: '2枚中1枚目' }))],
    ['欄の名前の位置', paper(page([line('体重', '58.4 kg'), line('検査', 'LDL 142 mg/dL'), line('備考', 'CRE 0.83 mg/dL'), line('', '')]))],
  ])('印では説明のつかない違い（%s）も刷らない', (_n, other) => {
    expect(comparePaper(base, issued(other), ID)).toBe('marks')
    expect(markChanges(base, other, content())).toBeNull()
  })
  it('本文の違い・別の文書の番号は、違う紙', () => {
    expect(comparePaper(base, issued(paper(page([line('体重', '64.2 kg'), ...base.pages[0]!.lines.slice(1)]))), ID)).toBe('other')
    expect(comparePaper(base, issued(base), '0191aaaa-0000-7000-8000-00000000cafe')).toBe('other')
  })
  it('2枚目だけが別の患者の紙でも、違う紙', () => {
    const two = paper(page([line('体重', '58.4 kg')]), page([line('備考', 'あ')]))
    const mixed = issued(two)
    expect(comparePaper(two, { ...mixed, pages: [mixed.pages[0]!, { ...mixed.pages[1]!, patientNameLines: ['架空 次郎'] }] }, ID)).toBe('other')
  })
})

describe('REQ-331 markChanges：変わった印を、どの欄・どの値のものかと一緒に言う', () => {
  it('並ぶ欄では、すぐ上の値の文で名指す。同じ印が2つに増えれば、増えた1つだけを言う', () => {
    const one = paper(page([line('検査', 'LDL 142 mg/dL'), line('', '※出所が訂正された'), line('', 'CRE 0.83 mg/dL')]))
    const both = paper(page([...one.pages[0]!.lines, line('', '※出所が訂正された')]))
    expect(markChanges(one, both, content(['検査', 'lab_list']))).toBe('CRE 0.83 mg/dLに「※出所が訂正された」が付きました。')
  })
  it('折り返した長い印は1つと数え、ページをまたいだ欄（続き）も同じ欄の名前で言う', () => {
    const long = paper(page([line('体重', '58.4 kg')]), page([line('体重（続き）', '※とても長い架空の印の'), { label: '', text: '続きの文', isState: true }]))
    expect(markChanges(paper(page([line('体重', '58.4 kg')])), long, content(['体重', 'value']))).toBe('体重に「※とても長い架空の印の続きの文」が付きました。')
  })
  it('付いた印と消えた印を、付いたほうから言う。3件からは先頭の2件と件数', () => {
    const before = paper(page([line('体重', '58.4 kg'), line('', '※出所が取消された')]))
    const after = paper(page([line('体重', '58.4 kg'), line('', '※出所が訂正された'), line('', '※取り込めていない訂正あり')], { registrationChangeText: '※確定の後に、氏名の登録が変わった' }))
    expect(markChanges(before, after, content())).toBe('紙の頭に「※確定の後に、氏名の登録が変わった」が付きました。体重に「※出所が訂正された」が付きました。ほか 2件。')
    expect(markChanges(after, before, content())).toContain('体重に「※出所が取消された」が付きました。紙の頭の「※確定の後に、氏名の登録が変わった」がなくなりました。')
  })
})

it('版の状態は、紙の写しの枠の文から「写し」だけを除く', () => {
  expect(paperState(base)).toBe('最新')
})
