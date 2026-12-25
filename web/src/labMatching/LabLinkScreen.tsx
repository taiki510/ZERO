// 検査結果を患者に結び付ける（LM2。docs/specs/lab-results-import.md 13.2・13.6・13.7。見本 design/mocks/li-link-search.html・li-link.html）。
// 別の患者に結び付ける取り違え（HZ-521・HZ-006）を防ぐ画面。守ること（13.2）：
// - 自動で選ばない：検索で1人だけでも、ファイルの指示の番号と同じ指示があっても、選ばれた状態にしない。確認する医師も既定を置かない。
// - 患者を選ぶたびに「選んだ回」（pick）を新しくし、並べ（7.4）は、選んだ回・patientId・reportId の3つが今と同じときだけ使う。
// - 選び直したら、前の患者の列・印・指示・医師・理由をすぐ消す（前の患者について書いた理由で、別の患者に結び付けない）。
// - 並べを読み直して、別の報告の取消（sameSpecimenUnlinks）が前に出したものと違えば、書いてあった理由を消す（取消を知らずに書いた理由で結び付けない。6.2.1）。
// - 違いの印はサーバーの値をそのまま出す。氏名は比べていないので「目で比べてください」。
// - 窓に出したものだけを送る：窓を開いた時点の並べ・報告・指示・医師・理由を写し（snapshot）として渡し、後から届いた応答で差し替えない。
// 枠は、報告を開くたびにこの画面を作り直す（key）。前の報告の中身・遅れた応答は残らない。
import { useCallback, useContext, useEffect, useRef, useState, type FormEvent, type Ref } from 'react'
import { createPortal } from 'react-dom'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, searchPatients, type AccessReason, type IdentityRow, type SearchQuery, type StaffRef } from '../patients/api'
import { identityText, PatientsEnvContext, useFailureText } from '../patients/env'
import { formatBirth, normalizeKana, normalizePatientNumberInput, parseBirthDate, sexLabels } from '../patients/format'
import { ReasonDialog } from '../patients/ReasonDialog'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { Button, formatDate, Mark, Notice, Panel, PatientNumber, SelectField, TextArea, TextField, ZeroLook } from '../ui'
import { getLinkPreview, getPhysicians, liveLink, unlinked, type LinkPreview, type PreviewOrder, type ReportDetail, type ReportLink } from './api'
import styles from './labMatching.module.css'
import type { LinkedNotice } from './LabUnmatchedScreen'
import { compare, differingLabels, needsReason, unsubjected, type CompareRow } from './linkCompare'
import { LinkDialog, type LinkOutcome, type LinkSnapshot } from './LinkDialog'
import { AlreadyLinked, CurrentState, IdentityChanged, LinkedSentence, NoticeArea, PastUnlinked, SameSpecimenUnlinked, UnlinkedBefore, type Target } from './parts'
import { useAlive, useArrivalFocus, useReportReader, type FreshRead } from './reader'
import { identityChanged, isBlank, reasonLimit, staffText } from './text'

type Props = {
  reportId: string
  onBack: () => void
  onOpenReport: (reportId: string) => void
  /** 結び付いた。一覧に戻り、完了の知らせを出す。 */
  onLinked: (notice: LinkedNotice) => void
  /** 結び付けが変わった・変わったかもしれない（左の列の件数を読み直す）。 */
  onChanged: () => void
}

type Preview = { readonly kind: 'loading' } | { readonly kind: 'ready'; readonly value: LinkPreview } | { readonly kind: 'failed'; readonly text: string }

/** 選んだ指示：labOrderId、指示を選ばない（none）、まだ選んでいない（null）。 */
type Choice = { readonly labOrderId: string } | 'none' | null

type Message =
  /** 結び付いたかを、報告を読み直して確かめている間。 */
  | { readonly kind: 'checking' }
  | { readonly kind: 'plain'; readonly level: 'warning' | 'error'; readonly lead?: string; readonly text: string }
  | { readonly kind: 'taken'; readonly link: ReportLink; readonly chosen: LinkPreview }
  | { readonly kind: 'current'; readonly lead: string | null; readonly target: Target; readonly read: FreshRead }

type FieldErrors = { readonly reason?: string; readonly reviewer?: string; readonly order?: string }

/** 書いた理由。cleared は、別の報告の取消が増えたために理由を消した訳を出しているか。 */
type Reason = { readonly text: string; readonly cleared: boolean }
const noReason: Reason = { text: '', cleared: false }

/** 前に出した取消の並びと、読み直した並びが違うか（順は問わない）。 */
function unlinksChanged(shown: ReadonlySet<string>, now: LinkPreview): boolean {
  return shown.size !== now.sameSpecimenUnlinks.length || now.sameSpecimenUnlinks.some((u) => !shown.has(u.linkId))
}

const cannotOpenText = 'この患者か結果を開けません。一覧に戻ってください。'

