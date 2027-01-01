// 栄養指導の下書き・訂正の下書き（docs/specs/nutrition-records.md 15.5・15.7）。4欄・時間・形は空で始まり、依頼・前回・値を写す操作は置かない。
import type { ReactNode } from 'react'
import type { PatientDetail } from '../patients/api'
import { fieldMaxLength } from '../records/api'
import { correctionReasonCaution } from '../records/correctionFormat'
import { choosingText, stoppedHead, takenText, unpickedText } from '../records/draftMerge'
import { DraftMergeChooser, TakenMark } from '../records/DraftMergeChooser'
import { Button, formatDate, formatTime, Notice, StateLabel, TextArea, TextField } from '../ui'
import { fieldLabels, isStartTime, letterNames, letters, type Editing, type Values } from './draftEdit'
import styles from './nutrition.module.css'
import { formLabels, parseTime, requestText } from './text'
import { useDraftTemplate } from './useDraftTemplate'
import type { DraftEditor } from './useDraftEditor'

type Props = {
  editor: DraftEditor
  editing: Editing
  now: string
  patient: PatientDetail
  /** 確かめの窓を開いている間・受付が取消のとき：テンプレートを入れない。 */
  paused: boolean
  /** ［下書きを保存する］を押した回数。変わったら［入れる前に戻す］を消す（15.5）。 */
  saves: number
  /** もう保存できない下書きを捨てて読み直す。 */
  onDrop: () => void
  /** 選ばなかった文（選ぶ間も、前の回の文を読めるように出す）。 */
  kept: ReactNode
  /** ［選んだ内容で書き続ける］。押した後のフォーカスは画面が移す。 */
  onResume: (click: { readonly detail: number; readonly clientX: number; readonly clientY: number }) => void
  /** 別の画面で先に保存した内容を読めなかったとき：読み直す。 */
  onReread: () => void
}

