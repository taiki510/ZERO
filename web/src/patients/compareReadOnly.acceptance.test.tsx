// #1499（リスクA：患者と記録の同一性）の実装前の受入テスト。登録の重複の候補を開いて照らし合わせている間（patients-ui.md 4.3節の「開いて確かめる段」）は、
// 候補の患者のアレルギー・既往歴・他院の処方薬・保険・予約を読むだけにし、書き込みの操作を1つも出さない（来院した人の情報を別人の記録に入れない）。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1499 の受入条件と【画面の設計】（2026-12-30）の1〜4・6節、patients-ui.md 4.3節、hazards.md の HZ-005・HZ-110。
// 継続管理の札（主担当の変更・登録の終了・登録）は、PM の決定（#1499 のコメント、2026-12-30）で受入条件1に足した。この札だけは今の出し方のまま、ボタンを押せない形で出して理由を添える。
// 書き込みの操作は、名前の一覧でなく「出てよいボタンの一覧」で確かめる（名前の違うボタンが足されても見逃さない）。空振りしないよう、検索から開いた同じ患者で、止める操作が全部出ることも確かめる。
// ボタンの名前と応答の形は、今の画面とサーバーのもの。設計の「医療保険を記録する」は、今の画面では［主保険を記録する］。
// 見た目（崩れ・大きさ）は jsdom では測れない。別のタブで同じ患者を開いて記録する道は、画面では止まらない（設計の4節。残る危険）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { json, problem } from '../nextVisit/testkit'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 60000 })

type Json = Record<string, unknown>
type Key = 'p-1' | 'p-2'

// ───────── 架空の患者：カナと生年月日が同じ2人（どちらも重複の候補になる） ─────────