export function LabLinkScreen({ reportId, onBack, onOpenReport, onLinked, onChanged }: Props) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const { read, ask } = useReportReader(reportId)
  const [report, setReport] = useState<{ kind: 'loading' } | { kind: 'ready'; detail: ReportDetail } | { kind: 'failed'; text: string }>({ kind: 'loading' })
  const [patient, setPatient] = useState<IdentityRow | null>(null)
  const [preview, setPreview] = useState<Preview | null>(null)
  const [choice, setChoice] = useState<Choice>(null)
  const [reviewerId, setReviewerId] = useState('')
  const [reason, setReason] = useState<Reason>(noReason)
  // 画面の印では要らないのに、サーバーが理由を求めたとき（400 link-reason-required）。欄を出して書けるようにする。
  const [reasonDemanded, setReasonDemanded] = useState(false)
  const [errors, setErrors] = useState<FieldErrors>({})
  const [message, setMessage] = useState<Message | null>(null)
  const [reloading, setReloading] = useState(false)
  const [askPreview, setAskPreview] = useState<IdentityRow | null>(null)
  const [dialog, setDialog] = useState<LinkSnapshot | null>(null)
  const [physicians, setPhysicians] = useState<readonly StaffRef[] | 'loading' | 'failed' | null>(null)
  const pick = useRef(0)
  // 選んだ患者について、最後に画面に出せた別の報告の取消（読み直しに失敗しても捨てず、次に読めたときに比べる）。
  const shownUnlinks = useRef<ReadonlySet<string> | null>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  useArrivalFocus(headingRef)
  const compareRef = useRef<HTMLTableElement>(null)
  // 患者を選んだ・選び直した後の、次の描画でのフォーカスの行き先（1回だけ当てる）。
  const focusNext = useRef<'compare' | null>(null)
  const [focusNumber, setFocusNumber] = useState(0)

  /** 7.7 を読んで当てる。読めなければ前に読んだ番号のまま残るが、古い番号で送ってもサーバーが 409 で止める（6.3 の3）。 */
  const readReport = useCallback(async (): Promise<FreshRead | null> => {
    const r = await read()
    if (r.kind === 'stale') return null
    if (r.kind === 'ok') setReport({ kind: 'ready', detail: r.detail })
    return r
  }, [read])

  useEffect(() => {
    void (async () => {
      const r = await readReport()
      if (r === null || r.kind === 'ok') return
      setReport({
        kind: 'failed',
        text:
          r.kind === 'declined'
            ? '開く理由を選んでいないので、検査結果の報告を開いていません。'
            : r.why === 'not-found'
              ? cannotOpenText
              : r.why === 'forbidden'
                ? 'この報告を見る権限がありません。必要なら管理者に頼んでください。'
                : '検査結果の報告を読み込めませんでした。一覧に戻って、もう一度開いてください。',
      })
    })()
  }, [readReport])

  // 知らせが出たら、そこへフォーカスを移す（押したボタンは窓ごと消えている。UI-6-9・7-6）。
  // 窓は閉じるときに元のボタンへフォーカスを戻すので、その後（effect）に移す。
  useEffect(() => {
    if (message !== null && dialog === null) messageRef.current?.focus()
  }, [message, dialog])
  useEffect(() => {
    if (focusNext.current === null || preview?.kind !== 'ready') return
    focusNext.current = null
    compareRef.current?.focus()
  }, [preview])

  /** 患者を選ぶ前に戻す。前の患者についての選びと文字を、すべて消す（13.2 の3）。 */
  const clearPatient = () => {
    pick.current++
    shownUnlinks.current = null
    setPatient(null)
    setPreview(null)
    setAskPreview(null)
    setChoice(null)
    setReviewerId('')
    setReason(noReason)
    setReasonDemanded(false)
    setErrors({})
  }

  /** 並べを読む（7.4）。後から選んだ患者がいれば、成功も失敗も捨てる。 */
  const loadPreview = async (who: IdentityRow, accessReason: AccessReason | null) => {
    const mine = ++pick.current
    const current = () => alive.current && mine === pick.current
    setPreview({ kind: 'loading' })
    try {
      const r = await getLinkPreview(reportId, who.patientId, accessReason)
      if (!current()) return
      if (!r.ok) {
        setPreview({ kind: 'failed', text: r.problem.status === 404 ? cannotOpenText : '選んだ患者の情報を読み込めませんでした。' })
        return
      }
      // 選んだ患者・開いている報告の応答でなければ使わない。
      if (r.value.patientId !== who.patientId || r.value.reportId !== reportId) {
        setPreview({ kind: 'failed', text: '選んだ患者の情報を読み込めませんでした。' })
        return
      }
      const shown = shownUnlinks.current
      shownUnlinks.current = new Set(r.value.sameSpecimenUnlinks.map((u) => u.linkId))
      setPreview({ kind: 'ready', value: r.value })
      if (shown !== null && unlinksChanged(shown, r.value)) setReason((x) => ({ text: '', cleared: x.cleared || !isBlank(x.text) }))
      // 読み直しで選んでいた指示がなくなっていたら、選びを外す。
      setChoice((c) => (c !== null && c !== 'none' && !r.value.orders.some((o) => o.labOrderId === c.labOrderId) ? null : c))
    } catch (e) {
      if (!current()) return
      if (e instanceof ForbiddenError && e.reasonRequired) {
        setAskPreview(who)
        return
      }
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) env.onForbidden()
      setPreview({ kind: 'failed', text: e instanceof ForbiddenError ? 'この操作の権限がありません。必要なら管理者に頼んでください。' : '選んだ患者の情報を読み込めませんでした。' })
    }
  }
  // 並べを読み直すときに使う、選んだ患者の開く理由（患者を選び直したら使わない）。
  const previewReason = useRef<AccessReason | null>(null)

  const choosePatient = (row: IdentityRow) => {
    clearPatient()
    setMessage(null)
    setPatient(row)
    previewReason.current = null
    focusNext.current = 'compare'
    void loadPreview(row, null)
  }
  const rechoose = () => {
    clearPatient()
    setMessage(null)
    setFocusNumber((n) => n + 1)
  }
  const chooseReason = (r: AccessReason) => {
    if (askPreview === null) return
    previewReason.current = r
    const who = askPreview
    setAskPreview(null)
    void loadPreview(who, r)
  }

  const loadPhysicians = async () => {
    setPhysicians('loading')
    try {
      const r = await getPhysicians()
      setPhysicians(r.ok ? r.value : 'failed')
    } catch (e) {
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) env.onForbidden()
      setPhysicians('failed')
    }
  }
  const chooseOrder = (c: Choice) => {
    setChoice(c)
    setErrors((e) => ({ reason: e.reason }))
    if (c === 'none' && (physicians === null || physicians === 'failed')) void loadPhysicians()
    if (c !== 'none') setReviewerId('')
  }

  const detail = report.kind === 'ready' ? report.detail : null
  const live = detail === null ? null : liveLink(detail)
  const ready = preview?.kind === 'ready' ? preview.value : null
  const order = ready !== null && choice !== null && choice !== 'none' ? (ready.orders.find((o) => o.labOrderId === choice.labOrderId) ?? null) : null
  const reviewer = choice === 'none' && Array.isArray(physicians) ? ((physicians as readonly StaffRef[]).find((p) => p.staffId === reviewerId) ?? null) : null
  const differs = ready !== null && (reasonDemanded || needsReason(ready, choice === 'none' ? 'none' : order))
  // 前に取り消した患者なら、違いがなくても理由が要る（検体の取り違えでは、比べた欄に違いが出ない。13.6）。
  // 取消の履歴と、送る番号（expectedLinkNo）は同じ detail から作る。古い履歴のまま送れば、サーバーが番号の違いで止める（6.3 の3）。
  const relinking = ready !== null && detail !== null && unlinked(detail.links, ready.patientId).length > 0
  // 別の報告で取り消した、同じ検体かもしれない結び付けがあるときも同じ（6.2.1。こちらはサーバーも理由を求める）。
  const reasonNeeded = differs || relinking || (ready !== null && ready.sameSpecimenUnlinks.length > 0)
  // 押せない理由は1つずつ出す（13.6）。
  const blockedBy =
    message?.kind === 'checking'
      ? '今の状態を確かめています…'
      : live !== null
      ? 'この結果は、いま患者に結び付いています。別の患者に結び付けるときは、［報告を開く］から先に取り消してください。'
      : ready === null
        ? '患者を選ぶと、検査の指示を選べます。'
        : choice === null
          ? '検査の指示を選ぶか、「指示を選ばずに結び付ける」を選んでください。'
          : choice === 'none' && reviewer === null
            ? '確認する医師を選んでください。'
            : reasonNeeded && isBlank(reason.text)
              ? differs
                ? '違いがあるので、理由を入れてください。'
                : relinking
                  ? '前に取り消した患者なので、理由を入れてください。'
                  : '別の報告で結び付けが取り消された患者なので、理由を入れてください。'
              : reason.text.length > reasonLimit && reasonNeeded
                ? `理由は${reasonLimit}字までです。`
                : null

  const openDialog = () => {
    if (detail === null || ready === null || blockedBy !== null) return
    setMessage(null)
    setErrors({})
    setReason((r) => ({ text: r.text, cleared: false }))
    setDialog({
      detail,
      preview: ready,
      order,
      reviewer: order !== null ? order.author : reviewer,
      reason: reasonNeeded ? reason.text : null,
      expectedLinkNo: Math.max(0, ...detail.links.map((l) => l.linkNo)) + 1,
    })
  }

  const target = (s: LinkSnapshot): Target => ({ after: 'link', chosen: { patientId: s.preview.patientId, patientNumber: s.preview.patient.patientNumber, name: s.preview.patient.name } })

  /**
   * 窓の結果を受ける。窓はすぐ閉じ、報告の読み直しが要るものは「今の状態を確かめています…」を出して待つ（その間は結び付けられない）。
   * 画面を離れた後に届いたものは、窓の側で捨てている（左の列の件数だけを読み直す）。
   */
  const finish = async (s: LinkSnapshot, outcome: LinkOutcome) => {
    setDialog(null)
    if (outcome.kind !== 'cancelled') onChanged()
    /** 報告を読み直して、今の状態の文を出す。 */
    const showCurrent = async (lead: string | null) => {
      setMessage({ kind: 'checking' })
      const r = await readReport()
      if (r !== null) setMessage({ kind: 'current', lead, target: target(s), read: r })
    }
    switch (outcome.kind) {
      case 'cancelled':
        return
      case 'done':
        onLinked({ reportId, patientNumber: s.preview.patient.patientNumber, name: s.preview.patient.name, reviewer: staffText(s.reviewer) })
        return
      case 'done-after-resend': {
        // 送り直しの成功：最初の要求の中身で記録されている。知らせは、記録された結び付けから作る（13.2 の9）。
        setMessage({ kind: 'checking' })
        const r = await readReport()
        if (r === null) return
        const link = r.kind === 'ok' ? liveLink(r.detail) : null
        if (link !== null && link.linkNo === outcome.linkNo) onLinked({ reportId, patientNumber: link.patient.patientNumber, name: link.patient.name, reviewer: staffText(link.reviewer) })
        else setMessage({ kind: 'current', lead: null, target: target(s), read: r })
        return
      }
      case 'left-unknown':
        return showCurrent(null)
      case 'resend-refused':
        return showCurrent(`最初に送った操作が記録されたか、確かめられませんでした。${outcome.why === 'forbidden' ? '（いまは、この操作の権限がありません。）' : ''}`)
      case 'request-id-reused':
        return showCurrent('前に送った操作が、先に記録されています。いまの内容では記録していません。')
      case 'taken': {
        setMessage({ kind: 'checking' })
        const r = await readReport()
        if (r === null) return
        if (r.kind !== 'ok') {
          setMessage({ kind: 'current', lead: 'この結果の結び付けが、先に変わりました。いまの操作では記録していません。', target: target(s), read: r })
          return
        }
        const link = liveLink(r.detail)
        setMessage(
          link !== null
            ? { kind: 'taken', link, chosen: s.preview }
            : { kind: 'plain', level: 'warning', text: 'この結果の結び付けが、先に変わりました。いまの操作では記録していません。もう一度比べてください。' },
        )
        return
      }
      case 'demographics-changed':
        setMessage({ kind: 'plain', level: 'warning', text: '比べている間に、選んだ患者の基本情報が変わりました。結び付けていません。新しい情報を並べ直したので、もう一度比べてください。' })
        if (patient !== null) await loadPreview(patient, previewReason.current)
        return
      case 'unlinks-changed': {
        // 先に理由を消してから読み直す：書いてあった理由は、取消を知らずに書いたもの。読み直しに失敗しても戻さない。
        const written = !isBlank(reason.text)
        setReason(noReason)
        setMessage({
          kind: 'plain',
          level: 'warning',
          lead: '結び付けていません。',
          text: `比べている間に、同じ検体かもしれない別の報告で、この患者との結び付けが取り消されました。${written ? '書いてあった理由は消しました。' : ''}取消の理由を読み、結び付けるときは、理由を${written ? '書き直して' : '入れて'}ください。`,
        })
        if (patient !== null) await loadPreview(patient, previewReason.current)
        return
      }
      case 'order-not-current':
        setChoice(null)
        setMessage({ kind: 'plain', level: 'warning', text: '選んだ検査の指示が、取り消されたか訂正されました。結び付けていません。指示を選び直してください。' })
        if (patient !== null) await loadPreview(patient, previewReason.current)
        return
      case 'context-mismatch':
        clearPatient()
        setMessage({ kind: 'plain', level: 'error', text: '選んだ患者と検査の指示の患者が違うため、結び付けていません。患者を選び直してください。' })
        return
      case 'not-found':
        setMessage({ kind: 'plain', level: 'error', text: cannotOpenText })
        return
      case 'field':
        setErrors({ [outcome.field]: outcome.text })
        if (outcome.field === 'reason') setReasonDemanded(true)
        return
      case 'refused':
        setMessage({ kind: 'plain', level: 'error', text: '結び付けていません。報告を開き直して、もう一度比べてください。' })
        return
    }
  }

  const reloadCurrent = async () => {
    if (message?.kind !== 'current') return
    setReloading(true)
    const r = await readReport()
    if (!alive.current) return
    setReloading(false)
    // 前に付けた前置き（前に送った操作が…）は、同じ操作についてのことなので残す。
    if (r !== null) setMessage({ ...message, read: r })
  }

  return (
    <section aria-labelledby="lab-link-title" className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id="lab-link-title" ref={headingRef} tabIndex={-1} className={styles.title}>
            検査結果を患者に結び付ける
          </h1>
          <span className={styles.spacer} />
          <Button onClick={onBack}>一覧に戻る</Button>
        </div>
        {detail !== null && <ReportLine detail={detail} />}
        <div className={styles.scroll}>
          {message !== null && (
            <NoticeArea ref={messageRef}>
              {message.kind === 'checking' && <p role="status">今の状態を確かめています…</p>}
              {message.kind === 'plain' && (
                <Notice kind={message.level}>
                  {message.lead !== undefined && <strong>{message.lead}</strong>}
                  {message.text}
                </Notice>
              )}
              {message.kind === 'taken' && (
                <Notice kind="warning">
                  <span className={styles.stack}>
                    <AlreadyLinked link={message.link} chosen={{ patientId: message.chosen.patientId, ...message.chosen.patient }} />
                    <Button onClick={() => onOpenReport(reportId)}>報告を開く</Button>
                  </span>
                </Notice>
              )}
              {message.kind === 'current' && (
                <CurrentState lead={message.lead} target={message.target} read={message.read} busy={reloading} onReload={() => void reloadCurrent()} onOpenReport={() => onOpenReport(reportId)} />
              )}
            </NoticeArea>
          )}
          {report.kind === 'loading' && (
            <p role="status" className={styles.message}>
              検査結果の報告を読み込んでいます…
            </p>
          )}
          {report.kind === 'failed' && (
            <NoticeArea>
              <Notice kind="error">{report.text}</Notice>
            </NoticeArea>
          )}
          {detail !== null && identityChanged(detail.blockedReasons) && (
            <NoticeArea>
              <IdentityChanged />
            </NoticeArea>
          )}
          {detail !== null && (
            <div className={`${styles.columns} ${patient !== null ? styles.compareColumns : styles.searchColumns}`}>
              <Panel
                title="結果の側と選んだ患者を比べる"
                variant="card"
                actions={
                  patient !== null ? (
                    <>
                      {ready !== null && <RowIdentityMarks row={ready.patient} />}
                      <Button variant="quiet" onClick={rechoose}>
                        患者を選び直す
                      </Button>
                    </>
                  ) : undefined
                }
              >
                <div className={styles.gap}>
                  <CompareTable ref={compareRef} detail={detail} preview={ready} />
                  {patient === null && <PastUnlinked links={detail.links} />}
                  {preview?.kind === 'loading' && <p role="status">選んだ患者の情報を読み込んでいます…</p>}
                  {preview?.kind === 'failed' && (
                    <Notice kind="error">
                      <span className={styles.line}>
                        <span>{preview.text}</span>
                        {patient !== null && <Button onClick={() => void loadPreview(patient, previewReason.current)}>もう一度読み込む</Button>}
                      </span>
                    </Notice>
                  )}
                  {ready !== null && <DifferenceNotice preview={ready} choice={choice === 'none' ? 'none' : order} />}
                </div>
              </Panel>
              {/* 検索の欄と結果は、患者を選んでいる間は隠すだけにする（選び直しで、同じ条件から続けられる）。報告が替わればこの画面ごと作り直す */}
              {(patient !== null || live === null) && (
                <div hidden={patient !== null}>
                  <PatientSearch detail={detail} hidden={patient !== null} focusNumber={focusNumber} onChoose={choosePatient} />
                </div>
              )}
              {/* 結び付いている報告では探させない（選んでも結び付けられず、要らない患者の情報を開くだけになる）。同じ場所に、今の患者と取り消しへの道を置く */}
              {patient === null && live !== null && <NowLinked link={live} onOpenReport={() => onOpenReport(reportId)} />}
              {ready !== null && (
                <Panel title="検査の指示を選ぶ" variant="card">
                  <div className={styles.gap}>
                    <UnlinkedBefore links={detail.links} patientId={ready.patientId} />
                    <SameSpecimenUnlinked undone={ready.sameSpecimenUnlinks} />
                    {reason.cleared && (
                      <Notice kind="warning">並べ直す間に、別の報告の取消が増えたため、書いてあった理由は消しました。上の取消の理由を読み、結び付けるときは、理由を書き直してください。</Notice>
                    )}
                    <span className={styles.sub}>
                      ファイルの指示の番号：{ready.fileOrderRef !== null ? <span className={`${styles.mono} ${styles.breakAll}`}>{ready.fileOrderRef}</span> : 'なし'}
                    </span>
                    {ready.orders.length === 0 && <p>結び付けられる検査の指示はありません。</p>}
                    <OrderChoices preview={ready} choice={choice} onChoose={chooseOrder} />
                    {errors.order !== undefined && <Notice kind="error">{errors.order}</Notice>}
                    {errors.reviewer !== undefined && choice !== 'none' && <Notice kind="error">{errors.reviewer}</Notice>}
                    {choice === 'none' && (
                      <ReviewerField
                        physicians={physicians}
                        value={reviewerId}
                        error={errors.reviewer}
                        onChange={(id) => {
                          setReviewerId(id)
                          setErrors((e) => ({ reason: e.reason }))
                        }}
                        onRetry={() => void loadPhysicians()}
                      />
                    )}
                    {choice !== null && reasonNeeded && (
                      <>
                        <TextArea
                          label={`${differs ? '違いがあっても結び付ける理由' : '結び付ける理由'}（必須。${reasonLimit}字まで）`}
                          fill
                          rows={2}
                          value={reason.text}
                          error={errors.reason ?? null}
                          onChange={(e) => {
                            const text = e.target.value
                            setReason((r) => ({ text, cleared: r.cleared }))
                            setErrors((x) => ({ order: x.order, reviewer: x.reviewer }))
                          }}
                        />
                        {errors.reason !== undefined && (
                          <span role="alert" className="visually-hidden">
                            {errors.reason}
                          </span>
                        )}
                      </>
                    )}
                  </div>
                </Panel>
              )}
            </div>
          )}
        </div>
        {detail !== null && (
          <section aria-label="選んだ患者と操作" className={styles.band}>
            <span className={styles.bandText}>
              {ready === null ? (
                '患者を選んでいません。'
              ) : (
                <span>
                  選んだ患者：患者ID{' '}
                  <strong>
                    <PatientNumber value={ready.patient.patientNumber} />　{ready.patient.name}
                  </strong>
                  （{ready.patient.nameKana}）　{formatBirth(ready.patient.birthDate, ready.patient.age)}　{sexLabels[ready.patient.sex]}
                </span>
              )}
              {/* 押せない理由は1つずつ（13.6）。ボタンの隣に置くと帯が2段になり、低い画面で比べた表と注意が隠れるので、患者の下に出す */}
              {blockedBy !== null && (
                <span id="lab-link-blocked" className={styles.sub}>
                  {blockedBy}
                </span>
              )}
            </span>
            <span className={styles.bandActions}>
              <Button variant="heavy" disabled={blockedBy !== null} aria-describedby={blockedBy !== null ? 'lab-link-blocked' : undefined} onClick={openDialog}>
                内容を確かめて結び付ける
              </Button>
            </span>
          </section>
        )}
        {/* 窓は、本体の区画（中をスクロールさせる main）の外に置く。帯の上まで使うので、区画の端で切られない */}
        {dialog !== null && createPortal(<LinkDialog snapshot={dialog} onLate={onChanged} onDone={(o) => void finish(dialog, o)} />, document.body)}
      </ZeroLook>
      {ask !== null && <ReasonDialog identity={`検査結果の報告${detail !== null ? `（受付番号 ${detail.accessionNo}）` : ''}に結び付いている・結び付いていた患者`} onChoose={ask.answer} onCancel={() => ask.answer(null)} />}
      {askPreview !== null && (
        <ReasonDialog
          identity={identityText(askPreview)}
          onChoose={chooseReason}
          onCancel={() => {
            rechoose()
          }}
        />
      )}
    </section>
  )
}

