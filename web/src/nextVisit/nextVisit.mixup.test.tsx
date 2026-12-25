// 次回の目安の画面の安全の約束（docs/specs/next-visit-guide.md 14.8）のうち、遅れて届いた応答・受付の照らし・二重の送信を確かめる。テスト担当が #539 の動作確認で足した。
// nextVisit.exam.test.tsx・nextVisit.booking.test.tsx にない分だけを置く。枠（Workspace）ごと偽の API で確かめる。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import { acceptedAt, clerk, doctor, encounterDetail, encounterRow, fakeApi, guideRead, haruko, haruko2, json, otherDoctor, physician, prior, removedVersion, serviceDate, setVersion, type Call } from './testkit'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
// 今日の受付の画面を確かめるので、時計を受付の日に合わせる（前の日の受付には「本日」と書かない。#1071）。待ちは実時間のまま
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-12T02:40:00Z') })
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

// 2人は同じ読み。目安の値・メモは、画面のほかの値と重ならないものにする
const people = {
  'e-1': { row: /架空 春子/, other: /架空 晴子/, person: haruko, birth: '19580314', memo: '春子だけのメモ', weeks: 4, targetDate: '2027-01-09', enter: '2027/01/09（土）を入れる' },
  'e-2': { row: /架空 晴子/, other: /架空 春子/, person: haruko2, birth: '19550220', memo: '晴子だけのメモ', weeks: 8, targetDate: '2027-02-06', enter: '2027/02/06（土）を入れる' },
} as const
type EncounterId = keyof typeof people
const ids: readonly EncounterId[] = ['e-1', 'e-2']
const savedGuide = (id: EncounterId, over: Record<string, unknown> = {}) =>
  guideRead(id, { guide: setVersion({ guideId: `g-${id}`, memo: people[id].memo, intervalCount: people[id].weeks, targetDate: people[id].targetDate }), ...over })

type Answer = Response | Promise<Response>
type Server = {
  guide?: (id: EncounterId) => Answer
  detail?: (id: EncounterId) => Answer
  write?: (call: Call) => Answer
  book?: (call: Call) => Answer
}
function server(s: Server = {}) {
  return fakeApi((call) => {
    const { url, method, body } = call
    if (url === '/api/encounters' && method === 'GET')
      return json({ serviceDate, serverNow: '2026-12-12T02:40:00Z', items: ids.map((id) => encounterRow(id, people[id].person)) })
    if (url === '/api/reception/options') return json({ departments: [{ id: 'dep-0', code: '00', name: '内科' }, { id: 'dep-1', code: '01', name: '糖尿病内科' }], physicians: [doctor] })
    if (url === '/api/next-visit-guides/unbooked')
      return json({
        serverToday: serviceDate,
        condition: { overdueAfterDays: null, settingState: 'unset', rules: ['latest_guide_per_patient'] },
        total: 2,
        overdueCount: 0,
        rows: ids.map((id) => ({
          ...people[id].person, encounterId: id, baseDate: serviceDate, targetDate: people[id].targetDate, basis: 'weeks', intervalCount: people[id].weeks, hasMemo: true,
          daysPastTarget: -28, overdue: false, category: 'not_booked', latestCancellation: null, latestVisitAfterGuide: null, nextVisitLabCount: 0,
        })),
      })
    if (url === '/api/appointments' && method === 'POST') return s.book?.(call) ?? booked(body!.patientId)
    if (/^\/api\/patients\/p-\d\/appointments/.test(url)) return json({ serverToday: serviceDate, items: [] })
    const m = /^\/api\/encounters\/(e-[12])(\/[^?]*)?/.exec(url)
    if (m === null) return undefined
    const id = m[1] as EncounterId
    const own = { encounterId: id, patientId: people[id].person.patientId }
    switch (m[2]) {
      case undefined:
        return s.detail?.(id) ?? json(encounterDetail(id, people[id].person))
      case '/records':
        return json({ ...own, finalizedVersions: [], myDrafts: [{ recordId: `r-${id}`, versionNumber: 1, attemptNumber: 1, revision: 1, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: acceptedAt, subjective: '架空の訴え', objective: '', assessment: '', plan: '' }], otherDrafts: [] })
      case '/prescriptions':
        return json({ ...own, finalized: [], myDrafts: [], otherDrafts: [] })
      case '/next-visit-guide':
        return method === 'GET' ? (s.guide?.(id) ?? json(savedGuide(id))) : s.write?.(call)
      case '/next-visit-guide/remove':
        return s.write?.(call)
      default:
        return undefined
    }
  })
}
const booked = (patientId: unknown) => json({ ...(patientId === 'p-1' ? haruko : haruko2), appointmentId: 'a-new', status: 'booked', lastSequence: 1 }, 201)

