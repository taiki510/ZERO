// 画面H：過去の記録（受付をまたぐ時系列。REQ-302 の1・2・4・6。docs/specs/record-history.md）。
// 開いている患者（帯2と同じ患者）の記録だけを読む。要求には患者IDを入れ、応答の患者IDと各行の患者IDが開いている患者と違えば、何も出さない
// （取り違えを防ぐ。HZ-006・007）。患者を切り替えたら Workspace がこの画面を作り直し（key に患者と開いた回の印）、
// 遅れて届いた前の応答は、他の画面（ListScreens・ExamScreen）と同じ effect の live の印で捨て、描画のときも頼んだ条件の印で照らす。
// 開いている患者の共通の読み（useBackgroundRead）は使わない：60秒ごとの自動の読み直しと refresh の口が前提で、ここで使うと
// 読むたびに閲覧の記録（REQ-704）が増えるか、サーバーに新しい口が要る。読むだけで、記録を変えない。表示は記録の内容を変えず、目標値との比較・判断・推奨を足さない（REQ-302 の6）。
import { useCallback, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, staffName, type AccessReason, type PatientDetail, type StaffRef } from '../patients/api'
import { parsePatientId } from '../patients/patientId'
import { ReasonDeclinedError, useAlive, useWithReason } from '../prescriptions/slipFlow'
import { useFailureText } from '../patients/env'
import { formatPatientNumber } from '../patients/format'
import { Button, DateField, Dialog, formatDate, formatTime, Notice, parseDateInput, SelectField, StateLabel } from '../ui'
import filterStyles from './HistoryScreen.module.css'
import { ReportMarks, ReviewStateLabel } from '../labResults/LabReport'
import { describeHistoryFilter, professionLabels, recordTypeLabels, formatDateTime } from './historyFormat'
import { lineSummary } from '../prescriptions/format'
import { KeepPairs } from '../prescriptions/KeepPairs'
import { cancelCauseText, destinationLabels, groupBySpecimen, timingText } from '../labOrders/format'
import { formatServiceDate } from '../reception/format'
import { visitText } from '../reception/visit'
import { RequestTextList } from '../nutritionRequests/RequestParts'
import { causeText } from '../nutritionRequests/text'
import { fieldLabels } from '../nutritionRecords/draftEdit'
import { formText, isUnread, minutesText, readStateText, requestText } from '../nutritionRecords/text'
import { VersionsPanel, VoidedContent } from './CorrectionParts'
import { SoapView } from './SoapView'
import type { LatePrint, PrintUse } from './RecordPrintDialog'
import { AddendaSection } from './AddendaParts'
import { useAddendaDirty, type AddendaChanged, type ReportAddendum } from './addendaDirty'
import type { Reread } from './AddendumDraftEditor'
import { draftKey, liveAddendaBadge } from './addendumFormat'
import styles from './addenda.module.css'
import type { PreinterviewRow } from './preinterview'
import { At, PreinterviewView } from './PreinterviewView'
import { usePreinterviewEditing, type PreinterviewEditing } from './usePreinterviewEditing'
import quoteStyles from './quotations.module.css'
import {
  fetchRecordHistory,
  noHistoryFilter,
  type HistoryFilter,
  type HistoryProfession,
  type HistoryRecordType,
  type HistoryNutritionRecord,
  type HistoryPreinterview,
  type HistoryLabOrder,
  type HistoryLabReport,
  type HistoryNutritionRequest,
  type HistoryPrescription,
  type HistoryPrescriptionCancellation,
  type HistoryRow,
  type RecordHistory,
} from './api'

type Props = {
  /** 帯2で開いている患者。要求の患者IDはこの患者。 */
  patient: PatientDetail
  /** この患者を開いたときに選んだ理由（なければ null）。 */
  accessReason: string | null
  /** 医師の記録を書けるか（追記の入口を出す。表示の補助で、許可はサーバーが決める。#548 の AD-1）。 */
  canWriteAddendum?: boolean
  /** 追記の下書きに保存していない入力があるかを Workspace に知らせる（別の患者を開く前などの確かめ。UI-3-8。#548 の画面の確認の必須3）。 */
  onDirtyChange?: (dirty: boolean) => void
  /** 追記の下書きの書きかけの鍵が変わった（離れる前の確かめの文を、終わった保存に合わせるため）。 */
  onAddendaChange?: AddendaChanged
  /** 検査結果の行の［検査結果の画面で開く］（lab-results-review.md 13.10。同じ患者の検査結果の画面 LR でその報告を開く）。なければボタンを出さない。 */
  onOpenLabReport?: (reportId: string) => void
  /** 栄養指導の記録の行の行き先（nutrition-records.md 15.10）。渡されたときだけボタンを出す。 */
  nutrition?: NutritionLinks
  /** 開いたときに当てておく絞り込み（［過去の栄養指導をすべて見る］）。 */
  initialFilter?: HistoryFilter
  /** ログイン中の職員（自分が記録した予診に［訂正する］［取消にする］を出す。preinterview.md 15.2）。 */
  myStaffId?: string
  /** 403 access-reason-required のときに開く理由を選ばせる。選ばなければ null。 */
  askReason?: () => Promise<AccessReason | null>
  /** 渡されたときだけ（医師）、版の印刷の入口を出す。窓が消えた後に届いた印刷の結果を、枠の知らせに出す（documents.md 7.4・20.13）。 */
  onLatePrint?: (result: LatePrint) => void
}

export type NutritionLinks = {
  /** ［開いて読む］（医師。画面 NV）。 */
  readonly onRead?: (recordId: string) => void
  /** ［栄養指導の画面で開く］（書いた管理栄養士本人の行だけ。画面 N）。 */
  readonly onWrite?: { readonly myName: string; readonly open: (row: { encounterId: string; recordId: string; draft: boolean }) => void }
}

