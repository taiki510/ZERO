// X.指示「次回の目安」の面と確定の帯（docs/specs/next-visit-guide.md 14.2・14.3・14.8。REQ-512）を、診察画面ごと偽の API で確かめる。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { Workspace } from '../shell/Workspace'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import { acceptedAt, doctor, encounterDetail, encounterRow, fakeApi, guideRead, haruko, haruko2, json, nutrition, otherDoctor, physician, prior, problem, removedVersion, serviceDate, setVersion, type Call } from './testkit'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

// 今日の受付の画面を確かめるので、時計を受付の日に合わせる（前の日の受付には「本日」と書かない。#1071）。待ちは実時間のまま
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-12T02:40:00Z') })
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

type Server = {
  /** 受付ごとの目安の読み（呼ぶたびに今の値を返す）。 */
  guide?: (encounterId: string) => unknown
  write?: (call: Call) => Response | Promise<Response>
  detail?: Record<string, unknown>
}

function server(s: Server = {}) {
  return fakeApi((call) => {
    const { url, method } = call
    if (url === '/api/encounters' && method === 'GET') return json({ serviceDate, serverNow: '2026-12-12T01:20:00Z', items: [encounterRow('e-1', haruko), encounterRow('e-2', haruko2)] })
    const m = /^\/api\/encounters\/(e-\d)(\/[^?]*)?/.exec(url)
    if (m === null) return undefined
    const id = m[1]!
    const p = id === 'e-1' ? haruko : haruko2
    switch (m[2]) {
      case undefined:
        return json(encounterDetail(id, p, s.detail))
      case '/records':
        return json({
          encounterId: id,
          patientId: p.patientId,
          finalizedVersions: [],
          myDrafts: [{ recordId: `r-${id}`, versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: acceptedAt, subjective: '架空の訴え', objective: '', assessment: '', plan: '' }],
          otherDrafts: [],
        })
      case '/prescriptions':
        return json({ encounterId: id, patientId: p.patientId, finalized: [], myDrafts: [], otherDrafts: [] })
      case '/next-visit-guide':
        return method === 'GET' ? json(s.guide?.(id) ?? guideRead(id)) : s.write?.(call)
      case '/next-visit-guide/remove':
        return s.write?.(call)
      default:
        return undefined
    }
  })
}

async function openExam(name: RegExp = /架空 春子/) {
  fireEvent.click(await screen.findByRole('row', { name }))
  fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '診察画面を開く' }))
  await screen.findByRole('heading', { name: /診察　対象：患者ID/ })
}
async function start() {
  render(<Workspace session={physician} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '受付一覧' }))
  await openExam()
  await screen.findByRole('tab', { name: /^次回の目安（/ })
  openTab()
}
const openTab = () => fireEvent.click(screen.getByRole('tab', { name: /^次回の目安/ }))
const pane = () => screen.getByRole('region', { name: /^次回の目安（本日 09:55 の受付）/ })
const recordFinalize = () => screen.getAllByRole('button', { name: '内容を確かめて確定する' }).find((b) => b.closest('footer') !== null)!
const band = () => recordFinalize().closest('footer')!
const enterWeeks = (weeks: string) => {
  fireEvent.click(within(pane()).getByRole('radio', { name: '何週間後' }))
  fireEvent.change(within(pane()).getByLabelText('週の数*'), { target: { value: weeks } })
}
const saveButton = () => within(pane()).getByRole('button', { name: '目安を保存する' })
const writes = (calls: Call[]) => calls.filter((c) => c.method !== 'GET' && c.url.includes('next-visit-guide'))

