// 画面B の「4. 会計の結果」（docs/specs/billing-link-m3.md 14.4・14.6・14.9。M3-13、#542）。
// 受付ごとに、レセコンへ照会した伝票番号・請求額・入金額・未収と、照会した日時・職員を出し、医事職員が受付を「会計済み」にする。
// 守ること（14.9 の最後。画面の文言で変えない）：
// - 金額は受け取った値をそのまま出し、足し合わせない（合計を出さない。ADR-0006、REQ-510 の2）。
// - 取得できなかった金額・照会できなかった結果を 0 円と出さない（「取得できなかった」と出す。REQ-510 の3、HZ-130）。
// - 患者が一致しない（patient_mismatch）・決められない（ambiguous）ときは、伝票も金額も出さない（HZ-106・HZ-129）。
// この部品は、受付の患者と帯2の患者が同じと確かめた画面B の中だけで使う（BillingScreen が確かめる）。
// 出し分けは表示の補助で、許可の判断はサーバーが行う（allowedActions。ADR-0005）。
import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react'
import { useHasPermission } from '../auth/permissions'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, staffName, type PatientDetail } from '../patients/api'
import { formatBirth, formatDate, sexLabels } from '../patients/format'
import { formatDateTime } from '../records/historyFormat'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, Mark, Notice, PatientNumber } from '../ui'
import type { EncounterDetail } from '../reception/api'
import styles from './BillingScreen.module.css'
import { dialogOpen, focusLost, reveal } from './focus'
import { amountText } from './format'
import { confirmSettlement, fetchSettlement, inquireSettlement, type Amount, type Settlement } from './settlementApi'

type Props = {
  encounter: EncounterDetail
  /** 帯2で開いている患者（要求の patientId はこの患者）。 */
  patient: PatientDetail
  /** この受付にレセコンの受付との結び付けがあるか（なければ照会できない）。 */
  linked: boolean
  /** 来院か中途データの側に塗りの操作が出ている（塗りは画面に1つ。VD-2-1）。 */
  primaryElsewhere: boolean
  /** 左の面の中の節の形（BillingScreen が決める）。 */
  className: string
  /** 受付の状態が変わったかもしれない（会計済みにした・自動で会計済みになった）。画面B が受付を読み直す。 */
  onEncounterChanged: () => void
  onUnauthorized: () => void
  onForbidden: () => void
}

type Message = { kind: 'error' | 'warning' | 'done'; text: string }

/** 会計済みの確かめ。key は開いたときに作り、結果が分かるまで変えない（同じ鍵で確かめ直す。14.6 の3）。 */
type Confirm = { key: string; inquiryId: string; phase: 'confirm' | 'sending' | 'unknown' }

/** ambiguous の原因の文（14.4 の表の 8・10・11・12）。数はサーバーが数えたものをそのまま出す。 */
function ambiguousDetail(cause: string | null, count: number | null): string {
  switch (cause) {
    case 'multiple_invoice_groups':
      return `この患者・この日・この診療科の伝票の組が${count ?? '複数'}つあり、どれがこの受付のものか決められません。`
    case 'receipt_visits_not_one':
      return count === 0
        ? '結び付けたレセコンの受付が、レセコンの受付の一覧に見つかりません（レセコンで取り消した、など）。伝票がこの受付のものか決められません。'
        : `レセコンに、この患者・この日・この診療科の受付が${count ?? '複数'}件あり、伝票がどの来院のものか決められません。`
    case 'multiple_zero_encounters':
      return `ZERO に、この患者・この日・この診療科の受付が${count ?? '複数'}件あり、伝票がどの受付のものか決められません。`
    case 'invoice_settled_elsewhere':
      return '伝票が、別の受付の会計済みに既に使われています。'
    default:
      return '伝票がこの受付のものか決められません。'
  }
}

/** unavailable の原因の文（14.4 の表の 1・6・9）。 */
function unavailableDetail(cause: string | null): string {
  switch (cause) {
    case 'income_list_truncated':
      return 'レセコンの伝票の一覧が途中で切れていたため、伝票がないとは言い切れません。'
    case 'visit_list_unavailable':
      return 'レセコンの受付の一覧を読めなかったため、伝票がこの受付のものか確かめられませんでした。'
    case 'auth_failure':
      return 'レセコンへの接続の認証に失敗しました。管理者に接続の設定を確かめてもらってください。'
    default:
      return 'レセコンから会計の結果を読めませんでした（止まっている・応答が途切れた・形が読めない）。'
  }
}

