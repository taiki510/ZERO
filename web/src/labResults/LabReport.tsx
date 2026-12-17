// 報告の表示（LX と LR で同じ部品。lab-results-review.md 13.4）と、確認済みにする確かめの窓（LC。13.5）。
// 値は届いた文字（valueText）のまま出し、数から作り直さない（HZ-529）。基準範囲との比べと検査会社の印は、言葉・形・置き場で分け、色を付けない（13.4 の「色」）。
// 確認の要求の patientId は画面が開いている患者、linkNo・resultIds は窓に出した 7.2 の応答から取る（LS-3）。窓を開くときに報告を読み直さない。
import { useRef, useState } from 'react'
import { NetworkError, type PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, formatDate, formatDateTime, Notice, PatientNumber, StateLabel } from '../ui'
import { postReview, type LabReportDetail, type LabValue, type ReviewState } from './api'
import { correctionText, referenceText } from './labText'
import styles from './labResults.module.css'

const urgentFlags = new Set(['P', 'HH', 'LL'])

/** 状態のラベル（未確認／未確認（訂正あり）／確認済み）。 */
export function ReviewStateLabel({ state }: { state: ReviewState }) {
  if (state === 'reviewed') return <StateLabel kind="acknowledged">確認済み</StateLabel>
  return <StateLabel kind="unconfirmed">{state === 'pending-corrected' ? '未確認（訂正あり）' : '未確認'}</StateLabel>
}

/** 取り込めていない訂正の印（注意の形の文字。色だけにしない）。 */
export function BlockedMarkText() {
  return <span className={styles.caution}>取り込めていない訂正あり</span>
}

/** 基準範囲との比べ（above・below は枠のラベル、within・not-compared は枠なしの淡い文字）。 */
export function ComparisonLabel({ v }: { v: Pick<LabValue, 'referenceComparison' | 'valueNumeric'> }) {
  switch (v.referenceComparison) {
    case 'above':
      return <span className={styles.outside}>基準範囲より上</span>
    case 'below':
      return <span className={styles.outside}>基準範囲より下</span>
    case 'within':
      return <span className={styles.quiet}>基準範囲内</span>
    default:
      return <span className={styles.quiet}>{v.valueNumeric === null ? '比べていない（文字の値）' : '比べていない（基準範囲がない）'}</span>
  }
}

const differingLabels: Record<string, string> = {
  patientNumber: '患者ID',
  orderRef: '指示',
  birthDate: '生年月日',
  sex: '性別',
  kana: 'カナ',
  collectedOn: '採取日（指示の診療日より前）',
}

const blockedReasonText: Record<string, string> = {
  'identity-changed': '患者・検体の情報が前の報告と違っていた',
  'item-missing': '前の報告にあった項目が欠けていた',
  'date-regressed': '報告日が前の報告より前だった',
  'blocked-by-other': '同じファイルの別の報告を取り込めなかった',
}

/** 取り込めていない訂正の囲み（13.4 の「報告の上の段」）。 */
function BlockedBox({ detail }: { detail: LabReportDetail }) {
  const latest = [...detail.blockedCorrections].sort((a, b) => (a.rejectedAt < b.rejectedAt ? 1 : -1))[0]
  if (latest === undefined) return null
  const more = detail.blockedCorrections.length - 1
  const second =
    latest.reason === 'identity-changed'
      ? '患者・検体の情報が前の報告と違う訂正です。この結果がこの患者のものかを、検査会社に確かめてください。'
      : '表の値は訂正の前の値です。訂正の中身は検査会社に確かめてください。'
  return (
    <Notice kind="warning">
      <strong>取り込めていない訂正：</strong>この報告に、検査会社の訂正が届きましたが、取り込めていません（{formatDate(latest.rejectedAt.slice(0, 10))} 届いた。理由：
      {blockedReasonText[latest.reason] ?? '不明'}）。{second}
      {more > 0 && `（ほか${more}件）`}
    </Notice>
  )
}

function linkLine(detail: LabReportDetail): string | null {
  const link = detail.liveLink
  if (link === null) return null
  if (link.method === 'manual' || link.differingFields.length > 0) {
    const fields = link.differingFields.map((f) => differingLabels[f] ?? f).join('・')
    const who = link.linkedBy?.displayName ?? ''
    const at = link.linkedAt !== null ? formatDateTime(link.linkedAt) : ''
    return `結び付け：手で結び付けた（${fields !== '' ? `違った欄：${fields}。` : ''}${link.reason !== null ? `理由：${link.reason}。` : ''}${who} ${at}）`
  }
  return null
}

