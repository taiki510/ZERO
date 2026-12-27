// 栄養指導の下書き・訂正の下書き（docs/specs/nutrition-records.md 15.5・15.7）。4欄・時間・形は空で始まり、依頼・前回・値を写す操作は置かない。
import type { PatientDetail } from '../patients/api'
import { fieldMaxLength } from '../records/api'
import { correctionReasonCaution } from '../records/correctionFormat'
import { Button, formatDate, formatTime, Notice, StateLabel, TextArea, TextField } from '../ui'
import { fieldLabels, isStartTime, letters, type Editing } from './draftEdit'
import styles from './nutrition.module.css'
import { RecordFacts, SoapList } from './RecordParts'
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
  /** 別の画面で先に保存していたとき：先に保存した内容にする／この画面の入力で保存し直す／読み直す。押した後のフォーカスは画面が移す。 */
  onTakeLatest: () => void
  onKeepMine: () => void
  onRereadConflict: () => void
}

/** 書きかけが替わったら作り直す（key に記録・版・回）。テンプレートの答えと［入れる前に戻す］を、別の書きかけに持ち越さない（HZ-175）。 */
export function DraftPane({ editor, editing: e, now, patient, paused, saves, onDrop, onTakeLatest, onKeepMine, onRereadConflict }: Props) {
  const correction = e.versionNumber > 1
  const locked = e.ended !== null
  const v = e.values
  const timeHint = e.outside && v.time.trim() === '' ? '指導した時刻を入れてください' : isStartTime(e, parseTime(v.time)) ? '書き始めた時刻が入っています' : undefined
  const template = useDraftTemplate({ editor, editing: e, now, patient, off: paused || locked || e.conflict !== null, saves })
  return (
    <div className={styles.write} ref={template.rootRef}>
      <div className={styles.writeHead}>
        <StateLabel kind="draft">{correction ? `訂正の下書き（第${e.versionNumber}版。元：第${e.versionNumber - 1}版）` : '下書き'}</StateLabel>
        {correction ? <span className={`${styles.sub} ${styles.writeNote}`}>今の記録は第{e.versionNumber - 1}版のままです</span> : <span className={styles.writeNote}>{e.nutritionRequest === null ? '依頼なし' : `依頼：${requestText(e.nutritionRequest, now)}`}</span>}
        <span className={styles.templateActs}>
          {template.canUndo && (
            <Button variant="quiet" disabled={template.off} onClick={template.undo}>
              入れる前に戻す
            </Button>
          )}
          <Button variant="quiet" data-template="" disabled={template.off} onClick={template.open}>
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
        {e.conflict !== null && (
          <div tabIndex={-1} data-focus="conflict">
            <Conflict
              editing={e}
              now={now}
              onReread={onRereadConflict}
              onTakeLatest={() => {
                template.clear()
                onTakeLatest()
              }}
              onKeepMine={() => {
                template.clear()
                onKeepMine()
              }}
            />
          </div>
        )}
        {correction && (
          <TextField
            label={`訂正の理由（必須。500文字まで。${correctionReasonCaution}）`}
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
        <TextField label="指導を始めた時刻" className={styles.time} numeric value={v.time} readOnly={locked} error={e.timeError} hint={timeHint} placeholder="HH:MM" data-focus="time" onChange={(x) => editor.change({ time: x.target.value })} />
        <TextField label="時間" className={styles.minutes} numeric inputMode="numeric" unit="分" value={v.minutes} readOnly={locked} error={e.minutesError} data-focus="minutes" onChange={(x) => editor.change({ minutes: x.target.value })} />
        <fieldset className={styles.form}>
          <legend>形</legend>
          {Object.entries(formLabels).map(([form, label]) => (
            <label key={form}>
              <input type="radio" name={`form-${e.recordId}`} checked={v.form === form} disabled={locked} onChange={() => editor.change({ form })} /> {label}
            </label>
          ))}
        </fieldset>
      </div>
      <div className={styles.fields}>
        {letters.map((k) => (
          <TextArea
            key={k}
            label={fieldLabels[k]}
            labelNote={template.lines[k] === undefined ? undefined : `＋${template.lines[k]}行`}
            value={v[k]}
            readOnly={locked}
            maxLength={fieldMaxLength}
            fill
            data-field={k}
            data-focus={k === 'subjective' ? 'S' : undefined}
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

/** 別の画面で先に保存していた：今の内容と自分の入力の両方を読めるようにし、どちらにするかを選ばせる（黙って上書きしない）。 */
function Conflict({ editing: e, now, onReread, onTakeLatest, onKeepMine }: { editing: Editing; now: string; onReread: () => void; onTakeLatest: () => void; onKeepMine: () => void }) {
  const latest = e.conflict?.latest ?? null
  const at = e.conflict?.at ?? null
  return (
    <Notice kind="warning">
      <p>
        この下書きは、あなたが別の画面で先に保存しています{at !== null && `（${formatTime(at)}）`}。下の欄は、この画面で入れた内容のままです。
      </p>
      {latest === null ? (
        <p>
          先に保存した内容を読み込めませんでした。
          <Button onClick={onReread}>読み直す</Button>
        </p>
      ) : (
        <>
          <details open>
            <summary>先に保存した内容</summary>
            <RecordFacts record={latest} request={latest.nutritionRequest} now={now} />
            {latest.correctionReason !== null && <p>訂正の理由：{latest.correctionReason}</p>}
            <SoapList soap={latest} />
          </details>
          <div className={styles.line}>
            <Button onClick={onTakeLatest}>この画面の入力を捨てて、先に保存した内容にする</Button>
            <Button onClick={onKeepMine}>この画面の入力で保存し直す</Button>
          </div>
        </>
      )}
    </Notice>
  )
}
