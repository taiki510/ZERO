// #1126（栄養指導の記録の画面。リスクA）の受入テストの、架空の患者・依頼・記録と、状態を持つ偽の API。架空の患者・職員だけを使う。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。設計：docs/specs/nutrition-records.md 7節（7.7 の足す項目を含む）・15節。
// 応答の項目の名前と符号は、サーバーのコード（NutritionRecordsEndpoints.cs・RecordCorrectionsEndpoints.cs・RecordHistoryEndpoint.cs・NutritionRequestsEndpoints.Records.cs）と 7.7 から写した。
// 新しい部品の名前を推測しないよう、すべて枠（Workspace）を通し、左の列から開いて確かめる。
// 設計メモと見本が決めていなくて推測した点（合わせ込みは、このファイルの関数だけで済むようにした）：
// G1 N の見出しは「栄養指導」に続けて「対象：患者ID …」（h1）。NV は「栄養指導の記録」に続けて「対象：患者ID …」。
// G2 確定した記録の札は、見本（ng-both-record.html・ng-read.html）と同じ article「栄養指導の記録」。書き始める前の並び・行は、［開く］のある一番小さい行（li・tr・article・div）で探す。
// G3 受付と依頼の選びは radio。名前は行の文字。時刻・時間（分）の欄は「指導を始めた時刻」「時間…」の名前、4欄は見本の名前（S（患者の訴え）…）。
// G4 文は、要素の切れ目や空白によらず、空白を除いてつないだ画面の文字で照らす。
// G5 窓は1つだけ開く（role=dialog）。
// 名前：CI のジョブの選び方（scripts/ci-select-jobs.sh）が、web/src の *.test.* でないファイルを実装と数えるので、試験だけが使うこの部品も *.test.tsx にし、末尾に偽のサーバー自身の試験を置く。
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

