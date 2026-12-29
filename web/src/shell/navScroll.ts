// 左の行き先の列の、2つの区画（「業務」と「開いている患者」）を送る処理（V-01・V-59。docs/specs/experience-design.md 3.3.1 の「現在の項目を見せる処理」。#1365）。
// 送る契機は次の3つと、別の患者を開いたときだけ。区画だけを送り、ページと本体は動かさない（scrollIntoView は祖先の区画も動かしうるので使わない）。
//   1. 現在の項目が変わったとき：その項目がある区画を、項目が見えるところまで送る。
//   2. 区画の高さか中身が変わったとき（窓の大きさ、帯2の伸び縮み、患者の組が出る・消える、件数）：変わる前に現在の項目が見えていた場合だけ、同じように送る。
//      職員が別の項目を探して送った位置を、件数の読み直しで戻さない（押す直前に項目が動くと、隣を押す）。
//   3. 画面を移った先の現在の項目が業務の組にないとき：業務の組を一番上へ戻す（［未確認の結果］などの件数を隠れたまま残さない。UI-4-4・HZ-527）。
import { useCallback, useEffect, useLayoutEffect, useRef, type RefObject } from 'react'

/** 端数のため、1px までのはみ出しは見えていると数える。 */
const TOLERANCE = 1

/** 区画の見える範囲（上の枠線を除く）。帯2の高さには端数があり、clientHeight は丸めた値なので、端数のある箱で測る。 */
function viewOf(region: HTMLElement): { top: number; bottom: number } {
  const box = region.getBoundingClientRect()
  return { top: box.top + region.clientTop, bottom: box.bottom }
}

function isSeen(region: HTMLElement, item: HTMLElement): boolean {
  const view = viewOf(region)
  const box = item.getBoundingClientRect()
  return box.top >= view.top - TOLERANCE && box.bottom <= view.bottom + TOLERANCE
}

/** 項目が見えるところまで、区画を最小限送る。区画より高い項目は、上の端をそろえる。送る位置の端数はブラウザが丸めるので、項目が切れない側に丸めておく。 */
function bringIntoView(region: HTMLElement, item: HTMLElement): void {
  const view = viewOf(region)
  const box = item.getBoundingClientRect()
  if (box.top < view.top) region.scrollTop = Math.floor(region.scrollTop - (view.top - box.top))
  else if (box.bottom > view.bottom) region.scrollTop = Math.ceil(region.scrollTop + Math.min(box.bottom - view.bottom, box.top - view.top))
}

const currentIn = (region: HTMLElement | null) => region?.querySelector<HTMLElement>('[aria-current="page"]') ?? null

/** 前に区画を合わせたときの様子。 */
type Settled = {
  screen: string
  patient: number | null
  item: HTMLElement | null
  /** 現在の項目が見えていたか（職員が送るたびに書き換える）。 */
  seen: boolean
  /** 現在の項目がある区画の、見える高さと中身の高さ。scroll の知らせが、配置が変わる前のものかを見分ける。 */
  view: number
  content: number
}

/**
 * @param screen 開いている画面を表す値（同じ画面なら同じ文字）。
 * @param patient 開いている患者の回（開いていなければ null）。
 */
export function useNavScroll(screen: string, patient: number | null): { businessRef: RefObject<HTMLDivElement | null>; patientRef: RefObject<HTMLDivElement | null> } {
  const businessRef = useRef<HTMLDivElement>(null)
  const patientRef = useRef<HTMLDivElement>(null)
  const settled = useRef<Settled | null>(null)

  const regionOf = useCallback((item: HTMLElement | null) => [businessRef.current, patientRef.current].find((r) => r !== null && item !== null && r.contains(item)) ?? null, [])
  const settle = useCallback(
    (at: { screen: string; patient: number | null }, item: HTMLElement | null) => {
      const region = regionOf(item)
      settled.current = { ...at, item, seen: region !== null && item !== null && isSeen(region, item), view: region?.clientHeight ?? 0, content: region?.scrollHeight ?? 0 }
    },
    [regionOf],
  )

  // 契機の1・3と、別の患者を開いたとき。現在の項目は、画面を移った後に遅れて出ることもある（文書など）ので、描くたびに見比べる。
  // 変わっていなければ何も測らない。
  useLayoutEffect(() => {
    const before = settled.current
    const item = currentIn(businessRef.current) ?? currentIn(patientRef.current)
    const moved = before === null || before.screen !== screen || before.patient !== patient
    if (!moved && before.item === item) return
    if (moved && currentIn(businessRef.current) === null && businessRef.current !== null) businessRef.current.scrollTop = 0
    if (before?.patient !== patient && patientRef.current !== null) patientRef.current.scrollTop = 0
    const region = regionOf(item)
    if (region !== null && item !== null) bringIntoView(region, item)
    settle({ screen, patient }, item)
  })

  // 契機の2。
  const hasPatient = patient !== null
  useEffect(() => {
    const regions = [businessRef.current, patientRef.current].filter((r) => r !== null)
    const onScroll = () => {
      const last = settled.current
      const region = regionOf(last?.item ?? null)
      if (last === null || last.item === null || region === null) return
      // 高さや中身が変わった後に届いた知らせは、変わる前の位置を表さない。下の ResizeObserver に任せる
      if (region.clientHeight !== last.view || region.scrollHeight !== last.content) return
      last.seen = isSeen(region, last.item)
    }
    for (const r of regions) r.addEventListener('scroll', onScroll, { passive: true })
    const observer =
      typeof ResizeObserver === 'undefined'
        ? null
        : new ResizeObserver(() => {
            const last = settled.current
            if (last === null) return
            const region = regionOf(last.item)
            if (last.seen && region !== null && last.item !== null) bringIntoView(region, last.item)
            settle(last, last.item)
          })
    // 区画の高さは、中身が伸びても上限で止まる。中身の高さも見る
    for (const r of regions) for (const el of [r, ...r.children]) observer?.observe(el)
    return () => {
      for (const r of regions) r.removeEventListener('scroll', onScroll)
      observer?.disconnect()
    }
  }, [hasPatient, regionOf, settle])

  return { businessRef, patientRef }
}
