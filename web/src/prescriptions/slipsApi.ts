// 処方箋の発行・再発行・交付・始末・出さないの記録（docs/specs/prescription-slips.md 7・8節、17.18）を呼ぶ口。
// 応答は使う項目だけを確かめて型にし、形が違えば UnexpectedResponseError にする（推測で補わない）。
// 印字する値（preview・document）は、サーバーが作った文字をそのまま持つ。画面で書き換え・省略・計算をしない（17.7）。
import { UnexpectedResponseError } from '../auth/session'
import { call, parseStaff, type AccessReason, type ApiResult, type PatientId, type StaffRef } from '../patients/api'
import { parsePatientId } from '../patients/patientId'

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

function int(value: unknown, what: string): number {
  if (typeof value !== 'number' || !Number.isInteger(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

/** 真偽の項目。書いてなければ、注意を黙って落とさないよう読み込みの失敗にする（刷る前の確かめに使うため）。 */
function bool(value: unknown, what: string): boolean {
  if (typeof value !== 'boolean') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function list(value: unknown, what: string): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function pid(value: unknown): PatientId {
  const id = parsePatientId(value)
  if (id === null) throw new UnexpectedResponseError('患者IDの形が違います')
  return id
}

const staffOrNull = (value: unknown): StaffRef | null => (isRecord(value) ? parseStaff(value) : null)

// ---- 印字の中身（6.8 の写し。8.1 の preview と、発行・控えの document で同じ形） ----

export type SlipLine = {
  readonly lineNo: number
  readonly drugName: string
  readonly quantityLabel: string
  readonly quantityText: string
  readonly directionsText: string
  readonly noteText: string | null
}

export type SlipPageContent = { readonly pageNumber: number; readonly pageCount: number; readonly lines: readonly SlipLine[] }

export type SlipContent = {
  readonly patient: {
    readonly patientNumber: string
    readonly name: string
    readonly birthDateText: string
    readonly ageText: string
    readonly sex: string
    readonly relationship: string | null
  }
  readonly insurance: {
    readonly main: { readonly insurerNumber: string; readonly symbol: string | null; readonly number: string | null; readonly branch: string | null } | null
    readonly publicExpenses: readonly { readonly payerNumber: string; readonly recipientNumber: string | null }[]
  }
  readonly facility: {
    readonly name: string
    readonly address: string
    readonly phone: string | null
    readonly prefectureCode: string
    readonly scoreTableCode: string
    readonly institutionCode: string
  }
  /** name が null なら、紙に氏名を刷らず署名の空きにする（signature）。 */
  readonly prescriber: { readonly name: string | null; readonly signatureMode: string }
  readonly slipDate: string
  readonly slipDateText: string
  readonly pages: readonly SlipPageContent[]
  readonly remarks: readonly string[]
  readonly reissue: { readonly cause: string | null; readonly headline: string; readonly remark: string } | null
}

/** 発行した紙の写し（6.8）。見本に、発行のときに決まる回と番号を足したもの。 */
export type SlipDocument = SlipContent & { readonly slipLabel: string; readonly issueNumber: number }

function parseContent(value: unknown): SlipContent {
  const d = rec(value)
  const patient = rec(d.patient)
  // 保険なしで受け付けた受付（自費）では、サーバーは insurance に null を返す（6.8）。保険の欄が空の紙になる
  const insurance = d.insurance === null ? { main: null, publicExpenses: [] } : rec(d.insurance)
  const main = insurance.main === null || insurance.main === undefined ? null : rec(insurance.main)
  // 医療機関の情報が未登録の間は、刷れない理由と一緒に facility が null の見本が返る（6.8・8.1）。欄を空にして見せる
  const facility = d.facility === null ? { name: '', address: '', phone: null, prefectureCode: '', scoreTableCode: '', institutionCode: '' } : rec(d.facility)
  const prescriber = rec(d.prescriber)
  const reissue = d.reissue === null || d.reissue === undefined ? null : rec(d.reissue)
  return {
    patient: {
      patientNumber: str(patient.patientNumber, '患者番号'),
      name: str(patient.name, '氏名'),
      birthDateText: str(patient.birthDateText, '生年月日'),
      ageText: str(patient.ageText, '年齢'),
      sex: str(patient.sex, '性別'),
      relationship: optStr(patient.relationship),
    },
    insurance: {
      main:
        main === null
          ? null
          : { insurerNumber: str(main.insurerNumber, '保険者番号'), symbol: optStr(main.symbol), number: optStr(main.number), branch: optStr(main.branch) },
      publicExpenses: list(insurance.publicExpenses, '公費').map((p) => {
        const r = rec(p)
        return { payerNumber: str(r.payerNumber, '公費負担者番号'), recipientNumber: optStr(r.recipientNumber) }
      }),
    },
    facility: {
      name: str(facility.name, '医療機関の名称'),
      address: str(facility.address, '医療機関の所在地'),
      phone: optStr(facility.phone),
      prefectureCode: str(facility.prefectureCode, '都道府県番号'),
      scoreTableCode: str(facility.scoreTableCode, '点数表番号'),
      institutionCode: str(facility.institutionCode, '医療機関コード'),
    },
    prescriber: { name: optStr(prescriber.name), signatureMode: str(prescriber.signatureMode, '署名の形') },
    slipDate: str(d.slipDate, '交付年月日'),
    slipDateText: str(d.slipDateText, '交付年月日'),
    pages: list(d.pages, '紙').map((p) => {
      const page = rec(p)
      return {
        pageNumber: int(page.pageNumber, '紙の番号'),
        pageCount: int(page.pageCount, '紙の枚数'),
        lines: list(page.lines, '処方の行').map((l) => {
          const line = rec(l)
          return {
            lineNo: int(line.lineNo, '行の番号'),
            drugName: str(line.drugName, '薬名'),
            quantityLabel: str(line.quantityLabel, '分量の名前'),
            quantityText: str(line.quantityText, '分量'),
            directionsText: str(line.directionsText, '用法及び用量'),
            noteText: optStr(line.noteText),
          }
        }),
      }
    }),
    remarks: list(d.remarks, '備考').map((r) => str(r, '備考')),
    reissue: reissue === null ? null : { cause: optStr(reissue.cause), headline: str(reissue.headline, '再発行の文'), remark: str(reissue.remark, '再発行の備考') },
  }
}

function parseDocument(value: unknown): SlipDocument {
  const d = rec(value)
  rec(d.facility) // 発行した紙の写しには必ずある。ない写しは、欄の抜けた紙として出さずに失敗にする
  return { ...parseContent(d), slipLabel: str(d.slipLabel, '発行の番号'), issueNumber: int(d.issueNumber, '発行の回') }
}

// ---- 8.1 受付の処方箋 ----

export type Handover = { readonly handedAt: string; readonly handedBy: StaffRef }
export type Settlement = { readonly outcome: string; readonly note: string | null; readonly settledAt: string; readonly settledBy: StaffRef }

/** 発行した紙1枚。status は知らない値も隠さずに持つ（17.5 の「不明な状態」）。 */
export type IssuedSlip = {
  readonly slipId: string
  readonly issueNumber: number
  readonly slipLabel: string
  readonly versionNumber: number
  readonly status: string
  readonly issuedAt: string
  readonly issuedBy: StaffRef
  readonly reissueCause: string | null
  readonly reissueReason: string | null
  readonly handover: Handover | null
  readonly settlement: Settlement | null
  readonly insuranceChangedSincePrint: boolean
}

export type SlipBlocker = { readonly code: string; readonly lineNo: number | null }

export type SlipPrescription = {
  readonly prescriptionId: string
  readonly versionId: string
  readonly versionNumber: number
  readonly state: string
  readonly correctionInProgress: { readonly author: StaffRef } | null
  readonly blockers: readonly SlipBlocker[]
  readonly preview: SlipContent | null
  /** 窓で見た中身の要約値。preview と必ず同じ応答から取る（17.3）。刷れなければ null。 */
  readonly previewDigest: string | null
  readonly usePeriodElapsed: boolean
  readonly usePeriodLastDate: string | null
  readonly firstSlipAfterServiceDate: boolean
  readonly insuranceOutOfPeriod: boolean
  readonly finalized: { readonly finalizedAt: string; readonly finalizedBy: StaffRef } | null
  readonly outdatedBy: { readonly at: string; readonly by: StaffRef; readonly kind: string } | null
  /** 古い順（サーバーの並び）。 */
  readonly slips: readonly IssuedSlip[]
  readonly settlementRequired: boolean
  readonly newVersionPending: boolean
  readonly slipWaiver: { readonly reason: string; readonly note: string | null; readonly recordedAt: string; readonly recordedBy: StaffRef } | null
}

export type EncounterSlips = {
  readonly encounterId: string
  readonly patientId: PatientId
  readonly serviceDate: string
  readonly serviceDateIsToday: boolean
  readonly prescriptions: readonly SlipPrescription[]
}

function parseSlip(value: unknown): IssuedSlip {
  const s = rec(value)
  const handover = isRecord(s.handover) ? s.handover : null
  const settlement = isRecord(s.settlement) ? s.settlement : null
  return {
    slipId: str(s.slipId, '紙の ID'),
    issueNumber: int(s.issueNumber, '発行の回'),
    slipLabel: str(s.slipLabel, '発行の番号'),
    versionNumber: int(s.versionNumber, '版の番号'),
    status: str(s.status, '紙の状態'),
    issuedAt: str(s.issuedAt, '発行の日時'),
    issuedBy: parseStaff(s.issuedBy),
    reissueCause: optStr(s.reissueCause),
    reissueReason: optStr(s.reissueReason),
    handover: handover === null ? null : { handedAt: str(handover.handedAt, '交付の日時'), handedBy: parseStaff(handover.handedBy) },
    settlement:
      settlement === null
        ? null
        : { outcome: str(settlement.outcome, '始末の結果'), note: optStr(settlement.note), settledAt: str(settlement.settledAt, '始末の日時'), settledBy: parseStaff(settlement.settledBy) },
    insuranceChangedSincePrint: s.insuranceChangedSincePrint === true,
  }
}

function parseBlockers(value: unknown): SlipBlocker[] {
  return list(value, '刷れない理由').map((b) => {
    const r = rec(b)
    return { code: str(r.code, '刷れない理由の符号'), lineNo: typeof r.lineNo === 'number' ? r.lineNo : null }
  })
}

function parsePrescription(value: unknown): SlipPrescription {
  const p = rec(value)
  const correction = isRecord(p.correctionInProgress) ? p.correctionInProgress : null
  const finalized = isRecord(p.finalized) ? p.finalized : null
  const outdated = isRecord(p.outdatedBy) ? p.outdatedBy : null
  const waiver = isRecord(p.slipWaiver) ? p.slipWaiver : null
  return {
    prescriptionId: str(p.prescriptionId, '処方の ID'),
    versionId: str(p.versionId, '版の ID'),
    versionNumber: int(p.versionNumber, '版の番号'),
    state: str(p.state, '処方の状態'),
    correctionInProgress: correction === null ? null : { author: parseStaff(correction.author) },
    blockers: parseBlockers(p.blockers),
    preview: isRecord(p.preview) ? parseContent(p.preview) : null,
    previewDigest: optStr(p.previewDigest),
    usePeriodElapsed: bool(p.usePeriodElapsed, '使用期間'),
    usePeriodLastDate: optStr(p.usePeriodLastDate),
    firstSlipAfterServiceDate: bool(p.firstSlipAfterServiceDate, '前の日の初めての発行'),
    insuranceOutOfPeriod: bool(p.insuranceOutOfPeriod, '保険の有効期間'),
    finalized: finalized === null ? null : { finalizedAt: str(finalized.finalizedAt, '確定の日時'), finalizedBy: parseStaff(finalized.finalizedBy) },
    outdatedBy: outdated === null ? null : { at: str(outdated.at, '古くなった日時'), by: parseStaff(outdated.by), kind: str(outdated.kind, '古くなった理由') },
    slips: list(p.slips, '紙の一覧').map(parseSlip),
    settlementRequired: bool(p.settlementRequired, '始末が要るか'),
    newVersionPending: bool(p.newVersionPending, '刷り待ちか'),
    slipWaiver:
      waiver === null ? null : { reason: str(waiver.reason, '出さない理由'), note: optStr(waiver.note), recordedAt: str(waiver.recordedAt, '記録の日時'), recordedBy: parseStaff(waiver.recordedBy) },
  }
}

const withReason = (url: string, reason: AccessReason | null): string => (reason === null ? url : `${url}?accessReason=${encodeURIComponent(reason)}`)

export const getEncounterSlips = (encounterId: string, reason: AccessReason | null): Promise<ApiResult<EncounterSlips>> =>
  call('GET', withReason(`/api/encounters/${encodeURIComponent(encounterId)}/prescription-slips`, reason), (value) => {
    const r = rec(value)
    return {
      encounterId: str(r.encounterId, '受付ID'),
      patientId: pid(r.patientId),
      serviceDate: str(r.serviceDate, '診療日'),
      serviceDateIsToday: bool(r.serviceDateIsToday, '今日の受付か'),
      prescriptions: list(r.prescriptions, '処方').map(parsePrescription),
    }
  })

// ---- 7.1 発行 ----

export type ReissueCause = 'print_failed' | 'damaged' | 'lost' | 'other' | 'correction'

export type IssueBody = {
  readonly requestId: string
  readonly patientId: PatientId
  readonly encounterId: string
  readonly versionId: string
  readonly previewDigest: string
  readonly reissue?: { readonly cause: ReissueCause; readonly reason?: string }
  readonly waiverAcknowledged?: true
  readonly accessReason?: AccessReason
}

export type Issued = {
  readonly prescriptionId: string
  readonly patientId: PatientId
  readonly encounterId: string
  readonly slipId: string
  readonly issueNumber: number
  readonly document: SlipDocument
}

export const issueSlip = (prescriptionId: string, body: IssueBody): Promise<ApiResult<Issued>> =>
  call(
    'POST',
    `/api/prescriptions/${encodeURIComponent(prescriptionId)}/slips`,
    (value) => {
      const r = rec(value)
      return {
        prescriptionId: str(r.prescriptionId, '処方の ID'),
        patientId: pid(r.patientId),
        encounterId: str(r.encounterId, '受付ID'),
        slipId: str(r.slipId, '紙の ID'),
        issueNumber: int(r.issueNumber, '発行の回'),
        document: parseDocument(r.document),
      }
    },
    body,
  )

/** 409 slip-not-printable の本文の理由。読めなければ空。 */
export function blockersIn(body: Record<string, unknown>): readonly SlipBlocker[] {
  try {
    return parseBlockers(body.blockers)
  } catch {
    return []
  }
}

// ---- 7.3 交付・7.4 始末・7.7 出さないの記録 ----

type Target = { readonly requestId: string; readonly patientId: PatientId; readonly encounterId: string }

export const recordHandover = (slipId: string, body: Target): Promise<ApiResult<{ handedAt: string }>> =>
  call('POST', `/api/prescription-slips/${encodeURIComponent(slipId)}/handover`, (v) => ({ handedAt: str(rec(v).handedAt, '交付の日時') }), body)

export type SettlementOutcome = 'retrieved' | 'pharmacy_notified'

export const recordSettlement = (
  slipId: string,
  body: Target & { readonly outcome: SettlementOutcome; readonly note?: string },
): Promise<ApiResult<{ settledAt: string; currentSlipSettled: boolean }>> =>
  call(
    'POST',
    `/api/prescription-slips/${encodeURIComponent(slipId)}/settlement`,
    (v) => {
      const r = rec(v)
      return { settledAt: str(r.settledAt, '始末の日時'), currentSlipSettled: r.currentSlipSettled === true }
    },
    body,
  )

export type WaiverReason = 'pharmacy_inquiry' | 'not_handed_to_patient' | 'other'

export const recordWaiver = (
  prescriptionId: string,
  body: Target & { readonly versionId: string; readonly reason: WaiverReason; readonly note?: string },
): Promise<ApiResult<{ recordedAt: string }>> =>
  call('POST', `/api/prescriptions/${encodeURIComponent(prescriptionId)}/slip-waivers`, (v) => ({ recordedAt: str(rec(v).recordedAt, '記録の日時') }), body)

// ---- 7.5 控え ----

export type SlipCopy = { readonly slipId: string; readonly prescriptionId: string; readonly patientId: PatientId; readonly encounterId: string; readonly document: SlipDocument }

export const getSlipCopy = (slipId: string, reason: AccessReason | null): Promise<ApiResult<SlipCopy>> =>
  call('GET', withReason(`/api/prescription-slips/${encodeURIComponent(slipId)}`, reason), (value) => {
    const r = rec(value)
    return {
      slipId: str(r.slipId, '紙の ID'),
      prescriptionId: str(r.prescriptionId, '処方の ID'),
      patientId: pid(r.patientId),
      encounterId: str(r.encounterId, '受付ID'),
      document: parseDocument(r.document),
    }
  })

// ---- 8.3 処方箋の対応待ち ----

export type AttentionRow = {
  readonly prescriptionId: string
  readonly patientId: PatientId
  readonly patientNumber: string
  readonly name: string
  readonly nameKana: string
  readonly birthDate: string
  readonly encounterId: string
  readonly serviceDate: string
  readonly settlementRequired: boolean
  readonly newVersionPending: boolean
  readonly slips: readonly { readonly slipId: string; readonly slipLabel: string; readonly issueNumber: number; readonly handover: string }[]
  readonly outdatedAt: string | null
}

export const getAttention = (): Promise<ApiResult<readonly AttentionRow[]>> =>
  call('GET', '/api/prescription-slips/attention', (value) =>
    list(rec(value).items, '対応待ちの一覧').map((v) => {
      const r = rec(v)
      return {
        prescriptionId: str(r.prescriptionId, '処方の ID'),
        patientId: pid(r.patientId),
        patientNumber: str(r.patientNumber, '患者番号'),
        name: str(r.name, '氏名'),
        nameKana: str(r.nameKana, 'カナ'),
        birthDate: str(r.birthDate, '生年月日'),
        encounterId: str(r.encounterId, '受付ID'),
        serviceDate: str(r.serviceDate, '診療日'),
        settlementRequired: bool(r.settlementRequired, '始末が要るか'),
        newVersionPending: bool(r.newVersionPending, '刷り待ちか'),
        slips: list(r.slips, '紙の一覧').map((s) => {
          const slip = rec(s)
          return { slipId: str(slip.slipId, '紙の ID'), slipLabel: str(slip.slipLabel, '発行の番号'), issueNumber: int(slip.issueNumber, '発行の回'), handover: str(slip.handover, '交付の記録') }
        }),
        outdatedAt: optStr(r.outdatedAt),
      }
    }),
  )

/** 件数だけの口（患者の情報を返さず、無操作の時刻を進めない）。自動の読み直しで呼んでよいのはこの口だけ（17.9）。 */
export const getAttentionCount = (): Promise<ApiResult<number>> => call('GET', '/api/prescription-slips/attention/count', (v) => int(rec(v).count, '件数'))

// ---- 8.4 この患者の処方箋 ----

export type PatientSlipRow = {
  readonly encounterId: string
  readonly serviceDate: string
  readonly acceptedAt: string
  readonly departmentName: string | null
  readonly attendingPhysician: StaffRef | null
  readonly prescriptionId: string
  readonly versionNumber: number
  readonly state: string
  readonly dispensing: string
  readonly lastSlip: { readonly issueNumber: number; readonly slipLabel: string; readonly issuedAt: string; readonly status: string; readonly handover: string } | null
  readonly settlementRequired: boolean
  readonly newVersionPending: boolean
}

export type PatientSlips = { readonly patientId: PatientId; readonly rows: readonly PatientSlipRow[]; readonly truncated: boolean }

export const getPatientSlips = (patientId: PatientId, reason: AccessReason | null): Promise<ApiResult<PatientSlips>> =>
  call('GET', withReason(`/api/patients/${encodeURIComponent(patientId)}/prescription-slips`, reason), (value) => {
    const r = rec(value)
    return {
      patientId: pid(r.patientId),
      truncated: bool(r.truncated, '続きの有無'),
      rows: list(r.encounters, '受付の一覧').flatMap((v) => {
        const e = rec(v)
        return list(e.prescriptions, '処方').map((x) => {
          const p = rec(x)
          const last = isRecord(p.lastSlip) ? p.lastSlip : null
          return {
            encounterId: str(e.encounterId, '受付ID'),
            serviceDate: str(e.serviceDate, '診療日'),
            acceptedAt: str(e.acceptedAt, '受付時刻'),
            departmentName: optStr(e.departmentName),
            attendingPhysician: staffOrNull(e.attendingPhysician),
            prescriptionId: str(p.prescriptionId, '処方の ID'),
            versionNumber: int(p.versionNumber, '版の番号'),
            state: str(p.state, '処方の状態'),
            dispensing: str(p.dispensing, '院外か院内か'),
            lastSlip:
              last === null
                ? null
                : {
                    issueNumber: int(last.issueNumber, '発行の回'),
                    slipLabel: str(last.slipLabel, '発行の番号'),
                    issuedAt: str(last.issuedAt, '発行の日時'),
                    status: str(last.status, '紙の状態'),
                    handover: str(last.handover, '交付の記録'),
                  },
            settlementRequired: bool(p.settlementRequired, '始末が要るか'),
            newVersionPending: bool(p.newVersionPending, '刷り待ちか'),
          }
        })
      }),
    }
  })
