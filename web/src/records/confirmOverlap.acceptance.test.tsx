// #1296（リスクA）の受入テスト（実装前。テスト担当）：確定へ進む保存を待つ間に、ほかの窓が開いた・患者や画面を移ったら、確定の窓を開かない（ui-guidelines.md UI-5-11）。
// 直す前の動き：保存の応答が返ると、ほかの窓が出ていても確定の窓を開く。2つの窓が重なり、フォーカスが後ろの確定の窓へ移りうる。
// 確かめるのは「確定の窓が一度も出ない」こと（描き直しの1回だけ出て消えるのも、2度押しの2回目が当たるので認めない）。窓の現れは MutationObserver で数える。
// どう防ぐか（確定へ進むのをやめる・窓の有無を見る）は決めない。設計メモにないこと（待つ間に開いた窓を、保存が終わる前に閉じたときに確定の窓を開くか）は確かめない。
// Workspace ごと開く（離れる前の確かめは Workspace が出す）。偽のサーバーと探し方は addendumTestkit.test.tsx。架空の患者だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import {
  addendum, button, correcting, dialog, draftCard, field, json, me, must, newDraft, noDialog, original, patient, press, Server, settle, soap, type, type Addendum, type Call, type Json, type Reply, type Soap,
} from './addendumTestkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const leaveTitle = '画面を移る前に確かめてください'
const logoutTitle = 'ログアウトする前に確かめてください'
const stay = 'この画面に残る'
/** 確定の窓の見出し（元の記録・その訂正・追記・追記の訂正）。 */
const confirmTitles = ['記録を確定する', '訂正を確定する', '追記を確定する', '追記の訂正を確定する']

// ---- 出た窓を全部数える（すぐ消えた窓も含む） ----

let shown: string[] = []
let most = 0
let observer: MutationObserver | null = null
const titleOf = (d: Element) => d.querySelector('h2')?.textContent ?? ''
beforeEach(() => {
  shown = []
  most = 0
  observer = new MutationObserver((records) => {
    for (const r of records)
      for (const n of r.addedNodes) if (n instanceof Element) for (const d of n.matches('[role="dialog"]') ? [n] : n.querySelectorAll('[role="dialog"]')) shown.push(titleOf(d))
    most = Math.max(most, document.querySelectorAll('[role="dialog"]').length)
  })
  observer.observe(document.body, { childList: true, subtree: true })
})
afterEach(() => {
  observer?.disconnect()
  cleanup()
  vi.unstubAllGlobals()
})

/** 確定の窓が一度も出ず、窓が重ならず、何も確定していない。 */
function expectNeverConfirmed(server: Server) {
  expect(shown.filter((t) => confirmTitles.includes(t)), `出た窓：${shown.join(' → ')}`).toEqual([])
  expect(most, '同時に出た窓の数').toBeLessThanOrEqual(1)
  expect(server.posts(/\/finalize$/)).toEqual([])
}
/** 手前の窓だけが出ていて、フォーカスもその中にある。 */
function expectOnly(title: string | RegExp): HTMLElement {
  const all = screen.getAllByRole('dialog')
  expect(all.map(titleOf)).toEqual([expect.stringMatching(title)])
  expect(all[0].contains(document.activeElement), 'フォーカスが、出ている窓の中にない').toBe(true)
  return all[0]
}

// ---- 場面：患者 p-1（p-2 と「同一人物の疑い」で結び付く）の受付 e-1 に、確定した記録 r-1 と、その追記の下書き、書いている記録 r-9 ----

