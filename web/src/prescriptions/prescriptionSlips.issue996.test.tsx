// #996（M3-12d 処方箋の画面：発行・再発行・交付・始末。リスクA）の画面の受入テスト（実装前）。テスト担当が実装より先に、実装者とは独立に書いた。
// 照らしたもの：docs/specs/prescription-slips.md 7.1・7.3・7.4・7.7・8節（API の形）、17節（画面の設計）、17.16 の PS-V の表。
// 偽の API で確かめる（jsdom）。幅・高さ・スクロール・PDF に関わる主張（PS-V1・V3・V5・V7・V9 と、ほかの行の「スクロールせずに見える」）は、この試験の範囲の外（通し試験）。
// 試験の名前の PS-V・HZ の ID は、その主張のうち expect で確かめた範囲だけを名乗る（docs/specs/ux-design-quality.md 4.2）。
// 設計メモに書いていないもの（推測した点。実装のときに名前を合わせる）：
//   (a) PS の左の面は role region「この受付の院外処方」、右の面は role region「印刷の前の見本」（見本 ps-screen.html の aria-label）。
//   (b) 紙の一覧の1枚は1つの要素にまとまり、その中に発行の番号と［控えを見る］が1つある。
//   (c) 印刷用の要素 #slip-print は index.html に置くか画面が作る。どちらでもよいよう、試験は同じ id の要素をすべて読む。
//   (d) 受付に処方が2つあるとき、処方のまとまりは見出し（「処方 第2版（院外）」）を押すと選べる（17.2 は「選んだまとまり（選択中）」とだけ書く）。
//   (e) 診察画面での処方の訂正・取消の操作（prescriptions-ui.md 10節の U-4）は、画面の設計も実装もまだない。17.5 の文を出すには要るので、
//       U-4 にあるボタンの名前（［取消にする］）と、今ある確定の窓・病名の取消の窓の形に合わせた（openMyCorrection・cancelPrescription に集めた）。
// 架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const doctor = { staffId: 'd-1', displayName: '試験 一郎' }
const clerkA = { staffId: 'c-1', displayName: '試験 事務子' }
const clerkB = { staffId: 'c-2', displayName: '試験 受付子' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female'; drug: string }

// 取り違えやすい組：同じ読みで、氏名の漢字・生年月日・患者IDが違う2人（P1・P1'）。
const taro: Patient = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', drug: '架空甲薬錠 5mg' }
const taro2: Patient = { patientId: 'p-2', patientNumber: '12357', name: '試験　太朗', nameKana: 'シケン　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male', drug: '架空乙薬錠 10mg' }
const all = [taro, taro2]

const num7 = (p: Patient) => p.patientNumber.padStart(7, '0')
const birth = (p: Patient) => `${p.birthDate.replaceAll('-', '/')}（満${p.age}歳）`
const encounterIdOf = (p: Patient) => `e-${p.patientId}`
const prescriptionIdOf = (p: Patient) => `rx-${p.patientId}`

const TODAY = '2026-12-15'
const TODAY_TEXT = '令和8年12月15日'

type Json = Record<string, unknown>

/** 8.1 の preview（6.8 の写しのうち、発行で決まる項目を除いたもの）。 */
function preview(p: Patient, over: Json = {}): Json {
  return {
    patient: { patientNumber: num7(p), name: p.name, birthDateText: `架空の和暦（${p.birthDate.slice(0, 4)}年）`, ageText: `満${p.age}歳`, sex: p.sex, relationship: 'insured' },
    insurance: { main: { insurerNumber: '06139998', symbol: '架空１', number: '1001', branch: '00' }, publicExpenses: [] },
    facility: { name: '架空内科クリニック', address: '架空県架空市１−１', phone: '000-0000-0000', prefectureCode: '13', scoreTableCode: '1', institutionCode: '0000000' },
    prescriber: { name: doctor.displayName, signatureMode: 'seal' },
    slipDate: TODAY,
    slipDateText: TODAY_TEXT,
    pages: [
      {
        pageNumber: 1,
        pageCount: 1,
        lines: [{ lineNo: 1, drugName: p.drug, quantityLabel: '1日分量', quantityText: '3錠（製剤量）', directionsText: '1回1錠（製剤量）　1日3回 毎食後　28日分', noteText: null }],
      },
    ],
    remarks: [],
    reissue: null,
    ...over,
  }
}

const reissueOf = (n: number, cause: string | null = null) => ({ cause, headline: `再発行（第${n}回）`, remark: `再発行（第${n}回）。同じ処方の、この紙より前に発行した処方箋は使用しないでください。` })

const digest = (c: string) => c.repeat(64)

/** 8.1 の処方1件（刷れる・一度も発行していない院外の第1版が既定）。 */
function rx(p: Patient, over: Json = {}): Json {
  return {
    prescriptionId: prescriptionIdOf(p),
    versionId: `v1-${p.patientId}`,
    versionNumber: 1,
    state: 'current',
    correctionInProgress: null,
    slipStatus: 'not-printed',
    printable: true,
    blockers: [],
    preview: preview(p),
    previewDigest: digest('a'),
    usePeriodElapsed: false,
    usePeriodLastDate: '2026-12-18',
    firstSlipAfterServiceDate: false,
    insuranceOutOfPeriod: false,
    finalized: { finalizedAt: '2026-12-15T00:40:00Z', finalizedBy: doctor },
    outdatedBy: null,
    slips: [],
    settlementRequired: false,
    newVersionPending: false,
    slipWaiver: null,
    ...over,
  }
}

const labelOf = (n: number) => `3F9A21C0-${n}`

/** 8.1 の発行1枚。既定は、第n回・第1版・今の紙・交付と始末の記録なし。 */
function slip(n: number, over: Json = {}): Json {
  return {
    slipId: `slip-${n}`,
    issueNumber: n,
    slipLabel: labelOf(n),
    versionNumber: 1,
    isCurrentVersion: true,
    status: 'current',
    issuedAt: `2026-12-15T01:2${n}:00Z`,
    issuedBy: clerkA,
    reissueCause: n === 1 ? null : 'lost',
    reissueReason: null,
    slipDate: TODAY,
    handover: null,
    settlement: null,
    insuranceChangedSincePrint: false,
    ...over,
  }
}

/** 8.1 の応答。 */
function slipsBody(p: Patient, prescriptions: Json[], over: Json = {}): Json {
  return { encounterId: encounterIdOf(p), patientId: p.patientId, serviceDate: TODAY, serviceDateIsToday: true, insurance: { state: 'ok' }, facilityProfile: 'ok', prescriptions, ...over }
}

/** 発行の応答（201 と、送り直しの 200）。 */
function issued(p: Patient, n = 1, over: Json = {}): Json {
  return {
    prescriptionId: prescriptionIdOf(p),
    patientId: p.patientId,
    encounterId: encounterIdOf(p),
    slipId: `slip-${n}`,
    issueNumber: n,
    slipDate: TODAY,
    usePeriodElapsed: false,
    insuranceOutOfPeriod: false,
    document: { schema: 1, formEdition: '2026-06-01', slipLabel: labelOf(n), issueNumber: n, ...preview(p, { reissue: n === 1 ? null : reissueOf(n, 'lost') }) },
    ...over,
  }
}

const statusLabels = { accepted: '受付済み', pre_examined: '予診済み', in_examination: '診察中', examination_finished: '診察終了', awaiting_billing: '会計待ち', settled: '会計済み', cancelled: '取消' }

function encounterRow(p: Patient, over: Json = {}): Json {
  return {
    encounterId: encounterIdOf(p),
    status: 'examination_finished',
    statusSequence: 4,
    revert: null,
    lastManualRevert: null,
    manualRevertCount: 0,
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: p.age,
    sex: p.sex,
    hasSameKana: true,
    hasActiveIdentityLink: false,
    acceptedAt: '2026-12-15T00:02:00Z',
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null },
    recordsAllVoided: false,
    prescriptionsAllCancelled: false,
    prescriptionSlipSettlementRequired: false,
    prescriptionSlipReissueRequired: false,
    appointmentId: null,
    labDueCount: 0,
    eligibility: 'verified',
    insuranceSelected: true,
    ...over,
  }
}

/** 1件の受付（GET /api/encounters/{id}。17.18 の R4）。 */
function encounterDetail(p: Patient, over: Json = {}): Json {
  return {
    encounterId: encounterIdOf(p),
    patientId: p.patientId,
    serviceDate: TODAY,
    acceptedAt: '2026-12-15T00:02:00Z',
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    status: 'examination_finished',
    statusSequence: 4,
    revert: null,
    manualRevertCount: 0,
    everExaminationFinished: true,
    openWork: [],
    insuranceSelection: null,
    eligibilityChecks: [],
    eligibility: 'none',
    ...over,
  }
}

const usage = { releaseId: 'u-1', source: 'ZERO架空マスタ', version: '2026.12.1', code: 'ZU0103', name: '1日3回 毎食後', timings: ['morning', 'noon', 'evening'], timesPerDay: 3, durationKind: 'days' }

type Reply = () => Response | Promise<Response>
type Call = { method: string; path: string; params: URLSearchParams; body: Json }

type Server = {
  /** 8.1（受付IDごと。試験の途中で差し替えてよい）。 */
  slips: Record<string, Reply>
  encounters: Record<string, Reply>
  /** 書き込みの応答。先頭から使う。 */
  issues: Reply[]
  handovers: Reply[]
  settlements: Reply[]
  waivers: Reply[]
  /** 8.4（患者IDごと）。 */
  patientSlips: Record<string, Reply>
  /** 7.5 の控え（slipId ごと。患者で分けたいときは試験が ID を変える）。 */
  copies: Record<string, Reply>
  /** 診察画面の処方の一覧（受付IDごと。prescriptions.md 7.3・15.7）と、訂正の確定・取消の応答。 */
  prescriptions: Record<string, Reply>
  finalizes: Reply[]
  cancels: Reply[]
  attention: Reply
  count: Reply
  rows: Json[]
  /** 今日の受付がなく、理由を選ばせる設定の患者（accessReason がないと 403）。 */
  reasonRequired: string[]
  /** App の試験だけ：セッションの答え。 */
  session: Session | null
}

function fakeServer(over: Partial<Server> = {}) {
  const server: Server = {
    slips: Object.fromEntries(all.map((p) => [encounterIdOf(p), () => json(slipsBody(p, [rx(p)]))])),
    encounters: Object.fromEntries(all.map((p) => [encounterIdOf(p), () => json(encounterDetail(p))])),
    issues: [],
    handovers: [],
    settlements: [],
    waivers: [],
    patientSlips: {},
    copies: {},
    prescriptions: {},
    finalizes: [],
    cancels: [],
    attention: () => json({ items: [] }),
    count: () => json({ count: 0 }),
    rows: all.map((p) => encounterRow(p)),
    reasonRequired: [],
    session: null,
    ...over,
  }
  const calls: Call[] = []
  const write = (queue: Reply[]) => queue.shift()?.() ?? json({}, 500)
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = new URL(String(input), 'http://localhost')
      const path = url.pathname
      const method = init?.method ?? 'GET'
      calls.push({ method, path, params: url.searchParams, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {} })
      const needsReason = (patientId: string) => server.reasonRequired.includes(patientId) && !url.searchParams.has('accessReason')

      if (path === '/api/auth/session') return server.session === null ? new Response('', { status: 401 }) : json(server.session)
      if (path.startsWith('/api/auth/')) return new Response(null, { status: 204 })
      if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (path === '/api/reception/status-labels') return json({ statusLabels, statusLabelsSource: 'default' })
      if (path === '/api/encounters') {
        return json({ serviceDate: TODAY, serverNow: '2026-12-15T01:42:00Z', listVersion: 'v1', statusLabels, statusLabelsSource: 'default', viewerStaffId: clerkA.staffId, items: server.rows })
      }
      if (path === '/api/encounters/refresh') return json({ changed: false, listVersion: 'v1', serverNow: '2026-12-15T01:43:00Z' })
      if (path === '/api/prescription-slips/attention/count') return server.count()
      if (path === '/api/prescription-slips/attention') return server.attention()

      const issue = /^\/api\/prescriptions\/([^/]+)\/slips$/.exec(path)
      if (issue && method === 'POST') return write(server.issues)
      if (/^\/api\/prescriptions\/[^/]+\/slip-waivers$/.test(path) && method === 'POST') return write(server.waivers)
      if (/^\/api\/prescription-slips\/[^/]+\/handover$/.test(path) && method === 'POST') return write(server.handovers)
      if (/^\/api\/prescription-slips\/[^/]+\/settlement$/.test(path) && method === 'POST') return write(server.settlements)

      const copy = /^\/api\/prescription-slips\/([^/]+)$/.exec(path)
      if (copy && method === 'GET') return server.copies[copy[1]]?.() ?? new Response('', { status: 404 })
      if (/^\/api\/prescriptions\/[^/]+\/finalize$/.test(path) && method === 'POST') return write(server.finalizes)
      if (/^\/api\/prescriptions\/[^/]+\/cancel$/.test(path) && method === 'POST') return write(server.cancels)
      const rxList = /^\/api\/encounters\/([^/]+)\/prescriptions$/.exec(path)
      if (rxList && method === 'GET') return server.prescriptions[rxList[1]]?.() ?? new Response('', { status: 404 })
      if (path === '/api/order-masters/usages') return json({ items: [usage] })

      const list = /^\/api\/encounters\/([^/]+)\/prescription-slips$/.exec(path)
      if (list) {
        if (server.reasonRequired.some((id) => list[1].endsWith(id)) && !url.searchParams.has('accessReason')) return problem(403, 'access-reason-required')
        return server.slips[list[1]]?.() ?? new Response('', { status: 404 })
      }
      const records = /^\/api\/encounters\/([^/]+)\/records$/.exec(path)
      if (records) return json({ encounterId: records[1], patientId: records[1].slice(2), finalizedVersions: [], myDrafts: [], otherDrafts: [] })
      const one = /^\/api\/encounters\/([^/]+)$/.exec(path)
      if (one) return server.encounters[one[1]]?.() ?? new Response('', { status: 404 })

      const m = /^\/api\/patients\/([^/]+)(\/.*)?$/.exec(path)
      if (m && method === 'GET') {
        if (needsReason(m[1])) return problem(403, 'access-reason-required')
        if (m[2] === '/prescription-slips') return server.patientSlips[m[1]]?.() ?? new Response('', { status: 404 })
        if (m[2] === '/insurances') return json({ patientId: m[1], insurances: [] })
        const p = all.find((x) => x.patientId === m[1])
        if (m[2] === undefined && p) {
          return json({
            patientId: p.patientId,
            patientNumber: p.patientNumber,
            name: p.name,
            nameKana: p.nameKana,
            birthDate: p.birthDate,
            age: p.age,
            sex: p.sex,
            hasSameKana: true,
            hasActiveIdentityLink: false,
            demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: clerkA },
            postalCode: null,
            address: null,
            phone: null,
            registeredAt: '2026-12-01T00:00:00Z',
            registeredBy: clerkA,
            identityLinks: [],
            pendingCorrectionReview: false,
            versions: [],
            identityLinkHistory: [],
          })
        }
      }
      return new Response('', { status: 404 })
    }),
  )
  const posts = (suffix: string) => calls.filter((c) => c.method === 'POST' && c.path.endsWith(suffix))
  const reads = (path: string) => calls.filter((c) => c.method === 'GET' && c.path === path)
  return { server, calls, posts, reads, slipReads: (p: Patient) => reads(`/api/encounters/${encounterIdOf(p)}/prescription-slips`).length }
}

