// 対応待ちの一覧（LF1。#950）の、受入テスト（lf1List.acceptance.test.tsx）が見ていない実装の決めごとの試験。架空の患者・架空の検査だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { LabFollowUpListScreen, type LabFollowUpScope } from './LabFollowUpListScreen'
import { LabFollowUpsScreen } from './LabFollowUpsScreen'

type Json = Record<string, unknown>
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const p1 = { patientId: 'p-1', patientNumber: '101', name: '試験 春子', nameKana: 'シケン ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: false, hasActiveIdentityLink: false }
const p2 = { ...p1, patientId: 'p-2', patientNumber: '215', name: '試験 夏男', nameKana: 'シケン ナツオ', birthDate: '1970-05-08', age: 56, sex: 'male' }
const doctor = { staffId: 'd-1', displayName: '架空 一郎', roles: ['physician'] }
const nurse = { staffId: 'n-1', displayName: '架空 美咲', roles: ['nurse'] }
const clerk = { staffId: 'c-1', displayName: '架空 花子', roles: ['clerk'] }

const row = (who: typeof p1, followUpId: string, over: Json = {}): Json => ({
  ...who,
  followUpId,
  kindName: '電話で連絡',
  memo: `${followUpId} のメモ`,
  instructedBy: doctor,
  instructedAt: '2026-12-16T01:20:00+00:00',
  collectedOn: '2026-12-15',
  itemNames: 'HbA1c',
  state: 'pending',
  attemptCount: 0,
  lastAttempt: null,
  completion: null,
  linkUnlinked: null,
  correctionMark: null,
  blockedCorrection: null,
  reportReviewState: 'reviewed',
  ...over,
})

const notice = (who: typeof p1, followUpId: string, over: Json = {}): Json => ({
  ...who,
  followUpId,
  kindName: '電話で連絡',
  instructedBy: doctor,
  instructedAt: '2026-12-09T01:05:00+00:00',
  collectedOn: '2026-12-01',
  itemNames: 'HbA1c',
  contactedPatient: true,
  recordsAtUnlink: [{ actionId: 'a-1', entryKind: 'completion', occurredAt: '2026-12-09T05:30:00+00:00', method: 'phone', result: null, recordedBy: nurse, retraction: null }],
  unlinkedAt: '2026-12-11T07:02:00+00:00',
  unlinkedBy: clerk,
  unlinkReason: '別の患者の検体だった',
  ...over,
})

type World = { items?: Json[]; notices?: Json[]; total?: number; list?: () => Response | Promise<Response> | undefined; ack?: () => Response }

function serve(world: World): { url: string; body: Json | null }[] {
  const calls: { url: string; body: Json | null }[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      calls.push({ url, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null })
      const { items = [], notices = [] } = world
      if (url === '/api/lab-followups/count') return json({ role: items.length, instructed: 0, all: 0, correctionMarks: 0, blockedCorrections: 0, unlinkNotices: notices.length })
      if (url.endsWith('/unlink-acks')) return world.ack?.() ?? json({}, 201)
      return (await world.list?.()) ?? json({ totalCount: world.total ?? items.length, correctionMarkCount: 0, blockedCorrectionCount: 0, unlinkNoticeCount: notices.length, items, unlinkNotices: notices })
    }),
  )
  return calls
}

function show(initialScope: LabFollowUpScope, roles: readonly string[] = ['nurse']) {
  const onChanged = vi.fn()
  render(<LabFollowUpListScreen roles={roles} initialScope={initialScope} onScopeChange={() => undefined} onOpen={() => undefined} onChanged={onChanged} />)
  return { onChanged }
}

