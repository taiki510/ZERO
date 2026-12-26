// #1145（HZ-528・HZ-555）：同じ検体かもしれない別の報告の取消を、検査結果を読む画面（LX・LR・LC・LP・過去の記録）で知らせること。実装者が書いた試験。
// 文と置き場は #1145 の【画面の設計】、番号（LI-V23 など）はその6節の表（docs/specs/lab-results-import.md 13.12）。報告の画面（LM3）と取消の窓（LC2）は
// ../labMatching/remainingResend.test.tsx。架空の患者・架空の検査会社・架空の検査だけを使う。
// 偽の応答の項目名と符号は、サーバーのコードから写した（LabResultsEndpoints.Review.cs・LabResultsEndpoints.Links.cs・LabReportTimeline.cs）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { HistoryScreen } from '../records/HistoryScreen'
import { LabPendingScreen, type OpenLabReport } from './LabPendingScreen'
import { LabResultsExam } from './LabResultsExam'
import { LabResultsScreen } from './LabResultsScreen'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, '')
const text = () => squeeze(document.body.textContent)

const p1 = { patientId: 'p-1', patientNumber: '0000101', name: '架空 春子', nameKana: 'カクウ ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: false, hasActiveIdentityLink: false }
const misaki = { staffId: 'c-1', displayName: '架空 美咲' }
const source = { sourceId: 'src-a', code: 'KKC', name: '架空検査センター' }

const ELSEWHERE = '同じ検体かもしれない別の報告の結び付けが、この患者から取り消されています。'
const BEFORE = 'この報告は、前にこの患者との結び付けが取り消され、結び付け直されています。'
const MARK = '別の報告で結び付けの取消あり'
const RETAKEN = '採り直した正しい検体のこともあります。'
const BLOCKED = '取り込めていない訂正あり'

/** 7.7 の previousUnlinks[] の1件。 */
const undone = (n: number, over: Json = {}): Json => ({
  linkId: `lk-${n}`, sourceName: '架空検査センター', accessionNo: `SPC-410${n}`, collectedOn: '2026-12-20', sameCollectedOn: true, sameOrder: true,
  unlinkedAt: `2026-12-21T06:3${n}:00Z`, unlinkedBy: misaki, byMe: false, reason: `架空の理由${n}`, nowLinkedToThisPatient: false, sameReport: false, ...over,
})

type Rep = { id: string; collectedOn: string; marked?: boolean; blocked?: boolean; previousUnlinks?: Json[]; manual?: boolean; outside?: boolean }
const x: Rep = { id: 'r-x', collectedOn: '2026-12-20' }

const value = (r: Rep): Json => ({
  resultId: `res-${r.id}`, versionNumber: 1, itemCode: 'HBA1C', itemName: 'HbA1c', valueText: '7.6', valueNumeric: 7.6, unit: '%', referenceLow: '4.6', referenceHigh: '6.2', referenceText: null,
  referenceComparison: 'above', labFlag: '', correctionState: 'none',
})
const blockedMark = (r: Rep) => (r.blocked === true ? { latestRejectedAt: '2026-12-22T00:12:00Z', reason: 'item-missing', count: 1 } : null)
const table = (reports: Rep[]): Json => ({
  patientId: 'p-1', pendingCount: reports.length,
  series: reports.length === 0 ? [] : [{
    sourceId: 'src-a', itemCode: 'HBA1C', itemName: 'HbA1c', unit: '%', otherUnitSeries: [],
    points: reports.map((r) => ({ ...value(r), reportId: r.id, collectedOn: r.collectedOn, blockedCorrection: blockedMark(r), sameSpecimenUnlinked: r.marked === true })),
  }],
  reports: reports.map((r) => ({
    reportId: r.id, collectedOn: r.collectedOn, reportedOn: r.collectedOn, source, link: { linkNo: 1 }, reviewState: 'pending', correctionState: 'none', blockedCorrection: blockedMark(r),
    sameSpecimenUnlinked: r.marked === true, hasUrgentFlag: false, hasOutOfReference: r.outside === true,
  })),
})
const detail = (r: Rep): Json => ({
  patientId: 'p-1', reportId: r.id, accessionNo: `ACC-${r.id}`, source, collectedOn: r.collectedOn, reportedOn: r.collectedOn, reviewState: 'pending', correctionState: 'none',
  blockedCorrections: r.blocked === true ? [{ rejectionId: 'rej-1', rejectedAt: '2026-12-22T00:12:00Z', reason: 'item-missing' }] : [], orderedTests: [], items: [value(r)],
  links: [{
    linkNo: 1, patientId: 'p-1', method: r.manual === true ? 'manual' : 'auto', differingFields: [], reason: r.manual === true ? '検査会社に確かめた' : null, linkedBy: misaki, linkedAt: '2026-12-21T07:00:00Z',
    reviewer: { staffId: 'd-1', displayName: '架空 一郎' }, unlink: null, reviews: [], sameSpecimenUnlinked: r.marked === true,
    // 並びがないのは、照合を受け持たない職員（管理栄養士）への応答
    ...(r.previousUnlinks === undefined ? {} : { previousUnlinks: r.previousUnlinks, sameSpecimenLinks: [] }),
  }],
})

/** 7.1 は今の world の報告、7.2 はその報告。 */
function serve(world: { reports: Rep[] }) {
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input)
    if (url.startsWith('/api/patients/p-1/lab-results')) return json(table(world.reports))
    const r = world.reports.find((w) => url === `/api/lab-reports/${w.id}`)
    return r === undefined ? json({ status: 404 }, 404) : json(detail(r))
  }))
}
const patient = p1 as unknown as PatientDetail
const inEnv = (ui: React.ReactNode) => render(<PatientsEnvContext.Provider value={{ onUnauthorized: vi.fn(), onForbidden: vi.fn() }}>{ui}</PatientsEnvContext.Provider>)
const settle = () => act(async () => {
  await new Promise((r) => setTimeout(r, 30))
})

