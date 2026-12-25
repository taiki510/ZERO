// #546（画面QS。リスクA）の実装前の受入テスト：V-QS-11（S1）。確かめた後に項目の名前だけが変わった答えを「名前が変わった」と出す。qa が書いた。
// 設計は docs/specs/questionnaire-intake.md 17.19 の6の7、確かめの表の V-QS-11。形は見本 design/mocks/qs-q-states.html。
// 防ぐ誤り：看護師が「たばこ：なし」を確かめた後、管理者が項目を「お酒」に変え、別の職員が主訴だけを直して保存する。答えは「お酒：なし」で残るのに、
// 値が同じなので「ほか N項目は変わっていません。」に数えられ、看護師は聞いていない問いへの「なし」を確認済みにする（HZ-612 の型）。
// 保存の道（本物のサーバー）は通し試験 web/e2e/questionnaire-items.e2e.ts の「V-QS-11 の (a)」で通す。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { facilityRow, itemAnswer, mulberry32, serveItems, squeeze, standardRows, type ItemRow } from './itemsKit.test'
import {
  answer, asDoctor, asNurse, confirmation, entry, history, jst, nurse, openConfirm, openExam, openQuestionnaire, questionnaire, show, unansweredOf, type Json,
} from './testkit.test'

const tobacco = facilityRow('tobacco', 'presence', 'たばこ', 10)
const work = facilityRow('work', 'text', '仕事の内容', 20)
const allergyItem = standardRows().find((r) => r.standardKind === 'allergies')!

/** 看護師が第1版（was）を確認済みにした後、別の医事職員が第2版（now）を保存した問診。 */
function serveChanged(was: readonly Json[], now: readonly Json[], rows: ItemRow[]) {
  const q = questionnaire('q-1', now, {
    changeNumber: 4, entry: entry(now, { versionNumber: 2, enteredAt: jst('10:11') }), lastChangeKind: 'entry_saved', lastChangedAt: jst('10:11'),
    confirmation: confirmation('changed-after-confirmation', 3, was),
  })
  const server = serveItems({ 'e-1': q }, rows)
  server.histories['q-1'] = history(q, {
    confirmations: [{ confirmedThroughChangeNumber: 3, confirmedAt: jst('10:04'), confirmedBy: nurse, confirmedProfession: 'nurse' }],
    entries: [
      { ...entry(was), changeNumber: 3, unansweredStandardKinds: unansweredOf(was), correctionReason: null },
      { ...entry(now, { versionNumber: 2, enteredAt: jst('10:11') }), changeNumber: 4, unansweredStandardKinds: unansweredOf(now), correctionReason: '紙の読み違い' },
    ],
  })
  return server
}

/** 表の行（見出しの行を除く）を、ますごとの文字で読む。 */
const cells = (area: HTMLElement): string[][] => within(area).getAllByRole('row').slice(1).map((r) => [...r.querySelectorAll('th,td')].map((c) => squeeze(c.textContent)))
const box = (where: HTMLElement) => within(where).findByRole('region', { name: '確認済みのあとの変更' })

const places = [
  ['画面Q の変更の表', async () => {
    show(asNurse)
    await openQuestionnaire('e-1')
    return box(document.body)
  }],
  ['医師の［問診票を見る］の変更の表', async () => {
    show(asDoctor)
    const area = await openExam('e-1')
    fireEvent.click(await within(area).findByRole('button', { name: '問診票を見る' }))
    return box(await screen.findByRole('dialog', { name: '問診票を見る' }))
  }],
] as const

