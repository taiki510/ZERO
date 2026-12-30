// #1364：前回の記録・処方の読みと2つのタブの部品の、実装者の試験（受入テストは previousVisits.acceptance.test.tsx）。
// 受入テストの実装前の確かめの申し送り（処方の全行、2つのタブが同じ結果、下書きだけの文・取消した追記・書き直し）と、
// 作ってから分かった順番・状態を足す。偽の応答の項目名は docs/specs/record-history.md 7.2 節から写した。架空の患者・薬・職員だけを使う。
import { useState } from 'react'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { PatientsEnvContext } from '../patients/env'
import type { AccessReason, PatientDetail } from '../patients/api'
import { useAlive, useWithReason } from '../prescriptions/slipFlow'
import { EarlierToday, LastVisit, LaterVisitsNotice, PastVisits } from './PreviousVisits'
import { usePreviousVisits, useShiftGuard } from './usePreviousVisits'

type Json = Record<string, unknown>
const me = { staffId: 'd-1', displayName: '架空 一郎' }
const other = { staffId: 'd-2', displayName: '架空 次郎' }
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　春子', nameKana: 'カクウ　ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female' } as unknown as PatientDetail
const TODAY = '2026-12-12'
const LAST = '2026-11-14'
const at = (day: string, time: string) => new Date(`${day}T${time}:00+09:00`).toISOString()

const line = (lineNo: number, drugName: string, over: Json = {}): Json => ({
  lineNo, drugReleaseId: 'r-1', drugCode: 'ZX0001', drugName, drugSource: 'ZERO架空マスタ', drugVersion: '2026.12.1', dose: { mode: 'uniform', amount: '2', unit: 'tablet', per: 'once', substance: 'product' }, unitLabel: '錠',
  usageReleaseId: 'u-1', usageCode: 'ZU0102', usageName: '1日2回 朝夕食後', duration: { kind: 'days', value: '28' }, note: '', availability: 'ok', total: null, totalRequired: false, totalUnits: [], ...over,
})
const record = (id: string, encounterId: string, plan: string, over: Json = {}): Json => ({
  patientId: 'p-1', encounterId, recordId: id, versionId: `${id}-v1`, versionNumber: 1, clinicalAt: at(LAST, '09:50'), author: other, finalizedAt: at(LAST, '11:02'), finalizedBy: other,
  subjective: `${plan}のS`, objective: `${plan}のO`, assessment: `${plan}のA`, plan, quotations: [], rewriteOf: null, correctionInProgress: null, addenda: [], voidedAddendumCount: 0, ...over,
})
const rx = (id: string, encounterId: string, lines: Json[], over: Json = {}): Json => ({
  patientId: 'p-1', encounterId, prescriptionId: id, versionId: `${id}-v1`, versionNumber: 1, author: me, finalizedAt: at(LAST, '10:05'), finalizedBy: me, dispensing: 'outside', lines, correctionInProgress: null, ...over,
})
const visit = (encounterId: string, over: Json = {}): Json => ({
  encounterId, patientId: 'p-1', serviceDate: LAST, acceptedAt: at(LAST, '09:40'), department: { id: 'dep-dm', code: '03', name: '糖尿病内科' }, attendingPhysician: me, visitKind: 'return',
  records: [], voidedRecordCount: 0, recordDrafts: [], prescriptions: [], cancelledPrescriptionCount: 0, prescriptionDrafts: [], ...over,
})
const early = (over: Json = {}): Json => visit('v-early', { serviceDate: TODAY, acceptedAt: at(TODAY, '09:10'), department: { id: 'dep-gm', code: '01', name: '内科' }, ...over })
type Previous = { visit: string[]; records: string[]; rx: string[] | null }
/** 「前回」の指定は、サーバーが決めたものをそのまま渡す（どれも同じ日 LAST にする）。 */
const answer = (visits: Json[], p: Previous, over: Json = {}): Json => ({
  encounterId: 'e-1', patientId: 'p-1', serviceDate: TODAY, serviceDateIsToday: true, readAt: at(TODAY, '10:12'), hasLaterVisits: false, omittedItemTypes: p.rx === null ? ['prescription'] : [],
  previous: {
    visit: { serviceDate: p.visit.length === 0 ? null : LAST, encounterIds: p.visit },
    records: { serviceDate: p.records.length === 0 ? null : LAST, encounterIds: p.records, skippedEncounterCount: 0 },
    prescriptions: p.rx === null ? null : { serviceDate: p.rx.length === 0 ? null : LAST, encounterIds: p.rx, skippedEncounterCount: 0 },
  },
  visits, referencedVisits: [], nextBefore: null, ...over,
})
const both: Previous = { visit: ['v-1'], records: ['v-1'], rx: ['v-1'] }
const ordinary = (plan = '架空計画', over: Json = {}) => answer([visit('v-1', { records: [record('r-1', 'v-1', plan)], prescriptions: [rx('x-1', 'v-1', [line(1, '架空の薬A錠')])] })], both, over)

