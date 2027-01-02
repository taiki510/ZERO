// #713（検査結果の取り込みと照合の画面。リスクA）の受入テストの、架空の患者・報告と、状態を持つ偽の API。架空の患者・職員・検査会社だけを使う。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。設計：docs/specs/lab-results-import.md 7節・13節。
// 応答の項目の名前と符号は、サーバーのコードから写した（LabResultsEndpoints.cs・LabResultsEndpoints.Links.cs・LabResultMatching.cs。#1092 の後の形）。
// 新しい部品の名前を推測しないよう、すべて枠（Workspace）を通し、左の列から開いて確かめる。
// 設計メモが決めていなくて推測した点（実装の PR での合わせ込みは、このファイルの関数だけで済むようにした）：
// M1 一覧の行は表の行で、押すと選ばれる。［患者を選んで結び付ける］［報告を開く］は main の中に1つずつある。
// M2 患者を探す欄の名前は、画面 A と同じ「患者ID」「カナ…」「生年月日」。検査の指示の選びはラジオ、確認する医師は選び肢の欄（combobox）、理由は複数行の欄。
// M3 比べた表は、見出しに「比べた結果」のある表。行の先頭のますが欄の名前。
// M4 文は、要素の切れ目や空白によらず、画面の文字を空白を除いてつないだもので照らす。
// M5 ファイルの欄は input[type=file]。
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
export const me: Staff = { staffId: 'st-me', displayName: '架空 花子' }
export const other: Staff = { staffId: 'st-other', displayName: '架空 美咲' }
export const doctor: Staff = { staffId: 'd-1', displayName: '架空 一郎' }
export const doctor2: Staff = { staffId: 'd-2', displayName: '架空 二郎' }

const matching = ['patient.basic.read', 'appointment.manage', 'appointment.manage.view', 'lab_result.import', 'lab_result.import.view']
export const clerk: Session = { userId: 'dev-clerk', displayName: me.displayName, tenantCode: 'kakuu', roles: ['clerk'], permissions: matching, idleTimeoutSeconds: 600, environment: null }
export const nurse: Session = { ...clerk, userId: 'dev-nurse', roles: ['nurse'], permissions: [...matching, 'record.history.read', 'record.history.read.view'] }
export const physician: Session = { ...nurse, userId: 'dev-doctor', roles: ['physician'] }
export const dietitian: Session = { ...clerk, userId: 'dev-dietitian', roles: ['dietitian'], permissions: ['patient.basic.read', 'record.history.read', 'record.history.read.view'] }
export const admin: Session = { ...clerk, userId: 'dev-admin', roles: ['admin'], permissions: ['settings.read', 'settings.update'] }
export const withCare = (s: Session): Session => ({ ...s, permissions: [...s.permissions, 'care.task.read', 'care.extraction.run', 'care.task.handle'] })

// ---------- 患者（P1 と P1' は氏名も読みも同じで、生年月日の違う別の患者。HZ-010） ----------