/**
 * 読めた一覧（shown が ok）か、一覧を出さずに出す文（refused）と、それを頼んだときの条件の印（cond）。いまの条件の印と違うものは「読み込み中」として扱い、出さない。
 * 追記の操作の後の読み直し（条件が同じ）の間は、前の一覧を出したままにする。一覧を作り直すと、操作の結果の知らせ・書きかけの追記の下書き・
 * 画面の位置が消えるため（#548 の画面の確認の必須2・3）。
 * alert：前の一覧を残したときの、一覧の上の注意（#658）。failed：読み直しに失敗した。ended：書きかけのある下書きが、読み直した一覧にもうない。
 */
type Alert = { readonly kind: 'failed' } | { readonly kind: 'ended'; readonly keys: readonly string[]; readonly labels: readonly string[] }
type State = { readonly cond: string; readonly shown: { readonly kind: 'ok'; readonly history: RecordHistory; readonly at: number; readonly alert: Alert | null } | { readonly kind: 'refused'; readonly message: string } }

/** 応答に、開いている患者と違う記録が混ざっているか（取り違えを防ぐ。HZ-006・007）。 */
function hasOtherPatient(h: RecordHistory, patientId: string): boolean {
  return h.patientId !== patientId || [h.records, h.nutritionRecords, h.prescriptions, h.labOrders, h.labReports, h.nutritionRequests, h.preinterviews, h.otherDrafts].some((rows) => rows.some((x) => x.patientId !== patientId))
}

/** 自分の追記の下書きと、その元の記録の名前。 */
function myAddendumDrafts(h: RecordHistory): { readonly key: string; readonly recordId: string; readonly label: string }[] {
  return h.records.flatMap((row) => row.addenda.filter((a) => a.status === 'draft').map((a) => ({ key: draftKey(a), recordId: a.recordId, label: originalLabel(row) })))
}

const originalLabel = (row: HistoryRow) => `診療の日時 ${formatDateTime(row.clinicalAt)} の記録`

const sameFilter = (a: HistoryFilter, b: HistoryFilter) => JSON.stringify(a) === JSON.stringify(b)

const noReason = () => Promise.resolve(null)

