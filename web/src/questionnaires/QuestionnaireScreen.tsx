// 画面Q：問診の取り込みと確認（questionnaire-intake.md 17節、#546 の【画面の設計】のコメント）。REQ-102・REQ-204。
// 受付と開いた回（token）を key にして置く：患者・受付を切り替えると、読み・画像・書きかけ・送信中や結果の分からない操作を、丸ごと捨てる（HZ-006・HZ-007・HZ-113）。
// 送信中に画面を離れたら、応答は使わず、続きの要求（作った問診への画像の移し）も送らない。どの書き込みも、この画面の患者と受付を名指しする。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { flushSync } from 'react-dom'
import { staffName, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { fetchEncounter, type EncounterDetail } from '../reception/api'
import { Button, Notice, PatientNumber, TextField, ZeroLook, type NoticeKind } from '../ui'
import { formatDateOf, formatDateTime, formatTime } from '../ui/format'
import {
  attachImage, confirmQuestionnaire, createQuestionnaire, createWithImage, imageUrl, linkQuestionnaire, readHistory, readItems, removeImage, saveEntry, standardOrder, transferImage, unlinkQuestionnaire,
  type AnswerInput, type History, type ImageKind, type Item, type Outcome, type Questionnaire, type QuestionnaireImage, type QuestionnaireRead, type RemovalReason, type Target,
} from './api'
import { ConfirmDialog, LinkDialog, RemoveDialog, TransferDialog, UnlinkDialog, type Operation } from './Dialogs'
import {
  cleanForm, draftNotes, emptyValue, fieldError, fieldsOf, hasInput, isAnswered, listedOf, orphansOf, rebase, sameValue, savedAsNotes, saveOnEnter, sentNames, storedValue, touched, type Field, type FieldValue, type Form, type HistoryView, type Listed, type SentNames,
} from './fields'
import { ImageViewer } from './ImageViewer'
import {
  ChangesBox, ConfirmationLabel, ConfirmerLine, EntryField, EntryRead, HistoryPanel, MissingField, OrphanField, StaleNotice, TimingMark, UnlinkedList,
} from './Parts'
import styles from './questionnaire.module.css'
import {
  blockedText, cancelledText, closedUnknownText, copiedAsText, failedText, hasNoContent, imageKindText, inactiveItemNote, inputSavedText, isBlank, itemsStaleText, lastChange, navText, noPermission, operations, overwrittenText, refusalText, sameAsInputText, savePreviousText, saveUnknownRereadText, saveUnknownText, standardNames, typedAsText, unlistedItemNote, unanswered, unknownItemNote, unknownText, valueText,
} from './text'
import { useQuestionnaireRead, type ReadView } from './useQuestionnaireRead'

type Props = {
  encounterId: string
  /** 帯2で開いている患者（どの要求の patientId もこの患者）。 */
  patient: PatientDetail
  accessReason: string | null
  /** 書き込めるか（questionnaire.import）。表示の補助で、許可はサーバー。 */
  canWrite: boolean
  /** 栄養指導の一覧から開いた（管理栄養士。受付の読みの権限がないので、受付の時刻・診療科を読まない。コメント 5）。 */
  fromNutrition?: boolean
  me: { readonly staffId?: string; readonly displayName: string }
  onBack: () => void
  onDirtyChange: (dirty: boolean) => void
  /** 左の行き先の列に出す確認の状態（読めていなければ null）。 */
  onStatus: (text: string | null) => void
}

type Message = {
  readonly area: 'top' | 'images' | 'foot'
  readonly kind: NoticeKind
  readonly text: string
  /** 続けて書く文（1つずつ行を替える）。項目の設定が変わったこと（17.19 の6の3）。 */
  readonly more?: readonly string[]
  /** 書き写しの保存の結果が分からないことの知らせ。［読み直す］で読めるまで消さない（17.17 の 3-C）。 */
  readonly doubt?: boolean
}
type OpenDialog =
  | { readonly kind: 'confirm'; readonly q: Questionnaire; readonly history: HistoryView; readonly notice: string | null }
  // q は窓を開いたときの問診。窓を開いた後に届いた変更には当てない（サーバーが 409 で断る）
  | { readonly kind: 'remove'; readonly q: Questionnaire; readonly image: QuestionnaireImage; readonly n: number; readonly last: boolean }
  | { readonly kind: 'unlink'; readonly q: Questionnaire }
  | { readonly kind: 'link'; readonly reload: number; readonly notice: string | null }
  | { readonly kind: 'transfer'; readonly q: Questionnaire | null }

const acceptedText = (e: EncounterDetail) => `${formatDateOf(e.acceptedAt) === formatDateOf(Date.now()) ? `本日 ${formatTime(e.acceptedAt)}` : formatDateTime(e.acceptedAt)} 受付　${e.department.name}`
const loadingDelayMs = 150
const newId = () => crypto.randomUUID()
const now = () => formatTime(Date.now())

type Problem = Extract<Outcome<never>, { kind: 'problem' }>
type OperationKey = keyof typeof operations
const notDoneNow: Record<OperationKey, string> = {
  attach: '画像は添付していません。', confirm: '確認済みにしていません。', unlink: '結び付けは取り消していません。', remove: '画像は取り除いていません。', link: '問診は結び付けていません。', transfer: '画像は移していません。', create: '問診は始めていません。',
}

export function QuestionnaireScreen({ encounterId, patient, accessReason, canWrite, fromNutrition = false, me, onBack, onDirtyChange, onStatus }: Props) {
  const env = useContext(PatientsEnvContext)
  const target: Target = { patientId: patient.patientId, encounterId, accessReason }
  const [form, setForm] = useState<Form>(cleanForm)
  const [arrival, setArrival] = useState<string | null>(null)
  /** 書きかけの間に、この受付から取り消された（入力は残すが、保存できない。17.11）。 */
  const [detached, setDetached] = useState<string | null>(null)
  const [message, setMessage] = useState<Message | null>(null)
  const [operation, setOperation] = useState<Operation | null>(null)
  const [dialog, setDialog] = useState<OpenDialog | null>(null)
  /** 書き込みは通ったが、読み直せていない。読み直すまで次の書き込みを止める。saved は、書き写しがもう保存されていること。 */
  const [needsReread, setNeedsReread] = useState<null | 'other' | 'saved'>(null)
  const [reason, setReason] = useState('')
  const [kind, setKind] = useState<ImageKind>('questionnaire')
  const [selected, setSelected] = useState<string | null>(null)
  const [seen, setSeen] = useState<{ link: string; ids: ReadonlySet<string> }>({ link: '', ids: new Set() })
  const [shownSrc, setShownSrc] = useState<string | null>(null)
  const [historyOpen, setHistoryOpen] = useState(false)
  const [history, setHistory] = useState<HistoryView>({ status: 'none' })
  const [items, setItems] = useState<readonly Item[] | 'loading' | 'failed'>(canWrite ? 'loading' : [])
  /** 項目の一覧だけ読み直せていない（欄の名前は、前に読んだもの）。 */
  const [itemsStale, setItemsStale] = useState(false)
  /** 項目の一覧を読んだときの問診（null は、一覧を読んだ後の変更をまだ受け取っていない）。 */
  const [listed, setListed] = useState<Listed | null>(null)
  /** ［読み直す］の後の、項目の設定と書きかけの食い違いの知らせを、面の先頭に出す（中身は draftNotes が今の状態から決める）。 */
  const [notesOnTop, setNotesOnTop] = useState(false)
  /** 保存された答えの項目の名前が、入れたときと違った（17.19 の6の5）。次の保存・読み直しまで出す。 */
  const [savedAs, setSavedAs] = useState<readonly string[]>([])
  const [encounter, setEncounter] = useState<EncounterDetail | 'loading' | 'failed'>('loading')

  const live = useRef(true)
  /** 応答が届いたときに見る、今の状態。 */
  const latest = useRef<{ form: Form; needsReread: typeof needsReread; detached: string | null; operation: Operation | null; q: Questionnaire | null; view: ReadView | null; items: typeof items }>({ form, needsReread, detached, operation, q: null, view: null, items })
  const busy = useRef(false)
  const resend = useRef<(() => Promise<void>) | null>(null)
  /** 自分の書き込みが返した変更の番号（ここまでの変更は「変わりました」と知らせない）。番号は問診ごとなので、返した問診と組で持つ（HZ-006・HZ-605）。 */
  const ownWrite = useRef<{ questionnaireId: string; changeNumber: number } | null>(null)
  const noteOwn = (questionnaireId: string, changeNumber: number) => {
    const o = ownWrite.current
    ownWrite.current = { questionnaireId, changeNumber: o?.questionnaireId === questionnaireId ? Math.max(o.changeNumber, changeNumber) : changeNumber }
  }
  const lastSave = useRef<{ content: string; requestId: string } | null>(null)
  /** 前の書き写しの保存の結果が分からない。保存が通るか、人の操作の読み直しで今の内容と見比べるまで覚えておく（打っても忘れない。17.17 の 3-C）。 */
  const saveInDoubt = useRef(false)
  /** 送った書き写しの、答えごとの前の名前。保存された名前と比べ終えるまで持つ（保存は通ったが読み直せない、応答が届かない、も含む）。 */
  const sent = useRef<SentNames | null>(null)
  /** 最後に始めた項目の一覧の読み。追い越された読みの応答で、名前を戻さない。 */
  const itemsRead = useRef(0)
  const historyFlight = useRef<{ key: string; version: string; promise: Promise<History | null> } | null>(null)
  const fileRef = useRef<HTMLInputElement>(null)
  const attachRef = useRef<HTMLButtonElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const formRef = useRef<HTMLDivElement>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const unknownRef = useRef<HTMLDivElement>(null)
  const changesRef = useRef<HTMLHeadingElement>(null)
  const confirmRef = useRef<HTMLButtonElement>(null)
  const saveRef = useRef<HTMLButtonElement>(null)
  const closedRef = useRef<HTMLDivElement>(null)
  const detachedRef = useRef<HTMLDivElement>(null)
  const reasonRef = useRef<HTMLInputElement>(null)
  const hadDialog = useRef(false)

  /**
   * 問診を進める前に、今の問診を「一覧を読んだときの問診」として覚える（その後に増えた答えの項目は、使わない項目とは限らない。HZ-630）。
   * 読んだ内容を当てる2か所（adopt と自動の読み直し）だけで呼ぶ。項目の一覧も読めたら、rereadAll が忘れる。
   */
  const rememberListed = (before: Questionnaire | null) => setListed((l) => l ?? listedOf(before))

  // ---- 読んだ内容を当てる（番号・欄・画像の選びを、同じ更新で進める） ----
  const unlinkedText = (next: QuestionnaireRead): string => {
    const last = next.unlinked.at(-1)
    return `この問診は、この受付から取り消されました${last === undefined ? '' : `（${staffName(last.unlinkedBy)}、${formatTime(last.unlinkedAt)}）`}。`
  }
  /** 書きかけの間に取り消された・別の問診に替わった。知らせはこの1つだけにする（保存の知らせ・変更の知らせと重ねない）。 */
  const detach = (next: QuestionnaireRead) => {
    setDetached(`${unlinkedText(next)}入力は画面に残していますが、保存できません。［読み直す］を押すと、入力を捨てて今の状態を出します。`)
    setMessage((m) => (m?.area === 'foot' ? null : m))
    setArrival(null)
  }
  const arrivalText = (next: QuestionnaireRead) => `${next.questionnaire === null ? unlinkedText(next) : `問診が変わりました（${lastChange(next.questionnaire)}）。`}最新の内容を表示しています。`
  /** 人の口で読んだ内容を当てる。own は自分の書き込みの後（書き写しが変わっていなければ、番号だけを進める）。 */
  const adopt = (next: QuestionnaireRead, own = false) => {
    const f = latest.current.form
    const q = next.questionnaire
    const saved = latest.current.needsReread === 'saved'
    if (!own) saveInDoubt.current = false
    rememberListed(latest.current.view?.data?.questionnaire ?? null)
    setNeedsReread(null)
    setOperation((o) => (o?.phase === 'closed' ? null : o))
    // 書きかけの載せ替え。応答の後にすぐ文を作る側が読めるよう、描画を待たずに写す
    const place = (form: Form) => {
      latest.current = { ...latest.current, form }
      setForm(form)
    }
    // 保存が届いていたら、送った答えの名前と、保存された答えの名前を比べる（別の問診の答えとは比べない。HZ-605）
    const s = sent.current
    const compareSaved = (dropped: Readonly<Record<string, string>>, arrived: boolean) => {
      if (q === null) return
      const newer = s !== null && s.questionnaireId === q.questionnaireId && (q.entry?.versionNumber ?? 0) > s.versionNumber
      const names = { ...(newer && arrived ? s.names : {}), ...dropped }
      if (newer && arrived) sent.current = null
      setSavedAs(savedAsNotes(names, q))
    }
    if (saved || latest.current.detached !== null || !hasInput(f)) {
      compareSaved({}, saved || q?.entry?.enteredBy.staffId === me.staffId)
      place(cleanForm)
      setReason('')
      setDetached(null)
      setArrival(null)
      return
    }
    if (q === null || q.questionnaireId !== f.base?.questionnaireId) {
      detach(next)
      return
    }
    if (own) {
      if (q.entry?.versionNumber === f.base.entry?.versionNumber) place({ ...f, base: q })
      return
    }
    const rebased = rebase(f, q)
    // 書いた内容と同じものが保存されていて書きかけでなくなった欄は、名前を比べずに外さない（保存の応答が届かなかったとき。6の5）
    compareSaved(Object.fromEntries(Object.entries(f.names).filter(([key]) => !(key in rebased.touched))), !hasInput(rebased) || q.entry?.enteredBy.staffId === me.staffId)
    place(rebased)
    if (!hasInput(rebased)) setReason('')
    setArrival(null)
  }
  const reader = useQuestionnaireRead(target, (next, previous) => {
    // 送信中に届いた読み直しは当てない（自分の書き込みの前後どちらの内容か分からない）
    if (busy.current) return false
    const [a, b] = [previous.questionnaire, next.questionnaire]
    const same = a !== null && b !== null && a.questionnaireId === b.questionnaireId
    if (same && b.changeNumber < a.changeNumber) return false
    rememberListed(a)
    const own = b !== null && b.questionnaireId === ownWrite.current?.questionnaireId && b.changeNumber <= ownWrite.current.changeNumber
    if ((a === null && b === null) || (same && a.changeNumber === b.changeNumber) || own) return true
    const f = latest.current.form
    if (hasInput(f) && detached === null) {
      if (b === null || b.questionnaireId !== f.base?.questionnaireId) detach(next)
      else setArrival(`問診が変わりました（${lastChange(b)}）。あなたの入力は残っています。［読み直す］を押して、最新の内容と見比べてください。`)
    } else if (detached === null) setArrival(arrivalText(next))
    return true
  })
  const { view, reread, block } = reader
  const data = view.data
  const q = detached !== null ? null : (data?.questionnaire ?? null)
  useLayoutEffect(() => {
    latest.current = { form, needsReread, detached, operation, q, view, items }
  })

  useEffect(() => {
    live.current = true
    return () => {
      live.current = false
    }
  }, [])

  /** 最初の読みが長引いているか（読み込み中の表示を出すまでの間を過ぎた）。 */
  const [slow, setSlow] = useState(false)
  useEffect(() => {
    const timer = window.setTimeout(() => setSlow(true), loadingDelayMs)
    return () => window.clearTimeout(timer)
  }, [])

  // ---- 患者の情報を含まない読み（項目）と、受付の行 ----
  /** 項目の一覧を読む。応答は当てずに、当てる関数を返す（問診と一緒に当てるため。片方だけ新しいと、欄の名前と注記が食い違う。17.19 の6の3）。 */
  const loadItems = useCallback(async (): Promise<() => void> => {
    const mine = ++itemsRead.current
    const r = await readItems()
    return () => {
      if (!live.current || itemsRead.current !== mine) return
      if (r.kind === 'unauthorized') env.onUnauthorized()
      const before = latest.current.items
      const next = r.kind === 'ok' ? r.value : typeof before === 'string' ? 'failed' : before
      latest.current = { ...latest.current, items: next }
      setItems(next)
      setItemsStale(r.kind !== 'ok' && typeof before !== 'string')
    }
  }, [env])
  useEffect(() => {
    if (canWrite) void loadItems().then((apply) => apply())
  }, [canWrite, loadItems])
  /** 人の操作の読み直しで、問診と項目の一覧を読み、同じ更新で当てる（60秒ごとの読み直しでは、項目の一覧は読まない）。 */
  const rereadAll = async (apply: (next: QuestionnaireRead) => void): Promise<QuestionnaireRead | null> => {
    if (!canWrite) return reread(apply)
    const listBefore = latest.current.items
    let applyItems = () => {}
    const along = loadItems().then((f) => {
      applyItems = f
    })
    const next = await reread((d) => {
      applyItems()
      apply(d)
      if (latest.current.items !== listBefore) setListed(null)
    }, along)
    // 問診を読み直せなければ、前の一覧を残す。まだ一覧がなければ、読めた一覧で欄を出す
    if (next === null) void along.then(() => typeof latest.current.items === 'string' && applyItems())
    return next
  }
  /**
   * ほかの職員の書き写しが届きうる読み直し（断られた後、確認済みにする窓、結び付けの後）：書きかけがなければ、項目の一覧も読む。
   * 書きかけがあるときは、欄の名前と並びを知らせなしに替えないよう、問診だけを読む（欄の下の注記で、使う項目か分からないことを出す）。
   */
  const rereadForeign = (apply: (next: QuestionnaireRead) => void) => (hasInput(latest.current.form) ? reread(apply) : rereadAll(apply))
  const patientId = patient.patientId
  useEffect(() => {
    if (fromNutrition) return
    let mine = true
    fetchEncounter(encounterId).then(
      (r) => mine && setEncounter(r.ok && r.value.encounterId === encounterId && r.value.patientId === patientId ? r.value : 'failed'),
      () => mine && setEncounter('failed'),
    )
    return () => {
      mine = false
    }
  }, [encounterId, patientId, fromNutrition])

  // ---- 履歴（人の操作のときだけ読む。6.9） ----
  const loadHistory = useCallback(
    (of: Questionnaire): Promise<History | null> => {
      const version = `${of.questionnaireId}:${of.changeNumber}`
      const key = `${version}:${latest.current.view?.humanReads ?? 0}`
      if (historyFlight.current?.key === key) return historyFlight.current.promise
      setHistory({ status: 'loading' })
      const promise = readHistory(of.questionnaireId, { patientId, encounterId, accessReason }).then((r) => {
        if (!live.current) return null
        // 追い越されたら画面には当てない。同じ版を読む後の読みがあれば、その答えを使う（読めたのに「読み込めませんでした」と出さない）
        const later = historyFlight.current
        if (later?.key !== key) return later?.version === version ? later.promise : null
        if (r.kind === 'ok') {
          setHistory({ status: 'ok', data: r.value })
          return r.value
        }
        historyFlight.current = null
        setHistory({ status: 'failed' })
        if (r.kind === 'unauthorized') env.onUnauthorized()
        if (r.kind === 'problem' && r.code === 'access-reason-required') block()
        return null
      })
      historyFlight.current = { key, version, promise }
      return promise
    },
    [accessReason, block, encounterId, env, patientId],
  )
  const { humanReads } = view
  useEffect(() => {
    const current = latest.current.q
    if (humanReads > 0 && current !== null && (current.confirmation.state === 'changed-after-confirmation' || historyOpen)) void loadHistory(current)
  }, [humanReads, historyOpen, loadHistory])

  // ---- 書き写しの欄 ----
  const fresh = !hasInput(form)
  const formBase = fresh ? q : form.base
  const fields = items === 'loading' || items === 'failed' ? [] : fieldsOf(items, formBase, listed)
  const valueOf = (key: string) => form.touched[key] ?? storedValue(formBase, key)
  const savedAway = needsReread === 'saved'
  const dirty = !savedAway && Object.entries(form.touched).some(([key, v]) => !sameValue(v, storedValue(form.base, key)))
  const touch = (key: string, value: FieldValue) => {
    setMessage((m) => (m?.area === 'foot' ? null : m))
    const name = fields.find((x) => x.key === key)?.name ?? ''
    setForm((f) => touched(f, q, key, value, name))
  }
  const orphans = typeof items === 'string' || savedAway ? [] : orphansOf(form, fields)
  const notes = typeof items === 'string' || savedAway ? [] : draftNotes(form, fields)
  const discard = (key: string) => {
    touch(key, emptyValue)
    setDiscarded((n) => n + 1)
  }

  const blocked = view.phase === 'blocked'
  const reported = dirty && !blocked
  const status = q === null || blocked ? null : navText(q)
  // 本体の表示と左の列・離れる前の確かめが食い違う間を作らないよう、描画と同じ確定の中で知らせる
  useLayoutEffect(() => onDirtyChange(reported), [onDirtyChange, reported])
  useLayoutEffect(() => onStatus(status), [onStatus, status])
  useLayoutEffect(
    () => () => {
      onDirtyChange(false)
      onStatus(null)
    },
    [onDirtyChange, onStatus],
  )

  // ---- 書き込みの共通の道 ----
  /**
   * 画面を開いてから（送った後は、送ってから）、使う人が画面を押した・打った。添付などを待つ間は欄が押せずフォーカスが body にあるので、
   * フォーカスの場所だけでは、欄を押して打っている人を見分けられない（#1248）。
   */
  const usedSinceSend = useRef(false)
  useEffect(() => {
    const mark = () => {
      usedSinceSend.current = true
    }
    const events = ['keydown', 'pointerdown'] as const
    for (const e of events) document.addEventListener(e, mark, true)
    return () => {
      for (const e of events) document.removeEventListener(e, mark, true)
    }
  }, [])
  const run = async <T,>(name: OperationKey, send: () => Promise<Outcome<T>>, finish: (r: Extract<Outcome<T>, { kind: 'ok' }> | Problem, again: boolean) => Promise<void>, again = false): Promise<void> => {
    // 1つずつ。結果が分からない操作が残っている間は、確かめ直し（again）だけを通す
    if (busy.current || (!again && latest.current.operation !== null)) return
    busy.current = true
    usedSinceSend.current = false
    setMessage(null)
    setOperation({ name, phase: 'sending', again })
    const result = await send()
    if (!live.current) return
    if (result.kind === 'offline') {
      busy.current = false
      resend.current = () => run(name, send, finish, true)
      setOperation({ name, phase: 'unknown' })
      return
    }
    if (result.kind === 'unauthorized') env.onUnauthorized()
    else await finish(result, again)
    if (!live.current) return
    busy.current = false
    resend.current = null
    setOperation(null)
  }
  const check = () => void resend.current?.()
  /** 結果が分からないまま窓を閉じる：読み直すまで、ほかの書き込みを止める。 */
  const closeDialog = () => {
    setDialog(null)
    resend.current = null
    setOperation((o) => (o === null ? null : { ...o, phase: 'closed' }))
  }
  const base = (questionnaireId: string, expectedChangeNumber: number, requestId: string) => ({ questionnaireId, body: { requestId, patientId, encounterId, expectedChangeNumber } })
  /** 画像の移し：問診がなければ作ってから続ける。画面を離れていたら続きを送らない。送り直しは、同じ requestId で作るところから。 */
  const onQuestionnaire = <T,>(current: Questionnaire | null, next: (questionnaireId: string, changeNumber: number) => Promise<Outcome<T>>): (() => Promise<Outcome<T>>) => {
    if (current !== null) return () => next(current.questionnaireId, current.changeNumber)
    const createId = newId()
    return async () => {
      const made = await createQuestionnaire(encounterId, { requestId: createId, patientId })
      if (made.kind !== 'ok') return made
      if (!live.current) return { kind: 'offline' }
      noteOwn(made.value.questionnaireId, made.value.changeNumber)
      return next(made.value.questionnaireId, made.value.changeNumber)
    }
  }
  /** 書き込みが通った後：読み直してから、完了の知らせを出す。 */
  const succeeded = async (questionnaireId: string, changeNumber: number, done: Message, after?: () => void, sentImage: string | null | 'unlinked' = null, read: typeof rereadForeign = reread) => {
    noteOwn(questionnaireId, changeNumber)
    setDialog(null)
    const next = await read((d) => adopt(d, true))
    if (!live.current) return
    if (next === null) setNeedsReread('other')
    else if (sentImage !== 'unlinked') {
      // 送り直しには前と同じ答えが返るので、読み直した今の状態が答えと合うときだけ完了と書く（PR #1125 のコード・セキュリティ・臨床安全の推奨）
      const gone = goneText(next, questionnaireId, sentImage)
      if (gone !== null) return setMessage({ area: done.area, kind: 'warning', text: gone })
    }
    after?.()
    setMessage(done)
  }
  /** 通った書き込みの問診・画像が、読み直した今の状態にない。あれば null。 */
  const goneText = (next: QuestionnaireRead, questionnaireId: string, imageId: string | null = null): string | null => {
    const current = next.questionnaire
    if (current === null) return unlinkedText(next)
    if (current.questionnaireId !== questionnaireId) return '送った後に、この受付の問診が別の問診に替わりました。今の内容を見てから、もう一度操作してください。'
    return imageId === null || current.images.some((i) => i.imageId === imageId) ? null : '送った画像は、その後に取り除かれています。問診の履歴で確かめてください。'
  }
  const markCancelled = () => setEncounter((e) => (typeof e === 'object' ? { ...e, status: 'cancelled' } : e))
  /** 誰が変えたか（履歴の最後の変更。読めなければ職員の名前を書かない）。 */
  const whoChanged = async (current: Questionnaire): Promise<{ self: boolean; text: string }> => {
    const by = (await loadHistory(current))?.changes.at(-1)?.by
    return { self: by !== undefined && by.staffId === me.staffId, text: by === undefined ? '別の職員' : `別の職員（${staffName(by)}）` }
  }
  /** 断られた：完了と出さず、窓を閉じ、読み直して理由を書く。自動では送り直さない。 */
  const refused = async (name: OperationKey, problem: Problem, again: boolean, area: Message['area']) => {
    const say = (text: string, kindOf: NoticeKind = 'error') => live.current && setMessage({ area, kind: kindOf, text })
    if (problem.code === 'access-reason-required') return block()
    setDialog(null)
    if (problem.status === 403) {
      env.onForbidden()
      if (again) setNeedsReread('other')
      return void say(again ? `${noPermission}前の操作ができたかは、［読み直す］で確かめてください。` : noPermission)
    }
    const next = await rereadForeign((d) => adopt(d))
    if (!live.current) return
    if (next === null) setNeedsReread('other')
    const current = next?.questionnaire ?? null
    if (problem.code === 'encounter-cancelled') {
      // 開いた後に受付が取り消された：取消の受付の表示に替える（取り除きと、結び付けの取消だけが残る。17.11）
      markCancelled()
      return void say(`${notDoneNow[name]}この受付は、画面を開いた後に取り消されました。`, 'warning')
    }
    if (problem.code === 'questionnaire-changed' && current !== null) {
      if (again) return void say(`${operations[name].notDone}問診が変わっています（${lastChange(current)}）。最新の内容を見てから、もう一度操作してください。`, 'warning')
      const who = await whoChanged(current)
      return void say(`${who.self ? 'この問診は、あなたが先に変更しています' : `${who.text}が先に変更しました`}（${lastChange(current)}）。${notDoneNow[name]}最新の内容に読み直しました。見てから、もう一度操作してください。`, 'warning')
    }
    if (name !== 'link' && next !== null && current === null && (problem.code === 'questionnaire-unlinked' || problem.code === 'questionnaire-context-mismatch')) return void say(unlinkedText(next), 'warning')
    // 確かめ直しで、送り直しの照らしより前に断られた：前の操作が済んでいることもあるので、していないと言い切らない
    if (again && (problem.status === 400 || problem.status === 404 || problem.code === 'questionnaire-unlinked' || problem.code === 'questionnaire-context-mismatch'))
      return void say(`${operations[name].unknown}${next === null ? '［読み直す］を押して、今の状態を見てください。' : '内容を読み直しました。今の状態を見てください。'}`)
    say(problem.code === 'questionnaire-context-mismatch' ? `患者と受付の組が合いません。${notDoneNow[name]}患者を開き直してから、もう一度操作してください。` : refusalText(problem.code, problem.status))
  }

  // ---- 画像の添付・問診を始める ----
  const attach = (file: File) => {
    const chosen = kind // ファイルを選び終えた時点の種類
    const requestId = newId()
    // 問診がなければ、作成と添付を1つの要求で送る（6.2a）。先に作ると、画像が断られたときに中身のない問診が残る
    const send = () =>
      q === null
        ? createWithImage(encounterId, { requestId, patientId, kind: chosen }, file)
        : attachImage(q.questionnaireId, { ...base(q.questionnaireId, q.changeNumber, requestId).body, kind: chosen }, file)
    void run('attach', send, async (r, again) => {
      if (r.kind === 'problem') return refused('attach', r, again, 'images')
      await succeeded(r.value.questionnaireId, r.value.changeNumber, { area: 'images', kind: 'done', text: `画像を添付しました（${now()}）。画像の氏名・生年月日を、下の「見比べる患者」と見比べてください。` }, () => {
        setKind('questionnaire')
        setSelected(r.value.imageId)
        setFocusField((n) => n + 1)
      }, r.value.imageId)
    })
  }
  const start = () => {
    const requestId = newId()
    void run('create', () => createQuestionnaire(encounterId, { requestId, patientId }), async (r, again) => {
      if (r.kind === 'problem') return refused('create', r, again, 'images')
      await succeeded(r.value.questionnaireId, r.value.changeNumber, { area: 'images', kind: 'done', text: `問診を始めました（${now()}）。紙を見て、右の欄に書き写してください。` }, () => setFocusField((n) => n + 1))
    })
  }

  // ---- 書き写しの保存 ----
  const cancelled = typeof encounter === 'object' && encounter.status === 'cancelled'
  const locked = operation !== null || needsReread !== null || detached !== null
  const needsReason = q !== null && q.confirmation.state !== 'unconfirmed'
  const problems = fields.map((f) => fieldError(f, valueOf(f.key))).filter((e) => e !== null)
  const answered = fields.filter((f) => isAnswered(f, valueOf(f.key)))
  const filled = answered.length > 0
  const reasonError = reason.trim().length > 200 ? `200文字までにしてください（今 ${reason.trim().length}文字）。` : null
  // 使わなくした項目の持ち越した答えと、同じ種類の新しい項目の答えは、1つの版に一緒に入れられない（HZ-624。サーバーも 400 で断る）
  const doubled = answered.find((f, n) => f.standardKind != null && answered.findIndex((x) => x.standardKind === f.standardKind) !== n)
  const saveBlocker = !dirty ? '' : orphans.length > 0 ? '使わない項目の入力を捨てると保存できます。' : doubled !== undefined ? `「${doubled.name}」の答えが2つあります。片方を消すと保存できます。` : problems.length > 0 ? '入力の誤りを直すと保存できます。' : !filled ? '1つ以上の項目を書き写すと保存できます。' : needsReason && reason.trim() === '' ? reasonBlocker : reasonError
  const canSave = canWrite && !cancelled && !locked && dirty && saveBlocker === null && formBase !== null
  const save = async () => {
    if (!canSave || busy.current || formBase === null) return
    const answers = fields.filter((f) => f.kind !== 'free' && isAnswered(f, valueOf(f.key))).map((f): AnswerInput => {
      const v = valueOf(f.key)
      return { itemId: f.key, ...(v.presence === null ? {} : { presence: v.presence }), ...(v.text.trim() === '' ? {} : { text: v.text.trim() }) }
    })
    const free = valueOf('free').text.trim()
    const content = { patientId, encounterId, expectedChangeNumber: formBase.changeNumber, freeText: free === '' ? null : free, answers, ...(needsReason ? { correctionReason: reason.trim() } : {}) }
    const text = JSON.stringify([formBase.questionnaireId, content])
    // 同じ中身の送り直しは同じ requestId（二重に版を作らない）。中身を変えたら新しくする
    if (lastSave.current?.content !== text) lastSave.current = { content: text, requestId: newId() }
    busy.current = true
    sent.current = sentNames(formBase, form, answered)
    setMessage(null)
    setSavedAs([])
    setOperation({ name: 'save', phase: 'sending' })
    const result = await saveEntry(formBase.questionnaireId, { requestId: lastSave.current.requestId, ...content })
    if (!live.current) return
    await saved(formBase.questionnaireId, result)
    if (!live.current) return
    busy.current = false
    setOperation(null)
  }
  const saved = async (questionnaireId: string, r: Outcome<{ changeNumber: number; versionNumber: number }>) => {
    const say = (kindOf: NoticeKind, text: string, more: readonly string[] = []) => live.current && setMessage({ area: 'foot', kind: kindOf, text, more })
    const sayDoubt = (text: string) => live.current && setMessage({ area: 'foot', kind: 'error', text, doubt: true })
    /** この保存より前の保存の結果が、まだ分からない（読み直すと adopt が消すので、先に写す）。 */
    const inDoubt = saveInDoubt.current
    /** 断られた後に読み直した今の問診。取り消された・別の問診に替わったときは null（知らせは detached が出す）。 */
    const stillHere = (next: QuestionnaireRead): Questionnaire | null => (next.questionnaire?.questionnaireId === questionnaireId ? next.questionnaire : null)
    /** 読み直した今の内容が、入力の全部と同じ（adopt が、保存されている内容と同じになった欄を書きかけから外している）。 */
    const sameAsInput = () => !hasInput(latest.current.form)
    // 断られた後に読み直した、項目の設定と書きかけの食い違い（知らせは、断りの続きに1回だけ出す）
    const notesNow = (current: Questionnaire) => {
      setNotesOnTop(false)
      const { form: f, items: list } = latest.current
      return typeof list === 'string' ? [] : draftNotes(f, fieldsOf(list, hasInput(f) ? f.base : current, listed))
    }
    if (r.kind === 'ok') {
      lastSave.current = null
      saveInDoubt.current = false
      noteOwn(questionnaireId, r.value.changeNumber)
      const next = await rereadAll((d) => {
        latest.current = { ...latest.current, needsReread: 'saved' }
        adopt(d)
      })
      if (live.current && next === null) setNeedsReread('saved')
      const gone = next === null ? null : goneText(next, questionnaireId)
      if (gone !== null) return say('warning', gone)
      // 送り直しには前の保存の答えが返るので、今の版が自分の後に別の職員が書いたものなら、自分の書き写しが今の内容だと読ませない
      const entry = next?.questionnaire?.entry ?? null
      if (entry !== null && entry.versionNumber > r.value.versionNumber && entry.enteredBy.staffId !== me.staffId) return say('warning', overwrittenText(entry))
      return say('done', `書き写しを保存しました（${now()}）。`)
    }
    if (r.kind === 'unauthorized') return env.onUnauthorized()
    if (r.kind === 'offline') {
      saveInDoubt.current = true
      return sayDoubt(saveUnknownText)
    }
    if (r.code === 'access-reason-required') return block()
    if (r.status === 403) {
      env.onForbidden()
      return inDoubt ? sayDoubt(`${noPermission}${savePreviousText}`) : say('error', noPermission)
    }
    if (r.code === 'questionnaire-answer-invalid') {
      // 使わない項目になった入力がある：項目の一覧を読み直し、どの項目かを書く（17.19 の6の3・4）
      const text = '書き写しを保存できませんでした。入力は残っています。'
      const itemsBefore = latest.current.items
      const next = await rereadAll((d) => adopt(d))
      if (!live.current) return
      if (next === null) return inDoubt ? sayDoubt(saveUnknownRereadText) : say('error', `${text}［読み直す］を押して、最新の内容を見てください。`)
      const here = stillHere(next)
      if (here === null) return
      if (sameAsInput()) return say('info', sameAsInputText)
      // 一覧を読み直せなかったことは、面の先頭の知らせ（itemsStale）が続けて伝える
      if (latest.current.items === itemsBefore) return say('warning', text)
      const found = notesNow(here)
      return say('warning', `${text}問診の項目を読み直しました。${found.length === 0 ? '内容を確かめて、もう一度［書き写しを保存する］を押してください。' : ''}`, found)
    }
    // 前の保存の結果が分かっていれば、400 は読み直さなくても「できなかった」と言える
    if (r.status === 400 && r.code !== 'correction-reason-required' && !inDoubt) return say('error', `保存できませんでした。入力は残っています。${refusalText(r.code, r.status)}`)
    const next = await rereadAll((d) => adopt(d))
    if (!live.current) return
    const cancelledNow = r.code === 'encounter-cancelled'
    if (cancelledNow) markCancelled()
    // 読み直せなければ「古い表示」が出る。前の保存の結果が分からないままなら、できなかったとも書かない
    if (next === null && inDoubt) return sayDoubt(saveUnknownRereadText)
    const current = next === null ? null : stillHere(next)
    if (next !== null && current === null) return
    const cancelledNote = cancelledNow ? 'この受付は、画面を開いた後に取り消されました。' : ''
    if (current !== null && sameAsInput()) return say('info', `${sameAsInputText}${cancelledNote}`)
    if (cancelledNow) return say('warning', `保存できませんでした。入力は残っています。${cancelledNote}`)
    if (r.code !== 'questionnaire-changed' || current === null) return say('error', `保存できませんでした。入力は残っています。${refusalText(r.code, r.status)}`, current === null ? [] : notesNow(current))
    const found = notesNow(current)
    const who = await whoChanged(current)
    say(
      'warning',
      who.self
        ? `この問診は、あなたが先に保存しています（${formatTime(current.lastChangedAt)}）。内容を読み直しました。`
        : `${who.text}が先に変更しました（${lastChange(current)}）。最新の内容に読み直しました。あなたの入力は残っています。最新の内容と見比べてから、もう一度［書き写しを保存する］を押してください。`,
      found,
    )
  }

  /** ［読み直す］。前の保存の結果が分からないときは、読めた今の内容と入力を見比べて、分かったことを書く（17.17 の 3-C）。 */
  const rereadByHand = async () => {
    const inDoubt = saveInDoubt.current
    setMessage((m) => (m?.doubt === true ? m : null))
    setSavedAs([])
    setNotesOnTop(true)
    // 応答が届いた時点の書きかけと、それまで見せていた変更の番号
    let [wrote, detachedBefore] = [false, false]
    let shown = ''
    const next = await rereadAll((d) => {
      const { form: f, detached: gone, view: v } = latest.current
      ;[wrote, detachedBefore] = [hasInput(f), gone !== null]
      shown = versionKey(v?.data?.questionnaire ?? null)
      adopt(d)
    })
    // 読めなければ、分からない知らせを残す。待つ間に次の保存を始めていたら、知らせはその答えに任せる
    if (!live.current || next === null || !inDoubt || busy.current) return
    const settled = wrote && !detachedBefore && next.questionnaire !== null && !hasInput(latest.current.form)
    setMessage(settled ? { area: 'foot', kind: 'done', text: inputSavedText } : null)
    // 分からない保存の後に元の値へ戻していた：書きかけがないので、届いていた内容に黙って替わらないよう知らせる
    if (!wrote && versionKey(next.questionnaire) !== shown) setArrival(arrivalText(next))
  }

  // ---- 重い操作 ----
  const openConfirm = async () => {
    if (q === null || busy.current) return
    setOperation({ name: 'confirm', phase: 'sending' })
    busy.current = true
    let current = q
    let h = await loadHistory(current)
    if (live.current && h !== null && h.changeNumber !== current.changeNumber) {
      // 履歴のほうが新しい：読み直してから開く
      const next = await rereadForeign((d) => adopt(d))
      if (next?.questionnaire != null) {
        current = next.questionnaire
        h = await loadHistory(current)
      }
    }
    if (!live.current) return
    busy.current = false
    if (latest.current.view?.phase !== 'ok') return setOperation(null)
    // 応答を待った後の描画では、窓が出てからフォーカスが［やめる］へ移る（Dialog の useEffect）までに間が空き、混むと後ろの画面に残って見える。
    // flushSync なら、窓を出すのとフォーカスを移すのが、ほかの処理を挟まずに終わる（UI-5-4・7-6）
    flushSync(() => {
      setOperation(null)
      setMessage(null)
      setDialog({ kind: 'confirm', q: current, history: h === null ? { status: 'failed' } : { status: 'ok', data: h }, notice: null })
    })
  }
  const confirm = (of: Questionnaire) => {
    const { questionnaireId, body } = base(of.questionnaireId, of.changeNumber, newId())
    void run('confirm', () => confirmQuestionnaire(questionnaireId, body), async (r, again) => {
      if (r.kind === 'ok') setSavedAs([])
      if (r.kind === 'ok') return succeeded(questionnaireId, r.value.changeNumber, { area: 'foot', kind: 'done', text: `問診を確認済みにしました（${now()}）。` })
      if (r.code !== 'questionnaire-changed') return refused('confirm', r, again, 'foot')
      const next = await rereadForeign((d) => adopt(d))
      const current = next?.questionnaire ?? null
      if (!live.current) return
      if (current === null) return refused('confirm', r, again, 'foot')
      const h = await loadHistory(current)
      if (!live.current) return
      const added = current.images.map((i, n) => (of.images.some((x) => x.imageId === i.imageId) || seenIds.has(i.imageId) ? null : `${n + 1}枚目`)).filter((x) => x !== null)
      setDialog({
        kind: 'confirm', q: current, history: h === null ? { status: 'failed' } : { status: 'ok', data: h },
        notice: `${
          again
            ? `${operations.confirm.notDone}問診が変わっています（${lastChange(current)}）。最新の内容を見てから、もう一度操作してください。`
            : `問診が、あなたが画面を開いた後に変わりました（${lastChange(current)}）。内容を読み直しました。見直してから、もう一度［確認済みにする］を押してください。`
        }${added.length === 0 ? '' : `新しい画像（${added.join('・')}）を、まだ見ていません。窓を閉じて画像の枠で見てから、もう一度確認済みにしてください。`}`,
      })
    })
  }
  const remove = (of: Questionnaire, imageId: string, value: { reasonKind: RemovalReason; reason?: string; disposition?: 'awaiting_transfer' | 'set_aside' }) => {
    const { questionnaireId, body } = base(of.questionnaireId, of.changeNumber, newId())
    void run('remove', () => removeImage(questionnaireId, imageId, { ...body, ...value }), async (r, again) => {
      if (r.kind === 'problem') return refused('remove', r, again, 'images')
      // 別の患者の画像を取り除いても、その画像から書き写した申告は残る（HZ-606）
      const left = value.reasonKind === 'wrong_patient' && of.entry !== null ? '書き写した申告は残っています。別の患者の申告でないか、紙と見比べてください。' : ''
      await succeeded(questionnaireId, r.value.changeNumber, { area: 'images', kind: 'done', text: `画像を取り除きました（${now()}）。${left}` })
    })
  }
  const unlink = (of: Questionnaire, value: { reason: string; disposition: 'awaiting_relink' | 'set_aside' }) => {
    const { questionnaireId, body } = base(of.questionnaireId, of.changeNumber, newId())
    void run('unlink', () => unlinkQuestionnaire(questionnaireId, { ...body, ...value }), async (r, again) => {
      if (r.kind === 'problem') return refused('unlink', r, again, 'images')
      // 取り消した問診の書きかけは残さない（窓で知らせてある）
      setForm(cleanForm)
      setHistoryOpen(false)
      await succeeded(questionnaireId, r.value.changeNumber, { area: 'images', kind: 'done', text: `結び付けを取り消しました（${now()}）。` }, undefined, 'unlinked')
    })
  }
  const link = (value: { questionnaireId: string; expectedChangeNumber: number }) => {
    const requestId = newId()
    void run('link', () => linkQuestionnaire(encounterId, { requestId, patientId, ...value }), async (r, again) => {
      if (r.kind === 'ok')
        return succeeded(value.questionnaireId, r.value.changeNumber, { area: 'images', kind: 'done', text: `問診を結び付けました（${now()}）。確認は引き継がれていません。画像と書き写しを見比べて、確認済みにしてください。` }, undefined, null, rereadForeign)
      if (r.code !== 'questionnaire-changed') return refused('link', r, again, 'images')
      setDialog((d) => ({
        kind: 'link', reload: (d?.kind === 'link' ? d.reload : 0) + 1,
        notice: again
          ? `${operations.link.notDone}選んだ問診が変わっています。最新の内容を見てから、もう一度操作してください。`
          : '選んだ問診が、あなたが画面を開いた後に変わりました。内容を読み直しました。見直してから、もう一度［問診を結び付ける］を押してください。',
      }))
    })
  }
  const transfer = (of: Questionnaire | null, sourceImageId: string) => {
    const requestId = newId()
    const send = onQuestionnaire(of, (id, n) => transferImage(id, { ...base(id, n, requestId).body, sourceImageId }))
    void run('transfer', send, async (r, again) => {
      if (r.kind === 'problem') return refused('transfer', r, again, 'images')
      await succeeded(r.value.questionnaireId, r.value.changeNumber, { area: 'images', kind: 'done', text: `画像を移しました（${now()}）。画像の氏名・生年月日を、下の「見比べる患者」と見比べてください。` }, () => setSelected(r.value.imageId), r.value.imageId)
    })
  }

  // ---- フォーカス（17.12） ----
  const [focusField, setFocusField] = useState(0)
  const ready = view.phase === 'ok' && items !== 'loading' && (fromNutrition || encounter !== 'loading')
  const firstFocus = useRef(false)
  const editable = canWrite && !cancelled
  const focusFirst = useCallback(() => {
    const current = latest.current.q
    if (!editable) return headingRef.current?.focus()
    if (current === null) return attachRef.current?.focus()
    // 確かめ直す問診は、変更の表から読ませる：欄へ移すと面が下へ送られ、「あり→なし」に気づかないまま始まる（17.3・17.12）
    if (current.confirmation.state === 'changed-after-confirmation') {
      if (formRef.current !== null) formRef.current.scrollTop = 0
      return changesRef.current?.focus({ preventScroll: true })
    }
    const first = standardOrder.find((k) => current.unansweredStandardKinds.includes(k))
    const item = first === undefined || typeof items === 'string' ? undefined : items.find((i) => i.standardKind === first)
    const field = item === undefined ? null : formRef.current?.querySelector<HTMLElement>(`[data-field="${CSS.escape(item.itemId)}"] input`)
    ;(field ?? headingRef.current)?.focus()
  }, [editable, items])
  useEffect(() => {
    if (!ready || firstFocus.current) return
    firstFocus.current = true
    // 読み終える前に職員が動かしたフォーカスは奪わない
    if (document.activeElement !== null && document.activeElement !== document.body) return
    // 読み込み中に打った・押した人の欄・ボタンへは移さない：続けて打った空白で「あり」が選ばれ、紙にない申告が残る（17.12。HZ-610。#1248 と同じ形）
    if (usedSinceSend.current && latest.current.q?.confirmation.state !== 'changed-after-confirmation') headingRef.current?.focus()
    else focusFirst()
  }, [ready, focusFirst])
  // 問診を始めた・画像を付けた後に1回だけ移す。focusFirst は項目の一覧を読み直すたびに替わるので、当てた回を覚えておく：
  // もう一度当てると、書いている間に「あり」へ移り、打った空白で選ばれる。待つ間に職員が移したフォーカスも奪わない（UI-7-6）。
  // 待つ間に押した・打ったときも移さない（フォーカスは下の知らせへ移る。17.12。#1248）
  const focusApplied = useRef(0)
  useEffect(() => {
    if (focusField === focusApplied.current || items === 'loading') return
    focusApplied.current = focusField
    if (usedSinceSend.current) return
    const active = document.activeElement
    if (active === null || active === document.body || active === attachRef.current) focusFirst()
  }, [focusField, focusFirst, items])
  // 窓を閉じた後（やめる・結果が分からないまま閉じる）：開く前のボタンが押せずフォーカスが body に落ちたら、置き直す（UI-7-6）。
  // ［確認済みにする］は、履歴を読む間に押せなくなるので、窓が戻し先を覚えられない
  const hasDialog = dialog !== null
  useEffect(() => {
    const opened = hadDialog.current
    hadDialog.current = hasDialog
    if (!opened || hasDialog || (operation !== null && operation.phase !== 'closed') || (document.activeElement !== null && document.activeElement !== document.body)) return
    // 窓を閉じるのと知らせを出すのが同じ描画になったら、知らせを先に選ぶ（17.12。見出しに置くと、下の「知らせに移す」が働かない）
    ;(operation !== null ? closedRef.current : messageRef.current !== null ? messageRef.current : confirmRef.current?.disabled === false ? confirmRef.current : headingRef.current)?.focus()
  }, [hasDialog, operation])
  // 押したボタンが操作の結果で消えたら、知らせにフォーカスを移す（UI-7-6）
  useEffect(() => {
    if (message !== null && (document.activeElement === null || document.activeElement === document.body)) messageRef.current?.focus()
  }, [message])
  // 取り消された知らせ：書いていた欄が押せなくなってフォーカスを失うので、知らせに移す。［読み直す］は入力を捨てるので、そこには移さない（17.11）。
  // 欄が押せなくなるのと知らせが出るのは同じ描画で、ブラウザがフォーカスを body に落とすのはその後のことがあるので、押せない欄にある間も失ったとみなす
  useEffect(() => {
    const active = document.activeElement
    if (detached !== null && (active === null || active === document.body || active.matches(':disabled'))) detachedRef.current?.focus()
  }, [detached])
  // ［この入力を捨てる］は押すと消える：次の［この入力を捨てる］か［書き写しを保存する］へ移す（UI-7-6）
  const [discarded, setDiscarded] = useState(0)
  useEffect(() => {
    if (discarded === 0 || (document.activeElement !== null && document.activeElement !== document.body)) return
    ;(formRef.current?.querySelector<HTMLElement>('[data-discard]') ?? (saveRef.current?.disabled === false ? saveRef.current : headingRef.current))?.focus()
  }, [discarded])
  const unknownHere = operation?.phase === 'unknown' && (operation.name === 'attach' || operation.name === 'create') ? operation.name : null
  useEffect(() => {
    if (unknownHere !== null) unknownRef.current?.focus()
  }, [unknownHere])

  // ---- 表示 ----
  const encounterLine =
    typeof encounter !== 'object' ? (encounter === 'failed' ? '受付（時刻を読み込めませんでした）' : '') : acceptedText(encounter)
  const receptionText = fromNutrition ? '本日の受付' : encounterLine
  const linkKey = q === null ? '' : `${q.questionnaireId}:${q.linkNumber}`
  const seenIds = seen.link === linkKey ? seen.ids : noneSeen
  const markSeen = (imageId: string) => setSeen((s) => ({ link: linkKey, ids: new Set(s.link === linkKey ? s.ids : []).add(imageId) }))
  const images = q?.images ?? []
  const at = Math.max(0, images.findIndex((i) => i.imageId === selected))
  const image = images[at]
  const sending = operation?.phase === 'sending'
  const noWrite = !editable || locked
  const isEmpty = q !== null && isBlank(q)
  const checkUnknown = unknownHere !== null || (operation?.phase === 'sending' && operation.again === true)

  // すぐに読めたときは、読み込み中の表示（見出し・「読み込んでいます…」）を一瞬だけ挟まない。対象の患者は、その間も同じ場所に文で出す
  const reading = view.phase === 'loading' || view.phase === 'off'
  const title = (
    <>
      問診　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
    </>
  )
  const head = (
    <header className={styles.head}>
      <div className={styles.headText}>
      {reading && !slow ? (
        <p className={styles.title}>{title}</p>
      ) : (
        <h2 ref={headingRef} tabIndex={-1} className={styles.title}>
          {title}
        </h2>
      )}
      <span>{receptionText}</span>
      {/* 中身のない問診は、画像の面の「問診票（中身なし）。…」だけで知らせる（同じことを2か所に出さない） */}
      {q !== null && !blocked && !hasNoContent(q) && (
        <section aria-label="確認の状態" className={styles.line}>
          <ConfirmationLabel q={q} />
          <ConfirmerLine confirmation={q.confirmation} />
        </section>
      )}
      </div>
      <Button onClick={onBack}>{fromNutrition ? '栄養指導の一覧に戻る' : '受付一覧に戻る'}</Button>
    </header>
  )
  const rereadButton = (
    <Button variant="quiet" disabled={sending} onClick={() => void rereadByHand()}>
      読み直す
    </Button>
  )
  // 窓は面の中に置く：本体（mainWork）は最後の子に残りの高さを渡すので、面の隣に窓を置くと、窓を開いた間だけ面がつぶれる
  const shell = (body: ReactNode, foot?: ReactNode, dialogs?: ReactNode) => (
    <ZeroLook>
      <section aria-label="問診" className={styles.screen}>
        {head}
        {body}
        {foot}
        {dialogs}
      </section>
    </ZeroLook>
  )
  if (blocked) {
    return shell(
      <div className={styles.top}>
        <Notice kind="error">{blockedText}{dirty && '保存していない入力は、保存されていません。'}</Notice>
      </div>,
    )
  }
  const strip = (
    <section aria-label="見比べる患者" className={styles.strip}>
      <span className={styles.stripLead}>見比べる患者</span>
      <span className={styles.stripName}>{patient.name}</span>
      <span>{patient.nameKana}</span>
      <span className={styles.stripIds}>
        患者ID <PatientNumber value={patient.patientNumber} />　{formatBirth(patient.birthDate, patient.age)}　{sexLabels[patient.sex]}
      </span>
    </section>
  )
  // 読み終える前・読めないときも、見比べる患者の帯は同じ場所に出す（対象の患者が分からない間を作らない）
  if (data === null) {
    return shell(
      <div className={styles.grid}>
        <section aria-label="問診票の画像" className={styles.pane}>
          <div className={styles.imageBody}>
            {strip}
            {reading ? slow && <p>問診を読み込んでいます…</p> : <Notice kind="error">{view.phase === 'forbidden' ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。' : failedText}</Notice>}
            {!reading && <div className={styles.row}>{rereadButton}</div>}
          </div>
        </section>
      </div>,
    )
  }

  const shownForm = q ?? (detached !== null ? form.base : null)
  const hasFoot = shownForm !== null && canWrite
  // 問診がなくなると下の帯ごと消える：帯に出す知らせは、画像の面に出す（理由が分からないまま欄が消え、フォーカスが body に落ちる。UI-4-7・UI-7-6）
  const messageArea = message?.area === 'foot' && !hasFoot ? 'images' : message?.area
  const messageAt = (area: Message['area']) =>
    message !== null && messageArea === area && (
      <div ref={messageRef} tabIndex={-1} className={styles.focusable}>
        <Notice kind={message.kind}>{message.text}{message.more?.map((line) => <span key={line} className={styles.noticeLine}>{line}</span>)}</Notice>
      </div>
    )
  const closed = operation?.phase === 'closed' && operation.name !== 'save' ? operation.name : null
  // 変更の表があるときは、表の注意（17.10）が知らせる
  const arrivalHere = arrival !== null && !(fresh && q?.confirmation.state === 'changed-after-confirmation')
  const top = (
    <div className={styles.top}>
      {view.staleAt !== null && <StaleNotice staleAt={view.staleAt} readAt={view.readAt} />}
      {closed !== null && (
        <div ref={closedRef} tabIndex={-1} className={styles.focusable}>
          <Notice kind="error">{closedUnknownText(closed)}</Notice>
        </div>
      )}
      {detached !== null && (
        <div ref={detachedRef} tabIndex={-1} className={styles.focusable}>
          <Notice kind="warning">{detached}</Notice>
        </div>
      )}
      {arrivalHere && <Notice kind="warning">{arrival}</Notice>}
      {cancelled && canWrite && <Notice kind="warning">{cancelledText}</Notice>}
      {messageAt('top')}
    </div>
  )
  const kinds = canWrite && detached === null && (
    <div role="radiogroup" aria-label="添付する画像の種類" className={styles.radios}>
      {(['questionnaire', 'brought_document'] as const).map((k) => (
        <label key={k}>
          <input type="radio" name="questionnaire-image-kind" checked={kind === k} disabled={noWrite} onChange={() => setKind(k)} />
          {imageKindText[k]}
        </label>
      ))}
    </div>
  )
  const attachButton = (label: string, primary: boolean) => (
    <Button ref={attachRef} variant={primary ? 'primary' : 'normal'} disabled={noWrite} busy={sending && operation?.name === 'attach' && !checkUnknown} busyText="画像を添付しています…" onClick={() => fileRef.current?.click()}>
      {label}
    </Button>
  )
  const fileInput = editable && detached === null && (
    <input
      ref={fileRef} type="file" accept="image/jpeg,image/png" hidden disabled={noWrite}
      onChange={(e) => {
        const file = e.target.files?.[0]
        e.target.value = '' // 同じファイルをもう一度選べるように
        if (file !== undefined) attach(file)
      }}
    />
  )
  const imageNotices = (
    <>
      {messageAt('images')}
      {checkUnknown && (operation?.name === 'attach' || operation?.name === 'create') && (
        <div ref={unknownRef} tabIndex={-1} className={styles.focusable}>
          <Notice kind="error">
            {unknownText(operation.name)}
            <Button busy={sending} busyText="確かめています…" onClick={check}>{operations[operation.name].check}</Button>
          </Notice>
        </div>
      )}
    </>
  )
  const openLink = <Button variant="quiet" disabled={noWrite} onClick={() => setDialog({ kind: 'link', reload: 0, notice: null })}>結び付けを待つ問診から選ぶ</Button>
  const openTransfer = <Button variant="quiet" disabled={noWrite} onClick={() => setDialog({ kind: 'transfer', q })}>取り除いた画像から移す</Button>

  const imagePane = (
    <section aria-label="問診票の画像" className={styles.pane}>
      <div className={styles.paneTitle}>
        <span>画像（{images.length}枚）</span>
        <span className={styles.spacer} />
        {q !== null && kinds}
        {q !== null && canWrite && attachButton('画像を添付する', false)}
        {fileInput}
      </div>
      <div className={styles.imageBody}>
        {imageNotices}
        {strip}
        {q !== null && images.length > 0 && (
          <ImageViewer
            images={images} urlOf={(id) => imageUrl(q.questionnaireId, id, target)} selected={image?.imageId ?? null} onSelect={setSelected} seen={canWrite ? seenIds : undefined} onSeen={markSeen} onReasonRequired={block} onShown={setShownSrc} tall
          />
        )}
        {q !== null && images.length === 0 && <p>{isEmpty ? '問診票（中身なし）。画像も書き写しもありません。' : '画像はありません。'}</p>}
        {q === null && detached === null && (
          <div className={styles.stack}>
            <p className={styles.strong}>{fromNutrition ? 'この受付に問診はありません。同じ日の別の受付の問診は、ここには出ません。' : 'この受付に問診はありません。'}</p>
            {canWrite && (
              <>
                {kinds}
                <div className={styles.row}>
                  {attachButton(kind === 'questionnaire' ? '問診票の画像を添付する' : '持参の書類の画像を添付する', true)}
                  <Button disabled={noWrite} busy={sending && operation?.name === 'create' && !checkUnknown} busyText="問診を始めています…" onClick={start}>書き写しだけで始める</Button>
                </div>
                <div className={styles.row}>
                  {openLink}
                  {openTransfer}
                </div>
              </>
            )}
          </div>
        )}
        {(q === null || detached !== null) && <UnlinkedList unlinked={data.unlinked} />}
        {q !== null && canWrite && (
          <div className={styles.fixes}>
            {image !== undefined && (
              <>
                <span className={styles.note}>別の患者の問診票なら：</span>
                <Button variant="quiet" disabled={locked} onClick={() => setDialog({ kind: 'remove', q, image, n: at + 1, last: images.length === 1 })}>この画像を取り除く</Button>
              </>
            )}
            <Button variant="heavy" disabled={locked} onClick={() => setDialog({ kind: 'unlink', q })}>結び付けを取り消す</Button>
            <span className={styles.spacer} />
            {openTransfer}
          </div>
        )}
      </div>
    </section>
  )

  /** 欄の下の注記：書き写したとき・入力したときと、今の項目が違うこと（17.19 の6の1・2・6）。 */
  const itemNotes = (f: Field): string[] => {
    const copied = formBase?.entry?.answers.find((a) => a.itemId === f.key)?.itemName
    const typed = f.kind === 'free' || savedAway ? undefined : form.names[f.key]
    return [
      ...(copied !== undefined && copied !== f.name ? [copiedAsText(copied)] : []),
      ...(typed !== undefined && typed !== f.name ? [typedAsText(typed)] : []),
      ...(f.inactive === true ? [inactiveItemNote] : f.unlisted === 'added' ? [unlistedItemNote] : f.unlisted === 'unknown' ? [unknownItemNote] : []),
    ]
  }
  const missing = shownForm === null || typeof items === 'string' ? [] : standardOrder.filter((k) => shownForm.unansweredStandardKinds.includes(k) && !items.some((i) => i.standardKind === k))
  const entryPane = (
    <section aria-label="患者の申告（書き写し）" className={styles.pane}>
      <div className={styles.paneTitle}>
        <span>患者の申告（書き写し）</span>
        <span className={styles.spacer} />
        <span className={styles.note}>{view.readAt === null ? '' : `${formatTime(view.readAt)} 時点の内容`}</span>
        {rereadButton}
        {q !== null && <Button variant="quiet" aria-expanded={historyOpen} onClick={() => setHistoryOpen((o) => !o)}>{historyOpen ? '問診の履歴を閉じる' : '問診の履歴を開く'}</Button>}
      </div>
      {canWrite && (itemsStale || (notesOnTop && notes.length > 0)) && (
        <div className={styles.paneNotices}>
          <Notice kind="warning">
            {itemsStale && <span className={styles.noticeLine}>{itemsStaleText}</span>}
            {notesOnTop && notes.map((line) => <span key={line} className={styles.noticeLine}>{line}</span>)}
          </Notice>
        </div>
      )}
      <div ref={formRef} className={styles.paneBody}>
        {q === null && detached === null && <p>{canWrite ? '書き写しの欄は、問診を始めると出ます。' : '書き写しはありません。'}</p>}
        {q !== null && (
          <>
            <TimingMark q={q} />
            <ChangesBox q={q} history={history} titleRef={changesRef} />
            {historyOpen && (
              <section aria-label="問診の履歴" className={styles.card}>
                <h3 className={styles.boxTitle}>問診の履歴</h3>
                <HistoryPanel history={history} />
              </section>
            )}
          </>
        )}
        {shownForm !== null && !canWrite && (
          <>
            <p className={styles.note}>患者の申告です。アレルギー・服薬の記録とは別のものです。</p>
            <EntryRead q={shownForm} long />
          </>
        )}
        {shownForm !== null && canWrite && (
          <>
            <p className={styles.note}>書き写した申告です。アレルギー・服薬の記録は変わりません。紙に書かれていない項目は、選ばずに未入力のままにします。</p>
            {items === 'loading' && <p>問診の項目を読み込んでいます…</p>}
            {items === 'failed' && (
              <>
                <Notice kind="error">問診の項目を読み込めませんでした。書き写しを直せません。［読み直す］を押してください。</Notice>
                <EntryRead q={shownForm} />
              </>
            )}
            {missing.map((k) => <MissingField key={k} name={standardNames[k]} />)}
            {fields.map((f) => {
              const v = valueOf(f.key)
              const stored = storedValue(formBase, f.key)
              const differs = form.compare.includes(f.key) && form.touched[f.key] !== undefined && !sameValue(v, stored)
              return (
                <EntryField
                  key={f.key} field={f} value={v} notes={itemNotes(f)} disabled={!editable || (operation !== null && operation.phase === 'sending') || detached !== null || savedAway} onChange={(next) => touch(f.key, next)} onSave={() => void save()}
                  saved={differs ? (isAnswered(f, stored) ? valueText(stored.presence, stored.text === '' ? null : stored.text) : unanswered) : null}
                />
              )
            })}
            {orphans.map((o) => <OrphanField key={o.key} orphan={o} disabled={!editable || locked} onDiscard={() => discard(o.key)} />)}
            {needsReason && editable && (
              <TextField label="直す理由（確認済みの問診を直すとき必須。200字まで）" value={reason} disabled={locked} error={reasonError} fill className={styles.wideInput} ref={reasonRef} onChange={(e) => setReason(e.target.value)} onKeyDown={(e) => saveOnEnter(e, () => void save())} />
            )}
          </>
        )}
      </div>
    </section>
  )

  const confirmBlocker = q === null ? null : dirty ? '書き写しを保存すると押せます。' : isEmpty ? '画像も書き写しもないので押せません。' : q.confirmation.state === 'confirmed' ? '今の内容は確認済みです。' : null
  /** ［直す理由を入れる］：欄を面の中央まで送って（欄の名前と下の誤りも見せる）フォーカスを移す（17.5、UI-5-7）。 */
  const goToReason = () => {
    reasonRef.current?.scrollIntoView?.({ block: 'center' })
    reasonRef.current?.focus({ preventScroll: true })
  }
  const blockerText = saveBlocker === reasonBlocker && editable ? <><Button variant="quiet" disabled={locked} onClick={goToReason}>直す理由を入れる</Button>と保存できます。</> : saveBlocker
  const foot = hasFoot && (
    <footer className={styles.foot}>
      {messageAt('foot')}
      {savedAs.length > 0 && <Notice kind="warning">{savedAs.map((line) => <span key={line} className={styles.noticeLine}>{line}</span>)}</Notice>}
      <div className={styles.row}>
        <Button ref={saveRef} variant="primary" disabled={!canSave} busy={sending && operation?.name === 'save'} busyText="保存しています…" onClick={() => void save()}>書き写しを保存する</Button>
        <span className={styles.footText}>
          {dirty ? <><b>保存していない入力があります。</b> {blockerText}</> : shownForm.entry === null ? '書き写しはまだありません。' : `書き写し：第${shownForm.entry.versionNumber}版　${staffName(shownForm.entry.enteredBy)} ${formatTime(shownForm.entry.enteredAt)}`}
        </span>
        <span className={styles.spacer} />
        <span className={styles.footText}>{!cancelled && detached === null ? confirmBlocker : ''}</span>
        <Button ref={confirmRef} variant="heavy" disabled={noWrite || confirmBlocker !== null} onClick={() => void openConfirm()}>確認済みにする</Button>
      </div>
    </footer>
  )

  const common = { patient, operation, onCheck: check, onClose: operation === null ? () => setDialog(null) : closeDialog }
  return shell(
    <>
      {top}
      <div className={styles.grid}>
        {imagePane}
        {entryPane}
      </div>
    </>,
    foot,
    <>
      {dialog?.kind === 'confirm' && <ConfirmDialog {...common} q={dialog.q} history={dialog.history} notice={dialog.notice} seen={seenIds} receptionText={receptionText} me={me} onConfirm={() => confirm(dialog.q)} />}
      {dialog?.kind === 'remove' && (
        <RemoveDialog {...common} image={dialog.image} n={dialog.n} src={image?.imageId === dialog.image.imageId ? shownSrc : null} last={dialog.last} hasEntry={dialog.q.entry !== null} onRemove={(v) => remove(dialog.q, dialog.image.imageId, v)} onUnlink={() => setDialog({ kind: 'unlink', q: dialog.q })} />
      )}
      {dialog?.kind === 'unlink' && <UnlinkDialog {...common} q={dialog.q} receptionText={receptionText} unsaved={dirty} onUnlink={(v) => unlink(dialog.q, v)} />}
      {dialog?.kind === 'link' && <LinkDialog {...common} receptionText={receptionText} reload={dialog.reload} notice={dialog.notice} onLink={link} />}
      {dialog?.kind === 'transfer' && <TransferDialog {...common} receptionText={receptionText} q={dialog.q} onTransfer={(id) => transfer(dialog.q, id)} />}
    </>,
  )
}
const noneSeen: ReadonlySet<string> = new Set()
const reasonBlocker = '直す理由を入れると保存できます。'
/** どの問診の、どの変更まで見せているか。 */
const versionKey = (q: Questionnaire | null) => (q === null ? '' : `${q.questionnaireId}:${q.changeNumber}`)
