// #531（予診の訂正・取消の画面。リスクA。REQ-106・REQ-204）の受入テストの共通の部品。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/preinterview.md 15.2〜15.7・15.10・15.13。部品の名前は設計にないので、業務の枠（Workspace）を描き、受付一覧の［予診を開く］と左の列の［過去の記録］から入る。
// 偽のサーバーは、実装済みのサーバー（PreinterviewEndpoints.cs・PreinterviewTimeline.cs）の判定の順・符号・項目名を写した。業務の枠の側は questionnaires/testkit.test.tsx の偽のサーバーに任せる。
// 架空の患者だけを使う。P1 は架空 春子（本日の受付 e-1 09:55・e-3 14:00、前の日の受付 e-9 2026/11/14）、P2 は架空 栄子（受付 e-2 10:20）。
// 名前：試験だけが使う部品も *.test.tsx にし、末尾に偽のサーバー自身の試験を置く（CI のジョブの選び方が、ほかの名前を実装と数えるため）。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { parsePatientId } from '../patients/patientId'
import { asDietitian, asDoctor, asNurse, callsTo, doctor, nav, nurse, once, problem, reply, serve, show, visits, type Call, type EncounterKey, type Json, type Server } from '../questionnaires/testkit.test'
import { Workspace } from '../shell/Workspace'

export { callsTo, chooseReason, holder, nav, once, problem, reply, show, visits } from '../questionnaires/testkit.test'

// ---- 職員 ----

const reads = ['preinterview.record.height_weight', 'preinterview.record.height_weight.view', 'record.history.read', 'record.history.read.view']
const all = ['preinterview.record', 'preinterview.record.view', ...reads]
export const nurseA: Session = { ...asNurse, permissions: [...asNurse.permissions, ...all] }
export const physicianA: Session = { ...asDoctor, permissions: [...asDoctor.permissions, ...all] }
/** 管理栄養士：受付一覧がないので、画面P には入れない（過去の記録から）。 */
export const dietitianA: Session = { ...asDietitian, permissions: [...asDietitian.permissions, ...reads] }
export const nurseB = { staffId: 'n-2', displayName: '架空 護' }
export const dietitian = { staffId: 't-1', displayName: '架空 栄養士' }

// ---- 時刻（医療機関の地域。日本時間） ----

/** 日本時間の日時を、応答の形（秒つき。UTC）にする。 */
export const jstAt = (text: string) => new Date(`${text}+09:00`).toISOString()
/** 画面とサーバーの時計を、日本時間のこの日時にする（日付だけを偽の時計にし、タイマーは本物のまま）。 */
export function clockAt(text: string): void {
  vi.useFakeTimers({ toFake: ['Date'], now: new Date(jstAt(text)) })
}
afterEach(() => {
  vi.useRealTimers()
})

// ---- 測定の項目 ----

export type ItemId = 'i-sys' | 'i-dia' | 'i-pulse' | 'i-temp' | 'i-height' | 'i-weight' | 'i-spo2' | 'i-waist'
export type Item = { itemId: ItemId; code: string; standardKind: string | null; name: string; unit: string; decimalPlaces: number; rangeLow: string | null; rangeHigh: string | null; displayOrder: number; active: boolean; revision: number }
const item = (itemId: ItemId, standardKind: string | null, name: string, unit: string, decimalPlaces: number, displayOrder: number): Item => ({
  itemId, code: itemId, standardKind, name, unit, decimalPlaces, rangeLow: null, rangeHigh: null, displayOrder, active: true, revision: 1,
})
export const standardItems = (): Item[] => [
  item('i-sys', 'systolic_bp', '血圧（上）', 'mm[Hg]', 0, 10),
  item('i-dia', 'diastolic_bp', '血圧（下）', 'mm[Hg]', 0, 20),
  item('i-pulse', 'pulse_rate', '脈拍', '/min', 0, 30),
  item('i-temp', 'body_temperature', '体温', 'Cel', 1, 40),
  item('i-height', 'body_height', '身長', 'cm', 1, 50),
  item('i-weight', 'body_weight', '体重', 'kg', 1, 60),
  item('i-spo2', 'spo2', 'SpO2', '%', 0, 70),
]
const isHeightOrWeight = (id: ItemId) => id === 'i-height' || id === 'i-weight'

