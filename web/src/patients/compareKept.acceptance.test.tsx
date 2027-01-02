// #1510（リスクA：患者と記録の同一性）の実装前の受入テスト。登録の重複の候補を開いて照らし合わせている途中（patients-ui.md 4.3節の「開いて確かめる段」）に、
// ロックの解除・移れなかった移動・読み込み中の操作が挟まっても、同じ人かを決めていない候補の患者が「段なし」（記録できる状態）で開かないこと。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1510 の受入条件と2つのコメント（PR #1509 のレビューの抜け道 E1・E2・R1・E3）、patients-ui.md 4.3節、hazards.md の HZ-005。
// 段の間の札ごとの細かい確かめは compareReadOnly.acceptance.test.tsx（#1499）。ここは、段が消える・残る場面だけを見る。
// 受入条件が2つの形を許す所（ロックの解除の後：段のまま戻るか、候補を開かないか。入力：残るか、知らせがあるか）は、どちらでも通る。どちらの形でも、続けて登録・記録できることまで確かめる。
// 位置で決まる2度押し（1366×768）と見た目は jsdom では測れない。別のタブで同じ患者を開いて記録する道は、画面では止まらない（HZ-005 の残る危険）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import { resetBoundUser } from '../auth/http'
import type { Session } from '../auth/session'
import { json, problem } from '../nextVisit/testkit'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 60000 })

type Json = Record<string, unknown>
type Key = 'p-1' | 'p-2' | 'p-3' | 'p-9'

// ───────── 架空の患者：p-1・p-2 はカナと生年月日が同じ候補、p-3 は p-1 の「同一人物の疑い」の相手、p-9 は新しく登録された患者 ─────────

