// 文書の写しの窓（docs/specs/documents.md 20.8・20.10・30節）。出ていく紙の全体と、確定の後に変わった所を見せ、目的を選んでから刷る。
// 紙の中身はサーバーが組み立てた copyPaper だけを出す（画面で似せて作らない）。患者・版・知らせと、2つのボタンは、スクロールしない所に置く。
import { useEffect, useLayoutEffect, useRef, type ReactNode } from 'react'
import { printPurposes, purposeText } from '../records/recordPrintApi'
import { usePressGuard } from '../records/pressGuard'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, formatDateTime, Notice, StateLabel } from '../ui'
import type { DocumentContent, DocumentField, DocumentNotice, FieldSource } from './api'
import { fieldSources, type Acknowledgement, type CopyVersion } from './counterApi'
import { paperState } from './copyPaper'
import { copyBlock, copyMissing, type CopyAlert, type CopySession, type CopyWindow } from './copySession'
import * as C from './counterText'
import { SourceMarks } from './DocumentContentView'
import { PatientFrame } from './DocumentWindows'
import styles from './documents.module.css'
import { usePrintOnce } from './printOnce'
import { contentText, copiedMarks, isListKind, listItemText, originOf, originText, sourceAmount, sourceDate, sourceMarks, visitText, type SourceMark } from './text'
import { Alert, PaperView, PrintSheet } from './WindowParts'

const OTHER_COPY = '印刷用に届いた内容が、この窓の患者・文書・版と合わなかったため、紙は出ていません。印刷の記録は残っていることがあります。'
const OTHER_COPY_NEXT = '［閉じる］を押し、患者・文書・版を確かめてから、もう一度写しを印刷してください。また同じ知らせが出たら、印刷をやめて管理者に知らせてください。'
const BLOCKED = { unreadable: '差し込んだ値の元を読めません', unreviewed: '医師がまだ確認していない検査結果があります' }

type Props = { readonly session: CopySession; readonly w: CopyWindow; readonly onOpenResult: (reportId: string | null) => void }

