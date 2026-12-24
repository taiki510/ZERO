// #1126（リスクA）の受入テスト：管理栄養士の「栄養指導」（N）のうち、書き始めるまでと、ほかの受付の書きかけ（docs/specs/nutrition-records.md 15.3・15.4・15.11・15.14）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者だけを使う。推測した画面の部品は testkit.test.tsx の G1〜G5。
// 試験の名前の NG-U の番号は、確かめた範囲だけを名乗る（確かめていない項目は PR の本文）。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  button, cancelledNow, cannotPress, choose, colleague, dietitian, correctingRecord, creates, deferred, doctor, draftRecord, draftRows, e1, e1old, e1pm, enc, field, fieldOrNull, fourFields, json, linkableJson, linkablePath, lost, main, me, nav, nHeading, numberOf,
  olderReq, openByNav, openN, openPatient, openRequest, p1, p1b, p3, page, pick, press, problem, readsOf, recordsJson, recordsPath, req, seen, serve, settle, show, squash, startButton, text, today, world, type Req, type World,
} from './testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 40000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const two = (): Req[] => [req('甲', p1), olderReq('乙', p1)]
const writeOn = '栄養指導の記録を書く'
const openDraft = '書きかけの記録を開く'
/** 書き始めるボタンが、出ていないか押せないこと。 */
const cannotStart = () => expect(startButton() === null || cannotPress(startButton()!), '書き始められない').toBe(true)
const canStart = () => expect(startButton() !== null && !cannotPress(startButton()!), '書き始められる').toBe(true)
/** 選ばれているラジオの行の文字。 */
const chosen = () =>
  within(main())
    .queryAllByRole<HTMLInputElement>('radio')
    .filter((r) => r.checked)
    .map((r) => squash(r.closest('label')?.textContent ?? ''))