/** 伝票の金額。取得できなかった金額は、0 円と読み違えないよう注意の印で出す（REQ-510 の3、HZ-130）。 */
function AmountCell({ amount, kind }: { amount: Amount; kind: 'billed' | 'paid' | 'unpaid' }) {
  const text = amountText(amount, kind)
  return amount.obtained ? <>{text}</> : <Mark kind="caution">{text}</Mark>
}

/** 会計済みの結果が分からないときの文（窓の中と、閉じた後の節で同じ）。 */
const unknownText = '会計済みにできたかどうか確かめられませんでした。［会計済みになったか確かめる］を押してください（同じ操作としてもう一度送ります。二重にはなりません）。'

function newKey(): string {
  return crypto.randomUUID()
}

export function SettlementPanel({ encounter, patient, linked, primaryElsewhere, className, onEncounterChanged, onUnauthorized, onForbidden }: Props) {
  const canOperate = useHasPermission('billing.operate')
  const encounterId = encounter.encounterId
  const [settlement, setSettlement] = useState<Settlement | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  const [inquiring, setInquiring] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const [confirm, setConfirm] = useState<Confirm | null>(null)
  /** 結果が分からないまま閉じた会計済み（同じ鍵で確かめ直すだけにする）。 */
  const [pending, setPending] = useState<Confirm | null>(null)
  const alive = useRef(true)
  const seq = useRef(0)
  const sectionRef = useRef<HTMLElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const actionRef = useRef<HTMLButtonElement>(null)
  const sendingRef = useRef<HTMLParagraphElement>(null)
  const unknownRef = useRef<HTMLDivElement>(null)
  const [focusRequest, setFocusRequest] = useState(0)
  const focusHandled = useRef(0)
  /** 操作を始めたときにフォーカスのあった所。結果の後は、ここから職員が動かしていないときだけ置き直す（UI-7-6。画面B と同じ）。 */
  const startedAt = useRef<Element | null>(null)
  const markStart = () => {
    startedAt.current = document.activeElement
  }
  const messageRef = useRef<HTMLDivElement>(null)

  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

  /** 失敗を職員に見せる文にする（UI-6-2・6-6）。 */
  const failure = useCallback(
    (error: unknown, what: string): string => {
      if (error instanceof UnauthorizedError) {
        onUnauthorized()
        return ''
      }
      if (error instanceof ForbiddenError) {
        onForbidden()
        return 'この操作の権限がありません。必要なら管理者に頼んでください。'
      }
      if (error instanceof NetworkError) return `${what}。通信を確かめて、もう一度試してください。`
      return `${what}。時間をおいてもう一度試してください。`
    },
    [onUnauthorized, onForbidden],
  )

  /** 会計の結果を読み直す。読めなければ前の内容を出さない（古い金額を今の値と読ませない）。 */
  const load = useCallback(async () => {
    const mine = ++seq.current
    // 読み直しの間はボタンが押せなくなり、フォーカスが外れる（body に落ちる）。この節のボタンにフォーカスがあれば、読み直しの後に置き直す（UI-7-6）。
    // 会計済みにした後・自動の会計済みの照会の後は、受付の読み直しで状態が変わってから、もう一度ここを通る（その時のフォーカスも残す）。
    const active = document.activeElement
    if (active instanceof HTMLButtonElement && sectionRef.current?.contains(active) === true && active.closest('[role="dialog"]') === null) {
      setFocusRequest((n) => n + 1)
    }
    setLoading(true)
    try {
      const r = await fetchSettlement(encounterId)
      if (!alive.current || seq.current !== mine) return
      if (!r.ok) {
        setSettlement(null)
        setLoadError('会計の結果を読み込めませんでした。［会計の結果を読み直す］を押してください。')
        return
      }
      setSettlement(r.value)
      setLoadError(null)
    } catch (error) {
      if (!alive.current || seq.current !== mine) return
      setSettlement(null)
      const text = failure(error, '会計の結果を読み込めませんでした')
      setLoadError(text === '' ? null : text)
    } finally {
      if (alive.current && seq.current === mine) setLoading(false)
    }
  }, [encounterId, failure])

  // 開いたとき、結び付けができた・外れたとき（送信の受理）、受付の状態が変わったときに読み直す（照会できるかはサーバーが決める。allowedActions）。
  useEffect(() => {
    void (async () => {
      await load()
    })()
  }, [load, linked, encounter.status])

  // 操作の後（UI-7-6）：押したボタンは読み直しの間に押せなくなるか消えるので、読み直しの後に「次にすること」へ置く（なければ節の見出し）。
  // 頼みは実際に置くときに使い切る。置く前に次の読み直しが始まったら残し、読み直しが終わってから置く（#1012）。
  useEffect(() => {
    if (focusRequest === focusHandled.current) return
    if (loading || inquiring || confirm !== null) return
    const timer = window.setTimeout(() => {
      if (!alive.current) return
      const action = actionRef.current
      // ボタンが押せないのは読み直し・照会・確かめの間だけ（この効果がもう一度動く）。
      if (action !== null && action.disabled) return
      focusHandled.current = focusRequest
      // 待つ間に中途データの確かめの窓などを開いていたら、窓の後ろへ奪わない（窓を閉じると、開いたボタンに戻る。UI-7-6。#1330）
      if (dialogOpen()) return
      // 待つ間に職員が別の所へ移っていたら奪わない（#822）
      const active = document.activeElement
      if (!(focusLost() || active === startedAt.current || active === headingRef.current)) return
      if (action !== null) action.focus()
      else headingRef.current?.focus()
      reveal(messageRef.current)
    }, 0)
    return () => window.clearTimeout(timer)
  }, [focusRequest, loading, inquiring, confirm])

  // 操作の結果の知らせは、面が送られていても見える位置まで送る（UI-6-9）
  useEffect(() => {
    if (message !== null || pending !== null) reveal(messageRef.current)
  }, [message, pending])

  const confirmPhase = confirm?.phase ?? null
  useEffect(() => {
    if (confirmPhase === 'sending') sendingRef.current?.focus()
    else if (confirmPhase === 'unknown') unknownRef.current?.focus()
  }, [confirmPhase])

  // ---- 照会（読むだけの操作。確かめの画面を出さない。14.4） ----

  const runInquiry = async () => {
    if (inquiring) return
    markStart()
    setInquiring(true)
    setMessage(null)
    try {
      const r = await inquireSettlement(encounterId, patient.patientId)
      if (!alive.current) return
      if (r.ok) {
        setSettlement(r.value.settlement)
        setLoadError(null)
        if (r.value.autoSettleSkipped === 'encounter-not-finished') {
          setMessage({ kind: 'warning', text: '記録が確定していない受付のため、自動では会計済みにしていません。記録の確定の後に、もう一度照会してください。' })
        }
        // 自動の会計済みの設定なら、照会で受付が会計済みになりうる。受付と会計の結果を読み直す（金額は読みの口の値で出し直す）。
        onEncounterChanged()
        void load()
        return
      }
      const p = r.problem
      if (p.status === 409) {
        switch (p.type) {
          case 'record-context-mismatch':
            setMessage({ kind: 'error', text: '開いている患者・受付と合いません。受付一覧から開き直してください。' })
            return
          case 'encounter-cancelled':
            setMessage({ kind: 'error', text: 'この受付は取り消されています。照会しませんでした。' })
            break
          case 'receipt-visit-not-linked':
            setMessage({ kind: 'error', text: 'レセコンの受付と結び付いていないため、照会できません（上の2で送信が受理されるか、レセコンの受付に結び付けると照会できます）。' })
            break
          case 'receipt-visit-cancelled':
            setMessage({ kind: 'error', text: 'この受付のレセコンの受付は取り消されているため、照会できません。' })
            break
          case 'patient-link-changed':
            setMessage({ kind: 'error', text: '要対応：受付を結び付けた後に、この患者のレセコンの患者番号の対応が変わっています。どちらの番号の伝票か言い切れないため、照会しませんでした。管理者に対応を確かめてもらってください。' })
            break
          default:
            setMessage({ kind: 'error', text: '照会できませんでした。状態を読み直しました。' })
        }
        onEncounterChanged()
        void load()
        return
      }
      if (p.status === 404) {
        setMessage({ kind: 'error', text: 'この受付が見つかりませんでした。受付一覧から開き直してください。' })
        return
      }
      // 照会は読むだけで、二度押しても照会の行が2つ残るだけ（14.4）。結果を読み直して、記録に残った照会があれば出す。
      setMessage({ kind: 'error', text: '照会できませんでした。会計の結果を読み直しました。時間をおいて、もう一度［会計の結果を照会する］を押してください。' })
      void load()
    } catch (error) {
      if (!alive.current) return
      if (error instanceof UnauthorizedError || error instanceof ForbiddenError) {
        const text = failure(error, '照会できませんでした')
        if (text !== '') setMessage({ kind: 'error', text })
        return
      }
      setMessage({ kind: 'error', text: '照会できたかどうか確かめられませんでした。会計の結果を読み直しました。通信を確かめて、必要ならもう一度［会計の結果を照会する］を押してください。' })
      void load()
    } finally {
      if (alive.current) {
        setInquiring(false)
        setFocusRequest((n) => n + 1)
      }
    }
  }

  // ---- 会計済み（重い操作。確かめの画面で患者と伝票を出してから。UI-5-1。14.6） ----

  const openConfirm = () => {
    if (settlement === null || settlement.inquiryId === null) return
    setMessage(null)
    markStart()
    setConfirm({ key: newKey(), inquiryId: settlement.inquiryId, phase: 'confirm' })
  }

  /** 結果が分かった：鍵を捨て、受付と会計の結果を読み直す。 */
  const settle = (text: Message | null) => {
    setConfirm(null)
    setPending(null)
    setMessage(text)
    setFocusRequest((n) => n + 1)
    onEncounterChanged()
    void load()
  }

  const sendConfirm = async (c: Confirm) => {
    setConfirm({ ...c, phase: 'sending' })
    const unknown = () => {
      if (alive.current) setConfirm({ ...c, phase: 'unknown' })
    }
    let r: Awaited<ReturnType<typeof confirmSettlement>>
    try {
      r = await confirmSettlement(encounterId, patient.patientId, c.inquiryId, c.key)
    } catch (error) {
      if (!alive.current) return
      if (error instanceof UnauthorizedError || error instanceof ForbiddenError) {
        const text = failure(error, '会計済みにできませんでした')
        setConfirm(null)
        setFocusRequest((n) => n + 1)
        if (text !== '') setMessage({ kind: 'error', text })
        return
      }
      // 応答が届かない・形が読めない：結果が分からない（同じ鍵で確かめ直す。二重には会計済みにならない）。
      unknown()
      return
    }
    if (!alive.current) return
    if (r.ok) {
      settle({ kind: 'done', text: '受付を「会計済み」にしました。' })
      return
    }
    const p = r.problem
    if (p.status >= 500) {
      unknown()
      return
    }
    if (p.status === 404) {
      settle({ kind: 'error', text: 'この受付か照会が見つかりませんでした。受付一覧から開き直してください。' })
      return
    }
    switch (p.type) {
      case 'encounter-already-settled':
        settle({ kind: 'warning', text: '既に会計済みです（別の職員・別の画面か、自動で会計済みになっています）。状態を読み直しました。' })
        return
      case 'settlement-inquiry-stale':
        settle({ kind: 'warning', text: '確かめの画面を開いた後に、この受付の照会か受付が変わりました。会計の結果を読み直しました。内容を確かめて、必要ならもう一度照会してください。' })
        return
      case 'settlement-not-found':
        settle({ kind: 'error', text: '最新の照会で伝票が見つかっていないため、会計済みにできません。会計の結果を読み直しました。' })
        return
      case 'settlement-patient-mismatch':
        settle({ kind: 'error', text: '要対応：最新の照会で患者が一致しなかったため、会計済みにできません。管理者にレセコンの患者番号の対応を確かめてもらってください。' })
        return
      case 'patient-link-changed':
        settle({ kind: 'error', text: '要対応：照会の後に、この患者のレセコンの患者番号の対応が変わりました。会計済みにしていません。管理者に対応を確かめてもらってください。' })
        return
      case 'receipt-visit-cancelled':
        settle({ kind: 'error', text: '照会の後にレセコンの受付が取り消されたため、会計済みにできません。' })
        return
      case 'receipt-visit-not-linked':
        settle({ kind: 'error', text: '照会の後にレセコンの受付との結び付けが外れたため、会計済みにできません。' })
        return
      case 'invoice-settled-elsewhere':
        settle({ kind: 'error', text: '要対応：この伝票は、別の受付の会計済みに先に使われました。会計済みにしていません。レセコンで伝票と受付を確かめてください。' })
        return
      case 'encounter-not-finished':
        settle({ kind: 'error', text: '記録が確定していない受付は、会計済みにできません。' })
        return
      case 'encounter-cancelled':
        settle({ kind: 'error', text: 'この受付は取り消されています。' })
        return
      case 'record-context-mismatch':
        setConfirm(null)
        setPending(null)
        setFocusRequest((n) => n + 1)
        setMessage({ kind: 'error', text: '開いている患者・受付と合いません。受付一覧から開き直してください。' })
        return
      default:
        settle({ kind: 'error', text: '会計済みにできませんでした。状態を読み直しました。内容を確かめて、もう一度操作してください。' })
    }
  }

  const closeConfirm = () => {
    if (confirm === null || confirm.phase === 'sending') return
    if (confirm.phase === 'unknown') setPending(confirm)
    setConfirm(null)
    setFocusRequest((n) => n + 1)
  }

  // ---- 描く ----

  const busy = loading || inquiring || confirm !== null
  const s = settlement
  const settled = encounter.status === 'settled'

  let body: ReactNode
  if (s === null) {
    body = loadError !== null ? <Notice kind="error">{loadError}</Notice> : <p role="status">会計の結果を読み込んでいます…</p>
  } else {
    const inquired =
      s.inquiredAt !== null ? (
        <p id="settlement-inquired">
          照会：{formatDateTime(s.inquiredAt)}（{s.inquiredBy === null ? '―' : staffName(s.inquiredBy)}）　この時点の、レセコンの値です。
        </p>
      ) : null
    let result: ReactNode
    switch (s.state) {
      case 'none':
        result = <p>まだ照会していません。{linked ? '' : 'レセコンの受付と結び付くと照会できます。'}</p>
        break
      case 'found':
        result = (
          <>
            {/* 左の面の幅に入るよう、列の見出しも伝票も2段にする（1段目に番号、2段目に金額の3列）。表の役割は、並べ方を変えても読み上げに残るよう書いておく */}
            <table role="table" className={styles.invoices} aria-describedby="settlement-inquired">
              <caption className="visually-hidden">この受付の伝票（レセコンの値。足し合わせていません）</caption>
              <thead role="rowgroup">
                <tr role="row">
                  <th role="columnheader" scope="col">伝票番号</th>
                  <th role="columnheader" scope="col">まとめ伝票番号</th>
                  <th role="columnheader" scope="col">請求額</th>
                  <th role="columnheader" scope="col">入金額</th>
                  <th role="columnheader" scope="col">未収</th>
                </tr>
              </thead>
              <tbody role="rowgroup">
                {s.invoices.map((i) => (
                  <tr role="row" key={i.invoiceNumber}>
                    <td role="cell" className={styles.number}>{i.invoiceNumber}</td>
                    <td role="cell" className={styles.number}>{i.groupInvoiceNumber ?? '―'}</td>
                    <td role="cell"><AmountCell amount={i.billed} kind="billed" /></td>
                    <td role="cell"><AmountCell amount={i.paid} kind="paid" /></td>
                    <td role="cell"><AmountCell amount={i.unpaid} kind="unpaid" /></td>
                  </tr>
                ))}
              </tbody>
            </table>
            <p className={styles.sub}>
              金額はレセコンの値をそのまま出しています（ZERO は計算・合計をしません）。
              {s.invoices.length > 1 ? '伝票が複数あるときは、伝票ごとに見てください。' : ''}
            </p>
          </>
        )
        break
      case 'not_found':
        result = <p>伝票はまだありません（レセコンで会計が確定していないか、この受付の伝票がありません）。</p>
        break
      case 'ambiguous':
        result = (
          <Notice kind="warning">
            <p>要対応：伝票が複数あり決められません。{ambiguousDetail(s.cause, s.candidateCount)}</p>
            <p>伝票・金額は出しません。この受付は照会からは会計済みにできません。レセコンで伝票と受付を確かめてください。</p>
          </Notice>
        )
        break
      case 'patient_mismatch':
        result = (
          <Notice kind="warning">
            <p>要対応：患者が一致しないため表示しません。</p>
            <p>レセコンが返した患者が、この受付の患者と合いませんでした。会計済みにはできません。管理者にレセコンの患者番号の対応を確かめてもらってください。</p>
          </Notice>
        )
        break
      case 'unavailable':
        result = (
          <Notice kind="warning">
            <p>取得できなかった（0円ではありません）。{unavailableDetail(s.cause)}</p>
            <p>時間をおいて、もう一度照会してください。</p>
          </Notice>
        )
        break
    }
    body = (
      <>
        {inquired}
        {result}
        {s.confirmation !== null && (
          <p>
            会計済み：{formatDateTime(s.confirmation.confirmedAt)}{'　'}
            {s.confirmation.mode === 'automatic' ? `自動（照会した職員：${staffName(s.confirmation.confirmedBy)}）` : staffName(s.confirmation.confirmedBy)}
          </p>
        )}
        {settled && s.confirmation === null && <p>受付の状態は「会計済み」です。</p>}
      </>
    )
  }

  const showInquire = canOperate && s !== null && s.canInquire
  const showConfirm = canOperate && s !== null && s.canConfirm && pending === null

  return (
    <section ref={sectionRef} aria-labelledby="settlement-title" className={className}>
      <h3 id="settlement-title" ref={headingRef} tabIndex={-1}>
        4. 会計の結果
      </h3>
      {body}
      {inquiring && <p role="status">照会しています…</p>}
      {(pending !== null || message !== null) && (
        <div ref={messageRef} className={styles.messages}>
          {pending !== null && <Notice kind="warning">{unknownText}</Notice>}
          {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
        </div>
      )}
      <div className={styles.ops}>
        {pending !== null && canOperate ? (
          <Button
            ref={actionRef}
            variant={primaryElsewhere ? 'normal' : 'primary'}
            disabled={busy}
            onClick={() => {
              markStart()
              setConfirm(pending)
            }}
          >
            会計済みになったか確かめる
          </Button>
        ) : (
          <>
            {showConfirm && (
              <Button ref={actionRef} variant="heavy" disabled={busy} onClick={openConfirm}>
                会計済みにする…
              </Button>
            )}
            {showInquire && (
              <Button ref={showConfirm ? undefined : actionRef} disabled={busy} onClick={() => void runInquiry()}>
                会計の結果を照会する
              </Button>
            )}
          </>
        )}
        {s === null && loadError !== null && (
          <Button ref={actionRef} disabled={loading} onClick={() => void load()}>
            会計の結果を読み直す
          </Button>
        )}
      </div>

      {confirm !== null && s !== null && s.state === 'found' && (
        <Dialog title="受付を会計済みにする" focusTitle onCancel={confirm.phase === 'sending' ? undefined : closeConfirm}>
          <DialogPatient
            label="対象の患者："
            name={patient.name}
            nameKana={patient.nameKana}
            patientNumber={<PatientNumber value={patient.patientNumber} />}
            birth={formatBirth(patient.birthDate, patient.age)}
            sex={sexLabels[patient.sex]}
            marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
          />
          <DialogContext>
            <p className={styles.line}>
              受付：診療日 {formatDate(encounter.serviceDate)}／{encounter.department.name}／担当 {staffName(encounter.attendingPhysician)}
            </p>
          </DialogContext>
          <DialogBody label="会計の結果">
            <div className={styles.stack}>
              <p>照会：{s.inquiredAt === null ? '―' : formatDateTime(s.inquiredAt)}（{s.inquiredBy === null ? '―' : staffName(s.inquiredBy)}）</p>
              <ul className={styles.invoiceList}>
                {s.invoices.map((i) => (
                  <li key={i.invoiceNumber}>
                    伝票番号 <span className={styles.number}>{i.invoiceNumber}</span>：請求額 {amountText(i.billed, 'billed')}／入金額 {amountText(i.paid, 'paid')}／未収{' '}
                    {amountText(i.unpaid, 'unpaid')}
                  </li>
                ))}
              </ul>
              <p>レセコンの画面で、この患者の会計（伝票番号・金額）と同じかを見比べてください。会計済みにした受付は、今の版では元に戻せません。</p>
            </div>
          </DialogBody>
          {confirm.phase === 'sending' && (
            <p role="status" ref={sendingRef} tabIndex={-1} className={styles.line}>
              会計済みにしています…
            </p>
          )}
          {confirm.phase === 'unknown' && (
            <div ref={unknownRef} tabIndex={-1}>
              <Notice kind="warning">{unknownText}</Notice>
            </div>
          )}
          <DialogActions
            cancel={
              <Button disabled={confirm.phase === 'sending'} onClick={closeConfirm}>
                やめる
              </Button>
            }
            action={
              <Button variant="heavy" disabled={confirm.phase === 'sending'} onClick={() => void sendConfirm(confirm)}>
                {confirm.phase === 'unknown' ? '会計済みになったか確かめる' : '会計済みにする'}
              </Button>
            }
          />
        </Dialog>
      )}
    </section>
  )
}
