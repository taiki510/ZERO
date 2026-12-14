// 画面R1：受付一覧（docs/specs/visit-flow.md 14.3節）と、画面R3：受付を取り消す（14.5節）。
// 一覧は今日の受付だけ。自動の反映はしない（#244 に入れない）。読み直すのは、開いたとき・［一覧を読み直す］・取り消した後。
// 行ごとにボタンを並べず、選んだ行の患者を「選んだ行の操作の帯」に大きく出してから操作させる（隣の行を押す誤りを防ぐ。UI-2-6）。
// 出し分けは表示の補助で、許可の判断はサーバーが行う（ADR-0005）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { useHasPermission } from '../auth/permissions'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError } from '../patients/api'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { PatientsEnvContext, useFailureText } from '../patients/env'
import { formatBirth, formatPatientNumber, sexLabels } from '../patients/format'
import { Dialog, Mark, Notice, PatientNumber } from '../ui'
import { cancelEncounter, fetchEncounters, type EncounterList, type EncounterRow } from './api'
import { InsuranceDialog } from './InsuranceDialog'
import { eligibilityLabels } from './insuranceApi'
import {
  attentionSummary,
  billingCell,
  billingFilterLabels,
  cancelHint,
  canCancelEncounter,
  formatServiceDate,
  formatTime,
  matchesBillingFilter,
  statusLabels,
  visitKindLabels,
  waitingText,
  type BillingFilter,
} from './format'

const PERM = {
  manage: 'appointment.manage',
  read: 'patient.basic.read',
  exam: 'record.physician.write',
  billing: 'billing.operate.view',
  /** 予診を記録する（看護師。#531。医師は診察画面で読む） */
  preinterview: 'preinterview.record',
} as const

type Props = {
  /** 行の患者を開く（patients-ui.md 2.2 の口。経路ごとに別の作りにしない）。 */
  onOpenPatient: (row: EncounterRow) => void
  /** ［受付を作る（患者を探す）］：患者を探す画面を開く（F2 と同じ）。 */
  onSearch: () => void
  /** ［診察画面を開く］（医師。14.3節）：行の患者を開いてから、その受付の診察画面（画面X）を開く。 */
  onOpenExam: (row: EncounterRow) => void
  /** ［会計連携を開く］（14.3節）：行の患者を開いてから、その受付の会計連携（画面B）を開く。 */
  onOpenBilling: (row: EncounterRow) => void
  /** ［予診を開く］（看護師。#531）：行の患者を開いてから、その受付の予診の面を開く。 */
  onOpenPreinterview?: (row: EncounterRow) => void
  /** 開いたときに選ぶ受付（予約一覧の［受付一覧で見る］。appointments.md 13.4）。 */
  initialSelect?: string | null
}

type Load = { kind: 'loading' } | { kind: 'ok' } | { kind: 'failed'; message: string }

function physicianName(row: EncounterRow): string {
  return row.attendingPhysician.displayName ?? '（名前のない職員）'
}

/** 選んだ行・ダイアログの見出しに出す、患者と受付の文。 */
function rowIdentity(row: EncounterRow): string {
  return `患者ID ${formatPatientNumber(row.patientNumber)}  ${row.name}（${row.nameKana}）`
}

