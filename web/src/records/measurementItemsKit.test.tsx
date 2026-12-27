// #531（測定の項目の設定の画面MS。管理者。リスクA。REQ-106 の1・3）の受入テストの共通の部品。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/preinterview.md 15.8〜15.10・15.13・17節。部品の名前は設計にないので、業務の枠（Workspace）を描き、左の列の［測定の項目の設定］から入る。
// 偽のサーバーは、実装済みのサーバー（PreinterviewEndpoints.cs の ListMeasurementItems・CreateMeasurementItem・AddStandardMeasurementItems・UpdateMeasurementItem）の判定の順・符号・項目名を写した：
//   - 範囲は、読みでは文字（"40.0"）、書きでは数だけを受ける（文字は 400。PR #1279 の動作確認の「既存の問題」）
//   - 名前は、読んだものと文字がすべて同じときだけ通す（400 measurement-item-immutable-field）
//   - 同じに見える名前の 409 の itemId は、相手が使っている項目のときだけ付く。標準の名前とも重なっているかは、応答から分からない（PR #1279 の臨床安全 R1）
// 実装の PR でサーバーの応答に項目を足したら（17.5 の lastChange、R1 の見分け）、この偽のサーバーにも同じ名前で足す。架空の項目だけを使う。
// ファイルの名前が *.test.tsx なのは questionnaires/testkit.test.tsx と同じ理由（CI の判定）。末尾に偽のサーバー自身の試験を置く。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { asAdmin, settle, squeeze } from '../questionnaires/itemsKit.test'
import { nav, problem, reply, serve, show, type Call, type Json, type Server } from '../questionnaires/testkit.test'

export const heading = '測定の項目の設定'
export const adminPath = '/api/admin/measurement-items'
export const itemsGet = /^\/api\/measurement-items$/
export const itemPut = /^\/api\/admin\/measurement-items\/[^/]+$/
export const itemPost = /^\/api\/admin\/measurement-items$/

export type ItemRow = {
  readonly itemId: string; readonly code: string; readonly standardKind: string | null; name: string; readonly unit: string; readonly decimalPlaces: number
  rangeLow: string | null; rangeHigh: string | null; displayOrder: number; active: boolean; revision: number
}
/** 標準の7つ（設計メモ 5.2 の表。並び順はサーバーの AddStandardItems と同じ）。 */
export const standards = [
  ['systolic_bp', '血圧（上）', 'mm[Hg]', 0, 'mmHg'], ['diastolic_bp', '血圧（下）', 'mm[Hg]', 0, 'mmHg'], ['pulse_rate', '脈拍', '/min', 0, '回/分'], ['body_temperature', '体温', 'Cel', 1, '℃'],
  ['body_height', '身長', 'cm', 1, 'cm'], ['body_weight', '体重', 'kg', 1, 'kg'], ['spo2', 'SpO2', '%', 0, '%'],
] as const
export type StandardKind = (typeof standards)[number][0]
const row = (itemId: string, code: string, standardKind: string | null, name: string, unit: string, decimalPlaces: number, displayOrder: number, over: Partial<ItemRow> = {}): ItemRow => ({
  itemId, code, standardKind, name, unit, decimalPlaces, rangeLow: null, rangeHigh: null, displayOrder, active: true, revision: 1, ...over,
})
/** 標準の7つの行。over で1つずつ変える。null は「行がない」。 */
export const standardRows = (over: Partial<Record<StandardKind, Partial<ItemRow> | null>> = {}): ItemRow[] =>
  standards.flatMap(([kind, name, unit, places], i) => {
    const change = over[kind]
    return change === null ? [] : [row(`item-${kind}`, kind, kind, name, unit, places, (i + 1) * 10, change)]
  })
