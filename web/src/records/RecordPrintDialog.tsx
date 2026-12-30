// 記録の版の印刷の窓（#550 の E1。docs/specs/documents.md 7.4・20.11・20.13）。
// - 窓を開くとき・［読み直す］・409 の後は、版の一覧と版を読み直し、同じ読みの中身だけを出す。刷るのは応答の紙だけ（画面で組み立てない）。
// - 刷った応答は、この窓がまだ開いているときだけ印刷用の要素（#record-print）に置く。窓は、患者を開いた回・記録・版ごとに作られるので、窓が消えていれば
//   「頼んだときと違う」（HZ-006・HZ-007）。閉じた後に届いた応答は、成功も失敗もこの画面に当てず、onLate で枠に知らせる。
// - 印刷用の中身は、印刷の画面を閉じた（afterprint）・窓が消えた（閉じる・別の患者・ロック・ログアウト・失効）ときに消える。
import { useContext, useEffect, useRef, useState, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import { UnauthorizedError } from '../auth/session'
import { fieldLabels as nutritionFieldLabels } from '../nutritionRecords/draftEdit'
import { formText, minutesText } from '../nutritionRecords/text'
import { ForbiddenError, staffName, type AccessReason, type ApiResult, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { ReasonDeclinedError, useAlive, useWithReason } from '../prescriptions/slipFlow'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, formatDate, formatDateTime, Notice, PatientNumber, StateLabel, ZeroLook } from '../ui'
import { fetchVersion, fetchVersions, type RecordVersions, type VersionContent } from './api'
import { SoapView } from './SoapView'
import { QuotationBox, QuotationItem } from './QuotationParts'
import { groupQuotations, valueText, type Quotation } from './quotations'
import { RecordPaper } from './RecordPaper'
import { printPurposes, printVersion, purposeText, type PrintBody, type PrintedPaper, type PrintPurpose } from './recordPrintApi'
import { beforePrintText, labName, paperMatches, paperStateNotice, printStateText, recordTitle, registrationChangeTexts, texts } from './recordPrintText'
import styles from './RecordPrint.module.css'

/** 窓が消えた後に届いた結果のうち、知らせるもの。断られた（記録がない）ものは知らせない。 */
export type LatePrint = 'recorded' | 'unknown'

/** 版を刷れる職員（医師）の画面だけが渡す口。 */
export type PrintUse = {
  /** 403 access-reason-required のときに開く理由を選ばせる。選ばなければ null。 */
  readonly askReason: () => Promise<AccessReason | null>
  readonly onLate: (result: LatePrint) => void
}

type Shown = { readonly list: RecordVersions; readonly content: VersionContent; readonly encounterId: string; readonly recordType: string; readonly liveAddendumCount: number }

type Message =
  | { readonly kind: 'text'; readonly tone: 'error' | 'warning'; readonly lines: readonly string[] }
  /** 確かめていない検査結果の引用で断られた。quotations が null なら、窓の版にない引用だった（読み直しが要る）。 */
  | { readonly kind: 'unreviewed'; readonly quotations: readonly Quotation[] | null; readonly after: readonly string[] }

type Phase =
  | { readonly kind: 'loading' }
  | { readonly kind: 'failed'; readonly text: string }
  | { readonly kind: 'ready' }
  | { readonly kind: 'sending' }
  /** 結果が分からない。同じ本文でだけ送り直す。 */
  | { readonly kind: 'unknown' }
  /** もう送れない（閉じるだけ）。 */
  | { readonly kind: 'stopped' }
  | { readonly kind: 'printing'; readonly paper: PrintedPaper; readonly changed: string | null }

type Props = {
  readonly patient: PatientDetail
  readonly recordId: string
  readonly versionId: string
  readonly versionNumber: number
  /** 版の一覧を読んだときの開く理由。 */
  readonly accessReason: string | null
  readonly use: PrintUse
  readonly onClose: () => void
  /** 印刷の画面を閉じた（刷ったか、やめたかは分からない）。 */
  /** changed は、窓で見た版の状態と紙の状態が違うときの知らせ（同じなら null）。 */
  readonly onPrinted: (purpose: PrintPurpose, at: Date, changed: string | null) => void
  /** 窓が読み直した中身（窓の後ろの版の表示を、窓と同じ中身にする）。 */
  readonly onReread: (list: RecordVersions, content: VersionContent) => void
  readonly onOpenLabReport?: (reportId: string) => void
}

/** 記録の版の印刷用の要素（index.html の #record-print。#root の外）。 */
function recordPrintRoot(): HTMLElement {
  const found = document.getElementById('record-print')
  if (found !== null) return found
  const made = document.createElement('div')
  made.id = 'record-print'
  document.body.append(made)
  return made
}

const LOAD_FAILED = 'この版を読み込めませんでした。'
const isUnlinkedLab = (q: Quotation) => q.sourceKind === 'lab_result' && q.sourceState === 'withdrawn'
const isDoubtful = (q: Quotation) => q.sourceKind === 'lab_result' && q.sourceState !== 'withdrawn' && q.sameSpecimenUnlinkExists === true

export function RecordPrintDialog({ patient, recordId, versionId, versionNumber, accessReason, use, onClose, onPrinted, onReread, onOpenLabReport }: Props) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const { withReason } = useWithReason(accessReason as AccessReason | null, use.askReason, alive)
  const [shown, setShown] = useState<Shown | null>(null)
  const [phase, setPhase] = useState<Phase>({ kind: 'loading' })
  const [message, setMessage] = useState<Message | null>(null)
  const [purpose, setPurpose] = useState<PrintPurpose | null>(null)
  const [checked, setChecked] = useState<ReadonlySet<string>>(new Set())
  /** 送った本文。結果が分からない間は、このまま送り直す（画面の値から作り直さない）。 */
  const sent = useRef<PrintBody | null>(null)
  const inFlight = useRef(false)
  const cancelRef = useRef<HTMLButtonElement>(null)

  /** 版の一覧と版を読む。読み直しのときは、前のチェックを外す（目的は残す）。 */
  const load = async (then: Message | null) => {
    setPhase({ kind: 'loading' })
    setMessage(null)
    setChecked(new Set())
    let next: Shown | string
    try {
      next = await withReason((reason) => readShown(recordId, versionId, patient, reason))
    } catch (e) {
      next = e instanceof ReasonDeclinedError ? `${LOAD_FAILED}この患者を開く理由を選ぶと読めます。` : LOAD_FAILED
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      else if (e instanceof ForbiddenError && !e.reasonRequired) env.onForbidden()
    }
    if (!alive.current) return
    if (typeof next === 'string') {
      setShown(null)
      setPhase({ kind: 'failed', text: next })
      return
    }
    setShown(next)
    setMessage(then)
    setPhase({ kind: 'ready' })
    onReread(next.list, next.content)
  }
  const started = useRef(false)
  const loadRef = useRef(load)
  useEffect(() => {
    if (started.current) return
    started.current = true
    void loadRef.current(null)
  }, [])

  // 応答の紙を置いた描画の後で、印刷の画面を1回だけ開く。閉じたら（afterprint）窓ごと消え、紙の中身も消える。
  const printed = useRef<string | null>(null)
  const afterRef = useRef(onPrinted)
  useEffect(() => {
    afterRef.current = onPrinted
  })
  useEffect(() => {
    if (phase.kind !== 'printing') return
    const { changed } = phase
    const { printId } = phase.paper
    const after = () => afterRef.current(sent.current?.purpose ?? 'other', new Date(), changed)
    window.addEventListener('afterprint', after)
    if (printed.current !== printId) {
      printed.current = printId
      window.print()
    }
    return () => window.removeEventListener('afterprint', after)
  }, [phase])

  // 送っている間は進み具合の文、知らせを出したら知らせへ（どちらも、押したボタンが押せなくなる。UI-7-6）。
  const progressRef = useRef<HTMLParagraphElement>(null)
  const noticeRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (phase.kind === 'sending') progressRef.current?.focus()
    else noticeRef.current?.focus()
  }, [phase.kind, message])

  const refuse = (kind: 'ready' | 'stopped', lines: readonly string[], resend: boolean) => {
    setMessage({ kind: 'text', tone: 'error', lines: resend ? [...lines, texts.firstUnknown] : lines })
    setPhase({ kind })
  }

  const send = async (body: Omit<PrintBody, 'accessReason'>, resend: boolean) => {
    if (inFlight.current) return
    inFlight.current = true
    setMessage(null)
    setPhase({ kind: 'sending' })
    let result: ApiResult<PrintedPaper> | 'unknown' | 'denied' | 'declined' | 'signed-out'
    try {
      result = await withReason((reason) => {
        sent.current = { ...body, accessReason: reason }
        return printVersion(recordId, versionId, sent.current)
      })
    } catch (e) {
      if (e instanceof UnauthorizedError) {
        env.onUnauthorized()
        result = 'signed-out'
      } else if (e instanceof ReasonDeclinedError || (e instanceof ForbiddenError && e.reasonRequired)) result = 'declined'
      else if (e instanceof ForbiddenError) {
        env.onForbidden()
        result = 'denied'
      }
      // 通信の失敗・読めない応答：記録ができたかどうか分からない
      else result = 'unknown'
    }
    inFlight.current = false
    if (typeof result === 'object' && !result.ok && result.problem.status >= 500 && result.problem.type !== 'quotation-source-unreadable') result = 'unknown'
    if (!alive.current) {
      if (result === 'unknown') use.onLate('unknown')
      else if (typeof result === 'object' && result.ok) use.onLate('recorded')
      return
    }
    if (result === 'signed-out') return
    if (result === 'unknown') return setPhase({ kind: 'unknown' })
    if (result === 'denied') return refuse('stopped', [texts.denied], resend)
    // 開く理由を選ばなかった：送り直しなら、最初の送信の結果は分からないまま（同じ本文で送り直せる）
    if (result === 'declined') return resend ? setPhase({ kind: 'unknown' }) : refuse('ready', [texts.declined], false)
    if (result.ok) {
      if (!paperMatches(result.value, patient, versionNumber)) return refuse('stopped', [texts.otherPaper], false)
      return setPhase({ kind: 'printing', paper: result.value, changed: shown === null ? null : paperStateNotice(result.value, stateOf(shown).text) })
    }
    const { type, status, body: answer } = result.problem
    if (type === 'lab-result-unreviewed') {
      setMessage({ kind: 'unreviewed', quotations: quotationsIn(answer, shown?.content.quotations ?? []), after: resend ? [texts.firstUnknown] : [] })
      return setPhase({ kind: 'ready' })
    }
    // 確かめた後に、別の患者の値だった引用が増えた：読み直して、確かめ直してもらう
    if (type === 'copy-unlinked-unacknowledged') return load({ kind: 'text', tone: 'warning', lines: resend ? [texts.changed, texts.firstUnknown] : [texts.changed] })
    if (type === 'quotation-source-unreadable') return refuse('ready', [texts.unreadable, '紙は出ていません。少し待って、もう一度試してください。'], resend)
    if (type === 'record-context-mismatch') return refuse('stopped', [texts.mismatch], resend)
    refuse('stopped', [status === 404 ? texts.gone : texts.rejected], resend)
  }

  const quotations = shown?.content.quotations ?? []
  const unlinked = quotations.filter(isUnlinkedLab)
  const doubtful = quotations.filter(isDoubtful)
  const left = unlinked.filter((q) => !checked.has(q.quotationId)).length
  const cannot =
    phase.kind !== 'ready' ? null : purpose === null ? '印刷できない理由：目的を選んでいません' : left > 0 ? `印刷できない理由：別の患者の値の確かめにチェックしていません（${left}件）` : null

  const submit = () => {
    if (shown === null || phase.kind !== 'ready' || purpose === null || left > 0) return
    void send({ patientId: patient.patientId, encounterId: shown.encounterId, purpose, acknowledgedUnlinkedQuotationIds: unlinked.map((q) => q.quotationId) }, false)
  }
  const again = () => {
    if (sent.current !== null) void send(sent.current, true)
  }
  /** 印刷をやめて、引用の元の結果の画面へ行く。 */
  const openResult = (q: Quotation) => {
    const { reportId } = q
    if (reportId === null || onOpenLabReport === undefined) return null
    return (
      <Button
        aria-label={`閉じて結果を開く（${labName(q)}）`}
        disabled={phase.kind !== 'ready'}
        onClick={() => {
          onClose()
          onOpenLabReport(reportId)
        }}
      >
        閉じて結果を開く
      </Button>
    )
  }

  return (
    <ZeroLook>
      {/* 広い形：氏名が長い患者で断りの知らせが出たとき、720px では 1366×660 で2つのボタンが窓の外に出る */}
      <Dialog title="記録の版を印刷する" onCancel={onClose} initialFocus={cancelRef} wide>
        <DialogPatient
          name={patient.name}
          nameKana={patient.nameKana}
          patientNumber={<PatientNumber value={patient.patientNumber} />}
          birth={formatBirth(patient.birthDate, patient.age)}
          sex={sexLabels[patient.sex]}
        />
        {shown !== null && <Target shown={shown} />}
        {doubtful.length > 0 && <p className={`${styles.caution} ${styles.before}`}>{beforePrintText(doubtful)}</p>}
        <Outcome phase={phase} message={message} boxRef={noticeRef} openResult={openResult} onAgain={again} onReread={() => void load(null)} />
        {phase.kind === 'loading' && <p role="status">版を読み込んでいます…</p>}
        {shown !== null && phase.kind !== 'loading' && (
          <>
            <DialogBody label="刷る内容">
              <PrintContent shown={shown} checked={checked} locked={phase.kind !== 'ready'} onCheck={(id, on) => setChecked((prev) => toggled(prev, id, on))} openResult={openResult} />
            </DialogBody>
            <fieldset className={styles.purposes} disabled={phase.kind !== 'ready'}>
              <legend>印刷の目的</legend>
              {printPurposes.map((p) => (
                <label key={p}>
                  <input type="radio" name="record-print-purpose" checked={purpose === p} onChange={() => setPurpose(p)} />
                  {purposeText(p)}
                </label>
              ))}
            </fieldset>
          </>
        )}
        {phase.kind === 'sending' && (
          <p ref={progressRef} tabIndex={-1} role="status">
            印刷の記録を作っています… 閉じても、印刷の記録は残ることがあります。
          </p>
        )}
        {phase.kind === 'printing' && <p role="status">印刷の画面を開いています…</p>}
        {cannot !== null && <DialogCannot>{cannot}</DialogCannot>}
        <DialogActions
          cancel={
            <Button ref={cancelRef} onClick={onClose}>
              {phase.kind === 'loading' || phase.kind === 'ready' || phase.kind === 'failed' ? 'やめる' : '閉じる'}
            </Button>
          }
          action={
            <Button variant="heavy" busy={phase.kind === 'sending' || phase.kind === 'printing'} disabled={phase.kind !== 'ready' || cannot !== null} onClick={submit}>
              印刷する
            </Button>
          }
        />
      </Dialog>
      {phase.kind === 'printing' && createPortal(<RecordPaper pages={phase.paper.pages} />, recordPrintRoot())}
    </ZeroLook>
  )
}