const session: Session = {
  userId: 'dev-doctor', displayName: '架空 一郎', roles: ['physician'], idleTimeoutSeconds: 600, environment: null,
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.history.read', 'record.history.read.view', 'record.physician.write', 'record.physician.write.view'],
}
const p1: Json = {
  ...(patient as unknown as Json), hasActiveIdentityLink: true,
  identityLinks: [{
    linkId: 'link-1', reason: '架空の理由', createdAt: '2026-12-01T00:00:00Z', createdBy: me, removal: null,
    otherPatient: { patientId: 'p-2', patientNumber: '12357', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1975-05-05', sex: 'female' },
  }],
}
const p2 = { ...(patient as unknown as Json), patientId: 'p-2', patientNumber: '12357', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1975-05-05', age: 51, sex: 'female' }
const encounter = { encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-11-20', acceptedAt: '2026-11-20T00:55:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: me, visitKind: 'return', status: 'in_examination', statusSequence: 2, everExaminationFinished: false, manualRevertCount: 0, revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null }, openWork: [] }

type RecordKind = '下書き' | '訂正の下書き'
type Main = { readonly recordId: string; readonly versionNumber: number; revision: number; soap: Soap; reason: string | null }

/** 次の要求を1つ止める。返した関数で放す。 */
type Hold = (what: RegExp) => () => Promise<void>

function serve(addenda: Addendum[], kind: RecordKind | null): { server: Server; hold: Hold; main: Main | null; onLogout: () => Promise<void> } {
  const server = new Server({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { addenda })] })
  const main: Main | null = kind === null ? null : { recordId: kind === '下書き' ? 'r-9' : 'r-1', versionNumber: kind === '下書き' ? 1 : 2, revision: 1, soap: soap({ subjective: '前の訴え' }), reason: kind === '下書き' ? null : '架空の理由' }
  const gates: { readonly what: RegExp; readonly wait: Promise<void> }[] = []
  const answer = ({ method, url, body }: Call): Reply => {
    if (main !== null && method === 'PUT' && url === `/api/records/${main.recordId}/draft`) {
      if (body.patientId !== 'p-1' || body.encounterId !== 'e-1' || body.expectedRevision !== main.revision) return json({ type: 'urn:zero:problem:draft-revision-conflict', status: 409 }, 409)
      main.revision++
      main.soap = soap({ subjective: String(body.subjective), objective: String(body.objective), assessment: String(body.assessment), plan: String(body.plan) })
      return json({ revision: main.revision, lastDraftedAt: '2026-11-20T01:10:00Z', clinicalAtOutsideServiceDate: false, quotations: [] })
    }
    if (main !== null && url === `/api/records/${main.recordId}/finalize`)
      return json({ recordId: main.recordId, versionId: `${main.recordId}-v${main.versionNumber}`, versionNumber: main.versionNumber, finalizedAt: '2026-11-20T01:12:00Z', encounterStatus: 'examination_finished' })
    if (method !== 'GET') return undefined
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/encounters')
      return json({
        serviceDate: '2026-11-20', serverNow: '2026-11-20T01:42:00Z',
        items: [{
          ...encounter, patientNumber: p1.patientNumber, name: p1.name, nameKana: p1.nameKana, birthDate: p1.birthDate, sex: p1.sex, age: 46, hasSameKana: false, hasActiveIdentityLink: true,
          billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
        }],
      })
    if (url === '/api/encounters/e-1') return json(encounter)
    if (url === '/api/encounters/e-1/records' && main !== null) {
      const list = server['encounter']('e-1')
      const mine = {
        recordId: main.recordId, versionNumber: main.versionNumber, attemptNumber: 1, revision: main.revision, clinicalAt: '2026-11-20T00:55:00Z', clinicalAtOutsideServiceDate: false, lastDraftedAt: '2026-11-20T01:00:00Z',
        ...main.soap, quotations: [], baseVersionId: main.versionNumber > 1 ? 'r-1-v1' : null, correctionReason: main.reason, rewriteOf: null,
      }
      return json({ ...list, myDrafts: [mine, ...(list.myDrafts as Json[])] })
    }
    if (url === '/api/encounters/e-1/diseases') return json({ encounterId: 'e-1', patientId: 'p-1', current: [] })
    if (/^\/api\/patients\/p-1(\?|$)/.test(url)) return json(p1)
    if (/^\/api\/patients\/p-2(\?|$)/.test(url)) return json(p2)
    return undefined
  }
  server.intercept = async (c) => {
    const at = gates.findIndex((g) => g.what.test(`${c.method} ${c.url}`))
    if (at >= 0) await gates.splice(at, 1)[0].wait
    return answer(c)
  }
  const hold: Hold = (what) => {
    let open: () => void = () => undefined
    gates.push({ what, wait: new Promise<void>((resolve) => (open = resolve)) })
    return async () => {
      open()
      await settle()
    }
  }
  return { server, hold, main, onLogout: vi.fn(async () => undefined) }
}

const nav = (name: string) => button(screen.getByRole('navigation', { name: '業務の行き先' }), name)
const goList = () => press(nav('受付一覧'))
const logout = () => press(screen.getByRole<HTMLButtonElement>('button', { name: 'ログアウト' }))
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const openOther = () => press(button(banner(), '患者ID 0012357'))

