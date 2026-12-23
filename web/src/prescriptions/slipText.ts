// 処方箋の画面の文（docs/specs/prescription-slips.md 17.4〜17.6）。文言はここから変えず、設計メモの表を写す。
import { staffName, type StaffRef } from '../patients/api'
import { formatDate, formatTime, formatDateTime } from '../ui'
import type { EncounterSlips, IssuedSlip, SlipBlocker, SlipContent, SlipPrescription } from './slipsApi'

/** 月日と時刻（紙の一覧。年は省く）。 */
export const shortDateTime = (at: string): string => formatDateTime(at).slice(5)

/** 院外・院内・取消を決める値。8.1（刷れない理由を持つ）と 8.4（院内か院外かを持つ）の両方の行で使う。 */
type Kind = { readonly state: string; readonly blockers?: readonly SlipBlocker[]; readonly dispensing?: string }

const has = (p: Kind, code: string) => p.blockers?.some((b) => b.code === code) === true

export const isCancelled = (p: Kind): boolean => p.state === 'cancelled' || has(p, 'prescription-cancelled')

/** 院内へ訂正されている（8.1 が院内の処方を返すのは、発行した後に訂正したときだけ）。 */
export const isInside = (p: Kind): boolean => !isCancelled(p) && (has(p, 'not-outside-dispensing') || p.dispensing === 'inside')

/** 院内・取消：刷るものがなく、見本も操作も出さない（17.2）。 */
export const nothingToPrint = (p: Kind): boolean => isCancelled(p) || isInside(p)

/** 処方のまとまりの見出し。取消は括弧を付けない（院外と読ませない）。 */
export const prescriptionHeading = (p: Kind & Pick<SlipPrescription, 'versionNumber'>): string => `処方 第${p.versionNumber}版${isCancelled(p) ? '' : isInside(p) ? '（院内）' : '（院外）'}`

/** 操作の帯の対象。 */
export const prescriptionTarget = (p: Kind & Pick<SlipPrescription, 'versionNumber'>): string => (isCancelled(p) ? `処方 第${p.versionNumber}版（取消）` : prescriptionHeading(p))

/** 紙の状態の言葉（17.5 の表）。知らない値は隠さずに出す。 */
export function slipStatusText(status: string, settlementOutcome: string | null): string {
  switch (status) {
    case 'current':
      return '今の紙'
    case 'replaced':
      return '再発行で置き換わった紙'
    case 'outdated':
      return '古い版の紙（始末が要る）'
    case 'settled':
      return settlementOutcome === null ? '始末した紙' : `始末した紙（${settlementText(settlementOutcome)}）`
    default:
      return `不明な状態（${status}）`
  }
}

export function settlementText(outcome: string): string {
  if (outcome === 'retrieved') return '回収した'
  if (outcome === 'pharmacy_notified') return '薬局に連絡した'
  return `不明な始末（${outcome}）`
}

const causeTexts: Record<string, string> = {
  print_failed: '紙が出なかった',
  damaged: '汚れた・破れた',
  lost: '患者が紛失した',
  other: 'その他',
  correction: '処方の訂正',
}

/** 紙の一覧の「第2回（患者が紛失した）」。 */
export function issueText(slip: IssuedSlip): string {
  if (slip.reissueCause === null) return `第${slip.issueNumber}回`
  const cause = causeTexts[slip.reissueCause] ?? `不明な理由（${slip.reissueCause}）`
  return `第${slip.issueNumber}回（${cause}${slip.reissueReason !== null ? `：${slip.reissueReason}` : ''}）`
}

/** 交付の記録で分けた、古い紙の始末の案内（17.5）。「手元にある」とは書かない。 */
export const handoverAdvice = (slip: IssuedSlip): string =>
  slip.handover !== null
    ? `患者が持ち帰りました（交付 ${handoverTime(slip)} ${staffName(slip.handover.handedBy)}）。薬局に連絡してください。`
    : '交付の記録がありません。紙が手元になければ薬局に連絡してください。'

/** 交付の時刻。発行と同じ日なら時刻だけ、違う日なら月日も出す（前の日の受付を今日見ても取り違えない）。 */
export function handoverTime(slip: IssuedSlip): string {
  if (slip.handover === null) return ''
  const at = slip.handover.handedAt
  return formatDateTime(at).slice(0, 10) === formatDateTime(slip.issuedAt).slice(0, 10) ? formatTime(at) : shortDateTime(at)
}

const waiverTexts: Record<string, string> = {
  pharmacy_inquiry: '薬局の問い合わせで変更に同意し、薬局が調剤を済ませた',
  not_handed_to_patient: 'この版の紙を患者に渡さない（医師の判断）',
  other: 'その他',
}