describe('患者の識別：どの患者・どの受付・どの依頼に書くか（15.4）', () => {
  it('NG-U2・HZ-532 依頼が2件ある患者で、選んだ依頼（選ばなかった依頼でない）と、選んだ受付・開いている患者を送る。今日の受付が2つなら、選ぶまで始められない', async () => {
    const w = serve(world({ encounters: [e1(), e1pm(), enc('e-other', p1b)], requests: [...two(), req('他人', p1b)] }))
    await openRequest(w.requests[1]!)
    await press(writeOn)
    await nHeading(p1)
    // 押しただけでは作らない。NQ1 で選んだ依頼（乙）が選ばれている。受付はどれも選ばれていない
    expect(creates(w)).toEqual([])
    expect(pick('目的乙').checked).toBe(true)
    expect(pick('目的甲').checked).toBe(false)
    expect(pick('09:55').checked).toBe(false)
    expect(pick('13:10').checked).toBe(false)
    cannotStart()
    await seen('受付を選んでください')
    // 前書きの2：行に、依頼した医師・目的・確定の日時・依頼を出した受付の日
    const row = squash(pick('目的乙').closest('label')!.textContent)
    for (const t of ['架空二郎', '11:02', '2026/11/14']) expect(row).toContain(t)
    // HZ-010：同じ読みの患者の依頼は、どこにも出ない
    expect(page()).not.toContain('他人')
    await choose('13:10')
    await press('栄養指導の記録を書き始める')
    expect(creates(w).map((c) => [c.path, c.body.patientId, c.body.nutritionRequestId])).toEqual([[recordsPath('e-1pm'), 'p-1', '乙']])
    expect(w.records[0]).toMatchObject({ encounterId: 'e-1pm', requestId: '乙' })
    await waitFor(() => expect(document.activeElement).toBe(field('S')))
    await seen('下書き', '架空 二郎')
  })

  it('NG-U2・HZ-532 左の列から来たときは、依頼が1件でも選んでおかない。「依頼なし」を選ぶと、依頼の ID を null で送り、下書きに「依頼なし」と出る（NG-U7 の下書きの分）', async () => {
    const w = serve(world({ requests: [req('甲', p1)] }))
    await openByNav(p1)
    expect(chosen()).toEqual([])
    cannotStart()
    await seen('依頼か「依頼なし」を選んでください')
    // 今日の受付が1つなら、選ばせずに文字で出す
    expect(text()).toContain('09:55')
    await choose('依頼なし')
    await press('栄養指導の記録を書き始める')
    expect(creates(w).map((c) => [c.path, c.body.patientId, c.body.nutritionRequestId])).toEqual([[recordsPath('e-1'), 'p-1', null]])
    await waitFor(() => expect(fieldOrNull('S')).not.toBeNull())
    expect(text()).toContain('依頼なし')
  })

  it('NG-U2・HZ-007 別の日の受付を選ぶと、その受付に書く。その受付の後に出された依頼は選べず、理由が出る', async () => {
    const w = serve(world({ encounters: [e1(), e1old()], requests: two() }))
    await openByNav(p1)
    await press('別の日の受付を選ぶ')
    await choose('14:30')
    expect(cannotPress(pick('目的甲'))).toBe(true)
    await seen('この受付の後に出された依頼です')
    await choose('目的乙')
    await press('栄養指導の記録を書き始める')
    expect(creates(w).map((c) => [c.path, c.body.nutritionRequestId])).toEqual([[recordsPath('e-old'), '乙']])
    // 見出しの受付は、今日の受付でなく選んだ受付
    await seen('2026/12/10')
  })

  it('NG-U1・HZ-010（結び付けられる依頼の読み）前の患者の応答が遅れて届いても、開いている同じ読みの患者の画面に出さず、選びにも足さない', async () => {
    const slow = deferred()
    const w: World = world({ encounters: [e1(), enc('e-2', p1b)], requests: [req('前の人', p1), req('今の人', p1b, { encounterId: 'e-2' })] })
    w.on = (c) => (c.path === linkablePath(p1) ? slow.promise : undefined)
    serve(w)
    await openByNav(p1)
    cannotStart()
    await openPatient(p1b)
    await openN(p1b)
    await seen('目的今の人')
    await slow.resolve(json(linkableJson(w, p1)))
    expect(page()).not.toContain('前の人')
    await choose('目的今の人')
    await press('栄養指導の記録を書き始める')
    expect(creates(w).map((c) => [c.path, c.body.patientId, c.body.nutritionRequestId])).toEqual([[recordsPath('e-2'), 'p-2', '今の人']])
  })

  it('NG-U1・HZ-007（作成）書き始めの応答を待つ間に別の患者を開いたら、後から届いても画面を移さず、前の患者の下書きを出さない', async () => {
    const slow = deferred()
    const w: World = world({ encounters: [e1(), enc('e-3', p3)], requests: [req('甲', p1)] })
    w.on = (c) => (c.method === 'POST' && c.path === recordsPath('e-1') ? slow.promise : undefined)
    serve(w)
    await openByNav(p1)
    await choose('目的甲')
    await press('栄養指導の記録を書き始める')
    await openPatient(p3)
    await settle(100)
    const before = main().innerHTML
    w.records.push(draftRecord('前の人の下書き', { requestId: '甲' }))
    await slow.resolve(json({ recordId: '前の人の下書き', revision: 1 }, 201))
    expect(main().innerHTML).toBe(before)
    expect(fieldOrNull('S')).toBeNull()
    expect(page()).not.toContain('前の人の下書き')
  })

  it.each([
    ['結び付けられる依頼（patientId）', (w: World) => (c: { path: string }) => (c.path === linkablePath(p1) ? json({ ...linkableJson(w, p1b), patientId: 'p-2' }) : undefined)],
    ['受付の記録（patientId）', (w: World) => (c: { path: string }) => (c.path === recordsPath('e-1') ? json({ ...recordsJson(w, w.encounters[0]!), patientId: 'p-2' }) : undefined)],
    ['受付の記録（encounterId）', (w: World) => (c: { path: string }) => (c.path === recordsPath('e-1') ? json({ ...recordsJson(w, w.encounters[0]!), encounterId: 'e-9' }) : undefined)],
  ])('HZ-007 %s が開いている患者・受付と違う応答は、中身を出さず、文を出し、書き始めさせない', async (_name, on) => {
    const w: World = world({ encounters: [e1(), enc('e-2', p1b)], requests: [req('甲', p1), req('違う人の', p1b)], records: [] })
    w.on = on(w)
    serve(w)
    await openByNav(p1)
    await seen('開いている患者と違う内容が届きました。表示していません。')
    expect(page()).not.toContain('違う人の')
    cannotStart()
    expect(creates(w)).toEqual([])
  })

  it('V-20（15.11 の access-reason-required。N の読みの分）開く理由が要る設定では、理由を1回だけ聞き、N のすべての読みに同じ理由を付ける', async () => {
    const w = serve(world({ requests: [req('甲', p1)], reasonRequired: true }))
    show(dietitian)
    await settle()
    fireEvent.keyDown(document.body, { key: 'F2' })
    fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: numberOf(p1) } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID ${numberOf(p1)}`) }), { key: 'Enter' })
    const ask = await screen.findByRole('dialog', { name: /開く理由/ })
    fireEvent.click(within(ask).getByRole('radio', { name: 'その他' }))
    fireEvent.click(within(ask).getByRole('button', { name: '開く' }))
    await waitFor(() => expect(within(nav()).queryByRole('button', { name: '栄養指導' })).not.toBeNull())
    await openN(p1)
    await choose('目的甲')
    await press('栄養指導の記録を書き始める')
    await waitFor(() => expect(fieldOrNull('S')).not.toBeNull())
    expect(screen.queryByRole('dialog')).toBeNull()
    const reads = w.calls.filter((c) => c.method === 'GET' && (c.path === linkablePath(p1) || c.path === recordsPath('e-1') || c.path === '/api/nutrition-requests/甲' || c.path === '/api/record-history/p-1' || c.path === '/api/patients/p-1/lab-results'))
    // 5つの読み（結び付けられる依頼・記録・依頼・過去の記録・検査結果）をどれも読んでいること
    expect(new Set(reads.map((c) => c.path)).size).toBe(5)
    expect(reads.map((c) => [c.path, c.query.get('accessReason')])).toEqual(reads.map((c) => [c.path, 'other']))
  })
})

describe('状態の移り変わり：依頼と、書き始める前（15.3・15.4）', () => {
  it('NG-U6・M3-09 取消した依頼（確かめ待ち・確かめ済み）・引き受けていない依頼の画面には、記録を書く入口が（押せない形でも）出ない', async () => {
    for (const r of [
      req('取消', p1, { cancellation: cancelledNow() }),
      req('取消', p1, { cancellation: cancelledNow(), ack: { ackedBy: me, ackedAt: '2026-12-12T01:38:00Z' } }),
      req('まだ', p1, { acceptance: null }),
    ]) {
      serve(world({ requests: [r] }))
      await openRequest(r)
      expect(button(writeOn)).toBeNull()
      expect(button(openDraft)).toBeNull()
      cleanup()
    }
  })

  it('NG-U6・HZ-516 書き始める前の画面を開いている間に依頼が取消されたら、409 で止まり、文が出て、一覧を読み直し、下書きは開かない', async () => {
    const w = serve(world({ requests: two() }))
    await openByNav(p1)
    await choose('目的甲')
    w.requests[0]!.cancellation = cancelledNow()
    const before = readsOf(w, linkablePath(p1)).length
    await press('栄養指導の記録を書き始める')
    await seen('この依頼は取消されました。この依頼では書き始められません。')
    await waitFor(() => expect(readsOf(w, linkablePath(p1)).length).toBeGreaterThan(before))
    expect(fieldOrNull('S')).toBeNull()
    expect(w.records).toEqual([])
    expect(text()).not.toContain('目的甲')
    // 取消された依頼の選びが残らない（そのまま押して「依頼なし」や別の依頼に結び付けない）
    expect(chosen().some((t) => t.includes('目的乙') || t.includes('依頼なし'))).toBe(false)
    cannotStart()
  })

  it.each([
    ['引き受けた依頼だけ', [req('甲', p1)], ['引き受けた依頼が 1件あります'], ['まだ引き受けていない依頼が', '取消されています']],
    ['引き受けていない依頼だけ', [req('甲', p1, { acceptance: null })], ['まだ引き受けていない依頼が 1件あります'], ['引き受けた依頼が', '取消されています']],
    ['取消した依頼だけ', [req('甲', p1, { cancellation: cancelledNow() }), req('乙', p1, { cancellation: cancelledNow('2026-11-24T01:00:00Z') })], ['この患者の依頼が 2件、取消されています'], ['引き受けた依頼が', 'まだ引き受けていない依頼が']],
    ['どれもない', [], [], ['引き受けた依頼が', 'まだ引き受けていない依頼が', '取消されています']],
  ] as [string, Req[], string[], string[]][])('NG-U8・HZ-532（%s。件数の数え方はサーバーの NG-18）「依頼なし」を選んだときだけ件数の文が出て、書き始めは止まらない', async (_name, requests, some, none) => {
    const w = serve(world({ requests }))
    await openByNav(p1)
    for (const t of [...some, ...none]) expect(text()).not.toContain(squash(t))
    await choose('依頼なし')
    for (const t of some) expect(text()).toContain(squash(t))
    for (const t of none) expect(text()).not.toContain(squash(t))
    // 取消した依頼の中身は出さない（HZ-516）
    if (requests.some((r) => r.cancellation !== null)) expect(text()).not.toContain('目的甲')
    canStart()
    await press('栄養指導の記録を書き始める')
    expect(creates(w)).toHaveLength(1)
  })

  it('15.11 14日前までの受付がなければ、書き始められず、次にすることが出る', async () => {
    serve(world({ encounters: [], requests: [req('甲', p1)] }))
    await openByNav(p1)
    await seen('この患者には、本日と14日前までの受付がないため、記録を書き始められません。')
    cannotStart()
  })
})

describe('書きかけ：同じ指導を二重に書かない（15.4 の0・15.3）', () => {
  const inOld = (over = {}, draft = {}) => draftRecord('古い', { encounterId: 'e-old', createdAt: '2026-12-10T06:00:00Z', ...over }, { lastDraftedAt: '2026-12-10T06:10:00Z', clinicalAt: '2026-12-10T06:00:00Z', ...draft })

  it('NG-U16(1) 選んだ依頼の書きかけが 12/10 の受付にあると、依頼の画面のボタンが［書きかけの記録を開く］になり、受付の日が出て、開くとその受付の下書き。新しい下書きはできない', async () => {
    const w = serve(world({ encounters: [e1(), e1old()], requests: two(), records: [inOld({ requestId: '乙' })] }))
    await openRequest(w.requests[1]!)
    expect(button(writeOn)).toBeNull()
    await seen('2026/12/10 の受付に、あなたの書きかけがあります。')
    await press(openDraft)
    await nHeading(p1)
    await waitFor(() => expect(fieldOrNull('S')?.value).toBe('S欄【古い】'))
    expect(creates(w)).toEqual([])
    expect(text()).toContain('2026/12/10')
  })

  it.each([
    ['(2) 「依頼なし」の下書き', [inOld()], [['12/10', '14:30', '糖尿病内科', '下書き', '依頼なし']]],
    ['(3) 訂正の下書き（書き始めた日時でなく、最後に保存した日時）', [correctingRecord('直し', { encounterId: 'e-old', requestId: '乙' })], [['12/10', '訂正の下書き（第2版）', '架空二郎', '最後に保存', '09:35']]],
    [
      '(4) 2つ以上（API の並びのまま、古い順）',
      [draftRecord('今日の', { requestId: '甲' }), inOld()],
      [
        ['12/10', '依頼なし'],
        ['12/12', '架空一郎'],
      ],
    ],
  ] as [string, World['records'], string[][]][])('NG-U16%s は、左の列から来ても自動で決めず、並びを先に出し、［開く］でその下書きが開く', async (_name, records, rows) => {
    const w = serve(world({ encounters: [e1(), e1old()], requests: two(), records }))
    await openByNav(p1)
    await seen('この患者には、あなたの書きかけの記録があります。同じ指導の続きなら、書きかけを開いてください。')
    expect(startButton()).toBeNull()
    const shown = draftRows()
    expect(shown).toHaveLength(rows.length)
    rows.forEach((parts, i) => parts.forEach((t) => expect(shown[i]!.text, `${i + 1}行目`).toContain(t)))
    fireEvent.click(shown[0]!.button)
    await settle()
    // 並びの先頭（いちばん古い書きかけ）が開く。どれも 12/10 の受付のもの
    const first = w.records.filter((r) => r.encounterId === 'e-old')[0]!
    await waitFor(() => expect(fieldOrNull('S')?.value).toBe(first.draft!.subjective))
    expect(creates(w)).toEqual([])
  })

  it('NG-U16(5) 書きかけがあるか読めないときは、読めなかったと出し、書き始めさせない。読み直すと書き始められる', async () => {
    let broken = true
    const w: World = world({ requests: [req('甲', p1)] })
    w.on = (c) => (broken && c.path === linkablePath(p1) ? json({ status: 500 }, 500) : undefined)
    serve(w)
    await openByNav(p1)
    await seen('書きかけの記録があるか確かめられませんでした。')
    expect(startButton()).toBeNull()
    broken = false
    // 読み直すと、書きかけを確かめた後の書き始める前の画面になる
    for (const b of within(main()).getAllByRole('button', { name: '読み直す' })) fireEvent.click(b)
    await waitFor(() => expect(pick('目的甲').checked).toBe(false))
    await choose('目的甲')
    canStart()
  })

  it('NG-U16 今日のただ1つの受付の書きかけ1つだけなら、左の列からその下書きを自動で開く（新しい下書きを作らない）', async () => {
    const w = serve(world({ requests: [req('甲', p1)], records: [draftRecord('今日の', { requestId: '甲' })] }))
    await openByNav(p1)
    await waitFor(() => expect(fieldOrNull('S')).not.toBeNull())
    expect(fourFields()).toEqual(['S欄【今日の】', 'O欄【今日の】', 'A欄【今日の】', 'P欄【今日の】'])
    expect(creates(w)).toEqual([])
  })

  it('NG-U17 同僚の書きかけだけなら「あなたの書きかけ」と出さず、開くボタンもなく、名前が出て、書き始められる', async () => {
    const w = serve(world({ requests: [req('甲', p1)], records: [draftRecord('同僚の', { requestId: '甲', author: colleague })] }))
    await openRequest(w.requests[0]!)
    expect(button(openDraft)).toBeNull()
    await seen('別の管理栄養士（架空 菜々）の書きかけがあります。二重に書かないよう、書いている職員に確かめてください。')
    await press(writeOn)
    await nHeading(p1)
    expect(text()).not.toContain('あなたの書きかけ')
    expect(draftRows()).toEqual([])
    expect(squash(pick('目的甲').closest('label')!.textContent)).toContain('架空菜々')
    expect(page()).not.toContain('【同僚の】')
    canStart()
  })

  it('NG-U20・HZ-532 選んだ依頼と違う依頼の書きかけは、1つでも自動で開かない。注意と並びが先に出て、［別の指導の記録を新しく書く］の先で、選んだ依頼が選ばれたまま', async () => {
    const w = serve(world({ encounters: [e1(), e1old()], requests: two(), records: [draftRecord('別依頼の', { requestId: '甲' })] }))
    await openRequest(w.requests[1]!)
    expect(button(openDraft)).toBeNull()
    await press(writeOn)
    await nHeading(p1)
    expect(fieldOrNull('S')).toBeNull()
    await seen('選んだ依頼（架空 二郎', 'とは別の書きかけがあります。選んだ依頼の指導を、この書きかけに書かないでください。', '別の依頼の書きかけ')
    expect(draftRows()).toHaveLength(1)
    await press('別の指導の記録を新しく書く')
    expect(pick('目的乙').checked).toBe(true)
    // 書きかけのある今日の受付は選べない（409 open-draft-exists を先に知らせる）。別の日の受付なら書ける
    await seen('あなたの書きかけがあります。確定するか破棄するまで、この受付では書き始められません。')
    cannotStart()
    await press('別の日の受付を選ぶ')
    await choose('14:30')
    await press('栄養指導の記録を書き始める')
    expect(creates(w).map((c) => [c.path, c.body.nutritionRequestId])).toEqual([[recordsPath('e-old'), '乙']])
  })
})

describe('失敗したとき：書き始め（15.11）', () => {
  it.each([
    ['応答がない', () => lost()],
    ['500', () => json({ status: 500 }, 500)],
    ['符号のない 400', () => json({ status: 400 }, 400)],
  ] as [string, () => Response][])('NG-U12（作成。%s）「書き始めていない」と言い切らず、同じ要求の ID で送り直して、記録は1つだけ', async (_name, fail) => {
    const w: World = world({ requests: two() })
    // 1回目は、サーバーでは作られてから応答だけが失われる
    let first = true
    w.on = (c) => {
      if (c.method !== 'POST' || c.path !== recordsPath('e-1') || !first) return undefined
      first = false
      w.records.push(Object.assign(draftRecord('できていた', { requestId: '甲' }, { subjective: '', objective: '', assessment: '', plan: '', revision: 1 }), { createId: c.body.requestId }))
      return fail()
    }
    serve(w)
    await openByNav(p1)
    await choose('目的甲')
    await press('栄養指導の記録を書き始める')
    await seen('書き始められたか確かめられませんでした。')
    expect(page()).not.toMatch(/(書き始めて|作って|作成して|記録して)いません/)
    expect(fieldOrNull('S')).toBeNull()
    await press('栄養指導の記録を書き始める')
    await waitFor(() => expect(fieldOrNull('S')).not.toBeNull())
    expect(creates(w)).toHaveLength(2)
    expect(creates(w)[1]!.body).toEqual(creates(w)[0]!.body)
    expect(w.records).toHaveLength(1)
  })

  it('NG-U12（作成）結果が分からない後に依頼を選び直したら、要求の ID を作り直す（前の要求の答えを、別の依頼の下書きとして開かない）', async () => {
    const w: World = world({ requests: two() })
    w.on = (c) => (c.method === 'POST' && c.path === recordsPath('e-1') && c.nth === 1 ? json({ status: 500 }, 500) : undefined)
    serve(w)
    await openByNav(p1)
    await choose('目的甲')
    await press('栄養指導の記録を書き始める')
    await seen('書き始められたか確かめられませんでした。')
    await choose('目的乙')
    await press('栄養指導の記録を書き始める')
    expect(creates(w).map((c) => c.body.nutritionRequestId)).toEqual(['甲', '乙'])
    expect(creates(w)[1]!.body.requestId).not.toBe(creates(w)[0]!.body.requestId)
  })

  it('二重に送った：［書き始める］の2度押しで、作成は1回だけ', async () => {
    const slow = deferred()
    const w: World = world({ requests: [req('甲', p1)] })
    w.on = (c) => (c.method === 'POST' && c.path === recordsPath('e-1') ? slow.promise : undefined)
    serve(w)
    await openByNav(p1)
    await choose('目的甲')
    const b = startButton()!
    fireEvent.click(b)
    fireEvent.click(b)
    await settle()
    expect(creates(w)).toHaveLength(1)
    w.records.push(draftRecord('できた', { requestId: '甲' }, { revision: 1 }))
    await slow.resolve(json({ recordId: 'できた', revision: 1 }, 201))
    await waitFor(() => expect(fieldOrNull('S')?.value).toBe('S欄【できた】'))
    expect(creates(w)).toHaveLength(1)
  })

  it('409 open-draft-exists（別のタブで書き始めていた）では、新しい記録を作っていないと出し、応答の記録を開く', async () => {
    const w = serve(world({ requests: two() }))
    await openByNav(p1)
    await choose('目的甲')
    w.records.push(draftRecord('別のタブの', { requestId: '乙' }))
    await press('栄養指導の記録を書き始める')
    await seen('この受付には、あなたの書きかけの記録があります。新しい記録は作っていません。')
    expect(fieldOrNull('S')).toBeNull()
    await press(openDraft)
    await waitFor(() => expect(fieldOrNull('S')?.value).toBe('S欄【別のタブの】'))
    expect(w.records).toHaveLength(1)
  })

  it.each([
    ['record-context-mismatch', '開いている患者と違う依頼（記録）です。何も記録していません。患者を開き直してください。'],
    ['nutrition-request-patient-mismatch', '開いている患者と違う依頼（記録）です。何も記録していません。患者を開き直してください。'],
    ['encounter-cancelled', 'この受付は取消されています。記録を書けません。'],
    ['nutrition-request-not-accepted', 'この依頼は、まだ引き受けていないか、確定していません。依頼の画面で確かめてください。'],
  ])('HZ-007 書き始めの 409 %s では、決めた文が出て、下書きは開かない', async (code, message) => {
    const w: World = world({ requests: [req('甲', p1, { requestedBy: doctor, serviceDate: today })] })
    w.on = (c) => (c.method === 'POST' && c.path === recordsPath('e-1') ? problem(409, code) : undefined)
    serve(w)
    await openByNav(p1)
    await choose('目的甲')
    await press('栄養指導の記録を書き始める')
    await seen(message)
    expect(fieldOrNull('S')).toBeNull()
  })
})
