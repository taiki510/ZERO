// #1126（リスクA）の受入テスト：依頼した医師の「栄養指導の記録・未読」（NU1）・「栄養指導の記録」（NV）と、過去の記録（H）の栄養指導の行（docs/specs/nutrition-records.md 15.8〜15.12・15.14）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者だけを使う。推測した画面の部品は testkit.test.tsx の G1〜G5。
// 診察画面 X の札と X.参照「栄養指導」のタブは、通し試験（web/e2e/nutrition-records.e2e.ts）で本物の API の応答から確かめる。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import {
  button, cannotPress, card, clerk, deferred, dietitian, doctor, doctor2, draftRecord, enc, e1, finalizedRecord, historyItem, historyRow, json, latest, lost, main, me, nav, numberOf, nurse, nvHeading, openByNav, openHistory, openPatient, p1, p1b, p3, page,
  physician, physician2, press, problem, readsOf, req, seen, serve, settle, show, squash, text, unreadJson, version, versionJson, voidedNow, world, writes, type Rec, type World,
} from './testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 40000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const readButton = () => button('読んだ')
const ackButton = () => button('取消を確かめたと記録する')
const mine = (id: string, over: Partial<Rec> = {}) => finalizedRecord(id, { requestId: '甲', ...over })
const corrected = (id: string, readVersionIds: string[], over: Partial<Rec> = {}) => mine(id, { versions: [version(id, 1, `【${id}の1】`), version(id, 2, `【${id}の2】`)], readVersionIds, ...over })
const asDoctor = (over: Partial<World> = {}) => world({ me: doctor, requests: [req('甲', p1), req('乙', p1b, { encounterId: 'e-2' })], encounters: [e1(), enc('e-2', p1b)], ...over })

const unreadItem = () => within(nav()).getByRole('button', { name: /^栄養指導の記録・未読/ })
async function openUnread(session: Session = physician) {
  show(session)
  await settle()
  fireEvent.click(unreadItem())
  await screen.findByRole('heading', { level: 1, name: /^栄養指導の記録・未読/ })
  await settle()
}
const unreadRows = () =>
  within(main())
    .getAllByRole('row')
    .filter((r) => within(r).queryAllByRole('cell').length > 0)
const openRow = async (i: number) => {
  fireEvent.click(unreadRows()[i]!)
  await press('患者を開いて記録を読む')
}
/** 未読の一覧の先頭の行から NV を開く。 */
async function openReading(w: World, session: Session = physician) {
  serve(w)
  await openUnread(session)
  await openRow(0)
  await nvHeading(p1)
  await settle()
}
/** 過去の記録の行の［開いて読む］から NV を開く（未読の一覧に出ない記録）。 */
async function openFromHistory(mark: string, session: Session = physician) {
  show(session)
  await settle()
  await openPatient(p1)
  await openHistory()
  fireEvent.click(within(historyItem(mark)).getByRole('button', { name: '開いて読む' }))
  await nvHeading(p1)
  await settle()
}

