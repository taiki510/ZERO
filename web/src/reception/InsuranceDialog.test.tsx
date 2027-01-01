// 受付の保険の対話（docs/specs/reception-insurance.md 6.4節。#530）を、偽のAPIで確かめる。
// HZ-145：選んだ後に保険が取り消された・直された（古い版になった）とき、画面で外して選び直せること（#657 のレビューの必須）。
// 架空の患者・保険番号だけを使う。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { EncounterRow } from './api'
import { InsuranceDialog } from './InsuranceDialog'
import { Button } from '../ui'

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const row = {
  encounterId: 'e-1',
  status: 'accepted',
  patientId: 'p-1',
  patientNumber: '12340',
  name: '架空　太郎',
  nameKana: 'カクウ　タロウ',
  birthDate: '1980-01-01',
  age: 46,
  sex: 'male',
  hasSameKana: false,
  hasActiveIdentityLink: false,
  acceptedAt: '2026-12-04T00:02:00Z',
  department: { id: 'dep-1', code: '01', name: '内科' },
  attendingPhysician: { staffId: 'd-1', displayName: '架空 一郎' },
  visitKind: 'return',
  billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null },
  recordsAllVoided: false,
  appointmentId: null,
  labDueCount: 0,
  eligibility: 'none',
  insuranceSelected: true,
} as unknown as EncounterRow

const member = (position: number, kind: string, insuranceId: string, versionId: string, over: Record<string, unknown> = {}) => ({
  position,
  kind,
  insuranceId,
  insuranceVersionId: versionId,
  validity: 'within',
  isCurrentVersion: true,
  insuranceRetracted: false,
  ...over,
})

// 主保険 M（今の版）、公費 P1（選んだ後に取り消された）、公費 P2（選んだ後に直され、今は版 p2-v2）。
const encounter = {
  encounterId: 'e-1',
  patientId: 'p-1',
  serviceDate: '2026-12-04',
  insuranceSelection: {
    selectionId: 'sel-1',
    eligibility: 'none',
    members: [
      member(0, 'medical', 'm', 'm-v1'),
      member(1, 'public_expense', 'p1', 'p1-v1', { insuranceRetracted: true }),
      member(2, 'public_expense', 'p2', 'p2-v1', { isCurrentVersion: false }),
    ],
  },
  eligibilityChecks: [],
  eligibility: 'none',
}

// 保険の版の中身（#90 の 5.6節の形。番号はすべて架空）。
const medicalV = (versionId: string, over: Record<string, unknown> = {}) => ({
  versionId,
  status: 'active',
  insurerNumber: '06139998',
  insuredSymbol: 'カクウ１',
  insuredNumber: '1001',
  insuredBranch: '00',
  insuredRelationship: 'insured',
  payerNumber: null,
  recipientNumber: null,
  validFrom: null,
  validTo: null,
  ...over,
})
const publicV = (versionId: string, over: Record<string, unknown> = {}) => ({
  versionId,
  status: 'active',
  insurerNumber: null,
  insuredSymbol: null,
  insuredNumber: null,
  insuredBranch: null,
  insuredRelationship: null,
  payerNumber: '54139990',
  recipientNumber: '1234566',
  validFrom: null,
  validTo: null,
  ...over,
})
const item = (insuranceId: string, kind: string, versions: Record<string, unknown>[]) => ({ insuranceId, kind, currentVersion: versions[0], lastVerification: null, history: { versions, verifications: [] } })

// include=history の応答：P1 は取り消された（今の版は取り消しの版。中身は前の版の写し）、P2 は直された（受給者番号 1234566 → 1234574）。
const candidates = {
  patientId: 'p-1',
  insurances: [
    item('m', 'medical', [medicalV('m-v1')]),
    item('p1', 'public_expense', [publicV('p1-v2', { status: 'retracted', payerNumber: '21139993', recipientNumber: '7654321' }), publicV('p1-v1', { payerNumber: '21139993', recipientNumber: '7654321' })]),
    item('p2', 'public_expense', [publicV('p2-v2', { recipientNumber: '1234574' }), publicV('p2-v1')]),
  ],
}

type Post = { url: string; body: Record<string, unknown> }

