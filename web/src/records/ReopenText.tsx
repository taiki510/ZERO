// 面と窓の知らせのうち、受付の開き直しを頼む文（docs/specs/unfinalized-records.md 12.6）。行き先の言葉は診察画面が1か所で決める（draftMark.ts）。
import { useReopenText } from './draftMark'

export function ReopenText({ children }: { children: string }) {
  return useReopenText()(children)
}
