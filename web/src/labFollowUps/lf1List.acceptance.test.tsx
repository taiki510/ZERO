// #950（検査結果への対応の画面：患者を開かずに気づく LF1 一覧・知らせ・件数・取消の知らせの確かめ。リスクA）の受入テスト（画面）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者・架空の検査だけを使う。
// 設計：docs/specs/lab-result-followups.md の 13.2・13.3・13.5・13.6 の4・13.8・13.9・13.11・13.12（FS-4・FS-7）、6.7・6.8・7.3・7.3a。見本 design/mocks/lf-list.html・lf-notices.html・lf-dialogs.html の3。
// 患者を開いた側の画面（LF2・診察画面・医師の窓。#1026）の中身は確かめない。ここで LF2 を見るのは「どの患者の、どの指示が開いたか」だけ。
//
// 新しい部品の名前を推測しないよう、すべて枠（Workspace）を通して、左の列から LF1 を開いて確かめる。
// 設計メモが決めていなくて推測した点（合わせ込みは、下の fixture の関数と nav・table・band・noticeList だけで済むようにした）：
// G1 選んだ行の帯は、同じ型の一覧（受付一覧・未確認の結果）と同じく region「選んだ行の操作」。
// G2 知らせの並びは、見本と未確認の結果の一覧と同じく region「知らせ（N件）」。1つの知らせは、その［確かめたと記録する］を含む、患者IDの出るいちばん小さい囲みで探す。
// G3 一覧の行は、行の中の文字（患者ID）で探す。行の読み上げの名前は問わない。
// G4 応答の形は、今の API（LabResultsEndpoints.FollowUpReads.cs）のもの：一覧の行の種類の名前は kindName（name は患者の氏名）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

// ---------- 架空の患者（P1 と P1′ は同じ読みで生年月日の違う別の患者。HZ-010） ----------

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const nurseRef = { staffId: 'n-1', displayName: '架空 美咲' }
const clerkRef = { staffId: 'c-1', displayName: '架空 花子' }

