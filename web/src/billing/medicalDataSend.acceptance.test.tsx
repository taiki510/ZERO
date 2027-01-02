// 実装前の受入テスト。リスクA。実装より先に、実装者とは別に qa が書いた（#543 の残り：画面B の中途データの下見と送信。#1039 の1：下見に開く理由を付ける）。
// 画面の設計：docs/specs/billing-link-m3-ui.md 14節（確かめの表 14.12 の MD-V 番号を名前に入れた。名前の括弧に、確かめた範囲を書く）。
// 下見の印：設計担当の答え https://github.com/taiki510/ZERO/pull/1020#issuecomment-7945883141 。API：billing-medical-data.md 6節・12.6、billing-link-m3.md 12.4。
// 偽のサーバーの応答は本物の形にそろえる（MedicalDataOperations.PreviewAsync）。「送った後に変わった」の印は来院の状態（state）の側にだけ入る。
// 節3は、見出し「3. 中途データ…」を含む section で探す。文は、空白をまとめた文字で照らす（強調の要素で分かれていてもよい）。
// 見える位置・形（塗り）は jsdom では確かめられない（MD-V1・V2 の「スクロールせずに見える」、V5・V11・V13、V14 の「主の形でない」は通し試験・画面の確認）。
// 架空の患者・薬・検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

