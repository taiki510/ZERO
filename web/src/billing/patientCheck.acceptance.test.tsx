// #1636 の A（リスクA）の実装前の受入テスト：画面B で、レセコンの患者と照らした結果（対応づけ・来院・中途データ）と、早すぎる照会の待ちを見せる。
// 実装より先に、実装者とは別に qa が書いた。架空の患者だけを使う。
// 画面の設計：docs/specs/billing-link-m3-ui.md 15節（確かめの表 15.8 の OA-V 番号を名前に入れた。名前の括弧に、確かめた範囲を書く）。API：docs/specs/orca-adapter.md 4.1・4.2・5節。
// 偽のサーバーの 409 には、本物が返さないはずの目印（相手の患者のカナ）も入れ、画面が応答の余りを出さないことも見る。
// 文は空白（改行・全角の空白）を全部除いて照らす。番号の付いた並び（1. 2. 3.）は、数字を文字で書くか並びの印で出すか決まっていないので、数字を含めない。
// 見える位置（スクロールせずに見える・下の節が動かない）は jsdom では確かめられない（OA-V2・V3、V7・V11 の位置は通し試験・画面の確認）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerkStaff = { staffId: 'c-1', displayName: '架空 医事' }
const department = { id: 'dep-1', code: '01', name: '内科' }
const serverNow = '2026-12-18T02:20:00Z' // 11:20（Asia/Tokyo）
const inquirableAt = '2026-12-18T02:24:00Z' // 11:24
const STRANGER = 'ベツジンメジルシ'
const ADDRESS = '架空県架空市1-2-3'

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Record<string, unknown> = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, receiptNameKana: STRANGER, ...extra }, status)
const html = (status: number) => new Response(`<html><body>${status}</body></html>`, { status, headers: { 'Content-Type': 'text/html' } })

type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; encounters: string[] }
const taro: Patient = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', encounters: ['e-1', 'e-3'] }
const jiro: Patient = { patientId: 'p-2', patientNumber: '5678', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1975-05-05', encounters: ['e-2'] }
const acceptedAtOf: Record<string, string> = { 'e-1': '2026-12-18T00:31:00Z', 'e-2': '2026-12-18T00:40:00Z', 'e-3': '2026-12-18T01:10:00Z' } // 09:31・09:40・10:10

type Wait = { inquirableAt: string | null; inquiryWaitSeconds: number | null }
const noWait: Wait = { inquirableAt: null, inquiryWaitSeconds: null }
const wait20: Wait = { inquirableAt, inquiryWaitSeconds: 20 }
type Status = 'not_submitted' | 'accepted' | 'unknown' | 'rejected'
type MdStatus = Status | 'accepted_with_warning' | 'partial'
type Reply = Response | 'network' | Promise<Response>
type Sent = { url: string; body: Record<string, unknown> }

/** 偽のサーバー。試験の途中で書き換えると、次の読みから効く。 */
type Server = {
  link: { number: string; verification: 'matched' | 'not_verified' } | null
  sex: string
  address: string | null
  visit: Status
  visitWait: Wait
  md: MdStatus
  /** 最新の世代の中途データの送信の ID。削除の後に新しい世代が台帳に書かれると替わる。 */
  mdId: string
  mdWait: Wait
  /** 最新の世代の削除の状態。削除の後も、status は削除した世代の結果（受理など）のまま（BillingOperations.StateJson）。新しい世代ができると null。 */
  deletion: string | null
  deletionWait: Wait
  ledger: 'ok' | '500'
  blockers: { code: string; lines?: unknown }[]
  /** 送った順の POST の答え。尽きたら応答が届かない形にする。 */
  replies: (() => Reply)[]
  readonly sent: Sent[]
  readonly reads: string[]
}

const attempt = (id: string, outcome: string) => ({ submissionId: id, attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T02:19:00Z', finishedAt: '2026-12-18T02:20:00Z', outcome, errorCode: outcome === 'rejected' ? '90' : null, unknownCause: outcome === 'unknown' ? 'timeout' : null })
const stateOf = (id: string, status: MdStatus, wait: Wait) => ({
  status,
  previousAttemptNotDelivered: false,
  rejectionCategory: status === 'rejected' ? 'other_terminal_in_use' : null,
  needsInquiry: status === 'unknown',
  sameDayVisitSubmittedElsewhere: false,
  unknownCause: status === 'unknown' ? 'timeout' : null,
  submissionId: status === 'not_submitted' ? null : id,
  lastAttempt: status === 'not_submitted' ? null : attempt(id, status),
  serverNow,
  changedAfterSubmission: null,
  receiptVisitCancellation: null,
  visitCancellation: null,
  ...wait,
})
const visitOf = (s: Server) => ({ ...stateOf('s-visit-1', s.visit, s.visitWait), mode: 'submission', linked: s.visit === 'accepted', externalVisitRef: s.visit === 'accepted' ? 'V-0001' : null })
const mdOf = (s: Server) => ({
  ...stateOf(s.mdId, s.md, s.mdWait),
  externalVisitRef: null,
  differentItems: null,
  warningCode: s.md === 'accepted_with_warning' ? 'K2' : null,
  partialRegistered: s.md === 'partial' ? ['drugs'] : [],
  awaitingBillingMark: s.md === 'accepted' ? 'marked' : 'not_tried',
  deletion: s.deletion,
  automaticResend: null,
  automaticSend: null,
  resendRequired: s.deletion === 'deleted' ? true : null, // 削除が deleted のときだけ値がある
  cancelledDiseaseCount: 0,
})
const linkBody = (number: string, verification: string) => ({ externalPatientNumber: number, linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification })

function serve(init: Partial<Server> = {}): Server {
  const s: Server = {
    link: { number: '00123', verification: 'matched' }, sex: 'male', address: ADDRESS, visit: 'not_submitted', visitWait: noWait, md: 'not_submitted', mdId: 's-md-1', mdWait: noWait,
    deletion: null, deletionWait: noWait, ledger: 'ok', blockers: [], replies: [], sent: [], reads: [], ...init,
  }
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, request?: RequestInit) => {
    const url = String(input)
    if ((request?.method ?? 'GET') === 'POST') {
      s.sent.push({ url, body: JSON.parse(String(request?.body ?? '{}')) as Record<string, unknown> })
      const r = s.replies[s.sent.length - 1]?.() ?? 'network'
      if (r === 'network') throw new TypeError('Failed to fetch')
      return r
    }
    s.reads.push(url)
    const path = url.split('?')[0]
    if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (path === '/api/encounters')
      return json({
        serviceDate: '2026-12-18', serverNow,
        items: [taro, jiro].flatMap((p) => p.encounters.map((encounterId) => ({
          encounterId, patientId: p.patientId, patientNumber: p.patientNumber, name: p.name, nameKana: p.nameKana, birthDate: p.birthDate, age: 46, sex: s.sex, hasSameKana: false, hasActiveIdentityLink: false,
          status: 'awaiting_billing', acceptedAt: acceptedAtOf[encounterId], department, attendingPhysician: doctor, visitKind: 'first', billing: { ...visitOf(s), medicalData: mdOf(s) },
        }))),
      })
    for (const p of [taro, jiro]) {
      if (path === `/api/patients/${p.patientId}/receipt-system-link`) return json(s.link === null ? null : linkBody(s.link.number, s.link.verification))
      if (path === `/api/patients/${p.patientId}`)
        return json({
          patientId: p.patientId, patientNumber: p.patientNumber, name: p.name, nameKana: p.nameKana, birthDate: p.birthDate, sex: s.sex, age: 46, hasSameKana: false, hasActiveIdentityLink: false,
          demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
          postalCode: null, address: s.address, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
        })
      for (const e of p.encounters) {
        if (path === `/api/encounters/${e}`) return json({ encounterId: e, patientId: p.patientId, serviceDate: '2026-12-18', acceptedAt: acceptedAtOf[e], department, attendingPhysician: doctor, visitKind: 'first', status: 'awaiting_billing' })
        if (path === `/api/encounters/${e}/settlement`) return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
        if (path === `/api/encounters/${e}/billing-submissions`) {
          if (s.ledger === '500') return html(500)
          return json({
            correctionContentsVersion: 'ccv-1', state: visitOf(s), attempts: s.visit === 'not_submitted' ? [] : [visitOf(s).lastAttempt], mode: 'submission',
            visitLink: s.visit === 'accepted' ? { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff } : null,
            medicalData: mdOf(s),
            medicalDataDeletion: s.deletion === null ? null : { submissionId: 's-del-1', targetSubmissionId: s.mdId, status: s.deletion, needsInquiry: s.deletion === 'unknown', lastAttempt: null, ...s.deletionWait },
          })
        }
        if (path === `/api/encounters/${e}/medical-data-preview`)
          return json({
            patientId: p.patientId, encounterId: e, externalPatientNumber: s.link?.number ?? '00123', serviceDate: '2026-12-18', departmentCode: '01', owner: 'zero', contentsVersion: s.blockers.length === 0 ? 'v1'.padEnd(43, 'A') : null,
            drugs: [],
            diseases: [{ itemNo: 1, diseaseId: 'dz-1', versionId: 'dv-1', versionNumber: 1, changeKind: 'added', claimCode: '9000001', coded: true, name: '架空病名', modifiers: [], startedOn: '2026-12-01', suspected: false, primary: true, outcome: 'none', outcomeOn: null }],
            labs: [], nutrition: [],
            labsNotSent: [{ labOrderId: 'lo-7', orderedOn: '2026-11-19', orderedBy: 'd-1', orderedByName: '架空 一郎', testNames: ['架空HbA1c前回'] }],
            nutritionRequestsAwaitingRecord: 1,
            blockers: s.blockers,
          })
      }
    }
    return new Response('', { status: 404 })
  }))
  return s
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600,
}
const show = () => render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
async function openRow(time: string, name: string) {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  const rows = await screen.findAllByRole('row')
  const row = rows.find((r) => flat(r).includes(time) && flat(r).includes(name))
  if (row === undefined) throw new Error(`受付一覧に ${time} ${name} の行がない`)
  fireEvent.click(row)
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  await section(1)
}
async function open() {
  const view = show()
  await openRow('09:31', '架空太郎')
  return view
}