/** 結び付いている報告で開いたとき（一覧を開いている間に、別の職員が先に結び付けた、など。13.15）。検索は消えているので、ここにフォーカスを置く。 */
function NowLinked({ link, onOpenReport }: { link: ReportLink; onOpenReport: () => void }) {
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    ref.current?.focus()
  }, [])
  return (
    <Panel title="いまの結び付け" variant="card">
      <div ref={ref} tabIndex={-1} className={styles.gap}>
        <Notice kind="info">
          <span className={styles.stack}>
            <span>
              <LinkedSentence link={link} withDate />
            </span>
            <Button onClick={onOpenReport}>報告を開く</Button>
          </span>
        </Notice>
      </div>
    </Panel>
  )
}

/** 報告の1行（どの報告を結び付けようとしているか）。 */
function ReportLine({ detail }: { detail: ReportDetail }) {
  return (
    <p className={styles.reportLine}>
      {detail.sourceName}　受付番号 <span className={`${styles.mono} ${styles.breakAll}`}>{detail.accessionNo}</span>　採取 {formatDate(detail.collectedOn)}　届いた日 {formatDate(detail.reportedOn)}　届いた項目：
      {detail.itemNames.join('、')}
    </p>
  )
}

/**
 * 結果の側と選んだ患者の表。患者を選ぶまでは、ファイルの側だけを出す（前の患者の列・印を残さない）。
 * 選んだ後のファイルの側は、並べの応答（7.4）の値を使う（同じ1つの応答の中の値どうしを並べる）。
 */