export type Who = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: string; hasSameKana: boolean; hasActiveIdentityLink: boolean }
export const p1: Who = { patientId: 'p-1', patientNumber: '101', name: '架空 春子', nameKana: 'カクウ ハルコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: true, hasActiveIdentityLink: false }
export const p1b: Who = { ...p1, patientId: 'p-2', patientNumber: '102', birthDate: '1961-07-02', age: 65 }
export const p3: Who = { patientId: 'p-3', patientNumber: '187', name: '架空 冬美', nameKana: 'カクウ フユミ', birthDate: '1982-01-21', age: 44, sex: 'female', hasSameKana: false, hasActiveIdentityLink: false }
export const numberOf = (w: Who) => w.patientNumber.padStart(7, '0')
export const birthOf = (w: { birthDate: string }) => w.birthDate.replaceAll('-', '/')

// ---------- 検査の指示 ----------

export type Order = { labOrderId: string; who: Who; serviceDate: string; author: Staff; testNames: string[] }
export const order1: Order = { labOrderId: 'b2d40e5c-91aa-4c1f-8a33-7e60f1c9d001', who: p1b, serviceDate: '2026-12-21', author: doctor, testNames: ['HbA1c', '空腹時血糖', '脂質'] }
export const order2: Order = { labOrderId: 'b2d40e5c-91aa-4c1f-8a33-7e60f1c9d002', who: p1b, serviceDate: '2026-12-22', author: doctor2, testNames: ['尿酸'] }
export const order3: Order = { labOrderId: 'b2d40e5c-91aa-4c1f-8a33-7e60f1c9d003', who: p3, serviceDate: '2026-12-14', author: doctor, testNames: ['HbA1c', 'クレアチニン'] }
export const orderP1: Order = { labOrderId: 'b2d40e5c-91aa-4c1f-8a33-7e60f1c9d004', who: p1, serviceDate: '2026-12-20', author: doctor2, testNames: ['アルブミン'] }

// ---------- 報告 ----------

/** ファイルに書かれた文字のまま（7.3・7.4・7.7 の subject）。性別はファイルの符号（M・F・U）。 */
export type Subject = { name: string; nameKana: string; birthDate: string; sex: string; patientNumber: string | null; orderRef: string | null }
export type Unlink = { reason: string; unlinkedBy: Staff; unlinkedAt: string }
export type Link = {
  linkNo: number
  who: Who
  order: Order | null
  method: 'auto' | 'manual'
  reviewer: Staff
  linkedBy: Staff
  linkedAt: string
  reason: string | null
  differingFields: string[]
  unlink: Unlink | null
  reviews: { reviewId: string; reviewedBy: Staff; reviewedAt: string }[]
}
export type Report = {
  reportId: string
  sourceName: string
  accessionNo: string
  subject: Subject
  collectedOn: string
  reportedOn: string
  itemNames: string[]
  urgent: boolean
  abnormal: boolean
  reason: string
  importedAt: string
  blocked: string | null
  reviewState: string | null
  links: Link[]
}
export const fileOf = (w: Who): Subject => ({ name: w.name, nameKana: w.nameKana, birthDate: w.birthDate, sex: 'F', patientNumber: w.patientNumber, orderRef: null })
export const report = (reportId: string, accessionNo: string, subject: Subject, over: Partial<Report> = {}): Report => ({
  reportId,
  sourceName: '架空検査センター',
  accessionNo,
  subject,
  collectedOn: '2026-12-21',
  reportedOn: '2026-12-22',
  itemNames: ['HbA1c', '空腹時血糖', 'クレアチニン'],
  urgent: false,
  abnormal: false,
  reason: 'no-order-ref',
  importedAt: '2026-12-22T06:20:00Z',
  blocked: null,
  reviewState: null,
  links: [],
  ...over,
})
export const link = (who: Who, over: Partial<Link> = {}): Link => ({
  linkNo: 1,
  who,
  order: null,
  method: 'manual',
  reviewer: doctor,
  linkedBy: other,
  linkedAt: '2026-12-22T06:24:00Z', // 日本時間 15:24
  reason: null,
  differingFields: [],
  unlink: null,
  reviews: [],
  ...over,
})
export const unlink = (over: Partial<Unlink> = {}): Unlink => ({ reason: '別の患者の検体だった', unlinkedBy: other, unlinkedAt: '2026-12-22T06:30:00Z', ...over }) // 15:30

/** 緊急の印のある、知らない患者の報告。 */
export const urgentReport = () =>
  report('r-urgent', 'K-20261221-0044', { name: '架空 秋子', nameKana: 'カクウ アキコ', birthDate: '1949-11-30', sex: 'F', patientNumber: '303', orderRef: '6f1c2a90-4d1e-4b7e-9a51-0c2d7e3b8f99' }, { itemNames: ['カリウム', 'ナトリウム'], urgent: true, abnormal: true, reason: 'order-not-found' })
/** ファイルの患者IDは P1 のもの、カナ・生年月日・性別は P1' のもの（見落とすと P1' に理由なしで結び付きそうになる形）。 */
export const mixedReport = () =>
  report('r-mixed', 'K-20261221-0052', { ...fileOf(p1b), patientNumber: p1.patientNumber, orderRef: '6f1c2a90-4d1e-4b7e-9a51-0c2d7e3b8f10' }, { abnormal: true, reason: 'patient-order-mismatch' })
/** 違いのない P3 の報告（指示の番号だけがない）。 */
export const cleanReport = () => report('r-clean', 'K-20261216-0019', fileOf(p3), { collectedOn: '2026-12-16', reportedOn: '2026-12-17' })
/** 氏名・患者IDがなく、カナが半角の報告。 */
export const bareReport = () => report('r-bare', 'R-88120', { name: '', nameKana: 'ｶｸｳ ﾌﾕﾐ', birthDate: '1982-01-21', sex: 'F', patientNumber: null, orderRef: null }, { sourceName: '架空臨床検査', collectedOn: '2026-12-15', reportedOn: '2026-12-18' })

export const alive = (r: Report) => r.links.find((l) => l.unlink === null) ?? null
const kanaKey = (s: string) => s.normalize('NFKC').replace(/\s/g, '')
/** 違いの判定（LabResultMatching.Differences と同じ規則）。 */
export function differ(s: Subject, w: Who, order: Order | null, collectedOn: string) {
  return {
    patientNumber: s.patientNumber !== null && s.patientNumber !== w.patientNumber,
    orderRef: s.orderRef !== null && s.orderRef !== (order?.labOrderId ?? null),
    birthDate: s.birthDate !== w.birthDate,
    sex: !((s.sex === 'F' && w.sex === 'female') || (s.sex === 'M' && w.sex === 'male')),
    kana: kanaKey(s.nameKana) !== kanaKey(w.nameKana),
    collectedOn: order !== null && collectedOn < order.serviceDate,
  }
}

/** 結び付けの ID（7.4 の sameSpecimenUnlinks[].linkId、7.5 の sameSpecimenUnlinkIds）。 */
export const linkIdOf = (r: Report, linkNo: number) => `lk-${r.reportId}-${linkNo}`
/** 別の報告で取り消した、同じ検体と見なせる結び付け（7.4 の sameSpecimenUnlinks[]。6.2.1 の条件と順。#1133）。 */
export function sameSpecimenUnlinks(w: World, x: Report, who: Who): Json[] {
  return w.reports
    .filter((a) => a.reportId !== x.reportId)
    .flatMap((a) =>
      a.links.flatMap((l) => {
        if (l.unlink === null || l.who.patientId !== who.patientId) return []
        const sameCollectedOn = a.collectedOn === x.collectedOn
        const ref = x.subject.orderRef
        const sameOrder = ref !== null && (ref === (l.order?.labOrderId ?? null) || ref === a.subject.orderRef)
        if (!sameCollectedOn && !sameOrder) return []
        return [{
          linkId: linkIdOf(a, l.linkNo), sourceName: a.sourceName, accessionNo: a.accessionNo, collectedOn: a.collectedOn, sameCollectedOn, sameOrder,
          unlinkedAt: l.unlink.unlinkedAt, unlinkedBy: l.unlink.unlinkedBy, byMe: l.unlink.unlinkedBy.staffId === me.staffId, reason: l.unlink.reason,
          nowLinkedToThisPatient: alive(a)?.who.patientId === who.patientId,
        }]
      }),
    )
    .sort((a, b) => b.unlinkedAt.localeCompare(a.unlinkedAt))
}

// ---------- 応答（7節） ----------

export function listRow(r: Report): Json {
  const last = r.links.at(-1)
  const unlinkedAt = last?.unlink?.unlinkedAt ?? null
  return {
    reportId: r.reportId, sourceName: r.sourceName, accessionNo: r.accessionNo, subject: r.subject, collectedOn: r.collectedOn, reportedOn: r.reportedOn,
    itemNames: r.itemNames.join('・'), hasUrgentFlag: r.urgent, hasAbnormalFlag: r.abnormal, reason: unlinkedAt !== null ? 'unlinked' : r.reason, unlinkedAt,
    importedAt: r.importedAt, blockedCorrection: r.blocked === null ? null : { latestRejectedAt: '2026-12-22T00:12:00Z', reason: r.blocked, count: 1 },
  }
}
const orderBody = (o: Order): Json => ({ labOrderId: o.labOrderId, serviceDate: o.serviceDate, author: o.author, testNames: o.testNames })
export const value = '7.45'
export function detailBody(r: Report, canReadValues: boolean): Json {
  const now = alive(r)
  const values = r.itemNames.map((itemName, i) => ({
    resultId: `res-${r.reportId}-${i}`, versionNumber: 1, revisionNo: 1, itemCode: `ITEM${i}`, itemName, valueKind: 'numeric', value, valueText: value, valueNumeric: 7.45, unit: '%',
    referenceLow: '4.6', referenceHigh: '6.2', referenceText: '', labFlag: r.urgent ? 'HH' : 'H', referenceComparison: 'above', correctionState: 'none',
  }))
  return {
    patientId: now?.who.patientId ?? null, reportId: r.reportId, accessionNo: r.accessionNo, source: { sourceId: `src-${r.sourceName}`, code: 'KKC', name: r.sourceName },
    subject: r.subject, collectedOn: r.collectedOn, reportedOn: r.reportedOn, initialOutcome: r.links[0]?.method === 'auto' ? 'linked' : 'unmatched', unmatchedReason: r.reason,
    reviewState: now === null ? null : (r.reviewState ?? (now.reviews.length > 0 ? 'reviewed' : 'pending')), correctionState: 'none',
    blockedCorrections: r.blocked === null ? [] : [{ rejectionId: 'rej-1', rejectedAt: '2026-12-22T00:12:00Z', reason: r.blocked }],
    orderedTests: now?.order?.testNames ?? [], revisions: [{ revisionNo: 1, reportedOn: r.reportedOn, importedAt: r.importedAt }],
    valuesWithheld: !canReadValues,
    links: r.links.map((l) => ({
      linkNo: l.linkNo, patientId: l.who.patientId,
      patient: { patientId: l.who.patientId, patientNumber: l.who.patientNumber, name: l.who.name, nameKana: l.who.nameKana, birthDate: l.who.birthDate, age: l.who.age, sex: l.who.sex },
      labOrderId: l.order?.labOrderId ?? null, order: l.order === null ? null : orderBody(l.order), method: l.method, identityDiffer: l.differingFields.length > 0,
      differingFields: l.differingFields, reason: l.reason, reviewer: l.reviewer, linkedBy: l.linkedBy, linkedAt: l.linkedAt, byMe: l.method === 'manual' && l.linkedBy.staffId === me.staffId,
      unlink: l.unlink === null ? null : { ...l.unlink, byMe: l.unlink.unlinkedBy.staffId === me.staffId },
      // 同じ検体かもしれない別の報告（#1145。7.7 の sameSpecimenLinks・previousUnlinks・sameSpecimenUnlinked）。既定は、当たる報告がない場合。
      sameSpecimenLinks: [], ...(l.unlink === null ? { previousUnlinks: [], sameSpecimenUnlinked: false } : {}),
      reviews: l.reviews.map((v) => ({ ...v, byMe: false, ...(canReadValues ? { items: values.map((x) => ({ resultId: x.resultId, itemCode: x.itemCode, versionNumber: 1 })) } : {}) })),
    })),
    ...(canReadValues ? { items: values, results: values, history: values } : { itemNames: r.itemNames }),
  }
}
export function previewBody(w: World, r: Report, who: Who): Json {
  const base = differ(r.subject, who, null, r.collectedOn)
  return {
    patientId: who.patientId, demographicsVersionId: versionOf(w, who), reportId: r.reportId,
    patient: { patientNumber: who.patientNumber, name: who.name, nameKana: who.nameKana, birthDate: who.birthDate, sex: who.sex, age: who.age, hasSameKana: who.hasSameKana, hasActiveIdentityLink: who.hasActiveIdentityLink },
    subject: r.subject, differences: { patientNumber: base.patientNumber, birthDate: base.birthDate, sex: base.sex, kana: base.kana },
    fileOrderRef: r.subject.orderRef, orderRefDiffersWithoutOrder: base.orderRef,
    orders: w.orders.filter((o) => o.who.patientId === who.patientId).map((o) => {
      const d = differ(r.subject, who, o, r.collectedOn)
      return { labOrderId: o.labOrderId, serviceDate: o.serviceDate, author: o.author, testNames: o.testNames.join('・'), matchesFileOrderRef: r.subject.orderRef !== null && !d.orderRef, orderRefDiffers: d.orderRef, collectedBeforeOrder: d.collectedOn, identityDiffers: Object.values(d).some(Boolean) }
    }),
    sameSpecimenUnlinks: sameSpecimenUnlinks(w, r, who),
  }
}
export const versionOf = (w: World, who: Who) => `ver-${who.patientId}-${w.versions?.[who.patientId] ?? 1}`

const patientBody = (w: Who): Json => ({
  ...w, demographicsVersion: { versionId: `ver-${w.patientId}-1`, version: 1, changeKind: 'registration', recordedAt: '2026-01-01T00:00:00Z', recordedBy: doctor }, postalCode: null, address: null, phone: null,
  registeredAt: '2026-01-01T00:00:00Z', registeredBy: doctor, identityLinks: [], pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
})

// ---------- 取り込みの応答 ----------

/** 7.2 の成功の応答。 */
export const importResult = (over: Json = {}): Json => ({
  importId: 'imp-new', alreadyImported: false, resultRowCount: 40, reportCount: 12, newReportCount: 10, linkedCount: 8, unmatchedCount: 2, duplicateReportCount: 1, correctedReportCount: 1, importedBy: me, importedAt: '2026-12-22T06:20:00Z', ...over,
})
/** 7.1 の、取り込んだ行と拒んだ行。 */
export const importedRow = (over: Json = {}): Json => ({
  importId: 'imp-1', importedAt: '2026-12-21T07:40:00Z', importedBy: me, sourceCode: 'KKC', sourceName: '架空検査センター', fileName: 'zlr-20261221-02.csv', fileSize: 1200, resultRowCount: 60, reportCount: 18, newReportCount: 18, linkedCount: 17, unmatchedCount: 1, duplicateReportCount: 0, correctedReportCount: 0, ...over,
})
export const rejectedRow = (over: Json = {}): Json => ({
  rejectionId: 'rej-9', rejectedAt: '2026-12-22T00:12:00Z', rejectedBy: other, code: 'report-identity-changed', line: 14, field: 'birthDate', accessionNo: 'K-20261205-0007', ...over,
})

// ---------- 偽のサーバー ----------

export type Call = { method: string; path: string; url: string; query: URLSearchParams; body: Json | null; form: FormData | null; signal: AbortSignal | null }
export type World = {
  reports: Report[]
  orders: Order[]
  patients: Who[]
  versions?: Record<string, number>
  imports: Json[]
  sources: Json[]
  /** 値を読める職員か（show が権限から決める）。 */
  canReadValues: boolean
  /** 一覧の全体の件数（上限を超えた一覧の試験だけで使う）。 */
  totalCount?: number
  /** 応答を差し替える。undefined なら既定。next() は既定の処理（サーバーに記録される）をして応答を返す。 */
  on?: (call: Call, next: () => Response) => Response | Promise<Response> | undefined
}
export const world = (over: Partial<World> = {}): World => ({
  reports: [urgentReport(), mixedReport(), cleanReport(), bareReport()], orders: [order1, order2, order3, orderP1], patients: [p1, p1b, p3], imports: [importedRow()], sources: [], canReadValues: false, ...over,
})

const unmatched = (w: World) => w.reports.filter((r) => alive(r) === null)
export const counts = (w: World) => ({ totalCount: w.totalCount ?? unmatched(w).length, urgentCount: unmatched(w).filter((r) => r.urgent).length })

/** 結び付けを記録する（6.3）。requestId の使い回し・番号・生きている結び付けの順に見る。 */
const requests = new WeakMap<World, Map<string, { key: string; reply: Json }>>()
function linkReport(w: World, r: Report, body: Json): Response {
  const seen = requests.get(w) ?? new Map<string, { key: string; reply: Json }>()
  requests.set(w, seen)
  const key = `link:${r.reportId}:${String(body.patientId)}:${String(body.labOrderId ?? null)}`
  const before = seen.get(String(body.requestId))
  if (before !== undefined) return before.key === key ? json(before.reply) : problem(409, 'request-id-reused')
  if (body.expectedLinkNo !== (r.links.at(-1)?.linkNo ?? 0) + 1) return problem(409, 'lab-report-link-conflict')
  if (alive(r) !== null) return problem(409, 'lab-report-already-linked')
  const who = w.patients.find((p) => p.patientId === body.patientId)
  if (who === undefined) return problem(404, 'not-found')
  if (body.expectedDemographicsVersionId !== versionOf(w, who)) return problem(409, 'patient-demographics-changed')
  const order = body.labOrderId == null ? null : (w.orders.find((o) => o.labOrderId === body.labOrderId) ?? null)
  if (order !== null && order.who.patientId !== who.patientId) return problem(409, 'lab-result-context-mismatch')
  if (order === null && body.reviewerStaffId == null) return problem(400, 'reviewer-required')
  // 知らせた取消の照らし（6.3 の6。#1133）。省略・null は空。集合が違えば、理由の有無によらず 409（ID も件数も返さない）。
  const undone = sameSpecimenUnlinks(w, r, who).map((u) => String(u.linkId))
  const told = new Set((body.sameSpecimenUnlinkIds as string[] | null | undefined) ?? [])
  if (told.size !== undone.length || undone.some((id) => !told.has(id))) return problem(409, 'same-specimen-unlinks-changed')
  const d = differ(r.subject, who, order, r.collectedOn)
  const differingFields = Object.entries(d).filter(([, v]) => v).map(([k]) => k)
  if ((differingFields.length > 0 || undone.length > 0) && (body.reason ?? null) === null) return problem(400, 'link-reason-required')
  const reviewer = order?.author ?? [doctor, doctor2].find((x) => x.staffId === body.reviewerStaffId)
  if (reviewer === undefined) return problem(400, 'reviewer-not-physician')
  const linkNo = Number(body.expectedLinkNo)
  r.links.push(link(who, { linkNo, order, reviewer, linkedBy: me, reason: (body.reason as string | null) ?? null, differingFields }))
  const reply = { reportId: r.reportId, linkNo, patientId: who.patientId, identityDiffer: differingFields.length > 0 }
  seen.set(String(body.requestId), { key, reply })
  return json({ ...reply, differingFields }, 201)
}
function unlinkReport(w: World, r: Report, linkNo: number, body: Json): Response {
  const seen = requests.get(w) ?? new Map<string, { key: string; reply: Json }>()
  requests.set(w, seen)
  const key = `unlink:${r.reportId}:${linkNo}:${String(body.patientId)}`
  const before = seen.get(String(body.requestId))
  if (before !== undefined) return before.key === key ? json(before.reply) : problem(409, 'request-id-reused')
  const l = r.links.find((x) => x.linkNo === linkNo)
  if (l === undefined) return problem(404, 'not-found')
  if (l.who.patientId !== body.patientId) return problem(409, 'lab-result-context-mismatch')
  if (l.unlink !== null) return problem(409, 'already-unlinked')
  l.unlink = unlink({ reason: String(body.reason), unlinkedBy: me })
  seen.set(String(body.requestId), { key, reply: { reportId: r.reportId, linkNo, unlinkedAt: l.unlink.unlinkedAt } })
  return json({ reportId: r.reportId, linkNo })
}

function reply(w: World, c: Call): Response {
  if (c.path === '/api/lab-reports/unmatched/count') return json(counts(w))
  if (c.path === '/api/lab-reports/unmatched') return json({ ...counts(w), items: [...unmatched(w)].sort((a, b) => Number(b.urgent) - Number(a.urgent) || a.importedAt.localeCompare(b.importedAt)).map(listRow) })
  if (c.path === '/api/lab-reports/search' && c.method === 'POST')
    return json({ items: w.reports.filter((r) => r.accessionNo === c.body?.accessionNo).map((r) => ({ reportId: r.reportId, sourceName: r.sourceName, collectedOn: r.collectedOn, linked: alive(r) !== null })) })
  if (c.path === '/api/lab-result-imports') return c.method === 'GET' ? json({ items: w.imports }) : json(importResult(), 201)
  if (c.path === '/api/admin/lab-result-sources' && c.method === 'GET') return json({ items: w.sources })
  const m = /^\/api\/lab-reports\/([^/]+)(\/.*)?$/.exec(c.path)
  const r = m === null ? undefined : w.reports.find((x) => x.reportId === m[1])
  if (m !== null && r !== undefined) {
    if (m[2] === undefined) return json(detailBody(r, w.canReadValues))
    if (m[2] === '/link-preview') {
      const who = w.patients.find((p) => p.patientId === c.query.get('patientId'))
      return who === undefined ? problem(404, 'not-found') : json(previewBody(w, r, who))
    }
    if (m[2] === '/links' && c.method === 'POST') return linkReport(w, r, c.body ?? {})
    const u = /^\/links\/(\d+)\/unlink$/.exec(m[2])
    if (u !== null && c.method === 'POST') return unlinkReport(w, r, Number(u[1]), c.body ?? {})
  }
  if (c.path === '/api/patients/search') {
    const { patientNumber, nameKanaPrefix, birthDate } = (c.body ?? {}) as Record<string, string | undefined>
    const hit = w.patients.filter((p) => (patientNumber === undefined || Number(patientNumber) === Number(p.patientNumber)) && (nameKanaPrefix === undefined || kanaKey(p.nameKana).startsWith(kanaKey(nameKanaPrefix))) && (birthDate === undefined || p.birthDate === birthDate))
    return json({ results: hit, truncated: false })
  }
  const who = w.patients.find((p) => c.path === `/api/patients/${p.patientId}`)
  if (who !== undefined) return json(patientBody(who))
  if (c.path === '/api/reception/options') return json({ departments: [{ id: 'dep-1', name: '内科' }], physicians: [doctor, doctor2] })
  if (c.path === '/api/patients/correction-reviews/count') return json({ count: 0 })
  if (c.path === '/api/system/status') return json({ status: 'ok', instanceId: 'x', instanceCreatedAt: '2026-01-01T00:00:00Z', applicationVersion: '0' })
  return problem(404, 'not-found')
}

export function serve(w: World): Call[] {
  const calls: Call[] = []
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const [path = '', q = ''] = url.split('?')
    const call: Call = {
      method: init?.method ?? 'GET', path, url, query: new URLSearchParams(q),
      body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null, form: init?.body instanceof FormData ? init.body : null, signal: init?.signal ?? null,
    }
    calls.push(call)
    return (await w.on?.(call, () => reply(w, call))) ?? reply(w, call)
  }))
  return calls
}

