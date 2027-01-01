// 保存できなかった入力（#1183、HZ-104。docs/specs/visit-flow.md 14.6）。
// 別の画面で下書きが確定・破棄されていたとき、この画面で書いた文は保存できない。欄は読み直した下書きに替わるので、書いた文をここに残す。
// 別の下書きへは書かない（写すかどうかは職員が決める）。職員が消すまで残し、画面を離れるときは Workspace の離れる前の窓が知らせる。
// 別の画面の保存と重なって、選ばなかった文（#1598、HZ-110。visit-flow.md 14.6.1 の4）も、同じ形・同じ場所に残す。診察の記録と栄養指導の記録で使う。
import { useState, type RefObject } from 'react'
import { Button, Dialog, DialogActions, DialogBody, Notice } from '../ui'
import styles from './KeptInputs.module.css'
import parts from './recordParts.module.css'

export type KeptInput = {
  /** input：保存できなかった入力。choice：両方の画面で変わった欄の、選ばなかった文。 */
  readonly kind: 'input' | 'choice'
  /** 残すたびに変わる番号（描くときの key。1件を消したとき、フォーカスが別の入力の消すボタンに移らないようにする）。 */
  readonly id: number
  /** 入力していた下書きを開いた回の印（同じ回の入力は1つにまとめる）。 */
  readonly opened: symbol
  /** 入力していた下書きの名前（選ばなかった文は、どちらの画面のものか）。 */
  readonly from: string
  /** 保存していなかった項目（変えた欄・選ばなかった欄だけ）。 */
  readonly items: readonly { readonly label: string; readonly text: string }[]
}

function Items({ of }: { of: KeptInput }) {
  return of.items.map((item) => (
    <p key={item.label} className={parts.text}>
      <strong>{item.label}</strong>：{item.text.trim() === '' ? '（空にした）' : item.text}
    </p>
  ))
}

/** 文とボタン・窓の言い方。 */
const words = {
  input: {
    name: '保存できなかった入力',
    lead: (from: string) => `保存できなかった入力（${from}に書いたもの）です。どの下書きにも入っていません。要る文は写してください。`,
    remove: '保存できなかった入力を消す',
    removed: '入力を消す',
    ask: (k: KeptInput) => `${k.from}に書いた ${k.items.map((item) => item.label).join('・')} の入力を消します。どの下書きにも入っていません。消した入力は戻せません。要る文を写したか確かめてください。`,
    content: '消す入力の内容',
  },
  choice: {
    name: '選ばなかった文',
    lead: (from: string) => `選ばなかった文（${from}）です。記録には入っていません。ロックで消えるので、要る文は先に写してください。`,
    remove: '選ばなかった文を消す',
    removed: '文を消す',
    ask: (k: KeptInput) => `選ばなかった文（${k.from}）の ${k.items.map((item) => item.label).join('・')} を消します。記録には入っていません。消した文は戻せません。要る文を写したか確かめてください。`,
    content: '消す文の内容',
  },
} as const

/** 確定の窓に出す注意（種類ごとに1つ。残っていなければ空）。 */
export function keptCautions(inputs: readonly KeptInput[]): readonly string[] {
  const of = (kind: KeptInput['kind']) => [...new Set(inputs.filter((k) => k.kind === kind).map((k) => k.from))].join('・')
  const rest = 'が残っています。写した文のほかは、この内容に入っていません。'
  return [...(of('input') === '' ? [] : [`保存できなかった入力（${of('input')}に書いたもの）${rest}`]), ...(of('choice') === '' ? [] : [`選ばなかった文（${of('choice')}）${rest}`])]
}

export function KeptInputs({ inputs, boxRef, onRemove }: { inputs: readonly KeptInput[]; boxRef: RefObject<HTMLDivElement | null>; onRemove: (id: number) => void }) {
  const [removing, setRemoving] = useState<KeptInput | null>(null)
  if (inputs.length === 0) return null
  const say = removing === null ? null : words[removing.kind]
  return (
    <div ref={boxRef} tabIndex={-1} role="group" aria-label={[...new Set(inputs.map((k) => words[k.kind].name))].join('・')} className={styles.box}>
      {inputs.map((k) => (
        <Notice key={k.id} kind="warning">
          {/* 文は「注意：」に続けて同じ行から始める（見出しだけで1行を使うと、低い画面で中身が見えなくなる） */}
          <span>{words[k.kind].lead(k.from)}</span>
          <span className={styles.remove}>
            <Button variant="quiet" onClick={() => setRemoving(k)}>
              {words[k.kind].remove}
            </Button>
          </span>
          <div className={styles.items} role="region" tabIndex={0} aria-label={`${words[k.kind].name}の内容（${k.from}）`}>
            <Items of={k} />
          </div>
        </Notice>
      ))}
      {/* 記録の面では中身の一部しか見えないことがあるので、何を失うか（どの下書きの、どの項目の、どの文か）を窓に全部出す */}
      {removing !== null && say !== null && (
        <Dialog title={say.remove} onCancel={() => setRemoving(null)}>
          <p>{say.ask(removing)}</p>
          <DialogBody label={say.content}>
            <Items of={removing} />
          </DialogBody>
          <DialogActions
            cancel={<Button onClick={() => setRemoving(null)}>やめる</Button>}
            action={
              <Button
                variant="heavy"
                onClick={() => {
                  setRemoving(null)
                  onRemove(removing.id)
                }}
              >
                {say.removed}
              </Button>
            }
          />
        </Dialog>
      )}
    </div>
  )
}