const flat = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, '')
const page = () => flat(document.body)
const section = (n: number) => screen.findByRole('region', { name: new RegExp(`^${n}\\. `) })
const has = async (n: number, ...texts: string[]) => {
  for (const t of texts) await waitFor(async () => expect(flat(await section(n))).toContain(t.replace(/\s+/g, '')))
}
const hasNot = async (n: number, ...texts: string[]) => {
  for (const t of texts) expect(flat(await section(n)), t).not.toContain(t.replace(/\s+/g, ''))
}
const off = (b: HTMLElement) => (b as HTMLButtonElement).disabled || b.getAttribute('aria-disabled') === 'true'
const buttons = (name: string) => screen.queryAllByRole('button', { name })
const press = async (name: string) => {
  await waitFor(() => expect(buttons(name).filter((b) => !off(b)), `［${name}］が押せない`).toHaveLength(1))
  fireEvent.click(buttons(name).filter((b) => !off(b))[0])
}
const inDialog = async (name: string) => {
  const b = within(await screen.findByRole('dialog')).getByRole('button', { name })
  await waitFor(() => expect(off(b)).toBe(false))
  fireEvent.click(b)
}
const dialogClosed = () => waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
const settle = () => act(async () => new Promise((r) => setTimeout(r, 50)))
const focusIn = (text: string) => waitFor(() => expect(flat(document.activeElement)).toContain(text.replace(/\s+/g, '')))
/** フォーカスが知らせの中にある（body でなく、知らせ以外の大きな枠でもない）。 */
const focusOnNotice = async (text: string) => {
  await focusIn(text)
  expect(['BODY', 'MAIN', 'SECTION']).not.toContain(document.activeElement?.tagName)
}
function deferred() {
  let resolve: (r: Response) => void = () => undefined
  const promise = new Promise<Response>((r) => { resolve = r })
  return { promise, resolve }
}

// ---- 設計の文（15.2・15.3・15.4） ----
const DO_NOT_ENTER = '確かめが済むまで、レセコンにも入れないでください。'
const LOOK = '氏名（漢字）と住所も見て'
const ZERO_ADDRESS = `この患者の住所（ZERO）：${ADDRESS}`
const LABS_HOLD = 'この受付で採った検査も、まだレセコンに入れないでください。'
const LABS_ENTER = 'この受付で採った検査だけ、' // 「レセコンで入れてください」「中途データが受理された後に、…」のどちらの文も、ここから始まる
const ENTER_ALL = 'すべて、レセコンで入れてください'
const ACCEPT_DIRECTLY = 'レセコンで直接受け付けてください'
const NO_HAND = '照会で結果が分かるまで、レセコンに手で入れないでください。'

const mismatch = (differentItems: string[], notComparableItems: string[] = []) => () => problem(409, 'receipt-patient-identity-mismatch', { differentItems, notComparableItems })
const notFound = () => problem(409, 'receipt-patient-not-found')
const notCanonical = () => problem(409, 'receipt-patient-number-not-canonical')
const linkChanged = () => problem(409, 'patient-link-changed')
const unavailable = () => problem(503, 'receipt-patient-unavailable')

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(serverNow))
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

// ======================= 対応づけ（15.2） =======================

async function typeNumber(value: string) {
  const field = await screen.findByLabelText(/^レセコンの患者番号/)
  await waitFor(() => expect((field as HTMLInputElement).disabled).toBe(false))
  fireEvent.change(field, { target: { value } })
  return field as HTMLInputElement
}
async function linkWith(value: string) {
  await typeNumber(value)
  await press('対応づける…')
  await inDialog('対応づける')
}
const numberField = () => screen.getByLabelText<HTMLInputElement>(/^レセコンの患者番号/)

