// 過去の記録（画面H。#424、REQ-302 の1・2・4・6、docs/specs/record-history.md）を、偽のAPIで確かめる。
// 患者を切り替えたとき前の患者の一覧が残らず、遅れて届いた前の患者の応答で入れ替わらないこと（HZ-006・007）を残す。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Workspace } from '../shell/Workspace'
import { HistoryScreen } from './HistoryScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const other = { staffId: 'd-2', displayName: '架空 二郎' }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male' }
const hanako = { patientId: 'p-2', patientNumber: '12357', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1975-05-05', sex: 'male' } // 同じ読みの別の患者

const detail = (p: typeof taro) => ({
  ...p,
  age: 46,
  hasSameKana: true,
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

const finalized = (patientId: string, recordId: string, text: string, clinicalAt: string) => ({
  patientId,
  recordId,
  versionId: `ver-${recordId}`,
  versionNumber: 1,
  encounterId: `enc-${recordId}`,
  recordType: 'physician_soap',
  profession: 'physician',
  status: 'finalized',
  author: doctor,
  clinicalAt,
  finalizedAt: clinicalAt,
  finalizedBy: doctor,
  subjective: text,
  objective: '',
  assessment: '',
  plan: '',
})

const draft = (patientId: string, recordId: string, text: string) => ({
  ...finalized(patientId, recordId, text, '2026-12-05T01:00:00Z'),
  versionId: null,
  status: 'draft',
  finalizedAt: null,
  finalizedBy: null,
})

type Call = { url: string }

const permissions = ['patient.basic.read', 'appointment.manage.view', 'record.history.read', 'record.history.read.view']
const session = (roles: string[], perms: string[] = permissions): Session => ({ userId: 'u', displayName: '架空 一郎', roles, permissions: perms, idleTimeoutSeconds: 600, environment: null })

function fakeServer(history: (patientId: string, url: string) => Response | Promise<Response>) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      calls.push({ url })
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
      const h = /^\/api\/record-history\/([^/?]+)(\?.*)?$/.exec(url)
      if (h) return history(h[1], url)
      const m = /^\/api\/patients\/([^/?]+)(\?.*)?$/.exec(url)
      if (m) return json(detail(m[1] === 'p-2' ? hanako : taro))
      return new Response('', { status: 404 })
    }),
  )
  return calls
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const patientDetail = (p: typeof taro) => detail(p) as unknown as PatientDetail

