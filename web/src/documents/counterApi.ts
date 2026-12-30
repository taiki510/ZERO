// 文書の一覧と窓口（DO）が呼ぶ口：渡す紙・印刷・交付・訂正の開始・取消・知らせの確かめ（docs/specs/documents.md 6.6〜6.9・7.1・7.3）。
// 応答の患者・受付・文書の ID と、届いた紙が窓で確かめた紙と同じかは、ここでは照らさない（照らす相手は画面が持つ。20.13 の4・20.8）。
import { UnexpectedResponseError } from '../auth/session'
import { call, type ApiResult } from '../patients/api'
import type { PrintPurpose } from '../records/recordPrintApi'
import {
  at, enc, list, num, optStr, orNull, parseDocument, parseHead, parseNotice, parseVersion, parseVersionRow, rec, str, targetQuery,
  type Acknowledged, type DocumentField, type DocumentHead, type DocumentNotice, type DocumentRead, type FinalizedVersion, type Target, type VersionRow,
} from './api'

// ---------- 渡す紙（6.8・20.11。サーバーが割った行のまま） ----------

export type DocumentPaperLine = { readonly label: string; readonly text: string; readonly isState: boolean }
export type DocumentPaperPage = {
  readonly title: string
  readonly versionText: string
  readonly patientNameLines: readonly string[]
  readonly birthDateText: string
  readonly copyText: string | null
  readonly registrationChangeText: string | null
  readonly correctionText: string | null
  readonly lines: readonly DocumentPaperLine[]
  /** 文書の番号と出力日時。刷る前の紙（GET）では null。 */
  readonly referenceText: string | null
  readonly issuedText: string | null
  readonly pageText: string
}

function parsePages(value: unknown): readonly DocumentPaperPage[] {
  const r = rec(value)
  const pages = list(r.pages).map((v) => {
    const p = rec(v)
    return {
      title: str(p.title, '紙の題'),
      versionText: str(p.versionText, '紙の版'),
      patientNameLines: list(p.patientNameLines).map((x) => str(x, '紙の氏名')),
      birthDateText: str(p.birthDateText, '紙の生年月日'),
      copyText: optStr(p.copyText),
      registrationChangeText: optStr(p.registrationChangeText),
      correctionText: optStr(p.correctionText),
      lines: list(p.lines).map((x) => {
        const l = rec(x)
        return { label: str(l.label, '紙の行'), text: str(l.text, '紙の行'), isState: l.isState === true }
      }),
      referenceText: optStr(p.referenceText),
      issuedText: optStr(p.issuedText),
      pageText: str(p.pageText, '紙のページ'),
    }
  })
  if (pages.length === 0 || num(r.pageCount, '紙の枚数') !== pages.length) throw new UnexpectedResponseError('紙の枚数が合いません')
  return pages
}

/** 紙の全体。版の読みの copyPaper と、写しの印刷の応答の紙（6.8）。 */
export type DocumentPaper = { readonly layoutVersion: number; readonly pages: readonly DocumentPaperPage[] }
const parsePaper = (value: unknown): DocumentPaper => ({ layoutVersion: num(rec(value).layoutVersion, '紙の割り方の版'), pages: parsePages(value) })

/** 紙の中身を比べる文字。文書の番号と出力日時は、刷るときに決まるので外す。 */
const pagePrint = (p: DocumentPaperPage): string =>
  JSON.stringify([p.title, p.versionText, p.patientNameLines, p.birthDateText, p.copyText, p.registrationChangeText, p.correctionText, p.lines.map((l) => [l.label, l.text, l.isState]), p.pageText])

/** 紙の足に刷る文書の番号（DocumentPaper.cs の ReferenceOf と同じ作り）。 */
export const referenceOf = (documentId: string, printNumber: number): string => `${documentId.slice(0, 8)}-${documentId.slice(-4)}-${printNumber}`.toUpperCase()

/** 届いた紙が、窓で確かめた紙（同じ患者・文書・版の、同じ中身）か。全部のページを見る（20.8）。 */
export const isSamePaper = (seen: readonly DocumentPaperPage[], issued: IssuedPaper, documentId: string): boolean =>
  seen.length === issued.pages.length && issued.pages.every((p, i) => pagePrint(p) === pagePrint(seen[i]!) && p.referenceText === referenceOf(documentId, issued.printNumber))

// ---------- 選んだ文書 ----------

/** 医師が確かめた知らせの記録。 */
export type Acknowledgement = DocumentNotice & { readonly acknowledgedByName: string | null; readonly acknowledgedAt: string }

export type CounterDocument = DocumentHead & {
  readonly patientId: string
  /** 文書の頭と、書き手の下書き（DW と同じ形）。 */
  readonly read: DocumentRead
  /** 今の版の行（確定した版がなければ null）。 */
  readonly current: VersionRow | null
  /** 今の版の中身。医師だけに返る。 */
  readonly content: FinalizedVersion | null
  readonly paper: readonly DocumentPaperPage[] | null
  readonly acknowledgements: readonly Acknowledgement[]
  readonly cancellationReason: string | null
}

const parseAcknowledgements = (value: unknown): readonly Acknowledgement[] =>
  list(value).map((x) => ({ ...parseNotice(x), acknowledgedByName: optStr(rec(x).acknowledgedByName), acknowledgedAt: str(rec(x).acknowledgedAt, '確かめた時刻') }))

export const fieldSources = (f: DocumentField) => (f.source === null ? f.sources : [f.source, ...f.sources])
/** 中身のある応答（医師）には、一覧の行の sources がない。欄の出所から作る。 */
const rowWithSources = (version: unknown, content: FinalizedVersion): VersionRow => ({ ...parseVersionRow(version), sources: content.fields.flatMap((f) => fieldSources(f).map((s) => ({ fieldKey: f.fieldKey, ...s }))) })

