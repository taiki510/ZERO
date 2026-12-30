// #84 の実装G3（安全設定の確かめ SM6・P9。リスクA）の受入テストの共通の部品。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/staff-administration.md 11.2・20.11・20.12 と、#84 の【画面の設計】実装G3 のコメント（かっこの「設計○節」は、そのコメントの節）。
// 偽のサーバーの決まりと応答の形は、取り込み済みの実装から写した：SecurityReviews.cs（DiffAsync・ConfirmAsync・SecurityDifference）、SecurityHistory.cs（理由の符号と、項目の持ち方）、
// AdminOperationGuard.cs（409 の type）、StaffChangeService の PersonView・ValuesView。使わない項目も null で入る。
// 画面の部品の名前は設計にないので、枠（Workspace）を描き、左の列から入る。まとまりは、見出しと、それを包む領域（section）として探す（見本 sm-review の形）。
// 時計は staffKit と同じ（2026/12/26 08:53 日本時間。Date だけ）。職員・理由はすべて架空。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { go, isDisabled, jst, kanriko, mamoru, problem, reply, serve, settle, show, squeeze, textOf, type By, type Call, type Json, type Role, type Server, type Usage } from './staffKit.test'

// ---- 応答の形 ----

export type Values = { roles: string[] | null; usageStatus: string | null; selfApproval: boolean | null; settingValue: unknown }
export type ChangeRow = { requestedBy: By | null; approvedBy: By | null; at: string; reason: string | null }
export type Difference = {
  category: string
  settingKey: string | null
  staff: By | null
  before: Values | null
  after: Values | null
  unrecordedReason: string | null
  auditDetail: string | null
  changes: ChangeRow[]
}
export type Unchanged = { settingKey: string | null; staff: By | null; after: Values }
export type Previous = { reviewedAt: string; reviewedBy: By } | null

const values = (over: Partial<Values>): Values => ({ roles: null, usageStatus: null, selfApproval: null, settingValue: null, ...over })
export const settingValue = (value: unknown) => values({ settingValue: value })
export const staffValue = (roles: Role[], usageStatus: Usage = 'active') => values({ roles, usageStatus })
export const policyValue = (selfApproval: boolean) => values({ selfApproval })

export const arata: By = { userId: 'dr-arata', displayName: '架空 新太' }
export const saburo: By = { userId: 'dr-saburo', displayName: '架空 三郎' }
export const sakae: By = { userId: 'nt-sakae', displayName: '架空 栄' }

/** 申請と承認を経た変更。同じ人なら1人で行ったもの。 */
export const applied = (requestedBy: By | null, approvedBy: By | null, at: string, reason: string | null): ChangeRow => ({ requestedBy, approvedBy, at, reason })

export const difference = (category: string, over: Partial<Difference> = {}): Difference => ({ category, settingKey: null, staff: null, before: null, after: null, unrecordedReason: null, auditDetail: null, changes: [], ...over })
export const changedSetting = (key: string, before: unknown, after: unknown, changes: ChangeRow[] = [], category = 'changed') =>
  difference(category, { settingKey: key, before: settingValue(before), after: settingValue(after), changes })
export const unrecorded = (reason: string, over: Partial<Difference> = {}, auditDetail: string | null = null) => difference('unrecorded', { unrecordedReason: reason, auditDetail, ...over })

