// 予診の画面を、だれが・どこから開くか（docs/specs/preinterview.md 8節・15.2。#531）。表示の出し分けだけに使い、許可の判断はサーバー（ADR-0005）。
import { useHasPermission } from '../auth/permissions'

/** 身長・体重だけを記録できる職員か（管理栄養士。看護師・医師を兼ねる職員は、全部を記録できるので当たらない）。 */
export function useHeightWeightOnly(): boolean {
  const full = useHasPermission('preinterview.record')
  const heightWeight = useHasPermission('preinterview.record.height_weight')
  return heightWeight && !full
}

/** 予診を開き直すときに頼む一覧の名前。受付一覧の予診の入口は preinterview.record が要るので、身長・体重だけの職員には栄養指導の一覧を案内する。 */
export function useEntryListName(): '受付一覧' | '栄養指導の一覧' {
  return useHeightWeightOnly() ? '栄養指導の一覧' : '受付一覧'
}
