// 申請の承認・却下・取り下げの窓と、申請と承認の決まりを変える窓（docs/specs/staff-administration.md 20.7・20.12）。
// 承認する人の判断だけが守りになるので、承認の窓には「承認すると何が起きるか」を種類ごとに必ず文で出し、出せない種類・設定・職種は承認させない。
import { useContext, useRef, useState, type ReactNode } from 'react'
import { roleLabel } from '../auth/roles'
import { Button, formatDateTime, formatTime, Notice } from '../ui'
import { postDecision, putPolicy, type Change, type ChangeList, type Person, type Policy, type StaffList } from './api'
import { BeforeAfter, CheckLine, comeBackCheck, ComeBackWarning, Diff, NoApprover, OnlyThem, OperationDialog, Reason, ReasonField, resultsLeft, RolesWarnings, SameName, SubmittedBody, TargetBox, type WindowMessage } from './parts'
import { alwaysAllowed, hasRole, inRoleOrder, isDelegated, otherApprovers, settingName, settingRoles, rowOf, reasonProblem, hasOnlyThem } from './rules'
import styles from './staff.module.css'
import { alreadyDecidedState, anotherAdmin, approvalPolicyText, changeName, changeSummary, decidedByOther, decidedText, forbiddenText, operatorName, rolesDiff, rolesLine, settingDiff, usageText, who, unknownText } from './text'
import { StaffEnvContext, useAttempt, useHold, type Flash, useBusy } from './use'

/** この申請を、今この画面で承認できない理由（帯・承認の窓・承認を押した後の 409）。 */
export function BlockedReason({ by, change, list }: {
  by: string
  change: Pick<Change, 'kind' | 'expiresAt'> & { readonly requester: Person; readonly target: { readonly staffId: string } | null }
  list: StaffList | null
}): ReactNode {
  const again = '必要なら、もう一度申請を出してください。'
  if (by === 'own_request' || by === 'needs_another_admin') {
    if (list === null) return '自分が出した申請です。別の管理者が承認します。'
    if (list.approversAvailable === 0)
      return (
        <>
          <span>自分が出した申請です。</span>
          <NoApprover list={list} target={rowOf(change, list)} kind={change.kind} />
        </>
      )
    return `自分が出した申請です。${anotherAdmin(otherApprovers(list, change.target?.staffId ?? null))}が承認します。`
  }
  if (by === 'expired') return `承認できません：期限（${formatDateTime(change.expiresAt)}）を過ぎました。${again}`
  if (by === 'stale') return `承認できません：申請した後に、${change.kind === 'self_approval' || change.kind === 'permission_setting' ? '対象の設定が変わりました' : '対象の職員の職種か利用が変わりました'}。今の内容を確かめて、${again}`
  // 申請した人が乗っ取られていたかもしれないので、だれが出し直すかは書かない（20.7）。
  if (by === 'requester_changed') return `承認できません：申請した後に、申請した人（${change.requester.displayName}）の職種・利用・パスワードなどが変わりました。${again}`
  return `承認できません（${by}）。`
}

/** 対象の枠。職員のいない2つの種類では、医療機関の決まりと、その名前を同じ大きさで出す。 */
function ChangeTarget({ change, list }: { change: Change; list: StaffList | null }) {
  const row = rowOf(change, list)
  if (change.target === null)
    return (
      <section className={styles.target} aria-label="対象">
        <span>医療機関の決まり</span>
        <span className={styles.targetName}>{change.kind === 'permission_setting' ? (settingName(change.settingKey) ?? `不明な設定（${change.settingKey ?? ''}）`) : '申請と承認'}</span>
      </section>
    )
  return (
    <>
      <TargetBox row={row ?? change.target} asOf={list?.asOf ?? null} />
      {list !== null && <SameName staff={list.staff} name={change.target.displayName} exceptId={change.target.staffId} />}
      {change.targetIsMe && <p className={styles.strongLine}>対象はあなたです。</p>}
    </>
  )
}

function Requested({ change }: { change: Change }) {
  return (
    <dl className={styles.kv}>
      <dt>申請した人</dt>
      <dd>
        {who(change.requester)}・{rolesLine(change.requester.roles)}
      </dd>
      <dt>申請した日時</dt>
      <dd>
        {formatDateTime(change.requestedAt)}（期限 {formatDateTime(change.expiresAt)}）
      </dd>
      <dt>申請の理由</dt>
      <dd>
        <Reason text={change.reason} />
      </dd>
    </dl>
  )
}

