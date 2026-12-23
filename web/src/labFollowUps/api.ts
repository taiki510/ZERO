// 検査結果への対応の API（docs/specs/lab-result-followups.md 7節）を呼ぶ口。応答は使う項目だけを確かめて型にする。
// 応答の先頭の patientId は、ここでは照らさない（照らす相手は画面が開いている患者。画面の側で照らす。FS-1）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function rec(value: unknown): Record<string, unknown> {
  if (!isRecord(value)) throw new UnexpectedResponseError('応答の形が違います')
  return value
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

const optStr = (value: unknown): string | null => (typeof value === 'string' ? value : null)

function staff(value: unknown): StaffRef | null {
  if (!isRecord(value)) return null
  return { staffId: str(value.staffId, '職員ID'), displayName: optStr(value.displayName) }
}

const list = (value: unknown): unknown[] => (Array.isArray(value) ? value : [])

/** 状態（6.1）。知らない値はそのまま持ち、画面は「不明な状態（値）」と出す（13.5）。 */
export type FollowUpState = 'pending' | 'unreached' | 'completed' | 'withdrawn' | 'stopped_by_unlink' | string

export type FollowUpAction = {
  readonly actionId: string
  readonly entryKind: string
  readonly occurredAt: string | null
  readonly method: string | null
  readonly result: string | null
  readonly note: string | null
  readonly recordedBy: StaffRef | null
  readonly recordedAt: string | null
  readonly retraction: { readonly note: string | null; readonly recordedBy: StaffRef | null; readonly recordedAt: string | null } | null
}

export type CorrectionValue = { readonly itemName: string; readonly beforeValue: string | null; readonly afterValue: string; readonly unit: string; readonly resultId: string }

export type FollowUpDetail = {
  readonly patientId: string
  readonly followUpId: string
  readonly code: string
  readonly name: string
  readonly assigneeRole: string
  readonly memo: string | null
  readonly instructedBy: StaffRef | null
  readonly instructedAt: string
  readonly collectedOn: string | null
  readonly sourceName: string | null
  readonly itemNames: string | null
  readonly state: FollowUpState
  readonly attemptCount: number
  readonly completion: { readonly occurredAt: string | null; readonly method: string | null } | null
  readonly withdrawal: { readonly withdrawnAt: string | null; readonly reason: string | null } | null
  readonly linkUnlinked: { readonly unlinkedAt: string | null; readonly unlinkedBy: StaffRef | null; readonly reason: string | null } | null
  readonly correctionMark: { readonly correctionId: string; readonly importedAt: string; readonly changedItemNames: readonly string[] } | null
  readonly blockedCorrection: { readonly rejectionId: string | null; readonly reason: string; readonly identitySuspect: boolean; readonly acknowledged: boolean } | null
  readonly reportReviewState: string | null
  readonly contactedPatient: boolean | null
  readonly unlinkAcked: boolean
  readonly correctionValuesWithheld: boolean
  readonly correctionValues: readonly CorrectionValue[]
  /**
   * 報告の今の値の ID の全部（7.4 の correctionValues.currentResultIds）。訂正の印の確かめ（6.6 の4）は、これをそのまま送る。
   * 値の並べ（correctionValues）は変わった項目だけなので、そこから ID を作ると一部の項目だけが訂正された報告で 409 になる（PR #940 の M1・S1）。
   */
  readonly currentResultIds: readonly string[]
  readonly actions: readonly FollowUpAction[]
}

function action(value: unknown): FollowUpAction {
  const a = rec(value)
  const x = isRecord(a.retraction) ? a.retraction : null
  return {
    actionId: str(a.actionId, '記録の ID'),
    entryKind: str(a.entryKind, '記録の種類'),
    occurredAt: optStr(a.occurredAt),
    method: optStr(a.method),
    result: optStr(a.result),
    note: optStr(a.note),
    recordedBy: staff(a.recordedBy),
    recordedAt: optStr(a.recordedAt),
    retraction: x ? { note: optStr(x.note), recordedBy: staff(x.recordedBy), recordedAt: optStr(x.recordedAt) } : null,
  }
}