/** 版の一覧と版を、同じ回に読む。開いている患者のこの記録・この版でなければ出さない。 */
async function readShown(recordId: string, versionId: string, patient: PatientDetail, reason: string | null): Promise<Shown | string> {
  const [list, one] = await Promise.all([fetchVersions(recordId, reason), fetchVersion(recordId, versionId, reason)])
  if (!list.ok || !one.ok) return LOAD_FAILED
  const { value } = list
  const content = one.value
  if (value.patientId !== patient.patientId || value.recordId !== recordId || content.patientId !== patient.patientId || content.recordId !== recordId || content.versionId !== versionId)
    return `${LOAD_FAILED}開いている患者の記録ではありません。`
  // 刷る前に知らせる項目・紙に刷られる項目が応答にないときは、「ない」と読ませずに止める
  const whole = (value.recordType !== 'nutrition_guidance' || content.guidance !== null) && (value.recordType !== 'physician_addendum' || content.addendumOfVersionNumber !== null)
  const told = whole && content.demographicsChanged !== null && content.quotations.every((q) => q.sourceKind !== 'lab_result' || q.sameSpecimenUnlinkExists !== null)
  if (value.encounterId === null || value.recordType === null || value.liveAddendumCount === null || !told) return LOAD_FAILED
  return { list: value, content, encounterId: value.encounterId, recordType: value.recordType, liveAddendumCount: value.liveAddendumCount }
}

