// #545（M3-16 受付一覧の残り。リスクA）の画面の受入テスト（実装前）。テスト担当が実装より先に、実装者とは独立に書いた。
// PR #906 の臨床安全の実装前の確かめ（足りない 3）を受けて足した。
// 照らしたもの：docs/specs/reception-list-remaining.md の 7.1〜7.4（API の形）、13節、14.3〜14.8（画面の設計）、14.15 の V-RL-01・02・04・08・10・11、
// 12.1 の最後の段落（HZ-165：15秒ごとの読み直しと操作の後の読み直しが逆の順に届いても、新しい一覧を古い応答で上書きしない）。
// 偽の API で確かめる（jsdom）。14.15 は「通し試験」としているが、画面の幅・px は jsdom で測れないので、ここでは表示の中身・順・押せる状態・送った本文だけを確かめる。
// 幅・高さに関わる主張（V-RL-03・05・06・07 の見た目、V-RL-11 の V-02 の欄の行数）は、この試験の範囲の外（実装の PR の通し試験と撮影）。
// 試験の名前の V-RL の ID は、その主張のうち expect で確かめた範囲だけを名乗る（docs/specs/ux-design-quality.md 4.2）。
// 実装の細部で設計メモに書いていないもの（推測した点。実装のときに名前を合わせる）：
//   (a) 戻す窓の role は dialog、名前は見出しの「受付の状態を戻す」。理由の欄はラベル「戻す理由」で引ける。窓の中のボタンは［やめる］［状態を戻す］［閉じる］［読み直す］。
//   (b) 窓の「この受付に残るもの」は1つの表（role table）で、行の先頭の3つのセルが 種類・状態（下書き／確定）・件数。
//   (c) 選んだ行の帯は role region「選んだ行の操作」（#819 と同じ）。帯の［状態を戻す］はボタンの名前「状態を戻す」。
//   (d) 押せない［状態を戻す］は disabled か aria-disabled="true"。
// 架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

// 受付一覧 → 窓、受付一覧 → 診察画面の往復は、混んだ CI で既定の待ちを超えうる（exam.test.tsx と同じ）。中身は待ち時間に頼らない。
configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '試験 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

function problem(status: number, type: string, extra: Record<string, unknown> = {}) {
  return json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
}

function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female' }

