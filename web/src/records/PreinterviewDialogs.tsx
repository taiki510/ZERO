// 予診の訂正・取消・版の窓（docs/specs/preinterview.md 15.3〜15.7。#531）。画面P と過去の記録 H が使う（版の窓は診察画面も）。
// どの患者・どの予診への操作かは、窓を開いたときの札（EditTarget）だけで決める。後ろの並びの読み直しでは、窓の中身を替えない（15.7 の1〜3）。
import { useCallback, useEffect, useId, useRef, useState, type ReactNode } from 'react'
import { staffName } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { ReasonDeclinedError, useAlive, type WithReason } from '../prescriptions/slipFlow'
import { useUnsavedInput } from '../shell/unsaved'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, formatDateTime, formatTime, Mark, Notice, PatientNumber, TextArea, TextField } from '../ui'
import { ReasonField } from './CorrectionParts'
import {
  correctPreinterview,
  fetchMeasurementItems,
  fetchPreinterviewVersions,
  outOfRangeItems,
  unitLabels,
  voidPreinterview,
  type CorrectPreinterviewBody,
  type MeasurementItem,
  type PreinterviewRow,
  type VoidPreinterviewBody,
} from './preinterview'
import styles from './PreinterviewDialogs.module.css'
import {
  cannotCorrect,
  changesText,
  confirmKey,
  diffRows,
  inputError,
  inputOf,
  interviewId,
  interviewOf,
  isChanged,
  isCleared,
  isConfirmed,
  isTodays,
  lostInputText,
  measuredAtOf,
  measurementsOf,
  preinterviewReasonMaxLength,
  rangeText,
  serviceDateOf,
  timeId,
  touchedOnly,
  valueErrorText,
  type Confirmed,
  type DiffRow,
  type EditTarget,
  type Inputs,
  type Outcome,
  type Range,
} from './preinterviewEdit'
import { useEditFlow, type EditFlow } from './preinterviewEditFlow'
import { At, PreinterviewContent, RecordedLine } from './PreinterviewView'

/** 理由は、版・取消の表示に残る（相手の患者の情報を、この患者の記録に残さない）。 */
const reasonCaution = '取り違えた相手の患者の氏名・患者IDは書かないでください（この患者の記録に残ります）。'

type WindowProps = {
  readonly target: EditTarget
  /** 身長・体重だけの職員（管理栄養士）。 */
  readonly limited: boolean
  readonly withReason: WithReason
  readonly onClose: (outcome: Outcome) => void
}

/** 対象の患者と、受付の日・版の番号（15.7 の6）。row は、窓に出している版。 */
function WindowHead({ target, row, guide }: { target: EditTarget; row: PreinterviewRow | null; guide?: ReactNode }) {
  const { patient } = target
  return (
    <>
      <DialogPatient
        label="対象の患者："
        name={patient.name}
        nameKana={patient.nameKana}
        patientNumber={<PatientNumber value={patient.patientNumber} />}
        birth={formatBirth(patient.birthDate, patient.age)}
        sex={sexLabels[patient.sex]}
        marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
      />
      <div className={styles.head}>
        <DialogContext>
          {/* 並べる部品（flex）の中なので、1つの要素にまとめる（分けると、間に空きが付く） */}
          <span>
            <At>{serviceDateOf(target.row)}</At> の受付の予診
            {row !== null && (
              <>
                {'　'}第{row.versionNumber}版（記録：{staffName(row.recordedBy)} <At>{formatTime(row.recordedAt)}</At>）
              </>
            )}
          </span>
        </DialogContext>
        {guide}
      </div>
    </>
  )
}

/** 操作の列。段（送っている・結果が分からない・もう送れない）ごとに、置くボタンを替える。 */
function WindowActions({ flow, name, busyText, disabled, onSubmit, onCancel }: { flow: EditFlow; name: string; busyText: string; disabled: boolean; /** clicks は click の detail（flow.submit に渡す）。 */ onSubmit: (clicks: number) => void; onCancel: () => void }) {
  const { phase } = flow
  if (phase === 'ended') return <DialogActions cancel={<Button onClick={flow.close}>閉じる</Button>} action={null} />
  const sending = phase === 'sending' || phase === 'resending'
  return (
    <DialogActions
      cancel={
        <Button disabled={sending} onClick={onCancel}>
          やめる
        </Button>
      }
      action={
        phase === 'unread' ? (
          <Button onClick={flow.reread}>もう一度読み込む</Button>
        ) : phase === 'unknown' ? (
          <Button key="resend" variant="heavy" onClick={flow.resend}>
            もう一度送って確かめる
          </Button>
        ) : (
          <Button key="submit" variant="heavy" busy={phase !== 'edit'} busyText={sending ? busyText : '今の版を読み込んでいます…'} disabled={disabled} onClick={(e) => onSubmit(e.detail)}>
            {name}
          </Button>
        )
      }
    />
  )
}

