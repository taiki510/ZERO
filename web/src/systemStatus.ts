import { sendRequest } from './auth/http'
import { UnauthorizedError } from './auth/session'

/** GET /api/system/status の応答（バックエンドの SystemStatus と同じ形）。 */
export type SystemStatus = {
  status: string
  instanceId: string
  instanceCreatedAt: string
  applicationVersion: string
}

/**
 * システム状態を取得できなかった（サーバーが 401 以外の失敗を返した）ことを表す。
 * 画面には HTTP の番号を出さない（UI-6-2）。番号は調べるときのためにだけ持つ。
 */
export class SystemStatusUnavailableError extends Error {
  readonly httpStatus: number
  constructor(httpStatus: number) {
    super('システム状態を取得できませんでした')
    this.name = 'SystemStatusUnavailableError'
    this.httpStatus = httpStatus
  }
}

export async function fetchSystemStatus(signal?: AbortSignal): Promise<SystemStatus> {
  const response = await sendRequest('/api/system/status', { signal })
  if (response.status === 401) throw new UnauthorizedError()
  if (!response.ok) throw new SystemStatusUnavailableError(response.status)
  return (await response.json()) as SystemStatus
}

/** 「状態」を画面の言葉にする（UI-6-2、9節。英語の状態名を本文に出さない）。サーバーが返すのはいまは ok だけ。 */
export function systemStatusLabel(status: string): string {
  return status === 'ok' ? '正常' : '不明（画面が知らない状態です。管理者に知らせてください）'
}
