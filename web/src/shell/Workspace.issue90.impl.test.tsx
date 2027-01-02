// #90（保険の画面）で、実装の PR が足した試験（受入テスト Workspace.issue90.test.tsx の PR #871 が「実装 PR で足す」とした点）。
// - 404 の文（13.6・13.10）、資格確認の request-id-reused（13.10）、K-I4 の「今の版でない版」の添え書き（#832 の臨床安全の推奨2）、
//   画面Gの insuranceKind（13.12 の要望1）、画面Gの保険の行から開く試験に別の患者の行を混ぜる形（#871 の臨床安全の推奨）。
// 偽のサーバーは読みの応答を固定で返し、書き込みは options.post で答える（状態を持つ偽のサーバーは受入テストの側にある）。
// 架空の患者・職員・番号だけを使う（番号は insurance.md 8.4節の作り方）。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'

type Row = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string }
const me = { staffId: 's-me', displayName: '架空 事務子' }
const haruko: Row = { patientId: 'p-1', patientNumber: '101', name: '試験　春子', nameKana: 'シケン　ハルコ', birthDate: '1970-04-01' }
const natsuko: Row = { patientId: 'p-2', patientNumber: '12357', name: '試験　夏子', nameKana: 'シケン　ナツコ', birthDate: '1985-08-08' }

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

const identity = (r: Row) => ({ patientId: r.patientId, patientNumber: r.patientNumber, name: r.name, nameKana: r.nameKana, birthDate: r.birthDate, age: 46, sex: 'female', hasSameKana: false, hasActiveIdentityLink: false })
const detail = (r: Row) => ({
  ...identity(r),
  demographicsVersion: { versionId: `v-${r.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: me },
  postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: me,
  identityLinks: [], pendingCorrectionReview: false, visitInfoAvailable: false, lastVisitDate: null,
  versions: [{ versionId: `v-${r.patientId}`, version: 1, changeKind: 'registration', name: r.name, nameKana: r.nameKana, birthDate: r.birthDate, sex: 'female', postalCode: null, address: null, phone: null, changedFields: [], reason: null, recordedAt: '2026-12-01T00:00:00Z', recordedBy: me, duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] } }],
  identityLinkHistory: [],
})

const fields = { insurerNumber: '06000003', insuredSymbol: 'カクウ１', insuredNumber: '1234', insuredBranch: '00', insuredRelationship: 'insured', payerNumber: null, recipientNumber: null, validFrom: '2026-04-01', validTo: null }
type V = Record<string, unknown>
const version = (id: string, n: number, kind: 'created' | 'updated' | 'retracted', over: V = {}, changedFields: string[] = []): V => ({
  ...fields, versionId: `${id}-v${n}`, version: n, changeKind: kind, status: kind === 'retracted' ? 'retracted' : 'active', reason: n === 1 ? null : '番号の打ち間違い',
  recordedAt: `2026-12-15T00:5${n}:00Z`, recordedBy: me, reviewAcknowledgement: null, changedFields, ...over,
})
/** 件（versions は古い順）。 */
const insurance = (id: string, kind: 'medical' | 'public_expense', versions: V[]) => ({
  insuranceId: id, kind, currentVersion: versions[versions.length - 1], lastVerification: null, history: { versions: [...versions].reverse(), verifications: [] },
})

type Call = { method: string; url: string; body: Record<string, unknown> | null }

function fakeServer(rows: Row[], reads: Record<string, unknown[]>, options: { reviews?: unknown[]; post?: (url: string, body: Record<string, unknown>) => Response } = {}) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' && init.body !== '' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ method, url, body })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/patients/correction-reviews/count') return json({ count: options.reviews?.length ?? 0 })
      if (url === '/api/patients/correction-reviews') return json({ items: options.reviews ?? [], truncated: false })
      if (url === '/api/patients/search') return json({ results: rows.filter((r) => Number(body?.patientNumber) === Number(r.patientNumber)).map(identity), truncated: false })
      const read = /^\/api\/patients\/([^/?]+)\/insurances\?/.exec(url)
      if (read && method === 'GET') return json({ patientId: read[1], insurances: reads[read[1]] ?? [] })
      if (method === 'POST' && url.includes('/insurances')) return options.post?.(url, body ?? {}) ?? problem(500, 'internal-error')
      const m = /^\/api\/patients\/([^/?]+)(\?.*)?$/.exec(url)
      if (m && method === 'GET') {
        const r = rows.find((x) => x.patientId === m[1])
        return r ? json(detail(r)) : json({}, 404)
      }
      return new Response('', { status: 404 })
    }),
  )
  return calls
}

const clerk: Session = { userId: 'dev-clerk', displayName: me.displayName, roles: ['clerk'], permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'insurance.record', 'insurance.record.view'], idleTimeoutSeconds: 600, environment: null }

const renderTab = () => render(<Workspace session={clerk} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  window.localStorage.clear()
  window.sessionStorage.clear()
})

const flush = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 0))
  })
const text = (el: HTMLElement) => el.textContent ?? ''
const nav = () => within(screen.getByRole('navigation', { name: '業務の行き先' }))

async function openByNumber(number: string, name: RegExp) {
  fireEvent.click(nav().getByRole('button', { name: /患者を探す/ }))
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: number } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID ${number.padStart(7, '0')}`) }), { key: 'Enter' })
  await screen.findByRole('heading', { name })
}