describe('未読の一覧 NU1（15.8）', () => {
  it('NG-U9（NU1）3つの状態を決めた文字で出し、取消（未確かめ）を先頭に集める。行の患者は、その行の記録の患者（同じ読みの組でも。HZ-001・HZ-010）。一覧に［読んだ］はない', async () => {
    const w = asDoctor({
      records: [
        mine('新しい', { versions: [version('新しい', 1, '【新しい】', { finalizedAt: '2026-12-12T02:30:00Z' })] }),
        finalizedRecord('同じ読み', { who: p1b, encounterId: 'e-2', requestId: '乙', versions: [version('同じ読み', 1, 'x', { finalizedAt: '2026-12-12T02:20:00Z' }), version('同じ読み', 2, 'y', { finalizedAt: '2026-12-12T02:25:00Z' })], readVersionIds: ['同じ読み-v1'] }),
        mine('取消', { versions: [version('取消', 1, 'z', { finalizedAt: '2026-12-10T02:00:00Z' })], readVersionIds: ['取消-v1'], voiding: voidedNow() }),
      ],
    })
    serve(w)
    await openUnread()
    const rows = unreadRows().map((r) => squash(r.textContent))
    expect(rows).toHaveLength(3)
    expect(rows.map((r) => ['取消（未確かめ）', '訂正あり（未読）', '未読'].find((s) => r.includes(s)))).toEqual(['取消（未確かめ）', '未読', '訂正あり（未読）'])
    expect(rows.map((r) => [numberOf(p1), numberOf(p1b)].filter((n) => r.includes(n)))).toEqual([[numberOf(p1)], [numberOf(p1)], [numberOf(p1b)]])
    expect(rows.map((r) => ['1958/03/14', '1961/07/02'].filter((b) => r.includes(b)))).toEqual([['1958/03/14'], ['1958/03/14'], ['1961/07/02']])
    for (const r of rows) for (const t of ['同じ読みの患者あり', '個別', '30分', '架空栄子']) expect(r).toContain(t)
    // 中身（4欄）は一覧に出さない
    expect(text()).not.toContain('S欄')
    expect(readButton()).toBeNull()
    expect(squash(unreadItem().textContent)).toContain('3件')
    expect(writes(w)).toEqual([])
  })

  it('知らない状態は「不明な状態（値）」と出し、未読・読んだと読ませない。0件と、読めなかったときを分ける', async () => {
    const w: World = asDoctor({ records: [mine('甲1')] })
    w.on = (c) => {
      if (c.path !== '/api/nutrition-records/unread') return undefined
      const body = unreadJson(w) as { items: Record<string, unknown>[] }
      return json({ ...body, items: body.items.map((i) => ({ ...i, state: 'archived' })) })
    }
    serve(w)
    await openUnread()
    expect(squash(unreadRows()[0]!.textContent)).toContain('不明な状態（archived）')
    cleanup()
    serve(asDoctor())
    await openUnread()
    await seen('読んでいない栄養指導の記録はありません。')
    cleanup()
    const broken: World = asDoctor()
    broken.on = (c) => (c.path === '/api/nutrition-records/unread' ? json({ status: 500 }, 500) : undefined)
    serve(broken)
    await openUnread()
    await seen('読み込めませんでした')
    expect(page()).not.toContain('読んでいない栄養指導の記録はありません。')
  })

  it('左の列の件数は、件数だけの口から出す（件数のために、閲覧の記録が残る一覧の口を読まない）', async () => {
    const w = serve(asDoctor({ records: [mine('甲1'), mine('甲2')] }))
    show(physician)
    await waitFor(() => expect(squash(unreadItem().textContent)).toContain('2件'))
    expect(readsOf(w, '/api/nutrition-records/unread/count').length).toBeGreaterThan(0)
    expect(readsOf(w, '/api/nutrition-records/unread')).toEqual([])
  })
})

