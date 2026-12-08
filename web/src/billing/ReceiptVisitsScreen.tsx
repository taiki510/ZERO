// 画面L1：レセコンの受付の一覧（docs/specs/billing-link-m3-ui.md 3節）。持ち主の設定が receipt_system の医療機関で、医事職員が使う。
// 患者を開かずに見る一覧で、行を選んで［照らし合わせる］（Enter）を押したときに初めて患者を開く（受付一覧 R1 と同じ考え）。
// 並びはレセコンの受付時刻の順で、要対応を上に寄せない。読み直した後に選ぶ行は、行の位置でなくレセコンの受付の識別子で選び直す。
// レセコンから毎回読むので、見出しに読んだ時刻を出し、読めなかった（503）ときは空の一覧と別の見た目にする。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, formatDate, formatPatientNumber } from '../patients/format'
import { Notice } from '../patients/ui'
import { formatServiceDate } from '../reception/format'
import { identityCell, receiptAttentionSummary, receiptDepartmentText, receiptPhysicianText, receiptRowText, todayIso, zeroEncounterCell } from './receiptFormat'
import { fetchReceiptVisits, type ReceiptVisitList, type ReceiptVisitRow } from './receiptVisitsApi'

type Props = {
  /** 初めに出す日（YYYY-MM-DD）。画面L2 から戻ったときは同じ日。 */
  initialDate?: string | null
  /** 初めに選ぶ行（レセコンの受付の識別子）。画面L2 から戻ったとき。 */
  initialSelect?: string | null
  /** ［照らし合わせる］：行の患者を開いて画面L2 を出す（患者の対応がない行は、患者を閉じて形C）。 */
  onMatch: (row: ReceiptVisitRow, date: string) => void
  /** ［結び付いた受付の会計連携を開く］（同じ患者のときだけ）。 */
  onOpenBilling: (row: ReceiptVisitRow) => void
}

type Load = { kind: 'loading' } | { kind: 'ok'; at: string } | { kind: 'failed'; message: string; at: string | null } | { kind: 'notUsed' }


function nowText(): string {
  return new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', hour: '2-digit', minute: '2-digit', hour12: false }).format(new Date())
}


