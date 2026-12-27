// 実装前の受入テスト（#550 の E1、リスクA）：結び付けの取消の知らせに、その結果を載せた文書・記録の版と、「なぜ自分に出ているか」を出す。
// 正本：#550 の画面の設計 2節（文は写したもの）、docs/specs/documents.md 23節（23.2 の場面 R2・R13・R15・R19）。架空のデータだけを使う。
// 応答の形は LabReviewsEndpoints の知らせ（documentVersions・recordVersions・myInvolvement）から写した。窓に収まるか（DOC-V27）は web/e2e/record-version-print.e2e.ts。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PatientsEnvContext } from '../patients/env'
import { banner, held, json, nav, num7, openHistory, openPatient, p1, p2, record, screenText, settle, squeeze, start, type Json, type Server } from '../records/recordPrintKit.test'
import { LabPendingScreen } from './LabPendingScreen'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const me = { staffId: 'd-1', displayName: '架空 一郎' }
const other = { staffId: 'd-2', displayName: '架空 次郎' }

const doc = (documentId: string, over: Json = {}): Json => ({
  documentId, kind: 'referral', versionNumber: 1, finalizedBy: me, isCurrent: true, cancelled: false, draft: false, handoutPrinted: false, handedOver: false, lastHandedOverOn: null, copies: [], ...over,
})
const rec = (recordId: string, over: Json = {}): Json => ({
  recordId, versionId: `${recordId}-v1`, versionNumber: 1, recordType: 'physician_soap', serviceDate: '2026-12-10', finalizedBy: me, isCurrent: true, voided: false, copies: [], ...over,
})
const copy = (purpose: string, lastPrintedOn: string, myLastPrintedOn?: string | null): Json => ({ purpose, lastPrintedOn, ...(myLastPrintedOn === undefined ? {} : { myLastPrintedOn }) })

const remaining = (accessionNo: string, over: Json = {}): Json => ({
  reportId: `r-${accessionNo}`, linkNo: 1, sourceName: '架空検査センター', accessionNo, collectedOn: '2026-12-09', sameCollectedOn: true, sameOrder: false, method: 'auto', linkedAt: '2026-12-11T05:00:00Z', reviewState: 'reviewed',
  reviewedByMe: false, concernsMe: false, toldPatient: false, documentVersions: [], recordVersions: [], ...over,
})
const notice = (over: Json = {}, of: Json = p1): Json => ({
  hasSameKana: true, hasActiveIdentityLink: false, ...of, reportId: 'r-a', linkNo: 1, collectedOn: '2026-12-09', itemNames: 'HbA1c', reviewedAt: null, unlinkedAt: '2026-12-21T06:30:00Z', unlinkedBy: { staffId: 'c-1', displayName: '架空 美咲' }, unlinkReason: '架空の取消の理由',
  basis: 'this-report', myInvolvement: ['reviewed-or-instructed'], nowLinkedToThisPatient: false, remaining: [], followUps: [], documentVersions: [], recordVersions: [], ...over,
})

const pending = (notices: Json[]) => ({ totalCount: 0, urgentCount: 0, highlightAfterDays: null, highlightAfterDaysSource: 'default', items: [], unlinkNotices: notices, blockedCorrectionNotices: [] })
const count = { mine: 0, all: 0, reviewerInactive: 0, unlinkNotices: 1, blockedCorrectionNotices: 0 }

/** 知らせの文字と、［確かめたと記録する］の窓の、スクロールする区画の文字・その外の文字。 */
async function show(n: Json) {
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => json(String(input).startsWith('/api/lab-reviews/pending/count') ? count : pending([n]))))
  render(<PatientsEnvContext.Provider value={{ onUnauthorized: vi.fn(), onForbidden: vi.fn() }}><LabPendingScreen initialScope="notices" onOpenReport={() => undefined} onChanged={vi.fn()} /></PatientsEnvContext.Provider>)
  const el = (await screen.findByText('結び付けを取り消した結果')).closest<HTMLElement>('[role="status"]')!
  const text = squeeze(el.textContent)
  const buttons = within(el).getAllByRole('button').map((b) => b.textContent)
  fireEvent.click(within(el).getByRole('button', { name: '確かめたと記録する' }))
  const d = await screen.findByRole('dialog')
  const region = squeeze(within(d).getByRole('region', { name: '確かめる知らせ' }).textContent)
  return { text, buttons, region, outside: squeeze(d.textContent).replace(region, '') }
}

