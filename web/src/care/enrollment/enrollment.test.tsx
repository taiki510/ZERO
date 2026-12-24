// 台帳の登録の画面の試験（#557、docs/specs/care-enrollment.md 11節。実装者の試験）。CE-2・CE-3・EN-19 は受入試験（patients/careEnrollment.acceptance.test.tsx）で見る。
// 札（EnrollmentCard）を、偽の API と権限で直に描いて、11.3 の表・11.5 の失敗の表・11.6 の表の行ごとに確かめる。架空の患者だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PermissionContext } from '../../auth/permissions'
import type { PatientDetail } from '../../patients/api'
import { parsePatientId } from '../../patients/patientId'
import { EnrollmentCard } from './EnrollmentCard'

type Json = Record<string, unknown>
type Call = { method: string; url: string; body: Json | null }
type Answer = Response | Promise<Response>

const SYSTEM = 'https://example.invalid/sid/patient-number'
const ENROLL = '/api/care/enrollments'
const staff = { staffId: 'st-a', displayName: '試験 看護師A' }
const doctor = { staffId: 'st-b', displayName: '試験 医師B' }
const nurse = ['care.task.read', 'care.task.handle', 'care.enrollment.manage']
const clerk = ['care.task.read', 'care.task.handle']

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: '試験の拒み', status }, status)
const squeeze = (text: string | null) => (text ?? '').replace(/\s+/g, '')
const screenText = () => squeeze(document.body.textContent)

function deferred<T>() {
  let resolve: (value: T) => void = () => undefined
  const promise = new Promise<T>((r) => {
    resolve = r
  })
  return { promise, resolve }
}

function patient(number = '12340', name = '架空　太郎', over: Json = {}): PatientDetail {
  return {
    patientId: parsePatientId(`p-${number}`), patientNumber: number, name, nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', identityLinks: [], identityLinkHistory: [], versions: [], ...over,
  } as unknown as PatientDetail
}

const lookupOf = (over: Json = {}, person: Json = {}): Json => ({
  lookupId: 'lk-1', patientKey: { system: SYSTEM, value: '12340' }, state: 'readable', stateText: null, exactlyOne: true, active: true, deceased: false, alreadyEnrolled: false,
  patient: { name: '架空　太郎', kana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, gender: 'male', patientNumber: '12340', ...person },
  similar: { sameKana: 0, sameBirthDate: 0, sameKanaAndBirthDate: 0 }, lookupExpiresAt: '2099-01-01T00:00:00Z', ...over,
})

const entry = (over: Json = {}): Json => ({
  enrollmentId: 'en-1', version: 3, program: 'diabetes', status: 'active', primaryStaffId: null, primaryStaff: null, startedAt: '2026-06-01T01:20:00Z', startedBy: staff,
  endedAt: null, endedBy: null, endReason: null, endNote: null, endNoteWithheld: false, openTasks: [], primaryStaffChanges: [],
  currentSourceState: 'readable', currentSourceStateText: null, lastSourceState: 'readable', lastSourceStateText: null, sourceStateSince: '2026-12-22', ...over,
})
const endedEntry = (over: Json = {}) => entry({ enrollmentId: 'en-0', status: 'ended', endedAt: '2026-11-20T01:00:00Z', endedBy: staff, endReason: 'transferred', ...over })

type Server = { search?: () => Answer; lookup?: (n: number) => Answer; enroll?: (n: number) => Answer; end?: () => Answer; primary?: () => Answer; candidates?: () => Answer; conditions?: () => Answer }

function fakeServer(server: Server = {}) {
  const calls: Call[] = []
  const count = (url: string) => calls.filter((c) => c.url === url).length
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    calls.push({ method: init?.method ?? 'GET', url, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null })
    if (url === '/api/care/conditions') return server.conditions?.() ?? json({ sourceConfigured: true, sourceKind: 'zero', patientIdentifierSystem: SYSTEM, conditions: [], limitations: [] })
    if (url === '/api/care/enrollments/search') return server.search?.() ?? json({ items: [] })
    if (url === '/api/care/staff-candidates')
      return server.candidates?.() ?? json({ items: [{ ...staff, roles: ['nurse'], isCurrentUser: true }, { ...doctor, roles: ['physician'], isCurrentUser: false }] })
    if (url === '/api/care/source-patients/lookup') return server.lookup?.(count(url)) ?? json(lookupOf())
    if (url === ENROLL) return server.enroll?.(count(url)) ?? json({ enrollmentId: 'en-1', version: 1, status: 'active' }, 201)
    if (url.endsWith('/end')) return server.end?.() ?? json({ enrollmentId: 'en-1', version: 4, status: 'ended' })
    if (url.endsWith('/primary-staff')) return server.primary?.() ?? json({ enrollmentId: 'en-1', version: 4 })
    return new Response('', { status: 404 })
  }))
  return calls
}

const tree = (detail: PatientDetail, permissions: string[], reload: () => Promise<void>, blocked?: string) => (
  <PermissionContext.Provider value={new Set(permissions)}>
    <EnrollmentCard key={detail.patientId} detail={detail} reloadPatient={reload} blockedReason={blocked} />
  </PermissionContext.Provider>
)