const patients = {
  'p-1': { patientId: 'p-1', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' },
  'p-2': { patientId: 'p-2', patientNumber: '12373', name: '試験　華子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' },
  'p-3': { patientId: 'p-3', patientNumber: '12399', name: '試験　桃子', nameKana: 'シケン　モモコ', birthDate: '1990-02-20', age: 36, sex: 'female' },
  'p-9': { patientId: 'p-9', patientNumber: '12407', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' },
} as const
type Candidate = 'p-1' | 'p-2'
const candidates: readonly Candidate[] = ['p-1', 'p-2']
const num7 = (k: Key) => patients[k].patientNumber.padStart(7, '0')
/** 来院した人の、登録に入れた住所。段・B1・B2 のどれにも出るので、入力が残っているかをこれで見る。 */
const ADDRESS = '架空県架空市花見台9-8-7'
const identity = (k: Key) => ({ ...patients[k], hasSameKana: k !== 'p-3', hasActiveIdentityLink: k === 'p-1' || k === 'p-3' })
const staff = { staffId: 's-1', displayName: '試験 事務' }
const TODAY = '2026-12-06'
const at = '2026-12-01T00:00:00Z'
const recorded = { recordedAt: at, recordedBy: staff }
const none = (id: string) => ({ stateEventId: id, confirmedAt: at, confirmedOn: '2026-12-01', confirmedBy: staff, source: 'self_report', lastCheckedOn: '2026-12-02' })

function detailOf(k: Key): Json {
  const other = k === 'p-1' ? 'p-3' : k === 'p-3' ? 'p-1' : null
  return {
    ...identity(k),
    demographicsVersion: { versionId: `v-${k}`, version: 1, changeKind: 'registration', ...recorded },
    postalCode: null, address: '架空県架空市本町1-1-1', phone: null, registeredAt: at, registeredBy: staff, pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
    identityLinks: other === null ? [] : [{ linkId: 'l-1', otherPatient: patients[other], reason: '架空の理由', createdAt: at, createdBy: staff, removal: null }],
  }
}
const allergiesOf = (k: Key): Json => ({
  patientId: k, readAt: at, visibleCategories: ['drug', 'food', 'other'], hiddenCategories: [], linkedPatients: [], history: null, openToken: `allergy-${k}`,
  summary: { overall: 'unconfirmed', presentCategories: [], unconfirmedCategories: ['drug', 'other'], noneConfirmedCategories: ['food'], oldestConfirmedOn: '2026-12-01' },
  categories: [
    { category: 'drug', status: 'unconfirmed', stateEventId: null, noneConfirmation: null, entries: [] },
    { category: 'food', status: 'none_confirmed', stateEventId: `sf-${k}`, noneConfirmation: none(`sf-${k}`), entries: [] },
    { category: 'other', status: 'unconfirmed', stateEventId: null, noneConfirmation: null, entries: [] },
  ],
})
const medicalOf = (k: Key): Json => ({
  patientId: k, history: null, openToken: `medical-${k}`,
  medicalHistory: { status: 'none_confirmed', stateEventId: `sm-${k}`, noneConfirmation: none(`sm-${k}`), entries: [] },
  outsideMedications: { status: 'none_confirmed', stateEventId: `so-${k}`, noneConfirmation: none(`so-${k}`), activeEntries: [], discontinuedEntries: [] },
})
const department = { id: 'dep-1', code: '01', name: '内科' }
const appointmentsOf = (k: Key): Json => ({
  serverToday: TODAY,
  items: [{
    ...identity(k), appointmentId: `a-${k}`, serviceDate: TODAY, startTime: '10:00', durationMinutes: 15, department, attendingPhysician: null, kind: 'consultation', status: 'booked', overdue: false,
    encounterId: null, cancelReasonKind: null, hasMemo: false, lastSequence: 1, encounterMismatch: false, mismatchEncounterId: null,
  }],
})
const CARE_SYSTEM = 'https://example.invalid/sid/patient-number'
const nurseA = { staffId: 'st-a', displayName: '試験 看護師A' }
const ledgerOf = (k: Key): Json => ({
  items: [{
    enrollmentId: `en-${k}`, version: 3, program: 'diabetes', status: 'active', primaryStaffId: 'st-a', primaryStaff: { ...nurseA, roles: ['nurse'], valid: true }, startedAt: '2026-06-01T01:20:00Z', startedBy: staff,
    endedAt: null, endedBy: null, endReason: null, endNote: null, endNoteWithheld: false, openTasks: [], primaryStaffChanges: [],
    currentSourceState: 'readable', currentSourceStateText: null, lastSourceState: 'readable', lastSourceStateText: null, sourceStateSince: '2026-12-01',
  }],
})

/** 過去の記録（時系列）：自分（ログイン中の医師）が確定した記録1件と、それへの自分の追記1件。 */
const historyOf = (k: Key): Json => {
  const mine = { author: staff, finalizedBy: staff, clinicalAt: '2026-11-20T01:00:00Z', finalizedAt: '2026-11-20T01:10:00Z', objective: '', assessment: '', plan: '', voiding: null, quotationCount: 0, quotationSourceChanged: false }
  return {
    patientId: k, truncated: false, otherItems: [], omittedItemTypes: [], otherDrafts: [],
    records: [{
      ...mine, patientId: k, recordId: `r-${k}`, versionId: `r-${k}-v1`, versionNumber: 1, encounterId: `e-${k}`, recordType: 'physician_soap', profession: 'physician', status: 'finalized', subjective: `架空の訴え ${k}`,
      rewriteOf: null, voidedAddendumCount: 0,
      addenda: [{ ...mine, recordId: `ad-${k}`, status: 'finalized', writtenByMe: true, versionId: `ad-${k}-v1`, versionNumber: 1, addendumOfVersionNumber: 1, subjective: `架空の追記 ${k}` }],
    }],
  }
}
/** 結果への対応の指示1件（対応待ち）。 */
const followUpOf = (k: Key): Json => ({
  patientId: k, followUpId: `f-${k}`, reportId: `rep-${k}`, code: 'phone', name: '電話で連絡', assigneeRole: 'nurse', memo: `架空のメモ ${k}`, instructedBy: staff, instructedAt: at, collectedOn: '2026-11-30', sourceName: '架空検査センター', itemNames: 'HbA1c',
  state: 'pending', attemptCount: 0, completion: null, withdrawal: null, linkUnlinked: null, correctionMark: null, blockedCorrection: null, specimenDoubt: null, toldPatient: false, toldAt: null, toldMethod: null,
  reportReviewState: 'reviewed', contactedPatient: null, unlinkAcked: null, correctionValues: null, correctionValuesWithheld: true, actions: [],
})
const followUpsOf = (k: Key): Json => ({ patientId: k, openCount: 1, openExplainAtVisitCount: 0, reports: [{ reportId: `rep-${k}`, collectedOn: '2026-11-30', sourceName: '架空検査センター', itemNames: 'HbA1c', followUps: [followUpOf(k)] }] })

// ───────── 偽のサーバー（セッションのロックを含む） ─────────

const session: Session = {
  userId: 'clerk-01', tenantCode: 'kakuu-01', displayName: '試験 職員', roles: ['clerk'], idleTimeoutSeconds: 600, environment: null,
  permissions: [
    'patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view', 'allergy.record.view', 'allergy.record.food.view', 'allergy.record', 'allergy.record.food',
    'insurance.record.view', 'insurance.record', 'appointment.manage.view', 'appointment.manage', 'care.task.read', 'care.enrollment.manage',
  ],
}
const another: Session = { ...session, userId: 'clerk-02', displayName: '架空 次郎' }
/** 「開いている患者」の組の画面で書ける職種。段の外で出る操作（writing）を同じ並びで照らすため、上の権限に足す。登録と過去の記録・追記の両方を持つのは医師（PermissionTable.cs）。 */
const respond = ['lab_result.respond', 'lab_result.respond.view']
const physician: Session = { ...session, userId: 'doctor-01', roles: ['physician'], permissions: [...session.permissions, 'record.history.read', 'record.history.read.view', 'record.physician.write', ...respond] }
const responder: Session = { ...session, permissions: [...session.permissions, ...respond] }

type Call = { method: string; url: string; body: Json; headers: Headers }
type Answer = Response | Promise<Response>
class Server {
  calls: Call[] = []
  locked = false
  who = session
  /** 患者の詳細の読みを差し替える（undefined ならふつうに答える）。 */
  detail: (k: Key, call: Call) => Answer | undefined = () => undefined
  /** 予約の札の読みを差し替える。 */
  appointments: (k: Key) => Answer | undefined = () => undefined
  /** ［別人として登録する］の答えを差し替える。 */
  register: () => Answer | undefined = () => undefined
  /** ログアウトの答え。 */
  logout: () => Response = () => new Response(null, { status: 204 })

  constructor() {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const call = { method: init?.method ?? 'GET', url: String(input), body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}, headers: new Headers(init?.headers) }
      this.calls.push(call)
      return this.answer(call)
    }))
  }
  answer(call: Call): Answer {
    const { method, url, body } = call
    switch (url) {
      case '/api/auth/session':
        return json(this.locked ? { locked: true, userId: this.who.userId, tenantCode: this.who.tenantCode } : this.who)
      case '/api/auth/lock':
        this.locked = true
        return new Response(null, { status: 204 })
      case '/api/auth/login':
        this.locked = false
        return json(this.who)
      case '/api/auth/logout':
        return this.logout()
      case '/api/auth/activity':
        return new Response(null, { status: this.locked ? 403 : 204 })
    }
    if (this.locked) return problem(403, 'session-locked')
    if (url === '/api/patients/search') return json({ results: (Object.keys(patients) as Key[]).filter((k) => Number(body.patientNumber) === Number(patients[k].patientNumber)).map(identity), truncated: false })
    if (url === '/api/patients' && method === 'POST') {
      if (body.duplicateDecision === undefined) return problem(409, 'duplicate-candidates', { candidates: candidates.map((k) => ({ ...identity(k), lastVisitDate: null })), truncated: false, visitInfoAvailable: false })
      return this.register() ?? json({ patientId: 'p-9', patientNumber: patients['p-9'].patientNumber }, 201)
    }
    if (url === '/api/care/enrollments/search') {
      const k = (Object.keys(patients) as Key[]).find((x) => patients[x].patientNumber === (body.patientKey as Json).value)
      return k === undefined ? json({}, 404) : json(ledgerOf(k))
    }
    if (method !== 'GET') return /^\/api\/patients\/p-\d\/allergies\/entries$/.test(url) ? json({ versionId: `new-${this.calls.length}`, stateEventId: null, recordedBy: staff }, 201) : json({}, 404)
    if (url === '/api/care/conditions') return json({ sourceConfigured: true, sourceKind: 'zero', patientIdentifierSystem: CARE_SYSTEM, repickAfterCloseDays: null, conditions: [], limitations: [], enrollmentsToCheckCount: 0 })
    if (url === '/api/care/staff-candidates') return json({ items: [{ ...nurseA, roles: ['nurse'], isCurrentUser: false }] })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/lab-followups/count') return json({ role: 0, instructed: 0, all: 0, correctionMarks: 0, blockedCorrections: 0, unlinkNotices: 0 })
    const past = /^\/api\/record-history\/(p-\d)(?:\?.*)?$/.exec(url)
    if (past !== null) return json(historyOf(past[1] as Key))
    if (url === '/api/reception/options') return json({ departments: [department], physicians: [] })
    const m = /^\/api\/patients\/(p-\d)(?:\/([^?]+))?(?:\?.*)?$/.exec(url)
    if (m === null) return json({}, 404)
    const k = m[1] as Key
    switch (m[2]) {
      case undefined:
        return this.detail(k, call) ?? json(detailOf(k))
      case 'encounters/today':
        return json({ patientId: k, serviceDate: TODAY, items: [] })
      case 'allergies':
      case 'allergies/refresh':
        return json(allergiesOf(k))
      case 'medical-background':
      case 'medical-background/refresh':
        return json(medicalOf(k))
      case 'insurances':
        return json({ patientId: k, insurances: [] })
      case 'appointments':
        return this.appointments(k) ?? json(appointmentsOf(k))
      case 'lab-followups':
        return json(followUpsOf(k))
      case `lab-followups/f-${k}`:
        return json(followUpOf(k))
      default:
        return json({}, 404)
    }
  }
  /** 患者の記録・予約・台帳への書き込み（認証・検索・台帳の読み・登録・画面が自動で送る読み直しは数えない）。 */
  get writes() {
    return this.calls.filter((c) => c.method !== 'GET' && !/^\/api\/auth\/|\/refresh$|\/search$/.test(c.url) && c.url !== '/api/patients')
  }
  get registrations() {
    return this.calls.filter((c) => c.method === 'POST' && c.url === '/api/patients')
  }
  /** 次からの k の詳細の読みを止める。戻り値で届ける。 */
  hold(k: Key) {
    const waiting: ((r: Answer) => void)[] = []
    this.detail = (x) => (x === k ? new Promise<Response>((r) => void waiting.push(r)) : undefined)
    return {
      asked: () => waitFor(() => expect(waiting.length, `${k} の読みが送られていない`).toBeGreaterThan(0)),
      deliver: async (answer: () => Answer = () => json(detailOf(k))) => {
        this.detail = () => undefined
        await act(async () => {
          waiting.splice(0).forEach((r) => r(answer()))
          await new Promise((r) => setTimeout(r, 0))
        })
        await settle()
      },
    }
  }
}

