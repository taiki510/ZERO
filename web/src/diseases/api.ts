// 病名の API（docs/specs/diseases.md 6・7節、diseases-ui.md 11.1 で足した項目）を呼ぶ口。API の形の正本は diseases.md 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文の patientId・encounterId は、いつも診察画面が開いた受付の値を呼び出し側が入れる（diseases-ui.md DU-1）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult, type StaffRef } from '../patients/api'
import { isEncounterStatus, type EncounterStatus } from '../reception/api'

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

function optStr(value: unknown): string | null {
  return typeof value === 'string' ? value : null
}

function num(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function bool(value: unknown, what: string): boolean {
  if (typeof value !== 'boolean') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

function staffRef(value: unknown): StaffRef {
  const r = rec(value)
  return { staffId: str(r.staffId, '職員ID'), displayName: typeof r.displayName === 'string' ? r.displayName : null }
}

export type Outcome = 'none' | 'cured' | 'discontinued' | 'transferred' | 'died'
export const outcomeOrder: readonly Outcome[] = ['none', 'cured', 'discontinued', 'transferred', 'died']

export type ChangeKind = 'added' | 'outcome' | 'updated' | 'corrected'

export type DiseaseAvailability = 'ok' | 'disease-unavailable' | 'modifier-unavailable' | 'release-outdated'

export type ModifierPosition = 'prefix' | 'suffix'

/** 病名（コード化はマスタの行の版と符号、未コード化は医師が書いた名前だけ）。 */
export type DiseaseNameView =
  | { readonly coded: true; readonly releaseId: string; readonly code: string; readonly claimCode: string; readonly name: string; readonly source: string | null; readonly version: string | null }
  | { readonly coded: false; readonly name: string }

export type ModifierView = {
  readonly releaseId: string
  readonly code: string
  readonly name: string
  readonly position: ModifierPosition
  readonly claimCode: string
  readonly source: string | null
  readonly version: string | null
}

/** 病名の版1件（一覧の行・版の履歴の行。diseases.md 6.4）。 */
export type DiseaseVersion = {
  readonly diseaseId: string
  readonly versionId: string
  readonly versionNumber: number
  readonly changeKind: ChangeKind
  readonly correctionReason: string | null
  readonly name: DiseaseNameView
  readonly modifiers: readonly ModifierView[]
  readonly displayName: string
  readonly startedOn: string
  readonly suspected: boolean
  readonly primary: boolean
  readonly outcome: Outcome
  readonly outcomeOn: string | null
  readonly finalizedBy: StaffRef
  readonly finalizedAt: string
  readonly encounterId: string
  readonly availability: DiseaseAvailability
  /** 一覧だけ：この受付で確定した版があるか。 */
  readonly changedInThisEncounter: boolean
  /** 一覧だけ：版の連なりで訂正した版のうち最大の番号（なければ null。diseases-ui.md 11.1 の2）。 */
  readonly lastCorrectedVersionNumber: number | null
}

/** 取消の区分（diseases.md 15.5.1）。 */
export type CancelCause = 'mixup' | 'other'

/** 取消の記録（一覧の cancelled の cancellation・版の履歴の cancellation。diseases.md 15.5.4）。取消した受付は ID だけで、日時を持たない。 */
export type Cancellation = {
  readonly cancelledAt: string
  readonly cancelledBy: StaffRef
  readonly cause: CancelCause
  readonly reason: string
  readonly cancelledVersionNumber: number
  readonly encounterId: string
}

/** 一覧の取消した病名の1件（diseases.md 15.5.4）。印（主病・疑い）は持たない（HZ-121）。 */
export type CancelledDisease = {
  readonly diseaseId: string
  readonly versionNumber: number
  readonly displayName: string
  readonly startedOn: string
  readonly outcome: Outcome
  readonly outcomeOn: string | null
  readonly cancellation: Cancellation
}

export type EncounterDiseases = {
  readonly encounterId: string
  readonly patientId: string
  readonly current: readonly DiseaseVersion[]
  /** 取消した病名（取消の日時の新しい順）。古い応答で無いときは空。 */
  readonly cancelled: readonly CancelledDisease[]
}
export type DiseaseHistory = {
  readonly encounterId: string
  readonly patientId: string
  readonly diseaseId: string
  readonly versions: readonly DiseaseVersion[]
  /** 取消した病名なら取消の記録（なければ null）。 */
  readonly cancellation: Cancellation | null
}

function outcome(value: unknown): Outcome {
  if (value === 'none' || value === 'cured' || value === 'discontinued' || value === 'transferred' || value === 'died') return value
  throw new UnexpectedResponseError('転帰の形が違います')
}

function changeKind(value: unknown): ChangeKind {
  if (value === 'added' || value === 'outcome' || value === 'updated' || value === 'corrected') return value
  throw new UnexpectedResponseError('変わり方の形が違います')
}

function availability(value: unknown): DiseaseAvailability {
  if (value === 'ok' || value === 'disease-unavailable' || value === 'modifier-unavailable' || value === 'release-outdated') return value
  throw new UnexpectedResponseError('マスタの印の形が違います')
}

function position(value: unknown): ModifierPosition {
  if (value === 'prefix' || value === 'suffix') return value
  throw new UnexpectedResponseError('修飾語の位置の形が違います')
}

function nameView(value: unknown): DiseaseNameView {
  const r = rec(value)
  if (r.coded === true) {
    return {
      coded: true,
      releaseId: str(r.releaseId, '病名の版'),
      code: str(r.code, '病名の符号'),
      claimCode: str(r.claimCode, '傷病名コード'),
      name: str(r.name, '病名'),
      source: optStr(r.source),
      version: optStr(r.version),
    }
  }
  if (r.coded === false) return { coded: false, name: str(r.name, '病名') }
  throw new UnexpectedResponseError('病名の形が違います')
}

export function parseVersion(value: unknown): DiseaseVersion {
  const r = rec(value)
  return {
    diseaseId: str(r.diseaseId, '病名ID'),
    versionId: str(r.versionId, '版ID'),
    versionNumber: num(r.versionNumber, '版'),
    changeKind: changeKind(r.changeKind),
    correctionReason: optStr(r.correctionReason),
    name: nameView(r.name),
    modifiers: list(r.modifiers).map((m) => {
      const x = rec(m)
      return {
        releaseId: str(x.releaseId, '修飾語の版'),
        code: str(x.code, '修飾語の符号'),
        name: str(x.name, '修飾語'),
        position: position(x.position),
        claimCode: str(x.claimCode, '修飾語コード'),
        source: optStr(x.source),
        version: optStr(x.version),
      }
    }),
    displayName: str(r.displayName, '表示名'),
    startedOn: str(r.startedOn, '開始日'),
    suspected: bool(r.suspected, '疑い'),
    primary: bool(r.primary, '主病'),
    outcome: outcome(r.outcome),
    outcomeOn: optStr(r.outcomeOn),
    finalizedBy: staffRef(r.finalizedBy),
    finalizedAt: str(r.finalizedAt, '確定日時'),
    encounterId: str(r.encounterId, '受付ID'),
    availability: availability(r.availability),
    changedInThisEncounter: r.changedInThisEncounter === true,
    lastCorrectedVersionNumber: typeof r.lastCorrectedVersionNumber === 'number' ? r.lastCorrectedVersionNumber : null,
  }
}

function cancelCause(value: unknown): CancelCause {
  if (value === 'mixup' || value === 'other') return value
  throw new UnexpectedResponseError('取消の区分の形が違います')
}

function parseCancellation(value: unknown): Cancellation {
  const r = rec(value)
  return {
    cancelledAt: str(r.cancelledAt, '取消の日時'),
    cancelledBy: staffRef(r.cancelledBy),
    cause: cancelCause(r.cause),
    reason: str(r.reason, '取消の理由'),
    cancelledVersionNumber: num(r.cancelledVersionNumber, '取り消したときの版'),
    encounterId: str(r.encounterId, '取消した受付'),
  }
}

function parseCancelled(value: unknown): CancelledDisease {
  const r = rec(value)
  return {
    diseaseId: str(r.diseaseId, '病名ID'),
    versionNumber: num(r.versionNumber, '版'),
    displayName: str(r.displayName, '表示名'),
    startedOn: str(r.startedOn, '開始日'),
    outcome: outcome(r.outcome),
    outcomeOn: optStr(r.outcomeOn),
    cancellation: parseCancellation(r.cancellation),
  }
}

export function parseEncounterDiseases(value: unknown): EncounterDiseases {
  const r = rec(value)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    patientId: str(r.patientId, '患者ID'),
    current: list(r.current).map(parseVersion),
    cancelled: r.cancelled === undefined ? [] : list(r.cancelled).map(parseCancelled),
  }
}

export function parseHistory(value: unknown): DiseaseHistory {
  const r = rec(value)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    patientId: str(r.patientId, '患者ID'),
    diseaseId: str(r.diseaseId, '病名ID'),
    versions: list(r.versions).map(parseVersion),
    cancellation: r.cancellation === undefined || r.cancellation === null ? null : parseCancellation(r.cancellation),
  }
}