// ---- 設計の文（14.4・14.5・14.9） ----
const NOTHING_SENT = 'この受付の中途データは、1つも送っていません（処方・病名・検査・栄養指導のどれも）。'
const ENTER_ALL = '下の表「この受付の内容」をすべて、レセコンで入れてください。'
const NOT_YET = 'まだレセコンに入れないでください。'
const TELL_ADMIN = 'レセコンにも入れないで、管理者に知らせてください。'
const MISMATCH = 'この受付の内容を表示できません（開いている患者と合いません）。受付一覧から開き直してください。'
const CONTENTS_CHANGED = '確かめている間に内容が変わりました。1つも送っていません。内容を読み直しました。もう一度確かめてから送ってください。'
const UNKNOWN_RESULT = '送れたかどうか確かめられませんでした。'
const CANNOT_RESEND_AFTER_DELETE = '今は、削除の後に送り直せません'

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerkStaff = { staffId: 'c-1', displayName: '架空 医事' }
const acceptedAt = '2026-12-18T00:31:00Z' // 2026/12/18 09:31（Asia/Tokyo）
const serverNow = '2026-12-18T05:55:00Z'

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
const problem = (status: number, type: string, extra: Record<string, unknown> = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; sex: string; encounterId: string }
const taro: Patient = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', encounterId: 'e-1' }
const jiro: Patient = { patientId: 'p-2', patientNumber: '5678', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1975-05-05', sex: 'male', encounterId: 'e-2' }

const detailOf = (p: Patient) => ({
  patientId: p.patientId,
  patientNumber: p.patientNumber,
  name: p.name,
  nameKana: p.nameKana,
  birthDate: p.birthDate,
  sex: p.sex,
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})

// ---- 下見 ----

type Blocker = { code: string; lines?: unknown }
const labLine = (testName: string, n: number) => ({ labOrderId: `lo-${n}`, versionId: `lv-${n}`, orderItemNo: n, testName })
const LAB_CODE_MISSING: Blocker = { code: 'lab-claim-code-missing', lines: [labLine('架空血糖', 1), labLine('架空クレアチニン', 2)] }
const DRUG_CODE_MISSING: Blocker = { code: 'drug-claim-code-missing', lines: [{ prescriptionId: 'rx-9', versionId: 'rv-9', lineNo: 1, drugName: '架空コードなし錠' }] }
const DOSE_NOT_CONVERTIBLE: Blocker = { code: 'dose-not-convertible', lines: [{ prescriptionId: 'rx-8', versionId: 'rv-8', lineNo: 1, drugName: '架空シロップ', reason: 'no-factor' }] }
const NG_DRAFT: Blocker = { code: 'open-nutrition-record-drafts', lines: { count: 1, authors: [{ staffId: 'n-1', displayName: '架空 栄子' }] } }
const blocker = (code: string): Blocker => ({ code })

const drug = (drugName: string, itemNo = 1) => ({
  itemNo,
  prescriptionId: `rx-${itemNo}`,
  versionId: `rv-${itemNo}`,
  lineNo: 1,
  drugCode: `D${itemNo}`,
  drugName,
  claimCode: '990000001',
  mode: 'uniform',
  amount: '2',
  unit: '錠',
  per: 'daily',
  timings: null,
  usageCode: 'U1',
  timesPerDay: 2,
  durationKind: 'days',
  durationValue: 28,
  conversions: [],
})
const disease = (name: string) => ({
  itemNo: 1,
  diseaseId: 'dz-1',
  versionId: 'dv-1',
  versionNumber: 1,
  changeKind: 'added',
  claimCode: '9000001',
  coded: true,
  name,
  modifiers: [],
  startedOn: '2026-12-01',
  suspected: false,
  primary: true,
  outcome: 'none',
  outcomeOn: null,
})
const lab = (testName: string, itemNo = 1) => ({ itemNo, labOrderId: 'lo-0', versionId: 'lv-0', orderItemNo: itemNo, testCode: 'T1', testName, claimCode: '160000001', destination: 'inside' })
const guidance = { itemNo: 1, guidedAt: '2026-12-18T01:35:00Z', guidanceMinutes: 30, guidanceForm: 'individual', requested: true, recordedBy: 'n-1', recordedByName: '架空 栄子', versionNumber: 1 }
const notSent = { labOrderId: 'lo-7', orderedOn: '2026-11-19', orderedBy: 'd-1', orderedByName: '架空 一郎', testNames: ['架空HbA1c前回', '架空尿中アルブミン'] }

type Preview = Record<string, unknown> & { blockers: Blocker[] }

/** 43文字の印（サーバーの形。回ごとに違う値にして、どの回に読んだ下見の印かを見分ける）。 */
const versionOf = (n: number) => `v${n}`.padEnd(43, 'A')

function previewOf(p: Patient, n: number, o: Partial<Preview> = {}): Preview {
  const blockers = o.blockers ?? []
  return {
    patientId: p.patientId,
    encounterId: p.encounterId,
    externalPatientNumber: 'RS0001',
    serviceDate: '2026-12-18',
    departmentCode: '01',
    owner: 'zero',
    contentsVersion: blockers.length === 0 ? versionOf(n) : null,
    drugs: [drug('架空メトホル錠')],
    diseases: [disease('架空性2型糖尿病')],
    labs: [lab('架空HbA1c')],
    nutrition: [guidance],
    labsNotSent: [],
    nutritionRequestsAwaitingRecord: 0,
    ...o,
    blockers,
  }
}

// ---- 中途データ・来院の状態 ----

type Md = { status?: string; deletion?: string | null; resendRequired?: boolean | null; submissionId?: string | null; previousAttemptNotDelivered?: boolean; partialRegistered?: string[]; errorCode?: string | null }

const attemptOf = (submissionId: string, outcome: string, errorCode: string | null = null) => ({
  submissionId,
  attemptNumber: 1,
  mode: 'send',
  startedAt: '2026-12-18T02:19:00Z',
  finishedAt: '2026-12-18T02:20:00Z',
  outcome,
  errorCode,
  unknownCause: null,
})

function medicalData(o: Md) {
  const status = o.status ?? 'not_submitted'
  const submissionId = o.submissionId !== undefined ? o.submissionId : status === 'not_submitted' ? null : 's-md-1'
  return {
    status,
    previousAttemptNotDelivered: o.previousAttemptNotDelivered ?? false,
    rejectionCategory: status === 'rejected' ? 'business_error' : null,
    needsInquiry: status === 'unknown',
    sameDayVisitSubmittedElsewhere: false,
    submissionId,
    lastAttempt: submissionId === null ? null : attemptOf(submissionId, status === 'conflict' ? 'found_different' : status, o.errorCode ?? null),
    externalVisitRef: null,
    differentItems: status === 'conflict' ? ['registered_at'] : null,
    unknownCause: status === 'unknown' ? 'timeout' : null,
    warningCode: null,
    partialRegistered: o.partialRegistered ?? [],
    awaitingBillingMark: status === 'accepted' ? 'marked' : 'not_tried',
    changedAfterSubmission: null,
    receiptVisitCancellation: null,
    visitCancellation: null,
    deletion: o.deletion ?? null,
    automaticResend: null,
    automaticSend: null,
    serverNow,
    resendRequired: o.resendRequired ?? null,
    cancelledDiseaseCount: 0,
  }
}

function visitState(changedParts: string[] | null) {
  return {
    status: 'accepted',
    previousAttemptNotDelivered: false,
    rejectionCategory: null,
    needsInquiry: false,
    sameDayVisitSubmittedElsewhere: false,
    mode: 'submission',
    linked: true,
    unknownCause: null,
    submissionId: 's-visit-1',
    lastAttempt: attemptOf('s-visit-1', 'accepted'),
    externalVisitRef: 'V-0001',
    serverNow,
    changedAfterSubmission: changedParts === null ? null : { parts: changedParts, lastChangedAt: '2026-12-18T05:34:00Z' },
  }
}

type Sent = { url: string; body: Record<string, unknown> }
type Reply = Response | 'network' | Promise<Response>

type Options = {
  md?: Md
  changedParts?: string[]
  /** 受付の状態（受付一覧の行は 'awaiting_billing' のまま。古い一覧から開いた形）。 */
  encounterStatus?: 'awaiting_billing' | 'settled' | 'cancelled'
  /** n 回目（1から）の下見の応答。既定は、送れる内容（回ごとに印だけが違う）。 */
  preview?: (n: number, p: Patient) => Reply
  /** POST の応答を、送られた順に返す（足りなければ最後のもの）。 */
  replies?: (() => Reply)[]
  /** 送信の後に読む中途データの状態。 */
  mdAfter?: Md
  /** 患者ごとに違う中途データの状態（md・mdAfter より優先する）。 */
  mdOf?: (p: Patient) => Md
  /** 開く理由を求める医療機関（今日の受付のない患者）。 */
  reasonRequired?: boolean
}

function scene(opts: Options = {}) {
  const sent: Sent[] = []
  /** 下見を読んだ順の問い合わせ。 */
  const previews: string[] = []
  const reads = new Map<string, number>()
  const state = visitState(opts.changedParts ?? null)
  const md = (p: Patient) => medicalData(opts.mdOf !== undefined ? opts.mdOf(p) : sent.length > 0 && opts.mdAfter !== undefined ? opts.mdAfter : (opts.md ?? {}))
  const status = opts.encounterStatus ?? 'awaiting_billing'
  const rowOf = (p: Patient) => ({
    encounterId: p.encounterId,
    status: 'awaiting_billing',
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: 46,
    sex: p.sex,
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt,
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'first',
    billing: { ...state, medicalData: md(p) },
  })
  const patients = [taro, jiro]
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const [path, query] = url.split('?')
      const params = new URLSearchParams(query ?? '')
      if (method === 'POST') {
        sent.push({ url, body: JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown> })
        const replies = opts.replies ?? [() => json(medicalData({ status: 'accepted' }))]
        const r = replies[Math.min(sent.length - 1, replies.length - 1)]()
        if (r === 'network') throw new TypeError('Failed to fetch')
        return r
      }
      if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (path === '/api/encounters') return json({ serviceDate: '2026-12-18', serverNow, items: patients.map(rowOf) })
      for (const p of patients) {
        if (path === `/api/encounters/${p.encounterId}/medical-data-preview`) {
          previews.push(url)
          if (opts.reasonRequired === true && !params.has('accessReason')) return problem(403, 'access-reason-required')
          const n = (reads.get(p.encounterId) ?? 0) + 1
          reads.set(p.encounterId, n)
          const r = opts.preview === undefined ? json(previewOf(p, n)) : opts.preview(n, p)
          if (r === 'network') throw new TypeError('Failed to fetch')
          return r
        }
        if (path === `/api/encounters/${p.encounterId}`)
          return json({ encounterId: p.encounterId, patientId: p.patientId, serviceDate: '2026-12-18', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'first', status })
        if (path === `/api/encounters/${p.encounterId}/billing-submissions`)
          return json({
            state,
            attempts: [state.lastAttempt],
            mode: 'submission',
            visitLink: { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff },
            medicalData: md(p),
          })
        if (path === `/api/encounters/${p.encounterId}/settlement`)
          return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
        if (path === `/api/patients/${p.patientId}/receipt-system-link`) return json({ externalPatientNumber: 'RS0001', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
        if (path === `/api/patients/${p.patientId}`) {
          if (opts.reasonRequired === true && !params.has('accessReason')) return problem(403, 'access-reason-required')
          return json(detailOf(p))
        }
      }
      return new Response('', { status: 404 })
    }),
  )
  return { sent, previews }
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600, environment: null,
}
/** 会計連携を見るだけの職員（billing.operate がない）。 */
const viewer: Session = { ...clerk, permissions: clerk.permissions.filter((p) => p !== 'billing.operate') }

const show = (session: Session = clerk) =>
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)

async function openFrom(name: RegExp) {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
}

/** 節 3（中途データ）。 */
async function section3(): Promise<HTMLElement> {
  const heading = await screen.findByRole('heading', { name: /^3\. 中途データ/ })
  const section = heading.closest('section')
  if (section === null) throw new Error('見出し「3. 中途データ」を含む section がない')
  return section
}

async function openBilling(session: Session = clerk): Promise<HTMLElement> {
  show(session)
  await openFrom(/架空\s太郎/)
  return section3()
}

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
/** 節 3 に文が出るまで待ち、節 3 の文字を返す。 */
async function waitText(text: string): Promise<string> {
  await waitFor(async () => expect(norm(await section3())).toContain(text))
  return norm(await section3())
}

const SEND = '中途データを確かめて送る'
const RESEND = '中途データを確かめて送り直す'
const NEW_GENERATION = '新しい内容で送り直す'

/** 押せる操作の名前（押せない・出ていないものは入らない）。 */
const enabled = (name: string) => screen.queryAllByRole('button', { name }).filter((b) => !(b as HTMLButtonElement).disabled && b.getAttribute('aria-disabled') !== 'true')