const base = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'insurance.record.view']
const print = ['prescription.print', 'prescription.print.view']

function session(roles: string[], permissions: string[]): Session {
  return { userId: 'dev-x', displayName: clerkA.displayName, roles, permissions, idleTimeoutSeconds: 300 }
}

const clerk = session(['clerk'], [...base, ...print])
const physician = session(['physician'], [...base, ...print, 'order.confirm', 'order.confirm.view'])

function renderWorkspace(s: Session = clerk, patient: { patientId: string; accessReason: string | null } | null = null) {
  render(<Workspace session={s} patient={patient as never} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

// ---- 画面の読み方 ----

/** 空白を除いた文字（改行・字下げ・要素の切れ目に左右されずに照らす）。 */
const squeeze = (text: string | null | undefined) => (text ?? '').replace(/\s/g, '')

const printElements = () => Array.from(document.querySelectorAll('[id="slip-print"]'))
/** 印刷用の要素の中身。 */
const printText = () => squeeze(printElements().map((e) => e.textContent).join(''))

/** 画面の文字（印刷用の要素を除く）。 */
function screenText() {
  const copy = document.body.cloneNode(true) as HTMLElement
  for (const e of Array.from(copy.querySelectorAll('[id="slip-print"]'))) e.remove()
  return squeeze(copy.textContent)
}

const waitText = (text: string) => waitFor(() => expect(screenText()).toContain(squeeze(text)))
const expectIn = (el: HTMLElement, text: string) => expect(squeeze(el.textContent)).toContain(squeeze(text))
const expectNotIn = (el: HTMLElement, text: string) => expect(squeeze(el.textContent)).not.toContain(squeeze(text))

const pressable = (button: HTMLElement | null) => button !== null && !(button as HTMLButtonElement).disabled && button.getAttribute('aria-disabled') !== 'true'
const buttonIn = (el: HTMLElement, name: string | RegExp) => within(el).getByRole('button', { name })

const navigation = () => screen.getByRole('navigation', { name: '業務の行き先' })
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
const leftPane = () => screen.getByRole('region', { name: /この受付の院外処方/ })

const PRINT = '内容を確かめて印刷する'
const REISSUE = '再発行する'
const DIALOG_FIRST = '処方箋を印刷する'
const DIALOG_REISSUE = '処方箋を再発行する'
const DIALOG_AFTER = '処方箋を印刷しました'

async function openReception() {
  fireEvent.click(within(navigation()).getByRole('button', { name: '受付一覧' }))
  await screen.findByText(/時点の内容/)
  await act(async () => {})
}

/** 受付一覧の行を選び、帯の［処方箋を印刷する］で PS を開く（17.1 の入口1）。8.1 の応答は待たない。 */
async function clickSlipsFor(p: Patient) {
  await openReception()
  const rows = screen.getAllByRole('row').filter((r) => r.textContent?.includes(num7(p)))
  expect(rows).toHaveLength(1)
  fireEvent.click(rows[0])
  await waitFor(() => expect(band().textContent).toContain(num7(p)))
  fireEvent.click(buttonIn(band(), '処方箋を印刷する'))
}

async function openSlips(p: Patient) {
  await clickSlipsFor(p)
  await screen.findByRole('heading', { name: '処方箋' })
  await waitFor(() => expectIn(leftPane(), '刷れない理由'))
}

/** 窓を開き、中身（8.1 の読み直し）が出るまで待つ。 */
async function openDialog(button: string, title: string | RegExp) {
  await waitFor(() => expect(pressable(screen.getByRole('button', { name: button }))).toBe(true))
  fireEvent.click(screen.getByRole('button', { name: button }))
  const dialog = await screen.findByRole('dialog', { name: title })
  await waitFor(() => expectIn(dialog, '交付年月日'))
  await act(async () => {})
  return screen.getByRole('dialog', { name: title })
}

const pressPrint = (dialog: HTMLElement) => fireEvent.click(buttonIn(dialog, '印刷する'))

/** 紙の一覧の1枚（［控えを見る］を1つだけ含む、いちばん外の要素）。 */
const slipRow = (n: number) => slipRowOf(labelOf(n))

function slipRowOf(label: string): HTMLElement {
  for (const button of within(leftPane()).getAllByRole('button', { name: '控えを見る' })) {
    let el: HTMLElement = button
    while (el.parentElement !== null && within(el.parentElement).getAllByRole('button', { name: '控えを見る' }).length === 1 && el.parentElement !== leftPane()) el = el.parentElement
    if (el.textContent?.includes(label)) return el
  }
  throw new Error(`発行の番号 ${label} の紙の行がない`)
}

/** 届いた応答の扱い（読み取り・照らし・描画）が終わるまで待つ。「出ない」を確かめる前に使う。 */
const settle = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 50))
  })

/** フォーカスが、その文を含む要素にある（body に落ちていない）。 */
async function expectFocusOn(text: string) {
  await waitFor(() => {
    expect(document.activeElement).not.toBe(document.body)
    expect(squeeze(document.activeElement?.textContent)).toContain(squeeze(text))
  })
}

let prints: string[] = []

beforeEach(() => {
  prints = []
  const element = document.createElement('div')
  element.id = 'slip-print'
  document.body.append(element)
  // 印刷の画面を開いた時点の、印刷用の要素の中身を覚える
  vi.stubGlobal(
    'print',
    vi.fn(() => {
      prints.push(printText())
    }),
  )
})

