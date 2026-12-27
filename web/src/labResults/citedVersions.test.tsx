// 取消の知らせ・確かめの窓に出す、その結果を載せた文書・記録の版（#550 の E1 の画面の設計の追記、documents.md 23節）の、実装者の試験。架空のデータだけ。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PatientsEnvContext } from '../patients/env'
import { held, json, nav, openHistory, p1, p2, record, settle, start } from '../records/recordPrintKit.test'
import { LabPendingScreen, type OpenPatientHistory } from './LabPendingScreen'

type Json = Record<string, unknown>
const by = { staffId: 'd-1', displayName: '架空 一郎' }
const doc = (over: Json = {}): Json => ({ documentId: 'd', kind: 'care_plan', versionNumber: 2, finalizedBy: by, isCurrent: true, cancelled: false, draft: false, handoutPrinted: true, handedOver: true, lastHandedOverOn: '2026-12-17', copies: [], ...over })
const rec = (over: Json = {}): Json => ({ recordId: 'r', versionId: 'r-v2', versionNumber: 2, recordType: 'physician_soap', serviceDate: '2026-12-10', finalizedBy: by, isCurrent: true, voided: false, copies: [{ purpose: 'referral', lastPrintedOn: '2026-12-18', myLastPrintedOn: null }], ...over })
const remaining = (over: Json = {}): Json => ({
  reportId: 'r-x', sourceName: '架空検査センター', accessionNo: 'SPC-4102', collectedOn: '2026-12-09', sameCollectedOn: true, sameOrder: false, method: 'auto', reviewState: 'reviewed', reviewedByMe: false, concernsMe: false, toldPatient: false, documentVersions: [], recordVersions: [], ...over,
})
const notice = (over: Json): Json => ({
  patientId: 'p-1', patientNumber: '101', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1958-03-14', age: 68, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false, reportId: 'r-a', linkNo: 1, collectedOn: '2026-12-09', itemNames: 'HbA1c', reviewedAt: null,
  unlinkedAt: '2026-12-21T06:30:00Z', unlinkedBy: { staffId: 'c-1', displayName: '架空 美咲' }, unlinkReason: null, basis: 'this-report', myInvolvement: ['reviewed-or-instructed'], nowLinkedToThisPatient: false, remaining: [], documentVersions: [], recordVersions: [], ...over,
})
const PAPER = '取消の前に刷った紙には、「取消」と出ていません。'
const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s/g, '')

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

/** 知らせと、［確かめたと記録する］の窓の、スクロールする区画。 */
async function show(over: Json, onOpenHistory?: (t: OpenPatientHistory) => void): Promise<HTMLElement[]> {
  const list = { totalCount: 0, urgentCount: 0, highlightAfterDays: null, highlightAfterDaysSource: 'default', items: [], unlinkNotices: [notice(over)], blockedCorrectionNotices: [] }
  const count = { mine: 0, all: 0, reviewerInactive: 0, unlinkNotices: 1, blockedCorrectionNotices: 0 }
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => new Response(JSON.stringify(String(input).includes('/count') ? count : list), { status: 200, headers: { 'Content-Type': 'application/json' } })))
  render(
    <PatientsEnvContext.Provider value={{ onUnauthorized: vi.fn(), onForbidden: vi.fn() }}>
      <LabPendingScreen initialScope="notices" onOpenReport={() => undefined} onChanged={() => undefined} onOpenHistory={onOpenHistory} />
    </PatientsEnvContext.Provider>,
  )
  const el = (await screen.findByText('結び付けを取り消した結果')).closest<HTMLElement>('[role="status"]')!
  fireEvent.click(within(el).getByRole('button', { name: '確かめたと記録する' }))
  return [el, within(await screen.findByRole('dialog')).getByRole('region', { name: '確かめる知らせ' })]
}
const lineOf = (area: HTMLElement) => {
  const lines = within(area).getAllByRole('listitem')
  expect(lines).toHaveLength(1)
  return lines[0]!
}

