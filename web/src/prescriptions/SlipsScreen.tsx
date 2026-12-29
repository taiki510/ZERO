// 画面 PS「処方箋」（docs/specs/prescription-slips.md 17.2。作業の型。見本 ps-screen.html・ps-inside.html・ps-blockers.html）。
// 開いている患者の1つの受付の、処方・刷れない理由・知らせ・発行した紙（左）と、印刷の前の見本か控え（右）を出し、下の帯から印刷・再発行する。
// - 8.1 の応答は、患者と受付が開いているものと合うときだけ出す。後から頼んだ読みだけを当てる（HZ-006）。
// - 選んだ処方は処方の ID で持ち、読み直しで並びが変わっても別の処方に移らない（HZ-562）。
// - 自動では読み直さない（刷る前に必ず窓を開いて 8.1 を読み直す。17.13）。
import { DocumentCountsLine, type DocumentCountsUse } from '../documents/DocumentCountsLine'
import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type AccessReason, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { fetchEncounter, type EncounterDetail } from '../reception/api'
import { InsuranceDialog } from '../reception/InsuranceDialog'
import { Button, formatTime, Mark, Notice, Panel, PatientNumber, StateLabel, ZeroLook } from '../ui'
import { getEncounterSlips, getSlipCopy, recordHandover, type EncounterSlips, type IssuedSlip, type SlipDocument, type SlipPrescription } from './slipsApi'
import { CONTEXT_MISMATCH, DENIED, ReasonDeclinedError, useAlive, useWithReason, type SlipMessage, type SlipVisit } from './slipFlow'
import { VisitText } from './slipShared'
import { SlipIssueDialog } from './SlipIssueDialog'
import { SettleDialog, WaiverDialog } from './SlipRecordDialogs'
import { SlipPaper } from './SlipPaper'
import {
  blockerLines,
  doctorText,
  firstLateText,
  handoverAdvice,
  handoverTime,
  isCancelled,
  isInside,
  issueText,
  nothingToPrint,
  pagesText,
  prescriptionHeading,
  prescriptionTarget,
  settlementText,
  shortDateTime,
  slipForm,
  slipStatusText,
  staffNameIn,
  waiverReasonText,
} from './slipText'
import styles from './Slips.module.css'

export type SlipsBack = { readonly label: string; readonly run: () => void }

type Props = {
  /** 文書の件数の1行（読める職種だけ。documents.md 20.6 の2）。 */
  documents?: DocumentCountsUse | undefined
  patient: PatientDetail
  encounterId: string
  /** 患者を開いたときの理由（読みと発行に付ける。9.2）。 */
  accessReason: AccessReason | null
  /** 開いたときに選んでおく処方（この患者の処方箋・対応待ちの一覧から開いたとき）。なければ刷れる処方のうち最初のもの。 */
  initialPrescriptionId: string | null
  myName: string
  /** 発行・交付・始末（prescription.print）。 */
  canPrint: boolean
  /** 出さないの記録（order.confirm。医師だけ）。 */
  canWaive: boolean
  /** ［保険と資格確認］（appointment.manage と insurance.record.view）。 */
  canInsurance: boolean
  /** 開いた元の一覧に戻る（一覧から開いたときだけ）。 */
  back: SlipsBack | null
  onReception: (() => void) | null
  /** 開く理由を選ばせる窓（枠が持つ）。選んだ理由は、開いた患者の理由としても持つ。null は選ばずに閉じた。 */
  askReason: () => Promise<AccessReason | null>
  /** 発行の応答が、この画面が消えた後に届いた。 */
  onLateIssue: (result: 'issued' | 'unknown') => void
  /** 紙の状態が変わった（対応待ちの件数を読み直す）。 */
  onChanged: () => void
}

/** 受付1件（時刻・診療科・担当医）。読めなくても PS は止めない（17.18）。ログアウトだけは枠に知らせる。 */
async function readEncounter(encounterId: string): Promise<EncounterDetail | null> {
  try {
    const r = await fetchEncounter(encounterId)
    return r.ok ? r.value : null
  } catch (e) {
    if (e instanceof UnauthorizedError) throw e
    return null
  }
}

type Loaded = { readonly slips: EncounterSlips; readonly at: Date }

type Failure = 'failed' | 'denied' | 'reason'