const patients = {
  'p-1': { patientId: 'p-1', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' },
  'p-2': { patientId: 'p-2', patientNumber: '12373', name: '試験　華子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' },
} as const
const keys: readonly Key[] = ['p-1', 'p-2']
const num7 = (k: Key) => patients[k].patientNumber.padStart(7, '0')
const identity = (k: Key) => ({ ...patients[k], hasSameKana: true, hasActiveIdentityLink: false })
const staff = { staffId: 's-1', displayName: '試験 事務' }
const TODAY = '2026-12-06'
const at = '2026-12-01T00:00:00Z'
const recorded = { recordedAt: at, recordedBy: staff }

const detailOf = (k: Key) => ({
  ...identity(k),
  demographicsVersion: { versionId: `v-${k}`, version: 1, changeKind: 'registration', ...recorded },
  postalCode: null, address: null, phone: null, registeredAt: at, registeredBy: staff, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
})

const none = (id: string) => ({ stateEventId: id, confirmedAt: at, confirmedOn: '2026-12-01', confirmedBy: staff, source: 'self_report', lastCheckedOn: '2026-12-02' })
const historyRow = (over: Json) => ({ kind: 'entry_version', version: 1, changeKind: 'created', eventKind: null, retractionReason: null, source: 'self_report', ...recorded, ...over })

/** P1 は薬のアレルギーあり・食物は「なし」・その他は未確認。P2 は食物だけ「なし」。foodOnly は食物だけを見られる職種への応答。 */
function allergiesOf(k: Key, history: boolean, foodOnly: boolean): Json {
  const drug = k === 'p-1' ? [{ entryId: 'al-1', versionId: 'alv-1', version: 1, cause: '架空抗菌薬K', symptom: '発疹', ...recorded }] : []
  const all = [
    { category: 'drug', status: drug.length > 0 ? 'present' : 'unconfirmed', stateEventId: null, noneConfirmation: null, entries: drug },
    { category: 'food', status: 'none_confirmed', stateEventId: `sf-${k}`, noneConfirmation: none(`sf-${k}`), entries: [] },
    { category: 'other', status: 'unconfirmed', stateEventId: null, noneConfirmation: null, entries: [] },
  ]
  const visible = foodOnly ? ['food'] : ['drug', 'food', 'other']
  return {
    patientId: k, readAt: at, visibleCategories: visible, hiddenCategories: ['drug', 'food', 'other'].filter((c) => !visible.includes(c)),
    summary: { overall: foodOnly ? 'none_confirmed_in_visible_scope' : drug.length > 0 ? 'present' : 'unconfirmed', presentCategories: foodOnly || drug.length === 0 ? [] : ['drug'], unconfirmedCategories: foodOnly ? [] : ['other'], noneConfirmedCategories: ['food'], oldestConfirmedOn: null },
    categories: all.filter((c) => visible.includes(c.category)),
    linkedPatients: [],
    history: history ? [historyRow({ category: 'drug', entryId: 'al-0', cause: `架空の履歴の原因${k}`, symptom: null })] : null,
    openToken: `allergy-${k}`,
  }
}

/** P1 は既往の件・服用中と服用終了の他院の薬。P2 はどちらも「なし（確認済み）」。 */
function medicalOf(k: Key, history: boolean): Json {
  const entry = { version: 1, source: 'self_report', endedPeriod: null, lastCheckedOn: '2026-12-02', discontinuedOn: null, discontinuedBy: null, conditionName: null, period: null, note: null, drugName: null, dosage: null, prescriber: null, ...recorded }
  const some = k === 'p-1'
  return {
    patientId: k,
    medicalHistory: some
      ? { status: 'present', stateEventId: null, noneConfirmation: null, entries: [{ ...entry, entryId: 'mh-1', versionId: 'mhv-1', conditionName: '架空の胃潰瘍', period: '2010年' }] }
      : { status: 'none_confirmed', stateEventId: 'sm-2', noneConfirmation: none('sm-2'), entries: [] },
    outsideMedications: some
      ? {
          status: 'active_present', stateEventId: null, noneConfirmation: null,
          activeEntries: [{ ...entry, entryId: 'om-1', versionId: 'omv-1', drugName: '架空錠A', dosage: '朝1錠', prescriber: { kind: 'institution', name: '架空第二医院' } }],
          discontinuedEntries: [{ ...entry, entryId: 'om-2', versionId: 'omv-2', drugName: '架空錠B', prescriber: { kind: 'otc_supplement' }, endedPeriod: '2025年', discontinuedOn: '2026-12-01', discontinuedBy: staff }],
        }
      : { status: 'none_confirmed', stateEventId: 'so-2', noneConfirmation: none('so-2'), activeEntries: [], discontinuedEntries: [] },
    history: history ? [historyRow({ section: 'medical_history', entryId: 'mh-0', conditionName: `架空の履歴の病名${k}` })] : null,
    openToken: `medical-${k}`,
  }
}

const insuredNumber: Record<Key, string> = { 'p-1': '88121', 'p-2': '88232' }
/** 確かめ待ちの訂正がある主保険、公費、確かめ待ちの取り消した主保険。 */
function insurancesOf(k: Key): Json {
  const empty = { insurerNumber: null, insuredSymbol: null, insuredNumber: null, insuredBranch: null, insuredRelationship: null, payerNumber: null, recipientNumber: null, validFrom: '2020-04-01', validTo: '2099-03-31' }
  const version = (id: string, n: number, over: Json) => ({ ...empty, versionId: `${id}-${k}-${n}`, version: n, changeKind: n === 1 ? 'created' : 'updated', status: 'active', reason: null, reviewAcknowledgement: null, changedFields: [], ...recorded, ...over })
  const medical = { insurerNumber: '06000003', insuredSymbol: 'カクウ２', insuredNumber: insuredNumber[k], insuredRelationship: 'insured' }
  const m1 = version('m', 1, { ...medical, insuredNumber: '77001' })
  const m2 = version('m', 2, { ...medical, changedFields: ['insuredNumber'] })
  const public1 = version('e', 1, { payerNumber: '51000008', recipientNumber: '1234566' })
  const r1 = version('r', 1, { ...medical, insuredNumber: '66001' })
  const r2 = version('r', 2, { ...medical, insuredNumber: '66001', changeKind: 'retracted', status: 'retracted', reason: '二重に記録した' })
  const verified = { verifiedOn: '2026-12-01', method: 'online_qualification', ...recorded }
  const item = (id: string, kind: string, versions: Json[], verifications: Json[]) => ({ insuranceId: `${id}-${k}`, kind, currentVersion: versions[0], lastVerification: verifications[0] ?? null, history: { versions, verifications } })
  return { patientId: k, insurances: [item('m', 'medical', [m2, m1], [verified]), item('e', 'public_expense', [public1], []), item('r', 'medical', [r2, r1], [])] }
}

/** 予約の行（開始の時刻で見分ける）と、段の外でその行を選んだときに出る操作と注。 */
const rows = [
  { id: 'today', time: '10:00', over: {}, buttons: ['来院せずにする', '予約を取り消す'], note: null },
  { id: 'past', time: '08:10', over: { serviceDate: '2026-12-01', overdue: true }, buttons: ['来院せずにする', '予約を取り消す'], note: '来院せずにしてから予約なしで受け付けます' },
  { id: 'next', time: '16:20', over: { serviceDate: '2026-12-20' }, buttons: ['予約を取り消す'], note: '予約の日の前は、来院せず・受付はできません' },
  { id: 'noshow', time: '09:30', over: { serviceDate: '2026-12-02', status: 'noshow' }, buttons: ['来院せずを戻す'], note: null },
  { id: 'arrived', time: '11:40', over: { status: 'arrived', encounterId: 'e-1' }, buttons: [], note: '来院した予約は取り消せません' },
  { id: 'mismatch', time: '12:50', over: { status: 'arrived', encounterId: 'e-2', encounterMismatch: true }, buttons: [], note: 'この予約の状態は、受付と食い違っています' },
] as const
const department = { id: 'dep-1', code: '01', name: '内科' }
const appointmentsOf = (k: Key): Json => ({
  serverToday: TODAY,
  items: rows
    .map((r) => ({
      ...identity(k), appointmentId: `a-${k}-${r.id}`, serviceDate: TODAY, startTime: r.time, durationMinutes: 15, department, attendingPhysician: null, kind: 'consultation', status: 'booked', overdue: false,
      encounterId: null, cancelReasonKind: null, hasMemo: false, lastSequence: 1, encounterMismatch: false, mismatchEncounterId: null, ...r.over,
    }))
    .sort((a, b) => `${a.serviceDate}${a.startTime}`.localeCompare(`${b.serviceDate}${b.startTime}`)),
})

/** 継続管理の台帳：P1 は登録あり（主担当あり）、P2 は終えた登録だけ（今は登録なし）。 */
const CARE_SYSTEM = 'https://example.invalid/sid/patient-number'
const nurseA = { staffId: 'st-a', displayName: '試験 看護師A' }
function ledgerOf(k: Key): Json {
  const entry = {
    enrollmentId: `en-${k}`, version: 3, program: 'diabetes', status: 'active', primaryStaffId: 'st-a', primaryStaff: { ...nurseA, roles: ['nurse'], valid: true }, startedAt: '2026-06-01T01:20:00Z', startedBy: staff,
    endedAt: null, endedBy: null, endReason: null, endNote: null, endNoteWithheld: false, openTasks: [],
    primaryStaffChanges: [{ enrollmentVersion: 1, from: null, to: nurseA, changedAt: '2026-06-01T01:20:00Z', changedBy: staff }],
    currentSourceState: 'readable', currentSourceStateText: null, lastSourceState: 'readable', lastSourceStateText: null, sourceStateSince: '2026-12-01',
  }
  return { items: [k === 'p-1' ? entry : { ...entry, status: 'ended', endedAt: '2026-11-20T01:00:00Z', endedBy: staff, endReason: 'transferred' }] }
}

// ───────── 偽のサーバー ─────────

type Call = { method: string; url: string; body: Json }
const LEDGER_SEARCH = '/api/care/enrollments/search'
type CardName = 'アレルギー' | '既往歴' | '保険' | '予約'
type Options = { foodOnly?: boolean; /** 4つの札の読みの答えを差し替える（undefined ならふつうに答える）。 */ read?: (card: CardName, k: Key) => Response | Promise<Response> | undefined; /** 台帳の読みの答えを差し替える。 */ ledger?: (k: Key) => Response | Promise<Response> | undefined }

function fakeServer({ foodOnly = false, read, ledger }: Options = {}): Call[] {
  const calls: Call[] = []
  let made = 0
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      calls.push({ method, url, body })
      if (url === '/api/patients/search') return json({ results: keys.filter((k) => body.patientNumber === undefined || Number(body.patientNumber) === Number(patients[k].patientNumber)).map(identity), truncated: false })
      if (url === '/api/patients' && method === 'POST') return problem(409, 'duplicate-candidates', { candidates: keys.map((k) => ({ ...identity(k), lastVisitDate: null })), truncated: false, visitInfoAvailable: false })
      if (url === LEDGER_SEARCH) {
        const k = keys.find((x) => patients[x].patientNumber === (body.patientKey as Json).value)
        return k === undefined ? json({}, 404) : (ledger?.(k) ?? json(ledgerOf(k)))
      }
      if (method !== 'GET') {
        const n = ++made
        if (/^\/api\/care\/enrollments\/en-p-[12]\/(primary-staff|end)$/.test(url)) return json({ version: 4 })
        if (/\/insurances/.test(url)) return json({ insuranceId: 'm-x', version: { versionId: `new-${n}`, version: 3, recordedBy: staff } }, 201)
        if (/^\/api\/patients\/p-[12]\//.test(url)) return json({ versionId: `new-${n}`, stateEventId: `s-${n}`, recordedBy: staff }, 201)
        if (/^\/api\/appointments\//.test(url)) return json({ appointmentId: 'a-x', status: 'noshow', sequence: 2, lastSequence: 2 }, 201)
        return json({}, 404)
      }
      if (url === '/api/care/conditions') return json({ sourceConfigured: true, sourceKind: 'zero', patientIdentifierSystem: CARE_SYSTEM, repickAfterCloseDays: null, conditions: [], limitations: [], enrollmentsToCheckCount: 0 })
      if (url === '/api/care/staff-candidates') return json({ items: [{ ...nurseA, roles: ['nurse'], isCurrentUser: false }] })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/reception/options') return json({ departments: [department], physicians: [] })
      const m = /^\/api\/patients\/(p-[12])(?:\/([^?]+))?(?:\?(.*))?$/.exec(url)
      if (m === null) return json({}, 404)
      const k = m[1] as Key
      const history = new URLSearchParams(m[3] ?? '').get('include') === 'history'
      switch (m[2]) {
        case undefined:
          return json(detailOf(k))
        case 'encounters/today':
          return json({ patientId: k, serviceDate: TODAY, items: [] })
        case 'allergies':
        case 'allergies/refresh':
          return read?.('アレルギー', k) ?? json(allergiesOf(k, history, foodOnly))
        case 'medical-background':
        case 'medical-background/refresh':
          return read?.('既往歴', k) ?? json(medicalOf(k, history))
        case 'insurances':
          return read?.('保険', k) ?? json(insurancesOf(k))
        case 'appointments':
          return read?.('予約', k) ?? json(appointmentsOf(k))
        default:
          return json({}, 404)
      }
    }),
  )
  return calls
}
/** 患者の記録・予約・台帳への書き込み（患者の検索・台帳の読みと、登録の要求は数えない）。 */
const writes = (calls: readonly Call[]) => calls.filter((c) => c.method !== 'GET' && ![LEDGER_SEARCH, '/api/patients/search', '/api/patients'].includes(c.url))
const registrations = (calls: readonly Call[]) => calls.filter((c) => c.method === 'POST' && c.url === '/api/patients')