async function press(name: string) {
  await waitFor(() => expect(enabled(name)).toHaveLength(1))
  fireEvent.click(enabled(name)[0])
}

const dialog = (title: string) => screen.findByRole('dialog', { name: title })
/** 送る窓を開き、内容（薬の名前）が出るまで待つ。 */
async function openSend(name = SEND, title = '中途データを送る', content = '架空メトホル錠') {
  await press(name)
  const d = await dialog(title)
  await waitFor(() => expect(norm(d)).toContain(content))
  return d
}
const settleEffects = () => act(async () => new Promise((r) => setTimeout(r, 50)))
const focusNotOnBody = () => waitFor(() => expect(document.activeElement).not.toBe(document.body))

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(serverNow))
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('MD-V2・V2b・V2c・V3：止まる理由（14.4。HZ-171・HZ-168・HZ-170・HZ-106）', () => {
  it('MD-V2（文と操作だけ。見える位置は通し試験）_請求用コードのない検査だけで止まる受付に、1つも送っていないこと・理由・すべてをレセコンで入れる案内を出し、送る操作は押せない。検査の指示の取消・出し直しを案内しない（MD-V2c）', async () => {
    const s = scene({ preview: (n, p) => json(previewOf(p, n, { blockers: [LAB_CODE_MISSING], labsNotSent: [notSent], nutrition: [], nutritionRequestsAwaitingRecord: 1 })) })
    await openBilling()
    const t = await waitText(NOTHING_SENT)
    expect(t).toContain('請求用コードのない検査が2件あります（架空血糖、架空クレアチニン）。このため、ほかの処方・病名・栄養指導も ZERO から送れません。')
    expect(t).toContain('レセコンに、この受付の分がまだ入っていないことを確かめてから')
    expect(t).toContain(ENTER_ALL)
    expect(t).toContain('ZERO からは送れません（上の理由）。')
    expect(t).toContain('この受付の内容（送っていません）')
    expect(t).not.toContain(NOT_YET)
    // 記録がまだない依頼：待つ文が、終わりの文と依頼の知らせの両方に出て、「このまま送れます」と書かない
    expect(t).toContain('今日の栄養指導がこれからなら、その記録の確定を待ってください。')
    expect(t).toContain('今日の指導なら、記録の確定を待ってから、レセコンで入れてください。別の日の指導なら、待たずに入れられます。')
    expect(t).not.toContain('このまま送れます')
    // 送らない検査は、表とは別の枠で、採った検査だけを入れる案内にする（HZ-167）
    expect(t).toContain('ZERO から送らない検査（前の受付の指示）')
    expect(t).toContain('この受付で採った検査だけ、レセコンで入れてください。採ったかどうかは、看護師に確かめてください。')
    expect(t).toMatch(/2026\/11\/19 の指示（架空 一郎）：\s?架空HbA1c前回、架空尿中アルブミン/)
    // MD-V2c（HZ-168・HZ-171：取消の後に出し直せない）
    expect(t).not.toMatch(/出し直|指示を取消|指示の取消|直接入れてください/)
    expect(screen.queryAllByRole('button', { name: SEND }).length).toBeGreaterThan(0) // 理由の見えない消えた操作にしない
    expect(enabled(SEND)).toHaveLength(0)
    expect(s.sent).toHaveLength(0)
  })

  it('MD-V2b_依頼が0件なら、請求用コードだけで止まる受付の案内に、栄養指導を待つ文を出さない', async () => {
    scene({ preview: (n, p) => json(previewOf(p, n, { blockers: [LAB_CODE_MISSING] })) })
    await openBilling()
    const t = await waitText(ENTER_ALL)
    expect(t).not.toContain('今日の栄養指導がこれからなら')
    expect(t).not.toContain('栄養指導の依頼が')
  })

  const LAB = LAB_CODE_MISSING
  type Case = { name: string; blockers: Blocker[]; last: 'admin' | 'wait' | 'all' | 'none'; reasons: string[] }
  const cases: Case[] = [
    { name: '患者番号の対応の変更との組', blockers: [LAB, blocker('patient-link-changed')], last: 'admin', reasons: ['結び付けの後に、レセコンの患者番号の対応が変わりました。'] },
    { name: '患者番号の対応の変更と下書きとの組', blockers: [NG_DRAFT, LAB, blocker('patient-link-changed')], last: 'admin', reasons: ['結び付けの後に、レセコンの患者番号の対応が変わりました。', '確定していない栄養指導の記録が1件あります'] },
    { name: '診察の途中・確定した記録なしとの組', blockers: [blocker('encounter-not-finished'), blocker('no-finalized-record'), LAB], last: 'wait', reasons: ['診察がまだ終わっていません。医師の記録の確定の後に送れます。', '確定した医師の記録がありません。医師に記録の確定を頼んでください。'] },
    { name: '栄養指導の記録の下書きとの組', blockers: [LAB, NG_DRAFT], last: 'wait', reasons: ['確定していない栄養指導の記録が1件あります（書いている職員：架空 栄子）。管理栄養士に、確定か破棄を頼んでください。'] },
    { name: '処方の訂正の下書きとの組', blockers: [blocker('open-prescription-correction'), LAB], last: 'wait', reasons: ['処方の訂正が確定していません。医師に、訂正の確定か破棄を頼んでください。'] },
    { name: '知らない符号との組', blockers: [LAB, blocker('some-new-reason')], last: 'wait', reasons: ['送れない理由があります（some-new-reason）。状態を読み直しても残るときは、管理者に知らせてください。'] },
    { name: '別の受付で送信済み（same-day）だけ', blockers: [blocker('same-day-medical-data-submitted')], last: 'all', reasons: ['同じ日・同じ診療科の別の受付で、中途データを送っています。'] },
    { name: '別の受付で送信済みと書きかけの指示との組', blockers: [blocker('open-order-drafts'), blocker('same-day-medical-data-submitted')], last: 'wait', reasons: ['確定していない処方・検査の指示・栄養指導の依頼があります。医師に、確定か破棄を頼んでください。'] },
    { name: '別の受付で送信済みと送るものなしとの組', blockers: [blocker('same-day-medical-data-submitted'), blocker('medical-data-empty')], last: 'none', reasons: ['送る処方・病名・検査・栄養指導がありません。'] },
    { name: '薬の請求用コードなしだけ', blockers: [DRUG_CODE_MISSING], last: 'all', reasons: ['請求用コードのない薬が1件あります（架空コードなし錠）。このため、ほかの処方・病名・検査・栄養指導も ZERO から送れません。'] },
    { name: '量が多すぎるだけ', blockers: [blocker('medical-data-too-large')], last: 'all', reasons: ['内容が多すぎて、ZERO から送れません。'] },
    { name: '処方の訂正の下書きだけ（手で入れるしかない理由がない）', blockers: [blocker('open-prescription-correction')], last: 'none', reasons: ['処方の訂正が確定していません。'] },
  ]
  it.each(cases)('MD-V2b_終わりの文は1つだけ：$name', async ({ blockers, last, reasons }) => {
    scene({ preview: (n, p) => json(previewOf(p, n, { blockers })) })
    await openBilling()
    const t = await waitText(reasons[0])
    for (const r of reasons) expect(t).toContain(r)
    expect(t).toContain(NOTHING_SENT)
    expect({ admin: t.includes(TELL_ADMIN), wait: t.includes(NOT_YET), all: t.includes(ENTER_ALL) }).toEqual({ admin: last === 'admin', wait: last === 'wait', all: last === 'all' })
    if (last === 'admin') expect(t).toContain('患者番号が、別の患者のものになっているおそれがあります。')
    expect(enabled(SEND)).toHaveLength(0)
    // サーバーの項目名・符号を文に出さない（知らない符号だけは値を出す）
    expect(t).not.toMatch(/patient-link-changed|open-nutrition-record-drafts|same-day-medical-data-submitted/)
  })

  it('14.4_量に直せない処方だけなら「処方を訂正しないときは、」から始め、訂正で送れるようになることも書く', async () => {
    scene({ preview: (n, p) => json(previewOf(p, n, { blockers: [DOSE_NOT_CONVERTIBLE] })) })
    await openBilling()
    const t = await waitText('レセコンへ送る量に直せない処方が1件あります（架空シロップ）。')
    expect(t).toContain('医師に処方の書き方の訂正を頼むと、訂正の確定の後に送れます。')
    expect(t).toContain('処方を訂正しないときは、')
    expect(t).toContain(ENTER_ALL)
  })

  it('14.4_送るものがないだけなら、「1つも送っていません」を出さず、送る操作は押せない（漏れと読ませない）', async () => {
    scene({ preview: (n, p) => json(previewOf(p, n, { blockers: [blocker('medical-data-empty')], drugs: [], diseases: [], labs: [], nutrition: [] })) })
    await openBilling()
    const t = await waitText('送る処方・病名・検査・栄養指導がありません。')
    expect(t).not.toContain(NOTHING_SENT)
    expect(t).not.toContain(ENTER_ALL)
    expect(enabled(SEND)).toHaveLength(0)
  })

  it('MD-V3_送る明細に入らない行（請求用コードのない検査・薬、量に直せない処方）と、書きかけの栄養指導が、内容の表の行に出る', async () => {
    scene({ preview: (n, p) => json(previewOf(p, n, { blockers: [LAB_CODE_MISSING, DRUG_CODE_MISSING, DOSE_NOT_CONVERTIBLE, NG_DRAFT], nutrition: [] })) })
    await openBilling()
    const table = await within(await section3()).findByRole('table')
    const row = (name: RegExp) => norm(within(table).getByRole('row', { name }))
    expect(row(/架空血糖/)).toContain('請求用コードなし')
    expect(row(/架空クレアチニン/)).toContain('請求用コードなし')
    expect(row(/架空コードなし錠/)).toContain('請求用コードなし')
    expect(row(/架空シロップ/)).toContain('量を変換できない')
    expect(row(/架空HbA1c/)).not.toContain('請求用コードなし')
    expect(row(/架空メトホル錠/)).not.toMatch(/請求用コードなし|量を変換できない/)
    expect(norm(table)).toContain('確定していない記録 1件')
    expect(norm(table)).toContain('架空性2型糖尿病')
  })

  it('14.3_送れるときの表に、4つの組を件数つきで出し、0件の組も「なし」と出す。栄養指導は事実だけで、記録を開く操作を置かない', async () => {
    scene({ preview: (n, p) => json(previewOf(p, n, { labs: [], nutritionRequestsAwaitingRecord: 1 })) })
    await openBilling()
    const t = await waitText('送る内容')
    expect(t).toContain('今日の指導なら、記録の確定を待ってから送ってください。別の日の指導なら、このまま送れます。')
    expect(t).not.toContain(NOTHING_SENT)
    const table = norm(within(await section3()).getByRole('table'))
    for (const group of ['処方', '病名', '検査（当日）', '栄養指導']) expect(table).toContain(group)
    expect(table).toContain('なし')
    expect(table).toMatch(/2026\/12\/18 10:35.*30分.*個別/)
    expect(table).toContain('依頼あり')
    expect(table).toContain('架空 栄子')
    expect(table).toContain('行った事実だけを送ります。算定の項目は、レセコンで選んでください。')
    expect(screen.queryByRole('button', { name: /記録を開く/ })).toBeNull()
  })

  it('14.2_来院の受理・結び付けの前は、表も0件も出さず、来院が先であることだけを出す', async () => {
    scene({ preview: (n, p) => json(previewOf(p, n, { blockers: [blocker('visit-link-missing')], externalPatientNumber: null, serviceDate: null, departmentCode: null, owner: null, drugs: [], diseases: [], labs: [], nutrition: [] })) })
    await openBilling()
    const t = await waitText('来院の送信が受理されると、中途データを送れます。')
    expect(t).not.toContain(NOTHING_SENT)
    expect(within(await section3()).queryByRole('table')).toBeNull()
    expect(enabled(SEND)).toHaveLength(0)
  })
})