async function show(options: { detail?: PatientDetail; permissions?: string[]; blocked?: string } = {}) {
  const reload = vi.fn(async () => undefined)
  const view = render(tree(options.detail ?? patient(), options.permissions ?? nurse, reload, options.blocked))
  await waitFor(() => expect(screenText()).not.toContain('読み込んでいます'))
  return { reload, change: (detail: PatientDetail) => view.rerender(tree(detail, options.permissions ?? nurse, reload)) }
}

const button = (name: string, box: HTMLElement = document.body) => within(box).getByRole('button', { name })
const press = (name: string, box?: HTMLElement) => fireEvent.click(button(name, box))
const enrolls = (calls: Call[]) => calls.filter((c) => c.url === ENROLL)

async function openEnroll(waitForPatient = true) {
  press('確かめて台帳に登録する')
  const dialog = await screen.findByRole('dialog', { name: '継続管理の台帳に登録する' })
  if (waitForPatient) await waitFor(() => expect(squeeze(dialog.textContent)).toContain('0012340'))
  return dialog
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('CE-6 札が、今の状態を言い違えない（11.3。HZ-213）', () => {
  const picked = 'この間は、受診の途切れも、検査の抜けも拾いません。'

  it.each([
    ['条件', { conditions: () => problem(500, 'x') }],
    ['台帳', { search: () => problem(503, 'x') }],
    ['台帳の形が違う', { search: () => json({}) }],
  ])('CE-6：%s を読めないときは「分かりません」とし、「登録なし」も登録の操作も出さない', async (_, server) => {
    fakeServer(server as Server)
    await show()
    expect(screenText()).toContain('継続管理の台帳を読み込めませんでした。登録があるかどうかは分かりません。')
    expect(screenText()).not.toContain('登録なし')
    expect(screen.getAllByRole('button').map((b) => b.textContent)).toEqual(['読み直す'])
  })

  it('CE-6：登録なし。医師・看護師には登録の操作を出し、ほかの職種には操作でなく「登録するのは医師・看護師です」を出す', async () => {
    fakeServer()
    await show()
    expect(screenText()).toContain('糖尿病の台帳：登録なし')
    expect(button('確かめて台帳に登録する')).toHaveProperty('disabled', false)
    expect(screenText()).not.toContain('台帳に登録するのは')
    cleanup()
    await show({ permissions: clerk })
    expect(screenText()).toContain('台帳に登録するのは医師・看護師です。')
    expect(screen.queryAllByRole('button')).toHaveLength(0)
    cleanup()
    const calls = fakeServer()
    render(tree(patient(), [], async () => undefined)) // 継続管理を読む権限がない職種には、札ごと出さず、引かない
    expect(screenText()).toBe('')
    expect(calls).toHaveLength(0)
  })

  it('CE-6：重複の疑いを確かめている途中は、登録を押せず、理由を出す', async () => {
    fakeServer()
    await show({ blocked: '先に、同じ人かどうかを決めてください。' })
    expect(button('確かめて台帳に登録する')).toHaveProperty('disabled', true)
    expect(screenText()).toContain('先に、同じ人かどうかを決めてください。')
  })

  it('CE-6：終えた登録だけのときは、対象でないことと、いちばん新しい登録の期間・理由・終えた職員を出し、2件以上なら全部を開ける', async () => {
    fakeServer({ search: () => json({ items: [endedEntry({ enrollmentId: 'en-x', endedAt: '2026-03-01T01:00:00Z', endReason: 'other', endNote: '古い登録のメモ' }), endedEntry()] }) })
    await show()
    expect(screenText()).toContain('今は継続管理の対象ではありません。')
    expect(screenText()).toContain('終えた登録2026/06/01〜2026/11/20理由：他院へ移った試験看護師A')
    expect(screenText()).not.toContain('古い登録のメモ')
    expect(button('確かめて台帳に登録する')).toBeTruthy()
    press('終えた登録をすべて見る（2件）')
    expect(screenText()).toContain('メモ：古い登録のメモ')
  })

  it.each([
    ['other', true],
    ['transferred', false],
    ['deceased', false],
  ])('CE-6：終えた登録の生年月日が今と違うとき、理由 %s では登録し直しの注意を出すか＝%s。メモを出していないことを書く', async (reason, hint) => {
    fakeServer({ search: () => json({ items: [endedEntry({ endReason: reason, currentSourceState: 'identity_mismatch', endNoteWithheld: true })] }) })
    await show()
    expect(screenText().includes('終えた登録のときの生年月日は、今の生年月日と違います。')).toBe(hint)
    expect(screenText()).toContain('メモは出していません（登録したときと同じ患者だと確かめられないため）')
  })

  it.each<[string, Json, string | null]>([
    ['読める', {}, null],
    ['訂正を戻した後（いまは読め、最後の抽出が identity_mismatch）', { lastSourceState: 'identity_mismatch', lastSourceStateText: '違う' }, null],
    ['生年月日が違う', { currentSourceState: 'identity_mismatch', currentSourceStateText: '違う' }, `登録のときに確かめた生年月日が、今の生年月日と違います。${picked}基本情報の「変更・訂正の履歴」に`],
    ['死亡', { currentSourceState: 'deceased', currentSourceStateText: '連携元で死亡' }, `連携元で死亡。${picked}`],
    [
      '記録の形が崩れている（最後の抽出）',
      { lastSourceState: 'malformed', lastSourceStateText: '連携元の患者の記録の形が正しくない' },
      `連携元の患者の記録の形が正しくない（2026/12/22の抽出から）。${picked}`,
    ],
  ])('CE-6：登録あり・%s のときの印と注意。登録のときの生年月日は出さない', async (_, over, text) => {
    fakeServer({ search: () => json({ items: [entry(over)] }) })
    await show()
    expect(screenText()).toContain('糖尿病の台帳：登録あり')
    expect(screenText()).toContain('2026/06/0110:20試験看護師A')
    expect(screenText().includes('台帳の要確認')).toBe(text !== null)
    expect(screenText().includes('拾いません')).toBe(text !== null)
    if (text !== null) expect(screenText()).toContain(squeeze(text))
    expect(screenText()).not.toContain('1980/01/01')
    expect(screen.queryByRole('button', { name: '確かめて台帳に登録する' })).toBeNull()
  })

  it('CE-6：本人の照らしができなかったときは、その注意と［読み直す］を出す。最後の抽出が読めるなら印は出さず、そうでなければ印と状態も出す', async () => {
    fakeServer({ search: () => json({ items: [entry({ currentSourceState: null })] }) })
    await show()
    expect(screenText()).toContain('登録したときと同じ患者かどうかを、いまは確かめられませんでした。')
    expect(screenText()).not.toContain('台帳の要確認')
    expect(button('読み直す')).toBeTruthy()
    cleanup()
    fakeServer({ search: () => json({ items: [entry({ currentSourceState: null, lastSourceState: 'not_found', lastSourceStateText: '連携元で患者が見つからない' })] }) })
    await show()
    expect(screenText()).toContain('台帳の要確認')
    expect(screenText()).toContain('連携元で患者が見つからない（2026/12/22の抽出から）')
  })

  it('CE-6：主担当が作業を扱えなくなったら「主担当が無効」と、担当なしになることを出す。履歴は版の新しい順で、版1は「登録のとき」、欠けていればそのことを書く', async () => {
    const changes = [
      { enrollmentVersion: 2, from: null, to: staff, changedAt: '2026-06-02T01:00:00Z', changedBy: doctor },
      { enrollmentVersion: 3, from: staff, to: null, changedAt: '2026-06-03T01:00:00Z', changedBy: staff },
    ]
    fakeServer({ search: () => json({ items: [entry({ primaryStaff: { ...staff, roles: ['nurse'], valid: false }, primaryStaffChanges: changes })] }) })
    await show()
    expect(screenText()).toContain('主担当が無効')
    expect(screenText()).toContain('この後の抽出でできる作業は、担当なしになります。')
    press('主担当の履歴（2件）')
    const rows = within(screen.getByRole('list', { name: '主担当の履歴' })).getAllByRole('listitem').map((r) => squeeze(r.textContent))
    expect(rows).toEqual(['2026/06/0310:00試験看護師A→決めていない（変えた職員：試験看護師A）', '2026/06/0210:00決めていない→試験看護師A（変えた職員：試験医師B）', 'これより前の履歴は残っていません。'])
    cleanup()
    fakeServer({ search: () => json({ items: [entry({ primaryStaffChanges: [{ enrollmentVersion: 1, from: null, to: null, changedAt: '2026-06-01T01:20:00Z', changedBy: staff }] })] }) })
    await show()
    press('主担当の履歴（1件）')
    expect(screenText()).toContain('登録のとき：決めていない')
    expect(screenText()).not.toContain('これより前の履歴')
    cleanup()
    fakeServer({ search: () => json({ items: [entry()] }) })
    await show({ permissions: clerk })
    expect(screenText()).toContain('主担当の履歴：この登録には残っていません。')
    expect(screen.queryByRole('button', { name: '登録を終える' })).toBeNull()
    expect(screen.queryByRole('button', { name: '主担当を変える' })).toBeNull()
  })
})

describe('CE-1 似た患者の3つの場合を見分けて出す（11.4 の3。HZ-215）', () => {
  const none = '読みか生年月日が同じ患者：ほかにいません。'
  it.each<[string, Json, Json, string, boolean]>([
    ['3つとも0', { similar: { sameKana: 0, sameBirthDate: 0, sameKanaAndBirthDate: 0 } }, {}, none, false],
    ['1人以上', { similar: { sameKana: 1, sameBirthDate: 2, sameKanaAndBirthDate: 1 } }, {}, 'ほかに、似た患者がいます。読みが同じ患者1人生年月日が同じ患者2人読みも生年月日も同じ患者1人（上の2つにも数えています）', true],
    [
      '一部だけ数えられない',
      { similar: { sameKana: 0, sameBirthDate: null, sameKanaAndBirthDate: null } },
      {},
      '確かめられなかった項目があります。似た患者がいないとは限りません。読みが同じ患者0人生年月日が同じ患者確かめられませんでした読みも生年月日も同じ患者確かめられませんでした',
      true,
    ],
    ['カナのない患者', { similar: { sameKana: null, sameBirthDate: 0, sameKanaAndBirthDate: null } }, { kana: null }, 'カナ：記録がありません', true],
    ['数がまるごとない', { similar: null }, {}, '似た患者がいないとは限りません。', true],
  ])('CE-1：%s', async (_, over, person, text, needsAck) => {
    const calls = fakeServer({ lookup: () => json(lookupOf(over, person)) })
    await show()
    const dialog = await openEnroll()
    expect(squeeze(dialog.textContent)).toContain(squeeze(text))
    expect(squeeze(dialog.textContent).includes('ほかにいません')).toBe(!needsAck)
    const box = within(dialog).queryByRole('checkbox') as HTMLInputElement | null
    expect(box !== null).toBe(needsAck)
    if (box !== null) {
      expect(box.checked).toBe(false)
      expect(button('台帳に登録する', dialog)).toHaveProperty('disabled', true)
      expect(squeeze(dialog.textContent)).toContain('登録できない理由：患者を確かめたチェックが入っていません。')
      fireEvent.click(box)
    }
    press('台帳に登録する', dialog)
    await waitFor(() => expect(enrolls(calls)).toHaveLength(1))
    expect(enrolls(calls)[0].body?.similarAcknowledged).toBe(needsAck)
  })

  it('11.4：同一人物の疑いの印があれば、もう一方の患者IDと、数えないことを知らせる（チェックは求めない）', async () => {
    fakeServer()
    const link = { linkId: 'l-1', otherPatient: { patientId: 'p-9', patientNumber: '219', name: '架空　次郎', nameKana: '', birthDate: '1980-01-01' } }
    await show({ detail: patient('12340', '架空　太郎', { identityLinks: [link] }) })
    const dialog = await openEnroll()
    expect(squeeze(dialog.textContent)).toContain('同一人物の疑いの印があります（患者ID0000219）。もう一方の患者IDでの受診・予約は数えない')
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
  })
})

describe('11.5 登録できない患者・確かめられない患者（HZ-001・HZ-213）', () => {
  it.each<[string, Json, Json, string, boolean]>([
    ['見つからない', { state: 'not_found', stateText: '連携元で患者が見つからない', lookupId: null, patient: null, similar: null }, {}, 'この患者を確かめられないので、登録できません（連携元で患者が見つからない）。', false],
    ['生年月日がない', { lookupId: null, similar: null }, { birthDate: null, age: null }, '生年月日の記録がない患者なので、登録できません。', true],
    ['使われていない', { state: 'inactive', active: false, lookupId: null }, {}, '使われていない患者の記録なので、登録できません。', true],
    ['死亡', { state: 'deceased', deceased: true, lookupId: null }, {}, '死亡の記録がある患者なので、登録できません。', true],
    ['登録済み', { alreadyEnrolled: true }, {}, 'この患者は、すでに台帳に登録されています。登録するものはありません。', true],
  ])('11.5：%s ときは、理由を出し、［やめる］だけにする', async (_, over, person, text, shown) => {
    const body = lookupOf(over)
    if (body.patient !== null) body.patient = { ...(body.patient as Json), ...person }
    fakeServer({ lookup: () => json(body) })
    await show()
    const dialog = await openEnroll(false)
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain(squeeze(text)))
    expect(squeeze(dialog.textContent).includes('架空太郎')).toBe(shown)
    expect(within(dialog).getAllByRole('button').map((b) => b.textContent)).toEqual(['やめる'])
  })

  it('11.5：連携元が読めないときは「登録はしていません」と［もう一度確かめる］。押すと引き直し、フォーカスは見出しに移る（CE-8）', async () => {
    fakeServer({ lookup: (n) => (n === 1 ? problem(503, 'care-source-unavailable') : json(lookupOf())) })
    await show()
    const dialog = await openEnroll(false)
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('患者を確かめられませんでした。登録はしていません。'))
    press('もう一度確かめる', dialog)
    expect(document.activeElement).toBe(within(dialog).getByRole('heading', { level: 2 }))
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('0012340'))
    expect(button('台帳に登録する', dialog)).toHaveProperty('disabled', false)
  })
})

