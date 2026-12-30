// 職員の管理の画面・窓で共通の部品（docs/specs/staff-administration.md 20.6・20.12）。
import { useContext, useEffect, useRef, useState, type ReactNode, type Ref } from 'react'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, formatDateTime, formatTime, Mark, Notice, StateLabel, TextArea, type NoticeKind } from '../ui'
import { getUsageHistory, type StaffList, type StaffRow, type Submitted, type UsageChange } from './api'
import { candidates, hasRole, sameNames, temporaryExpired, hasOnlyThem, onlyThem } from './rules'
import styles from './staff.module.css'
import { anotherAdmin, changeName, changeStateText, operatorName, rolesLine, selfApprovalWarning, sessionTextAt, stampFull, usageText, who, whoSan } from './text'
import { BeforeSendContext, StaffEnvContext, useAttempt, type FlashState } from './use'

/** 利用の状態のラベル。無効と利用停止中は、色でなく文字と形で見分ける。 */
export function UsageLabel({ status }: { status: string }) {
  return <StateLabel kind={status === 'active' ? 'plain' : status === 'disabled' ? 'voided' : 'unconfirmed'}>{usageText(status)}</StateLabel>
}

const notApplied: readonly string[] = ['rejected', 'withdrawn', 'expired', 'stale', 'requester_changed']
/** 申請の状態のラベル（ui-guidelines.md 4節）。変わらなかった・承認できない申請は灰系の地にし、「承認済み」と見分ける。 */
export function ChangeStateLabel({ status }: { status: string }) {
  return <StateLabel kind={status === 'pending' ? 'unconfirmed' : notApplied.includes(status) ? 'voided' : 'plain'}>{changeStateText(status)}</StateLabel>
}

/** 書かれた理由。改行を保って出し（UI-8-10）、改行があれば次の行から始める（文の途中に続けると、1行目だけが離れて見える）。 */
export function Reason({ text }: { text: string }) {
  return <span className={text.includes('\n') ? `${styles.reason} ${styles.reasonLines}` : styles.reason}>{text}</span>
}

/** 対象の職員の枠（患者の枠の代わり）。氏名は 20px、利用者ID・職種・利用・ログイン中かを必ず並べる。 */
export function TargetBox({ row, asOf }: { row: Pick<StaffRow, 'displayName' | 'userId' | 'roles' | 'usageStatus'> & Partial<Pick<StaffRow, 'session'>>; asOf: string | null }) {
  return (
    <section className={styles.target} aria-label="対象の職員">
      <span className={styles.targetName}>{row.displayName}</span>
      <span className={`${styles.mono} ${styles.breakAll}`}>{row.userId}</span>
      <span>{rolesLine(row.roles)}</span>
      <UsageLabel status={row.usageStatus} />
      {row.session !== undefined && asOf !== null && <span>{sessionTextAt(row as StaffRow, asOf)}</span>}
    </section>
  )
}

/** 同じ氏名の職員がほかにいるときの注意（取り違え・二重の登録の手がかり。無効の人も数える）。 */
export function SameName({ staff, name, exceptId, extra }: { staff: readonly StaffRow[]; name: string; exceptId: string | null; extra?: (same: StaffRow) => ReactNode }) {
  const same = sameNames(staff, name, exceptId)
  if (same.length === 0) return null
  return (
    <div className={styles.same}>
      <Mark kind="identity">{`同じ氏名の職員がほかに${same.length}人います`}</Mark>
      {same.map((s) => (
        <span key={s.staffId}>
          <span className={`${styles.mono} ${styles.breakAll}`}>{s.userId}</span>（{rolesLine(s.roles)}・{usageText(s.usageStatus)}）{extra?.(s)}
        </span>
      ))}
    </div>
  )
}

// ---- 承認できる人がいないとき（20.12） ----

function CandidateLine({ row, asOf }: { row: StaffRow; asOf: string }) {
  const env = useContext(StaffEnvContext)
  const attempt = useAttempt()
  const [stop, setStop] = useState<UsageChange | null>(null)
  const suspended = row.usageStatus === 'suspended'
  useEffect(() => {
    if (!suspended) return
    let mine = true
    void attempt(() => getUsageHistory(row.staffId)).then((got) => {
      if (mine && got.kind === 'ok') setStop(got.value[0] ?? null)
    })
    return () => {
      mine = false
    }
  }, [attempt, row.staffId, suspended])
  const open = <Button onClick={() => env.openStaff(row.staffId)}>職員を開く</Button>
  const head = `${whoSan(row)}は管理者ですが、`
  if (suspended)
    return (
      <p>
        {head}利用停止中です
        {stop !== null && stop.statusAfter === 'suspended' ? (
          <>
            （{stampFull(stop.changedAt, stop.byOperator ? null : stop.changedBy)}
            <Reason text={`「${stop.reason}」）。`} />
          </>
        ) : (
          '。'
        )}
        <strong>承認のためだけに、停止を解除しないでください。</strong>
        本人がまた使うときは、停止を解除すると承認できます。端末をなくした・だれかに使われたおそれで止めたときは、先に仮のパスワードと認証アプリを替えてください。戻らないときは、運用者に伝えてください。
      </p>
    )
  if (row.credentials.status !== 'active')
    return (
      <p>
        {head}最初のログインの準備中です。準備が済むと承認できます。 {open}
      </p>
    )
  if (!row.credentials.hasSecondFactor)
    return (
      <p>
        {head}認証アプリが登録されていないので、ログインできません。登録すると承認できます。 {open}
      </p>
    )
  return (
    <p>
      {head}
      {temporaryExpired(row, asOf) ? '仮のパスワードの期限が切れているので、ログインできません。出し直すと承認できます。' : '今はログインできません。ログインできるようになると承認できます。'} {open}
    </p>
  )
}

