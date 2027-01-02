// #1207（開く理由の窓が、後から届いた別の患者の求めで上書きされる。リスクA）の画面の受入テスト（実装前）。
// テスト担当が実装より先に、実装者とは独立に書いた。照らしたもの：チケット #1207 の受入条件、PR #1206 の再現の手順、
// docs/specs/patients-ui.md 2.2節（開く理由を選ぶ段）、docs/specs/ui-guidelines.md の UI-3-6。
//
// チケットが決めていない扱いは、次のとおり決めて試す（理由は PR の本文）：
//   (1) 出ている窓は、答える（［開く］・［やめる］）まで、別の患者の求めで替えない。後の求めは待ち、その後に自分の患者の窓を出す。
//   (2) 別の患者を開き始めたら、開く・やめる・失敗するまで、前の患者の読みの求めは窓を出さずに待つ（押したのと違う患者の窓を割り込ませない）。
//   (3) 別の患者が開いたら、前の患者の読みの求めは「選ばずに閉じた」として終える。前の患者の窓は出さず、出ていれば閉じる。
//   (4) 選んだ理由は、その窓に書いてある患者にだけ使う。次の窓は、何も選んでいない状態から始める。［やめる］も、その窓の患者の求めだけを終える。
//   (5) 別の患者を開き始めたら、前に出した「患者を切り替えました」は消す。次に出すのは、帯2の患者が切り替わったときだけ。
//
// 偽の API で確かめる（jsdom）。403 は、理由の要る患者の要求に accessReason がないときに返す（本物のサーバーと同じ条件）。
// 応答を待たせた要求は、放したときの状態で答える。窓が出ている間は、窓の外の操作をしない（実際の画面では覆われて押せないため。
// 例外は startAfterP1Dialog だけで、理由はそこに書いた）。
// 架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { formatPatientNumber } from '../patients/format'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>
type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; drug: string; slipLabel: string }

// 取り違えやすい組：同じ読みで、氏名の漢字・生年月日・患者IDが違い、「同一人物の疑い」で結ばれた2人。
const p1: Patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, drug: '架空甲薬錠 5mg', slipLabel: '3F9A21C0-1' }
const p2: Patient = { patientId: 'p-2', patientNumber: '12357', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', age: 51, drug: '架空乙薬錠 10mg', slipLabel: '7B44D8E2-1' }
const patients = [p1, p2]
const otherOf = (p: Patient) => (p === p1 ? p2 : p1)

const TODAY = '2026-12-15'
const doctor = { staffId: 'd-1', displayName: '試験 一郎' }
const clerk = { staffId: 'c-1', displayName: '試験 事務子' }
const encounterIdOf = (p: Patient) => `e-${p.patientId}`
const num7 = (p: Patient) => formatPatientNumber(p.patientNumber)

const identity = (p: Patient): Json => ({
  patientId: p.patientId,
  patientNumber: p.patientNumber,
  name: p.name,
  nameKana: p.nameKana,
  birthDate: p.birthDate,
  age: p.age,
  sex: 'male',
  hasSameKana: true,
  hasActiveIdentityLink: true,
})

const detailOf = (p: Patient): Json => ({
  ...identity(p),
  demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: clerk },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: clerk,
  identityLinks: [{ linkId: 'l-1', otherPatient: identity(otherOf(p)), reason: '試験', createdAt: '2026-12-01T00:00:00Z', createdBy: clerk, removal: null }],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})

const encounterRow = (p: Patient): Json => ({
  ...identity(p),
  encounterId: encounterIdOf(p),
  status: 'examination_finished',
  statusSequence: 4,
  revert: null,
  lastManualRevert: null,
  manualRevertCount: 0,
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
})

const encounterDetail = (p: Patient): Json => ({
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
})

