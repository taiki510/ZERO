// 保存できなかった入力（#1183、HZ-104。docs/specs/visit-flow.md 14.6）。
// 別の画面で下書きが確定・破棄されていたとき、この画面で書いた文は保存できない。欄は読み直した下書きに替わるので、書いた文をここに残す。
// 別の下書きへは書かない（写すかどうかは職員が決める）。職員が消すまで残し、画面を離れるときは Workspace の離れる前の窓が知らせる。
import { useState, type RefObject } from 'react'
import { Button, Dialog, DialogActions, DialogBody, Notice } from '../ui'
import styles from './KeptInputs.module.css'
import parts from './recordParts.module.css'

export type KeptInput = {
  /** 残すたびに変わる番号（描くときの key。1件を消したとき、フォーカスが別の入力の消すボタンに移らないようにする）。 */
  readonly id: number
  /** 入力していた下書きを開いた回の印（同じ回の入力は1つにまとめる）。 */
  readonly opened: symbol
  /** 入力していた下書きの名前。 */
  readonly from: string
  /** 保存していなかった項目（変えた欄だけ）。 */
  readonly items: readonly { readonly label: string; readonly text: string }[]
}

function Items({ of }: { of: KeptInput }) {
  return of.items.map((item) => (
    <p key={item.label} className={parts.text}>
      <strong>{item.label}</strong>：{item.text.trim() === '' ? '（空にした）' : item.text}
    </p>
  ))
}

export function KeptInputs({ inputs, boxRef, onRemove }: { inputs: readonly KeptInput[]; boxRef: RefObject<HTMLDivElement | null>; onRemove: (opened: symbol) => void }) {
  const [removing, setRemoving] = useState<KeptInput | null>(null)
  if (inputs.length === 0) return null
  return (
    <div ref={boxRef} tabIndex={-1} role="group" aria-label="保存できなかった入力" className={styles.box}>
      {inputs.map((k) => (
        <Notice key={k.id} kind="warning">
          {/* 文は「注意：」に続けて同じ行から始める（見出しだけで1行を使うと、低い画面で中身が見えなくなる） */}
          <span>保存できなかった入力（{k.from}に書いたもの）です。どの下書きにも入っていません。要る文は写してください。</span>
          <span className={styles.remove}>
            <Button variant="quiet" onClick={() => setRemoving(k)}>
              保存できなかった入力を消す
            </Button>
          </span>
          <div className={styles.items} role="region" tabIndex={0} aria-label={`保存できなかった入力の内容（${k.from}）`}>
            <Items of={k} />
          </div>
        </Notice>
      ))}
      {/* 記録の面では中身の一部しか見えないことがあるので、何を失うか（どの下書きの、どの項目の、どの文か）を窓に全部出す */}
      {removing !== null && (
        <Dialog title="保存できなかった入力を消す" onCancel={() => setRemoving(null)}>
          <p>
            {removing.from}に書いた {removing.items.map((item) => item.label).join('・')} の入力を消します。どの下書きにも入っていません。消した入力は戻せません。要る文を写したか確かめてください。
          </p>
          <DialogBody label="消す入力の内容">
            <Items of={removing} />
          </DialogBody>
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
