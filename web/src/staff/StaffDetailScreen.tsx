// 職員の画面（SM2。docs/specs/staff-administration.md 20.5・20.6・20.8・20.12。見本 design/mocks/sm-detail.html）。詳細の型。
// 枠が staffId ごとに作り直す（key）ので、前の人の知らせ・窓・出した値・遅れて届いた履歴を、次の人の画面に持ち越さない。
import { useCallback, useContext, useEffect, useEffectEvent, useId, useRef, useState, type ReactNode } from 'react'
import { useArrivalFocus } from '../labMatching/reader'
import { Button, formatDateTime, formatTime, Mark, Notice, Panel, StateLabel } from '../ui'
import { getRolesHistory, getUsageHistory, type Issued, type Person, type RolesChange, type StaffList, type StaffRow, type UsageChange } from './api'
import { BlockedReason } from './ChangeDialogs'
import { IssueDialog, ValueDialog, type IssuedValue } from './CredentialDialogs'
import { ChangeStateLabel, Notices, Reason, UsageLabel } from './parts'
import { RolesDialog } from './RolesDialog'
import { appliesNow, guardsRoles, isKnownRole, hasRole, isLockedOut, otherApprovers, otherIssuers, temporaryExpired, usageBlocked, type UsageOp } from './rules'
import styles from './staff.module.css'
import { changeStateText, changeSummary, names, operatorName, rolesDiff, rolesLine, sessionText, stampFull, usageOpName, usageText, who, credentialLabel, credentialBlocked, type CredentialKind } from './text'
import { UsageDialog, type Finish } from './UsageDialog'
import { BeforeSendContext, StaffEnvContext, useAttempt, useFlash, useStaffList, useUnlock } from './use'

type Open = { readonly kind: 'usage'; readonly op: UsageOp } | { readonly kind: 'roles' } | { readonly kind: 'issue'; readonly what: CredentialKind }
type Histories = { readonly usage: readonly UsageChange[]; readonly roles: readonly RolesChange[] }