const editKey = (target: EditTarget, row: PreinterviewRow, reason: string) => ({
  requestId: crypto.randomUUID(),
  patientId: target.patientId,
  encounterId: target.encounterId,
  expectedVersionNumber: row.versionNumber, // 左の列に出している版（15.7 の2）
  reason,
})

// ---- 訂正の窓 ----

type Items = { readonly kind: 'loading' } | { readonly kind: 'failed'; readonly text: string } | { readonly kind: 'ok'; readonly items: readonly MeasurementItem[] }
/** 欄ごとの、サーバーが断った文（どの入力についての答えかを一緒に持ち、入力が変わったら出さない）。 */
type RowErrors = Readonly<Record<string, { readonly text: string; readonly input: string }>>

export function CorrectPreinterviewDialog({ target, limited, withReason, onClose }: WindowProps) {
  const failure = useFailureText()
  const alive = useAlive()
  const reasonId = useId()
  /** 左の列に出している版。替えるのは、409 の後にそう知らせるときだけ。 */
  const [base, setBase] = useState(target.row)
  const [items, setItems] = useState<Items>({ kind: 'loading' })
  const [inputs, setInputs] = useState<Inputs>({})
  const [confirmed, setConfirmed] = useState<Confirmed>({})
  const [ranges, setRanges] = useState<Readonly<Record<string, Range>>>({})
  const [errors, setErrors] = useState<RowErrors>({})
  const [reason, setReason] = useState('')
  /** 打っている途中の欄。範囲の外の確かめと書き方の誤りは、欄を離れてから出す（打つたびに行の高さを変えない）。 */
  const [typing, setTyping] = useState<string | null>(null)
  const [asking, setAsking] = useState(false)
  const [conflicted, setConflicted] = useState(false)
  const [focusOn, setFocusOn] = useState<{ readonly id: string } | null>(null)
  const tableRef = useRef<HTMLTableElement>(null)
  const stayRef = useRef<HTMLButtonElement>(null)
  const beforeAsk = useRef<HTMLElement | null>(null)

  const readItems = useCallback(async (): Promise<Items> => {
    try {
      const r = await fetchMeasurementItems(true)
      return r.ok ? { kind: 'ok', items: r.value } : { kind: 'failed', text: '予診を読み込めませんでした。' }
    } catch (error) {
      return alive.current ? { kind: 'failed', text: failure(error, '予診を読み込めませんでした') } : { kind: 'loading' }
    }
  }, [alive, failure])
  useEffect(() => {
    let live = true
    void readItems().then((r) => {
      if (live) setItems(r)
    })
    return () => {
      live = false
    }
  }, [readItems])

  const rows = items.kind === 'ok' ? diffRows(base, items.items, limited, ranges) : []
  const labelOf = (id: string) => rows.find((r) => r.id === id)?.label

  const flow = useEditFlow<CorrectPreinterviewBody, { readonly versionNumber: number }>({
    what: 'correct',
    target,
    withReason,
    onClose,
    send: (body) => correctPreinterview(target.row.preinterviewId, body),
    onOk: ({ versionNumber }) => onClose({ kind: 'corrected', versionNumber, at: new Date().toISOString() }),
    onLatest: async (latest, again) => {
      // 範囲・使う／使わないも変わっていることがあるので、項目も読み直す
      const next = await readItems()
      if (next.kind !== 'ok') return 'unread'
      const touched = touchedOnly(rows, inputs) // 触った欄だけを残す。触っていない欄は今の版の値になり、値の変わった欄の確かめは外れる
      const after = diffRows(latest, next.items, limited, {})
      const lost = lostInputText(rows, touched, after)
      const kept = Object.fromEntries(Object.entries(touched).filter(([id]) => after.some((r) => r.id === id)))
      const replaced = after.some((r) => kept[r.id] === undefined && r.before !== (rows.find((x) => x.id === r.id)?.before ?? ''))
      setItems(next)
      setBase(latest)
      setInputs(kept)
      setRanges({})
      setErrors({})
      setConflicted(true)
      const n = latest.versionNumber
      if (!after.some((r) => isChanged(r, kept))) {
        const text = `この予診は、今は第${n}版です。${lost !== '' ? `${lost}あなたの入力は、この予診に残っていません。残す必要があれば、管理者に項目の設定を確かめてください。` : replaced ? 'あなたが直したところは、今の版と同じです。ほかのところは、今の版で変わっています。' : '内容は、あなたの入力と同じです。'}`
        flow.end({ kind: lost !== '' ? 'warning' : 'info', text }, { kind: 'same', text, lost: lost !== '' })
        return 'ended'
      }
      return {
        kind: 'warning',
        text: again
          ? `この予診は、今は第${n}版です。${lost}${lost === '' ? '' : 'ほかの'}入力は残っています。左の「今の版」を確かめ、直っていなければ、もう一度［訂正を記録する］を押してください。`
          : `この予診は、別の画面であなたが先に訂正しています（今は第${n}版）。この訂正はまだ記録していません。${lost}${lost === '' ? '' : 'ほかの'}入力は残っています。左の「今の版」と見比べて、もう一度［訂正を記録する］を押してください。`,
      }
    },
    onRefused: (problem) => {
      const at = (id: string, text: string) => {
        const r = rows.find((x) => x.id === id)
        if (r === undefined) return { kind: 'error' as const, text }
        setErrors({ [id]: { text, input: inputOf(r, inputs) } })
        setFocusOn({ id })
        return null
      }
      const itemId = typeof problem.body.itemId === 'string' ? problem.body.itemId : ''
      const label = labelOf(itemId) ?? (items.kind === 'ok' ? items.items.find((i) => i.itemId === itemId)?.name : undefined) ?? '測定の項目'
      switch (problem.type) {
        case 'out-of-range-unconfirmed': {
          const outside = outOfRangeItems(problem.body).filter((o) => rows.some((r) => r.id === o.itemId))
          if (outside.length === 0) return undefined
          setRanges((c) => ({ ...c, ...Object.fromEntries(outside.map((o) => [o.itemId, { low: o.rangeLow, high: o.rangeHigh }])) }))
          setConfirmed((c) => Object.fromEntries(Object.entries(c).filter(([id]) => !outside.some((o) => o.itemId === id))))
          setFocusOn({ id: outside[0]!.itemId })
          return { kind: 'warning', text: '入力の確かめ：範囲の外の値があります。値を確かめてから、もう一度［訂正を記録する］を押してください。' }
        }
        case 'measured-at-in-future':
          return at(timeId, '今より後の時刻は入れられません。')
        case 'measured-at-outside-service-date':
          return at(timeId, `受付の日（${serviceDateOf(target.row)}）の時刻を入れてください。`)
        case 'measurement-value-invalid': {
          const r = rows.find((x) => x.id === itemId)
          return at(itemId, valueErrorText(label, r?.kind === 'value' ? r.decimalPlaces : 0))
        }
        case 'measurement-unit-mismatch':
          return at(itemId, `${label}の単位が変わっています。［やめる］で閉じて、開き直してください。`)
        case 'measurement-item-unknown':
          return at(itemId, `${label}は、今は使わない項目です。空にしてください。`)
      }
      if (problem.errors.reason !== undefined) return { kind: 'error', text: `訂正の理由：${problem.errors.reason}` }
      if (problem.errors.interview !== undefined) return at(interviewId, problem.errors.interview)
      if (problem.errors.measuredAt !== undefined) return at(timeId, problem.errors.measuredAt)
      if (problem.errors.measurements !== undefined) return { kind: 'error', text: problem.errors.measurements }
      return undefined
    },
  })

  // サーバーが断った欄へフォーカスを移す（区画の外にあれば、見える位置まで送られる）
  useEffect(() => {
    if (focusOn === null) return
    const row = [...(tableRef.current?.querySelectorAll<HTMLElement>('tr[data-row]') ?? [])].find((r) => r.dataset.row === focusOn.id)
    ;(row?.querySelector<HTMLElement>('input[type="checkbox"]') ?? row?.querySelector<HTMLElement>('input, textarea'))?.focus()
  }, [focusOn])
  useEffect(() => {
    if (asking) stayRef.current?.focus()
  }, [asking])

  const { phase, message } = flow
  const locked = phase !== 'edit' || asking
  const cannot = items.kind === 'ok' ? cannotCorrect(rows, inputs, confirmed, reason) : '項目を読み込むと、訂正できます。'
  const dirty = reason !== '' || rows.some((r) => inputOf(r, inputs) !== r.before)
  // 送っている間と、記録できたか分からない間も、結果が分かるまでは入力があるものとする（#1363）
  useUnsavedInput(dirty && phase !== 'ended')

  const change = (r: DiffRow, text: string) => {
    setInputs((c) => ({ ...c, [r.id]: text }))
    setConfirmed((c) => Object.fromEntries(Object.entries(c).filter(([id]) => id !== r.id)))
    setTyping(r.id)
  }
  const back = () => {
    setAsking(false)
    const to = beforeAsk.current
    window.setTimeout(() => to?.focus(), 0)
  }
  const cancel = () => {
    if (asking) back()
    else if (phase === 'edit' && dirty) {
      beforeAsk.current = document.activeElement instanceof HTMLElement ? document.activeElement : null
      setAsking(true)
    } else flow.close()
  }
  const submit = (clicks: number) => {
    if (cannot !== null) return
    flow.submit({ ...editKey(target, base, reason), measuredAt: measuredAtOf(base, rows, inputs), interview: limited ? null : interviewOf(rows, inputs), measurements: measurementsOf(rows, inputs, confirmed) }, clicks)
  }

  const n = base.versionNumber
  const showTable = items.kind === 'ok' && phase !== 'unread'
  const mistaken = '別の患者の予診だったときは、訂正でなく［取消にする］を使ってください。'
  return (
    <Dialog title="予診を訂正する" onCancel={phase === 'sending' || phase === 'resending' ? undefined : cancel} focusTitle>
      <WindowHead
        target={target}
        row={base}
        // 先に訂正されていた後は、知らせの文が長いので、版の案内を省いて表の行を残す（高さ 660。15.3 の3）
        guide={
          <p className={styles.text}>
            {!conflicted && `訂正後の内容を第${n + 1}版として記録します。第${n}版は「訂正済み」として残ります。`}
            {mistaken}
          </p>
        }
      />
      <DialogBody label="今の版と訂正後の内容">
        {items.kind === 'loading' && <p role="status">測定の項目を読み込んでいます…</p>}
        {showTable && (
          <table className={styles.diff} ref={tableRef} aria-label="今の版と訂正後">
            <thead>
              <tr>
                <th scope="col">項目</th>
                <th scope="col">今の版（第{n}版）</th>
                <th scope="col">訂正後（第{n + 1}版）</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => {
                const text = inputOf(r, inputs)
                const refused = errors[r.id]
                return (
                  <DiffTableRow
                    key={r.id}
                    row={r}
                    text={text}
                    locked={locked}
                    changed={isChanged(r, inputs)}
                    cleared={isCleared(r, inputs)}
                    error={refused !== undefined && refused.input === text ? refused.text : typing === r.id ? null : inputError(r, text)}
                    range={typing === r.id ? null : rangeText(r, text)}
                    confirmed={isConfirmed(r, inputs, confirmed)}
                    onChange={(v) => change(r, v)}
                    onLeave={() => setTyping((c) => (c === r.id ? null : c))}
                    onConfirm={(on) => setConfirmed((c) => (on ? { ...c, [r.id]: confirmKey(r, text) } : Object.fromEntries(Object.entries(c).filter(([id]) => id !== r.id))))}
                  />
                )
              })}
            </tbody>
          </table>
        )}
        {showTable && limited && <p className={styles.note}>身長・体重のほかの値と聞き取りは、この画面では扱いません。</p>}
      </DialogBody>
      <div className={styles.head}>
        <ReasonField id={reasonId} label="訂正の理由" value={reason} onChange={setReason} readOnly={locked} maxLength={preinterviewReasonMaxLength} oneLine />
        {/* 知らせが出ている間は省いて、表の行を残す（高さ 660） */}
        {(phase === 'edit' || phase === 'sending') && message === null && !conflicted && !asking && <p className={styles.note}>{reasonCaution}</p>}
      </div>
      <div className={styles.foot}>
        {asking ? (
          <Notice kind="warning">
            記録していない訂正があります。入力を捨てて閉じますか。
            <span className={styles.choices}>
              <Button ref={stayRef} onClick={back}>
                閉じずに戻る
              </Button>
              <Button onClick={flow.leave}>入力を捨てて閉じる</Button>
            </span>
          </Notice>
        ) : (
          <>
            {items.kind === 'failed' && phase === 'edit' && (
              <Notice kind="error">
                {items.text}
                <span className={styles.choices}>
                  <Button
                    onClick={() => {
                      setItems({ kind: 'loading' })
                      void readItems().then((r) => {
                        if (alive.current) setItems(r)
                      })
                    }}
                  >
                    もう一度読み込む
                  </Button>
                </span>
              </Notice>
            )}
            {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
            {showTable && (phase === 'edit' || phase === 'sending') && (cannot !== null ? <DialogCannot>{cannot}</DialogCannot> : <p className={styles.changes}>{changesText(rows, inputs, conflicted ? 1 : 2)}</p>)}
          </>
        )}
      </div>
      {asking ? (
        <DialogActions cancel={<Button disabled>やめる</Button>} action={<Button variant="heavy" disabled>訂正を記録する</Button>} />
      ) : (
        <WindowActions flow={flow} name="訂正を記録する" busyText="訂正を記録しています…" disabled={cannot !== null} onSubmit={submit} onCancel={cancel} />
      )}
    </Dialog>
  )
}

