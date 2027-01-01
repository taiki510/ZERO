// 確定した記録への追記の画面の部品（#548・#658。docs/specs/record-addenda.md 9節の AD-1〜AD-10）。画面X（ExamScreen）と画面H（HistoryScreen）が、
// 元の記録のカードの直下に置く。要求の patientId・encounterId は、呼ぶ側がカードを出した応答の値（画面X は開いた受付、画面H は行の受付）だけを渡す（AD-1）。
// 追記の baseVersionId はカードに出ている元の版の ID、訂正の baseVersionId は押した追記のカードの版の ID を送る（元の記録の版ではない。HZ-147）。
// 下書きのカードと確定・破棄の窓は AddendumDraftEditor.tsx。出し分けは表示の補助で、許可はサーバーが決める（ADR-0005。書いた医師でなければ 403）。
import { ReopenText } from './ReopenText'
import { Fragment, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, staffName, type PatientDetail, type StaffRef } from '../patients/api'
import { useFailureText } from '../patients/env'
import { Button, DialogBody, Notice } from '../ui'
import styles from './addenda.module.css'
import parts from './recordParts.module.css'
import { AddendumSoap } from './AddendumContent'
import type { ReportAddendum } from './addendaDirty'
import { AddendumDraftEditor, type AddendumDraftCard, type Reread } from './AddendumDraftEditor'
import { addendumBand, draftKey, liveAddendaBadge, outcomeUnknown, staleVersionNote, withdrawnInAddendum } from './addendumFormat'
import { ReasonDialogFrame, VersionsPanel, VoidedContent } from './CorrectionParts'
import { CarriedQuotations, FinalizedQuotations } from './QuotationParts'
import type { PrintUse } from './RecordPrintDialog'
import quoteStyles from './quotations.module.css'
import { revealBelowHeader } from './reveal'
import { createAddendum, startCorrection, voidRecord, type AddendumEntry } from './api'

export type AddendaOriginal = {
  readonly recordId: string
  /** カードに出ている元の版（追記の作成の baseVersionId）。 */
  readonly versionId: string
  readonly versionNumber: number
  readonly voided: boolean
  /** 見出しに出す元の記録の名前（例：「記録1」「診療の日時 2026/12/01 09:00 の記録」）。 */
  readonly label: string
}

type Props = {
  readonly original: AddendaOriginal
  readonly patient: PatientDetail
  readonly encounterId: string
  /** 確定した追記（取消したものを含みうる）。 */
  readonly addenda: readonly AddendumEntry[]
  readonly myDrafts: readonly AddendumDraftCard[]
  readonly otherDraftAuthors: readonly StaffRef[]
  /** 一覧から除いた取消した追記の件数（画面H の既定。中身なし）。 */
  readonly hiddenVoidedCount?: number
  /** 医師で、追記を書ける画面か（表示の補助）。 */
  readonly canWrite: boolean
  /** 引用の札の出し方（own：この受付の診察画面、other：過去の記録）。 */
  readonly place: 'own' | 'other'
  readonly accessReason: string | null
  readonly onOpenLabReport?: (reportId: string) => void
  /** 版を刷れる職員（医師）の過去の記録だけが渡す。 */
  readonly print?: PrintUse
  /** 一覧を読み直す。読めなかった・差し替えなかったときは null。 */
  readonly onReread: Reread
  /** 書きかけの有無を、下書きの鍵（draftKey）ごとに知らせる。 */
  readonly onDirtyChange: ReportAddendum
}

type Message = {
  readonly kind: 'done' | 'error' | 'warning'
  readonly text: string
  /** この recordId の下書きが一覧に出たら、知らせを消す（「まだ出ていません」が残らない）。 */
  readonly until?: string
}

type VoidTarget = { readonly addendum: AddendumEntry; readonly versionId: string; readonly requestId: string; readonly sending: boolean; readonly error: string | null; readonly unknown: boolean }