afterEach(() => {
  cleanup()
  for (const e of printElements()) e.remove()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

async function afterPrint() {
  await act(async () => {
    window.dispatchEvent(new Event('afterprint'))
  })
}

const OTHER_PATIENT = '別の患者を開いたため、発行の結果を画面に出しませんでした。発行は記録されています。処方箋の画面を開き直して、紙の一覧を確かめてください。'
const UNKNOWN = '発行できたかどうか確かめられませんでした。'

describe('REQ-511 #996 患者の識別：別の患者の紙を刷らない・出さない（HZ-006・HZ-007・HZ-562。17.3 の2）', () => {
  it('PS-V2 (a)（偽の API）：P1 の発行の応答（201）が、同じ読みの P1\' を開いた後に届いても、印刷用の要素に置かず、印刷の画面を開かず、発行は記録されていると知らせる', async () => {
    const late = deferred<Response>()
    fakeServer({ issues: [() => late.promise] })
    renderWorkspace()
    await openSlips(taro)
    pressPrint(await openDialog(PRINT, DIALOG_FIRST))
    await waitText('発行しています…')

    await openSlips(taro2)
    await act(async () => late.resolve(json(issued(taro), 201)))

    await waitText(OTHER_PATIENT)
    expect(printText()).not.toContain(squeeze(taro.name))
    expect(printText()).not.toContain(squeeze(taro.drug))
    expect(prints).toEqual([])
    expect(screenText()).toContain(squeeze(taro2.drug))
    expect(screenText()).not.toContain(squeeze(taro.drug))
  })

  it('PS-V2 (b)（偽の API）：503 の後の［発行されたか確かめる］の応答（200）が、P1\' を開いた後に届いても同じ', async () => {
    const late = deferred<Response>()
    fakeServer({ issues: [() => problem(503, 'commit-outcome-unknown'), () => late.promise] })
    renderWorkspace()
    await openSlips(taro)
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    pressPrint(dialog)
    fireEvent.click(await screen.findByRole('button', { name: '発行されたか確かめる' }))

    await openSlips(taro2)
    await act(async () => late.resolve(json(issued(taro), 200)))

    await waitText(OTHER_PATIENT)
    expect(printText()).not.toContain(squeeze(taro.name))
    expect(prints).toEqual([])
    expect(screenText()).not.toContain(squeeze(taro.drug))
  })

  it('PS-V2 (c)（偽の API）：「発行しています…」の間に Esc で閉じ、閉じた後に届いた応答は、同じ患者でも置かず、PS を読み直す。閉じる前に、紙の一覧で確かめるよう書いてある', async () => {
    const late = deferred<Response>()
    const api = fakeServer({ issues: [() => late.promise] })
    renderWorkspace()
    await openSlips(taro)
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    pressPrint(dialog)
    await waitText('閉じても、発行は進んでいることがあります。閉じた後は、処方箋の画面の紙の一覧で確かめてください。')
    fireEvent.keyDown(document.activeElement ?? dialog, { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await expectFocusOn(PRINT)

    const before = api.slipReads(taro)
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [rx(taro, { slipStatus: 'printed', slips: [slip(1)], preview: preview(taro, { reissue: reissueOf(2) }) })]))
    await act(async () => late.resolve(json(issued(taro), 201)))

    await waitFor(() => expect(api.slipReads(taro)).toBeGreaterThan(before))
    await waitFor(() => expect(slipRow(1)).toBeTruthy())
    expect(printText()).toBe('')
    expect(prints).toEqual([])
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it.each([
    ['患者', { patientId: taro2.patientId }],
    ['受付', { encounterId: encounterIdOf(taro2) }],
    ['処方', { prescriptionId: prescriptionIdOf(taro2) }],
  ])('HZ-562：患者を切り替えていなくても、発行の応答の%sの ID だけが違えば、印刷用の要素に置かず、印刷の画面を開かない', async (_, over) => {
    const api = fakeServer({ issues: [() => json(issued(taro, 1, over), 201)] })
    renderWorkspace()
    await openSlips(taro)
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    const before = api.slipReads(taro)
    pressPrint(dialog)

    await waitFor(() => expect(api.slipReads(taro)).toBeGreaterThan(before))
    await act(async () => {})
    expect(api.posts('/slips')).toHaveLength(1)
    expect(printText()).toBe('')
    expect(prints).toEqual([])
  })

  it.each([
    ['8.1 の患者', 'slips', { patientId: taro2.patientId }],
    ['8.1 の受付', 'slips', { encounterId: encounterIdOf(taro2) }],
    ['受付1件の患者（17.18 の R4）', 'encounters', { patientId: taro2.patientId }],
    ['受付1件の受付（17.18 の R4）', 'encounters', { encounterId: encounterIdOf(taro2) }],
  ] as const)('HZ-006：%sの ID が開いている患者・受付と違えば、中身を出さず、読み込みの失敗の文を出し、刷らせない', async (_, which, over) => {
    const wrong = which === 'slips' ? slipsBody(taro, [rx(taro)], over) : encounterDetail(taro, over)
    const api = fakeServer()
    api.server[which][encounterIdOf(taro)] = () => json(wrong)
    renderWorkspace()
    await clickSlipsFor(taro)

    await waitText('処方箋の一覧を読み込めませんでした。')
    expect(screenText()).not.toContain(squeeze(taro.drug))
    expect(pressable(screen.queryByRole('button', { name: PRINT }))).toBe(false)
  })

  it('HZ-006：P1 の PS の読み込みが、P1\' の PS を開いた後に届いても、P1 の処方を出さない', async () => {
    const late = deferred<Response>()
    const api = fakeServer()
    api.server.slips[encounterIdOf(taro)] = () => late.promise
    renderWorkspace()
    await clickSlipsFor(taro)
    await waitText('処方箋の一覧を読み込んでいます…')
    await openSlips(taro2)
    await act(async () => late.resolve(json(slipsBody(taro, [rx(taro)]))))

    await waitText(taro2.drug)
    expect(screenText()).not.toContain(squeeze(taro.drug))
  })

  it('HZ-007・HZ-564：窓の先頭に対象の患者（氏名・カナ・患者ID・生年月日と年齢）が出て、同じ読みの別の患者は出ない。中身は 8.1 の preview だけで、保険と医療機関を別の口から集めない', async () => {
    const api = fakeServer()
    renderWorkspace()
    await openSlips(taro)
    const before = api.calls.length
    const dialog = await openDialog(PRINT, DIALOG_FIRST)

    for (const text of ['対象の患者：', taro.name, taro.nameKana, num7(taro), birth(taro)]) expectIn(dialog, text)
    for (const text of [taro2.name, num7(taro2), birth(taro2), taro2.drug]) expectNotIn(dialog, text)
    for (const text of [taro.drug, '3錠（製剤量）', '1回1錠（製剤量）　1日3回 毎食後　28日分', '06139998', '架空内科クリニック', doctor.displayName, TODAY_TEXT, 'A5']) expectIn(dialog, text)
    expect(api.calls.slice(before).filter((c) => c.path.endsWith('/insurances') || c.path.startsWith('/api/facility-profile'))).toEqual([])
    // 開いただけでは発行しない。Enter の既定も置かない（フォーカスは見出し）
    expect(api.posts('/slips')).toHaveLength(0)
    await waitFor(() => expect(document.activeElement?.textContent).toBe(DIALOG_FIRST))
  })
})

describe('REQ-511 #996 受付に処方が2つあるとき、選んだ処方の紙だけを見せ、刷り、始末する（17.2「処方が2つあるとき」。HZ-562）', () => {
  // 1つ目は taro.drug の第1版（既定）、2つ目は薬・版・要約値・紙の番号がどれも違う第2版（一度も刷らないまま訂正した処方）
  const SECOND_DRUG = '架空丙薬錠 2mg'
  const SECOND_LABEL = '7C10B2D4-1'
  const second = { ...taro, drug: SECOND_DRUG }
  const first = (over: Json = {}) => rx(taro, over)
  const other = (over: Json = {}) => rx(taro, { prescriptionId: 'rx-p-1-b', versionId: 'v2-p-1-b', versionNumber: 2, preview: preview(second), previewDigest: digest('b'), ...over })
  const issuedOther = () => {
    const body = issued(second, 1, { prescriptionId: 'rx-p-1-b', slipId: 'slip-b1' })
    return { ...body, document: { ...(body.document as Json), slipLabel: SECOND_LABEL } }
  }
  const otherSlip = (over: Json = {}) => slip(1, { slipId: 'slip-b1', slipLabel: SECOND_LABEL, versionNumber: 2, ...over })

  const rightPane = () => screen.getByRole('region', { name: /印刷の前の見本/ })

  /** 左の面で、処方のまとまりを見出しで選ぶ（ファイルの頭の (d)）。 */
  async function selectPrescription(heading: string, position: string) {
    const found = await waitFor(() => {
      const headings = within(leftPane()).getAllByText((_, e) => squeeze(e?.textContent).startsWith(squeeze(heading)))
      return headings[headings.length - 1]
    })
    fireEvent.click(found.closest<HTMLElement>('button, label, [role="option"], [role="row"], [role="tab"]') ?? found)
    await waitText(`対象：${heading}（院外）${position}`)
  }

  function twoPrescriptions(over: Partial<Server> = {}) {
    const api = fakeServer(over)
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [first(), other()]))
    return api
  }

  it.each([
    ['読み直しても2つとも残っている', [first(), other()]],
    ['窓を開くときの読み直しで、一度も刷っていない1つ目が取消されて一覧から消えている', [other()]],
  ])('HZ-562：2つ目を選ぶと、操作の帯・見本・窓が2つ目の処方になり、送る処方・版・previewDigest も、刷る紙も、渡したと記録する紙も2つ目のもの（%s）', async (_, reread) => {
    const api = twoPrescriptions({ issues: [() => json(issuedOther(), 201)], handovers: [() => json({ slipId: 'slip-b1', handedAt: '2026-12-15T01:22:00Z' })] })
    renderWorkspace()
    await openSlips(taro)
    // 開いたときは、刷れる処方のうち最初のもの
    await waitText('対象：処方 第1版（院外）2つのうち1つ目')
    expectIn(rightPane(), taro.drug)
    expectNotIn(rightPane(), SECOND_DRUG)

    await selectPrescription('処方 第2版', '2つのうち2つ目')
    expect(screenText()).not.toContain('2つのうち1つ目')
    expectIn(rightPane(), SECOND_DRUG)
    expectNotIn(rightPane(), taro.drug)

    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, reread))
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    expectIn(dialog, SECOND_DRUG)
    expectIn(dialog, '第2版')
    expectNotIn(dialog, taro.drug)
    expectNotIn(dialog, '第1版')

    api.server.slips[encounterIdOf(taro)] = () =>
      json(slipsBody(taro, reread.map((r) => (r.prescriptionId === 'rx-p-1-b' ? other({ slipStatus: 'printed', slips: [otherSlip()], preview: preview(second, { reissue: reissueOf(2) }), previewDigest: digest('c') }) : r))))
    pressPrint(dialog)
    await waitFor(() => expect(prints).toHaveLength(1))
    const [post] = api.posts('/slips')
    expect(post.path).toBe('/api/prescriptions/rx-p-1-b/slips')
    expect(post.body).toMatchObject({ patientId: taro.patientId, encounterId: encounterIdOf(taro), versionId: 'v2-p-1-b', previewDigest: digest('b') })
    expect(prints[0]).toContain(squeeze(SECOND_DRUG))
    expect(prints[0]).toContain(SECOND_LABEL)
    expect(prints[0]).not.toContain(squeeze(taro.drug))

    await afterPrint()
    const after = await screen.findByRole('dialog', { name: DIALOG_AFTER })
    expectIn(after, SECOND_LABEL)
    fireEvent.click(buttonIn(after, '渡したと記録する'))
    await waitFor(() => expect(api.posts('/handover')).toHaveLength(1))
    expect(api.posts('/handover')[0].path).toBe('/api/prescription-slips/slip-b1/handover')
    expect(api.posts('/slips')).toHaveLength(1)
  })

  it('HZ-562：2つ目の窓をやめて1つ目を選び直すと、窓の中身も送る版・previewDigest も1つ目に戻る（前に開いた窓の値が残らない）', async () => {
    const api = twoPrescriptions({ issues: [() => json(issued(taro), 201)] })
    renderWorkspace()
    await openSlips(taro)
    await selectPrescription('処方 第2版', '2つのうち2つ目')
    const stopped = await openDialog(PRINT, DIALOG_FIRST)
    expectIn(stopped, SECOND_DRUG)
    fireEvent.click(buttonIn(stopped, 'やめる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

    await selectPrescription('処方 第1版', '2つのうち1つ目')
    expectIn(rightPane(), taro.drug)
    expectNotIn(rightPane(), SECOND_DRUG)
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    expectIn(dialog, taro.drug)
    expectNotIn(dialog, SECOND_DRUG)
    pressPrint(dialog)
    await waitFor(() => expect(prints).toHaveLength(1))
    const posts = api.posts('/slips')
    expect(posts).toHaveLength(1)
    expect(posts[0].path).toBe(`/api/prescriptions/${prescriptionIdOf(taro)}/slips`)
    expect(posts[0].body).toMatchObject({ versionId: `v1-${taro.patientId}`, previewDigest: digest('a') })
    expect(prints[0]).not.toContain(squeeze(SECOND_DRUG))
  })

  it.each([
    ['2つ目の処方を選んでから', true],
    ['1つ目の処方を選んだまま（開いたとき）', false],
  ])('HZ-562：%s、2つ目の処方の紙の行で始末を記録すると、窓に出る発行の番号も、送る slipId も2つ目の紙のもの', async (_, select) => {
    const api = fakeServer({ settlements: [() => json({ slipId: 'slip-b1', settledAt: '2026-12-15T01:30:00Z', currentSlipSettled: true })] })
    api.server.slips[encounterIdOf(taro)] = () =>
      json(
        slipsBody(taro, [
          first({ slipStatus: 'printed', slips: [slip(1)], preview: preview(taro, { reissue: reissueOf(2) }) }),
          other({ slipStatus: 'printed', slips: [otherSlip()], preview: preview(second, { reissue: reissueOf(2) }) }),
        ]),
      )
    renderWorkspace()
    await openSlips(taro)
    if (select) await selectPrescription('処方 第2版', '2つのうち2つ目')
    fireEvent.click(buttonIn(slipRowOf(SECOND_LABEL), '始末を記録する'))
    const dialog = await screen.findByRole('dialog', { name: '今の紙の始末を記録する' })
    expectIn(dialog, SECOND_LABEL)
    expectNotIn(dialog, labelOf(1))
    fireEvent.click(within(dialog).getByRole('radio', { name: /回収した/ }))
    fireEvent.click(buttonIn(dialog, '始末を記録する'))
    await waitFor(() => expect(api.posts('/settlement')).toHaveLength(1))
    expect(api.posts('/settlement')[0].path).toBe('/api/prescription-slips/slip-b1/settlement')
    expect(api.posts('/settlement')[0].body).toMatchObject({ patientId: taro.patientId, encounterId: encounterIdOf(taro), outcome: 'retrieved' })
  })
})

describe('REQ-511 #996 控えは、開いている患者の、選んだ紙のものだけを出し、印刷用の要素に入れない（7.5・17.5・17.8。HZ-006・HZ-562・HZ-565）', () => {
  // 控えの薬名は見本（今の版）とも、ほかの回とも違う値にし、どの紙の控えが出ているかを薬名で見分ける
  const copyDrug = (n: number) => `架空控${n}号薬錠 9mg`
  const copyTitle = (n: number) => `控え（印刷用ではありません）第${n}回 発行の番号 ${labelOf(n)}`

  /** 7.5 の応答。 */
  const copyOf = (p: Patient, n: number, over: Json = {}): Json => ({
    ...slip(n, n === 1 ? { status: 'replaced' } : {}),
    prescriptionId: prescriptionIdOf(p),
    patientId: p.patientId,
    encounterId: encounterIdOf(p),
    printable: false,
    document: { schema: 1, formEdition: '2026-06-01', slipLabel: labelOf(n), issueNumber: n, ...preview({ ...p, drug: copyDrug(n) }, { reissue: n === 1 ? null : reissueOf(n, 'lost') }) },
    ...over,
  })

  /** P1 の第1回（置き換わった紙）と第2回（今の紙）がある受付。P1' は一度も発行していない。 */
  function withCopies(copies: Record<string, Reply>) {
    const api = fakeServer({ copies })
    api.server.slips[encounterIdOf(taro)] = () =>
      json(slipsBody(taro, [rx(taro, { slipStatus: 'printed', slips: [slip(1, { status: 'replaced' }), slip(2)], preview: preview(taro, { reissue: reissueOf(3) }) })]))
    return api
  }

  const openCopy = (n: number) => fireEvent.click(buttonIn(slipRow(n), '控えを見る'))
  const expectNoCopy = (n: number) => {
    expect(screenText()).not.toContain(squeeze(copyDrug(n)))
    expect(screenText()).not.toContain(squeeze(copyTitle(n)))
  }
  const expectNothingToPrint = () => {
    expect(printText()).toBe('')
    expect(prints).toEqual([])
  }

  it.each([
    ['P1\' の処方箋の画面を開いた後に届いても', false],
    ['P1\' を開く前に出ていても', true],
  ])('HZ-006・HZ-562：P1 の控えは、%s、同じ読みの P1\' の画面に出ない', async (_, shownBefore) => {
    const late = deferred<Response>()
    const api = withCopies({ 'slip-1': () => late.promise })
    renderWorkspace()
    await openSlips(taro)
    openCopy(1)
    await waitFor(() => expect(api.reads('/api/prescription-slips/slip-1')).toHaveLength(1))
    if (shownBefore) {
      await act(async () => late.resolve(json(copyOf(taro, 1))))
      await waitText(copyTitle(1))
      expect(screenText()).toContain(squeeze(copyDrug(1)))
    }

    await openSlips(taro2)
    if (!shownBefore) await act(async () => late.resolve(json(copyOf(taro, 1))))
    await settle()
    await waitText(taro2.drug)
    expectNoCopy(1)
    expect(screenText()).not.toContain(labelOf(1))
    expect(screenText()).not.toContain('控え（印刷用ではありません）')
    expectNothingToPrint()
  })

  it.each([
    ['患者', { patientId: taro2.patientId }],
    ['受付', { encounterId: encounterIdOf(taro2) }],
    ['処方', { prescriptionId: prescriptionIdOf(taro2) }],
    ['紙', { slipId: 'slip-2' }],
  ])('HZ-006・HZ-562：患者を切り替えていなくても、控えの応答の%sの ID だけが頼んだものと違えば出さない（合う応答なら出る）', async (_, over) => {
    const api = withCopies({ 'slip-1': () => json(copyOf(taro, 1, over)) })
    renderWorkspace()
    await openSlips(taro)
    openCopy(1)
    await waitFor(() => expect(api.reads('/api/prescription-slips/slip-1')).toHaveLength(1))
    await settle()
    expectNoCopy(1)
    expectNothingToPrint()

    api.server.copies['slip-1'] = () => json(copyOf(taro, 1))
    openCopy(1)
    await waitText(copyTitle(1))
    expect(screenText()).toContain(squeeze(copyDrug(1)))
  })

  it.each([
    ['逆の順（第2回、第1回）', [2, 1]],
    ['頼んだ順（第1回、第2回）', [1, 2]],
  ])('HZ-562：第1回の控え、第2回の控えを続けて開くと、応答が%sに届いても、後に選んだ第2回だけが出る', async (_, order) => {
    const late: Record<number, ReturnType<typeof deferred<Response>>> = { 1: deferred<Response>(), 2: deferred<Response>() }
    const api = withCopies({ 'slip-1': () => late[1].promise, 'slip-2': () => late[2].promise })
    renderWorkspace()
    await openSlips(taro)
    openCopy(1)
    await waitFor(() => expect(api.reads('/api/prescription-slips/slip-1')).toHaveLength(1))
    openCopy(2)
    await waitFor(() => expect(api.reads('/api/prescription-slips/slip-2')).toHaveLength(1))
    for (const n of order) {
      await act(async () => late[n].resolve(json(copyOf(taro, n))))
      await settle()
      expectNoCopy(1)
    }
    await waitText(copyTitle(2))
    expect(screenText()).toContain(squeeze(copyDrug(2)))
    expectNoCopy(1)
    expectNothingToPrint()
  })

  it('HZ-565（印刷用の要素だけ。印刷した見え方は PS-V7 の通し試験）：控えを開いても、そのまま印刷の画面を開こうとしても（beforeprint）、#slip-print は空のままで、画面は印刷を始めない', async () => {
    withCopies({ 'slip-2': () => json(copyOf(taro, 2)) })
    renderWorkspace()
    await openSlips(taro)
    openCopy(2)
    await waitText(copyTitle(2))
    expect(screenText()).toContain(squeeze(copyDrug(2)))
    expectNothingToPrint()
    await act(async () => {
      window.dispatchEvent(new Event('beforeprint'))
    })
    expectNothingToPrint()
    await afterPrint()
    expectNothingToPrint()
  })
})

describe('REQ-511 #996 印刷の後の訂正・取消を、医師と医事職員に知らせる（17.5「訂正の確定の直後」・17.9 の行の印。HZ-560・HZ-561）', () => {
  const SETTLE = '処方箋：古い紙の始末が要る'
  const PENDING = '処方箋：刷り待ち'

  // 4.3：prescriptionSlipReissueRequired は、始末が要るときも真（受付のどれかの処方で始末か刷り待ちが要る）
  const flags = {
    settle: { prescriptionSlipSettlementRequired: true, prescriptionSlipReissueRequired: true },
    pending: { prescriptionSlipSettlementRequired: false, prescriptionSlipReissueRequired: true },
  }

  it.each([
    ['始末が要る', '医事職員', clerk, taro, taro2, flags.settle, SETTLE, PENDING],
    ['始末が要る', '医師', physician, taro2, taro, flags.settle, SETTLE, PENDING],
    ['刷り待ちだけ', '医事職員', clerk, taro2, taro, flags.pending, PENDING, SETTLE],
    ['刷り待ちだけ', '医師', physician, taro, taro2, flags.pending, PENDING, SETTLE],
  ] as const)('HZ-561（印の文字と行だけ。注意の形は画面の確認）：%s受付の行の状態の列に、%sが見る受付一覧でその印だけが出て、両方とも偽の、同じ読みの別の患者の行には出ない', async (_kind, _role, viewer, marked, unmarked, over, shown, hidden) => {
    fakeServer({ rows: all.map((p) => encounterRow(p, p === marked ? over : {})) })
    renderWorkspace(viewer)
    await openReception()
    const rowOf = (p: Patient) => {
      const rows = screen.getAllByRole('row').filter((r) => r.textContent?.includes(num7(p)))
      expect(rows).toHaveLength(1)
      return rows[0]
    }
    await waitFor(() => expectIn(rowOf(marked), shown))
    const status = within(rowOf(marked)).getAllByRole('cell').filter((c) => c.textContent?.includes(statusLabels.examination_finished))
    expect(status).toHaveLength(1)
    expectIn(status[0], shown)
    expectNotIn(rowOf(marked), hidden)
    expectNotIn(rowOf(unmarked), '処方箋：')
  })

  // ---- 診察画面（訂正・取消の操作は、ファイルの頭の (e)） ----

  const examiner = session(['physician'], [...physician.permissions, 'record.physician.write', 'record.physician.write.view'])
  const line = {
    lineNo: 1, drugReleaseId: 'r-1', drugCode: 'ZX0001', drugName: taro.drug, drugSource: usage.source, drugVersion: usage.version,
    dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' }, unitLabel: '錠',
    usageReleaseId: usage.releaseId, usageCode: usage.code, usageName: usage.name, duration: { kind: 'days', value: '28' },
    note: '', availability: 'ok', total: null, totalRequired: false, totalUnits: [],
  }
  const review = {
    lineNo: 1,
    once: { amount: '1', unitLabel: '錠', per: 'once', substance: 'product', entered: true },
    daily: { amount: '3', unitLabel: '錠', per: 'daily', substance: 'product', entered: false },
    ingredient: { notConvertible: 'no-strength' },
    noteHasQuantity: false, blocking: [], total: null, totalRequired: false, totalQuantityCause: null,
  }
  const version = (n: number, dispensing: string, over: Json = {}): Json => ({
    prescriptionId: prescriptionIdOf(taro), versionId: `v${n}-${taro.patientId}`, versionNumber: n, encounterId: encounterIdOf(taro),
    correctionReason: n === 1 ? null : '架空の訂正の理由', correctionInProgress: null, author: doctor,
    finalizedAt: n === 1 ? '2026-12-15T00:40:00Z' : '2026-12-15T01:05:00Z', finalizedBy: doctor,
    copiedFrom: null, dispensing, lines: [line], acknowledgedNoteLines: [], ...over,
  })
  const prescriptionList = (over: Json) => () => json({ encounterId: encounterIdOf(taro), patientId: taro.patientId, finalized: [], cancelled: [], myDrafts: [], otherDrafts: [], ...over })

  async function openExam() {
    renderWorkspace(examiner)
    await openReception()
    fireEvent.click(screen.getAllByRole('row').filter((r) => r.textContent?.includes(num7(taro)))[0])
    await waitFor(() => expect(band().textContent).toContain(num7(taro)))
    fireEvent.click(buttonIn(band(), '診察画面を開く'))
    await screen.findByRole('heading', { name: /診察/ })
    return screen.findByRole('tabpanel', { name: /^処方/ })
  }

  /** 訂正の下書き（第2版。院外か院内）を開き、確定する。 */
  async function correctTo(api: ReturnType<typeof fakeServer>, dispensing: 'outside' | 'inside', affected: boolean) {
    const draft = {
      prescriptionId: prescriptionIdOf(taro), versionNumber: 2, attemptNumber: 1, revision: 2, base: version(1, 'outside'), correctionReason: '架空の訂正の理由',
      lastDraftedAt: '2026-12-15T01:04:00Z', copiedFrom: null, dispensing, complete: true, lines: [line], review: [review],
    }
    api.server.prescriptions[encounterIdOf(taro)] = prescriptionList({ finalized: [version(1, 'outside', { correctionInProgress: { author: doctor, versionNumber: 2 } })], myDrafts: [draft] })
    api.server.finalizes.push(() => {
      api.server.prescriptions[encounterIdOf(taro)] = prescriptionList({ finalized: [version(2, dispensing)] })
      return json({ prescriptionId: prescriptionIdOf(taro), versionId: 'v2-p-1', versionNumber: 2, finalizedAt: '2026-12-15T01:05:00Z', encounterStatus: 'examination_finished', printedSlipAffected: affected })
    })
    const panel = await openExam()
    fireEvent.click(await within(panel).findByRole('button', { name: /内容を確かめて.*確定する$/ }))
    fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: /処方/ }), /確定する$/))
    await waitFor(() => expect(api.posts('/finalize')).toHaveLength(1))
    expect(api.posts('/finalize')[0].path).toBe(`/api/prescriptions/${prescriptionIdOf(taro)}/finalize`)
  }

  /** 確定した処方（第1版）を取消にする。 */
  async function cancelPrescription(api: ReturnType<typeof fakeServer>, affected: boolean) {
    api.server.prescriptions[encounterIdOf(taro)] = prescriptionList({ finalized: [version(1, 'outside')] })
    api.server.cancels.push(() => {
      const cancellation = { cancelledVersionNumber: 1, cancelledAt: '2026-12-15T01:05:00Z', cancelledBy: doctor, cause: 'other', reason: '架空の取消の理由' }
      api.server.prescriptions[encounterIdOf(taro)] = prescriptionList({
        cancelled: [{ prescriptionId: prescriptionIdOf(taro), versionId: 'v1-p-1', lastVersionNumber: 1, finalizedAt: '2026-12-15T00:40:00Z', dispensing: 'outside', cancellation, lines: [line] }],
      })
      return json({ prescriptionId: prescriptionIdOf(taro), cancelledAt: '2026-12-15T01:05:00Z', encounterStatus: 'examination_finished', encounterPrescriptionsAllCancelled: true, printedSlipAffected: affected })
    })
    const panel = await openExam()
    fireEvent.click(await within(panel).findByRole('button', { name: '取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: /処方.*取消/ })
    fireEvent.click(within(dialog).getByRole('radio', { name: /その他/ }))
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '架空の取消の理由' } })
    fireEvent.click(buttonIn(dialog, '取消にする'))
    await waitFor(() => expect(api.posts('/cancel')).toHaveLength(1))
    expect(api.posts('/cancel')[0].body).toMatchObject({ patientId: taro.patientId, encounterId: encounterIdOf(taro), versionId: 'v1-p-1' })
  }

  // 「（第1回）」は、8.1 を読めるときだけ入る（17.5）。続く文は、版と操作で分ける
  const OLD_PAPER = '古い版の紙になりました。'
  const AFTER = {
    outside: '新しい紙を刷るか出さないかを決めてください。',
    inside: '院内処方になったので、新しい処方箋は刷りません。患者がすでに薬局で薬を受け取っていると、院内の薬と二重に渡ります。院内の薬を渡す前に、薬局で受け取っていないかを確かめ、古い紙の始末を医事職員に頼んでください。',
    cancelled: '古い紙の始末を医事職員に頼んでください。',
  }
  const run = (api: ReturnType<typeof fakeServer>, kind: keyof typeof AFTER, affected: boolean) => (kind === 'cancelled' ? cancelPrescription(api, affected) : correctTo(api, kind, affected))

  const kinds = [
    ['院外のまま訂正を確定した', 'outside'],
    ['院内へ訂正を確定した', 'inside'],
    ['取消にした', 'cancelled'],
  ] as const

  it.each(kinds)('HZ-560・HZ-561：刷った後に%s直後（printedSlipAffected が真）、診察画面にその操作に合う文だけが出て、確かめの窓を重ねず、［処方箋の画面を開く］でその患者・受付の処方箋の画面が開く', async (_, kind) => {
    const api = fakeServer()
    await run(api, kind, true)
    await waitFor(() => expect(screenText()).toMatch(new RegExp(`この処方の処方箋(（第[0-9]+回）)?は${OLD_PAPER}${AFTER[kind]}`)))
    // できない操作を頼まない（17.5）：ほかの操作の文が混ざらない
    if (kind !== 'outside') expect(screenText()).not.toContain(AFTER.outside)
    if (kind !== 'inside') expect(screenText()).not.toContain('院内処方になったので')
    expect(screen.queryByRole('dialog')).toBeNull()

    fireEvent.click(screen.getByRole('button', { name: '処方箋の画面を開く' }))
    await screen.findByRole('heading', { name: '処方箋' })
    await waitFor(() => expectIn(leftPane(), '刷れない理由'))
    expect(api.slipReads(taro)).toBeGreaterThan(0)
    expect(api.slipReads(taro2)).toBe(0)
  })

  it.each(kinds)('HZ-560・HZ-561：%sが、古くなった紙がない（printedSlipAffected が偽）なら、紙の文も［処方箋の画面を開く］も出さない', async (_, kind) => {
    const api = fakeServer()
    await run(api, kind, false)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await settle()
    expect(screenText()).not.toContain(OLD_PAPER)
    expect(screenText()).not.toContain('院内処方になったので')
    expect(screen.queryByRole('button', { name: '処方箋の画面を開く' })).toBeNull()
  })
})