function CompareTable({ detail, preview, ref }: { detail: ReportDetail; preview: LinkPreview | null; ref: Ref<HTMLTableElement> }) {
  return (
    <table ref={ref} tabIndex={-1} className={`${styles.table} ${styles.compare}`} aria-label="結果の側と選んだ患者">
      <thead>
        <tr>
          <th scope="col">
            <span className="visually-hidden">欄</span>
          </th>
          <th scope="col">結果の側（ファイル）</th>
          {preview !== null && <th scope="col">選んだ患者（ZERO）</th>}
          {preview !== null && <th scope="col">比べた結果</th>}
        </tr>
      </thead>
      <tbody>
        {preview === null
          ? unsubjected(detail.subject).map((r) => (
              <tr key={r.label}>
                <th scope="row">{r.label}</th>
                <td>{r.file}</td>
              </tr>
            ))
          : compare(preview).map((r) => (
              <tr key={r.label} className={r.mark === 'differs' ? styles.differs : undefined}>
                <th scope="row">{r.label}</th>
                <td>{r.file}</td>
                <td>{r.zero}</td>
                <td>
                  <CompareMark mark={r.mark} />
                </td>
              </tr>
            ))}
      </tbody>
    </table>
  )
}

function CompareMark({ mark }: { mark: CompareRow['mark'] }) {
  switch (mark) {
    case 'differs':
      return <Mark kind="caution">違う</Mark>
    case 'same':
      return <span className={styles.sub}>同じ</span>
    case 'not-written':
      return <span className={styles.sub}>比べていない（ファイルに書かれていない）</span>
    case 'by-eye':
      return <span className={`${styles.sub} ${styles.nowrap}`}>目で比べてください</span>
  }
}