type Copy = { readonly prescriptionId: string; readonly slip: IssuedSlip; readonly state: 'loading' | 'failed' | { readonly document: SlipDocument } }

/** 開いている窓。n は開いた回で、開き直すたびに窓を作り直す（前の窓の選び・requestId を残さない。HZ-564）。 */
type Window =
  | { readonly kind: 'issue'; readonly rx: SlipPrescription; readonly n: number }
  | { readonly kind: 'settle'; readonly rx: SlipPrescription; readonly slip: IssuedSlip; readonly n: number }
  | { readonly kind: 'waive'; readonly rx: SlipPrescription; readonly n: number }
  | { readonly kind: 'insurance'; readonly reason: AccessReason | null; readonly n: number }

export function SlipsScreen({ patient, encounterId, accessReason, initialPrescriptionId, myName, canPrint, canWaive, canInsurance, back, onReception, askReason, onLateIssue, onChanged, documents }: Props) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const [data, setData] = useState<Loaded | null>(null)
  /** 対象の受付。読み直しに失敗しても残す（開いている窓の対象が消えないように）。 */
  const [visit, setVisit] = useState<SlipVisit | null>(null)
  const encounterRef = useRef<EncounterDetail | null>(null)
  const [busy, setBusy] = useState(true)
  const [failure, setFailure] = useState<Failure | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(initialPrescriptionId)
  const [message, setMessage] = useState<(SlipMessage & { n: number }) | null>(null)
  const [window_, setWindow] = useState<Window | null>(null)
  const opened = useRef(0)
  const [copy, setCopy] = useState<Copy | null>(null)
  const generation = useRef(0)
  const copyRound = useRef(0)

  const { withReason, reasonRef } = useWithReason(accessReason, askReason, alive)

  /** 8.1（と、まだ読んでいなければ受付1件）を読む。画面に当てた値を返す。読めなければ中身を消して失敗を出し、null を返す。 */
  const load = useCallback(async (): Promise<EncounterSlips | null> => {
    const mine = ++generation.current
    setBusy(true)
    const fail = (why: Failure): null => {
      if (alive.current && mine === generation.current) {
        setData(null)
        setCopy(null)
        setFailure(why)
        setBusy(false)
      }
      return null
    }
    try {
      const [slips, found] = await withReason((reason) => Promise.all([getEncounterSlips(encounterId, reason), encounterRef.current ?? readEncounter(encounterId)]))
      if (!alive.current) return null
      if (!slips.ok) return fail('failed')
      // 開いている患者・受付のものでない応答は出さない（HZ-006）
      if (slips.value.patientId !== patient.patientId || slips.value.encounterId !== encounterId) return fail('failed')
      if (found !== null && (found.patientId !== patient.patientId || found.encounterId !== encounterId)) return fail('failed')
      if (mine !== generation.current) return slips.value
      encounterRef.current = found
      setVisit({ detail: found, serviceDate: slips.value.serviceDate, isToday: slips.value.serviceDateIsToday })
      setData({ slips: slips.value, at: new Date() })
      setSelectedId((cur) => {
        const list = slips.value.prescriptions
        if (cur !== null && list.some((p) => p.prescriptionId === cur)) return cur
        return (list.find((p) => p.previewDigest !== null) ?? list.at(0))?.prescriptionId ?? null
      })
      setFailure(null)
      setBusy(false)
      return slips.value
    } catch (e) {
      if (!alive.current) return null
      if (e instanceof UnauthorizedError) {
        env.onUnauthorized()
        return fail('failed')
      }
      if (e instanceof ReasonDeclinedError) return fail('reason')
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        return fail('denied')
      }
      return fail('failed')
    }
  }, [alive, encounterId, env, patient.patientId, withReason])

  useEffect(() => {
    const gen = generation
    void (async () => {
      await load()
    })()
    return () => {
      gen.current++
    }
  }, [load])

  // 開いたとき：操作の帯の印刷のボタンに、刷れなければ「刷れない理由」にフォーカスを置く（17.14）
  const printRef = useRef<HTMLButtonElement>(null)
  const blockersRef = useRef<HTMLDivElement>(null)
  const placed = useRef(false)
  const ready = data !== null
  useEffect(() => {
    if (!ready || placed.current) return
    placed.current = true
    if (printRef.current !== null && !printRef.current.disabled) printRef.current.focus()
    else blockersRef.current?.focus()
  }, [ready])

  // 知らせを出したら、知らせにフォーカスを移す（押したボタン・窓が消えても、body に落とさない。17.3・17.6）
  const messageRef = useRef<HTMLDivElement>(null)
  const messageN = message?.n ?? null
  useEffect(() => {
    if (messageN !== null) messageRef.current?.focus()
  }, [messageN])
  const say = (next: SlipMessage | undefined) => setMessage(next === undefined ? null : { ...next, n: ++opened.current })

  const open = (next: { [K in Window['kind']]: Omit<Extract<Window, { kind: K }>, 'n'> }[Window['kind']]) => {
    setMessage(null)
    setRowMessage(null)
    setWindow({ ...next, n: ++opened.current } as Window)
  }
  const closeWindow = (next?: SlipMessage) => {
    setWindow(null)
    say(next)
  }
  // 印刷の窓を知らせなしで閉じたら、帯のボタンに戻す（窓が開く前のフォーカスが失われていたとき。UI-7-6）
  const wasIssuing = useRef(false)
  const issuing = window_?.kind === 'issue'
  useEffect(() => {
    const closed = wasIssuing.current && !issuing
    wasIssuing.current = issuing
    if (closed && (document.activeElement === null || document.activeElement === document.body)) printRef.current?.focus()
  }, [issuing])

  // ---- 交付の記録（17.5）。紙の行と、印刷の後の窓から ----
  const [rowMessage, setRowMessage] = useState<(SlipMessage & { slipId: string }) | null>(null)
  const [handing, setHanding] = useState<string | null>(null)
  const handingRef = useRef(false)
  /** 結果が分からない間は、同じ紙に同じ requestId で送り直す（二重に記録しない）。 */
  const handoverRequests = useRef(new Map<string, string>())
  const rowsRef = useRef<HTMLDivElement>(null)
  const focusRow = useRef<string | null>(null)
  useEffect(() => {
    // 記録すると押したボタンが消えるので、紙の行に置く（フォーカスを body に落とさない）
    const id = focusRow.current
    if (id === null || window_ !== null) return
    focusRow.current = null
    if (document.activeElement !== null && document.activeElement !== document.body) return
    rowsRef.current?.querySelector<HTMLElement>(`[data-slip-id="${CSS.escape(id)}"]`)?.focus()
  }, [data, rowMessage, window_])

  const handOver = async (slipId: string): Promise<'close' | 'stay'> => {
    if (handingRef.current) return 'stay'
    handingRef.current = true
    setHanding(slipId)
    setRowMessage(null)
    const requestId = handoverRequests.current.get(slipId) ?? crypto.randomUUID()
    handoverRequests.current.set(slipId, requestId)
    let listed = true
    const settle = (next: SlipMessage): 'close' => {
      handoverRequests.current.delete(slipId)
      if (listed) {
        focusRow.current = slipId
        setRowMessage({ ...next, slipId })
      } else say(next)
      return 'close'
    }
    try {
      const r = await recordHandover(slipId, { requestId, patientId: patient.patientId, encounterId })
      if (!alive.current) return 'close'
      if (!r.ok && r.problem.status >= 500) throw new Error('結果が分からない')
      const next = await load()
      if (!alive.current) return 'close'
      // 読み直しに失敗すると紙の行が消える。「渡さずに」などの文が消えないよう、左の面の先頭に出す
      listed = next !== null
      onChanged()
      if (r.ok) return settle({ kind: 'done', text: '渡したと記録しました。' })
      const { type, body } = r.problem
      if (type === 'slip-already-handed-over') {
        const by = staffNameIn(next, body.handedBy)
        const at = typeof body.handedAt === 'string' ? formatTime(body.handedAt) : '時刻は不明'
        return settle({ kind: 'warning', text: by !== null && by === myName ? `あなたが先に記録しています（${at}）。` : `この紙は別の職員${by !== null ? `（${by}）` : ''}が先に渡したと記録しました（${at}）。` })
      }
      if (type === 'correction-in-progress') return settle({ kind: 'warning', text: `記録していません。${doctorText(staffNameIn(next, body.author))}が処方を訂正中です。この紙を渡さずに医師に確かめてください。` })
      if (type === 'slip-not-current') return settle({ kind: 'warning', text: 'この紙は古い版の紙になりました。渡さずに、処方箋の一覧を確かめてください。' })
      if (type === 'prescription-context-mismatch') return settle({ kind: 'error', text: CONTEXT_MISMATCH })
      return settle({ kind: 'error', text: `渡したと記録できませんでした。何も記録していません。紙の状態を確かめてください。（${type === '' ? '符号なし' : type}）` })
    } catch (e) {
      if (!alive.current) return 'close'
      if (e instanceof UnauthorizedError) {
        env.onUnauthorized()
        return 'close'
      }
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        setRowMessage({ kind: 'error', text: DENIED, slipId })
        return 'stay'
      }
      setRowMessage({ kind: 'error', text: '渡したと記録できたかどうか確かめられませんでした。もう一度［渡したと記録する］を押してください（同じ内容で確かめるので、二重には記録しません）。', slipId })
      return 'stay'
    } finally {
      handingRef.current = false
      if (alive.current) setHanding(null)
    }
  }

  // ---- 控え（7.5・17.5）：右の面に出す。後から選んだ紙だけを、ID が合うときだけ出す（HZ-006・HZ-562） ----
  const openCopy = async (rx: SlipPrescription, slip: IssuedSlip) => {
    const mine = ++copyRound.current
    const { prescriptionId } = rx
    setSelectedId(prescriptionId)
    setCopy({ prescriptionId, slip, state: 'loading' })
    const settle = (state: Copy['state']) => {
      if (alive.current && mine === copyRound.current) setCopy({ prescriptionId, slip, state })
    }
    try {
      const r = await withReason((reason) => getSlipCopy(slip.slipId, reason))
      const mismatched = r.ok && (r.value.slipId !== slip.slipId || r.value.prescriptionId !== prescriptionId || r.value.patientId !== patient.patientId || r.value.encounterId !== encounterId)
      settle(!r.ok || mismatched ? 'failed' : { document: r.value.document })
    } catch (e) {
      if (!alive.current) return
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      else if (e instanceof ForbiddenError) env.onForbidden()
      settle('failed')
    }
  }
  const closeCopy = () => {
    copyRound.current++
    setCopy(null)
  }
  /** ［印刷の前の見本に戻る］・［控えを閉じる］：押したボタンは控えと一緒に消えるので、消える前にその紙の［控えを見る］に移す（UI-7-6。17.14）。 */
  const leaveCopy = (slipId: string) => {
    rowsRef.current?.querySelector<HTMLElement>(`[data-slip-id="${CSS.escape(slipId)}"] [data-open-copy]`)?.focus()
    closeCopy()
  }
  const select = (prescriptionId: string) => {
    closeCopy()
    setSelectedId(prescriptionId)
  }

  // ---- ［保険と資格確認］（17.6）。閉じたら読み直し、押したボタンが消えていたら「刷れない理由」に置く ----
  const closeInsurance = () => {
    setWindow(null)
    void load().then(() => {
      window.setTimeout(() => {
        if (alive.current && (document.activeElement === null || document.activeElement === document.body)) blockersRef.current?.focus()
      }, 0)
    })
  }

  const prescriptions = data?.slips.prescriptions ?? []
  const selectedIndex = prescriptions.findIndex((p) => p.prescriptionId === selectedId)
  const selected = selectedIndex < 0 ? null : prescriptions[selectedIndex]
  const shownCopy = copy !== null && selected !== null && copy.prescriptionId === selected.prescriptionId ? copy : null

  return (
    <section aria-labelledby="slips-title" className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id="slips-title" className={styles.title}>
            処方箋
          </h1>
          <span>
            <strong>{patient.name}</strong>（患者ID <PatientNumber value={patient.patientNumber} />）
          </span>
          {visit !== null && data !== null && <VisitText visit={visit} />}
          <span className={styles.spacer} />
          <span role="status" className={styles.muted}>
            {busy ? '読み込んでいます…' : data === null ? '' : `${formatTime(data.at)} 時点の内容`}
          </span>
          <Button
            onClick={() => {
              setMessage(null)
              setRowMessage(null)
              void load()
            }}
          >
            読み直す
          </Button>
          {back !== null && <Button onClick={back.run}>{back.label}</Button>}
          {onReception !== null && <Button onClick={onReception}>受付一覧に戻る</Button>}
        </div>
        {documents !== undefined && <DocumentCountsLine use={documents} />}
        <div className={styles.grid}>
          <div className={styles.pane}>
            <Panel title={`この受付の院外処方${data === null ? '' : `（${prescriptions.length}件）`}`}>
              <div className={styles.stack}>
                {message !== null && (
                  <div ref={messageRef} tabIndex={-1} className={styles.stack}>
                    <Notice kind={message.kind}>{message.text}</Notice>
                    {message.more !== undefined && <Notice kind="warning">{message.more}</Notice>}
                  </div>
                )}
                {data === null && busy && <p role="status">処方箋の一覧を読み込んでいます…</p>}
                {failure === 'failed' && <Notice kind="error">処方箋の一覧を読み込めませんでした。［読み直す］を押してください。</Notice>}
                {failure === 'denied' && <Notice kind="error">この画面を使う権限がありません。必要なら管理者に頼んでください。</Notice>}
                {failure === 'reason' && <Notice kind="warning">この患者を開く理由を選んでいないため、処方箋を出していません。［読み直す］を押すと、理由を選べます。</Notice>}
                {data !== null && prescriptions.length === 0 && <p>この受付に、院外処方の確定したものはありません。</p>}
                {data !== null && (
                  <div ref={rowsRef} className={styles.stack}>
                    {prescriptions.map((rx) => (
                      <PrescriptionBlock
                        key={rx.prescriptionId}
                        rx={rx}
                        serviceDate={data.slips.serviceDate}
                        selectable={prescriptions.length > 1}
                        selected={rx === selected}
                        onSelect={() => select(rx.prescriptionId)}
                        canPrint={canPrint}
                        handing={handing}
                        rowMessage={rowMessage}
                        blockersRef={rx === selected ? blockersRef : null}
                        onInsurance={canInsurance ? () => open({ kind: 'insurance', reason: reasonRef.current }) : null}
                        onHandOver={(slip) => void handOver(slip.slipId)}
                        onSettle={(slip) => open({ kind: 'settle', rx, slip })}
                        onCopy={(slip) => void openCopy(rx, slip)}
                      />
                    ))}
                  </div>
                )}
              </div>
            </Panel>
          </div>
          <div className={styles.pane}>
            {shownCopy !== null ? <CopyPane copy={shownCopy} onClose={() => leaveCopy(shownCopy.slip.slipId)} noPreview={selected !== null && nothingToPrint(selected)} /> : <PreviewPane rx={selected} />}
          </div>
        </div>
        {selected !== null && (
          <section aria-label="処方箋の操作" className={styles.band}>
            <span className={styles.strong}>
              対象：{prescriptionTarget(selected)}
              {prescriptions.length > 1 && `　${prescriptions.length}つのうち${selectedIndex + 1}つ目`}
            </span>
            {nothingToPrint(selected) ? (
              <span>刷る処方箋はありません</span>
            ) : (
              canPrint && (
                <Button
                  ref={printRef}
                  variant="primary"
                  disabled={selected.previewDigest === null}
                  disabledReason="印刷できない理由：左の面の「刷れない理由」を見てください"
                  onClick={() => open({ kind: 'issue', rx: selected })}
                >
                  {slipForm(selected) === 'reissue' ? '再発行する' : '内容を確かめて印刷する'}
                </Button>
              )
            )}
            {/* 出さないの記録は医師だけ。印刷のボタンから離して右の端に置く（UI-2-6） */}
            {canWaive && selected.newVersionPending && !nothingToPrint(selected) && (
              <>
                <span className={styles.spacer} />
                <Button onClick={() => open({ kind: 'waive', rx: selected })}>この版の処方箋を出さないと記録する</Button>
              </>
            )}
          </section>
        )}
        {window_ !== null && visit !== null && window_.kind === 'issue' && (
          <SlipIssueDialog
          documents={documents}
            key={window_.n}
            patient={patient}
            visit={visit}
            encounterId={encounterId}
            initial={window_.rx}
            load={load}
            withReason={withReason}
            onClose={closeWindow}
            onLate={(result) => {
              // 同じ画面のまま窓だけ閉じた：読み直して、紙の一覧で確かめてもらう。画面ごと消えていれば枠が知らせる（17.3 の2）
              if (alive.current) void load()
              else if (result !== 'refused') onLateIssue(result)
              onChanged()
            }}
            onIssued={onChanged}
            onHandover={handOver}
            handover={{ busy: handing !== null, message: rowMessage, slipId: rowMessage?.slipId ?? null }}
            onReissue={() => open({ kind: 'issue', rx: selected ?? window_.rx })}
          />
        )}
        {window_ !== null && visit !== null && window_.kind === 'settle' && (
          <SettleDialog
            key={window_.n}
            patient={patient}
            visit={visit}
            encounterId={encounterId}
            rx={window_.rx}
            slip={window_.slip}
            myName={myName}
            load={load}
            onClose={(next) => {
              closeWindow(next)
              onChanged()
            }}
          />
        )}
        {window_ !== null && visit !== null && window_.kind === 'waive' && (
          <WaiverDialog
            key={window_.n}
            patient={patient}
            visit={visit}
            encounterId={encounterId}
            rx={window_.rx}
            myName={myName}
            load={load}
            onClose={(next) => {
              closeWindow(next)
              onChanged()
            }}
          />
        )}
      </ZeroLook>
      {/* 受付一覧と同じ窓（見た目の載せ替えの前なので、見た目の決まりの形の外に置く） */}
      {window_ !== null && visit !== null && window_.kind === 'insurance' && (
        <InsuranceDialog
          key={window_.n}
          row={{ ...patient, hasActiveIdentityLink: patient.identityLinks.length > 0, encounterId, acceptedAt: visit.detail?.acceptedAt ?? null, department: visit.detail?.department ?? null }}
          pastServiceDate={visit.isToday ? null : visit.serviceDate}
          accessReason={window_.reason}
          askReason={askReason}
          onClose={closeInsurance}
        />
      )}
    </section>
  )
}

