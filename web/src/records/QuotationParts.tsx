// O欄への引用の画面の部品（#535。docs/specs/record-quotations.md 14節。見本 design/mocks/quote-exam.html・quote-states.html）。
// - 引用の並び（QuotationList）：下書きの O の欄・確定の窓・確定した記録・版の中身で同じ形。値は書き換えられない行で、出所の札と状態の印を文字で出す。
// - 参照の面のボタン（QuoteButton）：候補にある値にだけ出す。
import { useContext, useEffect, useState, type ReactNode } from 'react'
import { formatPatientNumber } from '../patients/format'
import { useFailureText } from '../patients/env'
import { staffName, type PatientDetail } from '../patients/api'
import { clinicToday } from '../patients/insurance/text'
import { Button, Dialog, DialogActions, DialogBody, formatDate, formatDateOf, formatTime, Notice } from '../ui'
import { QuoteContext } from './quotationContext'
import { fetchPreinterviewVersions, type PreinterviewRow } from './preinterview'
import {
  countStates,
  groupQuotations,
  maxQuotations,
  pairBloodPressure,
  recorderText,
  sourceTag,
  stateMarks,
  valueParts,
  valueText,
  type PreinterviewCandidate,
  type QuotationGroup,
  type QuotationPlace,
  type QuotedValue,
  type Quotation,
  type QuoteLine,
} from './quotations'
import styles from './quotations.module.css'
import parts from './recordParts.module.css'
import { PreinterviewView } from './PreinterviewView'
import { QuoteButton } from './QuoteButton'

/** 状態の件数の札（0件は出さない。「変わった」と「確かめられない」を分ける。14.7）。 */
export function StateCounts({ groups }: { groups: readonly QuotationGroup[] }) {
  const { changed, unknown } = countStates(groups)
  return (
    <>
      {changed > 0 && <span className={styles.mark}>出所が変わった {changed}件</span>}
      {unknown > 0 && <span className={styles.mark}>出所を確かめられない {unknown}件</span>}
    </>
  )
}

function Value({ values }: { values: readonly QuotedValue[] }) {
  const p = valueParts(values)
  return (
    <span className={styles.value}>
      <span className={styles.name}>{p.name}</span>{' '}
      {/* 値と単位は折らない（別の行に分かれると、値を読み違える。UI-8-5。#821） */}
      <span className={styles.amount}>
        <span className={styles.num}>{p.value}</span>
        {p.unit !== '' && ` ${p.unit}`}
      </span>
    </span>
  )
}

/** 取り消された検査結果の囲み（値の前に読ませる。HZ-528）。children は次にすること。 */
function WithdrawnLab({ children }: { children: ReactNode }) {
  return (
    <div className={styles.withdrawnLab}>
      <b>この患者の結果として取り消された検査結果です。</b>別の患者の結果だった可能性があります。{children}
    </div>
  )
}

/** 保存の衝突の見比べの「引用した値」（#1508・#1521）。値の行は文で出し、状態の印は O の欄の引用と同じ文・同じ形で添える（14.7）。操作は置かない。 */
export function ConflictQuotes({ lines }: { lines: readonly QuoteLine[] }) {
  return (
    <div className={`${parts.text} ${styles.conflictQuotes}`}>
      <strong>引用した値</strong>：{lines.length === 0 && '（なし）'}
      {lines.map((l, i) => (
        <div key={i}>
          {l.withdrawnLab && <WithdrawnLab>選んだ後に、この引用を外してください。</WithdrawnLab>}
          {l.text}
          {l.marks.length > 0 && (
            <span className={styles.marks}>
              {l.marks.map((m) => (
                <span key={m} className={styles.mark}>
                  {m}
                </span>
              ))}
            </span>
          )}
        </div>
      ))}
    </div>
  )
}