async function sectionI() {
  const heading = await screen.findByRole('heading', { name: /^保険・資格確認（/ })
  return heading.closest('section') as HTMLElement
}

const reads = (calls: Call[], patientId: string) => calls.filter((c) => c.method === 'GET' && c.url.startsWith(`/api/patients/${patientId}/insurances`))

describe('#90 実装で足した失敗の流れ（13.6・13.10）', () => {
  it('Issue90_HZ013_件がその患者のものでない404では「対象の保険が見つかりませんでした」と出して読み直し入力を残す', async () => {
    const calls = fakeServer([haruko], { 'p-1': [insurance('i-1', 'medical', [version('i-1', 1, 'created')])] }, { post: () => problem(404, 'not-found') })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await sectionI()
    const before = reads(calls, 'p-1').length
    fireEvent.click(within(s).getByRole('button', { name: '直す' }))
    fireEvent.change(within(s).getByLabelText(/^番号/), { target: { value: '1235' } })
    fireEvent.click(within(s).getByRole('button', { name: '訂正を確かめる' }))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '訂正する' }))

    await screen.findByText('対象の保険が見つかりませんでした。記録していません。最新の内容を読み直しました。')
    await waitFor(() => expect(reads(calls, 'p-1').length).toBeGreaterThan(before))
    expect((within(s).getByLabelText(/^番号/) as HTMLInputElement).value).toBe('1235')
    // 送ったのは開いた患者のパスと、押した件の ID だけ（画面が別の件の ID を組み立てない）。
    const posts = calls.filter((c) => c.method === 'POST' && c.url.includes('/insurances'))
    expect(posts.map((c) => c.url)).toEqual(['/api/patients/p-1/insurances/i-1/versions'])
  })

  it('Issue90_二重送信_資格確認のrequest-id-reusedでは資格確認の文を出し新しいrequestIdで送り直す操作を置かず入力を捨てるだけを置く', async () => {
    const calls = fakeServer([haruko], { 'p-1': [insurance('i-1', 'medical', [version('i-1', 1, 'created')])] }, { post: () => problem(409, 'request-id-reused') })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await sectionI()
    fireEvent.click(within(s).getByRole('button', { name: '資格確認を記録する' }))
    fireEvent.change(within(s).getByLabelText(/^方法/), { target: { value: 'online_qualification' } })
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))

    await screen.findByText(/この入力の画面から、既に資格確認が記録されています。/)
    expect(within(s).getByRole('button', { name: '入力を捨てる' })).toBeTruthy()
    expect(within(s).queryByRole('button', { name: '記録する' })).toBeNull()
    expect(within(s).queryByRole('button', { name: '記録されたか確かめる' })).toBeNull()
    expect((within(s).getByLabelText(/^方法/) as HTMLSelectElement).disabled).toBe(true)
    await flush()
    expect(calls.filter((c) => c.method === 'POST' && c.url.includes('/insurances'))).toHaveLength(1)
  })

  it('Issue90_REQ207_入力の誤りを直して送り503で確かめ待ちになったとき直した欄に古い誤りの文を残さない', async () => {
    fakeServer([haruko], { 'p-1': [] }, { post: () => new Response('', { status: 503 }) })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await sectionI()
    fireEvent.click(within(s).getByRole('button', { name: '主保険を記録する' }))
    fireEvent.change(within(s).getByLabelText(/^保険者番号/), { target: { value: '123' } })
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))
    await within(s).findByText(/保険者番号は6桁か8桁の数字で入れてください/)

    fireEvent.change(within(s).getByLabelText(/^保険者番号/), { target: { value: '06000011' } })
    fireEvent.change(within(s).getByLabelText(/^番号/), { target: { value: '0042' } })
    fireEvent.click(within(s).getByRole('radio', { name: '本人' }))
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))
    await within(s).findByRole('button', { name: '記録されたか確かめる' })
    expect(text(s)).toContain('記録できたかどうか確かめられませんでした')
    expect(text(s)).not.toContain('保険者番号は6桁か8桁の数字で入れてください')
    expect(text(s)).not.toContain('番号を入れてください')
    expect(text(s)).not.toContain('本人か家族を選んでください')
  })

  it('Issue90_REQ208_5_HZ014_K-I4は今の版でない版の確かめでは今の版がどれかを添え書きする', async () => {
    fakeServer([haruko], {
      'p-1': [
        insurance('i-1', 'medical', [
          version('i-1', 1, 'created'),
          version('i-1', 2, 'updated', { insuredNumber: '1235' }, ['insuredNumber']),
          version('i-1', 3, 'updated', { insuredNumber: '1235', validTo: '2026-12-31' }, ['validTo']),
        ]),
      ],
    })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await sectionI()
    const buttons = within(s).getAllByRole('button', { name: '食い違いを確かめたと記録する' })
    expect(buttons).toHaveLength(2)
    // 第2版（今の版でない）の行から開くと、今の版が第3版であることを添え書きする。
    fireEvent.click(buttons[0])
    let dialog = await screen.findByRole('dialog')
    expect(text(dialog)).toContain('主保険の訂正（第2版）')
    expect(text(dialog)).toContain('この版は今の版ではありません（今は第3版）')
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    // 今の版（第3版）の行からは添え書きしない。
    fireEvent.click(within(s).getAllByRole('button', { name: '食い違いを確かめたと記録する' })[1])
    dialog = await screen.findByRole('dialog')
    expect(text(dialog)).toContain('主保険の訂正（第3版）')
    expect(text(dialog)).not.toContain('この版は今の版ではありません')
  })
})

