// #1327（リスクA）の実装前の受入テストの画面の側：［レセコンで直した］が、職員の見ていない後の訂正まで「直した」にしないこと（HZ-111）。
// 実装より先に、実装者とは別に qa が書いた。架空の患者だけを使う。
// 設計：#1327 のコメント「【画面の設計】［レセコンで直した］を、職員が見た内容と照らす」（1〜5節）、「【画面の設計】追記」（A・B の文）、設計担当の「【相談】への答え」の2節・5節。
// 印は台帳の応答の一番外側の correctionContentsVersion。記録の本文の expectedCorrectionContentsVersion に、窓を開いた時点の値を入れる。
// 文は全体を照らす（知らせの種類の見出し「エラー」「注意」「完了」も）。偽のサーバーの応答は本物の形にそろえる：「送った後に変わった」の印は来院の状態（state）の側にだけ入る。
// 名前の頭が【回帰】の試験は、実装の前から通る（直すときに広げすぎないための確かめ）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Json = Record<string, unknown>
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerkStaff = { staffId: 'c-1', displayName: '架空 医事' }
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)
/** 中継機の時間切れなど、ZERO の符号のない失敗。 */
const html = (status: number) => new Response(`<html><body>${status}</body></html>`, { status, headers: { 'Content-Type': 'text/html' } })

const taro = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const detail = {
  ...taro,
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
}
const acceptedAt = '2026-12-18T00:31:00Z'
const openedAt = '2026-12-18T02:15:00Z' // 東京 11:15（表を読んだ時刻）
const pressedAt = '2026-12-18T02:40:00Z' // 東京 11:40（窓を開いて記録する時刻）
const department = { id: 'dep-1', code: '01', name: '内科' }
const path = '/api/encounters/e-1/billing-manual-resolutions'

type Reply = Response | 'network'
type Sent = { url: string; body: Json }
/** 下見（中途データの内容の表）の応答。ok のほかは、どれも表を読めない。 */
type PreviewReply = 'ok' | '500' | 'network' | '403' | 'reason' | 'other-patient' | 'other-encounter'
type Gate = { readonly wait: Promise<void>; readonly open: () => void }
const gate = (): Gate => {
  let open: () => void = () => undefined
  const wait = new Promise<void>((resolve) => (open = resolve))
  return { wait, open }
}

/** 偽のサーバー。書き換えられる項目は、次の応答から効く（待たせた読みは、通したときの値で答える）。 */
type Server = {
  md: Json
  /** 来院の状態に足す項目（レセコンの受付の取消など）。 */
  visit: Json
  parts: string[] | null
  version: string | null
  diseaseName: string
  /** 栄養指導の行の書き手（なければ行がない）。 */
  dietitian: string | null
  encounterStatus: string
  ledger: 'ok' | 'network' | '500'
  ledgerGate: Gate | null
  previewGate: Gate | null
  preview: PreviewReply
  replies: (() => Reply | Promise<Reply>)[]
  readonly sent: Sent[]
  ledgerReads: number
}

