// 安全設定の確かめ（SM6。docs/specs/staff-administration.md 11.2・20.11・20.12。見本 design/mocks/sm-review.html）。読み物の型に、下に留めた操作の帯。
// 前回確かめた時点からの、安全設定と職員の差を読み、まとまりごとに「見た」を入れてから、確かめたと記録する。
// 見ていない変更を「確かめた」にしないために：
// - 送るのは、いま画面に出している内容のハッシュだけ。読み直したら、内容もハッシュも同じでも、チェックを全部外す（記録がない差が増えても、ハッシュは変わらない）。
// - 読むのは、開いたとき・［読み直す］・記録の後だけ。自動では読み直さない（チェックの途中で行が変わる）。
// - 記録の結果は、サーバーの答えか、読み直した「前回」で分かることだけを言う。
import { useCallback, useContext, useEffect, useId, useRef, useState } from 'react'
import { useArrivalFocus } from '../labMatching/reader'
import { Button, formatDateTime, formatTime, Mark, Notice, Panel } from '../ui'
import { getSecurityDiff, postSecurityReview, type Difference, type SecurityDiff } from './api'
import { Notices, Reason } from './parts'
import {
  alsoUnrecorded, cellsOf, changedRows, changeLine, doubtfulText, groupsOf, groupTitle, isMeasurementChange, isOperatorAction, itemName, measurementChangeLine, noChangeText, noValue, reviewMoved, seenText,
  selfApprovalNow, unknownCategory, unrecordedText, unrecordedValue, valueText, type Group, type GroupKey,
} from './reviewText'
import styles from './staff.module.css'
import review from './securityReview.module.css'
import { operatorName, who } from './text'
import { StaffEnvContext, useAttempt, useFlash, type Attempt, type Flash } from './use'

/** 画面に出している内容。チェックと「読んだ後に変わった」の印は、この内容についてのもの（読み直したら丸ごと替える）。 */
type Shown = {
  readonly diff: SecurityDiff
  readonly checked: ReadonlySet<CheckKey>
  readonly changed: ReadonlySet<Difference>
  /** 記録の応答（200）の時刻。ある間は、チェックを出さず、もう一度は記録させない。応答がなく、読み直して記録済みと分かったときは入れない。 */
  readonly recordedAt: string | null
}
/** none は、差が1つもないときの「前回から変わっていないことを見た」。 */
type CheckKey = GroupKey | 'none'

/** 読み直すまで答えの出ない、記録の結果。sent は、送ったときに画面に出していた内容。 */
type Pending = { readonly why: 'conflict' | 'unknown'; readonly sent: SecurityDiff } | null

const loadFailed = '安全設定を読み込めませんでした。［読み直す］を押してください。'
const notAllowed = 'この操作の権限がありません。必要なら管理者に頼んでください。'
const none: ReadonlySet<never> = new Set()
const checksOf = (groups: readonly Group[]): readonly CheckKey[] => (groups.length === 0 ? ['none'] : groups.map((g) => g.key))

type Message = Pick<Flash, 'kind' | 'body'>

/** 読めた内容で、待っていた記録の結果に答えを出す。言い切れるのは、送る前に読んだ「前回」から何が変わったかだけ。 */
function resolve(pending: Pending, diff: SecurityDiff, myUserId: string): { readonly shown: Shown; readonly message: Message | null } {
  const fresh: Shown = { diff, checked: none, changed: none, recordedAt: null }
  if (pending === null) return { shown: fresh, message: null }
  const changed = changedRows(pending.sent, diff)
  if (pending.why === 'conflict')
    return {
      shown: { ...fresh, changed },
      message: { kind: 'warning', body: `読んだ後に、設定か職員が変わりました。まだ記録していません。${changed.size > 0 ? '変わったところ' : '全部'}を見て、もう一度チェックを入れてください。` },
    }
  const last = diff.previous
  if (last === null || !reviewMoved(pending.sent, diff))
    return { shown: { ...fresh, changed }, message: { kind: 'warning', body: '確かめたと記録できたか、確かめられませんでした。読み直したところ、まだ記録されていません。もう一度見て、チェックを入れてください。' } }
  const at = formatTime(last.reviewedAt)
  if (last.reviewedBy.userId === myUserId) return { shown: fresh, message: { kind: 'info', body: `安全設定は、${at} にあなたが確かめたと記録されています。` } }
  return {
    shown: fresh,
    message: { kind: 'warning', body: `あなたの記録が残ったか、確かめられませんでした。最後の記録は、${who(last.reviewedBy)}の ${at} です。自分も記録するなら、もう一度見て、チェックを入れてください。` },
  }
}