export function HistoryScreen({ patient, accessReason, canWriteAddendum = false, onDirtyChange, onAddendaChange, onOpenLabReport, nutrition, initialFilter = noHistoryFilter, myStaffId, askReason, onLatePrint }: Props) {
  const failure = useFailureText()
  /** 欄に入れている条件。診療の日は打った文字のまま持ち、当てる・比べるときは読み取った値にする（#777）。 */
  const [draftFilter, setDraftFilter] = useState<HistoryFilter>(() => ({ ...initialFilter, from: formatDate(initialFilter.from), to: formatDate(initialFilter.to) }))
  /** 読めない日付があるまま絞り込もうとした回数（欄の下に誤りを出して、違う欄へ移る）。 */
  const [dayTries, setDayTries] = useState(0)
  const [filter, setFilter] = useState<HistoryFilter>(initialFilter)
  const [state, setState] = useState<State | null>(null)
  const [rangeError, setRangeError] = useState<string | null>(null)
  const [rereading, setRereading] = useState(false)
  /** 書きかけの追記があるまま絞り込みを変えようとしているときの、次の条件（確かめの窓）。 */
  const [filterPrompt, setFilterPrompt] = useState<{ readonly next: HistoryFilter; readonly clearing: boolean } | null>(null)
  // 開く理由は条件に入れない：窓や読み直しの途中で理由を選んでも、一覧を作り直さない（書きかけの追記が消え、閲覧の記録が2件残るため）
  const condKey = JSON.stringify([patient.patientId, filter])
  const alive = useAlive()
  const { withReason } = useWithReason(accessReason as AccessReason | null, askReason ?? noReason, alive)
  const asks = askReason !== undefined
  const print: PrintUse | undefined = onLatePrint === undefined ? undefined : { askReason: askReason ?? noReason, onLate: onLatePrint }
  const reasonNow = useRef(accessReason)
  useEffect(() => {
    reasonNow.current = accessReason
  }, [accessReason])
  const headingRef = useRef<HTMLHeadingElement>(null)
  const stayRef = useRef<HTMLButtonElement>(null)

  // 追記の下書きの書きかけ（下書きごと）。画面X と同じく、Workspace の「保存していない入力」の確かめに届ける。
  const { keys: dirtyKeys, current: dirtyNow, report: reportDirty } = useAddendaDirty(onAddendaChange)
  useEffect(() => {
    onDirtyChange?.(dirtyKeys.size > 0)
  }, [dirtyKeys, onDirtyChange])
  // 画面を閉じたら、書きかけはなくなる（下書きの部品の後始末は、閉じかけのこの画面の状態には届かないため、ここで知らせる）。
  const dirtyChange = useRef(onDirtyChange)
  useEffect(() => {
    dirtyChange.current = onDirtyChange
  })
  useEffect(() => () => dirtyChange.current?.(false), [])

  /** 読みの回。患者・条件が変わった、または後の読み直しに追い越された応答は、回が違うので捨てる。 */
  const round = useRef(0)
  const newest = useRef<ReturnType<Reread> | null>(null)
  const stateNow = useRef<State | null>(null)
  /** 途中の読み直しの数（重なったら、全部が終わるまで「読み直しています」を出す）。 */
  const rereads = useRef(0)

  /**
   * 今の条件で読む。前の一覧が同じ条件のものなら、読めたときだけ差し替える（失敗と、書きかけの下書きが終わっていたときは、前の一覧と入力を残して注意を出す）。
   * 返すのは、差し替えた一覧にある自分の追記の下書きの recordId。差し替えなかったら null。追い越された読みは、後の読みの結果を返す（失敗と扱わない）。
   */
  const load = useCallback((): ReturnType<Reread> => {
    const mine = ++round.current
    const put = (shown: State['shown']) => {
      stateNow.current = { cond: condKey, shown }
      setState(stateNow.current)
    }
    const run = (async () => {
      let refused: string
      let transient = false
      try {
        const read = (reason: string | null) => fetchRecordHistory(patient.patientId, reason, filter)
        const r = await (asks ? withReason(read) : read(reasonNow.current))
        if (mine !== round.current) return newest.current
        if (r.ok && !hasOtherPatient(r.value, patient.patientId)) {
          const before = stateNow.current?.cond === condKey && stateNow.current.shown.kind === 'ok' ? stateNow.current.shown : null
          const drafts = myAddendumDrafts(r.value)
          const alive = new Set(drafts.map((d) => d.key))
          // 書きかけのある下書きが、別の画面で確定・破棄されていた：黙って差し替えると入力が知らせなしに消えるので、前の一覧を残す（UI-6-3）。
          const ended = before === null ? [] : myAddendumDrafts(before.history).filter((d) => dirtyNow.current.has(d.key) && !alive.has(d.key))
          if (before !== null && ended.length > 0) {
            put({ ...before, alert: { kind: 'ended', keys: ended.map((d) => d.key), labels: ended.map((d) => d.label) } })
            return null
          }
          put({ kind: 'ok', history: r.value, at: Date.now(), alert: null })
          return drafts.map((d) => d.key)
        }
        // 開いている患者と違う記録が混ざっていたら、書きかけがあっても何も出さない（取り違えの防止を先にする）。
        if (r.ok) refused = '開いている患者と違う記録が返ったため、表示しません。患者を開き直してください。'
        else if (r.problem.status === 404) refused = 'この患者の記録を開けませんでした。患者を探し直してください。'
        else {
          refused = '過去の記録を読み込めませんでした。時間をおいてもう一度試してください。'
          transient = true
        }
      } catch (error) {
        if (mine !== round.current) return newest.current
        refused = error instanceof ReasonDeclinedError ? '過去の記録を読み込めませんでした。この患者を開く理由を選ぶと読めます。' : failure(error, '過去の記録を読み込めませんでした')
        transient = !(error instanceof UnauthorizedError || error instanceof ForbiddenError)
      }
      const before = stateNow.current
      if (transient && before?.cond === condKey && before.shown.kind === 'ok') put({ ...before.shown, alert: { kind: 'failed' } })
      else put({ kind: 'refused', message: refused })
      return null
    })()
    newest.current = run
    return run
  }, [patient.patientId, asks, withReason, filter, failure, condKey, dirtyNow])

  /** 絞り込みを変えた・患者が変わった・画面を閉じた：前に頼んだ応答を捨てる。 */
  const dropReads = useCallback(() => {
    round.current++
    newest.current = null
  }, [])
  useEffect(() => {
    void load()
    return dropReads
  }, [load, dropReads])

  const reread: Reread = useCallback(async () => {
    rereads.current++
    setRereading(true)
    try {
      return await load()
    } finally {
      if (--rereads.current === 0) setRereading(false)
    }
  }, [load])

  /** 予診の訂正・取消の後の読み直し。書きかけの追記のために前の一覧を残したときも、今の予診は読めていない（null）。 */
  const rereadPreinterviews = async (): Promise<readonly PreinterviewRow[] | null> => {
    await reread()
    const now = stateNow.current?.shown
    return now?.kind === 'ok' && now.alert === null ? now.history.preinterviews : null
  }
  const editing = usePreinterviewEditing({ operations: { patient, myStaffId, editable: true, askReason }, place: 'H', accessReason, reread: rereadPreinterviews })

  /** 一覧の上のボタンからの読み直し。成功するとボタンが消えるので、フォーカスを見出しに移す（作った下書きの欄に移っていれば、そのまま）。 */
  const rereadFromAlert = async (discard: readonly string[]) => {
    for (const key of discard) reportDirty(key, false)
    const done = await reread()
    // 読み直せず一覧が残ったら、入力も残っているので、書きかけに戻す。
    if (done === null && stateNow.current?.shown.kind === 'ok') for (const key of discard) reportDirty(key, true)
    window.setTimeout(() => {
      if (document.activeElement === null || document.activeElement === document.body) headingRef.current?.focus()
    }, 0)
  }

  const current = state !== null && state.cond === condKey ? state.shown : null

  const changeFilter = (next: HistoryFilter, clearing: boolean) => {
    if (clearing) setDraftFilter(next)
    setFilter(next)
  }
  /** 絞り込みを変える前の確かめ（UI-3-8）：一覧を作り直すと、保存していない追記の入力が消える。条件が同じなら作り直さない。 */
  const askFilter = (next: HistoryFilter, clearing: boolean) => {
    if (!sameFilter(next, filter) && dirtyNow.current.size > 0) {
      setFilterPrompt({ next, clearing })
      return
    }
    setRangeError(null)
    if (clearing) setDraftFilter(next)
    if (!sameFilter(next, filter)) setFilter(next)
  }
  /** 欄の条件を、一覧に当てる形にする。空は「その側は絞り込まない」。読めない字はそのまま（条件なしと読まない。当てる前に apply が止める）。 */
  const readDay = (text: string) => (text.trim() === '' ? '' : (parseDateInput(text) ?? text))
  const wanted: HistoryFilter = { ...draftFilter, from: readDay(draftFilter.from), to: readDay(draftFilter.to) }
  const apply = () => {
    // 読めない字があるまま押したら、一覧を変えない。誤りは欄の下に出し、最初の違う欄へ移る。
    if ([wanted.from, wanted.to].some((day) => day !== '' && parseDateInput(day) === null)) {
      setRangeError(null)
      setDayTries((n) => n + 1)
      return
    }
    // Enter では欄を離れないので、ここで欄の字の形を直す。
    setDraftFilter({ ...draftFilter, from: formatDate(wanted.from), to: formatDate(wanted.to) })
    if (wanted.from !== '' && wanted.to !== '' && wanted.from > wanted.to) {
      setRangeError('期間の終わりは、始まりと同じかそれより後の日にしてください。')
      return
    }
    askFilter(wanted, false)
  }

  const appliedText = describeHistoryFilter(filter)
  const pending = !sameFilter(wanted, filter)

  return (
    <section aria-labelledby="history-screen-title">
      <h1 id="history-screen-title" tabIndex={-1} ref={headingRef}>
        過去の記録：{patient.name}（患者ID {formatPatientNumber(patient.patientNumber)}）
      </h1>
      <form
        className={`history-filter ${filterStyles.filter}`}
        aria-label="記録の絞り込み"
        onSubmit={(e) => {
          e.preventDefault()
          apply()
        }}
      >
        <SelectField label="職種" value={draftFilter.profession} onChange={(e) => setDraftFilter({ ...draftFilter, profession: e.target.value as HistoryProfession | '' })}>
          <option value="">すべて</option>
          {(Object.keys(professionLabels) as HistoryProfession[]).map((p) => (
            <option key={p} value={p}>
              {professionLabels[p]}
            </option>
          ))}
        </SelectField>
        <SelectField label="記録の種類" value={draftFilter.recordType} onChange={(e) => setDraftFilter({ ...draftFilter, recordType: e.target.value as HistoryRecordType | '' })}>
          <option value="">すべて</option>
          {(Object.keys(recordTypeLabels) as HistoryRecordType[]).map((t) => (
            <option key={t} value={t}>
              {recordTypeLabels[t]}
            </option>
          ))}
        </SelectField>
        <DateField submitted={dayTries} label="診療の日（から）" value={draftFilter.from} onChange={(from) => setDraftFilter((f) => ({ ...f, from }))} />
        <DateField submitted={dayTries} label="診療の日（まで）" value={draftFilter.to} onChange={(to) => setDraftFilter((f) => ({ ...f, to }))} />
        {/* 欄の下の1行の分だけ高さが違うので、ラベルのないものは欄の段にそろえる */}
        <div className={filterStyles.rest}>
          <label className={filterStyles.check}>
            <input type="checkbox" checked={draftFilter.includeVoided === true} onChange={(e) => setDraftFilter({ ...draftFilter, includeVoided: e.target.checked })} />
            取消を表示
          </label>
          <button type="submit" className="primary">
            絞り込む
          </button>
          <button type="button" onClick={() => askFilter(noHistoryFilter, true)}>
            絞り込みをやめる
          </button>
        </div>
      </form>
      {rangeError !== null && <Notice kind="error">{rangeError}</Notice>}
      {/* 一覧に当てている条件を、欄の値とは別に文字で出す（UI-6-10）。欄を変えて［絞り込む］を押していないときは、そのことも出す。 */}
      <p className="history-applied" aria-live="polite">
        一覧の絞り込み：{appliedText ?? 'なし（すべての記録）'}
      </p>
      {pending && (
        <Notice kind="warning">
          欄の条件は、まだ一覧に当てていません。下の一覧は「{appliedText ?? '絞り込みなし'}」の条件のものです。欄の条件で見るには［絞り込む］を押してください。
        </Notice>
      )}
      {current === null && <p role="status">過去の記録を読み込んでいます…</p>}
      {rereading && current !== null && <p role="status">過去の記録を読み直しています…</p>}
      {current?.kind === 'refused' && current.message !== '' && (
        <>
          <Notice kind="error">{current.message}</Notice>
          <button type="button" onClick={() => void rereadFromAlert([])}>
            もう一度読み込む
          </button>
        </>
      )}
      {current?.kind === 'ok' && current.alert !== null && (
        <HistoryAlert alert={current.alert} at={current.at} dirty={dirtyKeys.size > 0} busy={rereading} onReread={(discard) => void rereadFromAlert(discard)} />
      )}
      {editing.notice}
      {current?.kind === 'ok' && <HistoryList preinterviewEditing={editing} history={current.history} appliedText={appliedText} includesVoided={filter.includeVoided === true} patient={patient} accessReason={accessReason} canWriteAddendum={canWriteAddendum} onReread={reread} onDirtyChange={reportDirty} onOpenLabReport={onOpenLabReport} nutrition={nutrition} print={print} />}
      {editing.dialog}
      {filterPrompt !== null && (
        <Dialog title="絞り込みを変える前に確かめてください" onCancel={() => setFilterPrompt(null)} initialFocus={stayRef}>
          <p>{patient.name}さんの追記の下書きに、保存していない入力があります（追記の下書きは自動では保存されません）。絞り込みを変えると、入れた内容は失われます。</p>
          <div className="dialog-actions">
            <Button variant="primary" ref={stayRef} onClick={() => setFilterPrompt(null)}>
              この画面に残る
            </Button>
            <span className="spacer" />
            <Button
              variant="heavy"
              onClick={() => {
                setFilterPrompt(null)
                setRangeError(null)
                changeFilter(filterPrompt.next, filterPrompt.clearing)
              }}
            >
              {filterPrompt.clearing ? '入力を捨てて絞り込みをやめる' : '入力を捨てて絞り込む'}
            </Button>
          </div>
        </Dialog>
      )}
    </section>
  )
}

