// 画面の入口（#93・#83）。ログイン画面・業務画面・ロック画面・新しいパスワードの画面を切り替える。
//
// 画面の状態はサーバーのセッションに従う。起動時にセッションを問い合わせ、401 ならログイン画面、
// ロック中ならロック画面、管理者の再設定の後なら新しいパスワードの画面を出す。業務画面でサーバーが 401（失効）を返したら、
// 画面もログイン画面に戻す（時間の判断はサーバーが正。NFR-012 の2）。
//
// ロックの強制はサーバーにある（#83。docs/specs/web-shell.md 2.1節）。画面がロックしたらサーバーに知らせ（POST /api/auth/lock）、
// サーバーはロック中のセッションに業務のAPIを使わせず、再読み込み・別のタブでもロック中と答える。
// サーバーに知らせられなかったときも、画面は業務画面を消したままにする。
//
// 1回のページの読み込みは、1人の利用者にだけ結び付ける（#1287、docs/specs/session-user-match.md 4節）。別のタブで別の利用者がログインすると
// Cookie が全部のタブで入れ替わるので、サーバーに断られたか、問い合わせの答えで気づいたら、ログイン画面に移して知らせる。
// このページで別の利用者がログインしたら、業務画面を描かずにページを読み込み直す。
//
// ページを離れてブラウザの記憶（bfcache）に入るときは、業務画面を見えなくする。「進む」などで記憶から復元されたら、セッションを確かめ、
// 同じ利用者のときだけ見せる（#1402、web-shell.md 2.3節）。
import { useCallback, useEffect, useRef, useState } from 'react'
import { flushSync } from 'react-dom'
import { bindUser, isBoundToAnother, loginRound, onUserSwitched } from './auth/http'
import {
  askSessionState,
  fetchSessionState,
  isAnotherUser,
  lockSession,
  logout,
  reportActivity,
  UnauthorizedError,
  userOf,
  type PendingUser,
  type Session,
  type SessionState,
} from './auth/session'
import { ChangePasswordScreen } from './shell/ChangePasswordScreen'
import { CheckingScreen } from './shell/CheckingScreen'
import { LockScreen, type LockReason } from './shell/LockScreen'
import { coverOnLeave } from './shell/leaveCover'
import { LoginScreen } from './shell/LoginScreen'
import { addLosses, dropLoss, type MergeLoss } from './shell/mergeLoss'
import type { PatientRef } from './shell/PatientBanner'
import type { RegisterLoss } from './patients/compareStep'
import { ScreenVeil } from './shell/ScreenVeil'
import { activityReportIntervalMs, useIdleTimer } from './shell/useIdleTimer'
import { LockGuardStore } from './documents/lockGuard'
import type { ShownValue } from './staff/use'
import { Workspace } from './shell/Workspace'

type LockedUser = PendingUser & { readonly displayName?: string }

type AppState =
  | { kind: 'checking' }
  // userSwitched：別のタブで別の利用者がログインしたため、この画面を終えた
  | { kind: 'loggedOut'; notice?: string; userSwitched?: true }
  // このページに結び付いた利用者と違う人がログインし、ページの読み込み直しを待っている。ここからほかの状態には移らない
  | { kind: 'reloading' }
  // questionnaireLost：問診の画面に、保存していない入力がある状態でロックした（あったかどうかだけ。患者も中身も持たない。questionnaire-intake.md 17.16 の Q3）。
  // staffValueLost：職員の管理で、仮のパスワード・認証アプリの鍵の窓を出したままロックした（だれの何かだけ。値は持たない。staff-administration.md 20.8）。
  // documentLost：文書を書く画面の入力が、ロックで失われた（同じく、あったかどうかだけ。documents.md 28節）。
  // registerLost：患者の登録の途中でロックした（同じく、あったかどうかだけ。patients-ui.md 4.3。#1510）。
  // mergeLost：別の画面の保存と重なって、まだ選んでいない欄・選ばなかった文が、ロックで消えた（どの記録の・どの受付かだけ。visit-flow.md 14.6.1 の5。#1598）。
  // veiled：記憶に入って離れたか、記憶から復元されて確かめている間。業務画面は残っているが見えない（ScreenVeil）。
  | { kind: 'active'; session: Session; patient: PatientRef | null; questionnaireLost?: boolean; documentLost?: boolean; staffValueLost?: ShownValue | null; registerLost?: RegisterLoss; mergeLost?: readonly MergeLoss[]; veiled?: true }
  | { kind: 'locked'; user: LockedUser; patient: PatientRef | null; reason: LockReason; questionnaireLost?: boolean; documentLost?: boolean; staffValueLost?: ShownValue | null; registerLost?: RegisterLoss; mergeLost?: readonly MergeLoss[] }
  | { kind: 'passwordChange'; user: PendingUser }