const mdAccepted = { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' }

function serve(init: Partial<Server> & { replies: Server['replies'] }): Server {
  const server: Server = {
    md: { ...mdAccepted },
    visit: {},
    parts: ['diseases'],
    version: 'ccv-1',
    diseaseName: '架空の前の病名',
    dietitian: null,
    encounterStatus: 'awaiting_billing',
    ledger: 'ok',
    ledgerGate: null,
    previewGate: null,
    preview: 'ok',
    sent: [],
    ledgerReads: 0,
    ...init,
  }
  const visitAttempt = { submissionId: 's-visit-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T01:50:00Z', finishedAt: '2026-12-18T01:51:00Z', outcome: 'accepted', errorCode: null, unknownCause: null }
  const stateNow = () => ({
    status: 'accepted',
    previousAttemptNotDelivered: false,
    rejectionCategory: null,
    needsInquiry: false,
    sameDayVisitSubmittedElsewhere: false,
    mode: 'submission',
    linked: true,
    unknownCause: null,
    submissionId: 's-visit-1',
    lastAttempt: visitAttempt,
    externalVisitRef: 'V-0001',
    serverNow: openedAt,
    changedAfterSubmission: server.parts === null ? null : { parts: server.parts, lastChangedAt: '2026-12-18T02:10:00Z' },
    receiptVisitCancellation: null,
    visitCancellation: null,
    ...server.visit,
  })
  const mdNow = (): Json => ({
    status: 'not_submitted',
    previousAttemptNotDelivered: false,
    rejectionCategory: null,
    needsInquiry: false,
    submissionId: null,
    lastAttempt: null,
    warningCode: null,
    partialRegistered: [],
    awaitingBillingMark: 'not_tried',
    changedAfterSubmission: null,
    deletion: null,
    resendRequired: null,
    cancelledDiseaseCount: 0,
    serverNow: openedAt,
    ...server.md,
  })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, request?: RequestInit) => {
      const url = String(input)
      if ((request?.method ?? 'GET') === 'POST') {
        server.sent.push({ url, body: JSON.parse(String(request?.body ?? '{}')) as Json })
        const r = (await server.replies[server.sent.length - 1]?.()) ?? 'network'
        if (r === 'network') throw new TypeError('Failed to fetch')
        return r
      }
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters') {
        const row = { ...taro, encounterId: 'e-1', status: server.encounterStatus, age: 46, hasSameKana: false, hasActiveIdentityLink: false, acceptedAt, department, attendingPhysician: doctor, visitKind: 'first', billing: { ...stateNow(), medicalData: mdNow() } }
        return json({ serviceDate: '2026-12-18', serverNow: openedAt, items: [row] })
      }
      if (url === '/api/encounters/e-1')
        return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-18', acceptedAt, department, attendingPhysician: doctor, visitKind: 'first', status: server.encounterStatus })
      if (url === '/api/encounters/e-1/billing-submissions') {
        server.ledgerReads++
        if (server.ledgerGate !== null) await server.ledgerGate.wait
        if (server.ledger === 'network') throw new TypeError('Failed to fetch')
        if (server.ledger === '500') return html(500)
        const md = mdNow()
        return json({
          correctionContentsVersion: server.version,
          state: stateNow(),
          attempts: [visitAttempt],
          mode: 'submission',
          visitLink: { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff },
          medicalData: md,
          medicalDataDeletion: md.deletion === null ? null : { submissionId: 's-del-1', targetSubmissionId: 's-md-1', status: md.deletion, needsInquiry: md.deletion === 'unknown', lastAttempt: null },
        })
      }
      if (url.startsWith('/api/encounters/e-1/medical-data-preview')) {
        if (server.previewGate !== null) await server.previewGate.wait
        if (server.preview === 'network') throw new TypeError('Failed to fetch')
        if (server.preview === '500') return html(500)
        if (server.preview === '403') return problem(403, 'forbidden')
        if (server.preview === 'reason') return problem(403, 'access-reason-required')
        return json({
          patientId: server.preview === 'other-patient' ? 'p-2' : 'p-1',
          encounterId: server.preview === 'other-encounter' ? 'e-2' : 'e-1',
          externalPatientNumber: 'RS0001',
          contentsVersion: 'preview-cv',
          drugs: [],
          diseases: [{ versionId: 'dv-1', name: server.diseaseName, coded: true, modifiers: [], changeKind: 'registration', primary: true, suspected: false, startedOn: '2026-12-01', outcome: 'none', outcomeOn: null }],
          labs: [],
          nutrition:
            server.dietitian === null
              ? []
              : [{ itemNo: 1, guidedAt: '2026-12-18T01:35:00Z', guidanceMinutes: 30, guidanceForm: 'individual', requested: true, recordedByName: server.dietitian, versionNumber: 1 }],
          labsNotSent: [],
          nutritionRequestsAwaitingRecord: 0,
          blockers: [],
        })
      }
      if (url === '/api/encounters/e-1/settlement') return json({ settlement: { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] } })
      if (url === '/api/patients/p-1/receipt-system-link') return json({ externalPatientNumber: 'RS0001', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return json(detail)
      return new Response('', { status: 404 })
    }),
  )
  return server
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600, environment: null,
}