export type Json = Record<string, unknown>
export const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
export const problem = (status: number, type: string, extra: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
/** 通信が切れた（応答がない）。 */
export const lost = (): never => {
  throw new TypeError('Failed to fetch')
}

// ---------- 職員 ----------

export type Staff = { staffId: string; displayName: string }
export const doctor: Staff = { staffId: 'd-1', displayName: '架空 一郎' }
export const doctor2: Staff = { staffId: 'd-2', displayName: '架空 二郎' }
export const me: Staff = { staffId: 'dt-1', displayName: '架空 栄子' }
export const colleague: Staff = { staffId: 'dt-2', displayName: '架空 菜々' }

export const dietitian: Session = {
  userId: 'dev-dietitian',
  displayName: me.displayName,
  tenantCode: 'kakuu',
  roles: ['dietitian'],
  permissions: ['patient.basic.read', 'record.history.read', 'record.history.read.view', 'record.nutrition.write', 'record.nutrition.write.view', 'appointment.manage.nutrition', 'appointment.manage.nutrition.view'],
  idleTimeoutSeconds: 600, environment: null,
}
export const nurse: Session = {
  ...dietitian,
  userId: 'dev-nurse',
  displayName: '架空 美咲',
  roles: ['nurse'],
  permissions: ['patient.basic.read', 'record.history.read', 'record.history.read.view', 'record.nutrition.write.view', 'appointment.manage', 'appointment.manage.view'],
}
export const physician: Session = {
  ...nurse,
  userId: 'dev-doctor',
  displayName: doctor.displayName,
  roles: ['physician'],
  permissions: [...nurse.permissions, 'record.physician.write', 'record.physician.write.view', 'order.confirm', 'order.confirm.view', 'order.nutrition_request.confirm', 'order.nutrition_request.confirm.view'],
}
export const physician2: Session = { ...physician, userId: 'dev-doctor-2', displayName: doctor2.displayName }
export const clerk: Session = { ...dietitian, userId: 'dev-clerk', displayName: '架空 花子', roles: ['clerk'], permissions: ['patient.basic.read', 'appointment.manage', 'appointment.manage.view'] }

// ---------- 患者（P1 と P1′ は氏名も読みも同じで、生年月日の違う別の患者。HZ-010） ----------

export type Who = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: string; hasSameKana: boolean; hasActiveIdentityLink: boolean }
export const p1: Who = { patientId: 'p-1', patientNumber: '101', name: '架空 春子', nameKana: 'カクウ ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: true, hasActiveIdentityLink: false }
export const p1b: Who = { ...p1, patientId: 'p-2', patientNumber: '102', birthDate: '1961-07-02', age: 65 }
export const p3: Who = { patientId: 'p-3', patientNumber: '187', name: '架空 冬美', nameKana: 'カクウ フユミ', birthDate: '1982-01-21', age: 44, sex: 'female', hasSameKana: false, hasActiveIdentityLink: false }
const everyone = [p1, p1b, p3]
export const numberOf = (w: Who) => w.patientNumber.padStart(7, '0')

// ---------- 受付（今日は 2026/12/12（土）。サーバーの時刻は 10:40 から始まる） ----------

export const today = '2026-12-12'
export const startNow = '2026-12-12T01:40:00Z'
export type Enc = { encounterId: string; who: Who; serviceDate: string; acceptedAt: string; departmentName: string; status: string }
export const enc = (encounterId: string, who: Who, over: Partial<Enc> = {}): Enc => ({ encounterId, who, serviceDate: today, acceptedAt: '2026-12-12T00:55:00Z', departmentName: '糖尿病内科', status: 'examination_finished', ...over })
/** P1 の今日の受付（09:55）、今日のもう1つの受付（13:10）、12/10 の受付（14:30）。 */
export const e1 = () => enc('e-1', p1)
export const e1pm = () => enc('e-1pm', p1, { acceptedAt: '2026-12-12T04:10:00Z', departmentName: '内科', status: 'accepted' })
export const e1old = () => enc('e-old', p1, { serviceDate: '2026-12-10', acceptedAt: '2026-12-10T05:30:00Z' })

// ---------- 依頼 ----------

export type Req = {
  id: string
  who: Who
  encounterId: string
  serviceDate: string
  requestedBy: Staff
  finalizedAt: string
  purpose: string
  requestedGuidance: string
  cautions: string
  acceptance: { acceptedBy: Staff; acceptedAt: string } | null
  cancellation: { cancelledAt: string; cancelledBy: Staff; cause: string } | null
  ack: { ackedBy: Staff; ackedAt: string } | null
}
/** 引き受け済みの依頼（既定）。中身の文字に依頼の ID を入れ、どの依頼の中身が出たかを文字で見分ける。 */
export const req = (id: string, who: Who, over: Partial<Req> = {}): Req => ({
  id,
  who,
  encounterId: 'e-1',
  serviceDate: today,
  requestedBy: doctor,
  finalizedAt: '2026-12-12T01:21:00Z', // 10:21
  purpose: `目的${id}`,
  requestedGuidance: `指導${id}`,
  cautions: `注意${id}`,
  acceptance: { acceptedBy: me, acceptedAt: '2026-12-12T01:32:00Z' },
  cancellation: null,
  ack: null,
  ...over,
})
/** 11/14 に別の医師が出した依頼。 */
export const olderReq = (id: string, who: Who, over: Partial<Req> = {}): Req =>
  req(id, who, { encounterId: 'e-nov', serviceDate: '2026-11-14', requestedBy: doctor2, finalizedAt: '2026-11-14T02:02:00Z', acceptance: { acceptedBy: me, acceptedAt: '2026-11-14T02:10:00Z' }, ...over })
export const cancelledNow = (at = '2026-12-12T01:35:00Z') => ({ cancelledAt: at, cancelledBy: doctor, cause: 'mixup' })

// ---------- 記録 ----------

export type Content = { subjective: string; objective: string; assessment: string; plan: string; clinicalAt: string; guidanceMinutes: number | null; guidanceForm: string | null }
export type Version = Content & { versionId: string; versionNumber: number; finalizedAt: string; correctionReason: string | null; finalizeId?: unknown }
export type Draft = Content & { versionNumber: number; attemptNumber: number; revision: number; lastDraftedAt: string; correctionReason: string | null; baseVersionId: string | null }
export type Rec = {
  recordId: string
  who: Who
  encounterId: string
  author: Staff
  createdAt: string
  requestId: string | null
  versions: Version[]
  draft: Draft | null
  voiding: { voidedBy: Staff; voidedAt: string; reason: string } | null
  /** 依頼した医師が読んだ版と、取消を確かめたか。 */
  readVersionIds: string[]
  acked: boolean
}
export const content = (mark: string, over: Partial<Content> = {}): Content => ({
  subjective: `S欄${mark}`,
  objective: `O欄${mark}`,
  assessment: `A欄${mark}`,
  plan: `P欄${mark}`,
  clinicalAt: '2026-12-12T01:40:00Z',
  guidanceMinutes: 30,
  guidanceForm: 'individual',
  ...over,
})
export const emptyContent = (clinicalAt: string): Content => ({ subjective: '', objective: '', assessment: '', plan: '', clinicalAt, guidanceMinutes: null, guidanceForm: null })
export const version = (recordId: string, n: number, mark: string, over: Partial<Version> = {}): Version => ({
  ...content(mark),
  versionId: `${recordId}-v${n}`,
  versionNumber: n,
  finalizedAt: `2026-12-12T02:0${n}:00Z`, // 第1版は 11:01、第2版は 11:02
  correctionReason: n > 1 ? `第${n}版の理由` : null,
  ...over,
})
const record = (recordId: string, over: Partial<Rec>): Rec => ({
  recordId,
  who: p1,
  encounterId: 'e-1',
  author: me,
  createdAt: '2026-12-12T01:40:00Z',
  requestId: null,
  versions: [],
  draft: null,
  voiding: null,
  readVersionIds: [],
  acked: false,
  ...over,
})
export const finalizedRecord = (recordId: string, over: Partial<Rec> = {}): Rec => record(recordId, { versions: [version(recordId, 1, `【${recordId}】`)], ...over })
/** 版1の下書き（まだ保存していないもの以外は中身がある）。 */
export const draftRecord = (recordId: string, over: Partial<Rec> = {}, draft: Partial<Draft> = {}): Rec =>
  record(recordId, {
    createdAt: '2026-12-12T01:36:00Z',
    draft: { ...content(`【${recordId}】`, { clinicalAt: '2026-12-12T01:36:00Z' }), versionNumber: 1, attemptNumber: 1, revision: 2, lastDraftedAt: '2026-12-12T01:38:00Z', correctionReason: null, baseVersionId: null, ...draft },
    ...over,
  })
/** 確定した記録に、訂正の下書き（第2版）がある。 */
export const correctingRecord = (recordId: string, over: Partial<Rec> = {}): Rec =>
  finalizedRecord(recordId, {
    draft: { ...content(`【${recordId}の訂正】`), versionNumber: 2, attemptNumber: 1, revision: 2, lastDraftedAt: '2026-12-11T00:35:00Z', correctionReason: '架空の訂正の理由', baseVersionId: `${recordId}-v1` },
    ...over,
  })
export const voidedNow = (reason = '架空の取消の理由'): NonNullable<Rec['voiding']> => ({ voidedBy: me, voidedAt: '2026-12-12T02:30:00Z', reason })

// ---------- 偽のサーバー ----------

export type Call = { method: string; path: string; query: URLSearchParams; body: Json; nth: number }
export type World = {
  me: Staff
  encounters: Enc[]
  requests: Req[]
  records: Rec[]
  now: string
  reasonRequired?: boolean
  labResults?: Json
  preinterviews?: Json[]
  templates?: Json[]
  /** 時系列に混ぜる、ほかの記録の行・ほかのモジュールの行。 */
  historyRecords?: Json[]
  historyItems?: Json[]
  /** 既定の応答の代わり（undefined なら既定）。nth は同じ方法・パスの何回目か（1から）。 */
  on?: (call: Call) => Response | Promise<Response> | undefined
  calls: Call[]
}
export const world = (over: Partial<World> = {}): World => ({ me, encounters: [e1()], requests: [], records: [], now: startNow, calls: [], ...over })
export const plusMinutes = (iso: string, n: number) => new Date(new Date(iso).getTime() + n * 60_000).toISOString()

export const latest = (r: Rec) => r.versions.at(-1) ?? null
export const live = (r: Rec) => r.voiding === null && (r.versions.length > 0 || r.draft !== null)
/** 依頼した医師の状態（3.5・5.4）。 */
export function readState(w: World, r: Rec): string | null {
  const request = w.requests.find((x) => x.id === r.requestId)
  const now = latest(r)
  if (request === undefined || request.requestedBy.staffId !== w.me.staffId || now === null) return null
  const everRead = r.readVersionIds.length > 0
  if (r.voiding !== null) return everRead && !r.acked ? 'voided_unacknowledged' : 'voided'
  if (r.readVersionIds.includes(now.versionId)) return 'read'
  return everRead ? 'unread_corrected' : 'unread'
}

const encounterJson = (e: Enc): Json => ({ encounterId: e.encounterId, serviceDate: e.serviceDate, acceptedAt: e.acceptedAt, departmentName: e.departmentName, attendingPhysician: doctor, status: e.status })
const requestRefJson = (w: World, id: string | null): Json | null => {
  const r = w.requests.find((x) => x.id === id)
  return r === undefined ? null : { nutritionRequestId: r.id, requestedBy: r.requestedBy, finalizedAt: r.finalizedAt }
}
const encOf = (w: World, id: string) => w.encounters.find((e) => e.encounterId === id)
const serviceDateOf = (iso: string) => new Date(new Date(iso).getTime() + 9 * 3600_000).toISOString().slice(0, 10)
const draftsOf = (w: World, who: Who) => w.records.filter((r) => r.who.patientId === who.patientId && r.draft !== null).sort((a, b) => a.draft!.lastDraftedAt.localeCompare(b.draft!.lastDraftedAt))

/** 依頼ごとの記録の要約（7.5・7.7）。forPhysician なら取消（voided）と readStateForViewer を入れる。 */
export function summaryJson(w: World, requestId: string, forPhysician: boolean): Json {
  const own = w.records.filter((r) => r.requestId === requestId)
  const drafts = own.filter((r) => r.draft !== null).sort((a, b) => a.draft!.lastDraftedAt.localeCompare(b.draft!.lastDraftedAt))
  const others = [...new Map(drafts.filter((r) => r.author.staffId !== w.me.staffId).map((r) => [r.author.staffId, r.author])).values()].sort((a, b) => a.staffId.localeCompare(b.staffId))
  return {
    openDraftCount: drafts.length,
    finalized: own
      .filter((r) => r.voiding === null && latest(r) !== null)
      .map((r) => ({ recordId: r.recordId, versionNumber: latest(r)!.versionNumber, author: r.author, finalizedAt: latest(r)!.finalizedAt, clinicalAt: latest(r)!.clinicalAt, readStateForViewer: forPhysician ? readState(w, r) : null })),
    myDrafts: drafts
      .filter((r) => r.author.staffId === w.me.staffId)
      .map((r) => ({ recordId: r.recordId, encounterId: r.encounterId, serviceDate: encOf(w, r.encounterId)!.serviceDate, versionNumber: r.draft!.versionNumber })),
    otherDraftAuthors: others,
    ...(forPhysician
      ? { voided: own.filter((r) => r.voiding !== null).map((r) => ({ recordId: r.recordId, versionNumber: latest(r)!.versionNumber, author: r.author, voidedAt: r.voiding!.voidedAt, readStateForViewer: readState(w, r) })) }
      : {}),
  }
}

export function linkableJson(w: World, who: Who): Json {
  const mine = w.requests.filter((r) => r.who.patientId === who.patientId)
  return {
    patientId: who.patientId,
    serverNow: w.now,
    encounters: w.encounters
      .filter((e) => e.who.patientId === who.patientId && e.status !== 'cancelled')
      .sort((a, b) => b.acceptedAt.localeCompare(a.acceptedAt))
      .map(encounterJson),
    otherRequests: {
      notAcceptedCount: mine.filter((r) => r.cancellation === null && r.acceptance === null).length,
      cancelledCount: mine.filter((r) => r.cancellation !== null).length,
    },
    myOpenDrafts: draftsOf(w, who)
      .filter((r) => r.author.staffId === w.me.staffId)
      .map((r) => ({
        recordId: r.recordId,
        encounter: encounterJson(encOf(w, r.encounterId)!),
        versionNumber: r.draft!.versionNumber,
        draftStartedAt: r.draft!.versionNumber === 1 ? r.createdAt : null,
        lastDraftedAt: r.draft!.lastDraftedAt,
        nutritionRequest: requestRefJson(w, r.requestId),
      })),
    items: mine
      .filter((r) => r.cancellation === null && r.acceptance !== null)
      .sort((a, b) => b.finalizedAt.localeCompare(a.finalizedAt))
      .map((r) => ({
        nutritionRequestId: r.id,
        versionId: `v-${r.id}`,
        requestedBy: r.requestedBy,
        finalizedAt: r.finalizedAt,
        serviceDate: r.serviceDate,
        purpose: r.purpose,
        requestedGuidance: r.requestedGuidance,
        cautions: r.cautions,
        acceptance: r.acceptance,
        records: summaryJson(w, r.id, false),
      })),
  }
}

export function recordsJson(w: World, e: Enc): Json {
  const own = w.records.filter((r) => r.encounterId === e.encounterId)
  const common = (r: Rec): Json => ({ nutritionRequest: requestRefJson(w, r.requestId) })
  return {
    encounterId: e.encounterId,
    patientId: e.who.patientId,
    encounter: encounterJson(e),
    serverNow: w.now,
    finalizedVersions: own
      .filter((r) => latest(r) !== null)
      .map((r) => {
        const { correctionReason: _reason, finalizeId: _id, ...v } = latest(r)!
        return { recordId: r.recordId, ...v, author: r.author, finalizedBy: r.author, lastDraftedAt: v.finalizedAt, voiding: r.voiding, ...common(r) }
      }),
    myDrafts: own
      .filter((r) => r.draft !== null && r.author.staffId === w.me.staffId)
      .map((r) => ({
        recordId: r.recordId,
        ...r.draft!,
        author: r.author,
        clinicalAtOutsideServiceDate: serviceDateOf(r.draft!.clinicalAt) !== e.serviceDate,
        draftStartedAt: r.draft!.versionNumber === 1 ? r.createdAt : null,
        ...common(r),
      })),
    otherDrafts: own.filter((r) => r.draft !== null && r.author.staffId !== w.me.staffId).map((r) => ({ recordId: r.recordId, author: r.author })),
  }
}

export function requestJson(w: World, r: Req): Json {
  return {
    patientId: r.who.patientId,
    encounterId: r.encounterId,
    serverNow: w.now,
    nutritionRequestId: r.id,
    versionId: `v-${r.id}`,
    requestedBy: r.requestedBy,
    finalizedAt: r.finalizedAt,
    purpose: r.purpose,
    requestedGuidance: r.requestedGuidance,
    cautions: r.cautions,
    acceptance: r.acceptance,
    cancelled: r.cancellation !== null,
    cancellation: r.cancellation,
    cancellationAcknowledgement: r.ack,
    records: summaryJson(w, r.id, false),
  }
}

const versionStatus = (r: Rec, v: Version) => (r.voiding !== null ? 'voided' : v === latest(r) ? 'current' : 'superseded')
const versionRow = (r: Rec, v: Version): Json => ({
  versionId: v.versionId,
  versionNumber: v.versionNumber,
  status: versionStatus(r, v),
  supersededByVersionId: r.versions[v.versionNumber]?.versionId ?? null,
  finalizedAt: v.finalizedAt,
  finalizedBy: r.author,
  correctionReason: v.correctionReason,
  clinicalAt: v.clinicalAt,
  quotations: [],
})
const viewerJson = (w: World, r: Rec): Json => {
  const state = readState(w, r)
  return { nutritionRequest: requestRefJson(w, r.requestId), readStateForViewer: state, ...(state === null ? {} : { readVersionIds: r.readVersionIds }) }
}
const recordHead = (r: Rec): Json => ({ patientId: r.who.patientId, recordId: r.recordId, encounterId: r.encounterId, recordType: 'nutrition_guidance', author: r.author })
export const versionsJson = (w: World, r: Rec): Json => ({ ...recordHead(r), voiding: r.voiding, rewriteOf: null, addendumOf: null, addenda: [], versions: [...r.versions].reverse().map((v) => versionRow(r, v)), ...viewerJson(w, r) })
export const versionJson = (w: World, r: Rec, v: Version): Json => ({
  ...recordHead(r),
  ...versionRow(r, v),
  lastDraftedAt: v.finalizedAt,
  patientDemographicsVersion: 1,
  subjective: v.subjective,
  objective: v.objective,
  assessment: v.assessment,
  plan: v.plan,
  addendumOf: null,
  guidanceMinutes: v.guidanceMinutes,
  guidanceForm: v.guidanceForm,
  ...viewerJson(w, r),
})

export function historyRow(w: World, r: Rec, draft: boolean): Json {
  const v = draft ? r.draft! : latest(r)!
  return {
    ...recordHead(r),
    versionId: draft ? null : latest(r)!.versionId,
    versionNumber: v.versionNumber,
    profession: 'dietitian',
    status: draft ? 'draft' : 'finalized',
    clinicalAt: v.clinicalAt,
    finalizedAt: draft ? null : latest(r)!.finalizedAt,
    finalizedBy: draft ? null : r.author,
    subjective: v.subjective,
    objective: v.objective,
    assessment: v.assessment,
    plan: v.plan,
    quotationCount: 0,
    quotationSourceChanged: false,
    voiding: draft ? null : r.voiding,
    rewriteOf: null,
    addenda: [],
    voidedAddendumCount: 0,
    guidanceMinutes: v.guidanceMinutes,
    guidanceForm: v.guidanceForm,
    nutritionRequest: requestRefJson(w, r.requestId),
    readStateForViewer: draft ? null : readState(w, r),
  }
}
export function historyJson(w: World, who: Who, query: URLSearchParams): Json {
  const type = query.get('recordType')
  const own = w.records.filter((r) => r.who.patientId === who.patientId)
  const nutrition = [
    ...own.filter((r) => latest(r) !== null && (r.voiding === null || query.get('includeVoided') === 'true')).map((r) => historyRow(w, r, false)),
    ...own.filter((r) => r.draft !== null && r.author.staffId === w.me.staffId).map((r) => historyRow(w, r, true)),
  ]
  const records = [...(type === null || type === 'nutrition_guidance' ? nutrition : []), ...(type === null || type === 'physician_soap' ? (w.historyRecords ?? []) : [])]
  return {
    patientId: who.patientId,
    truncated: false,
    omittedItemTypes: [],
    records: records.sort((a, b) => String(b.clinicalAt).localeCompare(String(a.clinicalAt))),
    otherItems: [...(type === null || type === 'preinterview' ? (w.preinterviews ?? []) : []), ...(type === null ? (w.historyItems ?? []) : [])],
    otherDrafts: own
      .filter((r) => r.draft !== null && r.author.staffId !== w.me.staffId)
      .map((r) => ({ patientId: who.patientId, recordId: r.recordId, encounterId: r.encounterId, recordType: 'nutrition_guidance', profession: 'dietitian', author: r.author, addendumOfRecordId: null })),
  }
}

const pending = (w: World) => w.records.filter((r) => ['unread', 'unread_corrected', 'voided_unacknowledged'].includes(readState(w, r) ?? ''))
export function unreadJson(w: World): Json {
  return {
    items: pending(w)
      .sort((a, b) => latest(b)!.finalizedAt.localeCompare(latest(a)!.finalizedAt))
      .map((r) => {
        const v = latest(r)!
        const { hasActiveIdentityLink: _link, ...patient } = r.who
        return {
          recordId: r.recordId,
          patient,
          nutritionRequestId: r.requestId,
          state: readState(w, r),
          versionId: v.versionId,
          versionNumber: v.versionNumber,
          author: r.author,
          finalizedAt: v.finalizedAt,
          clinicalAt: v.clinicalAt,
          guidanceMinutes: v.guidanceMinutes,
          guidanceForm: v.guidanceForm,
          voidedAt: r.voiding?.voidedAt ?? null,
        }
      }),
    truncated: false,
  }
}

export const patientJson = (w: Who): Json => ({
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

/** 書き込みの答え。照らす順はサーバー（6節）と同じ。 */
function write(w: World, path: string, body: Json): Response {
  if (path === '/api/patients/search') return json({ results: everyone, truncated: false })
  const create = /^\/api\/encounters\/([^/]+)\/nutrition-records$/.exec(path)
  if (create !== null) {
    const e = encOf(w, create[1]!)
    if (e === undefined) return problem(404, 'not-found')
    if (body.patientId !== e.who.patientId) return problem(409, 'record-context-mismatch')
    const known = w.records.find((r) => (r as Rec & { createId?: unknown }).createId === body.requestId)
    if (known !== undefined)
      return known.encounterId === e.encounterId && known.requestId === body.nutritionRequestId ? json({ recordId: known.recordId, revision: known.draft?.revision ?? 1 }) : problem(409, 'request-id-reused')
    if (e.status === 'cancelled') return problem(409, 'encounter-cancelled')
    const request = w.requests.find((r) => r.id === body.nutritionRequestId)
    if (body.nutritionRequestId !== null) {
      if (request === undefined) return problem(404, 'nutrition-request-not-found')
      if (request.who.patientId !== e.who.patientId) return problem(409, 'nutrition-request-patient-mismatch')
      if (request.cancellation !== null) return problem(409, 'nutrition-request-cancelled')
      if (request.acceptance === null) return problem(409, 'nutrition-request-not-accepted')
      if (request.serviceDate > e.serviceDate) return problem(409, 'nutrition-request-after-guidance')
    }
    const open = w.records.find((r) => r.encounterId === e.encounterId && r.author.staffId === w.me.staffId && r.draft !== null)
    if (open !== undefined) return problem(409, 'open-draft-exists', { recordId: open.recordId })
    const recordId = `new-${w.records.length + 1}`
    w.records.push({
      ...record(recordId, {
        who: e.who,
        encounterId: e.encounterId,
        author: w.me,
        createdAt: w.now,
        requestId: request?.id ?? null,
        draft: { ...emptyContent(w.now), versionNumber: 1, attemptNumber: 1, revision: 1, lastDraftedAt: w.now, correctionReason: null, baseVersionId: null },
      }),
      createId: body.requestId,
    } as Rec)
    return json({ recordId, revision: 1 }, 201)
  }
  const m = /^\/api\/nutrition-records\/([^/]+)\/(draft|finalize|corrections|void|discard|reads|void-acknowledgements)$/.exec(path)
  const r = m === null ? undefined : w.records.find((x) => x.recordId === m[1])
  if (m === null || r === undefined) return problem(404, 'not-found')
  const op = m[2]!
  const physicianOp = op === 'reads' || op === 'void-acknowledgements'
  if (body.patientId !== r.who.patientId || (!physicianOp && body.encounterId !== r.encounterId)) return problem(409, 'record-context-mismatch')
  const now = latest(r)
  const d = r.draft
  switch (op) {
    case 'draft': {
      const minutes = body.guidanceMinutes
      if (typeof minutes === 'number' && (minutes < 1 || minutes > 600)) return problem(400, 'guidance-minutes-out-of-range')
      if (String(new Date(String(body.clinicalAt)).toISOString()) > w.now) return json({ title: 'x', status: 400, errors: { clinicalAt: ['今より後の日時は入れられません'] } }, 400)
      if (d === null) return problem(409, 'draft-already-finalized')
      if (body.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict', { currentRevision: d.revision, lastDraftedAt: d.lastDraftedAt })
      Object.assign(d, {
        subjective: body.subjective, objective: body.objective, assessment: body.assessment, plan: body.plan, clinicalAt: new Date(String(body.clinicalAt)).toISOString(),
        guidanceMinutes: body.guidanceMinutes ?? null, guidanceForm: body.guidanceForm ?? null, revision: d.revision + 1, lastDraftedAt: w.now, ...(d.versionNumber > 1 ? { correctionReason: body.correctionReason ?? null } : {}),
      })
      return json({ revision: d.revision, lastDraftedAt: d.lastDraftedAt, clinicalAtOutsideServiceDate: serviceDateOf(d.clinicalAt) !== encOf(w, r.encounterId)!.serviceDate })
    }
    case 'finalize': {
      // 同じ要求の ID の送り直しは、1回目の結果を 200 で返す（6.3）
      if (now !== null && now.finalizeId !== undefined && now.finalizeId === body.requestId) return json({ recordId: r.recordId, versionId: now.versionId, versionNumber: now.versionNumber, finalizedAt: now.finalizedAt })
      if (d === null) return now === null ? problem(409, 'draft-discarded') : problem(409, 'draft-already-finalized')
      if (body.expectedRevision !== d.revision) return problem(409, 'draft-revision-conflict', { currentRevision: d.revision, lastDraftedAt: d.lastDraftedAt })
      if (d.guidanceMinutes === null || d.guidanceForm === null) return problem(400, 'nutrition-record-incomplete', { missing: ['guidanceMinutes'] })
      const v: Version = { ...d, versionId: `${r.recordId}-v${d.versionNumber}`, finalizedAt: w.now, finalizeId: body.requestId }
      r.versions.push(v)
      r.draft = null
      return json({ recordId: r.recordId, versionId: v.versionId, versionNumber: v.versionNumber, finalizedAt: v.finalizedAt })
    }
    case 'corrections': {
      if (d !== null) return problem(409, 'open-draft-exists', { recordId: r.recordId })
      if (body.baseVersionId !== now!.versionId) return problem(409, 'version-not-latest', { latestVersionId: now!.versionId })
      r.draft = { ...now!, versionNumber: now!.versionNumber + 1, attemptNumber: 1, revision: 1, lastDraftedAt: w.now, correctionReason: null, baseVersionId: now!.versionId }
      return json({ recordId: r.recordId, versionNumber: r.draft.versionNumber, revision: 1 }, 201)
    }
    case 'void': {
      if (d !== null) return problem(409, 'open-draft-exists', { recordId: r.recordId })
      if (body.versionId !== now!.versionId) return problem(409, 'version-not-latest', { latestVersionId: now!.versionId })
      r.voiding = { voidedBy: w.me, voidedAt: w.now, reason: String(body.reason) }
      return json({ recordId: r.recordId, voidedAt: w.now })
    }
    case 'discard': {
      if (d === null) return problem(409, 'draft-discarded')
      r.draft = null
      return json({ recordId: r.recordId, versionNumber: d.versionNumber, discardedAt: w.now })
    }
    case 'reads': {
      if (readState(w, r) === null) return problem(403, 'not-requesting-physician')
      if (r.voiding !== null) return problem(409, 'record-voided')
      if (body.versionId !== now!.versionId) return problem(409, 'version-not-latest', { latestVersionId: now!.versionId })
      if (!r.readVersionIds.includes(now!.versionId)) r.readVersionIds.push(now!.versionId)
      return json({ recordId: r.recordId, versionId: now!.versionId, readAt: w.now, state: 'read' })
    }
    default: {
      if (readState(w, r) !== 'voided_unacknowledged') return problem(409, 'nothing-to-acknowledge')
      r.acked = true
      return json({ recordId: r.recordId, ackedAt: w.now })
    }
  }
}

function read(w: World, path: string, query: URLSearchParams): Response {
  const reason = w.reasonRequired === true && !query.has('accessReason')
  const patient = /^\/api\/patients\/([^/]+)$/.exec(path)
  const who = (id: string) => everyone.find((p) => p.patientId === id)
  if (patient !== null && who(patient[1]!) !== undefined) return reason ? problem(403, 'access-reason-required') : json(patientJson(who(patient[1]!)!))
  if (path === '/api/patients/correction-reviews/count') return json({ count: 0 })
  if (path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-01-01T00:00:00Z', applicationVersion: '0' })
  if (path === '/api/encounters') return json({ serviceDate: today, serverNow: w.now, items: [] })
  if (path === '/api/nutrition-records/unread') return json(unreadJson(w))
  if (path === '/api/nutrition-records/unread/count') return json({ count: pending(w).length })
  if (path === '/api/nutrition-worklist')
    return json({
      date: today,
      serverNow: w.now,
      appointments: [],
      requests: w.requests.map((r) => ({
        nutritionRequestId: r.id, versionId: `v-${r.id}`, patient: r.who, requestedBy: r.requestedBy, finalizedAt: r.finalizedAt, contentWithheld: false,
        purpose: r.cancellation === null ? r.purpose : null, requestedGuidance: r.cancellation === null ? r.requestedGuidance : null, cautions: r.cancellation === null ? r.cautions : null,
        acceptance: r.acceptance, cancelled: r.cancellation !== null, cancellation: r.cancellation, cancellationAcknowledgement: r.ack,
        record: { state: 'none', finalizedCount: 0, lastFinalizedAt: null }, encounter: { encounterId: 'e-1', status: 'examination_finished' },
      })),
    })
  const linkable = /^\/api\/patients\/([^/]+)\/nutrition-requests\/linkable$/.exec(path)
  if (linkable !== null) return reason ? problem(403, 'access-reason-required') : json(linkableJson(w, who(linkable[1]!)!))
  const listed = /^\/api\/encounters\/([^/]+)\/nutrition-records$/.exec(path)
  if (listed !== null) {
    const e = encOf(w, listed[1]!)
    return e === undefined ? problem(404, 'not-found') : reason ? problem(403, 'access-reason-required') : json(recordsJson(w, e))
  }
  const request = /^\/api\/nutrition-requests\/([^/]+)$/.exec(path)
  if (request !== null) {
    const r = w.requests.find((x) => x.id === request[1])
    return r === undefined ? problem(404, 'not-found') : reason ? problem(403, 'access-reason-required') : json(requestJson(w, r))
  }
  const versions = /^\/api\/records\/([^/]+)\/versions(?:\/([^/]+))?$/.exec(path)
  if (versions !== null) {
    const r = w.records.find((x) => x.recordId === versions[1])
    const v = r?.versions.find((x) => x.versionId === versions[2])
    if (r === undefined || (versions[2] !== undefined && v === undefined)) return problem(404, 'not-found')
    return reason ? problem(403, 'access-reason-required') : json(v === undefined ? versionsJson(w, r) : versionJson(w, r, v))
  }
  const history = /^\/api\/record-history\/([^/]+)$/.exec(path)
  if (history !== null) return reason ? problem(403, 'access-reason-required') : json(historyJson(w, who(history[1]!)!, query))
  const lab = /^\/api\/patients\/([^/]+)\/lab-results$/.exec(path)
  if (lab !== null) return reason ? problem(403, 'access-reason-required') : json(w.labResults ?? { patientId: lab[1], pendingCount: 0, series: [], reports: [] })
  if (path === '/api/record-templates') return json({ templates: (w.templates ?? []).map(({ items: _items, ...t }) => t) })
  const template = (w.templates ?? []).find((t) => path === `/api/record-templates/${String(t.templateId)}`)
  if (template !== undefined) return json(template)
  return problem(404, 'not-found')
}

export function serve(w: World): World {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const [raw = '', q = ''] = String(input).split('?')
      const path = decodeURIComponent(raw)
      const method = init?.method ?? 'GET'
      const call: Call = { method, path, query: new URLSearchParams(q), body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}, nth: w.calls.filter((c) => c.method === method && c.path === path).length + 1 }
      w.calls.push(call)
      const own = await w.on?.(call)
      if (own !== undefined) return own
      return method === 'GET' ? read(w, path, call.query) : write(w, path, call.body)
    }),
  )
  return w
}

/** 後で手で返す応答。 */
export function deferred() {
  let resolve!: (r: Response) => void
  const promise = new Promise<Response>((r) => {
    resolve = r
  })
  return {
    promise,
    resolve: (r: Response) =>
      act(async () => {
        resolve(r)
        await new Promise((done) => setTimeout(done, 30))
      }),
  }
}

/** 栄養指導の記録への書き込み（作成・保存・確定・訂正・取消・破棄・既読・確かめ）。 */
export const writes = (w: World, end = '') => w.calls.filter((c) => c.method !== 'GET' && /nutrition-records/.test(c.path) && c.path.endsWith(end))
export const creates = (w: World) => w.calls.filter((c) => c.method === 'POST' && /^\/api\/encounters\/[^/]+\/nutrition-records$/.test(c.path))
export const readsOf = (w: World, path: string) => w.calls.filter((c) => c.method === 'GET' && c.path === path)
export const linkablePath = (who: Who) => `/api/patients/${who.patientId}/nutrition-requests/linkable`
export const recordsPath = (encounterId: string) => `/api/encounters/${encounterId}/nutrition-records`

// ---------- 画面の部品（推測の合わせ込みはここ。G1〜G5） ----------

export function show(session: Session) {
  return render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
}
export const settle = (ms = 40) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })
export const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
export const main = () => screen.getByRole('main')
export const squash = (s: string | null) => (s ?? '').replace(/\s/g, '')
export const text = () => squash(main().textContent)
export const page = () => squash(document.body.textContent)
export const seen = (...parts: string[]) =>
  waitFor(() => {
    for (const t of parts) expect(page()).toContain(squash(t))
  })