const sessionExpiredNotice = 'セッションが終了しました。もう一度ログインしてください。'
const loggedOutNotice = 'ログアウトしました。'
const serverUnavailableNotice = 'サーバーに接続できませんでした。時間をおいてもう一度試してください。'

const userSwitched: AppState = { kind: 'loggedOut', userSwitched: true }

type Props = {
  /** ページを読み込み直す。画面の試験だけが差し替える。 */
  reloadPage?: () => void
}

const reloadThisPage = () => window.location.reload()

function App({ reloadPage = reloadThisPage }: Props) {
  const [state, setRawState] = useState<AppState>({ kind: 'checking' })
  // 読み込み直しを待つ間は、遅れて届いた応答が何であっても画面を変えない（location.reload() を呼んでも、ページはすぐには止まらない）。
  const setState = useCallback((next: AppState | ((current: AppState) => AppState)) => {
    setRawState((current) => (current.kind === 'reloading' ? current : typeof next === 'function' ? next(current) : next))
  }, [])
  // ロックをサーバーに知らせるのは、業務画面からロックに移るときの1回だけ（画面の時計が何度発火しても二重に送らない）。
  const lockNotified = useRef(false)
  // いま、問診の画面に保存していない入力があるか。問診の画面が知らせ、消えると false に戻る。
  const questionnaireDirty = useRef(false)
  // 値の窓が出ている間だけ入る。ロックで画面を消す前に読む。
  const staffValue = useRef<ShownValue | null>(null)
  const handleStaffValue = useCallback((value: ShownValue | null) => {
    staffValue.current = value
  }, [])
  // いま、患者の登録の途中か。業務画面が知らせ、消えると none に戻る。
  const registerInput = useRef<RegisterLoss>('none')
  const handleRegisterInput = useCallback((loss: RegisterLoss) => {
    registerInput.current = loss
  }, [])
  // いま、診察・栄養指導の記録の画面に、ロックで消えるもの（まだ選んでいない欄・選ばなかった文）があるもの。画面が知らせ、画面が消えると外れる。
  const mergeLeft = useRef<readonly MergeLoss[]>([])
  const handleMergeLeft = useCallback((loss: MergeLoss, left: boolean) => {
    mergeLeft.current = left ? addLosses(mergeLeft.current, [loss]) : dropLoss(mergeLeft.current, loss)
  }, [])
  // ロックの前に送った保存が、ロックの後に重なっていたと分かった。解いた後に分かっても当てる（documentLost と同じ）。
  const handleMergeLate = useCallback((loss: MergeLoss) => {
    setState((current) => (current.kind === 'locked' || current.kind === 'active' ? { ...current, mergeLost: addLosses(current.mergeLost, [loss]) } : current))
  }, [setState])
  const handleMergeLostSeen = useCallback((gone: readonly MergeLoss[]) => {
    setState((current) => (current.kind === 'active' && current.mergeLost !== undefined ? { ...current, mergeLost: gone.reduce(dropLoss, current.mergeLost) } : current))
  }, [setState])
  // 文書を書く画面の、ロックの前の保存と、保存していない入力の有無（documents.md 28節）。
  const [documentLock] = useState(() => new LockGuardStore())
  const handleQuestionnaireDirty = useCallback((dirty: boolean) => {
    questionnaireDirty.current = dirty
  }, [])

  // いまのセッションを尋ね、答えた状態の画面にする。起動時と、記憶から復元されたときに使う。
  // 前に尋ねた分は取り消し、遅れて届いた答えも使わない（離れる前の答えで見せない）。
  const asking = useRef<AbortController | null>(null)
  const confirmSession = useCallback((restored = false) => {
    asking.current?.abort()
    const controller = new AbortController()
    asking.current = controller
    const askedIn = loginRound()
    const stale = () => controller.signal.aborted || askedIn !== loginRound()
    fetchSessionState(controller.signal)
      .then((server) => {
        if (stale()) return
        const answered = userOf(server)
        const another = restored && isBoundToAnother(answered) // 起動時は、まだ誰にも結び付いていない
        // 画面を出す前に結び付ける（業務画面は、出した直後から読みを送る）。
        bindUser(answered)
        const questionnaireLost = questionnaireDirty.current
        const staffValueLost = staffValue.current
        const registerLost = registerInput.current
        const documentLost = documentLock.isDirty()
        const merging = mergeLeft.current
        setState((current) => {
          if (current.kind === 'loggedOut') return current
          // 離れている間に、別のタブで別の利用者がログインした。その人の業務画面には切り替えない（session-user-match.md 4.2）。
          const shown = current.kind === 'active' ? current.session : current.kind === 'locked' ? current.user : null
          if (another || (shown !== null && isAnotherUser(shown, answered))) return userSwitched
          // 画面がロックしていれば、サーバーがどう答えてもロックのまま（再認証で解く）
          if (current.kind === 'locked') return current
          if (server.kind === 'locked') return { kind: 'locked', user: server.user, patient: null, reason: 'server', questionnaireLost, documentLost, staffValueLost, registerLost, mergeLost: addLosses(current.kind === 'active' ? current.mergeLost : undefined, merging) }
          if (server.kind === 'passwordChange') return { kind: 'passwordChange', user: server.user }
          return current.kind === 'active' ? { ...current, veiled: undefined } : { kind: 'active', session: server.session, patient: null }
        })
      })
      .catch((error: unknown) => {
        if (stale()) return
        const expired = error instanceof UnauthorizedError
        setState((current) => {
          if (current.kind === 'loggedOut' || (current.kind === 'locked' && !expired)) return current
          return { kind: 'loggedOut', notice: !expired ? serverUnavailableNotice : restored ? sessionExpiredNotice : undefined }
        })
      })
  }, [documentLock, setState])

  useEffect(() => {
    confirmSession()
    return () => asking.current?.abort()
  }, [confirmSession])

  // 業務画面で 401（失効）を受けた。業務画面にいるときだけ働く：消えた画面の遅れた 401 で、先に出した知らせ（利用者が替わった、など）や
  // ロック画面を上書きしない。
  const handleUnauthorized = useCallback(() => {
    setState((current) => (current.kind === 'active' ? { kind: 'loggedOut', notice: sessionExpiredNotice } : current))
  }, [setState])

  // 別のタブで別の利用者がログインしたと分かった（通信の出口が 401 session-user-mismatch を受けた、問い合わせが別の利用者を答えた）。
  // 利用者を表示している画面はどれも終える。業務画面は React の木ごと外れ、患者・入力・窓は残らない。後の利用者の画面には切り替えない。
  const handleUserSwitched = useCallback(() => {
    setState((current) =>
      current.kind === 'active' || current.kind === 'locked' || current.kind === 'passwordChange' ? userSwitched : current,
    )
  }, [setState])
  useEffect(() => onUserSwitched(handleUserSwitched), [handleUserSwitched])

  // 業務画面・ロック画面から尋ねたセッションの状態に従う（session-user-match.md 4.2 の表）。
  const followServer = useCallback((server: SessionState) => {
    if (server.kind === 'locked') lockNotified.current = true
    const dirty = questionnaireDirty.current
    const staffValueLost = staffValue.current
    const registerLost = registerInput.current
    const documentDirty = documentLock.isDirty()
    const merging = mergeLeft.current
    setState((current) => {
      if (current.kind !== 'active' && current.kind !== 'locked') return current
      if (isAnotherUser(current.kind === 'active' ? current.session : current.user, userOf(server))) return userSwitched
      // 同じ利用者。画面がロックしていれば、サーバーがどう答えてもロックのまま（再認証で解く）
      if (current.kind === 'locked' || server.kind === 'active') return current
      if (server.kind === 'locked') return { kind: 'locked', user: server.user, patient: null, reason: 'server', questionnaireLost: dirty, documentLost: documentDirty, staffValueLost, registerLost, mergeLost: addLosses(current.mergeLost, merging) }
      return { kind: 'passwordChange', user: server.user }
    })
  }, [documentLock, setState])

  // 画面をロックする。自動ロック（'idle'）と帯1の「ロック」（'manual'、#185）は同じ経路を通る。
  const lockScreen = useCallback((reason: 'idle' | 'manual') => {
    const questionnaireLost = questionnaireDirty.current
    const staffValueLost = staffValue.current
    const registerLost = registerInput.current
    const merging = mergeLeft.current
    // 書きかけの文書を、ロックの知らせより先に送る。画面は待たずにロックし、失われた入力があったことだけを後から当てる。
    // 結果が解いた後に分かっても当てる（別の利用者が入るとページごと読み込み直すので、前の利用者のことは知らせない。acceptUser）
    void documentLock.saveNow().then((lost) => {
      if (lost) setState((current) => (current.kind === 'locked' || current.kind === 'active' ? { ...current, documentLost: true } : current))
    })
    setState((current) =>
      current.kind === 'active'
        ? { kind: 'locked', user: current.session, patient: current.patient, reason, questionnaireLost, staffValueLost, registerLost, mergeLost: addLosses(current.mergeLost, merging) }
        : current,
    )
    if (lockNotified.current) return
    lockNotified.current = true
    // サーバーのセッションもロックする（失敗しても画面はロックのまま）。その後、サーバーの利用者を確かめる。
    // 失効していれば、または画面の利用者と違う利用者を答えたら、ログイン画面にする。
    void lockSession()
      .catch(() => undefined)
      .then(() => askSessionState())
      .then((server) => {
        if (server !== null) followServer(server)
      })
      .catch((error: unknown) => {
        if (error instanceof UnauthorizedError) {
          setState((current) => (current.kind === 'locked' ? { kind: 'loggedOut', notice: sessionExpiredNotice } : current))
        }
      })
  }, [documentLock, followServer, setState])

  const handleIdle = useCallback(() => lockScreen('idle'), [lockScreen])
  const handleManualLock = useCallback(() => lockScreen('manual'), [lockScreen])

  const idleTimeoutMs = state.kind === 'active' ? state.session.idleTimeoutSeconds * 1000 : 0

  // 入力などの操作が続いている間は、間隔を空けてサーバーに知らせ、無操作の時刻を進める（業務のAPIを呼ばずに入力していても
  // サーバーが失効させて入力が消えないように。authentication.md 3.3節の5）。最初の操作ではすぐ知らせる（再読み込みの直後は、
  // サーバーの時刻がいつ進んだか分からないため）。失効していればログイン画面にする。
  const lastActivityReport = useRef(Number.NEGATIVE_INFINITY)
  const activityInFlight = useRef(false)
  const handleActivity = useCallback(() => {
    const now = Date.now()
    if (activityInFlight.current || now - lastActivityReport.current < activityReportIntervalMs(idleTimeoutMs)) return
    activityInFlight.current = true
    lastActivityReport.current = now
    reportActivity()
      .catch((error: unknown) => {
        if (error instanceof UnauthorizedError) handleUnauthorized()
      })
      .finally(() => {
        activityInFlight.current = false
      })
  }, [idleTimeoutMs, handleUnauthorized])

  useIdleTimer(idleTimeoutMs, handleIdle, state.kind === 'active', handleActivity)

  // ログイン・再認証が成功した利用者を、このページで受け入れるか。最初のログインならページを結び付ける。結び付いた人と違えば、結び付きは
  // 書き換えずに（前の利用者の処理の続きが、後の利用者の申告で通らないように）、何も描かないままページを読み込み直す（4.3）。
  const acceptUser = useCallback((user: PendingUser): boolean => {
    if (isBoundToAnother(user)) {
      setState({ kind: 'reloading' })
      reloadPage()
      return false
    }
    bindUser(user)
    lockNotified.current = false
    return true
  }, [reloadPage, setState])

  const handleLoggedIn = useCallback((session: Session) => {
    if (acceptUser(session)) setState({ kind: 'active', session, patient: null })
  }, [acceptUser, setState])

  const handleUnlocked = useCallback((session: Session) => {
    if (!acceptUser(session)) return
    setState((current) => {
      if (current.kind !== 'locked') return current
      // 同じ医療機関の同じ利用者なら、開いていた患者を引き継ぐ。医療機関コードのない応答では引き継がない（NFR-012 の3）。
      // 別の利用者はここには来ない（acceptUser がページを読み込み直す）が、患者の引き継ぎはここでも確かめる。
      const sameUser = current.user.tenantCode !== undefined && !isAnotherUser(current.user, session)
      const patient = sameUser ? current.patient : null
      // 書きかけが消えたことも、同じ利用者にだけ知らせる。別の利用者が入ったら捨てる（REQ-204）。
      return { kind: 'active', session, patient, questionnaireLost: sameUser && current.questionnaireLost === true, documentLost: sameUser && current.documentLost === true, staffValueLost: sameUser ? current.staffValueLost : null, registerLost: sameUser ? current.registerLost : 'none', mergeLost: sameUser ? current.mergeLost : undefined }
    })
  }, [acceptUser, setState])

  // ログアウトの後にログイン画面へ移す。待つ間に利用者が替わったと分かって終えた・ログインし直した画面には当てない。
  const endSession = useCallback(async (notice?: string) => {
    const endedIn = loginRound()
    await logout()
    if (endedIn !== loginRound()) return
    setState((current) => (current.kind === 'loggedOut' ? current : { kind: 'loggedOut', notice }))
  }, [setState])

  // 「別の利用者でログインする」：サーバーのセッションを終えてからログイン画面に移る（web-shell.md 3節の必須事項2）。
  // 失敗したら例外のまま返し、ロック画面が知らせる（終えたことを確かめられないまま移らない）。
  const handleSwitchUser = useCallback(() => endSession(), [endSession])

  // 帯1の「ログアウト」（UI-2-3、authentication.md 3.5節）：サーバーのセッションを終えてからログイン画面に移る。
  // 失敗したら例外のまま返し、業務画面が知らせる（終えたことを確かめられないままログイン画面に移らない。
  // 移ると、サーバーには前の利用者のセッションが残り、再読み込みで前の利用者の業務画面に戻る）。
  const handleLogout = useCallback(() => endSession(loggedOutNotice), [endSession])

  // 出ている業務画面が、いまのサーバーのセッションに合うかを問い合わせる。通信の失敗では何もしない（守りはサーバーにある）。
  const checkSession = useCallback(
    () =>
      askSessionState()
        .then((server) => {
          if (server !== null) followServer(server)
        })
        .catch((error: unknown) => {
          if (error instanceof UnauthorizedError) handleUnauthorized()
        }),
    [followServer, handleUnauthorized],
  )

  // 業務のAPIが 403 を返した：まずセッションを問い直す（UI-6-6）。ロック中ならロック画面に移し、患者の表示を消す。
  const handleForbidden = useCallback(() => void checkSession(), [checkSession])

  // 業務画面のタブに戻ったとき、利用者が替わっていないかを確かめる（書き始める前に気づけるように。4.2）。
  // visibilitychange と focus は続けて起きるので、答えを待つ間は、同じログインの回では重ねて送らない。
  const askedRound = useRef<number | null>(null)
  const veiled = state.kind === 'active' && state.veiled === true
  const active = state.kind === 'active' && !veiled
  useEffect(() => {
    if (!active) return undefined
    const onReturn = () => {
      const askedIn = loginRound()
      if (document.visibilityState !== 'visible' || askedRound.current === askedIn) return
      askedRound.current = askedIn
      void checkSession().finally(() => {
        if (askedRound.current === askedIn) askedRound.current = null
      })
    }
    document.addEventListener('visibilitychange', onReturn)
    window.addEventListener('focus', onReturn)
    return () => {
      document.removeEventListener('visibilitychange', onReturn)
      window.removeEventListener('focus', onReturn)
    }
  }, [active, checkSession])

  // ページがブラウザの記憶に入る・記憶から復元されるとき（web-shell.md 2.3節）。離れている間に、別のタブで利用者が替わりうる。
  // 離れ始めたら無地で覆い（ブラウザが復元の瞬間に出す「最後に描いた絵」に患者を残さない。leaveCover.ts）、記憶に入るときに見えなくする。
  // 描画を次の番に回すと、その前にページが止まるので flushSync を使う。
  // 復元されたら尋ね直し、見せるのは「同じ利用者で、業務画面に進める」と答えが届いたときだけ（confirmSession）。
  // ログイン画面には患者も利用者も出ていないので、そのままにする。
  const { kind } = state
  useEffect(() => {
    if (kind === 'loggedOut') return undefined
    const cover = coverOnLeave()
    const hide = () => {
      asking.current?.abort()
      flushSync(() =>
        setState((current) => {
          if (current.kind === 'active') return { ...current, veiled: true }
          return current.kind === 'passwordChange' ? { kind: 'checking' } : current
        }),
      )
      cover.remove() // ここからは ScreenVeil が隠す
    }
    const onHide = (event: PageTransitionEvent) => {
      if (event.persisted) hide()
    }
    const onShow = (event: PageTransitionEvent) => {
      if (!event.persisted) return
      hide()
      if (kind === 'reloading') reloadPage()
      else confirmSession(true)
    }
    window.addEventListener('pagehide', onHide)
    window.addEventListener('pageshow', onShow)
    return () => {
      cover.stop()
      window.removeEventListener('pagehide', onHide)
      window.removeEventListener('pageshow', onShow)
    }
  }, [kind, confirmSession, reloadPage, setState])

  // このタブで開いている患者を覚える（同じ利用者がロックを解いたときに開き直す）。
  const handlePatientChange = useCallback((patient: PatientRef | null) => {
    setState((current) => (current.kind === 'active' && current.patient !== patient ? { ...current, patient } : current))
  }, [setState])

  const handlePasswordChangeRequired = useCallback((user: PendingUser) => {
    if (acceptUser(user)) setState({ kind: 'passwordChange', user })
  }, [acceptUser, setState])

  switch (state.kind) {
    case 'checking':
    case 'reloading':
      return <CheckingScreen />
    case 'loggedOut':
      return (
        <LoginScreen
          notice={state.notice}
          userSwitched={state.userSwitched === true}
          onLoggedIn={handleLoggedIn}
          onPasswordChangeRequired={handlePasswordChangeRequired}
        />
      )
    case 'locked':
      return (
        <LockScreen
          user={state.user}
          onUnlocked={handleUnlocked}
          onPasswordChangeRequired={handlePasswordChangeRequired}
          onSwitchUser={handleSwitchUser}
          reason={state.reason}
        />
      )
    case 'passwordChange':
      return (
        <ChangePasswordScreen
          user={state.user}
          onChanged={handleLoggedIn}
          onUnauthorized={() => setState({ kind: 'loggedOut', notice: sessionExpiredNotice })}
          onUserSwitched={handleUserSwitched}
        />
      )
    case 'active':
      return (
        <>
          <Workspace
            key={state.session.userId}
            session={state.session}
            patient={state.patient}
            onUnauthorized={handleUnauthorized}
            onForbidden={handleForbidden}
            onPatientChange={handlePatientChange}
            questionnaireLost={state.questionnaireLost === true}
            documentLost={state.documentLost === true}
            staffValueLost={state.staffValueLost ?? null}
            onStaffValueShown={handleStaffValue}
            registerLost={state.registerLost}
            onRegisterInputChange={handleRegisterInput}
            mergeLost={state.mergeLost}
            onMergeLeft={handleMergeLeft}
            onMergeLate={handleMergeLate}
            onMergeLostSeen={handleMergeLostSeen}
            documentLock={documentLock}
            onQuestionnaireDirtyChange={handleQuestionnaireDirty}
            // 帯1の「ロック」は、自動ロックと同じ経路（画面をロックし、サーバーに1回だけ知らせる。authentication.md 3.4節）。
            onLock={handleManualLock}
            onLogout={handleLogout}
          />
          {veiled && <ScreenVeil />}
        </>
      )
  }
}

export default App
