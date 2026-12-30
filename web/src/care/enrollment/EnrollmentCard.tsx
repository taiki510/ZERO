// 基本情報（画面C）の札「継続管理」（docs/specs/care-enrollment.md 11.3・11.7）。
// - 連携元が本体（種類 zero）のときだけ出す。ほかでは札ごと出さず、台帳も患者も引かない（EN-19）
// - 読みは「読んだ回」の印を持ち、最後に頼んだ読みの応答だけを当てる。札は患者を開いた回ごとに作り直されるので、前の患者の応答は当たらない
// - 自動では読み直さない（読むたびに閲覧の記録が残る）。読むのは、開いたとき・［読み直す］・基本情報を読み直したとき・窓を閉じたとき
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { useHasPermission } from '../../auth/permissions'
import { UnauthorizedError } from '../../auth/session'
import { ForbiddenError, type PatientDetail } from '../../patients/api'
import { useFailureText } from '../../patients/env'
import { Button, formatDateOf, formatDateTime, formatTime, Mark, Notice, Panel, StateLabel, ZeroLook } from '../../ui'
import { fetchConditions, fetchLedger, type LedgerEntry, type PatientKey } from '../api'
import { staffText } from '../text'
import { EndEnrollmentDialog, type EndResult } from './EndEnrollmentDialog'
import { EnrollDialog, type CardNotice, type EnrollClosed } from './EnrollDialog'
import styles from './Enrollment.module.css'
import { attentionOf, bareNumber, endReasonLabel, historyStaff, identityOf, NOT_CONFIRMED_TEXT, primaryText, reenrollHint, UNKNOWN_RESULT } from './enrollmentText'
import { PatientIdentity } from './PatientIdentity'
import { PrimaryStaffDialog } from './PrimaryStaffDialog'

const PERM_READ = 'care.task.read'
const PERM_MANAGE = 'care.enrollment.manage'

type Loaded = { kind: 'failed' } | { kind: 'none' } | { kind: 'ok'; patientKey: PatientKey; entries: readonly LedgerEntry[] }
type State = Loaded | { kind: 'loading' }
type Open = null | { kind: 'enroll'; byPointer: boolean } | { kind: 'end' | 'primary'; entry: LedgerEntry }
type Which = 'enroll' | 'end' | 'primary'

const LOADING: State = { kind: 'loading' }

const unchangedText: Record<Exclude<EndResult, 'ended'>, CardNotice> = {
  'version-conflict': { kind: 'warning', text: '台帳の登録が、開いた後に変わりました。何も変えていません。今の内容を確かめて、もう一度押してください。' },
  'enrollment-ended': { kind: 'warning', text: '台帳の登録は、すでに終わっています。何も変えていません。' },
  'patient-mismatch': { kind: 'error', text: '画面の患者と台帳の患者が一致しないため、何も変えていません。' },
}

type Props = {
  detail: PatientDetail
  /** 基本情報と帯2を読み直す（帯2には、自分の訂正でなく「変わっていた」と出す）。 */
  reloadPatient: () => Promise<void>
  /** 台帳の書き込み（登録・主担当の変更・登録の終了）を押せない理由（登録の重複の候補を照らし合わせている間。#1499・HZ-005）。 */
  blockedReason?: string
}

export function EnrollmentCard(props: Props) {
  return useHasPermission(PERM_READ) ? <Card {...props} /> : null
}