export function AddendaSection({ original, patient, encounterId, addenda, myDrafts, otherDraftAuthors, hiddenVoidedCount = 0, canWrite, place, accessReason, onOpenLabReport, print, onReread, onDirtyChange }: Props) {
  const failure = useFailureText()
  const [starting, setStarting] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  // 操作の結果は、押した元の記録のカードの中（この節）に出し、そこまで画面を動かしてフォーカスを移す（UI-6-2。#548 の画面の確認の必須2）。
  const noticeRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (message === null) return
    revealBelowHeader(noticeRef.current)
    noticeRef.current?.focus({ preventScroll: true })
  }, [message])
  // 確定・取消の後の読み直しで、この節の追記が増えたり畳まれたりして知らせの位置が変わるので、読み直しが終わったらもう一度見せる
  // （過去の記録のいちばん下の記録では、読み直しの後に画面の外へ出ていた。#821）。待つ間に別の欄へ移っていたら、画面を動かさない。
  const [settled, setSettled] = useState(0)
  useEffect(() => {
    if (settled > 0 && noticeRef.current?.contains(document.activeElement) === true) revealBelowHeader(noticeRef.current)
  }, [settled])
  // 作った下書き・読み直した下書きの、書く欄にフォーカスを置く（UI-7-4。#548 の画面の確認の推奨1）。
  const [focusDraft, setFocusDraft] = useState<string | null>(null)
  const [voidTarget, setVoidTarget] = useState<VoidTarget | null>(null)
  /** 確定・破棄できた下書き。読み直しが失敗しても、まだ確定していないと読んで二度押さないように、カードを消す。 */
  const [finished, setFinished] = useState<ReadonlySet<string>>(new Set())
  /** 取消できた追記。読み直しが失敗しても、有効な追記として操作させない。 */
  const [voidedIds, setVoidedIds] = useState<ReadonlySet<string>>(new Set())
  /** 入力を捨てて読み直した回数（同じ下書きのカードを、読み直した中身で作り直す）。 */
  const [rounds, setRounds] = useState<ReadonlyMap<string, number>>(new Map())

  const drafts = myDrafts.filter((d) => !finished.has(draftKey(d)))
  const live = addenda.filter((a) => a.status === 'finalized' && a.voiding === null)
  const voided = addenda.filter((a) => a.status === 'finalized' && a.voiding !== null)
  /** 訂正の下書きは、直す追記の直下に出す（どの追記の訂正かを位置で取り違えない。AD-9）。ほかの下書きは追記の並びの後。 */
  const correctionOf = (a: AddendumEntry) => drafts.find((d) => d.recordId === a.recordId && d.versionNumber >= 2)
  const restDrafts = drafts.filter((d) => d.versionNumber < 2 || !live.some((a) => a.recordId === d.recordId))
  const hasCorrection = drafts.some((d) => d.versionNumber >= 2)
  const shownMessage = message !== null && (message.until === undefined || !myDrafts.some((d) => d.recordId === message.until)) ? message : null

  /** 作成・訂正の開始の requestId。元の版・追記の版ごとに1つ作り、はっきりした答えが返るまで使い回す（送り直しで下書きを二重に作らない）。 */
  const startRequests = useRef(new Map<string, string>())
  const startBusy = useRef(false)

  /** ［追記する］（target が null）と［この追記を訂正する］。 */
  const start = async (target: AddendumEntry | null) => {
    const versionId = target === null ? original.versionId : target.versionId
    if (startBusy.current || versionId === null) return
    startBusy.current = true
    setMessage(null)
    setFocusDraft(null)
    setStarting(true)
    const button = target === null ? '［追記する］' : '［この追記を訂正する］'
    const what = target === null ? '追記' : '訂正'
    const unknown = () => setMessage({ kind: 'warning', text: `${what}を始められたかどうか確かめられませんでした。もう一度${button}を押してください（同じ操作として送るので、下書きは二重にできません）。` })
    const requestId = startRequests.current.get(versionId) ?? crypto.randomUUID()
    startRequests.current.set(versionId, requestId)
    const body = { requestId, patientId: patient.patientId, encounterId, baseVersionId: versionId }
    try {
      const r = target === null ? await createAddendum(original.recordId, body) : await startCorrection(target.recordId, body)
      if (!r.ok && outcomeUnknown(r.problem)) {
        unknown()
        return
      }
      startRequests.current.delete(versionId)
      if (!r.ok) {
        const reread = (await onReread()) !== null
        setMessage(target === null ? createRefused(r.problem.type, r.problem.status, reread) : correctionRefused(r.problem.type, reread))
        return
      }
      const recordId = target === null ? (r.value as { readonly recordId: string }).recordId : target.recordId
      setFocusDraft(recordId)
      if ((await onReread()) === null)
        setMessage({ kind: 'warning', until: recordId, text: `${original.label}への追記の${target === null ? '' : '訂正の'}下書きはできましたが、一覧を読み直せなかったため、まだ出ていません。` })
    } catch (error) {
      if (error instanceof UnauthorizedError || error instanceof ForbiddenError) setMessage({ kind: 'error', text: failure(error, `${what}を始められませんでした`) })
      else unknown()
    } finally {
      startBusy.current = false
      setStarting(false)
    }
  }

  const draftFinished = (key: string, text: string) => {
    setFinished((prev) => new Set(prev).add(key))
    setFocusDraft(null)
    setMessage({ kind: 'done', text })
    onDirtyChange(key, false)
    void onReread().then(() => setSettled((n) => n + 1))
  }
  const draftAbandoned = (key: string, recordId: string, alive: boolean) => {
    if (!alive) {
      setMessage({ kind: 'warning', text: '入力を捨てて、一覧を読み直しました。この下書きは、もうありません。' })
      return
    }
    setMessage(null)
    setFocusDraft(recordId)
    setRounds((prev) => new Map(prev).set(key, (prev.get(key) ?? 0) + 1))
  }

  const sendVoid = async (t: VoidTarget, reason: string) => {
    setVoidTarget({ ...t, sending: true, error: null })
    const unknown = () =>
      setVoidTarget({ ...t, sending: false, unknown: true, error: '取消できたかどうか確かめられませんでした。［もう一度送って確かめる］を押してください（同じ理由でもう一度送ります。二重には取消しません）。' })
    const notAuthor = '追記を取消できるのは、その追記を書いた医師だけです。'
    /** 送り直しが断られた：1回目が済んでいるかもしれないので「取消していません」と言い切らない。 */
    const unsure = (reread: boolean) => `追記を取消できたかどうか分かりません。${reread ? '一覧を読み直しました。取消の印を一覧で確かめてください。' : '一覧を読み直して確かめてください。'}`
    try {
      const r = await voidRecord(t.addendum.recordId, { requestId: t.requestId, patientId: patient.patientId, encounterId, versionId: t.versionId, reason })
      if (r.ok) {
        setVoidTarget(null)
        setVoidedIds((prev) => new Set(prev).add(t.addendum.recordId))
        setMessage({ kind: 'done', text: `${original.label}への追記（書いた職員：${staffName(t.addendum.author)}）を取消しました。元の記録は変わりません。` })
        await onReread()
        setSettled((n) => n + 1)
        return
      }
      if (r.problem.status === 400 && r.problem.type !== '') {
        setVoidTarget({ ...t, sending: false, error: '取消の理由を入れてください（500文字まで）。' })
        return
      }
      if (outcomeUnknown(r.problem) && !(t.unknown && r.problem.status === 400)) {
        unknown()
        return
      }
      setVoidTarget(null)
      const reread = (await onReread()) !== null
      const listed = reread ? '一覧を読み直しました。' : '一覧は読み直せていません。'
      setMessage({
        kind: t.unknown ? 'warning' : 'error',
        text:
          r.problem.type === 'record-already-voided' || r.problem.type === 'record-voided'
            ? `この追記は既に取消されています。${listed}`
            : t.unknown
              ? unsure(reread)
              : r.problem.type === 'not-record-author'
                ? notAuthor
                : r.problem.type === 'version-not-latest'
                  ? `この追記は、別の画面であなたが訂正しています。取消していません。${listed}最新の内容を確かめてから、もう一度［この追記を取消にする］を押してください。`
                  : r.problem.type === 'open-draft-exists'
                    ? `この追記には、あなたの訂正の下書きがあります。取消していません。${listed}先に訂正の下書きを破棄してください。`
                    : `追記を取消していません。${listed}`,
      })
    } catch (error) {
      if (error instanceof ForbiddenError || error instanceof UnauthorizedError) {
        const text = failure(error, '追記を取消していません') // 403 はセッションを問い直す（UI-6-6）
        setVoidTarget(null)
        if (error instanceof ForbiddenError) setMessage(t.unknown ? { kind: 'warning', text: unsure(false) } : { kind: 'error', text: notAuthor })
        else if (text !== '') setMessage({ kind: 'error', text })
      } else unknown()
    }
  }
  const cancelVoid = async (t: VoidTarget) => {
    setVoidTarget(null)
    if (!t.unknown) return
    const reread = (await onReread()) !== null
    setMessage({ kind: 'warning', text: reread ? '一覧を読み直しました。追記を取消できたかどうかは、取消の印を一覧で確かめてください。' : '一覧を読み直せませんでした。追記を取消できたかどうかは、まだ分かっていません。' })
  }

  const editor = (d: AddendumDraftCard, base: AddendumEntry | null) => {
    const key = draftKey(d)
    return (
      <AddendumDraftEditor
        key={`${key}:${rounds.get(key) ?? 0}`}
        draft={d}
        base={base}
        label={original.label}
        originalVersionNumber={original.versionNumber}
        patient={patient}
        encounterId={encounterId}
        onReread={onReread}
        onDirtyChange={onDirtyChange}
        onFinished={draftFinished}
        onGone={(text) => setMessage({ kind: 'warning', text })}
        onAbandoned={draftAbandoned}
        focusOnMount={focusDraft === d.recordId}
      />
    )
  }
  const quotationsOf = (a: AddendumEntry, advice: string) =>
    a.quotations === null || a.quotations.length === 0 ? null : (
      <FinalizedQuotations quotations={a.quotations} place={place} patient={patient} accessReason={accessReason} onOpenLabReport={onOpenLabReport} advice={advice} />
    )
  const versions = { patient, accessReason, place, onOpenLabReport, print }

  return (
    <section className="addenda" aria-label={`${original.label}の追記`} data-original-record-id={original.recordId}>
      {liveAddendaBadge(addenda) !== null && <p className={styles.badge}>{liveAddendaBadge(addenda)}</p>}
      {otherDraftAuthors.length > 0 && (
        <p className={parts.hint}>
          他の医師（{otherDraftAuthors.map(staffName).join('、')}）が、この記録に追記を書いているか、訂正しています（確定前）。中身は書いた医師だけが見られます。
        </p>
      )}
      {live.map((a) => {
        const correction = correctionOf(a)
        const voidedNow = voidedIds.has(a.recordId)
        const mine = canWrite && a.writtenByMe && a.versionId !== null && !voidedNow
        return (
          <Fragment key={a.recordId}>
            <AddendumCard
              addendum={a}
              originalVersionNumber={original.versionNumber}
              versions={versions}
              quotations={quotationsOf(a, withdrawnInAddendum)}
              starting={starting}
              onCorrect={mine && drafts.length === 0 ? () => void start(a) : undefined}
              // 追記を取消せるのは書いた医師だけなので、書き手にだけ出す（表示の補助。最後はサーバーの 403。#548 の画面の確認の必須2）
              onVoid={mine && correction === undefined && a.versionId !== null ? voidOpener(a, a.versionId) : undefined}
              hint={
                voidedNow
                  ? 'この追記は取消しました（一覧はまだ読み直せていません）。'
                  : correction !== undefined
                    ? 'この追記の訂正の下書きを、下で書いています。訂正の下書きがあるため取消できません。取消すには、先に訂正の下書きを破棄してください'
                    : mine && drafts.length > 0
                      ? 'この記録に、確定していないあなたの追記があります。確定するか破棄すると、この追記を訂正できます'
                      : null
              }
            />
            {correction !== undefined && editor(correction, a)}
          </Fragment>
        )
      })}
      {voided.length > 0 && (
        <details className="addenda-voided">
          <summary>取消した追記（{voided.length}件）</summary>
          {voided.map((a) => (
            <VoidedAddendumCard key={a.recordId} addendum={a} versions={versions} quotations={quotationsOf(a, '')} />
          ))}
        </details>
      )}
      {hiddenVoidedCount > 0 && <p className={parts.hint}>取消した追記が{hiddenVoidedCount}件あります（［取消を表示］に印を付けて絞り込むと見られます）。</p>}

      {restDrafts.map((d) => editor(d, addenda.find((a) => a.status === 'finalized' && a.recordId === d.recordId) ?? null))}

      {canWrite && !original.voided && drafts.length === 0 && (
        <div className={parts.actions}>
          <Button disabled={starting} onClick={() => void start(null)}>
            追記する
          </Button>
          <span className={parts.hint}>確定した記録は書き換わりません。後から分かったことを、この記録に結び付けて足します。</span>
        </div>
      )}
      {canWrite && !original.voided && hasCorrection && <p className={parts.hint}>追記の訂正の下書きを確定するか破棄すると、新しい追記を書けます</p>}
      <div ref={noticeRef} tabIndex={-1} className="addenda-notice">
        {shownMessage !== null && <Notice kind={shownMessage.kind}><ReopenText>{shownMessage.text}</ReopenText></Notice>}
      </div>

      {voidTarget !== null && (
        <ReasonDialogFrame
          title="追記を取消にする"
          patient={patient}
          lines={[`${original.label}への${addendumBand(voidTarget.addendum)}　書いた職員：${staffName(voidTarget.addendum.author)}`]}
          reasonLabel="取消の理由*"
          actionLabel="取消にする"
          sendingLabel={voidTarget.unknown ? '確かめています…' : '取消しています…'}
          sending={voidTarget.sending}
          error={voidTarget.error}
          unknown={voidTarget.unknown}
          onCancel={() => void cancelVoid(voidTarget)}
          onSubmit={(reason) => void sendVoid(voidTarget, reason)}
        >
          <DialogBody label="取消する追記の内容">
            <p>取消した追記は消えません。「取消」の印と理由をつけて残り、元に戻せません。元の記録は変わりません。</p>
            <AddendumSoap
              soap={voidTarget.addendum}
              quotations={voidTarget.addendum.quotations === null || voidTarget.addendum.quotations.length === 0 ? null : <CarriedQuotations quotations={voidTarget.addendum.quotations} place="confirm" advice="" />}
            />
            {voidTarget.addendum.quotations === null && <QuotationCount addendum={voidTarget.addendum} />}
          </DialogBody>
        </ReasonDialogFrame>
      )}
    </section>
  )

  function voidOpener(addendum: AddendumEntry, versionId: string) {
    return () => {
      setMessage(null)
      setVoidTarget({ addendum, versionId, requestId: crypto.randomUUID(), sending: false, error: null, unknown: false })
    }
  }
}