// ---- 取消の前の読み（diseases.md 15.5.2）・取消（15.5.1）・看護師と管理栄養士の読み（15.5.3） ----

/** 取消の前の読みの応答。画面は使う項目だけを持つ（diseases-ui.md 14.3 の「内容の表と使う項目」）。 */
export type CancellationPreview = {
  readonly encounterId: string
  readonly patientId: string
  readonly encounter: { readonly serviceDate: string; readonly acceptedAt: string; readonly status: EncounterStatus }
  readonly disease: {
    readonly diseaseId: string
    readonly versionId: string
    readonly versionNumber: number
    readonly displayName: string
    readonly coded: boolean
    readonly startedOn: string
    readonly suspected: boolean
    readonly primary: boolean
    readonly outcome: Outcome
    readonly outcomeOn: string | null
  }
  readonly createdEncounter: { readonly encounterId: string; readonly serviceDate: string; readonly createdInThisEncounter: boolean }
  readonly versions: readonly { readonly versionNumber: number; readonly changeKind: ChangeKind; readonly encounterId: string; readonly serviceDate: string; readonly finalizedAt: string }[]
  readonly addableEncounters: readonly { readonly encounterId: string; readonly serviceDate: string; readonly status: EncounterStatus }[]
  readonly sentEncounters: readonly { readonly encounterId: string; readonly serviceDate: string }[]
}

