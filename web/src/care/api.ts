// 継続管理の API（docs/specs/care-followup.md 8節・12.11）を呼ぶ口と、応答の形。
// 応答は使う項目だけを確かめて型にする。患者の鍵（patientKey）は本文に入れ、URL に出さない（8.1節の注）。URL に入るのは作業・台帳・試みの ID だけ。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult } from '../patients/api'

export type PatientKey = { readonly system: string; readonly value: string }

/** 連携元の患者の表示。readable=false のときは患者IDと読めなかった理由だけ（氏名を推し量って出さない。5.3節）。 */
export type CarePatient = {
  readonly patientKey: PatientKey
  readonly readable: boolean
  readonly unreadableReason: string | null
  readonly name: string | null
  readonly kana: string | null
  readonly birthDate: string | null
  readonly age: number | null
  readonly gender: string | null
  readonly sourceState: string | null
}

export type CareStaff = { readonly staffId: string; readonly displayName: string | null }
export type Assignee = CareStaff & { readonly valid: boolean; readonly isCurrentUser: boolean }

export type CareAppointment = {
  readonly appointmentRef: string
  readonly date: string
  /** 開始の日時（日本時間のオフセットつき）。ないときは日付だけを出す。 */
  readonly start: string | null
  readonly status: string
  readonly cancelReason: string | null
  readonly fulfilledWithoutVisit: boolean
}

/** 同じ患者の、もう一方の種類の開いた作業（missed-lab-follow-up.md 7.2）。 */
export type OtherOpenTask = { readonly taskId: string; readonly kind: string; readonly assignee: Assignee | null }

/** 検査の指示1件（7.2 の labOrders[]）。検査の名前・値は応答にないし、あっても読まない（LM-4）。 */
export type LabOrder = {
  readonly orderedOn: string | null
  readonly due: string | null
  readonly basisDate: string | null
  readonly elapsedDays: number | null
  readonly state: string
  readonly coverage: string
  readonly linkedCollectedOn: string | null
}

export type TaskRow = {
  readonly taskId: string
  readonly version: number
  /** 作業の種類の符号（受診中断・検査の結果なし）。 */
  readonly kind: string
  readonly status: string
  readonly patient: CarePatient
  readonly triggers: readonly string[]
  /** 理由ごとの基準の日（triggers と同じ順）。 */
  readonly triggerDates: readonly (string | null)[]
  readonly lastVisitDate: string | null
  readonly lastAppointment: CareAppointment | null
  readonly assignee: Assignee | null
  readonly contactCount: number
  readonly lastContactResult: string | null
  readonly matchState: string | null
  readonly matchStateText: string | null
  /** 印を付けた抽出の基準日。 */
  readonly matchStateAsOf: string | null
  /** 理由の外の、いま当たる指示の数と、理由の指示がすべて済んだか（検査の結果なしの作業だけ。最後の抽出のもの）。 */
  readonly uncoveredOrderCount: number | null
  readonly labReasonsResolved: boolean | null
  readonly otherOpenTasks: readonly OtherOpenTask[]
  readonly createdAt: string
  readonly closedAt: string | null
  readonly outcome: string | null
}

export type StillMatchingRow = {
  readonly enrollmentId: string
  readonly patientKey: PatientKey
  readonly patient: CarePatient | null
  readonly kind: string
  readonly closedTaskId: string
  readonly closedStatus: string
  readonly closedOutcome: string | null
  readonly closedAt: string | null
  readonly text: string
}

export type CheckRow = {
  readonly enrollmentId: string
  readonly version: number
  readonly patientKey: PatientKey
  readonly state: string
  readonly stateText: string
  readonly sinceDate: string | null
  readonly startedAt: string | null
  readonly primaryStaff: CareStaff | null
  /** この患者の開いた作業のすべて（種類ごとに1つ）。 */
  readonly openTasks: readonly { readonly taskId: string; readonly kind: string }[]
}

export type TaskList = {
  readonly items: readonly TaskRow[]
  /** 絞り込みごとの件数（開いている作業の読みだけ）。 */
  readonly counts: { readonly all: number; readonly unassigned: number; readonly mine: number } | null
  readonly stillMatching: readonly StillMatchingRow[]
  readonly toCheck: readonly CheckRow[]
  readonly lastRunAt: string | null
  readonly lastRunOutcome: string | null
  readonly ranToday: boolean
}

