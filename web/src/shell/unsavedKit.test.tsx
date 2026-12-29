// #1386（リスクA）の実装前の受入テストの共通の部品。qa が書いた。架空の患者だけを使う（問診の部品 questionnaires/testkit.test.tsx の3人）。
// 問診・予診の偽のサーバーに、アレルギー・既往歴・他院の処方薬の読み書き（patient-background.md 6・7節）、継続管理の作業（care-followup.md 8節）、設定の3画面の口を足す。
// ファイルの名前が *.test.tsx なのは testkit.test.tsx と同じ理由（CI が、ほかの名前の試験の部品を実装と数えるため）。末尾に部品自身の試験を置く。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { asAdmin } from '../questionnaires/itemsKit.test'
import { doctor, jst, nav, openFromReception, people, problem, reply, visits, type EncounterKey, type Json, type Server } from '../questionnaires/testkit.test'
import { statusLabels } from '../reception/format'
import { clockAt, nurseA, physicianA, servePreinterviews, type Kit } from '../records/preinterviewEditKit.test'

export { asAdmin }

// ---- 職員 ----

const background = ['allergy.record', 'allergy.record.food', 'allergy.record.food.view']
export const clinicNurse: Session = {
  ...nurseA,
  permissions: [...nurseA.permissions, ...background, 'patient.register', 'care.task.read', 'care.extraction.run', 'care.task.handle', 'care.enrollment.manage', 'lab_result.import', 'lab_result.import.view'],
}
export const clinicDoctor: Session = { ...physicianA, permissions: [...physicianA.permissions, ...background] }

// ---- 偽のサーバー ----

/** 前の答え方の前に、1つの口の答えを足す（後から足したものを先に見る）。 */
export function before(server: Server, answer: Server['first']): void {
  const rest = server.first
  server.first = (c) => answer(c) ?? rest(c)
}
/** 書き込みの要求（方法と口だけ）。継続管理の抽出と対象の検索は、画面を開くと出る POST（読み）なので数えない。 */
export const writes = (server: Server) => server.calls.filter((c) => c.method !== 'GET' && !/^\/api\/care\/(extraction-runs|enrollments\/search)/.test(c.path)).map((c) => `${c.method} ${c.path}`)

type Entry = Json & { entryId: string; versionId: string; version: number }
type Background = { allergies: (Entry & { category: string })[]; history: Entry[]; outside: Entry[] }
const recorded = { recordedAt: jst('09:00'), recordedBy: doctor }

