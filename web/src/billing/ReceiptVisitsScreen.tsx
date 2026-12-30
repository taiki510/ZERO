// 画面L1：レセコンの受付の一覧（docs/specs/billing-link-m3-ui.md 3節）。持ち主の設定が receipt_system の医療機関で、医事職員が使う。
// 患者を開かずに見る一覧で、行を選んで［照らし合わせる］（Enter）を押したときに初めて患者を開く（受付一覧 R1 と同じ考え）。
// 並びはレセコンの受付時刻の順で、要対応を上に寄せない。読み直した後に選ぶ行は、行の位置でなくレセコンの受付の識別子で選び直す。
// 画面の側から行を選ばない（#1409、HZ-015・HZ-001）：選ばれるのは、職員が選んだ受付と、照らし合わせていた受付（initialSelect）だけ。
// 形は受付一覧・予約一覧と同じ一覧の型（#822 の画面の設計5節）：見出しの行・日付の行・知らせ・一覧・選んだ行の帯を置き、一覧だけをスクロールする。
// レセコンから毎回読むので、見出しに読んだ時刻を出し、読めなかった（503）ときは空の一覧と別の見た目にする。
import { useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { parseDateInput } from '../appointments/format'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, formatDate } from '../patients/format'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { Button, ListArea, Mark, Notice, PatientNumber, Table, ZeroLook, type Column } from '../ui'
import { focusLost } from './focus'
import { formatServiceDate } from '../reception/format'
import { identityCell, receiptAttentionSummary, receiptDepartmentText, receiptPhysicianText, receiptRowText, todayIso, zeroEncounterCell, type Cell } from './receiptFormat'
import { fetchReceiptVisits, type ReceiptVisitList, type ReceiptVisitRow } from './receiptVisitsApi'
import styles from './ReceiptVisitsScreen.module.css'

type Props = {
  /** 初めに出す日（YYYY-MM-DD）。画面L2 から戻ったときは同じ日。 */
  initialDate?: string | null
  /** 初めに選ぶ行（レセコンの受付の識別子）。画面L2 から戻ったとき。なければ、どの行も選ばない。 */
  initialSelect?: string | null
  /** ［照らし合わせる］：行の患者を開いて画面L2 を出す（患者の対応がない行は、患者を閉じて形C）。 */
  onMatch: (row: ReceiptVisitRow, date: string) => void
  /** ［結び付いた受付の会計連携を開く］（同じ患者のときだけ）。 */
  onOpenBilling: (row: ReceiptVisitRow) => void
}

type Load = { kind: 'loading' } | { kind: 'ok'; at: string } | { kind: 'failed'; message: string; at: string | null } | { kind: 'notUsed' }

/**
 * 一覧の読み出しの求め。keep：同じ日の読み直し（押したボタンにフォーカスを残す）。
 * from：求めたときにフォーカスのあった所（待つ間に職員が動かしたら、一覧へ奪わない）。
 * typed：求めたときの日付の欄の内容（待つ間に打ち直していたら、続きを打っている欄から奪わない。#1476）。
 */
type Request = { n: number; keep: boolean; from: Element | null; typed: string }

function nowText(): string {
  return new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', hour: '2-digit', minute: '2-digit', hour12: false }).format(new Date())
}

/** 要対応のますは注意の印（列の中で折り返してよい。#822 の画面の設計5節）。 */
function CellText({ cell }: { cell: Cell }) {
  return cell.attention ? <Mark kind="caution">{cell.text}</Mark> : <>{cell.text}</>
}