function encounterStatus(value: unknown): EncounterStatus {
  if (isEncounterStatus(value)) return value
  throw new UnexpectedResponseError('受付の状態の形が違います')
}

export function parseCancellationPreview(value: unknown): CancellationPreview {
  const r = rec(value)
  const e = rec(r.encounter)
  const d = rec(r.disease)
  const c = rec(r.createdEncounter)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    patientId: str(r.patientId, '患者ID'),
    encounter: { serviceDate: str(e.serviceDate, '診療日'), acceptedAt: str(e.acceptedAt, '受付の日時'), status: encounterStatus(e.status) },
    disease: {
      diseaseId: str(d.diseaseId, '病名ID'),
      versionId: str(d.versionId, '版ID'),
      versionNumber: num(d.versionNumber, '版'),
      displayName: str(d.displayName, '表示名'),
      coded: bool(d.coded, 'コード化'),
      startedOn: str(d.startedOn, '開始日'),
      suspected: bool(d.suspected, '疑い'),
      primary: bool(d.primary, '主病'),
      outcome: outcome(d.outcome),
      outcomeOn: optStr(d.outcomeOn),
    },
    createdEncounter: { encounterId: str(c.encounterId, '受付ID'), serviceDate: str(c.serviceDate, '診療日'), createdInThisEncounter: bool(c.createdInThisEncounter, '操作している受付で付けたか') },
    versions: list(r.versions).map((v) => {
      const x = rec(v)
      return {
        versionNumber: num(x.versionNumber, '版'),
        changeKind: changeKind(x.changeKind),
        encounterId: str(x.encounterId, '受付ID'),
        serviceDate: str(x.serviceDate, '診療日'),
        finalizedAt: str(x.finalizedAt, '確定日時'),
      }
    }),
    addableEncounters: list(r.addableEncounters).map((v) => {
      const x = rec(v)
      return { encounterId: str(x.encounterId, '受付ID'), serviceDate: str(x.serviceDate, '診療日'), status: encounterStatus(x.status) }
    }),
    sentEncounters: list(r.sentEncounters).map((v) => {
      const x = rec(v)
      return { encounterId: str(x.encounterId, '受付ID'), serviceDate: str(x.serviceDate, '診療日') }
    }),
  }
}

