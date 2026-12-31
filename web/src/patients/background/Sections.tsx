// 画面Cの節K1（アレルギー）・節K2（既往歴・他院の処方薬）と、確かめのダイアログK3（docs/specs/patient-background.md 13.4〜13.9節）。
// 状態は文字のラベルで出し、「未確認」には「（記録がありません）」を添える。見える範囲の外の分類は「この職種では表示しない」とだけ出す。
// 読み込み中・読み込めなかった・3分を超えて読み直せていないときは、分類の行・件・「なし」・操作を出さない（13.9）。
// 操作の出し分けは表示の補助で、許可はサーバーが決める。書き込みの応答（2xx・409）の後は R3 で読み直す。409 のときは入力を残す（13.7）。
// 送って応答を待つ間と、記録できたか分からない間は、送った段・窓の入力を変えられない（書いたものが、記録された後に知らせなしに消えないように。UI-5-10 の(3)、#1492、HZ-110）。
import { useEffect, useId, useRef, useState, type ReactNode } from 'react'
import { useHasPermission } from '../../auth/permissions'
import { UnauthorizedError } from '../../auth/session'
import { ForbiddenError, NetworkError, type ApiResult, type PatientId } from '../api'
import { formatBirth, formatDate, formatPatientNumber, sexLabels, type Sex } from '../format'
import { Button, Dialog, DialogActions, DialogBody, DialogPatient, Mark, Notice, Panel, SelectField, TextArea, TextField, ZeroLook } from '../../ui'
import { Choice, Choices } from '../Choices'
import { takesPress } from '../pressGuard'
import { useReportUnsaved, type BackgroundInput } from '../../shell/unsaved'
import {
  allergySources,
  categoryLabels,
  categoryOrder,
  confirmNone,
  correctEntry,
  createAllergy,
  createMedical,
  discontinueEntry,
  medicalSources,
  readBackground,
  reconfirmEntry,
  reconfirmNone,
  retractEntry,
  sourceLabels,
  parseAllergies,
  parseMedical,
  type AllergyEntry,
  type Allergies,
  type Category,
  type HistoryItem,
  type MedicalBackground,
  type MedicalEntry,
  type MedicalSection,
  type MedicalSectionState,
  type NoneConfirmation,
  type WriteMeta,
} from './api'
import { medicalStatusLine, tokyoDateTime } from './text'
import { hhmm, type ReadView } from './useBackgroundRead'
import styles from './Sections.module.css'

type Who = {
  readonly patientId: PatientId
  readonly name: string
  readonly patientNumber: string
  readonly accessReason: string | null
  /** 確かめの窓の患者の枠に出す、残りの識別情報（開いている患者の詳細の値）。 */
  readonly identity?: { readonly nameKana: string; readonly birthDate: string; readonly age: number; readonly sex: Sex }
}

/** 確かめの窓の患者の枠（5.9節の2。UI-5-1）。 */
function WhoFrame({ who }: { who: Who }) {
  if (who.identity === undefined) return null
  const { nameKana, birthDate, age, sex } = who.identity
  return <DialogPatient name={who.name} nameKana={nameKana} patientNumber={formatPatientNumber(who.patientNumber)} birth={formatBirth(birthDate, age)} sex={sexLabels[sex]} />
}

const staffName = (s: { displayName: string | null }) => s.displayName ?? '（職員）'


const newRequestId = () => crypto.randomUUID()

const inputKept = '入力は残してあります。'
/** 札に出す失敗の文。件がなくなって入力を残せなかったとき（LostInputs が出ている間）は、「入力は残してあります」と言わない。 */
const noticeText = (text: string, lost: readonly string[]) => (lost.length === 0 ? text : text.replace(inputKept, ''))

/** 書き込みの結果を職員に見せる文にする（13.7節）。null は成功。 */
function conflictText(type: string, status: number): string {
  switch (type) {
    case 'version-conflict':
      return `ほかの職員か別の画面で、先に記録が変わりました。最新の内容を読み直しました。${inputKept}確かめてからもう一度操作してください。`
    case 'background-entries-exist':
      return 'この分類には記録があるので「なし（確認済み）」にできません。'
    case 'background-entry-retracted':
      return 'この記録は既に取り消されています。最新の内容を読み直しました。'
    case 'background-entry-discontinued':
      return 'この薬は既に服用終了になっています。最新の内容を読み直しました。'
    case 'none-confirmation-not-effective':
      return '「なし（確認済み）」は効力を失っています（後に記録があります）。最新の内容を読み直しました。'
    case 'background-section-immutable':
      return '分類は変えられません。取り消して、正しい分類で記録し直してください。'
    case 'request-id-reused':
      return '記録できませんでした。入力は残っています。最新の内容を確かめて、もう一度［記録する］を押してください。'
    case 'patient-mismatch':
      return '開いている患者と違う患者への記録として拒まれました。何も記録していません。患者を確かめてください。'
    case 'commit-outcome-unknown':
      return '記録できたかどうか分かりません。もう一度同じ操作をすると、二重には記録されません。'
    default:
      if (status >= 500) return '記録できたかどうか分かりません。時間をおいて、もう一度同じ操作をしてください（二重には記録されません）。'
      return status === 400 ? '入力を確かめてください。' : '記録できませんでした。時間をおいてもう一度操作してください。'
  }
}

/**
 * unclear：記録できたか分からない（通信の失敗・サーバーの失敗）。
 * settled：サーバーが中身を見て断った（409・入力の誤りの 400）ので、送った中身は記録されていないと分かる。
 * 中身を見る前の断り（403・種類のない 400（偽造リクエスト対策））は、前の送信の結果が分からないままなので含めない。
 */
type Outcome = { ok: true } | { ok: false; type: string; message: string; errors: Record<string, string>; conflict: boolean; unclear: boolean; settled: boolean }

/** 確かめのダイアログの入力（取り消しの理由・服用終了の時期・「なし」の出どころ）。409 でダイアログを閉じても残す（13.7節）。 */
export type DialogInputs = { readonly reason: string; readonly ended: string; readonly source: string }
const noInputs: DialogInputs = { reason: '', ended: '', source: '' }

/** ダイアログから送った入力。409 で閉じたら、同じ操作の対象（件・分類）のダイアログを開き直したときに戻す。 */
type Asked<D> = { readonly dialog: D; readonly inputs: DialogInputs }
/**
 * unclear：記録できたか分からない。サーバーは、同じ職員の2回目の取り消し・服用終了に、理由・時期を比べずに 200 を返す（6.3・6.6節）ので、
 * 書き直して送ると、書き直した分が「取り消しました」と一緒に黙って消える。分かるまで、開き直しても同じ版・同じ内容で送る（#1492、HZ-110）。
 */
type Kept<D> = Asked<D> & { readonly unclear: boolean }

/** 節の段：新しく記録する段（adding）と、1件を直す段（editing）。 */
type FormKind = 'adding' | 'editing'

/**
 * held：書きかけが残っている段。その段が片付いたら（記録した・やめた・入力を消した）、事実と合わなくなるので捨てる（UI-4-7）。
 * inDialog：開いたままの確かめのダイアログ（の鍵）から送った失敗。そのダイアログが出ている間は、中に出す（札の知らせは後ろに隠れる。UI-6-9）。
 */
type SectionMessage = { kind: 'done' | 'error'; text: string; focus?: boolean; held?: FormKind; inDialog?: string }

/** 書きかけの段があるのに、同じ種類の別の段を開こうとした。段は1つなので、開くと書きかけが消える（#1386、HZ-110）。 */
const heldInput = (held: FormKind, what: string, waiting: boolean): SectionMessage => ({
  kind: 'error',
  text: waiting ? `${what}操作を送って、結果を待っているので、開いていません。終わってから、もう一度押してください。` : `${what}途中の入力が残っているので、開いていません。記録するか［やめる］を押してから、もう一度押してください。`,
  held,
})

/**
 * 送った段の状態。段を片付けるまで残す。
 * unclear：送ったが、記録できたか分からない（送っている間を含む）。受け付けられた・409 で断られたと分かるまで残す。
 * 400 などで断られても、その前の送信の結果が分からないままなら残す。離れる前の確かめの文に使う。
 * frozen：入力を変えずに、同じ要求を送り直して確かめる（13.7節の表の「応答が届かない」）。書き足して送ると、実は記録されていたときに2件になる。
 */
type SentForm = { readonly unclear: boolean; readonly frozen: boolean }
const notSent: SentForm = { unclear: false, frozen: false }

function useSentForms(open: Readonly<Record<FormKind, boolean>>) {
  const [sent, setSent] = useState<Readonly<Record<FormKind, SentForm>>>({ adding: notSent, editing: notSent })
  if ((sent.adding !== notSent && !open.adding) || (sent.editing !== notSent && !open.editing)) setSent({ adding: open.adding ? sent.adding : notSent, editing: open.editing ? sent.editing : notSent })
  const markSent = (form: FormKind, value: SentForm) => setSent((s) => (s[form] === value ? s : { ...s, [form]: value }))
  /** 段の書きかけの印（枠の、離れる前の確かめの文に使う）。 */
  const inputOf = (input: Readonly<Record<FormKind, boolean>>): BackgroundInput =>
    (sent.adding.unclear && input.adding) || (sent.editing.unclear && input.editing) ? 'unclear' : input.adding || input.editing ? 'input' : 'none'
  return { sent, markSent, inputOf }
}

