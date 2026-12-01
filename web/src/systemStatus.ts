import { UnauthorizedError } from './auth/session'

/** GET /api/system/status の応答（バックエンドの SystemStatus と同じ形）。 */
export type SystemStatus = {
  status: string
  instanceId: string
  instanceCreatedAt: string
  applicationVersion: string
}

export async function fetchSystemStatus(signal?: AbortSignal): Promise<SystemStatus> {
  const response = await fetch('/api/system/status', { signal, credentials: 'same-origin' })
  if (response.status === 401) throw new UnauthorizedError()
  if (!response.ok) {
    throw new Error(`システム状態を取得できませんでした（HTTP ${response.status}）`)
  }
  return (await response.json()) as SystemStatus
}
