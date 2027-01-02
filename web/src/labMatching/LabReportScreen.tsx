// 検査結果の報告（LM3。docs/specs/lab-results-import.md 13.8・13.9。見本 design/mocks/li-report.html）。
// 左「ファイルに書かれたこと」（ZERO の患者の情報ではない）と、右「いまの結び付け」（ZERO の患者の情報）を分けて出す。
// - 結び付いていない報告では、どの職種にも「どの患者にも結び付いていません」を先に出し、「［検査結果］に出ます」と書かない（HZ-524・LI-V14）。
// - 値を出すかは、職種から推し量らず、応答の valuesWithheld で決める（api.ts の values が null）。
// 枠は、報告を開くたびにこの画面を作り直す（key）。前の報告の中身・遅れた応答は残らない。
import { useCallback, useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { ComparisonLabel } from '../labResults/LabReport'
import { referenceText } from '../labResults/labText'
import { formatBirth, sexLabels } from '../patients/format'
import { ReasonDialog } from '../patients/ReasonDialog'
import { Button, formatDate, formatDateTime, Mark, Notice, Panel, PatientNumber, StateLabel, ZeroLook } from '../ui'
import { PreviousUnlinks } from '../labResults/SameSpecimenNotices'
import { liveLink, remainingAfterUnlinks, type LinkedPatient, type ReportDetail, type ReportLink } from './api'
import styles from './labMatching.module.css'
import { AlreadyUnlinked, CurrentState, IdentityChanged, NoticeArea, RemainsAtPatient, type Target } from './parts'
import { useAlive, useArrivalFocus, useReportReader, type FreshRead } from './reader'
import { byOrderNumber, differingFieldsText, fileSexText, identityChanged, methodText, notWritten, staffText } from './text'
import { UnlinkDialog, type UnlinkOutcome, type UnlinkSnapshot } from './UnlinkDialog'

type Props = {
  reportId: string
  /** 結び付け・取消ができる職員（lab_result.import）。 */
  canMatch: boolean
  onBack: () => void
  /** LM2 を開く。 */
  onLink: (reportId: string) => void
  /** 別の報告をこの画面（LM3）で開く（取り消した後に残っている報告。枠が画面を作り直す）。 */
  onOpenReport: (reportId: string) => void
  /** いまの結び付けの患者を開く（医師・看護師）。ふつうの患者を開く口を通す。 */
  onOpenPatient: ((patient: LinkedPatient) => void) | null
  /** 結び付けが変わった・変わったかもしれない（左の列の件数を読み直す）。 */
  onChanged: () => void
}

type UnlinkTarget = Extract<Target, { after: 'unlink' }>

type Message =
  /** 取り消されたかを、報告を読み直して確かめている間。 */
  | { readonly kind: 'checking' }
  | { readonly kind: 'plain'; readonly level: 'done' | 'warning' | 'error'; readonly text: string }
  /** 取り消したことは分かったが、残る報告を確かめる読み直しに失敗している（読めるまで消さない）。who は「…との結び付けを取り消しました。」。 */
  | { readonly kind: 'undone-unchecked'; readonly who: string; readonly target: UnlinkTarget }
  | { readonly kind: 'already'; readonly link: ReportLink; readonly live: ReportLink | null }
  | { readonly kind: 'current'; readonly lead: string | null; readonly target: Target; readonly read: FreshRead }

type Report = { readonly kind: 'loading' } | { readonly kind: 'ready'; readonly detail: ReportDetail } | { readonly kind: 'failed'; readonly text: string }

function failedText(r: Exclude<FreshRead, { kind: 'ok' }>): string {
  if (r.kind === 'declined') return '開く理由を選んでいないので、検査結果の報告を読み込んでいません。'
  if (r.why === 'not-found') return 'この報告を開けません。検査結果の報告を読み込めませんでした。一覧に戻ってください。'
  if (r.why === 'forbidden') return 'この報告を見る権限がありません。必要なら管理者に頼んでください。'
  return '検査結果の報告を読み込めませんでした（結び付いていないのではありません）。'
}

const remainingUnknownText = '取り消しましたが、同じ検体かもしれない別の報告が残っているかを、確かめられませんでした。'

/** 取り消したと分かっているときの知らせ。読み直せていなければ、残る報告を確かめられていないこととして持つ。 */
function undoneMessage(who: string, target: UnlinkTarget, read: FreshRead): Message {
  if (read.kind !== 'ok') return { kind: 'undone-unchecked', who, target }
  const recorded = read.detail.links.find((l) => l.linkNo === target.linkNo) ?? null
  // 取り消した後に別の患者に結び付け直されていれば、「照合できなかった結果」にはない。今の患者を出す（PR #1091 コード R5）。
  if (recorded === null || recorded.unlink === null || liveLink(read.detail) !== null) return { kind: 'current', lead: null, target, read }
  const more = remainingAfterUnlinks(read.detail).length > 0 ? '同じ検体かもしれない別の報告が残っています。下の注意を読んでください。' : ''
  return { kind: 'plain', level: 'done', text: `${who}この結果は「照合できなかった結果」にあります。${more}` }
}

export function LabReportScreen({ reportId, canMatch, onBack, onLink, onOpenReport, onOpenPatient, onChanged }: Props) {
  const alive = useAlive()
  const { read, ask } = useReportReader(reportId)
  const [report, setReport] = useState<Report>({ kind: 'loading' })
  const [message, setMessage] = useState<Message | null>(null)
  const [reloading, setReloading] = useState(false)
  const [dialog, setDialog] = useState<UnlinkSnapshot | null>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  useArrivalFocus(headingRef)

  /** 読んで当てる。読めなければ前の中身を消す（取り消した後に、前の結び付けを今のものとして残さない）。 */
  const load = useCallback(async (): Promise<FreshRead | null> => {
    const r = await read()
    if (r.kind === 'stale') return null
    setReport(r.kind === 'ok' ? { kind: 'ready', detail: r.detail } : { kind: 'failed', text: failedText(r) })
    return r
  }, [read])
  useEffect(() => {
    void (async () => {
      await load()
    })()
  }, [load])

  // 知らせが出たら、そこへフォーカスを移す（押したボタンは消えている。UI-6-9・7-6）。窓が閉じて元へ戻した後（effect）に移す。
  useEffect(() => {
    if (message !== null && dialog === null) messageRef.current?.focus()
  }, [message, dialog])

  const finish = async ({ link }: UnlinkSnapshot, outcome: UnlinkOutcome) => {
    setDialog(null)
    if (outcome.kind === 'cancelled') return
    onChanged()
    const target: UnlinkTarget = { after: 'unlink', linkNo: link.linkNo, patient: link.patient }
    if (outcome.kind === 'not-found') {
      setMessage({ kind: 'plain', level: 'error', text: 'この患者か結果を開けません。一覧に戻ってください。' })
      return
    }
    setMessage({ kind: 'checking' })
    const r = await load()
    if (r === null) return
    const now = r.kind === 'ok' ? r.detail : null
    const live = now === null ? null : liveLink(now)
    const recorded = now?.links.find((l) => l.linkNo === link.linkNo) ?? null
    const who = `${link.patient.name}（患者ID ${link.patient.patientNumber.padStart(7, '0')}）との結び付けを取り消しました。`
    switch (outcome.kind) {
      case 'done':
        setMessage(undoneMessage(who, target, r))
        return
      case 'already-unlinked':
        if (recorded === null) setMessage({ kind: 'current', lead: 'この結び付けは、先に取り消されています。いまの操作では記録していません。', target, read: r })
        else setMessage({ kind: 'already', link: recorded, live })
        return
      case 'link-conflict':
        setMessage({ kind: 'current', lead: 'この結果の結び付けが、先に変わりました。いまの操作では記録していません。', target, read: r })
        return
      case 'request-id-reused':
        setMessage({ kind: 'current', lead: '前に送った操作が、先に記録されています。いまの内容では記録していません。', target, read: r })
        return
      case 'resend-refused':
        setMessage({ kind: 'current', lead: `最初に送った操作が記録されたか、確かめられませんでした。${outcome.why === 'forbidden' ? '（いまは、この操作の権限がありません。）' : ''}`, target, read: r })
        return
      case 'left-unknown':
        setMessage({ kind: 'current', lead: null, target, read: r })
        return
      case 'context-mismatch':
        setMessage({ kind: 'plain', level: 'error', text: '窓に出した患者と、いまの結び付けの患者が違うため、取り消していません。読み直した内容を確かめてください。' })
        return
      case 'refused':
        setMessage({ kind: 'plain', level: 'error', text: '結び付けを取り消していません。読み直した内容を確かめて、もう一度やり直してください。' })
        return
    }
  }

  const reload = async () => {
    setReloading(true)
    const r = await load()
    if (!alive.current) return
    setReloading(false)
    if (r === null) return
    if (message?.kind === 'current') setMessage({ ...message, read: r })
    // 読めるまでは「確かめられませんでした」を消さない。読めたら、残る報告があることを完了の知らせに続ける
    if (message?.kind === 'undone-unchecked' && r.kind === 'ok') setMessage(undoneMessage(message.who, message.target, r))
    refocus((n) => n + 1)
  }

  // ［もう一度読み込む］は、読んでいる間は押せず、読めたら消える。フォーカスがページの外（body）に落ちたら、失敗ならボタンへ、読めたら知らせか見出しへ置く（UI-7-6）。
  const [refocused, refocus] = useState(0)
  const retryRef = useRef<HTMLButtonElement>(null)
  useEffect(() => {
    if (refocused === 0 || (document.activeElement !== null && document.activeElement !== document.body)) return
    ;(retryRef.current ?? messageRef.current ?? headingRef.current)?.focus()
  }, [refocused])

  const detail = report.kind === 'ready' ? report.detail : null
  const live = detail === null ? null : liveLink(detail)
  const checking = message?.kind === 'checking'
  // 取り消した後も前の患者に残っている、同じ検体かもしれない別の報告（患者ごとに1つの注意。6.4.1・13.9）
  const remains = detail === null ? null : remainingAfterUnlinks(detail).map((g) => <RemainsAtPatient key={g.patient.patientId} group={g} onOpenReport={onOpenReport} />)
  return (
    <section aria-labelledby="lab-report-title" className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id="lab-report-title" ref={headingRef} tabIndex={-1} className={styles.title}>
            検査結果の報告
          </h1>
          {detail !== null && (
            <>
              <span>
                受付番号 <strong className={`${styles.mono} ${styles.breakAll}`}>{detail.accessionNo}</strong>
              </span>
              {live !== null ? <StateLabel kind="confirmed">結び付いている</StateLabel> : <Mark kind="caution">結び付いていない</Mark>}
              {detail.blockedReasons.length > 0 && <Mark kind="caution">取り込めていない訂正あり</Mark>}
            </>
          )}
          <span className={styles.spacer} />
          <Button onClick={onBack}>一覧に戻る</Button>
        </div>
        <div className={styles.scroll}>
          {message !== null && (
            <NoticeArea ref={messageRef}>
              {message.kind === 'checking' && <p role="status">今の状態を確かめています…</p>}
              {message.kind === 'plain' && <Notice kind={message.level}>{message.text}</Notice>}
              {message.kind === 'undone-unchecked' && <Notice kind="done">{message.who}</Notice>}
              {message.kind === 'already' && (
                <Notice kind="warning">
                  <AlreadyUnlinked link={message.link} live={message.live} />
                </Notice>
              )}
              {message.kind === 'current' && <CurrentState lead={message.lead} target={message.target} read={message.read} busy={reloading} onReload={() => void reload()} />}
            </NoticeArea>
          )}
          {report.kind === 'loading' && (
            <p role="status" className={styles.message}>
              検査結果の報告を読み込んでいます…
            </p>
          )}
          {report.kind === 'failed' && (
            <NoticeArea>
              <Notice kind="error">
                <span className={styles.line}>
                  <span>{message?.kind === 'undone-unchecked' ? remainingUnknownText : report.text}</span>
                  {/* 今の状態の文が出ている間は、そのそばの［今の状態を読み直す］を使う（同じ操作を2つ並べない） */}
                  {message?.kind !== 'current' && (
                    <Button ref={retryRef} busy={reloading} busyText="読み込んでいます…" onClick={() => void reload()}>
                      もう一度読み込む
                    </Button>
                  )}
                </span>
              </Notice>
            </NoticeArea>
          )}
          {detail !== null && identityChanged(detail.blockedReasons) && (
            <NoticeArea>
              <IdentityChanged withValues={detail.values !== null} />
            </NoticeArea>
          )}
          {detail !== null && (
            <div className={styles.columns}>
              <FilePanel detail={detail} linked={live !== null} />
              <Panel title="いまの結び付け" variant="card">
                <div className={styles.gap}>
                  {live !== null && (
                    <>
                      <PreviousUnlinks undone={live.previousUnlinks} place="report" canUndo={canMatch} />
                      {remains}
                    </>
                  )}
                  {live === null ? (
                    <Notice kind="warning">
                      <span className={styles.stack}>
                        <span>
                          <strong>この結果は、どの患者にも結び付いていません。</strong>医師の［検査結果］には出ていません。
                        </span>
                        {canMatch && (
                          <Button variant="primary" disabled={checking} onClick={() => onLink(reportId)}>
                            患者を選んで結び付ける
                          </Button>
                        )}
                      </span>
                    </Notice>
                  ) : (
                    <>
                      <PatientLine patient={live.patient} />
                      <LinkFacts link={live} detail={detail} />
                      <span className={styles.line}>
                        {canMatch && (
                          <Button
                            variant="heavy"
                            disabled={checking}
                            onClick={() => {
                              setMessage(null)
                              setDialog({ detail, link: live })
                            }}
                          >
                            結び付けを取り消す
                          </Button>
                        )}
                        {onOpenPatient !== null && <Button onClick={() => onOpenPatient(live.patient)}>患者を開く</Button>}
                      </span>
                    </>
                  )}
                  {live === null && remains}
                  <PastLinks detail={detail} />
                </div>
              </Panel>
            </div>
          )}
        </div>
        {dialog !== null && createPortal(<UnlinkDialog snapshot={dialog} onLate={onChanged} onDone={(o) => void finish(dialog, o)} />, document.body)}
      </ZeroLook>
      {ask !== null && <ReasonDialog identity="この報告に結び付いている・結び付いていた患者（名前は、理由を選んだ後に出ます）" onChoose={ask.answer} onCancel={() => ask.answer(null)} />}
    </section>
  )
}

function PatientLine({ patient: p }: { patient: LinkedPatient }) {
  return (
    <p className={styles.patient}>
      <strong>{p.name}</strong>（{p.nameKana}）　患者ID{' '}
      <strong>
        <PatientNumber value={p.patientNumber} />
      </strong>
      {/* 改行のそばの全角の空白は組み立てで消えるので、文字として書く（患者IDと生年月日がつながらないように） */}
      {`　${formatBirth(p.birthDate, p.age)}　${sexLabels[p.sex]}`}
    </p>
  )
}

/** ファイルに書かれたこと。値は、値を返す応答のときだけ出す。 */
function FilePanel({ detail, linked }: { detail: ReportDetail; linked: boolean }) {
  const s = detail.subject
  return (
    <Panel title="ファイルに書かれたこと" variant="card">
      <div className={styles.gap}>
        <dl className={styles.kv}>
          <dt>検査会社</dt>
          <dd>{detail.sourceName}</dd>
          <dt>採取日・届いた日</dt>
          <dd>
            {formatDate(detail.collectedOn)}・{formatDate(detail.reportedOn)}
          </dd>
          <dt>氏名・カナ</dt>
          <dd>
            {s.name !== '' ? s.name : notWritten}
            {s.nameKana !== '' ? `（${s.nameKana}）` : '　カナ：（書かれていない）'}
          </dd>
          <dt>生年月日・性別</dt>
          <dd>
            {s.birthDate !== '' ? formatDate(s.birthDate) : notWritten}　{fileSexText(s.sex)}
          </dd>
          <dt>患者ID</dt>
          <dd className={styles.mono}>{s.patientNumber !== null && s.patientNumber !== '' ? s.patientNumber : notWritten}</dd>
          <dt>指示の番号</dt>
          <dd className={styles.mono}>{s.orderRef ?? notWritten}</dd>
        </dl>
        {detail.values === null ? (
          <>
            <p>届いた項目：{detail.itemNames.join('、')}</p>
            <p className={styles.sub}>
              値は、この職種の画面には出ません。
              {linked ? '医師・看護師・管理栄養士の［検査結果］に出ます。' : 'どの患者にも結び付いていないので、医師の［検査結果］にも出ていません。'}
            </p>
          </>
        ) : (
          <div className={styles.tableScroll}>
            <table className={styles.table} aria-label="届いた項目と値">
              <thead>
                <tr>
                  <th scope="col">届いた項目</th>
                  <th scope="col">値</th>
                  <th scope="col">基準範囲</th>
                  <th scope="col">検査会社の印</th>
                </tr>
              </thead>
              <tbody>
                {detail.values.map((v) => (
                  <tr key={v.resultId}>
                    <th scope="row">{v.itemName}</th>
                    <td>
                      <strong>{v.valueText}</strong>
                      {v.unit !== '' && ` ${v.unit}`}
                    </td>
                    <td>
                      <span className={styles.cell}>
                        <span>{referenceText(v).replace(/^基準範囲 /, '')}</span>
                        <ComparisonLabel v={v} />
                      </span>
                    </td>
                    <td>{v.labFlag !== '' ? v.labFlag : 'なし'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </Panel>
  )
}

function reviewText(link: ReportLink, state: ReportDetail['reviewState']): string {
  const last = link.reviews.at(-1)
  if (last === undefined) return 'まだ確認していません'
  const who = `${staffText(last.reviewedBy)}　${formatDateTime(last.reviewedAt)}`
  return state === 'reviewed' ? `確認済み：${who}` : `訂正の前の値を確認：${who}。訂正の後の値は、まだ確認していません`
}

function LinkFacts({ link, detail }: { link: ReportLink; detail: ReportDetail }) {
  return (
    <dl className={styles.kv}>
      <dt>結び付けた方法</dt>
      <dd>
        {methodText(link, detail.subject.orderRef)}　{formatDateTime(link.linkedAt)}
        {link.method === 'auto' && (
          <span className={`${styles.block} ${styles.sub}`}>{byOrderNumber(detail.subject.orderRef) ? '氏名' : '氏名・カナ'}は、比べていません。左の「ファイルに書かれたこと」と目で比べてください。</span>
        )}
      </dd>
      {link.differingFields.length > 0 && (
        <>
          <dt>違った欄</dt>
          <dd>{differingFieldsText(link.differingFields)}</dd>
        </>
      )}
      {link.reason !== null && (
        <>
          <dt>理由</dt>
          <dd>{link.reason}</dd>
        </>
      )}
      <dt>検査の指示</dt>
      <dd>{link.order !== null ? `${formatDate(link.order.serviceDate)}（${staffText(link.order.author)}）　${link.order.testNames.join('、')}` : 'なし（指示を選ばずに結び付けた）'}</dd>
      <dt>確認する医師</dt>
      <dd>{staffText(link.reviewer)}</dd>
      <dt>医師の確認</dt>
      <dd>{reviewText(link, detail.reviewState)}</dd>
    </dl>
  )
}

/** 前の結び付け（取り消したもの。番号の新しい順）。 */
function PastLinks({ detail }: { detail: ReportDetail }) {
  const past = detail.links.filter((l) => l.unlink !== null).sort((a, b) => b.linkNo - a.linkNo)
  return (
    <section aria-labelledby="lab-report-past" className={styles.gap}>
      <h3 id="lab-report-past" className={styles.focusHeading}>
        前の結び付け
      </h3>
      {past.length === 0 ? (
        <p>前の結び付けはありません。</p>
      ) : (
        <ol className={styles.past}>
          {past.map((l) => (
            <li key={l.linkNo}>
              <PatientLine patient={l.patient} />
              <span>
                {methodText(l, detail.subject.orderRef)}　{formatDateTime(l.linkedAt)}
                {l.differingFields.length > 0 && `　違った欄：${differingFieldsText(l.differingFields)}`}
                {l.reason !== null && `　理由：${l.reason}`}
              </span>
              {l.unlink !== null && (
                <span>
                  取り消した：{staffText(l.unlink.unlinkedBy)}　{formatDateTime(l.unlink.unlinkedAt)}　取消の理由：{l.unlink.reason}
                </span>
              )}
            </li>
          ))}
        </ol>
      )}
    </section>
  )
}