describe('#90 画面Gの保険の行（13.9・13.12）', () => {
  it('Issue90_REQ208_5_HZ014_画面GはinsuranceKindがあれば保険（主保険）・保険（公費）と出しなければ保険とだけ出す', async () => {
    const reviews = [
      { kind: 'insurance', patient: identity(haruko), insuranceId: 'i-1', insuranceKind: 'medical', versionId: 'i-1-v2', version: 2, changeKind: 'updated', changedFields: ['insuredNumber'], recordedAt: '2026-12-15T00:50:00Z', recordedBy: me },
      { kind: 'insurance', patient: identity(haruko), insuranceId: 'i-2', insuranceKind: 'public_expense', versionId: 'i-2-v2', version: 2, changeKind: 'retracted', changedFields: [], recordedAt: '2026-12-15T00:51:00Z', recordedBy: me },
      { kind: 'insurance', patient: identity(natsuko), insuranceId: 'i-9', versionId: 'i-9-v2', version: 2, changeKind: 'updated', changedFields: ['validTo'], recordedAt: '2026-12-15T00:52:00Z', recordedBy: me },
    ]
    fakeServer([haruko, natsuko], {}, { reviews })
    renderTab()
    fireEvent.click(nav().getByRole('button', { name: /訂正の確かめ待ち/ }))
    const table = await screen.findByRole('table')
    const rowOf = (t: string) => within(table).getAllByRole('row').find((r) => text(r).includes(t))!
    expect(text(rowOf('09:50'))).toContain('保険（主保険）')
    expect(text(rowOf('09:51'))).toContain('保険（公費）')
    expect(text(rowOf('09:51'))).toContain('取消')
    expect(text(rowOf('09:52'))).toContain('保険')
    expect(text(rowOf('09:52'))).not.toContain('保険（')
    expect(text(rowOf('09:52'))).toContain('終了日')
  })

  it('Issue90_REQ208_5_HZ014_HZ013_画面Gに別の患者の保険の行が混ざっても行の患者を開きその患者の節Iのその版の行にフォーカスし別の患者の保険を読まない', async () => {
    const harukoIns = insurance('i-1', 'medical', [version('i-1', 1, 'created'), version('i-1', 2, 'updated', { insuredNumber: '1235' }, ['insuredNumber'])])
    const natsukoIns = insurance('i-9', 'medical', [version('i-9', 1, 'created', { insurerNumber: '06000011' }), version('i-9', 2, 'updated', { insurerNumber: '06000011', insuredNumber: '0099' }, ['insuredNumber'])])
    const reviews = [
      // 夏子の行を先に置き、春子の行と同じ版の番号・同じ項目にする（行の並び・版の番号で取り違えないことを見る）。
      { kind: 'insurance', patient: identity(natsuko), insuranceId: 'i-9', insuranceKind: 'medical', versionId: 'i-9-v2', version: 2, changeKind: 'updated', changedFields: ['insuredNumber'], recordedAt: '2026-12-15T00:49:00Z', recordedBy: me },
      { kind: 'insurance', patient: identity(haruko), insuranceId: 'i-1', insuranceKind: 'medical', versionId: 'i-1-v2', version: 2, changeKind: 'updated', changedFields: ['insuredNumber'], recordedAt: '2026-12-15T00:50:00Z', recordedBy: me },
      { kind: 'demographics', patient: identity(natsuko), versionId: 'dv-2', changedFields: ['name'], recordedAt: '2026-12-15T00:51:00Z', recordedBy: me },
    ]
    const calls = fakeServer([haruko, natsuko], { 'p-1': [harukoIns], 'p-2': [natsukoIns] }, { reviews })
    renderTab()
    fireEvent.click(nav().getByRole('button', { name: /訂正の確かめ待ち/ }))
    const table = await screen.findByRole('table')
    const harukoRow = within(table).getAllByRole('row').find((r) => text(r).includes('09:50'))!
    // 開くボタンは、行を選んで出る帯に置く（#820）
    fireEvent.click(harukoRow)
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '患者を開く' }))
    await screen.findByRole('heading', { name: /基本情報：試験　春子/ })
    const s = await sectionI()

    await waitFor(() => expect(document.activeElement?.getAttribute('data-pending-version')).toBe('i-1-v2'))
    expect(s.contains(document.activeElement)).toBe(true)
    expect(text(document.activeElement as HTMLElement)).toContain('第2版の訂正（番号：1234 → 1235）')
    // 夏子の保険は読まない・出さない。
    await flush()
    expect(reads(calls, 'p-2')).toHaveLength(0)
    expect(text(screen.getByRole('main'))).not.toContain('06000011')
  })
})
