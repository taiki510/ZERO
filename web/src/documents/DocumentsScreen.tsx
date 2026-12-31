// 文書の一覧と窓口（DO。docs/specs/documents.md 20.6・20.8〜20.10・20.13・28節）。左が一覧、右が選んだ文書、下が操作の帯。
// 読み・書き込みの順と、遅れて届いた応答の扱いは counterSession.ts が持つ。ここは描くことと、フォーカスだけを受け持つ。
import { useEffect, useRef, useState, useSyncExternalStore, type ReactNode, type RefObject } from 'react'
import { todayIso } from '../billing/receiptFormat'
import type { PatientDetail } from '../patients/api'
import { purposeText } from '../records/recordPrintApi'
import { Button, formatDate, formatDateOf, formatDateTime, formatTime, Notice, PatientNumber, StateLabel, ZeroLook } from '../ui'
import type { DocumentList, DocumentRow, DraftHead, Target, VersionRow } from './api'
import type { CounterDocument } from './counterApi'
import { CopySession } from './copySession'
import { type CounterSession, type CounterEnv, type CounterNotice, type CounterState } from './counterSession'
import { blockReason, DO_NOT_HAND, DOCUMENT_UNREAD, handoutNoticeText, isCancelled, isUndelivered, lastHandover, rowMarks, visitDay, visitName, type BlockReason } from './counterText'
import { CounterWindows } from './CounterWindows'
import { countsText, useCounts, type CountsBoard } from './documentCounts'
import { ContentTable, SourceMarks } from './DocumentContentView'
import { ReviewSentence } from './DocumentsPane'
import styles from './documents.module.css'
import { useWindowGate } from '../shell/leaving'
import { noticeKey } from './draftSession'
import { copiedMarks, LIST_UNREAD, mismatchText, roundText, sourceMarks, visitText } from './text'
import { PaperView, StopText } from './WindowParts'
import { focusIsLost } from './writeView'

type Props = {
  patient: PatientDetail
  accessReason: string | null
  counts: CountsBoard
  env: CounterEnv
  /** 書く画面から戻った文書（選んだ状態で始める）。 */
  start: { readonly documentId: string; readonly target: Target; readonly title: string } | null
  /** 書く画面の確定・破棄の完了の知らせ。 */
  startNotice: string | null
  /** 知らせの隣の［診察に戻る］。戻る診察がなければ null。 */
  onBackToExam: (() => void) | null
  onOpenResult: (reportId: string | null) => void
  onReopenPatient: () => void
}

export function DocumentsScreen({ patient, accessReason, counts, env, start, startNotice, onBackToExam, onOpenResult, onReopenPatient }: Props) {
  const [session] = useState(() => new CopySession(patient.patientId, accessReason, counts, start, startNotice))
  const s = useSyncExternalStore(session.subscribe, session.get)
  const board = useCounts(counts)
  const root = useRef<HTMLElement>(null)
  useEffect(() => session.connect(env), [session, env])
  useEffect(() => {
    session.open()
    return session.close
  }, [session])
  useFocusRequest(s, root)
  const gate = useWindowGate()
  const summary = board === null || board.kind === 'loading' ? '' : countsText(board)
  return (
    <ZeroLook>
      <section className={styles.screen} aria-labelledby="documents-title" ref={root} data-part="documents">
        <div className={styles.head}>
          <h1 id="documents-title" tabIndex={-1} data-focus="title" className={styles.title}>
            文書　{patient.name}（患者ID <PatientNumber value={patient.patientNumber} />）
          </h1>
          {summary !== '' && <b>{summary}</b>}
          {s.list.kind === 'ok' && <span className={styles.sub}>{formatTime(s.list.at)} 時点の内容</span>}
          <span className={styles.spacer} />
          {/* 待つ間も押したボタンにフォーカスを残す（disabled にすると、フォーカスが body に落ちる。UI-7-6） */}
          <Button aria-disabled={s.refreshing || undefined} aria-busy={s.refreshing || undefined} onClick={() => {
              if (!s.refreshing) session.reload()
            }}>
            {s.refreshing ? '読み直しています…' : '読み直す'}
          </Button>
        </div>
        {s.notice !== null && <ScreenNotice session={session} notice={s.notice} onBackToExam={onBackToExam} onReopenPatient={onReopenPatient} />}
        <div className={`${styles.grid} ${styles.counter}`}>
          <section className={styles.listPane} aria-label="この患者の文書">
            <ListPane session={session} s={s} env={env} />
          </section>
          <section className={styles.listPane} aria-label="選んだ文書" data-focus="detail" tabIndex={-1}>
            <DetailPane session={session} s={s} onReopenPatient={onReopenPatient} />
          </section>
        </div>
        <Bar session={session} s={s} onOpenResult={onOpenResult} />
      </section>
      {s.window !== null && <CounterWindows session={session} w={s.window} gate={gate} onOpenResult={onOpenResult} />}
    </ZeroLook>
  )
}

