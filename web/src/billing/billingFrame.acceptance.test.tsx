// #822（段2-4 会計連携を器に載せ替える。リスクA：患者を見分ける表示＝会計連携・レセコンの受付・確かめの窓の患者の置き方と、会計に進める操作）の
// 実装前の受入テスト。テスト担当が実装より先に、実装者とは独立に書いた。
// 照らしたもの：#822 の受入条件と【画面の設計】のコメント（2〜6節・8節の「担当 qa」の行）と【画面の設計】追記（会計済み・符号14 の扱い）・追記2（ほかの拒否の扱い）、docs/specs/billing-link-m3-ui.md 3・4・14節、ui-guidelines.md（UI-5・6・7-6）、
// visual-design.md（VD-5-9）、PR #1067 の申し送り。
// 試験の名前の頭の【回帰】は、載せ替えの前から通る試験（振る舞いを変えない約束の確かめ）。頭に付いていないものは、実装がないと落ちる。
// 見えるか・重なるか・送っても残るかは jsdom では測れないので、web/e2e/billing-frame.e2e.ts に置いた。
// 節は番号でなく見出しの語で探し、文は空白を除いて要の所だけ照らす。#1309（中途データの状態の判定と送り方の直し）が先に入っても、後に入っても壊れないようにするため。
// 偽のサーバーの応答の項目と符号は、サーバーが返す本物のものにそろえる。架空の患者・薬・検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Json = Record<string, unknown>
type Person = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female'; encounterId: string }

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerkStaff = { staffId: 'c-1', displayName: '架空 医事' }
// 取り違えやすい組：同じ読みで、氏名の1字と生年月日が違う2人（太郎・太朗）と、別の読みの1人。
const taro: Person = { patientId: 'p-1', patientNumber: '1234', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', encounterId: 'e-1' }
const taro2: Person = { patientId: 'p-2', patientNumber: '5679', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male', encounterId: 'e-2' }
const hanako: Person = { patientId: 'p-3', patientNumber: '3456', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female', encounterId: 'e-3' }
const people = [taro, taro2, hanako]
/** 画面に出す患者IDの形（7桁）。 */
const no7 = (p: Person) => p.patientNumber.padStart(7, '0')

const today = '2026-12-18'
const serverNow = '2026-12-18T05:55:00Z' // 14:55（Asia/Tokyo）
const acceptedToday = '2026-12-18T00:31:00Z' // 09:31（Asia/Tokyo）

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)
/** null を返すと、既定の応答（その時点のサーバーの値）になる。 */
type Reply = () => Response | null | Promise<Response | null>
/** 応答が届かない（結果が分からない）。 */
const lost: Reply = () => Promise.reject(new TypeError('Failed to fetch'))
/** 試験が放すまで返さない応答。 */
function held() {
  let release: (r: Response | null) => void = () => undefined
  const wait = new Promise<Response | null>((r) => (release = r))
  return { reply: (() => wait) as Reply, release: (r: Response | null = null) => release(r) }
}

const permissions = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate']
const clerk: Session = { userId: 'dev-clerk', displayName: '架空 医事', roles: ['clerk'], permissions, idleTimeoutSeconds: 600, environment: null }
const admin: Session = { ...clerk, userId: 'dev-admin', roles: ['admin'], permissions: ['settings.read', 'settings.update'] }

const detailOf = (p: Person) => {
  const { encounterId: _encounterId, ...identity } = p
  return {
    ...identity,
    hasSameKana: p !== hanako,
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
  }
}

// ---- 偽のサーバー ----

type Scene = {
  acceptedAt?: string
  encounterStatus?: string
  linked?: boolean
  visit?: Json
  md?: Json
  /** 中途データを1回でも送った後に読む状態（md に重ねる）。 */
  mdAfter?: Json
  drugs?: unknown[]
  labs?: unknown[]
  blockers?: Json[]
  settlement?: Json
  rows?: () => Json[]
  /** 口ごとの応答の差し替え（呼ぶたびに先頭から使う。なくなれば既定の応答）。鍵は「メソッド 口の名前」。 */
  replies?: Record<string, Reply[]>
}

const visitAttempt = { submissionId: 's-visit-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T01:50:00Z', finishedAt: '2026-12-18T01:51:00Z', outcome: 'accepted', errorCode: null, unknownCause: null }
const visitNotSent = { status: 'not_submitted', linked: false, submissionId: null, lastAttempt: null, externalVisitRef: null }
const visitUnknown = { status: 'unknown', needsInquiry: true, linked: false, externalVisitRef: null, unknownCause: 'timeout', lastAttempt: { ...visitAttempt, outcome: 'unknown', unknownCause: 'timeout' } }
const yen = (n: number) => ({ obtained: true, yen: n })
const found: Json = {
  state: 'found',
  inquiryId: 'i-1',
  inquiredAt: '2026-12-18T05:40:00Z',
  inquiredBy: clerkStaff,
  cause: null,
  candidateCount: null,
  invoices: [{ invoiceNumber: '0012345', groupInvoiceNumber: null, billed: yen(1250), paid: yen(0), unpaid: { obtained: false, yen: null } }],
  confirmation: null,
  allowedActions: ['inquire', 'confirm'],
}
const noSettlement: Json = { state: 'none', inquiryId: null, inquiredAt: null, inquiredBy: null, cause: null, candidateCount: null, invoices: [], confirmation: null, allowedActions: ['inquire'] }

function scene(o: Scene = {}) {
  const calls: { method: string; url: string; body: Json | null }[] = []
  let sentMd = false
  let previews = 0
  const state: Json = {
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
    ...o.visit,
  }
  const md = (): Json => ({
    status: 'not_submitted',
    previousAttemptNotDelivered: false,
    needsInquiry: false,
    submissionId: null,
    lastAttempt: null,
    warningCode: null,
    partialRegistered: [],
    awaitingBillingMark: 'not_tried',
    deletion: null,
    resendRequired: null,
    cancelledDiseaseCount: 0,
    serverNow,
    ...o.md,
    ...(sentMd ? o.mdAfter : {}),
  })
  const department = { id: 'dep-1', code: '01', name: '内科' }
  const status = o.encounterStatus ?? 'awaiting_billing'
  const personOf = (encounterId: string) => people.find((p) => p.encounterId === encounterId) ?? taro
  const scripted = async (key: string): Promise<Response | null> => {
    const next = o.replies?.[key]?.shift()
    return next === undefined ? null : next()
  }
  /** 会計済みを受け付けた後は、受付も会計の結果も会計済みとして読める。 */
  let settledByUs = false
  const settlement = (): Json => {
    const now = o.settlement ?? noSettlement
    return settledByUs ? { ...now, confirmation: { confirmedAt: serverNow, confirmedBy: clerkStaff, mode: 'manual' }, allowedActions: [] } : now
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      calls.push({ method, url, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/billing/settings') return (await scripted('GET settings')) ?? json({ receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 })
      if (url === '/api/settings/billing_link.receipt_visit_owner') return (await scripted('PUT settings')) ?? json({})
      if (url.startsWith('/api/billing/receipt-visits?')) {
        const date = new URL(url, 'http://localhost').searchParams.get('date')
        return (await scripted('GET receipt-visits')) ?? json({ date, items: (o.rows?.() ?? []).map((r) => ({ ...r, serviceDate: date })) })
      }
      if (url === '/api/encounters') {
        const row = { ...taro, hasSameKana: true, hasActiveIdentityLink: false, status: 'awaiting_billing', acceptedAt: acceptedToday, department, attendingPhysician: doctor, visitKind: 'first', billing: { ...state, medicalData: md() } }
        return json({ serviceDate: today, serverNow, items: [row] })
      }
      const enc = /^\/api\/encounters\/([^/]+)$/.exec(url)
      if (enc !== null) return json({ encounterId: enc[1], patientId: personOf(enc[1]!).patientId, serviceDate: today, acceptedAt: o.acceptedAt ?? acceptedToday, department, attendingPhysician: doctor, visitKind: 'first', status: settledByUs ? 'settled' : status })
      const sub = /^\/api\/encounters\/([^/]+)\/([^?]+)/.exec(url)
      if (sub !== null) {
        const p = personOf(sub[1]!)
        const reply = await scripted(`${method} ${sub[2]}`)
        if (method === 'POST' && sub[2]!.startsWith('medical-data')) sentMd = true
        if (reply !== null) return reply
        if (sub[2] === 'billing-submissions' && method === 'GET') {
          return json({
            state,
            attempts: state.lastAttempt === null ? [] : [state.lastAttempt],
            mode: state.mode,
            visitLink: state.linked === true ? { externalVisitRef: 'V-0001', owner: 'zero', linkedAt: '2026-12-18T01:51:00Z', linkedBy: clerkStaff } : null,
            medicalData: md(),
            medicalDataDeletion: md().deletion === null ? null : { submissionId: 's-del-1', status: md().deletion },
          })
        }
        if (sub[2] === 'medical-data-preview') {
          previews++
          const blockers = o.blockers ?? []
          return json({
            patientId: p.patientId,
            encounterId: p.encounterId,
            externalPatientNumber: 'RS0001',
            contentsVersion: blockers.length === 0 ? `cv-${previews}` : null,
            drugs: o.drugs ?? [],
            diseases: [],
            labs: o.labs ?? [{ versionId: 'lv-1', testName: '架空HbA1c', destination: 'outside' }],
            nutrition: [],
            labsNotSent: [{ labOrderId: 'lo-7', orderedOn: '2026-11-19', orderedBy: 'd-1', orderedByName: '架空 一郎', testNames: ['架空HbA1c前回'] }],
            nutritionRequestsAwaitingRecord: 0,
            blockers,
          })
        }
        if (sub[2] === 'settlement') return json({ settlement: settlement() })
        if (sub[2] === 'settlement-inquiries') return json({ settlement: settlement() }, 201)
        if (sub[2] === 'settlement-confirmations') {
          settledByUs = true
          return json({ status: 'settled', confirmation: { confirmedAt: serverNow, confirmedBy: clerkStaff, mode: 'manual' } })
        }
        if (method === 'POST') return json({ ...md(), ...o.mdAfter })
      }
      if (/^\/api\/billing-submissions\/[^/]+\/inquiries$/.test(url)) return (await scripted('POST inquiries')) ?? json(state)
      // 同じ世代の送り直し（中途データの拒否・届かなかったの後）。台本のある試験だけが使う
      if (/^\/api\/billing-submissions\/[^/]+\/resends$/.test(url)) return (await scripted('POST resends')) ?? new Response('', { status: 404 })
      if (/^\/api\/patients\/[^/]+\/receipt-system-link$/.test(url)) {
        const reply = await scripted(`${method} receipt-system-link`)
        if (reply !== null) return reply
        if (o.linked === false && method === 'GET') return json(null)
        return json({ externalPatientNumber: 'RS0001', linkedAt: '2026-12-01T00:00:00Z', linkedBy: clerkStaff, verification: 'not_verified' })
      }
      if (url === '/api/reception/options') return json({ departments: [department], physicians: [doctor] })
      if (/^\/api\/patients\/[^/]+\/appointments$/.test(url)) return json({ serverToday: today, items: [] })
      const pat = /^\/api\/patients\/([^/?]+)(\?.*)?$/.exec(url)
      if (pat !== null) return json(detailOf(people.find((p) => p.patientId === pat[1]) ?? taro))
      return new Response('', { status: 404 })
    }),
  )
  return { calls, posts: () => calls.filter((c) => c.method === 'POST') }
}

function renderAs(session: Session) {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}
const nav = () => within(screen.getByRole('navigation', { name: '業務の行き先' }))

/** 受付一覧から、架空 太郎の会計連携を開く。中途データの節を返す。 */
async function openBilling() {
  renderAs(clerk)
  fireEvent.click(nav().getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空\s太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  return screen.findByRole('region', { name: /中途データ/ })
}

/** 空白を除いた文（強調・改行・段の分け方が違っても同じになる）。 */
const flat = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, '')
const kana = (p: Person) => p.nameKana.replace(/\s+/g, '')
const ready = async (name: string | RegExp) => {
  await waitFor(() => expect(screen.getByRole('button', { name })).toHaveProperty('disabled', false))
  return screen.getByRole('button', { name })
}
/** 会計連携の見出しの行（通し試験も使う名前。画面の設計7節で残すと決めた）。 */
const header = () => document.querySelector('.exam-header') as HTMLElement
/** ボタンの形（共通部品の Button のクラス名。CSS モジュールの名前に元の名前が入る）。 */
const shapeOf = (b: Element) => (['primary', 'heavy', 'normal'] as const).find((v) => b.className.split(/\s+/).some((c) => c.replace(/^_|_[^_]+(_\d+)?$/g, '') === v)) ?? 'なし'

/** フォーカスが、見えなくなった所や押せないボタンでなく、画面の中の次にすることにある（body に落ちていない。UI-7-6）。 */
function expectFocusUsable() {
  const active = document.activeElement
  expect(active).not.toBe(document.body)
  expect(active).not.toBeNull()
  expect(document.body.contains(active)).toBe(true)
  expect(active!.matches(':disabled')).toBe(false)
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(serverNow))
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

// ---------------------------------------------------------------------------
// 送らない検査の枠（4節の動作確認 R4。8節「『受理された後に』の文が、送れる状態でだけ出る」）
// 順番の文を出すのは、次のすべてに当たるときだけ（#822 の【画面の設計】追記と追記2。1は追記2で置き換わった）：
// 1. 中途データが、次のどれか。拒否は、次に送るもので拒否の原因が変わりうるときだけ（受理が来ないのに「受理された後に」と書くと、採った検査を入れないまま待つ。HZ-168）
//    ・未送信・届かなかった・削除の後
//    ・拒否で、分類（rejectionCategory）が auth_failure か other_terminal_in_use（断られた原因が中身ではない）
//    ・拒否で、分類が business_error、送った後に内容が変わっていて、符号が13でない（13＝知らない診療科。新しい世代も同じ診療科コードを送るので、また断られる）
// 2. 止まる理由がない 3. 会計済みでない 4. 「すべてレセコンで入れる」案内（符号14 で、送った後に内容が変わっていないとき。#1309）を出していない
// ---------------------------------------------------------------------------

const ENTER_AFTER = 'この受付で採った検査だけ、中途データが受理された後に、レセコンで入れてください。採ったかどうかは、看護師に確かめてください。'
const ENTER_NOW = 'この受付で採った検査だけ、レセコンで入れてください。採ったかどうかは、看護師に確かめてください。'
const HOLD = 'この受付で採った検査も、まだレセコンに入れないでください。採ったかどうかは、看護師に確かめてください。'
const AFTER = '受理された後に'
const notSentBox = (el: HTMLElement) => flat(within(el).getByRole('group', { name: 'ZERO から送らない検査' }))
const LAB_CODE_MISSING = { code: 'lab-claim-code-missing', lines: [{ labOrderId: 'lo-1', versionId: 'lv-9', orderItemNo: 1, testName: '架空血糖' }] }
const SEND = '中途データを確かめて送る'
const attemptMd = { submissionId: 's-md-1', attemptNumber: 1, mode: 'send', startedAt: '2026-12-18T02:19:00Z', finishedAt: '2026-12-18T02:20:00Z', outcome: 'rejected', errorCode: '14', unknownCause: null }
/** レセコンが内容を断った拒否。13（知らない診療科）・14（知らない医師コード）は模擬のレセコンが中途データに返す値。10 はそのどちらでもない符号の例（模擬は返さない）。 */
const rejectedMd = (errorCode: '10' | '13' | '14'): Json => ({ status: 'rejected', rejectionCategory: 'business_error', submissionId: 's-md-1', lastAttempt: { ...attemptMd, errorCode } })
/** 中身でない原因の拒否。分類と結果の組はサーバー（BillingStatusRules）のもの。模擬のレセコンは中途データでは返さない（符号は来院の送信で返す値に合わせた）。 */
const refusedMd = (category: 'auth_failure' | 'other_terminal_in_use', errorCode: string | null): Json => ({ ...rejectedMd('10'), rejectionCategory: category, lastAttempt: { ...attemptMd, outcome: category, errorCode } })
const RESEND = '中途データを確かめて送り直す'
/** 止まる理由がなく、送る操作を押せる状態（状態・送る操作の名前）。 */
const sendable: [string, Json, string][] = [
  ['未送信', {}, SEND],
  ['届かなかった', { submissionId: 's-md-1', previousAttemptNotDelivered: true, lastAttempt: { ...attemptMd, outcome: 'not_delivered', errorCode: null } }, RESEND],
  ['拒否（他端末使用中）', refusedMd('other_terminal_in_use', '90'), RESEND],
  ['拒否（認証の失敗）', refusedMd('auth_failure', null), RESEND],
  ['削除の後（送り直していない）', { status: 'accepted', submissionId: 's-md-1', deletion: 'deleted', resendRequired: true }, '新しい内容で送り直す'],
]
/** 送った後に内容が変わった受付（次の送り直しは新しい世代になる）。符号ごとに期待が違う。 */
const changedAfterRejection: [string, (errorCode: '10' | '13' | '14') => Scene][] = [
  ['「送った後に変わった」の印がある', (errorCode) => ({ md: rejectedMd(errorCode), visit: { changedAfterSubmission: { parts: ['records'], lastChangedAt: '2026-12-18T05:34:00Z' } } })],
  ['送った病名が取消されている', (errorCode) => ({ md: { ...rejectedMd(errorCode), cancelledDiseaseCount: 1 } })],
]
/** 節の枠と、開いた送る窓の枠の両方が、その文か（窓は開いたままにする）。 */
async function expectBoxes(section: HTMLElement, button: string, text: string) {
  const open = await ready(button)
  expect(notSentBox(section)).toContain(text)
  fireEvent.click(open)
  expect(notSentBox(await screen.findByRole('dialog'))).toContain(text)
}

describe('#822 送らない検査の枠：送れるときだけ「受理された後に」と順番を書く（HZ-107・HZ-168）', () => {
  it.each(sendable)('送れる状態の%sでは、節の枠にも送る窓の枠にも、中途データが受理された後に入れると書く', async (_name, md, button) => {
    scene({ md })
    await expectBoxes(await openBilling(), button, ENTER_AFTER)
  })

  // 送信をすすめない受付で順番の文を出すと、来ない受理を待って入れ忘れる（HZ-168）か、受理させるために送って、手で入れた分と二重になる（HZ-107）
  it.each(sendable)('【回帰】会計済みの受付の%sでは、送れる状態でも、節の枠にも送る窓の枠にも「受理された後に」を出さず、今までの文のままにする', async (_name, md, button) => {
    scene({ md, encounterStatus: 'settled' })
    const section = await openBilling()
    await ready(button)
    expect(flat(section)).toContain('会計済みの受付です。中途データの送信をすすめません')
    expect(flat(document.body)).not.toContain(AFTER)
    await expectBoxes(section, button, ENTER_NOW)
    expect(flat(document.body)).not.toContain(AFTER)
  })

  it('【回帰】医師コードの拒否（符号14）で、送った後に内容が変わっていなければ、節の枠にも送る窓の枠にも「受理された後に」を出さない（すべてレセコンで入れる案内と食い違わせない）', async () => {
    scene({ md: rejectedMd('14') })
    const section = await openBilling()
    await ready(RESEND)
    expect(flat(section)).toContain('下の表「この受付の内容」をすべて、レセコンで入れてください。')
    expect(flat(document.body)).not.toContain(AFTER)
    await expectBoxes(section, RESEND, ENTER_NOW)
    expect(flat(document.body)).not.toContain(AFTER)
  })

  it.each(changedAfterRejection)('医師コードの拒否（符号14）でも、送った後に内容が変わっていれば（%s）、節の枠にも送る窓の枠にも、受理された後に入れると書く', async (_name, sceneOf) => {
    scene(sceneOf('14'))
    const section = await openBilling()
    await ready(RESEND)
    expect(flat(section)).toContain('対応づけが直ってから送り直してください')
    await expectBoxes(section, RESEND, ENTER_AFTER)
  })

  /** 送り直しても同じ拒否が続く見込みの受付：節の枠も送る窓の枠も今の文で、画面のどこにも順番の言葉がない。 */
  async function expectNoOrder(o: Scene, errorCode: string) {
    scene(o)
    const section = await openBilling()
    await ready(RESEND)
    expect(flat(document.body)).not.toContain(AFTER)
    await expectBoxes(section, RESEND, ENTER_NOW)
    expect(flat(screen.getByRole('dialog'))).toContain(`前回の結果：拒否（符号${errorCode}）`)
    expect(flat(document.body)).not.toContain(AFTER)
  }

  it.each<[string, '10' | '13']>([
    ['診療科コードの拒否（符号13）', '13'],
    ['符号13・14 以外の拒否（符号10）', '10'],
  ])('【回帰】%sで、送った後に内容が変わっていなければ、節の枠にも送る窓の枠にも「受理された後に」を出さない（同じ内容の送り直しは、また断られる。HZ-168）', async (_name, errorCode) => {
    await expectNoOrder({ md: rejectedMd(errorCode) }, errorCode)
  })

  // 符号14 とは逆の期待。新しい世代も、結び付けたレセコンの受付の診療科コードを送るので、内容が変わっても同じ拒否になる
  it.each(changedAfterRejection)('【回帰】診療科コードの拒否（符号13）では、送った後に内容が変わっていても（%s）、節の枠にも送る窓の枠にも「受理された後に」を出さない（HZ-168）', async (_name, sceneOf) => {
    await expectNoOrder(sceneOf('13'), '13')
  })

  it.each(changedAfterRejection)('符号13・14 以外の拒否（符号10）で、送った後に内容が変わっていれば（%s）、節の枠にも送る窓の枠にも、受理された後に入れると書く', async (_name, sceneOf) => {
    scene(sceneOf('10'))
    await expectBoxes(await openBilling(), RESEND, ENTER_AFTER)
  })

  it('状態の移り変わり：医師コードの拒否（符号14）の送り直しが「内容が変わった」で断られたら、「受理された後に」のない文から、受理された後に入れる文に替わる（節の枠と送る窓の枠）', async () => {
    const { posts } = scene({ md: rejectedMd('14'), replies: { 'POST resends': [() => problem(409, 'source-changed-since-submission')] } })
    const section = await openBilling()
    await expectBoxes(section, RESEND, ENTER_NOW)
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '中途データを送り直す' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts()).toHaveLength(1)
    await waitFor(() => expect(flat(section)).toContain('対応づけが直ってから送り直してください'))
    await expectBoxes(section, RESEND, ENTER_AFTER)
  })

  // 理由が片付くまで送れず、「受理された後」が来るかも決まっていない。符号と行の形は、サーバーの下見（PlanAsync）が返すもの
  it.each<[string, Json]>([
    ['確定した医師の記録がない', { code: 'no-finalized-record' }],
    ['処方の訂正の途中', { code: 'open-prescription-correction' }],
    ['確定していない処方・検査の指示がある', { code: 'open-order-drafts' }],
    ['確定していない栄養指導の記録がある', { code: 'open-nutrition-record-drafts', lines: { count: 1, authors: [{ staffId: 'n-1', displayName: '架空 栄養士一' }] } }],
    ['医師の対応づけがない', { code: 'physician-link-missing' }],
    ['診療科の対応づけがない', { code: 'department-link-missing' }],
  ])('【回帰】未送信でも、止まる理由が「待つ」だけ（%s）なら「受理された後に」を出さず、今までの文のままにする', async (_name, blocker) => {
    scene({ blockers: [blocker] })
    const section = await openBilling()
    await within(section).findByRole('table')
    expect(flat(section)).toContain('上の理由が片付くと送れます。')
    expect(screen.getByRole('button', { name: SEND })).toHaveProperty('disabled', true)
    expect(notSentBox(section)).toContain(ENTER_NOW)
    expect(flat(document.body)).not.toContain(AFTER)
  })

  const sent = { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' }
  it.each<[string, Json, Json[], string]>([
    ['受理', sent, [], ENTER_NOW],
    ['警告つき受理', { ...sent, status: 'accepted_with_warning', warningCode: 'K2' }, [], ENTER_NOW],
    ['一部だけ登録', { ...sent, status: 'partial', partialRegistered: ['drugs'] }, [], ENTER_NOW],
    ['相違', { ...sent, status: 'conflict' }, [], ENTER_NOW],
    ['削除できず残っている', { ...sent, deletion: 'still_present' }, [], ENTER_NOW],
    ['不明', { status: 'unknown', submissionId: 's-md-1', needsInquiry: true }, [], HOLD],
    ['送信中', { status: 'sending', submissionId: 's-md-1' }, [], HOLD],
    ['削除の結果が不明', { ...sent, deletion: 'unknown' }, [], HOLD],
    // 中途データは送られないので「受理された後」が来ない。順番の文を出すと、採った検査が会計から漏れる（HZ-168）
    ['手で入れるしかない受付（未送信）', {}, [LAB_CODE_MISSING], ENTER_NOW],
    ['手で入れるしかない受付（拒否の後）', rejectedMd('14'), [LAB_CODE_MISSING], ENTER_NOW],
  ])('【回帰】送れない状態の%sでは「受理された後に」を出さず、今までの文のままにする', async (_name, md, blockers, text) => {
    scene({ md, blockers })
    const section = await openBilling()
    await within(section).findByRole('table')
    expect(notSentBox(section)).toContain(text)
    expect(flat(document.body)).not.toContain(AFTER)
  })

  it('状態の移り変わり：送っている間は「まだ入れないで」、受理と分かったら順番の言葉のない「入れてください」に替わる（送る前の文を残さない）', async () => {
    const wait = held()
    // 送信の口は1つ（POST …/medical-data-submissions）だが、名前に頼らず、中途データへの POST をすべて止める
    scene({ mdAfter: { status: 'accepted', submissionId: 's-md-1', awaitingBillingMark: 'marked' }, replies: { 'POST medical-data-submissions': [wait.reply] } })
    const section = await openBilling()
    fireEvent.click(await ready(SEND))
    const dialog = await screen.findByRole('dialog')
    expect(notSentBox(dialog)).toContain(ENTER_AFTER)
    fireEvent.click(within(dialog).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(notSentBox(dialog)).toContain(HOLD))
    expect(notSentBox(dialog)).not.toContain(AFTER)
    wait.release(json({ status: 'accepted' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(notSentBox(section)).toContain(ENTER_NOW))
    expect(flat(document.body)).not.toContain(AFTER)
  })

  it('状態の移り変わり：送れたか分からなくなったら、窓の中でも、窓を閉じた後でも、「受理された後に」を残さず「まだ入れないで」にする', async () => {
    scene({ replies: { 'POST medical-data-submissions': [lost] } })
    const section = await openBilling()
    fireEvent.click(await ready(SEND))
    const dialog = await screen.findByRole('dialog')
    expect(notSentBox(dialog)).toContain(ENTER_AFTER)
    fireEvent.click(within(dialog).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(flat(dialog)).toContain('送れたかどうか確かめられませんでした。'))
    expect(notSentBox(dialog)).toContain(HOLD)
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(notSentBox(section)).toContain(HOLD)
    expect(flat(document.body)).not.toContain(AFTER)
  })

  it('「手で入れないで」の知らせは、対象を「下の表の内容」に絞る（送らない検査まで入れるなと読ませない。PR #1067 の画面 R5）', async () => {
    scene({ mdAfter: { status: 'accepted', submissionId: 's-md-1' }, replies: { 'POST medical-data-submissions': [lost, () => problem(403, 'forbidden')] } })
    const section = await openBilling()
    fireEvent.click(await ready(SEND))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: '中途データを送る' }))
    await waitFor(() => expect(flat(dialog)).toContain('送れたかどうか確かめられませんでした。'))
    fireEvent.click(within(dialog).getByRole('button', { name: '送られたか確かめる' }))
    await waitFor(() => expect(flat(section)).toContain('「受理」「送信中」「不明」なら、下の表の内容を、レセコンに手で入れないでください'))
  })
})

// ---------------------------------------------------------------------------
// 送る内容の表（4節の臨床安全 R1・R3、コード R3）
// ---------------------------------------------------------------------------

const drug = (over: Json): Json => ({
  itemNo: 1,
  prescriptionId: 'rx-1',
  versionId: `rv-${String(over.drugName)}`,
  lineNo: 1,
  drugCode: 'D1',
  claimCode: '990000001',
  mode: 'uniform',
  amount: '2',
  unit: 'tablet',
  unitLabel: '錠',
  per: 'daily',
  timings: null,
  usageCode: 'U1',
  usageName: '朝夕食後',
  timesPerDay: 2,
  durationKind: 'days',
  durationValue: 28,
  conversions: [],
  ...over,
})
const ASK_DOCTOR = '量・用法・日数は、医師に確かめてください。'
const tableRow = (section: HTMLElement, text: string) => {
  const row = within(section)
    .getAllByRole('row')
    .find((r) => flat(r).includes(text))
  if (row === undefined) throw new Error(`表に ${text} の行がありません`)
  return row
}

describe('#822 送る内容の表：量を手で入れる行と、量・換算・院内外注の表示（HZ-111）', () => {
  it('量の出ない処方の行（請求用コードなし・量を変換できない）だけに、量・用法・日数を医師に確かめるよう書く', async () => {
    scene({
      drugs: [drug({ drugName: '架空メトホル錠' })],
      blockers: [
        { code: 'drug-claim-code-missing', lines: [{ prescriptionId: 'rx-9', versionId: 'rv-9', lineNo: 1, drugName: '架空コードなし錠' }] },
        { code: 'dose-not-convertible', lines: [{ prescriptionId: 'rx-8', versionId: 'rv-8', lineNo: 1, drugName: '架空シロップ', reason: 'no-factor' }] },
        LAB_CODE_MISSING,
      ],
    })
    const section = await openBilling()
    await within(section).findByRole('table')
    expect(flat(tableRow(section, '架空コードなし錠'))).toContain(ASK_DOCTOR)
    expect(flat(tableRow(section, '架空シロップ'))).toContain(ASK_DOCTOR)
    // 量の出ている行・検査の行には出さない（どの行を確かめるのかが分からなくなる）
    expect(flat(tableRow(section, '架空メトホル錠'))).not.toContain('医師に確かめて')
    expect(flat(tableRow(section, '架空血糖'))).not.toContain('医師に確かめて')
  })

  it.each([
    ['1日量', { per: 'daily' }, '1日2錠'],
    ['1回量', { per: 'once', amount: '1' }, '1回1錠'],
    ['時点ごとの量', { mode: 'per_timing', amount: null, per: 'once', timings: [{ timing: 'morning', amount: '2' }, { timing: 'evening', amount: '1' }] }, '1回朝2錠・夕1錠'],
    ['1回量から1日量に直した', { conversions: ['daily_from_once'] }, '1回量から1日量に直した'],
    ['成分量から製剤量に直した', { conversions: ['product_from_ingredient'] }, '成分量から製剤量に直した'],
  ])('【回帰】処方の%sを、サーバーが返す本物の符号で読み違えずに出す', async (_name, over, text) => {
    scene({ drugs: [drug({ drugName: '架空メトホル錠', ...(over as Json) })] })
    const section = await openBilling()
    await within(section).findByRole('table')
    const shown = flat(tableRow(section, '架空メトホル錠'))
    expect(shown).toContain(text)
    expect(shown).not.toMatch(/読めません|送る量に直した/)
  })

  it('【回帰】検査の外注・院内を、サーバーが返す本物の符号で出す', async () => {
    scene({ labs: [{ versionId: 'lv-1', testName: '架空HbA1c', destination: 'outside' }, { versionId: 'lv-2', testName: '架空血糖', destination: 'inside' }] })
    const section = await openBilling()
    await within(section).findByRole('table')
    expect(flat(tableRow(section, '架空HbA1c'))).toContain('外注')
    expect(flat(tableRow(section, '架空血糖'))).toContain('院内')
    expect(flat(section)).not.toContain('外注か院内かを読めません')
  })
})

// ---------------------------------------------------------------------------
// 見出しの行と、確かめの窓の患者（2節・3節。HZ-106）
// ---------------------------------------------------------------------------

describe('#822 会計連携の見出しの行：どの患者の、いつの受付か（HZ-106）', () => {
  it.each([
    ['今日の受付', acceptedToday, '2026/12/18 09:31 受付（本日）', true],
    ['前の日の受付', '2026-12-17T00:31:00Z', '2026/12/17 09:31 受付', false],
    // 日付は医療機関の地域（Asia/Tokyo）で数える。世界標準時では 12/17 でも、日本時間では 12/18 0:05
    ['日付をまたいだ直後の今日の受付', '2026-12-17T15:05:00Z', '2026/12/18 00:05 受付（本日）', true],
    ['日付をまたぐ直前の前の日の受付', '2026-12-17T14:55:00Z', '2026/12/17 23:55 受付', false],
  ])('%sは、受付の日付を必ず出し、今日の受付だけ「（本日）」を添える', async (_name, acceptedAt, text, isToday) => {
    scene({ acceptedAt })
    await openBilling()
    const h = flat(header())
    expect(h).toContain(text.replace(/\s+/g, ''))
    expect(h.includes('本日')).toBe(isToday)
    expect(h).toContain(`患者ID${no7(taro)}`)
    expect(h).toContain('架空太郎')
    expect(h).toContain('受付の状態：会計待ち')
  })
})

type WindowCase = { name: string; o: Scene; open: () => Promise<void>; go: string }
const windows: WindowCase[] = [
  {
    name: 'レセコンの患者番号を対応づける',
    o: { linked: false, encounterStatus: 'examination_finished', visit: visitNotSent, blockers: [{ code: 'visit-link-missing', lines: null }] },
    open: async () => {
      const input = await screen.findByLabelText('レセコンの患者番号')
      await waitFor(() => expect(input).toHaveProperty('disabled', false))
      fireEvent.change(input, { target: { value: 'RS0001' } })
      fireEvent.click(await ready('対応づける…'))
    },
    go: '対応づける',
  },
  {
    name: '会計連携に送信する',
    o: { encounterStatus: 'examination_finished', visit: visitNotSent, blockers: [{ code: 'visit-link-missing', lines: null }] },
    open: async () => void fireEvent.click(await ready('送信の内容を確かめる…')),
    go: '送信する',
  },
  { name: '受付を会計済みにする', o: { settlement: found }, open: async () => void fireEvent.click(await ready('会計済みにする…')), go: '会計済みにする' },
]

describe('#822 確かめの窓3つ：共通の患者の部品で、どの患者かを出す（HZ-106。見える位置は通し試験の V-07）', () => {
  it.each(windows)('［$name］の窓は、共通の患者の部品に氏名・患者ID・生年月日と年齢・性別を出し、実行は重い操作の形、［やめる］はその前に普通の形で置く', async ({ name, o, open, go }) => {
    scene(o)
    await openBilling()
    await open()
    const dialog = await screen.findByRole('dialog', { name })
    const who = dialog.querySelectorAll('[data-part="dialog-patient"]')
    expect(who).toHaveLength(1)
    const text = flat(who[0])
    for (const part of ['架空太郎', no7(taro), '1980/01/01', '46歳', '男']) expect(text).toContain(part)
    expect(flat(dialog)).toContain(kana(taro))
    const run = within(dialog).getByRole('button', { name: go })
    const cancel = within(dialog).getByRole('button', { name: 'やめる' })
    expect(shapeOf(run)).toBe('heavy')
    expect(shapeOf(cancel)).toBe('normal')
    expect(cancel.compareDocumentPosition(run) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })

  it.each(windows)('【回帰】［$name］の窓を開いただけ・Esc で閉じただけでは何も送らず、閉じた後のフォーカスは body に落ちない', async ({ name, o, open }) => {
    const s = scene(o)
    await openBilling()
    // 開いたときのフォーカスは描画の後のタイマーで置く。置かれる前に窓を開くと（fireEvent.click はフォーカスを移さない）、
    // 窓が覚える「開く前の場所」が body になり、閉じた後も戻らない。混んだランナーで起きるので、置かれてから開く（#1494）
    await waitFor(expectFocusUsable)
    await open()
    const dialog = await screen.findByRole('dialog', { name })
    fireEvent.keyDown(document.activeElement ?? dialog, { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(s.posts()).toHaveLength(0)
    await waitFor(expectFocusUsable)
  })

  it.each(windows)('【回帰】［$name］の窓は、送っている間に実行を続けて押しても、1回しか送らない', async ({ name, o, open, go }) => {
    const wait = held()
    const s = scene({ ...o, replies: { 'POST receipt-system-link': [wait.reply], 'PUT receipt-system-link': [wait.reply], 'POST billing-submissions': [wait.reply], 'POST settlement-confirmations': [wait.reply] } })
    await openBilling()
    await open()
    const dialog = await screen.findByRole('dialog', { name })
    const run = within(dialog).getByRole('button', { name: go })
    const writes = () => s.calls.filter((c) => c.method !== 'GET')
    fireEvent.click(run)
    fireEvent.click(run)
    await waitFor(() => expect(writes()).toHaveLength(1))
    fireEvent.click(run)
    await act(async () => undefined)
    expect(writes()).toHaveLength(1)
    // 送っている間は、窓を閉じられない（どの患者に何をしているかが消えない）
    fireEvent.keyDown(document.activeElement ?? dialog, { key: 'Escape' })
    expect(screen.getByRole('dialog', { name })).toBeTruthy()
    wait.release(problem(400, 'invalid'))
  })
})

// ---------------------------------------------------------------------------
// 操作の後のフォーカスと知らせ（4節の focusNext、8節。UI-7-6・UI-4-7）
// ---------------------------------------------------------------------------

type FocusCase = {
  name: string
  o: Scene
  /** 操作する前に決めた応答の代わりに、試験が放す応答を置く口。 */
  key: string
  act: () => Promise<void>
  /** null なら、サーバーが受け付けたときの既定の応答。 */
  answer: () => Response | null
  /** 操作の結果として画面に出る文。 */
  shown: string
}
const unsentVisit: Scene = { encounterStatus: 'examination_finished', visit: visitNotSent, blockers: [{ code: 'visit-link-missing', lines: null }] }
const focusCases: FocusCase[] = [
  {
    name: '来院の送信が断られた（409）',
    o: unsentVisit,
    key: 'POST billing-submissions',
    act: async () => {
      fireEvent.click(await ready('送信の内容を確かめる…'))
      fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '送信する' }))
    },
    answer: () => problem(409, 'physician-link-missing'),
    shown: '担当医にレセコンの医師コードが対応づけられていないため、送れません。',
  },
  {
    name: '来院の照会が断られた（409）',
    o: { ...unsentVisit, visit: visitUnknown },
    key: 'POST inquiries',
    act: async () => void fireEvent.click(await ready('照会する')),
    answer: () => problem(409, 'submission-in-progress'),
    shown: '送信中です。状態を読み直しました。',
  },
  {
    name: '会計の結果の照会に失敗した（503）',
    o: { settlement: found },
    key: 'POST settlement-inquiries',
    act: async () => void fireEvent.click(await ready('会計の結果を照会する')),
    answer: () => problem(503, 'unavailable'),
    shown: '照会できませんでした。会計の結果を読み直しました。',
  },
  {
    name: '会計済みにした',
    o: { settlement: found },
    key: 'POST settlement-confirmations',
    act: async () => {
      fireEvent.click(await ready('会計済みにする…'))
      fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '会計済みにする' }))
    },
    answer: () => null,
    shown: '受付を「会計済み」にしました。',
  },
]
/** 結果の後の読み直しが終わり、置き直しのタイマーが動き終わるまで待つ。 */
async function settled() {
  await waitFor(() => expect(document.querySelectorAll('.exam-header')).toHaveLength(1))
  for (let i = 0; i < 5; i++) await act(async () => void (await new Promise((r) => setTimeout(r, 20))))
}

