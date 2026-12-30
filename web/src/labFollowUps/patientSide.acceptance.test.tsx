// #1026（検査結果への対応の画面：患者を開いた側。診察画面の対応の欄・確認の窓の続き・医師の窓・LF2 の残り。リスクA）の受入テスト（画面）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者・架空の検査だけを使う。
// 設計：docs/specs/lab-result-followups.md の 13.4・13.6〜13.9・13.12（FS-1〜FS-3・FS-5・FS-7）、6.2〜6.7・7節。見本 design/mocks/lf-exam.html・lf-confirm.html・lf-reconfirm.html・lf-dialogs.html・lf-detail.html。
//
// 新しい部品の名前を推測しないよう、枠（Workspace）を通して確かめる（指示の並びだけ、既にある部品 LabFollowUpsScreen を直接描く）。
// 設計メモが決めていなくて推測した点（合わせ込みは、下の「画面の部品」の関数だけで済むようにした）：
// G1 対応の欄は、開いた報告（article「検査結果 採取 …」）の中の、「対応：」で始まる文。行の並べ方（要素の分け方）は問わず、文字で確かめる。
// G2 X・LR の報告に後から出す［対応を指示する］は、対応の種類とメモの段を持つ窓を開く（窓の見出しは問わない）。送る reviewId は、報告の詳細（links[].reviews[].reviewId）の最後の確認。
// G3 確認の窓の続きの段の「この受付（本日 09:55）で、いま説明した」は、名前に「この受付」を含むチェック。
// G4 説明した日・時刻の欄は、分けても1つでもよい（型が date・time・datetime-local の欄を探す）。
// G5 確認し直す窓の見出しは、見本（訂正された検査結果を確認済みにする）と今の実装（検査結果を確認済みにする）のどちらでもよい。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Workspace } from '../shell/Workspace'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import { LabFollowUpsScreen } from './LabFollowUpsScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

// ---------- 時計（日付をまたぐ時間帯に落ちないよう、時刻だけを止める。架空の「今日」は 2026-12-18 10:10 日本時間） ----------

const TODAY = '2026-12-18'
const clock = (hhmm: string) => vi.setSystemTime(new Date(`${TODAY}T${hhmm}:00+09:00`))
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  clock('10:10')
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

// ---------- 架空の患者（P1 と P2 は同じ読みで、生年月日と電話番号の違う別の患者。P3 は電話番号がない） ----------

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const nurseRef = { staffId: 'n-1', displayName: '架空 美咲' }
const clerkRef = { staffId: 'c-1', displayName: '架空 花子' }

const p1 = { patientId: 'p-1', patientNumber: '1026001', name: '試験 春子', nameKana: 'シケン ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', phone: '03-0000-7711', hasSameKana: true, hasActiveIdentityLink: false }
const p2 = { ...p1, patientId: 'p-2', patientNumber: '1026002', birthDate: '1961-07-02', age: 65, phone: '03-0000-8822' }
const p3 = { ...p1, patientId: 'p-3', patientNumber: '1026003', name: '試験 夏男', nameKana: 'シケン ナツオ', birthDate: '1970-05-08', age: 56, sex: 'male', phone: null as string | null, hasSameKana: false }
type Who = Omit<typeof p1, 'phone'> & { phone: string | null }
const patients: readonly Who[] = [p1, p2, p3]
const encounterOf = (w: Who) => w.patientId.replace('p-', 'e-')
const whoOf = (patientId: unknown) => patients.find((p) => p.patientId === patientId)!