function ScreenNotice({ session, notice, onBackToExam, onReopenPatient }: { session: CounterSession; notice: CounterNotice; onBackToExam: (() => void) | null; onReopenPatient: () => void }) {
  return (
    <div className={styles.notices} tabIndex={-1} data-focus="notice">
      <Notice kind={notice.kind}>
        <StopText text={notice.text} />{' '}
        {notice.action === 'verify' && <Button onClick={() => void session.verifyRecorded()}>読み直す</Button>}
        {notice.action === 'reopen' && <Button onClick={onReopenPatient}>患者を開き直す</Button>}
        {notice.action === 'exam' && onBackToExam !== null && <Button onClick={onBackToExam}>診察に戻る</Button>}
        {notice.action === null && (
          <Button variant="quiet" onClick={session.closeNotice}>
            閉じる
          </Button>
        )}
      </Notice>
    </div>
  )
}

/** 押すと消える［読み直す］。先に、残る見出しへフォーカスを移す（UI-7-6）。 */
const Reread = ({ onClick }: { onClick: () => void }) => <Button onClick={onClick}>読み直す</Button>

// ---------- 一覧（20.6） ----------

type Group = { readonly key: string; readonly title: string; readonly body: ReactNode }

function ListPane({ session, s, env }: { session: CounterSession; s: CounterState; env: CounterEnv }) {
  const { list } = s
  if (list.kind === 'loading') return <p role="status">文書を読み込んでいます…</p>
  if (list.kind !== 'ok')
    return (
      <Notice kind="error">
        {LIST_UNREAD} <Reread onClick={() => session.reloadFrom('title')} />
      </Notice>
    )
  const items = (rows: readonly DocumentRow[]) => rows.map((d) => <Item key={d.documentId} session={session} d={d} selected={s.selected?.documentId === d.documentId} busy={s.opening !== null || s.window !== null} env={env} />)
  const groups = groupsOf(session, list.list, items)
  if (list.list.documents.every((d) => d.status === 'discarded'))
    return (
      <>
        <LastHandover list={list.list} />
        <p>この患者の文書はありません。</p>
        {list.list.counts.needsAttention === null && <Unreadable session={session} />}
      </>
    )
  return (
    <>
      <LastHandover list={list.list} />
      {groups.map((g) => (
        <div key={g.key} className={styles.group}>
          <h2 className={styles.groupTitle}>{g.title}</h2>
          {g.body}
        </div>
      ))}
    </>
  )
}

/**
 * 一覧の先頭の、療養計画書の直前の交付（20.6）。日付と経過はサーバーの値だけで、行の交付日から作らない（HZ-595）。
 * 行にもっと新しい交付日が見える（訂正した版を後で渡した・渡した文書を取消した）ときだけ、数え方を1文で足す。
 */
function LastHandover({ list }: { list: DocumentList }) {
  const { review } = list
  const since = review === null ? null : formatDate(review.handedOverOn)
  const differs = list.documents.some((d) => d.kind === 'care_plan' && d.versions.some((v) => v.handovers.some((h) => since === null || formatDateOf(h.handedAt) > since)))
  return (
    <div>
      <p>
        <ReviewSentence review={review} />
      </p>
      {differs && <p className={styles.sub}>文書ごとに最初に渡した日で数え、取消した文書は数えません。</p>}
    </div>
  )
}

const Unreadable = ({ session }: { session: CounterSession }) => (
  <Notice kind="warning">
    対応が要るかを確かめられない文書があります。差し込んだ値の元を読み込めませんでした。 <Reread onClick={() => session.reloadFrom('title')} />
  </Notice>
)