describe('REQ-511 #996 発行：下見で見た中身をそのまま送り、1枚だけ刷って交付まで記録する（17.3・17.5）', () => {
  it('受入条件「発行 → 交付」：送る本文は窓の 8.1 の版と previewDigest。201 の document を置いてから印刷の画面を1回開き、閉じたら空にし、［渡したと記録する］が紙の行に残る', async () => {
    const api = fakeServer({ issues: [() => json(issued(taro), 201)], handovers: [() => json({ slipId: 'slip-1', handedAt: '2026-12-15T01:22:00Z' })] })
    renderWorkspace()
    await openSlips(taro)
    // 窓を開くときに読み直した値を送る（PS を開いたときの値ではない）
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [rx(taro, { previewDigest: digest('b') })]))
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [rx(taro, { slipStatus: 'printed', slips: [slip(1)], preview: preview(taro, { reissue: reissueOf(2) }), previewDigest: digest('c') })]))
    pressPrint(dialog)

    await waitFor(() => expect(prints).toHaveLength(1))
    const [post] = api.posts('/slips')
    expect(post.path).toBe(`/api/prescriptions/${prescriptionIdOf(taro)}/slips`)
    expect(post.body).toMatchObject({ patientId: taro.patientId, encounterId: encounterIdOf(taro), versionId: `v1-${taro.patientId}`, previewDigest: digest('b') })
    expect(post.body.requestId).toEqual(expect.stringMatching(/\S/))
    expect(post.body.reissue ?? null).toBeNull()
    expect(prints[0]).toContain(squeeze(taro.name))
    expect(prints[0]).toContain(squeeze(taro.drug))
    expect(prints[0]).toContain(labelOf(1))

    await afterPrint()
    expect(printText()).toBe('')
    const after = await screen.findByRole('dialog', { name: DIALOG_AFTER })
    expectIn(after, '第1回の処方箋を発行し、印刷の画面を開きました')
    expectIn(after, labelOf(1))

    api.server.slips[encounterIdOf(taro)] = () =>
      json(slipsBody(taro, [rx(taro, { slipStatus: 'printed', slips: [slip(1, { handover: { handedAt: '2026-12-15T01:22:00Z', handedBy: clerkA } })], preview: preview(taro, { reissue: reissueOf(2) }) })]))
    fireEvent.click(buttonIn(after, '渡したと記録する'))
    await waitText(`交付：記録あり 10:22 ${clerkA.displayName}`)
    const [handover] = api.posts('/handover')
    expect(handover.path).toBe('/api/prescription-slips/slip-1/handover')
    expect(handover.body).toMatchObject({ patientId: taro.patientId, encounterId: encounterIdOf(taro) })
    expect(api.posts('/slips')).toHaveLength(1)
  })

  it('二重に送る：［印刷する］を続けて押しても、発行の要求は1つで、応答を待つ間は押せない', async () => {
    const late = deferred<Response>()
    const api = fakeServer({ issues: [() => late.promise] })
    renderWorkspace()
    await openSlips(taro)
    const button = buttonIn(await openDialog(PRINT, DIALOG_FIRST), '印刷する')
    fireEvent.click(button)
    fireEvent.click(button)
    await waitText('発行しています…')
    expect(pressable(screen.queryByRole('button', { name: '印刷する' }))).toBe(false)
    expect(api.posts('/slips')).toHaveLength(1)
    await act(async () => late.resolve(json(issued(taro), 201)))
    await waitFor(() => expect(prints).toHaveLength(1))
    expect(api.posts('/slips')).toHaveLength(1)
  })

  it('権限がない：prescription.print・prescription.print.view のない職員には、受付一覧の［処方箋を印刷する］・左の列の入口・件数を出さず、件数の口を呼ばない', async () => {
    const api = fakeServer()
    renderWorkspace(session(['nurse'], base))
    await openReception()
    fireEvent.click(screen.getAllByRole('row').filter((r) => r.textContent?.includes(num7(taro)))[0])
    await waitFor(() => expect(band().textContent).toContain(num7(taro)))
    expect(within(band()).queryByRole('button', { name: '処方箋を印刷する' })).toBeNull()
    expect(within(navigation()).queryByRole('button', { name: /処方箋/ })).toBeNull()
    expect(screenText()).not.toContain('処方箋の対応')
    expect(api.calls.filter((c) => c.path.includes('prescription-slips'))).toEqual([])
  })

  it('入力が足りない：確定した院外処方のない受付では空の文を出し、刷る操作を出さない', async () => {
    const api = fakeServer()
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, []))
    renderWorkspace()
    await clickSlipsFor(taro)
    await waitText('この受付に、院外処方の確定したものはありません。')
    expect(pressable(screen.queryByRole('button', { name: PRINT }))).toBe(false)
  })
})

