// 実装前の受入テスト。リスクA。実装より先に、実装者とは別に qa が書いた（#1310：受付一覧の会計連携の、要対応の内訳と列の置き方）。
// 照らしたもの：#1310 の受入条件と【画面の設計】のコメント（2026-12-27。2節の内訳の数え方、4節の確かめの表）、
// 列の並びを直した「【画面の設計】相談への答え」（D 案。1節の列の並び、4節の受入テストの直し）。
// 危険事象：HZ-107（「届かなかった」と読むと、レセコンに入っている分をもう一度入れる・要対応を見落とす）。
// 名前の頭の【回帰】は、今の版でも通る守りの試験（実装の後も通ること）。それ以外は、実装がないので今の版では落ちる。
// 列の幅・覆い・行の数は jsdom では測れないので、web/e2e/reception-billing-column.e2e.ts に置いた。
// 応答の符号はサーバーの本物（SubmissionLedger・AdapterInvoker・BillingSnapshot が返す値。会計待ちの印は marked・failed・not_tried、残った部分は drugs・diseases）。
// 架空の患者だけを使う。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { parseBillingView, type EncounterStatus } from './api'
import { attentionSummary, billingCell, matchesBillingFilter, type BillingFilter } from './format'

type Raw = Record<string, unknown>

/** 中途データの状態の応答（ReceptionEndpoints の形）。 */
const md = (status: string, extra: Raw = {}): Raw => ({
  status,
  previousAttemptNotDelivered: false,
  needsInquiry: status === 'unknown',
  warningCode: status === 'accepted_with_warning' ? 'W01' : null,
  partialRegistered: status === 'partial' ? ['drugs'] : [],
  awaitingBillingMark: 'not_tried',
  submissionId: status === 'not_submitted' ? null : 's-md-1310',
  deletion: null,
  resendRequired: null,
  ...extra,
})

/** 来院の状態の応答。既定は「受理」（ZERO から来院を送る形）で、中途データはまだない。 */
const visit = (over: Raw = {}): Raw => ({
  status: 'accepted',
  previousAttemptNotDelivered: false,
  rejectionCategory: over.status === 'rejected' ? 'business_error' : null,
  needsInquiry: over.status === 'unknown',
  warningCode: over.status === 'accepted_with_warning' ? 'K2' : null,
  sameDayVisitSubmittedElsewhere: false,
  mode: 'submission',
  linked: true,
  unknownCause: null,
  medicalData: md('not_submitted'),
  changedAfterSubmission: null,
  differentItems: over.status === 'conflict' ? ['department'] : [],
  ...over,
})
/** レセコンの受付に結び付けた形（会計待ちの印は、この形で受理したときに付ける。billing-medical-data.md 6.6）。 */
const linked = (over: Raw = {}): Raw => visit({ status: 'not_submitted', mode: 'receipt_visit_link', linked: true, ...over })
const changed: Raw = { changedAfterSubmission: { parts: ['prescriptions'], lastChangedAt: '2026-12-27T02:00:00Z' } }

const row = (billing: Raw, status: EncounterStatus = 'awaiting_billing', recordsAllVoided = false) => ({ status, recordsAllVoided, billing: parseBillingView(billing) })
type Row = ReturnType<typeof row>
const summary = (...rows: Row[]) => attentionSummary(rows)
const one = (part: string) => `会計連携の要対応：1件（${part} 1）`

