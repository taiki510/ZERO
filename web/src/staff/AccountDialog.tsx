// 自分のアカウント（SM7。docs/specs/staff-administration.md 20.9）。全職種が帯1から開く作業の対話。
// ほかの人が自分に行ったこと（管理者には、ほかの管理者・運用者が行ったことも）を読み、日ごとに確かめたと記録する。自分のパスワードも変える。
// 画面は移らないので、書きかけの記録は残る。知らせは無操作の時刻を進める口なので、開いたときと操作の後だけに読む。
import { useCallback, useEffect, useId, useRef, useState } from 'react'
import { rolesText } from '../auth/roles'
import type { Session } from '../auth/session'
import { useFocusAfterFailure } from '../shell/useFocusAfterFailure'
import { Button, Dialog, DialogActions, DialogBody, formatTime, Notice, ZeroLook, type NoticeKind } from '../ui'
import { AccountPassword } from './AccountPassword'
import styles from './account.module.css'
import { getNotices, noticesPerRequest, postNoticesSeen, type NoticeItem } from './api'
import { groupByDay, noticeKey, noticeText, type NoticeDay } from './noticeText'
import { ClickShield, Reason } from './parts'
import { inRoleOrder } from './rules'
import { useAttempt } from './use'

/** 読めた知らせと、読めた時刻。 */
type Read = { readonly items: readonly NoticeItem[]; readonly at: string }
type Section = 'self' | 'admins'

/** 確かめたと送ったものと、その結果。missing は 404（1つも記録されていない）、unknown はサーバーで済んだかが分からない。 */
type Sent = { readonly outcome: 'done' | 'missing' | 'unknown' | 'forbidden'; readonly items: readonly NoticeItem[]; readonly date: string; readonly at: string }

/** 送った結果の文。結果が分からないときは、読み直した今の知らせで言えることだけを書く。読み直せていなければ stale。 */
function sentText(sent: Sent, read: Read, stale: boolean): { readonly kind: NoticeKind; readonly text: string; readonly asksReread: boolean } {
  const what = `${sent.date}の${sent.items.length}件`
  if (sent.outcome === 'done') return { kind: 'done', text: `${what}を確かめたと記録しました（${sent.at}）。`, asksReread: false }
  if (sent.outcome === 'forbidden') return { kind: 'error', text: 'この操作の権限がありません。必要なら管理者に頼んでください。', asksReread: false }
  if (sent.outcome === 'missing')
    return stale
      ? { kind: 'error', text: '記録していません。知らせの内容が変わりました。［知らせを読み直す］を押してください。', asksReread: true }
      : { kind: 'warning', text: '記録していません。知らせの内容が変わりました。読み直した今の知らせを見て、もう一度記録してください。', asksReread: false }
  const uncertain = '確かめたと記録できたか、確かめられませんでした。'
  if (stale) return { kind: 'error', text: `${uncertain}［知らせを読み直す］を押して確かめてください。`, asksReread: true }
  const seen = new Set(read.items.filter((n) => n.acknowledged).map(noticeKey))
  if (sent.items.every((n) => seen.has(noticeKey(n)))) return { kind: 'info', text: `${what}は、確かめたと記録されています。`, asksReread: false }
  return { kind: 'warning', text: `${uncertain}読み直したところ、まだ記録されていない知らせがあります。もう一度、その日のボタンを押してください。`, asksReread: false }
}

const sectionOf = (n: NoticeItem): Section => (n.audience === 'admins' ? 'admins' : 'self')
const unseenDays = (read: Read, section: Section) => groupByDay(read.items.filter((n) => !n.acknowledged && sectionOf(n) === section))
const readable = (day: NoticeDay, myUserId: string) => day.items.every((n) => noticeText(n, myUserId).known)