type Reply = () => Response

function fakeServer(posts$: Reply[], options: { encounter?: unknown; candidates?: unknown } = {}) {
  const posts: Post[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if ((init?.method ?? 'GET') === 'POST') {
        posts.push({ url, body: JSON.parse(String(init?.body)) as Record<string, unknown> })
        const next = posts$.shift()
        return next ? next() : json({}, 500)
      }
      if (url === '/api/encounters/e-1') return json(options.encounter ?? encounter)
      if (url === '/api/patients/p-1/insurances?include=history') return json(options.candidates ?? candidates)
      return new Response('', { status: 404 })
    }),
  )
  return posts
}

/** 通信の失敗（fetch が投げる）。 */
const networkDown: Reply = () => {
  throw new TypeError('Failed to fetch')
}

const selectionOk = () => json({ selectionId: 'sel-2', eligibility: 'none', members: [member(0, 'medical', 'm', 'm-v1')] }, 201)
const retracted = () => json({ type: 'urn:zero:problem:insurance-retracted', title: 'x', status: 409 }, 409)

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('受付の保険の対話：選んだ後に保険が取り消された・直されたとき（HZ-145、reception-insurance.md 6.4節）', () => {
  it('HZ-145：取り消された公費と古い版の公費は選ぶ欄に入れず、外したことを知らせる。そのまま送ると古い版を送らない', async () => {
    const posts = fakeServer([selectionOk])
    render(<InsuranceDialog row={row} onClose={() => undefined} />)

    expect(await screen.findByText(/要確認：この保険は取り消されました/)).toBeTruthy()
    expect(screen.getByText(/要確認：選んだ後に保険が直されました/)).toBeTruthy()
    expect(screen.getByText(/取り消された保険・選んだ後に直された保険（2 件）は、選ぶ欄に入れていません/)).toBeTruthy()
    // 主保険は今の版なので選んだまま。直された公費の今の版は、黙って選んだことにしない。
    expect((within(screen.getByRole('group', { name: /主保険（1つまで）/ })).getByRole('radio', { name: /保険者番号 06139998/ }) as HTMLInputElement).checked).toBe(true)
    expect((screen.getByRole('checkbox', { name: /負担者番号 54139990/ }) as HTMLInputElement).checked).toBe(false)

    fireEvent.click(screen.getByRole('button', { name: 'この保険で受け付ける' }))
    await screen.findByText('保険を選びました。')
    expect(posts).toHaveLength(1)
    expect(posts[0].body.medical).toBe('m-v1')
    expect(posts[0].body.publicExpenses).toEqual([])
    expect(posts[0].body.expectedSelectionId).toBe('sel-1')
  })

  it('HZ-145：直された公費の今の版を選び直すと、今の版だけを送る（同じ件の古い版を一緒に送らない）', async () => {
    const posts = fakeServer([selectionOk])
    render(<InsuranceDialog row={row} onClose={() => undefined} />)

    fireEvent.click(await screen.findByRole('checkbox', { name: /負担者番号 54139990/ }))
    fireEvent.click(screen.getByRole('button', { name: 'この保険で受け付ける' }))
    await screen.findByText('保険を選びました。')
    expect(posts[0].body.publicExpenses).toEqual(['p2-v2'])
  })

  it('HZ-145：409（取り消された保険が含まれる）の後に読み直しても、取り消された版を戻さず、次の送信は通る', async () => {
    const posts = fakeServer([retracted, selectionOk])
    render(<InsuranceDialog row={row} onClose={() => undefined} />)

    fireEvent.click(await screen.findByRole('button', { name: 'この保険で受け付ける' }))
    await screen.findByText(/取り消された保険が含まれています。読み直しました。/)
    await waitFor(() => expect((screen.getByRole('button', { name: 'この保険で受け付ける' }) as HTMLButtonElement).disabled).toBe(false))
    fireEvent.click(screen.getByRole('button', { name: 'この保険で受け付ける' }))
    await screen.findByText('保険を選びました。')
    expect(posts).toHaveLength(2)
    for (const p of posts) {
      expect(p.body.publicExpenses).not.toContain('p1-v1')
      expect(p.body.publicExpenses).not.toContain('p2-v1')
    }
  })
})