export function ReceptionListScreen({ onOpenPatient, onSearch, onOpenExam, onOpenBilling, onOpenPreinterview, initialSelect = null }: Props) {
  const canManage = useHasPermission(PERM.manage)
  const canExam = useHasPermission(PERM.exam)
  const canBilling = useHasPermission(PERM.billing)
  const canPreinterview = useHasPermission(PERM.preinterview) && onOpenPreinterview !== undefined
  const canOpen = useHasPermission(PERM.read)
  const env = useContext(PatientsEnvContext)
  const [list, setList] = useState<EncounterList | null>(null)
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const [selectedId, setSelectedId] = useState<string | null>(null)
  /**
   * 会計連携の絞り込み（billing-link-m3-ui.md 6.3）。画面の中だけで絞り、API は変えない。タブの中に持ち、読み直しでは保つ。
   * 画面を開き直したら「すべて」に戻す（この部品を作り直すので、初めの値に戻る）。
   */
  const [filter, setFilter] = useState<BillingFilter>('all')
  const [cancelTarget, setCancelTarget] = useState<EncounterRow | null>(null)
  const [insuranceTarget, setInsuranceTarget] = useState<EncounterRow | null>(null)
  const [done, setDone] = useState<string | null>(null)
  /** 受付の取消で予約が戻らなかった（予約から作った受付なのに restoredAppointmentId がない。HZ-206。appointments.md 13.10）。 */
  const [notRestored, setNotRestored] = useState(false)
  /** 読む求め。n を進めると読み直す。select はその後に選ぶ受付、focus はその行にフォーカスを移すか。 */
  const [request, setRequest] = useState<{ n: number; select?: string; focus: boolean }>({ n: 0, focus: true, select: initialSelect ?? undefined })
  /** 読み終えた後にフォーカスを移す行（n は求めの番号。同じ行でも求めのたびに移す）。 */
  const [focusTarget, setFocusTarget] = useState<{ id: string; n: number } | null>(null)
  const rowRefs = useRef(new Map<string, HTMLTableRowElement>())
  /** いま選んでいる受付（読み終えたときに、選び直す行を決めるために効果の中から読む）。 */
  const selectedRef = useRef<string | null>(null)
  useEffect(() => {
    selectedRef.current = selectedId
  }, [selectedId])

  const reload = useCallback((after?: { select?: string; focus?: boolean }) => {
    setLoad({ kind: 'loading' })
    setRequest((r) => ({ n: r.n + 1, select: after?.select, focus: after?.focus ?? false }))
  }, [])

  useEffect(() => {
    let live = true
    fetchEncounters()
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setLoad({ kind: 'failed', message: '受付一覧を読み込めませんでした。時間をおいて、［一覧を読み直す］を押してください。' })
          return
        }
        const wanted = request.select ?? selectedRef.current
        const chosen = wanted !== null && r.value.items.some((i) => i.encounterId === wanted) ? wanted : (r.value.items[0]?.encounterId ?? null)
        setList(r.value)
        setLoad({ kind: 'ok' })
        setSelectedId(chosen)
        if (request.focus && chosen !== null) setFocusTarget({ id: chosen, n: request.n })
      })
      .catch((e: unknown) => {
        if (!live) return
        if (e instanceof UnauthorizedError) {
          env.onUnauthorized()
          return
        }
        if (e instanceof ForbiddenError) {
          env.onForbidden()
          setLoad({ kind: 'failed', message: 'この画面を使う権限がありません。必要なら管理者に頼んでください。' })
          return
        }
        setLoad({
          kind: 'failed',
          message:
            e instanceof NetworkError
              ? '受付一覧を読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください。'
              : '受付一覧を読み込めませんでした。時間をおいて、［一覧を読み直す］を押してください。',
        })
      })
    return () => {
      live = false
    }
  }, [request, env])

  const allItems = list?.items ?? []
  const items = allItems.filter((i) => matchesBillingFilter(i, filter))
  // 絞り込みで隠れた行は選ばない（隠れた行を選んだまま、操作の帯から別の患者の操作をしない。6.3）。
  const selected = items.find((i) => i.encounterId === selectedId) ?? null
  const busy = load.kind === 'loading'

  // 求めがあったときだけ、その行にフォーカスを移す（開いたとき・取り消した後。14.3・14.5節）。
  useLayoutEffect(() => {
    if (focusTarget !== null) rowRefs.current.get(focusTarget.id)?.focus()
  }, [focusTarget])

  const select = (index: number) => {
    const row = items[Math.max(0, Math.min(items.length - 1, index))]
    if (row === undefined) return
    setSelectedId(row.encounterId)
    rowRefs.current.get(row.encounterId)?.focus()
  }

  /** 行の上の Enter で働く既定の操作（14.3節）。医師は診察画面、看護師は予診（#531）、それ以外の職種は会計連携を開く（医事職員の主な仕事）。取消の行では何もしない。 */
  const defaultAction = (row: EncounterRow) => {
    if (busy || row.status === 'cancelled' || !canOpen) return
    if (canExam) onOpenExam(row)
    else if (canPreinterview) onOpenPreinterview?.(row) // 看護師の主な仕事は予診（#531）
    else if (canBilling) onOpenBilling(row)
    else onOpenPatient(row)
  }

  const cancelled = allItems.filter((i) => i.status === 'cancelled').length
  // 「本日の検査あり」の受付の数（lab-orders-ui.md 8節）。取消の行は数えない。数の読めない行があれば件数を出さず「確かめられませんでした」にする（0件と見分ける。UI-6-10）。
  // 数の読めない行（labDueCount が null。今のサーバーは必ず整数を返す）には、行の印を出さない（見出しの文で知らせる）。
  const live = allItems.filter((i) => i.status !== 'cancelled')
  const labDueUnknown = live.some((i) => i.labDueCount === null)
  const labDue = live.filter((i) => (i.labDueCount ?? 0) > 0).length
  const asOf = list === null ? null : formatTime(list.serverNow)

  return (
    <section aria-labelledby="reception-title">
      <div className="reception-head">
        <h1 id="reception-title">受付一覧</h1>
        {list !== null && (
          <span>
            {formatServiceDate(list.serviceDate)}　受付 {allItems.length}件（うち取消 {cancelled}件）　
            <span data-testid="lab-due-total">本日の検査あり：{labDueUnknown ? '確かめられませんでした' : `${labDue}件`}</span>
          </span>
        )}
        <span role="status" className="reception-asof">
          {busy ? '読み込んでいます…' : asOf === null ? '' : load.kind === 'failed' ? `${asOf} 時点の内容（読み直しに失敗）` : `${asOf} 時点の内容`}
        </span>
        <button type="button" onClick={() => reload()} disabled={busy}>
          一覧を読み直す
        </button>
        {canOpen && (
          <button type="button" onClick={onSearch}>
            受付を作る（患者を探す）
          </button>
        )}
      </div>
      {list !== null && (
        <div className="reception-attention">
          <span>{attentionSummary(allItems)}</span>
          <label htmlFor="reception-billing-filter">　会計連携で絞る</label>{' '}
          <select
            id="reception-billing-filter"
            value={filter}
            onChange={(e) => {
              setFilter(e.target.value as BillingFilter)
              setDone(null)
            }}
          >
            {(Object.keys(billingFilterLabels) as BillingFilter[]).map((f) => (
              <option key={f} value={f}>
                {billingFilterLabels[f]}
              </option>
            ))}
          </select>
        </div>
      )}
      {list !== null && filter !== 'all' && (
        <p role="status">
          絞り込み中：{billingFilterLabels[filter]} {items.length}件／全 {allItems.length}件{' '}
          <button type="button" onClick={() => setFilter('all')}>
            絞り込みを外す
          </button>
        </p>
      )}
      {done !== null && <Notice kind="done">{done}</Notice>}
      {notRestored && (
        <Notice kind="warning">
          要確認：受付は取り消しましたが、結び付いていた予約を予約済みに戻せませんでした（予約の状態が受付と食い違っています）。予約一覧で確かめ、管理者に知らせてください。
        </Notice>
      )}
      {load.kind === 'failed' && <Notice kind="error">{load.message}</Notice>}
      {list === null && busy && <p role="status">本日の受付を読み込んでいます…</p>}
      {list !== null && allItems.length === 0 && load.kind === 'ok' && <p>本日（{formatServiceDate(list.serviceDate)}）の受付はまだありません。</p>}
      {list !== null && allItems.length > 0 && items.length === 0 && (
        <p>
          {billingFilterLabels[filter]}の受付はありません（絞り込み中。全 {allItems.length}件）。
        </p>
      )}
      {items.length > 0 && (
        <div className="table-scroll reception-scroll">
          <table className="patient-table reception-table">
            <caption className="visually-hidden">本日の受付（受付時刻の早い順）。↑↓ で行を選び、Enter で開きます</caption>
            <thead>
              <tr>
                <th scope="col">受付</th>
                <th scope="col">待ち</th>
                <th scope="col">患者ID</th>
                <th scope="col">氏名</th>
                <th scope="col">カナ</th>
                <th scope="col">生年月日（年齢）</th>
                <th scope="col">性別</th>
                <th scope="col">診療科</th>
                <th scope="col">担当医</th>
                <th scope="col">来院</th>
                <th scope="col">状態</th>
                <th scope="col">会計連携</th>
              </tr>
            </thead>
            <tbody>
              {items.map((row, index) => {
                const billing = billingCell(row)
                const isSelected = row.encounterId === selectedId
                return (
                  <tr
                    key={row.encounterId}
                    ref={(el) => {
                      if (el === null) rowRefs.current.delete(row.encounterId)
                      else rowRefs.current.set(row.encounterId, el)
                    }}
                    tabIndex={isSelected || (selectedId === null && index === 0) ? 0 : -1}
                    aria-selected={isSelected}
                    aria-label={`${formatTime(row.acceptedAt)} 受付  ${rowIdentity(row)}  ${row.department.name}  ${statusLabels[row.status]}`}
                    className={`selectable-row${isSelected ? ' selected-row' : ''}${row.status === 'cancelled' ? ' cancelled-row' : ''}`}
                    onClick={() => setSelectedId(row.encounterId)}
                    onFocus={() => setSelectedId(row.encounterId)}
                    onDoubleClick={() => defaultAction(row)}
                    onKeyDown={(e) => {
                      if (e.key === 'ArrowDown') {
                        e.preventDefault()
                        select(index + 1)
                      } else if (e.key === 'ArrowUp') {
                        e.preventDefault()
                        select(index - 1)
                      } else if (e.key === 'Enter' && e.target === e.currentTarget) {
                        e.preventDefault()
                        defaultAction(row)
                      }
                    }}
                  >
                    <td className="nowrap">
                      {formatTime(row.acceptedAt)}
                      {row.appointmentId !== null && <span className="row-marks-inline">　予約</span>}
                    </td>
                    <td className="nowrap">{list === null ? '―' : waitingText(row, list.serverNow)}</td>
                    <td className="nowrap">
                      <PatientNumber value={row.patientNumber} />
                    </td>
                    <td className="nowrap">
                      {row.name}
                      <RowIdentityMarks row={row} />
                    </td>
                    <td className="nowrap">{row.nameKana}</td>
                    <td className="nowrap">{formatBirth(row.birthDate, row.age)}</td>
                    <td className="nowrap">{sexLabels[row.sex]}</td>
                    <td className="nowrap">{row.department.name}</td>
                    <td className="nowrap">{physicianName(row)}</td>
                    <td className="nowrap">{visitKindLabels[row.visitKind]}</td>
                    <td className="nowrap">
                      {statusLabels[row.status]}
                      {row.recordsAllVoided && <span className="attention-mark">要対応：記録はすべて取消</span>}
                      {/* 本日の検査あり（lab-orders-ui.md 8節）：状態の列の2段目に枠つきの文字。色は付けない。数は出さない（指示の数で、項目の数ではないため）。取消の行では読まない */}
                      {row.status !== 'cancelled' && row.labDueCount !== null && row.labDueCount > 0 && <span className="lab-due-mark">本日の検査あり</span>}
                      {/* 資格確認のまとめと、保険が選ばれていない受付（reception-insurance.md 6.3・6.4節。#530）。文字で出す（色だけに頼らない）。取消の行では出さない */}
                      {row.status !== 'cancelled' && row.eligibility !== null && (
                        row.eligibility === 'verified' ? (
                          <span className="row-marks">
                            <Mark kind="neutral">{eligibilityLabels[row.eligibility]}</Mark>
                          </span>
                        ) : (
                          <span className="attention-mark">{eligibilityLabels[row.eligibility]}</span>
                        )
                      )}
                      {row.status !== 'cancelled' && row.insuranceSelected === false && <span className="attention-mark">保険：未選択</span>}
                    </td>
                    <td className={billing.attention ? 'billing-attention' : undefined}>{billing.text}</td>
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
            選んだ行：患者ID <PatientNumber value={selected.patientNumber} />　{selected.name}（{selected.nameKana}）　{`${formatTime(selected.acceptedAt)} 受付　${selected.department.name}`}
          </p>
          {selected.status === 'cancelled' && <p className="field-hint">取り消した受付です。この行に操作はありません。</p>}
          <div className="form-actions">
            {selected.status !== 'cancelled' && canOpen && canExam && (
              <button type="button" disabled={busy} onClick={() => onOpenExam(selected)}>
                診察画面を開く
              </button>
            )}
            {selected.status !== 'cancelled' && canOpen && canPreinterview && (
              <button type="button" disabled={busy} onClick={() => onOpenPreinterview?.(selected)}>
                予診を開く
              </button>
            )}
            {selected.status !== 'cancelled' && canOpen && canBilling && (
              <button type="button" disabled={busy} onClick={() => onOpenBilling(selected)}>
                会計連携を開く
              </button>
            )}
            {selected.status !== 'cancelled' && canOpen && (
              <button type="button" disabled={busy} onClick={() => onOpenPatient(selected)}>
                患者を開く
              </button>
            )}
            {selected.status !== 'cancelled' && canManage && (
              <button type="button" disabled={busy} onClick={() => setInsuranceTarget(selected)}>
                保険と資格確認
              </button>
            )}
            <span className="spacer" />
            {selected.status !== 'cancelled' && canManage && (
              <>
                {cancelHint(selected) !== null && <span className="field-hint">{cancelHint(selected)}</span>}
                <button
                  type="button"
                  className="danger"
                  disabled={busy || !canCancelEncounter(selected)}
                  onClick={() => {
                    setDone(null)
                    setNotRestored(false)
                    setCancelTarget(selected)
                  }}
                >
                  受付を取り消す
                </button>
              </>
            )}
          </div>
        </section>
      )}
      {insuranceTarget !== null && (
        <InsuranceDialog
          row={insuranceTarget}
          onClose={(changed) => {
            const target = insuranceTarget
            setInsuranceTarget(null)
            if (changed) reload({ select: target.encounterId, focus: true })
          }}
        />
      )}
      {cancelTarget !== null && (
        <CancelDialog
          row={cancelTarget}
          onClose={(reloadList) => {
            const target = cancelTarget
            setCancelTarget(null)
            if (reloadList) reload({ select: target.encounterId, focus: true })
          }}
          onDone={(restoredAppointmentId) => {
            const target = cancelTarget
            setCancelTarget(null)
            // 予約から作った受付なら、予約が戻ったかを知らせる（13.10）。戻らなかったときは受付の取消は成功として出し、別に「要確認」を出す（HZ-206）。
            const restored = restoredAppointmentId !== null ? '　結び付いていた予約を予約済みに戻しました。正しい患者で受け付け直すときは、予約一覧から開いてください。' : ''
            setNotRestored(target.appointmentId !== null && restoredAppointmentId === null)
            setDone(`受付を取り消しました：${rowIdentity(target)}  ${formatTime(target.acceptedAt)} 受付${restored}`)
            reload({ select: target.encounterId, focus: true })
          }}
        />
      )}
    </section>
  )
}

type CancelProps = {
  row: EncounterRow
  /** 閉じる。reloadList が true なら一覧を読み直す（サーバーの状態が画面と違うと分かったとき）。 */
  onClose: (reloadList: boolean) => void
  /** 取り消した。restoredAppointmentId は、この取消で予約済みに戻した予約（なければ null）。 */
  onDone: (restoredAppointmentId: string | null) => void
}

const REASON_MAX = 200

/** 画面R3：受付を取り消す（14.5節）。重い操作。最初のフォーカスは理由の欄で、Enter 1回では取り消さない（UI-5-4）。 */
function CancelDialog({ row, onClose, onDone }: CancelProps) {
  const [reason, setReason] = useState('')
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [fieldError, setFieldError] = useState<string | null>(null)
  /** 取り消せないと分かった（記録がある・既に取り消されている）。［閉じる］だけを出す。 */
  const [final, setFinal] = useState<{ text: string; reloadList: boolean } | null>(null)
  const reasonRef = useRef<HTMLTextAreaElement>(null)
  const failureText = useFailureText()
  const trimmed = reason.trim()
  const tooLong = trimmed.length > REASON_MAX

  const submit = async () => {
    if (sending || trimmed === '' || tooLong) return
    setSending(true)
    setError(null)
    setFieldError(null)
    try {
      const r = await cancelEncounter(row.encounterId, row.patientId, trimmed)
      if (r.ok) {
        onDone(r.value.restoredAppointmentId)
        return
      }
      const p = r.problem
      if (p.status === 409 && p.type === 'encounter-has-records') {
        // 16.9：「下書きなら破棄」だけを示さない（記録をすべて取消した受付で残るのが確定した処方なら、医師に破棄する下書きはない）。
        const lead = row.recordsAllVoided ? 'この受付の医師の記録はすべて取消されていますが、処方が残っている可能性があります。' : ''
        setFinal({
          text: `${lead}この受付には、記録か処方（確定したもの・下書き）が残っているため、取り消せません。記録をすべて取消しても、処方は取消されません。どれが残っているかを、診察した医師に確かめてもらってください（下書きなら、書いた医師が破棄すると取り消せます）。`,
          reloadList: true,
        })
      } else if (p.status === 409 && p.type === 'encounter-billing-submitted') {
        setFinal({ text: '会計連携へ送った後の受付は、ここでは取り消せません（レセコンの側の取消が要ります）。', reloadList: true })
      } else if (p.status === 409 && p.type === 'encounter-already-cancelled') {
        setFinal({ text: 'この受付は既に取り消されています。', reloadList: true })
      } else if (p.status === 409 && p.type === 'record-context-mismatch') {
        setFinal({ text: '一覧の内容が古くなっています。一覧を読み直してから、もう一度選んでください。', reloadList: true })
      } else if (p.status === 404) {
        setFinal({ text: 'この受付が見つかりませんでした。一覧を読み直してください。', reloadList: true })
      } else if (p.status === 400) {
        setFieldError(p.errors.reason ?? '理由を確かめてください。')
      } else {
        setError('取り消せたかどうか確かめられませんでした。通信を確かめて、もう一度［取消にする］を押してください（同じ理由で送り直しても、二重にはなりません）。')
      }
    } catch (e) {
      const text = failureText(e, '取り消せたかどうか確かめられませんでした')
      if (text !== '') setError(e instanceof NetworkError ? `${text}（同じ理由で送り直しても、二重にはなりません）` : text)
    } finally {
      setSending(false)
    }
  }

  return (
    <Dialog title="受付を取り消す" onCancel={() => onClose(final?.reloadList ?? false)} initialFocus={reasonRef}>
      <p className="dialog-identity">
        患者ID <PatientNumber value={row.patientNumber} />　{row.name}（{row.nameKana}）　{formatBirth(row.birthDate, row.age)}　{sexLabels[row.sex]}
      </p>
      <p>
        本日 {formatTime(row.acceptedAt)} 受付　{row.department.name}　担当 {physicianName(row)}　{visitKindLabels[row.visitKind]}　状態：{statusLabels[row.status]}
      </p>
      {row.recordsAllVoided && <p>この受付の医師の記録は、すべて取消されています（取消した記録は消えずに残ります）。</p>}
      {final !== null ? (
        <>
          <Notice kind="error">{final.text}</Notice>
          <div className="dialog-actions">
            <span className="spacer" />
            <button type="button" onClick={() => onClose(final.reloadList)}>
              閉じる
            </button>
          </div>
        </>
      ) : (
        <>
          <div className="form-row">
            <label htmlFor="cancel-reason">取り消す理由*（{REASON_MAX}文字まで）</label>
            <textarea
              id="cancel-reason"
              ref={reasonRef}
              rows={2}
              cols={40}
              value={reason}
              disabled={sending}
              aria-describedby="cancel-reason-hint"
              onChange={(e) => setReason(e.target.value)}
              onKeyDown={(e) => {
                // 理由の欄の Enter では送らない（UI-5-4）。改行も入れない（理由は1行）。
                if (e.key === 'Enter') e.preventDefault()
              }}
            />
          </div>
          <p id="cancel-reason-hint" className="field-hint">
            {trimmed === '' ? '理由を入れると［取消にする］を押せます' : tooLong ? `理由は${REASON_MAX}文字以内で入れてください（いま ${trimmed.length}文字）` : `${trimmed.length}／${REASON_MAX}文字`}
          </p>
          {fieldError !== null && <span className="field-error">{fieldError}</span>}
          {row.appointmentId !== null && (
            <p>
              この受付は予約から作りました。取り消すと、予約は『予約済み』に戻ります（予約は取り消されません）。予約の患者が誤っていたときは、予約一覧で予約を『登録の誤り』で取り消してください。
            </p>
          )}
          <p>取り消した受付は元に戻せません。受付一覧には「取消」として残ります。</p>
          {error !== null && <Notice kind="error">{error}</Notice>}
          <div className="dialog-actions">
            <button type="button" onClick={() => onClose(false)} disabled={sending}>
              やめる
            </button>
            <span className="spacer" />
            <button type="button" className="danger" disabled={sending || trimmed === '' || tooLong} onClick={() => void submit()}>
              {sending ? '取り消しています…' : '取消にする'}
            </button>
          </div>
        </>
      )}
    </Dialog>
  )
}