/** 前の一覧を残したことの注意（#658 の画面の設計の6節）。いつの一覧かと、書きかけがどうなっているかを出す。 */
function HistoryAlert({ alert, at, dirty, busy, onReread }: { alert: Alert; at: number; dirty: boolean; busy: boolean; onReread: (discard: readonly string[]) => void }) {
  const ended = alert.kind === 'ended'
  return (
    <Notice kind="warning">
      {ended
        ? `書きかけの追記の下書き（${alert.labels.join('、')}）が、別の画面で確定または破棄されています。この入力はもう保存できません。要る文を写してから、［入力を捨てて読み直す］を押してください。`
        : `過去の記録を読み直せませんでした。下の一覧は ${formatTime(at)} 時点のものです。${dirty ? '書きかけの追記は残っています。' : ''}`}
      <div className={styles.abandon}>
        <Button disabled={busy} onClick={() => onReread(ended ? alert.keys : [])}>
          {ended ? '入力を捨てて読み直す' : 'もう一度読み直す'}
        </Button>
      </div>
    </Notice>
  )
}

type Entry =
  | { readonly kind: 'record'; readonly row: HistoryRow }
  | { readonly kind: 'nutrition-record'; readonly row: HistoryNutritionRecord }
  | { readonly kind: 'prescription'; readonly row: HistoryPrescription }
  | { readonly kind: 'preinterview'; readonly row: HistoryPreinterview }
  | { readonly kind: 'lab-order'; readonly row: HistoryLabOrder }
  | { readonly kind: 'lab-report'; readonly row: HistoryLabReport }
  | { readonly kind: 'nutrition-request'; readonly row: HistoryNutritionRequest }

