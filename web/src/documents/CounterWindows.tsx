// 文書の一覧と窓口（DO）の窓：印刷・交付の記録・訂正の開始・取消・ほかの医師の下書きの破棄（docs/specs/documents.md 20.8〜20.10・28節）。
// 窓の中身は、開くときに読み直した1つの文書と患者の応答だけから作る。送った後もいつでも閉じられる（20.13 の6）。
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { RecordPaper } from '../records/RecordPaper'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, formatDateTime, formatTime, Notice, StateLabel, TextArea } from '../ui'
import type { VersionRow } from './api'
import { referenceOf, type DocumentPaperPage } from './counterApi'
import { handoverMissing, type CounterSession, type CounterWindow, type DiscardWindow, type HandoverWindow, type PrintWindow, type SimpleWindow } from './counterSession'
import { CLOSABLE, handedOn, lastHandover, splitStop, visitName } from './counterText'
import { ContentTable } from './DocumentContentView'
import { PatientFrame } from './DocumentWindows'
import styles from './documents.module.css'
import { OTHER_PATIENT, visitText } from './text'

/** 渡す紙の中身（サーバーが割った行のまま）。画面では、紙の余白と高さだけを外す。 */
export const PaperView = ({ pages }: { pages: readonly DocumentPaperPage[] }) => (
  <div className={styles.paper}>
    <RecordPaper pages={pages.map((p) => ({ ...p, referenceText: '', issuedText: '' }))} />
  </div>
)

/** 知らせの文。「渡さないで」と言う所だけを太字にする（20.9）。 */
export const StopText = ({ text }: { text: string }) => splitStop(text).map((t, i) => (i % 2 === 1 ? <b key={i}>{t}</b> : t))

/** gate：窓を閉じて開き直す操作（紙が出なかった）の、開いてよいかの印。窓より長く残る画面が持つ（shell/leaving.ts）。 */
export function CounterWindows({ session, w, gate }: { session: CounterSession; w: CounterWindow; gate: () => () => boolean }) {
  if (w.kind === 'print') return <PrintDialog key={w.n} session={session} w={w} />
  if (w.kind === 'handover') return <HandoverDialog key={w.n} session={session} w={w} gate={gate} />
  if (w.kind === 'correct') return <CorrectDialog key={w.n} session={session} w={w} />
  if (w.kind === 'cancel') return <CancelDialog key={w.n} session={session} w={w} />
  return w.kind === 'discard' ? <DiscardOtherDialog key={w.n} session={session} w={w} /> : null
}

const Target = ({ doc, version }: { doc: PrintWindow['doc']; version: VersionRow }) => (
  <DialogContext>
    <span>
      {visitText(doc.encounter)}
      {doc.encounter.departmentName === null ? '' : `　${doc.encounter.departmentName}`}
    </span>
    <span>
      {doc.title}　第{version.versionNumber}版
    </span>
    <span>
      確定 {version.finalizedByName ?? '（氏名を読めません）'}　{formatDateTime(version.finalizedAt)}
    </span>
  </DialogContext>
)

/** 窓の先頭の知らせ。出たとき・替わったときにフォーカスを移す（押したボタンから見える位置。UI-4-7・UI-5-10）。 */
function Alert({ text, kind = 'warning', children }: { text: string | null; kind?: 'warning' | 'error'; children?: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (text !== null) ref.current?.focus()
  }, [text])
  return text === null ? null : (
    <div ref={ref} tabIndex={-1} className={styles.notice}>
      <Notice kind={kind}>
        <StopText text={text} />
        {children}
      </Notice>
    </div>
  )
}

/** 紙の氏名と今の登録（20.8）。今の氏名と、送る基本情報の版は、同じ患者の応答から取る。 */
function NameChange({ session, w }: { session: CounterSession; w: PrintWindow | HandoverWindow }) {
  if (!w.version.nameChanged) return null
  const paper = w.doc.paper?.[0]?.patientNameLines.join('') ?? '（読めません）'
  return (
    <Notice kind="warning">
      <b>この紙の氏名は前のものです。</b>確定した後に、患者の氏名が変わりました。
      <table className={styles.compare}>
        <thead>
          <tr>
            <th scope="col">紙の氏名</th>
            <th scope="col">今の登録の氏名</th>
          </tr>
        </thead>
        <tbody>
          <tr>
            <td>{paper}</td>
            <td>
              {w.patient.name}（{w.patient.nameKana}）
            </td>
          </tr>
        </tbody>
      </table>
      <label className={styles.check}>
        <input type="checkbox" checked={w.nameChecked} disabled={w.phase !== 'confirm'} onChange={(e) => session.checkName(e.target.checked)} />
        <span>紙の氏名が前のものであることと、渡す相手がこの患者であることを確かめた</span>
      </label>
      新しい氏名の紙が要るときは、医師に訂正を頼んでください。
    </Notice>
  )
}

