// 文書を書く画面の右の面：下書きの欄（docs/specs/documents.md 20.4・20.5・20.10）。
import { useId, type ReactNode } from 'react'
import { todayIso } from '../billing/receiptFormat'
import type { PatientDetail } from '../patients/api'
import { Button, formatDate, Notice } from '../ui'
import type { DocumentField, FieldSource } from './api'
import { dateError, datable, inputOrigin, maxTextLength, roundError, textError, valueError, type FieldInput } from './draftInput'
import type { DraftSession, SessionState } from './draftSession'
import { isLocked } from './draftSession'
import { SourceMarks } from './DocumentContentView'
import styles from './documents.module.css'
import { OpenResultButton } from './DocumentWindows'
import { copiedMarks, fixedFieldText, isChoiceKind, isListKind, isValueKind, listItemText, originText, sourceMarks, unitLabel } from './text'
import { focusField } from './writeView'

const dateHint = () => `例：${formatDate(todayIso())}`

type SheetProps = { session: DraftSession; s: SessionState; patient: PatientDetail; onOpenResult: (reportId: string | null) => void; onShowCandidates: (fieldKey: string) => void }

/** 1欄1行：左に欄の名前、右に入力と出所。 */
function Row({ label, notes, children }: { label: string; notes?: readonly string[]; children: ReactNode }) {
  return (
    <div className={styles.field}>
      <div className={styles.name}>
        <span>{label}</span>
        {notes?.map((n) => <small key={n}>{n}</small>)}
      </div>
      <div className={styles.in}>{children}</div>
    </div>
  )
}

const FieldError = ({ id, text }: { id: string; text: string | null }) =>
  text === null ? null : (
    <div id={id} className={styles.error}>
      {text}
    </div>
  )

/** 日付の欄。入れる前から例を出し、今日も出所の日付も自動で入れない（HZ-597）。 */
function DateInput({ label, value, readOnly, onChange, focusKey }: { label: string; value: string; readOnly: boolean; onChange: (v: string) => void; focusKey?: string }) {
  const id = useId()
  const error = dateError(value)
  return (
    <>
      <span className={styles.line}>
        <input type="text" inputMode="numeric" aria-label={label} className={styles.date} value={value} readOnly={readOnly} aria-invalid={error !== null || undefined} aria-describedby={`${id}-hint ${id}-error`} data-focus={focusKey} onChange={(e) => onChange(e.target.value)} />
        <span id={`${id}-hint`} className={styles.sub}>
          {dateHint()}
        </span>
      </span>
      <FieldError id={`${id}-error`} text={error} />
    </>
  )
}

export function DraftSheet({ session, s, patient, onOpenResult, onShowCandidates }: SheetProps) {
  const { draft, input } = s
  if (draft === null) return null
  const locked = isLocked(s)
  const { head } = input
  const notesOf = (f: DocumentField, always = false) => [...(f.required || always ? ['必須'] : []), ...(isValueKind(f.kind) && f.valueOrigin === 'manual' ? ['手で入れる欄'] : [])]
  const row = (f: DocumentField) => {
    if (f.kind === 'entry_date')
      return (
        <Row key={f.fieldKey} label={f.label} notes={notesOf(f, true)}>
          <DateInput label={f.label} value={head.entryDate} readOnly={locked} focusKey={f.fieldKey} onChange={(entryDate) => session.typeHead({ entryDate })} />
        </Row>
      )
    if (f.kind === 'plan_round') return <RoundRow key={f.fieldKey} f={f} session={session} s={s} locked={locked} notes={notesOf(f, true)} />
    const value = input.fields[f.fieldKey]
    if (value === undefined)
      return (
        <Row key={f.fieldKey} label={f.label}>
          {f.kind === 'patient_identity' && (
            <span>
              {patient.name}　{formatDate(patient.birthDate)}
            </span>
          )}
          <span className={styles.sub}>{fixedFieldText[f.kind] ?? '確定した時点の値を載せます'}</span>
        </Row>
      )
    return <InputRow key={f.fieldKey} f={f} value={value} session={session} s={s} locked={locked} notes={notesOf(f)} onOpenResult={onOpenResult} onShowCandidates={onShowCandidates} />
  }
  return <>{draft.fields.map(row)}</>
}