// ───────── 職員と画面の操作 ─────────

const basic = ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view']
const allergyRead = ['allergy.record.view', 'allergy.record.food.view']
const allergyWrite = ['allergy.record', 'allergy.record.food']
const insuranceRead = ['insurance.record.view']
const appointmentRead = ['appointment.manage.view']
const everything = [...basic, ...allergyRead, ...allergyWrite, ...insuranceRead, 'insurance.record', ...appointmentRead, 'appointment.manage', 'care.task.read', 'care.enrollment.manage']
const session: Session = { userId: 'dev-x', displayName: '試験 職員', roles: ['clerk'], permissions: [], idleTimeoutSeconds: 600, environment: null }
const show = (permissions: readonly string[] = everything) =>
  render(<Workspace session={{ ...session, permissions: [...permissions] }} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)

const DIFFERENT = '別の人だった：登録に戻る'
const SAME = '同じ人だった：登録をやめる'
const REASON = '今はここで記録・変更できません。先に、同じ人かどうかを決めてください。'
const cardNames: readonly CardName[] = ['アレルギー', '既往歴', '保険', '予約']
const regionNames: Record<CardName, RegExp> = { アレルギー: /^アレルギー/, 既往歴: /^既往歴・他院の処方薬/, 保険: /^保険・資格確認/, 予約: /^予約$/ }
const card = (name: CardName) => screen.getByRole('region', { name: regionNames[name] })
const comparing = () => screen.queryByRole('region', { name: /登録の途中です/ })
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const button = (name: string | RegExp, scope: HTMLElement = document.body) => within(scope).getByRole('button', { name })
const nav = (name: string | RegExp) => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name }))
const settle = () => act(async () => new Promise((r) => setTimeout(r, 20)))
/** 本物のブラウザと同じく、押したボタンにフォーカスを置いてから押す。 */
function press(b: HTMLElement) {
  b.focus()
  fireEvent.click(b, { detail: 1 })
}
const change = (field: HTMLElement, value: string) => fireEvent.change(field, { target: { value } })
const flat = (e: Element) => (e.textContent ?? '').replace(/\s/g, '')

