// 開いている患者の「結果への対応」（LF2。docs/specs/lab-result-followups.md 13.2・13.4 の1）。7.2 で指示の並びを読み、選んだ指示を詳細（LabFollowUpDetail）に出す。
// 対応待ちの一覧（LF1）から開いたときは、選んだ行の指示（initialFollowUpId）を最初から開く。ほかの指示の詳細を先に読まない（HZ-570）。
// 器は画面の設計（#1415）：見出しの行と指示の並びを固定し、どの状態でも同じ見出しの行を出す。種類・状態・［指示を取り下げる］は、詳細が見出しの行の中（slot）に描く。
// 見出しの行の高さは、どの指示を選んでも変えない（HeadRoom）。
// 指示の並びの応答も、先頭の patientId を開いている患者と照らし、違う応答・患者を切り替える前に頼んだ遅れた応答は捨てる（FS-1・FS-2）。
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import frame from '../patients/PatientFrame.module.css'
import { Button, Notice, ZeroLook, formatDateTime } from '../ui'
import { getPatientFollowUps, type FollowUpSummary } from './api'
import { draftDirt, type AttemptDraft } from './attemptDraft'
import { BackToList, FollowUpTitle, LabFollowUpDetail } from './LabFollowUpDetail'
import styles from './LabFollowUpDetail.module.css'
import { followUpStateText } from './state'

/**
 * 見出しの行の、種類・状態・［指示を取り下げる］の場所を、見えない形で先に取る。見出しの行の段数（下の指示の並びの上端）は、開いている患者と職種だけで決まり、
 * どの指示を選んでも、読み込み中・失敗でも変わらない（2度押しの2回目が、動いた並びの別の指示に当たらない。HZ-570・UI-5-6）。
 * - 開いた指示の状態は、選んだまま「対応待ち」から「連絡がつかず残す」に替わるので、どの指示も長いほうで取る（記録した後も動かさない）。それより長いのは、結び付けの取消の後の状態だけ。
 * - 文字は CSS で描く（data-text）。画面の文字として探せる所・読み上げに、選んでいない指示の種類や状態を出さない。
 */
function HeadRoom({ items, canWithdraw }: { items: readonly FollowUpSummary[]; canWithdraw: boolean }) {
  const longest = followUpStateText('unreached', false)
  const rooms = new Map<string, { name: string; state: string; withdraw: boolean }>()
  for (const i of items) {
    rooms.set(`open:${i.name}`, { name: i.name, state: longest, withdraw: canWithdraw })
    if (isOpen(i) && !i.linkUnlinked) continue
    const state = followUpStateText(i.state, i.linkUnlinked)
    rooms.set(`${state}:${i.name}`, { name: i.name, state, withdraw: false })
  }
  return [...rooms].map(([key, room]) => (
    <div key={key} aria-hidden="true" data-head-room className={`${styles.slot} ${styles.room}`}>
      <span data-text={room.name} />
      <span data-text={room.state} className={styles.roomState} />
      {room.withdraw && (
        <Button variant="quiet" tabIndex={-1} className={styles.withdraw}>
          <span data-text="指示を取り下げる" />
        </Button>
      )}
    </div>
  ))
}

/** 書きかけがない（患者を切り替えた直後を含む）。 */
const noDrafts: ReadonlyMap<string, AttemptDraft> = new Map()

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
  /** 連絡の試みの書きかけがあるか（画面を離れる前の確かめに使う。UI-3-8）。unknown は、記録できたか分からない送信がある。 */
  onDirtyChange?: (dirty: 'input' | 'unknown' | false) => void
  /** ［対応待ちの一覧に戻る］。 */
  onBackToList?: () => void
  /** ［この報告の結果を開く］（検査結果の画面を読める職種だけ）。 */
  onOpenReport?: (reportId: string) => void
}

export function LabFollowUpsScreen(props: Props) {
  const { initialFollowUpId = null } = props
  // 一覧の操作でここを開くと、押したボタンは一覧ごと消える。フォーカスがページの外（body）に落ちていたら、この画面に置く（UI-7-6）
  const rootRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (initialFollowUpId !== null && (document.activeElement === null || document.activeElement === document.body)) rootRef.current?.focus()
  }, [initialFollowUpId])
  return (
    <div ref={rootRef} tabIndex={-1} role="group" aria-label="結果への対応" className={frame.screen}>
      <FollowUpsOfPatient {...props} />
    </div>
  )
}

