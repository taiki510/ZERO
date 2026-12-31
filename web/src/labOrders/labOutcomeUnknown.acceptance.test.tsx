// #1508（リスクA）の受入テスト（実装前。テスト担当）：検査の指示の取消・作成が 5xx のとき、できたか確かめられないことを出し、読み直した今の状態を見せる。
// 直す前の動き：取消は 503 のほかの 5xx で「取消できませんでした」と言い切り、作成はどの 5xx でも「作れませんでした」と言い切って一覧を読み直さない。
// 見せ方は #821 の画面の設計の6節（「依頼の面と同じ形」）と、lab-orders-ui.md 7節（窓を閉じず［取消されたか確かめる］。同じ requestId で送り直す）。
// 確定の 5xx は #1460 で直っていて、labFinalizeUnknown.test.tsx が確かめている。ここでは繰り返さない。
// 知らせの置き場・部品は決めない（文と、読み直した後の一覧と、送った要求だけを見る）。架空の患者・架空の検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { LabOrderPanel } from './LabOrderPanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Body = Record<string, unknown>
const at = '2026-12-04T01:30:00Z'
const me = { staffId: 'd-1', displayName: '架空 一郎' }
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail
const item = { itemNo: 1, releaseId: 'rel-1', code: 'ZL0001', name: '架空検査ア', source: 'ZERO架空マスタ', version: '2026.12.1', specimen: 'blood', availability: 'ok' }
const content = { timing: 'next_visit', scheduledOn: null, destination: 'outside', items: [item] }
const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string | null) => reply({ type: type === null ? 'about:blank' : `urn:zero:problem:${type}`, title: 'x', status }, status)
const lost = (): Response => {
  throw new TypeError('network')
}
/** 書き込みの応答の失敗（終わったかどうかが分からないもの）。 */
const failures = [
  ['500（internal-error）', () => problem(500, 'internal-error')],
  ['502', () => problem(502, null)],
  ['504', () => problem(504, null)],
] as const

/** 1つの書き込みへの特別な答え。wrote なら、サーバーでは終わってから answer を返す。hold は、答えを止める。 */
type Special = { readonly wrote: boolean; readonly answer: () => Response; readonly hold?: Promise<void> }

/** 確定した指示（この受付の lo-1 と、前の受付で出した lo-due）と、下書きを覚える偽のサーバー。書き込みは、本物と同じく requestId で1回にまとめる。 */
function serve() {
  const cancelled = new Map<string, { requestId: string; cause: string; reason: string }>()
  const created = new Map<string, string>()
  const cancels: { id: string; body: Body }[] = []
  const creates: Body[] = []
  const next: Special[] = []
  /** 一覧の読みの失敗（先頭から1つずつ使う）。 */
  const lists: (() => Response)[] = []
  const reads = { count: 0 }
  const order = (id: string) => ({ labOrderId: id, versionId: `${id}-v1`, versionNumber: 1, author: me, finalizedAt: at, progress: 'Ordered', authoredByMe: true, ...content })
  const cancelOnce = (id: string, body: Body): Response => {
    const had = cancelled.get(id)
    if (had !== undefined && had.requestId !== body.requestId) return problem(409, 'already-cancelled')
    if (had === undefined) cancelled.set(id, { requestId: String(body.requestId), cause: String(body.cause), reason: String(body.reason) })
    return reply({ cancelledAt: at })
  }
  const createOnce = (body: Body): Response => {
    const requestId = String(body.requestId)
    const had = created.get(requestId)
    if (had === undefined) created.set(requestId, `lo-new-${created.size + 1}`)
    return reply({ labOrderId: created.get(requestId), revision: 1 }, had === undefined ? 201 : 200)
  }
  const write = async (work: () => Response): Promise<Response> => {
    const special = next.shift()
    if (special === undefined) return work()
    await special.hold
    if (special.wrote) work()
    return special.answer()
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Body) : {}
      if (url === '/api/encounters/e-1/lab-orders' && method === 'GET') {
        reads.count++
        const instead = lists.shift()
        if (instead !== undefined) return instead()
        const mine = cancelled.get('lo-1')
        return reply({
          encounterId: 'e-1', patientId: 'p-1', otherDrafts: [],
          myDrafts: [...created.values()].map((labOrderId) => ({ labOrderId, versionNumber: 1, revision: 1, lastDraftedAt: at, complete: false, timing: null, scheduledOn: null, destination: null, items: [] })),
          finalized: mine === undefined ? [order('lo-1')] : [],
          cancelled: mine === undefined ? [] : [{ ...order('lo-1'), cause: mine.cause, reason: mine.reason, cancelledBy: me, cancelledAt: at }],
          due: cancelled.has('lo-due') ? [] : [{ ...order('lo-due'), orderEncounterId: 'e-0', orderedOn: '2026-11-06' }],
        })
      }
      if (url === '/api/encounters/e-1/lab-orders' && method === 'POST') {
        creates.push(body)
        return write(() => createOnce(body))
      }
      const [, id] = /^\/api\/lab-orders\/([^/]+)\/cancel$/.exec(url) ?? []
      if (id !== undefined) {
        cancels.push({ id, body })
        return write(() => cancelOnce(id, body))
      }
      if (url === '/api/lab-sets') return reply({ sets: [] })
      if (url.startsWith('/api/order-masters/lab-tests?')) return reply({ items: [item] })
      return reply({}, 404)
    }),
  )
  return { cancelled, created, cancels, creates, next, lists, reads }
}

