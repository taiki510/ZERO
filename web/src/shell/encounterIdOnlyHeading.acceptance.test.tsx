// #821 (3)（リスクA）の受入テスト（実装前。テスト担当）：受付IDだけで開く口（行の受付時刻を持ち回れない口）の見出し。
// 画面の設計（#821 の【画面の設計】4節の「受付IDだけで開く口」）：見出しに患者ID・氏名・受付・受付の状態が出ることを項目ごとに見る。
// 口は2つ：処方の訂正の下書きの一覧から開く診察画面と、会計連携の［その受付の会計連携を開く］（Workspace.tsx の encounterTime。PR #779 の動作確認）。
// 今の画面でも通る（回帰の守り）。見た目は決めず、文だけを照らす。架空の患者・架空の値だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import {
  draft, encounterJson, isEncounter, json, line, nav, NOW, numberOf, p1, p1b, patientBand, problem, rx, serve, settle, show, squeeze, textOf, ver, visit, world, YESTERDAY, type Json, type Status, type World,
} from '../prescriptions/correctionKit.test'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

const LIST = /^処方の訂正の下書き/
const LOADING = '受付（読み込んでいます）'
const FAILED = '受付（時刻を読み込めませんでした）'

/** 同じ氏名・同じ読みの P1（10:55 受付）と P1'（11:20 受付）に、訂正の下書きがある。 */
function twoDrafts(over: { status?: Status; yesterday?: boolean } = {}): World {
  return world({
    visits: [visit(p1, { acceptedAt: '01:55', status: over.status ?? 'in_examination', ...(over.yesterday === true ? { serviceDate: YESTERDAY } : {}) }), visit(p1b, { acceptedAt: '02:20', status: 'awaiting_billing' })],
    rxs: [rx(p1, undefined, { draft: draft(2) }), rx(p1b, undefined, { draft: draft(2), versions: [ver('rx-p-2', 1, { lines: [line(1, 'ZX0020', '架空脂質薬Z錠 10')] })] })],
  })
}
/** 訂正の下書きの一覧の、P1 の行から診察画面を開く（受付IDだけを渡す口）。 */
async function openByDraftList() {
  show()
  fireEvent.click(await within(nav()).findByRole('button', { name: LIST }))
  await screen.findByRole('heading', { name: LIST })
  await waitFor(() => expect(screen.getAllByRole('row').some((r) => textOf(r).includes(numberOf(p1)))).toBe(true))
  fireEvent.click(screen.getAllByRole('row').find((r) => textOf(r).includes(numberOf(p1)))!)
  fireEvent.click(await screen.findByRole('button', { name: '診察画面を開く' }))
  await waitFor(() => expect(textOf(patientBand())).toContain(numberOf(p1)))
}
/** 診察画面の見出しの行。 */
const examHead = () => {
  const heading = screen.getByRole('heading', { name: /^診察\s*対象/ })
  return textOf(heading.closest('header') ?? heading)
}