type Case = {
  readonly label: string; readonly was: Json[]; readonly now: Json[]; readonly rows: ItemRow[]
  /** 変更の表の行（項目・確認済みの時点・今・変わったか）。 */
  readonly table: string[][]
  readonly unchanged: number
  /** 確認済みにする窓の行（項目 → 前の確認からの変更の列）。 */
  readonly dialog: Record<string, string>
}
const chief = (text: string) => answer('chief_complaint', null, text)
const chiefRow = ['主訴', '頭が痛い', '頭が痛い。昨日から', '変わった']
const chiefSeen = { 主訴: '変わった前：頭が痛い' }
const renamed = (r: ItemRow, name: string): ItemRow => ({ ...r, name, revision: 2 })
/** N は、変わった行のほかの、標準の4つと医療機関の項目の答えと「画像」の数（今の数え方）。(a) では アレルギー・服用中の薬・症状が始まった時期・画像 の4つ。 */
const cases: Case[] = [
  {
    label: '(a) 名前だけが変わり、主訴の値が変わった', was: [itemAnswer(tobacco, 'no'), chief('頭が痛い')], now: [itemAnswer(tobacco, 'no', null, 'お酒'), chief('頭が痛い。昨日から')],
    rows: [renamed(tobacco, 'お酒')], table: [chiefRow, ['お酒', 'たばこ：なし', 'お酒：なし', '名前が変わった']], unchanged: 4, dialog: { ...chiefSeen, お酒: '名前が変わった前：たばこ：なし', アレルギー: '同じ' },
  },
  {
    label: '(a) 変わったのが名前だけ（値の変わった項目が1つもない）', was: [itemAnswer(tobacco, 'no'), chief('頭が痛い')], now: [itemAnswer(tobacco, 'no', null, 'お酒'), chief('頭が痛い')],
    rows: [renamed(tobacco, 'お酒')], table: [['お酒', 'たばこ：なし', 'お酒：なし', '名前が変わった']], unchanged: 5, dialog: { お酒: '名前が変わった前：たばこ：なし', 主訴: '同じ' },
  },
  {
    label: '(a) 「文」の項目の名前だけ', was: [itemAnswer(work, null, '立ち仕事')], now: [itemAnswer(work, null, '立ち仕事', '運動')],
    rows: [renamed(work, '運動')], table: [['運動', '仕事の内容：立ち仕事', '運動：立ち仕事', '名前が変わった']], unchanged: 5, dialog: { 運動: '名前が変わった前：仕事の内容：立ち仕事' },
  },
  {
    label: '(a) 標準の項目が違う名前の間に確かめられ、標準の名前に戻された（QS-b。花粉症への「なし」を、アレルギーへの「なし」と読ませない）',
    was: [itemAnswer(allergyItem, 'no', null, '花粉症')], now: [itemAnswer(allergyItem, 'no')],
    rows: [], table: [['アレルギー', '花粉症：なし', 'アレルギー：なし', '名前が変わった']], unchanged: 4, dialog: { アレルギー: '名前が変わった前：花粉症：なし', 主訴: '同じ' },
  },
  {
    label: '(b) 名前と値の両方', was: [itemAnswer(tobacco, 'no'), chief('頭が痛い')], now: [itemAnswer(tobacco, 'yes', null, 'お酒'), chief('頭が痛い')],
    rows: [renamed(tobacco, 'お酒')], table: [['お酒', 'たばこ：なし', 'お酒：あり', '名前と答えが変わった']], unchanged: 5, dialog: { お酒: '名前と答えが変わった前：たばこ：なし', 主訴: '同じ' },
  },
  {
    label: '(c) 値だけ（今の形のまま。項目の名前を値に付けない）', was: [itemAnswer(tobacco, 'no'), chief('頭が痛い')], now: [itemAnswer(tobacco, 'yes'), chief('頭が痛い')],
    rows: [tobacco], table: [['たばこ', 'なし', 'あり', '変わった']], unchanged: 5, dialog: { たばこ: '変わった前：なし', 主訴: '同じ' },
  },
  {
    label: '(d) 名前を変えて元に戻してから保存した（変わった項目に数えない）', was: [itemAnswer(tobacco, 'no'), chief('頭が痛い')], now: [itemAnswer(tobacco, 'no'), chief('頭が痛い。昨日から')],
    rows: [{ ...tobacco, revision: 3 }], table: [chiefRow], unchanged: 5, dialog: { ...chiefSeen, たばこ: '同じ' },
  },
]

