// 受付で使う保険の選択と、受付ごとの資格確認の記録（docs/specs/reception-insurance.md 6・7節。#530）を呼ぶ口。
// 候補の保険は #90 の GET /api/patients/{patientId}/insurances を、受付の応答の患者IDで読む（画面が開いている患者の値でなく。13節の申し送り4）。
// 保険の中身（番号など）は候補の一覧からだけ読み、受付の応答は件・版の ID と期間の判定だけを持つ。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult } from '../patients/api'
import { formatDate } from '../patients/format'
import { parsePatientId, type PatientId } from '../patients/patientId'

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

function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError('一覧の形が違います')
  return value
}

export type InsuranceKind = 'medical' | 'public_expense'

function kind(value: unknown): InsuranceKind {
  if (value === 'medical' || value === 'public_expense') return value
  throw new UnexpectedResponseError('保険の種類の形が違います')
}

/** 受付の資格確認のまとめ（6.3節）。 */
export type EligibilitySummary = 'none' | 'verified' | 'not_verified' | 'incomplete'

export function parseEligibility(value: unknown): EligibilitySummary | null {
  return value === 'none' || value === 'verified' || value === 'not_verified' || value === 'incomplete' ? value : null
}

export const eligibilityLabels: Record<EligibilitySummary, string> = {
  none: '資格確認：未記録',
  verified: '資格確認：確認済み',
  not_verified: '資格確認：確認できなかった',
  incomplete: '資格確認：確認が済んでいない保険がある',
}

/**
 * 受付一覧（R1）の行の中だけで使う言葉（ui-writing.md 6.5 の短い言葉の表。UW-6-1〜6-4）。表にあるものだけを縮め、ほかは元の言葉のまま。
 * 選んだ行の帯・保険と資格確認の窓・知らせでは eligibilityLabels（長い言葉）を使う（UW-6-1）。
 */
export const eligibilityRowLabels: Record<EligibilitySummary, string> = {
  ...eligibilityLabels,
  incomplete: '資格確認：一部未確認',
}

/** 期間の判定（受付の診療日で。insurance.md 7.1節の InsuranceValidity）。 */
export type Validity = 'within' | 'not_yet_valid' | 'expired' | 'unspecified'

function validity(value: unknown): Validity | null {
  return value === 'within' || value === 'not_yet_valid' || value === 'expired' || value === 'unspecified' ? value : null
}

export const validityLabels: Record<Validity, string> = {
  within: '期間内',
  not_yet_valid: '期間外（開始日の前）',
  expired: '期間外（終了日の後）',
  unspecified: '期間の記録なし',
}

/** 画面に写した期間の判定（サーバーの InsuranceValidity.On と同じ規則。開始日・終了日ちょうどは期間内）。日付は YYYY-MM-DD の文字列で比べる。 */
export function validityOn(from: string | null, to: string | null, date: string): Validity {
  if (from === null && to === null) return 'unspecified'
  if (from !== null && date < from) return 'not_yet_valid'
  return to !== null && date > to ? 'expired' : 'within'
}

export type VerificationMethod = 'online_qualification' | 'qualification_certificate' | 'insurance_card' | 'recipient_certificate' | 'other'

export const methodLabels: Record<VerificationMethod, string> = {
  online_qualification: '電子資格確認',
  qualification_certificate: '資格確認書の提示',
  insurance_card: '被保険者証の提示',
  recipient_certificate: '受給者証の提示',
  other: 'その他',
}

export const verificationMethods: readonly VerificationMethod[] = ['online_qualification', 'qualification_certificate', 'insurance_card', 'recipient_certificate', 'other']

/** 保険の版（#90 の一覧の版。候補は、有効な件の今の版）。 */
export type CandidateInsurance = {
  readonly insuranceId: string
  readonly kind: InsuranceKind
  readonly versionId: string
  /**
   * 画面に出す名前（#657 の画面の確認の必須 M2）。同じ保険者の別の保険を見分けられるよう、
   * 主保険は保険者番号・記号・番号・枝番・本人／家族、公費は負担者番号・受給者番号と、期間（期間の記録なしはそう書く）を入れる。
   */
  readonly label: string
  readonly validFrom: string | null
  readonly validTo: string | null
}

/**
 * 候補の一覧。insurances は有効な件の今の版（選ぶ欄に出す）。versions は取り消した件を含むすべての版で、
 * 今の選択が指す古い版・取り消された件を「選んだときの番号」で出すために使う（HZ-145。#657 の画面の確認の必須 M2・推奨5）。
 */
export type CandidateList = {
  readonly patientId: PatientId
  readonly insurances: readonly CandidateInsurance[]
  readonly versions: readonly CandidateInsurance[]
}

export const relationshipLabels: Record<string, string> = { insured: '本人', dependent: '家族' }