/** 書きかけが替わったら作り直す（key に記録・版・回）。テンプレートの答えと［入れる前に戻す］を、別の書きかけに持ち越さない（HZ-175）。 */
export function DraftPane({ editor, editing: e, now, patient, paused, saves, onDrop, kept, onResume, onReread }: Props) {
  const correction = e.versionNumber > 1
  const locked = e.ended !== null
  const v = e.values
  const timeHint = e.outside && v.time.trim() === '' ? '指導した時刻を入れてください' : isStartTime(e, parseTime(v.time)) ? '書き始めた時刻が入っています' : undefined
  const stateText = correction ? `訂正の下書き（第${e.versionNumber}版。元：第${e.versionNumber - 1}版）` : '下書き'
  const template = useDraftTemplate({ editor, editing: e, now, patient, off: paused || locked || e.unread !== null || e.choosing !== null, saves: saves + e.drops })
  const choosing = e.choosing
  const mark = (key: keyof Values) => (e.view?.marks[key] === undefined ? undefined : <TakenMark at={e.view.marks[key]} />)
  const taken = e.view === null ? '' : takenText(e.view.taken, e.view.stopped, e.view.stopped === 'discard' ? (correction ? '訂正をやめる（下書きを破棄）' : '下書きを破棄する') : correction ? '内容を確かめて訂正を確定する' : '内容を確かめて確定する')
  if (choosing !== null) {
    return (
      <div className={`${styles.write} ${styles.choosing}`}>
        <div className={styles.writeHead}>
          <StateLabel kind="draft">{stateText}</StateLabel>
          <span className={`${styles.writeNote} ${styles.unpicked}`}>{unpickedText(choosing.choices, e.picks)}</span>
          <Button variant="primary" disabled={choosing.choices.some((c) => e.picks[c.key] === undefined)} onClick={onResume}>
            選んだ内容で書き続ける
          </Button>
        </div>
        <div tabIndex={-1} data-focus="conflict">
          <Notice kind="warning">{choosingText(choosing)}</Notice>
        </div>
        {kept}
        <DraftMergeChooser choices={choosing.choices} set={choosing.set} at={choosing.at} maybeMine={choosing.maybeMine} picks={e.picks} onPick={editor.pick} />
      </div>
    )
  }
  return (
    <div className={styles.write} ref={template.rootRef}>
      <div className={styles.writeHead}>
        <StateLabel kind="draft">{stateText}</StateLabel>
        {correction ? <span className={`${styles.sub} ${styles.writeNote}`}>今の記録は第{e.versionNumber - 1}版のままです</span> : <span className={styles.writeNote}>{e.nutritionRequest === null ? '依頼なし' : `依頼：${requestText(e.nutritionRequest, now)}`}</span>}
        <span className={styles.templateActs}>
          {template.canUndo && (
            <Button variant="quiet" disabled={template.off} onClick={(x) => { if (editor.guard.takes(x.detail)) template.undo() }}>
              入れる前に戻す
            </Button>
          )}
          <Button variant="quiet" data-template="" disabled={template.off} onClick={(x) => { if (editor.guard.takes(x.detail)) template.open() }}>
            テンプレート
          </Button>
        </span>
      </div>
      <div className={styles.notices}>
        <p role="status" className="visually-hidden">
          {template.status}
        </p>
        {e.ended !== null && (
          <div tabIndex={-1} data-focus="ended">
            <Notice kind="error">
              {e.ended} <Button onClick={onDrop}>入力を捨てて読み直す</Button>
            </Notice>
          </div>
        )}
        {e.failure !== null && e.ended === null && <Notice kind="error">{e.failure}</Notice>}
        {e.unread !== null && (
          <div tabIndex={-1} data-focus="conflict">
            <Notice kind="warning">
              {e.unread.stopped !== null && stoppedHead[e.unread.stopped]}この下書きは、あなたが別の画面で先に保存しています{e.unread.at !== null && `（${formatTime(e.unread.at)}）`}。下の欄は、この画面で入れた内容のままです。先に保存した内容を読み込めませんでした。
              <Button onClick={onReread}>読み直す</Button>
            </Notice>
          </div>
        )}
        {taken !== '' && (
          <div tabIndex={-1} data-focus="merge">
            <Notice kind="warning">{taken}</Notice>
          </div>
        )}
        {kept}
        {correction && (
          <TextField
            label={`訂正の理由（必須。500文字まで。${correctionReasonCaution}）`}
            labelNote={mark('reason')}
            value={v.reason}
            readOnly={locked}
            maxLength={500}
            data-focus="reason"
            fill
            className={styles.reason}
            onChange={(x) => editor.change({ reason: x.target.value })}
          />
        )}
      </div>
      <div className={styles.meta}>
        <span className={styles.metaDate}>{formatDate(e.encounter.serviceDate)}</span>
        <TextField label="指導を始めた時刻" labelNote={mark('time')} className={styles.time} numeric value={v.time} readOnly={locked} error={e.timeError} hint={timeHint} placeholder="HH:MM" data-focus="time" onChange={(x) => editor.change({ time: x.target.value })} />
        <TextField label="時間" labelNote={mark('minutes')} className={styles.minutes} numeric inputMode="numeric" unit="分" value={v.minutes} readOnly={locked} error={e.minutesError} data-focus="minutes" onChange={(x) => editor.change({ minutes: x.target.value })} />
        <fieldset className={styles.form}>
          <legend>
            形{mark('form')}
          </legend>
          {Object.entries(formLabels).map(([form, label], i) => (
            <label key={form}>
              <input type="radio" data-focus={v.form === form || (v.form === null && i === 0) ? 'form' : undefined} name={`form-${e.recordId}`} checked={v.form === form} disabled={locked} onChange={() => editor.change({ form })} /> {label}
            </label>
          ))}
        </fieldset>
      </div>
      <div className={styles.fields}>
        {letters.map((k) => (
          <TextArea
            key={k}
            label={fieldLabels[k]}
            labelNote={
              template.lines[k] === undefined ? (
                mark(k)
              ) : (
                <>
                  ＋{template.lines[k]}行{mark(k)}
                </>
              )
            }
            value={v[k]}
            readOnly={locked}
            maxLength={fieldMaxLength}
            fill
            data-field={k}
            data-focus={letterNames[k]}
            onChange={(x) => {
              template.clear()
              editor.change({ [k]: x.target.value })
            }}
          />
        ))}
      </div>
      {template.dialog}
    </div>
  )
}