/** 並べた文が、この順に1回ずつ以上出る。 */
function expectInOrder(text: string, parts: readonly string[]) {
  let from = 0
  for (const p of parts) {
    const at = text.indexOf(squeeze(p), from)
    expect(at, `「${p}」が、この順に出ない：${text}`).toBeGreaterThanOrEqual(0)
    from = at + squeeze(p).length
  }
}

const HEAD = 'この結果を載せた文書・記録'
const UNREAD = 'この結果を載せた文書・記録を読み込めませんでした。ないとは限りません。'

describe('#550 E1 DOC-V27（知らせと窓の文。窓に収まるかは通し試験）：渡した・刷った版の並び', () => {
  const docs = [
    doc('none'),
    doc('draft', { kind: 'other', draft: true, finalizedBy: null }),
    doc('handout', { kind: 'care_plan', versionNumber: 3, handoutPrinted: true }),
    doc('copied', { isCurrent: false, copies: [copy('referral', '2026-12-18')] }),
    doc('both', { kind: 'referral', versionNumber: 2, handedOver: true, lastHandedOverOn: '2026-12-15', copies: [copy('disclosure_request', '2026-12-16'), copy('other', '2026-12-19')] }),
    doc('handed', { kind: 'care_plan', handedOver: true, lastHandedOverOn: '2026-12-17' }),
  ]
  const handed = '療養計画書 第1版（最新）　確定 架空 一郎　患者に渡した（最後 2026/12/17）'
  const copied = '紹介状 第1版（訂正済み）　確定 架空 一郎　写しを刷った（紹介・情報提供　最後 2026/12/18）。患者に渡した記録はありません'
  const handout = '療養計画書 第3版（最新）　確定 架空 一郎　渡すために刷った。渡した記録はありません'
  const draft = '下書き（確定していません）'

  it('取り消した報告の版：「誰がいつ取り消したか」の次に、見出しと、1版1行で、渡した → 写しを刷った → 渡すために刷った → 下書き → 印刷の記録がない版（畳む。名前は下の試験）の順に出す。両方の版は、渡したことと、目的ごとの写しを並べる。確かめの窓では、スクロールする区画の中に同じ並びを出す', async () => {
    const { text, region, outside } = await show(notice({ documentVersions: docs, recordVersions: [rec('r-none', { serviceDate: '2026-12-01' })] }))
    expect(text).toMatch(/この結果を載せた文書・記録（\d+件）/)
    for (const t of [text, region]) {
      expectInOrder(t, [handed, copied, handout, draft, '印刷の記録がない版 2件（取り消した後の印刷は数えていません）'])
      expect(t).toContain(squeeze('紹介状 第2版（最新）　確定 架空 一郎'))
      expect(t).toContain(squeeze('患者に渡した（最後 2026/12/15）'))
      expect(t).toContain(squeeze('写しを刷った（開示の求め　最後 2026/12/16）'))
      expect(t).toContain(squeeze('写しを刷った（その他　最後 2026/12/19）'))
      // 記録がないことを「出ていない」「渡していない」と言い切らない
      expect(t).not.toMatch(/外に出ていない|外に出ていません|渡していません|刷っていません/)
    }
    expectInOrder(text, ['結び付けを取り消しました（理由：架空の取消の理由）', HEAD, handed])
    // 渡した記録のある版の行に「渡した記録はありません」が付かない（出るのは copied と handout の2行だけ）
    expect(text.split('渡した記録はありません')).toHaveLength(3)
    expect(outside).not.toContain(squeeze(HEAD))
    expect(outside).not.toContain(squeeze('第1版（最新）'))
  })

  // PR #1282 の臨床安全 R1：取り消した報告の copies は、取り消した後に確かめて刷った写しと、結び付け直した後に刷った紙を数えない（6.7）。畳む行が「印刷の記録がない」とだけ書くと、紙が外に出ていないと読まれる。
  it('#550 E2a HZ-589 畳む行の名前：取り消した報告の版は、取り消した結び付けでの印刷だけを数えたことを書く。全部の印刷を数える、残っている報告の版は今の文のまま', async () => {
    const { text, region } = await show(notice({ recordVersions: [rec('r-none')], remaining: [remaining('SPC-4102', { recordVersions: [rec('r-x'), rec('r-y')] })] }))
    for (const t of [text, region]) {
      expect(t).toContain(squeeze('取り消した結び付けでの印刷の記録がない版 1件（取り消した後の印刷は数えていません）'))
      expect(t).toContain(squeeze('印刷の記録がない版 2件'))
      expect(t).not.toContain(squeeze('版 2件（取り消した後の'))
      expect(t.split(squeeze('取り消した結び付けでの印刷の記録がない版'))).toHaveLength(2)
    }
  })

  it('記録の版：種類・記録の日付・版・状態・確定した人と、目的・最後の日・自分の日を出す。自分が刷っていなければ「あなたは」を出さない', async () => {
    const { text, region } = await show(notice({
      myInvolvement: ['reviewed-or-instructed', 'record-printed'],
      recordVersions: [rec('r-1', { copies: [copy('referral', '2026-12-18', '2026-12-16')] }), rec('r-2', { serviceDate: '2026-12-03', isCurrent: false, finalizedBy: other, copies: [copy('disclosure_request', '2026-12-17', null)] })],
    }))
    for (const t of [text, region]) {
      expect(t).toContain(squeeze(`${HEAD}（2件）`))
      expect(t).toContain(squeeze('診察の記録 2026/12/10 第1版（最新）　確定 架空 一郎　写しを刷った（紹介・情報提供　最後 2026/12/18、あなたは 2026/12/16）'))
      expect(t).toContain(squeeze('診察の記録 2026/12/03 第1版（訂正済み）　確定 架空 次郎　写しを刷った（開示の求め　最後 2026/12/17）'))
    }
  })

  it('知らない目的の符号は、「不明な目的（符号）」と出し、ほかの目的に読み替えない', async () => {
    const { text } = await show(notice({ recordVersions: [rec('r-1', { copies: [copy('insurer_request', '2026-12-18', null)] })] }))
    expect(text).toContain(squeeze('写しを刷った（不明な目的（insurer_request）　最後 2026/12/18）'))
  })

  it('残っている報告の版は、その報告の行の中に出す（どの検体の結果を載せた紙かを取り違えない）', async () => {
    const { text, region } = await show(notice({
      documentVersions: [doc('a', { kind: 'care_plan', handedOver: true, lastHandedOverOn: '2026-12-17' })],
      remaining: [
        remaining('SPC-4102', { recordVersions: [rec('r-x', { serviceDate: '2026-12-05', copies: [copy('other', '2026-12-14', null)] })] }),
        remaining('SPC-4103', { documentVersions: [doc('y', { versionNumber: 7, handedOver: true, lastHandedOverOn: '2026-12-13' })] }),
      ],
    }))
    const rows = ['受付番号 SPC-4102', '診察の記録 2026/12/05 第1版', '受付番号 SPC-4103', '紹介状 第7版（最新）']
    // 知らせでは取り消した報告が先、窓では残っている報告が先（今の並びのまま）。どちらも、取り消した報告の版は「誰がいつ取り消したか」の次
    expectInOrder(text, ['架空 美咲が 2026/12/21 15:30 に結び付けを取り消しました', handed, ...rows])
    expectInOrder(region, [...rows, '取消：架空 美咲', handed])
    expect(text.split(squeeze(`${HEAD}（1件）`))).toHaveLength(4)
  })

  it.each([
    ['取り消した報告の文書', { documentVersions: undefined }],
    ['取り消した報告の記録', { recordVersions: undefined }],
    ['残っている報告の両方', { remaining: [remaining('SPC-4102', { documentVersions: undefined, recordVersions: undefined })] }],
  ] as const)('項目がない（%s）：「なし」と読ませず、読み込めなかったことを出す（窓でも、スクロールする区画の中に）', async (_, over) => {
    const { text, region } = await show(notice(over))
    expect(text.split(squeeze(UNREAD))).toHaveLength(2)
    expect(region).toContain(squeeze(UNREAD))
  })

  it('空の並びなら、見出しも「読み込めませんでした」も出さず、患者を開くボタンも出さない', async () => {
    const { text, region, buttons } = await show(notice({ remaining: [remaining('SPC-4102')] }))
    for (const t of [text, region]) expect(t).not.toContain(squeeze(HEAD))
    expect(buttons.filter((b) => /患者を開いて/.test(b ?? ''))).toEqual([])
  })

  it('訂正の連絡の文は、渡した紙・写しにも触れる（知らせと確かめの窓）', async () => {
    const { text, outside } = await show(notice())
    expect(text).toContain(squeeze('患者に伝えたことや、渡した紙・写しがあれば、訂正の連絡が要るかを判断してください。'))
    expect(outside).toContain(squeeze('患者に伝えたことや、渡した紙・写しがあれば、訂正の連絡が要るかを判断してから記録してください。'))
  })
})