/** 応答を手で返す（遅れて届く応答を作る）。 */
function later() {
  let release!: (r: Response) => void
  const promise = new Promise<Response>((resolve) => (release = resolve))
  return { promise, release: (r: Response) => act(async () => release(r)) }
}
const settle = async () => {
  await act(async () => undefined)
  await act(async () => undefined)
}

const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
const rowBand = () => screen.getByRole('region', { name: '選んだ行の操作' })
type Place = '受付一覧' | '次回の目安・予約なし'
/** 行き先を開く。入力が残っていて離れる前の確かめが出たら、捨てて移る。 */
async function go(place: Place) {
  await settle()
  fireEvent.click(within(nav()).getByRole('button', { name: place }))
  await settle()
  const leave = screen.queryByRole('dialog', { name: '画面を移る前に確かめてください' })
  if (leave !== null) fireEvent.click(within(leave).getByRole('button', { name: '入力を捨てて移る' }))
}
function start(session: Session) {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

// ---- 診察画面の目安の面 ----
const guideTab = () => screen.findByRole('tab', { name: /^次回の目安/ })
const pane = () => screen.getByRole('region', { name: /^次回の目安（本日 09:55 の受付）/ })
const footer = () => screen.getAllByRole('button', { name: '内容を確かめて確定する' }).find((b) => b.closest('footer') !== null)!.closest('footer')!
async function openGuide(id: EncounterId) {
  await go('受付一覧')
  fireEvent.click(await screen.findByRole('row', { name: people[id].row }))
  fireEvent.click(within(rowBand()).getByRole('button', { name: '診察画面を開く' }))
  await screen.findByRole('heading', { name: new RegExp(`診察　対象：患者ID ${people[id].person.patientNumber.padStart(7, '0')}`) })
  fireEvent.click(await guideTab())
}
const writes = (calls: Call[]) => calls.filter((c) => c.method !== 'GET' && c.url.includes('next-visit-guide'))

// 「別の患者を開いた後に届いた読み」の2本（面・段）は補助。画面を移ると面・段が作り直され、応答の回の照らしを外しても落ちない（壊して確かめた）。
// 作り直しか照らしの両方がなくなる直しを入れたときに気づくために置く。
describe('HZ-549 目安の面：遅れて届いた応答と受付の照らし（14.8。#224）', () => {
  it('前の患者の目安の読みが、別の患者を開いた後に届いても、目安・メモ・前の目安が新しい患者の面と帯に出ない', async () => {
    const slow = later()
    server({ guide: (id) => (id === 'e-1' ? slow.promise : json(guideRead(id))) })
    start(physician)
    await openGuide('e-1')
    expect(within(pane()).getByText('次回の目安を読み込んでいます…')).toBeTruthy()
    await openGuide('e-2')
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    await slow.release(json(savedGuide('e-1', { priorGuide: prior })))
    await settle()
    expect(screen.getByRole('tab', { name: '次回の目安（未記録）' })).toBeTruthy()
    expect(pane().textContent).toContain('前の目安：なし')
    for (const text of ['春子だけのメモ', '2027/01/09', '2026/12/19']) {
      expect(pane().textContent).not.toContain(text)
      expect(footer().textContent).not.toContain(text)
    }
  })

  it('別の受付の目安が返ったら使わず、読めないものとして扱う（中身を出さない・入力を出さない）', async () => {
    server({ guide: () => json(savedGuide('e-1')) })
    start(physician)
    await openGuide('e-2')
    expect(await within(pane()).findByText(/次回の目安を読み込めませんでした。/)).toBeTruthy()
    expect(pane().textContent).not.toContain('春子だけのメモ')
    expect(within(pane()).queryAllByRole('radio')).toHaveLength(0)
    // 帯の文は面の副作用（onSummary）で後から届くので待つ（lessons.md の #657・#715）
    await waitFor(() => expect(footer().textContent).toContain('次回の目安：読み込めません'))
  })
})

describe('HZ-549・HZ-553 目安の保存・取り除きの二重の送信（14.2・14.8）', () => {
  it('［目安を保存する］を続けて2度押しても、欄で Enter を足しても、送るのは1回だけ', async () => {
    const slow = later()
    const calls = server({ guide: (id) => json(guideRead(id)), write: () => slow.promise })
    start(physician)
    await openGuide('e-1')
    fireEvent.click(await within(pane()).findByRole('radio', { name: '何週間後' }))
    const weeks = within(pane()).getByLabelText('週の数*')
    fireEvent.change(weeks, { target: { value: '4' } })
    const save = within(pane()).getByRole('button', { name: '目安を保存する' })
    fireEvent.click(save)
    fireEvent.click(save)
    fireEvent.keyDown(weeks, { key: 'Enter' })
    expect(within(pane()).getByRole('button', { name: '保存しています…' }).matches(':disabled')).toBe(true)
    await slow.release(json({ guideId: 'g-1', currentVersionNumber: 1, version: setVersion(), changed: true }))
    await within(pane()).findByText(/次回の目安を保存しました/)
    expect(writes(calls)).toHaveLength(1)
  })

  it('結果が分からない取り除きは、同じ requestId・同じ版・同じ理由の種類で確かめ直す', async () => {
    let n = 0
    const calls = server({
      write: () => {
        n += 1
        if (n === 1) throw new TypeError('network')
        return json({ guideId: 'g-1', currentVersionNumber: 2, version: removedVersion('mixup'), changed: true })
      },
    })
    start(physician)
    await openGuide('e-1')
    fireEvent.click(await within(pane()).findByRole('button', { name: '目安を取り除く' }))
    const dialog = await screen.findByRole('dialog', { name: '次回の目安を取り除く' })
    fireEvent.click(within(dialog).getByRole('radio', { name: /取り違え/ }))
    fireEvent.click(within(dialog).getByRole('button', { name: '取り違えとして取り除く' }))
    fireEvent.click(await within(dialog).findByRole('button', { name: /確かめる$/ }))
    await screen.findByRole('tab', { name: '次回の目安（未記録）' })
    const sent = writes(calls)
    expect(sent).toHaveLength(2)
    expect(sent[0]!.body).toMatchObject({ patientId: 'p-1', expectedVersionNumber: 1, cause: 'mixup' })
    expect(sent[1]!.body).toEqual(sent[0]!.body)
  })
})

// ---- 目安から予約を作る段 ----
const panel = () => screen.findByRole('region', { name: /^予約を作る　対象/ })
const frameOf = (p: HTMLElement) => within(p).getByRole('group', { name: '次回の目安から' })
async function openBooking(place: Place, id: EncounterId) {
  await go(place)
  fireEvent.click(await screen.findByRole('row', { name: people[id].row }))
  fireEvent.click(within(rowBand()).getByRole('button', { name: '次の予約を取る' }))
  await waitFor(() => expect(screen.getByRole('region', { name: /^予約を作る　対象/ }).textContent).toContain(`対象：患者ID ${people[id].person.patientNumber.padStart(7, '0')}`))
  const p = await panel()
  await within(p).findByLabelText('予約の日*')
  return p
}
function fill(p: HTMLElement, id: EncounterId, day = '20270115') {
  fireEvent.change(within(p).getByLabelText(/聞いた生年月日/), { target: { value: people[id].birth } })
  fireEvent.change(within(p).getByLabelText('予約の日*'), { target: { value: day } })
  fireEvent.change(within(p).getByLabelText('開始*'), { target: { value: '10:00' } })
  fireEvent.change(within(p).getByLabelText('長さ*（分）'), { target: { value: '15' } })
  fireEvent.click(within(p).getByRole('radio', { name: '診察' }))
  fireEvent.click(within(p).getByRole('radio', { name: '糖尿病内科' }))
}
const created = (calls: Call[]) => calls.filter((c) => c.method === 'POST' && c.url === '/api/appointments')

describe('HZ-550 目安から予約を作る段：遅れて届いた応答・受付の照らし・二重の送信（14.5・14.8）', () => {
  it('前の患者の受付・目安の読みが、同じ読みの別の患者の段を開いた後に届いても、段の枠・目安の日の候補に出ない', async () => {
    const guide = later()
    const detail = later()
    server({ guide: (id) => (id === 'e-1' ? guide.promise : json(savedGuide(id))), detail: (id) => (id === 'e-1' ? detail.promise : json(encounterDetail(id, haruko2))) })
    start(clerk)
    const first = await openBooking('受付一覧', 'e-1')
    expect(frameOf(first).textContent).toContain('次回の目安を読み込んでいます…')
    const p = await openBooking('次回の目安・予約なし', 'e-2')
    await waitFor(() => expect(frameOf(p).textContent).toContain('晴子だけのメモ'))
    await guide.release(json(savedGuide('e-1')))
    await detail.release(json(encounterDetail('e-1', haruko)))
    await settle()
    expect(frameOf(p).textContent).toContain('目安の患者：患者ID 0000202 架空 晴子')
    expect(frameOf(p).textContent).toContain('晴子だけのメモ')
    expect(frameOf(p).textContent).not.toContain('春子')
    expect(within(p).getAllByRole('button', { name: /を入れる$/ }).map((b) => b.textContent)).toEqual([people['e-2'].enter])
  })

  it('別の受付の目安が返ったら使わず、読めないものとして扱う（目安の日の候補も出さない）', async () => {
    server({ guide: () => json(savedGuide('e-1')) })
    start(clerk)
    const p = await openBooking('受付一覧', 'e-2')
    await waitFor(() => expect(frameOf(p).textContent).toContain('次回の目安を読み込めませんでした。'))
    expect(frameOf(p).textContent).not.toContain('春子だけのメモ')
    expect(within(p).queryByRole('button', { name: /を入れる$/ })).toBeNull()
  })

  it('［予約する］を続けて2度押しても送るのは1回だけで、別の患者を開いた後に届いた応答は、その患者の画面に「予約しました」と出ない', async () => {
    const slow = later()
    const calls = server({ book: () => slow.promise })
    start(clerk)
    const p = await openBooking('受付一覧', 'e-1')
    fill(p, 'e-1')
    const send = within(p).getByRole('button', { name: '予約する' })
    fireEvent.click(send)
    fireEvent.click(send)
    fireEvent.keyDown(within(p).getByLabelText('開始*'), { key: 'Enter' })
    const next = await openBooking('受付一覧', 'e-2')
    await slow.release(booked('p-1'))
    await settle()
    expect(created(calls)).toHaveLength(1)
    expect(created(calls)[0]!.body).toMatchObject({ patientId: 'p-1', sourceEncounterId: 'e-1' })
    expect(screen.queryByText(/予約しました：/)).toBeNull()
    expect(screen.queryByText(/予約した患者/)).toBeNull()
    expect(next.isConnected).toBe(true)
    expect((within(next).getByLabelText('予約の日*') as HTMLInputElement).value).toBe('')
  })

  it('結果が分からない予約は、同じ requestId・同じ患者・同じ受付で確かめ直す', async () => {
    let n = 0
    const calls = server({
      book: (call) => {
        n += 1
        if (n === 1) throw new TypeError('network')
        return booked(call.body!.patientId)
      },
    })
    start(clerk)
    const p = await openBooking('次回の目安・予約なし', 'e-2')
    fill(p, 'e-2')
    fireEvent.click(within(p).getByRole('button', { name: '予約する' }))
    fireEvent.click(await within(p).findByRole('button', { name: '予約されたか確かめる' }))
    await screen.findByText(/^予約しました：/)
    const sent = created(calls)
    expect(sent).toHaveLength(2)
    expect(sent[0]!.body).toMatchObject({ patientId: 'p-2', sourceEncounterId: 'e-2' })
    expect(sent[1]!.body).toEqual(sent[0]!.body)
  })

  // 防御を、操作の順番を変えても成り立つかで確かめる（design-and-verification.md 3.5）。種は固定。落ちたときは種と操作の列を出す。
  it.each([539, 999, 20261222])('種 %i：開く・遅れた読みが届く・予約する、の順番を入れ替えても、段の枠はその段の患者のものだけで、送る患者と受付は開いている段の組になる', async (seed) => {
    let state = seed
    const next = (max: number) => {
      state = (Math.imul(state, 1103515245) + 12345) & 0x7fffffff
      return (state >>> 8) % max
    }
    const pending: { id: EncounterId; release: (r: Response) => Promise<void>; body: () => unknown }[] = []
    const hold = (id: EncounterId, body: () => unknown): Answer => {
      if (next(2) === 0) return json(body())
      const l = later()
      pending.push({ id, release: l.release, body })
      return l.promise
    }
    const calls = server({ guide: (id) => hold(id, () => savedGuide(id)), detail: (id) => hold(id, () => encounterDetail(id, people[id].person)) })
    start(clerk)
    const steps: string[] = []
    const expected: { patientId: string; sourceEncounterId: string }[] = []
    let current: EncounterId | null = null
    try {
      for (let i = 0; i < 14; i++) {
        const op = current === null ? 0 : next(4)
        if (op <= 1) {
          const place: Place = next(2) === 0 ? '受付一覧' : '次回の目安・予約なし'
          current = ids[next(2)]!
          steps.push(`${place}から${current}を開く`)
          await openBooking(place, current)
        } else if (op === 2) {
          const held = pending.splice(next(Math.max(pending.length, 1)), 1)[0]
          steps.push(held === undefined ? '届く応答なし' : `${held.id}の遅れた応答が届く`)
          if (held !== undefined) await held.release(json(held.body()))
        } else {
          steps.push(`${current}で予約する`)
          fill(await panel(), current!)
          fireEvent.click(within(await panel()).getByRole('button', { name: '予約する' }))
          await screen.findByText(/^予約しました：/)
          expect(screen.getByText(/^予約した患者：/).textContent).toContain(people[current!].person.name)
          expected.push({ patientId: people[current!].person.patientId, sourceEncounterId: current! })
          current = null
        }
        await settle()
        if (current !== null) {
          const frame = frameOf(await panel())
          const other = people[current === 'e-1' ? 'e-2' : 'e-1']
          expect(frame.textContent).toContain(`目安の患者：患者ID ${people[current].person.patientNumber.padStart(7, '0')} ${people[current].person.name}`)
          expect(frame.textContent).not.toContain(other.memo)
          expect(within(await panel()).queryByRole('button', { name: other.enter })).toBeNull()
        }
        expect(created(calls).map((c) => ({ patientId: c.body!.patientId, sourceEncounterId: c.body!.sourceEncounterId }))).toEqual(expected)
      }
      expect(expected.length, '予約する操作が1度も選ばれていない（種を選び直す）').toBeGreaterThan(0)
      expect(steps.filter((s) => s.endsWith('遅れた応答が届く')).length, '遅れた応答が1度も届いていない（種を選び直す）').toBeGreaterThan(0)
    } catch (e) {
      throw new Error(`種 ${seed}、操作の列：${steps.join(' → ')}`, { cause: e })
    }
  })
})

/** 版の番号を照らす偽のサーバー（6.2 の5）。ほかの医師の変更は other で起こす。 */
function versioned(first: Record<string, unknown>) {
  let current = first
  const calls = server({
    guide: (id) => json(guideRead(id, { guide: current })),
    write: (call) => {
      const now = current.versionNumber as number
      if (call.body!.expectedVersionNumber !== now) return json({ type: 'urn:zero:problem:next-visit-guide-changed', title: 'x', status: 409, currentVersionNumber: now }, 409)
      current = setVersion({ versionNumber: now + 1, intervalCount: call.body!.intervalCount, memo: call.body!.memo ?? null })
      return json({ guideId: 'g-1', currentVersionNumber: now + 1, version: current, changed: true })
    },
  })
  return { calls, current: () => current, other: () => (current = setVersion({ versionNumber: (current.versionNumber as number) + 1, intervalCount: 1, targetDate: '2026-12-19', memo: '架空 三郎のメモ', recordedBy: otherDoctor })) }
}

describe('HZ-580 ほかの医師の変更を、知らせずに置き換えない（14.2 の「同時に別の医師が変えた」）', () => {
  it.each([
    ['目安を変える', setVersion()],
    ['目安を記録する', removedVersion('withdrawn')],
  ])('［%s］で欄を開き、値を変えずにタブを移っている間に別の医師が変えたら、保存は置き換えずに変わったことを知らせる', async (button, first) => {
    const s = versioned(first)
    start(physician)
    await openGuide('e-1')
    fireEvent.click(await within(pane()).findByRole('button', { name: button }))
    fireEvent.click(screen.getByRole('tab', { name: /^処方/ }))
    s.other()
    fireEvent.click(await guideTab())
    await settle()
    fireEvent.click(within(pane()).getByRole('radio', { name: '何週間後' }))
    fireEvent.change(within(pane()).getByLabelText('週の数*'), { target: { value: '4' } })
    fireEvent.change(within(pane()).getByLabelText('メモ'), { target: { value: '一郎のメモ' } })
    fireEvent.click(within(pane()).getByRole('button', { name: '目安を保存する' }))
    await settle()
    expect(s.current()).toMatchObject({ intervalCount: 1, memo: '架空 三郎のメモ' })
    await waitFor(() => expect(pane().textContent).toContain('ほかの職員がこの目安を変えました。今の目安：1週後 → 2026/12/19（土）'))
  })

  it('保存の前に頼んだ読み直しが、保存の後に届いても、保存した目安を古い値に戻さない（面・帯）', async () => {
    const slow = later()
    let reads = 0
    server({
      guide: (id) => (++reads === 2 ? slow.promise : json(guideRead(id, { guide: setVersion() }))),
      write: () => json({ guideId: 'g-1', currentVersionNumber: 2, version: setVersion({ versionNumber: 2, intervalCount: 8, targetDate: '2027-02-06' }), changed: true }),
    })
    start(physician)
    await openGuide('e-1')
    if (reads < 2) {
      fireEvent.click(screen.getByRole('tab', { name: /^処方/ }))
      fireEvent.click(await guideTab())
    }
    fireEvent.click(await within(pane()).findByRole('button', { name: '目安を変える' }))
    fireEvent.change(within(pane()).getByLabelText('週の数*'), { target: { value: '8' } })
    fireEvent.click(within(pane()).getByRole('button', { name: '目安を保存する' }))
    await within(pane()).findByText(/次回の目安を保存しました/)
    await slow.release(json(guideRead('e-1', { guide: setVersion() })))
    await settle()
    expect(pane().textContent).toContain('8週後 → 2027/02/06（土）')
    expect(footer().textContent).toContain('次回の目安：保存済み（8週後 2027/02/06）')
  })

  // ここから下は、開発担当が PR #999 の指摘の直しで足した
  it('欄を開いているあいだに当てなかった読み直しは、［入力をやめる］で閉じた後に行い、別の医師の目安を面と帯に出す', async () => {
    const s = versioned(setVersion())
    start(physician)
    await openGuide('e-1')
    fireEvent.click(await within(pane()).findByRole('button', { name: '目安を変える' }))
    fireEvent.click(screen.getByRole('tab', { name: /^処方/ }))
    s.other()
    fireEvent.click(await guideTab())
    await settle()
    // 開いているあいだは、欄も帯も開いたときの目安のまま（番号だけが新しくならない）
    expect(footer().textContent).toContain('次回の目安：保存済み（4週後 2027/01/09）')
    fireEvent.click(within(pane()).getByRole('button', { name: '入力をやめる' }))
    await within(pane()).findByText('1週後 → 2026/12/19（土）')
    // 帯の文は面の副作用（onSummary）で、面より後に届くので待つ（lessons.md の #657・#715）
    await waitFor(() => expect(footer().textContent).toContain('次回の目安：保存済み（1週後 2026/12/19）'))
  })

  it('確かめ直しで自分の古い版が返り、読み直しが届く前に［目安を変える］を押して保存しても、別の医師の新しい版を置き換えない', async () => {
    const slow = later()
    let writes = 0
    let reads = 0
    const calls = server({
      guide: (id) => {
        reads += 1
        if (writes === 0) return json(guideRead(id))
        return writes === 2 ? slow.promise : json(guideRead(id, { guide: setVersion({ versionNumber: 3, intervalCount: 1, targetDate: '2026-12-19', recordedBy: otherDoctor }) }))
      },
      write: () => {
        writes += 1
        if (writes === 1) throw new TypeError('network')
        if (writes === 2) return json({ guideId: 'g-1', currentVersionNumber: 3, version: setVersion(), changed: false })
        return json({ type: 'urn:zero:problem:next-visit-guide-changed', title: 'x', status: 409, currentVersionNumber: 3 }, 409)
      },
    })
    start(physician)
    await openGuide('e-1')
    fireEvent.click(await within(pane()).findByRole('radio', { name: '何週間後' }))
    fireEvent.change(within(pane()).getByLabelText('週の数*'), { target: { value: '4' } })
    fireEvent.click(within(pane()).getByRole('button', { name: '目安を保存する' }))
    const before = reads
    fireEvent.click(await within(pane()).findByRole('button', { name: '保存されたか確かめる' }))
    fireEvent.click(await within(pane()).findByRole('button', { name: '目安を変える' }))
    await waitFor(() => expect(reads).toBeGreaterThan(before))
    fireEvent.change(within(pane()).getByLabelText('週の数*'), { target: { value: '6' } })
    await slow.release(json(guideRead('e-1', { guide: setVersion({ versionNumber: 3, intervalCount: 1, targetDate: '2026-12-19', recordedBy: otherDoctor }) })))
    await settle()
    fireEvent.click(within(pane()).getByRole('button', { name: '目安を保存する' }))
    await waitFor(() => expect(pane().textContent).toContain('ほかの職員がこの目安を変えました。今の目安：1週後 → 2026/12/19（土）'))
    expect(calls.filter((c) => c.method === 'PUT').at(-1)!.body).toMatchObject({ expectedVersionNumber: 1, intervalCount: 6 })
  })
})