/** 前後の値と、変わるところ。 */
function Content({ change }: { change: Change }) {
  const { before, after } = change
  const labels = ['今', '承認した後', '変わるところ'] as const
  if (change.kind === 'roles') return <BeforeAfter labels={labels} now={rolesLine(before.roles ?? [])} after={rolesLine(after.roles ?? [])} changes={<Diff items={rolesDiff(before.roles ?? [], after.roles ?? [])} />} />
  if (change.kind === 'permission_setting') {
    const [from, to, always] = [settingRoles(before.settingValue), settingRoles(after.settingValue), alwaysAllowed(change.settingKey)]
    if (from === null || to === null) return <BeforeAfter labels={labels} now={changeSummary(change).values ?? ''} after="画面に出せない値" />
    const all = (roles: readonly string[]) => inRoleOrder([...new Set([...always, ...roles])])
    const text = (roles: readonly string[]) => (roles.length === 0 ? 'なし' : roles.map(roleLabel).join('・'))
    return (
      <>
        <BeforeAfter labels={['今できる職種', '承認した後', '変わるところ']} now={text(all(from))} after={text(all(to))} changes={<Diff items={settingDiff(from, to, false)} />} />
        {always.length > 0 && <p>{text(always)}は、この設定にかかわらずできます。</p>}
      </>
    )
  }
  if (change.kind === 'self_approval') return <BeforeAfter labels={labels} now={approvalPolicyText(before.selfApproval === true)} after={approvalPolicyText(after.selfApproval === true)} />
  return <BeforeAfter labels={labels} now={before.usageStatus === null ? '' : usageText(before.usageStatus)} after={change.kind === 'disable' ? '無効' : change.kind === 'reactivate' ? '有効' : (changeSummary(change).what[0] ?? '')} />
}

/** 「同じ人が行える」にすると、管理者1人でできるようになること（承認の窓と、決まりを変える窓で同じ）。 */
function OnePersonWarning() {
  return (
    <Notice kind="warning">
      <strong>管理者1人だけで、次のことができるようになります</strong>
      ：ほかの職員に医師などの職種を付ける・外す／管理者でない無効の職員を戻す／職種に許す操作を変える。管理者の職種の付け外し、自分に医師を付けること、管理者を無効にする・戻すことは、ほかに管理者がいる間は、別の管理者の承認が要るままです。
      <strong>管理者が2人以上いるなら、ふつうは要りません。</strong>
    </Notice>
  )
}

function whatHappens(change: Change): string {
  if (change.kind === 'roles') return '承認すると、すぐに職種が変わります。戻すには、もう一度申請と承認が要ります。'
  if (change.kind === 'disable') return '承認すると、すぐに無効になり、ログインできなくなります。戻すには、もう一度申請と承認が要ります。'
  if (change.kind === 'reactivate') return `承認すると、すぐに有効に戻ります。前の職種（${rolesLine(change.target?.roles ?? [])}）のまま使えます。`
  if (change.kind === 'self_approval') return '承認すると、すぐに、申請と承認を同じ人が行えるようになります。「別の人が行う」に戻すのは、管理者1人でできます。'
  if (change.kind === 'permission_setting') return `承認すると、すぐに、「${settingName(change.settingKey) ?? `不明な設定（${change.settingKey ?? ''}）`}」をできる職種が変わります。`
  return `不明な種類（${change.kind}）です。`
}

export type Action = 'approve' | 'reject' | 'withdraw'
const verbs: Record<Action, { title: string; run: string; busy: string; uncertain: string; failed: string; not: string }> = {
  approve: { title: '内容を確かめて承認する', run: '承認する', busy: '承認しています…', uncertain: '承認できたか、確かめられませんでした。', failed: '承認できませんでした。', not: '承認していません。' },
  reject: { title: '申請を却下する', run: '却下する', busy: '却下しています…', uncertain: '却下できたか、確かめられませんでした。', failed: '却下できませんでした。', not: '却下していません。' },
  withdraw: { title: '申請を取り下げる', run: '取り下げる', busy: '取り下げています…', uncertain: '取り下げられたか、確かめられませんでした。', failed: '取り下げられませんでした。', not: '取り下げていません。' },
}
const blockedBy: Readonly<Record<string, string>> = { expired: 'expired', stale: 'stale', 'requester-changed': 'requester_changed', requester_changed: 'requester_changed', 'needs-another-admin': 'own_request', needs_another_admin: 'own_request', own_request: 'own_request', 'own-request': 'own_request' }