// ---- #657 の画面の確認（ux-designer）の必須 M1〜M5 ----

const checkOk = () =>
  json(
    {
      checkId: 'c-1',
      outcome: 'verified',
      method: 'online_qualification',
      insuranceId: 'm',
      targetKind: 'medical',
      checkedAt: '2026-12-04T00:10:00Z',
      checkedBy: { staffId: 's-1', displayName: '架空 事務一' },
      insuranceVerificationRecorded: true,
      insuranceValidity: 'within',
      eligibility: 'verified',
    },
    201,
  )

/** 今の選択のない受付（選ぶ前）。 */
const freshEncounter = { ...encounter, insuranceSelection: null }

async function fillCheck() {
  fireEvent.click(await screen.findByRole('radio', { name: '確認できた' }))
  fireEvent.click(screen.getByRole('radio', { name: '電子資格確認' }))
  fireEvent.click(within(screen.getByRole('group', { name: 'どの保険について' })).getByRole('radio', { name: /保険者番号 06139998/ }))
}

describe('M1：対話に対象の患者を見分ける行を出す（UI-3-7、HZ-143）', () => {
  it('M1：見出しの下に患者ID・氏名（カナ）・生年月日（満年齢）・性別と、同じ読みの患者ありの印を出す', async () => {
    fakeServer([], { encounter: freshEncounter })
    render(<InsuranceDialog row={{ ...row, hasSameKana: true }} onClose={() => undefined} />)
    const dialog = await screen.findByRole('dialog', { name: '保険と資格確認' })
    const identity = dialog.querySelector('[data-part="dialog-patient"]')
    expect(identity?.textContent).toContain('0012340')
    expect(identity?.textContent).toContain('架空　太郎（カクウ　タロウ）')
    expect(identity?.textContent).toContain('1980/01/01（満46歳）')
    expect(identity?.textContent).toContain('男')
    expect(identity?.textContent).toContain('同じ読みの患者あり')
  })

  it('#1596 VD-5-7・VD-5-11：対象の患者は共通の患者の枠（DialogPatient）に出し、取り違えの印は1つずつ共通の印（identity）にする', async () => {
    fakeServer([], { encounter: freshEncounter })
    render(<InsuranceDialog row={{ ...row, hasSameKana: true, hasActiveIdentityLink: true }} onClose={() => undefined} />)
    const dialog = await screen.findByRole('dialog', { name: '保険と資格確認' })
    const patient = dialog.querySelector('[data-part="dialog-patient"]')
    expect(patient?.textContent).toMatch(/^対象の患者架空　太郎（カクウ　タロウ）患者ID 0012340/)
    expect([...(patient?.querySelectorAll('[data-mark="identity"]') ?? [])].map((m) => m.textContent)).toEqual(['同じ読みの患者あり', '同一人物の疑い'])
  })

  it('M1：同じ氏名・同じ受付時刻の別の患者は、対話の中の患者IDと生年月日で見分けられる', async () => {
    fakeServer([], { encounter: freshEncounter })
    const other = { ...row, patientNumber: '12358', birthDate: '1975-05-05', age: 51 } as EncounterRow
    const first = render(<InsuranceDialog row={row} onClose={() => undefined} />)
    const a = (await first.findByRole('dialog')).querySelector('[data-part="dialog-patient"]')?.textContent
    first.unmount()
    const second = render(<InsuranceDialog row={other} onClose={() => undefined} />)
    const b = (await second.findByRole('dialog')).querySelector('[data-part="dialog-patient"]')?.textContent
    expect(a).not.toBe(b)
    expect(b).toContain('0012358')
    expect(b).toContain('1975/05/05（満51歳）')
  })

  it('#773：患者の行・受付の行・状態の行は、スクロールする中身の枠の外に留め、記録の操作は枠の中に置く', async () => {
    fakeServer([], { encounter: freshEncounter })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    const dialog = await screen.findByRole('dialog', { name: '保険と資格確認' })
    const record = await screen.findByRole('button', { name: '資格確認を記録する' })
    const frame = dialog.querySelector('[aria-label="保険の選択と資格確認"]')
    expect(frame).not.toBeNull()
    expect(frame?.getAttribute('tabindex')).toBe('0')
    expect(frame?.getAttribute('aria-label')).toBe('保険の選択と資格確認')
    expect(frame?.contains(record)).toBe(true)
    expect(frame?.contains(screen.getByRole('button', { name: 'この保険で受け付ける' }))).toBe(true)
    expect(frame?.contains(dialog.querySelector('[data-part="dialog-patient"]'))).toBe(false)
    expect(frame?.contains(screen.getByText(/本日 .* 受付/))).toBe(false)
    expect(frame?.contains(screen.getByText(/診療日 2026\/12\/04/))).toBe(false)
    expect(frame?.contains(screen.getByRole('button', { name: '閉じる' }))).toBe(false)
  })

  it('#773：読み込み中は中身の枠を出さず、患者の行は出す', async () => {
    vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(() => undefined)))
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    const dialog = await screen.findByRole('dialog', { name: '保険と資格確認' })
    expect(screen.getByText('読み込んでいます…')).toBeTruthy()
    expect(dialog.querySelector('[aria-label="保険の選択と資格確認"]')).toBeNull()
    expect(dialog.querySelector('[data-part="dialog-patient"]')).not.toBeNull()
  })
})

