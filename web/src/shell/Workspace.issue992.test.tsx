// 医療機関のテンプレートの行き先と、2つのテンプレートの画面の行き来・離れる前の確かめ（#992。docs/specs/record-templates.md 14.12 の TV-19・21・24）。
// 架空の職員と患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const row = (id: string, scope: 'own' | 'tenant', name: string): Json => ({ templateId: id, scope, target: 'physician_soap', name, displayOrder: 1, active: true, revision: 7 })
const items = [{ section: 'subjective', kind: 'text', body: '架空の文', label: null, selection: null, choices: [], unit: null, decimalPlaces: null }]

const sessionOf = (role: string, permissions: readonly string[]): Session => ({ userId: `dev-${role}`, displayName: '架空 看子', roles: [role], permissions: [...permissions], idleTimeoutSeconds: 600, environment: null }) as Session
/** 管理者と医師の兼務。 */
const both = sessionOf('admin', ['patient.basic.read', 'record.physician.write', 'preinterview.record', 'settings.read', 'settings.update'])

type Call = { method: string; url: string; body: Json }

function serve(options: { ownDetail?: Promise<Response>; openFails?: boolean } = {}) {
  const calls: Call[] = []
  let held = options.ownDetail
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      calls.push({ method, url, body })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (method === 'POST') return json({ templateId: 'new-1', revision: 1 }, 201)
      if (url === '/api/record-templates?target=physician_soap&includeInactive=true') return json({ templates: [row('own-1', 'own', '自分の型（架空）')] })
      if (url.startsWith('/api/record-templates?')) return json({ templates: [] })
      if (url === '/api/admin/record-templates') return json({ templates: [row('t-1', 'tenant', '医療機関の型（架空）')] })
      if (url === '/api/record-templates/own-1') {
        const wait = held
        held = undefined
        return wait ?? json({ ...row('own-1', 'own', '自分の型（架空）'), items })
      }
      if (url === '/api/admin/record-templates/t-1') return json({ ...row('t-1', 'tenant', '医療機関の型（架空）'), items })
      return new Response('', { status: 404 })
    }),
  )
  return { calls }
}

const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
const go = (label: string) => fireEvent.click(within(nav()).getByRole('button', { name: label }))
const name = () => screen.getByRole<HTMLInputElement>('textbox', { name: '名前' })
const leaveDialog = () => screen.queryByRole('dialog', { name: /確かめてください/ })
const stay = () => fireEvent.click(screen.getByRole('button', { name: 'この画面に残る' }))
const discard = () => fireEvent.click(screen.getByRole('button', { name: '入力を捨てて移る' }))
const heading = (title: string) => screen.queryByRole('heading', { level: 1, name: title })

const show = (session: Session, onLogout = vi.fn(async () => undefined)) =>
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={onLogout} />)

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('REQ-304・#992：行き先（TV-19）', () => {
  it('管理者には「検査会社」の次に［医療機関のテンプレート］を出す', () => {
    serve()
    show(sessionOf('admin', ['settings.read', 'settings.update']))
    const labels = within(nav()).getAllByRole('button').map((b) => b.textContent)
    expect(labels[labels.indexOf('検査会社') + 1]).toBe('医療機関のテンプレート')
    expect(labels).not.toContain('記録のテンプレート')
  })

  it.each([
    ['physician', ['patient.basic.read', 'record.physician.write', 'preinterview.record']],
    ['nurse', ['patient.basic.read', 'preinterview.record']],
    ['dietitian', ['patient.basic.read', 'record.nutrition.write']],
    ['clerk', ['patient.basic.read', 'appointment.manage.view']],
  ] as const)('%s には出さない', (role, permissions) => {
    serve()
    show(sessionOf(role, permissions))
    expect(within(nav()).queryByRole('button', { name: '医療機関のテンプレート' })).toBeNull()
  })
})

const createAndSave = (calls: Call[]) => async (value: string) => {
  fireEvent.click(screen.getByRole('button', { name: '新しいテンプレートを作る' }))
  expect(name().value).toBe('')
  fireEvent.change(screen.getByRole('combobox', { name: '使う場所' }), { target: { value: 'physician_soap' } })
  fireEvent.change(name(), { target: { value } })
  fireEvent.click(screen.getByRole('button', { name: '決まった文を足す' }))
  fireEvent.change(screen.getByRole('textbox', { name: '文' }), { target: { value: '架空の文' } })
  fireEvent.click(screen.getByRole('button', { name: 'テンプレートを保存する' }))
  await waitFor(() => expect(calls.filter((c) => c.method === 'POST' && c.body.name === value)).toHaveLength(1))
  await screen.findByText(/^保存しました（/)
}