/**
 * 引用の1行。actions は値の右の操作、below は印の下（今の値など）。
 * advice：取り消された検査結果の囲みの、次にすること。既定の文の操作（引用を外す・記録を訂正する）ができない所（追記。#658）では、できることだけを渡す。
 */
export function QuotationItem({ group, place, actions, below, advice }: { group: QuotationGroup; place: QuotationPlace; actions?: ReactNode; below?: ReactNode; advice?: string }) {
  const q = group[0]
  const tag = sourceTag(q, place)
  const marks = stateMarks(q)
  const labWithdrawn = q.sourceKind === 'lab_result' && q.sourceState === 'withdrawn'
  const working = place === 'draft' || place === 'confirm'
  const stopped = working && (q.sourceState === 'superseded' || q.sourceState === 'withdrawn')
  return (
    <li className={[styles.row, stopped ? styles.stopped : ''].filter(Boolean).join(' ')} data-source-state={q.sourceState}>
      {labWithdrawn && (
        <WithdrawnLab>{advice ?? (working ? 'この引用を外してください。' : '記録を直すときは訂正してください。')}</WithdrawnLab>
      )}
      <Value values={group} />
      <span className={styles.actions}>{actions}</span>
      <span className={styles.source}>
        <span className={tag.strong ? `${styles.tag} ${styles.strongTag}` : styles.tag}>{tag.text}</span>{' '}
        {q.sourceKind === 'lab_result' ? (q.sourceName ?? '') : `${q.measuredAt === null ? '' : `${formatTime(q.measuredAt)} 測定　`}${recorderText(q.recordedBy)}`}
      </span>
      {(marks.length > 0 || below !== undefined) && (
        <span className={styles.marks}>
          {marks.map((m) => (
            <span key={m} className={styles.mark}>
              {m}
            </span>
          ))}
          {below}
        </span>
      )}
    </li>
  )
}

/** 引用の並びの枠（小見出しつき）。引用がなければ呼ばない。title は小見出しの文（なければ「引用した値 N件」）。 */
export function QuotationBox({ groups, children, count = true, title }: { groups: readonly QuotationGroup[]; children: ReactNode; count?: boolean; title?: string }) {
  return (
    <div className={styles.box} role="group" aria-label="O欄に引用した値">
      <p className={styles.boxHead}>
        <b>{title ?? (count ? `引用した値 ${groups.length}件` : '引用した値')}</b>
        <StateCounts groups={groups} />
      </p>
      <ol className={styles.list}>{children}</ol>
    </div>
  )
}

/** 確定した記録・版の中身の引用（読むだけ。［元の記録を開く］つき）。引用がなければ何も出さない。 */
export function FinalizedQuotations({
  quotations,
  place,
  patient,
  accessReason,
  onOpenLabReport,
  advice,
}: {
  quotations: readonly Quotation[]
  place: 'own' | 'other'
  patient: PatientDetail
  accessReason: string | null
  onOpenLabReport?: (reportId: string) => void
  advice?: string
}) {
  if (quotations.length === 0) return null
  const groups = groupQuotations(quotations)
  return (
    <QuotationBox groups={groups}>
      {groups.map((g) => (
        <QuotationItem key={g[0].quotationId} group={g} place={place} advice={advice} actions={<OpenSource quotation={g[0]} patient={patient} accessReason={accessReason} onOpenLabReport={onOpenLabReport} />} />
      ))}
    </QuotationBox>
  )
}

/** 追記の下書き・確定の窓の引用（読むだけ。追記の画面では足す・外す操作を作らない。record-quotations.md 14.7、#658）。 */
export function CarriedQuotations({ quotations, place, title, advice = 'この引用がある追記は確定できません。' }: { quotations: readonly Quotation[]; place: 'draft' | 'confirm'; title?: string; advice?: string }) {
  if (quotations.length === 0) return null
  const groups = groupQuotations(quotations)
  return (
    <QuotationBox groups={groups} title={title}>
      {groups.map((g) => (
        <QuotationItem key={g[0].quotationId} group={g} place={place} advice={advice} />
      ))}
    </QuotationBox>
  )
}

