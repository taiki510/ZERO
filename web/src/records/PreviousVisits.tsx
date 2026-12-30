// 参照の面の「本日と前回」「前回まで」に出す、前回の記録・処方（#1364。docs/specs/record-history.md 6節。見本 design/mocks/pv-*.html）。
// 読むだけで、X.記録・X.指示・確定の帯には触らない。取消したもの・下書き・古い版の中身は出さず、件数と書き手だけを文で出す（6.5）。
// 出すのは usePreviousVisits が患者・受付を照らし終えたものだけ。値の比べ・評価・写す操作は置かない（6.8）。
import { useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { fetchVersions as fetchRxVersions, type RxVersions } from '../prescriptions/api'
import { dispensingText, whoWhen } from '../prescriptions/correctionText'
import { RxLines, Versions, VersionsButton, type ReadVersions, type VersionsRefused, type VersionWords } from '../prescriptions/RxCards'
import { ReasonDeclinedError, type WithReason } from '../prescriptions/slipFlow'
import type { VersionsPlace } from '../prescriptions/VersionsPlace'
import { ForbiddenError, staffName, type PatientDetail } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatTime, visitKindLabels } from '../reception/format'
import { Button, formatDate, formatDateTime, Mark, Notice, StateLabel } from '../ui'
import { soapFields, type PastAddendum, type PastPrescription, type PastRecord, type PastVisit, type PreviousVisits, type SoapField } from './api'
import { liveAddendaBadge, staleVersionNote, withdrawnInAddendum } from './addendumFormat'
import { VersionsPanel } from './CorrectionParts'
import { FinalizedQuotations } from './QuotationParts'
import {
  blockedText,
  countLabel,
  earlySubject,
  emptyVisitSentence,
  emptyVisitText,
  inProgressText,
  isEmptyVisit,
  laterVisitsText,
  leftovers,
  loadingText,
  moreFailedText,
  noMoreText,
  noVisitBeforeDayText,
  noVisitText,
  omittedText,
  previousGroup,
  reasonText,
  sharesDay,
  staleText,
  versionChangedText,
  versionsReasonText,
  visitButtonName,
  visitSentence,
  visitTitle,
  type PastKind,
  type PastSentence,
} from './previousVisitsText'
import type { PreviousLoaded, PreviousReader, PreviousTab } from './usePreviousVisits'
import styles from './PreviousVisits.module.css'

/** 中身を出すのに要るもの。reason は、読めたときに付けた開く理由。 */
type Context = {
  readonly patient: PatientDetail
  readonly loaded: PreviousLoaded
  readonly withReason: WithReason
  readonly onOpenLabReport?: (reportId: string) => void
  /** 面全体を読み直し、フォーカスを同じタブの先頭の［読み直す］へ移す（押したボタンは、読み直すと消えるため）。 */
  readonly rereadAll: () => void
  readonly rereading: boolean
}
export type PreviousUse = {
  readonly reader: PreviousReader
  readonly patient: PatientDetail
  readonly withReason: WithReason
  readonly onOpenLabReport?: (reportId: string) => void
}

const letters: Record<SoapField, string> = { subjective: 'S', objective: 'O', assessment: 'A', plan: 'P' }

function Sentence({ sentence }: { sentence: PastSentence }) {
  return sentence.warning ? <Notice kind="warning">{sentence.text}</Notice> : <p className={styles.text}>{sentence.text}</p>
}

/** この受付より後の受付があることの注意（中身は出さない。HZ-142）。 */
export function LaterVisitsNotice({ reader }: { reader: PreviousReader }) {
  const data = reader.view.loaded?.first
  return data?.hasLaterVisits === true ? <Notice kind="warning">{laterVisitsText(data.serviceDateIsToday)}</Notice> : null
}