describe('患者・記録の識別：NV（15.9・15.12）', () => {
  it('NG-U1（版の読み）行を続けて2つ開いたとき、前の患者の記録の応答が遅れて届いても、出さず、［読んだ］もそれに付かない', async () => {
    const slow = deferred()
    const w: World = asDoctor({ records: [mine('前', { versions: [version('前', 1, '【前】', { finalizedAt: '2026-12-12T02:30:00Z' })] }), finalizedRecord('今', { who: p1b, encounterId: 'e-2', requestId: '乙' })] })
    const [before, now] = w.records as [Rec, Rec]
    w.on = (c) => (c.path === '/api/records/前/versions/前-v1' ? slow.promise : undefined)
    serve(w)
    await openUnread()
    await openRow(0)
    await nvHeading(p1)
    await press('未読の一覧に戻る')
    await openRow(1)
    await nvHeading(p1b)
    await seen('S欄【今】')
    await slow.resolve(json(versionJson(w, before, latest(before)!)))
    expect(page()).not.toContain('【前】')
    await press('読んだ')
    expect(writes(w, '/reads').map((c) => [c.path, c.body.patientId, c.body.versionId])).toEqual([['/api/nutrition-records/今/reads', 'p-2', '今-v1']])
    expect([before.readVersionIds, now.readVersionIds]).toEqual([[], ['今-v1']])
  })

  it('NG-U1（［読んだ］）応答を待つ間に別の患者を開いたら、後から届いても画面を変えない', async () => {
    const slow = deferred()
    const w: World = asDoctor({ records: [mine('甲1')] })
    w.on = (c) => (c.path.endsWith('/reads') ? slow.promise : undefined)
    await openReading(w)
    await press('読んだ')
    await openPatient(p3)
    await settle(100)
    const html = main().innerHTML
    await slow.resolve(json({ recordId: '甲1', versionId: '甲1-v1', readAt: w.now, state: 'read' }))
    expect(main().innerHTML).toBe(html)
    expect(page()).not.toContain('読んだと記録しました')
  })

  it.each([
    ['patientId', { patientId: 'p-2' }],
    ['recordId', { recordId: '別の記録' }],
    ['versionId', { versionId: '別の版' }],
  ])('HZ-007 版の中身の %s が、開いた患者・記録・版と違えば、中身も［読んだ］も出さない', async (_name, over) => {
    const w: World = asDoctor({ records: [mine('甲1')] })
    w.on = (c) => (c.path === '/api/records/甲1/versions/甲1-v1' ? json({ ...versionJson(w, w.records[0]!, latest(w.records[0]!)!), ...over }) : undefined)
    await openReading(w)
    await settle(100)
    expect(page()).not.toContain('S欄【甲1】')
    expect(readButton()).toBeNull()
  })
})

