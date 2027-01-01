// 予診の面（docs/specs/preinterview.md、#531）。受付の予診を読み、記録できる職員には入力の欄を出す。
// 診察画面（画面X）では読むだけ、看護師の予診の画面では入力もする。
// 訂正・取消・版の窓は usePreinterviewEditing（15.2〜15.7）。操作に要る値（operations）を渡した画面だけで出す。
// 決まり（15節の「必ず入れること」）：単位は欄の横に文字で出して選ばせない／範囲の外は「入力の確かめ」で「異常」「高値」と書かず、保存した後に印を付けない／
// 測った日時と記録した日時を見分けられるように出す／管理栄養士には身長・体重だけを出し「ない」と読ませない。
// 聞き取りの欄はテンプレートを呼び出せる（#993。record-templates.md 14.9節とチケットの画面の設計）。
// 記録は、帯のボタンを押したときだけ。欄の Enter では記録しない（予診は下書きがなく、保存がそのまま記録になる。UI-7-5、#1362）。
// 送信・断り・知らせは useRecordFlow（15.6・15.14）。帯と知らせの置き場は、この面を置く画面が frame で決める（画面P は、本体の下に留める）。
import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState, type MouseEvent, type ReactNode, type RefObject } from 'react'
import type { AccessReason, PatientDetail } from '../patients/api'
import { useFailureText } from '../patients/env'
import { focusIsLost } from '../shell/leaving'
import { ReasonDeclinedError, type WithReason } from '../prescriptions/slipFlow'
import type { PatientId } from '../patients/patientId'
import { Button, DateTimeField, formatDate, formatDateTime, fromClinicInputValue, Notice, parseDateInput, parseTimeInput, PatientNumber, toClinicInputValue, ZeroLook } from '../ui'
import {
  fetchMeasurementItems,
  fetchPreinterviews,
  measurementInputs,
  unitLabels,
  type MeasurementItem,
  type OutOfRangeAnswer,
  type PreinterviewRow,
} from './preinterview'
import { isHeightOrWeight } from './preinterviewEdit'
import { shownWithoutScroll } from './shownWithoutScroll'
import styles from './PreinterviewPanel.module.css'
import { At, PreinterviewView } from './PreinterviewView'
import { useEntryListName, useHeightWeightOnly } from './preinterviewEntry'
import { useRecordFlow, type FieldKey } from './preinterviewRecordFlow'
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
  /** 送った予診が記録されたか、分かっていないか。離れるときの確かめの文を替えるのに使う（離れると、同じ内容として送り直せない。HZ-104）。 */
  readonly onUnclearChange?: (unclear: boolean) => void
  /** 札の［訂正する］［取消にする］［古い版を見る］に要る値（15.2）。渡さなければ、札は読むだけ。 */
  readonly operations?: PreinterviewOperations
  /** 面（panel）と、記録の操作の帯（bar。知らせとボタン）の置き方。渡さなければ、面の後ろに帯を続ける。 */
  readonly frame?: (parts: { readonly panel: ReactNode; readonly bar: ReactNode }) => ReactNode
  /** 開いた直後のフォーカス（UI-7-4）。heading：画面の見出し。ready：見出しと欄の間に、後から届いて欄を押し下げるものがもうない。 */
  readonly opening?: { readonly heading: RefObject<HTMLElement | null>; readonly ready: boolean }
}

type Loaded = { kind: 'loading' } | { kind: 'failed'; message: string } | { kind: 'ok'; rows: readonly PreinterviewRow[] }

/** 「測った日」「時刻」の欄の初めの値（今の日本時間。端末の時間帯で出さない。UW-4-2、#664）。 */
function localNow(): { readonly date: string; readonly time: string } {
  const [date = '', time = ''] = (toClinicInputValue(new Date()) ?? '').split('T')
  return { date: formatDate(date), time }
}

/**
 * 診察画面の参照の面での並び（#821。HZ-131・HZ-133）：①測定値のある有効な予診 ②聞き取りだけの有効な予診 ③取消した予診。
 * 今の血圧を、長い聞き取りや取消した札の下に隠さない。組の中は測った日時の新しい順、同じなら記録した日時の新しい順。予診の画面（P）の並びは変えない。
 */