function serveBackground(server: Server): void {
  const at: Record<string, Background> = {}
  for (const id of Object.keys(people))
    at[id] = {
      allergies: [{ entryId: `al-${id}`, versionId: `alv-${id}`, version: 1, category: 'drug', cause: '架空抗菌薬K', symptom: '発疹', ...recorded }],
      history: [{ entryId: `mh-${id}`, versionId: `mhv-${id}`, version: 1, conditionName: '架空の胃潰瘍', period: '2010年', note: null, source: 'self_report', ...recorded }],
      outside: [],
    }
  let sequence = 0
  const answer = (versionId: string) => ({ versionId, stateEventId: `s-${++sequence}`, recordedBy: doctor })
  before(server, (c) => {
    const read = /^\/api\/patients\/(p-[123])\/(allergies|medical-background)(\/refresh)?$/.exec(c.path)
    if (read !== null && c.method === 'GET') {
      const [, patientId, kind] = read
      const b = at[patientId!]!
      if (kind === 'allergies') {
        const of = (category: string) => b.allergies.filter((e) => e.category === category)
        const present = ['drug', 'food', 'other'].filter((x) => of(x).length > 0)
        return reply({
          patientId, readAt: jst('10:00'), visibleCategories: ['drug', 'food', 'other'], hiddenCategories: [],
          summary: { overall: 'present', presentCategories: present, unconfirmedCategories: ['drug', 'food', 'other'].filter((x) => !present.includes(x)), noneConfirmedCategories: [], oldestConfirmedOn: null },
          categories: ['drug', 'food', 'other'].map((category) => ({ category, status: of(category).length > 0 ? 'present' : 'unconfirmed', stateEventId: null, stateVersion: 0, noneConfirmation: null, entries: of(category) })),
          linkedPatients: [], history: null, openToken: `allergy-${patientId}`,
        })
      }
      return reply({
        patientId,
        medicalHistory: { status: b.history.length > 0 ? 'present' : 'unconfirmed', stateEventId: null, noneConfirmation: null, entries: b.history },
        outsideMedications: { status: b.outside.length > 0 ? 'active_present' : 'unconfirmed', stateEventId: null, noneConfirmation: null, activeEntries: b.outside, discontinuedEntries: [] },
        history: null, openToken: `medical-${patientId}`,
      })
    }
    const write = /^\/api\/patients\/(p-[123])\/(allergies|medical-background)\/(.+)$/.exec(c.path)
    if (write === null || c.method !== 'POST') return undefined
    const [, patientId, kind, rest] = write
    if (c.body.patientId !== patientId) return problem(409, 'patient-mismatch')
    const b = at[patientId!]!
    const created = /^(?:(medical-history|outside-medications)\/)?entries$/.exec(rest!)
    if (created !== null) {
      const n = ++sequence
      const { requestId: _requestId, patientId: _patientId, ...content } = c.body
      const entry = { ...content, entryId: `new-${n}`, versionId: `newv-${n}`, version: 1, ...recorded }
      if (kind === 'allergies') b.allergies.push(entry as unknown as Entry & { category: string })
      else (created[1] === 'medical-history' ? b.history : b.outside).push(entry)
      return reply(answer(entry.versionId), 201)
    }
    const corrected = /^entries\/([^/]+)\/versions$/.exec(rest!)
    const entry = [...b.allergies, ...b.history, ...b.outside].find((e) => e.entryId === corrected?.[1])
    if (entry === undefined) return problem(404, 'not-found')
    if (entry.versionId !== c.body.expectedVersionId) return problem(409, 'version-conflict')
    const { expectedVersionId: _expected, patientId: _p, ...content } = c.body
    Object.assign(entry, content, { version: entry.version + 1, versionId: `${entry.versionId}+` })
    return reply(answer(entry.versionId), 201)
  })
}

const SYSTEM = 'https://example.invalid/sid'
export const careTaskPatient = { name: '架空　秋子', number: 'P-0003' }
function serveCare(server: Server): void {
  const patient = {
    patientKey: { system: SYSTEM, value: careTaskPatient.number }, readable: true, unreadableReason: null, name: careTaskPatient.name, kana: 'カクウ　アキコ', birthDate: '1975-06-15', age: 51, gender: 'female', sourceState: 'readable',
  }
  const row = {
    taskId: 't-3', version: 3, kind: 'missed_lab_follow_up', status: 'open', patient, triggers: [{ text: '検査の結果がない指示（2026/10/29）から42日' }],
    lastVisitDate: '2026-10-29', lastAppointment: null, assignee: null, contactCount: 0, lastContactResult: null, matchState: null, matchStateText: null, createdAt: '2026-12-10T00:00:00Z',
  }
  const contacts: Json[] = []
  before(server, (c) => {
    if (c.path === '/api/care/conditions')
      return reply({ sourceConfigured: true, sourceKind: 'zero', patientIdentifierSystem: SYSTEM, repickAfterCloseDays: null, limitations: [], enrollmentsToCheckCount: 0, conditions: [] })
    if (c.path === '/api/care/extraction-runs') return reply({ runId: 'r-1', outcome: 'completed' })
    if (c.path === '/api/care/tasks') return reply({ items: [row], counts: { all: 1, unassigned: 1, mine: 0 }, stillMatchingAfterClose: [], enrollmentsToCheck: [], lastRun: { runAt: jst('09:12') }, ranToday: true })
    if (c.path === '/api/care/tasks/t-3')
      return reply({
        ...row, version: 5, phone: '000-0000-0003', appointments: [], assignments: [], contacts, enrollment: null, outcome: null, closedAt: null, closedBy: null, closeNote: null,
        labReadable: true, labOrders: [], resultsWithoutOrderCount: 0,
      })
    if (c.method === 'POST' && /^\/api\/care\/tasks\/t-3\/contacts$/.test(c.path)) {
      const { clientRequestId, patientKey: _key, ...content } = c.body
      contacts.push({ note: null, ...content, attemptId: String(clientRequestId), recordedAt: jst('10:12'), recordedBy: doctor, retraction: null })
      return reply({}, 201)
    }
    return undefined
  })
}

