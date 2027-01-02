// #819 の受入条件「ログインの直後の行き先を職種ごとの最初の画面にする（3.5）」の実装前の受入テスト。テスト担当が実装より先に書いた。
// 照らしたもの：docs/specs/experience-design.md 3.5節、#819 の【画面の設計】5節。
// 決まり：上から順に当たったものにする（複数の職種を持つ職員も同じ）。職種は行き先を決めるだけで、出すかどうかは権限で決める（権限がなければ次の行へ。ADR-0005）。
//   1. 医師・看護師・医事職員 → 受付一覧（appointment.manage.view があるとき）
//   2. 管理栄養士 → 栄養指導の一覧（record.nutrition.write があるとき。#752 で足した）、なければ予約一覧（appointment.manage.view か appointment.manage.nutrition.view があるとき）
//   3. 管理者 → 会計連携の設定（settings.read があるとき）
//   4. どれにも当たらない → システムの状態
// 覚えていた患者を開き直すとき（patient !== null）は、今のまま基本情報。
// システムの状態は、帯1の［ロック］の左の［システムの状態］から開く（左の列の項目は選ばれていない形）。
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const staff = { staffId: 's-1', displayName: '試験 事務' }

function fakeServer() {
  const urls: string[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      urls.push(url)
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters') return json({ serviceDate: '2026-12-15', serverNow: '2026-12-15T01:00:00Z', items: [] })
      if (url.startsWith('/api/appointments')) return json({ date: '2026-12-15', serverNow: '2026-12-15T01:00:00Z', items: [] })
      if (url === '/api/nutrition-worklist') return json({ date: '2026-12-15', serverNow: '2026-12-15T01:00:00Z', appointments: [], requests: [] })
      if (url === '/api/billing/settings') return json({ receiptVisitOwner: 'zero', updatedAt: null, updatedBy: null })
      if (url.startsWith('/api/patients/p-1')) {
        return json({
          patientId: 'p-1',
          patientNumber: '12340',
          name: '試験　太郎',
          nameKana: 'シケン　タロウ',
          birthDate: '1980-01-01',
          age: 46,
          sex: 'male',
          hasSameKana: false,
          hasActiveIdentityLink: false,
          demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
          postalCode: null,
          address: null,
          phone: null,
          registeredAt: '2026-12-01T00:00:00Z',
          registeredBy: staff,
          identityLinks: [],
          pendingCorrectionReview: false,
          versions: [],
          identityLinkHistory: [],
        })
      }
      return new Response('', { status: 404 })
    }),
  )
  return urls
}

const P = {
  reception: 'appointment.manage.view',
  nutrition: 'appointment.manage.nutrition.view',
  settings: 'settings.read',
  nutritionRecord: 'record.nutrition.write',
  read: 'patient.basic.read',
}

function session(roles: string[], permissions: string[]): Session {
  return { userId: 'dev-x', displayName: '試験 職員', roles, permissions, idleTimeoutSeconds: 600, environment: null }
}