/** 4つの組に分ける。同じ文書を2つの組に出さない。今日かどうかは、サーバーの isToday だけで分ける（20.6）。 */
function groupsOf(session: CounterSession, list: DocumentList, items: (rows: readonly DocumentRow[]) => ReactNode): Group[] {
  const all = list.documents.filter((d) => d.status !== 'discarded')
  const needs = session.physician ? all.filter((d) => d.needsAttention === true) : []
  const rest = all.filter((d) => !needs.includes(d))
  const unread = list.counts.needsAttention === null
  const today = rest.filter((d) => d.encounter.isToday)
  const visits = [...list.todayEncounters].sort((a, b) => Date.parse(a.acceptedAt) - Date.parse(b.acceptedAt))
  // 今日の受付の並びにない受付（今日、取消した受付）の、残っている文書
  const gone = new Map<string, DocumentRow[]>()
  for (const d of today) if (!visits.some((v) => v.encounterId === d.encounter.encounterId)) gone.set(d.encounter.encounterId, [...(gone.get(d.encounter.encounterId) ?? []), d])
  const before = rest.filter((d) => !d.encounter.isToday)
  const open = before.filter((d) => isUndelivered(d) || d.draft !== null)
  const closed = before.filter((d) => !open.includes(d))
  const groups: Group[] = []
  if (needs.length > 0 || unread)
    groups.push({
      key: 'needs', title: '対応が要る文書',
      body: (
        <>
          {unread && <Unreadable session={session} />}
          {items(needs)}
        </>
      ),
    })
  groups.push({
    key: 'today', title: '本日の受付',
    body: (
      <>
        {visits.length === 0 && <p>本日の受付はありません。</p>}
        {visits.map((v) => {
          const own = today.filter((d) => d.encounter.encounterId === v.encounterId)
          return (
            <div key={v.encounterId}>
              <div className={styles.visitName}>本日 {visitName(v)}</div>
              {own.length > 0 ? items(own) : <p>{needs.some((d) => d.encounter.encounterId === v.encounterId) ? 'この受付の文書は、上の「対応が要る文書」にあります。' : 'この受付の文書はありません。'}</p>}
            </div>
          )
        })}
        {[...gone].map(([id, rows]) => (
          <div key={id}>
            <div className={styles.visitName}>本日 {visitName(rows[0]!.encounter)}（取消した受付）</div>
            {items(rows)}
          </div>
        ))}
      </>
    ),
  })
  if (open.length > 0) groups.push({ key: 'before', title: '前の受付（本日の受付ではありません）', body: items(open) })
  if (closed.length > 0) groups.push({ key: 'closed', title: '前の受付の、渡した文書・取消した文書', body: items(closed) })
  return groups
}

/** 今日なら時刻だけ、ほかの日は日付も。 */
const savedAt = (time: string): string => (formatDateOf(time) === formatDate(todayIso()) ? formatTime(time) : formatDateTime(time))

function Item({ session, d, selected, busy, env }: { session: CounterSession; d: DocumentRow; selected: boolean; busy: boolean; env: CounterEnv }) {
  const cancelled = isCancelled(d)
  const round = d.versions[0]?.planRound ?? null
  return (
    <div className={[styles.docItem, selected ? styles.selected : '', cancelled ? styles.voided : ''].join(' ')} data-document={d.documentId}>
      <span className={styles.line}>
        <button type="button" className={styles.pick} aria-pressed={selected} onClick={() => session.select(d)}>
          {d.title}
        </button>
        {selected && <span className={styles.tag}>選択中</span>}
        {cancelled && <StateLabel kind="voided" />}
        {round !== null && <span className={styles.sub}>{roundText(round)}</span>}
        <span className={styles.sub}>{visitDay(d)}</span>
      </span>
      {cancelled && d.cancelledAt !== null && (
        <span>
          取消 {formatDateTime(d.cancelledAt)}　{d.cancelledByName ?? '（氏名を読めません）'}
        </span>
      )}
      {d.versions.map((v, i) => (
        <VersionLine key={v.versionId} d={d} v={v} newer={i === 0 ? null : d.versions[0]!} />
      ))}
      {d.draft !== null && <DraftLine session={session} d={d} draft={d.draft} busy={busy} env={env} />}
    </div>
  )
}

/** 渡した記録の書き方（左の版の行と、右の面で同じ）。順は応答の順。 */
const handoversText = (handovers: VersionRow['handovers']): string =>
  handovers.map((h) => `${formatDateTime(h.handedAt)} ${h.handedByName ?? '（氏名を読めません）'}${h.methodLabel === null ? '' : `（${h.methodLabel}）`}`).join('、')

