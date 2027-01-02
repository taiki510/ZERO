// #89 の「遅れて届いた応答を捨てる守り」（HZ-006・HZ-007）のうち、受入テスト（Workspace.issue89.test.tsx）になかったものを、Workspace を通して確かめる
// （docs/specs/patient-background.md 10.5節の表。PR #405 のコードのレビューの必須2）。実装者が書いた試験。
// 契機の配線（書き込みの後の R3・409 の後の読み直し・節K2 の読む口・診察画面の節K2）が守りの外に出る変更で落ちるよう、画面の操作から要求を出す。
// R4・R5 の refresh の口の遅れた応答と、7.1・7.2 の refresh の別の患者の応答は、時計を進める必要があるので background.test.tsx で確かめる。
// どれも、患者A（架空）の応答を試験の側で止めたまま患者B（架空）を開き、Bの表示が出てから Aの応答を届け、Bの表示が変わらないことを見る。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeAll, describe, expect, it as vitestIt, vi } from 'vitest'
import type { Session } from '../auth/session'
import { settleTestBody, trackTestBody } from '../testing/leftoverTestBody'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

/** 本体を trackTestBody で包む it。時間切れになった本体が、後の試験の画面と act に残らないようにする（#707。afterEach で終わりを待つ）。 */
const it = (name: string, body: () => Promise<void> | void) => vitestIt(name, trackTestBody(body))

const staff = { staffId: 's-1', displayName: '架空 医師' }
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

