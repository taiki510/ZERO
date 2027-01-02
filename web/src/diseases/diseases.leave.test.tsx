// 病名の面の入れかけ・結果の分からない確定があるまま、診察画面を離れる・帯2で患者を替えるときの知らせ（#544、diseases-ui.md 7節の「帯2で別の患者に替える」・7.1、9節）。
// 病名は下書きを持たないので、記録の下書きの保存が済んでも黙って移らず、何が失われるかを書いて確かめる。業務画面（Workspace）ごと、偽のAPIで動かす。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const acceptedAt = '2026-12-04T00:02:00Z'

function fakeServer(diseasePost: () => Response) {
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
          items: [
            {
              encounterId: 'e-1', status: 'in_examination', ...taro, age: 46, hasSameKana: false, hasActiveIdentityLink: false, acceptedAt,
              department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return',
              billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
            },
          ],
        })
      if (url === '/api/encounters/e-1')
        return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-04', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
      if (url === '/api/encounters/e-1/records') return json({ encounterId: 'e-1', patientId: 'p-1', finalizedVersions: [], myDrafts: [], otherDrafts: [] })
      if (url === '/api/encounters/e-1/prescriptions') return json({ encounterId: 'e-1', patientId: 'p-1', finalized: [], myDrafts: [], otherDrafts: [] })
      if (url === '/api/order-masters/usages') return json({ items: [] })
      if (url === '/api/encounters/e-1/diseases' && method === 'GET') return json({ encounterId: 'e-1', patientId: 'p-1', current: [] })
      if (url === '/api/encounters/e-1/diseases' && method === 'POST') return diseasePost()
      if (url.startsWith('/api/order-masters/diseases'))
        return json({ items: [{ releaseId: 'rel', source: 'ZERO架空マスタ', version: '2026.12.1', code: 'ZD0001', name: '2型糖尿病', claimCode: '9000101' }] })
      const m = /^\/api\/patients\/([^/?]+)(.*)$/.exec(url)
      if (m && method === 'GET' && m[2].startsWith('?') === false && m[2] === '')
        return json({
          ...taro, age: 46, hasSameKana: false, hasActiveIdentityLink: false,
          demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
          postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
        })
      if (m && method === 'GET' && m[2].startsWith('?'))
        return json({
          ...taro, age: 46, hasSameKana: false, hasActiveIdentityLink: false,
          demographicsVersion: { versionId: 'v-p-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
          postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
        })
      return new Response('', { status: 404 })
    }),
  )
}

const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view', 'order.confirm', 'order.confirm.view'],
  idleTimeoutSeconds: 600, environment: null,
}

// 一覧を読み込む間は［病名を付ける］が押せない（disabled）ので、押せるようになってから押す
async function openAdd() {
  const add = await screen.findByRole('button', { name: '病名を付ける' })
  await waitFor(() => expect(add.hasAttribute('disabled')).toBe(false))
  fireEvent.click(add)
}

async function openDiseaseTab(choose = true) {
  render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name: /架空　太郎/ }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  // #666：病名のタブは指示の面の中（参照の面にも［病名・既往歴］のタブがあるので、指示の面の中で選ぶ）
  fireEvent.click(within(await screen.findByRole('tablist', { name: '指示の面' })).getByRole('tab', { name: /^病名/ }))
  await openAdd()
  if (!choose) return
  fireEvent.change(screen.getByRole('combobox', { name: '病名' }), { target: { value: '2型' } })
  fireEvent.click(await screen.findByRole('option', { name: /^2型糖尿病/ }))
}

