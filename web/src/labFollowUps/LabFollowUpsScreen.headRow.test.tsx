// #1415：結果への対応（LF2）の見出しの行の、記録の後の種類・状態（実装者の試験。受入テストは web/src/shell/labFrame.acceptance.test.tsx）。
// 臨床安全の実装前の確かめの推奨2件（PR #1570）：
// - 誤記の印を付けた後に、見出しの行の状態が「対応済み」のまま残らず、開いた状態に戻る（HZ-571）
// - 記録の後の読み直しに失敗したとき、見出しの行と「最新の内容は読み込めていません。」の知らせが残る
// 架空の患者・架空の検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { LabFollowUpsScreen } from './LabFollowUpsScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const nurse: Session = {
  userId: 'dev-nurse',
  displayName: '架空 看子',
  roles: ['nurse'],
  permissions: ['patient.basic.read', 'record_history.read', 'lab_result.respond'],
  idleTimeoutSeconds: 600, environment: null,
}

const patient = { patientId: 'p-1', patientNumber: '0000215', name: '架空　夏男', nameKana: 'カクウ　ナツオ', birthDate: '1961-07-02', sex: 'male', age: 65, hasSameKana: true } as unknown as PatientDetail

type Json = Record<string, unknown>

const staff = { staffId: 's-1', displayName: '架空 看子' }
const completion = { actionId: 'a-7', entryKind: 'completion', occurredAt: '2026-12-17T04:20:00Z', method: 'phone', recordedBy: staff, recordedAt: '2026-12-17T04:20:30Z' }
const attempt = { actionId: 'a-8', entryKind: 'attempt', occurredAt: '2026-12-17T04:00:00Z', method: 'phone', result: 'not_reached', recordedBy: staff, recordedAt: '2026-12-17T04:01:00Z' }

function followUp(over: Json = {}): Json {
  return {
    patientId: 'p-1', followUpId: 'f-1', code: 'phone', name: '電話で連絡', assigneeRole: 'nurse', memo: '架空のメモ：受診を勧める',
    instructedBy: { staffId: 'd-1', displayName: '架空 一郎' }, instructedAt: '2026-12-16T06:05:00Z', collectedOn: '2026-12-14', itemNames: 'HbA1c',
    state: 'pending', attemptCount: 0, completion: null, withdrawal: null, linkUnlinked: null, correctionMark: null, blockedCorrection: null, specimenDoubt: null,
    toldPatient: false, toldAt: null, toldMethod: null, reportReviewState: 'reviewed', contactedPatient: null, unlinkAcked: null, correctionValuesWithheld: false, actions: [],
    ...over,
  }
}

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

/** 偽のサーバー。now は今のサーバーの中身、failDetail の間は詳細の読みだけが失敗する。記録すると after になる。 */
function serve(now: Json, after: Json) {
  const server = { now, failDetail: false, posts: [] as Json[] }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if ((init?.method ?? 'GET') === 'POST') {
        server.posts.push(JSON.parse(String(init?.body)) as Json)
        server.now = after
        return json({ actionId: 'a-9', followUpId: 'f-1', state: after.state, attemptCount: after.attemptCount }, 201)
      }
      if (url.startsWith('/api/patients/p-1/lab-followups/f-1')) return server.failDetail ? json({ type: 'about:blank', status: 503 }, 503) : json(server.now)
      if (url.startsWith('/api/patients/p-1/lab-followups')) return json({ patientId: 'p-1', openCount: 1, openExplainAtVisitCount: 0, reports: [{ reportId: 'r-1', collectedOn: '2026-12-14', followUps: [server.now] }] })
      return json({ type: 'about:blank', status: 404 }, 404)
    }),
  )
  return server
}

/** 見出しの行（h1 のある行）。中の文字と操作だけを読む。 */
const headRow = () => screen.getByRole('heading', { level: 1 }).parentElement!
const inHead = (text: string) => within(headRow()).queryByText(text)

async function open() {
  render(<LabFollowUpsScreen patient={patient} session={nurse} onBackToList={() => undefined} />)
  await waitFor(() => expect(inHead('電話で連絡')).toBeTruthy())
  expect(headRow().textContent).toContain('0000215')
  expect(headRow().textContent).toContain('架空　夏男')
}

async function markMistake() {
  fireEvent.click(screen.getByRole('button', { name: '誤記の印を付ける' }))
  const dialog = await screen.findByRole('dialog')
  fireEvent.change(within(dialog).getByLabelText(/誤記の理由/), { target: { value: '別の患者の電話の記録だった' } })
  fireEvent.click(within(dialog).getByRole('button', { name: '誤記の印を付ける' }))
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
}

