// #1364（リスクA）の受入テスト（実装前。テスト担当が実装とは独立に書いた）：診察画面の参照の面に出す、前回の記録・処方と「前回まで」。
// 物差しは docs/specs/record-history.md 6節（文と状態）と 6.11 の確かめの表。偽の応答の項目名は 7.2 節の応答の形、版の応答は今の
// /api/prescriptions/{id}/versions・/api/records/{id}/versions の形から写した（実装で API の試験が通ったら、本物の応答と項目名をもう一度照らす）。
// 部品の作り方（どの部品で組むか・要素の種類）は決めない。文の全体と、注意の形（Notice）か、ふつうの文かだけを照らす。
// 高さ・座標は jsdom では測れない（V-60〜V-62、遅れて入る注意で［O欄に引用］が動くこと。通し試験で確かめる）。架空の患者・薬・職員だけを使う。
import { useCallback, useState } from 'react'
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { PatientsEnvContext, type PatientsEnv } from '../patients/env'
import { ReasonDialog } from '../patients/ReasonDialog'
import type { AccessReason, PatientDetail } from '../patients/api'
import { ExamScreen } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>
type Staff = { staffId: string; displayName: string }
const me: Staff = { staffId: 'd-1', displayName: '架空 一郎' }
const other: Staff = { staffId: 'd-2', displayName: '架空 次郎' }
const TODAY = '2026-12-12'
const LAST = '2026-11-14'
const OLDER = '2026-10-17'
const NOW = new Date('2026-12-12T01:14:00Z') // 10:14（日本時間）

const person = (patientId: string, patientNumber: string, birthDate: string, name: string): PatientDetail =>
  ({ patientId, patientNumber, name, nameKana: 'カクウ　ハルコ', birthDate, age: 60, sex: 'female', hasSameKana: true }) as unknown as PatientDetail
/** 取り違えやすい組：同じ読みで、患者ID と生年月日と漢字が違う2人（P1・P1'）。 */
const p1 = person('p-1', '12340', '1958-03-14', '架空　春子')
const p2 = person('p-2', '12357', '1961-07-02', '架空　晴子')

// ---- 応答の部品（7.2） ----

const dm = { id: 'dep-dm', code: '03', name: '糖尿病内科' }
const gm = { id: 'dep-gm', code: '01', name: '内科' }
/** time は日本時間の HH:mm。 */
const jst = (day: string, time: string) => new Date(`${day}T${time}:00+09:00`).toISOString()

type Owner = { patientId: string; encounterId: string }
const soapRow = (o: Owner, id: string, plan: string, over: Json = {}): Json => ({
  ...o, recordId: id, versionId: `${id}-v1`, versionNumber: 1, clinicalAt: jst(LAST, '09:50'), author: other, finalizedAt: jst(LAST, '11:02'), finalizedBy: other,
  subjective: `${plan}のS`, objective: `${plan}のO`, assessment: `${plan}のA`, plan, quotations: [], rewriteOf: null, correctionInProgress: null, addenda: [], voidedAddendumCount: 0, ...over,
})
const addendumRow = (o: Owner, id: string, ofVersion: number, plan: string, over: Json = {}): Json => ({
  patientId: o.patientId, recordId: id, status: 'finalized', versionId: `${id}-v1`, versionNumber: 1, author: other, writtenByMe: false, finalizedAt: jst('2026-11-20', '17:30'), finalizedBy: other,
  addendumOfVersionNumber: ofVersion, clinicalAt: jst('2026-11-20', '17:20'), subjective: '', objective: '', assessment: '', plan, quotations: [], correctionInProgress: null, ...over,
})
const drugLine = (lineNo: number, drugName: string): Json => ({
  lineNo, drugReleaseId: 'r-1', drugCode: 'ZX0001', drugName, drugSource: 'ZERO架空マスタ', drugVersion: '2026.12.1', dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' }, unitLabel: '錠',
  usageReleaseId: 'u-1', usageCode: 'ZU0102', usageName: '1日2回 朝夕食後', duration: { kind: 'days', value: '28' }, note: '', availability: 'ok', total: null, totalRequired: false, totalUnits: [],
})
const rxRow = (o: Owner, id: string, drugName: string, over: Json = {}): Json => ({
  ...o, prescriptionId: id, versionId: `${id}-v1`, versionNumber: 1, author: me, finalizedAt: jst(LAST, '10:05'), finalizedBy: me, dispensing: 'outside', lines: [drugLine(1, drugName)], correctionInProgress: null, ...over,
})

type VisitSpec = {
  id: string
  day?: string
  time?: string
  department?: Json
  records?: (o: Owner) => Json[]
  voided?: number
  recordDrafts?: Json[]
  rx?: (o: Owner) => Json[]
  cancelled?: number
  rxDrafts?: Json[]
}
const visitRow = (patientId: string, v: VisitSpec): Json => {
  const o = { patientId, encounterId: v.id }
  return {
    encounterId: v.id, patientId, serviceDate: v.day ?? LAST, acceptedAt: jst(v.day ?? LAST, v.time ?? '09:40'), department: v.department ?? dm, attendingPhysician: me, visitKind: 'return',
    records: v.records?.(o) ?? [], voidedRecordCount: v.voided ?? 0, recordDrafts: v.recordDrafts ?? [], prescriptions: v.rx?.(o) ?? [], cancelledPrescriptionCount: v.cancelled ?? 0, prescriptionDrafts: v.rxDrafts ?? [],
  }
}
const draftBy = (author: Staff) => ({ author, mine: author.staffId === me.staffId })

type Shape = { patientId?: string; encounterId?: string; day?: string; isToday?: boolean; later?: boolean; readAt?: string; nextBefore?: string | null; referenced?: VisitSpec[]; over?: Json }
/** 7.2 の応答。「前回」の指定は 7.4 の決め方のとおりに数える（visits は新しい順に渡す）。 */
function previousVisits(visits: VisitSpec[], shape: Shape = {}): Json {
  const patientId = shape.patientId ?? 'p-1'
  const day = shape.day ?? TODAY
  const rows = visits.map((v) => visitRow(patientId, v))
  const referenced = (shape.referenced ?? []).map((v) => visitRow(patientId, v))
  const before = [...rows, ...referenced].filter((v) => String(v.serviceDate) < day)
  const last = before.length === 0 ? null : String(before[0].serviceDate)
  const pick = (key: 'records' | 'prescriptions', gone: string, drafts: string): Json => {
    const hit = before.find((v) => (v[key] as Json[]).length > 0)
    const date = hit === undefined ? null : String(hit.serviceDate)
    const skipped = before.filter((v) => String(v.serviceDate) < last! && (date === null || String(v.serviceDate) >= date) && (v[key] as Json[]).length === 0 && ((v[gone] as number) > 0 || (v[drafts] as Json[]).length > 0))
    return { serviceDate: date, encounterIds: before.filter((v) => v.serviceDate === date && (v[key] as Json[]).length > 0).map((v) => v.encounterId), skippedEncounterCount: date === last ? 0 : skipped.length }
  }
  return {
    encounterId: shape.encounterId ?? 'e-1', patientId, serviceDate: day, serviceDateIsToday: shape.isToday ?? day === TODAY, readAt: shape.readAt ?? jst(TODAY, '10:12'), hasLaterVisits: shape.later ?? false, omittedItemTypes: [],
    previous: { visit: { serviceDate: last, encounterIds: before.filter((v) => v.serviceDate === last).map((v) => v.encounterId) }, records: pick('records', 'voidedRecordCount', 'recordDrafts'), prescriptions: pick('prescriptions', 'cancelledPrescriptionCount', 'prescriptionDrafts') },
    visits: rows, referencedVisits: referenced, nextBefore: shape.nextBefore ?? null, ...shape.over,
  }
}
/** before を付けた続きの読み：previous は null、referencedVisits は空。 */
const continued = (visits: VisitSpec[], shape: Shape = {}): Json => ({ ...previousVisits(visits, shape), previous: null, referencedVisits: [] })