/** ［追記する］が断られたとき。reread：一覧を読み直せたか。 */
function createRefused(type: string, status: number, reread: boolean): Message {
  switch (type) {
    case 'open-draft-exists':
      return { kind: 'warning', text: reread ? 'この記録には、確定していないあなたの追記があります。下に出ている下書きに書いてください。' : 'この記録には、確定していないあなたの追記があります。一覧を読み直せなかったため、まだ出ていません。' }
    case 'version-not-latest':
      return { kind: 'warning', text: `この記録には、画面で見ている版より新しい版があります（別の画面で訂正した可能性があります）。${reread ? '一覧を読み直しました。もう一度［追記する］を押してください。' : '一覧を読み直してから、もう一度［追記する］を押してください。'}` }
    case 'record-voided':
      return { kind: 'error', text: 'この記録は取消されているため、追記できません。' }
    case 'record-context-mismatch':
      return { kind: 'error', text: 'この画面は、開いている患者・受付と合いません。追記を作っていません。受付一覧から開き直してください。' }
    default:
      return { kind: 'error', text: status === 403 ? '追記を書けるのは医師だけです。' : '追記を始められませんでした。開き直して、もう一度試してください。' }
  }
}

/** ［この追記を訂正する］が断られたとき（画面の設計の4節）。 */
function correctionRefused(type: string, reread: boolean): Message {
  switch (type) {
    case 'not-record-author':
      return { kind: 'error', text: '追記を訂正できるのは、その追記を書いた医師だけです。' }
    case 'version-not-latest':
      return { kind: 'warning', text: `この追記は、別の画面であなたが訂正しています。${reread ? '一覧を読み直しました。最新の内容を確かめてから、' : '一覧を読み直して最新の内容を確かめてから、'}もう一度［この追記を訂正する］を押してください。` }
    case 'open-draft-exists':
      return { kind: 'warning', text: `この追記には、別の画面であなたが始めた訂正の下書きがあります。${reread ? '下に出ている下書きに書いてください。' : '一覧を読み直せなかったため、まだ出ていません。'}` }
    case 'record-voided':
      return { kind: 'error', text: `この追記は既に取消されています。${reread ? '一覧を読み直しました。' : '一覧は読み直せていません。'}` }
    case 'record-context-mismatch':
      return { kind: 'error', text: 'この画面は、開いている患者・受付と合いません。訂正を始めていません。受付一覧から開き直してください。' }
    default:
      return { kind: 'error', text: '訂正を始められませんでした。開き直して、もう一度試してください。' }
  }
}