/** 続けての押しを受けない範囲：この節の2枚の札。片方の結果で段や窓が閉じると、もう片方のボタンが押した場所に来ることがある。 */
const guardedCards = ['allergy-title', 'medical-title'].map((id) => `section[aria-labelledby~="${id}"]`).join(', ')

/**
 * 記録の結果の知らせ（札の先頭）を、押した場所から見えるようにする（UI-6-9・UI-4-7・UI-7-6。#820）。成功でも失敗でも同じ。
 * - フォーカスが body に落ちていれば、知らせへ移す。focus の付いた知らせ（409 で窓を閉じた。13.7節）は、いつも移す。
 * - フォーカスが、押したボタンか窓を開いたボタンに残っていれば、フォーカスは動かさず、知らせが見える所まで送る。
 * - ほかの所へ移っていれば（待つ間に別の欄を書き始めた、知らせの後に次の段や窓を開いたなど）、何もしない。
 * 知らせを出した直後と、読み直した結果が届いた後（押したボタンのあった行が消える・描き直される）の両方で見る。窓が開いている間は、閉じるまで待つ。
 *
 * 結果が届くと、画面を送る・段や窓が閉じることで、押した場所に別の件のボタンが来る。続けて押した2回目で別の件に記録しないよう、
 * 結果が届いた直後と、送った・読み直した直後は、2枚の札のボタンの続けての押しを受けない（UI-5-6・HZ-406。pressGuard.ts）。
 * 受けなかったら、フォーカスを知らせへ移す（押したボタンに残すと、続く Enter・Space で別の件に記録される）。
 */
function useNoticeInSight(message: SectionMessage | null, dialogOpen: boolean, formOpen: boolean, view: unknown) {
  const noticeRef = useRef<HTMLDivElement>(null)
  /** 操作を始めたボタン（窓から送る操作では、窓を開いたボタン）。 */
  const origin = useRef<Element | null>(null)
  /** 結果が届いた・画面を送った時刻。 */
  const shiftedAt = useRef<number | null>(null)
  const handled = useRef<{ message: SectionMessage; view: unknown; formOpen: boolean; seen: boolean; done: boolean } | null>(null)
  useEffect(() => {
    if (message === null) {
      handled.current = null
      return
    }
    const first = handled.current?.message !== message
    if (first) handled.current = { message, view, formOpen, seen: false, done: false }
    const now = handled.current
    const notice = noticeRef.current
    if (now === null || now.done || notice === null) return
    // 知らせを見せた後に、次の段か窓を開いた：そこから引き離さない
    if (now.seen && (dialogOpen || (formOpen && !now.formOpen))) now.done = true
    if (dialogOpen || now.done) return
    now.seen = true
    shiftedAt.current = performance.now()
    const at = document.activeElement
    if ((first && message.focus === true) || at === null || at === document.body) notice.focus({ preventScroll: true })
    if (notice.contains(document.activeElement) || at === origin.current) notice.scrollIntoView?.({ block: 'nearest' })
    if (view !== now.view) now.done = true
  }, [message, dialogOpen, formOpen, view])
  useEffect(() => {
    const onClick = (e: MouseEvent) => {
      const button = e.target instanceof Element ? e.target.closest('button') : null
      // 確かめの窓は札の中に描かれるが、窓の中のボタンは動かないので対象にしない
      if (button === null || button.closest('[role="dialog"]') !== null || button.closest(guardedCards) === null) return
      if (takesPress(shiftedAt, e.detail)) {
        // 間を置いて押した：そこからのダブルクリックを、前の結果の続きと数えない
        if (e.detail !== 0) shiftedAt.current = null
        return
      }
      e.preventDefault()
      e.stopImmediatePropagation()
      noticeRef.current?.focus({ preventScroll: true })
    }
    // 画面の部品より先に受けて止める
    document.addEventListener('click', onClick, true)
    return () => document.removeEventListener('click', onClick, true)
  }, [])
  const markOrigin = () => {
    origin.current = document.activeElement
  }
  /** 結果が届いたとき、描き直す前に呼ぶ（描き直してから知らせを見せるまでの間の押しも受けない）。 */
  const markResult = () => {
    shiftedAt.current = performance.now()
  }
  return { noticeRef, markOrigin, markResult }
}

/** 1件ごとの操作。［取り消す］は重い操作の形で右端に置き、よく使う操作から 24px 以上離す（折れて次の段に落ちても同じ。UI-2-6・VD-4-2）。 */
function EntryActions({ onRetract, children }: { onRetract: () => void; children: ReactNode }) {
  return (
    <div className={styles.entryActions}>
      <span className={styles.usual}>{children}</span>
      <Button variant="heavy" className={styles.retract} onClick={onRetract}>
        取り消す
      </Button>
    </div>
  )
}

/** 書き込みを送り、結果を Outcome にする。401 は onUnauthorized、通信の失敗は「分からない」として扱う。 */
async function send(run: () => Promise<ApiResult<WriteMeta>>, onUnauthorized: () => void): Promise<Outcome> {
  try {
    const r = await run()
    if (r.ok) return { ok: true }
    const { type, status, errors } = r.problem
    const conflict = status === 409
    const invalid = status === 400 && (type !== '' || Object.keys(errors).length > 0)
    return { ok: false, type, message: conflictText(type, status), errors, conflict, unclear: status >= 500, settled: conflict || invalid }
  } catch (e) {
    const failed = { ok: false, type: '', errors: {}, conflict: false, settled: false } as const
    if (e instanceof UnauthorizedError) {
      onUnauthorized()
      return { ...failed, message: '', unclear: false }
    }
    if (e instanceof ForbiddenError) return { ...failed, message: 'この操作をする権限がありません。', unclear: false }
    if (e instanceof NetworkError) return { ...failed, message: '記録できたかどうか分かりません。通信を確かめて、もう一度同じ操作をしてください（二重には記録されません）。', unclear: true }
    return { ...failed, message: conflictText('', 500), unclear: true }
  }
}

/** 送った場所：段（訂正は、その段の確かめのダイアログから送る）・ダイアログ。renew：同じ鍵で別の中身を送ったと断られたとき、鍵を作り直す。 */
type SentFrom<D> = { readonly form?: FormKind; readonly dialog?: Asked<D>; readonly renew?: () => void }