/** 処方のまとまり：見出し → 刷れない理由 → 知らせ → 発行した紙（17.2）。 */
function PrescriptionBlock({
  rx,
  serviceDate,
  selectable,
  selected,
  onSelect,
  canPrint,
  handing,
  rowMessage,
  blockersRef,
  onInsurance,
  onHandOver,
  onSettle,
  onCopy,
}: {
  rx: SlipPrescription
  serviceDate: string
  selectable: boolean
  selected: boolean
  onSelect: () => void
  canPrint: boolean
  handing: string | null
  rowMessage: (SlipMessage & { slipId: string }) | null
  blockersRef: React.RefObject<HTMLDivElement | null> | null
  onInsurance: (() => void) | null
  onHandOver: (slip: IssuedSlip) => void
  onSettle: (slip: IssuedSlip) => void
  onCopy: (slip: IssuedSlip) => void
}) {
  const heading = prescriptionHeading(rx)
  const lines = blockerLines(rx.blockers, rx.correctionInProgress?.author.displayName ?? null)
  const latestFirst = [...rx.slips].reverse()
  return (
    <div className={`${styles.block} ${selectable && selected ? styles.selected : ''}`}>
      <div className={styles.blockHead}>
        <h3 className={styles.blockTitle}>
          {selectable ? (
            <button type="button" className={styles.pick} aria-pressed={selected} onClick={onSelect}>
              {heading}
            </button>
          ) : (
            heading
          )}
        </h3>
        {selectable && selected && <span className={styles.strong}>選択中</span>}
        {isCancelled(rx) && <StateLabel kind="voided" />}
        {rx.correctionInProgress !== null && <Mark kind="caution">{`訂正中（医師 ${rx.correctionInProgress.author.displayName ?? '氏名不明'}）`}</Mark>}
        {rx.finalized !== null && (
          <span className={styles.muted}>
            確定 {shortDateTime(rx.finalized.finalizedAt)} {rx.finalized.finalizedBy.displayName ?? '不明な職員'}
          </span>
        )}
      </div>
      <div ref={blockersRef} tabIndex={-1}>
        {lines.length === 0 ? (
          <p className={styles.muted}>刷れない理由：なし</p>
        ) : (
          <>
            <p className={styles.strong}>刷れない理由：</p>
            <ul className={styles.blockers}>
              {lines.map((l) => (
                <li key={l.text}>
                  {l.text}
                  {l.insurance && onInsurance !== null && (
                    <>
                      {' '}
                      <Button onClick={onInsurance}>保険と資格確認</Button>
                    </>
                  )}
                </li>
              ))}
            </ul>
          </>
        )}
      </div>
      <Notices rx={rx} serviceDate={serviceDate} />
      {latestFirst.length > 0 && (
        <>
          <p className={styles.strong}>発行した紙（{latestFirst.length}枚。新しい順）</p>
          <ul className={styles.slips} aria-label={`${heading}の発行した紙`}>
            {latestFirst.map((slip) => (
              <SlipRow
                key={slip.slipId}
                slip={slip}
                rx={rx}
                canPrint={canPrint}
                handing={handing === slip.slipId}
                message={rowMessage !== null && rowMessage.slipId === slip.slipId ? rowMessage : null}
                onHandOver={() => onHandOver(slip)}
                onSettle={() => onSettle(slip)}
                onCopy={() => onCopy(slip)}
              />
            ))}
          </ul>
        </>
      )}
    </div>
  )
}

