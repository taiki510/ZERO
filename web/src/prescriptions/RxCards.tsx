// 確定した処方のカード・取消した処方のカード・版の一覧（docs/specs/prescriptions-ui.md 14.3・14.8、PU-10・PU-13）。
// 取消した処方・古い版・訂正中の処方の中身を出す場所には、必ず同じ所に状態の文字を出す（HZ-139・HZ-141）。
import { useEffect, useRef, useState, type ReactNode, type Ref } from 'react'
import { staffName } from '../patients/api'
import type { EncounterStatus } from '../reception/api'
import { Button, Mark, Notice, StateLabel } from '../ui'
import type { CancelledRx, FinalizedRx, RxLine, RxVersions } from './api'
import { causeLabels, copiedFromText, dispensingText, drugsText, finalizedStateText, fullText, viewOfLine, whoWhen } from './correctionText'
import { AtHead, TroubleAtHead, type VersionsPlace } from './VersionsPlace'
import { KeepPairs } from './KeepPairs'
import styles from './RxCards.module.css'

/** 版の一覧を出さない理由。reason：開く理由を選んでいない（［読み直す］を出す）、changed：出している版が替わった・取消された（参照の面。record-history.md 6.5）。 */
export type VersionsRefused = { readonly refused: 'reason' | 'changed'; readonly text: string }
/** 版の一覧の読み（患者・受付・処方の照らしと理由の窓は呼ぶ側が受け持つ）。読めない・合わないなら null。 */
export type ReadVersions = (prescriptionId: string) => Promise<RxVersions | VersionsRefused | null>

/** 版の一覧の言葉。処方の面の「今の処方」は、前の受診の処方では「今飲んでいる薬」と読めるので、参照の面は別の言葉を渡す（record-history.md 6.5）。 */
export type VersionWords = { readonly latestMark: string; readonly oldContent: (versionNumber: number, latest: number) => string }
const paneWords: VersionWords = { latestMark: '今の処方', oldContent: (n) => `第${n}版（古い版）の中身です。今の処方ではありません。` }

export function RxLines({ lines, className = styles.lines }: { lines: readonly RxLine[]; className?: string }) {
  return (
    <ol className={className}>
      {lines.map((l) => (
        <li key={l.lineNo} value={l.lineNo}>
          <KeepPairs>{fullText(viewOfLine(l))}</KeepPairs>
        </li>
      ))}
    </ol>
  )
}

export function FinalizedCard({
  index,
  rx,
  encounterStatus,
  viewerStaffId,
  locked,
  reading,
  heldNote,
  readVersions,
  onStart,
  onCancel,
  onOpenSlips,
}: {
  index: number
  rx: FinalizedRx
  encounterStatus: EncounterStatus
  viewerStaffId: string | null
  /** 結果が分からない操作がある・画面が患者と合わないなどで、この処方の操作を止める（PU-11・PU-12）。 */
  locked: boolean
  /** 取消の前の読み直しの間（PU-9）。 */
  reading: boolean
  /** 取消の窓を開かずに終わった知らせ（なければ null）。［取消にする］の行のすぐ上に出す。 */
  heldNote: ReactNode
  readVersions: ReadVersions
  onStart: () => void
  onCancel: () => void
  onOpenSlips?: () => void
}) {
  const [versionsOpen, setVersionsOpen] = useState(false)
  // 書き手かどうかは職員の ID で比べる（氏名で比べない）。どちらかの ID がなければ決めつけず、サーバーの 403 に任せる（14.3）
  const notAuthor = viewerStaffId !== null && rx.author !== null && viewerStaffId !== rx.author.staffId
  const operable = encounterStatus !== 'cancelled' && rx.correctionInProgress === null && !notAuthor
  const beforeExam = encounterStatus === 'accepted' || encounterStatus === 'pre_examined'
  return (
    <article className={styles.card} data-rx-card={rx.prescriptionId}>
      <div className={styles.head}>
        <h4 className={styles.title} tabIndex={-1} data-rx-head={rx.prescriptionId}>
          <span>
            処方{index}　{dispensingText(rx.dispensing)}
          </span>
          <StateLabel kind={rx.versionNumber > 1 ? 'corrected' : 'confirmed'}>{finalizedStateText(rx)}</StateLabel>
          {rx.correctionInProgress !== null && <Mark kind="caution">訂正中</Mark>}
        </h4>
        {rx.copiedFrom !== null && <span>{copiedFromText(rx.copiedFrom)}</span>}
        {rx.versionNumber > 1 && <VersionsButton open={versionsOpen} onToggle={() => setVersionsOpen((o) => !o)} />}
      </div>
      {rx.versionNumber > 1 && rx.correctionReason !== null && <p className={styles.written}>訂正の理由：{rx.correctionReason}</p>}
      <RxLines lines={rx.lines} />
      {rx.correctionInProgress !== null && (
        <p className={styles.text}>{`${staffName(rx.correctionInProgress.author)} 医師が第${rx.correctionInProgress.versionNumber}版を書いています。上は訂正する前の内容です。`}</p>
      )}
      {encounterStatus !== 'cancelled' && rx.correctionInProgress === null && notAuthor && rx.author !== null && (
        <p className={styles.text}>{`訂正・取消は、確定した医師（${staffName(rx.author)}）だけができます。`}</p>
      )}
      {heldNote}
      {(operable || (onOpenSlips !== undefined && rx.dispensing === 'outside')) && (
        <div className={styles.ops}>
          {operable && (
            <Button className={styles.small} disabled={locked || reading || beforeExam} onClick={onStart}>
              訂正する
            </Button>
          )}
          {operable && beforeExam && <span>訂正は、［診察を始める］を押してから書けます。</span>}
          {/* 確定した院外処方から、この受付の処方箋の画面を開く（医師が刷る医療機関。prescription-slips.md 17.1 の2） */}
          {onOpenSlips !== undefined && rx.dispensing === 'outside' && (
            <Button className={styles.small} onClick={onOpenSlips}>
              処方箋を印刷する
            </Button>
          )}
          {operable && (
            <span className={`${styles.ops} ${styles.end}`}>
              {reading && <span role="status">処方を読み込んでいます…</span>}
              <Button variant="heavy" className={styles.small} data-rx-cancel={rx.prescriptionId} disabled={locked || reading} onClick={onCancel}>
                取消にする
              </Button>
            </span>
          )}
        </div>
      )}
      {versionsOpen && <Versions prescriptionId={rx.prescriptionId} read={readVersions} />}
    </article>
  )
}

