// 栄養指導の依頼（NQ1。docs/specs/lab-orders-and-nutrition-requests.md 14.4・14.5・14.8。見本 design/mocks/nr-detail.html・nr-void.html・nr-ack.html）。
// 管理栄養士が、開いた患者の依頼を読み、引き受ける。取消された依頼は、取消を確かめたと記録する。
// - 「開いた回」：依頼を開くたびに、枠がこの部品を作り直す（key に開いた番号 n。同じ患者の別の依頼・同じ依頼の開き直しでも）。
//   部品が消えた後に届いた応答は、成功でも失敗でも捨てる（別の依頼に「引き受けました」と出さない。HZ-007・HZ-510）。
// - 応答の patientId・nutritionRequestId を、開いている患者・開いた依頼と照らし、違えば中身も操作も出さない。
// - 書き込みを送ったら、それより前に頼んだ読みの応答は使わない（引き受けた後の札が「引き受け待ち」に戻らない。14.4 の5）。
import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, formatDate, formatDateTime, formatTime, Notice, PatientNumber, ZeroLook, type NoticeKind } from '../ui'
import { acceptNutritionRequest, acknowledgeCancellation, fetchNutritionRequest, parseAcceptance, recordStateOf, type Acceptance, type NutritionRequestDetail } from './api'
import styles from './NutritionRequestScreen.module.css'
import { RequestStateMark, RequestTextList } from './RequestParts'
import { causeText, requestState, staffName, timeOrDate, voidedText } from './text'

type Props = {
  patient: PatientDetail
  nutritionRequestId: string
  /** 患者を開いたときの理由（そのまま渡し、もう一度選ばせない。14.4 の2）。 */
  accessReason: string | null
  /** 今の職員の名前（引き受けた人の表示と、「別の職員か」の見分けに使う）。 */
  myName: string
  /** ［栄養指導の一覧に戻る］。 */
  onBack: () => void
  /** ［栄養指導の記録を書く］［書きかけの記録を開く］（この依頼を選んだ状態で画面 N を開く。nutrition-records.md 15.3）。 */
  onOpenRecord: () => void
}

const wrongPatientText = 'この依頼は、開いている患者のものではないため表示していません。栄養指導の一覧に戻り、開き直してください。'
const wrongRequestText = '開いた依頼と違う依頼が届いたため、表示していません。栄養指導の一覧に戻り、開き直してください。'
const notFoundText = 'この依頼は見つかりませんでした。一覧を読み直してください。'
const deniedText = 'この操作の権限がありません。必要なら管理者に頼んでください。'

/** 引き受けた後、次のボタンを押せない形にしておく長さ。 */
const afterAcceptMs = 600

type Reading = 'loading' | 'ok' | 'failed'
type Message = { kind: NoticeKind; text: string; n: number }

