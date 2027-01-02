// #1330（リスクA）の実装前の受入テスト：台帳の読み直しに失敗しても、「レセコンに入れないで」の注意と、送っている間の窓・同じ鍵の確かめ直しが消えないこと（HZ-107・HZ-106）。
// 実装より先に、実装者とは別に qa が書いた。架空の患者だけを使う。
// 照らしたもの：#1330 の受入条件とコメント3件（送信が 409 で断られ、続く読み直しも失敗する場面は、PM の決定で範囲に入れた）、docs/specs/billing-link-m3-ui.md 14.4・14.5・14.11、docs/specs/diseases-ui.md 14.16、ui-guidelines.md の UI-5-11・UI-7-6。
// もとの場面（中途データの送信・削除が不明・送信中）は unreadPendingLedger.acceptance.test.tsx（#1326）。ここは、その残りの場面。
// 名前の頭が【回帰】の試験は、実装の前から通る（注意を残す場面を広げすぎないため・前からある守りを外さないための確かめ）。
// 器への載せ替え（#822）の後も使えるよう、節は番号でなく見出しの語で探し、文は設計にある要の所だけを照らす。
// 場面はサーバーが実際に返す組にそろえた：レセコンの受付の取消は、レセコンに中途データがある・ありうる間は送れない（CorrectionOperations の CancellationBlockerAsync）ので、
// 「取消の結果待ち」は、中途データが未送信・届かなかった・拒否・削除済みの受付でだけ起きる。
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
const problem = (status: number, type: string, more: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...more }, status)
/** 中継機の時間切れなど、ZERO の符号のない失敗。 */
const html = (status: number) => new Response(`<html><body>${status}</body></html>`, { status, headers: { 'Content-Type': 'text/html' } })
const serverNow = '2026-12-18T05:55:00Z'

