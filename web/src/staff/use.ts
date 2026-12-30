// 職員の管理の画面で共通の手順（docs/specs/staff-administration.md 20.12・20.13）。
import { createContext, useCallback, useContext, useEffect, useId, useRef, useState, type ReactNode } from 'react'
import { UnauthorizedError } from '../auth/session'
import { useAlive } from '../labMatching/reader'
import { ForbiddenError, type Problem, type ApiResult } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatTime, type NoticeKind } from '../ui'
import { getStaff, postUnlock, type StaffList, type StaffRow } from './api'
import { isLockedOut } from './rules'
import { forbiddenText, whoSan } from './text'

/** 値の窓（仮のパスワード・認証アプリの鍵）が出ている人。ロックの後に「表示は終わりました」を出すため、枠が覚える。値そのものは渡さない。 */
export type ShownValue = { readonly kind: 'password' | 'authenticator'; readonly userId: string; readonly displayName: string }

/** 職員の管理の画面が、業務の枠（Workspace）に頼むこと。 */
export type StaffEnv = {
  readonly myUserId: string
  /** 保存していない入力があるか（窓の理由・登録の欄）。key ごとに持つ。 */
  readonly hold: (key: string, dirty: boolean) => void
  readonly openStaff: (staffId: string) => void
  /** 申請の画面を開く。渡した申請を選んだ状態にする。 */
  readonly openChanges: (changeId: string | null) => void
  /** 申請の件数が変わったかもしれない。左の列の件数を読み直す。 */
  readonly onChanged: () => void
  readonly valueShown: (value: ShownValue | null) => void
}
export const StaffEnvContext = createContext<StaffEnv>({
  myUserId: '',
  hold: () => undefined,
  openStaff: () => undefined,
  openChanges: () => undefined,
  onChanged: () => undefined,
  valueShown: () => undefined,
})

/**
 * 1回の要求の結果。unknown は、サーバーで済んだかが分からないもの（応答がない・5xx・応答の形が違う）。
 * gone は、待つ間に画面が消えた（別の画面・ロック・別の利用者）。受け取った側は何もしない。
 */
export type Attempt<T> =
  | { readonly kind: 'ok'; readonly value: T }
  | { readonly kind: 'problem'; readonly problem: Problem }
  | { readonly kind: 'unknown' }
  | { readonly kind: 'forbidden' }
  | { readonly kind: 'gone' }

export function useAttempt() {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  return useCallback(
    async <T>(send: () => Promise<ApiResult<T>>): Promise<Attempt<T>> => {
      try {
        const result = await send()
        if (!alive.current) return { kind: 'gone' }
        if (result.ok) return { kind: 'ok', value: result.value }
        return result.problem.status >= 500 ? { kind: 'unknown' } : { kind: 'problem', problem: result.problem }
      } catch (e) {
        if (!alive.current) return { kind: 'gone' }
        if (e instanceof UnauthorizedError) {
          env.onUnauthorized()
          return { kind: 'forbidden' }
        }
        if (e instanceof ForbiddenError) {
          env.onForbidden()
          return { kind: 'forbidden' }
        }
        return { kind: 'unknown' }
      }
    },
    [env, alive],
  )
}

export type StaffListState = {
  readonly list: StaffList | null
  readonly failed: boolean
  readonly loading: boolean
  /** 読み直す。読めた内容を返す（読めなければ null）。画面に当てるのは、最後に頼んだ読みだけ。 */
  readonly reload: () => Promise<StaffList | null>
  /** 操作の応答で分かった値を、読み直しを待たずに当てる。 */
  readonly patch: (staffId: string, values: Partial<StaffRow>) => void
}

export function useStaffList(): StaffListState {
  const attempt = useAttempt()
  const [list, setList] = useState<StaffList | null>(null)
  const [failed, setFailed] = useState(false)
  const [loading, setLoading] = useState(true)
  const generation = useRef(0)
  const read = useCallback(() => {
    const mine = ++generation.current
    return attempt(getStaff).then((got) => {
      if (got.kind === 'gone') return null
      if (mine === generation.current) {
        setLoading(false)
        setFailed(got.kind !== 'ok')
        if (got.kind === 'ok') setList(got.value)
      }
      return got.kind === 'ok' ? got.value : null
    })
  }, [attempt])
  const reload = useCallback(() => {
    setLoading(true)
    return read()
  }, [read])
  useEffect(() => {
    // 開いたときに1回読む（監査に残り、無操作の時刻を進める読みなので、自動では読み直さない。20.2）。
    void read()
  }, [read])
  const patch = useCallback((staffId: string, values: Partial<StaffRow>) => {
    setList((l) => (l === null ? l : { ...l, staff: l.staff.map((s) => (s.staffId === staffId ? { ...s, ...values } : s)) }))
  }, [])
  return { list, failed, loading, reload, patch }
}

