// 保存できなかった入力（#1183、HZ-104。docs/specs/visit-flow.md 14.6）。
// 別の画面で下書きが確定・破棄されていたとき、この画面で書いた文は保存できない。欄は読み直した下書きに替わるので、書いた文をここに残す。
// 別の下書きへは書かない（写すかどうかは職員が決める）。職員が消すまで残し、画面を離れるときは Workspace の離れる前の窓が知らせる。
import { useState, type RefObject } from 'react'
import { Button, Dialog, DialogActions, Notice } from '../ui'
import styles from './KeptInputs.module.css'

export type KeptInput = {
  /** 入力していた下書きを開いた回の印（同じ回の入力は1つにまとめる）。 */
  readonly opened: symbol
  /** 入力していた下書きの名前。 */
  readonly from: string
  /** 保存していなかった項目（変えた欄だけ）。 */
  readonly items: readonly { readonly label: string; readonly text: string }[]
}

export function KeptInputs({ inputs, boxRef, onRemove }: { inputs: readonly KeptInput[]; boxRef: RefObject<HTMLDivElement | null>; onRemove: (opened: symbol) => void }) {
  const [removing, setRemoving] = useState<KeptInput | null>(null)
  if (inputs.length === 0) return null
  return (
    <div ref={boxRef} tabIndex={-1} role="group" aria-label="保存できなかった入力" className={styles.box}>
      {inputs.map((k, i) => (
        <Notice key={i} kind="warning">
          <div className={styles.head}>
            <span>
              保存できなかった入力（{k.from}に書いたもの）です。どの下書きにも入っていません。要る文は写してください。
            </span>
            <Button variant="quiet" onClick={() => setRemoving(k)}>
              保存できなかった入力を消す
            </Button>
          </div>
          <div className={styles.items} role="region" tabIndex={0} aria-label={`保存できなかった入力の内容（${k.from}）`}>
            {k.items.map((item) => (
              <p key={item.label} className="soap-text">
                <strong>{item.label}</strong>：{item.text.trim() === '' ? '（空にした）' : item.text}
              </p>
            ))}
          </div>
        </Notice>
      ))}
      {removing !== null && (
        <Dialog title="保存できなかった入力を消します" onCancel={() => setRemoving(null)}>
          <p>消した入力は戻せません。要る文を写したか確かめてください。</p>
          <DialogActions
            cancel={<Button onClick={() => setRemoving(null)}>やめる</Button>}
            action={
              <Button
                variant="heavy"
                onClick={() => {
                  setRemoving(null)
                  onRemove(removing.opened)
                }}
              >
                入力を消す
              </Button>
            }
          />
        </Dialog>
      )}
    </div>
  )
}
