// 申請の一覧と承認（SM4。docs/specs/staff-administration.md 20.7・20.12。見本 design/mocks/sm-changes.html）。一覧の型。
import { useCallback, useContext, useEffect, useEffectEvent, useRef, useState } from 'react'
import { useArrivalFocus } from '../labMatching/reader'
import { Button, formatDateTime, Notice, Table, type Column } from '../ui'
import { getChanges, getPolicy, type Change, type ChangeList, type Policy } from './api'
import { BlockedReason, DecisionDialog, PolicyDialog, type Action } from './ChangeDialogs'
import { ChangeStateLabel, Notices, Reason } from './parts'
import { changeMatches, sortChanges, type ChangeFilter } from './rules'
import styles from './staff.module.css'
import { approvalPolicyText, changeName, changeStateText, changeSummary, rolesLine, stampFull, usageText, who, unknownText } from './text'
import { BeforeSendContext, StaffEnvContext, useAttempt, useFlash, useStaffList, type Flash } from './use'

const filters: readonly { readonly key: ChangeFilter; readonly name: string; readonly counted: boolean; readonly empty: string }[] = [
  { key: 'pending', name: '承認待ち', counted: true, empty: '承認待ちの申請はありません。' },
  { key: 'blocked', name: '承認できない', counted: true, empty: '承認できない申請はありません。' },
  { key: 'decided', name: '済んだもの', counted: false, empty: '済んだ申請はありません。' },
  { key: 'all', name: 'すべて', counted: false, empty: '申請はありません。' },
]

/** 読み（最後に頼んだ読みだけを画面に当てる）。 */
function useRead<T>(read: (attempt: ReturnType<typeof useAttempt>) => Promise<{ kind: string; value?: T }>) {
  const attempt = useAttempt()
  const [value, setValue] = useState<T | null>(null)
  const [failed, setFailed] = useState(false)
  const generation = useRef(0)
  const readRef = useRef(read)
  const reload = useCallback(async (): Promise<T | null> => {
    const mine = ++generation.current
    const got = await readRef.current(attempt)
    if (got.kind === 'gone') return null
    const fresh = got.kind === 'ok' && got.value !== undefined ? got.value : null
    if (mine === generation.current) {
      setFailed(fresh === null)
      if (fresh !== null) setValue(fresh)
    }
    return fresh
  }, [attempt])
  useEffect(() => {
    void reload()
  }, [reload])
  return { value, failed, reload, setValue }
}