export function DecisionDialog({ action, change, list, reloadStaff, reloadChanges, onFinish, onCancel }: {
  action: Action
  /** 開いたときの申請。一覧が入れ替わっても替えない。 */
  change: Change
  list: StaffList | null
  reloadStaff: () => Promise<StaffList | null>
  reloadChanges: () => Promise<ChangeList | null>
  onFinish: (flash: Flash) => void
  onCancel: () => void
}) {
  const env = useContext(StaffEnvContext)
  const attempt = useAttempt()
  const [reason, setReason] = useState('')
  const [checked, setChecked] = useState(false)
  const [message, setMessage] = useState<WindowMessage>(null)
  const { busy, once } = useBusy()
  const words = verbs[action]
  useHold(reason.trim() !== '')
  const row = rowOf(change, list)
  // 対象の今の職種と利用。職員の一覧を読めなければ、申請に添えられたものを使う（申請の時点と同じでなければ、承認は断られる）。
  const now = row ?? change.target
  const checkText =
    action !== 'approve' || now === null
      ? null
      : change.kind === 'reactivate'
        ? comeBackCheck
        : change.kind === 'disable' && hasOnlyThem(now.roles)
          ? change.targetIsMe
            ? '残っていないことを確かめた（残るときは、そのことが申請の理由に書いてあるのを確かめた）'
            : '本人に、残っていないことを確かめた（確かめられないときは、そのことが申請の理由に書いてあるのを確かめた）'
          : null

  async function settle() {
    const fresh = await reloadChanges()
    const mine = fresh?.changes.find((c) => c.id === change.id)
    if (mine === undefined) {
      setMessage({ kind: 'warning', body: `${words.uncertain}入力は残っています。［読み直す］を押して確かめてください。`, actions: <Button onClick={() => void once(settle)}>読み直す</Button> })
      return
    }
    if (mine.decision !== null) {
      env.onChanged()
      return onFinish({ kind: 'info', body: alreadyDecidedState(mine), fromDialog: true })
    }
    setMessage({
      kind: 'warning',
      body:
        mine.status === 'pending' ? (
          `${words.uncertain}申請を読み直したところ、まだ決まっていません。もう一度［${words.run}］を押してください。`
        ) : (
          <>
            {words.uncertain}申請を読み直したところ、まだ決まっていません。 <BlockedReason by={mine.status} change={mine} list={list} />
          </>
        ),
    })
  }

  async function run() {
    setMessage(null)
    const got = await attempt(() => postDecision(change.id, action, action === 'reject' ? { reason: reason.trim() } : {}))
    if (got.kind === 'gone') return
    if (got.kind === 'forbidden') return setMessage({ kind: 'error', body: forbiddenText })
    if (got.kind === 'unknown') return settle()
    if (got.kind === 'ok') {
      env.onChanged()
      return onFinish({ kind: 'done', body: decidedText(got.value), fromDialog: true })
    }
    const { status, type, body, errors } = got.problem
    if (status === 404) return onFinish({ kind: 'error', body: 'この申請が見つかりません。［一覧を読み直す］を押してください。', fromDialog: true })
    if (type === 'already-decided') {
      env.onChanged()
      return onFinish({ kind: 'warning', body: decidedByOther(body), fromDialog: true })
    }
    if (type !== undefined && type !== null && Object.hasOwn(blockedBy, type)) {
      // 窓を開いている間に、承認できなくなった。職員も読み直してから、理由と承認できる人の氏名を出す。
      const staff = (await reloadStaff()) ?? list
      env.onChanged()
      return onFinish({
        kind: 'warning',
        body: (
          <>
            <strong>{words.not}</strong>
            <BlockedReason by={blockedBy[type]} change={change} list={staff} />
          </>
        ),
        fromDialog: true,
      })
    }
    setMessage({ kind: 'error', body: `${words.failed}${Object.values(errors)[0] ?? 'もう一度押しても続くときは、別の管理者に伝えてください。'}` })
  }

  const cannot =
    action === 'approve'
      ? (unknownText(change) ?? (checkText !== null && !checked ? `「${checkText}」にチェックを入れると［${words.run}］を押せます。` : null))
      : action === 'reject'
        ? reasonProblem(reason, words.run)
        : null

  return (
    <OperationDialog
      title={words.title}
      target={<ChangeTarget change={change} list={list} />}
      happens={action === 'approve' ? whatHappens(change) : action === 'withdraw' ? '申請を取り下げます。職種・利用は変わりません。' : '申請を却下します。この申請による変更は行われません。'}
      bodyLabel="申請の内容"
      message={message}
      cannot={cannot}
      runLabel={words.run}
      busyText={words.busy}
      busy={busy}
      onRun={() => void once(run)}
      onCancel={onCancel}
    >
      {action !== 'approve' && <p className={styles.strongLine}>{changeName(change)}</p>}
      <Content change={change} />
      {action === 'approve' && change.kind === 'roles' && <RolesWarnings before={change.before.roles ?? []} after={change.after.roles ?? []} approving />}
      {action === 'approve' && change.kind === 'disable' && now !== null && <OnlyThem roles={now.roles} usageStatus={now.usageStatus} isMe={change.targetIsMe} before="承認する前に" />}
      {action === 'approve' && change.kind === 'disable' && now !== null && hasRole(now.roles, 'physician') && <p>{resultsLeft}</p>}
      {action === 'approve' && change.kind === 'reactivate' && <ComeBackWarning />}
      {action === 'approve' && change.kind === 'self_approval' && <OnePersonWarning />}
      {action === 'approve' && isDelegated(change.settingKey) && <p>医師が確定するまでは、正式な記録・指示になりません。</p>}
      <Requested change={change} />
      {checkText !== null && (
        <CheckLine checked={checked} onChange={setChecked}>
          {checkText}
        </CheckLine>
      )}
      {action === 'reject' && <ReasonField value={reason} onChange={setReason} submits={false} hint="申請した人が読みます。患者の名前などは書かないでください。" />}
    </OperationDialog>
  )
}