describe('OA-V1：対応づけで患者が合わないとき（HZ-106）', () => {
  it.each([
    ['カナだけ違う', ['nameKana'], [], '違う項目：氏名カナ'],
    ['生年月日だけ違う', ['birthDate'], [], '違う項目：生年月日'],
    ['性別だけ違う', ['sex'], [], '違う項目：性別'],
    ['2つ違う', ['birthDate', 'sex'], [], '違う項目：生年月日、性別'],
    ['違うと比べられないの両方', ['birthDate'], ['nameKana'], '違う項目：生年月日。比べられない項目：氏名カナ'],
    ['知らない項目', ['address'], [], '違う項目：不明な項目（address）'],
  ])('OA-V1（画面の文。見える位置は OA-V2）・V16_%s：項目の名前だけ、氏名（漢字）と住所を見る文、ZERO の住所が出て、番号の入力が残り、フォーカスは知らせ', async (_name, different, notComparable, items) => {
    const s = serve({ link: null, replies: [mismatch(different, notComparable)] })
    await open()
    await linkWith('123')
    await dialogClosed()
    await has(1, `レセコンの患者番号 123 の患者は、この患者と合いません（${items}）。対応づけていません。`, '番号の打ち間違いがないか、レセコンの画面で確かめてください。', LOOK, '誤っている側を直し、もう一度対応づけてください。', '別の人か、言い切れないときは、この番号では対応づけないでください。', ZERO_ADDRESS)
    expect(page()).not.toContain(STRANGER)
    expect(numberField().value).toBe('123')
    await focusOnNotice('合いません')
    expect(s.sent).toHaveLength(1)
  })

  it('OA-V1_比べられない項目だけのときは「合いません」と言わず、欠けている側か読みの形が違う側を直すよう書く。住所の登録がなければ「（登録なし）」', async () => {
    serve({ link: null, address: null, replies: [mismatch([], ['nameKana'])] })
    await open()
    await linkWith('123')
    await has(1, 'レセコンの患者番号 123 の患者と、この患者を比べられません（比べられない項目：氏名カナ）。対応づけていません。', '欠けている側か、読みの形が違う側を直し', LOOK, 'この患者の住所（ZERO）：（登録なし）')
    await hasNot(1, '合いません')
  })

  it.each([
    ['male', '氏名カナ・生年月日・性別は、ZEROがレセコンと照らします。', null],
    ['other', '氏名カナ・生年月日は、ZEROがレセコンと照らします。性別は比べられないので、レセコンの画面で見てください。', '生年月日・性別は、ZERO'],
    ['unknown', '氏名カナ・生年月日は、ZEROがレセコンと照らします。性別は比べられないので、レセコンの画面で見てください。', '生年月日・性別は、ZERO'],
  ])('OA-V1（窓の文）_ZERO の性別が %s：窓に ZERO の住所と、氏名（漢字）と住所を見比べる文が出て、比べない項目を比べるように書かない', async (sex, text, never) => {
    serve({ link: null, sex })
    await open()
    await typeNumber('123')
    await press('対応づける…')
    const d = flat(await screen.findByRole('dialog'))
    expect(d).toContain(`住所（ZERO）：${ADDRESS}`)
    expect(d).toContain('この番号の患者の氏名（漢字）と住所が、この患者と同じかを見比べてください。')
    expect(d).toContain(text)
    if (never !== null) expect(d).not.toContain(never)
  })
})

describe('OA-V4：性別を比べられないとき（HZ-106）', () => {
  it('OA-V4（2度押し・Enter・開き直し）・V16_最初の送信に印が付かず、確かめの欄を入れるまで送れず、入れて送ると印が付く。［やめる］の後に開き直すと最初の形に戻る', async () => {
    const s = serve({ link: null, sex: 'unknown', replies: [() => problem(409, 'receipt-patient-sex-not-comparable'), () => problem(409, 'receipt-patient-sex-not-comparable'), () => json(linkBody('00123', 'not_verified'), 201)] })
    await open()
    await linkWith('123')
    const box = await within(await screen.findByRole('dialog')).findByRole('checkbox')
    const d = screen.getByRole('dialog')
    expect(s.sent[0].body).not.toHaveProperty('sexNotComparedConfirmed', true)
    expect(flat(d)).toContain('性別を比べられませんでした')
    expect(flat(d)).toContain('まだ対応づけていません。')
    expect(flat(d)).toContain('レセコンの画面で123の患者の氏名（漢字）・住所・性別を見て、この患者（架空太郎0001234）と同じ人であることを確かめました')
    expect(flat(d)).toContain(`住所（ZERO）：${ADDRESS}`)
    expect(flat(d)).toContain('確かめの欄を入れると押せます。')
    expect((box as HTMLInputElement).checked).toBe(false)
    await focusIn('性別を比べられませんでした')
    const go = within(d).getByRole('button', { name: '対応づける' })
    expect(off(go)).toBe(true)
    // 2度押しの2回目・Enter は届かない
    fireEvent.click(go, { detail: 2 })
    fireEvent.click(go, { detail: 1 })
    fireEvent.keyDown(box, { key: 'Enter' })
    await settle()
    expect(s.sent).toHaveLength(1)
    // 欄を入れてから［やめる］→ 開き直すと、欄も印も残らない
    fireEvent.click(box)
    await inDialog('やめる')
    await dialogClosed()
    await press('対応づける…')
    expect(within(await screen.findByRole('dialog')).queryByRole('checkbox')).toBeNull()
    await inDialog('対応づける')
    const again = await within(await screen.findByRole('dialog')).findByRole('checkbox')
    expect(s.sent[1].body).not.toHaveProperty('sexNotComparedConfirmed', true)
    expect((again as HTMLInputElement).checked).toBe(false)
    fireEvent.keyDown(again, { key: 'Enter' })
    fireEvent.click(again)
    fireEvent.keyDown(again, { key: 'Enter' })
    await settle()
    expect(s.sent).toHaveLength(2) // 欄の Enter では送らない
    const confirm = within(screen.getByRole('dialog')).getByRole('button', { name: '対応づける' })
    await waitFor(() => expect(off(confirm)).toBe(false))
    s.link = { number: '00123', verification: 'not_verified' }
    fireEvent.click(confirm)
    fireEvent.click(confirm)
    await has(1, 'レセコンの患者番号 00123 を対応づけました。性別は比べられなかったため、職員が確かめたことを記録しました。')
    expect(s.sent).toHaveLength(3)
    expect(s.sent[2].body).toMatchObject({ externalPatientNumber: '123', confirmedPatientNumber: '1234', sexNotComparedConfirmed: true })
  })

  it('OA-V4_印を付けて送った答えが「合わない」なら、窓を閉じて「合わない」を出す', async () => {
    const s = serve({ link: null, sex: 'other', replies: [() => problem(409, 'receipt-patient-sex-not-comparable'), mismatch(['birthDate'])] })
    await open()
    await linkWith('123')
    fireEvent.click(await within(await screen.findByRole('dialog')).findByRole('checkbox'))
    await inDialog('対応づける')
    await dialogClosed()
    await has(1, '合いません（違う項目：生年月日）。対応づけていません。')
    expect(s.sent).toHaveLength(2)
  })
})