/** 処方ごとの知らせ（あるときだけ。17.2 の3 の順）。 */
function Notices({ rx, serviceDate }: { rx: SlipPrescription; serviceDate: string }) {
  const outdated = rx.slips.filter((s) => s.status === 'outdated')
  const inside = isInside(rx)
  const cancelled = isCancelled(rx)
  const waiver = rx.slipWaiver
  const changed = rx.slips.filter((s) => s.status === 'current' && s.insuranceChangedSincePrint)
  return (
    <>
      {rx.firstSlipAfterServiceDate && rx.preview !== null && !nothingToPrint(rx) && <Notice kind="warning">{firstLateText(serviceDate, rx.preview)}</Notice>}
      {rx.settlementRequired && outdated.length > 0 && (
        <Notice kind="warning">
          <div>
            {cancelled
              ? '処方が取消され、次の紙は古い版の紙になりました。'
              : inside
                ? `処方が第${rx.versionNumber}版（院内）に訂正され、次の紙は古い版の紙になりました。院内で薬を渡すので、この紙が薬局で使われると薬が二重に渡ります。`
                : `処方が第${rx.versionNumber}版に訂正され、次の紙は古い版の紙になりました。`}
            1枚ずつ［始末を記録する］で記録してください。
          </div>
          <ul className={styles.blockers}>
            {outdated.map((s) => (
              <li key={s.slipId}>
                第{s.issueNumber}回（発行の番号 <span className={styles.mono}>{s.slipLabel}</span>）：{handoverAdvice(s)}
              </li>
            ))}
          </ul>
        </Notice>
      )}
      {rx.newVersionPending && !nothingToPrint(rx) && (
        <Notice kind="warning">訂正の後の版（第{rx.versionNumber}版）の処方箋をまだ刷っていません。刷るか出さないかを医師に確かめてください。</Notice>
      )}
      {waiver !== null && (
        <Notice kind="info">
          {doctorText(waiver.recordedBy.displayName)}がこの版の処方箋を出さないと記録しました（{sameDay(waiver.recordedAt, serviceDate) ? formatTime(waiver.recordedAt) : shortDateTime(waiver.recordedAt)}。理由：{waiverReasonText(waiver)}）。
        </Notice>
      )}
      {rx.insuranceOutOfPeriod && !nothingToPrint(rx) && <Notice kind="warning">保険の有効期間の外です（交付年月日の時点）</Notice>}
      {changed.length > 0 && !nothingToPrint(rx) && (
        <Notice kind="warning">{changed.map((s) => `第${s.issueNumber}回`).join('・')}の紙を刷った後に、紙の保険が直されたか取り消されています。紙の保険を、今の保険と見比べてください。</Notice>
      )}
    </>
  )
}

