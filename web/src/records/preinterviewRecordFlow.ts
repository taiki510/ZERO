// 新しい予診の記録（画面P の帯）の、送信と断りの扱い（docs/specs/preinterview.md 15.6・15.14。#1362。HZ-104・HZ-110・HZ-131）。
// 守ること：1回の押しで1回だけ送る／結果が分からないときは、最初に送った本文・requestId をそのまま送り直すだけにする（直して送ると、同じ測定が2件になる）／
// 送り直しの断りのうち、サーバーの requestId の判定（6.2 の2）より前に返りうるものでは「記録できませんでした」と言い切らない／
// 並びに同じ値の予診が見えても、画面が「記録できた」と決めない／画面が消えた後に届いた応答では、何もしない。
import { useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type Problem } from '../patients/api'
import { useFailureText } from '../patients/env'
import { useAlive } from '../prescriptions/slipFlow'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { formatDateTime, type NoticeKind } from '../ui'
import { outOfRangeItems, recordPreinterview, type OutOfRangeAnswer, type PreinterviewRow, type Recorded, type RecordPreinterviewBody } from './preinterview'
import { useEntryListName, useHeightWeightOnly } from './preinterviewEntry'
import { usePressGuard } from './pressGuard'

/** edit：入れられる。sending：送っている（1回目）。unknown：結果が分からない。resending：送り直している（並びの読み直しを含む）。 */
export type RecordPhase = 'edit' | 'sending' | 'unknown' | 'resending'

/** 直す欄。first は最初の測定の欄（なければ聞き取り）。 */
export type FieldKey = `item:${string}` | 'measuredAt' | 'interview' | 'first'

export type RecordMessage = {
  /** 出した回（同じ文でも、フォーカスを移し直す）。 */
  readonly n: number
  readonly kind: NoticeKind
  readonly text: string
  /** フォーカスの行き先の欄。null は知らせ。 */
  readonly field: FieldKey | null
  /** 欄の入力についての答えか（欄を直したら消す）。 */
  readonly aboutInput: boolean
  /** 並びを読み直せなかった（［もう一度読み込む］を足す）。 */
  readonly unread: boolean
  /** 記録できたことの知らせか（続けて入れた値まで記録できたと読ませないよう、入力があれば面が文を足す。UI-4-7・HZ-110）。 */
  readonly aboutSaved: boolean
}

/** 送ったもの。values は、送ったときの測定の欄の文字（422 の答えを、どの入力への答えかと一緒に持つ）。 */
export type SentPreinterview = { readonly body: RecordPreinterviewBody; readonly values: Readonly<Record<string, string>> }

const unknownText = '予診を記録できたか、確かめられませんでした。［もう一度送って確かめる］を押してください。同じ内容を送るので、二重には記録しません。'

type Options = {
  readonly encounterId: string
  /** 並びを読み直す。読めなければ null。asking は、開く理由が要るときに選ばせるか（職員が押した読み直しだけ）。 */
  readonly reread: (asking: boolean) => Promise<readonly PreinterviewRow[] | null>
  /** 記録できた（欄を空にする）。 */
  readonly onSaved: () => void
  /** 範囲の外（422）の答え。 */
  readonly onOutOfRange: (answers: OutOfRangeAnswer[]) => void
}