/** 医療機関が足した項目（cm・小数1桁）。 */
export const ownRow = (key: string, name: string, displayOrder: number, over: Partial<ItemRow> = {}): ItemRow => row(`item-${key}`, `item_${key}`, null, name, 'cm', 1, displayOrder, over)
/** 見本と同じ並び：標準の7つ（脈拍だけ範囲あり）、腹囲（範囲あり）、使わない「首の太さ」。 */
export const usual = (): ItemRow[] => [
  ...standardRows({ pulse_rate: { rangeLow: '30', rangeHigh: '200' } }), ownRow('waist', '腹囲', 80, { rangeLow: '40.0', rangeHigh: '200.0', revision: 3 }), ownRow('neck', '首の太さ', 90, { active: false }),
]

export type ItemServer = Server & {
  readonly rows: ItemRow[]
  readonly find: (itemId: string) => ItemRow
  /** 別の管理者が先に変える（サーバーの中だけが変わる。開いている画面には届かない）。 */
  readonly changeElsewhere: (itemId: string, over: Partial<ItemRow>) => void
  /** ふつうの処理だけを済ませて、応答を返す（once で応答を失わせるときに使う）。 */
  readonly process: (call: Call) => Response
}

/** 同じに見える名前を見つけるための形（MeasurementItemNames.LookKey の写し。試験で使う文字の範囲だけ）。 */
export const lookKey = (name: string): string => name.replace(/[\s\u200b\ufeff\u3164]|\ufe0f/g, '').normalize('NFKC').toUpperCase()
const looksStandard = (name: string) => standards.some(([, s]) => lookKey(s) === lookKey(name))
const ordered = (rows: readonly ItemRow[]) => [...rows].sort((a, b) => a.displayOrder - b.displayOrder || (a.code < b.code ? -1 : 1))
export const listBody = (rows: readonly ItemRow[], includeInactive = true): Json => ({ items: ordered(rows).filter((r) => includeInactive || r.active).map((r) => ({ ...r })) })
const invalid = (...fields: string[]) => reply({ type: 'https://tools.ietf.org/html/rfc9110#section-15.5.1', title: 'x', status: 400, errors: Object.fromEntries(fields.map((f) => [f, ['正しくありません']])) }, 400)

