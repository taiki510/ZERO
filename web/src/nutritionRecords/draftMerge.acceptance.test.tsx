// #1598（リスクA。REQ-326・REQ-421、HZ-110・HZ-006）の受入テスト（実装前。テスト担当）：栄養指導の記録の下書きの保存が、別の画面の保存と重なったとき。
// 設計：docs/specs/nutrition-records.md 15.11「別の画面の保存と重なったとき」と、visit-flow.md 14.6.1 の CF-V11（V1〜V3・V5・V7・V15・V16 の分）・V13・V14。
// 実装の画面は診察の記録と別（useDraftEditor.ts）なので、再確認の推奨（PR #1605。コード R2：V6・V9・V10、臨床安全 R4：別の患者・別の書きかけ、セキュリティ R4・R5：ロック）もここで確かめる。
// 対象の欄は S・O・A・P、指導を始めた時刻、時間（分）、形、訂正の理由。照らす文・選ぶ欄の部品は records/draftMergeKit.test.tsx（C1〜C5）。架空の患者・職員だけを使う。
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import { resetBoundUser } from '../auth/http'
import type { Session } from '../auth/session'
import {
  autosave, button, cannotPress, choice, choices, dialogs, eraseKept, expectNotice, FIRST, fromMine, fromOther, has, idle, keptLead, keptTexts, lockScreen, lostNotices, lostText, notBody, noticeTexts, noticeWith, pass, pick, press, reauthenticate,
  resume, resumeName, SECOND, Sessions, settle, sides, squeeze, startClock, text, toFinalize, undoName, unlock,
} from '../records/draftMergeKit.test'
import { Workspace } from '../shell/Workspace'
import {
  correctingRecord, dietitian, draftRecord, draftRows, e1, e1pm, enc, field, form, fourFields, minutesField, nav, nHeading, numberOf, p1, p1b, problem, recordsPath, req, serve, squash, timeField, world, writes,
  type Call, type Draft, type Who, type World,
} from './testkit.test'

// ---- 場面 ----

const S = 'S（患者の訴え）'
const O = 'O（食事・体重・検査で分かったこと）'
const A = 'A（評価）'
const P = 'P（計画）'
const own = ['S欄【雛形】', 'O欄【雛形】', 'A欄【雛形】', 'P欄【雛形】']
const saveName = '下書きを保存する'
const TEMPLATE_TEXT = '置き換えの品：（架空）'
const templates = [{ templateId: 't-1', scope: 'own', target: 'nutrition_guidance', name: '間食の相談（架空）', displayOrder: 1, active: true, revision: 1, items: [{ section: 'plan', kind: 'text', body: TEMPLATE_TEXT, label: null, selection: null, choices: [], unit: null, decimalPlaces: null }] }]

/** P1 の書きかけ（初版）。e-2 は同じ読みの別の患者の受付。 */
const first = (over: Partial<World> = {}): World =>
  world({
    encounters: [e1(), enc('e-2', p1b)],
    requests: [req('甲', p1)],
    records: [draftRecord('雛形', { requestId: '甲' })],
    templates,
    ...over,
  })
