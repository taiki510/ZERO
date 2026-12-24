// 結果の側（ファイル）と選んだ患者・指示の、違いの出し方（docs/specs/lab-results-import.md 13.2 の5・13.6・13.7）。
// 違うかどうかは、すべてサーバーの値（differences・orderRefDiffers・collectedBeforeOrder・identityDiffers・orderRefDiffersWithoutOrder）で決める。
// 画面で値を見比べて「同じ」「違う」を決めない（カナのそろえ方などがサーバーとずれると、違いを見落とす）。
import { formatBirth, sexLabels } from '../patients/format'
import { formatDate, formatPatientNumber } from '../ui'
import type { LinkPreview, PreviewOrder, Subject } from './api'
import { fileSexText, notWritten } from './text'

export type CompareRow = { readonly label: string; readonly file: string; readonly zero: string; readonly mark: 'differs' | 'same' | 'not-written' | 'by-eye' }

const orWritten = (text: string) => (text !== '' ? text : notWritten)
/** ファイルの患者IDは、書かれたとおりに出す（7桁にそろえない。違うかどうかはサーバーが決める）。 */
const fileNumber = (s: Subject) => (s.patientNumber !== null && s.patientNumber !== '' ? s.patientNumber : notWritten)

/** 患者を選ぶ前に出す、ファイルの側だけの行（並びは比べた表と同じ）。 */
export function unsubjected(s: Subject): { label: string; file: string }[] {
  return [
    { label: '患者ID', file: fileNumber(s) },
    { label: '氏名', file: orWritten(s.name) },
    { label: 'カナ', file: orWritten(s.nameKana) },
    { label: '生年月日', file: s.birthDate !== '' ? formatDate(s.birthDate) : notWritten },
    { label: '性別', file: fileSexText(s.sex) },
  ]
}

export function compare(p: LinkPreview): CompareRow[] {
  const s = p.subject
  // ファイルに欄がないときは、同じと読ませない。サーバーが違うとしたら、そのまま「違う」。
  const mark = (differs: boolean, written: boolean) => (differs ? 'differs' : written ? 'same' : 'not-written')
  const [number, name, kana, birth, sex] = unsubjected(s)
  return [
    { ...number, zero: formatPatientNumber(p.patient.patientNumber), mark: mark(p.differences.patientNumber, s.patientNumber !== null && s.patientNumber !== '') },
    { ...name, zero: p.patient.name, mark: 'by-eye' },
    { ...kana, zero: p.patient.nameKana, mark: mark(p.differences.kana, s.nameKana !== '') },
    { ...birth, zero: formatBirth(p.patient.birthDate, p.patient.age), mark: mark(p.differences.birthDate, s.birthDate !== '') },
    { ...sex, zero: sexLabels[p.patient.sex], mark: mark(p.differences.sex, s.sex !== '') },
  ]
}

type Chosen = PreviewOrder | 'none' | null

const orderRefDiffers = (p: LinkPreview, choice: Chosen) => (choice === null ? false : choice === 'none' ? p.orderRefDiffersWithoutOrder : choice.orderRefDiffers)

/** 違う欄だけの行（窓 LC1 の表）。患者の欄に、選んだ指示の番号と採取日を足す。 */
export function differingRows(p: LinkPreview, choice: PreviewOrder | 'none'): CompareRow[] {
  const rows = compare(p).filter((r) => r.mark === 'differs')
  if (orderRefDiffers(p, choice))
    rows.push({ label: '指示の番号', file: p.fileOrderRef ?? notWritten, zero: choice === 'none' ? '指示を選ばずに結び付ける' : `${choice.labOrderId}（${formatDate(choice.serviceDate)} の指示）`, mark: 'differs' })
  return rows
}

/** 違う欄の名前（患者の欄は選んだ時点から、指示の番号と採取日は指示を選んだ後に加わる）。 */
export function differingLabels(p: LinkPreview, choice: Chosen): string[] {
  const labels = compare(p)
    .filter((r) => r.mark === 'differs')
    .map((r) => r.label)
  if (orderRefDiffers(p, choice)) labels.push('指示の番号')
  if (choice !== null && choice !== 'none' && choice.collectedBeforeOrder) labels.push('採取日（この指示より前）')
  return labels
}

/** 理由が要るか（6.3 の6 と同じ）。印のどれかがあるか、サーバーが違いがあるとした指示。 */
export function needsReason(p: LinkPreview, choice: Chosen): boolean {
  if (choice === null) return false
  return differingLabels(p, choice).length > 0 || (choice !== 'none' && choice.identityDiffers)
}

/** 比べていない欄（ファイルに書かれていない）。「違いはありません」を、全部が合ったと読ませない。 */
export function notCompared(p: LinkPreview): string[] {
  const labels = compare(p)
    .filter((r) => r.mark === 'not-written')
    .map((r) => r.label)
  if (p.fileOrderRef === null) labels.push('指示の番号')
  return labels
}
