import { useEffect, useState } from 'react'
import { fetchSystemStatus, type SystemStatus } from './systemStatus'

type LoadState =
  | { kind: 'loading' }
  | { kind: 'loaded'; status: SystemStatus }
  | { kind: 'failed'; message: string }

function App() {
  const [state, setState] = useState<LoadState>({ kind: 'loading' })

  useEffect(() => {
    const controller = new AbortController()
    fetchSystemStatus(controller.signal)
      .then((status) => setState({ kind: 'loaded', status }))
      .catch((error: unknown) => {
        if (controller.signal.aborted) return
        setState({ kind: 'failed', message: error instanceof Error ? error.message : String(error) })
      })
    return () => controller.abort()
  }, [])

  return (
    <main>
      <h1>ZERO（試作・架空データ専用）</h1>
      <section aria-label="システム状態">
        <h2>システム状態</h2>
        {state.kind === 'loading' && <p>確認しています…</p>}
        {state.kind === 'failed' && <p role="alert">{state.message}</p>}
        {state.kind === 'loaded' && (
          <dl>
            <dt>状態</dt>
            <dd>{state.status.status}</dd>
            <dt>DBインスタンスID</dt>
            <dd>{state.status.instanceId}</dd>
            <dt>アプリの版</dt>
            <dd>{state.status.applicationVersion}</dd>
          </dl>
        )}
      </section>
    </main>
  )
}

export default App