/**
 * 「承認できる管理者がいません。」と、承認できるようにする道。だれを止めた・外したかに触れるので、対象の本人は候補に出さず、
 * 止めた人を承認のためだけに戻すことを勧めない。
 */
export function NoApprover({ list, target, kind }: { list: StaffList; target: StaffRow | null; kind: string }) {
  const found = candidates(list, target?.staffId ?? null)
  const stuck = target !== null && !target.isMe && hasRole(target.roles, 'admin') && target.usageStatus !== 'disabled' && !target.usableAdmin ? target : null
  const askDisable = stuck === null ? '' : `${operatorName}に「${who(stuck)}を無効にしてほしい」と伝えてください。`
  return (
    <Notice kind="warning">
      <div className={styles.gap}>
        <p>承認できる管理者がいません。</p>
        {found.length > 0 ? (
          found.map((c) => <CandidateLine key={c.staffId} row={c} asOf={list.asOf} />)
        ) : stuck !== null ? (
          <p>
            {stuck.usageStatus === 'suspended' ? (
              <>
                {whoSan(stuck)}は停止のままなので、ログインはできません。<strong>停止を解除しないでください。</strong>
              </>
            ) : (
              '先に利用を停止してください。'
            )}
            {kind === 'disable' ? `無効にするには、${askDisable}無効になったら、この申請は要りません。` : `本人がまた働くなら、使えるようになってから申請してください。戻らないなら、${askDisable}`}
          </p>
        ) : (
          <p>
            {operatorName}に「管理者が1人なので、申請と承認を同じ人が行えるようにしてほしい」と伝えてください。
            {kind === 'self_approval' ? '運用者が変えれば、この申請は要りません。' : 'その後、この申請を自分で承認できます。'}
          </p>
        )}
      </div>
    </Notice>
  )
}

/** 申請になった後のお知らせ（202）。完了の形にせず、まだ変わっていないことを必ず書く（20.6）。 */
export function SubmittedBody({ submitted, list, approvers }: { submitted: Submitted; list: StaffList; approvers: readonly StaffRow[] }) {
  const { change } = submitted
  const nobody = submitted.approversAvailable === 0
  return (
    <div className={styles.gap}>
      <p>
        {changeName(change)}を出しました（{formatTime(change.requestedAt)}）。<strong>まだ変わっていません。</strong>
        {!nobody && `${anotherAdmin(approvers)}に承認を頼んでください。`}期限は {formatDateTime(change.expiresAt)} です。
      </p>
      {nobody && <NoApprover list={list} target={list.staff.find((s) => s.staffId === change.target?.staffId) ?? null} kind={change.kind} />}
    </div>
  )
}

/** 結果の知らせの文と、続けて押せる操作。 */
export function FlashLine({ children, actions }: { children: ReactNode; actions?: ReactNode }) {
  return (
    <div className={styles.line}>
      <span>{children}</span>
      {actions}
    </div>
  )
}

// ---- 知らせの置き場 ----

/**
 * 窓を閉じた直後の2度押しが、下の行・ボタンに当たらないようにする透明の覆い（SM-V14）。短い間だけ置く。
 * 押してもフォーカスを奪わないよう、mousedown の既定の動きを止める。キーボードの操作は止めない。
 */
const shieldMs = 600
export function ClickShield() {
  const [on, setOn] = useState(true)
  useEffect(() => {
    const timer = window.setTimeout(() => setOn(false), shieldMs)
    return () => window.clearTimeout(timer)
  }, [])
  return on ? <div className={styles.shield} aria-hidden="true" onMouseDown={(e) => e.preventDefault()} /> : null
}