export function NutritionRequestScreen({ patient, nutritionRequestId, accessReason, myName, onBack, onOpenRecord }: Props) {
  const env = useContext(PatientsEnvContext)
  const [data, setData] = useState<NutritionRequestDetail | null>(null)
  const [reading, setReading] = useState<Reading>('loading')
  /** 中身を出してはいけないとき（照合が合わない・見つからない・権限がない）の文。出したら、読み直しも操作も置かない。 */
  const [blocked, setBlocked] = useState<string | null>(null)
  const [message, setMessage] = useState<Message | null>(null)
  const [sending, setSending] = useState(false)
  /** 読み直しに失敗した・書き込みの結果が分からない。前の内容は残すが、読めるまで操作を押させない（取消されているかもしれない。14.8）。 */
  const [unsure, setUnsure] = useState(false)
  const [showsVoided, setShowsVoided] = useState(false)
  const [asking, setAsking] = useState(false)
  /** 引き受けた直後。同じ場所に出る［栄養指導の記録を書く］を、2回押しで押させない（15.3）。 */
  const [justAccepted, setJustAccepted] = useState(false)
  useEffect(() => {
    if (!justAccepted) return
    const timer = window.setTimeout(() => {
      setJustAccepted(false)
      // 2回押しの2回目が押せないボタンに当たると、フォーカスが知らせから外れて body に落ちる。落ちたときだけ知らせへ戻す（UI-7-6）
      if (document.activeElement === document.body) messageRef.current?.focus()
    }, afterAcceptMs)
    return () => window.clearTimeout(timer)
  }, [justAccepted])
  /** 読みの通し番号。書き込みを送るとき・部品が消えるときも進め、前に頼んだ読みの応答を捨てる。 */
  const round = useRef(0)
  /** この開いた回が続いているか（部品が消えたら false。書き込みの応答を捨てる）。 */
  const alive = useRef(true)
  const inFlight = useRef(false)
  /** 要求の ID。結果が分からないときに送り直しても二重に記録しないよう、この回の間は同じものを使う。 */
  const [acceptId] = useState(() => crypto.randomUUID())
  const [ackId] = useState(() => crypto.randomUUID())
  const headingRef = useRef<HTMLHeadingElement>(null)
  const messageRef = useRef<HTMLDivElement>(null)

  const patientId = patient.patientId
  const block = useCallback((text: string) => {
    round.current++
    setData(null)
    setAsking(false)
    setBlocked(text)
  }, [])

  const load = useCallback(async () => {
    const mine = ++round.current
    setReading('loading')
    try {
      const r = await fetchNutritionRequest(nutritionRequestId, accessReason)
      if (mine !== round.current) return
      if (!r.ok) {
        if (r.problem.status === 404) block(notFoundText)
        else {
          setReading('failed')
          setUnsure(true)
        }
        return
      }
      if (r.value.patientId !== patientId) return block(wrongPatientText)
      if (r.value.nutritionRequestId !== nutritionRequestId) return block(wrongRequestText)
      setData(r.value)
      setReading('ok')
      setUnsure(false)
    } catch (e) {
      if (mine !== round.current) return
      if (e instanceof ForbiddenError) {
        block(deniedText)
        env.onForbidden()
        return
      }
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      setReading('failed')
      setUnsure(true)
    }
  }, [nutritionRequestId, accessReason, patientId, block, env])

  useEffect(() => {
    const current = round
    alive.current = true
    void (async () => {
      await load()
    })()
    return () => {
      current.current++
      alive.current = false
    }
  }, [load])

  // 開いた直後は見出しに置く（前の画面の Enter の続きで引き受けない。UI-5-4）
  useEffect(() => headingRef.current?.focus(), [])
  // 押したボタンは結果で消える。フォーカスを知らせに移す（UI-7-6）
  const messageN = message?.n ?? 0
  useEffect(() => {
    if (messageN > 0) messageRef.current?.focus()
  }, [messageN])

  const say = (kind: NoticeKind, text: string) => setMessage((m) => ({ kind, text, n: (m?.n ?? 0) + 1 }))

  /** 書き込みを1つ送る。後の手当て（done）は、この開いた回が続いているときだけ動かす。 */
  const send = async (work: () => Promise<void>, unknownText: string) => {
    if (inFlight.current) return
    inFlight.current = true
    round.current++ // これより前に頼んだ読みの応答は使わない
    setReading('ok')
    setSending(true)
    setMessage(null)
    try {
      await work()
    } catch (e) {
      if (!alive.current) return
      setAsking(false)
      if (e instanceof ForbiddenError) {
        say('error', deniedText)
        env.onForbidden()
        return
      }
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      setUnsure(true)
      say('error', unknownText)
    } finally {
      inFlight.current = false
      if (alive.current) setSending(false)
    }
  }

  const failed = (type: string, status: number, unknownText: string, notDoneText: string) => {
    setAsking(false)
    if (type === 'nutrition-request-context-mismatch') return block(wrongPatientText)
    if (status === 404) return block(notFoundText)
    setUnsure(true)
    // 5xx と、同じ要求の ID が別の内容で受け付け済み（ふつうは起きない）は、記録されたか分からない
    say('error', status >= 500 || type === 'request-id-reused' ? unknownText : notDoneText)
  }

  const accept = (d: NutritionRequestDetail) => {
    const unknownText = '引き受けたか確かめられませんでした。［読み直す］を押して、状態を見てください。'
    void send(async () => {
      const r = await acceptNutritionRequest(nutritionRequestId, { requestId: acceptId, patientId, expectedVersionId: d.versionId })
      if (!alive.current) return
      if (r.ok) {
        const acceptance: Acceptance = { acceptedBy: { staffId: '', displayName: myName }, acceptedAt: r.value }
        setData((cur) => (cur === null ? cur : { ...cur, acceptance }))
        setJustAccepted(true)
        say('done', `依頼を引き受けました（${formatTime(r.value)}）。`)
        return
      }
      const { type, status, body } = r.problem
      if (type === 'nutrition-request-already-accepted') {
        const by = parseAcceptance(body)
        const at = timeOrDate(by.acceptedAt, d.serverNow)
        if (by.acceptedBy.displayName === myName) say('info', `この依頼は、あなたが先に引き受けています（${at}）。`)
        else say('warning', `別の職員（${staffName(by.acceptedBy)}）が先に引き受けました（${at}）。`)
        setUnsure(true)
        void load()
        return
      }
      if (type === 'nutrition-request-not-current') {
        say('warning', 'この依頼は、表示した後に変わりました。最新の内容を確かめてください。')
        setUnsure(true)
        void load()
        return
      }
      failed(type, status, unknownText, '引き受けていません。［読み直す］を押して、状態を見てください。')
    }, unknownText)
  }

  const acknowledge = (d: NutritionRequestDetail) => {
    const unknownText = '記録できたか確かめられませんでした。［読み直す］を押して、状態を見てください。'
    void send(async () => {
      const r = await acknowledgeCancellation(nutritionRequestId, { requestId: ackId, patientId })
      if (!alive.current) return
      if (r.ok) {
        // 確かめた人は応答の値を出す：別の職員が先に確かめていても 200 が返る（14.5）
        const { ackedBy, ackedAt } = r.value
        setAsking(false)
        setData((cur) => (cur === null ? cur : { ...cur, acknowledgement: r.value }))
        const at = timeOrDate(ackedAt, d.serverNow)
        if (ackedBy.displayName === myName) say('done', `取消を確かめたと記録しました（${at}）。`)
        else say('info', `この取消は、別の職員（${staffName(ackedBy)}）が先に確かめたと記録しています（${at}）。`)
        return
      }
      const { type, status } = r.problem
      if (type === 'nutrition-request-not-cancelled-after-acceptance') {
        setAsking(false)
        say('warning', 'この依頼は、表示した後に変わりました。最新の内容を確かめてください。')
        setUnsure(true)
        void load()
        return
      }
      failed(type, status, unknownText, '記録していません。［読み直す］を押して、状態を見てください。')
    }, unknownText)
  }

  const state =
    data === null ? null : requestState({ cancelled: data.cancelled, accepted: data.acceptance !== null, acknowledged: data.acknowledgement !== null, ...recordStateOf(data.records) })
  const asOf = data === null ? null : formatTime(data.serverNow)
  const whyNot = unsure ? '最新の状態を確かめるまで押せません。［読み直す］を押してください' : undefined
  const canAccept = data !== null && !data.cancelled && data.acceptance === null && state?.kind === 'waiting'
  const canAck = data !== null && state?.kind === 'awaitsAck'
  // 引き受けた依頼だけに出す（取消した依頼・引き受けていない依頼には、押せない形でも出さない）
  const canWrite = data !== null && !data.cancelled && data.acceptance !== null
  const myDrafts = data?.records.myDrafts ?? []
  const others = data?.records.otherDraftAuthors ?? []

  return (
    <section aria-labelledby="nutrition-request-title" className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id="nutrition-request-title" ref={headingRef} tabIndex={-1} className={styles.title}>
            栄養指導の依頼　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
          </h1>
          <span role="status" className={styles.sub}>
            {blocked !== null ? '' : reading === 'loading' ? '読み込んでいます…' : asOf !== null && reading === 'ok' ? `${asOf} 時点の内容` : ''}
          </span>
          {blocked === null && (
            <Button
              disabled={sending}
              onClick={() => {
                setMessage(null)
                setUnsure(true)
        void load()
              }}
            >
              読み直す
            </Button>
          )}
          <span className={styles.spacer} />
          <Button onClick={onBack}>栄養指導の一覧に戻る</Button>
        </div>
        <div className={styles.body}>
          {message !== null && (
            <div ref={messageRef} tabIndex={-1} className={styles.message}>
              <Notice kind={message.kind}>{message.text}</Notice>
            </div>
          )}
          {blocked !== null && <Notice kind="error">{blocked}</Notice>}
          {blocked === null && reading === 'failed' && (
            <Notice kind="error">
              {data === null
                ? '依頼を読み込めませんでした。通信を確かめて、［読み直す］を押してください。'
                : `読み直せませんでした。${asOf} 時点の内容です。通信を確かめて、もう一度［読み直す］を押してください。`}
            </Notice>
          )}
          {blocked === null && data === null && reading === 'loading' && <p role="status">依頼を読み込んでいます…</p>}
          {data?.cancelled === true && <Notice kind="warning">{voidedText}</Notice>}
          {data !== null && state !== null && (
            <section aria-label="依頼" className={`${styles.card} ${data.cancelled ? styles.voided : ''}`}>
              <h2 className={styles.cardTitle}>
                依頼 <RequestStateMark state={state} />
              </h2>
              <p className={styles.meta}>
                <span>
                  <span className={styles.key}>依頼した医師</span>
                  {staffName(data.requestedBy)}
                </span>
                <span>
                  <span className={styles.key}>確定</span>
                  {formatDateTime(data.finalizedAt)}
                </span>
                <span>
                  <span className={styles.key}>引き受けた管理栄養士</span>
                  {data.acceptance === null ? 'まだいません' : `${staffName(data.acceptance.acceptedBy)} ${formatDateTime(data.acceptance.acceptedAt)}`}
                </span>
              </p>
              {data.cancelled && (
                <p className={styles.meta}>
                  <span>
                    <span className={styles.key}>取消</span>
                    {data.cancellation === null ? '不明' : `${staffName(data.cancellation.cancelledBy)} ${formatDateTime(data.cancellation.cancelledAt)}`}
                  </span>
                  <span>
                    <span className={styles.key}>区分</span>
                    {data.cancellation === null ? '不明' : causeText(data.cancellation.cause)}
                  </span>
                  {data.acknowledgement !== null && (
                    <span>
                      <span className={styles.key}>取消を確かめた人</span>
                      {staffName(data.acknowledgement.ackedBy)} {formatDateTime(data.acknowledgement.ackedAt)}
                    </span>
                  )}
                </p>
              )}
              {data.cancelled && (
                <div>
                  <Button aria-expanded={showsVoided} onClick={() => setShowsVoided((v) => !v)}>
                    {showsVoided ? '取り消された内容を閉じる' : '取り消された内容を見る'}
                  </Button>
                </div>
              )}
              {(!data.cancelled || showsVoided) && <RequestTextList text={data} />}
            </section>
          )}
        </div>
        {(canAccept || canAck || canWrite) && data !== null && (
          <div className={styles.foot}>
            {canAccept && <span className={styles.sub}>引き受けは取り消せません。引き受けた後も、記録するまで一覧に残ります。</span>}
            {canWrite && myDrafts.length > 0 && <span>{myDrafts.map((d) => `${formatDate(d.serviceDate)} の受付`).join('、')}に、あなたの書きかけがあります。</span>}
            {canWrite && myDrafts.length === 0 && others.length > 0 && (
              <span>別の管理栄養士（{others.map(staffName).join('、')}）の書きかけがあります。二重に書かないよう、書いている職員に確かめてください。</span>
            )}
            <span className={styles.spacer} />
            {canWrite && (
              <Button variant="primary" disabled={justAccepted || unsure || sending} disabledReason={justAccepted || sending ? undefined : whyNot} onClick={onOpenRecord}>
                {myDrafts.length > 0 ? '書きかけの記録を開く' : '栄養指導の記録を書く'}
              </Button>
            )}
            {canAccept && (
              <Button variant="primary" busy={sending} busyText="引き受けています…" disabled={unsure} disabledReason={whyNot} onClick={() => accept(data)}>
                依頼を引き受ける
              </Button>
            )}
            {canAck && (
              <Button variant="heavy" disabled={unsure || sending} disabledReason={sending ? undefined : whyNot} onClick={() => setAsking(true)}>
                取消を確かめたと記録する
              </Button>
            )}
          </div>
        )}
        {asking && canAck && data !== null && (
          <AckDialog patient={patient} data={data} myName={myName} busy={sending} onCancel={() => setAsking(false)} onRecord={() => acknowledge(data)} />
        )}
      </ZeroLook>
    </section>
  )
}

