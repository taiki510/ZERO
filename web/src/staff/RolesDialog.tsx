// 職種を変える窓（docs/specs/staff-administration.md 20.6・20.12）。職員の画面（SM2）から開く。
// 対象と版番号の持ち方は、利用の窓（UsageDialog.tsx）と同じ：開いたときの staffId と、押した時点の版番号。
import { useContext, useEffect, useEffectEvent, useRef, useState } from 'react'
import { roleLabel } from '../auth/roles'
import { Button, formatTime } from '../ui'
import { getRolesHistory, putRoles, type StaffList, type StaffRow } from './api'
import { BeforeAfter, Diff, FlashLine, NoApprover, OperationDialog, ReasonField, RolesWarnings, SameName, SubmittedBody, TargetBox, type WindowMessage } from './parts'
import { appliesNow, guardsRoles, inRoleOrder, isKnownRole, otherApprovers, roleOrder, sameRoles, reasonProblem } from './rules'
import styles from './staff.module.css'
import { anotherAdmin, changedFirst, forbiddenText, lastRoles, rolesDiff, rolesLine, stamp, whoSan } from './text'
import type { Finish } from './UsageDialog'
import { StaffEnvContext, useAttempt, useHold, useBusy } from './use'

const uncertain = '職種を変えられたか、確かめられませんでした。'