/** 一覧・札の上に留めた知らせの置き場。何もなければ、すき間も作らない。 */
export function Notices({ flash, selfApproval, children }: { flash: FlashState; selfApproval: boolean; children?: ReactNode }) {
  const { shown, area } = flash
  const has = shown !== null || selfApproval || (children !== undefined && children !== null && children !== false)
  return (
    <>
      <div ref={area} tabIndex={-1} className={has ? styles.notices : styles.noNotices}>
        {shown !== null && (
          <Notice key={shown.n} kind={shown.kind}>
            {shown.body}
          </Notice>
        )}
        {children}
        {selfApproval && <Notice kind="warning">{selfApprovalWarning}</Notice>}
      </div>
      {shown?.fromDialog === true && <ClickShield key={shown.n} />}
    </>
  )
}

// ---- 確かめの窓の組み立て ----

/** 窓の中の知らせ。断られた・できなかったは error、先に変わった・結果が分からないは warning（見本 sm-states.html）。 */
export type WindowMessage = { readonly kind: Extract<NoticeKind, 'error' | 'warning'>; readonly body: ReactNode; readonly actions?: ReactNode } | null

/** 窓の中の知らせ（結果が分からない・先に変わった・断られた）。押せない理由と同じ場所に、スクロールさせずに出す。窓に並ぶ注意の文と、見出しの文字で見分ける。 */
function MessageLine({ message }: { message: NonNullable<WindowMessage> }) {
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const active = document.activeElement
    // 待つ間に欄へ移って書いていれば、奪わない。
    if (!(active instanceof HTMLInputElement || active instanceof HTMLTextAreaElement)) ref.current?.focus()
  }, [message])
  return (
    <div ref={ref} tabIndex={-1} className={styles.windowMessage}>
      <Notice kind={message.kind}>
        <div className={styles.line}>
          <div>{message.body}</div>
          {message.actions}
        </div>
      </Notice>
    </div>
  )
}

/** 職員の管理の確かめの窓（VD-5-7）。枠・起きること・知らせ・押せない理由・下の列は留め、中身だけがスクロールする。 */
export function OperationDialog({ title, target, happens, children, bodyLabel, message, cannot, cancelLabel = 'やめる', runLabel, busyText, busy, onRun, onCancel, primary = false }: {
  title: string
  target: ReactNode
  happens?: ReactNode
  children: ReactNode
  bodyLabel: string
  message: WindowMessage
  /** 押せない理由。null なら押せる。 */
  cannot: string | null
  cancelLabel?: string
  runLabel: string
  busyText: string
  busy: boolean
  onRun: () => void
  onCancel: () => void
  primary?: boolean
}) {
  const beforeSend = useContext(BeforeSendContext)
  return (
    <Dialog title={title} onCancel={busy ? undefined : onCancel} focusTitle>
      {target}
      {happens !== undefined && <div className={styles.happens}>{happens}</div>}
      <DialogBody label={bodyLabel}>
        <div className={styles.gap}>{children}</div>
      </DialogBody>
      {message !== null && <MessageLine message={message} />}
      {cannot !== null && !busy && <DialogCannot>{cannot}</DialogCannot>}
      <DialogActions
        cancel={
          <Button onClick={onCancel} disabled={busy}>
            {cancelLabel}
          </Button>
        }
        action={
          <Button variant={primary ? 'primary' : 'heavy'} onClick={() => {
              beforeSend()
              onRun()
            }} disabled={cannot !== null} busy={busy} busyText={busyText}>
            {runLabel}
          </Button>
        }
      />
    </Dialog>
  )
}

// ---- 理由 ----

const readBySelf = '本人も、後で［自分のアカウント］で読みます。患者の名前などは書かないでください。'
const readByApprover = '承認する管理者と、本人が読みます。患者の名前などは書かないでください。'
export function ReasonField({ value, onChange, hint, submits, extra, ref, error }: { value: string; onChange: (value: string) => void; hint?: string; submits: boolean; extra?: string; ref?: Ref<HTMLTextAreaElement>; error?: string | null }) {
  return <TextArea ref={ref} label="理由" labelNote="（必須）" fill rows={2} value={value} error={error} hint={`${hint ?? (submits ? readByApprover : readBySelf)}${extra ?? ''}`} onChange={(e) => onChange(e.target.value)} />
}

export function CheckLine({ checked, onChange, children }: { checked: boolean; onChange: (checked: boolean) => void; children: string }) {
  return (
    <label className={styles.check}>
      <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} />
      <span>{children}</span>
    </label>
  )
}

// ---- 本人にしかできないこと（無効にする窓と、その承認の窓。15節の表と同じ中身） ----

const notOthers = 'ほかの人がこの人の名前で片付けてはいけません（だれが確定したかが、事実と違ってしまいます）。'
export const resultsLeft = 'この人が確認する検査結果は、ほかの医師が「全部の未確認」から確認できます。医師に伝えてください。'

/**
 * 本人にしかできないこと。before は、いつまでに片付けるか（「申請を出す前に」「承認する前に」）。
 */