const DRUG = '架空血糖降下薬X錠'
const OLD_DRUG = '架空降圧薬Y錠'
const PLAN = '架空計画いち'
const OLD_PLAN = '架空計画に'
const last: VisitSpec = { id: 'v-last', records: (o) => [soapRow(o, 'r-last', PLAN)], rx: (o) => [rxRow(o, 'x-last', DRUG)] }
const older: VisitSpec = {
  id: 'v-older', day: OLDER, time: '09:35',
  records: (o) => [soapRow(o, 'r-older', OLD_PLAN, { finalizedAt: jst(OLDER, '10:30'), clinicalAt: jst(OLDER, '09:50') })],
  rx: (o) => [rxRow(o, 'x-older', OLD_DRUG, { finalizedAt: jst(OLDER, '10:21') })],
}

// ---- 版の応答（今の口の形） ----

const rxVersion = (id: string, n: number, drugName: string): Json => ({
  versionId: `${id}-v${n}`, versionNumber: n, finalizedAt: jst(LAST, `10:0${n}`), finalizedBy: me, correctionReason: n === 1 ? null : '架空の理由', dispensing: 'outside', lines: [drugLine(1, drugName)], acknowledgedNoteLines: [],
})
const rxVersions = (o: Owner, id: string, versions: Json[], over: Json = {}): Json => ({ ...o, prescriptionId: id, versions, cancellation: null, ...over })
const recordVersionRow = (id: string, n: number, latest: number): Json => ({
  versionId: `${id}-v${n}`, versionNumber: n, status: n === latest ? 'current' : 'superseded', supersededByVersionId: n === latest ? null : `${id}-v${n + 1}`, finalizedAt: jst(LAST, `11:0${n}`), finalizedBy: other,
  correctionReason: n === 1 ? null : '架空の理由', clinicalAt: jst(LAST, '09:50'),
})
const recordVersions = (o: Owner, id: string, latest: number, over: Json = {}): Json => ({
  ...o, recordId: id, recordType: 'physician_soap', author: other, voiding: null, addenda: [], versions: Array.from({ length: latest }, (_, i) => recordVersionRow(id, latest - i, latest)), ...over,
})
const recordVersion = (o: Owner, id: string, n: number, latest: number, plan: string): Json => ({
  ...recordVersionRow(id, n, latest), ...o, recordId: id, recordType: 'physician_soap', subjective: '', objective: '', assessment: '', plan, quotations: [], addendumOf: null, patientDemographicsChanged: null,
})

// ---- 偽のサーバー ----

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

type Call = { method: string; url: string; path: string; query: URLSearchParams }
type Hook = { when: (c: Call) => boolean; reply: (go: () => Response) => Response | Promise<Response>; once: boolean }
const isPrevious = (c: Call) => c.path.endsWith('/previous-visits')
const isFirst = (c: Call) => isPrevious(c) && !c.query.has('before')
const isMore = (c: Call) => isPrevious(c) && c.query.has('before')
const isRxVersions = (c: Call) => /^\/api\/prescriptions\/[^/]+\/versions$/.test(c.path)
const isRecordVersions = (c: Call) => /^\/api\/records\/[^/]+\/versions$/.test(c.path)

class Server {
  readonly calls: Call[] = []
  readonly hooks: Hook[] = []
  /** 受付ごとの、はじめの読みと続きの読みの応答。 */
  first: Record<string, Json> = {}
  more: Record<string, Json> = {}
  versions: Record<string, Json> = {}
  visits: Record<string, { patient: PatientDetail; day: string; time: string; department: Json }> = {
    'e-1': { patient: p1, day: TODAY, time: '09:55', department: dm },
    'e-2': { patient: p2, day: TODAY, time: '10:00', department: dm },
    'e-3': { patient: p1, day: LAST, time: '09:40', department: dm },
  }

  constructor(first: Json) {
    this.first['e-1'] = first
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const at = new URL(url, 'http://localhost')
      const call: Call = { method: init?.method ?? 'GET', url, path: decodeURIComponent(at.pathname), query: at.searchParams }
      this.calls.push(call)
      const go = () => this.answer(call)
      const i = this.hooks.findIndex((h) => h.when(call))
      if (i < 0) return go()
      const hook = this.hooks[i]
      if (hook.once) this.hooks.splice(i, 1)
      return hook.reply(go)
    }))
  }

  private answer(c: Call): Response {
    const enc = /^\/api\/encounters\/([^/]+)(\/.*)?$/.exec(c.path)
    if (enc !== null && enc[1] in this.visits) {
      const [, id, rest = ''] = enc
      const v = this.visits[id]
      const patientId = v.patient.patientId
      if (rest === '') return json({ encounterId: id, patientId, serviceDate: v.day, acceptedAt: jst(v.day, v.time), department: v.department, attendingPhysician: me, visitKind: 'return', status: 'in_examination' })
      if (rest === '/records')
        return json({ encounterId: id, patientId, finalizedVersions: [], otherDrafts: [], myDrafts: [{ recordId: `w-${id}`, versionNumber: 1, attemptNumber: 1, revision: 3, clinicalAt: jst(v.day, v.time), clinicalAtOutsideServiceDate: false, lastDraftedAt: jst(v.day, v.time), subjective: '今日の訴え', objective: '', assessment: '', plan: '', quotations: [] }] })
      if (rest === '/previous-visits') return json((c.query.has('before') ? this.more[id] : this.first[id]) ?? {}, 200)
      if (rest === '/preinterviews') return json({ patientId, encounterId: id, preinterviews: [] })
    }
    if (/^\/api\/records\/[^/]+\/quotation-candidates$/.test(c.path)) return json({ patientId: this.visits[c.path.includes('w-e-2') ? 'e-2' : 'e-1'].patient.patientId, preinterviewMeasurements: [], labValues: [], preinterviewTruncated: false, labTruncated: false })
    if (/^\/api\/records\/[^/]+\/draft$/.test(c.path)) return json({ revision: 4, lastDraftedAt: jst(TODAY, '10:14'), clinicalAtOutsideServiceDate: false, quotations: [] })
    const stored = this.versions[c.path]
    return stored === undefined ? new Response('', { status: 404 }) : json(stored)
  }

  count = (when: (c: Call) => boolean) => this.calls.filter(when).length
  /** 当てはまる次の1回の答えを差し替える。 */
  next(when: (c: Call) => boolean, reply: () => Response): void {
    this.hooks.push({ when, reply, once: true })
  }
  /** 当てはまる次の1回を止める。答えの中身は、要求が届いた時点のものにする。 */
  hold(when: (c: Call) => boolean): () => void {
    let open = (): void => undefined
    const gate = new Promise<void>((r) => { open = r })
    this.hooks.push({ when, once: true, reply: async (go) => { const kept = go(); await gate; return kept } })
    return open
  }
}

// ---- 画面 ----

const env = { onUnauthorized: vi.fn(), onForbidden: vi.fn() }
const envValue: PatientsEnv = env
type Shown = { patient: PatientDetail; encounterId: string }

/** 枠（Workspace）と同じく、患者・受付を開くたびに診察画面を作り直す（key）。開く理由の窓は枠と同じ部品で出す。 */
function Frame({ shown, accessReason }: { shown: Shown | null; accessReason: AccessReason | null }) {
  const [ask, setAsk] = useState<{ done: (r: AccessReason | null) => void } | null>(null)
  const askReason = useCallback(() => new Promise<AccessReason | null>((done) => setAsk({ done: (r) => { setAsk(null); done(r) } })), [])
  return (
    <PatientsEnvContext.Provider value={envValue}>
      {shown !== null && (
        <ExamScreen key={shown.encounterId} encounterId={shown.encounterId} patient={shown.patient} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} canReadPreinterview accessReason={accessReason} askReason={askReason} />
      )}
      {ask !== null && <ReasonDialog identity="患者ID 0012340　架空　春子" onChoose={ask.done} onCancel={() => ask.done(null)} />}
    </PatientsEnvContext.Provider>
  )
}
function show(accessReason: AccessReason | null = null, start: Shown = { patient: p1, encounterId: 'e-1' }) {
  const view = render(<Frame shown={start} accessReason={accessReason} />)
  return { go: (next: Shown | null) => view.rerender(<Frame shown={next} accessReason={accessReason} />) }
}

