// 画面を離れる前の確かめの窓（docs/specs/web-shell.md 2.2、UI-3-8・UI-5-4・UI-5-6）。
// 確かめが続けて出るときは、枠が key を替えて窓を作り直す。最初のフォーカスは確かめごとに［この画面に残る］へ戻る。
import { useLayoutEffect, useRef, type KeyboardEvent, type MouseEvent } from 'react'
import { takesPress } from '../patients/pressGuard'
import { Button, Dialog, DialogActions, DialogBody } from '../ui'

type Props = {
  readonly action: 'move' | 'logout'
  /** 確かめの文。empty なら、失われる入力はもうない（出ている間に保存できた）。 */
  readonly lines: readonly string[]
  readonly empty: boolean
  /** 前の確かめに替わって出たか。前の窓への続けての押し（ダブルクリック・Enter の2回押し）で、読まれずに抜けるのを止める（#1386、HZ-110）。 */
  readonly follows: boolean
  /** 診察の記録を保存できたか分からないまま離れるか。入力はサーバーの下書きに残ることがあるので、右のボタンで「入力を捨てて」と言わない（#1521、HZ-110）。 */
  readonly mayRemain: boolean
  readonly onStay: () => void
  readonly onLeave: () => void
}

export function LeaveDialog({ action, lines, empty, follows, mayRemain, onStay, onLeave }: Props) {
  const stayRef = useRef<HTMLButtonElement>(null)
  /** 前の確かめから替わった時刻。替わったのでなければ null（押しを止めない）。 */
  const replacedAt = useRef<number | null>(null)
  useLayoutEffect(() => {
    replacedAt.current = follows ? performance.now() : null
  }, [follows])
  const leave = (e: MouseEvent) => {
    if (takesPress(replacedAt, e.detail)) return onLeave()
    // 押しでフォーカスがこのボタンに移っているので戻す（続く Enter で抜けないように）
    stayRef.current?.focus()
  }
  // キーの続けての押しは、フォーカスの戻った［この画面に残る］に当たる。窓が読まれずに閉じるので、これも受けない。
  const holdKeys = (e: KeyboardEvent) => {
    if ((e.key === 'Enter' || e.key === ' ') && !takesPress(replacedAt, 1)) e.preventDefault()
  }
  const logout = action === 'logout'
  const go = logout ? 'ログアウトする' : '移る'
  return (
    <Dialog title={logout ? 'ログアウトする前に確かめてください' : '画面を移る前に確かめてください'} onCancel={onStay} initialFocus={stayRef}>
      <DialogBody label="確かめること">
        {/* 出ている間に追記の保存が終わると文が変わるので、読み上げにも届ける */}
        <div aria-live="polite">
          {lines.map((line) => (
            <p key={line}>{line}</p>
          ))}
        </div>
      </DialogBody>
      <div onKeyDown={holdKeys}>
        <DialogActions
          cancel={
            <Button variant="primary" ref={stayRef} onClick={onStay}>
              この画面に残る
            </Button>
          }
          action={
            <Button variant={empty ? 'normal' : 'heavy'} onClick={leave}>
              {empty ? go : `${mayRemain ? 'このまま' : '入力を捨てて'}${go}`}
            </Button>
          }
        />
      </div>
    </Dialog>
  )
}