/** ［元の記録を開く］。検査結果の取り消した結び付けは、この患者の画面では開けないので出さない（LS-1）。 */
export function OpenSource({
  quotation: q,
  patient,
  accessReason,
  onOpenLabReport,
}: {
  quotation: Quotation
  patient: PatientDetail
  accessReason: string | null
  onOpenLabReport?: (reportId: string) => void
}) {
  const [open, setOpen] = useState(false)
  if (q.sourceKind === 'lab_result') {
    const reportId = q.reportId
    if (q.sourceState === 'withdrawn' || reportId === null || onOpenLabReport === undefined) return null
    return <Button onClick={() => onOpenLabReport(reportId)}>元の記録を開く</Button>
  }
  if (q.preinterviewId === null || q.preinterviewEncounterId === null) return null
  return (
    <>
      <Button onClick={() => setOpen(true)}>元の記録を開く</Button>
      {open && (
        <SourcePreinterview
          preinterviewId={q.preinterviewId}
          encounterId={q.preinterviewEncounterId}
          quotedVersionId={q.preinterviewVersionId}
          patient={patient}
          accessReason={accessReason}
          onClose={() => setOpen(false)}
        />
      )}
    </>
  )
}

type SourceState = { kind: 'loading' } | { kind: 'failed'; text: string } | { kind: 'ok'; rows: readonly PreinterviewRow[] }

/** 元の予診（すべての版と、取消の印）。読むだけの窓。 */
function SourcePreinterview({
  preinterviewId,
  encounterId,
  quotedVersionId,
  patient,
  accessReason,
  onClose,
}: {
  preinterviewId: string
  encounterId: string
  quotedVersionId: string | null
  patient: PatientDetail
  accessReason: string | null
  onClose: () => void
}) {
  const failure = useFailureText()
  const [state, setState] = useState<SourceState>({ kind: 'loading' })
  useEffect(() => {
    let live = true
    fetchPreinterviewVersions(preinterviewId, encounterId, patient.patientId, accessReason)
      .then((r) => {
        if (!live) return
        // 開いている患者の予診でなければ出さない。
        if (!r.ok || r.value.patientId !== patient.patientId || r.value.preinterviewId !== preinterviewId) setState({ kind: 'failed', text: '元の予診を読めませんでした。' })
        else setState({ kind: 'ok', rows: [...r.value.versions].reverse() })
      })
      .catch((error: unknown) => {
        if (live) setState({ kind: 'failed', text: failure(error, '元の予診を読めませんでした') })
      })
    return () => {
      live = false
    }
  }, [preinterviewId, encounterId, patient.patientId, accessReason, failure])
  return (
    <Dialog title="元の予診" onCancel={onClose} focusTitle>
      <p>
        患者ID {formatPatientNumber(patient.patientNumber)}　{patient.name}
      </p>
      <DialogBody label="予診の版（新しい順）">
        {state.kind === 'loading' && <p role="status">予診を読み込んでいます…</p>}
        {state.kind === 'failed' && state.text !== '' && <Notice kind="error">{state.text}</Notice>}
        {state.kind === 'ok' &&
          state.rows.map((row) => <PreinterviewView key={row.versionId} row={row} heading={`予診 第${row.versionNumber}版${row.versionId === quotedVersionId ? '（引用した版）' : ''}`} />)}
      </DialogBody>
      <DialogActions cancel={<Button onClick={onClose}>閉じる</Button>} action={null} />
    </Dialog>
  )
}

// ---- 参照の面（X.参照）のボタン ----

