// #752 の画面の試験（開発担当）：医師の「依頼」の面の、受入テスト（nutritionPanel.acceptance.test.tsx）が通らない道。
// 結果が分からない確定・取消・破棄の後に終わっていたと分かったとき、書き込みの前に頼んだ読み、自動の保存、破棄の 409。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { doctor, fakeApi, haruko, json, problem, type Call } from '../nextVisit/testkit'
import type { PatientDetail } from '../patients/api'
import { NutritionRequestPanel, type NutritionSummary, type NutritionUnsaved } from './NutritionRequestPanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
const acceptance = { acceptedBy: { staffId: 'dt-1', displayName: '架空 栄子' }, acceptedAt: '2026-12-12T01:32:00Z' }
const row = (over: Json = {}): Json => ({
  nutritionRequestId: 'A',
  versionId: 'v-A',
  versionNumber: 1,
  requestedBy: doctor,
  finalizedAt: '2026-12-12T01:21:00Z',
  purpose: 'Aの目的',
  requestedGuidance: '',
  cautions: '',
  acceptance: null,
  authoredByMe: true,
  records: { openDraftCount: 0, finalized: [] },
  ...over,
})
const cancelledRow = (over: Json = {}): Json => ({ ...row(over), cause: 'mixup', reason: '架空の理由', cancelledBy: doctor, cancelledAt: '2026-12-12T01:41:00Z' })
const draft = (over: Json = {}): Json => ({ nutritionRequestId: 'D', versionNumber: 1, revision: 3, lastDraftedAt: '2026-12-12T01:15:00Z', purpose: '下書きの目的', requestedGuidance: '', cautions: '', ...over })
const list = (over: Json = {}): Json => ({ encounterId: 'e-1', patientId: 'p-1', serverNow: '2026-12-12T01:25:00Z', finalized: [], cancelled: [], myDrafts: [], otherDrafts: [], earlierOpen: [], earlierOpenTruncated: false, ...over })

/** 読みは lists を順に返す（最後のものを繰り返す）。書き込みは write が答える。 */
function serve(lists: (() => Response | Promise<Response>)[], write: (op: string, call: Call) => Response | Promise<Response> | undefined = () => undefined): Call[] {
  let nth = 0
  return fakeApi((call) => {
    if (call.method === 'GET') return call.url === '/api/encounters/e-1/nutrition-requests' ? lists[Math.min(nth++, lists.length - 1)]!() : undefined
    return write(call.url.split('/').at(-1)!, call)
  })
}
const summaries: NutritionSummary[] = []
const unsaved: NutritionUnsaved[] = []
let flush: (() => Promise<boolean>) | null = null
type PanelProps = Partial<Parameters<typeof NutritionRequestPanel>[0]>
const panel = (over: PanelProps) => (
  <NutritionRequestPanel
    encounterId="e-1"
    patient={haruko as unknown as PatientDetail}
    encounterStatus="in_examination"
    encounterLine="本日 09:55 受付"
    accessReason={null}
    onSummary={(s) => summaries.push(s)}
    onDirtyChange={() => undefined}
    onUnsavedChange={(u) => unsaved.push(u)}
    registerFlush={(f) => {
      flush = f
    }}
    reloadToken={0}
    revertable={false}
    {...over}
  />
)
async function open(over: PanelProps = {}) {
  summaries.length = 0
  unsaved.length = 0
  const view = render(panel(over))
  await screen.findByRole('button', { name: '読み直す' })
  return view
}
const text = () => document.body.textContent ?? ''
const purpose = () => screen.getByLabelText<HTMLTextAreaElement>(/依頼の目的/)
const button = (name: string) => screen.getByRole<HTMLButtonElement>('button', { name })
const writes = (calls: Call[]) => calls.filter((c) => c.method !== 'GET')
const fail500 = () => json({ status: 500 }, 500)
function deferred() {
  let done!: (r: Response) => void
  const promise = new Promise<Response>((r) => {
    done = r
  })
  return { promise, resolve: (r: Response) => act(async () => done(r)) }
}
async function toCancelDialog(cause: RegExp) {
  fireEvent.click(await screen.findByRole('button', { name: '取消にする' }))
  const d = await screen.findByRole('dialog', { name: '栄養指導の依頼を取消にする' })
  fireEvent.click(within(d).getByRole('radio', { name: cause }))
  fireEvent.change(within(d).getByRole('textbox'), { target: { value: '架空の理由' } })
  fireEvent.click(within(d).getByRole('button', { name: '取消にする' }))
  return d
}
async function toConfirmDialog() {
  await waitFor(() => expect(button('内容を確かめて確定する').disabled).toBe(false))
  fireEvent.click(button('内容を確かめて確定する'))
  return screen.findByRole('dialog', { name: '栄養指導の依頼を確定する' })
}