describe('#822 操作の後のフォーカスと知らせ（UI-7-6。知らせが見える位置に出るかは通し試験）', () => {
  it.each(focusCases)('【回帰】$name：知らせが出て、フォーカスは body でも押せないボタンでもない所にある', async ({ o, key, act: run, answer, shown }) => {
    const wait = held()
    scene({ ...o, replies: { [key]: [wait.reply] } })
    await openBilling()
    await run()
    wait.release(answer())
    await waitFor(() => expect(flat(document.body)).toContain(shown.replace(/\s+/g, '')))
    await waitFor(expectFocusUsable)
    await settled()
    expect(flat(document.body)).toContain(shown.replace(/\s+/g, ''))
    expectFocusUsable()
  })

  // 窓は送っている間は閉じられないので、窓のある操作では、応答の後の「読み直しを待つ間」に別の所へ移る。
  it.each(focusCases)('$name：待つ間に職員が［受付一覧に戻る］へ移っていたら、読み直しが終わってもフォーカスを奪わない（Enter で別の操作をさせない）', async ({ o, key, act: run, answer, shown }) => {
    const wait = held()
    const reads = held()
    const replies: Record<string, Reply[]> = { [key]: [wait.reply] }
    scene({ ...o, replies })
    await openBilling()
    await run()
    // ここから後の読み直しを、試験が放すまですべて止める
    replies['GET billing-submissions'] = Array.from({ length: 9 }, () => reads.reply)
    replies['GET settlement'] = Array.from({ length: 9 }, () => reads.reply)
    wait.release(answer())
    await waitFor(() => expect(flat(document.body)).toContain(shown.replace(/\s+/g, '')))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const back = screen.getByRole('button', { name: '受付一覧に戻る' })
    back.focus()
    expect(document.activeElement).toBe(back)
    reads.release()
    await settled()
    expect(document.activeElement).toBe(back)
    expect(back.isConnected).toBe(true)
  })
})