async function openBilling(readable = true) {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  const found = await screen.findByRole('region', { name: /^3\. 中途データ/ })
  if (readable) await within(found).findByRole('table')
  vi.setSystemTime(new Date(pressedAt))
}

const OPEN = 'レセコンで直した'
const RUN = 'レセコンで直したと記録する'
const RETRY = '記録されたか確かめる'
const REREAD = '状態を読み直す'

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim()
const section = () => screen.getByRole('region', { name: /^3\. 中途データ/ })
const button = (name: string) => screen.queryByRole('button', { name })
/** 知らせの一覧：［種類の見出し, 文の全体］。 */
const notices = () =>
  Array.from(document.querySelectorAll('[role="alert"], [role="status"]'), norm).flatMap((text) => {
    const m = /^(エラー|注意|完了)：?(.*)$/.exec(text)
    return m === null ? [] : [[m[1], m[2]]]
  })
/** 知らせが1つだけあり、種類と文の全体が合う（途中の文・古い文が並んでいない）。 */
const told = (kind: 'エラー' | '注意' | '完了', text: string) => waitFor(() => expect(notices()).toEqual([[kind, text]]))
const press = async (name: string) => {
  await waitFor(() => expect(screen.getByRole('button', { name })).toHaveProperty('disabled', false))
  fireEvent.click(screen.getByRole('button', { name }))
}
/** 読み直しの操作（ほかの操作の間は aria-disabled になるので、押せるのを待つ）。 */
const reread = async () => {
  const find = () => screen.getAllByText(REREAD).map((el) => el.closest('button')).find((b) => b !== null && !b.disabled && b.getAttribute('aria-disabled') !== 'true')
  await waitFor(() => expect(find()).toBeTruthy())
  fireEvent.click(find()!)
}
const pause = (ms: number) => act(async () => new Promise((resolve) => setTimeout(resolve, ms)))
/** 窓を開いて記録する。 */
const record = async () => {
  await press(OPEN)
  fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: RUN }))
}
/** 最初の送信が 504（結果が分からない）で、［記録されたか確かめる］が出るまで。 */
const recordThenUnknown = async () => {
  await record()
  await screen.findByRole('button', { name: RETRY })
}

// ---- 文（画面の設計の3節の表と、追記の2節。全体を照らす） ----

const REFUSED = '表を読んだ後に ZERO の内容が変わったため、記録していません。'
const REFUSED_AGAIN = 'ZERO の内容が変わったため、もう一度は記録しませんでした。'
const NEXT = '今の内容の表とレセコンを見比べ、違うところをレセコンで直してから、もう一度［レセコンで直した］を押してください（診察の記録の変更は、表には出ません）。'
const UNREAD = '中途データの状態は、まだ読み直せていません。［状態を読み直す］を押してください。'
const TAKE_BACK =
  '今の内容の表とレセコンを見比べ、違うところをレセコンで直してください。レセコンを直したときに足した内容が今の表になければ、レセコンから消してください。「送った後に変わった」の印は消えたので、直した後の記録は要りません。'
const LOOK_AT_STATE = '中途データの状態を確かめてください。'
const RECORDED = 'レセコンで直したと記録しました（11:40）。'
const CHANGED_AGAIN = 'その後に、ZERO の内容がまた変わっています。'

/** 医師が、職員の見た後に訂正した（表も印も変わる）。 */
const changeLater = (s: Server) => {
  s.version = 'ccv-2'
  s.diseaseName = '架空の今の病名'
}
const refuse = (s: () => Server, change: (server: Server) => void) => () => {
  change(s())
  return problem(409, 'contents-changed')
}

/** 最初の送信で断られる場合と、結果が分からない後の確かめ直しで断られる場合。 */
const ways = [
  ['最初の送信', 'エラー', REFUSED, false],
  ['結果が分からない後の確かめ直し', '注意', REFUSED_AGAIN, true],
] as const

