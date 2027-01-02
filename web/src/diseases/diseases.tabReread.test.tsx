// 医師の病名の一覧（面D1）を、診察画面の指示の面の［病名］のタブに戻ったときに読み直す（#941。diseases-ui.md 14.7 の「受付の中で画面を切り替えたとき」、REQ-407 の8、HZ-155）。
// 面D1 はタブを離れても消さずに残す（keepMounted）ので、戻ったときの読み直しがないと、別の医師が取消した病名が最長3分は古い表示の印なしに残る。
// 業務画面（Workspace）ごと、偽のAPIで動かす。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const otherDoctor = { staffId: 'd-2', displayName: '架空 二郎' }
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const acceptedAt = '2026-12-04T00:02:00Z'

type Who = { patientId: string; patientNumber: string; name: string; nameKana: string; encounterId: string }
const taro: Who = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', encounterId: 'e-1' }
const hanako: Who = { patientId: 'p-2', patientNumber: '56780', name: '架空　花子', nameKana: 'カクウ　ハナコ', encounterId: 'e-2' }
const people = [taro, hanako]

/** 医師の一覧（GET /api/encounters/{id}/diseases）の今の病名の行（diseases.md 6.4）。 */
function row(diseaseId: string, name: string) {
  return {
    diseaseId,
    versionId: `v-${diseaseId}`,
    versionNumber: 1,
    changeKind: 'added',
    correctionReason: null,
    name: { coded: true, code: `ZD${diseaseId}`, claimCode: '9000003', name, releaseId: 'rel-cur', source: 'ZERO架空マスタ', version: '2026.12.2' },
    modifiers: [],
    displayName: name,
    startedOn: '2026-12-01',
    suspected: false,
    primary: false,
    outcome: 'none',
    outcomeOn: null,
    finalizedBy: doctor,
    finalizedAt: '2026-12-01T01:12:00Z',
    encounterId: 'e-0',
    availability: 'ok',
    changedInThisEncounter: false,
    lastCorrectedVersionNumber: null,
  }
}

/** 一覧の取消した病名の1件（diseases.md 15.5.4）。 */
function cancelledItem(diseaseId: string, name: string) {
  return {
    diseaseId,
    versionNumber: 1,
    displayName: name,
    startedOn: '2026-12-01',
    outcome: 'none',
    outcomeOn: null,
    cancellation: { cancelledAt: '2026-12-04T01:40:00Z', cancelledBy: otherDoctor, cause: 'other', reason: '架空の理由：検査の結果、当てはまらなかった。', cancelledVersionNumber: 1, encounterId: 'e-1' },
  }
}

type DiseaseList = { current: unknown[]; cancelled: unknown[] }
/** 太郎の受付の、別の医師が「架空の高血圧症」を取消す前と後の一覧。 */
const beforeCancel: DiseaseList = { current: [row('dz-1', '架空の脂質異常症'), row('dz-2', '架空の高血圧症')], cancelled: [] }
const afterCancel: DiseaseList = { current: [row('dz-1', '架空の脂質異常症')], cancelled: [cancelledItem('dz-2', '架空の高血圧症')] }

/**
 * 病名の一覧の答え（遅らせるときは Promise を返す）。開いたときの読みと、最初に［病名］のタブを選んだときの読みが1回か2回かは
 * 面が作られる時機で変わるので、試験は読みの回数を決め打ちせず、試験の中で切り替える「サーバーの今の状態」で答えを決める。
 */
type ListAnswer = (who: Who) => DiseaseList | Promise<DiseaseList>