/** 取消の応答（名前・理由は返らない。sentEncounterCount は画面で使わない。diseases-ui.md 14.9）。 */
export type CancelResult = { readonly diseaseId: string; readonly cancelledAt: string; readonly cause: CancelCause; readonly encounterId: string }

function parseCancelResult(value: unknown): CancelResult {
  const r = rec(value)
  return { diseaseId: str(r.diseaseId, '病名ID'), cancelledAt: str(r.cancelledAt, '取消の日時'), cause: cancelCause(r.cause), encounterId: str(r.encounterId, '受付ID') }
}

/** 取消の本文。patientId・encounterId は開いている受付、versionId は取消の前の読みが返した今の版（DU-8）。 */
export type CancelBody = { requestId: string; patientId: string; encounterId: string; versionId: string; cause: CancelCause; reason: string }

/** 看護師・管理栄養士の読みの1件（diseases.md 15.5.3。版・確定した医師・取消した病名は返らない）。 */
export type CurrentDisease = {
  readonly diseaseId: string
  readonly displayName: string
  readonly coded: boolean
  readonly startedOn: string
  readonly suspected: boolean
  readonly primary: boolean
  readonly outcome: Outcome
  readonly outcomeOn: string | null
}

export type CurrentDiseases = { readonly encounterId: string; readonly patientId: string; readonly current: readonly CurrentDisease[] }

/** 看護師の読みの応答。返らない項目（取消・版・確定した医師）は、混ざっていても型に持たない（REQ-407 の6）。 */
export function parseCurrentDiseases(value: unknown): CurrentDiseases {
  const r = rec(value)
  return {
    encounterId: str(r.encounterId, '受付ID'),
    patientId: str(r.patientId, '患者ID'),
    current: list(r.current).map((v) => {
      const x = rec(v)
      return {
        diseaseId: str(x.diseaseId, '病名ID'),
        displayName: str(x.displayName, '表示名'),
        coded: bool(x.coded, 'コード化'),
        startedOn: str(x.startedOn, '開始日'),
        suspected: bool(x.suspected, '疑い'),
        primary: bool(x.primary, '主病'),
        outcome: outcome(x.outcome),
        outcomeOn: optStr(x.outcomeOn),
      }
    }),
  }
}

export type MasterDisease = { readonly releaseId: string; readonly source: string; readonly version: string; readonly code: string; readonly name: string; readonly claimCode: string }
export type MasterModifier = MasterDisease & { readonly position: ModifierPosition }

function parseMasterDiseases(value: unknown): MasterDisease[] {
  return list(rec(value).items).map((v) => {
    const r = rec(v)
    return { releaseId: str(r.releaseId, '版'), source: str(r.source, '出典'), version: str(r.version, '版'), code: str(r.code, '符号'), name: str(r.name, '名前'), claimCode: str(r.claimCode, '傷病名コード') }
  })
}

function parseMasterModifiers(value: unknown): MasterModifier[] {
  return list(rec(value).items).map((v) => {
    const r = rec(v)
    return {
      releaseId: str(r.releaseId, '版'),
      source: str(r.source, '出典'),
      version: str(r.version, '版'),
      code: str(r.code, '符号'),
      name: str(r.name, '名前'),
      claimCode: str(r.claimCode, '修飾語コード'),
      position: position(r.position),
    }
  })
}

/** 送る病名の状態の全体（diseases.md 7.2 の disease）。 */
export type DiseaseBody = {
  name: { coded: true; releaseId: string; code: string } | { coded: false; text: string }
  modifiers: { releaseId: string; code: string }[]
  startedOn: string
  suspected: boolean
  primary: boolean
  outcome: { kind: 'none' } | { kind: Exclude<Outcome, 'none'>; on: string }
}

export type Written = { readonly diseaseId: string; readonly versionId: string; readonly versionNumber: number; readonly finalizedAt: string }

function parseWritten(value: unknown): Written {
  const r = rec(value)
  return { diseaseId: str(r.diseaseId, '病名ID'), versionId: str(r.versionId, '版ID'), versionNumber: num(r.versionNumber, '版'), finalizedAt: str(r.finalizedAt, '確定日時') }
}

