// #1629（採取の記録・番号で探す・取消・取り違え。リスクA。REQ-411）の画面の受入テストの共通の部品。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/specimen-collection.md 4節（口と判定の順）・5.1（応答の形）・10節（画面）。部品の名前は設計にないので、業務の枠（Workspace）を描き、
// 受付一覧の［予診を開く］（段L5）と左の列の［過去の記録］から入る。サーバーはまだないので、偽のサーバーは設計メモの判定の順・符号・項目名で書いた。
// 実装で項目名・符号が決まったら、本物の応答と1つずつ照らすこと（docs/process/lessons.md の「画面」）。
// 架空の患者だけを使う。P1 は架空 春子（本日の受付 e-1・e-3、前の日の受付 e-9 2026/11/14）、P2 は架空 栄子（受付 e-2）。
// 名前：試験だけが使う部品も *.test.tsx にし、末尾に偽のサーバー自身の試験を置く（CI のジョブの選び方が、ほかの名前を実装と数えるため）。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { callsTo, clockAt, nurseA, openP, problem, reply, servePreinterviews, show, textOf, type Kit } from '../records/preinterviewEditKit.test'
import { doctor, nurse, people, visits, type Call, type EncounterKey, type Json } from '../questionnaires/testkit.test'

export const nurseS: Session = { ...nurseA, permissions: [...nurseA.permissions, 'specimen.collect', 'specimen.collect.view'] }
/** 段は読めるが、書く権限（specimen.collect）のない職員。 */
export const readerS: Session = { ...nurseA, permissions: [...nurseA.permissions, 'specimen.collect.view'] }
export const mamoru = { staffId: 'n-2', displayName: '架空 護' }

/** 指示の番号（検査用の数字が合うものだけ）。O1 は P1 の本日の指示、O2 は P2 の指示、O3 は P1 の前の日の指示。 */
export const numbers = { o1: 'K0000059', o2: 'K0000045', o3: 'K0000037', unissued: 'K0000021', mistyped: 'K0000058' } as const

export type Specimen = 'blood' | 'urine' | 'other'
type Staff = { staffId: string; displayName: string }
export type Collection = { collectionId: string; encounterId: string; collectedBy: Staff; collectedAt: string }
export type Voided = Collection & { cause: 'patient_mixup' | 'record_error' | 'unusable'; reason: string; voidedBy: Staff; voidedAt: string }
export type Mixup = { mixupId: string; collectionId: string | null; reason: string; reportedBy: Staff; reportedAt: string }
export type State = { collection: Collection | null; voids: Voided[]; mixups: Mixup[] }
export type Order = {
  labOrderId: string; versionId: string; patientId: 'p-1' | 'p-2'; encounterId: string; orderedOn: string; orderNumber: string
  /** 生きている結果の結び付けがある。 */
  result: boolean
  /** この指示の結果かもしれない、生きた結び付けの報告（4.3.2 の5）。 */
  reportIds: string[]
  cancelled: boolean
  tests: Partial<Record<Specimen, string[]>>
  state: Partial<Record<Specimen, State>>
}

const empty = (): State => ({ collection: null, voids: [], mixups: [] })
export const at = (text: string) => new Date(`${text}+09:00`).toISOString()
export const collected = (collectionId: string, when: string, by: Staff = nurse, encounterId = 'e-1'): Collection => ({ collectionId, encounterId, collectedBy: by, collectedAt: at(when) })
export const voided = (c: Collection, cause: Voided['cause'], when: string, reason = '架空の理由'): Voided => ({ ...c, cause, reason, voidedBy: nurse, voidedAt: at(when) })
export const mixup = (collectionId: string | null, when: string, reason = '架空の取り違えの理由'): Mixup => ({ mixupId: `mx-${collectionId ?? 'none'}`, collectionId, reason, reportedBy: nurse, reportedAt: at(when) })

