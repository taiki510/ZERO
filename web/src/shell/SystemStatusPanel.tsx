import { useEffect, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { Notice } from '../patients/ui'
import { fetchSystemStatus, SystemStatusUnavailableError, systemStatusLabel, type SystemStatus } from '../systemStatus'

type LoadState =
  | { kind: 'loading' }
  | { kind: 'loaded'; status: SystemStatus }
  | { kind: 'failed'; message: string }

type Props = {
  /** サーバーが 401（セッションの失効）を返したときに呼ぶ。 */
  onUnauthorized: () => void
}

/** システム状態（DBインスタンスIDとアプリの版）を出す。ログイン後の業務画面に置く。 */
export function SystemStatusPanel({ onUnauthorized }: Props) {
  const [state, setState] = useState<LoadState>({ kind: 'loading' })

  useEffect(() => {
    const controller = new AbortController()
    fetchSystemStatus(controller.signal)
      .then((status) => setState({ kind: 'loaded', status }))
      .catch((error: unknown) => {
        if (controller.signal.aborted) return
        if (error instanceof UnauthorizedError) {
          onUnauthorized()
          return
        }
        // 何ができなかったかと次にすることを書く。HTTP の番号・例外の文は出さない（UI-6-2）。
        setState({
          kind: 'failed',
          message:
            error instanceof SystemStatusUnavailableError
              ? 'システム状態を読み込めませんでした。サーバーかデータベースが応答していません。時間をおいて画面を開き直し、続くときは管理者に知らせてください。'
              : 'システム状態を読み込めませんでした。通信を確かめて、画面を開き直してください。',
        })
      })
    return () => controller.abort()
  }, [onUnauthorized])

  return (
    <section aria-label="システム状態">
      <h2>システム状態</h2>
      {state.kind === 'loading' && <p>確認しています…</p>}
      {state.kind === 'failed' && <Notice kind="error">{state.message}</Notice>}
      {state.kind === 'loaded' && (
        <dl>
          <dt>状態</dt>
          <dd>{systemStatusLabel(state.status.status)}</dd>
          <dt>DBインスタンスID</dt>
          <dd>{state.status.instanceId}</dd>
          <dt>アプリの版</dt>
          <dd>{state.status.applicationVersion}</dd>
        </dl>
      )}
    </section>
  )
}