/** 版の1行。「未交付」は、取消していない文書の今の版だけに付ける（件数と札の数が合うように。20.6）。 */
function VersionLine({ d, v, newer }: { d: DocumentRow; v: VersionRow; newer: VersionRow | null }) {
  const cancelled = isCancelled(d)
  const handed = lastHandover(v)
  const printed = v.handoutPrints.at(-1)
  const live = newer === null && !cancelled
  const marks = rowMarks(v)
  const block = live ? v.handoutBlock : null
  return (
    <span className={styles.versionLine}>
      <span className={styles.line}>
        <StateLabel kind="confirmed">{`確定　第${v.versionNumber}版`}</StateLabel>
        {newer !== null && <StateLabel kind="superseded">{`訂正済み（第${newer.versionNumber}版に置き換え）`}</StateLabel>}
        {live && v.handoverState === 'not-handed' && <span className={styles.need}>未交付</span>}
        {v.handoverState === 'handed' && <StateLabel kind="plain">交付済み</StateLabel>}
        {v.handoverState === 'corrected-after-handover' && <StateLabel kind="plain">交付後に訂正</StateLabel>}
        {v.handoverState === 'cancelled-after-handover' && <StateLabel kind="plain">交付後に取消</StateLabel>}
        {block !== null && (
          <span className={styles.mark}>{block === 'correction-in-progress' ? (v.handoverState === 'not-handed' ? '渡せない：訂正中' : '訂正中') : block === 'document-source-unreadable' ? '確かめられない' : '渡せない'}</span>
        )}
        {block === null && d.needsAttention === null && !marks.includes('確かめられない') && <span className={styles.mark}>確かめられない</span>}
        {marks
          .filter((m) => !(m === '確かめられない' && block === 'document-source-unreadable'))
          .map((m) => (
            <span key={m} className={m === '別の患者の値だった' ? `${styles.mark} ${styles.strong}` : styles.mark}>
              {m}
            </span>
          ))}
      </span>
      <span className={styles.sub}>
        {v.finalizedByName ?? '（氏名を読めません）'}　{formatDateTime(v.finalizedAt)} 確定
        {handed === null && (printed === undefined ? '　渡すための印刷なし' : `　最後の印刷 ${formatDateTime(printed.printedAt)}`)}
      </span>
      {/* 前の版を含め、いつ・誰が・どう渡したかは、その版の行に全部出す（REQ-332 の6） */}
      {v.handovers.length > 0 && <span className={`${styles.sub} ${styles.handed}`}>渡した記録：{handoversText(v.handovers)}</span>}
    </span>
  )
}

function DraftLine({ session, d, draft, busy, env }: { session: CounterSession; d: DocumentRow; draft: DraftHead; busy: boolean; env: CounterEnv }) {
  const name = draft.authorName ?? '（氏名を読めません）'
  const gate = useWindowGate()
  return (
    <span className={styles.line}>
      <StateLabel kind="draft">{draft.kind === 'correction' ? `訂正の下書き　第${draft.versionNumber}版` : '下書き'}</StateLabel>
      {!session.physician ? (
        <span>
          {name}（医師）が書いています（保存 {savedAt(draft.lastSavedAt)}）。帰る前に渡すかを医師に確かめてください。
        </span>
      ) : draft.isMine ? (
        <>
          <span>保存 {savedAt(draft.lastSavedAt)}</span>
          <span className={styles.spacer} />
          <Button disabled={busy} onClick={() => env.onWrite(d.documentId, d.encounter.encounterId)}>
            続きを書く
          </Button>
        </>
      ) : (
        <>
          <span>
            書き手：{name}（保存 {savedAt(draft.lastSavedAt)}）
          </span>
          <span className={styles.spacer} />
          <Button aria-disabled={busy || undefined} onClick={(e) => {
              if (busy) return
              e.currentTarget.focus()
              void session.openDiscard(d, gate())
            }}>
            下書きを破棄する
          </Button>
        </>
      )}
    </span>
  )
}

// ---------- 選んだ文書 ----------