describe('M2：保険を番号・記号・期間まで出して見分ける（NFR-027、HZ-145）', () => {
  it('M2：同じ保険者番号の主保険2件は、記号・番号・本人／家族・期間で別の名前になる', async () => {
    const two = {
      patientId: 'p-1',
      insurances: [
        item('m1', 'medical', [medicalV('m1-v1', { validFrom: '2026-04-01', validTo: '2026-11-30' })]),
        item('m2', 'medical', [medicalV('m2-v1', { insuredSymbol: 'カクウ２', insuredNumber: '2002', insuredBranch: '01', insuredRelationship: 'dependent' })]),
      ],
    }
    fakeServer([], { encounter: freshEncounter, candidates: two })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    const group = await screen.findByRole('group', { name: /主保険（1つまで）/ })
    const names = within(group)
      .getAllByRole('radio')
      .map((r) => r.closest('label')?.textContent ?? '')
      .filter((t) => t.includes('保険者番号'))
    expect(names).toHaveLength(2)
    expect(names[0]).not.toBe(names[1])
    expect(names[0]).toContain('主保険 保険者番号 06139998・記号 カクウ１・番号 1001・枝番 00・本人・期間 2026/04/01〜2026/11/30')
    expect(names[0]).toContain('期間外（終了日の後）')
    expect(names[1]).toContain('主保険 保険者番号 06139998・記号 カクウ２・番号 2002・枝番 01・家族・期間の記録なし')
    // 「どの保険について」も同じ名前で見分けられる。
    const targets = within(screen.getByRole('group', { name: 'どの保険について' })).getAllByRole('radio').map((r) => r.closest('label')?.textContent ?? '')
    expect(targets.filter((t) => t.includes('記号 カクウ１'))).toHaveLength(1)
    expect(targets.filter((t) => t.includes('記号 カクウ２'))).toHaveLength(1)
  })

  it('M2・HZ-145：今の選択は選んだときの版の番号で出し、直された件は今の内容を並べ、取り消された件も番号を出す', async () => {
    fakeServer([])
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    const current = await screen.findByRole('region', { name: '今の選択' })
    const items = within(current).getAllByRole('listitem').map((li) => li.textContent ?? '')
    // 取り消された P1：主保険か公費かと番号が分かる（推奨5）。
    expect(items[1]).toContain('公費 負担者番号 21139993・受給者番号 7654321')
    expect(items[1]).toContain('要確認：この保険は取り消されました')
    // 直された P2：選んだ版（1234566）と今の版（1234574）を見比べられる。
    expect(items[2]).toMatch(/^公費 負担者番号 54139990・受給者番号 1234566/)
    expect(items[2]).toContain('今の内容は「公費 負担者番号 54139990・受給者番号 1234574・期間の記録なし」です')
    // 選ぶ欄の候補は今の版。
    expect(screen.getByRole('checkbox', { name: /受給者番号 1234574/ })).toBeTruthy()
    expect(screen.queryByRole('checkbox', { name: /受給者番号 1234566/ })).toBeNull()
  })

  it('M2・推奨5：資格確認の記録の行は保険の番号で出し、取り消された保険はそうと書く', async () => {
    const withChecks = {
      ...encounter,
      eligibilityChecks: [
        { checkId: 'c-9', outcome: 'verified', method: 'recipient_certificate', insuranceId: 'p1', targetKind: 'public_expense', checkedAt: '2026-12-04T00:05:00Z', checkedBy: { staffId: 's-1', displayName: '架空 事務一' }, insuranceVerificationRecorded: true },
      ],
    }
    fakeServer([], { encounter: withChecks })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    const records = await screen.findByRole('region', { name: '資格確認の記録' })
    const text = within(records).getByRole('listitem').textContent ?? ''
    expect(text).toContain('受給者証の提示　公費 負担者番号 21139993・受給者番号 7654321')
    expect(text).toContain('（取り消された保険）')
  })
})

