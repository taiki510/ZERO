// 記録の訂正・取消・下書きの破棄・書き直し・版の閲覧の画面の部品（#422。docs/specs/record-corrections.md 16節）。
// 画面X（ExamScreen）と画面H（HistoryScreen）が使う。要求の patientId・encounterId は呼ぶ側が開いた受付の値だけを渡す（RC-1）。
// 版・試み・revision は、操作したカードの値をそのまま送る（RC-2）。読んだ応答の patientId が開いている患者と違えば出さない（RC-3）。
// 出し分けは表示の補助で、許可はサーバーが決める（ADR-0005）。
import { useEffect, useRef, useState, type ReactNode, type Ref } from 'react'
import { ForbiddenError, staffName, type AccessReason, type PatientDetail } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatBirth, formatPatientNumber, sexLabels } from '../patients/format'
import { ReasonDialog } from '../patients/ReasonDialog'
import { fieldLabels as nutritionFieldLabels } from '../nutritionRecords/draftEdit'
import { formText, minutesText, readStateText, requestText } from '../nutritionRecords/text'
import { Button, Dialog, DialogActions, DialogCannot, DialogPatient, formatTime, Notice, PatientNumber, StateLabel } from '../ui'
import { formatDateTime } from './historyFormat'
import { ReasonDeclinedError, useAlive, type WithReason } from '../prescriptions/slipFlow'
import { AtHead, TroubleAtHead, type VersionsPlace } from '../prescriptions/VersionsPlace'
import { FinalizedQuotations } from './QuotationParts'
import { RecordPrintDialog, type PrintUse } from './RecordPrintDialog'
import { purposeText, type PrintPurpose } from './recordPrintApi'
import { SoapView } from './SoapView'
import printStyles from './RecordPrint.module.css'
import { revealBelowHeader } from './reveal'
import styles from './CorrectionParts.module.css'
import parts from './recordParts.module.css'
import { blankReason, reasonMaxLength, versionBand, versionStatusText, voidingBand } from './correctionFormat'
import {
  fetchRewriteSources,
  fetchVersion,
  fetchVersions,
  type RecordVersions,
  type RewriteSource,
  type Soap,
  type SoapField,
  type VersionContent,
  type VersionRow,
  type Voiding,
} from './api'

export function ReasonHint({ value, maxLength = reasonMaxLength }: { value: string; maxLength?: number }) {
  const left = maxLength - value.length
  return left < maxLength * 0.1 ? <p className={parts.hint}>あと {left} 文字</p> : null
}

/**
 * 取消した記録の4欄（RC-5）。既定で畳み、［取消した内容を開く］で開く。開いた状態は覚えない（画面を開き直すと畳む）。
 * 開いた中身の上に帯を出し、背景を灰系にする（打ち消し線は使わない）。
 */
export function VoidedContent({ voiding, soap, quotations, quoted, labels }: { voiding: Voiding; soap: Soap; quotations?: ReactNode; quoted?: boolean; labels?: Readonly<Record<SoapField, string>> }) {
  const [open, setOpen] = useState(false)
  return (
    <div>
      <Button aria-expanded={open} onClick={() => setOpen((o) => !o)}>
        {open ? '取消した内容を閉じる' : '取消した内容を開く'}
      </Button>
      {open && (
        <div className={parts.voided}>
          <p className={parts.band}>{voidingBand(voiding)}</p>
          <SoapView soap={soap} quotations={quotations} quoted={quoted} labels={labels} />
        </div>
      )}
    </div>
  )
}

type VersionsState =
  | { kind: 'loading' }
  | { kind: 'reason' }
  | { kind: 'failed'; message: string }
  /** 参照の面だけ：開く理由を選んでいない。 */
  | { kind: 'declined' }
  /** 参照の面だけ：出している版が替わった・取消された。 */
  | { kind: 'changed' }
  | { kind: 'ok'; data: RecordVersions; reason: string | null }

/**
 * 診察画面の参照の面で開くときに渡す（docs/specs/record-history.md 6.5）。面の幅（約420px）に収めるため、一覧を表でなく2段の行にし、
 * 読んだ後に取消・訂正された記録では、一覧も中身も出さない（取消した中身を、この面のどこからも出さない）。
 */