function lastReviewLine(detail: LabReportDetail): string {
  const reviews = detail.liveLink?.reviews ?? []
  const last = reviews.at(-1)
  if (last === undefined) return '確認の履歴：なし'
  return `確認済み：${last.reviewedBy?.displayName ?? '不明な職員'}　${formatDateTime(last.reviewedAt)}`
}

type Props = {
  detail: LabReportDetail
  /** 「本日」か「前回」か（LX。採取日が今日なら本日）。LR は省く。 */
  when?: string
  canConfirm: boolean
  onConfirm: () => void
  /** これまでの値（LX だけ。項目ごとに前の値を2つまで）。 */
  previous?: (v: LabValue) => readonly { valueText: string; unit: string; collectedOn: string; mark: string | null }[]
  notice?: { kind: 'done' | 'warning' | 'error'; text: string } | null
}

/** 開いた報告（13.4）。見出しは区画の上に留める。 */
export function ReportView({ detail, when, canConfirm, onConfirm, previous, notice }: Props) {
  const link = linkLine(detail)
  return (
    <article className={styles.report} aria-label={`検査結果 採取 ${formatDate(detail.collectedOn)}`}>
      <header className={styles.reportHead}>
        <h3 className={styles.reportTitle}>
          <span>
            検査結果{when !== undefined ? `　${when}` : ''}（採取 {formatDate(detail.collectedOn)}）
          </span>
          <ReviewStateLabel state={detail.reviewState} />
          {detail.corrected && <StateLabel kind="corrected">訂正あり</StateLabel>}
          {detail.blockedCorrections.length > 0 && <BlockedMarkText />}
          {canConfirm && detail.reviewState !== 'reviewed' && detail.liveLink !== null && (
            <Button variant="heavy" onClick={onConfirm}>
              確認済みにする
            </Button>
          )}
        </h3>
        <span className={styles.muted}>
          届いた日 {formatDate(detail.reportedOn)}　{detail.sourceName}　受付番号 {detail.accessionNo}
        </span>
        {detail.reviewState === 'reviewed' && <span className={styles.muted}>{lastReviewLine(detail)}</span>}
        {notice != null && <Notice kind={notice.kind}>{notice.text}</Notice>}
      </header>
      <BlockedBox detail={detail} />
      {link !== null && <p className={styles.muted}>{link}</p>}
      <ul className={styles.items}>
        {detail.items.map((v) => (
          <li key={v.resultId} className={styles.item}>
            <span className={styles.itemName}>
              {urgentFlags.has(v.labFlag) && <span className={styles.caution}>検査会社の緊急の印あり</span>} {v.itemName}
            </span>
            <span className={styles.value}>
              {v.valueText}
              {v.unit !== '' ? ` ${v.unit}` : ''}
            </span>
            <span className={styles.itemMeta}>
              <span>{referenceText(v)}</span>
              <ComparisonLabel v={v} />
              <span>検査会社の印：{v.labFlag !== '' ? v.labFlag : 'なし'}</span>
              {correctionText(v) !== null && <StateLabel kind="corrected">{correctionText(v) ?? ''}</StateLabel>}
            </span>
            {previous !== undefined && previous(v).length > 0 && (
              <span className={styles.history}>
                これまで：
                {previous(v)
                  .map((p) => `${p.valueText}${p.unit !== '' ? ` ${p.unit}` : ''}（${formatDate(p.collectedOn).slice(5)}${p.mark !== null ? `。${p.mark}` : ''}）`)
                  .join('、')}
              </span>
            )}
          </li>
        ))}
      </ul>
      {link === null && detail.liveLink !== null && <p className={styles.muted}>結び付け：自動（患者ID・生年月日・性別が一致）</p>}
      <p className={styles.muted}>
        指示した検査：{detail.orderedTests.length > 0 ? detail.orderedTests.join('、') : 'なし（指示のない結果）'}　届いた項目：{detail.items.length}項目
      </p>
      <p className={styles.muted}>
        確認する医師：{detail.liveLink?.reviewer?.displayName ?? '不明'}　{lastReviewLine(detail)}
      </p>
    </article>
  )
}

/** 確認の結果（画面が読み直しと知らせに使う）。 */
export type ConfirmOutcome =
  | { kind: 'done'; at: string }
  | { kind: 'reread'; level: 'warning' | 'error'; text: string; readOnly?: boolean }

const conflictTexts: Record<string, string> = {
  'lab-report-changed-since-view':
    '確認の間に検査会社の訂正が届きました。確認済みにしていません。新しい値を出したので、見てからもう一度［確認済みにする］を押してください。',
  'lab-report-not-linked': 'この報告の結び付けが変わりました（取消か結び付け直し）。確認済みにしていません。',
  'lab-report-link-conflict': 'この報告の結び付けが変わりました（取消か結び付け直し）。確認済みにしていません。',
  'already-reviewed': 'この報告は、先に確認済みになっています。確認済みにしていません。',
  'request-id-reused': '確認済みにできませんでした。報告を読み直してから、もう一度［確認済みにする］を押してください。',
}

