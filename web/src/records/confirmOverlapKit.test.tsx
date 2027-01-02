// #1322（リスクA）の受入テストの部品（実装前。テスト担当）：処方・検査の指示・栄養指導の依頼の下書きと、追記の下書きがある受付の診察画面を、Workspace ごと開く。
// 偽のサーバーは addendumTestkit（記録・追記）と correctionKit（処方の一覧の形）を使い、検査・依頼の応答は labOrders/api.ts・nutritionRequests/api.ts が読む形に合わせた。
// 保存・確定は、本文の患者・受付・版（revision）が違えば本物と同じ符号で断る。架空の患者・職員・薬だけを使う。
// 名前を部品らしい .tsx にすると CI の規則が実装のファイルと数えるので、試験のファイルにして自身の試験を1件置いた。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { draft as rxDraft, line, listJson, p1 as rxPatient, rx, visit, world, type Json as RxJson } from '../prescriptions/correctionKit.test'
import { expectNeverShown, expectNeverStacked, expectOnly } from '../shell/windowWatch.test'
import { Workspace } from '../shell/Workspace'
import { button, draftCard, field, json, me, newDraft, noDialog, original, patient, press, problem, Server, settle, type, type Addendum, type Call, type Json, type Reply } from './addendumTestkit.test'

export const leaveTitle = '画面を移る前に確かめてください'
export const logoutTitle = 'ログアウトする前に確かめてください'
export const stay = 'この画面に残る'
export const reasonTitle = /この患者を開く理由を選んでください/
export const written = '電話の内容を書き足した所見'

// ---- 場面：患者 p-1（p-2 と「同一人物の疑い」で結び付く）の受付 e-1。処方・検査・依頼の下書きが1つずつ、確定した処方・検査・依頼が1つずつ、追記の下書きが1つ ----

const session: Session = {
  userId: 'dev-doctor', displayName: '架空 一郎', roles: ['physician'], idleTimeoutSeconds: 600, environment: null,
  permissions: [
    'patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.history.read', 'record.history.read.view', 'record.physician.write', 'record.physician.write.view',
    'order.confirm', 'order.confirm.view', 'order.nutrition_request.confirm', 'order.nutrition_request.confirm.view',
  ],
}
const other: Json = { patientId: 'p-2', patientNumber: '12357', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1975-05-05', sex: 'female' }
const p1: Json = {
  ...(patient as unknown as Json), hasActiveIdentityLink: true,
  identityLinks: [{ linkId: 'link-1', reason: '架空の理由', createdAt: '2026-12-01T00:00:00Z', createdBy: me, removal: null, otherPatient: other }],
}
const p2: Json = { ...(patient as unknown as Json), ...other, age: 51 }
const encounter = { encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-11-20', acceptedAt: '2026-11-20T00:55:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: me, visitKind: 'return', status: 'in_examination', statusSequence: 2, everExaminationFinished: false, manualRevertCount: 0, revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null }, openWork: [] }
const labItem = (code: string, name: string): Json => ({ itemNo: 1, releaseId: 'lab-1', code, name, source: 'ZERO架空マスタ', version: '2026.12.1', specimen: 'blood', availability: 'ok' })
const saved = '2026-11-20T01:10:00Z'

