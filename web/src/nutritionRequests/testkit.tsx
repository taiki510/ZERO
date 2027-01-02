// #752（栄養指導の依頼と管理栄養士の一覧の画面。リスクA）の受入テストの、架空の患者・依頼と偽の API。架空の患者・職員だけを使う。
// 実装より先に、実装者とは別に qa が書いた。設計：docs/specs/lab-orders-and-nutrition-requests.md の 6.7〜6.9・7.5〜7.7・14節。
// 新しい部品の名前を推測しないよう、すべて枠（Workspace）を通して、左の列から開いて確かめる。
// 設計メモが決めていなくて推測した点（合わせ込みは、このファイルの関数だけで済むようにした）：
// S1 選んだ行の帯は、同じ型の一覧（受付一覧・対応待ち）と同じく region「選んだ行の操作」。
// S2 絞り込みは group「絞り込み」の中のボタン。表は画面に1つか2つ（組ごと）で、行は中の文字（患者ID・依頼した医師）で探す。
// S3 札の文字は、行・箱の中の文字として探す（要素の形は問わない）。
// S4 NQ1 の依頼の箱・操作の行は main の中にある。見出しは「栄養指導の依頼」に続けて「対象：患者ID …」。
import { act, fireEvent, render, screen, within } from '@testing-library/react'
import { expect, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

export type Json = Record<string, unknown>

export function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}
export const problem = (status: number, type: string, extra: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

export const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
export const otherDoctor = { staffId: 'd-2', displayName: '架空 二郎' }
/** 今の職員（管理栄養士）と、別の管理栄養士。 */
export const meRef = { staffId: 'dt-1', displayName: '架空 栄子' }
export const otherDietitian = { staffId: 'dt-2', displayName: '架空 養太' }

/** P1 と P1′ は同じ読みで生年月日の違う別の患者（HZ-010）。 */
export const p1 = { patientId: 'p-1', patientNumber: '101', name: '試験 春子', nameKana: 'シケン ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: true, hasActiveIdentityLink: true }
export const p1b = { ...p1, patientId: 'p-2', patientNumber: '102', name: '試験 晴子', birthDate: '1961-07-02', age: 65, hasActiveIdentityLink: false }
export const p3 = { patientId: 'p-3', patientNumber: '215', name: '試験 夏男', nameKana: 'シケン ナツオ', birthDate: '1970-05-08', age: 56, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false }
export type Who = typeof p1
export const extra = (n: number): Who => ({ ...p3, patientId: `p-${n}`, patientNumber: String(700 + n), name: `試験 補${n}`, nameKana: `シケン ホ${n}` })
export const patients: Who[] = [p1, p1b, p3, ...[4, 5, 6, 7, 8, 9].map(extra)]
export const numberOf = (w: Who) => w.patientNumber.padStart(7, '0')

/** 一覧の時点は 10:25、日付は 2026/12/12（土）。 */
export const serverNow = '2026-12-12T01:25:00Z'
export const today = '2026-12-12'

// ---------- 7.6 の応答 ----------

/** 一覧の依頼の行の元。引き受け・取消・記録の状態を、NQ1 の応答と同じ元から作る。 */
export type Req = {
  id: string
  versionId: string
  who: Who
  requestedBy: { staffId: string; displayName: string }
  finalizedAt: string
  purpose: string
  requestedGuidance: string
  cautions: string
  acceptance: { acceptedBy: typeof meRef; acceptedAt: string } | null
  cancellation: { cancelledAt: string; cancelledBy: typeof doctor; cause: 'mixup' | 'other' } | null
  ack: { ackedBy: typeof meRef; ackedAt: string } | null
  recordState: string
  finalizedCount: number
  /** 本日の受付（なければ中身を除く）。 */
  encounter: { encounterId: string; status: string } | null
}
export const req = (id: string, who: Who, over: Partial<Req> = {}): Req => ({
  id,
  versionId: `v-${id}`,
  who,
  requestedBy: doctor,
  finalizedAt: '2026-12-12T01:05:00Z',
  purpose: `${id} の目的`,
  requestedGuidance: `${id} の指導`,
  cautions: `${id} の注意`,
  acceptance: null,
  cancellation: null,
  ack: null,
  recordState: 'none',
  finalizedCount: 0,
  encounter: { encounterId: `e-${who.patientId}`, status: 'in_examination' },
  ...over,
})
export const accepted = (by = meRef, at = '2026-12-12T01:10:00Z') => ({ acceptedBy: by, acceptedAt: at })
export const cancelled = (cause: 'mixup' | 'other' = 'mixup', at = '2026-12-11T07:20:00Z') => ({ cancelledAt: at, cancelledBy: doctor, cause })
export const acked = (by = meRef, at = '2026-12-12T01:20:00Z') => ({ ackedBy: by, ackedAt: at })

export function listRow(r: Req, over: Json = {}): Json {
  // 中身を除くのは、本日の受付がないとき（6.8 の6）。取消した依頼の中身は API が null で返す（PR #1044 のセキュリティ R2）
  const hidden = r.encounter === null || r.cancellation !== null
  return {
    nutritionRequestId: r.id,
    versionId: r.versionId,
    patient: { ...r.who },
    requestedBy: r.requestedBy,
    finalizedAt: r.finalizedAt,
    contentWithheld: r.encounter === null,
    purpose: hidden ? null : r.purpose,
    requestedGuidance: hidden ? null : r.requestedGuidance,
    cautions: hidden ? null : r.cautions,
    acceptance: r.acceptance,
    cancelled: r.cancellation !== null,
    cancellation: r.cancellation,
    cancellationAcknowledgement: r.ack,
    record: { state: r.recordState, finalizedCount: r.finalizedCount, lastFinalizedAt: r.finalizedCount > 0 ? '2026-12-12T01:15:00Z' : null },
    encounter: r.encounter,
    ...over,
  }
}
export const appointment = (id: string, who: Who, startsAt: string, over: Json = {}): Json => ({
  appointmentId: id,
  patient: { ...who },
  startsAt,
  appointmentStatus: 'arrived',
  encounter: { encounterId: `e-${who.patientId}`, status: 'in_examination' },
  ...over,
})
export function detailBody(r: Req, over: Json = {}): Json {
  return {
    patientId: r.who.patientId,
    encounterId: `e-old-${r.who.patientId}`,
    serverNow,
    nutritionRequestId: r.id,
    versionId: r.versionId,
    requestedBy: r.requestedBy,
    finalizedAt: r.finalizedAt,
    purpose: r.purpose,
    requestedGuidance: r.requestedGuidance,
    cautions: r.cautions,
    acceptance: r.acceptance,
    cancelled: r.cancellation !== null,
    cancellation: r.cancellation,
    cancellationAcknowledgement: r.ack,
    records: {
      openDraftCount: r.recordState === 'drafting' ? 1 : 0,
      finalized: Array.from({ length: r.finalizedCount }, (_, i) => ({ recordId: `nrec-${i}`, versionNumber: 1, author: meRef, finalizedAt: '2026-12-12T01:15:00Z', clinicalAt: '2026-12-12T01:00:00Z', readStateForViewer: 'read' })),
    },
    ...over,
  }
}

export const patientBody = (w: Who): Json => ({
  ...w,
  demographicsVersion: { versionId: `v-${w.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-01-01T00:00:00Z', recordedBy: doctor },
  postalCode: null,
  address: null,
  phone: null,
  registeredAt: '2026-01-01T00:00:00Z',
  registeredBy: doctor,
  identityLinks: [],
  pendingCorrectionReview: false,
  versions: [],
  identityLinkHistory: [],
})

// ---------- 偽のサーバー ----------

export type Call = { method: string; url: string; path: string; query: URLSearchParams; body: Json | null }
export type World = {
  requests: Req[]
  appointments?: Json[]
  /** 一覧の時点（読むたびに変えたいとき）。 */
  now?: () => string
  /** 次のものは、undefined を返せば既定の応答になる。 */
  list?: (nth: number) => Response | Promise<Response> | undefined
  detail?: (id: string, nth: number) => Response | Promise<Response> | undefined
  accept?: (id: string, body: Json) => Response | Promise<Response> | undefined
  ack?: (id: string, body: Json) => Response | Promise<Response> | undefined
  patient?: (who: Who, query: URLSearchParams) => Response | Promise<Response> | undefined
}

export const listBody = (w: World, over: Json = {}): Json => ({
  date: today,
  serverNow: w.now?.() ?? serverNow,
  appointments: w.appointments ?? [],
  requests: w.requests.map((r) => listRow(r)),
  ...over,
})

export function serve(world: World): Call[] {
  const calls: Call[] = []
  let lists = 0
  let details = 0
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const [path = '', q = ''] = url.split('?')
      const query = new URLSearchParams(q)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null
      calls.push({ method, url, path, query, body })
      if (path === '/api/nutrition-worklist') return (await world.list?.(++lists)) ?? json(listBody(world))
      const m = /^\/api\/nutrition-requests\/([^/]+)(?:\/(accept|cancellation-acknowledgements))?$/.exec(path)
      if (m !== null) {
        const id = m[1]!
        const r = world.requests.find((x) => x.id === id)
        if (method === 'GET' && m[2] === undefined) return (await world.detail?.(id, ++details)) ?? (r === undefined ? problem(404, 'not-found') : json(detailBody(r)))
        if (method === 'POST' && m[2] === 'accept') {
          const own = await world.accept?.(id, body ?? {})
          if (own !== undefined) return own
          r!.acceptance = accepted(meRef, '2026-12-12T01:32:00Z')
          return json({ nutritionRequestId: id, versionId: r!.versionId, acceptedAt: '2026-12-12T01:32:00Z' })
        }
        if (method === 'POST') {
          const own = await world.ack?.(id, body ?? {})
          if (own !== undefined) return own
          r!.ack = acked(meRef, '2026-12-12T01:28:00Z')
          return json({ nutritionRequestId: id, ...r!.ack })
        }
      }
      const who = patients.find((p) => path === `/api/patients/${p.patientId}`)
      if (who !== undefined) return (await world.patient?.(who, query)) ?? json(patientBody(who))
      if (path === '/api/patients/search') return json({ results: patients, truncated: false })
      if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-01-01T00:00:00Z', applicationVersion: '0' })
      return problem(404, 'not-found')
    }),
  )
  return calls
}

/** 後で手で返す応答。 */
export function deferred() {
  let resolve!: (r: Response) => void
  const promise = new Promise<Response>((r) => {
    resolve = r
  })
  return { promise, resolve: (r: Response) => act(async () => {
    resolve(r)
    await new Promise((done) => setTimeout(done, 30))
  }) }
}

export const listReads = (calls: Call[]) => calls.filter((c) => c.path === '/api/nutrition-worklist')
export const detailReads = (calls: Call[], id?: string) => calls.filter((c) => c.method === 'GET' && c.path.startsWith('/api/nutrition-requests/') && (id === undefined || c.path === `/api/nutrition-requests/${id}`))
export const posts = (calls: Call[]) => calls.filter((c) => c.method !== 'GET' && c.path.startsWith('/api/nutrition-requests/'))

// ---------- 職員 ----------

export const dietitian: Session = {
  userId: 'dev-dietitian',
  displayName: meRef.displayName,
  roles: ['dietitian'],
  permissions: ['patient.basic.read', 'record.history.read', 'record.history.read.view', 'record.nutrition.write', 'record.nutrition.write.view', 'appointment.manage.nutrition', 'appointment.manage.nutrition.view'],
  idleTimeoutSeconds: 600, environment: null,
}
export const nurse: Session = {
  userId: 'dev-nurse',
  displayName: '架空 美咲',
  roles: ['nurse'],
  permissions: ['patient.basic.read', 'record.history.read', 'record.history.read.view', 'record.nutrition.write.view', 'appointment.manage', 'appointment.manage.view'],
  idleTimeoutSeconds: 600, environment: null,
}
export const physicianViewer: Session = {
  ...nurse,
  userId: 'dev-doctor',
  displayName: doctor.displayName,
  roles: ['physician'],
  permissions: [...nurse.permissions, 'order.nutrition_request.confirm', 'order.nutrition_request.confirm.view'],
}

// ---------- 画面の部品（推測の合わせ込みはここ。S1〜S4） ----------

export function show(session: Session) {
  return render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}
export const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
export const main = () => screen.getByRole('main')
export const text = () => main().textContent
export const listHeading = () => screen.findByRole('heading', { name: /^栄養指導の一覧/, level: 1 })
export const band = () => screen.getByRole('region', { name: '選んだ行の操作' })
export const filters = () => screen.getByRole('group', { name: '絞り込み' })
export const reload = () => screen.getByRole('button', { name: '一覧を読み直す' })

/** 一覧の行（列の見出しと組の見出しを除く。患者IDのある行だけ）。 */
export function rows(): HTMLElement[] {
  return screen
    .getAllByRole('table')
    .flatMap((t) => within(t).getAllByRole('row'))
    .filter((r) => patients.some((p) => r.textContent.includes(numberOf(p))))
}
/** 全部の文字を含む行。1つでなければ落とす。 */
export function rowWith(...parts: string[]): HTMLElement {
  const hit = rows().filter((r) => parts.every((t) => r.textContent.includes(t)))
  expect(hit, `「${parts.join('・')}」の行`).toHaveLength(1)
  return hit[0]!
}
export const requestRow = (who: Who, ...parts: string[]) => {
  const hit = rows().filter((r) => r.textContent.includes(numberOf(who)) && !r.textContent.includes('予約 ') && parts.every((t) => r.textContent.includes(t)))
  expect(hit, `患者ID ${numberOf(who)} の依頼の行${parts.join('・')}`).toHaveLength(1)
  return hit[0]!
}
export const settle = (ms = 30) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })

/** ログインの直後の一覧（NW1）が出るまで待つ。 */
export async function openList(session: Session = dietitian) {
  show(session)
  await listHeading()
  await screen.findByText(/時点の内容/)
}
export const nq1Heading = (who: Who) => screen.findByRole('heading', { name: new RegExp(`^栄養指導の依頼\\s*対象：患者ID ${numberOf(who)}`) })
export const acceptButton = () => screen.queryByRole<HTMLButtonElement>('button', { name: '依頼を引き受ける' })
export const ackButton = () => screen.queryByRole<HTMLButtonElement>('button', { name: '取消を確かめたと記録する' })

/** 一覧の行を選び、［患者を開いて依頼を見る］を押す（中身が出るのは待たない）。 */
export function pressOpen(who: Who, ...parts: string[]) {
  fireEvent.click(requestRow(who, ...parts))
  fireEvent.click(within(band()).getByRole('button', { name: '患者を開いて依頼を見る' }))
}
export async function openRequest(r: Req) {
  pressOpen(r.who)
  await nq1Heading(r.who)
  await screen.findByRole('button', { name: r.cancellation === null ? (r.acceptance === null ? '依頼を引き受ける' : '読み直す') : '取り消された内容を見る' })
  await settle()
}
export async function backToList() {
  fireEvent.click(screen.getByRole('button', { name: '栄養指導の一覧に戻る' }))
  await listHeading()
  await settle()
}
