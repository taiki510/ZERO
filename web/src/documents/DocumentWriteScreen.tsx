// 文書を書く画面（DW。docs/specs/documents.md 20.4・20.5・20.7・20.13・26節）。左が読む面、右が書く面。
// 保存・差し込み・写し・確定の順と、遅れて届いた応答の扱いは draftSession.ts が持つ。ここは描くことと、フォーカスだけを受け持つ。
import { useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore } from 'react'
import type { PatientDetail } from '../patients/api'
import { useWindowGate } from '../shell/leaving'
import { Button, formatTime, Notice, PatientNumber, StateLabel, ZeroLook } from '../ui'
import type { Target } from './api'
import type { LockGuard } from './lockGuard'
import styles from './documents.module.css'
import { DiscardDialog, FinalizeDialog, PendingFinalize } from './DocumentWindows'
import { emptyRequired } from './draftInput'
import { DraftSession, finalizeBlock, invalidFields, isDirty, isLocked, losesOnLeave, REASON_KEY, type SessionEnv, type SessionState } from './draftSession'
import { DraftSheet } from './DraftSheet'
import { ReferencePane } from './ReferencePane'
import { CONFLICT, DRAFT_UNREAD, isCopyable, visitText } from './text'
import { focusField, focusIsLost, refTabOf, type RefTab } from './writeView'

type Props = {
  patient: PatientDetail
  documentId: string
  target: Target
  accessReason: string | null
  env: SessionEnv
  /** 開いた所（診察か、文書の一覧）へ戻る。 */
  back: { readonly label: string; readonly run: () => void }
  /** 検査結果の画面へ移る（書きかけの保存は、移る前の確かめが受け持つ）。 */
  onOpenResult: (reportId: string | null) => void
  onReopenPatient: () => void
  registerFlush: (flush: (() => Promise<boolean>) | null) => void
  /** ロックの前の保存と、消えた入力の知らせ（App が持つ。28節）。 */
  lockGuard: LockGuard
  /** 離れると失われる入力があるか（再読み込み・閉じる・戻るのブラウザの確かめに使う。#1363）。 */
  onDirtyChange: (dirty: boolean) => void
}