/** 前回より前に DB で直に変えられた回数の設定（写しは変わらないので changed には出ない）。確かめても消えない差。 */
export const lockoutTampered = () => unrecorded('current_mismatch', { settingKey: 'auth.lockout_failure_count', before: settingValue(5), after: settingValue(10) })
export const arataJoined = () => difference('physician', { staff: arata, before: null, after: staffValue(['physician']), changes: [applied(kanriko, mamoru, jst('08:06'), '2027年1月に着任する非常勤の医師')] })
export const saburoLeft = () => difference('physician', { staff: saburo, before: staffValue(['physician']), after: staffValue(['physician'], 'disabled'), changes: [applied(mamoru, null, jst('18:00', '2026-09-30'), '退職')] })
export const idleLonger = () => changedSetting('auth.idle_lock_after', 10, 15, [applied(kanriko, null, jst('12:40', '2026-10-05'), '診察中にロックがかかるため')])
/** 見本（sm-review.html）と SM-V11 の状態：記録のない差1件・医師の職種2件・そのほか1件。 */
export const halfYear = (): Difference[] => [lockoutTampered(), arataJoined(), saburoLeft(), idleLonger()]
export const calm = (): Unchanged[] => [
  { settingKey: null, staff: null, after: policyValue(false) },
  { settingKey: 'auth.lockout_failure_count', staff: null, after: settingValue(10) },
  { settingKey: 'auth.lockout_duration', staff: null, after: settingValue(15) },
  { settingKey: null, staff: kanriko, after: staffValue(['admin']) },
  { settingKey: null, staff: mamoru, after: staffValue(['clerk', 'admin']) },
]
export const juneReview: Previous = { reviewedAt: jst('10:20', '2026-06-01'), reviewedBy: mamoru }

// ---- 偽のサーバー ----

export type Review = { previous: Previous; differences: Difference[]; unchanged: Unchanged[]; hash: string }
export type ReviewServer = Server & { review: Review; /** 残った「確かめた」記録。 */ recorded: { by: string; at: string; hash: string }[] }
const hashOf = (n: number) => n.toString(16).padStart(64, '0')

/** 直るまで、確かめた後も出る差（SecurityReviews.cs の DifferenceCategories）。 */
const stays = (d: Difference) => ['invalid', 'unrecorded', 'self_approval'].includes(d.category)

export function serveReview(over: Partial<Review> = {}): ReviewServer {
  const server = Object.assign(serve(), { review: { previous: juneReview, differences: halfYear(), unchanged: calm(), hash: hashOf(1), ...over }, recorded: [] as ReviewServer['recorded'] })
  const respond = (call: Call): Response | undefined => {
    const r = server.review
    if (call.path === '/api/settings/security-review/diff' && call.method === 'GET') return reply({ asOf: server.now, snapshotHash: r.hash, previous: r.previous, differences: r.differences, unchanged: r.unchanged })
    if (call.path !== '/api/settings/security-review' || call.method !== 'POST') return undefined
    if (Object.keys(call.body).join() !== 'snapshotHash' || typeof call.body.snapshotHash !== 'string' || call.body.snapshotHash === '')
      return reply({ title: 'One or more validation errors occurred.', status: 400, errors: { snapshotHash: ['差の一覧で受け取った snapshotHash を指定してください。'] } }, 400)
    if (call.body.snapshotHash !== r.hash) return problem(409, 'snapshot-changed')
    const reviewedBy = { userId: server.me, displayName: server.people.find((p) => p.userId === server.me)!.displayName }
    server.recorded.push({ by: server.me, at: server.now, hash: r.hash })
    server.review = {
      hash: r.hash, previous: { reviewedAt: server.now, reviewedBy }, differences: r.differences.filter(stays),
      unchanged: [...r.unchanged, ...r.differences.filter((d) => !stays(d) && d.after !== null).map((d) => ({ settingKey: d.settingKey, staff: d.staff, after: d.after! }))],
    }
    return reply({ reviewedAt: server.now, snapshotHash: r.hash })
  }
  server.first = respond
  const original = server.answer
  return Object.assign(server, { answer: async (call: Call) => respond(call) ?? original(call) })
}
/** 開いている画面の後ろで、別の管理者が設定か職員を変えた（写しのハッシュも変わる）。 */
export function changeBehind(server: ReviewServer, change: (differences: Difference[]) => Difference[]): void {
  server.review = { ...server.review, differences: change(server.review.differences), hash: hashOf(parseInt(server.review.hash.slice(-8), 16) + 1) }
}
/** 看護師に医師を付けた（読んだ後の変更）。 */
export const hanakoPromoted = () =>
  difference('physician', { staff: { userId: 'ns-hanako', displayName: '架空 花子' }, before: staffValue(['nurse']), after: staffValue(['nurse', 'physician']), changes: [applied(mamoru, kanriko, jst('08:52'), '医師免許を取った')] })