/** 節の書き込みの共通の流れ（節K1・K2 で同じ。13.7節）。送っている場所、段の状態、結果の知らせ、409 で閉じたダイアログの入力を持つ。 */
function useRecording<D extends { readonly kind: string }>({
  open,
  input,
  losing,
  dialog,
  setDialog,
  keyOf,
  view,
  onWritten,
  onRecorded,
  onUnauthorized,
}: {
  /** 段が開いているか・段に記録していない入力があるか。 */
  open: Readonly<Record<FormKind, boolean>>
  input: Readonly<Record<FormKind, boolean>>
  /** 残せなかった入力の知らせがある（LostInputs）。職員が閉じるまで、離れる前に確かめる。 */
  losing: boolean
  dialog: D | null
  setDialog: (d: D | null) => void
  keyOf: (d: D) => string
  view: unknown
  onWritten: () => void
  onRecorded: () => void
  onUnauthorized: () => void
}) {
  const [sending, setSending] = useState<{ readonly form: FormKind | null; readonly dialog: boolean } | null>(null)
  const { sent, markSent, inputOf } = useSentForms(open)
  const [message, setMessage] = useState<SectionMessage | null>(null)
  if (message?.held !== undefined && !input[message.held]) setMessage(null)
  const { noticeRef, markOrigin, markResult } = useNoticeInSight(message, dialog !== null, open.adding || open.editing, view)
  const [errors, setErrors] = useState<Record<string, string>>({})
  /** 件・分類ごとに残す。1つだけだと、別の件の操作で消える（#1492）。 */
  const [kept, setKept] = useState<ReadonlyMap<string, Kept<D>>>(new Map())
  const dropKept = (keys: readonly string[]) => {
    setKept((k) => (keys.some((x) => k.has(x)) ? new Map([...k].filter(([x]) => !keys.includes(x))) : k))
    // 「もう一度同じ操作をしてください」は、その操作がもうできないので消す
    setMessage((m) => (m?.inDialog !== undefined && keys.includes(m.inDialog) ? null : m))
  }

  const run = async (op: () => Promise<ApiResult<WriteMeta>>, done: string, after: () => void, { form, dialog: asked, renew }: SentFrom<D> = {}) => {
    if (sending !== null) return
    if (asked === undefined) markOrigin()
    setSending({ form: form ?? null, dialog: asked !== undefined })
    setMessage(null)
    /** 窓の中の入力を送った（訂正の入力は、窓でなく段が持つ）。 */
    const askedKey = form === undefined && asked !== undefined ? keyOf(asked.dialog) : null
    const before = form !== undefined ? sent[form] : { unclear: false, frozen: askedKey !== null && kept.get(askedKey)?.unclear === true }
    if (form !== undefined) markSent(form, { unclear: true, frozen: before.frozen })
    const r = await send(op, onUnauthorized)
    const frozen = !r.ok && !r.settled && (r.unclear || before.frozen)
    if (form !== undefined) markSent(form, r.ok || r.conflict ? notSent : { unclear: r.unclear || before.unclear, frozen })
    if (askedKey !== null && asked !== undefined && !r.ok && (frozen || before.frozen)) setKept((k) => new Map(k).set(askedKey, { ...asked, unclear: frozen }))
    markResult()
    setSending(null)
    onWritten()
    if (r.ok) {
      setErrors({})
      if (asked !== undefined) dropKept([keyOf(asked.dialog)])
      setMessage({ kind: 'done', text: done })
      after()
      onRecorded()
      return
    }
    if (r.type === 'request-id-reused') renew?.()
    if (r.message === '') return
    setErrors(r.errors)
    if (r.conflict && asked !== undefined) {
      // ダイアログは開いたときの版を持つので、開いたままにすると同じ古い版で送り直して必ず 409 になり、知らせもダイアログの裏に隠れる。
      // 閉じて、読み直した最新の内容の上に知らせを出し、入力は開き直したときに戻す。訂正の入力（編集の段）は閉じずに残す。
      setDialog(null)
      if (askedKey !== null) setKept((k) => new Map(k).set(askedKey, { ...asked, unclear: false }))
      setMessage({ kind: 'error', text: r.message, focus: true })
      return
    }
    const text = frozen && !r.unclear ? `${r.message}前に送った分を記録できたかどうかは、まだ分かっていません。` : r.message
    setMessage({ kind: 'error', text, inDialog: asked === undefined ? undefined : keyOf(asked.dialog) })
  }

  /** 記録・訂正の段を開く。書きかけの段が消えるなら、開かずに知らせる。 */
  const openForm = (kind: FormKind, held: string | null, begin: () => void) => {
    if (held === null) {
      markSent(kind, notSent)
      return begin()
    }
    markOrigin()
    setMessage(heldInput(kind, held, sending?.form === kind))
  }
  const openDialog = (d: D) => {
    markOrigin()
    const before = kept.get(keyOf(d))
    // 分からない間は、読み直した版でなく、前に送った版で送り直す
    setDialog(before?.unclear === true ? before.dialog : d)
  }
  const dialogKey = dialog === null ? null : keyOf(dialog)
  const mark = inputOf(input)
  const inputMark: BackgroundInput = mark === 'unclear' || [...kept.values()].some((k) => k.unclear) ? 'unclear' : mark === 'none' && losing ? 'lost' : mark
  const inDialog = message !== null && message.inDialog !== undefined && message.inDialog === dialogKey
  return {
    busy: sending !== null,
    /** 段の入力を止めているわけ（なければ null）。 */
    lockOf: (kind: FormKind): FormLock => (sending?.form === kind ? 'sending' : sent[kind].frozen ? 'unclear' : null),
    /** 出ているダイアログから送って、応答を待っている。 */
    dialogSending: sending?.dialog === true,
    /** 出ているダイアログの操作を、記録できたか分からない。 */
    dialogUnclear: dialogKey !== null && kept.get(dialogKey)?.unclear === true,
    inputMark,
    /** 札に出す知らせと、出ているダイアログの中に出す失敗。 */
    notice: inDialog ? null : message,
    dialogProblem: inDialog ? message.text : null,
    initialInputs: dialogKey === null ? noInputs : (kept.get(dialogKey)?.inputs ?? noInputs),
    noticeRef,
    errors,
    kept,
    dropKept,
    run,
    openForm,
    openDialog,
  }
}

/** 段の入力を止めているわけ。sending：応答を待っている。unclear：記録できたか分からず、同じ内容を送り直して確かめる。 */
type FormLock = 'sending' | 'unclear' | null

/** 段の入力を止めているわけ（visual-design.md 5.2節の「読むだけ」）。押したボタンが動かないように、ボタンの後ろに置く。button：送り直すボタンの名前。 */
function FormLockText({ lock, button }: { lock: FormLock; button: string }) {
  if (lock === null) return null
  return (
    <p role="status" className={styles.hint}>
      {lock === 'sending' ? '記録しています。終わるまで書き換えられません。' : `記録できたか分かるまで書き換えられません。もう一度［${button}］を押すと、同じ内容で確かめます（二重には記録されません）。`}
    </p>
  )
}

/** 直していた件・操作しようとしていた件が、読み直した内容からなくなった：残せない入力の中身を、職員が閉じるまで見せる（HZ-110、#1492）。 */
function LostInputs({ lines, headingId, onClose }: { lines: readonly string[]; headingId: string; onClose: () => void }) {
  const ref = useRef<HTMLDivElement>(null)
  // 書いていた欄ごと消えてフォーカスが落ちたときだけ、ここへ移す（ほかの欄に書いている職員からは奪わない。UI-7-6）
  useEffect(() => {
    if (document.activeElement !== null && document.activeElement !== document.body) return
    ref.current?.focus({ preventScroll: true })
    ref.current?.scrollIntoView?.({ block: 'nearest' })
  }, [lines])
  if (lines.length === 0) return null
  return (
    <div ref={ref} tabIndex={-1} className={styles.focusable}>
      <Notice kind="warning">
        {lines.map((line, i) => (
          <p key={i} className={styles.lost}>
            {line}
          </p>
        ))}
        <Button
          onClick={() => {
            onClose()
            document.getElementById(headingId)?.focus() // 押したボタンは消える（UI-7-6）
          }}
        >
          この知らせを閉じる
        </Button>
      </Notice>
    </div>
  )
}
/** 窓から送って記録できたか分からないまま、その操作ができなくなった。自分の操作が記録されたのか、ほかの職員が先に記録したのかは、履歴でしか分からない。 */
const lostUnclear = (name: string, what: string, sentAs: string) =>
  `「${name}」の${what}を送りましたが、その内容で記録できたかどうかは分かっていません（ほかの職員か、別の画面で先に記録されたのかもしれません）。履歴で確かめてください。送った内容：${sentAs}`
const lostNone = (group: string) => `${group}「なし（確認済み）」を送りましたが、記録できたかどうかは分かっていません。今は、この分類に記録があります。`
/** 直している途中で、件がなくなった。送った結果が分からないままのこともあるので、「記録していない」と言い切らない。 */
const lostCorrection = (name: string, content: string) => `「${name}」を直している間に、この記録が取り消されました（ほかの職員か、別の画面）。直していた内容は、今の記録に残っていません：${content}`

function SourceSelect({ value, onChange, sources, locked }: { value: string; onChange: (v: string) => void; sources: readonly string[]; /** 送っている・確かめている間は変えられない。 */ locked: boolean }) {
  return (
    <SelectField label="出どころ（必須）" value={value} disabled={locked} onChange={(e) => onChange(e.target.value)}>
      <option value="">選んでください</option>
      {sources.map((s) => (
        <option key={s} value={s}>
          {sourceLabels[s]}
        </option>
      ))}
    </SelectField>
  )
}

function NoneLine({ none, withLastChecked }: { none: NoneConfirmation; withLastChecked: boolean }) {
  return (
    <span>
      確認日 {formatDate(none.confirmedOn)}　出どころ：{sourceLabels[none.source] ?? none.source}　確認：{staffName(none.confirmedBy)}
      {withLastChecked && none.lastCheckedOn !== null && `　最終確認 ${formatDate(none.lastCheckedOn)}`}
    </span>
  )
}

/** 節の見出しの隣に出す対象の患者（UI-3-7）と、読んだ時刻。見出し（h2）には入れず、節の名前（aria-labelledby）には含める。
 * 患者画面の見出し（h1）と同じ「患者ID」の見出しを増やさないため。 */
function SectionWho({ who, readAt }: { who: Who; readAt: string | null }) {
  return (
    <span className={styles.who}>
      {who.name}（患者ID {formatPatientNumber(who.patientNumber)}）{readAt !== null && <span className={styles.time}>（{readAt} 時点）</span>}
    </span>
  )
}

/** 読めない・読み直せていないときに節の中身の代わりに出す（13.9）。 */
function Unreadable({ title, view, onReread }: { title: string; view: ReadView<unknown>; onReread: () => void }) {
  if (view.phase === 'loading')
    return (
      <p role="status" className={styles.text}>
        {title}を読み込んでいます…
      </p>
    )
  const text = view.phase === 'stale' ? `読み直せていません（最後に読めたのは ${hhmm(view.lastReadAt)}）` : '読み込めなかった（記録がないのではない）'
  return (
    <Notice kind="error">
      {title}：{text} <Button onClick={onReread}>読み直す</Button>
    </Notice>
  )
}