const settle = () => act(async () => void (await new Promise((r) => setTimeout(r, 20))))
const press = async (el: HTMLElement) => {
  if (!el.matches(':disabled')) el.focus() // 本物のブラウザと同じく、押したボタンにフォーカスを移す
  fireEvent.click(el)
  await settle()
}
const dialog = () => screen.queryByRole('dialog')
const inDialog = (name: string) => within(screen.getByRole('dialog')).getByRole<HTMLButtonElement>('button', { name })
const pageText = () => document.body.textContent ?? ''
/** 知らせ（完了・注意・エラー）の文。見出しやボタンの文は数えない。 */
const notices = () => [...screen.queryAllByRole('alert'), ...screen.queryAllByRole('status'), ...document.querySelectorAll('.notice, [data-kind]')].map((n) => n.textContent ?? '').join('\n')
const notOnBody = () => expect(document.activeElement === null || document.activeElement === document.body, 'フォーカスが body に落ちた').toBe(false)

const cannotTellCancel = /取消できたか(どうか)?確かめられませんでした/
const cannotTellCreate = /作れたか(どうか)?確かめられませんでした/
/** 終わっていないと言い切る文（サーバーでは終わっていることがあるので、出してはならない）。 */
function expectNotDenied() {
  for (const wrong of ['取消できませんでした', '取消していません', '作れませんでした', '作っていません']) expect(pageText()).not.toContain(wrong)
}

async function open() {
  const server = serve()
  const onForbidden = vi.fn()
  const view = render(
    <PatientsEnvContext value={{ onUnauthorized: () => undefined, onForbidden }}>
      <LabOrderPanel
        encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate="2026-12-04" encounterLine="本日 09:02 受付　内科"
        onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined}
      />
    </PatientsEnvContext>,
  )
  await screen.findByRole('article', { name: '確定した検査の指示1' })
  await settle()
  return { server, view, onForbidden }
}

type Kind = 'この受付の指示' | '前の受付の指示'
const idOf: Record<Kind, string> = { この受付の指示: 'lo-1', 前の受付の指示: 'lo-due' }
/** この面に、有効な指示として残っているか（［取消にする］のある行）。 */
function activeRow(kind: Kind): HTMLElement | null {
  if (kind === 'この受付の指示') return screen.queryByRole('article', { name: '確定した検査の指示1' })
  return screen.queryAllByRole('listitem').find((li) => li.textContent?.includes('指示の日')) ?? null
}

