// #1207（開く理由の窓）の、実装者の試験。受入テスト（Workspace.issue1207.test.tsx）の「実装前の確かめ」で挙がった場面と、窓を待つ求めの順番（reasonAsks.ts）。
//   ・P2 の最初の読みが失敗し、P2 の窓が一度も出ないまま終わる
//   ・P1 を閉じる操作（新しい患者の登録に移る）・P1 の画面を離れる操作と重なる
// 偽の API で確かめる（jsdom）。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, renderHook, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { AccessReason } from '../patients/api'
import { formatPatientNumber } from '../patients/format'
import { useReasonAsks } from './reasonAsks'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })

type Json = Record<string, unknown>
type Patient = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; slipLabel: string }

// 同じ読みで、「同一人物の疑い」で結ばれた2人
const p1: Patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, slipLabel: '3F9A21C0-1' }
const p2: Patient = { patientId: 'p-2', patientNumber: '12357', name: '架空　太朗', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', age: 51, slipLabel: '7B44D8E2-1' }
const clerk = { staffId: 'c-1', displayName: '試験 事務子' }
const num7 = (p: Patient) => formatPatientNumber(p.patientNumber)

const identity = ({ patientId, patientNumber, name, nameKana, birthDate, age }: Patient): Json => ({ patientId, patientNumber, name, nameKana, birthDate, age, sex: 'male', hasSameKana: true, hasActiveIdentityLink: true })
const detailOf = (p: Patient): Json => ({
  ...identity(p),
  demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: clerk },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: clerk,
  identityLinks: [{ linkId: 'l-1', otherPatient: identity(p === p1 ? p2 : p1), reason: '試験', createdAt: '2026-12-01T00:00:00Z', createdBy: clerk, removal: null }],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})
const slipsOf = (p: Patient): Json => ({
  patientId: p.patientId,
  encounters: [
    {
      encounterId: `e-${p.patientId}`,
      serviceDate: '2026-12-15',
      acceptedAt: '2026-12-15T00:02:00Z',
      departmentName: '内科',
      attendingPhysician: { staffId: 'd-1', displayName: '試験 一郎' },
      prescriptions: [
        {
          prescriptionId: `rx-${p.patientId}`,
          versionNumber: 1,
          state: 'current',
          dispensing: 'outside',
          slipCount: 1,
          lastSlip: { issueNumber: 1, slipLabel: p.slipLabel, issuedAt: '2026-12-15T01:50:00Z', slipDate: '2026-12-15', status: 'current', handover: 'recorded' },
          settlementRequired: false,
          newVersionPending: false,
        },
      ],
    },
  ],
  truncated: false,
})

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const reasonRequired = () => json({ type: 'urn:zero:problem:access-reason-required', title: 'x', status: 403 }, 403)

type Held = { patient: Patient; kind: 'detail' | 'slips'; give: (response: Response) => void }

/** 患者の読み。holding の間は、理由のない読みを、試験が応答を決めるまで待たせる。 */
function fakeServer() {
  const server = { holding: false, held: [] as Held[], reasoned: [] as string[] }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = new URL(String(input), 'http://localhost')
      for (const patient of [p1, p2]) {
        const kind = url.pathname === `/api/patients/${patient.patientId}` ? 'detail' : url.pathname === `/api/patients/${patient.patientId}/prescription-slips` ? 'slips' : null
        if (kind === null) continue
        const reason = url.searchParams.get('accessReason')
        if (reason !== null) server.reasoned.push(`${kind} ${patient.patientId} ${reason}`)
        else if (server.holding) return new Promise<Response>((give) => server.held.push({ patient, kind, give }))
        return json(kind === 'detail' ? detailOf(patient) : slipsOf(patient))
      }
      return new Response('', { status: 404 })
    }),
  )
  return server
}
type Server = ReturnType<typeof fakeServer>

const session: Session = {
  userId: 'dev-x',
  displayName: clerk.displayName,
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'patient.register', 'prescription.print', 'prescription.print.view'],
  idleTimeoutSeconds: 300, environment: null,
}

const squeeze = (text: string | null | undefined) => (text ?? '').replace(/\s/g, '')
const screenText = () => squeeze(document.body.textContent)
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const navItem = (name: string) => within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name })
const reasonDialog = () => screen.getByRole('dialog', { name: /この患者を開く理由を選んでください/ })
const settle = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 50))
  })

async function answer(server: Server, kind: Held['kind'], patient: Patient, response: Response) {
  const at = server.held.findIndex((h) => h.kind === kind && h.patient === patient)
  expect(at).toBeGreaterThanOrEqual(0)
  const [held] = server.held.splice(at, 1)
  await act(async () => held.give(response))
  await settle()
}

