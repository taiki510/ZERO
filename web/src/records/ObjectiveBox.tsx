// O の欄（#535。docs/specs/record-quotations.md 14.2）：1つの枠の中に、医師の文の入力と「引用した値」の並びを縦に置き、枠だけをスクロールする。
// 入力は内容に合わせて高さを伸ばす（入力の中ではスクロールしない）。引用がないときの見た目は、他の3欄と同じ。
import { useEffect, useLayoutEffect, useRef, type ReactNode, type RefObject } from 'react'
import { fieldMaxLength, soapLabels } from './api'
import parts from './recordParts.module.css'
import styles from './quotations.module.css'

/** 入力の高さを文に合わせる。カーソルの行が枠の外なら、枠をその行まで送る。 */
function fit(box: HTMLElement, text: HTMLTextAreaElement) {
  const top = box.scrollTop
  const measure = (el: HTMLTextAreaElement): number => {
    el.style.flex = 'none'
    el.style.height = '0'
    const height = el.scrollHeight
    el.style.flex = ''
    return height
  }
  const caret = text.selectionEnd
  let caretBottom: number | null = null
  if (document.activeElement === text && caret < text.value.length) {
    // 文の途中の行の位置は、そこまでの文だけを入れた写しの高さで測る。
    const copy = text.cloneNode() as HTMLTextAreaElement
    copy.removeAttribute('id')
    copy.setAttribute('aria-hidden', 'true')
    copy.value = text.value.slice(0, caret)
    box.append(copy)
    caretBottom = measure(copy)
    copy.remove()
  }
  const height = measure(text)
  text.style.height = `${height}px`
  box.scrollTop = top
  if (document.activeElement !== text) return
  const bottom = text.offsetTop + (caretBottom ?? height)
  if (bottom > box.scrollTop + box.clientHeight) box.scrollTop = bottom - box.clientHeight
}

export function ObjectiveBox({
  value,
  readOnly,
  onChange,
  onBlur,
  changed,
  head,
  mark = null,
  quotes,
  savedCount,
  pendingCount,
  boxRef,
  onHeadExtra,
}: {
  value: string
  readOnly: boolean
  onChange: (value: string) => void
  onBlur: () => void
  changed: boolean
  /** 欄の見出しの横（引用の件数と状態の札。枠をスクロールしても見える）。 */
  head: ReactNode
  /** 件数の後ろの短い印（テンプレートで足した行数）。見出しの行を増やさず、入りきらなければこの印のほうを切る（record-templates.md 14.5、V-02）。 */
  mark?: ReactNode
  quotes: ReactNode
  /** 並びの、保存した行の数と保存を待つ行の数（どちらかが増えたら、足した行が見えるところまで枠を送る。保存した行は、待つ行より高い）。 */
  savedCount: number
  pendingCount: number
  boxRef: RefObject<HTMLDivElement | null>
  /** 見出しが折れて増えた高さ（px。折れていなければ 0）。枠の行数（V-02）を減らさないよう、画面の側がこの分を指示の面から取る。 */
  onHeadExtra: (px: number) => void
}) {
  const textRef = useRef<HTMLTextAreaElement>(null)
  const headRef = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    const el = headRef.current
    const label = el?.querySelector('label')
    if (el === null || label === null || label === undefined || typeof ResizeObserver === 'undefined') return
    const measure = () => {
      const extra = el.offsetHeight - parseFloat(getComputedStyle(label).lineHeight)
      onHeadExtra(extra > 1 ? extra : 0)
    }
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(el)
    return () => {
      observer.disconnect()
      onHeadExtra(0)
    }
  }, [onHeadExtra])
  useLayoutEffect(() => {
    if (boxRef.current !== null && textRef.current !== null) fit(boxRef.current, textRef.current)
  }, [value, boxRef])
  useEffect(() => {
    const box = boxRef.current
    if (box === null || typeof ResizeObserver === 'undefined') return
    let width = box.clientWidth
    const observer = new ResizeObserver(() => {
      if (box.clientWidth === width || textRef.current === null) return
      width = box.clientWidth
      fit(box, textRef.current)
    })
    observer.observe(box)
    return () => observer.disconnect()
  }, [boxRef])
  const before = useRef({ savedCount, pendingCount })
  useLayoutEffect(() => {
    const grew = savedCount > before.current.savedCount || pendingCount > before.current.pendingCount
    if (grew && boxRef.current !== null) boxRef.current.scrollTop = boxRef.current.scrollHeight
    before.current = { savedCount, pendingCount }
  }, [savedCount, pendingCount, boxRef])
  const left = fieldMaxLength - value.length
  return (
    <div className={`${parts.box} soap-box`}>
      <div className={styles.objectiveHead} ref={headRef}>
        <label htmlFor="soap-objective">
          {soapLabels.objective}
          {changed && '（変更あり）'}
        </label>
        {head}
        {mark !== null && <span className={styles.headMark}>{mark}</span>}
      </div>
      {/* parts.frame：下書きの破線の枠を、他の3欄の入力と同じ決まり（recordParts.module.css の .draft）で付ける（UI-4-2） */}
      <div className={`${styles.objectiveBox} ${parts.frame}`} ref={boxRef}>
        <textarea
          id="soap-objective"
          ref={textRef}
          className={styles.objectiveText}
          value={value}
          readOnly={readOnly}
          maxLength={fieldMaxLength}
          rows={2}
          onChange={(e) => onChange(e.target.value)}
          onBlur={onBlur}
        />
        {quotes}
      </div>
      {left < fieldMaxLength * 0.1 && <p className={parts.hint}>あと {left} 文字</p>}
    </div>
  )
}