// ───────── 画面の操作 ─────────

const DIFFERENT = '別の人だった：登録に戻る'
const SAME = '同じ人だった：登録をやめる'
const DECIDE = '先に、同じ人かどうかを決めてください。'
const settle = () => act(async () => new Promise((r) => setTimeout(r, 20)))
const button = (name: string | RegExp, scope: HTMLElement = document.body) => within(scope).getByRole('button', { name })
/** 本物のブラウザと同じく、押したボタンにフォーカスを置いてから押す。 */
function press(b: HTMLElement, detail = 1) {
  b.focus()
  fireEvent.click(b, { detail })
}
const change = (field: HTMLElement, value: string) => fireEvent.change(field, { target: { value } })
const comparing = () => screen.queryByRole('region', { name: /登録の途中です/ })
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const main = () => screen.getByRole('main')
const card = (name: RegExp) => screen.getByRole('region', { name })
const navList = () => screen.findByRole('navigation', { name: '業務の行き先' })
const leaveDialog = () => screen.queryByRole('dialog', { name: '画面を移る前に確かめてください' })
const discard = () => press(button('入力を捨てて移る', leaveDialog()!))
/** 左の列で移る。登録の途中なら確かめが出るので、出たら捨てて移る。戻り値は、確かめが出たか。 */
async function go(name: string | RegExp): Promise<boolean> {
  press(within(await navList()).getByRole('button', { name }))
  const asked = leaveDialog() !== null
  if (asked) discard()
  await settle()
  return asked
}
const start = async (as: Session = session) => {
  const server = new Server()
  server.who = as
  render(<App />)
  await navList()
  await settle()
  return server
}

const openButton = (k: Candidate) => `患者ID ${num7(k)} を開いて確かめる（まだ登録しません）`
const atCandidates = () => screen.findByRole('button', { name: openButton('p-1') })
/** 新しい患者の登録で、候補の2人が出る所（B2）まで進む。 */
async function toCandidates(): Promise<void> {
  await go('新しい患者を登録する')
  change(await screen.findByLabelText('氏名（漢字またはアルファベット）*'), '試験 花子')
  change(screen.getByLabelText('氏名（カナ）*'), 'シケン ハナコ')
  change(screen.getByLabelText('生年月日*'), '19900202')
  change(screen.getByLabelText('住所'), ADDRESS)
  fireEvent.click(screen.getByRole('radio', { name: '女' }))
  press(button('登録する'))
  await atCandidates()
}
async function toStage(k: Candidate): Promise<void> {
  await toCandidates()
  press(button(openButton(k)))
  await expectStage(k, '段を出した直後')
}
async function search(k: Key): Promise<void> {
  await go(/患者を探す/)
  change(await screen.findByLabelText('患者ID'), patients[k].patientNumber)
  press(button('探す'))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(num7(k)) }), { key: 'Enter' })
  await waitFor(() => expect(shown(k)).toBe(true))
}
/** 段の間に、帯2の「同一人物の疑い」の相手（p-3）を押し、［入力を捨てて移る］を選ぶ。 */
async function openLinkedAndDiscard(): Promise<void> {
  press(button(`患者ID ${num7('p-3')}`, banner()))
  expect(leaveDialog()?.textContent).toContain('登録の途中です')
  discard()
  await waitFor(() => expect(leaveDialog()).toBeNull())
}
const reasonDialog = () => screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })

// ───────── ロックと解除 ─────────

const lockDialog = () => screen.findByRole('dialog', { name: '画面ロック' })
const lockByButton = async () => {
  press(within(screen.getByRole('banner')).getByRole('button', { name: 'ロック' }))
  await lockDialog()
  await settle()
}
async function unlock(server: Server, as: Session = session): Promise<void> {
  const dialog = await lockDialog()
  server.who = as
  change(within(dialog).getByLabelText('パスワード'), 'dummy-password-for-test')
  change(within(dialog).getByLabelText('ワンタイムコード'), '000000')
  press(button('再認証', dialog))
  await settle()
}
/** 解除の後の、覚えていた患者・登録の読み込みが終わるまで待つ。 */
const afterUnlock = async () => {
  await navList()
  await waitFor(() => expect(document.body.textContent).not.toMatch(/読み込んでいます/))
  await settle()
}

// ───────── 「段なし」を見分ける ─────────

/** 書き込みを始めるボタン。1つでも押せれば「記録できる状態」。 */
const writing = [
  '受付する', 'この予約で受け付ける', '住所・電話番号を変更する', '氏名・生年月日・性別を訂正する', '＋薬のアレルギーを記録する', '＋食物のアレルギーを記録する', '変わりない', '＋既往を記録する', '＋他院の薬を記録する',
  '主保険を記録する', '公費を記録する', '予約を作る', '主担当を変える', '登録を終える',
]
const enabled = () => [...document.querySelectorAll('button')].filter((b) => !b.disabled).map((b) => (b.textContent ?? '').trim())
const enabledWriting = () => writing.filter((w) => enabled().includes(w))
/** 基本情報の画面に、k が出ている（見出しの患者IDで見分ける。帯2には「同一人物の疑い」の相手の患者IDも出る。p-1 と p-9 は同じ氏名）。 */
const shown = (k: Key) => [...document.querySelectorAll('h1')].some((h) => /^基本情報：/.test(h.textContent ?? '') && (h.textContent ?? '').includes(num7(k)))
const staged = () => enabled().includes(DIFFERENT) && enabled().includes(SAME)
/** 同じ人かを決めていない k が、段なしで出ている・段はあるのに書ける。どちらでもなければ null。 */
const looseness = (k: Key): string | null => {
  if (!shown(k)) return null
  if (!staged()) return `${k} が段なしで開いている（書ける操作：${enabledWriting().join('、') || 'なし'}）`
  return enabledWriting().length > 0 ? `${k} の段の間に書ける（${enabledWriting().join('、')}）` : null
}
/** 途中の一瞬も拾う。find は、あってはならない状態の文（なければ null）。 */
function watchFor(find: () => string | null) {
  const seen = new Set<string>()
  const look = () => {
    const found = find()
    if (found !== null) seen.add(found)
  }
  const observer = new MutationObserver(look)
  observer.observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['disabled'] })
  return {
    expectNone: (where: string) => {
      look()
      expect([...seen], where).toEqual([])
    },
    stop: () => observer.disconnect(),
  }
}
/** target が null の間（決めた後）は見ない。 */
const watch = (target: () => Key | null) =>
  watchFor(() => {
    const k = target()
    return k === null ? null : looseness(k)
  })
