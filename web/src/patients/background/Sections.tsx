// 画面Cの節K1（アレルギー）・節K2（既往歴・他院の処方薬）と、確かめのダイアログK3（docs/specs/patient-background.md 13.4〜13.9節）。
// 状態は文字のラベルで出し、「未確認」には「（記録がありません）」を添える。見える範囲の外の分類は「この職種では表示しない」とだけ出す。
// 読み込み中・読み込めなかった・3分を超えて読み直せていないときは、分類の行・件・「なし」・操作を出さない（13.9）。
// 操作の出し分けは表示の補助で、許可はサーバーが決める。書き込みの応答（2xx・409）の後は R3 で読み直す。409 のときは入力を残す（13.7）。
import { useEffect, useRef, useState, type ReactNode } from 'react'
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

/** 書き込みの結果を職員に見せる文にする（13.7節）。null は成功。 */
function conflictText(type: string, status: number): string {
  switch (type) {
    case 'version-conflict':
      return 'ほかの職員か別の画面で、先に記録が変わりました。最新の内容を読み直しました。入力は残してあります。確かめてからもう一度操作してください。'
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
      return 'この記録は既に別の内容で受け付けています。最新の内容を確かめてから、もう一度入力してください。'
    case 'patient-mismatch':
      return '開いている患者と違う患者への記録として拒まれました。何も記録していません。患者を確かめてください。'
    case 'commit-outcome-unknown':
      return '記録できたかどうか分かりません。もう一度同じ操作をすると、二重には記録されません。'
    default:
      return status === 400 ? '入力を確かめてください。' : '記録できませんでした。時間をおいてもう一度操作してください。'
  }
}

/** unclear：記録できたか分からない（通信の失敗・サーバーの失敗）。 */
type Outcome = { ok: true } | { ok: false; message: string; errors: Record<string, string>; conflict: boolean; unclear: boolean }

/** 確かめのダイアログの入力（取り消しの理由・服用終了の時期・「なし」の出どころ）。409 でダイアログを閉じても残す（13.7節）。 */
export type DialogInputs = { readonly reason: string; readonly ended: string; readonly source: string }
const noInputs: DialogInputs = { reason: '', ended: '', source: '' }

/** 409 で閉じたダイアログの入力を、同じ操作の対象（件・分類）のダイアログを開き直したときに戻すための鍵。 */
type Kept = { readonly key: string; readonly inputs: DialogInputs }

/** 節の段：新しく記録する段（adding）と、1件を直す段（editing）。 */
type FormKind = 'adding' | 'editing'

/** held：書きかけが残っている段。その段が片付いたら（記録した・やめた・入力を消した）、事実と合わなくなるので捨てる（UI-4-7）。 */
type SectionMessage = { kind: 'done' | 'error'; text: string; focus?: boolean; held?: FormKind }

/** 書きかけの段があるのに、同じ種類の別の段を開こうとした。段は1つなので、開くと書きかけが消える（#1386、HZ-110）。 */
const heldInput = (held: FormKind, what: string): SectionMessage => ({ kind: 'error', text: `${what}途中の入力が残っているので、開いていません。記録するか［やめる］を押してから、もう一度押してください。`, held })

/**
 * 送ったが、記録できたか分からない段（送っている間を含む）。段を片付けるか、受け付けられた・断られた（409）と分かるまで残す。
 * 400 などで断られても、その前の送信の結果が分からないままなら残す（呼ぶ側が前の値に戻す）。
 */
function useUnclearForms(open: Readonly<Record<FormKind, boolean>>) {
  const [unclear, setUnclear] = useState<Readonly<Record<FormKind, boolean>>>({ adding: false, editing: false })
  if ((unclear.adding && !open.adding) || (unclear.editing && !open.editing)) setUnclear({ adding: unclear.adding && open.adding, editing: unclear.editing && open.editing })
  const markUnclear = (form: FormKind, value: boolean) => setUnclear((u) => (u[form] === value ? u : { ...u, [form]: value }))
  /** 段の書きかけの印（枠の、離れる前の確かめの文に使う）。 */
  const inputOf = (input: Readonly<Record<FormKind, boolean>>): BackgroundInput =>
    (unclear.adding && input.adding) || (unclear.editing && input.editing) ? 'unclear' : input.adding || input.editing ? 'input' : 'none'
  return { unclear, markUnclear, inputOf }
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
    return { ok: false, message: conflictText(r.problem.type, r.problem.status), errors: r.problem.errors, conflict: r.problem.status === 409, unclear: r.problem.status >= 500 }
  } catch (e) {
    if (e instanceof UnauthorizedError) {
      onUnauthorized()
      return { ok: false, message: '', errors: {}, conflict: false, unclear: false }
    }
    if (e instanceof ForbiddenError) return { ok: false, message: 'この操作をする権限がありません。', errors: {}, conflict: false, unclear: false }
    if (e instanceof NetworkError) return { ok: false, message: '記録できたかどうか分かりません。通信を確かめて、もう一度同じ操作をしてください（二重には記録されません）。', errors: {}, conflict: false, unclear: true }
    return { ok: false, message: '記録できませんでした。時間をおいてもう一度操作してください。', errors: {}, conflict: false, unclear: true }
  }
}