async function showLX(r: Rep, ...others: Rep[]) {
  serve({ reports: [r, ...others] })
  inEnv(<LabResultsExam patient={patient} canConfirm />)
  return screen.findByRole('article')
}
async function showLR(r: Rep, onCheckLink?: () => void) {
  serve({ reports: [r] })
  inEnv(<LabResultsScreen patient={patient} canConfirm onCheckLink={onCheckLink} />)
  return screen.findByRole('article')
}
/** 知らせの囲み（注意）。 */
const box = (within_: HTMLElement, head: string) => within(within_).getByText(head).closest<HTMLElement>('[role="status"]')!
/** 閉じた details の中を除いた、見えている文字。 */
function shown(el: HTMLElement): string {
  const copy = el.cloneNode(true) as HTMLElement
  for (const d of copy.querySelectorAll('details:not([open])')) for (const c of [...d.children]) if (c.tagName !== 'SUMMARY') c.remove()
  return squeeze(copy.textContent)
}
const order = (t: string, parts: string[]) => parts.map((p) => t.indexOf(squeeze(p)))
const expectInOrder = (t: string, parts: string[]) => {
  const at = order(t, parts)
  expect(at.every((n) => n >= 0), `${parts.filter((_, i) => at[i]! < 0).join('／')} がない：${t}`).toBe(true)
  expect(at).toEqual([...at].sort((a, b) => a - b))
}