describe('M3：何も選ばずに「保険を選びました」と出さない（UI-4-7）', () => {
  it('M3：保険のない患者では［この保険で受け付ける］を押せず、何が要るかを書き、何も送らない', async () => {
    const posts = fakeServer([], { encounter: freshEncounter, candidates: { patientId: 'p-1', insurances: [] } })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    const button = (await screen.findByRole('button', { name: 'この保険で受け付ける' })) as HTMLButtonElement
    expect(button.disabled).toBe(true)
    expect(screen.getByText(/主保険か公費を1つ以上選ぶと押せます/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: '保険の選択を外す' })).toBeNull()
    fireEvent.click(button)
    expect(posts).toHaveLength(0)
    expect(screen.queryByText('保険を選びました。')).toBeNull()
  })

  it('M3：選択がある受付で選ぶ欄を空にすると押せず、外すのは［保険の選択を外す］で、知らせも「外しました」になる', async () => {
    const posts = fakeServer([() => json({ selectionId: 'sel-2', eligibility: 'none', members: [] }, 201)])
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    fireEvent.click(await screen.findByRole('radio', { name: '選ばない' }))
    expect((screen.getByRole('button', { name: 'この保険で受け付ける' }) as HTMLButtonElement).disabled).toBe(true)
    expect(screen.getByText(/今の選択を外すときは［保険の選択を外す］を押してください/)).toBeTruthy()

    fireEvent.click(screen.getByRole('button', { name: '保険の選択を外す' }))
    await screen.findByText('保険の選択を外しました。この受付は「保険なし」になります。')
    expect(screen.queryByText('保険を選びました。')).toBeNull()
    expect(posts).toHaveLength(1)
    expect(posts[0].body.medical).toBeNull()
    expect(posts[0].body.publicExpenses).toEqual([])
    expect(posts[0].body.expectedSelectionId).toBe('sel-1')
  })
})