describe('REQ-511 #996 途中で失敗した：発行の結果が分からない・断られたときに、2枚目を黙って刷らない（17.3・17.4・17.6）', () => {
  it('PS-V17（503 の後）：［発行されたか確かめる］は、requestId も previewDigest も前と同じ本文で送り、200 の document を1回だけ刷る', async () => {
    const api = fakeServer({ issues: [() => problem(503, 'commit-outcome-unknown'), () => json(issued(taro), 200)] })
    renderWorkspace()
    await openSlips(taro)
    pressPrint(await openDialog(PRINT, DIALOG_FIRST))
    await waitText(UNKNOWN)
    expect(prints).toEqual([])
    // 確かめ直す間に中身が変わっていても、本文を差し替えない
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [rx(taro, { previewDigest: digest('f') })]))
    fireEvent.click(screen.getByRole('button', { name: '発行されたか確かめる' }))

    await waitFor(() => expect(prints).toHaveLength(1))
    const [first, second] = api.posts('/slips')
    expect(second.body).toEqual(first.body)
    expect(first.body.previewDigest).toBe(digest('a'))
    expect(prints[0]).toContain(squeeze(taro.name))
  })

  it('応答が来ないまま切れた後の送り直しも、同じ requestId・同じ本文で送る（2枚目にしない）', async () => {
    const api = fakeServer({
      issues: [
        () => {
          throw new TypeError('Failed to fetch')
        },
        () => json(issued(taro), 200),
      ],
    })
    renderWorkspace()
    await openSlips(taro)
    pressPrint(await openDialog(PRINT, DIALOG_FIRST))
    await waitFor(() => expect(pressable(screen.queryByRole('button', { name: /^(発行されたか確かめる|印刷する)$/ }))).toBe(true))
    expect(prints).toEqual([])
    fireEvent.click(screen.getByRole('button', { name: /^(発行されたか確かめる|印刷する)$/ }))
    await waitFor(() => expect(api.posts('/slips')).toHaveLength(2))
    const [first, second] = api.posts('/slips')
    expect(second.body).toEqual(first.body)
  })

  it('PS-V17・HZ-561・HZ-564：slip-already-issued で再発行の形に切り替わるとき、窓の中身・previewDigest・requestId が一緒に替わり、読み直したと知らせ、理由を選ぶまで送れない', async () => {
    const api = fakeServer({ issues: [() => problem(409, 'slip-already-issued', { issueNumber: 1, issuedAt: '2026-12-15T01:21:00Z', issuedBy: clerkB.staffId }), () => json(issued(taro, 2), 201)] })
    renderWorkspace()
    await openSlips(taro)
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    // 別の端末が第1回を刷り、同時に保険も選び直された
    api.server.slips[encounterIdOf(taro)] = () =>
      json(
        slipsBody(taro, [
          rx(taro, {
            slipStatus: 'printed',
            slips: [slip(1, { issuedBy: clerkB })],
            preview: preview(taro, { insurance: { main: { insurerNumber: '06139972', symbol: '架空９', number: '9009', branch: '01' }, publicExpenses: [] }, reissue: reissueOf(2) }),
            previewDigest: digest('d'),
          }),
        ]),
      )
    pressPrint(dialog)

    const switched = await screen.findByRole('dialog', { name: DIALOG_REISSUE })
    await waitFor(() => expectIn(switched, `すでに印刷されています（第1回 10:21 ${clerkB.displayName}）。もう1枚刷るなら、理由を選んで［再発行する］を押してください。刷る内容も読み直しました。もう一度確かめてください。`))
    expectIn(switched, '06139972')
    expectNotIn(switched, '06139998')
    expectIn(switched, '再発行（第2回）')
    expect(prints).toEqual([])
    expect(api.posts('/slips')).toHaveLength(1)
    expect(pressable(within(switched).queryByRole('button', { name: REISSUE }))).toBe(false)
    expectIn(switched, '再発行できない理由：理由を選んでいません')
    for (const radio of within(switched).getAllByRole('radio')) expect((radio as HTMLInputElement).checked).toBe(false)

    fireEvent.click(within(switched).getByRole('radio', { name: /患者が紛失した/ }))
    expectIn(switched, '前の処方箋が見つかったら使わないよう、患者に伝えてください。')
    fireEvent.click(buttonIn(switched, REISSUE))
    await waitFor(() => expect(prints).toHaveLength(1))
    const [first, second] = api.posts('/slips')
    expect(second.body.previewDigest).toBe(digest('d'))
    expect(second.body.requestId).not.toBe(first.body.requestId)
    expect(second.body.reissue).toMatchObject({ cause: 'lost' })
  })

  it('PS-V17：切り替えの読み直しで刷れなくなっていたら（previewDigest が null）、再発行の形にせず窓を閉じ、刷れない理由を出す', async () => {
    const api = fakeServer({ issues: [() => problem(409, 'slip-already-issued', { issueNumber: 1, issuedAt: '2026-12-15T01:21:00Z', issuedBy: clerkB.staffId })] })
    renderWorkspace()
    await openSlips(taro)
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    api.server.slips[encounterIdOf(taro)] = () =>
      json(
        slipsBody(taro, [rx(taro, { slipStatus: 'printed', slips: [slip(1)], printable: false, previewDigest: null, blockers: [{ code: 'insurance-selection-stale', lineNo: null }], preview: preview(taro, { reissue: reissueOf(2) }) })]),
      )
    pressPrint(dialog)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitText('選んだ保険が、後で直されたか取り消されています。')
    expect(prints).toEqual([])
  })

  it('PS-V11 (b)(d)（偽の API。文・フォーカス・別の端末の発行の知らせ）：slip-preview-changed では何も刷らず、窓を閉じて読み直し、何も発行していないことと、別の端末の第2回を知らせる', async () => {
    const printed = (slips: Json[], n: number, d: string) => slipsBody(taro, [rx(taro, { slipStatus: 'printed', slips, preview: preview(taro, { reissue: reissueOf(n) }), previewDigest: digest(d) })])
    const api = fakeServer({ issues: [() => problem(409, 'slip-preview-changed')] })
    api.server.slips[encounterIdOf(taro)] = () => json(printed([slip(1)], 2, 'a'))
    renderWorkspace()
    await openSlips(taro)
    const dialog = await openDialog(REISSUE, DIALOG_REISSUE)
    api.server.slips[encounterIdOf(taro)] = () => json(printed([slip(1, { status: 'replaced' }), slip(2, { issuedBy: clerkB })], 3, 'e'))
    fireEvent.click(within(dialog).getByRole('radio', { name: /紙が出なかった/ }))
    fireEvent.click(buttonIn(dialog, REISSUE))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const text = '窓を開いた後に、この処方箋に刷る内容（患者の情報・保険・医療機関の情報・交付年月日・再発行の回など）が変わりました。何も発行していません。新しい内容を確かめてから印刷してください。'
    await waitText(text)
    await waitText(`第2回が 10:22 に発行されています（${clerkB.displayName}）。もう1枚要るかを確かめてください。`)
    await expectFocusOn(text)
    expect(printText()).toBe('')
    expect(prints).toEqual([])
    expect(api.posts('/slips')).toHaveLength(1)
  })

  it('窓を開いている間に医師が取消した（prescription-cancelled。17.6 の R3）：窓を閉じて読み直し、処方が一覧から消えていても「取消されました。何も発行していません」を出してフォーカスを移す', async () => {
    const api = fakeServer({ issues: [() => problem(409, 'prescription-cancelled')] })
    renderWorkspace()
    await openSlips(taro)
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, []))
    pressPrint(dialog)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const text = 'この処方は取消されました。何も発行していません。処方箋は刷れません。'
    await waitText(text)
    await expectFocusOn(text)
    expect(prints).toEqual([])
  })

  it.each([
    ['刷れる版がある', [rx(taro, { versionId: 'v2-p-1', versionNumber: 2, previewDigest: digest('b') })], '処方が訂正されました（第2版）。何も発行していません。新しい内容を確かめてから印刷してください。'],
    ['処方が一覧から消えている', [], 'この処方は、院内処方に訂正されたか、取消されました。何も発行していません。処方箋は刷れません。'],
    [
      'ほかの刷れない理由がある',
      [rx(taro, { versionId: 'v2-p-1', versionNumber: 2, printable: false, previewDigest: null, blockers: [{ code: 'total-quantity-missing', lineNo: 1 }] })],
      '処方が訂正されました（第2版）。何も発行していません。下の「刷れない理由」を確かめてください。',
    ],
  ])('窓を開いている間に処方が訂正された（version-not-latest。%s）：窓を閉じ、読み直した結果に合う文を出す', async (_, next, text) => {
    const api = fakeServer({ issues: [() => problem(409, 'version-not-latest', { latestVersionNumber: 2 })] })
    renderWorkspace()
    await openSlips(taro)
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, next))
    pressPrint(dialog)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitText(text)
    expect(prints).toEqual([])
  })

  it('PS-V13 (a)(b)（偽の API）：送り直しで訂正中と分かったら、発行済みであることと刷れないことを出し、［印刷する］を出さない。訂正が破棄されたら同じ requestId で刷れ、確定していれば刷らずに一覧で確かめさせる', async () => {
    const correcting = () => problem(409, 'correction-in-progress', { author: doctor.staffId, issueNumber: 1, issuedAt: '2026-12-15T01:21:00Z', issuedBy: clerkA.staffId })
    for (const end of ['discarded', 'finalized'] as const) {
      prints = []
      const api = fakeServer({ issues: [() => problem(503, 'commit-outcome-unknown'), correcting, () => (end === 'discarded' ? json(issued(taro), 200) : problem(409, 'slip-not-current', { slipStatus: 'outdated' }))] })
      renderWorkspace()
      await openSlips(taro)
      pressPrint(await openDialog(PRINT, DIALOG_FIRST))
      api.server.slips[encounterIdOf(taro)] = () =>
        json(slipsBody(taro, [rx(taro, { slipStatus: 'printed', slips: [slip(1)], printable: false, previewDigest: null, correctionInProgress: { author: doctor, versionNumber: 2 }, blockers: [{ code: 'correction-in-progress', lineNo: null }], preview: preview(taro, { reissue: reissueOf(2) }) })]))
      fireEvent.click(await screen.findByRole('button', { name: '発行されたか確かめる' }))

      await waitText(`${clerkA.displayName}）が、紙は刷れません。医師（${doctor.displayName}）が処方を訂正中です。`)
      await waitText('第1回の処方箋は発行済みです')
      expect(screen.queryByRole('button', { name: '印刷する' })).toBeNull()
      expect(printText()).toBe('')
      expect(prints).toEqual([])

      fireEvent.click(screen.getByRole('button', { name: '印刷できるか確かめる' }))
      if (end === 'discarded') {
        await waitFor(() => expect(prints).toHaveLength(1))
        expect(prints[0]).toContain(labelOf(1))
      } else {
        await waitText('発行は済んでいますが、その後に処方か紙の状態が変わったため、紙は刷れません。紙の一覧で、今の状態を確かめてください。')
        expect(screen.queryByRole('dialog')).toBeNull()
        expect(prints).toEqual([])
      }
      const posts = api.posts('/slips')
      expect(posts).toHaveLength(3)
      expect(posts[1].body).toEqual(posts[0].body)
      expect(posts[2].body).toEqual(posts[0].body)
      cleanup()
      for (const e of printElements()) e.textContent = ''
    }
  })

  it('PS-V13（発行が残らなかった 503 の後）：訂正中の答えに issueNumber がなければ「発行していません。」で始め、発行済みとは書かない', async () => {
    const api = fakeServer({ issues: [() => problem(503, 'commit-outcome-unknown'), () => problem(409, 'correction-in-progress', { author: doctor.staffId })] })
    renderWorkspace()
    await openSlips(taro)
    pressPrint(await openDialog(PRINT, DIALOG_FIRST))
    api.server.slips[encounterIdOf(taro)] = () =>
      json(slipsBody(taro, [rx(taro, { printable: false, previewDigest: null, correctionInProgress: { author: doctor, versionNumber: 2 }, blockers: [{ code: 'correction-in-progress', lineNo: null }] })]))
    fireEvent.click(await screen.findByRole('button', { name: '発行されたか確かめる' }))
    await waitText(`発行していません。医師（${doctor.displayName}）が処方を訂正中です。`)
    expect(screenText()).not.toContain('発行済みです')
    expect(prints).toEqual([])
  })
})