describe('状態の移り変わり：読んだ・取消を確かめた（15.9）', () => {
  it('NG-U9（NV の未読）開いただけでは既読にしない。［読んだ］は、表示した版と開いている患者を送り、読んだと出し、フォーカスを知らせに置き、画面を移らない', async () => {
    const w = asDoctor({ records: [mine('甲1')] })
    await openReading(w)
    await seen('未読', 'S欄【甲1】', '目的甲', '架空 栄子', '30分', '個別', '［読んだ］は、いま表示している第1版に付きます。')
    expect(writes(w)).toEqual([])
    w.now = '2026-12-12T02:32:00Z'
    await press('読んだ')
    expect(writes(w).map((c) => [c.path, c.body.patientId, c.body.versionId])).toEqual([['/api/nutrition-records/甲1/reads', 'p-1', '甲1-v1']])
    await seen('読んだと記録しました（11:32）。')
    expect(squash(document.activeElement?.textContent ?? '')).toContain('読んだと記録しました')
    await nvHeading(p1)
    expect(readButton()).toBeNull()
    expect(squash(card('S欄【甲1】').textContent)).not.toContain('未読')
  })

  it('NG-U9・NG-U2（NV の訂正あり）前の版を表示している間は［読んだ］を出さず、今の版に戻って押すと、今の版を送る', async () => {
    const w = asDoctor({ records: [corrected('直', ['直-v1'])] })
    await openReading(w)
    await seen('訂正あり（未読）', 'S欄【直の2】', '第2版の理由')
    await press('第1版を見る')
    await seen('S欄【直の1】')
    expect(readButton()).toBeNull()
    await press('今の版に戻る')
    await seen('S欄【直の2】')
    await press('読んだ')
    expect(writes(w, '/reads').map((c) => c.body.versionId)).toEqual(['直-v2'])
  })

  it('NG-U9・HZ-517（409 version-not-latest）読む間に訂正されたら、自動で送り直さず、今の版を出して、読んでからもう一度押させる', async () => {
    const w = asDoctor({ records: [mine('甲1')] })
    await openReading(w)
    w.records[0]!.versions.push(version('甲1', 2, '【直した後】'))
    await press('読んだ')
    await seen('この記録は、読んでいる間に訂正されました。第2版を読み込みました。読んでから、もう一度［読んだ］を押してください。', 'S欄【直した後】')
    expect(writes(w, '/reads')).toHaveLength(1)
    expect(w.records[0]!.readVersionIds).toEqual([])
    await press('読んだ')
    expect(writes(w, '/reads').map((c) => c.body.versionId)).toEqual(['甲1-v1', '甲1-v2'])
  })

  it('［読んだ］を押す間に取消されたら、取消と出し、読んだと出さない', async () => {
    const w = asDoctor({ records: [mine('甲1')] })
    await openReading(w)
    w.records[0]!.voiding = voidedNow()
    await press('読んだ')
    await seen('この記録は取消されました。')
    expect(page()).not.toContain('読んだと記録しました')
    expect(readButton()).toBeNull()
    expect(document.body.innerHTML).not.toContain('S欄【甲1】')
  })

  it('NG-U9・NG-U10・HZ-517（NV の取消（未確かめ））中身は開くまで画面にもなく、取消した人・日時・理由が出て、確かめると、もう確かめを求めない', async () => {
    const w = asDoctor({ records: [mine('消', { readVersionIds: ['消-v1'], voiding: voidedNow() })] })
    await openReading(w)
    await seen('取消（未確かめ）', '前に読んだ記録が取消されました。前に読んだ内容で判断していないか確かめてください。', '架空の取消の理由', '架空 栄子', '11:30')
    expect(readButton()).toBeNull()
    expect(document.body.innerHTML).not.toContain('【消】')
    await press('取消した内容を見る')
    await seen('S欄【消】')
    await press('取消を確かめたと記録する')
    expect(writes(w).map((c) => [c.path, c.body.patientId])).toEqual([['/api/nutrition-records/消/void-acknowledgements', 'p-1']])
    await waitFor(() => expect(ackButton()).toBeNull())
    expect(document.activeElement).not.toBe(document.body)
    expect(text()).not.toContain('取消（未確かめ）')
  })

  it.each([
    ['応答がない', () => lost()],
    ['500', () => json({ status: 500 }, 500)],
    ['符号のない 400', () => json({ status: 400 }, 400)],
  ] as [string, () => Response][])('NG-U12（［読んだ］・取消の確かめ。%s）記録できたか分からないと出し、同じ要求の ID で送り直す', async (_name, fail) => {
    for (const [records, press1, end] of [
      [[mine('甲1')], '読んだ', '/reads'],
      [[mine('消', { readVersionIds: ['消-v1'], voiding: voidedNow() })], '取消を確かめたと記録する', '/void-acknowledgements'],
    ] as [Rec[], string, string][]) {
      const w: World = asDoctor({ records })
      w.on = (c) => (c.path.endsWith(end) && c.nth === 1 ? fail() : undefined)
      await openReading(w)
      await press(press1)
      await seen('記録できたか確かめられませんでした')
      expect(page()).not.toContain('記録していません')
      expect(page()).not.toContain('読んだと記録しました')
      await press(press1)
      const sent = writes(w, end)
      expect(sent).toHaveLength(2)
      expect(sent[1]!.body).toEqual(sent[0]!.body)
      cleanup()
    }
  })

  it('二重に送った：［読んだ］の2度押しで、送るのは1回だけ', async () => {
    const slow = deferred()
    const w: World = asDoctor({ records: [mine('甲1')] })
    w.on = (c) => (c.path.endsWith('/reads') ? slow.promise : undefined)
    await openReading(w)
    const b = readButton()!
    fireEvent.click(b)
    fireEvent.click(b)
    await settle()
    expect(writes(w, '/reads')).toHaveLength(1)
    await slow.resolve(json({ recordId: '甲1', versionId: '甲1-v1', readAt: w.now, state: 'read' }))
  })

  it('権限がない：依頼した医師でない医師には［読んだ］を出さず、だれが付けられるかを出す。403 が返っても、読んだと出さない', async () => {
    serve(asDoctor({ me: doctor2, records: [mine('甲1')] }))
    await openFromHistory('S欄【甲1】', physician2)
    await seen('［読んだ］は、依頼した医師（架空 一郎）だけが付けられます。', 'S欄【甲1】')
    expect(readButton()).toBeNull()
    cleanup()
    const w: World = asDoctor({ records: [mine('甲1')] })
    w.on = (c) => (c.path.endsWith('/reads') ? problem(403, 'not-requesting-physician') : undefined)
    await openReading(w)
    await press('読んだ')
    expect(page()).not.toContain('読んだと記録しました')
  })

  it('NG-U9（知らない状態）版の一覧の状態が知らない値なら「不明な状態（値）」と出し、［読んだ］も取消の確かめも出さない', async () => {
    const w: World = asDoctor({ records: [mine('甲1')] })
    w.on = (c) => {
      const m = /^\/api\/records\/甲1\/versions(\/甲1-v1)?$/.exec(c.path)
      if (m === null) return undefined
      const r = w.records[0]!
      const v = latest(r)!
      return json(m[1] === undefined ? { ...versionJson(w, r, v), voiding: null, addenda: [], versions: [versionJson(w, r, v)], readStateForViewer: 'archived' } : { ...versionJson(w, r, v), readStateForViewer: 'archived' })
    }
    await openReading(w)
    await seen('不明な状態（archived）')
    expect([readButton(), ackButton()]).toEqual([null, null])
  })
})