function DetailPane({ session, s, onReopenPatient }: { session: CopySession; s: CounterState; onReopenPatient: () => void }) {
  const { selected, shown } = s
  if (selected === null) return <p>左の一覧から文書を選んでください。</p>
  return (
    <div className={styles.detail}>
      <h2 className={styles.detailTitle}>
        {shown.kind === 'ok' ? shown.doc.title : selected.title}
        {shown.kind === 'ok' && shown.doc.current !== null && `　第${shown.doc.current.versionNumber}版`}
        {shown.kind === 'ok' && !isCancelled(shown.doc) && shown.doc.current?.handoverState === 'not-handed' && <span className={styles.need}>未交付</span>}
      </h2>
      {shown.kind === 'loading' && <p role="status">文書を読み込んでいます…</p>}
      {shown.kind === 'failed' && (
        <Notice kind="error">
          {DOCUMENT_UNREAD} <Reread onClick={() => session.reloadFrom('detail')} />
        </Notice>
      )}
      {shown.kind === 'mismatch' && (
        <Notice kind="error">
          {mismatchText('document-context-mismatch', false)} <Button onClick={onReopenPatient}>患者を開き直す</Button>
        </Notice>
      )}
      {shown.kind === 'ok' && <Detail session={session} s={s} doc={shown.doc} />}
    </div>
  )
}

function Detail({ session, s, doc }: { session: CopySession; s: CounterState; doc: CounterDocument }) {
  const { current, content } = doc
  const marks = content === null ? [] : content.fields.flatMap((f) => [...(f.source === null ? f.sources : [f.source, ...f.sources]).flatMap((x) => sourceMarks(f.label, x)), ...(f.copied === null ? [] : copiedMarks(f.copied))])
  return (
    <>
      <p>
        {visitText(doc.encounter)}
        {doc.encounter.departmentName === null ? '' : `　${doc.encounter.departmentName}`}
      </p>
      {isCancelled(doc) && (
        <p>
          <StateLabel kind="voided" /> {doc.cancelledAt === null ? '' : formatDateTime(doc.cancelledAt)}　{doc.cancelledByName ?? '（氏名を読めません）'}
          {doc.cancellationReason !== null && <span className={styles.contentText}>　取消の理由：{doc.cancellationReason}</span>}
        </p>
      )}
      {current !== null && doc.draft !== null && (
        <p>
          <StateLabel kind="draft">訂正中</StateLabel> 書き手：{doc.draft.authorName ?? '（氏名を読めません）'}　保存 {savedAt(doc.draft.lastSavedAt)}
        </p>
      )}
      {current === null ? (
        <p>この文書は、まだ確定していません。確定するまで、印刷も交付もできません。</p>
      ) : (
        <>
          <p>
            <StateLabel kind="confirmed">{`確定　第${current.versionNumber}版`}</StateLabel> {current.finalizedByName ?? '（氏名を読めません）'}　{formatDateTime(current.finalizedAt)}
          </p>
          {current.correctionReason !== null && <p className={styles.contentText}>訂正の理由：{current.correctionReason}</p>}
          <p>
            刷った記録：
            {current.handoutPrints.length === 0 ? 'この版の、渡すための印刷はありません' : current.handoutPrints.map((p) => `${formatDateTime(p.printedAt)} ${p.printedByName ?? '（氏名を読めません）'}`).join('、')}
          </p>
          {session.physician && <CopiesLine v={current} />}
          <p>
            渡した記録：
            {current.handovers.length === 0 ? 'この版を渡した記録はありません' : handoversText(current.handovers)}
          </p>
          <SourceMarks marks={marks.filter((m, i) => marks.findIndex((x) => x.mark === m.mark && x.text === m.text) === i)} />
          {session.physician && <AckBox session={session} s={s} doc={doc} />}
          {doc.acknowledgements.length > 0 && (
            <ul className={styles.acked}>
              {doc.acknowledgements.map((a) => (
                <li key={noticeKey(a)}>
                  {content?.fields.find((f) => f.fieldKey === a.fieldKey)?.label ?? a.fieldKey}：{handoutNoticeText(a).fact}
                  <b>
                    確かめ済み（{savedAt(a.acknowledgedAt)} {a.acknowledgedByName ?? '（氏名を読めません）'}）
                  </b>
                </li>
              ))}
            </ul>
          )}
          {doc.paper !== null ? <PaperView pages={doc.paper} /> : content !== null ? <ContentTable content={content} /> : <p>渡せない間は、紙の中身を出しません。</p>}
          {/* まれな操作なので一番下：上に置くと、版が増えるほど今の版の知らせと中身が画面の外へ下がる（20.10） */}
          {session.physician && current.versionNumber > 1 && <OldVersions session={session} s={s} doc={doc} latest={current.versionNumber} />}
        </>
      )}
    </>
  )
}

