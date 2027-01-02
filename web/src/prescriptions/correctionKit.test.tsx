// #1071（処方の訂正・取消の画面、U-4。リスクA）の受入テストの部品（実装前）。テスト担当が実装より先に、実装者とは独立に書いた。
// 偽のサーバーは、処方の一覧・訂正・確定・破棄・取消・版の一覧（docs/specs/prescriptions.md 15.6・15.7）を、状態を持って決まりのとおりに答える。
// 応答の項目名と符号は、今の実装（PrescriptionsEndpoints.cs・PrescriptionsEndpoints.Corrections.cs）の応答から写した。
// 設計（docs/specs/prescriptions-ui.md 14.15）の頼みで足す項目（viewerStaffId、open-corrections の birthDate・hasSameKana、copiedFrom.correctionInProgress）も返す。
// 「今日」は 2026-12-23（水）10:45（Asia/Tokyo）に固定する。架空の患者・薬・職員だけを使う。
// このファイルの試験（偽のサーバー自身の確かめ）は、直接流すときだけ動く（labMatching/testkit.test.tsx と同じ形）。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

export type Json = Record<string, unknown>
export const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
export const problem = (status: number, type: string, extra: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
/** 応答が届かない（送ったかどうか分からない）。 */
export const lost = (): never => {
  throw new TypeError('Failed to fetch')
}

export const NOW = new Date('2026-12-23T01:45:00Z')
export const TODAY = '2026-12-23'
export const YESTERDAY = '2026-12-22'

export type Staff = { staffId: string; displayName: string }
export const doctor: Staff = { staffId: 'd-1', displayName: '架空 一郎' }
export const doctor2: Staff = { staffId: 'd-2', displayName: '架空 二郎' }

export type Who = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female'; hasSameKana: boolean }
/** 取り違えやすい組：同じ氏名・同じ読みで、患者ID と生年月日だけが違う2人（P1・P1'）。 */
export const p1: Who = { patientId: 'p-1', patientNumber: '101', name: '架空 春子', nameKana: 'カクウ ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: true }
export const p1b: Who = { ...p1, patientId: 'p-2', patientNumber: '102', birthDate: '1961-07-02', age: 65 }
export const numberOf = (w: Who) => w.patientNumber.padStart(7, '0')
export const birthOf = (w: Who) => `${w.birthDate.replaceAll('-', '/')}（満${w.age}歳）`

export type Line = Json & { lineNo: number; drugCode: string; drugName: string }
const usage = { releaseId: 'u-1', source: 'ZERO架空マスタ', version: '2026.12.1', code: 'ZU0102', name: '1日2回 朝夕食後', timings: ['morning', 'evening'], timesPerDay: 2, durationKind: 'days' }
export const line = (lineNo: number, drugCode: string, drugName: string, amount = '1', over: Json = {}): Line => ({
  lineNo,
  drugReleaseId: 'r-1',
  drugCode,
  drugName,
  drugSource: usage.source,
  drugVersion: usage.version,
  dose: { mode: 'uniform', amount, unit: 'tablet', per: 'once', substance: 'product' },
  unitLabel: '錠',
  usageReleaseId: usage.releaseId,
  usageCode: usage.code,
  usageName: usage.name,
  duration: { kind: 'days', value: '28' },
  note: '',
  availability: 'ok',
  total: null,
  totalRequired: false,
  totalUnits: [],
  ...over,
})
export const drugX = '架空血糖降下薬X錠 250'
export const drugY = '架空降圧薬Y錠 5'
export const drugZ = '架空脂質薬Z錠 10'
export const twoLines = () => [line(1, 'ZX0001', drugX), line(2, 'ZX0014', drugY)]

export type Ver = { versionId: string; versionNumber: number; finalizedAt: string; finalizedBy: Staff; correctionReason: string | null; dispensing: 'outside' | 'inside'; lines: Line[]; requestId: string }
export type Draft = { versionNumber: number; attemptNumber: number; revision: number; reason: string | null; dispensing: 'outside' | 'inside'; lines: Line[]; requestId: string; createdAt: string }
export type Cancellation = { cancelledVersionNumber: number; cancelledAt: string; cancelledBy: Staff; cause: 'mixup' | 'other'; reason: string; requestId: string }
export type Rx = { id: string; encounterId: string; author: Staff; versions: Ver[]; draft: Draft | null; attempts: number; cancellation: Cancellation | null; copiedFrom: string | null; printed: boolean; /** 作った要求（#1507）。画面の外で用意した処方にはない。 */ made?: { requestId: string; by: string } }
export type Status = 'accepted' | 'pre_examined' | 'in_examination' | 'examination_finished' | 'awaiting_billing' | 'settled' | 'cancelled'
/** acceptedAt は受け付けた時刻（UTC の HH:mm。00:55 は日本時間 09:55）。 */
export type Visit = { encounterId: string; who: Who; serviceDate: string; acceptedAt: string; status: Status; revert: Json | null; row: Json }

export const reason500 = '架空の理由：量の入れ間違い'

export const visit = (who: Who, over: Partial<Visit> = {}): Visit => {
  const status = over.status ?? 'in_examination'
  return {
    encounterId: `e-${who.patientId}`,
    who,
    serviceDate: TODAY,
    acceptedAt: '00:55',
    status,
    // 会計連携が始まっていない今日の「診察終了」は、「診察中」へ戻せる（reception-list-remaining.md 7.1）
    revert: status === 'examination_finished' && (over.serviceDate ?? TODAY) === TODAY ? { to: 'in_examination', operation: 'record.physician.write', blockedBy: null } : null,
    row: {},
    ...over,
  }
}

export const ver = (rxId: string, versionNumber: number, over: Partial<Ver> = {}): Ver => ({
  versionId: `${rxId}-v${versionNumber}`,
  versionNumber,
  finalizedAt: `2026-12-23T01:3${versionNumber}:00Z`, // 10:31, 10:32, …
  finalizedBy: doctor,
  correctionReason: versionNumber === 1 ? null : `架空の理由：第${versionNumber}版への訂正`,
  dispensing: 'outside',
  lines: twoLines(),
  requestId: `req-${rxId}-${versionNumber}`,
  ...over,
})
export const draft = (versionNumber: number, over: Partial<Draft> = {}): Draft => ({
  versionNumber,
  attemptNumber: 1,
  revision: 2,
  reason: versionNumber === 1 ? null : reason500,
  dispensing: 'outside',
  lines: twoLines(),
  requestId: `req-draft-${versionNumber}`,
  createdAt: '2026-12-23T01:41:00Z',
  ...over,
})
/** 確定した処方（既定は第1版だけ、架空 一郎、2剤）。 */
export const rx = (who: Who, id = `rx-${who.patientId}`, over: Partial<Rx> = {}): Rx => ({
  id,
  encounterId: `e-${who.patientId}`,
  author: doctor,
  versions: [ver(id, 1, { finalizedBy: over.author ?? doctor })],
  draft: null,
  attempts: over.draft == null ? 0 : over.draft.attemptNumber,
  cancellation: null,
  copiedFrom: null,
  printed: false,
  ...over,
})
export const cancellation = (over: Partial<Cancellation> = {}): Cancellation => ({
  cancelledVersionNumber: 1,
  cancelledAt: '2026-12-23T01:44:00Z', // 10:44
  cancelledBy: doctor,
  cause: 'mixup',
  reason: '架空の理由：同じ読みの別の患者に確定した',
  requestId: 'req-cancel-before',
  ...over,
})

export type Call = { method: string; path: string; query: URLSearchParams; body: Json; at: number }
export type Go = () => Response
/** 次に当てはまる要求1つの答えを差し替える（使ったら消える）。go() は、ふだんのサーバーの処理をその時点で行って答えを返す。 */
export type Hook = { when: (c: Call) => boolean; reply: (go: Go, c: Call) => Response | Promise<Response> }

export type World = {
  me: Staff
  visits: Visit[]
  rxs: Rx[]
  /** 応答の先頭に viewerStaffId を入れるか（14.15 の4）。 */
  viewer: boolean
  /** accessReason がないと、患者・処方・受付の読みが 403 access-reason-required になる患者。 */
  reasonRequired: string[]
  /** 処方の読みだけが理由を求める患者（患者を開く口は通る）。 */
  rxReasonRequired: string[]
  /** 医師の記録（受付ごと。取消したら voiding が付く）。 */
  records: Record<string, Json[]>
  diseases: Record<string, Json[]>
  hooks: Hook[]
  /** 薬の検索が返すマスタの薬（名前に検索の文字を含むものを返す。#1475）。 */
  drugs: MasterDrug[]
}
export type MasterDrug = Json & { code: string; name: string }
/** マスタの薬（内服・錠）。 */
export const masterDrug = (code: string, name: string): MasterDrug => ({
  releaseId: 'r-1', source: usage.source, version: usage.version, code, name, productUnit: 'tablet', strength: null, route: 'oral',
  units: [{ code: 'tablet', label: '錠', substance: 'product', decimals: 1 }], totalRequired: false, totalUnits: [],
})
export const world = (over: Partial<World> = {}): World => ({
  me: doctor,
  visits: [visit(p1), visit(p1b)],
  rxs: [rx(p1)],
  viewer: true,
  reasonRequired: [],
  rxReasonRequired: [],
  records: {},
  diseases: {},
  hooks: [],
  drugs: [],
  ...over,
})

export const latest = (r: Rx): Ver => r.versions[r.versions.length - 1]
const statusLabels = { accepted: '受付済み', pre_examined: '予診済み', in_examination: '診察中', examination_finished: '診察終了', awaiting_billing: '会計待ち', settled: '会計済み', cancelled: '取消' }
export const labelOf = (s: Status) => statusLabels[s]
const department = { id: 'dep-1', code: '03', name: '糖尿病内科' }

const correction = (r: Rx) => (r.draft !== null && r.draft.versionNumber > 1 ? { author: r.author, versionNumber: r.draft.versionNumber } : null)

/** 処方の元の受診の受付の値（写す元の候補と copiedFrom に付く。#1397）。 */
function visitJson(w: World, r: Rx): Json {
  const v = w.visits.find((x) => x.encounterId === r.encounterId)!
  return { serviceDate: v.serviceDate, acceptedAt: `${v.serviceDate}T${v.acceptedAt}:00Z`, department }
}

function copiedFromJson(w: World, versionId: string | null) {
  if (versionId === null) return null
  const source = w.rxs.find((r) => r.versions.some((v) => v.versionId === versionId))!
  const v = source.versions.find((x) => x.versionId === versionId)!
  return { versionId, versionNumber: v.versionNumber, finalizedAt: v.finalizedAt, finalizedBy: v.finalizedBy, dispensing: v.dispensing, lines: v.lines, correctionInProgress: correction(source), ...visitJson(w, source) }
}

const finalizedJson = (w: World, r: Rx, v = latest(r)): Json => ({
  prescriptionId: r.id, versionId: v.versionId, versionNumber: v.versionNumber, correctionReason: v.correctionReason, correctionInProgress: correction(r),
  encounterId: r.encounterId, author: r.author, finalizedBy: v.finalizedBy, finalizedAt: v.finalizedAt, copiedFrom: copiedFromJson(w, r.copiedFrom),
  dispensing: v.dispensing, lines: v.lines, acknowledgedNoteLines: [],
})

const reviewOf = (l: Line): Json => {
  const dose = l.dose as { amount: string } | null
  const amount = dose?.amount ?? '0'
  return {
    lineNo: l.lineNo,
    once: { amount, unitLabel: '錠', per: 'once', substance: 'product', entered: true },
    daily: { amount: String(Number(amount) * 2), unitLabel: '錠', per: 'daily', substance: 'product', entered: false },
    ingredient: { notConvertible: 'no-strength' },
    noteHasQuantity: false, blocking: dose === null || dose.amount === '' ? ['incomplete'] : [], total: null, totalRequired: false, totalQuantityCause: null,
  }
}

const without = (o: object, key: string): Json => Object.fromEntries(Object.entries(o).filter(([k]) => k !== key))
const cancellationJson = (c: Cancellation): Json => without(c, 'requestId')

export function listJson(w: World, encounterId: string): Json {
  const v = w.visits.find((x) => x.encounterId === encounterId)!
  const here = w.rxs.filter((r) => r.encounterId === encounterId)
  const mine = here.filter((r) => r.draft !== null && r.author.staffId === w.me.staffId)
  return {
    encounterId,
    patientId: v.who.patientId,
    ...(w.viewer ? { viewerStaffId: w.me.staffId } : {}),
    finalized: here.filter((r) => r.versions.length > 0 && r.cancellation === null).map((r) => finalizedJson(w, r)),
    cancelled: here.filter((r) => r.cancellation !== null).map((r) => ({
      prescriptionId: r.id, versionId: latest(r).versionId, lastVersionNumber: latest(r).versionNumber, finalizedAt: latest(r).finalizedAt, dispensing: latest(r).dispensing,
      cancellation: cancellationJson(r.cancellation!), lines: latest(r).lines,
    })),
    myDrafts: mine.map((r) => ({
      prescriptionId: r.id, versionNumber: r.draft!.versionNumber, attemptNumber: r.draft!.attemptNumber, revision: r.draft!.revision,
      base: r.draft!.versionNumber > 1 ? { versionId: latest(r).versionId, versionNumber: latest(r).versionNumber, finalizedAt: latest(r).finalizedAt, finalizedBy: latest(r).finalizedBy, dispensing: latest(r).dispensing, lines: latest(r).lines } : null,
      correctionReason: r.draft!.reason, lastDraftedAt: '2026-12-23T01:43:00Z', copiedFrom: copiedFromJson(w, r.copiedFrom), dispensing: r.draft!.dispensing,
      complete: r.draft!.lines.every((l) => l.dose !== null), lines: r.draft!.lines, review: r.draft!.lines.map(reviewOf),
    })),
    otherDrafts: here.filter((r) => r.draft !== null && r.author.staffId !== w.me.staffId).map((r) => ({ prescriptionId: r.id, author: r.author })),
  }
}

export const encounterJson = (v: Visit): Json => ({
  encounterId: v.encounterId, patientId: v.who.patientId, serviceDate: v.serviceDate, acceptedAt: `${v.serviceDate}T${v.acceptedAt}:00Z`, department, attendingPhysician: doctor, visitKind: 'return',
  status: v.status, statusSequence: 4, revert: v.revert, manualRevertCount: 0, everExaminationFinished: false, openWork: [], insuranceSelection: null, eligibilityChecks: [], eligibility: 'none',
})

const rowJson = (w: World, v: Visit): Json => ({
  encounterId: v.encounterId, status: v.status, statusSequence: 4, revert: v.revert, lastManualRevert: null, manualRevertCount: 0, ...v.who, hasActiveIdentityLink: false,
  acceptedAt: `${v.serviceDate}T${v.acceptedAt}:00Z`, department, attendingPhysician: doctor, visitKind: 'return',
  billing: { status: 'not_submitted', previousAttemptNotDelivered: false, rejectionCategory: null, needsInquiry: false, sameDayVisitSubmittedElsewhere: false, mode: 'submission', linked: false, unknownCause: null },
  recordsAllVoided: false, prescriptionsAllCancelled: false,
  prescriptionCorrectionInProgress: w.rxs.some((r) => r.encounterId === v.encounterId && correction(r) !== null),
  prescriptionSlipSettlementRequired: false, prescriptionSlipReissueRequired: false, appointmentId: null, labDueCount: 0, eligibility: 'verified', insuranceSelected: true, ...v.row,
})

/** 医師の確定した記録の1件（取消の後の知らせの試験で使う）。 */
export const record = (who: Who): Json => ({
  recordId: `rec-${who.patientId}`, versionId: `rec-${who.patientId}-v1`, versionNumber: 1, author: doctor, finalizedAt: '2026-12-23T01:33:00Z', finalizedBy: doctor,
  clinicalAt: '2026-12-23T00:55:00Z', lastDraftedAt: '2026-12-23T01:30:00Z', subjective: '架空の訴え', objective: '', assessment: '', plan: '', voiding: null, rewriteOf: null,
})

/** 医師の一覧の今の病名の行（diseases.md 6.4）。from は病名を付けた受付。 */
export const disease = (who: Who, from = `e-${who.patientId}`): Json => ({
  diseaseId: `dz-${who.patientId}`, versionId: `dz-${who.patientId}-v1`, versionNumber: 1, changeKind: 'added', correctionReason: null,
  name: { coded: true, code: 'ZD9003', claimCode: '9000003', name: '架空の脂質の病名', releaseId: 'rel-cur', source: 'ZERO架空マスタ', version: '2026.12.2' },
  modifiers: [], displayName: '架空の脂質の病名', startedOn: '2026-12-10', suspected: false, primary: false, outcome: 'none', outcomeOn: null, finalizedBy: doctor, finalizedAt: '2026-12-10T01:12:00Z',
  encounterId: from, availability: 'ok', changedInThisEncounter: false, lastCorrectedVersionNumber: null,
})

function readsReason(w: World, who: Who, c: Call, prescription: boolean): boolean {
  const required = w.reasonRequired.includes(who.patientId) || (prescription && w.rxReasonRequired.includes(who.patientId))
  return required && !c.query.has('accessReason')
}

/** 処方を作る・写す（PrescriptionsEndpoints.CreateCoreAsync と同じ順：患者の照らし → 同じ職員の同じ requestId → 受付の状態 → 写す元。#1507）。 */
function createRx(w: World, v: Visit, body: Json): Response {
  if (body.patientId !== v.who.patientId) return problem(409, 'prescription-context-mismatch')
  const copyFrom = typeof body.copyFromVersionId === 'string' ? body.copyFromVersionId : null
  const before = w.rxs.find((r) => r.made?.requestId === body.requestId && r.made?.by === w.me.staffId)
  if (before !== undefined)
    return before.encounterId === v.encounterId && before.copiedFrom === copyFrom ? json({ prescriptionId: before.id, revision: before.draft?.revision ?? 1 }) : problem(409, 'request-id-reused')
  if (v.status === 'cancelled') return problem(409, 'encounter-cancelled')
  if (v.status === 'examination_finished' || v.status === 'awaiting_billing' || v.status === 'settled') return problem(409, 'encounter-examination-finished')
  const source = copyFrom === null ? undefined : w.rxs.find((r) => r.versions.some((x) => x.versionId === copyFrom))
  if (copyFrom !== null) {
    if (source === undefined) return problem(404, 'copy-source-not-found')
    if (w.visits.find((x) => x.encounterId === source.encounterId)!.who.patientId !== v.who.patientId) return problem(409, 'copy-source-mismatch')
    if (source.cancellation !== null || latest(source).versionId !== copyFrom) return problem(409, 'copy-source-not-current')
  }
  const id = `rx-made-${w.rxs.filter((r) => r.made !== undefined).length + 1}`
  const lines = source === undefined ? [] : latest(source).lines
  w.rxs.push({
    id, encounterId: v.encounterId, author: w.me, versions: [], attempts: 1, cancellation: null, copiedFrom: copyFrom, printed: false, made: { requestId: String(body.requestId), by: w.me.staffId },
    draft: { versionNumber: 1, attemptNumber: 1, revision: 1, reason: null, dispensing: source === undefined ? 'outside' : latest(source).dispensing, lines, requestId: String(body.requestId), createdAt: new Date().toISOString() },
  })
  return json({ prescriptionId: id, revision: 1 }, 201)
}

/** ふだんのサーバーの処理（要求1つ）。 */
function answer(w: World, c: Call): Response {
  const { method, path, body } = c
  const now = new Date().toISOString()
  if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
  if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-12-01T00:00:00Z', applicationVersion: '0' })
  if (path === '/api/reception/status-labels') return json({ statusLabels, statusLabelsSource: 'default' })
  if (path === '/api/encounters' && method === 'GET')
    return json({ serviceDate: TODAY, serverNow: now, listVersion: 'v1', statusLabels, statusLabelsSource: 'default', viewerStaffId: w.me.staffId, items: w.visits.filter((v) => v.serviceDate === TODAY).map((v) => rowJson(w, v)) })
  if (path === '/api/encounters/refresh') return json({ changed: false, listVersion: 'v1', serverNow: now })
  if (path === '/api/prescription-slips/attention/count') return json({ count: 0 })
  if (path === '/api/order-masters/usages') return json({ items: [usage] })
  if (path === '/api/order-masters/drugs') return json({ items: w.drugs.filter((d) => d.name.includes(c.query.get('q') ?? '')) })
  if (path === '/api/prescriptions/open-corrections')
    return json({
      items: w.rxs.filter((r) => correction(r) !== null && r.author.staffId === w.me.staffId).map((r) => {
        const v = w.visits.find((x) => x.encounterId === r.encounterId)!
        return {
          prescriptionId: r.id, patientId: v.who.patientId, patientNumber: v.who.patientNumber, name: v.who.name, nameKana: v.who.nameKana, birthDate: v.who.birthDate, hasSameKana: v.who.hasSameKana,
          encounterId: r.encounterId, serviceDate: v.serviceDate, versionNumber: r.draft!.versionNumber, attemptNumber: r.draft!.attemptNumber, createdAt: r.draft!.createdAt,
        }
      }).sort((a, b) => a.createdAt.localeCompare(b.createdAt)),
    })

  const patient = /^\/api\/patients\/([^/]+)(\/.*)?$/.exec(path)
  if (patient !== null) {
    const who = w.visits.find((v) => v.who.patientId === patient[1])?.who
    if (who === undefined) return problem(404, 'not-found')
    if (readsReason(w, who, c, false)) return problem(403, 'access-reason-required')
    if (patient[2] !== undefined) return problem(404, 'not-found')
    return json({
      ...who, hasActiveIdentityLink: false, demographicsVersion: { versionId: `dv-${who.patientId}`, version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: doctor },
      postalCode: null, address: null, phone: null, registeredAt: '2026-12-01T00:00:00Z', registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
    })
  }

  const enc = /^\/api\/encounters\/([^/]+)(?:\/(.+))?$/.exec(path)
  if (enc !== null) {
    const v = w.visits.find((x) => x.encounterId === enc[1])
    if (v === undefined) return problem(404, 'not-found')
    if (enc[2] === undefined) return readsReason(w, v.who, c, false) ? problem(403, 'access-reason-required') : json(encounterJson(v))
    if (enc[2] === 'records' && method === 'GET') return json({ encounterId: v.encounterId, patientId: v.who.patientId, finalizedVersions: w.records[v.encounterId] ?? [], myDrafts: [], otherDrafts: [] })
    if (enc[2] === 'start-examination') {
      if (v.status === 'accepted' || v.status === 'pre_examined') v.status = 'in_examination'
      return json({ status: v.status, startedNow: true, startedBy: w.me, startedAt: now })
    }
    if (enc[2] === 'diseases' && method === 'GET') return json({ encounterId: v.encounterId, patientId: v.who.patientId, current: w.diseases[v.encounterId] ?? [], cancelled: [] })
    if (enc[2] === 'prescriptions' && method === 'GET') return readsReason(w, v.who, c, true) ? problem(403, 'access-reason-required') : json(listJson(w, v.encounterId))
    if (enc[2] === 'prescriptions' && method === 'POST') return createRx(w, v, body)
    if (enc[2] === 'prescription-sources') {
      if (readsReason(w, v.who, c, true)) return problem(403, 'access-reason-required')
      const same = w.rxs.filter((r) => r.versions.length > 0 && r.cancellation === null && w.visits.find((x) => x.encounterId === r.encounterId)!.who.patientId === v.who.patientId)
      return json({ encounterId: v.encounterId, patientId: v.who.patientId, items: same.map((r) => ({ ...finalizedJson(w, r), ...visitJson(w, r) })) })
    }
    // 処方箋の画面の一覧（prescription-slips.md 8.1）。画面が開くことだけを見るので、刷れない1件の形で返す
    if (enc[2] === 'prescription-slips' && method === 'GET')
      return json({
        encounterId: v.encounterId, patientId: v.who.patientId, serviceDate: v.serviceDate, serviceDateIsToday: true, insurance: { state: 'ok' }, facilityProfile: 'ok',
        prescriptions: w.rxs.filter((r) => r.encounterId === v.encounterId && r.versions.length > 0).map((r) => ({
          prescriptionId: r.id, versionId: latest(r).versionId, versionNumber: latest(r).versionNumber, state: r.cancellation === null ? 'current' : 'cancelled', correctionInProgress: correction(r), slipStatus: 'not-printed',
          printable: false, blockers: [{ code: 'insurance-not-selected', lineNo: null }], preview: null, previewDigest: null, usePeriodElapsed: false, usePeriodLastDate: '2026-12-26', firstSlipAfterServiceDate: false,
          insuranceOutOfPeriod: false, finalized: { finalizedAt: latest(r).finalizedAt, finalizedBy: doctor }, outdatedBy: null, slips: [], settlementRequired: false, newVersionPending: false, slipWaiver: null,
        })),
      })
    return problem(404, 'not-found')
  }

  const voided = /^\/api\/records\/([^/]+)\/void$/.exec(path)
  if (voided !== null) {
    const v = w.visits.find((x) => (w.records[x.encounterId] ?? []).some((r) => r.recordId === voided[1]))!
    w.records[v.encounterId] = w.records[v.encounterId].map((r) => (r.recordId === voided[1] ? { ...r, voiding: { voidedBy: w.me, voidedAt: now, reason: body.reason } } : r))
    return json({ recordId: voided[1], voidedAt: now, encounterStatus: v.status, encounterRecordsAllVoided: true })
  }

  // 病名の取消（diseases.md 15.5.2・15.5.3）。病名は行のまま持ち、取消したら一覧から外す
  const disease = /^\/api\/diseases\/([^/]+)\/(cancellation-preview|cancel)$/.exec(path)
  if (disease !== null) {
    const v = w.visits.find((x) => (w.diseases[x.encounterId] ?? []).some((d) => d.diseaseId === disease[1]))
    if (v === undefined) return problem(404, 'not-found')
    const d = w.diseases[v.encounterId].find((x) => x.diseaseId === disease[1])!
    if (disease[2] === 'cancel') {
      w.diseases[v.encounterId] = w.diseases[v.encounterId].filter((x) => x !== d)
      return json({ diseaseId: d.diseaseId, cancelledAt: now, cause: body.cause, encounterId: v.encounterId, sentEncounterCount: 0 })
    }
    const here = d.encounterId === v.encounterId
    const created = { encounterId: String(d.encounterId), serviceDate: here ? v.serviceDate : '2026-12-10' }
    return json({
      encounterId: v.encounterId, patientId: v.who.patientId, encounter: { serviceDate: v.serviceDate, acceptedAt: `${v.serviceDate}T${v.acceptedAt}:00Z`, status: v.status },
      disease: { diseaseId: d.diseaseId, versionId: d.versionId, versionNumber: 1, displayName: d.displayName, coded: true, startedOn: d.startedOn, suspected: false, primary: false, outcome: 'none', outcomeOn: null },
      createdEncounter: { ...created, createdInThisEncounter: here }, versions: [{ versionNumber: 1, changeKind: 'added', ...created, finalizedAt: `${created.serviceDate}T01:12:00Z` }],
      addableEncounters: [{ encounterId: v.encounterId, serviceDate: v.serviceDate, status: v.status }], sentEncounters: [],
    })
  }

  const one = /^\/api\/prescriptions\/([^/]+)\/([a-z-]+)$/.exec(path)
  if (one === null) return problem(404, 'not-found')
  const r = w.rxs.find((x) => x.id === one[1])
  if (r === undefined) return problem(404, 'not-found')
  const v = w.visits.find((x) => x.encounterId === r.encounterId)!
  if (one[2] === 'versions') {
    if (readsReason(w, v.who, c, true)) return problem(403, 'access-reason-required')
    return json({
      prescriptionId: r.id, patientId: v.who.patientId, encounterId: r.encounterId,
      versions: r.versions.map((x) => ({ ...without(x, 'requestId'), acknowledgedNoteLines: [] })), cancellation: r.cancellation === null ? null : cancellationJson(r.cancellation),
    })
  }
  if (body.patientId !== v.who.patientId || body.encounterId !== r.encounterId) return problem(409, 'prescription-context-mismatch')

  if (one[2] === 'corrections') {
    if (v.status === 'cancelled') return problem(409, 'encounter-cancelled')
    if (r.draft?.requestId === body.requestId) return json({ prescriptionId: r.id, versionNumber: r.draft!.versionNumber, attemptNumber: r.draft!.attemptNumber, revision: r.draft!.revision })
    if (r.author.staffId !== w.me.staffId) return problem(403, 'not-prescription-author')
    if (r.cancellation !== null) return problem(409, 'prescription-cancelled')
    if (r.draft !== null) return problem(409, 'open-draft-exists', { versionNumber: r.draft.versionNumber, author: r.author.staffId })
    if (latest(r).versionId !== body.baseVersionId) return problem(409, 'version-not-latest', { latestVersionId: latest(r).versionId, latestVersionNumber: latest(r).versionNumber })
    r.attempts += 1
    r.draft = { versionNumber: latest(r).versionNumber + 1, attemptNumber: r.attempts, revision: 1, reason: null, dispensing: latest(r).dispensing, lines: latest(r).lines, requestId: String(body.requestId), createdAt: now }
    return json({ prescriptionId: r.id, versionNumber: r.draft.versionNumber, attemptNumber: r.draft.attemptNumber, revision: 1 }, 201)
  }
  if (one[2] === 'cancel') {
    if (r.cancellation !== null) {
      if (r.cancellation.requestId !== body.requestId || r.cancellation.cancelledBy.staffId !== w.me.staffId) return problem(409, 'prescription-already-cancelled')
      return json(cancelledJson(w, r, v))
    }
    if (r.author.staffId !== w.me.staffId) return problem(403, 'not-prescription-author')
    if (v.status === 'cancelled') return problem(409, 'encounter-cancelled')
    if (r.draft !== null) return problem(409, 'open-draft-exists', { versionNumber: r.draft.versionNumber, author: r.author.staffId })
    if (latest(r).versionId !== body.versionId) return problem(409, 'version-not-latest', { latestVersionId: latest(r).versionId, latestVersionNumber: latest(r).versionNumber })
    if (body.cause !== 'mixup' && body.cause !== 'other') return problem(400, 'invalid-cancel-cause')
    if (typeof body.reason !== 'string' || body.reason.trim() === '') return problem(400, 'cancel-reason-required')
    r.cancellation = { cancelledVersionNumber: latest(r).versionNumber, cancelledAt: now, cancelledBy: w.me, cause: body.cause, reason: body.reason, requestId: String(body.requestId) }
    return json(cancelledJson(w, r, v))
  }

  // ここから下書き（保存・確定・破棄）。番号の照らし（E1）は、番号が送られたときに行う。符号は設計にないので仮に draft-revision-conflict を返す
  if (one[2] === 'finalize') {
    if (v.status === 'cancelled') return problem(409, 'encounter-cancelled') // 確定は、要求の番号より先に受付の取消を見る（FinalizeCoreAsync）
    const done = r.versions.find((x) => x.requestId === body.requestId)
    if (done !== undefined) return json(finalizedReply(r, done, v))
  }
  if (r.cancellation !== null) return problem(409, 'prescription-cancelled')
  if (r.draft === null) return problem(409, 'draft-discarded')
  const d = r.draft
  if ((body.versionNumber !== undefined && body.versionNumber !== d.versionNumber) || (body.attemptNumber !== undefined && body.attemptNumber !== d.attemptNumber) || body.expectedRevision !== d.revision)
    return problem(409, 'draft-revision-conflict', { currentRevision: d.revision, lastDraftedAt: '2026-12-23T01:43:00Z' })
  if (one[2] === 'draft' && method === 'PUT') {
    const names = new Map([...w.drugs.map((x): [string, string] => [x.code, x.name]), ...[...r.versions.flatMap((x) => x.lines), ...d.lines].map((l): [string, string] => [l.drugCode, l.drugName])])
    d.lines = (body.lines as Json[]).map((l, i) => line(i + 1, String(l.drugCode), names.get(String(l.drugCode)) ?? '架空の薬', '1', { ...l, dose: l.dose ?? null, duration: l.duration ?? null }))
    d.dispensing = body.dispensing as 'outside' | 'inside'
    if (d.versionNumber > 1) d.reason = typeof body.correctionReason === 'string' ? body.correctionReason : null
    d.revision += 1
    return json({ revision: d.revision, lastDraftedAt: now, normalized: [], review: d.lines.map(reviewOf), availability: d.lines.map((l) => ({ lineNo: l.lineNo, availability: 'ok' })) })
  }
  if (one[2] === 'discard') {
    r.draft = null
    return json({ prescriptionId: r.id })
  }
  if (one[2] === 'finalize') {
    if (d.versionNumber > 1 && (d.reason ?? '').trim() === '') return problem(400, 'correction-reason-required')
    const next: Ver = { versionId: `${r.id}-v${d.versionNumber}`, versionNumber: d.versionNumber, finalizedAt: now, finalizedBy: w.me, correctionReason: d.reason, dispensing: d.dispensing, lines: d.lines, requestId: String(body.requestId) }
    r.versions.push(next)
    r.draft = null
    r.attempts = 0
    return json(finalizedReply(r, next, v))
  }
  return problem(404, 'not-found')
}

const cancelledJson = (w: World, r: Rx, v: Visit): Json => ({
  prescriptionId: r.id, cancelledAt: r.cancellation!.cancelledAt, encounterStatus: v.status,
  encounterPrescriptionsAllCancelled: w.rxs.every((x) => x.encounterId !== r.encounterId || x.cancellation !== null), printedSlipAffected: r.printed,
})
const finalizedReply = (r: Rx, x: Ver, v: Visit): Json => ({ prescriptionId: r.id, versionId: x.versionId, versionNumber: x.versionNumber, finalizedAt: x.finalizedAt, encounterStatus: v.status, printedSlipAffected: r.printed && x.versionNumber > 1 })

let clock = 0
export function serve(w: World): Call[] {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = new URL(String(input), 'http://localhost')
      const c: Call = { method: init?.method ?? 'GET', path: url.pathname, query: url.searchParams, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}, at: ++clock }
      calls.push(c)
      const i = w.hooks.findIndex((h) => h.when(c))
      if (i < 0) return answer(w, c)
      const [hook] = w.hooks.splice(i, 1)
      return hook.reply(() => answer(w, c), c)
    }),
  )
  return calls
}