function DifferenceNotice({ preview, choice }: { preview: LinkPreview; choice: PreviewOrder | 'none' | null }) {
  const labels = differingLabels(preview, choice)
  if (labels.length === 0) return null
  return (
    <Notice kind="warning">
      <strong>違う欄があります：{labels.join('、')}。</strong>
      {preview.differences.patientNumber && 'カナや生年月日が同じでも、患者IDが違えば別の人の結果のことがあります。'}
    </Notice>
  )
}

/** 検査の指示の選び。どれも選ばれていない状態で始め、並びはサーバーの順のまま。印はサーバーの値のまま。 */
function OrderChoices({ preview, choice, onChoose }: { preview: LinkPreview; choice: Choice; onChoose: (c: Choice) => void }) {
  return (
    <div className={styles.orders} role="radiogroup" aria-label="検査の指示">
      {preview.orders.map((o) => (
        <label key={o.labOrderId} className={styles.order}>
          <input type="radio" name="lab-link-order" checked={choice !== null && choice !== 'none' && choice.labOrderId === o.labOrderId} onChange={() => onChoose({ labOrderId: o.labOrderId })} />
          <span className={styles.orderWhat}>
            <span>
              <strong>{formatDate(o.serviceDate)} の指示</strong>（{staffText(o.author)}）
            </span>
            <span>{o.testNames.length > 0 ? o.testNames.join('、') : '検査の名前は分かりません'}</span>
            {o.matchesFileOrderRef && <Mark kind="neutral">ファイルの指示の番号と同じ</Mark>}
            {o.orderRefDiffers && <Mark kind="caution">指示の番号が違う</Mark>}
            {o.collectedBeforeOrder && <Mark kind="caution">採取日がこの指示より前</Mark>}
          </span>
        </label>
      ))}
      <label className={styles.order}>
        <input type="radio" name="lab-link-order" checked={choice === 'none'} onChange={() => onChoose('none')} />
        <span className={styles.orderWhat}>
          <strong>指示を選ばずに結び付ける</strong>
          <span className={styles.sub}>確認する医師を選びます</span>
          {preview.orderRefDiffersWithoutOrder && <Mark kind="caution">指示の番号が違う</Mark>}
        </span>
      </label>
    </div>
  )
}