// ---------------------------------------------------------------------------
// L1：レセコンの受付（5節。HZ-001・HZ-108、#787）
// ---------------------------------------------------------------------------

const zeroPatientOf = (p: Person, marks: { hasSameKana?: boolean; hasActiveIdentityLink?: boolean } = {}) => ({
  patientId: p.patientId,
  patientNumber: p.patientNumber,
  name: p.name,
  nameKana: p.nameKana,
  birthDate: p.birthDate,
  hasSameKana: p !== hanako,
  hasActiveIdentityLink: false,
  ...marks,
})
function receiptRow(number: string, time: string, p: Person | null, over: Json = {}): Json {
  return {
    externalVisitRef: `dev-${number}`,
    externalPatientNumber: number,
    serviceDate: today,
    receiptDepartmentCode: '01',
    receiptPhysicianCode: 'D0001',
    visitTime: time,
    receiptIdentity: { nameKana: p?.nameKana ?? 'カクウ　サブロウ', birthDate: p?.birthDate ?? '1985-03-03' },
    receiptDepartment: { code: '01', departmentId: 'dep-1', name: '内科' },
    receiptPhysician: { code: 'D0001', staffId: 'd-1', displayName: '架空 一郎' },
    zeroPatient: p === null ? null : zeroPatientOf(p),
    zeroEncounters: p === null ? null : [],
    identityMatch: p === null ? 'not_comparable' : 'match',
    linkedEncounterId: null,
    linkedToOtherPatient: false,
    ...over,
  }
}
const rs1 = receiptRow('RS0001', '09:02', taro)
const rs2 = receiptRow('RS0002', '09:31', taro2)
const rs3 = receiptRow('RS0003', '09:50', hanako)
const rs9 = receiptRow('RS0009', '09:55', null)
const byNumber: Record<string, Person> = { RS0001: taro, RS0002: taro2, RS0003: hanako }