/** 断られるまで進める。change は、断られるときにサーバーの側で起きている変化。 */
async function refused(viaRetry: boolean, init: Partial<Server>, change: (server: Server) => void, onRefuse: (server: Server) => void = () => undefined): Promise<Server> {
  const holder: { server?: Server } = {}
  const no = refuse(() => holder.server!, (server) => {
    change(server)
    onRefuse(server)
  })
  const s = (holder.server = serve({ ...init, replies: viaRetry ? [() => html(504), no] : [no] }))
  await openBilling()
  if (viaRetry) {
    await recordThenUnknown()
    fireEvent.click(screen.getByRole('button', { name: RETRY }))
  } else await record()
  await waitFor(() => expect(s.sent).toHaveLength(viaRetry ? 2 : 1))
  return s
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(openedAt))
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('#1327 受入条件1：送る印は、窓を開いた時点のもの（HZ-111）', () => {
  it('本文に、台帳の応答の印を expectedCorrectionContentsVersion で入れる（下見の印ではない）', async () => {
    const s = serve({ replies: [() => json({})] })
    await openBilling()
    await record()
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].url).toBe(path)
    expect(s.sent[0].body).toEqual({ patientId: 'p-1', kind: 'fixed_at_receipt', submissionId: 's-md-1', idempotencyKey: expect.any(String), expectedCorrectionContentsVersion: 'ccv-1' })
  })

  it('窓を開いた後に台帳を読み直して印が替わっても、送るのは開いたときの印。窓の文の時刻も替えない', async () => {
    const s = serve({ replies: [() => problem(409, 'contents-changed')] })
    await openBilling()
    await press(OPEN)
    const dialog = await screen.findByRole('dialog')
    expect(norm(dialog)).toContain('画面の表の内容（11:15 時点）')
    changeLater(s)
    const reads = s.ledgerReads
    await reread() // 画面の後ろの読み直しが終わった形（職員が窓を閉じずに起きるのは、先に始まった読み直しが後から届いたとき）
    await waitFor(() => expect(s.ledgerReads).toBeGreaterThan(reads))
    await waitFor(() => expect(norm(section())).toContain('11:40 時点の内容'))
    expect(norm(screen.getByRole('dialog'))).toContain('画面の表の内容（11:15 時点）')
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: RUN }))
    await waitFor(() => expect(s.sent).toHaveLength(1))
    expect(s.sent[0].body.expectedCorrectionContentsVersion).toBe('ccv-1')
  })

  it('結果が分からない間に台帳を読み直して印が替わっても、［記録されたか確かめる］は同じ鍵・同じ印・同じ本文で送る', async () => {
    const s = serve({ replies: [() => html(504), () => 'network', () => json({})] })
    await openBilling()
    await recordThenUnknown()
    changeLater(s)
    await reread()
    await waitFor(() => expect(norm(section())).toContain('架空の今の病名'))
    await press(RETRY)
    await waitFor(() => expect(s.sent).toHaveLength(2))
    await press(RETRY)
    await waitFor(() => expect(s.sent).toHaveLength(3))
    expect(s.sent[0].body.expectedCorrectionContentsVersion).toBe('ccv-1')
    expect(s.sent[1]).toEqual(s.sent[0])
    expect(s.sent[2]).toEqual(s.sent[0])
  })

  it('台帳の印が null なら押せない形にし、空の値を送らない', async () => {
    const s = serve({ version: null, replies: [] })
    await openBilling()
    await waitFor(() => expect(button(REREAD)?.getAttribute('aria-disabled')).not.toBe('true'))
    expect(screen.getByRole('button', { name: OPEN })).toHaveProperty('disabled', true)
    fireEvent.click(screen.getByRole('button', { name: OPEN }))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(s.sent).toHaveLength(0)
  })
})