/** 後で手で返す応答。 */
export function deferred() {
  let resolve!: (r: Response) => void
  let reject!: (e: unknown) => void
  const promise = new Promise<Response>((a, b) => {
    resolve = a
    reject = b
  })
  return {
    promise,
    resolve: async (r: Response) => {
      resolve(r)
      await settle()
    },
    lose: async () => {
      reject(new TypeError('Failed to fetch'))
      await settle()
    },
  }
}
export const settle = (ms = 30) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })

export const isDetail = (c: Call, id: string) => c.method === 'GET' && c.path === `/api/lab-reports/${id}`
export const isPreview = (c: Call, who?: Who) => c.path.endsWith('/link-preview') && (who === undefined || c.query.get('patientId') === who.patientId)
export const isLink = (c: Call) => c.method === 'POST' && c.path.endsWith('/links')
export const isUnlink = (c: Call) => c.method === 'POST' && c.path.endsWith('/unlink')
export const isImport = (c: Call) => c.method === 'POST' && c.path === '/api/lab-result-imports'
export const isList = (c: Call) => c.path === '/api/lab-reports/unmatched'
export const isCount = (c: Call) => c.path === '/api/lab-reports/unmatched/count'

// ---------- 画面の操作（推測の合わせ込みはここ） ----------

export function show(w: World, session: Session = clerk, patient: { patientId: string; accessReason: string | null } | null = null) {
  w.canReadValues = session.permissions.includes('record.history.read')
  const calls = serve(w)
  const view = render(<Workspace session={session} patient={patient as never} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  return { calls, view }
}
export const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, '')
export const screenText = () => squeeze(document.body.textContent)
export const main = () => screen.getByRole('main')
export const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
export const navText = () => squeeze(nav().textContent)
export const button = (name: string | RegExp, within_: HTMLElement = document.body) => within(within_).getByRole<HTMLButtonElement>('button', { name })
/** ブラウザの押し方と同じく、押したボタンにフォーカスを置いてから押す（窓を閉じた後にフォーカスが戻る先を確かめるため）。 */
export const press = async (name: string | RegExp, within_?: HTMLElement) => {
  const b = button(name, within_)
  b.focus()
  fireEvent.click(b)
  await settle()
}
/** 文が画面に出るまで待つ（空白を除いて照らす）。 */
export const seen = (text: string, where: () => string = screenText) => waitFor(() => expect(where()).toContain(squeeze(text)))
export const expectFocusKept = () => waitFor(() => expect(document.activeElement).not.toBe(document.body))

