// 病名の API（docs/specs/diseases.md 6・7節、diseases-ui.md 11.1 で足した項目）を呼ぶ口。API の形の正本は diseases.md 7節。
// 応答は使う項目だけを確かめて型にする。形が違えば UnexpectedResponseError にし、推測で補わない。
// 書き込みの本文の patientId・encounterId は、いつも診察画面が開いた受付の値を呼び出し側が入れる（diseases-ui.md DU-1）。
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

export type EncounterDiseases = { readonly encounterId: string; readonly patientId: string; readonly current: readonly DiseaseVersion[] }
export type DiseaseHistory = { readonly encounterId: string; readonly patientId: string; readonly diseaseId: string; readonly versions: readonly DiseaseVersion[] }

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

export function parseEncounterDiseases(value: unknown): EncounterDiseases {
  const r = rec(value)
  return { encounterId: str(r.encounterId, '受付ID'), patientId: str(r.patientId, '患者ID'), current: list(r.current).map(parseVersion) }
}

export function parseHistory(value: unknown): DiseaseHistory {
  const r = rec(value)
  return { encounterId: str(r.encounterId, '受付ID'), patientId: str(r.patientId, '患者ID'), diseaseId: str(r.diseaseId, '病名ID'), versions: list(r.versions).map(parseVersion) }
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