// 取り違えやすい組：同じ読みの2人（花子・華子）、同じ読みで生年月日だけ違う2人（太郎・太朗）。
const taro: Patient = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' }
const taro2: Patient = { patientId: 'p-2', patientNumber: '12357', name: '試験　太朗', nameKana: 'シケン　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male' }
const hanako: Patient = { patientId: 'p-3', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' }
const hanako2: Patient = { patientId: 'p-4', patientNumber: '12373', name: '試験　華子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-03', age: 36, sex: 'female' }
const jiro: Patient = { patientId: 'p-5', patientNumber: '12381', name: '試験　次郎', nameKana: 'シケン　ジロウ', birthDate: '1960-07-07', age: 66, sex: 'male' }
const saburo: Patient = { patientId: 'p-6', patientNumber: '12398', name: '試験　三郎', nameKana: 'シケン　サブロウ', birthDate: '1955-03-03', age: 71, sex: 'male' }
const shiro: Patient = { patientId: 'p-7', patientNumber: '12404', name: '試験　四郎', nameKana: 'シケン　シロウ', birthDate: '1970-04-04', age: 56, sex: 'male' }
const all = [taro, taro2, hanako, hanako2, jiro, saburo, shiro]

/** 患者IDの7桁の表示（formatPatientNumber と同じ形）。 */
const num7 = (p: Patient) => p.patientNumber.padStart(7, '0')
/** 生年月日（年齢）の表示（formatBirth の今の書式）。 */
const birth = (p: Patient) => `${p.birthDate.replaceAll('-', '/')}（満${p.age}歳）`

const labels = {
  accepted: '受付済み',
  pre_examined: '予診済み',
  in_examination: '診察中',
  examination_finished: '診察終了',
  awaiting_billing: '会計待ち',
  settled: '会計済み',
  cancelled: '取消',
}

const notSubmitted = { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null }

const encounterIdOf = (p: Patient) => `e-${p.patientId}`

const revertTo = (to: string, operation = 'appointment.manage') => ({ to, operation, blockedBy: null })

/** 受付一覧の行（7.1 の項目を足した形）。 */
function row(p: Patient, over: Record<string, unknown> = {}) {
  return {
    encounterId: encounterIdOf(p),
    status: 'accepted',
    statusSequence: 1,
    revert: null,
    lastManualRevert: null,
    manualRevertCount: 0,
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: p.age,
    sex: p.sex,
    hasSameKana: all.some((o) => o !== p && o.nameKana === p.nameKana),
    hasActiveIdentityLink: false,
    acceptedAt: '2026-12-15T00:02:00Z',
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    billing: notSubmitted,
    recordsAllVoided: false,
    prescriptionsAllCancelled: false,
    appointmentId: null,
    labDueCount: 0,
    eligibility: 'verified',
    insuranceSelected: true,
    ...over,
  }
}

const listBody = (items: unknown[], listVersion = 'v1', serverNow = '2026-12-15T01:42:00Z') => ({
  serviceDate: '2026-12-15',
  serverNow,
  listVersion,
  statusLabels: labels,
  statusLabelsSource: 'default',
  viewerStaffId: doctor.staffId,
  items,
})

const refreshBody = (items: unknown[], listVersion: string, serverNow = '2026-12-15T01:42:15Z') => ({ changed: true, ...listBody(items, listVersion, serverNow) })

type OpenWork = { kind: string; state: 'draft' | 'finalized'; count: number }[]

/** 1件の受付の応答（7.1）。 */
function detail(p: Patient, over: Record<string, unknown> = {}) {
  return {
    encounterId: encounterIdOf(p),
    patientId: p.patientId,
    serviceDate: '2026-12-15',
    acceptedAt: '2026-12-15T00:02:00Z',
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    status: 'in_examination',
    statusSequence: 2,
    revert: revertTo('accepted'),
    manualRevertCount: 0,
    everExaminationFinished: false,
    openWork: [] as OpenWork,
    ...over,
  }
}

type Call = { method: string; url: string; body: Record<string, unknown> | null }
type Reply = () => Response | Promise<Response>

type Server = {
  /** 受付一覧の GET（人の口）の応答。先頭から使い、最後の1つを繰り返す。 */
  lists: Reply[]
  /** 読み直しの口の応答。先頭から使い、尽きたら changed: false。 */
  refreshes?: Reply[]
  /** 1件の受付の GET の応答（受付IDごと。先頭から使い、最後の1つを繰り返す）。 */
  details?: Record<string, Reply[]>
  reverts?: Reply[]
  /** 診察画面の記録の一覧（受付IDごと。既定は空）。 */
  records?: Record<string, unknown>
}

function fakeServer(server: Server) {
  const calls: Call[] = []
  let listIndex = 0
  const detailIndex: Record<string, number> = {}
  const patientDetail = (p: Patient) => ({
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: p.age,
    sex: p.sex,
    hasSameKana: false,
    hasActiveIdentityLink: false,
    demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
    postalCode: null,
    address: null,
    phone: null,
    registeredAt: '2026-12-01T00:00:00Z',
    registeredBy: doctor,
    identityLinks: [],
    pendingCorrectionReview: false,
    versions: [],
    identityLinkHistory: [],
  })
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
    calls.push({ method, url, body })
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/reception/status-labels') return json({ statusLabels: labels, statusLabelsSource: 'default' })
    if (url === '/api/encounters' && method === 'GET') {
      const next = server.lists[Math.min(listIndex, server.lists.length - 1)]
      listIndex++
      return next()
    }
    if (url.startsWith('/api/encounters/refresh')) {
      const next = server.refreshes?.shift()
      return next ? next() : json({ changed: false, listVersion: 'unchanged', serverNow: '2026-12-15T01:43:00Z' })
    }
    const revert = /^\/api\/encounters\/([^/]+)\/status-reverts$/.exec(url)
    if (revert && method === 'POST') {
      const next = server.reverts?.shift()
      return next ? next() : json({}, 500)
    }
    const records = /^\/api\/encounters\/([^/]+)\/records$/.exec(url)
    if (records && method === 'GET') {
      // 受付IDは e-<患者ID>（encounterIdOf）なので、記録の一覧の患者はそこから決める
      return json(server.records?.[records[1]] ?? { encounterId: records[1], patientId: records[1].slice(2), finalizedVersions: [], myDrafts: [], otherDrafts: [] })
    }
    const one = /^\/api\/encounters\/([^/?]+)$/.exec(url)
    if (one && method === 'GET') {
      const replies = server.details?.[one[1]]
      if (!replies || replies.length === 0) return new Response('', { status: 404 })
      const index = detailIndex[one[1]] ?? 0
      detailIndex[one[1]] = index + 1
      return replies[Math.min(index, replies.length - 1)]()
    }
    const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
    if (m && method === 'GET' && (m[2] === '' || m[2].startsWith('?'))) {
      const p = all.find((x) => x.patientId === m[1])
      return p ? json(patientDetail(p)) : json({}, 404)
    }
    return new Response('', { status: 404 })
  })
  vi.stubGlobal('fetch', fetchMock)
  return calls
}

const physicianPermissions = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view']

function session(roles: string[], permissions: string[]): Session {
  return { userId: 'dev-x', displayName: '試験 職員', roles, permissions, idleTimeoutSeconds: 600, environment: null }
}

const physician = session(['physician'], physicianPermissions)

