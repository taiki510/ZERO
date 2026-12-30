// 職員の一覧（SM1。docs/specs/staff-administration.md 20.4・20.12。見本 design/mocks/sm-list.html）。一覧の型。
import { useContext, useRef, useState } from 'react'
import { useArrivalFocus } from '../labMatching/reader'
import { Button, formatDateTime, formatTime, Mark, Notice, StateLabel, Table, type Column } from '../ui'
import { saveCsv, type StaffList, type StaffRow } from './api'
import { Notices, UsageLabel } from './parts'
import { isLockedOut, matches, sortStaff, temporaryExpired, usageBlocked, type StaffFilter, type UsageOp } from './rules'
import styles from './staff.module.css'
import { changeSummary, forbiddenText, rolesLine, sessionText, usageOpName, who } from './text'
import { UsageDialog, type Finish } from './UsageDialog'
import { BeforeSendContext, StaffEnvContext, useAttempt, useFlash, useStaffList, useUnlock } from './use'

const filters: readonly { readonly key: StaffFilter; readonly name: string; readonly empty: string }[] = [
  { key: 'usable', name: '無効を除く', empty: '無効でない職員はいません。' },
  { key: 'waiting', name: '準備中・承認待ち', empty: '準備中・承認待ちの職員はいません。' },
  { key: 'suspended', name: '利用停止中', empty: '利用停止中の職員はいません。' },
  { key: 'disabled', name: '無効', empty: '無効の職員はいません。' },
  { key: 'all', name: 'すべて', empty: '職員はいません。' },
]

/** 絞り込みと選んだ人は枠が持つ（職員を開いて戻ったときに、同じ行を選んだままにする）。 */
export function StaffListScreen({ filter, onFilter, selectedId, onSelect, onOpen, onRegister }: {
  filter: StaffFilter
  onFilter: (filter: StaffFilter) => void
  selectedId: string | null
  onSelect: (staffId: string) => void
  onOpen: (staffId: string) => void
  onRegister: () => void
}) {
  const env = useContext(StaffEnvContext)
  const staff = useStaffList()
  const { list, failed } = staff
  const flash = useFlash()
  const { unlock, busy: unlocking } = useUnlock(staff, flash)
  const heading = useRef<HTMLHeadingElement>(null)
  useArrivalFocus(heading)
  const [dialog, setDialog] = useState<{ op: UsageOp; row: StaffRow; list: StaffList } | null>(null)
  const [saving, setSaving] = useState(false)
  const attempt = useAttempt()

  const all = list === null ? [] : sortStaff(list.staff)
  const rows = all.filter((r) => matches(filter, r))
  const row = rows.find((r) => r.staffId === selectedId) ?? null
  const op: UsageOp = row?.usageStatus === 'suspended' ? 'resume' : row?.usageStatus === 'disabled' ? 'reactivate' : 'suspend'
  const locked = row !== null && list !== null && isLockedOut(row, list.asOf)

  const finish: Finish = (f, patch) => {
    if (dialog !== null && patch !== undefined) staff.patch(dialog.row.staffId, patch)
    setDialog(null)
    flash.show(f)
    void staff.reload()
  }
  async function save(from: Element) {
    if (saving) return
    setSaving(true)
    flash.clear()
    const count = list?.staff.length ?? 0
    const got = await attempt(async () => ({ ok: true, status: 200, value: await saveCsv('/api/admin/staff/export') }))
    if (got.kind === 'gone') return
    setSaving(false)
    if (got.kind === 'ok' && got.value) flash.show({ kind: 'done', body: `無効の人を含む全員（${count}人）を保存しました（${formatTime(new Date())}）。`, from })
    else flash.show({ kind: 'error', body: got.kind === 'forbidden' ? forbiddenText : 'CSVを保存できませんでした。もう一度［CSVで保存する］を押してください。', from })
  }

  return (
    <BeforeSendContext value={flash.clear}>
      <div className={styles.screen}>
        <div className={styles.head}>
          <h1 className={styles.title} ref={heading} tabIndex={-1}>
            職員の管理
          </h1>
          <span className={styles.spacer} />
          <Button variant="primary" onClick={onRegister}>
            職員を登録する
          </Button>
        </div>
        <div className={styles.filters}>
          <div className={styles.seg} role="group" aria-label="絞り込み">
            {filters.map((f) => (
              <button key={f.key} type="button" aria-pressed={filter === f.key} onClick={() => onFilter(f.key)}>
                {f.name}
                {list !== null && `（${all.filter((r) => matches(f.key, r)).length}）`}
              </button>
            ))}
          </div>
          <span className={styles.spacer} />
          {list !== null && <span className={styles.sub}>{formatTime(list.asOf)} 時点の内容</span>}
          <Button
            onClick={() => {
              flash.clear()
              void staff.reload()
            }}
          >
            一覧を読み直す
          </Button>
          <Button onClick={(e) => void save(e.currentTarget)} busy={saving} busyText="保存しています…">
            CSVで保存する
          </Button>
        </div>
        <Notices flash={flash} selfApproval={list?.selfApproval === true}>
          {failed && <Notice kind="error">職員の一覧を読み込めませんでした。［一覧を読み直す］を押してください。{list !== null && `下は ${formatTime(list.asOf)} に読んだ内容です。`}</Notice>}
        </Notices>
        <div className={styles.list}>
          {list === null ? (
            !failed && <p className={styles.message}>職員の一覧を読み込んでいます…</p>
          ) : (
            <Table
              caption="職員"
              captionHidden
              columns={columns(list)}
              rows={rows}
              rowKey={(r) => r.staffId}
              rowLabel={(r) => who(r)}
              emptyText={filters.find((f) => f.key === filter)?.empty ?? ''}
              selectedKey={row?.staffId ?? null}
              onSelect={(r) => onSelect(r.staffId)}
              onRowFocus={(r) => onSelect(r.staffId)}
              onOpen={(r) => onOpen(r.staffId)}
            />
          )}
        </div>
        <section className={styles.band} aria-label="選んだ行の操作">
          {row === null || list === null ? (
            <span className={styles.sub}>行を選ぶと、ここに操作が出ます。</span>
          ) : (
            <>
              <div className={styles.bandText}>
                <span className={styles.bandWho}>
                  <strong>{row.displayName}</strong>
                  {row.isMe && <span>（あなた）</span>}
                  <span className={`${styles.mono} ${styles.breakAll}`}>{row.userId}</span>
                </span>
                <span className={styles.bandWho}>
                  <span>{rolesLine(row.roles)}</span>
                  <UsageLabel status={row.usageStatus} />
                  <span>{sessionText(row)}</span>
                </span>
              </div>
              <div className={styles.bandActions}>
                <Button onClick={() => onOpen(row.staffId)}>職員を開く</Button>
                <Button disabled={!locked || row.isMe || failed} busy={unlocking} busyText="解いています…" onClick={() => void unlock(row)}>
                  ロックを解く
                </Button>
                {op === 'reactivate' && row.pendingChanges.length > 0 && <Button onClick={() => env.openChanges(row.pendingChanges[0].id)}>申請を見る</Button>}
              </div>
              <div className={styles.bandHeavy}>
                <Button variant="heavy" disabled={failed || usageBlocked(op, row) !== null} disabledReason={usageBlocked(op, row) ?? undefined} onClick={() => setDialog({ op, row, list })}>
                  {usageOpName[op]}
                </Button>
              </div>
            </>
          )}
        </section>
      </div>
      {dialog !== null && <UsageDialog key={`${dialog.op}-${dialog.row.staffId}`} op={dialog.op} opened={dialog.row} openedList={dialog.list} reload={staff.reload} reloadLabel="一覧を読み直す" onFinish={finish} onCancel={() => setDialog(null)} />}
    </BeforeSendContext>
  )
}