const undecided = (k: Key) => watch(() => k)

const cardsRead = () =>
  waitFor(() => {
    for (const name of [/^アレルギー/, /^既往歴・他院の処方薬/]) expect(card(name).textContent).toContain('なし（確認済み）')
    expect(card(/^予約$/).textContent).toMatch(/10:00|読み込めませんでした/)
    expect(card(/^保険・資格確認/).textContent).not.toContain('読み込んでいます')
    expect(card(/^継続管理$/).textContent).toContain('登録あり')
  })
/** 段のまま：開いているのは k で、入力した内容と並び、どの札も同じ理由で止まっていて、決めるボタンがある。 */
async function expectStage(k: Candidate, where: string): Promise<void> {
  await screen.findByRole('region', { name: /登録の途中です/ })
  await cardsRead()
  expect(shown(k), `${where}：段の患者が ${k} でない`).toBe(true)
  expect(comparing()!.textContent, `${where}：段に、入力した内容が並んでいる`).toContain(ADDRESS)
  expect(staged(), `${where}：決めるボタンが押せる`).toBe(true)
  expect(enabledWriting(), `${where}：段の間に書ける操作`).toEqual([])
  for (const name of [/^本日/, /^アレルギー/, /^既往歴・他院の処方薬/, /^保険・資格確認/, /^予約$/, /^継続管理$/]) expect(card(name).textContent, `${where}：${String(name)} の札の理由`).toContain(DECIDE)
}
/** 段の外：k が開いていて、どの札にも書けて、「先に決めて」の文はどこにもない（止め方の判定が札ごとに食い違わない）。 */
async function expectWritable(k: Key, where: string): Promise<void> {
  await waitFor(() => expect(shown(k), `${where}：${k} が開いていない`).toBe(true))
  await cardsRead()
  expect(comparing(), where).toBeNull()
  expect(enabledWriting().filter((w) => w !== '受付する'), `${where}：段の外で出る操作（対照）`).toEqual(writing.filter((w) => w !== '受付する'))
  expect(main().textContent, where).not.toContain(DECIDE)
}
/** 決めていない k は、段のままか、開いていないか。開いていないときは、左の列の［基本情報］を押しても段なしで開かない。 */
async function expectNotLoose(k: Candidate, where: string): Promise<void> {
  expect(looseness(k), where).toBeNull()
  if (comparing() !== null) return expectStage(k, where)
  // 患者を閉じていれば、左の列に［基本情報］は出ない
  if (within(await navList()).queryByRole('button', { name: '基本情報' }) === null) return
  await go('基本情報')
  expect(looseness(k), `${where} →［基本情報］`).toBeNull()
  if (comparing() !== null) await expectStage(k, `${where} →［基本情報］`)
}
const typedText = () => [document.body.textContent ?? '', ...[...document.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>('input, textarea')].map((f) => f.value)].join('\n')
const lostNotices = () =>
  [...screen.queryAllByRole('status'), ...screen.queryAllByRole('alert')].map((n) => n.textContent ?? '').filter((t) => t.includes('登録') && t.includes('入力') && /消え|失われ|残っていません|捨て/.test(t))
/** 登録の入力は、画面に残っているか、消えたことの知らせがある（知らせの文は画面の設計で決まるので、「登録」「入力」と消えたことが読めればよい）。 */
const expectInputKeptOrNoticed = (where: string) => expect(typedText().includes(ADDRESS) || lostNotices().length > 0, `${where}：登録の入力が、知らせなく消えた`).toBe(true)
/** 続けて使える：k を照らし合わせの段にして［同じ人だった］を選ぶと書け、記録は k に入る。 */
async function decideSameAndRecord(server: Server, k: Candidate): Promise<void> {
  if (comparing() === null) {
    if (screen.queryByRole('button', { name: openButton(k) }) === null) await toCandidates()
    press(button(openButton(k)))
  }
  await expectStage(k, '決める前')
  const before = server.writes.length
  press(button(SAME))
  await expectWritable(k, '同じ人と決めた後')
  await recordAllergy()
  expect(server.writes.slice(before).map((c) => [c.url, c.body.patientId])).toEqual([[`/api/patients/${k}/allergies/entries`, k]])
}
async function recordAllergy(): Promise<void> {
  press(button('＋薬のアレルギーを記録する'))
  change(within(card(/^アレルギー/)).getByRole('textbox', { name: /^原因/ }), '架空の薬C')
  press(button('記録する', card(/^アレルギー/)))
  await within(card(/^アレルギー/)).findByText(/薬のアレルギーを記録しました/)
}

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

// ───────── 受入条件1・2・5：ロックと解除 ─────────

type LockWay = { fakeClock?: true; lock: (server: Server) => Promise<void> }
const ways: Record<string, LockWay> = {
  '帯1の［ロック］': { lock: lockByButton },
  '無操作の自動ロック': {
    fakeClock: true,
    lock: async () => {
      await act(async () => void (await vi.advanceTimersByTimeAsync(session.idleTimeoutSeconds * 1000 + 1000)))
      await lockDialog()
      await settle()
    },
  },
  '別のタブでのロック（サーバーのセッションがロックされ、このタブに戻った）': {
    lock: async (server) => {
      server.locked = true
      fireEvent.focus(window)
      await lockDialog()
      await settle()
    },
  },
}
/** ロック画面にも、ブラウザの保存領域にも、候補の患者と登録の入力が残っていない。 */
function expectHiddenWhileLocked(): void {
  for (const text of ['花子', num7('p-1'), ADDRESS]) expect(typedText(), 'ロックの間').not.toContain(text)
  expect(decodeURIComponent(JSON.stringify([{ ...localStorage }, { ...sessionStorage }])), 'ブラウザの保存領域').not.toMatch(/ハナコ|花子|架空市|p-1|12365/)
}