/** 画面H（過去の記録）を Workspace ごと開く。 */
async function openHistory(addenda: Addendum[]) {
  const s = serve(addenda, null)
  render(<Workspace session={session} patient={{ patientId: patient.patientId, accessReason: null }} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={s.onLogout} />)
  await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
  await press(nav('過去の記録'))
  await screen.findByRole('list', { name: /診療の日時の新しい順/ })
  await settle()
  return s
}
/** 画面X（診察画面）を、受付一覧から Workspace ごと開く。 */
async function openExam(addenda: Addendum[], kind: RecordKind | null) {
  const s = serve(addenda, kind)
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={s.onLogout} />)
  await goList()
  ;(await screen.findByRole('row', { name: /架空　太郎/ })).click()
  await press(button(await screen.findByRole('region', { name: '選んだ行の操作' }), '診察画面を開く'))
  await waitFor(() => expect(draftCard('a-1')).not.toBeNull())
  if (kind !== null) await waitFor(() => expect(box().value).toBe('前の訴え'))
  await settle()
  return s
}
const box = () => must(document.getElementById('soap-subjective') as HTMLTextAreaElement | null, 'S の欄')
const card = (id = 'a-1') => must(draftCard(id), `追記 ${id} の下書き`)

// ---- 追記の確定（AddendumDraftEditor）。画面H と画面X ----

type AddendumKind = { readonly name: string; readonly make: () => Addendum; readonly press: string; readonly title: string }
const addendumKinds: AddendumKind[] = [
  { name: '新しい追記', make: () => newDraft('a-1', { objective: '前の所見' }), press: '確定へ進む', title: '追記を確定する' },
  { name: '追記の訂正', make: () => correcting(addendum('a-1', { objective: '前の所見' }), { reason: '架空の理由' }), press: '内容を確かめて訂正を確定する', title: '追記の訂正を確定する' },
]
const places = [
  ['画面H', openHistory],
  ['画面X', (a: Addendum[]) => openExam(a, null)],
] as const
const leaves = [
  ['別の画面へ移る', goList, leaveTitle],
  ['別の患者を開く', openOther, leaveTitle],
  ['ログアウトする', logout, logoutTitle],
] as const
const written = '電話の内容を書き足した所見'

