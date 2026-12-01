// 画面の入口（#93）。ログイン画面・業務画面・ロック画面を切り替える。
//
// 画面の状態はサーバーのセッションに従う。起動時にセッションを問い合わせ、401 ならログイン画面を出す。
// 業務画面でサーバーが 401（失効）を返したら、画面もログイン画面に戻す（時間の判断はサーバーが正。NFR-012 の2）。
import { useCallback, useEffect, useState } from 'react'
import { fetchSession, UnauthorizedError, type Session } from './auth/session'
import { LockScreen } from './shell/LockScreen'
import { LoginScreen } from './shell/LoginScreen'
import type { OpenPatient } from './shell/PatientBanner'
import { useIdleTimer } from './shell/useIdleTimer'
import { Workspace } from './shell/Workspace'

type AppState =
  | { kind: 'checking' }
  | { kind: 'loggedOut'; notice?: string }
  | { kind: 'active'; session: Session; patient: OpenPatient | null }
  | { kind: 'locked'; session: Session; patient: OpenPatient | null }

const sessionExpiredNotice = 'セッションが終了しました。もう一度ログインしてください。'
const serverUnavailableNotice = 'サーバーに接続できませんでした。時間をおいてもう一度試してください。'

function App() {
  const [state, setState] = useState<AppState>({ kind: 'checking' })

  useEffect(() => {
    const controller = new AbortController()
    fetchSession(controller.signal)
      .then((session) => setState({ kind: 'active', session, patient: null }))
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

  const handleIdle = useCallback(() => {
    setState((current) => (current.kind === 'active' ? { ...current, kind: 'locked' } : current))
    // ロックしたら、サーバーのセッションがまだ有効かを確かめる。失効していればログイン画面にする。
    fetchSession().catch((error: unknown) => {
      if (error instanceof UnauthorizedError) {
        setState((current) => (current.kind === 'locked' ? { kind: 'loggedOut', notice: sessionExpiredNotice } : current))
      }
    })
  }, [])

  const idleTimeoutMs = state.kind === 'active' || state.kind === 'locked' ? state.session.idleTimeoutSeconds * 1000 : 0
  useIdleTimer(idleTimeoutMs, handleIdle, state.kind === 'active')

  const handleUnlocked = useCallback((session: Session) => {
    setState((current) => {
      if (current.kind !== 'locked') return current
      // 同じ利用者なら、開いていた患者を引き継ぐ。別の利用者なら引き継がず最初から（NFR-012 の3）。
      const patient = current.session.userId === session.userId ? current.patient : null
      return { kind: 'active', session, patient }
    })
  }, [])

  switch (state.kind) {
    case 'checking':
      return (
        <main>
          <p>確認しています…</p>
        </main>
      )
    case 'loggedOut':
      return (
        <LoginScreen
          notice={state.notice}
          onLoggedIn={(session) => setState({ kind: 'active', session, patient: null })}
        />
      )
    case 'locked':
      return (
        <LockScreen
          session={state.session}
          onUnlocked={handleUnlocked}
          onSwitchUser={() => setState({ kind: 'loggedOut' })}
        />
      )
    case 'active':
      return (
        <Workspace
          key={state.session.userId}
          session={state.session}
          patient={state.patient}
          onUnauthorized={handleUnauthorized}
        />
      )
  }
}

export default App
