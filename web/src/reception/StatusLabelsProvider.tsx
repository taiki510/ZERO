// 受付の状態の名前を読み、子の画面に配る（docs/specs/reception-list-remaining.md 14.9、7.5）。
// 業務画面の枠（Workspace）が、ログインの直後とロックを解いた後（どちらも枠を作り直す。App はロック中に枠を外す）に
// GET /api/reception/status-labels を1回読む。受付一覧の応答の statusLabels が届いたら、その値で差し替える（15秒ごとに新しくなる）。
// 読めないとき・認証が切れたときは既定の名前（format.ts）のまま（名前は表示だけで意味は変わらないので知らせない。認証切れは業務の口が扱う）。
// 受付一覧を開かずに診察画面・会計連携の画面を開く経路でも、同じ状態を画面ごとに別の言葉で読まないようにする（UW-1-3、UI-4-2）。
import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react'
import { fetchStatusLabels, type StatusLabels } from './api'
import { statusLabels as defaultStatusLabels } from './format'
import { sameStatusLabels, StatusLabelsContext } from './statusLabelsContext'

/** reads が false なら読まない（戻した環境の見直し中は、受付の口が 403 になる。#1643）。既定の名前のまま。 */
export function StatusLabelsProvider({ reads = true, children }: { reads?: boolean; children: ReactNode }) {
  const [labels, setLabels] = useState<StatusLabels>(defaultStatusLabels)
  const replace = useCallback((next: StatusLabels) => {
    setLabels((current) => (sameStatusLabels(current, next) ? current : next))
  }, [])

  useEffect(() => {
    if (!reads) return
    let live = true
    fetchStatusLabels()
      .then((r) => {
        if (live && r.ok && r.value !== null) replace(r.value)
      })
      .catch(() => {
        // 読めなければ既定の名前のまま（14.9）
      })
    return () => {
      live = false
    }
  }, [reads, replace])

  const value = useMemo(() => ({ labels, replace }), [labels, replace])
  return <StatusLabelsContext.Provider value={value}>{children}</StatusLabelsContext.Provider>
}