/** 処方箋の画面の読み（prescription-slips.md 8.1）。中身の薬の名前で、どちらの患者のものかが分かる。 */
const encounterSlips = (p: Patient): Json => ({
  encounterId: encounterIdOf(p),
  patientId: p.patientId,
  serviceDate: TODAY,
  serviceDateIsToday: true,
  insurance: { state: 'ok' },
  facilityProfile: 'ok',
  prescriptions: [
    {
      prescriptionId: `rx-${p.patientId}`,
      versionId: `v1-${p.patientId}`,
      versionNumber: 1,
      state: 'current',
      correctionInProgress: null,
      slipStatus: 'not-printed',
      printable: true,
      blockers: [],
      preview: {
        patient: { patientNumber: num7(p), name: p.name, birthDateText: `架空の和暦（${p.birthDate.slice(0, 4)}年）`, ageText: `満${p.age}歳`, sex: 'male', relationship: 'insured' },
        insurance: { main: { insurerNumber: '06139998', symbol: '架空１', number: '1001', branch: '00' }, publicExpenses: [] },
        facility: { name: '架空内科クリニック', address: '架空県架空市１−１', phone: '000-0000-0000', prefectureCode: '13', scoreTableCode: '1', institutionCode: '0000000' },
        prescriber: { name: doctor.displayName, signatureMode: 'seal' },
        slipDate: TODAY,
        slipDateText: '令和8年12月15日',
        pages: [{ pageNumber: 1, pageCount: 1, lines: [{ lineNo: 1, drugName: p.drug, quantityLabel: '1日分量', quantityText: '3錠（製剤量）', directionsText: '1回1錠（製剤量）　1日3回 毎食後　28日分', noteText: null }] }],
        remarks: [],
        reissue: null,
      },
      previewDigest: 'a'.repeat(64),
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
    },
  ],
})

/** 「この患者の処方箋」の読み（8.4）。中身の発行の番号で、どちらの患者のものかが分かる。 */
const patientSlips = (p: Patient): Json => ({
  patientId: p.patientId,
  encounters: [
    {
      encounterId: encounterIdOf(p),
      serviceDate: TODAY,
      acceptedAt: '2026-12-15T00:02:00Z',
      departmentName: '内科',
      attendingPhysician: doctor,
      prescriptions: [
        {
          prescriptionId: `rx-${p.patientId}`,
          versionNumber: 1,
          state: 'current',
          dispensing: 'outside',
          slipCount: 1,
          lastSlip: { issueNumber: 1, slipLabel: p.slipLabel, issuedAt: '2026-12-15T01:50:00Z', slipDate: TODAY, status: 'current', handover: 'recorded' },
          settlementRequired: false,
          newVersionPending: false,
        },
      ],
    },
  ],
  truncated: false,
})

const statusLabels = { accepted: '受付済み', pre_examined: '予診済み', in_examination: '診察中', examination_finished: '診察終了', awaiting_billing: '会計待ち', settled: '会計済み', cancelled: '取消' }

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

/** 患者の情報を返す読み。detail は患者を開く読み、slips は処方箋の2つの画面の読み。 */
type Call = { kind: 'detail' | 'slips'; patient: Patient; reason: string | null }

function fakeServer() {
  const server = {
    /** 今日の受付がなく、開く理由が要る患者（理由のない読みは 403）。試験の途中で足してよい。 */
    needsReason: new Set<Patient>(),
    /** 応答を待たせる要求。 */
    hold: (() => false) as (c: Call) => boolean,
    /** 失敗させる要求（500）。 */
    fail: (() => false) as (c: Call) => boolean,
    calls: [] as Call[],
    held: [] as { call: Call; release: () => void }[],
  }
  const answer = (call: Call, body: Json) => {
    if (server.needsReason.has(call.patient) && call.reason === null) return json({ type: 'urn:zero:problem:access-reason-required', title: 'x', status: 403 }, 403)
    if (server.fail(call)) return json({ title: 'x', status: 500 }, 500)
    return json(body)
  }
  const read = async (call: Call, body: Json) => {
    server.calls.push(call)
    if (server.hold(call)) await new Promise<void>((release) => server.held.push({ call, release }))
    return answer(call, body)
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = new URL(String(input), 'http://localhost')
      const path = url.pathname
      const reason = url.searchParams.get('accessReason')
      if (path === '/api/patients/correction-reviews/count' || path === '/api/prescription-slips/attention/count') return json({ count: 0 })
      if (path === '/api/reception/status-labels') return json({ statusLabels, statusLabelsSource: 'default' })
      if (path === '/api/encounters') return json({ serviceDate: TODAY, serverNow: '2026-12-15T01:42:00Z', listVersion: 'v1', statusLabels, statusLabelsSource: 'default', viewerStaffId: clerk.staffId, items: patients.map(encounterRow) })
      if (path === '/api/encounters/refresh') return json({ changed: false, listVersion: 'v1', serverNow: '2026-12-15T01:43:00Z' })
      for (const p of patients) {
        if (path === `/api/encounters/${encounterIdOf(p)}`) return json(encounterDetail(p))
        if (path === `/api/encounters/${encounterIdOf(p)}/prescription-slips`) return read({ kind: 'slips', patient: p, reason }, encounterSlips(p))
        if (path === `/api/patients/${p.patientId}/prescription-slips`) return read({ kind: 'slips', patient: p, reason }, patientSlips(p))
        if (path === `/api/patients/${p.patientId}`) return read({ kind: 'detail', patient: p, reason }, detailOf(p))
      }
      return new Response('', { status: 404 })
    }),
  )
  return server
}