export function DocumentWriteScreen({ patient, documentId, target, accessReason, env, back, onOpenResult, onReopenPatient, registerFlush, lockGuard, onDirtyChange }: Props) {
  const [session] = useState(() => new DraftSession(documentId, target, accessReason))
  const s = useSyncExternalStore(session.subscribe, session.get)
  const [picked, setPicked] = useState<RefTab | null>(null)
  const root = useRef<HTMLElement>(null)
  const windowGate = useWindowGate()

  useEffect(() => session.connect(env), [session, env])
  useEffect(() => {
    session.open()
    registerFlush(session.flush)
    return () => {
      registerFlush(null)
      session.close()
    }
  }, [session, registerFlush])
  const loses = losesOnLeave(s)
  useLayoutEffect(() => onDirtyChange(loses), [onDirtyChange, loses])
  useLayoutEffect(() => () => onDirtyChange(false), [onDirtyChange])

  useEffect(() => lockGuard.register(session.saveBeforeLock), [lockGuard, session])
  const dirty = isDirty(s)
  useEffect(() => {
    lockGuard.setDirty(dirty)
    return () => lockGuard.setDirty(false)
  }, [lockGuard, dirty])

  const ready = s.load.kind === 'ready'
  const copies = ready && s.draft?.fields.some(isCopyable) === true
  useEffect(() => {
    if (copies) void session.loadCopySources()
  }, [copies, session])

  // 読むべき内容が左に出たら、そのタブを見せる。職員がタブを選んだら、それに従う
  const forced: RefTab | null = s.blocked?.kind === 'finalized' ? 'finalized' : s.conflict !== null && s.conflict.theirs.kind !== 'idle' ? 'stored' : null
  const [lastForced, setLastForced] = useState<RefTab | null>(null)
  if (forced !== lastForced) {
    setLastForced(forced)
    if (forced !== null) setPicked(forced)
    else if (picked === lastForced) setPicked(null)
  }
  const tab: RefTab = picked ?? (copies ? 'previous' : s.draft?.fields.some((f) => refTabOf(f) === 'values' && (f.kind === 'value' || f.kind === 'lab_list')) === true ? 'values' : 'lists')
  const showsCandidates = ready && (tab === 'values' || tab === 'lists')
  useEffect(() => {
    if (showsCandidates && session.get().candidates.kind === 'idle') void session.loadCandidates()
  }, [showsCandidates, session])

  useKeepWritingPlace(root)
  useFocusRequest(s, root)

  const showCandidates = (fieldKey: string) => {
    const f = s.draft?.fields.find((x) => x.fieldKey === fieldKey)
    if (f === undefined) return
    setPicked(refTabOf(f))
    // 候補を読む間は見出しがないので、参照の面のタブへ移す
    window.setTimeout(() => {
      const at = root.current?.querySelector<HTMLElement>(`[data-focus="candidates:${CSS.escape(fieldKey)}"]`) ?? root.current?.querySelector<HTMLElement>(`#document-ref-tab-${refTabOf(f)}`)
      at?.focus()
      at?.scrollIntoView?.({ block: 'nearest' })
    }, 0)
  }
  /** 窓の中の［閉じて結果を開く］。窓を閉じてから移る。 */
  const closeAndOpen = (reportId: string | null) => {
    session.closeWindow()
    onOpenResult(reportId)
  }

  const locked = isLocked(s)
  const why = ready && s.blocked === null && s.window === null ? (s.conflict !== null ? '別の画面で先に保存されています' : finalizeBlock(s)) : null
  const canCheck = ready && !locked && why === null
  const ended = endedOf(s)
  return (
    <ZeroLook>
      <section className={styles.screen} aria-labelledby="document-write-title" ref={root} data-part="document-write">
        <div className={styles.head}>
          <h1 id="document-write-title" tabIndex={-1} data-focus="heading" className={styles.title}>
            {s.doc?.title ?? '文書'}を書く　{patient.name}（患者ID <PatientNumber value={patient.patientNumber} />）
          </h1>
          {s.doc !== null && (
            <span>
              {visitText(s.doc.encounter)}
              {s.doc.encounter.departmentName === null ? '' : `　${s.doc.encounter.departmentName}`}
            </span>
          )}
          <span className={styles.spacer} />
          <Button onClick={back.run}>{back.label}</Button>
        </div>
        <div className={styles.grid}>
          <section className={styles.ref} aria-label="参照">
            {ready && <ReferencePane session={session} s={s} tab={tab} onTab={setPicked} onOpenResult={onOpenResult} />}
          </section>
          <section className={ended === null ? styles.sheet : `${styles.sheet} ${styles.ended}`} aria-label="文書の欄">
            <div className={styles.sheetHead}>
              {ready && (ended ?? <StateLabel kind="draft" />)}
              {s.draft !== null && s.draft.kind === 'new' && <b>第{s.draft.versionNumber}版</b>}
              {s.draft !== null && s.draft.kind === 'correction' && s.doc?.version != null && (
                <>
                  <b>
                    訂正する（第{s.draft.versionNumber}版。元：第{s.doc.version.versionNumber}版）
                  </b>
                  <span>今の文書は第{s.doc.version.versionNumber}版のままです</span>
                </>
              )}
              <SaveText s={s} />
              <span className={styles.spacer} />
              <Button variant="quiet" disabled={!ready || locked} onClick={session.openDiscard}>
                下書きを破棄する
              </Button>
            </div>
            {/* 知らせは欄と一緒に送らない（下の欄を書いている間も見える。UI-6-9・UI-4-7） */}
            <Notices session={session} s={s} onReopenPatient={onReopenPatient} />
            <div className={styles.fields} data-part="document-fields">
              {s.load.kind === 'loading' && <p role="status">下書きを読み込んでいます…</p>}
              {s.load.kind === 'failed' && (
                <Notice kind="error">
                  {DRAFT_UNREAD} <Button
                    onClick={() => {
                      session.focusTo('heading')
                      void session.reload()
                    }}
                  >
                    読み直す
                  </Button>
                </Notice>
              )}
              {s.load.kind === 'stopped' && <Notice kind="error">{s.load.text}</Notice>}
              {ready && <DraftSheet session={session} s={s} patient={patient} onOpenResult={onOpenResult} onShowCandidates={showCandidates} />}
            </div>
          </section>
        </div>
        <div className={styles.foot}>
          <Button variant="primary" disabled={!ready || locked || s.conflict !== null} onClick={session.saveNow}>
            下書きを保存する
          </Button>
          <span className={styles.sub}>
            <SaveText s={s} />
          </span>
          <span className={styles.finalize}>
            {why !== null && <span id="document-write-why">確定できない理由：{why}</span>}
            <Button variant="heavy" data-focus="button:finalize" aria-disabled={!canCheck || undefined} aria-describedby={why === null ? undefined : 'document-write-why'} onClick={() => canCheck && void session.prepare(windowGate())}>
              内容を確かめて確定する
            </Button>
          </span>
        </div>
      </section>
      {s.window?.open === true && <FinalizeDialog session={session} w={s.window} patient={patient} onOpenResult={closeAndOpen} />}
      {s.discard?.open === true && <DiscardDialog session={session} s={s} patient={patient} />}
    </ZeroLook>
  )
}

/** もう下書きでない文書の、状態の札。下書きのままなら null（同じ文書を「確定しました」と「下書き」の両方に見せない。UI-4-1・UI-4-2）。 */
function endedOf({ blocked }: SessionState) {
  if (blocked === null || blocked.kind === 'mismatch') return null
  if (blocked.kind === 'unread') return <StateLabel kind="plain">確定か破棄（確かめられません）</StateLabel>
  return blocked.kind === 'finalized' || (blocked.kind === 'done' && blocked.ended === 'finalized') ? <StateLabel kind="confirmed" /> : <StateLabel kind="voided">破棄</StateLabel>
}