describe('HZ-528・LI-V27：別の報告で結び付けの取消がある印を、値を読む場所のすべてに出す。取り込めていない訂正もあれば両方出す', () => {
  const both: Rep = { ...x, marked: true, blocked: true, previousUnlinks: [undone(1)] }
  const count = (el: Element, part: string) => squeeze(el.textContent).split(squeeze(part)).length - 1

  it('LX：報告の並び・報告の見出し・件数の行（訂正の行の下の別の行。日付を押すとその報告が開く）', async () => {
    const newer: Rep = { id: 'r-new', collectedOn: '2026-12-21', previousUnlinks: [] }
    await showLX(newer, both)
    const list = screen.getByRole('list', { name: '報告の並び' })
    const row = within(list).getAllByRole('listitem').find((l) => l.textContent.includes('2026/12/20'))!
    expect([count(row, BLOCKED), count(row, MARK)]).toEqual([1, 1])
    expectInOrder(squeeze(row.textContent), [BLOCKED, MARK])
    expect(within(list).getAllByRole('listitem').find((l) => l.textContent.includes('2026/12/21'))!.textContent).toContain('印なし')
    const lines = screen.getAllByText(/1件（/).filter((e) => e.tagName === 'P').map((e) => squeeze(e.textContent))
    expect(lines).toEqual([`${BLOCKED}1件（12/20）`, `${MARK}1件（12/20）`])
    fireEvent.click(within(screen.getAllByText(/1件（/).filter((e) => e.tagName === 'P')[1]!).getByRole('button', { name: '12/20' }))
    await waitFor(() => expect(screen.getByRole('article').textContent).toContain('ACC-r-x'))
    const head = screen.getByRole('article').querySelector('header')!
    expect([count(head, BLOCKED), count(head, MARK)]).toEqual([1, 1])
  })

  it('LX の「これまで」：訂正の印を置き換えず、両方を日付の括弧の中に出す', async () => {
    const older: Rep = { ...both, id: 'r-old', collectedOn: '2026-10-17' }
    serve({ reports: [{ id: 'r-new', collectedOn: '2026-12-21', previousUnlinks: [] }, older] })
    inEnv(<LabResultsExam patient={patient} canConfirm />)
    await screen.findByRole('article')
    fireEvent.click(within(screen.getByRole('list', { name: '報告の並び' })).getByRole('button', { name: /2026\/12\/21/ }))
    await waitFor(() => expect(text()).toContain('これまで：'))
    expect(squeeze(screen.getByText(/これまで：/).textContent)).toContain(`7.6%（10/17。${BLOCKED}。${MARK}）`)
  })

  it('この印だけのとき、「印なし」と出さない（LX・LP・過去の記録）', async () => {
    await showLX({ ...x, marked: true, previousUnlinks: [undone(1)] })
    const row = within(screen.getByRole('list', { name: '報告の並び' })).getByRole('listitem')
    expect(row.textContent).toContain(MARK)
    expect(row.textContent).not.toContain('印なし')
  })

  it('LR：表の列の見出し・ます・報告の見出し', async () => {
    const report = await showLR(both)
    const t = screen.getByRole('table', { name: '検査結果の時系列' })
    for (const el of [within(t).getAllByRole('columnheader')[1]!, within(t).getByRole('cell'), report.querySelector('header')!]) expect([count(el, BLOCKED), count(el, MARK)]).toEqual([1, 1])
  })

  it.each([[true], [false]])('LP の行の「印」と、過去の記録の行（取り込めていない訂正もある：%s）', async (blocked) => {
    const marks = { hasUrgentFlag: false, hasOutOfReference: false, blockedCorrection: blocked ? blockedMark(both) : null, sameSpecimenUnlinked: true, reviewState: 'pending', correctionState: 'none', collectedOn: '2026-12-20', reportedOn: '2026-12-21', sourceName: source.name, itemNames: 'HbA1c' }
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input)
      if (url.startsWith('/api/lab-reviews/pending/count')) return json({ mine: 1, all: 1, reviewerInactive: 0, unlinkNotices: 0, blockedCorrectionNotices: 0 })
      if (url.startsWith('/api/lab-reviews/pending'))
        return json({ totalCount: 1, urgentCount: 0, highlightAfterDays: null, highlightAfterDaysSource: 'default', unlinkNotices: [], blockedCorrectionNotices: [], items: [{ ...p1, ...marks, reportId: 'r-x', linkNo: 1, pendingSince: '2026-12-21T00:30:00Z', pendingDays: 1, overdue: false, reviewer: null, reviewedByMe: false }] })
      if (url.startsWith('/api/record-history/p-1'))
        return json({ patientId: 'p-1', truncated: false, otherDrafts: [], records: [], otherItems: [{ patientId: 'p-1', reportId: 'r-x', linkNo: 1, recordType: 'lab-report', profession: 'physician', status: 'finalized', clinicalAt: '2026-12-19T15:00:00Z', ...marks }] })
      return json({ status: 404 }, 404)
    }))
    inEnv(<LabPendingScreen initialScope="mine" onOpenReport={vi.fn()} onChanged={vi.fn()} />)
    const row = (await within(await screen.findByRole('table')).findAllByRole('row'))[1]!
    expect([count(row, BLOCKED), count(row, MARK), count(row, '印なし')]).toEqual([blocked ? 1 : 0, 1, 0])
    cleanup()
    render(<HistoryScreen patient={patient} accessReason={null} />)
    const item = await waitFor(() => {
      const found = document.querySelector('[data-lab-report-id="r-x"]')
      expect(found).not.toBeNull()
      return found!
    })
    expect([count(item, BLOCKED), count(item, MARK), count(item, '印なし')]).toEqual([blocked ? 1 : 0, 1, 0])
  })
})