describe('#550 E1 DOC-V28 なぜ自分に出ているか：していないことを「した」と書かない（R2・R13・R15・R19）', () => {
  const printedA = (on: string, mine: string | null, id = 'r-1') => rec(id, { copies: [copy('referral', on, mine)] })
  const PRINTED_A = 'あなたは、この結果を引用した記録を印刷しました（紹介・情報提供　2026/12/18）。'
  const PRINTED_X = 'あなたは、受付番号 SPC-4102 の結果を引用した記録を印刷しました（紹介・情報提供　2026/12/18）。この結果と同じ検体かもしれない結果です。'
  const INSTRUCTED = 'あなたは、この結果がこの患者に結び付いていたとき（前の結び付けを含みます）に、確認したか、対応を指示しました。'
  const GENERIC = 'この結果に関わる医師として、あなたに出しています。'
  /** 確認・指示をしたと読める文。 */
  const REVIEWED = /確認したか、対応を指示しました|を確認しています|に対応を指示しています|に確認済みにした結果です/
  const PRINTED = /引用した記録を印刷しました/

  it('R2・R15 の C（刷っただけの医師）：印刷したことだけを出し、確認・指示したとは書かない', async () => {
    const { text, region } = await show(notice({ myInvolvement: ['record-printed'], recordVersions: [printedA('2026-12-18', '2026-12-18')] }))
    for (const t of [text, region]) {
      expect(t).toContain(squeeze(PRINTED_A))
      expect(t).not.toMatch(REVIEWED)
      expect(t).not.toContain(squeeze(GENERIC))
    }
  })

  it('R13（残っている報告を引用した記録だけを刷った医師）：どの受付番号の結果かと、同じ検体かもしれないことを書き、この結果を引用した・確認したとは書かない', async () => {
    const x = remaining('SPC-4102', { recordVersions: [printedA('2026-12-18', '2026-12-18')] })
    const { text, region } = await show(notice({ basis: 'remaining-report', myInvolvement: ['record-printed'], remaining: [x] }))
    for (const t of [text, region]) {
      expect(t).toContain(squeeze(PRINTED_X))
      expect(t).not.toContain(squeeze('この結果を引用した記録を印刷しました'))
      expect(t).not.toMatch(REVIEWED)
    }
  })

  it('取り消した報告と残っている報告の両方の記録を刷った医師：両方の文を出す', async () => {
    const x = remaining('SPC-4102', { recordVersions: [printedA('2026-12-18', '2026-12-18', 'r-x')] })
    const { text, region } = await show(notice({ myInvolvement: ['record-printed'], recordVersions: [printedA('2026-12-18', '2026-12-18')], remaining: [x] }))
    for (const t of [text, region]) expectInOrder(t, [PRINTED_A, PRINTED_X])
  })

  it('R15 の B（確認・指示だけ。刷ったのは別の医師）：今の文のまま。印刷したとは書かない', async () => {
    const { text, region } = await show(notice({ recordVersions: [printedA('2026-12-18', null)] }))
    for (const t of [text, region]) {
      expect(t).toContain(squeeze(INSTRUCTED))
      expect(t).not.toMatch(PRINTED)
    }
  })

  it('R19（ほかの医師も刷った）：「なぜ自分に」の日は、最後に刷られた日でなく、自分が刷った日', async () => {
    const { text } = await show(notice({ myInvolvement: ['record-printed'], recordVersions: [printedA('2026-12-20', '2026-12-18')] }))
    expect(text).toContain(squeeze(PRINTED_A))
    expect(text).not.toContain(squeeze('印刷しました（紹介・情報提供　2026/12/20）'))
  })

  it('自分が確認した日時があり、刷ってもいる：確認の文 → 印刷の文の順', async () => {
    const { text, region } = await show(notice({ reviewedAt: '2026-12-11T03:00:00Z', myInvolvement: ['reviewed-or-instructed', 'record-printed'], recordVersions: [printedA('2026-12-18', '2026-12-18')] }))
    for (const t of [text, region]) expectInOrder(t, ['あなたが 2026/12/11 12:00 に確認済みにした結果です。', PRINTED_A])
  })

  it('残っている報告だけを確認し、取り消した報告を引用した記録を刷った医師（basis は this-report、reviewedAt は null）：「この結果を確認したか指示した」と言い切らない。符号の並びが逆でも同じ', async () => {
    for (const myInvolvement of [['reviewed-or-instructed', 'record-printed'], ['record-printed', 'reviewed-or-instructed']]) {
      const { text, region } = await show(notice({ myInvolvement, recordVersions: [printedA('2026-12-18', '2026-12-18')], remaining: [remaining('SPC-4102', { reviewedByMe: true, concernsMe: true })] }))
      expectInOrder(text, ['あなたは、この結果か、下の報告を、確認したか、対応を指示しました。', PRINTED_A])
      expectInOrder(region, ['あなたは、この結果か、残っている報告を、確認したか、対応を指示しました。', PRINTED_A])
      for (const t of [text, region]) expect(t).not.toContain(squeeze(INSTRUCTED))
      cleanup()
    }
  })

  it('自分の印刷が2つ以上：最も新しいものと「ほか N件」', async () => {
    const { text } = await show(notice({ myInvolvement: ['record-printed'], recordVersions: [printedA('2026-12-14', '2026-12-14', 'r-1'), printedA('2026-12-18', '2026-12-18', 'r-2'), printedA('2026-12-12', '2026-12-12', 'r-3')] }))
    expect(text).toContain(squeeze('あなたは、この結果を引用した記録を印刷しました（紹介・情報提供　2026/12/18'))
    expect(text).toContain('ほか2件')
    expect(text.split(squeeze('この結果を引用した記録を印刷しました'))).toHaveLength(2)
  })

  it.each([['空', []], ['知らない値だけ', ['document-something']]] as const)('%s：関わる医師として出していることだけを書き、確認・指示・印刷をしたとは書かない', async (_, myInvolvement) => {
    const { text, region } = await show(notice({ myInvolvement: [...myInvolvement] }))
    for (const t of [text, region]) {
      expect(t).toContain(squeeze(GENERIC))
      expect(t).not.toMatch(REVIEWED)
      expect(t).not.toMatch(PRINTED)
    }
  })
})