describe('REQ-512 次回の目安の面（14.2）', () => {
  it('未記録：決め方に既定がなく、タブ・見出し・帯に「未記録」と前の目安を出す（医療機関の受付ごと・前の受診の値を欄に入れない）', async () => {
    server({ guide: (id) => guideRead(id, { priorGuide: prior }) })
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    for (const r of within(pane()).getAllByRole('radio')) expect((r as HTMLInputElement).checked).toBe(false)
    expect(pane().textContent).toContain('前の目安：前回（11/14 糖尿病内科 架空 一郎）5週後 → 2026/12/19（土）')
    expect(pane().textContent).toContain('この受付で保存しなければ、前の目安で予約の有無を見ます。')
    expect(band().textContent).toContain('次回の目安：未記録（前の目安 2026/12/19 で予約を見ます）')
    expect(band().querySelector('[data-mark="caution"]')).toBeNull()
  })

  it('入力中→保存：入力中は帯とタブに「入力中」を注意の形で出し、開いている患者・受付・期間の数だけを送り、保存の後に目安と次の予約を並べる', async () => {
    let appointment: unknown = null
    const detail: Record<string, unknown> = {}
    const calls = server({
      guide: (id) => guideRead(id, { priorGuide: prior }),
      detail,
      write: () => {
        appointment = nutrition
        detail.nextAppointment = appointment
        return json({ guideId: 'g-1', currentVersionNumber: 1, version: setVersion({ memo: '架空のメモ' }), changed: true })
      },
    })
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    enterWeeks('4')
    expect(pane().textContent).toContain('→ 2027/01/09（土）')
    expect(screen.getByRole('tab', { name: '次回の目安（入力中）' })).toBeTruthy()
    expect(band().querySelector('[data-mark="caution"]')?.textContent).toBe('次回の目安：入力中（保存していない）')
    expect(pane().textContent).toContain('保存すると、前の目安に代わって、この目安で予約の有無を見ます。')
    const memo = within(pane()).getByLabelText('メモ')
    fireEvent.change(memo, { target: { value: '架空のメモ' } })
    // 日本語の変換を決める Enter では送らない
    fireEvent.keyDown(memo, { key: 'Enter', isComposing: true })
    expect(writes(calls)).toHaveLength(0)
    fireEvent.keyDown(memo, { key: 'Enter' })
    await within(pane()).findByText('次回の目安を保存しました（10:21）。')
    const sent = writes(calls)
    expect(sent).toHaveLength(1)
    expect(sent[0]!.url).toBe('/api/encounters/e-1/next-visit-guide')
    const { requestId, ...body } = sent[0]!.body!
    expect(typeof requestId).toBe('string')
    expect(body).toEqual({ patientId: 'p-1', expectedVersionNumber: null, basis: 'weeks', intervalCount: 4, memo: '架空のメモ' })
    expect(await within(pane()).findByText('2026/12/26（土）10:00 栄養指導（予約済み）')).toBeTruthy()
    expect(within(pane()).getByText('4週後 → 2027/01/09（土）')).toBeTruthy()
    // 帯の文とフォーカスは副作用で後から届くので待つ（lessons.md の #657・#715）
    await waitFor(() => expect(band().textContent).toContain('次回の目安：保存済み（4週後 2027/01/09）'))
    await waitFor(() => expect(document.activeElement).toBe(within(pane()).getByRole('heading', { name: /次回の目安（本日/ })))
  })

  it('足りない・範囲の外の値は送らずに欄の近くに出し、決め方を変えると前の欄の値を捨てる。月は月末に丸める', async () => {
    const calls = server({ guide: (id) => guideRead(id, { baseDate: '2026-11-30' }) })
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    fireEvent.click(saveButton())
    expect(within(pane()).getByText('決め方を選んでください')).toBeTruthy()
    enterWeeks('105')
    fireEvent.click(saveButton())
    expect(within(pane()).getByText('1〜104 の数字を入れてください')).toBeTruthy()
    // 最初の誤りの欄にフォーカスを移す（UI-6-5）
    expect(document.activeElement).toBe(within(pane()).getByLabelText('週の数*'))
    fireEvent.click(within(pane()).getByRole('radio', { name: '何か月後' }))
    const months = within(pane()).getByLabelText('月の数*') as HTMLInputElement
    expect(months.value).toBe('')
    fireEvent.change(months, { target: { value: '3' } })
    expect(pane().textContent).toContain('→ 2027/02/28（日）')
    fireEvent.click(within(pane()).getByRole('radio', { name: '日付' }))
    fireEvent.change(within(pane()).getByLabelText('目安の日*'), { target: { value: '20261130' } })
    fireEvent.click(saveButton())
    expect(within(pane()).getByText('受付の日（2026/11/30）より後の日にしてください')).toBeTruthy()
    expect(writes(calls)).toHaveLength(0)
  })

  it('409 next-visit-guide-changed：入れた値を残し、今の目安と記録した人を見せ、次の保存は読み直した版の番号で送る', async () => {
    let current: unknown = null
    let n = 0
    const calls = server({
      guide: (id) => guideRead(id, { guide: current }),
      write: () => {
        n += 1
        if (n === 1) {
          current = setVersion({ versionNumber: 3, intervalCount: 6, targetDate: '2027-01-23', recordedBy: otherDoctor, recordedAt: '2026-12-12T01:22:00Z' })
          return problem(409, 'next-visit-guide-changed', { currentVersionNumber: 3 })
        }
        return json({ guideId: 'g-1', currentVersionNumber: 4, version: setVersion({ versionNumber: 4 }), changed: true })
      },
    })
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    enterWeeks('4')
    fireEvent.click(saveButton())
    const alert = await within(pane()).findByRole('alert')
    await waitFor(() => expect(alert.textContent).toContain('今の目安：6週後 → 2027/01/23（土）（10:22 架空 三郎）'))
    // 入れた値は残る。いったん別の決め方の欄に変わっていない
    expect((await within(pane()).findByLabelText('週の数*') as HTMLInputElement).value).toBe('4')
    // フォーカスは body に落とさず、知らせに移す（UI-7-6）
    await waitFor(() => expect(document.activeElement).toBe(alert.parentElement))
    fireEvent.click(saveButton())
    await within(pane()).findByText(/次回の目安を保存しました/)
    const sent = writes(calls)
    expect(sent.map((c) => c.body!.expectedVersionNumber)).toEqual([null, 3])
    expect(sent[0]!.body!.requestId).not.toBe(sent[1]!.body!.requestId)
  })

  it.each([
    ['ほかの職員', otherDoctor, false, 'ほかの職員がこの目安を変えました。今の目安：6週後 → 2027/01/23（土）（10:22 架空 三郎、メモあり）。'],
    // 表示名が同じ別の職員を「あなた」と出さない
    ['同じ表示名の別の職員', { staffId: 'd-9', displayName: physician.displayName }, false, 'ほかの職員がこの目安を変えました。今の目安：6週後 → 2027/01/23（土）（10:22 架空 一郎、メモあり）。'],
    ['自分（別のタブなど）', doctor, true, 'この目安は、あなたが先に変えています（10:22）。今の目安：6週後 → 2027/01/23（土）（メモあり）。'],
  ])('先に変えたのが%sのとき、保存・取り除きの知らせがそれを言い分け、メモは中身でなくあることだけを出す（UI-6-7）', async (_who, recordedBy, mine, text) => {
    let current: unknown = setVersion()
    let guideRecordedByMe = true
    server({
      guide: (id) => guideRead(id, { guide: current, guideRecordedByMe }),
      write: () => {
        current = setVersion({ versionNumber: 3, intervalCount: 6, targetDate: '2027-01-23', memo: '先のメモ', recordedBy, recordedAt: '2026-12-12T01:22:00Z' })
        guideRecordedByMe = mine
        return problem(409, 'next-visit-guide-changed', { currentVersionNumber: 3 })
      },
    })
    await start()
    fireEvent.click(await within(pane()).findByRole('button', { name: '目安を変える' }))
    enterWeeks('4')
    fireEvent.click(saveButton())
    const alert = await within(pane()).findByRole('alert')
    expect(alert.textContent).toContain(`保存できませんでした。${text}入れた値は残してあります。`)
    expect(alert.textContent).not.toContain('先のメモ')
    // 取り除きの窓でも同じに言い分け、フォーカスを知らせに移す
    fireEvent.click(within(pane()).getByRole('button', { name: '入力をやめる' }))
    fireEvent.click(within(pane()).getByRole('button', { name: '目安を取り除く' }))
    const dialog = await screen.findByRole('dialog', { name: '次回の目安を取り除く' })
    fireEvent.click(within(dialog).getByRole('radio', { name: /取り違え/ }))
    fireEvent.click(within(dialog).getByRole('button', { name: '取り違えとして取り除く' }))
    const removal = await within(pane()).findByRole('alert')
    expect(removal.textContent).toContain(`取り除いていません。${mine ? 'この目安は、あなたが先に変えています（10:22）。' : 'ほかの職員がこの目安を変えました。'}今の目安を確かめてください。`)
    await waitFor(() => expect(document.activeElement).toBe(removal.parentElement))
  })

  it('409 の後、今の目安を読み終えるまで、古い目安を知らせに出さず、次の保存も送らせない', async () => {
    let release: ((r: Response) => void) | null = null
    let changed = false
    const calls = fakeSlowRead(() => (changed ? new Promise<Response>((resolve) => (release = resolve)) : json(guideRead('e-1', { guide: setVersion() }))), () => {
      changed = true
      return problem(409, 'next-visit-guide-changed', { currentVersionNumber: 3 })
    })
    await start()
    fireEvent.click(await within(pane()).findByRole('button', { name: '目安を変える' }))
    enterWeeks('6')
    fireEvent.click(saveButton())
    await waitFor(() => expect(release).not.toBeNull())
    expect(within(pane()).queryByRole('alert')).toBeNull()
    expect(within(pane()).getByRole('button', { name: '保存しています…' }).matches(':disabled')).toBe(true)
    await act(async () => release!(json(guideRead('e-1', { guide: setVersion({ versionNumber: 3, intervalCount: 2, targetDate: '2026-12-26', recordedBy: otherDoctor }) }))))
    expect((await within(pane()).findByRole('alert')).textContent).toContain('今の目安：2週後 → 2026/12/26（土）')
    expect(writes(calls)).toHaveLength(1)
  })

  function fakeSlowRead(read: () => Response | Promise<Response>, write: () => Response) {
    const calls = server({ write })
    const inner = globalThis.fetch
    vi.stubGlobal('fetch', (input: RequestInfo | URL, init?: RequestInit) =>
      (init?.method ?? 'GET') === 'GET' && String(input).includes('/e-1/next-visit-guide') ? Promise.resolve(read()) : inner(input, init),
    )
    return calls
  }

  it('409 next-visit-guide-context-mismatch：保存していないことを出し、入力と保存を止める（HZ-549）', async () => {
    server({ write: () => problem(409, 'next-visit-guide-context-mismatch') })
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    enterWeeks('4')
    fireEvent.click(saveButton())
    expect((await within(pane()).findByRole('alert')).textContent).toContain('開いている患者と受付の患者が違うため、保存していません。患者を開き直してください。')
    expect(within(pane()).getByLabelText('週の数*').matches(':disabled')).toBe(true)
    expect(within(pane()).getByRole('radio', { name: '日付' }).matches(':disabled')).toBe(true)
    expect(saveButton().matches(':disabled')).toBe(true)
  })

  it('結果が分からない保存は、同じ requestId・同じ本文で確かめ直す', async () => {
    let n = 0
    const calls = server({
      write: () => {
        n += 1
        if (n === 1) throw new TypeError('network')
        return json({ guideId: 'g-1', currentVersionNumber: 1, version: setVersion(), changed: true })
      },
    })
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    enterWeeks('4')
    fireEvent.click(saveButton())
    const notice = await within(pane()).findByText(/保存できたかどうか確かめられませんでした。/)
    await waitFor(() => expect(document.activeElement?.contains(notice) && document.activeElement !== document.body).toBe(true))
    fireEvent.click(within(pane()).getByRole('button', { name: '保存されたか確かめる' }))
    await within(pane()).findByText(/次回の目安を保存しました/)
    const sent = writes(calls)
    expect(sent).toHaveLength(2)
    expect(sent[1]!.body).toEqual(sent[0]!.body)
  })

  it('読めないときは「未記録」と出さず、入力を出さない。［読み直す］で読める', async () => {
    let broken = true
    fakeGuideFailure(() => broken)
    await start()
    expect(await within(pane()).findByText(/次回の目安を読み込めませんでした。/)).toBeTruthy()
    expect(within(pane()).queryAllByRole('radio')).toHaveLength(0)
    // 帯の文は面の副作用で後から届くので待つ。「未記録」がないことは、帯が届いた後で確かめる
    await waitFor(() => expect(band().textContent).toContain('次回の目安：読み込めません'))
    expect(band().textContent).not.toContain('未記録')
    broken = false
    fireEvent.click(within(pane()).getByRole('button', { name: '読み直す' }))
    expect(await within(pane()).findAllByRole('radio')).toHaveLength(3)
  })

  function fakeGuideFailure(broken: () => boolean) {
    server({ guide: (id) => (broken() ? { bad: true } : guideRead(id)) })
  }

  it('取り消した受付では、入力・変更・取り除きを出さず、一覧の判定に使わないことを文で出す（PR #873 の申し送り）', async () => {
    server({ detail: { status: 'cancelled' }, guide: (id) => guideRead(id, { guide: removedVersion('withdrawn') }) })
    await start()
    expect(await within(pane()).findByText('この受付は取り消したため、この目安は「次回の目安・予約なし」の一覧の判定に使いません。')).toBeTruthy()
    expect(within(pane()).queryByRole('button')).toBeNull()
    expect(within(pane()).queryAllByRole('radio')).toHaveLength(0)
  })

  it('取り消した受付に「出さない」が残っていても、帯は前の目安が効かないと出さない（6.7 の1。面と同じ向き）', async () => {
    server({ detail: { status: 'cancelled' }, guide: (id) => guideRead(id, { guide: removedVersion('withdrawn'), priorGuide: prior }) })
    await start()
    const text = await screen.findByText(/^次回の目安：出さない（/)
    expect(text.closest('footer')).not.toBeNull()
    expect(text.textContent).toBe('次回の目安：出さない（受付を取り消したため、判定に使いません）')
  })
})