/** いつの時点の内容かと［読み直す］、読めないときの知らせ。ボタンは、どの状態でも同じ要素のまま置く（押した後のフォーカスを body に落とさない）。 */
function ReadHead({ reader, tab }: { reader: PreviousReader; tab: PreviousTab }) {
  const { loaded, reading, stale, blocked } = reader.view
  return (
    <>
      <p className={styles.asOf}>
        <span>{loaded !== null && `${formatTime(loaded.first.readAt)} 時点の内容`}</span>
        {stale && <Mark kind="caution">古い表示</Mark>}
        <span className={styles.spacer} />
        <Button ref={reader.headRefs[tab]} variant="quiet" aria-disabled={reading || undefined} onClick={reader.reread}>
          読み直す
        </Button>
      </p>
      {loaded === null && reading && (
        <p role="status" className={styles.text}>
          {loadingText}
        </p>
      )}
      {loaded === null && !reading && blocked !== null && (blocked === 'reason' ? <p className={styles.text}>{reasonText}</p> : <Notice kind="error">{blockedText[blocked]}</Notice>)}
      {loaded !== null && stale && <Notice kind="warning">{staleText(loaded.first.readAt)}</Notice>}
    </>
  )
}

// ---- 処方・記録の1件 ----

const rxWords: VersionWords = {
  latestMark: 'この処方の最新の版',
  oldContent: (n, latest) => `第${n}版（古い版）の中身です。この処方は第${latest}版に訂正されています。`,
}

function InProgressLine({ row }: { row: Pick<PastRecord, 'correctionInProgress'> }) {
  return row.correctionInProgress === null ? null : (
    <p className={styles.caution}>
      <Mark kind="caution">訂正中</Mark>
      <span>{inProgressText(row.correctionInProgress)}</span>
    </p>
  )
}

/** ［古い版を見る］の知らせの置き場（見出しのすぐ下）と、押したボタン。 */
function useVersionsPlace({ rereadAll, rereading }: Context) {
  const [slot, setSlot] = useState<HTMLDivElement | null>(null)
  const toggle = useRef<HTMLButtonElement>(null)
  const place: VersionsPlace = { slot, toggle, rereadAll, rereading }
  return { place, slotElement: <div ref={setSlot} />, toggle }
}

const VersionLabel = ({ n }: { n: number }) => (n > 1 ? <StateLabel kind="corrected">{`訂正あり（第${n}版）`}</StateLabel> : <StateLabel kind="confirmed" />)

/** 処方の1件。薬は、過去の記録の画面と同じ文で全部の行を出す。版が替わったら作り直す（key は版のID。開いていた古い版を閉じる）。 */
function PrescriptionBlock({ rx, heading, children, context }: { rx: PastPrescription; heading: string; children?: ReactNode; context: Context }) {
  const [open, setOpen] = useState(false)
  const failure = useFailureText()
  const { place, slotElement, toggle } = useVersionsPlace(context)
  const { patient, withReason } = context
  // 開いている間に読む口を作り直さない（作り直すと、版の一覧が読み直されて閲覧の記録が増える）
  const [read] = useState<ReadVersions>(() => async (id: string): Promise<RxVersions | VersionsRefused | null> => {
    try {
      const r = await withReason((reason) => fetchRxVersions(id, reason))
      if (!r.ok || r.value.patientId !== patient.patientId || r.value.prescriptionId !== rx.prescriptionId || r.value.encounterId !== rx.encounterId) return null
      const latest = r.value.versions.reduce((a, b) => (b.versionNumber > a.versionNumber ? b : a))
      if (r.value.cancellation !== null || latest.versionId !== rx.versionId) return { refused: 'changed', text: versionChangedText('prescriptions') }
      return r.value
    } catch (error) {
      if (error instanceof ReasonDeclinedError || (error instanceof ForbiddenError && error.reasonRequired)) return { refused: 'reason', text: versionsReasonText }
      failure(error, '')
      return null
    }
  })
  return (
    <>
      <div className={styles.head}>
        <h4>{heading}</h4>
        <VersionLabel n={rx.versionNumber} />
        {rx.versionNumber > 1 && <VersionsButton ref={toggle} open={open} onToggle={() => setOpen((o) => !o)} />}
      </div>
      {slotElement}
      {children}
      <InProgressLine row={rx} />
      <p className={styles.by}>{`${dispensingText(rx.dispensing)}　確定：${whoWhen(rx.finalizedBy, rx.finalizedAt)}`}</p>
      <RxLines lines={rx.lines} className={styles.rx} />
      {open && <Versions prescriptionId={rx.prescriptionId} read={read} words={rxWords} place={place} />}
    </>
  )
}