export function serve(addenda: Addendum[]) {
  const server = new Server({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { addenda })] })
  const w = world({ visits: [visit(rxPatient, { encounterId: 'e-1', serviceDate: '2026-11-20' })], rxs: [rx(rxPatient, 'rx-done', { encounterId: 'e-1' }), rx(rxPatient, 'rx-1', { encounterId: 'e-1', versions: [], attempts: 1, draft: rxDraft(1, { revision: 1, lines: [line(1, 'ZX0020', '架空脂質薬Z錠 10')] }) })] })
  const lab = { revision: 1, timing: 'next_visit', done: false }
  const nr = { revision: 1, purpose: '前の依頼の目的', done: false }
  /** reason：処方・検査・依頼の一覧の読みに、開く理由を求める（accessReason を付ければ通る）。fail：当てはまる要求は 500（止めた要求も、放したときに断る）。 */
  const asks: { reason: boolean; fail: RegExp | null } = { reason: false, fail: null }
  const gates: { readonly what: RegExp; readonly wait: Promise<void> }[] = []
  /** 保存・確定の照らし：患者・受付・版が違えば、本物と同じく断る。 */
  const refused = (body: Json, revision: number, kind: string): Response | null =>
    body.patientId !== 'p-1' || body.encounterId !== 'e-1' ? problem(409, `${kind}-context-mismatch`) : body.expectedRevision !== revision ? problem(409, 'draft-revision-conflict', { lastDraftedAt: saved }) : null

  const answer = ({ method, url, body }: Call): Reply => {
    const path = url.replace(/\?.*$/, '')
    const mine = w.rxs[1]
    if (path === '/api/prescriptions/rx-1/draft' && mine.draft !== null) {
      const no = refused(body, mine.draft.revision, 'prescription')
      if (no !== null) return no
      mine.draft.revision++
      mine.draft.dispensing = body.dispensing as 'outside' | 'inside'
      const list = listJson(w, 'e-1').myDrafts as RxJson[]
      return json({ revision: mine.draft.revision, lastDraftedAt: saved, normalized: [], review: list[0].review, availability: [{ lineNo: 1, availability: 'ok' }] })
    }
    if (path === '/api/prescriptions/rx-1/finalize') return refused(body, mine.draft?.revision ?? 0, 'prescription') ?? (mine.versions.push({ ...w.rxs[0].versions[0], versionId: 'rx-1-v1' }), (mine.draft = null), json({ prescriptionId: 'rx-1', versionId: 'rx-1-v1', versionNumber: 1, finalizedAt: saved, encounterStatus: 'in_examination', printedSlipAffected: false }))
    if (path === '/api/lab-orders/lab-1/draft') {
      const no = refused(body, lab.revision, 'lab-order')
      if (no !== null) return no
      lab.revision++
      lab.timing = String(body.timing)
      return json({ revision: lab.revision, lastDraftedAt: saved, complete: true, availability: [] })
    }
    if (path === '/api/lab-orders/lab-1/finalize') return refused(body, lab.revision, 'lab-order') ?? ((lab.done = true), json({ labOrderId: 'lab-1', versionId: 'lab-1-v1', finalizedAt: saved, encounterStatus: 'in_examination' }))
    if (path === '/api/nutrition-requests/N/draft') {
      const no = refused(body, nr.revision, 'nutrition-request')
      if (no !== null) return no
      nr.revision++
      nr.purpose = String(body.purpose)
      return json({ nutritionRequestId: 'N', revision: nr.revision, lastDraftedAt: saved, complete: true })
    }
    if (path === '/api/nutrition-requests/N/finalize') return refused(body, nr.revision, 'nutrition-request') ?? ((nr.done = true), json({ versionId: 'N-v1', finalizedAt: saved }))
    if (method !== 'GET') return undefined
    const own = { encounterId: 'e-1', patientId: 'p-1' }
    if (asks.reason && !url.includes('accessReason=') && /^\/api\/encounters\/e-1\/(prescriptions|lab-orders|nutrition-requests)$/.test(path)) return problem(403, 'access-reason-required')
    switch (path) {
      case '/api/patients/correction-reviews/count':
      case '/api/prescriptions/open-corrections/count':
        return json({ count: 0 })
      case '/api/system/status':
        return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      case '/api/lab-sets':
        return json({ sets: [] })
      case '/api/order-masters/lab-tests':
        return json({ items: [] })
      case '/api/order-masters/usages':
        return json({ items: [{ releaseId: 'u-1', source: 'ZERO架空マスタ', version: '2026.12.1', code: 'ZU0102', name: '1日2回 朝夕食後', timings: ['morning', 'evening'], timesPerDay: 2, durationKind: 'days' }] })
      case '/api/encounters':
        return json({
          serviceDate: '2026-11-20', serverNow: '2026-11-20T01:42:00Z',
          items: [{
            ...encounter, patientNumber: p1.patientNumber, name: p1.name, nameKana: p1.nameKana, birthDate: p1.birthDate, sex: p1.sex, age: 46, hasSameKana: false, hasActiveIdentityLink: true,
            billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
          }],
        })
      case '/api/encounters/e-1':
        return json(encounter)
      case '/api/encounters/e-1/diseases':
        return json({ ...own, current: [] })
      case '/api/encounters/e-1/prescriptions':
        return json(listJson(w, 'e-1'))
      case '/api/encounters/e-1/lab-orders':
        return json({
          ...own, cancelled: [], otherDrafts: [], due: [],
          finalized: [{ labOrderId: 'lab-0', versionId: 'lab-0-v1', author: me, finalizedAt: saved, progress: 'Ordered', authoredByMe: true, timing: 'same_day', scheduledOn: null, destination: 'outside', items: [labItem('ZL0002', '架空の検査B')] }],
          myDrafts: lab.done ? [] : [{ labOrderId: 'lab-1', versionNumber: 1, revision: lab.revision, lastDraftedAt: saved, timing: lab.timing, scheduledOn: null, destination: 'outside', complete: true, items: [labItem('ZL0001', '架空の検査A')] }],
        })
      case '/api/encounters/e-1/nutrition-requests':
        return json({
          ...own, serverNow: '2026-11-20T01:42:00Z', cancelled: [], otherDrafts: [], earlierOpen: [], earlierOpenTruncated: false,
          finalized: [{ nutritionRequestId: 'N0', versionId: 'N0-v1', requestedBy: me, finalizedAt: saved, purpose: '確定した依頼の目的', requestedGuidance: '', cautions: '', acceptance: null, authoredByMe: true, records: { openDraftCount: 0, finalized: [] } }],
          myDrafts: nr.done ? [] : [{ nutritionRequestId: 'N', versionNumber: 1, revision: nr.revision, lastDraftedAt: saved, purpose: nr.purpose, requestedGuidance: '', cautions: '' }],
        })
    }
    if (path === '/api/patients/p-1') return json(p1)
    if (path === '/api/patients/p-2') return json(p2)
    return undefined
  }
  server.intercept = async (c) => {
    const at = gates.findIndex((g) => g.what.test(`${c.method} ${c.url}`))
    if (at >= 0) await gates.splice(at, 1)[0].wait
    return asks.fail?.test(`${c.method} ${c.url}`) === true ? json({ status: 500 }, 500) : answer(c)
  }
  /** 当てはまる次の要求を1つ止める。返した関数で放す。 */
  const hold = (what: RegExp) => {
    let open: () => void = () => undefined
    gates.push({ what, wait: new Promise<void>((resolve) => (open = resolve)) })
    return async () => {
      open()
      await settle()
    }
  }
  return { server, hold, asks, onLogout: vi.fn(async () => undefined) }
}
export type Desk = ReturnType<typeof serve>