describe('OA-V5・V6：対応づけの答えごとの文', () => {
  it.each([
    ['00123', 'matched', ['レセコンの患者番号 00123 を対応づけました。氏名カナ・生年月日・性別が、レセコンの患者と合いました。', '入れた番号は 123 ですが、レセコンの形の 00123 で記録しました。', '（対応づけたときに、レセコンの患者と合うことを確かめました）'], ['未確認']],
    ['123', 'matched', ['レセコンの患者番号 123 を対応づけました。氏名カナ・生年月日・性別が、レセコンの患者と合いました。'], ['入れた番号は', '未確認']],
    ['123', 'not_verified', ['レセコンの患者番号 123 を対応づけました（未確認）。', '（未確認：対応づけたときは、レセコンの患者と照らし終えていません。送る前に照らします）'], ['入れた番号は', '合いました']],
  ])('OA-V5（画面の文）_123 を入れて %s・%s が返る', async (number, verification, texts, never) => {
    const s = serve({ link: null, replies: [() => json(linkBody(number, verification), 201)] })
    await open()
    await typeNumber('123')
    await press('対応づける…')
    s.link = { number, verification: verification as 'matched' | 'not_verified' }
    await inDialog('対応づける')
    await has(1, ...texts, '番号の誤りに気づいたら、送信しないで')
    await hasNot(1, ...never)
    await settle()
    expect(document.activeElement).not.toBe(document.body)
  })

  it.each([
    ['見つからない', () => notFound(), 'レセコンに、この番号の患者が見つかりません。番号を確かめてください。レセコンにまだ登録していない患者なら、先にレセコンで登録してください。'],
    ['使われている', () => problem(409, 'external-number-in-use'), 'この番号は、既に別の患者に対応づけられています（先頭の 0 や、大文字・小文字だけが違う番号も同じ番号とみなします）。番号を確かめてください。番号が正しいときは、管理者に知らせてください。'],
  ] as const)('OA-V16_%s：欄の誤りとして出し、入力を残し、フォーカスは番号の欄', async (_name, reply, text) => {
    serve({ link: null, replies: [reply] })
    await open()
    await linkWith('123')
    await has(1, text)
    expect(numberField().value).toBe('123')
    await waitFor(() => expect(document.activeElement).toBe(numberField()))
  })

  it('OA-V6・V16_503 receipt-patient-unavailable だけは「対応づけていません」と言い切り、入力を残す', async () => {
    serve({ link: null, replies: [unavailable] })
    await open()
    await linkWith('123')
    await has(1, 'レセコンで患者を確かめられなかったため、対応づけていません。レセコンが動いているか確かめて、もう一度［対応づける…］を押してください。続くときは管理者に知らせてください。')
    expect(numberField().value).toBe('123')
    await focusOnNotice('対応づけていません')
  })

  it.each([
    ['符号なしの 503', () => html(503)],
    ['応答なし', () => 'network' as const],
  ] as [string, () => Reply][])('OA-V6_%s：「対応づけていません」と言い切らない', async (_name, reply) => {
    serve({ link: null, replies: [reply] })
    await open()
    await linkWith('123')
    await has(1, '対応づけできたかどうか確かめられませんでした。')
    // 節の「まだ対応づけていません。」（読み直した今の状態）は別の文なので除く
    expect(flat(await section(1)).replaceAll('まだ対応づけていません', '')).not.toContain('対応づけていません')
  })

  it.each([['matched', false], ['not_verified', true]] as const)('OA-V13_%s の患者の来院を送る窓：「未確認」は照らしていないときだけ出て、送る前に照らすことが書いてある', async (verification, unverified) => {
    serve({ link: { number: '00123', verification } })
    await open()
    await press('送信の内容を確かめる…')
    const d = flat(await screen.findByRole('dialog'))
    expect(d.includes('未確認')).toBe(unverified)
    expect(d).toContain('送る前に、氏名カナ・生年月日・性別をレセコンの患者と照らします。違えば送りません。')
  })
})

// ======================= 送信が止まったとき（15.3） =======================

type Op = 'send' | 'resend' | 'md'
const begin: Record<Op, Partial<Server>> = { send: {}, resend: { visit: 'rejected' }, md: { visit: 'accepted' } }
const labels: Record<Op, { open: string; run: string; retry: string; section: number; path: string }> = {
  send: { open: '送信の内容を確かめる…', run: '送信する', retry: '送信されたか確かめる', section: 2, path: '/api/encounters/e-1/billing-submissions' },
  resend: { open: '送り直しの内容を確かめる…', run: '送り直す', retry: '送り直されたか確かめる', section: 2, path: '/api/billing-submissions/s-visit-1/resends' },
  md: { open: '中途データを確かめて送る', run: '中途データを送る', retry: '送られたか確かめる', section: 3, path: '/api/encounters/e-1/medical-data-submissions' },
}
async function send(op: Op) {
  await press(labels[op].open)
  await inDialog(labels[op].run)
}

describe('OA-V7：来院が止まったとき（HZ-106・HZ-107・HZ-168・HZ-171。見える位置は通し試験）', () => {
  describe.each(['send', 'resend'] as const)('%s', (op) => {
    it.each([
      ['合わない', mismatch(['birthDate']), ['レセコンの患者番号 00123 の患者が、この患者と合わないため、来院を送っていません（違う項目：生年月日）。', '誤っている側を直し、もう一度送ってください。'], true],
      ['比べられない項目だけ', mismatch([], ['nameKana']), ['レセコンの患者番号 00123 の患者と、この患者を比べられないため、来院を送っていません（比べられない項目：氏名カナ）。', '欠けている側か、読みの形が違う側'], true],
      ['見つからない', notFound, ['レセコンに、患者番号 00123 の患者が見つからないため、来院を送っていません。', '管理者に知らせてください（付け替えは今の版ではできません）。'], false],
    ] as [string, () => Response, string[], boolean][])('OA-V7・V16_%s：窓が閉じ、理由と「レセコンにも入れないで」が出て、送らない検査も入れさせない', async (_name, reply, texts, sameName) => {
      const s = serve({ ...begin[op], replies: [reply] })
      await open()
      await send(op)
      await dialogClosed()
      await has(2, '要対応：', ...texts, DO_NOT_ENTER)
      if (sameName) await has(2, LOOK, '別の人か、言い切れないときは、管理者に知らせてください。', ZERO_ADDRESS) // R5
      await has(3, LABS_HOLD) // R1
      await hasNot(2, ACCEPT_DIRECTLY)
      expect(page()).not.toContain(STRANGER)
      await focusOnNotice('要対応')
      expect(buttons(labels[op].open).some((b) => !off(b))).toBe(true) // 直した後に送れるよう、押せるまま
      expect(s.sent.map((x) => x.url)).toEqual([labels[op].path])
    })

    it('OA-V7_番号の形が違う：直接受け付ける道と、中途データも送れないことが、節 2 と節 3 の両方に出る。「入れないで」とは書かない', async () => {
      serve({ ...begin[op], replies: [notCanonical] })
      await open()
      await send(op)
      await has(2, '要対応：この患者のレセコンの患者番号が、レセコンの形と違う形で対応づけられています（先頭の 0 がない、など）。', '二重の受付に気づけないため、来院を送っていません。', 'レセコンに同じ受付がないことを確かめてから、', ACCEPT_DIRECTLY, '処方・病名・検査・栄養指導も、ZERO からは送れません。')
      await hasNot(2, DO_NOT_ENTER)
      await has(3, 'この受付の来院は ZERO から送れないため、中途データも送れません（2 の知らせ）。')
      await hasNot(3, '来院の送信が受理されると、中途データを送れます。')
      await focusOnNotice('要対応')
    })

    it('OA-V7_503 receipt-patient-unavailable：送っていないと言い切り、入れる案内も止まった理由も出さない', async () => {
      serve({ ...begin[op], replies: [unavailable] })
      await open()
      await send(op)
      await dialogClosed()
      await has(2, 'レセコンで患者を確かめられなかったため、来院を送っていません。レセコンが動いているか確かめて、もう一度送ってください。')
      expect(buttons(labels[op].retry)).toHaveLength(0)
      await focusOnNotice('来院を送っていません')
    })
  })

  it('OA-V7_送り直しで番号の対応が変わっていた：来院を送り直していないことと、レセコンにも入れないことを書く', async () => {
    serve({ ...begin.resend, replies: [linkChanged] })
    await open()
    await send('resend')
    await has(2, '要対応：前に送った後で、この患者のレセコンの患者番号の対応が変わっています。来院を送り直していません。レセコンにも入れないで、管理者に知らせてください。')
    await has(3, LABS_HOLD)
  })
})

