// #1126（リスクA）の受入テスト：診察画面 X の依頼の札と、X.参照「栄養指導」のタブ（docs/specs/nutrition-records.md 15.10〜15.12・15.14）、記録を読む画面と参照のタブの「開く理由」、受付の取消が止まったときの文（15.11）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者だけを使う。推測した画面の部品は testkit.test.tsx の G1〜G5 と、次の2つ：
// G6 X.参照の面は region「参照」、タブの名前は「栄養指導」か「栄養指導（未読 N）」で始まる。開いていない記録の行は［開く］を持つ。
// G7 札は、依頼の目的の文字を含む、指示の面の中の一番小さい囲み（［記録を読む］は札の中）。
// 本物の API の応答での確かめは、web/e2e/nutrition-records.e2e.ts（NG-U15）で行う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { encounterDetail, encounterRow, guideRead, haruko } from '../nextVisit/testkit'
import { Workspace } from '../shell/Workspace'
import {
  colleague, deferred, doctor, doctor2, draftRecord, e1, enc, finalizedRecord, historyJson, json, latest, lost, main, me, nav, nurse, olderReq, openPatient, p1, p1b, p3, page, physician, physician2, plusMinutes, problem, readsOf, req,
  seen, serve, settle, squash, startNow, summaryJson, today, version, versionJson, voidedNow, world, writes, type Call, type Json, type Rec, type Req, type World,
} from './testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 40000 })
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

// ---------- 診察画面の読みの偽の応答 ----------

const requestRow = (w: World, r: Req): Json => ({
  nutritionRequestId: r.id, versionId: `v-${r.id}`, versionNumber: 1, requestedBy: r.requestedBy, finalizedAt: r.finalizedAt, purpose: r.purpose, requestedGuidance: r.requestedGuidance, cautions: r.cautions,
  acceptance: r.acceptance, authoredByMe: r.requestedBy.staffId === w.me.staffId, records: summaryJson(w, r.id, true),
  ...(r.cancellation === null ? {} : { ...r.cancellation, reason: '架空の理由' }),
})
/** 医師の依頼の一覧（7.5）。前の受付の依頼は、取消しておらず、確定した記録がないものだけが earlierOpen に出る。 */
const requestsJson = (w: World, encounterId: string, patientId: string): Json => {
  const own = w.requests.filter((r) => r.encounterId === encounterId)
  const earlier = w.requests.filter((r) => r.encounterId !== encounterId && r.who.patientId === patientId && r.cancellation === null && (summaryJson(w, r.id, true).finalized as unknown[]).length === 0)
  return {
    encounterId, patientId, serverNow: w.now, finalized: own.filter((r) => r.cancellation === null).map((r) => requestRow(w, r)), cancelled: own.filter((r) => r.cancellation !== null).map((r) => requestRow(w, r)),
    myDrafts: [], otherDrafts: [], earlierOpen: earlier.map((r) => ({ ...requestRow(w, r), encounterId: r.encounterId, serviceDate: r.serviceDate })), earlierOpenTruncated: false,
  }
}
/** 診察画面が読む口を、偽のサーバーに足す。extra が先に答える。SOAP の自分の下書きが1件ある。 */
function serveExam(w: World, extra: (c: Call) => Response | Promise<Response> | undefined = () => undefined): World {
  w.on = (c) => {
    const early = extra(c)
    if (early !== undefined) return early
    if (c.path === '/api/encounters' && c.method === 'GET')
      return json({ serviceDate: today, serverNow: w.now, items: w.encounters.map((e) => encounterRow(e.encounterId, e.who as typeof haruko, { acceptedAt: e.acceptedAt })) })
    if (c.path === '/api/lab-sets') return json({ sets: [] })
    if (c.path === '/api/order-masters/lab-tests') return json({ items: [] })
    const m = /^\/api\/encounters\/([^/]+)(?:\/(records|prescriptions|lab-orders|next-visit-guide|nutrition-requests))?$/.exec(c.path)
    const e = w.encounters.find((x) => x.encounterId === m?.[1])
    if (m === null || e === undefined || c.method !== 'GET') return undefined
    const own = { encounterId: e.encounterId, patientId: e.who.patientId }
    switch (m[2]) {
      case undefined:
        return json(encounterDetail(e.encounterId, e.who as typeof haruko))
      case 'records':
        return json({
          ...own, finalizedVersions: [], otherDrafts: [],
          myDrafts: [{ recordId: `soap-${e.encounterId}`, versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: e.acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: e.acceptedAt, subjective: '医師の書きかけの訴え', objective: '', assessment: '', plan: '' }],
        })
      case 'prescriptions':
        return json({ ...own, finalized: [], myDrafts: [], otherDrafts: [] })
      case 'lab-orders':
        return json({ ...own, finalized: [], cancelled: [], myDrafts: [], otherDrafts: [], due: [] })
      case 'next-visit-guide':
        return json(guideRead(e.encounterId))
      default:
        return json(requestsJson(w, e.encounterId, e.who.patientId))
    }
  }
  return serve(w)
}