/** 取消した処方（14.8）。見出しだけを出し、薬の行は開くまで出さない。訂正・取消・写す・印刷の操作は置かない。 */
export function CancelledCard({ rx, readVersions }: { rx: CancelledRx; readVersions: ReadVersions }) {
  const [open, setOpen] = useState(false)
  const [versionsOpen, setVersionsOpen] = useState(false)
  const c = rx.cancellation
  return (
    <article className={`${styles.card} ${styles.voided}`} data-rx-card={rx.prescriptionId}>
      <h4 className={styles.title} tabIndex={-1} data-rx-head={rx.prescriptionId}>
        <StateLabel kind="voided">{`取消（${whoWhen(c.cancelledBy, c.cancelledAt)}）`}</StateLabel>
        <span>{drugsText(rx.lines)}</span>
      </h4>
      <p className={styles.text}>
        {`第${c.cancelledVersionNumber}版のときに取消　区分：${c.cause === null ? '不明' : causeLabels[c.cause]}`}
      </p>
      <p className={styles.written}>取消の理由：{c.reason}</p>
      <div className={styles.ops}>
        <Button className={styles.small} aria-expanded={open} onClick={() => setOpen((o) => !o)}>
          {open ? '取消した内容を閉じる' : '取消した内容を開く'}
        </Button>
        <VersionsButton open={versionsOpen} onToggle={() => setVersionsOpen((o) => !o)} />
      </div>
      {open && (
        <div className={styles.stage}>
          <p className={styles.warning}>取消した処方の中身です。今の処方ではありません。</p>
          <p className={styles.text}>{dispensingText(rx.dispensing)}</p>
          <RxLines lines={rx.lines} />
        </div>
      )}
      {versionsOpen && <Versions prescriptionId={rx.prescriptionId} read={readVersions} />}
    </article>
  )
}

export function VersionsButton({ open, onToggle, ref }: { open: boolean; onToggle: () => void; ref?: Ref<HTMLButtonElement> }) {
  return (
    <Button ref={ref} className={styles.small} aria-expanded={open} onClick={onToggle}>
      {open ? '古い版を閉じる' : '古い版を見る'}
    </Button>
  )
}

type VersionsView = { phase: 'loading' } | { phase: 'failed' } | { phase: 'refused'; why: VersionsRefused } | { phase: 'ok'; data: RxVersions }