describe('#1310 受入条件1・HZ-107：要対応の内訳は、列の文字と同じ言葉で数え、当てはまらない行を「前回届かなかった」に入れない', () => {
  it.each<[string, Raw, string, string]>([
    ['来院が一部だけ登録', visit({ status: 'partial' }), '要対応：一部だけ登録', '一部だけ登録'],
    ['中途データが一部だけ登録（薬だけ残った）', visit({ medicalData: md('partial') }), '中途データ：要対応：一部だけ登録', '一部だけ登録'],
    ['中途データが一部だけ登録（病名だけ残った）', linked({ medicalData: md('partial', { partialRegistered: ['diseases'] }) }), '中途データ：要対応：一部だけ登録', '一部だけ登録'],
    ['来院が警告つき受理', visit({ status: 'accepted_with_warning' }), '警告つき受理（符号 K2', '警告つき受理'],
    ['中途データが警告つき受理', visit({ medicalData: md('accepted_with_warning') }), '中途データ：警告つき受理（符号 W01', '警告つき受理'],
    ['中途データは受理で、会計待ちの印が付かなかった', linked({ medicalData: md('accepted', { awaitingBillingMark: 'failed' }) }), 'レセコンの受付に会計待ちが付いていない', '会計待ちが付いていない'],
  ])('%s の1行は、列にその文字が出て、内訳もその言葉の1件になる', (_name, billing, text, part) => {
    const r = row(billing)
    expect(billingCell(r).text).toContain(text)
    expect(billingCell(r).attention).toBe(true)
    expect(summary(r)).toBe(one(part))
  })

  it.each<[string, Raw]>([
    ['来院', visit({ status: 'not_submitted', linked: false, previousAttemptNotDelivered: true })],
    ['中途データ', visit({ medicalData: md('not_submitted', { previousAttemptNotDelivered: true }) })],
  ])('【回帰】%sの列の文字が「未送信（前回は届かなかった）」の行は、「前回届かなかった」に数える', (_name, billing) => {
    const r = row(billing)
    expect(billingCell(r).text).toContain('要対応：未送信（前回は届かなかった）')
    expect(summary(r)).toBe(one('前回届かなかった'))
  })

  // 「前回は届かなかった」の印が応答に残っていても、列にその文字が出ない行は「前回届かなかった」でない（画面の設計2節の5「列の文字が…になる行だけ」）
  it.each<[string, Row, string, string]>([
    ['【回帰】記録がすべて取消された受付（送れない）で、送った後に変わった', row(visit({ status: 'not_submitted', linked: false, previousAttemptNotDelivered: true, ...changed }), 'examination_finished', true), '送れない（確定した記録がない）', '送った後に変わった'],
    ['【回帰】中途データは受理で、送った後に変わった', row(visit({ medicalData: md('accepted', { previousAttemptNotDelivered: true }), ...changed })), '中途データ：受理', '送った後に変わった'],
    ['来院が一部だけ登録', row(visit({ status: 'partial', previousAttemptNotDelivered: true })), '要対応：一部だけ登録', '一部だけ登録'],
    ['中途データが警告つき受理', row(visit({ medicalData: md('accepted_with_warning', { previousAttemptNotDelivered: true }) })), '警告つき受理', '警告つき受理'],
  ])('%s の行は、応答に前回届かなかった印が残っていても「前回届かなかった」に数えない', (_name, r, text, part) => {
    expect(billingCell(r).text).toContain(text)
    expect(billingCell(r).text).not.toContain('前回は届かなかった')
    expect(summary(r)).toBe(one(part))
  })
})