export const waiverReasonText = (w: { reason: string; note: string | null }): string => `${waiverTexts[w.reason] ?? `不明な理由（${w.reason}）`}${w.note !== null ? `。補足：${w.note}` : ''}`

/** 「医師（氏名）」。氏名を読めなければ「医師」だけにし、職員の ID を画面に出さない（17.3）。 */
export const doctorText = (name: string | null): string => (name === null ? '医師' : `医師（${name}）`)

export const correctingText = (name: string | null): string => `${doctorText(name)}が処方を訂正中です。訂正を確定するか破棄するよう、医師に頼んでください。`

/**
 * 職員の氏名。409 の本文は職員を ID だけで返すので、読み直した 8.1 の応答に出てくる職員から探す（18節の2）。
 * 見つからなければ null（画面には「別の職員」などと書き、ID を出さない）。
 */
export function staffNameIn(data: EncounterSlips | null, staffId: unknown): string | null {
  if (data === null || typeof staffId !== 'string') return null
  const all: (StaffRef | null | undefined)[] = data.prescriptions.flatMap((p) => [
    p.correctionInProgress?.author,
    p.finalized?.finalizedBy,
    p.outdatedBy?.by,
    p.slipWaiver?.recordedBy,
    ...p.slips.flatMap((s) => [s.issuedBy, s.handover?.handedBy, s.settlement?.settledBy]),
  ])
  return all.find((s) => s?.staffId === staffId)?.displayName ?? null
}

export type BlockerLine = {
  readonly text: string
  /** この行に［保険と資格確認］を置く。 */
  readonly insurance: boolean
}

const line = (b: SlipBlocker) => (b.lineNo === null ? '' : `行${b.lineNo}：`)

function blockerText(b: SlipBlocker, correctingBy: string | null): string {
  switch (b.code) {
    case 'total-quantity-missing':
      return `${line(b)}投与総量が入っていません。医師に処方の訂正を頼んでください。`
    case 'line-too-long-for-slip':
      return `${line(b)}薬名・分量・補足が長く、処方箋の1枚に収まりません。医師に、補足を短くする訂正を頼んでください。`
    case 'slip-frame-too-long':
      return '医療機関の所在地・患者の氏名・備考が長く、処方の欄に入る量が足りません。管理者に知らせてください。'
    case 'once-not-convertible':
      return `${line(b)}1回量が求められません（1日量が回数で割り切れません）。医師に処方の訂正を頼んでください。`
    case 'as-needed-requires-once':
      return `${line(b)}頓用の量が1日量で入っています。医師に処方の訂正を頼んでください。`
    case 'as-needed-requires-times':
      return `${line(b)}頓用が日数で出されています。医師に処方の訂正を頼んでください。`
    case 'correction-in-progress':
      return correctingText(correctingBy)
    case 'prescription-cancelled':
      return 'この処方は取消されています。処方箋は刷れません。'
    case 'not-outside-dispensing':
      return '院内処方に訂正されています。処方箋は刷れません。'
    case 'text-not-printable':
      return b.lineNo !== null
        ? `${line(b)}薬名か補足に、紙に刷れない文字（目に見えない制御の文字など）があります。医師に、補足を入れ直す訂正を頼んでください。補足のない行なら、管理者に知らせてください。`
        : '患者の氏名・保険の記号や番号・医療機関の情報・医師の氏名のどれかに、紙に刷れない文字（目に見えない制御の文字など）があります。管理者に知らせてください。'
    case 'too-many-pages-for-slip':
      return '行が多いか、薬名・補足が長く、処方箋が20枚を超えます。医師に、処方を分けるか補足を短くするよう頼んでください。'
    case 'facility-profile-missing':
      return '医療機関の情報（名称・所在地・医療機関コードなど）が登録されていません。管理者に登録を頼んでください。'
    case 'insurance-not-selected':
      return 'この受付の保険が選ばれていません。［保険と資格確認］で選んでください（保険を使わないときは、同じ窓の［保険なしで受け付ける］を押します）。'
    case 'insurance-selection-stale':
      return '選んだ保険が、後で直されたか取り消されています。［保険と資格確認］で選び直してください。'
    case 'insurance-patient-mismatch':
      return '選んだ保険がこの患者のものと確かめられません。刷らずに管理者に知らせてください。'
    case 'insurance-too-many-public-expenses':
      return '公費が3つ以上選ばれています。処方箋に載せられる公費は2つまでです。［保険と資格確認］で選び直してください。'
    default:
      return `刷れない理由があります（${b.code}）。管理者に知らせてください。`
  }
}

const insuranceCodes = new Set(['insurance-not-selected', 'insurance-selection-stale', 'insurance-too-many-public-expenses'])

