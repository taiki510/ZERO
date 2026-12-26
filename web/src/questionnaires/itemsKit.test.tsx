// #546（画面QS：問診の項目の設定。リスクA。docs/specs/questionnaire-intake.md 17.19）の受入テストの共通の部品。実装より先に、実装者とは別に qa が書いた。
// 問診の偽のサーバー（testkit.test.tsx）に、項目の設定（名前を変える・使わないにする・管理者の口）と、項目を変えた後の書き写しの保存を足す。
// 決まりは実装済みのサーバーから写した（QuestionnaireEndpoints.cs の ListItems・CreateItem・AddStandardItems・UpdateItem、QuestionnaireWriteEndpoints.cs の EntryAsync）：
//   - 保存した答えの名前（itemName）は、画面に出ていた名前でなく、保存した時点の項目の名前。画面の名前とのずれでは断らない
//   - 使わない項目は、今の版に答えがあるときだけ持ち越せる。なければ 400 questionnaire-answer-invalid で、問診の全部を保存しない
// 架空の患者と項目だけを使う。ファイルの名前が *.test.tsx なのは testkit.test.tsx と同じ理由（CI の判定）。
import { act, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import {
  asClerk, callsTo, entry, jst, nurse, problem, reply, serve, unansweredOf, type Call, type EncounterKey, type Json, type Server,
} from './testkit.test'

export type ItemRow = {
  readonly itemId: string; readonly code: string; readonly kind: 'text' | 'presence'; readonly standardKind: string | null
  name: string; displayOrder: number; active: boolean; revision: number
}
const row = (itemId: string, kind: ItemRow['kind'], standardKind: string | null, name: string, displayOrder: number, over: Partial<ItemRow> = {}): ItemRow => ({
  itemId, code: standardKind ?? itemId.replace('item-', 'item_'), kind, standardKind, name, displayOrder, active: true, revision: 1, ...over,
})
/** 標準の4つ（サーバーの StandardItems と同じ順の番号）。over で1つずつ変える。null は「行がない」。 */
export function standardRows(over: Partial<Record<'allergies' | 'current_medications' | 'chief_complaint' | 'onset', Partial<ItemRow> | null>> = {}): ItemRow[] {
  const all = [
    row('item-chief_complaint', 'text', 'chief_complaint', '主訴', 1), row('item-onset', 'text', 'onset', '症状が始まった時期', 2),
    row('item-current_medications', 'presence', 'current_medications', '服用中の薬', 3), row('item-allergies', 'presence', 'allergies', 'アレルギー', 4),
  ]
  return all.flatMap((r) => {
    const change = over[r.standardKind as keyof typeof over]
    return change === null ? [] : [{ ...r, ...change }]
  })
}
export const facilityRow = (key: string, kind: ItemRow['kind'], name: string, displayOrder: number, over: Partial<ItemRow> = {}) => row(`item-${key}`, kind, null, name, displayOrder, over)
/** 書き写した答え。name は書き写したときの項目の名前。 */
export const itemAnswer = (r: ItemRow, presence: 'yes' | 'no' | 'unknown' | null, text: string | null = null, name = r.name): Json => ({
  itemId: r.itemId, itemName: name, itemKind: r.kind, standardKind: r.standardKind, presence, text,
})

export type ItemServer = Server & {
  /** 項目の行（使わないものも）。 */
  readonly rows: ItemRow[]
  /** 管理者が名前を変える・使わないにする（サーバーの中だけが変わる。開いている画面には届かない）。 */
  readonly rename: (itemId: string, name: string) => void
  readonly setActive: (itemId: string, active: boolean) => void
  /** ふつうの処理だけを済ませて、応答を返す（once で応答を失わせるときに使う）。 */
  readonly process: (call: Call) => Response | Promise<Response>
}

const itemsPath = '/api/questionnaire-items'
export const adminPath = '/api/admin/questionnaire-items'
const ordered = (rows: readonly ItemRow[]) => [...rows].sort((a, b) => a.displayOrder - b.displayOrder || (a.code < b.code ? -1 : 1))
export const itemsBody = (rows: readonly ItemRow[], includeInactive = false): Json => ({ items: ordered(rows).filter((r) => includeInactive || r.active).map((r) => ({ ...r })) })
const clean = (name: unknown): name is string => typeof name === 'string' && name.length >= 1 && name.length <= 40

export function serveItems(start: Partial<Record<EncounterKey, Json | null>>, rows: ItemRow[]): ItemServer {
  const server = serve(start) as ItemServer
  let made = 0
  const find = (itemId: string) => rows.find((r) => r.itemId === itemId)
  const change = (itemId: string, over: Partial<ItemRow>) => {
    const r = find(itemId)
    if (r === undefined) throw new Error(`項目がない：${itemId}`)
    Object.assign(r, over, { revision: r.revision + 1 })
  }

  const saveEntry = async (call: Call, questionnaireId: string): Promise<Response> => {
    const at = Object.values(server.at).find((x) => x.questionnaire?.questionnaireId === questionnaireId)
    const q = at?.questionnaire
    const confirmed = q !== null && q !== undefined && (q.confirmation as Json).state !== 'unconfirmed'
    if (at === undefined || q === null || q === undefined || call.body.expectedChangeNumber !== q.changeNumber || (confirmed && typeof call.body.correctionReason !== 'string')) return (await server.answer(call))!
    const carried = ((q.entry as Json | null)?.answers as Json[] | undefined ?? []).map((a) => a.itemId)
    const answers = call.body.answers as Json[]
    if (answers.some((a) => find(String(a.itemId)) === undefined || (!find(String(a.itemId))!.active && !carried.includes(a.itemId)))) return problem(400, 'questionnaire-answer-invalid')
    const response = (await server.answer(call))!
    const saved = at.questionnaire!
    if (response.status === 201) {
      const kept = answers.map((a) => itemAnswer(find(String(a.itemId))!, (a.presence as 'yes' | undefined) ?? null, (a.text as string | undefined) ?? null))
      at.questionnaire = { ...saved, entry: { ...(saved.entry as Json), answers: kept }, unansweredStandardKinds: unansweredOf(kept) }
    }
    return response
  }

  const admin = (call: Call): Response | undefined => {
    const { method, path, body } = call
    if (path === `${adminPath}/standard` && method === 'POST') {
      const missing = standardRows().filter((s) => !rows.some((r) => r.active && r.standardKind === s.standardKind))
      for (const s of missing) rows.push({ ...s, itemId: rows.some((r) => r.itemId === s.itemId) ? `${s.itemId}-new${++made}` : s.itemId, code: rows.some((r) => r.code === s.code) ? `${s.code}_2` : s.code })
      return reply({ added: missing.length })
    }
    if (path === adminPath && method === 'POST') {
      if (!clean(body.name) || !/^[a-z0-9_]{1,40}$/.test(String(body.code)) || !['text', 'presence'].includes(String(body.kind)) || !Number.isInteger(body.displayOrder)) return problem(400, 'questionnaire-item-invalid')
      const standardKind = (body.standardKind as string | null | undefined) ?? null
      if (rows.some((r) => r.code === body.code || (standardKind !== null && r.active && r.standardKind === standardKind))) return problem(409, 'questionnaire-item-conflict')
      const itemId = `item-made${++made}`
      rows.push({ itemId, code: String(body.code), kind: body.kind as ItemRow['kind'], standardKind, name: body.name, displayOrder: Number(body.displayOrder), active: true, revision: 1 })
      return reply({ itemId, revision: 1 }, 201)
    }
    if (path.startsWith(`${adminPath}/`) && method === 'PUT') {
      if ('kind' in body || 'code' in body || 'standardKind' in body) return problem(400, 'questionnaire-item-immutable-field')
      if (!clean(body.name) || !Number.isInteger(body.displayOrder) || typeof body.active !== 'boolean') return problem(400, 'questionnaire-item-invalid')
      const r = find(path.slice(adminPath.length + 1))
      if (r === undefined) return problem(404, 'not-found')
      if (r.revision !== body.expectedRevision) return problem(409, 'questionnaire-item-changed', { revision: r.revision })
      if (body.active && r.standardKind !== null && rows.some((x) => x !== r && x.active && x.standardKind === r.standardKind)) return problem(409, 'questionnaire-item-conflict')
      Object.assign(r, { name: body.name, displayOrder: body.displayOrder, active: body.active, revision: r.revision + 1 })
      return reply({ itemId: r.itemId, revision: r.revision })
    }
    return undefined
  }

  const special = (call: Call): Response | Promise<Response> | undefined => {
    if (call.path === itemsPath && call.method === 'GET') return reply(itemsBody(rows, call.query.get('includeInactive') === 'true'))
    const entries = /^\/api\/questionnaires\/([^/]+)\/entries$/.exec(call.path)
    if (entries !== null && call.method === 'POST') return saveEntry(call, entries[1]!)
    return admin(call)
  }
  server.first = special
  return Object.assign(server, {
    rows, rename: (itemId: string, name: string) => change(itemId, { name }), setActive: (itemId: string, active: boolean) => change(itemId, { active }),
    process: async (call: Call) => (await (special(call) ?? server.answer(call)))!,
  })
}

/** 管理者（患者の情報の権限を持たない）。 */
export const asAdmin = { ...asClerk, userId: 'dev-admin', displayName: '架空 管理子', staffId: 'a-1', roles: ['admin'], permissions: ['settings.read', 'settings.update'] } as Session

export const itemReads = (server: Server) => callsTo(server, 'GET', /^\/api\/questionnaire-items$/)
export const entriesPath = /^\/api\/questionnaires\/[^/]+\/entries$/
export const sentEntries = (server: Server) => callsTo(server, 'POST', entriesPath).map((c) => c.body)
export const answersOf = (body: Json) => (body.answers as Json[]).map((a) => [a.itemId, a.presence ?? null, a.text ?? null])
/** 別の職員（架空 看子）の保存（サーバーの中だけが変わる）。 */
export function otherSaves(server: Server, answers: readonly Json[], at = '10:06'): void {
  const q = server.at['e-1'].questionnaire!
  server.at['e-1'].questionnaire = {
    ...q, changeNumber: Number(q.changeNumber) + 1, entry: entry(answers, { versionNumber: Number((q.entry as Json | null)?.versionNumber ?? 0) + 1, enteredAt: jst(at), enteredBy: nurse }),
    unansweredStandardKinds: unansweredOf(answers), lastChangeKind: 'entry_saved', lastChangedAt: jst(at),
  }
}

export const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, '')
export const mainText = () => squeeze(screen.getByRole('main').textContent)
export const settle = async (ms = 60) => {
  await act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })
}