const people: Record<string, Json> = {
  'p-1': { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' },
  'p-2': { patientId: 'p-2', patientNumber: '5678', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1975-05-05', sex: 'female' },
}
const detailOf = (id: string) => ({
  ...people[id],
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: `v-${id}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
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

// ---- 偽のサーバー ----

/** 読み直しの失敗の仕方。受付・対応の読みだけが失敗しても、画面B は台帳を読めなかったものとして扱う（3つを一緒に読む）。 */
const failures = ['通信の失敗', '500', '404', '403', '受付だけ500', '対応だけ通信の失敗'] as const
type Failure = (typeof failures)[number]

/** 受付の、次の読みから効く値。 */
type Now = {
  /** 中途データの状態。null なら、台帳の応答に中途データの状態がない（前の版のサーバー）。 */
  md: Json | null
  /** 来院の状態（既定に重ねる）。 */
  visit?: Json
  /** 中途データを送る前に止まる理由（下見が返す）。 */
  blockers?: Json[]
}
type Visit = Now & { readonly encounterId: string; patientId: string; readonly acceptedAt: string; readonly department: { id: string; code: string; name: string }; status: string }
type Reply = Response | '応答なし'
type Server = {
  readonly visits: Record<string, Visit>
  fail: Failure | null
  /** 台帳の読みを待たせる（始まった読みは、始まったときの gate を待つ）。 */
  gate: Promise<void> | null
  /** 書き込みの答え。口の URL に含まれる語で選び、先に置いたものから使う。 */
  readonly replies: { on: string; reply: () => Reply | Promise<Reply> }[]
  readonly sent: { url: string; body: Json }[]
  ledgerReads: number
}

const internal = { id: 'dep-1', code: '01', name: '内科' }
const skin = { id: 'dep-2', code: '11', name: '皮膚科' }
const noSettlement = { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] }

function serve(now: Now, init: { settled?: boolean; others?: Partial<Record<'e-2' | 'e-3', Now>>; sameDepartment?: boolean } = {}): Server {
  const visit = (encounterId: string, patientId: string, acceptedAt: string, department: Visit['department'], n: Now): Visit => ({
    encounterId,
    patientId,
    acceptedAt,
    department,
    status: init.settled === true ? 'settled' : 'awaiting_billing',
    ...n,
  })
  const s: Server = { visits: { 'e-1': visit('e-1', 'p-1', '2026-12-18T00:31:00Z', internal, now) }, fail: null, gate: null, replies: [], sent: [], ledgerReads: 0 }
  // e-2：同じ患者の、同じ日の別の受付（10:12）。e-3：別の患者の受付
  if (init.others?.['e-2'] !== undefined) s.visits['e-2'] = visit('e-2', 'p-1', '2026-12-18T01:12:00Z', init.sameDepartment === true ? internal : skin, init.others['e-2'])
  if (init.others?.['e-3'] !== undefined) s.visits['e-3'] = visit('e-3', 'p-2', '2026-12-18T01:40:00Z', internal, init.others['e-3'])
  const visitAttempt = { submissionId: 's-visit-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T01:50:00Z', finishedAt: '2026-12-18T01:51:00Z', outcome: 'accepted', errorCode: null, unknownCause: null }
  const stateOf = (v: Visit): Json => ({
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
    serverNow,
    changedAfterSubmission: null,
    receiptVisitCancellation: null,
    visitCancellation: null,
    ...v.visit,
  })
  const mdOf = (v: Visit): Json | null =>
    v.md === null
      ? null
      : {
          status: 'not_submitted',
          previousAttemptNotDelivered: false,
          rejectionCategory: null,
          needsInquiry: v.md.status === 'unknown',
          submissionId: null,
          lastAttempt: null,
          warningCode: null,
          partialRegistered: [],
          awaitingBillingMark: 'not_tried',
          changedAfterSubmission: null,
          deletion: null,
          resendRequired: null,
          cancelledDiseaseCount: 0,
          serverNow,
          ...v.md,
        }
  const encounterOf = (v: Visit) => ({ encounterId: v.encounterId, patientId: v.patientId, serviceDate: '2026-12-18', acceptedAt: v.acceptedAt, department: v.department, attendingPhysician: doctor, visitKind: 'first', status: v.status })
  const failed = (f: Failure): Response => {
    if (f === '500' || f === '受付だけ500') return html(500)
    if (f === '404') return problem(404, 'not-found')
    if (f === '403') return problem(403, 'forbidden')
    throw new TypeError('Failed to fetch')
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, request?: RequestInit) => {
      const url = String(input)
      if ((request?.method ?? 'GET') === 'POST') {
        s.sent.push({ url, body: JSON.parse(String(request?.body ?? '{}')) as Json })
        const i = s.replies.findIndex((r) => url.includes(r.on))
        const r = i === -1 ? '応答なし' : await s.replies.splice(i, 1)[0].reply()
        if (r === '応答なし') throw new TypeError('Failed to fetch')
        return r
      }
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters')
        return json({
          serviceDate: '2026-12-18',
          serverNow,
          items: Object.values(s.visits).map((v) => ({ ...encounterOf(v), ...people[v.patientId], age: 46, hasSameKana: false, hasActiveIdentityLink: false, billing: { ...stateOf(v), medicalData: mdOf(v) } })),
        })
      if (/^\/api\/patients\/p-\d\/receipt-system-link$/.test(url)) {
        if (s.fail === '対応だけ通信の失敗') return failed(s.fail)
        return json({ externalPatientNumber: 'RS0001', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
      }
      const person = /^\/api\/patients\/(p-\d)(\?.*)?$/.exec(url)
      if (person !== null) return json(detailOf(person[1]))
      const encounter = /^\/api\/encounters\/(e-\d)(\/[a-z-]+)?(\?.*)?$/.exec(url)
      const v = encounter === null ? undefined : s.visits[encounter[1]]
      if (encounter === null || v === undefined) return new Response('', { status: 404 })
      switch (encounter[2] ?? '') {
        case '':
          return s.fail === '受付だけ500' ? failed(s.fail) : json(encounterOf(v))
        case '/billing-submissions': {
          s.ledgerReads++
          const { gate, fail } = s
          if (gate !== null) await gate
          if (fail !== null && fail !== '受付だけ500' && fail !== '対応だけ通信の失敗') return failed(fail)
          const md = mdOf(v)
          const state = stateOf(v)
          return json({
            correctionContentsVersion: 'ccv-1', // ［レセコンで直した］の前に見た内容の印（#1327）。null なら押せない形になる
            state,
            attempts: state.lastAttempt === null ? [] : [visitAttempt],
            mode: 'submission',
            visitLink: state.linked === true ? { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff } : null,
            medicalData: md,
            medicalDataDeletion: md === null || md.deletion === null ? null : { submissionId: 's-del-1', targetSubmissionId: 's-md-1', status: md.deletion, needsInquiry: md.deletion === 'unknown', lastAttempt: null },
          })
        }
        case '/medical-data-preview': {
          const blockers = v.blockers ?? []
          return json({
            patientId: v.patientId,
            encounterId: v.encounterId,
            externalPatientNumber: 'RS0001',
            contentsVersion: blockers.length === 0 ? 'cv-1' : null,
            drugs: [],
            diseases: [{ versionId: 'dv-1', name: '架空病名', coded: true, modifiers: [], changeKind: 'registration', primary: true, suspected: false, startedOn: '2026-12-01', outcome: 'none', outcomeOn: null }],
            labs: [],
            nutrition: [],
            labsNotSent: [],
            nutritionRequestsAwaitingRecord: 0,
            blockers,
          })
        }
        case '/settlement':
          return json({ settlement: stateOf(v).linked === true ? noSettlement : { ...noSettlement, allowedActions: [] } })
        default:
          return new Response('', { status: 404 })
      }
    }),
  )
  return s
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 医事',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'],
  idleTimeoutSeconds: 600, environment: null,
}
/** 会計連携を見るだけの職員（billing.operate がない）。 */
const viewer: Session = { ...clerk, userId: 'dev-nurse', displayName: '架空 看護', roles: ['nurse'], permissions: ['patient.basic.read', 'appointment.manage.view', 'billing.operate.view'] }

// ---- 画面の操作 ----

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const page = () => norm(document.body)
/** 窓の中を除いた画面の写し（窓の後ろに残っているものを見る）。 */
function behind(): HTMLElement {
  const copy = document.body.cloneNode(true) as HTMLElement
  for (const d of copy.querySelectorAll('[role="dialog"]')) d.remove()
  return copy
}
const button = (name: string) => screen.queryByRole('button', { name })
const section = () => screen.queryByRole('region', { name: /中途データ/ })
const dialog = () => screen.queryByRole('dialog')
const RELOAD = '状態を読み直す'
const INQUIRE = '中途データを照会する'
const INQUIRE_DELETION = '削除を照会する'
const SETTLEMENT = '会計の結果を照会する'
const SENT_CHECK = '送られたか確かめる'
const settle = () => act(async () => void (await new Promise((resolve) => setTimeout(resolve, 50))))

const press = async (name: string) => {
  await waitFor(() => {
    const b = screen.getByRole('button', { name })
    expect(b).toHaveProperty('disabled', false)
    expect(b.getAttribute('aria-disabled')).not.toBe('true')
  })
  const b = screen.getByRole('button', { name })
  b.focus()
  fireEvent.click(b)
}
/** 窓の中のボタンを押す。 */
const pressIn = async (name: string) => {
  const b = within(await screen.findByRole('dialog')).getByRole('button', { name })
  b.focus()
  fireEvent.click(b)
}
const start = (session: Session) => render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
/** 受付一覧から、患者の氏名と診療科で選んだ受付の会計連携を開く。 */
async function openFromList(name: RegExp, department: string) {
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  const row = await waitFor(() => {
    const found = screen.getAllByRole('row', { name }).find((r) => norm(r).includes(department))
    expect(found).toBeDefined()
    return found!
  })
  fireEvent.click(row)
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
}
const contentsRead = () => waitFor(() => expect(within(section()!).getByRole('table')).toBeTruthy())
async function openBilling(session: Session = clerk) {
  start(session)
  await openFromList(/架空\s太郎/, '内科')
  await contentsRead()
}
/** ［状態を読み直す］を押す。本物のブラウザと同じに、押せなくなったボタンからフォーカスを body に落とす（jsdom では残る）。 */
async function reload() {
  await press(RELOAD)
  if (document.activeElement instanceof HTMLElement) document.activeElement.blur()
}
const READ_FAILED = /会計連携の状態を読み込めませんでした|この受付の会計連携を開けませんでした|この操作の権限がありません/
/** 読み直しが失敗して終わり、もう一度読み直せるようになるまで待つ。 */
const readFailed = () =>
  waitFor(() => {
    expect(page()).toMatch(READ_FAILED)
    expect(screen.getByRole('button', { name: RELOAD })).toHaveProperty('disabled', false)
  })
async function reloadFailing(s: Server, how: Failure = '500') {
  s.fail = how
  await reload()
  await readFailed()
}
async function reloadOk(s: Server, now?: Now) {
  s.fail = null
  if (now !== undefined) Object.assign(s.visits['e-1'], { visit: undefined, blockers: undefined, ...now })
  await reload()
  await waitFor(() => expect(page()).not.toMatch(READ_FAILED))
  await contentsRead()
  // 節の［状態を読み直す］は、下見も読み終えると押せるようになる
  await waitFor(() => expect(screen.getByRole('button', { name: RELOAD }).getAttribute('aria-disabled')).not.toBe('true'))
}
/** 試験が放すまで返さない答え。 */
function held<T>() {
  let release: (value: T) => void = () => undefined
  const promise = new Promise<T>((resolve) => (release = resolve))
  return { promise, release: (value: T) => release(value) }
}
const inquired = () => json({ settlement: noSettlement, autoSettleSkipped: null }, 201)
/**
 * ［会計の結果を照会する］を押し、答えを待たせておく。返した関数で答えが届き、続く台帳の読み直しが失敗する
 * （窓を開いている・送っている間に、画面B の読み直しが失敗する道。PR #1331 の動作確認の P1・P2）。
 */
async function settlementThenFail(s: Server, how: Failure = '500') {
  const answer = held<Reply>()
  s.replies.push({ on: '/settlement-inquiries', reply: () => answer.promise })
  await press(SETTLEMENT)
  return async () => {
    s.fail = how
    answer.release(inquired())
    await readFailed()
  }
}

// ---- 期待 ----

/** レセコンの受付の取消の結果待ちの注意（14.6 の表の下。設計にある文の要の所）。 */
const NOT_ENTER_VISIT = /レセコンにも?[^。]{0,12}手で入れないで/
/** 患者番号の対応が変わったときの注意（14.4 の順1）。別の患者の会計に入るおそれなので、知らせる相手も残す（HZ-106）。 */
const NOT_ENTER_MIXUP = /レセコンにも?[^。]{0,12}入れないで[^。]{0,8}管理者に知らせて/
const NOT_ENTER = /レセコンに手で入れないでください/
const NOT_FIX = /レセコンの中途データを手で直したり入れたりしないでください/
/** どれかの「入れないで・直さないで」。 */
const ANY_CAUTION = /入れないで|直したり入れたりしない|直さないで/
/** 台帳を読めていないのに書いてはいけない文（信じて手で入れると二重になる）。 */
const CLAIM = /何も変えていません|送っていません|送り直していません|削除していません|送れませんでした|状態を読み直しました|結果が分かっている|未送信|受理|レセコンで入れてください/
const OPERATIONS = [INQUIRE, INQUIRE_DELETION, '中途データを確かめて送る', '中途データを確かめて送り直す', '新しい内容で送り直す', '中途データを削除する', 'レセコンで直した', '削除を送り直す']

/** 台帳を読み直せない間の画面：中途データの節に注意が残り、前に読んだ状態・表・ほかの操作は出さない（14.5）。 */
function expectHeld(caution: RegExp, at = '') {
  const el = section()
  expect(el, `${at}：中途データの節がない（注意が節ごと消えた）`).not.toBeNull()
  expect(norm(el), `${at}：注意がない`).toMatch(caution)
  expect(norm(el), `${at}：状態の文字`).toContain('状態を読めません')
  expect(page(), at).not.toMatch(CLAIM)
  expect(screen.queryByRole('table'), `${at}：前に読んだ表が残っている`).toBeNull()
  for (const name of [...OPERATIONS, SENT_CHECK]) expect(button(name), `${at}：［${name}］が出ている`).toBeNull()
  expect(screen.getAllByRole('button', { name: RELOAD }), `${at}：［状態を読み直す］は1つだけ`).toHaveLength(1)
}
/** 今の表示のまま：読み込みの失敗だけで、節も注意も残さない。 */
function expectNothingHeld(at = '') {
  expect(section(), `${at}：中途データの節が残っている`).toBeNull()
  expect(page(), at).not.toMatch(ANY_CAUTION)
}
/** フォーカスが body に落ちず、画面にある押せない形でない所にある（UI-7-6）。 */
const focusUsable = (at = '') =>
  waitFor(() => {
    const active = document.activeElement
    expect(active, `${at}：フォーカスが body に落ちた`).not.toBe(document.body)
    expect(active?.isConnected, at).toBe(true)
    expect(active?.matches(':disabled'), `${at}：押せないボタンにフォーカスがある`).toBe(false)
  })

const sentMd = { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' }
const attempt = (outcome: string, errorCode: string | null = null) => ({ submissionId: 's-md-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T02:19:00Z', finishedAt: '2026-12-18T02:20:00Z', outcome, errorCode, unknownCause: outcome === 'unknown' ? 'timeout' : null })
/** レセコンに中途データがない状態。レセコンの受付の取消の結果待ちと、止まる理由の知らせは、この間に起きる。 */
const absent: Record<string, Json> = {
  未送信: {},
  '未送信（前回は届かなかった）': { status: 'not_submitted', submissionId: 's-md-1', previousAttemptNotDelivered: true, lastAttempt: attempt('not_delivered') },
  拒否: { status: 'rejected', rejectionCategory: 'business_error', submissionId: 's-md-1', lastAttempt: attempt('rejected', 'E02') },
  削除済み: { ...sentMd, deletion: 'deleted', resendRequired: true },
}
const LINK_CHANGED = { code: 'patient-link-changed', lines: null }
const LAB_CODE_MISSING = { code: 'lab-claim-code-missing', lines: [{ labOrderId: 'lo-1', versionId: 'lv-9', orderItemNo: 1, testName: '架空血糖' }] }

/** このチケットの2つの場面。 */
type Scene = { readonly now: (md: Json) => Now; readonly caution: RegExp }
const scenes: Record<'取消の結果待ち（不明）' | '取消の結果待ち（取消を送信中）' | '患者番号の対応が変わった', Scene> = {
  '取消の結果待ち（不明）': { now: (md) => ({ md, visit: { visitCancellation: 'unknown' } }), caution: NOT_ENTER_VISIT },
  '取消の結果待ち（取消を送信中）': { now: (md) => ({ md, visit: { visitCancellation: 'cancelling' } }), caution: NOT_ENTER_VISIT },
  患者番号の対応が変わった: { now: (md) => ({ md, blockers: [LINK_CHANGED] }), caution: NOT_ENTER_MIXUP },
}
type SceneName = keyof typeof scenes
const sceneNames = Object.keys(scenes) as SceneName[]
const both = ['取消の結果待ち（不明）', '患者番号の対応が変わった'] as const

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(serverNow))
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('#1330 受入条件1・2：「レセコンにも入れないで」の注意は、台帳の読み直しに失敗している間も残る（HZ-107・HZ-106）', () => {
  it.each(sceneNames.flatMap((scene) => Object.keys(absent).flatMap((state) => (state === '未送信' ? failures : (['500', '通信の失敗'] as const)).map((how) => [scene, state, how] as const))))(
    '%s（中途データは%s。読み直しの失敗：%s）：読めている間に出ていた注意が残り、前に読んだ状態・表・操作は出さない。何も送らない',
    async (scene, state, how) => {
      const { now, caution } = scenes[scene]
      const s = serve(now(absent[state]))
      await openBilling()
      expect(norm(section()), '読めている間の注意').toMatch(caution)
      await reloadFailing(s, how)
      expectHeld(caution)
      expect(s.sent).toEqual([])
    },
  )

  it.each(both.flatMap((scene) => [[scene, '会計済みの受付', clerk, true] as const, [scene, '見るだけの職員（権限がない）', viewer, false] as const]))('%s：%s でも、注意が残る', async (scene, _name, session, settled) => {
    const s = serve(scenes[scene].now({}), { settled })
    await openBilling(session)
    await reloadFailing(s)
    expectHeld(scenes[scene].caution)
  })

  it('患者番号の対応が変わった受付に、手で入れるしかない理由も重なっていても、残すのは「入れないで」だけ。レセコンで入れる案内を残さない（HZ-106）', async () => {
    const s = serve({ md: {}, blockers: [LAB_CODE_MISSING, LINK_CHANGED] })
    await openBilling()
    await reloadFailing(s)
    expectHeld(NOT_ENTER_MIXUP)
  })

  it('2つの場面が重なっても（取消の結果待ちで、患者番号の対応も変わった）、注意が残る', async () => {
    const s = serve({ md: {}, visit: { visitCancellation: 'unknown' }, blockers: [LINK_CHANGED] })
    await openBilling()
    await reloadFailing(s)
    expectHeld(NOT_ENTER_VISIT)
  })

  it('【回帰】相違の受付で患者番号の対応も変わっていたら、少なくとも「レセコンに入れないで」が残る（#1326 の注意を外さない）', async () => {
    const s = serve({ md: { status: 'conflict', submissionId: 's-md-1', differentItems: ['registered_at'] }, blockers: [LINK_CHANGED] })
    await openBilling()
    await reloadFailing(s)
    expectHeld(/レセコンに[^。]{0,20}入れないで/)
  })

  it.each(both)('%s：開いた時は何もなく、最後に読めたときに変わっていれば（別の職員の操作）、注意が残る', async (scene) => {
    const s = serve({ md: {} })
    await openBilling()
    await reloadOk(s, scenes[scene].now({}))
    await reloadFailing(s)
    expectHeld(scenes[scene].caution)
  })

  it.each(both)('%s：読み直しが続けて失敗しても、待つ間も、注意が残る。フォーカスは body に落とさず注意に置く（UI-7-6）', async (scene) => {
    const { now, caution } = scenes[scene]
    const s = serve(now({}))
    await openBilling()
    for (const how of ['500', '通信の失敗', '404'] as const) {
      await reloadFailing(s, how)
      expectHeld(caution, how)
      await waitFor(() => expect(norm(document.activeElement), how).toMatch(caution))
      expect(document.activeElement, how).not.toBe(document.body)
    }
    const gate = held<void>()
    s.gate = gate.promise
    const reads = s.ledgerReads
    await reload()
    await waitFor(() => expect(s.ledgerReads).toBe(reads + 1))
    expect(norm(section()), '読み直しを待つ間').toMatch(caution)
    expect(page()).not.toMatch(CLAIM)
    gate.release()
    await readFailed()
    expectHeld(caution)
  })

  it.each(both)('%s：会計の結果の照会の後に、画面が自分で読み直して失敗したときも、注意が残る', async (scene) => {
    const s = serve(scenes[scene].now({}))
    await openBilling()
    const fail = await settlementThenFail(s)
    await fail()
    expectHeld(scenes[scene].caution)
  })

  it.each(both)('%s：読み直せて同じままなら、もとの表示に戻り、また失敗すれば注意が残る', async (scene) => {
    const { now, caution } = scenes[scene]
    const s = serve(now({}))
    await openBilling()
    await reloadFailing(s)
    expectHeld(caution)
    await reloadOk(s)
    expect(norm(section())).not.toContain('状態を読めません')
    expect(norm(section())).toMatch(caution)
    await reloadFailing(s, '通信の失敗')
    expectHeld(caution)
  })
})

/** 読めている間に「入れないで」が出ていない受付。レセコンの受付の取消が片付いた状態も含める。 */
const known: Record<string, Now> = {
  未送信: { md: {} },
  受理: { md: sentMd },
  拒否: { md: absent['拒否'] },
  'レセコンの受付が取消済み（取消の送信の結果）': { md: {}, visit: { visitCancellation: 'cancelled' } },
  'レセコンの受付が取消済み（レセコンの側で取り消された）': { md: {}, visit: { receiptVisitCancellation: 'cancelled_at_receipt' } },
  レセコンの受付の取消が断られた: { md: {}, visit: { visitCancellation: 'rejected' } },
  レセコンの受付がまだ残っている: { md: {}, visit: { visitCancellation: 'still_present' } },
  '取消済みで、患者番号の対応も変わった': { md: {}, visit: { visitCancellation: 'cancelled' }, blockers: [LINK_CHANGED] },
  '受理で、患者番号の対応が変わった（読めている間も知らせを出さない）': { md: sentMd, blockers: [LINK_CHANGED] },
  処方の訂正が確定していない: { md: {}, blockers: [{ code: 'open-prescription-correction', lines: null }] },
  '手で入れるしかない（請求用コードのない検査）': { md: {}, blockers: [LAB_CODE_MISSING] },
}

describe('#1330 受入条件3：注意を残すのは、この患者のこの受付で、最後に読めたときに注意が出ていたときだけ（HZ-106）', () => {
  it.each(Object.keys(known))('【回帰】最後に読めたときに結果が分かっていた（%s）：読み込みの失敗だけを出し、節も注意も残さない', async (name) => {
    const s = serve(known[name])
    await openBilling()
    expect(norm(section()), '前提：読めている間も注意が出ていない').not.toMatch(ANY_CAUTION)
    await reloadFailing(s)
    expectNothingHeld()
    await reloadFailing(s, '通信の失敗')
    expectNothingHeld()
  })

  it.each<[(typeof both)[number], string, Now]>([
    ['取消の結果待ち（不明）', 'レセコンの受付が取消済み', known['レセコンの受付が取消済み（取消の送信の結果）']],
    ['取消の結果待ち（不明）', 'レセコンの受付の取消が断られた', known['レセコンの受付の取消が断られた']],
    ['患者番号の対応が変わった', '対応が元に戻った', known['未送信']],
  ])('%s → 読み直しの失敗 → 読み直せて%sと分かった：注意が消える。その後に失敗しても、もう残さない', async (scene, _name, next) => {
    const s = serve(scenes[scene].now({}))
    await openBilling()
    await reloadFailing(s)
    expectHeld(scenes[scene].caution)
    await reloadOk(s, next)
    expect(page()).not.toMatch(ANY_CAUTION)
    await reloadFailing(s)
    expectNothingHeld()
  })

  it.each(both)('%s：注意が残っている間に、読み直した受付が別の患者のものだったら、何も残さない。続けて失敗しても戻さない', async (scene) => {
    const s = serve(scenes[scene].now({}))
    await openBilling()
    await reloadFailing(s)
    expectHeld(scenes[scene].caution)
    s.fail = null
    s.visits['e-1'].patientId = 'p-2'
    await reload()
    await waitFor(() => expect(page()).toContain('この受付は、開いている患者のものではありません。'))
    expectNothingHeld()
    await reloadFailing(s)
    expectNothingHeld()
  })

  it.each(both.flatMap((scene) => [[scene, '同じ患者の、同じ日の別の受付', /架空\s太郎/, '皮膚科'] as const, [scene, '別の患者の受付', /試験\s花子/, '内科'] as const]))(
    '%s：注意が残っている間に受付一覧から%sを開いたら、前の受付の注意を持ち越さない（最初の読みが失敗しても、読めた後の失敗でも）',
    async (scene, _name, name, department) => {
      const s = serve(scenes[scene].now({}), { others: { 'e-2': { md: sentMd }, 'e-3': { md: sentMd } } })
      await openBilling()
      await reloadFailing(s)
      expectHeld(scenes[scene].caution)
      await openFromList(name, department)
      await waitFor(() => expect(screen.getByRole('heading', { name: /^会計連携/ })).toBeTruthy())
      await readFailed()
      expectNothingHeld('最初の読みの失敗')
      s.fail = null
      await reload()
      await waitFor(() => expect(section()).not.toBeNull())
      await contentsRead()
      expect(within(section()!).getByText('受理')).toBeTruthy()
      expect(page()).not.toMatch(ANY_CAUTION)
      await reloadFailing(s)
      expectNothingHeld('受理と読めた後の失敗')
    },
  )

  it.each(both)('%s：その受付の読み直しが、別の患者の受付を開いた後に遅れて失敗しても、その画面に注意も失敗も出さない', async (scene) => {
    const s = serve(scenes[scene].now({}), { others: { 'e-3': { md: sentMd } } })
    await openBilling()
    await reloadFailing(s)
    expectHeld(scenes[scene].caution)
    const gate = held<void>()
    s.gate = gate.promise
    const reads = s.ledgerReads
    await reload()
    await waitFor(() => expect(s.ledgerReads).toBe(reads + 1))
    s.gate = null
    s.fail = null
    await openFromList(/試験\s花子/, '内科')
    await waitFor(() => expect(norm(section())).toContain('受理'))
    await contentsRead()
    s.fail = '500'
    gate.release()
    await settle()
    expect(norm(section())).toContain('受理')
    expect(page()).not.toMatch(ANY_CAUTION)
    expect(page()).not.toMatch(READ_FAILED)
  })

  // PR #1331 のセキュリティの R1：画面の中から直接移る道では、画面B の key（Workspace）だけが、前の受付の値を捨てる守りになる。
  // この道は来院をまだ送れていない受付からだけ通れるので、本物のサーバーでは「入れないで」の注意と重ならない。前の受付の値の持ち越しと、
  // 状態のない応答（前の版のサーバー）で出る注意で確かめる。
  it.each<[string, Json | null, boolean]>([
    ['前の受付は未送信', {}, false],
    ['前の受付は中途データの状態がない応答（読めなければ注意を残す）', null, true],
  ])('【回帰】［その受付の会計連携を開く］で同じ患者の別の受付へ直接移ったら、前の受付の値も注意も持ち越さない。最初の読みを待つ間も、失敗した後も（%s）', async (_name, md, cautious) => {
    const notSent = { status: 'not_submitted', linked: false, submissionId: null, lastAttempt: null, externalVisitRef: null }
    const s = serve({ md, visit: notSent, blockers: [{ code: 'visit-link-missing', lines: null }] }, { others: { 'e-2': { md: sentMd } }, sameDepartment: true })
    s.replies.push({ on: '/api/encounters/e-1/', reply: () => problem(409, 'same-day-visit-already-submitted', { encounterId: 'e-2' }) })
    start(clerk)
    const row = await (async () => {
      fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
      return waitFor(() => {
        const found = screen.getAllByRole('row', { name: /架空\s太郎/ }).find((r) => norm(r).includes('09:31'))
        expect(found).toBeDefined()
        return found!
      })
    })()
    fireEvent.click(row)
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
    await press('送信の内容を確かめる…')
    await pressIn('送信する')
    const jump = await screen.findByRole('button', { name: 'その受付の会計連携を開く' })
    if (cautious) {
      // 前提：前の受付では、読めなければ注意が残る
      await reloadFailing(s)
      expect(norm(section())).toMatch(NOT_ENTER)
      s.fail = null
      await reload()
      await waitFor(() => expect(page()).not.toMatch(READ_FAILED))
    }
    await waitFor(() => expect(button('その受付の会計連携を開く') ?? jump).toHaveProperty('disabled', false))
    const screenText = () => norm(document.querySelector('.billing-screen'))
    expect(screenText()).toContain('09:31')
    const gate = held<void>()
    s.gate = gate.promise
    s.fail = '500'
    const reads = s.ledgerReads
    fireEvent.click(screen.getByRole('button', { name: 'その受付の会計連携を開く' }))
    await waitFor(() => expect(s.ledgerReads).toBe(reads + 1))
    expect(screenText(), '読みを待つ間に、前の受付の時刻が残っている').not.toContain('09:31')
    expect(screenText()).not.toContain('既にレセコンへ送っています')
    gate.release()
    await readFailed()
    expectNothingHeld('移った先の最初の読みの失敗')
    expect(screenText()).not.toContain('09:31')

    s.gate = null
    s.fail = null
    await reload()
    await waitFor(() => expect(section()).not.toBeNull())
    await contentsRead()
    expect(screenText()).toContain('10:12')
    expect(within(section()!).getByText('受理')).toBeTruthy()
  })
})

// ---- 送っている間 ----

const changed = { changedAfterSubmission: { parts: ['records'], lastChangedAt: '2026-12-18T05:34:00Z' } }
type Op = {
  readonly now: Now
  /** 窓を開くボタンと、窓の中の実行のボタン。 */
  readonly open: string
  readonly run: string
  readonly retry: string
  /** 結果が分からない間・読み直せるまで残す注意（［レセコンで直した］は、もう直した後の記録なので求めない）。 */
  readonly caution: RegExp | null
  /** 操作が届いた後に台帳が答える状態と、その文字。 */
  readonly after: Now
  readonly answered: string
}
const sending: Record<string, Op> = {
  中途データを削除する: { now: { md: sentMd, visit: changed }, open: '中途データを削除する', run: '中途データを削除する', retry: '削除されたか確かめる', caution: NOT_FIX, after: { md: absent['削除済み'], visit: changed }, answered: '削除済み' },
  '削除を送り直す（前の削除は届かなかった）': { now: { md: { ...sentMd, deletion: 'not_delivered' }, visit: changed }, open: '削除を送り直す', run: '中途データの削除を送り直す', retry: '送り直されたか確かめる', caution: NOT_FIX, after: { md: absent['削除済み'], visit: changed }, answered: '削除済み' },
  レセコンで直した: { now: { md: sentMd, visit: changed }, open: 'レセコンで直した', run: 'レセコンで直したと記録する', retry: '記録されたか確かめる', caution: null, after: { md: sentMd }, answered: '受理' },
  '最初の送信（未送信）': { now: { md: {} }, open: '中途データを確かめて送る', run: '中途データを送る', retry: SENT_CHECK, caution: NOT_ENTER, after: { md: sentMd }, answered: '受理' },
  拒否の後の送り直し: { now: { md: absent['拒否'] }, open: '中途データを確かめて送り直す', run: '中途データを送り直す', retry: SENT_CHECK, caution: NOT_ENTER, after: { md: sentMd }, answered: '受理' },
  '削除の後の、新しい内容の送信': { now: { md: absent['削除済み'] }, open: '新しい内容で送り直す', run: '新しい内容で送り直す', retry: SENT_CHECK, caution: NOT_ENTER, after: { md: { ...sentMd, submissionId: 's-md-2' } }, answered: '受理' },
}
const opNames = Object.keys(sending)
/** 中途データの送信は、窓が消えていても、答えが届けば今の画面でも注意と確かめ直しが出る（消えるのは答えを待つ間だけ。PR #1331 の動作確認 P2）。 */
const already = (name: string) => (sending[name].caution === NOT_ENTER ? '【回帰】' : '')
/** 会計の結果の照会のほかに送った要求（この試験が見る操作）。 */
const writes = (s: Server) => s.sent.filter((x) => !x.url.includes('/settlement-inquiries'))

/** 操作を送り、答えを待つ間に台帳の読み直しを失敗させる。 */
async function sendAndFail(op: Op, how: Failure = '500') {
  const s = serve(op.now)
  await openBilling()
  const fail = await settlementThenFail(s, how)
  await press(op.open)
  const answer = held<Reply>()
  s.replies.push({ on: '/', reply: () => answer.promise })
  await pressIn(op.run)
  await waitFor(() => expect(writes(s)).toHaveLength(1))
  await fail()
  // 失敗の描画が落ち着いてから答えを返す（同じ瞬間に届くと、答えの後のフォーカスの行き先が前の描画で決まることがある）
  await settle()
  return { s, answer: answer.release }
}

describe('#1330 受入条件4：操作を送っている間に台帳の読み直しが失敗しても、窓と、答えの後の注意・同じ鍵の確かめ直しが消えない（HZ-107）', () => {
  it.each(opNames.flatMap((name) => (['500', '通信の失敗'] as const).map((how) => [name, how] as const)))(
    '%s（読み直しの失敗：%s）：答えを待つ間、対象の患者を書いた窓と「送っています…」が残り、フォーカスは窓の中。窓の後ろに前の状態・表・操作を残さず、二度目は送らない',
    async (name, how) => {
      const { s, answer } = await sendAndFail(sending[name], how)
      const d = dialog()
      expect(d, '送っている間の窓が消えた').not.toBeNull()
      expect(norm(d)).toContain('送っています…')
      expect(norm(d)).toContain('架空　太郎'.replace(/\s+/g, ' '))
      await waitFor(() => expect(d!.contains(document.activeElement)).toBe(true))
      expect(norm(behind())).not.toMatch(CLAIM)
      expect(behind().querySelector('table'), '窓の後ろに、前に読んだ表が残っている').toBeNull()
      fireEvent.keyDown(d!, { key: 'Escape' })
      for (const b of within(d!).getAllByRole('button')) fireEvent.click(b)
      expect(dialog(), 'やめる・Esc で閉じた').not.toBeNull()
      expect(writes(s)).toHaveLength(1)
      answer('応答なし')
      await waitFor(() => expect(dialog()).toBeNull())
    },
  )

  it.each(opNames.flatMap((name) => (['応答なし', '504'] as const).map((how) => [already(name), name, how] as const)))(
    '%s%s の答えが届かない（%s）：台帳を読み直せないままでも、注意と確かめ直しが残り、フォーカスはそこに置く。続けて失敗しても残り、確かめ直しは同じ鍵・同じ本文で送る。読み直せたら台帳の状態に替わる',
    async (_mark, name, how) => {
      const op = sending[name]
      const { s, answer } = await sendAndFail(op)
      answer(how === '504' ? html(504) : '応答なし')
      await waitFor(() => expect(dialog()).toBeNull())
      const expectKept = (at: string) => {
        expect(section(), `${at}：中途データの節がない`).not.toBeNull()
        expect(button(op.retry), `${at}：［${op.retry}］がない`).not.toBeNull()
        expect(norm(section()), at).toContain('確かめられませんでした')
        if (op.caution !== null) expect(norm(section()), `${at}：注意がない`).toMatch(op.caution)
        expect(page(), at).not.toMatch(CLAIM)
        expect(screen.queryByRole('table'), at).toBeNull()
        for (const n of OPERATIONS) expect(button(n), `${at}：［${n}］が出ている`).toBeNull()
      }
      await waitFor(() => expectKept('答えが届かない'))
      await waitFor(() => expect(document.activeElement).toBe(button(op.retry)))
      await reloadFailing(s, '通信の失敗')
      expectKept('続けて失敗')
      await waitFor(() => expect(document.activeElement).toBe(button(op.retry)))

      s.replies.push({
        on: '/',
        reply: () => {
          s.fail = null
          Object.assign(s.visits['e-1'], { visit: undefined, ...op.after })
          return json({ ...op.after.md, serverNow })
        },
      })
      await press(op.retry)
      await contentsRead()
      expect(writes(s)).toHaveLength(2)
      expect(writes(s)[1]).toEqual(writes(s)[0])
      expect(norm(section())).toContain(op.answered)
      expect(button(op.retry)).toBeNull()
      expect(dialog()).toBeNull()
      await focusUsable('確かめ直しの後')
    },
  )

  it.each(opNames.filter((name) => sending[name].caution !== null).map((name) => [already(name), name] as const))('%s%s に 200 が返っても、台帳を読み直せるまで注意が残る（200 は受け付けただけ）。読み直せたら消え、次に失敗しても残さない', async (_mark, name) => {
    const op = sending[name]
    const { s, answer } = await sendAndFail(op)
    answer(json({ status: 'unknown', submissionId: 's-md-1', serverNow }))
    await waitFor(() => expect(dialog()).toBeNull())
    await waitFor(() => expect(norm(section()), '注意がない').toMatch(op.caution!))
    expect(screen.queryByRole('table')).toBeNull()
    await waitFor(() => expect(norm(document.activeElement)).toMatch(op.caution!))
    await reloadOk(s, op.after)
    expect(norm(section())).toContain(op.answered)
    expect(page()).not.toMatch(ANY_CAUTION)
    await reloadFailing(s)
    expectNothingHeld()
    expect(writes(s)).toHaveLength(1)
  })
})

// ---- 送信が 409 で断られた後 ----

/** ほかの操作が既に送っている・レセコンに既にあるときの注意（「手で直したり入れたりしないで」の形でもよい）。 */
const NOT_BY_HAND = /レセコンにも?[^。]{0,12}手で入れないで|レセコンの中途データを手で直したり入れたりしないで/
/** 断られた後に台帳を読めないとき、書いてはいけない文。ZERO が送らなかったこと自体は事実なので、CLAIM と違って「1つも送っていません」を止めない。 */
const REFUSED_CLAIM = /何も変えていません|削除していません|(状態|内容)を読み直しました|結果が分かっている|未送信|レセコンで入れてください/
type Refusal = {
  readonly caution: RegExp
  /** ほかの職員などが送った分がありうるので「1つも送っていません」と書けない（14.5）。 */
  readonly others: boolean
}
/** サーバーが 409 で伝えた事実（最後に読めた台帳より新しい）。 */
const refusals = {
  'visit-cancellation-unsettled': { caution: NOT_ENTER_VISIT, others: false },
  'patient-link-changed': { caution: NOT_ENTER_MIXUP, others: false },
  'already-submitted': { caution: NOT_BY_HAND, others: true },
  'submission-in-progress': { caution: NOT_BY_HAND, others: true },
  'already-accepted': { caution: NOT_BY_HAND, others: true },
  'inquiry-required': { caution: NOT_BY_HAND, others: true },
  'not-latest-generation': { caution: NOT_BY_HAND, others: true },
  'partial-needs-manual-fix': { caution: NOT_BY_HAND, others: true },
  'replace-not-allowed': { caution: NOT_BY_HAND, others: true },
  'receipt-medical-data-exists': { caution: NOT_BY_HAND, others: false },
} satisfies Record<string, Refusal>
type RefusalType = keyof typeof refusals
const FIRST = '最初の送信（未送信）'
const RETRY = '拒否の後の送り直し'
const REPLACE = '削除の後の、新しい内容の送信'
/**
 * 送る操作と、その口が実際に返す 409 の組（MedicalDataOperations の SubmitCoreAsync・RetryAsync、BillingOperations の ResendRefusal）。
 * 「別の職員が先に送っていた」は、最初の送信では already-submitted、送り直しでは相手の結果によって submission-in-progress・already-accepted・inquiry-required・
 * partial-needs-manual-fix になる。別の職員が新しい内容（新しい世代）で送っていたら、送り直しでも削除の後の送信でも not-latest-generation になる。
 * replace-not-allowed は、レセコンに今の中途データが残っているか、結果が分からないときに、新しい内容の送信で返る。
 */
const refusedSends: readonly (readonly [string, RefusalType])[] = [
  [FIRST, 'visit-cancellation-unsettled'],
  [FIRST, 'patient-link-changed'],
  [FIRST, 'already-submitted'],
  [FIRST, 'receipt-medical-data-exists'],
  [RETRY, 'visit-cancellation-unsettled'], // #1382 で、送り直しでも返るようになった
  [RETRY, 'patient-link-changed'],
  [RETRY, 'submission-in-progress'],
  [RETRY, 'already-accepted'],
  [RETRY, 'inquiry-required'],
  [RETRY, 'partial-needs-manual-fix'],
  [RETRY, 'receipt-medical-data-exists'],
  [REPLACE, 'not-latest-generation'],
  [RETRY, 'not-latest-generation'],
  [REPLACE, 'replace-not-allowed'],
  [REPLACE, 'visit-cancellation-unsettled'],
  [REPLACE, 'patient-link-changed'],
  [REPLACE, 'receipt-medical-data-exists'],
]
/** 409 の種類ごとに1組。 */
const refusedOnce = refusedSends.filter(([, type], i) => refusedSends.findIndex((x) => x[1] === type) === i)

/** 断られて台帳も読めない間の画面：中途データの節に、断られた理由に合う注意が残り、前に読んだ状態・表・送る操作は出さない。 */
function expectRefusedHeld(type: RefusalType, at = '') {
  const { caution, others } = refusals[type]
  const el = section()
  expect(dialog(), `${at}：窓が残っている`).toBeNull()
  expect(el, `${at}：中途データの節がない（断られた理由も注意も、節ごと消えた）`).not.toBeNull()
  expect(norm(el), `${at}：注意がない`).toMatch(caution)
  expect(norm(el), `${at}：状態の文字`).toContain('状態を読めません')
  expect(page(), at).not.toMatch(REFUSED_CLAIM)
  if (others) expect(page(), at).not.toContain('1つも送っていません')
  // 「受理」は、サーバーが「レセコンが受け付けている」と答えたときのほかは、前に読んだ状態か、分からないことの言い切りになる
  if (type !== 'already-accepted') expect(page(), at).not.toContain('受理')
  expect(screen.queryByRole('table'), `${at}：前に読んだ表が残っている`).toBeNull()
  for (const name of [...OPERATIONS, SENT_CHECK]) expect(button(name), `${at}：［${name}］が出ている`).toBeNull()
  expect(screen.getAllByRole('button', { name: RELOAD }), `${at}：［状態を読み直す］は1つだけ`).toHaveLength(1)
}

/** 開いている受付で送信し、答えが 409、続く台帳の読み直しが失敗する。 */
async function refuse(s: Server, op: Op, type: string, how: Failure = '500') {
  const count = writes(s).length
  await press(op.open)
  await screen.findByRole('dialog')
  s.replies.push({
    on: '/',
    reply: () => {
      s.fail = how
      return problem(409, type)
    },
  })
  await pressIn(op.run)
  await waitFor(() => expect(writes(s)).toHaveLength(count + 1))
  await waitFor(() => expect(dialog()).toBeNull())
  await readFailed()
}
async function sendRefused(name: string, type: string, how: Failure = '500', others: Parameters<typeof serve>[1] = {}) {
  const s = serve(sending[name].now, others)
  await openBilling()
  expect(page(), '前提：送る前に読めた画面には注意がない').not.toMatch(ANY_CAUTION)
  await refuse(s, sending[name], type, how)
  return s
}

describe('#1330 PM の決定（2026-12-28）：送信が 409 で断られ、続く台帳の読み直しも失敗したら、最後に読めた台帳に注意がなくても、断られた理由に合う「レセコンに入れないで」が残る（HZ-107・HZ-106）', () => {
  it.each(refusedSends.flatMap(([name, type]) => (['500', '通信の失敗'] as const).map((how) => [name, type, how] as const)))(
    '%s が 409 %s で断られ、読み直しも失敗（%s）：節に注意が残り、前に読んだ状態・表・操作は出さない。フォーカスは節の中。続けて失敗しても残り、自分から送り直さない',
    async (name, type, how) => {
      const s = await sendRefused(name, type, how)
      expectRefusedHeld(type, '断られた直後')
      await waitFor(() => expect(section()!.contains(document.activeElement), 'フォーカスが節の外にある').toBe(true))
      for (const again of ['500', '404'] as const) {
        await reloadFailing(s, again)
        expectRefusedHeld(type, `続けて失敗（${again}）`)
        await waitFor(() => expect(section()!.contains(document.activeElement), 'フォーカスが節の外にある').toBe(true))
      }
      expect(writes(s)).toHaveLength(1)
    },
  )

  it.each(refusedOnce)('%s を送っている間に読み直しが失敗し、その後に 409 %s が届いても、注意が残る', async (name, type) => {
    const { s, answer } = await sendAndFail(sending[name])
    const reads = s.ledgerReads
    answer(problem(409, type))
    await waitFor(() => expect(dialog()).toBeNull())
    await waitFor(() => expect(s.ledgerReads).toBeGreaterThan(reads))
    await readFailed()
    await settle()
    expectRefusedHeld(type)
    await waitFor(() => expect(section()!.contains(document.activeElement), 'フォーカスが節の外にある').toBe(true))
    expect(writes(s)).toHaveLength(1)
  })

  it.each<[string, RefusalType, string, Now, RegExp | null]>([
    [FIRST, 'visit-cancellation-unsettled', '取消の結果待ちのまま', scenes['取消の結果待ち（不明）'].now({}), NOT_ENTER_VISIT],
    [FIRST, 'visit-cancellation-unsettled', 'レセコンの受付が取消済み', known['レセコンの受付が取消済み（取消の送信の結果）'], null],
    [FIRST, 'patient-link-changed', '患者番号の対応が変わったまま', scenes['患者番号の対応が変わった'].now({}), NOT_ENTER_MIXUP],
    [FIRST, 'patient-link-changed', '対応が元に戻った', known['未送信'], null],
    [FIRST, 'already-submitted', '別の職員の送信が不明', { md: { status: 'unknown', submissionId: 's-md-1', lastAttempt: attempt('unknown') } }, NOT_ENTER],
    [FIRST, 'already-submitted', '別の職員の送信が受理', known['受理'], null],
    [RETRY, 'submission-in-progress', 'まだ送信中', { md: { status: 'sending', submissionId: 's-md-1' } }, NOT_ENTER],
    [RETRY, 'submission-in-progress', 'また拒否された', known['拒否'], null],
    [RETRY, 'already-accepted', '受理', known['受理'], null],
  ])('%s が 409 %s で断られ、読み直しも失敗 → 読み直せて「%s」と分かった：台帳の状態に替わる。その後にまた失敗したときは、読めた台帳の状態で決まる（断られたときの注意を持ち越さない）', async (name, type, _next, next, caution) => {
    const s = await sendRefused(name, type)
    expectRefusedHeld(type)
    await reloadOk(s, next)
    expect(norm(section())).not.toContain('状態を読めません')
    if (caution === null) expect(page()).not.toMatch(ANY_CAUTION)
    await reloadFailing(s)
    if (caution === null) expectNothingHeld('読めた後の失敗')
    else expectHeld(caution, '読めた後の失敗')
    expect(writes(s)).toHaveLength(1)
  })

  // ZERO から送ったものではない中途データのことは、台帳を読めても分からない。
  // 読めた後にまた失敗したときも注意を残すこと（画面の設計 #1330 のコメント 3節）は、ここでは確かめていない。実装の PR で足す。
  it('最初の送信が 409 receipt-medical-data-exists で断られ、読み直しも失敗 → 読み直せた：台帳の状態に替わり、レセコンに既にあることの知らせは消えない', async () => {
    const s = await sendRefused(FIRST, 'receipt-medical-data-exists')
    expectRefusedHeld('receipt-medical-data-exists')
    await reloadOk(s)
    expect(within(section()!).getByText('未送信')).toBeTruthy()
    expect(norm(section())).not.toContain('状態を読めません')
    expect(norm(section())).toMatch(/既にあります|手で入れないで/)
  })

  it.each(refusedOnce)('%s が 409 %s で断られて注意が残っている間に、読み直した受付が別の患者のものだったら、何も残さない。続けて失敗しても戻さない（HZ-106）', async (name, type) => {
    const s = await sendRefused(name, type)
    expectRefusedHeld(type)
    s.fail = null
    s.visits['e-1'].patientId = 'p-2'
    await reload()
    await waitFor(() => expect(page()).toContain('この受付は、開いている患者のものではありません。'))
    expectNothingHeld()
    await reloadFailing(s)
    expectNothingHeld('続けて失敗')
  })

  it.each(refusedOnce.flatMap(([name, type]) => [[name, type, '別の患者の受付', /試験\s花子/, '内科'] as const, [name, type, '同じ患者の、同じ日の別の受付', /架空\s太郎/, '皮膚科'] as const]))(
    '%s が 409 %s で断られて注意が残っている間に、受付一覧から%sを開いたら、注意も断られた理由も持ち越さない（最初の読みが失敗しても、読めた後の失敗でも。HZ-106）',
    async (name, type, _to, person, department) => {
      const s = await sendRefused(name, type, '500', { others: { 'e-2': { md: sentMd }, 'e-3': { md: sentMd } } })
      expectRefusedHeld(type)
      await openFromList(person, department)
      await waitFor(() => expect(screen.getByRole('heading', { name: /^会計連携/ })).toBeTruthy())
      await readFailed()
      expectNothingHeld('最初の読みの失敗')
      s.fail = null
      await reload()
      await waitFor(() => expect(section()).not.toBeNull())
      await contentsRead()
      expect(within(section()!).getByText('受理')).toBeTruthy()
      expect(page()).not.toMatch(ANY_CAUTION)
      expect(page()).not.toMatch(/送っていません|既にあります/)
      await reloadFailing(s)
      expectNothingHeld('受理と読めた後の失敗')
    },
  )

  it.each(refusedOnce)('%s が 409 %s で断られた後の読み直しが、別の患者の受付を開いた後に遅れて失敗しても、その画面に注意も失敗も出さない（HZ-106）', async (name, type) => {
    const s = await sendRefused(name, type, '500', { others: { 'e-3': { md: sentMd } } })
    expectRefusedHeld(type)
    const gate = held<void>()
    s.gate = gate.promise
    const reads = s.ledgerReads
    await reload()
    await waitFor(() => expect(s.ledgerReads).toBe(reads + 1))
    s.gate = null
    s.fail = null
    await openFromList(/試験\s花子/, '内科')
    await waitFor(() => expect(norm(section())).toContain('受理'))
    await contentsRead()
    gate.release()
    await settle()
    expect(norm(section())).toContain('受理')
    expect(page()).not.toMatch(ANY_CAUTION)
    expect(page()).not.toMatch(READ_FAILED)
  })

  it.each<[string, string]>([
    [FIRST, 'contents-changed'],
    [FIRST, 'lab-claim-code-missing'],
    [FIRST, 'medical-data-empty'],
    [RETRY, 'source-changed-since-submission'],
  ])('【広げすぎの防止】【回帰】%s が、「入れないで」に当たらない 409 %s で断られ、読み直しも失敗：「入れないで」を残さない。前に読んだ状態・表・操作も出さない', async (name, type) => {
    const s = await sendRefused(name, type)
    for (const at of ['断られた直後', '続けて失敗']) {
      expect(page(), at).not.toMatch(ANY_CAUTION)
      expect(page(), at).not.toMatch(REFUSED_CLAIM)
      expect(screen.queryByRole('table'), at).toBeNull()
      for (const n of [...OPERATIONS, SENT_CHECK]) expect(button(n), `${at}：［${n}］が出ている`).toBeNull()
      if (at === '断られた直後') await reloadFailing(s, '通信の失敗')
    }
    expect(writes(s)).toHaveLength(1)
  })

  it('「入れないで」に当たらない 409（contents-changed）で断られ、読み直しも失敗したときも、フォーカスは body に落ちない（UI-7-6）', async () => {
    await sendRefused(FIRST, 'contents-changed')
    await focusUsable()
  })
})

describe('#1330 の申し送り：読み直しの失敗の順番', () => {
  it.each<[string, () => Reply, Failure]>([
    ['200（照会しても不明のまま）', () => json({ ...sentMd, deletion: 'unknown', serverNow }), '500'],
    ['200（サーバーでは削除済みに変わった）', () => json({ ...sentMd, deletion: 'deleted', serverNow }), '通信の失敗'],
    ['409 inquiry-not-needed', () => problem(409, 'inquiry-not-needed'), '500'],
  ])('【回帰】［削除を照会する］が %s で、続く読み直しが失敗しても、「手で直したり入れたりしないで」が残る。照会は削除の送信に1件だけ（HZ-107。PR #1331 の臨床安全 R2）', async (_name, reply, how) => {
    const s = serve({ md: { ...sentMd, deletion: 'unknown' } })
    s.replies.push({ on: '/inquiries', reply })
    await openBilling()
    await waitFor(() => expect(button(INQUIRE_DELETION)).toHaveProperty('disabled', false))
    s.fail = how
    fireEvent.click(button(INQUIRE_DELETION)!)
    fireEvent.click(button(INQUIRE_DELETION)!)
    await readFailed()
    expectHeld(NOT_FIX)
    await waitFor(() => expect(section()!.contains(document.activeElement)).toBe(true))
    expect(s.sent.map((x) => x.url)).toEqual(['/api/billing-submissions/s-del-1/inquiries'])
    expect(s.sent[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1' })
  })

  it.each([
    ['窓を開いて結果が分からなくなった後に、読み直せなくなった', true],
    ['送っている間に読み直せなくなり、答えも届かなかった', false],
  ])('送信の結果が分からず台帳も読めない状態（%s）から［状態を読み直す］で読めても、窓は自分から開かない。節の［送られたか確かめる］が残り、同じ鍵で確かめ直せる（UI-5-11。PR #1331 の画面 P2）', async (_name, unknownFirst) => {
    const op = sending['最初の送信（未送信）']
    const s = serve(op.now)
    await openBilling()
    const fail = await settlementThenFail(s)
    await press(op.open)
    const answer = held<Reply>()
    s.replies.push({ on: '/', reply: () => answer.promise })
    await pressIn(op.run)
    await waitFor(() => expect(writes(s)).toHaveLength(1))
    if (unknownFirst) {
      answer.release('応答なし')
      await waitFor(() => expect(within(dialog()!).getByRole('button', { name: SENT_CHECK })).toHaveProperty('disabled', false))
      await fail()
    } else {
      await fail()
      await settle()
      answer.release('応答なし')
    }
    await waitFor(() => expect(dialog()).toBeNull())
    await waitFor(() => expect(button(SENT_CHECK)).not.toBeNull())

    // 台帳は送る前のまま（まだ答えが載っていない）
    s.fail = null
    await reload()
    await waitFor(() => expect(page()).not.toMatch(READ_FAILED))
    await settle()
    expect(dialog(), '読み直しただけで窓が開いた').toBeNull()
    await contentsRead()
    expect(within(section()!).getByRole('button', { name: SENT_CHECK })).toBeTruthy()
    expect(norm(section())).not.toContain('未送信')
    await focusUsable()
    s.replies.push({
      on: '/',
      reply: () => {
        s.visits['e-1'].md = sentMd
        return json({ ...sentMd, serverNow })
      },
    })
    await press(SENT_CHECK)
    await waitFor(() => expect(within(section()!).getByText('受理')).toBeTruthy())
    expect(writes(s)).toHaveLength(2)
    expect(writes(s)[1]).toEqual(writes(s)[0])
  })
})

describe('#1330 追加の受入条件：窓を開いている間に会計の結果の照会が終わっても、フォーカスは窓の後ろへ移らない（UI-7-6。PR #1331 の画面 P1）', () => {
  const answers: Record<string, () => Reply> = {
    照会できた: inquired,
    '409 receipt-visit-cancelled': () => problem(409, 'receipt-visit-cancelled'),
    '503': () => html(503),
    応答が届かない: () => '応答なし',
  }
  it.each([
    ...Object.keys(answers).map((answer) => ['拒否の後の送り直し', answer] as const),
    ...['最初の送信（未送信）', '中途データを削除する', 'レセコンで直した', '削除を送り直す（前の削除は届かなかった）'].map((op) => [op, '照会できた'] as const),
  ])('確かめの窓（%s）を開いている間に、照会の答え（%s）が届く：窓は開いたままで、フォーカスは窓の中。［やめる］で閉じると、窓を開いたボタンに戻る', async (name, how) => {
    const op = sending[name]
    const s = serve(op.now)
    await openBilling()
    const answer = held<Reply>()
    s.replies.push({ on: '/settlement-inquiries', reply: () => answer.promise })
    await press(SETTLEMENT)
    await press(op.open)
    await screen.findByRole('dialog')
    // 職員が、窓の中の［やめる］へ移っている
    within(dialog()!).getByRole('button', { name: 'やめる' }).focus()
    answer.release(answers[how]())
    await waitFor(() => expect(button(SETTLEMENT)).toHaveProperty('disabled', false))
    await settle()
    expect(dialog()).not.toBeNull()
    expect(dialog()!.contains(document.activeElement), `窓の外にフォーカスがある：${norm(document.activeElement)}`).toBe(true)
    // 窓の後ろのボタンを Enter で動かしてしまわない
    expect(s.sent).toHaveLength(1)

    await pressIn('やめる')
    await waitFor(() => expect(dialog()).toBeNull())
    await settle()
    expect(document.activeElement).toBe(button(op.open))
    expect(s.sent).toHaveLength(1)
  })

  it('送信の結果が分からない窓（同じ鍵の確かめ直しだけが出ている）でも、フォーカスは窓の後ろへ移らない', async () => {
    const op = sending['最初の送信（未送信）']
    const s = serve(op.now)
    await openBilling()
    const answer = held<Reply>()
    s.replies.push({ on: '/settlement-inquiries', reply: () => answer.promise })
    await press(SETTLEMENT)
    await press(op.open)
    await pressIn(op.run)
    await waitFor(() => expect(within(dialog()!).getByRole('button', { name: SENT_CHECK })).toHaveProperty('disabled', false))
    within(dialog()!).getByRole('button', { name: SENT_CHECK }).focus()
    answer.release(inquired())
    await waitFor(() => expect(button(SETTLEMENT)).toHaveProperty('disabled', false))
    await settle()
    expect(dialog()!.contains(document.activeElement), `窓の外にフォーカスがある：${norm(document.activeElement)}`).toBe(true)
  })

  it('【回帰】窓を開いていなければ、照会の後のフォーカスは今までどおり［会計の結果を照会する］に置く', async () => {
    const s = serve({ md: {} })
    s.replies.push({ on: '/settlement-inquiries', reply: inquired })
    await openBilling()
    await press(SETTLEMENT)
    if (document.activeElement instanceof HTMLElement) document.activeElement.blur()
    await waitFor(() => expect(s.sent).toHaveLength(1))
    await waitFor(() => expect(document.activeElement).toBe(button(SETTLEMENT)))
  })
})

describe('#1330 の申し送り：注意を残さない受付でも、読み直しの失敗でフォーカスを body に落とさない（UI-7-6。PR #1331 の画面 P3・動作確認 P1）', () => {
  it.each<[string, Failure]>([
    ['未送信', '500'],
    ['未送信', '通信の失敗'],
    ['受理', '500'],
    ['受理', '404'],
    ['拒否', '403'],
  ])('%s（読み直しの失敗：%s）：続けて失敗しても、読み直せても、フォーカスは body に落ちない', async (state, how) => {
    const s = serve(known[state])
    await openBilling()
    await reloadFailing(s, how)
    await focusUsable('1回目の失敗')
    await reloadFailing(s, how)
    await focusUsable('2回目の失敗')
    await reloadOk(s)
    await focusUsable('読み直せた後')
  })

  it('読み直した受付が別の患者のものだったときも、フォーカスは body に落ちない', async () => {
    const s = serve({ md: sentMd })
    await openBilling()
    s.visits['e-1'].patientId = 'p-2'
    await reload()
    await waitFor(() => expect(page()).toContain('この受付は、開いている患者のものではありません。'))
    await focusUsable()
    expectNothingHeld()
  })

  it.each(['最初の送信（未送信）', '中途データを削除する'])('確かめの窓（%s）を開いている間に読み直しが失敗して窓が閉じたときも、フォーカスは body に落ちない。何も送らない', async (name) => {
    const s = serve(sending[name].now)
    await openBilling()
    const fail = await settlementThenFail(s)
    await press(sending[name].open)
    await screen.findByRole('dialog')
    await fail()
    expect(dialog()).toBeNull()
    await focusUsable()
    expect(writes(s)).toEqual([])
  })

  it('【広げすぎの防止】【回帰】待つ間に職員が別のところへ移したフォーカスは奪わない', async () => {
    const s = serve({ md: {} })
    await openBilling()
    const gate = held<void>()
    s.gate = gate.promise
    s.fail = '500'
    await reload()
    const elsewhere = within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' })
    elsewhere.focus()
    gate.release()
    await readFailed()
    await settle()
    expect(document.activeElement).toBe(elsewhere)
  })
})

describe('#1330 順番を入れ替えても：台帳を読めない間、注意は「最後に読めたときに出ていた」か「送った結果をまだ読めていない」か「注意の要る理由で断られた」ときだけ、必ず残る（HZ-107・HZ-106）', () => {
  it.each([1330, 13300, 107, 106])('種 %i', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(items: readonly T[]): T => items[Math.floor(random() * items.length)]
    const s = serve({ md: {} })
    const steps: string[] = []
    /** 読めない間に残すはずの注意。なければ null。 */
    let caution: RegExp | null = null
    /** 断られた後、まだ台帳を読めていないときの 409 の種類。 */
    let refused: RefusalType | null = null
    let shown = true
    let sendable = true
    const done = new Set<string>()
    await openBilling()
    const at = () => `種 ${seed}：${steps.join(' → ')}`
    const kinds = ['読めて取消の結果待ち', '読めて患者番号の対応が変わった', '読めて中途データが不明', '読めて注意なし', '読み直しの失敗', '送っている間の失敗の後に200', '409で断られて読み直しも失敗', '別の患者の受付が返る'] as const
    const sends: readonly string[] = ['送っている間の失敗の後に200', '409で断られて読み直しも失敗']
    // どの操作も選ばれるまで続ける（選ばれない操作があるまま通らないように、最後にも数える）
    for (let i = 0; i < 60 && (i < 16 || done.size < kinds.length); i++) {
      // まだ選ばれていない操作を、半分の割合で優先する。送信は「未送信」を読めた直後にしかできないので、できないときは先に「未送信」を読む
      const rest = kinds.filter((k) => !done.has(k))
      const wanted = rest.length > 0 && random() < 0.5 ? pick(rest) : pick(kinds)
      const prepare: boolean = sends.includes(wanted) && !sendable
      const kind: (typeof kinds)[number] = prepare ? '読めて注意なし' : wanted
      const how = pick(failures)
      s.visits['e-1'].patientId = 'p-1'
      sendable = false
      if (kind.startsWith('読めて')) {
        const state = pick(Object.keys(absent))
        const name: string = prepare ? '未送信' : pick(Object.keys(known))
        const [next, expected]: [Now, RegExp | null] =
          kind === '読めて取消の結果待ち'
            ? [scenes[pick(['取消の結果待ち（不明）', '取消の結果待ち（取消を送信中）'] as const)].now(absent[state]), NOT_ENTER_VISIT]
            : kind === '読めて患者番号の対応が変わった'
              ? [scenes['患者番号の対応が変わった'].now(absent[state]), NOT_ENTER_MIXUP]
              : kind === '読めて中途データが不明'
                ? [{ md: { status: 'unknown', submissionId: 's-md-1', lastAttempt: attempt('unknown') } }, NOT_ENTER]
                : [known[name], null]
        steps.push(kind === '読めて中途データが不明' ? kind : `${kind}（${kind === '読めて注意なし' ? name : state}）`)
        await reloadOk(s, next)
        caution = expected
        refused = null
        sendable = kind === '読めて注意なし' && name === '未送信'
        shown = true
      } else if (kind === '別の患者の受付が返る') {
        steps.push(kind)
        s.fail = null
        s.visits['e-1'].patientId = 'p-2'
        await reload()
        await waitFor(() => expect(page(), at()).toContain('この受付は、開いている患者のものではありません。'))
        caution = null
        refused = null
        shown = false
      } else if (kind === '読み直しの失敗') {
        steps.push(`${kind}（${how}）`)
        await reloadFailing(s, how)
        shown = false
      } else if (kind === '409で断られて読み直しも失敗') {
        // receipt-medical-data-exists は、読み直せた後もまた失敗したら残す（画面の設計 #1330 のコメント 3節）ので、「読めた台帳で決まる」この並びには入れない
        const type = pick(['visit-cancellation-unsettled', 'patient-link-changed', 'already-submitted'] as const)
        steps.push(`${kind}（${type}・${how}）`)
        await refuse(s, sending[FIRST], type, how)
        refused = type
        shown = false
      } else {
        steps.push(`${kind}（${how}）`)
        const op = sending['最初の送信（未送信）']
        const count = writes(s).length
        const fail = await settlementThenFail(s, how)
        await press(op.open)
        const answer = held<Reply>()
        s.replies.push({ on: '/', reply: () => answer.promise })
        await pressIn(op.run)
        await waitFor(() => expect(writes(s)).toHaveLength(count + 1))
        await fail()
        expect(dialog(), `${at()}：送っている間の窓が消えた`).not.toBeNull()
        answer.release(json({ status: 'unknown', submissionId: 's-md-1', serverNow }))
        await waitFor(() => expect(dialog(), at()).toBeNull())
        caution = NOT_ENTER
        refused = null
        shown = false
      }
      done.add(kind)
      if (shown) {
        expect(norm(section()), at()).not.toContain('状態を読めません')
        if (caution === null) expect(page(), at()).not.toMatch(ANY_CAUTION)
      } else if (refused !== null) expectRefusedHeld(refused, at())
      else if (caution === null) expectNothingHeld(at())
      else expectHeld(caution, at())
    }
    expect([...done].sort(), at()).toEqual([...kinds].sort())
  })
})

/** 種を固定した乱数（依存部品を足さない）。 */
function mulberry32(seed: number): () => number {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}
