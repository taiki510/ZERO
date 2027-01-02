// 取り込みと照合の画面の言葉（docs/specs/lab-results-import.md 13.4・13.8・13.11）。英語の符号・欄の名前を画面に出さない。
import type { StaffRef } from '../patients/api'
import { formatDate, formatDateTime } from '../ui'
import type { ReportLink, Rejection, UnmatchedCount, UnmatchedRow } from './api'

const askSource = '検査会社に確かめ、直したファイルを取り込んでください。'
const receiveAgain = '検査会社から受け取り直して、取り込んでください。'
const checkFile = '選んだファイルを確かめてください。正しければ、検査会社に確かめてください。'
const split = '検査会社に、分けて送るよう頼んでください。'

/** 取り込みを拒んだ符号ごとの、理由と次にすること（13.4 の表。符号の出どころはサーバーの LabResultsEndpoints.RejectionTitle）。 */
const rejections: Record<string, { reason: string; next: string }> = {
  'file-too-large': { reason: 'ファイルが 1 MiB を超えています', next: askSource },
  'file-empty': { reason: 'ファイルの中身が空です', next: 'ファイルを選び直してください。' },
  'file-missing': { reason: 'ファイルが届きませんでした', next: 'ファイルを選び直してください。' },
  'file-name-invalid': { reason: 'ファイルの名前が長すぎるか、使えない文字があります', next: 'ファイルの名前を変えて、選び直してください。' },
  'multipart-invalid': { reason: 'ファイルを受け取れませんでした', next: 'ファイルを選び直して、もう一度取り込んでください。' },
  'encoding-invalid': { reason: '文字の形式（UTF-8）が違います', next: askSource },
  'trailer-missing': { reason: 'ファイルが途中で切れています（終わりの行がない）', next: receiveAgain },
  'trailer-count-mismatch': { reason: '結果の行の数が、ファイルに書かれた数と違います', next: receiveAgain },
  'empty-line': { reason: '空の行があります', next: askSource },
  'format-unknown': { reason: '検査結果のファイルではないか、読めない形式です', next: checkFile },
  'format-version-unsupported': { reason: '形式の版が違います', next: checkFile },
  'field-count': { reason: '欄の数が違います', next: askSource },
  'field-invalid': { reason: '決まりに合わない欄があります', next: askSource },
  'too-many-rows': { reason: '行が多すぎます', next: split },
  'line-too-long': { reason: '長すぎる行があります', next: askSource },
  'too-many-reports': { reason: '報告が多すぎます', next: split },
  'report-inconsistent': { reason: '同じ受付番号の行で、患者か日付が食い違っています', next: askSource },
  'duplicate-item': { reason: '同じ受付番号に、同じ項目が2回あります', next: askSource },
  'source-unknown': { reason: '登録していない検査会社のファイルです', next: 'ファイルが正しければ、検査会社の登録を管理者に頼んでください。' },
  'source-inactive': { reason: '「使わない」にした検査会社のファイルです', next: 'ファイルが正しければ、管理者に確かめてください。' },
}

/**
 * 拒否の欄の名前。出どころは2つ（ファイルを読む LabResultFileReader と、訂正を照らす LabReportCorrections）で、同じ日付に2つの名前がある
 * （collectionDate と collectedOn、reportDate と reportedOn）。拒否の行は名前のまま残るので、両方を訳す（13.4）。
 */
const rejectionFields: Record<string, string> = {
  recordType: '行の種類',
  format: '形式',
  formatVersion: '形式の版',
  sourceCode: '検査会社の符号',
  senderBatchId: '送信の番号',
  createdAt: '作成日時',
  accessionNo: '受付番号',
  orderRef: '指示の番号',
  patientNumber: '患者ID',
  subjectName: '氏名',
  subjectNameKana: 'カナ',
  birthDate: '生年月日',
  sex: '性別',
  collectionDate: '採取日',
  collectedOn: '採取日',
  reportDate: '届いた日',
  reportedOn: '届いた日',
  itemCode: '項目の符号',
  itemName: '項目の名前',
  valueKind: '値の種類',
  value: '値',
  unit: '単位',
  referenceLow: '基準範囲の下限',
  referenceHigh: '基準範囲の上限',
  referenceText: '基準範囲の文字',
  labFlag: '検査会社の印',
  resultRowCount: '結果の行の数',
}