describe('CE-4 結果が分からないとき、二重に登録しない・誤った結果を出さない（11.5。HZ-213）', () => {
  const lost = () => Promise.reject(new TypeError('network'))

  it.each<[string, () => Answer, string, boolean]>([
    ['confirmation-expired', () => problem(409, 'confirmation-expired'), '登録していません。確かめてから時間がたっています。', true],
    ['confirmation-required', () => problem(409, 'confirmation-required'), '登録していません。患者をもう一度確かめてください。', true],
    ['confirmation-already-used', () => problem(409, 'confirmation-already-used'), '登録していません。患者をもう一度確かめてください。', true],
    ['patient-confirmation-mismatch', () => problem(409, 'patient-confirmation-mismatch'), '登録していません。確かめた後に、この患者の情報が変わりました。', true],
    ['similar-not-acknowledged', () => problem(422, 'similar-not-acknowledged'), '登録していません。似た患者を確かめ直してください。', true],
    ['care-source-not-configured', () => problem(409, 'care-source-not-configured'), '登録していません。継続管理の連携元が設定されていません。管理者に確かめてください。', false],
    ['400', () => problem(400, 'validation'), '登録していません。［やめる］を押して、最初からやり直してください。', false],
  ])('11.5：最初の送信の %s では「登録していません」とし、そのままでは押せない', async (_, answer, text, again) => {
    const calls = fakeServer({ enroll: answer })
    const { reload } = await show()
    const dialog = await openEnroll()
    press('台帳に登録する', dialog)
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain(squeeze(text)))
    expect(button('台帳に登録する', dialog)).toHaveProperty('disabled', true)
    expect(within(dialog).queryByRole('button', { name: 'もう一度確かめる' }) !== null).toBe(again)
    if (again) {
      press('もう一度確かめる', dialog)
      await waitFor(() => expect(button('台帳に登録する', dialog)).toHaveProperty('disabled', false))
      expect(calls.filter((c) => c.url.endsWith('/lookup'))).toHaveLength(2)
    }
    press('やめる', dialog)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    // 確かめた後に患者の情報が変わったと分かったら、基本情報と帯2も読み直す
    expect(reload).toHaveBeenCalledTimes(text.includes('変わりました') ? 1 : 0)
  })

  it('11.5：もう一度確かめて値が変わっていたら、前と違う項目に「変わった」を付ける', async () => {
    fakeServer({ enroll: () => problem(409, 'patient-confirmation-mismatch'), lookup: (n) => json(n === 1 ? lookupOf() : lookupOf({ lookupId: 'lk-2' }, { gender: 'female' })) })
    await show()
    const dialog = await openEnroll()
    press('台帳に登録する', dialog)
    await waitFor(() => expect(button('もう一度確かめる', dialog)).toBeTruthy())
    press('もう一度確かめる', dialog)
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('性別女変わった'))
    expect(squeeze(dialog.textContent)).toContain('この画面を開いた後に、患者の情報が変わりました。')
  })

  it('11.5：care-source-unavailable では、同じ確かめのまま、もう一度押せる', async () => {
    const calls = fakeServer({ enroll: (n) => (n === 1 ? problem(503, 'care-source-unavailable') : json({ enrollmentId: 'en-1', version: 1, status: 'active' }, 201)) })
    await show()
    const dialog = await openEnroll()
    press('台帳に登録する', dialog)
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('登録していません。連携元を読めませんでした。時間をおいて、もう一度押してください。'))
    press('台帳に登録する', dialog)
    await waitFor(() => expect(screenText()).toContain('架空太郎さんを台帳に登録しました'))
    expect(enrolls(calls).map((c) => c.body?.lookupId)).toEqual(['lk-1', 'lk-1'])
  })

  it('11.5：invalid-assignee では、主担当の欄に理由を出して候補を読み直し、選び直して登録できる', async () => {
    const calls = fakeServer({ enroll: (n) => (n === 1 ? problem(422, 'invalid-assignee') : json({ enrollmentId: 'en-1', version: 1, status: 'active' }, 201)) })
    await show()
    const dialog = await openEnroll()
    const select = within(dialog).getByRole('combobox', { name: '主担当（任意）' }) as HTMLSelectElement
    expect(select.value).toBe('') // 最初は「決めない」（操作した本人を入れておかない）
    await within(dialog).findByRole('option', { name: '試験 医師B（医師）' })
    expect(within(dialog).getByRole('option', { name: '自分（試験 看護師A）（看護師）' })).toBeTruthy()
    fireEvent.change(select, { target: { value: 'st-b' } })
    press('台帳に登録する', dialog)
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('この職員は、いまは作業を扱えません。別の職員を選んでください。'))
    await waitFor(() => expect(calls.filter((c) => c.url.endsWith('/staff-candidates'))).toHaveLength(2))
    fireEvent.change(select, { target: { value: 'st-a' } })
    press('台帳に登録する', dialog)
    await waitFor(() => expect(enrolls(calls).map((c) => c.body?.primaryStaffId)).toEqual(['st-b', 'st-a']))
  })

  it.each<[string, () => Answer, string]>([
    ['応答がない', lost, '登録できたか分かりません（通信が切れました）。［もう一度登録する］を押してください。'],
    ['commit-outcome-unknown', () => problem(503, 'commit-outcome-unknown'), '登録できたか分かりません。［もう一度登録する］を押してください。'],
    ['500', () => json({}, 500), '登録できたか分かりません。［もう一度登録する］を押してください。'],
    ['読めない 2xx', () => new Response('<html>', { status: 200 }), '登録できたか分かりません。［もう一度登録する］を押してください。'],
    ['知らない符号', () => problem(409, 'something-new'), '登録できたか分かりません。［もう一度登録する］を押してください。'],
  ])('CE-4：%s では「登録していません」と書かず、まったく同じ本文で送り直す', async (_, first, text) => {
    const calls = fakeServer({ lookup: () => json(lookupOf({ similar: { sameKana: 1, sameBirthDate: 0, sameKanaAndBirthDate: 0 } })), enroll: (n) => (n === 1 ? first() : json({ enrollmentId: 'en-1', version: 1, status: 'active' })) })
    await show()
    const dialog = await openEnroll()
    fireEvent.change(within(dialog).getByRole('combobox'), { target: { value: '' } })
    fireEvent.click(within(dialog).getByRole('checkbox'))
    press('台帳に登録する', dialog)
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain(squeeze(text)))
    expect(squeeze(dialog.textContent)).not.toContain('登録していません')
    expect(within(dialog).getByRole('combobox')).toHaveProperty('disabled', true)
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
    press('もう一度登録する', dialog)
    await waitFor(() => expect(screenText()).toContain('架空太郎さんを台帳に登録しました'))
    expect(enrolls(calls)).toHaveLength(2)
    expect(enrolls(calls)[1].body).toEqual(enrolls(calls)[0].body)
  })

  it.each<[string, () => Answer]>([
    ['400', () => problem(400, 'validation')],
    ['403', () => problem(403, 'forbidden')],
    ['409 care-source-not-configured', () => problem(409, 'care-source-not-configured')],
    ['409 confirmation-expired', () => problem(409, 'confirmation-expired')],
    ['422 invalid-assignee', () => problem(422, 'invalid-assignee')],
  ])('CE-4：結果が分からない後の送り直しが %s なら、「登録していません」と書かず、札で確かめさせ、もう押せない。閉じた後も読めるまで残す', async (_, second) => {
    const reading = deferred<Response>()
    let reads = 0
    fakeServer({ enroll: (n) => (n === 1 ? lost() : second()), search: () => (++reads === 1 ? json({ items: [] }) : reading.promise) })
    await show()
    const dialog = await openEnroll()
    press('台帳に登録する', dialog)
    await waitFor(() => expect(button('もう一度登録する', dialog)).toHaveProperty('disabled', false))
    press('もう一度登録する', dialog)
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('登録できたか分かりません。［やめる］を押して、登録があるかを「継続管理」で確かめてください。'))
    expect(squeeze(dialog.textContent)).not.toContain('登録していません')
    expect(button('もう一度登録する', dialog)).toHaveProperty('disabled', true)
    press('やめる', dialog)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(screenText()).toContain('登録できたか分かりません。')
    await act(async () => reading.resolve(json({ items: [entry()] })))
    await waitFor(() => expect(screenText()).toContain('糖尿病の台帳：登録あり'))
    expect(screenText()).not.toContain('登録できたか分かりません')
  })

  it.each<[string, () => Answer]>([
    ['応答がない', lost],
    ['care-source-unavailable', () => problem(503, 'care-source-unavailable')],
    ['commit-outcome-unknown', () => problem(503, 'commit-outcome-unknown')],
  ])('CE-4：送り直しも %s なら「分かりません」のままで、もう一度送れる', async (_, second) => {
    const calls = fakeServer({ enroll: (n) => (n === 1 ? lost() : second()) })
    await show()
    const dialog = await openEnroll()
    press('台帳に登録する', dialog)
    await waitFor(() => expect(button('もう一度登録する', dialog)).toHaveProperty('disabled', false))
    press('もう一度登録する', dialog)
    await waitFor(() => expect(enrolls(calls)).toHaveLength(2))
    await waitFor(() => expect(button('もう一度登録する', dialog)).toHaveProperty('disabled', false))
    expect(squeeze(dialog.textContent)).toContain('登録できたか分かりません')
    expect(squeeze(dialog.textContent)).not.toContain('登録していません')
  })

  it('CE-4：先に別の職員が登録していたら（最初の送信でも送り直しでも）、窓を閉じて札に「今回は登録していません」。登録が終えられていたら、完了と書かない', async () => {
    let done = false
    fakeServer({ enroll: () => ((done = true), problem(409, 'already-enrolled')), search: () => json({ items: done ? [entry({ startedBy: doctor })] : [] }) })
    await show()
    press('台帳に登録する', await openEnroll())
    await waitFor(() => expect(screenText()).toContain('この患者は、先に台帳に登録されていました。今回は登録していません。'))
    await waitFor(() => expect(screenText()).toContain('試験医師B'))
    cleanup()
    fakeServer({ enroll: (n) => (n === 1 ? lost() : json({ enrollmentId: 'en-1', version: 2, status: 'ended' })) })
    await show()
    const dialog = await openEnroll()
    press('台帳に登録する', dialog)
    await waitFor(() => expect(button('もう一度登録する', dialog)).toHaveProperty('disabled', false))
    press('もう一度登録する', dialog)
    await waitFor(() => expect(screenText()).toContain('この登録は、その後に終えられています。'))
    expect(screenText()).not.toContain('登録しました')
  })

  it('11.5：patient-mismatch では窓を閉じ、札にエラーを出す', async () => {
    fakeServer({ enroll: () => problem(409, 'patient-mismatch') })
    await show()
    press('台帳に登録する', await openEnroll())
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(screenText()).toContain('画面の患者と確かめた患者が一致しないため、登録していません。')
  })

  it('CE-4・HZ-001：登録の応答が、別の患者を開いた後・札が外れた後（ロック）に届いても、別の患者の札に完了も失敗も出さない', async () => {
    for (const late of [() => json({ enrollmentId: 'en-1', version: 1, status: 'active' }, 201), () => problem(409, 'already-enrolled')]) {
      const held = deferred<Response>()
      const calls = fakeServer({ enroll: () => held.promise })
      const { change } = await show()
      press('台帳に登録する', await openEnroll())
      await waitFor(() => expect(enrolls(calls)).toHaveLength(1))
      change(patient('12357', '試験　花子'))
      await waitFor(() => expect(screenText()).toContain('糖尿病の台帳：登録なし'))
      await act(async () => held.resolve(late()))
      expect(screen.queryByRole('dialog')).toBeNull()
      expect(screenText()).not.toContain('架空太郎')
      expect(screenText()).not.toMatch(/登録しました|先に台帳に/)
      cleanup()
    }
  })

  it('UI-5-6：送っている間は二度押ししても1回だけ送り、［やめる］も押せない', async () => {
    const held = deferred<Response>()
    const calls = fakeServer({ enroll: () => held.promise })
    await show()
    const dialog = await openEnroll()
    const go = button('台帳に登録する', dialog)
    fireEvent.click(go)
    fireEvent.click(go)
    expect(button('登録しています…', dialog)).toHaveProperty('disabled', true)
    expect(button('やめる', dialog)).toHaveProperty('disabled', true)
    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(screen.getByRole('dialog')).toBeTruthy()
    expect(enrolls(calls)).toHaveLength(1)
    await act(async () => held.resolve(json({ enrollmentId: 'en-1', version: 1, status: 'active' }, 201)))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
  })
})