export function parseDetail(value: unknown): FollowUpDetail {
  const b = rec(value)
  const unlinked = isRecord(b.linkUnlinked) ? b.linkUnlinked : null
  const withdrawal = isRecord(b.withdrawal) ? b.withdrawal : null
  const completion = isRecord(b.completion) ? b.completion : null
  const mark = isRecord(b.correctionMark) ? b.correctionMark : null
  const blocked = isRecord(b.blockedCorrection) ? b.blockedCorrection : null
  const values = isRecord(b.correctionValues) ? list(b.correctionValues.items) : []
  const currentIds = isRecord(b.correctionValues) ? list(b.correctionValues.currentResultIds) : []
  return {
    patientId: str(b.patientId, '患者ID'),
    followUpId: str(b.followUpId, '指示の ID'),
    code: str(b.code, '種類'),
    name: str(b.name, '種類の名前'),
    assigneeRole: str(b.assigneeRole, '担当の職種'),
    memo: optStr(b.memo),
    instructedBy: staff(b.instructedBy),
    instructedAt: str(b.instructedAt, '指示の日時'),
    collectedOn: optStr(b.collectedOn),
    sourceName: optStr(b.sourceName),
    itemNames: optStr(b.itemNames),
    state: str(b.state, '状態'),
    attemptCount: typeof b.attemptCount === 'number' ? b.attemptCount : 0,
    completion: completion ? { occurredAt: optStr(completion.occurredAt), method: optStr(completion.method) } : null,
    withdrawal: withdrawal ? { withdrawnAt: optStr(withdrawal.withdrawnAt), reason: optStr(withdrawal.reason) } : null,
    linkUnlinked: unlinked ? { unlinkedAt: optStr(unlinked.unlinkedAt), unlinkedBy: staff(unlinked.unlinkedBy), reason: optStr(unlinked.reason) } : null,
    // 取り消された結び付けの指示では、印・確認の状態を応答が持っていても使わない（FS-5。6.6 の3。API も返さない）
    correctionMark:
      unlinked || !mark
        ? null
        : { correctionId: str(mark.correctionId, '訂正の ID'), importedAt: str(mark.importedAt, '取り込みの日時'), changedItemNames: list(mark.changedItemNames).map((n) => str(n, '項目の名前')) },
    blockedCorrection:
      unlinked || !blocked
        ? null
        : { rejectionId: optStr(blocked.rejectionId), reason: str(blocked.reason, '理由'), identitySuspect: blocked.identitySuspect === true, acknowledged: blocked.acknowledged === true },
    reportReviewState: unlinked ? null : optStr(b.reportReviewState),
    contactedPatient: typeof b.contactedPatient === 'boolean' ? b.contactedPatient : null,
    unlinkAcked: isRecord(b.unlinkAcked),
    // 真でない限り「値を出せる」と読まない：値の表は、応答に値の並べがあるときだけ作る（13.4 の6）
    correctionValuesWithheld: b.correctionValuesWithheld !== false,
    correctionValues: unlinked
      ? []
      : values.map((v) => {
          const r = rec(v)
          return { itemName: str(r.itemName, '項目の名前'), beforeValue: optStr(r.beforeValue), afterValue: str(r.afterValue, '値'), unit: optStr(r.unit) ?? '', resultId: str(r.resultId, '値の ID') }
        }),
    currentResultIds: unlinked ? [] : currentIds.map((v) => str(v, '値の ID')),
    actions: list(b.actions).map(action),
  }
}

const enc = encodeURIComponent

/** accessReason は、患者を開いたときに選んだ開く理由（検査結果の読み 7.1 と同じ。開いた患者の閲覧の記録に使う）。 */
export const getFollowUpDetail = (patientId: string, followUpId: string, accessReason: string | null = null): Promise<ApiResult<FollowUpDetail>> =>
  call('GET', `/api/patients/${enc(patientId)}/lab-followups/${enc(followUpId)}${accessReason !== null ? `?accessReason=${enc(accessReason)}` : ''}`, parseDetail)

/** 指示の並び（7.2。見出しの行の下の1行1指示）。 */
export type FollowUpSummary = { readonly followUpId: string; readonly name: string; readonly state: FollowUpState; readonly instructedAt: string; readonly linkUnlinked: boolean }