/** 種を固定した乱数（依存部品を足さない）。 */
export function mulberry32(seed: number): () => number {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

// ---- 偽のサーバー自身の試験（このファイルを直接流すときだけ） ----

if (expect.getState().testPath?.endsWith('itemsKit.test.tsx') === true)
  describe('試験の部品：項目を変えた後の偽のサーバーが、本物と同じ決まりで答える', () => {
    const call = async (method: string, path: string, body?: Json) => {
      const r = await fetch(path, { method, body: body === undefined ? undefined : JSON.stringify(body) })
      return { status: r.status, json: (await r.json()) as Json }
    }

    it('保存した答えの名前は保存した時点の項目の名前。使わない項目は、今の版に答えがなければ 400、あれば持ち越せる', async () => {
      const { questionnaire } = await import('./testkit.test')
      const tobacco = facilityRow('tobacco', 'presence', 'たばこ', 10)
      const server = serveItems({ 'e-1': questionnaire('q-1', null) }, [...standardRows(), tobacco])
      server.rename('item-tobacco', 'お酒')
      server.setActive('item-tobacco', false)
      const send = (expectedChangeNumber: number) =>
        call('POST', '/api/questionnaires/q-1/entries', { requestId: 'r', patientId: 'p-1', encounterId: 'e-1', expectedChangeNumber, freeText: null, answers: [{ itemId: 'item-tobacco', presence: 'no' }] })
      expect(await send(3)).toMatchObject({ status: 400, json: { type: 'urn:zero:problem:questionnaire-answer-invalid' } })
      expect(server.at['e-1'].questionnaire).toMatchObject({ changeNumber: 3, entry: null })
      server.setActive('item-tobacco', true)
      expect((await send(3)).status).toBe(201)
      expect(server.at['e-1'].questionnaire).toMatchObject({ changeNumber: 4, entry: { answers: [{ itemId: 'item-tobacco', itemName: 'お酒', presence: 'no', standardKind: null }] } })
      server.setActive('item-tobacco', false)
      expect((await send(4)).status).toBe(201)
    })

    it('項目の変更は revision が違えば 409、一覧は includeInactive を付けたときだけ使わない項目を返す', async () => {
      const server = serveItems({}, [...standardRows(), facilityRow('tobacco', 'presence', 'たばこ', 10, { active: false })])
      expect(((await call('GET', itemsPath)).json.items as Json[]).length).toBe(4)
      expect(((await call('GET', `${itemsPath}?includeInactive=true`)).json.items as Json[]).length).toBe(5)
      const body = { name: 'お酒', displayOrder: 10, active: true, expectedRevision: 1 }
      expect((await call('PUT', `${adminPath}/item-tobacco`, body)).status).toBe(200)
      expect(await call('PUT', `${adminPath}/item-tobacco`, body)).toMatchObject({ status: 409, json: { type: 'urn:zero:problem:questionnaire-item-changed', revision: 2 } })
      expect(server.rows.at(-1)).toMatchObject({ name: 'お酒', active: true, revision: 2 })
    })
  })
