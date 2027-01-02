// #536（検査結果への対応の指示と記録。リスクA）の受入テストのうち、画面の約束 FS-1〜FS-3・FS-5・FS-6・FS-8（LF2 結果への対応の詳細）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者・架空の検査だけを使う。
// 設計：docs/specs/lab-result-followups.md の 13.4（LF2）、13.6（確かめが要る場合の見せ方）、13.9（状態ごとの表示）、13.12 の FS-1〜FS-8、7.1・7.4（応答の形）。
// 試験の名前に FS の番号を入れる。確かめていないもの：FS-1・FS-2 の電話番号の読み（基本情報の読みの道が設計メモにない）、FS-4（一覧 LF1）、FS-7（フォーカス）、
// V-10〜V-13・K-11〜K-13（通し試験。PR 本文の「確かめていないこと」）。
//
// 部品の名前は設計メモにないので推測した（実装の PR で、実装者が下の DETAIL の道・名前と props・応答の形に合わせてよい。合わせ込みはこのファイルの先頭の定数と fixture の関数だけで済むようにした）：
// H1 LF2 は web/src/labFollowUps/LabFollowUpDetail.tsx の LabFollowUpDetail。props に開いている患者 patient（PatientDetail）・session・followUpId を受ける。
//    実装がまだないので、型検査とほかの試験を壊さないよう、部品は道を変数にした動的な import で読む（実装の後は静的な import に直してよい）。
// H2 7.4 の応答は先頭に patientId、7.1 の項目（followUpId・state・memo・code・name・correctionMark・blockedCorrection・reportReviewState・linkUnlinked・
//    contactedPatient・correctionValuesWithheld）。値の並べの項目名は決まっていないので correctionValues（items[]：itemName・beforeValue・afterValue・resultId）と置いた。
//    画面は 7.2（指示の並び）も読みうるので、7.2 の道には指示1件の応答を返す。
// H3 書き込みの道は 7.5 のとおり（POST /api/lab-followups/{id}/actions）。押せない理由・知らせの文は 13.6・13.13 の主な文言。
import { act, cleanup, configure, fireEvent, render, screen, waitFor } from '@testing-library/react'
import type { ReactElement } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type DetailProps = { patient: PatientDetail; session: Session; followUpId: string }
type Detail = (props: DetailProps) => ReactElement

const DETAIL = { path: './LabFollowUpDetail', exportName: 'LabFollowUpDetail' }

async function load(): Promise<Detail> {
  const mod = (await import(/* @vite-ignore */ DETAIL.path)) as Record<string, Detail | undefined>
  const panel = mod[DETAIL.exportName]
  if (!panel) throw new Error(`${DETAIL.path} に ${DETAIL.exportName} がありません`)
  return panel
}

const nurse: Session = {
  userId: 'dev-nurse',
  displayName: '架空 看子',
  roles: ['nurse'],
  permissions: ['patient.basic.read', 'record_history.read', 'lab_result.respond'],
  idleTimeoutSeconds: 600, environment: null,
}

const clerk: Session = {
  userId: 'dev-clerk',
  displayName: '架空 花子',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'lab_result.respond'],
  idleTimeoutSeconds: 600, environment: null,
}

const p1 = {
  patientId: 'p-1',
  patientNumber: '0000215',
  name: '架空　夏男',
  nameKana: 'カクウ　ナツオ',
  birthDate: '1961-07-02',
  sex: 'male',
  age: 65,
  hasSameKana: true,
  hasActiveIdentityLink: false,
} as unknown as PatientDetail

const p2 = { ...p1, patientId: 'p-2', patientNumber: '0000216', birthDate: '1961-07-03' } as unknown as PatientDetail

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

type FollowUp = Record<string, unknown>