export const diffPath = /^\/api\/settings\/security-review\/diff$/
export const confirmPath = /^\/api\/settings\/security-review$/
export const reads = (server: Server) => server.calls.filter((c) => c.method === 'GET' && diffPath.test(c.path)).length
export const posted = (server: Server): Json[] => server.calls.filter((c) => c.method !== 'GET' && confirmPath.test(c.path)).map((c) => c.body)

// ---- 画面 ----

export const title = '安全設定の確かめ'
export const main = () => screen.getByRole('main')
export async function openReview(who?: Session): Promise<void> {
  show(who)
  await go(title, title)
}
export const button = (name: string) => within(main()).getByRole<HTMLButtonElement>('button', { name })
export const confirmLabel = '確かめたと記録する'
export const confirmButton = () => within(main()).getByRole<HTMLButtonElement>('button', { name: /^(確かめたと記録する|記録しています…)$/ })
export const reload = () => button('読み直す')

/** 3 のまとまりの名前（設計1節）。前回があるときの6つと、一度も確かめていないときの2つ。 */
export const groupNames = ['読めない設定', '変更の記録がない差', '申請と承認', '医師の職種を付けた・外した', 'そのほかの変更', '変わっていない設定と職員', '今の設定', '今の職員'] as const
export type GroupName = (typeof groupNames)[number]
const headingsOf = (name: string) => within(main()).queryAllByRole('heading').filter((h) => textOf(h).startsWith(`${squeeze(name)}（`))
/** 出ているまとまりの見出し（件数まで）を、出ている順に。 */
export const shownGroups = () =>
  within(main()).getAllByRole('heading').map(textOf).flatMap((t) => (groupNames.some((n) => t.startsWith(`${squeeze(n)}（`)) ? [t.slice(0, t.indexOf('）') + 1)] : []))
export const hasGroup = (name: GroupName) => headingsOf(name).length > 0
export function group(name: GroupName): HTMLElement {
  const found = headingsOf(name)
  if (found.length !== 1) throw new Error(`まとまり「${name}」の見出しが ${found.length} 個：${within(main()).getAllByRole('heading').map(textOf).join('／')}`)
  const root = found[0]!.closest<HTMLElement>('section, [role="region"]')
  if (root === null || within(root).queryAllByRole('heading', { level: 1 }).length > 0) throw new Error(`まとまり「${name}」を包む領域（section）がない`)
  return root
}
export const rowsOf = (name: GroupName) => within(group(name)).getAllByRole('row').filter((r) => within(r).queryAllByRole('columnheader').length === 0)
/** まとまりの中の行を、行に出る語で1つに決める。 */
export function rowIn(name: GroupName, ...parts: string[]): HTMLElement {
  const found = rowsOf(name).filter((r) => parts.every((p) => textOf(r).includes(squeeze(p))))
  if (found.length !== 1) throw new Error(`「${name}」の「${parts.join('・')}」の行が ${found.length} 個：${rowsOf(name).map(textOf).join('／')}`)
  return found[0]!
}
export const columns = (name: GroupName) => within(group(name)).getAllByRole('columnheader').map(textOf)
/** 行の、その見出しの列の文。 */
export function cell(row: HTMLElement, column: string | RegExp): string {
  const heads = within(row.closest('table')!).getAllByRole('columnheader').map(textOf)
  const at = heads.findIndex((h) => (typeof column === 'string' ? h === squeeze(column) : column.test(h)))
  if (at === -1) throw new Error(`「${String(column)}」の列がない：${heads.join('・')}`)
  return textOf(row.children[at])
}