function HistoryList({ items, groupLabel }: { items: readonly HistoryItem[]; groupLabel: (g: string) => string }) {
  const kindText = (h: HistoryItem) => {
    if (h.kind === 'state_event') {
      switch (h.eventKind) {
        case 'none_confirmed':
          return `なし（確認済み）を記録　出どころ：${sourceLabels[h.source ?? ''] ?? h.source ?? ''}`
        case 'none_reconfirmed':
          return 'なし（確認済み）：変わりないと記録'
        case 'entry_created':
          return '記録を追加（「なし」はこの時点で効力を失う）'
        case 'entry_retracted':
          return '記録を取り消し'
        case 'entry_discontinued':
          return '服用終了'
        default:
          return '服用終了の記録を取り消し'
      }
    }
    const change: Record<string, string> = { created: '記録', corrected: '訂正', reconfirmed: '変わりない', discontinued: '服用終了', retracted: '取消' }
    return `${change[h.changeKind ?? ''] ?? h.changeKind ?? ''}（第${h.version ?? ''}版）　${h.text}${h.retractionReason !== null ? `　理由：${h.retractionReason}` : ''}`
  }
  if (items.length === 0) return <p>履歴はありません。</p>
  return (
    <ul className={styles.history}>
      {items.map((h, i) => (
        <li key={i}>
          {tokyoDateTime(h.recordedAt)}　{staffName(h.recordedBy)}　［{groupLabel(h.group)}］{kindText(h)}
        </li>
      ))}
    </ul>
  )
}

// ---------- 節K1：アレルギー ----------

type AllergyDialog =
  | { kind: 'correct'; category: Category; entry: AllergyEntry; cause: string; symptom: string }
  | { kind: 'retract'; category: Category; entry: AllergyEntry }
  | { kind: 'none'; category: Category; stateEventId: string | null }

const allergyDialogKey = (d: AllergyDialog) => (d.kind === 'none' ? `none:${d.category}` : `${d.kind}:${d.entry.entryId}`)
/** 読み直した内容でも、そのダイアログを開けるか（件がある・「なし」は件がない）。 */
const allergyDialogAlive = (data: Allergies, d: AllergyDialog) =>
  d.kind === 'none' ? data.categories.some((c) => c.category === d.category && c.entries.length === 0) : data.categories.some((c) => c.entries.some((e) => e.entryId === d.entry.entryId))