/** O1：P1 の本日の指示（血液と尿）。 */
export const order = (over: Partial<Order> = {}): Order => ({
  labOrderId: 'o-1', versionId: 'ov-1', patientId: 'p-1', encounterId: 'e-1', orderedOn: '2026-12-17', orderNumber: numbers.o1, result: false, reportIds: [], cancelled: false,
  tests: { blood: ['HbA1c', '空腹時血糖'], urine: ['尿一般'] }, state: {}, ...over,
})
export const orderOfP2 = (): Order => order({ labOrderId: 'o-2', versionId: 'ov-2', patientId: 'p-2', encounterId: 'e-2', orderNumber: numbers.o2 })
/** O3：P1 の前の日（2026/11/14）の指示。段には出ず、過去の記録にだけ出る。 */
export const oldOrder = (over: Partial<Order> = {}): Order => order({ labOrderId: 'o-3', versionId: 'ov-3', encounterId: 'e-9', orderedOn: '2026-11-14', orderNumber: numbers.o3, ...over })

export type SpecimenServer = { readonly kit: Kit; readonly orders: Order[]; me: Staff; readonly respond: (c: Call) => Response | undefined; readonly of: (id: string) => Order }

const kindsOf = (o: Order) => (['blood', 'urine', 'other'] as const).filter((s) => o.tests[s] !== undefined)
const stateOf = (o: Order, s: Specimen): State => (o.state[s] ??= empty())
/** その検体の最も新しい採取（生きているか取消したかによらない）。 */
const latestOf = (s: State): string | null => [...(s.collection === null ? [] : [s.collection]), ...s.voids].sort((a, b) => b.collectedAt.localeCompare(a.collectedAt))[0]?.collectionId ?? null
const progressOf = (o: Order) => (o.result ? 'ResultAvailable' : kindsOf(o).every((s) => stateOf(o, s).collection !== null) ? 'SpecimenCollected' : 'Ordered')
const specimensJson = (o: Order) => kindsOf(o).map((s) => ({ specimen: s, testNames: o.tests[s], ...stateOf(o, s), latestCollectionId: latestOf(stateOf(o, s)) }))
const itemsJson = (o: Order) =>
  kindsOf(o).flatMap((s) => o.tests[s]!.map((name) => ({ name, specimen: s }))).map((t, i) => ({ itemNo: i + 1, releaseId: 'rel-1', code: `ZL000${i + 1}`, name: t.name, source: 'ZERO架空マスタ', version: '2026.12.1', specimen: t.specimen, availability: 'ok' }))
const orderJson = (o: Order): Json => ({
  labOrderId: o.labOrderId, versionId: o.versionId, orderEncounterId: o.encounterId, author: doctor, orderedOn: o.orderedOn, finalizedAt: at(`${o.orderedOn}T10:00:00`), timing: 'same_day', scheduledOn: null,
  destination: 'outside', items: itemsJson(o), authoredByMe: false, orderNumber: o.orderNumber, progress: progressOf(o), specimens: specimensJson(o),
})
const resultJson = (o: Order): Json => ({ labOrderId: o.labOrderId, progress: progressOf(o), specimens: specimensJson(o) })
const historyJson = (o: Order): Json => ({
  patientId: o.patientId, labOrderId: o.labOrderId, versionId: o.versionId, versionNumber: 1, encounterId: o.encounterId, recordType: 'lab-order', profession: 'physician', status: 'finalized', author: doctor,
  clinicalAt: at(`${o.orderedOn}T09:30:00`), finalizedAt: at(`${o.orderedOn}T10:00:00`), finalizedBy: doctor, orderedOn: o.orderedOn, timing: 'same_day', scheduledOn: null, destination: 'outside',
  items: itemsJson(o), cancellation: null, serviceDate: o.orderedOn, acceptedAt: at(`${o.orderedOn}T09:30:00`), department: { id: 'dep-1', code: '01', name: '糖尿病内科' },
  orderNumber: o.orderNumber, progress: progressOf(o), specimens: specimensJson(o),
})