describe.each(places)('#1296 %s の追記の確定：保存を待つ間に、離れる前の確かめが出た（UI-5-11）', (_place, open) => {
  const cases = addendumKinds.flatMap((kind) => leaves.map(([how, leave, title]) => ({ name: `${kind.name}・${how}`, kind, leave, title })))

  it.each(cases)('$name：保存が終わっても確定の窓を開かず、離れる前の確かめだけが出たまま。残ると欄を書けて、もう一度押せば、保存した内容の窓が開いて確定できる', async ({ kind, leave, title }) => {
    const { server, hold, onLogout } = await open([kind.make()])
    type(field('a-1', 'O'), written)
    await settle()
    const release = hold(/^PUT \/api\/records\/a-1\/draft$/)
    await press(button(card(), kind.press))
    expect(server.posts(/\/a-1\/draft$/)).toHaveLength(1)
    await leave()
    await dialog(title)
    await release()
    const d = expectOnly(title)
    expectNeverConfirmed(server)
    await press(button(d, stay))
    noDialog() // 後から開き直さない（職員がもう一度押す）
    expectNeverConfirmed(server)
    expect(onLogout).not.toHaveBeenCalled()
    expect(banner().textContent).toContain('架空　太郎')
    // 行き止まりにしない
    expect(field('a-1', 'O').value).toBe(written)
    expect(field('a-1', 'O').readOnly).toBe(false)
    await press(button(card(), kind.press))
    const c = await dialog(kind.title)
    expect(c.textContent).toContain(written)
    await press(button(c, kind.title === '追記を確定する' ? '確定する' : '訂正を確定する'))
    expect(server.posts(/\/finalize$/).map((x) => [x.url, x.body.patientId, x.body.encounterId, x.body.expectedRevision])).toEqual([['/api/records/a-1/finalize', 'p-1', 'e-1', 2]])
  })

  it('離れる前の確かめで［入力を捨てて移る］を押し、別の患者の画面に替わった後に保存が終わった：前の患者の確定の窓を開かない', async () => {
    const { server, hold } = await open([addendumKinds[0].make()])
    type(field('a-1', 'O'), written)
    await settle()
    const release = hold(/^PUT \/api\/records\/a-1\/draft$/)
    await press(button(card(), addendumKinds[0].press))
    await openOther()
    await press(button(await dialog(leaveTitle), '入力を捨てて移る'))
    await screen.findByRole('heading', { name: /基本情報：架空　花子/ })
    await release()
    noDialog()
    expect(banner().textContent).toContain('架空　花子')
    expectNeverConfirmed(server)
  })

  // 離れる前の確かめは閉じていて、前の患者の画面はまだ残りうる時点。ほかの窓の有無を見るだけの直しは、ここで落ちる
  it.each(addendumKinds)('$name：離れる前の確かめで［入力を捨てて移る］を押し、移った先の患者を読む間に保存が終わった：前の患者の確定の窓を開かない。次の患者の画面に替わった後も開かない', async (kind) => {
    const { server, hold } = await open([kind.make()])
    type(field('a-1', 'O'), written)
    await settle()
    const release = hold(/^PUT \/api\/records\/a-1\/draft$/)
    const releaseOther = hold(/^GET \/api\/patients\/p-2(\?|$)/)
    await press(button(card(), kind.press))
    expect(server.posts(/\/a-1\/draft$/)).toHaveLength(1)
    await openOther()
    await press(button(await dialog(leaveTitle), '入力を捨てて移る'))
    expect(server.calls.some((c) => c.url.startsWith('/api/patients/p-2'))).toBe(true) // 移り始めている
    expect(screen.queryByRole('heading', { name: /基本情報：架空　花子/ })).toBeNull() // まだ読めていない
    noDialog()
    await release()
    noDialog()
    expectNeverConfirmed(server)
    await releaseOther()
    await screen.findByRole('heading', { name: /基本情報：架空　花子/ })
    noDialog()
    expect(banner().textContent).toContain('架空　花子')
    expectNeverConfirmed(server)
  })

  it.each(addendumKinds)('$name：離れる前の確かめで［入力を捨ててログアウトする］を押し、ログアウトの応答を待つ間に保存が終わった：確定の窓を開かない', async (kind) => {
    const { server, hold, onLogout } = await open([kind.make()])
    let loggedOut: () => void = () => undefined
    vi.mocked(onLogout).mockReturnValueOnce(new Promise<void>((resolve) => (loggedOut = resolve)))
    type(field('a-1', 'O'), written)
    await settle()
    const release = hold(/^PUT \/api\/records\/a-1\/draft$/)
    await press(button(card(), kind.press))
    expect(server.posts(/\/a-1\/draft$/)).toHaveLength(1)
    await logout()
    await press(button(await dialog(logoutTitle), '入力を捨ててログアウトする'))
    expect(onLogout).toHaveBeenCalledTimes(1)
    noDialog()
    await release()
    noDialog()
    expectNeverConfirmed(server)
    loggedOut()
    await settle()
    noDialog()
    expectNeverConfirmed(server)
  })

  it('保存を待つ間に、別の追記の破棄の窓を開いた：確定の窓を重ねず、破棄の窓とそのフォーカスを残す', async () => {
    const { server, hold } = await open([addendumKinds[0].make(), correcting(addendum('a-2', { objective: '別の所見' }), { reason: '架空の理由' })])
    type(field('a-1', 'O'), written)
    await settle()
    const release = hold(/^PUT \/api\/records\/a-1\/draft$/)
    await press(button(card(), addendumKinds[0].press))
    await press(button(card('a-2'), '訂正の下書きを破棄する'))
    await dialog(/破棄/)
    await release()
    expectOnly(/破棄/)
    expectNeverConfirmed(server)
    expect(server.posts(/\/discard$/)).toEqual([])
  })
})

// ---- 診察の記録の確定（ExamScreen） ----

const recordKinds = [
  ['下書き', '内容を確かめて確定する', '記録を確定する', '確定する'],
  ['訂正の下書き', '内容を確かめて訂正を確定する', '訂正を確定する', '訂正を確定する'],
] as const