export function deferred() {
  let release!: () => void
  const gate = new Promise<void>((r) => {
    release = r
  })
  return { gate, release }
}
/** 答えを止め、release の後に、その時点のサーバーの答えを返す。 */
export function hold(when: (c: Call) => boolean): Hook & { release: () => void } {
  const d = deferred()
  return { when, reply: (go) => { const r = go(); return d.gate.then(() => r) }, release: d.release }
}

// ---------- 要求の見分け ----------

const enc = (who?: Who) => (who === undefined ? '[^/]+' : `e-${who.patientId}`)
export const isRxList = (who?: Who) => (c: Call) => c.method === 'GET' && new RegExp(`^/api/encounters/${enc(who)}/prescriptions$`).test(c.path)
export const isEncounter = (who?: Who) => (c: Call) => c.method === 'GET' && new RegExp(`^/api/encounters/${enc(who)}$`).test(c.path) && c.path !== '/api/encounters/refresh'
export const isSources = (c: Call) => c.path.endsWith('/prescription-sources')
export const isVersions = (c: Call) => c.path.startsWith('/api/prescriptions/') && c.path.endsWith('/versions')
export const isCreate = (who?: Who) => (c: Call) => c.method === 'POST' && new RegExp(`^/api/encounters/${enc(who)}/prescriptions$`).test(c.path)
export const isStart = (c: Call) => c.method === 'POST' && c.path.endsWith('/corrections')
export const isSave = (c: Call) => c.method === 'PUT' && c.path.startsWith('/api/prescriptions/')
export const isFinalize = (c: Call) => c.method === 'POST' && c.path.startsWith('/api/prescriptions/') && c.path.endsWith('/finalize')
export const isDiscard = (c: Call) => c.method === 'POST' && c.path.startsWith('/api/prescriptions/') && c.path.endsWith('/discard')
export const isCancel = (c: Call) => c.method === 'POST' && c.path.startsWith('/api/prescriptions/') && c.path.endsWith('/cancel')
export const isSlips = (who?: Who) => (c: Call) => c.method === 'GET' && new RegExp(`^/api/encounters/${enc(who)}/prescription-slips$`).test(c.path)
export const isOpenList = (c: Call) => c.path === '/api/prescriptions/open-corrections'