/** 刷れない理由の、出す順と絞り方（17.6）。原因を先に出し、原因を直せば消える結果は頼みの文にしない。 */
export function blockerLines(blockers: readonly SlipBlocker[], correctingBy: string | null): BlockerLine[] {
  const only = blockers.find((b) => b.code === 'prescription-cancelled') ?? blockers.find((b) => b.code === 'not-outside-dispensing')
  const toLine = (b: SlipBlocker): BlockerLine => ({ text: blockerText(b, correctingBy), insurance: insuranceCodes.has(b.code) })
  if (only !== undefined) return [toLine(only)]
  const correcting = blockers.filter((b) => b.code === 'correction-in-progress').slice(0, 1)
  const rest = blockers.filter((b) => b.code !== 'correction-in-progress')
  const frame = rest.find((b) => b.code === 'slip-frame-too-long')
  if (frame === undefined) return [...correcting, ...rest].map(toLine)
  const longLines = rest.filter((b) => b.code === 'line-too-long-for-slip').map((b) => `行${b.lineNo ?? '不明'}`)
  const tooMany = rest.some((b) => b.code === 'too-many-pages-for-slip')
  const others = rest.filter((b) => b !== frame && b.code !== 'line-too-long-for-slip' && b.code !== 'too-many-pages-for-slip')
  return [
    ...correcting.map(toLine),
    toLine(frame),
    ...(longLines.length > 0
      ? [{ text: `${longLines.join('・')} も1枚に収まりませんが、上の理由を直すと収まることがあります。`, insurance: false }]
      : tooMany
        ? [{ text: '枚数も20枚を超えますが、上の理由を直すと減ることがあります。', insurance: false }]
        : []),
    ...others.map(toLine),
  ]
}

/** 保険の組の文（窓）。紙に刷る値（8.1 の preview）だけから作る。 */
export function insuranceText(c: SlipContent): string {
  const main = c.insurance.main
  const mainText =
    main === null
      ? 'なし'
      : `保険者番号 ${main.insurerNumber}　記号・番号 ${main.symbol ?? '（記号なし）'}・${main.number ?? '（番号なし）'}${main.branch !== null ? `（枝番）${main.branch}` : ''}　${relationshipText(c.patient.relationship)}`
  const publics = c.insurance.publicExpenses
  const publicText = publics.length === 0 ? 'なし' : publics.map((p) => `公費負担者番号 ${p.payerNumber}　受給者番号 ${p.recipientNumber ?? '（番号なし）'}`).join('、')
  return `主保険：${mainText}／公費：${publicText}`
}

/** 紙の「区分」。保険を使わないときは空。知らない値は隠さずに出す。 */
export function relationshipText(relationship: string | null): string {
  if (relationship === null) return ''
  if (relationship === 'insured') return '被保険者'
  if (relationship === 'dependent') return '被扶養者'
  return `不明な区分（${relationship}）`
}

export const pagesText = (c: SlipContent): string => (c.pages.length === 1 ? 'A5 で1枚' : `A5 で${c.pages.length}枚に分かれます`)

/** 「2026/10/21（水）」。暦の日（YYYY-MM-DD）の曜日は、端末の地域に左右されないよう UTC で求める。 */
export function dateWithWeekday(date: string): string {
  const day = new Date(`${date}T00:00:00Z`).getUTCDay()
  return Number.isNaN(day) ? formatDate(date) : `${formatDate(date)}（${'日月火水木金土'[day]}）`
}

/** 窓の形（17.4 の表）。まだ発行していない／訂正の後の版の最初の紙／同じ版をもう一度。 */
export type SlipForm = 'first' | 'correction' | 'reissue'

export function slipForm(rx: SlipPrescription): SlipForm {
  const reissue = rx.preview?.reissue ?? null
  if (reissue === null) return 'first'
  return reissue.cause === 'correction' ? 'correction' : 'reissue'
}

/** 発行の応答が、別の患者を開いた後に届いた（17.3 の2）。 */
export const OTHER_PATIENT_TEXT = '別の患者を開いたため、発行の結果を画面に出しませんでした。発行は記録されています。処方箋の画面を開き直して、紙の一覧を確かめてください。'

/** 前の日の受付の処方を、初めて刷るときの注意（17.3）。日付は 8.1 の値で、画面で計算しない。 */
export function firstLateText(serviceDate: string, preview: SlipContent): string {
  return `この処方は ${dateWithWeekday(serviceDate)}の受付のもので、処方箋をまだ一度も発行していません。今刷ると、交付年月日が今日（${preview.slipDateText}）の新しい処方箋になり、薬局でそのまま使えます。刷る前に医師に確かめてください。`
}
