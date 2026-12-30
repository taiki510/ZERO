// 参照の面（診察画面の「本日と前回」「前回まで」）で［古い版を見る］を押した後の、読めなかった・出している版が替わったときの知らせの置き場
// （docs/specs/record-history.md 6.5・PV-30）。版の一覧は今の中身の後ろに開くが、知らせをそこへ出すと面の外に出て、取消された中身を今の内容と読む。
// 知らせは、押したボタンのある見出しのすぐ下に出し、全文と名指しするボタンが見えるまで面を送る（UI-6-2・UI-6-9）。
import { useLayoutEffect, useRef, type ReactNode, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import { Button } from '../ui'

export type VersionsPlace = {
  /** 見出しのすぐ下の置き場。 */
  readonly slot: HTMLElement | null
  /** 押したボタン（［古い版を閉じる］）。知らせに替わってフォーカスのあるボタンが消えたら、ここへ戻す。 */
  readonly toggle: RefObject<HTMLButtonElement | null>
  /** 面全体の［読み直す］。フォーカスは、読み直しても残る先頭の［読み直す］へ移る。 */
  readonly rereadAll: () => void
  readonly rereading: boolean
}

/** 見出しのすぐ下に出す知らせ。文が替わるときは key を替える（出し直すたびに、見えるまで送る）。 */
export function AtHead({ place: { slot, toggle }, children }: { place: VersionsPlace; children: ReactNode }) {
  const box = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    if (document.activeElement === null || document.activeElement === document.body) toggle.current?.focus({ preventScroll: true })
    box.current?.scrollIntoView?.({ block: 'nearest' })
  }, [slot, toggle])
  return slot === null ? null : createPortal(<div ref={box}>{children}</div>, slot)
}

/** 知らせと、それが名指しする［読み直す］。 */
export function TroubleAtHead({ place, onReread, busy = false, children }: { place: VersionsPlace; onReread: () => void; busy?: boolean; children: ReactNode }) {
  return (
    <AtHead place={place}>
      {children}
      <Button variant="quiet" aria-disabled={busy || undefined} onClick={onReread}>
        読み直す
      </Button>
    </AtHead>
  )
}