/** 取消の窓で区分と理由を入れて送る。first は最初の答え。 */
async function cancel(kind: Kind, first: Special) {
  const opened = await open()
  await press(within(activeRow(kind)!).getByRole('button', { name: '取消にする' }))
  fireEvent.click(within(screen.getByRole('dialog')).getAllByRole('radio')[1])
  fireEvent.change(within(screen.getByRole('dialog')).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
  opened.server.next.push(first)
  await press(inDialog('取消にする'))
  return opened
}

describe('#1508 受入条件1：検査の指示の取消が 5xx（終わったかどうか分からない）', () => {
  it.each(failures)('%s：「取消できませんでした」と言い切らず、確かめられないことを出す。窓は閉じず、［取消されたか確かめる］は同じ requestId・同じ本文で送る（二重に取消さない）', async (_, answer) => {
    const { server } = await cancel('この受付の指示', { wrote: true, answer })
    expect(pageText()).toMatch(cannotTellCancel)
    expectNotDenied()
    await press(inDialog('取消されたか確かめる'))
    expect(server.cancels).toHaveLength(2)
    expect(server.cancels[1]).toEqual(server.cancels[0])
    expect(server.cancels[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedVersionId: 'lo-1-v1' })
    expect(dialog()).toBeNull()
    expect(activeRow('この受付の指示')).toBeNull()
    expect(pageText()).toContain('この受付で取消した検査の指示（1件）')
    expect(pageText()).not.toMatch(cannotTellCancel)
  })

  describe.each(['この受付の指示', '前の受付の指示'] as const)('%s', (kind) => {
    const answers = [failures[0], ['503（commit-outcome-unknown）', () => problem(503, 'commit-outcome-unknown')], ['応答がない', lost]] as const

    it.each(answers)('%s のまま［やめる］で閉じた。サーバーでは取消が終わっていた：一覧を読み直し、有効な指示として残さず、取消の結果か「確かめられない」ことを知らせる', async (_, answer) => {
      const { server } = await cancel(kind, { wrote: true, answer })
      const before = server.reads.count
      await press(inDialog('やめる'))
      expect(dialog()).toBeNull()
      expect(server.reads.count, '一覧を読み直す').toBeGreaterThan(before)
      expect(activeRow(kind), '取消された指示を有効な指示として残さない').toBeNull()
      expect(notices()).toMatch(/取消(できたか(どうか)?確かめられませんでした|されていました|されています|しました)/)
      expectNotDenied()
      expect(server.cancels).toHaveLength(1)
      notOnBody()
    })

    it.each(answers)('%s のまま［やめる］で閉じた。サーバーでは取消が始まっていなかった：一覧を読み直し、有効な指示のまま見せ、取消されたと書かず、もう一度取消せる', async (_, answer) => {
      const { server } = await cancel(kind, { wrote: false, answer })
      const before = server.reads.count
      await press(inDialog('やめる'))
      expect(server.reads.count, '一覧を読み直す').toBeGreaterThan(before)
      expect(activeRow(kind)).not.toBeNull()
      expect(notices()).toMatch(/取消(できたか(どうか)?確かめられませんでした|されていません)/)
      expect(notices()).not.toMatch(/取消しました|取消されていました/)
      notOnBody()
      await press(within(activeRow(kind)!).getByRole('button', { name: '取消にする' }))
      fireEvent.click(within(screen.getByRole('dialog')).getAllByRole('radio')[1])
      fireEvent.change(within(screen.getByRole('dialog')).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
      await press(inDialog('取消にする'))
      expect(server.cancelled.has(idOf[kind])).toBe(true)
      expect(activeRow(kind)).toBeNull()
      expect(pageText(), '取消できたら、前の知らせを残さない（UI-4-7）').not.toMatch(cannotTellCancel)
    })
  })

  it('［やめる］の後の読み直しも失敗した：「確かめられませんでした」が残り、取消できた・できなかったのどちらとも書かない。［読み直す］で今の状態が出る', async () => {
    const { server } = await cancel('この受付の指示', { wrote: true, answer: failures[0][1] })
    server.lists.push(failures[0][1])
    await press(inDialog('やめる'))
    expect(notices()).toMatch(cannotTellCancel)
    expect(notices()).not.toMatch(/取消しました|取消されていました/)
    expectNotDenied()
    await press(screen.getByRole('button', { name: '読み直す' }))
    expect(activeRow('この受付の指示')).toBeNull()
    expect(pageText()).toContain('この受付で取消した検査の指示（1件）')
    expectNotDenied()
  })

  it.each([
    ['403', () => problem(403, 'forbidden')],
    ['404', () => problem(404, null)],
    ['400（符号なし）', () => problem(400, null)],
    ['500', () => problem(500, 'internal-error')],
  ])('結果が分からない後の［取消されたか確かめる］が %s：最初の取消がなかったとは決まらないので、「取消できませんでした」と言い切らず、理由を書き直して別の取消を送らせない', async (name, answer) => {
    const { server, onForbidden } = await cancel('この受付の指示', { wrote: true, answer: failures[0][1] })
    server.next.push({ wrote: false, answer })
    await press(inDialog('取消されたか確かめる'))
    expect(pageText()).toMatch(cannotTellCancel)
    expectNotDenied()
    expect(onForbidden).toHaveBeenCalledTimes(name === '403' ? 1 : 0)
    // 窓が残っているなら、中身は書き換えられないまま
    for (const field of within(document.body).queryAllByLabelText<HTMLTextAreaElement>(/取消の理由/)) expect(field.readOnly).toBe(true)
    expect(server.cancels[1]).toEqual(server.cancels[0])
  })

  it('最初の取消が 403（権限がない）：取消されていないと決まるので、「確かめられませんでした」と書かず、セッションを問い直す（今も通る。5xx と混ぜないことの確かめ）', async () => {
    const { server, onForbidden } = await cancel('この受付の指示', { wrote: false, answer: () => problem(403, 'forbidden') })
    expect(pageText()).not.toMatch(cannotTellCancel)
    expect(onForbidden).toHaveBeenCalledTimes(1)
    expect(server.cancelled.size).toBe(0)
    expect(activeRow('この受付の指示')).not.toBeNull()
  })

  it('応答を待つ間に画面が消えた（別の患者を開いた・ロックした）：遅れて届いた 500 で、前の患者の一覧を読み直さず、送り直しもしない（今も通る）', async () => {
    let release: () => void = () => undefined
    const { server, view } = await cancel('この受付の指示', { wrote: true, answer: failures[0][1], hold: new Promise((r) => (release = r)) })
    const before = server.reads.count
    view.unmount()
    release()
    await settle()
    expect(server.cancels).toHaveLength(1)
    expect(server.reads.count).toBe(before)
  })
})

describe('#1508 受入条件1：検査の指示の作成が 5xx（終わったかどうか分からない）', () => {
  const newOrder = () => screen.getByRole<HTMLButtonElement>('button', { name: '新しい検査の指示を書く' })
  const drafts = () => screen.queryAllByRole('article', { name: /^検査の指示\d　下書き/ })
  const answers = [...failures, ['503（commit-outcome-unknown）', () => problem(503, 'commit-outcome-unknown')] as const, ['応答がない', lost] as const]

  it.each(answers)('%s。サーバーでは作れていた：一覧を読み直して、できている下書きを1つだけ見せ、「作れませんでした」と言い切らない', async (_, answer) => {
    const { server } = await open()
    const before = server.reads.count
    server.next.push({ wrote: true, answer })
    await press(newOrder())
    expect(server.reads.count, '一覧を読み直す').toBeGreaterThan(before)
    expect(drafts()).toHaveLength(1)
    expect(notices()).toMatch(/作れたか(どうか)?確かめられませんでした|作られていました|作れていました|できていました/)
    expectNotDenied()
    expect(server.creates).toHaveLength(1)
  })

  it.each(answers)('%s。一覧を読み直しても下書きがない：作れたか確かめられないことを出す。もう一度押すと同じ requestId で送る（遅れて届いた1回目と合わせて2件にならない）', async (_, answer) => {
    const { server } = await open()
    const before = server.reads.count
    server.next.push({ wrote: false, answer })
    await press(newOrder())
    expect(server.reads.count, '一覧を読み直す').toBeGreaterThan(before)
    expect(drafts()).toHaveLength(0)
    expect(notices()).toMatch(/作れたか(どうか)?確かめられませんでした|作られていません/)
    expectNotDenied()
    await press(newOrder())
    expect(server.creates).toHaveLength(2)
    expect(server.creates[1]).toEqual(server.creates[0])
    expect(server.creates[0]).toMatchObject({ patientId: 'p-1' })
    expect(server.created.size).toBe(1)
    expect(drafts()).toHaveLength(1)
    expect(pageText(), '作れたら、前の知らせを残さない（UI-4-7）').not.toMatch(cannotTellCreate)
  })

  it('一覧の読み直しも失敗した：「作れたか確かめられませんでした」が残る。［読み直す］で、できている下書きが出る', async () => {
    const { server } = await open()
    server.next.push({ wrote: true, answer: failures[0][1] })
    server.lists.push(failures[0][1])
    await press(newOrder())
    expect(notices()).toMatch(cannotTellCreate)
    expectNotDenied()
    await press(screen.getByRole('button', { name: '読み直す' }))
    expect(drafts()).toHaveLength(1)
    expect(server.created.size).toBe(1)
  })

  it('403（権限がない）：作れていないと決まるので「確かめられませんでした」と書かず、下書きも増えない（今も通る）', async () => {
    const { server, onForbidden } = await open()
    server.next.push({ wrote: false, answer: () => problem(403, 'forbidden') })
    await press(newOrder())
    expect(pageText()).not.toMatch(cannotTellCreate)
    expect(onForbidden).toHaveBeenCalledTimes(1)
    expect(drafts()).toHaveLength(0)
  })
})

// ---- PR #1528 のレビューで足した試験（上の試験は変えていない） ----

describe('#1508 受入条件1：続けて2件の取消が分からなかった・知らせが頼む操作', () => {
  const fill = async () => {
    fireEvent.click(within(screen.getByRole('dialog')).getAllByRole('radio')[1])
    fireEvent.change(within(screen.getByRole('dialog')).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
  }
  const notes = () => [...document.querySelectorAll<HTMLElement>('.notice, [data-kind]')].filter((n) => /検査の指示/.test(n.textContent ?? '') && /取消|作れたか/.test(n.textContent ?? ''))

  it('1件目は取消が終わっていて、2件目は終わっていなかった：2件目の答えだけが先頭に出る（1件目の「取消されていました」を、2件目の答えと読ませない）。どの指示のことかが、検査の名前で分かる', async () => {
    const { server } = await cancel('前の受付の指示', { wrote: true, answer: failures[0][1] })
    await press(inDialog('やめる'))
    expect(notes()[0].textContent).toMatch(/の受付で出した検査の指示（血液：架空検査ア）を取消できたか確かめられませんでした/)
    await press(within(activeRow('この受付の指示')!).getByRole('button', { name: '取消にする' }))
    await fill()
    server.next.push({ wrote: false, answer: failures[0][1] })
    await press(inDialog('取消にする'))
    await press(inDialog('やめる'))
    expect(notes()).toHaveLength(1)
    expect(notes()[0].textContent).toContain('検査の指示（血液：架空検査ア）を取消できたか確かめられませんでした。読み直したところ、まだ取消されていません。')
    expect(notes()[0].textContent).not.toContain('の受付で出した')
    expect(document.activeElement?.contains(notes()[0])).toBe(true)
  })

  it('2件とも終わっていなかった：後の取消の知らせが先に並び、前の知らせも残る', async () => {
    const { server } = await cancel('前の受付の指示', { wrote: false, answer: failures[0][1] })
    await press(inDialog('やめる'))
    await press(within(activeRow('この受付の指示')!).getByRole('button', { name: '取消にする' }))
    await fill()
    server.next.push({ wrote: false, answer: failures[0][1] })
    await press(inDialog('取消にする'))
    await press(inDialog('やめる'))
    expect(notes().map((n) => (n.textContent ?? '').includes('の受付で出した'))).toEqual([false, true])
  })

  it.each(['この受付の指示', '前の受付の指示'] as const)('%sがまだ取消されていない：知らせの中の［取消にする］から、その指示の取消の窓が開いて取消せる。できたら、フォーカスは完了の知らせへ', async (kind) => {
    const { server } = await cancel(kind, { wrote: false, answer: failures[0][1] })
    await press(inDialog('やめる'))
    await press(within(notes()[0]).getByRole('button', { name: '取消にする' }))
    expect(screen.getByRole('dialog').textContent).toContain('架空検査ア')
    await fill()
    await press(inDialog('取消にする'))
    expect(server.cancels[1].id).toBe(idOf[kind])
    expect(server.cancels[1].body.requestId).not.toBe(server.cancels[0].body.requestId)
    expect(server.cancelled.has(idOf[kind])).toBe(true)
    expect(document.activeElement?.textContent).toMatch(/検査の指示を取消しました（/)
  })

  it('前の取消が断られた知らせは、取消し直して成功したら残らない', async () => {
    const { server } = await cancel('この受付の指示', { wrote: false, answer: () => problem(429, 'too-many-requests') })
    expect(pageText()).toContain('取消できませんでした')
    await press(within(activeRow('この受付の指示')!).getByRole('button', { name: '取消にする' }))
    await fill()
    await press(inDialog('取消にする'))
    expect(server.cancelled.has('lo-1')).toBe(true)
    expect(pageText()).not.toContain('取消できませんでした')
  })

  it('作成が分からず、読み直しても下書きがない：知らせの中の［もう一度作る］は、同じ requestId で送る', async () => {
    const { server } = await open()
    server.next.push({ wrote: false, answer: failures[0][1] })
    await press(screen.getByRole('button', { name: '新しい検査の指示を書く' }))
    await press(within(notes()[0]).getByRole('button', { name: 'もう一度作る' }))
    expect(server.creates).toHaveLength(2)
    expect(server.creates[1]).toEqual(server.creates[0])
    expect(server.created.size).toBe(1)
    expect(notes()).toHaveLength(0)
  })

  it.each([
    ['成功した', false],
    ['また失敗した', true],
  ] as const)('読み直しも失敗した：［読み直す］は知らせの中に1つだけ出る。押して%sとき、フォーカスは body に落ちず知らせに移る', async (_, fails) => {
    const { server } = await cancel('この受付の指示', { wrote: false, answer: failures[0][1] })
    server.lists.push(failures[0][1])
    await press(inDialog('やめる'))
    expect(notes()[0].textContent).toContain('［読み直す］を押してください。')
    if (fails) server.lists.push(failures[0][1])
    await press(within(notes()[0]).getByRole('button', { name: '読み直す' }))
    expect(document.activeElement?.contains(notes()[0])).toBe(true)
    expect(document.activeElement).not.toBe(document.body)
    expect(notes()[0].textContent).toContain(fails ? '［読み直す］を押してください。' : 'まだ取消されていません')
  })
})