export function ReceiptVisitsScreen({ initialDate = null, initialSelect = null, onMatch, onOpenBilling }: Props) {
  const env = useContext(PatientsEnvContext)
  const today = todayIso()
  const [date, setDate] = useState(initialDate ?? today)
  const [dateInput, setDateInput] = useState(formatDate(initialDate ?? today))
  const [dateError, setDateError] = useState<string | null>(null)
  const [list, setList] = useState<ReceiptVisitList | null>(null)
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  /** 選んでいる受付。初めの読みが失敗しても持ち続け、読み直せたときに選ぶ（戻ってきた受付を忘れない）。日付を変えたら捨てる。 */
  const [selectedRef, setSelectedRef] = useState<string | null>(initialSelect)
  const [missing, setMissing] = useState(false)
  const [request, setRequest] = useState<Request>(() => ({ n: 0, keep: false, from: document.activeElement, typed: dateInput }))
  const [focusTarget, setFocusTarget] = useState<{ key: string; n: number } | null>(null)
  /** どの行も選んでいないときに、一覧の区画へフォーカスを移す求めの数。 */
  const [areaFocus, setAreaFocus] = useState(0)
  /** 今、選んでいる受付（読み直しを待つ間に別の行を選んだら、その行を選び直す）。 */
  const selectedNow = useRef<string | null>(initialSelect)
  useEffect(() => {
    selectedNow.current = selectedRef
  }, [selectedRef])
  /** 今の日付の欄の内容（読みを待つ間に打ち直したかを見る）。 */
  const typedNow = useRef(dateInput)
  useLayoutEffect(() => {
    typedNow.current = dateInput
  }, [dateInput])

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
        // 選んでいた受付だけを、識別子で選び直す。選んでいない・一覧にないときは、代わりの行を選ばない（別の患者の行を選んだまま Enter を押さない。3節、HZ-015）
        const wanted = selectedNow.current
        const found = wanted !== null && r.value.items.some((i) => i.externalVisitRef === wanted)
        const chosen = found ? wanted : null
        setMissing(wanted !== null && !found)
        setList(r.value)
        setLoad({ kind: 'ok', at: nowText() })
        setSelectedRef(chosen)
        // 開いたとき・日付を変えたときは、選んだ行か、選んでいなければ一覧の区画へ移す（区画では Enter を押しても何も開かない）。
        // 読み直しは、押したボタンにフォーカスを残す。待つ間に職員が別の所へ移していたら奪わない（UI-7-6）。
        // 待つ間に日付の欄を打ち直していたら、欄から奪わず、行へも移さない（前の日付の一覧の患者を、続けての Enter で開かせない。#1476、HZ-015）。
        const lost = focusLost()
        const retyped = typedNow.current !== request.typed
        if (lost || (!request.keep && !retyped && document.activeElement === request.from)) {
          if (chosen !== null && !retyped) setFocusTarget({ key: chosen, n: request.n })
          else if (lost || r.value.items.length > 0) setAreaFocus((n) => n + 1)
        }
      })
      .catch((e: unknown) => {
        if (!live) return
        if (e instanceof UnauthorizedError) {
          env.onUnauthorized()
          return
        }
        if (e instanceof ForbiddenError) {
          env.onForbidden()
          setList(null)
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

  const title = <h1 id="receipt-visits-title" className={styles.title}>レセコンの受付</h1>
  if (load.kind === 'notUsed') {
    return (
      <section aria-labelledby="receipt-visits-title" className={styles.screen}>
        <ZeroLook>
          <div className={styles.head}>{title}</div>
          <div className={styles.notices}>
            <Notice kind="info">この医療機関は、ZERO で受付を持つ設定です。この画面は使いません。</Notice>
          </div>
        </ZeroLook>
      </section>
    )
  }

  const items = list?.items ?? []
  const selected = items.find((i) => i.externalVisitRef === selectedRef) ?? null
  const busy = load.kind === 'loading'
  const isToday = date === today
  /** 読み込みの間も disabled にせず、押しても何もしない形にして、フォーカスをボタンに残す（受付一覧と同じ。UI-7-6）。 */
  const ifIdle = (run: () => void) => () => {
    if (!busy) run()
  }

  const reload = () => {
    setLoad({ kind: 'loading' })
    setRequest((r) => ({ n: r.n + 1, keep: true, from: document.activeElement, typed: dateInput }))
  }

  const select = (row: ReceiptVisitRow) => {
    setSelectedRef(row.externalVisitRef)
    setMissing(false)
  }

  const changeDate = () => {
    const iso = parseDateInput(dateInput)
    if (iso === null) {
      setDateError('日付は 2026/12/17 の形で入れてください。')
      return
    }
    if (iso > today) {
      setDateError('未来の日は選べません')
      return
    }
    setDateError(null)
    setDateInput(formatDate(iso))
    // 読み終えるまで、前の日の行と、選んでいた患者の帯を残さない（別の日の患者を開かせない。HZ-108）
    setList(null)
    setSelectedRef(null)
    setMissing(false)
    setLoad({ kind: 'loading' })
    setDate(iso)
    setRequest((r) => ({ n: r.n + 1, keep: false, from: document.activeElement, typed: formatDate(iso) }))
  }

  const linkedSamePatient = (row: ReceiptVisitRow) => row.linkedEncounterId !== null && !row.linkedToOtherPatient && row.zeroPatient !== null

  /** 行の既定の操作（Enter・ダブルクリック）。帯のボタンと同じ。別の患者の受付に結び付いた行には操作がない（HZ-106）。 */
  const open = (row: ReceiptVisitRow) => {
    if (busy) return
    if (linkedSamePatient(row)) onOpenBilling(row)
    else if (row.linkedEncounterId === null && !row.linkedToOtherPatient) onMatch(row, date)
  }

  // 列の順と名前は変えない（3節）。1366 の幅に収めるため、患者の2つの列は中を段に分ける。項目の途中では折らない（長い氏名とカナは VD-6-2）
  const columns: Column<ReceiptVisitRow>[] = [
    { key: 'time', header: '受付', noWrap: true, cell: (row) => row.visitTime ?? '―' },
    { key: 'number', header: '患者番号', noWrap: true, sticky: true, cell: (row) => <span className={styles.number}>{row.externalPatientNumber}</span> },
    {
      key: 'receiptPatient',
      header: 'レセコンの患者（カナ／生年月日）',
      sticky: true,
      cell: (row) => (
        <>
          <span className={styles.kana}>{row.receiptIdentity.nameKana ?? '（なし）'}</span>
          <span className={styles.line}>{row.receiptIdentity.birthDate === null ? '（なし）' : formatDate(row.receiptIdentity.birthDate)}</span>
        </>
      ),
    },
    { key: 'department', header: '診療科', cell: (row) => receiptDepartmentText(row) },
    { key: 'physician', header: '担当医（レセコン）', cell: (row) => receiptPhysicianText(row) },
    {
      key: 'zeroPatient',
      header: 'ZERO の患者',
      cell: ({ zeroPatient: zp }) =>
        zp === null ? (
          '対応なし'
        ) : (
          <>
            <span className={styles.name}>
              <PatientNumber value={zp.patientNumber} /> {zp.name}
            </span>
            <span className={styles.name}>
              <span className={styles.part}>{zp.nameKana}</span> <span className={styles.line}>{formatBirth(zp.birthDate)}</span>
            </span>
            <RowIdentityMarks row={zp} />
          </>
        ),
    },
    { key: 'identity', header: '照らし合わせ', cell: (row) => <CellText cell={identityCell(row)} /> },
    { key: 'encounter', header: 'ZERO の受付', cell: (row) => <CellText cell={zeroEncounterCell(row, isToday)} /> },
  ]

  return (
    <section aria-labelledby="receipt-visits-title" className={styles.screen}>
      <ZeroLook>
        {/* ① 見出しの行（留める） */}
        <div className={styles.head}>
          <div className={styles.headLine}>
            {title}
            <span className={styles.headItem}>
              {formatServiceDate(date)}
              {!isToday && '（過去の日）'}
            </span>
            {list !== null && <span className={styles.headItem}>受付 {items.length}件</span>}
            <span role="status" className={styles.asOf}>
              {busy ? 'レセコンから読み込んでいます…' : load.kind === 'ok' ? `${load.at} 時点の内容（レセコンから読んだ時刻）` : ''}
            </span>
            <Button aria-disabled={busy || undefined} onClick={ifIdle(reload)}>
              一覧を読み直す
            </Button>
          </div>
          {list !== null && (
            <div className={styles.headLine}>
              <span className={styles.attention}>{receiptAttentionSummary(items)}</span>
            </div>
          )}
        </div>
        {/* ② 日付の行（留める） */}
        <div className={styles.filters}>
          <label htmlFor="receipt-visits-date" className={styles.dateLabel}>
            日付
          </label>
          <div className={styles.dateField}>
            <input
              id="receipt-visits-date"
              type="text"
              className={styles.date}
              value={dateInput}
              aria-invalid={dateError !== null || undefined}
              aria-describedby={dateError === null ? undefined : 'receipt-visits-date-error'}
              onChange={(e) => {
                setDateInput(e.target.value)
                setDateError(null)
              }}
              onKeyDown={(e) => {
                if (e.key === 'Enter' && !e.nativeEvent.isComposing) {
                  e.preventDefault()
                  if (!busy) changeDate()
                }
              }}
            />
            {dateError !== null && (
              <span id="receipt-visits-date-error" role="alert" className={styles.dateError}>
                {dateError}
              </span>
            )}
          </div>
          <Button aria-disabled={busy || undefined} onClick={ifIdle(changeDate)}>
            日付を変える
          </Button>
        </div>
        {/* ③ 知らせ（あるときだけ）。一覧と一緒にスクロールさせない */}
        {(missing || load.kind === 'failed') && (
          <div className={styles.notices}>
            {missing && <Notice kind="warning">前に選んでいた受付が一覧にありません（レセコンで取り消されたかもしれません）。</Notice>}
            {load.kind === 'failed' && <Notice kind="error">{load.message}</Notice>}
          </div>
        )}
        {/* ④ 一覧（残りの高さ。この区画の中だけスクロールし、列の見出しは留める） */}
        <ListArea className={styles.list} focusRequest={areaFocus}>
          {list === null && busy && (
            <p role="status" className={styles.message}>
              レセコンの受付を読み込んでいます…（レセコンに問い合わせています）
            </p>
          )}
          {list !== null && items.length === 0 && load.kind === 'ok' && <p className={styles.message}>{formatServiceDate(date)} のレセコンの受付はありません。</p>}
          {items.length > 0 && (
            <Table
              caption="レセコンの受付（受付時刻の順）。↑↓ で行を選び、Enter で照らし合わせます"
              captionHidden
              columns={columns}
              rows={items}
              rowKey={(row) => row.externalVisitRef}
              rowLabel={receiptRowText}
              emptyText=""
              selectedKey={selectedRef}
              onSelect={select}
              onRowFocus={select}
              onOpen={open}
              focusRequest={focusTarget}
              onFocusRequestHandled={() => setFocusTarget(null)}
            />
          )}
        </ListArea>
        {/* ⑤ 選んだ行の帯（下に留める）。操作のない行でも帯は消さず、理由を出す。選んでいない間も高さを取る（選んだときに一覧が縮んで、選んだ行が帯の下に隠れない） */}
        {selected === null && items.length > 0 && (
          <div className={styles.band}>
            <p className={styles.bandIdentity}>受付を選んでいません。一覧の行を選んでください。</p>
            <div className={styles.bandActions} />
          </div>
        )}
        {selected !== null && (
          <section aria-label="選んだ行の操作" className={styles.band}>
            <div className={styles.bandIdentity}>
              <p>選んだ行：レセコンの受付 {receiptRowText(selected)}</p>
              <p>
                {selected.zeroPatient === null ? (
                  'ZERO の患者：対応なし'
                ) : (
                  <>
                    ZERO の患者：患者ID <PatientNumber value={selected.zeroPatient.patientNumber} /> {selected.zeroPatient.name}
                    <RowIdentityMarks row={selected.zeroPatient} />
                  </>
                )}
              </p>
            </div>
            <div className={styles.bandActions}>
              {selected.linkedToOtherPatient ? (
                <span>この行には操作がありません。管理者に知らせてください。</span>
              ) : (
                <Button variant="primary" disabled={busy} onClick={() => open(selected)}>
                  {linkedSamePatient(selected) ? '結び付いた受付の会計連携を開く' : '照らし合わせる'}
                </Button>
              )}
            </div>
          </section>
        )}
      </ZeroLook>
    </section>
  )
}