function FollowUpsOfPatient({ patient, session, accessReason = null, initialFollowUpId = null, onRecorded, onDirtyChange, onBackToList, onOpenReport }: Props) {
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const [selected, setSelected] = useState<string | null>(initialFollowUpId)
  const [missing, setMissing] = useState(false)
  const [showClosed, setShowClosed] = useState(false)
  const round = useRef(0)
  /** 連絡の試みの書きかけ（指示の ID ごと。別の指示を見て戻っても残し、別の指示には移さない。HZ-570）。患者が変わったら捨てる。 */
  const [drafts, setDrafts] = useState<{ patientId: string; of: ReadonlyMap<string, AttemptDraft> }>({ patientId: patient.patientId, of: new Map() })
  const mine = drafts.patientId === patient.patientId ? drafts.of : noDrafts
  const keepDraft = (patientId: string, followUpId: string, d: AttemptDraft | null) =>
    setDrafts((cur) => {
      if (cur.patientId !== patientId && patientId !== patient.patientId) return cur
      const of = new Map(cur.patientId === patientId ? cur.of : [])
      if (d === null) of.delete(followUpId)
      else of.set(followUpId, d)
      return { patientId, of }
    })
  const dirts = [...mine.values()].map(draftDirt)
  const dirty = dirts.includes('unknown') ? 'unknown' : dirts.includes('input') ? 'input' : false
  useEffect(() => {
    onDirtyChange?.(dirty)
  }, [dirty, onDirtyChange])
  useEffect(() => () => onDirtyChange?.(false), [onDirtyChange])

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

  // 見出しの行：どの状態でも同じものを出し、指示を選び直しても作り直さない
  const titleRef = useRef<HTMLHeadingElement>(null)
  const backRef = useRef<HTMLButtonElement>(null)
  const [slot, setSlot] = useState<HTMLElement | null>(null)

  // 並びを読めなかった後の［読み直す］：読めると、押したボタンは知らせごと消える。フォーカスがページの外（body）に落ちていたら、見出しへ移す（UI-7-6）
  const readAgainAsked = useRef(false)
  useLayoutEffect(() => {
    if (!readAgainAsked.current) return
    readAgainAsked.current = false
    if (document.activeElement === null || document.activeElement === document.body) titleRef.current?.focus()
  }, [load])

  // 並びが長いとき、選んでいる指示を並びの中の見える位置に置く（一覧の行から、並びの後ろの指示を開いたとき）
  const selectedRef = useRef<HTMLLIElement>(null)
  useEffect(() => {
    selectedRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [selected, load.kind])

  const items = load.kind === 'ok' ? load.items : []
  // 一度並びに出した指示は、閉じても、別の指示を選んでも、この画面を開いている間は消さない：行が消えると、下まで送った並びが戻って残りの行がずれ、2度押しの2回目が別の指示に当たる（HZ-570）
  const [everShown, setEverShown] = useState<ReadonlySet<string>>(new Set())
  const shown = items.filter((i) => showClosed || isOpen(i) || i.followUpId === selected || everShown.has(i.followUpId))
  if (shown.some((i) => !everShown.has(i.followUpId))) setEverShown(new Set([...everShown, ...shown.map((i) => i.followUpId)]))
  return (
    <ZeroLook>
      <div className={`${frame.head} ${styles.headRow}`}>
        <FollowUpTitle ref={titleRef} patient={patient} />
        <div className={styles.headDetail}>
          <div ref={setSlot} className={styles.slot} />
          <HeadRoom items={items} canWithdraw={session.permissions.includes('lab_result.confirm')} />
        </div>
        {onBackToList !== undefined && <BackToList ref={backRef} onClick={onBackToList} />}
      </div>
      {items.length > 1 && (
        <nav aria-label="指示の並び" className={styles.orders}>
          <div className={styles.orderPane}>
            <ul className={styles.orderList}>
              {shown.map((i) => (
                <li key={i.followUpId} ref={i.followUpId === selected ? selectedRef : undefined}>
                  <Button variant={i.followUpId === selected ? 'primary' : 'quiet'} aria-current={i.followUpId === selected ? 'true' : undefined} onClick={() => setSelected(i.followUpId)}>
                    {`${i.name}　${followUpStateText(i.state, i.linkUnlinked)}　指示 ${formatDateTime(i.instructedAt)}${mine.has(i.followUpId) ? '　書きかけあり' : ''}`}
                  </Button>
                </li>
              ))}
              {/* まだ出していない閉じた指示があるときだけ。押しても何も増えないボタンを残さない */}
              {shown.length < items.length && (
                <li>
                  <Button onClick={() => setShowClosed(true)}>閉じたものを表示</Button>
                </li>
              )}
            </ul>
          </div>
          {/* 並びの中を送っても動かない所に置く。5件目からは並びの下に隠れるので、件数で気づかせる（HZ-574） */}
          <p className={styles.orderCount}>開いている指示 {items.filter(isOpen).length}件</p>
        </nav>
      )}
      {load.kind === 'loading' && (
        <div className={styles.message}>
          <p role="status" className={styles.text}>
            結果への対応を読み込んでいます…
          </p>
        </div>
      )}
      {load.kind === 'failed' && (
        <div className={styles.message}>
          <Notice kind="error">結果への対応を読み込めませんでした。通信を確かめて、読み直してください。</Notice>
          <div className={styles.row}>
            <Button
              onClick={() => {
                readAgainAsked.current = true
                void read()
              }}
            >
              読み直す
            </Button>
          </div>
        </div>
      )}
      {load.kind === 'ok' && items.length === 0 && (
        <div className={styles.message}>
          <p className={styles.text}>この患者への対応の指示はありません。</p>
        </div>
      )}
      {items.length > 0 && missing && selected === null && (
        <div className={styles.message}>
          <Notice kind="warning">一覧で選んだ対応は、この患者の対応の並びにありません。対応待ちの一覧を読み直してください。</Notice>
        </div>
      )}
      {items.length > 0 && selected !== null && (
        <LabFollowUpDetail
          key={`${patient.patientId}:${selected}`}
          patient={patient}
          session={session}
          followUpId={selected}
          accessReason={accessReason}
          draft={mine.get(selected) ?? null}
          onDraft={(d) => keepDraft(patient.patientId, selected, d)}
          head={{ slot, titleRef, backRef }}
          onOpenReport={onOpenReport}
          onChanged={() => {
            void read()
            onRecorded?.()
          }}
        />
      )}
    </ZeroLook>
  )
}
