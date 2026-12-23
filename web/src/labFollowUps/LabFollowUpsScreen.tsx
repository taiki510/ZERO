// 開いている患者の「結果への対応」（LF2。docs/specs/lab-result-followups.md 13.2・13.4 の1）。7.2 で指示の並びを読み、選んだ指示を詳細（LabFollowUpDetail）に出す。
// 対応待ちの一覧（LF1）から開いたときは、選んだ行の指示（initialFollowUpId）を最初から開く。ほかの指示の詳細を先に読まない（HZ-570）。
// 指示の並びの応答も、先頭の patientId を開いている患者と照らし、違う応答・患者を切り替える前に頼んだ遅れた応答は捨てる（FS-1・FS-2）。
import { useCallback, useEffect, useRef, useState } from 'react'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Button, Notice, formatDateTime } from '../ui'
import { getPatientFollowUps, type FollowUpSummary } from './api'
import { LabFollowUpDetail } from './LabFollowUpDetail'
import styles from './LabFollowUpDetail.module.css'
import { followUpStateText } from './state'

type Load = { kind: 'loading' } | { kind: 'failed' } | { kind: 'ok'; items: readonly FollowUpSummary[] }

const isOpen = (s: FollowUpSummary) => s.state === 'pending' || s.state === 'unreached'

type Props = {
  patient: PatientDetail
  session: Session
  accessReason?: string | null
  /** 最初に開く指示（一覧の行・知らせから開いたとき）。この患者の指示の並びになければ、ほかの指示を代わりに開かずに知らせる。 */
  initialFollowUpId?: string | null
  /** 記録した後（左の列の対応待ちの件数を読み直す）。 */
  onRecorded?: () => void
}

export function LabFollowUpsScreen(props: Props) {
  const { initialFollowUpId = null } = props
  // 一覧の操作でここを開くと、押したボタンは一覧ごと消える。フォーカスがページの外（body）に落ちていたら、この画面に置く（UI-7-6）
  const rootRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (initialFollowUpId !== null && (document.activeElement === null || document.activeElement === document.body)) rootRef.current?.focus()
  }, [initialFollowUpId])
  return (
    <div ref={rootRef} tabIndex={-1} role="group" aria-label="結果への対応">
      <FollowUpsOfPatient {...props} />
    </div>
  )
}

function FollowUpsOfPatient({ patient, session, accessReason = null, initialFollowUpId = null, onRecorded }: Props) {
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const [selected, setSelected] = useState<string | null>(initialFollowUpId)
  const [missing, setMissing] = useState(false)
  const [showClosed, setShowClosed] = useState(false)
  const round = useRef(0)

  const read = useCallback(async () => {
    const mine = ++round.current
    const r = await getPatientFollowUps(patient.patientId, accessReason).catch(() => null)
    if (mine !== round.current) return
    if (r === null || !r.ok || r.value.patientId !== patient.patientId) {
      setLoad({ kind: 'failed' })
      return
    }
    // 開いたものを先に、閉じたものは後に（13.4 の1）
    const items = [...r.value.items].sort((a, b) => Number(isOpen(b)) - Number(isOpen(a)))
    setLoad({ kind: 'ok', items })
    const notFound = initialFollowUpId !== null && !items.some((i) => i.followUpId === initialFollowUpId)
    setMissing(notFound)
    setSelected((current) => (current !== null && items.some((i) => i.followUpId === current) ? current : notFound ? null : (items[0]?.followUpId ?? null)))
  }, [patient.patientId, accessReason, initialFollowUpId])

  useEffect(() => {
    const gen = round
    void (async () => {
      await read()
    })()
    return () => {
      gen.current++
    }
  }, [read])

  if (load.kind === 'loading') return <p role="status">結果への対応を読み込んでいます…</p>
  if (load.kind === 'failed') return <Notice kind="error">結果への対応を読み込めませんでした。通信を確かめて、読み直してください。</Notice>
  if (load.items.length === 0) return <p>この患者への対応の指示はありません。</p>

  const shown = load.items.filter((i) => showClosed || isOpen(i) || i.followUpId === selected)
  const closedCount = load.items.filter((i) => !isOpen(i)).length
  return (
    <div className={styles.screen}>
      {missing && selected === null && <Notice kind="warning">一覧で選んだ対応は、この患者の対応の並びにありません。対応待ちの一覧を読み直してください。</Notice>}
      {load.items.length > 1 && (
        <nav aria-label="指示の並び">
          <ul className={styles.records}>
            {shown.map((i) => (
              <li key={i.followUpId}>
                <Button variant={i.followUpId === selected ? 'primary' : 'quiet'} aria-current={i.followUpId === selected ? 'true' : undefined} onClick={() => setSelected(i.followUpId)}>
                  {`${i.name}　${followUpStateText(i.state, i.linkUnlinked)}　指示 ${formatDateTime(i.instructedAt)}`}
                </Button>
              </li>
            ))}
          </ul>
          {!showClosed && closedCount > 0 && <Button onClick={() => setShowClosed(true)}>閉じたものを表示</Button>}
        </nav>
      )}
      {selected !== null && (
        <LabFollowUpDetail key={selected} patient={patient} session={session} followUpId={selected} accessReason={accessReason} onChanged={() => {
            void read()
            onRecorded?.()
          }} />
      )}
    </div>
  )
}