/** S・O・A・P。引用した値は O の文の後に、出所と状態の印つきで並べる（文に写っていないので、O の文が空でも出す）。 */
function SoapText({ row, fields, context, advice }: { row: PastRecord | PastAddendum; fields: readonly SoapField[]; context: Context; advice?: string }) {
  const quotations = row.quotations ?? []
  return (
    <dl className={styles.soap}>
      {fields.map((f) => {
        const quoted = f === 'objective' && quotations.length > 0
        const blank = row[f].trim() === ''
        return (
          <div key={f} className={styles.field}>
            <dt>{letters[f]}</dt>
            <dd>
              {!(blank && quoted) && <span className={styles.written}>{blank ? '（記載なし）' : row[f]}</span>}
              {quoted && <FinalizedQuotations quotations={quotations} place="other" patient={context.patient} accessReason={context.loaded.reason} onOpenLabReport={context.onOpenLabReport} advice={advice} />}
            </dd>
          </div>
        )
      })}
    </dl>
  )
}

/** 追記の全文（追記で計画が変わることがあるので、件数だけにしない）。書いた欄だけを出す。 */
function AddendumBlock({ addendum, original, context }: { addendum: PastAddendum; original: PastRecord; context: Context }) {
  const stale = staleVersionNote(addendum, original.versionNumber)
  const fields = soapFields.filter((f) => addendum[f].trim() !== '' || (f === 'objective' && (addendum.quotations ?? []).length > 0))
  return (
    <div className={styles.addendum}>
      <div className={styles.addendumHead}>
        <span className={styles.by}>
          {`追記　書いた職員：${staffName(addendum.author)}`}
          {addendum.finalizedBy !== null && addendum.finalizedAt !== null && `　確定：${staffName(addendum.finalizedBy)} ${formatDateTime(addendum.finalizedAt)}`}
        </span>
        <VersionLabel n={addendum.versionNumber} />
      </div>
      {stale !== null && (
        <p className={styles.caution}>
          <Mark kind="caution">注意</Mark>
          <span>{stale}</span>
        </p>
      )}
      <InProgressLine row={addendum} />
      <SoapText row={addendum} fields={fields} context={context} advice={withdrawnInAddendum} />
    </div>
  )
}

/** 記録の1件。full：S・O・A・P をいつも出す（「前回まで」）。そうでなければ P だけを出し、［S・O・A も見る］で開く。 */
function RecordBlock({ record, heading, full, children, context }: { record: PastRecord; heading: string; full: boolean; children?: ReactNode; context: Context }) {
  const [open, setOpen] = useState(false)
  const [versionsOpen, setVersionsOpen] = useState(false)
  const { place, slotElement, toggle } = useVersionsPlace(context)
  const badge = liveAddendaBadge(record.addenda)
  return (
    <>
      <div className={styles.head}>
        <h4>{heading}</h4>
        <VersionLabel n={record.versionNumber} />
        {badge !== null && <StateLabel kind="plain">{badge}</StateLabel>}
        {record.voidedAddendumCount > 0 && <span className={styles.sub}>{`取消した追記 ${record.voidedAddendumCount}件`}</span>}
        {record.rewritten && <span className={styles.sub}>書き直し（取消した記録から写した）</span>}
        {record.versionNumber > 1 && <VersionsButton ref={toggle} open={versionsOpen} onToggle={() => setVersionsOpen((o) => !o)} />}
      </div>
      {slotElement}
      {children}
      <InProgressLine row={record} />
      <p className={styles.by}>{`書いた職員：${staffName(record.author)}　確定：${whoWhen(record.finalizedBy, record.finalizedAt)}`}</p>
      {!full && (
        <p className={styles.text}>
          <Button variant="quiet" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
            {open ? 'P だけにする' : 'S・O・A も見る'}
          </Button>
        </p>
      )}
      <SoapText row={record} fields={full || open ? soapFields : ['plan']} context={context} />
      {record.addenda.map((a) => (
        <AddendumBlock key={a.versionId ?? a.recordId} addendum={a} original={record} context={context} />
      ))}
      {versionsOpen && (
        <VersionsPanel
          recordId={record.recordId}
          patient={context.patient}
          accessReason={context.loaded.reason}
          onClose={() => setVersionsOpen(false)}
          place="other"
          onOpenLabReport={context.onOpenLabReport}
          pane={{ withReason: context.withReason, shownVersionId: record.versionId, changedText: versionChangedText('records'), reasonText: versionsReasonText, place }}
        />
      )}
    </>
  )
}