type Server = ReturnType<typeof fakeServer>

const session: Session = {
  userId: 'dev-x',
  displayName: clerk.displayName,
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'prescription.print', 'prescription.print.view'],
  idleTimeoutSeconds: 300, environment: null,
}

function renderWorkspace(patient: { patientId: string; accessReason: string | null } | null = null) {
  render(<Workspace session={session} patient={patient as never} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

// ---- 画面の読み方 ----

const squeeze = (text: string | null | undefined) => (text ?? '').replace(/\s/g, '')
const screenText = () => squeeze(document.body.textContent)
const banner = () => screen.getByRole('region', { name: '開いている患者' })
/** 帯2の切り替えの知らせ（UI-3-6）。出ていなければ空。 */
const notice = () => squeeze(within(banner()).getByRole('status').textContent)
const SWITCHED = '患者を切り替えました'
const switchedTo = (p: Patient) => squeeze(`${SWITCHED}：${p.name}`)
const navigation = () => screen.getByRole('navigation', { name: '業務の行き先' })
const dialogs = () => screen.queryAllByRole('dialog')
const reasonDialog = () => screen.getByRole('dialog', { name: /この患者を開く理由を選んでください/ })
const radios = (dialog: HTMLElement) => within(dialog).getAllByRole('radio') as HTMLInputElement[]
const openButton = () => within(reasonDialog()).getByRole('button', { name: '開く' }) as HTMLButtonElement

const REASONS = { result_followup: '結果の確認と連絡', document_preparation: '文書の作成', visit_preparation: '来院の準備' } as const
type Reason = keyof typeof REASONS

/** 届いた応答の扱い（読み取り・照らし・描画）が終わるまで待つ。「替わらない」「出ない」を確かめる前に使う。 */
const settle = (ms = 50) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })

const expectBanner = (p: Patient) => {
  expect(squeeze(banner().textContent)).toContain(`患者ID${num7(p)}カナ${squeeze(p.nameKana)}氏名${squeeze(p.name)}`)
}

/** 窓が1つだけ出ていて、その中の患者が p である（もう1人の患者IDも氏名もない）。 */
function expectReasonDialogOf(p: Patient) {
  expect(dialogs()).toHaveLength(1)
  const text = squeeze(reasonDialog().textContent)
  expect(text).toContain(`患者ID${num7(p)}`)
  expect(text).not.toContain(num7(otherOf(p)))
  expect(text).not.toContain(squeeze(otherOf(p).name))
}

/** 何も選んでいない窓（前の窓で選んだ理由が残っていない）。 */
function expectNothingChosen() {
  expect(radios(reasonDialog()).filter((r) => r.checked)).toEqual([])
  expect(openButton().disabled).toBe(true)
}

const pick = (reason: Reason) => fireEvent.click(within(reasonDialog()).getByRole('radio', { name: REASONS[reason] }))
const chosen = () =>
  radios(reasonDialog())
    .filter((r) => r.checked)
    .map((r) => r.value)
const pressOpen = () => fireEvent.click(openButton())
const pressCancel = () => fireEvent.click(within(reasonDialog()).getByRole('button', { name: 'やめる' }))

const pressReread = () => fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
/** 帯2の「同一人物の疑い：患者ID ○○」から、もう1人を開く。 */
const pressLinkTo = (p: Patient) => fireEvent.click(within(banner()).getByRole('button', { name: `患者ID ${num7(p)}` }))

const slipCalls = (server: Server, p: Patient) => server.calls.filter((c) => c.kind === 'slips' && c.patient === p)
/** 理由を付けて送った要求（どの患者に、どの理由を使ったか）。 */
const reasoned = (server: Server) => server.calls.filter((c) => c.reason !== null).map((c) => `${c.kind} ${c.patient.patientId} ${c.reason}`)

/** 待たせている要求のうち、条件に合う最初の1つを放す。 */
async function release(server: Server, kind: Call['kind'], p: Patient) {
  await waitFor(() => expect(server.held.some((h) => h.call.kind === kind && h.call.patient === p)).toBe(true))
  const [found] = server.held.splice(
    server.held.findIndex((h) => h.call.kind === kind && h.call.patient === p),
    1,
  )
  await act(async () => found.release())
  await settle()
}