/** 7.4 の応答（H2）。値は日付・番号と重ならない形（PR #935 のセキュリティ R3）。 */
function followUp(over: FollowUp = {}): FollowUp {
  return {
    patientId: 'p-1',
    followUpId: 'f-1',
    reportId: 'r-1',
    linkNo: 1,
    reviewId: 'rv-1',
    kindId: 'k-phone',
    code: 'phone',
    name: '電話で連絡',
    handling: 'contact',
    assigneeRole: 'nurse',
    memo: '架空のメモ：受診を勧める',
    instructedBy: { staffId: 'd-1', displayName: '架空 一郎' },
    instructedAt: '2026-12-16T06:05:00Z',
    state: 'pending',
    attemptCount: 0,
    lastAttempt: null,
    completion: null,
    withdrawal: null,
    linkUnlinked: null,
    correctionMark: null,
    blockedCorrection: null,
    specimenDoubt: null, // #1169（6.6b）。疑いがなくても項目は必ずある
    reportReviewState: 'reviewed',
    contactedPatient: null,
    unlinkAcked: null,
    correctionValuesWithheld: false,
    actions: [],
    ...over,
  }
}

const correctionMark = { correctionId: 'c-2', importedAt: '2026-12-17T00:12:00Z', changedItemNames: ['HbA1c'] }
const correctionValues = { items: [{ itemName: 'HbA1c', beforeValue: '7.43', afterValue: '9.37', unit: '%', resultId: 'res-v2' }] }

type Call = { url: string; method: string; body: Record<string, unknown> | null }
type Handler = (url: string, method: string, body: Record<string, unknown> | null) => Response | Promise<Response | undefined> | undefined

function serve(handler: Handler) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ url, method, body })
      const r = await handler(url, method, body)
      if (r !== undefined) return r
      return json({ type: 'about:blank', status: 404 }, 404)
    }),
  )
  return calls
}

const isDetail = (url: string, patientId: string, id = 'f-1') => url.startsWith(`/api/patients/${patientId}/lab-followups/${id}`)
const isPatientList = (url: string, patientId: string) => url === `/api/patients/${patientId}/lab-followups` || url.startsWith(`/api/patients/${patientId}/lab-followups?`)

/** 7.4 と 7.2 を同じ指示で返す。 */
function serveDetail(body: FollowUp, patientId = 'p-1') {
  return serve((url) => {
    if (isDetail(url, patientId)) return json(body)
    if (isPatientList(url, patientId)) return json({ patientId, openCount: 1, openExplainAtVisitCount: 0, reports: [{ reportId: 'r-1', followUps: [body] }] })
    return undefined
  })
}

const settle = (ms = 50) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('FS-1・FS-2：詳細の応答の patientId が開いている患者と違えば出さず、切り替えの前に頼んだ遅れた応答を捨てる（HZ-570・HZ-007）', () => {
  it('FS1_7.4 の応答の patientId が開いている患者と違えば「結果への対応を読み込めませんでした」にし、その指示のメモを出さない', async () => {
    serve((url) => {
      if (isDetail(url, 'p-1')) return json(followUp({ patientId: 'p-2', memo: '別の患者のメモ' }))
      if (isPatientList(url, 'p-1')) return json({ patientId: 'p-2', openCount: 1, openExplainAtVisitCount: 0, reports: [] })
      return undefined
    })
    const Detail = await load()
    render(<Detail patient={p1} session={nurse} followUpId="f-1" />)
    expect(await screen.findByText(/結果への対応を読み込めませんでした/)).toBeTruthy()
    await settle()
    expect(screen.queryByText(/別の患者のメモ/)).toBeNull()
  })

  it('FS2_P1 の詳細の応答が遅れて、P1′ に切り替えた後に届いても、P1 のメモを P1′ の画面に出さない', async () => {
    let release: (() => void) | undefined
    const late = new Promise<void>((r) => {
      release = r
    })
    serve(async (url) => {
      if (isDetail(url, 'p-1')) {
        await late
        return json(followUp({ memo: 'P1 のメモ（遅れて届いた）' }))
      }
      if (isPatientList(url, 'p-1')) return json({ patientId: 'p-1', openCount: 1, openExplainAtVisitCount: 0, reports: [] })
      if (isDetail(url, 'p-2', 'f-2')) return json(followUp({ patientId: 'p-2', followUpId: 'f-2', memo: 'P1′ のメモ' }))
      if (isPatientList(url, 'p-2')) return json({ patientId: 'p-2', openCount: 1, openExplainAtVisitCount: 0, reports: [] })
      return undefined
    })
    const Detail = await load()
    const view = render(<Detail patient={p1} session={nurse} followUpId="f-1" />)
    await settle()
    view.rerender(<Detail patient={p2} session={nurse} followUpId="f-2" />)
    expect(await screen.findByText(/P1′ のメモ/)).toBeTruthy()
    release?.()
    await settle(100)
    expect(screen.queryByText(/P1 のメモ（遅れて届いた）/)).toBeNull()
    expect(screen.getByText(/P1′ のメモ/)).toBeTruthy()
  })
})

