// 開く理由の窓（docs/specs/patients-ui.md 2.2節）を出す順番（#1207。HZ-006・HZ-562）。
// 理由を求めるのは、別の患者を開くとき（open）と、開いている患者の読み（read。処方箋・診察・保険）の2つ。窓は1つなので、求めは並べて1つずつ出す。
//   ・出ている窓は、［開く］か［やめる］で答えるまで、別の患者の求めで替えない（選びかけた手元で患者が入れ替わらないようにする）
//   ・別の患者を開いている途中は、開いている患者の読みの求めを出さずに待たせる（押したのと違う患者の窓を割り込ませない）
//   ・患者が開いた・閉じたら、残りの求めをすべて「選ばずに閉じた」で終える（答えを待ったままの読みも、前の患者の窓も残さない）
import { useCallback, useRef, useState, type RefObject } from 'react'
import type { AccessReason } from '../patients/api'

type Request = {
  readonly kind: 'open' | 'read'
  /** open は開き始めた世代、read は開いている患者の「開いた回」の印。同じ回の read は1つの求めにまとめる。 */
  readonly token: number
  /** 窓に書く患者の識別情報。 */
  readonly identity: string
  /** 理由が選ばれたとき、待っている側に答える前に行うこと。 */
  readonly onChosen?: (reason: AccessReason) => void
}

type Ask = Request & {
  /** 求めごとに違う番号。窓の key にして、前の窓で選んだ理由を次の患者の窓に残さない。 */
  readonly id: number
  readonly answer: Promise<AccessReason | null>
  readonly resolve: (reason: AccessReason | null) => void
}

export type ReasonPrompt = { readonly id: number; readonly identity: string; readonly choose: (reason: AccessReason) => void; readonly cancel: () => void }

/** pendingOpen は、開いている途中の患者の世代（なければ null）。途中でなくなったら showNext を呼ぶこと（待たせた求めを出すため）。 */
export function useReasonAsks(pendingOpen: RefObject<number | null>) {
  const [prompt, setPrompt] = useState<ReasonPrompt | null>(null)
  const shown = useRef<Ask | null>(null)
  const waiting = useRef<readonly Ask[]>([])
  const lastId = useRef(0)

  /** 窓が出ていなければ、次に出してよい求めを出す。 */
  const showNext = useCallback(() => {
    // 答えた後に、待っている次の求めを続けて出す
    const show = () => {
      if (shown.current !== null) return
      const next = waiting.current.find((a) => a.kind === 'open') ?? (pendingOpen.current === null ? waiting.current[0] : undefined)
      if (next === undefined) return
      const settle = (reason: AccessReason | null) => {
        // もう出ていない窓の操作（二度押しの2回目など）は、次の求めの答えにしない
        if (shown.current !== next) return
        shown.current = null
        setPrompt(null)
        if (reason !== null) next.onChosen?.(reason)
        next.resolve(reason)
        show()
      }
      waiting.current = waiting.current.filter((a) => a !== next)
      shown.current = next
      setPrompt({ id: next.id, identity: next.identity, choose: settle, cancel: () => settle(null) })
    }
    show()
  }, [pendingOpen])

  /** 理由を求める。選ばずに閉じた・要らなくなったら null。 */
  const ask = useCallback(
    (request: Request): Promise<AccessReason | null> => {
      // 2つの読み（紙の一覧と控えなど）が同時に求めても窓は1つ。どちらも同じ答えで進む
      const same = [shown.current, ...waiting.current].find((a) => a !== null && a.kind === request.kind && a.token === request.token)
      if (same) return same.answer
      let resolve: Ask['resolve'] = () => undefined
      const answer = new Promise<AccessReason | null>((r) => {
        resolve = r
      })
      waiting.current = [...waiting.current, { ...request, id: ++lastId.current, answer, resolve }]
      showNext()
      return answer
    },
    [showNext],
  )

  /** まだ窓を出していない求めのうち、kind のものを「選ばずに閉じた」で終える（出ている窓は替えない）。 */
  const dropWaiting = useCallback((kind: Request['kind']) => {
    const dropped = waiting.current.filter((a) => a.kind === kind)
    waiting.current = waiting.current.filter((a) => a.kind !== kind)
    for (const a of dropped) a.resolve(null)
  }, [])

  /** 患者が開いた・閉じた。出ている窓も閉じ、すべての求めを「選ばずに閉じた」で終える。 */
  const endAll = useCallback(() => {
    const all = shown.current === null ? waiting.current : [shown.current, ...waiting.current]
    shown.current = null
    waiting.current = []
    setPrompt(null)
    for (const a of all) a.resolve(null)
  }, [])

  return { prompt, ask, showNext, dropWaiting, endAll }
}
