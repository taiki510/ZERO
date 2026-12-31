// LF2 結果への対応の詳細（docs/specs/lab-result-followups.md 13.4・13.6・13.8・13.9。見本 design/mocks/lf-detail.html・lf-states.html・lf-dialogs.html）。
// 開いている患者の画面。応答の先頭の patientId を開いている患者と照らし、違う応答・患者を切り替える前に頼んだ遅れた応答は出さずに捨てる（FS-1・FS-2）。
// 記録・確かめの要求の patientId は、開いている患者（FS-3）。値を出すのは訂正の前後の値の表だけで、表は応答が値を持つときだけ作る（FS-8。職種から推し量らない）。
// 窓は LabFollowUpDialogs.tsx・WithdrawDialog.tsx、連絡の試みの書式は AttemptForm.tsx。操作の後のフォーカスは、ページの外に落とさない（UI-7-6・FS-7）。
import { useCallback, useEffect, useLayoutEffect, useRef, useState, type ReactNode, type Ref, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import frame from '../patients/PatientFrame.module.css'
import { Button, Notice, Panel, StateLabel, Table, ZeroLook, formatDate, formatDateTime, formatPatientNumber, formatTime } from '../ui'
import { ackBlocked, getFollowUpDetail, type FollowUpAction, type FollowUpDetail, type UnlinkAckedBy } from './api'
import type { AttemptDraft } from './attemptDraft'
import { AttemptForm } from './AttemptForm'
import { DoubtNotice } from './DoubtNotice'
import styles from './LabFollowUpDetail.module.css'
import { CompleteDialog, CorrectionDialog, RetractDialog, UnlinkNoticeDialog, type DialogHost } from './LabFollowUpDialogs'
import { isStale, refusalText } from './refusal'
import { unknownText, useSender, type SendResult } from './sending'
import { awaitsPhysician, cannotCompleteText } from './specimenDoubt'
import { alreadyAckedText, followUpStateKind, followUpStateText, lostNoteText, METHOD_TEXT, RESULT_TEXT } from './state'
import { WithdrawDialog, type WithdrawOutcome } from './WithdrawDialog'

type Load = { kind: 'loading' } | { kind: 'failed'; forbidden: boolean } | { kind: 'ok'; detail: FollowUpDetail }

const who = (s: { displayName: string | null } | null) => s?.displayName ?? '（不明な職員）'
const now = () => formatTime(new Date())

/** 打ち消されていない完了（読み直した詳細から「誰が先に閉じたか」を出す。13.9）。 */
const liveCompletion = (d: FollowUpDetail) => d.actions.find((a) => a.entryKind === 'completion' && a.retraction === null) ?? null

const isOpen = (d: FollowUpDetail) => d.state === 'pending' || d.state === 'unreached'

/** 窓を開いた後に別の職員が先に変えた 409 の文（13.9）。読み直した詳細から、誰が・いつを出す。 */
function staleText(type: string, status: number, fresh: FollowUpDetail | null): string {
  if (type === 'lab-followup-completed' && fresh !== null) {
    const done = liveCompletion(fresh)
    if (done !== null) return `${who(done.recordedBy)}が先に対応済みにしました（${done.recordedAt !== null ? formatTime(new Date(done.recordedAt)) : '時刻不明'}）。記録はしていません。`
  }
  return refusalText(type, status)
}

type DialogKind = { kind: 'complete' } | { kind: 'correction' } | { kind: 'unlink' } | { kind: 'withdraw' } | { kind: 'retract'; actionId: string }

/** 窓の操作が、読み直した内容でもまだできるか（できなければ窓を閉じる）。 */
function stillApplies(d: DialogKind, x: FollowUpDetail): boolean {
  switch (d.kind) {
    case 'complete':
      return isOpen(x) && !awaitsPhysician(x.specimenDoubt) && x.correctionMark === null && (x.reportReviewState === null || x.reportReviewState === 'reviewed') && (x.blockedCorrection === null || (!x.blockedCorrection.identitySuspect && x.blockedCorrection.acknowledged))
    case 'correction':
      return x.correctionMark !== null && !x.correctionValuesWithheld
    case 'unlink':
      return x.linkUnlinked !== null && x.unlinkAcked === null
    case 'withdraw':
      return isOpen(x)
    case 'retract':
      return x.actions.some((a) => a.actionId === d.actionId && a.retraction === null)
  }
}

/** 詳細の読みの答え。mine が偽なら、後から頼んだ読みに追い越された（答えは使わない）。 */
type Fetched = { mine: boolean; detail: FollowUpDetail | null; forbidden: boolean }

/** 操作の後のフォーカスの行き先。要素は、押したボタン。 */
type FocusTo = 'back' | 'keep' | HTMLElement

type Message = { kind: 'done' | 'error' | 'warning'; text: string; /** 連絡の試みの結果は、書式の近くに出す（13.8）。 */ near?: 'form' }

/**
 * 画面の見出しの行（#1415）。見出しと［対応待ちの一覧に戻る］は、どの状態でも同じものを画面（LabFollowUpsScreen）が持ち、指示を選び直しても作り直さない。
 * 種類・状態・［指示を取り下げる］は、この詳細が slot の中に描く：見出しの行と中身が、いつも同じ1つの応答から出る（前の指示の状態や操作が残らない。HZ-570・HZ-571）。
 */
export type FollowUpHeadRow = {
  readonly slot: HTMLElement | null
  readonly titleRef: RefObject<HTMLHeadingElement | null>
  readonly backRef: RefObject<HTMLButtonElement | null>
}

type Props = {
  patient: PatientDetail
  session: Session
  followUpId: string
  accessReason?: string | null
  /** 記録した後（指示の並びの状態を読み直すため）。 */
  onChanged?: () => void
  /** 連絡の試みの書きかけ（同じ患者の別の指示を見て戻ったときに残す）と、変わったときの知らせ。 */
  draft?: AttemptDraft | null
  onDraft?: (d: AttemptDraft | null) => void
  /** 画面の見出しの行。省くと、読めた後に、この部品が自分で見出しの行を描く（部品だけの試験）。 */
  head?: FollowUpHeadRow
  /** ［対応待ちの一覧に戻る］（head を渡すときは、画面が描く）。 */
  onBackToList?: () => void
  /** ［この報告の結果を開く］（検査結果の画面を読める職種だけ）。 */
  onOpenReport?: (reportId: string) => void
}

export function LabFollowUpDetail({ patient, session, followUpId, accessReason = null, onChanged, draft = null, onDraft, head, onBackToList, onOpenReport }: Props) {
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const round = useRef(0)
  // 知らせは、出した患者と指示に結び付けて持つ（別の患者・指示に切り替えたら出さない。lessons「画面」の #259）
  const target = `${patient.patientId}:${followUpId}`
  const [messageFor, setMessageFor] = useState<(Message & { target: string }) | null>(null)
  const message = messageFor !== null && messageFor.target === target ? messageFor : null
  const setMessage = (m: Message | null) => setMessageFor(m === null ? null : { ...m, target })
  const [dialog, setDialog] = useState<{ d: DialogKind; n: number } | null>(null)
  const dialogCount = useRef(0)
  /** 同じ検体の取消の注意の［読み直す］。 */
  const [reread, setReread] = useState<'idle' | 'reading' | 'failed'>('idle')
  const canRespond = session.permissions.includes('lab_result.respond')
  const canConfirm = session.permissions.includes('lab_result.confirm')
  const blockedSender = useSender<string, null>((requestId, rejectionId) => ackBlocked(followUpId, patient.patientId, requestId, rejectionId))

  /** 窓を開く。閉じたときに戻れるよう、開いたボタンにフォーカスを置いてから開く（押してもフォーカスが移らないブラウザがある。UI-7-6）。 */
  const openDialog = (d: DialogKind, from: HTMLElement) => {
    from.focus()
    lastSent.current = null
    setMessage(null)
    setDialog({ d, n: ++dialogCount.current })
  }

  /**
   * 操作の後のフォーカス（13.8 の「窓の後のフォーカス」）。back は、いつも［対応待ちの一覧に戻る］へ。ほかは、フォーカスがページの外に落ちたときだけ移す：
   * 押したボタン（要素で渡す）が残っていればそこへ戻し（送信中に押せなくなって外れた分。続けて Enter で送り直せる）、消えていれば（keep も）
   * ［対応待ちの一覧に戻る］へ。求めは、画面を描き直した後に一度だけ当てる。
   *
   * 記録の後の読み直しは、次に押したボタンの送信より遅れて終わることがある。前の操作の求めで前のボタンへ移すと、続けた Enter が別の操作になるので、
   * 行き先はいつも、いちばん後に送った窓のない操作のボタン（lastSent）にする。それが送信中（押せない）なら何もしない：その結果が届いたときに当てる（PR #1090 の画面 U5）。
   */
  const lastSent = useRef<HTMLElement | null>(null)
  const markSent = (pressed: HTMLElement | null) => {
    lastSent.current = pressed
  }
  const ownBack = useRef<HTMLButtonElement>(null)
  const ownTitle = useRef<HTMLHeadingElement>(null)
  const backRef = head?.backRef ?? ownBack
  const titleRef = head?.titleRef ?? ownTitle
  const wantsBack = useRef(false)
  /** 注意の［読み直す］の後：押したボタンが注意ごと消えたら、一覧に戻るボタンでなく画面の見出しに移す（変わった内容を上から読ませる。13.8）。 */
  const wantsTitle = useRef(false)
  const pressedRef = useRef<HTMLElement | null>(null)
  const [focusAsk, setFocusAsk] = useState(0)
  const askFocus = (to: FocusTo) => {
    if (to === 'back') wantsBack.current = true
    pressedRef.current = to instanceof HTMLElement ? to : null
    setFocusAsk((n) => n + 1)
  }
  useEffect(() => {
    if (focusAsk === 0) return
    const lost = document.activeElement === null || document.activeElement === document.body
    const pressed = lastSent.current ?? pressedRef.current
    const stays = pressed !== null && pressed.isConnected
    const sending = stays && (pressed as HTMLButtonElement).disabled
    if (!wantsBack.current && lost && stays) {
      if (!sending) pressed.focus()
    } else if (wantsBack.current || lost) (wantsTitle.current && !wantsBack.current ? titleRef.current : (backRef.current ?? titleRef.current))?.focus()
    wantsBack.current = false
    wantsTitle.current = false
    pressedRef.current = null
  }, [focusAsk, backRef, titleRef])

  /** 詳細を読む。応答の患者・指示が開いているものと違えば null（FS-1）。後から頼んだ読みがあれば、前の応答は捨てる（FS-2）。 */
  const latest = useRef<Promise<Fetched> | null>(null)
  const readOnce = useCallback(async (): Promise<Fetched> => {
    const mine = ++round.current
    const r = await getFollowUpDetail(patient.patientId, followUpId, accessReason).catch(() => null)
    if (mine !== round.current) return { mine: false, detail: null, forbidden: false }
    if (r === null || !r.ok) return { mine: true, detail: null, forbidden: r !== null && !r.ok && r.problem.status === 403 }
    if (r.value.patientId !== patient.patientId || r.value.followUpId !== followUpId) return { mine: true, detail: null, forbidden: false }
    return { mine: true, detail: r.value, forbidden: false }
  }, [patient.patientId, followUpId, accessReason])
  const fetchDetail = useCallback(() => (latest.current = readOnce()), [readOnce])

  const read = useCallback(async () => {
    setLoad({ kind: 'loading' })
    const got = await fetchDetail()
    if (!got.mine) return
    setLoad(got.detail === null ? { kind: 'failed', forbidden: got.forbidden } : { kind: 'ok', detail: got.detail })
  }, [fetchDetail])

  /**
   * 画面を出したまま読み直す（読み込み中に切り替えず、窓・書式の入力を残す）。読めなければ今の内容を残し、null を返す。
   * 後から頼んだ読みに追い越されたら、失敗とせず、その読みの答えを待って返す（［読み直す］と、記録の後の読み直しが重なるとき。PR #1090 の画面 U5）。
   */
  const refresh = useCallback(async (): Promise<FollowUpDetail | null> => {
    let asked = fetchDetail()
    let got = await asked
    while (!got.mine && latest.current !== null && latest.current !== asked) {
      asked = latest.current
      got = await asked
    }
    if (got.mine && got.detail !== null) {
      setLoad({ kind: 'ok', detail: got.detail })
      setReread('idle')
    }
    return got.detail
  }, [fetchDetail])

  /** 同じ検体の取消の注意の［読み直す］：医師が記録したかを読む。連絡の試みの書きかけは残す。 */
  const rereadDoubt = async (pressed: HTMLElement) => {
    markSent(pressed)
    setReread('reading')
    const fresh = await refresh()
    if (fresh === null) setReread('failed')
    else {
      // 「［読み直す］を押してください」と頼んでいた知らせは、読めたので消す（書式の知らせは、送り直しの案内なので残す）
      setMessageFor((m) => (m !== null && m.near !== 'form' && m.text.includes('［読み直す］') ? null : m))
      onChanged?.()
    }
    wantsTitle.current = true
    askFocus(pressed)
  }

  useEffect(() => {
    const gen = round
    void (async () => {
      await read()
    })()
    return () => {
      gen.current++
    }
  }, [read])

  /**
   * 読めなかったときなどの［読み直す］：押すと、読み込み中の表示でボタンごと消える。フォーカスをページの外（body）に落とさず、待つ間は画面の見出しに置き、
   * また読めなければ新しい［読み直す］に戻す（UI-7-6）。待つ間に職員がほかへ移っていたら、動かさない。
   */
  const readAgainAsked = useRef(false)
  const readAgainRef = useRef<HTMLButtonElement>(null)
  useLayoutEffect(() => {
    if (!readAgainAsked.current) return
    if (load.kind !== 'loading') readAgainAsked.current = false
    const active = document.activeElement
    const lost = active === null || active === document.body
    if (load.kind === 'failed' && (lost || active === titleRef.current)) (readAgainRef.current ?? titleRef.current)?.focus()
    else if (lost) titleRef.current?.focus()
  }, [load.kind, titleRef])

  /** 記録した後：知らせを出し、読み直す。読み直せなければ、画面の内容が古いことを言う（記録したことは変わらない）。 */
  const recorded = async (m: Message, focus: FocusTo) => {
    setDialog(null)
    setMessage(m)
    askFocus(focus)
    onChanged?.()
    const fresh = await refresh()
    if (fresh === null) setMessage({ ...m, kind: 'warning', text: `${m.text}最新の内容は読み込めていません。［読み直す］を押してください。` })
    askFocus(focus === 'back' ? 'keep' : focus)
  }

  /** 記録できたか分からないまま閉じた：読み直した内容で確かめさせる。 */
  const leftUnknown = async (what: string) => {
    setDialog(null)
    setMessage({ kind: 'warning', text: `${what}できたか分かりません。読み直した内容で、状態と対応の記録を確かめてください。` })
    onChanged?.()
    const fresh = await refresh()
    if (fresh === null) setMessage({ kind: 'warning', text: `${what}できたか分かりません。最新の内容も読み込めていません。［読み直す］を押して確かめてください。` })
    askFocus('keep')
  }

  /** 見出しの行。of は、読めた指示の種類・状態・操作（読めていない間は、どの指示のものも出さない）。 */
  const headRow = (of: ReactNode) => {
    if (head !== undefined) return head.slot === null ? null : createPortal(of, head.slot)
    const back = onBackToList !== undefined && <BackToList ref={ownBack} onClick={onBackToList} />
    if (of === null) return back
    return (
      <div className={frame.head}>
        <FollowUpTitle ref={ownTitle} patient={patient} />
        {of}
        {back}
      </div>
    )
  }
  const topMessage = (extra?: ReactNode) =>
    message === null ? null : (
      <Notice kind={message.kind}>
        <span className={styles.row}>
          {message.text}
          {extra}
        </span>
      </Notice>
    )
  const readAgain = (
    <Button
      ref={readAgainRef}
      onClick={() => {
        readAgainAsked.current = true
        void read()
      }}
    >
      読み直す
    </Button>
  )

  if (load.kind === 'loading')
    return (
      <ZeroLook>
        {headRow(null)}
        <div className={styles.message}>
          {topMessage()}
          <p role="status" className={styles.text}>
            結果への対応を読み込んでいます…
          </p>
        </div>
      </ZeroLook>
    )
  if (load.kind === 'failed')
    return (
      <ZeroLook>
        {headRow(null)}
        <div className={styles.message}>
          {topMessage()}
          <Notice kind="error">
            {load.forbidden ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。' : '結果への対応を読み込めませんでした。通信を確かめて、読み直してください。'}
          </Notice>
          {!load.forbidden && <div className={styles.row}>{readAgain}</div>}
        </div>
      </ZeroLook>
    )

  const f = load.detail
  const open = isOpen(f)
  const unlinked = f.linkUnlinked !== null
  const reviewPending = f.reportReviewState !== null && f.reportReviewState !== 'reviewed'
  const blocked = f.blockedCorrection
  const showValues = !f.correctionValuesWithheld && f.correctionValues.length > 0
  const closedText = f.completion !== null ? `この結果は${f.completion.occurredAt !== null ? formatDateTime(f.completion.occurredAt) : ''}に${METHOD_TEXT[f.completion.method ?? ''] ?? 'その他'}で伝えて対応済みにしています。伝え直しが要るかを、医師に確かめてください。` : null

  // 押せない理由（13.6。当てはまるものすべて）
  const reasons: string[] = []
  if (blocked?.identitySuspect === true) reasons.push('検体の取り違えの疑いが消えるまで、対応済みにできません。')
  if (awaitsPhysician(f.specimenDoubt)) reasons.push(cannotCompleteText)
  if (reviewPending) reasons.push('医師が訂正後の値を確認し直すまで、対応済みにできません。')
  if (f.correctionMark !== null) reasons.push(f.correctionValuesWithheld ? '看護師か医師が訂正後の値を見たと記録するまで、対応済みにできません。' : '先に［訂正後の値を見たと記録する］を押してください。')
  if (blocked !== null && !blocked.identitySuspect && !blocked.acknowledged) reasons.push('先に［見たと記録する］を押してください。')

  /** 誤記の印を付けられる記録か（6.5。受診時に説明の完了の印は医師だけ）。 */
  const canRetract = (a: FollowUpAction) => canRespond && a.retraction === null && (a.method !== 'explained_at_visit' || canConfirm)

  /** 内容が変わって断られた（窓なしの操作）：読み直して、知らせを画面に出す。 */
  const refusedOnPage = async (r: { type: string; status: number }, pressed: HTMLElement | null, near?: 'form') => {
    if (r.status !== 409 || !isStale(r.type)) {
      setMessage({ kind: 'error', text: refusalText(r.type, r.status), near })
      askFocus(pressed ?? 'keep')
      return
    }
    const fresh = await refresh()
    onChanged?.()
    setMessage({ kind: 'warning', text: staleText(r.type, r.status, fresh), near })
    askFocus(pressed ?? 'keep')
  }

  const attemptDone = (r: SendResult<null>, pressed: HTMLElement | null) => {
    if (r.kind === 'ok') void recorded({ kind: 'done', text: `記録しました（${now()}）。`, near: 'form' }, pressed ?? 'keep')
    else if (r.kind === 'unknown') {
      setMessage({ kind: 'error', text: unknownText('連絡の試みを記録する'), near: 'form' })
      askFocus(pressed ?? 'keep')
    } else void refusedOnPage(r, pressed, 'form')
  }

  const ackBlockedNow = async (rejectionId: string, pressed: HTMLElement) => {
    markSent(pressed)
    setMessage(null)
    const r = await blockedSender.send(rejectionId)
    if (r === null) return
    if (r.kind === 'ok') await recorded({ kind: 'done', text: `見たと記録しました（${now()}）。` }, pressed)
    else if (r.kind === 'unknown') {
      setMessage({ kind: 'error', text: unknownText('見たと記録する') })
      askFocus(pressed)
    } else await refusedOnPage(r, pressed)
  }

  const withdrawn = (o: WithdrawOutcome) => {
    if (o.kind === 'cancelled') setDialog(null)
    else if (o.kind === 'done') void recorded({ kind: 'done', text: `取り下げました（${now()}）。` }, 'back')
    else if (o.kind === 'unknown') void leftUnknown('取り下げ')
    else {
      setDialog(null)
      setMessage({ kind: 'warning', text: o.text })
      onChanged?.()
      void refresh().then(() => askFocus('keep'))
    }
  }

  const doneText: Record<'complete' | 'correction' | 'unlink' | 'retract', string> = { complete: '対応済みにしました', correction: '記録しました', unlink: '記録しました', retract: '誤記の印を付けました' }
  const hostOf = (d: DialogKind & { kind: 'complete' | 'correction' | 'unlink' | 'retract' }): DialogHost => ({
    patient,
    followUp: f,
    onDone: (by?: UnlinkAckedBy) => {
      if (d.kind === 'unlink' && by !== 'this-request') {
        // 先に別の記録があった（200）：自分が記録したと言わず、今回のメモが残っていないことを伝える（PR #1047 の臨床安全 R8）
        const other = by ?? 'unknown'
        void recorded({ kind: 'warning', text: `${alreadyAckedText[other]}。${lostNoteText(other)}` }, 'keep')
        return
      }
      void recorded({ kind: 'done', text: `${doneText[d.kind]}（${now()}）。` }, d.kind === 'complete' ? 'back' : 'keep')
    },
    onClose: (unknown) => (unknown ? void leftUnknown(d.kind === 'complete' ? '対応済みに' : '記録') : setDialog(null)),
    onStale: async (type, status) => {
      const fresh = await refresh()
      onChanged?.()
      const text = staleText(type, status, fresh)
      if (d.kind === 'correction' && fresh !== null && fresh.correctionMark === null) {
        // 訂正の印そのものがなくなった（結び付けの取消・別の職員が先に記録した）：窓に出す値がないので閉じ、知らせを画面に残す（PR #940 のコード N1）
        setDialog(null)
        setMessage({ kind: 'warning', text })
        askFocus('keep')
        return null
      }
      return text
    },
    onReload: async (text) => {
      const fresh = await refresh()
      onChanged?.()
      if (fresh !== null && stillApplies(d, fresh)) return true
      setDialog(null)
      setMessage({ kind: 'warning', text: fresh === null ? `${text}最新の内容は読み込めていません。［読み直す］を押してください。` : text })
      askFocus('keep')
      return false
    },
  })

  // 連絡の試みの知らせは、書式がある間は書式の近くに、書式が消えたら（先に閉じられたなど）上に出す
  const nearForm = message?.near === 'form' && open && canRespond

  // 取り込めていない訂正を見たと記録する操作：その知らせの中に置く（13.6 の3）。記録しても「見たと記録済み」が残るので、窓は出さない
  const ackBlockedButton = !unlinked && canRespond && blocked !== null && !blocked.acknowledged && blocked.rejectionId !== null && (
    <Button busy={blockedSender.busy} busyText="記録しています…" onClick={(e) => void ackBlockedNow(blocked.rejectionId!, e.currentTarget)}>
      見たと記録する
    </Button>
  )

  return (
    <ZeroLook>
      {headRow(
        <>
          <span>{f.name}</span>
          <StateLabel kind={followUpStateKind(f.state)}>{followUpStateText(f.state, unlinked)}</StateLabel>
          {canConfirm && open && !unlinked && (
            <Button variant="quiet" className={styles.withdraw} onClick={(e) => openDialog({ kind: 'withdraw' }, e.currentTarget)}>
              指示を取り下げる
            </Button>
          )}
        </>,
      )}
      <section className={styles.detail}>
        {message !== null && !nearForm && <div className={frame.notices}>{topMessage(message.text.includes('［読み直す］') ? readAgain : undefined)}</div>}
        <div className={styles.columns}>
          <div className={styles.column}>
            <div className={styles.notices}>
              {f.linkUnlinked !== null && (
                <>
                  <Notice kind="warning">この結果は、この患者のものではありませんでした。対応は続けません。</Notice>
                  {f.contactedPatient === true && (
                    <div className={styles.strong}>
                      <Notice kind="warning">この患者に、別の患者の結果を伝えた可能性があります。訂正の連絡が要るかを判断してください。</Notice>
                    </div>
                  )}
                  {f.unlinkAcked !== null && (
                    <p className={styles.text}>
                      取消の知らせを確かめた記録：{who(f.unlinkAcked.ackedBy)} {f.unlinkAcked.ackedAt !== null ? formatDateTime(f.unlinkAcked.ackedAt) : '日時は不明'}　メモ：{f.unlinkAcked.note ?? '（メモなし）'}
                    </p>
                  )}
                </>
              )}
              {blocked?.identitySuspect === true && (
                <div className={styles.strong}>
                  <Notice kind="warning">
                    <div className={styles.noticeRow}>
                      <span>
                        検体の取り違えの疑いがあります。この結果を伝えないでください。医師に確かめてください。{closedText !== null && !open && closedText}
                        {blocked.acknowledged && '（見たと記録済み）'}
                      </span>
                      {ackBlockedButton}
                    </div>
                  </Notice>
                </div>
              )}
              {f.specimenDoubt !== null && <DoubtNotice followUp={f} doubt={f.specimenDoubt} physician={canConfirm} rereading={reread === 'reading'} onReread={(pressed) => void rereadDoubt(pressed)} />}
              {awaitsPhysician(f.specimenDoubt) && reread === 'failed' && <Notice kind="error">最新の内容を読み込めませんでした。通信を確かめて、もう一度［読み直す］を押してください。</Notice>}
              {blocked !== null && !blocked.identitySuspect && (
                <Notice kind="warning">
                  <div className={styles.noticeRow}>
                    <span>
                      {closedText !== null ? '伝えた後に、取り込めていない訂正が分かりました。' : '検査会社の訂正が届きましたが、取り込めていません。'}
                      {f.correctionValuesWithheld ? '医師のメモのほかに、値を伝えないでください。' : '表の値は訂正の前の値です。'}
                      {closedText !== null && !open && closedText}
                      {blocked.acknowledged && '（見たと記録済み）'}
                    </span>
                    {ackBlockedButton}
                  </div>
                </Notice>
              )}
              {f.correctionMark !== null && (
                <Notice kind="warning">
                  <div className={styles.noticeRow}>
                    <span>
                      {closedText !== null && !open ? '伝えた後に、結果が訂正されました。' : ''}
                      結果が訂正されました（{formatDateTime(f.correctionMark.importedAt)}。変わった項目：{f.correctionMark.changedItemNames.join('・')}）。
                      {f.correctionValuesWithheld
                        ? '訂正後の値は、医事職員の画面には出ません。看護師か医師に、訂正後の値を見たと記録するよう頼んでください。'
                        : '訂正の前の値を伝えていないか確かめてください。'}
                      {closedText !== null && !open && closedText}
                    </span>
                    {canRespond && !f.correctionValuesWithheld && !unlinked && (
                      <Button onClick={(e) => openDialog({ kind: 'correction' }, e.currentTarget)}>訂正後の値を見たと記録する</Button>
                    )}
                  </div>
                </Notice>
              )}
              {f.correctionMark && f.correctionValuesWithheld && <p>医師が指示を取り下げて、指示し直すこともあります。</p>}
              {reviewPending && <Notice kind="warning">医師が訂正後の値をまだ確認していません。確認し直すまで、対応済みにできません。連絡の試みは記録できます。</Notice>}
            </div>
            <Panel title="指示">
              <dl className={styles.facts}>
                <dt>種類</dt>
                <dd>{f.name}</dd>
                <dt>メモ</dt>
                <dd>{f.memo ?? '（メモなし）'}</dd>
                <dt>指示</dt>
                <dd>
                  {who(f.instructedBy)} {formatDateTime(f.instructedAt)}
                </dd>
                <dt>結果</dt>
                <dd>
                  {f.collectedOn !== null ? `採取日 ${formatDate(f.collectedOn)}` : ''} {f.sourceName ?? ''} {f.itemNames ?? ''}
                </dd>
                {f.withdrawal !== null && (
                  <>
                    <dt>取り下げ</dt>
                    <dd>
                      {f.withdrawal.withdrawnAt !== null ? formatDateTime(f.withdrawal.withdrawnAt) : ''} 理由：{f.withdrawal.reason ?? ''}
                    </dd>
                  </>
                )}
                {f.linkUnlinked !== null && (
                  <>
                    <dt>結び付けの取消</dt>
                    <dd>
                      {f.linkUnlinked.unlinkedAt !== null ? formatDateTime(f.linkUnlinked.unlinkedAt) : ''} {who(f.linkUnlinked.unlinkedBy)} 理由：{f.linkUnlinked.reason ?? ''}
                    </dd>
                  </>
                )}
              </dl>
            </Panel>
            {showValues && (
              <Panel title="訂正の前後の値">
                <Table
                  caption="訂正の前後の値"
                  captionHidden
                  rowKey={(v) => v.resultId}
                  rowLabel={(v) => v.itemName}
                  emptyText="訂正で変わった値はありません。"
                  rows={[...f.correctionValues]}
                  columns={[
                    { key: 'item', header: '項目', cell: (v) => v.itemName },
                    { key: 'before', header: '指示のときの値', cell: (v) => v.beforeValue ?? '―', numeric: true },
                    { key: 'after', header: '今の値', cell: (v) => <span className={styles.changed}>{v.afterValue}</span>, numeric: true },
                    { key: 'unit', header: '単位', cell: (v) => v.unit },
                  ]}
                />
              </Panel>
            )}
            <Panel title="対応の記録">
              {f.actions.length === 0 ? <p>対応の記録はありません。</p> : <Records actions={f.actions} canRetract={canRetract} onRetract={(a, from) => openDialog({ kind: 'retract', actionId: a.actionId }, from)} />}
            </Panel>
          </div>
          <div className={[styles.column, styles.side].join(' ')}>
            {/* ① 連絡先：開いている患者の基本情報から（患者を切り替えたら、この画面ごと作り直す。FS-1） */}
            <p className={styles.contact}>
              電話番号：{patient.phone != null && patient.phone !== '' ? <b className={styles.phone}>{patient.phone}</b> : 'なし'}
            </p>
            {open && canRespond && (
              <AttemptForm
                followUpId={f.followUpId}
                patientId={patient.patientId}
                initial={draft}
                onDraft={(d) => onDraft?.(d)}
                onSend={markSent}
                onResult={attemptDone}
                notice={nearForm ? topMessage() : null}
              />
            )}
            {open && canRespond && (
              <Panel title="伝え終えたとき">
                <div className={styles.row}>
                  <Button variant="heavy" disabled={reasons.length > 0} onClick={(e) => openDialog({ kind: 'complete' }, e.currentTarget)}>
                    対応済みにする
                  </Button>
                </div>
                {reasons.length > 0 && (
                  <ul className={styles.reasons}>
                    {reasons.map((text) => (
                      <li key={text}>{text}</li>
                    ))}
                  </ul>
                )}
              </Panel>
            )}
            {unlinked && canRespond && f.unlinkAcked === null && (
              <Panel title="取消の知らせ">
                <Button onClick={(e) => openDialog({ kind: 'unlink' }, e.currentTarget)}>確かめたと記録する</Button>
              </Panel>
            )}
            {onOpenReport !== undefined && f.reportId !== null && !unlinked && (
              <div>
                <Button onClick={() => onOpenReport(f.reportId!)}>この報告の結果を開く</Button>
              </div>
            )}
          </div>
        </div>

        {dialog?.d.kind === 'complete' && <CompleteDialog key={dialog.n} host={hostOf(dialog.d)} />}
        {dialog?.d.kind === 'correction' && f.correctionMark !== null && <CorrectionDialog key={dialog.n} host={hostOf(dialog.d)} correctionId={f.correctionMark.correctionId} />}
        {dialog?.d.kind === 'unlink' && <UnlinkNoticeDialog key={dialog.n} host={hostOf(dialog.d)} />}
        {dialog?.d.kind === 'retract' && <RetractDialog key={dialog.n} host={hostOf(dialog.d)} actionId={dialog.d.actionId} />}
        {dialog?.d.kind === 'withdraw' && <WithdrawDialog key={dialog.n} patient={patient} target={f} onClose={withdrawn} />}
      </section>
    </ZeroLook>
  )
}

/** 見出し（画面の名前・患者ID・氏名。UI-3-7）。 */
export function FollowUpTitle({ patient, ref }: { patient: PatientDetail; ref: Ref<HTMLHeadingElement> }) {
  return (
    <h1 ref={ref} tabIndex={-1} className={frame.title}>
      結果への対応　対象：患者ID {formatPatientNumber(patient.patientNumber)}　{patient.name}
    </h1>
  )
}

/** ［対応待ちの一覧に戻る］：見出しの行の右の端。 */
export function BackToList({ onClick, ref }: { onClick: () => void; ref: Ref<HTMLButtonElement> }) {
  return (
    <Button ref={ref} className={styles.back} onClick={onClick}>
      対応待ちの一覧に戻る
    </Button>
  )
}

function Records({ actions, canRetract, onRetract }: { actions: readonly FollowUpAction[]; canRetract: (a: FollowUpAction) => boolean; onRetract: (a: FollowUpAction, from: HTMLElement) => void }) {
  return (
    <ul className={styles.records}>
      {actions.map((a) => (
        <li key={a.actionId}>
          <span className={a.retraction ? styles.retracted : undefined}>
            {a.occurredAt ? formatDateTime(a.occurredAt) : ''} {METHOD_TEXT[a.method ?? ''] ?? ''} {a.entryKind === 'completion' ? '対応済み' : (RESULT_TEXT[a.result ?? ''] ?? '')} {who(a.recordedBy)}
            {a.note ? `　${a.note}` : ''}
          </span>
          {a.retraction && (
            <span>
              　誤記の印：{a.retraction.note ?? ''}（{who(a.retraction.recordedBy)} {a.retraction.recordedAt ? formatDateTime(a.retraction.recordedAt) : ''}）
            </span>
          )}
          {canRetract(a) && (
            <>
              {' '}
              <Button variant="quiet" onClick={(e) => onRetract(a, e.currentTarget)}>
                誤記の印を付ける
              </Button>
            </>
          )}
        </li>
      ))}
    </ul>
  )
}