const env = { onUnauthorized: vi.fn(), onForbidden: vi.fn() }
let urls: string[]
let replies: Map<RegExp, (() => Response | Promise<Response>)[]>
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => json({ type: `urn:zero:problem:${type}`, status }, status)
/** 順に返す答え。最後の答えは、その後もずっと返す。 */
const serve = (path: RegExp, ...list: (() => Response | Promise<Response>)[]) => replies.set(path, list)
const first = /previous-visits(\?accessReason=[^&]*)?$/
function held() {
  let open: (r: Response) => void = () => undefined
  const response = new Promise<Response>((r) => { open = r })
  return { response: () => response, open: (r: Response) => act(async () => open(r)) }
}

/** 診察画面のうち、参照の面の2つのタブだけ。［引用］は、予診の値の行の［O欄に引用］の代わり。 */
function Pane({ onQuote = () => undefined, askReason = () => Promise.resolve(null) }: { onQuote?: () => void; askReason?: () => Promise<AccessReason | null> }) {
  const alive = useAlive()
  const { withReason } = useWithReason(null, askReason, alive)
  const reader = usePreviousVisits({ encounterId: 'e-1', patientId: 'p-1', ready: true, withReason, alive })
  const takes = useShiftGuard(reader.view)
  const use = { reader, patient, withReason }
  const [past, setPast] = useState(false)
  return (
    <>
      <textarea aria-label="S" />
      <button type="button" onClick={() => { setPast((p) => !p); if (!past) reader.reread() }}>切り替え</button>
      <section aria-label="本日と前回" onClickCapture={(e) => { if (!takes(e.detail)) { e.preventDefault(); e.stopPropagation() } }}>
        <LaterVisitsNotice reader={reader} />
        <button type="button" onClick={onQuote}>引用</button>
        <EarlierToday {...use} />
        <LastVisit {...use} labTab />
      </section>
      <section aria-label="前回まで"><PastVisits {...use} receptionText="09:55" /></section>
    </>
  )
}
const show = (props: Parameters<typeof Pane>[0] = {}) => render(<PatientsEnvContext.Provider value={env}><Pane {...props} /></PatientsEnvContext.Provider>)
const today = () => screen.getByRole('region', { name: '本日と前回' })
const past = () => screen.getByRole('region', { name: '前回まで' })
const seen = (where: () => HTMLElement, text: string) => waitFor(() => expect(where().textContent).toContain(text))
const press = (where: () => HTMLElement, name: RegExp, detail = 0) => act(async () => { fireEvent.click(within(where()).getAllByRole('button', { name })[0], { detail }) })