describe.each(recordKinds)('#1296 診察の記録の確定（%s）：保存を待つ間に、ほかの窓・ほかの画面（UI-5-11）', (kind, toConfirm, title, send) => {
  const bar = () => within(screen.getByRole('main')).getByRole<HTMLButtonElement>('button', { name: toConfirm })
  const mainPut = kind === '下書き' ? /^PUT \/api\/records\/r-9\/draft$/ : /^PUT \/api\/records\/r-1\/draft$/
  /** 追記の下書きを1つ持つ画面X を開き、記録の S を書いて、確定へ進む保存を止める。 */
  async function waiting(withInput: boolean) {
    const s = await openExam([newDraft('a-1', { objective: '前の所見' })], kind)
    if (withInput) type(field('a-1', 'O'), written)
    type(box(), '書き足した訴え')
    await settle()
    const release = s.hold(mainPut)
    await press(bar())
    expect(s.server.posts(/\/draft$/)).toHaveLength(1)
    return { ...s, release }
  }

  it.each(leaves.map(([how, leave, t]) => ({ how, leave, t })))(
    '$how（追記の書きかけが残るので、離れる前の確かめが出る）：確定の窓を開かず、離れる前の確かめだけが出る。残ると欄を書けて、もう一度押せば、保存した内容の窓が開いて確定できる',
    async ({ leave, t }) => {
      const { server, release, onLogout } = await waiting(true)
      await leave()
      await release()
      await dialog(t)
      const d = expectOnly(t)
      expectNeverConfirmed(server)
      await press(button(d, stay))
      noDialog()
      expectNeverConfirmed(server)
      expect(onLogout).not.toHaveBeenCalled()
      expect(box().value).toBe('書き足した訴え')
      expect(box().readOnly).toBe(false)
      expect(field('a-1', 'O').value).toBe(written)
      await press(bar())
      const c = await dialog(title)
      expect(c.textContent).toContain('書き足した訴え')
      await press(button(c, send))
      expect(server.posts(/\/finalize$/).map((x) => [x.body.patientId, x.body.encounterId, x.body.expectedRevision])).toEqual([['p-1', 'e-1', 2]])
    },
  )

  it('別の患者を開く（残る入力がないので、保存できたら確かめずに移る）：移った先を読む間も、前の患者の確定の窓を開かない', async () => {
    const { server, hold, release, main } = await waiting(false)
    const releaseOther = hold(/^GET \/api\/patients\/p-2(\?|$)/)
    await openOther()
    await release()
    expect(server.calls.some((c) => c.url.startsWith('/api/patients/p-2'))).toBe(true) // 移り始めている
    expect(main?.soap.subjective).toBe('書き足した訴え') // 離れる前の保存は終わっている
    noDialog()
    expectNeverConfirmed(server)
    await releaseOther()
    await screen.findByRole('heading', { name: /基本情報：架空　花子/ })
    noDialog()
    expectNeverConfirmed(server)
  })

  it('保存を待つ間に［状態を戻す］を押した（こちらも保存を待ってから窓を開く）：窓は1つしか出ない。閉じて、もう一度押せば確定の窓が開く', async () => {
    const { server, release } = await waiting(false)
    await press(button(screen.getByRole('main'), '状態を戻す'))
    await release()
    // どちらの窓を出すかは決めない（UI-5-11 は、先に開いた窓があれば後の窓を開かない、まで）
    const d = screen.getByRole('dialog')
    expect(d.contains(document.activeElement), 'フォーカスが、出ている窓の中にない').toBe(true)
    expect(most, `出た窓：${shown.join(' → ')}`).toBe(1)
    fireEvent.keyDown(document.activeElement ?? d, { key: 'Escape' })
    await settle()
    noDialog()
    expect(box().value).toBe('書き足した訴え')
    expect(box().readOnly).toBe(false)
    await press(bar())
    expect((await dialog(title)).textContent).toContain('書き足した訴え')
    expect(most).toBe(1)
    expect(server.posts(/\/(finalize|revert[a-z-]*)$/)).toEqual([])
  })

  it('保存を待つ間に、追記の破棄の窓を開いた：確定の窓を重ねず、破棄の窓とそのフォーカスを残す', async () => {
    const { server, release } = await waiting(false)
    await press(button(card(), '追記の下書きを破棄する'))
    await dialog(/破棄/)
    await release()
    expectOnly(/破棄/)
    expectNeverConfirmed(server)
    expect(server.posts(/\/discard$/)).toEqual([])
  })
})

describe('#1296 診察の記録と追記の両方で確定へ進んだ（UI-5-11。窓を2つ重ねない）', () => {
  it.each([
    ['記録の保存が先に終わる', ['r-9', 'a-1'], '記録を確定する'],
    ['追記の保存が先に終わる', ['a-1', 'r-9'], '追記を確定する'],
  ] as const)('%s：先に開いた確定の窓だけが出たままで、後の保存が終わっても2つ目を重ねない', async (_, order, first) => {
    const { server, hold } = await openExam([newDraft('a-1', { objective: '前の所見' })], '下書き')
    type(field('a-1', 'O'), written)
    type(box(), '書き足した訴え')
    await settle()
    const releases = { 'r-9': hold(/^PUT \/api\/records\/r-9\/draft$/), 'a-1': hold(/^PUT \/api\/records\/a-1\/draft$/) }
    await press(button(screen.getByRole('main'), '内容を確かめて確定する'))
    // 2つ目のボタンを止める作りなら、窓は重ならない。止めない作りなら、押したうえで重ならないことを確かめる
    const second = button(card(), '確定へ進む')
    const both = !second.disabled
    if (both) await press(second)
    for (const id of order) await releases[id]()
    expect(most, `出た窓：${shown.join(' → ')}`).toBe(1)
    expectOnly(new RegExp(`^${both ? first : '記録を確定する'}$`))
    expect(server.posts(/\/finalize$/)).toEqual([])
  })
})