export function StaffDetailScreen({ staffId, arrival, onArrivalShown, onBack }: {
  staffId: string
  /** 登録の直後に開いたときの完了の文。1度だけ使う。 */
  arrival: string | null
  onArrivalShown: () => void
  onBack: () => void
}) {
  const env = useContext(StaffEnvContext)
  const staff = useStaffList()
  const { list, failed } = staff
  const flash = useFlash(arrival === null ? null : { kind: 'done', body: arrival, fromDialog: true })
  const { unlock, busy: unlocking } = useUnlock(staff, flash)
  const attempt = useAttempt()
  const heading = useRef<HTMLHeadingElement>(null)
  useArrivalFocus(heading)
  const arrivalShown = useEffectEvent(onArrivalShown)
  useEffect(() => {
    arrivalShown()
    // 開いたときに1回だけ、枠に持たせた文を消す。
  }, [])

  const [histories, setHistories] = useState<Histories | 'failed' | null>(null)
  const round = useRef(0)
  const loadHistory = useCallback(async () => {
    const mine = ++round.current
    const [usage, roles] = await Promise.all([attempt(() => getUsageHistory(staffId)), attempt(() => getRolesHistory(staffId))])
    if (mine !== round.current || usage.kind === 'gone' || roles.kind === 'gone') return
    setHistories(usage.kind === 'ok' && roles.kind === 'ok' ? { usage: usage.value, roles: roles.value } : 'failed')
  }, [attempt, staffId])
  useEffect(() => {
    void loadHistory()
  }, [loadHistory])
  const refresh = () => {
    void staff.reload()
    void loadHistory()
  }

  const row = list?.staff.find((s) => s.staffId === staffId) ?? null
  const [open, setOpen] = useState<(Open & { readonly row: StaffRow; readonly list: StaffList }) | null>(null)
  const [value, setValue] = useState<IssuedValue | null>(null)
  const show = (o: Open) => row !== null && list !== null && setOpen({ ...o, row, list })
  const finish: Finish = (f, patch) => {
    if (patch !== undefined) staff.patch(staffId, patch)
    setOpen(null)
    flash.show(f)
    refresh()
  }

  // 値の窓が出ている間だけ、だれの何を出しているかを枠が覚える（値そのものは渡さない）。ロックの後に「表示は終わりました」を出すため。
  const { valueShown } = env
  const shownKind = value?.kind ?? null
  const [name, userId] = [row?.displayName ?? '', row?.userId ?? '']
  useEffect(() => {
    if (shownKind === null) return
    valueShown({ kind: shownKind, displayName: name, userId })
    return () => valueShown(null)
  }, [valueShown, shownKind, name, userId])
  // 値の窓を閉じた後：押したボタンが、もう片方を自分が行ったために押せなくなった・消えたときは、見出しにフォーカスを置く。
  const wasShown = useRef(false)
  useEffect(() => {
    if (shownKind !== null) {
      wasShown.current = true
      return
    }
    if (!wasShown.current) return
    wasShown.current = false
    const active = document.activeElement
    if (active === null || active === document.body || (active instanceof HTMLButtonElement && active.disabled)) heading.current?.focus()
  }, [shownKind])

  return (
    <BeforeSendContext value={flash.clear}>
      <div className={styles.screen}>
        <div className={styles.head}>
          <h1 className={styles.title} ref={heading} tabIndex={-1}>
            職員{row !== null && `：${row.displayName}`}
          </h1>
          {row !== null && (
            <>
              <span className={`${styles.mono} ${styles.breakAll}`}>{row.userId}</span>
              {row.isMe && <span>（あなた）</span>}
              <UsageLabel status={row.usageStatus} />
              {row.sharedUserIdSuspected && <Mark kind="neutral">共用に見える利用者ID</Mark>}
            </>
          )}
          <span className={styles.spacer} />
          {list !== null && <span className={styles.sub}>{formatTime(list.asOf)} 時点の内容</span>}
          <Button
            onClick={() => {
              flash.clear()
              refresh()
            }}
          >
            読み直す
          </Button>
          <Button onClick={onBack}>職員の管理に戻る</Button>
        </div>
        <Notices flash={flash} selfApproval={list?.selfApproval === true}>
          {failed && <Notice kind="error">職員の情報を読み込めませんでした。［読み直す］を押してください。{list !== null && `下は ${formatTime(list.asOf)} に読んだ内容です。`}</Notice>}
          {list !== null && row === null && <Notice kind="error">この職員が見つかりません。［職員の管理に戻る］を押して、一覧から選び直してください。</Notice>}
        </Notices>
        <div className={styles.scroll}>
          {list === null && !failed && <p className={styles.message}>職員の情報を読み込んでいます…</p>}
          {list !== null && row !== null && (
            <>
              <FirstLogin row={row} list={list} stale={failed} onIssue={(what) => show({ kind: 'issue', what })} />
              <div className={styles.columns}>
                <div className={styles.gap}>
                  <RolesCard row={row} stale={failed} onChange={() => show({ kind: 'roles' })} />
                  <UsageCard row={row} histories={histories} stale={failed} onOpen={(op) => show({ kind: 'usage', op })} />
                </div>
                <div className={styles.gap}>
                  <LoginCard row={row} list={list} stale={failed} unlocking={unlocking} onIssue={(what) => show({ kind: 'issue', what })} onUnlock={() => void unlock(row)} />
                  <HistoryCard row={row} histories={histories} />
                </div>
              </div>
            </>
          )}
        </div>
      </div>
      {open?.kind === 'usage' && <UsageDialog op={open.op} opened={open.row} openedList={open.list} reload={staff.reload} reloadLabel="読み直す" onFinish={finish} onCancel={() => setOpen(null)} />}
      {open?.kind === 'roles' && <RolesDialog opened={open.row} openedList={open.list} reload={staff.reload} reloadLabel="読み直す" onFinish={finish} onCancel={() => setOpen(null)} />}
      {open?.kind === 'issue' && list !== null && (
        <IssueDialog
          kind={open.what}
          opened={open.row}
          list={list}
          reload={staff.reload}
          onIssued={(v) => {
            setOpen(null)
            setValue(v)
            refresh()
          }}
          onGone={() => finish({ kind: 'error', body: 'この職員が見つかりません。［読み直す］を押してください。', fromDialog: true })}
          onCancel={() => setOpen(null)}
        />
      )}
      {value !== null && row !== null && list !== null && <ValueDialog value={value} row={row} asOf={list.asOf} onClose={() => setValue(null)} />}
    </BeforeSendContext>
  )
}

