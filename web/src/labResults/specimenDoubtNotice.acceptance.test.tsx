// #1169（リスクA。HZ-572）の受入テスト（画面）のうち、医師の取消の知らせと、確かめたと記録する窓（FS-12）。実装より先に、実装者とは別に qa が書いた。
// 設計：#1169 の【画面の設計】5節（文は写したもの）、docs/specs/lab-result-followups.md 6.6b の8（remaining[] に concernsMe・toldPatient を足す）。架空のデータだけを使う。
// 窓の大きさに収まるか（LI-V22）は通し試験 web/e2e/lab-specimen-doubt.e2e.ts。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PatientsEnvContext } from '../patients/env'
import { LabPendingScreen } from './LabPendingScreen'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, '')

const p1 = { patientId: 'p-1', patientNumber: '0000101', name: '架空 春子', nameKana: 'カクウ ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: false, hasActiveIdentityLink: false }

/** 6.6b の8 の形。n が受付番号の末尾（1 → SPC-7301）。 */
const remaining = (n: number, concernsMe: boolean, toldPatient: boolean): Json => ({
  reportId: `r-x${n}`, linkNo: 1, sourceName: '架空検査センター', accessionNo: `SPC-730${n}`, collectedOn: '2026-12-20', sameCollectedOn: true, sameOrder: false, method: 'auto', linkedAt: '2026-12-21T05:00:00Z',
  reviewState: 'reviewed', reviewedByMe: concernsMe, concernsMe, toldPatient,
})
const noticeOf = (rows: Json[]): Json => ({
  ...p1, reportId: 'r-a', linkNo: 1, collectedOn: '2026-12-20', itemNames: 'HbA1c', reviewedAt: '2026-12-21T03:00:00Z', unlinkedAt: '2026-12-21T06:30:00Z', unlinkedBy: { staffId: 'c-1', displayName: '架空 美咲' },
  unlinkReason: '架空の取消の理由', basis: 'this-report', nowLinkedToThisPatient: false, remaining: rows, followUps: [],
})

async function show(rows: Json[]) {
  const posts: string[] = []
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    if (init?.method === 'POST') {
      posts.push(url)
      return json({}, 201)
    }
    return url.startsWith('/api/lab-reviews/pending/count')
      ? json({ mine: 0, all: 0, reviewerInactive: 0, unlinkNotices: 1, blockedCorrectionNotices: 0 })
      : json({ totalCount: 0, urgentCount: 0, highlightAfterDays: null, highlightAfterDaysSource: 'default', items: [], unlinkNotices: [noticeOf(rows)], blockedCorrectionNotices: [] })
  }))
  render(<PatientsEnvContext.Provider value={{ onUnauthorized: vi.fn(), onForbidden: vi.fn() }}><LabPendingScreen initialScope="notices" onOpenReport={() => undefined} onChanged={vi.fn()} /></PatientsEnvContext.Provider>)
  const el = (await screen.findByText('結び付けを取り消した結果')).closest<HTMLElement>('[role="status"]')!
  const openDialog = async () => {
    fireEvent.click(within(el).getByRole('button', { name: '確かめたと記録する' }))
    const d = await screen.findByRole('dialog')
    const region = within(d).getByRole('region', { name: '確かめる知らせ' })
    const outside = squeeze(d.textContent).replace(squeeze(region.textContent), '') // スクロールしない所の文
    return { dialog: d, region, outside, record: within(d).getByRole('button', { name: '記録する' }) as HTMLButtonElement }
  }
  return { el, openDialog, posts }
}

const TOLD = '患者に伝えた記録があります。'
const NOT_MINE = 'この報告への対応は、今は、あなたの記録では変わりません。'
const HOLD = 'まだ判断できないときは、記録せずに残してください。担当が対応済みにできないのは、この結果に関わる医師の誰かが記録するまでです。ほかの医師が記録すると、あなたが残していても、対応済みにできるようになります。'
const LAST = '記録すると、この知らせは消え、元に戻せません。'
const OPENS = (who: string) => `${who} の結果への対応を、担当が対応済みにできるようになります。`
const UNDO = 'この患者の検体でなければ、記録の前に［やめる］で閉じ、その結果を開いて［結び付けを確かめる］から取り消してください。'
const RETELL = (who: string) => `${who} の結果は、患者に伝えた記録があります。伝え直しが要るかを判断してから記録してください。`
const LEAVES = (who: string) => `記録すると、${who} の対応済みの対応は、担当の一覧の先頭に出なくなります。`
const ALWAYS = '患者に伝えたことや、渡した紙・写しがあれば、訂正の連絡が要るかを判断してから記録してください。'
const UNREAD = '残っている報告への対応を読み込めていません。［やめる］で閉じ、［一覧を読み直す］を押してください。'

