// 別の画面の保存と重なったときの決め方と文（#1598。docs/specs/visit-flow.md 14.6.1 の1〜4）の単体試験。画面を動かす試験は draftMerge.acceptance.test.tsx。架空の文だけを使う。
import { describe, expect, it } from 'vitest'
import { addTaken, decide, differenceOf, mergeFields, missingText, sentencesOf, takenText, unchosenInputs, unpickedText, viewOf, worthKeeping, type Choosing, type FieldInput } from './draftMerge'
import { mergeQuotes, noPending, sourcesToSend, type Quotation, type QuotedValue } from './quotations'

const prose = (base: string, server: string, mine: string, sent: readonly string[] = []) => decide({ base, server, mine, sent, sentences: true })

describe('#1598・HZ-110：欄の決め方（元・保存・画面の3つを比べる）', () => {
  it.each([
    ['どちらも変えていない', '前', '前', '前', 'same'],
    ['両方で同じ文に直した', '前', '後', '後', 'same'],
    ['別の画面だけが変えた', '前', '別', '前', 'server'],
    ['別の画面だけが空にした', '前', '', '前', 'server'],
    ['この画面だけが変えた', '前', '前', 'この', 'mine'],
    ['この画面だけが空にした', '前', '前', '', 'mine'],
    ['両方で違う文に直した', '前', '別', 'この', 'choose'],
    ['片方が空にし、片方が直した', '前', '', 'この', 'choose'],
    ['違いが改行と行の前後の空白だけ', '前', '一。二。', ' 一。\n\n二。 ', 'mine'],
    ['違いが数字の間の空白（読みが変わる）', '前', '血圧 12 8', '血圧 128', 'choose'],
  ] as const)('%s', (_, base, server, mine, want) => expect(prose(base, server, mine)).toBe(want))

  it('結果の分からない保存で送った値が保存されていた：別の画面では変わっていない。送った値から直していても選ばせない', () => {
    expect(prose('前', '送った文', '送った文と続き', ['送った文'])).toBe('mine')
    expect(prose('前', '別の文', '送った文', ['送った文'])).toBe('choose')
  })
  it('元と違う値を送った後に元へ戻した欄は、触った欄として扱う（消したはずの文を、別の画面の内容として戻さない）', () => {
    expect(prose('前', '送った文', '前', ['送った文'])).toBe('mine')
    expect(prose('前', '別の文', '前', ['送った文'])).toBe('choose')
  })
  it('日時・時間・形は、文として区切らずに比べる', () => expect(decide({ base: '10:00', server: '10:10', mine: '10:20', sentences: false })).toBe('choose'))
})

describe('#1598：違う所の示し方', () => {
  it('前と後ろで同じ文を除く。数字の小数点では区切らない', () => {
    expect(sentencesOf('体重 64.2 kg。\n 右膝 ')).toEqual(['体重 64.2 kg。', '右膝'])
    expect(differenceOf('一。二。四。', '一。三。四。')).toEqual({ head: ['一。'], tail: ['四。'], server: ['二。'], mine: ['三。'] })
  })
  it('片方に違う文がないとき：元にあった文なら消した、なかった文なら、ないだけと書く', () => {
    expect(missingText('mine', '一。', ['二。'], '一。二。')).toContain('消')
    expect(missingText('server', '一。', ['二。'], '一。')).toBe('（この文はありません）')
  })
})

describe('#1598・HZ-110：選ばなかった文を残すか（PR #1605 の臨床安全 R3）', () => {
  it('選んだ文に、全部の文が続けて同じ順で入っていれば残さない。間に別の文が入っていれば残す', () => {
    expect(worthKeeping('一。二。', '前。一。二。追加。', true)).toBe(false)
    expect(worthKeeping('一。二。', '一。追加。二。', true)).toBe(true)
    expect(worthKeeping('', '一。', true)).toBe(false)
  })
  it('文が全部入っていても、並びが違えば残す（右膝と左膝の所見が入れ替わって読める）', () => {
    expect(worthKeeping('右膝\n腫脹あり\n左膝\n腫脹なし', '右膝\n腫脹なし\n左膝\n腫脹あり', true)).toBe(true)
  })
  it('同じ文の回数が足りなければ残す', () => expect(worthKeeping('腫脹なし\n腫脹なし', '腫脹なし', true)).toBe(true))
})