describe('#1310 画面の設計2節：2つの状態を持つ行は、決めた順の早いほうに1回だけ数える', () => {
  it.each<[string, string, Raw]>([
    ['来院が不明・中途データが一部だけ登録', '不明', visit({ status: 'unknown', medicalData: md('partial') })],
    ['来院が拒否・中途データが警告つき受理', '拒否', visit({ status: 'rejected', medicalData: md('accepted_with_warning') })],
    ['来院が警告つき受理・中途データが拒否', '拒否', visit({ status: 'accepted_with_warning', medicalData: md('rejected') })],
    ['来院が警告つき受理・中途データが相違', '相違', visit({ status: 'accepted_with_warning', medicalData: md('conflict') })],
    ['来院が警告つき受理・中途データが不明', '不明', visit({ status: 'accepted_with_warning', medicalData: md('unknown') })],
    ['中途データが一部だけ登録で、削除できずに残っている', '削除できていない', visit({ medicalData: md('partial', { deletion: 'still_present' }) })],
    ['来院が警告つき受理で、中途データを削除した後に送り直していない', '削除の後に送り直していない', visit({ status: 'accepted_with_warning', medicalData: md('partial', { deletion: 'deleted', resendRequired: true }) })],
  ])('【回帰】%s → %s（今の数え方の順を変えない）', (_name, part, billing) => {
    expect(summary(row(billing))).toBe(one(part))
  })

  it.each<[string, string, Raw]>([
    ['来院が警告つき受理・中途データが一部だけ登録', '一部だけ登録', visit({ status: 'accepted_with_warning', medicalData: md('partial') })],
    ['来院が一部だけ登録・中途データが前回届かなかった', '一部だけ登録', visit({ status: 'partial', medicalData: md('not_submitted', { previousAttemptNotDelivered: true }) })],
    ['来院が前回届かなかった・中途データが一部だけ登録', '一部だけ登録', visit({ status: 'not_submitted', linked: false, previousAttemptNotDelivered: true, medicalData: md('partial') })],
    ['来院が警告つき受理・中途データの会計待ちの印が付かない', '会計待ちが付いていない', visit({ status: 'accepted_with_warning', medicalData: md('accepted', { awaitingBillingMark: 'failed' }) })],
    ['中途データが一部だけ登録で、レセコンが削除を受け付けなかった', '一部だけ登録', visit({ medicalData: md('partial', { deletion: 'rejected' }) })],
    ['一部だけ登録で、送った後に変わった', '一部だけ登録', visit({ medicalData: md('partial'), ...changed })],
    ['警告つき受理で、送った後に変わった', '警告つき受理', visit({ status: 'accepted_with_warning', ...changed })],
    ['会計待ちの印が付かず、送った後に変わった', '会計待ちが付いていない', linked({ medicalData: md('accepted', { awaitingBillingMark: 'failed' }), ...changed })],
  ])('%s → %s', (_name, part, billing) => {
    expect(summary(row(billing))).toBe(one(part))
  })

  it('【回帰】来院が警告つき受理・中途データが前回届かなかった → 前回届かなかった', () => {
    expect(summary(row(visit({ status: 'accepted_with_warning', medicalData: md('not_submitted', { previousAttemptNotDelivered: true }) })))).toBe(one('前回届かなかった'))
  })

  it('中途データが警告つき受理で会計待ちの印も付かない行は、その2つのどちらかに1回だけ数え、「前回届かなかった」にしない（どちらにするかは画面の設計に明記がない）', () => {
    const r = row(linked({ medicalData: md('accepted_with_warning', { awaitingBillingMark: 'failed' }) }))
    expect([one('会計待ちが付いていない'), one('警告つき受理')]).toContain(summary(r))
  })
})

describe('#1310 画面の設計2節：削除済みの中途データの、送信の状態を内訳に数えない（列に出さないため）', () => {
  it.each<[string, Raw]>([
    ['一部だけ登録', md('partial', { deletion: 'deleted', resendRequired: false })],
    ['警告つき受理', md('accepted_with_warning', { deletion: 'deleted', resendRequired: false })],
    ['会計待ちの印が付かない受理', md('accepted', { awaitingBillingMark: 'failed', deletion: 'deleted', resendRequired: false })],
  ])('【回帰】%s の中途データを削除し、送り直すものもない行は、0件。送った後に変わった印があればその1件だけ', (_name, medicalData) => {
    const plain = row(linked({ medicalData }))
    expect(billingCell(plain)).toEqual({ text: '結び付け済み／中途データ：削除済み', attention: false })
    expect(summary(plain)).toBe('会計連携の要対応：0件')
    expect(summary(row(linked({ medicalData, ...changed })))).toBe(one('送った後に変わった'))
  })

  it('来院が警告つき受理なら、削除済みの中途データが一部だけ登録だったとしても「警告つき受理」に数える', () => {
    const r = row(visit({ status: 'accepted_with_warning', medicalData: md('partial', { deletion: 'deleted', resendRequired: false }) }))
    expect(billingCell(r).text).not.toContain('一部だけ登録')
    expect(summary(r)).toBe(one('警告つき受理'))
  })
})

