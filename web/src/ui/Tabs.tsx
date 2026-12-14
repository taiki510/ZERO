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
  /**
   * 選んでいないタブの中身も作ったままにし、隠すだけにする（#666）。入力の途中の面（診察画面の処方・検査など）を、
   * タブを移っても消さず、見えていなくても保存を続けるため。省くと、選んだタブの中身だけを作る。
   */
  keepMounted?: boolean
  /** タブと中身の id の頭（`<idBase>-tab-<タブの id>`・`<idBase>-panel-<タブの id>`）。画面の別の所からタブへフォーカスを移すときに使う。 */
  idBase?: string
  /** 置かれた枠の高さいっぱいに広げ、中身だけをスクロールさせる（画面の中の面。experience-design.md 3.1・4節の作業の型）。 */
  fill?: boolean
}

export function Tabs({ label, tabs, selectedId, onSelect, keepMounted = false, idBase, fill = false }: Props) {
  const generated = useId()
  const base = idBase ?? generated
  const refs = useRef<(HTMLButtonElement | null)[]>([])
  const selectedIndex = Math.max(
    0,
    tabs.findIndex((t) => t.id === selectedId),
  )
  const tabIdOf = (t: TabItem, i: number) => (idBase === undefined ? `${base}-tab-${i}` : `${base}-tab-${t.id}`)
  const panelIdOf = (t: TabItem) => (keepMounted || idBase !== undefined ? `${base}-panel-${t.id}` : `${base}-panel`)
  const go = (index: number) => {
    const i = (index + tabs.length) % tabs.length
    const tab = tabs[i]
    if (tab === undefined) return
    onSelect(tab.id)
    refs.current[i]?.focus()
  }
  const selected = tabs[selectedIndex]
  return (
    <div className={[styles.tabs, fill ? styles.fill : ''].filter(Boolean).join(' ')}>
      <div role="tablist" aria-label={label} className={styles.list}>
        {tabs.map((t, i) => (
          <button
            key={t.id}
            ref={(el) => {
              refs.current[i] = el
            }}
            type="button"
            role="tab"
            id={tabIdOf(t, i)}
            aria-selected={i === selectedIndex}
            aria-controls={keepMounted ? panelIdOf(t) : selected === undefined ? undefined : panelIdOf(selected)}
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
      {keepMounted ? (
        tabs.map((t, i) => (
          <div key={t.id} role="tabpanel" id={panelIdOf(t)} aria-labelledby={tabIdOf(t, i)} tabIndex={0} className={styles.panel} hidden={i !== selectedIndex}>
            {t.panel}
          </div>
        ))
      ) : selected === undefined ? null : (
        <div role="tabpanel" id={panelIdOf(selected)} aria-labelledby={tabIdOf(selected, selectedIndex)} tabIndex={0} className={styles.panel}>
          {selected.panel}
        </div>
      )}
    </div>
  )
}