function forReference(rows: readonly PreinterviewRow[]): readonly PreinterviewRow[] {
  const group = (row: PreinterviewRow) => (row.voiding !== null ? 2 : row.measurements.length > 0 ? 0 : 1)
  return [...rows].sort((a, b) => group(a) - group(b) || Date.parse(b.measuredAt) - Date.parse(a.measuredAt) || Date.parse(b.recordedAt) - Date.parse(a.recordedAt))
}

/** 受付の予診の面。 */
export function PreinterviewPanel({ encounterId, patientId, accessReason, canRecord, quotable = false, reloadToken = 0, onRecorded, template, onDirtyChange, onUnclearChange, operations, frame, opening }: Props) {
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
  /** 「測った日」「時刻」の欄に打った文字のまま。読むのは送るとき（#777）。 */
  const [measuredAt, setMeasuredAt] = useState(localNow)
  /** 読めない日付・時刻があるまま送ろうとした回数。進むと、欄の下に誤りが出て、違う欄へ移る。 */
  const [measuredTries, setMeasuredTries] = useState(0)
  /** 範囲の外で確かめを求められた項目（422 の応答。どの入力についての答えかを、送った入力の文字と一緒に持つ。lessons「画面」）。 */
  const [outOfRange, setOutOfRange] = useState<OutOfRangeAnswer[]>([])
  /** 欄の要素（誤りのとき・開いた直後にフォーカスを移す）。 */
  const inputs = useRef(new Map<FieldKey, HTMLElement>())
  const inputRef = (key: FieldKey) => (el: HTMLElement | null) => {
    if (el === null) inputs.current.delete(key)
    else inputs.current.set(key, el)
  }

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
  /**
   * 診察画面の並びの中で、フォーカスのある札（#821、UI-7-9）。読み直して別の画面での取消が当たると、札の中のボタン（［O欄に引用］・［古い版を見る］）が作り直されて消える。
   * body に落とさず、同じ札の中（［取消した内容を開く］など）に残す。
   */
  const heldCard = useRef<string | null>(null)
  const listRef = useRef<HTMLOListElement>(null)
  useLayoutEffect(() => {
    const id = heldCard.current
    heldCard.current = null
    if (id === null || !focusIsLost()) return
    const card = [...(listRef.current?.querySelectorAll<HTMLElement>('[data-preinterview-id]') ?? [])].find((c) => c.dataset.preinterviewId === id)
    card?.querySelector<HTMLElement>('button:not(:disabled)')?.focus({ preventScroll: true })
  }, [loaded])
  /** 読みの回。応答は、頼んだときの受付・患者の回にだけ当てる。患者・受付が変わった、または後の読み直しに追い越された応答は、回が違うので捨てる（lessons「画面」）。 */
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
            const active = document.activeElement
            heldCard.current = listRef.current?.contains(active) === true ? (active?.closest<HTMLElement>('[data-preinterview-id]')?.dataset.preinterviewId ?? null) : null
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
  }, [load, dropReads, accessReason, reloadToken])

  useEffect(() => {
    if (!canRecord) return
    void fetchMeasurementItems()
      .then((r) => setItems(r.ok ? r.value : 'failed'))
      .catch(() => setItems('failed'))
  }, [canRecord, itemsRound])

  // ---- 記録（帯のボタン。#1362） ----
  const flow = useRecordFlow({
    encounterId,
    reread: (asking) => load(asking ? editing.withReason : (read) => read(accessReason as AccessReason | null)),
    onSaved: () => {
      setValues({})
      setInterview('')
      setOutOfRange([])
      setMeasuredAt(localNow())
      onRecorded?.()
    },
    onOutOfRange: setOutOfRange,
  })
  const { phase, message, invalid } = flow
  /** 送っている間と、結果が分からない間は、欄を読むだけにする（待つ間の字が後から消える・直して送って2件になるのを防ぐ。HZ-104・HZ-110）。 */
  const locked = phase !== 'edit'
  const sending = phase === 'sending' || phase === 'resending'
  const unclear = phase === 'unknown' || phase === 'resending'

  /** 測定値か聞き取りに、記録していない入力がある（測った日時だけを変えたときは含めない）。 */
  const typed = interview.trim() !== '' || Object.values(values).some((v) => v.trim() !== '')
  const dirty = canRecord && (unclear || typed)
  // 「書きかけなし」は、記録できて欄が空になったときと、この面が消えるときにだけ知らせる。
  useEffect(() => onDirtyChange?.(dirty), [dirty, onDirtyChange])
  useEffect(() => () => onDirtyChange?.(false), [onDirtyChange])
  useEffect(() => onUnclearChange?.(unclear), [unclear, onUnclearChange])
  useEffect(() => () => onUnclearChange?.(false), [onUnclearChange])

  const changeValue = (itemId: string, text: string) => {
    setValues((v) => ({ ...v, [itemId]: text }))
    // 測定値が変わったら、前の 422 の答えはすべて出さない（確かめのボタンも消える）。改めて［予診を記録する］で送り、範囲の外の値をサーバーに示させる
    // （#593 のコードのレビュー必須3。答えの残った項目があるままだと、示していない値まで「確かめた」で送りうる）。
    setOutOfRange([])
    flow.edited(`item:${itemId}`)
  }

  const insertTemplate = (next: string, lines: number) => {
    setTemplateOpen(false)
    setUndo({ before: interview, lines })
    flow.edited('interview')
    setInterview(next)
    setTemplateStatus('テンプレートの文を聞き取りに足しました。まだ記録していません。')
    revealInterview()
  }
  const undoTemplate = () => {
    if (undo === null || locked) return
    flow.edited('interview')
    setInterview(undo.before)
    setUndo(null)
    setTemplateStatus('入れる前に戻しました。')
    revealInterview()
  }

  const save = (confirm: boolean) => {
    // 読めない日付・時刻は送らない。画面の最初の欄なので、測定値より先に見る（UI-6-5）。誤りの文は欄の下に出し、前の知らせ（「記録しました」など）は消す。
    const date = parseDateInput(measuredAt.date)
    const time = parseTimeInput(measuredAt.time)
    if (date === null || time === null) {
      flow.dismiss()
      setMeasuredTries((n) => n + 1)
      return
    }
    const filled = items.filter((i) => (values[i.itemId] ?? '').trim() !== '')
    const bad = filled.find((i) => !/^\d{1,6}(\.\d{1,2})?$/.test((values[i.itemId] ?? '').trim()))
    if (bad !== undefined) {
      flow.reject(`${bad.name}の値が正しくありません（0以上の数字。小数は${bad.decimalPlaces}桁まで）。`, `item:${bad.itemId}`)
      return
    }
    // 欄の値は日本時間として読む（欄に出した時刻と同じ時間帯。端末の時間帯で読まない）。
    const at = new Date(fromClinicInputValue(`${date}T${time}`) ?? '')
    // 送った後は戻せないようにする。応答が届かなくても記録されていることがあり、画面の文だけを消すと「消した」と思い込む（HZ-104 の型）。
    setUndo(null)
    setTemplateStatus('')
    flow.submit({
      // requestId は押すたびに新しく作る。前の番号で送るのは［もう一度送って確かめる］だけ（15.6）
      body: {
        requestId: crypto.randomUUID(),
        patientId,
        measuredAt: at.toISOString(),
        interview: interview.trim() === '' ? null : interview,
        measurements: measurementInputs(filled, values, confirm ? outOfRange : [], confirm),
      },
      values,
    })
  }

  // ---- フォーカス（UI-7-4・UI-7-6・UI-7-9） ----
  const slot = useRef<HTMLDivElement>(null)
  /** 押したボタン。答えが届いたとき、フォーカスがここ（か、ボタンが消えて body）に残っているときだけ移す。 */
  const pressed = useRef<Element | null>(null)
  const press = (act: () => void) => (e: MouseEvent<HTMLButtonElement>) => {
    if (!flow.takes(e.detail)) return
    pressed.current = e.currentTarget
    act()
  }
  const firstField: FieldKey = items.length > 0 ? `item:${items[0]!.itemId}` : 'interview'
  const messageRound = message?.n
  useLayoutEffect(() => {
    if (message === null) return
    const key = message.field === 'first' ? firstField : message.field
    const now = document.activeElement
    if (now !== null && now !== document.body && now !== pressed.current) return // 待つ間にほかへ移っていたら、奪わない
    const target = key === null ? null : (inputs.current.get(key) ?? null)
    if (target === null) slot.current?.focus({ preventScroll: true })
    else {
      target.focus()
      target.closest('label')?.scrollIntoView?.({ block: 'nearest' }) // 欄の下に出る範囲の数字まで見せる（帯に隠れると、何と比べて確かめるのかが分からない）
    }
    // 知らせの回が進んだときだけ（同じ知らせの書き足しや、欄の描き直しでは動かさない）
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [messageRound])

  const heading = opening?.heading
  useEffect(() => {
    heading?.current?.focus({ preventScroll: true })
  }, [heading])
  /** 読み終えたら1回だけ、最初の測定の欄へ移す。面を送らないと見えないなら、見出しに残す（送ると「本日の検査」や既にある予診が隠れる。REQ-410 の5）。 */
  const opened = useRef(false)
  const read = opening?.ready === true && loaded.kind !== 'loading' && allItems !== null
  useLayoutEffect(() => {
    if (!read || opened.current) return
    opened.current = true
    const now = document.activeElement
    if (now !== null && now !== document.body && now !== heading?.current) return
    const first = inputs.current.get(firstField)
    if (firstField !== 'interview' && first !== undefined && shownWithoutScroll(first)) first.focus({ preventScroll: true })
  }, [read, heading, firstField])

  const panel = (
    <section aria-label="予診" className="preinterview-panel">
      {/* 予診の画面（frame を渡す）では、画面の名前が「予診」なので面の見出しを繰り返さない（visual-design.md の VD-6-3。#1601）。診察画面の参照の面では出す */}
      {frame === undefined && <h2>予診</h2>}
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
          <ol ref={quotable ? listRef : undefined} className={styles.list} aria-label={quotable ? 'この受付の予診（測定値のあるものが先、取消は最後）' : 'この受付の予診（測った日時の順）'}>
            {(quotable ? forReference(loaded.rows) : loaded.rows).map((row) => (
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
          onSubmit={(e) => e.preventDefault()} // 欄の Enter で起きる送信からは記録しない（送信のボタンを置かなくても、欄が1つなら起きる。UI-7-5）
        >
          <div className={styles.titleRow}>
            {/* 札のすぐ下に続く空の欄を、訂正の欄と思わせない（15.3） */}
            <h3 className={styles.title} ref={titleRef} tabIndex={-1}>
              予診を記録する
            </h3>
            {/* 既定の値がそのまま記録されるので、測定値と一緒に見える所に置く（#1362） */}
            {canSubmit && (
              <DateTimeField
                submitted={measuredTries}
                dateRef={inputRef('measuredAt')}
                dateLabel="測った日"
                timeLabel="時刻"
                date={measuredAt.date}
                time={measuredAt.time}
                readOnly={locked}
                invalid={invalid === 'measuredAt'}
                onDateChange={(date) => {
                  setMeasuredAt((m) => ({ ...m, date }))
                  flow.edited('measuredAt')
                }}
                onTimeChange={(time) => {
                  setMeasuredAt((m) => ({ ...m, time }))
                  flow.edited('measuredAt')
                }}
              />
            )}
          </div>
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
              <p className={styles.hint}>
                {limited ? '身長・体重の項目が設定されていません。管理者に設定を頼んでください。' : '測定の項目が設定されていません。管理者に設定を頼んでください（聞き取りだけを記録できます）。'}
              </p>
            )
          )}
          <div className={styles.fields}>
            {items.map((i) => {
              const answer = outOfRange.find((o) => o.itemId === i.itemId)
              return (
                <label key={i.itemId} className={`${styles.field} preinterview-field`}>
                  <span>{i.name}</span>
                  <input
                    ref={inputRef(`item:${i.itemId}`)}
                    inputMode="decimal"
                    value={values[i.itemId] ?? ''}
                    readOnly={locked}
                    aria-invalid={invalid === `item:${i.itemId}` || undefined}
                    onChange={(e) => changeValue(i.itemId, e.target.value)}
                    aria-describedby={answer !== undefined ? `oor-${i.itemId}` : undefined}
                  />
                  <span className="unit">{unitLabels[i.unit]}</span>
                  {answer !== undefined && (
                    <span id={`oor-${i.itemId}`} className={styles.hint}>
                      入力の確かめ：範囲（{answer.rangeLow}〜{answer.rangeHigh}）の外です。値を確かめてください
                    </span>
                  )}
                </label>
              )
            })}
          </div>
          {limited ? (
            <p className={styles.hint}>身長・体重のほかの値と聞き取りは、この画面では扱いません。</p>
          ) : (
            <div className={styles.interview}>
              <div className={styles.head}>
                <label htmlFor={interviewId}>聞き取り</label>
                {undo !== null && <span className={styles.added}>＋{undo.lines}行</span>}
                {template !== undefined && (
                  <ZeroLook>
                    <span className={styles.actions}>
                      {undo !== null && (
                        <Button variant="quiet" disabled={locked} onClick={undoTemplate}>
                          入れる前に戻す
                        </Button>
                      )}
                      <Button variant="quiet" disabled={locked} onClick={() => setTemplateOpen(true)}>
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
                ref={(el) => {
                  interviewRef.current = el
                  inputRef('interview')(el)
                }}
                value={interview}
                readOnly={locked}
                aria-invalid={invalid === 'interview' || undefined}
                maxLength={interviewMaxLength}
                rows={3}
                onChange={(e) => {
                  setInterview(e.target.value)
                  setUndo(null)
                  flow.edited('interview')
                }}
              />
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

  const bar = canRecord && allItems !== null && canSubmit && (
    <ZeroLook>
      <div role="group" aria-label="予診の記録の操作" className={styles.bar}>
        <div ref={slot} tabIndex={-1} className={styles.slot}>
          {message !== null && (
            <Notice kind={message.kind}>
              {message.text}
              {message.unread && (
                <>
                  {!message.text.endsWith('。') && '。'}
                  今の並びを読み込めませんでした。
                  <Button
                    variant="quiet"
                    className={styles.retry}
                    onClick={() => {
                      slot.current?.focus({ preventScroll: true }) // 読めるとこのボタンは消える（UI-7-6）
                      flow.readAgain()
                    }}
                  >
                    もう一度読み込む
                  </Button>
                </>
              )}
              {/* 記録できた知らせは次に送るまで残るので、続けて入れた値まで記録できたと読ませない（下書きがなく、離れると失われる。UI-4-7・HZ-110） */}
              {message.aboutSaved && typed && (
                <>
                  {'　'}
                  <strong>今入れている内容は、まだ記録していません。</strong>
                </>
              )}
            </Notice>
          )}
        </div>
        <div className={styles.barRow}>
          {/* 見出しは面と一緒に送られて隠れるので、押すボタンのそばにも対象を出す（UI-3-7） */}
          {operations !== undefined && (
            <p className={styles.target}>
              対象：患者ID <PatientNumber value={operations.patient.patientNumber} />　{operations.patient.name}
            </p>
          )}
          <span className={styles.barActions}>
            {outOfRange.length > 0 && !unclear && (
              <Button aria-disabled={sending || undefined} onClick={press(() => save(true))}>
                値を確かめたので保存する
              </Button>
            )}
            {/* 右の端に固定する。確かめのボタンが出ても動かさない（2度押しの2回目を、確かめの保存に当てない。HZ-132） */}
            <Button variant="primary" aria-disabled={sending || undefined} onClick={press(() => (phase === 'unknown' ? flow.resend() : save(false)))}>
              {sending ? '予診を記録しています…' : unclear ? 'もう一度送って確かめる' : '予診を記録する'}
            </Button>
          </span>
        </div>
      </div>
    </ZeroLook>
  )
  return frame === undefined ? (
    <>
      {panel}
      {bar}
    </>
  ) : (
    frame({ panel, bar })
  )
}
