// 利用を止める・解く・無効にする・戻す窓（docs/specs/staff-administration.md 20.6・20.12）。一覧（SM1）と職員の画面（SM2）の両方から開く。
// 対象は開いたときの staffId のまま持ち、版番号は押した時点の一覧のものを送る（読み直しで新しい版を見つけても、黙って合わせない。SM-V16）。
import { useContext, useEffect, useEffectEvent, useRef, useState } from 'react'
import { Button, formatDateTime, formatTime, Notice } from '../ui'
import { getUsageHistory, postUsage, type StaffList, type StaffRow, type UsageChange } from './api'
import { CheckLine, comeBackCheck, ComeBackWarning, LoggedInWarning, NoApprover, OnlyThem, OperationDialog, Reason, ReasonField, resultsLeft, SameName, SubmittedBody, FlashLine, TargetBox, type WindowMessage } from './parts'
import { appliesNow, guardsUsage, hasRole, otherApprovers, usageAfter, usageBlocked, type UsageOp, reasonProblem, hasOnlyThem } from './rules'
import styles from './staff.module.css'
import { anotherAdmin, changedFirst, forbiddenText, lastUsage, operatorName, rolesLine, stamp, usageDone, usageFailed, usageOpName, usageText, usageUncertain, whoSan } from './text'
import { StaffEnvContext, useAttempt, useHold, type Flash, useBusy } from './use'

/** 窓が、済んだか・閉じるべきかを画面に伝える。画面は、窓を閉じて知らせを出し、一覧を読み直す。 */
export type Finish = (flash: Flash, patch?: Partial<StaffRow>) => void

const busyTexts: Record<UsageOp, string> = { suspend: '停止しています…', resume: '解除しています…', disable: '無効にしています…', reactivate: '戻しています…' }
const checkOther = '本人に、残っていないことを確かめた（確かめられないときは、そのことを理由に書いた）'
const checkMe = '残っていないことを確かめた（残るときは、そのことを理由に書いた）'

