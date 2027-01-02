// #1415 の PR A（検査結果 LR・結果への対応 LF2 を器に載せ替える。リスクA）の受入テスト（画面の試験）。実装より先に、実装者とは別に qa が書いた。
// 照らしたもの：#1415 の受入条件1〜3・7・8と【画面の設計】の3・5・6・7節。見える位置・送っても残るか（V-01・受入条件9・10）は jsdom では測れないので、
// 通し試験 web/e2e/lab-frame.e2e.ts で確かめる。過去の記録（PR B）はここに書かない。
// 新しい部品の名前を推測しないよう、枠（Workspace）を通して偽の API で確かめる。応答の形は、今ある受入テスト（labFollowUps/patientSide.acceptance.test.tsx、
// labResults/labResults.patientMatch.test.tsx）と同じ、本物の応答の形。架空の患者・架空の検査だけを使う。P1 と P2 は同じ氏名・同じ読みで、生年月日の違う別の患者（HZ-010）。
// 設計が決めていないので、どちらでもよい形で確かめる点：
//  - 読み込み中の［読み直す］が押せるか（あることだけを確かめる）。
//  - 失敗したときのフォーカスの行き先（ページの外（body）に落ちないことだけを確かめる）。
// どの試験も、載せ替えの前の画面では落ちる。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>
type Answer = Response | Promise<Response>

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)
const networkDown = () => Promise.reject<Response>(new TypeError('network'))

// ---------- 架空の患者・検査・指示 ----------

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const clerk = { staffId: 'c-1', displayName: '架空 花子' }
const base = { name: '試験　春子', nameKana: 'シケン　ハルコ', sex: 'female', hasSameKana: true, hasActiveIdentityLink: false }
/** hba1c とメモで、どの患者の中身が出ているかを見分ける（ほかの値・日付と重ならない）。 */
const p1 = { ...base, patientId: 'p-1', patientNumber: '1415001', birthDate: '1958-03-14', age: 68, phone: '03-0000-7711', hba1c: '7.43' }
const p2 = { ...base, patientId: 'p-2', patientNumber: '1415002', birthDate: '1961-07-02', age: 65, phone: '03-0000-8822', hba1c: '9.37' }
type Who = typeof p1
const people = [p1, p2]
const otherOf = (who: Who) => (who === p1 ? p2 : p1)
const personOf = ({ hba1c: _value, ...who }: Who) => who