// ---------- 場面と画面の部品 ----------

const mine = (id: string, over: Partial<Rec> = {}) => finalizedRecord(id, { requestId: '甲', ...over })
/** 確定の日時（と指導の日時）を、11:01 から minutes 分ずらした記録。 */
const at = (id: string, minutes: number, over: Partial<Rec> = {}) => {
  const time = plusMinutes('2026-12-12T02:01:00Z', minutes)
  return mine(id, { versions: [version(id, 1, `【${id}】`, { finalizedAt: time, clinicalAt: time })], ...over })
}
const corrected = (id: string, over: Partial<Rec> = {}) => mine(id, { versions: [version(id, 1, `【${id}の1】`), version(id, 2, `【${id}の2】`)], readVersionIds: [`${id}-v1`], ...over })
const voidedAfterRead = (id: string, over: Partial<Rec> = {}) => mine(id, { readVersionIds: [`${id}-v1`], voiding: voidedNow(), ...over })
const exam = (over: Partial<World> = {}) => world({ me: doctor, requests: [req('甲', p1)], ...over })

const orders = () => screen.getByRole('region', { name: '今回の指示' })
const cards = () => within(orders()).getByRole('tabpanel')
/** 札（G7）。 */
const cardOf = (purpose: string) => {
  let el: HTMLElement = within(cards()).getByText(new RegExp(purpose))
  while (el.parentElement !== null && el.parentElement !== cards() && !/article|section|li/i.test(el.tagName)) el = el.parentElement
  return el
}
const reference = () => screen.getByRole('region', { name: '参照' })
const guidanceTab = () => within(reference()).getByRole('tab', { name: /^栄養指導/ })
const panel = () => within(reference()).getByRole('tabpanel')
const panelText = () => squash(panel().textContent)
const readIn = () => within(reference()).queryByRole('button', { name: '読んだ' })
const ackIn = () => within(reference()).queryByRole('button', { name: '取消を確かめたと記録する' })
const pressIn = async (scope: HTMLElement, name: string | RegExp) => {
  fireEvent.click(within(scope).getByRole('button', { name }))
  await settle()
}
const historyReads = (w: World) => w.calls.filter((c) => c.path === '/api/record-history/p-1' && c.query.get('recordType') === 'nutrition_guidance' && c.query.get('includeVoided') === 'true')
const soapField = () => within(main()).getByRole<HTMLTextAreaElement>('textbox', { name: /^S/ })
const statuses = ['栄養指導の記録あり（未読）', '訂正あり（未読）', '取消（未確かめ）']
const statusesIn = (s: string | null) => statuses.filter((x) => squash(s).includes(x))

function showExam(session: Session) {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}
async function openExam(session: Session = physician, name = /架空 春子/) {
  showExam(session)
  await openRowOfList(name)
}
async function openRowOfList(name: RegExp) {
  fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  await screen.findByRole('region', { name: '今回の指示' })
  await settle()
}
async function openCards() {
  fireEvent.click(await within(orders()).findByRole('tab', { name: /^依頼（/ }))
  await settle()
}
async function openTab() {
  fireEvent.click(guidanceTab())
  await settle()
}