/** 一覧（LM1）を左の列から開く。 */
export async function openList() {
  fireEvent.click(await within(nav()).findByRole('button', { name: /^照合できなかった結果/ }))
  await screen.findByRole('heading', { name: /^照合できなかった結果/, level: 1 })
  await settle()
}
export async function openImport() {
  fireEvent.click(await within(nav()).findByRole('button', { name: '検査結果の取り込み' }))
  await screen.findByRole('heading', { name: '検査結果の取り込み', level: 1 })
  await settle()
}
export const rows = () => within(main()).queryAllByRole('row').filter((r) => within(r).queryAllByRole('columnheader').length === 0)
export function rowOf(accessionNo: string): HTMLElement {
  const hit = rows().filter((r) => r.textContent.includes(accessionNo))
  expect(hit, `受付番号 ${accessionNo} の行`).toHaveLength(1)
  return hit[0]!
}
/** 一覧の行を選び、［患者を選んで結び付ける］で LM2 を開く（中身は待たない）。 */
export async function pressLink(r: Report) {
  fireEvent.click(rowOf(r.accessionNo))
  await press('患者を選んで結び付ける', main())
}
export const linkHeading = () => screen.findByRole('heading', { name: /^検査結果を患者に結び付ける/, level: 1 })
export async function openLink(r: Report) {
  await openList()
  await pressLink(r)
  await linkHeading()
  await seen(r.accessionNo)
}
export const field = (name: RegExp) => within(main()).getByRole<HTMLInputElement>('textbox', { name })
export const kanaField = () => field(/^カナ/)
export const birthField = () => field(/^生年月日/)
export const numberField = () => field(/^患者ID/)
/** 検索の条件を入れて［探す］を押す（渡さない欄は空にする）。 */
export async function search(kana: string, birth = '') {
  fireEvent.change(numberField(), { target: { value: '' } })
  fireEvent.change(kanaField(), { target: { value: kana } })
  fireEvent.change(birthField(), { target: { value: birth } })
  await press('探す', main())
}
export async function choose(who: Who) {
  const hit = rows().filter((r) => within(r).queryByRole('button', { name: /この患者を選ぶ/ }) !== null && r.textContent.includes(numberOf(who)))
  expect(hit, `患者ID ${numberOf(who)} の検索の結果の行`).toHaveLength(1)
  await press(/この患者を選ぶ/, hit[0])
}
export async function searchAndChoose(who: Who) {
  await search(who.nameKana)
  await choose(who)
}
/** 比べた表の行（欄の名前で引く）。 */
export function compared(label: string): string[] {
  const table = within(main()).getAllByRole('table').find((t) => t.textContent.includes('比べた結果'))
  expect(table, '「比べた結果」のある表').toBeDefined()
  const row = within(table!).getAllByRole('row').find((r) => squeeze(r.children[0]?.textContent) === label)
  expect(row, `比べた表の「${label}」の行`).toBeDefined()
  return Array.from(row!.children).map((c) => squeeze(c.textContent))
}
export const orderRadio = (o: Order) => within(main()).getByRole<HTMLInputElement>('radio', { name: new RegExp(`${birthOf({ birthDate: o.serviceDate })}.*の指示`) })
export const noOrderRadio = () => within(main()).getByRole<HTMLInputElement>('radio', { name: /指示を選ばずに結び付ける/ })
export const reviewerField = () => within(main()).queryByRole<HTMLSelectElement>('combobox', { name: /確認する医師/ })
/** 結び付ける理由の欄（違いがあるときの「違いがあっても結び付ける理由」と、前に取り消した患者の「結び付ける理由」の両方。13.6）。 */
export const linkReasonField = () => within(main()).queryByRole<HTMLTextAreaElement>('textbox', { name: /結び付ける理由/ })
export async function pick(radio: HTMLElement) {
  fireEvent.click(radio)
  await settle()
}
export async function chooseReviewer(d: Staff) {
  await waitFor(() => expect(reviewerField()).not.toBeNull())
  fireEvent.change(reviewerField()!, { target: { value: within(reviewerField()!).getByRole<HTMLOptionElement>('option', { name: new RegExp(d.displayName) }).value } })
  await settle()
}
export async function writeReason(text: string) {
  fireEvent.change(linkReasonField()!, { target: { value: text } })
  await settle()
}
export const confirmButton = () => button('内容を確かめて結び付ける', main())
export const linkDialog = () => screen.getByRole('dialog', { name: '検査結果を患者に結び付ける' })
export const unlinkDialog = () => screen.getByRole('dialog', { name: '結び付けを取り消す' })
export const noDialog = () => expect(screen.queryByRole('dialog')).toBeNull()