export const findPath = /^\/api\/encounters\/[^/]+\/lab-orders\/find-by-number$/
export const collectPath = /^\/api\/lab-orders\/[^/]+\/collections$/
export const voidPath = /^\/api\/lab-specimen-collections\/[^/]+\/void$/
export const mixupPath = /^\/api\/lab-orders\/[^/]+\/specimen-mixups$/
export const duePath = /^\/api\/encounters\/[^/]+\/lab-orders\/due$/

export function serveSpecimens(orders: Order[]): SpecimenServer {
  const kit = servePreinterviews([])
  const before = kit.server.first
  const done = new Map<string, { content: string; order: Order }>()
  let sequence = 0
  /** 冪等キー：同じ requestId・同じ中身なら 200 で今の状態、違えば 409。 */
  const again = (b: Json, content: string): Response | undefined => {
    const prior = done.get(String(b.requestId))
    if (prior === undefined) return undefined
    return prior.content === content ? reply(resultJson(prior.order)) : problem(409, 'request-id-reused')
  }
  const patientOf = (e: string) => (e === 'e-9' ? 'p-1' : visits[e as EncounterKey]?.patientId)

  const respond = (c: Call): Response | undefined => {
    const b = c.body
    const now = new Date().toISOString()
    let m = /^\/api\/encounters\/(e-[1234])\/lab-orders\/due$/.exec(c.path)
    if (m && c.method === 'GET') {
      const e = m[1] as EncounterKey
      const leftOver = (o: Order) => kindsOf(o).some((s) => stateOf(o, s).collection === null) && kindsOf(o).some((s) => latestOf(stateOf(o, s)) !== null || stateOf(o, s).mixups.length > 0)
      return reply({ encounterId: e, patientId: visits[e].patientId, items: server.orders.filter((o) => o.encounterId === e && !o.cancelled && (!o.result || leftOver(o))).map(orderJson) })
    }
    m = /^\/api\/encounters\/(e-[1234])\/lab-orders\/find-by-number$/.exec(c.path)
    if (m && c.method === 'POST') {
      const e = m[1] as EncounterKey
      const typed = String(b.orderNumber).normalize('NFKC').replace(/[\s-]/g, '').toUpperCase()
      if (!/^K\d{7}$/.test(typed) || typed === numbers.mistyped) return problem(400, 'lab-order-number-invalid')
      const o = server.orders.find((x) => x.orderNumber === typed)
      if (o === undefined) return problem(404, 'lab-order-number-not-found')
      if (o.patientId !== visits[e].patientId) return problem(409, 'lab-order-number-other-patient')
      if (o.cancelled) return problem(409, 'lab-order-not-current')
      const { patientId, ...person } = people[o.patientId]
      return reply({ encounterId: e, patientId, patient: { ...person, hasSameKana: false, hasActiveIdentityLink: false }, order: orderJson(o) })
    }
    m = /^\/api\/lab-orders\/([^/]+)\/collections$/.exec(c.path)
    if (m && c.method === 'POST') {
      const o = server.orders.find((x) => x.labOrderId === m![1])
      if (o === undefined) return problem(404, 'not-found')
      if (b.patientId !== o.patientId || patientOf(String(b.encounterId)) !== o.patientId) return problem(409, 'lab-order-context-mismatch')
      if (b.orderNumber !== o.orderNumber) return problem(409, 'lab-order-number-mismatch')
      const sent = [...(b.specimens as Specimen[])].sort()
      const content = JSON.stringify(['collect', o.labOrderId, b.encounterId, sent])
      const same = again(b, content)
      if (same !== undefined) return same
      if (o.cancelled) return problem(409, 'lab-order-not-current')
      if (b.expectedVersionId !== o.versionId) return problem(409, 'lab-order-version-conflict')
      if (sent.length === 0 || sent.some((s) => o.tests[s] === undefined)) return problem(400, 'specimen-not-in-order')
      if (sent.some((s) => stateOf(o, s).collection !== null)) return problem(409, 'specimen-already-collected')
      for (const s of sent) stateOf(o, s).collection = { collectionId: `c-new-${++sequence}`, encounterId: String(b.encounterId), collectedBy: server.me, collectedAt: now }
      done.set(String(b.requestId), { content, order: o })
      return reply(resultJson(o), 201)
    }
    m = /^\/api\/lab-specimen-collections\/([^/]+)\/void$/.exec(c.path)
    if (m && c.method === 'POST') {
      for (const o of server.orders)
        for (const s of kindsOf(o)) {
          const state = stateOf(o, s)
          const live = state.collection?.collectionId === m[1] ? state.collection : null
          const gone = state.voids.find((v) => v.collectionId === m![1])
          if (live === null && gone === undefined) continue
          if (b.patientId !== o.patientId || b.encounterId !== (live ?? gone)!.encounterId) return problem(409, 'lab-order-context-mismatch')
          const content = JSON.stringify(['void', m[1], b.cause, b.reason])
          const same = again(b, content)
          if (same !== undefined) return same
          if (live === null) return problem(409, 'collection-already-voided')
          state.voids.push({ ...live, cause: b.cause as Voided['cause'], reason: String(b.reason), voidedBy: server.me, voidedAt: now })
          state.collection = null
          done.set(String(b.requestId), { content, order: o })
          return reply(resultJson(o))
        }
      return problem(404, 'not-found')
    }
    m = /^\/api\/lab-orders\/([^/]+)\/specimen-mixups$/.exec(c.path)
    if (m && c.method === 'POST') {
      const o = server.orders.find((x) => x.labOrderId === m![1])
      if (o === undefined) return problem(404, 'not-found')
      if (b.patientId !== o.patientId || b.encounterId !== o.encounterId) return problem(409, 'lab-order-context-mismatch')
      const s = b.specimen as Specimen
      const collectionId = b.collectionId as string | null
      if (o.tests[s] === undefined) return problem(400, 'specimen-not-in-order')
      const state = stateOf(o, s)
      if (collectionId !== null && state.collection?.collectionId !== collectionId && !state.voids.some((v) => v.collectionId === collectionId)) return problem(409, 'lab-order-context-mismatch')
      const content = JSON.stringify(['mixup', o.labOrderId, s, collectionId, b.reason])
      const same = again(b, content)
      if (same !== undefined) return same
      if (collectionId === null && b.latestCollectionId !== latestOf(state)) return problem(409, 'specimen-collection-changed')
      if (state.mixups.some((x) => x.collectionId === collectionId)) return problem(409, 'specimen-mixup-already-recorded')
      if (o.reportIds.length > 0) return problem(409, 'lab-order-has-results', { reportIds: o.reportIds })
      state.mixups.push({ mixupId: `mx-new-${++sequence}`, collectionId, reason: String(b.reason), reportedBy: server.me, reportedAt: now })
      if (collectionId !== null && state.collection?.collectionId === collectionId) {
        state.voids.push({ ...state.collection, cause: 'patient_mixup', reason: String(b.reason), voidedBy: server.me, voidedAt: now })
        state.collection = null
      }
      done.set(String(b.requestId), { content, order: o })
      return reply(resultJson(o), 201)
    }
    m = /^\/api\/record-history\/(p-[12])$/.exec(c.path)
    if (m && c.method === 'GET')
      return reply({ patientId: m[1], records: [], otherDrafts: [], truncated: false, omittedItemTypes: [], otherItems: server.orders.filter((o) => o.patientId === m![1] && !o.cancelled).sort((x, y) => y.orderedOn.localeCompare(x.orderedOn)).map(historyJson) })
    return undefined
  }
  const server: SpecimenServer = {
    kit, orders, me: nurse, respond,
    of: (id) => {
      const o = server.orders.find((x) => x.labOrderId === id)
      if (o === undefined) throw new Error(`指示 ${id} がない`)
      return o
    },
  }
  kit.server.first = (c) => respond(c) ?? before(c)
  return server
}