/** 内訳の言葉と、その行の列に出ているはずの文字（画面の設計2節の表）。順は、内訳の表示の順。 */
const words: readonly (readonly [part: string, inCell: RegExp, filter: BillingFilter | null])[] = [
  ['拒否', /要対応：拒否/, 'rejected'],
  ['不明', /不明/, 'unknown'],
  ['相違', /要対応：相違/, 'conflict'],
  ['未結び付け', /要対応：未結び付け/, 'unlinked'],
  ['一部だけ登録', /要対応：一部だけ登録/, 'partial'],
  ['前回届かなかった', /要対応：未送信（前回は届かなかった）/, null],
  ['会計待ちが付いていない', /会計待ちが付いていない/, null],
  ['警告つき受理', /警告つき受理/, 'accepted_with_warning'],
  ['送った後に変わった', /送った後に変わった/, 'changed'],
  ['削除の後に送り直していない', /要対応：削除済み（送り直していない）/, 'medical_data_not_sent'],
  ['削除できていない', /要対応：削除(できず|が届かなかった|を送れなかった|の状態を読めない)/, null],
]

/** 「会計連携の要対応：N件（内訳）」を読む。 */
function read(text: string): { total: number; parts: [string, number][] } {
  const m = /^会計連携の要対応：(\d+)件(?:（(.+)）)?$/.exec(text)
  expect(m, `見出しの文の形が違う：${text}`).not.toBeNull()
  const parts = (m?.[2] ?? '')
    .split('・')
    .filter((p) => p !== '')
    .map((p): [string, number] => {
      const q = /^(.+) (\d+)$/.exec(p)
      expect(q, `内訳の形が違う：${p}`).not.toBeNull()
      return [q?.[1] ?? '', Number(q?.[2])]
    })
  return { total: Number(m?.[1]), parts }
}

/** 来院と中途データの状態・削除・会計待ちの印・送った後に変わった印の、組み合わせのすべて（サーバーが返しうる形だけ）。 */
function everyCombination(): { name: string; r: Row }[] {
  const visits: [string, Raw][] = [
    ...['accepted', 'accepted_with_warning', 'partial', 'rejected', 'unknown', 'conflict', 'sending'].map((s): [string, Raw] => [`来院 ${s}`, visit({ status: s })]),
    ['来院 未送信', visit({ status: 'not_submitted', linked: false })],
    ['来院 前回届かなかった', visit({ status: 'not_submitted', linked: false, previousAttemptNotDelivered: true })],
    ['来院 結び付け済み', linked()],
    ['来院 未結び付け', linked({ linked: false })],
    ['来院 余分な受付ができた', linked({ status: 'unknown', unknownCause: 'encounter_already_linked' })],
  ]
  const medical: [string, Raw][] = [
    ['中途 未送信', md('not_submitted')],
    ['中途 前回届かなかった', md('not_submitted', { previousAttemptNotDelivered: true })],
    ...['rejected', 'unknown', 'conflict', 'sending'].map((s): [string, Raw] => [`中途 ${s}`, md(s)]),
  ]
  // 削除を送れるのは、レセコンに中身がある送信だけ
  const deletions: [string, Raw][] = [
    ['', {}],
    ['・削除済み（送り直しが要る）', { deletion: 'deleted', resendRequired: true }],
    ['・削除済み（送り直しなし）', { deletion: 'deleted', resendRequired: false }],
    ...['deleting', 'rejected', 'unknown', 'still_present', 'not_delivered'].map((d): [string, Raw] => [`・削除 ${d}`, { deletion: d }]),
  ]
  for (const s of ['accepted', 'accepted_with_warning', 'partial']) {
    for (const [d, deletion] of deletions) {
      for (const mark of s === 'partial' ? ['not_tried'] : ['marked', 'failed']) medical.push([`中途 ${s}・印 ${mark}${d}`, md(s, { awaitingBillingMark: mark, ...deletion })])
    }
  }
  return visits.flatMap(([v, visitRaw]) =>
    medical.flatMap(([m, medicalData]) =>
      ([['', {}], ['・送った後に変わった', changed]] as const).map(([c, change]) => ({ name: `${v}／${m}${c}`, r: row({ ...visitRaw, medicalData, ...change }) })),
    ),
  )
}

