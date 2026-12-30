// 一覧の区画（一覧の型の④。experience-design.md 5.3）。どの行も選んでいないときのフォーカスの置き場になる（画面の側から行を選ばない。HZ-015、#1363・#1409）。
// ここにフォーカスがある間：↓ で表に入る（選んでいる行、なければ先頭の行。Tab で入る行と同じ）。入った行が初めて選ばれる。Enter では何も開かない。
import { useLayoutEffect, useRef, type ReactNode, type RefObject } from 'react'
import styles from './ListArea.module.css'

type Props = {
  /** 区画の見た目（余白・スクロール・地）は、置いた画面の CSS が決める。 */
  className?: string
  /** この数を進めるたびに、区画へフォーカスを移す（読み終えて、どの行も選んでいないとき）。0 では移さない。 */
  focusRequest: number
  /** 区画の要素（フォーカスが一覧の中にあるかを、画面が見るとき）。 */
  areaRef?: RefObject<HTMLDivElement | null>
  children: ReactNode
}

/** 一覧の区画。Tab では止まらない（表が1つの止まりを持つ）。 */
export function ListArea({ className, focusRequest, areaRef, children }: Props) {
  const own = useRef<HTMLDivElement>(null)
  const ref = areaRef ?? own
  useLayoutEffect(() => {
    if (focusRequest > 0) ref.current?.focus()
  }, [focusRequest, ref])
  return (
    <div className={styles.frame}>
      <div
        ref={ref}
        className={[styles.area, className].filter(Boolean).join(' ')}
        tabIndex={-1}
        onKeyDown={(e) => {
          if (e.target !== e.currentTarget || e.key !== 'ArrowDown') return
          const entry = e.currentTarget.querySelector<HTMLElement>('tbody tr[tabindex="0"]')
          if (entry === null) return
          e.preventDefault()
          entry.focus()
        }}
      >
        {children}
      </div>
      <span aria-hidden="true" className={styles.ring} />
    </div>
  )
}