const completed = () => followUp({ state: 'completed', completion: { occurredAt: completion.occurredAt, method: 'phone' }, actions: [completion] })
const reopened = () => followUp({ actions: [{ ...completion, retraction: { note: '別の患者の電話の記録だった', recordedBy: staff, recordedAt: '2026-12-17T05:00:00Z' } }] })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1415・HZ-571：記録の後、見出しの行の状態が今の状態に替わる', () => {
  it('対応済みの記録に誤記の印を付けると、見出しの行の「対応済み」が「対応待ち」に戻り、［対応済みにする］がまた出る。フォーカスはページの外に落ちない', async () => {
    const server = serve(completed(), reopened())
    await open()
    expect(inHead('対応済み')).toBeTruthy()
    expect(screen.queryByRole('button', { name: '対応済みにする' })).toBeNull()

    await markMistake()
    expect(server.posts).toMatchObject([{ patientId: 'p-1', entryKind: 'retraction', retractsActionId: 'a-7' }])
    await waitFor(() => expect(inHead('対応待ち')).toBeTruthy())
    expect(inHead('対応済み'), '誤記の印を付けた後も、見出しの行に「対応済み」が残った').toBeNull()
    expect(screen.getByRole('button', { name: '対応済みにする' })).toBeTruthy()
    await waitFor(() => expect(document.activeElement).not.toBe(document.body))
  })

  it('連絡がつかない試みを記録すると、見出しの行が「対応待ち」から「連絡がつかず残す」に替わる', async () => {
    serve(followUp(), followUp({ state: 'unreached', attemptCount: 1, actions: [attempt] }))
    await open()
    expect(inHead('対応待ち')).toBeTruthy()
    const room = () => [...headRow().querySelectorAll('[data-head-room]')].map((r) => r.outerHTML)
    const before = room()
    fireEvent.change(screen.getByLabelText('結果'), { target: { value: 'not_reached' } })
    fireEvent.click(screen.getByRole('button', { name: '連絡の試みを記録する' }))
    await waitFor(() => expect(inHead('連絡がつかず残す')).toBeTruthy())
    expect(inHead('対応待ち')).toBeNull()
    // 長い状態に替わっても、見出しの行に取ってある場所は同じ（記録のボタンも指示の並びも動かない。HZ-570）
    expect(before.length).toBeGreaterThan(0)
    expect(room()).toEqual(before)
  })
})

describe('#1415：記録の後の読み直しに失敗したとき', () => {
  it('見出しの行（患者ID・氏名・種類・前に読んだ状態）は残り、「最新の内容は読み込めていません。［読み直す］を押してください。」が出る。［読み直す］で見出しの行の状態が今のものに替わり、フォーカスはページの外に落ちない', async () => {
    const server = serve(completed(), reopened())
    await open()
    server.failDetail = true
    await markMistake()
    expect(await screen.findByText(/誤記の印を付けました.*最新の内容は読み込めていません。［読み直す］を押してください。/)).toBeTruthy()
    expect(headRow().textContent).toContain('0000215')
    expect(headRow().textContent).toContain('架空　夏男')
    expect(inHead('電話で連絡')).toBeTruthy()
    // 前に読んだ状態のまま。古いことは上の知らせが言う
    expect(inHead('対応済み')).toBeTruthy()

    server.failDetail = false
    const again = screen.getByRole('button', { name: '読み直す' })
    again.focus()
    fireEvent.click(again)
    await waitFor(() => expect(inHead('対応待ち')).toBeTruthy())
    expect(inHead('対応済み')).toBeNull()
    await act(async () => {})
    expect(document.activeElement).not.toBe(document.body)
  })
})