describe('FS-3：記録の要求の patientId は開いている患者（HZ-570）', () => {
  it('FS3_連絡の試みを記録すると、要求の patientId が開いている患者で、指示の ID の道に送る', async () => {
    const body = followUp()
    const calls = serve((url, method) => {
      if (method === 'GET' && isDetail(url, 'p-1')) return json(body)
      if (method === 'GET' && isPatientList(url, 'p-1')) return json({ patientId: 'p-1', openCount: 1, openExplainAtVisitCount: 0, reports: [{ reportId: 'r-1', followUps: [body] }] })
      if (method === 'POST' && url === '/api/lab-followups/f-1/actions') return json({ state: 'unreached', attemptCount: 1 }, 201)
      return undefined
    })
    const Detail = await load()
    render(<Detail patient={p1} session={nurse} followUpId="f-1" />)
    // 結果には既定を置かない（13.4 の4）。「つながらなかった」を選んで記録する
    const result = await screen.findByLabelText(/結果/)
    fireEvent.change(result, { target: { value: 'not_reached' } })
    fireEvent.click(screen.getByRole('button', { name: '連絡の試みを記録する' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST')).toBe(true))
    const post = calls.find((c) => c.method === 'POST')!
    expect(post.url).toBe('/api/lab-followups/f-1/actions')
    expect(post.body?.patientId).toBe('p-1')
    expect(post.body?.entryKind).toBe('attempt')
    expect(post.body?.result).toBe('not_reached')
  })

  it('FS3_結果を選ぶ前は［連絡の試みを記録する］で何も送らない（結果に既定を置かない）', async () => {
    const calls = serveDetail(followUp())
    const Detail = await load()
    render(<Detail patient={p1} session={nurse} followUpId="f-1" />)
    const button = await screen.findByRole('button', { name: '連絡の試みを記録する' })
    fireEvent.click(button)
    await settle()
    expect(calls.some((c) => c.method === 'POST')).toBe(false)
  })
})

describe('FS-5：取り消された結び付けの指示に、値・印・結果を開く操作を出さない（HZ-528）', () => {
  it('FS5_linkUnlinked のある指示では、値・「結果が訂正された」・取り込めていない訂正・［この報告の結果を開く］を出さず、中止の文を出す', async () => {
    serveDetail(
      followUp({
        state: 'stopped_by_unlink',
        linkUnlinked: { unlinkedAt: '2026-12-17T01:00:00Z', unlinkedBy: { staffId: 's-9', displayName: '架空 花子' }, reason: '別の患者の結果だった' },
        reportReviewState: null,
        contactedPatient: true,
        actions: [{ actionId: 'a-1', entryKind: 'attempt', occurredAt: '2026-12-16T07:20:00Z', method: 'phone', result: 'reached' }],
      }),
    )
    const Detail = await load()
    render(<Detail patient={p1} session={nurse} followUpId="f-1" />)
    expect(await screen.findByText(/結び付けの取消により中止/)).toBeTruthy()
    expect(screen.getByText(/この患者に、別の患者の結果を伝えた可能性があります/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'この報告の結果を開く' })).toBeNull()
    expect(screen.queryByText(/結果が訂正された/)).toBeNull()
    expect(screen.queryByText(/取り込めていない訂正/)).toBeNull()
    expect(screen.queryByRole('button', { name: '対応済みにする' })).toBeNull()
  })
})

describe('FS-6：押せない理由が、当てはまるものすべて出る（13.6）', () => {
  it('FS6_取り違えの疑い・結果が訂正された・医師の確認待ちが重なると、3つの知らせと押せない理由がすべて出て、［対応済みにする］は押せない', async () => {
    serveDetail(
      followUp({
        correctionMark,
        correctionValues,
        reportReviewState: 'pending-corrected',
        blockedCorrection: { latestRejectedAt: '2026-12-17T02:00:00Z', reason: 'identity-changed', count: 1, identitySuspect: true, acknowledged: false },
      }),
    )
    const Detail = await load()
    render(<Detail patient={p1} session={nurse} followUpId="f-1" />)
    expect(await screen.findByText(/検体の取り違えの疑いがあります。この結果を伝えないでください/)).toBeTruthy()
    expect(screen.getByText(/結果が訂正されました/)).toBeTruthy()
    expect(screen.getAllByText(/医師が訂正後の値をまだ確認していません/).length).toBeGreaterThan(0)
    expect(screen.getByText('検体の取り違えの疑いが消えるまで、対応済みにできません。')).toBeTruthy()
    expect(screen.getByText('医師が訂正後の値を確認し直すまで、対応済みにできません。')).toBeTruthy()
    expect(screen.getByText('先に［訂正後の値を見たと記録する］を押してください。')).toBeTruthy()
    expect((screen.getByRole('button', { name: '対応済みにする' }) as HTMLButtonElement).disabled).toBe(true)
  })
})

describe('FS-8：医事職員の画面に訂正の値と［訂正後の値を見たと記録する］を出さない（HZ-573。6.6 の8）', () => {
  it('FS8_correctionValuesWithheld が真の応答では、値の表と記録の操作を出さず、医事職員の知らせと押せない理由を出す（開いた指示）', async () => {
    serveDetail(followUp({ assigneeRole: 'clerk', code: 'clerk_phone', name: '受付から電話', correctionMark, correctionValuesWithheld: true }))
    const Detail = await load()
    render(<Detail patient={p1} session={clerk} followUpId="f-1" />)
    expect(await screen.findByText(/訂正後の値は、医事職員の画面には出ません。看護師か医師に、訂正後の値を見たと記録するよう頼んでください。/)).toBeTruthy()
    expect(screen.getByText('看護師か医師が訂正後の値を見たと記録するまで、対応済みにできません。')).toBeTruthy()
    expect(screen.getByText(/医師が指示を取り下げて、指示し直すこともあります。/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: '訂正後の値を見たと記録する' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'この報告の結果を開く' })).toBeNull()
    expect(screen.queryByText(/9\.37/)).toBeNull()
    expect((screen.getByRole('button', { name: '対応済みにする' }) as HTMLButtonElement).disabled).toBe(true)
  })

  it('FS8_閉じた指示に訂正の印が付いたとき、医事職員の見出しは「伝えた後に、結果が訂正されました。」で、値の表を出さない', async () => {
    serveDetail(
      followUp({
        assigneeRole: 'clerk',
        state: 'completed',
        completion: { occurredAt: '2026-12-16T02:20:00Z', method: 'phone', encounterId: null, recordedBy: { staffId: 's-9', displayName: '架空 花子' } },
        correctionMark,
        correctionValuesWithheld: true,
      }),
    )
    const Detail = await load()
    render(<Detail patient={p1} session={clerk} followUpId="f-1" />)
    expect(await screen.findByText(/伝えた後に、結果が訂正されました。/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: '訂正後の値を見たと記録する' })).toBeNull()
    expect(screen.queryByText(/9\.37/)).toBeNull()
  })

  it('FS8_同じ指示を看護師が開くと（correctionValuesWithheld が偽）、訂正の前後の値と［訂正後の値を見たと記録する］が出る', async () => {
    serveDetail(followUp({ correctionMark, correctionValues }))
    const Detail = await load()
    render(<Detail patient={p1} session={nurse} followUpId="f-1" />)
    expect(await screen.findByRole('button', { name: '訂正後の値を見たと記録する' })).toBeTruthy()
    expect(screen.getByText(/9\.37/)).toBeTruthy()
    expect(screen.getByText(/7\.43/)).toBeTruthy()
  })
})