export function ReceiptVisitsScreen({ initialDate = null, initialSelect = null, onMatch, onOpenBilling }: Props) {
  const env = useContext(PatientsEnvContext)
  const today = todayIso()
  const [date, setDate] = useState(initialDate ?? today)
  const [dateInput, setDateInput] = useState(initialDate ?? today)
  const [dateError, setDateError] = useState<string | null>(null)
  const [list, setList] = useState<ReceiptVisitList | null>(null)
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const [selectedRef, setSelectedRef] = useState<string | null>(null)
  const [missing, setMissing] = useState(false)
  const [request, setRequest] = useState<{ n: number; select: string | null }>({ n: 0, select: initialSelect })
  const [focusTarget, setFocusTarget] = useState<{ ref: string; n: number } | null>(null)
  const rowRefs = useRef(new Map<string, HTMLTableRowElement>())
  const selectedNow = useRef<string | null>(null)
  useEffect(() => {
    selectedNow.current = selectedRef
  }, [selectedRef])

  const reload = useCallback(() => {
    setLoad({ kind: 'loading' })
    setRequest((r) => ({ n: r.n + 1, select: selectedNow.current }))
  }, [])

  useEffect(() => {
    let live = true
    fetchReceiptVisits(date)
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          const p = r.problem
          if (p.status === 409 && p.type === 'receipt-visit-link-not-used') {
            setList(null)
            setLoad({ kind: 'notUsed' })
            return
          }
          setLoad({
            kind: 'failed',
            at: null,
            message:
              p.status === 503
                ? 'レセコンから受付を読めませんでした。レセコンが動いているか確かめ、［一覧を読み直す］を押してください。'
                : p.status === 400
                  ? (p.errors.date ?? '日付を確かめてください。')
                  : 'レセコンの受付を読み込めませんでした。時間をおいて、［一覧を読み直す］を押してください。',
          })
          setList(null)
          return
        }
        const wanted = request.select
        const found = wanted !== null && r.value.items.some((i) => i.externalVisitRef === wanted)
        // 読み直した後は、識別子で選び直す。前に選んでいた行がなければ、どの行も選ばない（別の患者の行を選んだまま Enter を押さない。3節）。
        const chosen = found ? wanted : wanted !== null ? null : (r.value.items[0]?.externalVisitRef ?? null)
        setMissing(wanted !== null && !found)
        setList(r.value)
        setLoad({ kind: 'ok', at: nowText() })
        setSelectedRef(chosen)
        if (chosen !== null) setFocusTarget({ ref: chosen, n: request.n })
      })
      .catch((e: unknown) => {
        if (!live) return
        if (e instanceof UnauthorizedError) {
          env.onUnauthorized()
          return
        }
        if (e instanceof ForbiddenError) {
          env.onForbidden()
          setLoad({ kind: 'failed', at: null, message: 'この画面を使う権限がありません。必要なら管理者に頼んでください。' })
          return
        }
        setList(null)
        setLoad({
          kind: 'failed',
          at: null,
          message:
            e instanceof NetworkError
              ? 'レセコンの受付を読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください。'
              : 'レセコンの受付を読み込めませんでした。時間をおいて、［一覧を読み直す］を押してください。',
        })
      })
    return () => {
      live = false
    }
  }, [date, request, env])

  useLayoutEffect(() => {
    if (focusTarget !== null) rowRefs.current.get(focusTarget.ref)?.focus()
  }, [focusTarget])

  if (load.kind === 'notUsed') {
    return (
      <section aria-labelledby="receipt-visits-title">
        <h1 id="receipt-visits-title">レセコンの受付</h1>
        <Notice kind="info">この医療機関は、ZERO で受付を持つ設定です。この画面は使いません。</Notice>
      </section>
    )
  }

  const items = list?.items ?? []
  const selected = items.find((i) => i.externalVisitRef === selectedRef) ?? null
  const busy = load.kind === 'loading'
  const isToday = date === today

  const select = (index: number) => {
    const row = items[Math.max(0, Math.min(items.length - 1, index))]
    if (row === undefined) return
    setSelectedRef(row.externalVisitRef)
    setMissing(false)
    rowRefs.current.get(row.externalVisitRef)?.focus()
  }

  const changeDate = () => {
    const text = dateInput.trim()
    if (!/^\d{4}-\d{2}-\d{2}$/.test(text)) {
      setDateError('日付を選んでください')
      return
    }
    if (text > today) {
      setDateError('未来の日は選べません')
      return
    }
    setDateError(null)
    setLoad({ kind: 'loading' })
    setDate(text)
    setRequest((r) => ({ n: r.n + 1, select: null }))
  }

  const linkedSamePatient = (row: ReceiptVisitRow) => row.linkedEncounterId !== null && !row.linkedToOtherPatient && row.zeroPatient !== null

  return (
    <section aria-labelledby="receipt-visits-title">
      <div className="reception-head">
        <h1 id="receipt-visits-title">レセコンの受付</h1>
        <span>
          {formatServiceDate(date)}
          {!isToday && '（過去の日）'}
          {list !== null && `　受付 ${items.length}件`}
        </span>
        <span role="status" className="reception-asof">
          {busy ? 'レセコンから読み込んでいます…' : load.kind === 'ok' ? `${load.at} 時点の内容（レセコンから読んだ時刻）` : ''}
        </span>
        <button type="button" onClick={reload} disabled={busy}>
          一覧を読み直す
        </button>
      </div>
      <div className="form-row">
        <label htmlFor="receipt-visits-date">日付</label>
        <input id="receipt-visits-date" type="date" max={today} value={dateInput} onChange={(e) => setDateInput(e.target.value)} />
        <button type="button" onClick={changeDate} disabled={busy}>
          日付を変える
        </button>
        {dateError !== null && <span className="field-error">{dateError}</span>}
      </div>
      {list !== null && load.kind === 'ok' && <p className="reception-attention">{receiptAttentionSummary(items)}</p>}
      {missing && <Notice kind="warning">前に選んでいた受付が一覧にありません（レセコンで取り消されたかもしれません）。</Notice>}
      {load.kind === 'failed' && <Notice kind="error">{load.message}</Notice>}
      {list === null && busy && <p role="status">レセコンの受付を読み込んでいます…（レセコンに問い合わせています）</p>}
      {list !== null && items.length === 0 && load.kind === 'ok' && <p>{formatServiceDate(date)} のレセコンの受付はありません。</p>}
      {items.length > 0 && (
        <div className="table-scroll reception-scroll">
          <table className="patient-table reception-table">
            <caption className="visually-hidden">レセコンの受付（受付時刻の順）。↑↓ で行を選び、Enter で照らし合わせます</caption>
            <thead>
              <tr>
                <th scope="col">受付</th>
                <th scope="col">患者番号</th>
                <th scope="col">レセコンの患者（カナ／生年月日）</th>
                <th scope="col">診療科</th>
                <th scope="col">担当医（レセコン）</th>
                <th scope="col">ZERO の患者</th>
                <th scope="col">照らし合わせ</th>
                <th scope="col">ZERO の受付</th>
              </tr>
            </thead>
            <tbody>
              {items.map((row, index) => {
                const isSelected = row.externalVisitRef === selectedRef
                const identity = identityCell(row)
                const encounter = zeroEncounterCell(row, isToday)
                const zp = row.zeroPatient
                const marks = zp === null ? [] : [zp.hasSameKana ? '同じ読みの患者あり' : null, zp.hasActiveIdentityLink ? '同一人物の疑い' : null].filter((m) => m !== null)
                return (
                  <tr
                    key={row.externalVisitRef}
                    ref={(el) => {
                      if (el === null) rowRefs.current.delete(row.externalVisitRef)
                      else rowRefs.current.set(row.externalVisitRef, el)
                    }}
                    tabIndex={isSelected || (selectedRef === null && index === 0) ? 0 : -1}
                    aria-selected={isSelected}
                    aria-label={receiptRowText(row)}
                    className={`selectable-row${isSelected ? ' selected-row' : ''}`}
                    onClick={() => setSelectedRef(row.externalVisitRef)}
                    onFocus={() => setSelectedRef(row.externalVisitRef)}
                    onKeyDown={(e) => {
                      if (e.key === 'ArrowDown') {
                        e.preventDefault()
                        select(index + 1)
                      } else if (e.key === 'ArrowUp') {
                        e.preventDefault()
                        select(index - 1)
                      } else if (e.key === 'Enter' && e.target === e.currentTarget && !busy) {
                        e.preventDefault()
                        if (linkedSamePatient(row)) onOpenBilling(row)
                        else if (row.linkedEncounterId === null && !row.linkedToOtherPatient) onMatch(row, date)
                      }
                    }}
                  >
                    <td className="nowrap">{row.visitTime ?? '―'}</td>
                    <td className="nowrap">
                      <span className="patient-number">{row.externalPatientNumber}</span>
                    </td>
                    <td className="nowrap">
                      {row.receiptIdentity.nameKana ?? '（なし）'}／{row.receiptIdentity.birthDate === null ? '（なし）' : formatDate(row.receiptIdentity.birthDate)}
                    </td>
                    <td className="nowrap">{receiptDepartmentText(row)}</td>
                    <td className="nowrap">{receiptPhysicianText(row)}</td>
                    <td className="nowrap">
                      {zp === null ? (
                        '対応なし'
                      ) : (
                        <>
                          {formatPatientNumber(zp.patientNumber)} {zp.name}（{zp.nameKana}）{formatBirth(zp.birthDate)}
                          {marks.length > 0 && <span className="row-marks">{marks.join('／')}</span>}
                        </>
                      )}
                    </td>
                    <td className={identity.attention ? 'billing-attention' : undefined}>{identity.text}</td>
                    <td className={encounter.attention ? 'billing-attention' : undefined}>{encounter.text}</td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      )}
      {selected !== null && (
        <section aria-label="選んだ行の操作" className="selected-band">
          <p className="selected-band-identity">
            選んだ行：レセコンの受付 {receiptRowText(selected)}
            {selected.zeroPatient !== null && `　ZERO の患者：${formatPatientNumber(selected.zeroPatient.patientNumber)} ${selected.zeroPatient.name}`}
          </p>
          <div className="form-actions">
            {linkedSamePatient(selected) ? (
              <button type="button" disabled={busy} onClick={() => onOpenBilling(selected)}>
                結び付いた受付の会計連携を開く
              </button>
            ) : selected.linkedToOtherPatient ? (
              <span className="field-hint">この行には操作がありません。管理者に知らせてください。</span>
            ) : (
              <button type="button" disabled={busy} onClick={() => onMatch(selected, date)}>
                照らし合わせる
              </button>
            )}
          </div>
        </section>
      )}
    </section>
  )
}