/** その受付番号の行（次の行の始まりまで）の文字。 */
function rowText(container: HTMLElement, n: number): string {
  const text = squeeze(container.textContent)
  const from = text.indexOf(`受付番号SPC-730${n}架空検査センター採取`)
  expect(from, `SPC-730${n} の行`).toBeGreaterThanOrEqual(0)
  const next = text.indexOf('架空検査センター採取', from + `受付番号SPC-730${n}架空検査センター採取`.length)
  const end = text.indexOf('採り直した正しい検体', from)
  return text.slice(from, next >= 0 ? next : end >= 0 ? end : undefined)
}

describe('FS-12・HZ-572 医師の知らせと、確かめたと記録する窓：どの報告に何が起きるかを、受付番号で分けて書く（5節。組は concernsMe・toldPatient）', () => {
  it.each([
    ['(真・真)(偽・偽)', [remaining(2, true, true), remaining(3, false, false)], { opens: '受付番号 SPC-7302', retell: '受付番号 SPC-7302', leaves: '受付番号 SPC-7302' }],
    ['(真・偽)(偽・真)', [remaining(2, true, false), remaining(3, false, true)], { opens: '受付番号 SPC-7302', retell: '受付番号 SPC-7303', leaves: null }],
    ['すべて concernsMe 偽', [remaining(2, false, true), remaining(3, false, false)], { opens: null, retell: '受付番号 SPC-7302', leaves: null }],
    ['すべて偽', [remaining(2, false, false), remaining(3, false, false)], { opens: null, retell: null, leaves: null }],
    ['残り3件とも真', [remaining(2, true, true), remaining(3, true, true), remaining(4, true, true)], { opens: '受付番号 SPC-7302 ほか 2件', retell: '受付番号 SPC-7302 ほか 2件', leaves: '受付番号 SPC-7302 ほか 2件' }],
  ] as const)('%s', async (_name, rows, who) => {
    const { el, openDialog, posts } = await show([...rows])
    const concerned = rows.some((r) => r.concernsMe === true)
    expect(squeeze(el.textContent).includes(squeeze(HOLD))).toBe(concerned)
    if (concerned) expect(squeeze(el.textContent).indexOf(squeeze(HOLD))).toBeGreaterThan(squeeze(el.textContent).indexOf('［結び付けを確かめる］から取り消してください。'))

    const { dialog, region, outside, record } = await openDialog()
    for (const place of [el, region]) {
      for (const r of rows) {
        const text = rowText(place, Number(String(r.accessionNo).at(-1)))
        expect([text.includes(squeeze(TOLD)), text.includes(squeeze(NOT_MINE))], `${String(r.accessionNo)} の行`).toEqual([r.toldPatient, !r.concernsMe])
      }
    }

    const parts = [LAST, ...(who.opens === null ? [] : [OPENS(who.opens) + UNDO]), ...(who.retell === null ? [] : [RETELL(who.retell)]), ...(who.leaves === null ? [] : [LEAVES(who.leaves)]), ALWAYS]
    const at = parts.map((p) => outside.indexOf(squeeze(p)))
    expect(parts.filter((_, i) => at[i]! < 0), outside).toEqual([])
    expect(at).toEqual([...at].sort((a, b) => a - b))
    // 当てはまらない文は、どの受付番号でも出さない
    expect([outside.includes('担当が対応済みにできるようになります'), outside.includes(squeeze(TOLD)), outside.includes('担当の一覧の先頭に出なくなります')]).toEqual([who.opens !== null, who.retell !== null, who.leaves !== null])
    // 取り下げを案内せず、記録がないことを「伝えていません」と言い切らない。止めは関わる医師の1人の記録で外れるので、「残している間」は止まるとも書かない（PR #1204 のコード M1・画面 U1）
    expect(squeeze(el.textContent) + squeeze(dialog.textContent)).not.toMatch(/取り下げ|伝えていません|残している間/)
    expect(record.disabled).toBe(false)
    expect(posts).toEqual([])
  })

  it.each([
    ['concernsMe がない', 'concernsMe'],
    ['toldPatient がない', 'toldPatient'],
  ])('%s応答：止めを外す記録だと知らせないまま記録させない（［記録する］を押せず、読み直しを案内する）', async (_name, field) => {
    const lacking = remaining(3, true, true)
    delete lacking[field]
    const { openDialog, posts } = await show([remaining(2, false, false), lacking])
    const { outside, record, dialog } = await openDialog()
    expect(outside).toContain(squeeze(UNREAD))
    expect(outside).not.toMatch(/担当が対応済みにできるようになります|担当の一覧の先頭に出なくなります/)
    expect(record.disabled).toBe(true)
    fireEvent.click(record)
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(posts).toEqual([])
  })

  it('残っている報告がない知らせでは、今までどおりで、何も足さない', async () => {
    const { el, openDialog } = await show([])
    expect(squeeze(el.textContent)).not.toContain(squeeze(HOLD))
    const { outside, record } = await openDialog()
    expect(outside).toContain(squeeze(LAST))
    expect(outside).not.toMatch(/受付番号|読み込めていません/)
    expect(record.disabled).toBe(false)
  })
})
