// 栄養指導の下書きにテンプレートを入れる（docs/specs/nutrition-records.md 15.5、record-templates.md 14節）。
// - 入れるのは4欄の今の文の後ろだけ。保存・確定は送らない（入れた文は、手で打った文と同じに自動の保存で送られる）。時刻・時間・形には触れない。
// - 答えは窓の中にだけ、［入れる前に戻す］の控えはこの部品の中にだけ持つ。書きかけが替わると部品ごと作り直す（DraftPane の key）。
// - 書けない間（off）は、窓からも［入れる前に戻す］からも4欄を変えない（HZ-104）。
import { useRef, useState, type ReactNode, type Ref } from 'react'
import { createPortal } from 'react-dom'
import type { PatientDetail } from '../patients/api'
import { TemplateDialog } from '../records/TemplateDialog'
import { StateLabel } from '../ui'
import type { Four } from './api'
import { letterNames, letters, type Editing, type Letter } from './draftEdit'
import { encounterText } from './text'
import type { DraftEditor } from './useDraftEditor'

type Lines = Partial<Record<Letter, number>>

type Args = {
  editor: DraftEditor
  editing: Editing
  now: string
  patient: PatientDetail
  /** 4欄を書けない間（保存の衝突、もう保存できない下書き、確かめの窓を開いている間など）。 */
  off: boolean
  /** ［下書きを保存する］を押した回数。 */
  saves: number
}

export type DraftTemplate = {
  readonly rootRef: Ref<HTMLDivElement>
  readonly off: boolean
  readonly canUndo: boolean
  /** 足した行数（［入れる前に戻す］を出している間だけ）。 */
  readonly lines: Lines
  /** 読み上げの文。 */
  readonly status: string
  readonly open: () => void
  readonly undo: () => void
  /** ［入れる前に戻す］を消す（4欄を手で直した・保存の衝突を解いた）。書き足した文まで戻さないため。 */
  readonly clear: () => void
  readonly dialog: ReactNode
}

const fourOf = (v: Four): Four => ({ subjective: v.subjective, objective: v.objective, assessment: v.assessment, plan: v.plan })

export function useDraftTemplate({ editor, editing: e, now, patient, off, saves }: Args): DraftTemplate {
  const rootRef = useRef<HTMLDivElement>(null)
  const [opened, setOpened] = useState(false)
  const [kept, setKept] = useState<{ readonly before: Four; readonly lines: Lines; readonly saves: number } | null>(null)
  const [status, setStatus] = useState('')
  // 自動の保存では消さない（3秒で消えると戻せない）。［下書きを保存する］を押したら消す。
  const undoable = kept !== null && kept.saves === saves ? kept : null

  const insert = (next: Four, lines: Lines) => {
    setOpened(false)
    if (off) return
    const added = letters.filter((k) => lines[k] !== undefined)
    setKept({ before: fourOf(e.values), lines, saves })
    editor.change(fourOf(next))
    setStatus(`テンプレートの文を ${added.map((k) => letterNames[k]).join('・')} に足しました。まだ確定していません。`)
    // 足した文の最後の行が見えるまで各欄を送り、足した最初の欄の文の終わりにフォーカスを置く（record-templates.md 14.5）。
    window.setTimeout(() => {
      for (const k of [...added].reverse()) {
        const el = rootRef.current?.querySelector<HTMLTextAreaElement>(`textarea[data-field="${k}"]`)
        if (el === null || el === undefined) continue
        el.scrollTop = el.scrollHeight
        if (k !== added[0]) continue
        el.focus()
        el.setSelectionRange(el.value.length, el.value.length)
      }
    }, 0)
  }

  const undo = () => {
    if (off || undoable === null) return
    editor.change(undoable.before)
    setKept(null)
    setStatus('入れる前に戻しました。')
    // 押したボタンが消えるので、隣の［テンプレート］へ移す（15.12）。
    window.setTimeout(() => rootRef.current?.querySelector<HTMLElement>('button[data-template]')?.focus(), 0)
  }

  // 窓は画面の外（body）に置く：スクロールする面の中に置くと、その面で切れる（RecordWindows と同じ）
  const dialog = !opened
    ? null
    : createPortal(
        <TemplateDialog
          target="nutrition_guidance"
          patient={patient}
          destination={
            <>
              <span>
                入れる先：栄養指導の記録{e.versionNumber > 1 && `（訂正の下書き 第${e.versionNumber}版）`}　{encounterText(e.encounter, now)}
              </span>
              <StateLabel kind="draft" />
            </>
          }
          current={fourOf(e.values)}
          readOnly={off}
          replaced={false}
          onCancel={() => setOpened(false)}
          onInsert={insert}
        />,
        document.body,
      )

  return {
    rootRef,
    off,
    canUndo: undoable !== null,
    lines: undoable?.lines ?? {},
    status,
    open: () => setOpened(true),
    undo,
    clear: () => setKept(null),
    dialog,
  }
}