describe('REQ-511 #996 PS-V15：患者の情報が印刷用の要素に残らない（17.8 の場面ごと。HZ-006）', () => {
  /** 発行の応答を受けて #slip-print に中身がある状態（afterprint はまだ起きていない）にする。 */
  async function printedApp() {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const api = fakeServer({ issues: [() => json(issued(taro), 201)], session: clerk })
    render(<App />)
    await screen.findByRole('region', { name: '開いている患者' })
    await act(async () => {})
    await openSlips(taro)
    pressPrint(await openDialog(PRINT, DIALOG_FIRST))
    await waitFor(() => expect(printText()).toContain(squeeze(taro.name)))
    return api
  }

  it('(a) 自動ロック', async () => {
    await printedApp()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(clerk.idleTimeoutSeconds * 1000 + 1000)
    })
    await screen.findByRole('dialog', { name: '画面ロック' })
    expect(printText()).toBe('')
  })

  it('(b) ログアウト', async () => {
    await printedApp()
    fireEvent.click(screen.getByRole('button', { name: 'ログアウト' }))
    await screen.findByLabelText('利用者ID')
    expect(printText()).toBe('')
  })

  it('(c) 別の患者を開く', async () => {
    await printedApp()
    await openSlips(taro2)
    expect(printText()).not.toContain(squeeze(taro.name))
    expect(printText()).toBe('')
  })

  it('(d) 手でのロック', async () => {
    await printedApp()
    fireEvent.click(screen.getByRole('button', { name: 'ロック' }))
    await screen.findByRole('dialog', { name: '画面ロック' })
    expect(printText()).toBe('')
  })

  it('(e) セッションの失効（読みが 401）', async () => {
    const api = await printedApp()
    api.server.slips[encounterIdOf(taro)] = () => new Response('', { status: 401 })
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    await screen.findByLabelText('利用者ID')
    expect(printText()).toBe('')
  })

  it('(f) PS を離れて同じ患者の基本情報へ移る', async () => {
    await printedApp()
    fireEvent.click(within(navigation()).getByRole('button', { name: '基本情報' }))
    await waitFor(() => expect(screen.queryByRole('region', { name: /この受付の院外処方/ })).toBeNull())
    expect(printText()).toBe('')
  })
})

