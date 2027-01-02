// #90（保険の記録。リスクA）の受入テストのうち「保険の画面」：画面Cの節I（保険・資格確認）、入力の段 I1、確かめのダイアログ K-I2〜I4、
// 画面Cの保険の知らせ、確かめ待ちの一覧（画面G）の保険の行。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計：docs/specs/insurance.md 13節（画面）と 4〜7節（構造・API）、見本 design/mocks/insurance.html・insurance-dialogs.html。
// 受入条件：#90 のチケットとコメント（REQ-208 の5 の保険の訂正を確かめ待ちの一覧に足す、画面Gで kind: insurance の行を描き分ける、
// InsuranceValidity.On の写し）、REQ-207・REQ-208、ui-guidelines.md。
//
// 部品の名前は設計メモにないので、Workspace を通し、13節の見出し・ボタン・文の文字（役割と名前）だけで見る。
// 偽のサーバーは 5節の API を状態つきでまねる（5.1節の【患者の照合】：本文とパスの患者が違えば 409 patient-mismatch で何も書かない、
// 件がパスの患者のものでなければ 404、版の照らし、requestId の二重送信、二重の記録）。書き込みの後に、患者ごとの保険の状態を見て
// 「別の患者の保険が1件も変わらない」ことを確かめる。
// 13.6 の2（409 patient-mismatch の文と入力が残る）は、応答を差し替えずに、要求の本文の patientId を書き換えてこの偽のサーバーに送る。
// 13.6 は「実際のサーバーに送る」とも書いており、偽のサーバーでの確かめだけで HZ-013 の「まだ確かめていないこと」を閉じない
// （サーバーが拒む側は Issue90_HZ013_別の患者の本文で保険を記録すると409で何も書かない が確かめている）。
//
// 設計メモが決めていなくて推測した点：
// - 節Iは、見出し「保険・資格確認（HH:MM 時点）」を持つ section として探す（13.4 の見出し）。
// - 入力の段の欄のラベルは 13.5 の表の「欄」の名前で始まる（必須の印などが後ろに付いてもよい）。本人・家族と資格確認の方法は、
//   ラジオボタンか選ぶ欄のどちらでもよいように choose() で選ぶ。確かめた日の欄のラベルは「確かめた日」。
// - 日付の欄に入れる値は 13.5 の例の形（YYYY/MM/DD）。
// 架空の患者・職員・番号だけを使う（番号は 8.4節の作り方：都道府県に当たる桁を 00 にする）。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from './Workspace'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'

type Row = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; sex: string; address: string }
type Staff = { staffId: string; displayName: string }

const me: Staff = { staffId: 's-me', displayName: '架空 事務子' }
const otherStaff: Staff = { staffId: 's-other', displayName: '架空 事務一' }

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Record<string, unknown> = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

// 患者ID 0000101 は 13節の例と同じ番号。2人目は 4項目がすべて違う患者。
const haruko: Row = { patientId: 'p-1', patientNumber: '101', name: '試験　春子', nameKana: 'シケン　ハルコ', birthDate: '1970-04-01', sex: 'female', address: '架空県架空市1-2-3' }
const natsuko: Row = { patientId: 'p-2', patientNumber: '12357', name: '試験　夏子', nameKana: 'シケン　ナツコ', birthDate: '1985-08-08', sex: 'female', address: '架空県架空市5-6' }

const fieldKeys = ['insurerNumber', 'insuredSymbol', 'insuredNumber', 'insuredBranch', 'insuredRelationship', 'payerNumber', 'recipientNumber', 'validFrom', 'validTo'] as const
type Fields = Record<(typeof fieldKeys)[number], string | null>

type Ack = { acknowledgedAt: string; acknowledgedBy: Staff }
type Ver = Fields & {
  versionId: string
  version: number
  changeKind: 'created' | 'updated' | 'retracted'
  status: 'active' | 'retracted'
  reason: string | null
  recordedAt: string
  recordedBy: Staff
  reviewAcknowledgement: Ack | null
}
type Verification = { verificationId: string; verifiedOn: string; method: string; recordedAt: string; recordedBy: Staff; requestId: string }
type Ins = { insuranceId: string; kind: 'medical' | 'public_expense'; requestId: string; createdBy: Staff; versions: Ver[]; verifications: Verification[] }

function medical(over: Partial<Fields> = {}): Fields {
  return { insurerNumber: '000001', insuredSymbol: 'カクウ１', insuredNumber: '1235', insuredBranch: '00', insuredRelationship: 'insured', payerNumber: null, recipientNumber: null, validFrom: '2026-04-01', validTo: null, ...over }
}

function publicExpense(over: Partial<Fields> = {}): Fields {
  return { insurerNumber: null, insuredSymbol: null, insuredNumber: null, insuredBranch: null, insuredRelationship: null, payerNumber: '54000004', recipientNumber: '0000001', validFrom: '2026-04-01', validTo: '2026-11-30', ...over }
}

type Change = { fields?: Partial<Fields>; kind: 'updated' | 'retracted'; acked?: boolean; by?: Staff; reason?: string }

/** 件を1つ作る。changes は版2以降（古い順）。acked を付けた版は確かめ終わり。 */
function insurance(id: string, kind: Ins['kind'], fields: Fields, changes: Change[] = [], verifications: { verifiedOn: string; method: string }[] = []): Ins {
  const versions: Ver[] = [
    { ...fields, versionId: `${id}-v1`, version: 1, changeKind: 'created', status: 'active', reason: null, recordedAt: '2026-12-01T00:00:00Z', recordedBy: me, reviewAcknowledgement: null },
  ]
  changes.forEach((c, i) => {
    const prev = versions[versions.length - 1]
    versions.push({
      ...prev,
      ...(c.fields ?? {}),
      versionId: `${id}-v${i + 2}`,
      version: i + 2,
      changeKind: c.kind,
      status: c.kind === 'retracted' ? 'retracted' : 'active',
      reason: c.reason ?? (c.kind === 'retracted' ? '別の患者の保険を記録した' : '番号の打ち間違い'),
      recordedAt: `2026-12-15T00:5${i}:00Z`,
      recordedBy: c.by ?? me,
      reviewAcknowledgement: c.acked ? { acknowledgedAt: '2026-12-15T01:00:00Z', acknowledgedBy: me } : null,
    })
  })
  return {
    insuranceId: id,
    kind,
    requestId: `rq-${id}`,
    createdBy: me,
    versions,
    verifications: verifications.map((v, i) => ({ verificationId: `vf-${id}-${i}`, ...v, recordedAt: '2026-12-10T00:31:00Z', recordedBy: me, requestId: `rqv-${id}-${i}` })),
  }
}

const current = (i: Ins) => i.versions[i.versions.length - 1]
const changed = (v: Ver, before: Ver | undefined) => (before === undefined ? [] : fieldKeys.filter((k) => v[k] !== before[k]))

type Call = { method: string; url: string; body: Record<string, unknown> | null }

type Options = {
  reasonRequired?: boolean
  /** 保険の読み（GET …/insurances）を止める・差し替える（n はその患者の何回目の読みか）。 */
  holdRead?: (patientId: string, n: number) => Promise<Response | undefined> | Response | undefined
  /** 画面が送った書き込みの本文を、偽のサーバーが受け取る前に書き換える（13.6 の2：本文の patientId をずらして送る）。 */
  rewriteBody?: (url: string, body: Record<string, unknown>) => Record<string, unknown>
  /** 書き込みの応答を差し替える（結果が分からない 503 など）。undefined を返せば偽のサーバーが普通に処理する。 */
  intercept?: (method: string, url: string, body: Record<string, unknown> | null, n: number) => Promise<Response | undefined> | Response | undefined
  /** 確かめ待ちの一覧の行をそのまま返す（画面Gの試験）。なければ保険の状態から作る。 */
  reviews?: unknown[]
}

