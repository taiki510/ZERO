// 文書の設定の画面（#550 の E2c）の3つの区画と様式を直す画面が分け合う、フォーカスと断られたときの扱い（docs/specs/documents.md 29節）。
import { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react'
import { PatientsEnvContext } from '../patients/env'
import type { Outcome } from './settingsApi'

/** 画面が消えたか。消えた後に届いた応答では、何も送らず、何も変えない（ロックの後に、次の利用者のセッションで送らない）。 */
export function useAlive() {
  const alive = useRef(false)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  return alive
}

/**
 * 操作の結果でフォーカスを移す（押したボタンは、結果で消えるか押せなくなる。UI-7-6）。
 * 待つ間に職員がほかの欄や窓へ移っていたら、奪わない。確かめの窓から送るときは、窓が閉じてフォーカスの戻るボタンを mark に渡す（戻っただけで、職員が移したのではない）。
 */
export function useResultFocus() {
  const pressed = useRef<Element | null>(null)
  const [target, setTarget] = useState<{ readonly get: () => HTMLElement | null | undefined } | null>(null)
  useEffect(() => {
    if (target === null) return
    const at = document.activeElement
    const lost = at === null || at === document.body || (at as HTMLButtonElement).disabled === true
    if (lost || at === pressed.current) target.get()?.focus()
  }, [target])
  return useMemo(() => ({ mark: (button: Element | null = document.activeElement) => void (pressed.current = button), move: (get: () => HTMLElement | null | undefined) => setTarget({ get }) }), [])
}

/** 401 はログインへ、403 はセッションを問い直す。どちらでもなければ false。 */
export function useDenied() {
  const env = useContext(PatientsEnvContext)
  return useCallback((r: Pick<Outcome<unknown>, 'kind'>): boolean => {
    if (r.kind === 'unauthorized') env.onUnauthorized()
    if (r.kind === 'forbidden') env.onForbidden()
    return r.kind === 'unauthorized' || r.kind === 'forbidden'
  }, [env])
}