export type Condition = { readonly kind: string | null; readonly name: string | null; readonly text: string; readonly inUse: boolean; readonly source: string }
export type Conditions = {
  readonly sourceConfigured: boolean
  readonly sourceKind: string | null
  readonly conditions: readonly Condition[]
  readonly limitations: readonly string[]
  readonly toCheckCount: number | null
  /** 対応済みにした後の拾い直しの日数。使っていなければ null。 */
  readonly repickAfterCloseDays: number | null
}

export type ContactEntry = {
  readonly attemptId: string
  readonly attemptedAt: string
  readonly method: string
  readonly result: string
  readonly note: string | null
  readonly recordedAt: string
  readonly recordedBy: CareStaff | null
  readonly retraction: { readonly reason: string; readonly recordedAt: string; readonly recordedBy: CareStaff | null } | null
}

export type AssignmentEntry = {
  readonly kind: string
  readonly from: CareStaff | null
  readonly to: CareStaff | null
  readonly memo: string | null
  readonly changedAt: string
  readonly changedBy: CareStaff | null
}

export type TaskDetail = TaskRow & {
  readonly phone: string | null
  readonly appointments: readonly CareAppointment[]
  readonly assignments: readonly AssignmentEntry[]
  readonly contacts: readonly ContactEntry[]
  readonly enrollment: { readonly enrollmentId: string; readonly version: number; readonly status: string; readonly primaryStaff: CareStaff | null } | null
  readonly cancelReason: string | null
  readonly outcomeAppointmentRef: string | null
  readonly closedBy: CareStaff | null
  readonly closeNote: string | null
  /** サーバーの今日（日本時間）。予約の候補（今日以後）を画面の時計で決めない。 */
  readonly serverToday: string | null
  /** 検査を読めたか（検査の結果なしの作業だけ。ほかの種類・値がないときは null で、読めたとは扱わない）。 */
  readonly labReadable: boolean | null
  readonly labUnreadableReason: string | null
  readonly labOrders: readonly LabOrder[] | null
  /** 指示を選ばずに結び付けた結果の数。null は読んでいない（0件ではない）。 */
  readonly resultsWithoutOrderCount: number | null
}

export type StaffCandidate = { readonly staffId: string; readonly displayName: string; readonly roles: readonly string[]; readonly isCurrentUser: boolean }

// ---- 形の確かめ ----

type Obj = Record<string, unknown>
const bad = (what: string): never => {
  throw new UnexpectedResponseError(`継続管理の応答の形が違います（${what}）`)
}
const obj = (v: unknown, what: string): Obj => (typeof v === 'object' && v !== null && !Array.isArray(v) ? (v as Obj) : bad(what))
const str = (v: unknown, what: string): string => (typeof v === 'string' ? v : bad(what))
const strOrNull = (v: unknown): string | null => (typeof v === 'string' ? v : null)
const num = (v: unknown, what: string): number => (typeof v === 'number' ? v : bad(what))
const numOrNull = (v: unknown): number | null => (typeof v === 'number' ? v : null)
const arr = (v: unknown): readonly unknown[] => (Array.isArray(v) ? v : [])

function parseKey(v: unknown): PatientKey {
  const o = obj(v, 'patientKey')
  return { system: str(o.system, 'patientKey.system'), value: str(o.value, 'patientKey.value') }
}

function parsePatient(v: unknown): CarePatient {
  const o = obj(v, 'patient')
  if (typeof o.readable !== 'boolean') bad('patient.readable')
  const readable = o.readable === true
  return {
    patientKey: parseKey(o.patientKey),
    readable,
    unreadableReason: readable ? null : strOrNull(o.unreadableReason),
    // 読めないときは、項目があっても氏名などを使わない（別の人の情報を出さない。6.7節）。
    name: readable ? strOrNull(o.name) : null,
    kana: readable ? strOrNull(o.kana) : null,
    birthDate: readable ? strOrNull(o.birthDate) : null,
    age: readable && typeof o.age === 'number' ? o.age : null,
    gender: readable ? strOrNull(o.gender) : null,
    sourceState: readable ? strOrNull(o.sourceState) : null,
  }
}

function parseStaff(v: unknown): CareStaff | null {
  if (v === null || v === undefined) return null
  const o = obj(v, 'staff')
  return { staffId: str(o.staffId, 'staffId'), displayName: strOrNull(o.displayName) }
}