/** P1 の「この患者の処方箋」を読み直し、続けて帯2から P2 を開き始めた。どちらの応答もまだ返っていない。 */
async function startBoth(): Promise<Server> {
  const server = fakeServer()
  render(<Workspace session={session} patient={{ patientId: p1.patientId, accessReason: null } as never} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  await waitFor(() => expect(squeeze(banner().textContent)).toContain(squeeze(p1.name)))
  fireEvent.click(navItem('この患者の処方箋'))
  await waitFor(() => expect(screenText()).toContain(p1.slipLabel))
  await settle()
  server.holding = true
  fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
  await waitFor(() => expect(server.held).toHaveLength(1))
  fireEvent.click(within(banner()).getByRole('button', { name: `患者ID ${num7(p2)}` }))
  await waitFor(() => expect(server.held).toHaveLength(2))
  return server
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('REQ-204 #1207 P2 の最初の読みが失敗する（P2 の窓は一度も出ない。HZ-006・HZ-562）', () => {
  it.each([
    [404, 'この患者を開けませんでした'],
    [500, '患者の基本情報を読み込めませんでした'],
  ])('受入条件2：%i なら、P1 のまま失敗を知らせ、待っていた P1 の窓を出す。選ぶと P1 の処方箋が出て、読み込み中のまま止まらず、失敗の知らせは残る', async (status, message) => {
    const server = await startBoth()
    await answer(server, 'slips', p1, reasonRequired())
    expect(screen.queryAllByRole('dialog')).toHaveLength(0)
    await answer(server, 'detail', p2, json({ title: 'x', status }, status))

    expect(screenText()).toContain(message)
    expect(squeeze(reasonDialog().textContent)).toContain(`患者ID${num7(p1)}${squeeze(p1.name)}`)
    fireEvent.click(within(reasonDialog()).getByRole('radio', { name: '文書の作成' }))
    fireEvent.click(within(reasonDialog()).getByRole('button', { name: '開く' }))
    await waitFor(() => expect(screenText()).toContain(p1.slipLabel))
    await settle()
    expect(server.reasoned).toEqual([`slips ${p1.patientId} document_preparation`])
    expect(screen.queryAllByRole('dialog')).toHaveLength(0)
    expect(screenText()).not.toContain('読み込んでいます')
    expect(screenText()).toContain(message)
    expect(squeeze(banner().textContent)).toContain(squeeze(p1.name))
    expect(screenText()).not.toContain('患者を切り替えました')
  })
})

describe('REQ-204 #1207 P1 を閉じる・P1 の画面を離れる操作と重なる（HZ-006・HZ-562）', () => {
  it.each(['P1 の求めが待っている間に閉じる', 'P1 を閉じた後に P1 の求めが届く'])('受入条件1・2（%s）：新しい患者の登録に移ったら、閉じた P1 の窓も、開きかけた P2 の窓も出さない', async (order) => {
    const server = await startBoth()
    const before = order.startsWith('P1 の求め')
    if (before) await answer(server, 'slips', p1, reasonRequired())
    fireEvent.click(navItem('新しい患者を登録する'))
    await settle()
    if (!before) await answer(server, 'slips', p1, reasonRequired())
    await answer(server, 'detail', p2, reasonRequired())

    expect(screen.queryAllByRole('dialog')).toHaveLength(0)
    expect(screen.getByRole('heading', { name: /新しい患者の登録|新しい患者を登録/ })).toBeTruthy()
    expect(squeeze(banner().textContent)).not.toContain(squeeze(p1.name))
    expect(server.reasoned).toEqual([])
  })

  // 窓の後ろは押せないので、画面では、先に押した操作が書きかけの保存などを待ってから進む経路で起きうる。ここでは直接押して代える
  it('受入条件2：P1 の窓が出ているときに P1 を閉じたら（登録に移る）、P1 の窓も閉じる', async () => {
    const server = await startBoth()
    await answer(server, 'slips', p1, reasonRequired())
    await answer(server, 'detail', p2, json({ title: 'x', status: 500 }, 500))
    expect(squeeze(reasonDialog().textContent)).toContain(num7(p1))
    fireEvent.click(navItem('新しい患者を登録する'))
    await settle()
    expect(screen.queryAllByRole('dialog')).toHaveLength(0)
    expect(squeeze(banner().textContent)).not.toContain(squeeze(p1.name))
    expect(server.reasoned).toEqual([])
  })

  it('受入条件1：P2 が開いた直後、P1 の画面がまだ消えないうちに P1 の求めが届いても、P2 の帯2の上に P1 の窓を出さない', async () => {
    const server = await startBoth()
    const [slips, detail] = server.held
    expect([slips.patient, detail.patient]).toEqual([p1, p2])
    server.holding = false
    // 1つの act の中では、終わるまで描き直さない。P2 を当てた後、P1 の画面が消える前に、P1 の応答を届ける
    await act(async () => {
      detail.give(json(detailOf(p2)))
      await new Promise((r) => setTimeout(r, 30))
      slips.give(reasonRequired())
      await new Promise((r) => setTimeout(r, 30))
    })
    await settle()
    expect(squeeze(banner().textContent)).toContain(squeeze(p2.name))
    expect(screen.queryAllByRole('dialog')).toHaveLength(0)
    expect(server.reasoned).toEqual([])
  })

  it('P2 の読み込み中に P1 の処方箋を離れたら（#1539：押した時点で読み込みをやめる）、後から P2 の失敗が届いても、移った先の画面に、その失敗も、離れた画面のための P1 の窓も出さない', async () => {
    const server = await startBoth()
    await answer(server, 'slips', p1, reasonRequired())
    fireEvent.click(navItem('患者を探す（F2）'))
    await settle()
    await answer(server, 'detail', p2, json({ title: 'x', status: 500 }, 500))

    expect(server.held, 'P2 の応答は届いている').toHaveLength(0)
    expect(screenText()).not.toContain('患者の基本情報を読み込めませんでした')
    expect(screen.queryAllByRole('dialog')).toHaveLength(0)
    expect(squeeze(banner().textContent)).toContain(squeeze(p1.name))
  })

  it('#1539：P2 の読み込み中に、いま出ている P1 の処方箋をもう一度押して残ったら、待たせていた P1 の窓が出る（黙って読めないままにしない）', async () => {
    const server = await startBoth()
    await answer(server, 'slips', p1, reasonRequired())
    expect(screen.queryAllByRole('dialog')).toHaveLength(0)
    fireEvent.click(navItem('この患者の処方箋'))
    await settle()
    expect(squeeze(screen.getByRole('dialog').textContent)).toContain(squeeze(p1.name))
    await answer(server, 'detail', p2, json(detailOf(p2)))
    expect(squeeze(banner().textContent)).toContain(squeeze(p1.name))
    expect(squeeze(screen.getByRole('dialog').textContent)).toContain(squeeze(p1.name))
  })
})

describe('#1207 窓を待つ求めの順番（reasonAsks）', () => {
  const setup = () => {
    const pendingOpen = { current: null as number | null }
    const { result } = renderHook(() => useReasonAsks(pendingOpen))
    const answers: Record<string, AccessReason | null> = {}
    const ask = async (kind: 'open' | 'read', token: number, identityText: string, onChosen?: (r: AccessReason) => void) => {
      await act(async () => {
        void result.current.ask({ kind, token, identity: identityText, onChosen }).then((r) => {
          answers[identityText] = r
        })
      })
    }
    return { pendingOpen, result, answers, ask, shown: () => result.current.prompt?.identity ?? null }
  }

  it('窓を待っている間に、さらに別の患者を開き始めたら、前に開き始めた患者の窓は出さずに終え、後の患者の窓を出す。出ている窓は替えない', async () => {
    const { pendingOpen, result, answers, ask, shown } = setup()
    await ask('read', 1, 'P1')
    pendingOpen.current = 2
    await ask('open', 2, 'P2')
    pendingOpen.current = 3
    await act(async () => result.current.dropWaiting('open'))
    await ask('open', 3, 'P3')
    expect(shown()).toBe('P1')
    expect(answers).toEqual({ P2: null })
    await act(async () => result.current.prompt!.cancel())
    expect(shown()).toBe('P3')
    expect(answers).toEqual({ P1: null, P2: null })
  })

  it('答え終わった窓をもう一度操作しても（二度押し）、次に出た患者の答えにしない', async () => {
    const { pendingOpen, result, answers, ask, shown } = setup()
    const chosen = vi.fn()
    await ask('read', 1, 'P1')
    pendingOpen.current = 2
    await ask('open', 2, 'P2', chosen)
    const first = result.current.prompt!
    await act(async () => {
      first.choose('other')
      first.choose('other')
      first.cancel()
    })
    expect(shown()).toBe('P2')
    expect(answers).toEqual({ P1: 'other' })
    expect(chosen).not.toHaveBeenCalled()
  })

  it('患者が開いた・閉じたら、出ている窓も待っている求めも「選ばずに閉じた」で終わる', async () => {
    const { result, answers, ask, shown } = setup()
    await ask('read', 1, 'P1')
    await ask('open', 2, 'P2')
    await act(async () => result.current.endAll())
    expect(shown()).toBeNull()
    expect(answers).toEqual({ P1: null, P2: null })
  })
})
