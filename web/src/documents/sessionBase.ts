// 文書を書く画面（DW）と、文書の一覧と窓口（DO）の保管役に共通の土台（docs/specs/documents.md 20.13）。
// 応答を待つたびに「この画面がまだ残っているか（alive）」を確かめるための印と、断りの受け方を1か所に置く。
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult, type Problem } from '../patients/api'

export type BaseEnv = {
  /** サーバーが開く理由を求めたときに聞く（選ばずに閉じたら null）。 */
  readonly askReason: () => Promise<string | null>
  readonly onUnauthorized: () => void
  /** 403 を受けた。まずセッションを問い直す（別のタブでロックされていれば、患者の情報を消してロック画面に替わる。UI-6-6）。 */
  readonly onForbidden: () => void
}

/** ok の status は、作った（201）か、前に作ったもの（送り直しの 200）かを見分けるため。 */
export type Outcome<V> = { readonly kind: 'ok'; readonly value: V; readonly status: number } | { readonly kind: 'problem'; readonly problem: Problem } | { readonly kind: 'forbidden' } | { readonly kind: 'unknown' }

export const titleOf = (p: Problem): string => Object.values(p.errors)[0] ?? (typeof p.body.title === 'string' ? p.body.title : '')
export const because = (text: string): string => (text === '' ? '' : /[。）]$/.test(text) ? text : `${text}。`)
/** 断られた理由の文（権限の断りと、サーバーの題）。 */
export const refusalText = (out: Exclude<Outcome<unknown>, { kind: 'ok' }>): string => (out.kind === 'forbidden' ? 'この操作をする権限がありません。' : out.kind === 'problem' ? because(titleOf(out.problem)) : '')

export abstract class SessionBase<S, E extends BaseEnv> {
  protected s: S
  private readonly listeners = new Set<() => void>()
  protected alive = false
  protected env: E | null = null
  protected reason: string | null

  constructor(initial: S, accessReason: string | null) {
    this.s = initial
    this.reason = accessReason
  }

  readonly subscribe = (f: () => void): (() => void) => {
    this.listeners.add(f)
    return () => this.listeners.delete(f)
  }
  readonly get = (): S => this.s
  readonly connect = (env: E): void => {
    this.env = env
  }
  protected set(patch: Partial<S>): void {
    this.s = { ...this.s, ...patch }
    for (const f of this.listeners) f()
  }

  /** 職員が開く理由を選んだ。 */
  protected reasonChosen(reason: string): void {
    this.reason = reason
  }

  protected async withReason<V>(run: (reason: string | null) => Promise<V>): Promise<V> {
    try {
      return await run(this.reason)
    } catch (e) {
      if (!(e instanceof ForbiddenError && e.reasonRequired) || !this.alive || this.env === null) throw e
      const chosen = await this.env.askReason()
      if (chosen === null || !this.alive) throw e
      this.reasonChosen(chosen)
      return run(chosen)
    }
  }

  /** 401・403 を枠に知らせる。画面が消えた後と、開く理由の求め（権限の断りではない）では知らせない。 */
  protected noteRefused(e: unknown): void {
    if (!this.alive) return
    if (e instanceof UnauthorizedError) this.env?.onUnauthorized()
    else if (e instanceof ForbiddenError && !e.reasonRequired) this.env?.onForbidden()
  }

  protected async attempt<V>(run: () => Promise<ApiResult<V>>): Promise<Outcome<V>> {
    try {
      const r = await run()
      if (r.ok) return { kind: 'ok', value: r.value, status: r.status }
      // 符号のない 5xx は、書いた後に落ちたこともある。断られたとは言い切らない（HZ-104）
      return r.problem.status >= 500 && r.problem.type === '' ? { kind: 'unknown' } : { kind: 'problem', problem: r.problem }
    } catch (e) {
      this.noteRefused(e)
      return { kind: e instanceof ForbiddenError ? 'forbidden' : 'unknown' }
    }
  }
}