/** 確認済みにする確かめの窓（LC。13.5）。窓に出した detail の値の ID と結び付けの番号を送る。 */
export function ConfirmDialog({ patient, detail, onCancel, onDone }: { patient: PatientDetail; detail: LabReportDetail; onCancel: () => void; onDone: (o: ConfirmOutcome) => void }) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  // 窓を開いたときに作り、送り直しでは同じものを使う（6.5 の2で冪等）。
  const requestId = useRef(crypto.randomUUID())
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const link = detail.liveLink
  const resend = detail.reviewState === 'pending-corrected'
  const send = async () => {
    if (link === null) return
    setBusy(true)
    setError(null)
    try {
      const result = await postReview(detail.reportId, {
        requestId: requestId.current,
        patientId: patient.patientId,
        linkNo: link.linkNo,
        resultIds: detail.items.map((v) => v.resultId),
      })
      if (result.ok) {
        onDone({ kind: 'done', at: result.value.reviewedAt ?? new Date().toISOString() })
        return
      }
      const type = result.problem.type
      if (type === 'lab-result-context-mismatch') {
        onDone({ kind: 'reread', level: 'error', readOnly: true, text: 'この画面は、開いている患者と合いません。確認済みにしていません。患者を開き直してください。' })
        return
      }
      onDone({ kind: 'reread', level: 'warning', text: conflictTexts[type] ?? '確認済みにできませんでした。報告を読み直してから、もう一度［確認済みにする］を押してください。' })
    } catch (e) {
      if (e instanceof NetworkError) {
        setError('確認済みにできたか分かりません（通信が切れました）。もう一度［確認済みにする］を押してください。同じ操作として送るので、二重には記録されません。')
      } else {
        throw e
      }
    } finally {
      setBusy(false)
    }
  }
  return (
    <Dialog title="検査結果を確認済みにする" onCancel={busy ? undefined : onCancel} initialFocus={cancelRef}>
      <DialogPatient
        name={patient.name}
        nameKana={patient.nameKana}
        patientNumber={<PatientNumber value={patient.patientNumber} />}
        birth={formatBirth(patient.birthDate, patient.age)}
        sex={sexLabels[patient.sex]}
      />
      <DialogContext>
        <p>
          検査：採取 {formatDate(detail.collectedOn)}　届いた日 {formatDate(detail.reportedOn)}　{detail.sourceName}　受付番号 {detail.accessionNo}
        </p>
        {linkLine(detail) !== null && <p>{linkLine(detail)}</p>}
        <p>
          指示した検査：{detail.orderedTests.length > 0 ? detail.orderedTests.join('、') : 'なし（指示のない結果）'}　届いた項目：{detail.items.length}項目（下の表）
        </p>
        {detail.blockedCorrections.length > 0 && <BlockedBox detail={detail} />}
      </DialogContext>
      <DialogBody label="確認する値">
        <p>
          {resend ? `訂正で変わった値を含む ${detail.items.length}項目の値を確認済みにします。` : `この報告の ${detail.items.length}項目の値を確認済みにします。`}
          確認済みにすると、未確認の結果の一覧から消えます。取り消せません。
        </p>
        <table className={styles.dialogTable}>
          <thead>
            <tr>
              <th scope="col">項目</th>
              <th scope="col">値</th>
              <th scope="col">基準範囲</th>
              <th scope="col">比べ</th>
              <th scope="col">検査会社の印</th>
            </tr>
          </thead>
          <tbody>
            {detail.items.map((v) => (
              <tr key={v.resultId}>
                <th scope="row">{v.itemName}</th>
                <td className={styles.value}>
                  {v.valueText}
                  {v.unit !== '' ? ` ${v.unit}` : ''}
                  {correctionText(v) !== null && <> {correctionText(v)}</>}
                </td>
                <td>{referenceText(v)}</td>
                <td>
                  <ComparisonLabel v={v} />
                </td>
                <td>{v.labFlag !== '' ? v.labFlag : 'なし'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </DialogBody>
      {error !== null && <Notice kind="error">{error}</Notice>}
      <DialogActions
        cancel={
          <button ref={cancelRef} type="button" onClick={onCancel} disabled={busy}>
            やめる
          </button>
        }
        action={
          <Button variant="heavy" onClick={() => void send()} busy={busy} busyText="確認済みにしています…" disabled={link === null}>
            確認済みにする
          </Button>
        }
      />
    </Dialog>
  )
}