function renderWorkspace(s: Session = physician) {
  render(<Workspace session={s} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

const navigation = () => screen.getByRole('navigation', { name: '業務の行き先' })
const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
const bodyRows = () => within(screen.getByRole('table', { name: /本日の受付/ })).getAllByRole('row').slice(1)
const rowOf = (p: Patient) => {
  const found = bodyRows().filter((r) => r.textContent?.includes(num7(p)))
  expect(found).toHaveLength(1)
  return found[0] as HTMLElement
}

async function openReception() {
  fireEvent.click(within(navigation()).getByRole('button', { name: '受付一覧' }))
  await screen.findByText(/時点の内容/)
  await act(async () => {})
}

const dialogName = '受付の状態を戻す'

/** 行を選び、帯の［状態を戻す］で窓を開く。 */
async function openRevertFor(p: Patient) {
  fireEvent.click(rowOf(p))
  await waitFor(() => expect(band().textContent).toContain(num7(p)))
  fireEvent.click(within(band()).getByRole('button', { name: '状態を戻す' }))
  return screen.findByRole('dialog', { name: dialogName })
}

const isPressable = (button: HTMLElement | null) => button !== null && !(button as HTMLButtonElement).disabled && button.getAttribute('aria-disabled') !== 'true'

/** 窓の「この受付に残るもの」の表の行（種類・状態・件数の3つ）。並びは問わない（並べ替えて返す）。 */
function openWorkRows(dialog: HTMLElement): string[][] {
  const table = within(dialog).queryByRole('table')
  if (!table) return []
  return within(table)
    .getAllByRole('row')
    .slice(1)
    .map((r) => within(r).getAllByRole('cell').slice(0, 3).map((c) => (c.textContent ?? '').trim()))
    .sort((a, b) => a.join('|').localeCompare(b.join('|')))
}

/** 窓の対象の患者が p で、ほかの患者でないこと（患者ID・氏名・カナ・生年月日と年齢を項目ごとに）。 */
function expectDialogTarget(dialog: HTMLElement, p: Patient, notThese: Patient[]) {
  const text = dialog.textContent ?? ''
  expect(text).toContain('対象の患者：')
  expect(text).toContain(num7(p))
  expect(text).toContain(p.name)
  expect(text).toContain(p.nameKana)
  expect(text).toContain(birth(p))
  for (const o of notThese) {
    expect(text).not.toContain(num7(o))
    expect(text).not.toContain(o.name)
  }
}

const NOTHING_LEFT = 'この受付に残る記録・指示・予診はありません。'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('REQ-105-2 #545 V-RL-10：戻す窓は、今開いている窓の回・受付ID・患者IDと合う応答だけを出す（HZ-158・HZ-162。14.7）', () => {
  const inExam = (p: Patient) => row(p, { status: 'in_examination', statusSequence: 2, revert: revertTo('accepted') })
  const bWork: OpenWork = [
    { kind: 'prescription', state: 'draft', count: 1 },
    { kind: 'preinterview', state: 'finalized', count: 1 },
  ]
  const bRows = [
    ['予診', '確定', '1'],
    ['処方', '下書き', '1'],
  ].sort((a, b) => a.join('|').localeCompare(b.join('|')))

  it('V-RL-10（A → B の順）：A の窓を閉じて B の窓を開き、B の応答の後に A の応答が届いても、窓の患者・残るもの・［状態を戻す］の押せる状態は B のまま', async () => {
    const lateA = deferred<Response>()
    fakeServer({
      lists: [() => json(listBody([inExam(taro), inExam(hanako)]))],
      details: { [encounterIdOf(taro)]: [() => lateA.promise], [encounterIdOf(hanako)]: [() => json(detail(hanako, { openWork: bWork }))] },
    })
    renderWorkspace()
    await openReception()

    const a = await openRevertFor(taro)
    expect(a.textContent).toContain('この受付に残るものを読み込んでいます…')
    fireEvent.click(within(a).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog', { name: dialogName })).toBeNull())

    const b = await openRevertFor(hanako)
    await waitFor(() => expect(openWorkRows(b)).toEqual(bRows))
    fireEvent.change(within(b).getByLabelText(/戻す理由/), { target: { value: '架空の理由：別の患者の受付で始めた' } })
    expect(isPressable(within(b).getByRole('button', { name: '状態を戻す' }))).toBe(true)

    await act(async () => {
      lateA.resolve(json(detail(taro, { openWork: [] })))
      await lateA.promise
    })
    await act(async () => {})

    const now = screen.getByRole('dialog', { name: dialogName })
    expectDialogTarget(now, hanako, [taro])
    expect(openWorkRows(now)).toEqual(bRows)
    expect(now.textContent).not.toContain(NOTHING_LEFT)
    expect(isPressable(within(now).getByRole('button', { name: '状態を戻す' }))).toBe(true)
  })

  it('V-RL-10（B → A の順）：B の窓を閉じて A の窓を開き、A の応答の前に B の応答が届いても、A の窓に B の残るものを出さず、A の応答で A の内容を出す', async () => {
    const lateB = deferred<Response>()
    const lateA = deferred<Response>()
    fakeServer({
      lists: [() => json(listBody([inExam(taro), inExam(hanako)]))],
      details: { [encounterIdOf(hanako)]: [() => lateB.promise], [encounterIdOf(taro)]: [() => lateA.promise] },
    })
    renderWorkspace()
    await openReception()

    const b = await openRevertFor(hanako)
    fireEvent.click(within(b).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog', { name: dialogName })).toBeNull())
    const a = await openRevertFor(taro)
    fireEvent.change(within(a).getByLabelText(/戻す理由/), { target: { value: '架空の理由：別の患者の受付で始めた' } })

    await act(async () => {
      lateB.resolve(json(detail(hanako, { openWork: bWork })))
      await lateB.promise
    })
    await act(async () => {})

    // 前の窓（B）への応答は捨てる：A の窓は読み込み中のまま、B の残るものを出さず、まだ戻させない（残るものを示さずに戻させない）
    let now = screen.getByRole('dialog', { name: dialogName })
    expectDialogTarget(now, taro, [hanako])
    expect(openWorkRows(now)).toEqual([])
    expect(now.textContent).toContain('この受付に残るものを読み込んでいます…')
    expect(isPressable(within(now).queryByRole('button', { name: '状態を戻す' }))).toBe(false)

    await act(async () => {
      lateA.resolve(json(detail(taro, { openWork: [] })))
      await lateA.promise
    })
    now = screen.getByRole('dialog', { name: dialogName })
    await waitFor(() => expect(now.textContent).toContain(NOTHING_LEFT))
    expectDialogTarget(now, taro, [hanako])
    expect(openWorkRows(now)).toEqual([])
    expect(isPressable(within(now).getByRole('button', { name: '状態を戻す' }))).toBe(true)
  })

  it('V-RL-10（患者IDだけ違う）：同じ受付の応答の患者IDが窓の対象と違えば、残るものを出さず、誤りを出して戻させない', async () => {
    const calls = fakeServer({
      lists: [() => json(listBody([inExam(taro), inExam(hanako)]))],
      details: { [encounterIdOf(hanako)]: [() => json(detail(hanako, { patientId: 'p-9', openWork: bWork }))] },
    })
    renderWorkspace()
    await openReception()

    const b = await openRevertFor(hanako)

    await within(b).findByText('この受付の内容を正しく読めませんでした。戻していません。一覧を読み直してから、もう一度選んでください。')
    expect(openWorkRows(b)).toEqual([])
    expect(b.textContent).not.toContain(NOTHING_LEFT)
    expect(within(b).queryByRole('button', { name: '状態を戻す' })).toBeNull()
    expect(within(b).getByRole('button', { name: '閉じる' })).toBeTruthy()
    expect(calls.filter((c) => c.method === 'POST' && c.url.endsWith('/status-reverts'))).toHaveLength(0)
  })
})

describe('REQ-105-2 #545 V-RL-08：戻す窓が残るものの種類・状態・件数と「診察終了」からのお知らせを出し、読めないときは戻させない（HZ-158・HZ-159。14.7）', () => {
  const finished = row(hanako, { status: 'examination_finished', statusSequence: 4, revert: revertTo('in_examination', 'record.physician.write') })

  it('V-RL-08（窓を開いた直後の、対象の患者・表の行ごとの種類・状態・件数・お知らせ。片付けるときの画面の文言は確かめていない）：知らない種類は「その他（符号）」で隠さない', async () => {
    fakeServer({
      lists: [() => json(listBody([row(taro), finished, row(hanako2, { encounterId: 'e-p-4' })]))],
      details: {
        [encounterIdOf(hanako)]: [
          () =>
            json(
              detail(hanako, {
                status: 'examination_finished',
                statusSequence: 4,
                revert: revertTo('in_examination', 'record.physician.write'),
                openWork: [
                  { kind: 'clinical_record', state: 'finalized', count: 1 },
                  { kind: 'prescription', state: 'draft', count: 1 },
                  { kind: 'preinterview', state: 'finalized', count: 1 },
                  { kind: 'lab_order', state: 'finalized', count: 2 },
                  { kind: 'disease', state: 'finalized', count: 1 },
                  { kind: 'nutrition_request', state: 'draft', count: 1 },
                  { kind: 'future_kind', state: 'finalized', count: 1 },
                ],
              }),
            ),
        ],
      },
    })
    renderWorkspace()
    await openReception()

    const d = await openRevertFor(hanako)

    expectDialogTarget(d, hanako, [hanako2, taro])
    expect(d.textContent).toMatch(/「診察終了」から「診察中」に戻します/)
    expect(d.textContent).toContain('この受付に残るもの（戻しても消えません）')
    await waitFor(() =>
      expect(openWorkRows(d)).toEqual(
        [
          ['医師の記録', '確定', '1'],
          ['処方', '下書き', '1'],
          ['予診', '確定', '1'],
          ['検査の指示', '確定', '2'],
          ['病名', '確定', '1'],
          ['栄養指導の依頼', '下書き', '1'],
          ['その他（future_kind）', '確定', '1'],
        ].sort((a, b) => a.join('|').localeCompare(b.join('|'))),
      ),
    )
    expect(d.textContent).toContain('別の患者のものなら、状態を戻した後に、それぞれの画面で取消・破棄してください。')
    expect(d.textContent).toContain(
      '戻すと、処方・検査の指示を足せます。もう一度「診察終了」にするのは、記録の確定（訂正か新しい記録）だけです。処方の確定だけでは「診察中」のままで、会計連携に送れません。',
    )
    // 理由が空のうちは押せない（UI-5-7）。入れると押せる
    expect(isPressable(within(d).getByRole('button', { name: '状態を戻す' }))).toBe(false)
    fireEvent.change(within(d).getByLabelText(/戻す理由/), { target: { value: '架空の理由：もう一度診る' } })
    expect(isPressable(within(d).getByRole('button', { name: '状態を戻す' }))).toBe(true)
    expect(within(d).getByRole('button', { name: 'やめる' })).toBeTruthy()
  })

  it('V-RL-08（読めないとき）：残るものを読めなければ「残っていないのではありません」と出し、理由を入れても戻させない。［読み直す］で読めたら戻せる', async () => {
    const calls = fakeServer({
      lists: [() => json(listBody([finished]))],
      details: {
        [encounterIdOf(hanako)]: [
          () => problem(503, 'service-unavailable'),
          () => json(detail(hanako, { status: 'examination_finished', statusSequence: 4, revert: revertTo('in_examination', 'record.physician.write'), openWork: [] })),
        ],
      },
    })
    renderWorkspace()
    await openReception()

    const d = await openRevertFor(hanako)

    await within(d).findByText(/この受付に残るものを読み込めませんでした（残っていないのではありません）。/)
    expect(d.textContent).not.toContain(NOTHING_LEFT)
    fireEvent.change(within(d).getByLabelText(/戻す理由/), { target: { value: '架空の理由：もう一度診る' } })
    expect(isPressable(within(d).queryByRole('button', { name: '状態を戻す' }))).toBe(false)
    expect(calls.filter((c) => c.method === 'POST')).toHaveLength(0)

    fireEvent.click(within(d).getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(d.textContent).toContain(NOTHING_LEFT))
    expect(isPressable(within(d).getByRole('button', { name: '状態を戻す' }))).toBe(true)
  })
})

describe('REQ-105-5 #545 V-RL-01・V-RL-02：自動の反映で、選んだ行の帯・フォーカスのある行・戻す窓の対象が変わらない（HZ-010・HZ-162。14.5・14.7）', () => {
  it('V-RL-01（帯の患者ID・氏名・カナ・生年月日と年齢、選んだ行、フォーカスのある行。1366×768 の見た目は確かめていない）：15秒の読み直しで上に行が足され、前の行が取消・診察中になっても、選んだ受付は変わらない', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const before = [row(taro), row(taro2), row(hanako), row(hanako2), row(jiro)]
    const after = [
      row(saburo, { acceptedAt: '2026-12-15T00:01:00Z' }), // 上に足された行
      row(taro, { status: 'cancelled', statusSequence: 2 }),
      row(taro2, { status: 'in_examination', statusSequence: 2 }),
      row(hanako),
      row(hanako2),
      row(jiro),
      row(shiro, { acceptedAt: '2026-12-15T01:40:00Z' }), // 新しい受付
    ]
    const calls = fakeServer({ lists: [() => json(listBody(before))], refreshes: [() => json(refreshBody(after, 'v2'))] })
    renderWorkspace(session(['clerk'], ['patient.basic.read', 'patient.register', 'appointment.manage', 'appointment.manage.view']))
    await openReception()
    fireEvent.click(rowOf(hanako))
    rowOf(hanako).focus()
    await waitFor(() => expect(band().textContent).toContain(num7(hanako)))

    await act(async () => {
      await vi.advanceTimersByTimeAsync(15_000)
    })
    await waitFor(() => expect(bodyRows()).toHaveLength(7))

    const refresh = calls.find((c) => c.url.startsWith('/api/encounters/refresh'))
    expect(refresh?.url).toContain('serviceDate=2026-12-15')
    expect(refresh?.url).toContain('knownVersion=v1')
    const bandText = band().textContent ?? ''
    expect(bandText).toContain(num7(hanako))
    expect(bandText).toContain(hanako.name)
    expect(bandText).toContain(hanako.nameKana)
    expect(bandText).toContain(birth(hanako))
    for (const o of [saburo, taro, taro2, hanako2]) expect(bandText).not.toContain(num7(o))
    const selected = bodyRows().filter((r) => r.getAttribute('aria-selected') === 'true')
    expect(selected).toHaveLength(1)
    expect(selected[0].textContent).toContain(num7(hanako))
    expect(document.activeElement?.textContent).toContain(num7(hanako))
    expect(screen.getByText(/時点の内容/).textContent).toContain('10:42')
  })

  it('V-RL-02（窓の対象の患者を項目ごと・「から → に」・409 の後の注意・送った本文）：窓を開いたまま自動の反映で状態が「会計待ち」に進んでも、窓の対象は変わらず、送ると 409 で注意を出して戻さない', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const finished = row(hanako, { status: 'examination_finished', statusSequence: 4, revert: revertTo('in_examination', 'record.physician.write') })
    const sent = row(hanako, { status: 'awaiting_billing', statusSequence: 5, revert: null })
    const calls = fakeServer({
      lists: [() => json(listBody([row(taro), finished, row(hanako2)])), () => json(listBody([row(taro), sent, row(hanako2)], 'v3'))],
      refreshes: [() => json(refreshBody([row(saburo, { acceptedAt: '2026-12-15T00:01:00Z' }), row(taro), sent, row(hanako2)], 'v2'))],
      details: {
        [encounterIdOf(hanako)]: [() => json(detail(hanako, { status: 'examination_finished', statusSequence: 4, revert: revertTo('in_examination', 'record.physician.write'), openWork: [] }))],
      },
      reverts: [() => problem(409, 'encounter-status-changed', { status: 'awaiting_billing', statusSequence: 5 })],
    })
    renderWorkspace()
    await openReception()
    const d = await openRevertFor(hanako)
    await waitFor(() => expect(d.textContent).toContain(NOTHING_LEFT))
    fireEvent.change(within(d).getByLabelText(/戻す理由/), { target: { value: '架空の理由：もう一度診る' } })

    await act(async () => {
      await vi.advanceTimersByTimeAsync(15_000)
    })
    await waitFor(() => expect(bodyRows()).toHaveLength(4))

    const now = screen.getByRole('dialog', { name: dialogName })
    expectDialogTarget(now, hanako, [hanako2, saburo, taro])
    expect(now.textContent).toMatch(/「診察終了」から「診察中」に戻します/)

    fireEvent.click(within(now).getByRole('button', { name: '状態を戻す' }))

    await within(now).findByText('別の職員が先にこの受付の状態を変えました（今は「会計待ち」）。戻していません。')
    expect(within(now).queryByRole('button', { name: '状態を戻す' })).toBeNull()
    expect(within(now).getByRole('button', { name: '閉じる' })).toBeTruthy()
    const posts = calls.filter((c) => c.method === 'POST' && c.url.endsWith('/status-reverts'))
    expect(posts).toHaveLength(1) // 送り直さない
    expect(posts[0].url).toBe(`/api/encounters/${encounterIdOf(hanako)}/status-reverts`)
    expect(posts[0].body).toMatchObject({ patientId: hanako.patientId, fromStatus: 'examination_finished', toStatus: 'in_examination', expectedSequence: 4 })

    const listReads = calls.filter((c) => c.method === 'GET' && c.url === '/api/encounters').length
    fireEvent.click(within(now).getByRole('button', { name: '閉じる' }))
    await waitFor(() => expect(calls.filter((c) => c.method === 'GET' && c.url === '/api/encounters').length).toBe(listReads + 1)) // 閉じたら一覧を読み直す
  })
})

describe('REQ-105-5 #545 12.1 の最後の段落（HZ-165）：15秒ごとの読み直しと操作の後の読み直しが逆の順に届いても、新しい一覧を古い応答で上書きしない（13節・14.5）', () => {
  const inExam = row(taro, { status: 'in_examination', statusSequence: 2, revert: revertTo('accepted') })
  const reverted = row(taro, {
    status: 'accepted',
    statusSequence: 3,
    revert: null,
    manualRevertCount: 1,
    lastManualRevert: { at: '2026-12-15T01:42:10Z', by: doctor, from: 'in_examination' },
  })
  const statusText = () => rowOf(taro).textContent ?? ''

  async function revertWhileRefreshIsPending(listAfter: Reply) {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const oldRefresh = deferred<Response>()
    const calls = fakeServer({
      lists: [() => json(listBody([inExam, row(hanako)])), listAfter],
      refreshes: [() => oldRefresh.promise],
      details: { [encounterIdOf(taro)]: [() => json(detail(taro, { openWork: [] }))] },
      reverts: [() => json({ encounterId: encounterIdOf(taro), status: 'accepted', statusSequence: 3, revertedAt: '2026-12-15T01:42:10Z', revertedBy: doctor, openWork: [] })],
    })
    renderWorkspace()
    await openReception()
    const d = await openRevertFor(taro)
    await waitFor(() => expect(d.textContent).toContain(NOTHING_LEFT))
    fireEvent.change(within(d).getByLabelText(/戻す理由/), { target: { value: '架空の理由：別の患者の受付で始めた' } })
    // 15秒の読み直しを頼む（応答はまだ届かない。中身は戻す前の一覧）
    await act(async () => {
      await vi.advanceTimersByTimeAsync(15_000)
    })
    await waitFor(() => expect(calls.some((c) => c.url.startsWith('/api/encounters/refresh'))).toBe(true))
    // 後から、戻す操作とその後の人の口の読み直しを頼む
    fireEvent.click(within(d).getByRole('button', { name: '状態を戻す' }))
    await waitFor(() => expect(screen.queryByRole('dialog', { name: dialogName })).toBeNull())
    await waitFor(() => expect(calls.filter((c) => c.method === 'GET' && c.url === '/api/encounters')).toHaveLength(2))
    return { oldRefresh, calls }
  }

  it('HZ-165（新しい応答が先に届き、古い応答が後に届く）：操作の後の読み直しの一覧を出した後に、先に頼んだ15秒の読み直しの応答（戻す前の中身）が届いても捨てる', async () => {
    const { oldRefresh } = await revertWhileRefreshIsPending(() => json(listBody([reverted, row(hanako)], 'v2', '2026-12-15T01:42:11Z')))
    await waitFor(() => expect(statusText()).toContain('受付済み'))

    await act(async () => {
      oldRefresh.resolve(json(refreshBody([inExam, row(hanako)], 'v1-old', '2026-12-15T01:42:05Z')))
      await oldRefresh.promise
    })
    await act(async () => {})

    expect(statusText()).toContain('受付済み')
    expect(statusText()).not.toContain('診察中')
  })

  it('HZ-165（古い応答が先に届き、新しい応答が後に届く）：先に頼んだ読み直しの応答を出した後でも、後に頼んだ操作の後の読み直しの一覧で置き換える', async () => {
    const newList = deferred<Response>()
    const { oldRefresh } = await revertWhileRefreshIsPending(() => newList.promise)

    await act(async () => {
      oldRefresh.resolve(json(refreshBody([inExam, row(hanako)], 'v1-old', '2026-12-15T01:42:05Z')))
      await oldRefresh.promise
    })
    await act(async () => {
      newList.resolve(json(listBody([reverted, row(hanako)], 'v2', '2026-12-15T01:42:11Z')))
      await newList.promise
    })

    await waitFor(() => expect(statusText()).toContain('受付済み'))
    expect(statusText()).not.toContain('診察中')
  })
})

describe('REQ-105-2 #545 V-RL-11：診察画面の戻した受付の知らせが条件 A・B（14.8）のとおりに出る（HZ-158・HZ-159）', () => {
  const NOTICE_A =
    'この受付は「診察終了」から戻されています。前に確定した記録・処方・検査の指示・病名と、参照の「本日」の予診を確かめ、別の患者のものなら取消してください。記録を確定し直すと「診察終了」になります（処方の確定だけでは会計連携に送れません）。'
  const NOTICE_B = 'この受付は状態を戻したことがあります。前に書いた下書きと、参照の「本日」の予診を確かめ、別の患者のものなら破棄・取消してください（予診は予診の面で取消します）。'

  // 今日の受付の画面を確かめるので、時計を受付の日に合わせる（前の日の受付には「本日」と書かない。#1071）。待ちは実時間のまま
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-15T01:42:00Z') })
  })

  /** text を含み、子にはそれを含まない一番内側の要素。 */
  function deepest(text: string): HTMLElement | null {
    const holders = Array.from(document.body.querySelectorAll<HTMLElement>('*')).filter((e) => e.textContent?.includes(text))
    return holders.find((e) => !Array.from(e.children).some((c) => c.textContent?.includes(text))) ?? null
  }

  const precedes = (a: Node, b: Node) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0

  async function openExamWith(status: string, manualRevertCount: number, everExaminationFinished: boolean) {
    fakeServer({
      lists: [() => json(listBody([row(taro, { status, manualRevertCount, statusSequence: 5 })]))],
      details: { [encounterIdOf(taro)]: [() => json(detail(taro, { status, statusSequence: 5, revert: null, openWork: null, manualRevertCount, everExaminationFinished }))] },
    })
    renderWorkspace()
    await openReception()
    fireEvent.click(rowOf(taro))
    fireEvent.click(within(band()).getByRole('button', { name: '診察画面を開く' }))
    await screen.findByRole('heading', { name: /診察　対象/ })
    await act(async () => {})
  }

  it('V-RL-11 場面1（条件 A。全文と、X.記録の上の置き場。V-02 の欄の行数は確かめていない）：「診察終了」から戻して記録を取消した「診察中」に A の知らせを出し、B は出さない', async () => {
    await openExamWith('in_examination', 1, true)

    const notice = await waitFor(() => {
      const n = deepest(NOTICE_A)
      expect(n).not.toBeNull()
      return n as HTMLElement
    })
    expect(document.body.textContent).not.toContain(NOTICE_B)
    expect(precedes(notice, screen.getByLabelText(/S（患者の訴え）/))).toBe(true) // 記録の欄より上
  })

  it('V-RL-11 場面2（条件 B。全文と、［診察を始める］の上の置き場）：「予診済み」から「受付済み」に戻した受付に B の知らせ（予診に触れる）を出し、A は出さない', async () => {
    await openExamWith('accepted', 1, false)

    const notice = await waitFor(() => {
      const n = deepest(NOTICE_B)
      expect(n).not.toBeNull()
      return n as HTMLElement
    })
    expect(document.body.textContent).not.toContain(NOTICE_A)
    expect(precedes(notice, screen.getByRole('button', { name: '診察を始める' }))).toBe(true)
  })

  it('V-RL-11 場面3（条件 B。全文と、X.記録の上の置き場）：戻した後にもう一度［診察を始める］を押した「診察中」にも B の知らせを出す', async () => {
    await openExamWith('in_examination', 1, false)

    const notice = await waitFor(() => {
      const n = deepest(NOTICE_B)
      expect(n).not.toBeNull()
      return n as HTMLElement
    })
    expect(document.body.textContent).not.toContain(NOTICE_A)
    expect(precedes(notice, screen.getByLabelText(/S（患者の訴え）/))).toBe(true)
  })

  it.each([
    ['戻したことのない「診察中」', 'in_examination', 0, false],
    ['確定し直した「診察終了」（知らせは「診察終了」以後は出さない）', 'examination_finished', 1, true],
  ])('V-RL-11 比べ：%s には A・B のどちらの知らせも出さない', async (_name, status, count, ever) => {
    await openExamWith(status, count, ever)

    expect(document.body.textContent).not.toContain(NOTICE_A)
    expect(document.body.textContent).not.toContain(NOTICE_B)
  })
})