beforeEach(() => {
  urls = []
  replies = new Map()
  env.onForbidden.mockClear()
  env.onUnauthorized.mockClear()
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input)
    urls.push(url)
    for (const [path, list] of replies) if (path.test(url)) return (list.length > 1 ? list.shift()! : list[0])()
    return new Response('', { status: 404 })
  }))
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('#1364 受入条件1：前回の処方は全部の行、記録は中身が欠けずに出る', () => {
  it('8行の処方は、8行目の薬の名前・用量・補足の改行まで両方のタブに出る', async () => {
    const lines = Array.from({ length: 8 }, (_, i) => line(i + 1, `架空の薬${i + 1}番錠`, i === 7 ? { note: '補足の1行目\n補足の2行目' } : {}))
    serve(first, () => json(answer([visit('v-1', { records: [record('r-1', 'v-1', '架空計画')], prescriptions: [rx('x-1', 'v-1', lines)] })], both)))
    show()
    for (const where of [today, past]) {
      await seen(where, '架空の薬8番錠')
      const last = within(where()).getAllByRole('listitem').filter((li) => li.textContent?.startsWith('架空の薬8番錠')).at(-1)!
      expect(last.textContent).toContain('1回量 2錠')
      expect(last.textContent).toContain('1日2回 朝夕食後')
      expect(last.textContent).toContain('28日')
      expect(last.textContent).toContain('補足の1行目\n補足の2行目')
    }
  })

  it('PV-1（受入テストの1件目と同じ流れ）：S・O・A は1手で出て、もう1手で P だけに戻る。改行は残る', async () => {
    serve(first, () => json(ordinary('架空計画\n2行目の計画')))
    show()
    await seen(today, '架空計画\n2行目の計画')
    expect(today().textContent).not.toContain('2行目の計画のS')
    await press(today, /^S・O・A も見る$/)
    for (const letter of ['S', 'O', 'A']) expect(today().textContent).toContain(`架空計画\n2行目の計画の${letter}`)
    await press(today, /^P だけにする$/)
    expect(today().textContent).not.toContain('2行目の計画のS')
    expect(today().textContent).toContain('架空計画\n2行目の計画')
  })

  it('P が空の記録は「（記載なし）」。書き直し・取消した追記の件数も出る', async () => {
    serve(first, () => json(answer([visit('v-1', { records: [record('r-1', 'v-1', '', { rewriteOf: { recordId: 'r-0' }, voidedAddendumCount: 1 })], prescriptions: [rx('x-1', 'v-1', [line(1, '架空の薬A錠')])] })], both)))
    show()
    for (const where of [today, past]) {
      await seen(where, '（記載なし）')
      expect(where().textContent).toContain('書き直し（取消した記録から写した）')
      expect(where().textContent).toContain('取消した追記 1件')
    }
  })
})

describe('#1364 受入条件3・HZ-139：出していないものを、黙って落とさない', () => {
  it('c：確定したものがある受付に、下書きもある（処方と記録のそれぞれ）', async () => {
    serve(first, () => json(answer([visit('v-1', { records: [record('r-1', 'v-1', '架空計画')], recordDrafts: [{ author: other, mine: false }], prescriptions: [rx('x-1', 'v-1', [line(1, '架空の薬A錠')])], prescriptionDrafts: [{ author: me, mine: true }] })], both)))
    show()
    await seen(today, '前回の受診のうち、糖尿病内科（09:40 受付）には、ここに出した処方のほかに、あなたの処方の下書き・未確定があります。')
    expect(today().textContent).toContain('前回の受診のうち、糖尿病内科（09:40 受付）には、ここに出した記録のほかに、架空 次郎の記録の下書き・未確定があります。')
    expect(past().textContent).toContain('この受診には、ここに出した処方のほかに、あなたの処方の下書き・未確定があります。')
  })

  it('前回の受診に両方なく、処方はそれより前にもない（記録は前にある）：処方がどこにもないことを1文で書き、「前回より前」の処方の見出しを出さない', async () => {
    const older = visit('v-2', { serviceDate: '2026-10-17', acceptedAt: at('2026-10-17', '09:35'), records: [record('r-2', 'v-2', '架空の前々回の計画')] })
    const body = answer([visit('v-1'), older], { visit: ['v-1'], records: ['v-2'], rx: [] })
    ;(body.previous as Record<string, Json>).records.serviceDate = '2026-10-17'
    serve(first, () => json(body))
    show()
    await seen(today, '前回の受診（2026/11/14 糖尿病内科）に、確定した医師の記録・処方はありません。')
    expect(today().textContent).toContain('前回の受診にも、それより前の受診にも、処方の確定はありません。')
    expect(today().textContent).toContain('記録　前回より前（2026/10/17）')
    expect(today().textContent).not.toContain('処方　前回')
    // 「前回まで」では、中身のあるいちばん新しい受診が開いている
    expect(past().textContent).toContain('架空の前々回の計画のS')
  })

  it('同じ日の先の受付だけがあり、前の日の受診がない：「この受付より前の受診はない」と書かず、日を限って書く', async () => {
    serve(first, () => json(answer([early({ records: [record('r-e', 'v-early', '架空の先の計画')] })], { visit: [], records: [], rx: [] })))
    show()
    await seen(today, '架空の先の計画')
    expect(today().textContent).toContain('この患者ID では、この受付の日より前の受診は ZERO にありません。')
    expect(today().textContent).not.toContain('この受付より前の受診は')
    expect(past().textContent).toContain('本日 先の受付（2026/12/12（土））')
  })

  it('処方を読めない職種には、処方がないとは書かず、出ないことを書く（処方の見出し・件数・「なし」も出さない）', async () => {
    serve(first, () => json(answer([visit('v-1', { records: [record('r-1', 'v-1', '架空計画')], prescriptions: null, cancelledPrescriptionCount: null, prescriptionDrafts: null })], { visit: ['v-1'], records: ['v-1'], rx: null })))
    show()
    for (const where of [today, past]) {
      await seen(where, '処方は、あなたの職種ではここに出ません（処方がないという意味ではありません）。')
      expect(where().textContent).not.toMatch(/処方　前回|確定した処方はありません|処方 なし/)
    }
  })
})