const Progress = () => <p role="status">{CLOSABLE}</p>

// ---------- 印刷（20.8） ----------

const OTHER_PAPER = '印刷用に届いた内容が、この窓の患者・文書・版と合わなかったため、紙は出ていません。印刷の記録は残っていることがあります。'
const OTHER_PAPER_NEXT = '［閉じる］を押し、患者と文書を確かめてから、もう一度印刷してください。また同じ知らせが出たら、印刷をやめて管理者に知らせてください。'

function PrintDialog({ session, w }: { session: CounterSession; w: PrintWindow }) {
  const back = useRef<HTMLButtonElement>(null)
  usePrintOnce(session, w)
  const { phase } = w
  const title = `${w.doc.title}を印刷する`
  if (phase === 'other')
    return (
      <Dialog title={title} onCancel={session.closeWindow}>
        <PatientFrame patient={w.patient} />
        <Target doc={w.doc} version={w.version} />
        <Alert text={OTHER_PAPER} kind="error">
          <br />
          {OTHER_PAPER_NEXT}
        </Alert>
        <DialogActions cancel={<Button onClick={session.closeWindow}>閉じる</Button>} action={null} />
      </Dialog>
    )
  const cannot = w.version.nameChanged && !w.nameChecked && phase === 'confirm'
  const over = phase === 'stopped' || phase === 'after' || phase === 'after-failed'
  return (
    <Dialog title={title} onCancel={session.closeWindow} initialFocus={back} wide>
      <PatientFrame patient={w.patient} />
      <Target doc={w.doc} version={w.version} />
      <Alert text={w.alert} />
      {!over && (
        <>
          <p className={styles.flat}>次の文書を印刷します（A4 で{w.paper.length}枚）。印刷は記録に残ります。渡したことは、印刷の後に別に記録します。</p>
          <NameChange session={session} w={w} />
          <DialogBody label="印刷する内容">
            <PaperView pages={w.paper} />
          </DialogBody>
        </>
      )}
      {cannot && <DialogCannot>印刷できない理由：氏名の確かめが済んでいません</DialogCannot>}
      {phase === 'after' && <p role="status">渡してよいかを確かめています…</p>}
      {(phase === 'sending' || phase === 'retry') && <Progress />}
      <DialogActions
        cancel={
          <Button ref={back} onClick={session.closeWindow}>
            {phase === 'confirm' ? 'やめる' : '閉じる'}
          </Button>
        }
        action={
          phase === 'stopped' || phase === 'after' ? null : phase === 'after-failed' ? (
            <Button onClick={() => void session.printed()}>もう一度試す</Button>
          ) : phase === 'retry' ? (
            <Button variant="heavy" onClick={() => void session.print()}>
              もう一度試す
            </Button>
          ) : (
            <Button variant="heavy" busy={phase !== 'confirm'} busyText={phase === 'printing' ? '印刷の画面を開いています…' : '印刷を記録しています…'} disabled={cannot} onClick={() => void session.print()}>
              印刷する
            </Button>
          )
        }
      />
      <PrintSheet w={w} />
    </Dialog>
  )
}

/** 応答の紙を置いた描画の後で、印刷の画面を1回だけ開く。閉じたら（afterprint）紙の中身を捨て、交付の記録へ進む。 */
function usePrintOnce(session: CounterSession, w: PrintWindow): void {
  const done = useRef<string | null>(null)
  const printId = w.phase === 'printing' ? (w.issued?.printId ?? null) : null
  useEffect(() => {
    if (printId === null) return
    const after = () => void session.printed()
    window.addEventListener('afterprint', after)
    if (done.current !== printId) {
      done.current = printId
      // 印刷用の要素は、同時に1種類だけが中身を持つ（20.8）
      for (const id of ['slip-print', 'record-print']) document.getElementById(id)?.replaceChildren()
      window.print()
    }
    return () => window.removeEventListener('afterprint', after)
  }, [printId, session])
}