type VersionsView = { readonly patient: PatientDetail; readonly accessReason: string | null; readonly place: 'own' | 'other'; readonly onOpenLabReport?: (reportId: string) => void; readonly print?: PrintUse }

/** 時系列（件数だけの応答）の追記の引用の件数と印。元の記録の件数には足さない（record-quotations.md 14.7）。 */
function QuotationCount({ addendum: a }: { addendum: AddendumEntry }) {
  if (a.quotations !== null || a.quotationCount === 0) return null
  return (
    <p className={styles.quotationLine}>
      引用 {a.quotationCount}件{a.quotationSourceChanged && <span className={quoteStyles.mark}>出所の確かめが要る引用あり</span>}
    </p>
  )
}

/**
 * ［この追記の古い版を見る］と、その版の一覧（画面の設計の3節）。記録を読める職種の全部に出す。訂正すると前の版が一覧から消えるため。
 * 値の返らない画面（過去の記録）の、引用のある第1版は［引用した値を見る］。刷れる職員（医師）には、ほかの第1版にも［この追記の版を開く］を出す（どの確定した版も刷れるように。documents.md 7.4）。閉じたら、押したボタンへフォーカスを戻す（UI-7-6）。
 */
function useVersions(a: AddendumEntry, view: VersionsView) {
  const [open, setOpen] = useState(false)
  const buttonRef = useRef<HTMLButtonElement>(null)
  const name = a.versionNumber >= 2 ? 'この追記の古い版を見る' : a.quotations === null && a.quotationCount > 0 ? '引用した値を見る' : view.print !== undefined ? 'この追記の版を開く' : null
  return {
    button: name !== null && (
      <Button ref={buttonRef} aria-expanded={open} onClick={() => setOpen((o) => !o)}>
        {name}
      </Button>
    ),
    panel: name !== null && open && (
      <VersionsPanel
        {...view}
        recordId={a.recordId}
        what="追記"
        quotationAdvice={a.voiding === null ? withdrawnInAddendum : ''}
        onClose={() => {
          setOpen(false)
          buttonRef.current?.focus()
        }}
      />
    ),
  }
}