function ReviewerField({ physicians, value, error, onChange, onRetry }: { physicians: readonly StaffRef[] | 'loading' | 'failed' | null; value: string; error?: string; onChange: (id: string) => void; onRetry: () => void }) {
  if (physicians === null || physicians === 'loading') return <p role="status">医師を読み込んでいます…</p>
  if (physicians === 'failed')
    return (
      <Notice kind="error">
        <span className={styles.line}>
          <span>医師を読み込めませんでした。</span>
          <Button onClick={onRetry}>もう一度読み込む</Button>
        </span>
      </Notice>
    )
  return (
    <>
      <SelectField label="確認する医師（必須）" value={value} error={error ?? null} onChange={(e) => onChange(e.target.value)}>
        <option value="">選んでください</option>
        {physicians.map((p) => (
          <option key={p.staffId} value={p.staffId}>
            {staffText(p)}
          </option>
        ))}
      </SelectField>
      {error !== undefined && (
        <span role="alert" className="visually-hidden">
          {error}
        </span>
      )}
    </>
  )
}

type Search = { kind: 'idle' } | { kind: 'searching' } | { kind: 'failed'; text: string } | { kind: 'done'; rows: readonly IdentityRow[]; truncated: boolean; condition: string }

/**
 * 患者を探す（1段目）。結果のカナと生年月日を入れて始めるが、押すまで探さない。患者IDの欄には入れない
 * （誤った番号で別人が1人だけ出て、そのまま選ぶのを避ける）。
 */