describe('診察画面の依頼の札（15.10）', () => {
  it.each([
    ['未読', [mine('甲1')], null, ['栄養指導の記録あり（未読）'], '記録あり（1件）'],
    ['訂正あり', [corrected('甲1')], null, ['訂正あり（未読）'], '記録あり（1件）'],
    ['読んだ', [mine('甲1', { readVersionIds: ['甲1-v1'] })], null, [], '記録あり（1件）'],
    ['読んだ後に取消', [voidedAfterRead('甲1')], null, ['取消（未確かめ）'], '引き受け済み（記録なし）'],
    ['読む前に取消', [mine('甲1', { voiding: voidedNow() })], null, [], '引き受け済み（記録なし）'],
    ['取消を確かめた', [voidedAfterRead('甲1', { acked: true })], null, [], '引き受け済み（記録なし）'],
    ['読んだ後に取消され、依頼も取消した', [voidedAfterRead('甲1')], { cancelledAt: '2026-12-12T02:40:00Z', cancelledBy: doctor, cause: 'mixup' }, ['取消（未確かめ）'], '取消'],
    ['読んだ後に取消され、ほかに未読の記録がある', [voidedAfterRead('甲1'), mine('甲2')], null, ['栄養指導の記録あり（未読）', '取消（未確かめ）'], '記録あり（1件）'],
  ] as [string, Rec[], Req['cancellation'], string[], string][])('NG-U9・HZ-517（X の札。%s）決めた文字の状態だけが出て、今の状態の文も残る', async (_name, records, cancellation, expected, rest) => {
    serveExam(exam({ requests: [req('甲', p1, { cancellation })], records }))
    await openExam()
    await openCards()
    const text = squash(cards().textContent)
    expect(statusesIn(text)).toEqual(expected)
    expect(text).toContain(squash(rest))
  })

  it('NG-U9（依頼した医師でない医師の札）同僚の医師の依頼の記録は、未読・取消（未確かめ）と出さない', async () => {
    serveExam(exam({ me: doctor2, records: [mine('甲1'), voidedAfterRead('甲2')] }))
    await openExam(physician2)
    await openCards()
    expect(squash(cards().textContent)).toContain('記録あり（1件）')
    expect(statusesIn(cards().textContent)).toEqual([])
  })

  it('NG-U9（知らない状態）札の状態が知らない値なら、未読・読んだと読ませず「不明な状態（値）」と出す', async () => {
    const w = exam({ records: [mine('甲1')] })
    serveExam(w, (c) => {
      if (c.path !== '/api/encounters/e-1/nutrition-requests') return undefined
      const body = requestsJson(w, 'e-1', 'p-1') as { finalized: { records: { finalized: Json[] } }[] }
      body.finalized[0]!.records.finalized[0]!.readStateForViewer = 'archived'
      return json(body)
    })
    await openExam()
    await openCards()
    expect(squash(cards().textContent)).toContain('不明な状態（archived）')
    expect(statusesIn(cards().textContent)).toEqual([])
  })

  it('NG-U2・HZ-532（依頼が2件・記録が2件）札の［記録を読む］は、画面を移らずに、その札の記録を参照のタブで開く。SOAP の書きかけが残り、開いただけでは既読にしない', async () => {
    const w = exam({ requests: [req('甲', p1), req('乙', p1, { finalizedAt: '2026-12-12T01:25:00Z' })], records: [at('甲1', 0), at('乙1', 9, { requestId: '乙' })] })
    serveExam(w)
    await openExam()
    fireEvent.change(soapField(), { target: { value: '書き足した訴え' } })
    await openCards()
    await pressIn(cardOf('目的甲'), /^記録を読む/)
    await seen('S欄【甲1】')
    expect(page()).not.toContain('S欄【乙1】')
    expect(guidanceTab().getAttribute('aria-selected')).toBe('true')
    expect(soapField().value).toBe('書き足した訴え')
    expect(writes(w)).toEqual([])
  })

  it('15.10（1つの依頼に記録が2件）確定の日時と書いた人を付けて1件ずつ並べ、選んだ記録を開く', async () => {
    const w = exam({ records: [at('甲1', 0), at('甲2', 9, { author: colleague })] })
    serveExam(w)
    await openExam()
    await openCards()
    const names = within(cards()).getAllByRole('button', { name: /記録を読む/ }).map((b) => squash(b.getAttribute('aria-label') ?? b.textContent))
    expect(names).toHaveLength(2)
    const text = squash(cards().textContent)
    for (const t of ['11:01', '11:10', '架空栄子', '架空菜々']) expect(text + names.join('')).toContain(t)
    // どちらのボタンも、開くのは別の記録
    const opened: string[] = []
    for (const i of [0, 1]) {
      fireEvent.click(within(cards()).getAllByRole('button', { name: /記録を読む/ })[i]!)
      await waitFor(() => expect(panelText()).toMatch(/S欄【甲[12]】/))
      await settle()
      opened.push(/S欄【(甲[12])】/.exec(panelText())![1]!)
    }
    expect(opened.sort()).toEqual(['甲1', '甲2'])
  })

  it.each([
    ['確定した記録', () => [mine('甲1')], '架空栄子'],
    ['別の管理栄養士の書きかけだけ', () => [draftRecord('下', { requestId: '甲', author: colleague })], '架空菜々'],
  ] as [string, () => Rec[], string][])('NG-U6・HZ-516（札。%s）取消のボタンを出さず、正しい指導なら残すことと、書いた管理栄養士の名前・頼むことを出す。書きかけの中身・ID は出さない', async (_name, records, author) => {
    serveExam(exam({ records: records() }))
    await openExam()
    await openCards()
    await seen('栄養指導の記録があるため、取消できません。指導が正しく行われているなら、依頼は取消さずに残してください。', `書いた管理栄養士（${author}）に直接伝えて、書きかけの破棄か、記録の取消をしてもらってください。その後で取消できます。`)
    expect(within(cards()).queryByRole('button', { name: '取消にする' })).toBeNull()
    expect(document.body.innerHTML).not.toContain('S欄【下】')
  })

  it('NG-U6・HZ-516（409 nutrition-request-has-records）札を開いた後に書き始められていたら、同じ文に応答の書き手の名前を入れて出し、取消したと出さない', async () => {
    serveExam(exam(), (c) => (c.path === '/api/nutrition-requests/甲/cancel' ? problem(409, 'nutrition-request-has-records', { recordCount: 1, records: [{ author: colleague, state: 'draft' }] }) : undefined))
    await openExam()
    await openCards()
    await pressIn(cards(), '取消にする')
    const dialog = await screen.findByRole('dialog', { name: '栄養指導の依頼を取消にする' })
    fireEvent.click(within(dialog).getByRole('radio', { name: /その他/ }))
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '架空の理由' } })
    await pressIn(dialog, '取消にする')
    await seen('栄養指導の記録があるため、取消できません。', '指導が正しく行われているなら、依頼は取消さずに残してください。', '書いた管理栄養士（架空 菜々）に直接伝えて')
    expect(page()).not.toMatch(/取消しました|取消にしました/)
  })
})