export function AllergySection({
  who,
  view,
  onWritten,
  onReread,
  onUnauthorized,
  onEditingChange,
  onInputChange,
  blockedReason,
}: {
  who: Who
  view: ReadView<Allergies>
  onWritten: () => void
  onReread: () => void
  onUnauthorized: () => void
  /** 記録・訂正の段を開いているか（開いている間は、画面の主な操作をその段の1つだけにする。VD-2-1）。 */
  onEditingChange?: (editing: boolean) => void
  /** 段に、記録していない入力があるか（離れる前の確かめに使う。UI-3-8。#1386）。 */
  onInputChange?: (input: BackgroundInput) => void
  /** 今は記録・変更させない理由（登録の重複の候補を照らし合わせている間。#1499・HZ-005）。書き込みの操作を出さず、書ける職員に理由を出す。 */
  blockedReason?: string
}) {
  /** 帯2のアレルギーの印から、この見出しへフォーカスを移す（見出しにフォーカスを置けるようにする）。 */
  const headingRef = useRef<HTMLHeadingElement>(null)
  const canRecord = useHasPermission('allergy.record')
  const canFood = useHasPermission('allergy.record.food')
  const canWrite = (c: Category) => blockedReason === undefined && (c === 'food' ? canFood : canRecord)
  const [adding, setAdding] = useState<{ category: Category; cause: string; symptom: string; requestId: string } | null>(null)
  /** sentAs：記録できたか分からない訂正。同じ版・同じ内容で送り直す（13.7節）。 */
  const [editing, setEditing] = useState<{ category: Category; entry: AllergyEntry; cause: string; symptom: string; sentAs?: AllergyDialog } | null>(null)
  const [dialog, setDialog] = useState<AllergyDialog | null>(null)
  const [history, setHistory] = useState<readonly HistoryItem[] | 'loading' | 'failed' | null>(null)
  const [lost, setLost] = useState<readonly string[]>([])
  const showHistory = async () => {
    setHistory('loading')
    try {
      const r = await readBackground('allergies', who.patientId, who.accessReason, { history: true }, parseAllergies)
      setHistory(r.ok && r.value.patientId === who.patientId ? (r.value.history ?? []) : 'failed')
    } catch (e) {
      if (e instanceof UnauthorizedError) onUnauthorized()
      setHistory('failed')
    }
  }
  const addingInput = adding !== null && (adding.cause !== '' || adding.symptom !== '')
  const editingChanged = editing !== null && (editing.cause !== editing.entry.cause || editing.symptom !== (editing.entry.symptom ?? ''))
  /** 直している件が、読み直した内容にもうない（ほかの職員が取り消した）。段が出ず、書きかけに戻る道がないので、書きかけに数えない。 */
  const editingGone = editing !== null && view.phase === 'ok' && !view.data.categories.some((c) => c.entries.some((e) => e.entryId === editing.entry.entryId))
  const editingInput = editingChanged && !editingGone
  const { busy, lockOf, dialogSending, dialogUnclear, inputMark, notice, dialogProblem, initialInputs, noticeRef, errors, kept, dropKept, run, openForm, openDialog } = useRecording<AllergyDialog>({
    open: { adding: adding !== null, editing: editing !== null },
    input: { adding: addingInput, editing: editingInput },
    losing: lost.length > 0 || (editingGone && editingChanged),
    dialog,
    setDialog,
    keyOf: allergyDialogKey,
    view,
    onWritten,
    onRecorded: () => {
      if (history !== null) void showHistory()
    },
    onUnauthorized,
  })
  useReportUnsaved(onInputChange, inputMark, 'none')
  // 件がなくなって戻せなくなった入力を片付け、中身を知らせる（窓が出ている・送っている間は、終わってから）
  if (view.phase === 'ok' && dialog === null && !busy) {
    const dead = [...kept.values()].filter(({ dialog: d }) => !allergyDialogAlive(view.data, d))
    if (editingGone || dead.length > 0) {
      const lines = [
        ...(editingGone && editingChanged && editing !== null ? [lostCorrection(editing.entry.cause, `原因 ${editing.cause}　症状 ${editing.symptom.trim() === '' ? '記録なし' : editing.symptom}`)] : []),
        ...dead.flatMap(({ dialog: d, inputs, unclear }) => {
          if (d.kind === 'none') return unclear ? [lostNone(`${categoryLabels[d.category]}のアレルギー`)] : []
          return [unclear ? lostUnclear(d.entry.cause, '取り消し', `理由 ${inputs.reason}`) : `「${d.entry.cause}」の取り消しの理由に入れた内容は、記録していません：${inputs.reason}`]
        }),
      ]
      if (lines.length > 0) setLost([...lost, ...lines])
      if (editingGone) setEditing(null)
      dropKept(dead.map(({ dialog: d }) => allergyDialogKey(d)))
    }
  }
  const addingLock = lockOf('adding')
  const editingLock = lockOf('editing')

  const formOpen = adding !== null || editing !== null
  useEffect(() => {
    onEditingChange?.(formOpen)
    // 節が消えたら（別の患者・別の画面）、開いていたことを残さない
    return () => onEditingChange?.(false)
  }, [formOpen, onEditingChange])

  return (
    <ZeroLook>
      <Panel title="アレルギー" headingId="allergy-title" headingRef={headingRef} titleNote={<SectionWho who={who} readAt={view.phase === 'ok' ? hhmm(view.readAt) : null} />}>
        {blockedReason !== undefined && (canRecord || canFood) && view.phase !== 'off' && <p className={styles.text}>{blockedReason}</p>}
        {notice !== null && (
          <div ref={noticeRef} tabIndex={-1} className={styles.focusable}>
            <Notice kind={notice.kind}>{noticeText(notice.text, lost)}</Notice>
          </div>
        )}
        <LostInputs lines={lost} headingId="allergy-title" onClose={() => setLost([])} />
        {view.phase !== 'ok' ? (
          view.phase === 'off' ? null : <Unreadable title="アレルギー" view={view} onReread={onReread} />
        ) : (
          <>
            <table className={styles.table}>
              <thead>
                <tr>
                  <th scope="col">分類</th>
                  <th scope="col">状態</th>
                  <th scope="col">内容</th>
                </tr>
              </thead>
              <tbody>
                {categoryOrder.map((category) => {
                  const c = view.data.categories.find((x) => x.category === category)
                  if (c === undefined) {
                    return (
                      <tr key={category}>
                        <th scope="row">{categoryLabels[category]}</th>
                        <td colSpan={2} className={styles.hidden}>
                          この職種では表示しない
                        </td>
                      </tr>
                    )
                  }
                  const writable = canWrite(category)
                  return (
                    <tr key={category}>
                      <th scope="row">{categoryLabels[category]}</th>
                      <td className={styles.status}>
                        {c.status === 'present' ? <Mark kind="allergy">あり</Mark> : c.status === 'none_confirmed' ? <Mark kind="neutral">なし（確認済み）</Mark> : <Mark kind="caution">未確認（記録がありません）</Mark>}
                      </td>
                      <td>
                        {c.entries.map((e) =>
                          editing !== null && editing.entry.entryId === e.entryId ? (
                            <div key={e.entryId} className={styles.form}>
                              <p className={styles.text}>分類（{categoryLabels[category]}）は変えられません。分類を誤ったときは取り消して、正しい分類で記録し直してください。</p>
                              <TextField label="原因（必須）" value={editing.cause} readOnly={editingLock !== null} onChange={(ev) => setEditing({ ...editing, cause: ev.target.value })} />
                              <TextField label="症状" value={editing.symptom} readOnly={editingLock !== null} onChange={(ev) => setEditing({ ...editing, symptom: ev.target.value })} />
                              <div className={styles.actions}>
                                <Button
                                  variant="primary"
                                  disabled={editing.cause.trim() === ''}
                                  onClick={() => openDialog(editingLock === 'unclear' && editing.sentAs !== undefined ? editing.sentAs : { kind: 'correct', category: editing.category, entry: e, cause: editing.cause, symptom: editing.symptom })}
                                >
                                  訂正を確かめる
                                </Button>
                                <Button disabled={editingLock === 'sending'} onClick={() => setEditing(null)}>
                                  やめる
                                </Button>
                              </div>
                              <FormLockText lock={editingLock} button="訂正を確かめる" />
                            </div>
                          ) : (
                            <div key={e.entryId} className={styles.entry}>
                              <span>
                                {e.cause}　症状：{e.symptom ?? '記録なし'}　記録：{staffName(e.recordedBy)} {tokyoDateTime(e.recordedAt)}
                                {e.version > 1 && `　訂正あり（第${e.version}版）`}
                              </span>
                              {writable && (
                                <EntryActions onRetract={() => openDialog({ kind: 'retract', category, entry: e })}>
                                  <Button onClick={() => openForm('editing', editingInput && editing !== null ? `「${editing.entry.cause}」を直している` : null, () => setEditing({ category, entry: e, cause: e.cause, symptom: e.symptom ?? '' }))}>直す</Button>
                                </EntryActions>
                              )}
                            </div>
                          ),
                        )}
                        {c.noneConfirmation !== null && <NoneLine none={c.noneConfirmation} withLastChecked={false} />}
                        {adding !== null && adding.category === category && (
                          <div className={styles.form}>
                            <h3 className={styles.subtitle}>
                              {categoryLabels[category]}のアレルギーを記録する：{who.name}（患者ID {formatPatientNumber(who.patientNumber)}）
                            </h3>
                            <TextField label="原因（必須）" value={adding.cause} readOnly={addingLock !== null} error={errors.cause} onChange={(ev) => setAdding({ ...adding, cause: ev.target.value })} />
                            <TextField label="症状" value={adding.symptom} readOnly={addingLock !== null} onChange={(ev) => setAdding({ ...adding, symptom: ev.target.value })} />
                            {adding.cause.trim() === '' && <p className={styles.hint}>原因を入れると記録できます。</p>}
                            <div className={styles.actions}>
                              <Button
                                variant="primary"
                                disabled={busy || adding.cause.trim() === ''}
                                busy={addingLock === 'sending'}
                                busyText="記録しています…"
                                onClick={() =>
                                  void run(
                                    () => createAllergy(who.patientId, adding.requestId, { category, cause: adding.cause, symptom: adding.symptom.trim() === '' ? null : adding.symptom }),
                                    `${categoryLabels[category]}のアレルギーを記録しました。`,
                                    () => setAdding((cur) => (cur?.requestId === adding.requestId ? null : cur)),
                                    { form: 'adding', renew: () => setAdding((cur) => (cur === null ? cur : { ...cur, requestId: newRequestId() })) },
                                  )
                                }
                              >
                                記録する
                              </Button>
                              <Button disabled={addingLock === 'sending'} onClick={() => setAdding(null)}>
                                やめる
                              </Button>
                            </div>
                            <FormLockText lock={addingLock} button="記録する" />
                          </div>
                        )}
                        {writable && (
                          <div className={styles.apart}>
                            <Button onClick={() => openForm('adding', addingInput && adding !== null ? `${categoryLabels[adding.category]}のアレルギーを記録する` : null, () => setAdding({ category, cause: '', symptom: '', requestId: newRequestId() }))}>＋{categoryLabels[category]}のアレルギーを記録する</Button>
                            {c.entries.length === 0 && (
                              <Button onClick={() => openDialog({ kind: 'none', category, stateEventId: c.stateEventId })}>{c.noneConfirmation !== null ? 'なし（確認済み）を記録し直す' : 'なし（確認済み）を記録する'}</Button>
                            )}
                          </div>
                        )}
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
            <div className={styles.actions}>
              <Button variant="quiet" onClick={() => (history === null ? void showHistory() : setHistory(null))}>
                {history === null ? '履歴を表示' : '履歴を閉じる'}
              </Button>
            </div>
            {history === 'loading' && <p role="status">履歴を読み込んでいます…</p>}
            {history === 'failed' && <Notice kind="error">履歴を読み込めませんでした（記録がないのではありません）。</Notice>}
            {Array.isArray(history) && <HistoryList items={history} groupLabel={(g) => categoryLabels[g as Category] ?? g} />}
          </>
        )}
        {dialog !== null && (
          <AllergyDialogView
            key={allergyDialogKey(dialog)}
            who={who}
            dialog={dialog}
            initial={initialInputs}
            busy={busy}
            sending={dialogSending}
            unclear={dialogUnclear}
            problem={dialogProblem}
            onCancel={() => setDialog(null)}
            onRun={(op, done, inputs) => {
              if (dialog.kind === 'correct') setEditing((cur) => (cur === null ? cur : { ...cur, sentAs: dialog }))
              void run(
                op,
                done,
                () => {
                  setDialog(null)
                  // 別の件を取り消した・「なし」を記録したときに、直している途中の件を閉じない
                  setEditing((cur) => (cur !== null && dialog.kind !== 'none' && cur.entry.entryId === dialog.entry.entryId ? null : cur))
                },
                { dialog: { dialog, inputs }, form: dialog.kind === 'correct' ? 'editing' : undefined },
              )
            }}
          />
        )}
      </Panel>
    </ZeroLook>
  )
}

function AllergyDialogView({
  who,
  dialog,
  initial,
  busy,
  sending,
  unclear,
  problem,
  onCancel: cancelDialog,
  onRun: runWith,
}: {
  who: Who
  dialog: AllergyDialog
  initial: DialogInputs
  busy: boolean
  /** このダイアログから送って、応答を待っている。入力を変えられず、閉じられない（待つ間に書いたものが消えないように。#1492）。 */
  sending: boolean
  /** 記録できたか分からない。閉じられるが、入力は変えられず、同じ内容で送り直す。 */
  unclear: boolean
  /** 送ったが、記録できなかった・記録できたか分からない知らせ。 */
  problem: string | null
  onCancel: () => void
  onRun: (op: () => Promise<ApiResult<WriteMeta>>, done: string, inputs: DialogInputs) => void
}) {
  const onCancel = sending ? undefined : cancelDialog
  const locked = sending || unclear
  /** 失敗の知らせと、入力を止めているわけ。button：送り直すボタンの名前。 */
  const notes = (button: string) => (
    <>
      {problem !== null && <Notice kind="error">{problem}</Notice>}
      <FormLockText lock={unclear ? 'unclear' : null} button={button} />
    </>
  )
  const [reason, setReason] = useState(initial.reason)
  const [source, setSource] = useState(initial.source)
  const onRun = (op: () => Promise<ApiResult<WriteMeta>>, done: string) => runWith(op, done, { reason, ended: '', source })
  const first = useRef<HTMLButtonElement>(null)
  const target = `${who.name}（患者ID ${formatPatientNumber(who.patientNumber)}）`
  const label = categoryLabels[dialog.category]
  const cancel = (
    <Button ref={first} disabled={sending} onClick={onCancel}>
      やめる
    </Button>
  )
  if (dialog.kind === 'correct') {
    return (
      <Dialog title={`${label}のアレルギーを訂正する：${target}`} onCancel={onCancel}>
        <WhoFrame who={who} />
        <DialogBody label="訂正の前と後">
          <p>
            前：{dialog.entry.cause}　症状：{dialog.entry.symptom ?? '記録なし'}
          </p>
          <p>
            後：{dialog.cause}　症状：{dialog.symptom.trim() === '' ? '記録なし' : dialog.symptom}
          </p>
        </DialogBody>
        {notes('訂正する')}
        <DialogActions
          cancel={cancel}
          action={
            <Button
              variant="primary"
              disabled={busy}
              busy={sending}
              busyText="記録しています…"
              onClick={() =>
                onRun(
                  () => correctEntry(who.patientId, true, dialog.entry.entryId, dialog.entry.versionId, { category: dialog.category, cause: dialog.cause, symptom: dialog.symptom.trim() === '' ? null : dialog.symptom }),
                  '訂正しました。',
                )
              }
            >
              訂正する
            </Button>
          }
        />
      </Dialog>
    )
  }
  if (dialog.kind === 'retract') {
    return (
      <Dialog title={`${label}のアレルギーの記録を取り消す：${target}`} onCancel={onCancel}>
        <WhoFrame who={who} />
        <DialogBody label="取り消す記録と理由">
          <p>
            {dialog.entry.cause}　症状：{dialog.entry.symptom ?? '記録なし'}
          </p>
          <TextArea label="取り消す理由（必須）" fill value={reason} readOnly={locked} onChange={(e) => setReason(e.target.value)} />
        </DialogBody>
        {notes('取り消す')}
        <DialogActions
          cancel={cancel}
          action={
            <Button variant="heavy" disabled={busy || reason.trim() === ''} busy={sending} busyText="記録しています…" onClick={() => onRun(() => retractEntry(who.patientId, true, dialog.entry.entryId, dialog.entry.versionId, reason), '取り消しました。')}>
              取り消す
            </Button>
          }
        />
      </Dialog>
    )
  }
  return (
    <Dialog title={`${label}のアレルギー「なし（確認済み）」を記録する：${target}`} onCancel={onCancel} initialFocus={first}>
      <WhoFrame who={who} />
      <DialogBody label="確かめることと出どころ">
        <p>{label}のアレルギーがないことを確かめたときだけ記録してください。</p>
        <SourceSelect value={source} onChange={setSource} sources={allergySources} locked={locked} />
      </DialogBody>
      {notes('なし（確認済み）を記録する')}
      <DialogActions
        cancel={cancel}
        action={
          <Button variant="primary" disabled={busy || source === ''} busy={sending} busyText="記録しています…" onClick={() => onRun(() => confirmNone(who.patientId, { category: dialog.category }, dialog.stateEventId, source), `${label}のアレルギー「なし（確認済み）」を記録しました。`)}>
            なし（確認済み）を記録する
          </Button>
        }
      />
    </Dialog>
  )
}

// ---------- 節K2：既往歴・他院の処方薬 ----------

type MedForm = { conditionName: string; period: string; note: string; drugName: string; dosage: string; prescriberKind: '' | 'institution' | 'otc_supplement'; prescriberName: string; source: string }

const emptyForm: MedForm = { conditionName: '', period: '', note: '', drugName: '', dosage: '', prescriberKind: '', prescriberName: '', source: '' }

function formOf(e: MedicalEntry): MedForm {
  return {
    conditionName: e.conditionName ?? '',
    period: e.period ?? '',
    note: e.note ?? '',
    drugName: e.drugName ?? '',
    dosage: e.dosage ?? '',
    prescriberKind: e.prescriber?.kind ?? '',
    prescriberName: e.prescriber?.name ?? '',
    source: e.source,
  }
}

const sameForm = (a: MedForm, b: MedForm) => (Object.keys(emptyForm) as (keyof MedForm)[]).every((k) => a[k] === b[k])

const opt = (v: string) => (v.trim() === '' ? null : v)

function bodyOf(section: MedicalSection, f: MedForm): Record<string, unknown> {
  return section === 'medical_history'
    ? { conditionName: f.conditionName, period: opt(f.period), note: opt(f.note), source: f.source }
    : {
        drugName: f.drugName,
        dosage: opt(f.dosage),
        prescriber: f.prescriberKind === 'institution' ? { kind: 'institution', name: f.prescriberName } : { kind: 'otc_supplement' },
        source: f.source,
      }
}

function formReady(section: MedicalSection, f: MedForm): boolean {
  if (f.source === '') return false
  if (section === 'medical_history') return f.conditionName.trim() !== ''
  return f.drugName.trim() !== '' && f.prescriberKind !== '' && (f.prescriberKind !== 'institution' || f.prescriberName.trim() !== '')
}

function MedFormFields({ section, form, setForm, locked }: { section: MedicalSection; form: MedForm; setForm: (f: MedForm) => void; /** 送っている・確かめている間は変えられない。 */ locked: boolean }) {
  // 記録の段と直す段は同時に出る。組の名前が同じだと、ブラウザが2つの段の選びを1つの組とみなし、片方の選びが表示から消える
  const prescriber = useId()
  const set = (k: keyof MedForm) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value })
  const source = <SourceSelect value={form.source} onChange={(v) => setForm({ ...form, source: v })} sources={medicalSources} locked={locked} />
  return section === 'medical_history' ? (
    <>
      <TextField label="病名（必須）" value={form.conditionName} readOnly={locked} onChange={set('conditionName')} />
      <TextField label="時期" value={form.period} readOnly={locked} onChange={set('period')} />
      <TextField label="補足" value={form.note} readOnly={locked} onChange={set('note')} />
      {source}
    </>
  ) : (
    <>
      <TextField label="薬の名前（必須）" value={form.drugName} readOnly={locked} onChange={set('drugName')} />
      <TextField label="用法・用量" value={form.dosage} readOnly={locked} onChange={set('dosage')} />
      <Choices legend="処方元（必須）">
        <Choice>
          <input type="radio" name={prescriber} disabled={locked} checked={form.prescriberKind === 'institution'} onChange={() => setForm({ ...form, prescriberKind: 'institution' })} />
          医療機関
        </Choice>
        <Choice>
          <input type="radio" name={prescriber} disabled={locked} checked={form.prescriberKind === 'otc_supplement'} onChange={() => setForm({ ...form, prescriberKind: 'otc_supplement', prescriberName: '' })} />
          市販薬・サプリメント
        </Choice>
        {form.prescriberKind === 'institution' && <TextField label="医療機関の名前（必須）" value={form.prescriberName} readOnly={locked} onChange={set('prescriberName')} />}
      </Choices>
      {source}
    </>
  )
}

function entryText(section: MedicalSection, e: MedicalEntry): string {
  if (section === 'medical_history') return [e.conditionName, e.period, e.note === null ? null : `補足：${e.note}`].filter((x) => x !== null).join('　')
  const prescriber = e.prescriber?.kind === 'institution' ? `処方元：${e.prescriber.name ?? ''}` : '処方元：市販薬・サプリメント'
  return [e.drugName, e.dosage, prescriber].filter((x) => x !== null).join('　')
}

type MedDialog =
  | { kind: 'correct'; section: MedicalSection; entry: MedicalEntry; form: MedForm }
  | { kind: 'retract'; section: MedicalSection; entry: MedicalEntry }
  | { kind: 'discontinue'; entry: MedicalEntry }
  | { kind: 'none'; section: MedicalSection; stateEventId: string | null }

const medDialogKey = (d: MedDialog) => (d.kind === 'none' ? `none:${d.section}` : `${d.kind}:${d.entry.entryId}`)
const allEntries = (data: MedicalBackground) => [...data.medicalHistory.entries, ...data.outsideMedications.entries, ...data.outsideMedications.discontinuedEntries]
/** 読み直した内容でも、そのダイアログを開けるか（件がある・服用中である・「なし」は件がない）。 */
function medDialogAlive(data: MedicalBackground, d: MedDialog): boolean {
  if (d.kind === 'none') return (d.section === 'medical_history' ? data.medicalHistory : data.outsideMedications).entries.length === 0
  return (d.kind === 'discontinue' ? data.outsideMedications.entries : allEntries(data)).some((e) => e.entryId === d.entry.entryId)
}
const entryName = (e: MedicalEntry) => e.conditionName ?? e.drugName ?? ''

const sectionLabels: Record<MedicalSection, string> = { medical_history: '既往歴', outside_medication: '他院の処方薬' }


export function MedicalSectionView({
  who,
  view,
  hidden,
  onWritten,
  onReread,
  onUnauthorized,
  collapsible = false,
  onEditingChange,
  onInputChange,
  blockedReason,
}: {
  who: Who
  view: ReadView<MedicalBackground>
  /** 管理栄養士など、既往歴・他院の処方薬を見られない職種（読む口を呼ばない）。 */
  hidden: boolean
  onWritten: () => void
  onReread: () => void
  onUnauthorized: () => void
  collapsible?: boolean
  /** 記録・訂正の段を開いているか（節K1 と同じ）。 */
  onEditingChange?: (editing: boolean) => void
  /** 段に、記録していない入力があるか（節K1 と同じ）。 */
  onInputChange?: (input: BackgroundInput) => void
  /** 今は記録・変更させない理由（節K1 と同じ）。 */
  blockedReason?: string
}) {
  const canRecord = useHasPermission('allergy.record')
  const writable = canRecord && blockedReason === undefined
  const [collapsed, setCollapsed] = useState(false)
  const [adding, setAdding] = useState<{ section: MedicalSection; form: MedForm; requestId: string } | null>(null)
  /** sentAs：節K1 と同じ。 */
  const [editing, setEditing] = useState<{ section: MedicalSection; entry: MedicalEntry; form: MedForm; sentAs?: MedDialog } | null>(null)
  const [dialog, setDialog] = useState<MedDialog | null>(null)
  const [history, setHistory] = useState<readonly HistoryItem[] | 'loading' | 'failed' | null>(null)
  const [lost, setLost] = useState<readonly string[]>([])
  const showHistory = async () => {
    setHistory('loading')
    try {
      const r = await readBackground('medical-background', who.patientId, who.accessReason, { history: true }, parseMedical)
      setHistory(r.ok && r.value.patientId === who.patientId ? (r.value.history ?? []) : 'failed')
    } catch (e) {
      if (e instanceof UnauthorizedError) onUnauthorized()
      setHistory('failed')
    }
  }
  // ［畳む］・別のタブで見えない間も、書きかけは残っているので数える。直している件がもうないときは節K1 と同じ
  const addingInput = adding !== null && !sameForm(adding.form, emptyForm)
  const editingChanged = editing !== null && !sameForm(editing.form, formOf(editing.entry))
  const editingGone = editing !== null && view.phase === 'ok' && !allEntries(view.data).some((e) => e.entryId === editing.entry.entryId)
  const editingInput = editingChanged && !editingGone
  const { busy, lockOf, dialogSending, dialogUnclear, inputMark, notice, dialogProblem, initialInputs, noticeRef, kept, dropKept, run, openForm, openDialog } = useRecording<MedDialog>({
    open: { adding: adding !== null, editing: editing !== null },
    input: { adding: addingInput, editing: editingInput },
    losing: lost.length > 0 || (editingGone && editingChanged),
    dialog,
    setDialog,
    keyOf: medDialogKey,
    view,
    onWritten,
    onRecorded: () => {
      if (history !== null) void showHistory()
    },
    onUnauthorized,
  })
  useReportUnsaved(onInputChange, inputMark, 'none')
  // 節K1 と同じ
  if (view.phase === 'ok' && dialog === null && !busy) {
    const dead = [...kept.values()].filter(({ dialog: d }) => !medDialogAlive(view.data, d))
    if (editingGone || dead.length > 0) {
      const lines = [
        ...(editingGone && editingChanged && editing !== null ? [lostCorrection(entryName(editing.entry), `${bodyText(editing.section, editing.form)}　出どころ：${sourceLabels[editing.form.source] ?? '選んでいません'}`)] : []),
        ...dead.flatMap(({ dialog: d, inputs, unclear }) => {
          if (d.kind === 'none') return unclear ? [lostNone(sectionLabels[d.section])] : []
          if (unclear) return [d.kind === 'retract' ? lostUnclear(entryName(d.entry), '取り消し', `理由 ${inputs.reason}`) : lostUnclear(entryName(d.entry), '服用終了', `終了の時期 ${inputs.ended.trim() === '' ? '記録なし' : inputs.ended}`)]
          if (d.kind === 'retract') return [`「${entryName(d.entry)}」の取り消しの理由に入れた内容は、記録していません：${inputs.reason}`]
          return d.kind === 'discontinue' && inputs.ended.trim() !== '' ? [`「${entryName(d.entry)}」の服用終了の時期に入れた内容は、記録していません：${inputs.ended}`] : []
        }),
      ]
      if (lines.length > 0) setLost([...lost, ...lines])
      if (editingGone) setEditing(null)
      dropKept(dead.map(({ dialog: d }) => medDialogKey(d)))
    }
  }
  const addingLock = lockOf('adding')
  const editingLock = lockOf('editing')

  const formOpen = adding !== null || editing !== null
  useEffect(() => {
    onEditingChange?.(formOpen)
    // 節が消えたら（別の患者・別の画面）、開いていたことを残さない
    return () => onEditingChange?.(false)
  }, [formOpen, onEditingChange])

  if (hidden) {
    return (
      <Panel title="既往歴・他院の処方薬：この職種では表示しない" headingId="medical-title">
        {null}
      </Panel>
    )
  }

  const sectionBlock = (section: MedicalSection, s: MedicalSectionState): ReactNode => {
    const outside = section === 'outside_medication'
    const statusText =
      s.status === 'present' || s.status === 'active_present'
        ? `${outside ? '服用中あり' : 'あり'}（${s.entries.length}件）`
        : s.status === 'none_confirmed'
          ? 'なし（確認済み）'
          : outside && s.discontinuedEntries.length > 0
            ? '未確認（服用中の薬の記録はありません。服用終了の薬だけがあります）'
            : '未確認（記録がありません）'
    const entryRow = (e: MedicalEntry, discontinued: boolean) =>
      editing !== null && editing.entry.entryId === e.entryId ? (
        <li key={e.entryId} className={styles.form}>
          <MedFormFields section={section} form={editing.form} setForm={(f) => setEditing({ ...editing, form: f })} locked={editingLock !== null} />
          <Button disabled={!formReady(section, editing.form)} onClick={() => openDialog(editingLock === 'unclear' && editing.sentAs !== undefined ? editing.sentAs : { kind: 'correct', section, entry: e, form: editing.form })}>
            訂正を確かめる
          </Button>
          <Button disabled={editingLock === 'sending'} onClick={() => setEditing(null)}>
            やめる
          </Button>
          <FormLockText lock={editingLock} button="訂正を確かめる" />
        </li>
      ) : (
        <li key={e.entryId} className={styles.entry}>
          <span>
            {discontinued && <strong>服用終了　</strong>}
            {entryText(section, e)}　出どころ：{sourceLabels[e.source] ?? e.source}
            {discontinued
              ? `　終了の時期：${e.endedPeriod ?? '記録なし'}（記録 ${e.discontinuedOn === null ? '' : formatDate(e.discontinuedOn)} ${e.discontinuedBy === null ? '' : staffName(e.discontinuedBy)}）`
              : e.lastCheckedOn !== null && `　最終確認 ${formatDate(e.lastCheckedOn)}`}
          </span>
          {writable && (
            <EntryActions onRetract={() => openDialog({ kind: 'retract', section, entry: e })}>
              {!discontinued && (
                <Button disabled={busy} onClick={() => void run(() => reconfirmEntry(who.patientId, e.entryId, e.versionId), `「${(outside ? e.drugName : e.conditionName) ?? ''}」の「変わりない」を記録しました。`, () => undefined)}>
                  変わりない
                </Button>
              )}
              <Button onClick={() => openForm('editing', editingInput && editing !== null ? `「${entryName(editing.entry)}」を直している` : null, () => setEditing({ section, entry: e, form: formOf(e) }))}>
                直す
              </Button>
              {outside && !discontinued && (
                <Button onClick={() => openDialog({ kind: 'discontinue', entry: e })}>
                  服用終了にする
                </Button>
              )}
            </EntryActions>
          )}
        </li>
      )
    return (
      <div className={styles.block}>
        <h3 className={styles.subtitle}>
          {sectionLabels[section]}　状態：{statusText}
        </h3>
        {s.noneConfirmation !== null && (
          <p className={styles.text}>
            <NoneLine none={s.noneConfirmation} withLastChecked />
            {writable && (
              <Button disabled={busy} onClick={() => void run(() => reconfirmNone(who.patientId, section, s.stateEventId), `${sectionLabels[section]}の「なし（確認済み）」を変わりないと記録しました。`, () => undefined)}>
                変わりない
              </Button>
            )}
          </p>
        )}
        {s.entries.length > 0 && (
          <>
            {outside && <h4 className={styles.subtitle}>服用中</h4>}
            <ul className={styles.entries}>{s.entries.map((e) => entryRow(e, false))}</ul>
          </>
        )}
        {outside && s.discontinuedEntries.length > 0 && (
          <>
            <h4 className={styles.subtitle}>服用終了（{s.discontinuedEntries.length}件）</h4>
            <ul className={styles.entries}>{s.discontinuedEntries.map((e) => entryRow(e, true))}</ul>
          </>
        )}
        {adding !== null && adding.section === section && (
          <div className={styles.form}>
            <h4 className={styles.subtitle}>
              {outside ? '他院の薬を記録する' : '既往を記録する'}：{who.name}（患者ID {formatPatientNumber(who.patientNumber)}）
            </h4>
            <MedFormFields section={section} form={adding.form} setForm={(f) => setAdding({ ...adding, form: f })} locked={addingLock !== null} />
            <Button variant="primary"
              disabled={busy || !formReady(section, adding.form)}
              busy={addingLock === 'sending'}
              busyText="記録しています…"
              onClick={() =>
                void run(
                  () => createMedical(who.patientId, section, adding.requestId, bodyOf(section, adding.form) as never),
                  `${sectionLabels[section]}を記録しました。`,
                  () => setAdding((cur) => (cur?.requestId === adding.requestId ? null : cur)),
                  { form: 'adding', renew: () => setAdding((cur) => (cur === null ? cur : { ...cur, requestId: newRequestId() })) },
                )
              }
            >
              記録する
            </Button>
            <Button disabled={addingLock === 'sending'} onClick={() => setAdding(null)}>
              やめる
            </Button>
            <FormLockText lock={addingLock} button="記録する" />
          </div>
        )}
        {writable && (
          <div className={styles.apart}>
            <Button onClick={() => openForm('adding', addingInput && adding !== null ? `${adding.section === 'outside_medication' ? '他院の薬' : '既往'}を記録する` : null, () => setAdding({ section, form: emptyForm, requestId: newRequestId() }))}>
              {outside ? '＋他院の薬を記録する' : '＋既往を記録する'}
            </Button>
            {s.entries.length === 0 && (
              <>
                <Button onClick={() => openDialog({ kind: 'none', section, stateEventId: s.stateEventId })}>
                  {s.noneConfirmation !== null ? 'なし（確認済み）を記録し直す' : 'なし（確認済み）を記録する'}
                </Button>
              </>
            )}
          </div>
        )}
      </div>
    )
  }

  return (
    <ZeroLook>
      <Panel title="既往歴・他院の処方薬" headingId="medical-title" titleNote={<SectionWho who={who} readAt={view.phase === 'ok' ? hhmm(view.readAt) : null} />}>
        {blockedReason !== undefined && canRecord && view.phase !== 'off' && <p className={styles.text}>{blockedReason}</p>}
        {notice !== null && (
          <div ref={noticeRef} tabIndex={-1} className={styles.focusable}>
            <Notice kind={notice.kind}>{noticeText(notice.text, lost)}</Notice>
          </div>
        )}
        <LostInputs lines={lost} headingId="medical-title" onClose={() => setLost([])} />
        {view.phase !== 'ok' ? (
          view.phase === 'off' ? null : <Unreadable title="既往歴・他院の処方薬" view={view} onReread={onReread} />
        ) : collapsible && collapsed ? (
          <p>
            {medicalStatusLine(view.data)}　（{hhmm(view.readAt)} 時点）
            <Button onClick={() => setCollapsed(false)}>
              開く
            </Button>
          </p>
        ) : (
          <>
            {collapsible && (
              <Button onClick={() => setCollapsed(true)}>
                畳む
              </Button>
            )}
            {sectionBlock('medical_history', view.data.medicalHistory)}
            {sectionBlock('outside_medication', view.data.outsideMedications)}
            <div className={styles.footer}>
              <Button variant="quiet" onClick={() => (history === null ? void showHistory() : setHistory(null))}>
                {history === null ? '履歴を表示' : '履歴を閉じる'}
              </Button>
            </div>
            {history === 'loading' && <p role="status">履歴を読み込んでいます…</p>}
            {history === 'failed' && <Notice kind="error">履歴を読み込めませんでした（記録がないのではありません）。</Notice>}
            {Array.isArray(history) && <HistoryList items={history} groupLabel={(g) => sectionLabels[g as MedicalSection] ?? g} />}
          </>
        )}
        {dialog !== null && (
          <MedDialogView
            key={medDialogKey(dialog)}
            who={who}
            dialog={dialog}
            initial={initialInputs}
            busy={busy}
            sending={dialogSending}
            unclear={dialogUnclear}
            problem={dialogProblem}
            onCancel={() => setDialog(null)}
            onRun={(op, done, inputs) => {
              if (dialog.kind === 'correct') setEditing((cur) => (cur === null ? cur : { ...cur, sentAs: dialog }))
              void run(
                op,
                done,
                () => {
                  setDialog(null)
                  // 別の件を取り消した・「なし」を記録したときに、直している途中の件を閉じない
                  setEditing((cur) => (cur !== null && dialog.kind !== 'none' && cur.entry.entryId === dialog.entry.entryId ? null : cur))
                },
                { dialog: { dialog, inputs }, form: dialog.kind === 'correct' ? 'editing' : undefined },
              )
            }}
          />
        )}
      </Panel>
    </ZeroLook>
  )
}

function MedDialogView({
  who,
  dialog,
  initial,
  busy,
  sending,
  unclear,
  problem,
  onCancel: cancelDialog,
  onRun: runWith,
}: {
  who: Who
  dialog: MedDialog
  initial: DialogInputs
  busy: boolean
  /** このダイアログから送って、応答を待っている。入力を変えられず、閉じられない（待つ間に書いたものが消えないように。#1492）。 */
  sending: boolean
  /** 記録できたか分からない。閉じられるが、入力は変えられず、同じ内容で送り直す。 */
  unclear: boolean
  /** 送ったが、記録できなかった・記録できたか分からない知らせ。 */
  problem: string | null
  onCancel: () => void
  onRun: (op: () => Promise<ApiResult<WriteMeta>>, done: string, inputs: DialogInputs) => void
}) {
  const onCancel = sending ? undefined : cancelDialog
  const locked = sending || unclear
  /** 失敗の知らせと、入力を止めているわけ。button：送り直すボタンの名前。 */
  const notes = (button: string) => (
    <>
      {problem !== null && <Notice kind="error">{problem}</Notice>}
      <FormLockText lock={unclear ? 'unclear' : null} button={button} />
    </>
  )
  const [reason, setReason] = useState(initial.reason)
  const [ended, setEnded] = useState(initial.ended)
  const [source, setSource] = useState(initial.source)
  const onRun = (op: () => Promise<ApiResult<WriteMeta>>, done: string) => runWith(op, done, { reason, ended, source })
  const target = `${who.name}（患者ID ${formatPatientNumber(who.patientNumber)}）`
  const actions = (label: string, disabled: boolean, op: () => Promise<ApiResult<WriteMeta>>, done: string, danger = false) => (
    <>
      {notes(label)}
      <DialogActions
        cancel={
          <Button disabled={sending} onClick={onCancel}>
            やめる
          </Button>
        }
        action={
          <Button variant={danger ? 'heavy' : 'primary'} disabled={busy || disabled} busy={sending} busyText="記録しています…" onClick={() => onRun(op, done)}>
            {label}
          </Button>
        }
      />
    </>
  )
  switch (dialog.kind) {
    case 'correct':
      return (
        <Dialog title={`${sectionLabels[dialog.section]}を訂正する：${target}`} onCancel={onCancel}>
          <WhoFrame who={who} />
          <DialogBody label="訂正の前と後">
            <p>前：{entryText(dialog.section, dialog.entry)}　出どころ：{sourceLabels[dialog.entry.source]}</p>
            <p>後：{bodyText(dialog.section, dialog.form)}　出どころ：{sourceLabels[dialog.form.source]}</p>
          </DialogBody>
          {actions('訂正する', false, () => correctEntry(who.patientId, false, dialog.entry.entryId, dialog.entry.versionId, { section: dialog.section, ...bodyOf(dialog.section, dialog.form) }), '訂正しました。')}
        </Dialog>
      )
    case 'retract':
      return (
        <Dialog title={`${sectionLabels[dialog.section]}の記録を取り消す：${target}`} onCancel={onCancel}>
          <WhoFrame who={who} />
          <DialogBody label="取り消す記録と理由">
            <p>{entryText(dialog.section, dialog.entry)}</p>
            <TextArea label="取り消す理由（必須）" fill value={reason} readOnly={locked} onChange={(e) => setReason(e.target.value)} />
          </DialogBody>
          {actions('取り消す', reason.trim() === '', () => retractEntry(who.patientId, false, dialog.entry.entryId, dialog.entry.versionId, reason), '取り消しました。', true)}
        </Dialog>
      )
    case 'discontinue':
      return (
        <Dialog title={`他院の薬を服用終了にする：${target}`} onCancel={onCancel}>
          <WhoFrame who={who} />
          <DialogBody label="終了にする薬と時期">
            <p>{entryText('outside_medication', dialog.entry)}</p>
            <p>服用終了にすると、服用中に戻せません。誤ったときは取り消して、服用中の薬として記録し直してください。</p>
            <TextField label="服用終了の時期（任意。例：2026年11月）" value={ended} readOnly={locked} onChange={(e) => setEnded(e.target.value)} />
          </DialogBody>
          {actions('服用終了にする', false, () => discontinueEntry(who.patientId, dialog.entry.entryId, dialog.entry.versionId, opt(ended)), '服用終了にしました。')}
        </Dialog>
      )
    case 'none':
      return (
        <Dialog title={`${sectionLabels[dialog.section]}「なし（確認済み）」を記録する：${target}`} onCancel={onCancel}>
          <WhoFrame who={who} />
          <DialogBody label="確かめることと出どころ">
            <p>{dialog.section === 'medical_history' ? '既往歴がないこと' : '他院で処方された薬・市販薬を服用していないこと'}を確かめたときだけ記録してください。</p>
            <SourceSelect value={source} onChange={setSource} sources={medicalSources} locked={locked} />
          </DialogBody>
          {actions('なし（確認済み）を記録する', source === '', () => confirmNone(who.patientId, { section: dialog.section }, dialog.stateEventId, source), '「なし（確認済み）」を記録しました。')}
        </Dialog>
      )
  }
}

function bodyText(section: MedicalSection, f: MedForm): string {
  if (section === 'medical_history') return [f.conditionName, opt(f.period), opt(f.note) === null ? null : `補足：${f.note}`].filter((x) => x !== null).join('　')
  return [f.drugName, opt(f.dosage), f.prescriberKind === 'institution' ? `処方元：${f.prescriberName}` : '処方元：市販薬・サプリメント'].filter((x) => x !== null).join('　')
}