// ---- 偽のサーバー ----

export type Values = Partial<Record<ItemId, string>>
type Staff = { staffId: string; displayName: string }
export type Version = { versionId: string; versionNumber: number; measuredAt: string; recordedAt: string; interview: string | null; correctionReason: string | null; values: Values; confirmed: ItemId[] }
export type Pi = { id: string; patientId: 'p-1' | 'p-2'; encounterId: EncounterKey | 'e-9'; by: Staff; profession: string; versions: Version[]; voiding: { voidedAt: string; voidedBy: Staff; reason: string; requestId: string } | null }

/** 受付の診療日と患者。e-9 は前の日の受付（受付一覧には出ない）。 */
const encounterOf = (e: string): { patientId: string; serviceDate: string } | undefined =>
  e === 'e-9' ? { patientId: 'p-1', serviceDate: '2026-11-14' } : e in visits ? { patientId: visits[e as EncounterKey].patientId, serviceDate: '2026-12-17' } : undefined
const tokyoDate = (iso: string) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(iso))

export function preinterview(id: string, encounterId: Pi['encounterId'], measuredAt: string, values: Values, over: Partial<Pick<Pi, 'by' | 'profession' | 'voiding'>> & { interview?: string | null } = {}): Pi {
  const { interview = null, ...rest } = over
  return {
    id, encounterId, patientId: encounterOf(encounterId)!.patientId as Pi['patientId'], by: nurse, profession: 'nurse', voiding: null,
    versions: [{ versionId: `${id}-v1`, versionNumber: 1, measuredAt: jstAt(measuredAt), recordedAt: new Date(Date.parse(jstAt(measuredAt)) + 60_000).toISOString(), interview, correctionReason: null, values, confirmed: [] }],
    ...rest,
  }
}
export const voidingBy = (by: Staff, at: string, reason: string) => ({ voidedAt: jstAt(at), voidedBy: by, reason, requestId: 'r-before' })

export type Kit = {
  readonly server: Server
  readonly pis: Pi[]
  items: Item[]
  /** 操作している職員（サーバーはセッションから決める）。 */
  me: Staff
  /** 読みの範囲（管理栄養士は身長・体重だけ。6.8）。 */
  scope: 'full' | 'height-weight'
  /** 開く理由を求める設定。その患者・受付に本日の受付がなければ、理由のない読みは 403。 */
  reasonRequired: boolean
  /** この部品の口の、ふつうの応答（処理だけを済ませて応答を失わせるときにも使う）。 */
  readonly respond: (call: Call) => Response | undefined
  readonly of: (id: string) => Pi
  /** 別の画面（別のタブ）で、同じ職員が先に訂正・取消した。 */
  readonly correctedElsewhere: (id: string, values: Values, over?: Partial<Version>) => void
  readonly voidedElsewhere: (id: string, reason?: string) => void
}

const latest = (p: Pi): Version => p.versions[p.versions.length - 1]!