export function fetchCounterDocument(documentId: string, t: Target, accessReason: string | null): Promise<ApiResult<CounterDocument>> {
  return call('GET', `${at(documentId)}?${targetQuery(t, accessReason)}`, (v) => {
    const r = rec(v)
    const read = parseDocument(v)
    const version = r.version === null || r.version === undefined ? null : rec(r.version)
    const content = version === null || version.fields === undefined ? null : parseVersion(version)
    return {
      ...parseHead(v),
      patientId: read.patientId,
      read,
      current: version === null ? null : content === null ? parseVersionRow(version) : rowWithSources(version, content),
      content,
      paper: orNull(r.paper, parsePages),
      acknowledgements: version === null || version.acknowledgements === undefined ? [] : parseAcknowledgements(version.acknowledgements),
      cancellationReason: optStr(r.cancellationReason),
    }
  })
}

// ---------- 写しの窓が読む版（7.1。医師だけ） ----------

/** 古い版も読む。paper は、この版をいま写しとして刷ったときの紙（欄の印と同じ1回の読みから、サーバーが組み立てる）。 */
export type CopyVersion = {
  readonly documentId: string
  readonly patientId: string
  readonly version: VersionRow
  readonly content: FinalizedVersion
  readonly acknowledgements: readonly Acknowledgement[]
  readonly paper: DocumentPaper
}

export function fetchCopyVersion(documentId: string, versionId: string, t: Target, accessReason: string | null): Promise<ApiResult<CopyVersion>> {
  return call('GET', `${at(documentId)}/versions/${enc(versionId)}?${targetQuery(t, accessReason)}`, (v) => {
    const r = rec(v)
    const content = parseVersion(r)
    const paper = parsePaper(r.copyPaper)
    if (paper.pages.some((p) => p.copyText === null)) throw new UnexpectedResponseError('写しの紙ではありません')
    return { documentId: str(r.documentId, '文書ID'), patientId: str(r.patientId, '患者ID'), version: rowWithSources(r, content), content, acknowledgements: parseAcknowledgements(r.acknowledgements), paper }
  })
}

// ---------- 渡し方 ----------

export type HandoverMethod = { readonly methodId: string; readonly label: string }

/** 使っている渡し方を、設定の順に。 */
export function fetchHandoverMethods(): Promise<ApiResult<readonly HandoverMethod[]>> {
  return call('GET', '/api/document-handover-methods', (v) =>
    list(rec(v).methods)
      .map(rec)
      .filter((m) => m.active === true)
      .map((m) => ({ methodId: str(m.methodId, '渡し方ID'), label: str(m.label, '渡し方の名前') })),
  )
}

// ---------- 書き込み ----------

export type Sent = Target & { readonly requestId: string }

export type PrintBody = Sent & { readonly versionId: string; readonly printKind: 'handout'; readonly acknowledgedDemographicsVersionId?: string; readonly accessReason?: string }
export type IssuedPaper = { readonly printId: string; readonly printNumber: number; readonly printedAt: string; readonly pages: readonly DocumentPaperPage[] }

const parseIssued = (r: Record<string, unknown>) => ({ printId: str(r.printId, '印刷ID'), printNumber: num(r.printNumber, '印刷の番号'), printedAt: str(r.printedAt, '印刷の時刻') })

export const printDocument = (documentId: string, body: PrintBody): Promise<ApiResult<IssuedPaper>> =>
  call('POST', `${at(documentId)}/prints`, (v) => ({ ...parseIssued(rec(v)), pages: parsePages(rec(v).paper) }), body)

/** 写し。渡すための印刷とは別の本文にする（基本情報の版は送らない。6.8）。 */
export type CopyBody = Sent & { readonly versionId: string; readonly printKind: 'copy'; readonly purpose: PrintPurpose; readonly acknowledgedUnlinkedSourceIds: readonly string[]; readonly accessReason?: string }
export type IssuedCopy = IssuedPaper & DocumentPaper

export const printCopy = (documentId: string, body: CopyBody): Promise<ApiResult<IssuedCopy>> =>
  call('POST', `${at(documentId)}/prints`, (v) => ({ ...parseIssued(rec(v)), ...parsePaper(rec(v).paper) }), body)

export type HandoverBody = Sent & {
  readonly versionId: string
  readonly methodId: string
  readonly handoverEncounterId: string | null
  readonly acknowledgedDemographicsVersionId?: string
  readonly notPrintedAcknowledged?: boolean
}

export const recordHandover = (documentId: string, body: HandoverBody): Promise<ApiResult<{ readonly handedAt: string }>> =>
  call('POST', `${at(documentId)}/handovers`, (v) => ({ handedAt: str(rec(v).handedAt, '交付の時刻') }), body)

export const startCorrection = (documentId: string, body: Sent & { readonly baseVersionId: string }): Promise<ApiResult<null>> => call('POST', `${at(documentId)}/corrections`, () => null, body)

export const cancelDocument = (documentId: string, body: Sent & { readonly versionId: string; readonly reason: string }): Promise<ApiResult<null>> => call('POST', `${at(documentId)}/cancellation`, () => null, body)

export type AcknowledgeBody = Sent & { readonly versionId: string; readonly acknowledged: readonly Acknowledged[] }

export const acknowledgeNotices = (documentId: string, body: AcknowledgeBody): Promise<ApiResult<null>> => call('POST', `${at(documentId)}/acknowledgements`, () => null, body)