describe('14.9：下見を読めないとき・権限・受付の状態', () => {
  it.each([
    ['通信の失敗', () => 'network' as const],
    ['500', () => json({}, 500)],
    ['形の違う応答', () => json({ patientId: 'p-1' })],
  ])('下見だけ読めない（%s）：空の表にせず、送る操作は押せない。来院の節はそのまま出す', async (_name, reply) => {
    scene({ preview: reply })
    await openBilling()
    const t = await waitText('中途データの内容を読めませんでした。')
    expect(within(await section3()).queryByRole('table')).toBeNull()
    expect(t).not.toContain(NOTHING_SENT)
    expect(enabled(SEND)).toHaveLength(0)
    expect(screen.getByRole('heading', { name: /^2\. 来院：受理/ })).toBeTruthy()
  })

  it('読み込み中は、送る操作を押せない（内容を見る前に送らせない）', async () => {
    let release: (r: Response) => void = () => undefined
    const s = scene({ preview: () => new Promise<Response>((r) => (release = r)) })
    show()
    await openFrom(/架空\s太郎/)
    await waitFor(() => expect(s.previews).toHaveLength(1))
    await settleEffects()
    expect(enabled(SEND)).toHaveLength(0)
    await act(async () => release(json(previewOf(taro, 1))))
    await waitFor(() => expect(enabled(SEND)).toHaveLength(1))
  })

  it('billing.operate のない職員には、内容と理由は出し、送る・送り直す・照会する操作を出さない', async () => {
    scene({ md: { status: 'rejected', errorCode: 'E02' } })
    await openBilling(viewer)
    expect(await waitText('架空メトホル錠')).toContain('要対応：拒否')
    for (const name of [SEND, RESEND, '中途データを照会する', NEW_GENERATION]) expect(screen.queryByRole('button', { name })).toBeNull()
  })

  it('取消の受付には、送る操作も、レセコンで入れる案内も出さない（古い受付一覧から開いたとき）', async () => {
    scene({ encounterStatus: 'cancelled', preview: (n, p) => json(previewOf(p, n, { blockers: [LAB_CODE_MISSING] })) })
    show()
    await openFrom(/架空\s太郎/)
    await screen.findByRole('heading', { name: /^2\. 来院/ })
    await settleEffects()
    expect(enabled(SEND)).toHaveLength(0)
    expect(norm(document.body)).not.toContain('下の表「この受付の内容」をすべて')
  })

  it('MD-V14（文だけ。形は画面の確認）_会計済みで未送信の受付では、すすめない文を画面と窓の両方に出す', async () => {
    scene({ encounterStatus: 'settled' })
    await openBilling()
    const warning = '会計済みの受付です。中途データの送信をすすめません（レセコンで入れた分と二重になることがあります）。送る前に、レセコンで会計に入っているかを確かめてください。'
    await waitText(warning)
    expect(norm(await openSend())).toContain(warning)
  })

  it('#1039_E1_開く理由を選んで開いた患者では、下見をその理由を付けて読む（理由なしで読まない）', async () => {
    const s = scene({ reasonRequired: true })
    show()
    await openFrom(/架空\s太郎/)
    const d = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    fireEvent.click(within(d).getByRole('radio', { name: 'その他' }))
    fireEvent.click(within(d).getByRole('button', { name: '開く' }))
    await waitText('架空メトホル錠')
    await openSend() // 窓を開くときの読み直しにも付ける
    expect(s.previews.length).toBeGreaterThanOrEqual(2)
    expect(s.previews.every((u) => u === '/api/encounters/e-1/medical-data-preview?accessReason=other')).toBe(true)
  })

  it('#1039_E1_下見が 403 access-reason-required なら、内容を出さず、空の表にも「送るものがない」にもせず、送る操作は押せない（文の言い方は決めていない）', async () => {
    const s = scene({ preview: () => problem(403, 'access-reason-required') })
    const section = await openBilling()
    await waitFor(() => expect(s.previews.length).toBeGreaterThan(0))
    await settleEffects()
    expect(within(section).queryByRole('table')).toBeNull()
    expect(norm(section)).not.toContain('送る処方・病名・検査・栄養指導がありません')
    expect(norm(section)).not.toContain('読み込んでいます')
    expect(enabled(SEND)).toHaveLength(0)
    expect(within(section).queryAllByRole('alert').length + within(section).queryAllByRole('status').length).toBeGreaterThan(0) // 読めないことを知らせる
    expect(s.previews.length).toBeLessThan(5) // 読み直しを繰り返さない
  })
})