/** 写しを刷った記録（医師だけ。なければ出さない）。 */
const CopiesLine = ({ v }: { v: VersionRow }) =>
  v.copies.length === 0 ? null : (
    <p>写しを刷った記録：{v.copies.map((p) => `${formatDateTime(p.printedAt)} ${p.printedByName ?? '（氏名を読めません）'}（${purposeText(p.purpose)}）`).join('、')}</p>
  )

/** 前の版。古い版の写しは、どの版かがボタンの名前にある、ここからだけ刷る（版を選ぶ欄を置かない。30節）。並びは一覧の応答から作る。 */
function OldVersions({ session, s, doc, latest }: { session: CopySession; s: CounterState; doc: CounterDocument; latest: number }) {
  const gate = useWindowGate()
  const { list, opening, openingCopyOf } = s
  const rows = list.kind === 'ok' ? (list.list.documents.find((d) => d.documentId === doc.documentId)?.versions ?? []).filter((v) => v.versionNumber < latest) : []
  const busy = opening !== null || s.window !== null
  return (
    <section aria-label="前の版" className={styles.oldVersions}>
      <h3 className={styles.copyTitle}>前の版</h3>
      {list.kind === 'loading' ? (
        <p role="status">前の版を読み込んでいます…</p>
      ) : rows.length !== latest - 1 ? (
        <p>前の版を読み込めませんでした。ないとは限りません。</p> // 1つでも足りなければ、全部のように見せない
      ) : (
        rows.map((v) => (
          <div key={v.versionId} className={styles.oldVersion}>
            <span>
              第{v.versionNumber}版 <StateLabel kind="superseded">{`訂正済み（第${latest}版に置き換え）`}</StateLabel>　確定 {formatDateTime(v.finalizedAt)} {v.finalizedByName ?? '（氏名を読めません）'}
            </span>
            <Button aria-disabled={busy || undefined} onClick={(e) => {
                if (busy) return
                e.currentTarget.focus() // 窓を閉じたら、押したボタンへ戻る
                void session.openCopy(v.versionId, gate())
              }}>
              {openingCopyOf === v.versionId ? '読み直しています…' : `第${v.versionNumber}版の写しを印刷する`}
            </Button>
            <CopiesLine v={v} />
          </div>
        ))
      )}
    </section>
  )
}

/** 確定の後に出た知らせを、1件ずつ確かめて記録する（20.10）。出所の訂正・取消・結び付けの取消には出さない（知らせに入らない）。 */
function AckBox({ session, s, doc }: { session: CounterSession; s: CounterState; doc: CounterDocument }) {
  const { acks } = s
  const notices = doc.current?.notices ?? []
  if (isCancelled(doc) || (notices.length === 0 && acks.alert === null)) return null
  const label = (key: string) => doc.content?.fields.find((f) => f.fieldKey === key)?.label ?? key
  const left = notices.filter((n) => !acks.checks.has(noticeKey(n))).length
  return (
    <div tabIndex={-1} data-focus="acks" className={styles.notice}>
      <Notice kind="warning">
        {acks.alert !== null && <p>{acks.alert}</p>}
        {notices.length > 0 && (
          <>
            <b id="document-acks-title">次の知らせを確かめてください（{notices.length}件）。</b>
            <fieldset className={styles.checks} disabled={acks.phase !== 'idle'} aria-labelledby="document-acks-title">
              {notices.map((n) => {
                const { fact, confirm } = handoutNoticeText(n)
                return (
                  <label key={noticeKey(n)} className={styles.check}>
                    <input type="checkbox" checked={acks.checks.has(noticeKey(n))} onChange={(e) => session.checkNotice(noticeKey(n), e.target.checked)} />
                    <span>
                      {label(n.fieldKey)}：{fact}
                      <b>{confirm}</b>
                    </span>
                  </label>
                )
              })}
            </fieldset>
            <span className={styles.line}>
              <Button variant="primary" busy={acks.phase === 'sending'} busyText="記録しています…" disabled={acks.phase === 'idle' && left > 0} onClick={() => void session.acknowledge()}>
                このまま渡してよいと記録する
              </Button>
              {acks.phase === 'idle' && left > 0 && <span>記録できない理由：確かめていない知らせが{left}件あります</span>}
            </span>
          </>
        )}
      </Notice>
    </div>
  )
}