const second = (): World => first({ records: [correctingRecord('雛形', { requestId: '甲' })] })
const draftOf = (w: World, i = 0): Draft => w.records[i]!.draft!
type Over = Partial<Pick<Draft, 'subjective' | 'objective' | 'assessment' | 'plan' | 'clinicalAt' | 'guidanceMinutes' | 'guidanceForm' | 'correctionReason'>>
/** 別の画面（同じ管理栄養士）が保存した。 */
const otherSaves = (w: World, over: Over, at = FIRST) => void Object.assign(draftOf(w), over, { revision: draftOf(w).revision + 1, lastDraftedAt: at })
const isPut = (c: Call) => c.method === 'PUT' && c.path.endsWith('/draft')
const isRead = (c: Call) => c.method === 'GET' && c.path === recordsPath('e-1')
const puts = (w: World) => w.calls.filter(isPut)
/** 当てはまる次の要求を止める（releaseで進む）。 */
function hold(w: World, match: (c: Call) => boolean) {
  const before = w.on
  let arrived = false
  let open: () => void = () => undefined
  const gate = new Promise<void>((resolve) => (open = resolve))
  w.on = (async (c) => {
    const answer = await before?.(c)
    if (arrived || !match(c)) return answer
    arrived = true
    await gate
    return answer
  }) as World['on']
  return {
    arrived: () => arrived,
    release: async () => {
      expect(arrived, '場面：止めた要求が届いている').toBe(true)
      open()
      await settle()
    },
  }
}
/** 本物と同じく、破棄も revision を照らす（共通の偽のサーバーは照らさない）。 */
const checkDiscard = (w: World) => {
  w.on = (c) => (c.path.endsWith('/discard') && c.body.expectedRevision !== draftOf(w).revision ? problem(409, 'draft-revision-conflict', { currentRevision: draftOf(w).revision, lastDraftedAt: draftOf(w).lastDraftedAt }) : undefined)
}
const type = (el: HTMLElement, value: string) => {
  expect((el as HTMLTextAreaElement).readOnly).toBe(false)
  fireEvent.change(el, { target: { value } })
}
/** F2。保存していない入力・選ばなかった文があれば、検索へ移る前に確かめが出る（web-shell.md 2.2）。 */
async function pressSearch() {
  fireEvent.keyDown(document.activeElement ?? document.body, { key: 'F2' })
  await settle()
}
async function findPatient(who: Who, held?: () => Promise<void>) {
  await pressSearch()
  // 離れる前の保存の結果を待って止まる作りなら、止めた答えを先に返す
  if (held !== undefined && screen.queryByLabelText('患者ID') === null && dialogs().length === 0) await held()
  if (held !== undefined && screen.queryByLabelText('患者ID') === null && dialogs().length > 0) await goAnyway()
  await choosePatient(who)
}
async function choosePatient(who: Who) {
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: numberOf(who) } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID ${numberOf(who)}`) }), { key: 'Enter' })
  await settle()
}
async function openGuidance(who: Who) {
  fireEvent.click(within(nav()).getByRole('button', { name: '栄養指導' }))
  await nHeading(who)
  await settle()
}
const onLogout = vi.fn(async () => undefined)
async function open(w: World, reload?: () => void, mark: RowMark = '09:55'): Promise<World> {
  serve(w)
  if (reload === undefined) render(<Workspace session={dietitian} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={onLogout} />)
  else render(<App reloadPage={reload} />)
  await screen.findByRole('navigation', { name: '業務の行き先' })
  await settle()
  await findPatient(p1)
  await openGuidance(p1)
  // 書きかけが2件あるときは、並びから開く（mark がなければ 09:55 の受付のもの）
  if (draftRows().length > 0) await openRow(mark)
  expect(field('S').readOnly).toBe(false)
  expect(fourFields()[0]).toBe(w.records[0]!.draft!.subjective)
  return w
}
type RowMark = string | ((row: string) => boolean)
async function openRow(mark: RowMark) {
  const row = draftRows().filter((r) => (typeof mark === 'string' ? r.text.includes(mark) : mark(r.text)))
  expect(row, `書きかけの並びの「${String(mark)}」の行`).toHaveLength(1)
  fireEvent.click(row[0]!.button)
  await settle()
}
const collide = async (w: World, mine: string, other: string, at = FIRST) => {
  otherSaves(w, { assessment: other }, at)
  type(field('A'), mine)
  await autosave()
}
/** 選ばなかった文（別の画面の評価）が残ったところ。 */
async function keep(w: World) {
  await collide(w, 'この画面の評価', '別の画面の評価')
  await pick(A, 'mine')
  await resume()
  expect(keptTexts()).toHaveLength(1)
}
const leaveDialog = () => screen.findByRole('dialog', { name: /(画面を移る|ログアウトする)前に確かめてください/ })
async function goAnyway() {
  const d = await leaveDialog()
  fireEvent.click(within(d).getAllByRole('button').find((b) => text(b) !== 'この画面に残る')!)
  await settle()
}

beforeEach(() => {
  startClock()
  onLogout.mockClear()
})

describe('CF-V11（V1 の分）：触っていない欄の、別の画面で書いた内容が、この画面の保存で戻らず消えない', () => {
  type Row = { name: string; over: Over; shown: () => unknown; want: unknown }
  const rows: Row[] = [
    { name: S, over: { subjective: '別の画面の訴え' }, shown: () => field('S').value, want: '別の画面の訴え' },
    { name: O, over: { objective: '別の画面の所見' }, shown: () => field('O').value, want: '別の画面の所見' },
    { name: A, over: { assessment: '別の画面の評価' }, shown: () => field('A').value, want: '別の画面の評価' },
    { name: P, over: { plan: '別の画面の計画' }, shown: () => field('P').value, want: '別の画面の計画' },
    { name: '指導を始めた時刻', over: { clinicalAt: '2026-12-12T01:30:00.000Z' }, shown: () => timeField().value, want: '10:30' },
    { name: '時間', over: { guidanceMinutes: 45 }, shown: () => minutesField().value, want: '45' },
    { name: '形', over: { guidanceForm: 'group' }, shown: () => form('集団').checked, want: true },
    { name: '訂正の理由', over: { correctionReason: '別の画面の理由' }, shown: () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^訂正の理由/ }).value, want: '別の画面の理由' },
  ]
  it.each(rows.flatMap((row) => (['自動の保存', `［${saveName}］`] as const).map((way) => ({ ...row, way }))))('別の画面で「$name」を変えた：$way', async ({ name, over, shown, want, way }) => {
    const corrects = over.correctionReason !== undefined
    const w = await open(corrects ? second() : first())
    otherSaves(w, over)
    const { lastDraftedAt: _at, revision, ...saved } = draftOf(w)
    const [letter, key, label] = name === P ? (['A', 'assessment', A] as const) : (['P', 'plan', P] as const)
    type(field(letter), 'この画面で書いた文')
    if (way === '自動の保存') await autosave()
    else await press(saveName)
    expect(puts(w)).toHaveLength(2)
    expect(puts(w)[1]!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: revision })
    expect(draftOf(w)).toMatchObject({ ...saved, clinicalAt: new Date(saved.clinicalAt).toISOString(), [key]: 'この画面で書いた文' })
    expect(shown()).toBe(want)
    expect(field(letter).value).toBe('この画面で書いた文')
    expect(choices()).toEqual([])
    const words = `別の画面であなたが 10:35 に保存した内容を取り込みました：${name}。この画面で書いた ${label}は残っています。${corrects ? '訂正の理由が、直したところの全部に合っているか、確かめてください。' : ''}`
    expectNotice(words)
    expect(text().split(squeeze('別の画面の内容（10:35）')).length - 1, '替わった欄の印').toBe(1)
    if (way === '自動の保存') return
    type(field(letter), 'この画面で書いた文の続き')
    await press(saveName)
    expect(noticeWith('取り込みました')).toEqual([])
    expect(has('別の画面の内容（10:35）')).toBe(false)
  })
})

describe('CF-V11（V2・V3 の分。終わりまで見るまで選べないことは e2e/draft-merge の診察の記録だけ）：両方で変わった欄だけを選ばせ、選ばなかった内容を残す', () => {
  it('8つの欄：S・O・A・P・時刻・時間・形・理由の順に並び、選ぶ間は書けず・保存も確定も破棄もできない。全部選ぶと、選んだとおりに保存する', async () => {
    const w = await open(second())
    otherSaves(w, { subjective: '別S', objective: '別O', assessment: '別A', plan: '別P', clinicalAt: '2026-12-12T01:30:00.000Z', guidanceMinutes: 45, guidanceForm: 'group', correctionReason: '別の理由' })
    // 形は、この画面で消せないので、元が「個別」、別の画面が「集団」では両方で変わらない。元を「未入力」にした場面は下の試験
    for (const [l, v] of [['S', '今S'], ['O', '今O'], ['A', '今A'], ['P', '今P']] as const) type(field(l), v)
    type(timeField(), '10:20')
    type(minutesField(), '20')
    type(screen.getByRole('textbox', { name: /^訂正の理由/ }), '今の理由')
    await autosave()
    const all = [S, O, A, P, '指導を始めた時刻', '時間', '訂正の理由']
    expect(choices()).toEqual(all)
    expect(has('選んでいない欄：7つ')).toBe(true)
    expect(screen.queryByRole('textbox', { name: /^S（/ }), '選ぶ間は欄に書けない').toBeNull()
    for (const name of [saveName, toFinalize, '訂正をやめる（下書きを破棄）', '下書きを破棄する', 'テンプレート']) expect(cannotPress(button(name)), `［${name}］`).toBe(true)
    for (const [label, unit, other, mine] of [['指導を始めた時刻', '時刻', '10:30', '10:20'], ['時間', '時間', '45', '20'], ['訂正の理由', '理由', '別の理由', '今の理由']] as const) {
      expect(text(choice(label))).toContain(squeeze(other))
      expect(text(choice(label))).toContain(squeeze(mine))
      expect(text(sides(label).mine)).toBe(`この${unit}にする`)
    }
    await pass(10_000)
    expect(puts(w)).toHaveLength(1)
    const want = ['other', 'mine', 'other', 'mine', 'mine', 'other', 'mine'] as const
    for (const [i, label] of all.entries()) {
      expect(cannotPress(button(resumeName))).toBe(true)
      await pick(label, want[i]!)
    }
    await resume()
    expect(draftOf(w)).toMatchObject({ subjective: '別S', objective: '今O', assessment: '別A', plan: '今P', clinicalAt: '2026-12-12T01:20:00.000Z', guidanceMinutes: 45, guidanceForm: 'group', correctionReason: '今の理由' })
    const kept = keptTexts().join(' ')
    for (const part of ['今S', '別O', '今A', '別P', '10:30', '20', '別の理由']) expect(kept).toContain(squeeze(part))
    expect(document.activeElement).toBe(field('S'))
  })

  it('形が両方で変わった（元は未入力）：選ばせ、選んだ形を保存する', async () => {
    const w = first()
    draftOf(w).guidanceForm = null
    await open(w)
    otherSaves(w, { guidanceForm: 'group' })
    fireEvent.click(form('個別'))
    await autosave()
    expect(choices()).toEqual(['形'])
    await pick('形', 'mine')
    await resume()
    expect(draftOf(w).guidanceForm).toBe('individual')
    expect(form('個別').checked).toBe(true)
  })

  it('別の画面だけの S は取り込み、両方で変わった A だけを選ぶ。選ばなかった文が読め、2回目の重なりの後も、両方残る', async () => {
    const w = await open(first())
    otherSaves(w, { subjective: '別の画面の訴え' })
    await collide(w, 'この画面の評価1', '別の画面の評価1')
    expect(choices()).toEqual([A])
    expect(noticeWith(`${S}は、別の画面の内容を取り込みます。`)).toHaveLength(1)
    await pick(A, 'mine')
    await resume()
    expect(draftOf(w)).toMatchObject({ subjective: '別の画面の訴え', assessment: 'この画面の評価1', plan: own[3] })
    expect(keptTexts()[0]!.startsWith(keptLead(fromOther()))).toBe(true)
    await collide(w, 'この画面の評価2', '別の画面の評価2', SECOND)
    await pick(A, 'other')
    await resume()
    expect(draftOf(w).assessment).toBe('別の画面の評価2')
    const kept = keptTexts()
    expect(kept).toHaveLength(2)
    expect(kept[0]!.startsWith(keptLead(fromMine)) && kept[0]!.includes('この画面の評価2')).toBe(true)
    expect(kept[1]).toContain('別の画面の評価1')
    await eraseKept(0)
    expect(keptTexts()).toHaveLength(1)
    notBody()
  })

  it('時間が読めない入力のまま両方で変わった：打った文字のまま見せ、選ぶと欄に残して、今の誤りの文を出す', async () => {
    const w = await open(first())
    otherSaves(w, { guidanceMinutes: 45 })
    type(field('A'), 'この画面の評価')
    type(minutesField(), '30分くらい')
    await autosave()
    expect(choices()).toEqual(['時間'])
    expect(text(choice('時間'))).toContain('30分くらい')
    await pick('時間', 'mine')
    await resume()
    expect(minutesField().value).toBe('30分くらい')
    expect(has('1〜600 の整数で入れてください。')).toBe(true)
    expect(draftOf(w).guidanceMinutes, '読めない入力は送らない').toBe(45)
  })
})

describe('CF-V11（V5・V6・V7・V16 の分）', () => {
  it.each([['続きを書く', '1回目の評価の続き'], ['元の文に戻す', own[2]!]])('V5 サーバーには入ったのに 5xx が返った → %s：選ばせず、画面の文が保存される', async (_, next) => {
    const w = await open(first())
    w.on = (c) => {
      if (!isPut(c) || c.nth > 1) return undefined
      Object.assign(draftOf(w), { assessment: c.body.assessment, revision: draftOf(w).revision + 1 })
      return problem(500, 'internal-error')
    }
    type(field('A'), '1回目の評価')
    await autosave()
    expect(draftOf(w).assessment).toBe('1回目の評価')
    type(field('A'), next)
    await autosave()
    expect(choices()).toEqual([])
    expect(draftOf(w).assessment).toBe(next)
    expect(field('A').value).toBe(next)
  })

  it('V6 読み直しの応答を待つ間に、同じ欄と別の欄に打った文が落ちない', async () => {
    const w = await open(first())
    otherSaves(w, { subjective: '別の画面の訴え' })
    const read = hold(w, isRead)
    type(field('A'), '打ちかけ')
    await autosave()
    expect(read.arrived()).toBe(true)
    type(field('A'), '待つ間に書いた評価')
    type(field('P'), '待つ間に書いた計画')
    await read.release()
    await autosave()
    expect(draftOf(w)).toMatchObject({ subjective: '別の画面の訴え', assessment: '待つ間に書いた評価', plan: '待つ間に書いた計画' })
  })

  // 栄養指導では、保存していない入力がある間は確定を押せない（draftEdit.ts の cannotFinalize）ので、確定で重なるのは窓を開いた後だけ
  it('V7 確定の窓を開いた後に、別の画面で保存された：確定へ進まず、窓を閉じて知らせる。150ms 後の続けての押しでも窓を開かない', async () => {
    const w = await open(first())
    await press(toFinalize)
    expect(dialogs()).toHaveLength(1)
    otherSaves(w, { assessment: '別の画面の評価' })
    await press('確定する', dialogs()[0])
    expect(w.records[0]!.versions).toEqual([])
    expect(dialogs()).toEqual([])
    expectNotice('まだ確定へ進んでいません。別の画面であなたが 10:35 に保存した内容を取り込みました：A（評価）。内容を確かめて、もう一度［内容を確かめて確定する］を押してください。')
    expect(field('A').value).toBe('別の画面の評価')
    await pass(70)
    fireEvent.click(button(toFinalize)!, { detail: 1 })
    await settle()
    expect(dialogs(), '続けての押し').toEqual([])
    expect(writes(w, '/finalize')).toHaveLength(1)
  })

  it.each(['書いてから押した', '窓を開いた後に保存された'])('V7 破棄（%s）：破棄せず、取り込んで知らせる', async (how) => {
    const w = await open(first())
    checkDiscard(w)
    const typed = how === '書いてから押した'
    if (typed) {
      otherSaves(w, { assessment: '別の画面の評価' })
      type(field('P'), 'この画面の計画')
      await press('下書きを破棄する')
    } else {
      await press('下書きを破棄する')
      otherSaves(w, { assessment: '別の画面の評価' })
      fireEvent.change(within(dialogs()[0]!).getByLabelText(/破棄の理由/), { target: { value: '架空の理由' } })
      await press('破棄する', dialogs()[0])
    }
    expect(w.records[0]!.draft).not.toBeNull()
    expect(dialogs()).toEqual([])
    expect(fourFields()).toEqual([own[0], own[1], '別の画面の評価', typed ? 'この画面の計画' : own[3]])
    expectNotice(`何も破棄していません。別の画面であなたが 10:35 に保存した内容を取り込みました：A（評価）。${typed ? 'この画面で書いた P（計画）は残っています。' : ''}内容を確かめて、もう一度［下書きを破棄する］を押してください。`)
  })

  it('V16 保存し直しもまた重なった：30秒待っても送らず、［下書きを保存する］で送る', async () => {
    const w = await open(first())
    w.on = (c) => {
      if (isPut(c) && c.nth <= 2) otherSaves(w, { assessment: `別の画面の評価${c.nth}` }, c.nth === 1 ? FIRST : SECOND)
      return undefined
    }
    type(field('P'), 'この画面の計画')
    await autosave()
    await pass(30_000)
    expect(puts(w)).toHaveLength(2)
    expect(fourFields()).toEqual([own[0], own[1], '別の画面の評価2', 'この画面の計画'])
    await press(saveName)
    expect(puts(w)).toHaveLength(3)
    expect(draftOf(w)).toMatchObject({ assessment: '別の画面の評価2', plan: 'この画面の計画' })
  })
})

describe('CF-V9・CF-V15（栄養指導の分）：選ばなかった文が、別の患者・別の書きかけに出ない（HZ-006）。残っていることに、確定の前・離れる前に気づける', () => {
  const line = '選ばなかった文が、記録の面に残っています。'

  it('同じ読みの別の患者の書きかけを開く：確かめが出て、移った先には残した文が出ず、何も書かれない', async () => {
    const w = await open(first({ records: [draftRecord('雛形', { requestId: '甲' }), draftRecord('隣', { who: p1b, encounterId: 'e-2' })] }))
    const there = structuredClone(w.records[1])
    await keep(w)
    await pressSearch()
    expect(text(await leaveDialog())).toContain(squeeze(line))
    await goAnyway()
    expect(dialogs(), '確かめは1回').toEqual([])
    await choosePatient(p1b)
    await openGuidance(p1b)
    await pass(5000)
    expect(field('S').value).toBe('S欄【隣】')
    expect(keptTexts()).toEqual([])
    for (const part of ['別の画面の評価', 'この画面の評価', '選ばなかった文']) expect(has(part), part).toBe(false)
    expect(w.records[1]).toEqual(there)
  })

  // ［書きかけの並びに戻る］は、同じ受付に書きかけが2件以上あるときだけ出る（nutrition-records.md 15.2）。別の受付の書きかけへは、画面をいったん離れて並びから開く。
  type Way = { name: string; go: () => Promise<void>; back?: () => Promise<void>; second: World['records'][number]; isSecond: (row: string) => boolean; want: string }
  const byList: Way = { name: '同じ受付の訂正の下書き（［書きかけの並びに戻る］から）', go: () => press('書きかけの並びに戻る'), second: correctingRecord('済', { requestId: '甲' }), isSecond: (row) => row.includes('訂正の下書き'), want: '済の訂正' }
  const byNav: Way = {
    name: '別の受付の書きかけ（栄養指導の一覧へ離れて、［栄養指導］から）',
    go: async () => {
      fireEvent.click(within(nav()).getByRole('button', { name: '栄養指導の一覧' }))
      await settle()
    },
    back: () => openGuidance(p1),
    second: draftRecord('午後', { encounterId: 'e-1pm' }),
    isSecond: (row) => row.includes('13:10'),
    want: '午後',
  }
  it.each([byList, byNav])('同じ患者の別の書きかけを開く：確かめが出て、開いた先には残した文が出ない：$name', async ({ go, back, second: other, isSecond, want }) => {
    const w = await open(first({ encounters: [e1(), e1pm()], records: [draftRecord('雛形', { requestId: '甲' }), structuredClone(other)] }), undefined, (row) => !isSecond(row))
    const there = structuredClone(w.records[1])
    await keep(w)
    let asked = 0
    const answer = async () => {
      const d = dialogs()[0]
      if (d === undefined) return
      expect(text(d)).toContain(squeeze(line))
      asked += 1
      fireEvent.click(within(d).getAllByRole('button').find((x) => !/残る|やめる|戻る$/.test(text(x)))!)
      await settle()
    }
    await go()
    await answer()
    await back?.()
    await openRow(isSecond)
    await answer()
    expect(asked, '確かめは1回').toBe(1)
    await waitFor(() => expect(field('S').value).toBe(`S欄【${want}】`))
    await pass(5000)
    expect(keptTexts()).toEqual([])
    for (const part of ['別の画面の評価', 'この画面の評価', '選ばなかった文']) expect(has(part), part).toBe(false)
    expect(w.records[1]).toEqual(there)
  })

  it('読み直しの応答を待つ間に別の患者を開いた：遅れて届いても、開いた先は変わらない', async () => {
    const w = await open(first({ records: [draftRecord('雛形', { requestId: '甲' }), draftRecord('隣', { who: p1b, encounterId: 'e-2' })] }))
    const there = structuredClone(w.records[1])
    otherSaves(w, { subjective: '別の画面の訴え' })
    const read = hold(w, isRead)
    type(field('P'), 'この画面の計画')
    await autosave()
    await findPatient(p1b, read.release)
    if (dialogs().length > 0) await goAnyway()
    await openGuidance(p1b)
    await read.release()
    await pass(5000)
    expect(fourFields()).toEqual(['S欄【隣】', 'O欄【隣】', 'A欄【隣】', 'P欄【隣】'])
    expect(w.records[1]).toEqual(there)
    expect(has('取り込みました')).toBe(false)
    expect(draftOf(w).subjective).toBe('別の画面の訴え')
  })

  it('確定の窓・ログアウトの前に分かる。確定は止めない', async () => {
    const w = await open(first())
    await keep(w)
    await pass(1500)
    await press(/ログアウト/)
    const d = await leaveDialog()
    expect(text(d)).toContain(squeeze(line))
    await press('この画面に残る', d)
    expect(onLogout).not.toHaveBeenCalled()
    await press(toFinalize)
    expect(text(dialogs()[0]!)).toContain(squeeze('選ばなかった文（別の画面で 10:35 に保存したもの）が残っています。写した文のほかは、この内容に入っていません。'))
    await press('確定する', dialogs()[0])
    expect(w.records[0]!.versions).toMatchObject([{ assessment: 'この画面の評価' }])
  })
})

describe('CF-V10・CF-V13（栄養指導の分）：［選んだ内容で書き続ける］の続けての押しと、［入れる前に戻す］', () => {
  const inserted = `${own[3]}\n${TEMPLATE_TEXT}`
  async function insertTemplate() {
    await press('テンプレート')
    const d = dialogs()[0]!
    await settle()
    fireEvent.click(within(d).getByRole('option', { name: /間食の相談/ }))
    await settle()
    fireEvent.click(within(d).getByRole('checkbox', { name: 'この文を入れる' }))
    await press('記録に入れる', d)
    expect(field('P').value).toBe(inserted)
    expect(button(undoName)).not.toBeNull()
  }
  const gone = () => {
    expect(button(undoName)).toBeNull()
    expect(squash(document.body.textContent)).not.toMatch(/＋\d+行/)
  }

  it.each([1, 2])('V10 150ms 後の続けての押し（detail %i）が［テンプレート］に当たらず、フォーカスは body に落ちない', async (detail) => {
    const w = await open(first())
    await collide(w, 'この画面の評価', '別の画面の評価')
    await pick(A, 'mine')
    await resume()
    await pass(70)
    fireEvent.click(button('テンプレート')!, { detail })
    await settle()
    expect(dialogs()).toEqual([])
    notBody()
    await pass(1500)
    await press('テンプレート')
    expect(dialogs()).toHaveLength(1)
  })

  it('V13 テンプレートを入れた後に A を取り込んだら、［入れる前に戻す］が消え、次の保存でも A は別の画面の文のまま', async () => {
    const w = await open(first())
    await insertTemplate()
    otherSaves(w, { assessment: '別の画面の評価' })
    await autosave()
    expect(draftOf(w)).toMatchObject({ assessment: '別の画面の評価', plan: inserted })
    gone()
    type(field('P'), `${inserted}\n続き`)
    await press(saveName)
    expect(puts(w).at(-1)!.body).toMatchObject({ subjective: own[0], objective: own[1], assessment: '別の画面の評価', plan: `${inserted}\n続き` })
  })

  it('V13 P も両方で変わっていて、選んで書き続けた後も、［入れる前に戻す］は出ない', async () => {
    const w = await open(first())
    await insertTemplate()
    otherSaves(w, { assessment: '別の画面の評価', plan: '別の画面の計画' })
    await autosave()
    expect(choices()).toEqual([P])
    gone()
    await pick(P, 'mine')
    await resume()
    gone()
    expect(draftOf(w)).toMatchObject({ assessment: '別の画面の評価', plan: inserted })
  })

  it('V13 409 を待つ間に［入れる前に戻す］を押した：P は前の文に戻り、A は別の画面の文になる', async () => {
    const w = await open(first())
    await insertTemplate()
    otherSaves(w, { assessment: '別の画面の評価' })
    const put = hold(w, isPut)
    await autosave()
    await press(undoName)
    await put.release()
    await autosave()
    expect(choices()).toEqual([])
    expect(draftOf(w)).toMatchObject({ assessment: '別の画面の評価', plan: own[3] })
    gone()
  })
})

describe('CF-V14（栄養指導の分）：重なっていても、ロックはすぐ効き、続きを送らず、解いた後に消えたことが分かる', () => {
  const here: Session = { ...dietitian, tenantCode: 'kakuu-01' }
  const someone: Session = { ...here, userId: 'dev-dietitian-2', displayName: '架空 菜々' }
  async function openApp() {
    resetBoundUser()
    const sessions = new Sessions(here)
    const reload = vi.fn()
    const w = await open(first({ on: (c) => sessions.answer(c) }), reload)
    return { w, sessions, reload }
  }
  type Prepared = { late: () => Promise<void>; /** ロックのときに送り始める保存（今もある動き）。選ぶ間・残した文だけのときは 0。 */ mayPut: number }
  const scenes: [string, (w: World) => Promise<Prepared>][] = [
    ['選ぶ欄がある', async (w) => {
      await collide(w, 'この画面の評価', '別の画面の評価')
      expect(choices()).toEqual([A])
      return { late: async () => undefined, mayPut: 0 }
    }],
    ['選ばなかった文が残っている', async (w) => {
      await keep(w)
      return { late: async () => undefined, mayPut: 0 }
    }],
    ['保存の答えを待っている（ロックの後に 409 が届く）', async (w) => {
      otherSaves(w, { assessment: '別の画面の評価' })
      type(field('A'), 'この画面の評価')
      const put = hold(w, isPut)
      await autosave()
      return { late: put.release, mayPut: 0 }
    }],
    ['409 の後の読み直しの応答を待っている（ロックの後に届く）', async (w) => {
      otherSaves(w, { assessment: '別の画面の評価' })
      type(field('A'), 'この画面の評価')
      const read = hold(w, isRead)
      await autosave()
      return { late: read.release, mayPut: 0 }
    }],
    ['打ってすぐロックし、ロックのときに送り始めた保存が 409 で返る', async (w) => {
      otherSaves(w, { assessment: '別の画面の評価' })
      type(field('A'), 'この画面の評価')
      return { late: async () => undefined, mayPut: 1 }
    }],
  ]
  const lockByButton = async () => void fireEvent.click(screen.getByRole('button', { name: 'ロック' }))
  const calls = (w: World) => writes(w).length + w.calls.filter(isRead).length
  const hidden = () => {
    for (const part of ['春子', 'ハルコ', '0000101', '別の画面の評価', 'この画面の評価', ...own]) expect(text(), part).not.toContain(squeeze(part))
    expect(JSON.stringify([{ ...localStorage }, { ...sessionStorage }])).not.toMatch(/春子|p-1|雛形|画面の評価/)
  }

  it.each(scenes.flatMap(([scene, prepare]) => ([['［ロック］', lockByButton], ['自動ロック', idle]] as const).map(([how, lock]) => ({ scene, prepare, how, lock }))).filter((x) => !(x.scene.startsWith('打ってすぐ') && x.how === '自動ロック')))(
    '$scene：$how（押す直前から数えて、選んでいない内容を送らない）',
    async ({ prepare, lock }) => {
      const { w } = await openApp()
      const { late, mayPut } = await prepare(w)
      const saved = structuredClone(draftOf(w))
      const sent = calls(w)
      await lock()
      await lockScreen()
      expect(dialogs(), 'ロック画面のほかの窓').toHaveLength(1)
      hidden()
      await late()
      await pass(5000)
      hidden()
      expect(calls(w) - sent).toBeLessThanOrEqual(mayPut)
      expect(draftOf(w)).toEqual(saved)
      await unlock()
      await pass(1000)
      const told = lostNotices('栄養指導')
      expect(told).toHaveLength(1)
      expect(text(told[0])).toContain(squeeze(lostText('栄養指導')))
      expect(text(told[0])).not.toMatch(/春子|0000101|画面の評価/)
      expect(told[0]!.contains(document.activeElement)).toBe(false)
    },
  )

  it.each(scenes.slice(0, 4))('%s：別の利用者がログインしたら、知らせも文も出ず、何も送らない', async (_, prepare) => {
    const { w, sessions } = await openApp()
    const { late } = await prepare(w)
    const sent = calls(w)
    await lockByButton()
    await lockScreen()
    sessions.loginAs = someone
    await reauthenticate()
    await late()
    await pass(3000)
    expect(lostNotices('栄養指導')).toEqual([])
    hidden()
    expect(calls(w) - sent).toBe(0)
  })

  it('409 の後の読み直しに失敗して、入力を残したままロックした：解いた後に分かる', async () => {
    const { w, sessions } = await openApp()
    otherSaves(w, { assessment: '別の画面の評価' })
    let failed = false
    w.on = (c) => {
      const auth = sessions.answer(c)
      if (auth !== undefined || failed || !isRead(c)) return auth
      failed = true
      return problem(500, 'internal-error')
    }
    type(field('A'), 'この画面の評価')
    await autosave()
    expect(failed).toBe(true)
    expect(field('A').value).toBe('この画面の評価')
    expect(noticeTexts().length).toBeGreaterThan(0)
    const sent = calls(w)
    await lockByButton()
    await lockScreen()
    hidden()
    await pass(3000)
    expect(calls(w) - sent).toBe(0)
    await unlock()
    await pass(1000)
    expect(lostNotices('栄養指導')).toHaveLength(1)
  })
})
