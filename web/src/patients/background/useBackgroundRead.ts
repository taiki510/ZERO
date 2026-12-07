// 開いている患者のアレルギー・既往歴・他院の処方薬を読み、開いたままの画面で読み直す（docs/specs/patient-background.md 8節、HZ-408）。
// 契機：R1 患者を開いた（開いた回が変わった）／R2 画面の切り替え／R3 自分の書き込みの応答の後／R4 見えている間の60秒ごと／
// R5 タブが見えるようになった・窓が前面に戻った（前の読みから15秒以上）。R4・R5 は refresh の口に、人の口の応答の openToken を付ける。
// 応答は、頼んだときの「開いた回」（token）がいまと同じときだけ当てる。開いた回が同じで patientId が違えば「読み込めなかった」にする（HZ-006・007）。
// 読む要求は20秒で取り消し、失敗と同じに扱う。最後に読めてから3分を超えたら、前の内容を出さずに「読み直せていません」にして読み直す。
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../../auth/session'
import type { PatientId } from '../api'
import { readBackground, type ReadKind } from './api'

/** 読む要求の時間切れ（8.1節。仮の値）。 */
export const readTimeoutMs = 20_000
/** 自動の読み直しの間隔（R4。8.2節。仮の値）。 */
export const refreshIntervalMs = 60_000
/** タブが見えるようになったときに読み直すまでの最短の間（R5）。 */
export const resumeMinimumMs = 15_000
/** 最後に読めてから、前の内容を出さなくなるまでの長さ（8.1節）。 */
export const staleAfterMs = 180_000
/** 3分を超えたかを確かめる間隔（要求は送らない。タイマーが間引かれても、見えるようになったとき・前面に戻ったときにも確かめる）。 */
const staleCheckMs = 10_000

export type OpenRound = { readonly patientId: PatientId; readonly accessReason: string | null; readonly token: number }

export type ReadView<T> =
  | { readonly phase: 'off' }
  | { readonly phase: 'loading' }
  | { readonly phase: 'ok'; readonly data: T; readonly readAt: number }
  | { readonly phase: 'failed'; readonly lastReadAt: number | null }
  | { readonly phase: 'stale'; readonly lastReadAt: number }

type Inner<T> = { readonly token: number; readonly view: ReadView<T> }

export type Trigger = 'R1' | 'R2' | 'R3' | 'R4' | 'R5' | 'retry'

export type BackgroundReader<T> = {
  readonly view: ReadView<T>
  /** 読み直しで前と変わったことの知らせの時刻（HH:MM）。R3 では出さない。 */
  readonly changedAt: string | null
  readonly dismissChanged: () => void
  readonly reread: (trigger: Trigger) => void
}

/** 端末の時計の時刻を HH:MM（日本時間）にする。 */
export function hhmm(at: number): string {
  return new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', hour: '2-digit', minute: '2-digit', hour12: false }).format(new Date(at))
}