/** 印刷用の紙。処方箋・記録の写しの印刷用の要素は、窓が1つしか開かないので空になっている（index.html。20.8）。 */
function PrintSheet({ w }: { w: PrintWindow }) {
  const root = document.getElementById('document-print')
  if (w.phase !== 'printing' || w.issued === null || root === null) return null
  return createPortal(<RecordPaper pages={w.issued.pages.map((p) => ({ ...p, referenceText: p.referenceText ?? '', issuedText: p.issuedText ?? '' }))} />, root)
}

// ---------- 交付の記録（20.9） ----------

function HandoverDialog({ session, w, gate }: { session: CounterSession; w: HandoverWindow; gate: () => () => boolean }) {
  const missing = handoverMissing(w)
  const { phase } = w
  const title = `${w.doc.title}の交付を記録する`
  const n = w.version.versionNumber
  const last = w.lastPrinted
  if (phase === 'stopped')
    return (
      <Dialog title={title} onCancel={session.closeWindow}>
        <PatientFrame patient={w.patient} />
        <Target doc={w.doc} version={w.version} />
        <Alert text={w.alert} />
        <DialogActions cancel={<Button onClick={session.closeWindow}>閉じる</Button>} action={null} />
      </Dialog>
    )
  const editing = phase === 'confirm'
  const handed = lastHandover(w.version)
  return (
    <Dialog title={title} onCancel={session.closeWindow} focusTitle>
      <PatientFrame patient={w.patient} />
      <Target doc={w.doc} version={w.version} />
      <Alert text={w.alert} />
      <DialogBody label="交付の記録">
        <div className={styles.dialogBody}>
          {handed !== null && (
            <Notice kind="warning">
              第{n}版は、{formatDateTime(handed.handedAt)} に {handed.handedByName ?? '（氏名を読めません）'} が渡したと記録しています{handed.methodLabel === null ? '' : `（${handed.methodLabel}）`}。もう一度記録すると、交付の記録が1件増えます。
            </Notice>
          )}
          {w.issued !== null && (
            <p>
              第{n}版を印刷の画面に送りました（{formatTime(w.issued.printedAt)}。文書の番号 {referenceOf(w.doc.documentId, w.issued.printNumber)}。A4 で{w.issued.pages.length}枚）。紙の氏名と文書の番号を確かめてください。
            </p>
          )}
          <p>
            <b>紙を渡す前に記録してください。記録した後は直せません。</b>
          </p>
          <NameChange session={session} w={w} />
          {last !== null && (
            <p>
              最後に刷った版：第{last.version.versionNumber}版（{formatDateTime(last.print.printedAt)}　{last.print.printedByName ?? '（氏名を読めません）'}　文書の番号 {referenceOf(w.doc.documentId, last.print.printNumber)}）
            </p>
          )}
          {w.notPrinted !== null && (
            <Notice kind="warning">
              {w.notPrinted.lastVersion === null ? `第${n}版はまだ刷っていません。` : `第${n}版はまだ刷っていません。最後に刷ったのは第${w.notPrinted.lastVersion}版です。`}
              <label className={styles.check}>
                <input type="checkbox" checked={w.notPrintedChecked} disabled={!editing} onChange={(e) => session.pick({ notPrintedChecked: e.target.checked })} />
                <span>手元の紙に「第{n}版」と刷られていることを確かめた</span>
              </label>
            </Notice>
          )}
          <VisitChoice session={session} w={w} editing={editing} />
          <MethodChoice session={session} w={w} editing={editing} />
        </div>
      </DialogBody>
      {editing && missing.length > 0 && <DialogCannot>記録できない理由：{missing.join('、')}が済んでいません</DialogCannot>}
      {!editing && <Progress />}
      {editing && w.issued !== null && (
        <div className={styles.line}>
          <Button variant="quiet" onClick={() => void session.printAgain(gate())}>
            紙が出なかった（もう一度印刷する）
          </Button>
        </div>
      )}
      <DialogActions
        cancel={<Button onClick={session.closeWindow}>{editing ? 'まだ渡さない（閉じる）' : '閉じる'}</Button>}
        action={
          phase === 'retry' ? (
            <Button variant="heavy" onClick={() => void session.handOver()}>
              {w.unsure ? '記録されたか確かめる' : 'もう一度試す'}
            </Button>
          ) : (
            <Button variant="heavy" busy={phase === 'sending'} busyText={w.unsure ? '確かめています…' : '記録しています…'} disabled={missing.length > 0} onClick={() => void session.handOver()}>
              交付を記録する
            </Button>
          )
        }
      />
    </Dialog>
  )
}