/** 1つの受診の、処方か記録の全部。文（sentences）は、最初の見出しのすぐ下に出す。 */
function Rows({ visit, kind, heading, full, sentences, context }: { visit: PastVisit; kind: PastKind; heading: string; full: boolean; sentences?: ReactNode; context: Context }) {
  if (kind === 'prescriptions')
    return (visit.prescriptions ?? []).map((rx, i, all) => (
      <PrescriptionBlock key={rx.versionId} rx={rx} heading={`${heading}${countLabel(i, all.length)}`} context={context}>
        {i === 0 && sentences}
      </PrescriptionBlock>
    ))
  return visit.records.map((r, i, all) => (
    <RecordBlock key={r.versionId} record={r} heading={`${heading}${countLabel(i, all.length)}`} full={full} context={context}>
      {i === 0 && sentences}
    </RecordBlock>
  ))
}

const kindsOf = (v: PastVisit): readonly PastKind[] => (v.prescriptions === null ? ['records'] : ['prescriptions', 'records'])
const hasRows = (v: PastVisit, kind: PastKind): boolean => (kind === 'records' ? v.records.length : (v.prescriptions?.length ?? 0)) > 0

/** 1つの受診の中身（「前回まで」の開いた受診・「本日 先の受付」）。heading は見出しの「処方」「記録」の後に付ける言葉。 */
function VisitContents({ visit, subject, heading, full, context }: { visit: PastVisit; subject: string; heading: string; full: boolean; context: Context }) {
  if (isEmptyVisit(visit)) return <Sentence sentence={emptyVisitSentence(visit, subject)} />
  return kindsOf(visit).map((kind) => {
    const sentence = visitSentence(visit, kind, subject)
    const shown = sentence === null ? null : <Sentence sentence={sentence} />
    const title = `${kind === 'records' ? '記録' : '処方'}${heading}`
    if (hasRows(visit, kind)) return <Rows key={kind} visit={visit} kind={kind} heading={title} full={full} sentences={shown} context={context} />
    return (
      <div key={kind}>
        <div className={styles.head}>
          <h4>{title}</h4>
        </div>
        {shown}
      </div>
    )
  })
}

const contextOf = ({ reader, patient, withReason, onOpenLabReport }: PreviousUse, tab: PreviousTab): Context | null => {
  if (reader.view.loaded === null) return null
  const rereadAll = () => {
    reader.headRefs[tab].current?.focus()
    reader.reread()
  }
  return { patient, loaded: reader.view.loaded, withReason, onOpenLabReport, rereadAll, rereading: reader.view.reading }
}
const earlyVisits = (data: PreviousVisits): PastVisit[] => data.visits.filter((v) => v.serviceDate === data.serviceDate)
const omitted = (data: PreviousVisits): boolean => data.previous !== null && data.previous.prescriptions === null

// ---- 「本日と前回」 ----

