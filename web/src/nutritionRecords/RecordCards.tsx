// 確定した栄養指導の記録の札（docs/specs/nutrition-records.md 15.7）。自分の記録だけに［訂正する］［取消にする］を出す（許可はサーバーが決める）。
// 取消した記録の中身は、開くまで画面のどこにも作らない（前書きの7。HZ-516）。
import { useState } from 'react'
import type { PatientDetail } from '../patients/api'
import { VersionsPanel } from '../records/CorrectionParts'
import { Button, formatDateTime, StateLabel } from '../ui'
import type { FinalizedRecord, MyDraft } from './api'
import styles from './nutrition.module.css'
import { RecordFacts, SoapList } from './RecordParts'
import { isMine, sortCards, staffName } from './text'

type Props = {
  patient: PatientDetail
  accessReason: string | null
  records: readonly FinalizedRecord[]
  myDrafts: readonly MyDraft[]
  myName: string
  now: string
  /** 書く操作を出してよいか（取消した受付では出さない）。 */
  writable: boolean
  busy: boolean
  showsVoided: boolean
  onCorrect: (r: FinalizedRecord) => void
  onVoid: (r: FinalizedRecord) => void
  onOpenCorrection: (r: FinalizedRecord) => void
}

export function RecordCards(p: Props) {
  const live = sortCards(
    p.records.filter((r) => r.voiding === null),
    p.myName,
  )
  const voided = sortCards(
    p.records.filter((r) => r.voiding !== null),
    p.myName,
  )
  return (
    <div className={styles.pad}>
      {live.map((r) => (
        <LiveCard key={r.recordId} {...p} record={r} />
      ))}
      {live.length === 0 && <p>取消していない記録はありません。</p>}
      {p.showsVoided && voided.map((r) => <VoidedCard key={r.recordId} {...p} record={r} />)}
    </div>
  )
}

function LiveCard({ record: r, ...p }: Props & { record: FinalizedRecord }) {
  const [versionsOpen, setVersionsOpen] = useState(false)
  const mine = isMine(r, p.myName)
  const state = r.versionNumber >= 2 ? `訂正あり（第${r.versionNumber}版）` : '確定'
  const correcting = p.myDrafts.some((d) => d.recordId === r.recordId)
  return (
    <article className={styles.card} aria-label={`栄養指導の記録　${state}　${staffName(r.author)}`} data-record-id={r.recordId}>
      <div className={styles.cardHead}>
        <h2 tabIndex={-1} data-focus={`card:${r.recordId}`}>
          {r.versionNumber >= 2 ? <StateLabel kind="corrected">{state}</StateLabel> : <StateLabel kind="confirmed" />}
          <span>
            {staffName(r.author)}　{formatDateTime(r.finalizedAt)} 確定
          </span>
        </h2>
        <span className={styles.spacer} />
        <Button variant="quiet" aria-expanded={versionsOpen} onClick={() => setVersionsOpen((o) => !o)}>
          版を見る
        </Button>
        {p.writable && mine && !correcting && (
          <>
            <Button variant="quiet" disabled={p.busy} onClick={() => p.onCorrect(r)}>
              訂正する
            </Button>
            <Button variant="quiet" disabled={p.busy} onClick={() => p.onVoid(r)}>
              取消にする
            </Button>
          </>
        )}
        {p.writable && mine && correcting && (
          <Button disabled={p.busy} onClick={() => p.onOpenCorrection(r)}>
            書きかけの訂正を開く
          </Button>
        )}
      </div>
      {p.writable && mine && correcting && <p>取消にするには、先に訂正をやめてください。</p>}
      {p.writable && !mine && <p className={styles.sub}>訂正・取消は、書いた管理栄養士だけができます。</p>}
      <RecordFacts record={r} request={r.nutritionRequest} now={p.now} />
      <SoapList soap={r} />
      {versionsOpen && <VersionsPanel recordId={r.recordId} patient={p.patient} accessReason={p.accessReason} onClose={() => setVersionsOpen(false)} place="other" />}
    </article>
  )
}

function VoidedCard({ record: r, ...p }: Props & { record: FinalizedRecord }) {
  const [open, setOpen] = useState(false)
  const v = r.voiding
  if (v === null) return null
  return (
    <article className={`${styles.card} ${styles.voided}`} aria-label={`栄養指導の記録　取消　${staffName(r.author)}`} data-record-id={r.recordId}>
      <div className={styles.cardHead}>
        <h2 tabIndex={-1} data-focus={`card:${r.recordId}`}>
          <StateLabel kind="voided" />
          <span>
            {staffName(v.voidedBy)}　{formatDateTime(v.voidedAt)} 取消
          </span>
        </h2>
        <span className={styles.spacer} />
        <Button variant="quiet" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
          {open ? '取消した内容を閉じる' : '取消した内容を見る'}
        </Button>
      </div>
      <p>取消の理由：{v.reason}</p>
      {open && (
        <>
          <RecordFacts record={r} request={r.nutritionRequest} now={p.now} />
          <SoapList soap={r} />
        </>
      )}
    </article>
  )
}