function VisitChoice({ session, w, editing }: { session: CounterSession; w: HandoverWindow; editing: boolean }) {
  if (w.visits.length === 0) return <p>本日の受付がないため、受付なしで記録します。</p>
  if (!w.choosesVisit) return <p>本日 {formatTime(w.visits[0]!.acceptedAt)} の受付で渡します{w.visits[0]!.departmentName === null ? '' : `（${w.visits[0]!.departmentName}）`}。</p>
  return (
    <fieldset className={styles.choices} disabled={!editing}>
      <legend>渡す受付（必須）</legend>
      {w.visits.map((v) => (
        <label key={v.encounterId} className={styles.check}>
          <input type="radio" name="document-handover-visit" checked={w.visitId === v.encounterId} onChange={() => session.pick({ visitId: v.encounterId })} />
          <span>本日 {visitName(v)}</span>
        </label>
      ))}
    </fieldset>
  )
}

function MethodChoice({ session, w, editing }: { session: CounterSession; w: HandoverWindow; editing: boolean }) {
  const { methods } = w
  if (methods.kind === 'failed')
    return (
      <Notice kind="error">
        渡し方を読み込めませんでした。記録するまで、紙を渡さないでください。{' '}
        <Button
          onClick={(e) => {
            e.currentTarget.closest('[role="dialog"]')?.querySelector<HTMLElement>('h2')?.focus() // 押すと消えるので、先に窓の題へ移す（UI-7-6）
            void session.loadMethods(w.n)
          }}
        >
          読み直す
        </Button>
      </Notice>
    )
  if (methods.kind !== 'ready') return <p role="status">渡し方を読み込んでいます…</p>
  if (methods.value.length === 0) return <Notice kind="warning">使っている渡し方がありません。管理者に頼んでください。記録するまで、紙を渡さないでください。</Notice>
  return (
    <fieldset className={styles.choices} disabled={!editing}>
      <legend>渡し方（必須）</legend>
      {methods.value.map((m) => (
        <label key={m.methodId} className={styles.check}>
          <input type="radio" name="document-handover-method" checked={w.methodId === m.methodId} onChange={() => session.pick({ methodId: m.methodId })} />
          <span>{m.label}</span>
        </label>
      ))}
    </fieldset>
  )
}

// ---------- 訂正の開始・取消・破棄（20.10） ----------

function CorrectDialog({ session, w }: { session: CounterSession; w: SimpleWindow }) {
  const back = useRef<HTMLButtonElement>(null)
  const n = w.version.versionNumber
  return (
    <Dialog title={`${w.doc.title}の訂正を始める`} onCancel={session.closeWindow} initialFocus={back}>
      <PatientFrame patient={w.patient} />
      <Target doc={w.doc} version={w.version} />
      <Alert text={w.alert} />
      <p className={styles.flat}>訂正を始めると、確定するか破棄するまで、今の版（第{n}版）を印刷・交付できません。訂正の理由は、次の画面で入れます。</p>
      {w.phase !== 'confirm' && <Progress />}
      <DialogActions
        cancel={
          <Button ref={back} onClick={session.closeWindow}>
            {w.phase === 'confirm' ? 'やめる' : '閉じる'}
          </Button>
        }
        action={
          <Button variant="heavy" busy={w.phase === 'sending'} busyText="訂正を始めています…" onClick={() => void session.correct()}>
            {w.phase === 'retry' ? 'もう一度、訂正を始める' : '訂正を始める'}
          </Button>
        }
      />
    </Dialog>
  )
}

/** 理由の欄（1〜200字）。足りない・長いときは、実行のボタンの隣に理由を出して押せなくする。 */
function useReason(what: string) {
  const [value, setValue] = useState('')
  const text = value.trim()
  const over = text.length > 200
  const missing = text === '' ? `${what}が空です` : over ? `${what}が200文字を超えています（今 ${text.length}文字）` : null
  const field = (label: string, readOnly: boolean, ref: React.Ref<HTMLTextAreaElement>) => (
    <TextArea label={label} labelNote={OTHER_PATIENT} rows={2} value={value} readOnly={readOnly} error={over ? `200文字までで入れてください（今 ${text.length}文字）` : null} fill ref={ref} onChange={(e) => setValue(e.target.value)} />
  )
  return { text, missing, field }
}