type Row = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; sex: string }
const taro: Row = { patientId: 'p-1', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', sex: 'male' }
const jiro: Row = { patientId: 'p-2', patientNumber: '12357', name: '試験　次郎', nameKana: 'シケン　ジロウ', birthDate: '1975-05-05', sex: 'male' }

type State = 'none' | 'present'

/** アレルギーの応答。'none' は3分類とも「なし（確認済み）」、'present' は薬に件（原因 cause）がある。 */
function allergyBody(patientId: string, state: State, cause = '架空薬A', versionId = `v-${patientId}`) {
  const none = { stateEventId: 'e-1', confirmedAt: '2026-11-02T01:00:00Z', confirmedOn: '2026-11-02', confirmedBy: staff, source: 'self_report' }
  const cat = (category: string) =>
    state === 'present' && category === 'drug'
      ? { category, status: 'present', stateEventId: 'e-2', stateVersion: 1, noneConfirmation: null, entries: [{ entryId: `a-${patientId}`, versionId, version: 1, cause, symptom: null, createdAt: '2026-12-01T00:00:00Z', createdBy: staff, recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff }] }
      : state === 'none'
        ? { category, status: 'none_confirmed', stateEventId: 'e-1', stateVersion: 1, noneConfirmation: none, entries: [] }
        : { category, status: 'unconfirmed', stateEventId: null, stateVersion: 0, noneConfirmation: null, entries: [] }
  return {
    patientId,
    readAt: '2026-12-07T01:00:00Z',
    visibleCategories: ['drug', 'food', 'other'],
    hiddenCategories: [],
    summary:
      state === 'none'
        ? { overall: 'none_confirmed', presentCategories: [], unconfirmedCategories: [], noneConfirmedCategories: ['drug', 'food', 'other'], oldestConfirmedOn: '2026-11-02' }
        : { overall: 'present', presentCategories: ['drug'], unconfirmedCategories: ['food', 'other'], noneConfirmedCategories: [], oldestConfirmedOn: null },
    categories: ['drug', 'food', 'other'].map(cat),
    linkedPatients: [],
    history: null,
    openToken: `token-${patientId}`,
  }
}

/** 既往歴・他院の処方薬の応答。'none' は両方「なし（確認済み）」、'present' は他院の処方薬に服用中の件（薬の名前 drug）がある。 */
function medicalBody(patientId: string, state: State, drug = '架空薬B', versionId = `ov-${patientId}`) {
  const none = { stateEventId: 'm-1', confirmedAt: '2026-11-02T01:00:00Z', confirmedOn: '2026-11-02', confirmedBy: staff, source: 'self_report', lastCheckedOn: null }
  const entry = {
    entryId: `o-${patientId}`, versionId, version: 1, conditionName: null, period: null, note: null, drugName: drug, dosage: null,
    prescriber: { kind: 'otc_supplement', name: null }, source: 'self_report', endedPeriod: null, lastCheckedOn: null, discontinuedOn: null, discontinuedBy: null,
    recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff,
  }
  return {
    patientId,
    medicalHistory: state === 'none' ? { status: 'none_confirmed', stateEventId: 'm-1', noneConfirmation: none, entries: [] } : { status: 'unconfirmed', stateEventId: null, noneConfirmation: null, entries: [] },
    outsideMedications:
      state === 'none'
        ? { status: 'none_confirmed', stateEventId: 'm-2', noneConfirmation: none, activeEntries: [], discontinuedEntries: [] }
        : { status: 'active_present', stateEventId: 'm-3', noneConfirmation: null, activeEntries: [entry], discontinuedEntries: [] },
    history: null,
    openToken: `mtoken-${patientId}`,
  }
}

type Handler = (patientId: string, url: string) => Promise<Response> | Response

function fakeServer(handlers: { allergy: Handler; medical: Handler; write?: () => Response }) {
  const writes: string[] = []
  const writeBodies: Record<string, unknown>[] = []
  const identity = (r: Row) => ({ ...r, age: 46, hasSameKana: false, hasActiveIdentityLink: false })
  const detail = (r: Row) => ({
    ...identity(r),
    demographicsVersion: { versionId: `v-${r.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
    postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: staff,
    identityLinks: [], pendingCorrectionReview: false, visitInfoAvailable: false, lastVisitDate: null, versions: [], identityLinkHistory: [],
  })
  const encounterRow = (r: Row, encounterId: string) => ({
    encounterId, status: 'in_examination', ...identity(r), acceptedAt: '2026-12-04T00:02:00Z', department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: staff, visitKind: 'return', billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false },
  })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/patients/search') return json({ results: [taro, jiro].filter((r) => Number(body?.patientNumber) === Number(r.patientNumber)).map(identity), truncated: false })
      if (url === '/api/encounters' && method === 'GET') return json({ serviceDate: '2026-12-04', serverNow: '2026-12-04T01:42:00Z', items: [encounterRow(taro, 'e-1'), encounterRow(jiro, 'e-2')] })
      const enc = /^\/api\/encounters\/([^/]+)$/.exec(url)
      if (enc) return json({ encounterId: enc[1], patientId: enc[1] === 'e-1' ? 'p-1' : 'p-2', serviceDate: '2026-12-04', acceptedAt: '2026-12-04T00:02:00Z', department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: staff, visitKind: 'return', status: 'in_examination' })
      const records = /^\/api\/encounters\/([^/]+)\/records$/.exec(url)
      if (records && method === 'GET') return json({ encounterId: records[1], patientId: records[1] === 'e-1' ? 'p-1' : 'p-2', finalizedVersions: [], myDrafts: [], otherDrafts: [] })
      const read = /^\/api\/patients\/([^/?]+)\/(allergies|medical-background)(?:\/refresh)?(\?.*)?$/.exec(url)
      if (read && method === 'GET') return read[2] === 'allergies' ? handlers.allergy(read[1], url) : handlers.medical(read[1], url)
      if (method === 'POST' && /^\/api\/patients\/[^/]+\/(allergies|medical-background)\//.test(url)) {
        writes.push(url)
        writeBodies.push(body ?? {})
        return handlers.write?.() ?? json({ versionId: 'v-new', stateEventId: null, recordedBy: staff })
      }
      const m = /^\/api\/patients\/([^/?]+)(\?.*)?$/.exec(url)
      if (m && method === 'GET') {
        const r = [taro, jiro].find((x) => x.patientId === m[1])
        return r ? json(detail(r)) : json({}, 404)
      }
      return new Response('', { status: 404 })
    }),
  )
  return Object.assign(writes, { bodies: writeBodies })
}

/** 止めた応答。release で、止めたすべての応答を届ける。 */
function holder() {
  const pending: ((r: Response) => void)[] = []
  return {
    hold: () => new Promise<Response>((resolve) => pending.push(resolve)),
    get count() {
      return pending.length
    },
    release: async (make: () => Response) => {
      const all = pending.splice(0)
      await act(async () => {
        for (const r of all) r(make())
        await new Promise((r) => setTimeout(r, 0))
      })
      await act(async () => {
        await new Promise((r) => setTimeout(r, 0))
      })
    },
  }
}

const session: Session = {
  userId: 'dev-doctor',
  displayName: '架空 医師',
  roles: ['physician'],
  permissions: [
    'patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view',
    'allergy.record', 'allergy.record.view', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view',
  ],
  idleTimeoutSeconds: 600, environment: null,
}

afterEach(async () => {
  cleanup()
  await settleTestBody() // 時間切れの本体が残っていれば、空の画面で失敗して終わるのを待ってから次へ（#707）
  vi.unstubAllGlobals()
  window.localStorage.clear()
  window.sessionStorage.clear()
})

const banner = () => screen.getByRole('region', { name: '開いている患者' })
const k1 = () => screen.getByRole('region', { name: /^アレルギー/ })
const k2 = () => screen.getByRole('region', { name: /^既往歴・他院の処方薬/ })
const nav = () => within(screen.getByRole('navigation', { name: '業務の行き先' }))

function renderTab() {
  return render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

// ファイルごとの作業者で最初に Workspace を描き、役割で要素を探すときにだけかかる準備（React と画面の部品の最初の実行、
// 役割の表の読み込み）を、1件目の試験の持ち時間から外す（#707）。手元では1件目だけが同じ流れの2件目の3倍ほど（0.34秒対0.12秒）
// かかり、その差の半分ほどがこの準備だった。混んだ CI ではこの差が何十倍にも延び、1件目だけが時間切れになっていた。
// 何も確かめない。持ち時間は試験と同じ 20 秒（既定の hookTimeout 10 秒では、1件目が受けていた混み方に足りない）。
beforeAll(() => {
  vi.stubGlobal('fetch', vi.fn(async () => new Response('', { status: 404 })))
  renderTab()
  nav()
  cleanup()
  vi.unstubAllGlobals()
}, 20000)

async function openByNumber(number: string, expectedName: RegExp) {
  fireEvent.click(nav().getByRole('button', { name: /患者を探す/ }))
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: number } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  const row = await screen.findByRole('row', { name: new RegExp(`患者ID ${number.padStart(7, '0')}`) })
  fireEvent.keyDown(row, { key: 'Enter' })
  await screen.findByRole('heading', { name: expectedName })
}

async function openExamOf(name: RegExp) {
  fireEvent.click(nav().getByRole('button', { name: '受付一覧' }))
  fireEvent.click(await screen.findByRole('row', { name }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  await screen.findByRole('heading', { name: /診察　対象：患者ID/ })
  // #666：既往歴・他院の処方薬（節K2）は、診察画面の参照の面の［病名・既往歴］のタブに移した（experience-design.md 5.2）。タブを選んでから見る
  fireEvent.click(within(screen.getByRole('tablist', { name: '参照の面' })).getByRole('tab', { name: /^病名・既往歴/ }))
}

/** Bの帯2・節K1 にBのアレルギー（あり。架空薬C）が出ていて、Aの「なし（確認済み）」が出ていない。 */
async function expectAllergyOfB() {
  await waitFor(() => expect(banner().textContent).toContain('アレルギー：あり（薬）'))
  await waitFor(() => expect(k1().textContent).toContain('架空薬C'))
}

describe('#89 遅れて届いた応答を捨てる：画面C（HZ-007。10.5節の表）', () => {
  for (const cause of ['write', 'conflict'] as const) {
    it(`HZ007_late_reread_after_write_or_conflict_of_previous_patient_is_discarded(${cause})：Aの書き込みの後の読み直しの応答が、Bを開いた後に届いても、Bの帯2・節K1 に出ない`, async () => {
      const heldA = holder()
      let writtenA = false
      fakeServer({
        allergy: (id) => (id === 'p-1' ? (writtenA ? heldA.hold() : json(allergyBody('p-1', 'present', '架空薬A'))) : json(allergyBody('p-2', 'present', '架空薬C'))),
        medical: (id) => json(medicalBody(id, 'present')),
        write: () => {
          writtenA = true
          return cause === 'write'
            ? json({ versionId: 'v-new', stateEventId: null, recordedBy: staff })
            : json({ type: 'urn:zero:problem:version-conflict', title: 'x', status: 409 }, 409)
        },
      })
      renderTab()
      await openByNumber('12340', /基本情報：試験　太郎/)
      await waitFor(() => expect(k1().textContent).toContain('架空薬A'))

      // Aの薬のアレルギーを取り消す（書き込みの応答の後に、R3 の読み直しが出る）
      fireEvent.click(within(k1()).getByRole('button', { name: '取り消す' }))
      const dialog = await screen.findByRole('dialog')
      fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '入力の誤り' } })
      fireEvent.click(within(dialog).getByRole('button', { name: '取り消す' }))
      await waitFor(() => expect(heldA.count).toBeGreaterThan(0)) // Aの読み直しを止めている

      await openByNumber('12357', /基本情報：試験　次郎/)
      await expectAllergyOfB()
      const before = { banner: banner().textContent, k1: k1().textContent }

      await heldA.release(() => json(allergyBody('p-1', 'none')))
      expect(banner().textContent).toBe(before.banner) // Bの内容と「HH:MM 時点」が変わらない
      expect(k1().textContent).toBe(before.k1)
      expect(k1().textContent).not.toContain('確認日 2026/11/02') // Aの「なし（確認済み）」の行
    })
  }

  it('HZ007_late_medical_open_response_of_previous_patient_is_discarded：Aの既往歴・他院の処方薬（7.2）の応答が、Bを開いた後に届いても、Bの節K2 に出ない', async () => {
    const heldA = holder()
    fakeServer({
      allergy: (id) => json(allergyBody(id, 'present', id === 'p-1' ? '架空薬A' : '架空薬C')),
      medical: (id) => (id === 'p-1' ? heldA.hold() : json(medicalBody('p-2', 'present', '架空薬D'))),
    })
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)
    await waitFor(() => expect(heldA.count).toBeGreaterThan(0))
    await openByNumber('12357', /基本情報：試験　次郎/)
    await waitFor(() => expect(k2().textContent).toContain('架空薬D'))
    const before = k2().textContent

    await heldA.release(() => json(medicalBody('p-1', 'none')))
    expect(k2().textContent).toBe(before)
    expect(k2().textContent).not.toContain('状態：なし（確認済み')
  })

  it('HZ006_response_with_other_patient_id_in_same_open_session_shows_unreadable(7.2)：節K2 の応答の patientId が開いている患者と違えば、表示に使わず「読み込めなかった」にする', async () => {
    fakeServer({ allergy: (id) => json(allergyBody(id, 'present')), medical: () => json(medicalBody('p-9', 'none')) })
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)
    await waitFor(() => expect(k2().textContent).toContain('読み込めなかった'))
    expect(k2().textContent).not.toContain('状態：なし（確認済み')
  })
})

describe('#89 遅れて届いた応答を捨てる：診察画面の節K2（HZ-007。10.5節の表）', () => {
  it('HZ007_late_response_is_discarded_in_visit_screen_section_k2(open)：Aの診察画面で止めた節K2 の応答が、Bの診察画面を開いた後に届いても、Bの節K2 に出ない', async () => {
    const heldA = holder()
    fakeServer({
      allergy: (id) => json(allergyBody(id, 'present', id === 'p-1' ? '架空薬A' : '架空薬C')),
      medical: (id) => (id === 'p-1' ? heldA.hold() : json(medicalBody('p-2', 'present', '架空薬D'))),
    })
    renderTab()
    await openExamOf(/試験　太郎/)
    await waitFor(() => expect(heldA.count).toBeGreaterThan(0))
    await openExamOf(/試験　次郎/)
    await waitFor(() => expect(k2().textContent).toContain('架空薬D'))
    const before = k2().textContent

    await heldA.release(() => json(medicalBody('p-1', 'none')))
    expect(k2().textContent).toBe(before)
    expect(k2().textContent).not.toContain('状態：なし（確認済み')
  })

  it('HZ007_late_response_is_discarded_in_visit_screen_section_k2(reread_after_write)：Aの診察画面の「変わりない」の後の読み直しの応答が、Bの診察画面を開いた後に届いても、Bの節K2 に出ない', async () => {
    const heldA = holder()
    let writtenA = false
    const writes = fakeServer({
      allergy: (id) => json(allergyBody(id, 'present', id === 'p-1' ? '架空薬A' : '架空薬C')),
      medical: (id) => (id === 'p-1' ? (writtenA ? heldA.hold() : json(medicalBody('p-1', 'present', '架空薬B'))) : json(medicalBody('p-2', 'present', '架空薬D'))),
      write: () => {
        writtenA = true
        return json({ versionId: 'v-new', stateEventId: null, recordedBy: staff })
      },
    })
    renderTab()
    await openExamOf(/試験　太郎/)
    await waitFor(() => expect(k2().textContent).toContain('架空薬B'))
    fireEvent.click(within(k2()).getByRole('button', { name: '変わりない' }))
    await waitFor(() => expect(heldA.count).toBeGreaterThan(0))
    expect(writes.some((u) => u.startsWith('/api/patients/p-1/medical-background/'))).toBe(true)

    await openExamOf(/試験　次郎/)
    await waitFor(() => expect(k2().textContent).toContain('架空薬D'))
    const before = k2().textContent

    await heldA.release(() => json(medicalBody('p-1', 'none')))
    expect(k2().textContent).toBe(before)
    expect(k2().textContent).not.toContain('状態：なし（確認済み')
  })

  it('HZ007_late_response_is_discarded_in_visit_screen_section_k2(other_patient_id)：診察画面の節K2 で、応答の patientId が開いている患者と違えば「読み込めなかった」にする', async () => {
    fakeServer({ allergy: (id) => json(allergyBody(id, 'present')), medical: () => json(medicalBody('p-9', 'none')) })
    renderTab()
    await openExamOf(/試験　太郎/)
    await waitFor(() => expect(k2().textContent).toContain('読み込めなかった'))
    expect(k2().textContent).not.toContain('状態：なし（確認済み')
  })
})

describe('#89 確かめのダイアログから送って 409 を受けたとき（13.7節、REQ-205 の8・REQ-206 の8。PR #405 の動作確認のレビューの必須1）', () => {
  const conflict = () => json({ type: 'urn:zero:problem:version-conflict', title: 'x', status: 409 }, 409)

  it('REQ205_8_retract_dialog_conflict：取り消しで 409 を受けたら、ダイアログを閉じて知らせにフォーカスを置き、開き直すと理由が残っていて、読み直した版で送る', async () => {
    let conflicted = false
    const writes = fakeServer({
      allergy: (id) => json(allergyBody(id, 'present', conflicted ? '架空薬A（別の画面で訂正）' : '架空薬A', conflicted ? 'v-latest' : 'v-old')),
      medical: (id) => json(medicalBody(id, 'present')),
      write: () => {
        if (conflicted) return json({ versionId: 'v-new', stateEventId: null, recordedBy: staff })
        conflicted = true
        return conflict()
      },
    })
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)
    await waitFor(() => expect(k1().textContent).toContain('架空薬A'))

    fireEvent.click(within(k1()).getByRole('button', { name: '取り消す' }))
    let dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText(/取り消す理由/), { target: { value: '入力の誤り' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取り消す' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull()) // 古い内容のダイアログを開いたままにしない
    const alert = within(k1()).getByRole('alert')
    expect(alert.textContent).toContain('先に記録が変わりました')
    expect(document.activeElement?.contains(alert)).toBe(true)
    await waitFor(() => expect(k1().textContent).toContain('架空薬A（別の画面で訂正）')) // 読み直した最新の内容が見える
    expect(writes.bodies[0]).toMatchObject({ expectedVersionId: 'v-old' })

    fireEvent.click(within(k1()).getByRole('button', { name: '取り消す' }))
    dialog = await screen.findByRole('dialog')
    expect((within(dialog).getByLabelText(/取り消す理由/) as HTMLTextAreaElement).value).toBe('入力の誤り') // 入力を残す
    expect(dialog.textContent).toContain('架空薬A（別の画面で訂正）')
    fireEvent.click(within(dialog).getByRole('button', { name: '取り消す' }))
    await waitFor(() => expect(writes).toHaveLength(2))
    expect(writes.bodies[1]).toMatchObject({ expectedVersionId: 'v-latest', reason: '入力の誤り' })
  })

  it('REQ205_8_none_dialog_conflict：「なし（確認済み）」で 409 を受けたら、ダイアログを閉じて知らせを出し、開き直すと出どころが残っていて、読み直した台帳の行で送る', async () => {
    let conflicted = false
    const unconfirmedOther = (id: string) => {
      const b = allergyBody(id, 'present')
      return { ...b, categories: b.categories.map((c) => (c.category === 'other' ? { ...c, stateEventId: conflicted ? 'e-latest' : null } : c)) }
    }
    const writes = fakeServer({
      allergy: (id) => json(unconfirmedOther(id)),
      medical: (id) => json(medicalBody(id, 'present')),
      write: () => {
        if (conflicted) return json({ versionId: null, stateEventId: 'e-new', recordedBy: staff })
        conflicted = true
        return conflict()
      },
    })
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)
    await waitFor(() => expect(k1().textContent).toContain('架空薬A'))

    const otherRow = () => within(k1()).getByRole('row', { name: /^その他/ })
    fireEvent.click(within(otherRow()).getByRole('button', { name: 'なし（確認済み）を記録する' }))
    let dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText('出どころ（必須）'), { target: { value: 'self_report' } })
    fireEvent.click(within(dialog).getByRole('button', { name: 'なし（確認済み）を記録する' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(document.activeElement?.contains(within(k1()).getByRole('alert'))).toBe(true)
    expect(writes.bodies[0]).toMatchObject({ expectedStateEventId: null })

    await waitFor(() => expect(within(otherRow()).getByRole('button', { name: 'なし（確認済み）を記録する' })).toBeTruthy())
    fireEvent.click(within(otherRow()).getByRole('button', { name: 'なし（確認済み）を記録する' }))
    dialog = await screen.findByRole('dialog')
    expect((within(dialog).getByLabelText('出どころ（必須）') as HTMLSelectElement).value).toBe('self_report')
    fireEvent.click(within(dialog).getByRole('button', { name: 'なし（確認済み）を記録する' }))
    await waitFor(() => expect(writes).toHaveLength(2))
    expect(writes.bodies[1]).toMatchObject({ expectedStateEventId: 'e-latest', source: 'self_report' })
  })

  it('REQ206_8_discontinue_dialog_conflict：服用終了で 409 を受けたら、ダイアログを閉じて知らせにフォーカスを置き、開き直すと時期が残っていて、読み直した版で送る', async () => {
    let conflicted = false
    const writes = fakeServer({
      allergy: (id) => json(allergyBody(id, 'present')),
      medical: (id) => json(medicalBody(id, 'present', conflicted ? '架空薬B（別の画面で訂正）' : '架空薬B', conflicted ? 'ov-latest' : 'ov-old')),
      write: () => {
        if (conflicted) return json({ versionId: 'ov-new', stateEventId: null, recordedBy: staff })
        conflicted = true
        return conflict()
      },
    })
    renderTab()
    await openByNumber('12340', /基本情報：試験　太郎/)
    await waitFor(() => expect(k2().textContent).toContain('架空薬B'))

    fireEvent.click(within(k2()).getByRole('button', { name: '服用終了にする' }))
    let dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText(/服用終了の時期/), { target: { value: '2026年11月' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '服用終了にする' }))

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    const alert = within(k2()).getByRole('alert')
    expect(document.activeElement?.contains(alert)).toBe(true)
    await waitFor(() => expect(k2().textContent).toContain('架空薬B（別の画面で訂正）'))
    expect(writes.bodies[0]).toMatchObject({ expectedVersionId: 'ov-old' })

    fireEvent.click(within(k2()).getByRole('button', { name: '服用終了にする' }))
    dialog = await screen.findByRole('dialog')
    expect((within(dialog).getByLabelText(/服用終了の時期/) as HTMLInputElement).value).toBe('2026年11月')
    fireEvent.click(within(dialog).getByRole('button', { name: '服用終了にする' }))
    await waitFor(() => expect(writes).toHaveLength(2))
    expect(writes.bodies[1]).toMatchObject({ expectedVersionId: 'ov-latest', endedPeriod: '2026年11月' })
  })
})

describe('#820 結果が届いた後の続けての押しで、別の件に記録しない（UI-5-6・HZ-406。PR #1315 の動作確認の M2。実装者が書いた試験）', () => {
  /** 他院の薬2件（架空薬B・架空薬E）と、薬のアレルギー1件の患者。 */
  function twoDrugs(write?: () => Response) {
    const body = () => {
      const b = medicalBody('p-1', 'present', '架空薬B')
      const [first] = b.outsideMedications.activeEntries
      return { ...b, outsideMedications: { ...b.outsideMedications, activeEntries: [first, { ...first, entryId: 'o-second', versionId: 'ov-second', drugName: '架空薬E' }] } }
    }
    return fakeServer({ allergy: (id) => json(allergyBody(id, 'present')), medical: () => json(body()), write })
  }
  const same = (drug: string) => within(within(k2()).getAllByRole('listitem').find((l) => l.textContent?.includes(drug)) as HTMLElement).getByRole('button', { name: '変わりない' })
  const settle = () => act(async () => new Promise((r) => setTimeout(r, 0)))
  /** 時計（performance.now）だけを進める。待ちの実時間に左右されないようにする。 */
  function clock() {
    let ahead = 0
    const real = performance.now.bind(performance)
    const start = real()
    const spy = vi.spyOn(performance, 'now').mockImplementation(() => start + ahead)
    return { forward: (ms: number) => (ahead += ms), restore: () => spy.mockRestore() }
  }

  for (const [where, open] of [
    ['患者の基本情報', () => openByNumber('12340', /基本情報：試験　太郎/)],
    ['診察画面', () => openExamOf(/試験　太郎/)],
  ] as const) {
    for (const result of ['成功', '失敗'] as const) {
      it(`${where}・${result}：［変わりない］の後、別の薬の［変わりない］を続けて押しても（ダブルクリックの2回目・1回ずつの速い押し）送らず、フォーカスを知らせへ移す。受けなかった押しからも1秒を数え直し、間を置いた押しは送る`, async () => {
        const time = clock()
        try {
          const writes = twoDrugs(result === '成功' ? undefined : () => json({}, 500))
          renderTab()
          await open()
          await waitFor(() => expect(k2().textContent).toContain('架空薬E'))
          fireEvent.click(same('架空薬E'), { detail: 1 })
          const text = result === '成功' ? '「架空薬E」の「変わりない」を記録しました。' : '記録できたかどうか分かりません。時間をおいて、もう一度同じ操作をしてください（二重には記録されません）。'
          const notice = await within(k2()).findByText(text)
          await settle()
          expect(writes).toHaveLength(1)
          expect(writes[0]).toContain('/entries/o-second/')

          for (const detail of [2, 1, 1]) {
            time.forward(600)
            same('架空薬B').focus()
            fireEvent.click(same('架空薬B'), { detail })
            await settle()
            expect(writes, `detail ${detail}`).toHaveLength(1)
            expect(document.activeElement?.contains(notice), `detail ${detail}`).toBe(true)
            expect(document.activeElement).not.toBe(document.body)
          }
          time.forward(1100)
          fireEvent.click(same('架空薬B'), { detail: 1 })
          await waitFor(() => expect(writes).toHaveLength(2))
          expect(writes[1]).toContain('/entries/o-p-1/')
        } finally {
          time.restore()
        }
      })
    }
  }

  it('アレルギーの札で記録した後、段が閉じて押した場所に来た他院の薬の［変わりない］にも送らない。間を置いて押した後のダブルクリックは、続けての押しと数えない。窓の中のボタンは止めない', async () => {
    const time = clock()
    try {
      const writes = twoDrugs()
      renderTab()
      await openByNumber('12340', /基本情報：試験　太郎/)
      await waitFor(() => expect(k2().textContent).toContain('架空薬E'))
      fireEvent.click(within(k1()).getByRole('button', { name: '＋その他のアレルギーを記録する' }), { detail: 1 })
      fireEvent.change(within(k1()).getByLabelText('原因（必須）'), { target: { value: '架空の実' } })
      fireEvent.click(within(k1()).getByRole('button', { name: '記録する' }), { detail: 1 })
      await within(k1()).findByText('その他のアレルギーを記録しました。')
      await settle()
      fireEvent.click(same('架空薬B'), { detail: 2 })
      await settle()
      expect(writes).toHaveLength(1)

      time.forward(1100)
      fireEvent.click(within(k1()).getByRole('button', { name: '直す' }), { detail: 1 })
      fireEvent.click(within(k1()).getByRole('button', { name: '訂正を確かめる' }), { detail: 2 })
      const dialog = await screen.findByRole('dialog')
      fireEvent.click(within(dialog).getByRole('button', { name: '訂正する' }), { detail: 2 })
      await waitFor(() => expect(writes).toHaveLength(2))
    } finally {
      time.restore()
    }
  })
})
