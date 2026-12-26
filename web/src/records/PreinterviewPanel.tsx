// 予診の面（docs/specs/preinterview.md、#531）。受付の予診を読み、記録できる職員には入力の欄を出す。
// 診察画面（画面X）では読むだけ、看護師の予診の画面では入力もする。
// 訂正・取消・版の窓は usePreinterviewEditing（15.2〜15.7）。操作に要る値（operations）を渡した画面だけで出す。
// 決まり（15節の「必ず入れること」）：単位は欄の横に文字で出して選ばせない／範囲の外は「入力の確かめ」で「異常」「高値」と書かず、保存した後に印を付けない／
// 測った日時と記録した日時を見分けられるように出す／管理栄養士には身長・体重だけを出し「ない」と読ませない。
// 聞き取りの欄はテンプレートを呼び出せる（#993。record-templates.md 14.9節とチケットの画面の設計）。
import { useCallback, useEffect, useId, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type AccessReason, type PatientDetail } from '../patients/api'
import { useFailureText } from '../patients/env'
import { ReasonDeclinedError, type WithReason } from '../prescriptions/slipFlow'
import type { PatientId } from '../patients/patientId'
import { Button, formatDateTime, fromClinicInputValue, Notice, toClinicInputValue, ZeroLook } from '../ui'
import { useStatusLabels } from '../reception/statusLabelsContext'
import {
  fetchMeasurementItems,
  fetchPreinterviews,
  measurementInputs,
  outOfRangeItems,
  recordPreinterview,
  unitLabels,
  type MeasurementItem,
  type OutOfRangeAnswer,
  type PreinterviewRow,
} from './preinterview'
import { isHeightOrWeight } from './preinterviewEdit'
import styles from './PreinterviewPanel.module.css'
import { At, PreinterviewView } from './PreinterviewView'
import { useEntryListName, useHeightWeightOnly } from './preinterviewEntry'
import { TemplateDialog, interviewMaxLength } from './TemplateDialog'
import { usePreinterviewEditing, type PreinterviewOperations } from './usePreinterviewEditing'

type Props = {
  readonly encounterId: string
  readonly patientId: PatientId
  readonly accessReason: string | null
  /** 入力の欄を出すか（看護師の予診の画面。診察画面では読むだけ）。 */
  readonly canRecord: boolean
  /** 値の行に［O欄に引用］を出すか（診察画面の参照の面だけ。#535）。 */
  readonly quotable?: boolean
  /** 変わるたびに読み直す（引用が断られた後など）。 */
  readonly reloadToken?: number
  /** 記録した後（受付の状態が変わったことを呼ぶ側に知らせる）。 */
  readonly onRecorded?: () => void
  /**
   * 聞き取りでテンプレートを呼び出せる職員（preinterview.record。医師・看護師）にだけ渡す。patient は開いている患者、destination は窓の「入れる先」の行。
   * 身長・体重だけを記録できる管理栄養士には渡さない（押すと 403 になるボタンを出さない）。
   */
  readonly template?: { readonly patient: PatientDetail; readonly destination: string }
  /** 記録していない入力（測定値・聞き取り）があるか。離れるときの確かめに使う（UI-3-8）。 */
  readonly onDirtyChange?: (dirty: boolean) => void
  /** 札の［訂正する］［取消にする］［古い版を見る］に要る値（15.2）。渡さなければ、札は読むだけ。 */
  readonly operations?: PreinterviewOperations
}

type Loaded = { kind: 'loading' } | { kind: 'failed'; message: string } | { kind: 'ok'; rows: readonly PreinterviewRow[] }

/** datetime-local の欄の値（日本時間。端末の時間帯で出さない。UW-4-2、#664）。 */
function localNow(): string {
  return toClinicInputValue(new Date()) ?? ''
}