/** 候補の全体の知らせ（読めない・上限で切れた・引用の件数の上限）。参照の面の上に出す。 */
export function CandidatesNotice({ kind }: { kind: 'preinterview' | 'lab' }) {
  const context = useContext(QuoteContext)
  if (context === null) return null
  const c = context.candidates
  if (c.kind === 'loading') return <p className={styles.line}>引用の候補を読み込んでいます…</p>
  if (c.kind === 'off') return <p className={styles.line}>［O欄に引用］は、記録を書き始めて下書きを保存すると使えます。</p>
  if (c.kind === 'failed')
    return (
      <Notice kind="warning">
        引用の候補を読み込めませんでした。［O欄に引用］は使えません。
        <Button onClick={context.reread}>候補を読み直す</Button>
      </Notice>
    )
  const denied = kind === 'lab' ? c.data.labs === null : c.data.preinterviews === null
  const truncated = kind === 'lab' ? c.data.labTruncated : c.data.preinterviewTruncated
  return (
    <>
      {denied && <p className={styles.line}>{kind === 'lab' ? '検査結果' : '予診の値'}を引用する権限がありません。</p>}
      {truncated && <Notice kind="warning">引用の候補が多いため、新しい 200件だけを読みました。</Notice>}
      {context.full && <p className={styles.line}>引用は {maxQuotations}件までです（外したものを含みます）。</p>}
    </>
  )
}

/** 1つの予診の候補の値の並び（同じ日の先の受付・前の受付の予診。値は候補の応答だけから出す）。 */
function CandidateValues({ rows }: { rows: readonly PreinterviewCandidate[] }) {
  return (
    <ul className={styles.refValues}>
      {pairBloodPressure(rows, () => true).map((g) => (
        <li key={g[0].sourceId} className={styles.refRow}>
          <span>{valueText(g)}</span>
          <QuoteButton sourceIds={g.map((v) => v.sourceId)} />
        </li>
      ))}
    </ul>
  )
}

function byPreinterview(rows: readonly PreinterviewCandidate[]): readonly (readonly PreinterviewCandidate[])[] {
  const groups = new Map<string, PreinterviewCandidate[]>()
  for (const r of rows) groups.set(r.preinterviewId, [...(groups.get(r.preinterviewId) ?? []), r])
  return [...groups.values()].sort((a, b) => Date.parse(b[0].measuredAt) - Date.parse(a[0].measuredAt))
}

/** 「本日」の組：同じ日の先の受付の予診（この受付の予診とは見出しで分ける）。 */
export function EarlierTodayPreinterviews({ serviceDate }: { serviceDate: string }) {
  const c = useContext(QuoteContext)?.candidates
  if (c?.kind !== 'ok' || c.data.preinterviews === null) return null
  const rows = c.data.preinterviews.filter((p) => !p.sameEncounter && formatDateOf(p.measuredAt) === formatDate(serviceDate))
  const which = serviceDate === clinicToday() ? '本日 先の受付' : '同じ日の先の受付'
  return (
    <>
      {byPreinterview(rows).map((g) => (
        <section key={g[0].preinterviewId} aria-label={`予診　${which}（${formatTime(g[0].measuredAt)} 測定）`}>
          <h4 className={styles.refHead}>
            予診　{which}（{formatTime(g[0].measuredAt)} 測定）<span className={styles.sub}>　記録：{staffName(g[0].recordedBy)}</span>
          </h4>
          <CandidateValues rows={g} />
        </section>
      ))}
    </>
  )
}

/** 「前回から」の組：前の受付の予診のいちばん新しい1つ。畳んで出し、今日の値と同じ高さに並べない。 */
export function PreviousPreinterview({ serviceDate }: { serviceDate: string }) {
  const c = useContext(QuoteContext)?.candidates
  if (c?.kind !== 'ok' || c.data.preinterviews === null) return null
  const latest = byPreinterview(c.data.preinterviews.filter((p) => !p.sameEncounter && formatDateOf(p.measuredAt) < formatDate(serviceDate)))[0]
  if (latest === undefined) return null
  const at = latest[0].measuredAt
  return (
    <details className={styles.previous}>
      <summary>
        予診　前回（{formatDateOf(at)} {formatTime(at)} 測定）
        <span className={styles.sub}>
          　記録：{staffName(latest[0].recordedBy)}　{pairBloodPressure(latest, () => true).length}項目
        </span>
      </summary>
      <CandidateValues rows={latest} />
    </details>
  )
}