describe('REQ-511 #996 紙の状態と、交付・始末・出さないの記録（17.5。HZ-560・HZ-561）', () => {
  /** 第1版で2枚刷り（第1回を始末）、第2版に訂正して2枚刷った受付：始末した紙・古い版の紙・置き換わった紙・今の紙が並ぶ。 */
  const four = () =>
    rx(taro, {
      versionId: 'v2-p-1',
      versionNumber: 2,
      slipStatus: 'printed',
      settlementRequired: true,
      outdatedBy: { at: '2026-12-15T01:05:00Z', by: doctor, kind: 'correction' },
      finalized: { finalizedAt: '2026-12-15T01:05:00Z', finalizedBy: doctor },
      preview: preview(taro, { reissue: reissueOf(5) }),
      slips: [
        slip(1, { isCurrentVersion: false, status: 'settled', settlement: { outcome: 'retrieved', note: null, settledAt: '2026-12-15T01:30:00Z', settledBy: clerkB } }),
        slip(2, { isCurrentVersion: false, status: 'outdated', handover: { handedAt: '2026-12-15T00:52:00Z', handedBy: clerkA } }),
        slip(3, { versionNumber: 2, status: 'replaced', reissueCause: 'correction' }),
        slip(4, { versionNumber: 2, status: 'current' }),
      ],
    })

  function withFour(over: Partial<Server> = {}) {
    const api = fakeServer(over)
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [four()]))
    return api
  }

  it('PS-V4（4つの言葉。白黒の見分けは画面の確認）：始末した紙・古い版の紙・置き換わった紙・今の紙が、紙ごとに文字で出て、交付の記録の有無が分かる', async () => {
    withFour()
    renderWorkspace()
    await openSlips(taro)
    const rows = { 1: '始末した紙（回収した）', 2: '古い版の紙（始末が要る）', 3: '再発行で置き換わった紙', 4: '今の紙' }
    for (const [n, words] of Object.entries(rows)) {
      const row = slipRow(Number(n))
      expectIn(row, `状態：${words}`)
      for (const other of Object.values(rows).filter((w) => w !== words)) expectNotIn(row, other)
    }
    expectIn(slipRow(2), `交付：記録あり 09:52 ${clerkA.displayName}`)
    expectIn(slipRow(4), '交付：記録がありません')
    expectNotIn(leftPane(), '手元にある')
    // 渡したと記録できるのは今の紙だけ。始末した紙には始末の操作がない
    expect(within(leftPane()).getAllByRole('button', { name: '渡したと記録する' })).toEqual([buttonIn(slipRow(4), '渡したと記録する')])
    expect(within(slipRow(1)).queryByRole('button', { name: '始末を記録する' })).toBeNull()
  })

  const WARNING = 'この紙は今の紙です。始末を記録すると、この処方の有効な処方箋がなくなります。'

  it.each([
    [2, '古い処方箋の始末を記録する', ['紙の状態：古い版の紙（この紙は第1版）', '今の処方は第2版（院外', '患者が持ち帰りました（交付 09:52', '薬局に連絡してください。'], false],
    [3, '前の紙の始末を記録する', ['この紙は再発行で置き換わった紙です。前の紙が見つかって返ってきたときに記録してください。', '交付の記録がありません。'], false],
    [4, '今の紙の始末を記録する', [WARNING], true],
  ] as const)('PS-V8（偽の API。第%i回）：始末の窓「%s」が、対象の患者・どの紙か・紙の状態を文字で出し、今の紙のときだけ有効な処方箋がなくなることを［始末を記録する］の前に出す', async (n, title, texts, warns) => {
    withFour()
    renderWorkspace()
    await openSlips(taro)
    fireEvent.click(buttonIn(slipRow(n), '始末を記録する'))
    const dialog = await screen.findByRole('dialog', { name: title })
    for (const text of [taro.name, num7(taro), birth(taro), `第${n}回`, labelOf(n), '記録した後は直せません', ...texts]) expectIn(dialog, text)
    const button = buttonIn(dialog, '始末を記録する')
    if (warns) {
      const warning = Array.from(dialog.querySelectorAll<HTMLElement>('*')).filter((e) => squeeze(e.textContent).includes(squeeze(WARNING))).at(-1)
      expect(warning).toBeTruthy()
      expect((warning as HTMLElement).compareDocumentPosition(button) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    } else expectNotIn(dialog, '有効な処方箋がなくなります')
    // 既定で選ばず、選ぶまで押せない
    for (const radio of within(dialog).getAllByRole('radio')) expect((radio as HTMLInputElement).checked).toBe(false)
    expect(pressable(button)).toBe(false)
    expectIn(dialog, '記録できない理由：回収したか、薬局に連絡したかを選んでいません')
  })

  it('始末：選んだ紙の slipId・開いている患者と受付・選んだ結果を1回だけ送り、結果が分からないときの送り直しは同じ本文。別の職員が先に記録していたら、そう知らせる', async () => {
    const api = withFour({
      settlements: [
        () => problem(503, 'commit-outcome-unknown'),
        () => problem(409, 'slip-already-settled', { settledBy: clerkB.staffId, settledAt: '2026-12-15T01:31:00Z' }),
      ],
    })
    renderWorkspace()
    await openSlips(taro)
    fireEvent.click(buttonIn(slipRow(2), '始末を記録する'))
    const dialog = await screen.findByRole('dialog', { name: '古い処方箋の始末を記録する' })
    fireEvent.click(within(dialog).getByRole('radio', { name: /薬局に連絡した/ }))
    const button = buttonIn(dialog, '始末を記録する')
    fireEvent.click(button)
    fireEvent.click(button)
    await waitFor(() => expect(api.posts('/settlement')).toHaveLength(1))
    expect(api.posts('/settlement')[0].path).toBe('/api/prescription-slips/slip-2/settlement')
    expect(api.posts('/settlement')[0].body).toMatchObject({ patientId: taro.patientId, encounterId: encounterIdOf(taro), outcome: 'pharmacy_notified' })

    const again = () => within(screen.getByRole('dialog')).queryByRole('button', { name: /始末を記録する|確かめる/ })
    await waitFor(() => expect(pressable(again())).toBe(true))
    fireEvent.click(again() as HTMLElement)
    await waitFor(() => expect(api.posts('/settlement')).toHaveLength(2))
    expect(api.posts('/settlement')[1].body).toEqual(api.posts('/settlement')[0].body)
    await waitText(`この紙は別の職員（${clerkB.displayName}）が先に始末を記録しました（10:31）。`)
  })

  it('PS-V18：今の紙を「回収した」で始末すると、有効な処方箋がなくなったと知らせ、ボタンは［再発行する］になり（［内容を確かめて印刷する］はない）、窓に理由の段がある', async () => {
    const one = (over: Json) => json(slipsBody(taro, [rx(taro, { preview: preview(taro, { reissue: reissueOf(2) }), ...over })]))
    const api = fakeServer({ settlements: [() => json({ slipId: 'slip-1', settledAt: '2026-12-15T01:30:00Z', currentSlipSettled: true })] })
    api.server.slips[encounterIdOf(taro)] = () => one({ slipStatus: 'printed', slips: [slip(1)] })
    renderWorkspace()
    await openSlips(taro)
    fireEvent.click(buttonIn(slipRow(1), '始末を記録する'))
    const dialog = await screen.findByRole('dialog', { name: '今の紙の始末を記録する' })
    fireEvent.click(within(dialog).getByRole('radio', { name: /回収した/ }))
    api.server.slips[encounterIdOf(taro)] = () => one({ slipStatus: 'not-printed', slips: [slip(1, { status: 'settled', settlement: { outcome: 'retrieved', note: null, settledAt: '2026-12-15T01:30:00Z', settledBy: clerkA } })] })
    fireEvent.click(buttonIn(dialog, '始末を記録する'))
    await waitText('この処方の処方箋で有効なものがなくなりました。患者に紙が要るなら［再発行する］で刷ってください。')
    expect(api.posts('/settlement')[0].body).toMatchObject({ outcome: 'retrieved' })
    // 完了の文を窓に残すか、閉じて PS に出すかは設計メモにない（どちらでもよい）
    const close = screen.queryByRole('button', { name: '閉じる' })
    if (close !== null) fireEvent.click(close)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(screen.queryByRole('button', { name: PRINT })).toBeNull()
    const reissue = await openDialog(REISSUE, DIALOG_REISSUE)
    expect(within(reissue).getAllByRole('radio')).toHaveLength(4)
  })

  it('交付：訂正中の処方の今の紙には、押す前から「渡さずに医師に確かめてください」を出し、409 slip-not-current なら古い版の紙になったと知らせて読み直す', async () => {
    const api = fakeServer({ handovers: [() => problem(409, 'slip-not-current', { slipStatus: 'outdated' })] })
    const body = rx(taro, { slipStatus: 'printed', slips: [slip(1)], printable: false, previewDigest: null, correctionInProgress: { author: doctor, versionNumber: 2 }, blockers: [{ code: 'correction-in-progress', lineNo: null }], preview: preview(taro, { reissue: reissueOf(2) }) })
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [body]))
    renderWorkspace()
    await openSlips(taro)
    expectIn(leftPane(), `医師（${doctor.displayName}）が処方を訂正中です。この紙を渡さずに医師に確かめてください。`)
    const before = api.slipReads(taro)
    fireEvent.click(buttonIn(slipRow(1), '渡したと記録する'))
    await waitText('この紙は古い版の紙になりました。渡さずに、処方箋の一覧を確かめてください。')
    await waitFor(() => expect(api.slipReads(taro)).toBeGreaterThan(before))
    expect(api.posts('/handover')).toHaveLength(1)
  })

  /** 院内へ訂正・取消した処方。第1回は渡した、第2回は交付の記録なし。保険も後で直されている（刷らない処方の保険の理由は出さない）。 */
  const stopped = (over: Json, slips = [slip(1, { isCurrentVersion: false, status: 'outdated', handover: { handedAt: '2026-12-15T00:52:00Z', handedBy: clerkA } }), slip(2, { isCurrentVersion: false, status: 'outdated' })]) =>
    rx(taro, { printable: false, previewDigest: null, slipStatus: 'not-printed', slips, settlementRequired: slips.some((s) => s.status === 'outdated'), preview: preview(taro, { reissue: reissueOf(3) }), insuranceOutOfPeriod: true, ...over })

  it.each([
    ['院内へ訂正', { versionNumber: 2, blockers: [{ code: 'not-outside-dispensing', lineNo: null }, { code: 'insurance-selection-stale', lineNo: null }], outdatedBy: { at: '2026-12-15T01:05:00Z', by: doctor, kind: 'correction' } }, '処方 第2版（院内）', '院内処方に訂正されています。処方箋は刷れません。', '院内で薬を渡すので、この紙が薬局で使われると薬が二重に渡ります。'],
    ['取消', { state: 'cancelled', blockers: [{ code: 'prescription-cancelled', lineNo: null }, { code: 'insurance-selection-stale', lineNo: null }], outdatedBy: { at: '2026-12-15T01:05:00Z', by: doctor, kind: 'cancellation' } }, '処方 第1版', 'この処方は取消されています。処方箋は刷れません。', '処方が取消され、次の紙は古い版の紙になりました。'],
  ])('PS-V10（偽の API。入口は受付一覧だけ。1366×768 の見え方と、ほかの2つの入口は通し試験）HZ-560・HZ-561：%sした処方は、院外と出さず、理由は1行だけ、紙ごとに始末の案内が出て、刷る操作と見本がなく、始末は記録できる', async (_, over, heading, reason, notice) => {
    const api = fakeServer({ settlements: [() => json({ slipId: 'slip-1', settledAt: '2026-12-15T01:30:00Z', currentSlipSettled: false })] })
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [stopped(over)]))
    renderWorkspace()
    await openSlips(taro)
    expectIn(leftPane(), heading)
    expectIn(leftPane(), reason)
    expectIn(leftPane(), notice)
    expect(screenText()).not.toContain('（院外）')
    expect(screenText()).not.toContain('選んだ保険が、後で直されたか')
    expect(screenText()).not.toContain('保険の有効期間の外')
    expectIn(leftPane(), `第1回（発行の番号 ${labelOf(1)}）：患者が持ち帰りました（交付 09:52 ${clerkA.displayName}）。薬局に連絡してください。`)
    expectIn(leftPane(), `第2回（発行の番号 ${labelOf(2)}）：交付の記録がありません。紙が手元になければ薬局に連絡してください。`)
    expect(screen.queryByRole('button', { name: PRINT })).toBeNull()
    expect(screen.queryByRole('button', { name: REISSUE })).toBeNull()
    expect(screenText()).not.toContain(squeeze(taro.drug))
    expect(screenText()).toContain('刷る処方箋はありません')

    fireEvent.click(buttonIn(slipRow(1), '始末を記録する'))
    const dialog = await screen.findByRole('dialog', { name: '古い処方箋の始末を記録する' })
    fireEvent.click(within(dialog).getByRole('radio', { name: /薬局に連絡した/ }))
    api.server.slips[encounterIdOf(taro)] = () =>
      json(slipsBody(taro, [stopped(over, [slip(1, { isCurrentVersion: false, status: 'settled', settlement: { outcome: 'pharmacy_notified', note: null, settledAt: '2026-12-15T01:30:00Z', settledBy: clerkA } }), slip(2, { isCurrentVersion: false, status: 'outdated' })])]))
    fireEvent.click(buttonIn(dialog, '始末を記録する'))
    await waitFor(() => expectNotIn(leftPane(), `第1回（発行の番号 ${labelOf(1)}）：`))
    expectIn(leftPane(), `第2回（発行の番号 ${labelOf(2)}）：交付の記録がありません。`)
  })

  /** 訂正の後の版（第2版）をまだ刷っていない処方。 */
  const pending = (over: Json = {}) =>
    rx(taro, {
      versionId: 'v2-p-1',
      versionNumber: 2,
      newVersionPending: true,
      slips: [slip(1, { isCurrentVersion: false, status: 'settled', settlement: { outcome: 'retrieved', note: null, settledAt: '2026-12-15T01:30:00Z', settledBy: clerkA } })],
      preview: preview(taro, { reissue: reissueOf(2, 'correction') }),
      ...over,
    })
  const WAIVE = 'この版の処方箋を出さないと記録する'

  it('刷り待ち：医事職員には医師に確かめるよう出し、出さないの記録の操作は出さない。刷るときは理由を選ばせず、訂正の後の版として cause=correction で送る', async () => {
    const api = fakeServer({ issues: [() => json(issued(taro, 2), 201)] })
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [pending()]))
    renderWorkspace()
    await openSlips(taro)
    expectIn(leftPane(), '訂正の後の版（第2版）の処方箋をまだ刷っていません。刷るか出さないかを医師に確かめてください。')
    expect(screen.queryByRole('button', { name: WAIVE })).toBeNull()
    const dialog = await openDialog(PRINT, '処方箋を印刷する（訂正の後の版）')
    expectIn(dialog, '処方の訂正による再発行（第1版 → 第2版）')
    expect(within(dialog).queryAllByRole('radio')).toHaveLength(0)
    pressPrint(dialog)
    await waitFor(() => expect(prints).toHaveLength(1))
    expect(api.posts('/slips')[0].body).toMatchObject({ versionId: 'v2-p-1', reissue: { cause: 'correction' } })
  })

  it('出さないの記録：医師は理由を選んで記録でき、選ぶまで押せない。記録の後に医事職員が刷るときは、医師に確かめたとチェックするまで押せず、waiverAcknowledged を送る', async () => {
    const api = fakeServer({ waivers: [() => json({ prescriptionId: prescriptionIdOf(taro), versionId: 'v2-p-1', recordedAt: '2026-12-15T02:02:00Z' })], issues: [() => json(issued(taro, 2), 201)] })
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [pending()]))
    renderWorkspace(physician)
    await openSlips(taro)
    fireEvent.click(screen.getByRole('button', { name: WAIVE }))
    const waive = await screen.findByRole('dialog', { name: WAIVE })
    for (const text of [taro.name, num7(taro), '記録は取り消せません']) expectIn(waive, text)
    expect(pressable(buttonIn(waive, '出さないと記録する'))).toBe(false)
    fireEvent.click(within(waive).getByRole('radio', { name: /この版の紙を患者に渡さない/ }))
    const waived = pending({ newVersionPending: false, slipWaiver: { reason: 'not_handed_to_patient', note: null, recordedAt: '2026-12-15T02:02:00Z', recordedBy: doctor } })
    api.server.slips[encounterIdOf(taro)] = () => json(slipsBody(taro, [waived]))
    fireEvent.click(buttonIn(waive, '出さないと記録する'))
    await waitText(`医師（${doctor.displayName}）がこの版の処方箋を出さないと記録しました（11:02。`)
    expect(api.posts('/slip-waivers')).toHaveLength(1)
    expect(api.posts('/slip-waivers')[0].body).toMatchObject({ patientId: taro.patientId, encounterId: encounterIdOf(taro), versionId: 'v2-p-1', reason: 'not_handed_to_patient' })
    cleanup()

    renderWorkspace(clerk)
    await openSlips(taro)
    const dialog = await openDialog(PRINT, '処方箋を印刷する（訂正の後の版）')
    expectIn(dialog, `医師（${doctor.displayName}）がこの版の処方箋を出さないと記録しています`)
    expect(pressable(buttonIn(dialog, '印刷する'))).toBe(false)
    expectIn(dialog, '印刷できない理由：医師に確かめたことにチェックしていません')
    fireEvent.click(within(dialog).getByRole('checkbox', { name: '医師に確かめ、刷ることにした' }))
    pressPrint(dialog)
    await waitFor(() => expect(prints).toHaveLength(1))
    expect(api.posts('/slips')[0].body).toMatchObject({ waiverAcknowledged: true })
  })
})

describe('REQ-511 #996 刷れない理由・使用期間・古い処方の知らせ（17.3・17.4・17.6）', () => {
  it('PS-V12：slip-frame-too-long が先頭に出て、行の理由は補助の1行にまとまり、医師に補足の訂正を頼まない。［内容を確かめて印刷する］は押せない', async () => {
    const api = fakeServer()
    api.server.slips[encounterIdOf(taro)] = () =>
      json(slipsBody(taro, [rx(taro, { printable: false, previewDigest: null, blockers: [{ code: 'line-too-long-for-slip', lineNo: 1 }, { code: 'line-too-long-for-slip', lineNo: 3 }, { code: 'slip-frame-too-long', lineNo: null }, { code: 'insurance-not-selected', lineNo: null }] })]))
    renderWorkspace()
    await openSlips(taro)
    const text = squeeze(leftPane().textContent)
    const order = ['医療機関の所在地・患者の氏名・備考が長く、処方の欄に入る量が足りません。', '行1・行3 も1枚に収まりませんが、上の理由を直すと収まることがあります。', 'この受付の保険が選ばれていません。'].map((s) => text.indexOf(squeeze(s)))
    expect(order).toEqual([...order].sort((a, b) => a - b))
    expect(order[0]).toBeGreaterThanOrEqual(0)
    expect(text).not.toContain('医師に、補足を短くする訂正を頼んでください')
    expect(pressable(screen.queryByRole('button', { name: PRINT }))).toBe(false)
  })

  it('PS-V11 (a)(c)（偽の API。注意の有無と文）：使用期間を過ぎた再発行は、押す前に窓で薬局が受け付けないと出し（刷ることは止めない）、過ぎていなければ注意でなく最後の日を出す。保険の有効期間の外は処方ごとの値で出す', async () => {
    const reissue = (over: Json) => slipsBody(taro, [rx(taro, { slipStatus: 'printed', slips: [slip(1)], preview: preview(taro, { reissue: reissueOf(2), slipDate: '2026-12-10', slipDateText: '令和8年12月10日' }), ...over })])
    const api = fakeServer()
    api.server.slips[encounterIdOf(taro)] = () => json(reissue({ usePeriodElapsed: true, usePeriodLastDate: '2026-12-13', insuranceOutOfPeriod: false }))
    renderWorkspace()
    await openSlips(taro)
    // PS の知らせには出さない（17.4）
    expect(screenText()).not.toContain('使用期間を過ぎています')
    let dialog = await openDialog(REISSUE, DIALOG_REISSUE)
    expectIn(dialog, '使用期間を過ぎています（交付年月日 令和8年12月10日。4日以内）。再発行しても、この処方箋は薬局で受け付けられません。刷る前に医師に相談してください。')
    expectNotIn(dialog, '2026/12/13')
    expectNotIn(dialog, '保険の有効期間の外です')
    fireEvent.click(within(dialog).getByRole('radio', { name: /患者が紛失した/ }))
    expect(pressable(buttonIn(dialog, REISSUE))).toBe(true)
    fireEvent.click(buttonIn(dialog, 'やめる'))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

    api.server.slips[encounterIdOf(taro)] = () => json(reissue({ usePeriodElapsed: false, usePeriodLastDate: '2026-12-13', insuranceOutOfPeriod: true }))
    dialog = await openDialog(REISSUE, DIALOG_REISSUE)
    expectNotIn(dialog, '使用期間を過ぎています')
    expectIn(dialog, '薬局に出せるのは 2026/12/13（日）までです。')
    expectIn(dialog, '保険の有効期間の外です（交付年月日の時点）')
  })
})