describe('11.7 の4：開いたボタンの二度押しで登録まで進まない', () => {
  it('11.7：マウスで開いたときは、描いた後しばらく［台帳に登録する］を押せず、その後に押せる', async () => {
    const calls = fakeServer()
    await show()
    fireEvent.click(button('確かめて台帳に登録する'), { detail: 1 })
    const dialog = await screen.findByRole('dialog')
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain('0012340'))
    const go = button('台帳に登録する', dialog)
    expect(go).toHaveProperty('disabled', true)
    fireEvent.click(go, { detail: 2 })
    expect(enrolls(calls)).toHaveLength(0)
    await waitFor(() => expect(go).toHaveProperty('disabled', false), { timeout: 2000 })
  })
})

describe('11.6 登録を終える窓・主担当を変える窓（HZ-213）', () => {
  const tasks = [{ taskId: 't-1', kind: 'missed_visit_follow_up' }, { taskId: 't-2', kind: 'missed_lab_follow_up' }]
  const active = (over: Json = {}) => ({ search: () => json({ items: [entry({ primaryStaff: { ...staff, roles: ['nurse'], valid: true }, openTasks: tasks, ...over })] }) })

  it('11.6：終える窓は、開いている患者・登録・主担当・開いた作業・起きることを出し、札の版と患者の鍵で送る。「その他」はメモが要る', async () => {
    const calls = fakeServer(active())
    await show()
    press('登録を終える')
    const dialog = screen.getByRole('dialog', { name: '台帳の登録を終える' })
    for (const text of ['架空太郎', '（カクウタロウ）', '1980/01/01（満46歳）', '0012340', '2026/06/0110:20試験看護師A', '試験看護師A（看護師）', '受診中断・検査の結果なし（2件）', '作業は開いたままです', '受診の途切れも、結果のない検査の指示も拾いません'])
      expect(squeeze(dialog.textContent)).toContain(text)
    const go = button('登録を終える', dialog)
    expect(go).toHaveProperty('disabled', true)
    fireEvent.click(within(dialog).getByRole('radio', { name: /^その他（メモ必須。間違えて登録したときも/ }))
    expect(go).toHaveProperty('disabled', true)
    fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '間違えて登録した（架空）' } })
    fireEvent.click(go)
    await waitFor(() => expect(screenText()).toMatch(/台帳の登録を終えました（\d\d:\d\d）。/))
    expect(calls.find((c) => c.url.endsWith('/en-1/end'))?.body).toEqual({ patientKey: { system: SYSTEM, value: '12340' }, expectedVersion: 3, reason: 'other', note: '間違えて登録した（架空）' })
  })

  it('11.6：生年月日が違う登録を終える窓には、別の患者のものだったおそれを出す（一致する登録では出さない）', async () => {
    fakeServer(active({ currentSourceState: 'identity_mismatch' }))
    await show()
    press('登録を終える')
    expect(squeeze(screen.getByRole('dialog').textContent)).toContain('この登録は別の患者のものだったおそれがあります。')
    cleanup()
    fakeServer(active())
    await show()
    press('登録を終える')
    expect(squeeze(screen.getByRole('dialog').textContent)).not.toContain('おそれ')
  })

  it('11.6：主担当の窓は、今の主担当を候補から外し、選ぶまで押せず、「決めない」では担当なしになることを書く', async () => {
    const calls = fakeServer(active())
    await show()
    press('主担当を変える')
    const dialog = screen.getByRole('dialog', { name: '主担当を変える' })
    await within(dialog).findByRole('option', { name: '試験 医師B（医師）' })
    expect(within(dialog).getAllByRole('option').map((o) => o.textContent)).toEqual(['選んでください', '決めない', '試験 医師B（医師）'])
    expect(squeeze(dialog.textContent)).toContain('今の主担当：試験看護師A（看護師）')
    expect(button('主担当を変える', dialog)).toHaveProperty('disabled', true)
    fireEvent.change(within(dialog).getByRole('combobox'), { target: { value: 'st-b' } })
    expect(squeeze(dialog.textContent)).toContain('この後の抽出でできる作業は、新しい主担当に割り当てます。いま開いている作業の担当は変わりません。')
    fireEvent.change(within(dialog).getByRole('combobox'), { target: { value: 'none' } })
    expect(squeeze(dialog.textContent)).toContain('この後の抽出でできる作業は、担当なしになります。')
    press('主担当を変える', dialog)
    await waitFor(() => expect(screenText()).toContain('主担当を変えました'))
    expect(calls.find((c) => c.url.endsWith('/primary-staff'))?.body).toEqual({ patientKey: { system: SYSTEM, value: '12340' }, expectedVersion: 3, staffId: null })
  })

  it.each([
    ['version-conflict', '台帳の登録が、開いた後に変わりました。何も変えていません。今の内容を確かめて、もう一度押してください。'],
    ['enrollment-ended', '台帳の登録は、すでに終わっています。何も変えていません。'],
    ['patient-mismatch', '画面の患者と台帳の患者が一致しないため、何も変えていません。'],
  ])('11.6：どちらの窓も、409 %s では閉じて札を読み直し、理由を出す', async (type, text) => {
    for (const which of ['登録を終える', '主担当を変える']) {
      const calls = fakeServer({ ...active(), end: () => problem(409, type), primary: () => problem(409, type) })
      await show()
      press(which)
      const dialog = screen.getByRole('dialog')
      if (which === '登録を終える') fireEvent.click(within(dialog).getByRole('radio', { name: '死亡' }))
      else fireEvent.change(within(dialog).getByRole('combobox'), { target: { value: 'none' } })
      press(which, dialog)
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
      expect(screenText()).toContain(text)
      await waitFor(() => expect(calls.filter((c) => c.url.endsWith('/search'))).toHaveLength(2))
      cleanup()
    }
  })

  it('11.6：応答がない・5xx では「分かりません」とし、実行を押せなくし、［やめる］で札を読み直す', async () => {
    for (const [which, text] of [['登録を終える', '終えられたか分かりません。'], ['主担当を変える', '変えられたか分かりません。']]) {
      for (const answer of [() => json({}, 500), () => Promise.reject(new TypeError('network'))]) {
        const calls = fakeServer({ ...active(), end: answer, primary: answer })
        await show()
        press(which)
        const dialog = screen.getByRole('dialog')
        if (which === '登録を終える') fireEvent.click(within(dialog).getByRole('radio', { name: '死亡' }))
        else fireEvent.change(within(dialog).getByRole('combobox'), { target: { value: 'none' } })
        press(which, dialog)
        await waitFor(() => expect(squeeze(dialog.textContent)).toContain(text))
        expect(squeeze(dialog.textContent)).not.toContain('何も変えていません')
        expect(button(which, dialog)).toHaveProperty('disabled', true)
        press('やめる', dialog)
        await waitFor(() => expect(calls.filter((c) => c.url.endsWith('/search'))).toHaveLength(2))
        cleanup()
      }
    }
  })
})