// ---- 画面の中を探す ----

export const nav = (name: string) => button(screen.getByRole('navigation', { name: '業務の行き先' }), name)
export const goList = () => press(nav('受付一覧'))
export const logoutButton = () => screen.getByRole<HTMLButtonElement>('button', { name: 'ログアウト' })
export const logout = () => press(logoutButton())
export const banner = () => screen.getByRole('region', { name: '開いている患者' })
export const openOther = () => press(button(banner(), '患者ID 0012357'))
export const orders = () => screen.getByRole('region', { name: '今回の指示' })
export const pane = () => within(orders()).getByRole('tabpanel')
export const openTab = (name: RegExp) => press(within(orders()).getByRole<HTMLButtonElement>('tab', { name }))
const change = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } })

export async function open(addenda: Addendum[] = [newDraft('a-1', { objective: '前の所見' })]): Promise<Desk> {
  const s = serve(addenda)
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={s.onLogout} />)
  await goList()
  ;(await screen.findByRole('row', { name: /架空　太郎/ })).click()
  await press(button(await screen.findByRole('region', { name: '選んだ行の操作' }), '診察画面を開く'))
  await waitFor(() => expect(draftCard('a-1')).not.toBeNull())
  await within(orders()).findByRole('tab', { name: /^依頼（下書き 1・確定 1）/ })
  await within(orders()).findByRole('tab', { name: /^検査（下書き 1・確定 1）/ })
  await within(orders()).findByRole('tab', { name: /^処方（下書き 1・確定 1）/ })
  return s
}

export type Order = {
  readonly name: '処方' | '検査の指示' | '栄養指導の依頼'
  readonly tab: RegExp
  readonly title: string
  readonly save: RegExp
  readonly list: RegExp
  readonly finalize: string
  readonly write: () => void
  readonly value: () => string
  /** 書いた後の欄の値と、確定の窓に出る中身。 */
  readonly after: string
  readonly shows: string
  /** 待つ間にも押せる、同じ面のほかの窓（確定したものの取消）。 */
  readonly cancelTitle: string
}
const dispensing = () => within(pane()).getByRole<HTMLSelectElement>('combobox', { name: '院外・院内' })
const sameDay = () => within(pane()).getByRole<HTMLInputElement>('radio', { name: /^当日/ })
const purpose = () => within(pane()).getByLabelText<HTMLTextAreaElement>(/依頼の目的/)
export const kinds: Record<'rx' | 'lab' | 'nr', Order> = {
  rx: { name: '処方', tab: /^処方/, title: '処方を確定する', save: /^PUT \/api\/prescriptions\/rx-1\/draft$/, list: /^GET \/api\/encounters\/e-1\/prescriptions/, finalize: '/api/prescriptions/rx-1/finalize', write: () => change(dispensing(), 'inside'), value: () => dispensing().value, after: 'inside', shows: '院内', cancelTitle: '処方を取消にする' },
  lab: { name: '検査の指示', tab: /^検査/, title: '検査の指示を確定する', save: /^PUT \/api\/lab-orders\/lab-1\/draft$/, list: /^GET \/api\/encounters\/e-1\/lab-orders/, finalize: '/api/lab-orders/lab-1/finalize', write: () => fireEvent.click(sameDay()), value: () => String(sameDay().checked), after: 'true', shows: '当日', cancelTitle: '検査の指示を取消にする' },
  nr: { name: '栄養指導の依頼', tab: /^依頼/, title: '栄養指導の依頼を確定する', save: /^PUT \/api\/nutrition-requests\/N\/draft$/, list: /^GET \/api\/encounters\/e-1\/nutrition-requests/, finalize: '/api/nutrition-requests/N/finalize', write: () => change(purpose(), '書き足した依頼の目的'), value: () => purpose().value, after: '書き足した依頼の目的', shows: '書き足した依頼の目的', cancelTitle: '栄養指導の依頼を取消にする' },
}
export const all = Object.values(kinds)
export const confirmTitles = [...all.map((o) => o.title), '追記を確定する', '記録を確定する']
export const toConfirm = () => button(pane(), '内容を確かめて確定する')

