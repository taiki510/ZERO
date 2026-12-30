// #1460（PR #1463 の実装前の確かめの申し送り1）：検査の指示の確定の結果が分からないまま窓を閉じた後は、その指示を読むだけのままにし、確かめる操作を画面に残す
// （ui-guidelines.md UI-5-10 の(3)、lab-orders-ui.md 7節「内容を直して確定する経路を作らない」）。確かめ直しで、最初の確定がなかったと決まったときだけ、また書ける。
// 架空の患者・架空の検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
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

const at = '2026-12-04T01:30:00Z'
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail
const item = { itemNo: 1, releaseId: 'rel-1', code: 'ZL0001', name: '架空検査ア', source: 'ZERO架空マスタ', version: '2026.12.1', specimen: 'blood', availability: 'ok' }
const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string | null, extra: Record<string, unknown> = {}) => reply({ type: type === null ? 'about:blank' : `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

type Body = Record<string, unknown>
type Order = { revision: number; destination: string; finalizedBy: string | null }

/** 下書き2つを持つ偽のサーバー。確定は、本物と同じく「同じ requestId の確定 → 確定済み → 版」の順に見る。next に置いた答えは、書き込まずに返す（wrote なら、書き込んでから返す）。 */
function serve() {
  const orders: Record<string, Order> = { 'lo-1': { revision: 1, destination: 'outside', finalizedBy: null }, 'lo-2': { revision: 1, destination: 'outside', finalizedBy: null } }
  const finalizes: { id: string; body: Body }[] = []
  const next: { wrote: boolean; answer: () => Response }[] = []
  const content = (o: Order) => ({ timing: 'next_visit', scheduledOn: null, destination: o.destination, items: [item] })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Body) : {}
      if (url === '/api/encounters/e-1/lab-orders') {
        const all = Object.entries(orders)
        return reply({
          encounterId: 'e-1', patientId: 'p-1', cancelled: [], otherDrafts: [], due: [],
          myDrafts: all.filter(([, o]) => o.finalizedBy === null).map(([labOrderId, o]) => ({ labOrderId, versionNumber: 1, revision: o.revision, lastDraftedAt: at, complete: true, ...content(o) })),
          finalized: all.filter(([, o]) => o.finalizedBy !== null).map(([labOrderId, o]) => ({ labOrderId, versionId: `${labOrderId}-v1`, versionNumber: 1, author: { staffId: 'd-1', displayName: '架空 一郎' }, finalizedAt: at, progress: 'Ordered', authoredByMe: true, ...content(o) })),
        })
      }
      const [, id, action] = /^\/api\/lab-orders\/([^/]+)\/(draft|finalize)$/.exec(url) ?? []
      if (action === 'draft') {
        orders[id].revision++
        orders[id].destination = String(body.destination)
        return reply({ revision: orders[id].revision, lastDraftedAt: at, complete: true, availability: [] })
      }
      if (action === 'finalize') {
        finalizes.push({ id, body })
        const o = orders[id]
        const special = next.shift()
        if (special !== undefined && !special.wrote) return special.answer()
        if (o.finalizedBy === null && body.expectedRevision !== o.revision) return problem(409, 'draft-revision-conflict', { lastDraftedAt: at })
        if (o.finalizedBy !== null && o.finalizedBy !== body.requestId) return problem(409, 'draft-already-finalized')
        o.finalizedBy = String(body.requestId)
        return special === undefined ? reply({ labOrderId: id, versionId: `${id}-v1`, finalizedAt: at }) : special.answer()
      }
      if (url === '/api/lab-sets') return reply({ sets: [] })
      if (url.startsWith('/api/order-masters/lab-tests?')) return reply({ items: [item] })
      return reply({}, 404)
    }),
  )
  return { orders, finalizes, next }
}

const settle = () => act(async () => void (await new Promise((r) => setTimeout(r, 20))))
const press = async (el: HTMLElement) => {
  fireEvent.click(el)
  await settle()
}
const maybeCard = (n: number) => screen.queryByRole('article', { name: new RegExp(`^検査の指示${n}　下書き`) })
const card = (n = 1) => {
  const el = maybeCard(n)
  if (el === null) throw new Error(`検査の指示${n} の下書きがない`)
  return el
}
const button = (name: string, el: HTMLElement) => within(el).getByRole<HTMLButtonElement>('button', { name })
const check = (n = 1) => button('確定されたか確かめる', card(n))
const inside = (n = 1) => within(card(n)).getByRole<HTMLInputElement>('radio', { name: '院内' })

const lost = (): Response => {
  throw new TypeError('network')
}

/** 1つ目の指示の確定の結果が分からないまま、窓を閉じる。 */
async function closedUnknown(first: { wrote: boolean; answer: () => Response } = { wrote: true, answer: lost }) {
  const server = serve()
  const onForbidden = vi.fn()
  render(
    <PatientsEnvContext value={{ onUnauthorized: () => undefined, onForbidden }}>
      <LabOrderPanel
        encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate="2026-12-04" encounterLine="本日 09:02 受付　内科"
        onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined}
      />
    </PatientsEnvContext>,
  )
  await waitFor(() => expect(maybeCard(1)).not.toBeNull())
  await settle()
  await press(button('内容を確かめて確定する', card()))
  server.next.push(first)
  await press(button('確定する', screen.getByRole('dialog')))
  expect(screen.getByRole('dialog').textContent).toContain('確定できたかどうか確かめられませんでした')
  await press(button('やめる', screen.getByRole('dialog')))
  expect(screen.queryByRole('dialog')).toBeNull()
  return { server, onForbidden }
}

/** 1つ目の指示を直せない・破棄できない・別の確定へ進めない。 */
function expectLocked() {
  expect(inside().disabled).toBe(true)
  for (const name of ['行を消す', '下書きを保存する', '下書きを破棄する', '内容を確かめて確定する']) expect(button(name, card()).disabled, name).toBe(true)
  expect(within(card()).getByRole<HTMLInputElement>('combobox', { name: '検査を足す' }).readOnly).toBe(true)
}

describe('#1460 検査の指示の確定の結果が分からないまま窓を閉じた後（UI-5-10 の(3)）', () => {
  it.each([
    ['応答がない', lost],
    ['500', () => problem(500, null)],
    ['502', () => problem(502, null)],
    ['503（commit-outcome-unknown）', () => problem(503, 'commit-outcome-unknown')],
    ['200 だが中身が読めない', () => reply({})],
  ])('%s：その指示は読むだけのままで、確かめる操作が残りフォーカスがそこにある。同じ要求で送り直し、確定できていれば確定した指示に移る', async (_, answer) => {
    const { server } = await closedUnknown({ wrote: true, answer })
    expectLocked()
    expect(card().textContent).toContain('この検査の指示を確定できたかどうか、まだ確かめていません')
    expect(document.activeElement).toBe(check())
    await press(check())
    expect(server.finalizes).toHaveLength(2)
    expect(server.finalizes[1]).toEqual(server.finalizes[0])
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.getByText(/検査の指示を確定しました/)).toBeTruthy()
    expect(screen.getByRole('article', { name: '確定した検査の指示1' }).textContent).toContain('外注')
    expect(maybeCard(2)).toBeNull() // 残るのは、もう1つの下書きだけ
    expect(inside().disabled).toBe(false)
  })

  it('ほかの下書きは書けて、確定もできる。1つ目は読むだけのままで、確かめる操作も残る', async () => {
    const { server } = await closedUnknown({ wrote: false, answer: lost })
    expect(within(card(2)).queryByRole('button', { name: '確定されたか確かめる' })).toBeNull()
    await press(inside(2))
    expect(inside(2).checked).toBe(true)
    await press(button('内容を確かめて確定する', card(2)))
    await press(button('確定する', screen.getByRole('dialog')))
    expect([server.orders['lo-2'].destination, server.orders['lo-2'].finalizedBy === null]).toEqual(['inside', false])
    expect(server.orders['lo-1'].finalizedBy).toBeNull()
    expectLocked()
    await press(check())
    expect(server.finalizes.at(-1)).toEqual(server.finalizes[0])
    expect(maybeCard(1)).toBeNull()
  })

  it('最初の確定が届いていた指示は、ほかの操作で一覧を読み直した時点で確定した指示に移る（確かめる操作を残さない）', async () => {
    await closedUnknown({ wrote: true, answer: lost })
    await press(button('内容を確かめて確定する', card(2)))
    await press(button('確定する', screen.getByRole('dialog')))
    expect(screen.getAllByRole('article', { name: /^確定した検査の指示/ })).toHaveLength(2)
    expect(screen.queryByRole('button', { name: '確定されたか確かめる' })).toBeNull()
  })

  it.each([
    ['応答がない', lost],
    ['403', () => problem(403, 'forbidden')],
    ['404', () => problem(404, null)],
    ['400（符号なし）', () => problem(400, null)],
    ['409 encounter-cancelled', () => problem(409, 'encounter-cancelled')],
    ['409 request-id-reused', () => problem(409, 'request-id-reused')],
    ['500', () => problem(500, null)],
  ])('確かめ直しが %s：最初の確定がなかったとは決まらないので、分からないままにし、窓を閉じてもまた書けるようにしない', async (name, answer) => {
    const { server, onForbidden } = await closedUnknown()
    server.next.push({ wrote: false, answer })
    await press(check())
    expect(screen.getByRole('dialog').textContent).toContain('確定できたかどうか確かめられませんでした')
    expect(document.body.textContent).not.toContain('確定できませんでした')
    expect(onForbidden).toHaveBeenCalledTimes(name === '403' ? 1 : 0)
    await press(button('やめる', screen.getByRole('dialog')))
    expectLocked()
    expect(document.activeElement).toBe(check())
    await press(check())
    expect(server.finalizes[2]).toEqual(server.finalizes[0])
    expect(screen.getByRole('article', { name: '確定した検査の指示1' })).toBeTruthy()
  })

  it('確かめ直しで、最初の確定がなかったと決まった（使えない検査がある）：窓を閉じて理由を出し、また書ける', async () => {
    const { server } = await closedUnknown({ wrote: false, answer: lost })
    server.next.push({ wrote: false, answer: () => problem(409, 'master-entry-unavailable', { items: [{ itemNo: 1, reason: 'unavailable' }] }) })
    await press(check())
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.getByText(/確定できない行があります/)).toBeTruthy()
    expect(within(card()).queryByRole('button', { name: '確定されたか確かめる' })).toBeNull()
    expect(inside().disabled).toBe(false)
  })

  it('確かめ直しで、別の画面で保存されていたと分かった（最初の確定はなかった）：保存されている内容に切り替えるまで書けない', async () => {
    const { server } = await closedUnknown({ wrote: false, answer: lost })
    Object.assign(server.orders['lo-1'], { revision: 9, destination: 'inside' })
    await press(check())
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(within(card()).queryByRole('button', { name: '確定されたか確かめる' })).toBeNull()
    expect(inside().disabled).toBe(true)
    await press(button('保存されている内容に切り替える', card()))
    expect([inside().checked, inside().disabled]).toEqual([true, false])
  })
})