// ---------- 画面 ----------

const base = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'record.physician.write', 'record.physician.write.view', 'order.confirm', 'order.confirm.view', 'prescription.print', 'prescription.print.view']
export const physician: Session = { userId: 'dev-doctor', displayName: doctor.displayName, roles: ['physician'], permissions: base, idleTimeoutSeconds: 6000, environment: null } as Session
export const clerk: Session = { ...physician, userId: 'dev-clerk', displayName: '架空 事務子', roles: ['clerk'], permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'prescription.print', 'prescription.print.view'] }

export function show(session: Session = physician, patient: { patientId: string; accessReason: string | null } | null = null) {
  return render(<Workspace session={session} patient={patient as never} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}

/** 空白を除いた文字（改行・字下げ・要素の切れ目に左右されずに照らす）。 */
export const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, '')
export const textOf = (el: HTMLElement) => squeeze(el.textContent)
export const screenText = () => textOf(document.body)
export const expectIn = (el: HTMLElement, text: string) => expect(textOf(el)).toContain(squeeze(text))
export const expectNotIn = (el: HTMLElement, text: string) => expect(textOf(el)).not.toContain(squeeze(text))
export const seen = (text: string) => waitFor(() => expect(screenText()).toContain(squeeze(text)))
/** 届いた応答の扱い（読み取り・照らし・描画）が終わるまで待つ。「出ない」を確かめる前に使う。 */
export const settle = (ms = 40) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })
export const disabled = (b: HTMLElement) => (b as HTMLButtonElement).disabled || b.getAttribute('aria-disabled') === 'true'
export const focused = () => document.activeElement as HTMLElement
/** フォーカスが、この文を持つ要素（またはその中）にあり、body ではない。 */
export const focusOn = (text: string) =>
  waitFor(() => {
    expect(focused()).not.toBe(document.body)
    expect(textOf(focused())).toContain(squeeze(text))
    // 画面の大きなまとまりごとフォーカスしただけの形を「知らせにフォーカスがある」と数えない
    expect(textOf(focused()).length).toBeLessThan(squeeze(text).length + 400)
  })