const patientBody = (w: Who): Json => ({
  ...w,
  demographicsVersion: { versionId: `v-${w.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: clerkRef },
  postalCode: null,
  address: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: clerkRef,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})

// ---------- 対応の種類（7.0。開発の種の3つ。並びはサーバーの display_order の順） ----------

type Kind = { kindId: string; code: string; name: string; handling: string; assigneeRole: string }
const explainKind: Kind = { kindId: 'k-explain', code: 'explain_at_visit', name: '受診時に説明', handling: 'explain_at_visit', assigneeRole: 'physician' }
const phoneKind: Kind = { kindId: 'k-phone', code: 'phone', name: '電話で連絡', handling: 'contact', assigneeRole: 'nurse' }
const guideKind: Kind = { kindId: 'k-guide', code: 'visit_guidance', name: '受診の案内', handling: 'contact', assigneeRole: 'nurse' }
const allKinds = [explainKind, phoneKind, guideKind]

// ---------- 偽のサーバーの状態 ----------

type FollowUp = Json & { followUpId: string; patientId: string; reportId: string; state: string }

/** 7.1・7.2・7.4 の指示（LabResultsEndpoints.FollowUpReads.cs の FollowUpJson の項目）。 */
function followUp(followUpId: string, who: Who, reportId: string, kind: Kind = phoneKind, over: Json = {}): FollowUp {
  return {
    followUpId,
    patientId: who.patientId,
    reportId,
    linkNo: 1,
    reviewId: `rv-${reportId}-1`,
    ...kind,
    memo: `${followUpId} のメモ`,
    instructedBy: { ...doctor, roles: ['physician'] },
    instructedAt: '2026-12-16T06:05:00+00:00',
    collectedOn: '2026-12-15',
    sourceName: '架空検査センター',
    itemNames: 'HbA1c・空腹時血糖',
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
    hasCorrectionMark: false,
    hasBlockedCorrection: false,
    toldPatient: false,
    toldAt: null,
    toldMethod: null,
    actions: [],
    correctionValuesWithheld: false,
    correctionValues: null,
    ...over,
  }
}

/** reviewIds は、その報告の確認の履歴（古い順）。指示は、最後の確認に対して出す（6.2）。 */
type Report = { reportId: string; who: Who; collectedOn: string; state: 'pending' | 'pending-corrected' | 'reviewed'; hba1c: string; reviewIds: string[] }
const report = (reportId: string, who: Who, over: Partial<Report> = {}): Report => ({ reportId, who, collectedOn: '2026-12-15', state: 'reviewed', hba1c: '7.40', reviewIds: over.state === 'pending' ? [] : [`rv-${reportId}-1`], ...over })

type Call = { method: string; url: string; path: string; body: Json | null }
type World = {
  reports: Report[]
  followUps: FollowUp[]
  kinds: Kind[]
  notices: Json[]
  /** 受付の詳細（7.1 の encounters/{id}）の差し替え。 */
  encounter: Json
  /** 先に見る差し替え。undefined ならふつうに答える。 */
  on?: (method: string, path: string, body: Json) => Response | undefined | Promise<Response | undefined>
  /** 真なら、サーバーは書いて（記録は残って）、応答だけが失われる。 */
  lose?: (method: string, path: string) => boolean
}
const world = (over: Partial<World> = {}): World => ({ reports: [], followUps: [], kinds: [...allKinds], notices: [], encounter: {}, ...over })

const isOpen = (f: FollowUp) => f.state === 'pending' || f.state === 'unreached'
const resultIds = (r: Report) => [`res-${r.reportId}-a`, `res-${r.reportId}-f`]

const labSource = { sourceId: 'src-1', code: 'LABX', name: '架空検査センター' }
const labItems = (r: Report) =>
  [
    ['HBA1C', 'HbA1c', r.hba1c, '%', '4.6', '6.2', 'H', r.state === 'pending-corrected' ? 2 : 1],
    ['FPG', '空腹時血糖', '131', 'mg/dL', '70', '109', '', 1],
  ].map(([itemCode, itemName, valueText, unit, referenceLow, referenceHigh, labFlag, versionNumber], i) => ({
    itemCode, itemName, resultId: resultIds(r)[i], versionNumber, valueText, valueNumeric: Number(valueText), unit, referenceLow, referenceHigh, referenceText: null,
    referenceComparison: 'above', labFlag, correctionState: versionNumber === 2 ? 'corrected' : 'none', blockedCorrection: null,
  }))

/** 7.1 の応答（確認メモ 7.1 に followUps[] を足した形）。followUps は確認した医師が指示した順。 */
function tableBody(w: World, who: Who): Json {
  const mine = w.reports.filter((r) => r.who.patientId === who.patientId)
  return {
    patientId: who.patientId,
    pendingCount: mine.filter((r) => r.state !== 'reviewed').length,
    series: mine.length === 0 ? [] : labItems(mine[0]!).map((it) => ({ sourceId: labSource.sourceId, itemCode: it.itemCode, unit: it.unit, sourceName: labSource.name, itemName: it.itemName, valueKind: 'numeric', otherUnitSeries: null, points: mine.map((r) => ({ ...labItems(r).find((x) => x.itemCode === it.itemCode)!, reportId: r.reportId, collectedOn: r.collectedOn })) })),
    reports: mine.map((r) => ({
      reportId: r.reportId, accessionNo: `A-${r.reportId}`, collectedOn: r.collectedOn, reportedOn: r.collectedOn, source: labSource, itemNames: 'HbA1c・空腹時血糖',
      link: { linkNo: 1, method: 'auto', identityDiffer: false, differingFields: [], labOrderId: null, reviewer: doctor },
      reviewState: r.state, correctionState: r.state === 'pending-corrected' ? 'corrected' : 'none', blockedCorrection: null,
      lastReview: r.state === 'pending' ? null : { reviewedBy: doctor, reviewedAt: '2026-12-16T06:00:00+00:00' },
      hasUrgentFlag: false, hasAbnormalFlag: true, hasOutOfReference: true,
      followUps: w.followUps.filter((f) => f.reportId === r.reportId && f.linkUnlinked === null),
    })),
  }
}

/** 7.2（確認メモ）の報告の詳細（LabResultsEndpoints.Links.cs。確認の履歴に reviewId がある）。 */
function reportBody(r: Report): Json {
  return {
    patientId: r.who.patientId, reportId: r.reportId, accessionNo: `A-${r.reportId}`, collectedOn: r.collectedOn, reportedOn: r.collectedOn, source: labSource,
    reviewState: r.state, correctionState: r.state === 'pending-corrected' ? 'corrected' : 'none', blockedCorrections: [], orderedTests: [], items: labItems(r),
    links: [{
      linkNo: 1, patientId: r.who.patientId, method: 'auto', differingFields: [], reason: null, linkedBy: null, linkedAt: '2026-12-15T09:00:00+00:00', reviewer: doctor, unlink: null,
      reviews: r.reviewIds.map((reviewId, n) => ({ reviewId, reviewedBy: doctor, reviewedAt: `2026-12-16T06:0${n}:00+00:00`, byMe: true, items: resultIds(r).map((resultId, i) => ({ resultId, itemCode: ['HBA1C', 'FPG'][i], versionNumber: 1 })) })),
    }],
  }
}

function patientFollowUpsBody(w: World, who: Who): Json {
  const mine = w.followUps.filter((f) => f.patientId === who.patientId)
  const byReport = [...new Set(mine.map((f) => f.reportId))]
  return {
    patientId: who.patientId,
    openCount: mine.filter(isOpen).length,
    openExplainAtVisitCount: mine.filter((f) => isOpen(f) && f.handling === 'explain_at_visit').length,
    reports: byReport.map((id) => {
      const followUps = mine.filter((f) => f.reportId === id)
      const { collectedOn, sourceName, itemNames } = followUps[0]!
      return { reportId: id, collectedOn, sourceName, itemNames, followUps }
    }),
  }
}

/** 7.3 の一覧の行（患者を見分ける組。種類の名前は kindName）。 */
const listRow = (f: FollowUp): Json => ({ ...f, ...whoOf(f.patientId), phone: undefined, name: whoOf(f.patientId).name, kindName: f.name })

function serve(w: World): Call[] {
  const calls: Call[] = []
  let seq = 0
  /** 冪等キー：同じ requestId の要求は、同じ答えを 200 で返す（6節）。 */
  const done = new Map<unknown, Json>()
  const encounterBody = (id: string): Json => ({
    encounterId: id, patientId: id.replace('e-', 'p-'), serviceDate: TODAY, acceptedAt: `${TODAY}T00:55:00Z`, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination', ...w.encounter,
  })
  const write = (body: Json, run: () => Json): Response => {
    const before = done.get(body.requestId)
    if (before !== undefined) return json(before, 200)
    const answer = run()
    done.set(body.requestId, answer)
    return json(answer, 201)
  }
  const route = (method: string, path: string, body: Json, q: URLSearchParams): Response => {
    if (method === 'GET') {
      if (path === '/api/encounters') {
        return json({
          serviceDate: TODAY, serverNow: `${TODAY}T01:10:00Z`,
          items: patients.map((p) => ({ ...p, phone: undefined, ...encounterBody(encounterOf(p)), status: 'in_examination', billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false } })),
        })
      }
      const enc = /^\/api\/encounters\/(e-\d)(\/records)?$/.exec(path)
      if (enc !== null) return enc[2] === undefined ? json(encounterBody(enc[1]!)) : json({ encounterId: enc[1], patientId: enc[1]!.replace('e-', 'p-'), finalizedVersions: [], myDrafts: [], otherDrafts: [] })
      const pat = /^\/api\/patients\/(p-\d)(?:\/(lab-results|lab-followups)(?:\/([^/]+))?)?$/.exec(path)
      if (pat !== null) {
        const who = whoOf(pat[1])
        if (pat[2] === undefined) return json(patientBody(who))
        if (pat[2] === 'lab-results') return json(tableBody(w, who))
        if (pat[3] === undefined) return json(patientFollowUpsBody(w, who))
        const f = w.followUps.find((x) => x.followUpId === pat[3] && x.patientId === who.patientId)
        return f === undefined ? problem(404, 'not-found') : json(f)
      }
      const rep = /^\/api\/lab-reports\/([^/]+)$/.exec(path)
      const r = w.reports.find((x) => x.reportId === rep?.[1])
      if (r !== undefined) return json(reportBody(r))
      if (path === '/api/lab-followup-kinds') return json({ items: w.kinds })
      if (path === '/api/lab-followups/count') return json({ role: w.followUps.filter(isOpen).length, instructed: 0, all: 0, correctionMarks: 0, blockedCorrections: 0, unlinkNotices: w.notices.length })
      if (path === '/api/lab-followups') {
        const closed = q.get('include') === 'closed'
        const items = w.followUps.filter((f) => isOpen(f) !== closed).map(listRow)
        const notices = closed ? [] : w.notices
        return json({ totalCount: items.length, correctionMarkCount: 0, blockedCorrectionCount: 0, specimenDoubtCount: 0, unlinkNoticeCount: notices.length, items, unlinkNotices: notices })
      }
      if (path === '/api/lab-reviews/pending/count') return json({ mine: 0, all: 0, reviewerInactive: 0, unlinkNotices: 0, blockedCorrectionNotices: 0 })
      if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      return problem(404, 'not-found')
    }
    const now = new Date().toISOString()
    const reportWrite = /^\/api\/lab-reports\/([^/]+)\/(reviews|follow-ups)$/.exec(path)
    if (method === 'POST' && reportWrite !== null) {
      const r = w.reports.find((x) => x.reportId === reportWrite[1])!
      if (r.who.patientId !== body.patientId) return problem(409, 'lab-result-context-mismatch')
      if (reportWrite[2] === 'reviews')
        return write(body, () => {
          r.state = 'reviewed'
          r.reviewIds.push(`rv-${r.reportId}-${r.reviewIds.length + 1}`)
          return { reviewId: r.reviewIds.at(-1), reviewedBy: 'd-1', reviewedAt: now }
        })
      return write(body, () => {
        const kind = w.kinds.find((k) => k.kindId === body.kindId)!
        // 日時が null なら、本物と同じくサーバーの時刻で残す（設計メモ 6.2）
        const completion = body.completeAtVisit === true ? { occurredAt: body.occurredAt ?? now,method: 'explained_at_visit', encounterId: body.encounterId } : null
        const f = followUp(`f-new${++seq}`, r.who, r.reportId, kind, { memo: body.memo ?? null, instructedAt: now, completion, state: completion === null ? 'pending' : 'completed' })
        w.followUps.push(f)
        return { followUpId: f.followUpId, patientId: f.patientId, state: f.state, instructedBy: 'd-1', instructedAt: now, completion }
      })
    }
    const own = /^\/api\/lab-followups\/([^/]+)\/(actions|withdrawal|unlink-acks|correction-acks)$/.exec(path)
    const f = w.followUps.find((x) => x.followUpId === own?.[1])
    if (method === 'POST' && own !== null) {
      if (f !== undefined && f.patientId !== body.patientId) return problem(409, 'lab-result-context-mismatch')
      return write(body, () => {
        if (own[2] === 'actions' && f !== undefined) {
          if (body.entryKind === 'completion') Object.assign(f, { state: 'completed', completion: { occurredAt: body.occurredAt, method: body.method } })
          if (body.entryKind === 'attempt') f.attemptCount = Number(f.attemptCount) + 1
          f.actions = [...(f.actions as Json[]), { actionId: `a-${++seq}`, entryKind: body.entryKind, occurredAt: body.occurredAt, method: body.method, result: body.result ?? null, note: body.note ?? null, recordedBy: doctor, recordedAt: now, retraction: null }]
          return { actionId: `a-${seq}`, followUpId: f.followUpId, state: f.state, attemptCount: f.attemptCount }
        }
        if (own[2] === 'withdrawal' && f !== undefined) {
          Object.assign(f, { state: 'withdrawn', withdrawal: { withdrawnAt: now, withdrawnBy: doctor, reason: body.reason } })
          return { followUpId: f.followUpId, state: 'withdrawn' }
        }
        w.notices = w.notices.filter((n) => n.followUpId !== own[1])
        if (f !== undefined) f.unlinkAcked = { ackedAt: now, ackedBy: nurseRef, note: body.note ?? null }
        return { followUpId: own[1], ackedBy: 'this-request' }
      })
    }
    return problem(404, 'not-found')
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const [path = '', q = ''] = url.split('?')
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null
      calls.push({ method, url, path, body })
      const answer = (await w.on?.(method, path, body ?? {})) ?? route(method, path, body ?? {}, new URLSearchParams(q))
      return w.lose?.(method, path) === true ? networkDown() : answer
    }),
  )
  return calls
}

const posts = (calls: Call[], end = '') => calls.filter((c) => c.method === 'POST' && c.path.endsWith(end))

// ---------- 職員 ----------

const nurse: Session = {
  userId: 'dev-nurse',
  displayName: '架空 美咲',
  roles: ['nurse'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.history.read', 'record.history.read.view', 'lab_result.respond', 'lab_result.respond.view'],
  idleTimeoutSeconds: 600,
}
const physician: Session = {
  ...nurse,
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: [...nurse.permissions, 'record.physician.write', 'record.physician.write.view', 'lab_result.confirm', 'lab_result.confirm.view'],
}
const clerk: Session = { ...nurse, userId: 'dev-clerk', displayName: '架空 花子', roles: ['clerk'], permissions: ['patient.basic.read', 'lab_result.respond', 'lab_result.respond.view'] }

// ---------- 画面の部品（推測の合わせ込みはここ） ----------

function show(session: Session) {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}
const settle = (ms = 40) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })
const flat = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
const go = (name: string | RegExp) => fireEvent.click(within(nav()).getByRole('button', { name }))
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const labTab = () => screen.getByRole('tab', { name: /^検査結果/ })
const slash = (d: string) => d.replaceAll('-', '/')
const article = (collectedOn = '2026-12-15') => screen.findByRole('article', { name: `検査結果 採取 ${slash(collectedOn)}` })
/** 開いた報告（対応の欄を含む）の文字が、その形になるまで待つ。 */
const reportShows = async (pattern: RegExp, collectedOn?: string) => {
  await waitFor(async () => expect(flat(await article(collectedOn))).toMatch(pattern))
  return article(collectedOn)
}
const notOnBody = async (when: string) => {
  await settle()
  expect(document.activeElement === null || document.activeElement === document.body, `${when}：フォーカスがページの外（body）に落ちた`).toBe(false)
}

/** 受付一覧から、その患者の受付の診察画面を開く。 */
async function openExam(who: Who) {
  go('受付一覧')
  fireEvent.click(await screen.findByRole('row', { name: new RegExp(who.patientNumber) }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  await waitFor(() => expect(flat(screen.getByRole('heading', { name: /診察　対象：患者ID/ }))).toContain(who.patientNumber))
}
/** X：診察画面の参照の面の［検査結果］を開く。 */
async function openX(who: Who) {
  await openExam(who)
  fireEvent.click(labTab())
}
/** LR：診察画面から、同じ患者の検査結果の画面へ移る。 */
async function openLr(who: Who) {
  await openExam(who)
  go('検査結果')
  await screen.findByRole('heading', { name: /^検査結果\s*対象：患者ID/ })
}
const places = [
  ['X（診察画面の検査結果のタブ）', openX],
  ['LR（検査結果の画面）', openLr],
] as const

/** 一覧（LF1）の行から LF2 を開く。 */
async function openLf2(followUpId: string) {
  go(/^対応待ち/)
  const memo = await screen.findByText(new RegExp(`${followUpId} のメモ`))
  fireEvent.click(memo.closest('tr')!)
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '患者を開いて対応する' }))
  await screen.findByRole('heading', { name: /^結果への対応\s*対象：患者ID/ })
  await screen.findAllByText(new RegExp(`${followUpId} のメモ`))
}
const lf2 = () => screen.getByRole('group', { name: '結果への対応' })

const dialogNow = () => screen.getByRole('dialog')
const button = (root: HTMLElement, name: string | RegExp) => within(root).getByRole('button', { name }) as HTMLButtonElement
const kindBox = (root: HTMLElement) => within(root).getByRole('combobox', { name: /対応の種類/ }) as HTMLSelectElement
const memoBox = (root: HTMLElement) => within(root).getByRole('textbox', { name: /メモ/ }) as HTMLTextAreaElement
const dateBoxes = (root: HTMLElement) => [...root.querySelectorAll<HTMLInputElement>('input[type="date"], input[type="time"], input[type="datetime-local"]')]

/** その採取日の報告を開く（もう開いていればそのまま）。 */
async function openReport(collectedOn: string) {
  await settle()
  if (screen.queryByRole('article', { name: `検査結果 採取 ${slash(collectedOn)}` }) === null) fireEvent.click((await screen.findAllByRole('button', { name: new RegExp(slash(collectedOn)) }))[0]!)
  return article(collectedOn)
}
/** 確認済みの報告の［対応を指示する］の窓を開く（後から指示する。種類が読めるまで待つ）。 */
async function openLater(collectedOn = '2026-12-15') {
  fireEvent.click(await within(await article(collectedOn)).findByRole('button', { name: '対応を指示する' }))
  const dialog = await screen.findByRole('dialog')
  await waitFor(() => expect(kindBox(dialog).options.length).toBeGreaterThan(1))
  return dialog
}
/** 指示の段を持つ窓（続きの段・後から指示する窓）を、送らずに閉じる。 */
async function leaveInstruct() {
  fireEvent.click(button(dialogNow(), /^(対応を指示せずに閉じる|やめる)$/))
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
}

/** ［確認済みにする］を押し、確認が済んだ続きの段まで進む。 */
async function confirmToNext(collectedOn = '2026-12-15') {
  fireEvent.click(button(await article(collectedOn), '確認済みにする'))
  const first = await screen.findByRole('dialog')
  fireEvent.click(button(first, '確認済みにする'))
  await screen.findByRole('dialog', { name: '検査結果を確認済みにしました' })
  await settle() // 種類の一覧を、続きの段になってから読む作りでも、読み終えてから操作する
  return screen.findByRole('dialog', { name: '検査結果を確認済みにしました' })
}
/** ［受診時に説明したと記録する］の窓を X から開く。 */
async function openExplain(collectedOn?: string) {
  const opener = await within(await article(collectedOn)).findByRole('button', { name: '受診時に説明したと記録する' })
  opener.focus()
  fireEvent.click(opener)
  return screen.findByRole('dialog', { name: '受診時に説明したと記録する' })
}
/** LF2 で［指示を取り下げる］の窓を開く。 */
async function openWithdraw(followUpId = 'f-1') {
  await openLf2(followUpId)
  fireEvent.click(button(lf2(), '指示を取り下げる'))
  return screen.findByRole('dialog', { name: '指示を取り下げる' })
}
const reasonBox = (root: HTMLElement) => within(root).getByRole('textbox', { name: /取り下げる理由/ }) as HTMLTextAreaElement

const networkDown = () => Promise.reject(new TypeError('network'))

// ======================================================================

describe('REQ-605・HZ-575 対応の欄（13.7 の3・4）', () => {
  it.each(places)('%s：確認済みで指示のない報告に「対応：対応の指示なし」と、医師に［対応を指示する］が出る。未確認の報告には対応の欄を出さない', async (_place, open) => {
    serve(world({ reports: [report('r-1', p1)] }))
    show(physician)
    await open(p1)
    const shown = await reportShows(/対応：\s*対応の指示なし/)
    expect(button(shown, '対応を指示する')).toBeTruthy()
    cleanup()
    serve(world({ reports: [report('r-1', p1, { state: 'pending' })] }))
    show(physician)
    await open(p1)
    const pending = await article()
    await settle()
    expect(button(pending, '確認済みにする')).toBeTruthy()
    expect(flat(pending)).not.toMatch(/対応：/)
    expect(within(pending).queryByRole('button', { name: '対応を指示する' })).toBeNull()
  })

  it('医師でない職種（看護師。LR）には「対応：対応の指示なし」を文字だけで出し、［対応を指示する］を出さない', async () => {
    serve(world({ reports: [report('r-1', p1)], followUps: [followUp('f-9', p1, 'r-9')] }))
    show(nurse)
    await openLf2('f-9')
    go('検査結果')
    const shown = await reportShows(/対応：\s*対応の指示なし/)
    expect(within(shown).queryByRole('button', { name: '対応を指示する' })).toBeNull()
  })

  it.each(places)('%s：指示ごとに種類・状態・指示した医師と日時・メモを出す。3件までで、超えた分は「ほか N件」。指示があれば「対応の指示なし」と言わない', async (_place, open) => {
    serve(
      world({
        reports: [report('r-1', p1)],
        followUps: [
          followUp('f-1', p1, 'r-1', phoneKind),
          followUp('f-2', p1, 'r-1', guideKind, { state: 'unreached', attemptCount: 2 }),
          followUp('f-3', p1, 'r-1', explainKind, { state: 'completed', completion: { occurredAt: '2026-12-17T01:00:00+00:00', method: 'explained_at_visit' } }),
          followUp('f-4', p1, 'r-1', guideKind, { state: 'withdrawn' }),
        ],
      }),
    )
    show(physician)
    await open(p1)
    const text = flat(await reportShows(/f-3 のメモ/))
    expect(text).toMatch(/電話で連絡.{0,12}対応待ち.{0,12}架空 一郎\s*12\/16 15:05.{0,8}f-1 のメモ/)
    expect(text).toMatch(/受診の案内.{0,12}連絡がつかず残す.{0,40}f-2 のメモ/)
    expect(text).toMatch(/受診時に説明.{0,12}対応済み.{0,40}f-3 のメモ/)
    expect(text).toMatch(/ほか\s*1件/)
    expect(text).not.toContain('f-4 のメモ')
    expect(text).not.toContain('対応の指示なし')
  })

  it.each(places)('%s：HZ-570 開いた報告の指示だけを出し、報告を切り替えると入れ替わる（別の報告の指示を混ぜない）', async (_place, open) => {
    const old = report('r-2', p1, { collectedOn: '2026-11-10' })
    serve(world({ reports: [report('r-1', p1), old], followUps: [followUp('f-1', p1, 'r-1'), followUp('f-2', p1, 'r-2', guideKind)] }))
    show(physician)
    await open(p1)
    const first = flat(await reportShows(/f-1 のメモ/))
    expect(first).toContain('f-1 のメモ')
    expect(first).not.toContain('f-2 のメモ')
    fireEvent.click(screen.getAllByRole('button', { name: /2026\/11\/10|11\/10/ })[0]!)
    const second = flat(await reportShows(/f-2 のメモ/, old.collectedOn))
    expect(second).toContain('f-2 のメモ')
    expect(second).not.toContain('f-1 のメモ')
  })
})

describe('REQ-605・HZ-575 診察画面の件数（13.7 の5）', () => {
  it('検査結果のタブを開く前から、タブの名前に「検査結果（未確認 0・受診時に説明 1）」が出る。タブの先頭の行に「受診時に説明する結果：1件」とその採取日。見出しの行と帯2には出さない', async () => {
    serve(world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1', explainKind)] }))
    show(physician)
    await openExam(p1)
    expect(await screen.findByRole('tab', { name: '検査結果（未確認 0・受診時に説明 1）' })).toBeTruthy()
    fireEvent.click(labTab())
    const line = await screen.findByText(/受診時に説明する結果：\s*1件/)
    expect(flat(line.closest('p, div, li'))).toMatch(/12\/15/)
    expect(flat(screen.getByRole('heading', { name: /診察　対象：患者ID/ }))).not.toMatch(/受診時に説明/)
    expect(flat(banner())).not.toMatch(/受診時に説明/)
  })

  it('0件なら、タブの名前にも中にも「受診時に説明」の件数を出さない（電話で連絡の指示は数えない）', async () => {
    serve(world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1', phoneKind)] }))
    show(physician)
    await openX(p1)
    await article()
    await settle()
    expect(labTab().textContent).not.toMatch(/受診時に説明/)
    expect(screen.queryByText(/受診時に説明する結果/)).toBeNull()
  })

  it.each([
    ['読めない（500）', () => json({}, 500)],
    ['応答の患者が、開いている患者と違う（FS-1）', () => json({ patientId: 'p-2', openCount: 9, openExplainAtVisitCount: 9, reports: [] })],
  ])('%s：件数は「（件数を読み込めません）」で、0件や別の患者の件数に見せない', async (_name, answer) => {
    serve(world({ reports: [report('r-1', p1)], on: (m, path) => (m === 'GET' && path === '/api/patients/p-1/lab-followups' ? answer() : undefined) }))
    show(physician)
    await openExam(p1)
    await waitFor(() => expect(labTab().textContent).toContain('件数を読み込めません'))
    expect(labTab().textContent).not.toMatch(/受診時に説明 9/)
  })
})

describe('HZ-571・HZ-101 ［受診時に説明したと記録する］を出す条件（13.7 の3。6.4 の3）', () => {
  const at = '受診時に説明したと記録するのは、診察画面の今日の受付からです。'
  const explain = () => world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1', explainKind)] })

  it('X から開いて、今日の取消でない受付で、開いている「受診時に説明」なら出る', async () => {
    serve(explain())
    show(physician)
    await openX(p1)
    expect(await within(await article()).findByRole('button', { name: '受診時に説明したと記録する' })).toBeTruthy()
  })

  it('LR から開いたときは出さず、診察画面の今日の受付から記録すると文で書く', async () => {
    serve(explain())
    show(physician)
    await openLr(p1)
    const shown = await article()
    await waitFor(() => expect(flat(shown)).toContain(at))
    expect(within(shown).queryByRole('button', { name: '受診時に説明したと記録する' })).toBeNull()
  })

  it.each([
    ['別の日の受付', { serviceDate: '2026-12-17', acceptedAt: '2026-12-17T00:55:00Z' }],
    ['取消された受付', { status: 'cancelled' }],
  ])('%s では出さず、文で書く', async (_name, encounter) => {
    serve({ ...explain(), encounter })
    show(physician)
    await openX(p1)
    const shown = await article()
    await waitFor(() => expect(flat(shown)).toContain(at))
    expect(within(shown).queryByRole('button', { name: '受診時に説明したと記録する' })).toBeNull()
  })

  it.each([
    ['扱いが連絡（電話で連絡）', phoneKind, 'pending'],
    ['対応済み', explainKind, 'completed'],
    ['取り下げ', explainKind, 'withdrawn'],
  ])('%s の指示には出さない', async (_name, kind, state) => {
    serve(world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1', kind, { state })] }))
    show(physician)
    await openX(p1)
    const shown = await article()
    await waitFor(() => expect(flat(shown)).toContain('f-1 のメモ')) // 対応の欄が出たうえで、ボタンがない
    expect(within(shown).queryByRole('button', { name: '受診時に説明したと記録する' })).toBeNull()
  })
})

describe('HZ-570・HZ-571 受診時に説明したと記録する窓（13.8。lf-dialogs.html の2）', () => {
  const setup = async (over: Partial<World> = {}) => {
    const w = world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1', explainKind)], ...over })
    const calls = serve(w)
    show(physician)
    await openX(p1)
    return { w, calls, dialog: await openExplain() }
  }

  it('患者の識別・受付の時刻と診療科・指示の中身・診察の記録は別と書いた文が出て、最初のフォーカスは［やめる］。出しただけでは送らず、Esc で閉じて元のボタンに戻る', async () => {
    const { calls, dialog } = await setup()
    const text = flat(dialog)
    for (const x of [p1.name, p1.nameKana, p1.patientNumber, '1958/03/14', '68', '09:55', '内科', 'f-1 のメモ', '診察の記録（SOAP）への書き込みは、別に行います。', '誤記の印で戻せます。']) expect(text, x).toContain(x)
    expect(document.activeElement).toBe(button(dialog, 'やめる'))
    fireEvent.keyDown(dialog, { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls)).toEqual([])
    expect(document.activeElement).toBe(button(await article(), '受診時に説明したと記録する'))
  })

  it('記録すると、開いている患者・この受付・この指示で completion を1回だけ送り、欄が対応済みになり、件数が消え、フォーカスが残る。診察の記録には何も書かない', async () => {
    const { calls, dialog } = await setup()
    fireEvent.change(memoBox(dialog), { target: { value: '数値の意味を説明した' } })
    const send = button(dialog, '説明したと記録する')
    fireEvent.click(send)
    fireEvent.click(send)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const sent = posts(calls)
    expect(sent.map((c) => c.path)).toEqual(['/api/lab-followups/f-1/actions'])
    expect(sent[0]!.body).toMatchObject({ requestId: expect.any(String), patientId: 'p-1', entryKind: 'completion', method: 'explained_at_visit', encounterId: 'e-1', note: '数値の意味を説明した' })
    expect(new Date(String(sent[0]!.body?.occurredAt)).toISOString()).toBe('2026-12-18T01:10:00.000Z')
    expect(calls.filter((c) => c.method === 'PUT' || c.path.startsWith('/api/records'))).toEqual([])
    expect(await screen.findByText(/説明したと記録しました（10:10）/)).toBeTruthy()
    await waitFor(async () => expect(flat(await article())).toMatch(/受診時に説明.{0,12}対応済み/))
    await waitFor(() => expect(labTab().textContent).not.toMatch(/受診時に説明/))
    await notOnBody('説明したと記録した後（FS-7）')
  })

  it('PR #940 のコード R4：日時の初期値は、画面を開いた時刻でなく窓を開いた時刻', async () => {
    const calls = serve(world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1', explainKind)] }))
    show(physician)
    await openX(p1)
    await article()
    clock('10:42')
    const dialog = await openExplain()
    fireEvent.click(button(dialog, '説明したと記録する'))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    expect(new Date(String(posts(calls)[0]!.body?.occurredAt)).toISOString()).toBe('2026-12-18T01:42:00.000Z')
  })

  it('日時が空の間は送らず、理由を文字で出す', async () => {
    const { calls, dialog } = await setup()
    const boxes = dateBoxes(dialog)
    expect(boxes.length, '説明した日時の欄').toBeGreaterThan(0)
    fireEvent.change(boxes[0]!, { target: { value: '' } })
    fireEvent.click(button(dialog, '説明したと記録する'))
    await settle()
    expect(posts(calls)).toEqual([])
    expect(flat(dialog)).toMatch(/日.{0,6}入れてください/)
  })

  it.each([
    ['別の患者', 409, 'lab-result-context-mismatch', '画面の患者と、この指示の患者が違います。記録していません。患者を開き直してください。'],
    ['取消された受付', 409, 'encounter-cancelled', '取消された受付です'],
    ['今日でない受付', 409, 'encounter-not-today', '今日の受付ではありません'],
    ['結び付けの取消', 409, 'lab-followup-stopped', 'この結果の結び付けが変わりました。記録していません。読み直してください。'],
    ['権限なし', 403, 'forbidden', 'この操作の権限がありません。必要なら管理者に頼んでください。'],
    ['取り違えの疑い', 409, 'lab-followup-identity-suspect', '検体の取り違えの疑いが消えるまで、対応済みにできません。'],
    ['医師の確認待ち', 409, 'lab-report-not-reviewed', '医師が訂正後の値を確認し直すまで、対応済みにできません。'],
  ])('失敗 %s（%i %s）：窓の中に理由を出し、記録したと言わない', async (_name, status, type, text) => {
    const { calls, dialog } = await setup({ on: (m, path) => (m === 'POST' && path.endsWith('/actions') ? problem(status, type) : undefined) })
    fireEvent.click(button(dialog, '説明したと記録する'))
    await waitFor(() => expect(flat(dialogNow())).toContain(text))
    expect(document.body.textContent).not.toMatch(/記録しました/)
    expect(posts(calls)).toHaveLength(1)
  })

  it('途中で通信が切れたら、入力を残し、送り直しは同じ requestId・同じ中身で送る（二重の記録にしない）', async () => {
    let down = true
    const { calls, dialog } = await setup({ on: (m, path) => (down && m === 'POST' && path.endsWith('/actions') ? networkDown() : undefined) })
    fireEvent.change(memoBox(dialog), { target: { value: '架空の説明' } })
    fireEvent.click(button(dialog, '説明したと記録する'))
    expect(await within(dialogNow()).findByRole('alert')).toBeTruthy()
    expect(document.body.textContent).not.toMatch(/記録しました/)
    expect(memoBox(dialogNow()).value).toBe('架空の説明')
    down = false
    fireEvent.click(button(dialogNow(), '説明したと記録する'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls)).toHaveLength(2)
    expect(posts(calls)[1]!.body).toEqual(posts(calls)[0]!.body)
  })
})

describe('REQ-605・HZ-575・HZ-570 確認の窓の続き（13.7 の1・2。lf-confirm.html）', () => {
  const pending = (over: Partial<World> = {}) => world({ reports: [report('r-1', p1, { state: 'pending' })], ...over })

  it.each(places)('%s：確認が済むと同じ窓が続きの段に変わり、フォーカスは見出し。患者の識別が残り、種類はサーバーの並びのままで既定を置かない。選ぶまで［指示する］を押せない', async (_place, open) => {
    const calls = serve(pending({ kinds: [guideKind, explainKind, phoneKind] }))
    show(physician)
    await open(p1)
    const dialog = await confirmToNext()
    expect(screen.getAllByRole('dialog')).toHaveLength(1)
    await waitFor(() => expect(document.activeElement).toBe(within(dialog).getByRole('heading', { name: '検査結果を確認済みにしました' })))
    const text = flat(dialog)
    for (const x of [p1.name, p1.patientNumber, '1958/03/14', '12/18 10:10', '架空 一郎', '未確認の結果の一覧から消えました。', '続けて対応を指示する']) expect(text, x).toContain(x)
    expect([...kindBox(dialog).options].map((o) => o.text)).toEqual(['選んでください', '受診の案内', '受診時に説明', '電話で連絡'])
    expect(kindBox(dialog).selectedOptions[0]!.text).toBe('選んでください')
    expect(button(dialog, '指示する').disabled).toBe(true)
    expect(button(dialog, '対応を指示せずに閉じる').disabled).toBe(false)
    expect(posts(calls).map((c) => c.path)).toEqual(['/api/lab-reports/r-1/reviews'])
  })

  it.each(places)('%s：［指示する］は、この患者・この報告・いま済んだ確認・窓に出した値で1回だけ送り、窓を閉じて対応の欄に出す。フォーカスは対応の欄', async (_place, open) => {
    const calls = serve(pending())
    show(physician)
    await open(p1)
    const dialog = await confirmToNext()
    fireEvent.change(kindBox(dialog), { target: { value: 'k-phone' } })
    fireEvent.change(memoBox(dialog), { target: { value: '予約の前倒しを相談' } })
    const send = button(dialog, '指示する')
    fireEvent.click(send)
    fireEvent.click(send)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const sent = posts(calls, '/follow-ups')
    expect(sent.map((c) => c.path)).toEqual(['/api/lab-reports/r-1/follow-ups'])
    expect(sent[0]!.body).toMatchObject({ requestId: expect.any(String), patientId: 'p-1', linkNo: 1, reviewId: 'rv-r-1-1', resultIds: ['res-r-1-a', 'res-r-1-f'], kindId: 'k-phone', memo: '予約の前倒しを相談', completeAtVisit: false })
    // 受診時に説明でない指示に、説明した日時・記録のメモを入れない（入れると 400）
    expect(sent[0]!.body?.occurredAt ?? null).toBeNull()
    expect(sent[0]!.body?.note ?? null).toBeNull()
    await waitFor(async () => expect(flat(await article())).toMatch(/電話で連絡.{0,12}対応待ち.{0,40}予約の前倒しを相談/))
    await notOnBody('指示した後')
    const shown = await article()
    expect(shown.contains(document.activeElement) && flat(document.activeElement), 'フォーカスが対応の欄にない').toMatch(/対応：/)
  })

  it('HZ-575 ［対応を指示せずに閉じる］は何も指示せず、報告に「対応：対応の指示なし」が出て、フォーカスが残る。後から［対応を指示する］で、その確認（訂正の後の、最後の確認）に対して指示できる', async () => {
    const calls = serve(world({ reports: [report('r-1', p1, { state: 'pending-corrected' })] }))
    show(physician)
    await openX(p1)
    fireEvent.click(button(await confirmToNext(), '対応を指示せずに閉じる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls, '/follow-ups')).toEqual([])
    await waitFor(async () => expect(flat(await article())).toMatch(/対応：\s*対応の指示なし/))
    await notOnBody('対応を指示せずに閉じた後')

    fireEvent.click(button(await article(), '対応を指示する'))
    const later = await screen.findByRole('dialog')
    expect(flat(later)).toContain(p1.patientNumber)
    await waitFor(() => expect(kindBox(later).options.length).toBe(4))
    fireEvent.change(kindBox(later), { target: { value: 'k-guide' } })
    fireEvent.click(button(later, '指示する'))
    await waitFor(() => expect(posts(calls, '/follow-ups')).toHaveLength(1))
    expect(posts(calls, '/follow-ups')[0]!.body).toMatchObject({ patientId: 'p-1', linkNo: 1, reviewId: 'rv-r-1-2', resultIds: ['res-r-1-a', 'res-r-1-f'], kindId: 'k-guide', memo: null })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await notOnBody('後から指示した後')
  })

  it('X で「受診時に説明」を選ぶと「この受付（本日 09:55）で、いま説明した」が出て、入れると［説明したと記録する］になり、指示と完了を1つの要求で送る。種類を変えるとチェックは消え、完了として送らない', async () => {
    const calls = serve(pending())
    show(physician)
    await openX(p1)
    const dialog = await confirmToNext()
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
    fireEvent.change(kindBox(dialog), { target: { value: 'k-explain' } })
    const now = within(dialog).getByRole('checkbox', { name: /この受付.*09:55.*説明した/ }) as HTMLInputElement
    expect(now.checked).toBe(false)
    expect(button(dialog, '指示する').disabled).toBe(false)
    fireEvent.click(now)
    expect(within(dialog).queryByRole('button', { name: '指示する' })).toBeNull()
    expect(button(dialog, '説明したと記録する').disabled).toBe(false)
    // 種類を変えたら、受診時に説明の完了にしない
    fireEvent.change(kindBox(dialog), { target: { value: 'k-phone' } })
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
    expect(within(dialog).queryByRole('button', { name: '説明したと記録する' })).toBeNull()
    fireEvent.change(kindBox(dialog), { target: { value: 'k-explain' } })
    const again = within(dialog).getByRole('checkbox', { name: /この受付/ }) as HTMLInputElement
    if (!again.checked) fireEvent.click(again)
    fireEvent.click(button(dialog, '説明したと記録する'))
    await waitFor(() => expect(posts(calls, '/follow-ups')).toHaveLength(1))
    const body = posts(calls, '/follow-ups')[0]!.body!
    expect(body).toMatchObject({ patientId: 'p-1', reviewId: 'rv-r-1-1', kindId: 'k-explain', completeAtVisit: true, encounterId: 'e-1' })
    // 「いま」の日時は端末の時刻を送らず、項目を null で送ってサーバーの時刻で残す（設計メモ 6.2）。端末の時計が進んでいると「今より後」と断られ、
    // この段には日時の欄がなく直せないため（PR #1090 のコード M1）。省略（undefined）や空の文字でなく、null そのものを確かめる
    expect(body).toHaveProperty('occurredAt', null)
    expect(posts(calls, '/actions')).toEqual([])
    await waitFor(async () => expect(flat(await article())).toMatch(/受診時に説明.{0,12}対応済み/))
  })

  it.each([
    ['LR から', openLr, {}],
    ['別の日の受付の診察画面から', openX, { serviceDate: '2026-12-17', acceptedAt: '2026-12-17T00:55:00Z' }],
  ] as const)('%s確認したときは「この受付で、いま説明した」のチェックを出さない（指示だけできる）', async (_name, open, encounter) => {
    serve(pending({ encounter }))
    show(physician)
    await open(p1)
    const dialog = await confirmToNext()
    fireEvent.change(kindBox(dialog), { target: { value: 'k-explain' } })
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
    expect(button(dialog, '指示する').disabled).toBe(false)
  })

  it('種類が1件もなければ、登録がないと書いて［指示する］を押せない。［対応を指示せずに閉じる］で閉じられる', async () => {
    serve(pending({ kinds: [] }))
    show(physician)
    await openX(p1)
    const dialog = await confirmToNext()
    expect(await within(dialog).findByText(/対応の種類が登録されていないため、対応を指示できません。管理者に登録を頼んでください。/)).toBeTruthy()
    expect(button(dialog, '指示する').disabled).toBe(true)
    fireEvent.click(button(dialog, '対応を指示せずに閉じる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
  })

  it('UI-5-6 送信中は「指示しています…」で押せず、窓は閉じない。フォーカスは窓の中', async () => {
    let finish = (): void => undefined
    const calls = serve(pending({ on: async (m, path) => (m === 'POST' && path.endsWith('/follow-ups') ? new Promise<undefined>((r) => { finish = () => r(undefined) }) : undefined) }))
    show(physician)
    await openX(p1)
    const dialog = await confirmToNext()
    fireEvent.change(kindBox(dialog), { target: { value: 'k-phone' } })
    fireEvent.click(button(dialog, '指示する'))
    const busy = await within(dialog).findByRole('button', { name: '指示しています…' })
    fireEvent.click(busy)
    fireEvent.keyDown(dialog, { key: 'Escape' })
    await settle()
    expect(dialogNow().contains(document.activeElement)).toBe(true)
    expect(posts(calls, '/follow-ups')).toHaveLength(1)
    await act(async () => finish())
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls, '/follow-ups')).toHaveLength(1)
  })

  it.each([
    ['窓を開いた後の訂正', 409, 'lab-report-changed-since-view', /結果が訂正されました。最新の内容で確かめ直してください/, '読み直す'],
    ['同じ種類の開いた指示', 409, 'lab-followup-already-open', /同じ種類の対応が、すでに指示されています。/, /開く/],
    ['別の患者', 409, 'lab-result-context-mismatch', /画面の患者と.*患者が違います/, null],
    ['結び付けの変更', 409, 'lab-report-link-conflict', /結び付けが変わりました/, null],
    ['権限なし', 403, 'forbidden', /この操作の権限がありません。必要なら管理者に頼んでください。/, null],
  ])('失敗 %s（%i %s）：窓の中に理由を出し、指示したと言わない（確認は済んでいる）', async (_name, status, type, text, next) => {
    const w = pending({ on: (m, path) => (m === 'POST' && path.endsWith('/follow-ups') ? problem(status, type) : undefined) })
    const calls = serve(w)
    show(physician)
    await openX(p1)
    const dialog = await confirmToNext()
    fireEvent.change(kindBox(dialog), { target: { value: 'k-phone' } })
    fireEvent.click(button(dialog, '指示する'))
    await waitFor(() => expect(flat(dialogNow())).toMatch(text))
    if (next !== null) expect(button(dialogNow(), next)).toBeTruthy()
    expect(document.body.textContent).not.toMatch(/指示しました/)
    expect(posts(calls, '/follow-ups')).toHaveLength(1)
  })

  it('途中で通信が切れたら、種類とメモを残し、送り直しは同じ requestId・同じ中身で送る（同じ指示を2つ作らない）', async () => {
    let down = true
    const w = pending({ on: (m, path) => (down && m === 'POST' && path.endsWith('/follow-ups') ? networkDown() : undefined) })
    const calls = serve(w)
    show(physician)
    await openX(p1)
    const dialog = await confirmToNext()
    fireEvent.change(kindBox(dialog), { target: { value: 'k-phone' } })
    fireEvent.change(memoBox(dialog), { target: { value: '架空の相談' } })
    fireEvent.click(button(dialog, '指示する'))
    expect(await within(dialogNow()).findByRole('alert')).toBeTruthy()
    expect([kindBox(dialogNow()).value, memoBox(dialogNow()).value]).toEqual(['k-phone', '架空の相談'])
    down = false
    fireEvent.click(button(dialogNow(), '指示する'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const sent = posts(calls, '/follow-ups')
    expect(sent).toHaveLength(2)
    expect(sent[1]!.body).toEqual(sent[0]!.body)
    expect(w.followUps).toHaveLength(1)
  })
})

describe('HZ-575・HZ-577 指示がサーバーに残ったのに応答が失われ、そのまま窓を閉じた（PR #1080 の実装前の確かめの1）', () => {
  const noInstruction = /対応：\s*対応の指示なし/
  /** 画面の文字（タブの名前を除く。件数の「（件数を読み込めません）」を、対応の欄の知らせと数えないため）。 */
  const shownText = () => {
    const copy = document.body.cloneNode(true) as HTMLElement
    copy.querySelectorAll('[role="tab"]').forEach((el) => el.remove())
    return flat(copy)
  }
  type Way = 'next' | 'explained' | 'later'
  /** 指示を送り、サーバーには残るが応答は失われる。そのまま窓を閉じる。 */
  const loseAndLeave = async (open: (who: Who) => Promise<void>, way: Way, failsAfter: (path: string) => boolean = () => false) => {
    const net = { lost: false, down: false }
    const w = world({ reports: [report('r-1', p1, way === 'later' ? {} : { state: 'pending' })] })
    w.lose = (m, path) => {
      if (m !== 'POST' || !path.endsWith('/follow-ups') || net.lost) return false
      net.lost = net.down = true
      return true
    }
    w.on = (m, path) => (net.down && m === 'GET' && failsAfter(path) ? networkDown() : undefined)
    const calls = serve(w)
    show(physician)
    await open(p1)
    const dialog = way === 'later' ? await openLater() : await confirmToNext()
    fireEvent.change(kindBox(dialog), { target: { value: way === 'explained' ? 'k-explain' : 'k-phone' } })
    if (way === 'explained') fireEvent.click(within(dialog).getByRole('checkbox', { name: /この受付/ }))
    fireEvent.click(button(dialog, way === 'explained' ? '説明したと記録する' : '指示する'))
    await within(dialogNow()).findByRole('alert')
    expect(w.followUps, '準備：サーバーには指示が残っている').toHaveLength(1)
    await leaveInstruct()
    return { calls, net, w }
  }

  it.each([
    ['X：続きの段で電話で連絡', openX, 'next', /電話で連絡.{0,12}対応待ち/],
    ['LR：続きの段で電話で連絡', openLr, 'next', /電話で連絡.{0,12}対応待ち/],
    ['X：続きの段で受診時に説明・いま説明した', openX, 'explained', /受診時に説明.{0,12}対応済み/],
    ['X：後から［対応を指示する］', openX, 'later', /電話で連絡.{0,12}対応待ち/],
    ['LR：後から［対応を指示する］', openLr, 'later', /電話で連絡.{0,12}対応待ち/],
  ] as const)('%s：閉じると、残った指示の種類と状態が報告の対応の欄に出て、「対応の指示なし」と出さない', async (_name, open, way, expected) => {
    const { calls, w } = await loseAndLeave(open, way)
    const shown = await reportShows(expected)
    await settle()
    expect(flat(shown)).not.toMatch(noInstruction)
    expect(shownText()).not.toMatch(noInstruction)
    // 閉じる操作は、指示を送り直さない
    expect(posts(calls, '/follow-ups')).toHaveLength(1)
    expect(w.followUps).toHaveLength(1)
    await notOnBody('結果が分からないまま閉じた後')
  })

  const allReads = (path: string) => /^\/api\/(patients\/p-1\/lab-|lab-reports\/)/.test(path)
  const followUpReads = (path: string) => path === '/api/patients/p-1/lab-followups'
  it.each([
    ['X：続きの段。検査結果と指示の読みがどちらも失敗', openX, 'next', allReads],
    ['LR：続きの段。検査結果と指示の読みがどちらも失敗', openLr, 'next', allReads],
    ['X：続きの段。指示の並びの読みだけが失敗', openX, 'next', followUpReads],
    ['X：いま説明した。検査結果と指示の読みがどちらも失敗', openX, 'explained', allReads],
    ['X：後から［対応を指示する］。検査結果と指示の読みがどちらも失敗', openX, 'later', allReads],
  ] as const)('%s：閉じた後の読み直しも失敗したら、「対応の指示なし」と言い切らず、読めていないことを出す。読めるようになって開き直すと、残った指示が出る', async (_name, open, way, fails) => {
    const { net } = await loseAndLeave(open, way, fails)
    const expected = way === 'explained' ? /受診時に説明.{0,12}対応済み/ : /電話で連絡.{0,12}対応待ち/
    // 読めないと伝える（13.9 の「読み込めない」。空と見分ける）。別の読みから正しい指示を出せるなら、それでもよい
    await waitFor(() => expect(expected.test(shownText()) || /読み込め(ません|ていません|なかった)|確かめられません|分かりません/.test(shownText()), '読めていないことも、残った指示も出ていない').toBe(true))
    await settle(200)
    expect(shownText()).not.toMatch(noInstruction)
    net.down = false
    await open(p1)
    expect(flat(await reportShows(expected))).not.toMatch(noInstruction)
  })
})

describe('HZ-570 窓の入力を、別の報告・別の指示・別の患者に持ち越さない（PR #1080 の実装前の確かめの2）', () => {
  const dayA = '2026-12-15'
  const dayB = '2026-11-10'
  const leftover = '報告Aの相談。架空のメモ'

  it.each([
    ['X：Aの続きの段 → 同じ患者のBの［対応を指示する］', openX, 'next', 'later', p1],
    ['LR：Aの続きの段 → 同じ患者のBの［対応を指示する］', openLr, 'next', 'later', p1],
    ['X：Aの［対応を指示する］ → 同じ患者のBの［対応を指示する］', openX, 'later', 'later', p1],
    ['X：Aの続きの段 → 同じ患者のBの続きの段', openX, 'next', 'next', p1],
    ['X：Aの［対応を指示する］ → 同じ読みの別の患者のBの［対応を指示する］', openX, 'later', 'later', p2],
    ['X：Aの続きの段 → 同じ読みの別の患者のBの続きの段', openX, 'next', 'next', p2],
  ] as const)('%s：Aで種類とメモを入れて送らずに閉じると、Bの窓は「選んでください」とメモなしで始まり、送る本文にAのメモが入らない', async (_name, open, first, second, whoB) => {
    const stateOf = (step: 'next' | 'later') => (step === 'next' ? 'pending' : 'reviewed')
    const w = world({ reports: [report('r-1', p1, { collectedOn: dayA, state: stateOf(first) }), report('r-2', whoB, { collectedOn: dayB, state: stateOf(second) })] })
    const calls = serve(w)
    show(physician)
    const openWindow = async (step: 'next' | 'later', day: string) => {
      await openReport(day)
      return step === 'next' ? confirmToNext(day) : openLater(day)
    }
    await open(p1)
    const a = await openWindow(first, dayA)
    fireEvent.change(kindBox(a), { target: { value: 'k-phone' } })
    fireEvent.change(memoBox(a), { target: { value: leftover } })
    await leaveInstruct()
    expect(posts(calls, '/follow-ups')).toEqual([])

    if (whoB !== p1) await open(whoB)
    const b = await openWindow(second, dayB)
    expect(flat(b)).toContain(whoB.patientNumber)
    expect(kindBox(b).selectedOptions[0]!.text).toBe('選んでください')
    expect(button(b, '指示する').disabled).toBe(true)
    expect(memoBox(b).value).toBe('')
    fireEvent.change(kindBox(b), { target: { value: 'k-guide' } })
    expect(memoBox(b).value, '種類を選んだ後').toBe('')
    fireEvent.click(button(b, '指示する'))
    await waitFor(() => expect(posts(calls, '/follow-ups')).toHaveLength(1))
    const sent = posts(calls, '/follow-ups')[0]!
    expect(sent.path).toBe('/api/lab-reports/r-2/follow-ups')
    expect(sent.body).toMatchObject({ patientId: whoB.patientId, reviewId: 'rv-r-2-1', resultIds: ['res-r-2-a', 'res-r-2-f'], kindId: 'k-guide', memo: null, completeAtVisit: false })
    expect(JSON.stringify(sent.body)).not.toContain(leftover)
  })

  it('X：Aの続きの段で「いま説明した」を入れて送らずに閉じると、Bの続きの段で「受診時に説明」を選んでもチェックは入っていない（Bを説明済みとして送らない）', async () => {
    const calls = serve(world({ reports: [report('r-1', p1, { collectedOn: dayA, state: 'pending' }), report('r-2', p1, { collectedOn: dayB, state: 'pending' })] }))
    show(physician)
    await openX(p1)
    await openReport(dayA)
    const a = await confirmToNext(dayA)
    fireEvent.change(kindBox(a), { target: { value: 'k-explain' } })
    fireEvent.click(within(a).getByRole('checkbox', { name: /この受付/ }))
    await leaveInstruct()
    await openReport(dayB)
    const b = await confirmToNext(dayB)
    expect(kindBox(b).selectedOptions[0]!.text).toBe('選んでください')
    fireEvent.change(kindBox(b), { target: { value: 'k-explain' } })
    expect((within(b).getByRole('checkbox', { name: /この受付/ }) as HTMLInputElement).checked).toBe(false)
    fireEvent.click(button(b, '指示する'))
    await waitFor(() => expect(posts(calls, '/follow-ups')).toHaveLength(1))
    expect(posts(calls, '/follow-ups')[0]!.path).toBe('/api/lab-reports/r-2/follow-ups')
    expect(posts(calls, '/follow-ups')[0]!.body).toMatchObject({ patientId: 'p-1', kindId: 'k-explain', completeAtVisit: false })
  })

  it.each([
    ['同じ患者の別の報告の指示', p1],
    ['同じ読みの別の患者の指示', p2],
  ])('受診時に説明したと記録する窓：メモを入れて［やめる］で閉じると、%s の窓のメモは空で、送る本文に前のメモが入らない', async (_name, whoB) => {
    const calls = serve(
      world({ reports: [report('r-1', p1, { collectedOn: dayA }), report('r-2', whoB, { collectedOn: dayB })], followUps: [followUp('f-1', p1, 'r-1', explainKind), followUp('f-2', whoB, 'r-2', explainKind)] }),
    )
    show(physician)
    await openX(p1)
    await openReport(dayA)
    const a = await openExplain(dayA)
    fireEvent.change(memoBox(a), { target: { value: leftover } })
    fireEvent.click(button(a, 'やめる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

    if (whoB !== p1) await openX(whoB)
    await openReport(dayB)
    const b = await openExplain(dayB)
    expect(flat(b)).toContain('f-2 のメモ')
    expect(memoBox(b).value).toBe('')
    fireEvent.click(button(b, '説明したと記録する'))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    expect(posts(calls)[0]!.path).toBe('/api/lab-followups/f-2/actions')
    expect(posts(calls)[0]!.body).toMatchObject({ patientId: whoB.patientId, encounterId: encounterOf(whoB) })
    expect(JSON.stringify(posts(calls)[0]!.body)).not.toContain(leftover)
  })

  it.each([
    ['同じ患者の別の指示', p1],
    ['同じ読みの別の患者の指示', p2],
  ])('指示を取り下げる窓：理由を入れて［やめる］で閉じると、%s の窓の理由は空で［取り下げる］を押せず、送る理由は入れ直したもの', async (_name, whoB) => {
    const calls = serve(world({ reports: [report('r-1', p1), report('r-2', p2)], followUps: [followUp('f-1', p1, 'r-1'), followUp('f-2', whoB, whoB === p1 ? 'r-1' : 'r-2', guideKind)] }))
    show(physician)
    const a = await openWithdraw('f-1')
    fireEvent.change(reasonBox(a), { target: { value: leftover } })
    fireEvent.click(button(a, 'やめる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

    if (whoB === p1) {
      fireEvent.click(button(lf2(), /^受診の案内/)) // LF2 の中で、もう1つの指示を選ぶ
      await within(lf2()).findByText(/f-2 のメモ/)
      fireEvent.click(button(lf2(), '指示を取り下げる'))
    } else {
      await openWithdraw('f-2')
    }
    const b = await screen.findByRole('dialog', { name: '指示を取り下げる' })
    expect(flat(b)).toContain('f-2 のメモ')
    expect(reasonBox(b).value).toBe('')
    expect(button(b, '取り下げる').disabled).toBe(true)
    fireEvent.change(reasonBox(b), { target: { value: '案内は不要になった' } })
    fireEvent.click(button(b, '取り下げる'))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    expect(posts(calls)[0]!.path).toBe('/api/lab-followups/f-2/withdrawal')
    expect(posts(calls)[0]!.body).toMatchObject({ patientId: whoB.patientId, reason: '案内は不要になった' })
  })
})

describe('REQ-604・HZ-573 訂正の後に確認し直す窓の「この報告への対応」（13.7 の3。lf-reconfirm.html）', () => {
  const told = { toldPatient: true, toldAt: '2026-12-16T02:20:00+00:00', toldMethod: 'phone' }
  const corrected = () =>
    world({
      reports: [report('r-1', p1, { state: 'pending-corrected', hba1c: '8.80' })],
      followUps: [
        followUp('f-1', p1, 'r-1', phoneKind, { state: 'completed', completion: { occurredAt: told.toldAt, method: 'phone' }, ...told }),
        followUp('f-2', p1, 'r-1', guideKind, { toldPatient: false }),
        followUp('f-3', p1, 'r-1', explainKind, { toldPatient: undefined }),
      ],
    })
  const openReconfirm = async () => {
    show(physician)
    await openX(p1)
    fireEvent.click(button(await article(), '確認済みにする'))
    const dialog = await screen.findByRole('dialog', { name: /検査結果を確認済みにする$/ })
    const table = await within(dialog).findByRole('table', { name: /この報告への対応（3件）/ })
    const rowOf = (id: string) => within(table).getAllByRole('row').find((r) => flat(r).includes(`${id} のメモ`))!
    return { dialog, rowOf }
  }

  it('指示ごとに、種類・メモ・状態・患者に伝えたか（いつ・方法）・指示が出る。伝えていない・読めないを見分けられる。閉じた指示は、確認の後に新しく指示すると書く', async () => {
    serve(corrected())
    const { dialog, rowOf } = await openReconfirm()
    expect(flat(rowOf('f-1'))).toMatch(/電話で連絡.*対応済み.*伝えました（12\/16 11:20 電話）.*架空 一郎/)
    expect(flat(rowOf('f-2'))).toMatch(/受診の案内.*対応待ち.*伝えていません（つながった連絡なし）/)
    expect(flat(rowOf('f-3'))).toMatch(/受診時に説明.*（読み込めません）/)
    expect(flat(rowOf('f-3'))).not.toMatch(/伝えていません/) // 分からないものを「伝えていない」と言わない
    expect(flat(dialog)).toContain('伝え直しが要るときは、確認の後に新しく指示します')
    // 値の表（訂正後の値）は残る
    expect(flat(dialog)).toContain('8.80')
  })

  it('［取り下げる］は開いている指示の行だけにあり、その行の指示を取り下げる（別の指示を取り下げない）', async () => {
    const calls = serve(corrected())
    const { rowOf } = await openReconfirm()
    expect(within(rowOf('f-1')).queryByRole('button', { name: '取り下げる' })).toBeNull()
    fireEvent.click(button(rowOf('f-2'), '取り下げる'))
    const reason = await screen.findByRole('textbox', { name: /取り下げる理由/ })
    fireEvent.change(reason, { target: { value: '訂正で不要になった' } })
    fireEvent.click(within(reason.closest<HTMLElement>('[role="dialog"]')!).getByRole('button', { name: '取り下げる' }))
    await waitFor(() => expect(posts(calls, '/withdrawal')).toHaveLength(1))
    expect(posts(calls)[0]!.path).toBe('/api/lab-followups/f-2/withdrawal')
    expect(posts(calls)[0]!.body).toMatchObject({ patientId: 'p-1', reason: '訂正で不要になった' })
  })

  it('HZ-570 ［取り下げる］の理由を入れてやめると、別の行の［取り下げる］の理由は空で、送る理由は入れ直したもの（PR #1080 の実装前の確かめの2）', async () => {
    const calls = serve(corrected())
    const { rowOf } = await openReconfirm()
    const reasonNow = () => screen.findByRole('textbox', { name: /取り下げる理由/ })
    const around = (box: HTMLElement) => box.closest<HTMLElement>('[role="dialog"]')!
    fireEvent.click(button(rowOf('f-2'), '取り下げる'))
    const a = await reasonNow()
    fireEvent.change(a, { target: { value: 'f-2 のための架空の理由' } })
    fireEvent.click(button(around(a), 'やめる'))
    await waitFor(() => expect(screen.queryByRole('textbox', { name: /取り下げる理由/ })).toBeNull())
    // やめた後に確認し直す窓へ戻るか、窓ごと閉じるかは決まっていない。閉じていれば開き直す
    if (screen.queryByRole('dialog') === null) fireEvent.click(button(await article(), '確認済みにする'))
    const row = (await screen.findByText(/f-3 のメモ/, { selector: '[role="dialog"] *' })).closest('tr')!
    fireEvent.click(button(row, '取り下げる'))
    const b = await reasonNow()
    expect((b as HTMLTextAreaElement).value).toBe('')
    fireEvent.change(b, { target: { value: '別の理由' } })
    fireEvent.click(button(around(b), '取り下げる'))
    await waitFor(() => expect(posts(calls, '/withdrawal')).toHaveLength(1))
    expect(posts(calls)[0]!.path).toBe('/api/lab-followups/f-3/withdrawal')
    expect(posts(calls)[0]!.body).toMatchObject({ patientId: 'p-1', reason: '別の理由' })
  })

  it('初めて確認する窓（指示がない）には「この報告への対応」の表を出さない', async () => {
    serve(world({ reports: [report('r-1', p1, { state: 'pending' })] }))
    show(physician)
    await openX(p1)
    fireEvent.click(button(await article(), '確認済みにする'))
    expect(flat(await screen.findByRole('dialog'))).not.toContain('この報告への対応')
  })
})

describe('HZ-571・HZ-570 指示を取り下げる窓（13.8。lf-dialogs.html の4。医師だけ）', () => {
  const one = (over: Partial<World> = {}) => world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1')], ...over })

  it('［指示を取り下げる］は、医師の開いている指示にだけ出る（看護師・医事職員・閉じた指示には出ない）', async () => {
    serve(one())
    show(physician)
    await openLf2('f-1')
    expect(button(lf2(), '指示を取り下げる')).toBeTruthy()
    for (const session of [nurse, clerk]) {
      cleanup()
      serve(one())
      show(session)
      await openLf2('f-1')
      expect(within(lf2()).queryByRole('button', { name: '指示を取り下げる' })).toBeNull()
    }
    cleanup()
    serve(one({ followUps: [followUp('f-1', p1, 'r-1'), followUp('f-2', p1, 'r-1', guideKind, { state: 'completed', completion: { occurredAt: '2026-12-17T01:00:00+00:00', method: 'phone' } })] }))
    show(physician)
    await openLf2('f-1')
    fireEvent.click(button(lf2(), '閉じたものを表示'))
    fireEvent.click(button(lf2(), /^受診の案内/))
    await within(lf2()).findByText(/f-2 のメモ/)
    expect(within(lf2()).queryByRole('button', { name: '指示を取り下げる' })).toBeNull()
  })

  it('患者の識別・指示の種類とメモと状態・元に戻せない文が出て、最初のフォーカスは［やめる］。理由が空（空白だけを含む）の間は押せず「理由を入れてください。」', async () => {
    const calls = serve(one())
    show(physician)
    const dialog = await openWithdraw()
    const text = flat(dialog)
    for (const x of [p1.name, p1.patientNumber, '1958/03/14', '電話で連絡', 'f-1 のメモ', '対応待ち', '取り下げます。対応待ちの一覧から消え、取り下げた指示は元に戻せません。続けるときは、あらためて指示します。', '理由を入れてください。']) expect(text, x).toContain(x)
    expect(document.activeElement).toBe(button(dialog, 'やめる'))
    for (const value of ['', '　 ']) {
      fireEvent.change(reasonBox(dialog), { target: { value } })
      expect(button(dialog, '取り下げる').disabled).toBe(true)
    }
    fireEvent.click(button(dialog, 'やめる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls)).toEqual([])
    expect(document.activeElement).toBe(button(lf2(), '指示を取り下げる'))
  })

  it('FS-3・FS-7 取り下げると、開いている患者とこの指示で1回だけ送り、「取り下げました」と出し、フォーカスは［対応待ちの一覧に戻る］。押すと一覧に戻り、取り下げた指示はない', async () => {
    const calls = serve(one())
    show(physician)
    const dialog = await openWithdraw()
    fireEvent.change(reasonBox(dialog), { target: { value: '別の病院で対応済みと分かった' } })
    const send = button(dialog, '取り下げる')
    fireEvent.click(send)
    fireEvent.click(send)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts(calls).map((c) => c.path)).toEqual(['/api/lab-followups/f-1/withdrawal'])
    expect(posts(calls)[0]!.body).toEqual({ requestId: expect.any(String), patientId: 'p-1', reason: '別の病院で対応済みと分かった' })
    expect(await screen.findByText(/取り下げました（10:10）/)).toBeTruthy()
    await waitFor(() => expect(document.activeElement).toBe(screen.getAllByRole('button', { name: '対応待ちの一覧に戻る' }).find((b) => b === document.activeElement)))
    fireEvent.click(document.activeElement!)
    await screen.findByRole('heading', { name: '対応待ち', level: 1 })
    await settle()
    expect(screen.queryByText(/f-1 のメモ/)).toBeNull()
  })

  it.each([
    ['別の患者', 409, 'lab-result-context-mismatch', /画面の患者と、この指示の患者が違います。記録していません。/],
    ['先に対応済み', 409, 'lab-followup-completed', /対応済みに/],
    ['結び付けの取消', 409, 'lab-followup-stopped', /結び付けが変わりました。記録していません。/],
    ['権限なし', 403, 'forbidden', /この操作の権限がありません。必要なら管理者に頼んでください。/],
  ])('失敗 %s（%i %s）：取り下げたと言わず、窓の中に理由を出し、理由の入力を残す', async (_name, status, type, text) => {
    const calls = serve(one({ on: (m, path) => (m === 'POST' && path.endsWith('/withdrawal') ? problem(status, type) : undefined) }))
    show(physician)
    const dialog = await openWithdraw()
    fireEvent.change(reasonBox(dialog), { target: { value: '架空の理由' } })
    fireEvent.click(button(dialog, '取り下げる'))
    await waitFor(() => expect(flat(dialogNow())).toMatch(text))
    expect(reasonBox(dialogNow()).value).toBe('架空の理由')
    expect(document.body.textContent).not.toMatch(/取り下げました/)
    expect(posts(calls)).toHaveLength(1)
  })
})

describe('動作確認 R2（PR #940）・HZ-571 LF2 の送り直し：応答が失われた後の同じ操作は、同じ requestId・同じ中身で送る', () => {
  it.each(['対応済みにする', '連絡の試みを記録する', '指示を取り下げる'])('%s', async (action) => {
    let down = true
    const w = world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1')], on: (m, path) => (down && m === 'POST' && path.startsWith('/api/lab-followups/') ? networkDown() : undefined) })
    const calls = serve(w)
    show(physician)
    await openLf2('f-1')
    if (action === '連絡の試みを記録する') {
      fireEvent.change(within(lf2()).getByLabelText('結果'), { target: { value: 'reached' } })
    } else {
      fireEvent.click(button(lf2(), action))
      const dialog = await screen.findByRole('dialog')
      if (action === '対応済みにする') fireEvent.change(within(dialog).getByLabelText('伝えた方法'), { target: { value: 'phone' } })
      else fireEvent.change(reasonBox(dialog), { target: { value: '架空の理由' } })
    }
    const send = () => fireEvent.click(action === '連絡の試みを記録する' ? button(lf2(), action) : button(dialogNow(), action === '指示を取り下げる' ? '取り下げる' : action))
    send()
    expect((await screen.findAllByRole('alert')).length).toBeGreaterThan(0)
    expect(document.body.textContent).not.toMatch(/(記録|取り下げ|対応済みに)しました（/)
    down = false
    send()
    await waitFor(() => expect(posts(calls)).toHaveLength(2))
    expect(posts(calls)[1]!.body).toEqual(posts(calls)[0]!.body)
  })

  it('PR #940 のコード R4：対応済みにする窓の「伝えた日時」の初期値は、画面を開いた時刻でなく窓を開いた時刻', async () => {
    const calls = serve(world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1')] }))
    show(nurse)
    await openLf2('f-1')
    clock('10:42')
    fireEvent.click(button(lf2(), '対応済みにする'))
    const dialog = await screen.findByRole('dialog', { name: '対応済みにする' })
    fireEvent.change(within(dialog).getByLabelText('伝えた方法'), { target: { value: 'phone' } })
    fireEvent.click(button(dialog, '対応済みにする'))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    expect(new Date(String(posts(calls)[0]!.body?.occurredAt)).toISOString()).toBe('2026-12-18T01:42:00.000Z')
  })

  it('FS-7 対応済みにした後のフォーカスは［対応待ちの一覧に戻る］', async () => {
    serve(world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1')] }))
    show(nurse)
    await openLf2('f-1')
    fireEvent.click(button(lf2(), '対応済みにする'))
    const dialog = await screen.findByRole('dialog', { name: '対応済みにする' })
    fireEvent.change(within(dialog).getByLabelText('伝えた方法'), { target: { value: 'phone' } })
    fireEvent.click(button(dialog, '対応済みにする'))
    await screen.findByText(/対応済みにしました（10:10）/)
    await waitFor(() => expect(document.activeElement?.textContent).toBe('対応待ちの一覧に戻る'))
  })
})

describe('HZ-570・FS-1・FS-2 LF2 の電話番号と、結果への移り方（13.4 の3・6）', () => {
  const two = (over: Partial<World> = {}) => world({ reports: [report('r-1', p1), report('r-2', p2), report('r-3', p3)], followUps: [followUp('f-1', p1, 'r-1'), followUp('f-2', p2, 'r-2'), followUp('f-3', p3, 'r-3')], ...over })

  it('開いた患者の基本情報の電話番号を出す。同じ読みの別の患者に切り替えると、後の患者の番号だけになる。番号がなければ「電話番号：なし」で、前の患者の番号を残さない', async () => {
    serve(two())
    show(nurse)
    await openLf2('f-1')
    expect(flat(lf2())).toMatch(/電話番号.{0,3}03-0000-7711/)
    await openLf2('f-2')
    expect(flat(lf2())).toMatch(/電話番号.{0,3}03-0000-8822/)
    expect(document.body.textContent).not.toContain('03-0000-7711')
    await openLf2('f-3')
    expect(flat(lf2())).toMatch(/電話番号：\s*なし/)
    expect(document.body.textContent).not.toMatch(/03-0000-/)
  })

  it('P1 の基本情報の読みが遅れて、P2 を開いた後に届いても、P1 の電話番号・指示を出さない', async () => {
    let release = (): void => undefined
    let hold = true
    serve(
      two({
        on: async (m, path) => {
          if (!hold || m !== 'GET' || path !== '/api/patients/p-1') return undefined
          await new Promise<void>((r) => { release = r })
          return undefined
        },
      }),
    )
    show(nurse)
    go(/^対応待ち/)
    fireEvent.click((await screen.findByText(/f-1 のメモ/)).closest('tr')!)
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '患者を開いて対応する' }))
    await settle()
    hold = false
    await openLf2('f-2')
    await act(async () => release())
    await settle()
    expect(flat(lf2())).toMatch(/電話番号.{0,3}03-0000-8822/)
    expect(document.body.textContent).not.toContain('03-0000-7711')
    expect(screen.queryByText(/f-1 のメモ/)).toBeNull()
    expect(flat(banner())).toContain(p2.patientNumber)
  })

  it('FS-1 患者の基本情報の応答が、開こうとした患者と違う患者のものなら、その電話番号を P1 の指示と並べて出さない', async () => {
    serve(two({ on: (m, path) => (m === 'GET' && path === '/api/patients/p-1' ? json(patientBody(p2)) : undefined) }))
    show(nurse)
    go(/^対応待ち/)
    fireEvent.click((await screen.findByText(/f-1 のメモ/)).closest('tr')!)
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '患者を開いて対応する' }))
    await settle(200)
    const group = screen.queryByRole('group', { name: '結果への対応' })
    expect(flat(group)).not.toContain('03-0000-8822')
    expect(flat(group)).not.toContain('f-1 のメモ')
  })

  it('［この報告の結果を開く］は看護師にあり、その報告を LR で開く。医事職員と、結び付けが取り消された指示（FS-5）には出さない', async () => {
    const old = report('r-0', p1, { collectedOn: '2026-11-10' })
    const w = () => world({ reports: [report('r-1', p1), old], followUps: [followUp('f-1', p1, 'r-0', phoneKind, { collectedOn: '2026-11-10' })] })
    serve(w())
    show(nurse)
    await openLf2('f-1')
    fireEvent.click(button(lf2(), 'この報告の結果を開く'))
    expect(await article('2026-11-10')).toBeTruthy() // いちばん新しい報告でなく、指示の報告
    cleanup()
    serve(w())
    show(clerk)
    await openLf2('f-1')
    expect(within(lf2()).queryByRole('button', { name: 'この報告の結果を開く' })).toBeNull()
    cleanup()
    const unlinked = followUp('f-1', p1, 'r-0', phoneKind, { state: 'pending', linkUnlinked: { unlinkedAt: '2026-12-17T07:02:00+00:00', unlinkedBy: clerkRef, reason: '別の患者の検体だった' } })
    serve(world({ followUps: [unlinked] }))
    show(nurse)
    await openLf2('f-1')
    expect(within(lf2()).queryByRole('button', { name: 'この報告の結果を開く' })).toBeNull()
  })
})

describe('HZ-570・FS-1・FS-2 指示の並び（LabFollowUpsScreen。PR #940 の臨床安全 R4）', () => {
  const asDetail = (w: Who) => patientBody(w) as unknown as PatientDetail
  const render2 = (who: Who) => render(<LabFollowUpsScreen patient={asDetail(who)} session={nurse} />)

  it('FS-1 指示の並びの応答の patientId が開いている患者と違えば、並びも詳細も出さず、詳細を読まず、読み込めなかったと出す', async () => {
    const w = world({ followUps: [followUp('f-2', p2, 'r-2'), followUp('f-2b', p2, 'r-2', guideKind)] })
    w.on = (m, path) => (m === 'GET' && path === '/api/patients/p-1/lab-followups' ? json(patientFollowUpsBody(w, p2)) : undefined)
    const calls = serve(w)
    render2(p1)
    expect(await screen.findByText(/結果への対応を読み込めませんでした/)).toBeTruthy()
    await settle()
    expect(screen.queryByText(/f-2/)).toBeNull()
    expect(screen.queryByText(/電話で連絡/)).toBeNull()
    expect(calls.filter((c) => /lab-followups\/f-/.test(c.path))).toEqual([])
  })

  it('FS-2 患者を切り替える前に頼んだ指示の並びの応答が、切り替えの後に届いても捨てる（後の患者の並びと詳細のまま。前の患者の指示を読まない）', async () => {
    let release = (): void => undefined
    const w = world({ followUps: [followUp('f-1', p1, 'r-1'), followUp('f-2', p2, 'r-2')] })
    w.on = async (m, path) => {
      if (m === 'GET' && path === '/api/patients/p-1/lab-followups') await new Promise<void>((r) => { release = r })
      return undefined
    }
    const calls = serve(w)
    const view = render2(p1)
    await settle()
    view.rerender(<LabFollowUpsScreen patient={asDetail(p2)} session={nurse} />)
    expect((await screen.findAllByText(/f-2 のメモ/)).length).toBeGreaterThan(0)
    await act(async () => release())
    await settle()
    expect(screen.queryByText(/f-1 のメモ/)).toBeNull()
    expect(screen.getAllByText(/f-2 のメモ/).length).toBeGreaterThan(0)
    expect(calls.some((c) => c.path === '/api/patients/p-1/lab-followups/f-1')).toBe(false)
  })
})

describe('REQ-602-5・HZ-572 LF2 の取消の知らせ（PR #1047 の臨床安全 E1・R8）', () => {
  const unlinked = (over: Json = {}) =>
    followUp('f-1', p1, 'r-1', phoneKind, { state: 'pending', contactedPatient: true, linkUnlinked: { unlinkedAt: '2026-12-17T07:02:00+00:00', unlinkedBy: clerkRef, reason: '別の患者の検体だった' }, ...over })

  it('確かめた記録があれば、誰が・いつ・メモを出し、［確かめたと記録する］は出さない', async () => {
    serve(world({ followUps: [unlinked({ unlinkAcked: { ackedAt: '2026-12-17T08:33:00+00:00', ackedBy: clerkRef, note: '訂正の電話をした' } })] }))
    show(nurse)
    await openLf2('f-1')
    const text = flat(lf2())
    expect(text).toMatch(/確かめた/)
    for (const x of ['架空 花子', '12/17 17:33', '訂正の電話をした']) expect(text, x).toContain(x)
    expect(within(lf2()).queryByRole('button', { name: '確かめたと記録する' })).toBeNull()
  })

  it.each([
    ['this-request', true],
    ['self-earlier', false],
    ['other-staff', false],
    [undefined, false],
  ])('ackedBy が %s のとき：この操作の記録なら「記録しました」、先に別の記録があったなら「記録しました」と言わず、今回のメモが残っていないと伝える', async (ackedBy, mine) => {
    serve(world({ followUps: [unlinked()], on: (m, path) => (m === 'POST' && path.endsWith('/unlink-acks') ? json({ followUpId: 'f-1', ackedBy }, mine ? 201 : 200) : undefined) }))
    show(nurse)
    await openLf2('f-1')
    fireEvent.click(button(lf2(), '確かめたと記録する'))
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(memoBox(dialog), { target: { value: '訂正の連絡が要る' } })
    fireEvent.click(within(dialog).getByRole('button', { name: /記録する$/ }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    if (mine) {
      expect(await screen.findByText(/記録しました（10:10）/)).toBeTruthy()
    } else {
      expect(await screen.findByText(/今回のメモは残っていません/)).toBeTruthy()
      expect(document.body.textContent).not.toMatch(/記録しました（/)
    }
  })

  it('PR #940 のコード N1：訂正後の値を見たと記録する間に結び付けが取り消されたら（409）、窓が消えても、記録していないことと理由が画面に残る', async () => {
    const f = followUp('f-1', p1, 'r-1', phoneKind, { correctionMark: { correctionId: 'c-1', importedAt: '2026-12-17T00:12:00+00:00', changedItemNames: ['HbA1c'] }, correctionValues: { items: [{ itemName: 'HbA1c', beforeValue: '7.40', afterValue: '8.80', unit: '%', resultId: 'res-x' }], currentResultIds: ['res-x'] } })
    const w = world({ followUps: [f] })
    w.on = (m, path) => {
      if (m !== 'POST' || !path.endsWith('/correction-acks')) return undefined
      Object.assign(f, unlinked())
      return problem(409, 'lab-followup-link-unlinked')
    }
    serve(w)
    show(nurse)
    await openLf2('f-1')
    fireEvent.click(button(lf2(), '訂正後の値を見たと記録する'))
    fireEvent.click(button(await screen.findByRole('dialog'), '訂正後の値を見たと記録する'))
    await screen.findByText(/この患者に、別の患者の結果を伝えた可能性があります/) // 読み直した内容になった
    await settle()
    expect(document.body.textContent).toMatch(/この結果の結び付けが変わりました。記録していません。/)
    await notOnBody('窓が消えた後')
  })

  it('PR #940 のコード N1：結び付けが取り消された後の完了に誤記の印を付ける窓は、「開いた状態（対応待ち）に戻ります」と言わない', async () => {
    const completion = { actionId: 'a-1', entryKind: 'completion', occurredAt: '2026-12-16T02:20:00+00:00', method: 'phone', result: null, note: null, recordedBy: nurseRef, recordedAt: '2026-12-16T02:21:00+00:00', retraction: null }
    const w = world({ followUps: [followUp('f-9', p1, 'r-1', guideKind), unlinked({ state: 'completed', completion: { occurredAt: completion.occurredAt, method: 'phone' }, actions: [completion] })] })
    serve(w)
    show(nurse)
    await openLf2('f-9')
    fireEvent.click(button(lf2(), '閉じたものを表示'))
    fireEvent.click(button(lf2(), /^電話で連絡/))
    await within(lf2()).findByText(/f-1 のメモ/)
    fireEvent.click(button(lf2(), '誤記の印を付ける'))
    expect(flat(await screen.findByRole('dialog'))).not.toMatch(/開いた状態（対応待ち）に戻ります/)
  })
})

describe('UI-3-8 連絡の試みの書きかけを、確かめなしに消さない（PR #1047 の臨床安全 E2）', () => {
  const leaveTitle = '画面を移る前に確かめてください'
  const setup = async () => {
    const calls = serve(world({ reports: [report('r-1', p1), report('r-2', p2)], followUps: [followUp('f-1', p1, 'r-1'), followUp('f-1b', p1, 'r-1', guideKind), followUp('f-2', p2, 'r-2')] }))
    show(nurse)
    await openLf2('f-1')
    return calls
  }
  const note = () => within(lf2()).getByLabelText('メモ') as HTMLTextAreaElement

  it.each([
    ['メモ', () => fireEvent.change(note(), { target: { value: '夕方にかけ直す' } })],
    ['結果', () => fireEvent.change(within(lf2()).getByLabelText('結果'), { target: { value: 'message_left' } })],
  ])('%s を入れたまま一覧へ移ろうとすると確かめが出て、残ると入力が残り、捨てると移る。何も送らない', async (_name, edit) => {
    const calls = await setup()
    edit()
    go(/^対応待ち/)
    const dialog = await screen.findByRole('dialog', { name: leaveTitle })
    expect(flat(dialog)).toContain(p1.name)
    fireEvent.click(button(dialog, 'この画面に残る'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(note().value !== '' || (within(lf2()).getByLabelText('結果') as HTMLSelectElement).value !== '').toBe(true)
    go(/^対応待ち/)
    fireEvent.click(button(await screen.findByRole('dialog', { name: leaveTitle }), '入力を捨てて移る'))
    await screen.findByRole('heading', { name: '対応待ち', level: 1 })
    expect(posts(calls)).toEqual([])
  })

  it('別の患者を開く（受付一覧へ移る）ときも確かめる。捨てて P2 を開くと、P1 の書きかけは P2 の書式に残らない', async () => {
    await setup()
    fireEvent.change(note(), { target: { value: '夕方にかけ直す' } })
    go('受付一覧')
    fireEvent.click(button(await screen.findByRole('dialog', { name: leaveTitle }), '入力を捨てて移る'))
    await openLf2('f-2')
    expect(note().value).toBe('')
  })

  it('何も入れていないとき・記録し終えた後は、確かめを出さない', async () => {
    await setup()
    go(/^対応待ち/)
    await screen.findByRole('heading', { name: '対応待ち', level: 1 })
    expect(screen.queryByRole('dialog')).toBeNull()
    await openLf2('f-1')
    fireEvent.change(note(), { target: { value: '夕方にかけ直す' } })
    fireEvent.change(within(lf2()).getByLabelText('結果'), { target: { value: 'not_reached' } })
    fireEvent.click(button(lf2(), '連絡の試みを記録する'))
    await screen.findByText(/記録しました（10:10）/)
    await settle()
    go(/^対応待ち/)
    await screen.findByRole('heading', { name: '対応待ち', level: 1 })
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('同じ患者の別の指示を選んでも、書きかけは黙って消えない（確かめが出るか、戻ったときに残っている）。別の指示の書式には移らない', async () => {
    const calls = await setup()
    fireEvent.change(note(), { target: { value: '夕方にかけ直す' } })
    fireEvent.click(button(lf2(), /^受診の案内/))
    await settle()
    if (screen.queryByRole('dialog') === null) {
      await within(lf2()).findByText(/f-1b のメモ/)
      expect(note().value).toBe('')
      fireEvent.click(button(lf2(), /^電話で連絡/))
      await within(lf2()).findByText(/f-1 のメモ/)
      expect(note().value).toBe('夕方にかけ直す')
    }
    expect(posts(calls)).toEqual([])
  })
})

// #1363（リスクA）の実装前の受入テスト。対象の表のほかの行と考え方は shell/leaveSite.acceptance.test.tsx。qa が書いた。
describe('#1363 受入条件1・2・HZ-110：結果への対応で、連絡の試みの入力・結果不明があるあいだだけ、ブラウザの確かめが出る', () => {
  const start = async (w: World) => {
    const calls = serve(w)
    show(nurse)
    await openLf2('f-1')
    await expectNoAsk('結果への対応を開いただけ')
    return calls
  }
  const note = () => within(lf2()).getByLabelText<HTMLTextAreaElement>('メモ')
  const enter = () => {
    fireEvent.change(note(), { target: { value: '夕方にかけ直す' } })
    fireEvent.change(within(lf2()).getByLabelText('結果'), { target: { value: 'not_reached' } })
  }
  const one = () => world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1')] })

  it('入力すると出て、記録し終えたら出ない', async () => {
    await start(one())
    enter()
    await expectAsks('連絡の試みの書きかけ')
    expect(note().value).toBe('夕方にかけ直す')
    fireEvent.click(button(lf2(), '連絡の試みを記録する'))
    await screen.findByText(/記録しました（10:10）/)
    await expectNoAsk('連絡の試みを記録した後')
  })

  it('応答が届かず、記録できたか分からない間は出たまま', async () => {
    const w = one()
    const calls = await start(w)
    enter()
    w.on = (m) => (m === 'POST' ? networkDown() : undefined)
    fireEvent.click(button(lf2(), '連絡の試みを記録する'))
    await waitFor(() => expect(posts(calls)).toHaveLength(1))
    await settle()
    await expectAsks('連絡の試みの結果不明')
  })
})

// #1386（リスクA）の実装前の受入テスト。対象の表のほかの行と考え方は shell/unsavedStayed.acceptance.test.tsx。qa が書いた。
describe('#1386 受入条件3・HZ-110：結果への対応で、捨てて移るを選んだ後に移らなかったとき、残った連絡の試みの入力を次も確かめる', () => {
  const typed = '夕方にかけ直す'
  const leave = () => screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
  const note = () => within(lf2()).getByLabelText<HTMLTextAreaElement>('メモ')
  /** 帯2の「同一人物の疑い」から p2 を直に開ける。p2 の読みは answer で終わる。 */
  const start = async (answer?: () => Response) => {
    const w = world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1')] })
    w.on = (m, path) => {
      if (m === 'GET' && path === '/api/patients/p-1') return json({ ...patientBody(p1), identityLinks: [{ linkId: 'l-1', otherPatient: p2, reason: '架空', createdAt: '2026-12-01T00:00:00Z', createdBy: clerkRef, removal: null }] })
      return answer !== undefined && m === 'GET' && path === '/api/patients/p-2' ? answer() : undefined
    }
    const calls = serve(w)
    show(nurse)
    await openLf2('f-1')
    fireEvent.change(note(), { target: { value: typed } })
    await settle()
    return calls
  }
  const stillGuarded = async (where: string) => {
    expect(note().value, `${where}：移っていないのに入力が消えた`).toBe(typed)
    await expectAsks(where)
    go('受付一覧')
    const dialog = await leave()
    expect(flat(dialog)).toContain(p1.name)
    fireEvent.click(button(dialog, 'この画面に残る'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(note().value).toBe(typed)
  }

  it.each([
    ['別の患者を開く理由の窓で［やめる］', () => problem(403, 'access-reason-required'), true],
    ['別の患者の読み込みの失敗（500）', () => json({}, 500), false],
  ])('%s：P1 のまま入力が残り、次に移る前にも確かめが出る', async (how, answer, asksReason) => {
    const calls = await start(answer)
    fireEvent.click(button(banner(), new RegExp(p2.patientNumber)))
    fireEvent.click(button(await leave(), '入力を捨てて移る'))
    if (asksReason) {
      fireEvent.click(button(await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ }), 'やめる'))
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    } else await screen.findByText(/患者の基本情報を読み込めませんでした/)
    expect(flat(banner())).toContain(p1.patientNumber)
    await stillGuarded(how)
    expect(posts(calls)).toEqual([])
  })

  it('左の列で［結果への対応］をもう一度押す：捨てて移るかを尋ねず、入力が残り、次に移る前には確かめが出る', async () => {
    await start()
    go(/^結果への対応/)
    await settle()
    expect(screen.queryByRole('dialog'), '移らないのに、捨てて移るかを尋ねた').toBeNull()
    await stillGuarded('今の画面をもう一度押した')
  })
})

describe('HZ-572 LF1 の「記録できたか分からない」知らせの控え（PR #1047 のコード R5・臨床安全 R7・動作確認 R4）', () => {
  const notice = (who: Who, followUpId: string): Json => ({
    ...listRow(followUp(followUpId, who, `r-${followUpId}`)), state: 'stopped_by_unlink', contactedPatient: true, recordsAtUnlink: [], unlinkedAt: '2026-12-17T07:02:00+00:00', unlinkedBy: clerkRef, unlinkReason: '別の患者の検体だった',
  })
  /** 「確かめたと記録されています」の知らせに、その患者の患者IDがあるか。 */
  const told = (who: Who) =>
    [...document.querySelectorAll('[role="status"], [role="alert"]')].some((el) => /確かめたと記録されています/.test(el.textContent ?? '') && (el.textContent ?? '').includes(who.patientNumber))
  /** 記録は残ったが応答が失われ、記録できたか分からないまま［やめる］で閉じる。 */
  const loseAck = async (who: Who) => {
    const mine = (await screen.findAllByRole('button', { name: '確かめたと記録する' })).find((b) => {
      let n: HTMLElement | null = b
      while (n !== null && !/患者ID/.test(n.textContent ?? '')) n = n.parentElement
      return n !== null && (n.textContent ?? '').includes(who.patientNumber)
    })!
    fireEvent.click(mine)
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(button(dialog, '記録する'))
    await within(dialog).findByRole('alert')
    fireEvent.click(button(dialog, 'やめる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await settle()
  }
  /** 一覧の読みは、reads.down の間は失敗する（通信が悪い間は、窓を閉じた後の読み直しも失敗する）。 */
  const setup = async () => {
    const w = world({ notices: [notice(p1, 'f-n1'), notice(p2, 'f-n2')] })
    const reads = { down: false }
    w.on = (m, path) => {
      if (m === 'POST' && path.endsWith('/unlink-acks')) {
        w.notices = w.notices.filter((n) => !path.includes(`/${String(n.followUpId)}/`)) // サーバーには記録が残る
        return networkDown()
      }
      return reads.down && m === 'GET' && path === '/api/lab-followups' ? json({}, 500) : undefined
    }
    serve(w)
    show(nurse)
    go(/^知らせ/)
    await screen.findByRole('region', { name: '知らせ（2件）' })
    reads.down = true
    return { w, reads }
  }
  const scope = (name: RegExp) => fireEvent.click(within(screen.getByRole('group', { name: '範囲' })).getByRole('button', { name }))

  it('読み直しが失敗しても控えを外さず、次に知らせを読めたときに、どの患者の知らせが記録されていたかを伝える', async () => {
    const { reads } = await setup()
    await loseAck(p1)
    reads.down = false
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await screen.findByRole('region', { name: '知らせ（1件）' })
    await waitFor(() => expect(told(p1)).toBe(true))
  })

  it('範囲を切り替えて、ほかの範囲を読めても控えを外さず、知らせの範囲に戻って読めたときに伝える', async () => {
    const { reads } = await setup()
    await loseAck(p1)
    reads.down = false
    scope(/^看護師の対応待ち/)
    await settle()
    scope(/^知らせ/)
    await screen.findByRole('region', { name: '知らせ（1件）' })
    await waitFor(() => expect(told(p1)).toBe(true))
  })

  it('2件続けて分からなくなったら、読めたときに2件とも伝える（後の1件だけにしない）', async () => {
    const { reads } = await setup()
    await loseAck(p1)
    await loseAck(p2)
    reads.down = false
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(() => expect([told(p1), told(p2)]).toEqual([true, true]))
  })
})

describe('HZ-570・HZ-571 操作の順番を入れ替えても成り立つ（design-and-verification.md 3.5。種を固定）', () => {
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

  it.each([1026, 10261, 10262])('種 %i：同じ読みの P1・P2 を開き替えながら、確認して指示する・指示せずに閉じる・後から指示する・説明したと記録する・取り下げるを混ぜても、送る患者・受付・報告・指示・メモ・理由は、いつも開いている患者とその回のもの。窓に前の回の入力は残らない', async (seed) => {
    const next = random(seed)
    const w = world()
    const add = (who: Who, i: number) => {
      const day = `2026-12-${String(i + 1).padStart(2, '0')}`
      w.reports.push(report(`r-${who.patientId}-${i}`, who, { collectedOn: day, state: 'pending' }))
    }
    const calls = serve(w)
    const ops: string[] = []
    show(physician)
    try {
      for (let i = 0; i < 8; i++) {
        const who = [p1, p2][next(2)]!
        const before = posts(calls).length
        // 報告は1回ごとに患者へ1つ足す（前の報告は、前の回に確認済みになっている）
        add(who, i)
        const opened = w.reports.at(-1)!
        const op = next(4)
        ops.push(`${who.patientId}:${['指示して取り下げる', '指示せずに閉じて後から指示', '指示して後から説明', '確認と同時に説明'][op]}`)
        await openX(who)
        const dialog = await confirmToNext(opened.collectedOn)
        expect(flat(dialog)).toContain(who.patientNumber)
        // 前の回（別の報告・別の患者）の入力が残っていない
        expect([kindBox(dialog).selectedOptions[0]!.text, memoBox(dialog).value]).toEqual(['選んでください', ''])
        const memo = `${i}回目のメモ`
        const instruct = async (root: HTMLElement, kindId: string) => {
          await waitFor(() => expect(kindBox(root).options.length).toBe(4))
          fireEvent.change(kindBox(root), { target: { value: kindId } })
          fireEvent.change(memoBox(root), { target: { value: memo } })
          if (op === 3) fireEvent.click(within(root).getByRole('checkbox', { name: /この受付/ }))
          fireEvent.click(button(root, op === 3 ? '説明したと記録する' : '指示する'))
          await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
        }
        if (op === 1) {
          fireEvent.change(memoBox(dialog), { target: { value: `${i}回目に捨てた書きかけ` } })
          fireEvent.click(button(dialog, '対応を指示せずに閉じる'))
          await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
          await waitFor(async () => expect(flat(await article(opened.collectedOn))).toMatch(/対応の指示なし/))
          fireEvent.click(button(await article(opened.collectedOn), '対応を指示する'))
          await instruct(await screen.findByRole('dialog'), 'k-guide')
        } else {
          await instruct(dialog, op === 0 ? 'k-phone' : 'k-explain')
        }
        const made = w.followUps.at(-1)!
        expect(posts(calls, '/follow-ups').at(-1)!.body?.memo).toBe(memo)
        if (op === 2) {
          const explain = await waitFor(async () => button(await article(opened.collectedOn), '受診時に説明したと記録する'))
          fireEvent.click(explain)
          const window = await screen.findByRole('dialog')
          expect(memoBox(window).value).toBe('')
          fireEvent.change(memoBox(window), { target: { value: `${i}回目の説明` } })
          fireEvent.click(button(window, '説明したと記録する'))
          await waitFor(() => expect(made.state).toBe('completed'))
          expect(posts(calls, '/actions').at(-1)!.body?.note).toBe(`${i}回目の説明`)
        }
        if (op === 0) {
          made.memo = `${made.followUpId} のメモ`
          const withdraw = await openWithdraw(made.followUpId)
          expect(flat(withdraw)).toContain(who.patientNumber)
          expect(reasonBox(withdraw).value).toBe('')
          fireEvent.change(reasonBox(withdraw), { target: { value: `${i}回目の理由` } })
          fireEvent.click(button(withdraw, '取り下げる'))
          await waitFor(() => expect(made.state).toBe('withdrawn'))
          expect(posts(calls, '/withdrawal').at(-1)!.body?.reason).toBe(`${i}回目の理由`)
        }
        await settle()
        expect(flat(banner())).toContain(who.patientNumber)
        const sent = posts(calls).slice(before)
        expect(sent.length).toBeGreaterThanOrEqual(2)
        for (const c of sent) {
          expect(c.body?.patientId, c.path).toBe(who.patientId)
          if (c.body?.encounterId != null) expect(c.body.encounterId).toBe(encounterOf(who))
          expect(c.path.includes(`/${opened.reportId}/`) || c.path.includes(`/${made.followUpId}/`), `${c.path} が開いた報告・指示のものでない`).toBe(true)
        }
        expect([made.patientId, made.reportId]).toEqual([who.patientId, opened.reportId])
      }
    } catch (e) {
      throw new Error(`種 ${seed}、操作の列：${ops.join(' → ')}`, { cause: e })
    }
  })
})

// ======================================================================
// #1169（同じ検体かもしれない結果の取消を、対応の担当に見せる。リスクA）。実装より先に qa が足した。文は #1169 の【画面の設計】4節から写した。

describe('FS-9・FS-10・HZ-572 診察画面・検査結果の画面の「対応」の欄（#1169）', () => {
  const doubt = (confirmedByPhysician: boolean): Json => ({ specimenDoubt: { confirmedByPhysician } })
  const WAITING = '検体の確かめ待ち（医師）'
  const UNDONE = '同じ検体かもしれない結果の取消あり'
  const LINES = /連絡の前に医師に確かめる|伝え直しが要るか医師に確かめる|取消の知らせを確かめる|伝える前に検体を確かめる/
  const REASON = '医師が取消の知らせを確かめたと記録するまで、説明したと記録できません。'
  const NEXT = '「未確認の結果」の［知らせ］で記録してください。出ていなければ、「結果への対応」でこの指示を開いてください。'
  const EXPLAIN_NOW =
    '同じ検体かもしれない別の結果の取消を、医師がまだ確かめていないため、説明したとは記録できません。指示していません。「いま説明した」を外して指示だけを出し、「未確認の結果」の［知らせ］で確かめたと記録してから、説明を記録してください。'
  const tight = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, '')
  const has = (el: Element | null, part: string) => tight(el).includes(part.replace(/\s+/g, ''))

  it.each(places)('%s：状態の後に、その指示の印だけを出す（次の1行は出さない）。疑いのない指示には出さない', async (_place, open) => {
    serve(world({
      reports: [report('r-1', p1)],
      followUps: [
        followUp('f-calm', p1, 'r-1', phoneKind),
        followUp('f-wait', p1, 'r-1', guideKind, doubt(false)),
        followUp('f-seen', p1, 'r-1', { ...phoneKind, kindId: 'k-letter', code: 'letter', name: '手紙で連絡' }, { ...doubt(true), state: 'completed', completion: { occurredAt: '2026-12-16T02:20:00+00:00', method: 'letter' } }),
      ],
    }))
    show(physician)
    await open(p1)
    await waitFor(async () => expect(has(await article(), WAITING)).toBe(true))
    const text = tight(await article())
    expect([text.split(WAITING).length - 1, text.split(UNDONE).length - 1]).toEqual([1, 1])
    // それぞれの指示の名前と状態の後にある（疑いのない「電話で連絡」には付かない）
    expect(text).toMatch(new RegExp(`受診の案内.{0,20}対応待ち.{0,4}${WAITING}`))
    expect(text).toMatch(new RegExp(`手紙で連絡.{0,20}対応済み.{0,60}${UNDONE}`))
    expect(text).not.toMatch(LINES)
  })

  it('［受診時に説明したと記録する］：確かめ待ちの間は押せず、ボタンの後・メモの前に理由と次の道を出す。医師が確かめた後と、疑いのない指示では押せて、理由を出さない', async () => {
    const w = world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1', explainKind, doubt(false))] })
    const calls = serve(w)
    show(physician)
    await openX(p1)
    const opener = await within(await article()).findByRole('button', { name: '受診時に説明したと記録する' })
    expect((opener as HTMLButtonElement).disabled).toBe(true)
    fireEvent.click(opener)
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    const text = tight(await article())
    const at = ['受診時に説明したと記録する', REASON, NEXT, 'f-1のメモ'].map((p) => text.indexOf(p.replace(/\s+/g, '')))
    expect(at.every((n) => n >= 0), text).toBe(true)
    expect(at).toEqual([...at].sort((a, b) => a - b))
    expect(posts(calls)).toEqual([])

    for (const over of [doubt(true), { specimenDoubt: null }]) {
      cleanup()
      serve(world({ reports: [report('r-1', p1)], followUps: [followUp('f-1', p1, 'r-1', explainKind, over)] }))
      show(physician)
      await openX(p1)
      const button1 = await within(await article()).findByRole('button', { name: '受診時に説明したと記録する' })
      expect((button1 as HTMLButtonElement).disabled).toBe(false)
      expect(has(await article(), REASON)).toBe(false)
    }
  })

  it('説明の窓を開いた後に別の結果が取り消された（409）：同じ文を窓に出し、記録したと言わず、読み直して欄に注意と押せない理由を出す', async () => {
    const w: World = world({
      reports: [report('r-1', p1)],
      followUps: [followUp('f-1', p1, 'r-1', explainKind)],
      on: (m, path) => {
        if (m !== 'POST' || !path.endsWith('/actions')) return undefined
        Object.assign(w.followUps[0]!, doubt(false))
        return problem(409, 'lab-followup-specimen-doubt')
      },
    })
    const calls = serve(w)
    show(physician)
    await openX(p1)
    const dialog = await openExplain()
    fireEvent.click(button(dialog, '説明したと記録する'))
    await waitFor(() => expect(has(dialogNow(), REASON)).toBe(true))
    expect(document.body.textContent).not.toMatch(/記録しました/)
    expect(posts(calls)).toHaveLength(1)
    fireEvent.click(button(dialogNow(), 'やめる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(async () => expect(has(await article(), WAITING)).toBe(true))
    expect((within(await article()).getByRole('button', { name: '受診時に説明したと記録する' }) as HTMLButtonElement).disabled).toBe(true)
  })

  it('「いま説明した」が 409：指示していないことと次の道を出し、種類とメモを残す。チェックを外せば、そのまま指示だけを出せる', async () => {
    const w = world({
      reports: [report('r-1', p1, { state: 'pending' })],
      on: (m, path, body) => (m === 'POST' && path.endsWith('/follow-ups') && body.completeAtVisit === true ? problem(409, 'lab-followup-specimen-doubt') : undefined),
    })
    const calls = serve(w)
    show(physician)
    await openX(p1)
    const dialog = await confirmToNext()
    fireEvent.change(kindBox(dialog), { target: { value: 'k-explain' } })
    fireEvent.change(memoBox(dialog), { target: { value: '架空の説明のメモ' } })
    fireEvent.click(within(dialog).getByRole('checkbox', { name: /この受付/ }))
    fireEvent.click(button(dialog, '説明したと記録する'))
    await waitFor(() => expect(has(dialogNow(), EXPLAIN_NOW)).toBe(true))
    expect(document.body.textContent).not.toMatch(/指示しました|記録しました（/)
    expect([kindBox(dialogNow()).value, memoBox(dialogNow()).value]).toEqual(['k-explain', '架空の説明のメモ'])

    fireEvent.click(within(dialogNow()).getByRole('checkbox', { name: /この受付/ }))
    const send = button(dialogNow(), '指示する')
    expect(send.disabled).toBe(false)
    fireEvent.click(send)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const sent = posts(calls, '/follow-ups')
    expect(sent.map((c) => c.body!.completeAtVisit)).toEqual([true, false])
    expect(sent[1]!.body).toMatchObject({ patientId: 'p-1', kindId: 'k-explain', memo: '架空の説明のメモ' })
    expect(w.followUps.map((f) => f.state)).toEqual(['pending'])
  })

  it.each(places)('FS-11 %s：結果の表の指示に specimenDoubt の項目がない応答は「検査結果を読み込めませんでした」にし、疑いのない指示として出さない', async (_place, open) => {
    const lacking = followUp('f-1', p1, 'r-1', explainKind)
    delete lacking.specimenDoubt
    serve(world({ reports: [report('r-1', p1)], followUps: [lacking] }))
    show(physician)
    await open(p1)
    expect(await screen.findByText(/検査結果を読み込めませんでした/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: '受診時に説明したと記録する' })).toBeNull()
    expect(document.body.textContent).not.toContain('f-1 のメモ')
  })
})