describe('#1310 受入条件1：どの状態の組み合わせでも、列・「会計連携の要対応だけ」の絞り込み・内訳が食い違わない', () => {
  it('1行ずつ：要対応の行は内訳のちょうど1つに数えられ、その言葉の文字が列に出ていて、「そのほか」に入らない', () => {
    const wrong: string[] = []
    const all = everyCombination()
    for (const { name, r } of all) {
      const cell = billingCell(r)
      const got = read(summary(r))
      if (!matchesBillingFilter(r, 'attention')) {
        if (got.total !== 0 || got.parts.length !== 0) wrong.push(`${name}：要対応でないのに ${summary(r)}`)
        continue
      }
      const [part, count] = got.parts[0] ?? ['', 0]
      const word = words.find(([w]) => w === part)
      if (got.total !== 1 || got.parts.length !== 1 || count !== 1) wrong.push(`${name}：1行なのに ${summary(r)}`)
      else if (word === undefined) wrong.push(`${name}：内訳の言葉「${part}」が画面の設計の表にないか、起きない想定の「そのほか」`)
      else if (!word[1].test(cell.text)) wrong.push(`${name}：内訳は「${part}」だが、列は「${cell.text}」`)
      else if (word[2] !== null && !matchesBillingFilter(r, word[2])) wrong.push(`${name}：内訳は「${part}」だが、その絞り込みに出ない`)
    }
    expect(all.length).toBeGreaterThan(900)
    // 組み合わせの中に、内訳のどの言葉も1回は出ている（出ない言葉があると、その言葉を確かめたことにならない）
    const seen = new Set(all.flatMap(({ r }) => read(summary(r)).parts.map(([p]) => p)))
    expect(wrong.slice(0, 10), `食い違い ${wrong.length}件（先の10件）`).toEqual([])
    expect(words.map(([w]) => w).filter((w) => !seen.has(w))).toEqual([])
  })

  it('全部の行を1つの日に並べても、N・内訳の合計・「会計連携の要対応だけ」の絞り込みの行数が同じで、内訳は決めた順に並び、「そのほか」が出ない', () => {
    const rows = everyCombination().map((c) => c.r)
    const got = read(summary(...rows))
    expect(got.total).toBe(rows.filter((r) => matchesBillingFilter(r, 'attention')).length)
    expect(got.parts.reduce((n, [, c]) => n + c, 0)).toBe(got.total)
    expect(got.parts.map(([p]) => p)).toEqual(words.map(([w]) => w))
  })

  it('【回帰】取消の受付は、会計連携がどの状態でも数えない', () => {
    for (const { name, r } of everyCombination()) expect(attentionSummary([{ ...r, status: 'cancelled' as const }]), name).toBe('会計連携の要対応：0件')
  })
})

// ---- ここから、画面（受付一覧）で確かめる ----

const doctor = { staffId: 'd-1310', displayName: '試験 一郎' }

function item(i: number, name: string, nameKana: string, over: Raw = {}): Raw {
  return {
    encounterId: `e1310-${i}`,
    status: 'awaiting_billing',
    patientId: `p1310-${i}`,
    patientNumber: String(131000 + i),
    name,
    nameKana,
    birthDate: `19${50 + i}-0${(i % 9) + 1}-15`,
    age: 76 - i,
    sex: i % 2 === 0 ? 'female' : 'male',
    hasSameKana: false,
    hasActiveIdentityLink: false,
    acceptedAt: `2026-12-27T00:${String(i).padStart(2, '0')}:00Z`,
    department: { id: 'dep-1', code: '01', name: '内科' },
    attendingPhysician: doctor,
    visitKind: 'return',
    billing: visit(),
    recordsAllVoided: false,
    appointmentId: null,
    labDueCount: 0,
    eligibility: 'verified',
    insuranceSelected: true,
    ...over,
  }
}