describe('OA-V8：中途データが止まったとき（HZ-106・HZ-168・HZ-171）', () => {
  it.each([
    ['合わない', mismatch(['birthDate']), ['レセコンの患者番号 00123 の患者が、この患者と合いません（違う項目：生年月日）。', LOOK, ZERO_ADDRESS, '別の人か、言い切れないときは、管理者に知らせてください。']],
    ['比べられない', mismatch([], ['nameKana']), ['レセコンの患者番号 00123 の患者と、この患者を比べられません（比べられない項目：氏名カナ）。', LOOK, ZERO_ADDRESS, '別の人か、言い切れないときは、管理者に知らせてください。']],
    ['見つからない', notFound, ['レセコンに、患者番号 00123 の患者が見つかりません。', '管理者に知らせてください（付け替えは今の版ではできません）。']],
  ] as [string, () => Response, string[]][])('OA-V8・V16_%s：1つも送っていないこと・理由・「レセコンにも入れないで」を出し、すべて入れる案内を出さず、送らない検査も止める。送る操作は押せて窓が開く', async (_name, reply, texts) => {
    const s = serve({ ...begin.md, replies: [reply] })
    await open()
    await send('md')
    await dialogClosed()
    await has(3, '1つも送っていません', ...texts, DO_NOT_ENTER, 'この受付の来院も、別の患者で受け付けているおそれがあります。', LABS_HOLD)
    await hasNot(3, ENTER_ALL, 'ZERO からは送れません（上の理由）。')
    expect(page()).not.toContain(STRANGER)
    await focusIn('1つも送っていません')
    await press(labels.md.open)
    const d = flat(await screen.findByRole('dialog'))
    expect(d).toContain(LABS_HOLD)
    expect(s.sent).toHaveLength(1)
  })

  it('OA-V8_番号の形が違う：手で入れるしかない理由として出し、「レセコンにも入れないで」と書かない', async () => {
    serve({ ...begin.md, replies: [notCanonical] })
    await open()
    await send('md')
    await has(3, '1つも送っていません', 'レセコンの形と違う形で対応づけられています（先頭の 0 がない、など）。付け替えるまで、ZERO からは送れません。管理者に知らせてください。', ENTER_ALL)
    await hasNot(3, DO_NOT_ENTER)
  })

  it.each([
    ['合わない', mismatch(['sex']), '違う項目：性別', [DO_NOT_ENTER, LABS_HOLD], [ENTER_ALL]],
    ['番号の形が違う', notCanonical, 'レセコンの形と違う形', [ENTER_ALL], [DO_NOT_ENTER]],
  ] as [string, () => Response, string, string[], string[]][])('OA-V8_%s と、請求用コードのない検査の組：理由が2つとも出て、終わりの文は1つで、送る操作が押せない', async (_name, reply, reason, texts, never) => {
    const s = serve({ ...begin.md, replies: [reply] })
    await open()
    await send('md')
    await has(3, reason)
    s.blockers = [{ code: 'lab-claim-code-missing', lines: [{ labOrderId: 'lo-1', versionId: 'lv-1', orderItemNo: 1, testName: '架空血糖' }] }]
    await press('状態を読み直す')
    await has(3, reason, '請求用コードのない検査が1件あります（架空血糖）。', ...texts)
    await hasNot(3, ...never)
    expect(buttons(labels.md.open).every(off)).toBe(true)
  })

  it('OA-V8_503 receipt-patient-unavailable：1つも送っていないと言い切る', async () => {
    serve({ ...begin.md, replies: [unavailable] })
    await open()
    await send('md')
    await dialogClosed()
    await has(3, 'レセコンで患者を確かめられなかったため、1つも送っていません。レセコンが動いているか確かめて、もう一度送ってください。')
  })
})

describe('OA-V9：覚えた理由を捨てる時（HZ-106・HZ-107）', () => {
  it.each(['send', 'md'] as const)('OA-V9_%s：合わない → 開いて［やめる］→ 読み直す → 503 → 応答なし（「送っていません」を出さない）→ 受理で消える', async (op) => {
    const l = labels[op]
    const done = op === 'md' ? () => json({ ...mdOf(s), status: 'accepted', submissionId: 's-md-1' }) : () => json({ ...visitOf(s), status: 'accepted', submissionId: 's-visit-1' })
    const s: Server = serve({ ...begin[op], replies: [mismatch(['birthDate']), unavailable, () => 'network', () => done()] })
    await open()
    await send(op)
    await has(l.section, '違う項目：生年月日', DO_NOT_ENTER)
    await press(l.open)
    await inDialog('やめる')
    await dialogClosed()
    await has(l.section, '違う項目：生年月日', DO_NOT_ENTER)
    if (buttons('状態を読み直す').some((b) => !off(b))) {
      await press('状態を読み直す')
      await settle()
      await has(l.section, '違う項目：生年月日', DO_NOT_ENTER)
    }
    await send(op)
    await has(l.section, 'レセコンで患者を確かめられなかったため', '違う項目：生年月日', DO_NOT_ENTER)
    await send(op)
    await waitFor(() => expect(within(screen.getByRole('dialog')).getByRole('button', { name: l.retry })).toBeTruthy())
    await inDialog('やめる')
    await dialogClosed()
    await has(l.section, '違う項目：生年月日', DO_NOT_ENTER)
    await hasNot(l.section, op === 'send' ? '来院を送っていません' : '1つも送っていません')
    if (op === 'send') await has(2, '前に送ろうとしたとき、レセコンの患者番号 00123 の患者が、この患者と合いませんでした（違う項目：生年月日）。')
    if (op === 'send') {
      await press(l.retry)
      s.visit = 'accepted'
      await inDialog(l.retry)
    } else {
      // 中途データの［送られたか確かめる］は、窓を開かずにその場で同じ送信を送る（14.5）
      s.md = 'accepted'
      await press(l.retry)
    }
    await waitFor(() => expect(s.sent).toHaveLength(4))
    await dialogClosed()
    await waitFor(async () => expect(flat(await section(l.section))).not.toContain('違う項目：生年月日'))
    await hasNot(l.section, DO_NOT_ENTER)
  })

  it('OA-V9（来院。PR #1666 の臨床安全 R2）_番号の形が違う → 応答なし：届いていれば二重になるので、レセコンで直接受け付ける案内を消し、結果が分かるまで止める。未送信と分かれば元に戻す', async () => {
    const s = serve({ replies: [notCanonical, () => 'network'] })
    await open()
    await send('send')
    await has(2, ACCEPT_DIRECTLY)
    await send('send')
    await waitFor(() => expect(within(screen.getByRole('dialog')).getByRole('button', { name: labels.send.retry })).toBeTruthy())
    expect(page()).not.toContain(ACCEPT_DIRECTLY)
    await inDialog('やめる')
    await dialogClosed()
    await has(2, '前に送ろうとしたとき、この患者のレセコンの患者番号が、レセコンの形と違う形で対応づけられていました。', '結果が分かるまで、レセコンで受け付けないでください（二重になります）。')
    await hasNot(2, ACCEPT_DIRECTLY, '来院を送っていません')
    await hasNot(3, 'この受付の来院は ZERO から送れないため')
    s.replies[2] = notCanonical
    await press(labels.send.retry)
    await inDialog(labels.send.retry)
    await has(2, ACCEPT_DIRECTLY)
  })

  it('OA-V9（中途データ。PR #1666 の臨床安全 R2）_番号の形が違う → 応答なし：すべて入れる案内を消し、結果が分かるまで止める', async () => {
    serve({ ...begin.md, replies: [notCanonical, () => 'network'] })
    await open()
    await send('md')
    await has(3, ENTER_ALL)
    await send('md')
    await waitFor(() => expect(within(screen.getByRole('dialog')).getByRole('button', { name: labels.md.retry })).toBeTruthy())
    await inDialog('やめる')
    await dialogClosed()
    await has(3, '結果が分かるまで、下の表の内容を、レセコンに手で入れないでください（二重になります）。', LABS_HOLD)
    await hasNot(3, ENTER_ALL, '1つも送っていません')
  })

  it.each(['send', 'md'] as const)('OA-V9・V17（覚えた理由が残らない）_%s：同じ患者の別の受付・別の患者の受付を開いても、前の受付の「合わない」が出ない', async (op) => {
    serve({ ...begin[op], replies: [mismatch(['birthDate'])] })
    await open()
    await send(op)
    await has(labels[op].section, '違う項目：生年月日')
    for (const [time, name] of [['10:10', '架空太郎'], ['09:40', '架空次郎']]) {
      await openRow(time, name)
      await has(3, '中途データ')
      await settle()
      expect(page()).not.toContain('違う項目：')
      expect(page()).not.toContain(DO_NOT_ENTER)
    }
  })
})