describe('過去の記録 H（15.10）', () => {
  const soap = {
    patientId: 'p-1', recordId: 's-1', versionId: 's-1-v1', versionNumber: 1, encounterId: 'e-1', recordType: 'physician_soap', profession: 'physician', status: 'finalized', author: doctor,
    clinicalAt: '2026-12-12T01:30:00Z', finalizedAt: '2026-12-12T01:30:00Z', finalizedBy: doctor, subjective: '医師の訴えの文', objective: '', assessment: '', plan: '',
  }
  const requestRow = {
    patientId: 'p-1', nutritionRequestId: '甲', versionId: 'v-甲', versionNumber: 1, encounterId: 'e-1', recordType: 'nutrition-request', profession: 'physician', status: 'finalized', author: doctor,
    serviceDate: '2026-12-12', acceptedAt: '2026-12-12T01:21:00Z', department: { id: 'dep-1', code: '01', name: '内科' },
    clinicalAt: '2026-12-12T01:21:00Z', finalizedAt: '2026-12-12T01:21:00Z', finalizedBy: doctor, orderedOn: '2026-12-12', purpose: '依頼の行の目的', requestedGuidance: '', cautions: '', cancellation: null,
  }

  it.each([
    ['医師', physician, doctor],
    ['看護師', nurse, { staffId: 'n-1', displayName: '架空 美咲' }],
    ['管理栄養士', dietitian, me],
  ] as [string, Session, typeof me][])('NG-U14・NG-U7（H。%s）栄養指導の記録・医師の記録・依頼が混ざっていても、全部の行が出る。「依頼なし」が文字で出る。知らない種類の行があっても、全体を止めない', async (_name, session, staff) => {
    const w: World = world({ me: staff, requests: [req('甲', p1)], records: [mine('ある'), finalizedRecord('なし')], historyRecords: [soap], historyItems: [requestRow] })
    serve(w)
    show(session)
    await settle()
    await openPatient(p1)
    await openHistory()
    await seen('医師の訴えの文', '依頼の行の目的')
    const linked = squash(historyItem('S欄【ある】').textContent)
    for (const t of ['栄養指導の記録', '架空栄子', '30分', '個別', '依頼：架空一郎', 'P欄【ある】']) expect(linked).toContain(t)
    expect(squash(historyItem('S欄【なし】').textContent)).toContain('依頼なし')
    cleanup()
    w.historyRecords = [soap, { ...historyRow(w, w.records[0]!, false), recordId: 'z', recordType: 'future_type', subjective: '知らない種類の文' }]
    show(session)
    await settle()
    await openPatient(p1)
    await openHistory()
    await seen('医師の訴えの文', 'S欄【ある】', 'S欄【なし】')
    // 見せていない行があることを黙らない
    expect(text()).toMatch(/出せない記録が1件/)
  })

  it('NG-U9（H の未読・訂正あり）依頼した医師にだけ状態が出て、［開いて読む］で進む。H では［読んだ］を押せない', async () => {
    const records = () => [mine('未'), corrected('直', ['直-v1'])]
    serve(asDoctor({ records: records() }))
    show(physician)
    await settle()
    await openPatient(p1)
    await openHistory()
    expect(squash(historyItem('S欄【未】').textContent)).toContain('未読')
    expect(squash(historyItem('S欄【直の2】').textContent)).toContain('訂正あり（未読）')
    expect(readButton()).toBeNull()
    fireEvent.click(within(historyItem('S欄【未】')).getByRole('button', { name: '開いて読む' }))
    await nvHeading(p1)
    await seen('S欄【未】')
    cleanup()
    // 看護師には、だれの未読かを出さない
    serve(world({ me: { staffId: 'n-1', displayName: '架空 美咲' }, requests: [req('甲', p1)], records: records() }))
    show(nurse)
    await settle()
    await openPatient(p1)
    await openHistory()
    expect(squash(historyItem('S欄【未】').textContent)).not.toContain('未読')
  })

  it('NG-U10・HZ-516（H）取消した記録は既定で出ない。「取消を表示」にしても、中身は開くまで画面にない', async () => {
    serve(asDoctor({ records: [mine('消', { readVersionIds: ['消-v1'], voiding: voidedNow() }), mine('生')] }))
    show(physician)
    await settle()
    await openPatient(p1)
    await openHistory()
    expect(document.body.innerHTML).not.toContain('【消】')
    fireEvent.click(within(main()).getByRole('checkbox', { name: /取消/ }))
    for (const name of ['絞り込む', '表示する']) if (button(name) !== null) await press(name)
    await seen('取消（未確かめ）')
    expect(document.body.innerHTML).not.toContain('S欄【消】')
  })
})