/** 記録と処方を、診療の日時（処方・検査の指示・栄養指導の依頼は受付の時刻）の新しい順に並べ合わせる（サーバーの並びと同じ。同じ時刻は、並べ合わせる前の順のまま）。 */
function mergeEntries(history: RecordHistory): Entry[] {
  const all: Entry[] = [
    ...history.records.map((row): Entry => ({ kind: 'record', row })),
    ...history.nutritionRecords.map((row): Entry => ({ kind: 'nutrition-record', row })),
    ...history.prescriptions.map((row): Entry => ({ kind: 'prescription', row })),
    ...history.preinterviews.map((row): Entry => ({ kind: 'preinterview', row })),
    ...history.labOrders.map((row): Entry => ({ kind: 'lab-order', row })),
    ...history.labReports.map((row): Entry => ({ kind: 'lab-report', row })),
    ...history.nutritionRequests.map((row): Entry => ({ kind: 'nutrition-request', row })),
  ]
  return all.sort((a, b) => Date.parse(b.row.clinicalAt) - Date.parse(a.row.clinicalAt))
}

function HistoryList({
  preinterviewEditing,
  history,
  appliedText,
  includesVoided,
  patient,
  accessReason,
  canWriteAddendum,
  onReread,
  onDirtyChange,
  onOpenLabReport,
  nutrition,
  print,
}: {
  preinterviewEditing: PreinterviewEditing
  history: RecordHistory
  appliedText: string | null
  /** 取消した記録も出す条件か。 */
  includesVoided: boolean
  patient: PatientDetail
  accessReason: string | null
  canWriteAddendum: boolean
  onReread: Reread
  onDirtyChange: ReportAddendum
  onOpenLabReport?: (reportId: string) => void
  nutrition?: NutritionLinks
  print?: PrintUse
}) {
  const entries = mergeEntries(history)
  const omittedText = history.omittedItemTypes.length === 0 ? null : history.omittedItemTypes.map((t) => (t === 'preinterview' ? '予診の一部（身長・体重のほか）' : t === 'lab-report' ? '検査結果' : recordTypeLabels[t])).join('、')
  return (
    <>
      {history.otherDrafts.some((d) => d.addendumOfRecordId === null) && (
        <Notice kind="info">
          他の職員の下書き（未確定）があります：{history.otherDrafts.filter((d) => d.addendumOfRecordId === null).map((d) => staffName(d.author)).join('、')}。中身は書いた職員だけが見られます。
        </Notice>
      )}
      {omittedText !== null && <Notice kind="warning">{omittedText}は、あなたの職種ではこの一覧に出ません（{omittedText}がないという意味ではありません）。</Notice>}
      {history.unknownRecordCount > 0 && <Notice kind="warning">この画面では出せない記録が {history.unknownRecordCount}件あります（種類が分からないため、一覧に出していません）。</Notice>}
      {entries.length === 0 ? (
        <>
          {history.unknownRecordCount > 0 || (omittedText !== null && appliedText !== null) ? null : <p>{appliedText !== null ? `条件（${appliedText}）に合う記録はありません。` : 'この患者の確定した記録はありません（取消した記録を除く）。'}</p>}
          {/* 取消した記録があるかは、この読みでは分からない。「記録は1つもない」と読ませない（UI-6-10） */}
          {!includesVoided && <p>取消した記録も見るときは、［取消を表示］に印を付けて［絞り込む］を押してください。</p>}
        </>
      ) : (
        <ol className="history-list" aria-label="記録（診療の日時の新しい順）">
          {entries.map((e) =>
            e.kind === 'preinterview' ? (
              <li key={`pi:${e.row.preinterviewId}`}>
                <PreinterviewItem row={e.row} editing={preinterviewEditing} />
              </li>
            ) : e.kind === 'lab-order' ? (
              <li key={`lab:${e.row.versionId}`}>
                <LabOrderItem row={e.row} />
              </li>
            ) : e.kind === 'nutrition-record' ? (
              <li key={`ng:${e.row.recordId}:${e.row.versionId ?? 'draft'}`}>
                <NutritionRecordItem row={e.row} patient={patient} accessReason={accessReason} links={nutrition} onOpenLabReport={onOpenLabReport} print={print} />
              </li>
            ) : e.kind === 'nutrition-request' ? (
              <li key={`nr:${e.row.versionId}`}>
                <NutritionRequestItem row={e.row} />
              </li>
            ) : e.kind === 'lab-report' ? (
              <li key={`labr:${e.row.reportId}`}>
                <LabReportItem row={e.row} onOpen={onOpenLabReport} />
              </li>
            ) : e.kind === 'prescription' ? (
              <li key={`rx:${e.row.versionId}`}>
                <PrescriptionItem row={e.row} />
              </li>
            ) : (
              <li key={`${e.row.recordId}:${e.row.versionId ?? 'draft'}`}>
                <HistoryItem
                  row={e.row}
                  patient={patient}
                  accessReason={accessReason}
                  otherAddendumAuthors={history.otherDrafts.filter((d) => d.addendumOfRecordId === e.row.recordId).map((d) => d.author)}
                  canWriteAddendum={canWriteAddendum}
                  onReread={onReread}
                  onDirtyChange={onDirtyChange}
                  onOpenLabReport={onOpenLabReport}
                  print={print}
                />
              </li>
            ),
          )}
        </ol>
      )}
      {history.truncated && <Notice kind="warning">記録が多いため、新しいほうから一部だけを出しています。期間を絞ってください。</Notice>}
    </>
  )
}