// 削除の後の［新しい内容で送り直す］（新しい世代）。台帳は、新しい世代が書かれるまで、削除した前の世代の「受理」などのまま。
// それを「その後の送信が届いた」と読むと、覚えた理由と「レセコンにも入れないで」が、止まった直後に消える（PR #1690 のコード M1・臨床安全 S1）。
describe('OA-V8・V9・V10：削除の後の新しい世代が止まったとき（HZ-106・HZ-107・HZ-168・HZ-171）', () => {
  const OPEN_NEW = '新しい内容で送り直す'
  const AFTER_ACCEPTED = '中途データが受理された後に'
  const UNTIL_KNOWN = '結果が分かるまで、下の表の内容を、レセコンに手で入れないでください（二重になります）。'
  type Stop = { name: string; reply: () => Response; reason: string; hold: boolean }
  const stops: Stop[] = [
    { name: '合わない', reply: mismatch(['birthDate']), reason: '違う項目：生年月日', hold: true },
    { name: '比べられない', reply: mismatch([], ['nameKana']), reason: '比べられない項目：氏名カナ', hold: true },
    { name: '見つからない', reply: notFound, reason: '患者番号 00123 の患者が見つか', hold: true },
    { name: '番号の形が違う', reply: notCanonical, reason: 'レセコンの形と違う形で対応づけられてい', hold: false },
  ]
  const deleted = { visit: 'accepted', md: 'accepted', deletion: 'deleted' } as const
  const sendNew = async () => {
    await press(OPEN_NEW)
    await inDialog(OPEN_NEW)
  }
  const reread = async () => {
    await press('状態を読み直す')
    await settle()
  }
  /** 新しい世代が台帳に書かれた（最新の世代が替わり、削除の状態は空に戻る）。 */
  const written = (s: Server, status: MdStatus) => Object.assign(s, { md: status, mdId: 's-md-2', deletion: null })
  /** 止まったと分かっている間：理由と、手で入れてよいか。 */
  const stopped = async ({ reason, hold }: Stop) => {
    await has(3, '1つも送っていません', reason, ...(hold ? [DO_NOT_ENTER, LABS_HOLD] : ['管理者に知らせてください。', ENTER_ALL]))
    await hasNot(3, AFTER_ACCEPTED, ...(hold ? [ENTER_ALL, LABS_ENTER] : [DO_NOT_ENTER]))
  }
  /** 送った結果が分からない間：理由は残り、送っていないと言い切らず、手で入れさせない。 */
  const unsure = async ({ reason, hold }: Stop) => {
    await has(3, reason, hold ? DO_NOT_ENTER : UNTIL_KNOWN, LABS_HOLD)
    await hasNot(3, '1つも送っていません', ENTER_ALL, LABS_ENTER)
  }
  const gone = async ({ reason }: Stop) => {
    await waitFor(async () => expect(flat(await section(3))).not.toContain(reason.replace(/\s+/g, '')))
    await hasNot(3, DO_NOT_ENTER, UNTIL_KNOWN, ENTER_ALL, '1つも送っていません')
  }

  const before = [['受理', 'accepted'], ['警告つき受理', 'accepted_with_warning'], ['一部だけ登録', 'partial']] as const
  it.each(stops.flatMap((x) => before.map(([word, md]) => [x.name, word, md, x] as const)))('OA-V8・V16_新しい世代が「%s」で止まる（削除した世代は「%s」）：理由と、手で入れてよいかの文が出て、読み直しても残る。送る操作は押せて窓が開く', async (_name, _word, md, x) => {
    const s = serve({ ...deleted, md, replies: [x.reply] })
    await open()
    await sendNew()
    await dialogClosed()
    await stopped(x)
    await focusIn('1つも送っていません')
    await reread()
    await stopped(x)
    expect(page()).not.toContain(STRANGER)
    expect(s.sent).toHaveLength(1)
    expect(s.sent[0].url).toBe(labels.md.path)
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', replacesSubmissionId: 's-md-1' })
    await press(OPEN_NEW) // 直した後に送れる
    if (x.hold) expect(flat(await screen.findByRole('dialog'))).toContain(LABS_HOLD)
    else await screen.findByRole('dialog')
    expect(s.sent).toHaveLength(1)
  })

  it.each(stops.map((x) => [x.name, x] as const))('OA-V9_新しい世代が「%s」→ 開いて［やめる］→ 503 → 応答なし → 読み直しても前の世代のまま：理由が残る。新しい世代が届いていたと台帳で分かれば消える', async (_name, x) => {
    const s = serve({ ...deleted, replies: [x.reply, unavailable, () => 'network'] })
    await open()
    await sendNew()
    await stopped(x)
    await press(OPEN_NEW)
    await inDialog('やめる')
    await dialogClosed()
    await stopped(x)
    await sendNew()
    await has(3, 'レセコンで患者を確かめられなかったため')
    await stopped(x)
    await sendNew()
    await waitFor(() => expect(within(screen.getByRole('dialog')).getByRole('button', { name: labels.md.retry })).toBeTruthy())
    await inDialog('やめる')
    await dialogClosed()
    await unsure(x)
    await reread()
    await unsure(x)
    written(s, 'accepted')
    await reread()
    await gone(x)
    expect(s.sent).toHaveLength(3)
  })

  it.each(stops.map((x) => [x.name, x] as const))('OA-V9_新しい世代が「%s」→ 直して送り、受理された：理由と「レセコンにも入れないで」が消える', async (_name, x) => {
    const s: Server = serve({ ...deleted, replies: [x.reply, () => json(mdOf(written(s, 'accepted')))] })
    await open()
    await sendNew()
    await stopped(x)
    await sendNew()
    await dialogClosed()
    await gone(x)
    expect(s.sent[1].body).toMatchObject({ replacesSubmissionId: 's-md-1' })
    expect(s.sent[1].body.idempotencyKey).not.toBe(s.sent[0].body.idempotencyKey)
  })

  const ledgers = [['前の世代のまま', null], ['新しい世代が受理', 'accepted'], ['新しい世代が不明', 'unknown']] as const
  it.each(stops.filter((x) => x.hold).flatMap((x) => ledgers.map(([word, md]) => [x.name, word, md, x] as const)))('OA-V10・V16_新しい世代の応答がなく、確かめ直しが「%s」で、台帳が「%s」：理由と「レセコンにも入れないで」が残る', async (_name, _word, md, x) => {
    const s = serve({ ...deleted, replies: [() => 'network', x.reply] })
    await open()
    await sendNew()
    const retry = await within(await screen.findByRole('dialog')).findByRole('button', { name: labels.md.retry })
    if (md !== null) written(s, md)
    fireEvent.click(retry)
    await dialogClosed()
    await has(3, x.reason, DO_NOT_ENTER, LABS_HOLD)
    await reread()
    await has(3, x.reason, DO_NOT_ENTER, LABS_HOLD)
    await hasNot(3, ENTER_ALL, LABS_ENTER)
    expect(s.sent).toHaveLength(2)
    expect(s.sent[1]).toEqual(s.sent[0]) // 同じ鍵・同じ本文
  })

  it.each([['受理', 'accepted', ENTER_ALL], ['不明', 'unknown', ENTER_ALL]] as const)('OA-V10_新しい世代の応答がなく、確かめ直しが「番号の形が違う」で、台帳が新しい世代の「%s」：手で入れさせない', async (_word, md, never) => {
    const s = serve({ ...deleted, replies: [() => 'network', notCanonical] })
    await open()
    await sendNew()
    const retry = await within(await screen.findByRole('dialog')).findByRole('button', { name: labels.md.retry })
    written(s, md)
    fireEvent.click(retry)
    await dialogClosed()
    await has(3, '二重になります')
    await hasNot(3, never, '1つも送っていません')
  })

  it.each(stops.map((x) => [x.name, x] as const))('OA-V9・V10_新しい世代の確かめ直しが「%s」→ もう一度送って応答なし：台帳が前の世代のままなら理由が残り、新しい世代の受理で消える', async (_name, x) => {
    const s = serve({ ...deleted, replies: [() => 'network', x.reply, () => 'network'] })
    await open()
    await sendNew()
    fireEvent.click(await within(await screen.findByRole('dialog')).findByRole('button', { name: labels.md.retry }))
    await dialogClosed()
    await has(3, x.reason)
    await sendNew()
    await waitFor(() => expect(within(screen.getByRole('dialog')).getByRole('button', { name: labels.md.retry })).toBeTruthy())
    await inDialog('やめる')
    await dialogClosed()
    await unsure(x)
    await reread()
    await unsure(x)
    written(s, 'accepted')
    await reread()
    await gone(x)
  })

  it.each(stops.filter((x) => x.hold).map((x) => [x.name, x] as const))('OA-V8_新しい世代が「%s」で止まり、台帳を読み直せない：「レセコンにも入れないで」が残り、読み直せて前の世代のままでも理由が残る', async (_name, x) => {
    const s = serve({ ...deleted, replies: [x.reply] })
    await open()
    await press(OPEN_NEW)
    await screen.findByRole('dialog')
    s.ledger = '500'
    await inDialog(OPEN_NEW)
    await dialogClosed()
    await has(3, DO_NOT_ENTER)
    await hasNot(3, ENTER_ALL, LABS_ENTER)
    s.ledger = 'ok'
    await reread()
    await stopped(x)
  })

  it.each(stops.map((x) => [x.name, x] as const))('OA-V8_拒否の後に内容が変わって作る新しい世代が「%s」で止まる：理由と、手で入れてよいかの文が出て、読み直しても残る', async (_name, x) => {
    const s = serve({ visit: 'accepted', md: 'rejected', replies: [() => problem(409, 'source-changed-since-submission'), x.reply] })
    await open()
    for (const n of [1, 2]) {
      await press('中途データを確かめて送り直す')
      await inDialog('中途データを送り直す')
      await dialogClosed()
      await waitFor(() => expect(s.sent).toHaveLength(n))
    }
    expect(s.sent[1].body).toMatchObject({ replacesSubmissionId: 's-md-1' })
    await stopped(x)
    await reread()
    await stopped(x)
  })
})

