// 開いている患者の、今日の受付と予約の読み（docs/specs/patient-today-encounters.md 7.1・7.2・9.3・9.5）。画面Cが使う。
// 画面Cは開いた回ごとに作り直される（枠の key）ので、患者は読みの間に変わらない。離れた回・読み直す前の回の応答は、回の番号で捨てる。
// 受付の読みは「読み込み中・読めた・読めなかった」の3つ。読めなかったのに「受付はありません」と読める状態を作らない（UI-6-10）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { fetchPatientAppointments } from '../appointments/api'
import type { PatientAppointmentsState } from '../appointments/PatientAppointments'
import { UnauthorizedError } from '../auth/session'
import { fetchTodayEncounters, type TodayEncounter } from '../reception/api'
import { ForbiddenError, type AccessReason } from './api'
import { PatientsEnvContext } from './env'
import type { PatientId } from './patientId'

export type TodayEncountersState = { readonly kind: 'loading' } | { readonly kind: 'failed' } | { readonly kind: 'ok'; readonly serviceDate: string; readonly items: readonly TodayEncounter[] }

/** この長さまでに届かなければ「読めなかった」とする（受付を止めないため。7.3）。同じ回の応答が後から届けば、その中身に替える（7.1 の6）。 */
const TIMEOUT_MS = 10_000

const loading = { kind: 'loading' } as const
const failed = { kind: 'failed' } as const

type EncountersOptions = {
  patientId: PatientId
  /** 受付を見る権限があるか。なければ要求を送らない（7.2）。 */
  enabled: boolean
  /** 患者を開いたときに選んだ理由。 */
  accessReason: AccessReason | null
  /** 開く理由の窓を出す。選ばなければ null。 */
  askReason?: () => Promise<AccessReason | null>
}

function useTodayEncounters({ patientId, enabled, accessReason, askReason }: EncountersOptions) {
  const env = useContext(PatientsEnvContext)
  const [state, setState] = useState<TodayEncountersState>(loading)
  /** 最後に始めた読みの番号。これと違う回の応答は捨てる。 */
  const round = useRef(0)
  const alive = useRef(false)
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined)
  /** 受付の送信中・結果が分からない間（9.5）は、理由の窓を出さずに待たせる。 */
  const held = useRef(false)
  const waiting = useRef<(() => void) | null>(null)
  const latest = useRef({ accessReason, askReason, env })
  useLayoutEffect(() => {
    latest.current = { accessReason, askReason, env }
  })
  // 画面が消えたときは、段の後片付け（hold を戻す）より先に印を下ろす。消えた画面から理由の窓を出さない。
  useLayoutEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
      waiting.current = null
    }
  }, [])

  const read = useCallback(() => {
    if (!enabled) return
    const mine = ++round.current
    const current = () => alive.current && round.current === mine
    waiting.current = null

    const ask = async () => {
      const reason = (await latest.current.askReason?.()) ?? null
      if (!current()) return
      if (reason === null) setState(failed)
      else await attempt(reason, true)
    }
    const attempt = async (reason: AccessReason | null, asked: boolean) => {
      setState(loading)
      clearTimeout(timer.current)
      timer.current = setTimeout(() => {
        if (current()) setState(failed)
      }, TIMEOUT_MS)
      let next: TodayEncountersState = failed
      try {
        const r = await fetchTodayEncounters(patientId, reason)
        // 応答の患者が、開いている患者と違えば、行を1件も出さない（7.1 の2）
        if (r.ok && r.value.patientId === patientId) next = { kind: 'ok', serviceDate: r.value.serviceDate, items: r.value.items }
      } catch (e) {
        if (!alive.current) return
        // 401 と、開く理由でない 403 は、知らせを待たせている間でもすぐ扱う（ロック・権限の変更の後に、患者の情報を残さない。7.1）
        if (e instanceof UnauthorizedError) latest.current.env.onUnauthorized()
        else if (e instanceof ForbiddenError && !e.reasonRequired) latest.current.env.onForbidden()
        else if (e instanceof ForbiddenError && !asked && current()) {
          clearTimeout(timer.current)
          if (held.current) waiting.current = () => void ask()
          else void ask()
          return
        }
      }
      if (!current()) return
      clearTimeout(timer.current)
      setState(next)
    }
    void attempt(latest.current.accessReason, false)
  }, [patientId, enabled])

  /** 受付の送信中・結果が分からない間は true。戻したときに、待たせていた理由の窓を出す。 */
  const hold = useCallback((on: boolean) => {
    held.current = on
    if (on || waiting.current === null) return
    const run = waiting.current
    waiting.current = null
    run()
  }, [])

  useEffect(() => {
    read()
    return () => clearTimeout(timer.current)
  }, [read])

  return { state, read, hold }
}