/** 「本日」の組に出す、同じ日の先の受付（中身は「前回」と同じ形）。 */
export function EarlierToday(props: PreviousUse) {
  const context = contextOf(props, 'today')
  if (context === null) return null
  const data = context.loaded.first
  return earlyVisits(data).map((v) => {
    const subject = earlySubject(v, data.serviceDateIsToday)
    return <VisitContents key={v.encounterId} visit={v} subject={subject} heading={`　${subject}`} full={false} context={context} />
  })
}

/** 「前回から」の組に出す、前回の処方と記録（6.3）。 */
export function LastVisit({ labTab, ...props }: PreviousUse & { /** ［検査結果］のタブがあるか（案内の文）。 */ labTab: boolean }) {
  const context = contextOf(props, 'today')
  const data = context?.loaded.first ?? null
  const group = data === null ? null : previousGroup(data)
  return (
    <div className={styles.scope}>
      <ReadHead reader={props.reader} tab="today" />
      {data !== null && omitted(data) && <Notice kind="warning">{omittedText}</Notice>}
      {data !== null && group === null && <p className={styles.text}>{earlyVisits(data).length > 0 ? noVisitBeforeDayText : noVisitText}</p>}
      {context !== null && group !== null && (
        <>
          {group.both.map((s) => (
            <Sentence key={s.text} sentence={s} />
          ))}
          {group.sections.map((section) => {
            const sentences = section.sentences.map((s) => <Sentence key={s.text} sentence={s} />)
            if (section.visits.length === 0)
              return (
                <div key={section.kind}>
                  <div className={styles.head}>
                    <h4>{section.emptyHeading}</h4>
                  </div>
                  {sentences}
                </div>
              )
            return section.visits.map(({ visit, heading }, i) => <Rows key={`${section.kind}-${visit.encounterId}`} visit={visit} kind={section.kind} heading={heading} full={false} sentences={i === 0 && sentences} context={context} />)
          })}
          <p className={styles.sub}>{labTab ? '前回の検査結果は［検査結果］、それより前の受診は［前回まで］のタブで見てください。' : 'それより前の受診は［前回まで］のタブで見てください。'}</p>
        </>
      )}
    </div>
  )
}

// ---- 「前回まで」 ----

/** 畳んだ受診の行の状態：「処方 確定」「記録 訂正あり（第2版）」「処方 なし（取消した処方 1件）」。 */
function VisitMarks({ visit }: { visit: PastVisit }) {
  return kindsOf(visit).map((kind) => {
    const rows: readonly { versionId: string; versionNumber: number; correctionInProgress: unknown }[] = kind === 'records' ? visit.records : (visit.prescriptions ?? [])
    const rest = leftovers(visit, kind)
    return (
      <span key={kind} className={styles.mark}>
        <span>
          {kind === 'records' ? '記録' : '処方'} {rows.length === 0 ? 'なし' : ''}
        </span>
        {rows.map((r) => (
          <VersionLabel key={r.versionId} n={r.versionNumber} />
        ))}
        {rows.some((r) => r.correctionInProgress !== null) && <Mark kind="caution">訂正中</Mark>}
        {rest.length > 0 && <span>{`（${rest.join('、')}）`}</span>}
      </span>
    )
  })
}