describe('MD-V6：開いている患者・受付と違う下見を出さない（HZ-106）', () => {
  it.each([
    ['患者だけ違う', { patientId: 'p-2' }],
    ['受付だけ違う', { encounterId: 'e-2' }],
  ])('MD-V6_%s応答なら、内容も送る操作も出さず、開き直すよう書く', async (_name, wrong) => {
    const s = scene({ preview: (n, p) => json({ ...previewOf(p, n, { drugs: [drug('別人の架空薬')] }), ...wrong }) })
    await openBilling()
    const t = await waitText(MISMATCH)
    expect(t).not.toContain('別人の架空薬')
    expect(within(await section3()).queryByRole('table')).toBeNull()
    expect(enabled(SEND)).toHaveLength(0)
    expect(s.sent).toHaveLength(0)
  })

  it('MD-V6_窓を開くときの読み直しだけが違う患者のものなら、窓を出さず、何も送らない', async () => {
    const s = scene({ preview: (n, p) => json(n === 1 ? previewOf(p, n) : { ...previewOf(p, n, { drugs: [drug('別人の架空薬')] }), patientId: 'p-2' }) })
    await openBilling()
    await press(SEND)
    await waitText(MISMATCH)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(norm(document.body)).not.toContain('別人の架空薬')
    expect(s.sent).toHaveLength(0)
  })

  it('MD-V6_患者を切り替えた後に前の患者の下見が届いても、今の患者の内容だけを出し、送信は今の患者・受付・印で行う', async () => {
    let late: (r: Response) => void = () => undefined
    const s = scene({
      preview: (n, p) => (p === taro && n === 1 ? new Promise<Response>((r) => (late = r)) : json(previewOf(p, n, { drugs: [drug(p === taro ? '太郎の架空薬' : '次郎の架空薬')] }))),
    })
    show()
    await openFrom(/架空\s太郎/)
    await waitFor(() => expect(s.previews).toHaveLength(1))
    await openFrom(/架空\s次郎/)
    await waitText('次郎の架空薬')
    await act(async () => late(json(previewOf(taro, 99, { drugs: [drug('太郎の架空薬')] }))))
    await settleEffects()
    expect(norm(document.body)).not.toContain('太郎の架空薬')
    expect(norm(await section3())).toContain('次郎の架空薬')

    const d = await openSend(SEND, '中途データを送る', '次郎の架空薬')
    expect(norm(d)).toContain('架空 次郎')
    fireEvent.click(within(d).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/encounters/e-2/medical-data-submissions')
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-2', expectedContentsVersion: versionOf(2) })
  })

  // 14.5 の「患者の照らし」：遅れて届いた送信の応答も、頼んだときの「開いた回」と違えば捨てる。照会は窓を出さないので、待つ間に患者を切り替えられる。
  // 前の患者の「受理」が今の患者の画面に出ると、今の患者の分も送れたと読み、送り漏れる。
  const ownDrug = (n: number, p: Patient) => json(previewOf(p, n, { drugs: [drug(p === taro ? '太郎の架空薬' : '次郎の架空薬')] }))

  /** 太郎の応答を待つ間に次郎を開き、次郎の画面が落ち着いてから太郎の応答を届ける。次郎の画面の文字・フォーカス・窓が何も変わらず、次郎の送信がそのまま使えることを確かめる。 */
  async function lateReplyLeavesJiroAlone(s: { sent: Sent[] }, deliver: () => void) {
    await openFrom(/架空\s次郎/)
    await waitText('次郎の架空薬')
    await waitFor(() => expect(enabled(SEND)).toHaveLength(1))
    await settleEffects()
    expect(screen.queryByRole('dialog')).toBeNull() // 太郎の送る窓を、次郎の画面に残さない
    const before = norm(document.body)
    const focused = document.activeElement
    expect(before).toContain('未送信')
    expect(before).not.toContain('太郎の架空薬')

    await act(async () => deliver())
    await settleEffects()
    expect(norm(document.body)).toBe(before) // 太郎の結果の知らせも、状態の変化も出ない
    expect(document.activeElement).toBe(focused)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(s.sent).toHaveLength(1) // 遅れた応答をきっかけに、何も送らない

    const d = await openSend(SEND, '中途データを送る', '次郎の架空薬')
    expect(norm(d)).toContain('架空 次郎')
    fireEvent.click(within(d).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(s.sent).toHaveLength(2))
    expect(s.sent[1].url).toBe('/api/encounters/e-2/medical-data-submissions')
    expect(s.sent[1].body.patientId).toBe('p-2')
    expect(s.sent[1].body.idempotencyKey).not.toBe(s.sent[0].body.idempotencyKey)
  }

  it('MD-V6_患者を切り替えた後に前の患者の照会の応答（受理）が届いても、今の患者の画面に知らせも状態も出さず、今の患者の送信はそのまま使える', async () => {
    let late: (r: Response) => void = () => undefined
    const s = scene({
      mdOf: (p) => (p === taro ? { status: 'unknown' } : {}),
      preview: ownDrug,
      replies: [() => new Promise<Response>((r) => (late = r)), () => json(medicalData({ status: 'accepted' }))],
    })
    await openBilling()
    await press('中途データを照会する')
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/billing-submissions/s-md-1/inquiries')
    await lateReplyLeavesJiroAlone(s, () => late(json(medicalData({ status: 'accepted' }))))
  })

  it.each([
    ['受理', () => json(medicalData({ status: 'accepted' }))],
    ['409 contents-changed', () => problem(409, 'contents-changed')],
    ['結果が分からない 503', () => problem(503, 'attempt-result-not-recorded')],
  ])('MD-V6_患者を切り替えた後に前の患者の送信の応答（%s）が届いても、今の患者の画面に知らせも窓も状態も出さず、今の患者の送信はそのまま使える', async (_name, reply) => {
    let late: (r: Response) => void = () => undefined
    const s = scene({
      mdOf: () => ({}),
      preview: ownDrug,
      replies: [() => new Promise<Response>((r) => (late = r)), () => json(medicalData({ status: 'accepted' }))],
    })
    await openBilling()
    fireEvent.click(within(await openSend(SEND, '中途データを送る', '太郎の架空薬')).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/encounters/e-1/medical-data-submissions')
    await lateReplyLeavesJiroAlone(s, () => late(reply()))
  })
})

describe('MD-V7・送る窓：見た内容だけを送る（14.5。HZ-111）', () => {
  /** 回ごとに薬の名前と印が変わる下見（窓に出した内容と、送った印が同じ回のものかを見分ける）。 */
  const numbered = (n: number, p: Patient) => json(previewOf(p, n, { drugs: [drug(`架空錠${n}番`)] }))
  const shownIn = (d: HTMLElement) => Number(/架空錠(\d+)番/.exec(norm(d))?.[1])

  it('窓に、対象の患者・受付（日付つき）・レセコンの患者番号・件数・全部の内容を出し、最初のフォーカスは見出し（Enter 1回で送らない）', async () => {
    const s = scene({ preview: (n, p) => json(previewOf(p, n, { labsNotSent: [notSent] })) })
    await openBilling()
    const d = await openSend()
    const t = norm(d)
    for (const text of ['架空 太郎', '0001234', '2026/12/18', 'RS0001', 'V-0001', '次の内容を、まとめて1回でレセコンへ送ります。', '架空性2型糖尿病', '架空HbA1c', '架空 栄子', 'ZERO から送らない検査']) expect(t).toContain(text)
    expect(t).toMatch(/処方 1行・病名 1件・検査 1件・栄養指導 1件/)
    expect(document.activeElement).toBe(within(d).getByRole('heading', { name: '中途データを送る' }))
    expect(within(d).getByRole('button', { name: 'やめる' })).toBeTruthy()
    expect(s.sent).toHaveLength(0)
  })

  it('MD-V7_送る本文は、開いた患者・新しい鍵・窓に出した下見の印だけ。開く前の下見の印や、送る直前に読み直した印を送らない', async () => {
    const s = scene({ preview: numbered, mdAfter: { status: 'accepted' } })
    await openBilling()
    await waitText('架空錠1番')
    const d = await openSend(SEND, '中途データを送る', '架空錠2番') // 開くたびに読み直す
    const shown = shownIn(d)
    fireEvent.click(within(d).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/encounters/e-1/medical-data-submissions')
    expect(Object.keys(s.sent[0].body).sort()).toEqual(['expectedContentsVersion', 'idempotencyKey', 'patientId'])
    expect(s.sent[0].body.patientId).toBe('p-1')
    expect(s.sent[0].body.expectedContentsVersion).toBe(versionOf(shown))
    expect(s.sent[0].body.idempotencyKey).toMatch(/^[0-9a-f-]{36}$/)
  })

  it('MD-V7_409 contents-changed なら窓を閉じ、1つも送っていないことを書き、読み直した印で自動で送り直さない。もう一度開いて見直した内容の印と新しい鍵で送る', async () => {
    const s = scene({ preview: numbered, replies: [() => problem(409, 'contents-changed'), () => json(medicalData({ status: 'accepted' }))] })
    await openBilling()
    fireEvent.click(within(await openSend(SEND, '中途データを送る', '架空錠2番')).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.body)).toContain(CONTENTS_CHANGED))
    expect(screen.queryByRole('dialog')).toBeNull()
    await waitText('架空錠3番') // 読み直した内容が出る
    await settleEffects()
    expect(s.sent).toHaveLength(1)
    await focusNotOnBody()

    await press(SEND)
    const d = await dialog('中途データを送る')
    await waitFor(() => expect(shownIn(d)).toBeGreaterThan(3))
    fireEvent.click(within(d).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(s.sent).toHaveLength(2))
    expect(s.sent[1].body.expectedContentsVersion).toBe(versionOf(shownIn(d) || 4))
    expect(s.sent[1].body.idempotencyKey).not.toBe(s.sent[0].body.idempotencyKey)
  })

  it('MD-V7_削除の後の新しい世代も、内容を窓に出し、置き換える送信と、窓に出した下見の印を送る', async () => {
    const s = scene({ md: { status: 'accepted', deletion: 'deleted', resendRequired: true }, preview: numbered })
    await openBilling()
    const d = await openSend(NEW_GENERATION, NEW_GENERATION, '架空錠2番')
    expect(norm(d)).toContain('削除した中途データの代わりに、新しい中途データとして送ります。')
    const shown = shownIn(d)
    fireEvent.click(within(d).getByRole('button', { name: NEW_GENERATION }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/encounters/e-1/medical-data-submissions')
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', replacesSubmissionId: 's-md-1', expectedContentsVersion: versionOf(shown) })
  })

  it('14.5・14.4_削除の後の新しい世代も、止まる理由があれば押せず、「削除の後、新しい中途データは1つも送っていません」と書く', async () => {
    scene({ md: { status: 'accepted', deletion: 'deleted', resendRequired: true }, preview: (n, p) => json(previewOf(p, n, { blockers: [LAB_CODE_MISSING] })) })
    await openBilling()
    const t = await waitText('削除の後、新しい中途データは1つも送っていません')
    expect(t).toContain('レセコンからは削除したままです。')
    expect(enabled(NEW_GENERATION)).toHaveLength(0)
  })

  it('MD-V4_窓を開いた後に止まる理由が2つできて 409 になったら、窓を閉じ、1つも送っていないこと・すべての理由・まだ入れないことを並べ、フォーカスを知らせに置く', async () => {
    let blocked = false
    const s = scene({
      preview: (n, p) => json(previewOf(p, n, blocked ? { blockers: [LAB_CODE_MISSING, NG_DRAFT] } : {})),
      replies: [
        () => {
          blocked = true
          return problem(409, 'open-nutrition-record-drafts', { openDraftCount: 1 }) // 409 は最初の1つだけ
        },
      ],
    })
    await openBilling()
    fireEvent.click(within(await openSend()).getByRole('button', { name: '中途データを送る' }))
    const t = await waitText(NOTHING_SENT)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(t).toContain('確定していない栄養指導の記録が1件あります')
    expect(t).toContain('請求用コードのない検査が2件あります')
    expect(t).toContain(NOT_YET)
    expect(t).not.toContain(ENTER_ALL)
    expect(enabled(SEND)).toHaveLength(0)
    const section = await section3()
    await waitFor(() => expect(section.contains(document.activeElement)).toBe(true)) // MD-V12
    expect(s.sent).toHaveLength(1)
  })

  it('14.5_窓を開くときの読み直しで止まる理由が見つかれば、窓を開かず、理由を出してフォーカスを置く', async () => {
    const s = scene({ preview: (n, p) => json(previewOf(p, n, n === 1 ? {} : { blockers: [blocker('open-prescription-correction')] })) })
    await openBilling()
    await press(SEND)
    await waitText('処方の訂正が確定していません。')
    expect(screen.queryByRole('dialog')).toBeNull()
    await focusNotOnBody()
    expect(s.sent).toHaveLength(0)
  })

  it('14.5_送信の間は窓の操作を押せず、二度押しでも要求は1件', async () => {
    let release: (r: Response) => void = () => undefined
    const s = scene({ replies: [() => new Promise<Response>((r) => (release = r))] })
    await openBilling()
    const d = await openSend()
    const go = within(d).getByRole('button', { name: '中途データを送る' })
    fireEvent.click(go)
    fireEvent.click(go)
    await waitFor(() => expect(s.sent).toHaveLength(1))
    await settleEffects()
    expect(within(d).getByRole('button', { name: 'やめる' })).toHaveProperty('disabled', true)
    fireEvent.keyDown(d, { key: 'Escape' })
    expect(screen.queryByRole('dialog')).not.toBeNull()
    expect(s.sent).toHaveLength(1)
    await act(async () => release(json(medicalData({ status: 'accepted' }))))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
  })

  it.each([
    ['応答が届かない', () => 'network' as const],
    ['503 attempt-result-not-recorded', () => problem(503, 'attempt-result-not-recorded')],
    ['500', () => json({}, 500)],
  ])('14.5・MD-V12_%s：「1つも送っていません」と書かず、確かめ直しは同じ鍵・同じ印・同じ本文で送る（HZ-107）', async (_name, first) => {
    const s = scene({ replies: [first, () => json(medicalData({ status: 'accepted' }))], mdAfter: { status: 'accepted' } })
    await openBilling()
    fireEvent.click(within(await openSend()).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.body)).toContain(UNKNOWN_RESULT))
    expect(norm(document.body)).not.toContain('1つも送っていません')
    await focusNotOnBody()
    await press('送られたか確かめる')
    await waitFor(() => expect(s.sent).toHaveLength(2))
    expect(s.sent[1]).toEqual(s.sent[0])
    await waitFor(() => expect(norm(document.body)).toContain('レセコンが受理しました。'))
    await focusNotOnBody()
  })

  it('MD-V12_受理の後は完了の知らせにフォーカス。［やめる］・Esc は何も送らず、窓を開いたボタンに戻す', async () => {
    const s = scene({ mdAfter: { status: 'accepted' } })
    await openBilling()
    fireEvent.click(within(await openSend()).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: SEND })))
    await openSend()
    fireEvent.keyDown(await dialog('中途データを送る'), { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: SEND })))
    expect(s.sent).toHaveLength(0)

    fireEvent.click(within(await openSend()).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.activeElement)).toMatch(/中途データを送りました（\d\d:\d\d）。レセコンが受理しました。/))
  })

  it('14.5_送った結果が受理でなければ（一部だけ登録）、受理したとは書かず、状態を確かめるよう書く', async () => {
    scene({ replies: [() => json(medicalData({ status: 'partial', partialRegistered: ['drugs'] }))], mdAfter: { status: 'partial', partialRegistered: ['drugs'] } })
    await openBilling()
    fireEvent.click(within(await openSend()).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.body)).toMatch(/中途データを送りました（\d\d:\d\d）。結果は下の状態を確かめてください。/))
    expect(norm(document.body)).not.toContain('レセコンが受理しました。')
    expect(await waitText('要対応：一部だけ登録（薬・検査・栄養指導だけ入り、病名が入っていない）')).not.toContain(NOTHING_SENT)
  })

  it.each([
    ['receipt-medical-data-exists', 409, '中途データが既にあります（ZERO から送ったものではありません）。二重にしないよう、1つも送っていません。'],
    ['already-submitted', 409, 'この操作は受け付けられませんでした（ここからは送っていません）。'],
    ['receipt-medical-data-list-unavailable', 503, 'レセコンの中途データを読めなかったため、1つも送っていません。'],
    ['visit-link-changed', 409, 'レセコンの受付の状態が変わったため、1つも送っていません。'],
    ['unexpected-reason', 409, '中途データを送れませんでした（1つも送っていません）。状態を読み直しました。'],
  ])('14.5_%s の文を出し、「送れたか分からない」にせず、フォーカスを body に落とさない', async (type, status, text) => {
    const s = scene({ replies: [() => problem(status, type)] })
    await openBilling()
    fireEvent.click(within(await openSend()).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(norm(document.body)).toContain(text))
    expect(norm(document.body)).not.toContain(UNKNOWN_RESULT)
    if (type === 'already-submitted') expect(norm(document.body)).not.toContain('1つも送っていません') // ほかの職員が送った分がある
    await focusNotOnBody()
    expect(s.sent).toHaveLength(1)
  })
})