export function CopyDialog({ session, w, onOpenResult }: Props) {
  const back = useRef<HTMLButtonElement>(null)
  const progress = useRef<HTMLParagraphElement>(null)
  const guard = usePressGuard()
  const { phase, seen, turn } = w
  usePrintOnce(w, session.copyPrinted)
  // 断られた後・読み直した後は、押したのと同じ場所のボタンがまた押せるようになる：続けての押しを受けない（UI-5-6）
  useLayoutEffect(() => {
    if (turn > 0) guard.arm()
  }, [turn, guard])
  // 送っている間は、押したボタンが押せなくなる：進み具合の文へ移す（UI-7-6）
  useEffect(() => {
    if (phase === 'sending') progress.current?.focus()
  }, [phase])
  const title = `${w.doc.title}の写しを印刷する`
  const target = (
    <>
      <PatientFrame patient={w.patient} />
      <DialogContext>
        <span>
          {visitText(w.doc.encounter)}
          {w.doc.encounter.departmentName === null ? '' : `　${w.doc.encounter.departmentName}`}
        </span>
        <span>
          {w.doc.title}　<strong>第{w.versionNumber}版</strong>
        </span>
        {seen !== null && <VersionState text={paperState(seen.paper)} />}
        {seen !== null && (
          <span>
            確定 {seen.version.finalizedByName ?? '（氏名を読めません）'}　{formatDateTime(seen.version.finalizedAt)}
          </span>
        )}
      </DialogContext>
    </>
  )
  if (phase === 'other')
    return (
      <Dialog title={title} onCancel={session.closeWindow}>
        {target}
        <Alert text={OTHER_COPY} kind="error">
          <br />
          {OTHER_COPY_NEXT}
        </Alert>
        <DialogActions cancel={<Button onClick={session.closeWindow}>閉じる</Button>} action={null} />
      </Dialog>
    )
  const block = seen === null ? null : copyBlock(seen)
  const reasons = block === null ? copyMissing(w) : [BLOCKED[block]]
  return (
    <Dialog title={title} onCancel={session.closeWindow} initialFocus={back} wide>
      {target}
      {(w.alert !== null || block !== null || phase === 'unread') && (
        <div className={styles.copyAlerts}>
          {w.alert !== null && <AlertText alert={w.alert} />}
          {phase === 'unread' && (
            <Alert text={C.COPY_UNREAD} kind="error">
              {' '}
              <Button
                onClick={(e) => {
                  e.currentTarget.closest('[role="dialog"]')?.querySelector<HTMLElement>('h2')?.focus() // 押すと消えるので、先に窓の題へ移す（UI-7-6）
                  session.rereadCopy()
                }}
              >
                読み直す
              </Button>
            </Alert>
          )}
          {block === 'unreadable' && <Alert text={C.COPY_SOURCE_UNREAD} />}
          {block === 'unreviewed' && <Unreviewed session={session} w={w} content={seen!.content} onOpenResult={onOpenResult} />}
        </div>
      )}
      <DialogBody label="写しの内容">
        <div className={styles.dialogBody}>
          <p>{C.COPY_ABOUT}</p>
          <fieldset className={styles.purposes} disabled={phase !== 'confirm'}>
            <legend>印刷の目的（必須）</legend>
            {printPurposes.map((p) => (
              <label key={p}>
                <input type="radio" name="document-copy-purpose" checked={w.purpose === p} onChange={() => session.pickPurpose(p)} />
                {purposeText(p)}
              </label>
            ))}
          </fieldset>
          {phase === 'reading' && <p role="status">版を読み込んでいます…</p>}
          {seen !== null && (
            <>
              <ChangedFields session={session} w={w} seen={seen} />
              <h3 className={styles.copyTitle}>刷る内容（全 {seen.paper.pages.length}枚）</h3>
              <PaperView pages={seen.paper.pages} />
              <p>印刷の画面で、用紙「A4」、余白「なし」、倍率「100%」、「ヘッダーとフッター」を外す、になっているかを確かめてください。</p>
            </>
          )}
        </div>
      </DialogBody>
      {phase === 'confirm' && reasons.length > 0 && <DialogCannot>印刷できない理由：{reasons.join('、')}</DialogCannot>}
      {(phase === 'sending' || phase === 'retry') && (
        <p role="status" tabIndex={-1} ref={progress} className={styles.flat}>
          {C.CLOSABLE}
        </p>
      )}
      <DialogActions
        cancel={
          <Button ref={back} onClick={session.closeWindow}>
            {phase === 'confirm' ? 'やめる' : '閉じる'}
          </Button>
        }
        action={
          <Button
            variant="heavy"
            busy={phase === 'sending' || phase === 'printing' || phase === 'reading'}
            busyText={phase === 'printing' ? '印刷の画面を開いています…' : phase === 'reading' ? '読み直しています…' : '印刷を記録しています…'}
            disabled={phase === 'unread' || (phase === 'confirm' && reasons.length > 0)}
            onClick={(e) => {
              if (guard.takes(e.detail)) void session.printCopy()
            }}
          >
            {phase === 'retry' ? 'もう一度試す' : '写しを印刷する'}
          </Button>
        }
      />
      <PrintSheet w={w} />
    </Dialog>
  )
}

const VersionState = ({ text }: { text: string }) => <StateLabel kind={text.startsWith('取消') ? 'voided' : text.startsWith('訂正済み') ? 'superseded' : 'plain'}>{text}</StateLabel>

const AlertText = ({ alert }: { alert: CopyAlert }) => (
  <Alert text={alert.text}>
    {alert.strong !== undefined && <b>{alert.strong}</b>}
    {alert.after}
  </Alert>
)

/** 結び付け直した後、医師がまだ確認していない検査結果（確認するまで刷れない。26.5）。 */
function Unreviewed({ session, w, content, onOpenResult }: Props & { readonly content: DocumentContent }) {
  const waiting = content.fields.flatMap((f) => fieldSources(f).filter((s) => s.linkReviewMissing).map((s) => ({ f, s })))
  return (
    <Alert text="写しを印刷できない理由：次の検査結果を、医師がまだ確認していません。確認した後に、もう一度この窓を開いてください。">
      {waiting.map(({ f, s }) => {
        const name = nameOf(f, s)
        return (
          <div key={`${f.fieldKey}:${s.sourceId}`} className={styles.line}>
            <span>
              {name}　{sourceAmount(s)}　{sourceDate(s)}
            </span>
            <span className={styles.mark}>結び付け直した後、未確認</span>
            <Button
              aria-label={`閉じて結果を開く（${name}）`}
              disabled={w.phase !== 'confirm'}
              onClick={() => {
                session.closeWindow()
                onOpenResult(s.reportId)
              }}
            >
              閉じて結果を開く
            </Button>
          </div>
        )
      })}
      <div>確認すると、この結果は、確認する医師の「未確認の結果」から消えます。</div>
    </Alert>
  )
}