const RELOAD = '一覧を読み直す'
async function openL1() {
  renderAs(clerk)
  fireEvent.click(await nav().findByRole('button', { name: 'レセコンの受付' }))
  await screen.findByRole('heading', { name: 'レセコンの受付' })
}
const receiptRows = () => screen.queryAllByRole('row').filter((r) => /RS\d{4}/.test(flat(r)))
const rowNumber = (r: Element) => /RS\d{4}/.exec(flat(r))![0]
function rowOf(number: string) {
  const row = receiptRows().find((r) => rowNumber(r) === number)
  if (row === undefined) throw new Error(`行 ${number} がありません`)
  return row
}
const band = () => screen.queryByRole('region', { name: '選んだ行の操作' })
/** 選んでいる行の患者番号（なければ null）。 */
const chosen = () => {
  const s = receiptRows().filter((r) => r.getAttribute('aria-selected') === 'true')
  expect(s.length).toBeLessThanOrEqual(1)
  return s.length === 0 ? null : rowNumber(s[0]!)
}
/** 帯が、選んでいる行のレセコンの受付と ZERO の患者だけを出している。 */
function expectBandMatches() {
  const number = chosen()
  if (number === null) {
    expect(band()).toBeNull()
    return
  }
  const text = flat(band())
  expect(text).toContain(number)
  const p = byNumber[number]
  if (p !== undefined) {
    expect(text).toContain(no7(p))
    expect(text).toContain(p.name.replace(/\s+/g, ''))
  }
  for (const [other, q] of Object.entries(byNumber)) {
    if (other === number) continue
    expect(text).not.toContain(other)
    expect(text).not.toContain(no7(q))
  }
}
const loaded = () => screen.findByText(/時点の内容（レセコンから読んだ時刻）/)