// #996 の実装前の受入テスト（prescription-slips.md 17.6「「保険なし」を選べるようにする」。臨床安全の R8）。画面がまだないので落ちる。
describe('#996：「まだ選んでいない」と「保険なし」を見分け、保険なしで受け付けられる（17.6）', () => {
  const NOT_YET = '保険はまだ選ばれていません。'
  const NONE = '保険なし（この受付では保険を使いません）'
  const current = () => screen.getByRole('region', { name: '今の選択' })

  it('#996：一度も選んでいない受付は「まだ選ばれていません」で、［保険なしで受け付ける］は空の組を1回だけ送り、読み直した後は「保険なし」と出る', async () => {
    const options: { encounter?: unknown } = { encounter: freshEncounter }
    const posts = fakeServer([() => json({ selectionId: 'sel-2', eligibility: 'none', members: [] }, 201)], options)
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    await screen.findByText(NOT_YET)
    expect(screen.queryByText(NONE)).toBeNull()

    options.encounter = { ...encounter, insuranceSelection: { selectionId: 'sel-2', eligibility: 'none', members: [] } }
    const button = within(current()).getByRole('button', { name: '保険なしで受け付ける' })
    fireEvent.click(button)
    fireEvent.click(button)
    await screen.findByText(NONE)
    expect(screen.queryByText(NOT_YET)).toBeNull()
    expect(posts).toHaveLength(1)
    expect(posts[0].url).toBe('/api/encounters/e-1/insurance-selections')
    expect(posts[0].body).toMatchObject({ patientId: 'p-1', medical: null, publicExpenses: [], expectedSelectionId: null })
  })

  it('#996：空の組を選んだ受付は「保険なし」と出し、未選択と見分ける', async () => {
    fakeServer([], { encounter: { ...encounter, insuranceSelection: { selectionId: 'sel-2', eligibility: 'none', members: [] } } })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    await screen.findByText(NONE)
    expect(screen.queryByText(NOT_YET)).toBeNull()
  })

  it('#996：主保険を選んでいる間は［保険なしで受け付ける］を押せず、何も送らない', async () => {
    const posts = fakeServer([], { encounter: freshEncounter })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    const button = () => within(current()).getByRole('button', { name: '保険なしで受け付ける' }) as HTMLButtonElement
    await screen.findByText(NOT_YET)
    expect(button().disabled).toBe(false)
    fireEvent.click(within(screen.getByRole('region', { name: '保険を選ぶ' })).getByRole('radio', { name: /保険者番号 06139998/ }))
    expect(button().disabled).toBe(true)
    fireEvent.click(button())
    expect(posts).toHaveLength(0)
  })
})

describe('#996：処方箋の画面から開いた窓で、開いた後に今日の受付が取消された・日付が変わった（17.6・17.13。HZ-561）', () => {
  /** 理由を付けない候補の読みを 403 で断る API。候補の読みの URL を返す。 */
  function reasonServer() {
    const reads: string[] = []
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (url === '/api/encounters/e-1') return json(freshEncounter)
        reads.push(url)
        return url.includes('accessReason=result_followup') ? json(candidates) : json({ type: 'urn:zero:problem:access-reason-required', title: 'x', status: 403 }, 403)
      }),
    )
    return reads
  }

  it('#996：理由の窓を出し、選んだ理由で候補の保険を読み直す。権限がないとは言わない', async () => {
    const reads = reasonServer()
    const ask = vi.fn(() => Promise.resolve('result_followup' as const))
    render(<InsuranceDialog row={row} pastServiceDate="2026-12-04" accessReason={null} askReason={ask} onClose={() => undefined} />)
    expect(await screen.findByRole('button', { name: 'この保険で受け付ける' })).toBeTruthy()
    expect(ask).toHaveBeenCalledTimes(1)
    expect(reads).toEqual(['/api/patients/p-1/insurances?include=history', '/api/patients/p-1/insurances?include=history&accessReason=result_followup'])
    expect(document.body.textContent).not.toContain('権限がありません')
  })

  it('#996：理由を選ばずに閉じたら保険を出さず、［読み直す］でもう一度選べる', async () => {
    reasonServer()
    const ask = vi.fn<() => Promise<'result_followup' | null>>().mockResolvedValueOnce(null).mockResolvedValue('result_followup')
    render(<InsuranceDialog row={row} pastServiceDate="2026-12-04" accessReason={null} askReason={ask} onClose={() => undefined} />)
    await screen.findByText(/^この患者を開く理由を選んでいないため、保険を出していません。/)
    expect(screen.queryByRole('button', { name: 'この保険で受け付ける' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    expect(await screen.findByRole('button', { name: 'この保険で受け付ける' })).toBeTruthy()
    expect(ask).toHaveBeenCalledTimes(2)
  })
})

describe('M4：通信の失敗・サーバーの障害の知らせを文にし、送り直しで二重にしない（UI-6-2）', () => {
  it('M4：資格確認の送信が通信の失敗になると、何ができなかったかと次にすることを書き、入力を残し、送り直しは同じ requestId', async () => {
    const posts = fakeServer([networkDown, checkOk], { encounter: freshEncounter })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    await fillCheck()
    fireEvent.click(screen.getByRole('button', { name: '資格確認を記録する' }))
    await screen.findByText(
      '資格確認を記録できたかどうか確かめられませんでした。入力は残っています。通信を確かめて、もう一度［資格確認を記録する］を押してください（同じ内容で送り直しても、二重にはなりません）。',
    )
    expect(screen.queryByText(/^資格確認。/)).toBeNull()
    expect((screen.getByRole('radio', { name: '確認できた' }) as HTMLInputElement).checked).toBe(true)
    expect((screen.getByRole('radio', { name: '電子資格確認' }) as HTMLInputElement).checked).toBe(true)

    fireEvent.click(screen.getByRole('button', { name: '資格確認を記録する' }))
    await screen.findByText('資格確認を記録しました。')
    expect(posts).toHaveLength(2)
    expect(posts[1].body.requestId).toBe(posts[0].body.requestId)
  })

  it('M4：保険の選択がサーバーの障害（500）になると、選べたかどうか分からないと書き、送り直しは同じ requestId', async () => {
    const posts = fakeServer([() => json({ type: 'about:blank', title: 'x', status: 500 }, 500), selectionOk], { encounter: freshEncounter })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    fireEvent.click(within(await screen.findByRole('group', { name: /主保険（1つまで）/ })).getByRole('radio', { name: /保険者番号 06139998/ }))
    fireEvent.click(screen.getByRole('button', { name: 'この保険で受け付ける' }))
    await screen.findByText(/^保険を選べたかどうか確かめられませんでした。選んだ内容は残っています。通信を確かめて、もう一度［この保険で受け付ける］を押してください/)
    fireEvent.click(screen.getByRole('button', { name: 'この保険で受け付ける' }))
    await screen.findByText('保険を選びました。')
    expect(posts[1].body.requestId).toBe(posts[0].body.requestId)
  })

  it('M4：読み込みが通信の失敗になると、読み込めなかったことと［読み直す］を出し、押すと読み直す', async () => {
    let fail = true
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input)
        if (fail) throw new TypeError('Failed to fetch')
        if (url === '/api/encounters/e-1') return json(freshEncounter)
        if (url === '/api/patients/p-1/insurances?include=history') return json(candidates)
        return new Response('', { status: 404 })
      }),
    )
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    await screen.findByText(/^保険と資格確認を読み込めませんでした。通信を確かめて、［読み直す］を押してください。/)
    fail = false
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    expect(await screen.findByRole('button', { name: 'この保険で受け付ける' })).toBeTruthy()
  })
})