export function useBackgroundRead<T extends { readonly patientId: PatientId; readonly openToken: string | null }>(
  open: OpenRound | null,
  kind: ReadKind,
  enabled: boolean,
  parse: (value: unknown) => T,
  signature: (data: T) => string,
  onUnauthorized: () => void,
  history = false,
): BackgroundReader<T> {
  const token = open?.token ?? 0
  const [inner, setInner] = useState<Inner<T>>({ token: -1, view: { phase: 'off' } })
  const [changed, setChanged] = useState<{ token: number; at: string } | null>(null)
  const openRef = useRef(open)
  const roundRef = useRef(token)
  const inFlight = useRef<{ token: number; controller: AbortController; trigger: Trigger } | null>(null)
  const lastReadAt = useRef<number | null>(null)
  const openToken = useRef<string | null>(null)
  /** この開いた回で、refresh-not-opened の後に人の口へ切り替えたか（開いた回ごとに1回だけ。人の口を繰り返し呼ばない）。 */
  const fellBack = useRef(false)
  const lastSig = useRef<string | null>(null)
  const parseRef = useRef(parse)
  const sigRef = useRef(signature)
  const unauthorizedRef = useRef(onUnauthorized)
  const readRef = useRef<(trigger: Trigger) => void>(() => undefined)
  useLayoutEffect(() => {
    openRef.current = open
    parseRef.current = parse
    sigRef.current = signature
    unauthorizedRef.current = onUnauthorized
  })

  const read = useCallback(
    (trigger: Trigger) => {
      const current = openRef.current
      if (current === null || !enabled) return
      const mine = current.token
      const automatic = trigger === 'R4' || trigger === 'R5'
      // 同じ口の要求を重ねない。自動の読み直しは、前の要求が終わる・時間切れになるまで送らない。人の口の読みは前の要求を取り消して送る。
      // 開いた回の最初の読み（R1）がまだ返っていない間の画面の切り替え（R2）は送らない。患者を開くと同時に画面も変わるので、
      // R2 が R1 を取り消して同じ口を2回読むことになり、開いた直後の読みが不要に重なる（R1 は切り替えの直前に送ったもので十分新しい）。
      // 自動の読み直しは、人の口の応答の印（openToken）があるときだけ送る。印がない（最初の読みが失敗した、印を拒まれた）ときは送らず、
      // ［読み直す］・画面の切り替え・自分の書き込みの後の人の口の読みを待つ（自動で人の口を繰り返し呼ばない。無操作の時刻を進めない）。
      if (automatic && openToken.current === null) return
      if (inFlight.current !== null && inFlight.current.token === mine) {
        if (automatic) return
        if (trigger === 'R2' && inFlight.current.trigger === 'R1') return
        inFlight.current.controller.abort()
      }
      const controller = new AbortController()
      inFlight.current = { token: mine, controller, trigger }
      if (trigger === 'R1') {
        // 開いた回の最初の読み：前の内容・知らせを捨てて「読み込んでいます」にする。
        lastReadAt.current = null
        openToken.current = null
        fellBack.current = false
        lastSig.current = null
        setChanged(null)
        setInner({ token: mine, view: { phase: 'loading' } })
      }
      const timer = window.setTimeout(() => controller.abort(), readTimeoutMs)
      const refreshToken = automatic ? openToken.current : undefined
      void readBackground(kind, current.patientId, current.accessReason, { refreshToken, history: history && !automatic, signal: controller.signal }, (v) => parseRef.current(v))
        .then((result) => {
          // 開いた回が変わった後に届いた応答は捨てる（成功も失敗も。HZ-007）。
          if (roundRef.current !== mine || inFlight.current?.controller !== controller) return
          inFlight.current = null
          if (result.ok && result.value.patientId !== current.patientId) {
            // 開いた回は同じなのに別の患者の応答：表示に使わず「読み込めなかった」にする（HZ-006）。
            setInner({ token: mine, view: { phase: 'failed', lastReadAt: lastReadAt.current } })
            return
          }
          if (!result.ok) {
            if (result.refreshForbidden) {
              // 印が使えない：人の口で読み直し、新しい印を受け取る（8.1節）。人の口への切り替えは開いた回ごとに1回だけ。
              openToken.current = null
              if (!fellBack.current) {
                fellBack.current = true
                readRef.current('R2')
                return
              }
            }
            setInner({ token: mine, view: { phase: 'failed', lastReadAt: lastReadAt.current } })
            return
          }
          const at = Date.now()
          const sig = sigRef.current(result.value)
          if (lastSig.current !== null && lastSig.current !== sig && (trigger === 'R2' || trigger === 'R4' || trigger === 'R5')) {
            setChanged({ token: mine, at: hhmm(at) })
          }
          lastSig.current = sig
          lastReadAt.current = at
          if (!automatic && result.value.openToken !== null) openToken.current = result.value.openToken
          setInner({ token: mine, view: { phase: 'ok', data: result.value, readAt: at } })
        })
        .catch((e: unknown) => {
          if (roundRef.current !== mine || inFlight.current?.controller !== controller) return
          inFlight.current = null
          if (e instanceof UnauthorizedError) {
            unauthorizedRef.current()
            return
          }
          setInner({ token: mine, view: { phase: 'failed', lastReadAt: lastReadAt.current } })
        })
        .finally(() => window.clearTimeout(timer))
    },
    [enabled, kind, history],
  )

  useLayoutEffect(() => {
    readRef.current = read
  }, [read])

  // R1：開いた回が変わったら、前の内容を捨てて読む（描画のときは、開いた回が違う内容を「読み込んでいます」として扱う）。
  useEffect(() => {
    roundRef.current = token
    inFlight.current?.controller.abort()
    inFlight.current = null
    if (openRef.current === null || !enabled) return
    read('R1')
    return () => {
      inFlight.current?.controller.abort()
      inFlight.current = null
    }
    // open の中身は token で決まる（同じ回の中で患者は変わらない）。
  }, [token, enabled, read])

  // 3分を超えたかの確かめと R4・R5。
  useEffect(() => {
    if (openRef.current === null || !enabled) return
    const mine = token
    const checkStale = () => {
      const last = lastReadAt.current
      if (last === null || Date.now() - last <= staleAfterMs) return false
      setInner((s) => (s.token === mine && s.view.phase === 'ok' ? { token: mine, view: { phase: 'stale', lastReadAt: last } } : s))
      // すぐ読み直す。refresh の口で送る（無操作の時刻を進めない）。送っている要求があれば取り消さずに、その応答か20秒の時間切れを待つ
      // （応答の遅いサーバーで、取り消しと送り直しを繰り返さない）。印がなければ送らず、［読み直す］を待つ。
      read('R4')
      return true
    }
    const visible = () => document.visibilityState !== 'hidden'
    const tick = window.setInterval(() => {
      if (visible() && !checkStale()) read('R4')
    }, refreshIntervalMs)
    const staleTick = window.setInterval(() => {
      if (visible()) checkStale()
    }, staleCheckMs)
    const onResume = () => {
      if (!visible()) return
      if (checkStale()) return
      const last = lastReadAt.current
      if (last !== null && Date.now() - last >= resumeMinimumMs) read('R5')
    }
    document.addEventListener('visibilitychange', onResume)
    window.addEventListener('focus', onResume)
    return () => {
      window.clearInterval(tick)
      window.clearInterval(staleTick)
      document.removeEventListener('visibilitychange', onResume)
      window.removeEventListener('focus', onResume)
    }
  }, [token, enabled, read])

  // 描画のときにも開いた回で照らす（効果が走る前の1回の描画で、前の患者の内容を出さない）。
  const view: ReadView<T> = open === null || !enabled ? { phase: 'off' } : inner.token === token ? inner.view : { phase: 'loading' }
  return {
    view,
    changedAt: changed !== null && changed.token === token ? changed.at : null,
    dismissChanged: useCallback(() => setChanged(null), []),
    reread: read,
  }
}