describe('権限と入口（前書きの8）', () => {
  it('NG-U11 栄養指導を書く入口は管理栄養士だけ、未読の一覧は医師だけ。管理栄養士に医師の記録を書く入口がなく、医師・看護師・事務に書き始める入口がない', async () => {
    const entries = async (session: Session) => {
      serve(world({ requests: [req('甲', p1)], records: [mine('甲1')] }))
      show(session)
      await settle()
      await openPatient(p1)
      const names = within(nav()).getAllByRole('button').map((b) => squash(b.textContent))
      cleanup()
      return names
    }
    const of = { dietitian: await entries(dietitian), physician: await entries(physician), nurse: await entries(nurse), clerk: await entries(clerk) }
    expect(Object.entries(of).filter(([, names]) => names.includes('栄養指導')).map(([k]) => k)).toEqual(['dietitian'])
    expect(Object.entries(of).filter(([, names]) => names.some((n) => n.startsWith('栄養指導の記録・未読'))).map(([k]) => k)).toEqual(['physician'])
    expect(of.dietitian.filter((n) => /^(診察|予診|会計連携)$/.test(n))).toEqual([])
  })

  it('NG-U11（NV の中）医師の画面に、栄養指導の記録を書く・訂正する・取消す・破棄するボタンがない', async () => {
    await openReading(asDoctor({ records: [mine('甲1')] }))
    await seen('S欄【甲1】')
    expect(within(main()).queryAllByRole('button', { name: /訂正する|取消にする|破棄|書き始める|記録を書く|下書き/ })).toEqual([])
    expect(within(main()).queryAllByRole('textbox')).toEqual([])
  })

  it('NG-U11（N の中）管理栄養士の下書きの画面に、医師の SOAP の確定・処方・指示の入口がない', async () => {
    serve(world({ requests: [req('甲', p1)], records: [draftRecord('下', { requestId: '甲' })] }))
    await openByNav(p1)
    await seen('下書き')
    expect(within(main()).queryAllByRole('button', { name: /診察|処方|検査の指示|記録を確定/ })).toEqual([])
    expect(cannotPress(screen.getByRole('button', { name: '内容を確かめて確定する' }))).toBe(false)
  })
})