describe('#550 E1 documents.md 23節：取り消した版を「最新」と出さない', () => {
  const places: [string, (over: Json) => Json, RegExp][] = [
    ['取り消した報告の文書', (over) => ({ documentVersions: [doc({ ...over, cancelled: true })] }), /患者に渡した（最後2026\/12\/17）/],
    ['取り消した報告の記録', (over) => ({ recordVersions: [rec({ ...over, voided: true })] }), /写しを刷った（紹介・情報提供最後2026\/12\/18）/],
    ['残っている報告の文書', (over) => ({ remaining: [remaining({ documentVersions: [doc({ ...over, cancelled: true })] })] }), /患者に渡した（最後2026\/12\/17）/],
    ['残っている報告の記録', (over) => ({ remaining: [remaining({ recordVersions: [rec({ ...over, voided: true })] })] }), /写しを刷った（紹介・情報提供最後2026\/12\/18）/],
  ]
  it.each(places)('%s：取り消した最後の版（isCurrent は真のまま）は「第2版」のすぐ後に取消の札が出て、「最新」と出ない。渡した・刷った事実は残る', async (_, over, fact) => {
    for (const area of await show(over({ isCurrent: true }))) {
      const line = lineOf(area)
      expect(line.querySelector('[data-state="voided"]')?.textContent).toContain('取消')
      expect(squeeze(line.textContent)).toMatch(/第2版取消確定架空一郎/)
      expect(line.textContent).not.toMatch(/最新|訂正済み/)
      expect(squeeze(line.textContent)).toMatch(fact)
    }
  })

  it.each(places)('%s：取り消した古い版は、取消の札と「（訂正済み）」の両方を出す', async (_, over) => {
    for (const area of await show(over({ isCurrent: false }))) expect(squeeze(lineOf(area).textContent)).toMatch(/第2版取消（訂正済み）/)
  })

  it('取り消していない版には、取消の札を出さない。状態の真偽が応答にない版は「最新」と読ませない', async () => {
    for (const area of await show({ recordVersions: [rec({ isCurrent: undefined })] })) {
      expect(lineOf(area).querySelector('[data-state="voided"]')).toBeNull()
      expect(lineOf(area).textContent).toContain('（状態を確かめられません）')
      expect(lineOf(area).textContent).not.toContain('最新')
    }
  })
})

describe('#550 E1 documents.md 23節：取消の前に刷った紙の注意', () => {
  it.each([
    ['渡した文書', { documentVersions: [doc({ cancelled: true })] }],
    ['渡すために刷った文書', { documentVersions: [doc({ cancelled: true, handedOver: false, lastHandedOverOn: null })] }],
    ['写しを刷った記録', { recordVersions: [rec({ voided: true })] }],
  ])('取り消した版に記録がある（%s）：並びの最後に1回だけ出す', async (_, over) => {
    for (const area of await show(over)) expect(squeeze(area.textContent).split(squeeze(PAPER))).toHaveLength(2)
  })

  it.each([
    ['取り消した版を、刷っても渡してもいない', { recordVersions: [rec({ voided: true, copies: [] })], documentVersions: [doc({ cancelled: true, handedOver: false, handoutPrinted: false, lastHandedOverOn: null })] }],
    ['刷ったのは、取り消していない版だけ', { recordVersions: [rec(), rec({ versionId: 'r-v1', voided: true, copies: [] })] }],
  ])('%s：出さない', async (_, over) => {
    for (const area of await show(over)) expect(squeeze(area.textContent)).not.toContain(squeeze(PAPER))
  })
})

