// 予診の面（docs/specs/preinterview.md、#531）。受付の予診を読み、記録できる職員には入力の欄を出す。
// 診察画面（画面X）では読むだけ、看護師の予診の画面では入力もする。画面の細部は画面設計担当の確認の前の仮の形（preinterview.md 15節は未記入）。
// 決まり（15節の「必ず入れること」）：単位は欄の横に文字で出して選ばせない／範囲の外は「入力の確かめ」で「異常」「高値」と書かず、保存した後に印を付けない／
// 測った日時と記録した日時を見分けられるように出す／管理栄養士には身長・体重だけを出し「ない」と読ませない。
import { useEffect, useRef, useState } from 'react'
import { staffName } from '../patients/api'
import { useFailureText } from '../patients/env'
import type { PatientId } from '../patients/patientId'
import { formatDateTime, fromClinicInputValue, Notice, toClinicInputValue } from '../ui'
import { useStatusLabels } from '../reception/statusLabelsContext'
import {
  fetchMeasurementItems,
  fetchPreinterviews,
  measurementText,
  measurementInputs,
  outOfRangeItems,
  recordPreinterview,
  unitLabels,
  type MeasurementItem,
  type OutOfRangeAnswer,
  type PreinterviewRow,
} from './preinterview'

const professionText = { physician: '医師', nurse: '看護師', dietitian: '管理栄養士' } as const

/** 予診1件の表示（受付ごとの面と時系列で共通）。比較の印・計算値を付けない（REQ-106 の6・7）。 */
export function PreinterviewView({ row, heading }: { row: PreinterviewRow; heading: string }) {
  return (
    <article className={row.voiding !== null ? 'finalized-record voided' : 'finalized-record'} data-preinterview-id={row.preinterviewId} data-version-id={row.versionId}>
      <h3>
        {heading}
        {row.versionNumber >= 2 && <span className="history-status">　訂正あり（第{row.versionNumber}版）</span>}
        {row.voiding !== null && (
          <span className="history-status">
            　取消（{staffName(row.voiding.voidedBy)} {formatDateTime(row.voiding.voidedAt)}
            {row.voiding.reason !== null && `　理由：${row.voiding.reason}`}）
          </span>
        )}
      </h3>
      <p>
        測った日時 {formatDateTime(row.measuredAt)}　記録した日時 {formatDateTime(row.recordedAt)}　記録した職員：{staffName(row.recordedBy)}（{professionText[row.profession]}）
      </p>
      {row.measurements.length > 0 && (
        <ul className="preinterview-measurements">
          {row.measurements.map((m) => (
            <li key={m.measurementId}>{measurementText(m)}</li>
          ))}
        </ul>
      )}
      {row.interview !== null && <p className="preinterview-interview">聞き取り：{row.interview}</p>}
      {row.withheld && <p className="field-hint">この予診の一部（身長・体重のほか）は、あなたの職種では出ません。</p>}
    </article>
  )
}

type Props = {
  readonly encounterId: string
  readonly patientId: PatientId
  readonly accessReason: string | null
  /** 入力の欄を出すか（看護師の予診の画面。診察画面では読むだけ）。 */
  readonly canRecord: boolean
  /** 記録した後（受付の状態が変わったことを呼ぶ側に知らせる）。 */
  readonly onRecorded?: () => void
}

type Loaded = { kind: 'loading' } | { kind: 'failed'; message: string } | { kind: 'ok'; rows: readonly PreinterviewRow[] }

/** datetime-local の欄の値（日本時間。端末の時間帯で出さない。UW-4-2、#664）。 */
function localNow(): string {
  return toClinicInputValue(new Date()) ?? ''
}