const patientBody = (who: Who): Json => ({
  ...personOf(who),
  demographicsVersion: { versionId: `v-${who.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: clerk },
  postalCode: null,
  address: null,
  registeredAt: '2026-12-01T00:00:00Z',
  registeredBy: clerk,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})

const kinds = {
  a: { kindId: 'k-phone', code: 'phone', name: '電話で連絡', handling: 'contact', assigneeRole: 'nurse' },
  b: { kindId: 'k-guide', code: 'visit_guidance', name: '受診の案内', handling: 'contact', assigneeRole: 'nurse' },
}
type Which = keyof typeof kinds
const memoOf = (who: Who, which: Which) => `${who.patientId} の${which === 'a' ? '1つ目' : '2つ目'}のメモ`
/** 7.2・7.3・7.4 の指示。患者ごとに2つ（a は対応待ち、b は連絡がつかず残す）。 */
const followUp = (who: Who, which: Which): Json => ({
  followUpId: `f-${who.patientId}-${which}`,
  patientId: who.patientId,
  reportId: `r-${who.patientId}`,
  linkNo: 1,
  reviewId: `rv-${who.patientId}`,
  ...kinds[which],
  memo: memoOf(who, which),
  instructedBy: { ...doctor, roles: ['physician'] },
  instructedAt: which === 'a' ? '2026-12-16T06:05:00+00:00' : '2026-12-16T06:15:00+00:00',
  collectedOn: '2026-12-15',
  sourceName: '架空検査センター',
  itemNames: 'HbA1c',
  state: which === 'a' ? 'pending' : 'unreached',
  attemptCount: 0,
  lastAttempt: null,
  completion: null,
  withdrawal: null,
  linkUnlinked: null,
  correctionMark: null,
  blockedCorrection: null,
  specimenDoubt: null,
  reportReviewState: 'reviewed',
  contactedPatient: null,
  unlinkAcked: null,
  hasCorrectionMark: false,
  hasBlockedCorrection: false,
  toldPatient: false,
  toldAt: null,
  toldMethod: null,
  actions: [],
  correctionValuesWithheld: false,
  correctionValues: null,
})
const followUpsBody = (who: Who, which: readonly Which[] = ['a', 'b']): Json => ({
  patientId: who.patientId,
  openCount: which.length,
  openExplainAtVisitCount: 0,
  reports: which.length === 0 ? [] : [{ reportId: `r-${who.patientId}`, collectedOn: '2026-12-15', sourceName: '架空検査センター', itemNames: 'HbA1c', followUps: which.map((x) => followUp(who, x)) }],
})

const source = { sourceId: 'src-1', code: 'LABX', name: '架空検査センター' }
const value = (who: Who): Json => ({
  resultId: `res-${who.patientId}`, versionNumber: 1, itemCode: 'HBA1C', itemName: 'HbA1c', valueText: who.hba1c, valueNumeric: Number(who.hba1c), unit: '%',
  referenceLow: '4.6', referenceHigh: '6.2', referenceText: null, referenceComparison: 'above', labFlag: 'H', correctionState: 'none', blockedCorrection: null,
})
const tableBody = (who: Who): Json => ({
  patientId: who.patientId,
  pendingCount: 1,
  series: [{ sourceId: source.sourceId, itemCode: 'HBA1C', unit: '%', sourceName: source.name, itemName: 'HbA1c', valueKind: 'numeric', otherUnitSeries: null, points: [{ ...value(who), reportId: `r-${who.patientId}`, collectedOn: '2026-12-15' }] }],
  reports: [{
    reportId: `r-${who.patientId}`, accessionNo: 'A-0001', collectedOn: '2026-12-15', reportedOn: '2026-12-15', source, itemNames: 'HbA1c',
    link: { linkNo: 1, method: 'auto', identityDiffer: false, differingFields: [], labOrderId: null, reviewer: doctor },
    reviewState: 'pending', correctionState: 'none', blockedCorrection: null, lastReview: null, hasUrgentFlag: false, hasAbnormalFlag: true, hasOutOfReference: true, followUps: [],
  }],
})
const emptyTable = (who: Who): Json => ({ patientId: who.patientId, pendingCount: 0, series: [], reports: [] })
const reportBody = (who: Who): Json => ({
  patientId: who.patientId, reportId: `r-${who.patientId}`, accessionNo: 'A-0001', collectedOn: '2026-12-15', reportedOn: '2026-12-15', source,
  reviewState: 'pending', correctionState: 'none', blockedCorrections: [], orderedTests: [], items: [value(who)],
  links: [{ linkNo: 1, patientId: who.patientId, method: 'auto', differingFields: [], reason: null, linkedBy: null, linkedAt: '2026-12-15T09:00:00+00:00', reviewer: doctor, unlink: null, reviews: [] }],
})

// ---------- 偽のサーバー ----------

const readPaths = {
  table: (who: Who) => `/api/patients/${who.patientId}/lab-results`,
  list: (who: Who) => `/api/patients/${who.patientId}/lab-followups`,
  detail: (who: Who, which: Which) => `/api/patients/${who.patientId}/lab-followups/f-${who.patientId}-${which}`,
}

type Server = {
  /** 先に見る差し替え（GET）。undefined ならふつうに答える。試験の途中で付け替えてよい。 */
  on?: (path: string, ordinary: () => Response) => Answer | undefined
  /** 書き込み（POST）への答え。渡さなければ 404。 */
  write?: (path: string, body: Json) => Answer
  /** 記録の後に変わった指示の中身（followUpId ごと）。指示の並びと詳細の両方の応答に効く。 */
  changed?: Record<string, Json>
}

function serve(server: Server = {}): Server {
  const now = (who: Who, which: Which): Json => ({ ...followUp(who, which), ...server.changed?.[`f-${who.patientId}-${which}`] })
  const list = (who: Who): Json => {
    const reports = [{ reportId: `r-${who.patientId}`, collectedOn: '2026-12-15', sourceName: '架空検査センター', itemNames: 'HbA1c', followUps: [now(who, 'a'), now(who, 'b')] }]
    return { ...followUpsBody(who), openCount: reports[0]!.followUps.filter((f) => f.state === 'pending' || f.state === 'unreached').length, reports }
  }
  const ordinary = (path: string): Response => {
    for (const who of people) {
      if (path === `/api/patients/${who.patientId}`) return json(patientBody(who))
      if (path === readPaths.table(who)) return json(tableBody(who))
      if (path === `/api/lab-reports/r-${who.patientId}`) return json(reportBody(who))
      if (path === readPaths.list(who)) return json(list(who))
      for (const which of ['a', 'b'] as const) if (path === readPaths.detail(who, which)) return json(now(who, which))
    }
    if (path === '/api/lab-followups') {
      // 7.3 の一覧：患者ごとに1つ目の指示の行（種類の名前は kindName）
      const items = people.map((who) => ({ ...followUp(who, 'a'), ...personOf(who), phone: undefined, kindName: kinds.a.name }))
      return json({ totalCount: items.length, correctionMarkCount: 0, blockedCorrectionCount: 0, specimenDoubtCount: 0, unlinkNoticeCount: 0, items, unlinkNotices: [] })
    }
    if (path === '/api/lab-followups/count') return json({ role: 2, instructed: 2, all: 2, correctionMarks: 0, blockedCorrections: 0, unlinkNotices: 0 })
    if (path === '/api/lab-reviews/pending/count') return json({ mine: 0, all: 0, reviewerInactive: 0, unlinkNotices: 0, blockedCorrectionNotices: 0 })
    if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    return problem(404, 'not-found')
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input).split('?')[0]!
      if ((init?.method ?? 'GET') !== 'GET') return (await server.write?.(path, JSON.parse(String(init?.body ?? '{}')) as Json)) ?? problem(404, 'not-found')
      return (await server.on?.(path, () => ordinary(path))) ?? ordinary(path)
    }),
  )
  return server
}

/** 放すまで答えない応答。 */
function held(answer: () => Answer): { answer: Promise<Response>; release: () => Promise<void> } {
  let open: () => void = () => undefined
  const gate = new Promise<void>((r) => {
    open = r
  })
  return {
    answer: gate.then(answer),
    release: () =>
      act(async () => {
        open()
        await new Promise((r) => setTimeout(r, 20))
      }),
  }
}

// ---------- 画面 ----------

const physician: Session = {
  userId: 'dev-doctor',
  displayName: '架空 一郎',
  roles: ['physician'],
  permissions: ['patient.basic.read', 'record.history.read', 'record.history.read.view', 'lab_result.respond', 'lab_result.respond.view', 'lab_result.confirm', 'lab_result.confirm.view'],
  idleTimeoutSeconds: 600, environment: null,
}

const show = () => render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
const settle = (ms = 40) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })
const flat = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, ' ')
const main = () => screen.getByRole('main')
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const go = (name: string | RegExp) => fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name }))
const buttons = (name: string) => within(main()).queryAllByRole('button', { name })
const reread = () => buttons('読み直す')
const orders = () => within(main()).getByRole('navigation', { name: '指示の並び' })
/** a が b より前にある（見出しの行 → 知らせ → 区画の順を見る）。 */
const isBefore = (a: Element, b: Element) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0
const onBody = () => document.activeElement === null || document.activeElement === document.body
const focusIsNotLost = (when: string) => expect(onBody(), `${when}：フォーカスがページの外（body）に落ちた`).toBe(false)
/** 本物のブラウザと同じく、押す前にフォーカスを移す。 */
function press(button: HTMLElement) {
  button.focus()
  fireEvent.click(button)
}

/** 対応待ちの一覧（LF1）のその患者の行から、患者を開いて LF2 へ移る（帯2が替わるまで待つ）。 */
async function openLf2(who: Who) {
  go(/^対応待ち/)
  const memo = await screen.findByText(new RegExp(memoOf(who, 'a')))
  fireEvent.click(memo.closest('tr')!)
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '患者を開いて対応する' }))
  await waitFor(() => expect(flat(banner())).toContain(who.patientNumber))
  await waitFor(() => expect(within(main()).queryByRole('heading', { name: '対応待ち' })).toBeNull())
}
/** 左の列の［検査結果］から、開いている患者の LR へ移る。 */
async function openLr(who: Who) {
  await openLf2(who)
  await settle()
  go('検査結果')
}

/** 見出しの行：画面の名前・患者ID・氏名の見出しが h1 で1つだけあり、帯2の患者と同じ。もう一方の患者のものは出ていない。 */
function expectHead(screenName: '検査結果' | '結果への対応', who: Who, when = ''): HTMLElement {
  const all = within(main()).queryAllByRole('heading', { name: /対象：患者ID/ })
  expect(all, `${when}：対象の患者を書いた見出しが1つでない`).toHaveLength(1)
  const heading = all[0]!
  expect(flat(heading), when).toBe(`${screenName} 対象：患者ID ${who.patientNumber} ${who.name.replace(/\s+/g, ' ')}`)
  expect(heading.tagName, `${when}：見出しの段（ほかの載せた画面と同じ h1）`).toBe('H1')
  expect(within(main()).getAllByRole('heading', { level: 1 }), `${when}：h1 が1つでない`).toHaveLength(1)
  expect(flat(banner()), when).toContain(who.patientNumber)
  expect(flat(main()), `${when}：別の患者の患者IDが本体に出ている`).not.toContain(otherOf(who).patientNumber)
  return heading
}

const stateTexts = ['対応待ち', '連絡がつかず残す', '対応済み', '取り下げ']
/** その文字だけの要素のうち、見出しの行（指示の並びより上）にあるもの。「指示」の欄の見出しの「取り下げ」などは数えない。 */
const inHeadRow = (text: string) => within(main()).queryAllByText(text, { exact: true }).filter((el) => isBefore(el, orders()))
/** 見出しの行の種類・状態・［指示を取り下げる］が、この指示の、この状態のものだけである。 */
function expectHeadRowOf(which: Which, state: string, canWithdraw: boolean, when: string) {
  for (const x of ['a', 'b'] as const) expect(inHeadRow(kinds[x].name), `${when}：見出しの行の種類「${kinds[x].name}」`).toHaveLength(x === which ? 1 : 0)
  for (const x of stateTexts) expect(inHeadRow(x), `${when}：見出しの行の状態「${x}」`).toHaveLength(x === state ? 1 : 0)
  expect(buttons('指示を取り下げる'), `${when}：［指示を取り下げる］の数`).toHaveLength(canWithdraw ? 1 : 0)
}
/** どの指示の中身も読めていない間：種類・状態・［指示を取り下げる］が、どの指示のものも出ていない。 */
function expectNoFollowUpShown(when: string) {
  for (const x of [...Object.values(kinds).map((k) => k.name), ...stateTexts]) expect(within(main()).queryAllByText(x, { exact: true }), `${when}：読めていないのに「${x}」が出ている`).toHaveLength(0)
  expect(buttons('指示を取り下げる'), `${when}：どの指示を取り下げるのか分からないボタンが出ている`).toHaveLength(0)
}
/** 検査結果（LR）の「未確認 N件」。 */
const expectNoPendingCount = (when: string) => expect(flat(main()), `${when}：読めていないのに、未確認の件数が出ている`).not.toMatch(/未確認\s*\d+\s*件/)

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

// ======================================================================

describe('#1415 受入条件7・3（A）・UI-2-4・UI-6-10：結果への対応（LF2）は、読めていないときも空のときも、同じ見出しの行（画面の名前・患者ID・氏名）と［対応待ちの一覧に戻る］が1つずつ出る', () => {
  const never = () => new Promise<Response>(() => undefined)
  const failed = '結果への対応を読み込めませんでした。通信を確かめて、読み直してください。'
  const cases: readonly { state: string; at: (who: Who) => string; answer: (who: Who) => Answer; text: string; rereads: number }[] = [
    { state: '指示の並びを読み込み中', at: readPaths.list, answer: never, text: '結果への対応を読み込んでいます…', rereads: 0 },
    { state: '指示の並びを読めない（500）', at: readPaths.list, answer: () => problem(500, 'internal'), text: failed, rereads: 1 },
    { state: '指示の並びを読めない（通信が切れた）', at: readPaths.list, answer: networkDown, text: failed, rereads: 1 },
    { state: '指示の並びの応答が別の患者のもの（FS-1）', at: readPaths.list, answer: (who) => json(followUpsBody(otherOf(who))), text: failed, rereads: 1 },
    { state: '指示がない（空）', at: readPaths.list, answer: (who) => json(followUpsBody(who, [])), text: 'この患者への対応の指示はありません。', rereads: 0 },
    { state: '一覧で選んだ指示が見つからない', at: readPaths.list, answer: (who) => json(followUpsBody(who, ['b'])), text: '一覧で選んだ対応は、この患者の対応の並びにありません。対応待ちの一覧を読み直してください。', rereads: 0 },
    { state: '指示の詳細を読み込み中', at: (who) => readPaths.detail(who, 'a'), answer: never, text: '結果への対応を読み込んでいます…', rereads: 0 },
    { state: '指示の詳細を読めない（500）', at: (who) => readPaths.detail(who, 'a'), answer: () => problem(500, 'internal'), text: failed, rereads: 1 },
    // 403 の文は今の画面が出すもの（読めなかったときと同じ文）。文を直すかは、このチケットの範囲の外
    { state: '指示の並びを読む権限がない（403）', at: readPaths.list, answer: () => problem(403, 'forbidden'), text: failed, rereads: 1 },
    { state: '指示の詳細を読む権限がない（403）', at: (who) => readPaths.detail(who, 'a'), answer: () => problem(403, 'forbidden'), text: failed, rereads: 1 },
    { state: '指示の詳細の応答が別の患者のもの（FS-1）', at: (who) => readPaths.detail(who, 'a'), answer: (who) => json(followUp(otherOf(who), 'a')), text: failed, rereads: 1 },
  ]
  it.each(cases)('$state', async ({ at, answer, text, rereads }) => {
    serve({ on: (path) => (path === at(p2) ? answer(p2) : undefined) })
    show()
    await openLf2(p2)
    const shown = await within(main()).findByText(text)
    await settle()
    const heading = expectHead('結果への対応', p2)
    expect(isBefore(heading, shown), '見出しの行が、知らせ・空の文より上にない').toBe(true)
    expect(buttons('対応待ちの一覧に戻る')).toHaveLength(1)
    expect(reread(), '［読み直す］の数').toHaveLength(rereads)
    expect(flat(main()), '別の患者の指示が出ている').not.toContain(`${p1.patientId} の`)
    expect(flat(main()), '読めていないのに、電話番号が出ている').not.toMatch(/電話番号/)
    expectNoFollowUpShown('この状態')
  })

  it('読めたとき：見出しの行の下に指示の並び、その下に指示の中身が出る。種類・状態・［指示を取り下げる］・［対応待ちの一覧に戻る］は、指示の並びより上（見出しの行）にある', async () => {
    serve()
    show()
    await openLf2(p1)
    await within(main()).findByText(memoOf(p1, 'a'))
    const heading = expectHead('結果への対応', p1)
    expect(isBefore(heading, orders()), '指示の並びが見出しの行より上にある（lab-result-followups.md 13.4）').toBe(true)
    expect(isBefore(orders(), within(main()).getByText(memoOf(p1, 'a')))).toBe(true)
    expect(buttons('対応待ちの一覧に戻る')).toHaveLength(1)
    for (const [name, el] of [
      ['種類', within(main()).getAllByText('電話で連絡', { exact: true })[0]!],
      ['状態', within(main()).getByText('対応待ち', { exact: true })],
      ['［指示を取り下げる］', buttons('指示を取り下げる')[0]!],
      ['［対応待ちの一覧に戻る］', buttons('対応待ちの一覧に戻る')[0]!],
    ] as const)
      expect(isBefore(el, orders()), `${name}が、見出しの行（指示の並びより上）にない`).toBe(true)
  })
})

describe('#1415 の画面の設計5節（LF2）・HZ-570：見出しが指示の詳細の外に出ても、指示を選び直したときに、見出しは作り直されず、前の指示の種類・状態・操作を残さない', () => {
  it.each([
    ['読めた', (): Response | undefined => undefined],
    ['読めない（500）', () => problem(500, 'internal')],
  ] as const)('別の指示を選び、その詳細を待つ間と、%s後', async (result, answer) => {
    const server = serve()
    show()
    await openLf2(p1)
    await within(main()).findByText(memoOf(p1, 'a'))
    await waitFor(() => expect(buttons('指示を取り下げる')).toHaveLength(1))
    const heading = expectHead('結果への対応', p1, '1つ目の指示')

    const gate = held(() => answer() ?? json(followUp(p1, 'b')))
    server.on = (path) => (path === readPaths.detail(p1, 'b') ? gate.answer : undefined)
    press(within(orders()).getByRole('button', { name: /^受診の案内/ }))
    await settle()
    const nothingOfFirst = (when: string) => {
      expect(within(main()).queryByText(memoOf(p1, 'a')), `${when}：前の指示のメモ`).toBeNull()
      expect(within(main()).queryAllByText('電話で連絡', { exact: true }), `${when}：前の指示の種類`).toHaveLength(0)
      expect(within(main()).queryAllByText('対応待ち', { exact: true }), `${when}：前の指示の状態`).toHaveLength(0)
    }
    expect(expectHead('結果への対応', p1, '待つ間'), '待つ間：見出しが作り直された').toBe(heading)
    nothingOfFirst('待つ間')
    expect(buttons('指示を取り下げる'), '待つ間：どの指示を取り下げるのか分からないボタンが残っている').toHaveLength(0)
    focusIsNotLost('待つ間')

    await gate.release()
    await settle()
    expect(expectHead('結果への対応', p1, '後'), '後：見出しが作り直された').toBe(heading)
    nothingOfFirst('後')
    focusIsNotLost('後')
    expect(buttons('対応待ちの一覧に戻る')).toHaveLength(1)
    if (result === '読めた') {
      expect(within(main()).getAllByText('受診の案内', { exact: true }).length).toBeGreaterThan(0)
      // 見出しの行の［指示を取り下げる］は、選び直した後の指示のもの
      press(buttons('指示を取り下げる')[0]!)
      const dialog = await screen.findByRole('dialog', { name: '指示を取り下げる' })
      expect(flat(dialog)).toContain(memoOf(p1, 'b'))
      expect(flat(dialog)).not.toContain(memoOf(p1, 'a'))
      expect(flat(dialog)).toContain(p1.patientNumber)
    } else {
      expect(within(main()).getByText(/結果への対応を読み込めませんでした/)).toBeTruthy()
      expect(buttons('指示を取り下げる')).toHaveLength(0)
    }
  })
})

describe('#1415・HZ-570：同じ患者の別の指示を選んだ後に、前の指示の詳細が遅れて届いても、見出しの行（種類・状態・［指示を取り下げる］）は前の指示のものにならない', () => {
  it.each([
    ['読めた後', 'すぐ読める'],
    ['読めなかった（500）後', '失敗する'],
    ['まだ届かない間', '後で届く'],
  ] as const)('2つ目の指示の詳細が、%sに、1つ目が届く', async (_when, second) => {
    const server = serve()
    const first = held(() => json(followUp(p1, 'a')))
    const later = held(() => json(followUp(p1, 'b')))
    const asked: Which[] = []
    server.on = (path) => {
      if (path === readPaths.detail(p1, 'a')) {
        asked.push('a')
        return first.answer
      }
      if (path !== readPaths.detail(p1, 'b')) return undefined
      asked.push('b')
      return second === '失敗する' ? problem(500, 'internal') : second === '後で届く' ? later.answer : undefined
    }
    show()
    await openLf2(p1)
    // 1つ目の詳細を頼み終え、まだ届いていない
    await waitFor(() => expect(asked).toEqual(['a']))
    press(await within(main()).findByRole('button', { name: /^受診の案内/ }))
    await waitFor(() => expect(asked).toEqual(['a', 'b']))
    await settle()
    const check = (when: string) => {
      expectHead('結果への対応', p1, when)
      expect(within(main()).queryByText(memoOf(p1, 'a')), `${when}：1つ目の指示のメモ`).toBeNull()
      if (second === 'すぐ読める') {
        expect(within(main()).getByText(memoOf(p1, 'b')), when).toBeTruthy()
        expectHeadRowOf('b', '連絡がつかず残す', true, when)
      } else expectNoFollowUpShown(when)
    }
    check('1つ目が届く前')
    await first.release()
    await settle()
    check('1つ目が届いた後')
    if (second === '失敗する') return
    if (second === '後で届く') {
      await later.release()
      await settle()
      expectHeadRowOf('b', '連絡がつかず残す', true, '2つ目も届いた後')
    }
    // 取り下げる窓と、送る先が、2つ目の指示のもの（取り下げは元に戻せない）
    const written: string[] = []
    server.write = (path) => {
      written.push(path)
      return json({ followUpId: `f-${p1.patientId}-b`, state: 'withdrawn' }, 201)
    }
    press(buttons('指示を取り下げる')[0]!)
    const dialog = await screen.findByRole('dialog', { name: '指示を取り下げる' })
    expect(flat(dialog)).toContain(memoOf(p1, 'b'))
    expect(flat(dialog)).not.toContain(memoOf(p1, 'a'))
    fireEvent.change(within(dialog).getByLabelText(/^取り下げる理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取り下げる' }))
    await waitFor(() => expect(written).toEqual([`/api/lab-followups/f-${p1.patientId}-b/withdrawal`]))
    await settle()
  })
})

describe('#1415・HZ-571：結果への対応（LF2）で記録した後、読み直すと、見出しの行の状態と［指示を取り下げる］が、記録の後の状態に変わる', () => {
  const id = `f-${p1.patientId}-a`
  const told = { occurredAt: '2026-12-17T04:20:00+00:00', method: 'phone' }
  const completedBy = (staff: typeof doctor): Json => ({
    state: 'completed',
    completion: told,
    toldPatient: true,
    toldAt: told.occurredAt,
    toldMethod: told.method,
    actions: [{ actionId: 'a-1', entryKind: 'completion', ...told, result: null, note: null, recordedBy: staff, recordedAt: '2026-12-17T04:20:30+00:00', retraction: null }],
  })
  const withdrawnNow: Json = { state: 'withdrawn', withdrawal: { withdrawnAt: '2026-12-17T04:30:00+00:00', withdrawnBy: doctor, reason: '架空の理由' } }

  /** ［対応済みにする］［指示を取り下げる］の窓を開き、要る欄を入れて実行する。 */
  async function run(action: '対応済みにする' | '指示を取り下げる') {
    press(buttons(action)[0]!)
    const dialog = await screen.findByRole('dialog', { name: action })
    if (action === '対応済みにする') fireEvent.change(within(dialog).getByLabelText('伝えた方法'), { target: { value: 'phone' } })
    else fireEvent.change(within(dialog).getByLabelText(/^取り下げる理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: action === '対応済みにする' ? action : '取り下げる' }))
    return dialog
  }

  it.each([
    { name: '対応済みにした', action: '対応済みにする', path: 'actions', reply: () => json({ followUpId: id, state: 'completed' }, 201), after: completedBy(doctor), notice: /対応済みにしました（/, close: null, state: '対応済み' },
    { name: '指示を取り下げた', action: '指示を取り下げる', path: 'withdrawal', reply: () => json({ followUpId: id, state: 'withdrawn' }, 201), after: withdrawnNow, notice: /取り下げました（/, close: null, state: '取り下げ' },
    { name: '対応済みにしようとしたら、別の職員が先に対応済みにしていた（409）', action: '対応済みにする', path: 'actions', reply: () => problem(409, 'lab-followup-completed'), after: completedBy(clerk), notice: /架空 花子が先に対応済みにしました/, close: '最新の内容を読み直す', state: '対応済み' },
    { name: '取り下げようとしたら、別の職員が先に対応済みにしていた（409）', action: '指示を取り下げる', path: 'withdrawal', reply: () => problem(409, 'lab-followup-completed'), after: completedBy(clerk), notice: /すでに対応済みになっています。記録していません。/, close: 'やめる', state: '対応済み' },
  ] as const)('$name', async ({ action, path, reply, after, notice, close, state }) => {
    const written: string[] = []
    const server = serve()
    server.write = (to) => {
      written.push(to)
      server.changed = { [id]: after }
      return reply()
    }
    show()
    await openLf2(p1)
    await within(main()).findByText(memoOf(p1, 'a'))
    await settle()
    expectHeadRowOf('a', '対応待ち', true, '記録の前')

    const dialog = await run(action)
    if (close !== null) {
      await within(dialog).findByText(notice)
      fireEvent.click(within(dialog).getByRole('button', { name: close }))
    }
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await within(main()).findByText(notice)
    await settle()
    expect(written).toEqual([`/api/lab-followups/${id}/${path}`])
    expectHead('結果への対応', p1, '記録の後')
    expect(within(main()).getByText(memoOf(p1, 'a'))).toBeTruthy()
    // 「対応待ち」と［指示を取り下げる］が残らず、種類は記録した指示のまま
    expectHeadRowOf('a', state, false, '記録の後')
  })
})

describe('#1415 受入条件8・3（A）・UI-6-10：検査結果（LR）は、どの状態でも同じ見出しの行が出て、［読み直す］が1つだけある', () => {
  it.each([
    { state: '読み込み中', answer: () => new Promise<Response>(() => undefined), text: '検査結果を読み込んでいます…' },
    { state: '空', answer: (who: Who) => json(emptyTable(who)), text: 'この患者の検査結果はありません。' },
  ])('$state：［読み直す］は見出しの行にあり、文の下に離れていない', async ({ state, answer, text }) => {
    serve({ on: (path) => (path === readPaths.table(p2) ? answer(p2) : undefined) })
    show()
    await openLr(p2)
    const shown = await within(main()).findByText(text)
    await settle()
    const heading = expectHead('検査結果', p2)
    expect(reread(), '［読み直す］の数').toHaveLength(1)
    expect(isBefore(heading, reread()[0]!) && isBefore(reread()[0]!, shown), '［読み直す］が、見出しと文の間（見出しの行）にない').toBe(true)
    if (state === '読み込み中') expectNoPendingCount(state)
  })

  it.each([
    { state: '500', answer: () => problem(500, 'internal') as Answer },
    { state: '通信が切れた', answer: networkDown as (who: Who) => Answer },
    { state: '応答が別の患者のもの（LS-1）', answer: (who: Who) => json(tableBody(otherOf(who))) as Answer },
  ])('失敗（$state）：見出しの行と知らせが出て、［読み直す］は知らせのすぐ下の1つだけ。別の患者の値は出ない', async ({ answer }) => {
    serve({ on: (path) => (path === readPaths.table(p2) ? answer(p2) : undefined) })
    show()
    await openLr(p2)
    const notice = await within(main()).findByText('検査結果を読み込めませんでした。［読み直す］を押してください。')
    await settle()
    const heading = expectHead('検査結果', p2)
    expect(isBefore(heading, notice)).toBe(true)
    expect(reread(), '［読み直す］の数（見出しの行に重ねて出さない。UI-6-2）').toHaveLength(1)
    expect(isBefore(notice, reread()[0]!), '［読み直す］が知らせの下にない').toBe(true)
    expect(flat(main())).not.toContain(p1.hba1c)
    expectNoPendingCount('失敗')
  })

  it('読めたとき：見出しの行に「未確認 1件」と［読み直す］があり、表と報告より上にある', async () => {
    serve()
    show()
    await openLr(p1)
    await screen.findByRole('article', { name: '検査結果 採取 2026/12/15' })
    const heading = expectHead('検査結果', p1)
    const table = within(main()).getByRole('table', { name: '検査結果の時系列' })
    expect(reread()).toHaveLength(1)
    for (const el of [within(main()).getByText('未確認 1件'), reread()[0]!]) expect(isBefore(heading, el) && isBefore(el, table)).toBe(true)
  })
})

describe('#1415 受入条件8・UI-7-6：検査結果（LR）の［読み直す］の後も、フォーカスがページの外（body）に落ちない', () => {
  it.each([
    ['結果あり', (who: Who) => json(tableBody(who)), '検査結果の時系列'],
    ['空', (who: Who) => json(emptyTable(who)), 'この患者の検査結果はありません。'],
  ] as const)('%s の画面で押すと、待つ間も読めた後も、フォーカスは押した［読み直す］に残り、待つ間も見出しが出ている', async (_state, body, sign) => {
    const server = serve({ on: (path) => (path === readPaths.table(p1) ? body(p1) : undefined) })
    show()
    await openLr(p1)
    const shown = () => within(main()).queryByRole('table', { name: sign }) ?? within(main()).queryByText(sign)
    await waitFor(() => expect(shown()).not.toBeNull())
    await settle()
    const gate = held(() => body(p1))
    server.on = (path) => (path === readPaths.table(p1) ? gate.answer : undefined)
    press(reread()[0]!)
    await settle()
    expectHead('検査結果', p1, '待つ間')
    expect(shown(), '待つ間に、前に読んだ中身が残っている').toBeNull()
    expectNoPendingCount('読み直しを待つ間')
    expect(document.activeElement, '待つ間').toBe(reread()[0])
    await gate.release()
    await waitFor(() => expect(shown()).not.toBeNull())
    await settle()
    expectHead('検査結果', p1, '後')
    expect(document.activeElement, '読めた後').toBe(reread()[0])
  })

  it('失敗し、知らせの下の［読み直す］を押してまた失敗し、もう一度押して読めても、フォーカスが落ちず、見出しは出たまま', async () => {
    const server = serve()
    show()
    await openLr(p1)
    await screen.findByRole('article', { name: '検査結果 採取 2026/12/15' })
    for (const when of ['1回目の失敗', '2回目の失敗']) {
      server.on = (path) => (path === readPaths.table(p1) ? problem(500, 'internal') : undefined)
      press(reread()[0]!)
      await settle()
      expect(within(main()).getByText(/検査結果を読み込めませんでした/)).toBeTruthy()
      expectHead('検査結果', p1, when)
      expectNoPendingCount(when)
      focusIsNotLost(when)
    }
    server.on = undefined
    press(reread()[0]!)
    await screen.findByRole('article', { name: '検査結果 採取 2026/12/15' })
    await settle()
    expectHead('検査結果', p1, '読めた後')
    focusIsNotLost('読めた後')
  })
})

describe('#1415 受入条件2・UI-7-6：結果への対応（LF2）の［読み直す］の後も、フォーカスがページの外（body）に落ちない', () => {
  it.each([
    ['指示の並び', readPaths.list(p1)],
    ['指示の詳細', readPaths.detail(p1, 'a')],
  ] as const)('%s を読めなかった後に押してまた失敗し、もう一度押して読めたとき。見出しは出たまま', async (_what, at) => {
    const server = serve({ on: (path) => (path === at ? problem(500, 'internal') : undefined) })
    show()
    await openLf2(p1)
    await within(main()).findByText(/結果への対応を読み込めませんでした/)
    press(reread()[0]!)
    await settle()
    expectHead('結果への対応', p1, 'また失敗した後')
    focusIsNotLost('また失敗した後')
    server.on = undefined
    press(reread()[0]!)
    await within(main()).findByText(memoOf(p1, 'a'))
    await settle()
    expectHead('結果への対応', p1, '読めた後')
    focusIsNotLost('読めた後')
  })

  it('指示の並び を読めなかった後に押し、読めたが指示が0件だったとき（指示の中身が出ないので、フォーカスを受け取るものが見出しの行だけになる）', async () => {
    const at = readPaths.list(p1)
    const server = serve({ on: (path) => (path === at ? problem(500, 'internal') : undefined) })
    show()
    await openLf2(p1)
    await within(main()).findByText(/結果への対応を読み込めませんでした/)
    server.on = (path) => (path === at ? json(followUpsBody(p1, [])) : undefined)
    press(reread()[0]!)
    await within(main()).findByText('この患者への対応の指示はありません。')
    await settle()
    expectHead('結果への対応', p1, '0件と分かった後')
    focusIsNotLost('0件と分かった後')
  })
})

describe('#1415 受入条件1・HZ-006・HZ-010・HZ-570（見出しの患者・選んでいる指示と、本体の中身だけ）：操作の順番を入れ替えても、見出しの患者は帯2の患者と同じで、別の患者の中身と並ばない。見出しの行の種類・状態は選んでいる指示のもので、読めていなければ出ない（design-and-verification.md 3.5。種を固定）', () => {
  /** 種を固定した乱数（mulberry32）。 */
  function random(seed: number) {
    let a = seed
    return (n: number) => {
      a = (a + 0x6d2b79f5) | 0
      let t = Math.imul(a ^ (a >>> 15), 1 | a)
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
      return Math.floor((((t ^ (t >>> 14)) >>> 0) / 4294967296) * n)
    }
  }
  const operations = ['P1のLF2を開く', 'P2のLF2を開く', '検査結果へ移る', '検査結果を読み直す', '別の指示を選ぶ'] as const
  const replies = ['すぐ読める', '失敗する', '次の操作の後に届く'] as const
  type Operation = (typeof operations)[number]
  const all = { title: 'P1・P2 を開き替えながら、検査結果と結果への対応を行き来し、読み直し、別の指示を選ぶ', from: operations, must: [] }
  // 上の列では、指示を続けて選び直すことがほとんど起きない。結果への対応の中だけの列を別に流す
  const inLf2 = { title: '結果への対応で、別の指示を続けて選び直し、時々 P1・P2 を開き替える', from: ['P1のLF2を開く', 'P2のLF2を開く', '別の指示を選ぶ', '別の指示を選ぶ', '別の指示を選ぶ'] as const, must: ['選び直した後に、前の指示の詳細が届く'] }

  it.each([
    { seed: 1415, ...all },
    { seed: 14151, ...all },
    { seed: 14152, ...all },
    { seed: 1570, ...inLf2 },
    { seed: 15701, ...inLf2 },
    { seed: 15702, ...inLf2 },
  ])('種 $seed：同じ氏名・同じ読みの2人。$title。読みは、すぐ読める・失敗する・次の操作の後に遅れて届くを混ぜる', async ({ seed, from, must }) => {
    const next = random(seed)
    const done: string[] = []
    const counts = new Map<string, number>()
    const count = (key: string) => counts.set(key, (counts.get(key) ?? 0) + 1)
    let late: { release: () => Promise<void> }[] = []
    const server = serve()
    show()
    let who: Who | null = null
    let view: '検査結果' | '結果への対応' = '結果への対応'
    let which: Which = 'a'
    const check = (when: string) => {
      expectHead(view, who!, when)
      const body = flat(main())
      const other = otherOf(who!)
      for (const text of [`${other.patientId} の`, other.phone, other.hba1c]) expect(body, `${when}：別の患者の中身`).not.toContain(text)
      if (view !== '結果への対応') return
      expect(within(main()).queryByText(memoOf(who!, which === 'a' ? 'b' : 'a')), `${when}：選んでいない指示のメモ`).toBeNull()
      if (within(main()).queryByText(memoOf(who!, which)) === null) expectNoFollowUpShown(when)
      else expectHeadRowOf(which, which === 'a' ? '対応待ち' : '連絡がつかず残す', true, when)
    }
    try {
      for (let i = 0; i < 30; i++) {
        let op: Operation = from[i === 0 ? next(2) : next(from.length)]!
        // できない操作は、その時点でできる操作に替える（飛ばさない）
        if (op === '検査結果を読み直す' && (view !== '検査結果' || reread().length === 0)) op = '検査結果へ移る'
        if (op === '別の指示を選ぶ' && (view !== '結果への対応' || within(main()).queryByRole('navigation', { name: '指示の並び' }) === null)) op = who === p1 ? 'P2のLF2を開く' : 'P1のLF2を開く'
        const reply = replies[next(replies.length)]!
        done.push(`${op}（${reply}）`)
        const before = late
        late = []
        server.on = (path, ordinary) => {
          if (!/\/(lab-results|lab-followups(\/f-[^/]+)?)$/.test(path) || !path.startsWith('/api/patients/')) return undefined
          count(reply)
          if (reply === '失敗する') return problem(500, 'internal')
          if (reply === 'すぐ読める') return undefined
          const gate = held(ordinary)
          late.push(gate)
          return gate.answer
        }
        if (op === 'P1のLF2を開く' || op === 'P2のLF2を開く') {
          who = op === 'P1のLF2を開く' ? p1 : p2
          await openLf2(who)
          view = '結果への対応'
          which = 'a'
        } else if (op === '検査結果へ移る') {
          go('検査結果')
          view = '検査結果'
        } else if (op === '検査結果を読み直す') press(reread()[0]!)
        else {
          which = which === 'a' ? 'b' : 'a'
          press(within(orders()).getByRole('button', { name: new RegExp(`^${kinds[which].name}`) }))
          if (before.length > 0 && done.at(-2)!.startsWith('別の指示を選ぶ')) count('選び直した後に、前の指示の詳細が届く')
        }
        count(op)
        await settle()
        check(`${i + 1}回目の直後`)
        // 前の操作で頼んだ読みが、今ごろ届く
        for (const gate of before) await gate.release()
        await settle()
        check(`${i + 1}回目の後に、前の読みが届いた後`)
      }
      // 選ばれなかった操作・遅れなかった応答があれば、確かめたことにならない
      for (const key of [...from, ...replies, ...must]) expect(counts.get(key) ?? 0, `「${key}」が一度も起きていない`).toBeGreaterThan(0)
    } catch (e) {
      throw new Error(`種 ${seed}、操作の列：${done.join(' → ')}`, { cause: e })
    }
  })
})
