// 結び付けの取消の知らせに出す、その結果を載せた文書・記録の版（docs/specs/documents.md 7.4.4・23節。#550 の画面の設計 2節）。型・読み・文。
// - 項目がない・形が違う応答は null にし、「ない」と読ませない（画面は「読み込めませんでした」と出す）。
// - 記録がないことを「外に出ていない」「渡していない」と言い切らない（紙に渡した記録が残っていないだけのことがある）。
import { recordName } from '../records/recordPrintText'
import { purposeText } from '../records/recordPrintApi'
import { formatDate } from '../ui'

export type Copy = { readonly purpose: string; readonly lastPrintedOn: string; /** この知らせを読む医師が最後に刷った日（記録の版だけ）。 */ readonly myLastPrintedOn: string | null }

/** 版の状態。取り消した最後の版は isCurrent が true のままなので、必ず取消を先に見る。真偽が読めなければ null。 */
type VersionState = { readonly versionNumber: number; readonly isCurrent: boolean | null; readonly cancelled: boolean | null }

export type DocumentVersion = VersionState & {
  readonly documentId: string
  readonly kind: string
  readonly finalizedBy: string | null
  readonly draft: boolean
  readonly handoutPrinted: boolean
  readonly handedOver: boolean
  readonly lastHandedOverOn: string | null
  readonly copies: readonly Copy[]
}

export type RecordVersion = VersionState & {
  readonly versionId: string
  readonly recordType: string
  readonly serviceDate: string
  readonly finalizedBy: string | null
  readonly copies: readonly Copy[]
}

/** 取り消した報告か、残っている報告1件の、版の並び。null は読めなかった。 */
export type CitedVersions = { readonly documentVersions: readonly DocumentVersion[] | null; readonly recordVersions: readonly RecordVersion[] | null }

type Raw = Record<string, unknown>
const isRaw = (v: unknown): v is Raw => typeof v === 'object' && v !== null && !Array.isArray(v)
const bool = (v: unknown): boolean | null => (typeof v === 'boolean' ? v : null)
const text = (v: unknown): string | null => (typeof v === 'string' ? v : null)
/** 欠けた・形の違う項目。並びごと「読み込めませんでした」にする。 */
class Unreadable extends Error {}

function need<T>(value: T | null): T {
  if (value === null) throw new Unreadable()
  return value
}

function rows(value: unknown): Raw[] {
  if (!Array.isArray(value) || !value.every(isRaw)) throw new Unreadable()
  return value
}

function copies(value: unknown): Copy[] {
  return rows(value).map((c) => ({ purpose: need(text(c.purpose)), lastPrintedOn: need(text(c.lastPrintedOn)), myLastPrintedOn: text(c.myLastPrintedOn) }))
}

const versionNumber = (v: unknown): number => need(typeof v === 'number' && Number.isInteger(v) ? v : null)
const staffName = (v: unknown): string | null => (isRaw(v) ? text(v.displayName) : null)

function readable<T>(read: () => T): T | null {
  try {
    return read()
  } catch (e) {
    if (e instanceof Unreadable) return null
    throw e
  }
}

export function parseCitedVersions(value: Raw): CitedVersions {
  return {
    documentVersions: readable(() =>
      rows(value.documentVersions).map((d) => ({
        documentId: need(text(d.documentId)),
        kind: need(text(d.kind)),
        versionNumber: versionNumber(d.versionNumber),
        finalizedBy: staffName(d.finalizedBy),
        isCurrent: bool(d.isCurrent),
        cancelled: bool(d.cancelled),
        // 渡した・刷ったかどうかが読めないものを「記録がない」に入れない
        draft: need(bool(d.draft)),
        handoutPrinted: need(bool(d.handoutPrinted)),
        handedOver: need(bool(d.handedOver)),
        lastHandedOverOn: text(d.lastHandedOverOn),
        copies: copies(d.copies),
      })),
    ),
    recordVersions: readable(() =>
      rows(value.recordVersions).map((r) => ({
        versionId: need(text(r.versionId)),
        versionNumber: versionNumber(r.versionNumber),
        recordType: need(text(r.recordType)),
        serviceDate: need(text(r.serviceDate)),
        finalizedBy: staffName(r.finalizedBy),
        isCurrent: bool(r.isCurrent),
        cancelled: bool(r.voided),
        copies: copies(r.copies),
      })),
    ),
  }
}

/** なぜ自分に出ているか（知らない値も残す）。項目がなければ null。 */
export function parseInvolvement(value: unknown): readonly string[] | null {
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === 'string') : null
}

const kindNames: Partial<Record<string, string>> = { care_plan: '療養計画書', referral: '紹介状', other: 'その他の文書' }

export type Fact = { readonly text: string; readonly strong: boolean }