/** LM2 で、違いのある P1' を選び、指示と理由を入れて窓 LC1 を開く。 */
export async function toLinkDialog(reason = '検査会社に電話で確かめた') {
  await searchAndChoose(p1b)
  await pick(orderRadio(order1))
  await writeReason(reason)
  await press('内容を確かめて結び付ける', main())
  return linkDialog()
}
export async function openReport(r: Report) {
  await openList()
  await openByAccession(r)
}
/** 受付番号から報告（LM3）を開く。 */
export async function openByAccession(r: Report) {
  fireEvent.change(field(/受付番号/), { target: { value: r.accessionNo } })
  await press('開く', main())
}
export const reportHeading = () => screen.findByRole('heading', { name: /^検査結果の報告/, level: 1 })
export async function toUnlinkDialog(reason?: string) {
  await press('結び付けを取り消す', main())
  if (reason !== undefined) fireEvent.change(unlinkReason(), { target: { value: reason } })
  await settle()
  return unlinkDialog()
}
export const unlinkReason = () => within(unlinkDialog()).getByRole<HTMLTextAreaElement>('textbox', { name: /理由/ })
export const banner = () => screen.getByRole('region', { name: '開いている患者' })

/** ブラウザに残るもの（URL・履歴の状態・保存領域）の文字。 */
export const kept = () => JSON.stringify([location.href, history.state, { ...localStorage }, { ...sessionStorage }])

