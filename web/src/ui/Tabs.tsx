// タブ（visual-design.md 5.6節）。選んでいるタブは、下の 4px の強調の線・太字・白い地で示す（色だけにしない）。
// キーボード：タブの列に1回の Tab で入り、←→ で移って選ぶ。Home・End で先頭・最後へ（WAI-ARIA のタブの形。UI-7-1）。
import { useId, useRef, type ReactNode } from 'react'
import styles from './Tabs.module.css'

export type TabItem = {
  id: string
  /** タブの名前。件数・下書きの有無を文字で添える（「処方（下書き 2）」。5.6節、UI-4-4）。 */
  label: string
  panel: ReactNode
}

type Props = {
  /** タブの列の名前（読み上げ）。 */
  label: string
  tabs: readonly TabItem[]
  selectedId: string
  onSelect: (id: string) => void
}

export function Tabs({ label, tabs, selectedId, onSelect }: Props) {
  const base = useId()
  const refs = useRef<(HTMLButtonElement | null)[]>([])
  const selectedIndex = Math.max(
    0,
    tabs.findIndex((t) => t.id === selectedId),
  )
  const go = (index: number) => {
    const i = (index + tabs.length) % tabs.length
    const tab = tabs[i]
    if (tab === undefined) return
    onSelect(tab.id)
    refs.current[i]?.focus()
  }
  const selected = tabs[selectedIndex]
  return (
    <div className={styles.tabs}>
      <div role="tablist" aria-label={label} className={styles.list}>
        {tabs.map((t, i) => (
          <button
            key={t.id}
            ref={(el) => {
              refs.current[i] = el
            }}
            type="button"
            role="tab"
            id={`${base}-tab-${i}`}
            aria-selected={i === selectedIndex}
            aria-controls={`${base}-panel`}
            tabIndex={i === selectedIndex ? 0 : -1}
            className={styles.tab}
            onClick={() => onSelect(t.id)}
            onKeyDown={(e) => {
              if (e.key === 'ArrowRight') {
                e.preventDefault()
                go(i + 1)
              } else if (e.key === 'ArrowLeft') {
                e.preventDefault()
                go(i - 1)
              } else if (e.key === 'Home') {
                e.preventDefault()
                go(0)
              } else if (e.key === 'End') {
                e.preventDefault()
                go(tabs.length - 1)
              }
            }}
          >
            {t.label}
          </button>
        ))}
      </div>
      <div role="tabpanel" id={`${base}-panel`} aria-labelledby={`${base}-tab-${selectedIndex}`} tabIndex={0} className={styles.panel}>
        {selected?.panel}
      </div>
    </div>
  )
}