const own = (map: Record<string, string>, key: string) => (Object.hasOwn(map, key) ? map[key] : null)
const rejectionFieldText = (field: string) => own(rejectionFields, field) ?? `不明な欄（${field}）`

/** 理由の文（「理由：」の後。これまでの取り込みの拒否の行も同じ文）。 */
export function rejectionReason(r: Rejection): string {
  const accession = r.accessionNo !== null ? `受付番号 ${r.accessionNo} の` : ''
  const line = r.line !== null ? `${r.line}行目` : null
  // 欄の名前は文の中に書くので、後ろは行だけ（13.4）。
  if (r.code === 'report-identity-changed')
    return `${accession}訂正で、患者・検体の情報${r.field !== null ? `（${rejectionFieldText(r.field)}）` : ''}が前の報告と違います${line !== null ? `（${line}）` : ''}`
  // 行も欄も付けない。応答の行はその報告の最初の行で、付けるとその行の項目の符号が誤っていると読める（13.4）。
  if (r.code === 'report-item-missing') return `${accession}訂正に、前の報告にあった項目がありません`
  const reason = r.code === 'report-date-regressed' ? `${accession}訂正の届いた日が、前の報告より古くなっています` : Object.hasOwn(rejections, r.code) ? rejections[r.code].reason : `不明な理由（${r.code}）`
  const field = r.field !== null ? `「${rejectionFieldText(r.field)}」` : null
  const where = line !== null && field !== null ? `${line}の${field}` : (line ?? field)
  return where === null ? reason : `${reason}（${where}）`
}

export function rejectionNext(code: string): string {
  if (code === 'report-identity-changed') return `${askSource}検体の取り違えの疑いがあります。`
  if (code === 'report-date-regressed') return `${askSource}古い報告が後から届いたことがあります。`
  return Object.hasOwn(rejections, code) ? rejections[code].next : askSource
}

/** 照合できなかった理由（7.3 の reason。13.11）。 */
const unmatchedReasons: Record<string, string> = {
  'no-order-ref': '指示の番号がない',
  'order-ref-invalid': '指示の番号の形が正しくない',
  'patient-number-missing': '患者IDがない',
  'patient-number-invalid': '患者IDの形が正しくない',
  'order-not-found': '指示の番号に当たる検査の指示がない',
  'patient-not-found': '患者IDに当たる患者がいない',
  'patient-order-mismatch': '患者IDと指示の患者が違う',
  'order-not-finalized': '検査の指示が確定していない',
  'order-cancelled': '検査の指示が取り消されている',
  'demographics-mismatch': '生年月日か性別が患者の情報と違う',
  'collected-before-order': '採取日が検査の指示の日より前',
  // 採取日か指示が同じだけで、同じ検体とは決まっていないので言い切らない（6.2.1）。同じ報告を取り消した行（unlinked）と読み分ける。
  'previously-unlinked': '前に結び付けを取り消した検体かもしれない',
}

/**
 * ファイルの指示の番号が、ZERO の依頼番号（K と数字。docs/specs/specimen-collection.md 3.1）の形か。依頼番号で返った結果だけ、
 * サーバーは自動の照合でカナも比べる（同 4.4.2）ので、画面の文を分ける。前からの識別子（UUID）は K で始まらない。
 */
export function byOrderNumber(orderRef: string | null): boolean {
  return orderRef !== null && /^K[0-9]+$/.test(orderRef)
}