/**
 * 下書きの引用の行の操作（14.6・14.7）。1行目に、止まった理由を直す操作（［今の値で引用し直す］［外す］の順。Tab の順も同じ。14.9）だけを置く。
 * ［元の記録を開く］は、開いて確かめるための印（出所を確かめられない・取り込めていない訂正あり）の行だけに出す。
 */
export function DraftQuotationItem({
  group,
  readOnly,
  busy,
  onRemove,
  onRequote,
  openSource,
}: {
  group: QuotationGroup
  readOnly: boolean
  /** 外している途中。 */
  busy: boolean
  onRemove: (group: QuotationGroup) => void
  onRequote: (group: QuotationGroup, values: readonly QuotedValue[]) => void
  openSource: ReactNode
}) {
  const context = useContext(QuoteContext)
  const q = group[0]
  const superseded = q.sourceState === 'superseded'
  const c = context?.candidates
  const data = c?.kind === 'ok' ? c.data : null
  const all: readonly (QuotedValue & { versionNumber: number })[] = data === null ? [] : [...(data.preinterviews ?? []), ...(data.labs ?? [])]
  const wanted = group.filter((x) => x.currentSourceId !== null)
  const found = wanted.flatMap((x) => all.find((v) => v.sourceId === x.currentSourceId) ?? [])
  const complete = wanted.length > 0 && found.length === wanted.length
  const goneParts = group.filter((x) => x.currentSourceId === null)
  const truncated = data !== null && (q.sourceKind === 'lab_result' ? data.labTruncated : data.preinterviewTruncated)
  let now: string | null = null
  if (superseded) {
    if (wanted.length === 0) now = '今の値はありません'
    else if (complete) now = `今の値：${valueParts(found).value} ${valueParts(found).unit}`.trimEnd() + `（第${found[0].versionNumber}版）${goneParts.length > 0 ? `。${goneParts[0].itemName}の今の値はありません` : ''}`
    else if (c?.kind === 'loading') now = '今の値を読み込んでいます…'
    else if (truncated) now = '今の値は、引用の候補の上限の外にあります'
    else now = '今の値を確かめられませんでした'
  }
  const text = valueText(group)
  const source = q.sourceState === 'unknown' || q.blockedCorrection ? openSource : null
  return (
    <QuotationItem
      group={group}
      place="draft"
      actions={
        <>
          {complete && superseded && !readOnly && (
            <Button data-requote="" aria-label={`今の値で引用し直す　${text}`} onClick={() => onRequote(group, found)}>
              今の値で引用し直す
            </Button>
          )}
          {!superseded && source}
          {!readOnly && (
            <Button data-remove="" aria-label={`外す　${text}`} aria-disabled={busy || undefined} onClick={busy ? undefined : () => onRemove(group)}>
              {busy ? '外しています…' : '外す'}
            </Button>
          )}
        </>
      }
      below={
        now === null ? undefined : (
          <>
            <span>{now}</span>
            {source}
          </>
        )
      }
    />
  )
}

/** まだ保存できていない引用（「引用しています…」「保存していない引用」）。値は候補の写しで、記録にはまだ入っていない。 */
export function PendingQuotationItem({ values, state }: { values: readonly QuotedValue[]; state: 'sending' | 'unsent' }) {
  return (
    <li className={`${styles.row} ${styles.sending}`}>
      <Value values={values} />
      <span className={styles.source}>{state === 'sending' ? '引用しています…' : '保存していない引用（次の保存で一緒に送ります）'}</span>
    </li>
  )
}