type DiffTableRowProps = {
  readonly row: DiffRow
  readonly text: string
  readonly locked: boolean
  readonly changed: boolean
  readonly cleared: boolean
  readonly error: string | null
  readonly range: string | null
  readonly confirmed: boolean
  readonly onChange: (text: string) => void
  readonly onLeave: () => void
  readonly onConfirm: (on: boolean) => void
}

/** 聞き取りの欄の行の数の見積もり（文の全部を出し、欄の中でスクロールさせない。15.3）。field-sizing の効くブラウザでは中身の高さになる。 */
const interviewLines = (text: string) => Math.max(2, text.split('\n').reduce((n, l) => n + Math.max(1, Math.ceil(l.length / 18)), 0))

/** 訂正の表の1行：項目／今の版／訂正後。 */
function DiffTableRow({ row, text, locked, changed, cleared, error, range, confirmed, onChange, onLeave, onConfirm }: DiffTableRowProps) {
  const common = { label: `${row.label}（訂正後）`, labelHidden: true, value: text, readOnly: locked, error, onBlur: onLeave }
  const unit = row.kind === 'value' ? unitLabels[row.unit] : null
  const mark = changed ? <span className={styles.mark}>{cleared ? '値をなくす' : '変更あり'}</span> : null
  return (
    <tr data-row={row.id} className={[changed ? styles.changed : '', row.kind === 'interview' ? styles.top : ''].filter(Boolean).join(' ') || undefined}>
      <th scope="row">{row.label}</th>
      <td className={row.kind === 'interview' ? styles.pre : undefined}>
        {row.before === '' ? <span className={styles.muted}>記録なし</span> : row.kind === 'time' ? <At>{row.before}</At> : unit === null ? row.before : `${row.before} ${unit}`}
      </td>
      <td>
        {row.kind === 'interview' ? (
          <>
            <TextArea {...common} fill className={styles.interview} rows={interviewLines(text)} onChange={(e) => onChange(e.target.value)} />
            {mark}
          </>
        ) : (
          <div className={styles.input}>
            <TextField {...common} type="text" inputMode={row.kind === 'value' ? 'decimal' : undefined} autoComplete="off" numeric className={styles.value} unit={unit ?? '24時間制'} onChange={(e) => onChange(e.target.value)} />
            {mark}
          </div>
        )}
        {row.kind === 'value' && !row.active && <p className={styles.note}>今は使わない項目です。空にして記録すると、入れ直せません。</p>}
        {range !== null && (
          <div className={styles.check} role="group" aria-label={`${row.label}の入力の確かめ`}>
            <span>
              <b>入力の確かめ</b>　{range}
            </span>
            <label>
              <input type="checkbox" checked={confirmed} disabled={locked} onChange={(e) => onConfirm(e.target.checked)} />
              この値を確かめた
            </label>
          </div>
        )}
      </td>
    </tr>
  )
}