describe('画面H：過去の記録（REQ-302）', () => {
  it('REQ-302-1：患者を開いた画面から過去の記録を開くと、その患者の記録が、種類・書いた職員と職種・診療の日時・状態つきで並ぶ。患者IDを要求に入れる', async () => {
    const calls = fakeServer((id) =>
      json({
        patientId: id,
        truncated: false,
        otherDrafts: [{ patientId: id, recordId: 'r-9', encounterId: 'enc-9', author: other }],
        otherItems: [],
        records: [draft(id, 'r-3', '自分の下書きの訴え'), finalized(id, 'r-2', '新しい訴え', '2026-12-04T01:00:00Z'), finalized(id, 'r-1', '古い訴え', '2026-11-20T01:00:00Z')],
      }),
    )
    render(<Workspace session={session(['physician'])} patient={{ patientId: 'p-1' as never, accessReason: null }} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await screen.findByRole('heading', { level: 1, name: /基本情報：/ })
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /過去の記録/ }))
    await screen.findByRole('heading', { name: /過去の記録：架空　太郎/ })
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const items = within(list).getAllByRole('listitem')
    expect(items).toHaveLength(3)
    expect(items[0].textContent).toContain('下書き（あなたの下書き・未確定）')
    expect(items[1].textContent).toContain('確定')
    expect(items[1].textContent).toContain('2026/12/04 10:00')
    expect(items[1].textContent).toContain('書いた職員：架空 一郎（医師）')
    expect(items[1].textContent).toContain('医師の記録（SOAP）')
    expect(items[2].textContent).toContain('古い訴え')
    expect(screen.getByText(/他の職員の下書き（未確定）があります：架空 二郎/)).toBeTruthy()
    expect(calls.some((c) => c.url === '/api/record-history/p-1')).toBe(true)
    // 行に、後で写す・引用する操作が使う患者と記録・版の ID を持たせている
    const article = items[1].querySelector('article')!
    expect(article.getAttribute('data-patient-id')).toBe('p-1')
    expect(article.getAttribute('data-record-id')).toBe('r-2')
    expect(article.getAttribute('data-version-id')).toBe('ver-r-2')
    // 表示は内容を変えず、比較・判断・推奨を足さない（REQ-302 の6）
    expect(screen.queryByText(/目標|推奨|異常|基準範囲/)).toBeNull()
  })

  it('REQ-302-2：職種・種類・期間を選んで絞り込むと、その条件を付けて読み直す。始まりが終わりより後なら送らない', async () => {
    const calls = fakeServer((id) => json({ patientId: id, truncated: false, otherDrafts: [], otherItems: [], records: [] }))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    await screen.findByText('この患者の確定した記録はありません（取消した記録を除く）。')
    fireEvent.change(screen.getByLabelText('職種'), { target: { value: 'physician' } })
    fireEvent.change(screen.getByLabelText('記録の種類'), { target: { value: 'physician_soap' } })
    fireEvent.change(screen.getByLabelText('診療の日（から）'), { target: { value: '2026-12-05' } })
    fireEvent.change(screen.getByLabelText('診療の日（まで）'), { target: { value: '2026-12-01' } })
    fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
    await screen.findByText(/期間の終わりは、始まりと同じかそれより後の日に/)
    expect(calls.filter((c) => c.url.includes('record-history'))).toHaveLength(1)
    fireEvent.change(screen.getByLabelText('診療の日（まで）'), { target: { value: '2026-12-10' } })
    fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
    await screen.findByText('条件（職種 医師、記録の種類 医師の記録（SOAP）、診療の日 2026/12/05〜2026/12/10）に合う記録はありません。')
    const last = calls.filter((c) => c.url.includes('record-history')).at(-1)!.url
    expect(last).toBe('/api/record-history/p-1?profession=physician&recordType=physician_soap&from=2026-12-05&to=2026-12-10')
  })

  it('UI-6-10：取消した記録だけの患者で「記録は1つもない」と読ませない。取消を除いていることと見方を出し、取消を含めた後は出さない', async () => {
    fakeServer((id, url) => json({ patientId: id, truncated: false, otherDrafts: [], otherItems: [], records: url.includes('includeVoided=true') && !url.includes('profession') ? [{ ...finalized(id, 'r-1', '取消した訴え', '2026-12-04T01:00:00Z'), voiding: { voidedAt: '2026-12-04T02:00:00Z', voidedBy: doctor, reason: '架空の理由' } }] : [] }))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    const how = '取消した記録も見るときは、［取消を表示］に印を付けて［絞り込む］を押してください。'
    await screen.findByText('この患者の確定した記録はありません（取消した記録を除く）。')
    expect(screen.getByText(how)).toBeTruthy()
    // 案内のとおりに操作すると、取消した記録が出る
    fireEvent.click(screen.getByRole('checkbox', { name: '取消を表示' }))
    fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
    expect(await screen.findByRole('list', { name: /診療の日時の新しい順/ })).toBeTruthy()
    expect(screen.queryByText(how)).toBeNull()
    // 取消も含めて0件なら、条件に「取消を含む」が出て、案内は出さない
    fireEvent.change(screen.getByLabelText('職種'), { target: { value: 'nurse' } })
    fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
    await screen.findByText('条件（職種 看護師、取消を含む）に合う記録はありません。')
    expect(screen.queryByText(how)).toBeNull()
  })

  it('REQ-302-2・UI-6-10：一覧に当てている条件を一覧の上に出し、欄を変えて［絞り込む］を押していない・期間が逆で当てなかったときは、一覧が前の条件のものだと出す', async () => {
    fakeServer((id) => json({ patientId: id, truncated: false, otherDrafts: [], otherItems: [], records: [] }))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    await screen.findByText('この患者の確定した記録はありません（取消した記録を除く）。')
    expect(screen.getByText('一覧の絞り込み：なし（すべての記録）')).toBeTruthy()
    expect(screen.queryByText(/まだ一覧に当てていません/)).toBeNull()
    // 期間を当てる
    fireEvent.change(screen.getByLabelText('診療の日（から）'), { target: { value: '2026-11-01' } })
    expect(screen.getByText(/欄の条件は、まだ一覧に当てていません。下の一覧は「絞り込みなし」の条件のものです/)).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
    await screen.findByText('条件（診療の日 2026/11/01〜）に合う記録はありません。')
    expect(screen.getByText('一覧の絞り込み：診療の日 2026/11/01〜')).toBeTruthy()
    expect(screen.queryByText(/まだ一覧に当てていません/)).toBeNull()
    // 職種だけ選び直して、押し忘れる
    fireEvent.change(screen.getByLabelText('職種'), { target: { value: 'nurse' } })
    expect(screen.getByText('一覧の絞り込み：診療の日 2026/11/01〜')).toBeTruthy()
    expect(screen.getByText(/下の一覧は「診療の日 2026\/11\/01〜」の条件のものです/)).toBeTruthy()
    // 期間を逆にして押すと、当てずにエラーを出し、一覧が前の条件のものだと出したまま
    fireEvent.change(screen.getByLabelText('診療の日（まで）'), { target: { value: '2026-10-01' } })
    fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
    await screen.findByText(/期間の終わりは、始まりと同じかそれより後の日に/)
    expect(screen.getByText('一覧の絞り込み：診療の日 2026/11/01〜')).toBeTruthy()
    expect(screen.getByText(/下の一覧は「診療の日 2026\/11\/01〜」の条件のものです/)).toBeTruthy()
    // やめると、条件なしに戻る
    fireEvent.click(screen.getByRole('button', { name: '絞り込みをやめる' }))
    await screen.findByText('この患者の確定した記録はありません（取消した記録を除く）。')
    expect(screen.getByText('一覧の絞り込み：なし（すべての記録）')).toBeTruthy()
    expect(screen.queryByText(/まだ一覧に当てていません/)).toBeNull()
  })

  it('#777・UW-4-7：診療の日は文字の欄で、読めない字のまま押すと一覧を変えず誤りを出し（条件なしとして当てない）、直すと当たる。Enter でも形を直し、やめると欄の字と誤りが消える', async () => {
    const calls = fakeServer((id) => json({ patientId: id, truncated: false, otherDrafts: [], otherItems: [], records: [] }))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    await screen.findByText('この患者の確定した記録はありません（取消した記録を除く）。')
    const from = screen.getByLabelText<HTMLInputElement>('診療の日（から）')
    const to = screen.getByLabelText<HTMLInputElement>('診療の日（まで）')
    const reads = () => calls.filter((c) => c.url.includes('record-history')).length
    const submit = () => fireEvent.submit(screen.getByRole('form', { name: '記録の絞り込み' }))
    expect([from.type, to.type]).toEqual(['text', 'text'])
    fireEvent.change(to, { target: { value: '12/15' } })
    submit()
    expect(screen.getByText('診療の日（まで）は 2026/12/15 の形で入れてください。')).toBeTruthy()
    expect(screen.queryByText('診療の日（から）は 2026/12/15 の形で入れてください。'), '空は誤りにしない').toBeNull()
    expect(document.activeElement).toBe(to)
    expect(to.value).toBe('12/15')
    expect(reads()).toBe(1)
    // Enter（欄を離れない）で送っても、形を直してから当てる
    fireEvent.change(from, { target: { value: '20261201' } })
    fireEvent.change(to, { target: { value: '２０２６／１２／１０' } })
    submit()
    await screen.findByText('一覧の絞り込み：診療の日 2026/12/01〜2026/12/10')
    expect([from.value, to.value]).toEqual(['2026/12/01', '2026/12/10'])
    expect(calls.filter((c) => c.url.includes('record-history')).at(-1)!.url).toBe('/api/record-history/p-1?from=2026-12-01&to=2026-12-10')
    // 書き方が違うだけなら「当てていない」と言わない
    fireEvent.change(from, { target: { value: '2026-12-01' } })
    expect(screen.queryByText(/まだ一覧に当てていません/)).toBeNull()
    fireEvent.change(from, { target: { value: '令和8年' } })
    submit()
    expect(screen.getByText('診療の日（から）は 2026/12/15 の形で入れてください。')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '絞り込みをやめる' }))
    await screen.findByText('一覧の絞り込み：なし（すべての記録）')
    expect([from.value, to.value]).toEqual(['', ''])
    expect(screen.queryByText(/の形で入れてください/)).toBeNull()
  })

  it('HZ-006・007：患者を切り替えたとき、遅れて届いた前の患者の応答で一覧が入れ替わらず、前の患者の記録が残らない', async () => {
    let releaseFirst: (r: Response) => void = () => undefined
    const first = new Promise<Response>((resolve) => {
      releaseFirst = resolve
    })
    fakeServer((id) =>
      id === 'p-1' ? first : json({ patientId: 'p-2', truncated: false, otherDrafts: [], otherItems: [], records: [finalized('p-2', 'r-20', '花子の記録', '2026-12-03T01:00:00Z')] }),
    )
    const { rerender } = render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    rerender(<HistoryScreen patient={patientDetail(hanako)} accessReason={null} />)
    await screen.findByText('花子の記録')
    await act(async () => {
      releaseFirst(json({ patientId: 'p-1', truncated: false, otherDrafts: [], otherItems: [], records: [finalized('p-1', 'r-10', '太郎の記録', '2026-12-01T01:00:00Z')] }))
      await first
    })
    expect(screen.queryByText('太郎の記録')).toBeNull()
    expect(screen.getByText('花子の記録')).toBeTruthy()
  })

  it('REQ-302-2：絞り込みを変えた後に、前の条件の応答が遅れて届いても、一覧は後の条件のまま', async () => {
    let releaseFirst: (r: Response) => void = () => undefined
    const first = new Promise<Response>((resolve) => {
      releaseFirst = resolve
    })
    fakeServer((id, url) => (url.includes('profession=') ? json({ patientId: id, truncated: false, otherDrafts: [], otherItems: [], records: [] }) : first))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    fireEvent.change(screen.getByLabelText('職種'), { target: { value: 'nurse' } })
    fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
    await screen.findByText('条件（職種 看護師）に合う記録はありません。')
    await act(async () => {
      releaseFirst(json({ patientId: 'p-1', truncated: false, otherDrafts: [], otherItems: [], records: [finalized('p-1', 'r-10', '前の条件の記録', '2026-12-01T01:00:00Z')] }))
      await first
    })
    expect(screen.queryByText('前の条件の記録')).toBeNull()
    expect(screen.getByText('一覧の絞り込み：職種 看護師')).toBeTruthy()
  })

  it('HZ-006：応答の患者ID・行の患者IDが開いている患者と違えば、何も出さない', async () => {
    fakeServer(() => json({ patientId: 'p-1', truncated: false, otherDrafts: [], otherItems: [], records: [finalized('p-2', 'r-20', '別の患者の記録', '2026-12-03T01:00:00Z')] }))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    await screen.findByText(/開いている患者と違う記録が返ったため、表示しません/)
    expect(screen.queryByText('別の患者の記録')).toBeNull()
  })

  it('REQ-701：医事職員など、過去の記録を読む権限のない職種には、行き先も患者の画面のボタンも出ない', async () => {
    fakeServer((id) => json({ patientId: id, truncated: false, otherDrafts: [], otherItems: [], records: [] }))
    render(<Workspace session={session(['clerk'], ['patient.basic.read', 'appointment.manage.view'])} patient={{ patientId: 'p-1' as never, accessReason: null }} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await screen.findByRole('heading', { level: 1, name: /基本情報：/ })
    expect(screen.queryByRole('button', { name: /過去の記録/ })).toBeNull()
  })
})

