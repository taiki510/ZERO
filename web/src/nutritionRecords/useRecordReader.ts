// 医師が栄養指導の記録を1件読む（docs/specs/nutrition-records.md 15.9・15.10・15.12）。画面 NV と、診察画面の参照のタブで使う。
// - 部品は記録ごとに作り直す（key に recordId）。消えた後・後の読みに追い越された応答は捨てる。
// - 応答の patientId・recordId・versionId を照らし、違えば中身も［読んだ］も出さない（HZ-007）。
// - ［読んだ］で送るのは、いま表示している版。取消した記録の中身は、開くまで読まない・作らない（HZ-516）。
// - 結果が分からないときは「していない」と言い切らず、同じ要求（同じ版・同じ requestId）で送り直せるようにする。
import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatTime, type NoticeKind } from '../ui'
import { acknowledgeVoid, fetchNutritionVersion, fetchNutritionVersions, readRecord, type NutritionVersion, type NutritionVersions } from './api'
import { deniedText, isUnclear, isUnread } from './text'
import { readOnce, type Read } from './useReads'

export type ReaderMessage = { readonly kind: NoticeKind; readonly text: string; readonly n: number }

export type RecordReader = {
  readonly versions: Read<NutritionVersions>
  /** 表示している版の中身（取消した記録では、開くまで null）。 */
  readonly shown: { readonly versionId: string; readonly read: Read<NutritionVersion> } | null
  /** 今の版（いちばん新しい版）を表示しているか。 */
  readonly showsLatest: boolean
  readonly message: ReaderMessage | null
  readonly sending: boolean
  /** この画面で［読んだ］を記録した日時。 */
  readonly readAt: string | null
  /** ［読んだ］を出してよいか（依頼した医師・未読・今の版を全部読み込めた）。 */
  readonly canRead: boolean
  readonly canAcknowledge: boolean
  /** 押すと消えるボタン（版の切り替え・読み直し）の結果が描かれるたびに増える。札が、行き場を失ったフォーカスを見出しへ移す（UI-7-6）。 */
  readonly landing: number
  readonly show: (versionId: string) => void
  readonly hide: () => void
  readonly reload: () => void
  readonly markRead: () => void
  readonly acknowledge: () => void
}

/** いちばん新しい版。 */
export const latestVersion = (v: NutritionVersions) => [...v.versions].sort((a, b) => b.versionNumber - a.versionNumber)[0]