/** 並びの1行。voided は「第N版」のすぐ後に取消の札を出す。group は並びの順（4 は畳む）。 */
export type CitedLine = {
  readonly key: string
  readonly name: string
  readonly version: string
  readonly voided: boolean
  readonly state: string
  /** 確定した職員、または下書きであること。 */
  readonly by: string
  /** 刷った・渡した事実。strong は、紙が外に出たこと（患者に渡した・写しを刷った）。訂正の連絡が要るかを決める事実なので太字で出す。 */
  readonly facts: readonly Fact[]
  readonly group: 0 | 1 | 2 | 3 | 4
}

function stateOf(v: VersionState): { voided: boolean; state: string } {
  if (v.isCurrent === null || v.cancelled === null) return { voided: v.cancelled === true, state: '（状態を確かめられません）' }
  if (v.cancelled) return { voided: true, state: v.isCurrent ? '' : '（訂正済み）' }
  return { voided: false, state: v.isCurrent ? '（最新）' : '（訂正済み）' }
}

const copyText = (c: Copy): string => `写しを刷った（${purposeText(c.purpose)}　最後 ${formatDate(c.lastPrintedOn)}${c.myLastPrintedOn === null ? '' : `、あなたは ${formatDate(c.myLastPrintedOn)}`}）`
const out = (text: string): Fact => ({ text, strong: true })
const plain = (text: string): Fact => ({ text, strong: false })
const finalizedText = (name: string | null): string => `　確定 ${name ?? '不明な職員'}`

function documentLine(d: DocumentVersion): CitedLine {
  const head = { key: `document:${d.documentId}:${d.versionNumber}`, name: kindNames[d.kind] ?? `不明な種類の文書（${d.kind}）`, version: `第${d.versionNumber}版` }
  if (d.draft) return { ...head, voided: false, state: '', by: '　下書き（確定していません）', facts: [], group: 3 }
  const facts = [
    ...(d.handedOver ? [out(d.lastHandedOverOn === null ? '患者に渡した' : `患者に渡した（最後 ${formatDate(d.lastHandedOverOn)}）`)] : d.handoutPrinted ? [plain('渡すために刷った')] : []),
    ...d.copies.map((c) => out(copyText(c))),
    ...(d.handedOver ? [] : d.handoutPrinted ? [plain('渡した記録はありません')] : d.copies.length > 0 ? [plain('患者に渡した記録はありません')] : []),
  ]
  return {
    ...head,
    ...stateOf(d),
    by: finalizedText(d.finalizedBy),
    facts,
    group: d.handedOver ? 0 : d.copies.length > 0 ? 1 : d.handoutPrinted ? 2 : 4,
  }
}

function recordLine(r: RecordVersion): CitedLine {
  return {
    key: `record:${r.versionId}`,
    name: `${recordName(r.recordType)} ${formatDate(r.serviceDate)}`,
    version: `第${r.versionNumber}版`,
    ...stateOf(r),
    by: finalizedText(r.finalizedBy),
    facts: r.copies.map((c) => out(copyText(c))),
    group: r.copies.length > 0 ? 1 : 4,
  }
}

/** 渡した → 写しを刷った → 渡すために刷った → 下書き → 印刷の記録がない版（畳む）。同じ組の中は、文書が先で、応答の並びのまま。 */
export function citedLines(v: CitedVersions): readonly CitedLine[] {
  const all = [...(v.documentVersions ?? []).map(documentLine), ...(v.recordVersions ?? []).map(recordLine)]
  return [0, 1, 2, 3, 4].flatMap((g) => all.filter((x) => x.group === g))
}

/** 取り消した版の、渡した・刷った記録がある。その紙には「取消」と出ていない（取消の前に刷った紙と、後に刷った紙は、応答では分けられない）。 */
export function hasPrintedVoided(v: CitedVersions): boolean {
  return (v.documentVersions ?? []).some((d) => d.cancelled === true && (d.handedOver || d.handoutPrinted || d.copies.length > 0)) || (v.recordVersions ?? []).some((r) => r.cancelled === true && r.copies.length > 0)
}

/** 自分が刷った写し（目的・日付と、ほかの件数）。最も新しいもの。なければ null。 */
export function myPrintsText(v: CitedVersions): string | null {
  const mine = (v.recordVersions ?? []).flatMap((r) => r.copies.flatMap((c) => (c.myLastPrintedOn === null ? [] : [{ purpose: c.purpose, on: c.myLastPrintedOn }])))
  if (mine.length === 0) return null
  const latest = mine.reduce((a, b) => (b.on > a.on ? b : a))
  return `${purposeText(latest.purpose)}　${formatDate(latest.on)}${mine.length > 1 ? ` ほか ${mine.length - 1}件` : ''}`
}