export function servePreinterviews(pis: Pi[], over: Partial<Pick<Kit, 'items' | 'me' | 'scope' | 'reasonRequired'>> = {}): Kit {
  const server = serve()
  /** 通った書き込み（requestId ごと）。同じ職員・同じ requestId・同じ中身には、同じ答えを返す。 */
  const done = new Map<string, { content: string; answer: Json }>()
  let sequence = 0
  const measured = (v: Version) =>
    kit.items.filter((i) => v.values[i.itemId] !== undefined && (kit.scope === 'full' || isHeightOrWeight(i.itemId)))
      .map((i) => ({ measurementId: `${v.versionId}-${i.itemId}`, itemId: i.itemId, itemName: i.name, standardKind: i.standardKind, unit: i.unit, value: v.values[i.itemId] }))
  const versionJson = (p: Pi, v: Version): Json => ({
    versionId: v.versionId, versionNumber: v.versionNumber, measuredAt: v.measuredAt, recordedAt: v.recordedAt, recordedBy: p.by, profession: p.profession, measurements: measured(v),
    ...(kit.scope === 'full' ? { interview: v.interview, correctionReason: v.correctionReason } : { withheld: true }),
  })
  const voidingJson = (p: Pi) => (p.voiding === null ? null : { voidedAt: p.voiding.voidedAt, voidedBy: p.voiding.voidedBy, ...(kit.scope === 'full' ? { reason: p.voiding.reason } : {}) })
  const readable = (p: Pi) => kit.scope === 'full' || measured(latest(p)).length > 0
  const needsReason = (patientId: string, encounterId: string | null, query: URLSearchParams): boolean => {
    if (!kit.reasonRequired || query.has('accessReason')) return false
    const today = tokyoDate(new Date().toISOString())
    return encounterId === null ? !Object.keys(visits).some((e) => encounterOf(e)!.patientId === patientId && encounterOf(e)!.serviceDate === today) : encounterOf(encounterId)!.serviceDate !== today
  }

  /** 訂正（6.3）と取消（6.4）。判定の順は PreinterviewEndpoints.cs と同じ：照合 → 冪等キー → 取消 → 書いた職員 → 版 → 権限 → 理由 → 項目・値 → 範囲。 */
  const write = (id: string, kind: 'corrections' | 'void', b: Json): Response => {
    const p = kit.pis.find((x) => x.id === id)
    if (p === undefined) return problem(404, 'not-found')
    if (b.patientId !== p.patientId || b.encounterId !== p.encounterId) return problem(409, 'preinterview-context-mismatch')
    const content = kind === 'void' ? id : JSON.stringify([id, b.reason, Date.parse(String(b.measuredAt)), b.interview ?? null, (b.measurements as Json[]).map((m) => [m.itemId, m.unit, m.value])])
    const before = done.get(`${kind}:${String(b.requestId)}`)
    if (before !== undefined) return before.content === content ? reply(before.answer) : problem(409, 'request-id-reused')
    if (p.voiding !== null) return problem(409, 'preinterview-voided')
    if (p.by.staffId !== kit.me.staffId) return problem(403, 'not-preinterview-author')
    const now = latest(p)
    if (now.versionNumber !== b.expectedVersionNumber) return problem(409, 'version-not-latest', { currentVersionNumber: now.versionNumber })
    const sent = kind === 'void' ? [] : (b.measurements as { itemId: ItemId; unit: string; value: number; confirmOutOfRange?: boolean }[])
    if (kit.scope !== 'full' && (now.interview !== null || ![...Object.keys(now.values), ...sent.map((m) => m.itemId)].every((i) => isHeightOrWeight(i as ItemId)) || typeof b.interview === 'string'))
      return reply({ title: 'x', status: 403 }, 403)
    if (typeof b.reason !== 'string' || b.reason.trim() === '') return problem(400, kind === 'void' ? 'void-reason-required' : 'correction-reason-required')
    const at = new Date().toISOString()
    if (kind === 'void') {
      p.voiding = { voidedAt: at, voidedBy: kit.me, reason: b.reason, requestId: String(b.requestId) }
      const answer = { preinterviewId: id, voidedAt: at }
      done.set(`${kind}:${String(b.requestId)}`, { content, answer })
      return reply(answer)
    }
    if (Date.parse(String(b.measuredAt)) > Date.now() + 5 * 60_000) return problem(400, 'measured-at-in-future')
    if (tokyoDate(String(b.measuredAt)) !== encounterOf(p.encounterId)!.serviceDate) return problem(400, 'measured-at-outside-service-date')
    const outside: Json[] = []
    const values: Values = {}
    for (const m of sent) {
      const i = kit.items.find((x) => x.itemId === m.itemId)
      if (i === undefined || (!i.active && now.values[m.itemId] === undefined)) return problem(400, 'measurement-item-unknown', { itemId: m.itemId })
      if (m.unit !== i.unit) return problem(400, 'measurement-unit-mismatch', { itemId: m.itemId })
      if (typeof m.value !== 'number' || m.value < 0 || Number(m.value.toFixed(i.decimalPlaces)) !== m.value) return problem(400, 'measurement-value-invalid', { itemId: m.itemId })
      values[m.itemId] = m.value.toFixed(i.decimalPlaces)
      if (i.rangeLow !== null && i.rangeHigh !== null && (m.value < Number(i.rangeLow) || m.value > Number(i.rangeHigh)) && m.confirmOutOfRange !== true)
        outside.push({ itemId: m.itemId, value: values[m.itemId], rangeLow: i.rangeLow, rangeHigh: i.rangeHigh })
    }
    if (sent.length === 0 && typeof b.interview !== 'string') return problem(400, 'preinterview-empty')
    if (outside.length > 0) return problem(422, 'out-of-range-unconfirmed', { outOfRange: outside })
    const versionNumber = now.versionNumber + 1
    p.versions.push({
      versionId: `${id}-v${versionNumber}`, versionNumber, measuredAt: new Date(String(b.measuredAt)).toISOString(), recordedAt: at, interview: typeof b.interview === 'string' ? b.interview : null,
      correctionReason: b.reason, values, confirmed: sent.filter((m) => m.confirmOutOfRange === true).map((m) => m.itemId),
    })
    const answer = { preinterviewId: id, versionId: `${id}-v${versionNumber}`, versionNumber }
    done.set(`${kind}:${String(b.requestId)}`, { content, answer })
    return reply(answer)
  }

  const respond = (c: Call): Response | undefined => {
    const get = c.method === 'GET'
    if (c.path === '/api/measurement-items' && get) return reply({ items: kit.items.filter((i) => i.active || c.query.get('includeInactive') === 'true').sort((a, b) => a.displayOrder - b.displayOrder) })
    if (c.path === '/api/encounters/e-9' && get)
      return reply({ encounterId: 'e-9', patientId: 'p-1', serviceDate: '2026-11-14', acceptedAt: jstAt('2026-11-14T09:30:00'), department: { id: 'dep-1', code: '01', name: '糖尿病内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'examination_finished' })
    let m = /^\/api\/encounters\/(e-[1-4]|e-9)\/preinterviews$/.exec(c.path)
    if (m && get) {
      const e = m[1]!
      const { patientId } = encounterOf(e)!
      if (c.query.get('patientId') !== patientId) return problem(409, 'preinterview-context-mismatch')
      if (needsReason(patientId, e, c.query)) return problem(403, 'access-reason-required')
      const rows = kit.pis.filter((p) => p.encounterId === e && readable(p)).sort((a, b) => latest(a).measuredAt.localeCompare(latest(b).measuredAt))
      return reply({ patientId, encounterId: e, preinterviews: rows.map((p) => ({ ...versionJson(p, latest(p)), preinterviewId: p.id, voiding: voidingJson(p) })) })
    }
    m = /^\/api\/preinterviews\/([^/]+)\/versions$/.exec(c.path)
    if (m && get) {
      const p = kit.pis.find((x) => x.id === m![1])
      if (p === undefined || !readable(p)) return problem(404, 'not-found')
      if (c.query.get('patientId') !== p.patientId || c.query.get('encounterId') !== p.encounterId) return problem(409, 'preinterview-context-mismatch')
      if (needsReason(p.patientId, p.encounterId, c.query)) return problem(403, 'access-reason-required')
      return reply({ patientId: p.patientId, encounterId: p.encounterId, preinterviewId: p.id, versions: p.versions.map((v) => versionJson(p, v)), voiding: voidingJson(p) })
    }
    m = /^\/api\/record-history\/(p-[12])$/.exec(c.path)
    if (m && get) {
      const patientId = m[1]!
      if (needsReason(patientId, null, c.query)) return problem(403, 'access-reason-required')
      const rows = kit.pis.filter((p) => p.patientId === patientId && readable(p) && (p.voiding === null || c.query.get('includeVoided') === 'true')).sort((a, b) => latest(b).measuredAt.localeCompare(latest(a).measuredAt))
      return reply({
        patientId, records: [], otherDrafts: [], truncated: false, omittedItemTypes: kit.scope === 'full' ? [] : ['preinterview'],
        otherItems: rows.map((p) => ({ ...versionJson(p, latest(p)), patientId: p.patientId, preinterviewId: p.id, encounterId: p.encounterId, recordType: 'preinterview', author: p.by, clinicalAt: latest(p).measuredAt, voiding: voidingJson(p) })),
      })
    }
    m = /^\/api\/preinterviews\/([^/]+)\/(corrections|void)$/.exec(c.path)
    if (m && c.method === 'POST') return write(m[1]!, m[2] as 'corrections' | 'void', c.body)
    return undefined
  }
  const of = (id: string) => {
    const p = kit.pis.find((x) => x.id === id)
    if (p === undefined) throw new Error(`予診 ${id} がない`)
    return p
  }
  const kit: Kit = {
    server, pis, items: standardItems(), me: nurse, scope: 'full', reasonRequired: false, respond, of,
    correctedElsewhere: (id, values, more = {}) => {
      const p = of(id)
      const now = latest(p)
      const versionNumber = now.versionNumber + 1
      p.versions.push({ ...now, versionId: `${id}-v${versionNumber}`, versionNumber, recordedAt: new Date().toISOString(), correctionReason: `別の画面での訂正${++sequence}`, values: { ...now.values, ...values }, ...more })
    },
    voidedElsewhere: (id, reason = '別の画面での取消') => {
      of(id).voiding = { voidedAt: new Date().toISOString(), voidedBy: kit.me, reason, requestId: 'r-elsewhere' }
    },
    ...over,
  }
  server.first = (c) => respond(c)
  return kit
}

export const correctionPath = /^\/api\/preinterviews\/[^/]+\/corrections$/
export const voidPath = /^\/api\/preinterviews\/[^/]+\/void$/
export const corrections = (kit: Kit) => callsTo(kit.server, 'POST', correctionPath)
export const voids = (kit: Kit) => callsTo(kit.server, 'POST', voidPath)
/** 次の1回だけ、サーバーでは処理が終わり、応答だけが届かない。 */
export function loseAnswer(kit: Kit, path: RegExp): void {
  once(kit.server, 'POST', path, (c) => {
    kit.respond(c)
    return Promise.reject(new TypeError('offline'))
  })
}

// ---- 画面の操作 ----

const plain = (text: string) => text.replace(/[\s　]+/g, '')
/** 設計の文が、要素の分け方（太字・改行）によらずに出ているか。 */
export const textOf = (el: Element | null) => plain(el?.textContent ?? '')
export const says = (el: Element, text: string) => textOf(el).includes(plain(text))
export const screenSays = (text: string) => says(document.body, text)
export const expectSays = (text: string, el: Element = document.body) => waitFor(() => expect(textOf(el)).toContain(plain(text)))

/** 窓の外の、予診の札（画面P・画面H の1件）。なければ null。 */
export function findCard(id: string): HTMLElement | null {
  const found = [...document.querySelectorAll<HTMLElement>(`[data-preinterview-id="${id}"]`)].filter((e) => e.closest('[role="dialog"]') === null)
  if (found.length > 1) throw new Error(`予診 ${id} の札が ${found.length} 個`)
  return found[0] ?? null
}
export function card(id: string): HTMLElement {
  const found = findCard(id)
  if (found === null) throw new Error(`予診 ${id} の札がない`)
  return found
}
export const cardButton = (id: string, name: string): HTMLButtonElement | null => within(card(id)).queryByRole<HTMLButtonElement>('button', { name })
export const cardShown = (id: string) => waitFor(() => card(id))

/** 画面P（予診）を、受付一覧から開く。 */
export async function openP(e: EncounterKey): Promise<void> {
  fireEvent.click(nav().getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: new RegExp(visits[e].time) }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '予診を開く' }))
  await screen.findByRole('heading', { name: new RegExp(`^予診\\s*対象：患者ID ${visits[e].number}`) })
  await screen.findByRole('form', { name: '予診を記録する' })
}
/** 開いている患者の過去の記録（画面H）を開く。 */
export async function openH(): Promise<void> {
  fireEvent.click(await waitFor(() => nav().getByRole('button', { name: '過去の記録' })))
  await screen.findByRole('list', { name: '記録（診療の日時の新しい順）' })
}
/** 看護師で P1 を開き、過去の記録へ移る。 */
export async function openHistoryOfP1(who: Session = nurseA): Promise<void> {
  if (who.roles.includes('dietitian')) {
    // 管理栄養士には受付一覧がないので、このタブで開いていた患者として描く（画面P には入れない）。
    render(<Workspace session={who} patient={{ patientId: parsePatientId('p-1')!, accessReason: null }} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  } else {
    show(who)
    await openP('e-1')
  }
  await openH()
}
export async function showVoided(): Promise<void> {
  fireEvent.click(screen.getByRole('checkbox', { name: '取消を表示' }))
  fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
  await screen.findByRole('list', { name: '記録（診療の日時の新しい順）' })
}

export const correctionTitle = '予診を訂正する'
export const voidTitle = '予診を取消にする'
export const versionsTitle = '予診の版'
export const submitName = { correction: '訂正を記録する', void: '取消にする' } as const
export const resendName = 'もう一度送って確かめる'

/** 札のボタンを押す。ブラウザと同じく、押したボタンにフォーカスを置いてから押す（窓を閉じた後のフォーカスの行き先が、これで決まる）。 */
async function pressOnCard(id: string, name: string): Promise<void> {
  const target = within(await cardShown(id)).getByRole('button', { name })
  target.focus()
  fireEvent.click(target)
}
/** 操作の後、フォーカスが body に落ちていない（V-PI-14。知らせへ移すのは描画の後でもよい）。 */
export const focusKept = () => waitFor(() => expect(document.activeElement).not.toBe(document.body))

export async function openCorrection(id: string): Promise<HTMLElement> {
  await pressOnCard(id, '訂正する')
  const dialog = await screen.findByRole('dialog', { name: correctionTitle })
  await within(dialog).findByRole('table')
  return dialog
}
export async function openVoid(id: string): Promise<HTMLElement> {
  await pressOnCard(id, '取消にする')
  return screen.findByRole('dialog', { name: voidTitle })
}
export async function openVersions(id: string): Promise<HTMLElement> {
  await pressOnCard(id, '古い版を見る')
  return screen.findByRole('dialog', { name: versionsTitle })
}
export const dialogOf = (title: string) => screen.queryByRole('dialog', { name: title })
export const dialogClosed = (title: string) => waitFor(() => expect(dialogOf(title)).toBeNull())

export const button = (dialog: HTMLElement, name: string) => within(dialog).getByRole<HTMLButtonElement>('button', { name })
export const press = (dialog: HTMLElement, name: string) => fireEvent.click(button(dialog, name))
/** 表の1行（行の見出しは項目の名前）。 */
export const queryRow = (dialog: HTMLElement, name: string): HTMLElement | null => within(dialog).queryByRole('rowheader', { name })?.closest('tr') ?? null
export function row(dialog: HTMLElement, name: string): HTMLElement {
  const found = queryRow(dialog, name)
  if (found === null) throw new Error(`訂正の表に「${name}」の行がない：${dialog.textContent}`)
  return found
}
export type Field = HTMLInputElement | HTMLTextAreaElement
export function field(dialog: HTMLElement, name: string): Field {
  const found = row(dialog, name).querySelector<Field>('input:not([type="checkbox"]), textarea')
  if (found === null) throw new Error(`「${name}」の行に欄がない`)
  return found
}
/** 左の列（今の版）の文字。 */
export const nowText = (dialog: HTMLElement, name: string) => textOf(row(dialog, name).querySelector('td'))
/** 打って、欄を離れる。 */
export function type(target: Field, value: string): void {
  fireEvent.change(target, { target: { value } })
  fireEvent.blur(target)
}
export const reasonBox = (dialog: HTMLElement) => within(dialog).getByLabelText<HTMLTextAreaElement>(/^(訂正|取消)の理由/)
export const confirmBox = (dialog: HTMLElement, name: string) => within(row(dialog, name)).queryByRole<HTMLInputElement>('checkbox', { name: 'この値を確かめた' })
/** 書けない（disabled か readOnly）。 */
export const locked = (f: Field) => f.disabled || f.readOnly
/** 待っている処理（応答・効果）を流しきる。 */
export const settle = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 30))
  })