export function StaffChangesScreen({ initialId, onInitialUsed, onBack }: {
  /** 開いたときに選んでおく申請（［申請を見る］から）。1度だけ使う。 */
  initialId: string | null
  onInitialUsed: () => void
  onBack: () => void
}) {
  const env = useContext(StaffEnvContext)
  const changes = useRead<ChangeList>((attempt) => attempt(getChanges))
  const policy = useRead<Policy>((attempt) => attempt(getPolicy))
  const staff = useStaffList()
  const flash = useFlash()
  const heading = useRef<HTMLHeadingElement>(null)
  useArrivalFocus(heading)
  const [filter, setFilter] = useState<ChangeFilter>(initialId === null ? 'pending' : 'all')
  const [selectedId, setSelectedId] = useState<string | null>(initialId)
  const [dialog, setDialog] = useState<{ action: Action; change: Change } | 'policy' | null>(null)
  const initialUsed = useEffectEvent(onInitialUsed)
  useEffect(() => {
    initialUsed()
    // 開いたときに1回だけ、枠に持たせた選びを消す。
  }, [])

  const all = changes.value === null ? [] : sortChanges(changes.value.changes)
  const rows = all.filter((c) => changeMatches(filter, c))
  const change = rows.find((c) => c.id === selectedId) ?? null
  const failed = changes.failed || policy.failed || staff.failed
  const reload = () => {
    void changes.reload()
    void policy.reload()
    void staff.reload()
  }
  const finish = (f: Flash, applied?: Policy) => {
    if (applied !== undefined) policy.setValue(applied)
    setDialog(null)
    flash.show(f)
    reload()
  }
  // 決まりは、読めた中でいちばん確かなもの（決まりの口）で出す。
  const selfApproval = policy.value?.selfApproval ?? changes.value?.selfApproval ?? null
  const approvable = (c: Change) => c.canApprove && unknownText(c) === null
  const start = (action: Action, c: Change) => setDialog({ action, change: c })

  return (
    <BeforeSendContext value={flash.clear}>
      <div className={styles.screen}>
        <div className={styles.head}>
          <h1 className={styles.title} ref={heading} tabIndex={-1}>
            申請
          </h1>
          {selfApproval !== null && <span>申請と承認：{approvalPolicyText(selfApproval)}</span>}
          <Button disabled={policy.value === null || policy.failed} onClick={() => setDialog('policy')}>
            この決まりを変える
          </Button>
          <span className={styles.spacer} />
          <Button onClick={onBack}>職員の管理に戻る</Button>
        </div>
        <div className={styles.filters}>
          <div className={styles.seg} role="group" aria-label="絞り込み">
            {filters.map((f) => (
              <button key={f.key} type="button" aria-pressed={filter === f.key} onClick={() => setFilter(f.key)}>
                {f.name}
                {f.counted && changes.value !== null && `（${all.filter((c) => changeMatches(f.key, c)).length}）`}
              </button>
            ))}
          </div>
          <span className={styles.spacer} />
          <Button
            onClick={() => {
              flash.clear()
              reload()
              env.onChanged()
            }}
          >
            一覧を読み直す
          </Button>
        </div>
        <Notices flash={flash} selfApproval={selfApproval === true}>
          {failed && <Notice kind="error">申請を読み込めませんでした。［一覧を読み直す］を押してください。{changes.value !== null && '下は前に読んだ内容です。'}</Notice>}
        </Notices>
        <div className={styles.list}>
          {changes.value === null ? (
            !changes.failed && <p className={styles.message}>申請を読み込んでいます…</p>
          ) : (
            <Table
              caption="申請"
              captionHidden
              columns={columns}
              rows={rows}
              rowKey={(c) => c.id}
              rowLabel={(c) => changeName(c)}
              emptyText={filters.find((f) => f.key === filter)?.empty ?? ''}
              selectedKey={change?.id ?? null}
              onSelect={(c) => setSelectedId(c.id)}
              onRowFocus={(c) => setSelectedId(c.id)}
              onOpen={(c) => {
                setSelectedId(c.id)
                if (!failed && approvable(c)) start('approve', c)
              }}
            />
          )}
        </div>
        <section className={`${styles.band} ${styles.bandLong}`} aria-label="選んだ行の操作">
          {change === null ? <span className={styles.sub}>行を選ぶと、ここに操作が出ます。</span> : <Band change={change} stale={failed} list={staff.list} approvable={approvable(change)} onOpenStaff={env.openStaff} onStart={(action) => start(action, change)} />}
        </section>
      </div>
      {dialog === 'policy' && policy.value !== null && <PolicyDialog policy={policy.value} list={staff.list} reloadChanges={changes.reload} reloadPolicy={policy.reload} onFinish={finish} onCancel={() => setDialog(null)} />}
      {dialog !== null && dialog !== 'policy' && (
        <DecisionDialog
          key={`${dialog.action}-${dialog.change.id}`}
          action={dialog.action}
          change={dialog.change}
          list={staff.list}
          reloadStaff={staff.reload}
          reloadChanges={changes.reload}
          onFinish={finish}
          onCancel={() => setDialog(null)}
        />
      )}
    </BeforeSendContext>
  )
}

