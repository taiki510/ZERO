// 報告の表示（LX と LR で同じ部品。lab-results-review.md 13.4）と、確認済みにする確かめの窓（LC。13.5）。
// 値は届いた文字（valueText）のまま出し、数から作り直さない（HZ-529）。基準範囲との比べと検査会社の印は、言葉・形・置き場で分け、色を付けない（13.4 の「色」）。
// 確認の要求の patientId は画面が開いている患者、linkNo・resultIds は窓に出した 7.2 の応答から取る（LS-3）。窓を開くときに報告を読み直さない。
import { useContext, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, formatDate, formatDateOf, formatDateTime, Notice, PatientNumber, StateLabel } from '../ui'
import { postReview, type LabReportDetail, type LabValue, type ReviewState } from './api'
import { alreadyReviewedText, blockedReasonText, correctionText, linkChangedText, referenceText, reviewHistoryLine } from './labText'
import { QuoteButton } from '../records/QuoteButton'
import quoteStyles from '../records/quotations.module.css'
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

/**
 * 報告の印（報告の並び・時系列の行。13.3・13.10、`ui-guidelines.md` 4節の検査結果の印）。印ごとに別の要素にし、検査会社の緊急の印と取り込めていない訂正は
 * 注意の形（2px の破線・茶の文字）、基準範囲外は 1px の枠。どれもなければ「印なし」。
 */