/** 読めなかったときの文。待っていた記録の結果があれば、分かっていることを先に言う。 */
function unreadText(pending: Pending): string {
  if (pending === null) return loadFailed
  return pending.why === 'conflict'
    ? '読んだ後に、設定か職員が変わりました。まだ記録していません。今の内容を読み込めませんでした。［読み直す］を押してください。'
    : '確かめたと記録できたか、確かめられませんでした。［読み直す］を押して確かめてください。'
}

export function SecurityReviewScreen() {
  const { myUserId } = useContext(StaffEnvContext)
  const attempt = useAttempt()
  const flash = useFlash()
  const { show, clear } = flash
  const heading = useRef<HTMLHeadingElement>(null)
  useArrivalFocus(heading)
  const scroll = useRef<HTMLDivElement>(null)
  const whyId = useId()
  const [shown, setShown] = useState<Shown | null>(null)
  const [loading, setLoading] = useState(true)
  const [sending, setSending] = useState(false)
  /** 記録はできたが、続く読み直しができなかった。 */
  const [unreadAfter, setUnreadAfter] = useState(false)
  const [open, setOpen] = useState(false)
  const generation = useRef(0)
  const inFlight = useRef(false)
  const pending = useRef<Pending>(null)
  /** 描いた後に、画面の見出しへフォーカスを移す（［読み直す］の後）。from は押したボタン。 */
  const [toHeading, setToHeading] = useState<{ readonly from: Element | null } | null>(null)
  useEffect(() => {
    if (toHeading === null) return
    const active = document.activeElement
    if (active === null || active === document.body || active === toHeading.from) heading.current?.focus()
  }, [toHeading])

  /** 記録の結果は、送る前にどこを見ていても見えるように、区画を一番上まで戻して知らせる。 */
  const tell = useCallback(
    (message: Message, from: Element | null) => {
      show({ ...message, from })
      if (scroll.current !== null) scroll.current.scrollTop = 0
    },
    [show],
  )

  /** 読んだ結果を画面に当てる。読めなければ、前に読めた内容を残さない（職員の氏名と理由を、読む権限がなくなった人の画面にも残さない）。 */
  const apply = useCallback(
    (got: Exclude<Attempt<SecurityDiff>, { kind: 'gone' }>, from: Element | null, reread: boolean) => {
      setLoading(false)
      if (got.kind !== 'ok') {
        setShown(null)
        tell({ kind: 'error', body: got.kind === 'forbidden' ? notAllowed : unreadText(pending.current) }, from)
        return
      }
      const { shown: next, message } = resolve(pending.current, got.value, myUserId)
      pending.current = null
      setShown(next)
      if (message !== null) tell(message, from)
      else if (reread) setToHeading({ from })
    },
    [myUserId, tell],
  )

  useEffect(() => {
    const mine = ++generation.current
    void attempt(getSecurityDiff).then((got) => {
      if (got.kind !== 'gone' && mine === generation.current) apply(got, null, false)
    })
  }, [attempt, apply])

  async function reload(from: Element) {
    if (inFlight.current) return
    const mine = ++generation.current
    clear()
    setUnreadAfter(false)
    setShown(null)
    setLoading(true)
    const got = await attempt(getSecurityDiff)
    if (got.kind !== 'gone' && mine === generation.current) apply(got, from, true)
  }

  async function confirm(from: Element, diff: SecurityDiff) {
    if (inFlight.current) return
    inFlight.current = true
    generation.current++
    setSending(true)
    clear()
    const sent = await attempt(() => postSecurityReview(diff.snapshotHash))
    if (sent.kind === 'gone') return
    const finish = () => {
      inFlight.current = false
      setSending(false)
    }
    if (sent.kind === 'forbidden') {
      setShown(null)
      tell({ kind: 'error', body: notAllowed }, from)
      return finish()
    }
    if (sent.kind === 'problem' && !(sent.problem.status === 409 && sent.problem.type === 'snapshot-changed')) {
      setShown((s) => (s === null ? s : { ...s, checked: none }))
      tell({ kind: 'error', body: '記録できませんでした。［読み直す］を押して、もう一度確かめてください。' }, from)
      return finish()
    }
    if (sent.kind !== 'ok') pending.current = { why: sent.kind === 'problem' ? 'conflict' : 'unknown', sent: diff }
    // 結果の文・読み直した内容・フォーカスは、読み直し終えてから1度に出す（途中で行だけが替わらないように）。
    const got = await attempt(getSecurityDiff)
    if (got.kind === 'gone') return
    if (sent.kind !== 'ok') apply(got, from, false)
    else {
      const recordedAt = sent.value.reviewedAt
      setShown(got.kind === 'ok' ? { diff: got.value, checked: none, changed: none, recordedAt } : null)
      setUnreadAfter(got.kind !== 'ok')
      tell({ kind: 'done', body: `安全設定を確かめたと記録しました（${formatTime(recordedAt)}）。` }, from)
    }
    finish()
  }

  const diff = shown?.diff ?? null
  const groups = diff === null ? [] : groupsOf(diff)
  const checks = checksOf(groups)
  const ready = shown !== null && shown.recordedAt === null && checks.every((c) => shown.checked.has(c))
  const toggle = (key: CheckKey, on: boolean) =>
    setShown((s) => {
      if (s === null) return s
      const checked = new Set(s.checked)
      if (on) checked.add(key)
      else checked.delete(key)
      return { ...s, checked }
    })
  const seen = (key: CheckKey, text: string) =>
    shown !== null &&
    shown.recordedAt === null && (
      <label className={styles.check}>
        <input type="checkbox" checked={shown.checked.has(key)} disabled={sending} onChange={(e) => toggle(key, e.target.checked)} />
        {text}
      </label>
    )
  const why =
    shown === null
      ? '内容を読み込むと、チェックを入れられます。'
      : shown.recordedAt !== null
        ? `${formatTime(shown.recordedAt)} に記録しました。もう一度確かめるときは［読み直す］を押してください。`
        : ready
          ? null
          : checks.length === 1
            ? '上のチェックを入れると、押せます。'
            : `上の${checks.length}つのまとまりにチェックを入れると、押せます。`

  return (
    <div className={styles.screen}>
      <div className={styles.head}>
        <h1 className={styles.title} ref={heading} tabIndex={-1}>
          安全設定の確かめ
        </h1>
        {diff !== null && (
          <>
            <span className={`${styles.sub} ${styles.breakAll}`}>前回：{diff.previous === null ? 'まだありません' : `${formatDateTime(diff.previous.reviewedAt)} ${who(diff.previous.reviewedBy)}`}</span>
            <span className={styles.sub}>今の内容：{formatDateTime(diff.asOf)} 時点</span>
          </>
        )}
        <span className={styles.spacer} />
        <Button disabled={sending} onClick={(e) => void reload(e.currentTarget)}>
          読み直す
        </Button>
      </div>
      <Notices flash={flash} selfApproval={diff !== null && selfApprovalNow(diff)}>
        {unreadAfter && <Notice kind="error">記録した後の内容を読み込めませんでした。［読み直す］を押してください。</Notice>}
      </Notices>
      <div className={styles.scroll} ref={scroll}>
        <div className={styles.panels}>
          {loading && (
            <div className={styles.gap}>
              <p role="status">安全設定と職員を読み込んでいます…</p>
            </div>
          )}
          {shown !== null && diff !== null && (
            <>
              {diff.previous === null && (
                <div className={styles.gap}>
                  <p>まだ一度も確かめていないので、今の設定と職員を全部出しています。</p>
                </div>
              )}
              {groups.filter((g) => g.key === 'invalid').map((g) => <GroupPanel key={g.key} group={g} shown={shown} check={seen(g.key, seenText(g))} />)}
              {!groups.some((g) => g.key === 'unrecorded') && (
                <Panel title="変更の記録がない差" variant="card">
                  <div className={styles.gap}>
                    <p>職員・申請・ログインの設定・職種に許す操作に、変更の記録がない差はありません。{scopeText}</p>
                  </div>
                </Panel>
              )}
              {groups.filter((g) => g.key !== 'invalid').map((g) => <GroupPanel key={g.key} group={g} shown={shown} check={seen(g.key, seenText(g))} />)}
              {groups.length === 0 && (
                <Panel title="前回からの変更" variant="card">
                  <div className={styles.gap}>
                    <p>前回から変わった設定と職員はありません。</p>
                    {seen('none', '前回から変わっていないことを見た')}
                  </div>
                </Panel>
              )}
              {diff.unchanged.length > 0 && <UnchangedPanel diff={diff} open={open} onToggle={() => setOpen((o) => !o)} />}
            </>
          )}
        </div>
      </div>
      <section className={styles.band} aria-label="確かめたことの記録">
        {why !== null && <span id={whyId}>{why}</span>}
        <span className={styles.spacer} />
        <Button
          variant="heavy"
          busy={sending}
          busyText="記録しています…"
          disabled={!ready}
          aria-describedby={why === null ? undefined : whyId}
          onClick={(e) => {
            if (diff !== null) void confirm(e.currentTarget, diff)
          }}
        >
          確かめたと記録する
        </Button>
      </section>
    </div>
  )
}