export const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
export const patientBand = () => screen.getByRole('region', { name: '開いている患者' })

export async function openReception() {
  fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
  await screen.findByText(/時点の内容/)
  await settle(0)
}
/** 受付一覧の行（同じ患者の受付が2つあるときは、受け付けた時刻で選ぶ）を選び、帯の［診察画面を開く］で画面X を開く。 */
export async function openExam(who: Who, time?: string) {
  await openReception()
  const rows = screen.getAllByRole('row').filter((r) => r.textContent?.includes(numberOf(who)) && (time === undefined || r.textContent.includes(time)))
  expect(rows).toHaveLength(1)
  fireEvent.click(rows[0])
  const bar = () => screen.getByRole('region', { name: '選んだ行の操作' })
  await waitFor(() => expect(bar().textContent).toContain(numberOf(who)))
  fireEvent.click(within(bar()).getByRole('button', { name: '診察画面を開く' }))
  await waitFor(() => expectIn(screen.getByRole('heading', { name: /^診察/ }), numberOf(who)))
}
export const rxTab = () => screen.getByRole('tab', { name: /^処方/ })
export const panel = () => screen.getByRole('tabpanel', { name: /^処方/ })
/** 薬の名前を持つ処方のカード（確定・訂正の下書き・取消のどれか）。記録のカードと分けるため、処方の面の中だけを見る。 */
export async function card(drug = drugX): Promise<HTMLElement> {
  const cards = () => within(panel()).queryAllByRole('article').filter((a) => textOf(a).includes(squeeze(drug)) || within(a).queryAllByDisplayValue(drug).length > 0)
  await waitFor(() => expect(cards().length).toBeGreaterThan(0))
  return cards()[0]
}
export const buttonIn = (el: HTMLElement, name: string | RegExp) => within(el).getByRole<HTMLButtonElement>('button', { name })
export const noButton = (el: HTMLElement, name: string | RegExp) => expect(within(el).queryByRole('button', { name })).toBeNull()
export const noDialog = () => expect(screen.queryByRole('dialog')).toBeNull()