/** 受付の予診の面。 */
export function PreinterviewPanel({ encounterId, patientId, accessReason, canRecord, onRecorded }: Props) {
  const statusLabels = useStatusLabels()
  const failure = useFailureText()
  const [loaded, setLoaded] = useState<Loaded>({ kind: 'loading' })
  const [items, setItems] = useState<readonly MeasurementItem[] | null>(null)
  const [values, setValues] = useState<Record<string, string>>({})
  const [interview, setInterview] = useState('')
  const [measuredAt, setMeasuredAt] = useState(localNow)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<{ kind: 'error' | 'success' | 'warning'; text: string } | null>(null)
  /** 範囲の外で確かめを求められた項目（422 の応答。どの入力についての答えかを、送った入力の文字と一緒に持つ。lessons「画面」）。 */
  const [outOfRange, setOutOfRange] = useState<OutOfRangeAnswer[]>([])
  const requestId = useRef<string>(crypto.randomUUID())

  /** 読み直しの求め（記録した後に進める）。応答は、頼んだときの受付・患者の回にだけ当てる（live。lessons「画面」）。 */
  const [round, setRound] = useState(0)
  useEffect(() => {
    let live = true
    fetchPreinterviews(encounterId, patientId, accessReason)
      .then((r) => {
        if (!live) return
        if (!r.ok || r.value.patientId !== patientId || r.value.encounterId !== encounterId) {
          const mismatch = !r.ok ? r.problem.status === 409 : true
          setLoaded({ kind: 'failed', message: mismatch ? '開いている患者・受付と予診が合いません。受付一覧から開き直してください。' : '予診を読めませんでした。' })
          return
        }
        setLoaded({ kind: 'ok', rows: r.value.preinterviews })
      })
      .catch((error: unknown) => {
        if (live) setLoaded({ kind: 'failed', message: failure(error, '予診を読めませんでした') })
      })
    return () => {
      live = false
    }
  }, [encounterId, patientId, accessReason, failure, round])

  useEffect(() => {
    if (!canRecord) return
    void fetchMeasurementItems()
      .then((r) => setItems(r.ok ? r.value : []))
      .catch(() => setItems([]))
  }, [canRecord])

  const changeValue = (itemId: string, text: string) => {
    setValues((v) => ({ ...v, [itemId]: text }))
    // 測定値が変わったら、前の 422 の答えはすべて出さない（確かめのボタンも消える）。改めて［予診を記録する］で送り、範囲の外の値をサーバーに示させる
    // （#593 のコードのレビュー必須3。答えの残った項目があるままだと、示していない値まで「確かめた」で送りうる）。
    setOutOfRange([])
    requestId.current = crypto.randomUUID()
  }

  const save = async (confirm: boolean) => {
    if (items === null) return
    const filled = items.filter((i) => (values[i.itemId] ?? '').trim() !== '')
    const bad = filled.find((i) => !/^\d{1,6}(\.\d{1,2})?$/.test((values[i.itemId] ?? '').trim()))
    if (bad !== undefined) {
      setMessage({ kind: 'error', text: `${bad.name}の値が正しくありません（0以上の数字。小数は${bad.decimalPlaces}桁まで）。` })
      return
    }
    // 欄の値は日本時間として読む（欄に出した時刻と同じ時間帯。端末の時間帯で読まない）。
    const tokyoAt = fromClinicInputValue(measuredAt)
    const at = new Date(tokyoAt ?? '')
    if (tokyoAt === null || Number.isNaN(at.getTime())) {
      setMessage({ kind: 'error', text: '測った日時が正しくありません。' })
      return
    }
    setBusy(true)
    setMessage(null)
    try {
      const r = await recordPreinterview(encounterId, {
        requestId: requestId.current,
        patientId,
        measuredAt: at.toISOString(),
        interview: interview.trim() === '' ? null : interview,
        measurements: measurementInputs(filled, values, confirm ? outOfRange : [], confirm),
      })
      if (r.ok) {
        setValues({})
        setInterview('')
        setOutOfRange([])
        setMeasuredAt(localNow())
        requestId.current = crypto.randomUUID()
        setMessage({ kind: 'success', text: `予診を記録しました。受付の状態：${statusLabels[r.value.encounterStatus]}` })
        setRound((n) => n + 1)
        onRecorded?.()
        return
      }
      if (r.problem.status === 422 && r.problem.type === 'out-of-range-unconfirmed') {
        setOutOfRange(outOfRangeItems(r.problem.body).map((o) => ({ ...o, input: (values[o.itemId] ?? '').trim() })))
        setMessage({ kind: 'warning', text: '入力の確かめ：範囲の外の値があります。値を確かめてから保存してください。' })
        return
      }
      const known: Record<string, string> = {
        'preinterview-empty': '測定値か聞き取りを入れてください。',
        'measurement-value-invalid': '測定値が正しくありません（0以上、決まった小数の桁まで）。',
        'measurement-unit-mismatch': '測定の項目の単位が変わっています。画面を開き直してください。',
        'measurement-item-unknown': '使っていない測定の項目があります。画面を開き直してください。',
        'measured-at-in-future': '測った日時が今より先です。',
        'measured-at-outside-service-date': '測った日時が受付の日と違います。',
        'preinterview-context-mismatch': '開いている患者・受付と違います。受付一覧から開き直してください。',
        'encounter-cancelled': '取り消された受付です。',
      }
      setMessage({ kind: 'error', text: known[r.problem.type] ?? '予診を記録できませんでした。' })
    } catch (error) {
      setMessage({ kind: 'error', text: failure(error, '予診を記録できませんでした') })
    } finally {
      setBusy(false)
    }
  }

  return (
    <section aria-label="予診" className="preinterview-panel">
      <h2>予診</h2>
      {loaded.kind === 'loading' && <p role="status">予診を読み込んでいます…</p>}
      {loaded.kind === 'failed' && <Notice kind="error">{loaded.message}</Notice>}
      {loaded.kind === 'ok' &&
        (loaded.rows.length === 0 ? (
          <p>この受付の予診はまだありません。</p>
        ) : (
          <ol className="history-list" aria-label="この受付の予診（測った日時の順）">
            {loaded.rows.map((row) => (
              <li key={row.versionId}>
                <PreinterviewView row={row} heading={`予診（測った日時 ${formatDateTime(row.measuredAt)}）`} />
              </li>
            ))}
          </ol>
        ))}
      {canRecord && items !== null && (
        <form
          aria-label="予診を記録する"
          onSubmit={(e) => {
            e.preventDefault()
            void save(false)
          }}
        >
          {items.length === 0 && <p className="field-hint">測定の項目が設定されていません。管理者に設定を頼んでください（聞き取りだけを記録できます）。</p>}
          <div className="preinterview-fields">
            {items.map((i) => {
              const answer = outOfRange.find((o) => o.itemId === i.itemId)
              return (
                <label key={i.itemId} className="preinterview-field">
                  <span>{i.name}</span>
                  <input
                    inputMode="decimal"
                    value={values[i.itemId] ?? ''}
                    onChange={(e) => changeValue(i.itemId, e.target.value)}
                    aria-describedby={answer !== undefined ? `oor-${i.itemId}` : undefined}
                  />
                  <span className="unit">{unitLabels[i.unit]}</span>
                  {answer !== undefined && (
                    <span id={`oor-${i.itemId}`} className="field-hint">
                      入力の確かめ：範囲（{answer.rangeLow}〜{answer.rangeHigh}）の外です。値を確かめてください
                    </span>
                  )}
                </label>
              )
            })}
          </div>
          <label>
            聞き取り
            <textarea value={interview} maxLength={2000} rows={3} onChange={(e) => setInterview(e.target.value)} />
          </label>
          <label>
            測った日時
            <input type="datetime-local" value={measuredAt} onChange={(e) => setMeasuredAt(e.target.value)} />
          </label>
          {message !== null && <Notice kind={message.kind === 'success' ? 'info' : message.kind === 'warning' ? 'warning' : 'error'}>{message.text}</Notice>}
          <div className="form-actions">
            <button type="submit" disabled={busy}>
              予診を記録する
            </button>
            {outOfRange.length > 0 && (
              <button type="button" disabled={busy} onClick={() => void save(true)}>
                値を確かめたので保存する
              </button>
            )}
          </div>
        </form>
      )}
    </section>
  )
}