export function OnlyThem({ roles, usageStatus, isMe, before }: { roles: readonly string[]; usageStatus: string; isMe: boolean; before: string }) {
  if (!hasOnlyThem(roles)) return null
  return (
    <Notice kind="warning">
      <div className={styles.gap}>
        <p>次のことは、{isMe ? 'あなた' : '本人'}にしかできません。</p>
        <ul className={styles.items}>
          {Object.entries(onlyThem)
            .filter(([role]) => roles.includes(role))
            .flatMap(([role, items]) => items.map((item) => <li key={`${role}-${item}`}>{item}</li>))}
        </ul>
        {isMe ? (
          <p>残っていれば、{before}片付けてください。承認された後は、だれも片付けられません。</p>
        ) : usageStatus === 'suspended' ? (
          <p>
            残っていれば、停止を解除して、<strong>本人に</strong>片付けてもらってください。本人が来られなくても、{notOthers}来られないときは、停止のままにするか、残っていることを理由に書いて進んでください。
          </p>
        ) : (
          <p>
            残っていれば、{before}、本人に片付けてもらってください。{notOthers}
          </p>
        )}
      </div>
    </Notice>
  )
}

/** 無効から戻すときの注意（申請の窓と承認の窓で同じ）。 */
export const ComeBackWarning = () => (
  <Notice kind="warning">
    <strong>本人がまた働くときだけ</strong>戻してください。残った記録や指示を片付けるために、ほかの人が使ってはいけません（だれが確定したかが、事実と違ってしまいます）。
  </Notice>
)
export const comeBackCheck = '本人がまた働くことを確かめた'

/** ログイン中の人の画面を終わらせるときの注意（停止・仮のパスワード・認証アプリ）。画面ロック中でも出す（診察の途中のことがある）。 */
export function LoggedInWarning({ row }: { row: StaffRow }) {
  if (row.session.state === 'none') return null
  return <Notice kind="warning">今ログイン中です{row.session.state === 'locked' && '（画面ロック中）'}。保存していない入力は失われます。診察中でないかを確かめてください。</Notice>
}

/** 職種が付く・外れるときの注意（20.6）。変えた後の職種でもできることは、「できなくなる」と書かない。 */
export function RolesWarnings({ before, after, approving = false }: { before: readonly string[]; after: readonly string[]; approving?: boolean }) {
  const on = (r: string) => !hasRole(before, r) && hasRole(after, r)
  const off = (r: string) => hasRole(before, r) && !hasRole(after, r)
  // 予診の訂正・取消は、記録した本人が医師・看護師・管理栄養士のどれかの職種を持っていればできる。
  const preinterview = !['physician', 'nurse', 'dietitian'].some((r) => hasRole(after, r)) && (off('nurse') || off('dietitian'))
  const lines = [
    ...(on('physician') ? ['処方・検査の指示・記録を、医師として確定できるようになります。', ...(approving ? ['この人が医師であることを確かめてください。'] : [])] : []),
    ...(on('admin') ? ['職員の登録・停止と、ほかの人の仮のパスワードを出せるようになります。'] : []),
    ...(off('physician') ? ['この人が書いた記録・処方・指示は、書きかけの確定と破棄も、確定したものの訂正と取消も、だれにもできなくなります。先に本人に片付けてもらってください。'] : []),
    ...(preinterview ? ['この人が記録した予診は、訂正も取消もできなくなります。'] : []),
    ...(off('dietitian') ? ['この人が書いた栄養指導の記録は、確定・破棄・訂正・取消ができなくなります。'] : []),
  ]
  if (lines.length === 0) return null
  return (
    <Notice kind="warning">
      <div className={styles.gap}>
        {lines.map((line) => (
          <p key={line}>{line}</p>
        ))}
      </div>
    </Notice>
  )
}

/** 変わるところ（「付く：医師」）。2px の実線の枠で囲む。色だけで表さない。 */
export function Diff({ items }: { items: readonly string[] }) {
  if (items.length === 0) return <span>変わるところはありません</span>
  return (
    <span className={styles.diffs}>
      {items.map((d) => (
        <span key={d} className={styles.diff}>
          {d}
        </span>
      ))}
    </span>
  )
}

export function BeforeAfter({ now, after, changes, labels = ['今', '変えた後', '変わるところ'] }: { now: ReactNode; after: ReactNode; changes?: ReactNode; labels?: readonly [string, string, string] }) {
  return (
    <dl className={styles.kv}>
      <dt>{labels[0]}</dt>
      <dd>{now}</dd>
      <dt>{labels[1]}</dt>
      <dd>{after}</dd>
      {changes !== undefined && (
        <>
          <dt>{labels[2]}</dt>
          <dd>{changes}</dd>
        </>
      )}
    </dl>
  )
}