/** 確定した追記の1件。操作は、左に訂正と古い版、右端に離して取消（UI-2-6）。版の一覧は、この追記の直下。 */
function AddendumCard({
  addendum: a,
  originalVersionNumber,
  versions,
  quotations,
  starting,
  onCorrect,
  onVoid,
  hint,
}: {
  addendum: AddendumEntry
  originalVersionNumber: number
  versions: VersionsView
  quotations: React.ReactNode
  starting: boolean
  onCorrect?: () => void
  onVoid?: () => void
  /** 訂正・取消を出さない理由（なければ null）。 */
  hint: string | null
}) {
  const { button, panel } = useVersions(a, versions)
  const stale = staleVersionNote(a, originalVersionNumber)
  return (
    <>
      <article className={`addendum ${styles.card}`} data-addendum-record-id={a.recordId}>
        <h5>
          {addendumBand(a)}　書いた職員：{staffName(a.author)}
        </h5>
        {stale !== null && <p className={parts.hint}>{stale}</p>}
        <AddendumSoap soap={a} quotations={quotations} />
        <QuotationCount addendum={a} />
        {(onCorrect !== undefined || onVoid !== undefined || hint !== null || button !== false) && (
          <div className={parts.actions}>
            {onCorrect !== undefined && (
              <Button disabled={starting} onClick={onCorrect}>
                この追記を訂正する
              </Button>
            )}
            {button}
            {hint !== null && <span className={parts.hint}>{hint}</span>}
            {onVoid !== undefined && (
              <Button variant="heavy" className={parts.heavy} onClick={onVoid}>
                この追記を取消にする
              </Button>
            )}
          </div>
        )}
      </article>
      {panel}
    </>
  )
}

/** 取消した追記の1件。第2版以降なら、取消した後も古い版を読める。 */
function VoidedAddendumCard({ addendum: a, versions, quotations }: { addendum: AddendumEntry; versions: VersionsView; quotations: React.ReactNode }) {
  const { button, panel } = useVersions(a, versions)
  return (
    <>
      <article className={`addendum ${styles.card} ${styles.voided}`} data-addendum-record-id={a.recordId}>
        <h5 className={parts.band}>
          {addendumBand(a)}　書いた職員：{staffName(a.author)}
        </h5>
        {a.voiding !== null && <VoidedContent voiding={a.voiding} soap={a} quoted={a.quotationCount > 0} quotations={quotations} />}
        <QuotationCount addendum={a} />
        {button !== false && <div className={parts.actions}>{button}</div>}
      </article>
      {panel}
    </>
  )
}