describe('#1415・HZ-570・HZ-574：見出しの行の場所取りと、開いている指示の件数（PR #1574 のレビューの直し）', () => {
  const doctor: Session = { ...nurse, userId: 'dev-doctor', displayName: '架空 一郎', roles: ['physician'], permissions: [...nurse.permissions, 'lab_result.confirm'] }
  const list = [
    followUp({ followUpId: 'f-1', name: '電話で連絡' }),
    followUp({ followUpId: 'f-2', name: '受診の案内', state: 'unreached' }),
    followUp({ followUpId: 'f-3', name: '受診時に説明', state: 'withdrawn', withdrawal: { withdrawnAt: '2026-12-17T05:00:00Z', reason: '架空の理由' } }),
    followUp({ followUpId: 'f-4', name: '手紙で連絡', state: 'completed', linkUnlinked: null }),
  ]
  const rooms = () => [...headRow().querySelectorAll('[data-head-room]')]
  /** first：最初に開く指示の種類。initial：一覧の行から開いたときの指示。記録（POST）すると、1件目が対応済みになる。 */
  const show = async (session: Session, { first = '電話で連絡', initial = null }: { first?: string; initial?: string | null } = {}) => {
    let now = list
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        if (init?.method === 'POST') {
          now = list.map((f) => (f.followUpId === 'f-1' ? { ...f, ...completed(), followUpId: 'f-1' } : f))
          return json({ followUpId: 'f-1', state: 'completed' }, 201)
        }
        const one = now.find((f) => String(input).startsWith(`/api/patients/p-1/lab-followups/${String(f.followUpId)}`))
        return json(one ?? { patientId: 'p-1', openCount: 2, openExplainAtVisitCount: 0, reports: [{ reportId: 'r-1', collectedOn: '2026-12-14', followUps: now }] })
      }),
    )
    render(<LabFollowUpsScreen patient={patient} session={session} initialFollowUpId={initial} onBackToList={() => undefined} />)
    await waitFor(() => expect(inHead(first)).toBeTruthy())
  }
  /** 指示の並びの行（種類と状態）と、［閉じたものを表示］。 */
  const rows = () => within(screen.getByRole('navigation', { name: '指示の並び' })).getAllByRole('button').map((b) => b.textContent!.split('　指示 ')[0])
  const choose = async (name: string) => {
    fireEvent.click(screen.getByRole('button', { name: new RegExp(`^${name}`) }))
    await waitFor(() => expect(inHead(name)).toBeTruthy())
  }

  it('HZ-570：対応済みにした指示の行は、別の指示を選んでも並びから消えず、行の順も変わらない。まだ出していない閉じた指示は［閉じたものを表示］の後に出る', async () => {
    await show(nurse)
    fireEvent.click(screen.getByRole('button', { name: '対応済みにする' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText('伝えた方法'), { target: { value: 'phone' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '対応済みにする' }))
    const after = ['受診の案内　連絡がつかず残す', '電話で連絡　対応済み', '閉じたものを表示']
    await waitFor(() => expect(rows()).toEqual(after))
    await choose('受診の案内')
    expect(rows(), '別の指示を選んだら、対応済みにした指示の行が消えた').toEqual(after)
    fireEvent.click(screen.getByRole('button', { name: '閉じたものを表示' }))
    expect(rows()).toEqual(['受診の案内　連絡がつかず残す', '電話で連絡　対応済み', '受診時に説明　取り下げ', '手紙で連絡　対応済み'])
  })

  it('HZ-570：一覧の行から開いた閉じた指示の行は、別の指示を選んでも並びから消えない', async () => {
    await show(nurse, { first: '手紙で連絡', initial: 'f-4' })
    const opened = ['電話で連絡　対応待ち', '受診の案内　連絡がつかず残す', '手紙で連絡　対応済み', '閉じたものを表示']
    expect(rows()).toEqual(opened)
    await choose('電話で連絡')
    expect(rows(), '別の指示を選んだら、閉じた指示の行が消えた').toEqual(opened)
  })

  it('件数は、対応待ちと連絡がつかず残すだけを数える（取り下げ・対応済みを数えない）。閉じたものを表示しても変わらない', async () => {
    await show(doctor)
    const nav = screen.getByRole('navigation', { name: '指示の並び' })
    expect(within(nav).getByText('開いている指示 2件')).toBeTruthy()
    fireEvent.click(within(nav).getByRole('button', { name: '閉じたものを表示' }))
    expect(within(nav).getAllByRole('button')).toHaveLength(4)
    expect(within(nav).getByText('開いている指示 2件')).toBeTruthy()
  })

  it.each([
    ['医師', doctor, 1],
    ['看護師', nurse, 0],
  ] as const)('%s：見えない場所取りは、選んだ指示によらず同じで、画面の文字・読み上げ・押せるボタンに、選んでいない指示の種類・状態・［指示を取り下げる］を足さない', async (_, session, withdraws) => {
    await show(session)
    const before = rooms().map((r) => r.outerHTML)
    expect(before.length).toBeGreaterThan(0)
    for (const r of rooms()) {
      expect(r.getAttribute('aria-hidden')).toBe('true')
      expect(r.textContent).toBe('')
    }
    expect(within(headRow()).queryAllByRole('button', { name: '指示を取り下げる' })).toHaveLength(withdraws)
    expect(inHead('受診の案内')).toBeNull()

    fireEvent.click(screen.getByRole('button', { name: /^受診の案内/ }))
    // 読み込み中：前の指示のものは消えるが、場所は同じ
    expect(inHead('電話で連絡')).toBeNull()
    expect(rooms().map((r) => r.outerHTML)).toEqual(before)
    await waitFor(() => expect(inHead('受診の案内')).toBeTruthy())
    expect(rooms().map((r) => r.outerHTML)).toEqual(before)
  })
})