describe('REQ-412-1・HZ-104 結果が分からない確定（14.6。設計メモのレビューの臨床安全 R1）', () => {
  it('確定の 500 も結果不明とし、同じ requestId で送り直して、終わっていれば確定したと出す', async () => {
    let sent = 0
    const calls = serve([() => json(list({ myDrafts: [draft()] })), () => json(list({ myDrafts: [draft()] })), () => json(list({ finalized: [row({ purpose: '下書きの目的' })] }))], (op) =>
      op === 'finalize' ? (++sent === 1 ? fail500() : json({ nutritionRequestId: 'D', versionId: 'v-D', versionNumber: 1, finalizedAt: '2026-12-12T01:26:00Z' })) : undefined,
    )
    await open()
    const d = await toConfirmDialog()
    fireEvent.click(within(d).getByRole('button', { name: '確定する' }))
    await waitFor(() => expect(d.textContent).toContain('確定できたか確かめられませんでした'))
    expect(text()).not.toContain('依頼を確定しました')
    fireEvent.click(within(d).getByRole('button', { name: '確定されたか確かめる' }))
    await waitFor(() => expect(text()).toContain('依頼を確定しました（10:26）'))
    const ids = writes(calls).map((c) => c.body!.requestId)
    expect(ids).toHaveLength(2)
    expect(ids[0]).toBe(ids[1])
    expect(purpose().value).toBe('')
  })

  it('窓を［やめる］で閉じた後、読み直しで確定されていたと分かれば、欄を空にしてそのことを出す（もう一度確定させない）', async () => {
    serve([() => json(list({ myDrafts: [draft()] })), () => json(list({ myDrafts: [draft()] })), () => json(list({ finalized: [row({ nutritionRequestId: 'D' })] }))], (op) => (op === 'finalize' ? fail500() : undefined))
    await open()
    const d = await toConfirmDialog()
    fireEvent.click(within(d).getByRole('button', { name: '確定する' }))
    await waitFor(() => expect(d.textContent).toContain('確かめられませんでした'))
    fireEvent.click(within(d).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(text()).toContain('依頼は確定されていました（10:21）'))
    expect(purpose().value).toBe('')
    expect(text()).not.toContain('確かめられませんでした')
    expect(document.activeElement).not.toBe(document.body)
  })
})