describe('#1327 受入条件1：確かめの窓の文（画面の設計の2節）', () => {
  const AIM = 'レセコンの、この受付（2026/12/18）の中途データを、画面の表の内容（11:15 時点）に直したと記録します。送った後に変わった印が消えます。'
  const CHECK = 'レセコンを直した後に、表の内容が変わっていることがあります。見比べていなければ、［やめる］を押して、表とレセコンを見比べてください。'
  const line = (parts: string) => `送った後に変わったところ：${parts}`

  it.each([
    ['5つ全部（並びは受付の印と同じ）', ['nutrition', 'lab_orders', 'diseases', 'prescriptions', 'records'], line('診察の記録（表には出ません）、処方、病名、検査の指示、栄養指導の記録')],
    ['処方と病名', ['prescriptions', 'diseases'], line('処方、病名')],
    ['診察の記録だけ', ['records'], line('診察の記録（表には出ません）')],
  ])('変わったところが %s：3つの段落を、この順に全文出す。「今の内容に直した」と書かない', async (_name, parts, first) => {
    serve({ parts, replies: [] })
    await openBilling()
    await press(OPEN)
    const text = norm(await screen.findByRole('dialog'))
    const at = [first, AIM, CHECK].map((p) => text.indexOf(p))
    expect(at.every((n) => n >= 0), `窓の文：${text}`).toBe(true)
    expect(at).toEqual([...at].sort((a, b) => a - b))
    expect(text.slice(at[0] + first.length).trimStart().startsWith(AIM.slice(0, 6)), `1行目の後ろに余分な文がある：${text}`).toBe(true)
    expect(text).not.toContain('今の内容に直した')
    expect(text).not.toContain('最後の変更') // 今の時刻には病名の確定が入らないので、窓に出さない
  })

  it('削除がレセコンに拒まれ、変わった印のない受付では、1行目を出さず、残りの2つの段落を出す', async () => {
    serve({ parts: null, md: { ...mdAccepted, deletion: 'rejected' }, replies: [] })
    await openBilling()
    await press(OPEN)
    const text = norm(await screen.findByRole('dialog'))
    expect(text).not.toContain('送った後に変わったところ')
    expect(text).toContain(AIM)
    expect(text).toContain(CHECK)
  })
})