/** 新しい患者の登録で、候補の2人が出る所まで進む。 */
async function toCandidates(): Promise<void> {
  nav('新しい患者を登録する')
  change(await screen.findByLabelText('氏名（漢字またはアルファベット）*'), '試験 花子')
  change(screen.getByLabelText('氏名（カナ）*'), 'シケン ハナコ')
  change(screen.getByLabelText('生年月日*'), '19900202')
  fireEvent.click(screen.getByRole('radio', { name: '女' }))
  press(button('登録する'))
  await atCandidates()
}
async function atCandidates(): Promise<void> {
  await screen.findByRole('button', { name: `患者ID ${num7('p-1')} を開いて確かめる（まだ登録しません）` })
  expect(comparing()).toBeNull()
  expect(screen.getByRole('heading', { name: /まだ登録していません/ })).toBeTruthy()
}
async function openCandidate(k: Key): Promise<void> {
  press(button(`患者ID ${num7(k)} を開いて確かめる（まだ登録しません）`))
  await screen.findByRole('region', { name: /登録の途中です/ })
  expect(banner().textContent).toContain(num7(k))
}
/** 登録と関わりなく、患者を探して開く。 */
async function openBySearch(k: Key): Promise<void> {
  nav(/患者を探す/)
  change(await screen.findByLabelText('患者ID'), patients[k].patientNumber)
  press(button('探す'))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(num7(k)) }), { key: 'Enter' })
  await screen.findByRole('heading', { level: 1, name: new RegExp(`基本情報：${patients[k].name}`) })
}
/** 別人かを見分ける材料（札ごと）。 */
const material: Record<Key, Record<CardName, readonly string[]>> = {
  'p-1': {
    アレルギー: ['架空抗菌薬K', '症状：発疹', 'なし（確認済み）', '確認日 2026/12/01', '未確認（記録がありません）'],
    既往歴: ['架空の胃潰瘍', '2010年', '架空錠A', '朝1錠', '処方元：架空第二医院', '服用終了', '架空錠B', '終了の時期：2025年'],
    保険: ['保険者番号 06000003', '番号 88121', '期間 2020/04/01〜2099/03/31', '期間内', '資格確認：2026/12/01 電子資格確認', '訂正あり（第2版）', 'レセコンとの確かめ待ち：第2版の訂正（番号：77001 → 88121）', '51000008', '取り消した保険', '番号 66001', '二重に記録した'],
    予約: rows.map((r) => r.time),
  },
  'p-2': {
    アレルギー: ['なし（確認済み）', '確認日 2026/12/01', '未確認（記録がありません）'],
    既往歴: ['既往歴　状態：なし（確認済み）', '他院の処方薬　状態：なし（確認済み）', '最終確認 2026/12/02'],
    保険: ['番号 88232', '51000008'],
    予約: rows.map((r) => r.time),
  },
}
/** 4つの札が読めて、見分ける材料が出ている。 */
async function readable(k: Key): Promise<void> {
  await waitFor(() => {
    for (const name of cardNames) for (const text of material[k][name]) expect(flat(card(name)), `${name}の「${text}」`).toContain(text.replace(/\s/g, ''))
  })
}

/** 札の中のボタンの名前（重なりは1つにする）。 */
const buttonsIn = (name: CardName) => [...new Set(within(card(name)).queryAllByRole('button').map((b) => (b.textContent ?? '').trim()))]
/** 読むだけの間に、札に出てよいボタン。 */
const readingButtons = ['履歴を表示', '履歴を閉じる', '読み直す', '畳む', '開く']
/** 札の中に、書き込みに使えるもの（ボタン・入力の欄）が1つもなく、窓も開いていない。 */
function expectReadOnly(where: string): void {
  for (const name of cardNames) {
    expect(buttonsIn(name).filter((b) => !readingButtons.includes(b)), `${where}：${name}の札`).toEqual([])
    for (const role of ['textbox', 'combobox', 'radio', 'checkbox', 'spinbutton']) expect(within(card(name)).queryAllByRole(role), `${where}：${name}の札の入力の欄（${role}）`).toHaveLength(0)
  }
  expect(screen.queryByRole('dialog'), where).toBeNull()
}
/** 止めている理由の文が、本文の先頭に1つだけ、ふつうの文（知らせの形でない）で出ている。 */
function expectReason(name: CardName, where: string): void {
  const found = within(card(name)).queryAllByText(REASON)
  expect(found, `${where}：${name}の札の理由の文`).toHaveLength(1)
  const reason = found[0]!
  expect(reason.closest('[role="alert"], [role="status"], [data-kind]'), `${where}：${name}の理由の文が、知らせの形になっている`).toBeNull()
  const heading = within(card(name)).getAllByRole('heading')[0]!
  expect(heading.compareDocumentPosition(reason) & Node.DOCUMENT_POSITION_FOLLOWING, `${where}：${name}の見出しより後`).toBeTruthy()
  for (const other of card(name).querySelectorAll('table, h3, p, [role="alert"], [role="status"]')) {
    if (other === reason || other.contains(reason) || reason.contains(other)) continue
    expect(reason.compareDocumentPosition(other) & Node.DOCUMENT_POSITION_FOLLOWING, `${where}：${name}の理由の文より前に「${(other.textContent ?? '').slice(0, 30)}」がある`).toBeTruthy()
  }
}
const expectNoReason = (names: readonly CardName[], where: string) => {
  for (const name of names) expect(within(card(name)).queryAllByText(REASON), `${where}：${name}の札`).toHaveLength(0)
}

/** 段の外で出る、札ごとの書き込みの操作（予約の行ごとの操作は rows）。段の中で消えることを空振りさせないための対照。 */
const writingButtons: Record<Key, Record<CardName, readonly string[]>> = {
  'p-1': {
    アレルギー: ['直す', '取り消す', '＋薬のアレルギーを記録する', '＋食物のアレルギーを記録する', '＋その他のアレルギーを記録する', 'なし（確認済み）を記録する', 'なし（確認済み）を記録し直す'],
    既往歴: ['変わりない', '直す', '服用終了にする', '取り消す', '＋既往を記録する', '＋他院の薬を記録する'],
    保険: ['主保険を記録する', '公費を記録する', '資格確認を記録する', '直す', '取り消す', '食い違いを確かめたと記録する'],
    予約: ['予約を作る'],
  },
  'p-2': {
    アレルギー: ['＋薬のアレルギーを記録する', '＋食物のアレルギーを記録する', '＋その他のアレルギーを記録する', 'なし（確認済み）を記録する', 'なし（確認済み）を記録し直す'],
    既往歴: ['変わりない', 'なし（確認済み）を記録し直す', '＋既往を記録する', '＋他院の薬を記録する'],
    保険: ['主保険を記録する', '公費を記録する', '資格確認を記録する', '直す', '取り消す', '食い違いを確かめたと記録する'],
    予約: ['予約を作る'],
  },
}
const allWriting = [...new Set([...keys.flatMap((k) => cardNames.flatMap((n) => writingButtons[k][n])), ...rows.flatMap((r) => r.buttons)])]
const selectRow = (time: string) => fireEvent.click(within(card('予約')).getByRole('row', { name: new RegExp(time) }))
const rowActions = () => within(card('予約')).getByRole('group', { name: '選んだ予約の操作' })
/** 段の外：止めていた操作がすべて出て、理由の文はない。予約の行を1件ずつ選ぶと、その行の操作と注が出る。 */
function expectWritable(k: Key, where: string): void {
  expectNoReason(cardNames, where)
  for (const name of cardNames) for (const b of writingButtons[k][name]) expect(buttonsIn(name), `${where}：${name}の札`).toContain(b)
  for (const r of rows) {
    selectRow(r.time)
    expect(within(rowActions()).queryAllByRole('button').map((b) => b.textContent), `${where}：${r.time} の予約`).toEqual([...r.buttons])
    if (r.note !== null) expect(rowActions().textContent, `${where}：${r.time} の予約の注`).toContain(r.note)
  }
}