describe('#1364 PV-9：2つのタブは、いつも同じ読みの結果を出す', () => {
  it('片方のタブで読み直すと、もう片方も同じ新しい結果になる。途中の2度押しは1回だけ送る', async () => {
    const slow = held()
    serve(first, () => json(ordinary('はじめの計画')), slow.response, () => json(ordinary('三度目の計画')))
    show()
    await seen(today, 'はじめの計画')
    await press(past, /^読み直す$/)
    await press(today, /^読み直す$/)
    expect(urls.filter((u) => first.test(u))).toHaveLength(2)
    await slow.open(json(ordinary('読み直した計画', { readAt: at(TODAY, '10:20') })))
    for (const where of [today, past]) {
      expect(where().textContent).toContain('読み直した計画')
      expect(where().textContent).toContain('10:20 時点の内容')
      expect(where().textContent).not.toContain('はじめの計画')
    }
  })

  it('開く・閉じるは、読み直しても残る', async () => {
    const older = visit('v-2', { serviceDate: '2026-10-17', acceptedAt: at('2026-10-17', '09:35'), records: [record('r-2', 'v-2', '架空の前々回の計画')] })
    const body = answer([visit('v-1', { records: [record('r-1', 'v-1', '架空計画')] }), older], { visit: ['v-1'], records: ['v-1'], rx: [] })
    serve(first, () => json(body))
    show()
    await seen(past, '架空計画のS')
    await press(past, /^開く.*2026\/10\/17/)
    await press(past, /^閉じる.*2026\/11\/14/)
    await press(past, /^読み直す$/)
    await waitFor(() => expect(urls).toHaveLength(2))
    await seen(past, '架空の前々回の計画のS')
    expect(past().textContent).not.toContain('架空計画のS')
  })
})

describe('#1364 PV-25：中身を出していた後に権限がなくなったら、中身を消す', () => {
  it.each([
    ['ふつうの 403', 'forbidden', 'この操作の権限がありません。必要なら管理者に頼んでください。', 1],
    ['開く理由を選ばない', 'access-reason-required', 'この患者を開く理由を選ぶと、前回の記録と処方を読めます。', 0],
  ])('%s', async (_name, type, text, asked) => {
    serve(first, () => json(ordinary()), () => problem(403, type), () => json(ordinary('読み直した計画')))
    show()
    await seen(today, '架空計画')
    const button = within(past()).getByRole('button', { name: /^読み直す$/ })
    button.focus()
    await act(async () => { fireEvent.click(button) })
    for (const where of [today, past]) {
      await seen(where, text)
      expect(where().textContent).not.toContain('架空計画')
      expect(where().textContent).not.toContain('架空の薬A錠')
    }
    expect(env.onForbidden).toHaveBeenCalledTimes(asked)
    expect(document.activeElement).toBe(within(past()).getByRole('button', { name: /^読み直す$/ }))
    await press(today, /^読み直す$/)
    await seen(today, '読み直した計画')
  })
})