const enc = encodeURIComponent

function reason(accessReason: string | null, first: boolean): string {
  return accessReason === null ? '' : `${first ? '?' : '&'}accessReason=${enc(accessReason)}`
}

export const fetchDiseases = (encounterId: string, accessReason: string | null): Promise<ApiResult<EncounterDiseases>> =>
  call('GET', `/api/encounters/${enc(encounterId)}/diseases${reason(accessReason, true)}`, parseEncounterDiseases)

/** 版の履歴。病名の ID と、画面X の受付の ID だけで読む（encounterId は必ず付ける。DU-7）。 */
export const fetchHistory = (diseaseId: string, encounterId: string, accessReason: string | null): Promise<ApiResult<DiseaseHistory>> =>
  call('GET', `/api/diseases/${enc(diseaseId)}/versions?encounterId=${enc(encounterId)}${reason(accessReason, false)}`, parseHistory)

export const searchDiseaseMaster = (q: string): Promise<ApiResult<MasterDisease[]>> =>
  call('GET', `/api/order-masters/diseases?q=${enc(q)}&limit=20`, parseMasterDiseases)

export const searchModifierMaster = (q: string): Promise<ApiResult<MasterModifier[]>> =>
  call('GET', `/api/order-masters/disease-modifiers?q=${enc(q)}&limit=20`, parseMasterModifiers)

export const addDisease = (encounterId: string, body: { requestId: string; patientId: string; disease: DiseaseBody; acknowledgedDuplicateOf?: string[] }) =>
  call('POST', `/api/encounters/${enc(encounterId)}/diseases`, parseWritten, body)

export const changeDisease = (
  diseaseId: string,
  body: {
    requestId: string
    patientId: string
    encounterId: string
    expectedVersionId: string
    changeKind: Exclude<ChangeKind, 'added'>
    disease: DiseaseBody
    correctionReason?: string
    acknowledgedDuplicateOf?: string[]
  },
) => call('POST', `/api/diseases/${enc(diseaseId)}/versions`, parseWritten, body)

/** 取消の前の読み。病名の ID は押した行、encounterId は画面X の受付だけ（diseases-ui.md 14.3、DU-8）。 */
export const fetchCancellationPreview = (diseaseId: string, encounterId: string, accessReason: string | null): Promise<ApiResult<CancellationPreview>> =>
  call('GET', `/api/diseases/${enc(diseaseId)}/cancellation-preview?encounterId=${enc(encounterId)}${reason(accessReason, false)}`, parseCancellationPreview)

/** 取消（送り直しは同じ requestId・同じ本文。diseases-ui.md 14.10）。 */
export const cancelDisease = (diseaseId: string, body: CancelBody): Promise<ApiResult<CancelResult>> => call('POST', `/api/diseases/${enc(diseaseId)}/cancel`, parseCancelResult, body)

/** 看護師・管理栄養士の今の病名の読み。受付だけで読み、患者IDを渡さない（diseases.md 15.5.3、REQ-407 の5）。 */
export const fetchCurrentDiseases = (encounterId: string, accessReason: string | null): Promise<ApiResult<CurrentDiseases>> =>
  call('GET', `/api/encounters/${enc(encounterId)}/diseases/current${reason(accessReason, true)}`, parseCurrentDiseases)

/** 409 disease-duplicate の重なる病名（ID と開始日だけ。diseases.md 7節）。 */
export function duplicatesOf(body: Record<string, unknown>): { diseaseId: string; startedOn: string | null }[] {
  if (!Array.isArray(body.duplicates)) return []
  return body.duplicates.filter(isRecord).flatMap((d) => (typeof d.diseaseId === 'string' ? [{ diseaseId: d.diseaseId, startedOn: optStr(d.startedOn) }] : []))
}

/** 409 master-entry-unavailable の項目（"name"・"modifiers[i]"）。 */
export function unavailableItems(body: Record<string, unknown>): string[] {
  if (!Array.isArray(body.items)) return []
  return body.items.filter(isRecord).flatMap((i) => (typeof i.field === 'string' ? [i.field] : []))
}