describe('参照の面の「栄養指導」のタブ（15.10）', () => {
  it('NG-U9（タブの名前・組・並び）未読と取消（未確かめ）だけを数え、「本日」と「前回から」に分けて新しい順に並べ、依頼か「依頼なし」が出る（NG-U7 の参照のタブの分）', async () => {
    const old = (id: string, day: string, over: Partial<Rec>) => mine(id, { encounterId: `e-${id}`, versions: [version(id, 1, `【${id}】`, { clinicalAt: `${day}T02:00:00Z`, finalizedAt: `${day}T03:00:00Z` })], ...over })
    const w = exam({
      records: [at('本日未読', 0), at('本日既読', 5, { readVersionIds: ['本日既読-v1'] }), old('前の取消', '2026-12-01', { readVersionIds: ['前の取消-v1'], voiding: voidedNow() }), old('なし', '2026-11-20', { requestId: null })],
      encounters: [e1(), enc('e-前の取消', p1, { serviceDate: '2026-12-01', acceptedAt: '2026-12-01T01:00:00Z' }), enc('e-なし', p1, { serviceDate: '2026-11-20', acceptedAt: '2026-11-20T01:00:00Z' })],
    })
    // 受付一覧には本日の受付だけを出す
    serveExam(w, (c) => (c.path === '/api/encounters' && c.method === 'GET' ? json({ serviceDate: today, serverNow: w.now, items: [encounterRow('e-1', haruko)] }) : undefined))
    await openExam()
    await openTab()
    await waitFor(() => expect(squash(guidanceTab().textContent)).toBe('栄養指導（未読2）'))
    const text = panelText()
    expect(text.indexOf('本日')).toBeGreaterThanOrEqual(0)
    expect(text.indexOf('前回から')).toBeGreaterThan(text.indexOf('本日'))
    expect(text).toContain('取消（未確かめ）')
    fireEvent.click(within(panel()).getAllByRole('button', { name: /^開く/ }).at(-1)!)
    await seen('S欄【なし】')
    expect(panelText()).toContain('依頼なし')
    expect(readIn()).toBeNull()
  })

  it('未読も取消（未確かめ）もなければ、タブの名前に件数を付けない', async () => {
    serveExam(exam({ records: [mine('甲1', { readVersionIds: ['甲1-v1'] }), mine('甲2', { voiding: voidedNow() })] }))
    await openExam()
    await openTab()
    await seen('S欄【甲1】')
    expect(squash(guidanceTab().textContent)).toBe('栄養指導')
  })

  it.each([
    ['取消（未確かめ）が先', [at('新しい未読', 20), at('消した', 0, { readVersionIds: ['消した-v1'], voiding: voidedNow() })], '取消した内容を見る', '消した'],
    ['未読のうち最も新しいもの', [at('既読', 30, { readVersionIds: ['既読-v1'] }), at('新しい未読', 20), at('古い未読', 0)], null, '新しい未読'],
    ['どれもなければ最も新しいもの', [at('古い既読', 0, { readVersionIds: ['古い既読-v1'] }), at('新しい既読', 20, { readVersionIds: ['新しい既読-v1'] })], null, '新しい既読'],
  ] as [string, Rec[], string | null, string][])('はじめに開く1件（%s）', async (_name, records, unfold, first) => {
    serveExam(exam({ records }))
    await openExam()
    await openTab()
    if (unfold !== null) await pressIn(panel(), unfold)
    await waitFor(() => expect(panelText()).toContain(`S欄【${first}】`))
    for (const r of records) if (r.recordId !== first) expect(panelText()).not.toContain(`S欄【${r.recordId}】`)
  })

  it('NG-U9・NG-U2（参照のタブの［読んだ］）表示した版と開いている患者を送り、札とタブの件数を両方読み直し、フォーカスが body に落ちない', async () => {
    const w = exam({ records: [corrected('甲1')] })
    serveExam(w)
    await openExam()
    await openCards()
    await openTab()
    await seen('S欄【甲1の2】')
    expect(statusesIn(cards().textContent)).toEqual(['訂正あり（未読）'])
    const before = [readsOf(w, '/api/encounters/e-1/nutrition-requests').length, historyReads(w).length]
    await pressIn(panel(), '読んだ')
    expect(writes(w).map((c) => [c.path, c.body.patientId, c.body.versionId])).toEqual([['/api/nutrition-records/甲1/reads', 'p-1', '甲1-v2']])
    await seen('読んだと記録しました')
    await waitFor(() => expect(statusesIn(cards().textContent)).toEqual([]))
    await waitFor(() => expect(squash(guidanceTab().textContent)).toBe('栄養指導'))
    expect(readsOf(w, '/api/encounters/e-1/nutrition-requests').length).toBeGreaterThan(before[0]!)
    expect(historyReads(w).length).toBeGreaterThan(before[1]!)
    expect(readIn()).toBeNull()
    expect(document.activeElement).not.toBe(document.body)
  })

  it('NG-U9・HZ-517（参照のタブの 409 version-not-latest）自動で送り直さず、今の版を出して、読んでからもう一度押させる', async () => {
    const w = exam({ records: [mine('甲1')] })
    serveExam(w)
    await openExam()
    await openTab()
    await seen('S欄【甲1】')
    w.records[0]!.versions.push(version('甲1', 2, '【直した後】'))
    await pressIn(panel(), '読んだ')
    await seen('この記録は、読んでいる間に訂正されました。第2版を読み込みました。読んでから、もう一度［読んだ］を押してください。', 'S欄【直した後】')
    expect(writes(w, '/reads')).toHaveLength(1)
    expect(w.records[0]!.readVersionIds).toEqual([])
    await pressIn(panel(), '読んだ')
    expect(writes(w, '/reads').map((c) => c.body.versionId)).toEqual(['甲1-v1', '甲1-v2'])
  })

  it('NG-U10・HZ-517（参照のタブの取消（未確かめ））中身は開くまで画面にもなく、確かめると、札とタブの件数から消える', async () => {
    const w = exam({ records: [voidedAfterRead('消')] })
    serveExam(w)
    await openExam()
    await openCards()
    await openTab()
    await seen('前に読んだ記録が取消されました。前に読んだ内容で判断していないか確かめてください。', '架空の取消の理由')
    expect(readIn()).toBeNull()
    expect(document.body.innerHTML).not.toContain('【消】')
    await pressIn(panel(), '取消を確かめたと記録する')
    expect(writes(w).map((c) => [c.path, c.body.patientId])).toEqual([['/api/nutrition-records/消/void-acknowledgements', 'p-1']])
    await waitFor(() => expect(ackIn()).toBeNull())
    await waitFor(() => expect(statusesIn(cards().textContent)).toEqual([]))
    await waitFor(() => expect(squash(guidanceTab().textContent)).toBe('栄養指導'))
  })

  it.each([
    ['応答がない', () => lost()],
    ['500', () => json({ status: 500 }, 500)],
    ['符号のない 400', () => json({ status: 400 }, 400)],
  ] as [string, () => Response][])('NG-U12（参照のタブの［読んだ］。%s）記録できたか分からないと出し、同じ要求の ID・同じ版で送り直す', async (_name, fail) => {
    const w = exam({ records: [mine('甲1')] })
    serveExam(w, (c) => (c.path.endsWith('/reads') && c.nth === 1 ? fail() : undefined))
    await openExam()
    await openTab()
    await seen('S欄【甲1】')
    await pressIn(panel(), '読んだ')
    await seen('記録できたか確かめられませんでした')
    expect(page()).not.toContain('読んだと記録しました')
    expect(page()).not.toContain('記録していません')
    await pressIn(panel(), '読んだ')
    const sent = writes(w, '/reads')
    expect(sent).toHaveLength(2)
    expect(sent[1]!.body).toEqual(sent[0]!.body)
  })

  // 看護師は診察画面を開く入口を持たない（受付一覧の［診察画面を開く］は医師だけ）ので、看護師の分は過去の記録（nutritionReading）で見る
  it('権限がない（依頼した医師でない医師）中身は読めるが、［読んだ］・取消の確かめを出さず、だれが付けられるかを出し、ほかの医師の未読を自分の未読として数えない', async () => {
    const w = exam({ me: doctor2, records: [mine('甲1'), voidedAfterRead('消')] })
    serveExam(w)
    await openExam(physician2)
    await openTab()
    await seen('S欄【甲1】', '［読んだ］は、依頼した医師（架空 一郎）だけが付けられます。')
    expect([readIn(), ackIn()]).toEqual([null, null])
    expect(squash(guidanceTab().textContent)).toBe('栄養指導')
    expect(statusesIn(panel().textContent)).toEqual([])
    expect(writes(w)).toEqual([])
  })

  it('NG-U11・前書きの8（参照のタブ）栄養指導を書く・訂正する・取消すボタンも、SOAP へ写す操作もない', async () => {
    serveExam(exam({ records: [mine('甲1')] }))
    await openExam()
    await openTab()
    await seen('S欄【甲1】')
    expect(within(panel()).queryAllByRole('button', { name: /訂正する|取消にする|破棄|書き始める|記録を書く|写す|引用|入れる/ })).toEqual([])
    expect(within(panel()).queryAllByRole('textbox')).toEqual([])
  })

  it('15.10（読む時点）札とタブに読んだ時刻が出て、時間がたっても自動では読み直さない（閲覧の記録が残る読みのため）。［読み直す］で読む', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(startNow) })
    const w = exam({ records: [mine('甲1', { readVersionIds: ['甲1-v1'] })] })
    serveExam(w)
    await openExam()
    await openCards()
    await openTab()
    await seen('S欄【甲1】')
    expect(panelText()).toContain('10:40時点')
    const count = () => [readsOf(w, '/api/encounters/e-1/nutrition-requests').length, historyReads(w).length]
    const before = count()
    w.records.push(at('あとから', -18))
    w.now = plusMinutes(startNow, 5)
    await act(() => vi.advanceTimersByTimeAsync(5 * 60_000))
    expect(count()).toEqual(before)
    await pressIn(panel(), '読み直す')
    await waitFor(() => expect(squash(guidanceTab().textContent)).toBe('栄養指導（未読1）'))
    expect(panelText()).toContain('10:45時点')
  })
})

