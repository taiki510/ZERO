// 画面の入口（#93・#83）。ログイン画面・業務画面・ロック画面・新しいパスワードの画面を切り替える。
//
// 画面の状態はサーバーのセッションに従う。起動時にセッションを問い合わせ、401 ならログイン画面、
// ロック中ならロック画面、管理者の再設定の後なら新しいパスワードの画面を出す。業務画面でサーバーが 401（失効）を返したら、
// 画面もログイン画面に戻す（時間の判断はサーバーが正。NFR-012 の2）。
//
// ロックの強制はサーバーにある（#83。docs/specs/web-shell.md 2.1節）。画面がロックしたらサーバーに知らせ（POST /api/auth/lock）、
// サーバーはロック中のセッションに業務のAPIを使わせず、再読み込み・別のタブでもロック中と答える。
// サーバーに知らせられなかったときも、画面は業務画面を消したままにする。
import { useCallback, useEffect, useRef, useState } from 'react'
import { bindUser } from './auth/http'
import {
  fetchSessionState,
  lockSession,
  logout,
  reportActivity,
  UnauthorizedError,
  type PendingUser,
  type Session,
} from './auth/session'
import { AuthFrame } from './shell/AuthFrame'
import authStyles from './shell/AuthFrame.module.css'
import { ChangePasswordScreen } from './shell/ChangePasswordScreen'
import { LockScreen, type LockReason } from './shell/LockScreen'
import { LoginScreen } from './shell/LoginScreen'
import type { PatientRef } from './shell/PatientBanner'
import { activityReportIntervalMs, useIdleTimer } from './shell/useIdleTimer'
import { Workspace } from './shell/Workspace'

type LockedUser = PendingUser & { readonly displayName?: string }

type AppState =
  | { kind: 'checking' }
  | { kind: 'loggedOut'; notice?: string }
  // questionnaireLost：問診の画面に、保存していない入力がある状態でロックした（あったかどうかだけ。患者も中身も持たない。questionnaire-intake.md 17.16 の Q3）。
  | { kind: 'active'; session: Session; patient: PatientRef | null; questionnaireLost?: boolean }
  | { kind: 'locked'; user: LockedUser; patient: PatientRef | null; reason: LockReason; questionnaireLost?: boolean }
  | { kind: 'passwordChange'; user: PendingUser }

const sessionExpiredNotice = 'セッションが終了しました。もう一度ログインしてください。'
const userChangedNotice = 'この端末で別の利用者がログインしました。もう一度ログインしてください。'
const loggedOutNotice = 'ログアウトしました。'
const serverUnavailableNotice = 'サーバーに接続できませんでした。時間をおいてもう一度試してください。'