function parseAssignee(v: unknown): Assignee | null {
  if (v === null || v === undefined) return null
  const a = obj(v, 'assignee')
  return { staffId: str(a.staffId, 'assignee.staffId'), displayName: strOrNull(a.displayName), valid: a.valid !== false, isCurrentUser: a.isCurrentUser === true }
}

function parseLabOrder(v: unknown): LabOrder {
  const o = obj(v, 'labOrder')
  return {
    orderedOn: strOrNull(o.orderedOn),
    due: strOrNull(o.due),
    basisDate: strOrNull(o.basisDate),
    elapsedDays: numOrNull(o.elapsedDays),
    state: str(o.state, 'labOrder.state'),
    coverage: str(o.coverage, 'labOrder.coverage'),
    linkedCollectedOn: strOrNull(o.linkedCollectedOn),
  }
}

function parseAppointment(v: unknown): CareAppointment {
  const o = obj(v, 'appointment')
  return {
    appointmentRef: str(o.appointmentRef, 'appointmentRef'),
    date: str(o.date, 'appointment.date'),
    start: strOrNull(o.start),
    status: str(o.status, 'appointment.status'),
    cancelReason: strOrNull(o.cancelReason),
    fulfilledWithoutVisit: o.fulfilledWithoutVisit === true,
  }
}

function parseRow(v: unknown): TaskRow {
  const o = obj(v, 'task')
  const assignee = o.assignee === null || o.assignee === undefined ? null : obj(o.assignee, 'assignee')
  return {
    taskId: str(o.taskId, 'taskId'),
    version: num(o.version, 'version'),
    kind: str(o.kind, 'kind'),
    status: str(o.status, 'status'),
    patient: parsePatient(o.patient),
    triggers: arr(o.triggers).map((t) => str(obj(t, 'trigger').text, 'trigger.text')),
    triggerDates: arr(o.triggers).map((t) => strOrNull(obj(t, 'trigger').referenceDate)),
    lastVisitDate: strOrNull(o.lastVisitDate),
    lastAppointment: o.lastAppointment === null || o.lastAppointment === undefined ? null : parseAppointment(o.lastAppointment),
    assignee:
      assignee === null
        ? null
        : { staffId: str(assignee.staffId, 'assignee.staffId'), displayName: strOrNull(assignee.displayName), valid: assignee.valid === true, isCurrentUser: assignee.isCurrentUser === true },
    contactCount: typeof o.contactCount === 'number' ? o.contactCount : 0,
    lastContactResult: strOrNull(o.lastContactResult),
    matchState: strOrNull(o.matchState),
    matchStateText: strOrNull(o.matchStateText),
    matchStateAsOf: strOrNull(o.matchStateAsOf),
    uncoveredOrderCount: numOrNull(o.uncoveredOrderCount),
    labReasonsResolved: typeof o.labReasonsResolved === 'boolean' ? o.labReasonsResolved : null,
    otherOpenTasks: arr(o.otherOpenTasks).map((t) => {
      const x = obj(t, 'otherOpenTask')
      return { taskId: str(x.taskId, 'otherOpenTask.taskId'), kind: str(x.kind, 'otherOpenTask.kind'), assignee: parseAssignee(x.assignee) }
    }),
    createdAt: str(o.createdAt, 'createdAt'),
    closedAt: strOrNull(o.closedAt),
    outcome: strOrNull(o.outcome),
  }
}