function CancelDialog({ session, w }: { session: CounterSession; w: SimpleWindow }) {
  const ref = useRef<HTMLTextAreaElement>(null)
  const reason = useReason('取消の理由')
  const handed = handedOn(w.versions)
  const others = w.versions.some((v) => v.sources.some((s) => s.state === 'unlinked'))
  const editing = w.phase === 'confirm'
  return (
    <Dialog title={`${w.doc.title}を取消にする`} onCancel={session.closeWindow} initialFocus={ref}>
      <PatientFrame patient={w.patient} />
      <Target doc={w.doc} version={w.version} />
      <Alert text={w.alert} />
      {/* 渡した事実の知らせは、内容の区画の先頭に置く。外に並べると、応答の知らせと重なったときに低い画面でボタンが切れる（20.10・28節の11） */}
      <DialogBody label="取消にする内容">
        <div className={styles.dialogBody}>
          {handed !== null && (
            <Notice kind="warning">
              この文書は {handed} に渡しています。取消にしても、渡した紙は戻りません。
              {others && <b>別の患者の値が載っていました。渡した相手への連絡が要るかを決めてください。</b>}
            </Notice>
          )}
          {!w.older && <Notice kind="warning">前の版を渡したかを確かめられません（文書の一覧を読み込めませんでした）。渡していれば、取消にしても、渡した紙は戻りません。</Notice>}
          <p>次の文書を取消にします。取消にした後は、印刷も交付もできません。</p>
          {w.doc.content !== null && <ContentTable content={w.doc.content} />}
        </div>
      </DialogBody>
      {reason.field('取消の理由（必須。200文字まで）', !editing, ref)}
      {editing && reason.missing !== null && <DialogCannot>取消にできない理由：{reason.missing}</DialogCannot>}
      {!editing && <Progress />}
      <DialogActions
        cancel={<Button onClick={session.closeWindow}>{editing ? 'やめる' : '閉じる'}</Button>}
        action={
          <Button variant="heavy" busy={w.phase === 'sending'} busyText="取消にしています…" disabled={reason.missing !== null} onClick={() => void session.cancel(reason.text)}>
            {w.phase === 'retry' ? 'もう一度、取消にする' : '取消にする'}
          </Button>
        }
      />
    </Dialog>
  )
}

function DiscardOtherDialog({ session, w }: { session: CounterSession; w: DiscardWindow }) {
  const ref = useRef<HTMLTextAreaElement>(null)
  const reason = useReason('破棄の理由')
  const editing = w.phase === 'confirm'
  return (
    <Dialog title={`${w.row.title}の下書きを破棄する`} onCancel={session.closeWindow} initialFocus={ref}>
      <PatientFrame patient={w.patient} />
      <DialogContext>
        <span>{visitText(w.row.encounter)}</span>
        <span>
          {w.row.title}　第{w.draft.versionNumber}版の下書き <StateLabel kind="draft" />
        </span>
      </DialogContext>
      <Alert text={w.alert} />
      <p className={styles.flat}>
        ほかの医師の下書きなので、中身は表示できません。書き手：{w.draft.authorName ?? '（氏名を読めません）'}　最後の保存：{formatDateTime(w.draft.lastSavedAt)}
      </p>
      <p className={styles.flat}>破棄した後は、書いた医師も画面から開けません。破棄したこと・理由は記録に残ります。</p>
      {reason.field('破棄の理由（必須。200文字まで）', !editing, ref)}
      {editing && reason.missing !== null && <DialogCannot>破棄できない理由：{reason.missing}</DialogCannot>}
      {!editing && <Progress />}
      <DialogActions
        cancel={<Button onClick={session.closeWindow}>{editing ? 'やめる' : '閉じる'}</Button>}
        action={
          <Button variant="heavy" busy={w.phase === 'sending'} busyText="破棄しています…" disabled={reason.missing !== null} onClick={() => void session.discard(reason.text)}>
            {w.phase === 'retry' ? 'もう一度、下書きを破棄する' : '下書きを破棄する'}
          </Button>
        }
      />
    </Dialog>
  )
}