export const button = (name: string | RegExp) => screen.queryByRole<HTMLButtonElement>('button', { name })
export const press = async (name: string | RegExp) => {
  fireEvent.click(await screen.findByRole('button', { name }))
  await settle()
}
/** 押せない（disabled か aria-disabled）。 */
export const cannotPress = (b: HTMLElement) => (b as HTMLButtonElement).disabled || b.getAttribute('aria-disabled') === 'true'
export const dialog = () => screen.findByRole('dialog')
export const pressIn = async (name: string | RegExp) => {
  fireEvent.click(within(await dialog()).getByRole('button', { name }))
  await settle()
}
export const nHeading = (who: Who) => screen.findByRole('heading', { level: 1, name: new RegExp(`^栄養指導\\s*対象：患者ID\\s*${numberOf(who)}`) })
export const nvHeading = (who: Who) => screen.findByRole('heading', { level: 1, name: new RegExp(`^栄養指導の記録\\s*対象：患者ID\\s*${numberOf(who)}`) })
export const startButton = () => button('栄養指導の記録を書き始める')
export const finalizeButton = () => button('内容を確かめて確定する')
/** 確定した記録の札（G2）。marks の文字をすべて含むもの。 */
export const card = (...marks: string[]) => {
  const hit = screen.queryAllByRole('article').filter((a) => marks.every((m) => squash(a.textContent).includes(squash(m))))
  expect(hit, `「${marks.join('・')}」の札`).toHaveLength(1)
  return hit[0]!
}
export const cards = () => screen.queryAllByRole('article').map((a) => squash(a.textContent))
export const field = (letter: 'S' | 'O' | 'A' | 'P') => screen.getByRole<HTMLTextAreaElement>('textbox', { name: new RegExp(`^${letter}（`) })
export const fieldOrNull = (letter: 'S' | 'O' | 'A' | 'P') => screen.queryByRole<HTMLTextAreaElement>('textbox', { name: new RegExp(`^${letter}（`) })
export const fourFields = () => (['S', 'O', 'A', 'P'] as const).map((l) => field(l).value)
export const timeField = () => within(main()).getByLabelText<HTMLInputElement>(/^指導を始めた時刻/)
export const minutesField = () => within(main()).getByLabelText<HTMLInputElement>(/^時間/)
export const form = (name: '個別' | '集団') => within(main()).getByRole<HTMLInputElement>('radio', { name })
export const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } })
/** 受付・依頼の選び（G3）。文字をすべて含むラジオの行。 */
export const pick = (...parts: string[]) => {
  const hit = within(main())
    .getAllByRole<HTMLInputElement>('radio')
    .filter((r) => {
      const label = squash(r.closest('label')?.textContent ?? r.getAttribute('aria-label') ?? '')
      return parts.every((p) => label.includes(squash(p)))
    })
  expect(hit, `「${parts.join('・')}」の選び`).toHaveLength(1)
  return hit[0]!
}
export const choose = async (...parts: string[]) => {
  fireEvent.click(pick(...parts))
  await settle()
}
/** 書きかけの並びの行（G2）。［開く］を1つだけ含む、いちばん大きい囲みの文字。 */
export const draftRows = () =>
  within(main())
    .queryAllByRole('button', { name: /^開く/ })
    .map((b) => {
      const row = b.closest<HTMLElement>('li, tr, article')
      if (row !== null) return { button: b, text: squash(row.textContent) }
      let el: HTMLElement = b
      while (el.parentElement !== null && within(el.parentElement).queryAllByRole('button', { name: /^開く/ }).length === 1 && el.parentElement !== main()) el = el.parentElement
      return { button: b, text: squash(el.textContent) }
    })