describe('#1598・CF-V4：見出しの行の「選んでいない欄」（1段に収める）', () => {
  const choice = (key: string, label: string) => ({ key, label, short: key, noun: '文' as const, base: '前', server: '別', mine: 'この' })
  const [o, a, p] = [choice('O', 'O（診察・検査で分かったこと）'), choice('A', 'A（評価）'), choice('P', 'P（計画）')]
  it('1つなら名前の全部、名前の長い O は「O」だけ、2つか3つは短い名前、全部選んだら空', () => {
    expect(unpickedText([o, a, p], {})).toBe('選んでいない欄：O・A・P')
    expect(unpickedText([o, a, p], { O: 'mine', P: 'server' })).toBe('選んでいない欄：A（評価）')
    expect(unpickedText([o, a, p], { A: 'mine', P: 'server' })).toBe('選んでいない欄：O')
    expect(unpickedText([o], { O: 'mine' })).toBe('')
  })
})

describe('#1598：取り込んだことの知らせ', () => {
  const at = (time: string, names: string[], left: string[] = []) => ({ at: time, taken: [{ at: time, names }], left, notes: [], reason: false })
  it('知らせが出ている間にまた重なった：前に取り込んだ欄も書き続け、同じ欄は新しい時刻だけにする', () => {
    const both = addTaken(at('10:35', ['S', 'A']), at('10:38', ['A'], ['P']))
    expect(takenText(both, null, '')).toBe('別の画面であなたが 10:35 に保存した内容を取り込みました：S。別の画面であなたが 10:38 に保存した内容を取り込みました：A。この画面で書いた Pは残っています。')
  })
  it('前に取り込んだ欄を、この画面で書き直してまた重なった：「取り込みました」と「残っています」を並べず、別の画面の内容の印も外す。同じ時刻の分は1つの文にする', () => {
    const field = (key: string, base: string, server: string, mine: string): FieldInput => ({ key, label: key, short: key, noun: '文', base, server, mine, sent: [] })
    const first = viewOf(mergeFields([field('S', '前', '別', '前'), field('A', '前', '別', '前'), field('O', '前', '別', '前')]), '10:35', null, false)
    expect(Object.keys(first.marks)).toEqual(['S', 'A', 'O'])
    const second = viewOf(mergeFields([field('S', '別', '別', 'この'), field('A', '別', '別2', 'この'), field('O', '別', '別', '別'), field('P', '前', '別', '前')]), '10:35', first, false)
    expect(takenText(second.taken, null, '')).toBe('別の画面であなたが 10:35 に保存した内容を取り込みました：O、P。この画面で書いた Sは残っています。')
    expect(Object.keys(second.marks)).toEqual(['O', 'P'])
  })
  it('替えた欄がなくても、止めた操作は「していない」と書く', () => {
    expect(takenText({ at: '10:35', taken: [], left: ['P'], notes: [], reason: false }, 'discard', '下書きを破棄する')).toBe('何も破棄していません。この下書きは、あなたが 10:35 に保存しています。内容を確かめて、もう一度［下書きを破棄する］を押してください。')
    expect(takenText({ at: '10:35', taken: [], left: [], notes: [], reason: false }, null, '')).toBe('')
  })
  it('選んでいない欄は、両方の文を残す（書き続けられなくなったときに、どちらも消さない）', () => {
    const field = (key: string, server: string, mine: string): FieldInput => ({ key, label: key, short: key, noun: '文', base: '前', server, mine, sent: [] })
    const { choices } = mergeFields([field('S', '別', 'この'), field('A', '前', '前')])
    const c = { set: 1, at: '10:35', maybeMine: false, choices, merged: { taken: at('10:35', []), marks: {}, stopped: null }, stopped: null } satisfies Choosing
    expect(unchosenInputs(c, {}).map((k) => k.items)).toEqual([[{ label: 'S', text: '別' }], [{ label: 'S', text: 'この' }]])
    expect(unchosenInputs(c, { S: 'mine' }).map((k) => [k.from, k.items[0]!.text])).toEqual([['別の画面で 10:35 に保存したもの', '別']])
  })
})