/** 取消を確かめたと記録する窓（重い操作。最初のフォーカスは［やめる］。見本 nr-ack.html）。取消の理由は出さない（HZ-535）。 */
function AckDialog({ patient, data, myName, busy, onCancel, onRecord }: { patient: PatientDetail; data: NutritionRequestDetail; myName: string; busy: boolean; onCancel: () => void; onRecord: () => void }) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  const { acceptance, cancellation } = data
  return (
    <Dialog title="取消を確かめたと記録する" onCancel={busy ? undefined : onCancel} initialFocus={cancelRef}>
      <DialogPatient
        name={patient.name}
        nameKana={patient.nameKana}
        patientNumber={<PatientNumber value={patient.patientNumber} />}
        birth={formatBirth(patient.birthDate, patient.age)}
        sex={sexLabels[patient.sex]}
      />
      <DialogContext>
        依頼：{staffName(data.requestedBy)} {formatDateTime(data.finalizedAt)}　引き受け：{acceptance === null ? '不明' : `${staffName(acceptance.acceptedBy)} ${formatDateTime(acceptance.acceptedAt)}`}
      </DialogContext>
      <p>この依頼の取消を確かめたと記録します。記録すると、管理栄養士の一覧に出なくなります（今日引き受けた依頼は、今日のあいだだけ残ります）。元に戻せません。</p>
      <DialogBody label="取消の内容">
        <p>{cancellation === null ? '取消：不明' : `取消：${staffName(cancellation.cancelledBy)} ${formatDateTime(cancellation.cancelledAt)}　区分：${causeText(cancellation.cause)}`}</p>
        {acceptance !== null && acceptance.acceptedBy.displayName !== myName && (
          <Notice kind="warning">
            この依頼を引き受けたのは、別の職員（{staffName(acceptance.acceptedBy)}）です。その職員の一覧からも出なくなります。取消をその職員に伝えてから記録してください。
          </Notice>
        )}
      </DialogBody>
      <DialogActions
        cancel={
          <Button ref={cancelRef} disabled={busy} onClick={onCancel}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" busy={busy} busyText="記録しています…" onClick={onRecord}>
            確かめたと記録する
          </Button>
        }
      />
    </Dialog>
  )
}