describe('REQ-512 目安の取り除き（14.2。HZ-553）', () => {
  const saved = (over: Record<string, unknown> = {}) => (id: string) => guideRead(id, { guide: setVersion(), priorGuide: prior, ...over })
  async function openRemoval() {
    await screen.findByRole('tab', { name: '次回の目安（保存済み）' })
    fireEvent.click(within(pane()).getByRole('button', { name: '目安を取り除く' }))
    return screen.findByRole('dialog', { name: '次回の目安を取り除く' })
  }

  it('理由の種類に既定がなく、選ぶまで実行できない。種類ごとに効き方を前の目安の日付つきで出し、ボタンの名前を変える', async () => {
    const calls = server({ guide: saved(), write: () => json({ guideId: 'g-1', currentVersionNumber: 2, version: removedVersion('withdrawn'), changed: true }) })
    await start()
    const dialog = await openRemoval()
    expect(dialog.textContent).toContain('架空 春子')
    expect(dialog.textContent).toContain('0000101')
    for (const r of within(dialog).getAllByRole('radio')) expect((r as HTMLInputElement).checked).toBe(false)
    expect(dialog.textContent).toContain('取り除く理由を選んでください')
    expect(within(dialog).getByRole('button', { name: '取り除く' }).matches(':disabled')).toBe(true)
    fireEvent.click(within(dialog).getByRole('radio', { name: /取り違え/ }))
    expect(dialog.textContent).toContain('この目安はなかったものになり、前の目安（11/14 糖尿病内科・2026/12/19）で予約の有無を見ます。')
    expect(within(dialog).getByRole('button', { name: '取り違えとして取り除く' })).toBeTruthy()
    fireEvent.click(within(dialog).getByRole('radio', { name: 'この受診では次回の目安を出さない' }))
    expect(dialog.textContent).toContain('前の目安（11/14 糖尿病内科・2026/12/19）も含めて、この患者は「次回の目安・予約なし」の一覧に載らなくなります。')
    fireEvent.click(within(dialog).getByRole('button', { name: '次回の目安を出さない' }))
    await screen.findByRole('tab', { name: '次回の目安（出さない）' })
    const { requestId, ...body } = writes(calls)[0]!.body!
    expect(typeof requestId).toBe('string')
    expect(body).toEqual({ patientId: 'p-1', expectedVersionNumber: 1, cause: 'withdrawn' })
    expect(pane().textContent).toContain('この受診では次回の目安を出さないことにしました。前の目安（11/14・2026/12/19）も、予約の有無を見る元になりません。')
    expect(band().textContent).toContain('次回の目安：出さない（前の目安 2026/12/19 も見ません）')
    await waitFor(() => expect(document.activeElement).toBe(within(pane()).getByRole('heading', { name: /次回の目安（本日/ })))
  })

  it('取り違えで取り除くと「未記録」に戻り、正しい患者・受付で記録し直すよう知らせる', async () => {
    server({ guide: saved(), write: () => json({ guideId: 'g-1', currentVersionNumber: 2, version: removedVersion('mixup'), changed: true }) })
    await start()
    const dialog = await openRemoval()
    fireEvent.click(within(dialog).getByRole('radio', { name: /取り違え/ }))
    fireEvent.click(within(dialog).getByRole('button', { name: '取り違えとして取り除く' }))
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    expect(pane().textContent).toContain('正しい患者・受付で記録し直してください。')
    expect(within(pane()).getByRole('button', { name: '目安を記録する' })).toBeTruthy()
  })

  it('前の目安が同じ日の別の受付の「記録」なら、「出さない」でも打ち消されないことを出す', async () => {
    server({ guide: saved({ priorGuide: { ...prior, baseDate: serviceDate, acceptedAt: '2026-12-12T00:10:00Z' } }) })
    await start()
    const dialog = await openRemoval()
    fireEvent.click(within(dialog).getByRole('radio', { name: 'この受診では次回の目安を出さない' }))
    expect(dialog.textContent).toContain('同じ日の別の受付の目安（09:10・2026/12/19）で、予約の有無を見ます。')
    expect(dialog.textContent).not.toContain('一覧に載らなくなります')
  })
})