const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, '')
const settle = () => act(async () => { await new Promise((r) => setTimeout(r, 40)) })
const reference = () => screen.getByRole('region', { name: '参照' })
const panel = () => within(reference()).getByRole('tabpanel')
const panelText = () => squeeze(panel().textContent)
const seen = (text: string) => waitFor(() => expect(panelText()).toContain(squeeze(text)))
const times = (text: string, part: string) => text.split(squeeze(part)).length - 1
const tab = (name: RegExp) => within(reference()).getByRole('tab', { name })
const openPast = () => act(async () => { fireEvent.click(tab(/^前回まで$/)) })
const openToday = () => act(async () => { fireEvent.click(tab(/と前回$/)) })
const S = () => screen.findByRole('textbox', { name: /^S/ })
/** 面の中の、名前の頭が合うボタンのうち最後のもの（［読み直す］は、前回の組が面の下にある）。 */
const button = (name: RegExp) => within(panel()).getAllByRole('button', { name }).at(-1)!
const press = async (name: RegExp) => {
  const b = button(name)
  b.focus()
  await act(async () => { fireEvent.click(b) })
  return b
}
/** 文を出している、いちばん内側の要素が、どの知らせの中にあるか（warning・error。知らせでなければ null）。 */
function kindOf(text: string): string | null {
  const hit = [...panel().querySelectorAll<HTMLElement>('*')].filter((e) => squeeze(e.textContent).includes(squeeze(text))).at(-1)
  if (hit === undefined) throw new Error(`文がない：${text}\n出ている文：${panelText()}`)
  const notice = hit.closest('[data-kind], .notice')
  if (notice === null) return null
  return notice.getAttribute('data-kind') ?? /notice-(\w+)/.exec(notice.className)?.[1] ?? null
}
const notOnBody = async () => {
  await settle()
  expect(document.activeElement).not.toBe(document.body)
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
  env.onForbidden.mockClear()
  env.onUnauthorized.mockClear()
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

// ================================================================

describe('REQ-302-5・#1364 受入条件1・PV-1・PV-2：「本日と前回」に、前回の処方と記録の計画が、受付の日付と職員つきで出る', () => {
  it('訂正して今日確定した処方も、見出しは受付の日（前回 2026/11/14）で、確定の日時は「確定：」の後にだけ出る。P は全文、S・O・A は1手で出る', async () => {
    // 偽の応答の S・O・A は「架空計画いち（改行）2行目の計画のS」の形。出ていない・出ているの両方を、この全文で照らす（一部だけだと、出ていても気づかない）
    const soa = ['S', 'O', 'A'].map((f) => `${PLAN}2行目の計画の${f}`)
    new Server(previousVisits([
      { ...last, records: (o) => [soapRow(o, 'r-last', `${PLAN}\n2行目の計画`)], rx: (o) => [rxRow(o, 'x-last', DRUG, { versionId: 'x-last-v2', versionNumber: 2, finalizedAt: jst(TODAY, '09:01') })] },
      older,
    ]))
    show()
    await seen('処方　前回（2026/11/14）')
    await seen('記録　前回（2026/11/14）')
    const text = panelText()
    expect(text).toContain(squeeze('院外処方　確定：架空 一郎 2026/12/12 09:01'))
    expect(text).toContain(squeeze('書いた職員：架空 次郎　確定：架空 次郎 2026/11/14 11:02'))
    expect(text).toContain('訂正あり（第2版）')
    expect(text).toContain(DRUG)
    expect(text).toContain('28日')
    expect(text).toContain(`${PLAN}2行目の計画`)
    expect(text).not.toContain(squeeze('前回（2026/12/12）'))
    for (const f of soa) expect(text).not.toContain(f)
    expect(text).not.toContain(OLD_PLAN)
    expect(text).toContain('10:12時点の内容')
    expect(text).not.toContain('まだ出していません') // 仮の文が残っていない
    await press(/S・O・A も見る/)
    for (const f of soa) await seen(f)
    await press(/P だけにする/)
    await settle()
    for (const f of soa) expect(panelText()).not.toContain(f)
    expect(panelText()).toContain(`${PLAN}2行目の計画`) // P は残る
  })

  it('同じ日の先の受付は「本日」の組に「本日 先の受付（09:10 内科）」と出て、「前回」には入らない', async () => {
    new Server(previousVisits([
      { id: 'v-early', day: TODAY, time: '09:10', department: gm, records: (o) => [soapRow(o, 'r-early', '架空計画さん', { finalizedAt: jst(TODAY, '09:33') })], rx: (o) => [rxRow(o, 'x-early', '架空外用薬Z軟膏', { finalizedAt: jst(TODAY, '09:31') })] },
      last,
    ]))
    show()
    await seen('処方　前回（2026/11/14）')
    const text = panelText()
    const group = text.indexOf(squeeze('前回から（本日でない）'))
    expect(text).toContain(squeeze('処方　本日 先の受付（09:10 内科）'))
    expect(text).toContain(squeeze('記録　本日 先の受付（09:10 内科）'))
    for (const mine of ['架空計画さん', '架空外用薬Z軟膏']) {
      expect(text.indexOf(mine), mine).toBeGreaterThan(-1)
      expect(text.indexOf(mine), mine).toBeLessThan(group)
      expect(text.lastIndexOf(mine), mine).toBeLessThan(group)
    }
    for (const before of [PLAN, DRUG]) expect(text.indexOf(before), before).toBeGreaterThan(group)
  })

  it('同じ受診に処方が2件あれば、2件とも出し、「（2件のうち 1件目）」と書く', async () => {
    new Server(previousVisits([{ ...last, rx: (o) => [rxRow(o, 'x-a', DRUG), rxRow(o, 'x-b', OLD_DRUG)] }]))
    show()
    await seen('2件のうち 1件目')
    expect(panelText()).toContain(squeeze('2件のうち 2件目'))
    expect(panelText()).toContain(DRUG)
    expect(panelText()).toContain(OLD_DRUG)
  })
})

describe('REQ-302-4・PV-3・HZ-139：前回の受診に確定した処方・記録がないときの文が、合う場面にだけ、決めた形で出る', () => {
  const noRx = { ...last, rx: undefined }
  const noRecord = { ...last, records: undefined }
  const nothing: VisitSpec = { id: 'v-last' }
  const rx1 = '前回の受診（2026/11/14 糖尿病内科）に、確定した処方はありません'
  const record1 = '前回の受診（2026/11/14 糖尿病内科）に、確定した記録はありません'
  const both1 = '前回の受診（2026/11/14 糖尿病内科）に、確定した医師の記録・処方はありません'
  const gmAt = { id: 'v-gm', time: '11:20', department: gm }
  /** 名前、受診、文の全体（6.2・6.6）、注意の形か、「確定した…はありません」の文の数、続けて出る文 */
  const cases: [string, VisitSpec[], string, 'warning' | null, number, string[]][] = [
    ['5b（処方）何もなし', [noRx, older], `${rx1}。`, null, 1, ['処方　前回より前（2026/10/17）', '記録　前回（2026/11/14）']],
    ['5（処方）取消', [{ ...noRx, cancelled: 1 }, older], `${rx1}（取消した処方 1件）。`, 'warning', 1, ['処方　前回より前（2026/10/17）']],
    ['5（処方）他人の下書き', [{ ...noRx, rxDrafts: [draftBy(other)] }, older], `${rx1}（架空 次郎の処方の下書き・未確定）。`, 'warning', 1, []],
    ['5（処方）自分の下書き', [{ ...noRx, rxDrafts: [draftBy(me)] }, older], `${rx1}（あなたの処方の下書き・未確定）。`, 'warning', 1, []],
    ['5（処方）取消と下書き', [{ ...noRx, cancelled: 2, rxDrafts: [draftBy(other)] }, older], `${rx1}（取消した処方 2件、架空 次郎の処方の下書き・未確定）。`, 'warning', 1, []],
    ['5b（記録）何もなし', [noRecord, older], `${record1}。`, null, 1, ['記録　前回より前（2026/10/17）', '処方　前回（2026/11/14）']],
    ['5（記録）取消', [{ ...noRecord, voided: 1 }, older], `${record1}（取消した記録 1件）。`, 'warning', 1, ['記録　前回より前（2026/10/17）']],
    ['5（記録）下書き', [{ ...noRecord, recordDrafts: [draftBy(other)] }, older], `${record1}（架空 次郎の記録の下書き・未確定）。`, 'warning', 1, []],
    ['6 両方なし', [nothing, older], `${both1}。`, null, 1, ['処方　前回より前（2026/10/17）', '記録　前回より前（2026/10/17）']],
    ['6 両方なし（取消と下書き）', [{ ...nothing, voided: 1, rxDrafts: [draftBy(other)] }, older], `${both1}（取消した記録 1件、架空 次郎の処方の下書き・未確定）。`, 'warning', 1, []],
    ['5c 前回の日に2つの科。片方の処方が取消だけ', [{ ...gmAt, records: (o) => [soapRow(o, 'r-gm', '架空計画よん')], cancelled: 1 }, last], '前回の受診のうち、内科（11:20 受付）に、確定した処方はありません（取消した処方 1件）。', 'warning', 1, ['処方　前回（2026/11/14 09:40 糖尿病内科）']],
    ['5c 前回の日に2つの科。片方の処方が下書きだけ', [{ ...gmAt, records: (o) => [soapRow(o, 'r-gm', '架空計画よん')], rxDrafts: [draftBy(other)] }, last], '前回の受診のうち、内科（11:20 受付）に、確定した処方はありません（架空 次郎の処方の下書き・未確定）。', 'warning', 1, []],
    ['a 前回の日に2つの科。どちらにも確定した処方がない', [{ ...gmAt, records: (o) => [soapRow(o, 'r-gm', '架空計画よん')], cancelled: 1 }, { ...noRx, rxDrafts: [draftBy(other)] }, older], '前回の受診（2026/11/14 内科・糖尿病内科）に、確定した処方はありません（内科：取消した処方 1件、糖尿病内科：架空 次郎の処方の下書き・未確定）。', 'warning', 1, ['処方　前回より前（2026/10/17）']],
    ['c 確定した処方のある受付に、取消した処方もある', [{ ...last, cancelled: 1 }], '前回の受診のうち、糖尿病内科（09:40 受付）には、ここに出した処方のほかに、取消した処方 1件があります。', 'warning', 0, ['処方　前回（2026/11/14）']],
    ['c 確定した記録のある受付に、取消した記録もある', [{ ...last, voided: 1 }], '前回の受診のうち、糖尿病内科（09:40 受付）には、ここに出した記録のほかに、取消した記録 1件があります。', 'warning', 0, []],
    ['間の受診が取消だけ', [noRx, { id: 'v-mid', day: '2026-10-31', records: (o) => [soapRow(o, 'r-mid', '架空計画ご')], cancelled: 1 }, older], 'この間の受診にも、取消した処方か処方の下書きがあります（受付 1件）。［前回まで］で見てください。', 'warning', 1, [`${rx1}。`]],
    ['それより前にも処方が1件もない', [noRx, { ...older, rx: undefined }], `${rx1}。それより前の受診にもありません。`, null, 1, []],
    ['それより前にも処方がなく、間に取消だけの受付', [noRx, { ...older, rx: undefined, cancelled: 1 }], 'この間の受診にも、取消した処方か処方の下書きがあります（受付 1件）。［前回まで］で見てください。', 'warning', 1, ['それより前の受診にもありません。']],
    ['本日の先の受付：処方が下書きだけ', [{ id: 'v-early', day: TODAY, time: '09:10', department: gm, records: (o) => [soapRow(o, 'r-early', '架空計画さん')], rxDrafts: [draftBy(other)] }, last], '本日 先の受付（09:10 内科）に、確定した処方はありません（架空 次郎の処方の下書き・未確定）。', 'warning', 1, []],
    ['本日の先の受付：処方が取消だけ', [{ id: 'v-early', day: TODAY, time: '09:10', department: gm, records: (o) => [soapRow(o, 'r-early', '架空計画さん')], cancelled: 1 }, last], '本日 先の受付（09:10 内科）に、確定した処方はありません（取消した処方 1件）。', 'warning', 1, []],
    ['本日の先の受付：両方なし（1文にまとめる）', [{ id: 'v-early', day: TODAY, time: '09:10', department: gm, cancelled: 1 }, last], '本日 先の受付（09:10 内科）に、確定した医師の記録・処方はありません（取消した処方 1件）。', 'warning', 1, []],
  ]
  it.each(cases)('%s', async (_name, visits, sentence, kind, sentences, also) => {
    new Server(previousVisits(visits))
    show()
    await seen(sentence)
    expect(kindOf(sentence)).toBe(kind)
    const text = panelText()
    expect(text.match(/確定した(医師の記録・処方|処方|記録)はありません/g) ?? []).toHaveLength(sentences)
    for (const t of also) expect(text).toContain(squeeze(t))
    expect(times(text, 'この間の受診にも')).toBe(sentence.startsWith('この間の受診') ? 1 : 0)
  })

  it('両方そろっている前回には、どの文も出ない', async () => {
    new Server(previousVisits([last, older]))
    show()
    await seen('処方　前回（2026/11/14）')
    expect(panelText()).not.toMatch(/確定した(医師の記録・処方|処方|記録)はありません|のほかに、取消した|この間の受診にも|前回より前/)
  })

  it('4：前の受診がなければ、範囲を患者ID に限った文だけを出す（「初診」「受診なし」と書かない）', async () => {
    new Server(previousVisits([]))
    show()
    await seen('この患者ID では、この受付より前の受診は ZERO にありません。')
    expect(panelText()).not.toMatch(/初診|受診なし|処方はありません|記録はありません/)
  })
})

describe('REQ-302-4・受入条件2・PV-22：「前回まで」で、受診をさかのぼって読める', () => {
  it('新しい順に並び、開いているのは1件だけ。畳んだ行でも取消の件数が読める。続きを出すと末尾に足され、最後まで出したら範囲を限った文が出る。書いている記録は変わらない', async () => {
    const server = new Server(previousVisits([
      { ...last, voided: 1 }, older, { id: 'v-void', day: '2026-09-19', voided: 1 }, { id: 'v-cancel', day: '2026-08-22', records: (o) => [soapRow(o, 'r-c', '架空計画ろく')], cancelled: 1 },
    ], { nextBefore: 'v-cancel' }))
    server.more['e-1'] = continued([{ id: 'v-more', day: '2026-07-25', records: (o) => [soapRow(o, 'r-more', '架空計画なな')] }])
    show()
    fireEvent.change(await S(), { target: { value: '書いている途中の訴え' } })
    await openPast()
    await seen('この受付（本日 09:55）より前の受診です。新しい順に出しています。')
    const text = panelText()
    const order = ['2026/11/14（土）', '2026/10/17（土）', '2026/09/19（土）', '2026/08/22（土）'].map((d) => text.indexOf(d))
    expect(order.every((at, i) => at > -1 && (i === 0 || at > order[i - 1])), text).toBe(true)
    expect(text).toContain(`${PLAN}のS`)
    expect(text).not.toContain(OLD_PLAN)
    expect(text).toContain(squeeze('確定した医師の記録・処方はありません（取消した記録 1件）'))
    expect(text).toContain(squeeze('処方 なし（取消した処方 1件）'))
    expect(within(panel()).queryByRole('button', { name: /^開く.*2026\/09\/19/ })).toBeNull()

    const opened = await press(/^開く.*2026\/10\/17 糖尿病内科/)
    await seen(`${OLD_PLAN}のO`)
    expect(panelText()).toContain(OLD_DRUG)
    expect(panelText()).toContain(`${PLAN}のS`) // 前に開いた受診は開いたまま
    expect(document.activeElement).toBe(opened)
    expect(opened.getAttribute('aria-expanded')).toBe('true')

    await press(/^これより前の受診を出す/)
    await seen('2026/07/25（土）')
    expect(server.calls.find(isMore)?.query.get('before')).toBe('v-cancel')
    expect(times(panelText(), '2026/10/17（土）')).toBe(1)
    await seen('この患者ID では、これより前の受診は ZERO にありません。')
    expect(within(panel()).queryByRole('button', { name: /^これより前の受診を出す/ })).toBeNull()
    expect(((await S()) as HTMLTextAreaElement).value).toBe('書いている途中の訴え')
  })

  it('値だけを引用した記録の O は、文が空でも、引用した値が出る（空に見せない）', async () => {
    const quotation = {
      quotationId: 'q-1', section: 'objective', position: 1, sourceKind: 'preinterview_measurement', sourceId: 'm-weight', preinterviewId: 'pi-1', preinterviewVersionId: 'pv-1', preinterviewEncounterId: 'v-last', encounterId: 'v-last', sameEncounter: true,
      standardKind: 'body_weight', itemName: '体重', value: '64.2', unit: 'kg', measuredAt: jst(LAST, '09:45'), collectedOn: null, sourceName: null, reportId: null, linkNo: null, recordedBy: { staffId: 'n-1', displayName: '架空 看子' }, quotedAt: jst(LAST, '10:00'),
      sourceState: 'current', blockedCorrection: false, currentSourceId: null,
    }
    new Server(previousVisits([{ ...last, records: (o) => [soapRow(o, 'r-last', PLAN, { objective: '', quotations: [quotation] })] }]))
    show()
    await openPast()
    await seen('体重 64.2 kg')
    await openToday()
    await press(/S・O・A も見る/)
    await seen('体重 64.2 kg')
  })
})

describe('PV-20・HZ-142：この受付より後の受付があれば、2つのタブの両方に注意が出る', () => {
  const later13 = '本日、この受付より後の受付があります（ここには出していません）。処方や記録が済んでいることがあります。左の列の［過去の記録］で見てください。'
  const later10 = 'この受付より後にも受診があります（ここには出していません）。左の列の［過去の記録］で見てください。'

  it('今日の受付を開いていて、後の受付がある：13 の文。端末の時計が日をまたいでいても、応答の「今日か」で決める', async () => {
    new Server(previousVisits([last], { later: true }))
    show()
    await seen(later13)
    expect(kindOf(later13)).toBe('warning')
    // 「本日と前回」では、上の組の見出しのすぐ下（予診・前回の組より前）
    expect(panelText().indexOf(squeeze(later13))).toBeLessThan(panelText().indexOf(squeeze('前回から（')))
    await openPast()
    await seen(later13)
    expect(kindOf(later13)).toBe('warning')
    cleanup()
    vi.setSystemTime(new Date('2026-12-12T15:03:00Z')) // 端末では 12/13 0:03。サーバーは 12/12 のうちに読んだ
    new Server(previousVisits([last], { later: true }))
    show()
    await seen(later13)
    expect(panelText()).not.toContain(squeeze(later10))
  })

  it('前の日の受付を開いていて、後の日に受診がある：10 の文と「本日ではありません」', async () => {
    const server = new Server({})
    server.first['e-3'] = previousVisits([older], { encounterId: 'e-3', day: LAST, later: true })
    show(null, { patient: p1, encounterId: 'e-3' })
    await seen(later10)
    expect(kindOf(later10)).toBe('warning')
    await openPast()
    await seen(later10)
    expect(kindOf(later10)).toBe('warning')
    expect(panelText()).toContain(squeeze('この受付（2026/11/14 09:40。本日ではありません）より前の受診です。'))
    expect(panelText()).not.toContain(squeeze(later13))
  })

  it('後の受付がなければ、どちらの文も、どちらのタブにも出ない', async () => {
    new Server(previousVisits([last]))
    show()
    await seen('処方　前回（2026/11/14）')
    expect(panelText()).not.toMatch(/後の受付があります|後にも受診があります/)
    await openPast()
    await seen('より前の受診です。')
    expect(panelText()).not.toMatch(/後の受付があります|後にも受診があります/)
  })
})

describe('受入条件3・PV-21・PV-22・HZ-141・HZ-149：訂正中と、訂正の前の版への追記が、当たるものにだけ印が付く', () => {
  const stale = '第1版に対して書いた追記です（今は第2版）'
  it.each([['本日と前回', false], ['前回まで', true]])('%s', async (_name, past) => {
    new Server(previousVisits([{
      ...last,
      records: (o) => [
        soapRow(o, 'r-a', PLAN, { versionId: 'r-a-v2', versionNumber: 2, addenda: [addendumRow(o, 'ad-1', 1, '架空追記いち'), addendumRow(o, 'ad-2', 2, '架空追記に')] }),
        soapRow(o, 'r-b', OLD_PLAN, { correctionInProgress: { author: other, versionNumber: 2 } }),
      ],
      rx: (o) => [rxRow(o, 'x-a', DRUG), rxRow(o, 'x-b', OLD_DRUG, { versionId: 'x-b-v2', versionNumber: 2, correctionInProgress: { author: other, versionNumber: 3 } })],
    }]))
    show()
    if (past) await openPast()
    await seen('架空追記に')
    const text = panelText()
    expect(times(text, stale)).toBe(1)
    expect(text).not.toContain('第2版に対して書いた追記')
    expect(text.indexOf(squeeze(stale))).toBeLessThan(text.indexOf('架空追記いち'))
    expect(text).toContain('追記あり（2件）')
    const rxNote = squeeze('訂正する前の内容です。（架空 次郎が第3版を下書き中）')
    const recordNote = squeeze('訂正する前の内容です。（架空 次郎が第2版を下書き中）')
    expect(times(text, rxNote)).toBe(1)
    expect(times(text, recordNote)).toBe(1)
    expect(times(text, '訂正中')).toBe(2)
    // 訂正中でない処方・記録の後、訂正中のものの所に出る
    expect(text.indexOf(DRUG)).toBeLessThan(text.indexOf(rxNote))
    expect(text.lastIndexOf('架空追記に')).toBeLessThan(text.indexOf(recordNote))
  })
})

describe('受入条件3・PV-4・PV-26・HZ-122・HZ-139：古い版は、訂正済みと分かる形でだけ出る', () => {
  const o: Owner = { patientId: 'p-1', encounterId: 'v-last' }
  const corrected: VisitSpec = {
    ...last,
    records: (x) => [soapRow(x, 'r-last', PLAN, { versionId: 'r-last-v2', versionNumber: 2 })],
    rx: (x) => [rxRow(x, 'x-last', DRUG, { versionId: 'x-last-v2', versionNumber: 2 })],
  }
  const open = async (what: 'x-last' | 'r-last') => {
    const buttons = within(panel()).getAllByRole('button', { name: /古い版を見る/ })
    expect(buttons).toHaveLength(2) // 処方、記録の順（6.3）
    await act(async () => { fireEvent.click(buttons[what === 'x-last' ? 0 : 1]) })
  }

  it.each([['前回', false], ['前回より前', true]])('PV-26：%s の処方の版の一覧に「今の処方」と書かない', async (_name, earlier) => {
    const visit = earlier ? { ...corrected, id: 'v-older', day: OLDER, records: undefined } : { ...corrected, records: undefined }
    const server = new Server(previousVisits(earlier ? [{ ...last, rx: undefined }, visit] : [visit]))
    server.versions['/api/prescriptions/x-last/versions'] = rxVersions({ ...o, encounterId: visit.id }, 'x-last', [rxVersion('x-last', 2, DRUG), rxVersion('x-last', 1, OLD_DRUG)])
    show()
    await seen(earlier ? '処方　前回より前（2026/10/17）' : '処方　前回（2026/11/14）')
    expect(panelText()).not.toContain(OLD_DRUG)
    await press(/古い版を見る/)
    await seen('この処方の最新の版')
    await press(/^第1版の中身を開く/)
    await seen('第1版（古い版）の中身です。この処方は第2版に訂正されています。')
    expect(panelText()).toContain(OLD_DRUG)
    await press(/^第2版の中身を開く/)
    await settle()
    expect(panelText()).not.toContain('今の処方')
    await press(/古い版を閉じる/)
    await notOnBody()
    expect(panelText()).not.toContain(OLD_DRUG)
  })

  it('記録の古い版は［古い版を見る］から開いたときだけ出る', async () => {
    const server = new Server(previousVisits([corrected]))
    server.versions['/api/records/r-last/versions'] = recordVersions(o, 'r-last', 2)
    server.versions['/api/records/r-last/versions/r-last-v1'] = recordVersion(o, 'r-last', 1, 2, '架空の古い計画')
    show()
    await seen(PLAN)
    expect(document.body.textContent).not.toContain('架空の古い計画')
    await open('r-last')
    await waitFor(() => expect(panelText()).toContain('訂正済み'))
    expect(within(panel()).queryByRole('button', { name: /この版を印刷する/ })).toBeNull()
  })

  const cancellation = { cancelledVersionNumber: 2, cancelledAt: jst(TODAY, '10:13'), cancelledBy: me, cause: 'mixup', reason: '架空の取消の理由', }
  const voiding = { voidedAt: jst(TODAY, '10:13'), voidedBy: other, reason: '架空の取消の理由' }
  const secret = '架空の別の人の内容'
  it.each<[string, 'x-last' | 'r-last', Json]>([
    ['処方が取消されていた', 'x-last', rxVersions(o, 'x-last', [rxVersion('x-last', 2, secret), rxVersion('x-last', 1, secret)], { cancellation })],
    ['処方が訂正されていた（第3版）', 'x-last', rxVersions(o, 'x-last', [rxVersion('x-last', 3, secret), rxVersion('x-last', 2, secret), rxVersion('x-last', 1, secret)])],
    ['記録が取消されていた', 'r-last', recordVersions(o, 'r-last', 2, { voiding })],
    ['記録が訂正されていた（第3版）', 'r-last', recordVersions(o, 'r-last', 3)],
  ])('PV-4：読んだ後に%s：版の一覧も中身も出さず、読み直しを頼む', async (_name, what, body) => {
    const server = new Server(previousVisits([corrected]))
    server.versions[what === 'x-last' ? '/api/prescriptions/x-last/versions' : '/api/records/r-last/versions'] = body
    show()
    await seen(PLAN)
    await open(what)
    const text = `この${what === 'x-last' ? '処方' : '記録'}は、読んだ後に取消か訂正がされています。［読み直す］を押してください。`
    await seen(text)
    expect(kindOf(text)).toBe('warning')
    expect(document.body.textContent).not.toContain(secret)
    expect(document.body.textContent).not.toContain('架空の取消の理由')
    expect(within(panel()).queryByRole('button', { name: /中身を開く|この版を開く/ })).toBeNull()
  })

  it.each<['x-last' | 'r-last']>([['x-last'], ['r-last']])('PV-6・HZ-007：版の読み（%s）が別の患者のものなら、中身も一覧も出さない', async (what) => {
    const server = new Server(previousVisits([corrected]))
    const wrong = { ...o, patientId: 'p-2' }
    server.versions['/api/prescriptions/x-last/versions'] = rxVersions(wrong, 'x-last', [rxVersion('x-last', 2, secret), rxVersion('x-last', 1, secret)])
    server.versions['/api/records/r-last/versions'] = recordVersions(wrong, 'r-last', 2)
    show()
    await seen(PLAN)
    await open(what)
    await waitFor(() => expect(server.count(what === 'x-last' ? isRxVersions : isRecordVersions)).toBe(1))
    await settle()
    expect(document.body.textContent).not.toContain(secret)
    expect(within(panel()).queryByRole('button', { name: /中身を開く|この版を開く/ })).toBeNull()
  })

  it('読み直しで版が変わったら、開いていた版の一覧は閉じる', async () => {
    const server = new Server(previousVisits([{ ...corrected, records: undefined }]))
    server.versions['/api/prescriptions/x-last/versions'] = rxVersions(o, 'x-last', [rxVersion('x-last', 2, DRUG), rxVersion('x-last', 1, OLD_DRUG)])
    show()
    await seen(DRUG)
    await press(/古い版を見る/)
    await seen('この処方の最新の版')
    server.first['e-1'] = previousVisits([{ ...corrected, records: undefined, rx: (x) => [rxRow(x, 'x-last', '架空の第3版の薬', { versionId: 'x-last-v3', versionNumber: 3 })] }])
    await press(/^読み直す/)
    await seen('架空の第3版の薬')
    expect(panelText()).not.toContain('この処方の最新の版')
  })
})

describe('受入条件4・PV-6・HZ-006・HZ-007：応答に別の患者・別の受付のものが1つでもあれば、何も出さない', () => {
  const wrong: Owner = { patientId: 'p-2', encounterId: 'v-last' }
  const refusal = '開いている患者と違う記録が返ったため、表示しません。患者を開き直してください。'
  const cases: [string, Json][] = [
    ['記録の行', previousVisits([{ ...last, records: () => [soapRow(wrong, 'r-last', PLAN)] }])],
    ['2件目の処方の行', previousVisits([{ ...last, rx: (o) => [rxRow(o, 'x-last', DRUG), rxRow(wrong, 'x-2', OLD_DRUG)] }])],
    ['追記', previousVisits([{ ...last, records: (o) => [soapRow(o, 'r-last', PLAN, { addenda: [addendumRow(wrong, 'ad-1', 1, '架空追記いち')] })] }])],
    ['受診の行', previousVisits([], { over: { visits: [visitRow('p-1', last), { ...visitRow('p-1', { id: 'v-older', day: OLDER }), patientId: 'p-2' }] } })],
    ['referencedVisits の受診の行', previousVisits([last], { over: { referencedVisits: [visitRow('p-2', older)] } })],
    ['応答の患者', previousVisits([last], { over: { patientId: 'p-2' } })],
    ['応答の受付', previousVisits([last], { over: { encounterId: 'e-3' } })],
  ]
  it.each(cases)('%s が違う', async (_name, body) => {
    new Server(body)
    show()
    await seen(refusal)
    expect(kindOf(refusal)).toBe('error')
    for (const past of [false, true]) {
      if (past) await openPast()
      await seen(refusal)
      for (const content of [PLAN, OLD_PLAN, DRUG, OLD_DRUG, '架空追記いち', LAST.replaceAll('-', '/')]) expect(panelText(), content).not.toContain(content)
    }
  })

  it('続きの読みに別の患者の行があれば、その受診を出さない', async () => {
    const server = new Server(previousVisits([last], { nextBefore: 'v-last' }))
    server.more['e-1'] = continued([{ ...older, records: () => [soapRow({ patientId: 'p-2', encounterId: 'v-older' }, 'r-x', '架空の別の人の計画')] }])
    show()
    await openPast()
    await press(/^これより前の受診を出す/)
    await seen(refusal)
    expect(document.body.textContent).not.toContain('架空の別の人の計画')
    expect(panelText()).not.toContain('2026/10/17')
  })
})

describe('受入条件4・PV-5・HZ-006：遅れて届いた応答は、切り替えた後の患者・受付に出ず、画面を離れた後は何も送らない', () => {
  const mine = '架空の遅れた計画'
  const reads: [string, (c: Call) => boolean, (server: Server) => Promise<unknown>][] = [
    ['最初の読み', isFirst, async (server) => waitFor(() => expect(server.count(isFirst)).toBe(1))],
    ['読み直し', isFirst, async () => press(/^読み直す/)],
    ['続き', isMore, async () => { await openPast(); await press(/^これより前の受診を出す/) }],
    ['処方の版', isRxVersions, async () => act(async () => { fireEvent.click(within(panel()).getAllByRole('button', { name: /古い版を見る/ })[0]) })],
    ['記録の版', isRecordVersions, async () => act(async () => { fireEvent.click(within(panel()).getAllByRole('button', { name: /古い版を見る/ })[1]) })],
  ]
  const moves: [string, Shown | null][] = [
    ['同じ読みの別の患者を開く', { patient: p2, encounterId: 'e-2' }],
    ['同じ患者の別の受付を開く', { patient: p1, encounterId: 'e-3' }],
    ['画面を離れる', null],
  ]
  const cases = reads.flatMap(([read, when, start]) => moves.map(([move, next]) => [read, move, when, start, next] as const))

  it.each(cases)('%s を待つ間に、%s', async (read, _move, when, start, next) => {
    const o: Owner = { patientId: 'p-1', encounterId: 'v-last' }
    const visit: VisitSpec = { ...last, records: (x) => [soapRow(x, 'r-last', PLAN, { versionId: 'r-last-v2', versionNumber: 2 })], rx: (x) => [rxRow(x, 'x-last', DRUG, { versionId: 'x-last-v2', versionNumber: 2 })] }
    const server = new Server(previousVisits([visit], { nextBefore: 'v-last' }))
    server.first['e-2'] = previousVisits([{ id: 'v-b', records: (x) => [soapRow(x, 'r-b', '晴子の計画')] }], { patientId: 'p-2', encounterId: 'e-2' })
    server.first['e-3'] = previousVisits([{ ...older, records: (x) => [soapRow(x, 'r-older', '別の受付の計画')] }], { encounterId: 'e-3', day: LAST })
    const late: VisitSpec = { ...last, records: (x) => [soapRow(x, 'r-late', mine)] }
    server.more['e-1'] = continued([{ ...late, id: 'v-late', day: OLDER }])
    server.versions['/api/prescriptions/x-last/versions'] = rxVersions(o, 'x-last', [rxVersion('x-last', 2, mine), rxVersion('x-last', 1, mine)])
    server.versions['/api/records/r-last/versions'] = recordVersions({ ...o }, 'r-last', 2, { author: { staffId: 'd-9', displayName: mine } })

    let release: () => void
    let view: ReturnType<typeof show>
    if (read === '最初の読み') {
      server.first['e-1'] = previousVisits([late])
      release = server.hold(when)
      view = show()
      await S()
      await start(server)
    } else {
      view = show()
      await seen(PLAN)
      if (read === '読み直し') server.first['e-1'] = previousVisits([late])
      release = server.hold(when)
      const before = server.count(when)
      await start(server)
      await waitFor(() => expect(server.count(when)).toBeGreaterThan(before))
    }
    expect(document.body.textContent).not.toContain(mine)

    view.go(next)
    if (next !== null) {
      await S()
      await seen(next.encounterId === 'e-2' ? '晴子の計画' : '別の受付の計画')
      expect(tab(/と前回$/).getAttribute('aria-selected')).toBe('true') // 既定のタブから始める
    } else await settle()
    const sent = server.calls.length
    await act(async () => release())
    await settle()
    await settle()

    expect(document.body.textContent).not.toContain(mine)
    expect(document.body.textContent).not.toContain(PLAN)
    expect(document.body.textContent).not.toContain(DRUG)
    if (next === null) expect(server.calls.slice(sent).map((c) => c.url)).toEqual([])
    else {
      expect(server.calls.slice(sent).filter((c) => c.path.includes('e-1') || isRxVersions(c) || isRecordVersions(c)).map((c) => c.url)).toEqual([])
      expect(panelText()).toContain(next.encounterId === 'e-2' ? '晴子の計画' : '別の受付の計画')
    }
  })

  it('6.6 の1：待つ間は「読み込んでいます」と出し、前の患者の内容を残さない。SOAP は待たずに書ける', async () => {
    const server = new Server(previousVisits([last]))
    server.first['e-2'] = previousVisits([{ id: 'v-b', records: (x) => [soapRow(x, 'r-b', '晴子の計画')] }], { patientId: 'p-2', encounterId: 'e-2' })
    const view = show()
    await seen(PLAN)
    const release = server.hold((c) => isFirst(c) && c.path.includes('e-2'))
    view.go({ patient: p2, encounterId: 'e-2' })
    const s = (await S()) as HTMLTextAreaElement
    await seen('前回の記録と処方を読み込んでいます…')
    expect(document.body.textContent).not.toContain(PLAN)
    s.focus()
    fireEvent.change(s, { target: { value: '待つ間に書いた訴え' } })
    await act(async () => release())
    await seen('晴子の計画')
    expect(document.activeElement).toBe(s) // 届いてもフォーカスを奪わない（PV-10）
    expect(s.value).toBe('待つ間に書いた訴え')
  })
})

describe('PV-9・HZ-122：読めないとき・読み直せないときに、内容の古さを取り違えない', () => {
  it('2：初めての読みの失敗は、「前回がない」と読ませない。［読み直す］で読める。書いている記録はそのまま', async () => {
    const server = new Server(previousVisits([last]))
    server.next(isFirst, () => problem(500, 'internal-error'))
    show()
    fireEvent.change(await S(), { target: { value: '書いている途中の訴え' } })
    const text = '前回の記録と処方を読み込めませんでした。前回がないという意味ではありません。書いている記録はそのままです。［読み直す］を押してください。'
    await seen(text)
    expect(kindOf(text)).toBe('error')
    expect(panelText()).not.toContain('より前の受診は ZERO にありません')
    await press(/^読み直す/)
    await seen(PLAN)
    expect(panelText()).not.toContain(squeeze(text))
    expect(((await S()) as HTMLTextAreaElement).value).toBe('書いている途中の訴え')
    await notOnBody()
  })

  it('3：読み直しの失敗は、前の内容に「古い表示」と時点を付けて残す。次に読めたら消える', async () => {
    const server = new Server(previousVisits([last]))
    show()
    await seen(PLAN)
    server.first['e-1'] = previousVisits([{ ...last, records: (o) => [soapRow(o, 'r-last', '読み直した計画')] }], { readAt: jst(TODAY, '10:20') })
    server.next(isFirst, () => problem(500, 'internal-error'))
    await press(/^読み直す/)
    const text = '読み直せませんでした。下は 10:12 時点の内容で、その後の訂正・取消は出ていません。'
    await seen(text)
    expect(kindOf(text)).toBe('warning')
    expect(panelText()).toContain('古い表示')
    expect(panelText()).toContain(PLAN)
    await notOnBody()
    await press(/^読み直す/)
    await seen('読み直した計画')
    expect(panelText()).toContain('10:20時点の内容')
    expect(panelText()).not.toMatch(/古い表示|読み直せませんでした/)
    await notOnBody()
  })

  it('11：続きの読みの失敗は、出ている行を残し、「まだ続きがあります」と書く。もう一度押すと読める', async () => {
    const server = new Server(previousVisits([last], { nextBefore: 'v-last' }))
    server.more['e-1'] = continued([older])
    show()
    await openPast()
    server.next(isMore, () => problem(500, 'internal-error'))
    await press(/^これより前の受診を出す/)
    const text = 'これより前の受診を読み込めませんでした。まだ続きがあります。もう一度［これより前の受診を出す］を押してください。'
    await seen(text)
    expect(kindOf(text)).toBe('error')
    expect(panelText()).toContain(PLAN)
    await notOnBody()
    await press(/^これより前の受診を出す/)
    await seen('2026/10/17（土）')
    expect(panelText()).not.toContain(squeeze(text))
  })

  it('続きを待つ間の2度押しは1回だけ送る。続きを待つ間に［読み直す］を押したら、遅れて届いた続きを足さない', async () => {
    const server = new Server(previousVisits([last], { nextBefore: 'v-last' }))
    server.more['e-1'] = continued([older])
    show()
    await openPast()
    const release = server.hold(isMore)
    const more = await press(/^これより前の受診を出す/)
    expect(more.getAttribute('aria-disabled')).toBe('true')
    await act(async () => { fireEvent.click(more) })
    expect(server.count(isMore)).toBe(1)
    server.first['e-1'] = previousVisits([{ ...last, records: (o) => [soapRow(o, 'r-last', '読み直した計画')] }], { nextBefore: 'v-last' })
    await press(/^読み直す/)
    await seen('読み直した計画')
    await act(async () => release())
    await settle()
    expect(panelText()).not.toContain('2026/10/17')
    expect(within(panel()).getAllByRole('button', { name: /^これより前の受診を出す/ })).toHaveLength(1)
  })
})

describe('PV-10：操作の後のフォーカス', () => {
  it('続きが届いたら足した最初の受診の［開く］へ。閉じる・開くではボタンに残る', async () => {
    const server = new Server(previousVisits([last], { nextBefore: 'v-last' }))
    server.more['e-1'] = continued([older])
    show()
    await openPast()
    await press(/^これより前の受診を出す/)
    await seen('2026/10/17（土）')
    await waitFor(() => expect(document.activeElement).toBe(within(panel()).getByRole('button', { name: /^開く.*2026\/10\/17/ })))
    await press(/^閉じる.*2026\/11\/14/)
    await notOnBody()
    expect(panelText()).not.toContain(PLAN)
  })

  it('続きの最初の受診に［開く］がなければ（取消だけ）、その受診の行へ移す', async () => {
    const server = new Server(previousVisits([last], { nextBefore: 'v-last' }))
    server.more['e-1'] = continued([{ id: 'v-gone', day: '2026-10-31', voided: 1 }, older])
    show()
    await openPast()
    await press(/^これより前の受診を出す/)
    await seen('2026/10/31（土）')
    await waitFor(() => {
      expect(document.activeElement).not.toBe(document.body)
      expect(squeeze(document.activeElement?.textContent)).toContain('2026/10/31')
      expect(squeeze(document.activeElement?.textContent)).not.toContain('2026/10/17')
    })
  })

  it('待つ間に S の欄へ移ったら、続き・読み直しが届いても奪わない', async () => {
    const server = new Server(previousVisits([last], { nextBefore: 'v-last' }))
    server.more['e-1'] = continued([older])
    show()
    await openPast()
    const s = await S()
    for (const [when, name] of [[isMore, /^これより前の受診を出す/], [isFirst, /^読み直す/]] as const) {
      const release = server.hold(when)
      await press(name)
      s.focus()
      await act(async () => release())
      await settle()
      expect(document.activeElement).toBe(s)
    }
  })
})

describe('PV-23・PV-25：開く理由とセッションの失効を取り違えず、選んだ理由を後の読みにも付ける', () => {
  const o: Owner = { patientId: 'p-1', encounterId: 'v-last' }
  const visit: VisitSpec = { ...last, records: (x) => [soapRow(x, 'r-last', PLAN, { versionId: 'r-last-v2', versionNumber: 2 })], rx: (x) => [rxRow(x, 'x-last', DRUG, { versionId: 'x-last-v2', versionNumber: 2 })] }
  const make = () => {
    const server = new Server(previousVisits([visit], { nextBefore: 'v-last' }))
    server.more['e-1'] = continued([older])
    server.versions['/api/prescriptions/x-last/versions'] = rxVersions(o, 'x-last', [rxVersion('x-last', 2, DRUG), rxVersion('x-last', 1, OLD_DRUG)])
    server.versions['/api/records/r-last/versions'] = recordVersions(o, 'r-last', 2)
    return server
  }
  const old = (i: number) => act(async () => { fireEvent.click(within(panel()).getAllByRole('button', { name: /古い版を見る/ })[i]) })
  const chosen = 'result_followup'
  const reasonDialog = () => screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
  /** 読みの名前、要求、その読みを始める操作（最初の読みは画面を開くだけ）、読めたときに出る文、選ばなかったときの文 */
  const reads: [string, (c: Call) => boolean, (() => Promise<unknown>) | null, string, string][] = [
    ['最初の読み', isFirst, null, PLAN, 'この患者を開く理由を選ぶと、前回の記録と処方を読めます。'],
    ['読み直し', isFirst, () => press(/^読み直す/), PLAN, 'この患者を開く理由を選ぶと、前回の記録と処方を読めます。'],
    ['続き', isMore, async () => { await openPast(); await press(/^これより前の受診を出す/) }, '2026/10/17（土）', 'この患者を開く理由を選ぶと、前回の記録と処方を読めます。'],
    ['処方の版', isRxVersions, () => old(0), 'この処方の最新の版', 'この患者を開く理由を選ぶと、古い版を読めます。'],
    ['記録の版', isRecordVersions, () => old(1), '訂正済み', 'この患者を開く理由を選ぶと、古い版を読めます。'],
  ]
  const begin = async (server: Server, when: (c: Call) => boolean, start: (() => Promise<unknown>) | null, type: string) => {
    if (start === null) {
      server.next(when, () => problem(403, type))
      show()
      return
    }
    show()
    await seen(PLAN)
    server.next(when, () => problem(403, type))
    await start()
  }

  it.each(reads)('%s がふつうの 403：セッションを問い直し、理由の窓は出さない', async (_name, when, start) => {
    const server = make()
    await begin(server, when, start, 'forbidden')
    await waitFor(() => expect(env.onForbidden).toHaveBeenCalled())
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it.each(reads)('%s が access-reason-required：問い直さずに理由の窓を出し、選んだ理由を付けて送り直す。続く読みにも付ける', async (_name, when, start, text) => {
    const server = make()
    await begin(server, when, start, 'access-reason-required')
    const dialog = await reasonDialog()
    expect(env.onForbidden).not.toHaveBeenCalled()
    fireEvent.click(within(dialog).getByRole('radio', { name: '結果の確認と連絡' }))
    await act(async () => { fireEvent.click(within(dialog).getByRole('button', { name: '開く' })) })
    await seen(text)
    expect(server.calls.filter(when).at(-1)?.query.get('accessReason')).toBe(chosen)
    // 続く読み：処方の版と読み直し
    if (when === isMore) await openToday()
    if (when !== isRxVersions) {
      await old(0)
      await waitFor(() => expect(server.calls.filter(isRxVersions).at(-1)?.query.get('accessReason')).toBe(chosen))
    }
    await press(/^読み直す/)
    await waitFor(() => expect(server.calls.filter(isFirst).at(-1)?.query.get('accessReason')).toBe(chosen))
    expect(env.onForbidden).not.toHaveBeenCalled()
  })

  it.each(reads)('%s が access-reason-required で、選ばずに閉じた：読めていないと分かる文を出し、問い直さない', async (_name, when, start, _text, declined) => {
    const server = make()
    await begin(server, when, start, 'access-reason-required')
    const dialog = await reasonDialog()
    await act(async () => { fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' })) })
    await seen(declined)
    expect(env.onForbidden).not.toHaveBeenCalled()
    expect(within(panel()).getAllByRole('button', { name: /^読み直す/ }).length).toBeGreaterThan(0)
  })

  it('理由を選んで開いた患者では、最初の読みから、続き・処方の版・記録の版まで、その理由を付けて送る', async () => {
    const server = make()
    show('visit_preparation')
    await seen(PLAN)
    // 処方、記録の順（6.3）。押したボタンは［古い版を閉じる］に替わるので、処方を開いた後に残る［古い版を見る］は記録の1つだけ
    await old(0)
    await seen('この処方の最新の版')
    expect(within(panel()).getAllByRole('button', { name: /古い版を見る/ })).toHaveLength(1)
    await old(0)
    await seen('訂正済み')
    await openPast()
    await press(/^これより前の受診を出す/)
    await seen('2026/10/17（土）')
    for (const when of [isFirst, isMore, isRxVersions, isRecordVersions]) {
      const sent = server.calls.filter(when)
      expect(sent.length).toBeGreaterThan(0)
      expect(sent.every((c) => c.query.get('accessReason') === 'visit_preparation'), sent.map((c) => c.url).join(' ')).toBe(true)
    }
  })
})