describe('REQ-412-2・HZ-516・HZ-534 取消（14.6。設計メモのレビューの臨床安全 R2）', () => {
  it('結果が分からないまま閉じた取消が終わっていたら、引き受けた管理栄養士に直接伝える文と出し直しの文を出し、読み直しても残す', async () => {
    serve([() => json(list({ finalized: [row({ acceptance })] })), () => json(list({ cancelled: [cancelledRow({ acceptance })] }))], (op) => (op === 'cancel' ? fail500() : undefined))
    await open()
    const d = await toCancelDialog(/取り違え/)
    await waitFor(() => expect(d.textContent).toContain('取消できたか確かめられませんでした'))
    fireEvent.click(within(d).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(text()).toContain('依頼は取消されていました（10:41）'))
    for (const again of [false, true]) {
      if (again) {
        fireEvent.click(button('読み直す'))
        await waitFor(() => expect(text()).toContain('10:25 時点の内容'))
      }
      for (const t of ['架空 栄子（管理栄養士）が引き受けています（10:32）', '取消したことを、直接伝えてください。', '正しい患者', 'ZERO の外で控え']) expect(text()).toContain(t)
    }
  })

  it('UI-6-9・UI-7-6 面を下に送ったまま取消しても、知らせの先頭（引き受けた人の行）が見えるように面を先頭に戻し、フォーカスは知らせにある', async () => {
    serve([() => json(list({ finalized: [row({ acceptance })] })), () => json(list({ cancelled: [cancelledRow({ acceptance })] }))], (op) => (op === 'cancel' ? json({ nutritionRequestId: 'A', cancelledAt: '2026-12-12T01:41:00Z' }) : undefined))
    const view = await open()
    const area = view.container
    area.setAttribute('role', 'tabpanel') // 診察画面では、面はタブの中身の区画（送られる区画）の中にある
    area.scrollTop = 240
    await toCancelDialog(/取り違え/)
    await waitFor(() => expect(text()).toContain('取消したことを、直接伝えてください。'))
    await waitFor(() => expect(area.scrollTop).toBe(0))
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement?.textContent).toContain('架空 栄子（管理栄養士）が引き受けています')
  })

  it('ほかの受付の依頼の取消の結果が分からず、組から消えていたら、取消されたと言い切らず、引き受けた人に確かめるよう出す', async () => {
    const earlier = row({ acceptance, encounterId: 'e-old', serviceDate: '2026-11-14' })
    serve([() => json(list({ earlierOpen: [earlier] })), () => json(list())], (op) => (op === 'cancel' ? fail500() : undefined))
    await open()
    const d = await toCancelDialog(/その他/)
    await waitFor(() => expect(d.textContent).toContain('取消できたか確かめられませんでした'))
    fireEvent.click(within(d).getByRole('button', { name: 'やめる' }))
    await waitFor(() => expect(text()).toContain('取消されたか、栄養指導の記録が作られています'))
    expect(text()).toContain('2026/11/14')
    expect(text()).toContain('引き受けた 架空 栄子（管理栄養士）に、直接確かめてください')
    expect(text()).not.toContain('取消しました')
  })

  it('窓を開いている間に引き受けられていた依頼を取消したら、読み直しで分かった引き受けた人に伝える文を足す', async () => {
    serve([() => json(list({ finalized: [row()] })), () => json(list({ cancelled: [cancelledRow({ acceptance })] }))], (op) => (op === 'cancel' ? json({ nutritionRequestId: 'A', cancelledAt: '2026-12-12T01:41:00Z' }) : undefined))
    await open()
    const d = await toCancelDialog(/その他/)
    expect(d.textContent).not.toContain('直接伝えてください')
    await waitFor(() => expect(text()).toContain('依頼を取消しました（10:41）。'))
    await waitFor(() => expect(text()).toContain('依頼を取消しました（10:41）。架空 栄子に、直接伝えてください。')) // 1行目に、することを先に書く（14.6）
    await waitFor(() => expect(text()).toContain('この依頼は、架空 栄子（管理栄養士）が引き受けています（10:32）'))
  })

  it('HZ-007 取消を送る前に頼んだ読みの応答が後から届いても、取消した依頼が有効な依頼に戻らない（14.4 の5 と同じ考え）', async () => {
    const old = deferred()
    serve([() => json(list({ finalized: [row()] })), () => old.promise, () => json(list({ cancelled: [cancelledRow()] }))], (op) => (op === 'cancel' ? json({ nutritionRequestId: 'A', cancelledAt: '2026-12-12T01:41:00Z' }) : undefined))
    await open()
    fireEvent.click(button('読み直す')) // 応答を止めた読み
    await toCancelDialog(/その他/)
    await waitFor(() => expect(text()).toContain('依頼を取消しました'))
    await waitFor(() => expect(screen.queryByRole('button', { name: '取消にする' })).toBeNull())
    await old.resolve(json(list({ finalized: [row()] })))
    expect(screen.queryByRole('button', { name: '取消にする' })).toBeNull()
    expect(summaries.at(-1)).toEqual({ kind: 'ok', drafts: 0, finalized: 0 })
  })
})