describe('#1510 受入条件1・2・5（HZ-005・患者の識別）：照らし合わせの途中でロックして解除しても、候補の患者は段なしで開かない', () => {
  it.each(Object.keys(ways))('段の間に%s：解除の後、候補の患者は段のまま（読むだけ）か開かれないかで、登録の入力は残るか知らせがある。続けて照らし合わせ、同じ人と決めれば記録できる', async (name) => {
    const way = ways[name]!
    if (way.fakeClock) vi.useFakeTimers({ shouldAdvanceTime: true })
    const server = await start()
    await toStage('p-1')
    const seen = undecided('p-1')
    await way.lock(server)
    expectHiddenWhileLocked()
    await unlock(server)
    await afterUnlock()
    seen.expectNone('解除の後')
    expectInputKeptOrNoticed('解除の後')
    await expectNotLoose('p-1', '解除の後')
    seen.expectNone('解除の後の［基本情報］まで')
    seen.stop()
    expect(server.writes).toEqual([])
    await decideSameAndRecord(server, 'p-1')
  })

  it('候補を読み込んでいる間にロック：解除の前に届いても後に届いても、候補の患者は段なしで開かず、登録の入力は残るか知らせがある', async () => {
    for (const when of ['解除の前', '解除の後'] as const) {
      const server = await start()
      await toCandidates()
      const held = server.hold('p-1')
      const seen = undecided('p-1')
      press(button(openButton('p-1')))
      await held.asked()
      await lockByButton()
      if (when === '解除の前') await held.deliver()
      expectHiddenWhileLocked()
      await unlock(server)
      if (when === '解除の後') await held.deliver()
      await afterUnlock()
      seen.expectNone(`${when}に届いた`)
      expectInputKeptOrNoticed(`${when}に届いた`)
      await expectNotLoose('p-1', `${when}に届いた`)
      seen.stop()
      expect(server.writes).toEqual([])
      cleanup()
    }
  })

  it('［別の人だった］で候補の一覧に戻ってからロック：確かめた候補は開かれず、登録の入力は残るか知らせがある', async () => {
    const server = await start()
    await toStage('p-1')
    press(button(DIFFERENT))
    await atCandidates()
    const seen = undecided('p-1')
    await lockByButton()
    expectHiddenWhileLocked()
    await unlock(server)
    await afterUnlock()
    expectInputKeptOrNoticed('候補の一覧でロック')
    await expectNotLoose('p-1', '候補の一覧でロック')
    seen.expectNone('候補の一覧でロック')
    seen.stop()
  })

  it.each<[string, () => Answer]>([
    ['読み込みの失敗（500）', () => problem(500, 'internal-error')],
    ['通信が切れた', () => Promise.reject(new TypeError('offline'))],
    ['開けない（404）', () => problem(404, 'not-found')],
    ['開く理由が要る（403）', () => problem(403, 'access-reason-required')],
  ])('途中で止まった（解除の後の、候補の患者の読み直しが%s）：待つ間も終わった後も、段なしで開かない。登録の入力は残るか知らせがある', async (_name, answer) => {
    const server = await start()
    await toStage('p-1')
    const seen = undecided('p-1')
    await lockByButton()
    const held = server.hold('p-1')
    await unlock(server)
    await navList()
    seen.expectNone('解除の後の読み込み中')
    await held.deliver(answer)
    server.detail = (k) => (k === 'p-1' ? answer() : undefined)
    seen.expectNone('読めなかった')
    expectInputKeptOrNoticed('読めなかった')
    if (screen.queryByRole('dialog') !== null) press(button('やめる', await reasonDialog()))
    await settle()
    server.detail = () => undefined
    await expectNotLoose('p-1', '読めなかった後')
    seen.expectNone('読めなかった後の［基本情報］まで')
    seen.stop()
    expect(server.writes).toEqual([])
  })

  it('解除の後の読み込みを待つ間に［患者を探す］へ移り、その後に届いても、候補の患者は段なしで開かない', async () => {
    const server = await start()
    await toStage('p-1')
    const seen = undecided('p-1')
    await lockByButton()
    const held = server.hold('p-1')
    await unlock(server)
    await go(/患者を探す/)
    await held.deliver()
    seen.expectNone('後から届いた')
    await expectNotLoose('p-1', '後から届いた')
    seen.expectNone('後から届いた後の［基本情報］まで')
    seen.stop()
  })

  it('対照（止めすぎない）：［同じ人だった］と決めた後と、探して開いた患者は、ロックして解除しても今までどおり開き、記録できる', async () => {
    const server = await start()
    await toStage('p-1')
    press(button(SAME))
    await expectWritable('p-1', '同じ人と決めた後')
    await lockByButton()
    await unlock(server)
    await expectWritable('p-1', '同じ人と決めた後のロックの解除')
    expect(lostNotices()).toEqual([])
    await search('p-2')
    await lockByButton()
    await unlock(server)
    await expectWritable('p-2', '探して開いた患者のロックの解除')
    expect(lostNotices()).toEqual([])
  })

  it('権限がない（別の利用者が解いた）：候補の患者も、登録の入力も、消えたことの知らせも引き継がない', async () => {
    const server = new Server()
    const reloadPage = vi.fn()
    render(<App reloadPage={reloadPage} />)
    await navList()
    await toStage('p-1')
    await lockByButton()
    await unlock(server, another)
    await waitFor(() => expect(reloadPage).toHaveBeenCalledTimes(1))
    // ページの読み込み直しの後
    cleanup()
    resetBoundUser()
    render(<App />)
    await navList()
    await settle()
    expect(screen.getByRole('banner').textContent).toContain(another.displayName)
    for (const text of ['花子', num7('p-1'), ADDRESS]) expect(typedText()).not.toContain(text)
    expect(lostNotices()).toEqual([])
    await go('新しい患者を登録する')
    expect(typedText()).not.toContain(ADDRESS)
  })
})

// ───────── 受入条件3・コメントの1：移れなかった移動 ─────────

const failures: Record<string, (server: Server) => Promise<void>> = {
  '開く理由の窓で［やめる］（403）': async (server) => {
    server.detail = (k) => (k === 'p-3' ? problem(403, 'access-reason-required') : undefined)
    await openLinkedAndDiscard()
    press(button('やめる', await reasonDialog()))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
  },
  '開く理由を選んだ後の読み込みの失敗': async (server) => {
    server.detail = (k, call) => (k === 'p-3' ? (call.url.includes('accessReason=') ? problem(500, 'internal-error') : problem(403, 'access-reason-required')) : undefined)
    await openLinkedAndDiscard()
    const dialog = await reasonDialog()
    fireEvent.click(within(dialog).getByRole('radio', { name: '来院の準備' }))
    press(button('開く', dialog))
    await screen.findByText(/患者の基本情報を読み込めませんでした/)
  },
  '読み込みの失敗（500）': async (server) => {
    server.detail = (k) => (k === 'p-3' ? problem(500, 'internal-error') : undefined)
    await openLinkedAndDiscard()
    await screen.findByText(/患者の基本情報を読み込めませんでした/)
  },
  '通信が切れた': async (server) => {
    server.detail = (k) => (k === 'p-3' ? Promise.reject(new TypeError('offline')) : undefined)
    await openLinkedAndDiscard()
    await screen.findByText(/患者の基本情報を読み込めませんでした。通信を確かめて/)
  },
  '相手を開けない（404）': async (server) => {
    server.detail = (k) => (k === 'p-3' ? problem(404, 'not-found') : undefined)
    await openLinkedAndDiscard()
    await screen.findByText(/この患者を開けませんでした/)
  },
}

