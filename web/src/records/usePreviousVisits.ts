// 参照の面の「本日と前回」「前回まで」が使う、この受付より前の受診の読み（#1364。docs/specs/record-history.md 6.7）。
// 2つのタブは、この1つの読みの結果を使う（片方だけが新しくならない）。読むのは、画面を開いたとき・［前回まで］を開いたとき・［読み直す］・
// ［これより前の受診を出す］だけで、周期では読まない（1回ごとに閲覧の記録が残る）。
// 診察画面は患者・受付を開くたびに作り直されるので、前の患者のものは残らない。遅れて届いた応答は、読みの回と、画面が残っているかで捨てる。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState, type RefObject } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type AccessReason } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { ReasonDeclinedError, type WithReason } from '../prescriptions/slipFlow'
import { fetchPreviousVisits, type PastVisit, type PreviousVisits } from './api'
import { usePressGuard } from './pressGuard'

/** 読めたもの。visits は、はじめの読みと続きの読みを新しい順につないだもの。reason は、読めたときに付けた開く理由（引用の元を開く読みにも使う）。 */
export type PreviousLoaded = {
  readonly first: PreviousVisits
  readonly visits: readonly PastVisit[]
  readonly nextBefore: string | null
  readonly reason: AccessReason | null
}

/** 中身を出せない理由。failed：読めなかった、reason：開く理由を選んでいない、denied：権限がない、mismatch：別の患者・別の受付の行があった。 */
export type PreviousBlocked = 'failed' | 'reason' | 'denied' | 'mismatch'

export type PreviousView = {
  readonly loaded: PreviousLoaded | null
  readonly blocked: PreviousBlocked | null
  /** はじめの読み・読み直しの途中。 */
  readonly reading: boolean
  /** 読み直しに失敗し、前の内容を出している。 */
  readonly stale: boolean
  readonly more: 'idle' | 'reading' | 'failed'
  /** 続きで足した最初の受診（足すたびに新しい値。フォーカスを移す先）。 */
  readonly arrived: { readonly encounterId: string } | null
}

/** 参照の面のタブ。today：「本日と前回」（「本日 先の受付」を含む）、past：「前回まで」。 */
export type PreviousTab = 'today' | 'past'

export type PreviousReader = {
  readonly view: PreviousView
  /**
   * 先頭の［読み直す］（どの状態でも残る。知らせの中の［読み直す］を押した後のフォーカスの行き先）。
   * 2つのタブの中身は同時にあり、選んでいない方は隠れている。隠れたボタンにはフォーカスが移らないので、タブごとに持つ（PV-30）。
   */
  readonly headRefs: Readonly<Record<PreviousTab, RefObject<HTMLButtonElement | null>>>
  readonly reread: () => void
  readonly readMore: () => void
}

/** 応答の全部の行が、開いている患者と受付のものか（1つでも違えば、全部を出さない。HZ-006・HZ-007）。 */
export function belongsTo(data: PreviousVisits, patientId: string, encounterId: string): boolean {
  const visitOk = (v: PastVisit): boolean =>
    v.patientId === patientId &&
    v.records.every((r) => r.patientId === patientId && r.encounterId === v.encounterId && r.addenda.every((a) => a.patientId === patientId)) &&
    (v.prescriptions ?? []).every((p) => p.patientId === patientId && p.encounterId === v.encounterId)
  return data.patientId === patientId && data.encounterId === encounterId && data.visits.every(visitOk) && data.referencedVisits.every(visitOk)
}

const start: PreviousView = { loaded: null, blocked: null, reading: true, stale: false, more: 'idle', arrived: null }

type Args = {
  readonly encounterId: string
  readonly patientId: string
  /** 受付を読んで、開いている患者のものと確かめ終わったか。それまでは読まない（開く理由の窓を重ねて出さないためでもある）。 */
  readonly ready: boolean
  readonly withReason: WithReason
  readonly alive: RefObject<boolean>
}