/**
 * 期間の文字（insurance.md 13.3節。UI-8-7）。片方だけなら記録のない側を「（開始日の記録なし）」「（終了日の記録なし）」と書き、
 * どちらもなければ「期間の記録なし」。節I・ダイアログ・受付の対話が同じこの関数を使う（画面ごとに書かない。UI-4-2・UW-1-3）。
 * 片方を空のまま「期間 2026/04/01〜」と書くと、終了日の記録がないのか読み落としたのか分からないため（#90 で 13.3節に合わせた）。
 */
export function periodText(from: string | null, to: string | null): string {
  if (from === null && to === null) return '期間の記録なし'
  return `期間 ${from === null ? '（開始日の記録なし）' : formatDate(from)}〜${to === null ? '（終了日の記録なし）' : formatDate(to)}`
}

export const insuranceKindLabels: Record<InsuranceKind, string> = { medical: '主保険', public_expense: '公費' }

/**
 * 保険の名前（13.3節）の番号の部分。主保険は保険者番号・記号・番号・枝番・本人／家族（記録のない項目は書かない）、
 * 公費は負担者番号・受給者番号（受給者番号の記録がなければ「受給者番号なし」と書く。書かないと受給者番号のある別の受給者証と同じに見える）。
 * 種類と期間は含めない（節Iは種類をラベルで、期間を次の行で出す）。
 */
export function insuranceNumbers(k: InsuranceKind, v: Record<string, unknown>): string {
  if (k === 'medical') {
    const relationship = optStr(v.insuredRelationship)
    return [
      `保険者番号 ${optStr(v.insurerNumber) ?? '―'}`,
      optStr(v.insuredSymbol) === null ? null : `記号 ${optStr(v.insuredSymbol)}`,
      `番号 ${optStr(v.insuredNumber) ?? '―'}`,
      optStr(v.insuredBranch) === null ? null : `枝番 ${optStr(v.insuredBranch)}`,
      relationship === null ? null : (relationshipLabels[relationship] ?? null),
    ]
      .filter((p) => p !== null)
      .join('・')
  }
  const recipient = optStr(v.recipientNumber)
  return `負担者番号 ${optStr(v.payerNumber) ?? '―'}・${recipient === null ? '受給者番号なし' : `受給者番号 ${recipient}`}`
}

/** 版の中身から画面に出す名前を作る（M2・13.3節）：種類・番号・期間。値のない項目は書かない（受給者番号だけは「なし」と書く）。 */
export function insuranceLabel(k: InsuranceKind, v: Record<string, unknown>): string {
  return `${insuranceKindLabels[k]} ${insuranceNumbers(k, v)}・${periodText(optStr(v.validFrom), optStr(v.validTo))}`
}

function version(insuranceId: string, k: InsuranceKind, value: unknown): CandidateInsurance {
  const v = rec(value)
  return { insuranceId, kind: k, versionId: str(v.versionId, '版ID'), label: insuranceLabel(k, v), validFrom: optStr(v.validFrom), validTo: optStr(v.validTo) }
}

/**
 * 候補の保険を読む。取り消した件と古い版も読む（include=history）。今の選択が指す版を、選んだときの番号で出すため（M2）。
 * accessReason は、患者を開いたときに選んだ理由（処方箋の画面から、今日の受付がない患者を開くとき。prescription-slips.md 17.6）。
 * 閲覧の記録は include の有無によらず1回の要求で1件（insurance.md 5.6節・7.3節）。
 */
export function fetchCandidates(patientId: PatientId, accessReason: string | null = null): Promise<ApiResult<CandidateList>> {
  const reason = accessReason === null ? '' : `&accessReason=${encodeURIComponent(accessReason)}`
  return call('GET', `/api/patients/${encodeURIComponent(patientId)}/insurances?include=history${reason}`, (v) => {
    const r = rec(v)
    const id = parsePatientId(r.patientId)
    if (id === null) throw new UnexpectedResponseError('患者IDの形が違います')
    const insurances: CandidateInsurance[] = []
    const versions: CandidateInsurance[] = []
    for (const item of list(r.insurances)) {
      const i = rec(item)
      const k = kind(i.kind)
      const insuranceId = str(i.insuranceId, '保険ID')
      const c = rec(i.currentVersion)
      const current = version(insuranceId, k, c)
      if (str(c.status, '版の状態') === 'active') insurances.push(current)
      // history.versions は新しい順。今の版を先に置き、同じ版を二重に入れない。
      versions.push(current)
      const history = isRecord(i.history) ? list(i.history.versions).map((h) => version(insuranceId, k, h)) : []
      for (const h of history) if (h.versionId !== current.versionId) versions.push(h)
    }
    return { patientId: id, insurances, versions }
  })
}