/** 予診の行。訂正・取消の窓には、この行の患者・受付・予診・版を渡す（帯2・列から取り直さない。preinterview.md 15.7 の1）。 */
function PreinterviewItem({ row, editing }: { row: HistoryPreinterview; editing: PreinterviewEditing }) {
  const patientId = parsePatientId(row.patientId)
  return <PreinterviewView row={row} heading={<>診療の日時 <At>{formatDateTime(row.clinicalAt)}</At>　{recordTypeLabels.preinterview}</>} actions={patientId === null ? {} : editing.actionsOf(row, patientId, row.encounterId)} />
}

function statusLabel(row: HistoryRow): string {
  if (row.status === 'draft') return row.versionNumber >= 2 ? `訂正の下書き（第${row.versionNumber}版・あなたの下書き・未確定）` : '下書き（あなたの下書き・未確定）'
  if (row.voiding !== null) return `取消（取消：${staffName(row.voiding.voidedBy)} ${formatDateTime(row.voiding.voidedAt)}　理由：${row.voiding.reason}）`
  return row.versionNumber >= 2 ? `訂正あり（第${row.versionNumber}版）` : '確定'
}

function HistoryItem({
  row,
  patient,
  accessReason,
  otherAddendumAuthors,
  canWriteAddendum,
  onReread,
  onDirtyChange,
  onOpenLabReport,
  print,
}: {
  row: HistoryRow
  patient: PatientDetail
  accessReason: string | null
  otherAddendumAuthors: readonly StaffRef[]
  canWriteAddendum: boolean
  onReread: Reread
  onDirtyChange: ReportAddendum
  onOpenLabReport?: (reportId: string) => void
  print?: PrintUse
}) {
  const draft = row.status === 'draft'
  const [versionsOpen, setVersionsOpen] = useState(false)
  return (
    <article
      className={draft ? 'finalized-record history-draft' : row.voiding !== null ? 'finalized-record voided' : 'finalized-record'}
      data-record-id={row.recordId}
      data-patient-id={row.patientId}
      data-version-id={row.versionId ?? ''}
    >
      <h3>
        診療の日時 {formatDateTime(row.clinicalAt)}　{recordTypeLabels[row.recordType]}　
        <span className="history-status">{statusLabel(row)}</span>
        {row.rewriteOf !== null && '　書き直し（取消した記録から写した）'}
        {liveAddendaBadge(row.addenda) !== null && `　${liveAddendaBadge(row.addenda)}`}
      </h3>
      <p>
        書いた職員：{staffName(row.author)}（{professionLabels[row.profession]}）
        {row.finalizedBy !== null && row.finalizedAt !== null && <>　確定：{staffName(row.finalizedBy)} {formatDateTime(row.finalizedAt)}</>}
      </p>
      {row.voiding !== null ? <VoidedContent voiding={row.voiding} soap={row} quoted={row.quotationCount > 0} /> : <SoapView soap={row} quoted={row.quotationCount > 0} />}
      {/* 引用は件数だけ（値は版の中身で見る）。確かめられないだけのものも含むので「変わった」と言い切らない（record-quotations.md 14.7） */}
      {row.quotationCount > 0 && (
        <p>
          引用 {row.quotationCount}件{row.quotationSourceChanged && <span className={quoteStyles.mark}>出所の確かめが要る引用あり</span>}
        </p>
      )}
      {!draft && (row.versionNumber >= 2 || row.voiding !== null || row.quotationCount > 0 || print !== undefined) && (
        <button type="button" aria-expanded={versionsOpen} onClick={() => setVersionsOpen((o) => !o)}>
          {row.versionNumber >= 2 || row.voiding !== null ? '古い版を見る' : row.quotationCount > 0 ? '引用した値を見る' : '版を開く'}
        </button>
      )}
      {versionsOpen && <VersionsPanel recordId={row.recordId} patient={patient} accessReason={accessReason} onClose={() => setVersionsOpen(false)} place="other" onOpenLabReport={onOpenLabReport} print={print} />}
      {!draft && row.versionId !== null && row.encounterId !== null && (
        <AddendaSection
          original={{ recordId: row.recordId, versionId: row.versionId, versionNumber: row.versionNumber, voided: row.voiding !== null, label: originalLabel(row) }}
          patient={patient}
          encounterId={row.encounterId}
          addenda={row.addenda}
          myDrafts={row.addenda.flatMap((a) => (a.status === 'draft' && a.revision !== null ? [{ ...a, revision: a.revision }] : []))}
          otherDraftAuthors={otherAddendumAuthors}
          hiddenVoidedCount={row.voidedAddendumCount}
          canWrite={canWriteAddendum}
          place="other"
          accessReason={accessReason}
          onOpenLabReport={onOpenLabReport}
          print={print}
          onReread={onReread}
          onDirtyChange={onDirtyChange}
        />
      )}
    </article>
  )
}

const prescriptionCancelCauseLabels = { mixup: '取り違え（別の患者・別の受付に確定した）', other: 'その他' } as const

/** 取消した処方の帯（記録の取消の帯 voidingBand と同じ形。HZ-139）。 */
function prescriptionCancelBand(c: HistoryPrescriptionCancellation): string {
  return `取消した処方です。有効な処方ではありません（取消：${staffName(c.cancelledBy)} ${formatDateTime(c.cancelledAt)}　区分：${prescriptionCancelCauseLabels[c.cause]}　理由：${c.reason}）`
}

function prescriptionStatusLabel(row: HistoryPrescription): string {
  if (row.cancellation !== null) return `取消（取消：${staffName(row.cancellation.cancelledBy)} ${formatDateTime(row.cancellation.cancelledAt)}　理由：${row.cancellation.reason}）`
  return row.versionNumber >= 2 ? `訂正あり（第${row.versionNumber}版）` : '確定'
}

function PrescriptionLines({ row }: { row: HistoryPrescription }) {
  return (
    <ul>
      {row.lines.map((l) => (
        <li key={l.lineNo}>
          <KeepPairs>{lineSummary(l)}</KeepPairs>
          {l.note !== '' && `　補足：${l.note}`}
        </li>
      ))}
    </ul>
  )
}