const leave = () => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('7節・7.1：病名の入れかけ・結果の分からない確定があるまま診察画面を離れる', () => {
  it('7_入れかけの病名があれば、黙って移らず「入れかけの病名があります」と確かめ、残れば入力が残る', async () => {
    fakeServer(() => json({}, 500))
    await openDiseaseTab()
    leave()
    const dialog = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    expect(dialog.textContent).toContain('入れかけの病名があります（病名は確定するまで保存されません）。離れると、入れた内容は失われます。')
    fireEvent.click(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    expect((screen.getByRole('combobox', { name: '病名' }) as HTMLInputElement).value).toBe('2型糖尿病')
  })

  it('#1475 病名の欄に打っただけ（まだ選んでいない）でも、入れかけの病名として確かめる。残れば打った文字が残り、［打った文字を消す］の後は確かめずに移る', async () => {
    fakeServer(() => json({}, 500))
    await openDiseaseTab(false)
    const box = () => screen.getByRole<HTMLInputElement>('combobox', { name: '病名' })
    fireEvent.change(box(), { target: { value: '打っただけの病名' } })
    await expectAsks('打っただけの病名')
    leave()
    const dialog = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    expect(dialog.textContent).toContain('入れかけの病名があります（病名は確定するまで保存されません）。離れると、入れた内容は失われます。')
    fireEvent.click(within(dialog).getByRole('button', { name: 'この画面に残る' }))
    expect(box().value).toBe('打っただけの病名')
    fireEvent.click(screen.getByRole('button', { name: '打った文字を消す' }))
    await expectNoAsk('打った文字を消した後')
    leave()
    await screen.findByRole('table', { name: /本日の受付/ })
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('7.1_確定できたかどうか分かっていない間に離れようとすると、［確定されたか確かめる］が消えることを知らせる', async () => {
    fakeServer(() => json({ type: 'urn:zero:problem:commit-outcome-unknown', status: 503 }, 503))
    await openDiseaseTab()
    // #666：記録の面の確定の帯にも同じ名前のボタンが常に出るので、指示の面（病名の面）の中のボタンを押す
    fireEvent.click(within(screen.getByRole('region', { name: '今回の指示' })).getByRole('button', { name: '内容を確かめて確定する' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '確定する' }))
    fireEvent.click(await within(screen.getByRole('dialog')).findByRole('button', { name: 'やめる' }))
    await act(async () => {})
    leave()
    const dialog = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    expect(dialog.textContent).toContain('病名を確定できたかどうか分かっていません。')
    expect(dialog.textContent).toContain('［確定されたか確かめる］')
  })
})

// #1363（リスクA）の実装前の受入テスト。対象の表のほかの行と考え方は shell/leaveSite.acceptance.test.tsx。qa が書いた。
describe('#1363 受入条件1・HZ-110：診察画面の病名の入れかけ・結果不明があるとき、再読み込み・閉じる・戻るでもブラウザの確かめが出る', () => {
  it('病名を選んだだけ（まだ確定していない）', async () => {
    fakeServer(() => json({}, 500))
    await openDiseaseTab()
    await expectAsks('病名の入れかけ')
    expect(screen.getByRole<HTMLInputElement>('combobox', { name: '病名' }).value).toBe('2型糖尿病')
  })

  it('病名を確定できたかどうか分からない間（窓を閉じた後）', async () => {
    fakeServer(() => json({ type: 'urn:zero:problem:commit-outcome-unknown', status: 503 }, 503))
    await openDiseaseTab()
    fireEvent.click(within(screen.getByRole('region', { name: '今回の指示' })).getByRole('button', { name: '内容を確かめて確定する' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '確定する' }))
    fireEvent.click(await within(screen.getByRole('dialog')).findByRole('button', { name: 'やめる' }))
    await expectAsks('病名の結果不明')
  })

  it('入れかけを捨てて受付一覧へ移った後は出ない', async () => {
    fakeServer(() => json({}, 500))
    await openDiseaseTab()
    await expectAsks('病名の入れかけ')
    leave()
    fireEvent.click(within(await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })).getByRole('button', { name: '入力を捨てて移る' }))
    await screen.findByRole('table', { name: /本日の受付/ })
    await expectNoAsk('受付一覧へ移った後')
  })
})