// ---------- 継続管理の作業（K2） ----------

export const careTask = (who: Who): Json => ({
  taskId: 't-lab', version: 5, kind: 'missed_lab_follow_up', status: 'open',
  patient: { patientKey: { system: 'https://example.invalid/sid', value: numberOf(who) }, readable: true, unreadableReason: null, name: who.name, kana: who.nameKana, birthDate: who.birthDate, age: who.age, gender: who.sex, sourceState: 'readable' },
  triggers: [{ text: '検査の日（2026/11/25）から28日たって、結び付いた結果がない（14日以上の条件）' }], lastVisitDate: '2026-11-25', lastAppointment: null, assignee: null, contactCount: 0, lastContactResult: null,
  matchState: 'matching', matchStateText: null, matchStateAsOf: '2026-12-22', createdAt: '2026-12-10T00:00:00Z', labReasonsResolved: false, uncoveredOrderCount: 0, otherOpenTasks: [], phone: '000-0000-0002', serverToday: '2026-12-23',
  appointments: [], assignments: [], contacts: [], enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: other }, outcome: null, closedAt: null, closedBy: null, closeNote: null,
  labReadable: true, labUnreadableReason: null, labOrders: [{ orderedOn: '2026-11-25', due: 'dated', basisDate: '2026-11-25', elapsedDays: 28, state: 'no_result', coverage: 'in_task', linkedCollectedOn: null }], resultsWithoutOrderCount: 0,
})
/** 継続管理の口の既定の応答（作業は1つ）。World.on から呼ぶ。 */
export function careReply(c: Call, who: Who): Response | undefined {
  if (!c.path.startsWith('/api/care/')) return undefined
  if (c.path === '/api/care/conditions') return json({ sourceKind: 'zero', repickAfterCloseDays: null, conditions: [], limitations: [], enrollmentsToCheckCount: 0 })
  if (c.path === '/api/care/extraction-runs') return json({ runId: 'r-1', outcome: 'completed' })
  if (c.path === '/api/care/tasks') return json({ items: [careTask(who)], stillMatchingAfterClose: [], enrollmentsToCheck: [], lastRun: { runAt: '2026-12-22T09:12:00+09:00' }, ranToday: true })
  if (c.path === '/api/care/tasks/t-lab') return json(careTask(who))
  return json({ items: [] })
}
export async function openCareTask() {
  fireEvent.click(await within(nav()).findByRole('button', { name: '継続管理（対応候補）' }))
  const row = (await within(main()).findAllByRole('row')).find((r) => r.textContent.includes('検査の結果なし'))
  expect(row, '継続管理の一覧の作業の行').toBeDefined()
  fireEvent.click(row!)
  fireEvent.keyDown(row!, { key: 'Enter' })
  await screen.findByRole('region', { name: 'この作業の患者' })
}