describe('V-QS-11（S1。HZ-612 の型）：確かめた後に名前だけが変わった答えを、変わった項目として前後の名前つきで出し、「変わっていません」「同じ」に数えない', () => {
  it.each(places.flatMap(([place, open]) => cases.map((c) => [place, c.label, open, c] as const)))('%s：%s', async (_, __, open, c) => {
    serveChanged(c.was, c.now, [...standardRows(), ...c.rows])
    const area = await open()
    await waitFor(() => expect(within(area).queryByRole('table')).not.toBeNull())
    // 行の順は決まっていない（値が変わった項目と並ぶ）ので、名前の順にそろえて全部の行を比べる
    const byName = (a: string[], b: string[]) => (a[0]! < b[0]! ? -1 : 1)
    expect(cells(area).sort(byName)).toEqual([...c.table].sort(byName))
    expect(squeeze(area.textContent)).toContain(`ほか${c.unchanged}項目は変わっていません。`)
  })

  it.each(cases.map((c) => [c.label, c] as const))('確認済みにする窓：%s', async (_, c) => {
    serveChanged(c.was, c.now, [...standardRows(), ...c.rows])
    show(asNurse)
    await openQuestionnaire('e-1')
    const dialog = await openConfirm()
    const rows = cells(dialog)
    for (const [name, expected] of Object.entries(c.dialog)) expect(rows.find((r) => r[0] === name)?.[2], name).toBe(expected)
    // 変わった行（名前だけの行も）は、「同じ」の行より前に並ぶ
    const same = rows.map((r) => r[2] === '同じ')
    expect(same.lastIndexOf(false), rows.map((r) => r.join('｜')).join('\n')).toBeLessThan(same.indexOf(true))
    expect(same.filter((x) => !x)).toHaveLength(c.table.length)
  })
})

describe('主な防御（確かめた内容と今の内容の違いを、違いの種類を画面が判断して省かない。HZ-612）：項目ごとに名前・値の変え方を乱数で組み合わせても、変わった項目は全部出て、変わっていない項目は出ない（種は 546・5469・54609）', () => {
  it.each([546, 5469, 54609])('種 %i', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(list: readonly T[]): T => list[Math.floor(random() * list.length)]!
    const words = { yes: 'あり', no: 'なし', unknown: '分からない' } as const
    const presences = ['yes', 'no', 'unknown'] as const
    const rows = Array.from({ length: 12 }, (_, i) => facilityRow(`f${i}`, 'presence', `前の名前${i}番`, 10 + i))
    const changes = rows.map((r) => {
      const before = pick(presences)
      const after = random() < 0.5 ? before : pick(presences)
      return { r, before, after, name: random() < 0.5 ? r.name : r.name.replace('前', '今') }
    })
    const at = `種 ${seed}：${changes.map((c) => `${c.name === c.r.name ? '名前同じ' : '名前違う'}・${c.before}→${c.after}`).join('、')}`
    serveChanged(changes.map((c) => itemAnswer(c.r, c.before)), changes.map((c) => itemAnswer(c.r, c.after, null, c.name)), [...standardRows(), ...changes.map((c) => ({ ...c.r, name: c.name }))])
    show(asNurse)
    await openQuestionnaire('e-1')
    const area = await box(document.body)
    await waitFor(() => expect(within(area).queryByRole('table')).not.toBeNull())
    const expected = changes.flatMap((c): string[][] => {
      const [nameChanged, valueChanged] = [c.name !== c.r.name, c.before !== c.after]
      if (nameChanged) return [[c.name, `${c.r.name}：${words[c.before]}`, `${c.name}：${words[c.after]}`, valueChanged ? '名前と答えが変わった' : '名前が変わった']]
      return valueChanged ? [[c.name, words[c.before], words[c.after], '変わった']] : []
    })
    const key = (r: string[]) => r.join('｜')
    expect(cells(area).map(key).sort(), at).toEqual(expected.map(key).sort())
    expect(squeeze(area.textContent), at).toContain(`ほか${12 - expected.length + 5}項目は変わっていません。`)
    // 空振りでないこと：4通りの変わり方が、どれも1つ以上ある
    expect(new Set(changes.map((c) => `${c.name !== c.r.name}${c.before !== c.after}`)).size, at).toBe(4)
  })
})