export type SelectionMember = {
  readonly position: number
  readonly kind: InsuranceKind
  readonly insuranceId: string
  readonly insuranceVersionId: string
  readonly validity: Validity | null
  /** 受付1件の応答だけにある（選んだ後に保険が直された・取り消された。HZ-145）。 */
  readonly isCurrentVersion: boolean | null
  readonly insuranceRetracted: boolean | null
}

export type InsuranceSelection = { readonly selectionId: string; readonly members: readonly SelectionMember[]; readonly eligibility: EligibilitySummary | null }

function member(value: unknown): SelectionMember {
  const m = rec(value)
  if (typeof m.position !== 'number') throw new UnexpectedResponseError('位置の形が違います')
  return {
    position: m.position,
    kind: kind(m.kind),
    insuranceId: str(m.insuranceId, '保険ID'),
    insuranceVersionId: str(m.insuranceVersionId, '版ID'),
    validity: validity(m.validity),
    isCurrentVersion: typeof m.isCurrentVersion === 'boolean' ? m.isCurrentVersion : null,
    insuranceRetracted: typeof m.insuranceRetracted === 'boolean' ? m.insuranceRetracted : null,
  }
}

export function parseSelection(value: unknown): InsuranceSelection {
  const r = rec(value)
  return { selectionId: str(r.selectionId, '選択ID'), members: list(r.members).map(member), eligibility: parseEligibility(r.eligibility) }
}

export type EligibilityCheck = {
  readonly checkId: string
  readonly outcome: 'verified' | 'not_verified'
  readonly method: VerificationMethod | null
  readonly insuranceId: string | null
  readonly targetKind: InsuranceKind
  readonly checkedAt: string
  readonly checkedBy: string | null
  readonly insuranceVerificationRecorded: boolean
}

function check(value: unknown): EligibilityCheck {
  const c = rec(value)
  const outcome = c.outcome === 'verified' || c.outcome === 'not_verified' ? c.outcome : null
  if (outcome === null) throw new UnexpectedResponseError('確認の結果の形が違います')
  const method = verificationMethods.find((m) => m === c.method) ?? null
  return {
    checkId: str(c.checkId, '確認ID'),
    outcome,
    method,
    insuranceId: optStr(c.insuranceId),
    targetKind: kind(c.targetKind),
    checkedAt: str(c.checkedAt, '確認の日時'),
    checkedBy: isRecord(c.checkedBy) ? optStr(c.checkedBy.displayName) : null,
    insuranceVerificationRecorded: c.insuranceVerificationRecorded === true,
  }
}

/** 受付1件の保険の部分（6.4節）。insurance.record.view を持たない職員には selection と checks が null。 */
export type EncounterInsurance = {
  readonly encounterId: string
  readonly patientId: PatientId
  readonly serviceDate: string
  readonly selection: InsuranceSelection | null
  readonly checks: readonly EligibilityCheck[] | null
  readonly eligibility: EligibilitySummary | null
}

export function fetchEncounterInsurance(encounterId: string): Promise<ApiResult<EncounterInsurance>> {
  return call('GET', `/api/encounters/${encodeURIComponent(encounterId)}`, (v) => {
    const r = rec(v)
    const id = parsePatientId(r.patientId)
    if (id === null) throw new UnexpectedResponseError('患者IDの形が違います')
    return {
      encounterId: str(r.encounterId, '受付ID'),
      patientId: id,
      serviceDate: str(r.serviceDate, '診療日'),
      selection: r.insuranceSelection === null || r.insuranceSelection === undefined ? null : parseSelection(r.insuranceSelection),
      checks: Array.isArray(r.eligibilityChecks) ? r.eligibilityChecks.map(check) : null,
      eligibility: parseEligibility(r.eligibility),
    }
  })
}

export type SelectBody = {
  readonly patientId: PatientId
  readonly requestId: string
  readonly expectedSelectionId: string | null
  readonly medical: string | null
  readonly publicExpenses: readonly string[]
}

export function selectInsurance(encounterId: string, body: SelectBody): Promise<ApiResult<InsuranceSelection>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/insurance-selections`, parseSelection, body)
}

export type CheckBody = {
  readonly patientId: PatientId
  readonly requestId: string
  readonly outcome: 'verified' | 'not_verified'
  readonly method: VerificationMethod | null
  readonly insuranceId: string | null
  readonly targetKind: InsuranceKind | null
}

export type CheckResult = EligibilityCheck & { readonly insuranceValidity: Validity | null; readonly eligibility: EligibilitySummary | null }

export function recordEligibilityCheck(encounterId: string, body: CheckBody): Promise<ApiResult<CheckResult>> {
  return call('POST', `/api/encounters/${encodeURIComponent(encounterId)}/eligibility-checks`, (v) => {
    const r = rec(v)
    return { ...check(v), insuranceValidity: validity(r.insuranceValidity), eligibility: parseEligibility(r.eligibility) }
  }, body)
}