describe('OA-V10：結果が分からない送信の確かめ直しで返ったとき（HZ-106・HZ-107）', () => {
  const stops = [
    ['合わない', mismatch(['birthDate']), '違う項目：生年月日'],
    ['比べられない', mismatch([], ['nameKana']), '比べられない項目：氏名カナ'],
    ['見つからない', notFound, '患者番号00123の患者が見つか'], // 「…見つからないため」「…見つかりません」のどちらの文でもよい
  ] as [string, () => Response, string][]
  const after = ['未送信', '受理', '不明', '読み直せない'] as const
  const cases = (['send', 'md'] as const).flatMap((op) => stops.flatMap(([name, reply, reason]) => after.map((a) => [op, name, a, reply, reason] as const)))

  async function loseThenRetry(op: Op, reply: () => Response, a: (typeof after)[number]) {
    const s = serve({ ...begin[op], replies: [() => 'network', reply] })
    await open()
    await send(op)
    const retry = await within(await screen.findByRole('dialog')).findByRole('button', { name: labels[op].retry })
    if (a === '読み直せない') s.ledger = '500'
    else if (a !== '未送信') {
      if (op === 'md') s.md = a === '受理' ? 'accepted' : 'unknown'
      else s.visit = a === '受理' ? 'accepted' : 'unknown'
    }
    fireEvent.click(retry)
    await dialogClosed()
    expect(s.sent).toHaveLength(2)
    expect(s.sent[1]).toEqual(s.sent[0]) // 同じ鍵・同じ本文
    return s
  }

  it.each(cases)('OA-V10・V16_%s：確かめ直しが「%s」で、台帳が「%s」：理由と「レセコンにも入れないで」が残り、最初の送信を送っていないと言い切らない。読み直せたら（未送信・受理・不明）、送らない検査も入れさせない', async (op, _name, a, reply, reason) => {
    await loseThenRetry(op, reply, a)
    await waitFor(() => expect(page()).toContain(reason.replace(/\s+/g, '')))
    await settle()
    const t = page()
    expect(t).toContain('確かめが済むまで、レセコンにも入れないでください。')
    if (a !== '読み直せない') {
      // 「止」の知らせが残る間は、台帳が「受理」でも、すぐ下の枠で逆の指示（入れてください）を出さない（15.3。PR #1666 の臨床安全 R1）
      await has(3, LABS_HOLD)
      await hasNot(3, LABS_ENTER)
    }
    expect(t).not.toContain(ENTER_ALL)
    expect(t).not.toContain(STRANGER)
    if (a !== '未送信' || op === 'send') expect(t).not.toMatch(/来院を送っていません|1つも送っていません/)
    if (a === '未送信' && op === 'send') expect(t).toContain('もう一度は送りませんでした')
    if (a === '読み直せない') expect(t).toMatch(/状態も読み直せ/)
    expect(document.activeElement).not.toBe(document.body)
  })

  it.each([
    ['send', '未送信', ACCEPT_DIRECTLY, '二重になります'],
    ['send', '受理', '二重になります', ACCEPT_DIRECTLY],
    ['send', '不明', '二重になります', ACCEPT_DIRECTLY],
    ['md', '受理', '二重になります', ENTER_ALL],
    ['md', '不明', '二重になります', ENTER_ALL],
  ] as const)('OA-V10_%s：確かめ直しが「番号の形が違う」で、台帳が「%s」：手で入れてよいのは未送信と分かったときだけ', async (op, a, text, never) => {
    await loseThenRetry(op, notCanonical, a)
    await has(labels[op].section, text)
    await hasNot(labels[op].section, never)
  })

  it.each(['send', 'md'] as const)('OA-V10_%s：確かめ直しが 503 receipt-patient-unavailable・receipt-visit-list-unavailable なら、分からないまま確かめ直しを残し、同じ鍵で送る', async (op) => {
    const s = serve({ ...begin[op], replies: [() => 'network', unavailable, () => problem(503, 'receipt-visit-list-unavailable')] })
    await open()
    await send(op)
    for (let i = 1; i <= 2; i++) {
      const retry = await within(await screen.findByRole('dialog')).findByRole('button', { name: labels[op].retry })
      await waitFor(() => expect(off(retry)).toBe(false))
      fireEvent.click(retry)
      await waitFor(() => expect(s.sent).toHaveLength(i + 1))
      await settle()
      expect(flat(screen.getByRole('dialog'))).toContain('確かめられませんでした')
      expect(page()).not.toMatch(/送っていません|何も登録していません/)
    }
    expect(s.sent[1]).toEqual(s.sent[0])
    expect(s.sent[2]).toEqual(s.sent[0])
  })
})