describe('#821 受入条件（受付IDだけで開く口）・HZ-113：処方の訂正の下書きの一覧から開いた診察画面の見出し', () => {
  it.each<[string, Status, boolean, string, string]>([
    ['今日の受付（診察中）', 'in_examination', false, '本日 10:55', '本日 10:55 受付'],
    ['今日の受付（診察終了）', 'examination_finished', false, '本日 10:55', '本日 10:55 受付'],
    ['前の日の受付（会計待ち）', 'awaiting_billing', true, '2026/12/22 10:55', '2026/12/22（本日ではありません）10:55 受付'],
  ])('%s：見出しの行に患者ID・氏名・受付の時刻・受付の状態が出て、左の列の見出しにも同じ受付の時刻が出る。同じ読みの別の患者のものは出ない', async (_, status, yesterday, time, accepted) => {
    serve(twoDrafts({ status, yesterday }))
    await openByDraftList()
    const label = { in_examination: '診察中', examination_finished: '診察終了', awaiting_billing: '会計待ち' }[status as 'in_examination']
    await waitFor(() => expect(examHead()).toContain('受付の状態'))
    expect(examHead(), '患者ID').toContain(squeeze(`患者ID ${numberOf(p1)}`))
    expect(examHead(), '氏名').toContain(squeeze(p1.name))
    expect(examHead(), '受付の時刻').toContain(squeeze(accepted))
    expect(examHead(), '受付の状態').toContain(squeeze(`受付の状態：${label}`))
    await waitFor(() => expect(textOf(nav())).toContain(squeeze(`${time} の受付`)))
    // 前の日の受付を「本日」と書かない
    if (yesterday) expect(examHead()).not.toContain('本日10:55')
    expect(examHead()).not.toContain(numberOf(p1b))
    expect(textOf(nav())).not.toContain('11:20')
  })

  it('受付を読んでいる間：左の列は「受付（読み込んでいます）」で、時刻を推し量って出さない。読めたら時刻に替わる', async () => {
    const w = twoDrafts()
    let release: () => void = () => undefined
    const gate = new Promise<void>((r) => (release = r))
    for (let i = 0; i < 6; i++) w.hooks.push({ when: isEncounter(p1), reply: (go) => gate.then(go) })
    serve(w)
    await openByDraftList()
    await waitFor(() => expect(textOf(nav())).toContain(squeeze(LOADING)))
    expect(textOf(nav())).not.toContain('10:55')
    release()
    await waitFor(() => expect(textOf(nav())).toContain(squeeze('本日 10:55 の受付')))
    expect(textOf(nav())).not.toContain(squeeze(LOADING))
  })

  it.each<[string, () => Response | Promise<Response>]>([
    ['500', () => problem(500, 'internal-error')],
    ['応答がない', () => Promise.reject(new TypeError('network'))],
    // 受付の応答が、別の患者（P1'）のもの
    ['別の患者の受付の応答', () => json({ ...encounterJson(visit(p1b, { acceptedAt: '02:20', status: 'awaiting_billing' })), encounterId: 'e-p-1' })],
  ])('受付を読めない（%s）：左の列は「受付（時刻を読み込めませんでした）」。開いている患者IDと氏名は出たままで、別の患者の時刻・状態は出ない', async (_, reply) => {
    const w = twoDrafts()
    for (let i = 0; i < 12; i++) w.hooks.push({ when: isEncounter(p1), reply })
    serve(w)
    await openByDraftList()
    await waitFor(() => expect(textOf(nav())).toContain(squeeze(FAILED)))
    await settle()
    const head = screen.queryByRole('heading', { name: /^診察\s*対象/ })
    expect(textOf(head ?? patientBand())).toContain(numberOf(p1))
    expect(textOf(patientBand())).toContain(squeeze(p1.name))
    const main = screen.getByRole('main')
    for (const other of ['11:20', '会計待ち', numberOf(p1b)]) {
      expect(textOf(nav()), other).not.toContain(other)
      expect(textOf(main), other).not.toContain(other)
    }
  })
})

// ---- 会計連携の［その受付の会計連携を開く］ ----