/** 理由を選ばずに閉じたとき、2つの画面のどちらにも残る文。 */
const DECLINED = 'この患者を開く理由を選んでいないため、処方箋を出していません。［読み直す］を押すと、理由を選べます。'

type Entry = {
  name: string
  open: () => Promise<void>
  /** P1 の処方箋の中身（どの患者のものかが分かる値）。 */
  content: string
}

/** P1 を開き、P1 の処方箋の読みを終えた画面。 */
const entries: Entry[] = [
  {
    name: '処方箋の画面',
    open: async () => {
      renderWorkspace()
      fireEvent.click(within(navigation()).getByRole('button', { name: '受付一覧' }))
      await screen.findByText(/時点の内容/)
      await act(async () => {})
      const rows = screen.getAllByRole('row').filter((r) => r.textContent?.includes(num7(p1)))
      expect(rows).toHaveLength(1)
      fireEvent.click(rows[0])
      const band = await screen.findByRole('region', { name: '選んだ行の操作' })
      await waitFor(() => expect(band.textContent).toContain(num7(p1)))
      fireEvent.click(within(band).getByRole('button', { name: '処方箋を印刷する' }))
      await screen.findByRole('heading', { name: '処方箋' })
      await waitFor(() => expect(screenText()).toContain(squeeze(p1.drug)))
    },
    content: p1.drug,
  },
  {
    name: 'この患者の処方箋',
    open: async () => {
      renderWorkspace({ patientId: p1.patientId, accessReason: null })
      fireEvent.click(await within(navigation()).findByRole('button', { name: 'この患者の処方箋' }))
      await screen.findByRole('heading', { name: 'この患者の処方箋' })
      await waitFor(() => expect(screenText()).toContain(p1.slipLabel))
    },
    content: p1.slipLabel,
  },
]

/**
 * P1 の処方箋を開いた後、どちらの患者も開く理由が要るようになった（今日の受付が取消された、など）。
 * P1 の処方箋を読み直し（reads 回）、続けて帯2から P2 を開き始める。どの応答もまだ返っていない。
 */
async function startBoth(entry: Entry, reads = 1) {
  const server = fakeServer()
  await entry.open()
  await settle()
  expectBanner(p1)
  server.needsReason.add(p1).add(p2)
  server.calls.length = 0
  server.hold = (c) => c.reason === null
  for (let i = 0; i < reads; i++) pressReread()
  await waitFor(() => expect(server.held).toHaveLength(reads))
  pressLinkTo(p2)
  await waitFor(() => expect(server.held).toHaveLength(reads + 1))
  expect(dialogs()).toHaveLength(0)
  return server
}

/**
 * P1 の読みの窓が先に出ていて、その後に P2 を開く要求が始まった場面。窓の後ろは押せないので、画面では、先に押した「開く」が書きかけの保存などを
 * 待ってから始まる経路で起きうる。この試験では、窓が出た後に帯2のリンクを直接押して、その代わりにする。
 */
async function startAfterP1Dialog(entry: Entry, picked: Reason | null) {
  const server = fakeServer()
  await entry.open()
  await settle()
  server.needsReason.add(p1).add(p2)
  server.calls.length = 0
  pressReread()
  await waitFor(() => expectReasonDialogOf(p1))
  if (picked !== null) pick(picked)
  server.hold = (c) => c.reason === null
  pressLinkTo(p2)
  await waitFor(() => expect(server.held).toHaveLength(1))
  expectReasonDialogOf(p1)
  return server
}