/** 1つの日の枠。button は、確かめていない日にだけ渡す。 */
function DayBox({ id, day, myUserId, action }: { id: string; day: NoticeDay; myUserId: string; action?: (dateId: string) => React.ReactNode }) {
  return (
    <section className={styles.day} data-day={day.date} aria-labelledby={id}>
      <div className={styles.dayHead}>
        <h4 id={id} className={styles.date}>
          {day.date}
        </h4>
        {action?.(id)}
      </div>
      <ul className={styles.items}>
        {day.items.map((n) => (
          <li key={noticeKey(n)}>
            {formatTime(n.occurredAt)}　{noticeText(n, myUserId).text}
            {n.reason !== null && (
              <div>
                理由：
                <Reason text={n.reason} />
              </div>
            )}
          </li>
        ))}
      </ul>
    </section>
  )
}

/**
 * フォーカスが移った先のボタンの、その日の枠が見えるまで送る。ボタンだけが見える位置で止まると、知らせの文を読まないまま Enter で記録できる。
 * 枠が見える範囲より高ければ、上の端に合わせる（日付と最初の知らせから読めるように）。
 */
function revealDay(target: HTMLElement) {
  const day = target.closest<HTMLElement>('[data-day]')
  if (day === null) return
  let area = day.parentElement
  while (area !== null && area.scrollHeight <= area.clientHeight) area = area.parentElement
  if (area !== null) day.scrollIntoView({ block: day.offsetHeight > area.clientHeight ? 'start' : 'nearest' })
}

/** 2度押しの2回目を受けない間（20.9・UI-5-6）。記録した日の枠が消えて、次の日のボタンが押した場所に来るため。 */
const quietMs = 600

type Props = {
  session: Session
  /** ほかの管理者・運用者が行ったことを読む人か（staff.read）。出し分けは表示の補助で、だれに何を返すかはサーバーが決める。 */
  readsAdmins: boolean
  /** 知らせ・申請の件数が変わったかもしれない。 */
  onChanged: () => void
  onClose: () => void
}