export function serveItems(rows: ItemRow[]): ItemServer {
  const server = serve() as ItemServer
  let made = 0
  const find = (itemId: string): ItemRow => {
    const r = rows.find((x) => x.itemId === itemId)
    if (r === undefined) throw new Error(`項目がない：${itemId}`)
    return r
  }
  /** 範囲（数か null だけ。項目の桁まで）。誤りなら undefined。 */
  const range = (value: unknown, places: number): string | null | undefined => {
    if (value === null || value === undefined) return null
    return typeof value === 'number' && value >= 0 && Number(value.toFixed(places)) === value ? value.toFixed(places) : undefined
  }
  const badRange = (low: string | null | undefined, high: string | null | undefined) => low === undefined || high === undefined || (low === null) !== (high === null) || (low !== null && high !== null && Number(low) > Number(high))
  const badOrder = (n: unknown) => typeof n !== 'number' || !Number.isInteger(n) || n < 0 || n > 100000
  const sameName = (name: string, self: string | null): Response | null => {
    const other = ordered(rows).find((r) => r.active && r.itemId !== self && lookKey(r.name) === lookKey(name))
    if (other === undefined && !looksStandard(name)) return null
    return problem(409, 'measurement-item-name-exists', other === undefined ? {} : { itemId: other.itemId })
  }

  const respond = (c: Call): Response | undefined => {
    const { method, path, body } = c
    if (method === 'GET' && itemsGet.test(path)) return reply(listBody(rows, c.query.get('includeInactive') === 'true'))
    if (method === 'POST' && path === `${adminPath}/standard`) {
      const missing = standardRows().filter((s) => !rows.some((r) => r.active && r.standardKind === s.standardKind))
      for (const s of missing) rows.push({ ...s, itemId: `${s.itemId}-made${++made}`, code: rows.some((r) => r.code === s.code) ? `${s.code}_2` : s.code })
      return reply({ added: missing.length, items: listBody(rows, false).items })
    }
    if (method === 'POST' && itemPost.test(path)) {
      const name = typeof body.name === 'string' ? body.name.trim() : ''
      const standard = body.standardKind === undefined || body.standardKind === null ? null : standards.find(([k]) => k === body.standardKind)
      const places = Number(body.decimalPlaces)
      const [low, high] = [range(body.rangeLow, places), range(body.rangeHigh, places)]
      if (typeof body.requestId !== 'string') return invalid('requestId')
      if (!/^[a-z0-9_]{1,40}$/.test(String(body.code))) return invalid('code')
      if (name.length < 1 || name.length > 40 || /[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u.test(name)) return invalid('name')
      if (!standards.some(([, , u]) => u === body.unit) && body.unit !== 'mg/dL') return invalid('unit')
      if (typeof body.decimalPlaces !== 'number' || ![0, 1, 2].includes(places)) return invalid('decimalPlaces')
      if (standard === undefined || (standard !== null && (standard[1] !== name || standard[2] !== body.unit || standard[3] !== places))) return invalid('name', 'unit')
      if (badOrder(body.displayOrder)) return invalid('displayOrder')
      if (badRange(low, high)) return invalid('rangeLow')
      const before = rows.find((r) => r.code === body.code)
      if (before !== undefined) return problem(409, 'measurement-item-code-exists', { itemId: before.itemId })
      if (standard !== null && rows.some((r) => r.active && r.standardKind === standard[0])) return problem(409, 'measurement-item-standard-kind-exists')
      const same = standard === null ? sameName(name, null) : null
      if (same !== null) return same
      const added = row(`item-made${++made}`, String(body.code), standard === null ? null : standard[0], name, String(body.unit), places, Number(body.displayOrder), { rangeLow: low!, rangeHigh: high! })
      rows.push(added)
      return reply({ ...added }, 201)
    }
    if (method === 'PUT' && itemPut.test(path)) {
      const r = rows.find((x) => x.itemId === path.slice(adminPath.length + 1))
      if (r === undefined) return problem(404, 'not-found')
      if (['unit', 'decimalPlaces', 'code', 'standardKind'].some((f) => f in body)) return problem(400, 'measurement-item-immutable-field')
      if (typeof body.name !== 'string') return invalid('name')
      if (body.name !== r.name) return problem(400, 'measurement-item-immutable-field', { field: 'name' })
      const [low, high] = [range(body.rangeLow, r.decimalPlaces), range(body.rangeHigh, r.decimalPlaces)]
      if (badOrder(body.displayOrder)) return invalid('displayOrder')
      if (typeof body.active !== 'boolean') return invalid('active')
      if (badRange(low, high)) return invalid('rangeLow')
      if (body.expectedRevision !== r.revision) return problem(409, 'measurement-item-revision-conflict', { revision: r.revision })
      if (body.active && !r.active) {
        if (r.standardKind !== null && rows.some((x) => x !== r && x.active && x.standardKind === r.standardKind)) return problem(409, 'measurement-item-standard-kind-exists')
        const own = standards.find(([k]) => k === r.standardKind)
        const same = own === undefined || lookKey(own[1]) !== lookKey(r.name) ? sameName(r.name, r.itemId) : null
        if (same !== null) return same
      }
      Object.assign(r, { displayOrder: body.displayOrder, active: body.active, rangeLow: low, rangeHigh: high, revision: r.revision + 1 })
      return reply({ ...r })
    }
    return undefined
  }
  server.first = respond
  return Object.assign(server, {
    rows, find, process: (c: Call) => respond(c)!, changeElsewhere: (itemId: string, over: Partial<ItemRow>) => void Object.assign(find(itemId), over, { revision: find(itemId).revision + 1 }),
  })
}

export const writes = (server: Server) => server.calls.filter((c) => c.path.startsWith(adminPath) && c.method !== 'GET')
/** 変える PUT の本文。範囲を使わないときの null と「欄がない」は、サーバーにとって同じなので null にそろえる。 */
export const puts = (server: Server): Json[] => server.calls.filter((c) => c.method === 'PUT' && itemPut.test(c.path)).map((c) => ({ rangeLow: null, rangeHigh: null, ...c.body }))
export const offline = () => Promise.reject(new TypeError('offline'))
/** サーバーでは済んだが、応答が届かない。 */
export const processedOnly = (server: ItemServer) => (call: Call) => {
  server.process(call)
  return offline()
}

// ---- 画面の操作 ----

export async function goTo(): Promise<void> {
  fireEvent.click(await nav().findByRole('button', { name: heading }))
  await screen.findByRole('heading', { name: heading, level: 1 })
  await settle()
}
export async function open(rows: ItemRow[], who: Session = asAdmin): Promise<ItemServer> {
  const server = serveItems(rows)
  show(who)
  await goTo()
  return server
}
export const table = () => screen.findByRole('region', { name: '測定の項目' })
export const addCard = () => screen.findByRole('region', { name: '項目を足す' })
/** 表の、その名前の行（名前の欄は「名前」か「名前＋標準＋2段目」）。 */
export function rowsNamed(area: HTMLElement, name: string): HTMLElement[] {
  const want = squeeze(name)
  return within(area).getAllByRole('row').filter((r) => [...r.querySelectorAll('th,td')].some((c) => squeeze(c.textContent) === want || squeeze(c.textContent).startsWith(`${want}標準`)))
}
export async function rowOf(name: string): Promise<HTMLElement> {
  const area = await table()
  return waitFor(() => {
    const found = rowsNamed(area, name)
    if (found.length !== 1) throw new Error(`「${name}」の行が ${found.length} 個：${squeeze(area.textContent)}`)
    return found[0]!
  })
}
export const textOf = async (name: string) => squeeze((await rowOf(name)).textContent)
/** ブラウザと同じく、押したボタンにフォーカスを置いてから押す。 */
export function press(where: HTMLElement, name: string | RegExp): void {
  const button = within(where).getByRole<HTMLButtonElement>('button', { name })
  button.focus()
  fireEvent.click(button)
}
export const main = () => screen.getByRole('main')
/** 直している欄のまとまり（1度に1つだけ）。 */
export const editing = () => screen.getByRole('group', { name: /を変える$/ })
export const notEditing = () => waitFor(() => expect(screen.queryByRole('group', { name: /を変える$/ })).toBeNull())
export async function edit(name: string): Promise<HTMLElement> {
  press(await rowOf(name), '変える')
  return screen.findByRole('group', { name: /を変える$/ })
}
export const field = (where: HTMLElement, name: string) => within(where).getByRole<HTMLInputElement>('textbox', { name: new RegExp(`^${name}`) })
export const type = (where: HTMLElement, name: string, value: string) => {
  fireEvent.change(field(where, name), { target: { value } })
  fireEvent.blur(field(where, name))
}
export const pick = (where: HTMLElement, name: string) => within(where).getByRole<HTMLSelectElement>('combobox', { name: new RegExp(`^${name}`) })
export const select = (where: HTMLElement, name: string, label: string) => {
  const list = pick(where, name)
  fireEvent.change(list, { target: { value: within(list).getByRole<HTMLOptionElement>('option', { name: label }).value } })
}
export const locked = (f: HTMLInputElement | HTMLSelectElement) => f.disabled || (f instanceof HTMLInputElement && f.readOnly)
export const saveName = /^(もう一度)?保存する$/
export const saveButton = (where: HTMLElement) => within(where).getByRole<HTMLButtonElement>('button', { name: saveName })
/** 押せるなら押す（押せない・押しても送らない、のどちらでもよいときに使う）。 */
export async function tryPress(where: HTMLElement, name: string | RegExp): Promise<void> {
  const button = within(where).getByRole<HTMLButtonElement>('button', { name })
  if (!button.disabled) press(where, name)
  await settle()
}
/** 今の内容を見てから押す（409 の後の2度押しを受けない守りがあるので、1秒より長く間を置く。15.6 と同じ）。 */
export async function pressAfterLooking(name: string | RegExp): Promise<void> {
  await settle(1200)
  press(editing(), name)
}

// ---- 偽のサーバー自身の試験（このファイルを直接流すときだけ） ----

if (expect.getState().testPath?.endsWith('measurementItemsKit.test.tsx') === true)
  describe('試験の部品：測定の項目の偽のサーバーが、本物と同じ決まりで答える（PreinterviewEndpoints.cs。#531・#1244）', () => {
    const call = async (method: string, path: string, body?: Json) => {
      const r = await fetch(path, { method, body: body === undefined ? undefined : JSON.stringify(body) })
      const json = (await r.json()) as Json
      return { status: r.status, type: String(json.type).replace('urn:zero:problem:', ''), json }
    }
    const waist = { name: '腹囲', displayOrder: 80, active: true, rangeLow: 40, rangeHigh: 200, expectedRevision: 3 }

    it('変える：範囲の文字・違う名前・古い revision を断り、何も変えない。数の範囲と読んだ名前だけが通る', async () => {
      const server = serveItems(usual())
      const path = `${adminPath}/item-waist`
      expect((await call('PUT', path, { ...waist, rangeLow: '40.0', rangeHigh: '200.0' })).status).toBe(400)
      expect(await call('PUT', path, { ...waist, name: '腹囲（立位）' })).toMatchObject({ status: 400, type: 'measurement-item-immutable-field', json: { field: 'name' } })
      expect(await call('PUT', path, { ...waist, expectedRevision: 2 })).toMatchObject({ status: 409, type: 'measurement-item-revision-conflict', json: { revision: 3 } })
      expect((await call('PUT', path, { ...waist, rangeLow: 40.05 })).status).toBe(400)
      expect(server.find('item-waist')).toMatchObject({ revision: 3, rangeLow: '40.0' })
      expect(await call('PUT', path, { ...waist, rangeLow: 45 })).toMatchObject({ status: 200, json: { rangeLow: '45.0', rangeHigh: '200.0', revision: 4 } })
    })

    it('足す・「使う」に戻す：同じ符号・標準の種類の重なり・同じに見える名前を 409。相手が標準の名前だけなら itemId は付かない', async () => {
      const server = serveItems([...standardRows({ body_weight: { active: false } }), ownRow('waist', '腹囲', 80), ownRow('old', '体重', 90, { active: false })])
      const body = { requestId: 'r', code: 'item_x', name: '握力', unit: 'kg', decimalPlaces: 1, displayOrder: 100 }
      expect(await call('POST', adminPath, { ...body, name: '腹 囲' })).toMatchObject({ status: 409, type: 'measurement-item-name-exists', json: { itemId: 'item-waist' } })
      const standardName = await call('POST', adminPath, { ...body, name: 'ＳＰＯ２' })
      expect(standardName).toMatchObject({ status: 409, json: { itemId: 'item-spo2' } })
      const old = await call('PUT', `${adminPath}/item-old`, { name: '体重', displayOrder: 90, active: true, expectedRevision: 1 })
      expect(old).toMatchObject({ status: 409, type: 'measurement-item-name-exists' })
      expect(old.json.itemId).toBeUndefined()
      expect((await call('POST', adminPath, body)).status).toBe(201)
      expect(await call('POST', adminPath, body)).toMatchObject({ status: 409, type: 'measurement-item-code-exists', json: { itemId: 'item-made1' } })
      expect(await call('POST', adminPath, { ...body, code: 'spo2_2', name: 'SpO2', unit: '%', decimalPlaces: 0, standardKind: 'spo2' })).toMatchObject({ status: 409, type: 'measurement-item-standard-kind-exists' })
      expect((await call('POST', `${adminPath}/standard`)).json.added).toBe(1)
      expect(server.rows.filter((r) => r.active && r.standardKind === 'body_weight').map((r) => [r.name, r.code])).toEqual([['体重', 'body_weight_2']])
    })
  })
