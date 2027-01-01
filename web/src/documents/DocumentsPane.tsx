// 診察画面の指示の面の「文書」（docs/specs/documents.md 20.3・26節）：文書を作る、直前の交付、この受付の文書の行。
import { ReopenText } from '../records/ReopenText'
import { useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type Problem } from '../patients/api'
import { withoutPrescriptionUnknown, withoutRecordUnknown, type RecordNow } from '../records/leaveExam'
import { LeavingContext, useReveal } from '../shell/leaving'
import { Button, formatDateTime, Notice, SelectField, StateLabel } from '../ui'
import { createDocument, fetchActiveTemplates, type CarePlanReview, type DocumentRow, type TemplateChoice } from './api'
import styles from './documents.module.css'
import type { CountsState, DocumentsUse, ExamDocuments } from './examDocuments'
import { LIST_UNREAD, mismatchText, REVIEW_REASON, REVIEW_UNREAD, reviewText } from './text'
import { focusIsLost } from './writeView'

/** 直前の交付の文と形（診察画面と文書の一覧で同じ）。 */
export function ReviewSentence({ review }: { review: CarePlanReview | null }) {
  const { line, highlight, settingUnreadable } = reviewText(review)
  return (
    <>
      {line} {highlight !== null && <span className={styles.over}>{highlight}</span>}
      {settingUnreadable && '見直しの月数の設定を読み込めませんでした。'}
    </>
  )
}

/** 療養計画書の直前の交付（26.3）。事実だけを出し、見直しを勧める文は書かない（12節）。 */
export function CarePlanReviewLine({ counts, onReread }: { counts: CountsState; onReread?: () => void }) {
  const lineRef = useRef<HTMLParagraphElement>(null)
  const content = () => {
    if (counts.kind === 'loading') return '療養計画書の直前の交付：読み込んでいます…'
    if (counts.kind === 'reason') return REVIEW_REASON
    if (counts.kind === 'failed')
      return (
        <>
          {REVIEW_UNREAD}{' '}
          {onReread !== undefined && (
            <Button
              onClick={() => {
                lineRef.current?.focus() // 押すと消えるので、先にこの行へ移す（UI-7-6）
                onReread()
              }}
            >
              読み直す
            </Button>
          )}
        </>
      )
    return <ReviewSentence review={counts.counts.review} />
  }
  return (
    <p ref={lineRef} tabIndex={-1} className={styles.reviewLine}>
      {content()}
    </p>
  )
}

type Props = {
  encounterId: string
  patientId: string
  documents: ExamDocuments
  use: DocumentsUse
  /** この患者の受付が取り消されている（新しく作らせない）。 */
  cancelled: boolean
  /** 作る・開く前に、診察の書きかけを保存する。残ったものがあれば、その文を返す。 */
  saveBefore: () => Promise<string | null>
  /** 処方を作れたかが、まだ分かっていないか（分かったら、そのことを書いた理由を出したままにしない。#1507）。 */
  rxUnknown: boolean
  /** 診察の記録の保存・確定の今（分からなかったことが分かったら、そのことを書いた理由を出したままにしない。#1521）。 */
  recordNow: RecordNow
}

type Note = { readonly text: string; readonly openDraft: string | null }
const failureText = (p: Problem): string => {
  if (p.type === 'encounter-cancelled') return 'この受付は取り消されているため、文書を作れません。受付一覧を読み直してください。'
  if (p.type === 'document-context-mismatch') return mismatchText(p.type, false)
  if (p.type === 'template-not-active' || p.type === 'template-not-found') return '選んだ様式は、今は使えません。もう一度選んでください。'
  return `文書を作れませんでした。${typeof p.body.title === 'string' ? `${p.body.title}。` : ''}`
}