describe('MD-V10・V15・14.6：不明・拒否・相違のときの操作（HZ-107）', () => {
  it('MD-V10（画面の側だけ）_不明では照会だけを出し、送る・送り直す操作も、レセコンで入れる案内も出さない。照会は今の患者・受付で送る', async () => {
    const s = scene({ md: { status: 'unknown' }, preview: (n, p) => json(previewOf(p, n, { blockers: [LAB_CODE_MISSING] })), replies: [() => json(medicalData({ status: 'accepted' }))], mdAfter: { status: 'accepted' } })
    await openBilling()
    const t = await waitText('不明')
    expect(t).not.toContain(NOTHING_SENT)
    expect(t).not.toContain(ENTER_ALL)
    for (const name of [SEND, RESEND, NEW_GENERATION]) expect(enabled(name)).toHaveLength(0)
    await press('中途データを照会する')
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(s.sent[0].url).toBe('/api/billing-submissions/s-md-1/inquiries')
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1' })
    expect(typeof s.sent[0].body.attemptKey).toBe('string')
  })

  it('14.6_拒否では符号を出し、送り直しの窓に前回の結果を出して、同じ世代の送り直しの口へ印なしで送る', async () => {
    const s = scene({ md: { status: 'rejected', errorCode: 'E02' }, mdAfter: { status: 'accepted' } })
    await openBilling()
    expect(await waitText('要対応：拒否')).toContain('E02')
    const d = await openSend(RESEND, '中途データを送り直す')
    expect(norm(d)).toMatch(/前回の結果：拒否（符号 E02）/)
    fireEvent.click(within(d).getByRole('button', { name: '中途データを送り直す' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/billing-submissions/s-md-1/resends')
    expect(Object.keys(s.sent[0].body).sort()).toEqual(['attemptKey', 'encounterId', 'patientId'])
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1' })
  })

  it('14.6・#1039_E2_拒否の後に処方の訂正の下書きができていれば、送り直しを押せず、理由を出す（訂正の前の処方を送らせない）', async () => {
    const s = scene({ md: { status: 'rejected', errorCode: 'E02' }, preview: (n, p) => json(previewOf(p, n, { blockers: [blocker('open-prescription-correction')] })) })
    await openBilling()
    await waitText('処方の訂正が確定していません。医師に、訂正の確定か破棄を頼んでください。')
    expect(enabled(RESEND)).toHaveLength(0)
    expect(s.sent).toHaveLength(0)
  })

  it('14.5_送り直しが 409 source-changed-since-submission なら、次の窓は新しい世代（置き換える送信と、見直した内容の印）で送る', async () => {
    const s = scene({ md: { status: 'rejected', errorCode: 'E02' }, replies: [() => problem(409, 'source-changed-since-submission'), () => json(medicalData({ status: 'accepted' }))] })
    await openBilling()
    fireEvent.click(within(await openSend(RESEND, '中途データを送り直す')).getByRole('button', { name: '中途データを送り直す' }))
    await waitFor(() => expect(norm(document.body)).toContain('前に送った後で、ZERO の内容が変わりました。1つも送っていません。'))
    await focusNotOnBody()
    const d = await openSend(RESEND, '中途データを送り直す')
    fireEvent.click(within(d).getByRole('button', { name: '中途データを送り直す' }))
    await waitFor(() => expect(s.sent).toHaveLength(2))
    expect(s.sent[1].url).toBe('/api/encounters/e-1/medical-data-submissions')
    expect(s.sent[1].body).toMatchObject({ patientId: 'p-1', replacesSubmissionId: 's-md-1' })
    expect(String(s.sent[1].body.expectedContentsVersion)).toMatch(/^v\d+A+$/)
  })

  it('MD-V15_相違（レセコンに内容の違う中途データがある）で止まる理由があれば、理由は見えるが、「1つも送っていません」と「すべて入れて」を出さず、送り直しは押せない', async () => {
    scene({ md: { status: 'conflict' }, preview: (n, p) => json(previewOf(p, n, { blockers: [LAB_CODE_MISSING] })) })
    await openBilling()
    const t = await waitText('請求用コードのない検査が2件あります')
    expect(t).not.toContain(NOTHING_SENT)
    expect(t).not.toContain(ENTER_ALL)
    expect(t).not.toContain(NOT_YET)
    expect(enabled(RESEND)).toHaveLength(0)
    expect(enabled('中途データを照会する')).toHaveLength(1)
  })

  it.each([
    ['unknown', '削除を照会する', 'inquiries'],
    ['still_present', '削除を送り直す', null],
    ['auth_failure', '削除を送り直す', null],
  ])('14.6_削除の状態 %s では［%s］を出し、新しい内容の送信を出さない', async (deletion, name, path) => {
    const s = scene({ md: { status: 'accepted', submissionId: 's-md-1', deletion } })
    // 台帳の削除は、削除の送信の行（submissionId）を持つ
    const base = globalThis.fetch
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const r = await base(input, init)
        if ((init?.method ?? 'GET') !== 'GET' || !String(input).endsWith('/billing-submissions')) return r
        const body = (await r.json()) as Record<string, unknown>
        return json({ ...body, medicalDataDeletion: { submissionId: 's-del-1', status: deletion, lastAttempt: null, serverNow } })
      }),
    )
    await openBilling()
    await waitFor(() => expect(enabled(name)).toHaveLength(1))
    for (const other of [SEND, RESEND, NEW_GENERATION]) expect(enabled(other)).toHaveLength(0)
    if (path !== null) {
      await press(name)
      await waitFor(() => expect(s.sent).toHaveLength(1))
      expect(s.sent[0].url).toBe(`/api/billing-submissions/s-del-1/${path}`)
      expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1' })
    }
  })
})