describe('患者・記録の識別：参照のタブの遅れて届く応答（15.12 の1）', () => {
  it('NG-U1（同じ患者の別の記録）続けて2つ開いたとき、前の記録の応答が遅れて届いても出さず、［読んだ］は今開いている記録に付く', async () => {
    const slow = deferred()
    const w = exam({ records: [at('前', 20), at('今', 0)] })
    const [before, now] = w.records as [Rec, Rec]
    serveExam(w, (c) => (c.path === '/api/records/前/versions/前-v1' ? slow.promise : undefined))
    await openExam()
    await openTab() // 最も新しい未読の「前」を読みに行き、応答を待っている
    fireEvent.click(within(panel()).getAllByRole('button', { name: /^開く/ }).at(-1)!)
    await seen('S欄【今】')
    await slow.resolve(json(versionJson(w, before, latest(before)!)))
    expect(panelText()).not.toContain('【前】')
    expect(panelText()).toContain('S欄【今】')
    await pressIn(panel(), '読んだ')
    expect(writes(w, '/reads').map((c) => [c.path, c.body.patientId, c.body.versionId])).toEqual([['/api/nutrition-records/今/reads', 'p-1', '今-v1']])
    expect([before.readVersionIds, now.readVersionIds]).toEqual([[], ['今-v1']])
  })

  it('NG-U1・HZ-007・HZ-010（別の患者）同じ読みの別の患者の診察画面を開いた後に、前の患者の並びの応答が届いても、件数も中身も出さない', async () => {
    const slow = deferred()
    const w = exam({ encounters: [e1(), enc('e-2', p1b)], requests: [req('甲', p1), req('乙', p1b, { encounterId: 'e-2' })], records: [mine('前の人')] })
    serveExam(w, (c) => (c.path === '/api/record-history/p-1' ? slow.promise : undefined))
    await openExam(physician, /0000101/)
    fireEvent.click(guidanceTab())
    await settle()
    await openRowOfList(/0000102/)
    await openTab()
    const query = new URLSearchParams({ recordType: 'nutrition_guidance', includeVoided: 'true' })
    await slow.resolve(json(historyJson(w, p1, query)))
    expect(page()).not.toContain('前の人')
    expect(squash(guidanceTab().textContent)).toBe('栄養指導')
    expect(readIn()).toBeNull()
  })

  it('NG-U1（［読んだ］）応答を待つ間に別の患者を開いたら、後から届いても画面を変えない', async () => {
    const slow = deferred()
    const w = exam({ records: [mine('甲1')] })
    serveExam(w, (c) => (c.path.endsWith('/reads') ? slow.promise : undefined))
    await openExam()
    await openTab()
    await seen('S欄【甲1】')
    await pressIn(panel(), '読んだ')
    await openPatient(p3)
    await settle(100)
    const html = main().innerHTML
    await slow.resolve(json({ recordId: '甲1', versionId: '甲1-v1', readAt: w.now, state: 'read' }))
    expect(main().innerHTML).toBe(html)
    expect(page()).not.toContain('読んだと記録しました')
  })

  it.each([
    ['並びの patientId', (w: World) => (c: Call) => (c.path === '/api/record-history/p-1' ? json({ ...historyJson(w, p1, c.query), patientId: 'p-2' }) : undefined)],
    ['版の patientId', (w: World) => (c: Call) => (c.path === '/api/records/甲1/versions/甲1-v1' ? json({ ...versionJson(w, w.records[0]!, latest(w.records[0]!)!), patientId: 'p-2' }) : undefined)],
    ['版の recordId', (w: World) => (c: Call) => (c.path === '/api/records/甲1/versions/甲1-v1' ? json({ ...versionJson(w, w.records[0]!, latest(w.records[0]!)!), recordId: '別の記録' }) : undefined)],
  ] as [string, (w: World) => (c: Call) => Response | undefined][])('HZ-007 %s が、開いている患者・記録と違えば、中身も［読んだ］も出さない', async (_name, extra) => {
    const w = exam({ records: [mine('甲1')] })
    serveExam(w, extra(w))
    await openExam()
    await openTab()
    await settle(100)
    expect(page()).not.toContain('S欄【甲1】')
    expect(readIn()).toBeNull()
  })
})