/** 保存の状態（右の面の見出しと、下の帯に出す）。 */
function SaveText({ s }: { s: SessionState }) {
  const { save } = s
  if (s.load.kind !== 'ready' || s.blocked !== null) return null
  if (save.kind === 'saving') return <span>保存しています…</span>
  if (save.kind === 'failed') return <span>保存できていません</span>
  if (isDirty(s)) return <span>{invalidFields(s).length > 0 ? '直すまで保存できない入力があります' : '保存していない入力があります'}</span>
  const at = save.kind === 'saved' ? save.at : s.draft?.lastSavedAt
  return at === undefined ? null : <span>保存しました（{formatTime(at)}）</span>
}

/** 面の上の知らせ。フォーカスを受けるのは1つにまとめた枠。 */
function Notices({ session, s, onReopenPatient }: { session: DraftSession; s: SessionState; onReopenPatient: () => void }) {
  const { blocked, conflict, save } = s
  const items = []
  if (blocked !== null)
    items.push(
      <Notice key="blocked" kind={blocked.kind === 'done' ? 'done' : blocked.kind === 'mismatch' ? 'error' : 'warning'}>
        {blocked.text}
        {blocked.kind === 'mismatch' && <Button onClick={onReopenPatient}>患者を開き直す</Button>}
        {blocked.kind === 'unread' && <Button onClick={session.rereadGone}>読み直す</Button>}
        {blocked.kind === 'finalized' && '左の「確定した内容」に出しています。'}
      </Notice>,
    )
  else if (conflict !== null)
    items.push(
      <Notice key="conflict" kind="warning">
        {CONFLICT}
        {conflict.theirs.kind === 'idle' ? (
          <>
            {' '}
            <Button onClick={() => void session.compare()}>保存されている内容と見比べる</Button>
          </>
        ) : (
          '左の「保存されている内容」と見比べてください。'
        )}
      </Notice>,
    )
  else if (save.kind === 'failed')
    items.push(
      <Notice key="save" kind="error">
        {save.text}
      </Notice>,
    )
  if (blocked === null && s.window !== null && !s.window.open) items.push(<PendingFinalize key="window" session={session} w={s.window} />)
  if (blocked === null && s.discard !== null && !s.discard.open)
    items.push(
      <Notice key="discard" kind="warning">
        {s.discard.alert ?? '破棄の結果を待っています。'} {s.discard.phase === 'unknown' && '文書の一覧で確かめてください。'}
      </Notice>,
    )
  if (blocked === null && s.finalizeNote !== null)
    items.push(
      <Notice key="note" kind="warning">
        {s.finalizeNote}
      </Notice>,
    )
  return items.length === 0 ? null : (
    <div className={styles.notices} tabIndex={-1} data-focus="notice">
      {items}
    </div>
  )
}

/** 知らせが出て欄の区画が低くなったら、書いている欄の隠れた分だけ送る（下の端で書いている欄が、知らせの高さだけ下がって隠れる）。 */
function useKeepWritingPlace(root: React.RefObject<HTMLElement | null>): void {
  const height = useRef(0)
  useLayoutEffect(() => {
    const area = root.current?.querySelector<HTMLElement>('[data-part="document-fields"]')
    if (area == null) return
    const lost = height.current - area.clientHeight
    height.current = area.clientHeight
    const at = document.activeElement
    if (lost <= 0 || at === null || !area.contains(at)) return
    const hidden = at.getBoundingClientRect().bottom - area.getBoundingClientRect().bottom
    if (hidden > 0) area.scrollTop += Math.min(hidden, lost)
  })
}

/** 保管役が求めたフォーカスを、番号ごとに1回だけ当てる。ask のときは、職員が別の欄・窓へ移っていれば奪わない（20.14。'lost' は、どこにもないときだけ）。 */
function useFocusRequest(s: SessionState, root: React.RefObject<HTMLElement | null>): void {
  const done = useRef(0)
  const { focus } = s
  useEffect(() => {
    if (focus === null || focus.n === done.current) return
    done.current = focus.n
    const active = document.activeElement
    const moved = active !== null && active !== document.body && (active.closest('[role="dialog"]') !== null || active.matches('input, textarea, select') || !(root.current?.contains(active) ?? false))
    if (focus.ask === 'lost' ? !focusIsLost() : focus.ask && moved) return
    if (focus.at === 'tab') return root.current?.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]')?.focus()
    if (focus.at !== 'first') {
      if (focus.at !== 'notice') return focusField(focus.at)
      const notice = root.current?.querySelector<HTMLElement>('[data-focus="notice"]')
      notice?.focus()
      notice?.scrollIntoView?.({ block: 'nearest' })
      return
    }
    if (s.draft?.kind === 'correction' && s.input.head.correctionReason.trim() === '') return focusField(REASON_KEY)
    const empty = s.draft === null ? undefined : emptyRequired(s.draft.fields, s.input)[0]
    focusField(empty?.fieldKey ?? 'heading')
  }, [focus, s, root])
}