describe('#1364 受入条件3：記録の古い版', () => {
  const corrected = () => answer([visit('v-1', { records: [record('r-1', 'v-1', '架空の今の計画', { versionId: 'r-1-v2', versionNumber: 2 })], prescriptions: [rx('x-1', 'v-1', [line(1, '架空の薬A錠')], { versionId: 'x-1-v2', versionNumber: 2 })] })], both)
  const version = (n: number, status: string): Json => ({ versionId: `r-1-v${n}`, versionNumber: n, status, supersededByVersionId: n === 1 ? 'r-1-v2' : null, finalizedAt: at(LAST, `11:0${n}`), finalizedBy: other, correctionReason: n === 1 ? null : '架空の理由', clinicalAt: at(LAST, '09:50') })
  const versions = () => json({ patientId: 'p-1', encounterId: 'v-1', recordId: 'r-1', recordType: 'physician_soap', author: other, voiding: null, addenda: [], versions: [version(2, 'current'), version(1, 'superseded')] })
  const content = (status: string) => json({ ...version(1, status), patientId: 'p-1', encounterId: 'v-1', recordId: 'r-1', recordType: 'physician_soap', subjective: '', objective: '', assessment: '', plan: '架空の古い計画', quotations: [], addendumOf: null, patientDemographicsChanged: null })
  const openVersions = () => act(async () => { fireEvent.click(within(today()).getAllByRole('button', { name: /^古い版を見る$/ }).at(-1)!) })

  it('版の一覧から第1版を開くと、「訂正済み」の帯の下に古い中身が出る。閉じると消え、フォーカスはボタンに残る', async () => {
    serve(first, () => json(corrected()))
    serve(/\/versions$/, versions)
    serve(/\/versions\/r-1-v1/, () => content('superseded'))
    show()
    await seen(today, '架空の今の計画')
    await openVersions()
    await seen(today, '訂正済み（第2版に置き換え）')
    await act(async () => { fireEvent.click(within(today()).getAllByRole('button', { name: /^この版を開く$/ })[1]) })
    await seen(today, '架空の古い計画')
    const close = within(today()).getByRole('button', { name: /^古い版を閉じる$/ })
    close.focus()
    await act(async () => { fireEvent.click(close) })
    expect(today().textContent).not.toContain('架空の古い計画')
    expect(document.activeElement?.textContent).toBe('古い版を見る')
  })

  it('一覧を読んだ後に、その記録が取消されていた（版の状態が一覧と違う）：一覧も中身も消して、読み直しを頼む', async () => {
    serve(first, () => json(corrected()))
    serve(/\/versions$/, versions)
    serve(/\/versions\/r-1-v1/, () => content('voided'))
    show()
    await seen(today, '架空の今の計画')
    await openVersions()
    await seen(today, '訂正済み')
    await act(async () => { fireEvent.click(within(today()).getAllByRole('button', { name: /^この版を開く$/ })[1]) })
    await seen(today, 'この記録は、読んだ後に取消か訂正がされています。［読み直す］を押してください。')
    expect(today().textContent).not.toContain('架空の古い計画')
    expect(within(today()).queryByRole('button', { name: /^この版を開く$/ })).toBeNull()
  })

  it('PV-23（受入テストの最後の1件と同じ流れ）：選んだ理由を、続く記録の版・処方の版の読みにも付ける', async () => {
    serve(first, () => problem(403, 'access-reason-required'), () => json(corrected()))
    serve(/\/versions/, versions)
    show({ askReason: () => Promise.resolve('visit_preparation' as AccessReason) })
    await seen(today, '架空の今の計画')
    await press(today, /^古い版を見る$/)
    await press(today, /^古い版を見る$/)
    await waitFor(() => expect(urls.filter((u) => /\/versions/.test(u))).toHaveLength(2))
    expect(urls.slice(1).every((u) => u.endsWith('?accessReason=visit_preparation')), urls.join(' ')).toBe(true)
  })
})