// ---- 取消の窓 ----

/** 別の患者の予診だったときの案内（受付の日が本日か前の日かで分ける。15.4）。 */
function MistakenGuide({ todays, limited, unknown }: { todays: boolean; limited: boolean; unknown: boolean }) {
  const mistype = unknown ? '' : '打ち間違いは［訂正する］で直せます。' // 取消が届いていれば、訂正できない
  if (!todays)
    return (
      <p className={styles.text}>
        {mistype}
        <b>前の日の受付には、新しく記録できません。別の患者の予診だったときも、正しい患者の本日の受付に入れないでください</b>（今日の値として読まれます）。残す必要があれば、医師に伝えてください。
      </p>
    )
  return (
    <p className={styles.text}>
      {mistype}
      <b>{limited ? '別の患者の予診だったときは、取消の後、正しい患者の身長・体重の記録を、看護師か医師に頼んでください' : '別の患者の予診だったときは、取消の後、正しい患者の本日の受付を開いて、新しく記録してください'}</b>
      （値は写りません）。
    </p>
  )
}

export function VoidPreinterviewDialog({ target, limited, withReason, onClose }: WindowProps) {
  const reasonId = useId()
  const [base, setBase] = useState(target.row)
  const [reason, setReason] = useState('')
  const [todays] = useState(() => isTodays(target.row)) // 窓を開いたときの日付で決める
  const flow = useEditFlow<VoidPreinterviewBody, { readonly voidedAt: string }>({
    what: 'void',
    target,
    withReason,
    onClose,
    send: (body) => voidPreinterview(target.row.preinterviewId, body),
    onOk: ({ voidedAt }) => onClose({ kind: 'voided', at: voidedAt }),
    onLatest: (latest, again) => {
      setBase(latest)
      return {
        kind: 'warning',
        text: `この予診は、開いた後に訂正されています（今は第${latest.versionNumber}版）。${again ? 'まだ有効な予診です。' : 'まだ取消していません。'}内容を確かめて、もう一度［取消にする］を押してください。`,
      }
    },
    onRefused: (problem) => (problem.errors.reason !== undefined ? { kind: 'error', text: `取消の理由：${problem.errors.reason}` } : undefined),
  })
  const { phase, message } = flow
  const blank = reason.trim() === ''
  // 結果が分からない間は、要らない文を出さず、内容の区画に行を残す（高さ 660。15.4）
  const unknown = phase === 'unknown' || phase === 'resending'
  return (
    <Dialog title="予診を取消にする" onCancel={phase === 'sending' || phase === 'resending' ? undefined : flow.close} focusTitle>
      <WindowHead
        target={target}
        row={base}
        guide={
          <p className={styles.text}>
            次の予診を取消にします。<b>元に戻せません。</b>予診は「取消」の印と理由を付けて残ります。{!unknown && '受付の状態は変わりません。'}
          </p>
        }
      />
      <DialogBody label="取消にする予診の内容">
        {phase !== 'unread' && phase !== 'rereading' && (
          <div className={styles.content}>
            <p>
              測った日時 <At>{formatDateTime(base.measuredAt)}</At>
            </p>
            <PreinterviewContent row={base} />
          </div>
        )}
      </DialogBody>
      <MistakenGuide todays={todays} limited={limited} unknown={unknown} />
      <div className={styles.head}>
        <ReasonField id={reasonId} label="取消の理由" value={reason} onChange={setReason} readOnly={phase !== 'edit'} maxLength={preinterviewReasonMaxLength} oneLine />
        {!unknown && <p className={styles.note}>{reasonCaution}</p>}
      </div>
      {(message !== null || (blank && phase === 'edit')) && (
        <div className={styles.foot}>
          {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
          {blank && phase === 'edit' && <DialogCannot>理由を入れると［取消にする］を押せます。</DialogCannot>}
        </div>
      )}
      <WindowActions flow={flow} name="取消にする" busyText="取消しています…" disabled={blank} onSubmit={(clicks) => flow.submit(editKey(target, base, reason), clicks)} onCancel={flow.close} />
    </Dialog>
  )
}

// ---- 版の窓 ----

type Versions = { readonly kind: 'loading' } | { readonly kind: 'failed'; readonly text: string } | { readonly kind: 'ok'; readonly rows: readonly PreinterviewRow[] }

/** 版の状態の文（新しい順の i 番目）。 */
function versionText(rows: readonly PreinterviewRow[], i: number): string {
  const n = rows[i]!.versionNumber
  if (i === 0) return `第${n}版　最新${n >= 2 ? '（訂正あり）' : ''}`
  return `第${n}版　訂正済み（第${rows[i - 1]!.versionNumber}版に置き換え）`
}

/** 版の窓（読むだけ。15.5）。新しい版から並べ、訂正の理由も出す。 */
export function PreinterviewVersionsDialog({ target, limited, withReason, onClose }: WindowProps) {
  const failure = useFailureText()
  const [state, setState] = useState<Versions>({ kind: 'loading' })
  const [round, setRound] = useState(0)
  const { row, patientId, encounterId } = target
  useEffect(() => {
    let live = true
    withReason((reason) => fetchPreinterviewVersions(row.preinterviewId, encounterId, patientId, reason))
      .then((r) => {
        if (!live) return
        // 開いた札の患者・予診の版でなければ出さない（15.7 の4）
        if (!r.ok || r.value.patientId !== patientId || r.value.preinterviewId !== row.preinterviewId) setState({ kind: 'failed', text: '予診を読み込めませんでした。' })
        else setState({ kind: 'ok', rows: [...r.value.versions].sort((a, b) => b.versionNumber - a.versionNumber) })
      })
      .catch((error: unknown) => {
        if (!live) return
        setState({ kind: 'failed', text: error instanceof ReasonDeclinedError ? '予診を読み込めませんでした。この患者を開く理由を選ぶと読めます。' : failure(error, '予診を読み込めませんでした') })
      })
    return () => {
      live = false
    }
  }, [row.preinterviewId, encounterId, patientId, withReason, failure, round])
  const close = () => onClose({ kind: 'close' })
  const voiding = state.kind === 'ok' ? (state.rows[0]?.voiding ?? null) : null
  return (
    <Dialog title="予診の版" onCancel={close} focusTitle>
      <WindowHead target={target} row={null} />
      <DialogBody label="予診の版（新しい順）">
        {state.kind === 'loading' && <p role="status">予診の版を読み込んでいます…</p>}
        {state.kind === 'ok' && (
          <div className={styles.versions}>
            {voiding !== null && (
              <p className={styles.band}>
                取消した予診です。有効な予診ではありません（取消：{staffName(voiding.voidedBy)} <At>{formatDateTime(voiding.voidedAt)}</At>
                {voiding.reason !== null && `　理由：${voiding.reason}`}）
              </p>
            )}
            {state.rows.map((v, i) => (
              <article key={v.versionId} className={i > 0 || voiding !== null ? `${styles.version} ${styles.old}` : styles.version}>
                <h3 className={styles.band}>{versionText(state.rows, i)}</h3>
                <PreinterviewContent row={v} />
                {v.correctionReason !== null && <p className={styles.pre}>訂正の理由：{v.correctionReason}</p>}
                <RecordedLine row={v} measured />
              </article>
            ))}
            {(limited || state.rows.some((v) => v.withheld)) && <p className={styles.note}>訂正の理由と、身長・体重のほかの内容は、この画面では出しません。</p>}
          </div>
        )}
      </DialogBody>
      {state.kind === 'failed' && state.text !== '' && (
        <div className={styles.foot}>
          <Notice kind="error">{state.text}</Notice>
        </div>
      )}
      <DialogActions
        cancel={<Button onClick={close}>閉じる</Button>}
        action={
          state.kind === 'failed' ? (
            <Button
              onClick={() => {
                setState({ kind: 'loading' })
                setRound((c) => c + 1)
              }}
            >
              もう一度読み込む
            </Button>
          ) : null
        }
      />
    </Dialog>
  )
}