export function useRecordFlow({ encounterId, reread, onSaved, onOutOfRange }: Options) {
  const failure = useFailureText()
  const statusLabels = useStatusLabels()
  const listName = useEntryListName()
  const limited = useHeightWeightOnly()
  const alive = useAlive()
  const presses = usePressGuard()
  const [phase, setPhase] = useState<RecordPhase>('edit')
  const [message, setMessage] = useState<RecordMessage | null>(null)
  /** 誤りを示した欄（aria-invalid）。その欄を直すか、次に送るまで。 */
  const [invalid, setInvalid] = useState<FieldKey | null>(null)
  /** 知らせの回。後の操作が始まったら、前の操作の読み直しの結果を当てない。 */
  const shownAt = useRef(0)
  /** 送っている最中か（2度押しの2回目は、描き直しの前に届くので、状態でなくここで止める）。 */
  const busy = useRef(false)
  /** 結果が分からない要求（送り直しでは、これをそのまま送る）。 */
  const sent = useRef<SentPreinterview | null>(null)
  /** 記録できた予診（［もう一度読み込む］の後に、今の状態と照らす）。 */
  const saved = useRef<Recorded | null>(null)

  const show = (m: Partial<RecordMessage> & Pick<RecordMessage, 'kind' | 'text'>) => {
    setMessage({ field: null, aboutInput: m.field !== undefined && m.field !== null, unread: false, aboutSaved: false, ...m, n: ++shownAt.current })
    setInvalid(m.kind === 'error' && m.field !== undefined && m.field !== 'first' ? m.field : null)
  }
  /** 出ている知らせを、読み直した結果に合わせる（新しい知らせにせず、フォーカスも動かさない）。 */
  const amend = (at: number, change: Partial<Pick<RecordMessage, 'kind' | 'text' | 'unread'>>) => {
    if (alive.current && at === shownAt.current) setMessage((m) => (m === null ? null : { ...m, ...change }))
  }

  /** 記録できた後の知らせ。送り直しの 200 は1回目と同じ答えを返すだけなので、並びにある今の状態と照らす。 */
  const savedNotice = (done: Recorded, rows: readonly PreinterviewRow[] | null): Pick<RecordMessage, 'kind' | 'text' | 'unread'> => {
    const row = rows?.find((r) => r.preinterviewId === done.preinterviewId)
    if (row !== undefined && row.voiding !== null) return { kind: 'warning', text: '予診は記録されていますが、取消されています。', unread: false }
    if (row !== undefined && row.versionNumber > 1) return { kind: 'warning', text: `予診は記録されています。今は第${row.versionNumber}版です。`, unread: false }
    return { kind: 'done', text: `予診を記録しました。受付の状態：${statusLabels[done.encounterStatus]}`, unread: row === undefined }
  }

  const unknown = () => {
    setPhase('unknown')
    show({ kind: 'warning', text: unknownText })
    void reread(false)
  }
  /** 送り直しの断りで、1回目が記録されたかが分からない：新しく読んだ並びで確かめてもらう（前に読んだ並びには、遅れて記録された1回目が出ていない）。 */
  const askToCheckList = async (measuredAt: string) => {
    const rows = await reread(false)
    if (!alive.current) return
    setPhase('unknown')
    show({ kind: 'warning', text: `前に送った予診が記録されたかは、確かめられませんでした。上の並びに、測った日時が ${formatDateTime(measuredAt)} の予診があるかを確かめてください。`, unread: rows === null })
  }

  const succeeded = async (done: Recorded, again: boolean) => {
    saved.current = done
    // 送り直しでは、取消・訂正されていないかを確かめてから知らせる。それまで欄は読むだけのまま
    const rows = again ? await reread(false) : null
    if (!alive.current) return
    sent.current = null
    setPhase('edit')
    onSaved()
    if (again) {
      show({ ...savedNotice(done, rows), aboutSaved: true })
      return
    }
    show({ ...savedNotice(done, null), unread: false, aboutSaved: true })
    const at = shownAt.current
    void reread(false).then((r) => {
      if (r === null) amend(at, { unread: true })
    })
  }

  /** 断りの文と、直す欄。知らない符号・符号のない断りは undefined（記録されていることがあるので、できなかったと言い切らない）。 */
  const refusal = (problem: Problem): Pick<RecordMessage, 'text' | 'field'> & { readonly aboutInput?: boolean } | undefined => {
    const at = (text: string, field: FieldKey | null = null) => ({ text, field })
    switch (problem.type) {
      case 'preinterview-empty':
        return at(limited ? '身長か体重を入れてください。' : '測定値か聞き取りを入れてください。', 'first')
      case 'measurement-value-invalid':
        return { ...at('測定値が正しくありません（0以上、決まった小数の桁まで）。', typeof problem.body.itemId === 'string' ? `item:${problem.body.itemId}` : null), aboutInput: true }
      case 'measurement-unit-mismatch':
        return at('測定の項目の単位が変わっています。画面を開き直してください。')
      case 'measurement-item-unknown':
        return at('使っていない測定の項目があります。画面を開き直してください。')
      case 'measured-at-in-future':
        return at('測った日時が今より先です。', 'measuredAt')
      case 'measured-at-outside-service-date':
        return at('測った日時が受付の日と違います。', 'measuredAt')
      case 'preinterview-context-mismatch':
        return at(`開いている患者・受付と違います。${listName}から開き直してください。`)
      case 'encounter-cancelled':
        return at('取り消された受付です。')
    }
    // 欄の形の誤り（400 errors）は、同じ本文なら1回目も断られている。記録されていないので、欄を直せるように文を出す
    const { interview, measuredAt, measurements } = problem.errors
    if (interview !== undefined) return at(interview, 'interview')
    if (measuredAt !== undefined) return at(measuredAt, 'measuredAt')
    if (measurements !== undefined) return { ...at(measurements), aboutInput: true }
    return undefined
  }

  const refused = async (problem: Problem, { body, values }: SentPreinterview, again: boolean) => {
    if (problem.status >= 500) return unknown()
    if (problem.status === 422 && problem.type === 'out-of-range-unconfirmed') {
      const answers = outOfRangeItems(problem.body).map((o) => ({ ...o, input: (values[o.itemId] ?? '').trim() }))
      const first = body.measurements.find((m) => answers.some((a) => a.itemId === m.itemId))
      onOutOfRange(answers)
      setPhase('edit')
      show({ kind: 'warning', text: '入力の確かめ：範囲の外の値があります。値を確かめてから保存してください。', field: first === undefined ? null : `item:${first.itemId}`, aboutInput: true })
      return
    }
    const known = refusal(problem)
    // 患者・受付の照合と、requestId の使い回しは、1回目が記録されたかを言わない
    if (again && (known === undefined || problem.type === 'preinterview-context-mismatch')) return askToCheckList(body.measuredAt)
    if (known === undefined) return unknown()
    setPhase('edit')
    show({ kind: 'error', ...known })
  }

  const run = async (what: SentPreinterview, again: boolean): Promise<void> => {
    if (busy.current) return
    busy.current = true
    sent.current = what
    setPhase(again ? 'resending' : 'sending')
    if (!again) {
      setMessage(null)
      setInvalid(null)
    }
    try {
      const r = await recordPreinterview(encounterId, what.body)
      if (!alive.current) return
      if (r.ok) await succeeded(r.value, again)
      else await refused(r.problem, what, again)
    } catch (error) {
      if (!alive.current) return
      if (!(error instanceof ForbiddenError || error instanceof UnauthorizedError)) return unknown()
      // まずセッションを問い直す（ロックなら、画面ごとロックに替わる。UI-6-6）
      const text = failure(error, '予診を記録できませんでした')
      if (again) {
        if (error instanceof ForbiddenError) await askToCheckList(what.body.measuredAt)
        else unknown()
        return
      }
      setPhase('edit')
      if (text !== '') show({ kind: 'error', text })
    } finally {
      busy.current = false
      presses.arm()
    }
  }

  return {
    phase,
    message,
    invalid,
    /** 押しを受けてよいか（送っている間と、答えのすぐ後に続けて届いた押しは受けない。知らせも欄もそのまま残す）。 */
    takes: (clicks: number): boolean => !busy.current && presses.takes(clicks),
    /** 欄の書き方の誤りなど、送る前に分かる誤り。 */
    reject: (text: string, field: FieldKey) => show({ kind: 'error', text, field }),
    submit: (what: SentPreinterview) => void run(what, false),
    /** 最初に送った本文・requestId のまま送り直す。 */
    resend: () => {
      if (sent.current !== null) void run(sent.current, true)
    },
    /** 欄を直した：入力についての知らせと、その欄の誤りの印を消す（取り消された受付・権限のように、入力を直しても変わらない断りは残す）。 */
    edited: (field: FieldKey) => {
      setMessage((m) => (m?.aboutInput === true ? null : m))
      setInvalid((now) => (now === field ? null : now))
    },
    /** 欄の下に誤りを出して送らなかった：前の知らせと誤りの印を消す（誤りの文は欄の下の1つだけにする）。 */
    dismiss: () => {
      shownAt.current++
      setMessage(null)
      setInvalid(null)
    },
    /** 知らせの［もう一度読み込む］。 */
    readAgain: () => {
      const at = shownAt.current
      const done = phase === 'edit' ? saved.current : null
      void reread(true).then((rows) => {
        if (rows !== null) amend(at, done === null ? { unread: false } : savedNotice(done, rows))
      })
    },
  }
}