function Card({ detail, reloadPatient, blockedReason }: Props) {
  const canManage = useHasPermission(PERM_MANAGE)
  const failureText = useFailureText()
  /** 読みの求め（回）。いまの求めの答えだけを出す（前の求めの台帳を、読み直しの間も出さない）。 */
  const [n, setN] = useState(0)
  const request = useMemo(() => ({ detail, n, patientNumber: detail.patientNumber }), [detail, n])
  const [loaded, setLoaded] = useState<{ request: object; value: Loaded } | null>(null)
  const state: State = loaded !== null && (loaded.request === request || loaded.value.kind === 'none') ? loaded.value : LOADING
  const [notice, setNotice] = useState<CardNotice | null>(null)
  /** 登録できたか分からないまま窓を閉じた。札を読めるまで残す（11.5）。 */
  const [unsure, setUnsure] = useState<string | null>(null)
  const [open, setOpen] = useState<Open>(null)
  const [showHistory, setShowHistory] = useState(false)
  const [showEnded, setShowEnded] = useState(false)
  /** 読み終えた後にフォーカスを戻すボタン（窓を［やめる］で閉じたとき）。 */
  const back = useRef<Which | null>(null)
  const focusInside = useRef(false)
  const box = useRef<HTMLDivElement>(null)
  const noticeBox = useRef<HTMLDivElement>(null)
  const buttons = useRef<Partial<Record<Which, HTMLButtonElement | null>>>({})

  // 開いたときと、基本情報を読み直したとき（detail が替わる）、［読み直す］・窓を閉じたとき（n が進む）に読む。
  // 外れた後・次の読みを始めた後に届いた応答は当てない（患者の切り替え・ロックでは、札ごと外れる）。
  useEffect(() => {
    let current = true
    const settle = (value: Loaded) => {
      if (current) setLoaded({ request, value })
    }
    const load = async (): Promise<Loaded> => {
      const c = await fetchConditions()
      if (!c.ok) return { kind: 'failed' }
      const system = c.value.patientIdentifierSystem
      if (!c.value.sourceConfigured || c.value.sourceKind !== 'zero' || system === null) return { kind: 'none' }
      if (!current) return { kind: 'failed' }
      const patientKey = { system, value: bareNumber(request.patientNumber) }
      const r = await fetchLedger(patientKey)
      if (r.ok && current) setUnsure(null)
      return r.ok ? { kind: 'ok', patientKey, entries: r.value } : { kind: 'failed' }
    }
    load()
      .then(settle)
      .catch((e: unknown) => {
        if (current && (e instanceof UnauthorizedError || e instanceof ForbiddenError)) failureText(e, '')
        settle({ kind: 'failed' })
      })
    return () => {
      current = false
    }
  }, [request, failureText])

  // 操作の後のフォーカス（UI-7-6、CE-8）：知らせがあれば知らせへ、［やめる］なら開いたボタンへ。消えたボタンにあったなら札へ移し、body に落とさない。
  useEffect(() => {
    if (open !== null || !focusInside.current) return
    const which = state.kind === 'ok' ? back.current : null
    if (which !== null) {
      back.current = null
      const button = buttons.current[which]
      if (button != null && !button.disabled) {
        button.focus()
        return
      }
    }
    const active = document.activeElement
    if (active === null || active === document.body) box.current?.focus({ preventScroll: true })
  }, [state, open])
  useEffect(() => {
    if (notice !== null) noticeBox.current?.focus()
  }, [notice])

  const start = (next: Exclude<Open, null>) => {
    setNotice(null)
    setOpen(next)
  }
  const reread = () => {
    setNotice(null)
    setN((v) => v + 1)
  }
  const closed = (result: CardNotice | null, from: Which) => {
    back.current = result === null ? from : null
    setOpen(null)
    setNotice(result)
    setN((v) => v + 1)
  }
  const enrollClosed = (r: EnrollClosed) => {
    if (r.unknown) setUnsure(UNKNOWN_RESULT)
    closed(r.notice, 'enroll')
    // 確かめた値が開いている画面と違ったら、基本情報と帯2も読み直す（古い値を残して次の操作をさせない）
    if (r.patientChanged) void reloadPatient()
  }

  if (state.kind === 'none') return null
  const ledger = state.kind === 'ok' ? state.entries.filter((e) => e.program === 'diabetes') : []
  const active = ledger.find((e) => e.status === 'active') ?? null
  const ended = ledger.filter((e) => e.status === 'ended').toSorted((a, b) => (b.endedAt ?? '').localeCompare(a.endedAt ?? ''))
  const patientKey = state.kind === 'ok' ? state.patientKey : null

  return (
    <ZeroLook>
      <div
        ref={box}
        tabIndex={-1}
        className={styles.card}
        onFocusCapture={() => {
          focusInside.current = true
        }}
        onBlurCapture={(e) => {
          if (e.relatedTarget instanceof Node && box.current?.contains(e.relatedTarget) === false && open === null) focusInside.current = false
        }}
      >
        <Panel
          title="継続管理"
          variant="card"
          actions={
            state.kind === 'ok' && active === null && canManage ? (
              <Button
                ref={(el) => {
                  buttons.current.enroll = el
                }}
                disabled={blockedReason !== undefined}
                disabledReason={blockedReason}
                onClick={(e) => start({ kind: 'enroll', byPointer: e.detail > 0 })}
              >
                確かめて台帳に登録する
              </Button>
            ) : undefined
          }
        >
          {notice !== null && (
            <div ref={noticeBox} tabIndex={-1}>
              <Notice kind={notice.kind}>{notice.text}</Notice>
            </div>
          )}
          {unsure !== null && <Notice kind="warning">{unsure}</Notice>}
          {state.kind === 'loading' && <p role="status">継続管理の台帳を読み込んでいます…</p>}
          {state.kind === 'failed' && (
            <Notice kind="error">
              継続管理の台帳を読み込めませんでした。登録があるかどうかは分かりません。 <Button onClick={reread}>読み直す</Button>
            </Notice>
          )}
          {state.kind === 'ok' && active === null && (
            <>
              <p className={styles.line}>
                <span>
                  糖尿病の台帳：<StateLabel kind="plain">登録なし</StateLabel>
                </span>
                {ended.length > 0 && <span>今は継続管理の対象ではありません。</span>}
              </p>
              {!canManage && <p className={styles.sub}>台帳に登録するのは医師・看護師です。</p>}
              {ended.length > 0 && reenrollHint(ended[0]) && (
                <Notice kind="warning">
                  終えた登録のときの生年月日は、今の生年月日と違います。生年月日の訂正のために終えたのなら、登録し直してください。分からなければ、終えた職員に確かめてください。
                </Notice>
              )}
              {(showEnded ? ended : ended.slice(0, 1)).map((e) => (
                <EndedEntry key={e.enrollmentId} entry={e} />
              ))}
              {ended.length > 1 && (
                <Button variant="quiet" aria-expanded={showEnded} onClick={() => setShowEnded((v) => !v)}>
                  {showEnded ? 'いちばん新しい登録だけを見る' : `終えた登録をすべて見る（${ended.length}件）`}
                </Button>
              )}
            </>
          )}
          {active !== null && (
            <ActiveEntry entry={active} canManage={canManage} showHistory={showHistory} onToggleHistory={() => setShowHistory((v) => !v)} onReread={reread}>
              {canManage && (
                <div className={styles.acts}>
                  <Button
                    ref={(el) => {
                      buttons.current.primary = el
                    }}
                    disabled={blockedReason !== undefined}
                    disabledReason={blockedReason}
                    onClick={() => start({ kind: 'primary', entry: active })}
                  >
                    主担当を変える
                  </Button>
                  <span className={styles.spacer} />
                  <Button
                    ref={(el) => {
                      buttons.current.end = el
                    }}
                    variant="heavy"
                    disabled={blockedReason !== undefined}
                    disabledReason={blockedReason}
                    onClick={() => start({ kind: 'end', entry: active })}
                  >
                    登録を終える
                  </Button>
                </div>
              )}
            </ActiveEntry>
          )}
        </Panel>
        {open?.kind === 'enroll' && patientKey !== null && <EnrollDialog detail={detail} patientKey={patientKey} openedByPointer={open.byPointer} onClose={enrollClosed} />}
        {open?.kind === 'primary' && patientKey !== null && (
          <PrimaryStaffDialog
            detail={detail}
            patientKey={patientKey}
            entry={open.entry}
            onCancel={() => closed(null, 'primary')}
            onDone={(r) => closed(r === 'changed' ? { kind: 'done', text: `主担当を変えました（${formatNow()}）。` } : unchangedText[r], 'primary')}
          />
        )}
        {open?.kind === 'end' && patientKey !== null && (
          <EndEnrollmentDialog
            target={{ enrollmentId: open.entry.enrollmentId, version: open.entry.version, patientKey, openTasks: open.entry.openTasks }}
            identity={<PatientIdentity value={identityOf(detail)} />}
            facts={
              <>
                <dt>登録</dt>
                <dd>
                  <span className={styles.number}>{formatDateTime(open.entry.startedAt)}</span>　{staffText(open.entry.startedBy)}
                </dd>
                <dt>主担当</dt>
                <dd>{primaryText(open.entry.primaryStaff)}</dd>
              </>
            }
            warning={
              open.entry.currentSourceState === 'identity_mismatch'
                ? '登録のときの生年月日が、今の生年月日と違います。基本情報の「変更・訂正の履歴」に、登録した後の生年月日の訂正がなければ、この登録は別の患者のものだったおそれがあります。'
                : undefined
            }
            otherNote="（メモ必須。間違えて登録したときも、ここを選んでメモに書く）"
            unknownText="終えられたか分かりません。［やめる］を押して、今の内容を確かめてください。"
            onThrown={(e) => {
              if (!(e instanceof UnauthorizedError) && !(e instanceof ForbiddenError)) return null
              return failureText(e, '')
            }}
            onCancel={() => closed(null, 'end')}
            onDone={(r) => closed(r === 'ended' ? { kind: 'done', text: `台帳の登録を終えました（${formatNow()}）。` } : unchangedText[r], 'end')}
          />
        )}
      </div>
    </ZeroLook>
  )
}