describe('#1598・HZ-182：引用の取り込み（この画面の並びをそのまま残さず、足す・外すだけを当てる）', () => {
  const value = (sourceId: string, itemName: string, v: string, standardKind: string | null = null): QuotedValue => ({ sourceKind: 'preinterview_measurement', sourceId, itemName, value: v, unit: '', standardKind })
  const stored = (v: QuotedValue): Quotation =>
    ({ ...v, quotationId: `q-${v.sourceId}`, position: 1, measuredAt: null, collectedOn: null, recordedBy: null, sourceName: null, reportId: null, preinterviewId: null, preinterviewVersionId: null, preinterviewEncounterId: null, sameEncounter: null }) as unknown as Quotation
  const pulse = value('m-1', '脈拍', '72')
  const weight = value('m-2', '体重', '64.2')
  const temp = value('m-3', '体温', '36.5')
  const add = (v: QuotedValue, replaces: string[] = []) => ({ values: [v], state: 'sending' as const, replaces })
  const ids = (server: Quotation[], m: ReturnType<typeof mergeQuotes>) => sourcesToSend(server, m.pending.adds, m.pending.removes).map((r) => r.sourceId)

  it('別の画面で足した・外した引用を入れ、この画面でまだ保存していない引用も足す。違いを文に書く', () => {
    const server = [stored(pulse)]
    const m = mergeQuotes([stored(weight)], server, { adds: [add(temp)], removes: [] }, [])
    expect(ids(server, m)).toEqual(['m-1', 'm-3'])
    expect(m.changed).toMatch(/^O の引用（足した 脈拍 72.*、外した 体重 64\.2.*）$/)
  })
  it('同じ値を両方の画面で足した：二重に送らない（サーバーが断って引用が落ちる）', () => {
    const server = [stored(pulse)]
    const m = mergeQuotes([], server, { adds: [add(pulse)], removes: [] }, [])
    expect(m.pending).toEqual(noPending)
    expect(ids(server, m)).toEqual(['m-1'])
    expect(m.changed).toBeNull()
  })
  it('両方の画面で外した：もうない引用を外す求めを残さない', () => {
    const m = mergeQuotes([stored(pulse)], [], { adds: [], removes: ['m-1'] }, [])
    expect(m.pending).toEqual(noPending)
    expect(m.changed).toBeNull()
  })
  it('この画面で外した値が、別の画面で今の値に引用し直されていた：今の値を残し、そのことを書く', () => {
    const now = value('m-9', '脈拍', '80')
    const server = [stored(now)]
    const m = mergeQuotes([stored(pulse)], server, { adds: [], removes: ['m-1'] }, [])
    expect(ids(server, m)).toEqual(['m-9'])
    expect(m.notes.join('')).toContain('別の画面で引用し直されている')
    expect(m.changed).toBeNull()
  })
  it('結果の分からない保存で送った引用が入っていた：別の画面で足したとは書かない', () => {
    expect(mergeQuotes([], [stored(pulse)], { adds: [add(pulse)], removes: [] }, [[pulse]]).changed).toBeNull()
  })
  it('結果の分からない保存で外した引用が、サーバーで外れていた：「別の画面で外した」と書かない（1件だけの引用を外して、送った並びが空のときも）。別の画面が外した引用は、そう書く', () => {
    expect(mergeQuotes([stored(weight), stored(pulse)], [stored(pulse)], noPending, [[pulse]]).changed).toBeNull()
    expect(mergeQuotes([stored(weight)], [], noPending, [[]]).changed).toBeNull()
    expect(mergeQuotes([stored(weight), stored(pulse)], [], noPending, [[pulse]]).changed).toMatch(/^O の引用（外した 脈拍 72[^、]*）$/)
  })
})