function App() {
  const [state, setState] = useState<AppState>({ kind: 'checking' })
  // ロックをサーバーに知らせるのは、業務画面からロックに移るときの1回だけ（画面の時計が何度発火しても二重に送らない）。
  const lockNotified = useRef(false)
  // いま、問診の画面に保存していない入力があるか。問診の画面が知らせ、消えると false に戻る。
  const questionnaireDirty = useRef(false)
  const handleQuestionnaireDirty = useCallback((dirty: boolean) => {
    questionnaireDirty.current = dirty
  }, [])

  useEffect(() => {
    const controller = new AbortController()
    fetchSessionState(controller.signal)
      .then((server) => {
        // 画面を出す前に結び付ける（業務画面は、出した直後から読みを送る）。
        bindUser(server.kind === 'active' ? server.session : server.user)
        if (server.kind === 'active') setState({ kind: 'active', session: server.session, patient: null })
        else if (server.kind === 'locked') setState({ kind: 'locked', user: server.user, patient: null, reason: 'server' })
        else setState({ kind: 'passwordChange', user: server.user })
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted) return
        setState(
          error instanceof UnauthorizedError ? { kind: 'loggedOut' } : { kind: 'loggedOut', notice: serverUnavailableNotice },
        )
      })
    return () => controller.abort()
  }, [])

  const handleUnauthorized = useCallback(() => {
    setState({ kind: 'loggedOut', notice: sessionExpiredNotice })
  }, [])

  // 画面をロックする。自動ロック（'idle'）と帯1の「ロック」（'manual'、#185）は同じ経路を通る。
  const lockScreen = useCallback((reason: 'idle' | 'manual') => {
    const questionnaireLost = questionnaireDirty.current
    setState((current) =>
      current.kind === 'active'
        ? { kind: 'locked', user: current.session, patient: current.patient, reason, questionnaireLost }
        : current,
    )
    if (lockNotified.current) return
    lockNotified.current = true
    // サーバーのセッションもロックする（失敗しても画面はロックのまま）。その後、サーバーの利用者を確かめる。
    // 失効していれば、または画面の利用者と違う利用者を答えたら（別のタブで別の利用者がログインして Cookie が入れ替わった場合）、
    // ログイン画面にする。
    void lockSession()
      .catch(() => undefined)
      .then(() => fetchSessionState())
      .then((server) => {
        const serverUserId = server.kind === 'active' ? server.session.userId : server.user.userId
        setState((current) =>
          current.kind === 'locked' && current.user.userId !== serverUserId
            ? { kind: 'loggedOut', notice: userChangedNotice }
            : current,
        )
      })
      .catch((error: unknown) => {
        if (error instanceof UnauthorizedError) {
          setState((current) => (current.kind === 'locked' ? { kind: 'loggedOut', notice: sessionExpiredNotice } : current))
        }
      })
  }, [])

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

  // 起動時にログインしていなければ、最初のログインでページを利用者に結び付ける。2回目からは、別の利用者でも
  // 結び付きを変えない（bindUser。docs/specs/session-user-match.md 4.3）。
  const handleLoggedIn = useCallback((session: Session) => {
    bindUser(session)
    lockNotified.current = false
    setState({ kind: 'active', session, patient: null })
  }, [])

  const handleUnlocked = useCallback((session: Session) => {
    lockNotified.current = false
    setState((current) => {
      if (current.kind !== 'locked') return current
      // 同じ医療機関の同じ利用者なら、開いていた患者を引き継ぐ。別の利用者なら引き継がず最初から（NFR-012 の3）。
      // 医療機関コードも比べる（別の医療機関の同じ利用者IDに、前の患者の表示を持ち込まない。臨床安全レビューの推奨）。
      const sameUser =
        current.user.userId === session.userId &&
        current.user.tenantCode !== undefined &&
        current.user.tenantCode === session.tenantCode
      const patient = sameUser ? current.patient : null
      // 書きかけが消えたことも、同じ利用者にだけ知らせる。別の利用者が入ったら捨てる（REQ-204）。
      return { kind: 'active', session, patient, questionnaireLost: sameUser && current.questionnaireLost === true }
    })
  }, [])

  // 「別の利用者でログインする」：サーバーのセッションを終えてからログイン画面に移る（web-shell.md 3節の必須事項2）。
  // 失敗したら例外のまま返し、ロック画面が知らせる（終えたことを確かめられないまま移らない）。
  const handleSwitchUser = useCallback(async () => {
    await logout()
    setState({ kind: 'loggedOut' })
  }, [])

  // 帯1の「ログアウト」（UI-2-3、authentication.md 3.5節）：サーバーのセッションを終えてからログイン画面に移る。
  // 失敗したら例外のまま返し、業務画面が知らせる（終えたことを確かめられないままログイン画面に移らない。
  // 移ると、サーバーには前の利用者のセッションが残り、再読み込みで前の利用者の業務画面に戻る）。
  const handleLogout = useCallback(async () => {
    await logout()
    setState({ kind: 'loggedOut', notice: loggedOutNotice })
  }, [])

  // 業務のAPIが 403 を返した：まずセッションを問い直す（UI-6-6）。ロック中ならロック画面に移し、患者の表示を消す。
  const handleForbidden = useCallback(() => {
    fetchSessionState()
      .then((server) => {
        if (server.kind === 'locked') {
          lockNotified.current = true
          const dirty = questionnaireDirty.current
          setState((current) => {
            if (current.kind !== 'active') return current
            // 別のタブで別の利用者がログインしてロックしたときは、この画面の書きかけのことをその人に知らせない
            const own = current.session.userId === server.user.userId && current.session.tenantCode === server.user.tenantCode
            return { kind: 'locked', user: server.user, patient: null, reason: 'server', questionnaireLost: own && dirty }
          })
        } else if (server.kind === 'passwordChange') setState({ kind: 'passwordChange', user: server.user })
      })
      .catch((error: unknown) => {
        if (error instanceof UnauthorizedError) handleUnauthorized()
      })
  }, [handleUnauthorized])

  // このタブで開いている患者を覚える（同じ利用者がロックを解いたときに開き直す）。
  const handlePatientChange = useCallback((patient: PatientRef | null) => {
    setState((current) => (current.kind === 'active' && current.patient !== patient ? { ...current, patient } : current))
  }, [])

  const handlePasswordChangeRequired = useCallback((user: PendingUser) => {
    bindUser(user)
    setState({ kind: 'passwordChange', user })
  }, [])

  switch (state.kind) {
    case 'checking':
      return (
        <AuthFrame>
          <div className={authStyles.card}>
            <p role="status">ログインの状態を確かめています…</p>
          </div>
        </AuthFrame>
      )
    case 'loggedOut':
      return (
        <LoginScreen notice={state.notice} onLoggedIn={handleLoggedIn} onPasswordChangeRequired={handlePasswordChangeRequired} />
      )
    case 'locked':
      return (
        <LockScreen
          user={state.user}
          onUnlocked={handleUnlocked}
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
        />
      )
    case 'active':
      return (
        <Workspace
          key={state.session.userId}
          session={state.session}
          patient={state.patient}
          onUnauthorized={handleUnauthorized}
          onForbidden={handleForbidden}
          onPatientChange={handlePatientChange}
          questionnaireLost={state.questionnaireLost === true}
          onQuestionnaireDirtyChange={handleQuestionnaireDirty}
          // 帯1の「ロック」は、自動ロックと同じ経路（画面をロックし、サーバーに1回だけ知らせる。authentication.md 3.4節）。
          onLock={handleManualLock}
          onLogout={handleLogout}
        />
      )
  }
}

export default App