describe('HZ-528・LI-V24：取消の囲みの文（LX・LR・LC）', () => {
  it('LR：どの報告を・だれが・いつ・なぜと、次にすることを、値より前に出す。［結び付けを確かめる］は囲みの最後に1つだけ', async () => {
    const check = vi.fn()
    const report = await showLR({ ...x, marked: true, previousUnlinks: [undone(1)] }, check)
    const b = box(report, ELSEWHERE)
    expectInOrder(squeeze(b.textContent), [
      ELSEWHERE, '受付番号 SPC-4101 架空検査センター 採取 2026/12/20（この結果と採取日・検査の指示が同じ）。架空 美咲が 2026/12/21 15:31 に取り消しました。', '理由：架空の理由1', RETAKEN,
      'この患者の検体でないと確かめられたら、［結び付けを確かめる］を開いて、この報告の結び付けを取り消してください。分からないときは検査会社に問い合わせてください。', '結び付けを確かめる',
    ])
    expect(b.compareDocumentPosition(within(report).getByRole('list')) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    expect(b.closest('header')).toBeNull()
    expect(within(report).getAllByRole('button', { name: '結び付けを確かめる' })).toHaveLength(1)
    fireEvent.click(within(b).getByRole('button', { name: '結び付けを確かめる' }))
    expect(check).toHaveBeenCalledWith('r-x')
  })

  it('同じものは真のものだけを書き、偽のほうを「違う」と書かない', async () => {
    const report = await showLR({ ...x, marked: true, previousUnlinks: [undone(1, { sameOrder: false }), undone(2, { sameCollectedOn: false })] })
    const t = squeeze(box(report, ELSEWHERE).textContent)
    expect(t).toContain('（この結果と採取日が同じ）')
    expect(t).toContain('（この結果と検査の指示が同じ）')
    expect(t).not.toContain('違')
  })

  it('当たる取消がない報告では、囲みを出さず、［結び付けを確かめる］は結び付けの行に残る', async () => {
    const report = await showLR({ ...x, previousUnlinks: [] }, vi.fn())
    expect(squeeze(report.textContent)).not.toMatch(/取り消されています|結び付けの取消あり/)
    expect(within(report).getAllByRole('button', { name: '結び付けを確かめる' })).toHaveLength(1)
  })

  it('LX：疑いの1文と「確かめてください」だけを出し、理由の全文と道順は閉じた中に置く。結び付け直しの太字は外に出す', async () => {
    const long = `${'長'.repeat(200)}\n二行目`
    const report = await showLX({ ...x, marked: true, previousUnlinks: [undone(1, { nowLinkedToThisPatient: true, reason: long })] })
    const b = box(report, ELSEWHERE)
    const relinked = '受付番号 SPC-4101 の報告は、その後、この患者に結び付け直されています。'
    expect(shown(b)).toBe(squeeze(`注意：${ELSEWHERE}この患者の検体かを確かめてください。${relinked}取消の理由と、次にすることを読む`))
    expect(within(b).getByText(relinked).tagName).toBe('STRONG')
    const inside = b.querySelector('details')!
    expect(within(inside).getByText((_, el) => el?.textContent === long)).toBeTruthy()
    expectInOrder(squeeze(inside.textContent), ['架空 美咲が 2026/12/21 15:31 に取り消しました。', RETAKEN, '左の列の［検査結果］でこの報告を開き、［結び付けを確かめる］から取り消してください。'])
    expect(within(report).queryByText(/理由の全文を読む/)).toBeNull()
  })

  it.each(['LX', 'LR'] as const)('%s：同じ報告を結び付け直したものだけのとき、別の報告とも、採り直した検体とも書かない', async (where) => {
    const only: Rep = { ...x, previousUnlinks: [undone(1, { sameReport: true, nowLinkedToThisPatient: true, byMe: true })] }
    const report = where === 'LX' ? await showLX(only) : await showLR(only)
    const t = squeeze(box(report, BEFORE).textContent)
    expect(t).toContain('あなたが2026/12/2115:31に取り消しました。')
    expect(t).not.toMatch(/受付番号|別の報告|採り直した|その後、/)
    expect(squeeze(report.textContent)).not.toContain(MARK)
  })

  it('2件以上：別の報告で結び付け直されていないもの → 結び付け直されているもの → 同じ報告、それぞれ新しい順。先頭だけを外に、次にすることは1回', async () => {
    const list = [undone(1, { sameReport: true, nowLinkedToThisPatient: true }), undone(2, { nowLinkedToThisPatient: true }), undone(3), undone(4)]
    const report = await showLR({ ...x, marked: true, previousUnlinks: list })
    const b = box(report, ELSEWHERE)
    expect(shown(b)).toContain('SPC-4104')
    expect(shown(b)).not.toMatch(/SPC-410[123]/)
    expect(shown(b)).toContain('ほか3件の取消を読む')
    const all = squeeze(b.textContent)
    expectInOrder(all, ['SPC-4104', '架空の理由4', 'SPC-4103', '架空の理由3', 'SPC-4102', '架空の理由2', '受付番号 SPC-4102 の報告は、その後、この患者に結び付け直されています。', BEFORE, '架空の理由1', RETAKEN])
    expect(all.split(RETAKEN)).toHaveLength(2)
    expect(all).not.toContain('SPC-4101')
  })

  it('取消の中身が返らない職員（応答に previousUnlinks がない）：事実と「医師に確かめてください」だけを出し、開く所もボタンも出さない', async () => {
    const report = await showLR({ ...x, marked: true })
    const b = box(report, ELSEWHERE)
    expect(squeeze(b.textContent)).toBe(squeeze(`注意：${ELSEWHERE}この患者の結果として説明する前に、医師に確かめてください。`))
    expect(b.querySelector('details, button')).toBeNull()
  })

  it('LC：囲みと、手で結び付けた理由の行を、スクロールする「確認する値」の先頭に置く（患者とボタンを押し出さない）', async () => {
    await showLR({ ...x, marked: true, manual: true, previousUnlinks: [undone(1)] })
    fireEvent.click(screen.getByRole('button', { name: '確認済みにする' }))
    const d = await screen.findByRole('dialog', { name: '検査結果を確認済みにする' })
    const region = within(d).getByRole('region', { name: '確認する値' })
    expectInOrder(squeeze(region.textContent), [ELSEWHERE, '架空の理由1', `${RETAKEN}この患者の検体か分からないときは、［やめる］で閉じて、検査会社に問い合わせてください。`, '結び付け：手で結び付けた（理由：検査会社に確かめた。', 'この報告の 1項目の値を確認済みにします。'])
    expect(squeeze(d.textContent).split(squeeze('結び付け：手で結び付けた'))).toHaveLength(2)
    expect(within(region).queryByRole('button')).toBeNull()
  })
})

describe('HZ-528・LI-V23：長い理由（LR・LC）は、途中で切らずに「開いて全文を読む」形にする', () => {
  const of = (n: number) => `謎\n${'謎'.repeat(n - 6)}ではない`
  it.each([['LR'], ['LC']])('%s：60字は全部出る。61字は一部も出ず、開くと改行も含めて全文が読める', async (where) => {
    for (const n of [60, 61]) {
      const reason = of(n)
      expect(reason).toHaveLength(n)
      const report = await showLR({ ...x, marked: true, previousUnlinks: [undone(1, { reason })] })
      if (where === 'LC') fireEvent.click(screen.getByRole('button', { name: '確認済みにする' }))
      const b = box(where === 'LC' ? await screen.findByRole('dialog') : report, ELSEWHERE)
      expect(within(b).getByText((_, el) => el?.tagName === 'SPAN' && el.textContent === reason && el.children.length === 0)).toBeTruthy()
      if (n === 60) {
        expect(shown(b)).toContain(`理由：${squeeze(reason)}`)
        expect(b.querySelector('details')).toBeNull()
      } else {
        expect(shown(b)).not.toMatch(/謎|ではない|理由：/)
        // ブラウザの details・summary なので、キーボードでも開ける
        expect(within(b).getByText('理由の全文を読む（61字）').tagName).toBe('SUMMARY')
      }
      cleanup()
    }
  })
})

describe('HZ-555・LI-V26（ほかの報告がない場合を含む）：渡された報告が、もうこの患者の結果にないとき', () => {
  const GONE = '選んだ結果は、もうこの患者の結果ではありません（結び付けが変わりました）。別の報告は開いていません。'
  const CHOOSE = '表の列の見出し（採取日）を選ぶと、報告を開きます。'

  it('ほかの報告がない：空の文の上にそのことを出し、報告を選ぶよう書かない。フォーカスを移す。［読み直す］の後も残る', async () => {
    serve({ reports: [] })
    inEnv(<LabResultsScreen patient={patient} canConfirm initialReportId="r-x" />)
    await screen.findByText('この患者の検査結果はありません。')
    const check = () => {
      expectInOrder(text(), [GONE, 'この患者の検査結果はありません。'])
      expect(text()).not.toContain(CHOOSE)
      expect(squeeze(document.activeElement?.textContent)).toContain(squeeze(GONE))
      expect(document.activeElement).not.toBe(document.body)
      expect(screen.queryByRole('article')).toBeNull()
    }
    await waitFor(check)
    const again = screen.getByRole('button', { name: '読み直す' })
    again.focus()
    fireEvent.click(again)
    await settle()
    await waitFor(check)
  })

  it('ほかの報告がある：どれも開かず、［読み直す］でも開かない。職員が選ぶと開いて知らせが消える', async () => {
    const other: Rep = { id: 'r-other', collectedOn: '2026-12-10', previousUnlinks: [] }
    serve({ reports: [other] })
    inEnv(<LabResultsScreen patient={patient} canConfirm initialReportId="r-x" />)
    const check = () => {
      expect(text()).toContain(squeeze(GONE + CHOOSE))
      expect(squeeze(document.activeElement?.textContent)).toContain(squeeze(GONE))
      expect(screen.queryByRole('article')).toBeNull()
    }
    await waitFor(check)
    fireEvent.click(screen.getByRole('button', { name: '読み直す' }))
    await settle()
    await waitFor(check)
    fireEvent.click(screen.getByRole('button', { name: '2026/12/10' }))
    expect((await screen.findByRole('article')).textContent).toContain('ACC-r-other')
    expect(text()).not.toContain(squeeze(GONE))
  })

  it('渡された報告が表にあれば今までどおり開く。渡されなければ、いちばん新しい報告を開く', async () => {
    const reports: Rep[] = [{ id: 'r-new', collectedOn: '2026-12-21', previousUnlinks: [] }, { ...x, previousUnlinks: [] }]
    for (const [initial, opens] of [['r-x', 'ACC-r-x'], [undefined, 'ACC-r-new']] as const) {
      serve({ reports })
      inEnv(<LabResultsScreen patient={patient} canConfirm initialReportId={initial} />)
      expect((await screen.findByRole('article')).textContent).toContain(opens)
      expect(text()).not.toContain(squeeze(GONE))
      cleanup()
    }
  })
})

describe('HZ-528・LI-V24：医師への取消の知らせと、確かめたと記録する窓（LP）', () => {
  const remaining = (n: number, over: Json = {}): Json => ({
    reportId: `r-x${n}`, linkNo: 1, sourceName: '架空検査センター', accessionNo: `SPC-730${n}`, collectedOn: '2026-12-20', sameCollectedOn: true, sameOrder: false, method: 'auto', linkedAt: '2026-12-21T05:00:00Z', reviewState: 'pending', reviewedByMe: false, concernsMe: false, toldPatient: false, ...over,
  })
  const notice = (over: Json = {}): Json => ({
    ...p1, reportId: 'r-a', linkNo: 1, collectedOn: '2026-12-20', itemNames: 'HbA1c', reviewedAt: null, unlinkedAt: '2026-12-21T06:30:00Z', unlinkedBy: misaki, unlinkReason: '架空の取消の理由', basis: 'this-report',
    nowLinkedToThisPatient: false, remaining: [], followUps: [], ...over,
  })
  async function showNotice(n: Json) {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) =>
      String(input).startsWith('/api/lab-reviews/pending/count')
        ? json({ mine: 0, all: 0, reviewerInactive: 0, unlinkNotices: 1, blockedCorrectionNotices: 0 })
        : json({ totalCount: 0, urgentCount: 0, highlightAfterDays: null, highlightAfterDaysSource: 'default', items: [], unlinkNotices: [n], blockedCorrectionNotices: [] })))
    const opened: OpenLabReport[] = []
    inEnv(<LabPendingScreen initialScope="notices" onOpenReport={(t) => opened.push(t)} onChanged={vi.fn()} />)
    const el = (await screen.findByText('結び付けを取り消した結果')).closest<HTMLElement>('[role="status"]')!
    const dialog = async () => {
      fireEvent.click(within(el).getByRole('button', { name: '確かめたと記録する' }))
      return screen.findByRole('dialog')
    }
    return { el, opened, dialog }
  }
  const TELL = '患者に伝えたことや、渡した紙・写しがあれば、訂正の連絡が要るかを判断し'
  const mine = { reviewState: 'reviewed', reviewedByMe: true, concernsMe: true }

  it.each([
    ['this-report・残りなし', { reviewedAt: '2026-12-21T03:00:00Z' }, 'あなたが 2026/12/21 12:00 に確認済みにした結果です。', 'この結果をもとに', 'この結果をもとに'],
    ['this-report・残りあり', { reviewedAt: '2026-12-21T03:00:00Z', remaining: [remaining(1)] }, 'あなたが 2026/12/21 12:00 に確認済みにした結果です。', 'この結果や下の報告の結果をもとに', 'この結果や残っている報告の結果をもとに'],
    ['remaining-report・残りを確認した', { basis: 'remaining-report', remaining: [remaining(1), remaining(2, mine)] }, 'あなたは、この報告でなく、下の報告を確認しています。', '下の報告の結果をもとに', '残っている報告の結果をもとに'],
    ['remaining-report・残りに指示した', { basis: 'remaining-report', remaining: [remaining(1, { concernsMe: true })] }, 'あなたは、この報告でなく、下の報告に対応を指示しています。', '下の報告の結果をもとに', '残っている報告の結果をもとに'],
  ] as const)('%s：なぜ自分に出ているかと、どの結果をもとに伝えたことかを書き分ける（知らせと窓）', async (_n, over, why, told, toldInDialog) => {
    const { el, dialog } = await showNotice(notice(over))
    expect(squeeze(el.textContent)).toContain(squeeze(why))
    expect(squeeze(el.textContent)).toContain(squeeze(`${told}${TELL}てください。`))
    if (over !== undefined && 'basis' in over) expect(squeeze(el.textContent)).not.toContain('確認済みにした結果です')
    const d = await dialog()
    const region = within(d).getByRole('region', { name: '確かめる知らせ' })
    expect(squeeze(region.textContent)).toContain(squeeze(why.replace('下の報告', '残っている報告')))
    expect(squeeze(region.textContent)).toContain('架空の取消の理由')
    // 「元に戻せません」と伝えたことの文は、スクロールする区画の外（いつも見える所）に置く
    expect(region.textContent).not.toContain('元に戻せません')
    // 自分が関わる報告があれば、記録で止めが外れることを、2つの文の間に書く（#1169。文の中身は specimenDoubtNotice.acceptance.test.tsx）
    const outside = squeeze(d.textContent).replace(squeeze(region.textContent), '')
    const release = 'の結果への対応を、担当が対応済みにできるようになります。'
    const concerned = 'basis' in over
    expect(outside.includes(release)).toBe(concerned)
    expectInOrder(outside, ['記録すると、この知らせは消え、元に戻せません。', ...(concerned ? [release] : []), `${toldInDialog}${TELL}てから記録してください。`])
    expect(d.textContent).not.toContain('下の報告')
  })

  // #1199：前の結び付けだけに関わった医師にも知らせが出る。reviewedByMe・concernsMe・reviewedAt は今の（取り消した）結び付けだけの値なので、どれも当たらない
  const REVIEWED = '下の報告を確認しています。'
  const INSTRUCTED = '下の報告に対応を指示しています。'
  const EARLIER_REMAINING = '下の報告が前にこの患者に結び付いていたときに、確認したか、対応を指示しました。'
  const EARLIER_THIS = 'あなたは、この結果がこの患者に結び付いていたとき（前の結び付けを含みます）に、確認したか、対応を指示しました。'
  it.each([
    ['残っている報告を、今の結び付けで確認した', { basis: 'remaining-report', remaining: [remaining(1), remaining(2, mine)] }, REVIEWED],
    ['残っている報告に、今の結び付けで対応を指示した', { basis: 'remaining-report', remaining: [remaining(1), remaining(2, { concernsMe: true })] }, INSTRUCTED],
    ['残っている報告に、前の結び付けでだけ関わった（ほかの医師が確認済み）', { basis: 'remaining-report', remaining: [remaining(1), remaining(2, { reviewState: 'reviewed' })] }, EARLIER_REMAINING],
    ['取り消した報告を、取り消した結び付けでは確認していない（前の結び付けだけに関わった）', { basis: 'this-report', reviewedAt: null }, EARLIER_THIS],
  ] as const)('HZ-528・HZ-589：なぜ自分に出ているかの分け（知らせの一覧と窓）：%s', async (_n, over, why) => {
    const { el, dialog } = await showNotice(notice(over))
    const region = within(await dialog()).getByRole('region', { name: '確かめる知らせ' })
    for (const [place, others] of [[el, '下の報告'], [region, '残っている報告']] as const) {
      const text = squeeze(place.textContent)
      for (const one of [REVIEWED, INSTRUCTED, EARLIER_REMAINING, EARLIER_THIS]) expect(text.includes(squeeze(one.replace('下の報告', others))), one).toBe(one === why)
      // 前の結び付けでの確認を、今の確認と読ませない（別の患者の値かもしれない報告を、開かずに済ませない）
      expect(text.includes('あなたが確認')).toBe(why === REVIEWED)
      expect(text).not.toContain('確認済みにした結果です')
    }
  })

  // #1169（PR #1204 のコード M1・画面 U1）。止めは、関わる医師の1人が記録すれば外れ、ほかの関わる医師の知らせは残る。応答からは、もう外れたかが分からない
  it('HZ-546・HZ-572：自分が残していても、ほかの関わる医師が記録すれば担当が対応済みにできることを書き、「残している間は止まる」と言い切らない。自分が関わらない報告は、「今は」自分の記録では変わらないと書く', async () => {
    const { el, dialog } = await showNotice(notice({ basis: 'remaining-report', remaining: [remaining(1, mine), remaining(2)] }))
    expectInOrder(squeeze(el.textContent), [
      '［結び付けを確かめる］から取り消してください。',
      'まだ判断できないときは、記録せずに残してください。',
      '担当が対応済みにできないのは、この結果に関わる医師の誰かが記録するまでです。',
      'ほかの医師が記録すると、あなたが残していても、対応済みにできるようになります。',
    ])
    expect(squeeze(el.textContent)).not.toContain('残している間')
    const region = within(await dialog()).getByRole('region', { name: '確かめる知らせ' })
    for (const place of [el, region]) {
      expect(squeeze(place.textContent).split('この報告への対応は、今は、あなたの記録では変わりません。')).toHaveLength(2) // SPC-7302 の1件だけ
      expect(squeeze(place.textContent)).not.toContain('この報告への対応は、あなたの記録では')
    }
  })

  it('残っている報告を1件ずつ、状態の3つの文で出し、押すとその患者のその報告を開く。［確かめたと記録する］は同じ行に置かない', async () => {
    const { el, opened, dialog } = await showNotice(notice({
      basis: 'remaining-report',
      remaining: [remaining(1, mine), remaining(2, { reviewState: 'reviewed', collectedOn: '2026-12-19', sameCollectedOn: false, sameOrder: true }), remaining(3, { reviewState: 'pending-corrected', reviewedByMe: true, collectedOn: '2026-12-18' }), remaining(4, { collectedOn: '2026-12-17' })],
    }))
    const HEAD = '同じ検体かもしれない別の報告が、この患者に結び付いたままです（4件）。'
    const rows = [
      '受付番号 SPC-7301 架空検査センター 採取 2026/12/20（取り消した結果と採取日が同じ）。確認済み（あなたが確認）。', '受付番号 SPC-7302 架空検査センター 採取 2026/12/19（取り消した結果と検査の指示が同じ）。確認済み。',
      '受付番号 SPC-7303 架空検査センター 採取 2026/12/18（取り消した結果と採取日が同じ）。未確認（訂正あり）。', '受付番号 SPC-7304 架空検査センター 採取 2026/12/17（取り消した結果と採取日が同じ）。未確認。',
    ]
    expectInOrder(squeeze(el.textContent), [HEAD, ...rows, `${RETAKEN}結果を開いて確かめ、この患者の検体でなければ、［結び付けを確かめる］から取り消してください。`, TELL])
    const open = within(el).getByRole('button', { name: '受付番号 SPC-7302 の結果を開く' })
    const ack = within(el).getByRole('button', { name: '確かめたと記録する' })
    expect(within(ack.parentElement!).getAllByRole('button')).toEqual([ack])
    fireEvent.click(open)
    expect(opened).toEqual([expect.objectContaining({ patientId: 'p-1', reportId: 'r-x2', name: p1.name })])
    const region = within(await dialog()).getByRole('region', { name: '確かめる知らせ' })
    expectInOrder(squeeze(region.textContent), [HEAD, ...rows, '検査：採取 2026/12/20', '取消：架空 美咲 2026/12/21 15:30（理由：架空の取消の理由）'])
    expect(within(region).queryByRole('button')).toBeNull()
  })

  it.each([[true], [false]])('結び付け直されているか（%s）：いまも結び付いている患者を「前の患者」と言わない', async (now) => {
    const { el, dialog } = await showNotice(notice({ reviewedAt: '2026-12-21T03:00:00Z', nowLinkedToThisPatient: now }))
    const relinked = 'その後、この患者に結び付け直されています。取り違えの疑いが解けたとは限りません。'
    expect(squeeze(el.textContent).includes('前の患者：')).toBe(!now)
    expect(squeeze(el.textContent)).toContain('患者：患者ID0000101')
    expect(squeeze(el.textContent).includes(squeeze(relinked))).toBe(now)
    const d = await dialog()
    expect(squeeze(d.textContent).includes(squeeze(relinked))).toBe(now)
    expect(squeeze(d.textContent)).toContain(now ? '取り消した結び付けの患者です。' : '前の患者（結び付けを取り消す前の患者）です。')
  })
})