describe('#822 L1 レセコンの受付：選んだ行・帯・開く患者が同じ（HZ-001・HZ-108）', () => {
  it('HZ-001・#787_同じ読みの患者・同一人物の疑いの印を、一覧の行と選んだ行の帯に、取り違えの印（data-mark="identity"）で出す。印のない行には出さない', async () => {
    const marked = { ...rs1, zeroPatient: zeroPatientOf(taro, { hasActiveIdentityLink: true }) }
    scene({ rows: () => [marked, rs3] })
    await openL1()
    await loaded()
    const marksOf = (el: Element | null) => [...(el?.querySelectorAll('[data-mark="identity"]') ?? [])].map((m) => flat(m))
    expect(marksOf(rowOf('RS0001'))).toEqual(['同じ読みの患者あり', '同一人物の疑い'])
    expect(marksOf(rowOf('RS0003'))).toEqual([])
    fireEvent.click(rowOf('RS0001'))
    expect(marksOf(band())).toEqual(['同じ読みの患者あり', '同一人物の疑い'])
    fireEvent.click(rowOf('RS0003'))
    expect(marksOf(band())).toEqual([])
  })

  it('選んだ行の帯に、見分けるのに要る項目（レセコンの受付の時刻・患者番号・カナ・生年月日・診療科と、ZERO の患者ID・氏名）をすべて出す。同じ読みの2人目を選べば2人目のものになる', async () => {
    scene({ rows: () => [rs1, rs2, rs3] })
    await openL1()
    await loaded()
    fireEvent.click(rowOf('RS0002'))
    const text = flat(band())
    for (const part of ['09:31', 'RS0002', kana(taro2), '1975/05/05', '内科', no7(taro2), '架空太朗']) expect(text).toContain(part)
    expectBandMatches()
    const open = within(band()!).getByRole('button', { name: '照らし合わせる' })
    expect(shapeOf(open)).toBe('primary')
  })

  // 主な防御：順番を変えても成り立つか（design-and-verification.md 3.5）。種は固定。落ちたら種と操作の列が出る。
  it.each([822, 1067, 787])('【回帰】行を選ぶ・上下に動く・読み直す（順が変わる・行が消える）・照らし合わせて戻る、をどの順で行っても、帯と開く患者は選んだ行のものだけ（乱数の種 %i）', async (seed) => {
    let x = seed
    const random = (n: number) => {
      x = (x * 1103515245 + 12345) % 2147483648
      return Math.floor((x / 2147483648) * n)
    }
    let rows = [rs1, rs2, rs3, rs9]
    scene({ rows: () => rows })
    await openL1()
    await loaded()
    const log: string[] = []
    const done: Record<string, number> = {}
    const ops = ['選ぶ', '下へ', '上へ', '並びを変えて読み直す', '行を消して読み直す', '開いて戻る']
    const plan = [...ops, ...Array.from({ length: 14 }, () => ops[random(ops.length)]!)]
    try {
      for (const op of plan) {
        log.push(op)
        const now = chosen()
        if (op === '選ぶ' || now === null) {
          const list = receiptRows()
          fireEvent.click(list[random(list.length)]!)
        }
        if (op === '下へ' || op === '上へ') fireEvent.keyDown(rowOf(chosen()!), { key: op === '下へ' ? 'ArrowDown' : 'ArrowUp' })
        if (op === '並びを変えて読み直す' || op === '行を消して読み直す') {
          const before = chosen()!
          rows = op === '並びを変えて読み直す' ? [...[rs1, rs2, rs3, rs9].slice(1 + random(3)), rs1] : [rs1, rs2, rs3, rs9].filter((r) => r.externalPatientNumber !== before)
          const has = rows.some((r) => r.externalPatientNumber === before)
          fireEvent.click(await ready(RELOAD))
          await waitFor(() => expect(receiptRows().map(rowNumber)).toEqual(rows.map((r) => r.externalPatientNumber)))
          await loaded()
          // 選んでいた受付がなくなったら、隣の行を選び直さない
          expect(chosen()).toBe(has ? before : null)
        }
        if (op === '開いて戻る') {
          let target = chosen()!
          if (byNumber[target] === undefined) {
            fireEvent.click(rowOf(receiptRows().map(rowNumber).find((n) => byNumber[n] !== undefined)!))
            target = chosen()!
          }
          const p = byNumber[target]!
          fireEvent.click(within(band()!).getByRole('button', { name: '照らし合わせる' }))
          await screen.findByRole('heading', { name: 'レセコンの受付を照らし合わせる' })
          const table = await screen.findByRole('table', { name: /並べた表/ })
          expect(flat(table)).toContain(target)
          expect(flat(table)).toContain(no7(p))
          for (const q of people) if (q !== p) expect(flat(table)).not.toContain(no7(q))
          fireEvent.click(screen.getAllByRole('button', { name: 'レセコンの受付に戻る' })[0]!)
          await loaded()
          expect(chosen()).toBe(target)
        }
        expectBandMatches()
        done[op] = (done[op] ?? 0) + 1
      }
      for (const op of ops) expect(done[op] ?? 0).toBeGreaterThan(0)
    } catch (e) {
      throw new Error(`種 ${seed}、操作の列：${log.join(' → ')}\n${e instanceof Error ? e.message : String(e)}`)
    }
  })

  it('【回帰】別の患者の受付に結び付いた行は、帯を残して「操作がありません」と出し、Enter を押しても何も開かない（HZ-106）', async () => {
    const s = scene({ rows: () => [receiptRow('RS0001', '09:02', taro, { linkedEncounterId: 'e-9', linkedToOtherPatient: true })] })
    await openL1()
    await loaded()
    fireEvent.click(rowOf('RS0001'))
    expect(flat(band())).toContain('この行には操作がありません。管理者に知らせてください。')
    expect(within(band()!).queryAllByRole('button')).toHaveLength(0)
    fireEvent.keyDown(rowOf('RS0001'), { key: 'Enter' })
    await act(async () => undefined)
    expect(screen.getByRole('heading', { name: 'レセコンの受付' })).toBeTruthy()
    expect(s.calls.some((c) => c.url.startsWith('/api/patients/p-') || c.url.startsWith('/api/encounters/'))).toBe(false)
  })
})