function RoundRow({ f, session, s, locked, notes }: { f: DocumentField; session: DraftSession; s: SessionState; locked: boolean; notes: readonly string[] }) {
  const id = useId()
  const { head } = s.input
  const error = roundError(head)
  return (
    <Row label={f.label} notes={notes}>
      <span className={styles.line} role="radiogroup" aria-label={f.label}>
        <label>
          <input type="radio" name={id} checked={head.roundKind === 'initial'} disabled={locked} data-focus={f.fieldKey} onChange={() => session.typeHead({ roundKind: 'initial', roundNumber: '' })} /> 初回
        </label>
        <label>
          <input type="radio" name={id} checked={head.roundKind === 'continuation'} disabled={locked} onChange={() => session.typeHead({ roundKind: 'continuation' })} /> 継続
        </label>
        {head.roundKind === 'continuation' && (
          <span>
            <input type="text" inputMode="numeric" className={styles.num} aria-label="何回目" aria-describedby={`${id}-error`} aria-invalid={error !== null || undefined} value={head.roundNumber} readOnly={locked} onChange={(e) => session.typeHead({ roundNumber: e.target.value })} /> 回目
          </span>
        )}
      </span>
      <FieldError id={`${id}-error`} text={error} />
    </Row>
  )
}

type InputRowProps = { f: DocumentField; value: FieldInput; session: DraftSession; s: SessionState; locked: boolean; notes: readonly string[]; onOpenResult: (reportId: string | null) => void; onShowCandidates: (fieldKey: string) => void }