describe('MD-V16：削除の窓の注意（14.8。HZ-111・HZ-138・HZ-156）', () => {
  const deleteWindow = async () => {
    await press('中途データを削除する')
    const d = await dialog('中途データを削除する')
    await settleEffects()
    return norm(d)
  }

  it('MD-V16_止まる理由（請求用コードのない検査）があれば、削除の後に送り直せないことを窓に出す。削除は止めない', async () => {
    const s = scene({ md: { status: 'accepted' }, changedParts: ['prescriptions'], preview: (n, p) => json(previewOf(p, n, { blockers: [LAB_CODE_MISSING] })) })
    await openBilling()
    await waitText('今の ZERO の内容')
    const t = await deleteWindow()
    expect(t).toContain(CANNOT_RESEND_AFTER_DELETE)
    expect(t).toContain('削除すると、レセコンにこの受付の中途データがなくなります。')
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '中途データを削除する' }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe('/api/billing-submissions/s-md-1/deletions')
  })

  it.each([
    ['送った内容をすべて取消した受付（medical-data-empty）', [blocker('medical-data-empty')]],
    ['止まる理由のない受付', []],
  ])('MD-V16_%sでは、その注意を出さない（正しい削除をためらわせない）', async (_name, blockers) => {
    scene({ md: { status: 'accepted' }, changedParts: ['prescriptions'], preview: (n, p) => json(previewOf(p, n, { blockers })) })
    await openBilling()
    await settleEffects()
    expect(await deleteWindow()).not.toContain(CANNOT_RESEND_AFTER_DELETE)
  })
})