const columns = (list: StaffList): readonly Column<StaffRow>[] => [
  { key: 'usage', header: '利用', noWrap: true, cell: (r) => <UsageLabel status={r.usageStatus} /> },
  {
    key: 'who',
    header: '氏名・利用者ID',
    cell: (r) => (
      <span className={styles.cell}>
        <strong className={styles.breakAll}>
          {r.displayName}
          {r.isMe && '（あなた）'}
        </strong>
        <span className={`${styles.mono} ${styles.breakAll}`}>{r.userId}</span>
      </span>
    ),
  },
  { key: 'roles', header: '職種', cell: (r) => rolesLine(r.roles) },
  {
    key: 'login',
    header: 'ログイン',
    cell: (r) => (
      <span className={styles.cell}>
        <span>{sessionText(r)}</span>
        <span className={`${styles.sub} ${styles.oneLine}`}>最後のログイン：{r.lastLoginAt === null ? 'まだない' : formatDateTime(r.lastLoginAt)}</span>
      </span>
    ),
  },
  { key: 'marks', header: '印・申請', cell: (r) => <Marks row={r} asOf={list.asOf} /> },
]

function Marks({ row, asOf }: { row: StaffRow; asOf: string }) {
  const { credentials } = row
  return (
    <span className={styles.marks}>
      {isLockedOut(row, asOf) && <Mark kind="caution">{`ロック中（${formatTime(credentials.lockedUntil ?? '')} まで）`}</Mark>}
      {row.usageStatus !== 'disabled' && credentials.status === 'not_issued' && <Mark kind="neutral">最初のログインの準備中</Mark>}
      {row.usageStatus !== 'disabled' && credentials.status === 'awaiting_reissue' && <Mark kind="neutral">ログインの準備のやり直しが要る</Mark>}
      {row.usageStatus !== 'disabled' && !['active', 'not_issued', 'awaiting_reissue'].includes(credentials.status) && <Mark kind="caution">{`不明な状態（${credentials.status}）`}</Mark>}
      {row.usageStatus !== 'disabled' && temporaryExpired(row, asOf) && <Mark kind="caution">仮のパスワードの期限切れ</Mark>}
      {row.sharedUserIdSuspected && <Mark kind="neutral">共用に見える利用者ID</Mark>}
      {row.pendingChanges.map((c) => (
        <StateLabel key={c.id} kind="unconfirmed">{`申請：${changeSummary({ ...c, settingKey: null }).what.join('・')}：承認待ち`}</StateLabel>
      ))}
    </span>
  )
}
