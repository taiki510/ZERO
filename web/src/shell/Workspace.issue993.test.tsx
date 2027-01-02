// 予診の書きかけを離れるときの確かめと、テンプレートの出し分け（#993。docs/specs/record-templates.md 14.12 の TV-15・TV-16）。架空の患者だけを使う。
import { cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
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
const row = {
  ...taro,
  encounterId: 'e-1',
  status: 'accepted',
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  acceptedAt: '2026-12-04T00:02:00Z',
  department: { id: 'dep-1', code: '01', name: '内科' },
  attendingPhysician: doctor,
  visitKind: 'return',
  billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
}

// 「同一人物の疑い」の相手。帯2のリンクから、予診の画面のまま別の患者を開ける。
const jiro = { patientId: 'p-2', patientNumber: '12357', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1975-05-05', sex: 'male' }
const linkTo = (other: typeof jiro) => ({
  linkId: 'l-1',
  otherPatient: { ...other, age: 46, hasSameKana: false, hasActiveIdentityLink: true },
  reason: '架空の理由',
  createdAt: '2026-12-01T00:00:00Z',
  createdBy: doctor,
  removal: null,
})

function fakeServer(linked = false) {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters') return json({ serviceDate: '2026-12-04', serverNow: '2026-12-04T06:00:00Z', items: [row] })
      if (url === '/api/encounters/e-1') return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-04', acceptedAt: row.acceptedAt, department: row.department, attendingPhysician: doctor, visitKind: 'return', status: 'accepted' })
      if (url.startsWith('/api/measurement-items')) return json({ items: [{ itemId: 'i-pulse', standardKind: 'pulse_rate', name: '脈拍', unit: '/min', decimalPlaces: 0, rangeLow: null, rangeHigh: null }] })
      if (url.startsWith('/api/encounters/e-1/preinterviews')) return json({ patientId: 'p-1', encounterId: 'e-1', preinterviews: [] })
      if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return json(linked ? { ...detail, hasActiveIdentityLink: true, identityLinks: [linkTo(jiro)] } : detail)
      if (linked && /^\/api\/patients\/p-2(\?.*)?$/.test(url)) return json({ ...detail, ...jiro, demographicsVersion: { ...detail.demographicsVersion, versionId: 'v-p-2' } })
      return new Response('', { status: 404 })
    }),
  )
}

const base = ['patient.basic.read', 'appointment.manage.view', 'preinterview.record.height_weight', 'preinterview.record.height_weight.view']
const sessionOf = (role: string, permissions: readonly string[]): Session => ({ userId: `dev-${role}`, displayName: '架空 看子', roles: [role], permissions: [...permissions], idleTimeoutSeconds: 600, environment: null }) as Session
const nurse = sessionOf('nurse', [...base, 'preinterview.record'])

const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })

async function openPreinterview(session: Session, onLogout = vi.fn(async () => undefined), linked = false) {
  fakeServer(linked)
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={onLogout} />)
  fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /09:02/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '予診を開く' }))
  await screen.findByRole('textbox', { name: '聞き取り' })
  return { onLogout }
}
const leaveDialog = () => screen.queryByRole('dialog', { name: /確かめてください/ })
const interview = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: '聞き取り' })
const stay = () => fireEvent.click(screen.getByRole('button', { name: 'この画面に残る' }))

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('REQ-304・#993：書きかけの予診を離れるとき', () => {
  it('TV-15：聞き取りだけでも確かめが出て、残ると入力が残り、もう一度離れるとまた出る。［予診］を押し直すだけでは出ない', async () => {
    const { onLogout } = await openPreinterview(nurse)
    fireEvent.change(interview(), { target: { value: '聞いた内容（架空）' } })

    fireEvent.click(within(nav()).getByRole('button', { name: '予診' }))
    expect(leaveDialog()).toBeNull()

    for (let i = 0; i < 2; i++) {
      fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
      expect(screen.getByText('架空 太郎さんの予診に、記録していない入力があります（予診は自動では保存されません）。離れると、入れた内容は失われます。')).toBeTruthy()
      stay()
      expect(interview().value).toBe('聞いた内容（架空）')
    }
    fireEvent.click(screen.getByRole('button', { name: '受付一覧に戻る' }))
    expect(leaveDialog()).not.toBeNull()
    stay()
    fireEvent.click(screen.getByRole('button', { name: 'ログアウト' }))
    expect(screen.getByText(/ログアウトすると、入れた内容は失われます。/)).toBeTruthy()
    stay()
    expect(onLogout).not.toHaveBeenCalled()

    fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
    fireEvent.click(screen.getByRole('button', { name: '入力を捨てて移る' }))
    expect(await screen.findByRole('heading', { name: /^受付一覧/ })).toBeTruthy()
    // 離れた後は、書きかけは残っていない（次の移動で確かめは出ない）。
    fireEvent.click(within(nav()).getByRole('button', { name: '基本情報' }))
    expect(leaveDialog()).toBeNull()
  })

  it('TV-15：帯2から別の患者を開くと両方の氏名で確かめ、残ると入力が残り、捨てて移ると前の聞き取りは残らない', async () => {
    await openPreinterview(nurse, undefined, true)
    fireEvent.change(interview(), { target: { value: '聞いた内容（架空）' } })
    const openOther = () => fireEvent.click(within(screen.getByRole('region', { name: '開いている患者' })).getByRole('button', { name: '患者ID 0012357' }))

    openOther()
    expect(
      screen.getByText('架空 太郎さんの予診に、記録していない入力があります（予診は自動では保存されません）。架空 太郎さんの画面を閉じて架空 次郎さんを開くと、入れた内容は失われます。'),
    ).toBeTruthy()
    stay()
    expect(interview().value).toBe('聞いた内容（架空）')

    openOther()
    fireEvent.click(screen.getByRole('button', { name: '入力を捨てて移る' }))
    expect(await screen.findByRole('heading', { name: /基本情報：架空　次郎/ })).toBeTruthy()
    expect(screen.queryByRole('textbox', { name: '聞き取り' })).toBeNull()
    expect(screen.queryByDisplayValue('聞いた内容（架空）')).toBeNull()
  })

  it('TV-15：測定値だけでも出る。測った日時だけを変えても出ない', async () => {
    await openPreinterview(nurse)
    fireEvent.change(screen.getByLabelText('時刻'), { target: { value: '09:00' } })
    fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
    expect(leaveDialog()).toBeNull()

    cleanup()
    await openPreinterview(nurse)
    fireEvent.change(screen.getByRole('textbox', { name: /脈拍/ }), { target: { value: '70' } })
    fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
    expect(leaveDialog()).not.toBeNull()
  })
})

describe('REQ-304・#993：テンプレートの出し分け（TV-16）', () => {
  it.each([
    ['nurse', [...base, 'preinterview.record']],
    ['physician', [...base, 'preinterview.record', 'record.physician.write']],
  ] as const)('%s：予診の面の［テンプレート］と、左の列の［記録のテンプレート］を出す', async (role, permissions) => {
    await openPreinterview(sessionOf(role, permissions))
    expect(screen.getByRole('button', { name: 'テンプレート' })).toBeTruthy()
    expect(within(nav()).getByRole('button', { name: '記録のテンプレート' })).toBeTruthy()
  })

  // 管理栄養士は、今の受付一覧から予診の画面を開く口がない（面にボタンを出さないことは、面の試験 preinterviewTemplate.test.tsx の TV-16）。
  it.each([
    ['dietitian', base],
    ['clerk', ['patient.basic.read', 'appointment.manage.view']],
  ] as const)('%s：左の列の［記録のテンプレート］を出さない', (role, permissions) => {
    fakeServer()
    render(<Workspace session={sessionOf(role, permissions)} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    expect(within(nav()).queryByRole('button', { name: '記録のテンプレート' })).toBeNull()
  })
})