/** 別の患者の値・知らせが出ていないかを見る、画面の文字（空白を除く）。 */
export const wholeText = () => textOf(document.body)

// ---- 偽のサーバー自身の試験（このファイルを直接流すときだけ） ----

if (expect.getState().testPath?.endsWith('preinterviewEditKit.test.tsx') === true)
  describe('試験の部品：偽のサーバーが、本物のサーバーと同じ順で断る（PreinterviewEndpoints.cs。#531）', () => {
    const send = async (method: string, path: string, body?: Json) => {
      const r = await fetch(path, { method, body: body === undefined ? undefined : JSON.stringify(body) })
      const json = (await r.json()) as Json
      return { status: r.status, type: json.type, json }
    }
    const refusal = (status: number, type: string) => ({ status, type: `urn:zero:problem:${type}` })
    const start = () => {
      clockAt('2026-12-17T10:12:00')
      return servePreinterviews([preinterview('pi-a', 'e-1', '2026-12-17T10:03:27', { 'i-pulse': '72', 'i-weight': '584.0' }), preinterview('pi-x', 'e-2', '2026-12-17T10:25:00', { 'i-weight': '61.0' })])
    }
    const right: Json = {
      requestId: 'r-1', patientId: 'p-1', encounterId: 'e-1', expectedVersionNumber: 1, reason: '打ち間違い', measuredAt: jstAt('2026-12-17T10:03:27'),
      measurements: [{ itemId: 'i-pulse', unit: '/min', value: 72, confirmOutOfRange: false }, { itemId: 'i-weight', unit: 'kg', value: 58.4, confirmOutOfRange: false }],
    }
    const path = '/api/preinterviews/pi-a/corrections'

    it('別の患者・別の受付・古い版・理由なし・範囲の外・別の職員の訂正を断り、何も変えない。正しい訂正だけが第2版になり、同じ要求には同じ答えを返す', async () => {
      const kit = start()
      expect(await send('POST', path, { ...right, patientId: 'p-2' })).toMatchObject(refusal(409, 'preinterview-context-mismatch'))
      expect(await send('POST', path, { ...right, encounterId: 'e-3' })).toMatchObject(refusal(409, 'preinterview-context-mismatch'))
      expect(await send('POST', path, { ...right, expectedVersionNumber: 2 })).toMatchObject(refusal(409, 'version-not-latest'))
      expect(await send('POST', path, { ...right, reason: ' ' })).toMatchObject(refusal(400, 'correction-reason-required'))
      kit.items.find((i) => i.itemId === 'i-pulse')!.rangeLow = '80'
      kit.items.find((i) => i.itemId === 'i-pulse')!.rangeHigh = '200'
      expect(await send('POST', path, right)).toMatchObject({ ...refusal(422, 'out-of-range-unconfirmed'), json: { outOfRange: [{ itemId: 'i-pulse', value: '72', rangeLow: '80', rangeHigh: '200' }] } })
      kit.me = nurseB
      expect(await send('POST', path, right)).toMatchObject(refusal(403, 'not-preinterview-author'))
      kit.me = nurse
      kit.items = standardItems()
      expect(kit.of('pi-a').versions).toHaveLength(1)
      expect(await send('POST', path, right)).toMatchObject({ status: 200, json: { versionNumber: 2 } })
      expect(await send('POST', path, right)).toMatchObject({ status: 200, json: { versionNumber: 2 } })
      expect(await send('POST', path, { ...right, reason: '別の理由' })).toMatchObject(refusal(409, 'request-id-reused'))
      expect(kit.of('pi-a').versions.map((v) => v.values['i-weight'])).toEqual(['584.0', '58.4'])
      expect(kit.of('pi-x').versions).toHaveLength(1)
    })

    it('取消は、別の患者・古い版を断る。取消の後は、同じ要求だけに 200 を返し、訂正も別の取消も断る。過去の記録は、取消を既定で出さない', async () => {
      const kit = start()
      const body = { requestId: 'r-2', patientId: 'p-1', encounterId: 'e-1', expectedVersionNumber: 1, reason: '別の患者の予診だった' }
      expect(await send('POST', '/api/preinterviews/pi-a/void', { ...body, patientId: 'p-2' })).toMatchObject(refusal(409, 'preinterview-context-mismatch'))
      expect(await send('POST', '/api/preinterviews/pi-a/void', { ...body, expectedVersionNumber: 3 })).toMatchObject(refusal(409, 'version-not-latest'))
      expect(kit.of('pi-a').voiding).toBeNull()
      expect((await send('POST', '/api/preinterviews/pi-a/void', body)).status).toBe(200)
      expect((await send('POST', '/api/preinterviews/pi-a/void', body)).status).toBe(200)
      expect(await send('POST', '/api/preinterviews/pi-a/void', { ...body, requestId: 'r-3' })).toMatchObject(refusal(409, 'preinterview-voided'))
      expect(await send('POST', path, right)).toMatchObject(refusal(409, 'preinterview-voided'))
      expect(((await send('GET', '/api/record-history/p-1')).json.otherItems as Json[]).length).toBe(0)
      expect(((await send('GET', '/api/record-history/p-1?includeVoided=true')).json.otherItems as Json[]).length).toBe(1)
    })
  })