const sameDay = (at: string, date: string) => shortDateTime(at).slice(0, 5) === date.slice(5).replace('-', '/')

const rowLook: Record<string, string | undefined> = { replaced: styles.slipGray, settled: styles.slipGray, outdated: styles.slipOutdated }

/** 発行した紙1枚（1行・2段）。どの紙かは、回・版・発行の番号を文字で出す。 */
function SlipRow({
  slip,
  rx,
  canPrint,
  handing,
  message,
  onHandOver,
  onSettle,
  onCopy,
}: {
  slip: IssuedSlip
  rx: SlipPrescription
  canPrint: boolean
  handing: boolean
  message: SlipMessage | null
  onHandOver: () => void
  onSettle: () => void
  onCopy: () => void
}) {
  const current = slip.status === 'current'
  return (
    <li className={`${styles.slip} ${rowLook[slip.status] ?? ''}`} data-slip-id={slip.slipId} tabIndex={-1}>
      <div className={styles.slipLine}>
        <strong>{issueText(slip)}</strong>
        <span>版{slip.versionNumber}</span>
        <span>
          発行 {shortDateTime(slip.issuedAt)} {slip.issuedBy.displayName ?? '不明な職員'}
        </span>
        <span>
          発行の番号 <span className={styles.mono}>{slip.slipLabel}</span>
        </span>
      </div>
      <div className={styles.slipLine}>
        <span className={styles.slipState}>状態：{slipStatusText(slip.status, slip.settlement?.outcome ?? null)}</span>
        <span>交付：{slip.handover === null ? '記録がありません' : `記録あり ${handoverTime(slip)} ${slip.handover.handedBy.displayName ?? '不明な職員'}`}</span>
        <span>
          始末：
          {slip.settlement === null
            ? '―'
            : `${settlementText(slip.settlement.outcome)} ${shortDateTime(slip.settlement.settledAt)} ${slip.settlement.settledBy.displayName ?? '不明な職員'}${slip.settlement.note !== null ? `（${slip.settlement.note}）` : ''}`}
        </span>
      </div>
      {current && rx.correctionInProgress !== null && (
        <Notice kind="warning">{doctorText(rx.correctionInProgress.author.displayName)}が処方を訂正中です。この紙を渡さずに医師に確かめてください。</Notice>
      )}
      {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
      <div className={styles.slipActions}>
        {canPrint && current && slip.handover === null && (
          <Button busy={handing} busyText="記録しています…" onClick={onHandOver}>
            渡したと記録する
          </Button>
        )}
        {canPrint && slip.status !== 'settled' && (
          <Button variant={slip.status === 'outdated' ? 'normal' : 'quiet'} onClick={onSettle}>
            始末を記録する
          </Button>
        )}
        <Button variant="quiet" data-open-copy="" onClick={onCopy}>
          控えを見る
        </Button>
      </div>
    </li>
  )
}

/** 右の面：印刷の前の見本。下書きと同じ淡い地にし、まだ発行していないことを文字で出す（UI-4-1）。 */
function PreviewPane({ rx }: { rx: SlipPrescription | null }) {
  if (rx === null) {
    return (
      <Panel title="印刷の前の見本">
        <p className={styles.muted}>出すものがありません。</p>
      </Panel>
    )
  }
  if (nothingToPrint(rx)) {
    return (
      <Panel title="印刷の前の見本（なし）">
        <p>この処方の処方箋は刷れません。前に発行した紙の中身は、紙の行の［控えを見る］で見られます。</p>
      </Panel>
    )
  }
  if (rx.preview === null) {
    return (
      <Panel title="印刷の前の見本（なし）">
        <p>左の面の「刷れない理由」のため、見本を作れません。</p>
      </Panel>
    )
  }
  return (
    <Panel title="印刷の前の見本（まだ発行していません）">
      <div className={styles.preview}>
        <p className={styles.strong}>{pagesText(rx.preview)}</p>
        <SlipPaper content={rx.preview} slipLabel={null} />
      </div>
    </Panel>
  )
}

/** 右の面：発行した紙の控え。灰系の地にし、印刷用でないことを文字で出す（HZ-565）。 */
function CopyPane({ copy, onClose, noPreview }: { copy: Copy; onClose: () => void; noPreview: boolean }) {
  const nth = `第${copy.slip.issueNumber}回`
  const back = <Button onClick={onClose}>{noPreview ? '控えを閉じる' : '印刷の前の見本に戻る'}</Button>
  if (copy.state === 'loading') {
    return (
      <Panel title="控え" actions={back}>
        <p role="status">{nth}の控えを読み込んでいます…</p>
      </Panel>
    )
  }
  if (copy.state === 'failed') {
    return (
      <Panel title="控え" actions={back}>
        <Notice kind="error">{nth}の控えを読み込めませんでした。紙の行の［控えを見る］をもう一度押してください。</Notice>
      </Panel>
    )
  }
  return (
    <Panel title={`控え（印刷用ではありません）　${nth}　発行の番号 ${copy.slip.slipLabel}`} actions={back}>
      <div className={`${styles.preview} ${styles.copy}`}>
        <SlipPaper content={copy.state.document} slipLabel={copy.state.document.slipLabel} />
      </div>
    </Panel>
  )
}