// ---------- 偽のサーバー自身の試験（このファイルを直接流すときだけ。ほかの試験が読み込んだときは足さない） ----------

if (expect.getState().testPath?.endsWith('testkit.test.tsx') === true)
  describe('試験の部品：偽のサーバーが、結び付けの決まり（7.5・7.6）のとおりに答える', () => {
    it('同じ requestId の送り直しは二重に記録しない。中身が違えば 409。先に結び付いていれば 409。取り消すと未結び付けに戻る', async () => {
      const w = world()
      serve(w)
      const post = async (path: string, body: Json) => {
        const r = await fetch(path, { method: 'POST', body: JSON.stringify(body) })
        return [r.status, ((await r.json()) as Json).type]
      }
      const body = { requestId: 'q-1', patientId: 'p-2', expectedDemographicsVersionId: 'ver-p-2-1', labOrderId: order1.labOrderId, reviewerStaffId: null, expectedLinkNo: 1, reason: '確かめた' }
      const links = '/api/lab-reports/r-mixed/links'
      expect(await post(links, { ...body, reason: null })).toEqual([400, 'urn:zero:problem:link-reason-required'])
      expect((await post(links, body))[0]).toBe(201)
      expect((await post(links, body))[0]).toBe(200)
      expect(await post(links, { ...body, patientId: 'p-1' })).toEqual([409, 'urn:zero:problem:request-id-reused'])
      expect(await post(links, { ...body, requestId: 'q-2', expectedLinkNo: 2 })).toEqual([409, 'urn:zero:problem:lab-report-already-linked'])
      expect(w.reports.find((r) => r.reportId === 'r-mixed')!.links).toHaveLength(1)
      expect(counts(w)).toEqual({ totalCount: 3, urgentCount: 1 })
      expect(await post(`${links}/1/unlink`, { requestId: 'q-3', patientId: 'p-1', reason: 'x' })).toEqual([409, 'urn:zero:problem:lab-result-context-mismatch'])
      expect((await post(`${links}/1/unlink`, { requestId: 'q-4', patientId: 'p-2', reason: 'x' }))[0]).toBe(200)
      expect(counts(w)).toEqual({ totalCount: 4, urgentCount: 1 })
      vi.unstubAllGlobals()
    })
    it('別の報告で取り消した同じ検体（#1133）：並べに出て、知らせた取消の ID が違えば理由があっても 409、同じでも理由がなければ 400、両方あれば 201', async () => {
      const a = report('r-a', 'K-A-0001', fileOf(p3), { links: [link(p3, { unlink: unlink() })] })
      const x = report('r-x', 'K-X-0002', fileOf(p3))
      const w = world({ reports: [a, x] })
      serve(w)
      const post = async (body: Json) => {
        const r = await fetch('/api/lab-reports/r-x/links', { method: 'POST', body: JSON.stringify(body) })
        return [r.status, ((await r.json()) as Json).type]
      }
      const body = { requestId: 'q-1', patientId: 'p-3', expectedDemographicsVersionId: 'ver-p-3-1', labOrderId: null, reviewerStaffId: 'd-1', expectedLinkNo: 1, reason: '確かめた' }
      expect(sameSpecimenUnlinks(w, x, p3)).toMatchObject([{ linkId: 'lk-r-a-1', sameCollectedOn: true, sameOrder: false, nowLinkedToThisPatient: false }])
      expect(sameSpecimenUnlinks(w, x, p1)).toEqual([])
      expect(sameSpecimenUnlinks(w, { ...x, collectedOn: '2026-12-20' }, p3)).toEqual([])
      for (const ids of [undefined, null, [], ['lk-r-a-2'], ['lk-r-a-1', 'lk-r-a-2']]) expect(await post({ ...body, sameSpecimenUnlinkIds: ids })).toEqual([409, 'urn:zero:problem:same-specimen-unlinks-changed'])
      expect(await post({ ...body, reason: null, sameSpecimenUnlinkIds: ['lk-r-a-1'] })).toEqual([400, 'urn:zero:problem:link-reason-required'])
      expect(x.links).toHaveLength(0)
      expect((await post({ ...body, sameSpecimenUnlinkIds: ['lk-r-a-1'] }))[0]).toBe(201)
      vi.unstubAllGlobals()
    })
  })