describe('開く理由が要る設定（15.11 の access-reason-required。V-20）', () => {
  const answerReason = async () => {
    const ask = await screen.findByRole('dialog', { name: /開く理由/ })
    fireEvent.click(within(ask).getByRole('radio', { name: 'その他' }))
    fireEvent.click(within(ask).getByRole('button', { name: '開く' }))
    await settle()
  }
  /** この患者の情報を返す読み（患者そのものの、理由を聞く前の1回を除く）に、理由が付いているか。 */
  const expectReasons = (w: World, paths: RegExp[]) => {
    for (const p of paths) {
      const reads = w.calls.filter((c) => c.method === 'GET' && p.test(c.path))
      expect(reads.length, `${String(p)} を読んでいない`).toBeGreaterThan(0)
      expect(reads.map((c) => [c.path, c.query.get('accessReason')])).toEqual(reads.map((c) => [c.path, 'other']))
    }
  }

  it('NV：未読の一覧から開くと理由を1回だけ聞き、版の並び・版の中身・依頼のすべての読みに同じ理由を付ける', async () => {
    const w = serve(world({ me: doctor, requests: [req('甲', p1)], records: [corrected('甲1')], reasonRequired: true }))
    showExam(physician)
    await settle()
    fireEvent.click(within(nav()).getByRole('button', { name: /^栄養指導の記録・未読/ }))
    fireEvent.click(await screen.findByRole('row', { name: /0000101/ }))
    fireEvent.click(await screen.findByRole('button', { name: '患者を開いて記録を読む' }))
    await answerReason()
    await seen('S欄【甲1の2】', '目的甲')
    fireEvent.click(screen.getByRole('button', { name: '第1版を見る' }))
    await seen('S欄【甲1の1】')
    expect(screen.queryByRole('dialog')).toBeNull()
    expectReasons(w, [/^\/api\/records\/甲1\/versions$/, /^\/api\/records\/甲1\/versions\/甲1-v2$/, /^\/api\/records\/甲1\/versions\/甲1-v1$/, /^\/api\/nutrition-requests\/甲$/])
  })

  it('X.参照のタブ：患者を開くときに選んだ理由を、並びと版の読みのすべてに付け、聞き直さない', async () => {
    const w = exam({ records: [mine('甲1')], reasonRequired: true })
    serveExam(w)
    showExam(physician)
    fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
    fireEvent.click(await screen.findByRole('row', { name: /架空 春子/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
    await answerReason()
    await screen.findByRole('region', { name: '今回の指示' })
    await openTab()
    await seen('S欄【甲1】')
    expect(screen.queryByRole('dialog')).toBeNull()
    expectReasons(w, [/^\/api\/record-history\/p-1$/, /^\/api\/records\/甲1\/versions$/, /^\/api\/records\/甲1\/versions\/甲1-v1$/])
  })
})

describe('受付の取消が、残っている記録で止まったとき（15.11・A5。前書きの「画面の節で決めること」）', () => {
  const reception: Session = { ...nurse, userId: 'dev-clerk', displayName: '架空 花子', roles: ['clerk'], permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view'] }
  async function cancelWith(remainingRecordKinds: string[]): Promise<string> {
    const w = world()
    serveExam(w, (c) => {
      if (c.path === '/api/encounters' && c.method === 'GET') return json({ serviceDate: today, serverNow: w.now, items: [encounterRow('e-1', haruko, { status: 'accepted' })] })
      return c.method === 'POST' && c.path === '/api/encounters/e-1/cancel' ? problem(409, 'encounter-has-records', { remainingRecordKinds }) : undefined
    })
    showExam(reception)
    fireEvent.click(await screen.findByRole('row', { name: /架空 春子/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '受付を取り消す' }))
    const dialog = await screen.findByRole('dialog', { name: '受付を取り消す' })
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await seen('残っているため')
    return page()
  }
  const askDietitian = '栄養指導の記録は、書いた管理栄養士に頼んでください（確定した記録は取消、書きかけは破棄）。'

  it('栄養指導の記録と処方：残っている種類をすべて並べ、栄養指導の記録は書いた管理栄養士に、することと一緒に頼ませる', async () => {
    const text = await cancelWith(['nutrition_record', 'prescription'])
    expect(text).toContain(`この受付には、栄養指導の記録・処方が残っているため、取り消せません。${askDietitian}`)
  })

  it('栄養指導の記録だけ：医師に確かめさせる文を出さない（医事職員が医師に頼み、話が止まる）', async () => {
    const text = await cancelWith(['nutrition_record'])
    expect(text).toContain('この受付には、栄養指導の記録が残っているため、取り消せません。')
    expect(text).toContain(askDietitian)
    expect(text).not.toContain('診察した医師')
  })

  it('医師の記録だけ：栄養指導の記録があると出さず、診察した医師に確かめさせる', async () => {
    const text = await cancelWith(['clinical_record'])
    expect(text).toContain('診察した医師')
    expect(text).not.toContain('栄養指導の記録')
    expect(text).not.toContain('管理栄養士')
  })

  it('知らない種類：黙って落とさず「ほかの記録」と出し、符号をそのまま出さない', async () => {
    const text = await cancelWith(['future_kind', 'nutrition_record'])
    expect(text).toContain('ほかの記録')
    expect(text).toContain('栄養指導の記録')
    expect(text).not.toContain('future_kind')
  })
})

describe('前の受付で出した依頼（15.10・7.5 の「残る範囲」）', () => {
  it('HZ-517 前の受付の依頼の記録が、読んだ後に取消されると、本日の診察画面の札（ほかの受付の依頼の組）と参照のタブの両方に「取消（未確かめ）」が出る', async () => {
    const past = olderReq('先月', p1, { requestedBy: doctor })
    serveExam(exam({ requests: [past], records: [voidedAfterRead('甲1', { requestId: '先月', author: me })] }))
    await openExam()
    await openCards()
    await seen('目的先月')
    expect(statusesIn(cards().textContent)).toEqual(['取消（未確かめ）'])
    await openTab()
    await waitFor(() => expect(squash(guidanceTab().textContent)).toBe('栄養指導（未読1）'))
    expect(statusesIn(panel().textContent)).toEqual(['取消（未確かめ）'])
  })
})
