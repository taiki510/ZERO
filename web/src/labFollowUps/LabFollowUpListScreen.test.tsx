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
  specimenDoubt: null,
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

type World = {
  items?: Json[]
  notices?: Json[]
  total?: number
  count?: () => Response | undefined
  list?: (query: URLSearchParams) => Response | Promise<Response> | undefined
  ack?: () => Response | Promise<Response>
}

function serve(world: World): { url: string; body: Json | null }[] {
  const calls: { url: string; body: Json | null }[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      calls.push({ url, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null })
      const { items = [], notices = [] } = world
      if (url === '/api/lab-followups/count') return world.count?.() ?? json({ role: items.length, instructed: 0, all: 0, correctionMarks: 0, blockedCorrections: 0, unlinkNotices: notices.length })
      if (url.endsWith('/unlink-acks')) return (await world.ack?.()) ?? json({}, 201)
      return (await world.list?.(new URLSearchParams(url.split('?')[1]))) ?? json({ totalCount: world.total ?? items.length, correctionMarkCount: 0, blockedCorrectionCount: 0, specimenDoubtCount: 0, unlinkNoticeCount: notices.length, items, unlinkNotices: notices })
    }),
  )
  return calls
}

function show(initialScope: LabFollowUpScope, roles: readonly string[] = ['nurse']) {
  const onCounts = vi.fn()
  render(<LabFollowUpListScreen roles={roles} initialScope={initialScope} onScopeChange={() => undefined} onOpen={() => undefined} onCounts={onCounts} />)
  return { onCounts }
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
    serve({ list: () => json({ totalCount: 3, correctionMarkCount: 0, blockedCorrectionCount: 0, specimenDoubtCount: 0, unlinkNoticeCount: 0 }) })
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

describe('HZ-572 一覧の上の知らせの1行は、どの範囲でも、範囲の［知らせ（N件）］・開いた先と同じ知らせを数える（13.3 の3）', () => {
  const line = () => screen.queryByText(/確かめていない知らせが/)
  const range = (name: string) => within(screen.getByRole('group', { name: '範囲' })).getByRole('button', { name })
  /** 医師が見る一覧。mine は scope=instructed に付く知らせ（自分が指示した。ほかの職種の担当を含む）、own は scope=role に付く知らせ（医師が担当）。件数は own（7.3a）。 */
  const doctorWorld = (mine: Json[], own: Json[]): World => ({
    count: () => json({ role: 0, instructed: 1, all: 1, correctionMarks: 0, blockedCorrections: 0, unlinkNotices: own.length }),
    list: (q) => {
      const notices = q.get('include') === 'closed' ? [] : q.get('scope') === 'instructed' ? mine : own
      return json({ totalCount: 0, correctionMarkCount: 0, blockedCorrectionCount: 0, specimenDoubtCount: 0, unlinkNoticeCount: notices.length, items: [], unlinkNotices: notices })
    },
  })

  it('医師の「自分が指示した」：自分が指示した看護師の担当の知らせだけがあるとき、1行を出さない（開いても0件の知らせを「1件あります」と言わない）', async () => {
    serve(doctorWorld([notice(p1, 'f-nurse')], []))
    show('instructed', ['physician'])
    await screen.findByText('自分が指示した対応はありません（絞り込み：開いているもの）。')
    expect(range('知らせ（0件）')).toBeTruthy()
    expect(line()).toBeNull()
    expect(screen.queryByRole('button', { name: '知らせを開く' })).toBeNull()
  })

  it.each([
    ['自分が指示した知らせはない', []],
    ['自分が指示した看護師の担当の知らせが2件', [notice(p1, 'f-nurse-1'), notice(p1, 'f-nurse-2')]],
  ])('医師の「自分が指示した」：別の医師が指示した医師の担当の知らせがあるとき（%s）、1行を同じ件数で出し、［知らせを開く］でその知らせが出る。ほかの範囲でも同じ件数', async (_name, mine) => {
    serve(doctorWorld(mine, [notice(p2, 'f-doctor')]))
    show('instructed', ['physician'])
    for (const scope of ['自分が指示した（1件）', '閉じたもの', '医師の対応待ち（0件）', '自分が指示した（1件）']) {
      await screen.findByRole('button', { name: '知らせ（1件）' })
      fireEvent.click(range(scope))
      await waitFor(() => expect(screen.queryByText('読み込んでいます…')).toBeNull())
      expect(line()?.textContent, scope).toContain('確かめていない知らせが 1件あります')
    }
    fireEvent.click(screen.getByRole('button', { name: '知らせを開く' }))
    const region = await screen.findByRole('region', { name: '知らせ（1件）' })
    expect(region.textContent).toContain('0000215')
    expect(region.textContent).not.toContain('0000101')
  })

  it.each([
    ['instructed', 'physician'],
    ['role', 'physician'],
    ['closed', 'nurse'],
    ['role', 'nurse'],
  ] as const)('UI-6-10 件数だけを読めないとき（範囲 %s・%s）、1行を黙って消さず、読めないことと［知らせを開く］を出す。範囲の名前でも0件と見分ける', async (scope, role) => {
    serve({ items: [row(p1, 'f-1')], notices: [notice(p2, 'f-9')], count: () => json({ status: 500 }, 500) })
    const { onCounts } = show(scope, [role])
    expect(await screen.findByText('知らせの件数を読み込めませんでした。［知らせを開く］で確かめてください。')).toBeTruthy()
    expect(range('知らせ（件数を読み込めません）')).toBeTruthy()
    expect(onCounts).toHaveBeenLastCalledWith('error')
    fireEvent.click(screen.getByRole('button', { name: '知らせを開く' }))
    expect((await screen.findByRole('region', { name: '知らせ（1件）' })).textContent).toContain('0000215')
  })

  it('範囲を切り替えて読んだ件数を、左の列にも渡す（範囲の件数と食い違わせない）', async () => {
    const world: World = { items: [row(p1, 'f-1')] }
    serve(world)
    const { onCounts } = show('role')
    await screen.findByRole('table')
    world.notices = [notice(p2, 'f-9')]
    fireEvent.click(range('閉じたもの'))
    await screen.findByRole('button', { name: '知らせ（1件）' })
    expect(onCounts).toHaveBeenLastCalledWith(expect.objectContaining({ unlinkNotices: 1 }))
  })
})

describe('HZ-579 確かめの印の順（13.6 の優先の順）', () => {
  it('検体の取り違えの疑いを、取り込めていない訂正より先に出す', async () => {
    serve({ items: [row(p1, 'f-1', { blockedCorrection: { identitySuspect: true, acknowledged: false } })] })
    show('role')
    const text = (await screen.findAllByRole('row'))[1]!.textContent
    expect(text).toMatch(/検体の取り違えの疑い.*取り込めていない訂正あり/)
  })
})

describe('FS-7・UI-7-6 失敗の後に［やめる］で窓を閉じ、読み直しで知らせが消えたときのフォーカス', () => {
  /** 送信は失敗と出るが、サーバーには記録されていた（または別の職員が記録した）ので、読み直しで f-9 が消える。 */
  async function failThenCancel(rest: Json[], ack: () => Response) {
    const world: World = { notices: [notice(p1, 'f-9'), ...rest] }
    world.ack = () => {
      world.notices = rest
      return ack()
    }
    serve(world)
    show('notices')
    const opener = (await screen.findAllByRole('button', { name: '確かめたと記録する' }))[0]!
    opener.focus()
    fireEvent.click(opener)
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await within(dialog).findByRole('alert')
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByText('読み込んでいます…')).toBeNull())
  }
  const lost = () => {
    throw new TypeError('network')
  }

  it.each([
    ['通信が切れた', lost, true],
    ['503', () => json({ status: 503 }, 503), true],
    ['409', () => json({ type: 'urn:zero:problem:lab-result-context-mismatch', status: 409 }, 409), false],
  ] as const)('%s：次の知らせがあればその［確かめたと記録する］、なければ見出しに移り、body に落ちない。分からないまま閉じたときは、記録されていたことを伝える', async (_name, ack, unsure) => {
    const said = /この知らせは、確かめたと記録されています：試験 春子（患者ID 0000101）。先に別の職員が記録していた場合は、今回のメモは残っていません。/
    await failThenCancel([notice(p2, 'f-8')], ack)
    const next = await screen.findByRole('region', { name: '知らせ（1件）' })
    expect(next.textContent).toContain('0000215')
    await waitFor(() => expect(document.activeElement).toBe(within(next).getByRole('button', { name: '確かめたと記録する' })))
    expect(screen.queryByText(said) !== null).toBe(unsure)
    cleanup()
    await failThenCancel([], ack)
    await screen.findByText('確かめていない知らせはありません。')
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { name: '対応待ち', level: 1 })))
  })

  it('読み直しの間に職員が別の場所へフォーカスを移していたら、奪わない', async () => {
    let release: (() => void) | undefined
    const world: World = { notices: [notice(p1, 'f-9'), notice(p2, 'f-8')], ack: lost }
    serve(world)
    show('notices')
    const opener = (await screen.findAllByRole('button', { name: '確かめたと記録する' }))[0]!
    opener.focus()
    fireEvent.click(opener)
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await within(dialog).findByRole('alert')
    world.notices = [notice(p2, 'f-8')]
    const hold = new Promise<void>((r) => {
      release = r
    })
    world.list = async () => {
      await hold
      return json({ totalCount: 0, correctionMarkCount: 0, blockedCorrectionCount: 0, specimenDoubtCount: 0, unlinkNoticeCount: 1, items: [], unlinkNotices: world.notices })
    }
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    const reread = screen.getByRole('button', { name: '一覧を読み直す' })
    reread.focus()
    release?.()
    await screen.findByRole('region', { name: '知らせ（1件）' })
    await act(async () => {})
    expect(document.activeElement).toBe(reread)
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
  const other = /先に別の職員が確かめたと記録していました：試験 春子（患者ID 0000101）。今回のメモは残っていません。/

  it.each([
    ['other-staff', other],
    ['self-earlier', /あなたが先に確かめたと記録しています：試験 春子（患者ID 0000101）。今回のメモは残っていません。/],
    ['応答にない', /確かめたと記録されています：試験 春子（患者ID 0000101）。先に別の職員が記録していた場合は、今回のメモは残っていません。/],
  ])('先に記録があったとき（最初に送って 200。ackedBy が %s）は、記録したと言わず、誰の記録かと、メモが残っていないことを伝える', async (ackedBy, text) => {
    serve({ notices: [notice(p1, 'f-9')], ack: () => json({ ackedBy }, 200) })
    const { onCounts } = show('notices')
    const before = onCounts.mock.calls.length
    fireEvent.click(within(await openDialog()).getByRole('button', { name: '記録する' }))
    expect(await screen.findByText(text)).toBeTruthy()
    expect(document.body.textContent).not.toMatch(/記録しました/)
    await waitFor(() => expect(onCounts.mock.calls.length).toBeGreaterThan(before))
  })

  it.each([
    ['other-staff', other, false],
    ['this-request', /知らせを確かめたと記録しました：試験 春子（患者ID 0000101）/, true],
  ])('最初の送信が失敗した後の送り直しが 200 のとき、ackedBy が %s なら、その記録のことを伝える（別の職員の記録を、自分が記録したと言わない）', async (ackedBy, text, done) => {
    let first = true
    serve({
      notices: [notice(p1, 'f-9')],
      ack: () => {
        if (first) {
          first = false
          return json({ status: 503 }, 503)
        }
        return json({ ackedBy }, 200)
      },
    })
    show('notices')
    const dialog = await openDialog()
    fireEvent.change(within(dialog).getByRole('textbox', { name: /メモ/ }), { target: { value: '訂正の連絡が要る' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await within(dialog).findByRole('alert')
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    expect(await screen.findByText(text)).toBeTruthy()
    expect(/記録しました/.test(document.body.textContent)).toBe(done)
  })

  it('送信中と送り直しの間は、メモを変えられない（書き足した分が送られずに消えない）', async () => {
    const answers: ((r: Response) => void)[] = []
    serve({ notices: [notice(p1, 'f-9')], ack: () => new Promise<Response>((r) => answers.push(r)) })
    show('notices')
    const dialog = await openDialog()
    const memo = () => within(dialog).getByRole<HTMLTextAreaElement>('textbox', { name: /メモ/ })
    expect(memo().readOnly).toBe(false)
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(answers).toHaveLength(1))
    expect(memo().readOnly).toBe(true)
    answers[0]!(json({ status: 503 }, 503))
    await within(dialog).findByRole('alert')
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(answers).toHaveLength(2))
    expect(memo().readOnly).toBe(true)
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
  const session: Session = { userId: 'dev-nurse', displayName: '架空 美咲', roles: ['nurse'], permissions: ['lab_result.respond'], idleTimeoutSeconds: 600, environment: null }

  it('選んだ指示がこの患者の並びになければ、ほかの指示を代わりに開かずに知らせる。フォーカスは body に落とさない', async () => {
    const calls = serve({ list: () => json({ patientId: 'p-1', openCount: 1, reports: [{ reportId: 'r-1', followUps: [{ followUpId: 'f-1', name: '電話で連絡', state: 'pending', instructedAt: '2026-12-16T01:20:00+00:00', linkUnlinked: null, specimenDoubt: null }] }] }) })
    render(<LabFollowUpsScreen patient={p1 as unknown as PatientDetail} session={session} initialFollowUpId="f-gone" />)
    expect(await screen.findByText(/一覧で選んだ対応は、この患者の対応の並びにありません/)).toBeTruthy()
    await act(async () => {})
    expect(calls.map((c) => c.url)).toEqual(['/api/patients/p-1/lab-followups'])
    expect(document.activeElement).toBe(screen.getByRole('group', { name: '結果への対応' }))
  })
})