describe('#1364 PV-30（画面の確認 U1）：［古い版を見る］の知らせは、見出しのすぐ下に、名指しする［読み直す］と一緒に出る', () => {
  const corrected = (plan = '架空の今の計画') =>
    answer([visit('v-1', { records: [record('r-1', 'v-1', plan, { versionId: 'r-1-v2', versionNumber: 2 })], prescriptions: [rx('x-1', 'v-1', [line(1, '架空の薬A錠')], { versionId: 'x-1-v2', versionNumber: 2 })] })], both)
  const rxVersion = (n: number): Json => ({ versionId: `x-1-v${n}`, versionNumber: n, finalizedAt: at(LAST, `10:0${n}`), finalizedBy: me, correctionReason: n === 1 ? null : '架空の理由', dispensing: 'outside', lines: [line(1, '架空の薬A錠')], acknowledgedNoteLines: [] })
  const rxVersions = (cancelled: boolean): Json => ({
    patientId: 'p-1', encounterId: 'v-1', prescriptionId: 'x-1', versions: [rxVersion(2), rxVersion(1)],
    cancellation: cancelled ? { cancelledVersionNumber: 2, cancelledAt: at(TODAY, '10:13'), cancelledBy: me, cause: 'mixup', reason: '架空の取消の理由' } : null,
  })
  const version = (n: number): Json => ({ versionId: `r-1-v${n}`, versionNumber: n, status: n === 1 ? 'superseded' : 'current', supersededByVersionId: n === 1 ? 'r-1-v2' : null, finalizedAt: at(LAST, `11:0${n}`), finalizedBy: other, correctionReason: n === 1 ? null : '架空の理由', clinicalAt: at(LAST, '09:50') })
  const recordVersions = (voided: boolean): Json => ({
    patientId: 'p-1', encounterId: 'v-1', recordId: 'r-1', recordType: 'physician_soap', author: other, addenda: [], versions: [version(2), version(1)],
    voiding: voided ? { voidedAt: at(TODAY, '10:13'), voidedBy: other, reason: '架空の取消の理由' } : null,
  })
  const kinds = {
    処方: { path: /prescriptions\/x-1\/versions/, index: 0, content: '架空の薬A錠', body: rxVersions, listed: 'この処方の最新の版' },
    記録: { path: /records\/r-1\/versions$/, index: -1, content: '架空の今の計画', body: recordVersions, listed: '訂正済み' },
  } as const
  type Kind = keyof typeof kinds

  /** 面を送った先の要素。 */
  let shown: Element[]
  beforeEach(() => {
    shown = []
    Element.prototype.scrollIntoView = function (this: Element) { shown.push(this) }
  })
  afterEach(() => { delete (Element.prototype as Partial<Element>).scrollIntoView })
  const toggle = () => within(past()).getByRole('button', { name: /^古い版を閉じる$/ })
  const openVersions = (kind: Kind) => act(async () => { const b = within(past()).getAllByRole('button', { name: /^古い版を見る$/ }).at(kinds[kind].index)!; b.focus(); fireEvent.click(b) })
  const noticeButton = () => within(past()).getAllByRole('button', { name: /^読み直す$/ })[1]
  const after = (a: Element, b: Element) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0
  /** 知らせと［読み直す］が、押したボタンの後・今の中身の前にあり、その全部が見えるまで面を送った。 */
  function expectAtHead(kind: Kind, text: string) {
    const box = noticeButton().parentElement!
    expect(box.textContent).toContain(text)
    expect(shown.at(-1)).toBe(box)
    const content = [...past().querySelectorAll('li, dd')].filter((e) => !e.querySelector('li, dd') && e.textContent?.includes(kinds[kind].content))[0]
    expect(after(toggle(), box), '押したボタンより前にある').toBe(true)
    expect(after(box, content), '今の中身より後ろにある').toBe(true)
  }

  it.each<[Kind]>([['処方'], ['記録']])('%sが取消・訂正されていた：［読み直す］は面の全体を読み直し、フォーカスは先頭に残る［読み直す］へ移る', async (kind) => {
    serve(first, () => json(corrected()), () => json(corrected('読み直した計画')))
    serve(kinds[kind].path, () => json(kinds[kind].body(true)))
    show()
    await seen(past, '架空の今の計画')
    await openVersions(kind)
    await seen(past, `この${kind}は、読んだ後に取消か訂正がされています。［読み直す］を押してください。`)
    expectAtHead(kind, '読んだ後に取消か訂正がされています')
    expect(document.activeElement).toBe(toggle())
    const b = noticeButton()
    b.focus()
    await act(async () => { fireEvent.click(b) })
    await seen(past, '読み直した計画')
    expect(urls.filter((u) => first.test(u))).toHaveLength(2)
    expect(document.activeElement).toBe(within(past()).getAllByRole('button', { name: /^読み直す$/ })[0])
  })

  it.each<[Kind, string, string]>([
    ['処方', 'server', '古い版を読み込めませんでした。'],
    ['記録', 'server', '版の一覧を読み込めませんでした。'],
    ['処方', 'access-reason-required', 'この患者を開く理由を選ぶと、古い版を読めます。'],
    ['記録', 'access-reason-required', 'この患者を開く理由を選ぶと、古い版を読めます。'],
  ])('%sの古い版を読めない（%s）：［読み直す］は古い版だけを読み直し、フォーカスは押したボタンに戻る', async (kind, type, text) => {
    serve(first, () => json(corrected()))
    serve(kinds[kind].path, () => problem(type === 'server' ? 500 : 403, type), () => json(kinds[kind].body(false)))
    show()
    await seen(past, '架空の今の計画')
    await openVersions(kind)
    await seen(past, text)
    expectAtHead(kind, text)
    const b = noticeButton()
    b.focus()
    await act(async () => { fireEvent.click(b) })
    await seen(past, kinds[kind].listed)
    expect(past().textContent).not.toContain(text)
    expect(urls.filter((u) => first.test(u))).toHaveLength(1)
    expect(document.activeElement).toBe(toggle())
  })

  // 2つのタブの中身は同時にあり、選んでいない方は隠れている。隠れた側のボタンへ移そうとすると、本物のブラウザではフォーカスが動かず、
  // 読み直しで知らせが消えたときに body に落ちる（jsdom は隠れた要素にも移すので、どちらの側のボタンかを照らす。落ちないことは通し試験が見る）
  const headOf = (where: () => HTMLElement) => within(where()).getAllByRole('button', { name: /^読み直す$/ }).filter((b) => b.parentElement!.textContent!.includes('時点の内容'))
  /** 押した知らせの［読み直す］。先頭の［読み直す］は除く。 */
  const noticeIn = (where: () => HTMLElement) => within(where()).getAllByRole('button', { name: /^読み直す$/ }).filter((b) => b.parentElement!.textContent!.includes('読んだ後に取消か訂正がされています'))
  const earlyOnly = (plan = '架空の今の計画') =>
    answer([early({ records: [record('r-1', 'v-early', plan, { versionId: 'r-1-v2', versionNumber: 2 })], prescriptions: [rx('x-1', 'v-early', [line(1, '架空の薬A錠')], { versionId: 'x-1-v2', versionNumber: 2 })] })], { visit: [], records: [], rx: [] })
  const places = {
    '「本日と前回」の前回': { where: today, encounterId: 'v-1', body: corrected },
    '「本日と前回」の「本日 先の受付」': { where: today, encounterId: 'v-early', body: earlyOnly },
    前回まで: { where: past, encounterId: 'v-1', body: corrected },
  } as const
  it.each<[keyof typeof places, Kind, string]>((Object.keys(places) as (keyof typeof places)[]).flatMap((p) => (['処方', '記録'] as const).flatMap((k) => ['成功', '失敗'].map((r): [keyof typeof places, Kind, string] => [p, k, r]))))(
    '%s・%s・読み直しが%s：知らせの［読み直す］を押すと、フォーカスは、押したのと同じタブの先頭の［読み直す］へ移る（画面の確認 U3・コード M1）',
    async (place, kind, result) => {
      const { where, encounterId, body } = places[place]
      serve(first, () => json(body()), () => (result === '成功' ? json(body('読み直した計画')) : problem(500, 'server')))
      serve(kinds[kind].path, () => json({ ...kinds[kind].body(true), encounterId }))
      show()
      await seen(where, '架空の今の計画')
      await act(async () => { fireEvent.click(within(where()).getAllByRole('button', { name: /^古い版を見る$/ }).at(kinds[kind].index)!) })
      await waitFor(() => expect(noticeIn(where)).toHaveLength(1))
      const b = noticeIn(where)[0]
      b.focus()
      await act(async () => { fireEvent.click(b) })
      await seen(where, result === '成功' ? '読み直した計画' : '古い表示')
      expect(headOf(where)).toHaveLength(1)
      expect(document.activeElement === headOf(where)[0], '押したタブの先頭の［読み直す］にない').toBe(true)
    },
  )

  it('一覧を開いた後に、版を開いて取消に気づいた：消えたボタンの代わりに、押した見出しのボタンへフォーカスが戻る', async () => {
    serve(first, () => json(corrected()))
    serve(kinds.記録.path, () => json(recordVersions(false)))
    serve(/\/versions\/r-1-v1/, () => json({ ...version(1), status: 'voided', patientId: 'p-1', encounterId: 'v-1', recordId: 'r-1', recordType: 'physician_soap', subjective: '', objective: '', assessment: '', plan: '架空の古い計画', quotations: [], addendumOf: null, patientDemographicsChanged: null }))
    show()
    await seen(past, '架空の今の計画')
    await openVersions('記録')
    await seen(past, '訂正済み')
    const b = within(past()).getAllByRole('button', { name: /^この版を開く$/ })[1]
    b.focus()
    await act(async () => { fireEvent.click(b) })
    await seen(past, 'この記録は、読んだ後に取消か訂正がされています。')
    expectAtHead('記録', '読んだ後に取消か訂正がされています')
    expect(document.activeElement).toBe(toggle())
  })

  it('PV-31（画面の確認 U2）：続きの読みの失敗は［これより前の受診を出す］の下に出て、知らせの下の端まで面を送る。もう一度押せば読める', async () => {
    const base = corrected()
    serve(first, () => json({ ...base, nextBefore: 'v-1' }))
    serve(/before=/, () => problem(500, 'server'), () => problem(500, 'server'), () => json(answer([visit('v-2', { serviceDate: '2026-10-17', records: [record('r-2', 'v-2', '架空の前々回の計画')] })], both)))
    show()
    await seen(past, '架空の今の計画')
    const more = within(past()).getByRole('button', { name: /^これより前の受診を出す$/ })
    for (const time of [1, 2]) {
      shown = []
      await press(past, /^これより前の受診を出す$/)
      const notice = await within(past()).findByRole('alert')
      expect(notice.textContent).toContain('もう一度［これより前の受診を出す］を押してください。')
      expect(after(more, notice), 'ボタンの上にある').toBe(true)
      expect(shown.at(-1)?.contains(notice), `${time}回目に、知らせまで送っていない`).toBe(true)
    }
    await press(past, /^これより前の受診を出す$/)
    await seen(past, '2026/10/17')
    expect(within(past()).queryByRole('alert')).toBeNull()
  })
})