/** 版の一覧（新しい順）。カードの中に開く。離れた後に届いた応答は捨てる（PU-10）。place は参照の面だけが渡す（読めない・替わったときの知らせを見出しの下に出す）。 */
export function Versions({ prescriptionId, read, words = paneWords, place }: { prescriptionId: string; read: ReadVersions; words?: VersionWords; place?: VersionsPlace }) {
  const [view, setView] = useState<VersionsView>({ phase: 'loading' })
  const [round, setRound] = useState(0)
  const [opened, setOpened] = useState<readonly number[]>([])
  useEffect(() => {
    let live = true
    void read(prescriptionId).then((data) => {
      if (live) setView(data === null ? { phase: 'failed' } : 'refused' in data ? { phase: 'refused', why: data } : { phase: 'ok', data })
    })
    return () => {
      live = false
    }
  }, [prescriptionId, read, round])
  // 一覧はカードの下の端に開くので、いちばん新しい版の行が見えるまで面を送る（開いたことに気づけるように）
  const newest = useRef<HTMLLIElement>(null)
  useEffect(() => {
    if (view.phase === 'ok') newest.current?.scrollIntoView?.({ block: 'nearest' })
  }, [view.phase])
  if (view.phase === 'loading') {
    const loading = <p role="status">版を読み込んでいます…</p>
    // 知らせの［読み直す］を押した後は、知らせのあった所に出す
    return place !== undefined && round > 0 ? <AtHead key="loading" place={place}>{loading}</AtHead> : loading
  }
  if (view.phase === 'refused' && view.why.refused === 'changed') {
    const changed = <Notice kind="warning">{view.why.text}</Notice>
    if (place === undefined) return changed
    return (
      <TroubleAtHead key="changed" place={place} busy={place.rereading} onReread={place.rereadAll}>
        {changed}
      </TroubleAtHead>
    )
  }
  if (view.phase !== 'ok') {
    const again = () => {
      setView({ phase: 'loading' })
      setRound((n) => n + 1)
    }
    const text =
      view.phase === 'refused' ? <p className={styles.text}>{view.why.text}</p> : <Notice kind="error">古い版を読み込めませんでした。［読み直す］を押してください（古い版がないという意味ではありません）。</Notice>
    if (place !== undefined)
      return (
        <TroubleAtHead key="failed" place={place} onReread={again}>
          {text}
        </TroubleAtHead>
      )
    return (
      <div className={styles.stage}>
        {text}
        <div className={styles.ops}>
          <Button className={styles.small} onClick={again}>
            読み直す
          </Button>
        </div>
      </div>
    )
  }
  const { versions, cancellation } = view.data
  const latest = Math.max(...versions.map((v) => v.versionNumber))
  return (
    <ul className={styles.versions} aria-label="版の一覧（新しい順）">
      {[...versions]
        .sort((a, b) => b.versionNumber - a.versionNumber)
        .map((v, i) => {
          const old = v.versionNumber < latest
          const shown = opened.includes(v.versionNumber)
          return (
            <li key={v.versionId} ref={i === 0 ? newest : undefined} className={styles.stage}>
              <div className={styles.head}>
                <strong>第{v.versionNumber}版</strong>
                {old ? (
                  <StateLabel kind="superseded">{`訂正済み（第${v.versionNumber + 1}版に置き換え）`}</StateLabel>
                ) : cancellation !== null ? (
                  <StateLabel kind="voided">{`取消（${whoWhen(cancellation.cancelledBy, cancellation.cancelledAt)}）`}</StateLabel>
                ) : (
                  <StateLabel kind="confirmed">{words.latestMark}</StateLabel>
                )}
                <span>確定：{whoWhen(v.finalizedBy, v.finalizedAt)}</span>
                <Button
                  className={styles.small}
                  aria-expanded={shown}
                  onClick={() => setOpened((o) => (shown ? o.filter((n) => n !== v.versionNumber) : [...o, v.versionNumber]))}
                >
                  {`第${v.versionNumber}版の中身を${shown ? '閉じる' : '開く'}`}
                </Button>
              </div>
              {v.correctionReason !== null && <p className={styles.written}>訂正の理由：{v.correctionReason}</p>}
              {shown && (
                <>
                  {old && <p className={styles.warning}>{words.oldContent(v.versionNumber, latest)}</p>}
                  {!old && cancellation !== null && <p className={styles.warning}>取消した処方の中身です。今の処方ではありません。</p>}
                  <p className={styles.text}>{dispensingText(v.dispensing)}</p>
                  <RxLines lines={v.lines} />
                </>
              )}
            </li>
          )
        })}
    </ul>
  )
}