/** 画面X を開き、処方の面の読み込みが終わるまで待つ。 */
export async function openRx(who: Who = p1, time?: string) {
  await openExam(who, time)
  await waitFor(() => expect(textOf(panel())).not.toContain('処方を読み込んでいます'))
  await settle(0)
}

// ---------- 取消 ----------

export const CANCEL = '処方を取消にする'
export const cancelDialog = () => screen.getByRole('dialog', { name: CANCEL })
export async function pressCancel(drug = drugX) {
  const c = await card(drug)
  const b = await within(c).findByRole('button', { name: '取消にする' })
  await waitFor(() => expect(disabled(b)).toBe(false))
  b.focus()
  fireEvent.click(b)
}
export async function openCancel(drug = drugX): Promise<HTMLElement> {
  await pressCancel(drug)
  await screen.findByRole('dialog', { name: CANCEL })
  await waitFor(() => within(cancelDialog()).getByRole('radio', { name: /^取り違え/ }))
  return cancelDialog()
}
export const reasonBox = (d: HTMLElement) => within(d).getByRole<HTMLTextAreaElement>('textbox', { name: /理由（1〜500文字/ })
export const radioOf = (d: HTMLElement, cause: 'mixup' | 'other') => within(d).getByRole<HTMLInputElement>('radio', { name: cause === 'mixup' ? /^取り違え（別の患者・別の受付に確定した）/ : /^その他/ })
export const checks = (d: HTMLElement) => within(d).queryAllByRole<HTMLInputElement>('checkbox')
export const CANCEL_REASON = '架空の理由：同じ読みの別の患者に確定した'
export function fillCancel(d: HTMLElement, cause: 'mixup' | 'other' = 'mixup', reason = CANCEL_REASON) {
  fireEvent.click(radioOf(d, cause))
  fireEvent.change(reasonBox(d), { target: { value: reason } })
  for (const c of checks(d)) if (!c.checked) fireEvent.click(c)
}
export const sendCancel = (d: HTMLElement) => fireEvent.click(buttonIn(d, '取消にする'))
/** 取消の窓を開き、すべて入れて送る。 */
export async function cancelRx(cause: 'mixup' | 'other' = 'mixup', drug = drugX) {
  const d = await openCancel(drug)
  fillCancel(d, cause)
  sendCancel(d)
}