describe('#550 E1 ［患者を開いて過去の記録を見る］：知らせの患者を開く（HZ-007 のうち、この入口だけ）', () => {
  const OPEN = '患者を開いて過去の記録を見る'
  const serve = (server: Server, notices: Json[]) => {
    server.extra = (c) => (c.path === '/api/lab-reviews/pending/count' ? json(count) : c.path === '/api/lab-reviews/pending' ? json(pending(notices)) : undefined)
  }
  const world = () => [record('r-1'), record('r-2', { patient: p2, encounterId: 'enc-2' })]
  const cited = { recordVersions: [rec('r-2')] }

  async function openNotices(notices: Json[]) {
    const server = start(world())
    serve(server, notices)
    await openHistory(p1)
    fireEvent.click(nav().getByRole('button', { name: /^知らせ/ }))
    await screen.findAllByText('結び付けを取り消した結果')
    return server
  }

  it('知らせに1つだけ出る（版が複数でも、取り消した報告と残っている報告の両方にあっても）。押すと、その知らせの患者の過去の記録が開く。開いていた患者の記録は出ない', async () => {
    const server = await openNotices([notice({ recordVersions: [rec('r-2'), rec('r-2b')], remaining: [remaining('SPC-4102', { recordVersions: [rec('r-2c')] })] }, p2)])
    const buttons = screen.getAllByRole('button', { name: OPEN })
    expect(buttons).toHaveLength(1)
    fireEvent.click(buttons[0]!)
    await screen.findByRole('heading', { level: 1, name: new RegExp(`過去の記録：${p2.name}`) })
    await waitFor(() => expect(screenText()).toContain('r-2の訴え'))
    expect(banner().textContent).toContain(num7(p2))
    expect(screenText()).not.toContain('r-1の訴え')
    expect(server.calls.filter((c) => c.path === '/api/record-history/p-2')).toHaveLength(1)
  })

  it('知らせが2人分：押した知らせの患者が開く', async () => {
    await openNotices([notice(cited, p2), notice({ ...cited, reportId: 'r-b', recordVersions: [rec('r-1')] }, p1)])
    const buttons = screen.getAllByRole('button', { name: OPEN })
    expect(buttons).toHaveLength(2)
    const own = buttons.find((b) => b.closest('[role="status"]')?.textContent?.includes(num7(p1)) || b.closest('[role="status"]')?.textContent?.includes(p1.name))
    fireEvent.click(own!)
    await screen.findByRole('heading', { level: 1, name: new RegExp(`過去の記録：${p1.name}`) })
    expect(banner().textContent).toContain(num7(p1))
  })

  it('患者の読みが遅れている間に別の患者を開いたら、後から届いても画面も患者も入れ替わらない', async () => {
    const server = await openNotices([notice(cited, p2)])
    const wait = held()
    server.detailRead = (id) => (id === 'p-2' ? wait.reply() : undefined)
    fireEvent.click(screen.getByRole('button', { name: OPEN }))
    await waitFor(() => expect(wait.waiting()).toBe(1))
    await openPatient(p1)
    await wait.release(server.detail(p2))
    await settle()
    expect(banner().textContent).toContain(num7(p1))
    expect(banner().textContent).not.toContain(num7(p2))
    expect(screenText()).not.toContain('r-2の訴え')
  })
})