describe('M5：診療日を YYYY/MM/DD で出す（UI-8-7）', () => {
  it('M5：診療日は 2026/12/04 の形で、2026-12-04 の形を出さない', async () => {
    fakeServer([], { encounter: freshEncounter })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    expect(await screen.findByText(/診療日 2026\/12\/04/)).toBeTruthy()
    expect(screen.queryByText(/2026-12-04/)).toBeNull()
  })
})

describe('M6：操作の結果の知らせを、押したボタンのすぐ下に出し、見える所まで動かす（UI-6-2・6-9、UI-4-7）', () => {
  /** 知らせが、押したボタンと同じ節の中で、ボタンより後ろにあること。 */
  const expectBelowButton = (notice: HTMLElement, sectionName: string, buttonName: string) => {
    const section = screen.getByRole('region', { name: sectionName })
    expect(section.contains(notice)).toBe(true)
    const button = within(section).getByRole('button', { name: buttonName })
    expect(button.compareDocumentPosition(notice) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  }

  it('M6：資格確認の送信の失敗・完了の知らせは「資格確認を記録する」の節の、ボタンの下に出て、見える所まで動かす', async () => {
    const scrolled = vi.fn()
    const original = HTMLElement.prototype.scrollIntoView
    HTMLElement.prototype.scrollIntoView = scrolled
    try {
      fakeServer([networkDown, checkOk], { encounter: freshEncounter })
      render(<InsuranceDialog row={row} onClose={() => undefined} />)
      await fillCheck()
      fireEvent.click(screen.getByRole('button', { name: '資格確認を記録する' }))
      const failed = await screen.findByRole('alert')
      expect(failed.textContent).toContain('資格確認を記録できたかどうか確かめられませんでした')
      expectBelowButton(failed, '資格確認を記録する', '資格確認を記録する')
      expect(scrolled).toHaveBeenCalledWith({ block: 'nearest' })
      expect(scrolled.mock.contexts.at(-1)).toBe(failed.parentElement)

      fireEvent.click(screen.getByRole('button', { name: '資格確認を記録する' }))
      const done = (await screen.findByText('資格確認を記録しました。')).closest('[role="status"]') as HTMLElement
      expectBelowButton(done, '資格確認を記録する', '資格確認を記録する')
      expect(scrolled.mock.contexts.at(-1)).toBe(done.parentElement)
      // 対話の上端（見分けの行の下）には出さない。
      expect(screen.getAllByRole('status')).toHaveLength(1)
    } finally {
      HTMLElement.prototype.scrollIntoView = original
    }
  })

  it('M6：保険の選択の失敗・完了の知らせは「保険を選ぶ」の節の、［この保険で受け付ける］の下に出る', async () => {
    fakeServer([() => json({ type: 'about:blank', title: 'x', status: 500 }, 500), selectionOk], { encounter: freshEncounter })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    fireEvent.click(within(await screen.findByRole('group', { name: /主保険（1つまで）/ })).getByRole('radio', { name: /保険者番号 06139998/ }))
    fireEvent.click(screen.getByRole('button', { name: 'この保険で受け付ける' }))
    const failed = await screen.findByRole('alert')
    expectBelowButton(failed, '保険を選ぶ', 'この保険で受け付ける')

    fireEvent.click(screen.getByRole('button', { name: 'この保険で受け付ける' }))
    const done = (await screen.findByText('保険を選びました。')).closest('[role="status"]') as HTMLElement
    expectBelowButton(done, '保険を選ぶ', 'この保険で受け付ける')
    expect(screen.queryByRole('alert')).toBeNull()
  })

  it('M6：［保険の選択を外す］の知らせは「今の選択」の節に出る（外した後はボタンが消えても、知らせは残る）', async () => {
    fakeServer([() => json({ selectionId: 'sel-2', eligibility: 'none', members: [] }, 201)])
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    fireEvent.click(await screen.findByRole('button', { name: '保険の選択を外す' }))
    const done = (await screen.findByText('保険の選択を外しました。この受付は「保険なし」になります。')).closest('[role="status"]') as HTMLElement
    expect(screen.getByRole('region', { name: '今の選択' }).contains(done)).toBe(true)
    expect(screen.getByRole('region', { name: '保険を選ぶ' }).contains(done)).toBe(false)
  })
})

// #823 の画面の設計 6節（実装前の受入テスト。テスト担当）：素のボタンを共通部品に置き換えるだけで、文言・操作は変えない。
describe('#823：この窓のボタンは、すべて共通部品の通常の形（VD-5-14。主な操作・重い操作の形を置かない）', () => {
  /** この窓の、共通部品の通常の形でないボタンの名前。 */
  function notNormal(): string[] {
    const sample = render(<Button variant="normal">見本</Button>)
    const normal = (sample.container.querySelector('button') as HTMLButtonElement).className
    sample.unmount()
    return within(screen.getByRole('dialog')).getAllByRole('button').filter((b) => b.className !== normal).map((b) => b.textContent ?? '')
  }

  it('保険を選んである受付：［保険の選択を外す］［この保険で受け付ける］［資格確認を記録する］［閉じる］', async () => {
    fakeServer([])
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    for (const name of ['保険の選択を外す', 'この保険で受け付ける', '資格確認を記録する', '閉じる']) expect(await screen.findByRole('button', { name })).toBeTruthy()
    expect(notNormal()).toEqual([])
  })

  it('まだ選んでいない受付：［保険なしで受け付ける］', async () => {
    fakeServer([], { encounter: freshEncounter })
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    expect(await screen.findByRole('button', { name: '保険なしで受け付ける' })).toBeTruthy()
    expect(notNormal()).toEqual([])
  })

  it('読み込みに失敗した窓：［読み直す］', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => json({}, 500)))
    render(<InsuranceDialog row={row} onClose={() => undefined} />)
    expect(await screen.findByRole('button', { name: '読み直す' })).toBeTruthy()
    expect(notNormal()).toEqual([])
  })
})