/** 断りの応答の引用の ID を、窓の版の引用に当てる。1つでも当たらない・ID がないなら null。 */
function quotationsIn(body: Record<string, unknown>, quotations: readonly Quotation[]): readonly Quotation[] | null {
  const ids = Array.isArray(body.quotationIds) ? body.quotationIds : []
  const hit = ids.map((id) => quotations.find((q) => q.quotationId === id))
  return hit.length === 0 || hit.includes(undefined) ? null : (hit as readonly Quotation[])
}

function toggled(prev: ReadonlySet<string>, id: string, on: boolean): ReadonlySet<string> {
  const next = new Set(prev)
  if (on) next.add(id)
  else next.delete(id)
  return next
}

/** 窓に出している版の状態（紙の写しの枠と同じ文）。 */
function stateOf({ list, content }: Shown): { readonly text: string; readonly latest: number } {
  const latest = Math.max(...list.versions.map((v) => v.versionNumber))
  return { text: printStateText(content, list.voiding, latest), latest }
}

/** 刷る記録と版。 */
function Target({ shown }: { shown: Shown }) {
  const { content, recordType } = shown
  const { text: state, latest } = stateOf(shown)
  return (
    <DialogContext>
      <span>
        {recordTitle(recordType)}　{formatDateTime(content.clinicalAt)}　<strong>第{content.versionNumber}版</strong>
      </span>
      <StateLabel kind={state.startsWith('取消') ? 'voided' : content.versionNumber < latest ? 'superseded' : 'plain'}>{state}</StateLabel>
      <span>確定 {staffName(content.finalizedBy)}</span>
    </DialogContext>
  )
}