function renderAfterLogin(s: Session, patient: { patientId: string; accessReason: string | null } | null = null) {
  render(<Workspace session={s} patient={patient as never} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

const navigation = () => screen.getByRole('navigation', { name: '業務の行き先' })
/** 左の列で、今の画面として選ばれている項目の名前（なければ null）。 */
const currentNav = () => within(navigation()).queryAllByRole('button').find((b) => b.getAttribute('aria-current') === 'page')?.textContent ?? null

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Case = { title: string; roles: string[]; permissions: string[]; heading: RegExp; nav: string | null }

const cases: Case[] = [
  { title: '医師 → 受付一覧', roles: ['physician'], permissions: [P.read, P.reception, 'record.physician.write'], heading: /^受付一覧$/, nav: '受付一覧' },
  { title: '看護師 → 受付一覧', roles: ['nurse'], permissions: [P.read, P.reception, 'preinterview.record'], heading: /^受付一覧$/, nav: '受付一覧' },
  { title: '医事職員 → 受付一覧', roles: ['clerk'], permissions: [P.read, P.reception, 'appointment.manage'], heading: /^受付一覧$/, nav: '受付一覧' },
  { title: '管理栄養士 → 栄養指導の一覧（#752）', roles: ['dietitian'], permissions: [P.read, P.nutrition, P.nutritionRecord], heading: /^栄養指導の一覧/, nav: '栄養指導の一覧' },
  { title: '管理栄養士・看護師（栄養指導の記録の権限もある）→ 受付一覧', roles: ['dietitian', 'nurse'], permissions: [P.read, P.reception, P.nutrition, P.nutritionRecord], heading: /^受付一覧$/, nav: '受付一覧' },
  { title: '管理栄養士だが栄養指導の記録の権限がない → 予約一覧', roles: ['dietitian'], permissions: [P.read, P.nutrition], heading: /^予約一覧/, nav: '予約一覧' },
  { title: '管理者 → 会計連携の設定', roles: ['admin'], permissions: [P.settings], heading: /^会計連携の設定$/, nav: '会計連携の設定' },
  // 複数の職種：上の行で最初に当たるもの（職種の並びの順ではなく、決まりの表の順）
  { title: '管理者・医事職員（両方の権限）→ 受付一覧', roles: ['admin', 'clerk'], permissions: [P.read, P.reception, P.settings], heading: /^受付一覧$/, nav: '受付一覧' },
  { title: '管理栄養士・看護師 → 受付一覧', roles: ['dietitian', 'nurse'], permissions: [P.read, P.reception, P.nutrition], heading: /^受付一覧$/, nav: '受付一覧' },
  { title: '管理者・管理栄養士 → 予約一覧', roles: ['admin', 'dietitian'], permissions: [P.read, P.nutrition, P.settings], heading: /^予約一覧/, nav: '予約一覧' },
  // 権限がなければ次の行へ（職種だけで画面を出さない。ADR-0005）
  { title: '医事職員だが受付一覧の権限がない・管理者の権限はある → 会計連携の設定', roles: ['clerk', 'admin'], permissions: [P.read, P.settings], heading: /^会計連携の設定$/, nav: '会計連携の設定' },
  { title: '医師だが受付一覧の権限がない → システムの状態', roles: ['physician'], permissions: [P.read], heading: /^システム状態$/, nav: null },
  { title: '管理者だが設定を読む権限がない → システムの状態', roles: ['admin'], permissions: [], heading: /^システム状態$/, nav: null },
  // どれにも当たらない（職種なし・知らない職種）
  { title: '職種なし → システムの状態', roles: [], permissions: [P.read, P.reception], heading: /^システム状態$/, nav: null },
  { title: '知らない職種 → システムの状態', roles: ['pharmacist'], permissions: [P.read, P.reception], heading: /^システム状態$/, nav: null },
]

describe('#819 受入条件：ログインの直後の行き先（experience-design.md 3.5）', () => {
  for (const c of cases) {
    it(`3.5：${c.title}`, async () => {
      fakeServer()
      renderAfterLogin(session(c.roles, c.permissions))
      expect(await screen.findByRole('heading', { name: c.heading })).toBeTruthy()
      expect(currentNav()).toBe(c.nav)
      // 権限のない画面の中身（受付一覧）を、職種だけで出さない
      if (!c.permissions.includes(P.reception)) expect(screen.queryByRole('heading', { name: /^受付一覧$/ })).toBeNull()
    })
  }

  it('3.5：覚えていた患者を開き直すとき（ロックを解いた後など）は、職種によらず今のまま基本情報を出し、受付一覧に移さない', async () => {
    fakeServer()
    renderAfterLogin(session(['clerk'], [P.read, P.reception, 'appointment.manage']), { patientId: 'p-1', accessReason: null })
    expect(await screen.findByRole('heading', { name: /基本情報：試験　太郎/ })).toBeTruthy()
    expect(screen.queryByRole('heading', { name: /^受付一覧$/ })).toBeNull()
  })

  it('3.5・画面の設計5節：帯1の［ロック］の左に［システムの状態］があり、押すと本体にシステムの状態を出し、左の列の項目は選ばれていない形になる', async () => {
    fakeServer()
    renderAfterLogin(session(['clerk'], [P.read, P.reception, 'appointment.manage']))
    await screen.findByRole('heading', { name: /^受付一覧$/ })
    const banner = screen.getByRole('banner')
    // 並びは［システムの状態］［自分のアカウント］［ロック］［ログアウト］（［自分のアカウント］は #84。staff-administration.md 20.2。件数が添うので、名前の始まりで照らす）
    const buttons = within(banner).getAllByRole('button').map((b) => (b.textContent ?? '').trim().replace(/（.*）$/, ''))
    expect(buttons).toEqual(['システムの状態', '自分のアカウント', 'ロック', 'ログアウト'])
    fireEvent.click(within(banner).getByRole('button', { name: 'システムの状態' }))
    expect(await screen.findByRole('heading', { name: /^システム状態$/ })).toBeTruthy()
    await act(async () => {})
    expect(currentNav()).toBeNull()
    expect(screen.queryByRole('heading', { name: /^受付一覧$/ })).toBeNull()
  })

  it('3.5：管理者（患者の情報を見ない職種）のログインの直後に、患者の一覧（受付・予約）を読みに行かない', async () => {
    const urls = fakeServer()
    renderAfterLogin(session(['admin'], [P.settings]))
    await screen.findByRole('heading', { name: /^会計連携の設定$/ })
    await act(async () => {})
    expect(urls.filter((u) => u === '/api/encounters' || u.startsWith('/api/appointments'))).toEqual([])
  })
})