describe('#822 L1 レセコンの受付：日付の欄と、読めなかったとき（HZ-108。VD-5-9・UI-7-6）', () => {
  const dateBox = () => screen.getByLabelText(/^日付/) as HTMLInputElement
  const change = async (value: string) => {
    fireEvent.change(dateBox(), { target: { value } })
    fireEvent.click(await ready('日付を変える'))
  }
  const asked = (s: ReturnType<typeof scene>) => s.calls.filter((c) => c.url.startsWith('/api/billing/receipt-visits?')).map((c) => new URL(c.url, 'http://localhost').searchParams.get('date'))

  it('日付は、端末の設定で形の変わらない文字の欄にし、初めは今日を YYYY/MM/DD で出す', async () => {
    scene({ rows: () => [rs1] })
    await openL1()
    await loaded()
    expect(dateBox().type).not.toBe('date')
    expect(dateBox().value).toBe('2026/12/18')
  })

  it.each([
    ['', '2026/12/17', '2026-12-17'],
    ['', '20261217', '2026-12-17'],
    ['【回帰】', '2026-12-17', '2026-12-17'],
  ])('%s日付の欄に %s と入れると、その日の受付を読み、見出しにその日と「（過去の日）」を出す', async (_mark, value, date) => {
    const s = scene({ rows: () => [rs1] })
    await openL1()
    await loaded()
    await change(value)
    await waitFor(() => expect(asked(s).at(-1)).toBe(date))
    await loaded()
    await waitFor(() => expect(flat(screen.getByRole('region', { name: 'レセコンの受付' }))).toMatch(/2026\/12\/17(（.）)?（過去の日）/))
  })

  it.each([
    ['形の違う文字', '12/17', '日付は2026/12/17の形で入れてください。'],
    ['暦にない日', '2026/02/30', '日付は2026/12/17の形で入れてください。'],
    ['空', '', '日付は2026/12/17の形で入れてください。'],
    ['先の日', '2026/12/19', '未来の日は選べません'],
  ])('日付の欄に%sを入れたら、理由を出して、読み直さず、出ている一覧を変えない', async (_name, value, text) => {
    const s = scene({ rows: () => [rs1, rs2] })
    await openL1()
    await loaded()
    const before = asked(s).length
    await change(value)
    await waitFor(() => expect(flat(document.body)).toContain(text))
    expect(asked(s)).toHaveLength(before)
    expect(receiptRows().map(rowNumber)).toEqual(['RS0001', 'RS0002'])
  })

  it('読み直している間も、［一覧を読み直す］にフォーカスが残り、続けて押しても1回しか読まない（UI-7-6）', async () => {
    const wait = held()
    const replies: Record<string, Reply[]> = {}
    const s = scene({ rows: () => [rs1, rs2], replies })
    await openL1()
    await loaded()
    replies['GET receipt-visits'] = [wait.reply]
    const button = await ready(RELOAD)
    button.focus()
    const before = asked(s).length
    fireEvent.click(button)
    await waitFor(() => expect(asked(s)).toHaveLength(before + 1))
    const now = screen.getByRole('button', { name: RELOAD })
    expect(now.getAttribute('aria-disabled')).toBe('true')
    expect(now).toHaveProperty('disabled', false)
    expect(document.activeElement).toBe(now)
    fireEvent.click(now)
    fireEvent.click(now)
    await act(async () => undefined)
    expect(asked(s)).toHaveLength(before + 1)
    wait.release(json({ date: today, items: [rs1, rs2] }))
    await waitFor(() => expect(screen.getByRole('button', { name: RELOAD }).getAttribute('aria-disabled')).not.toBe('true'))
  })

  it.each<[string, Reply, string]>([
    ['レセコンを読めない（503）', () => problem(503, 'receipt-visit-list-unavailable'), 'レセコンから受付を読めませんでした。'],
    ['通信が切れた', lost, 'レセコンの受付を読み込めませんでした。'],
    ['権限がなくなった（403）', () => problem(403, 'forbidden'), 'この画面を使う権限がありません。'],
    ['その日の受付が0件', () => json({ date: '2026-12-17', items: [] }), 'レセコンの受付はありません。'],
  ])('別の日を読んで%sときは、その文を出し、前に見ていた日の行も、選んでいた患者の帯も残さない（HZ-108）', async (_name, reply, text) => {
    const replies: Record<string, Reply[]> = {}
    scene({ rows: () => [rs1, rs2], replies })
    await openL1()
    await loaded()
    fireEvent.click(rowOf('RS0002'))
    replies['GET receipt-visits'] = [reply]
    await change('2026/12/17')
    await waitFor(() => expect(flat(screen.getByRole('main'))).toContain(text))
    expect(receiptRows()).toHaveLength(0)
    expect(flat(screen.getByRole('main'))).not.toContain('架空太朗')
    expect(screen.queryByRole('button', { name: '照らし合わせる' })).toBeNull()
  })

  it('別の日を読んでいる間は、前の日の行からは患者を開けない（帯の操作も Enter も効かない。HZ-108）', async () => {
    const wait = held()
    const replies: Record<string, Reply[]> = {}
    scene({ rows: () => [rs1, rs2], replies })
    await openL1()
    await loaded()
    fireEvent.click(rowOf('RS0002'))
    replies['GET receipt-visits'] = [wait.reply]
    await change('2026/12/17')
    const open = screen.queryByRole('button', { name: '照らし合わせる' })
    if (open !== null) fireEvent.click(open)
    const row = receiptRows().find((r) => rowNumber(r) === 'RS0002')
    if (row !== undefined) fireEvent.keyDown(row, { key: 'Enter' })
    await act(async () => undefined)
    expect(screen.queryByRole('heading', { name: 'レセコンの受付を照らし合わせる' })).toBeNull()
    wait.release(json({ date: '2026-12-17', items: [rs3] }))
    await waitFor(() => expect(receiptRows().map(rowNumber)).toEqual(['RS0003']))
    expect(flat(screen.getByRole('main'))).not.toContain('架空太朗')
    expectBandMatches()
  })
})