export function usePreviousVisits({ encounterId, patientId, ready, withReason, alive }: Args): PreviousReader {
  const env = useContext(PatientsEnvContext)
  const [view, setView] = useState<PreviousView>(start)
  /** 読みの回。読み直しで進め、前の回の応答（続きを含む）を捨てる。 */
  const round = useRef(0)
  /** 描き直しの前に続けて押された分も止めるため、途中かどうかは ref でも持つ。 */
  const reading = useRef(false)
  const readingMore = useRef(false)
  const next = useRef<string | null>(null)

  /** 読めなかった理由。401・ふつうの 403 は枠に知らせる（UI-6-6）。 */
  const why = useCallback(
    (error: unknown): PreviousBlocked => {
      if (error instanceof ReasonDeclinedError || (error instanceof ForbiddenError && error.reasonRequired)) return 'reason'
      if (error instanceof UnauthorizedError) {
        env.onUnauthorized()
        return 'denied'
      }
      if (error instanceof ForbiddenError) {
        env.onForbidden()
        return 'denied'
      }
      return 'failed'
    },
    [env],
  )

  /** 1回の読み。読めたら中身、読めなければ理由。患者・受付の照らしもここで行う。 */
  const ask = useCallback(
    async (before: string | null): Promise<{ data: PreviousVisits; reason: AccessReason | null } | PreviousBlocked> => {
      let used: AccessReason | null = null
      try {
        const r = await withReason((reason) => {
          used = reason
          return fetchPreviousVisits(encounterId, reason, before)
        })
        if (!r.ok) return 'failed'
        return belongsTo(r.value, patientId, encounterId) ? { data: r.value, reason: used } : 'mismatch'
      } catch (error) {
        return alive.current ? why(error) : 'failed'
      }
    },
    [encounterId, patientId, withReason, why, alive],
  )

  const block = useCallback((blocked: PreviousBlocked) => {
    next.current = null
    setView({ ...start, reading: false, blocked })
  }, [])

  const reread = useCallback(() => {
    if (!alive.current || reading.current) return
    const mine = ++round.current
    reading.current = true
    readingMore.current = false
    setView((v) => ({ ...v, reading: true, more: 'idle' }))
    void ask(null).then((r) => {
      if (!alive.current || mine !== round.current) return
      reading.current = false
      if (typeof r === 'object') {
        next.current = r.data.nextBefore
        setView({ ...start, reading: false, loaded: { first: r.data, visits: r.data.visits, nextBefore: r.data.nextBefore, reason: r.reason } })
      } else if (r === 'failed') {
        // 前の内容があれば残し、「古い表示」と分かるようにする（UI-6-11）
        setView((v) => (v.loaded === null ? { ...start, reading: false, blocked: 'failed' } : { ...v, reading: false, stale: true }))
      } else block(r)
    })
  }, [ask, block, alive])

  const readMore = useCallback(() => {
    const before = next.current
    if (!alive.current || reading.current || readingMore.current || before === null) return
    const mine = round.current
    readingMore.current = true
    setView((v) => ({ ...v, more: 'reading' }))
    void ask(before).then((r) => {
      if (!alive.current || mine !== round.current) return
      readingMore.current = false
      if (typeof r === 'object') {
        next.current = r.data.nextBefore
        const added = r.data.visits
        setView((v) =>
          v.loaded === null
            ? v
            : { ...v, more: 'idle', loaded: { ...v.loaded, visits: [...v.loaded.visits, ...added], nextBefore: r.data.nextBefore }, arrived: added.length === 0 ? null : { encounterId: added[0].encounterId } },
        )
      } else if (r === 'failed') setView((v) => ({ ...v, more: 'failed' }))
      else block(r)
    })
  }, [ask, block, alive])

  // 最初の読みは1回だけ（診察画面は受付ごとに作り直される。読む口が作り直されても、読み直して閲覧の記録を増やさない）
  const started = useRef(false)
  useEffect(() => {
    if (!ready || started.current) return
    started.current = true
    reread()
  }, [ready, reread])

  const todayHead = useRef<HTMLButtonElement>(null)
  const pastHead = useRef<HTMLButtonElement>(null)
  return { view, headRefs: { today: todayHead, past: pastHead }, reread, readMore }
}

/**
 * 「本日と前回」の面の押しを受けてよいか（引数は click の detail）。読みが届いて、「本日」の組の上に注意が入る（外れる）・先の受付の中身が入ると、
 * 下の行が動く。動いた直後に、動く前の場所を押した分は受けない：予診の別の値の［O欄に引用］に当たると、違う値を記録に入れるため（6.11 の PV-29）。
 */
export function useShiftGuard(view: PreviousView): (clicks: number) => boolean {
  const press = usePressGuard()
  const first = view.loaded?.first
  // 先の受付の中身は、版と件数が変わると高さが変わる
  const early = first === undefined ? [] : first.visits.filter((v) => v.serviceDate === first.serviceDate)
  const shift = JSON.stringify([
    first?.hasLaterVisits === true,
    ...early.map((v) => [v.encounterId, v.voidedRecordCount, v.cancelledPrescriptionCount, v.recordDrafts.length, v.prescriptionDrafts?.length, ...v.records.map((r) => r.versionId), ...(v.prescriptions ?? []).map((p) => p.versionId)]),
  ])
  // 読む前と、注意も先の受付もない応答では、同じ値になる（行は動かない）
  const seen = useRef(shift)
  useLayoutEffect(() => {
    if (seen.current === shift) return
    seen.current = shift
    press.arm()
  }, [shift, press])
  return press.takes
}