export const sent = (server: SpecimenServer, path: RegExp) => callsTo(server.kit.server, 'POST', path)
/** この部品の書く口（採取・取消・取り違え）へ送った数。 */
export const writes = (server: SpecimenServer) => sent(server, collectPath).length + sent(server, voidPath).length + sent(server, mixupPath).length

// ---- 画面の操作 ----

export const collectTitle = '採取を記録する'
export const voidTitle = '採取を取消にする'
export const mixupTitle = '検体の取り違えを記録する'
export const stage = () => screen.getByRole('region', { name: /^本日の検査/ })

/** 予診の画面（段L5）を開き、段を読み終えるまで待つ。 */
export async function openStage(e: EncounterKey = 'e-1', who: Session = nurseS): Promise<HTMLElement> {
  show(who)
  await openP(e)
  await waitFor(() => expect(textOf(stage())).toMatch(/時点/))
  return stage()
}
/** 過去の記録の、検査の指示の行。 */
export function historyRow(labOrderId: string): HTMLElement {
  const found = document.querySelector<HTMLElement>(`[data-lab-order-id="${labOrderId}"]`)
  if (found === null) throw new Error(`過去の記録に、指示 ${labOrderId} の行がない`)
  return found
}

/**
 * 同じ名前のボタンが並ぶとき、決まった文字（検体の名前・採取の時刻など）に最も近いものを返す。行の作り（表・並び・定義の一覧）を決めつけないため。
 * 文字を全部含む最も近い祖先までの段数で比べ、並んだら落とす（どの採取のボタンか、画面の作りから決まらない）。
 */