export const facilityName = '架空内科クリニック'
function serveSettings(server: Server): void {
  const facility = { version: 1, name: facilityName, address: '架空県架空市1-1', phone: '000-0000-0000', prefectureCode: '13', institutionCode: '0000000', recordedAt: jst('09:00'), recordedBy: doctor }
  const billing = { receiptVisitOwner: 'zero', receiptVisitOwnerRevision: 1 }
  const labels = { key: 'reception.status_labels', value: null as Json | null, source: 'default', revision: 0 }
  before(server, (c) => {
    const get = c.method === 'GET'
    if (c.path === '/api/facility-profile' && get) return reply(facility)
    if (c.path === '/api/facility-profile/versions' && c.method === 'POST') {
      const { requestId: _requestId, expectedVersion, ...content } = c.body
      if (expectedVersion !== facility.version) return problem(409, 'facility-profile-version-conflict')
      return reply(Object.assign(facility, content, { version: facility.version + 1 }), 201)
    }
    if (c.path === '/api/billing/settings' && get) return reply(billing)
    if (c.path === '/api/settings/billing_link.receipt_visit_owner' && c.method === 'PUT') {
      Object.assign(billing, { receiptVisitOwner: c.body.value, receiptVisitOwnerRevision: billing.receiptVisitOwnerRevision + 1 })
      return reply({ revision: billing.receiptVisitOwnerRevision })
    }
    if (c.path === '/api/settings' && get) return reply([labels])
    if (c.path === '/api/settings/reception.status_labels' && c.method === 'PUT') {
      Object.assign(labels, { value: { ...statusLabels, ...(c.body.value as Json) }, source: 'stored', revision: labels.revision + 1 })
      return reply({ revision: labels.revision })
    }
    return undefined
  })
}

/** 患者・受付・予診・問診・背景・継続管理・設定の口を持つ偽のサーバー。帯2に「同一人物の疑い」の相手（P1 と P2）を出し、書きかけの画面から直に別の患者を開ける。 */
export function serveClinic(over: { me?: typeof doctor } = {}): Kit {
  clockAt('2026-12-17T10:12:00')
  const kit = servePreinterviews([], over)
  kit.server.suspectedSame = true
  serveBackground(kit.server)
  serveCare(kit.server)
  serveSettings(kit.server)
  return kit
}

// ---- 画面の操作 ----

export const settle = () => act(async () => new Promise((r) => setTimeout(r, 30)))
export const change = (target: HTMLElement, value: string) => fireEvent.change(target, { target: { value } })
export const click = (name: string | RegExp, scope: HTMLElement = document.body) => fireEvent.click(within(scope).getByRole('button', { name }))
export const banner = () => screen.getByRole('region', { name: '開いている患者' })
export const sectionOf = (name: RegExp) => screen.getByRole('region', { name })
/** 基本情報の［住所・電話番号を変更する］の段。段を開いただけで確かめが出る今の作りは #1386 の範囲の外なので、試験は段を閉じた後だけ「出ない」を見る。 */
export const addressForm = () => screen.getByRole('form', { name: '住所・電話番号の変更' })
export const navButton = (name: string | RegExp) => nav().getByRole('button', { name })
/** 左の列で、今出ている画面。 */
export const currentNav = () => nav().getAllByRole('button').filter((b) => b.getAttribute('aria-current') === 'page').map((b) => b.textContent)