/** 受付の予診の面。 */
export function PreinterviewPanel({ encounterId, patientId, accessReason, canRecord, quotable = false, reloadToken = 0, onRecorded, template, onDirtyChange, operations }: Props) {
  const statusLabels = useStatusLabels()
  const failure = useFailureText()
  const [loaded, setLoaded] = useState<Loaded>({ kind: 'loading' })
  /** 測定の項目。null は読んでいる間。読めなかったときは、「設定されていない」と言わないように分ける（UI-6-10）。 */
  const [allItems, setItems] = useState<readonly MeasurementItem[] | 'failed' | null>(null)
  const [itemsRound, setItemsRound] = useState(0)
  /** 身長・体重だけを記録できる職員（管理栄養士）：ほかの項目と聞き取りの欄を出さない（送ると 403。15.2）。 */
  const limited = useHeightWeightOnly()
  const listName = useEntryListName()
  const items = allItems === null || allItems === 'failed' ? [] : limited ? allItems.filter((i) => isHeightOrWeight(i.standardKind)) : allItems
  /** 記録できるものがあるか（身長・体重だけの職員で、その項目がなければ、押しても必ず断られるボタンを出さない）。 */
  const canSubmit = !limited || items.length > 0
  const titleRef = useRef<HTMLHeadingElement>(null)
  const [values, setValues] = useState<Record<string, string>>({})
  const [interview, setInterview] = useState('')
  const [measuredAt, setMeasuredAt] = useState(localNow)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<{ kind: 'error' | 'success' | 'warning'; text: string } | null>(null)
  /** 範囲の外で確かめを求められた項目（422 の応答。どの入力についての答えかを、送った入力の文字と一緒に持つ。lessons「画面」）。 */
  const [outOfRange, setOutOfRange] = useState<OutOfRangeAnswer[]>([])
  const requestId = useRef<string>(crypto.randomUUID())

  // ---- テンプレート（#993）。窓の答えは窓の中にだけ持つ。この面は受付と開いた回ごとに作り直すので、前の患者の答え・文は残らない ----
  const [templateOpen, setTemplateOpen] = useState(false)
  /** ［入れる前に戻す］の控え。聞き取りの文が変わる・もう一度入れる・予診を送るまで出す。 */
  const [undo, setUndo] = useState<{ readonly before: string; readonly lines: number } | null>(null)
  const [templateStatus, setTemplateStatus] = useState('')
  const interviewId = useId()
  const interviewRef = useRef<HTMLTextAreaElement>(null)

  /** 欄の終わりにフォーカスを置き、足した最後の行まで欄の中と面を送る。 */
  const revealInterview = () => {
    window.setTimeout(() => {
      const el = interviewRef.current
      if (el === null) return
      el.focus({ preventScroll: true })
      el.setSelectionRange(el.value.length, el.value.length)
      el.scrollTop = el.scrollHeight
      el.scrollIntoView?.({ block: 'nearest' })
    }, 0)
  }
  const insertTemplate = (next: string, lines: number) => {
    setTemplateOpen(false)
    setUndo({ before: interview, lines })
    setInterview(next)
    setTemplateStatus('テンプレートの文を聞き取りに足しました。まだ記録していません。')
    revealInterview()
  }
  const undoTemplate = () => {
    if (undo === null || busy) return
    setInterview(undo.before)
    setUndo(null)
    setTemplateStatus('入れる前に戻しました。')
    revealInterview()
  }

  const dirty = canRecord && (interview.trim() !== '' || Object.values(values).some((v) => v.trim() !== ''))
  // 「書きかけなし」は、記録できて欄が空になったときと、この面が消えるときにだけ知らせる。
  useEffect(() => onDirtyChange?.(dirty), [dirty, onDirtyChange])
  useEffect(() => () => onDirtyChange?.(false), [onDirtyChange])

  /** 読み直しの求め（記録した後に進める）。応答は、頼んだときの受付・患者の回にだけ当てる（reads。lessons「画面」）。 */
  const [round, setRound] = useState(0)
  /** 読みの回。患者・受付が変わった、または後の読み直しに追い越された応答は、回が違うので捨てる。 */
  const reads = useRef(0)
  const newest = useRef<Promise<readonly PreinterviewRow[] | null> | null>(null)
  /** 並びを読む。返すのは、読めた並び（読めなければ null）。追い越された読みは、後の読みの結果を返す（失敗と扱わない）。 */
  const load = useCallback(
    (withReason: WithReason): Promise<readonly PreinterviewRow[] | null> => {
      const mine = ++reads.current
      const run = (async () => {
        try {
          const r = await withReason((reason) => fetchPreinterviews(encounterId, patientId, reason))
          if (mine !== reads.current) return newest.current
          if (r.ok && r.value.patientId === patientId && r.value.encounterId === encounterId) {
            setLoaded({ kind: 'ok', rows: r.value.preinterviews })
            return r.value.preinterviews
          }
          const mismatch = !r.ok ? r.problem.status === 409 : true
          setLoaded({ kind: 'failed', message: mismatch ? `開いている患者・受付と予診が合いません。${listName}から開き直してください。` : '予診を読めませんでした。' })
        } catch (error) {
          if (mine !== reads.current) return newest.current
          setLoaded({ kind: 'failed', message: error instanceof ReasonDeclinedError ? '予診を読めませんでした。この患者を開く理由を選ぶと読めます。' : failure(error, '予診を読めませんでした') })
        }
        return null
      })()
      newest.current = run
      return run
    },
    [encounterId, patientId, failure, listName],
  )
  const editing = usePreinterviewEditing({ operations, place: 'P', accessReason, reread: load })
  /** 患者・受付が変わった・面が消えた：前に頼んだ応答を捨てる。 */
  const dropReads = useCallback(() => {
    reads.current++
    newest.current = null
  }, [])
  useEffect(() => {
    void load((read) => read(accessReason as AccessReason | null))
    return dropReads
  }, [load, dropReads, accessReason, round, reloadToken])

  useEffect(() => {
    if (!canRecord) return
    void fetchMeasurementItems()
      .then((r) => setItems(r.ok ? r.value : 'failed'))
      .catch(() => setItems('failed'))
  }, [canRecord, itemsRound])

  const changeValue = (itemId: string, text: string) => {
    setValues((v) => ({ ...v, [itemId]: text }))
    // 測定値が変わったら、前の 422 の答えはすべて出さない（確かめのボタンも消える）。改めて［予診を記録する］で送り、範囲の外の値をサーバーに示させる
    // （#593 のコードのレビュー必須3。答えの残った項目があるままだと、示していない値まで「確かめた」で送りうる）。
    setOutOfRange([])
    requestId.current = crypto.randomUUID()
  }

  /** 応答が届かない・分からない断り：記録されていることがあるので、「できませんでした」と言い切らず、並びを読み直して確かめてもらう（HZ-104。15.6）。 */
  const unclear = () => {
    setMessage({ kind: 'warning', text: '予診を記録できたか、確かめられませんでした。上の並びに、今の予診があるかを確かめてください。なければ、もう一度［予診を記録する］を押してください。' })
    setRound((n) => n + 1)
  }
  const save = async (confirm: boolean) => {
    const filled = items.filter((i) => (values[i.itemId] ?? '').trim() !== '')
    const bad = filled.find((i) => !/^\d{1,6}(\.\d{1,2})?$/.test((values[i.itemId] ?? '').trim()))
    if (bad !== undefined) {
      setMessage({ kind: 'error', text: `${bad.name}の値が正しくありません（0以上の数字。小数は${bad.decimalPlaces}桁まで）。` })
      return
    }
    // 欄の値は日本時間として読む（欄に出した時刻と同じ時間帯。端末の時間帯で読まない）。
    const tokyoAt = fromClinicInputValue(measuredAt)
    const at = new Date(tokyoAt ?? '')
    if (tokyoAt === null || Number.isNaN(at.getTime())) {
      setMessage({ kind: 'error', text: '測った日時が正しくありません。' })
      return
    }
    setBusy(true)
    setMessage(null)
    // 送った後は戻せないようにする。応答が届かなくても記録されていることがあり、画面の文だけを消すと「消した」と思い込む（HZ-104 の型）。
    setUndo(null)
    setTemplateStatus('')
    try {
      const r = await recordPreinterview(encounterId, {
        requestId: requestId.current,
        patientId,
        measuredAt: at.toISOString(),
        interview: interview.trim() === '' ? null : interview,
        measurements: measurementInputs(filled, values, confirm ? outOfRange : [], confirm),
      })
      if (r.ok) {
        setValues({})
        setInterview('')
        setOutOfRange([])
        setMeasuredAt(localNow())
        requestId.current = crypto.randomUUID()
        setMessage({ kind: 'success', text: `予診を記録しました。受付の状態：${statusLabels[r.value.encounterStatus]}` })
        setRound((n) => n + 1)
        onRecorded?.()
        return
      }
      if (r.problem.status === 422 && r.problem.type === 'out-of-range-unconfirmed') {
        setOutOfRange(outOfRangeItems(r.problem.body).map((o) => ({ ...o, input: (values[o.itemId] ?? '').trim() })))
        setMessage({ kind: 'warning', text: '入力の確かめ：範囲の外の値があります。値を確かめてから保存してください。' })
        return
      }
      const known: Record<string, string> = {
        'preinterview-empty': limited ? '身長か体重を入れてください。' : '測定値か聞き取りを入れてください。',
        'measurement-value-invalid': '測定値が正しくありません（0以上、決まった小数の桁まで）。',
        'measurement-unit-mismatch': '測定の項目の単位が変わっています。画面を開き直してください。',
        'measurement-item-unknown': '使っていない測定の項目があります。画面を開き直してください。',
        'measured-at-in-future': '測った日時が今より先です。',
        'measured-at-outside-service-date': '測った日時が受付の日と違います。',
        'preinterview-context-mismatch': `開いている患者・受付と違います。${listName}から開き直してください。`,
        'encounter-cancelled': '取り消された受付です。',
      }
      // 欄の誤りの 400 は、記録していない（6.2 の判定の順）。欄を直せるように、その文を出す
      const text = known[r.problem.type] ?? r.problem.errors.interview ?? r.problem.errors.measuredAt ?? r.problem.errors.measurements
      if (text === undefined) unclear()
      else setMessage({ kind: 'error', text })
    } catch (error) {
      if (error instanceof ForbiddenError || error instanceof UnauthorizedError) setMessage({ kind: 'error', text: failure(error, '予診を記録できませんでした') })
      else unclear()
    } finally {
      setBusy(false)
    }
  }

  return (
    <section aria-label="予診" className="preinterview-panel">
      <h2>予診</h2>
      {loaded.kind === 'loading' && <p role="status">予診を読み込んでいます…</p>}
      {loaded.kind === 'failed' && loaded.message !== '' && <Notice kind="error">{loaded.message}</Notice>}
      {operations !== undefined && editing.notice}
      {loaded.kind === 'ok' && loaded.rows.length > 0 && loaded.rows.every((row) => row.voiding !== null) && (
        // 取消しても受付は「予診済み」のままなので、有効な予診がないことを出し続ける（15.5、HZ-133）。身長・体重だけの職員には、ほかの予診の有無を言い切らない
        <Notice kind="warning">
          {loaded.rows.some((row) => row.withheld) ? '身長・体重の有効な記録はありません' : 'この受付に、有効な予診はありません'}（取消 {loaded.rows.length}件）。
        </Notice>
      )}
      {loaded.kind === 'ok' &&
        (loaded.rows.length === 0 ? (
          <p>{limited ? 'この受付に、身長・体重の記録はまだありません。' : 'この受付の予診はまだありません。'}</p>
        ) : (
          <ol className="history-list" aria-label="この受付の予診（測った日時の順）">
            {loaded.rows.map((row) => (
              // 版が替わっても同じ札のままにする（押したボタンのフォーカスを失わない）
              <li key={row.preinterviewId}>
                <PreinterviewView row={row} heading={<>予診（測った日時 <At>{formatDateTime(row.measuredAt)}</At>）</>} measuredInHeading quotable={quotable} actions={editing.actionsOf(row, patientId, encounterId)} />
              </li>
            ))}
          </ol>
        ))}
      {canRecord && allItems !== null && (
        <form
          aria-label="予診を記録する"
          className={styles.form}
          onSubmit={(e) => {
            e.preventDefault()
            void save(false)
          }}
        >
          {/* 札のすぐ下に続く空の欄を、訂正の欄と思わせない（15.3） */}
          <h3 className={styles.title} ref={titleRef} tabIndex={-1}>
            予診を記録する
          </h3>
          {allItems === 'failed' ? (
            <Notice kind="error">
              測定の項目を読み込めませんでした。{' '}
              <ZeroLook>
                <Button
                  onClick={() => {
                    titleRef.current?.focus() // 読めるとこのボタンは消える（UI-7-6）
                    setItemsRound((n) => n + 1)
                  }}
                >
                  もう一度読み込む
                </Button>
              </ZeroLook>
            </Notice>
          ) : (
            items.length === 0 && (
              <p className="field-hint">
                {limited ? '身長・体重の項目が設定されていません。管理者に設定を頼んでください。' : '測定の項目が設定されていません。管理者に設定を頼んでください（聞き取りだけを記録できます）。'}
              </p>
            )
          )}
          <div className="preinterview-fields">
            {items.map((i) => {
              const answer = outOfRange.find((o) => o.itemId === i.itemId)
              return (
                <label key={i.itemId} className="preinterview-field">
                  <span>{i.name}</span>
                  <input
                    inputMode="decimal"
                    value={values[i.itemId] ?? ''}
                    onChange={(e) => changeValue(i.itemId, e.target.value)}
                    aria-describedby={answer !== undefined ? `oor-${i.itemId}` : undefined}
                  />
                  <span className="unit">{unitLabels[i.unit]}</span>
                  {answer !== undefined && (
                    <span id={`oor-${i.itemId}`} className="field-hint">
                      入力の確かめ：範囲（{answer.rangeLow}〜{answer.rangeHigh}）の外です。値を確かめてください
                    </span>
                  )}
                </label>
              )
            })}
          </div>
          {limited ? (
            <p className="field-hint">身長・体重のほかの値と聞き取りは、この画面では扱いません。</p>
          ) : (
            <div className={styles.interview}>
              <div className={styles.head}>
                <label htmlFor={interviewId}>聞き取り</label>
                {undo !== null && <span className={styles.added}>＋{undo.lines}行</span>}
                {template !== undefined && (
                  <ZeroLook>
                    <span className={styles.actions}>
                      {undo !== null && (
                        <Button variant="quiet" disabled={busy} onClick={undoTemplate}>
                          入れる前に戻す
                        </Button>
                      )}
                      <Button variant="quiet" disabled={busy} onClick={() => setTemplateOpen(true)}>
                        テンプレート
                      </Button>
                    </span>
                  </ZeroLook>
                )}
              </div>
              <p role="status" className="visually-hidden">
                {templateStatus}
              </p>
              <textarea
                id={interviewId}
                ref={interviewRef}
                value={interview}
                maxLength={interviewMaxLength}
                rows={3}
                onChange={(e) => {
                  setInterview(e.target.value)
                  setUndo(null)
                }}
              />
            </div>
          )}
          {canSubmit && (
            <label>
              測った日時
              <input type="datetime-local" value={measuredAt} onChange={(e) => setMeasuredAt(e.target.value)} />
            </label>
          )}
          {message !== null && <Notice kind={message.kind === 'success' ? 'info' : message.kind === 'warning' ? 'warning' : 'error'}>{message.text}</Notice>}
          {canSubmit && (
            <div className="form-actions">
              <button type="submit" disabled={busy}>
                予診を記録する
              </button>
              {outOfRange.length > 0 && (
                <button type="button" disabled={busy} onClick={() => void save(true)}>
                  値を確かめたので保存する
                </button>
              )}
            </div>
          )}
        </form>
      )}
      {editing.dialog}
      {/* 窓は予診の <form> の外に置く。中に置くと、窓の欄の Enter で予診が送られうる（UI-7-5）。 */}
      {templateOpen && template !== undefined && (
        <TemplateDialog
          target="preinterview_interview"
          patient={template.patient}
          destination={<span>{template.destination}</span>}
          current={interview}
          onCancel={() => setTemplateOpen(false)}
          onInsert={insertTemplate}
        />
      )}
    </section>
  )
}