export function buttonNear(root: HTMLElement, action: string, ...texts: string[]): HTMLButtonElement {
  const found = within(root).getAllByRole<HTMLButtonElement>('button', { name: new RegExp(`${action}$`) }).flatMap((b) => {
    let depth = 0
    for (let e: HTMLElement | null = b; e !== null && root.contains(e); e = e.parentElement, depth++)
      if (texts.every((t) => textOf(e).includes(t.replace(/\s+/g, '')) || (e === b && (b.getAttribute('aria-label') ?? '').includes(t)))) return [{ b, depth }]
    return []
  })
  found.sort((x, y) => x.depth - y.depth)
  if (found.length === 0) throw new Error(`「${texts.join('・')}」の［${action}］がない`)
  if (found.length > 1 && found[0]!.depth === found[1]!.depth) throw new Error(`「${texts.join('・')}」の［${action}］が1つに決まらない`)
  return found[0]!.b
}
/** ブラウザと同じく、押したボタンにフォーカスを置いてから押す。 */
export function pressOn(target: HTMLElement): void {
  target.focus()
  fireEvent.click(target)
}

export async function openCollect(root: HTMLElement = stage()): Promise<HTMLElement> {
  pressOn(within(root).getByRole('button', { name: collectTitle }))
  return screen.findByRole('dialog', { name: collectTitle })
}
export const numberBox = (dialog: HTMLElement) => within(dialog).getByLabelText<HTMLInputElement>(/^ラベルの指示の番号/)
export function typeNumber(dialog: HTMLElement, value: string): void {
  fireEvent.change(numberBox(dialog), { target: { value } })
}
export const find = (dialog: HTMLElement) => fireEvent.click(within(dialog).getByRole('button', { name: '指示を確かめる' }))
export const specimenBox = (dialog: HTMLElement, name: string) => within(dialog).getByRole<HTMLInputElement>('checkbox', { name: new RegExp(name) })
export const submit = (dialog: HTMLElement, name: string) => within(dialog).getByRole<HTMLButtonElement>('button', { name })
/** 番号を打って、この患者の指示が出るまで。 */
export async function foundOrder(dialog: HTMLElement, value: string = numbers.o1): Promise<void> {
  typeNumber(dialog, value)
  find(dialog)
  await waitFor(() => expect(textOf(dialog)).toContain('この患者の指示です'))
}
export const causeRadio = (dialog: HTMLElement, name: RegExp) => within(dialog).getByRole<HTMLInputElement>('radio', { name })
export const causes = { mixup: /別の患者の検体だった/, error: /記録の誤り/, unusable: /検体が使えない/ } as const
export const reasonBox = (dialog: HTMLElement) => within(dialog).getByLabelText<HTMLTextAreaElement>(/理由（500文字まで）/)
export const writeReason = (dialog: HTMLElement, text: string) => fireEvent.change(reasonBox(dialog), { target: { value: text } })