// ---------- 訂正 ----------

export const correctionReasonBox = (el: HTMLElement) => within(el).getByRole<HTMLTextAreaElement>('textbox', { name: /訂正の理由/ })
export async function startCorrection(drug = drugX): Promise<HTMLElement> {
  fireEvent.click(buttonIn(await card(drug), '訂正する'))
  return waitFor(() => {
    const box = within(panel()).getByRole('textbox', { name: /訂正の理由/ })
    return box.closest('article') as HTMLElement
  })
}
export const CONFIRM = '処方の訂正を確定する'
/** 訂正の下書きのカードの［内容を確かめて訂正を確定する］で窓を開く。 */
export async function openCorrectionConfirm(): Promise<HTMLElement> {
  const b = await within(panel()).findByRole('button', { name: '内容を確かめて訂正を確定する' })
  await waitFor(() => expect(disabled(b)).toBe(false))
  fireEvent.click(b)
  return screen.findByRole('dialog', { name: CONFIRM })
}
export const sendCorrection = (d: HTMLElement) => fireEvent.click(buttonIn(d, '訂正を確定する'))

// ---------- 偽のサーバー自身の試験（このファイルを直接流すときだけ） ----------

if (expect.getState().testPath?.endsWith('correctionKit.test.tsx') === true)
  describe('試験の部品：偽のサーバーが、訂正・取消の決まり（prescriptions.md 15.6・15.7）のとおりに答える', () => {
    it('訂正の作成・保存・確定・取消が版と印を進め、同じ requestId は二重にせず、患者・版・書き手が違えば断り、何も変えない', async () => {
      const w = world()
      serve(w)
      const send = async (method: string, path: string, body: Json) => {
        const r = await fetch(path, { method, body: JSON.stringify(body) })
        const j = (await r.json()) as Json
        return [r.status, typeof j.type === 'string' ? j.type.replace('urn:zero:problem:', '') : '', j] as const
      }
      const who = { patientId: 'p-1', encounterId: 'e-p-1' }
      const url = '/api/prescriptions/rx-p-1'
      expect((await send('POST', `${url}/corrections`, { ...who, requestId: 'a', baseVersionId: 'rx-p-1-v9' }))[1]).toBe('version-not-latest')
      expect((await send('POST', `${url}/corrections`, { ...who, patientId: 'p-2', requestId: 'a', baseVersionId: 'rx-p-1-v1' }))[1]).toBe('prescription-context-mismatch')
      expect((await send('POST', `${url}/corrections`, { ...who, requestId: 'a', baseVersionId: 'rx-p-1-v1' }))[0]).toBe(201)
      expect((await send('POST', `${url}/corrections`, { ...who, requestId: 'a', baseVersionId: 'rx-p-1-v1' }))[0]).toBe(200)
      expect((await send('POST', `${url}/cancel`, { ...who, requestId: 'c', versionId: 'rx-p-1-v1', cause: 'other', reason: 'x' }))[1]).toBe('open-draft-exists')
      expect((await send('POST', `${url}/finalize`, { ...who, requestId: 'b', versionNumber: 2, attemptNumber: 1, expectedRevision: 1 }))[1]).toBe('correction-reason-required')
      const lines = twoLines().map((l) => ({ lineNo: l.lineNo, drugReleaseId: 'r-1', drugCode: l.drugCode, dose: { ...(l.dose as Json), amount: '2' }, usageReleaseId: 'u-1', usageCode: 'ZU0102', duration: l.duration, note: '' }))
      expect((await send('PUT', `${url}/draft`, { ...who, versionNumber: 2, attemptNumber: 2, expectedRevision: 1, dispensing: 'inside', lines, correctionReason: 'x' }))[0]).toBe(409)
      expect((await send('PUT', `${url}/draft`, { ...who, versionNumber: 2, attemptNumber: 1, expectedRevision: 1, dispensing: 'inside', lines, correctionReason: 'x' }))[0]).toBe(200)
      expect((await send('POST', `${url}/finalize`, { ...who, requestId: 'b', versionNumber: 2, attemptNumber: 1, expectedRevision: 2 }))[2].versionNumber).toBe(2)
      expect((await send('POST', `${url}/finalize`, { ...who, requestId: 'b', versionNumber: 2, attemptNumber: 1, expectedRevision: 2 }))[0]).toBe(200)
      expect(w.rxs[0].versions).toHaveLength(2)
      expect((await send('POST', `${url}/cancel`, { ...who, requestId: 'c', versionId: 'rx-p-1-v2', cause: 'mixup', reason: 'x' }))[2].encounterPrescriptionsAllCancelled).toBe(true)
      expect((await send('POST', `${url}/cancel`, { ...who, requestId: 'c', versionId: 'rx-p-1-v2', cause: 'mixup', reason: 'x' }))[0]).toBe(200)
      expect((await send('POST', `${url}/cancel`, { ...who, requestId: 'd', versionId: 'rx-p-1-v2', cause: 'mixup', reason: 'x' }))[1]).toBe('prescription-already-cancelled')
      expect((listJson(w, 'e-p-1').cancelled as Json[]).length).toBe(1)
      vi.unstubAllGlobals()
    })

    it('作成は、同じ requestId なら（元が訂正された・受付が進んだ後でも）前の処方を返して増やさず、内容が違えば断る（#1507）', async () => {
      const w = world({ rxs: [rx(p1), rx(p1b)] })
      serve(w)
      const send = async (body: Json) => {
        const r = await fetch('/api/encounters/e-p-1/prescriptions', { method: 'POST', body: JSON.stringify({ patientId: 'p-1', ...body }) })
        const j = (await r.json()) as Json
        return [r.status, typeof j.type === 'string' ? j.type.replace('urn:zero:problem:', '') : j.prescriptionId]
      }
      const copy = { requestId: 'a', copyFromVersionId: 'rx-p-1-v1' }
      expect(await send({ ...copy, patientId: 'p-2' })).toEqual([409, 'prescription-context-mismatch'])
      expect(await send({ requestId: 'x', copyFromVersionId: 'rx-p-2-v1' })).toEqual([409, 'copy-source-mismatch'])
      expect(await send({ requestId: 'x', copyFromVersionId: 'rx-none' })).toEqual([404, 'copy-source-not-found'])
      expect(await send(copy)).toEqual([201, 'rx-made-1'])
      expect(await send({ requestId: 'a' })).toEqual([409, 'request-id-reused'])
      w.rxs[0].versions.push(ver('rx-p-1', 2))
      w.visits[0].status = 'examination_finished'
      expect(await send(copy)).toEqual([200, 'rx-made-1'])
      expect(await send({ ...copy, requestId: 'b' })).toEqual([409, 'encounter-examination-finished'])
      w.visits[0].status = 'cancelled'
      expect(await send({ ...copy, requestId: 'b' })).toEqual([409, 'encounter-cancelled'])
      w.visits[0].status = 'in_examination'
      expect(await send({ ...copy, requestId: 'b' })).toEqual([409, 'copy-source-not-current'])
      expect((listJson(w, 'e-p-1').myDrafts as Json[]).map((d) => [d.prescriptionId, (d.lines as Json[]).length])).toEqual([['rx-made-1', 2]])
      vi.unstubAllGlobals()
    })
  })