/** 確定の窓が一度も出ず、窓が重ならず、何も確定していない。 */
export function expectNeverConfirmed(server: Server) {
  expectNeverShown(confirmTitles)
  expectNeverStacked()
  expect(server.posts(/\/finalize$/)).toEqual([])
}

/** 指示を書き、［内容を確かめて確定する］を押して、確定へ進む保存（save）か、保存の後の読み直し（list）を待たせる。 */
export async function waiting(o: Order, stage: 'save' | 'list', addendumInput: boolean) {
  const s = await open()
  if (addendumInput) type(field('a-1', 'O'), written)
  await openTab(o.tab)
  o.write()
  await settle()
  const reads = s.server.calls.filter((c) => o.list.test(`${c.method} ${c.url}`)).length
  const release = s.hold(stage === 'save' ? o.save : o.list)
  await press(toConfirm())
  expect(s.server.posts(/\/draft$/).map((c) => `${c.method} ${c.url}`)).toEqual([expect.stringMatching(o.save)])
  if (stage === 'list') expect(s.server.calls.filter((c) => o.list.test(`${c.method} ${c.url}`)).length).toBe(reads + 1)
  noDialog()
  return { ...s, release }
}
/** もう一度押すと、書いた内容の窓が1つだけ開き、その患者・受付・保存した版で1回だけ確定する（行き止まりにしない）。 */
export async function confirmAgain(o: Order, server: Server) {
  expect(o.value()).toBe(o.after)
  await press(toConfirm())
  const d = expectOnly(o.title)
  expect(d.textContent).toContain(o.shows)
  expect(d.textContent).toContain('架空　太郎')
  await press(button(d, '確定する'))
  expect(server.posts(/\/finalize$/).map((c) => [c.url, c.body.patientId, c.body.encounterId, c.body.expectedRevision])).toEqual([[o.finalize, 'p-1', 'e-1', 2]])
  expectNeverStacked()
}

/** 画面H（過去の記録）を Workspace ごと開く。 */
export async function openHistory(addenda: Addendum[]): Promise<Desk> {
  const s = serve(addenda)
  render(<Workspace session={session} patient={{ patientId: patient.patientId, accessReason: null }} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={s.onLogout} />)
  await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
  await press(nav('過去の記録'))
  await waitFor(() => expect(draftCard('a-1')).not.toBeNull())
  await settle()
  return s
}

if (expect.getState().testPath?.endsWith('confirmOverlapKit.test.tsx') === true)
  describe('#1322 の試験の部品', () => {
    it('偽のサーバーは、患者・受付・版の違う保存と確定を断り、断ったときは何も変えない', async () => {
      serve([newDraft('a-1', {})])
      const send = async (url: string, method: string, body: Json) => {
        const r = await fetch(url, { method, body: JSON.stringify(body) })
        return [r.status, String(((await r.json()) as Json).type ?? '').replace('urn:zero:problem:', '')]
      }
      const own = { patientId: 'p-1', encounterId: 'e-1', expectedRevision: 1 }
      const urls: [string, string][] = [['/api/prescriptions/rx-1', 'prescription'], ['/api/lab-orders/lab-1', 'lab-order'], ['/api/nutrition-requests/N', 'nutrition-request']]
      for (const [url, kind] of urls) {
        expect(await send(`${url}/draft`, 'PUT', { ...own, patientId: 'p-2' })).toEqual([409, `${kind}-context-mismatch`])
        expect(await send(`${url}/draft`, 'PUT', { ...own, encounterId: 'e-2' })).toEqual([409, `${kind}-context-mismatch`])
        expect(await send(`${url}/finalize`, 'POST', { ...own, expectedRevision: 2 })).toEqual([409, 'draft-revision-conflict'])
        expect((await send(`${url}/draft`, 'PUT', own))[0]).toBe(200)
        expect((await send(`${url}/draft`, 'PUT', own))[0]).toBe(409)
        expect((await send(`${url}/finalize`, 'POST', { ...own, expectedRevision: 2 }))[0]).toBe(200)
      }
      vi.unstubAllGlobals()
      cleanup()
    })
  })