/** この患者の予約（画面AP2）。前の患者・前の回の応答は捨てる（appointments.md 13.2）。 */
function usePatientAppointments(patientId: PatientId, enabled: boolean) {
  const [state, setState] = useState<PatientAppointmentsState>(loading)
  const [request, setRequest] = useState(0)
  /** 「本日」の札が頼んだ読み直しの途中（札では、前の行を今の状態として出さない）。予約の札は、前の行のまま待つ。 */
  const [rereading, setRereading] = useState(false)
  useEffect(() => {
    if (!enabled) return
    let live = true
    const settle = (next: PatientAppointmentsState) => {
      if (!live) return
      setState(next)
      setRereading(false)
    }
    fetchPatientAppointments(patientId).then(
      (r) => settle(r.ok ? { kind: 'ok', serverToday: r.value.serverToday, items: r.value.items } : failed),
      () => settle(failed),
    )
    return () => {
      live = false
    }
  }, [patientId, enabled, request])
  const read = useCallback(() => setRequest((n) => n + 1), [])
  const readForToday = useCallback(() => {
    setRereading(true)
    setRequest((n) => n + 1)
  }, [])
  return { state, today: rereading ? loading : state, read, readForToday }
}

export type PatientToday = {
  /** 今日の受付。受付を見る権限がなければ null（受付の有無に触れない。7.2）。 */
  readonly encounters: TodayEncountersState | null
  /** 「本日」の札と受付の段で使う予約（受付との日付の食い違いを当てた後）。 */
  readonly appointments: PatientAppointmentsState
  /** 受付の段を開いた・同じ診療科の 409 を受けた：受付だけを読み直す。 */
  readonly rereadEncounters: () => void
  /** 受け付けた：両方を読み直す。 */
  readonly rereadBoth: () => void
  /** ［読み直す］：読めなかった方だけを読む。 */
  readonly rereadFailed: () => void
  /** 受付の送信中・結果が分からない間か（9.5）。 */
  readonly hold: (on: boolean) => void
}

type Options = EncountersOptions & { canViewAppointments: boolean }

/**
 * 「本日」の札が使う、受付と予約の読み。受付の診療日と予約のサーバーの今日が違えば（日付が変わる時刻に読んだ）、両方を1回だけ読み直し、
 * まだ違えば両方を「読めなかった」にする（7.1 の5）。読み直しを決めるまでの間も、食い違った行を出さない。
 */
export function usePatientToday({ canViewAppointments, ...options }: Options): { today: PatientToday; appointments: PatientAppointmentsState; rereadAppointments: () => void } {
  const { state, read, hold } = useTodayEncounters(options)
  const booked = usePatientAppointments(options.patientId, canViewAppointments)
  const { today: bookedToday, readForToday } = booked
  const differs = options.enabled && state.kind === 'ok' && bookedToday.kind === 'ok' && state.serviceDate !== bookedToday.serverToday
  /** 食い違いの読み直しを、もうしたか（職員の操作で読み直すたびに戻す）。 */
  const reconciled = useRef(false)
  const [unsettled, setUnsettled] = useState(false)
  useEffect(() => {
    if (!differs) return
    if (reconciled.current) {
      setUnsettled(true)
      return
    }
    reconciled.current = true
    read()
    readForToday()
  }, [differs, read, readForToday])

  const begin = useCallback(() => {
    reconciled.current = false
    setUnsettled(false)
  }, [])
  const rereadEncounters = useCallback(() => {
    begin()
    read()
  }, [begin, read])
  const rereadBoth = useCallback(() => {
    rereadEncounters()
    readForToday()
  }, [rereadEncounters, readForToday])

  const adjusted = differs ? (unsettled ? failed : loading) : null
  const encounters = options.enabled ? (adjusted ?? state) : null
  const appointments = adjusted ?? bookedToday
  const rereadFailed = () => {
    if (encounters?.kind === 'failed') rereadEncounters()
    if (appointments.kind === 'failed') {
      begin()
      readForToday()
    }
  }
  return { today: { encounters, appointments, rereadEncounters, rereadBoth, rereadFailed, hold }, appointments: booked.state, rereadAppointments: booked.read }
}