// ---- 最初のログインまで（20.5） ----

const issuedText = (issued: Issued | null) => (issued === null ? '' : `（${stampFull(issued.at, issued.by)}）`)

function FirstLogin({ row, list, stale, onIssue }: { row: StaffRow; list: StaffList; stale: boolean; onIssue: (kind: CredentialKind) => void }) {
  const env = useContext(StaffEnvContext)
  const { credentials } = row
  if (row.usageStatus === 'disabled' || (credentials.status === 'active' && row.lastLoginAt !== null && row.roles.length > 0)) return null
  const admins = otherApprovers(list, row.staffId)
  const adminNames = admins.length === 0 ? '別の管理者' : names(admins)
  // もう片方を出せる人。対象の本人しかいなければ、運用者に頼む（needsAnother と同じ分け方）。
  const issuers = otherIssuers(list, row.staffId)
  const issuerNames = issuers.length > 0 ? names(issuers) : hasRole(row.roles, 'admin') ? operatorName : '別の管理者'

  /** 手順2・3の「誰の番か」。サーバーの credentialActions だけで決める。 */
  const turn = (kind: CredentialKind) => {
    const state = kind === 'password' ? row.credentialActions.resetPassword : row.credentialActions.enrolSecondFactor
    if (state === 'ok')
      return (
        <>
          <span>あなた</span>
          <Button disabled={stale} onClick={() => onIssue(kind)}>
            {credentialLabel(kind, row)}
          </Button>
        </>
      )
    if (state === 'needs_another_admin') return <span>{`${issuerNames}（${kind === 'password' ? '3' : '2'}をあなたが行ったため）`}</span>
    return <span>{state === 'self_target' ? `${adminNames}（自分のものは、自分では変えられないため）` : credentialBlocked(kind, row, list)}</span>
  }

  const expired = temporaryExpired(row, list.asOf)
  const passwordDone = !expired && (credentials.temporaryUntil !== null || credentials.status === 'active')
  const steps: readonly { readonly name: string; readonly state: ReactNode; readonly turn: ReactNode }[] = [
    { name: '1. 職種の承認', ...rolesStep(row, list, env.openChanges) },
    {
      name: '2. 仮のパスワード',
      state: passwordDone ? (
        `出した${issuedText(credentials.passwordIssued)}${credentials.temporaryUntil === null ? '' : `。期限 ${formatDateTime(credentials.temporaryUntil)}`}`
      ) : expired ? (
        <Mark kind="caution">{`期限切れ（${formatDateTime(credentials.temporaryUntil ?? '')}）`}</Mark>
      ) : (
        'まだ'
      ),
      turn: passwordDone ? '済み' : turn('password'),
    },
    {
      name: '3. 認証アプリの登録',
      state: credentials.hasSecondFactor ? `登録した${issuedText(credentials.secondFactorIssued)}` : 'まだ',
      turn: credentials.hasSecondFactor ? '済み' : turn('authenticator'),
    },
    { name: '4. 本人のログイン', state: row.lastLoginAt === null ? 'まだ' : `済み（${formatDateTime(row.lastLoginAt)}）`, turn: row.lastLoginAt === null ? '本人（2と3の後）' : '済み' },
  ]
  return (
    <div className={styles.panels}>
      <Panel title="最初のログインまで" variant="card">
        <table className={`${styles.table} ${styles.steps}`}>
          <thead>
            <tr>
              <th scope="col">手順</th>
              <th scope="col">今の状態</th>
              <th scope="col">誰の番か</th>
            </tr>
          </thead>
          <tbody>
            {steps.map((s) => (
              <tr key={s.name}>
                <th scope="row">{s.name}</th>
                <td>{s.state}</td>
                <td>
                  <span className={styles.line}>{s.turn}</span>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </Panel>
    </div>
  )
}

/** 手順1：職種の申請の今の状態と、次にだれが何をするか。 */
function rolesStep(row: StaffRow, list: StaffList, openChanges: (id: string) => void): { state: ReactNode; turn: ReactNode } {
  const last = row.lastRolesRequest
  if (last === null) return row.roles.length > 0 ? { state: `済み（${rolesLine(row.roles)}）`, turn: '済み' } : { state: 'まだ（申請がありません）', turn: 'あなた（［職種を変える］で申請を出してください）' }
  const what = rolesDiff(last.before.roles ?? [], last.after.roles ?? []).join('・')
  const label = <ChangeStateLabel status={last.status} />
  const see = <Button onClick={() => openChanges(last.id)}>申請を見る</Button>
  const requested = `${what}（申請：${last.requester.displayName} ${formatDateTime(last.requestedAt)}）`
  if (last.status === 'pending') {
    const mine = last.requester.userId === list.staff.find((s) => s.isMe)?.userId
    const byMe = !mine || appliesNow(list, guardsRoles(row, last.after.roles ?? []))
    const others = otherApprovers(list, row.staffId)
    return {
      state: (
        <span className={styles.cell}>
          {label}
          <span>{requested}</span>
        </span>
      ),
      turn: (
        <>
          <span>{byMe ? 'あなた' : others.length > 0 ? names(others) : '承認できる管理者がいません'}</span>
          {see}
        </>
      ),
    }
  }
  const decided = last.decision
  const state = (
    <span className={styles.cell}>
      {label}
      <span>{requested}</span>
      {decided !== null && (
        <span className={styles.breakAll}>
          {changeStateText(last.status)}：{stampFull(decided.decidedAt, decided.decidedBy)}
          {decided.reason !== null && (
            <>
              。理由：
              <Reason text={decided.reason} />
            </>
          )}
        </span>
      )}
      {decided === null && last.status !== 'approved' && (
        <span>
          <BlockedReason by={last.status} change={{ kind: 'roles', expiresAt: last.expiresAt, requester: last.requester, target: row }} list={list} />
        </span>
      )}
    </span>
  )
  if (row.roles.length > 0) return { state, turn: '済み' }
  return { state, turn: 'あなた（［職種を変える］で、もう一度申請を出してください）' }
}

// ---- 札 ----

function PendingLines({ row }: { row: StaffRow }) {
  const env = useContext(StaffEnvContext)
  return (
    <>
      {row.pendingChanges.map((c) => (
        <div key={c.id} className={styles.line}>
          <StateLabel kind="unconfirmed">承認待ち</StateLabel>
          <span>
            {changeSummary({ ...c, settingKey: null }).what.join('・')}（{c.requester.displayName} {formatDateTime(c.requestedAt)}）
          </span>
          <Button onClick={() => env.openChanges(c.id)}>申請を見る</Button>
        </div>
      ))}
    </>
  )
}

function RolesCard({ row, stale, onChange }: { row: StaffRow; stale: boolean; onChange: () => void }) {
  const reason =
    row.usageStatus === 'disabled'
      ? '無効の職員です。先に、無効から戻してください。'
      : row.pendingChanges.length > 0
        ? '承認待ちの申請があるので、職種を変えられません。'
        : !row.roles.every(isKnownRole)
          ? 'この画面が知らない職種を持っているので、変えられません。'
          : null
  const reasonId = useId()
  return (
    <Panel
      title="職種"
      variant="card"
      actions={
        <Button disabled={stale || reason !== null} aria-describedby={reason === null ? undefined : reasonId} onClick={onChange}>
          職種を変える
        </Button>
      }
    >
      <div className={styles.gap}>
        <p className={styles.strongLine}>{rolesLine(row.roles)}</p>
        <PendingLines row={row} />
        {reason !== null && (
          <p id={reasonId} className={styles.sub}>
            {reason}
          </p>
        )}
      </div>
    </Panel>
  )
}

function UsageCard({ row, histories, stale, onOpen }: { row: StaffRow; histories: Histories | 'failed' | null; stale: boolean; onOpen: (op: UsageOp) => void }) {
  const last = histories === null || histories === 'failed' ? undefined : histories.usage[0]
  const first: UsageOp = row.usageStatus === 'suspended' ? 'resume' : row.usageStatus === 'disabled' ? 'reactivate' : 'suspend'
  const firstBlocked = usageBlocked(first, row)
  const reasonId = useId()
  return (
    <Panel
      title="利用"
      variant="card"
      actions={
        <Button variant="heavy" disabled={stale || firstBlocked !== null} aria-describedby={firstBlocked === null ? undefined : reasonId} onClick={() => onOpen(first)}>
          {usageOpName[first]}
        </Button>
      }
    >
      <div className={styles.gap}>
        <div className={styles.line}>
          <UsageLabel status={row.usageStatus} />
          <span>{sessionText(row)}</span>
          <span className={styles.sub}>最後のログイン：{row.lastLoginAt === null ? 'まだない' : formatDateTime(row.lastLoginAt)}</span>
        </div>
        {last !== undefined && (
          <p className={styles.breakAll}>
            最後の変更：{usageText(last.statusBefore)} → {usageText(last.statusAfter)}（{formatDateTime(last.changedAt)} {last.byOperator || last.changedBy === null ? operatorName : last.changedBy.displayName}）。理由：
            <Reason text={last.reason} />
          </p>
        )}
        {firstBlocked !== null && (
          <p id={reasonId} className={styles.sub}>
            {firstBlocked}
          </p>
        )}
        {row.usageStatus !== 'disabled' && (
          <div>
            <Button variant="heavy" disabled={stale || usageBlocked('disable', row) !== null} disabledReason={usageBlocked('disable', row) ?? undefined} onClick={() => onOpen('disable')}>
              {usageOpName.disable}
            </Button>
          </div>
        )}
      </div>
    </Panel>
  )
}

function LoginCard({ row, list, stale, unlocking, onIssue, onUnlock }: { row: StaffRow; list: StaffList; stale: boolean; unlocking: boolean; onIssue: (kind: CredentialKind) => void; onUnlock: () => void }) {
  const { credentials } = row
  const locked = isLockedOut(row, list.asOf)
  const [password, app] = [credentialBlocked('password', row, list), credentialBlocked('authenticator', row, list)]
  // 自分の分・無効の人は、3つのボタンに同じ理由を繰り返さず、1つの文にまとめる。
  const reasons = row.isMe
    ? [`自分のものは、ここでは変えられません。パスワードは帯の［自分のアカウント］で変えます。${otherApprovers(list, null).length === 0 ? `認証アプリは、${operatorName}に頼んでください。` : '認証アプリは別の管理者に頼んでください。'}`]
    : [...new Set([password, app].filter((r): r is string => r !== null))]
  const passwordState = temporaryExpired(row, list.asOf) ? (
    <Mark kind="caution">仮のパスワードの期限切れ</Mark>
  ) : credentials.temporaryUntil !== null ? (
    `仮のパスワード（期限 ${formatDateTime(credentials.temporaryUntil)}）`
  ) : credentials.status === 'active' ? (
    '本人が決めたもの'
  ) : (
    'まだない'
  )
  return (
    <Panel title="ログインに使うもの" variant="card">
      <div className={styles.gap}>
        <dl className={styles.kv}>
          <dt>パスワード</dt>
          <dd>{passwordState}</dd>
          <dt>認証アプリ</dt>
          <dd>{credentials.hasSecondFactor ? '登録済み' : 'まだ登録していない'}</dd>
          <dt>ロック</dt>
          <dd>{locked ? <Mark kind="caution">{`ロック中（${formatTime(credentials.lockedUntil ?? '')} まで）`}</Mark> : 'されていない'}</dd>
        </dl>
        {reasons.map((r) => (
          <p key={r}>{r}</p>
        ))}
        <div className={styles.line}>
          <Button disabled={stale || row.isMe || password !== null} onClick={() => onIssue('password')}>
            仮のパスワードを出す
          </Button>
          <Button disabled={stale || row.isMe || app !== null} onClick={() => onIssue('authenticator')}>
            {credentialLabel('authenticator', row)}
          </Button>
          <Button disabled={stale || row.isMe || !locked} busy={unlocking} busyText="解いています…" onClick={onUnlock}>
            ロックを解く
          </Button>
        </div>
      </div>
    </Panel>
  )
}

// ---- 履歴 ----

type Entry = { readonly key: string; readonly at: string; readonly what: string; readonly by: string; readonly reason: string }

function approvalText(kind: string, by: Person | null): string {
  if (kind === 'before_approval') return '承認の記録なし（この仕組みより前）'
  if (kind === 'self') return '承認：同じ人'
  return by === null ? '' : `承認：${who(by)}`
}
const lineOf = (actor: string, approval: string) => (approval === '' ? actor : `${actor}\n${approval}`)

function entries(row: StaffRow, { usage, roles }: Histories): readonly Entry[] {
  const all: Entry[] = [
    ...usage.map((c, i): Entry => ({
      key: `u${i}`,
      at: c.changedAt,
      what: `利用：${usageText(c.statusBefore)} → ${usageText(c.statusAfter)}`,
      by: lineOf(c.byOperator || c.changedBy === null ? operatorName : who(c.changedBy), approvalText(c.approvalKind, c.approvedBy)),
      reason: c.reason,
    })),
    ...roles.map((c, i): Entry => ({
      key: `r${i}`,
      at: c.changedAt,
      what: `職種：${rolesLine(c.before)} → ${rolesLine(c.after)}`,
      by: lineOf(c.changedBy === null ? operatorName : who(c.changedBy), approvalText(c.approvalKind, c.approvedBy)),
      reason: c.reason,
    })),
  ].sort((a, b) => Date.parse(b.at) - Date.parse(a.at))
  // 登録は、いつもいちばん古い（同じ時刻に付いた職種の行の下に置く）。
  return [...all, { key: 'registered', at: row.registeredAt, what: '登録した', by: row.registeredBy === null ? '登録した人の記録なし' : who(row.registeredBy), reason: '' }]
}

function HistoryCard({ row, histories }: { row: StaffRow; histories: Histories | 'failed' | null }) {
  return (
    <Panel title="履歴" variant="card">
      {histories === null ? (
        <p>履歴を読み込んでいます…</p>
      ) : histories === 'failed' ? (
        <Notice kind="error">履歴を読み込めませんでした。［読み直す］を押してください。</Notice>
      ) : (
        <table className={styles.table}>
          <thead>
            <tr>
              <th scope="col">日時</th>
              <th scope="col">したこと</th>
              <th scope="col">申請した人・承認した人</th>
              <th scope="col">理由</th>
            </tr>
          </thead>
          <tbody>
            {entries(row, histories).map((e) => (
              <tr key={e.key}>
                <td>{formatDateTime(e.at)}</td>
                <td>{e.what}</td>
                <td className={styles.lines}>{e.by}</td>
                <td>
                  <Reason text={e.reason} />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}
