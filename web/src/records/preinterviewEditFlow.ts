// 予診の訂正・取消の窓に共通の、送信と断りの扱い（docs/specs/preinterview.md 15.6。#531）。
// 守ること：1回の［訂正を記録する］［取消にする］で1回だけ送る／結果が分からないときは、同じ本文・同じ requestId でだけ送り直す／
// 送り直しの後は「記録していない」と言い切らない／409 の後に替わった版へは、続けて押した2回目では送らない／窓が消えた後に届いた応答では、何もしない（15.7 の5。HZ-104・HZ-131）。
import { useContext, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult, type Problem } from '../patients/api'
import { PatientsEnvContext, useFailureText } from '../patients/env'
import { ReasonDeclinedError, useAlive, type WithReason } from '../prescriptions/slipFlow'
import type { NoticeKind } from '../ui'
import { fetchPreinterviewVersions, type PreinterviewRow } from './preinterview'
import type { EditTarget, Outcome } from './preinterviewEdit'
import { useEntryListName } from './preinterviewEntry'

export type EditMessage = { readonly kind: NoticeKind; readonly text: string }

/**
 * 窓の段。edit：入れられる。sending：送っている（1回目）。unknown：結果が分からない。resending：送り直している。
 * rereading：今の版を読み直している。unread：今の版を読めなかった。ended：もう送れない（［閉じる］だけ）。
 */
export type Phase = 'edit' | 'sending' | 'unknown' | 'resending' | 'rereading' | 'unread' | 'ended'

/**
 * 窓の中身を今の版に替えてから（その後に受けなかった押しがあれば、最後のその押しから）、マウス・指の押しを受けるまでの長さ（ミリ秒）。替わった中身を読む前に届いた押し（2度押しの2回目）を受けない。
 * click の detail だけで見分けないのは、間が OS の2度押しの長さ（およそ500ミリ秒）を超えた2回目が、1回目の押しとして届くため。
 */
const replacedGuardMs = 1000

const words = {
  correct: {
    unknown: '訂正を記録できたか、確かめられませんでした。［もう一度送って確かめる］を押してください。二重には記録しません。',
    denied: 'この予診を訂正する権限がありません。',
    /** 送り直しの前の要求が届いていたかを、閉じた後に確かめる所。 */
    check: '前の訂正が記録されたかは、予診の版と内容で確かめてください。',
  },
  void: {
    unknown: '取消にできたか、確かめられませんでした。［もう一度送って確かめる］を押してください。二重には記録しません。',
    denied: 'この予診を取消にする権限がありません。',
    check: '前の取消が記録されたかは、この予診に「取消」の印が付いているかで確かめてください。',
  },
} as const

type Options<B, T> = {
  readonly what: 'correct' | 'void'
  readonly target: EditTarget
  readonly withReason: WithReason
  readonly send: (body: B) => Promise<ApiResult<T>>
  readonly onOk: (value: T) => void
  /** 409 version-not-latest の後に読んだ今の版。again は、結果が分からない後の送り直しだったか。返した文を知らせに出す。ended：もう送らない形（end）にした。unread：要るものを読めなかった。 */
  readonly onLatest: (row: PreinterviewRow, again: boolean) => Promise<EditMessage | 'ended' | 'unread'> | EditMessage
  /** 欄の誤り（400・422）。受け取ったら、出す知らせ（欄のそばに出したなら null）を返す。知らない断りは undefined（結果が分からないとして扱う）。 */
  readonly onRefused: (problem: Problem) => EditMessage | null | undefined
  readonly onClose: (outcome: Outcome) => void
}