// ---------------------------------------------------------------------------
// L2・設定（6節）
// ---------------------------------------------------------------------------

describe('#822 L2 照らし合わせる：くい違いと操作の見せ方（HZ-108）', () => {
  // どの項目が違うかは、画面で比べ直さない（サーバーの identityMatch だけを使う。billing-link-m3.md 6.4）。印は「照らし合わせ」の行の文に付く。
  it.each<[string, string, string, boolean]>([
    ['', 'mismatch', '合わない', true],
    ['', 'not_comparable', '比べられない', true],
    ['【回帰】', 'match', '合う', false],
  ])('%sサーバーの照らし合わせの結果が %s なら、並べた表の「照らし合わせ」の行は「%s」（注意の印：%s）。合わない・比べられないなら、作る・結び付ける操作を出さない', async (_mark, identityMatch, text, caution) => {
    const same = identityMatch === 'match'
    scene({ rows: () => [receiptRow('RS0001', '09:02', taro, { identityMatch, ...(same ? {} : { receiptIdentity: { nameKana: 'カクウ　タロウ', birthDate: identityMatch === 'mismatch' ? '1975-05-05' : null } }) })] })
    await openL1()
    await loaded()
    fireEvent.click(rowOf('RS0001'))
    fireEvent.click(within(band()!).getByRole('button', { name: '照らし合わせる' }))
    const table = await screen.findByRole('table', { name: /並べた表/ })
    const result = within(table)
      .getAllByRole('row')
      .find((r) => flat(r).startsWith('照らし合わせ'))
    expect(flat(result)).toContain(text)
    const mark = result?.querySelector('[data-mark="caution"]') ?? null
    expect(mark !== null).toBe(caution)
    if (caution) expect(flat(mark)).toContain(text)
    expect(screen.queryByRole('button', { name: 'ZERO の受付を作る' }) !== null).toBe(same)
    expect(screen.queryByRole('button', { name: /に結び付ける$/ })).toBeNull()
  })

  it('識別情報が合う行の［ZERO の受付を作る］は、主な操作の形で、同じ人と確かめる欄を入れるまで押せない', async () => {
    const s = scene({ rows: () => [rs1] })
    await openL1()
    await loaded()
    fireEvent.click(rowOf('RS0001'))
    fireEvent.click(within(band()!).getByRole('button', { name: '照らし合わせる' }))
    const create = await screen.findByRole('button', { name: 'ZERO の受付を作る' })
    expect(shapeOf(create)).toBe('primary')
    fireEvent.click(create)
    await act(async () => undefined)
    expect(s.posts()).toHaveLength(0)
  })
})