function fakeServer(rows: Row[], store: Record<string, Ins[]>, options: Options = {}) {
  const calls: Call[] = []
  const readCounts = new Map<string, number>()
  let writeCount = 0
  let seq = 0
  const identity = (r: Row) => ({ patientId: r.patientId, patientNumber: r.patientNumber, name: r.name, nameKana: r.nameKana, birthDate: r.birthDate, age: 46, sex: r.sex, hasSameKana: false, hasActiveIdentityLink: false })
  const detail = (r: Row) => ({
    ...identity(r),
    demographicsVersion: { versionId: `v-${r.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: me },
    postalCode: '1000001', address: r.address, phone: '000-0000-0000', registeredAt: '2026-12-01T00:00:00Z', registeredBy: me,
    identityLinks: [], pendingCorrectionReview: false, visitInfoAvailable: false, lastVisitDate: null,
    versions: [{ versionId: `v-${r.patientId}`, version: 1, changeKind: 'registration', name: r.name, nameKana: r.nameKana, birthDate: r.birthDate, sex: r.sex, postalCode: '1000001', address: r.address, phone: '000-0000-0000', changedFields: [], reason: null, recordedAt: '2026-12-01T00:00:00Z', recordedBy: me, duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] } }],
    identityLinkHistory: [],
  })
  const versionJson = (v: Ver, before: Ver | undefined, withChanged: boolean) => (withChanged ? { ...v, changedFields: changed(v, before) } : { ...v })
  const verificationJson = (v: Verification) => ({ verificationId: v.verificationId, verifiedOn: v.verifiedOn, method: v.method, recordedAt: v.recordedAt, recordedBy: v.recordedBy })
  const readBody = (patientId: string, history: boolean) => ({
    patientId,
    insurances: [...(store[patientId] ?? [])]
      .sort((a, b) => (a.kind === b.kind ? 0 : a.kind === 'medical' ? -1 : 1))
      .filter((i) => history || current(i).status === 'active')
      .map((i) => {
        const checks = [...i.verifications].sort((a, b) => (a.verifiedOn < b.verifiedOn ? 1 : a.verifiedOn > b.verifiedOn ? -1 : 0))
        return {
          insuranceId: i.insuranceId,
          kind: i.kind,
          currentVersion: versionJson(current(i), undefined, false),
          lastVerification: checks.length === 0 ? null : verificationJson(checks[0]),
          history: history ? { versions: [...i.versions].reverse().map((v) => versionJson(v, i.versions.find((b) => b.version === v.version - 1), true)), verifications: checks.map(verificationJson) } : null,
        }
      }),
  })
  const writeResponse = (patientId: string, i: Ins, status: number) => {
    const v = current(i)
    return json({ patientId, insuranceId: i.insuranceId, version: { versionId: v.versionId, version: v.version, changeKind: v.changeKind, status: v.status, recordedAt: v.recordedAt, recordedBy: v.recordedBy } }, status)
  }
  const sameNumbers = (kind: Ins['kind'], a: Fields, b: Fields) =>
    kind === 'medical'
      ? a.insurerNumber === b.insurerNumber && a.insuredSymbol === b.insuredSymbol && a.insuredNumber === b.insuredNumber && a.insuredBranch === b.insuredBranch
      : a.payerNumber === b.payerNumber && a.recipientNumber === b.recipientNumber
  const fieldsOf = (b: Record<string, unknown>): Fields => Object.fromEntries(fieldKeys.map((k) => [k, typeof b[k] === 'string' && b[k] !== '' ? b[k] : null])) as Fields
  const pending = () =>
    Object.entries(store).flatMap(([patientId, list]) =>
      list.flatMap((i) => i.versions.filter((v) => v.changeKind !== 'created' && v.reviewAcknowledgement === null).map((v) => ({ patientId, i, v }))),
    )

  const handle = (method: string, url: string, body: Record<string, unknown> | null): Response => {
    if (url === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
    if (url === '/api/patients/correction-reviews/count') return json({ count: options.reviews?.length ?? pending().length })
    if (url === '/api/patients/correction-reviews') {
      const items =
        options.reviews ??
        pending().map(({ patientId, i, v }) => ({
          kind: 'insurance',
          patient: identity(rows.find((r) => r.patientId === patientId)!),
          insuranceId: i.insuranceId,
          versionId: v.versionId,
          version: v.version,
          changeKind: v.changeKind,
          changedFields: changed(v, i.versions.find((b) => b.version === v.version - 1)),
          recordedAt: v.recordedAt,
          recordedBy: v.recordedBy,
        }))
      return json({ items, truncated: false })
    }
    if (url === '/api/patients/search') {
      const b = body ?? {}
      return json({ results: rows.filter((r) => b.patientNumber === undefined || Number(b.patientNumber) === Number(r.patientNumber)).map(identity), truncated: false })
    }
    const ins = /^\/api\/patients\/([^/?]+)\/insurances(?:\/([^/?]+))?(?:\/(versions|retraction|verifications))?(?:\/([^/?]+)\/(review-acknowledgement))?(\?.*)?$/.exec(url)
    if (ins) {
      const [, patientId, insuranceId, sub, versionId, ack, query] = ins
      const params = new URLSearchParams((query ?? '').slice(1))
      if (method === 'GET' && insuranceId === undefined) {
        if (options.reasonRequired && !params.has('accessReason')) return problem(403, 'access-reason-required')
        return json(readBody(patientId, params.get('include') === 'history'))
      }
      if (method !== 'POST' || body === null) return new Response('', { status: 405 })
      // 確かめ終わりは本文なしで、パスの患者・件・版の組を照らす（5.7節）。
      if (ack !== undefined) {
        const target = (store[patientId] ?? []).find((i) => i.insuranceId === insuranceId)
        const v = target?.versions.find((x) => x.versionId === versionId)
        if (target === undefined || v === undefined) return problem(404, 'not-found')
        if (v.changeKind === 'created') return problem(409, 'review-not-required')
        if (v.reviewAcknowledgement !== null) return json({ versionId: v.versionId, ...v.reviewAcknowledgement }, 200)
        v.reviewAcknowledgement = { acknowledgedAt: '2026-12-15T01:10:00Z', acknowledgedBy: me }
        return json({ versionId: v.versionId, ...v.reviewAcknowledgement }, 201)
      }
      // 【患者の照合】（5.1節）：本文の患者がパスの患者と違えば、何も書かずに 409。
      if (body.patientId !== patientId) return problem(409, 'patient-mismatch')
      const list = (store[patientId] ??= [])
      if (insuranceId === undefined) {
        const requestId = String(body.requestId)
        const kind = body.kind === 'public_expense' ? 'public_expense' : 'medical'
        const fields = fieldsOf(body)
        for (const [owner, l] of Object.entries(store)) {
          const same = l.find((i) => i.requestId === requestId)
          if (same !== undefined) {
            const v1 = same.versions[0]
            const ok = owner === patientId && same.createdBy.staffId === me.staffId && same.kind === kind && fieldKeys.every((k) => v1[k] === fields[k])
            return ok ? writeResponse(patientId, same, 200) : problem(409, 'request-id-reused')
          }
        }
        const dup = list.find((i) => i.kind === kind && current(i).status === 'active' && sameNumbers(kind, current(i), fields))
        if (dup !== undefined) return problem(409, 'insurance-duplicate', { insuranceId: dup.insuranceId })
        const created = insurance(`new-${++seq}`, kind, fields)
        created.requestId = requestId
        list.push(created)
        return writeResponse(patientId, created, 201)
      }
      const target = list.find((i) => i.insuranceId === insuranceId)
      if (target === undefined) return problem(404, 'not-found')
      const cur = current(target)
      if (sub === 'verifications') {
        if (cur.status === 'retracted') return problem(409, 'insurance-retracted')
        const v: Verification = { verificationId: `vf-${++seq}`, verifiedOn: String(body.verifiedOn), method: String(body.method), recordedAt: '2026-12-15T01:03:00Z', recordedBy: me, requestId: String(body.requestId) }
        target.verifications.push(v)
        return json({ verificationId: v.verificationId, recordedAt: v.recordedAt }, 201)
      }
      // 二重送信（5.3節の手順4・5.4節）：今の版が expectedVersionId の次の版で、同じ職員が同じ中身で書いたものなら、
      // 版を足さずに 200 と今の版を返す（結果が分からない 503 の後の送り直し）。取り消し済みの判定より先に見る。
      const prev = target.versions.find((x) => x.version === cur.version - 1)
      if (prev !== undefined && body.expectedVersionId === prev.versionId && cur.recordedBy.staffId === me.staffId) {
        if (sub === 'retraction' && cur.changeKind === 'retracted') return writeResponse(patientId, target, 200)
        const sent = fieldsOf(body)
        if (sub === 'versions' && cur.changeKind === 'updated' && fieldKeys.every((k) => cur[k] === sent[k])) return writeResponse(patientId, target, 200)
      }
      if (cur.status === 'retracted') return problem(409, 'insurance-retracted')
      if (body.expectedVersionId !== cur.versionId) {
        return problem(409, 'version-conflict', { versionId: cur.versionId, version: cur.version, changeKind: cur.changeKind, status: cur.status, recordedAt: cur.recordedAt, recordedBy: cur.recordedBy })
      }
      const next: Ver =
        sub === 'retraction'
          ? { ...cur, versionId: `${insuranceId}-v${cur.version + 1}`, version: cur.version + 1, changeKind: 'retracted', status: 'retracted', reason: String(body.reason), recordedAt: '2026-12-15T01:05:00Z', recordedBy: me, reviewAcknowledgement: null }
          : { ...cur, ...fieldsOf(body), versionId: `${insuranceId}-v${cur.version + 1}`, version: cur.version + 1, changeKind: 'updated', status: 'active', reason: typeof body.reason === 'string' && body.reason !== '' ? body.reason : null, recordedAt: '2026-12-15T01:05:00Z', recordedBy: me, reviewAcknowledgement: null }
      target.versions.push(next)
      return writeResponse(patientId, target, 201)
    }
    const m = /^\/api\/patients\/([^/?]+)(\?.*)?$/.exec(url)
    if (m && method === 'GET') {
      const params = new URLSearchParams((m[2] ?? '').slice(1))
      if (options.reasonRequired && !params.has('accessReason')) return problem(403, 'access-reason-required')
      const r = rows.find((x) => x.patientId === m[1])
      return r ? json(detail(r)) : json({}, 404)
    }
    return new Response('', { status: 404 })
  }

  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      let body = typeof init?.body === 'string' && init.body !== '' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      if (body !== null && method === 'POST' && options.rewriteBody) body = options.rewriteBody(url, body)
      calls.push({ method, url, body })
      const read = /^\/api\/patients\/([^/?]+)\/insurances(\?.*)?$/.exec(url)
      if (read && method === 'GET' && options.holdRead) {
        const n = (readCounts.get(read[1]) ?? 0) + 1
        readCounts.set(read[1], n)
        const held = await options.holdRead(read[1], n)
        if (held) return held
      }
      if (method === 'POST' && options.intercept) {
        const replaced = await options.intercept(method, url, body, ++writeCount)
        if (replaced) return replaced
      }
      return handle(method, url, body)
    }),
  )
  return calls
}

const base = ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view']
const clerk: Session = { userId: 'dev-clerk', displayName: me.displayName, roles: ['clerk'], permissions: [...base, 'insurance.record', 'insurance.record.view'], idleTimeoutSeconds: 600, environment: null }
const physician: Session = { userId: 'dev-doctor', displayName: '架空 医師', roles: ['physician'], permissions: ['patient.basic.read', 'patient.register.view', 'patient.duplicate_flag.view', 'insurance.record.view'], idleTimeoutSeconds: 600, environment: null }
const dietitian: Session = { userId: 'dev-dietitian', displayName: '架空 栄養士', roles: ['dietitian'], permissions: ['patient.basic.read'], idleTimeoutSeconds: 600, environment: null }

function renderTab(session: Session = clerk) {
  return render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  window.localStorage.clear()
  window.sessionStorage.clear()
})

const flush = () =>
  act(async () => {
    await new Promise((r) => setTimeout(r, 0))
  })

const navButton = (name: RegExp, scope: HTMLElement = document.body) => within(within(scope).getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name })

async function openByNumber(number: string, expectedName: RegExp, scope: HTMLElement = document.body) {
  fireEvent.click(navButton(/患者を探す/, scope))
  fireEvent.change(within(scope).getByLabelText('患者ID'), { target: { value: number } })
  fireEvent.click(within(scope).getByRole('button', { name: '探す' }))
  const row = await within(scope).findByRole('row', { name: new RegExp(`患者ID ${number.padStart(7, '0')}`) })
  fireEvent.keyDown(row, { key: 'Enter' })
  await within(scope).findByRole('heading', { name: expectedName })
}

/** 画面Cの節I（13.4。見出し「保険・資格確認（HH:MM 時点）」の section）。 */
async function sectionI(scope: HTMLElement = document.body) {
  const heading = await within(scope).findByRole('heading', { name: /^保険・資格確認/ })
  const section = heading.closest('section')
  if (section === null) throw new Error('節Iの section が見つからない')
  return section as HTMLElement
}

/** 節Iを読み終えるまで待つ（「読み込んでいます…」が消え、件か「記録はありません」が出る）。 */
async function loadedSectionI(scope: HTMLElement = document.body) {
  const s = await sectionI(scope)
  await waitFor(() => expect(s.textContent).toMatch(/主保険/))
  await waitFor(() => expect(s.textContent).not.toContain('読み込んでいます'))
  return s
}

/** ラジオボタンか選ぶ欄のどちらでも、見える文字で選ぶ（13.5 は「選ぶ欄」とだけ書いている）。 */
function choose(scope: HTMLElement, groupLabel: RegExp, option: string) {
  const radio = within(scope).queryByRole('radio', { name: option })
  if (radio !== null) {
    fireEvent.click(radio)
    return
  }
  const select = within(scope).getByLabelText(groupLabel) as HTMLSelectElement
  const opt = Array.from(select.options).find((o) => o.textContent === option)
  if (opt === undefined) throw new Error(`選択肢がない：${option}`)
  fireEvent.change(select, { target: { value: opt.value } })
}

const input = (scope: HTMLElement, label: RegExp) => within(scope).getByLabelText(label) as HTMLInputElement
const type = (scope: HTMLElement, label: RegExp, value: string) => fireEvent.change(input(scope, label), { target: { value } })
const writes = (calls: Call[]) => calls.filter((c) => c.method === 'POST' && c.url.includes('/insurances'))
/** 要素の文字（textContent）。 */
const text = (el: HTMLElement) => el.textContent ?? ''
/** その患者の保険の読み（GET …/insurances）。 */
const insuranceReads = (calls: Call[], patientId: string) => calls.filter((c) => c.method === 'GET' && new RegExp(`^/api/patients/${patientId}/insurances(\\?|$)`).test(c.url))

/**
 * 節Iの確かめ待ちの行のうち、label（例「第2版の訂正（番号：1234 → 1235）」）を含む行の［食い違いを確かめたと記録する］。
 * 行は、ボタンから親をたどって最初に「レセコンとの確かめ待ち」を含む要素とする（部品の形は設計メモにないので、13.4 の行の文字で探す）。
 */
function ackButtonFor(s: HTMLElement, label: string): HTMLElement {
  const found = within(s)
    .getAllByRole('button', { name: '食い違いを確かめたと記録する' })
    .filter((b) => {
      let el: HTMLElement | null = b.parentElement
      while (el !== null && el !== s && !text(el).includes('レセコンとの確かめ待ち')) el = el.parentElement
      return el !== null && el !== s && text(el).split('レセコンとの確かめ待ち').length - 1 === 1 && text(el).includes(label)
    })
  if (found.length !== 1) throw new Error(`確かめ待ちの行が1つに決まらない：${label}（${found.length}行）`)
  return found[0]
}

/** 文字の中で、marker の後に最初に出る「本日：…」の判定を返す（件ごとの本日の判定を、番号で見分けて読む）。 */
function todayAfter(all: string, marker: string): string {
  const at = all.indexOf(marker)
  if (at < 0) throw new Error(`見つからない：${marker}`)
  const m = /本日：(期間内|期間外（開始日の前）|期間外（終了日の後）|期間の記録なし)/.exec(all.slice(at))
  return m === null ? '（本日の判定なし）' : m[1]
}

/** 主保険の入力の段を開き、欄を埋める（本人・家族は選ばない）。 */
async function openMedicalInput(scope: HTMLElement) {
  const s = await loadedSectionI(scope)
  fireEvent.click(within(s).getByRole('button', { name: '主保険を記録する' }))
  type(s, /^保険者番号/, '06000003')
  type(s, /^記号/, 'カクウ２')
  type(s, /^番号/, '0042')
  type(s, /^枝番/, '01')
  return s
}

// ---------------------------------------------------------------------------------------------------------------
describe('#90 節Iの表示（13.3・13.4。REQ-207 の1・2・3・5）', () => {
  it('Issue90_REQ207_1_節Iは主保険と公費を13.3の名前で出し同じ保険者番号の別の保険と受給者番号のない公費を見分けられる', async () => {
    fakeServer([haruko], {
      'p-1': [
        insurance('i-1', 'medical', medical(), [], [{ verifiedOn: '2026-12-10', method: 'online_qualification' }]),
        insurance('i-2', 'medical', medical({ insuredSymbol: 'カクウ２', insuredNumber: '0042', insuredBranch: null, insuredRelationship: 'dependent', validFrom: null, validTo: '2027-03-31' })),
        insurance('i-3', 'public_expense', publicExpense()),
        insurance('i-4', 'public_expense', publicExpense({ payerNumber: '54000012', recipientNumber: null, validFrom: null, validTo: null })),
      ],
    })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    const all = text(s)

    expect(all).toContain('主保険（2件）')
    expect(all).toContain('公費（2件）')
    expect(all).toContain('保険者番号 000001・記号 カクウ１・番号 1235・枝番 00・本人')
    expect(all).toContain('保険者番号 000001・記号 カクウ２・番号 0042・家族')
    expect(all).toContain('負担者番号 54000004・受給者番号 0000001')
    // 受給者番号の記録がなければ「受給者番号なし」と書く（書かないと、受給者番号のある別の受給者証と同じに見える）。
    expect(all).toContain('負担者番号 54000012・受給者番号なし')
    // 期間（13.3）：片方だけなら記録のない側をそう書く。どちらもなければ「期間の記録なし」。
    expect(all).toContain('期間 2026/04/01〜（終了日の記録なし）')
    expect(all).toContain('期間 （開始日の記録なし）〜2027/03/31')
    expect(all).toContain('期間 2026/04/01〜2026/11/30')
    expect(all).toContain('期間の記録なし')
    // 最後の資格確認（REQ-207 の3）。確かめた日は応答の verifiedOn のまま。なければ「記録なし」。
    expect(all).toContain('資格確認：2026/12/10 電子資格確認（架空 事務子）')
    expect(all).toContain('資格確認：記録なし')
  })

  it('Issue90_REQ207_2_HZ144_本日の判定は医療機関の地域の今日で4つを文字で出す（端末の時刻がUTCで前日でも日本の今日で判定する）', async () => {
    // 2026-12-11T15:30Z は日本では 2026-12-12 00:30。UTC の日付で判定すると、終了日 12/11 の保険を期間内と見て、開始日 12/12 の保険を期間外と見る。
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-12-11T15:30:00Z'))
    fakeServer([haruko], {
      'p-1': [
        insurance('i-1', 'medical', medical({ insuredNumber: '0011', validFrom: '2026-04-01', validTo: '2026-12-11' })),
        insurance('i-2', 'medical', medical({ insuredNumber: '0012', validFrom: '2026-12-12', validTo: null })),
        insurance('i-3', 'medical', medical({ insuredNumber: '0013', validFrom: '2026-12-13', validTo: null })),
        insurance('i-4', 'medical', medical({ insuredNumber: '0014', validFrom: null, validTo: null })),
      ],
    })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const all = text(await loadedSectionI())

    expect(todayAfter(all, '番号 0011')).toBe('期間外（終了日の後）')
    expect(todayAfter(all, '番号 0012')).toBe('期間内')
    expect(todayAfter(all, '番号 0013')).toBe('期間外（開始日の前）')
    expect(todayAfter(all, '番号 0014')).toBe('期間の記録なし')
  })

  it('Issue90_REQ207_2_期間外の保険にも記録の操作を止めない（期間の訂正・期間外の保険の記録は正当な操作）', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-12-15T01:00:00Z'))
    fakeServer([haruko], { 'p-1': [insurance('i-1', 'medical', medical({ validTo: '2026-11-30' }))] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    expect(text(s)).toContain('本日：期間外（終了日の後）')
    expect((within(s).getByRole('button', { name: '直す' }) as HTMLButtonElement).disabled).toBe(false)
    expect((within(s).getByRole('button', { name: '資格確認を記録する' }) as HTMLButtonElement).disabled).toBe(false)
  })

  it('Issue90_UI610_件がないときは主保険と公費の小見出しと「記録はありません」を出し読み込めなかったときと同じ見た目にしない', async () => {
    fakeServer([haruko], { 'p-1': [] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    expect(text(s)).toContain('主保険の記録はありません。')
    expect(text(s)).toContain('公費の記録はありません。')
    expect(within(s).getByRole('button', { name: '主保険を記録する' })).toBeTruthy()
    expect(within(s).getByRole('button', { name: '公費を記録する' })).toBeTruthy()
  })

  it('Issue90_UI610_読み込めなかったときは節全体を「読み込めませんでした（記録がないのではありません）」に替え件も記録の操作も保険の知らせも出さない', async () => {
    fakeServer([haruko], { 'p-1': [insurance('i-1', 'medical', medical(), [{ kind: 'updated', fields: { insuredNumber: '1236' } }])] }, {
      holdRead: () => problem(500, 'internal-error'),
    })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await sectionI()
    await waitFor(() => expect(text(s)).toContain('保険を読み込めませんでした（記録がないのではありません）'))
    expect(within(s).getByRole('button', { name: /読み直す/ })).toBeTruthy()
    expect(text(s)).not.toContain('記録はありません')
    expect(within(s).queryByRole('button', { name: '主保険を記録する' })).toBeNull()
    expect(within(s).queryByRole('button', { name: '公費を記録する' })).toBeNull()
    // 件数が分からないので、画面Cの保険の知らせも出さない（13.11）。
    expect(text(screen.getByRole('main'))).not.toContain('保険の訂正・取消があります')
  })

  it('Issue90_REQ207_5_節Iは開いた回の開く理由を付けていつも include=history で読む（閲覧の記録は1回）', async () => {
    const calls = fakeServer([haruko], { 'p-1': [insurance('i-1', 'medical', medical())] }, { reasonRequired: true })
    renderTab()
    fireEvent.click(navButton(/患者を探す/))
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '101' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0000101/ }), { key: 'Enter' })
    const dialog = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    fireEvent.click(within(dialog).getByRole('radio', { name: 'その他' }))
    fireEvent.click(within(dialog).getByRole('button', { name: '開く' }))
    await screen.findByRole('heading', { name: /基本情報：試験　春子/ })
    await loadedSectionI()
    await flush()

    const reads = calls.filter((c) => c.method === 'GET' && /^\/api\/patients\/p-1\/insurances/.test(c.url))
    expect(reads).toHaveLength(1)
    const params = new URLSearchParams(reads[0].url.split('?')[1] ?? '')
    expect(params.get('include')).toBe('history')
    expect(params.get('accessReason')).toBe('other')
    // 別の患者の保険は読みに行かない。
    expect(calls.filter((c) => c.url.includes('/insurances') && !c.url.startsWith('/api/patients/p-1/'))).toHaveLength(0)
  })
})

// ---------------------------------------------------------------------------------------------------------------
describe('#90 履歴（13.4 の［履歴を表示］。REQ-207 の5）', () => {
  it('Issue90_REQ207_5_履歴を表示は件ごとに版を新しい順に番号・種類・日時・職員・理由・中身の全体で出し確かめを終えた取り消した件と資格確認の記録も出す', async () => {
    const store: Record<string, Ins[]> = {
      'p-1': [
        // 有効な件：第1版（番号 1234）を、別の職員が第2版で 1235 に直し、第2版は確かめ終わり。資格確認は2回。
        insurance(
          'i-1',
          'medical',
          medical({ insuredNumber: '1234' }),
          [{ kind: 'updated', fields: { insuredNumber: '1235' }, by: otherStaff, acked: true }],
          [
            { verifiedOn: '2026-11-05', method: 'insurance_card' },
            { verifiedOn: '2026-12-10', method: 'online_qualification' },
          ],
        ),
        // 取り消した件：確かめをすべて終えている（節Iには出ず、履歴にだけ残る。13.4）。
        insurance('i-4', 'medical', medical({ insurerNumber: '06000011', insuredNumber: '0077' }), [{ kind: 'retracted', acked: true }]),
      ],
    }
    const calls = fakeServer([haruko], store)
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    await flush()
    // 押す前：前の版の中身と、確かめを終えた取り消した件は出ていない。
    expect(text(document.body)).not.toContain('番号 1234')
    expect(text(document.body)).not.toContain('06000011')
    const readsBefore = insuranceReads(calls, 'p-1').length

    fireEvent.click(within(s).getByRole('button', { name: '履歴を表示' }))
    await waitFor(() => expect(text(document.body)).toContain('訂正済み（第2版に置き換え）'))
    const h = text(document.body)

    // 版の行：版の番号・種類（記録・訂正・取消）・日時（医療機関の地域の時刻）・職員・理由。
    // 取り消した件にも「第1版 記録」があり、件どうしの並びは設計メモにないので、件 i-1 の第2版の行（訂正（番号）はこの件だけ）から後を見る。
    const v2 = h.search(/第2版\s*訂正（番号）/)
    expect(v2).toBeGreaterThanOrEqual(0)
    const v1Body = h.indexOf('保険者番号 000001・記号 カクウ１・番号 1234・枝番 00・本人')
    // 件ごとに新しい順：第2版の行が、第1版（番号 1234）の中身より先。
    expect(v1Body).toBeGreaterThan(v2)
    const v1 = v2 + h.slice(v2).search(/第1版\s*記録/)
    expect(v1).toBeGreaterThan(v2)
    expect(v1).toBeLessThan(v1Body)
    expect(h.slice(v2, v1)).toContain('2026/12/15 09:50 架空 事務一')
    expect(h.slice(v2, v1)).toContain('理由：番号の打ち間違い')
    expect(h.slice(v1, v1Body)).toContain('2026/12/01 09:00 架空 事務子')
    // 各版の中身の全体（13.3 の書き方）。前の版の番号 1234 も読める。
    expect(h.slice(v2, v1)).toContain('保険者番号 000001・記号 カクウ１・番号 1235・枝番 00・本人')
    // 確かめ終わり。
    expect(h).toContain('レセコンとの確かめ：2026/12/15 10:00 架空 事務子')
    // 資格確認の記録は件ごとに新しい順。
    const c1 = h.indexOf('2026/12/10 電子資格確認（架空 事務子 2026/12/10 09:31 記録）')
    const c2 = h.indexOf('2026/11/05 被保険者証の提示（架空 事務子 2026/12/10 09:31 記録）')
    expect(c1).toBeGreaterThanOrEqual(0)
    expect(c2).toBeGreaterThanOrEqual(0)
    expect(c1).toBeLessThan(c2)
    // 確かめを終えた取り消した件も「取消」の件として出し、取り消した版と理由、取り消す前の中身を読める。
    expect(h).toContain('保険者番号 06000011・記号 カクウ１・番号 0077・枝番 00・本人')
    expect(h).toMatch(/第2版\s*取消/)
    expect(h).toContain('理由：別の患者の保険を記録した')

    // 履歴は既に include=history で読んだものを出す（読み直さない。閲覧の記録を増やさない）。
    await flush()
    expect(insuranceReads(calls, 'p-1')).toHaveLength(readsBefore)
    expect(writes(calls)).toHaveLength(0)
  })
})

// ---------------------------------------------------------------------------------------------------------------
describe('#90 レセコンとの確かめ待ち（REQ-208 の5・HZ-014。13.4・13.8）', () => {
  it('Issue90_REQ208_5_HZ014_訂正と取消の確かめ待ちの版を件の中に1版1行で出し確かめ終えた版は出さない。画面Cの知らせに版の数を出す', async () => {
    fakeServer([haruko], {
      'p-1': [
        // 有効な件：第2版の訂正（番号 1234 → 1235）が確かめ待ち。
        insurance('i-1', 'medical', medical({ insuredNumber: '1234' }), [{ kind: 'updated', fields: { insuredNumber: '1235' } }]),
        // 有効な件：第2版の訂正は確かめ終わり（出さない）。
        insurance('i-2', 'public_expense', publicExpense({ recipientNumber: '0000002' }), [{ kind: 'updated', fields: { validTo: '2026-12-31' }, acked: true }]),
        // 取り消した件：第2版の訂正が確かめ待ち、第3版の取消は確かめ終わり（前の訂正の版が残る間は「取り消した保険」に出し続ける）。
        insurance('i-3', 'medical', medical({ insurerNumber: '06000003', insuredSymbol: 'カクウ３', insuredNumber: '0042', insuredRelationship: 'dependent' }), [
          { kind: 'updated', fields: { insuredSymbol: 'カクウ４' } },
          { kind: 'retracted', acked: true },
        ]),
        // 取り消した件：すべて確かめ終わり（節Iには出さず、履歴にだけ残る）。
        insurance('i-4', 'medical', medical({ insurerNumber: '06000011', insuredNumber: '0077' }), [{ kind: 'retracted', acked: true }]),
      ],
    })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    const all = text(s)

    expect(all).toContain('レセコンとの確かめ待ち：第2版の訂正（番号：1234 → 1235）')
    expect(all).not.toContain('終了日：2026/11/30 → 2026/12/31')
    expect(all).toContain('取り消した保険（レセコンとの確かめ待ち 1件）')
    expect(all).toContain('レセコンとの確かめ待ち：第2版の訂正（記号：カクウ３ → カクウ４）')
    // 取り消した件にも種類と番号を出す（13.3）。
    expect(all).toContain('保険者番号 06000003')
    // すべて確かめ終えた取り消した件は、［履歴を表示］を押す前の節Iに出さない。
    expect(all).not.toContain('06000011')
    expect(within(s).getAllByRole('button', { name: '食い違いを確かめたと記録する' })).toHaveLength(2)
    // 画面Cの知らせ（13.4）：確かめ待ちの版の数。
    expect(text(screen.getByRole('main'))).toContain('保険の訂正・取消があります（2件）')
    // 確かめ待ちの印は色だけでなく文字の見出しで見分ける。版1（記録）は確かめ待ちに載らない。
    expect(all).not.toContain('第1版')
  })

  it('Issue90_REQ208_5_HZ014_食い違いを確かめたと記録するはその版のversionIdを開いた患者のパスで送り記録すると確かめ待ちの行と知らせが消える', async () => {
    const store = { 'p-1': [insurance('i-1', 'medical', medical({ insuredNumber: '1234' }), [{ kind: 'updated', fields: { insuredNumber: '1235' } }])] }
    const calls = fakeServer([haruko], store)
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    fireEvent.click(within(s).getByRole('button', { name: '食い違いを確かめたと記録する' }))

    const dialog = await screen.findByRole('dialog')
    // K-I4：対象の患者の枠、その版の訂正の前 → 後。最初のフォーカスは［やめる］（UI-5-4）。
    expect(text(dialog)).toContain('試験　春子')
    expect(text(dialog)).toContain('0000101')
    expect(text(dialog)).toContain('第2版')
    expect(text(dialog)).toContain('1234')
    expect(text(dialog)).toContain('1235')
    expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'やめる' }))
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))

    await screen.findByText(/確かめを記録しました（/)
    const acks = writes(calls).filter((c) => c.url.endsWith('/review-acknowledgement'))
    expect(acks.map((c) => c.url)).toEqual(['/api/patients/p-1/insurances/i-1/versions/i-1-v2/review-acknowledgement'])
    await waitFor(() => expect(text(s)).not.toContain('レセコンとの確かめ待ち'))
    await waitFor(() => expect(text(screen.getByRole('main'))).not.toContain('保険の訂正・取消があります'))
  })

  it('Issue90_REQ208_5_HZ014_確かめ待ちの版が2つある件で前の版の行から記録するとその版のversionIdを送りもう1つの版の行は残る', async () => {
    const store: Record<string, Ins[]> = {
      'p-1': [
        // 有効な件：第2版（番号 1234 → 1235）と第3版（終了日を入れた）の2つが確かめ待ち。今の版は第3版。
        insurance('i-1', 'medical', medical({ insuredNumber: '1234' }), [
          { kind: 'updated', fields: { insuredNumber: '1235' } },
          { kind: 'updated', fields: { validTo: '2026-12-31' }, reason: '資格喪失' },
        ]),
        // 取り消した件：取消の前の第2版の訂正と、第3版の取消の2つが確かめ待ち。今の版は第3版（取消）。
        insurance('i-3', 'medical', medical({ insurerNumber: '06000003', insuredSymbol: 'カクウ３', insuredNumber: '0042', insuredRelationship: 'dependent' }), [
          { kind: 'updated', fields: { insuredSymbol: 'カクウ４' } },
          { kind: 'retracted' },
        ]),
      ],
    }
    const calls = fakeServer([haruko], store)
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    expect(text(screen.getByRole('main'))).toContain('保険の訂正・取消があります（4件）')

    // 1. 有効な件の、今の版より前の第2版の行から記録する。
    fireEvent.click(ackButtonFor(s, '第2版の訂正（番号：1234 → 1235）'))
    let dialog = await screen.findByRole('dialog')
    expect(text(dialog)).toContain('第2版')
    expect(text(dialog)).toContain('1234')
    expect(text(dialog)).toContain('1235')
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await screen.findByText(/確かめを記録しました（/)
    // 送るのは押した行の版の versionId（今の版の第3版ではない。13.8）。
    expect(writes(calls).map((c) => c.url)).toEqual(['/api/patients/p-1/insurances/i-1/versions/i-1-v2/review-acknowledgement'])
    expect(store['p-1'][0].versions[1].reviewAcknowledgement).not.toBeNull()
    expect(store['p-1'][0].versions[2].reviewAcknowledgement).toBeNull()
    // 押した版の行だけが消え、第3版の行は残る。
    await waitFor(() => expect(text(s)).not.toContain('レセコンとの確かめ待ち：第2版の訂正（番号'))
    expect(text(s)).toContain('レセコンとの確かめ待ち：第3版の訂正')
    await waitFor(() => expect(text(screen.getByRole('main'))).toContain('保険の訂正・取消があります（3件）'))

    // 2. 取り消した件の、取消の前の第2版の訂正の行から記録する。
    fireEvent.click(ackButtonFor(s, '第2版の訂正（記号：カクウ３ → カクウ４）'))
    dialog = await screen.findByRole('dialog')
    expect(text(dialog)).toContain('第2版')
    expect(text(dialog)).toContain('カクウ４')
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(2))
    expect(writes(calls)[1].url).toBe('/api/patients/p-1/insurances/i-3/versions/i-3-v2/review-acknowledgement')
    expect(store['p-1'][1].versions[2].reviewAcknowledgement).toBeNull()
    // 取消の版はまだ確かめ待ちなので、「取り消した保険」の件と「取消」の行は残る。
    await waitFor(() => expect(text(s)).toContain('取り消した保険（レセコンとの確かめ待ち 1件）'))
    expect(text(s)).toContain('レセコンとの確かめ待ち：取消')
    expect(text(s)).not.toContain('第2版の訂正（記号')
    expect(within(s).getAllByRole('button', { name: '食い違いを確かめたと記録する' })).toHaveLength(2)
  })

  it('Issue90_REQ208_5_UI67_別の職員が先に確かめていたら200でその職員の名前で知らせる', async () => {
    const store = { 'p-1': [insurance('i-1', 'medical', medical({ insuredNumber: '1234' }), [{ kind: 'updated', fields: { insuredNumber: '1235' } }])] }
    fakeServer([haruko], store)
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    fireEvent.click(within(s).getByRole('button', { name: '食い違いを確かめたと記録する' }))
    const dialog = await screen.findByRole('dialog')
    // 開いている間に、別の職員が同じ版の確かめを記録した。
    store['p-1'][0].versions[1].reviewAcknowledgement = { acknowledgedAt: '2026-12-15T01:08:00Z', acknowledgedBy: otherStaff }
    fireEvent.click(within(dialog).getByRole('button', { name: '記録する' }))
    await screen.findByText(/この訂正は、架空 事務一が先に確かめを記録しています/)
  })
})

// ---------------------------------------------------------------------------------------------------------------
describe('#90 職種ごとの表示（13.4・13.11。REQ-701）', () => {
  it('Issue90_REQ701_医師は件と確かめ待ちを見られるが記録・直す・取消・資格確認・確かめ終わりの操作は出ない', async () => {
    fakeServer([haruko], { 'p-1': [insurance('i-1', 'medical', medical({ insuredNumber: '1234' }), [{ kind: 'updated', fields: { insuredNumber: '1235' } }])] })
    renderTab(physician)
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    expect(text(s)).toContain('保険者番号 000001')
    expect(text(s)).toContain('レセコンとの確かめ待ち：第2版の訂正')
    for (const name of ['主保険を記録する', '公費を記録する', '資格確認を記録する', '直す', '取り消す', '食い違いを確かめたと記録する']) {
      expect(within(s).queryByRole('button', { name })).toBeNull()
    }
  })

  it('Issue90_REQ701_保険を読めない職種には「この職種では表示しない」とだけ出し保険の読む口を呼ばない', async () => {
    // 照らす値は、この場面のほかの値（患者ID 0000101・郵便番号 1000001・電話番号・日付・住所）と部分一致で重ならないものにする
    // （'000001' は郵便番号 '1000001' に含まれ、実装に関係なく落ちていた。PR #879 のコードレビューの M1）。
    const store = { 'p-1': [insurance('i-1', 'medical', medical({ insurerNumber: '06135797', insuredSymbol: 'カクウ７', insuredNumber: '8642' }), [{ kind: 'updated', fields: { insuredNumber: '8643' } }])] }
    const leaked = ['06135797', 'カクウ７', '8642', '8643']
    // 照らす値が、場面に実際に登録した保険の値であることを確かめる（値を替えたときに黙って弱くならないように）。
    const registered = store['p-1'][0].versions.flatMap((v) => fieldKeys.map((k) => v[k]))
    for (const value of leaked) expect(registered).toContain(value)
    const calls = fakeServer([haruko], store)
    renderTab(dietitian)
    await openByNumber('101', /基本情報：試験　春子/)
    await waitFor(() => expect(text(screen.getByRole('main'))).toContain('保険・資格確認：この職種では表示しない'))
    await flush()
    expect(calls.filter((c) => c.url.includes('/insurances'))).toHaveLength(0)
    const main = text(screen.getByRole('main'))
    for (const value of leaked) expect(main).not.toContain(value)
    expect(main).not.toContain('保険者番号')
    expect(main).not.toContain('保険の訂正・取消があります')
  })
})

// ---------------------------------------------------------------------------------------------------------------
describe('#90 記録する・資格確認を記録する（13.5。REQ-207 の1・3、HZ-013）', () => {
  it('Issue90_REQ207_1_HZ013_主保険の記録は開いた患者のパスと本文で送り種類は押したボタンで決まり見出しに患者の氏名と患者IDを出す', async () => {
    const calls = fakeServer([haruko], { 'p-1': [] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await openMedicalInput(document.body)

    expect(within(s).getByRole('heading', { name: /主保険を記録する：試験　春子（患者ID 0000101）/ })).toBeTruthy()
    // 種類は段の中で選び直させない。開いている間は同じ種類の記録のボタンを押せない（段を2つ開かない）。
    expect(within(s).queryByRole('radio', { name: '公費' })).toBeNull()
    expect((within(s).getByRole('button', { name: /主保険を記録する/ }) as HTMLButtonElement).disabled).toBe(true)
    choose(s, /^本人・家族/, '家族')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))

    await within(s).findByText(/記録しました（/)
    const posts = writes(calls)
    expect(posts).toHaveLength(1)
    expect(posts[0].url).toBe('/api/patients/p-1/insurances')
    expect(posts[0].body).toMatchObject({ patientId: 'p-1', kind: 'medical', insurerNumber: '06000003', insuredSymbol: 'カクウ２', insuredNumber: '0042', insuredBranch: '01', insuredRelationship: 'dependent' })
    expect(typeof posts[0].body?.requestId).toBe('string')
    // 記録の後は読み直して、足した件を出す。
    await waitFor(() => expect(text(s)).toContain('保険者番号 06000003・記号 カクウ２・番号 0042・枝番 01・家族'))
  })

  it('Issue90_REQ207_1_本人・家族は初めどちらも選ばず選ぶまで送らない（家族の証を本人で記録しない）', async () => {
    const calls = fakeServer([haruko], { 'p-1': [] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await openMedicalInput(document.body)
    const radios = within(s).queryAllByRole('radio', { name: /^(本人|家族)$/ }) as HTMLInputElement[]
    for (const r of radios) expect(r.checked).toBe(false)
    const select = within(s).queryByLabelText(/^本人・家族/) as HTMLSelectElement | null
    if (radios.length === 0 && select !== null) expect(['本人', '家族']).not.toContain(select.selectedOptions[0]?.textContent ?? '')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))
    await flush()
    expect(writes(calls)).toHaveLength(0)
  })

  it('Issue90_REQ207_1_必須の空・桁数・開始日より前の終了日は送らず欄の下に直し方を出す', async () => {
    const calls = fakeServer([haruko], { 'p-1': [] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await openMedicalInput(document.body)
    choose(s, /^本人・家族/, '本人')
    type(s, /^保険者番号/, '0600000')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))
    await within(s).findByText('保険者番号は6桁か8桁の数字で入れてください（例：06000003）。')
    type(s, /^保険者番号/, '06000003')
    type(s, /^開始日/, '2026/12/01')
    type(s, /^終了日/, '2026/11/30')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))
    await flush()
    expect(writes(calls)).toHaveLength(0)
  })

  it('Issue90_REQ207_3_あわせて資格確認は初めは外しチェックしたら方法を選ぶまで押せず記録の後に返った件へ開いた患者で送る', async () => {
    const calls = fakeServer([haruko], { 'p-1': [] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await openMedicalInput(document.body)
    choose(s, /^本人・家族/, '本人')
    const both = within(s).getByRole('checkbox', { name: /あわせて資格確認を記録する/ }) as HTMLInputElement
    expect(both.checked).toBe(false)
    fireEvent.click(both)
    expect((within(s).getByRole('button', { name: '記録する' }) as HTMLButtonElement).disabled).toBe(true)
    expect(text(s)).toContain('方法を選ぶと［記録する］を押せます。')
    choose(s, /^方法/, '資格確認書の提示')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))

    await waitFor(() => expect(writes(calls)).toHaveLength(2))
    const [record, verify] = writes(calls)
    expect(record.url).toBe('/api/patients/p-1/insurances')
    expect(verify.url).toBe('/api/patients/p-1/insurances/new-1/verifications')
    expect(verify.body).toMatchObject({ patientId: 'p-1', method: 'qualification_certificate' })
    expect(typeof verify.body?.verifiedOn).toBe('string')
    expect(verify.body?.requestId).not.toBe(record.body?.requestId)
  })

  it('Issue90_REQ207_3_資格確認だけが失敗したら記録はできていると知らせ記録を送り直さない', async () => {
    const calls = fakeServer([haruko], { 'p-1': [] }, {
      intercept: (_m, url) => (url.endsWith('/verifications') ? problem(500, 'internal-error') : undefined),
    })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await openMedicalInput(document.body)
    choose(s, /^本人・家族/, '本人')
    fireEvent.click(within(s).getByRole('checkbox', { name: /あわせて資格確認を記録する/ }))
    choose(s, /^方法/, '電子資格確認')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))

    await screen.findByText(/保険を記録しました（.*）。資格確認は記録できませんでした。/)
    await flush()
    expect(writes(calls).filter((c) => c.url === '/api/patients/p-1/insurances')).toHaveLength(1)
  })

  it('Issue90_REQ207_3_資格確認を記録するは件ごとにその件のIDと開いた患者で送り今日より後の日は送らない', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-12-15T01:00:00Z'))
    const calls = fakeServer([haruko], { 'p-1': [insurance('i-1', 'medical', medical()), insurance('i-2', 'public_expense', publicExpense())] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    // 公費の件（2つ目）の［資格確認を記録する］。
    fireEvent.click(within(s).getAllByRole('button', { name: '資格確認を記録する' })[1])
    type(s, /^確かめた日/, '2026/12/16')
    choose(s, /^方法/, '受給者証の提示')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))
    await within(s).findByText('確かめた日は今日より前の日で入れてください。')
    expect(writes(calls)).toHaveLength(0)

    type(s, /^確かめた日/, '2026/12/15')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    expect(writes(calls)[0].url).toBe('/api/patients/p-1/insurances/i-2/verifications')
    expect(writes(calls)[0].body).toMatchObject({ patientId: 'p-1', verifiedOn: '2026-12-15', method: 'recipient_certificate' })
  })
})

// ---------------------------------------------------------------------------------------------------------------
describe('#90 直す・取り消す（13.7・13.8。REQ-207 の5）', () => {
  it('Issue90_REQ207_5_直すは今の版の値を入れて開き何も変えないと押せず変えると K-I2 に前後と「変更」を出して今の版を expectedVersionId で送る', async () => {
    const calls = fakeServer([haruko], { 'p-1': [insurance('i-1', 'medical', medical({ insuredNumber: '1234' }))] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    fireEvent.click(within(s).getByRole('button', { name: '直す' }))
    expect(within(s).getByRole('heading', { name: /主保険を直す：試験　春子（患者ID 0000101）/ })).toBeTruthy()
    expect(input(s, /^番号/).value).toBe('1234')
    expect(text(s)).toContain('種類は変えられません。')
    const confirm = within(s).getByRole('button', { name: '訂正を確かめる' }) as HTMLButtonElement
    expect(confirm.disabled).toBe(true)
    expect(text(s)).toContain('変えた項目がありません。')

    type(s, /^番号/, '1235')
    type(s, /^理由/, '番号の打ち間違い')
    fireEvent.click(within(s).getByRole('button', { name: '訂正を確かめる' }))
    const dialog = await screen.findByRole('dialog')
    expect(text(dialog)).toContain('試験　春子')
    expect(text(dialog)).toContain('0000101')
    expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'やめる' }))
    expect(text(within(dialog).getByRole('row', { name: /^番号/ }))).toContain('変更')
    expect(text(within(dialog).getByRole('row', { name: /^保険者番号/ }))).not.toContain('変更')
    fireEvent.click(within(dialog).getByRole('button', { name: '訂正する' }))

    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    const [w] = writes(calls)
    expect(w.url).toBe('/api/patients/p-1/insurances/i-1/versions')
    expect(w.body).toMatchObject({ patientId: 'p-1', expectedVersionId: 'i-1-v1', insurerNumber: '000001', insuredNumber: '1235', reason: '番号の打ち間違い' })
    // 全項目を送り（部分の更新にしない）、種類は送らない（5.3節）。
    for (const k of ['insuredSymbol', 'insuredBranch', 'insuredRelationship', 'validFrom', 'validTo']) expect(w.body).toHaveProperty(k)
    expect(w.body).not.toHaveProperty('kind')
    await waitFor(() => expect(text(s)).toContain('訂正あり（第2版）'))
  })

  it('Issue90_REQ207_5_取り消すは理由が空だと押せず件の全体を出して開いた患者と今の版で送る', async () => {
    const calls = fakeServer([haruko], { 'p-1': [insurance('i-1', 'medical', medical())] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    fireEvent.click(within(s).getByRole('button', { name: '取り消す' }))
    const dialog = await screen.findByRole('dialog')
    expect(text(dialog)).toContain('試験　春子')
    expect(text(dialog)).toContain('0000101')
    expect(text(dialog)).toContain('保険者番号 000001・記号 カクウ１・番号 1235・枝番 00・本人')
    expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'やめる' }))
    const go = within(dialog).getByRole('button', { name: '取り消す' }) as HTMLButtonElement
    expect(go.disabled).toBe(true)
    expect(text(dialog)).toContain('理由を入れると［取り消す］を押せます。')
    fireEvent.change(within(dialog).getByLabelText(/^理由/), { target: { value: '別の患者の保険を記録した' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取り消す' }))

    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    expect(writes(calls)[0].url).toBe('/api/patients/p-1/insurances/i-1/retraction')
    expect(writes(calls)[0].body).toEqual({ patientId: 'p-1', expectedVersionId: 'i-1-v1', reason: '別の患者の保険を記録した' })
    // 取り消した件は有効な一覧から消え、確かめ待ちの「取り消した保険」に出る（13.4）。
    await waitFor(() => expect(text(s)).toContain('取り消した保険（レセコンとの確かめ待ち 1件）'))
    expect(text(s)).toContain('主保険の記録はありません。')
  })
})

// ---------------------------------------------------------------------------------------------------------------
describe('#90 409・失敗の流れ（13.10。二重に送った・途中で止まった・同時に直された）', () => {
  it('Issue90_HZ144_version-conflictの後はK-I2の前と expectedVersionId を新しい今の版にし別の職員が入れた終了日を「変更」と出して黙って戻さない', async () => {
    const store = { 'p-1': [insurance('i-1', 'medical', medical({ insuredNumber: '1234' }))] }
    const calls = fakeServer([haruko], store)
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    fireEvent.click(within(s).getByRole('button', { name: '直す' }))
    type(s, /^番号/, '1235')
    // 段を開いている間に、別の職員が同じ件に終了日だけを入れて訂正した（第2版）。
    store['p-1'][0].versions.push({ ...current(store['p-1'][0]), versionId: 'i-1-v2', version: 2, changeKind: 'updated', validTo: '2026-12-31', reason: '資格喪失', recordedAt: '2026-12-15T01:04:00Z', recordedBy: otherStaff })
    fireEvent.click(within(s).getByRole('button', { name: '訂正を確かめる' }))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '訂正する' }))

    await screen.findByText(/別の職員（架空 事務一）が先にこの保険を変更しました/)
    expect(screen.queryByRole('dialog')).toBeNull()
    // 入力は残る（自動で送り直さない）。
    expect(input(s, /^番号/).value).toBe('1235')
    expect(writes(calls)).toHaveLength(1)
    // 「別の職員の訂正」は、他の職員が変えた終了日の欄にだけ出し、自分が直した番号の欄には出さない。
    await waitFor(() => expect(text(s)).toContain('別の職員の訂正：2026/12/31（あなたの入力：空）'))
    expect(text(s).split('別の職員の訂正').length - 1).toBe(1)

    fireEvent.click(within(s).getByRole('button', { name: '訂正を確かめる' }))
    const dialog = await screen.findByRole('dialog')
    expect(text(dialog)).toContain('第2版')
    expect(text(within(dialog).getByRole('row', { name: /^終了日/ }))).toContain('変更')
    expect(text(within(dialog).getByRole('row', { name: /^終了日/ }))).toContain('2026/12/31')
    fireEvent.click(within(dialog).getByRole('button', { name: '訂正する' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(2))
    expect(writes(calls)[1].body).toMatchObject({ patientId: 'p-1', expectedVersionId: 'i-1-v2' })
  })

  it('Issue90_二重送信_結果が分からない503の後は入力を変えられず［記録されたか確かめる］で同じrequestIdと同じ中身を送り保険は1件だけ', async () => {
    const store: Record<string, Ins[]> = { 'p-1': [] }
    const calls = fakeServer([haruko], store)
    // 1回目は、偽のサーバーが書いた後で応答を 503 にする（コミットの結果が分からない形）。
    const inner = globalThis.fetch
    let first = true
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      const res = await inner(input, init)
      if (first && String(input) === '/api/patients/p-1/insurances' && init?.method === 'POST') {
        first = false
        return problem(503, 'commit-outcome-unknown')
      }
      return res
    })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await openMedicalInput(document.body)
    choose(s, /^本人・家族/, '本人')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))

    await screen.findByText(/記録できたかどうか確かめられませんでした。/)
    expect(input(s, /^番号/).readOnly || input(s, /^番号/).disabled).toBe(true)
    fireEvent.click(screen.getByRole('button', { name: '記録されたか確かめる' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(2))
    const [a, b] = writes(calls)
    expect(b.url).toBe(a.url)
    expect(b.body).toEqual(a.body)
    await flush()
    expect(store['p-1']).toHaveLength(1)
  })

  /** 1回目の POST だけ、偽のサーバーが書いた後で応答を 503 にする（コミットの結果が分からない形）。 */
  function failFirstWriteAfterCommit(url: string) {
    const inner = globalThis.fetch
    let first = true
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      const res = await inner(input, init)
      if (first && String(input) === url && init?.method === 'POST') {
        first = false
        return problem(503, 'commit-outcome-unknown')
      }
      return res
    })
  }

  it('Issue90_二重送信_直すで結果が分からない503の後は同じexpectedVersionIdと同じ中身を送り直し版は1つだけ増える', async () => {
    const store: Record<string, Ins[]> = { 'p-1': [insurance('i-1', 'medical', medical({ insuredNumber: '1234' }))] }
    const calls = fakeServer([haruko], store)
    failFirstWriteAfterCommit('/api/patients/p-1/insurances/i-1/versions')
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    fireEvent.click(within(s).getByRole('button', { name: '直す' }))
    type(s, /^番号/, '1235')
    type(s, /^理由/, '番号の打ち間違い')
    fireEvent.click(within(s).getByRole('button', { name: '訂正を確かめる' }))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '訂正する' }))

    await screen.findByText(/記録できたかどうか確かめられませんでした。/)
    expect(input(s, /^番号/).readOnly || input(s, /^番号/).disabled).toBe(true)
    fireEvent.click(screen.getByRole('button', { name: '記録されたか確かめる' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(2))
    const [a, b] = writes(calls)
    expect(b.url).toBe(a.url)
    // 送り直しも、入力の基にした第1版を expectedVersionId にする（読み直した第2版に替えない。13.10 の 503 の行）。
    expect(b.body).toEqual(a.body)
    expect(b.body).toMatchObject({ patientId: 'p-1', expectedVersionId: 'i-1-v1', insuredNumber: '1235' })
    await flush()
    // 版は1つだけ増える（第2版）。確かめ待ちは1版だけ。
    expect(store['p-1'][0].versions).toHaveLength(2)
    await waitFor(() => expect(text(s)).toContain('訂正あり（第2版）'))
    expect(text(s)).not.toContain('第3版')
    expect(within(s).getAllByRole('button', { name: '食い違いを確かめたと記録する' })).toHaveLength(1)
    expect(screen.queryByText(/先にこの保険を変更しました|既に取り消されています/)).toBeNull()
  })

  it('Issue90_二重送信_取り消すで結果が分からない503の後は同じexpectedVersionIdと同じ中身を送り直し取消の版は1つだけ', async () => {
    const store: Record<string, Ins[]> = { 'p-1': [insurance('i-1', 'medical', medical())] }
    const calls = fakeServer([haruko], store)
    failFirstWriteAfterCommit('/api/patients/p-1/insurances/i-1/retraction')
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    fireEvent.click(within(s).getByRole('button', { name: '取り消す' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText(/^理由/), { target: { value: '別の患者の保険を記録した' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取り消す' }))

    await screen.findByText(/記録できたかどうか確かめられませんでした。/)
    fireEvent.click(screen.getByRole('button', { name: '記録されたか確かめる' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(2))
    const [a, b] = writes(calls)
    expect(b.url).toBe(a.url)
    expect(b.body).toEqual(a.body)
    expect(b.body).toEqual({ patientId: 'p-1', expectedVersionId: 'i-1-v1', reason: '別の患者の保険を記録した' })
    await flush()
    // 取消の版は1つだけ（第2版）。取り消せたことが分かる（「既に取り消されています」や version-conflict の文にしない）。
    expect(store['p-1'][0].versions).toHaveLength(2)
    expect(current(store['p-1'][0]).changeKind).toBe('retracted')
    await waitFor(() => expect(text(s)).toContain('取り消した保険（レセコンとの確かめ待ち 1件）'))
    expect(text(s)).toContain('主保険の記録はありません。')
    expect(screen.queryByText(/先にこの保険を変更しました|既に取り消されています/)).toBeNull()
  })

  it('Issue90_REQ207_3_insurance-retractedの後は資格確認から送っても文を出し節Iを読み直して取り消された件を有効な一覧から外し送り直さない', async () => {
    const store: Record<string, Ins[]> = { 'p-1': [insurance('i-1', 'medical', medical()), insurance('i-2', 'public_expense', publicExpense())] }
    const calls = fakeServer([haruko], store)
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    const readsBefore = insuranceReads(calls, 'p-1').length
    // 開いている間に、別の職員が主保険の件を取り消した（確かめ待ち）。
    store['p-1'][0].versions.push({ ...current(store['p-1'][0]), versionId: 'i-1-v2', version: 2, changeKind: 'retracted', status: 'retracted', reason: '別の患者の保険を記録した', recordedAt: '2026-12-15T01:04:00Z', recordedBy: otherStaff, reviewAcknowledgement: null })

    fireEvent.click(within(s).getAllByRole('button', { name: '資格確認を記録する' })[0])
    choose(s, /^方法/, '電子資格確認')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))

    await screen.findByText('この保険は既に取り消されています。記録していません。')
    // 読み直し、取り消された件は有効な一覧から外れて「取り消した保険」に出る。「本日：期間内」の有効な保険として残さない。
    await waitFor(() => expect(insuranceReads(calls, 'p-1').length).toBeGreaterThan(readsBefore))
    await waitFor(() => expect(text(s)).toContain('主保険の記録はありません。'))
    expect(text(s)).toContain('取り消した保険（レセコンとの確かめ待ち 1件）')
    expect(within(s).getAllByRole('button', { name: '資格確認を記録する' })).toHaveLength(1)
    expect(within(s).getAllByRole('button', { name: '直す' })).toHaveLength(1)
    // 自動で送り直さない。資格確認の行は足されない。
    await flush()
    expect(writes(calls)).toHaveLength(1)
    expect(store['p-1'][0].verifications).toHaveLength(0)
    expect(store['p-1'][1].verifications).toHaveLength(0)
  })

  it('Issue90_REQ207_5_insurance-retractedの後は直すから送っても文を出しダイアログを閉じて節Iを読み直し取り消された件を有効な一覧から外し送り直さない', async () => {
    const store: Record<string, Ins[]> = { 'p-1': [insurance('i-1', 'medical', medical({ insuredNumber: '1234' })), insurance('i-2', 'public_expense', publicExpense())] }
    const calls = fakeServer([haruko], store)
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await loadedSectionI()
    const readsBefore = insuranceReads(calls, 'p-1').length
    fireEvent.click(within(s).getAllByRole('button', { name: '直す' })[0])
    type(s, /^番号/, '1235')
    // 段を開いている間に、別の職員がこの件を取り消した。
    store['p-1'][0].versions.push({ ...current(store['p-1'][0]), versionId: 'i-1-v2', version: 2, changeKind: 'retracted', status: 'retracted', reason: '別の患者の保険を記録した', recordedAt: '2026-12-15T01:04:00Z', recordedBy: otherStaff, reviewAcknowledgement: null })
    fireEvent.click(within(s).getByRole('button', { name: '訂正を確かめる' }))
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '訂正する' }))

    await screen.findByText('この保険は既に取り消されています。記録していません。')
    expect(screen.queryByRole('dialog')).toBeNull()
    await waitFor(() => expect(insuranceReads(calls, 'p-1').length).toBeGreaterThan(readsBefore))
    await waitFor(() => expect(text(s)).toContain('主保険の記録はありません。'))
    expect(text(s)).toContain('取り消した保険（レセコンとの確かめ待ち 1件）')
    expect(within(s).getAllByRole('button', { name: '直す' })).toHaveLength(1)
    await flush()
    expect(writes(calls)).toHaveLength(1)
    // 取り消された件に訂正の版は足されない。
    expect(store['p-1'][0].versions).toHaveLength(2)
  })

  it('Issue90_二重送信_request-id-reusedでは新しいrequestIdで送り直す操作を置かず入力を捨てるだけを置く', async () => {
    const calls = fakeServer([haruko], { 'p-1': [] }, { intercept: (_m, url) => (url === '/api/patients/p-1/insurances' ? problem(409, 'request-id-reused') : undefined) })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await openMedicalInput(document.body)
    choose(s, /^本人・家族/, '本人')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))

    await screen.findByText(/この入力の画面から、既に保険が記録されています。/)
    expect(within(s).getByRole('button', { name: '入力を捨てる' })).toBeTruthy()
    const again = within(s).queryByRole('button', { name: '記録する' }) as HTMLButtonElement | null
    if (again !== null) {
      expect(again.disabled).toBe(true)
    }
    expect(within(s).queryByRole('button', { name: '記録されたか確かめる' })).toBeNull()
    await flush()
    expect(writes(calls)).toHaveLength(1)
  })

  it('Issue90_REQ207_1_同じ番号の主保険があればinsurance-duplicateの文を出し入力を残して新しい件を足させない', async () => {
    const store = { 'p-1': [insurance('i-1', 'medical', medical({ insurerNumber: '06000003', insuredSymbol: 'カクウ２', insuredNumber: '0042', insuredBranch: '01' }))] }
    const calls = fakeServer([haruko], store)
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await openMedicalInput(document.body)
    choose(s, /^本人・家族/, '本人')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))

    await screen.findByText(/同じ番号の主保険が既に記録されています/)
    expect(input(s, /^番号/).value).toBe('0042')
    expect(writes(calls)).toHaveLength(1)
    expect(store['p-1']).toHaveLength(1)
  })
})

// ---------------------------------------------------------------------------------------------------------------
describe('#90 どの患者のどの件への操作か（13.6。HZ-013・HZ-006・HZ-007、UI-3-7・UI-3-8）', () => {
  it('Issue90_HZ013_2つのタブで古いタブから書くと表示中の患者にだけ入り別の患者は変わらない', async () => {
    const store: Record<string, Ins[]> = {
      'p-1': [insurance('i-1', 'medical', medical({ insuredNumber: '1234' })), insurance('i-2', 'public_expense', publicExpense())],
      'p-2': [insurance('i-9', 'medical', medical({ insurerNumber: '06000003', insuredNumber: '0099' }))],
    }
    const before = JSON.stringify(store['p-2'])
    const calls = fakeServer([haruko, natsuko], store)
    const tab1 = renderTab()
    const tab2 = renderTab()
    await openByNumber('101', /基本情報：試験　春子/, tab1.container)
    await openByNumber('12357', /基本情報：試験　夏子/, tab2.container)
    const s1 = await loadedSectionI(tab1.container)
    await loadedSectionI(tab2.container)

    // 1. 記録（公費）：入力の段の見出しは P1。
    fireEvent.click(within(s1).getByRole('button', { name: '公費を記録する' }))
    expect(within(s1).getByRole('heading', { name: /公費を記録する：試験　春子（患者ID 0000101）/ })).toBeTruthy()
    type(s1, /^公費負担者番号/, '54000012')
    fireEvent.click(within(s1).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(1))
    await within(s1).findByText(/記録しました（/)

    // 2. 資格確認（主保険の件）。
    fireEvent.click(within(s1).getAllByRole('button', { name: '資格確認を記録する' })[0])
    choose(s1, /^方法/, '電子資格確認')
    fireEvent.click(within(s1).getByRole('button', { name: '記録する' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(2))

    // 3. 直す（主保険）：ダイアログの見出しも P1。
    fireEvent.click(within(s1).getAllByRole('button', { name: '直す' })[0])
    expect(within(s1).getByRole('heading', { name: /主保険を直す：試験　春子（患者ID 0000101）/ })).toBeTruthy()
    type(s1, /^番号/, '1235')
    fireEvent.click(within(s1).getByRole('button', { name: '訂正を確かめる' }))
    let dialog = await screen.findByRole('dialog')
    expect(text(dialog)).toContain('試験　春子')
    expect(text(dialog)).not.toContain('試験　夏子')
    fireEvent.click(within(dialog).getByRole('button', { name: '訂正する' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(3))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

    // 4. 取り消す（公費の元の件）。
    await waitFor(() => expect(within(s1).getAllByRole('button', { name: '取り消す' }).length).toBeGreaterThan(1))
    fireEvent.click(within(s1).getAllByRole('button', { name: '取り消す' })[1])
    dialog = await screen.findByRole('dialog')
    expect(text(dialog)).toContain('0000101')
    expect(text(dialog)).not.toContain('0012357')
    fireEvent.change(within(dialog).getByLabelText(/^理由/), { target: { value: '同じ保険を二重に記録した' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取り消す' }))
    await waitFor(() => expect(writes(calls)).toHaveLength(4))

    for (const w of writes(calls)) {
      expect(w.url.startsWith('/api/patients/p-1/insurances')).toBe(true)
      expect(w.body?.patientId).toBe('p-1')
    }
    // P2 の保険（件・版・確かめの行）は1件も変わらない。
    expect(JSON.stringify(store['p-2'])).toBe(before)
    expect(store['p-1'].flatMap((i) => i.versions)).toHaveLength(5)
  })

  it('Issue90_HZ013_本文の患者がずれると409の文が出て入力が読むだけで残る（画面の側。偽のサーバーに本文を書き換えて送る）', async () => {
    const store: Record<string, Ins[]> = { 'p-1': [], 'p-2': [] }
    const calls = fakeServer([haruko, natsuko], store, { rewriteBody: (_url, body) => ({ ...body, patientId: 'p-2' }) })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await openMedicalInput(document.body)
    choose(s, /^本人・家族/, '本人')
    fireEvent.click(within(s).getByRole('button', { name: '記録する' }))

    await screen.findByText('この画面は、開いている患者と合いません。記録していません。患者を開き直してください。')
    expect(input(s, /^番号/).value).toBe('0042')
    expect(input(s, /^番号/).readOnly || input(s, /^番号/).disabled).toBe(true)
    // 患者を推し量って送り直す操作は置かない。
    expect(within(s).queryByRole('button', { name: /送り直す|記録されたか確かめる/ })).toBeNull()
    await flush()
    expect(writes(calls)).toHaveLength(1)
    expect(store['p-1']).toHaveLength(0)
    expect(store['p-2']).toHaveLength(0)
  })

  it('Issue90_HZ007_前の患者の保険の読みが別の患者を開いた後に届いても節Iに出さない', async () => {
    let releaseP1: (r: Response) => void = () => undefined
    let p1Started = false
    const store: Record<string, Ins[]> = {
      'p-1': [insurance('i-1', 'medical', medical({ insurerNumber: '06000003', insuredNumber: '1111' }))],
      'p-2': [insurance('i-9', 'medical', medical({ insurerNumber: '06000011', insuredNumber: '2222' }))],
    }
    fakeServer([haruko, natsuko], store, {
      holdRead: (patientId) => {
        if (patientId !== 'p-1') return undefined
        p1Started = true
        return new Promise<Response>((resolve) => (releaseP1 = resolve))
      },
    })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    await waitFor(() => expect(p1Started).toBe(true))
    // 読み込み中は前の患者の保険も「記録なし」も出さない（13.11）。
    expect(text(await sectionI())).toContain('保険を読み込んでいます…')
    await openByNumber('12357', /基本情報：試験　夏子/)
    const s = await loadedSectionI()
    expect(text(s)).toContain('番号 2222')

    await act(async () => releaseP1(json({ patientId: 'p-1', insurances: [{ insuranceId: 'i-1', kind: 'medical', currentVersion: { ...current(store['p-1'][0]) }, lastVerification: null, history: { versions: [], verifications: [] } }] })))
    await flush()
    expect(text(await sectionI())).toContain('番号 2222')
    expect(text(screen.getByRole('main'))).not.toContain('番号 1111')
    expect(text(screen.getByRole('main'))).not.toContain('06000003')
  })

  it('Issue90_HZ006_読みの応答の患者が要求の患者と違えば捨てて「保険を読み込めませんでした」にする', async () => {
    const other = { 'p-2': [insurance('i-9', 'medical', medical({ insurerNumber: '06000011', insuredNumber: '2222' }))] }
    fakeServer([haruko, natsuko], { 'p-1': [], ...other }, {
      holdRead: (patientId) =>
        patientId === 'p-1'
          ? json({ patientId: 'p-2', insurances: [{ insuranceId: 'i-9', kind: 'medical', currentVersion: current(other['p-2'][0]), lastVerification: null, history: { versions: [], verifications: [] } }] })
          : undefined,
    })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    const s = await sectionI()
    await waitFor(() => expect(text(s)).toContain('保険を読み込めませんでした'))
    expect(text(s)).not.toContain('2222')
    expect(text(s)).not.toContain('06000011')
  })

  it('Issue90_UI38_入力の段に入力があるまま別の患者を開こうとしたら知らせ切り替えたら入力を捨てて新しい患者に引き継がない', async () => {
    const calls = fakeServer([haruko, natsuko], { 'p-1': [], 'p-2': [] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    await openMedicalInput(document.body)

    fireEvent.click(navButton(/患者を探す/))
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '12357' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012357/ }), { key: 'Enter' })
    const dialog = await screen.findByRole('dialog')
    expect(text(dialog)).toContain('保存していない入力があります')
    fireEvent.click(within(dialog).getByRole('button', { name: '入力を捨てて移る' }))
    await screen.findByRole('heading', { name: /基本情報：試験　夏子/ })

    const s = await loadedSectionI()
    expect(within(s).queryByLabelText(/^保険者番号/)).toBeNull()
    fireEvent.click(within(s).getByRole('button', { name: '主保険を記録する' }))
    expect(input(s, /^保険者番号/).value).toBe('')
    expect(input(s, /^番号/).value).toBe('')
    expect(within(s).getByRole('heading', { name: /主保険を記録する：試験　夏子（患者ID 0012357）/ })).toBeTruthy()
    expect(writes(calls)).toHaveLength(0)
  })
})

// #1363（リスクA）の実装前の受入テスト。対象の表のほかの行と考え方は shell/leaveSite.acceptance.test.tsx。qa が書いた。
describe('#1363 受入条件1・2・HZ-110：保険の入力の段（同じ患者のまま別の画面へ移っても、タブが入力を持ち続ける）', () => {
  it('入力すると出て、画面の中の移動では止まらない別の画面へ移った後も出る（再読み込みでは消えるため）。戻ると入力が残っている。別の患者を開いて捨てた後は出ない', async () => {
    const calls = fakeServer([haruko, natsuko], { 'p-1': [], 'p-2': [] })
    renderTab()
    await openByNumber('101', /基本情報：試験　春子/)
    await loadedSectionI()
    await expectNoAsk('患者を開いただけ')
    await openMedicalInput(document.body)
    await expectAsks('保険の入力の段')

    fireEvent.click(navButton(/患者を探す/))
    expect(screen.queryByRole('dialog')).toBeNull()
    await screen.findByLabelText('患者ID')
    await expectAsks('保険の入力を残したまま、患者を探すへ移った後')
    fireEvent.click(navButton(/基本情報/))
    expect(input(await loadedSectionI(), /^保険者番号/).value).toBe('06000003')
    await expectAsks('基本情報へ戻った後')

    fireEvent.click(navButton(/患者を探す/))
    fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '12357' } })
    fireEvent.click(screen.getByRole('button', { name: '探す' }))
    fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012357/ }), { key: 'Enter' })
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: '入力を捨てて移る' }))
    await screen.findByRole('heading', { name: /基本情報：試験　夏子/ })
    await expectNoAsk('捨てて別の患者を開いた後')
    expect(writes(calls)).toHaveLength(0)
  })
})

// ---------------------------------------------------------------------------------------------------------------
describe('#90 確かめ待ちの一覧（画面G）の保険の行（13.9。REQ-208 の5・HZ-014。PR #832 のコードレビューの推奨5）', () => {
  const identity = (r: Row) => ({ patientId: r.patientId, patientNumber: r.patientNumber, name: r.name, nameKana: r.nameKana, birthDate: r.birthDate, age: 56, sex: r.sex, hasSameKana: false, hasActiveIdentityLink: false })
  const reviews = [
    { kind: 'demographics', patient: identity(natsuko), versionId: 'dv-2', changedFields: ['name'], recordedAt: '2026-12-15T00:40:00Z', recordedBy: me },
    { kind: 'insurance', patient: identity(haruko), insuranceId: 'i-1', versionId: 'i-1-v2', version: 2, changeKind: 'updated', changedFields: ['insuredNumber', 'validTo'], recordedAt: '2026-12-15T00:50:00Z', recordedBy: me },
    { kind: 'insurance', patient: identity(haruko), insuranceId: 'i-3', versionId: 'i-3-v2', version: 2, changeKind: 'retracted', changedFields: [], recordedAt: '2026-12-15T00:55:00Z', recordedBy: otherStaff },
    { kind: 'future_kind', patient: identity(natsuko), versionId: 'x-1', changedFields: [], recordedAt: '2026-12-15T00:58:00Z', recordedBy: me },
  ]

  async function openReviews() {
    fireEvent.click(navButton(/訂正の確かめ待ち/))
    return screen.findByRole('table')
  }

  const rowOf = (table: HTMLElement, versionTime: string) => {
    const row = within(table).getAllByRole('row').find((r) => text(r).includes(versionTime))
    if (row === undefined) throw new Error(`行がない：${versionTime}`)
    return row
  }

  it('Issue90_REQ208_5_HZ014_画面Gは保険の行を対象の列と13.8の項目名で描き分け取消をラベルで出し番号を出さない', async () => {
    fakeServer([haruko, natsuko], { 'p-1': [], 'p-2': [] }, { reviews })
    renderTab()
    const table = await openReviews()

    expect(screen.getByRole('heading', { name: /訂正の確かめ待ち（4件）/ })).toBeTruthy()
    expect(within(table).getByRole('columnheader', { name: '対象' })).toBeTruthy()
    expect(within(table).getByRole('columnheader', { name: '氏名' })).toBeTruthy()
    const demographics = rowOf(table, '09:40')
    const updated = rowOf(table, '09:50')
    const retracted = rowOf(table, '09:55')
    const unknown = rowOf(table, '09:58')
    expect(text(demographics)).toContain('基本情報')
    expect(text(demographics)).toContain('（訂正後）')
    expect(text(updated)).toContain('保険')
    expect(text(updated)).not.toContain('基本情報')
    expect(text(updated)).not.toContain('（訂正後）')
    expect(text(updated)).toContain('番号・終了日')
    expect(text(retracted)).toContain('保険')
    expect(text(retracted)).toContain('取消')
    // 表にない kind の行は落とさず、対象に「不明な種類（符号）」と出す（件数と行の数を合わせる）。
    expect(text(unknown)).toContain('不明な種類（future_kind）')
    // 開くボタンは、行を選んで出る帯に置く（#820）
    fireEvent.click(unknown)
    const band = within(screen.getByRole('region', { name: '選んだ行の操作' }))
    expect(band.getByText(/不明な種類（future_kind）/)).toBeTruthy()
    expect(band.getByRole('button', { name: '患者を開く' })).toBeTruthy()
    expect(within(table).getAllByRole('row')).toHaveLength(5)
    // 一覧から直接確かめを記録する操作は置かない。
    expect(screen.queryByRole('button', { name: '食い違いを確かめたと記録する' })).toBeNull()
    expect(text(screen.getByRole('main'))).toContain('保険の番号は、患者を開くと見られます。')
  })

  it('Issue90_REQ208_5_HZ014_画面Gの保険の行から開くと開く理由の段を通り節Iのその版の確かめ待ちの行にフォーカスが来る', async () => {
    const store = {
      'p-1': [
        insurance('i-1', 'medical', medical({ insuredNumber: '1234' }), [
          { kind: 'updated', fields: { insuredNumber: '1235' } },
          { kind: 'updated', fields: { validTo: '2026-12-31' } },
        ]),
      ],
    }
    fakeServer([haruko], store, {
      reasonRequired: true,
      reviews: [{ kind: 'insurance', patient: identity(haruko), insuranceId: 'i-1', versionId: 'i-1-v3', version: 3, changeKind: 'updated', changedFields: ['validTo'], recordedAt: '2026-12-15T00:51:00Z', recordedBy: me }],
    })
    renderTab()
    const table = await openReviews()
    fireEvent.click(rowOf(table, '09:51'))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '患者を開く' }))
    const dialog = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    fireEvent.click(within(dialog).getByRole('radio', { name: 'その他' }))
    fireEvent.click(within(dialog).getByRole('button', { name: '開く' }))
    await screen.findByRole('heading', { name: /基本情報：試験　春子/ })
    await loadedSectionI()

    // 第2版と第3版の2行のうち、行の versionId（第3版）の行にフォーカスが来る。
    await waitFor(() => expect(document.activeElement?.textContent ?? '').toContain('第3版の訂正'))
    expect(document.activeElement?.textContent ?? '').not.toContain('第2版の訂正')
  })
})
