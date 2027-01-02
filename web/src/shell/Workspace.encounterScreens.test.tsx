// 左の行き先の列の「この受付」（experience-design.md 3.3）に、同じ患者の別の受付の画面が混ざらないことを、偽のAPIで確かめる。
// PR #779 の臨床安全の必須1：午前の受付 E1 の診察画面を開いた後に、同じ患者の午後の再受付 E2 の予診を開くと、列の「この受付」の下に
// ［予診］（E2）と［診察］（E1）が並び、［診察］で E1 の診察画面に書けた（HZ-101・HZ-113）。架空の患者だけを使う。
import { cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'
import { todayIso } from '../billing/receiptFormat'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }

const detail = {
  ...taro,
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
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

/** 同じ患者の2つの受付：E1（09:02）と E2（14:00。再受付）。 */
const acceptedAtOf: Record<string, string> = { 'e-1': '2026-12-04T00:02:00Z', 'e-2': '2026-12-04T05:00:00Z' }

function row(encounterId: string) {
  return {
    encounterId,
    status: 'in_examination',
    patientId: taro.patientId,
    patientNumber: taro.patientNumber,
    name: taro.name,
    nameKana: taro.nameKana,
    birthDate: taro.birthDate,
    age: 46,
    sex: taro.sex,
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt: acceptedAtOf[encounterId],
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
  }
}

function fakeServer() {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters' && method === 'GET') return json({ serviceDate: '2026-12-04', serverNow: '2026-12-04T06:00:00Z', items: [row('e-1'), row('e-2')] })
      const enc = /^\/api\/encounters\/(e-[12])$/.exec(url)
      if (enc) {
        const id = enc[1]!
        return json({ encounterId: id, patientId: 'p-1', serviceDate: todayIso() /* 今日の受付（前の日の受付には「本日」と書かない。#1071） */, acceptedAt: acceptedAtOf[id], department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
      }
      const list = /^\/api\/encounters\/(e-[12])\/records$/.exec(url)
      if (list && method === 'GET') return json({ encounterId: list[1], patientId: 'p-1', finalizedVersions: [], myDrafts: [], otherDrafts: [] })
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url) && method === 'GET') return json(detail)
      return new Response('', { status: 404 })
    }),
  )
}

const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: [
    'patient.basic.read',
    'appointment.manage',
    'appointment.manage.view',
    'record.physician.write',
    'record.physician.write.view',
    'preinterview.record.height_weight',
    'preinterview.record.height_weight.view',
    'preinterview.record',
    'billing.operate.view',
  ],
  idleTimeoutSeconds: 600, environment: null,
}

const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })

/** 受付一覧で、受付時刻の行を選び、選んだ行の操作のボタンを押す。 */
async function openFromReception(time: RegExp, action: '診察画面を開く' | '予診を開く' | '会計連携を開く') {
  fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: time }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: action }))
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('左の列の「この受付」には、1つの受付の画面だけを並べる（HZ-101・HZ-113、experience-design.md 3.3。PR #779 の臨床安全の必須1）', () => {
  it('HZ-113：同じ患者の受付 E1 の診察画面を開いた後に、別の受付 E2 の予診を開くと、列の「この受付」に E1 の［診察］が残らない', async () => {
    fakeServer()
    render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)

    await openFromReception(/09:02/, '診察画面を開く')
    await screen.findByRole('heading', { name: /診察　対象：患者ID/ })
    expect(within(nav()).getByRole('button', { name: '診察' })).toBeTruthy()

    await openFromReception(/14:00/, '予診を開く')
    await screen.findByRole('heading', { level: 1, name: /予診　対象：患者ID/ })
    // #1601 VD-6-3：画面の名前「予診」を面の見出しで繰り返さない
    expect(screen.queryByRole('heading', { name: '予診' })).toBeNull()
    expect(within(nav()).getByRole('button', { name: '予診' })).toBeTruthy()
    // E1 の診察画面へ戻る口が「この受付」の下に残っていない（残っていると、E2 のつもりで E1 に書ける）
    expect(within(nav()).queryByRole('button', { name: '診察' })).toBeNull()
  })

  it('HZ-113：同じ受付の予診と診察は、どちらから開いても「この受付」に並んだまま行き来できる', async () => {
    fakeServer()
    render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)

    await openFromReception(/14:00/, '予診を開く')
    await screen.findByRole('heading', { name: /予診　対象：患者ID/ })
    await openFromReception(/14:00/, '診察画面を開く')
    await screen.findByRole('heading', { name: /診察　対象：患者ID/ })
    expect(within(nav()).getByRole('button', { name: '予診' })).toBeTruthy()
    expect(within(nav()).getByRole('button', { name: '診察' })).toBeTruthy()

    fireEvent.click(within(nav()).getByRole('button', { name: '予診' }))
    await screen.findByRole('heading', { name: /予診　対象：患者ID/ })
    fireEvent.click(within(nav()).getByRole('button', { name: '診察' }))
    expect(await screen.findByText(/本日 14:00 受付/)).toBeTruthy()
  })

  it('HZ-113：同じ患者を［患者を探す］などから開き直すと（受付を名指ししない開き方）、前に開いた受付の画面は「この受付」に残らない', async () => {
    fakeServer()
    render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)

    await openFromReception(/09:02/, '診察画面を開く')
    await screen.findByRole('heading', { name: /診察　対象：患者ID/ })
    // 受付一覧の［患者を開く］は、受付を名指ししない開き方（患者を探すと同じ口 openPatient を通る）
    fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
    fireEvent.click(await screen.findByRole('row', { name: /14:00/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: /患者を開く/ }))
    await vi.waitFor(() => expect(within(nav()).getByRole('button', { name: '基本情報' }).getAttribute('aria-current')).toBe('page'))
    expect(within(nav()).queryByRole('button', { name: '診察' })).toBeNull()
  })
})