export const tab = (name: RegExp) => within(main()).queryByRole('tab', { name })

/** F2（患者の検索）で、別の患者を開く。 */
export async function openPatient(who: Who) {
  fireEvent.keyDown(document.activeElement ?? document.body, { key: 'F2' })
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: numberOf(who) } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID ${numberOf(who)}`) }), { key: 'Enter' })
  await waitFor(() => expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain(numberOf(who)))
}
/** 左の列の［栄養指導］から N を開く。 */
export async function openByNav(who: Who, session: Session = dietitian) {
  show(session)
  await settle()
  await openPatient(who)
  await openN(who)
}
export async function openN(who: Who) {
  fireEvent.click(within(nav()).getByRole('button', { name: '栄養指導' }))
  await nHeading(who)
  await settle()
}
/** 一覧（NW1）の行から依頼の画面（NQ1）を開く。 */
export async function openRequest(r: Req) {
  show(dietitian)
  await openRequestAgain(r)
}
export async function openRequestAgain(r: Req) {
  const row = await waitFor(() => {
    const hit = within(main())
      .getAllByRole('row')
      .filter((x) => x.textContent.includes(numberOf(r.who)) && (r.cancellation !== null || x.textContent.includes(r.purpose)))
    expect(hit).toHaveLength(1)
    return hit[0]!
  })
  fireEvent.click(row)
  await press('患者を開いて依頼を見る')
  await screen.findByRole('heading', { name: new RegExp(`^栄養指導の依頼\\s*対象：患者ID ${numberOf(r.who)}`) })
  await settle()
}
export async function openHistory() {
  fireEvent.click(within(nav()).getByRole('button', { name: '過去の記録' }))
  await waitFor(() => expect(within(main()).queryAllByRole('listitem').length).toBeGreaterThan(0))
  await settle()
}
export const historyItem = (...marks: string[]) => {
  const hit = within(screen.getByRole('list', { name: /診療の日時の新しい順/ }))
    .getAllByRole('listitem')
    .filter((i) => marks.every((m) => squash(i.textContent).includes(squash(m))))
  expect(hit, `過去の記録の「${marks.join('・')}」の行`).toHaveLength(1)
  return hit[0]!
}
/** 書き終えた形にする（時刻は直さない）。 */
export function fillAll(mark = '入力') {
  type(field('S'), `S${mark}`)
  type(field('P'), `P${mark}`)
  type(minutesField(), '30')
  fireEvent.click(form('個別'))
}

describe('偽のサーバー自身の試験（#1126）', () => {
  it('作成 → 保存 → 確定 → 既読 → 訂正 → 取消で、依頼した医師の状態が5つの状態を順に通り、患者・受付の食い違いは 409 で何も変わらない', () => {
    const w = world({ requests: [req('r1', p1)] })
    const at = { patientId: 'p-1', encounterId: 'e-1' }
    expect(write(w, recordsPath('e-1'), { requestId: 'q', patientId: 'p-2', nutritionRequestId: 'r1' }).status).toBe(409)
    expect(w.records).toEqual([])
    expect(write(w, recordsPath('e-1'), { requestId: 'q', patientId: 'p-1', nutritionRequestId: 'r1' }).status).toBe(201)
    expect(write(w, recordsPath('e-1'), { requestId: 'q', patientId: 'p-1', nutritionRequestId: 'r1' }).status).toBe(200)
    expect(w.records).toHaveLength(1)
    const r = w.records[0]!
    const url = `/api/nutrition-records/${r.recordId}`
    const doctorWorld = () => ({ ...w, me: doctor })
    expect(readState(doctorWorld(), r)).toBeNull()
    expect(write(w, `${url}/draft`, { ...at, expectedRevision: 1, ...content('x') }).status).toBe(200)
    expect(write(w, `${url}/finalize`, { ...at, expectedRevision: 2 }).status).toBe(200)
    expect(readState(doctorWorld(), r)).toBe('unread')
    expect(readState(w, r)).toBeNull()
    write(doctorWorld(), `${url}/reads`, { patientId: 'p-1', versionId: r.versions[0]!.versionId })
    expect(readState(doctorWorld(), r)).toBe('read')
    write(w, `${url}/corrections`, { ...at, baseVersionId: r.versions[0]!.versionId })
    write(w, `${url}/finalize`, { ...at, expectedRevision: 1 })
    expect(readState(doctorWorld(), r)).toBe('unread_corrected')
    expect(write(w, `${url}/void`, { ...at, versionId: r.versions[1]!.versionId, reason: 'x' }).status).toBe(200)
    expect(readState(doctorWorld(), r)).toBe('voided_unacknowledged')
    write(doctorWorld(), `${url}/void-acknowledgements`, { patientId: 'p-1' })
    expect(readState(doctorWorld(), r)).toBe('voided')
  })
})