export function parseList(v: unknown): TaskList {
  const o = obj(v, 'list')
  const counts = o.counts === null || o.counts === undefined ? null : obj(o.counts, 'counts')
  const lastRun = o.lastRun === null || o.lastRun === undefined ? null : obj(o.lastRun, 'lastRun')
  return {
    items: arr(o.items).map(parseRow),
    counts: counts === null ? null : { all: num(counts.all, 'counts.all'), unassigned: num(counts.unassigned, 'counts.unassigned'), mine: num(counts.mine, 'counts.mine') },
    stillMatching: arr(o.stillMatchingAfterClose).map((r) => {
      const s = obj(r, 'stillMatching')
      return {
        enrollmentId: str(s.enrollmentId, 'stillMatching.enrollmentId'),
        patientKey: parseKey(s.patientKey),
        patient: s.patient === null || s.patient === undefined ? null : parsePatient(s.patient),
        kind: str(s.kind, 'stillMatching.kind'),
        closedTaskId: str(s.closedTaskId, 'closedTaskId'),
        closedStatus: str(s.closedStatus, 'closedStatus'),
        closedOutcome: strOrNull(s.closedOutcome),
        closedAt: strOrNull(s.closedAt),
        text: str(s.text, 'stillMatching.text'),
      }
    }),
    toCheck: arr(o.enrollmentsToCheck).map((r) => {
      const c = obj(r, 'toCheck')
      return {
        enrollmentId: str(c.enrollmentId, 'toCheck.enrollmentId'),
        version: num(c.version, 'toCheck.version'),
        patientKey: parseKey(c.patientKey),
        state: str(c.state, 'toCheck.state'),
        stateText: str(c.stateText, 'toCheck.stateText'),
        sinceDate: strOrNull(c.sinceDate),
        startedAt: strOrNull(c.startedAt),
        primaryStaff: parseStaff(c.primaryStaff),
        openTasks: arr(c.openTasks).map((t) => {
          const x = obj(t, 'openTask')
          return { taskId: str(x.taskId, 'openTask.taskId'), kind: str(x.kind, 'openTask.kind') }
        }),
      }
    }),
    lastRunAt: lastRun === null ? null : strOrNull(lastRun.runAt),
    lastRunOutcome: lastRun === null ? null : strOrNull(lastRun.outcome),
    ranToday: o.ranToday === true,
  }
}

export function parseConditions(v: unknown): Conditions {
  const o = obj(v, 'conditions')
  return {
    sourceConfigured: o.sourceConfigured !== false,
    sourceKind: strOrNull(o.sourceKind),
    conditions: arr(o.conditions).map((c) => {
      const x = obj(c, 'condition')
      return { kind: strOrNull(x.kind), name: strOrNull(x.name), text: str(x.text, 'condition.text'), inUse: x.inUse === true, source: strOrNull(x.source) ?? 'default' }
    }),
    limitations: arr(o.limitations).map((l) => str(l, 'limitation')),
    toCheckCount: typeof o.enrollmentsToCheckCount === 'number' ? o.enrollmentsToCheckCount : null,
    repickAfterCloseDays: numOrNull(o.repickAfterCloseDays),
  }
}

export function parseDetail(v: unknown): TaskDetail {
  const o = obj(v, 'detail')
  const enrollment = o.enrollment === null || o.enrollment === undefined ? null : obj(o.enrollment, 'enrollment')
  return {
    ...parseRow(v),
    phone: strOrNull(o.phone),
    appointments: arr(o.appointments).map(parseAppointment),
    assignments: arr(o.assignments).map((a) => {
      const x = obj(a, 'assignment')
      return { kind: str(x.kind, 'assignment.kind'), from: parseStaff(x.from), to: parseStaff(x.to), memo: strOrNull(x.memo), changedAt: str(x.changedAt, 'changedAt'), changedBy: parseStaff(x.changedBy) }
    }),
    contacts: arr(o.contacts).map((c) => {
      const x = obj(c, 'contact')
      const r = x.retraction === null || x.retraction === undefined ? null : obj(x.retraction, 'retraction')
      return {
        attemptId: str(x.attemptId, 'attemptId'),
        attemptedAt: str(x.attemptedAt, 'attemptedAt'),
        method: str(x.method, 'method'),
        result: str(x.result, 'result'),
        note: strOrNull(x.note),
        recordedAt: str(x.recordedAt, 'recordedAt'),
        recordedBy: parseStaff(x.recordedBy),
        retraction: r === null ? null : { reason: str(r.reason, 'retraction.reason'), recordedAt: str(r.recordedAt, 'retraction.recordedAt'), recordedBy: parseStaff(r.recordedBy) },
      }
    }),
    enrollment:
      enrollment === null
        ? null
        : {
            enrollmentId: str(enrollment.enrollmentId, 'enrollment.enrollmentId'),
            version: num(enrollment.version, 'enrollment.version'),
            status: str(enrollment.status, 'enrollment.status'),
            primaryStaff: parseStaff(enrollment.primaryStaff),
          },
    cancelReason: strOrNull(o.cancelReason),
    outcomeAppointmentRef: strOrNull(o.outcomeAppointmentRef),
    closedBy: parseStaff(o.closedBy),
    closeNote: strOrNull(o.closeNote),
    serverToday: strOrNull(o.serverToday),
    labReadable: typeof o.labReadable === 'boolean' ? o.labReadable : null,
    labUnreadableReason: strOrNull(o.labUnreadableReason),
    labOrders: Array.isArray(o.labOrders) ? o.labOrders.map(parseLabOrder) : null,
    resultsWithoutOrderCount: numOrNull(o.resultsWithoutOrderCount),
  }
}