export function ReportMarks({ urgent, outside, blocked }: { urgent: boolean; outside: boolean; blocked: boolean }) {
  if (!urgent && !outside && !blocked) return <span className={styles.quiet}>印なし</span>
  return (
    <span className={styles.marks}>
      {urgent && <span className={styles.caution}>検査会社の緊急の印あり</span>}
      {outside && <span className={styles.outside}>基準範囲外あり</span>}
      {blocked && <BlockedMarkText />}
    </span>
  )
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

/** 取り込めていない訂正の囲み（13.4 の「報告の上の段」）。届いた日は日本時間の日付（DB の時点は協定世界時で返るため、先頭の10文字を日付にしない）。 */
function BlockedBox({ detail }: { detail: LabReportDetail }) {
  const latest = [...detail.blockedCorrections].sort((a, b) => Date.parse(b.rejectedAt) - Date.parse(a.rejectedAt))[0]
  if (latest === undefined) return null
  const more = detail.blockedCorrections.length - 1
  const second =
    latest.reason === 'identity-changed'
      ? '患者・検体の情報が前の報告と違う訂正です。この結果がこの患者のものかを、検査会社に確かめてください。'
      : '表の値は訂正の前の値です。訂正の中身は検査会社に確かめてください。'
  return (
    <Notice kind="warning">
      <strong>取り込めていない訂正：</strong>この報告に、検査会社の訂正が届きましたが、取り込めていません（{formatDateOf(latest.rejectedAt)} 届いた。理由：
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

/** 見出しの3行目（確認済みの報告だけ。13.4 の見出し）。 */
function reviewedLine(detail: LabReportDetail): string | null {
  if (detail.reviewState !== 'reviewed') return null
  const last = detail.liveLink?.reviews.at(-1)
  if (last === undefined) return null
  return `確認済み：${last.reviewedBy?.displayName ?? '不明な職員'}　${formatDateTime(last.reviewedAt)}`
}

/** 「これまで」の1つの値（13.3）。mark は日付の括弧の中に添える文字。blocked は注意の形にする。 */
export type PreviousValue = { valueText: string; unit: string; collectedOn: string; mark: string | null; blocked: boolean }

/** 報告の知らせ。already は 409 already-reviewed の後で、文は表示している 7.2 の確認の履歴から書く。 */
export type ReportNotice = { kind: 'done' | 'warning' | 'error'; text: string } | { kind: 'already' }

type Props = {
  detail: LabReportDetail
  /** 「本日」か「前回」か（LX。採取日が今日なら本日）。LR は省く。 */
  when?: string
  canConfirm: boolean
  onConfirm: () => void
  /** これまでの値（LX だけ。同じ系列の前の値を2つまで）と、単位の違う系列の単位。 */
  previous?: (v: LabValue) => { values: readonly PreviousValue[]; otherUnits: readonly string[] }
  notice?: ReportNotice | null
  /** 項目の行に［O欄に引用］を出すか（診察画面の参照の面だけ。record-quotations.md 14.3）。 */
  quotable?: boolean
  /** ［結び付けを確かめる］（検査結果の画面 LR だけ。診察画面には置かない。lab-results-import.md 13.8）。 */
  onCheckLink?: () => void
}

function PreviousLine({ values, otherUnits }: { values: readonly PreviousValue[]; otherUnits: readonly string[] }) {
  if (values.length === 0 && otherUnits.length === 0) return null
  // 印のある値が並ぶと1行に収まらないので、印のある値があれば1つずつ改行して並べる（13.3）。
  const marked = values.some((p) => p.mark !== null)
  return (
    <span className={styles.history}>
      {values.length > 0 && (
        <>
          これまで：
          <span className={marked ? styles.historyLines : undefined}>
            {values.map((p, i) => (
              <span key={`${p.collectedOn}-${i}`}>
                {p.valueText}
                {p.unit !== '' ? ` ${p.unit}` : ''}（{formatDate(p.collectedOn).slice(5)}
                {p.mark !== null && (
                  <>
                    。<span className={p.blocked ? styles.caution : undefined}>{p.mark}</span>
                  </>
                )}
                ）{!marked && i < values.length - 1 ? '、' : ''}
              </span>
            ))}
          </span>
        </>
      )}
      {otherUnits.length > 0 && <span>単位が違う系列あり（{otherUnits.join('、')}）</span>}
    </span>
  )
}

/** 開いた報告（13.4）。見出しは区画の上に留める。 */
export function ReportView({ detail, when, canConfirm, onConfirm, previous, notice, quotable = false, onCheckLink }: Props) {
  const link = linkLine(detail)
  const reviewed = reviewedLine(detail)
  const checkLink = onCheckLink !== undefined && detail.liveLink !== null ? <Button onClick={onCheckLink}>結び付けを確かめる</Button> : null
  const noticeShown = notice == null ? null : notice.kind === 'already' ? { kind: 'warning' as const, text: alreadyReviewedText(detail) } : notice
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
          届いた日 {formatDate(detail.reportedOn)}　{detail.sourceName}　<span className={styles.nowrap}>受付番号 {detail.accessionNo}</span>
        </span>
        {reviewed !== null && <span className={styles.muted}>{reviewed}</span>}
        {noticeShown !== null && <Notice kind={noticeShown.kind}>{noticeShown.text}</Notice>}
      </header>
      <BlockedBox detail={detail} />
      {link !== null && (
        <p className={`${styles.muted} ${styles.linkLine}`}>
          <span>{link}</span>
          {checkLink}
        </p>
      )}
      <ul className={styles.items}>
        {detail.items.map((v) => {
          const prev = previous?.(v)
          return (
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
              {prev !== undefined && <PreviousLine values={prev.values} otherUnits={prev.otherUnits} />}
              {quotable && (
                <span className={quoteStyles.labRow}>
                  <QuoteButton sourceIds={[v.resultId]} collectedOn={detail.collectedOn} />
                </span>
              )}
            </li>
          )
        })}
      </ul>
      {link === null && detail.liveLink !== null && (
        <p className={`${styles.muted} ${styles.linkLine}`}>
          <span>結び付け：自動（患者ID・生年月日・性別が一致）</span>
          {checkLink}
        </p>
      )}
      <p className={styles.muted}>
        指示した検査：{detail.orderedTests.length > 0 ? detail.orderedTests.join('、') : 'なし（指示のない結果）'}　届いた項目：{detail.items.length}項目
      </p>
      <p className={styles.muted}>確認する医師：{detail.liveLink?.reviewer?.displayName ?? '不明'}</p>
      <p className={styles.muted}>{reviewHistoryLine(detail)}</p>
    </article>
  )
}

/** 確認の結果（画面が読み直しと知らせに使う）。link は結び付けが変わった（報告の外に知らせを出し、読み直しで報告が外れたら文を足す）。 */
export type ConfirmOutcome =
  | { kind: 'done'; at: string }
  | { kind: 'reread'; level: 'warning' | 'error'; text: string; readOnly?: boolean; link?: boolean }
  | { kind: 'already' }

export const notThisPatientText = 'この報告は、もうこの患者の結果ではありません。'

const conflictTexts: Record<string, string> = {
  'lab-report-changed-since-view':
    '確認の間に検査会社の訂正が届きました。確認済みにしていません。新しい値を出したので、見てからもう一度［確認済みにする］を押してください。',
  'request-id-reused': '確認済みにできませんでした。報告を読み直してから、もう一度［確認済みにする］を押してください。',
}

/** 確認済みにする確かめの窓（LC。13.5）。窓に出した detail の値の ID と結び付けの番号を送る。 */
export function ConfirmDialog({ patient, detail, onCancel, onDone }: { patient: PatientDetail; detail: LabReportDetail; onCancel: () => void; onDone: (o: ConfirmOutcome) => void }) {
  const env = useContext(PatientsEnvContext)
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
      if (type === 'lab-report-not-linked' || type === 'lab-report-link-conflict') {
        onDone({ kind: 'reread', level: 'warning', link: true, text: linkChangedText(detail.collectedOn) })
        return
      }
      if (type === 'already-reviewed') {
        onDone({ kind: 'already' })
        return
      }
      onDone({ kind: 'reread', level: 'warning', text: conflictTexts[type] ?? '確認済みにできませんでした。報告を読み直してから、もう一度［確認済みにする］を押してください。' })
    } catch (e) {
      if (e instanceof NetworkError) {
        setError('確認済みにできたか分かりません（通信が切れました）。もう一度［確認済みにする］を押してください。同じ操作として送るので、二重には記録されません。')
      } else if (e instanceof UnauthorizedError) {
        // ログインに戻す（窓と患者の情報は枠が消す。UI-6-8）。
        env.onUnauthorized()
      } else if (e instanceof ForbiddenError) {
        // セッションを問い直し（ロック中ならロック画面に移る。UI-6-6）、権限がないときの文を窓に出す（13.5 の表の 403）。
        env.onForbidden()
        setError('この操作の権限がありません。必要なら管理者に頼んでください。')
      } else {
        setError('確認済みにできませんでした。時間をおいてもう一度［確認済みにする］を押してください。同じ操作として送るので、二重には記録されません。')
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
              <th scope="col">単位</th>
              <th scope="col">基準範囲</th>
              <th scope="col">基準範囲との比べ</th>
              <th scope="col">検査会社の印</th>
            </tr>
          </thead>
          <tbody>
            {detail.items.map((v) => (
              <tr key={v.resultId}>
                <th scope="row">{v.itemName}</th>
                <td className={styles.value}>
                  {v.valueText}
                  {correctionText(v) !== null && <> {correctionText(v)}</>}
                </td>
                <td>{v.unit}</td>
                <td>{referenceText(v).replace(/^基準範囲 /, '')}</td>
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