const p1 = { patientId: 'p-1', patientNumber: '101', name: '試験 春子', nameKana: 'シケン ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: true, hasActiveIdentityLink: false }
const p1b = { ...p1, patientId: 'p-2', patientNumber: '102', birthDate: '1961-07-02', age: 65 }
const p3 = { patientId: 'p-3', patientNumber: '215', name: '試験 夏男', nameKana: 'シケン ナツオ', birthDate: '1970-05-08', age: 56, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false }
type Who = typeof p1
const patients: readonly Who[] = [p1, p1b, p3]
const numberOf = (w: Who) => w.patientNumber.padStart(7, '0')
const birthOf = (w: Who) => w.birthDate.replaceAll('-', '/')

// ---------- 7.3・7.3a・7.4 の応答 ----------

/** 7.3 の items[] の行（7.1 の要約＋患者を見分ける組）。 */
function row(who: Who, followUpId: string, over: Json = {}): Json {
  return {
    ...who,
    followUpId,
    reportId: `r-${followUpId}`,
    linkNo: 1,
    reviewId: `rv-${followUpId}`,
    kindId: 'k-phone',
    code: 'phone',
    kindName: '電話で連絡',
    handling: 'contact',
    assigneeRole: 'nurse',
    memo: `${followUpId} のメモ`,
    instructedBy: doctor,
    instructedAt: '2026-12-16T01:20:00+00:00',
    collectedOn: '2026-12-15',
    sourceName: '架空検査センター',
    itemNames: 'HbA1c・空腹時血糖・LDL-C',
    state: 'pending',
    attemptCount: 0,
    lastAttempt: null,
    completion: null,
    withdrawal: null,
    linkUnlinked: null,
    correctionMark: null,
    blockedCorrection: null,
    specimenDoubt: null, // #1169（6.6b）。疑いがなくても項目は必ずある
    reportReviewState: 'reviewed',
    contactedPatient: null,
    unlinkAcked: null,
    ...over,
  }
}

const correctionMark = { correctionId: 'c-2', importedAt: '2026-12-17T00:12:00+00:00', changedItemNames: ['HbA1c'] }
const blocked = (over: Json = {}): Json => ({ latestRejectedAt: '2026-12-17T02:00:00+00:00', reason: 'item-missing', count: 1, rejectionId: 'rej-1', identitySuspect: false, acknowledged: false, ...over })

/** 7.3 の unlinkNotices[]（6.7）。patient は取り消された結び付けの患者（前の患者）。 */
function notice(who: Who, followUpId: string, over: Json = {}): Json {
  return {
    ...who,
    followUpId,
    reportId: `r-${followUpId}`,
    linkNo: 1,
    collectedOn: '2026-12-01',
    itemNames: 'HbA1c・LDL-C',
    code: 'phone',
    kindName: '電話で連絡',
    assigneeRole: 'nurse',
    instructedBy: doctor,
    instructedAt: '2026-12-09T01:05:00+00:00',
    state: 'stopped_by_unlink',
    contactedPatient: false,
    recordsAtUnlink: [],
    unlinkedAt: '2026-12-11T07:02:00+00:00',
    unlinkedBy: clerkRef,
    unlinkReason: '別の患者の検体だった',
    ...over,
  }
}

/** 患者に伝えていた知らせ（完了していた指示。contactedPatient）。 */
const contacted = (who: Who, followUpId: string, over: Json = {}): Json =>
  notice(who, followUpId, {
    state: 'completed',
    contactedPatient: true,
    recordsAtUnlink: [
      { actionId: `a-${followUpId}`, entryKind: 'completion', occurredAt: '2026-12-09T05:30:00+00:00', method: 'phone', result: null, encounterId: null, note: null, recordedBy: nurseRef, recordedAt: '2026-12-09T05:31:00+00:00', retraction: null },
    ],
    ...over,
  })

type ListOver = { items?: Json[]; notices?: Json[]; totalCount?: number; correctionMarkCount?: number; blockedCorrectionCount?: number; specimenDoubtCount?: number }

function listBody({ items = [], notices = [], ...over }: ListOver): Json {
  return {
    totalCount: over.totalCount ?? items.length,
    correctionMarkCount: over.correctionMarkCount ?? items.filter((i) => i.correctionMark !== null).length,
    blockedCorrectionCount: over.blockedCorrectionCount ?? items.filter((i) => i.blockedCorrection !== null && (i.blockedCorrection as Json).acknowledged === false).length,
    specimenDoubtCount: over.specimenDoubtCount ?? items.filter((i) => (i.specimenDoubt as Json | null)?.confirmedByPhysician === false).length,
    unlinkNoticeCount: notices.length,
    items,
    unlinkNotices: notices,
  }
}

const countBody = (role: number, unlinkNotices = 0, over: Json = {}): Json => ({ role, instructed: 0, all: role, correctionMarks: 0, blockedCorrections: 0, unlinkNotices, ...over })

/** 患者の基本情報の読み（patients.md 3節の形）。 */
const patientBody = (w: Who): Json => ({
  ...w,
  demographicsVersion: { versionId: `v-${w.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: clerkRef },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: clerkRef,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})

/** 一覧の行を、7.4・7.2 の指示の中身（種類の名前は name）に直す。 */
function detailBody(r: Json): Json {
  return { ...r, name: r.kindName, correctionValues: null, correctionValuesWithheld: false, actions: [], toldPatient: false, toldAt: null, toldMethod: null }
}

// ---------- 偽のサーバー ----------

type Call = { method: string; url: string; path: string; query: URLSearchParams; body: Json | null }

type World = {
  /** 7.3 の items（scope・include ごとに変えたいときは list を使う）。 */
  items: Json[]
  notices: Json[]
  /** 患者ごとの指示（7.2・7.4）。省けば items のうちその患者のもの。 */
  patientFollowUps?: Json[]
  counts?: () => Response
  list?: (query: URLSearchParams) => Response | Promise<Response> | undefined
  ack?: (followUpId: string, body: Json) => Response | Promise<Response>
  patient?: (who: Who, query: URLSearchParams) => Response | undefined | Promise<Response | undefined>
}

/** 応答は状態（world）から作る。確かめた知らせは一覧から消える（6.7）。 */
function serve(world: World): Call[] {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const [path = '', q = ''] = url.split('?')
      const query = new URLSearchParams(q)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null
      calls.push({ method, url, path, query, body })
      if (method === 'GET' && path === '/api/lab-followups/count') return world.counts?.() ?? json(countBody(world.items.length, world.notices.length))
      if (method === 'GET' && path === '/api/lab-followups') {
        const own = await world.list?.(query)
        if (own !== undefined) return own
        return json(listBody({ items: query.get('include') === 'closed' ? [] : world.items, notices: query.get('include') === 'closed' ? [] : world.notices }))
      }
      const ack = /^\/api\/lab-followups\/([^/]+)\/unlink-acks$/.exec(path)
      if (method === 'POST' && ack !== null) {
        const id = decodeURIComponent(ack[1]!)
        if (world.ack !== undefined) return world.ack(id, body ?? {})
        world.notices = world.notices.filter((n) => n.followUpId !== id)
        return json({ followUpId: id, ackedAt: '2026-12-18T04:10:00+00:00' }, 201)
      }
      const patient = /^\/api\/patients\/(p-\d)$/.exec(path)
      const who = patients.find((p) => p.patientId === patient?.[1])
      if (method === 'GET' && who !== undefined) return (await world.patient?.(who, query)) ?? json(patientBody(who))
      const own = /^\/api\/patients\/(p-\d)\/lab-followups(?:\/([^/]+))?$/.exec(path)
      if (method === 'GET' && own !== null) {
        const mine = (world.patientFollowUps ?? world.items).filter((i) => i.patientId === own[1]).map(detailBody)
        if (own[2] === undefined) return json({ patientId: own[1], openCount: mine.length, openExplainAtVisitCount: 0, reports: mine.map((f) => ({ reportId: f.reportId, collectedOn: f.collectedOn, sourceName: f.sourceName, itemNames: f.itemNames, followUps: [f] })) })
        const f = mine.find((x) => x.followUpId === own[2])
        return f === undefined ? problem(404, 'not-found') : json(f)
      }
      if (path === '/api/lab-reviews/pending/count') return json({ mine: 0, all: 0, reviewerInactive: 0, unlinkNotices: 0, blockedCorrectionNotices: 0 })
      if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      return problem(404, 'not-found')
    }),
  )
  return calls
}

const listReads = (calls: Call[]) => calls.filter((c) => c.method === 'GET' && c.path === '/api/lab-followups')
const posts = (calls: Call[]) => calls.filter((c) => c.method === 'POST')
const patientReads = (calls: Call[]) => calls.filter((c) => c.path.startsWith('/api/patients/p-'))

// ---------- 職員 ----------

const nurse: Session = {
  userId: 'dev-nurse',
  displayName: '架空 美咲',
  roles: ['nurse'],
  permissions: ['patient.basic.read', 'record.history.read', 'record.history.read.view', 'lab_result.respond', 'lab_result.respond.view'],
  idleTimeoutSeconds: 600, environment: null,
}
const clerk: Session = { ...nurse, userId: 'dev-clerk', displayName: '架空 花子', roles: ['clerk'], permissions: ['patient.basic.read', 'lab_result.respond', 'lab_result.respond.view'] }
const physician: Session = { ...nurse, userId: 'dev-doctor', displayName: '架空 一郎', roles: ['physician'], permissions: [...nurse.permissions, 'lab_result.confirm', 'lab_result.confirm.view'] }
const dietitian: Session = { ...nurse, userId: 'dev-dietitian', displayName: '架空 栄子', roles: ['dietitian'] }
const admin: Session = { ...nurse, userId: 'dev-admin', displayName: '架空 管理', roles: ['admin'], permissions: ['settings.read', 'settings.update'] }

// ---------- 画面の部品（推測の合わせ込みはここ。G1〜G3） ----------

function show(session: Session) {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const range = () => screen.getByRole('group', { name: '範囲' })
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
const openButton = () => within(band()).getByRole('button', { name: '患者を開いて対応する' })
const noticeList = () => screen.getByRole('region', { name: /^知らせ（\d+件）$/ })

/** 一覧の行（見出しの行を除く）。 */
const rows = () => within(screen.getByRole('table')).getAllByRole('row').slice(1)
/** その文字（指示のメモなど）を含む行。1つでなければ落とす。 */
function rowWith(text: string): HTMLElement {
  const hit = rows().filter((r) => r.textContent.includes(text))
  expect(hit, `「${text}」の行`).toHaveLength(1)
  return hit[0]!
}

/** その患者IDの知らせ1件の囲み（G2）。同じ患者に知らせが2件あるときは、その知らせだけにある文字（取消の理由など）を text に渡す。 */
function noticeOf(who: Who, text = ''): HTMLElement {
  const hit = within(noticeList())
    .getAllByRole('button', { name: '確かめたと記録する' })
    .map((b) => {
      let n: HTMLElement | null = b
      while (n !== null && !/患者ID/.test(n.textContent)) n = n.parentElement
      return n
    })
    .filter((n): n is HTMLElement => n !== null && n.textContent.includes(numberOf(who)) && n.textContent.includes(text))
  expect(hit, `患者ID ${numberOf(who)} の知らせ${text}`).toHaveLength(1)
  return hit[0]!
}
const ackButtonOf = (who: Who, text = '') => within(noticeOf(who, text)).getByRole('button', { name: '確かめたと記録する' })
const ackDialogName = '結び付けの取消の知らせを確かめたと記録する'

/** 左の列の「対応待ち」から LF1 を開く。 */
async function openList(session: Session, label: RegExp = /^対応待ち/) {
  show(session)
  fireEvent.click(await within(nav()).findByRole('button', { name: label }))
  await screen.findByRole('heading', { name: '対応待ち', level: 1 })
}

/** 左の列の「知らせ」から、知らせの範囲を開く（看護師・医事職員には「知らせ」は1つだけ）。 */
async function openNotices(session: Session) {
  show(session)
  fireEvent.click(await within(nav()).findByRole('button', { name: /^知らせ/ }))
  await screen.findByRole('heading', { name: '対応待ち', level: 1 })
}

async function openAckDialog(who: Who, text = '') {
  const opener = ackButtonOf(who, text)
  opener.focus()
  fireEvent.click(opener)
  const dialog = await screen.findByRole('dialog', { name: ackDialogName })
  await act(async () => {})
  return { opener, dialog }
}

const lf2Heading = () => screen.findByRole('heading', { name: /^結果への対応\s*対象：患者ID/ })

const settle = (ms = 50) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

// ======================================================================

describe('REQ-605-2・HZ-574 左の列の件数（13.2・7.3a）：担当の職種が、患者を開かずに気づく', () => {
  it.each([
    ['看護師', nurse],
    ['医事職員', clerk],
    ['医師', physician],
  ])('%s の左の列に「対応待ち（N件）」と「知らせ（N件）」が出て、患者の情報を読まない（件数は 7.3a の role・unlinkNotices）', async (_name, session) => {
    // role・instructed・all を別の数にし、取り違えて出していないことを見る
    const calls = serve({ items: [], notices: [], counts: () => json(countBody(5, 2, { instructed: 7, all: 9 })) })
    show(session)
    expect(await within(nav()).findByRole('button', { name: '対応待ち（5件）' })).toBeTruthy()
    expect(within(nav()).getByRole('button', { name: '知らせ（2件）' })).toBeTruthy()
    expect(patientReads(calls)).toEqual([])
  })

  it('UI-6-10 件数を読めないときは「対応待ち（件数を読み込めません）」で、0件と見分けられる。0件は「対応待ち（0件）」', async () => {
    serve({ items: [], notices: [], counts: () => json({ status: 500 }, 500) })
    show(nurse)
    expect(await within(nav()).findByRole('button', { name: '対応待ち（件数を読み込めません）' })).toBeTruthy()
    expect(within(nav()).queryByRole('button', { name: /対応待ち（0件）/ })).toBeNull()
    cleanup()
    serve({ items: [], notices: [], counts: () => json(countBody(0)) })
    show(nurse)
    expect(await within(nav()).findByRole('button', { name: '対応待ち（0件）' })).toBeTruthy()
  })

  it.each([
    ['管理栄養士（担当にならない。lab_result.respond は持つ）', dietitian],
    ['管理者（患者の情報を見ない）', admin],
  ])('認可 %s の左の列には「対応待ち」を出さない', async (_name, session) => {
    serve({ items: [row(p1, 'f-1')], notices: [contacted(p1b, 'f-9')] })
    show(session)
    await act(async () => {})
    await settle()
    expect(within(nav()).queryByRole('button', { name: /^対応待ち/ })).toBeNull()
  })
})

describe('REQ-605-2・HZ-574 LF1 の一覧（13.3・13.9）', () => {
  it('scope=role・include=open を読み、見出しの件数は API の件数から出す（一覧に出た行から数え直さない）。0件の項目は出さない', async () => {
    let over: ListOver = { totalCount: 230, correctionMarkCount: 12, blockedCorrectionCount: 3 }
    const calls = serve({ items: [], notices: [], list: () => json(listBody({ items: [row(p1, 'f-1', { correctionMark })], ...over })) })
    await openList(nurse)
    await screen.findByRole('table')
    const read = listReads(calls)[0]!
    expect(read.query.get('scope') ?? 'role').toBe('role')
    expect(read.query.get('include') ?? 'open').toBe('open')
    const main = screen.getByRole('main')
    expect(main.textContent).toMatch(/230件/)
    expect(main.textContent).toMatch(/結果が訂正された\s*12件/)
    expect(main.textContent).toMatch(/取り込めていない訂正\s*3件/)
    expect(main.textContent).toMatch(/\d{2}:\d{2} 時点の内容/)

    over = { totalCount: 1, correctionMarkCount: 1, blockedCorrectionCount: 0 }
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(() => expect(main.textContent).toMatch(/結果が訂正された\s*1件/))
    expect(main.textContent).not.toMatch(/取り込めていない訂正\s*0件/)
  })

  it('FS-4・HZ-010・HZ-570 同じ読みの P1・P1′ の行に、それぞれの行の患者ID・生年月日・同じ読みの印と、その行の対応・結果・指示が出る（ほかの行と組み替えない）', async () => {
    serve({
      items: [
        row(p1, 'f-1', { memo: '予約の前倒しの相談', kindName: '電話で連絡', collectedOn: '2026-12-14' }),
        row(p1b, 'f-2', { memo: null, kindName: '受診の案内', collectedOn: '2026-12-16', itemNames: '脂質・LDL-C', instructedBy: { staffId: 'd-2', displayName: '架空 二郎' } }),
      ],
      notices: [],
    })
    await openList(nurse)
    await screen.findByRole('table')
    const r1 = rowWith(numberOf(p1))
    const r2 = rowWith(numberOf(p1b))
    for (const [r, own, other] of [[r1, p1, p1b], [r2, p1b, p1]] as const) {
      expect(r.textContent).toContain(own.name)
      expect(r.textContent).toContain(own.nameKana)
      expect(r.textContent).toContain(birthOf(own))
      expect(r.textContent).not.toContain(birthOf(other))
      expect(within(r).getByText('同じ読みの患者あり')).toBeTruthy()
    }
    expect(r1.textContent).toContain('電話で連絡')
    expect(r1.textContent).toContain('予約の前倒しの相談')
    expect(r1.textContent).toMatch(/12\/14/)
    expect(r1.textContent).toMatch(/HbA1c ほか\s*2項目/)
    expect(r1.textContent).toContain('架空 一郎')
    expect(r2.textContent).toContain('受診の案内')
    expect(r2.textContent).toContain('（メモなし）')
    expect(r2.textContent).toMatch(/12\/16/)
    expect(r2.textContent).toMatch(/脂質 ほか\s*1項目/)
    expect(r2.textContent).toContain('架空 二郎')
  })

  it('REQ-605-4 状態を文字で出す：対応待ち／連絡がつかず残す（回数と最後の試み）。知らない状態は「不明な状態（値）」', async () => {
    serve({
      items: [
        row(p1, 'f-1'),
        row(p1b, 'f-2', { state: 'unreached', attemptCount: 2, lastAttempt: { occurredAt: '2026-12-17T07:20:00+00:00', method: 'phone', result: 'not_reached', recordedBy: nurseRef } }),
        row(p3, 'f-3', { state: 'someday' }),
      ],
      notices: [],
    })
    await openList(nurse)
    await screen.findByRole('table')
    expect(within(rowWith(numberOf(p1))).getByText('対応待ち')).toBeTruthy()
    const r2 = rowWith(numberOf(p1b))
    expect(within(r2).getByText('連絡がつかず残す')).toBeTruthy()
    expect(r2.textContent).toMatch(/2回/)
    expect(r2.textContent).toContain('12/17 16:20')
    expect(r2.textContent).toContain('つながらなかった')
    expect(rowWith(numberOf(p3)).textContent).toContain('不明な状態（someday）')
  })

  it('HZ-573・HZ-579 確かめの印は、その行にだけ、当てはまるものをすべて文字で出す（訂正された・医師の確認待ち・取り込めていない訂正・検体の取り違えの疑い）。なければ「印なし」', async () => {
    serve({
      items: [
        row(p1, 'f-suspect', { blockedCorrection: blocked({ reason: 'identity-changed', identitySuspect: true }) }),
        row(p1b, 'f-corrected', { correctionMark, reportReviewState: 'pending-corrected' }),
        row(p3, 'f-acked', { blockedCorrection: blocked({ acknowledged: true }) }),
        row(p3, 'f-calm'),
      ],
      notices: [],
    })
    await openList(nurse)
    await screen.findByRole('table')
    const suspect = rowWith('f-suspect のメモ').textContent
    expect(suspect).toContain('取り込めていない訂正あり')
    expect(suspect).toContain('検体の取り違えの疑い')
    expect(suspect).not.toContain('結果が訂正された')
    expect(suspect).not.toContain('見たと記録済み')
    const corrected = rowWith('f-corrected のメモ').textContent
    expect(corrected).toContain('結果が訂正された')
    expect(corrected).toContain('医師が訂正後の値をまだ確認していません')
    expect(corrected).not.toContain('検体の取り違えの疑い')
    const acked = rowWith('f-acked のメモ').textContent
    expect(acked).toMatch(/取り込めていない訂正あり\s*（見たと記録済み）/)
    expect(acked).not.toContain('検体の取り違えの疑い')
    const calm = rowWith('f-calm のメモ').textContent
    expect(calm).toContain('印なし')
    expect(calm).not.toMatch(/訂正|取り違え/)
  })

  it('13.3 の5・HZ-576 並びはサーバーの並びのまま（指示の日時・患者番号で並べ替えない）', async () => {
    serve({ items: [row(p3, 'f-c', { instructedAt: '2026-12-17T05:00:00+00:00', correctionMark }), row(p1b, 'f-b', { instructedAt: '2026-12-15T05:00:00+00:00' }), row(p1, 'f-a', { instructedAt: '2026-12-16T05:00:00+00:00' })], notices: [] })
    await openList(nurse)
    await screen.findByRole('table')
    expect(rows().map((r) => /f-[abc] のメモ/.exec(r.textContent)?.[0])).toEqual(['f-c のメモ', 'f-b のメモ', 'f-a のメモ'])
  })

  it('13.2・HZ-571 一覧にも帯にも、対応済みにする・連絡の試みを記録する・見たと記録する・確認済みにする操作を置かない（行からは書き込まない）', async () => {
    const calls = serve({ items: [row(p1, 'f-1', { correctionMark, blockedCorrection: blocked() })], notices: [] })
    await openList(nurse)
    await screen.findByRole('table')
    fireEvent.click(rowWith('f-1 のメモ'))
    for (const name of [/対応済みにする/, /連絡の試みを記録する/, /見たと記録する/, /確認済みにする/, /取り下げ/]) expect(within(screen.getByRole('main')).queryByRole('button', { name })).toBeNull()
    expect(posts(calls)).toEqual([])
  })

  it('13.9 空のときは「看護師の対応待ちはありません（絞り込み：開いているもの）。」で、知らせがあれば知らせの1行は出す', async () => {
    serve({ items: [], notices: [contacted(p1, 'f-9')] })
    await openList(nurse)
    expect(await screen.findByText('看護師の対応待ちはありません（絞り込み：開いているもの）。')).toBeTruthy()
    expect(within(screen.getByRole('main')).getByRole('button', { name: '知らせを開く' })).toBeTruthy()
  })

  it('13.9 読み込めないときは空と見分けられる文を出し、［一覧を読み直す］で読める', async () => {
    let fail = true
    serve({ items: [row(p1, 'f-1')], notices: [], list: () => (fail ? json({ status: 500 }, 500) : undefined) })
    await openList(nurse)
    expect(await screen.findByText('対応待ちを読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください。')).toBeTruthy()
    expect(screen.queryByText(/対応待ちはありません/)).toBeNull()
    fail = false
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await screen.findByRole('table')
    expect(rowWith('f-1 のメモ')).toBeTruthy()
    expect(screen.queryByText(/読み込めませんでした/)).toBeNull()
  })

  it('13.9・認可 一覧が 403 のときは「この画面を使う権限がありません。必要なら管理者に頼んでください。」を出し、患者の行を出さない', async () => {
    serve({ items: [row(p1, 'f-1')], notices: [], list: () => problem(403, 'forbidden') })
    await openList(nurse)
    expect(await screen.findByText('この画面を使う権限がありません。必要なら管理者に頼んでください。')).toBeTruthy()
    expect(document.body.textContent).not.toContain(numberOf(p1))
    expect(screen.queryByText(/対応待ちはありません/)).toBeNull()
  })
})

describe('REQ-605-2 範囲の切り替え（13.3 の2）', () => {
  it('看護師は「看護師の対応待ち（N件）」「知らせ（N件）」「閉じたもの」の3つ。「自分が指示した」は出ない。閉じたものは include=closed を読む', async () => {
    const closed = [
      row(p1, 'f-done', { state: 'completed', completion: { occurredAt: '2026-12-16T02:20:00+00:00', method: 'phone', encounterId: null, recordedBy: nurseRef } }),
      row(p1b, 'f-later', { state: 'completed', completion: { occurredAt: '2026-12-16T02:20:00+00:00', method: 'phone', encounterId: null, recordedBy: nurseRef }, linkUnlinked: { unlinkedAt: '2026-12-17T01:00:00+00:00', unlinkedBy: clerkRef, reason: '別の患者の検体だった' }, reportReviewState: null, contactedPatient: true }),
      row(p3, 'f-withdrawn', { state: 'withdrawn', withdrawal: { withdrawnAt: '2026-12-16T02:20:00+00:00', withdrawnBy: doctor, reason: '種類の選び誤り' } }),
      row(p3, 'f-stopped', { state: 'stopped_by_unlink', linkUnlinked: { unlinkedAt: '2026-12-17T01:00:00+00:00', unlinkedBy: clerkRef, reason: '別の患者の検体だった' }, reportReviewState: null, contactedPatient: false }),
    ]
    const calls = serve({ items: [row(p1, 'f-1')], notices: [contacted(p1b, 'f-9')], list: (q) => (q.get('include') === 'closed' ? json(listBody({ items: closed })) : undefined) })
    await openList(nurse)
    await screen.findByRole('table')
    await waitFor(() => expect(within(range()).getAllByRole('button').map((b) => b.textContent)).toEqual(['看護師の対応待ち（1件）', '知らせ（1件）', '閉じたもの']))
    fireEvent.click(within(range()).getByRole('button', { name: '閉じたもの' }))
    await waitFor(() => expect(rows()).toHaveLength(4))
    expect(listReads(calls).at(-1)!.query.get('include')).toBe('closed')
    const done = rowWith('f-done のメモ').textContent
    expect(done).toContain('対応済み')
    expect(done).not.toContain('後で結び付けが取り消された')
    expect(rowWith('f-later のメモ').textContent).toContain('対応済み（後で結び付けが取り消された）')
    expect(rowWith('f-withdrawn のメモ').textContent).toContain('取り下げ')
    expect(rowWith('f-stopped のメモ').textContent).toContain('結び付けの取消により中止')
  })

  it('医師にだけ「自分が指示した（N件）」があり、scope=instructed を読む。scope=all はどの範囲でも読まない（画面に置かない）', async () => {
    const calls = serve({ items: [row(p1, 'f-1', { assigneeRole: 'physician' })], notices: [], counts: () => json(countBody(1, 0, { instructed: 2, all: 4 })), list: (q) => (q.get('scope') === 'instructed' ? json(listBody({ items: [row(p1b, 'f-mine'), row(p3, 'f-mine2')] })) : undefined) })
    await openList(physician)
    await screen.findByRole('table')
    expect(await within(range()).findByRole('button', { name: '医師の対応待ち（1件）' })).toBeTruthy()
    fireEvent.click(within(range()).getByRole('button', { name: '自分が指示した（2件）' }))
    await waitFor(() => expect(rows()).toHaveLength(2))
    expect(rowWith('f-mine のメモ').textContent).toContain(numberOf(p1b))
    for (const b of within(range()).getAllByRole('button')) {
      fireEvent.click(b)
      await settle()
    }
    expect(listReads(calls).some((c) => c.query.get('scope') === 'all')).toBe(false)
  })

  it('HZ-570 範囲を切り替えた後に届いた前の範囲の応答を捨てる（閉じたものの一覧に、開いた指示の行を出さない）', async () => {
    let release: (() => void) | undefined
    const late = new Promise<void>((r) => {
      release = r
    })
    let slow = false
    serve({
      items: [],
      notices: [],
      list: async (q) => {
        if (q.get('include') === 'closed') return json(listBody({ items: [row(p1b, 'f-closed', { state: 'withdrawn', withdrawal: { withdrawnAt: '2026-12-16T02:20:00+00:00', withdrawnBy: doctor, reason: '種類の選び誤り' } })] }))
        if (slow) await late
        return json(listBody({ items: [row(p1, 'f-open')] }))
      },
    })
    await openList(nurse)
    await screen.findByRole('table')
    slow = true
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    fireEvent.click(within(range()).getByRole('button', { name: '閉じたもの' }))
    await waitFor(() => expect(rowWith('f-closed のメモ')).toBeTruthy())
    release?.()
    await settle(100)
    expect(rows()).toHaveLength(1)
    expect(rowWith('f-closed のメモ')).toBeTruthy()
  })
})

describe('HZ-570・HZ-006 選んだ行の帯と、患者を開く（13.3 の6）', () => {
  it('帯は選んだ行の患者と種類・印を出し、行を選び直すと入れ替わる。選ぶ前は［患者を開いて対応する］を押せない', async () => {
    serve({ items: [row(p1, 'f-1', { blockedCorrection: blocked({ reason: 'identity-changed', identitySuspect: true }) }), row(p1b, 'f-2', { kindName: '受診の案内' })], notices: [] })
    await openList(nurse)
    await screen.findByRole('table')
    expect((openButton() as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(rowWith('f-1 のメモ'))
    for (const text of [numberOf(p1), p1.name, p1.nameKana, birthOf(p1), '満68歳', '女', '同じ読みの患者あり', '電話で連絡', '検体の取り違えの疑い']) expect(band().textContent).toContain(text)
    expect((openButton() as HTMLButtonElement).disabled).toBe(false)
    fireEvent.click(rowWith('f-2 のメモ'))
    for (const text of [numberOf(p1b), birthOf(p1b), '満65歳', '受診の案内']) expect(band().textContent).toContain(text)
    for (const text of [numberOf(p1), birthOf(p1), '検体の取り違えの疑い']) expect(band().textContent).not.toContain(text)
  })

  it.each(['［患者を開いて対応する］', 'Enter'])('P1′ の行を %s で開くと、P1′ が開き、選んだ行の指示の詳細が出る（同じ患者の別の指示・P1 の指示ではない）', async (how) => {
    // P1′ には開いた指示が2つ。選ぶのは2つ目
    const calls = serve({ items: [row(p1, 'f-1'), row(p1b, 'f-2a'), row(p1b, 'f-2b', { kindName: '受診の案内' })], notices: [] })
    await openList(nurse)
    await screen.findByRole('table')
    const target = rowWith('f-2b のメモ')
    fireEvent.click(target)
    if (how === 'Enter') fireEvent.keyDown(target, { key: 'Enter' })
    else fireEvent.click(openButton())
    const heading = await lf2Heading()
    expect(heading.textContent).toContain(numberOf(p1b))
    expect(banner().textContent).toContain(numberOf(p1b))
    expect(banner().textContent).not.toContain(numberOf(p1))
    expect((await screen.findAllByText(/f-2b のメモ/)).length).toBeGreaterThan(0)
    expect(screen.queryByText(/f-2a のメモ/)).toBeNull()
    expect(screen.queryByText(/f-1 のメモ/)).toBeNull()
    expect(calls.some((c) => c.path === '/api/patients/p-2/lab-followups/f-2b')).toBe(true)
    expect(calls.some((c) => c.path === '/api/patients/p-2/lab-followups/f-2a')).toBe(false)
    expect(patientReads(calls).some((c) => c.path.startsWith('/api/patients/p-1'))).toBe(false)
  })

  it('P1 を開いたまま一覧に戻って P1′ の行を開くと、P1 の指示を残さず P1′ の指示に替わる', async () => {
    serve({ items: [row(p1, 'f-1'), row(p1b, 'f-2')], notices: [] })
    await openList(nurse)
    await screen.findByRole('table')
    fireEvent.click(rowWith('f-1 のメモ'))
    fireEvent.click(openButton())
    expect((await lf2Heading()).textContent).toContain(numberOf(p1))
    fireEvent.click(within(nav()).getByRole('button', { name: /^対応待ち/ }))
    await screen.findByRole('table')
    fireEvent.click(rowWith('f-2 のメモ'))
    fireEvent.click(openButton())
    await waitFor(async () => expect((await lf2Heading()).textContent).toContain(numberOf(p1b)))
    expect((await screen.findAllByText(/f-2 のメモ/)).length).toBeGreaterThan(0)
    expect(screen.queryByText(/f-1 のメモ/)).toBeNull()
    expect(banner().textContent).toContain(numberOf(p1b))
  })

  it('HZ-007 P1 の読みが遅れている間に P1′ の行を開いても、開いた患者と、出た指示の患者が食い違わない（遅れた P1 の応答で入れ替わらない）', async () => {
    let release: (() => void) | undefined
    const late = new Promise<void>((r) => {
      release = r
    })
    const calls = serve({
      items: [row(p1, 'f-1'), row(p1b, 'f-2')],
      notices: [],
      patient: async (w) => {
        if (w.patientId === 'p-1') await late
        return undefined
      },
    })
    await openList(nurse)
    await screen.findByRole('table')
    fireEvent.click(rowWith('f-1 のメモ'))
    fireEvent.click(openButton())
    await settle()
    // 読んでいる間に別の行を開けない作りなら、この2つは効かず P1 が開く。どちらでも、下の組が食い違わないこと
    const second = screen.queryByRole('table') === null ? null : rowWith('f-2 のメモ')
    if (second !== null) {
      fireEvent.click(second)
      fireEvent.click(openButton())
    }
    await settle(100)
    release?.()
    await settle(150)
    const heading = await lf2Heading()
    const opened = [p1, p1b].filter((w) => banner().textContent.includes(numberOf(w)))
    expect(opened).toHaveLength(1)
    const own = opened[0]!
    const followUpId = own === p1 ? 'f-1' : 'f-2'
    expect(heading.textContent).toContain(numberOf(own))
    expect((await screen.findAllByText(new RegExp(`${followUpId} のメモ`))).length).toBeGreaterThan(0)
    expect(screen.queryByText(new RegExp(`${own === p1 ? 'f-2' : 'f-1'} のメモ`))).toBeNull()
    // どの読みも、指示の患者の道で読んでいる（P1′ の指示を P1 の道で読まない）
    for (const c of calls.filter((x) => /\/lab-followups\/f-/.test(x.path) && x.method === 'GET')) expect(c.path).toBe(c.path.includes('p-1') ? '/api/patients/p-1/lab-followups/f-1' : '/api/patients/p-2/lab-followups/f-2')
  })

  it('開く理由を求める設定：やめると患者も指示も開かず一覧に残り、理由を選ぶとその理由を付けて指示を読む', async () => {
    const calls = serve({ items: [row(p1b, 'f-2')], notices: [], patient: (_w, q) => (q.has('accessReason') ? undefined : problem(403, 'access-reason-required')) })
    await openList(nurse)
    await screen.findByRole('table')
    fireEvent.click(rowWith('f-2 のメモ'))
    fireEvent.click(openButton())
    let dialog = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await settle()
    expect(calls.some((c) => c.path.includes('/p-2/lab-followups'))).toBe(false)
    expect(screen.getByRole('heading', { name: '対応待ち', level: 1 })).toBeTruthy()
    fireEvent.click(openButton())
    dialog = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    fireEvent.click(within(dialog).getByRole('radio', { name: '結果の確認と連絡' }))
    fireEvent.click(within(dialog).getByRole('button', { name: '開く' }))
    expect((await lf2Heading()).textContent).toContain(numberOf(p1b))
    const own = calls.filter((c) => c.path.includes('/p-2/lab-followups'))
    expect(own.length).toBeGreaterThan(0)
    expect(own.every((c) => c.query.get('accessReason') === 'result_followup')).toBe(true)
  })

  it('13.3 の6 読み直しで選んだ指示が消えたら、選択を外して知らせ、帯が別の行（同じ患者の別の指示を含む）の組を引き継がない', async () => {
    const world: World = { items: [row(p1b, 'f-2a'), row(p1b, 'f-2b'), row(p1, 'f-1')], notices: [] }
    serve(world)
    await openList(nurse)
    await screen.findByRole('table')
    fireEvent.click(rowWith('f-2a のメモ'))
    world.items = world.items.slice(1)
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    expect(await screen.findByText(/選んだ行は、読み直しで一覧から消えました/)).toBeTruthy()
    expect(band().textContent).not.toContain(numberOf(p1b))
    expect(band().textContent).not.toContain(numberOf(p1))
    expect((openButton() as HTMLButtonElement).disabled).toBe(true)
    expect(rows().some((r) => r.getAttribute('aria-selected') === 'true')).toBe(false)
  })

  it('読み直しで行の順が変わっても、選んだ行は同じ指示のまま（行の位置で選ばない）', async () => {
    const world: World = { items: [row(p1, 'f-1'), row(p1b, 'f-2')], notices: [] }
    serve(world)
    await openList(nurse)
    await screen.findByRole('table')
    fireEvent.click(rowWith('f-1 のメモ'))
    world.items = [row(p1b, 'f-2', { correctionMark }), row(p1, 'f-1')]
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(() => expect(rows()[0]!.textContent).toContain(numberOf(p1b)))
    expect(band().textContent).toContain(numberOf(p1))
    expect(band().textContent).not.toContain(numberOf(p1b))
    fireEvent.click(openButton())
    expect((await lf2Heading()).textContent).toContain(numberOf(p1))
  })
})

describe('REQ-602-5・HZ-572 取消の知らせの範囲（13.3 の3・8、13.6 の4）', () => {
  it('知らせがあれば、対応待ち・閉じたもののどちらの範囲でも一覧の上に1行出し、［知らせを開く］で知らせの範囲に移る', async () => {
    serve({ items: [row(p1, 'f-1')], notices: [contacted(p1b, 'f-9')], list: (q) => (q.get('include') === 'closed' ? json(listBody({ items: [row(p3, 'f-8', { state: 'withdrawn', withdrawal: { withdrawnAt: '2026-12-16T02:20:00+00:00', withdrawnBy: doctor, reason: '種類の選び誤り' } })] })) : undefined) })
    await openList(nurse)
    await screen.findByRole('table')
    const main = screen.getByRole('main')
    expect(main.textContent).toMatch(/確かめていない知らせが\s*1件あります/)
    fireEvent.click(within(range()).getByRole('button', { name: '閉じたもの' }))
    await waitFor(() => expect(rowWith('f-8 のメモ')).toBeTruthy())
    expect(main.textContent).toMatch(/確かめていない知らせが\s*1件あります/)
    fireEvent.click(within(main).getByRole('button', { name: '知らせを開く' }))
    expect((await screen.findByRole('region', { name: '知らせ（1件）' })).textContent).toContain(numberOf(p1b))
  })

  it('左の列の「知らせ（N件）」から、知らせの範囲が直接開く', async () => {
    serve({ items: [row(p1, 'f-1')], notices: [contacted(p1b, 'f-9')] })
    await openNotices(nurse)
    expect((await screen.findByRole('region', { name: '知らせ（1件）' })).textContent).toContain(numberOf(p1b))
  })

  it('FS-4・HZ-528 「患者に伝えていた」を先、「中止になった」を後に分け、前の患者の組・対応・取消・取消の時点の記録を、それぞれの知らせの中に出す（値は出さない）', async () => {
    serve({
      items: [],
      // サーバーの並びは取消の古い順（中止が先）。画面が contactedPatient で分ける
      notices: [
        notice(p1, 'f-stop', { kindName: '受診の案内', itemNames: '脂質・LDL-C', unlinkReason: '受付番号の写し誤り' }),
        contacted(p1b, 'f-told', {
          recordsAtUnlink: [
            { actionId: 'a-1', entryKind: 'attempt', occurredAt: '2026-12-09T04:10:00+00:00', method: 'phone', result: 'message_left', encounterId: null, note: null, recordedBy: nurseRef, recordedAt: '2026-12-09T04:11:00+00:00', retraction: null },
            {
              actionId: 'a-2', entryKind: 'completion', occurredAt: '2026-12-09T05:30:00+00:00', method: 'phone', result: null, encounterId: null, note: null, recordedBy: nurseRef, recordedAt: '2026-12-09T05:31:00+00:00',
              retraction: { note: 'この患者の結果ではなかった', recordedBy: clerkRef, recordedAt: '2026-12-12T02:40:00+00:00', afterUnlink: true },
            },
          ],
        }),
      ],
    })
    await openNotices(nurse)
    const list = await screen.findByRole('region', { name: '知らせ（2件）' })
    expect(within(list).getAllByRole('heading').map((h) => h.textContent)).toEqual(['患者に伝えていた（1件）', '中止になった（1件）'])

    const told = noticeOf(p1b).textContent
    for (const text of ['この患者に、別の患者の結果を伝えた可能性があります。訂正の連絡が要るかを判断してください。', p1b.name, p1b.nameKana, birthOf(p1b), '同じ読みの患者あり', '電話で連絡', '架空 一郎', '架空 花子', '別の患者の検体だった', '12/11 16:02', '架空 美咲']) expect(told).toContain(text)
    // 取消の時点の試み・完了（日時・方法・結果・職員）と、取消の後の誤記の印（理由・職員・日時）
    for (const text of ['12/09 13:10', '留守電に残した', '12/09 14:30', 'この患者の結果ではなかった', '12/12 11:40']) expect(told).toContain(text)
    expect(told).not.toContain(birthOf(p1))
    expect(told).not.toContain('受付番号の写し誤り')

    const stopped = noticeOf(p1).textContent
    for (const text of ['結び付けの取消により、対応を中止しました。', birthOf(p1), '受診の案内', '受付番号の写し誤り', '連絡の記録はありません']) expect(stopped).toContain(text)
    expect(stopped).not.toContain('伝えた可能性があります')
    expect(stopped).not.toContain(birthOf(p1b))
  })

  it('13.3 の8 ［患者を開く］は、伝えていた知らせの前の患者を、患者を開く口を通って開く（いま開いている別の患者から替わる）', async () => {
    const calls = serve({ items: [row(p1, 'f-1')], notices: [contacted(p1b, 'f-9')], patientFollowUps: [row(p1, 'f-1'), row(p1b, 'f-9', { state: 'completed', linkUnlinked: { unlinkedAt: '2026-12-11T07:02:00+00:00', unlinkedBy: clerkRef, reason: '別の患者の検体だった' }, reportReviewState: null, contactedPatient: true })] })
    await openList(nurse)
    await screen.findByRole('table')
    fireEvent.click(rowWith('f-1 のメモ'))
    fireEvent.click(openButton())
    await lf2Heading()
    fireEvent.click(within(nav()).getByRole('button', { name: /^知らせ/ }))
    await screen.findByRole('region', { name: '知らせ（1件）' })
    fireEvent.click(within(noticeOf(p1b)).getByRole('button', { name: '患者を開く' }))
    await waitFor(() => expect(banner().textContent).toContain(numberOf(p1b)))
    expect(banner().textContent).not.toContain(numberOf(p1))
    expect(calls.some((c) => c.method === 'GET' && c.path === '/api/patients/p-2')).toBe(true)
  })

  it('知らせが0件のときは、失敗と見分けられる空の文を出し、［確かめたと記録する］を出さない', async () => {
    serve({ items: [row(p1, 'f-1')], notices: [] })
    await openNotices(nurse)
    await settle()
    const main = screen.getByRole('main')
    expect(main.textContent).toMatch(/知らせはありません/)
    expect(main.textContent).not.toMatch(/読み込めませんでした/)
    expect(within(main).queryByRole('button', { name: '確かめたと記録する' })).toBeNull()
  })
})

describe('REQ-602-5・HZ-572 取消の知らせの確かめの窓（13.8。lf-dialogs.html の3）', () => {
  it('UI-5-1・5-4 窓を出すまで・出しただけでは送らない。窓に前の患者・取消・対応・元に戻せない文が出て、最初のフォーカスは［やめる］', async () => {
    const calls = serve({ items: [], notices: [contacted(p1b, 'f-9'), notice(p1, 'f-8')] })
    await openNotices(nurse)
    await screen.findByRole('region', { name: '知らせ（2件）' })
    const { dialog } = await openAckDialog(p1b)
    for (const text of [numberOf(p1b), p1b.name, p1b.nameKana, birthOf(p1b), '満65歳', '同じ読みの患者あり', '架空 花子', '12/11 16:02', '別の患者の検体だった', '電話で連絡', '架空 一郎', '架空 美咲', '記録すると、この知らせは消え、元に戻せません。', '訂正の連絡が要るかを判断してから記録してください。']) expect(dialog.textContent).toContain(text)
    expect(dialog.textContent).not.toContain(numberOf(p1))
    expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'やめる' }))
    expect(posts(calls)).toEqual([])
  })

  it.each(['やめる', 'Esc'])('%s で閉じると何も送らず、知らせは残り、開いた元の［確かめたと記録する］にフォーカスが戻る', async (how) => {
    const calls = serve({ items: [], notices: [contacted(p1b, 'f-9')] })
    await openNotices(nurse)
    await screen.findByRole('region', { name: '知らせ（1件）' })
    const { dialog } = await openAckDialog(p1b)
    if (how === 'Esc') fireEvent.keyDown(within(dialog).getByRole('button', { name: 'やめる' }), { key: 'Escape' })
    else fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls)).toEqual([])
    expect(document.activeElement).toBe(ackButtonOf(p1b))
  })

  it('HZ-570 送る患者と指示は、知らせのもの（いま開いている患者ではない）。メモを付けて送り、件数を読み直し、知らせは消えて、誰の知らせを記録したかが出る', async () => {
    const calls = serve({ items: [row(p1, 'f-1')], notices: [contacted(p1b, 'f-9'), notice(p3, 'f-8')] })
    await openList(nurse)
    await screen.findByRole('table')
    // P1 を開いたまま、P1′ の知らせを確かめる
    fireEvent.click(rowWith('f-1 のメモ'))
    fireEvent.click(openButton())
    await lf2Heading()
    fireEvent.click(within(nav()).getByRole('button', { name: '知らせ（2件）' }))
    await screen.findByRole('region', { name: '知らせ（2件）' })
    const { dialog } = await openAckDialog(p1b)
    fireEvent.change(within(dialog).getByRole('textbox', { name: /メモ/ }), { target: { value: '訂正の連絡が要る。医師に伝えた' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls)).toHaveLength(1)
    const sent = posts(calls)[0]!
    expect(sent.path).toBe('/api/lab-followups/f-9/unlink-acks')
    expect(sent.body).toEqual({ requestId: expect.any(String), patientId: 'p-2', note: '訂正の連絡が要る。医師に伝えた' })
    const rest = await screen.findByRole('region', { name: '知らせ（1件）' })
    expect(rest.textContent).not.toContain(numberOf(p1b))
    expect(rest.textContent).toContain(numberOf(p3))
    expect(await within(nav()).findByRole('button', { name: '知らせ（1件）' })).toBeTruthy()
    const done = within(screen.getByRole('main')).getAllByRole('status').map((s) => s.textContent).join(' ')
    expect(done).toMatch(/記録しました/)
    expect(done).toContain(numberOf(p1b))
  })

  it('メモは任意：空のまま記録でき、note は null で送る（空の文字は API が 400 にする）', async () => {
    const calls = serve({ items: [], notices: [notice(p1, 'f-8')] })
    await openNotices(nurse)
    await screen.findByRole('region', { name: '知らせ（1件）' })
    const { dialog } = await openAckDialog(p1)
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    expect(posts(calls)[0]!.body).toEqual({ requestId: expect.any(String), patientId: 'p-1', note: null })
  })

  it('FS-7・UI-7-6 記録の後のフォーカスは body でない：次の知らせの［確かめたと記録する］、最後の1件なら完了の知らせか見出し', async () => {
    serve({ items: [], notices: [contacted(p1b, 'f-9'), notice(p1, 'f-8')] })
    await openNotices(nurse)
    await screen.findByRole('region', { name: '知らせ（2件）' })
    let { dialog } = await openAckDialog(p1b)
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await screen.findByRole('region', { name: '知らせ（1件）' })
    await waitFor(() => expect(document.activeElement).toBe(ackButtonOf(p1)))
    ;({ dialog } = await openAckDialog(p1))
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(screen.queryByRole('button', { name: '確かめたと記録する' })).toBeNull())
    const main = screen.getByRole('main')
    await waitFor(() => {
      const active = document.activeElement as HTMLElement
      expect(active).not.toBe(document.body)
      expect(main.contains(active)).toBe(true)
      const isHeading = active === within(main).getByRole('heading', { name: '対応待ち', level: 1 })
      const isDone = /記録しました/.test(active.textContent) && active !== main
      expect(isHeading || isDone).toBe(true)
    })
  })

  it('UI-5-6 送信中は「記録しています…」で押せず、二度押しても1回だけ送る', async () => {
    let finish: (() => void) | undefined
    const sending = new Promise<void>((r) => {
      finish = r
    })
    const world: World = { items: [], notices: [contacted(p1b, 'f-9')] }
    world.ack = async (id) => {
      await sending
      world.notices = []
      return json({ followUpId: id }, 201)
    }
    const calls = serve(world)
    await openNotices(nurse)
    await screen.findByRole('region', { name: '知らせ（1件）' })
    const { dialog } = await openAckDialog(p1b)
    const send = within(dialog).getByRole('button', { name: '記録する' })
    fireEvent.click(send)
    fireEvent.click(send)
    const busy = await within(dialog).findByRole('button', { name: '記録しています…' })
    fireEvent.click(busy)
    await settle()
    expect(posts(calls)).toHaveLength(1)
    // 送信中に Esc で窓だけ閉じて、記録したか分からなくなる形にしない。フォーカスは窓の中に残る
    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(screen.getByRole('dialog', { name: ackDialogName }).contains(document.activeElement)).toBe(true)
    finish?.()
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls)).toHaveLength(1)
  })

  it('途中で通信が切れたら、記録したと言わず、窓とメモを残し、送り直しは同じ requestId で送る（二重に記録しない）', async () => {
    let fail = true
    const world: World = { items: [], notices: [contacted(p1b, 'f-9')] }
    world.ack = (id) => {
      if (fail) throw new TypeError('network')
      world.notices = []
      return json({ followUpId: id }, 200)
    }
    const calls = serve(world)
    await openNotices(nurse)
    await screen.findByRole('region', { name: '知らせ（1件）' })
    const { dialog } = await openAckDialog(p1b)
    fireEvent.change(within(dialog).getByRole('textbox', { name: /メモ/ }), { target: { value: '医師に伝えた' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    expect(await within(dialog).findByRole('alert')).toBeTruthy()
    expect(document.body.textContent).not.toMatch(/記録しました/)
    expect((within(dialog).getByRole('textbox', { name: /メモ/ }) as HTMLTextAreaElement).value).toBe('医師に伝えた')
    fail = false
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const sent = posts(calls)
    expect(sent).toHaveLength(2)
    expect(sent[1]!.body).toEqual(sent[0]!.body)
  })

  it.each([
    ['別の患者（409 lab-result-context-mismatch）', 409, 'lab-result-context-mismatch', /患者が違います/],
    ['担当でない職種（403 not-assignee）', 403, 'not-assignee', /この操作の権限がありません。必要なら管理者に頼んでください。/],
  ])('失敗 %s：記録したと言わず、窓の中に理由を出し、知らせを消さない', async (_name, status, type, text) => {
    const calls = serve({ items: [], notices: [contacted(p1b, 'f-9')], ack: () => problem(status, type) })
    await openNotices(nurse)
    await screen.findByRole('region', { name: '知らせ（1件）' })
    const { dialog } = await openAckDialog(p1b)
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    expect(await within(dialog).findByText(text)).toBeTruthy()
    expect(document.body.textContent).not.toMatch(/記録しました/)
    expect(posts(calls)).toHaveLength(1)
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(noticeOf(p1b)).toBeTruthy()
    expect(document.activeElement).not.toBe(document.body)
  })

  it.each([
    ['やめた', 'cancel'],
    ['記録した', 'record'],
    ['通信が切れて送れず、やめた', 'lost'],
  ] as const)('HZ-570・HZ-572 P1′ の窓にメモを入れて%s後に P3 の窓を開くと、メモは空で、P3 の患者・指示に note は null、別の requestId で送る（前の患者のメモを持ち越さない）', async (_name, how) => {
    const memo = '訂正の連絡が要る。医師に伝えた'
    const world: World = { items: [], notices: [contacted(p1b, 'f-9'), contacted(p3, 'f-8')] }
    if (how === 'lost') {
      world.ack = (id) => {
        if (id === 'f-9') throw new TypeError('network')
        world.notices = world.notices.filter((n) => n.followUpId !== id)
        return json({ followUpId: id }, 201)
      }
    }
    const calls = serve(world)
    await openNotices(nurse)
    await screen.findByRole('region', { name: '知らせ（2件）' })
    const { dialog: first } = await openAckDialog(p1b)
    fireEvent.change(within(first).getByRole('textbox', { name: /メモ/ }), { target: { value: memo } })
    if (how !== 'cancel') fireEvent.click(within(first).getByRole('button', { name: '記録する' }))
    if (how === 'lost') expect(await within(first).findByRole('alert')).toBeTruthy()
    if (how !== 'record') fireEvent.click(within(first).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await screen.findByRole('region', { name: how === 'record' ? '知らせ（1件）' : '知らせ（2件）' })
    const before = posts(calls)
    expect(before.map((c) => [c.path, c.body?.patientId, c.body?.note])).toEqual(how === 'cancel' ? [] : [['/api/lab-followups/f-9/unlink-acks', 'p-2', memo]])

    const { dialog } = await openAckDialog(p3)
    expect(dialog.textContent).toContain(numberOf(p3))
    expect(dialog.textContent).not.toContain(numberOf(p1b))
    expect((within(dialog).getByRole('textbox', { name: /メモ/ }) as HTMLTextAreaElement).value).toBe('')
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const after = posts(calls).slice(before.length)
    expect(after).toHaveLength(1)
    expect(after[0]!.path).toBe('/api/lab-followups/f-8/unlink-acks')
    expect(after[0]!.body).toEqual({ requestId: expect.any(String), patientId: 'p-3', note: null })
    expect(before.map((c) => c.body?.requestId)).not.toContain(after[0]!.body?.requestId)
  })

  // 患者は同じなので、指示を取り違えてもサーバーの患者の照合（409）では止まらない。患者で1件に決める作りはサーバーの並びしだいで当たるので、両方の並びで見る
  it.each(['伝えていた方が先', '中止になった方が先'])('HZ-572 同じ患者に「伝えていた」と「中止になった」の2件があるとき（サーバーの並びは%s）、「中止になった」方の窓と送り先はその指示で、「伝えていた」知らせは残る', async (order) => {
    const told = contacted(p1b, 'f-told')
    const stopped = notice(p1b, 'f-stop', { kindName: '受診の案内', itemNames: '脂質・LDL-C', collectedOn: '2026-12-03', instructedBy: { staffId: 'd-2', displayName: '架空 二郎' }, unlinkReason: '受付番号の写し誤り' })
    const calls = serve({ items: [], notices: order === '伝えていた方が先' ? [told, stopped] : [stopped, told] })
    await openNotices(nurse)
    await screen.findByRole('region', { name: '知らせ（2件）' })
    const { dialog } = await openAckDialog(p1b, '受付番号の写し誤り')
    for (const text of [numberOf(p1b), '受診の案内', '架空 二郎', '受付番号の写し誤り']) expect(dialog.textContent).toContain(text)
    // 「伝えていた」方の対応・指示した医師・取消の理由・伝えた記録の日時
    for (const text of ['電話で連絡', '架空 一郎', '別の患者の検体だった', '12/09 14:30']) expect(dialog.textContent).not.toContain(text)
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls)).toHaveLength(1)
    expect(posts(calls)[0]!.path).toBe('/api/lab-followups/f-stop/unlink-acks')
    expect(posts(calls)[0]!.body?.patientId).toBe('p-2')
    const rest = await screen.findByRole('region', { name: '知らせ（1件）' })
    expect(within(rest).getAllByRole('heading').map((h) => h.textContent)).toEqual(['患者に伝えていた（1件）'])
    const left = noticeOf(p1b).textContent
    for (const text of ['伝えた可能性があります', '電話で連絡', '別の患者の検体だった', '12/09 14:30']) expect(left).toContain(text)
    expect(left).not.toContain('受付番号の写し誤り')
  })
})

describe('HZ-570・HZ-572 操作の順番を入れ替えても成り立つ（design-and-verification.md 3.5。種を固定）', () => {
  /** 種を固定した乱数（mulberry32）。 */
  function random(seed: number) {
    let a = seed
    return (n: number) => {
      a = (a + 0x6d2b79f5) | 0
      let t = Math.imul(a ^ (a >>> 15), 1 | a)
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
      return Math.floor((((t ^ (t >>> 14)) >>> 0) / 4294967296) * n)
    }
  }

  it.each([950, 9501, 95011])('種 %i：行を選ぶ・開く・一覧に戻る・順を変えて読み直す・知らせを確かめるを混ぜても、開いた患者と指示は選んだ行のもの、送る患者と指示は知らせのもの', async (seed) => {
    const next = random(seed)
    const all = [row(p1, 'f-1'), row(p1b, 'f-2a'), row(p1b, 'f-2b'), row(p3, 'f-3')]
    const world: World = { items: [...all], notices: [contacted(p1b, 'f-n1'), notice(p1, 'f-n2'), contacted(p3, 'f-n3')], patientFollowUps: all }
    const owner: Record<string, Who> = { 'f-1': p1, 'f-2a': p1b, 'f-2b': p1b, 'f-3': p3, 'f-n1': p1b, 'f-n2': p1, 'f-n3': p3 }
    const calls = serve(world)
    const ops: string[] = []
    try {
      await openList(nurse)
      for (let i = 0; i < 12; i++) {
        if (screen.queryByRole('heading', { name: '対応待ち', level: 1 }) === null) {
          ops.push('一覧に戻る')
          fireEvent.click(within(nav()).getByRole('button', { name: /^対応待ち/ }))
        } else if (screen.queryByRole('table') === null) {
          ops.push('対応待ちの範囲')
          fireEvent.click(within(range()).getByRole('button', { name: /^看護師の対応待ち/ }))
        }
        await screen.findByRole('table')
        await waitFor(() => expect(rows()).toHaveLength(world.items.length))
        const op = next(4)
        if (op === 0) {
          ops.push('順を変えて読み直す')
          world.items = [...world.items].sort(() => next(3) - 1)
          fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
          await waitFor(() => expect(rows().map((r) => /f-\w+ のメモ/.exec(r.textContent)?.[0])).toEqual(world.items.map((x) => x.memo)))
        } else if (op === 1 && world.notices.length > 0) {
          const target = world.notices[next(world.notices.length)]!
          const id = String(target.followUpId)
          const who = owner[id]!
          ops.push(`知らせを確かめる ${id}`)
          fireEvent.click(within(screen.getByRole('main')).getByRole('button', { name: '知らせを開く' }))
          await screen.findByRole('region', { name: `知らせ（${world.notices.length}件）` })
          const { dialog } = await openAckDialog(who)
          expect(dialog.textContent).toContain(numberOf(who))
          fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
          await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
          const sent = posts(calls).at(-1)!
          expect(sent.path).toBe(`/api/lab-followups/${id}/unlink-acks`)
          expect(sent.body?.patientId).toBe(who.patientId)
          await settle()
          expect(document.activeElement).not.toBe(document.body)
        } else {
          const target = world.items[next(world.items.length)]!
          const id = String(target.followUpId)
          const who = owner[id]!
          ops.push(`開く ${id}`)
          fireEvent.click(rowWith(`${id} のメモ`))
          expect(band().textContent).toContain(numberOf(who))
          fireEvent.click(openButton())
          await waitFor(() => expect(banner().textContent).toContain(numberOf(who)))
          expect((await lf2Heading()).textContent).toContain(numberOf(who))
          expect((await screen.findAllByText(new RegExp(`${id} のメモ`))).length).toBeGreaterThan(0)
          for (const other of all.filter((x) => x.followUpId !== id)) expect(screen.queryByText(new RegExp(`${String(other.followUpId)} のメモ`))).toBeNull()
        }
      }
    } catch (e) {
      throw new Error(`種 ${seed}、操作の列：${ops.join(' → ')}`, { cause: e })
    }
  })
})

// #1169（同じ検体かもしれない結果の取消を、対応の担当に見せる。リスクA）。実装より先に qa が足した。文は #1169 の【画面の設計】2節から写した。
describe('FS-9・HZ-572 一覧の「確かめ」の列：同じ検体かもしれない結果の取消の印と、次にすること（#1169）', () => {
  const doubt = (confirmedByPhysician: boolean): Json => ({ specimenDoubt: { confirmedByPhysician } })
  const completed: Json = { state: 'completed', completion: { occurredAt: '2026-12-16T02:20:00+00:00', method: 'phone', encounterId: null, recordedBy: nurseRef } }
  const withdrawn: Json = { state: 'withdrawn', withdrawal: { withdrawnAt: '2026-12-17T02:00:00+00:00', withdrawnBy: doctor, reason: '架空の理由' } }
  const WAITING = '検体の確かめ待ち（医師）'
  const UNDONE = '同じ検体かもしれない結果の取消あり'
  const ASK = '連絡の前に医師に確かめる'
  const RETELL = '伝え直しが要るか医師に確かめる'
  const CONFIRM = '取消の知らせを確かめる'
  const CHECK = '伝える前に検体を確かめる'
  const lines = [ASK, RETELL, CONFIRM, CHECK]
  const items = () => [
    row(p1, 'f-wait-open', doubt(false)),
    row(p1, 'f-wait-done', { ...completed, ...doubt(false) }),
    row(p1, 'f-seen-open', doubt(true)),
    row(p1b, 'f-seen-done', { ...completed, ...doubt(true) }),
    row(p1b, 'f-wait-gone', { ...withdrawn, ...doubt(false) }),
    row(p1b, 'f-seen-gone', { ...withdrawn, ...doubt(true) }),
    row(p3, 'f-suspect', { blockedCorrection: blocked({ reason: 'identity-changed', identitySuspect: true }), ...doubt(false) }),
    row(p3, 'f-calm'),
  ]

  it.each([
    ['看護師', nurse, [ASK, RETELL, ASK]],
    ['医事職員', clerk, [ASK, RETELL, ASK]],
    ['医師', physician, [CONFIRM, CONFIRM, CHECK]],
  ] as const)('%s：状態ごとの印と1行が、その行にだけ出る。医師が確かめた対応済み・取り下げは印だけ、疑いのない行は「印なし」', async (_role, session, [waitOpen, waitDone, seenOpen]) => {
    const calls = serve({ items: items(), notices: [] })
    await openList(session)
    await screen.findByRole('table')
    const expected: [string, string | null, string | null][] = [
      ['f-wait-open', WAITING, waitOpen],
      ['f-wait-done', WAITING, waitDone],
      ['f-seen-open', UNDONE, seenOpen],
      ['f-seen-done', UNDONE, null],
      ['f-wait-gone', WAITING, null],
      ['f-seen-gone', UNDONE, null],
      ['f-suspect', WAITING, null], // 「伝えない」と「伝えてよいか確かめる」を並べない
      ['f-calm', null, null],
    ]
    for (const [id, mark, line] of expected) {
      const text = rowWith(`${id} のメモ`).textContent
      expect([WAITING, UNDONE].filter((m) => text.includes(m)), `${id} の印`).toEqual(mark === null ? [] : [mark])
      expect(lines.filter((l) => text.includes(l)), `${id} の次の1行`).toEqual(line === null ? [] : [line])
      if (mark !== null && line !== null) expect(text.indexOf(line), `${id} の1行は印の下`).toBeGreaterThan(text.indexOf(mark))
    }
    const suspect = rowWith('f-suspect のメモ').textContent
    expect(suspect.indexOf('検体の取り違えの疑い')).toBeGreaterThanOrEqual(0)
    expect(suspect.indexOf(WAITING)).toBeGreaterThan(suspect.indexOf('検体の取り違えの疑い')) // 並びは取り違えの疑いの次
    expect(suspect.indexOf('取り込めていない訂正あり')).toBeGreaterThan(suspect.indexOf(WAITING))
    expect(rowWith('f-calm のメモ').textContent).toContain('印なし')
    expect(posts(calls)).toEqual([])
  })

  it('選んだ行の帯：先頭の印がこれのときは次の1行も続けて出し、取り違えの疑いが先頭のときと疑いのない行では出さない。帯にも記録する操作を置かない', async () => {
    const calls = serve({ items: items(), notices: [] })
    await openList(nurse)
    await screen.findByRole('table')
    for (const [id, mark, line] of [['f-wait-done', WAITING, RETELL], ['f-seen-open', UNDONE, ASK], ['f-suspect', '検体の取り違えの疑い', null], ['f-calm', null, null]] as const) {
      fireEvent.click(rowWith(`${id} のメモ`))
      const text = band().textContent
      if (mark !== null) expect(text, id).toContain(mark)
      else expect(text, id).not.toMatch(/検体/)
      expect(lines.filter((l) => text.includes(l)), id).toEqual(line === null ? [] : [line])
      expect(within(band()).getAllByRole('button').map((b) => b.textContent)).toEqual(['患者を開いて対応する'])
    }
    expect(posts(calls)).toEqual([])
  })

  it('見出しの「検体の確かめ待ち N件」は API の件数から出し（行から数えない）、0件なら出さない', async () => {
    let over: ListOver = { totalCount: 230, specimenDoubtCount: 4 }
    serve({ items: [], notices: [], list: () => json(listBody({ items: [row(p1, 'f-1', doubt(false))], ...over })) })
    await openList(nurse)
    await screen.findByRole('table')
    const main = screen.getByRole('main')
    expect(main.textContent).toMatch(/検体の確かめ待ち\s*4件/)
    over = { totalCount: 1, specimenDoubtCount: 0 }
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(() => expect(main.textContent).not.toMatch(/検体の確かめ待ち\s*\d+件/))
  })

  it('FS-11 行に specimenDoubt の項目がない応答は「対応待ちを読み込めませんでした」にし、「印なし」と出さない', async () => {
    const lacking = row(p1, 'f-1')
    delete lacking.specimenDoubt
    serve({ items: [], notices: [], list: () => json({ ...listBody({ items: [row(p3, 'f-2')] }), items: [row(p3, 'f-2'), lacking] }) })
    await openList(nurse)
    expect(await screen.findByText('対応待ちを読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください。')).toBeTruthy()
    expect(screen.queryByText('印なし')).toBeNull()
  })
})