function parseCandidates(v: unknown): StaffCandidate[] {
  const rows = Array.isArray(v) ? v : arr(obj(v, 'candidates').items)
  return rows.map((r) => {
    const o = obj(r, 'candidate')
    const roles = Array.isArray(o.roles) ? o.roles.filter((x): x is string => typeof x === 'string') : typeof o.roles === 'string' ? [o.roles] : []
    // 利用者ID（ログインに使う値）は、応答に混じっていても読まない（PR #581 の申し送り）。
    return { staffId: str(o.staffId, 'candidate.staffId'), displayName: str(o.displayName, 'candidate.displayName'), roles, isCurrentUser: o.isCurrentUser === true }
  })
}

// ---- 呼ぶ口 ----

export type ListFilter = 'all' | 'unassigned' | 'mine' | 'closed'

export function runExtraction(): Promise<ApiResult<null>> {
  return call('POST', '/api/care/extraction-runs', () => null, {})
}

export function fetchConditions(): Promise<ApiResult<Conditions>> {
  return call('GET', '/api/care/conditions', parseConditions)
}

export function fetchTasks(filter: ListFilter, closedFrom: string | null): Promise<ApiResult<TaskList>> {
  const query =
    filter === 'closed'
      ? `state=closed${closedFrom === null ? '' : `&from=${closedFrom}`}`
      : `state=open${filter === 'unassigned' ? '&assignee=none' : filter === 'mine' ? '&assignee=me' : ''}`
  return call('GET', `/api/care/tasks?${query}`, parseList)
}

export function fetchTask(taskId: string): Promise<ApiResult<TaskDetail>> {
  return call('GET', `/api/care/tasks/${encodeURIComponent(taskId)}`, parseDetail)
}

export function fetchStaffCandidates(): Promise<ApiResult<StaffCandidate[]>> {
  return call('GET', '/api/care/staff-candidates', parseCandidates)
}

const ignore = () => null
const path = (taskId: string, rest: string) => `/api/care/tasks/${encodeURIComponent(taskId)}/${rest}`

export function assignTask(taskId: string, body: { patientKey: PatientKey; expectedVersion: number; toStaffId: string; memo?: string }): Promise<ApiResult<null>> {
  return call('POST', path(taskId, 'assignment'), ignore, body)
}

export type ContactBody = { patientKey: PatientKey; clientRequestId: string; attemptedAt: string; method: string; result: string; note?: string }
export function recordContact(taskId: string, body: ContactBody): Promise<ApiResult<null>> {
  return call('POST', path(taskId, 'contacts'), ignore, body)
}

export function retractContact(taskId: string, attemptId: string, body: { patientKey: PatientKey; clientRequestId: string; reason: string }): Promise<ApiResult<null>> {
  return call('POST', path(taskId, `contacts/${encodeURIComponent(attemptId)}/retraction`), ignore, body)
}

export type CloseBody = {
  patientKey: PatientKey
  expectedVersion: number
  outcome: string
  appointmentRef?: string
  note?: string
  endEnrollment?: { expectedVersion: number }
}
export function closeTask(taskId: string, body: CloseBody): Promise<ApiResult<null>> {
  return call('POST', path(taskId, 'close'), ignore, body)
}

export function cancelTask(taskId: string, body: { patientKey: PatientKey; expectedVersion: number; reason: string; note?: string }): Promise<ApiResult<null>> {
  return call('POST', path(taskId, 'cancel'), ignore, body)
}

export function endEnrollment(enrollmentId: string, body: { patientKey: PatientKey; expectedVersion: number; reason: string; note?: string }): Promise<ApiResult<null>> {
  return call('POST', `/api/care/enrollments/${encodeURIComponent(enrollmentId)}/end`, ignore, body)
}