describe('CE-8 操作の後のフォーカスが body に落ちない（UI-7-6）', () => {
  const settled = () => act(async () => {
    await new Promise((r) => setTimeout(r, 20))
  })

  it('CE-8：登録・終える・主担当を変えるの後は知らせに、［やめる］の後は開いたボタンに、［読み直す］の後は札の中に置く', async () => {
    let items: Json[] = []
    fakeServer({
      enroll: () => ((items = [entry()]), json({ enrollmentId: 'en-1', version: 1, status: 'active' }, 201)),
      search: () => json({ items }),
      end: () => ((items = [endedEntry()]), json({})),
    })
    await show()
    button('確かめて台帳に登録する').focus()
    press('やめる', await openEnroll())
    await settled()
    expect(document.activeElement?.textContent).toBe('確かめて台帳に登録する')

    press('台帳に登録する', await openEnroll())
    await screen.findByText('登録あり')
    await settled()
    expect(squeeze(document.activeElement?.textContent ?? '')).toMatch(/^完了架空太郎さんを台帳に登録しました（\d\d:\d\d）。$/)

    button('主担当を変える').focus()
    press('主担当を変える')
    const primary = screen.getByRole('dialog')
    await settled()
    fireEvent.change(within(primary).getByRole('combobox'), { target: { value: 'st-b' } })
    press('主担当を変える', primary)
    await screen.findByText(/主担当を変えました/)
    await settled()
    expect(document.activeElement?.textContent).toContain('主担当を変えました')

    button('登録を終える').focus()
    press('登録を終える')
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('radio', { name: '死亡' }))
    press('登録を終える', screen.getByRole('dialog'))
    await screen.findByText(/台帳の登録を終えました/)
    await settled()
    expect(document.activeElement?.textContent).toContain('台帳の登録を終えました')
    cleanup()

    let failed = true
    fakeServer({ search: () => (failed ? ((failed = false), problem(503, 'x')) : json({ items: [] })) })
    await show()
    button('読み直す').focus()
    press('読み直す')
    await screen.findByText('登録なし')
    await settled()
    expect(document.activeElement).not.toBe(document.body)
    expect(squeeze(document.activeElement?.textContent ?? '')).toContain('継続管理')
  })
})