export type VersionsPane = {
  readonly withReason: WithReason
  /** 面に出している版。 */
  readonly shownVersionId: string
  readonly changedText: string
  readonly reasonText: string
  /** 読めなかった・替わったときの知らせの置き場（記録の見出しのすぐ下）。 */
  readonly place: VersionsPlace
}

/**
 * 段V1：版の一覧と、1つの版の中身（REQ-324 の1・2の前半。16.8）。開いた画面の accessReason をそのまま付ける。
 * それでも 403 access-reason-required なら、開く理由を選ばせて読み直す（16.10。PR #449 のレビューの申し送り）。
 */
export function VersionsPanel({
  recordId,
  patient,
  accessReason,
  onClose,
  place,
  onOpenLabReport,
  what = '記録',
  quotationAdvice,
  print,
  pane,
}: {
  recordId: string
  patient: PatientDetail
  accessReason: string | null
  onClose: () => void
  /** 引用の札の出し方（own：この受付の診察画面、other：過去の記録）。 */
  place: 'own' | 'other'
  onOpenLabReport?: (reportId: string) => void
  /** 見出しの「版の一覧：○○（書いた職員：…）」の言葉（追記の版の一覧では「追記」。#658）。 */
  what?: '記録' | '追記'
  /** 取り消された検査結果の引用の、次にすること（追記は引用を外せないので、既定の文と違う。#658）。 */
  quotationAdvice?: string
  /** 版を刷れる職員（医師）の過去の記録だけが渡す（［この版を印刷する］を出す。documents.md 7.4・20.11）。 */
  print?: PrintUse
  pane?: VersionsPane
}) {
  const failure = useFailureText()
  const alive = useAlive()
  /** 参照の面では、開く理由の窓を枠が出し、選んだ理由を面の後の読みにも使う。 */
  const withReason = pane?.withReason
  const shownVersionId = pane?.shownVersionId
  const [round, setRound] = useState(0)
  const [reason, setReason] = useState<string | null>(accessReason)
  const [state, setState] = useState<VersionsState>({ kind: 'loading' })
  const [now] = useState(() => new Date().toISOString())
  const [opened, setOpened] = useState<{ versionId: string; content: VersionContent | null; message: string | null } | null>(null)
  /** 刷る窓を開いている版。 */
  const [printing, setPrinting] = useState<VersionContent | null>(null)
  /** 刷った後の知らせ。changed は、窓で見た版の状態と紙の状態が違ったこと。 */
  const [printedText, setPrintedText] = useState<{ readonly text: string; readonly changed: string | null } | null>(null)
  // 刷った後の知らせは、入口のボタンの下（画面の外のことがある）に出るので、窓が閉じたらフォーカスを移して見える所に送る（UI-6-9）
  const printedRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (printedText !== null) printedRef.current?.focus()
  }, [printedText])
  const headingRef = useRef<HTMLHeadingElement>(null)
  /** 版を開いた回。後から開いた版の表示を、遅れて届いた前の版の読みで置き換えない（刷る版の取り違えを防ぐ。documents.md 20.13）。 */
  const openRound = useRef(0)

  useEffect(() => {
    let live = true
    let used = reason
    const read = withReason === undefined ? fetchVersions(recordId, reason) : withReason((chosen) => fetchVersions(recordId, (used = chosen)))
    read
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setState({ kind: 'failed', message: '版の一覧を読み込めませんでした。' })
          return
        }
        // 開いている患者と違う記録の版は出さない（RC-3）。
        if (r.value.patientId !== patient.patientId || r.value.recordId !== recordId) {
          setState({ kind: 'failed', message: '読み込めませんでした（開いている患者の記録ではありません）。' })
          return
        }
        if (shownVersionId !== undefined && (r.value.voiding !== null || r.value.versions.find((v) => v.status === 'current')?.versionId !== shownVersionId)) {
          setState({ kind: 'changed' })
          return
        }
        setState({ kind: 'ok', data: r.value, reason: used })
      })
      .catch((error: unknown) => {
        if (!live) return
        if (error instanceof ReasonDeclinedError || (withReason !== undefined && error instanceof ForbiddenError && error.reasonRequired)) {
          setState({ kind: 'declined' })
          return
        }
        if (error instanceof ForbiddenError && error.reasonRequired) {
          setState({ kind: 'reason' })
          return
        }
        setState({ kind: 'failed', message: failure(error, '版の一覧を読み込めませんでした') })
      })
    return () => {
      live = false
    }
  }, [recordId, reason, patient.patientId, failure, withReason, shownVersionId, round])

  useEffect(() => {
    // 参照の面では、押したボタン（［古い版を閉じる］に替わる）にフォーカスを残し、一覧が見えるまで面を送る
    if (withReason === undefined) headingRef.current?.focus()
  }, [withReason])
  const inPane = pane !== undefined
  /** 一覧を2段の行で並べる：参照の面と、診察画面の記録の面（1920 の幅では約570px で、表だと［この版を開く］が枠の外に出る。#821）。過去の記録は表。 */
  const asRows = inPane || place === 'own'
  /** 参照の面で、一覧が開いたことと最初の版が見えるまで面を送る。 */
  const newestRef = useRef<HTMLLIElement>(null)
  useEffect(() => {
    if (inPane && state.kind === 'ok') newestRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [inPane, state.kind])
  /** 開いた版の中身か、読めなかった知らせ。一覧の下に出るので、参照の面では見えるまで送る。 */
  const openedRef = useRef<HTMLDivElement>(null)
  const openedShown = opened !== null && (opened.content !== null || opened.message !== null) ? opened : null
  useEffect(() => {
    if (inPane && openedShown !== null) openedRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [inPane, openedShown])

  const open = async (v: VersionRow, usedReason: string | null) => {
    const mine = ++openRound.current
    const superseded = () => !alive.current || mine !== openRound.current
    setPrintedText(null)
    setOpened({ versionId: v.versionId, content: null, message: null })
    try {
      const r = await (withReason === undefined ? fetchVersion(recordId, v.versionId, usedReason) : withReason((chosen) => fetchVersion(recordId, v.versionId, chosen)))
      if (superseded()) return
      // 一覧を読んだ後に取消・訂正された（この版の状態が一覧と違う）
      if (inPane && r.ok && r.value.status !== v.status) {
        setOpened(null)
        setState({ kind: 'changed' })
        return
      }
      if (!r.ok || r.value.patientId !== patient.patientId || r.value.versionId !== v.versionId) {
        setOpened({ versionId: v.versionId, content: null, message: '読み込めませんでした。' })
        return
      }
      setOpened({ versionId: v.versionId, content: r.value, message: null })
    } catch (error) {
      const message = error instanceof ReasonDeclinedError && pane !== undefined ? pane.reasonText : failure(error, '版を読み込めませんでした')
      if (!superseded()) setOpened({ versionId: v.versionId, content: null, message })
    }
  }

  if (pane !== undefined) {
    const { place } = pane
    if (state.kind === 'changed')
      return (
        <TroubleAtHead key="changed" place={place} busy={place.rereading} onReread={place.rereadAll}>
          <Notice kind="warning">{pane.changedText}</Notice>
        </TroubleAtHead>
      )
    if (state.kind === 'failed' || state.kind === 'declined')
      return (
        <TroubleAtHead
          key="failed"
          place={place}
          onReread={() => {
            setState({ kind: 'loading' })
            setRound((n) => n + 1)
          }}
        >
          {state.kind === 'declined' ? <p>{pane.reasonText}</p> : state.message !== '' && <Notice kind="error">{state.message}</Notice>}
        </TroubleAtHead>
      )
    // 知らせの［読み直す］を押した後は、知らせのあった所に出す
    if (state.kind === 'loading' && round > 0)
      return (
        <AtHead key="loading" place={place}>
          <p role="status">版の一覧を読み込んでいます…</p>
        </AtHead>
      )
  }
  return (
    <section className={`${parts.panel} versions-panel`} aria-labelledby={`versions-${recordId}`}>
      <h5 id={`versions-${recordId}`} tabIndex={-1} ref={headingRef} className={parts.panelTitle}>
        {`版の一覧${state.kind === 'ok' ? `：${what}（書いた職員：${staffName(state.data.author)}）` : ''}`}
        {/* 参照の面では、記録の見出しの［古い版を閉じる］で閉じる */}
        {!inPane && (
          <Button variant="quiet" onClick={onClose}>
            閉じる
          </Button>
        )}
      </h5>
      {state.kind === 'loading' && <p role="status">版の一覧を読み込んでいます…</p>}
      {state.kind === 'failed' && state.message !== '' && <Notice kind="error">{state.message}</Notice>}
      {state.kind === 'reason' && (
        <ReasonDialog
          identity={`患者ID ${formatPatientNumber(patient.patientNumber)}　${patient.name}`}
          onChoose={(r: AccessReason) => {
            setState({ kind: 'loading' })
            setReason(r)
          }}
          onCancel={onClose}
        />
      )}
      {state.kind === 'ok' && (
        <>
          {state.data.voiding !== null && <p className={parts.band}>{voidingBand(state.data.voiding)}</p>}
          {state.data.nutrition !== null && (
            <p>
              依頼：{requestText(state.data.nutrition.request, now)}
              {state.data.nutrition.readState !== null && `　${readStateText(state.data.nutrition.readState)}`}
            </p>
          )}
          {asRows ? (
            <ul className={styles.paneVersions} aria-label="版の一覧（新しい順）">
              {state.data.versions.map((v, i) => (
                <li key={v.versionId} ref={i === 0 ? newestRef : undefined}>
                  <div className={styles.paneVersionHead}>
                    <strong>第{v.versionNumber}版</strong>
                    <StateLabel kind={v.status === 'current' ? 'confirmed' : 'superseded'}>{versionStatusText(v, state.data.versions)}</StateLabel>
                    <Button variant="quiet" onClick={() => void open(v, state.reason)}>
                      この版を開く
                    </Button>
                  </div>
                  <span>
                    確定：{staffName(v.finalizedBy)} {formatDateTime(v.finalizedAt)}
                  </span>
                  {v.correctionReason !== null && <span className={parts.text}>訂正の理由：{v.correctionReason}</span>}
                </li>
              ))}
            </ul>
          ) : (
          <table className={parts.table}>
            <thead>
              <tr>
                <th scope="col">版</th>
                <th scope="col">状態</th>
                <th scope="col">確定</th>
                <th scope="col">訂正の理由</th>
                <th scope="col">
                  <span className="visually-hidden">操作</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {state.data.versions.map((v) => (
                <tr key={v.versionId}>
                  <td className={parts.keep}>第{v.versionNumber}版</td>
                  <td className={parts.keep}>
                    <StateLabel kind={v.status === 'current' ? 'confirmed' : 'superseded'}>{versionStatusText(v, state.data.versions)}</StateLabel>
                  </td>
                  <td className={parts.keep}>
                    {staffName(v.finalizedBy)} {formatDateTime(v.finalizedAt)}
                  </td>
                  <td>{v.correctionReason ?? '―'}</td>
                  <td>
                    <Button variant="quiet" onClick={() => void open(v, state.reason)}>
                      この版を開く
                    </Button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          )}
          {opened !== null && (
            <div ref={openedRef} className={`${opened.content?.status === 'current' ? parts.version : `${parts.version} ${parts.voided}`} version-content`}>
              {opened.message !== null && <Notice kind="error">{opened.message}</Notice>}
              {opened.content === null && opened.message === null && <p role="status">版を読み込んでいます…</p>}
              {opened.content !== null && (
                <>
                  <p className={`${parts.band} version-band`}>{versionBand(opened.content, state.data.versions)}</p>
                  {print !== undefined && (
                    <div className={printStyles.entry}>
                      <Button
                        onClick={() => {
                          setPrintedText(null)
                          setPrinting(opened.content)
                        }}
                      >
                        この版を印刷する
                      </Button>
                      {printedText !== null && (
                        <div ref={printedRef} tabIndex={-1}>
                          <Notice kind="done">{printedText.text}</Notice>
                          {printedText.changed !== null && <Notice kind="warning">{printedText.changed}</Notice>}
                        </div>
                      )}
                    </div>
                  )}
                  <p>
                    診療の日時 {formatDateTime(opened.content.clinicalAt)}
                    {opened.content.guidance !== null && `　時間 ${minutesText(opened.content.guidance.guidanceMinutes)}　${formText(opened.content.guidance.guidanceForm)}`}
                  </p>
                  <SoapView
                    soap={opened.content}
                    quoted={opened.content.quotations.length > 0}
                    labels={state.data.nutrition === null ? undefined : nutritionFieldLabels}
                    quotations={<FinalizedQuotations quotations={opened.content.quotations} place={place} patient={patient} accessReason={state.reason} onOpenLabReport={onOpenLabReport} advice={quotationAdvice} />}
                  />
                </>
              )}
            </div>
          )}
        </>
      )}
      {print !== undefined && printing !== null && state.kind === 'ok' && (
        <RecordPrintDialog
          patient={patient}
          recordId={recordId}
          versionId={printing.versionId}
          versionNumber={printing.versionNumber}
          accessReason={state.reason}
          use={print}
          onOpenLabReport={onOpenLabReport}
          onClose={() => setPrinting(null)}
          onPrinted={(purpose, at, changed) => {
            setPrinting(null)
            setPrintedText({ text: printedNotice(printing.versionNumber, purpose, at), changed })
          }}
          onReread={(data, content) => {
            setState((cur) => (cur.kind === 'ok' ? { ...cur, data } : cur))
            setOpened({ versionId: content.versionId, content, message: null })
          }}
        />
      )}
    </section>
  )
}

/** 刷った後の知らせ。紙が出たか・やめたかは画面では分からないので、「印刷しました」と言い切らない。 */
function printedNotice(versionNumber: number, purpose: PrintPurpose, at: Date): string {
  return `第${versionNumber}版の印刷を記録し（目的：${purposeText(purpose)}）、印刷の画面を開きました（${formatTime(at)}）。紙が出たか、氏名と患者番号を確かめてください。紙を出さなかったときも、印刷の記録は残ります。`
}

/** 確かめの画面の見出しに出す、対象の患者の1行（RC-4）。 */
export function PatientLine({ patient }: { patient: PatientDetail }) {
  return (
    <p>
      患者ID {formatPatientNumber(patient.patientNumber)}　{patient.name}（{patient.nameKana}）{formatBirth(patient.birthDate, patient.age)}　{sexLabels[patient.sex]}
    </p>
  )
}

/** 窓の、対象の患者の枠（記録・追記の確定・取消・破棄で同じ形。visual-design.md 5.9節）。 */
export function WindowPatient({ patient }: { patient: PatientDetail }) {
  return (
    <DialogPatient
      name={patient.name}
      nameKana={patient.nameKana}
      patientNumber={<PatientNumber value={patient.patientNumber} />}
      birth={formatBirth(patient.birthDate, patient.age)}
      sex={sexLabels[patient.sex]}
    />
  )
}

/** 理由の欄（取消・破棄・訂正）。Enter では送らない。readOnly は、もう送れない入力を写せる形で残すとき・同じ理由で送り直すとき。 */
export function ReasonField({
  id,
  label,
  value,
  onChange,
  readOnly,
  inputRef,
  maxLength = reasonMaxLength,
  oneLine = false,
  caution,
  mark = null,
}: {
  id: string
  label: string
  value: string
  onChange: (v: string) => void
  readOnly?: boolean
  inputRef?: Ref<HTMLTextAreaElement>
  /** 上限の文字数（医師の記録は500、予診は200。preinterview.md 15.10）。 */
  maxLength?: number
  /** 見出し・1行の欄・残りの文字数を横に並べる（高さ 660 の画面で、窓の内容の区画に行を残すため。preinterview.md 15.3）。 */
  oneLine?: boolean
  /** 欄の名前の括弧の中に続ける注意（訂正の理由だけ。紙と記録に残り、消せないため。documents.md 20.10）。 */
  caution?: string
  /** 欄の見出しの後ろの印（別の画面の内容に替えたことなど。#1598）。 */
  mark?: ReactNode
}) {
  return (
    <div className={oneLine ? styles.oneLine : parts.reason}>
      <label htmlFor={id}>
        {label}（{maxLength}文字まで{caution !== undefined && `。${caution}`}）
        {mark}
      </label>
      <textarea id={id} ref={inputRef} rows={oneLine ? 1 : 2} value={value} maxLength={maxLength} readOnly={readOnly} onChange={(e) => onChange(e.target.value)} />
      <ReasonHint value={value} maxLength={maxLength} />
    </div>
  )
}

type Sources = { kind: 'loading' } | { kind: 'failed'; message: string } | { kind: 'ok'; items: readonly RewriteSource[] }

/**
 * 段W1：書き直しの写す元を選ぶ（REQ-323 の4。16.7）。候補は開いたときにだけ読む（返した患者ごとに監査が残る）。
 * 写す先（この受付の患者）と写す元（取消した記録の患者）は語を変えて別の行に出す（RC-6）。候補の中身（4欄）は出さない。
 */
export function RewritePanel({
  encounterId,
  patient,
  encounterLine,
  serviceDate,
  sending,
  onCopy,
  onClose,
}: {
  encounterId: string
  patient: PatientDetail
  encounterLine: string
  serviceDate: string
  sending: boolean
  onCopy: (recordId: string) => void
  onClose: () => void
}) {
  const failure = useFailureText()
  const [sources, setSources] = useState<Sources>({ kind: 'loading' })
  const [selected, setSelected] = useState<string | null>(null)
  const panelRef = useRef<HTMLElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const firstRowRef = useRef<HTMLInputElement>(null)

  // 開いたら段まで画面を動かし（上に留めた患者の帯の陰に入れない）、読み込みの間は見出しにフォーカスを置く（16.7）。
  useEffect(() => {
    revealBelowHeader(panelRef.current)
    headingRef.current?.focus({ preventScroll: true })
  }, [])
  // 候補が出たら、最初のフォーカスは一覧の1行目（16.7）。候補がない・読めないときは見出しのまま（文を読ませる）。
  const loadedWithItems = sources.kind === 'ok' && sources.items.length > 0
  useEffect(() => {
    if (loadedWithItems) firstRowRef.current?.focus({ preventScroll: true })
  }, [loadedWithItems])

  useEffect(() => {
    let live = true
    fetchRewriteSources(encounterId)
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setSources({ kind: 'failed', message: '書き直しの候補を読み込めませんでした。' })
          return
        }
        // 応答の受付・患者が、この画面の受付・患者と違えば使わない（RC-3）。
        if (r.value.encounterId !== encounterId || r.value.patientId !== patient.patientId) {
          setSources({ kind: 'failed', message: '書き直しの候補を読み込めませんでした（この受付の応答ではありません）。' })
          return
        }
        setSources({ kind: 'ok', items: r.value.items })
        setSelected(r.value.items[0]?.recordId ?? null)
      })
      .catch((error: unknown) => {
        if (live) setSources({ kind: 'failed', message: failure(error, '書き直しの候補を読み込めませんでした') })
      })
    return () => {
      live = false
    }
  }, [encounterId, patient.patientId, failure])

  const chosen = sources.kind === 'ok' ? sources.items.find((i) => i.recordId === selected) : undefined
  return (
    <section className={parts.panel} aria-labelledby="rewrite-title" ref={panelRef}>
      <h4 id="rewrite-title" tabIndex={-1} ref={headingRef} className={parts.panelTitle}>
        取消した記録から書き直す
        <Button variant="quiet" onClick={onClose}>
          やめる
        </Button>
      </h4>
      <p>
        書き直す先（この受付）：患者ID {formatPatientNumber(patient.patientNumber)}　{patient.name}（{patient.nameKana}）{formatBirth(patient.birthDate, patient.age)}　{sexLabels[patient.sex]}
        {encounterLine}
      </p>
      {sources.kind === 'loading' && <p role="status">候補を読み込んでいます…</p>}
      {sources.kind === 'failed' && sources.message !== '' && <Notice kind="error">{sources.message}</Notice>}
      {sources.kind === 'ok' && sources.items.length === 0 && (
        <p>
          この受付と同じ診療日（{serviceDate}）に、あなたが取消し、まだ書き直していない記録はありません。別の日に取消した記録は、ここでは書き直せません。
        </p>
      )}
      {sources.kind === 'ok' && sources.items.length > 0 && (
        <>
          <p>あなたが取消し、まだ書き直していない記録（この受付と同じ診療日 {serviceDate} のものだけ）</p>
          <table className={parts.table}>
            <thead>
              <tr>
                <th scope="col">写す元の患者（取消した記録の患者）</th>
                <th scope="col">診療の日時</th>
                <th scope="col">取消の日時</th>
                <th scope="col">取消の理由</th>
              </tr>
            </thead>
            <tbody>
              {sources.items.map((i, index) => (
                <tr key={i.recordId}>
                  <td>
                    <label>
                      <input ref={index === 0 ? firstRowRef : undefined} type="radio" name="rewrite-source" checked={selected === i.recordId} onChange={() => setSelected(i.recordId)} />
                      患者ID {formatPatientNumber(i.patient.patientNumber)} {i.patient.name}（{i.patient.nameKana}）{i.patient.birthDate}
                    </label>
                  </td>
                  <td>{formatDateTime(i.clinicalAt)}</td>
                  <td>{formatDateTime(i.voidedAt)}</td>
                  <td>{i.reason}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {chosen !== undefined && (
            <div className={parts.chosen}>
              <p>
                選んだ記録：患者ID {formatPatientNumber(chosen.patient.patientNumber)} {chosen.patient.name} さんの、{formatDateTime(chosen.clinicalAt)} の記録（
                {formatDateTime(chosen.voidedAt)} 取消）
              </p>
              {chosen.voidedAddendumCount > 0 && (
                <Notice kind="warning">
                  この記録には取消した追記が{chosen.voidedAddendumCount}件ありました。追記は写されません。取消した追記の中身は、{chosen.patient.name} さんの過去の記録で［取消を表示］に印を付けて絞り込むと読めます。追記の内容が {patient.name} さんにも要るときは、書き直した記録を確定した後に、改めて追記してください。
                </Notice>
              )}
              {chosen.hasQuotations && <p>引用した値は写しません。正しい患者の参照の面から引用し直してください。</p>}
              <p>
                この記録の文章を、患者ID {formatPatientNumber(patient.patientNumber)} {patient.name} さんの新しい下書きに写します。写した下書きは、確かめて確定するまで記録になりません。写したことは両方の患者の記録に残ります。
              </p>
              <Button variant="primary" disabled={sending} onClick={() => onCopy(chosen.recordId)}>
                この記録を写す
              </Button>
            </div>
          )}
        </>
      )}
    </section>
  )
}

/**
 * 理由つきの確かめのダイアログ（画面C1・D1）。理由が空の間は実行を押せず、押せない理由を欄の近くに出す（UI-5-7）。
 * sending：応答を待つ間は、理由を変えられず、閉じられない（待つ間に書いたものが、記録された後に知らせなしに消えないように。UI-5-10 の(3)、#1492）。
 * unknown：送った結果が分からない。理由を変えずに同じ操作を送り直す形にする（16.10）。
 */
export function ReasonDialogFrame({
  title,
  patient,
  lines,
  reasonLabel,
  actionLabel,
  sendingLabel,
  sending,
  error,
  onCancel,
  onSubmit,
  unknown = false,
  children,
}: {
  title: string
  patient: PatientDetail
  lines: readonly string[]
  reasonLabel: string
  actionLabel: string
  sendingLabel: string
  sending: boolean
  error: string | null
  onCancel: () => void
  onSubmit: (reason: string) => void
  unknown?: boolean
  children?: React.ReactNode
}) {
  const [reason, setReason] = useState('')
  const blank = blankReason(reason)
  return (
    <Dialog title={title} onCancel={sending ? undefined : onCancel} focusTitle>
      <WindowPatient patient={patient} />
      {lines.map((l) => (
        <p key={l}>{l}</p>
      ))}
      {children}
      {/* 最初のフォーカスは見出し（UI-5-4、16.5）。理由の欄に置くと、開いた直後に下へスクロールし、見出し・対象の患者が見えなくなる。 */}
      <ReasonField id="dialog-reason" label={reasonLabel} value={reason} onChange={setReason} readOnly={sending || unknown} />
      {error !== null && <Notice kind={unknown ? 'warning' : 'error'}>{error}</Notice>}
      {sending && <p role="status">{sendingLabel}</p>}
      {blank && <DialogCannot>理由を入れると［{actionLabel}］を押せます</DialogCannot>}
      <DialogActions
        cancel={
          <Button disabled={sending} onClick={onCancel}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" disabled={sending || blank} onClick={() => onSubmit(reason)}>
            {unknown ? 'もう一度送って確かめる' : actionLabel}
          </Button>
        }
      />
    </Dialog>
  )
}