const rx = (patientId: string, prescriptionId: string, clinicalAt: string, versionNumber = 1) => ({
  patientId,
  prescriptionId,
  versionId: `ver-${prescriptionId}`,
  versionNumber,
  encounterId: `enc-${prescriptionId}`,
  recordType: 'prescription',
  profession: 'physician',
  status: 'finalized',
  author: doctor,
  serviceDate: clinicalAt.slice(0, 10),
  acceptedAt: clinicalAt,
  department: { id: 'dep-1', code: '01', name: '内科' },
  clinicalAt,
  finalizedAt: clinicalAt,
  finalizedBy: doctor,
  dispensing: 'outside',
  lines: [
    {
      lineNo: 1,
      drugReleaseId: 'rel-1',
      drugCode: 'drug_a',
      drugName: '架空薬A錠',
      drugSource: null,
      drugVersion: null,
      dose: { mode: 'uniform', amount: '1.5', unit: 'tablet', per: 'once', substance: 'product' },
      unitLabel: '錠',
      usageReleaseId: 'rel-2',
      usageCode: 'tid',
      usageName: '1日3回毎食後',
      duration: { kind: 'days', value: '14' },
      note: '',
    },
  ],
})

describe('画面H：前回の処方（REQ-302 の5。#448）', () => {
  it('REQ-302-5：処方が記録と診療の日時の新しい順に並び、薬・量・用法・日数、訂正あり（第N版）の印、行のIDが出る', async () => {
    fakeServer((id) =>
      json({
        patientId: id,
        truncated: false,
        otherDrafts: [],
        records: [finalized(id, 'r-1', '古い訴え', '2026-11-20T01:00:00Z'), finalized(id, 'r-2', '新しい訴え', '2026-12-04T01:00:00Z')],
        otherItems: [rx(id, 'rx-2', '2026-12-04T05:00:00Z', 2), rx(id, 'rx-1', '2026-12-01T01:00:00Z')],
      }),
    )
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const items = Array.from(list.children)
    expect(items).toHaveLength(4)
    expect(items[0].textContent).toContain('処方')
    expect(items[0].textContent).toContain('訂正あり（第2版）')
    expect(items[0].textContent).toContain('架空薬A錠 1回量 1.5錠 1日3回毎食後 14日分')
    expect(items[1].textContent).toContain('新しい訴え')
    expect(items[2].textContent).toContain('架空薬A錠')
    expect(items[2].textContent).toContain('確定')
    expect(items[3].textContent).toContain('古い訴え')
    const article = items[2].querySelector('article')!
    expect(article.getAttribute('data-patient-id')).toBe('p-1')
    expect(article.getAttribute('data-prescription-id')).toBe('rx-1')
    expect(screen.queryByText(/目標|推奨|異常|基準範囲/)).toBeNull()
  })

  it('HZ-113：処方の行の患者IDが開いている患者と違えば、何も出さない', async () => {
    fakeServer(() => json({ patientId: 'p-1', truncated: false, otherDrafts: [], records: [], otherItems: [rx('p-2', 'rx-9', '2026-12-03T01:00:00Z')] }))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    await screen.findByText(/開いている患者と違う記録が返ったため、表示しません/)
    expect(screen.queryByText('架空薬A錠', { exact: false })).toBeNull()
  })

  it('REQ-302-2：種類の選択肢に「処方」があり、選ぶと recordType=prescription で読み直す', async () => {
    const calls = fakeServer((id) => json({ patientId: id, truncated: false, otherDrafts: [], otherItems: [], records: [] }))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    await screen.findByText('この患者の確定した記録はありません（取消した記録を除く）。')
    fireEvent.change(screen.getByLabelText('記録の種類'), { target: { value: 'prescription' } })
    fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
    await screen.findByText(/一覧の絞り込み：記録の種類 処方/)
    expect(calls.some((c) => c.url.includes('recordType=prescription'))).toBe(true)
  })

  it('REQ-701・UI-6-10：権限のため処方を除いたとき、「処方がないという意味ではありません」と出し、「処方」に絞っても「合う記録はありません」とは出さない', async () => {
    fakeServer((id, url) =>
      json({ patientId: id, truncated: false, otherDrafts: [], otherItems: [], records: url.includes('recordType=') ? [] : [finalized(id, 'r-1', '看護の確認', '2026-12-04T01:00:00Z')], omittedItemTypes: ['prescription'] }),
    )
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    await screen.findByText(/処方は、あなたの職種ではこの一覧に出ません（処方がないという意味ではありません）。/)
    fireEvent.change(screen.getByLabelText('記録の種類'), { target: { value: 'prescription' } })
    fireEvent.click(screen.getByRole('button', { name: '絞り込む' }))
    await screen.findByText(/一覧の絞り込み：記録の種類 処方/)
    expect(screen.getByText(/処方は、あなたの職種ではこの一覧に出ません（処方がないという意味ではありません）。/)).toBeTruthy()
    expect(screen.queryByText(/に合う記録はありません/)).toBeNull()
  })

  const cancelledRx = (patientId: string, prescriptionId: string, clinicalAt: string) => ({
    ...rx(patientId, prescriptionId, clinicalAt),
    status: 'cancelled',
    cancellation: { cancelledAt: '2026-12-04T06:00:00Z', cancelledBy: doctor, cause: 'mixup', reason: '別の患者の受付で出した' },
  })

  it('HZ-139：「取消を表示」で返った取消した処方は、「確定」と出さず、取消の帯（取消した職員・日時・区分・理由）を出し、薬は畳む', async () => {
    fakeServer((id) =>
      json({ patientId: id, truncated: false, otherDrafts: [], records: [], otherItems: [cancelledRx(id, 'rx-c', '2026-12-04T05:00:00Z'), rx(id, 'rx-1', '2026-12-01T01:00:00Z')] }),
    )
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const items = Array.from(list.children)
    expect(items).toHaveLength(2)
    const cancelled = items[0].querySelector('article')!
    expect(cancelled.getAttribute('data-prescription-id')).toBe('rx-c')
    expect(cancelled.getAttribute('data-status')).toBe('cancelled')
    expect(cancelled.className).toContain('voided')
    // 状態は見出しで見る（状態の札と、職員・日時・理由が別の要素に分かれてもよい。#1415）
    const status = within(cancelled as HTMLElement).getByRole('heading', { level: 3 })
    expect(status.textContent).toMatch(/処方\s*取消/)
    expect(status.textContent).not.toContain('確定')
    expect(cancelled.textContent).toContain('取消した処方です。有効な処方ではありません')
    expect(cancelled.textContent).toContain('区分：取り違え（別の患者・別の受付に確定した）')
    expect(cancelled.textContent).toContain('理由：別の患者の受付で出した')
    // 薬は既定で畳む（今の処方と読み違えないため）。開くと出る。
    expect(cancelled.textContent).not.toContain('架空薬A錠')
    fireEvent.click(within(cancelled as HTMLElement).getByRole('button', { name: '取消した処方を開く' }))
    expect(cancelled.textContent).toContain('架空薬A錠 1回量 1.5錠 1日3回毎食後 14日分')
    // 取消していない処方は今までどおり「確定」で、薬が見える。
    const current = items[1].querySelector('article')!
    expect(current.getAttribute('data-status')).toBe('finalized')
    expect(current.className).not.toContain('voided')
    expect(within(current as HTMLElement).getByText('確定')).toBeTruthy()
    expect(current.textContent).toContain('架空薬A錠')
  })

  it('HZ-139：状態が cancelled なのに取消の印がない（またはその逆の）応答は、出さずに止める', async () => {
    fakeServer((id) =>
      json({ patientId: id, truncated: false, otherDrafts: [], records: [], otherItems: [{ ...rx(id, 'rx-c', '2026-12-04T05:00:00Z'), status: 'cancelled' }] }),
    )
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    await screen.findByText(/過去の記録を読み込めませんでした/)
    expect(screen.queryByText('架空薬A錠', { exact: false })).toBeNull()
    expect(screen.queryByRole('list', { name: /診療の日時の新しい順/ })).toBeNull()
  })

  it('HZ-141：訂正の下書きがある処方には「訂正中」の印が出る（今の版のまま出す）', async () => {
    fakeServer((id) =>
      json({ patientId: id, truncated: false, otherDrafts: [], records: [], otherItems: [{ ...rx(id, 'rx-1', '2026-12-01T01:00:00Z'), correctionInProgress: { author: other, versionNumber: 2 } }] }),
    )
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    await screen.findByText(/訂正中（架空 二郎が第2版を下書き中/)
    expect(screen.getByText('架空薬A錠', { exact: false })).toBeTruthy()
  })
})