describe('#550 E1 documents.md 23節：読めない並びと、患者を開く入口', () => {
  it.each([
    ['渡したかどうかが読めない', { documentVersions: [doc({ handedOver: undefined })] }],
    ['写しの並びがない', { recordVersions: [rec({ copies: undefined })] }],
  ])('%s：その並びを「印刷の記録がない」に入れず、読み込めなかったと出す', async (_, over) => {
    for (const area of await show(over)) {
      expect(squeeze(area.textContent)).toContain('この結果を載せた文書・記録を読み込めませんでした。ないとは限りません。')
      expect(area.textContent).not.toContain('印刷の記録がない版')
    }
  })

  it.each([
    ['取り消した記録が載っている', true, { recordVersions: [rec()], remaining: [remaining({ recordVersions: [rec({ voided: true })] })] }],
    ['取り消した記録がない', false, { recordVersions: [rec()] }],
  ])('［患者を開いて過去の記録を見る］は知らせの患者を渡し、%s ときは取消した記録も出すかを %s で渡す', async (_, withVoided, over) => {
    const opened = vi.fn()
    const [el] = await show(over, opened)
    fireEvent.click(within(el!).getByRole('button', { name: '患者を開いて過去の記録を見る', hidden: true }))
    expect(opened).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ patientId: 'p-1', name: '架空　太郎', withVoided }))
  })
})

describe('#550 E1 documents.md 20.10：紙が外に出た事実だけを太字にする', () => {
  const strongOf = (line: HTMLElement) => [...line.querySelectorAll('strong')].map((x) => squeeze(x.textContent))
  const copy = { purpose: 'referral', lastPrintedOn: '2026-12-18' }
  it.each([
    ['渡して、写しも刷った文書：2つとも太字', { documentVersions: [doc({ copies: [copy] })] }, ['患者に渡した（最後2026/12/17）', '写しを刷った（紹介・情報提供最後2026/12/18）']],
    ['写しを刷った記録', { recordVersions: [rec()] }, ['写しを刷った（紹介・情報提供最後2026/12/18）']],
    ['残っている報告の、写しを刷った記録', { remaining: [remaining({ recordVersions: [rec()] })] }, ['写しを刷った（紹介・情報提供最後2026/12/18）']],
    ['渡すために刷っただけの文書：太字にしない', { documentVersions: [doc({ handedOver: false, lastHandedOverOn: null })] }, []],
  ] as [string, Json, string[]][])('%s', async (_, over, strong) => {
    for (const area of await show(over)) {
      expect(strongOf(lineOf(area))).toEqual(strong)
      expect(squeeze(lineOf(area).textContent)).toContain('確定架空一郎')
    }
  })
})

describe('#550 E1 UI-7-6：［患者を開いて過去の記録を見る］の後のフォーカス', () => {
  async function press() {
    const server = start([record('r-1'), record('r-2', { patient: p2, encounterId: 'enc-2' })])
    const list = { totalCount: 0, urgentCount: 0, highlightAfterDays: null, highlightAfterDaysSource: 'default', items: [], unlinkNotices: [{ ...notice({ recordVersions: [rec()] }), ...p2 }], blockedCorrectionNotices: [] }
    server.extra = (c) =>
      c.path === '/api/lab-reviews/pending/count' ? json({ mine: 0, all: 0, reviewerInactive: 0, unlinkNotices: 1, blockedCorrectionNotices: 0 }) : c.path === '/api/lab-reviews/pending' ? json(list) : undefined
    await openHistory(p1)
    fireEvent.click(nav().getByRole('button', { name: /^知らせ/ }))
    const button = await screen.findByRole('button', { name: '患者を開いて過去の記録を見る' })
    const wait = held()
    server.detailRead = (id) => (id === p2.patientId ? wait.reply() : undefined)
    button.focus()
    fireEvent.click(button)
    await waitFor(() => expect(wait.waiting()).toBe(1))
    return { open: () => wait.release(server.detail(p2)) }
  }
  const heading = () => screen.findByRole('heading', { level: 1, name: new RegExp(`過去の記録：${p2.name}`) })

  it('押したボタンは画面と一緒に消えるので、「過去の記録：…」の見出しに移す（body に落とさない）', async () => {
    const { open } = await press()
    await open()
    const h = await heading()
    await waitFor(() => expect(document.activeElement).toBe(h))
  })

  it('待つ間に別の所へ移っていたら、奪わない', async () => {
    const { open } = await press()
    const elsewhere = nav().getByRole('button', { name: /患者を探す/ })
    elsewhere.focus()
    await open()
    await heading()
    await settle()
    expect(document.activeElement).toBe(elsewhere)
  })
})