/** これまでの受診を、新しい順に並べる（6.4）。はじめに開いているのは、中身のあるいちばん新しい1件だけ。 */
export function PastVisits({ receptionText, ...props }: PreviousUse & { /** この受付の時刻（「09:55」）。 */ receptionText: string }) {
  const context = contextOf(props, 'past')
  const { view, readMore } = props.reader
  /** 職員が開いた・閉じた受診。読み直しても残す。 */
  const [toggled, setToggled] = useState<Readonly<Record<string, boolean>>>({})
  const listRef = useRef<HTMLOListElement>(null)
  const moreRef = useRef<HTMLButtonElement>(null)
  // 続きが届いたら、足した最初の受診の［開く］（なければその行）へ移す。待つ間に別の所へ移っていたら動かさない（6.7）
  useLayoutEffect(() => {
    if (view.arrived === null) return
    const at = document.activeElement
    if (at !== null && at !== document.body && at !== moreRef.current) return
    const row = [...(listRef.current?.children ?? [])].find((li) => (li as HTMLElement).dataset.visit === view.arrived?.encounterId) as HTMLElement | undefined
    ;(row?.querySelector<HTMLElement>('button[aria-expanded]') ?? row)?.focus()
  }, [view.arrived])
  // 続きの読みの失敗は、押したボタンの下に出す（上に出すと、名指しするボタンを面の外へ押し下げる）。知らせの下の端まで送る（UI-6-2・UI-6-9。PV-31）
  const moreFailed = view.more === 'failed'
  const failedRef = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    if (moreFailed) failedRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [moreFailed])
  if (context === null)
    return (
      <div className={styles.scope}>
        <ReadHead reader={props.reader} tab="past" />
      </div>
    )
  const { first: data, visits, nextBefore } = context.loaded
  const newest = visits.find((v) => !isEmptyVisit(v))?.encounterId
  const here = data.serviceDateIsToday ? `本日 ${receptionText}` : `${formatDate(data.serviceDate)} ${receptionText}。本日ではありません`
  return (
    <div className={styles.scope}>
      <ReadHead reader={props.reader} tab="past" />
      {visits.length === 0 ? <p className={styles.text}>{noVisitText}</p> : <p className={styles.sub}>{`この受付（${here}）より前の受診です。新しい順に出しています。`}</p>}
      <LaterVisitsNotice reader={props.reader} />
      {omitted(data) && <Notice kind="warning">{omittedText}</Notice>}
      {visits.length > 0 && (
        <ol ref={listRef} className={styles.visits} aria-label="前回までの受診（新しい順）">
          {visits.map((v) => {
            const empty = isEmptyVisit(v)
            const open = !empty && (toggled[v.encounterId] ?? v.encounterId === newest)
            return (
              <li key={v.encounterId} data-visit={v.encounterId} tabIndex={empty ? -1 : undefined} className={open ? `${styles.visit} ${styles.open}` : styles.visit}>
                <div className={styles.bar}>
                  <div>
                    <h3 className={styles.title}>{visitTitle(v, data)}</h3>
                    <div className={styles.marks}>
                      {(open || sharesDay(v, visits)) && <span>{`${formatTime(v.acceptedAt)} 受付${open ? `　担当 ${staffName(v.attendingPhysician)}　${visitKindLabels[v.visitKind]}` : ''}`}</span>}
                      {empty ? <span>{emptyVisitText(v)}</span> : !open && <VisitMarks visit={v} />}
                    </div>
                  </div>
                  {!empty && (
                    <Button variant="quiet" aria-expanded={open} aria-label={`${open ? '閉じる' : '開く'}　${visitButtonName(v, visits)}`} onClick={() => setToggled((t) => ({ ...t, [v.encounterId]: !open }))}>
                      {open ? '閉じる' : '開く'}
                    </Button>
                  )}
                </div>
                {open && (
                  <div className={styles.body}>
                    <VisitContents visit={v} subject="この受診" heading="" full context={context} />
                  </div>
                )}
              </li>
            )
          })}
        </ol>
      )}
      {nextBefore !== null && (
        <p className={styles.text}>
          <Button ref={moreRef} aria-disabled={view.more === 'reading' || view.reading || undefined} onClick={readMore}>
            これより前の受診を出す
          </Button>
        </p>
      )}
      {moreFailed && (
        <div ref={failedRef}>
          <Notice kind="error">{moreFailedText}</Notice>
        </div>
      )}
      {nextBefore === null && visits.length > 0 && <p className={styles.text}>{noMoreText}</p>}
      <p className={styles.sub}>予診・検査結果・栄養指導は、ここには出していません。左の列の［過去の記録］で、まとめて見られます。</p>
    </div>
  )
}