describe('REQ-412-1・HZ-510 下書きの保存・破棄（14.6。LU-4 と同じ形）', () => {
  it('破棄の 409（別の画面で保存されていた）では、破棄したと出さず、入力を残し、保存されている内容への切り替えを出す', async () => {
    serve([() => json(list({ myDrafts: [draft()] })), () => json(list({ myDrafts: [draft({ revision: 4, purpose: '別の画面の目的' })] }))], (op) => (op === 'discard' ? problem(409, 'draft-revision-conflict', { lastDraftedAt: '2026-12-12T01:20:00Z' }) : undefined))
    await open()
    fireEvent.click(button('下書きを破棄する'))
    fireEvent.click(within(await screen.findByRole('dialog', { name: '栄養指導の依頼の下書きを破棄する' })).getByRole('button', { name: '破棄する' }))
    await waitFor(() => expect(text()).toContain('別の画面で保存されています（10:20）'))
    expect(text()).not.toContain('破棄しました')
    expect(purpose().value).toBe('下書きの目的')
    expect(purpose().readOnly).toBe(true)
    fireEvent.click(button('保存されている内容に切り替える'))
    await waitFor(() => expect(purpose().value).toBe('別の画面の目的'))
    expect(purpose().readOnly).toBe(false)
  })

  it('破棄の照合の 409 では、破棄したと出さず、入力を残して読むだけにする', async () => {
    serve([() => json(list({ myDrafts: [draft()] }))], (op) => (op === 'discard' ? problem(409, 'nutrition-request-context-mismatch') : undefined))
    await open()
    fireEvent.click(button('下書きを破棄する'))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '破棄する' }))
    await waitFor(() => expect(text()).toContain('この画面は、開いている患者・受付と合いません。破棄していません。受付一覧から開き直してください'))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(purpose().value).toBe('下書きの目的')
    expect(purpose().readOnly).toBe(true)
  })

  it('HZ-007 破棄の応答が、別の受付の面を開いた後に届いても、その面の欄・知らせ・フォーカスが変わらない', async () => {
    const slow = deferred()
    fakeApi((call) => {
      if (call.method === 'GET' && call.url.endsWith('/nutrition-requests')) return json(call.url.includes('/e-1/') ? list({ myDrafts: [draft()] }) : list({ encounterId: 'e-2', myDrafts: [draft({ nutritionRequestId: 'E', purpose: '乙の目的' })] }))
      return call.url.endsWith('/discard') ? slow.promise : undefined
    })
    const props = { patient: haruko as unknown as PatientDetail, encounterStatus: 'in_examination' as const, encounterLine: '', accessReason: null, onSummary: () => undefined, onDirtyChange: () => undefined, onUnsavedChange: () => undefined, registerFlush: () => undefined, reloadToken: 0, revertable: false }
    const view = render(<NutritionRequestPanel key="1" encounterId="e-1" {...props} />)
    await waitFor(() => expect(purpose().value).toBe('下書きの目的'))
    fireEvent.click(button('下書きを破棄する'))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '破棄する' }))
    view.rerender(<NutritionRequestPanel key="2" encounterId="e-2" {...props} />)
    await waitFor(() => expect(purpose().value).toBe('乙の目的'))
    const before = { html: view.container.innerHTML, focus: document.activeElement }
    await slow.resolve(json({ nutritionRequestId: 'D' }))
    expect(view.container.innerHTML).toBe(before.html)
    expect(document.activeElement).toBe(before.focus)
  })

  it('最後の入力から3秒で1回だけ自動で保存し、空白だけの入力では下書きを作らない（記録の確定を止めない）', async () => {
    const calls = serve([() => json(list())], (op, call) => (op === 'nutrition-requests' ? json({ nutritionRequestId: 'N', revision: 1, lastDraftedAt: '2026-12-12T01:20:00Z' }, 201) : json({ nutritionRequestId: 'N', revision: Number(call.body!.expectedRevision) + 1, lastDraftedAt: '2026-12-12T01:20:30Z', complete: true })))
    await open()
    vi.useFakeTimers()
    fireEvent.change(purpose(), { target: { value: '　\n ' } })
    await act(() => vi.advanceTimersByTimeAsync(10000))
    expect(writes(calls)).toEqual([])
    expect(await flush!()).toBe(true)
    expect(writes(calls)).toEqual([])
    fireEvent.change(purpose(), { target: { value: '架空の目' } })
    await act(() => vi.advanceTimersByTimeAsync(2000))
    fireEvent.change(purpose(), { target: { value: '架空の目的' } })
    await act(() => vi.advanceTimersByTimeAsync(2900))
    expect(writes(calls)).toEqual([])
    await act(() => vi.advanceTimersByTimeAsync(5000))
    expect(writes(calls).map((c) => c.method)).toEqual(['POST', 'PUT'])
    expect(writes(calls)[1]!.body).toEqual({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: 1, purpose: '架空の目的', requestedGuidance: '', cautions: '' })
    expect(text()).toContain('保存しました（10:20）')
    expect(summaries.at(-1)).toEqual({ kind: 'ok', drafts: 1, finalized: 0 })
  })

  it('保存の前に頼んだ読みの応答が後から届いても、欄の文を保存の前の文に戻さない', async () => {
    const old = deferred()
    serve([() => json(list({ myDrafts: [draft()] })), () => old.promise], (op, call) => (op === 'draft' ? json({ nutritionRequestId: 'D', revision: Number(call.body!.expectedRevision) + 1, lastDraftedAt: '2026-12-12T01:20:30Z', complete: true }) : undefined))
    await open()
    fireEvent.click(button('読み直す'))
    fireEvent.change(purpose(), { target: { value: '直した目的' } })
    fireEvent.click(button('下書きを保存する'))
    await waitFor(() => expect(text()).toContain('保存しました（10:20）'))
    await old.resolve(json(list({ myDrafts: [draft()] })))
    expect(purpose().value).toBe('直した目的')
  })

  it('1000文字を超えた欄があるうちは、切り捨てて保存せず、画面を離れる前の保存も失敗として返す', async () => {
    const calls = serve([() => json(list())])
    await open()
    fireEvent.change(purpose(), { target: { value: 'あ'.repeat(1001) } })
    let saved: boolean | null = null
    await act(async () => {
      saved = await flush!()
    })
    expect(saved).toBe(false)
    expect(writes(calls)).toEqual([])
    expect(text()).toContain('保存していません（1000文字を超えた欄があります）')
    expect(purpose().value).toHaveLength(1001)
  })
})