export function UsageDialog({ op, opened, openedList, reload, reloadLabel, onFinish, onCancel }: {
  op: UsageOp
  /** 押した時点の行と一覧。 */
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
  const revision = useRef(opened.usageRevision)
  const [reason, setReason] = useState('')
  const [checked, setChecked] = useState(false)
  const [message, setMessage] = useState<WindowMessage>(null)
  const { busy, once } = useBusy()
  useHold(reason.trim() !== '')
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

  const guarded = (op === 'disable' || op === 'reactivate') && guardsUsage(row)
  // 停止・解除と、管理者でない人の無効は、管理者1人でできる。無効から戻すのは、いつも申請（4.1）。
  const immediate = op === 'suspend' || op === 'resume' || (op === 'disable' && !guarded) || appliesNow(list, guarded)
  const runLabel = immediate ? usageOpName[op] : '申請を出す'
  const approvers = otherApprovers(list, row.staffId)
  const nobody = !immediate && list.approversAvailable === 0
  const checkText = op === 'reactivate' ? comeBackCheck : op === 'disable' && hasOnlyThem(row.roles) ? (row.isMe ? checkMe : checkOther) : null

  const seeRequest = (id: string) => <Button onClick={() => env.openChanges(id)}>申請を見る</Button>

  /** 結果が分からない後の読み直し：今の内容だけで伝える。「停止していません」とは言い切らない。 */
  async function settle(before: string) {
    const fresh = await reload()
    const now = fresh?.staff.find((s) => s.staffId === opened.staffId)
    if (fresh === null || now === undefined) {
      setMessage({ kind: 'warning', body: `${usageUncertain[op]}入力は残っています。［読み直す］を押して確かめてください。`, actions: <Button onClick={() => void once(() => settle(before))}>読み直す</Button> })
      return
    }
    setList(fresh)
    if (now.usageStatus === usageAfter[op]) {
      const history = await attempt(() => getUsageHistory(opened.staffId))
      if (history.kind === 'gone') return
      const last = history.kind === 'ok' ? history.value[0] : undefined
      onFinish({ kind: 'info', body: `${whoSan(now)}は、${usageText(now.usageStatus)}です${last === undefined ? '' : `（${stamp(lastUsage(last))}）`}。`, fromDialog: true })
      return
    }
    const pending = now.pendingChanges[0]
    if (!immediate && pending !== undefined) {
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
    const state = usageText(now.usageStatus)
    setMessage({ kind: 'warning', body: `${usageUncertain[op]}一覧を読み直したところ、${now.usageStatus === before ? `まだ${state}です。もう一度［${runLabel}］を押してください。` : `今は${state}です。`}` })
  }

  /** 先に変わっていた：履歴の最後の変更と今の値を出し、版番号を今のものに替える。 */
  async function conflict() {
    const [fresh, history] = await Promise.all([reload(), attempt(() => getUsageHistory(opened.staffId))])
    if (history.kind === 'gone') return
    const now = fresh?.staff.find((s) => s.staffId === opened.staffId)
    const last = history.kind === 'ok' ? history.value[0] : undefined
    if (fresh === null || now === undefined || last === undefined) {
      setMessage({ kind: 'warning', body: 'この職員は、先に変更されています。あなたの操作は行っていません。理由の入力は残っています。［読み直す］を押して確かめてください。', actions: <Button onClick={() => void once(conflict)}>読み直す</Button> })
      return
    }
    setList(fresh)
    setChecked(false)
    revision.current = now.usageRevision
    setMessage({ kind: 'warning', body: changedFirst(lastUsage(last), env.myUserId, '理由の入力は残っています。今の内容を確かめてください。') })
  }

  async function refresh(body: string) {
    const fresh = await reload()
    if (fresh !== null) setList(fresh)
    setMessage({ kind: 'error', body })
  }

  async function run() {
    setMessage(null)
    const before = row.usageStatus
    const got = await attempt(() => postUsage(opened.staffId, { status: usageAfter[op], reason: reason.trim(), usageRevision: revision.current }))
    if (got.kind === 'gone') return
    if (got.kind === 'forbidden') return setMessage({ kind: 'error', body: forbiddenText })
    if (got.kind === 'unknown') return settle(before)
    if (got.kind === 'ok') {
      env.onChanged()
      if (got.value.submitted !== null) return onFinish({ kind: 'info', body: <SubmittedBody submitted={got.value.submitted} list={list} approvers={approvers} />, fromDialog: true })
      return onFinish({ kind: 'done', body: usageDone(op, row, new Date().toISOString()), fromDialog: true }, got.value.applied)
    }
    const { status, type, body, errors } = got.problem
    if (status === 404) return onFinish({ kind: 'error', body: `この職員が見つかりません。［${reloadLabel}］を押してください。`, fromDialog: true })
    if (type === 'revision-mismatch') return conflict()
    if (type === 'change-pending') return pendingFound(typeof body.changeId === 'string' ? body.changeId : null)
    if (type === 'last-admin') return setMessage({ kind: 'error', body: `${usageFailed[op]}ログインできる管理者が1人もいなくなるためです。先に、別の管理者がログインできるようにしてください。` })
    if (type === 'self-target') return refresh('自分の利用は停止できません。')
    if (type === 'user-disabled' || type === 'staff-disabled') return refresh('無効の職員です。')
    if (type === 'suspend-first') return refresh('先に利用を停止すると、無効にできます。')
    setMessage({ kind: 'error', body: `${usageFailed[op]}${Object.values(errors)[0] ?? 'もう一度押しても続くときは、管理者に伝えてください。'}` })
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

  const cannot = usageBlocked(op, row) ?? reasonProblem(reason, runLabel) ?? (checkText !== null && !checked ? `「${checkText}」にチェックを入れると［${runLabel}］を押せます。` : null)

  return (
    <OperationDialog
      title={usageOpName[op]}
      target={
        <>
          <TargetBox row={row} asOf={list.asOf} />
          <SameName staff={list.staff} name={row.displayName} exceptId={row.staffId} />
        </>
      }
      happens={<Happens op={op} row={row} immediate={immediate} guarded={guarded} admins={anotherAdmin(approvers)} />}
      bodyLabel="確かめることと理由"
      message={message}
      cannot={cannot}
      runLabel={runLabel}
      busyText={immediate ? busyTexts[op] : '申請を出しています…'}
      busy={busy}
      onRun={() => void once(run)}
      onCancel={onCancel}
    >
      {nobody && <NoApprover list={list} target={row} kind={op} />}
      {op === 'suspend' && <LoggedInWarning row={row} />}
      {op === 'resume' && <LastStop staffId={opened.staffId} />}
      {op === 'resume' && (
        <Notice kind="warning">
          <div className={styles.gap}>
            <p>
              <strong>本人が使うときだけ</strong>解除してください。残った記録や指示を片付けるために、ほかの人が使ってはいけません（だれが確定したかが、事実と違ってしまいます）。
            </p>
            <p>端末をなくした、だれかに使われたおそれで止めたときは、先に仮のパスワードと認証アプリを替えてください。</p>
          </div>
        </Notice>
      )}
      {op === 'reactivate' && <ComeBackWarning />}
      {op === 'disable' && <OnlyThem roles={row.roles} usageStatus={row.usageStatus} isMe={row.isMe} before="申請を出す前に" />}
      {op === 'disable' && hasRole(row.roles, 'physician') && <p>{resultsLeft}</p>}
      <ReasonField value={reason} onChange={setReason} submits={!immediate} extra={op === 'suspend' ? '疑いを調べている途中なら、理由は「確認のため」などにしてください。' : undefined} />
      {checkText !== null && (
        <CheckLine checked={checked} onChange={setChecked}>
          {checkText}
        </CheckLine>
      )}
      {op === 'suspend' && <WhatRemains physician={hasRole(row.roles, 'physician')} />}
    </OperationDialog>
  )
}

/** 何が起きるかの文（20.6 の表）。 */
function Happens({ op, row, immediate, guarded, admins }: { op: UsageOp; row: StaffRow; immediate: boolean; guarded: boolean; admins: string }) {
  if (op === 'suspend') return <>すぐにログインできなくなり、開いている画面も使えなくなります。停止は、管理者1人で解除できます。</>
  if (op === 'resume') return <>すぐにログインできるようになります。職種は、今のまま（{rolesLine(row.roles)}）です。</>
  if (op === 'reactivate') return immediate ? <>すぐに有効に戻り、ログインできるようになります。職種は、前のまま（{rolesLine(row.roles)}）です。</> : <>申請を出します。{admins}が承認するまで、戻りません。</>
  if (!guarded)
    return (
      <>
        もう使わない職員にします。<strong>管理者1人では戻せません</strong>（戻すには、別の管理者の承認が要ります）。急がなければ、停止のままでかまいません。
      </>
    )
  const then = row.isMe ? '承認されると、あなたはログインできなくなります。' : row.usageStatus === 'suspended' ? '停止のままなので、承認されるまでもログインはできません。' : '急ぐときは、先に利用を停止してください。'
  return immediate ? (
    <>
      すぐに無効になり、ログインできなくなります。<strong>戻すには、もう一度申請と承認が要ります。</strong>
    </>
  ) : (
    <>
      申請を出します。{admins}が承認するまで、無効になりません。{then}
    </>
  )
}

/** 停止で残ること。医師には、書きかけの指示と、未確認の検査結果の2つを先に出す。 */
function WhatRemains({ physician }: { physician: boolean }) {
  return (
    <ul className={styles.items}>
      {physician && <li>書きかけの処方・指示が残っていると、ほかの医師も、その受付の記録を確定できません。停止を解除すると、本人が続けられます。</li>}
      {physician && <li>{resultsLeft}</li>}
      <li>その人の端末にもう出ている内容は、次の操作か自動のロックまで残ります。</li>
      <li>停止中に拾った継続管理の作業は「担当なし」で作られ、停止を解除しても担当は戻りません。</li>
    </ul>
  )
}

/** 最後の停止（だれが・いつ・なぜ）。乗っ取りのおそれで止めた人を、知らずに戻さないため。 */
function LastStop({ staffId }: { staffId: string }) {
  const attempt = useAttempt()
  const [read, setRead] = useState<{ stop: UsageChange | null } | null | 'failed'>(null)
  useEffect(() => {
    void attempt(() => getUsageHistory(staffId)).then((got) => {
      if (got.kind === 'gone') return
      setRead(got.kind === 'ok' ? { stop: got.value.find((c) => c.statusAfter === 'suspended') ?? null } : 'failed')
    })
  }, [attempt, staffId])
  if (read === null) return <p>最後の停止を読み込んでいます…</p>
  if (read === 'failed') return <Notice kind="error">最後の停止を読み込めませんでした。だれが、なぜ止めたかを確かめてから解除してください。</Notice>
  if (read.stop === null) return <p>停止の記録がありません。</p>
  const by = read.stop.byOperator || read.stop.changedBy === null ? operatorName : `${read.stop.changedBy.displayName}（${read.stop.changedBy.userId}）`
  return (
    <dl className={styles.kv}>
      <dt>最後の停止</dt>
      <dd>
        {formatDateTime(read.stop.changedAt)} {by}
      </dd>
      <dt>そのときの理由</dt>
      <dd>
        <Reason text={read.stop.reason} />
      </dd>
    </dl>
  )
}