const seenLabel = /^この\s*\d+\s*[件人]を見た$|^前回から変わっていないことを見た$/
export const boxes = () => within(main()).queryAllByRole<HTMLInputElement>('checkbox', { name: seenLabel })
export const boxOf = (name: GroupName) => within(group(name)).getByRole<HTMLInputElement>('checkbox', { name: seenLabel })
export function checkAll(): void {
  for (const box of boxes()) if (!box.checked) fireEvent.click(box)
}
/** ブラウザと同じく、フォーカスを置いてから押す。押せないなら落とす。 */
export function pressConfirm(): void {
  const b = confirmButton()
  expect(isDisabled(b), '［確かめたと記録する］が押せない').toBe(false)
  b.focus()
  fireEvent.click(b)
}
export function pressReload(): void {
  const b = reload()
  expect(isDisabled(b), '［読み直す］が押せない').toBe(false)
  b.focus()
  fireEvent.click(b)
}

/** 知らせの形（UI-6-9 の見出しの文字）ごとの文。お知らせには読み上げの役割がないので、共通の Notice が付ける見出しの文字で探す。 */
export function noticeTexts(kind: 'エラー' | '注意' | '完了' | 'お知らせ'): string[] {
  return Array.from(main().querySelectorAll('strong')).filter((s) => (s.textContent ?? '').replace('：', '').trim() === kind).map((s) => textOf(s.parentElement).replace(new RegExp(`^${kind}：?`), ''))
}
/** その形の知らせに、その文がちょうどある（文の全体）。 */
export const says = (kind: 'エラー' | '注意' | '完了' | 'お知らせ', text: string) => waitFor(() => expect(noticeTexts(kind)).toContain(squeeze(text)))
export const has = (e: HTMLElement, ...parts: string[]) => {
  for (const p of parts) expect(textOf(e)).toContain(squeeze(p))
}
export const hasNot = (e: HTMLElement, ...parts: string[]) => {
  for (const p of parts) expect(textOf(e)).not.toContain(squeeze(p))
}

// ---- 偽のサーバー自身の試験（このファイルを直接流すときだけ） ----

if (expect.getState().testPath?.endsWith('securityReviewKit.test.tsx') === true)
  describe('試験の部品：安全設定の確かめの偽のサーバーが、本物と同じ決まりで答える', () => {
    const call = async (method: string, path: string, body?: Json) => {
      const r = await fetch(path, { method, body: body === undefined ? undefined : JSON.stringify(body) })
      return { status: r.status, json: (await r.json()) as Json }
    }
    const diff = () => call('GET', '/api/settings/security-review/diff')
    const confirm = (body: Json) => call('POST', '/api/settings/security-review', body)

    it('同じハッシュなら記録し、直るまで残る差だけが残る。違うハッシュは 409 で記録しない。ハッシュのない本文は 400', async () => {
      const server = serveReview()
      const first = (await diff()).json
      expect(first).toMatchObject({ previous: juneReview, asOf: server.now })
      for (const body of [{}, { snapshotHash: '' }, { snapshotHash: first.snapshotHash, more: 1 }]) expect((await confirm(body)).status).toBe(400)
      changeBehind(server, (d) => [...d, hanakoPromoted()])
      expect(await confirm({ snapshotHash: first.snapshotHash })).toMatchObject({ status: 409, json: { type: 'urn:zero:problem:snapshot-changed' } })
      expect(server.recorded).toEqual([])
      const second = (await diff()).json
      expect(second.snapshotHash).not.toBe(first.snapshotHash)
      expect(await confirm({ snapshotHash: second.snapshotHash })).toEqual({ status: 200, json: { reviewedAt: server.now, snapshotHash: second.snapshotHash } })
      const after = (await diff()).json as { previous: Previous; differences: Difference[]; unchanged: Unchanged[] }
      expect(after.previous).toEqual({ reviewedAt: server.now, reviewedBy: kanriko })
      expect(after.differences.map((d) => d.category)).toEqual(['unrecorded'])
      expect(after.unchanged.map((u) => u.staff?.userId)).toContain('ns-hanako')
      await settle(0)
    })
  })