export type PatientFollowUps = { readonly patientId: string; readonly openCount: number; readonly items: readonly FollowUpSummary[] }

function parsePatientFollowUps(value: unknown): PatientFollowUps {
  const b = rec(value)
  const items = list(b.reports).flatMap((r) =>
    list(rec(r).followUps).map((x) => {
      const f = rec(x)
      return {
        followUpId: str(f.followUpId, '指示の ID'),
        name: str(f.name, '種類の名前'),
        state: str(f.state, '状態'),
        instructedAt: str(f.instructedAt, '指示の日時'),
        linkUnlinked: isRecord(f.linkUnlinked),
      }
    }),
  )
  return { patientId: str(b.patientId, '患者ID'), openCount: typeof b.openCount === 'number' ? b.openCount : 0, items }
}

export const getPatientFollowUps = (patientId: string, accessReason: string | null = null): Promise<ApiResult<PatientFollowUps>> =>
  call('GET', `/api/patients/${enc(patientId)}/lab-followups${accessReason !== null ? `?accessReason=${enc(accessReason)}` : ''}`, parsePatientFollowUps)

/** 書き込みの応答は使わない（成功の後に詳細を読み直す）。 */
const ignore = (): null => null

export type AttemptInput = { occurredAt: string; method: string; result: string; note: string }

export const recordAttempt = (followUpId: string, patientId: string, requestId: string, input: AttemptInput): Promise<ApiResult<null>> =>
  call('POST', `/api/lab-followups/${enc(followUpId)}/actions`, ignore, {
    requestId,
    patientId,
    entryKind: 'attempt',
    occurredAt: input.occurredAt,
    method: input.method,
    result: input.result,
    note: input.note === '' ? null : input.note,
  })

export const recordCompletion = (followUpId: string, patientId: string, requestId: string, occurredAt: string, method: string, note: string): Promise<ApiResult<null>> =>
  call('POST', `/api/lab-followups/${enc(followUpId)}/actions`, ignore, { requestId, patientId, entryKind: 'completion', occurredAt, method, note: note === '' ? null : note })

/** 誤記の印（6.5。entryKind = retraction）。理由（note）は必須。 */
export const recordRetraction = (followUpId: string, patientId: string, requestId: string, retractsActionId: string, note: string): Promise<ApiResult<null>> =>
  call('POST', `/api/lab-followups/${enc(followUpId)}/actions`, ignore, { requestId, patientId, entryKind: 'retraction', retractsActionId, note })

export const ackCorrection = (followUpId: string, patientId: string, requestId: string, correctionId: string, resultIds: readonly string[]): Promise<ApiResult<null>> =>
  call('POST', `/api/lab-followups/${enc(followUpId)}/correction-acks`, ignore, { requestId, patientId, correctionId, resultIds })

export const ackBlocked = (followUpId: string, patientId: string, requestId: string, rejectionId: string): Promise<ApiResult<null>> =>
  call('POST', `/api/lab-followups/${enc(followUpId)}/blocked-correction-acks`, ignore, { requestId, patientId, rejectionId })

/**
 * 取消の知らせに残っている確かめの記録が、誰のものか（6.7 の ackedBy）。this-request：この操作（送り直しを含む）。self-earlier：自分が別の操作で先に。
 * other-staff：別の職員が先に。応答になければ unknown（自分の記録とみなさない。メモが残っていないことがあるため）。
 */
export type UnlinkAckedBy = 'this-request' | 'self-earlier' | 'other-staff' | 'unknown'

const parseAckedBy = (value: unknown): UnlinkAckedBy => {
  const by = isRecord(value) ? value.ackedBy : undefined
  return by === 'this-request' || by === 'self-earlier' || by === 'other-staff' ? by : 'unknown'
}

export const ackUnlink = (followUpId: string, patientId: string, requestId: string, note: string): Promise<ApiResult<UnlinkAckedBy>> =>
  call('POST', `/api/lab-followups/${enc(followUpId)}/unlink-acks`, parseAckedBy, { requestId, patientId, note: note === '' ? null : note })