function InputRow({ f, value, session, s, locked, notes, onOpenResult, onShowCandidates }: InputRowProps) {
  const id = useId()
  const wait = s.waits[f.fieldKey]
  const stopped = locked || wait !== undefined
  const errorId = `${id}-error`
  const type = (patch: Partial<FieldInput>) => session.type(f.fieldKey, patch)
  const note = s.fieldNotes[f.fieldKey]
  const waiting = (
    <>
      {wait?.state === 'waiting' && <div className={styles.origin}>{wait.blank ? '差し込みを保存しています…' : '写しています…'}</div>}
      {wait?.state === 'unknown' && (
        <Notice kind="warning">
          {wait.blank ? '差し込めたか分かりません。' : '写せたか分かりません。'} <Button onClick={session.reread}>読み直す</Button>
        </Notice>
      )}
      {note !== undefined && <Notice kind="warning">{note}</Notice>}
    </>
  )
  if (f.kind === 'text') {
    const error = textError(value)
    const edited = f.copied !== null && (f.copied.unchanged !== true || value.text !== (f.text ?? ''))
    return (
      <Row label={f.label} notes={notes}>
        <textarea className={styles.text} rows={2} aria-label={f.label} aria-describedby={errorId} aria-invalid={error !== null || undefined} value={value.text} readOnly={stopped} data-focus={f.fieldKey} onChange={(e) => type({ text: e.target.value })} />
        <FieldError id={errorId} text={error} />
        {value.text.length > maxTextLength - 100 && error === null && <div className={styles.origin}>あと {maxTextLength - value.text.length}文字</div>}
        <CopiedLine f={f} edited={edited} />
        {waiting}
      </Row>
    )
  }
  if (f.kind === 'understood_check')
    return (
      <Row label={f.label} notes={notes}>
        <label className={styles.check}>
          <input type="checkbox" checked={value.checked} disabled={stopped} data-focus={f.fieldKey} onChange={(e) => type({ checked: e.target.checked })} />
          <span>患者が内容を理解したことを医師が確かめた</span>
        </label>
      </Row>
    )
  if (isChoiceKind(f.kind)) {
    const pick = (key: string, on: boolean) => type({ selected: f.kind === 'single_choice' ? (on ? [key] : []) : on ? [...value.selected, key] : value.selected.filter((k) => k !== key) })
    const same = f.selected.length === value.selected.length && f.selected.every((k) => value.selected.includes(k))
    return (
      <Row label={f.label} notes={notes}>
        <span className={styles.line} role="group" aria-label={f.label}>
          {f.choices.map((c, i) => (
            <label key={c.choiceKey}>
              <input type="checkbox" checked={value.selected.includes(c.choiceKey)} disabled={stopped} data-focus={i === 0 ? f.fieldKey : undefined} onChange={(e) => pick(c.choiceKey, e.target.checked)} /> {c.label}
            </label>
          ))}
        </span>
        {f.kind === 'single_choice' && <div className={styles.origin}>1つだけ選びます</div>}
        <CopiedLine f={f} edited={f.copied !== null && (f.copied.unchanged !== true || !same)} />
        {waiting}
      </Row>
    )
  }
  const removing = (source: FieldSource) => {
    focusField(f.fieldKey)
    void session.change({ fieldKey: f.fieldKey, add: null, remove: source.sourceId })
  }
  const show = (
    <Button variant="quiet" aria-label={`${f.label}の候補を見る`} onClick={() => onShowCandidates(f.fieldKey)}>
      候補を見る
    </Button>
  )
  if (isListKind(f.kind))
    return (
      <Row label={f.label} notes={notes}>
        <span className={styles.line} tabIndex={-1} data-focus={f.fieldKey}>
          {wait?.blank === true ? null : f.sources.length === 0 ? <span className={styles.origin}>まだ入れていません</span> : <span className={styles.origin}>差し込み {f.sources.length}件</span>}
          <span className={styles.spacer} />
          {show}
        </span>
        {wait?.blank !== true &&
          f.sources.map((src) => (
            <div key={src.sourceId} className={styles.item}>
              <span>{listItemText(src)}</span>
              <Button variant="quiet" disabled={stopped} aria-label={`${src.itemName ?? src.text ?? f.label}の差し込みを外す`} onClick={() => removing(src)}>
                差し込みを外す
              </Button>
              <Marks f={f} src={src} onOpenResult={onOpenResult} />
            </div>
          ))}
        {waiting}
      </Row>
    )
  // 値の欄
  const blank = wait?.blank === true
  const origin = inputOrigin(f, value)
  const error = blank ? null : valueError(f, value)
  const num = (label: string, key: 'value' | 'value2', focus: boolean) => (
    <input
      type="text"
      inputMode="decimal"
      className={styles.num}
      aria-label={label}
      aria-describedby={`${errorId} ${id}-origin`}
      aria-invalid={error !== null || undefined}
      value={blank ? '' : value[key]}
      readOnly={stopped}
      data-focus={focus ? f.fieldKey : undefined}
      onChange={(e) => type({ [key]: e.target.value })}
    />
  )
  return (
    <Row label={f.label} notes={notes}>
      <span className={styles.line}>
        {f.kind === 'blood_pressure' ? (
          <>
            上 {num(`${f.label}の上`, 'value', true)} ／ 下 {num(`${f.label}の下`, 'value2', false)}
          </>
        ) : (
          num(`${f.label}の値`, 'value', true)
        )}
        {unitLabel(f.unitText)}
        <span className={styles.spacer} />
        {f.valueOrigin !== 'manual' && show}
        {f.source !== null && !blank && (
          <Button variant="quiet" disabled={stopped} onClick={() => removing(f.source!)}>
            差し込みを外す
          </Button>
        )}
      </span>
      <FieldError id={errorId} text={error} />
      {!blank && datable(origin) && (
        <>
          <span className={styles.line}>
            <span aria-hidden="true">値の日付</span>
            {value.valueDate.trim() === '' && <span className={styles.tag}>日付なし</span>}
            {value.valueDate.trim() === '' && <span className={styles.sub}>空なら紙に「日付なし」と刷ります</span>}
          </span>
          <DateInput label="値の日付" value={value.valueDate} readOnly={stopped} onChange={(valueDate) => type({ valueDate })} />
        </>
      )}
      {!blank && (
        <div id={`${id}-origin`} className={styles.origin}>
          {originText(origin, f.source)}
        </div>
      )}
      {!blank && f.source !== null && <Marks f={f} src={f.source} onOpenResult={onOpenResult} />}
      {waiting}
    </Row>
  )
}

function Marks({ f, src, onOpenResult }: { f: DocumentField; src: FieldSource; onOpenResult: (reportId: string | null) => void }) {
  return (
    <SourceMarks marks={sourceMarks(f.label, src)}>
      {src.sourceKind === 'lab_result' && src.state !== 'unlinked' && src.reportId !== null && (
        <div>
          <OpenResultButton label={f.label} collectedOn={src.collectedOn} onOpen={() => onOpenResult(src.reportId)} />
        </div>
      )}
    </SourceMarks>
  )
}

/** 写した欄の札と、写した元（注意の形にしない。写すこと自体は正しい操作。20.5）。 */
function CopiedLine({ f, edited }: { f: DocumentField; edited: boolean }) {
  if (f.copied === null) return null
  const { from } = f.copied
  return (
    <>
      <div className={styles.line}>
        <span className={styles.tag}>{edited ? '写した後に直した' : '前回から写したまま'}</span>
        {from !== null && (
          <span className={styles.origin}>
            写した元：{formatDate(from.date)} 第{from.number}版
          </span>
        )}
      </div>
      <SourceMarks marks={copiedMarks(f.copied)} />
    </>
  )
}