describe('REQ-511 #996 前の日の受付・対応待ちの一覧（17.9・17.9a。HZ-561）', () => {
  const OLD = 'e-old-p-1'
  const oldEncounter = { encounterId: OLD, serviceDate: '2026-12-11', acceptedAt: '2026-12-11T01:12:00Z' }
  const history = (p: Patient, encounterId: string) => ({
    patientId: p.patientId,
    encounters: [
      {
        encounterId,
        serviceDate: '2026-12-11',
        acceptedAt: '2026-12-11T01:12:00Z',
        departmentName: '内科',
        attendingPhysician: doctor,
        prescriptions: [
          {
            prescriptionId: prescriptionIdOf(p),
            versionNumber: 1,
            state: 'current',
            dispensing: 'outside',
            slipCount: 1,
            lastSlip: { issueNumber: 1, slipLabel: labelOf(1), issuedAt: '2026-12-11T01:50:00Z', slipDate: '2026-12-11', status: 'current', handover: 'recorded' },
            settlementRequired: false,
            newVersionPending: false,
          },
        ],
      },
    ],
    truncated: false,
  })
  const reason = { patientId: taro.patientId, accessReason: 'document_preparation' }

  /** 今日の受付がなく、開く理由を選ばせる設定の患者 taro の、前の日の受付。 */
  function pastServer(prescription: Json, over: Partial<Server> = {}) {
    const api = fakeServer({ rows: [encounterRow(taro2)], reasonRequired: [taro.patientId], ...over })
    api.server.patientSlips[taro.patientId] = () => json(history(taro, OLD))
    api.server.slips[OLD] = () => json(slipsBody(taro, [prescription], { encounterId: OLD, serviceDate: '2026-12-11', serviceDateIsToday: false }))
    api.server.encounters[OLD] = () => json(encounterDetail(taro, oldEncounter))
    return api
  }

  async function openPast() {
    fireEvent.click(await within(navigation()).findByRole('button', { name: 'この患者の処方箋' }))
    await screen.findByRole('heading', { name: 'この患者の処方箋' })
    const row = (await screen.findAllByRole('row')).find((r) => r.textContent?.includes('2026/12/11'))
    if (row === undefined) throw new Error('前の日の受付の行がない')
    return row
  }

  it('PS-V16 (a)（偽の API。1366×768 の見え方・3行の状態・(b) は通し試験）：患者から辿って前の日の受付を開き、開いた理由を渡したまま再発行でき、理由を聞き直さない', async () => {
    const api = pastServer(rx(taro, { slipStatus: 'printed', slips: [slip(1, { issuedAt: '2026-12-11T01:50:00Z' })], preview: preview(taro, { reissue: reissueOf(2) }) }), {
      issues: [() => json(issued(taro, 2, { encounterId: OLD }), 201)],
    })
    renderWorkspace(clerk, reason)
    const row = await openPast()
    for (const text of ['2026/12/11', '第1版（院外）', '第1回', labelOf(1), '今の紙', '記録あり']) expectIn(row, text)
    expect(screenText()).not.toContain(squeeze(taro.drug))
    fireEvent.click(row)
    fireEvent.click(screen.getByRole('button', { name: '処方箋の画面を開く' }))
    await waitText('（本日の受付ではありません）')
    await waitText('2026/12/11')
    const dialog = await openDialog(REISSUE, DIALOG_REISSUE)
    expectIn(dialog, '（本日の受付ではありません）')
    fireEvent.click(within(dialog).getByRole('radio', { name: /患者が紛失した/ }))
    fireEvent.click(buttonIn(dialog, REISSUE))
    await waitFor(() => expect(prints).toHaveLength(1))
    expect(api.posts('/slips')[0].body).toMatchObject({ accessReason: 'document_preparation', encounterId: OLD, patientId: taro.patientId, reissue: { cause: 'lost' } })
    expect(screen.queryByRole('dialog', { name: /この患者を開く理由/ })).toBeNull()
  })

  it('PS-V20（偽の API。スクロールせずに見えることは通し試験）HZ-561：前の日の受付の処方を初めて刷るとき、PS と窓に受付の日の入った注意が出て、チェックするまで押せない。刷ったら注意が消え、今日の受付では出ない', async () => {
    const api = pastServer(rx(taro, { firstSlipAfterServiceDate: true }), { issues: [() => json(issued(taro, 1, { encounterId: OLD }), 201)] })
    renderWorkspace(clerk, reason)
    fireEvent.click(await openPast())
    fireEvent.click(screen.getByRole('button', { name: '処方箋の画面を開く' }))
    const notice = 'この処方は 2026/12/11（金）の受付のもので、処方箋をまだ一度も発行していません。'
    await waitFor(() => expectIn(leftPane(), notice))
    const dialog = await openDialog(PRINT, DIALOG_FIRST)
    expectIn(dialog, notice)
    expectIn(dialog, `今刷ると、交付年月日が今日（${TODAY_TEXT}）の新しい処方箋になり`)
    expect(pressable(buttonIn(dialog, '印刷する'))).toBe(false)
    expectIn(dialog, '印刷できない理由：医師に確かめたことにチェックしていません')
    fireEvent.click(within(dialog).getByRole('checkbox', { name: '医師に確かめ、刷ることにした' }))
    api.server.slips[OLD] = () => json(slipsBody(taro, [rx(taro, { slipStatus: 'printed', slips: [slip(1)], preview: preview(taro, { reissue: reissueOf(2) }) })], { encounterId: OLD, serviceDate: '2026-12-11', serviceDateIsToday: false }))
    pressPrint(dialog)
    await waitFor(() => expect(prints).toHaveLength(1))
    await afterPrint()
    fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: DIALOG_AFTER }), /後で渡す/))
    await waitFor(() => expect(slipRow(1)).toBeTruthy())
    expect(screenText()).not.toContain('処方箋をまだ一度も発行していません')

    await openSlips(taro2)
    const today = await openDialog(PRINT, DIALOG_FIRST)
    expectNotIn(today, '処方箋をまだ一度も発行していません')
    expect(within(today).queryByRole('checkbox')).toBeNull()
    expect(pressable(buttonIn(today, '印刷する'))).toBe(true)
  })

  it('PS-V19（偽の API。選び直した後の再発行までは通し試験）HZ-146：前の日の受付の保険の理由から窓を開くと、開いた理由を渡して候補を読み、「本日」と出さず、資格確認を記録する段を出さない', async () => {
    const api = pastServer(rx(taro, { printable: false, previewDigest: null, slipStatus: 'printed', slips: [slip(1)], blockers: [{ code: 'insurance-selection-stale', lineNo: null }], preview: preview(taro, { reissue: reissueOf(2) }) }))
    renderWorkspace(clerk, reason)
    fireEvent.click(await openPast())
    fireEvent.click(screen.getByRole('button', { name: '処方箋の画面を開く' }))
    await waitText('選んだ保険が、後で直されたか取り消されています。［保険と資格確認］で選び直してください。')
    fireEvent.click(buttonIn(leftPane(), '保険と資格確認'))
    const dialog = await screen.findByRole('dialog', { name: '保険と資格確認' })
    await waitFor(() => expectIn(dialog, '今の選択'))
    for (const text of [taro.name, num7(taro), '2026/12/11', '（本日の受付ではありません）', '資格確認は、受付の日だけここで記録できます。今日確かめた結果は、患者の保険の画面で記録してください。']) expectIn(dialog, text)
    expect(squeeze(dialog.textContent).replaceAll('（本日の受付ではありません）', '')).not.toContain('本日')
    expectNotIn(dialog, '患者の保険を読めませんでした')
    expect(within(dialog).queryByRole('region', { name: '資格確認を記録する' })).toBeNull()
    const reads = api.reads(`/api/patients/${taro.patientId}/insurances`)
    expect(reads.length).toBeGreaterThan(0)
    for (const read of reads) expect(read.params.get('accessReason')).toBe('document_preparation')
  })

  it.each([
    ['応答の患者が違う', false],
    ['別の患者を開いた後に届いた', true],
  ])('HZ-006：「この患者の処方箋」は、%s応答を出さない', async (_, switched) => {
    const late = deferred<Response>()
    const api = fakeServer()
    api.server.patientSlips[taro.patientId] = () => late.promise
    api.server.patientSlips[taro2.patientId] = () => json({ patientId: taro2.patientId, encounters: [], truncated: false })
    renderWorkspace(clerk, { patientId: taro.patientId, accessReason: null })
    fireEvent.click(await within(navigation()).findByRole('button', { name: 'この患者の処方箋' }))
    if (switched) {
      await openSlips(taro2)
      fireEvent.click(within(navigation()).getByRole('button', { name: 'この患者の処方箋' }))
      await waitText('この患者に、処方箋を刷る処方はありません。')
    }
    await act(async () => late.resolve(json(history(switched ? taro : taro2, OLD))))
    await waitText(switched ? 'この患者に、処方箋を刷る処方はありません。' : 'この患者の処方箋を読み込めませんでした。')
    expect(screenText()).not.toContain(labelOf(1))
  })

  it('PS-V6（偽の API。件数・失敗・呼ぶ口だけ。無操作の時刻・ロック・監査は API の試験と通し試験）：受付一覧の見出しに件数が出て、自動の読み直しで件数だけの口を読み直し、読めなければ前の件数を残さない', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const api = fakeServer({ count: () => json({ count: 1 }) })
    renderWorkspace()
    await openReception()
    await waitText('処方箋の対応：1件（前の日を含む）')
    const next = async () => {
      await act(async () => {
        await vi.advanceTimersByTimeAsync(20_000)
      })
    }
    api.server.count = () => json({ count: 2 })
    await next()
    await waitText('処方箋の対応：2件（前の日を含む）')
    api.server.count = () => new Response('', { status: 500 })
    await next()
    await waitText('処方箋の対応：（件数を読み込めません）')
    expect(screenText()).not.toContain('処方箋の対応：2件')
    // 患者の情報を返す一覧（8.3）は自動では読まない
    expect(api.reads('/api/prescription-slips/attention')).toHaveLength(0)
  })

  it('HZ-006・HZ-561（8.3 の一覧。同じ読みの2人）：対応待ちの一覧は患者IDと生年月日で見分けられ、選んだ行の患者・受付の処方箋の画面が開く', async () => {
    const item = (p: Patient, encounterId: string, settle: boolean) => ({
      prescriptionId: prescriptionIdOf(p),
      patientId: p.patientId,
      patientNumber: p.patientNumber,
      name: p.name,
      nameKana: p.nameKana,
      birthDate: p.birthDate,
      encounterId,
      serviceDate: '2026-12-11',
      settlementRequired: settle,
      newVersionPending: !settle,
      slips: settle ? [{ slipId: 'slip-1', slipLabel: labelOf(1), issueNumber: 1, issuedAt: '2026-12-11T01:50:00Z', handover: 'recorded' }] : [],
      outdatedAt: '2026-12-15T01:05:00Z',
    })
    const api = fakeServer({ count: () => json({ count: 2 }), attention: () => json({ items: [item(taro, OLD, true), item(taro2, 'e-old-p-2', false)] }) })
    api.server.slips['e-old-p-2'] = () => json(slipsBody(taro2, [rx(taro2)], { encounterId: 'e-old-p-2', serviceDate: '2026-12-11', serviceDateIsToday: false }))
    api.server.encounters['e-old-p-2'] = () => json(encounterDetail(taro2, { ...oldEncounter, encounterId: 'e-old-p-2' }))
    renderWorkspace()
    fireEvent.click(await within(navigation()).findByRole('button', { name: /処方箋の対応待ち/ }))
    await screen.findByRole('heading', { name: '処方箋の対応待ち' })
    await waitFor(() => expect(screen.getAllByRole('row').some((r) => r.textContent?.includes(num7(taro)))).toBe(true))
    const rowOf = (p: Patient) => screen.getAllByRole('row').filter((r) => r.textContent?.includes(num7(p)))
    for (const p of all) {
      expect(rowOf(p)).toHaveLength(1)
      expectIn(rowOf(p)[0], p.name)
      expectIn(rowOf(p)[0], p.birthDate.replaceAll('-', '/'))
    }
    expectIn(rowOf(taro)[0], '古い紙の始末')
    expectIn(rowOf(taro)[0], '第1回 交付：記録あり')
    expectIn(rowOf(taro2)[0], '刷り待ち（医師に確かめる）')
    expect(screenText()).not.toContain(squeeze(taro.drug))

    fireEvent.click(rowOf(taro2)[0])
    fireEvent.click(screen.getByRole('button', { name: '処方箋の画面を開く' }))
    await waitText('（本日の受付ではありません）')
    await waitText(taro2.drug)
    expect(api.reads('/api/encounters/e-old-p-2/prescription-slips').length).toBeGreaterThan(0)
    expect(api.reads(`/api/encounters/${OLD}/prescription-slips`)).toHaveLength(0)
    expect(screenText()).not.toContain(num7(taro))
  })
})