describe('#1510 受入条件3・コメントの1（HZ-005・患者の識別）：［入力を捨てて移る］の後に移れなかったら、段も登録の入力も残る', () => {
  it.each(Object.keys(failures))('同一人物の疑いの相手を開こうとして、%s：候補の患者は段のままで、もう一度移ろうとすれば確かめが出る。［別の人だった］で登録に戻れる', async (name) => {
    const server = await start()
    await toStage('p-1')
    const seen = undecided('p-1')
    await failures[name]!(server)
    await settle()
    seen.expectNone('移れなかった')
    await expectStage('p-1', '移れなかった')
    press(within(await navList()).getByRole('button', { name: /患者を探す/ }))
    expect(leaveDialog()?.textContent, '移れなかった後の確かめ').toContain('登録の途中です')
    press(button('この画面に残る', leaveDialog()!))
    await expectStage('p-1', '残った後')
    seen.expectNone('残った後')
    seen.stop()

    press(button(DIFFERENT))
    await atCandidates()
    expect(main().textContent).toContain('開いて確かめた：別の人')
    expect(typedText()).toContain(ADDRESS)
    press(button('別人として登録する'))
    await waitFor(() => expect(server.registrations).toHaveLength(2))
    const [first, second] = server.registrations
    for (const field of ['requestId', 'name', 'nameKana', 'birthDate', 'sex', 'address']) expect(second!.body[field], field).toEqual(first!.body[field])
    expect(second!.body.duplicateDecision).toEqual({ kind: 'register_as_distinct', candidatePatientIds: ['p-1', 'p-2'] })
    await expectWritable('p-9', '別人として登録した後')
    expect(server.writes).toEqual([])
  })

  it('相手の読み込みを待つ間も、候補の患者は段なしにならない。開けたら相手に替わり、段も登録の入力も残らず、相手に記録できる', async () => {
    const server = await start()
    await toStage('p-1')
    const seen = undecided('p-1')
    const held = server.hold('p-3')
    await openLinkedAndDiscard()
    await held.asked()
    await settle()
    seen.expectNone('待つ間')
    await held.deliver()
    await expectWritable('p-3', '相手を開けた')
    seen.expectNone('相手を開けた')
    seen.stop()
    expect(typedText()).not.toContain(ADDRESS)
    await recordAllergy()
    expect(server.writes.map((c) => [c.url, c.body.patientId])).toEqual([['/api/patients/p-3/allergies/entries', 'p-3']])
    expect(await go(/患者を探す/), '捨てた登録の確かめが、また出た').toBe(false)
  })

  it('ログアウトできなかった：候補の患者は段のまま', async () => {
    const server = await start()
    server.logout = () => problem(500, 'internal-error')
    await toStage('p-1')
    const seen = undecided('p-1')
    press(button('ログアウト'))
    press(button('入力を捨ててログアウトする'))
    await screen.findByText(/ログアウトできませんでした/)
    await expectStage('p-1', 'ログアウトできなかった')
    seen.expectNone('ログアウトできなかった')
    seen.stop()
  })
})

// ───────── コメントの2：移った後の［基本情報］ ─────────

describe('#1510 コメントの2（HZ-005・患者の識別）：段の間に［入力を捨てて移る］で移った後、［基本情報］を押しても、候補の患者が段なしで開かない', () => {
  it.each<[string, () => Promise<unknown>]>([
    ['［患者を探す］', () => go(/患者を探す/)],
    ['予約一覧', () => go('予約一覧')],
    ['［システムの状態］', async () => {
      press(button('システムの状態'))
      discard()
      await settle()
    }],
    ['F2（患者を探す）', async () => {
      fireEvent.keyDown(window, { key: 'F2' })
      discard()
      await settle()
    }],
    ['［新しい患者を登録する］（登録のやり直し）', () => go('新しい患者を登録する')],
  ])('%s', async (_name, move) => {
    const server = await start()
    await toStage('p-1')
    const seen = undecided('p-1')
    await move()
    expect(leaveDialog()).toBeNull()
    seen.expectNone('移った後')
    await expectNotLoose('p-1', '移った後')
    seen.expectNone('［基本情報］の後')
    seen.stop()
    expect(server.writes).toEqual([])
    // 探して開き直した患者には、今までどおり記録できる
    await search('p-1')
    await expectWritable('p-1', '探して開き直した')
  })
})

/**
 * 移り先が「開いている患者」の組の画面のとき。開いている患者がないと出せない画面なので、組の外へ移ったときだけ候補を閉じる直しでは止まらない。
 * 候補を閉じる・段に留まる・移った先で読むだけにする、のどれでも通る。どの形でも、決めていない候補には書けない。
 * writes：その画面の書き込みを始めるボタン。
 */
const patientScreens: Record<string, { as: Session; nav: string; writes: readonly string[] }> = {
  '医師が［過去の記録］': { as: physician, nav: '過去の記録', writes: ['追記する', 'この追記を訂正する', 'この追記を取消にする'] },
  '医事職員が［結果への対応］': { as: responder, nav: '結果への対応', writes: ['連絡の試みを記録する', '対応済みにする'] },
}

describe('#1510 コメントの2（HZ-005・患者の識別）：段の間に「開いている患者」の組の画面へ移っても、決めていない候補の患者には書けない', () => {
  it.each(Object.keys(patientScreens))('%sへ移る：移った先でも、続けて［基本情報］を押した後でも、候補の患者に書く操作は押せず、段なしで開かない。探して開き直した患者には、移った先で書ける', async (name) => {
    const { as, nav, writes } = patientScreens[name]!
    const pressable = () => writes.filter((w) => enabled().includes(w))
    const read = () => waitFor(() => expect(main().textContent).not.toMatch(/読み込んでいます/))
    const server = await start(as)
    await toStage('p-1')
    const seen = undecided('p-1')
    // 探して開き直すまで、開いている患者は、いるとしても決めていない候補だけ
    const wrote = watchFor(() => (pressable().length === 0 ? null : `［${nav}］で、決めていない候補に書ける（${pressable().join('、')}）`))
    await go(nav)
    expect(leaveDialog()).toBeNull()
    await read()
    await settle()
    wrote.expectNone('移った先')
    seen.expectNone('移った先')
    await expectNotLoose('p-1', '移った先')
    wrote.expectNone('［基本情報］の後')
    seen.expectNone('［基本情報］の後')
    wrote.stop()
    seen.stop()
    expect(server.writes).toEqual([])
    // 対照（止めすぎない。上で見張ったボタンが、この画面に実際に出ることも確かめる）
    await search('p-1')
    await expectWritable('p-1', '探して開き直した')
    await go(nav)
    await waitFor(() => expect(pressable(), '探して開き直した患者の、移った先').toEqual(writes))
  })
})

// ───────── コメントの3：候補を読み込んでいる間の操作 ─────────