describe('REQ-304・#992：兼務の職員が2つの画面を行き来する（TV-21）', () => {
  it('自分用の中身の応答が遅れている間に医療機関の画面へ移っても、混ざらず、作った本文は管理者の口へ送る', async () => {
    let finish: (r: Response) => void = () => undefined
    const { calls } = serve({
      ownDetail: new Promise<Response>((resolve) => {
        finish = resolve
      }),
    })
    show(both)
    go('記録のテンプレート')
    await screen.findByText('テンプレートを読み込んでいます…')
    go('医療機関のテンプレート')
    await waitFor(() => expect(name().value).toBe('医療機関の型（架空）'))
    await act(async () => finish(json({ ...row('own-1', 'own', '自分の型（架空）'), items })))
    expect(name().value).toBe('医療機関の型（架空）')
    expect(screen.queryByText('自分の型（架空）')).toBeNull()
    await createAndSave(calls)('遅れの後に作る型（架空）')
    expect(calls.filter((c) => c.method !== 'GET').map((c) => [c.method, c.url])).toEqual([['POST', '/api/admin/record-templates']])
  })

  it('自分用の入力を捨てて移ると、入力は持ち越さない。作って保存すると、それぞれの口に送る', async () => {
    const { calls } = serve()
    show(both)
    const create = createAndSave(calls)
    go('記録のテンプレート')
    await screen.findByRole('textbox', { name: '名前' })
    fireEvent.change(name(), { target: { value: '自分の直しかけ（架空）' } })
    go('医療機関のテンプレート')
    expect(leaveDialog()).not.toBeNull()
    discard()
    await waitFor(() => expect(name().value).toBe('医療機関の型（架空）'))
    await create('医療機関で作る型（架空）')

    go('記録のテンプレート')
    await waitFor(() => expect(name().value).toBe('自分の型（架空）'))
    await create('自分で作る型（架空）')
    expect(calls.filter((c) => c.method !== 'GET').map((c) => [c.method, c.url, c.body.name])).toEqual([
      ['POST', '/api/admin/record-templates', '医療機関で作る型（架空）'],
      ['POST', '/api/record-templates', '自分で作る型（架空）'],
    ])
  })
})

describe('REQ-304・#992：保存していない入力があるまま離れる（TV-24）', () => {
  it.each([
    ['記録のテンプレート', '自分の型（架空）'],
    ['医療機関のテンプレート', '医療機関の型（架空）'],
  ])('%s：左の列・別の行・新しく作る・ログアウトで毎回確かめる。同じ行き先を押しても出ない', async (screenName, first) => {
    serve()
    const onLogout = vi.fn(async () => undefined)
    show(both, onLogout)
    go(screenName)
    await waitFor(() => expect(name().value).toBe(first))
    fireEvent.change(name(), { target: { value: '直しかけ（架空）' } })

    go(screenName)
    expect(leaveDialog()).toBeNull()
    for (let i = 0; i < 2; i++) {
      go(screenName === '記録のテンプレート' ? '医療機関のテンプレート' : '記録のテンプレート')
      expect(leaveDialog()).not.toBeNull()
      stay()
    }
    fireEvent.click(screen.getByRole('button', { name: '新しいテンプレートを作る' }))
    expect(screen.getByText(/保存していない入力があります。入力を捨てて新しいテンプレートを開きますか。/)).toBeTruthy()
    stay()
    fireEvent.click(screen.getByRole('button', { name: 'ログアウト' }))
    expect(screen.getByText('保存していない入力があります。入力を捨ててログアウトしますか。')).toBeTruthy()
    stay()
    expect(onLogout).not.toHaveBeenCalled()
    expect(name().value).toBe('直しかけ（架空）')
    expect(heading(screenName)).not.toBeNull()
  })

  it('「捨てる」と答えた後に移った先が開かず画面に残ったら、次に離れるときもまた確かめる（#1088 コード R1）', async () => {
    serve()
    const onLogout = vi.fn(async () => {
      throw new Error('network')
    })
    show(both, onLogout)
    go('医療機関のテンプレート')
    await waitFor(() => expect(name().value).toBe('医療機関の型（架空）'))
    fireEvent.change(name(), { target: { value: '直しかけ（架空）' } })
    fireEvent.click(screen.getByRole('button', { name: 'ログアウト' }))
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: '入力を捨ててログアウトする' }))
    })
    expect(onLogout).toHaveBeenCalledTimes(1)
    expect(name().value).toBe('直しかけ（架空）')
    go('記録のテンプレート')
    expect(leaveDialog()).not.toBeNull()
  })
})