describe('REQ-512 確定の確かめの窓（14.3）', () => {
  it('入力中のまま確定の窓を開くと、保存していないことを注意の形で出す（確定は止めない）', async () => {
    server()
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    enterWeeks('4')
    fireEvent.click(recordFinalize())
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    expect(dialog.textContent).toContain('次回の目安を入力していますが、保存していません。確定しても目安は残りません。')
    expect(within(dialog).getByRole('button', { name: '確定する' }).matches(':disabled')).toBe(false)
  })
})

describe('HZ-549 目安の面は、開いている患者・受付にだけ結び付く（14.8。#224）', () => {
  it('入力中に別の患者へ移ろうとすると確かめが出て、移った後の面に前の患者の入力が残らない', async () => {
    server()
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    enterWeeks('4')
    fireEvent.click(screen.getByRole('button', { name: '受付一覧に戻る' }))
    const leave = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    expect(leave.textContent).toContain('次回の目安に、保存していない入力があります（目安は自動では保存されません）。離れると、入れた内容は失われます。')
    fireEvent.click(within(leave).getAllByRole('button').at(-1)!)
    await openExam(/架空 晴子/)
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    openTab()
    for (const r of within(pane()).getAllByRole('radio')) expect((r as HTMLInputElement).checked).toBe(false)
    expect((within(pane()).getByLabelText('メモ') as HTMLInputElement).value).toBe('')
  })

  it('送っていた保存の応答が、別の患者を開いた後に届いても、新しい患者の面・帯に出ない', async () => {
    let answer: ((r: Response) => void) | null = null
    const calls = server({ write: () => new Promise<Response>((resolve) => (answer = resolve)) })
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    enterWeeks('4')
    fireEvent.click(saveButton())
    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    fireEvent.click(screen.getByRole('button', { name: '受付一覧に戻る' }))
    const leave = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    fireEvent.click(within(leave).getAllByRole('button').at(-1)!)
    await openExam(/架空 晴子/)
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    openTab()
    await act(async () => answer!(json({ guideId: 'g-1', currentVersionNumber: 1, version: setVersion({ memo: '春子のメモ' }), changed: true })))
    await act(async () => undefined)
    expect(screen.getByRole('tab', { name: '次回の目安（未記録）' })).toBeTruthy()
    expect(pane().textContent).not.toContain('保存しました')
    expect(pane().textContent).not.toContain('春子のメモ')
    expect(band().textContent).toContain('次回の目安：未記録')
  })
})

// #1363（リスクA）の実装前の受入テスト。対象の表のほかの行と考え方は shell/leaveSite.acceptance.test.tsx。qa が書いた。
describe('#1363 受入条件1・2・HZ-110：次回の目安の入力があるあいだと、保存できたか分からない間だけ、ブラウザの確かめが出る', () => {
  it('入力すると出て、保存し終えたら出ない', async () => {
    server({ write: () => json({ guideId: 'g-1', currentVersionNumber: 1, version: setVersion(), changed: true }, 201) })
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    await expectNoAsk('診察画面を開いただけ')
    enterWeeks('4')
    await expectAsks('次回の目安の入力')
    fireEvent.click(saveButton())
    await waitFor(() => expect(pane().textContent).toContain('保存しました'))
    await expectNoAsk('目安を保存した後')
  })

  it('保存の応答が届かず、記録できたか分からない間は出たまま', async () => {
    const calls = server({ write: () => Promise.reject(new TypeError('offline')) })
    await start()
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    enterWeeks('4')
    fireEvent.click(saveButton())
    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    await act(async () => undefined)
    await expectAsks('次回の目安の結果不明')
  })
})