/** 取消した処方の中身：既定では畳み、開くと帯の下に出す（記録の VoidedContent と同じ形。今の処方と読み違えないため。HZ-139）。 */
function CancelledPrescriptionContent({ row, cancellation }: { row: HistoryPrescription; cancellation: HistoryPrescriptionCancellation }) {
  const [open, setOpen] = useState(false)
  return (
    <div className="voided-record">
      <p className="voided-band">{prescriptionCancelBand(cancellation)}</p>
      <button type="button" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
        {open ? '取消した処方を閉じる' : '取消した処方を開く'}
      </button>
      {open && (
        <div className="voided-content">
          <PrescriptionLines row={row} />
        </div>
      )}
    </div>
  )
}

/**
 * 前回の処方（確定した今の版）。内容は処方の画面と同じ文で出し、目標値との比較・判断・推奨を足さない（REQ-302 の6）。
 * 見出しは受診の日（受付の値）。確定・訂正の日時は「確定：」の後にだけ出す（訂正した日を受診の日と読ませない。#1397）。
 * 「取消を表示」のときに返る取消した処方は、取消の帯を出して中身を畳む（HZ-139。prescriptions.md 15.7）。
 */
function PrescriptionItem({ row }: { row: HistoryPrescription }) {
  const cancelled = row.cancellation
  return (
    <article
      className={cancelled !== null ? 'finalized-record voided' : 'finalized-record'}
      data-prescription-id={row.prescriptionId}
      data-patient-id={row.patientId}
      data-version-id={row.versionId}
      data-status={row.status}
    >
      <h3>
        受診 {visitText(row)}　{recordTypeLabels.prescription}{'　'}
        <span className="history-status">{prescriptionStatusLabel(row)}</span>
      </h3>
      <p>
        {row.dispensing === 'inside' ? '院内処方' : '院外処方'}　書いた職員：{staffName(row.author)}（{professionLabels[row.profession]}）　確定：{staffName(row.finalizedBy)} {formatDateTime(row.finalizedAt)}
        {row.versionNumber >= 2 && `（第${row.versionNumber}版。訂正の確定）`}
      </p>
      {cancelled === null && row.correctionInProgress !== null && (
        <p className="history-status">訂正中（{staffName(row.correctionInProgress.author)}が第{row.correctionInProgress.versionNumber}版を下書き中。確定するまでこの版が今の処方です）</p>
      )}
      {cancelled !== null ? <CancelledPrescriptionContent row={row} cancellation={cancelled} /> : <PrescriptionLines row={row} />}
    </article>
  )
}

/** 取消した検査の指示の帯（処方の取消の帯と同じ形。lab-orders-ui.md 10節。HZ-139）。 */
function labCancelBand(c: NonNullable<HistoryLabOrder['cancellation']>): string {
  return `取消した検査の指示です。有効な指示ではありません（取消：${staffName(c.cancelledBy)} ${formatDateTime(c.cancelledAt)}　区分：${cancelCauseText(c.cause)}${c.reason === null ? '' : `　理由：${c.reason}`}）`
}

function LabOrderContent({ row }: { row: HistoryLabOrder }) {
  return (
    <>
      <p>
        指示の日 {formatServiceDate(row.orderedOn)}　{timingText(row.timing, row.scheduledOn)}　{row.destination === null ? '外注・院内：不明' : destinationLabels[row.destination]}
      </p>
      <p className="lab-items">{groupBySpecimen(row.items)}</p>
    </>
  )
}

/**
 * 栄養指導の記録（nutrition-records.md 15.10）。依頼した医師にだけ「未読」「訂正あり（未読）」「取消（未確かめ）」を出す。
 * ここでは［読んだ］を押せない（ほかの記録と並んで一部だけが見え、読み終えたかを画面で決められない）。取消した記録の中身は開くまで出さない。
 */
function NutritionRecordItem({ row, patient, accessReason, links, onOpenLabReport, print }: { row: HistoryNutritionRecord; patient: PatientDetail; accessReason: string | null; links?: NutritionLinks; onOpenLabReport?: (reportId: string) => void; print?: PrintUse }) {
  const draft = row.status === 'draft'
  const [versionsOpen, setVersionsOpen] = useState(false)
  const [now] = useState(() => new Date().toISOString())
  const status = draft
    ? row.versionNumber >= 2
      ? `訂正の下書き（第${row.versionNumber}版・あなたの下書き・未確定）`
      : '下書き（あなたの下書き・未確定）'
    : row.voiding !== null
      ? `取消（取消：${staffName(row.voiding.voidedBy)} ${formatDateTime(row.voiding.voidedAt)}　理由：${row.voiding.reason}）`
      : row.versionNumber >= 2
        ? `訂正あり（第${row.versionNumber}版）`
        : '確定'
  const mark = row.readState !== null && (isUnread(row.readState) || row.readState === 'voided_unacknowledged') ? readStateText(row.readState) : null
  return (
    <article className={draft ? 'finalized-record history-draft' : row.voiding !== null ? 'finalized-record voided' : 'finalized-record'} data-record-id={row.recordId} data-patient-id={row.patientId} data-version-id={row.versionId ?? ''}>
      <h3>
        診療の日時 {formatDateTime(row.clinicalAt)}　{recordTypeLabels.nutrition_guidance}　<span className="history-status">{status}</span>
        {mark !== null && (
          <>
            {'　'}
            <StateLabel kind={row.readState === 'voided_unacknowledged' ? 'voided' : 'unconfirmed'}>{mark}</StateLabel>
          </>
        )}
      </h3>
      <p>
        書いた職員：{staffName(row.author)}（{professionLabels.dietitian}）{row.finalizedAt !== null && `　確定：${formatDateTime(row.finalizedAt)}`}
      </p>
      <p>
        時間 {minutesText(row.guidanceMinutes)}　{formText(row.guidanceForm)}　{row.request === null ? '依頼なし' : `依頼：${requestText(row.request, now)}`}
      </p>
      {row.voiding !== null ? <VoidedContent voiding={row.voiding} soap={row} labels={fieldLabels} /> : <SoapView soap={row} labels={fieldLabels} />}
      <div className={styles.abandon}>
        {!draft && links?.onRead !== undefined && <Button onClick={() => links.onRead?.(row.recordId)}>開いて読む</Button>}
        {links?.onWrite !== undefined && links.onWrite.myName === staffName(row.author) && (
          <Button onClick={() => links.onWrite?.open({ encounterId: row.encounterId, recordId: row.recordId, draft })}>栄養指導の画面で開く</Button>
        )}
        {!draft && (row.versionNumber >= 2 || row.voiding !== null || print !== undefined) && (
          <Button aria-expanded={versionsOpen} onClick={() => setVersionsOpen((o) => !o)}>
            {row.versionNumber >= 2 || row.voiding !== null ? '古い版を見る' : '版を開く'}
          </Button>
        )}
      </div>
      {versionsOpen && <VersionsPanel recordId={row.recordId} patient={patient} accessReason={accessReason} onClose={() => setVersionsOpen(false)} place="other" onOpenLabReport={onOpenLabReport} print={print} />}
    </article>
  )
}