function serve(items: Raw[]) {
  const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      if (url === '/api/encounters' && (init?.method ?? 'GET') === 'GET') return json({ serviceDate: '2026-12-27', serverNow: '2026-12-27T01:42:00Z', items })
      return new Response('', { status: 404 })
    }),
  )
}

const table = () => screen.getByRole('table', { name: /本日の受付/ })
const headers = () => within(table()).getAllByRole('columnheader').map((h) => h.textContent ?? '')
const bodyRows = () => within(table()).getAllByRole('row').slice(1)
/** 列の名前から、行のますを引く。 */
function cellOf(r: HTMLElement, header: string): HTMLElement {
  const index = headers().indexOf(header)
  expect(index, `列「${header}」がない（${headers().join('・')}）`).toBeGreaterThanOrEqual(0)
  return within(r).getAllByRole('cell')[index] as HTMLElement
}

async function openReception(items: Raw[]) {
  serve(items)
  const session: Session = { userId: 'dev-x', displayName: '試験 職員', roles: ['clerk'], permissions: ['patient.basic.read', 'patient.register', 'appointment.manage', 'appointment.manage.view', 'billing.operate.view'], idleTimeoutSeconds: 600, environment: null }
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  await screen.findByText(/時点の内容/)
  await act(async () => {})
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

/** 画面の設計4節の「確かめる状態」：来院と中途データのそれぞれで4つの状態を1行ずつ、2つの状態を持つ行、削除済みの行、要対応でない行、取消の行。 */
function mixedDay(): Raw[] {
  const billings: [Raw, Raw?][] = [
    [visit({ status: 'partial' })],
    [visit({ medicalData: md('partial') })],
    [visit({ status: 'accepted_with_warning' })],
    [visit({ medicalData: md('accepted_with_warning') })],
    [linked({ medicalData: md('accepted', { awaitingBillingMark: 'failed' }) })],
    [visit({ status: 'not_submitted', linked: false, previousAttemptNotDelivered: true }), { status: 'examination_finished' }],
    [visit({ medicalData: md('not_submitted', { previousAttemptNotDelivered: true }) })],
    [visit({ status: 'unknown', medicalData: md('partial') })],
    [linked({ medicalData: md('partial', { deletion: 'deleted', resendRequired: true }) })],
    [linked({ medicalData: md('accepted_with_warning', { deletion: 'deleted', resendRequired: false }) })],
    [visit({ medicalData: md('accepted') })],
    [visit({ status: 'partial' }), { status: 'cancelled' }],
  ]
  return billings.map(([billing, over], i) => item(i + 1, `試験　患者${i + 1}`, `シケン　カンジャ${'アイウエオカキクケコサシ'[i]}`, { billing, ...over }))
}

describe('#1310 受入条件1（画面）：見出しの内訳・列・「会計連携で絞る」が同じ数になる', () => {
  it('見出しの文の全体と、一部だけ登録・警告つき受理・要対応だけの絞り込みの行が合う（2つの状態を持つ行は、内訳では1回、絞り込みには出る）', async () => {
    await openReception(mixedDay())
    const heading = screen.getByText(/^会計連携の要対応：/)
    expect(heading.textContent).toBe('会計連携の要対応：9件（不明 1・一部だけ登録 2・前回届かなかった 2・会計待ちが付いていない 1・警告つき受理 2・削除の後に送り直していない 1）')

    // 列の注意の印の行の数＝N
    expect(bodyRows().filter((r) => cellOf(r, '会計連携').querySelector('[data-mark="caution"]') !== null)).toHaveLength(9)

    const filterTo = async (value: BillingFilter, count: number) => {
      fireEvent.change(screen.getByLabelText('会計連携で絞る'), { target: { value } })
      await waitFor(() => expect(bodyRows()).toHaveLength(count))
      return bodyRows().map((r) => cellOf(r, '会計連携').textContent ?? '')
    }
    // 一部だけ登録：内訳の2件に、内訳では「不明」に数えた行を足した3件。取消・削除済みの行は出ない
    for (const text of await filterTo('partial', 3)) expect(text).toContain('一部だけ登録')
    for (const text of await filterTo('accepted_with_warning', 2)) expect(text).toContain('警告つき受理')
    await filterTo('attention', 9)
    // 見出しは、絞り込みにかかわらずその日の全受付で数える
    expect(heading.textContent).toContain('会計連携の要対応：9件')
  })
})

describe('#1310 画面の設計（D 案）1節（受入条件2・3）：列の並びと、患者を見分ける列', () => {
  it('列は「受付・待ち」「患者ID」「氏名」「カナ」「生年月日・性別」「会計連携」「診療科」「担当医」「来院」「状態」の10列で、この順', async () => {
    await openReception([item(1, '架空　春子', 'カクウ　ハルコ')])
    expect(headers()).toEqual(['受付・待ち', '患者ID', '氏名', 'カナ', '生年月日・性別', '会計連携', '診療科', '担当医', '来院', '状態'])
  })

  it('HZ-001・HZ-010：同じ読みの2人の行に、その人の氏名と取り違えの印（この順で1つのます）・カナ・生年月日・年齢・性別が全部入り、別の患者の値が混ざらない。見出しの下の値もずれない。「選択中」は選んだ行の患者ID のますにだけ出る', async () => {
    const people = [
      { name: '架空川原　美知恵莉子', kana: 'カクウガワ　ジュンイチロウ', over: { hasSameKana: true, hasActiveIdentityLink: true, billing: visit({ status: 'partial' }) }, marks: ['同じ読みの患者あり', '同一人物の疑い'], billing: '要対応：一部だけ登録' },
      { name: '架空河原　美知恵莉子', kana: 'カクウガワ　ジュンイチロウ', over: { hasSameKana: true, billing: linked() }, marks: ['同じ読みの患者あり'], billing: '結び付け済み／中途データ：未送信' },
      { name: '試験　太郎', kana: 'シケン　タロウ', over: { status: 'cancelled' }, marks: [], billing: '―' },
    ]
    await openReception(people.map((p, i) => item(i + 1, p.name, p.kana, p.over)))
    const rows = bodyRows()
    expect(rows).toHaveLength(people.length)
    // 開いたときは、画面の側から行を選ばない（#1363 で変えた。前は先頭の行が選ばれていた）。職員が先頭の行を選んでから確かめる
    expect(within(table()).queryAllByText('選択中')).toHaveLength(0)
    fireEvent.click(rows[0] as HTMLElement)
    expect(within(table()).getAllByText('選択中')).toHaveLength(1)
    people.forEach((p, i) => {
      const r = rows[i] as HTMLElement
      const person = cellOf(r, '氏名')
      expect(person.textContent, `行 ${i + 1}`).toBe([p.name, ...p.marks].join(''))
      expect(cellOf(r, 'カナ').textContent, `行 ${i + 1}`).toBe(p.kana)
      expect(Array.from(person.querySelectorAll('[data-mark="identity"]')).map((m) => m.textContent)).toEqual(p.marks)
      // 選んだ先頭の行だけが選ばれている
      expect(r.getAttribute('aria-selected')).toBe(i === 0 ? 'true' : 'false')
      expect(cellOf(r, '患者ID').textContent).toBe(`${String(131001 + i).padStart(7, '0')}${i === 0 ? '選択中' : ''}`)
      // 1段目に生年月日、2段目に年齢と性別（段が分かれて見えることは通し試験で測る）
      const birth = cellOf(r, '生年月日・性別')
      const lines = [`19${51 + i}/0${i + 2}/15`, `満${75 - i}歳・${i % 2 === 0 ? '男' : '女'}`]
      expect(birth.textContent, `行 ${i + 1}`).toBe(lines.join(''))
      for (const line of lines) expect(within(birth).getByText(line), `行 ${i + 1}`).toBeTruthy()
      expect(cellOf(r, '会計連携').textContent).toBe(p.billing)
    })
  })
})
