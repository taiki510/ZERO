// #848 の受入テスト（実装前。リスクA）：看護師の病名の読み（段D6。docs/specs/diseases-ui.md 14.6・14.7・DU-11・DC-V6・DC-V7）。
// 要求：REQ-407 の6・7・8。危険事象：HZ-155（取消・訂正した病名が開いたままの画面に残る）、HZ-006〜008（遅れて届いた応答で患者が入れ替わる）。
// 看護師の予診の画面（受付一覧 → 予診を開く）を、偽の API の上の Workspace で開いて確かめる。読む口は GET /api/encounters/{id}/diseases/current（diseases.md 15.5.3）。
// 管理栄養士の段D6 は栄養指導の画面（M3-09）がまだないので、この試験の範囲の外（14.15 の3）。架空の患者・架空の病名だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

/** 2026-12-18 10:30（Asia/Tokyo）。 */
const NOW = new Date('2026-12-18T01:30:00Z')

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const people = {
  'p-1': { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', encounterId: 'e-1', acceptedAt: '2026-12-18T00:02:00Z' },
  'p-2': { patientId: 'p-2', patientNumber: '56780', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1990-02-02', sex: 'male', encounterId: 'e-2', acceptedAt: '2026-12-18T01:00:00Z' },
} as const
type Pid = keyof typeof people

const detail = (id: Pid) => ({
  ...people[id],
  age: 46,
  hasSameKana: false,
  hasActiveIdentityLink: false,
  demographicsVersion: { versionId: `v-${id}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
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

function receptionRow(id: Pid) {
  const p = people[id]
  return {
    encounterId: p.encounterId,
    status: 'accepted',
    patientId: p.patientId,
    patientNumber: p.patientNumber,
    name: p.name,
    nameKana: p.nameKana,
    birthDate: p.birthDate,
    age: 46,
    sex: p.sex,
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt: p.acceptedAt,
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
  }
}

type D = { diseaseId: string; displayName: string; coded?: boolean; startedOn?: string; suspected?: boolean; primary?: boolean; outcome?: string; outcomeOn?: string | null }
const d = (o: D) => ({ coded: true, startedOn: '2026-10-01', suspected: false, primary: false, outcome: 'none', outcomeOn: null, ...o })

/** 継続中6件（主病・疑い・マスタにない病名の印を含む）・転帰済み3件。 */
const sixAndThree = [
  d({ diseaseId: 'a1', displayName: '2型糖尿病', primary: true }),
  d({ diseaseId: 'a2', displayName: '本態性高血圧症' }),
  d({ diseaseId: 'a3', displayName: '脂質異常症', suspected: true }),
  d({ diseaseId: 'a4', displayName: '高尿酸血症' }),
  d({ diseaseId: 'a5', displayName: '糖尿病性腎症' }),
  d({ diseaseId: 'a6', displayName: '架空の自由記述の病名', coded: false }),
  d({ diseaseId: 'c1', displayName: '急性上気道炎', outcome: 'cured', outcomeOn: '2026-12-10' }),
  d({ diseaseId: 'c2', displayName: '便秘症', outcome: 'discontinued', outcomeOn: '2026-11-01' }),
  d({ diseaseId: 'c3', displayName: '架空の転帰済み病名', outcome: 'transferred', outcomeOn: '2026-09-01' }),
]

/** 看護師の読みの応答（diseases.md 15.5.3）。サーバーは取消した病名・版・確定した医師を返さないが、余分な項目が混ざっても画面は使わないことも見る。 */
const currentOf = (id: Pid, current: unknown[], extra: Record<string, unknown> = {}) => json({ encounterId: people[id].encounterId, patientId: people[id].patientId, current, ...extra })

type Call = { url: string; method: string }
type CurrentHandler = (encounterId: string, n: number) => Response | Promise<Response>

function fakeServer(current: CurrentHandler) {
  const calls: Call[] = []
  const counts: Record<string, number> = {}
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      calls.push({ url, method })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters' && method === 'GET') return json({ serviceDate: '2026-12-18', serverNow: NOW.toISOString(), items: [receptionRow('p-1'), receptionRow('p-2')] })
      const enc = /^\/api\/encounters\/(e-[12])$/.exec(url)
      if (enc) {
        const id: Pid = enc[1] === 'e-1' ? 'p-1' : 'p-2'
        return json({ encounterId: enc[1], patientId: id, serviceDate: '2026-12-18', acceptedAt: people[id].acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'accepted' })
      }
      const cur = /^\/api\/encounters\/(e-[12])\/diseases\/current(\?.*)?$/.exec(url)
      if (cur && method === 'GET') {
        counts[cur[1]] = (counts[cur[1]] ?? 0) + 1
        return current(cur[1], counts[cur[1]])
      }
      const pat = /^\/api\/patients\/(p-[12])(\?.*)?$/.exec(url)
      if (pat && method === 'GET') return json(detail(pat[1] as Pid))
      return new Response('', { status: 404 })
    }),
  )
  return calls
}

const nurse: Session = {
  userId: 'dev-nurse',
  displayName: '架空 看護',
  roles: ['nurse'],
  permissions: [
    'patient.basic.read',
    'appointment.manage',
    'appointment.manage.view',
    'preinterview.record.height_weight',
    'preinterview.record.height_weight.view',
    'preinterview.record',
    'preinterview.record.view',
    'disease.read.view',
    'billing.operate.view',
  ],
  idleTimeoutSeconds: 600, environment: null,
}

const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })

async function openPreinterview(time: RegExp) {
  fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: time }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '予診を開く' }))
  await screen.findByRole('heading', { name: /予診　対象：患者ID/ })
}

function renderNurse() {
  render(<Workspace session={nurse} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

/** 段D6（見出し「病名（今の病名）」を含むいちばん近い区画）。 */
async function stage(): Promise<HTMLElement> {
  const h = await screen.findByRole('heading', { name: /病名（今の病名）/ })
  return (h.closest('section') ?? h.parentElement) as HTMLElement
}

const norm = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const currentCalls = (calls: Call[], e = 'e-1') => calls.filter((c) => new RegExp(`^/api/encounters/${e}/diseases/current`).test(c.url))

const flipVisible = () => {
  Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true })
  document.dispatchEvent(new Event('visibilitychange'))
  Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true })
  document.dispatchEvent(new Event('visibilitychange'))
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('REQ-407 の6・DC-V6：看護師の予診の画面の段D6 は読むだけ', () => {
  it('REQ407_6_DC-V6（看護師だけ。管理栄養士は M3-09 の後。予診の入力の位置は通し試験）_見出しに開いている患者、継続中の表（印は文字）と「医師が確定した今の病名です。」、転帰済みは畳んで開くと転帰と転帰日（応答・画面の両方の確かめのうち画面の側）', async () => {
    const calls = fakeServer(() => currentOf('p-1', sixAndThree))
    renderNurse()
    await openPreinterview(/09:02/)
    const s = await stage()
    await within(s).findByText('2型糖尿病')
    expect(norm(within(s).getByRole('heading', { name: /病名（今の病名）/ }))).toMatch(/病名（今の病名）\s*対象：患者ID\s*0*12340\s*架空\s太郎/)
    const t = norm(s)
    expect(t).toMatch(/継続中（6件）\s*医師が確定した今の病名です。/)
    for (const name of ['2型糖尿病', '本態性高血圧症', '脂質異常症', '高尿酸血症', '糖尿病性腎症', '架空の自由記述の病名']) expect(within(s).getByText(name)).toBeTruthy()
    const rowOf = (name: string) => within(s).getByText(name).closest('tr') as HTMLElement
    expect(within(rowOf('2型糖尿病')).getByText('主病')).toBeTruthy()
    expect(within(rowOf('脂質異常症')).getByText('疑い')).toBeTruthy()
    expect(within(rowOf('架空の自由記述の病名')).getByText('マスタにない病名')).toBeTruthy()
    // 継続中の行には転帰の欄を出さない。転帰済みは畳む
    expect(within(s).queryByText('急性上気道炎')).toBeNull()
    expect(t).toContain('転帰済み（3件）')
    fireEvent.click(within(s).getByRole('button', { name: '表示する' }))
    expect(within(rowOf('急性上気道炎')).getByText(/治ゆ 2026\/12\/10/)).toBeTruthy()
    // 読みは受付だけで呼ぶ。医師の一覧・版の履歴・取消の前の読みは呼ばない（看護師には 403 の口）
    expect(currentCalls(calls).length).toBeGreaterThanOrEqual(1)
    expect(currentCalls(calls).every((c) => !c.url.includes('patientId'))).toBe(true)
    expect(calls.filter((c) => /^\/api\/encounters\/e-1\/diseases(\?|$)/.test(c.url))).toHaveLength(0)
    expect(calls.filter((c) => c.url.startsWith('/api/diseases/'))).toHaveLength(0)
  })

  it('REQ407_6_DC-V6（看護師だけ。管理栄養士は M3-09 の後。予診の入力の位置は通し試験）_段D6 に付ける・変える・取消す・訂正する・履歴・マスタ検索の操作を、押せない形でも置かず、取消した病名・版・確定した医師を出さない', async () => {
    fakeServer(() =>
      currentOf('p-1', sixAndThree, {
        // サーバーは返さない（15.5.3）が、混ざっても画面は使わない
        cancelled: [{ diseaseId: 'x1', displayName: '架空の取消した病名', cancellation: { cause: 'mixup', reason: '架空の理由' } }],
      }),
    )
    renderNurse()
    await openPreinterview(/09:02/)
    const s = await stage()
    await within(s).findByText('2型糖尿病')
    fireEvent.click(within(s).getByRole('button', { name: '表示する' }))
    for (const name of [/取消にする/, /病名を付ける/, /転帰を付ける/, /主病・疑いを変える/, /訂正する/, /履歴を見る/, /病名を探す|マスタ/]) expect(within(s).queryAllByRole('button', { name })).toHaveLength(0)
    expect(within(s).queryAllByRole('combobox')).toHaveLength(0)
    expect(within(s).queryAllByRole('checkbox')).toHaveLength(0)
    expect(screen.queryByText(/架空の取消した病名/)).toBeNull()
    const t = norm(s)
    expect(t).not.toMatch(/取消/)
    expect(t).not.toMatch(/第\d+版|訂正あり|この受付で確定|マスタで廃止/)
    expect(t).not.toContain('架空 一郎')
  })

  it('14.6_UI-6-10_病名がないときと読み込めなかったときを同じ見た目にしない。読み込み中は「病名を読み込んでいます…」', async () => {
    let release: (() => void) | null = null
    fakeServer((e, n) => {
      if (e === 'e-1')
        return new Promise<Response>((resolve) => {
          release = () => resolve(currentOf('p-1', []))
        })
      return n === 1 ? json({ type: 'urn:zero:problem:internal', title: 't', status: 500 }, 500) : currentOf('p-2', [d({ diseaseId: 'b1', displayName: '便秘症' })])
    })
    renderNurse()
    await openPreinterview(/09:02/)
    let s = await stage()
    expect(within(s).getByText('病名を読み込んでいます…')).toBeTruthy()
    await act(async () => {
      release?.()
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(await within(s).findByText('この患者の病名は、まだ付いていません。医師が確定した病名だけを出します。')).toBeTruthy()
    expect(within(s).queryByText(/読み込めませんでした/)).toBeNull()
    await openPreinterview(/10:00/)
    s = await stage()
    expect(await within(s).findByText(/病名を読み込めませんでした。病名がないのではありません。通信を確かめて、［読み直す］を押してください。/)).toBeTruthy()
    expect(within(s).queryByText(/まだ付いていません/)).toBeNull()
    fireEvent.click(within(s).getAllByRole('button', { name: '読み直す' })[0])
    expect(await within(s).findByText('便秘症')).toBeTruthy()
  })
})

describe('REQ-407 の7・DU-11：応答の先頭の受付・患者を照らす（HZ-006〜008）', () => {
  for (const [e, p] of [
    ['e-1', 'p-2'],
    ['e-9', 'p-1'],
  ] as const) {
    it(`DU11_応答の先頭（encounterId=${e}・patientId=${p}）が画面の受付・患者と違えば出さず「読み込めませんでした」`, async () => {
      fakeServer(() => json({ encounterId: e, patientId: p, current: [d({ diseaseId: 'z1', displayName: '別人の架空病名' })] }))
      renderNurse()
      await openPreinterview(/09:02/)
      const s = await stage()
      expect(await within(s).findByText(/病名を読み込めませんでした。病名がないのではありません/)).toBeTruthy()
      expect(screen.queryByText('別人の架空病名')).toBeNull()
    })
  }

  it('DU11_P1 の読みを遅らせたまま P2 の予診を開き、後から P1 の応答が届いても P2 の段に出ない。切り替えた直後は前の患者の病名を出さず読み込み中', async () => {
    let releaseP1: (() => void) | null = null
    let releaseP2: (() => void) | null = null
    fakeServer((e) => {
      if (e === 'e-1')
        return new Promise<Response>((resolve) => {
          releaseP1 = () => resolve(currentOf('p-1', [d({ diseaseId: 'a1', displayName: 'P1の架空病名' })]))
        })
      return new Promise<Response>((resolve) => {
        releaseP2 = () => resolve(currentOf('p-2', [d({ diseaseId: 'b1', displayName: 'P2の架空病名' })]))
      })
    })
    renderNurse()
    await openPreinterview(/09:02/)
    await stage()
    await openPreinterview(/10:00/)
    const s = await stage()
    expect(norm(within(s).getByRole('heading', { name: /病名（今の病名）/ }))).toMatch(/0*56780\s*架空\s次郎/)
    expect(within(s).getByText('病名を読み込んでいます…')).toBeTruthy()
    await act(async () => {
      releaseP1?.()
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(screen.queryByText('P1の架空病名')).toBeNull()
    await act(async () => {
      releaseP2?.()
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(await within(await stage()).findByText('P2の架空病名')).toBeTruthy()
    expect(screen.queryByText('P1の架空病名')).toBeNull()
  })
})

describe('REQ-407 の8・DC-V7：段D6 の古い表示と読み直し（HZ-155）', () => {
  beforeEach(() => {
    vi.useRealTimers()
    vi.useFakeTimers({ shouldAdvanceTime: true, now: NOW })
  })

  it('DC-V7（看護師の段D6。破線の枠は画面の確認）_最後に読めた時刻を出し、3分を超えると「古い表示」の印と注意の知らせ（表の中身は残す）。［読み直す］で消え、取消された病名が消える', async () => {
    const calls = fakeServer((_e, n) => currentOf('p-1', n === 1 ? [d({ diseaseId: 'a1', displayName: '2型糖尿病' }), d({ diseaseId: 'a2', displayName: '架空の後で取消される病名' })] : [d({ diseaseId: 'a1', displayName: '2型糖尿病' })]))
    renderNurse()
    await openPreinterview(/09:02/)
    let s = await stage()
    await within(s).findByText('架空の後で取消される病名')
    expect(norm(s)).toContain('10:30 時点')
    await act(async () => {
      vi.advanceTimersByTime(170_000)
    })
    expect(within(await stage()).queryByText('古い表示')).toBeNull()
    await act(async () => {
      vi.advanceTimersByTime(15_000)
    })
    s = await stage()
    expect(await within(s).findByText('古い表示')).toBeTruthy()
    expect(norm(s)).toContain('この病名は 10:30 に読んだ内容です（3分以上前）。医師が病名を取消・訂正していても、まだ反映されていません。［読み直す］を押してください。')
    expect(within(s).getByText('架空の後で取消される病名')).toBeTruthy()
    const before = currentCalls(calls).length
    fireEvent.click(within(s).getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(currentCalls(calls).length).toBe(before + 1))
    s = await stage()
    await waitFor(() => expect(within(s).queryByText('架空の後で取消される病名')).toBeNull())
    expect(within(s).queryByText('古い表示')).toBeNull()
    expect(norm(s)).toContain('10:33 時点')
  })

  it('DC-V7（看護師の段D6。破線の枠は画面の確認）_読み直しに失敗したら、エラーの知らせ（失敗の時刻と表示の時刻）と「古い表示」の印を出し、表の中身は残す', async () => {
    fakeServer((_e, n) => {
      if (n >= 2) throw new TypeError('network')
      return currentOf('p-1', [d({ diseaseId: 'a1', displayName: '2型糖尿病' })])
    })
    renderNurse()
    await openPreinterview(/09:02/)
    let s = await stage()
    await within(s).findByText('2型糖尿病')
    await act(async () => {
      vi.advanceTimersByTime(60_000)
    })
    fireEvent.click(within(s).getByRole('button', { name: '読み直す' }))
    s = await stage()
    expect(await within(s).findByText(/病名を読み直せませんでした（10:31）。表示は 10:30 の内容です。通信を確かめて、もう一度［読み直す］を押してください。/)).toBeTruthy()
    expect(within(s).getByText('古い表示')).toBeTruthy()
    expect(within(s).getByText('2型糖尿病')).toBeTruthy()
  })

  it('DC-V7（看護師の段D6。破線の枠は画面の確認）_タブが見えるようになったとき、前に読んでから15秒以上なら読み直し、15秒未満なら読み直さない。見えている間の周期の読み直しはしない', async () => {
    const calls = fakeServer(() => currentOf('p-1', [d({ diseaseId: 'a1', displayName: '2型糖尿病' })]))
    renderNurse()
    await openPreinterview(/09:02/)
    await within(await stage()).findByText('2型糖尿病')
    const first = currentCalls(calls).length
    await act(async () => {
      vi.advanceTimersByTime(10_000)
    })
    flipVisible()
    await act(async () => {
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(currentCalls(calls).length).toBe(first)
    await act(async () => {
      vi.advanceTimersByTime(6_000)
    })
    flipVisible()
    await waitFor(() => expect(currentCalls(calls).length).toBe(first + 1))
    await act(async () => {
      vi.advanceTimersByTime(600_000)
    })
    await act(async () => {
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(currentCalls(calls).length).toBe(first + 1)
  })
})