describe('#1327 受入条件1・2：409 contents-changed（画面の設計の3節・4節と追記）', () => {
  it.each(ways)('%s：読み直しの間は1文目だけを出し、前の表を出さず、自動で送り直さない。読み終えると全文と今の表になり、次の操作は新しい鍵と新しい印', async (_way, kind, first, viaRetry) => {
    const s = await refused(viaRetry, {}, changeLater, (server) => {
      server.ledgerGate = gate()
      server.previewGate = gate()
      server.replies.push(() => json({}))
    })
    const sentBefore = s.sent.length
    await told(kind, first)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(norm(document.activeElement)).toBe(first)
    // 台帳を読んでいる間も、台帳を読めて表を読んでいる間も、前の表を残さない（UI-6-11）
    const oldTableIsGone = () => {
      expect(within(section()).queryByRole('table')).toBeNull()
      expect(norm(section())).not.toContain('架空の前の病名')
      expect(norm(section())).toContain('中途データの内容を読み込んでいます…')
      expect(button(OPEN) === null || (button(OPEN) as HTMLButtonElement).disabled).toBe(true)
    }
    oldTableIsGone()
    expect(norm(section())).toContain('状態を読み直しています…')
    const reads = s.ledgerReads
    await act(async () => s.ledgerGate!.open())
    await pause(50)
    oldTableIsGone()
    await act(async () => s.previewGate!.open())

    await told(kind, `${first}${NEXT}`)
    expect(norm(document.activeElement)).toBe(`${first}${NEXT}`)
    expect(norm(within(section()).getByRole('table'))).toContain('架空の今の病名')
    expect(s.sent).toHaveLength(sentBefore)
    expect(s.ledgerReads).toBe(reads)

    // 職員が見直して、もう一度記録する
    s.ledgerGate = s.previewGate = null
    await record()
    await waitFor(() => expect(s.sent).toHaveLength(sentBefore + 1))
    expect(s.sent[sentBefore].body.expectedCorrectionContentsVersion).toBe('ccv-2')
    expect(s.sent[sentBefore].body.idempotencyKey).not.toBe(s.sent[0].body.idempotencyKey)
  })

  it.each([
    ['読み直しの前', true],
    ['読み直しが終わった後', false],
  ])('150ms 後の2度目の押し（%s）で、要求も窓も増えない', async (_when, held) => {
    const s = serve({
      replies: [
        () => {
          changeLater(s)
          if (held) s.ledgerGate = gate()
          return problem(409, 'contents-changed')
        },
      ],
    })
    await openBilling()
    await press(OPEN)
    const run = within(await screen.findByRole('dialog')).getByRole('button', { name: RUN })
    fireEvent.click(run)
    fireEvent.click(run) // 応答の前の2度目
    await told('エラー', held ? REFUSED : `${REFUSED}${NEXT}`)
    await pause(150)
    fireEvent.click(run)
    await pause(50)
    expect(s.sent).toHaveLength(1)
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it.each(ways)('%s：台帳を読み直せなければ、注意の形で［状態を読み直す］を頼む文。次に読めたら、全文に戻る', async (_way, kind, first, viaRetry) => {
    const s = await refused(viaRetry, {}, changeLater, (server) => (server.ledger = '500'))
    await waitFor(() => expect(notices()).toContainEqual(['注意', `${first}${UNREAD}`]))
    expect(document.activeElement).not.toBe(document.body)
    expect(norm(document.body)).not.toContain('今の内容の表と')
    expect(norm(document.body)).not.toContain('架空の前の病名')
    s.ledger = 'ok'
    await reread()
    await told(kind, `${first}${NEXT}`)
  })

  // 送信 → 栄養指導の確定 → 職員が見てレセコンに足す → 医師がその記録を取消 → ［レセコンで直した］。印は消え、レセコンに足した内容だけが残る（追記の2節）
  const cancelTheAddition = (s: Server) => {
    s.version = 'ccv-3'
    s.dietitian = null
    s.parts = null
  }
  const withAddition = { parts: ['nutrition'], dietitian: '架空 栄養士甲' }

  it.each(ways)('追記 A_%s：足した内容が取消されて印が消えたら、足した内容をレセコンから消すよう書く。［レセコンで直した］は出ず、表に取消した記録がない', async (_way, kind, first, viaRetry) => {
    const s = await refused(viaRetry, withAddition, cancelTheAddition, (server) => (server.ledgerGate = gate()))
    await told(kind, first) // 読み直しの間は1文目だけ
    await act(async () => s.ledgerGate!.open())
    await told(kind, `${first}${TAKE_BACK}`)
    expect(norm(document.activeElement)).toBe(`${first}${TAKE_BACK}`)
    expect(button(OPEN)).toBeNull()
    expect(norm(within(section()).getByRole('table'))).not.toContain('架空 栄養士甲')
    expect(s.sent).toHaveLength(viaRetry ? 2 : 1)

    // 文は、描くときの台帳の状態から決める：後で読み直して印が戻れば、［レセコンで直した］を押す文に替わる
    s.ledgerGate = null
    s.parts = ['records']
    await reread()
    await told(kind, `${first}${NEXT}`)
    expect(button(OPEN)).not.toBeNull()
  })

  it('追記 A の前提：足した栄養指導の記録は、断られる前の表には出ている', async () => {
    serve({ ...withAddition, replies: [] })
    await openBilling()
    expect(norm(within(section()).getByRole('table'))).toContain('架空 栄養士甲')
  })

  it.each(ways)('追記 A_%s：台帳を読み直せない間は［状態を読み直す］を頼み、次に読めたら A の文に替わる', async (_way, kind, first, viaRetry) => {
    const s = await refused(viaRetry, withAddition, cancelTheAddition, (server) => (server.ledger = 'network'))
    await waitFor(() => expect(notices()).toContainEqual(['注意', `${first}${UNREAD}`]))
    expect(norm(document.body)).not.toContain('レセコンから消してください')
    s.ledger = 'ok'
    await reread()
    await told(kind, `${first}${TAKE_BACK}`)
  })

  const bStates: [string, (s: Server) => void][] = [
    ['送信が不明', (s) => (s.md = { ...mdAccepted, status: 'unknown', needsInquiry: true })],
    ['送信中', (s) => (s.md = { ...mdAccepted, status: 'sending' })],
    ['削除が不明', (s) => (s.md = { ...mdAccepted, deletion: 'unknown' })],
    ['削除を送信中', (s) => (s.md = { ...mdAccepted, deletion: 'deleting' })],
    ['削除済み（送り直しが要る）', (s) => (s.md = { ...mdAccepted, deletion: 'deleted', resendRequired: true })],
    ['削除が届かなかった', (s) => (s.md = { ...mdAccepted, deletion: 'not_delivered' })],
    ['受付の取消', (s) => (s.encounterStatus = 'cancelled')],
    ['レセコンの受付が取消済み', (s) => (s.visit = { visitCancellation: 'cancelled' })],
    ['レセコンの受付の取消の結果待ち', (s) => (s.visit = { visitCancellation: 'unknown' })],
  ]
  it.each(ways.flatMap((way) => bStates.map(([state, become]) => [way[0], state, way, become] as const)))(
    '追記 B_%s：読み直した状態が %s なら、状態を確かめるよう書き、レセコンを直す・消す指示を出さない（HZ-107）',
    async (_name, _state, [, kind, first, viaRetry], become) => {
      await refused(viaRetry, withAddition, (server) => {
        cancelTheAddition(server)
        become(server)
      })
      await waitFor(() => expect(notices()).toContainEqual([kind, `${first}${LOOK_AT_STATE}`]))
      expect(button(OPEN)).toBeNull()
      for (const [, text] of notices().filter(([, t]) => t.startsWith(first))) {
        expect(text).not.toContain('レセコンで直してください')
        expect(text).not.toContain('消してください')
      }
    },
  )
})

describe('#1327 受入条件1：中途データの内容の表を読めないとき、［レセコンで直した］を押せない（画面の設計の4節・5節。HZ-111）', () => {
  const WHY = '中途データの内容を読めると、押せます。'
  const unreadable = '中途データの内容を読めませんでした。通信を確かめて、［状態を読み直す］を押してください。'
  const mismatch = 'この受付の内容を表示できません（開いている患者と合いません）。受付一覧から開き直してください。'
  // 台帳は、どれも印つきで読めている（読めないのは表だけ）。3つ目は、表の所に出る今ある文（読み終えたことの目印）
  const cases: [string, PreviewReply, string][] = [
    ['500', '500', unreadable],
    ['通信の失敗', 'network', unreadable],
    ['403（権限がない）', '403', unreadable],
    ['403（開く理由が要る）', 'reason', '中途データの内容を読めませんでした。この患者を開く理由が要ります。受付一覧から患者を開き直し、開く理由を選んでください。'],
    ['別の患者の応答', 'other-patient', mismatch],
    ['同じ患者の別の受付の応答', 'other-encounter', mismatch],
  ]
  /** 読み終えても表がなく、押せず、理由が出て、押しても窓も要求もない。 */
  const cannotPress = async (s: Server, shown: string, disease: string) => {
    await waitFor(() => expect(notices()).toContainEqual(['エラー', shown]))
    await waitFor(() => expect(button(REREAD)?.getAttribute('aria-disabled')).not.toBe('true')) // 読み込み中だから押せないのではない
    const sentBefore = s.sent.length
    expect(within(section()).queryByRole('table')).toBeNull()
    expect(norm(section())).not.toContain(disease)
    expect(screen.getByRole('button', { name: OPEN })).toHaveProperty('disabled', true)
    expect(norm(section())).toContain(WHY)
    fireEvent.click(screen.getByRole('button', { name: OPEN }))
    await pause(50)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(s.sent).toHaveLength(sentBefore)
  }
  /** 次に表を読めたら、理由が消えて押せ、その表と組の印を送る。 */
  const canPressAfterReading = async (s: Server, disease: string, version: string) => {
    const sentBefore = s.sent.length
    s.preview = 'ok'
    await reread()
    await waitFor(() => expect(norm(within(section()).getByRole('table'))).toContain(disease))
    await waitFor(() => expect(screen.getByRole('button', { name: OPEN })).toHaveProperty('disabled', false))
    expect(norm(section())).not.toContain(WHY)
    await record()
    await waitFor(() => expect(s.sent).toHaveLength(sentBefore + 1))
    expect(s.sent[sentBefore].body.expectedCorrectionContentsVersion).toBe(version)
  }

  it.each(cases)('画面を開いたときに表を読めない（%s）：押せず、理由が出て、窓も要求もない。次に読めたら押せる', async (_name, preview, shown) => {
    const s = serve({ preview, replies: [() => json({})] })
    await openBilling(false)
    await cannotPress(s, shown, '架空の前の病名')
    await canPressAfterReading(s, '架空の前の病名', 'ccv-1')
  })

  it.each(cases)('前の表を見た後に医師が訂正し、読み直すと台帳だけが新しい（表は %s）：新しい印で記録させない。次に読めたら押せる', async (_name, preview, shown) => {
    const s = serve({ replies: [() => json({})] })
    await openBilling()
    changeLater(s)
    s.preview = preview
    await reread()
    await cannotPress(s, shown, '架空の前の病名')
    await canPressAfterReading(s, '架空の今の病名', 'ccv-2')
  })

  it.each(ways.flatMap((way) => cases.map(([name, preview, shown]) => [way[0], name, way, preview, shown] as const)))(
    '409 contents-changed の後（%s）の読み直しで、台帳は読めて表だけ読めない（%s）：断りの文は替えず、押せない。次に読めたら押せる',
    async (_way, _name, [, kind, first, viaRetry], preview, shown) => {
      const s = await refused(viaRetry, {}, changeLater, (server) => {
        server.preview = preview
        server.replies.push(() => json({}))
      })
      await waitFor(() => expect(notices()).toContainEqual([kind, `${first}${NEXT}`]))
      await cannotPress(s, shown, '架空の前の病名')
      expect(notices()).toContainEqual([kind, `${first}${NEXT}`])
      await canPressAfterReading(s, '架空の今の病名', 'ccv-2')
      expect(s.sent[s.sent.length - 1].body.idempotencyKey).not.toBe(s.sent[0].body.idempotencyKey)
    },
  )
})

describe('#1327 受入条件2・3：200 の後も「送った後に変わった」が残るとき（画面の設計の3節の4行目）', () => {
  it.each([
    ['最初の送信', false],
    ['確かめ直し（最初の記録は済んでいて、その後に医師が訂正した）', true],
  ])('%s：完了とだけ書かず、また変わっていることと次にすることを注意で書く', async (_way, viaRetry) => {
    const s = serve({ replies: viaRetry ? [() => html(504), () => json({})] : [() => json({})] })
    await openBilling()
    if (viaRetry) {
      await recordThenUnknown()
      changeLater(s)
      fireEvent.click(screen.getByRole('button', { name: RETRY }))
    } else {
      changeLater(s)
      await record()
    }
    await told('注意', `${RECORDED}${CHANGED_AGAIN}${NEXT}`)
    expect(document.activeElement).not.toBe(document.body)
    await waitFor(() => expect(button(OPEN)).not.toBeNull())
    expect(s.sent).toHaveLength(viaRetry ? 2 : 1)
  })

  it('印は残っているが［レセコンで直した］が出ない状態（削除が不明）なら、状態を確かめるよう書く', async () => {
    const s = serve({
      replies: [
        () => {
          s.md = { ...mdAccepted, deletion: 'unknown' }
          return json({})
        },
      ],
    })
    await openBilling()
    await record()
    await waitFor(() => expect(notices()).toContainEqual(['注意', `${RECORDED}${CHANGED_AGAIN}${LOOK_AT_STATE}`]))
    expect(button(OPEN)).toBeNull()
  })

  it('【回帰】200 の後に印が消えていれば、完了の知らせだけ', async () => {
    const s = serve({
      replies: [
        () => {
          s.parts = null
          return json({})
        },
      ],
    })
    await openBilling()
    await record()
    await waitFor(() => expect(button(OPEN)).toBeNull())
    await told('完了', RECORDED)
  })
})