describe('#822 会計連携の設定：押せない理由と、結果が分からないとき', () => {
  const READY_REASON = '変える先を選び、理由を入れると押せます。'
  async function openSettings(o: Scene = {}) {
    const s = scene(o)
    renderAs(admin)
    fireEvent.click(await nav().findByRole('button', { name: /^会計連携の設定/ }))
    await screen.findAllByRole('radio')
    return s
  }
  const fill = () => {
    const other = screen.getAllByRole('radio').find((r) => !(r as HTMLInputElement).checked)!
    fireEvent.click(other)
    fireEvent.change(screen.getByLabelText(/変える理由/), { target: { value: '架空の理由' } })
  }

  it('［設定を変える］が押せない間は理由を近くに出し、変える先と理由がそろうと消して押せるようにする。片方だけでは押せず、何も送らない', async () => {
    const s = await openSettings()
    const main = screen.getByRole('main')
    const button = () => screen.getByRole('button', { name: /^設定を変える/ })
    expect(shapeOf(button())).toBe('primary')
    expect(flat(main)).toContain(READY_REASON)
    fireEvent.change(screen.getByLabelText(/変える理由/), { target: { value: '架空の理由' } })
    expect(flat(main)).toContain(READY_REASON)
    fireEvent.click(button())
    await act(async () => undefined)
    expect(s.calls.some((c) => c.method === 'PUT')).toBe(false)
    fill()
    await waitFor(() => expect(flat(main)).not.toContain(READY_REASON))
    expect(button()).toHaveProperty('disabled', false)
  })

  it.each<[string, Reply, string]>([
    ['別の人が先に変えていた（409）', () => problem(409, 'revision-conflict'), '設定は別の人が先に変えました。'],
    ['応答が届かない', lost, '設定を変えられたかどうか確かめられませんでした'],
  ])('【回帰】%sときは「変えました」と書かず、その理由を出す', async (_name, reply, text) => {
    await openSettings({ replies: { 'PUT settings': [reply] } })
    fill()
    fireEvent.click(screen.getByRole('button', { name: /^設定を変える/ }))
    await waitFor(() => expect(flat(screen.getByRole('main'))).toContain(text))
    expect(flat(screen.getByRole('main'))).not.toContain('持ち主を変えました')
  })
})