describe('時系列の検査の指示の行（#532、lab-orders-ui.md 10節）', () => {
  const lab = (patientId: string, id: string, clinicalAt: string, over: Record<string, unknown> = {}) => ({
    patientId,
    labOrderId: id,
    versionId: `${id}-v1`,
    versionNumber: 1,
    encounterId: 'e-1',
    recordType: 'lab-order',
    profession: 'physician',
    status: 'finalized',
    author: doctor,
    serviceDate: clinicalAt.slice(0, 10),
    acceptedAt: clinicalAt,
    department: { id: 'dep-1', code: '01', name: '内科' },
    clinicalAt,
    finalizedAt: clinicalAt,
    finalizedBy: doctor,
    orderedOn: '2026-11-06',
    timing: 'next_visit',
    scheduledOn: null,
    destination: 'outside',
    items: [
      { itemNo: 1, code: 'ZL0001', name: 'HbA1c', specimen: 'blood' },
      { itemNo: 2, code: 'ZL0003', name: '尿一般', specimen: 'urine' },
      { itemNo: 3, code: 'ZL0002', name: '空腹時血糖', specimen: 'blood' },
    ],
    cancellation: null,
    ...over,
  })

  it('REQ-410-3：確定した検査の指示が、指示の日・検査の日・外注院内と検体ごとにまとめた検査つきで出る（「検体：不明」にならない）', async () => {
    fakeServer((id) => json({ patientId: id, truncated: false, otherDrafts: [], records: [], otherItems: [lab(id, 'lo-1', '2026-11-06T01:40:00Z')] }))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const item = list.querySelector('article')!
    expect(item.getAttribute('data-lab-order-id')).toBe('lo-1')
    expect(item.textContent).toContain('検査の指示')
    expect(item.textContent).toContain('指示の日 2026/11/06（金）　次回の受診時　外注')
    expect(item.textContent).toContain('血液：HbA1c、空腹時血糖／尿：尿一般')
    expect(item.textContent).not.toContain('検体：不明')
  })

  it('HZ-139：「取消を表示」で返った取消した検査の指示は、取消の帯（区分と理由）を出して中身を畳む。行の患者IDが違えば何も出さない', async () => {
    fakeServer((id) =>
      json({
        patientId: id,
        truncated: false,
        otherDrafts: [],
        records: [],
        otherItems: [lab(id, 'lo-c', '2026-12-04T05:00:00Z', { status: 'cancelled', cancellation: { cause: 'mixup', reason: '別の受付に出した（試験）', cancelledAt: '2026-12-04T06:00:00Z', cancelledBy: doctor } })],
      }),
    )
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    const list = await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const item = list.querySelector('article')!
    expect(item.getAttribute('data-status')).toBe('cancelled')
    expect(item.textContent).toContain('取消した検査の指示です。有効な指示ではありません')
    expect(item.textContent).toContain('区分：取り違え（別の患者・別の受付に確定した）')
    expect(item.textContent).toContain('理由：別の受付に出した（試験）')
    expect(item.textContent).not.toContain('HbA1c')
    fireEvent.click(within(item as HTMLElement).getByRole('button', { name: '取消した検査の指示を開く' }))
    expect(item.textContent).toContain('血液：HbA1c、空腹時血糖')
    cleanup()

    fakeServer(() => json({ patientId: 'p-1', truncated: false, otherDrafts: [], records: [], otherItems: [lab('p-2', 'lo-9', '2026-12-04T05:00:00Z')] }))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    await screen.findByText(/開いている患者と違う記録が返ったため、表示しません/)
    expect(screen.queryByText(/HbA1c/)).toBeNull()
  })

  it('REQ-701・UI-6-10：権限のため検査の指示を除いたとき、「検査の指示がないという意味ではありません」と出す', async () => {
    fakeServer((id) => json({ patientId: id, truncated: false, otherDrafts: [], otherItems: [], records: [], omittedItemTypes: ['prescription', 'lab-order'] }))
    render(<HistoryScreen patient={patientDetail(taro)} accessReason={null} />)
    expect(await screen.findByText(/処方、検査の指示は、あなたの職種ではこの一覧に出ません（処方、検査の指示がないという意味ではありません）/)).toBeTruthy()
  })
})

