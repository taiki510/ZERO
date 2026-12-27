// 記録の版の印刷（docs/specs/documents.md 7.4・20.11）を呼ぶ口と、紙の応答の型。
// 紙の文字はサーバーが割った行のまま受け取り、画面で組み立てない・数えない。形が違えば推測で補わず、刷らない（刷った記録ができたかは分からない扱いになる）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type AccessReason, type ApiResult } from '../patients/api'

export const printPurposes = ['disclosure_request', 'referral', 'other'] as const
export type PrintPurpose = (typeof printPurposes)[number]

const purposeLabels: Record<PrintPurpose, string> = { disclosure_request: '開示の求め', referral: '紹介・情報提供', other: 'その他' }

/** 目的の言葉。知らない符号を、ほかの目的に読み替えない。 */
export function purposeText(code: string): string {
  return (purposeLabels as Partial<Record<string, string>>)[code] ?? `不明な目的（${code}）`
}

export type PrintBody = {
  readonly patientId: string
  readonly encounterId: string
  readonly purpose: PrintPurpose
  /** 別の患者の値が載ることを確かめた引用（結び付けが取り消された検査結果だけ）。 */
  readonly acknowledgedUnlinkedQuotationIds: readonly string[]
  readonly accessReason: AccessReason | null
}

export type PaperLine = { readonly label: string; readonly text: string; readonly isState: boolean }

export type PaperPage = {
  readonly title: string
  readonly versionText: string
  readonly patientNameLines: readonly string[]
  readonly birthDateText: string
  readonly copyText: string | null
  readonly registrationChangeText: string | null
  readonly correctionText: string | null
  readonly lines: readonly PaperLine[]
  readonly referenceText: string
  readonly issuedText: string
  readonly pageText: string
}

export type PrintedPaper = { readonly printId: string; readonly pages: readonly PaperPage[] }

function rec(value: unknown): Record<string, unknown> {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new UnexpectedResponseError('紙の形が違います')
  return value as Record<string, unknown>
}

function str(value: unknown): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError('紙の文字の形が違います')
  return value
}

function list(value: unknown): unknown[] {
  if (!Array.isArray(value) || value.length === 0) throw new UnexpectedResponseError('紙の並びの形が違います')
  return value
}

/** 欠けた項目は null にせず断る（写しの枠や登録の変化の文が、知らせなく紙から落ちないように）。 */
const strOrNull = (value: unknown): string | null => (value === null ? null : str(value))

function parsePage(value: unknown): PaperPage {
  const p = rec(value)
  return {
    title: str(p.title),
    versionText: str(p.versionText),
    patientNameLines: list(p.patientNameLines).map(str),
    birthDateText: str(p.birthDateText),
    copyText: strOrNull(p.copyText),
    registrationChangeText: strOrNull(p.registrationChangeText),
    correctionText: strOrNull(p.correctionText),
    lines: list(p.lines).map((x) => {
      const l = rec(x)
      return { label: str(l.label), text: str(l.text), isState: l.isState === true }
    }),
    referenceText: str(p.referenceText),
    issuedText: str(p.issuedText),
    pageText: str(p.pageText),
  }
}

export function parsePrinted(value: unknown): PrintedPaper {
  const r = rec(value)
  const paper = rec(r.paper)
  const pages = list(paper.pages).map(parsePage)
  if (paper.pageCount !== pages.length) throw new UnexpectedResponseError('紙の枚数が合いません')
  return { printId: str(r.printId), pages }
}

/** 1つの版を刷る（刷った記録を残し、紙の中身を返す）。 */
export function printVersion(recordId: string, versionId: string, body: PrintBody): Promise<ApiResult<PrintedPaper>> {
  return call('POST', `/api/records/${encodeURIComponent(recordId)}/versions/${encodeURIComponent(versionId)}/prints`, parsePrinted, body)
}