describe('MD-V8（画面B の側）：「送った後に変わった」の部分の名前（14.7）', () => {
  it.each([
    [['lab_orders'], '送った後に変わった：検査の指示（最後の変更 2026/12/18 14:34）'],
    [['nutrition'], '送った後に変わった：栄養指導の記録（最後の変更 2026/12/18 14:34）'],
    [['nutrition', 'lab_orders', 'records'], '送った後に変わった：診察の記録、検査の指示、栄養指導の記録（最後の変更 2026/12/18 14:34）'],
    [['something_new'], '送った後に変わった：不明な部分（something_new）（最後の変更 2026/12/18 14:34）'],
  ])('MD-V8_%j', async (parts, text) => {
    scene({ md: { status: 'accepted' }, changedParts: parts })
    await openBilling()
    await waitText(text)
  })
})

describe('MD-V8・V9（受付一覧の側）：絞り込みで送り忘れと変わった受付を探せる（14.7）', () => {
  it('会計連携の絞り込みに「中途データ：未送信」と「送った後に変わった」があり、選ぶと当たる受付だけが残る', async () => {
    scene() // 来院は受理、中途データは未送信、印なしの2件
    show()
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
    expect(norm(await screen.findByRole('row', { name: /架空\s太郎/ }))).toContain('中途データ：未送信')
    const select = screen.getByLabelText('会計連携で絞る') as HTMLSelectElement
    const valueOf = (label: string) => {
      const option = [...select.options].find((o) => o.textContent === label)
      expect(option, `選択肢「${label}」`).toBeDefined()
      return option!.value
    }
    fireEvent.change(select, { target: { value: valueOf('中途データ：未送信') } })
    expect(screen.getAllByRole('row', { name: /架空\s[太次]郎/ })).toHaveLength(2)
    fireEvent.change(select, { target: { value: valueOf('送った後に変わった') } })
    expect(screen.queryAllByRole('row', { name: /架空\s[太次]郎/ })).toHaveLength(0)
  })
})