const scopeText = 'ほかの設定（会計連携、継続管理など）は、変更の記録とは照らしていません。'

function Item({ d, changed }: { d: Pick<Difference, 'settingKey' | 'staff' | 'before' | 'after'> & Partial<Difference>; changed: boolean }) {
  const { name, userId } = itemName(d)
  const category = d.category === undefined ? null : unknownCategory(d as Difference)
  return (
    <div className={review.item}>
      <strong>{name}</strong>
      {userId !== null && <span className={styles.mono}>{userId}</span>}
      {d.category !== undefined && isOperatorAction(d as Difference) && <span>運用者の操作（ロックの解除か、管理者の復旧）</span>}
      {category !== null && <span>{category}</span>}
      {changed && <Mark kind="neutral">読んだ後に変わった</Mark>}
    </div>
  )
}

/** 変えた人・日時・理由。届いた順（古い順）に、減らさずに出す。 */
function Changes({ d, single }: { d: Difference; single: string }) {
  return d.changes.map((c, i) => (
    <div key={i}>
      {isMeasurementChange(d) ? measurementChangeLine(c) : changeLine(c, single)}
      {c.reason !== null && (
        <>
          {'　理由：'}
          <Reason text={c.reason} />
        </>
      )}
    </div>
  ))
}

function GroupPanel({ group, shown, check }: { group: Group; shown: Shown; check: React.ReactNode }) {
  const { diff, changed } = shown
  return (
    <Panel title={groupTitle(group)} variant="card">
      <div className={styles.gap}>
        {group.key === 'invalid' && <p>直るまで、確かめた後も出ます。</p>}
        {group.key === 'unrecorded' ? (
          <>
            <Notice kind="warning">ZERO の画面を通らずに変わった跡です。{operatorName}に、すぐ伝えてください。確かめたと記録しても、この差は消えません。</Notice>
            <table className={`${styles.table} ${review.table} ${review.unrecorded}`}>
              <thead>
                <tr>
                  <th scope="col">項目</th>
                  <th scope="col">値</th>
                  <th scope="col">分かっていること</th>
                  <th scope="col">記録にある人・日時・理由</th>
                </tr>
              </thead>
              <tbody>
                {group.rows.map((d, i) => {
                  const value = unrecordedValue(d)
                  return (
                    <tr key={i}>
                      <td>
                        <Item d={d} changed={changed.has(d)} />
                      </td>
                      <td>
                        {'text' in value ? (
                          value.text
                        ) : (
                          <>
                            <div>最後の記録：{value.recorded}</div>
                            <div>
                              今：<strong>{value.now}</strong>
                            </div>
                          </>
                        )}
                      </td>
                      <td>{unrecordedText(d)}</td>
                      <td>{d.changes.length === 0 ? noValue : <Changes d={d} single="記録にある人" />}</td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
            <p>{scopeText}</p>
          </>
        ) : (
          <ChangeTable group={group} diff={diff} changed={changed} />
        )}
        {check}
      </div>
    </Panel>
  )
}

function ChangeTable({ group, diff, changed }: { group: Group; diff: SecurityDiff; changed: ReadonlySet<Difference> }) {
  const first = diff.previous === null
  return (
    <table className={`${styles.table} ${review.table} ${first ? review.first : review.compared}`}>
      <thead>
        <tr>
          <th scope="col">項目</th>
          {!first && <th scope="col">前回</th>}
          <th scope="col">今</th>
          <th scope="col">変えた人・日時・理由</th>
        </tr>
      </thead>
      <tbody>
        {group.rows.map((d, i) => {
          const cells = cellsOf(d)
          return (
            <tr key={i}>
              <td>
                <Item d={d} changed={changed.has(d)} />
              </td>
              {!first && <td>{cells.before}</td>}
              <td>
                <strong>{cells.after}</strong>
                {cells.notes.map((n) => (
                  <div key={n}>{n}</div>
                ))}
              </td>
              <td>
                {d.changes.length === 0 ? (
                  noChangeText(d, diff)
                ) : (
                  <>
                    <Changes d={d} single="変えた人" />
                    {alsoUnrecorded(d, diff) && <div>{doubtfulText}</div>}
                  </>
                )}
              </td>
            </tr>
          )
        })}
      </tbody>
    </table>
  )
}

/** 変わっていないもの。閉じておき、開いたら今の値を出す。チェックの対象にしない。 */
function UnchangedPanel({ diff, open, onToggle }: { diff: SecurityDiff; open: boolean; onToggle: () => void }) {
  const staff = diff.unchanged.filter((u) => u.staff !== null)
  const settings = diff.unchanged.filter((u) => u.staff === null)
  return (
    <Panel title={`変わっていない設定と職員（設定${settings.length}件、職員${staff.length}人）`} variant="card" actions={<Button aria-expanded={open} onClick={onToggle}>{open ? '一覧を閉じる' : '一覧を開く'}</Button>}>
      {open && (
        <table className={`${styles.table} ${review.table} ${review.unchanged}`}>
          <thead>
            <tr>
              <th scope="col">項目</th>
              <th scope="col">今の値</th>
            </tr>
          </thead>
          <tbody>
            {[...settings, ...staff].map((u, i) => (
              <tr key={i}>
                <td>
                  <Item d={{ ...u, before: null }} changed={false} />
                </td>
                <td>{valueText(u.settingKey, u.after)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </Panel>
  )
}