export function RolesDialog({ opened, openedList, reload, reloadLabel, onFinish, onCancel }: {
  opened: StaffRow
  openedList: StaffList
  reload: () => Promise<StaffList | null>
  reloadLabel: string
  onFinish: Finish
  onCancel: () => void
}) {
  const env = useContext(StaffEnvContext)
  const attempt = useAttempt()
  const [list, setList] = useState(openedList)
  const row = list.staff.find((s) => s.staffId === opened.staffId) ?? opened
  const revision = useRef(opened.rolesRevision)
  // 欄に触るまでは、今の職種をそのまま出す（読み直しで変わっていれば付いていく）。触った後は、選んだものを残す。
  const [chosen, setChosen] = useState<readonly string[] | null>(null)
  const [reason, setReason] = useState('')
  const [message, setMessage] = useState<WindowMessage>(null)
  const { busy, once } = useBusy()
  const next = inRoleOrder(chosen ?? row.roles)
  useHold(reason.trim() !== '' || (chosen !== null && !sameRoles(chosen, row.roles)))
  const readAgain = useEffectEvent(reload)
  useEffect(() => {
    let mine = true
    void readAgain().then((fresh) => {
      if (mine && fresh !== null) setList(fresh)
    })
    return () => {
      mine = false
    }
    // 開いたときに1回だけ読み直す。
  }, [])

  const immediate = appliesNow(list, guardsRoles(row, next))
  const runLabel = immediate ? '職種を変える' : '申請を出す'
  const approvers = otherApprovers(list, row.staffId)
  const seeRequest = (id: string) => <Button onClick={() => env.openChanges(id)}>申請を見る</Button>

  async function settle(before: readonly string[], wanted: readonly string[]) {
    const fresh = await reload()
    const now = fresh?.staff.find((s) => s.staffId === opened.staffId)
    if (fresh === null || now === undefined) {
      setMessage({ kind: 'warning', body: `${uncertain}入力は残っています。［読み直す］を押して確かめてください。`, actions: <Button onClick={() => void once(() => settle(before, wanted))}>読み直す</Button> })
      return
    }
    setList(fresh)
    if (sameRoles(now.roles, wanted)) {
      const history = await attempt(() => getRolesHistory(opened.staffId))
      if (history.kind === 'gone') return
      const last = history.kind === 'ok' ? history.value[0] : undefined
      onFinish({ kind: 'info', body: `${whoSan(now)}の職種は、${rolesLine(now.roles)}です${last === undefined ? '' : `（${stamp(lastRoles(last))}）`}。`, fromDialog: true })
      return
    }
    const pending = now.pendingChanges[0]
    if (pending !== undefined) {
      onFinish({
        kind: 'info',
        body: (
          <FlashLine actions={seeRequest(pending.id)}>
            {whoSan(now)}には、承認待ちの申請があります（{formatTime(pending.requestedAt)} {pending.requester.displayName}）。まだ変わっていません。
          </FlashLine>
        ),
        fromDialog: true,
      })
      return
    }
    const again = sameRoles(now.roles, before) ? `もう一度［${runLabel}］を押してください。` : '今の内容を確かめてください。'
    setMessage({ kind: 'warning', body: `${uncertain}一覧を読み直したところ、今の職種は${rolesLine(now.roles)}です。${again}` })
  }

  async function conflict() {
    const [fresh, history] = await Promise.all([reload(), attempt(() => getRolesHistory(opened.staffId))])
    if (history.kind === 'gone') return
    const now = fresh?.staff.find((s) => s.staffId === opened.staffId)
    const last = history.kind === 'ok' ? history.value[0] : undefined
    if (fresh === null || now === undefined || last === undefined) {
      setMessage({ kind: 'warning', body: 'この職員は、先に変更されています。あなたの操作は行っていません。理由の入力は残っています。［読み直す］を押して確かめてください。', actions: <Button onClick={() => void once(conflict)}>読み直す</Button> })
      return
    }
    setList(fresh)
    revision.current = now.rolesRevision
    setMessage({ kind: 'warning', body: changedFirst(lastRoles(last), env.myUserId, '理由の入力は残っています。今の内容を確かめてください。') })
  }

  async function pendingFound(changeId: string | null) {
    const fresh = await reload()
    if (fresh !== null) setList(fresh)
    const pending = fresh?.staff.find((s) => s.staffId === opened.staffId)?.pendingChanges.find((c) => changeId === null || c.id === changeId)
    const id = pending?.id ?? changeId
    setMessage({
      kind: 'error',
      body: `この職員には、承認待ちの申請があります${pending === undefined ? '' : `（${pending.requester.displayName}、${formatTime(pending.requestedAt)}）`}。あなたの申請は出していません。`,
      actions: id === null ? undefined : seeRequest(id),
    })
  }

  async function run() {
    setMessage(null)
    const [before, wanted] = [row.roles, next]
    const got = await attempt(() => putRoles(opened.staffId, { roles: wanted, reason: reason.trim(), rolesRevision: revision.current }))
    if (got.kind === 'gone') return
    if (got.kind === 'forbidden') return setMessage({ kind: 'error', body: forbiddenText })
    if (got.kind === 'unknown') return settle(before, wanted)
    if (got.kind === 'ok') {
      env.onChanged()
      if (got.value.submitted !== null) return onFinish({ kind: 'info', body: <SubmittedBody submitted={got.value.submitted} list={list} approvers={approvers} />, fromDialog: true })
      const applied = got.value.applied
      return onFinish({ kind: 'done', body: `${whoSan(row)}の職種を変えました（${formatTime(new Date())}）：${rolesLine(before)} → ${rolesLine(applied.roles)}`, fromDialog: true }, applied)
    }
    const { status, type, body, errors } = got.problem
    if (status === 404) return onFinish({ kind: 'error', body: `この職員が見つかりません。［${reloadLabel}］を押してください。`, fromDialog: true })
    if (type === 'revision-mismatch') return conflict()
    if (type === 'change-pending') return pendingFound(typeof body.changeId === 'string' ? body.changeId : null)
    if (type === 'last-admin') return setMessage({ kind: 'error', body: '職種を変えられませんでした。ログインできる管理者が1人もいなくなるためです。先に、別の管理者がログインできるようにしてください。' })
    if (type === 'user-disabled' || type === 'staff-disabled') {
      const fresh = await reload()
      if (fresh !== null) setList(fresh)
      return setMessage({ kind: 'error', body: '無効の職員です。先に、無効から戻してください。' })
    }
    setMessage({ kind: 'error', body: `職種を変えられませんでした。${Object.values(errors)[0] ?? 'もう一度押しても続くときは、管理者に伝えてください。'}` })
  }

  const cannot = blocked()
  function blocked(): string | null {
    if (row.usageStatus === 'disabled') return '無効の職員です。先に、無効から戻してください。'
    if (row.pendingChanges.length > 0) return '承認待ちの申請があるので、職種を変えられません。'
    if (!row.roles.every(isKnownRole)) return 'この画面が知らない職種を持っているので、変えられません。ZERO を動かしている運用者に伝えてください。'
    if (next.length === 0) return '職種を1つ以上選んでください。'
    if (sameRoles(next, row.roles)) return '今の職種と同じです。'
    return reasonProblem(reason, runLabel)
  }

  return (
    <OperationDialog
      title="職種を変える"
      target={
        <>
          <TargetBox row={row} asOf={list.asOf} />
          <SameName staff={list.staff} name={row.displayName} exceptId={row.staffId} />
        </>
      }
      happens={immediate ? 'すぐに職種が変わります。' : `申請を出します。${anotherAdmin(approvers)}が承認するまで、職種は変わりません。`}
      bodyLabel="変える内容と理由"
      message={message}
      cannot={cannot}
      runLabel={runLabel}
      busyText={immediate ? '変えています…' : '申請を出しています…'}
      busy={busy}
      onRun={() => void once(run)}
      onCancel={onCancel}
    >
      <RoleChoices legend="変えた後の職種（1つ以上）" value={next} onChange={setChosen} />
      <BeforeAfter now={rolesLine(row.roles)} after={rolesLine(next)} changes={<Diff items={rolesDiff(row.roles, next)} />} labels={['今の職種', '変えた後', '変わるところ']} />
      <RolesWarnings before={row.roles} after={next} />
      {!immediate && list.approversAvailable === 0 && <NoApprover list={list} target={row} kind="roles" />}
      <ReasonField value={reason} onChange={setReason} submits={!immediate} />
    </OperationDialog>
  )
}

/** 職種を選ぶ欄（登録でも使う）。 */
export function RoleChoices({ legend, value, onChange, error }: { legend: string; value: readonly string[]; onChange: (roles: readonly string[]) => void; error?: string | null }) {
  return (
    <fieldset className={styles.roles}>
      <legend>{legend}</legend>
      {roleOrder.map((r) => (
        <label key={r} className={styles.check}>
          <input type="checkbox" checked={value.includes(r)} onChange={(e) => onChange(e.target.checked ? inRoleOrder([...value, r]) : value.filter((v) => v !== r))} />
          <span>{roleLabel(r)}</span>
        </label>
      ))}
      {error !== undefined && error !== null && <span className={styles.fieldError}>{error}</span>}
    </fieldset>
  )
}