describe('#1510 コメントの3（HZ-005・HZ-007・患者の識別）：候補の患者を読み込んでいる間に登録の画面で操作し、後から応答が届いても、候補の患者が段なしで開かない', () => {
  const pendingOpen = async () => {
    const server = await start()
    await toCandidates()
    const held = server.hold('p-1')
    press(button(openButton('p-1')))
    await held.asked()
    return { server, held, seen: undecided('p-1') }
  }

  it('左の列で［入力を捨てて移る］：探す画面のまま、候補の患者に替わらない。［基本情報］を押しても開かない', async () => {
    const { server, held, seen } = await pendingOpen()
    expect(await go(/患者を探す/)).toBe(true)
    await held.deliver()
    expect(screen.getByLabelText('患者ID')).toBeTruthy()
    expect(shown('p-1')).toBe(false)
    expect(comparing()).toBeNull()
    expect(banner().textContent).not.toContain(num7('p-1'))
    await expectNotLoose('p-1', '移った後に届いた')
    seen.expectNone('移った後に届いた')
    seen.stop()
    expect(server.writes).toEqual([])
  })

  it('［入力に戻る］で氏名を消す：候補の患者は開かず、直している入力が残る', async () => {
    const { server, held, seen } = await pendingOpen()
    // 候補の一覧が出た直後の1秒は、帯のボタンの押しを受けない（#820）
    await act(async () => new Promise((r) => setTimeout(r, 1100)))
    press(button('入力に戻る'))
    change(await screen.findByLabelText('氏名（漢字またはアルファベット）*'), '')
    await held.deliver()
    expect(shown('p-1'), '候補の患者が開いた').toBe(false)
    expect((screen.getByLabelText('住所') as HTMLInputElement).value).toBe(ADDRESS)
    await expectNotLoose('p-1', '氏名を消した後に届いた')
    seen.expectNone('氏名を消した後に届いた')
    seen.stop()
    expect(server.writes).toEqual([])
  })

  it('［入力に戻る］で別の人の内容に直す：候補の患者が段なしで開かず、段が出るときは直した内容と並ぶ', async () => {
    const { held, seen } = await pendingOpen()
    await act(async () => new Promise((r) => setTimeout(r, 1100)))
    press(button('入力に戻る'))
    change(await screen.findByLabelText('氏名（漢字またはアルファベット）*'), '架空 直美')
    await held.deliver()
    seen.expectNone('直した後に届いた')
    if (comparing() === null) expect((screen.getByLabelText('氏名（漢字またはアルファベット）*') as HTMLInputElement).value).toBe('架空 直美')
    else expect(comparing()!.textContent).toContain('架空 直美')
    await expectNotLoose('p-1', '直した後に届いた')
    seen.stop()
  })

  it.each<[string, boolean]>([
    ['登録した患者は開ける', true],
    ['登録した患者を開けない（500）', false],
  ])('［別人として登録する］を続けて押す（%s）：候補の応答が登録の応答より先に届いても、候補の患者が段なしで残らない', async (_name, readable) => {
    const { server, held, seen } = await pendingOpen()
    let registered: (r: Response) => void = () => undefined
    server.register = () => new Promise<Response>((r) => void (registered = r))
    await act(async () => new Promise((r) => setTimeout(r, 1100)))
    press(button('別人として登録する'))
    await waitFor(() => expect(server.registrations).toHaveLength(2))
    await held.deliver()
    server.detail = (k) => (k === 'p-9' && !readable ? problem(500, 'internal-error') : undefined)
    seen.expectNone('登録の応答を待つ間')
    await act(async () => registered(json({ patientId: 'p-9', patientNumber: patients['p-9'].patientNumber }, 201)))
    await waitFor(() => expect(main().textContent).toMatch(new RegExp(`登録しました.*${num7('p-9')}`)))
    await settle()
    seen.expectNone('登録の応答の後')
    await expectNotLoose('p-1', '登録の応答の後')
    seen.expectNone('登録の応答の後の［基本情報］まで')
    seen.stop()
    expect(server.writes).toEqual([])
  })

  // 行き先を押した時点で読み込みをやめ、残っても戻さない（#1539 の【画面の設計】(5)。#1510 のときは、残った後に届けば段が出る前提だった）
  it('対照（止めすぎない）：確かめの窓で［この画面に残る］を選んだ後に届いても、候補の一覧のまま（行き先を押した時点で、読み込みをやめている）。もう一度押せば段が出る。続けて別の候補を押したら、後から押した候補の段だけが出る', async () => {
    const { server, held, seen } = await pendingOpen()
    press(within(await navList()).getByRole('button', { name: /患者を探す/ }))
    press(button('この画面に残る', leaveDialog()!))
    await held.deliver()
    await settle()
    await atCandidates()
    expect(main().textContent, '残った後に届いて、段が出た').not.toContain('登録の途中です')
    press(button(openButton('p-1')))
    await expectStage('p-1', '残って、もう一度押した')
    press(button(DIFFERENT))
    await atCandidates()

    const late = server.hold('p-1')
    press(button(openButton('p-1')))
    await late.asked()
    press(button(openButton('p-2')))
    await expectStage('p-2', '後から押した候補')
    await late.deliver()
    await expectStage('p-2', '前の候補が後から届いた')
    seen.expectNone('前の候補が後から届いた')
    seen.stop()
  })
})

// ───────── 受入条件4：段の間に予約を読めない ─────────

describe('#1510 受入条件4（途中で止まった）：段の間に予約を読めないとき、開き直しを頼まない', () => {
  it('読めなかった事実と「先に、同じ人かどうかを決めて」だけを出す（開き直すと、段なしで開くため）。［同じ人だった］の後と、段の外では、次にすることを出す', async () => {
    const server = await start()
    server.appointments = () => problem(500, 'internal-error')
    await toStage('p-1')
    const text = card(/^予約$/).textContent ?? ''
    expect(text).toContain('この患者の予約を読み込めませんでした')
    expect(text).toContain(DECIDE)
    expect(main().textContent, '段の間に、患者を開き直すよう頼んでいる').not.toMatch(/開き直し/)
    press(button(SAME))
    await waitFor(() => expect(comparing()).toBeNull())
    expect(card(/^予約$/).textContent).toMatch(/この患者の予約を読み込めませんでした。.+/)
    await search('p-2')
    await waitFor(() => expect(card(/^予約$/).textContent).toMatch(/この患者の予約を読み込めませんでした。.+/))
  })
})

// ───────── 申し送り E3：［同じ人だった］の続けての押し ─────────

describe('#1510 への申し送り（PR #1509 の動作確認 E3・画面 E1。UI-5-6）：［同じ人だった］の続けての押し', () => {
  it('段が消えて同じ場所に来た［この予約で受け付ける］は、続けての2回目の押しでは開かない。1秒を過ぎて押せば開く（場所が重なることは jsdom では測れない）', async () => {
    await start()
    await toStage('p-1')
    press(button(SAME))
    await waitFor(() => expect(comparing()).toBeNull())
    const accept = () => button('この予約で受け付ける')
    const panel = () => screen.queryByRole('button', { name: '受け付ける' })
    fireEvent.click(accept(), { detail: 2 })
    await settle()
    expect(panel(), 'ダブルクリックの2回目で、受付を作る段が開いた').toBeNull()
    fireEvent.click(accept(), { detail: 1 })
    await settle()
    expect(panel(), 'すぐ後の別の押しで、受付を作る段が開いた').toBeNull()
    await act(async () => new Promise((r) => setTimeout(r, 1100)))
    press(accept())
    await waitFor(() => expect(panel()).not.toBeNull())
  })
})