export function useEditFlow<B, T>({ what, target, withReason, send, onOk, onLatest, onRefused, onClose }: Options<B, T>) {
  const env = useContext(PatientsEnvContext)
  const failure = useFailureText()
  const listName = useEntryListName()
  const alive = useAlive()
  const [phase, setPhase] = useState<Phase>('edit')
  const [message, setMessage] = useState<EditMessage | null>(null)
  /** 送っている最中か（2度押しの2回目は、描き直しの前に届くので、状態でなくここで止める）。 */
  const busy = useRef(false)
  /** 結果が分からない要求の本文（送り直しでは、これをそのまま送る）。 */
  const sent = useRef<B | null>(null)
  const ending = useRef<Outcome>({ kind: 'close' })
  const conflictAgain = useRef(false)
  /** 409 で、窓を開いたときより新しい版があると分かったか（分かった後は、記録せずに閉じても並びを読み直す）。 */
  const outdated = useRef(false)
  /** 続けての押しを数え始める時：窓の中身を今の版に替えた時か、その後で受けなかった最後の押しの時（替えていなければ null）。 */
  const replacedAt = useRef<number | null>(null)

  const end = (m: EditMessage, outcome: Outcome) => {
    ending.current = outcome
    setMessage(m)
    setPhase('ended')
  }
  const unknown = () => {
    setMessage({ kind: 'warning', text: words[what].unknown })
    setPhase('unknown')
  }

  /** 今の版を読み直して、窓の中身を替える。読む間も窓は閉じられる（閉じた後に届いた応答は捨てる）。 */
  const readLatest = async (again: boolean): Promise<void> => {
    conflictAgain.current = again
    outdated.current = true
    setMessage(null)
    setPhase('rereading')
    const failed = (text: string) => {
      setMessage(text === '' ? null : { kind: 'error', text })
      setPhase('unread')
    }
    const { row, patientId, encounterId } = target
    try {
      const r = await withReason((reason) => fetchPreinterviewVersions(row.preinterviewId, encounterId, patientId, reason))
      if (!alive.current) return
      const versions = r.ok && r.value.patientId === patientId && r.value.preinterviewId === row.preinterviewId ? r.value.versions : []
      const latest = versions.reduce<PreinterviewRow | null>((a, b) => (a === null || b.versionNumber > a.versionNumber ? b : a), null)
      if (latest === null) return failed('予診を読み込めませんでした。')
      if (latest.voiding !== null) return end({ kind: 'warning', text: 'この予診は、すでに取消されています。' }, { kind: 'already-voided' })
      const m = await onLatest(latest, again)
      if (!alive.current || m === 'ended') return
      if (m === 'unread') return failed('予診を読み込めませんでした。')
      replacedAt.current = performance.now()
      setMessage(m)
      setPhase('edit')
    } catch (error) {
      if (!alive.current) return
      failed(error instanceof ReasonDeclinedError ? '予診を読み込めませんでした。この患者を開く理由を選ぶと読めます。' : failure(error, '予診を読み込めませんでした'))
    }
  }

  const refused = (problem: Problem, again: boolean) => {
    // 同じ requestId が記録されていれば 200 になる。409・422・符号つきの 400 が返ったら、前の要求は記録されていない（判定の順。6.3・6.4）
    switch (problem.type) {
      case 'version-not-latest':
        void readLatest(again)
        return
      case 'preinterview-voided':
        end({ kind: 'warning', text: 'この予診は、すでに取消されています。' }, { kind: 'already-voided' })
        return
      case 'preinterview-context-mismatch':
        // 患者・受付の照合は requestId の判定より前なので、送り直しでは、前の要求が記録されたかは分からない
        end({ kind: 'error', text: `この画面は、開いている患者・受付と合いません。${again ? words[what].check : '記録していません。'}${listName}から開き直してください。` }, again ? { kind: 'unresolved', what } : { kind: 'close' })
        return
      case 'request-id-reused':
        onClose({ kind: 'unresolved', what })
        return
      case 'not-preinterview-author':
        end({ kind: 'error', text: '訂正・取消は、記録した職員だけができます。' }, again ? { kind: 'unresolved', what } : { kind: 'close' })
        return
    }
    const m = onRefused(problem)
    if (m === undefined) {
      unknown()
      return
    }
    setMessage(m)
    setPhase('edit')
  }

  const run = async (body: B, again: boolean): Promise<void> => {
    if (busy.current) return
    busy.current = true
    sent.current = body
    setPhase(again ? 'resending' : 'sending')
    if (!again) setMessage(null)
    try {
      const r = await send(body)
      if (!alive.current) return
      if (r.ok) onOk(r.value)
      else refused(r.problem, again)
    } catch (error) {
      if (!alive.current) return
      if (error instanceof ForbiddenError) {
        env.onForbidden() // まずセッションを問い直す（ロックなら、画面ごとロックに替わる。UI-6-6）
        end({ kind: 'error', text: `${words[what].denied}${again ? words[what].check : ''}` }, again ? { kind: 'unresolved', what } : { kind: 'close' })
        return
      }
      if (error instanceof UnauthorizedError) env.onUnauthorized()
      unknown()
    } finally {
      busy.current = false
    }
  }

  /**
   * ［訂正を記録する］［取消にする］の押しを受けてよいか。同じ場所の同じボタンが、409 の後にまた押せるようになるので、
   * 替わった中身を見る前の続けての押しでは送らない（UI-5-2・UI-5-6、15.6）。受けなかったときは、窓・入力・知らせをそのまま残す。
   * 受けなかった押しからも数え直す：連打の間隔が短ければ、何回目でも送らない（替わった時から数えるだけだと、約600ミリ秒おきの3回目が通る）。
   * clicks は click の detail。キーボードは0で、409 の後はフォーカスが窓へ移っているので、Enter の続けての押しは届かない。
   */
  const takesPress = (clicks: number): boolean => {
    if (clicks === 0 || replacedAt.current === null) return true
    const now = performance.now()
    if (clicks === 1 && now - replacedAt.current >= replacedGuardMs) return true
    replacedAt.current = now
    return false
  }
  /** 何も記録せずに閉じる。 */
  const leave = () => onClose({ kind: outdated.current ? 'outdated' : 'close' })

  return {
    phase,
    message,
    submit: (body: B, clicks: number) => {
      if (takesPress(clicks)) void run(body, false)
    },
    /** 同じ本文・同じ requestId で送り直す。 */
    resend: () => {
      if (sent.current !== null) void run(sent.current, true)
    },
    reread: () => void readLatest(conflictAgain.current),
    end,
    leave,
    /** 送っている間は閉じられない。結果が分からないまま閉じたら、並びで確かめてもらう。 */
    close: () => {
      if (busy.current) return
      if (phase === 'unknown') onClose({ kind: 'unresolved', what })
      else if (phase === 'ended' && ending.current.kind !== 'close') onClose(ending.current)
      else leave()
    },
  }
}

/** 操作の列が使う分。 */
export type EditFlow = Pick<ReturnType<typeof useEditFlow<unknown, unknown>>, 'phase' | 'resend' | 'reread' | 'close'>