function PatientSearch({ detail, hidden, focusNumber, onChoose }: { detail: ReportDetail; hidden: boolean; focusNumber: number; onChoose: (row: IdentityRow) => void }) {
  const failure = useFailureText()
  const alive = useAlive()
  const [number, setNumber] = useState('')
  const [kana, setKana] = useState(detail.subject.nameKana)
  const [birth, setBirth] = useState(detail.subject.birthDate !== '' ? formatDate(detail.subject.birthDate) : '')
  const [errors, setErrors] = useState<{ number?: string; kana?: string; birth?: string; all?: string }>({})
  const [search, setSearch] = useState<Search>({ kind: 'idle' })
  const round = useRef(0)
  const numberRef = useRef<HTMLInputElement>(null)
  const kanaRef = useRef<HTMLInputElement>(null)
  // 開いたらカナの欄に、［患者を選び直す］で患者IDの欄に、フォーカスを置く（13.11）。
  useEffect(() => {
    kanaRef.current?.focus()
  }, [])
  useEffect(() => {
    if (focusNumber > 0) numberRef.current?.focus()
  }, [focusNumber])

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (hidden || search.kind === 'searching') return
    const found: typeof errors = {}
    const query: SearchQuery = {}
    const condition: string[] = []
    if (number.trim() !== '') {
      const n = normalizePatientNumberInput(number)
      if (n === null) found.number = '患者IDは数字で入れてください'
      else {
        query.patientNumber = n
        condition.push(`患者ID ${n}`)
      }
    }
    if (kana.trim() !== '') {
      const k = normalizeKana(kana)
      if (k.invalid !== '') found.kana = 'カナはカタカナかひらがなで入れてください'
      else {
        query.nameKanaPrefix = k.value
        condition.push(`カナ「${k.value}」`)
      }
    }
    const b = parseBirthDate(birth)
    if (b.kind === 'error') found.birth = b.message
    if (b.kind === 'ok') {
      query.birthDate = b.iso
      condition.push(`生年月日 ${formatDate(b.iso)}`)
    }
    if (Object.keys(found).length === 0 && condition.length === 0) found.all = '条件を1つ以上入れてください'
    setErrors(found)
    if (Object.keys(found).length > 0) {
      setSearch({ kind: 'idle' })
      return
    }
    const mine = ++round.current
    const current = () => alive.current && mine === round.current
    setSearch({ kind: 'searching' })
    try {
      const r = await searchPatients(query)
      if (!current()) return
      setSearch(
        r.ok
          ? { kind: 'done', rows: r.value.results, truncated: r.value.truncated, condition: condition.join('、') }
          : { kind: 'failed', text: Object.values(r.problem.errors)[0] ?? '探せませんでした。時間をおいて、もう一度［探す］を押してください。' },
      )
    } catch (error) {
      const text = failure(error, '探せませんでした')
      if (current()) setSearch({ kind: 'failed', text })
    }
  }
  return (
    <Panel title="患者を探す" variant="card">
      <form className={styles.gap} onSubmit={(e) => void submit(e)} noValidate>
        <div className={styles.search}>
          <TextField ref={numberRef} label="患者ID" numeric inputMode="numeric" autoComplete="off" value={number} error={errors.number ?? null} onChange={(e) => setNumber(e.target.value)} />
          <TextField ref={kanaRef} label="カナ（先頭から）" autoComplete="off" value={kana} error={errors.kana ?? null} onChange={(e) => setKana(e.target.value)} />
          <TextField label="生年月日" numeric autoComplete="off" value={birth} error={errors.birth ?? null} onChange={(e) => setBirth(e.target.value)} />
          <Button type="submit">探す</Button>
        </div>
        <span className={styles.sub}>結果のカナと生年月日を入れて始めます。消したり直したりして、広く探せます。</span>
        {errors.all !== undefined && <span role="alert">{errors.all}</span>}
      </form>
      <div className={styles.gap}>
        {search.kind === 'searching' && <p role="status">探しています…</p>}
        {search.kind === 'failed' && <Notice kind="error">{search.text}</Notice>}
        {search.kind === 'done' && search.rows.length === 0 && (
          <Notice kind="info">
            <span className={styles.stack}>
              <span role="status">該当する患者はいません（{search.condition}）。</span>
              <span>当院の患者の結果でなければ、結び付けずに検査会社に問い合わせてください。</span>
            </span>
          </Notice>
        )}
        {search.kind === 'done' && search.rows.length > 0 && (
          <>
            <p role="status">
              {search.rows.length}人見つかりました（{search.condition}）。
            </p>
            {search.truncated && <Notice kind="warning">51件以上あります。先頭の50件だけを出しています。条件を足して絞り込んでください。</Notice>}
            <div className={styles.tableScroll}>
              <table className={styles.table} aria-label="検索の結果">
                <thead>
                  <tr>
                    <th scope="col">患者ID</th>
                    <th scope="col">氏名・カナ</th>
                    <th scope="col">生年月日・性別</th>
                    <th scope="col">
                      <span className="visually-hidden">操作</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {search.rows.map((p) => (
                    <tr key={p.patientId}>
                      <td>
                        <PatientNumber value={p.patientNumber} />
                      </td>
                      <td>
                        <span className={styles.cell}>
                          <span>{p.name}</span>
                          <span className={styles.sub}>{p.nameKana}</span>
                          <RowIdentityMarks row={p} />
                        </span>
                      </td>
                      <td>
                        {formatBirth(p.birthDate, p.age)}　{sexLabels[p.sex]}
                      </td>
                      <td>
                        <Button className={styles.nowrap} aria-label={`この患者を選ぶ：${identityText(p)}`} onClick={() => onChoose(p)}>
                          この患者を選ぶ
                        </Button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </div>
    </Panel>
  )
}