export function AccountDialog({ session, readsAdmins, onChanged, onClose }: Props) {
  const attempt = useAttempt()
  const id = useId()
  const at = (name: string) => `${id}-${name}`
  const [read, setRead] = useState<Read | null>(null)
  const [reading, setReading] = useState(true)
  const [failed, setFailed] = useState(false)
  const [sending, setSending] = useState<string | null>(null)
  const [sent, setSent] = useState<Sent | null>(null)
  const [resultsPinned, setResultsPinned] = useState(true)
  const [shield, setShield] = useState(0)
  const [passwordOpen, setPasswordOpen] = useState(false)
  const [passwordBusy, setPasswordBusy] = useState(false)
  const [passwordChangedAt, setPasswordChangedAt] = useState<string | null>(null)
  const closeButton = useRef<HTMLButtonElement>(null)
  const inFlight = useRef(false)
  const quiet = useRef<number | null>(null)
  const focusAfter = useFocusAfterFailure()
  /** 描き直した後に、その名前の場所へフォーカスを移す。待つ間に別の欄へ移っていれば動かさない。 */
  const moveFocus = (origin: Element | null, name: string) =>
    focusAfter({
      origin,
      target: {
        get current() {
          return document.getElementById(at(name))
        },
      },
      cleared: [],
      moved: revealDay,
    })

  /** 読む。画面が消えていれば 'gone'、読めなければ null。当てるのは呼び手（結果の文・フォーカスと同じ描画で出す）。 */
  const fetchNotices = useCallback(async (): Promise<Read | null | 'gone'> => {
    const got = await attempt(getNotices)
    if (got.kind === 'gone') return 'gone'
    return got.kind === 'ok' ? { items: got.value, at: formatTime(new Date()) } : null
  }, [attempt])
  /** 読めなければ、前に読めた内容を残し、記録を止める。 */
  const apply = useCallback((got: Read | null) => {
    setReading(false)
    setFailed(got === null)
    if (got !== null) setRead(got)
  }, [])
  useEffect(() => {
    void fetchNotices().then((got) => {
      if (got !== 'gone') apply(got)
    })
  }, [fetchNotices, apply])
  useEffect(
    () => () => {
      if (quiet.current !== null) window.clearTimeout(quiet.current)
    },
    [],
  )

  const reread = async () => {
    const origin = document.activeElement
    setReading(true)
    const got = await fetchNotices()
    if (got === 'gone') return
    apply(got)
    moveFocus(origin, got === null ? 'reread' : sent === null ? 'self' : 'result')
  }

  const record = async (section: Section, day: NoticeDay) => {
    if (inFlight.current || quiet.current !== null) return
    inFlight.current = true
    const origin = document.activeElement
    setSending(`${section}/${day.date}`)
    setSent(null)
    let outcome: Sent['outcome'] = 'done'
    for (let from = 0; from < day.items.length && outcome === 'done'; from += noticesPerRequest) {
      const got = await attempt(() => postNoticesSeen(day.items.slice(from, from + noticesPerRequest)))
      if (got.kind === 'gone') return
      if (got.kind === 'forbidden') outcome = 'forbidden'
      // 404 は1つも残っていないことを表すが、分けて送った前の分は残っているので、言い切れるのは最初の分だけ。
      else if (got.kind === 'problem' && got.problem.status === 404 && from === 0) outcome = 'missing'
      else if (got.kind !== 'ok') outcome = 'unknown'
    }
    const time = formatTime(new Date())
    let fresh: Read | null = null
    if (outcome !== 'forbidden') {
      onChanged()
      const got = await fetchNotices()
      if (got === 'gone') return
      apply(got)
      fresh = got
    }
    setSending(null)
    setSent({ outcome, items: day.items, date: day.date, at: time })
    setResultsPinned(true)
    setShield((n) => n + 1)
    quiet.current = window.setTimeout(() => {
      quiet.current = null
    }, quietMs)
    inFlight.current = false
    // 記録できたら、次の日（なければ残りの日）のボタンへ。その見出しに何も残っていなければ空の文へ。ほかは結果の文へ。
    let to = 'result'
    if (outcome === 'done' && fresh !== null) {
      const left = unseenDays(fresh, section)
      const open = left.filter((d) => readable(d, session.userId))
      const next = open.find((d) => d.date <= day.date) ?? open.at(-1)
      if (left.length === 0) to = `${section}-empty`
      else if (next !== undefined) to = `${section}-${next.date}`
    }
    moveFocus(origin, to)
  }

  const recordButton = (section: Section, day: NoticeDay) => (dateId: string) => (
    <Button
      id={at(`${section}-${day.date}`)}
      aria-describedby={dateId}
      busy={sending === `${section}/${day.date}`}
      busyText="記録しています…"
      disabled={sending !== null || failed || reading || !readable(day, session.userId)}
      disabledReason={readable(day, session.userId) ? undefined : '記録できない理由：内容を出せない知らせがあります。'}
      onClick={() => void record(section, day)}
    >
      {`この日の${day.items.length}件を確かめたと記録する`}
    </Button>
  )
  const unseen = (from: Read, section: Section, none: string) => {
    const days = unseenDays(from, section)
    if (days.length === 0)
      return (
        <p id={at(`${section}-empty`)} tabIndex={-1}>
          {none}
        </p>
      )
    return days.map((day) => <DayBox key={day.date} id={at(`${section}-date-${day.date}`)} day={day} myUserId={session.userId} action={recordButton(section, day)} />)
  }
  const count = (from: Read, section: Section) => from.items.filter((n) => !n.acknowledged && sectionOf(n) === section).length

  const result = sent === null || read === null ? null : sentText(sent, read, failed)
  const seenDays = read === null ? [] : groupByDay(read.items.filter((n) => n.acknowledged))
  const readAt = failed && read !== null ? `下は ${read.at} に読んだ内容です。` : ''

  /** 記録の結果と、読めないこと。どの日を押しても見えるように、送る面の上に留める。パスワードの節を開いたら、注意から［変える］までが同時に見えるように、送る面の中（見出しの上）へ移す。 */
  const results = (result !== null || failed) && (
    <div className={styles.results}>
      {result !== null && (
        <div id={at('result')} tabIndex={-1} className={styles.result}>
          <Notice kind={result.kind}>{result.text}</Notice>
        </div>
      )}
      {failed && (
        <div className={styles.line}>
          {result?.asksReread === true ? <p>{readAt}</p> : <Notice kind="error">{`知らせを読み込めませんでした。［知らせを読み直す］を押してください。${readAt}`}</Notice>}
          <Button id={at('reread')} busy={reading} busyText="読み込んでいます…" onClick={() => void reread()}>
            知らせを読み直す
          </Button>
        </div>
      )}
    </div>
  )

  return (
    <ZeroLook>
      <Dialog title="自分のアカウント" onCancel={passwordBusy ? undefined : onClose} initialFocus={closeButton}>
        <div className={styles.who}>
          <span className={styles.name}>{session.displayName}</span>
          <span>
            利用者ID <span className={styles.mono}>{session.userId}</span>
          </span>
          <span>職種：{rolesText(inRoleOrder(session.roles))}</span>
        </div>
        <p className={styles.intro}>
          ほかの人が、あなたのアカウントに行ったことです。
          <strong>覚えのないものがあれば、［確かめたと記録する］を押さずに、行った人でない管理者にすぐ伝えてください。</strong>
          伝える管理者がいなければ、ZERO を動かしている運用者に伝えてください。
        </p>
        {resultsPinned && results}
        <DialogBody label="知らせとパスワード">
          <div className={styles.content}>
            {!resultsPinned && results}
            {read === null && reading && !failed && <p role="status">知らせを読み込んでいます…</p>}
            {read !== null && (
              <>
                <h3 id={at('self')} tabIndex={-1} className={styles.heading}>{`確かめていない知らせ（${count(read, 'self')}件）`}</h3>
                {unseen(read, 'self', '確かめていない知らせはありません。')}
                {(readsAdmins || count(read, 'admins') > 0) && (
                  <>
                    <h3 className={styles.heading}>{`ほかの管理者・運用者が行ったこと（${count(read, 'admins')}件）`}</h3>
                    <p>
                      1人の管理者だけで決まった変更、申請と承認の決まりの変更、運用者の変更などです。心当たりのないものがあれば、押さずに、行った人に直接会うか電話で確かめてください。運用者の変更は、ZERO を動かしている運用者に確かめてください。
                    </p>
                    {unseen(read, 'admins', 'ほかの管理者・運用者が行ったことで、確かめていないものはありません。')}
                  </>
                )}
                <h3 className={styles.heading}>確かめた知らせ（90日以内）</h3>
                {seenDays.length === 0 ? (
                  <p>確かめた知らせはありません（90日以内）。</p>
                ) : (
                  seenDays.map((day) => <DayBox key={day.date} id={at(`done-date-${day.date}`)} day={day} myUserId={session.userId} />)
                )}
              </>
            )}
            {passwordChangedAt !== null && (
              <div id={at('password-done')} tabIndex={-1} className={styles.result}>
                <Notice kind="done">{`パスワードを変えました（${passwordChangedAt}）。ほかの端末のログインは終わりました。`}</Notice>
              </div>
            )}
            {passwordOpen && (
              <AccountPassword
                isAdmin={session.roles.includes('admin')}
                onBusyChange={setPasswordBusy}
                onChanged={(time, origin) => {
                  setPasswordOpen(false)
                  setPasswordChangedAt(time)
                  // 自分が出した承認待ちの申請は承認できなくなるので、件数を読み直す。
                  onChanged()
                  moveFocus(origin, 'password-done')
                }}
                onCancel={() => {
                  setPasswordOpen(false)
                  moveFocus(document.activeElement, 'password-open')
                }}
              />
            )}
          </div>
        </DialogBody>
        <DialogActions
          cancel={
            <Button ref={closeButton} disabled={passwordBusy} onClick={onClose}>
              閉じる
            </Button>
          }
          action={
            passwordOpen ? null : (
              <Button
                id={at('password-open')}
                onClick={() => {
                  setPasswordChangedAt(null)
                  setResultsPinned(false)
                  setPasswordOpen(true)
                }}
              >
                パスワードを変える
              </Button>
            )
          }
        />
        {shield > 0 && <ClickShield key={shield} />}
      </Dialog>
    </ZeroLook>
  )
}