function Band({ change, stale, list, approvable, onOpenStaff, onStart }: {
  change: Change
  stale: boolean
  list: ReturnType<typeof useStaffList>['list']
  approvable: boolean
  onOpenStaff: (staffId: string) => void
  onStart: (action: Action) => void
}) {
  const { target, decision } = change
  const mine = change.requester.userId === useContext(StaffEnvContext).myUserId
  const decided = decision !== null || ['approved', 'rejected', 'withdrawn'].includes(change.status)
  const unknown = unknownText(change)
  const what = changeSummary(change)
  // 自分の申請で、自分では承認できないときは、承認のボタンを出さない（20.7）。
  const showApprove = !decided && (!mine || change.canApprove || change.approveBlockedBy !== 'own_request')
  return (
    <>
      <div className={styles.bandText}>
        <span className={styles.bandWho}>
          <strong>{target === null ? '医療機関の決まり' : target.displayName}</strong>
          {target !== null && <span className={`${styles.mono} ${styles.breakAll}`}>{target.userId}</span>}
          {target !== null && <span>{`${rolesLine(target.roles)}・${usageText(target.usageStatus)}`}</span>}
          <span>
            {what.what.join('・')}
            {what.values !== null && `（${what.values}）`}
          </span>
        </span>
        <span className={styles.breakAll}>
          申請：{who(change.requester)}。理由：
          <Reason text={change.reason} />
        </span>
        {decision !== null && (
          <span className={styles.breakAll}>
            {changeStateText(change.status)}：{stampFull(decision.decidedAt, decision.decidedBy)}
            {decision.reason !== null && (
              <>
                。理由：
                <Reason text={decision.reason} />
              </>
            )}
          </span>
        )}
        {!decided && unknown !== null && <span>{unknown}</span>}
        {!decided && change.approveBlockedBy !== null && (
          <div className={styles.gap}>
            <BlockedReason by={change.approveBlockedBy} change={change} list={list} />
          </div>
        )}
      </div>
      {target !== null && (
        <div className={styles.bandActions}>
          <Button onClick={() => onOpenStaff(target.staffId)}>職員を開く</Button>
        </div>
      )}
      {!decided && (
        <div className={styles.bandHeavy}>
          {mine ? (
            <Button disabled={stale || !change.canWithdraw} onClick={() => onStart('withdraw')}>
              取り下げる
            </Button>
          ) : (
            <Button disabled={stale || !change.canReject} onClick={() => onStart('reject')}>
              却下する
            </Button>
          )}
          {showApprove && (
            <Button variant="heavy" disabled={stale || !approvable} onClick={() => onStart('approve')}>
              内容を確かめて承認する
            </Button>
          )}
        </div>
      )}
    </>
  )
}

const columns: readonly Column<Change>[] = [
  { key: 'state', header: '状態', cell: (c) => <ChangeStateLabel status={c.status} /> },
  {
    key: 'what',
    header: '申請の中身',
    cell: (c) => {
      const { what, values } = changeSummary(c)
      return (
        <span className={styles.cell}>
          <strong>{what.join('・')}</strong>
          {values !== null && <span>{values}</span>}
        </span>
      )
    },
  },
  {
    key: 'target',
    header: '対象の職員',
    cell: (c) =>
      c.target === null ? (
        '医療機関'
      ) : (
        <span className={styles.cell}>
          <strong className={styles.breakAll}>
            {c.target.displayName}
            {c.targetIsMe && '（あなた）'}
          </strong>
          <span className={`${styles.mono} ${styles.breakAll}`}>{c.target.userId}</span>
        </span>
      ),
  },
  {
    key: 'requester',
    header: '申請した人',
    cell: (c) => (
      <span className={styles.cell}>
        <span className={styles.breakAll}>{c.requester.displayName}</span>
        <span className={`${styles.mono} ${styles.breakAll}`}>{c.requester.userId}</span>
      </span>
    ),
  },
  {
    key: 'when',
    header: '申請した日時・期限',
    cell: (c) => (
      <span className={styles.cell}>
        <span>{formatDateTime(c.requestedAt)}</span>
        <span className={styles.sub}>期限 {formatDateTime(c.expiresAt)}</span>
      </span>
    ),
  },
]