// ---------- 帯 ----------

function Bar({ session, s, onOpenResult }: { session: CopySession; s: CounterState; onOpenResult: (reportId: string | null) => void }) {
  const { shown, selected, opening } = s
  const gate = useWindowGate()
  const doc = shown.kind === 'ok' ? shown.doc : null
  const reason = reasonOf(session, s)
  const canHand = doc !== null && reason === null && opening === null && s.window === null
  const canAmend = doc !== null && doc.current !== null && !isCancelled(doc) && doc.draft === null && opening === null && s.window === null
  // 写しは、渡せない版・取消した文書でも刷れる（今の版。前の版は右の面から。30節）
  const canCopy = doc !== null && doc.current !== null && opening === null && s.window === null
  const describedBy = reason === null ? undefined : 'documents-why'
  // 開くまでの読み直しの間も、押したボタンにフォーカスを残す（disabled にしない。UI-7-6）
  const bar = (what: 'print' | 'handover' | 'correct' | 'cancel', can: boolean, label: string, variant: 'normal' | 'primary' | 'heavy') => (
    <Button variant={variant} aria-disabled={!can || undefined} aria-describedby={describedBy} onClick={(e) => {
        if (!can) return
        e.currentTarget.focus() // 窓を閉じたら、押したボタンへ戻る（押してもフォーカスの移らないブラウザがある）
        void session.openWindow(what, gate())
      }}>
      {opening === what ? '読み直しています…' : label}
    </Button>
  )
  return (
    <div className={styles.foot}>
      {session.physician && (
        <>
          {bar('correct', canAmend, '訂正を始める', 'heavy')}
          {bar('cancel', canAmend, '取消にする', 'heavy')}
          <Button aria-disabled={!canCopy || undefined} onClick={(e) => {
              if (!canCopy) return
              e.currentTarget.focus()
              void session.openCopy(null, gate())
            }}>
            {opening === 'copy' && s.openingCopyOf === doc?.current?.versionId ? '読み直しています…' : '写しを印刷する'}
          </Button>
        </>
      )}
      {doc?.current != null && reason === null && (
        <span className={styles.barTarget}>
          対象：{doc.title}　第{doc.current.versionNumber}版
        </span>
      )}
      <span className={styles.finalize}>
        {selected !== null && reason !== null && (
          <span id="documents-why" className={styles.why} tabIndex={-1} data-focus="reason">
            {reason.text}
            {doc?.current != null && DO_NOT_HAND}
            {reason.results.map((r) => (
              <Button key={r.name} onClick={() => onOpenResult(r.reportId)}>
                {r.name}の結果を開く
              </Button>
            ))}
          </span>
        )}
        {bar('handover', canHand, '交付を記録する', 'normal')}
        {bar('print', canHand, '内容を確かめて印刷する', 'primary')}
      </span>
    </div>
  )
}

function reasonOf(session: CounterSession, { shown }: CounterState): BlockReason | null {
  if (shown.kind !== 'ok') return null
  const { doc } = shown
  const only = (text: string): BlockReason => ({ text, marks: [], results: [] })
  if (isCancelled(doc)) return blockReason('document-cancelled', doc, session.physician)
  if (doc.current === null) return only('渡せない理由：まだ確定していません。')
  if (doc.current.handoutBlock !== null) return blockReason(doc.current.handoutBlock, doc, session.physician)
  return doc.paper === null ? only('渡せない理由：紙の中身を読み込めませんでした。［読み直す］を押してください。') : null
}

/** 保管役が求めたフォーカスを、番号ごとに1回だけ当てる。窓が開いていれば奪わない。lost は、フォーカスがどこにもないときだけ（UI-7-6・UI-7-9）。 */
function useFocusRequest(s: CounterState, root: RefObject<HTMLElement | null>): void {
  const done = useRef(0)
  const { focus } = s
  useEffect(() => {
    if (focus === null || focus.n === done.current) return
    done.current = focus.n
    if (document.querySelector('[role="dialog"]') !== null || (focus.lost && !focusIsLost())) return
    const at = root.current?.querySelector<HTMLElement>(`[data-focus="${focus.at}"]`) ?? root.current?.querySelector<HTMLElement>('[data-focus="title"]')
    at?.focus()
    at?.scrollIntoView?.({ block: 'nearest' })
  }, [focus, root])
}