// 継続管理の札は、4つの札と違い、ボタンを出したまま押せなくし、ボタンごとに理由を添える（今の blockedReason の出し方。PM の決定）
const CARE_REASON = '先に、同じ人かどうかを決めてください。'
const careCard = () => screen.getByRole('region', { name: '継続管理' })
const careReading: Record<Key, readonly string[]> = {
  'p-1': ['糖尿病の台帳：登録あり', '主担当', '試験看護師A（看護師）', '主担当の履歴（1件）'],
  'p-2': ['糖尿病の台帳：登録なし', '終えた登録', '理由：他院へ移った'],
}
const careWriting: Record<Key, readonly string[]> = { 'p-1': ['主担当を変える', '登録を終える'], 'p-2': ['確かめて台帳に登録する'] }
const careReadable = (k: Key) =>
  waitFor(() => {
    for (const text of careReading[k]) expect(flat(careCard()), `継続管理の「${text}」`).toContain(text)
  })
/** 読むだけのボタンを除いた、札の中のボタン（名前の違う書き込みの操作が足されても拾う）。 */
const careWrites = () => within(careCard()).queryAllByRole('button').filter((b) => !/^(読み直す|主担当の履歴（\d+件）|終えた登録をすべて見る（\d+件）|いちばん新しい登録だけを見る)$/.test((b.textContent ?? '').trim())) as HTMLButtonElement[]
/** 段の間：台帳の書き込みの操作はどれも押せず、それぞれに理由が付く。押しても窓は開かない。 */
function expectCareBlocked(k: Key, where: string): void {
  expect(careWrites().map((b) => b.textContent), where).toEqual([...careWriting[k]])
  for (const b of careWrites()) {
    expect(b.disabled, `${where}：継続管理の［${b.textContent}］が押せる`).toBe(true)
    expect(document.getElementById(b.getAttribute('aria-describedby') ?? '')?.textContent ?? '', `${where}：［${b.textContent}］の理由`).toContain(CARE_REASON)
    press(b)
    expect(screen.queryByRole('dialog'), `${where}：［${b.textContent}］で窓が開いた`).toBeNull()
  }
}
/** 段の外：同じ操作が押せて、理由は出ない。 */
function expectCareWritable(k: Key, where: string): void {
  expect(careWrites().map((b) => [b.textContent, b.disabled]), where).toEqual(careWriting[k].map((name) => [name, false]))
  expect(careCard().textContent, where).not.toContain(CARE_REASON)
}

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

// ───────── 受入条件1・2：段の間は読むだけ ─────────

describe('#1499 受入条件1・2（HZ-005・患者の識別）：照らし合わせの段では、候補の患者の4つの札を読むだけにする', () => {
  it.each(keys)('%s：アレルギー・既往歴・他院の処方薬・保険・予約の書き込みの操作が1つも出ず、理由の文が4つの札の先頭に出る。見分ける材料は全部読める（検索から開いた同じ患者には、止めた操作が全部出る）', async (k) => {
    const calls = fakeServer()
    show()
    await openBySearch(k)
    await readable(k)
    expectWritable(k, '検索から開いた（対照）')

    await toCandidates()
    await openCandidate(k)
    await readable(k)
    expectReadOnly('段を出した直後')
    for (const name of cardNames) expectReason(name, '段を出した直後')
    expect(writes(calls)).toEqual([])
  })

  it('予約の行を1件ずつ選んでも（クリック・Enter・ダブルクリック）、選んだ行の識別は出るが、操作も「操作の注」も出ない（予約済み・過ぎた日・先の日・来院せず・来院済み・食い違い）', async () => {
    const calls = fakeServer()
    show()
    await toCandidates()
    await openCandidate('p-1')
    await readable('p-1')
    for (const r of rows) {
      selectRow(r.time)
      const line = within(card('予約')).getByRole('row', { name: new RegExp(r.time) })
      fireEvent.keyDown(line, { key: 'Enter' })
      fireEvent.doubleClick(line)
      await settle()
      expect(flat(card('予約')), `${r.time} を選んだ`).toMatch(new RegExp(`選んだ行：[^選]*${r.time}`))
      expectReadOnly(`${r.time} の予約を選んだ`)
      for (const { note } of rows) if (note !== null) expect(card('予約').textContent, `${r.time} を選んだ：段でできない操作を頼む注`).not.toContain(note)
      expectReason('予約', `${r.time} の予約を選んだ`)
    }
    expect(writes(calls)).toEqual([])
  })

  it('履歴は段の間も読める（アレルギー・既往歴・保険）。開いた後も読むだけのまま', async () => {
    const calls = fakeServer()
    show()
    await toCandidates()
    await openCandidate('p-1')
    await readable('p-1')
    for (const name of ['アレルギー', '既往歴', '保険'] as const) press(button('履歴を表示', card(name)))
    await waitFor(() => expect(card('アレルギー').textContent).toContain('架空の履歴の原因p-1'))
    await waitFor(() => expect(card('既往歴').textContent).toContain('架空の履歴の病名p-1'))
    expect(within(card('保険')).getByRole('region', { name: '保険の履歴' }).textContent).toContain('訂正（番号）')
    expectReadOnly('履歴を開いた')
    expect(writes(calls)).toEqual([])
  })

  it('途中で止まった（読み込み中・読めなかった・読み直した）：どの間も理由の文が出て、書き込みの操作は一瞬も出ない', async () => {
    const waiting: ((r: Response) => void)[] = []
    let held = true
    const calls = fakeServer({ read: () => (held ? new Promise<Response>((r) => void waiting.push(r)) : undefined) })
    show()
    await toCandidates()
    // 開く前から見張り、描いてすぐ消えたボタンも拾う（最初の描画から書けないこと。設計の3節）
    const flashed: string[] = []
    const watch = new MutationObserver((records) => {
      for (const added of records.flatMap((r) => [...r.addedNodes])) {
        if (!(added instanceof Element)) continue
        for (const b of [added, ...added.querySelectorAll('button')]) if (b instanceof HTMLButtonElement && allWriting.includes((b.textContent ?? '').trim())) flashed.push(b.textContent ?? '')
      }
    })
    watch.observe(document.body, { childList: true, subtree: true })
    await openCandidate('p-1')
    await waitFor(() => expect(waiting.length).toBeGreaterThanOrEqual(4))
    for (const name of cardNames) expect(card(name).textContent, name).toMatch(/読み込んでいます/)
    expectReadOnly('読み込み中')
    for (const name of cardNames) expectReason(name, '読み込み中')

    await act(async () => waiting.splice(0).forEach((answer) => answer(json({}, 500))))
    await waitFor(() => {
      for (const name of cardNames) expect(card(name).textContent, name).toMatch(/読み込めなかった|読み込めませんでした/)
    })
    expectReadOnly('読めなかった')
    for (const name of cardNames) expectReason(name, '読めなかった')

    held = false
    for (const name of ['アレルギー', '既往歴', '保険'] as const) press(button('読み直す', card(name)))
    await waitFor(() => {
      for (const name of ['アレルギー', '既往歴', '保険'] as const) for (const text of material['p-1'][name]) expect(flat(card(name)), name).toContain(text.replace(/\s/g, ''))
    })
    expectReadOnly('読み直した後')
    for (const name of cardNames) expectReason(name, '読み直した後')
    await settle()
    watch.disconnect()
    expect(flashed).toEqual([])
    expect(writes(calls)).toEqual([])
  })

  it('止めないもの（設計の4節）：同一人物の疑いの印は、段の間も付けられる', async () => {
    fakeServer()
    show()
    await toCandidates()
    await openCandidate('p-1')
    expect(button('同一人物の疑いの印を付ける').hasAttribute('disabled')).toBe(false)
  })
})