/** 断り・分からないの知らせ。ボタンから見える、スクロールしない所に出す（長い一覧は、この区画の中を送る）。 */
function Outcome({ phase, message, boxRef, openResult, onAgain, onReread }: { phase: Phase; message: Message | null; boxRef: RefObject<HTMLDivElement | null>; openResult: (q: Quotation) => React.ReactNode; onAgain: () => void; onReread: () => void }) {
  if (phase.kind === 'failed')
    return (
      <div ref={boxRef} tabIndex={-1}>
        <Notice kind="error">
          <div className={styles.noticeLine}>
            {phase.text}
            <Button onClick={onReread}>読み直す</Button>
          </div>
        </Notice>
      </div>
    )
  if (phase.kind === 'unknown')
    return (
      <div ref={boxRef} tabIndex={-1}>
        <Notice kind="error">
          <div className={styles.noticeLine}>
            {texts.unknown}
            <Button onClick={onAgain}>もう一度試す</Button>
          </div>
        </Notice>
      </div>
    )
  if (message === null || phase.kind === 'loading') return null
  return (
    <div ref={boxRef} tabIndex={-1} className={styles.outcome}>
      {message.kind === 'text' ? (
        <Notice kind={message.tone}>
          {message.lines.map((line) => (
            <div key={line}>{line}</div>
          ))}
        </Notice>
      ) : (
        <Notice kind="error">
          <div>{texts.unreviewed}</div>
          {message.quotations === null ? (
            <div className={styles.noticeLine}>
              どの検査結果かを、この窓の版では示せません。版を読み直してください。
              <Button onClick={onReread}>読み直す</Button>
            </div>
          ) : (
            <>
              <ul className={styles.results}>
                {message.quotations.map((q) => (
                  <li key={q.quotationId} className={styles.noticeLine}>
                    <span>
                      {valueText([q])}　採取 {q.collectedOn === null ? '不明' : formatDate(q.collectedOn)}
                    </span>
                    {openResult(q)}
                  </li>
                ))}
              </ul>
              <div>{texts.unreviewedAfter}</div>
            </>
          )}
          {message.after.map((line) => (
            <div key={line}>{line}</div>
          ))}
        </Notice>
      )}
    </div>
  )
}