describe('UI-4-7・UI-6-2 保存の失敗と回復（14.6）', () => {
  const created = () => json({ nutritionRequestId: 'N', revision: 1, lastDraftedAt: '2026-12-12T01:20:00Z' }, 201)
  const savedAs = (call: Call) => json({ nutritionRequestId: 'N', revision: Number(call.body!.expectedRevision) + 1, lastDraftedAt: '2026-12-12T01:20:30Z', complete: true })
  /** 1回目の保存だけが失敗する。 */
  const failOnce = () => {
    let failed = false
    return (op: string, call: Call) => {
      if (op === 'nutrition-requests') return created()
      if (op === 'discard') return json({ nutritionRequestId: 'N' })
      if (failed) return savedAs(call)
      failed = true
      return fail500()
    }
  }

  it.each(['自動の保存', '［下書きを保存する］'])('保存に失敗した後、%sで保存できたら、「保存できませんでした」を消す', async (how) => {
    serve([() => json(list())], failOnce())
    await open()
    fireEvent.change(purpose(), { target: { value: '架空の目的' } })
    fireEvent.click(button('下書きを保存する'))
    await waitFor(() => expect(text()).toContain('保存できませんでした。入力は残っています。'))
    vi.useFakeTimers()
    fireEvent.change(purpose(), { target: { value: '架空の目的の続き' } })
    if (how === '自動の保存') await act(() => vi.advanceTimersByTimeAsync(3500))
    else {
      fireEvent.click(button('下書きを保存する'))
      await act(() => vi.advanceTimersByTimeAsync(10))
    }
    expect(text()).toContain('保存しました（10:20）')
    expect(text()).not.toContain('保存できませんでした')
  })

  it('保存に失敗した下書きを破棄したら、失敗の文を残さない', async () => {
    serve([() => json(list())], failOnce())
    await open()
    fireEvent.change(purpose(), { target: { value: '架空の目的' } })
    fireEvent.click(button('下書きを保存する'))
    await waitFor(() => expect(text()).toContain('保存できませんでした'))
    fireEvent.click(button('下書きを破棄する'))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '破棄する' }))
    await waitFor(() => expect(text()).toContain('依頼の下書きを破棄しました。'))
    expect(text()).not.toContain('保存できませんでした')
  })

  it('保存できても、ほかの操作の失敗（取消できなかった理由）は消さない', async () => {
    serve([() => json(list({ finalized: [row()], myDrafts: [draft()] }))], (op, call) => (op === 'cancel' ? problem(409, 'not-order-author') : op === 'draft' ? savedAs(call) : undefined))
    await open()
    await toCancelDialog(/その他/)
    await waitFor(() => expect(text()).toContain('取消していません。取消できるのは依頼した医師だけです。'))
    fireEvent.change(purpose(), { target: { value: '直した目的' } })
    fireEvent.click(button('下書きを保存する'))
    await waitFor(() => expect(text()).toContain('保存しました（10:20）'))
    expect(text()).toContain('取消していません。取消できるのは依頼した医師だけです。')
  })

  it('欄を離れたら、3秒を待たずに保存する（検査の指示の面と同じ）', async () => {
    const calls = serve([() => json(list())], (op, call) => (op === 'nutrition-requests' ? created() : savedAs(call)))
    await open()
    fireEvent.change(purpose(), { target: { value: '架空の目的' } })
    expect(unsaved.at(-1)).toBe('input')
    fireEvent.blur(purpose())
    await waitFor(() => expect(writes(calls).map((c) => c.method)).toEqual(['POST', 'PUT']))
    await waitFor(() => expect(unsaved.at(-1)).toBe('none'))
    await waitFor(() => expect(summaries.at(-1)).toEqual({ kind: 'ok', drafts: 1, finalized: 0 }))
  })

  it('HZ-511 書いているあいだに別の画面で記録が確定された：入力を読めるまま残し、破棄すると画面を離れる前の保存が通る（行き止まりにしない）', async () => {
    const calls = serve([() => json(list())], (op) => (op === 'nutrition-requests' ? problem(409, 'encounter-examination-finished') : undefined))
    const view = await open()
    fireEvent.change(purpose(), { target: { value: '架空の目的' } })
    fireEvent.click(button('下書きを保存する'))
    await waitFor(() => expect(text()).toContain('入力は残っていますが、保存していません。'))
    view.rerender(panel({ encounterStatus: 'examination_finished' }))
    await waitFor(() => expect(text()).toContain('保存できていない依頼の入力が残っています。'))
    expect(purpose().value).toBe('架空の目的')
    expect(purpose().readOnly).toBe(true)
    expect(screen.queryByRole('button', { name: '内容を確かめて確定する' })).toBeNull()
    const before = writes(calls).length
    fireEvent.click(button('下書きを破棄する'))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '破棄する' }))
    await waitFor(() => expect(screen.queryByLabelText(/依頼の目的/)).toBeNull())
    expect(await flush!()).toBe(true)
    expect(writes(calls)).toHaveLength(before)
  })
})

describe('REQ-412-2・HZ-512 読めないときと、書けない受付（14.8）', () => {
  it('読み直しに失敗したら、前の内容と時点を残し、件数は「読めません」の側にする', async () => {
    serve([() => json(list({ finalized: [row()] })), fail500])
    await open()
    await waitFor(() => expect(summaries.at(-1)).toEqual({ kind: 'ok', drafts: 0, finalized: 1 }))
    fireEvent.click(button('読み直す'))
    await waitFor(() => expect(text()).toContain('読み直せませんでした。10:25 時点の内容です。'))
    expect(text()).toContain('Aの目的')
    await waitFor(() => expect(summaries.at(-1)).toEqual({ kind: 'failed' })) // 件数は、文の描画の後の副作用で届く
  })

  it('記録を確定した後の受付では、書く欄を出さず、確定した依頼の取消は残す', async () => {
    serve([() => json(list({ finalized: [row()] }))])
    await open({ encounterStatus: 'awaiting_billing', revertable: true })
    await waitFor(() => expect(button('取消にする').disabled).toBe(false))
    expect(screen.queryByLabelText(/依頼の目的/)).toBeNull()
    expect(text()).toContain('記録を確定した後の受付には栄養指導の依頼を足せません')
  })
})