describe('#1364 PV-29（PR #1396 の臨床安全 R1）・HZ-104 と同じ形：遅れて入る注意で行が動いた直後の押しを受けない', () => {
  it('13の注意が入った直後のマウスの押しは［O欄に引用］に届かない。キーボードと、1秒たった後の押しは届く', async () => {
    const quote = vi.fn()
    const slow = held()
    let now = 1000
    vi.spyOn(performance, 'now').mockImplementation(() => now)
    serve(first, slow.response)
    show({ onQuote: quote })
    await press(today, /^引用$/, 1)
    expect(quote).toHaveBeenCalledTimes(1) // 読みが届く前は受ける
    await slow.open(json(ordinary('架空計画', { hasLaterVisits: true })))
    expect(today().textContent).toContain('本日、この受付より後の受付があります')
    now += 80
    await press(today, /^引用$/, 1)
    expect(quote).toHaveBeenCalledTimes(1)
    await press(today, /^引用$/, 0)
    expect(quote).toHaveBeenCalledTimes(2)
    now += 1100
    await press(today, /^引用$/, 1)
    expect(quote).toHaveBeenCalledTimes(3)
  })

  it.each<[string, Json, number]>([
    ['先の受付の中身が入った（下の前回の予診が動く）', answer([early({ cancelledPrescriptionCount: 1 })], { visit: [], records: [], rx: [] }), 0],
    ['注意も先の受付もない（何も動かない）', ordinary(), 1],
  ])('%s', async (_name, body, called) => {
    const quote = vi.fn()
    serve(first, () => json(body))
    show({ onQuote: quote })
    await seen(today, '時点の内容')
    await press(today, /^引用$/, 1)
    expect(quote).toHaveBeenCalledTimes(called)
  })
})