const nameOf = (f: DocumentField, s: FieldSource): string => (isListKind(f.kind) ? (s.itemName ?? s.text ?? f.label) : f.label)

/** 確定の後に変わった欄と、登録の変化。紙の「※」が何を指すかを、値と日付つきで先に見せる。別の患者の値には、1件ずつの確かめを付ける。 */
function ChangedFields({ session, w, seen }: { session: CopySession; w: CopyWindow; seen: CopyVersion }) {
  const registration = seen.paper.pages[0]!.registrationChangeText
  const rows = seen.content.fields.flatMap((f) => rowsOf(session, w, seen, f))
  if (registration === null && rows.length === 0) return null
  return (
    <section aria-label="確定の後に変わったこと" className={styles.dialogBody}>
      <h3 className={styles.copyTitle}>確定の後に変わったこと</h3>
      {registration !== null && <Notice kind="warning">{registration.replaceAll('※', '')}</Notice>}
      {rows}
    </section>
  )
}

function rowsOf(session: CopySession, w: CopyWindow, seen: CopyVersion, f: DocumentField): ReactNode[] {
  const isList = isListKind(f.kind)
  const rows: ReactNode[] = []
  const row = (key: string, head: string, marks: readonly SourceMark[], rest: ReactNode) =>
    rows.push(
      <div key={key} className={styles.copyChange}>
        <div className={styles.contentText}>{head}</div>
        <SourceMarks marks={marks} />
        {rest}
      </div>,
    )
  const head = `${f.label}　${contentText(seen.content, f)}${f.source === null ? '' : `　${originText(originOf(f), f.source)}`}`
  for (const s of fieldSources(f)) {
    const name = nameOf(f, s)
    const marks = sourceMarks(name, s)
    if (marks.length === 0) continue
    row(
      `${f.fieldKey}:${s.sourceId}`, isList ? `${f.label}：${listItemText(s)}` : head, marks,
      s.state === 'unlinked' && s.sourceRowId !== null && (
        <label className={styles.check}>
          <input type="checkbox" checked={w.checks.has(s.sourceRowId)} disabled={w.phase !== 'confirm'} onChange={(e) => session.checkSource(s.sourceRowId!, e.target.checked)} />
          <span>
            {name}　{sourceAmount(s)}：<b>別の患者の値が載ることを確かめ、写しが要ると判断した</b>
          </span>
        </label>
      ),
    )
  }
  const copied = f.copied === null ? [] : copiedMarks(f.copied)
  const facts = noticeFacts(seen, f)
  if (copied.length > 0 || facts.length > 0) row(`${f.fieldKey}:copied`, isList ? f.label : head, copied, facts)
  return rows
}

/** 直接の写し元の印（copiedMarks）と同じ知らせ：種類も相手の文書も同じ。さらに元の知らせは、直接の元も変わっていても別に出す（2つ前の計画に別の患者の内容があることがある。6.7。HZ-588・HZ-589）。 */
const isDirect = ({ copied }: DocumentField, n: DocumentNotice): boolean =>
  copied !== null && copied.from !== null && copied.from.id !== null && n.kind === `copied_${copied.state}` && n.document?.id === copied.from.id

/** 欄の印に出ていない知らせ（写した元のさらに元の変化など）と、確かめ終えた記録。紙に「※」が載るかは、ここでは言わない（履歴からは決まらない）。 */
function noticeFacts(seen: CopyVersion, f: DocumentField): ReactNode[] {
  const isLab = (n: DocumentNotice) => n.kind === 'lab_blocked_correction'
  const blocked = fieldSources(f).some((s) => s.blockedCorrection)
  const own = (n: DocumentNotice) => n.fieldKey === f.fieldKey
  const open = seen.version.notices.filter((n) => own(n) && !(isLab(n) ? blocked : isDirect(f, n)))
  const done = seen.acknowledgements.filter((a) => own(a) && (!isLab(a) || blocked)) // 訂正が取り込まれて印が消えた確かめは出さない
  const line = (n: DocumentNotice, ack: Acknowledgement | null) => (
    <div key={`${n.kind}:${n.observedId}:${ack === null ? 'open' : 'done'}`}>
      {C.handoutNoticeText(n).fact}
      {ack !== null && (
        <b>
          確かめ済み（{formatDateTime(ack.acknowledgedAt)} {ack.acknowledgedByName ?? '（氏名を読めません）'}）
        </b>
      )}
    </div>
  )
  return [...open.map((n) => line(n, null)), ...done.map((a) => line(a, a))]
}
