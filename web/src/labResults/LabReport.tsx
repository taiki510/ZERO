// 報告の表示（LX と LR で同じ部品。lab-results-review.md 13.4）と、確認済みにする確かめの窓（LC。13.5）。
// 値は届いた文字（valueText）のまま出し、数から作り直さない（HZ-529）。基準範囲との比べと検査会社の印は、言葉・形・置き場で分け、色を付けない（13.4 の「色」）。
// 確認の要求の patientId は画面が開いている患者、linkNo・resultIds は窓に出した 7.2 の応答から取る（LS-3）。窓を開くときに報告を読み直さない。
import { Fragment, useContext, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import type { FollowUpSummary } from '../labFollowUps/api'
import { FollowUpLines, type FollowUpActions } from '../labFollowUps/FollowUpLines'
import { useInstructStep, type InstructOutcome } from '../labFollowUps/useInstructStep'
import { doubtMark } from '../labFollowUps/specimenDoubt'
import { followUpStateKind, followUpStateText, METHOD_TEXT } from '../labFollowUps/state'
import steps from '../labFollowUps/steps.module.css'
import type { ExamVisit } from '../labFollowUps/visit'
import { WithdrawDialog, type WithdrawTarget } from '../labFollowUps/WithdrawDialog'
import { ForbiddenError, NetworkError, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, formatDate, formatDateOf, formatDateTime, formatTime, Mark, Notice, PatientNumber, StateLabel, Table, ZeroLook } from '../ui'
import { postReview, type LabReportDetail, type LabValue, type ReviewState } from './api'
import { PreviousUnlinks, UnlinkedElsewhereOnly } from './SameSpecimenNotices'
import { alreadyReviewedText, blockedReasonText, correctionText, followUpsAboveText, linkChangedText, referenceText, reviewHistoryLine } from './labText'
import { CandidatesNotice } from '../records/QuotationParts'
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

/** 別の報告で結び付けの取消ありの印（同じ検体かもしれない別の報告の取消。HZ-528）。取り込めていない訂正の印と同じ形で、1つにまとめない。 */
export function UnlinkedElsewhereMarkText() {
  return <span className={styles.caution}>別の報告で結び付けの取消あり</span>
}

/**
 * 報告の印（報告の並び・時系列の行。13.3・13.10、`ui-guidelines.md` 4節の検査結果の印）。印ごとに別の要素にし、検査会社の緊急の印・取り込めていない訂正・
 * 別の報告で結び付けの取消は注意の形（2px の破線・茶の文字）、基準範囲外は 1px の枠。どれもなければ「印なし」。
 */
export function ReportMarks({ urgent, outside, blocked, unlinkedElsewhere }: { urgent: boolean; outside: boolean; blocked: boolean; unlinkedElsewhere: boolean }) {
  if (!urgent && !outside && !blocked && !unlinkedElsewhere) return <span className={styles.quiet}>印なし</span>
  return (
    <span className={styles.marks}>
      {urgent && <span className={styles.caution}>検査会社の緊急の印あり</span>}
      {outside && <span className={styles.outside}>基準範囲外あり</span>}
      {blocked && <BlockedMarkText />}
      {unlinkedElsewhere && <UnlinkedElsewhereMarkText />}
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

/** 「これまで」の1つの値（13.3）。marks は日付の括弧の中に添える印で、当たるものを全部出す。caution は注意の形にする。 */
export type PreviousValue = { valueText: string; unit: string; collectedOn: string; marks: readonly { text: string; caution: boolean }[] }

/** 報告の知らせ。already は 409 already-reviewed の後で、文は表示している 7.2 の確認の履歴から書く。 */
export type ReportNotice = { kind: 'done' | 'warning' | 'error'; text: string } | { kind: 'already' }

type Props = {
  detail: LabReportDetail
  /** 診察画面の参照の面（exam）か、検査結果の画面（results）か。取消の囲みの形と、次にすることの文が変わる。 */
  place: 'exam' | 'results'
  /** 「本日」か「前回」か（LX。採取日が今日なら本日）。LR は省く。 */
  when?: string
  canConfirm: boolean
  onConfirm: () => void
  /** これまでの値（LX だけ。同じ系列の前の値を2つまで）と、単位の違う系列の単位。 */
  previous?: (v: LabValue) => { values: readonly PreviousValue[]; otherUnits: readonly string[] }
  notice?: ReportNotice | null
  /** 「対応」の欄（確認済みの報告にだけ出す。lab-result-followups.md 13.7 の3）。結果への対応を読めない職種では省く。 */
  followUp?: FollowUpActions
  /** 項目の行に［O欄に引用］を出すか（診察画面の参照の面だけ。record-quotations.md 14.3）。 */
  quotable?: boolean
  /** ［結び付けを確かめる］（検査結果の画面 LR だけ。診察画面には置かない。lab-results-import.md 13.8）。 */
  onCheckLink?: () => void
}

function PreviousLine({ values, otherUnits }: { values: readonly PreviousValue[]; otherUnits: readonly string[] }) {
  if (values.length === 0 && otherUnits.length === 0) return null
  // 印のある値が並ぶと1行に収まらないので、印のある値があれば1つずつ改行して並べる（13.3）。
  const marked = values.some((p) => p.marks.length > 0)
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
                {p.marks.map((m) => (
                  <Fragment key={m.text}>
                    。<span className={m.caution ? styles.caution : undefined}>{m.text}</span>
                  </Fragment>
                ))}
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
export function ReportView({ detail, place, when, canConfirm, onConfirm, previous, notice, followUp, quotable = false, onCheckLink }: Props) {
  const link = linkLine(detail)
  const reviewed = reviewedLine(detail)
  const checkLink = onCheckLink !== undefined && detail.liveLink !== null ? <Button onClick={onCheckLink}>結び付けを確かめる</Button> : null
  // 取消の囲みを出している間は、［結び付けを確かめる］を囲みの最後に置く（読んだ所から見えるように。同じボタンを2つ並べない）
  const undone = detail.liveLink?.previousUnlinks ?? null
  const inBox = undone !== null && undone.length > 0
  const noticeShown = notice == null ? null : notice.kind === 'already' ? { kind: 'warning' as const, text: alreadyReviewedText(detail) } : notice
  return (
    <article className={place === 'exam' ? `${styles.report} ${styles.reportExam}` : styles.report} aria-label={`検査結果 採取 ${formatDate(detail.collectedOn)}`}>
      <header className={styles.reportHead}>
        <h3 className={styles.reportTitle}>
          <span>
            検査結果{when !== undefined ? `　${when}` : ''}（採取 {formatDate(detail.collectedOn)}）
          </span>
          <ReviewStateLabel state={detail.reviewState} />
          {detail.corrected && <StateLabel kind="corrected">訂正あり</StateLabel>}
          {detail.blockedCorrections.length > 0 && <BlockedMarkText />}
          {detail.liveLink?.sameSpecimenUnlinked === true && <UnlinkedElsewhereMarkText />}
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
        {/* 操作の結果の知らせは、対応の欄や値が長くても隠れないよう、留める見出しの中に置く（UI-6-9） */}
        {noticeShown !== null && <Notice kind={noticeShown.kind}>{noticeShown.text}</Notice>}
      </header>
      <BlockedBox detail={detail} />
      {undone !== null ? (
        <PreviousUnlinks undone={undone} place={place} canUndo={place === 'exam' || checkLink !== null} action={checkLink} />
      ) : (
        detail.liveLink?.sameSpecimenUnlinked === true && <UnlinkedElsewhereOnly />
      )}
      {/* 対応の欄は留める見出しに入れない：メモは500字まで入り、留めると値と取り込めていない訂正の囲みを覆って読めなくなる（PR #1090 の臨床安全 S1・画面 U3） */}
      {followUp !== undefined && detail.reviewState === 'reviewed' && <FollowUpLines {...followUp} />}
      {link !== null && (
        <p className={`${styles.muted} ${styles.linkLine}`}>
          <span>{link}</span>
          {!inBox && checkLink}
        </p>
      )}
      {/* 引用の案内は、使う場所（値の並び）のすぐ前に置く。報告の並びの上に置くと、対応の欄のボタンを画面の外へ押し下げる（V-12。PR #1090 の画面 U4） */}
      {quotable && <CandidatesNotice kind="lab" />}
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
          {!inBox && checkLink}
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

/** 患者に伝えたか（7.1 の toldPatient・toldAt・toldMethod）。分からないものを「伝えていない」と言わない。 */
function toldLine(f: FollowUpSummary): string {
  if (f.toldPatient === null) return '（読み込めません）'
  if (!f.toldPatient) return '伝えていません（つながった連絡なし）'
  const at = f.toldAt !== null ? formatDateTime(f.toldAt).slice(5) : '日時は不明'
  return `伝えました（${at} ${METHOD_TEXT[f.toldMethod ?? ''] ?? '方法は不明'}）`
}

/** 訂正の後に確認し直す窓の「この報告への対応」（lab-result-followups.md 13.7 の3。見本 design/mocks/lf-reconfirm.html）。 */
function ReportFollowUps({ items, marks, onWithdraw }: { items: readonly FollowUpSummary[]; marks: ReadonlyMap<string, 'withdrawn' | 'unknown'>; onWithdraw?: (f: FollowUpSummary) => void }) {
  return (
    <div className={steps.form}>
      <Table
        caption={`この報告への対応（${items.length}件）`}
        rowKey={(f) => f.followUpId}
        rowLabel={(f) => `${f.name} ${f.memo ?? ''}`}
        emptyText="この報告への対応の指示はありません。"
        rows={items}
        columns={[
          {
            key: 'kind',
            header: '対応',
            cell: (f) => (
              <span className={steps.stack}>
                <span>{f.name}</span>
                <span>{f.memo ?? '（メモなし）'}</span>
              </span>
            ),
          },
          {
            key: 'state',
            header: '状態',
            cell: (f) => {
              const mark = marks.get(f.followUpId)
              if (mark === 'unknown') return '取り下げできたか分かりません'
              const state = mark === 'withdrawn' ? 'withdrawn' : f.state
              return (
                <span className={steps.stack}>
                  <StateLabel kind={followUpStateKind(state)}>{followUpStateText(state, f.linkUnlinked)}</StateLabel>
                  {f.specimenDoubt !== null && <Mark kind="caution">{doubtMark(f.specimenDoubt)}</Mark>}
                </span>
              )
            },
          },
          { key: 'told', header: '患者に伝えたか', cell: toldLine },
          {
            key: 'instructed',
            header: '指示',
            cell: (f) => (
              <span className={steps.stack}>
                <span>{f.instructedBy?.displayName ?? '不明な職員'}</span>
                <span>{formatDateTime(f.instructedAt).slice(5)}</span>
              </span>
            ),
          },
          {
            key: 'withdraw',
            header: '操作',
            cell: (f) => ((f.state === 'pending' || f.state === 'unreached') && marks.get(f.followUpId) === undefined && onWithdraw !== undefined ? <Button onClick={() => onWithdraw(f)}>取り下げる</Button> : ''),
          },
        ]}
      />
      <p className={steps.text}>閉じた指示で伝え直しが要るときは、確認の後に新しく指示します。</p>
    </div>
  )
}

/** 確認の続きに要るもの（結果への対応を使える医師だけ）。 */
export type ConfirmFollowUp = {
  /** この報告の、今までの指示（訂正の後に確認し直す窓に出す）。null は読めていない。 */
  readonly items: readonly FollowUpSummary[] | null
  /** 診察画面の受付（検査結果の画面から開いたときは null）。 */
  readonly visit: ExamVisit | null
  /** 確認した医師（自分）の氏名。 */
  readonly staffName: string
  /** 確認が済んだ（左の列の件数を読み直す）。窓はまだ開いている。 */
  readonly onReviewed?: () => void
  /** 続きの段が終わって窓を閉じる。reviewedAt は、済んだ確認の時刻。 */
  readonly onFinish: (o: InstructOutcome, reviewedAt: string) => void
}

/**
 * 確認済みにする確かめの窓（LC。13.5）。窓に出した detail の値の ID と結び付けの番号を送る。
 * followUp があるときは、確認が済んでも窓を閉じず、同じ窓を「続けて対応を指示する」の段に変える（lab-result-followups.md 13.7 の2。K-12）。
 */
export function ConfirmDialog({
  patient,
  detail,
  followUp,
  onCancel,
  onDone,
}: {
  patient: PatientDetail
  detail: LabReportDetail
  followUp?: ConfirmFollowUp
  /** changed：窓の中で指示を取り下げたので、読み直しが要る。 */
  onCancel: (changed: boolean) => void
  onDone: (o: ConfirmOutcome) => void
}) {
  const env = useContext(PatientsEnvContext)
  const cancelRef = useRef<HTMLButtonElement>(null)
  // 窓を開いたときに作り、送り直しでは同じものを使う（6.5 の2で冪等）。
  const requestId = useRef(crypto.randomUUID())
  const flying = useRef(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [reviewed, setReviewed] = useState<{ reviewId: string | null; at: string } | null>(null)
  const [withdrawing, setWithdrawing] = useState<WithdrawTarget | null>(null)
  const [marks, setMarks] = useState<ReadonlyMap<string, 'withdrawn' | 'unknown'>>(new Map())
  const [withdrawNotice, setWithdrawNotice] = useState<{ kind: 'done' | 'warning'; text: string } | null>(null)
  const step = useInstructStep({
    patient,
    detail,
    reviewId: reviewed?.reviewId ?? null,
    visit: followUp?.visit ?? null,
    active: reviewed !== null,
    leaveText: '対応を指示せずに閉じる',
    onFinish: (o) => followUp?.onFinish(o, reviewed?.at ?? new Date().toISOString()),
  })
  const link = detail.liveLink
  const resend = detail.reviewState === 'pending-corrected'
  const send = async () => {
    if (link === null || flying.current) return
    flying.current = true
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
        const at = result.value.reviewedAt ?? new Date().toISOString()
        if (followUp === undefined) {
          onDone({ kind: 'done', at })
          return
        }
        setReviewed({ reviewId: result.value.reviewId, at })
        followUp.onReviewed?.()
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
      flying.current = false
      setBusy(false)
    }
  }
  const patientBox = (
    <DialogPatient
      name={patient.name}
      nameKana={patient.nameKana}
      patientNumber={<PatientNumber value={patient.patientNumber} />}
      birth={formatBirth(patient.birthDate, patient.age)}
      sex={sexLabels[patient.sex]}
    />
  )
  // 窓を重ねない（UI-5-8）：取り下げの窓に入れ替え、終わったら確かめの窓に戻る（この窓の中身は残る）
  if (withdrawing !== null)
    return (
      <WithdrawDialog
        key={withdrawing.followUpId}
        patient={patient}
        target={withdrawing}
        onClose={(o) => {
          const id = withdrawing.followUpId
          setWithdrawing(null)
          if (o.kind === 'done') {
            setMarks((m) => new Map(m).set(id, 'withdrawn'))
            setWithdrawNotice({ kind: 'done', text: `「${withdrawing.name}」の指示を取り下げました（${formatTime(new Date())}）。` })
          } else if (o.kind === 'unknown') {
            setMarks((m) => new Map(m).set(id, 'unknown'))
            setWithdrawNotice({ kind: 'warning', text: `「${withdrawing.name}」の指示を取り下げできたか分かりません。［やめる］で閉じて、報告を読み直して確かめてください。` })
          } else if (o.kind === 'refused') setWithdrawNotice({ kind: 'warning', text: o.text })
        }}
      />
    )
  const next = reviewed !== null && followUp !== undefined
  const aboveText = followUp === undefined ? null : followUpsAboveText(followUp.items)
  const cancel = () => onCancel(marks.size > 0)
  return (
    <ZeroLook>
      <Dialog title={next ? '検査結果を確認済みにしました' : '検査結果を確認済みにする'} onCancel={next ? (step.busy ? undefined : step.leave) : busy ? undefined : cancel} initialFocus={cancelRef} focusTitleOnChange>
        {next && (
          <Notice kind="done">
            確認済みにしました（{formatDateTime(reviewed.at).slice(5)} {followUp.staffName}）。未確認の結果の一覧から消えました。
          </Notice>
        )}
        {patientBox}
        <DialogContext>
          <p>
            検査：採取 {formatDate(detail.collectedOn)}　届いた日 {formatDate(detail.reportedOn)}　{detail.sourceName}　受付番号 {detail.accessionNo}
          </p>
          {!next && (
            <>
              <p>
                指示した検査：{detail.orderedTests.length > 0 ? detail.orderedTests.join('、') : 'なし（指示のない結果）'}　届いた項目：{detail.items.length}項目（下の表）
              </p>
              {detail.blockedCorrections.length > 0 && <BlockedBox detail={detail} />}
              {aboveText !== null && (
                <p>
                  <strong>{aboveText}</strong>
                </p>
              )}
            </>
          )}
        </DialogContext>
        {next ? (
          <DialogBody label="続けて対応を指示する">
            <h3 className={steps.stepTitle}>続けて対応を指示する</h3>
            {step.body}
          </DialogBody>
        ) : (
          <DialogBody label="確認する値">
            {/* 取消の理由・結び付けた理由は長い（500字まで）ので、縮まない上の行でなく、スクロールする区画に置く（患者とボタンを押し出さない。UI-5-1） */}
            <PreviousUnlinks undone={link?.previousUnlinks ?? []} place="confirm" />
            {linkLine(detail) !== null && <p className={styles.asWritten}>{linkLine(detail)}</p>}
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
            {followUp !== undefined && followUp.items !== null && followUp.items.length > 0 && (
              <ReportFollowUps
                items={followUp.items}
                marks={marks}
                onWithdraw={
                  busy
                    ? undefined
                    : (f) => {
                        setWithdrawNotice(null)
                        setWithdrawing({ ...f, collectedOn: detail.collectedOn })
                      }
                }
              />
            )}
          </DialogBody>
        )}
        {!next && withdrawNotice !== null && <Notice kind={withdrawNotice.kind}>{withdrawNotice.text}</Notice>}
        {!next && error !== null && <Notice kind="error">{error}</Notice>}
        {next && step.notice}
        {next ? (
          step.actions
        ) : (
          <DialogActions
            cancel={
              <Button ref={cancelRef} onClick={cancel} disabled={busy}>
                やめる
              </Button>
            }
            action={
              <Button variant="heavy" onClick={() => void send()} busy={busy} busyText="確認済みにしています…" disabled={link === null}>
                確認済みにする
              </Button>
            }
          />
        )}
      </Dialog>
    </ZeroLook>
  )
}