const staff = { staffId: 'c-1', displayName: '架空 医事' }
const clerk: Session = { userId: 'dev-clerk', displayName: staff.displayName, roles: ['clerk'], permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view', 'billing.operate'], idleTimeoutSeconds: 600, environment: null }

/** 同じ患者の、同じ日・同じ診療科の2つの受付（10:55 と 11:20）。1つ目の送信は 409 で断られ、2つ目が既に送られている。 */
function serveBilling(second: () => Response | Promise<Response>) {
  const visits: Record<string, Json> = {
    'e-1': { ...encounterJson(visit(p1, { acceptedAt: '01:55', status: 'awaiting_billing' })), encounterId: 'e-1' },
    'e-2': { ...encounterJson(visit(p1, { acceptedAt: '02:20', status: 'settled' })), encounterId: 'e-2' },
  }
  const state = (id: string): Json => ({
    status: id === 'e-2' ? 'accepted' : 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: id === 'e-2', unknownCause: null,
    submissionId: null, lastAttempt: null, externalVisitRef: null, serverNow: NOW.toISOString(), changedAfterSubmission: null, receiptVisitCancellation: null, visitCancellation: null,
  })
  let jumped = false
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const path = new URL(String(input), 'http://localhost').pathname
      if ((init?.method ?? 'GET') === 'POST') {
        if (!path.startsWith('/api/encounters/e-1/billing-submissions')) return problem(404, 'not-found')
        jumped = true
        return problem(409, 'same-day-visit-already-submitted', { encounterId: 'e-2' })
      }
      if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (path === '/api/encounters')
        return json({
          serviceDate: '2026-12-23', serverNow: NOW.toISOString(),
          items: Object.entries(visits).map(([id, v]) => ({ ...v, ...p1, hasActiveIdentityLink: false, billing: state(id) })),
        })
      if (path === '/api/patients/p-1/receipt-system-link') return json({ externalPatientNumber: 'RS0001', linkedAt: '2026-12-01T00:00:00Z', linkedBy: staff, verification: 'not_verified' })
      if (path === '/api/patients/p-1')
        return json({
          ...p1, hasActiveIdentityLink: false, demographicsVersion: { versionId: 'dv-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff }, postalCode: null, address: null, phone: null,
          registeredAt: '2026-12-01T00:00:00Z', registeredBy: staff, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
        })
      const one = /^\/api\/encounters\/(e-[12])(\/.+)?$/.exec(path)
      if (one === null) return problem(404, 'not-found')
      if (one[2] === undefined) return one[1] === 'e-2' && jumped ? second() : json(visits[one[1]!])
      if (one[2] === '/billing-submissions') return json({ correctionContentsVersion: 'ccv-1', state: state(one[1]!), attempts: [], mode: 'submission', visitLink: null, medicalData: null, medicalDataDeletion: null })
      return problem(404, 'not-found')
    }),
  )
  return json(visits['e-2'])
}
async function openBilling() {
  render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
  const row = await waitFor(() => {
    const found = screen.getAllByRole('row').find((r) => textOf(r).includes('10:55'))
    expect(found).toBeDefined()
    return found!
  })
  fireEvent.click(row)
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '会計連携を開く' }))
  const enabled = (name: string, root: HTMLElement = document.body) =>
    waitFor(() => {
      const b = within(root).getByRole('button', { name })
      expect(b).toHaveProperty('disabled', false)
      return b
    })
  fireEvent.click(await enabled('送信の内容を確かめる…'))
  fireEvent.click(await enabled('送信する', await screen.findByRole('dialog')))
  return () => enabled('その受付の会計連携を開く').then((b) => fireEvent.click(b))
}
const billingHead = () => textOf(screen.getByRole('heading', { name: /^会計連携\s*対象/ }).closest('header')!)

describe('#821 受入条件（受付IDだけで開く口）・HZ-113：会計連携の［その受付の会計連携を開く］で移った受付の見出し', () => {
  it('見出しに患者ID・氏名・移った先の受付の時刻・受付の状態が出て、左の列の見出しも移った先の受付の時刻になる。前の受付の時刻・状態は残らない', async () => {
    let answer: Response | null = null
    answer = serveBilling(() => answer!.clone())
    const jump = await openBilling()
    expect(billingHead()).toContain('10:55')
    expect(textOf(nav())).toContain(squeeze('本日 10:55 の受付'))
    await jump()
    await waitFor(() => expect(billingHead()).toContain('11:20'))
    expect(billingHead(), '患者ID').toContain(squeeze(`患者ID ${numberOf(p1)}`))
    expect(billingHead(), '氏名').toContain(squeeze(p1.name))
    expect(billingHead(), '受付の状態').toContain(squeeze('受付の状態：会計済み'))
    await waitFor(() => expect(textOf(nav())).toContain(squeeze('本日 11:20 の受付')))
    for (const before of ['10:55', '会計待ち']) {
      expect(billingHead(), before).not.toContain(before)
      expect(textOf(nav()), before).not.toContain(before)
    }
  })

  it('移った先の受付を読めない（500）：前の受付の時刻を出し続けず、左の列は「受付（時刻を読み込めませんでした）」', async () => {
    let failing = false
    let answer: Response | null = null
    answer = serveBilling(() => (failing ? problem(500, 'internal-error') : answer!.clone()))
    const jump = await openBilling()
    await screen.findByRole('button', { name: 'その受付の会計連携を開く' })
    failing = true
    await jump()
    await waitFor(() => expect(textOf(nav())).toContain(squeeze(FAILED)))
    expect(textOf(nav())).not.toContain('10:55')
    expect(textOf(screen.getByRole('main'))).not.toContain('10:55')
    expect(textOf(patientBand())).toContain(numberOf(p1))
  })
})