function fakeServer(answer: ListAnswer) {
  const reads: string[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters' && method === 'GET')
        return json({
          serviceDate: '2026-12-04',
          serverNow: '2026-12-04T01:42:00Z',
          items: people.map((p) => ({
            encounterId: p.encounterId, status: 'in_examination', patientId: p.patientId, patientNumber: p.patientNumber, name: p.name, nameKana: p.nameKana,
            birthDate: '1980-01-01', sex: 'male', age: 46, hasSameKana: false, hasActiveIdentityLink: false, acceptedAt,
            department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return',
            billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
          })),
        })
      for (const p of people) {
        const e = p.encounterId
        if (url === `/api/encounters/${e}`)
          return json({ encounterId: e, patientId: p.patientId, serviceDate: '2026-12-04', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
        if (url === `/api/encounters/${e}/records`) return json({ encounterId: e, patientId: p.patientId, finalizedVersions: [], myDrafts: [], otherDrafts: [] })
        if (url === `/api/encounters/${e}/prescriptions`) return json({ encounterId: e, patientId: p.patientId, finalized: [], myDrafts: [], otherDrafts: [] })
        if (url === `/api/encounters/${e}/diseases` && method === 'GET') {
          reads.push(e)
          const body = await answer(p)
          return json({ encounterId: e, patientId: p.patientId, ...body })
        }
      }
      if (url === '/api/order-masters/usages') return json({ items: [] })
      const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
      const p = m === null ? undefined : people.find((q) => q.patientId === m[1])
      if (p !== undefined && method === 'GET')
        return json({
          patientId: p.patientId, patientNumber: p.patientNumber, name: p.name, nameKana: p.nameKana, birthDate: '1980-01-01', sex: 'male', age: 46, hasSameKana: false, hasActiveIdentityLink: false,
          demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
          postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
        })
      return new Response('', { status: 404 })
    }),
  )
  return { reads: (e: string) => reads.filter((r) => r === e).length }
}

const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view', 'order.confirm', 'order.confirm.view'],
  idleTimeoutSeconds: 600, environment: null,
}

const orderTabs = () => within(screen.getByRole('tablist', { name: '指示の面' }))
const goTab = (name: RegExp) => fireEvent.click(orderTabs().getByRole('tab', { name }))
// 病名のタブを離れている間も面D1 は消さずに隠すだけなので、隠れている間も同じ面を探せるようにする
const diseaseList = () => screen.getByRole('region', { name: '病名の一覧', hidden: true })

const settle = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 30))
  })