describe('REQ-105-3 #545 V-RL-04：［診察終了］で、送る行と送らない行が会計連携の列の文字で見分けられる（Q6。14.3）', () => {
  // 送信の形の医療機関の4通り（未送信・同じ日の別の受付で送信済み・前回は届かなかった・送れない）。「未結び付け」は結び付けの形の医療機関だけの行で、
  // 形は医療機関ごとに1つなので、同じ一覧に混ぜない（結び付けの形の場面はこの試験の外。通し試験で確かめる）。
  it('V-RL-04（送信の形の4通りの、行ごとの会計連携の列の文字と、絞り込み中の件数。未結び付けと 1366×768 の見た目は確かめていない）：［診察終了］を押すと「診察終了」の行だけが出て、「未送信」で始まる2つを含む4通りが文字で分かれる', async () => {
    const finished = (p: Patient, billing: Record<string, unknown>, over: Record<string, unknown> = {}) =>
      row(p, { status: 'examination_finished', statusSequence: 3, billing: { ...notSubmitted, ...billing }, ...over })
    fakeServer({
      lists: [
        () =>
          json(
            listBody([
              finished(taro, {}),
              finished(taro2, { sameDayVisitSubmittedElsewhere: true }),
              finished(hanako, { previousAttemptNotDelivered: true }),
              finished(hanako2, {}, { recordsAllVoided: true }),
              row(jiro, { status: 'pre_examined' }),
              row(saburo, { status: 'in_examination' }),
              row(shiro, { status: 'awaiting_billing', billing: { ...notSubmitted, status: 'accepted' } }),
            ]),
          ),
      ],
    })
    renderWorkspace(session(['clerk'], ['patient.basic.read', 'patient.register', 'appointment.manage', 'appointment.manage.view']))
    await openReception()

    fireEvent.click(screen.getByRole('button', { name: '診察終了' }))

    await waitFor(() => expect(bodyRows()).toHaveLength(4))
    for (const hidden of [jiro, saburo, shiro]) expect(bodyRows().some((r) => r.textContent?.includes(num7(hidden)))).toBe(false)
    const billingOf = (p: Patient) => rowOf(p).textContent ?? ''
    expect(billingOf(taro)).toMatch(/未送信(?!（)/)
    expect(billingOf(taro2)).toContain('未送信（同じ日・同じ診療科は別の受付で送信済み）')
    expect(billingOf(hanako)).toContain('要対応：未送信（前回は届かなかった）')
    expect(billingOf(hanako2)).toContain('送れない（確定した記録がない）')
    expect(screen.getByText(/絞り込み中/).textContent).toMatch(/4件／全 7件/)
    expect(screen.getByRole('button', { name: '診察終了' }).getAttribute('aria-pressed')).toBe('true')
  })
})