/** チケットの手順の 1〜3：P2 を開く理由の窓が出ている所へ、待たせた P1 の読みが 403 で返る。 */
async function reproduce(entry: Entry, reads = 1) {
  const server = await startBoth(entry, reads)
  await release(server, 'detail', p2)
  expectReasonDialogOf(p2)
  return server
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

// #1539 の画面の設計 (5)。［処方箋］は共通の口（go）を通らずに、いま出ている画面の押し直しで終わる
describe.each(entries)('#1539 画面の設計 (5)（HZ-007・患者の識別）：P1 の「$name」を出したまま P2 を読み込んでいる間に、左の列の同じ行き先をもう一度押す', (entry) => {
  it('押した時点で読み込みをやめ、P2 の応答が後から届いても P1 のまま替わらない', async () => {
    const server = fakeServer()
    await entry.open()
    await settle()
    server.hold = () => true
    pressLinkTo(p2)
    await waitFor(() => expect(server.held).toHaveLength(1))
    expect(screenText()).toContain('患者の基本情報を読み込んでいます')
    fireEvent.click(within(navigation()).getByRole('button', { name: entry.name === '処方箋の画面' ? '処方箋' : entry.name }))
    await settle()
    expect(screenText()).not.toContain('患者の基本情報を読み込んでいます')
    await release(server, 'detail', p2)
    expectBanner(p1)
    expect(screenText()).toContain(squeeze(entry.content))
    expect(dialogs()).toHaveLength(0)
  })
})

describe.each(entries)('REQ-204 #1207 開く理由の窓を、後から届いた別の患者の求めで替えない（HZ-006・HZ-562。P1 の読みは「$name」。偽の API）', (entry) => {
  it('受入条件1・3・4（チケットの再現の手順）：P2 の窓が出ている間に P1 の読みが理由を求めても、窓は P2 のままで、選びかけた理由も残り、［開く］で P2 が開いて「患者を切り替えました：P2」と出る', async () => {
    const server = await reproduce(entry)
    pick('result_followup')
    await release(server, 'slips', p1)

    expectReasonDialogOf(p2)
    expect(chosen()).toEqual(['result_followup'])
    expectBanner(p1)
    expect(notice()).not.toContain(SWITCHED)

    // ［開く］の後、P2 の読みを待つ間：P1 の窓を割り込ませず、まだ切り替わったと言わない
    server.hold = (c) => c.kind === 'detail'
    pressOpen()
    await waitFor(() => expect(server.held).toHaveLength(1))
    await settle()
    expect(dialogs()).toHaveLength(0)
    expectBanner(p1)
    expect(notice()).not.toContain(SWITCHED)

    await release(server, 'detail', p2)
    await waitFor(() => expectBanner(p2))
    expect(notice()).toBe(switchedTo(p2))
    await settle()
    // 選んだ理由は P2 にだけ使う。P1 の求めは終わり、P1 の窓も中身も出ない
    expect(reasoned(server)).toEqual([`detail ${p2.patientId} result_followup`])
    expect(dialogs()).toHaveLength(0)
    expect(screenText()).not.toContain(squeeze(entry.content))
    expectBanner(p2)
  })

  it('受入条件2・3（後の求めが答えを得る）：P2 の窓を［やめる］と、P1 のまま、待っていた P1 の窓が何も選んでいない状態で出て、選ぶと P1 の処方箋が出る。切り替えの知らせは出ない', async () => {
    const server = await reproduce(entry)
    pick('result_followup')
    await release(server, 'slips', p1)
    pressCancel()

    await waitFor(() => expectReasonDialogOf(p1))
    expectNothingChosen()
    expectBanner(p1)
    expect(reasoned(server)).toEqual([])

    pick('document_preparation')
    pressOpen()
    await waitFor(() => expect(screenText()).toContain(squeeze(entry.content)))
    await settle()
    expect(reasoned(server)).toEqual([`slips ${p1.patientId} document_preparation`])
    expect(dialogs()).toHaveLength(0)
    expect(screenText()).not.toContain('読み込んでいます')
    expectBanner(p1)
    expect(notice()).not.toContain(SWITCHED)
  })

  it('受入条件2（どちらも選ばずに閉じる）：P2 の窓も P1 の窓も［やめる］と、P1 のまま読み込み中で止まらず、［読み直す］でもう一度 P1 の理由を選べる', async () => {
    const server = await reproduce(entry)
    await release(server, 'slips', p1)
    pressCancel()
    await waitFor(() => expectReasonDialogOf(p1))
    pressCancel()
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    await settle()

    expectBanner(p1)
    expect(notice()).not.toContain(SWITCHED)
    expect(screenText()).not.toContain('読み込んでいます')
    expect(screenText()).toContain(squeeze(DECLINED))
    expect(reasoned(server)).toEqual([])

    server.hold = () => false
    pressReread()
    await waitFor(() => expectReasonDialogOf(p1))
    expectNothingChosen()
    pick('visit_preparation')
    pressOpen()
    await waitFor(() => expect(screenText()).toContain(squeeze(entry.content)))
    expect(reasoned(server)).toEqual([`slips ${p1.patientId} visit_preparation`])
  })

  it('受入条件1・2（P2 の最初の読みを待つ間に P1 が先に理由を求めた）：P1 の窓を割り込ませず、P2 の窓を先に出す。［やめる］と、待っていた P1 の窓が出て、選ぶと P1 の処方箋が出る', async () => {
    const server = await startBoth(entry)
    await release(server, 'slips', p1)
    expect(dialogs()).toHaveLength(0)
    await release(server, 'detail', p2)
    expectReasonDialogOf(p2)
    expectNothingChosen()
    pressCancel()

    await waitFor(() => expectReasonDialogOf(p1))
    expectNothingChosen()
    pick('document_preparation')
    pressOpen()
    await waitFor(() => expect(screenText()).toContain(squeeze(entry.content)))
    await settle()
    expect(reasoned(server)).toEqual([`slips ${p1.patientId} document_preparation`])
    expect(dialogs()).toHaveLength(0)
    expectBanner(p1)
    expect(notice()).not.toContain(SWITCHED)
  })

  it('受入条件1・2・3（P2 は理由が要らない）：P2 を待つ間に P1 が理由を求めても窓を出さず、P2 が開いた後も P1 の窓も中身も出さない', async () => {
    const server = await startBoth(entry)
    await release(server, 'slips', p1)
    expect(dialogs()).toHaveLength(0)
    server.needsReason.delete(p2)
    await release(server, 'detail', p2)

    await waitFor(() => expectBanner(p2))
    expect(notice()).toBe(switchedTo(p2))
    await settle()
    expect(dialogs()).toHaveLength(0)
    expect(reasoned(server)).toEqual([])
    expect(screenText()).not.toContain(squeeze(entry.content))
  })

  it('受入条件1・2・3（P1 の窓が先に出ていた）：後から P2 が理由を求めても、窓は P1 のままで選びかけた理由も残る。答えると P1 が読まれ、P2 の窓が何も選んでいない状態で出て、選ぶと P2 が開く', async () => {
    const server = await startAfterP1Dialog(entry, 'document_preparation')
    await release(server, 'detail', p2)
    expectReasonDialogOf(p1)
    expect(chosen()).toEqual(['document_preparation'])

    pressOpen()
    await waitFor(() => expectReasonDialogOf(p2))
    // P1 に選んだ理由を P2 に使わない（［開く］を続けて押しても、P2 の窓は押せない状態で出る）
    expectNothingChosen()
    await settle()
    expect(reasoned(server)).toEqual([`slips ${p1.patientId} document_preparation`])
    expectBanner(p1)
    expect(notice()).not.toContain(SWITCHED)

    pick('result_followup')
    pressOpen()
    await waitFor(() => expectBanner(p2))
    expect(notice()).toBe(switchedTo(p2))
    await settle()
    expect(reasoned(server)).toEqual([`slips ${p1.patientId} document_preparation`, `detail ${p2.patientId} result_followup`])
    expect(dialogs()).toHaveLength(0)
    expect(screenText()).not.toContain(squeeze(entry.content))
  })

  it('受入条件2・3（P1 の窓が先に出ていて、どちらも［やめる］）：P1 の読みは選ばずに終わり、P2 の窓が出る。それも［やめる］と P1 のままで、読み込み中で止まらない', async () => {
    const server = await startAfterP1Dialog(entry, null)
    await release(server, 'detail', p2)
    expectReasonDialogOf(p1)
    pressCancel()
    await waitFor(() => expectReasonDialogOf(p2))
    pressCancel()
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    await settle()

    expectBanner(p1)
    expect(notice()).not.toContain(SWITCHED)
    expect(screenText()).not.toContain('読み込んでいます')
    expect(screenText()).toContain(squeeze(DECLINED))
    expect(reasoned(server)).toEqual([])
  })

  it('受入条件1・2（P1 の窓が先に出ていて、P2 は理由が要らない）：P2 が開いたら P1 の窓を閉じ、P2 の帯2の上に P1 の窓を残さない', async () => {
    const server = await startAfterP1Dialog(entry, 'document_preparation')
    server.needsReason.delete(p2)
    await release(server, 'detail', p2)

    await waitFor(() => expectBanner(p2))
    expect(notice()).toBe(switchedTo(p2))
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    expect(reasoned(server)).toEqual([])
  })

  it('受入条件2・3（途中で失敗した）：P2 の理由を選んだ後の読みが失敗したら、P1 のまま失敗を知らせ、切り替えの知らせを出さず、待っていた P1 の窓を出す', async () => {
    const server = await reproduce(entry)
    await release(server, 'slips', p1)
    server.fail = (c) => c.kind === 'detail' && c.patient === p2
    pick('result_followup')
    pressOpen()

    await screen.findByText(/患者の基本情報を読み込めませんでした/)
    expectBanner(p1)
    expect(notice()).not.toContain(SWITCHED)
    await waitFor(() => expectReasonDialogOf(p1))
    expectNothingChosen()
    pick('document_preparation')
    pressOpen()
    await waitFor(() => expect(screenText()).toContain(squeeze(entry.content)))
    expect(reasoned(server)).toEqual([`detail ${p2.patientId} result_followup`, `slips ${p1.patientId} document_preparation`])
    expect(dialogs()).toHaveLength(0)
  })

  it('二重に送る：P2 の窓で［開く］を続けて2回押しても、P2 を開く要求は1つで、P1 の求めには答えない', async () => {
    const server = await reproduce(entry)
    await release(server, 'slips', p1)
    pick('result_followup')
    const button = openButton()
    fireEvent.click(button)
    fireEvent.click(button)
    await waitFor(() => expectBanner(p2))
    await settle()
    expect(reasoned(server)).toEqual([`detail ${p2.patientId} result_followup`])
    expect(dialogs()).toHaveLength(0)
  })
})

describe('REQ-204 #1207 待っている求めと、切り替えの知らせ（HZ-006・HZ-562。偽の API）', () => {
  it('受入条件2（P1 の読みが2つ待っている）：処方箋の画面の2つの読みが P2 の窓の後ろで理由を求めても、［やめる］の後に出る P1 の窓は1回だけで、1度選べば2つとも読まれる', async () => {
    const server = await reproduce(entries[0], 2)
    await release(server, 'slips', p1)
    await release(server, 'slips', p1)
    expectReasonDialogOf(p2)
    pressCancel()
    await waitFor(() => expectReasonDialogOf(p1))
    pick('document_preparation')
    pressOpen()
    await waitFor(() => expect(slipCalls(server, p1).filter((c) => c.reason === 'document_preparation')).toHaveLength(2))
    await waitFor(() => expect(screenText()).toContain(squeeze(p1.drug)))
    await settle()
    expect(dialogs()).toHaveLength(0)
    expect(screenText()).not.toContain('読み込んでいます')
  })

  it('受入条件3・UI-3-6：P1 に切り替えた直後の知らせが出ている間に P2 を開き始めたら、その知らせを消し、P2 をやめても出し直さない（「切り替えました」が、開かなかった P2 のことに読めない）', async () => {
    const server = fakeServer()
    await entries[0].open()
    // 前提：P1 を開いた直後で、P1 に切り替えた知らせがまだ出ている
    expect(notice()).toBe(switchedTo(p1))
    server.needsReason.add(p2)
    pressLinkTo(p2)
    await waitFor(() => expectReasonDialogOf(p2))
    expectBanner(p1)
    expect(notice()).not.toContain(SWITCHED)
    pressCancel()
    await waitFor(() => expect(dialogs()).toHaveLength(0))
    await settle()
    expectBanner(p1)
    expect(notice()).not.toContain(SWITCHED)
  })
})

describe('REQ-204 #1207 主な防御（患者の取り違え）：操作と応答の順番を入れ替えても、窓の患者は答えるまで替わらず、理由は窓の患者にだけ使われ、知らせと中身は帯2の患者のもの（HZ-006・HZ-562）', () => {
  // 一度理由を選ぶと、その患者を開いている間は求めが起きないので、短い回を最初からやり直して重ねる。
  it.each([1207, 12070, 120700])('種 %i', async (seed) => {
    const random = mulberry32(seed)
    let overlaps = 0
    for (let round = 1; round <= 10; round++) {
      overlaps += await playRound(random, `種 ${seed}・${round}回目`)
      cleanup()
    }
    // 空振りでない：別の患者の窓が出ている間に、開いている患者の読みが理由を求めた場面を通っている
    expect(overlaps, `種 ${seed}`).toBeGreaterThan(0)
  })
})

/** 開く・読み直す・届く・答えるを乱数で選んで重ね、最後に残りを片づける。窓が重なりかけた回数を返す。 */
async function playRound(random: () => number, label: string): Promise<number> {
  const choose = <T,>(items: readonly T[]) => items[Math.floor(random() * items.length)]
  const server = fakeServer()
  renderWorkspace({ patientId: choose(patients).patientId, accessReason: null })
  fireEvent.click(await within(navigation()).findByRole('button', { name: 'この患者の処方箋' }))
  await waitFor(() => expect(screenText()).toContain('時点の内容'))
  server.needsReason.add(p1).add(p2)
  server.hold = () => true
  server.calls.length = 0

  const operations: string[] = []
  /** 窓で選ばれた理由（患者と理由の組）。理由つきの要求は、この組のどれかでなければならない。 */
  const given = new Set<string>()
  let shown: Patient | null = null
  /** 開き始めて、まだ開いても、やめてもいない患者。 */
  let opening: Patient | null = null
  let overlaps = 0

  const bannerPatient = () => {
    const text = squeeze(banner().textContent)
    const found = patients.filter((p) => text.includes(`氏名${squeeze(p.name)}`))
    expect(found, `${label}：${operations.join(' → ')}`).toHaveLength(1)
    return found[0]
  }
  /** いま出ている窓の患者（なければ null）。窓は1つだけで、2人の患者IDが混ざらない。 */
  const dialogPatient = () => {
    const at = `${label}：${operations.join(' → ')}`
    const all = dialogs()
    expect(all.length, at).toBeLessThanOrEqual(1)
    if (all.length === 0) return null
    const found = patients.filter((p) => squeeze(all[0].textContent).includes(`患者ID${num7(p)}`))
    expect(found, at).toHaveLength(1)
    return found[0]
  }
  const check = () => {
    const at = `${label}：${operations.join(' → ')}`
    const here = bannerPatient()
    const now = dialogPatient()
    if (opening === here) opening = null
    // 答えていない窓は、別の患者の窓に替わらず、勝手に閉じない（窓が出ている間は、別の患者を開き始められないため）
    if (shown !== null) expect(now?.patientId, at).toBe(shown.patientId)
    // 別の患者を開き始めた後に出る窓は、その患者のものだけ
    if (opening !== null && now !== null) expect(now.patientId, at).toBe(opening.patientId)
    shown = now
    // 中身と知らせは、帯2の患者のものだけ
    expect(screenText(), at).not.toContain(otherOf(here).slipLabel)
    if (notice().includes(SWITCHED)) expect(notice(), at).toBe(switchedTo(here))
    for (const c of server.calls) if (c.reason !== null) expect(given.has(`${c.patient.patientId} ${c.reason}`), `${at}（${c.patient.patientId} に、窓で選んでいない理由 ${c.reason} を使った）`).toBe(true)
  }
  const answerDialog = async (how: 'choose' | 'cancel') => {
    const p = dialogPatient()!
    if (how === 'cancel') {
      operations.push(`やめる（${p.patientId}）`)
      if (opening === p) opening = null
      pressCancel()
    } else {
      const reason = choose(Object.keys(REASONS) as Reason[])
      operations.push(`選んで開く（${p.patientId} ${reason}）`)
      given.add(`${p.patientId} ${reason}`)
      pick(reason)
      pressOpen()
    }
    shown = null // 答えたので、次の患者の窓が出てよい
    await settle(0)
  }
  const deliver = async () => {
    const [h] = server.held.splice(Math.floor(random() * server.held.length), 1)
    operations.push(`届く（${h.call.kind} ${h.call.patient.patientId}${h.call.reason === null ? '' : ' 理由つき'}）`)
    if (shown !== null && shown !== bannerPatient() && h.call.kind === 'slips' && h.call.reason === null && h.call.patient === bannerPatient()) overlaps++
    await act(async () => h.release())
    await settle(0)
  }

  const reread = async () => {
    const button = screen.queryByRole('button', { name: '読み直す' })
    operations.push(button === null ? 'この患者の処方箋へ' : '読み直す')
    fireEvent.click(button ?? within(navigation()).getByRole('button', { name: 'この患者の処方箋' }))
    await settle(0)
  }
  const openOther = async () => {
    opening = otherOf(bannerPatient())
    operations.push(`帯2から ${opening.patientId} を開く`)
    pressLinkTo(opening)
    await settle(0)
  }

  // 初めの2手は決めておく（読み直しと、別の患者を開く要求が、どちらも返っていない状態から始める）
  await reread()
  await openOther()
  check()
  for (let step = 0; step < 12; step++) {
    const can: (() => Promise<void>)[] = []
    if (server.held.length > 0) can.push(deliver, deliver, deliver)
    // 窓が出ている間は、窓の外を押せない
    if (dialogPatient() !== null) can.push(() => answerDialog('choose'), () => answerDialog('cancel'))
    else if (server.held.length < 4) can.push(reread, openOther)
    await choose(can)()
    check()
  }

  // 残りをすべて届け、窓にすべて答えると、答えを待ったままの読みも窓も残らない
  for (let i = 0; i < 100 && (server.held.length > 0 || dialogPatient() !== null); i++) {
    if (dialogPatient() !== null) await answerDialog('choose')
    else await deliver()
    check()
  }
  await settle()
  check()
  const at = `${label}：${operations.join(' → ')}`
  expect(server.held, at).toHaveLength(0)
  expect(dialogs(), at).toHaveLength(0)
  expect(screenText(), at).not.toContain('読み込んでいます')
  return overlaps
}

function mulberry32(seed: number): () => number {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}