// ───────── 受入条件1（PM の決定で足した分）：継続管理の札 ─────────

describe('#1499 受入条件1（継続管理の札。HZ-005・患者の識別）：照らし合わせの段の間は、候補の患者の台帳を書き換えられない', () => {
  it.each<[string, Key]>([
    ['台帳に登録のある候補（主担当を変える・登録を終える）', 'p-1'],
    ['登録を終えた候補（確かめて台帳に登録する）', 'p-2'],
  ])('%s：書き込みの操作はどれも押せず、理由が付き、押しても窓が開かない。台帳は読める（検索から開いた同じ患者では押せる）', async (_which, k) => {
    const calls = fakeServer()
    show()
    await openBySearch(k)
    await careReadable(k)
    expectCareWritable(k, '検索から開いた（対照）')

    await toCandidates()
    await openCandidate(k)
    await careReadable(k)
    expectCareBlocked(k, '段を出した直後')
    if (k === 'p-1') {
      press(button('主担当の履歴（1件）', careCard()))
      expect(flat(within(careCard()).getByRole('list', { name: '主担当の履歴' }))).toContain('登録のとき：試験看護師A')
      expectCareBlocked(k, '主担当の履歴を開いた')
    }
    await settle()
    expect(writes(calls)).toEqual([])
  })

  it('途中で止まった（読み込み中・読めなかった・読み直した）：どの間も台帳の書き込みの操作は押せない', async () => {
    const waiting: ((r: Response) => void)[] = []
    let held = true
    const calls = fakeServer({ ledger: () => (held ? new Promise<Response>((r) => void waiting.push(r)) : undefined) })
    show()
    await toCandidates()
    await openCandidate('p-1')
    await waitFor(() => expect(waiting).toHaveLength(1))
    expect(careCard().textContent).toContain('読み込んでいます')
    expect(careWrites().filter((b) => !b.disabled)).toEqual([])
    await act(async () => waiting.splice(0).forEach((answer) => answer(json({}, 500))))
    await waitFor(() => expect(careCard().textContent).toContain('読み込めませんでした'))
    expect(careWrites().filter((b) => !b.disabled)).toEqual([])
    held = false
    press(button('読み直す', careCard()))
    await careReadable('p-1')
    expectCareBlocked('p-1', '読み直した後')
    expect(writes(calls)).toEqual([])
  })

  it('受入条件3：［同じ人だった］の後は、段の間に頼んだ台帳の読みが後から届いても押せる。主担当の変更と登録の終了は、開いている患者の登録へ、その患者として送る', async () => {
    const waiting: (() => void)[] = []
    let held = true
    const calls = fakeServer({ ledger: (k) => (held ? new Promise<Response>((r) => void waiting.push(() => r(json(ledgerOf(k))))) : undefined) })
    show()
    await toCandidates()
    await openCandidate('p-1')
    await waitFor(() => expect(waiting).toHaveLength(1))
    press(button(SAME))
    await waitFor(() => expect(comparing()).toBeNull())
    held = false
    await act(async () => waiting.splice(0).forEach((answer) => answer()))
    await careReadable('p-1')
    expectCareWritable('p-1', '同じ人と決めた後')

    press(button('主担当を変える', careCard()))
    let dialog = await screen.findByRole('dialog', { name: '主担当を変える' })
    change(within(dialog).getByRole('combobox', { name: /^新しい主担当/ }), 'none')
    press(button('主担当を変える', dialog))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await careReadable('p-1')
    press(button('登録を終える', careCard()))
    dialog = await screen.findByRole('dialog', { name: '台帳の登録を終える' })
    fireEvent.click(within(dialog).getByRole('radio', { name: '他院へ移った' }))
    press(button('登録を終える', dialog))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const patientKey = { system: CARE_SYSTEM, value: patients['p-1'].patientNumber }
    expect(writes(calls).map((c) => [c.url, c.body.patientKey])).toEqual([
      ['/api/care/enrollments/en-p-1/primary-staff', patientKey],
      ['/api/care/enrollments/en-p-1/end', patientKey],
    ])
  })

  it.each(keys)('権限がない（台帳を見るだけの職員。%s）：書き込みの操作は出ず、「決めれば書ける」と読ませる理由も出さない', async (k) => {
    fakeServer()
    show([...basic, 'care.task.read'])
    await toCandidates()
    await openCandidate(k)
    await careReadable(k)
    expect(careWrites()).toEqual([])
    expect(careCard().textContent).not.toContain(CARE_REASON)
  })
})

// ───────── 権限がない ─────────