// ======================= 照会を待つ間（15.4） =======================

type WaitKind = 'visit' | 'md' | 'deletion'
const waits: Record<WaitKind, { init: (w: Wait) => Partial<Server>; button: string; section: number; path: string }> = {
  visit: { init: (w) => ({ visit: 'unknown', visitWait: w }), button: '照会する', section: 2, path: '/api/billing-submissions/s-visit-1/inquiries' },
  md: { init: (w) => ({ visit: 'accepted', md: 'unknown', mdWait: w }), button: '中途データを照会する', section: 3, path: '/api/billing-submissions/s-md-1/inquiries' },
  deletion: { init: (w) => ({ visit: 'accepted', md: 'accepted', deletion: 'unknown', deletionWait: w }), button: '削除を照会する', section: 3, path: '/api/billing-submissions/s-del-1/inquiries' },
}
const WAITING = '11:24 ごろから照会できます。レセコンが、まだ処理しているかもしれないためです。'

describe('OA-V11・V12：照会を待つ間（HZ-107。位置が動かないことは通し試験）', () => {
  const fakeAll = () => {
    vi.useRealTimers()
    vi.useFakeTimers({ toFake: ['Date', 'performance', 'setTimeout', 'clearTimeout', 'setInterval', 'clearInterval'], shouldAdvanceTime: true })
    vi.setSystemTime(new Date(serverNow))
  }
  const pass = (ms: number) => act(async () => { await vi.advanceTimersByTimeAsync(ms) })

  it.each([
    ['visit', 0],
    ['visit', 5],
    ['visit', -5],
    ['md', 0],
    ['deletion', 0],
  ] as const)('OA-V11（押せるか・文・フォーカス）_%s、端末の時計のずれ %i 分：待つ間は押しても送らず、残りの秒がたつと操作なしで押せる形になり、手で入れないよう言う文が残る', async (kind, skew) => {
    fakeAll()
    vi.setSystemTime(new Date(Date.parse(serverNow) + skew * 60_000))
    const w = waits[kind]
    const s = serve(w.init(wait20))
    await open()
    await has(w.section, WAITING)
    if (kind === 'visit') await has(2, NO_HAND)
    const b = screen.getByRole('button', { name: w.button })
    expect(b.getAttribute('aria-disabled')).toBe('true') // フォーカスを受ける押せない形（UI-7-9）
    expect((b as HTMLButtonElement).disabled).toBe(false)
    b.focus()
    fireEvent.click(b)
    fireEvent.click(b, { detail: 1 })
    await pass(15_000)
    fireEvent.click(screen.getByRole('button', { name: w.button }))
    expect(s.sent).toHaveLength(0)
    const reads = s.reads.filter((u) => u.endsWith('/billing-submissions')).length

    await pass(6_000)
    await has(w.section, '照会できるようになりました。')
    await hasNot(w.section, 'ごろから照会できます')
    if (kind === 'visit') await has(2, NO_HAND)
    expect(s.sent).toHaveLength(0) // 自動では照会しない
    expect(s.reads.filter((u) => u.endsWith('/billing-submissions'))).toHaveLength(reads) // 読み直しもしない
    const ready = screen.getByRole('button', { name: w.button })
    expect(off(ready)).toBe(false)
    expect(document.activeElement).toBe(ready)
    fireEvent.click(ready)
    await waitFor(() => expect(s.sent.map((x) => x.url)).toEqual([w.path]))
  })

  it.each(['visit', 'md', 'deletion'] as const)('OA-V12_%s：画面では押せるがサーバーが 409 inquiry-too-early で断ったら、まだ照会していないと知らせ、待ちの形に戻る', async (kind) => {
    const w = waits[kind]
    const s = serve({ ...w.init(noWait) })
    s.replies[0] = () => {
      Object.assign(s, w.init(wait20))
      return problem(409, 'inquiry-too-early', { ...(kind === 'visit' ? visitOf(s) : kind === 'md' ? mdOf(s) : {}), ...wait20, status: 409 })
    }
    await open()
    if (kind === 'visit') await has(2, NO_HAND) // 待ちのない「不明」でも、手で入れるのを止める
    await press(w.button)
    await has(w.section, 'まだ照会していません。11:24 ごろから照会できます。', WAITING)
    await waitFor(() => expect(screen.getByRole('button', { name: w.button }).getAttribute('aria-disabled')).toBe('true'))
    if (kind === 'visit') await has(2, NO_HAND)
    fireEvent.click(screen.getByRole('button', { name: w.button }))
    await settle()
    expect(s.sent).toHaveLength(1)
  })

  it('OA-V11_照会しても分からなかった後（待ちなし）も、来院の「手で入れないで」が残る', async () => {
    const s = serve(waits.visit.init(noWait))
    s.replies[0] = () => json(visitOf(s))
    await open()
    await press('照会する')
    await waitFor(() => expect(s.sent).toHaveLength(1))
    await settle()
    await has(2, NO_HAND)
    expect(off(screen.getByRole('button', { name: '照会する' }))).toBe(false)
  })
})

// ======================= 遅れて届いた答え（OA-V17） =======================

describe('OA-V17：遅れて届いた照らしの答えを、別の患者・別の受付・ロックの後に当てない（HZ-106。(c) の「画面の中から直接」移る形は、その操作が今の画面では窓と同時に出ないので、一覧から移る形で確かめる）', () => {
  const answers = {
    link: [['201', () => json(linkBody('00123', 'matched'), 201)], ['性別を比べられない', () => problem(409, 'receipt-patient-sex-not-comparable')], ['合わない', mismatch(['birthDate'])]],
    send: [['200', () => json({ status: 'accepted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, submissionId: 's-visit-1', lastAttempt: attempt('s-visit-1', 'accepted'), externalVisitRef: 'V-0001', serverNow, ...noWait })], ['合わない', mismatch(['birthDate'])], ['番号の形が違う', notCanonical]],
    md: [['合わない', mismatch(['birthDate'])], ['番号の形が違う', notCanonical]],
  } as Record<'link' | 'send' | 'md', [string, () => Response][]>
  const cases = (['link', 'send', 'md'] as const).flatMap((op) => answers[op].flatMap(([name, reply]) => (['ロック', '別の患者', '同じ患者の別の受付'] as const).map((where) => [op, name, where, reply] as const)))

  it.each(cases)('OA-V17_%s の「%s」が、待つ間に「%s」へ移った後に届く：窓・知らせ・フォーカス・番号の欄が動かず、続きを送らない', async (op, _name, where, reply) => {
    const late = deferred()
    const s = serve({ ...(op === 'link' ? { link: null } : begin[op]), replies: [() => late.promise] })
    const view = await open()
    if (op === 'link') await linkWith('123')
    else await send(op)
    await waitFor(() => expect(s.sent).toHaveLength(1))
    if (where === 'ロック') view.unmount()
    else {
      await openRow(where === '別の患者' ? '09:40' : '10:10', where === '別の患者' ? '架空次郎' : '架空太郎')
      await section(3)
      await settle()
      if (op === 'link') fireEvent.change(numberField(), { target: { value: '777' } })
    }
    await settle()
    const [before, focus, reads] = [page(), document.activeElement, s.reads.length]
    await act(async () => late.resolve(reply()))
    await settle()
    expect(page()).toBe(before)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(document.activeElement).toBe(focus)
    if (op === 'link' && where !== 'ロック') expect(numberField().value).toBe('777')
    expect(s.sent).toHaveLength(1)
    expect(s.reads).toHaveLength(reads)
  })
})