const openDialog = async () => {
  fireEvent.click(await screen.findByRole('button', { name: '確かめたと記録する' }))
  return screen.findByRole('dialog', { name: '結び付けの取消の知らせを確かめたと記録する' })
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('HZ-572 知らせと窓に出す職員（7.1 の roles。記録した時点の職種）', () => {
  it('知らせと窓の両方で、指示した医師・取り消した職員・伝えた職員に職種を添える。職種がなければ氏名だけにし、名前がなければ「不明な職員」', async () => {
    serve({
      notices: [
        notice(p1, 'f-9', {
          recordsAtUnlink: [
            { actionId: 'a-1', entryKind: 'completion', occurredAt: '2026-12-09T05:30:00+00:00', method: 'phone', result: null, recordedBy: nurse, retraction: { note: '記録の誤り', recordedBy: { ...nurse, roles: ['clerk'] }, recordedAt: '2026-12-12T02:40:00+00:00' } },
            { actionId: 'a-2', entryKind: 'attempt', occurredAt: '2026-12-09T04:30:00+00:00', method: 'letter', result: 'other', recordedBy: { staffId: 'x-1', displayName: null, roles: [] }, retraction: null },
          ],
        }),
      ],
    })
    show('notices')
    const region = await screen.findByRole('region', { name: '知らせ（1件）' })
    const dialog = await openDialog()
    for (const place of [region, dialog]) {
      expect(place.textContent).toContain('架空 一郎（医師）')
      expect(place.textContent).toContain('架空 花子（医事職員）')
      expect(place.textContent).toContain('2026/12/09 14:30 電話で伝えた（対応済み）　架空 美咲（看護師）　誤記の印：記録の誤り（架空 美咲（医事職員） 2026/12/12 11:40）')
      expect(place.textContent).toContain('2026/12/09 13:30 手紙・その他　不明な職員')
      expect(place.textContent).not.toContain('不明な職員（')
    }
  })
})

describe('HZ-574 一覧の件数と読み直し（13.3 の1・13.9）', () => {
  it('上限で切れた一覧では「上の N件を出しています（全部で M件）」を出し、切れていなければ出さない', async () => {
    serve({ items: [row(p1, 'f-1')], total: 230 })
    show('role')
    expect(await screen.findByText('上の 1件を出しています（全部で 230件）')).toBeTruthy()
    cleanup()
    serve({ items: [row(p1, 'f-1')] })
    show('role')
    await screen.findByRole('table')
    expect(screen.queryByText(/件を出しています/)).toBeNull()
  })

  it('読み直しが 403 になったら、前に読んだ患者の行と帯も消す。通信の失敗では残し、時点に「読み直しに失敗」を添える', async () => {
    let answer: () => Response | undefined = () => undefined
    serve({ items: [row(p1, 'f-1')], list: () => answer() })
    show('role')
    fireEvent.click((await screen.findAllByRole('row'))[1]!)
    answer = () => json({ status: 500 }, 500)
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    expect(await screen.findByText(/時点の内容（読み直しに失敗）/)).toBeTruthy()
    expect(document.body.textContent).toContain('0000101')
    answer = () => json({ type: 'urn:zero:problem:forbidden' }, 403)
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await screen.findByText('この画面を使う権限がありません。必要なら管理者に頼んでください。')
    expect(document.body.textContent).not.toContain('0000101')
    expect(screen.queryByRole('region', { name: '選んだ行の操作' })).toBeNull()
  })

  it('並びのない応答を「0件」と読まない（読み込めないと出す）', async () => {
    serve({ list: () => json({ totalCount: 3, correctionMarkCount: 0, blockedCorrectionCount: 0, unlinkNoticeCount: 0 }) })
    show('role')
    expect(await screen.findByText(/対応待ちを読み込めませんでした/)).toBeTruthy()
    expect(screen.queryByText(/対応待ちはありません/)).toBeNull()
  })

  it('範囲を切り替えて読んでいる間は、前の範囲の行を出さない', async () => {
    let hold: Promise<Response> | undefined
    serve({ items: [row(p1, 'f-1')], list: () => hold })
    show('role')
    await screen.findByRole('table')
    hold = new Promise<Response>(() => undefined)
    fireEvent.click(screen.getByRole('button', { name: '閉じたもの' }))
    expect(await screen.findByText('対応待ちを読み込んでいます…')).toBeTruthy()
    expect(document.body.textContent).not.toContain('0000101')
  })
})

describe('FS-7・UI-7-6 操作の後のフォーカス（窓のほか）', () => {
  it('［知らせを開く］は押した後に消えるので、フォーカスを範囲の「知らせ」に置く。［一覧を読み直す］は読んでいる間もフォーカスを保つ', async () => {
    serve({ items: [row(p1, 'f-1')], notices: [notice(p2, 'f-9')] })
    show('role')
    const open = await screen.findByRole('button', { name: '知らせを開く' })
    const reread = screen.getByRole('button', { name: '一覧を読み直す' })
    reread.focus()
    fireEvent.click(reread)
    expect(document.activeElement).toBe(reread)
    open.focus()
    fireEvent.click(open)
    expect(document.activeElement).toBe(screen.getByRole('button', { name: '知らせ（1件）' }))
    await screen.findByRole('region', { name: '知らせ（1件）' })
  })
})

describe('HZ-572 取消の知らせの窓の、記録の結果の伝え方', () => {
  it('先に別の職員が記録していたとき（最初に送って 200）は、記録したと言わず、メモが残っていないことを伝える', async () => {
    serve({ notices: [notice(p1, 'f-9')], ack: () => json({}, 200) })
    const { onChanged } = show('notices')
    fireEvent.click(within(await openDialog()).getByRole('button', { name: '記録する' }))
    expect(await screen.findByText(/先に別の職員が確かめたと記録していました：試験 春子（患者ID 0000101）。今回のメモは残っていません。/)).toBeTruthy()
    expect(document.body.textContent).not.toMatch(/記録しました/)
    expect(onChanged).toHaveBeenCalled()
  })

  it('記録できたか分からない間は、メモを変えられない（送り直しは同じ操作なので、変えたメモは残らない）。409 では変えられる', async () => {
    let status = 500
    serve({ notices: [notice(p1, 'f-9')], ack: () => json({ type: 'urn:zero:problem:x' }, status) })
    show('notices')
    const dialog = await openDialog()
    const memo = () => within(dialog).getByRole<HTMLTextAreaElement>('textbox', { name: /メモ/ })
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    expect((await within(dialog).findByRole('alert')).textContent).toContain('記録できたか分かりません')
    expect(memo().readOnly).toBe(true)
    status = 409
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(within(dialog).getByRole('alert').textContent).toContain('記録していません。'))
    expect(memo().readOnly).toBe(false)
  })
})

describe('HZ-570 一覧から開く指示（LF2 の initialFollowUpId）', () => {
  const session: Session = { userId: 'dev-nurse', displayName: '架空 美咲', roles: ['nurse'], permissions: ['lab_result.respond'], idleTimeoutSeconds: 600 }

  it('選んだ指示がこの患者の並びになければ、ほかの指示を代わりに開かずに知らせる。フォーカスは body に落とさない', async () => {
    const calls = serve({ list: () => json({ patientId: 'p-1', openCount: 1, reports: [{ reportId: 'r-1', followUps: [{ followUpId: 'f-1', name: '電話で連絡', state: 'pending', instructedAt: '2026-12-16T01:20:00+00:00', linkUnlinked: null }] }] }) })
    render(<LabFollowUpsScreen patient={p1 as unknown as PatientDetail} session={session} initialFollowUpId="f-gone" />)
    expect(await screen.findByText(/一覧で選んだ対応は、この患者の対応の並びにありません/)).toBeTruthy()
    await act(async () => {})
    expect(calls.map((c) => c.url)).toEqual(['/api/patients/p-1/lab-followups'])
    expect(document.activeElement).toBe(screen.getByRole('group', { name: '結果への対応' }))
  })
})