describe('#1499 受入条件1（権限がない。設計の2節）：書く権限のない札には理由の文を出さない（決めれば書けると読ませない）', () => {
  const nutrition = ['appointment.manage.nutrition', 'appointment.manage.nutrition.view']
  it.each<[string, readonly string[], readonly CardName[], Options]>([
    ['アレルギー・既往歴を見るだけの職員', [...basic, ...allergyRead, ...insuranceRead, 'insurance.record', ...appointmentRead, 'appointment.manage'], ['保険', '予約'], {}],
    ['保険を見るだけの職員', [...basic, ...allergyRead, ...allergyWrite, ...insuranceRead, ...appointmentRead, 'appointment.manage'], ['アレルギー', '既往歴', '予約'], {}],
    ['予約を見るだけの職員', [...basic, ...allergyRead, ...allergyWrite, ...insuranceRead, 'insurance.record', ...appointmentRead], ['アレルギー', '既往歴', '保険'], {}],
    ['食物のアレルギーと栄養指導の予約だけを書ける職員（既往歴・保険は「この職種では表示しない」）', [...basic, 'allergy.record.food', 'allergy.record.food.view', ...nutrition], ['アレルギー', '予約'], { foodOnly: true }],
    ['どれも書けない職員', [...basic, ...allergyRead, ...insuranceRead, ...appointmentRead], [], {}],
  ])('%s', async (_who, permissions, withReason, options) => {
    const calls = fakeServer(options)
    show(permissions)
    await toCandidates()
    await openCandidate('p-1')
    await waitFor(() => expect(card('アレルギー').textContent).toContain('なし（確認済み）'))
    await waitFor(() => expect(card('予約').textContent).toContain('10:00'))
    if (options.foodOnly === true) for (const name of ['既往歴', '保険'] as const) expect(card(name).textContent).toContain('この職種では表示しない')
    else await readable('p-1')
    selectRow('10:00')
    expectReadOnly('段の間')
    for (const name of withReason) expectReason(name, '書ける札')
    expectNoReason(cardNames.filter((n) => !withReason.includes(n)), '書けない札')
    expect(writes(calls)).toEqual([])
  })
})

// ───────── 受入条件3：段を終えた後 ─────────