export function unmatchedReasonText(row: Pick<UnmatchedRow, 'reason' | 'unlinkedAt' | 'subject'>): string {
  if (row.reason === 'unlinked') return `結び付けを取り消した${row.unlinkedAt !== null ? `（${monthDayTime(row.unlinkedAt)}）` : ''}`
  if (row.reason === 'demographics-mismatch' && byOrderNumber(row.subject.orderRef)) return '生年月日・性別・カナのどれかが患者の情報と違う'
  return own(unmatchedReasons, row.reason) ?? `不明な理由（${row.reason}）`
}

/**
 * 結び付けの違った欄（7.7 の differingFields。サーバーの LabResultMatching）。拒否の欄とは別の対応にする：
 * 同じ collectedOn が、ここでは「指示の日より前」の意味になる（13.4 の最後）。
 */
const differingFieldLabels: Record<string, string> = {
  patientNumber: '患者ID',
  orderRef: '指示の番号',
  birthDate: '生年月日',
  sex: '性別',
  kana: 'カナ',
  collectedOn: '採取日（検査の指示の日より前）',
}

export function differingFieldsText(fields: readonly string[]): string {
  return fields.map((f) => own(differingFieldLabels, f) ?? `不明な欄（${f}）`).join('、')
}

/** ファイルの性別の符号（M・F・U）。 */
export function fileSexText(code: string): string {
  return own({ M: '男', F: '女', U: '不明' }, code) ?? (code === '' ? notWritten : `不明な値（${code}）`)
}

export const notWritten = '（書かれていない）'

/** 職員の名前。応答に名前がなければ、そう書く。 */
export function staffText(staff: StaffRef | null): string {
  return staff?.displayName ?? '不明な職員'
}

/** 操作した職員。自分なら「あなた」（UI-6-7。自分かどうかは応答の byMe から）。 */
export function actorText(staff: StaffRef | null, byMe: boolean): string {
  return byMe ? 'あなた' : staffText(staff)
}

/** 「12/21」。一覧の採取日・届いた日（今の年の数日〜数週間のものなので年を省く。UW-4-1）。 */
export function monthDay(date: string): string {
  return formatDate(date).slice(5)
}

export function monthDayTime(at: string): string {
  return formatDateTime(at).slice(5)
}

export function methodText(link: Pick<ReportLink, 'method' | 'linkedBy'>, orderRef: string | null): string {
  if (link.method === 'auto') return byOrderNumber(orderRef) ? '自動（患者ID・生年月日・性別・カナが一致）' : '自動（患者ID・生年月日・性別が一致）'
  if (link.method === 'manual') return `手で結び付けた（${staffText(link.linkedBy)}）`
  return `不明な方法（${link.method}）`
}

/** 左の列の件数（13.1）。読めないときに0件と読ませない（UI-6-10）。 */
export function navCountText(count: UnmatchedCount | 'failed' | null): string {
  if (count === null) return ''
  if (count === 'failed') return '（件数を読み込めません）'
  return count.urgentCount > 0 ? `（${count.totalCount}件。緊急の印 ${count.urgentCount}件）` : `（${count.totalCount}件）`
}

/** すぐに結び付けられない緊急の結果の扱い（PR #1091 の臨床安全 R4）。結び付くまで医師の画面に出ないため。 */
export const urgentAdvice = '緊急の印のある結果をすぐに結び付けられないときは、検査会社の報告を医師に知らせてください。'

/** 理由の欄の上限（サーバーの決まり。500字まで）。 */
export const reasonLimit = 500

/** 空白だけの理由は、書いていないとみなす（サーバーと同じ。全角の空白・改行を含む）。 */
export function isBlank(text: string): boolean {
  return text.trim() === ''
}

/** 患者・検体の情報が違う訂正が届いているか（HZ-540）。 */
export function identityChanged(reasons: readonly string[]): boolean {
  return reasons.includes('identity-changed')
}