function SourceSelect({ value, onChange, sources }: { value: string; onChange: (v: string) => void; sources: readonly string[] }) {
  return (
    <SelectField label="出どころ（必須）" value={value} onChange={(e) => onChange(e.target.value)}>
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
  const [editing, setEditing] = useState<{ category: Category; entry: AllergyEntry; cause: string; symptom: string } | null>(null)
  const [dialog, setDialog] = useState<AllergyDialog | null>(null)
  const [kept, setKept] = useState<Kept | null>(null)
  const addingInput = adding !== null && (adding.cause !== '' || adding.symptom !== '')
  // 直している件が、読み直した内容にもうない（ほかの職員が取り消した）ときは、段が出ず、書きかけに戻る道がないので数えない
  const editingInput =
    editing !== null &&
    (editing.cause !== editing.entry.cause || editing.symptom !== (editing.entry.symptom ?? '')) &&
    (view.phase !== 'ok' || view.data.categories.some((c) => c.entries.some((e) => e.entryId === editing.entry.entryId)))
  const { unclear, markUnclear, inputOf } = useUnclearForms({ adding: adding !== null, editing: editing !== null })
  useReportUnsaved(onInputChange, inputOf({ adding: addingInput, editing: editingInput }), 'none')
  const [message, setMessage] = useState<SectionMessage | null>(null)
  if (message?.held !== undefined && !(message.held === 'adding' ? addingInput : editingInput)) setMessage(null)
  const { noticeRef, markOrigin, markResult } = useNoticeInSight(message, dialog !== null, adding !== null || editing !== null, view)
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [busy, setBusy] = useState(false)
  const [history, setHistory] = useState<readonly HistoryItem[] | 'loading' | 'failed' | null>(null)

  /** fromDialog：確かめのダイアログから送ったときの、ダイアログの鍵と入力。409 ならダイアログを閉じて入力を残す（13.7節）。form：その段の入力を送るとき。 */
  const run = async (op: () => Promise<ApiResult<WriteMeta>>, done: string, after: () => void, fromDialog?: Kept, form?: FormKind) => {
    if (busy) return
    if (fromDialog === undefined) markOrigin()
    setBusy(true)
    setMessage(null)
    const before = form !== undefined && unclear[form]
    if (form !== undefined) markUnclear(form, true)
    const r = await send(op, onUnauthorized)
    if (form !== undefined) markUnclear(form, !r.ok && !r.conflict && (r.unclear || before))
    markResult()
    setBusy(false)
    onWritten()
    if (r.ok) {
      setErrors({})
      setKept(null)
      setMessage({ kind: 'done', text: done })
      after()
      if (history !== null) void showHistory()
    } else if (r.message !== '') {
      setErrors(r.errors)
      if (r.conflict && fromDialog !== undefined) {
        // ダイアログは開いたときの版を持つので、開いたままにすると同じ古い版で送り直して必ず 409 になり、知らせもダイアログの裏に隠れる。
        // 閉じて、読み直した最新の内容の上に知らせを出し、入力は開き直したときに戻す。訂正の入力（編集の段）は閉じずに残す。
        setDialog(null)
        setKept(fromDialog)
        setMessage({ kind: 'error', text: r.message, focus: true })
      } else {
        setMessage({ kind: 'error', text: r.message })
      }
    }
  }

  const formOpen = adding !== null || editing !== null
  useEffect(() => {
    onEditingChange?.(formOpen)
    // 節が消えたら（別の患者・別の画面）、開いていたことを残さない
    return () => onEditingChange?.(false)
  }, [formOpen, onEditingChange])

  /** 記録・訂正の段を開く。書きかけの段が消えるなら、開かずに知らせる。 */
  const openForm = (kind: FormKind, held: string | null, open: () => void) => {
    if (held === null) {
      markUnclear(kind, false)
      return open()
    }
    markOrigin()
    setMessage(heldInput(kind, held))
  }
  const openDialog = (d: AllergyDialog) => {
    markOrigin()
    setDialog(d)
  }
  const initialOf = (d: AllergyDialog): DialogInputs => (kept !== null && kept.key === allergyDialogKey(d) ? kept.inputs : noInputs)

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

  return (
    <ZeroLook>
      <Panel title="アレルギー" headingId="allergy-title" headingRef={headingRef} titleNote={<SectionWho who={who} readAt={view.phase === 'ok' ? hhmm(view.readAt) : null} />}>
        {blockedReason !== undefined && (canRecord || canFood) && view.phase !== 'off' && <p className={styles.text}>{blockedReason}</p>}
        {message !== null && (
          <div ref={noticeRef} tabIndex={-1} className={styles.focusable}>
            <Notice kind={message.kind}>{message.text}</Notice>
          </div>
        )}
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
                              <TextField label="原因（必須）" value={editing.cause} onChange={(ev) => setEditing({ ...editing, cause: ev.target.value })} />
                              <TextField label="症状" value={editing.symptom} onChange={(ev) => setEditing({ ...editing, symptom: ev.target.value })} />
                              <div className={styles.actions}>
                                <Button variant="primary" disabled={editing.cause.trim() === ''} onClick={() => openDialog({ kind: 'correct', category: editing.category, entry: e, cause: editing.cause, symptom: editing.symptom })}>
                                  訂正を確かめる
                                </Button>
                                <Button onClick={() => setEditing(null)}>やめる</Button>
                              </div>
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
                            <TextField label="原因（必須）" value={adding.cause} error={errors.cause} onChange={(ev) => setAdding({ ...adding, cause: ev.target.value })} />
                            <TextField label="症状" value={adding.symptom} onChange={(ev) => setAdding({ ...adding, symptom: ev.target.value })} />
                            {adding.cause.trim() === '' && <p className={styles.hint}>原因を入れると記録できます。</p>}
                            <div className={styles.actions}>
                              <Button
                                variant="primary"
                                disabled={busy || adding.cause.trim() === ''}
                                onClick={() =>
                                  void run(
                                    () => createAllergy(who.patientId, adding.requestId, { category, cause: adding.cause, symptom: adding.symptom.trim() === '' ? null : adding.symptom }),
                                    `${categoryLabels[category]}のアレルギーを記録しました。`,
                                    () => setAdding(null),
                                    undefined,
                                    'adding',
                                  )
                                }
                              >
                                記録する
                              </Button>
                              <Button onClick={() => setAdding(null)}>やめる</Button>
                            </div>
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
            initial={initialOf(dialog)}
            busy={busy}
            onCancel={() => setDialog(null)}
            onRun={(op, done, inputs) =>
              void run(
                op,
                done,
                () => {
                  setDialog(null)
                  // 別の件を取り消した・「なし」を記録したときに、直している途中の件を閉じない
                  setEditing((cur) => (cur !== null && dialog.kind !== 'none' && cur.entry.entryId === dialog.entry.entryId ? null : cur))
                },
                { key: allergyDialogKey(dialog), inputs },
                dialog.kind === 'correct' ? 'editing' : undefined,
              )
            }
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
  onCancel,
  onRun: runWith,
}: {
  who: Who
  dialog: AllergyDialog
  initial: DialogInputs
  busy: boolean
  onCancel: () => void
  onRun: (op: () => Promise<ApiResult<WriteMeta>>, done: string, inputs: DialogInputs) => void
}) {
  const [reason, setReason] = useState(initial.reason)
  const [source, setSource] = useState(initial.source)
  const onRun = (op: () => Promise<ApiResult<WriteMeta>>, done: string) => runWith(op, done, { reason, ended: '', source })
  const first = useRef<HTMLButtonElement>(null)
  const target = `${who.name}（患者ID ${formatPatientNumber(who.patientNumber)}）`
  const label = categoryLabels[dialog.category]
  const cancel = (
    <Button ref={first} onClick={onCancel}>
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
        <DialogActions
          cancel={cancel}
          action={
            <Button
              variant="primary"
              disabled={busy}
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
          <TextArea label="取り消す理由（必須）" fill value={reason} onChange={(e) => setReason(e.target.value)} />
        </DialogBody>
        <DialogActions
          cancel={cancel}
          action={
            <Button variant="heavy" disabled={busy || reason.trim() === ''} onClick={() => onRun(() => retractEntry(who.patientId, true, dialog.entry.entryId, dialog.entry.versionId, reason), '取り消しました。')}>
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
        <SourceSelect value={source} onChange={setSource} sources={allergySources} />
      </DialogBody>
      <DialogActions
        cancel={cancel}
        action={
          <Button variant="primary" disabled={busy || source === ''} onClick={() => onRun(() => confirmNone(who.patientId, { category: dialog.category }, dialog.stateEventId, source), `${label}のアレルギー「なし（確認済み）」を記録しました。`)}>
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

function MedFormFields({ section, form, setForm }: { section: MedicalSection; form: MedForm; setForm: (f: MedForm) => void }) {
  const set = (k: keyof MedForm) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value })
  const source = <SourceSelect value={form.source} onChange={(v) => setForm({ ...form, source: v })} sources={medicalSources} />
  return section === 'medical_history' ? (
    <>
      <TextField label="病名（必須）" value={form.conditionName} onChange={set('conditionName')} />
      <TextField label="時期" value={form.period} onChange={set('period')} />
      <TextField label="補足" value={form.note} onChange={set('note')} />
      {source}
    </>
  ) : (
    <>
      <TextField label="薬の名前（必須）" value={form.drugName} onChange={set('drugName')} />
      <TextField label="用法・用量" value={form.dosage} onChange={set('dosage')} />
      <Choices legend="処方元（必須）">
        <Choice>
          <input type="radio" name="prescriber" checked={form.prescriberKind === 'institution'} onChange={() => setForm({ ...form, prescriberKind: 'institution' })} />
          医療機関
        </Choice>
        <Choice>
          <input type="radio" name="prescriber" checked={form.prescriberKind === 'otc_supplement'} onChange={() => setForm({ ...form, prescriberKind: 'otc_supplement', prescriberName: '' })} />
          市販薬・サプリメント
        </Choice>
        {form.prescriberKind === 'institution' && <TextField label="医療機関の名前（必須）" value={form.prescriberName} onChange={set('prescriberName')} />}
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
  const [editing, setEditing] = useState<{ section: MedicalSection; entry: MedicalEntry; form: MedForm } | null>(null)
  const [dialog, setDialog] = useState<MedDialog | null>(null)
  const [kept, setKept] = useState<Kept | null>(null)
  // ［畳む］・別のタブで見えない間も、書きかけは残っているので数える。直している件がもうないときは節K1 と同じ
  const addingInput = adding !== null && !sameForm(adding.form, emptyForm)
  const editingInput =
    editing !== null &&
    !sameForm(editing.form, formOf(editing.entry)) &&
    (view.phase !== 'ok' || [...view.data.medicalHistory.entries, ...view.data.outsideMedications.entries, ...view.data.outsideMedications.discontinuedEntries].some((e) => e.entryId === editing.entry.entryId))
  const { unclear, markUnclear, inputOf } = useUnclearForms({ adding: adding !== null, editing: editing !== null })
  useReportUnsaved(onInputChange, inputOf({ adding: addingInput, editing: editingInput }), 'none')
  const [message, setMessage] = useState<SectionMessage | null>(null)
  if (message?.held !== undefined && !(message.held === 'adding' ? addingInput : editingInput)) setMessage(null)
  const { noticeRef, markOrigin, markResult } = useNoticeInSight(message, dialog !== null, adding !== null || editing !== null, view)
  const [busy, setBusy] = useState(false)
  const [history, setHistory] = useState<readonly HistoryItem[] | 'loading' | 'failed' | null>(null)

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

  /** fromDialog：確かめのダイアログから送ったときの、ダイアログの鍵と入力。409 ならダイアログを閉じて入力を残す（13.7節）。form：その段の入力を送るとき（節K1 と同じ）。 */
  const run = async (op: () => Promise<ApiResult<WriteMeta>>, done: string, after: () => void, fromDialog?: Kept, form?: FormKind) => {
    if (busy) return
    if (fromDialog === undefined) markOrigin()
    setBusy(true)
    setMessage(null)
    const before = form !== undefined && unclear[form]
    if (form !== undefined) markUnclear(form, true)
    const r = await send(op, onUnauthorized)
    if (form !== undefined) markUnclear(form, !r.ok && !r.conflict && (r.unclear || before))
    markResult()
    setBusy(false)
    onWritten()
    if (r.ok) {
      setKept(null)
      setMessage({ kind: 'done', text: done })
      after()
      if (history !== null) void showHistory()
    } else if (r.message !== '') {
      if (r.conflict && fromDialog !== undefined) {
        setDialog(null)
        setKept(fromDialog)
        setMessage({ kind: 'error', text: r.message, focus: true })
      } else {
        setMessage({ kind: 'error', text: r.message })
      }
    }
  }

  const formOpen = adding !== null || editing !== null
  useEffect(() => {
    onEditingChange?.(formOpen)
    // 節が消えたら（別の患者・別の画面）、開いていたことを残さない
    return () => onEditingChange?.(false)
  }, [formOpen, onEditingChange])

  const openForm = (kind: FormKind, held: string | null, open: () => void) => {
    if (held === null) {
      markUnclear(kind, false)
      return open()
    }
    markOrigin()
    setMessage(heldInput(kind, held))
  }
  const openDialog = (d: MedDialog) => {
    markOrigin()
    setDialog(d)
  }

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
          <MedFormFields section={section} form={editing.form} setForm={(f) => setEditing({ ...editing, form: f })} />
          <Button disabled={!formReady(section, editing.form)} onClick={() => openDialog({ kind: 'correct', section, entry: e, form: editing.form })}>
            訂正を確かめる
          </Button>
          <Button onClick={() => setEditing(null)}>
            やめる
          </Button>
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
              <Button onClick={() => openForm('editing', editingInput && editing !== null ? `「${editing.entry.conditionName ?? editing.entry.drugName ?? ''}」を直している` : null, () => setEditing({ section, entry: e, form: formOf(e) }))}>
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
            <MedFormFields section={section} form={adding.form} setForm={(f) => setAdding({ ...adding, form: f })} />
            <Button variant="primary"
              disabled={busy || !formReady(section, adding.form)}
              onClick={() =>
                void run(
                  () => createMedical(who.patientId, section, adding.requestId, bodyOf(section, adding.form) as never),
                  `${sectionLabels[section]}を記録しました。`,
                  () => setAdding(null),
                  undefined,
                  'adding',
                )
              }
            >
              記録する
            </Button>
            <Button onClick={() => setAdding(null)}>
              やめる
            </Button>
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
        {message !== null && (
          <div ref={noticeRef} tabIndex={-1} className={styles.focusable}>
            <Notice kind={message.kind}>{message.text}</Notice>
          </div>
        )}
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
            initial={kept !== null && kept.key === medDialogKey(dialog) ? kept.inputs : noInputs}
            busy={busy}
            onCancel={() => setDialog(null)}
            onRun={(op, done, inputs) =>
              void run(
                op,
                done,
                () => {
                  setDialog(null)
                  // 別の件を取り消した・「なし」を記録したときに、直している途中の件を閉じない
                  setEditing((cur) => (cur !== null && dialog.kind !== 'none' && cur.entry.entryId === dialog.entry.entryId ? null : cur))
                },
                { key: medDialogKey(dialog), inputs },
                dialog.kind === 'correct' ? 'editing' : undefined,
              )
            }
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
  onCancel,
  onRun: runWith,
}: {
  who: Who
  dialog: MedDialog
  initial: DialogInputs
  busy: boolean
  onCancel: () => void
  onRun: (op: () => Promise<ApiResult<WriteMeta>>, done: string, inputs: DialogInputs) => void
}) {
  const [reason, setReason] = useState(initial.reason)
  const [ended, setEnded] = useState(initial.ended)
  const [source, setSource] = useState(initial.source)
  const onRun = (op: () => Promise<ApiResult<WriteMeta>>, done: string) => runWith(op, done, { reason, ended, source })
  const target = `${who.name}（患者ID ${formatPatientNumber(who.patientNumber)}）`
  const actions = (label: string, disabled: boolean, op: () => Promise<ApiResult<WriteMeta>>, done: string, danger = false) => (
    <DialogActions
      cancel={<Button onClick={onCancel}>やめる</Button>}
      action={
        <Button variant={danger ? 'heavy' : 'primary'} disabled={busy || disabled} onClick={() => onRun(op, done)}>
          {label}
        </Button>
      }
    />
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
            <TextArea label="取り消す理由（必須）" fill value={reason} onChange={(e) => setReason(e.target.value)} />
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
            <TextField label="服用終了の時期（任意。例：2026年11月）" value={ended} onChange={(e) => setEnded(e.target.value)} />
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
            <SourceSelect value={source} onChange={setSource} sources={medicalSources} />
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