export function useRecordReader(patientId: string, recordId: string, accessReason: string | null, onChanged: () => void): RecordReader {
  const env = useContext(PatientsEnvContext)
  const [versions, setVersions] = useState<Read<NutritionVersions>>({ kind: 'loading' })
  const [shown, setShown] = useState<RecordReader['shown']>(null)
  const [message, setMessage] = useState<ReaderMessage | null>(null)
  const [sending, setSending] = useState(false)
  const [readAt, setReadAt] = useState<string | null>(null)
  const [landing, setLanding] = useState(0)
  const alive = useRef(true)
  const round = useRef(0)
  const inFlight = useRef(false)
  /** 送る対象（版・取消の確かめ）ごとの requestId。同じ対象の送り直しは同じもの。 */
  const ids = useRef<Record<string, string>>({})

  const say = useCallback((kind: NoticeKind, text: string) => setMessage((m) => ({ kind, text, n: (m?.n ?? 0) + 1 })), [])

  const show = useCallback(
    async (versionId: string) => {
      const mine = ++round.current
      setShown({ versionId, read: { kind: 'loading' } })
      const read = await readOnce(
        env,
        () => fetchNutritionVersion(recordId, versionId, accessReason),
        (v) => v.patientId === patientId && v.recordId === recordId && v.versionId === versionId,
      )
      if (alive.current && mine === round.current) setShown({ versionId, read })
    },
    [env, recordId, accessReason, patientId],
  )

  /** 版の並びを読み、取消していなければ今の版を出す。pressed は、失敗の知らせの［記録を読み直す］から（読めると、そのボタンが消える）。 */
  const load = useCallback(async (pressed = false): Promise<NutritionVersions | null> => {
    const mine = ++round.current
    const read = await readOnce(
      env,
      () => fetchNutritionVersions(recordId, accessReason),
      (v) => v.patientId === patientId && v.recordId === recordId,
    )
    if (!alive.current || mine !== round.current) return null
    setVersions(read)
    setShown(null)
    if (pressed) setLanding((n) => n + 1)
    if (read.kind !== 'ok') return null
    const latest = latestVersion(read.value)
    if (latest !== undefined && read.value.voiding === null) await show(latest.versionId)
    return read.value
  }, [env, recordId, accessReason, patientId, show])

  useEffect(() => {
    alive.current = true
    const current = round
    void (async () => {
      await load()
    })()
    return () => {
      alive.current = false
      current.current++
    }
  }, [load])

  const value = versions.kind === 'ok' ? versions.value : null
  const latest = value === null ? undefined : latestVersion(value)
  const showsLatest = shown !== null && latest !== undefined && shown.versionId === latest.versionId
  const canRead = value !== null && value.voiding === null && isUnread(value.readState) && showsLatest && shown.read.kind === 'ok'
  const canAcknowledge = value !== null && value.voiding !== null && value.readState === 'voided_unacknowledged'

  const send = async (key: string, work: (requestId: string) => Promise<ApiResult<{ readonly at: string }>>, done: (at: string) => void, unclearText: string) => {
    if (inFlight.current) return
    inFlight.current = true
    setSending(true)
    setMessage(null)
    const id = ids.current[key] ?? crypto.randomUUID()
    ids.current[key] = id
    try {
      const r = await work(id)
      if (!alive.current) return
      if (r.ok) {
        done(r.value.at)
        onChanged()
        return
      }
      if (isUnclear(r.problem)) return say('error', unclearText)
      const now = await load()
      if (!alive.current) return
      const latestNow = now === null ? undefined : latestVersion(now)
      if (now !== null && now.voiding !== null && value?.voiding === null) say('warning', 'この記録は取消されました。')
      else if (r.problem.type === 'version-not-latest' && latestNow !== undefined) say('warning', `この記録は、読んでいる間に訂正されました。第${latestNow.versionNumber}版を読み込みました。読んでから、もう一度［読んだ］を押してください。`)
      else say('warning', 'この記録は、表示した後に変わりました。今の状態を確かめてください。')
      onChanged()
    } catch (e) {
      if (!alive.current) return
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        return say('error', deniedText)
      }
      say('error', unclearText)
    } finally {
      inFlight.current = false
      if (alive.current) setSending(false)
    }
  }

  const markRead = () => {
    if (!canRead || shown === null) return
    const { versionId } = shown
    void send(
      `read:${versionId}`,
      (requestId) => readRecord(recordId, { requestId, patientId, versionId }),
      (at) => {
        setReadAt(at)
        setVersions((v) => (v.kind === 'ok' ? { ...v, value: { ...v.value, readState: 'read', readVersionIds: [...v.value.readVersionIds, versionId] } } : v))
        say('done', `読んだと記録しました（${formatTime(at)}）。`)
      },
      '読んだと記録できたか確かめられませんでした。もう一度押してください。',
    )
  }
  const acknowledge = () => {
    if (!canAcknowledge) return
    void send(
      'acknowledge',
      (requestId) => acknowledgeVoid(recordId, { requestId, patientId }),
      (at) => {
        setVersions((v) => (v.kind === 'ok' ? { ...v, value: { ...v.value, readState: 'voided' } } : v))
        say('done', `取消を確かめたと記録しました（${formatTime(at)}）。`)
      },
      '取消を確かめたと記録できたか確かめられませんでした。もう一度押してください。',
    )
  }

  return {
    versions,
    shown,
    showsLatest,
    message,
    sending,
    readAt,
    canRead,
    canAcknowledge,
    landing,
    show: (versionId) => {
      setMessage(null)
      setLanding((n) => n + 1)
      void show(versionId)
    },
    hide: () => {
      round.current++
      setShown(null)
    },
    reload: () => {
      setMessage(null)
      void load(true)
    },
    markRead,
    acknowledge,
  }
}