const formatNow = () => formatTime(Date.now())

function ActiveEntry({ entry, canManage, showHistory, onToggleHistory, onReread, children }: { entry: LedgerEntry; canManage: boolean; showHistory: boolean; onToggleHistory: () => void; onReread: () => void; children: ReactNode }) {
  const attention = attentionOf(entry, canManage)
  const changes = entry.primaryStaffChanges.toSorted((a, b) => b.enrollmentVersion - a.enrollmentVersion)
  const primary = entry.primaryStaff
  return (
    <>
      <p className={styles.line}>
        <span>
          糖尿病の台帳：<StateLabel kind="confirmed">登録あり</StateLabel>
        </span>
        {attention.mark && <Mark kind="caution">台帳の要確認</Mark>}
      </p>
      {attention.notConfirmed && (
        <Notice kind="warning">
          {NOT_CONFIRMED_TEXT} <Button onClick={onReread}>読み直す</Button>
        </Notice>
      )}
      {attention.text !== null && <Notice kind="warning">{attention.text}</Notice>}
      <dl className={styles.facts}>
        <dt>登録</dt>
        <dd>
          <span className={styles.number}>{formatDateTime(entry.startedAt)}</span>　{staffText(entry.startedBy)}
        </dd>
        <dt>主担当</dt>
        <dd>
          <span className={styles.line}>
            <span>{primaryText(primary)}</span>
            {primary !== null && !primary.valid && <Mark kind="neutral">主担当が無効</Mark>}
            {changes.length > 0 && (
              <Button variant="quiet" aria-expanded={showHistory} onClick={onToggleHistory}>
                {`主担当の履歴（${changes.length}件）`}
              </Button>
            )}
          </span>
          {primary !== null && !primary.valid && <p className={styles.sub}>この後の抽出でできる作業は、担当なしになります。</p>}
          {changes.length === 0 && <p className={styles.sub}>主担当の履歴：この登録には残っていません。</p>}
          {showHistory && changes.length > 0 && (
            <ul className={styles.history} aria-label="主担当の履歴">
              {changes.map((c) => (
                <li key={c.enrollmentVersion}>
                  <span className={styles.number}>{formatDateTime(c.changedAt)}</span>　{c.enrollmentVersion === 1 ? `登録のとき：${historyStaff(c.to)}` : `${historyStaff(c.from)} → ${historyStaff(c.to)}`}　（変えた職員：{staffText(c.changedBy)}）
                </li>
              ))}
              {!changes.some((c) => c.enrollmentVersion === 1) && <li>これより前の履歴は残っていません。</li>}
            </ul>
          )}
        </dd>
      </dl>
      {children}
    </>
  )
}

function EndedEntry({ entry: e }: { entry: LedgerEntry }) {
  return (
    <p>
      <StateLabel kind="voided">終えた登録</StateLabel> {formatDateOf(e.startedAt)} 〜 {e.endedAt === null ? '不明' : formatDateOf(e.endedAt)}　理由：{endReasonLabel(e.endReason)}　{staffText(e.endedBy)}
      {e.endNote !== null && e.endNote !== '' && (
        <>
          <br />
          メモ：{e.endNote}
        </>
      )}
      {e.endNoteWithheld && (
        <>
          <br />
          <span className={styles.sub}>メモは出していません（登録したときと同じ患者だと確かめられないため）</span>
        </>
      )}
    </p>
  )
}