// ───────── 主な防御を、順番を変えても成り立つかで確かめる（design-and-verification.md 3.5） ─────────

function mulberry32(seed: number): () => number {
  let a = seed >>> 0
  return () => {
    a = (a + 0x6d2b79f5) >>> 0
    let t = a
    t = Math.imul(t ^ (t >>> 15), t | 1)
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61)
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

const opNames = ['別の人', '同じ人', '捨てて移って基本情報', '相手を開けない', '相手を開く', 'ロックして解く', '読み込み中に捨てて移る', '読み込み中にロックして解く', '探して開く', '記録する', '相手を待つ間に同じ人'] as const

describe('#1510 受入条件2・3（患者の識別。順番を変えても成り立つ）', () => {
  // どの操作も1回以上通るよう、初めの1巡は順だけを乱数で決め、残りを乱数で選ぶ。操作の前に要る画面（候補の一覧・段）へは、そのつど進む
  it.each([1510, 5, 20261231])('種 %i：照らし合わせ・ロックと解除・移れない移動・読み込み中の操作・相手を待つ間の［同じ人だった］・記録をどの順でしても、決めていない候補の患者は段なしで開かず、決めた患者から替わらず、記録は決めた（探して開いた）患者にだけ入る', async (seed) => {
    const rand = mulberry32(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(rand() * xs.length)]!
    const order = [...opNames].map((op) => [rand(), op] as const).sort((a, b) => a[0] - b[0]).map(([, op]) => op)
    const server = await start()
    const ops: string[] = []
    const recordedTo: Key[] = []
    /** 登録から開いて、まだ決めていない候補。 */
    let waiting: Candidate | null = null
    /** 決めた・探して開いた患者で、まだ記録していないもの（続けての記録の押しは1秒受けないので、開いた回ごとに1件だけ）。 */
    let open: Key | null = null
    /** 相手を待つ間に［同じ人だった］と決めた患者。遅れた相手の応答が届き終わるまで、途中の一瞬も、ほかの患者に替わらない（PR #1537 の必須。HZ-007）。 */
    let decided: Key | null = null
    const seen = watch(() => waiting)
    const swapped = watchFor(() => {
      const other = decided === null ? undefined : (Object.keys(patients) as Key[]).find((x) => x !== decided && shown(x))
      return other === undefined ? null : `${decided} と決めた後に、${other} が開いた`
    })
    const bringCandidates = async () => {
      if (screen.queryByRole('button', { name: openButton('p-1') }) === null) await toCandidates()
      open = null
    }
    const bringStage = async (k: Candidate) => {
      if (comparing() === null || !shown(k)) {
        await bringCandidates()
        waiting = k
        press(button(openButton(k)))
      }
      waiting = k
      await expectStage(k, ops.join('→'))
    }
    for (let i = 0; i < 16; i++) {
      const op = i < order.length ? order[i]! : pick(opNames)
      const k = op === '相手を開けない' || op === '相手を開く' || op === '相手を待つ間に同じ人' ? 'p-1' : pick(candidates)
      ops.push(`${op}(${k})`)
      const where = `種${seed}：${ops.join('→')}`
      switch (op) {
        case '別の人':
          await bringStage(k)
          press(button(DIFFERENT))
          await atCandidates()
          break
        case '同じ人':
          await bringStage(k)
          waiting = null
          press(button(SAME))
          await expectWritable(k, where)
          open = k
          break
        case '捨てて移って基本情報':
          await bringStage(k)
          expect(await go(/患者を探す/), where).toBe(true)
          break
        case '相手を開けない':
          await bringStage('p-1')
          await failures[pick(Object.keys(failures))]!(server)
          server.detail = () => undefined
          await settle()
          await expectStage('p-1', where)
          break
        case '相手を開く':
          await bringStage('p-1')
          await openLinkedAndDiscard()
          await expectWritable('p-3', where)
          open = 'p-3'
          break
        case 'ロックして解く':
          await bringStage(k)
          await lockByButton()
          await unlock(server)
          await afterUnlock()
          expectInputKeptOrNoticed(where)
          break
        case '読み込み中に捨てて移る':
        case '読み込み中にロックして解く': {
          await bringCandidates()
          waiting = k
          const held = server.hold(k)
          press(button(openButton(k)))
          await held.asked()
          if (op === '読み込み中に捨てて移る') expect(await go(/患者を探す/), where).toBe(true)
          else {
            await lockByButton()
            await unlock(server)
          }
          await held.deliver()
          await afterUnlock()
          break
        }
        case '探して開く':
          await go(/患者を探す/)
          waiting = null
          await search(k)
          await expectWritable(k, where)
          open = k
          break
        case '記録する':
          if (open === null) {
            await go(/患者を探す/)
            waiting = null
            await search(k)
            await expectWritable(k, where)
            open = k
          }
          await recordAllergy()
          recordedTo.push(open)
          open = null
          break
        case '相手を待つ間に同じ人': {
          await bringStage('p-1')
          const held = server.hold('p-3')
          await openLinkedAndDiscard()
          await held.asked()
          await expectStage('p-1', where)
          waiting = null
          decided = 'p-1'
          press(button(SAME))
          await expectWritable('p-1', where)
          await held.deliver(pick([() => json(detailOf('p-3')), () => problem(403, 'access-reason-required'), () => problem(500, 'internal-error')]))
          swapped.expectNone(where)
          await expectWritable('p-1', `${where}→相手の応答が届いた`)
          expect(banner().textContent, `${where}：帯2の患者`).toContain(num7('p-1'))
          expect(screen.queryByRole('dialog'), `${where}：相手を開く理由の窓が出た`).toBeNull()
          expect(main().textContent, where).not.toContain('患者の基本情報を読み込めませんでした')
          decided = null
          open = 'p-1'
          break
        }
      }
      seen.expectNone(where)
      if (waiting !== null && shown(waiting) && comparing() !== null) await expectStage(waiting, where)
      if (op === '捨てて移って基本情報' || op === '読み込み中に捨てて移る' || op.endsWith('ロックして解く')) await expectNotLoose(waiting!, where)
      seen.expectNone(`${where}→［基本情報］`)
      expect(server.writes.map((c) => [c.url, c.body.patientId]), where).toEqual(recordedTo.map((p) => [`/api/patients/${p}/allergies/entries`, p]))
    }
    seen.stop()
    swapped.stop()
    expect(new Set(ops.map((o) => o.split('(')[0]))).toEqual(new Set(opNames))
    expect(recordedTo.length).toBeGreaterThanOrEqual(1)
  })
})
