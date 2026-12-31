// 日付と時刻を入れる欄（visual-design.md の VD-5-9・VD-5-16、ui-writing.md の UW-4-7、#777）。
// ブラウザの日付・時刻の部品は端末の表示言語で「mm/dd/yyyy」「AM/PM」に変わるので使わず、文字の欄で YYYY/MM/DD・24時間制の HH:MM を受ける。
// 守ること：
// - 値は打った文字のまま呼ぶ側が持つ。比べる・送るときは、呼ぶ側が parseDateInput・parseTimeInput で読む。打っている間は文字を動かさない。
// - 形を直す（2026/1/5 → 2026/01/05）のは、欄を離れたとき。値は推し量らない。
// - 誤りを出すのは、欄を離れたときと、送ろうとしたとき（呼ぶ側が submitted を1つ進める）。出す場所は初めから空けておき、出ても消えても、下や横の押せるものを動かさない。
import { useId, useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from 'react'
import styles from './DateField.module.css'
import { formatDate, parseDateInput, parseTimeInput } from './format'
import { TextField } from './TextField'

const dateExample = '2026/12/15'
const timeExample = '09:55'

const dateShape = (name: string) => `${name}は ${dateExample} の形で入れてください。`
const timeShape = (name: string) => `${name}は 24時間制の ${timeExample} の形で入れてください。`
// 両方のときは「24時間制の」を省く。長いラベル（連絡した日・説明した日）でも1行に収め、下の押せるものを動かさない（VD-5-16、#777）
const bothShape = (date: string, time: string) => `${date}は ${dateExample}、${time}は ${timeExample} の形で入れてください。`

/** 欄を離れたときの直し。読めれば決まった形、読めなければ打ったまま。 */
const tidyDate = (text: string) => {
  const iso = parseDateInput(text)
  return iso === null ? text : formatDate(iso)
}
const tidyTime = (text: string) => parseTimeInput(text) ?? text

/** 値を推し量らないので、違うのは「読めない」か「要るのに空」だけ。 */
const wrongText = (text: string, parse: (t: string) => string | null, required: boolean) => (text.trim() === '' ? required : parse(text) === null)

/** 欄の下の1行。誤りがなければ例、あれば誤りの文。高さと幅は、誤りの文の分を初めから空けておく（VD-5-16。CSS の .line）。 */
function Line({ id, hint, error }: { id: string; hint: string; error: string | null }) {
  return (
    <span className={styles.line}>
      <span id={id} className={error === null ? undefined : styles.error}>
        {error ?? hint}
      </span>
    </span>
  )
}

type CommonProps = {
  /** 空を誤りにする（絞り込みのように、空が「条件なし」の欄は false）。 */
  readonly required?: boolean
  readonly readOnly?: boolean
  /**
   * 送ろうとした回数。呼ぶ側は、読めない欄があるのに送ろうとされたら送らずに1つ進める（parseDateInput・parseTimeInput で確かめる）。
   * 進むと誤りを欄の下に出し、同じ書式（form）の最初の違う欄へフォーカスを移す（UI-6-5）。
   */
  readonly submitted?: number
}

/** 送ろうとした回が進んだら、同じ書式の最初の違う欄へ移る。欄が出たときの回では動かさない。 */
function useFocusWrong(submitted: number, own: RefObject<HTMLElement | null>) {
  const mounted = useRef(submitted)
  useLayoutEffect(() => {
    if (submitted === mounted.current) return
    const scope = own.current?.closest('form') ?? own.current
    scope?.querySelector<HTMLElement>('input[aria-invalid="true"]')?.focus()
  }, [submitted, own])
}

type DateFieldProps = CommonProps & {
  readonly label: string
  readonly value: string
  readonly onChange: (value: string) => void
  /** 欄の要素（サーバーの断りなどで、フォーカスを移す）。 */
  readonly inputRef?: (element: HTMLInputElement | null) => void
}

/** 日付の欄1つ。 */
export function DateField({ label, value, onChange, required = false, readOnly, submitted = 0, inputRef }: DateFieldProps) {
  const lineId = useId()
  const root = useRef<HTMLDivElement>(null)
  const [checked, setChecked] = useState(false)
  const [seen, setSeen] = useState(submitted)
  if (seen !== submitted) {
    setSeen(submitted)
    setChecked(true)
  }
  const error = checked && wrongText(value, parseDateInput, required) ? dateShape(label) : null
  useFocusWrong(submitted, root)
  return (
    <div ref={root} className={styles.single}>
      <TextField
        ref={inputRef}
        label={label}
        type="text"
        numeric
        autoComplete="off"
        className={styles.date}
        value={value}
        readOnly={readOnly}
        invalid={error !== null}
        describedBy={lineId}
        onChange={(e) => {
          setChecked(false)
          onChange(e.target.value)
        }}
        onBlur={() => {
          if (readOnly === true) return
          setChecked(true)
          const next = tidyDate(value)
          if (next !== value) onChange(next)
        }}
      />
      <Line id={lineId} hint={`例：${dateExample}`} error={error} />
    </div>
  )
}

type DateTimeFieldProps = CommonProps & {
  readonly dateLabel: string
  readonly timeLabel: string
  readonly date: string
  readonly time: string
  readonly onDateChange: (value: string) => void
  readonly onTimeChange: (value: string) => void
  /** 組の外で分かった誤り（サーバーの断りなど。文は呼ぶ側が出す）。2つの欄を誤りの形にする。 */
  readonly invalid?: boolean
  /** ラベルを欄の上に置く（ほかの欄のラベルが上にある書式の中。ふだんは左）。 */
  readonly labelsAbove?: boolean
  /** 2つの欄を使えなくする（確定の確かめの間など。読むだけと違い、フォーカスも外れる）。 */
  readonly disabled?: boolean
  /** 日付の欄の要素（組の外で分かった誤りのときに、フォーカスを移す）。 */
  readonly dateRef?: (element: HTMLInputElement | null) => void
  /** 2つの欄の右に並べる欄（狭い書式で段を増やさない。下の1行は組の幅のまま）。 */
  readonly beside?: ReactNode
}

/** 日付と時刻の欄を横に並べた1組。誤りの文は2つの欄の下に1つだけ出し、枠を誤りの形にするのは違う欄だけ。 */
export function DateTimeField({ dateLabel, timeLabel, date, time, onDateChange, onTimeChange, required = true, readOnly, disabled, invalid = false, dateRef, submitted = 0, labelsAbove = false, beside }: DateTimeFieldProps) {
  const lineId = useId()
  const dateHintId = `${lineId}-date`
  const timeHintId = `${lineId}-time`
  const root = useRef<HTMLDivElement>(null)
  const [checked, setChecked] = useState({ date: false, time: false })
  const [seen, setSeen] = useState(submitted)
  if (seen !== submitted) {
    setSeen(submitted)
    setChecked({ date: true, time: true })
  }
  const showDate = checked.date && wrongText(date, parseDateInput, required)
  const showTime = checked.time && wrongText(time, parseTimeInput, required)
  const error = showDate && showTime ? bothShape(dateLabel, timeLabel) : showDate ? dateShape(dateLabel) : showTime ? timeShape(timeLabel) : null
  useFocusWrong(submitted, root)
  return (
    <div ref={root} className={beside === undefined ? styles.pair : `${styles.pair} ${styles.withBeside}`}>
      <TextField
        ref={dateRef}
        label={dateLabel}
        labelBeside={!labelsAbove}
        type="text"
        numeric
        autoComplete="off"
        className={styles.date}
        value={date}
        readOnly={readOnly}
        disabled={disabled}
        invalid={showDate || invalid}
        describedBy={error === null ? dateHintId : lineId}
        onChange={(e) => {
          setChecked((c) => ({ ...c, date: false }))
          onDateChange(e.target.value)
        }}
        onBlur={() => {
          if (readOnly === true) return
          setChecked((c) => ({ ...c, date: true }))
          const next = tidyDate(date)
          if (next !== date) onDateChange(next)
        }}
      />
      <TextField
        label={timeLabel}
        labelBeside={!labelsAbove}
        type="text"
        numeric
        autoComplete="off"
        className={styles.time}
        value={time}
        readOnly={readOnly}
        disabled={disabled}
        invalid={showTime || invalid}
        describedBy={error === null ? timeHintId : lineId}
        onChange={(e) => {
          setChecked((c) => ({ ...c, time: false }))
          onTimeChange(e.target.value)
        }}
        onBlur={() => {
          if (readOnly === true) return
          setChecked((c) => ({ ...c, time: true }))
          const next = tidyTime(time)
          if (next !== time) onTimeChange(next)
        }}
      />
      {beside !== undefined && <div className={styles.beside}>{beside}</div>}
      {/* ふだんは欄ごとの例、誤りのときは2欄の幅にまたがる1つの文。どちらも同じ場所に重ねる。
          例は誤りの間も見えない形で残し、時刻の列の幅を変えない（右に並べた欄が横へ動かない。VD-5-16） */}
      <span className={styles.pairLine}>
        <span id={dateHintId} className={error === null ? styles.dateHint : `${styles.dateHint} ${styles.hidden}`}>
          例：{dateExample}
        </span>
        <span id={timeHintId} className={error === null ? styles.timeHint : `${styles.timeHint} ${styles.hidden}`}>
          24時間制。例：{timeExample}
        </span>
        {error !== null && (
          <span id={lineId} className={`${styles.error} ${styles.spanning}`}>
            {error}
          </span>
        )}
      </span>
    </div>
  )
}