// ---- 結果の知らせ ----

export type Flash = {
  readonly kind: NoticeKind
  readonly body: ReactNode
  /** 窓を閉じて出したか（2度押しの覆いを置き、フォーカスは必ず移す）。 */
  readonly fromDialog?: boolean
  /** 窓のない操作で押したボタン。フォーカスがまだここにあるときだけ、知らせへ移す。 */
  readonly from?: Element | null
}

/**
 * 結果の知らせ（20.6）。出したらフォーカスを移す。窓から出したときは必ず、窓のない操作（ロックを解く）では、
 * 待つ間に別の欄や窓へ移っていなければ移す。次に送るときと［読み直す］で消す（窓を開いて［やめる］では消さない）。
 */
export function useFlash(initial: Flash | null = null) {
  const [shown, setShown] = useState<(Flash & { readonly n: number }) | null>(initial === null ? null : { ...initial, n: 1 })
  const n = useRef(1)
  const area = useRef<HTMLDivElement>(null)
  const show = useCallback((flash: Flash) => setShown({ ...flash, n: ++n.current }), [])
  const clear = useCallback(() => setShown(null), [])
  const at = shown?.n ?? 0
  const force = shown?.fromDialog === true
  const from = shown?.from ?? null
  useEffect(() => {
    if (at === 0) return
    const active = document.activeElement
    const free = active === null || active === document.body || active === from
    if (force || free) area.current?.focus()
  }, [at, force, from])
  return { shown, area, show, clear }
}

export type FlashState = ReturnType<typeof useFlash>

/** 窓の実行のボタンが押されたら、前の知らせを消す（窓を開いて［やめる］では消さない）。 */
export const BeforeSendContext = createContext<() => void>(() => undefined)

/** ロックを解く（20.4）。窓を出さない。失うものがなく、もう一度押しても害がない。 */
export function useUnlock(staff: StaffListState, flash: FlashState) {
  const attempt = useAttempt()
  const flight = useRef(false)
  const [busy, setBusy] = useState(false)
  const unlock = async (row: StaffRow) => {
    if (flight.current) return
    flight.current = true
    setBusy(true)
    const from = document.activeElement
    flash.clear()
    const got = await attempt(() => postUnlock(row.userId))
    if (got.kind === 'gone') return
    if (got.kind === 'ok') {
      staff.patch(row.staffId, { credentials: { ...row.credentials, lockedUntil: null } })
      flash.show({ kind: 'done', body: `${whoSan(row)}のロックを解きました（${formatTime(new Date())}）。パスワードは変わっていません。`, from })
      void staff.reload()
    } else if (got.kind === 'forbidden') {
      flash.show({ kind: 'error', body: forbiddenText, from })
    } else {
      const fresh = await staff.reload()
      const now = fresh?.staff.find((s) => s.staffId === row.staffId)
      if (got.kind === 'problem') flash.show({ kind: 'error', body: got.problem.status === 404 ? 'この職員が見つかりません。［一覧を読み直す］を押してください。' : `${whoSan(row)}のロックを解けませんでした。${Object.values(got.problem.errors)[0] ?? ''}`, from })
      else if (fresh !== null && now !== undefined && !isLockedOut(now, fresh.asOf)) flash.show({ kind: 'info', body: `${whoSan(row)}は、ロックされていません（${formatTime(fresh.asOf)} 時点）。`, from })
      else flash.show({ kind: 'warning', body: `${whoSan(row)}のロックを解けたか、確かめられませんでした。もう一度［ロックを解く］を押してください。`, from })
    }
    flight.current = false
    setBusy(false)
  }
  return { unlock, busy }
}

/** 保存していない入力の印を、枠に知らせる。画面・窓が消えたら外す。 */
export function useHold(dirty: boolean) {
  const { hold } = useContext(StaffEnvContext)
  const key = useId()
  useEffect(() => {
    hold(key, dirty)
    return () => hold(key, false)
  }, [hold, key, dirty])
}

/** 送信を1つずつにする。描き直しの前の2回目の押しも、ref で止める。 */
export function useBusy() {
  const [busy, setBusy] = useState(false)
  const flight = useRef(false)
  const once = useCallback(async (work: () => Promise<void>) => {
    if (flight.current) return
    flight.current = true
    setBusy(true)
    try {
      await work()
    } finally {
      flight.current = false
      setBusy(false)
    }
  }, [])
  return { busy, once }
}