export function DocumentsPane({ encounterId, patientId, documents, use, cancelled, saveBefore, rxUnknown, recordNow }: Props) {
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState<Note | null>(null)
  if (note !== null) {
    const left = rxUnknown ? note.text : withoutPrescriptionUnknown(note.text)
    const text = left === null ? null : withoutRecordUnknown(left, recordNow)
    if (text !== note.text) setNote(text === null ? null : { ...note, text })
  }
  const [choosing, setChoosing] = useState<{ templates: readonly TemplateChoice[]; picked: string; carePlan: boolean } | null>(null)
  const selectRef = useRef<HTMLSelectElement>(null)
  const carePlanRef = useRef<HTMLButtonElement>(null)
  const otherRef = useRef<HTMLButtonElement>(null)
  /** 様式を選ぶ所を開いたばかり（書けるようになったら、選ぶ欄へ移す）。 */
  const opening = useRef(false)
  /** 様式を選ぶ所を［やめる］で閉じた後に戻るボタン（開いたボタン）。 */
  const backTo = useRef<'carePlan' | 'other' | null>(null)
  const [arrived] = useState(use.back)
  const alive = useRef(false)
  const working = useRef(false)
  const leaving = useContext(LeavingContext)
  /** 送り直しに使う番号（結果が分からない間は、同じ様式に同じ番号で送る。2つ作らない）。 */
  const sent = useRef<{ templateId: string; requestId: string } | null>(null)
  const noticeRef = useRef<HTMLDivElement>(null)
  const noteRef = useRef<HTMLDivElement>(null)
  const latest = useRef(use)
  useEffect(() => {
    latest.current = use
  })
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  // 書く画面から戻ったら、知らせか「文書」のタブにフォーカスを置く（body に落とさない。UI-7-6）
  useEffect(() => {
    if (arrived === null) return
    if (noticeRef.current !== null) noticeRef.current.focus()
    else document.getElementById('exam-tab-documents')?.focus()
    latest.current.onArrived()
  }, [arrived])
  useEffect(() => {
    if (note !== null && focusIsLost()) noteRef.current?.focus()
  }, [note])
  // 1366×660 の低い面では、知らせの下の端が面の外に欠けるので、全文が見える所まで送る（UI-6-9。#821、PR #1529 の画面の確認 R2）
  useReveal(noteRef, note)
  // 様式を選ぶ所は、押した2つのボタンと入れ替わる。待つ間に職員が別の所へ移っていれば奪わない（UI-7-6・UI-7-9）
  const isChoosing = choosing !== null
  useEffect(() => {
    if (isChoosing) {
      if (busy || !opening.current) return
      opening.current = false
      if (focusIsLost()) selectRef.current?.focus()
      return
    }
    const at = backTo.current
    backTo.current = null
    if (at !== null) (at === 'carePlan' ? carePlanRef : otherRef).current?.focus()
  }, [isChoosing, busy])

  /** 二重に送らない。先に診察の書きかけを保存し、残れば移らない（20.3）。 */
  const run = async (work: () => Promise<void>) => {
    if (working.current) return
    working.current = true
    // 文書を書く画面へ移りうる：待つ間に終わった保存で、記録の確定の窓を開かせない（UI-5-11。#1296）
    const settled = leaving.begin()
    setBusy(true)
    setNote(null)
    try {
      const left = await saveBefore()
      if (!alive.current) return
      if (left !== null) setNote({ text: left, openDraft: null })
      else await work()
    } catch (e) {
      if (!alive.current) return
      if (e instanceof UnauthorizedError) latest.current.onUnauthorized()
      else if (e instanceof ForbiddenError && !e.reasonRequired) latest.current.onForbidden()
      setNote({ text: e instanceof ForbiddenError ? '文書を作る権限がありません。必要なら管理者に頼んでください。' : '様式を読み込めませんでした。', openDraft: null })
    } finally {
      working.current = false
      settled()
      if (alive.current) setBusy(false)
    }
  }

  const create = async (templateId: string, title: string) => {
    if (sent.current?.templateId !== templateId) sent.current = { templateId, requestId: crypto.randomUUID() }
    try {
      const r = await createDocument(encounterId, { requestId: sent.current.requestId, patientId, templateId })
      if (!alive.current) return latest.current.onLate(null)
      if (r.ok || r.problem.type !== '' || r.problem.status < 500) sent.current = null
      else return setNote({ text: UNKNOWN, openDraft: null })
      setChoosing(null)
      if (r.ok) return latest.current.onOpen(r.value.documentId)
      if (r.problem.type === 'open-draft-exists') {
        const existing = r.problem.body.documentId
        return setNote({ text: `この受付には、書いている途中の${title}があります。`, openDraft: typeof existing === 'string' ? existing : null })
      }
      setNote({ text: failureText(r.problem), openDraft: null })
    } catch (e) {
      if (!alive.current) return latest.current.onLate(null)
      if (e instanceof ForbiddenError || e instanceof UnauthorizedError) throw e
      setNote({ text: UNKNOWN, openDraft: null })
    }
  }

  const start = (carePlan: boolean) =>
    run(async () => {
      const r = await fetchActiveTemplates()
      if (!alive.current) return
      if (!r.ok) return setNote({ text: '様式を読み込めませんでした。', openDraft: null })
      const own = r.value.filter((t) => (t.kind === 'care_plan') === carePlan)
      if (own.length === 0) return setNote({ text: `使っている${carePlan ? '療養計画書' : 'ほかの文書'}の様式がありません。管理者に頼んでください。`, openDraft: null })
      if (carePlan && own.length === 1) return create(own[0]!.templateId, own[0]!.title)
      // 2つ以上なら、先頭を選んだ状態にしない（様式は作った後に変えられない。20.3）
      opening.current = true
      setChoosing({ templates: own, picked: own.length === 1 ? own[0]!.templateId : '', carePlan })
    })

  const { list, counts } = documents
  // 破棄した下書きは行にしない（保存の時刻も確定の時刻もなく、開けるものもない。documents.md 27節の12）
  const rows = list.kind === 'ok' ? list.list.documents.filter((d) => d.encounter.encounterId === encounterId && d.status !== 'discarded') : []
  return (
    <div className={styles.examPane}>
      {arrived !== null && arrived.notice !== null && (
        <div ref={noticeRef} tabIndex={-1} className={styles.notice}>
          <Notice kind="done">{arrived.notice}</Notice>
        </div>
      )}
      {choosing === null ? (
        <span className={styles.line}>
          <Button ref={carePlanRef} busy={busy} busyText="開いています…" disabled={cancelled} onClick={() => void start(true)}>
            療養計画書を作る
          </Button>
          <Button ref={otherRef} disabled={busy || cancelled} onClick={() => void start(false)}>
            ほかの文書を作る
          </Button>
        </span>
      ) : (
        <div className={styles.examRow}>
          <SelectField ref={selectRef} label="作る文書の様式" value={choosing.picked} disabled={busy} onChange={(e) => setChoosing({ ...choosing, picked: e.target.value })}>
            {choosing.templates.length > 1 && <option value="">選んでください</option>}
            {choosing.templates.map((t) => (
              <option key={t.templateId} value={t.templateId}>
                {t.name}
              </option>
            ))}
          </SelectField>
          <span className={styles.line}>
            <Button
              disabled={busy}
              onClick={() => {
                backTo.current = choosing.carePlan ? 'carePlan' : 'other'
                setChoosing(null)
              }}
            >
              やめる
            </Button>
            <Button busy={busy} busyText="作っています…" disabled={choosing.picked === ''} onClick={() => void run(() => create(choosing.picked, choosing.templates.find((t) => t.templateId === choosing.picked)!.title))}>
              この様式で作る
            </Button>
          </span>
        </div>
      )}
      {note !== null && (
        <div ref={noteRef} tabIndex={-1} className={styles.notice}>
          <Notice kind="warning">
            <ReopenText>{note.text}</ReopenText>
            {note.openDraft !== null && (
              <>
                {' '}
                <Button onClick={() => void run(async () => latest.current.onOpen(note.openDraft!))}>続きを書く</Button>
              </>
            )}
          </Notice>
        </div>
      )}
      <CarePlanReviewLine counts={counts} />
      {(list.kind === 'loading' || list.kind === 'idle') && <p role="status">文書を読み込んでいます…</p>}
      {list.kind === 'failed' && (
        <Notice kind="error">
          {LIST_UNREAD}{' '}
          <Button
            onClick={() => {
              document.getElementById('exam-tab-documents')?.focus() // 押すと消えるので、先に移す
              documents.reloadList()
            }}
          >
            読み直す
          </Button>
        </Notice>
      )}
      {list.kind === 'ok' && rows.length === 0 && <p>この受付の文書はありません。</p>}
      {rows.map((d) => (
        <Row key={d.documentId} d={d} busy={busy} onOpen={() => void run(async () => latest.current.onOpen(d.documentId))} />
      ))}
    </div>
  )
}