/** ［この決まりを変える］：申請と承認を、別の人が行うか、同じ人が行えるか。 */
export function PolicyDialog({ policy, list, reloadChanges, reloadPolicy, onFinish, onCancel }: {
  policy: Policy
  list: StaffList | null
  reloadChanges: () => Promise<ChangeList | null>
  reloadPolicy: () => Promise<Policy | null>
  onFinish: (flash: Flash, applied?: Policy) => void
  onCancel: () => void
}) {
  const env = useContext(StaffEnvContext)
  const attempt = useAttempt()
  const [reason, setReason] = useState('')
  const [message, setMessage] = useState<WindowMessage>(null)
  const { busy, once } = useBusy()
  useHold(reason.trim() !== '')
  // 開いたときの決まり。読み直しで変わっても、押す向きを替えない（反対の操作になる）。
  const opened = useRef(policy)
  const [from] = useState(policy.selfApproval)
  const wanted = !from
  const runLabel = wanted ? '申請を出す' : '別の人が行うに変える'
  const approvers = list === null ? [] : otherApprovers(list, null)
  const uncertain = '決まりを変えられたか、確かめられませんでした。'

  async function settle() {
    const [fresh, changes] = await Promise.all([reloadPolicy(), wanted ? reloadChanges() : null])
    if (fresh === null || (wanted && changes === null)) {
      setMessage({ kind: 'warning', body: `${uncertain}入力は残っています。［読み直す］を押して確かめてください。`, actions: <Button onClick={() => void once(settle)}>読み直す</Button> })
      return
    }
    env.onChanged()
    const last = fresh.lastChange
    if (fresh.selfApproval === wanted) {
      const by = last === null ? '' : `（${formatTime(last.changedAt)} ${last.byOperator || last.changedBy === null ? operatorName : last.changedBy.displayName}）`
      return onFinish({ kind: 'info', body: `申請と承認の今の決まりは「${approvalPolicyText(wanted)}」です${by}。`, fromDialog: true })
    }
    const pending = changes?.changes.find((c) => c.kind === 'self_approval' && c.status === 'pending')
    if (pending !== undefined) return onFinish({ kind: 'info', body: `${changeName(pending)}が、承認待ちです（${formatTime(pending.requestedAt)} ${pending.requester.displayName}）。まだ変わっていません。`, fromDialog: true })
    setMessage({ kind: 'warning', body: `${uncertain}読み直したところ、今の決まりは「${approvalPolicyText(from)}」です。もう一度［${runLabel}］を押してください。` })
  }

  async function run() {
    setMessage(null)
    const got = await attempt(() => putPolicy({ selfApproval: wanted, reason: reason.trim(), revision: opened.current.revision }))
    if (got.kind === 'gone') return
    if (got.kind === 'forbidden') return setMessage({ kind: 'error', body: forbiddenText })
    if (got.kind === 'unknown') return settle()
    if (got.kind === 'ok') {
      env.onChanged()
      if (got.value.submitted !== null) return onFinish({ kind: 'info', body: list === null ? `${changeName(got.value.submitted.change)}を出しました。まだ変わっていません。` : <SubmittedBody submitted={got.value.submitted} list={list} approvers={approvers} />, fromDialog: true })
      return onFinish({ kind: 'done', body: `申請と承認を「${approvalPolicyText(got.value.applied.selfApproval)}」に変えました（${formatTime(new Date())}）。`, fromDialog: true }, got.value.applied)
    }
    const { type, body, errors } = got.problem
    if (type === 'revision-mismatch') {
      // 窓に残すと、同じボタンが反対向きの操作になる。窓を閉じ、だれが変えたかと今の決まりを画面に出す。
      const fresh = await reloadPolicy()
      env.onChanged()
      return onFinish({ kind: 'warning', body: policyChangedFirst(fresh, env.myUserId), fromDialog: true })
    }
    if (type === 'change-pending') {
      const id = typeof body.changeId === 'string' ? body.changeId : null
      void reloadChanges()
      return setMessage({ kind: 'error', body: 'この決まりには、承認待ちの申請があります。あなたの申請は出していません。', actions: id === null ? undefined : <Button onClick={() => env.openChanges(id)}>申請を見る</Button> })
    }
    setMessage({ kind: 'error', body: `決まりを変えられませんでした。${Object.values(errors)[0] ?? 'もう一度押しても続くときは、別の管理者に伝えてください。'}` })
  }

  return (
    <OperationDialog
      title="申請と承認の決まりを変える"
      target={
        <section className={styles.target} aria-label="対象">
          <span>医療機関の決まり</span>
          <span className={styles.targetName}>申請と承認</span>
        </section>
      }
      happens={wanted ? `申請を出します。${anotherAdmin(approvers)}が承認するまで変わりません。` : 'すぐに変わります。'}
      bodyLabel="変える内容と理由"
      message={message}
      cannot={reasonProblem(reason, runLabel)}
      runLabel={runLabel}
      busyText={wanted ? '申請を出しています…' : '変えています…'}
      busy={busy}
      onRun={() => void once(run)}
      onCancel={onCancel}
    >
      {wanted && list !== null && list.approversAvailable === 0 && <NoApprover list={list} target={null} kind="self_approval" />}
      <BeforeAfter now={approvalPolicyText(from)} after={approvalPolicyText(wanted)} />
      {wanted && <OnePersonWarning />}
      <ReasonField value={reason} onChange={setReason} submits={wanted} hint={wanted ? '承認する管理者が読みます。患者の名前などは書かないでください。' : 'ほかの管理者が読みます。患者の名前などは書かないでください。'} />
    </OperationDialog>
  )
}

function policyChangedFirst(policy: Policy | null, myUserId: string): string {
  const last = policy?.lastChange ?? null
  if (policy === null || last === null) return 'この決まりは、先に変更されています。あなたの操作は行っていません。今の決まりを確かめてください。'
  const [mine, by] = [last.changedBy?.userId === myUserId, last.changedBy]
  const subject = mine ? 'あなたが別の画面で' : last.byOperator || by === null ? `${operatorName}が` : `別の職員（${by.displayName}）が`
  return `${subject}先に変更しました（${formatTime(last.changedAt)}）：${approvalPolicyText(!policy.selfApproval)} → ${approvalPolicyText(policy.selfApproval)}。${mine ? '今の操作' : 'あなたの操作'}は行っていません。今の決まりを確かめてください。`
}
