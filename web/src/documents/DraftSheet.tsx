// 文書を書く画面の右の面：下書きの欄（docs/specs/documents.md 20.4・20.5・20.10）。
import { useId, type ReactNode } from 'react'
import { todayIso } from '../billing/receiptFormat'
import type { PatientDetail } from '../patients/api'
import { Button, formatDate, Notice, TextArea, TextField } from '../ui'
import type { DocumentField, FieldSource } from './api'
import { dateError, datable, inputOrigin, maxTextLength, reasonError, roundBlank, roundError, textError, valueError, type FieldInput } from './draftInput'
import type { DraftSession, SessionState } from './draftSession'
import { isLocked, REASON_KEY } from './draftSession'
import { SourceMarks } from './DocumentContentView'
import styles from './documents.module.css'
import { OpenResultButton } from './DocumentWindows'
import { OTHER_PATIENT, copiedAs, copiedMarks, copiedTag, fixedFieldText, isChoiceKind, isListKind, isValueKind, listItemText, originText, sourceMarks, unitLabel } from './text'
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

/** 日付の欄。入れる前から例を出し、今日も出所の日付も自動で入れない（HZ-597）。 */
const DateInput = ({ label, value, readOnly, onChange, focusKey }: { label: string; value: string; readOnly: boolean; onChange: (v: string) => void; focusKey?: string }) => (
  <TextField label={label} labelHidden numeric inputMode="numeric" className={styles.date} hint={dateHint()} error={dateError(value)} value={value} readOnly={readOnly} data-focus={focusKey} onChange={(e) => onChange(e.target.value)} />
)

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
  return (
    <>
      {draft.kind === 'correction' && (
        <Row label="訂正の理由" notes={['必須']}>
          <TextArea
            label="訂正の理由（必須。200文字まで）"
            labelHidden
            rows={2}
            fill
            value={head.correctionReason}
            readOnly={locked}
            error={reasonError(head)}
            data-focus={REASON_KEY}
            onChange={(e) => session.typeHead({ correctionReason: e.target.value })}
          />
          <span className={styles.sub}>{OTHER_PATIENT}</span>
        </Row>
      )}
      {draft.fields.map(row)}
    </>
  )
}

function RoundRow({ f, session, s, locked, notes }: { f: DocumentField; session: DraftSession; s: SessionState; locked: boolean; notes: readonly string[] }) {
  const id = useId()
  const { head } = s.input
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
          <TextField
            label="何回目"
            labelHidden
            numeric
            inputMode="numeric"
            className={styles.num}
            unit="回目"
            hint={roundBlank(head) ? '2〜999 の数字（例：2）' : undefined}
            error={roundBlank(head) ? null : roundError(head)}
            value={head.roundNumber}
            readOnly={locked}
            onChange={(e) => session.typeHead({ roundNumber: e.target.value })}
          />
        )}
      </span>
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
          {wait.blank ? '差し込めたか分かりません。' : '写せたか分かりません。'} <Button onClick={() => void session.reread(f.fieldKey)}>読み直す</Button>
        </Notice>
      )}
      {note !== undefined && <Notice kind="warning">{note}</Notice>}
    </>
  )
  if (f.kind === 'text') {
    const error = textError(value)
    return (
      <Row label={f.label} notes={notes}>
        <TextArea label={f.label} labelHidden fill rows={2} error={error} value={value.text} readOnly={stopped} data-focus={f.fieldKey} onChange={(e) => type({ text: e.target.value })} />
        {value.text.length > maxTextLength - 100 && error === null && <div className={styles.origin}>あと {maxTextLength - value.text.length}文字</div>}
        <CopiedLine f={f} typed={value.text !== (f.text ?? '')} />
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
        <CopiedLine f={f} typed={!same} />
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
  const bloodPressure = f.kind === 'blood_pressure'
  const describedBy = [bloodPressure && error !== null ? errorId : '', blank ? '' : `${id}-origin`].filter(Boolean).join(' ') || undefined
  const common = { labelHidden: true, numeric: true, inputMode: 'decimal', className: styles.num, readOnly: stopped, describedBy } as const
  return (
    <Row label={f.label} notes={notes}>
      <div className={styles.valueLine}>
        {bloodPressure ? (
          // 上と下で1つの誤りを言うので、文は2つの欄の下に1つだけ置く
          <div className={styles.pressure}>
            <span className={styles.line}>
              上 <TextField {...common} label={`${f.label}の上`} invalid={error !== null} value={blank ? '' : value.value} data-focus={f.fieldKey} onChange={(e) => type({ value: e.target.value })} />
              ／ 下 <TextField {...common} label={`${f.label}の下`} invalid={error !== null} unit={unitLabel(f.unitText)} value={blank ? '' : value.value2} onChange={(e) => type({ value2: e.target.value })} />
            </span>
            {error !== null && (
              <span id={errorId} className={styles.error}>
                {error}
              </span>
            )}
          </div>
        ) : (
          <div className={styles.value}>
            <TextField {...common} label={`${f.label}の値`} unit={unitLabel(f.unitText)} error={error} value={blank ? '' : value.value} data-focus={f.fieldKey} onChange={(e) => type({ value: e.target.value })} />
          </div>
        )}
        {f.valueOrigin !== 'manual' && show}
        {f.source !== null && !blank && (
          <Button variant="quiet" disabled={stopped} onClick={() => removing(f.source!)}>
            差し込みを外す
          </Button>
        )}
      </div>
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

/** 写した欄の札と、写した元（注意の形にしない。写すこと自体は正しい操作。20.5）。typed は、読んだ下書きから入力を変えているか。 */
function CopiedLine({ f, typed }: { f: DocumentField; typed: boolean }) {
  const as = copiedAs(f.copied)
  if (f.copied === null || as === null) return null
  const { from } = f.copied
  return (
    <>
      <div className={styles.line}>
        <span className={styles.tag}>{copiedTag[typed ? 'edited' : as]}</span>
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
