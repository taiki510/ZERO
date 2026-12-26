// 予診の訂正・取消・版の窓を、画面P（PreinterviewPanel）・過去の記録 H（HistoryScreen）・診察画面 X に結び付ける（docs/specs/preinterview.md 15.2・15.6・15.7。#531）。
// 窓と知らせは画面の側に置く（札は、訂正すると作り直され、H で取消すと消えるため）。
import { useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { useHasPermission } from '../auth/permissions'
import { UnauthorizedError } from '../auth/session'
import type { AccessReason, PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import type { PatientId } from '../patients/patientId'
import { useAlive, useWithReason, type WithReason } from '../prescriptions/slipFlow'
import { fetchEncounter, type EncounterStatus } from '../reception/api'
import { Button, Notice, ZeroLook } from '../ui'
import { fetchPreinterviewVersions, type PreinterviewRow } from './preinterview'
import { CorrectPreinterviewDialog, PreinterviewVersionsDialog, VoidPreinterviewDialog } from './PreinterviewDialogs'
import { isTodays, noticeOf, type EditNoticeText, type EditPlace, type EditTarget, type Outcome } from './preinterviewEdit'
import styles from './usePreinterviewEditing.module.css'
import type { PreinterviewActions } from './PreinterviewView'

/** 札の操作に要るもの。X では editable を付けない（版を読むだけ。15.2）。 */
export type PreinterviewOperations = {
  readonly patient: PatientDetail
  /** ログイン中の職員。分からなければ、訂正・取消を出さない。 */
  readonly myStaffId?: string
  /** 訂正・取消を出す場所（画面P・H）。 */
  readonly editable: boolean
  /** 403 access-reason-required のときに開く理由を選ばせる。選ばなければ null。 */
  readonly askReason?: () => Promise<AccessReason | null>
}

type Options = {
  readonly operations: PreinterviewOperations | undefined
  readonly place: EditPlace
  readonly accessReason: string | null
  /** 並びを読み直す。読めなければ null（失敗の知らせは呼ぶ側の画面が出す）。後の読み直しに追い越されたら、後の結果。 */
  readonly reread: (withReason: WithReason) => Promise<readonly PreinterviewRow[] | null>
}

type Shown = EditNoticeText & { readonly n: number; readonly target: EditTarget; readonly outcome: Outcome; readonly unread: boolean }

const noReason = () => Promise.resolve(null)

export type PreinterviewEditing = {
  /** 札に渡す操作。 */
  readonly actionsOf: (row: PreinterviewRow, patientId: PatientId, encounterId: string) => PreinterviewActions
  /** 並びの上の知らせ。 */
  readonly notice: ReactNode
  /** 開いている窓。 */
  readonly dialog: ReactNode
  readonly withReason: WithReason
}

export function usePreinterviewEditing({ operations, place, accessReason, reread }: Options): PreinterviewEditing {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const full = useHasPermission('preinterview.record')
  const heightWeight = useHasPermission('preinterview.record.height_weight')
  const { withReason, reasonRef } = useWithReason(accessReason as AccessReason | null, operations?.askReason ?? noReason, alive)
  const [opened, setOpened] = useState<{ readonly kind: 'correct' | 'void' | 'versions'; readonly target: EditTarget } | null>(null)
  const [shown, setShown] = useState<Shown | null>(null)
  const [rereading, setRereading] = useState(false)
  const [refreshing, setRefreshing] = useState(false)
  /** 終えた操作の回。読み直しの間に次の操作が終わったら、前の操作の知らせとフォーカスで上書きしない。 */
  const round = useRef(0)
  /** 窓を開くために押したボタン（知らせへフォーカスを移してよいかを見る）。 */
  const pressed = useRef<Element | null>(null)
  const slot = useRef<HTMLDivElement>(null)

  // 知らせが出たら、フォーカスがなくなった（押したボタンが消えた）か、押したボタンに残っているときだけ、知らせへ移す。
  // 読み直しを待つ間に別の窓・欄へ移っていれば、奪わない（UI-7-6、15.6）。
  const n = shown?.n
  useEffect(() => {
    if (n === undefined) return
    const now = document.activeElement
    if (now === null || now === document.body || now === pressed.current) slot.current?.focus()
  }, [n])

  /** 受付の状態（取消の知らせの「予診待ち」の案内。読めなければ null）。 */
  const statusOf = async (target: EditTarget): Promise<EncounterStatus | null> => {
    try {
      const r = await fetchEncounter(target.encounterId, reasonRef.current)
      return r.ok && r.value.encounterId === target.encounterId && r.value.patientId === target.patientId ? r.value.status : null
    } catch (error) {
      if (alive.current && error instanceof UnauthorizedError) env.onUnauthorized()
      return null
    }
  }
  /** 並びに見つからない予診の今の版（H は取消した予診を出さないので、取消されたかを版の読みで確かめる）。 */
  const latestOf = async (target: EditTarget): Promise<PreinterviewRow | null> => {
    try {
      const { row, encounterId, patientId } = target
      const r = await withReason((reason) => fetchPreinterviewVersions(row.preinterviewId, encounterId, patientId, reason))
      if (!r.ok || r.value.patientId !== patientId || r.value.preinterviewId !== row.preinterviewId) return null
      return r.value.versions.reduce<PreinterviewRow | null>((a, b) => (a === null || b.versionNumber > a.versionNumber ? b : a), null)
    } catch (error) {
      if (alive.current && error instanceof UnauthorizedError) env.onUnauthorized()
      return null
    }
  }

  /**
   * 新しい版があると窓で知らせた後に、記録せずに閉じた：札に古い値を残さないよう、並びだけを読み直す（15.6）。
   * 完了の知らせは出さず、フォーカスは押したボタンに残す。読み直せない・取消されていたときだけ知らせる。
   * ほかの操作の回（round）は進めない（先に終えた操作の知らせを、途中で捨てないため）。
   */
  const refresh = async (target: EditTarget, outcome: Outcome): Promise<void> => {
    const from = round.current
    setRefreshing(true)
    const rows = await reread(withReason)
    if (!alive.current) return
    let row = rows?.find((r) => r.preinterviewId === target.row.preinterviewId) ?? null
    if (rows !== null && row === null) row = await latestOf(target)
    if (!alive.current) return
    setRefreshing(false)
    if (from !== round.current) return
    const put = (text: EditNoticeText, unread: boolean) => setShown((c) => ({ ...text, n: Math.min(c?.n ?? 0, 0) - 1, target, outcome, unread }))
    const corrected: EditNoticeText = { kind: 'warning', parts: [{ text: 'この予診は、別の画面で先に訂正されています。' }] }
    if (rows === null) put(corrected, true)
    else if (row !== null && row.voiding !== null) put(noticeOf(target, { kind: 'already-voided' }, { row, encounterStatus: null, place, limited: !full }), false)
    else setShown((c) => (c?.outcome.kind === 'outdated' && c.unread ? { ...c, ...corrected, n: c.n - 1, unread: false } : c)) // ［もう一度読み込む］で読めた
  }

  /** 窓を閉じ、並びを読み直してから、今の状態と照らした知らせを出す（15.6 の「終わったとき」）。 */
  const finish = async (target: EditTarget, outcome: Outcome): Promise<void> => {
    setOpened(null)
    if (outcome.kind === 'close') return
    if (outcome.kind === 'outdated') return refresh(target, outcome)
    const mine = ++round.current
    setShown(null)
    setRereading(true)
    const limited = !full
    const [rows, encounterStatus] = await Promise.all([reread(withReason), outcome.kind === 'voided' && !limited && isTodays(target.row) ? statusOf(target) : null])
    if (!alive.current || mine !== round.current) return
    let row = rows?.find((r) => r.preinterviewId === target.row.preinterviewId) ?? null
    let unread = rows === null
    if (outcome.kind === 'corrected' && !unread && row === null) {
      row = await latestOf(target)
      if (!alive.current || mine !== round.current) return
      unread = row === null
    }
    setRereading(false)
    setShown({ ...noticeOf(target, outcome, { row, encounterStatus, place, limited }), n: mine, target, outcome, unread })
  }

  const actionsOf = (row: PreinterviewRow, patientId: PatientId, encounterId: string): PreinterviewActions => {
    if (operations === undefined) return {}
    const open = (kind: 'correct' | 'void' | 'versions') => () => {
      pressed.current = document.activeElement
      setOpened({ kind, target: { patient: operations.patient, patientId, encounterId, row } })
    }
    const onVersions = row.versionNumber >= 2 || row.voiding !== null ? open('versions') : undefined
    if (!operations.editable || row.voiding !== null || !(full || heightWeight) || operations.myStaffId === undefined) return { onVersions }
    if (row.recordedBy.staffId !== operations.myStaffId) return { onVersions, authorOnly: true }
    return { onVersions, onCorrect: open('correct'), onVoid: open('void') }
  }

  const notice = (
    <div ref={slot} tabIndex={-1} className={styles.slot}>
      <ZeroLook>
        {(rereading || refreshing) && <p role="status">予診を読み直しています…</p>}
        {shown !== null && (
          <Notice kind={shown.kind}>
            {shown.parts.map((p) => (p.strong === true ? <b key={p.text}>{p.text}</b> : <span key={p.text}>{p.text}</span>))}
            {shown.unread && (
              <>
                今の並びを読み込めませんでした。
                <Button variant="quiet" className={styles.retry} onClick={() => void finish(shown.target, shown.outcome)}>
                  もう一度読み込む
                </Button>
              </>
            )}
          </Notice>
        )}
      </ZeroLook>
    </div>
  )
  const Window = opened === null ? null : { correct: CorrectPreinterviewDialog, void: VoidPreinterviewDialog, versions: PreinterviewVersionsDialog }[opened.kind]
  const dialog =
    opened === null || Window === null ? null : (
      <ZeroLook>
        <Window key={`${opened.kind}:${opened.target.row.versionId}`} target={opened.target} limited={!full} withReason={withReason} onClose={(outcome: Outcome) => void finish(opened.target, outcome)} />
      </ZeroLook>
    )
  return { actionsOf, notice, dialog, withReason }
}
