// 入力欄（1行・複数行・選ぶ欄。visual-design.md 5.2節）。
// ラベルは欄の上に太字。条件（単位・桁・例）は入れる前から欄の下に書く（UI-6-4）。誤りは 2px の枠と、欄のすぐ下の文で示す（VD-5-4）。
import { useId, type InputHTMLAttributes, type ReactNode, type Ref, type SelectHTMLAttributes, type TextareaHTMLAttributes } from 'react'
import styles from './TextField.module.css'

type FrameProps = {
  label: string
  /** 入れる前から出す条件（「7桁の数字」「半角の数字（例：28）」）。後から変えられないことなど、強めて書く語があるときは要素で渡す。 */
  hint?: ReactNode
  /** 入力の誤りの文（直し方を書く。ui-writing.md 3.2節）。あるときだけ出す。 */
  error?: string | null
  /** 欄の右に出す単位（UI-8-5。単位は欄の外に文字で書く）。 */
  unit?: string
  /**
   * ラベルを画面に出さず、読み上げだけにする（表の行の中の欄で、列の見出しと行の見出しが欄の名前を示しているとき。
   * 受付の状態の名前の設定の「新しい名前」の列など。reception-list-remaining.md 14.9）。
   */
  labelHidden?: boolean
  /** 欄を、置いた場所の幅いっぱいにする（長い文を書く欄）。ないときは、欄は中身の幅。 */
  fill?: boolean
  /** ラベルを欄の上でなく左に置く（見出しの行の右の日時のように、縦の余りがない所。#777）。 */
  labelBeside?: boolean
}

function useFrame({ hint, error }: FrameProps, outside: { describedBy?: string; invalid?: boolean } = {}) {
  const id = useId()
  const hintId = hint !== undefined ? `${id}-hint` : undefined
  const errorId = error !== undefined && error !== null && error !== '' ? `${id}-error` : undefined
  const describedBy = [errorId, hintId, outside.describedBy].filter(Boolean).join(' ') || undefined
  return { id, hintId, errorId, describedBy, invalid: errorId !== undefined || outside.invalid === true }
}

function Frame({ frame, props, wide = false, children }: { frame: ReturnType<typeof useFrame>; props: FrameProps & { labelNote?: ReactNode }; /** 欄を枠の幅いっぱいに広げる（複数行の欄）。 */ wide?: boolean; children: ReactNode }) {
  return (
    <div className={[styles.field, frame.invalid ? styles.invalid : '', props.fill === true ? styles.fill : '', props.labelBeside === true ? styles.beside : ''].filter(Boolean).join(' ')}>
      <label htmlFor={frame.id} className={props.labelHidden === true ? 'visually-hidden' : styles.label}>
        {props.label}
        {props.labelNote !== undefined && props.labelNote !== null && <span className={styles.note}>{props.labelNote}</span>}
      </label>
      <span className={wide ? `${styles.control} ${styles.wide}` : styles.control}>
        {children}
        {props.unit !== undefined && <span className={styles.unit}>{props.unit}</span>}
      </span>
      {frame.errorId !== undefined && (
        <span id={frame.errorId} className={styles.error}>
          {props.error}
        </span>
      )}
      {frame.hintId !== undefined && (
        <span id={frame.hintId} className={styles.hint}>
          {props.hint}
        </span>
      )}
    </div>
  )
}

type TextFieldProps = FrameProps &
  Omit<InputHTMLAttributes<HTMLInputElement>, 'id' | 'aria-invalid' | 'aria-describedby'> & {
    /** ラベルの後ろの補足（別の画面の内容に替えた印など）。 */
    labelNote?: ReactNode
    /** 数値・ID の欄：等幅の字体と数字（UI-8-5）。 */
    numeric?: boolean
    /** 欄の外に置いた説明（値の出どころなど）の id。誤りと条件の後に読み上げる。 */
    describedBy?: string
    /** 誤りの文を欄の外の1か所に置くとき（血圧の上と下のように、2つの欄で1つの誤りを言う）に、枠だけを誤りの形にする。文の id は describedBy で渡す。 */
    invalid?: boolean
    /** 欄の要素（作った直後や誤りのときにフォーカスを移すなど）。 */
    ref?: Ref<HTMLInputElement>
  }

/** 1行の入力欄。読むだけの欄（readOnly）は淡い地にし、書き換えられないことを hint に書く（5.2節）。 */
export function TextField({ label, labelNote, hint, error, unit, labelHidden, labelBeside, fill, numeric = false, describedBy, invalid, className, ...rest }: TextFieldProps) {
  const props = { label, labelNote, hint, error, unit, labelHidden, labelBeside, fill }
  const frame = useFrame(props, { describedBy, invalid })
  return (
    <Frame frame={frame} props={props}>
      <input
        {...rest}
        id={frame.id}
        aria-invalid={frame.invalid || undefined}
        aria-describedby={frame.describedBy}
        className={[styles.input, numeric ? styles.numeric : '', className].filter(Boolean).join(' ')}
      />
    </Frame>
  )
}

type TextAreaProps = FrameProps & {
  /** ラベルの後ろの補足（テンプレートで足した行数「＋1行」など）。 */
  labelNote?: ReactNode
  /** 欄の要素（始めた直後や誤りのときにフォーカスを移すなど）。 */
  ref?: Ref<HTMLTextAreaElement>
} & Omit<TextareaHTMLAttributes<HTMLTextAreaElement>, 'id' | 'aria-invalid' | 'aria-describedby'>

/** 複数行の入力欄。 */
export function TextArea({ label, labelNote, hint, error, unit, labelHidden, fill, className, ...rest }: TextAreaProps) {
  const props = { label, labelNote, hint, error, unit, labelHidden, fill }
  const frame = useFrame(props)
  return (
    <Frame frame={frame} props={props} wide>
      <textarea {...rest} id={frame.id} aria-invalid={frame.invalid || undefined} aria-describedby={frame.describedBy} className={[styles.input, styles.textarea, className].filter(Boolean).join(' ')} />
    </Frame>
  )
}

type SelectFieldProps = FrameProps &
  Omit<SelectHTMLAttributes<HTMLSelectElement>, 'id' | 'aria-invalid' | 'aria-describedby'> & {
    /** 欄の要素（開いた直後にフォーカスを置くなど）。 */
    ref?: Ref<HTMLSelectElement>
  }

/** 選ぶ欄。 */
export function SelectField({ label, hint, error, unit, labelHidden, labelBeside, className, children, ...rest }: SelectFieldProps) {
  const props = { label, hint, error, unit, labelHidden, labelBeside }
  const frame = useFrame(props)
  return (
    <Frame frame={frame} props={props}>
      <select {...rest} id={frame.id} aria-invalid={frame.invalid || undefined} aria-describedby={frame.describedBy} className={[styles.input, className].filter(Boolean).join(' ')}>
        {children}
      </select>
    </Frame>
  )
}