describe('#1499 受入条件3（状態の移り変わり）：段を終えた後は、今までどおり記録できる', () => {
  it('［同じ人だった］：止めていた操作がすべて出て理由の文が消え、フォーカスは画面の見出しに移る。4つの札の記録は、開いている患者の口へ、その患者として送る', async () => {
    const calls = fakeServer()
    show()
    await toCandidates()
    await openCandidate('p-1')
    await readable('p-1')
    selectRow('10:00')
    press(button(SAME))
    await waitFor(() => expect(comparing()).toBeNull())
    expect(document.activeElement).toBe(screen.getByRole('heading', { level: 1, name: /基本情報：試験　花子/ }))
    // 段の間に選んだ行のまま、その行の操作が出る
    expect(within(rowActions()).getAllByRole('button').map((b) => b.textContent)).toEqual(['来院せずにする', '予約を取り消す'])
    expectWritable('p-1', '同じ人と決めた後')
    expect(writes(calls)).toEqual([])

    press(button('＋薬のアレルギーを記録する'))
    change(within(card('アレルギー')).getByRole('textbox', { name: /^原因/ }), '架空の薬C')
    press(button('記録する', card('アレルギー')))
    await within(card('アレルギー')).findByText(/薬のアレルギーを記録しました/)
    press(within(card('保険')).getAllByRole('button', { name: '取り消す' })[0]!)
    let dialog = await screen.findByRole('dialog', { name: '主保険を取り消す' })
    change(within(dialog).getByRole('textbox', { name: /^理由/ }), '二重に記録した')
    press(button('取り消す', dialog))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    selectRow('10:00')
    press(button('来院せずにする', rowActions()))
    dialog = await screen.findByRole('dialog', { name: '来院せずにする' })
    press(button('来院せずにする', dialog))
    await waitFor(() => expect(writes(calls)).toHaveLength(3))
    // アレルギーの結果が届いた直後の1秒は、既往歴の札の続けての押しも受けない（#820）。間を置いて押す
    await act(async () => new Promise((r) => setTimeout(r, 1100)))
    press(within(card('既往歴')).getAllByRole('button', { name: '変わりない' })[0]!)
    await waitFor(() => expect(writes(calls)).toHaveLength(4))
    expect(writes(calls).map((c) => [c.url, c.body.patientId])).toEqual([
      ['/api/patients/p-1/allergies/entries', 'p-1'],
      ['/api/patients/p-1/insurances/m-p-1/retraction', 'p-1'],
      ['/api/appointments/a-p-1-today/no-show', 'p-1'],
      ['/api/patients/p-1/medical-background/entries/mh-1/reconfirmation', 'p-1'],
    ])
  })

  it('段の間に頼んだ読みが［同じ人だった］の後に届いても、そこから書ける（段の間の止め方が残らない）', async () => {
    const waiting: (() => void)[] = []
    const answers: Record<CardName, (k: Key) => Json> = { アレルギー: (k) => allergiesOf(k, false, false), 既往歴: (k) => medicalOf(k, false), 保険: insurancesOf, 予約: appointmentsOf }
    fakeServer({ read: (name, k) => new Promise<Response>((r) => void waiting.push(() => r(json(answers[name](k))))) })
    show()
    await toCandidates()
    await openCandidate('p-1')
    await waitFor(() => expect(waiting.length).toBeGreaterThanOrEqual(4))
    press(button(SAME))
    await waitFor(() => expect(comparing()).toBeNull())
    expectNoReason(cardNames, '同じ人と決めた後の読み込み中')
    await act(async () => waiting.splice(0).forEach((answer) => answer()))
    await readable('p-1')
    expectWritable('p-1', '後から届いた')
  })

  it('［別の人だった］：1回押せば、知らせも窓も出さずにそのまま候補へ戻り、登録の入力は残る。続けて開いた別の候補も読むだけで、前の候補の内容は出ない', async () => {
    const calls = fakeServer()
    show()
    await toCandidates()
    await openCandidate('p-1')
    await readable('p-1')
    selectRow('10:00')
    press(button(DIFFERENT))
    await atCandidates()
    expect(screen.queryByRole('dialog')).toBeNull()
    const said = screen.getByRole('main').textContent ?? ''
    expect(said).toContain('開いて確かめた：別の人')
    expect(said).not.toMatch(/記録していない入力|分かっていません|記録されたかもしれません|登録には戻っていません/)
    expect(banner().textContent).toContain('新しい患者を登録しています')

    await openCandidate('p-2')
    await readable('p-2')
    expectReadOnly('2人目の候補')
    for (const name of cardNames) expectReason(name, '2人目の候補')
    const shown = cardNames.map((n) => card(n).textContent).join('')
    for (const text of ['架空抗菌薬K', '架空の胃潰瘍', '架空錠A', '88121', num7('p-1')]) expect(shown).not.toContain(text)

    press(button(DIFFERENT))
    await atCandidates()
    press(button('別人として登録する'))
    await waitFor(() => expect(registrations(calls)).toHaveLength(2))
    const [first, second] = registrations(calls)
    for (const field of ['requestId', 'name', 'nameKana', 'birthDate', 'sex']) expect(second!.body[field], field).toEqual(first!.body[field])
    expect(writes(calls)).toEqual([])
  })

  it('段のまま左の列で移る：確かめは「登録の途中です」の1つだけ。残れば段も読むだけのまま、捨てれば移る。その患者を探して開き直すと記録できる', async () => {
    const calls = fakeServer()
    show()
    await toCandidates()
    await openCandidate('p-1')
    await readable('p-1')
    const leave = async () => {
      nav(/患者を探す/)
      const dialog = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
      expect(dialog.textContent).toContain('登録の途中です')
      expect(dialog.textContent).not.toMatch(/記録していない入力|分かっていません|もう一度同じ操作/)
      return dialog
    }
    press(button('この画面に残る', await leave()))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(comparing()).not.toBeNull()
    expectReadOnly('残った後')
    press(button('入力を捨てて移る', await leave()))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(await screen.findByLabelText('患者ID')).toBeTruthy()

    await openBySearch('p-1')
    await readable('p-1')
    expectWritable('p-1', '開き直した後')
    expect(writes(calls)).toEqual([])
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

type Op = '登録する' | '候補を開く' | '別の人' | '同じ人' | '捨てて移る' | '探して開く' | '記録する'
type WithPatient = { at: 'comparing' | 'open'; k: Key; written: boolean }
type State = { at: 'none' | 'candidates' } | WithPatient
const possible = (s: State): Op[] => {
  switch (s.at) {
    case 'none':
      return ['登録する', '探して開く']
    case 'candidates':
      return ['候補を開く', '捨てて移る']
    case 'comparing':
      return ['別の人', '同じ人', '捨てて移る']
    case 'open':
      return s.written ? ['登録する', '探して開く'] : ['登録する', '探して開く', '記録する']
  }
}

describe('#1499 受入条件1・3（患者の識別。順番を変えても成り立つ）', () => {
  // 7つの操作を1回以上通るよう、初めの手順は決めておき、残りを乱数で選ぶ
  const opening: readonly Op[] = ['登録する', '候補を開く', '別の人', '候補を開く', '同じ人', '記録する', '登録する', '候補を開く', '捨てて移る', '探して開く', '記録する']
  it.each([1499, 5, 20261230])('種 %i：登録・候補を開く・別の人・同じ人・捨てて移る・探して開く・記録するをどの順でしても、段の間は4つの札が読むだけで継続管理の操作も押せず、記録は段の外で開いている患者にだけ入る', async (seed) => {
    const rand = mulberry32(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(rand() * xs.length)]!
    const calls = fakeServer()
    show()
    const ops: string[] = []
    const done = new Set<Op>()
    const recordedTo: Key[] = []
    const compared = new Set<Key>()
    let state: State = { at: 'none' }
    for (let i = 0; i < 20; i++) {
      const op: Op = i < opening.length ? opening[i]! : pick(possible(state))
      const k = pick(keys)
      ops.push(op === '候補を開く' || op === '探して開く' ? `${op}(${k})` : op)
      const where = `種${seed}：${ops.join('→')}`
      switch (op) {
        case '登録する':
          await toCandidates()
          state = { at: 'candidates' }
          break
        case '候補を開く':
          await openCandidate(k)
          state = { at: 'comparing', k, written: false }
          break
        case '別の人':
          press(button(DIFFERENT))
          await atCandidates()
          state = { at: 'candidates' }
          break
        case '同じ人':
          press(button(SAME))
          await waitFor(() => expect(comparing()).toBeNull())
          state = { ...(state as WithPatient), at: 'open' }
          break
        case '捨てて移る':
          nav(/患者を探す/)
          press(button('入力を捨てて移る', await screen.findByRole('dialog')))
          await screen.findByLabelText('患者ID')
          state = { at: 'none' }
          break
        case '探して開く':
          await openBySearch(k)
          state = { at: 'open', k, written: false }
          break
        case '記録する': {
          const open = state as WithPatient
          press(button('＋薬のアレルギーを記録する'))
          change(within(card('アレルギー')).getByRole('textbox', { name: /^原因/ }), `架空の薬${i}`)
          press(button('記録する', card('アレルギー')))
          await within(card('アレルギー')).findByText(/薬のアレルギーを記録しました/)
          recordedTo.push(open.k)
          state = { ...open, written: true }
          break
        }
      }
      done.add(op)
      expect(comparing() !== null, where).toBe(state.at === 'comparing')
      if (state.at === 'comparing' || state.at === 'open') {
        await readable(state.k)
        await careReadable(state.k)
        expect(banner().textContent, where).toContain(num7(state.k))
        if (state.at === 'comparing') {
          compared.add(state.k)
          expectCareBlocked(state.k, where)
          selectRow('10:00')
          expectReadOnly(where)
          for (const name of cardNames) expectReason(name, where)
        } else {
          expectCareWritable(state.k, where)
          expectNoReason(cardNames, where)
          for (const name of cardNames) for (const b of writingButtons[state.k][name]) expect(buttonsIn(name), `${where}：${name}の札`).toContain(b)
        }
      }
      expect(writes(calls).map((c) => [c.url, c.body.patientId]), where).toEqual(recordedTo.map((p) => [`/api/patients/${p}/allergies/entries`, p]))
    }
    expect(done.size).toBe(7)
    expect(compared.size, '登録のある候補も、ない候補も照らし合わせた').toBe(2)
    expect(recordedTo.length).toBeGreaterThanOrEqual(2)
  })
})