/** 受付一覧から、その患者の診察画面を開き、指示の面の［病名］のタブを選んで、一覧が読めるまで待つ（最後に読めた時刻が出るまで）。 */
async function openExam(who: Who, first: boolean) {
  if (first) render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: new RegExp(who.name) }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  // 病名のタブは指示の面の中（参照の面にも［病名・既往歴］のタブがあるので、指示の面の中で選ぶ）
  await screen.findByRole('tablist', { name: '指示の面' })
  goTab(/^病名/)
  await waitFor(() => expect(diseaseList().textContent).toMatch(/\d\d:\d\d 時点/))
  await settle()
}

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe('#941・14.7：面D1 は、指示の面の［病名］のタブに戻ったときに読み直す（REQ-407 の8、HZ-155）', () => {
  it('REQ407_8_#941_［病名］のタブを離れて戻ると、15秒たっていなくても一覧の読み直しの要求が出て、その間に取消された病名が今の病名の表から消え、取消の段に移る（病名以外のタブの間の移動では読まない）', async () => {
    let state = beforeCancel
    const server = fakeServer(() => state)
    await openExam(taro, true)
    expect(within(diseaseList()).getByText('架空の高血圧症')).toBeTruthy()
    expect(within(diseaseList()).queryByText(/取消（/)).toBeNull()
    const base = server.reads('e-1')

    // 開いている間に、別の医師が「架空の高血圧症」を取消した
    state = afterCancel
    goTab(/^処方/)
    await settle()
    goTab(/^検査/)
    await settle()
    // 病名以外のタブの間を移っても、病名の一覧は読まない。離れている間の面D1 は前の表示のまま
    expect(server.reads('e-1')).toBe(base)

    goTab(/^病名/)
    await waitFor(() => expect(server.reads('e-1')).toBe(base + 1))
    await waitFor(() => expect(within(diseaseList()).queryByText('架空の高血圧症')).toBeNull())
    expect(within(diseaseList()).getByText('架空の脂質異常症')).toBeTruthy()
    expect(within(diseaseList()).getByText('取消（1件）')).toBeTruthy()
  })

  it('REQ407_8_#941（破線の枠は画面の確認）_3分を超えて「古い表示」になった面D1 は、［病名］のタブに戻ると読み直して古い表示の印と注意の知らせが消え、最後に読めた時刻が新しくなる', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date('2026-12-04T01:30:00Z') })
    const server = fakeServer(() => ({ current: [row('dz-1', '架空の脂質異常症')], cancelled: [] }))
    await openExam(taro, true)
    expect(diseaseList().textContent).toContain('10:30 時点')
    const base = server.reads('e-1')
    goTab(/^処方/)
    await act(async () => {
      vi.advanceTimersByTime(185_000)
    })
    expect(await within(diseaseList()).findByText('古い表示')).toBeTruthy()
    expect(server.reads('e-1')).toBe(base)
    goTab(/^病名/)
    await waitFor(() => expect(server.reads('e-1')).toBe(base + 1))
    await waitFor(() => expect(within(diseaseList()).queryByText('古い表示')).toBeNull())
    expect(diseaseList().textContent).not.toContain('3分以上前')
    expect(diseaseList().textContent).toContain('10:33 時点')
  })

  it('REQ407_8_#941_DU-3：タブを行き来して読み直しが重なったら、最後に頼んだ読みだけを当てる（遅れて届いた前の読みで、取消された病名を戻さない）', async () => {
    let releaseOld: (() => void) | null = null
    let mode: 'before' | 'hold' | 'after' = 'before'
    const server = fakeServer(() => {
      if (mode === 'before') return beforeCancel
      if (mode === 'hold') return new Promise<DiseaseList>((resolve) => (releaseOld = () => resolve(beforeCancel)))
      return afterCancel
    })
    await openExam(taro, true)
    const base = server.reads('e-1')
    // 1回目の戻り：取消の前の一覧を、2回目の戻りの答えより後に遅れて返す
    mode = 'hold'
    goTab(/^処方/)
    goTab(/^病名/)
    await waitFor(() => expect(server.reads('e-1')).toBe(base + 1))
    // 2回目の戻り：取消の後の一覧
    mode = 'after'
    goTab(/^処方/)
    goTab(/^病名/)
    await waitFor(() => expect(server.reads('e-1')).toBe(base + 2))
    await waitFor(() => expect(within(diseaseList()).queryByText('架空の高血圧症')).toBeNull())
    expect(releaseOld).not.toBeNull()
    await act(async () => {
      releaseOld?.()
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(within(diseaseList()).queryByText('架空の高血圧症')).toBeNull()
    expect(within(diseaseList()).getByText('取消（1件）')).toBeTruthy()
  })

  it('REQ407_8_#941_DU-3：タブに戻ったときの読み直しが届く前に別の患者の診察画面に移ったら、遅れて届いた前の患者の病名を出さない', async () => {
    let releaseTaro: (() => void) | null = null
    let hold = false
    const server = fakeServer((who) => {
      if (who.patientId === 'p-2') return { current: [row('dz-9', '架空の花粉症')], cancelled: [] }
      if (hold) return new Promise<DiseaseList>((resolve) => (releaseTaro = () => resolve(beforeCancel)))
      return beforeCancel
    })
    await openExam(taro, true)
    const base = server.reads('e-1')
    hold = true
    goTab(/^処方/)
    goTab(/^病名/)
    await waitFor(() => expect(server.reads('e-1')).toBe(base + 1))
    await openExam(hanako, false)
    expect(within(diseaseList()).getByText('架空の花粉症')).toBeTruthy()
    expect(releaseTaro).not.toBeNull()
    await act(async () => {
      releaseTaro?.()
      await new Promise((r) => setTimeout(r, 30))
    })
    expect(within(diseaseList()).queryByText('架空の脂質異常症')).toBeNull()
    expect(within(diseaseList()).queryByText('架空の高血圧症')).toBeNull()
    expect(within(diseaseList()).getByText('架空の花粉症')).toBeTruthy()
    expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain('架空　花子')
  })
})