export const moveTitle = '画面を移る前に確かめてください'
export const logoutTitle = 'ログアウトする前に確かめてください'
export const leaveDialog = (title = moveTitle) => screen.queryByRole('dialog', { name: title })
/** 画面を離れる操作の後、確かめの窓が出ている（診察は、先に下書きの保存を待ってから出る）。 */
export const expectLeaveDialog = async (where: string, title = moveTitle): Promise<HTMLElement> => {
  await waitFor(() => expect(leaveDialog(title), `${where}：入力が残っているのに、捨てる前の確かめが出ない`).not.toBeNull())
  return leaveDialog(title)!
}
export const stay = async () => {
  click('この画面に残る', screen.getByRole('dialog'))
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
}
export const discard = (label = '入力を捨てて移る') => click(label, screen.getByRole('dialog'))

/** 受付一覧の行から、基本情報の画面を開き、アレルギー・既往歴の節が読めるまで待つ。 */
export async function openBasics(e: EncounterKey): Promise<void> {
  await openFromReception(e, '患者を開く')
  await waitFor(() => expect(banner().textContent).toContain(visits[e].number))
  await screen.findByRole('button', { name: '＋薬のアレルギーを記録する' })
  await screen.findByRole('button', { name: '＋既往を記録する' })
}
/** 診察画面の参照の面で［病名・既往歴］のタブを開き、既往歴の節が読めるまで待つ。 */
export async function openHistoryInExam(): Promise<void> {
  // 読み込みの途中で押すと、読み終えたときに最初のタブへ戻ることがある。記録の欄が出てから押す
  await screen.findByRole('textbox', { name: /^S（患者の訴え）/ })
  await settle()
  fireEvent.click(screen.getByRole('tab', { name: /^病名・既往歴/ }))
  await screen.findByRole('button', { name: '＋既往を記録する' })
}
/** 帯2の「同一人物の疑い」から、画面を開いたまま直に相手の患者を開く。 */
export const openLinkedPatient = (to: EncounterKey) => click(`患者ID ${visits[to].number}`, banner())

/** 次に P2 を開く読みの答え（1回だけ。その後はふつうに答える）。 */
export function nextOpenOfP2(server: Server, answer: () => Response): void {
  let used = false
  before(server, (c) => {
    if (used || c.method !== 'GET' || c.path !== '/api/patients/p-2') return undefined
    used = true
    return answer()
  })
}

/** 継続管理の一覧から作業を開き、［連絡を記録する］の書式を出す。 */
export async function openContactForm(): Promise<HTMLElement> {
  fireEvent.click(navButton('継続管理（対応候補）'))
  const row = await screen.findByRole('row', { name: new RegExp(careTaskPatient.number) })
  fireEvent.click(row)
  fireEvent.keyDown(row, { key: 'Enter' })
  await screen.findByRole('region', { name: 'この作業の患者' })
  click('連絡を記録する')
  return screen.findByRole('group', { name: /への連絡を記録する$/ })
}

if (expect.getState().testPath?.endsWith('unsavedKit.test.tsx') === true)
  describe('試験の部品（#1386）：偽のサーバーが、背景の記録を患者ごとに分けて持つ', () => {
    it('P1 のアレルギーの記録は P1 の読みにだけ出る。本文の患者が違えば 409 で、どちらにも入らない', async () => {
      serveClinic()
      const send = async (path: string, body: Json) => (await fetch(path, { method: 'POST', body: JSON.stringify(body) })).status
      const causes = async (id: string) => JSON.stringify(((await (await fetch(`/api/patients/${id}/allergies`)).json()) as Json).categories)
      const content = { requestId: 'r-1', category: 'food', cause: '架空の果物', symptom: null }
      expect(await send('/api/patients/p-1/allergies/entries', { ...content, patientId: 'p-2' })).toBe(409)
      expect(await causes('p-1')).not.toContain('架空の果物')
      expect(await send('/api/patients/p-1/allergies/entries', { ...content, patientId: 'p-1' })).toBe(201)
      expect(await causes('p-1')).toContain('架空の果物')
      expect(await causes('p-2')).not.toContain('架空の果物')
    })
  })