/**
 * 確定した栄養指導の依頼（lab-orders-and-nutrition-requests.md 7.7・14.10 の5）。検査の指示の行にそろえる。閲覧の画面なので、引き受け・取消の操作を置かない。
 * 取消した依頼は帯を出して中身を畳み、日時・医師・区分だけを出す（理由は出さない。管理栄養士も読むため。HZ-535）。
 */
function NutritionRequestItem({ row }: { row: HistoryNutritionRequest }) {
  const cancelled = row.cancellation
  const [open, setOpen] = useState(false)
  return (
    <article
      className={cancelled !== null ? 'finalized-record voided' : 'finalized-record'}
      data-nutrition-request-id={row.nutritionRequestId}
      data-patient-id={row.patientId}
      data-version-id={row.versionId}
      data-status={row.status}
    >
      <h3>
        受診 {visitText(row)}　{recordTypeLabels['nutrition-request']}{'　'}
        <span className="history-status">{cancelled === null ? `確定（${staffName(row.author)} ${formatDateTime(row.finalizedAt)}）` : '取消'}</span>
      </h3>
      {cancelled === null ? (
        <RequestTextList text={row} />
      ) : (
        <div className="voided-record">
          <p className="voided-band">
            取消した依頼です。有効な依頼ではありません（取消：{staffName(cancelled.cancelledBy)} {formatDateTime(cancelled.cancelledAt)}　区分：{causeText(cancelled.cause)}）
          </p>
          <button type="button" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
            {open ? '取り消された内容を閉じる' : '取り消された内容を見る'}
          </button>
          {open && (
            <div className="voided-content">
              <p>
                依頼した医師 {staffName(row.author)}　確定 {formatDateTime(row.finalizedAt)}
              </p>
              <RequestTextList text={row} />
            </div>
          )}
        </div>
      )}
    </article>
  )
}

/**
 * 検査結果の報告の行（lab-results-review.md 6.8・13.10）。値は出さず、採取日・届いた日・検査会社・項目の名前と、状態・訂正・印を文字で出す。
 * 日付は採取日。［検査結果の画面で開く］で、同じ患者の検査結果の画面（LR）にその報告を開く（患者は開き直さない）。
 */
function LabReportItem({ row, onOpen }: { row: HistoryLabReport; onOpen?: (reportId: string) => void }) {
  const names = row.itemNames.split('・').filter((n) => n !== '')
  const items = names.length === 0 ? '' : names.length === 1 ? names[0] : `${names[0]} ほか${names.length - 1}項目`
  return (
    <article className="finalized-record" data-lab-report-id={row.reportId} data-patient-id={row.patientId}>
      <h3>
        検査結果　採取 {formatDate(row.collectedOn)}（届いた日 {formatDate(row.reportedOn).slice(5)}）{'　'}
        <ReviewStateLabel state={row.reviewState} />
        {row.corrected && (
          <>
            {' '}
            <StateLabel kind="corrected">訂正あり</StateLabel>
          </>
        )}
      </h3>
      <p>
        {row.sourceName}　{items}
      </p>
      <p>
        <ReportMarks urgent={row.hasUrgentFlag} outside={row.hasOutOfReference} blocked={row.blockedCorrection} unlinkedElsewhere={row.sameSpecimenUnlinked} />
      </p>
      {onOpen !== undefined && (
        <p>
          <button type="button" onClick={() => onOpen(row.reportId)}>
            検査結果の画面で開く
          </button>
        </p>
      )}
    </article>
  )
}

/**
 * 確定した検査の指示（lab-orders-ui.md 10節）。処方の行にそろえる。時系列には［取消にする］を置かない（閲覧の画面。6.1）。
 * 「取消を表示」のときに返る取消した指示は、取消の帯を出して中身を畳む（取消した別の患者の指示を、この患者の指示と読ませない）。
 */
function LabOrderItem({ row }: { row: HistoryLabOrder }) {
  const cancelled = row.cancellation
  const [open, setOpen] = useState(false)
  return (
    <article
      className={cancelled !== null ? 'finalized-record voided' : 'finalized-record'}
      data-lab-order-id={row.labOrderId}
      data-patient-id={row.patientId}
      data-version-id={row.versionId}
      data-status={row.status}
    >
      <h3>
        受診 {visitText(row)}　{recordTypeLabels['lab-order']}{'　'}
        <span className="history-status">{cancelled === null ? `確定（${staffName(row.author)} ${formatDateTime(row.finalizedAt)}）` : '取消'}</span>
      </h3>
      {cancelled === null ? (
        <LabOrderContent row={row} />
      ) : (
        <div className="voided-record">
          <p className="voided-band">{labCancelBand(cancelled)}</p>
          <button type="button" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
            {open ? '取消した検査の指示を閉じる' : '取消した検査の指示を開く'}
          </button>
          {open && (
            <div className="voided-content">
              <LabOrderContent row={row} />
            </div>
          )}
        </div>
      )}
    </article>
  )
}