/** 刷る内容の全体と、引用ごとの確かめ・知らせ。 */
function PrintContent({ shown, checked, locked, onCheck, openResult }: { shown: Shown; checked: ReadonlySet<string>; locked: boolean; onCheck: (quotationId: string, on: boolean) => void; openResult: (q: Quotation) => React.ReactNode }) {
  const { content, liveAddendumCount, recordType } = shown
  const groups = groupQuotations(content.quotations)
  const facts = [
    ...registrationChangeTexts(content.demographicsChanged ?? { name: false, birthDate: false }),
    ...(content.correctionReason !== null ? ['訂正の理由あり（この紙には入っていません）'] : []),
    ...(liveAddendumCount > 0 ? [`追記が${liveAddendumCount}件あります。この紙には入りません。`] : []),
  ]
  const under = (q: Quotation) => {
    if (isUnlinkedLab(q))
      return (
        <label className={styles.check}>
          <input type="checkbox" checked={checked.has(q.quotationId)} disabled={locked} onChange={(e) => onCheck(q.quotationId, e.target.checked)} />
          <span>
            {valueText([q])}：{texts.acknowledge}
          </span>
        </label>
      )
    if (!isDoubtful(q)) return undefined
    return (
      <span className={styles.doubt}>
        <span>{texts.sameSpecimen}</span>
        {openResult(q)}
      </span>
    )
  }
  return (
    <div className={styles.content}>
      {facts.length > 0 && (
        <ul className={`${styles.caution} ${styles.facts}`}>
          {facts.map((t) => (
            <li key={t}>{t}</li>
          ))}
        </ul>
      )}
      {/* 4欄のほかに紙に刷られる中身（documents.md 7.4.3）。刷る医師は書き手でないことがあるので、窓で見てから刷れるようにする */}
      {content.addendumOfVersionNumber !== null && <p>追記した元の記録　第{content.addendumOfVersionNumber}版</p>}
      {content.guidance !== null && (
        <p>
          時間 {minutesText(content.guidance.guidanceMinutes)}　{formText(content.guidance.guidanceForm)}
        </p>
      )}
      <SoapView
        soap={content}
        quoted={groups.length > 0}
        labels={recordType === 'nutrition_guidance' ? nutritionFieldLabels : undefined}
        quotations={
          groups.length > 0 && (
            <QuotationBox groups={groups}>
              {groups.map((g) => (
                <QuotationItem key={g[0].quotationId} group={g} place="other" advice="" below={under(g[0])} />
              ))}
            </QuotationBox>
          )
        }
      />
      <p>印刷は記録に残ります。印刷の画面で、用紙「A4」、余白「なし」、倍率「100%」、「ヘッダーとフッター」を外す、になっているかを確かめてください。</p>
    </div>
  )
}