const UNKNOWN = '文書が作られたか分かりません。もう一度同じボタンを押すと、作られていればその文書を開きます。'

function Row({ d, busy, onOpen }: { d: DocumentRow; busy: boolean; onOpen: () => void }) {
  const { draft } = d
  const latest = d.versions[0] ?? null
  return (
    <div className={styles.examRow}>
      <span className={styles.line}>
        <b>{d.title}</b>
        {d.status === 'cancelled' && <StateLabel kind="voided" />}
        {latest !== null && (
          <>
            <StateLabel kind="confirmed">{`確定　第${latest.versionNumber}版`}</StateLabel>
            <span>{formatDateTime(latest.finalizedAt)}</span>
          </>
        )}
        {draft !== null && (
          <>
            <StateLabel kind="draft">{draft.kind === 'correction' ? '訂正の下書き' : '下書き'}</StateLabel>
            <span>保存 {formatDateTime(draft.lastSavedAt)}</span>
          </>
        )}
        {draft !== null && draft.isMine && (
          <>
            <span className={styles.spacer} />
            <Button disabled={busy} onClick={onOpen}>
              続きを書く
            </Button>
          </>
        )}
      </span>
      {draft !== null && !draft.isMine && <span>書き手：{draft.authorName ?? '（氏名を読めません）'}</span>}
    </div>
  )
}