// ---- 偽のサーバー自身の試験（このファイルを直接流すときだけ） ----

if (expect.getState().testPath?.endsWith('specimenKit.test.tsx') === true)
  describe('試験の部品：採取の偽のサーバーが、設計メモ 4節の順で断る（#1629）', () => {
    const post = async (path: string, body: Json) => {
      const r = await fetch(path, { method: 'POST', body: JSON.stringify(body) })
      const json = (await r.json()) as Json
      return [r.status, json.type ?? null]
    }
    const urn = (type: string) => `urn:zero:problem:${type}`
    it('別の患者の番号・番号の食い違い・2度目の採取・古い「採取の記録なし」・結果のある取り違えを断り、送り直しには 200 を返す', async () => {
      clockAt('2026-12-17T10:42:00')
      const server = serveSpecimens([order(), orderOfP2()])
      const findUrl = '/api/encounters/e-1/lab-orders/find-by-number'
      expect(await post(findUrl, { orderNumber: numbers.mistyped })).toEqual([400, urn('lab-order-number-invalid')])
      expect(await post(findUrl, { orderNumber: numbers.unissued })).toEqual([404, urn('lab-order-number-not-found')])
      expect(await post(findUrl, { orderNumber: numbers.o2 })).toEqual([409, urn('lab-order-number-other-patient')])
      expect(await post(findUrl, { orderNumber: numbers.o1 })).toEqual([200, null])
      const body = { requestId: 'r-1', patientId: 'p-1', encounterId: 'e-1', expectedVersionId: 'ov-1', orderNumber: numbers.o1, specimens: ['blood'] }
      const url = '/api/lab-orders/o-1/collections'
      expect(await post(url, { ...body, patientId: 'p-2' })).toEqual([409, urn('lab-order-context-mismatch')])
      expect(await post(url, { ...body, orderNumber: numbers.o2 })).toEqual([409, urn('lab-order-number-mismatch')])
      expect(await post(url, body)).toEqual([201, null])
      expect(await post(url, body)).toEqual([200, null])
      expect(await post(url, { ...body, requestId: 'r-2' })).toEqual([409, urn('specimen-already-collected')])
      const mixups = '/api/lab-orders/o-1/specimen-mixups'
      const wrong = { requestId: 'r-3', patientId: 'p-1', encounterId: 'e-1', specimen: 'blood', collectionId: null, latestCollectionId: null, reason: 'x' }
      expect(await post(mixups, wrong)).toEqual([409, urn('specimen-collection-changed')])
      server.of('o-1').reportIds = ['rep-1']
      expect(await post(mixups, { ...wrong, collectionId: 'c-new-1' })).toEqual([409, urn('lab-order-has-results')])
      server.of('o-1').reportIds = []
      expect(server.of('o-1').state.blood).toMatchObject({ collection: { collectionId: 'c-new-1' }, voids: [], mixups: [] })
      expect(await post(mixups, { ...wrong, collectionId: 'c-new-1' })).toEqual([201, null])
      expect(server.of('o-1').state.blood).toMatchObject({ collection: null, voids: [{ cause: 'patient_mixup' }], mixups: [{ collectionId: 'c-new-1' }] })
      expect(server.of('o-2').state).toEqual({})
    })
  })
