// 画面Cの節I（保険・資格確認）と入力の段 I1、確かめのダイアログ K-I2〜I4、画面Cの保険の知らせ（docs/specs/insurance.md 13節）。
// 見本：design/mocks/insurance.html・insurance-dialogs.html。
// - 書き込みのパスの患者と本文の patientId は、節Iを読んだ回（画面Cを開いた回の PatientRef）の値だけを使う（13.6節。HZ-013）。
//   件の ID・expectedVersionId・確かめ終わりの versionId は、押した件・版の行が持つ値から取る。
// - 操作の出し分け（insurance.record）は表示の補助で、許可はサーバーが決める。
// - 409・結果が分からないときは、入力を残し、知らせを出し、読み直す。自動で送り直さない（13.10節）。
import { useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { UnauthorizedError } from '../../auth/session'
import { ForbiddenError, NetworkError, type ApiResult, type PatientId } from '../api'
import { formatBirth, formatPatientNumber, sexLabels } from '../format'
import type { Sex } from '../format'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogPatient, Mark, Notice, Panel, SelectField, StateLabel, Table, TextArea, TextField, formatDateTime, formatTime } from '../../ui'
import { verificationMethods, type VerificationMethod } from '../../reception/insuranceApi'
import {
  acknowledgeInsuranceReview,
  correctInsurance,
  recordInsurance,
  retractInsurance,
  verifyInsurance,
  type CorrectBody,
  type FieldsBody,
  type InsuranceFieldKey,
  type InsuranceKind,
  type InsuranceList,
  type InsuranceVersion,
  type PatientInsurance,
  type RecordBody,
  type RetractBody,
  type VerifyBody,
  type WriteResult,
} from './api'
import {
  changeKindText,
  changesText,
  clinicToday,
  fieldValueText,
  fullText,
  insuranceFieldLabels,
  insuranceKindLabels,
  kindFields,
  methodText,
  numbersOf,
  pendingCount,
  pendingLabel,
  pendingVersions,
  periodOf,
  staffName,
  todayValidity,
  verificationHistoryText,
  verificationText,
  versionsOldFirst,
} from './text'
import type { InsuranceView } from './useInsuranceRead'
import styles from './InsuranceSection.module.css'

/** 対象の患者（開いた回の値。見出しとダイアログの対象の患者の枠に出す）。 */
export type InsuranceWho = {
  readonly patientId: PatientId
  readonly name: string
  readonly nameKana: string
  readonly patientNumber: string
  readonly birthDate: string
  readonly age: number
  readonly sex: Sex
}

/** 節Iの中でフォーカスを移す先（画面Gの行の版、画面Cの知らせの［保険・資格確認の節に移る］）。n は頼んだ回の印。 */
export type InsuranceFocus = { readonly versionId: string | null; readonly n: number }

const newRequestId = () => crypto.randomUUID()

// ---------- 入力の形と確かめ（13.5節） ----------

type Form = { readonly [K in InsuranceFieldKey]: string }

const emptyForm: Form = { insurerNumber: '', insuredSymbol: '', insuredNumber: '', insuredBranch: '', insuredRelationship: '', payerNumber: '', recipientNumber: '', validFrom: '', validTo: '' }

function formOf(v: InsuranceVersion): Form {
  const f = (x: string | null) => x ?? ''
  return {
    insurerNumber: f(v.insurerNumber),
    insuredSymbol: f(v.insuredSymbol),
    insuredNumber: f(v.insuredNumber),
    insuredBranch: f(v.insuredBranch),
    insuredRelationship: f(v.insuredRelationship),
    payerNumber: f(v.payerNumber),
    recipientNumber: f(v.recipientNumber),
    validFrom: v.validFrom === null ? '' : v.validFrom.replaceAll('-', '/'),
    validTo: v.validTo === null ? '' : v.validTo.replaceAll('-', '/'),
  }
}

/** 全角の数字・空白・ハイフンはサーバーが整える（4.2節）ので、桁の確かめはそれを除いた形で行う。 */
const digits = (s: string) => s.normalize('NFKC').replace(/[\s\-‐‑–—−－]/g, '')

/** 日付の欄（YYYY/MM/DD・YYYY-MM-DD・YYYYMMDD）を YYYY-MM-DD にする。空は null、読めなければ 'error'。 */
function parseDay(text: string): string | null | 'error' {
  const t = text.normalize('NFKC').trim()
  if (t === '') return null
  const m = /^(\d{4})[/-](\d{1,2})[/-](\d{1,2})$/.exec(t) ?? /^(\d{4})(\d{2})(\d{2})$/.exec(t)
  if (m === null) return 'error'
  const y = Number(m[1])
  const mo = Number(m[2])
  const d = Number(m[3])
  const date = new Date(Date.UTC(y, mo - 1, d))
  if (date.getUTCFullYear() !== y || date.getUTCMonth() !== mo - 1 || date.getUTCDate() !== d) return 'error'
  return `${m[1]}-${String(mo).padStart(2, '0')}-${String(d).padStart(2, '0')}`
}

const opt = (s: string) => (s.trim() === '' ? null : s.trim())

/** 送る項目（種類に合わない項目は null。5.2節）。日付が読めないときは null（確かめで止める）。 */
function fieldsOf(kind: InsuranceKind, f: Form): FieldsBody {
  const day = (s: string) => {
    const d = parseDay(s)
    return d === 'error' ? null : d
  }
  const medical = kind === 'medical'
  return {
    insurerNumber: medical ? opt(f.insurerNumber) : null,
    insuredSymbol: medical ? opt(f.insuredSymbol) : null,
    insuredNumber: medical ? opt(f.insuredNumber) : null,
    insuredBranch: medical ? opt(f.insuredBranch) : null,
    insuredRelationship: medical ? opt(f.insuredRelationship) : null,
    payerNumber: medical ? null : opt(f.payerNumber),
    recipientNumber: medical ? null : opt(f.recipientNumber),
    validFrom: day(f.validFrom),
    validTo: day(f.validTo),
  }
}

type Errors = Partial<Record<InsuranceFieldKey | 'verifiedOn' | 'method' | 'reason', string>>

/** 画面で確かめるのは、空の必須の欄・桁数・日付の形・開始日 ≦ 終了日だけ（13.5節）。 */
function validate(kind: InsuranceKind, f: Form): Errors {
  const e: Errors = {}
  if (kind === 'medical') {
    if (!/^(\d{6}|\d{8})$/.test(digits(f.insurerNumber))) e.insurerNumber = '保険者番号は6桁か8桁の数字で入れてください（例：06000003）。'
    if (f.insuredNumber.trim() === '') e.insuredNumber = '番号を入れてください（証の「番号」の欄）。'
    if (digits(f.insuredBranch) !== '' && !/^\d{2}$/.test(digits(f.insuredBranch))) e.insuredBranch = '枝番は2桁の数字で入れてください（例：00）。証になければ空にします。'
    if (f.insuredRelationship !== 'insured' && f.insuredRelationship !== 'dependent') e.insuredRelationship = '本人か家族を選んでください。'
  } else {
    if (!/^\d{8}$/.test(digits(f.payerNumber))) e.payerNumber = '公費負担者番号は8桁の数字で入れてください（例：54000004）。'
    if (digits(f.recipientNumber) !== '' && !/^\d{7}$/.test(digits(f.recipientNumber))) e.recipientNumber = '受給者番号は7桁の数字で入れてください（例：0000001）。ないときは空にします。'
  }
  const from = parseDay(f.validFrom)
  const to = parseDay(f.validTo)
  if (from === 'error') e.validFrom = '開始日は 2026/12/01 の形で入れてください。'
  if (to === 'error') e.validTo = '終了日は 2026/12/01 の形で入れてください。'
  if (typeof from === 'string' && from !== 'error' && typeof to === 'string' && to !== 'error' && from > to) e.validTo = '終了日は開始日と同じ日か、後の日で入れてください。'
  return e
}

/** 確かめた日（今日を入れておく。今日より後の日は送らない。13.5節）。 */
function validateVerification(verifiedOn: string, method: string): Errors {
  const e: Errors = {}
  const d = parseDay(verifiedOn)
  if (d === null || d === 'error') e.verifiedOn = '確かめた日は 2026/12/01 の形で入れてください。'
  else if (d > clinicToday()) e.verifiedOn = '確かめた日は今日より前の日で入れてください。'
  if (method === '') e.method = '方法を選んでください。'
  return e
}

const todayText = () => clinicToday().replaceAll('-', '/')

// ---------- 書き込みの結果の読み分け（13.10節） ----------

type Failure =
  | { kind: 'gone' }
  | { kind: 'mismatch' }
  | { kind: 'notfound' }
  | { kind: 'conflict'; by: string | null; at: string | null }
  | { kind: 'retracted' }
  | { kind: 'duplicate'; insuranceId: string | null }
  | { kind: 'reused' }
  | { kind: 'unknown' }
  | { kind: 'invalid'; errors: Record<string, string> }
  | { kind: 'forbidden' }
  | { kind: 'other' }

type Sent<T> = { ok: true; status: number; value: T } | { ok: false; failure: Failure }

async function send<T>(run: () => Promise<ApiResult<T>>, onUnauthorized: () => void): Promise<Sent<T>> {
  try {
    const r = await run()
    if (r.ok) return { ok: true, status: r.status, value: r.value }
    const p = r.problem
    if (p.status === 409 && p.type === 'patient-mismatch') return { ok: false, failure: { kind: 'mismatch' } }
    if (p.status === 404) return { ok: false, failure: { kind: 'notfound' } }
    if (p.status === 409 && p.type === 'version-conflict') {
      const by = typeof p.body.recordedBy === 'object' && p.body.recordedBy !== null ? (p.body.recordedBy as Record<string, unknown>).displayName : null
      return { ok: false, failure: { kind: 'conflict', by: typeof by === 'string' ? by : null, at: typeof p.body.recordedAt === 'string' ? p.body.recordedAt : null } }
    }
    if (p.status === 409 && p.type === 'insurance-retracted') return { ok: false, failure: { kind: 'retracted' } }
    if (p.status === 409 && p.type === 'insurance-duplicate') return { ok: false, failure: { kind: 'duplicate', insuranceId: typeof p.body.insuranceId === 'string' ? p.body.insuranceId : null } }
    if (p.status === 409 && p.type === 'request-id-reused') return { ok: false, failure: { kind: 'reused' } }
    if (p.status === 400) return { ok: false, failure: { kind: 'invalid', errors: p.errors } }
    // 503（commit-outcome-unknown・temporarily-unavailable）と 500 は、記録できたかどうか分からないものとして扱う（同じ要求で確かめ直せる）。
    if (p.status >= 500) return { ok: false, failure: { kind: 'unknown' } }
    return { ok: false, failure: { kind: 'other' } }
  } catch (e) {
    if (e instanceof UnauthorizedError) {
      onUnauthorized()
      return { ok: false, failure: { kind: 'gone' } }
    }
    if (e instanceof ForbiddenError) return { ok: false, failure: { kind: 'forbidden' } }
    if (e instanceof NetworkError) return { ok: false, failure: { kind: 'unknown' } }
    return { ok: false, failure: { kind: 'other' } }
  }
}

const texts = {
  mismatch: 'この画面は、開いている患者と合いません。記録していません。患者を開き直してください。',
  notfound: '対象の保険が見つかりませんでした。記録していません。最新の内容を読み直しました。',
  retracted: 'この保険は既に取り消されています。記録していません。',
  unknown: '記録できたかどうか確かめられませんでした。入力は残っています。［記録されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には記録されません）。',
  reusedInsurance: 'この入力の画面から、既に保険が記録されています。入力とは違う内容かもしれません。一覧の保険を確かめ、違っていれば［直す］で直してください。',
  reusedVerification: 'この入力の画面から、既に資格確認が記録されています。入力とは違う内容かもしれません。［履歴を表示］で資格確認の記録を確かめ、違っていれば［入力を捨てる］を押してから、正しい日と方法で記録し直してください。',
  forbidden: 'この操作をする権限がありません。必要なら管理者に頼んでください。',
  other: '記録できませんでした。時間をおいてもう一度操作してください。',
  invalid: '入力を確かめてください。',
}

function conflictText(f: { by: string | null; at: string | null }, myName: string): string {
  const at = f.at === null ? '' : `（${formatTime(f.at)}）`
  if (f.by !== null && f.by === myName) return `この保険は、別の画面であなたが先に変更しています${at}。この画面の入力はまだ記録していません。`
  return `別の職員（${f.by ?? '別の職員'}）が先にこの保険を変更しました${at}。あなたの入力はまだ記録していません。入力は残っています。最新の内容と見比べてから、もう一度［訂正を確かめる］を押してください。`
}

/** 400 の欄ごとの誤り（サーバーの欄の名前）を、画面の欄に当てる。 */
function serverErrors(errors: Record<string, string>): Errors {
  const e: Errors = {}
  for (const [key, message] of Object.entries(errors)) {
    if (key in insuranceFieldLabels || key === 'verifiedOn' || key === 'method' || key === 'reason') e[key as keyof Errors] = message
  }
  return e
}

// ---------- 段とダイアログの状態 ----------

/** 段の進み具合。input：入れている、sending：送っている、unknown：結果が分からない、reused・mismatch：送り直さず捨てるだけ。 */
type Phase = 'input' | 'sending' | 'unknown' | 'reused' | 'mismatch'

type Banner = { readonly kind: 'error' | 'warning'; readonly text: string }

type RecordStage = {
  readonly type: 'record'
  readonly kind: InsuranceKind
  readonly requestId: string
  readonly form: Form
  readonly withVerify: boolean
  readonly verifiedOn: string
  readonly method: VerificationMethod | ''
  readonly errors: Errors
  readonly phase: Phase
  readonly banner: Banner | null
  readonly touched: boolean
  readonly sent: RecordBody | null
}

/** 他の職員が変えた項目（13.10節の「別の職員の訂正」）。 */
type Others = Partial<Record<InsuranceFieldKey, { readonly theirs: string | null; readonly yours: string | null }>>

type EditStage = {
  readonly type: 'edit'
  readonly insuranceId: string
  readonly kind: InsuranceKind
  /** 入力の基にした版（段を開いたときの今の版。version-conflict の後は読み直した新しい今の版）。 */
  readonly base: InsuranceVersion
  readonly form: Form
  readonly reason: string
  readonly errors: Errors
  readonly others: Others
  readonly phase: Phase
  readonly banner: Banner | null
  readonly touched: boolean
  readonly sent: CorrectBody | null
}

type VerifyStage = {
  readonly type: 'verify'
  readonly insuranceId: string
  readonly requestId: string
  readonly verifiedOn: string
  readonly method: VerificationMethod | ''
  readonly errors: Errors
  readonly phase: Phase
  readonly banner: Banner | null
  readonly touched: boolean
  readonly sent: VerifyBody | null
}

type Stage = RecordStage | EditStage | VerifyStage

/**
 * 入力の段（記録・直す・資格確認）。画面Cを開いた回の間は Workspace が持ち、患者を探す画面などへ移って戻っても残す。
 * 別の患者を開くときは、保存していない入力として知らせてから捨てる（13.6節。UI-3-8）。
 */
export type InsuranceStage = Stage

type DialogState =
  | { readonly type: 'correct'; readonly body: CorrectBody; readonly base: InsuranceVersion; readonly kind: InsuranceKind; readonly sending: boolean }
  | {
      readonly type: 'retract'
      readonly insurance: PatientInsurance
      readonly reason: string
      readonly phase: Phase
      readonly banner: Banner | null
      readonly sent: RetractBody | null
    }
  | { readonly type: 'ack'; readonly insurance: PatientInsurance; readonly version: InsuranceVersion; readonly before: InsuranceVersion | undefined; readonly sending: boolean; readonly error: string | null }

type Message = { readonly kind: 'done' | 'warning' | 'error'; readonly text: string; readonly n: number }

type Props = {
  readonly who: InsuranceWho
  readonly view: InsuranceView
  /** 書く権限（insurance.record）。医師・看護師には操作を出さない（13.4節）。 */
  readonly canWrite: boolean
  /** 今は記録・変更させない理由（登録の重複の候補を照らし合わせている間。#1499・HZ-005）。書き込みの操作を出さず、書ける職員に理由を出す。 */
  readonly blockedReason?: string
  /** この職員の表示名（version-conflict・確かめ終わりの 200 で「あなた」かを見分ける）。 */
  readonly myName: string
  readonly onReread: () => Promise<InsuranceList | null>
  readonly onRetry: () => void
  /** 入力の段（開いた回の間 Workspace が持つ）。 */
  readonly stage: InsuranceStage | null
  readonly onStageChange: (stage: InsuranceStage | null) => void
  /** ダイアログ（取り消すの理由など）に保存していない入力があるか。段の入力は stageDirty で Workspace が見る。 */
  readonly onDirtyChange: (dirty: boolean) => void
  /** 確かめ終わりを記録した後（行き先の列の件数を読み直す。13.8節）。 */
  readonly onReviewRecorded: () => void
  readonly onUnauthorized: () => void
  readonly focus: InsuranceFocus | null
  readonly onFocusDone: () => void
}

const whoText = (who: InsuranceWho) => `${who.name}（患者ID ${formatPatientNumber(who.patientNumber)}）`

/** 画面Cの節I（13.4節）。 */
export function InsuranceSection(props: Props) {
  const { who, view, blockedReason, myName, onReread, onDirtyChange, onReviewRecorded, onUnauthorized, focus, onFocusDone } = props
  const canWrite = props.canWrite && blockedReason === undefined
  const stageState = props.stage
  const setStage = props.onStageChange
  // 読み直した後、有効でなくなった件の段（直す・資格確認）は出さない（取り消された件に入力を残さない。13.10節の insurance-retracted）。
  const stage =
    stageState !== null && stageState.type !== 'record' && view.phase === 'ok' && !view.data.insurances.some((i) => i.insuranceId === stageState.insuranceId && i.current.status === 'active')
      ? null
      : stageState
  const [dialog, setDialog] = useState<DialogState | null>(null)
  const [message, setMessage] = useState<Message | null>(null)
  /** 足した・直した件に残す「記録しました（10:02）」（次の読み直しまで。UI-4-7）。 */
  const [done, setDone] = useState<{ insuranceId: string; text: string } | null>(null)
  /** insurance-duplicate の後に印を付ける件（13.10節）。 */
  const [duplicateOf, setDuplicateOf] = useState<string | null>(null)
  /** version-conflict の後に「変わりました」を付ける件（13.10節）。 */
  const [changed, setChanged] = useState<{ insuranceId: string; text: string } | null>(null)
  const [showHistory, setShowHistory] = useState(false)
  const rootRef = useRef<HTMLDivElement>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const seq = useRef(0)

  const dirty = dialog !== null && dialog.type === 'retract' && (dialog.reason.trim() !== '' || dialog.phase !== 'input')
  useEffect(() => {
    onDirtyChange(dirty)
    return () => onDirtyChange(false)
  }, [dirty, onDirtyChange])

  // 知らせを出したら知らせにフォーカスを移す（ダイアログを閉じて押したボタンが無くなったとき。UI-7-6・13.10）。
  useEffect(() => {
    if (message !== null) messageRef.current?.focus()
  }, [message])

  const data = view.phase === 'ok' ? view.data : null

  // 画面Gの行・画面Cの知らせから来たら、その版の確かめ待ちの行（なければ節の見出し）にフォーカスを移す（13.9節）。
  useEffect(() => {
    if (focus === null || data === null) return
    const root = rootRef.current
    if (root === null) return
    const row = focus.versionId === null ? null : root.querySelector<HTMLElement>(`[data-pending-version="${CSS.escape(focus.versionId)}"]`)
    const target = row ?? root.querySelector<HTMLElement>('h2')
    if (target !== null) {
      if (target.tabIndex < 0 && target.tagName === 'H2') target.tabIndex = -1
      target.focus()
      target.scrollIntoView?.({ block: 'center' })
    }
    onFocusDone()
  }, [focus, data, onFocusDone])

  const say = (kind: Message['kind'], text: string) => setMessage({ kind, text, n: ++seq.current })


  if (view.phase === 'off') {
    return (
      <section aria-label="保険・資格確認" className={styles.off}>
        <p>保険・資格確認：この職種では表示しない</p>
      </section>
    )
  }

  const time = view.phase === 'ok' ? `（${formatTime(view.at)} 時点）` : ''
  const title = `保険・資格確認${time}`
  const blocked = blockedReason !== undefined && props.canWrite && <p className={styles.text}>{blockedReason}</p>

  if (view.phase !== 'ok') {
    return (
      <div ref={rootRef}>
        <Panel title={title}>
          {blocked}
          {view.phase === 'loading' ? (
            <p role="status">保険を読み込んでいます…</p>
          ) : (
            <Notice kind="error">
              保険を読み込めませんでした（記録がないのではありません）。［読み直す］を押してください。
              <Button onClick={props.onRetry}>読み直す</Button>
            </Notice>
          )}
        </Panel>
      </div>
    )
  }

  const list = view.data.insurances
  const active = (k: InsuranceKind) => list.filter((i) => i.kind === k && i.current.status === 'active')
  const retractedPending = list.filter((i) => i.current.status === 'retracted' && pendingVersions(i).length > 0)
  const retractedPendingCount = retractedPending.reduce((n, i) => n + pendingVersions(i).length, 0)
  const busy = stage !== null

  const afterWrite = async () => {
    setDuplicateOf(null)
    setChanged(null)
    return onReread()
  }

  // ---------- 記録（13.5節） ----------

  const submitRecord = async (s: RecordStage, resend: boolean) => {
    let body: RecordBody
    if (resend && s.sent !== null) body = s.sent
    else {
      const errors = { ...validate(s.kind, s.form), ...(s.withVerify ? validateVerification(s.verifiedOn, s.method) : {}) }
      if (Object.keys(errors).length > 0) {
        setStage({ ...s, errors })
        return
      }
      body = { patientId: who.patientId, requestId: s.requestId, kind: s.kind, ...fieldsOf(s.kind, s.form) }
    }
    setStage({ ...s, phase: 'sending', banner: null, errors: {}, sent: body })
    const r = await send<WriteResult>(() => recordInsurance(who.patientId, body), onUnauthorized)
    if (!r.ok) {
      // 送る前の入力の誤りは直してから送っているので、古い誤りの文を残さない（送り直しの段で、直した欄に古い誤りが出ないように）。
      handleStageFailure(r.failure, { ...s, errors: {}, sent: body }, 'insurance')
      return
    }
    const at = formatTime(new Date())
    const insuranceId = r.value.insuranceId
    if (s.withVerify && s.method !== '') {
      const verifiedOn = parseDay(s.verifiedOn)
      const vbody: VerifyBody = { patientId: who.patientId, requestId: newRequestId(), verifiedOn: typeof verifiedOn === 'string' ? verifiedOn : clinicToday(), method: s.method }
      const v = await send(() => verifyInsurance(who.patientId, insuranceId, vbody), onUnauthorized)
      if (!v.ok) {
        // 記録はできているので記録の入力は閉じ、入れた日・方法をその件の資格確認の入力に入れて開いておく（13.5節）。
        setStage({ type: 'verify', insuranceId, requestId: newRequestId(), verifiedOn: s.verifiedOn, method: s.method, errors: {}, phase: 'input', banner: null, touched: true, sent: null })
        say('warning', `保険を記録しました（${at}）。資格確認は記録できませんでした。その保険の［資格確認を記録する］で記録してください。`)
        await afterWrite()
        return
      }
    }
    setStage(null)
    setDone({ insuranceId, text: `記録しました（${at}）` })
    await afterWrite()
  }

  // ---------- 資格確認（13.5節） ----------

  const submitVerify = async (s: VerifyStage, resend: boolean) => {
    let body: VerifyBody
    if (resend && s.sent !== null) body = s.sent
    else {
      const errors = validateVerification(s.verifiedOn, s.method)
      if (Object.keys(errors).length > 0 || s.method === '') {
        setStage({ ...s, errors })
        return
      }
      const day = parseDay(s.verifiedOn)
      body = { patientId: who.patientId, requestId: s.requestId, verifiedOn: typeof day === 'string' ? day : clinicToday(), method: s.method }
    }
    setStage({ ...s, phase: 'sending', banner: null, errors: {}, sent: body })
    const r = await send(() => verifyInsurance(who.patientId, s.insuranceId, body), onUnauthorized)
    if (!r.ok) {
      handleStageFailure(r.failure, { ...s, errors: {}, sent: body }, 'verification')
      return
    }
    setStage(null)
    setDone({ insuranceId: s.insuranceId, text: `記録しました（${formatTime(new Date())}）` })
    await afterWrite()
  }

  // ---------- 直す（13.8節） ----------

  const confirmEdit = (s: EditStage) => {
    const errors = validate(s.kind, s.form)
    if (Object.keys(errors).length > 0) {
      setStage({ ...s, errors })
      return
    }
    const body: CorrectBody = { patientId: who.patientId, expectedVersionId: s.base.versionId, ...fieldsOf(s.kind, s.form), reason: opt(s.reason) }
    setStage({ ...s, errors: {} })
    setDialog({ type: 'correct', body, base: s.base, kind: s.kind, sending: false })
  }

  const submitCorrect = async (s: EditStage, body: CorrectBody) => {
    setDialog((d) => (d !== null && d.type === 'correct' ? { ...d, sending: true } : d))
    setStage({ ...s, phase: 'sending', banner: null, sent: body })
    const r = await send<WriteResult>(() => correctInsurance(who.patientId, s.insuranceId, body), onUnauthorized)
    setDialog(null)
    if (!r.ok) {
      if (r.failure.kind === 'conflict') {
        // 入力を残し、入力の基にする版を読み直した新しい今の版に替える（残った入力そのものは書き換えない。13.10節）。
        say('warning', conflictText(r.failure, myName))
        const fresh = await afterWrite()
        const now = fresh?.insurances.find((i) => i.insuranceId === s.insuranceId)
        if (now === undefined || now.current.status !== 'active') {
          setStage(null)
          return
        }
        const others: Others = {}
        const yours = fieldsOf(s.kind, s.form)
        for (const k of kindFields[s.kind]) {
          if (s.base[k] !== now.current[k]) others[k] = { theirs: now.current[k], yours: yours[k] }
        }
        setChanged({ insuranceId: s.insuranceId, text: `変わりました（${formatTime(now.current.recordedAt)} ${staffName(now.current.recordedBy)}）` })
        setStage({ ...s, base: now.current, others, phase: 'input', sent: null })
        return
      }
      handleStageFailure(r.failure, { ...s, errors: {}, sent: body }, 'insurance')
      return
    }
    setStage(null)
    setDone({ insuranceId: s.insuranceId, text: `訂正しました（${formatTime(new Date())}）` })
    await afterWrite()
  }

  /** 段から送った書き込みの失敗（13.10節の表）。 */
  const handleStageFailure = (f: Failure, s: Stage, what: 'insurance' | 'verification') => {
    switch (f.kind) {
      case 'gone':
        return
      case 'mismatch':
        setStage({ ...s, phase: 'mismatch', banner: { kind: 'error', text: texts.mismatch } })
        return
      case 'unknown':
        setStage({ ...s, phase: 'unknown', banner: { kind: 'error', text: texts.unknown } })
        return
      case 'reused':
        setStage({ ...s, phase: 'reused', banner: { kind: 'error', text: what === 'insurance' ? texts.reusedInsurance : texts.reusedVerification } })
        return
      case 'retracted':
        setStage(null)
        say('warning', texts.retracted)
        void afterWrite()
        return
      case 'notfound':
        setStage({ ...s, phase: 'input', sent: null })
        say('error', texts.notfound)
        void afterWrite()
        return
      case 'duplicate': {
        const kind = s.type === 'record' || s.type === 'edit' ? s.kind : 'medical'
        const existing = f.insuranceId === null ? undefined : list.find((i) => i.insuranceId === f.insuranceId)
        const where = existing === undefined ? '' : `（上の「${numbersOf(existing.kind, existing.current)}」）`
        setStage({
          ...s,
          phase: 'input',
          sent: null,
          banner: { kind: 'warning', text: `同じ番号の${insuranceKindLabels[kind]}が既に記録されています${where}。記録していません。入力は残っています。新しい証で期間だけが変わったときは、［やめる］を押し、その保険の［直す］で期間を直してください。` },
        })
        setDuplicateOf(f.insuranceId)
        void onReread()
        return
      }
      case 'invalid': {
        const errors = serverErrors(f.errors)
        setStage({ ...s, phase: 'input', sent: null, errors, banner: Object.keys(errors).length > 0 ? null : { kind: 'error', text: texts.invalid } })
        return
      }
      case 'conflict':
        setStage({ ...s, phase: 'input', sent: null, banner: { kind: 'warning', text: conflictText(f, myName) } })
        void afterWrite()
        return
      case 'forbidden':
        setStage({ ...s, phase: 'input', sent: null, banner: { kind: 'error', text: texts.forbidden } })
        return
      case 'other':
        setStage({ ...s, phase: 'input', sent: null, banner: { kind: 'error', text: texts.other } })
        return
    }
  }

  // ---------- 取り消す（13.8節） ----------

  const submitRetract = async (d: Extract<DialogState, { type: 'retract' }>, resend: boolean) => {
    const body: RetractBody = resend && d.sent !== null ? d.sent : { patientId: who.patientId, expectedVersionId: d.insurance.current.versionId, reason: d.reason.trim() }
    setDialog({ ...d, phase: 'sending', banner: null, sent: body })
    const r = await send<WriteResult>(() => retractInsurance(who.patientId, d.insurance.insuranceId, body), onUnauthorized)
    if (r.ok) {
      setDialog(null)
      say('done', `取り消しました（${formatTime(new Date())}）。取り消した保険は、レセコンとの確かめ待ちに載りました。`)
      await afterWrite()
      return
    }
    const f = r.failure
    switch (f.kind) {
      case 'gone':
        return
      case 'unknown':
        setDialog({ ...d, phase: 'unknown', sent: body, banner: { kind: 'error', text: texts.unknown } })
        return
      case 'mismatch':
        setDialog({ ...d, phase: 'mismatch', sent: body, banner: { kind: 'error', text: texts.mismatch } })
        return
      case 'conflict':
        setDialog(null)
        say('warning', `${conflictText(f, myName).replace('［訂正を確かめる］', '［取り消す］')}`)
        setChanged(null)
        await onReread()
        return
      case 'retracted':
        setDialog(null)
        say('warning', texts.retracted)
        await afterWrite()
        return
      case 'notfound':
        setDialog(null)
        say('error', texts.notfound)
        await afterWrite()
        return
      default:
        setDialog({ ...d, phase: 'input', sent: null, banner: { kind: 'error', text: f.kind === 'forbidden' ? texts.forbidden : texts.other } })
    }
  }

  // ---------- 食い違いを確かめたと記録する（13.8節） ----------

  const submitAck = async (d: Extract<DialogState, { type: 'ack' }>) => {
    setDialog({ ...d, sending: true, error: null })
    const r = await send(() => acknowledgeInsuranceReview(who.patientId, d.insurance.insuranceId, d.version.versionId), onUnauthorized)
    if (r.ok) {
      setDialog(null)
      const by = r.value.acknowledgedBy
      const at = formatDateTime(r.value.acknowledgedAt)
      const what = d.version.changeKind === 'retracted' ? 'この取消' : 'この訂正'
      say(
        'done',
        r.status === 201
          ? `確かめを記録しました（${formatTime(new Date())}）。`
          : by.displayName !== null && by.displayName === myName
            ? `あなたが先に確かめを記録しています（${at}）。`
            : `${what}は、${staffName(by)}が先に確かめを記録しています（${at}）。`,
      )
      await afterWrite()
      onReviewRecorded()
      return
    }
    if (r.failure.kind === 'gone') return
    if (r.failure.kind === 'notfound') {
      setDialog(null)
      say('error', texts.notfound)
      await afterWrite()
      onReviewRecorded()
      return
    }
    setDialog({ ...d, sending: false, error: r.failure.kind === 'unknown' ? '記録できたかどうか確かめられませんでした。もう一度［記録する］を押してください（二重には記録されません）。' : texts.other })
    if (r.failure.kind === 'other') void afterWrite()
  }

  // ---------- 描画 ----------

  const openRecord = (kind: InsuranceKind) => {
    setMessage(null)
    setDone(null)
    setStage({ type: 'record', kind, requestId: newRequestId(), form: emptyForm, withVerify: false, verifiedOn: todayText(), method: '', errors: {}, phase: 'input', banner: null, touched: false, sent: null })
  }

  const recordStageFor = (kind: InsuranceKind) => (stage !== null && stage.type === 'record' && stage.kind === kind ? stage : null)

  const kindBlock = (kind: InsuranceKind) => {
    const items = active(kind)
    const label = insuranceKindLabels[kind]
    const open = recordStageFor(kind)
    return (
      <div className={styles.kind}>
        <div className={styles.kindHead}>
          <h3>
            {label}（{items.length}件）
          </h3>
          {canWrite && (
            <>
              <span className={styles.spacer} />
              <Button onClick={() => openRecord(kind)} disabled={busy}>
                {`${label}を記録する${open !== null ? '（入力中）' : ''}`}
              </Button>
            </>
          )}
        </div>
        {open !== null && <RecordStageView stage={open} who={who} setStage={setStage} onSubmit={(s, resend) => void submitRecord(s, resend)} onDiscard={() => setStage(null)} />}
        {items.length === 0 ? (
          <p>{label}の記録はありません。</p>
        ) : (
          items.map((i) => (
            <InsuranceItem
              key={i.insuranceId}
              insurance={i}
              canWrite={canWrite}
              busy={busy}
              done={done?.insuranceId === i.insuranceId ? done.text : null}
              duplicate={duplicateOf === i.insuranceId}
              changed={changed?.insuranceId === i.insuranceId ? changed.text : null}
              onAck={(v, before) => setDialog({ type: 'ack', insurance: i, version: v, before, sending: false, error: null })}
              onVerify={() => {
                setMessage(null)
                setDone(null)
                setStage({ type: 'verify', insuranceId: i.insuranceId, requestId: newRequestId(), verifiedOn: todayText(), method: '', errors: {}, phase: 'input', banner: null, touched: false, sent: null })
              }}
              onEdit={() => {
                setMessage(null)
                setDone(null)
                setStage({ type: 'edit', insuranceId: i.insuranceId, kind: i.kind, base: i.current, form: formOf(i.current), reason: '', errors: {}, others: {}, phase: 'input', banner: null, touched: false, sent: null })
              }}
              onRetract={() => {
                setMessage(null)
                setDialog({ type: 'retract', insurance: i, reason: '', phase: 'input', banner: null, sent: null })
              }}
            >
              {stage !== null && stage.type === 'verify' && stage.insuranceId === i.insuranceId && (
                <VerifyStageView stage={stage} setStage={setStage} onSubmit={(s, resend) => void submitVerify(s, resend)} onDiscard={() => setStage(null)} />
              )}
              {stage !== null && stage.type === 'edit' && stage.insuranceId === i.insuranceId && (
                <EditStageView stage={stage} who={who} setStage={setStage} onConfirm={confirmEdit} onResend={(s) => s.sent !== null && void submitCorrect(s, s.sent)} onDiscard={() => setStage(null)} />
              )}
            </InsuranceItem>
          ))
        )}
      </div>
    )
  }

  const editStage = stage !== null && stage.type === 'edit' ? stage : null

  return (
    <div ref={rootRef}>
      <Panel
        title={title}
        actions={
          <Button variant="quiet" onClick={() => setShowHistory((v) => !v)} aria-expanded={showHistory}>
            {showHistory ? '履歴を閉じる' : '履歴を表示'}
          </Button>
        }
      >
        {blocked}
        {view.rereadFailed && <Notice kind="error">保険を読み直せませんでした。表示は前に読んだ内容です。［履歴を表示］の右の時点を確かめ、もう一度操作してから読み直してください。</Notice>}
        {message !== null && (
          <div ref={messageRef} tabIndex={-1} className={styles.message}>
            <Notice kind={message.kind}>{message.text}</Notice>
          </div>
        )}
        {kindBlock('medical')}
        {kindBlock('public_expense')}
        {retractedPending.length > 0 && (
          <div className={styles.kind}>
            <h3>取り消した保険（レセコンとの確かめ待ち {retractedPendingCount}件）</h3>
            {retractedPending.map((i) => (
              <RetractedItem key={i.insuranceId} insurance={i} canWrite={canWrite} onAck={(v, before) => setDialog({ type: 'ack', insurance: i, version: v, before, sending: false, error: null })} />
            ))}
          </div>
        )}
        {showHistory && <HistoryView list={list} />}
      </Panel>
      {dialog !== null && dialog.type === 'correct' && editStage !== null && (
        <CorrectDialog who={who} dialog={dialog} onCancel={() => setDialog(null)} onConfirm={() => void submitCorrect(editStage, dialog.body)} />
      )}
      {dialog !== null && dialog.type === 'retract' && (
        <RetractDialog
          who={who}
          dialog={dialog}
          setReason={(reason) => setDialog({ ...dialog, reason })}
          onCancel={() => setDialog(null)}
          onConfirm={(resend) => void submitRetract(dialog, resend)}
        />
      )}
      {dialog !== null && dialog.type === 'ack' && <AckDialog who={who} dialog={dialog} onCancel={() => setDialog(null)} onConfirm={() => void submitAck(dialog)} />}
    </div>
  )
}

// ---------- 件 ----------

function KindLabel({ kind }: { kind: InsuranceKind }) {
  return <StateLabel kind="plain">{insuranceKindLabels[kind]}</StateLabel>
}

function PendingRows({ insurance, canWrite, onAck }: { insurance: PatientInsurance; canWrite: boolean; onAck: (v: InsuranceVersion, before: InsuranceVersion | undefined) => void }) {
  const all = versionsOldFirst(insurance)
  return (
    <>
      {pendingVersions(insurance).map((v) => {
        const before = all.find((b) => b.version === v.version - 1)
        return (
          <div key={v.versionId} className={styles.pending} data-pending-version={v.versionId} tabIndex={-1}>
            <span>
              <strong>レセコンとの確かめ待ち</strong>：{pendingLabel(v, before)}
            </span>
            {canWrite && (
              <>
                <span className={styles.spacer} />
                <Button onClick={() => onAck(v, before)}>食い違いを確かめたと記録する</Button>
              </>
            )}
          </div>
        )
      })}
    </>
  )
}

function InsuranceItem(props: {
  insurance: PatientInsurance
  canWrite: boolean
  busy: boolean
  done: string | null
  duplicate: boolean
  changed: string | null
  onAck: (v: InsuranceVersion, before: InsuranceVersion | undefined) => void
  onVerify: () => void
  onEdit: () => void
  onRetract: () => void
  children: ReactNode
}) {
  const i = props.insurance
  const c = i.current
  const today = todayValidity(c)
  const outside = today.validity === 'not_yet_valid' || today.validity === 'expired'
  return (
    <div className={styles.item} data-insurance-id={i.insuranceId}>
      <p className={styles.name}>
        <KindLabel kind={i.kind} /> <span className={styles.numbers}>{numbersOf(i.kind, c)}</span>
        {props.duplicate && (
          <>
            {' '}
            <Mark kind="caution">同じ番号</Mark>
          </>
        )}
        {props.done !== null && <span className={styles.done}>{props.done}</span>}
        {props.changed !== null && <span className={styles.done}>{props.changed}</span>}
      </p>
      <p>
        <span className={styles.numbers}>{periodOf(c)}</span>　本日：{outside ? <Mark kind="caution">{today.text}</Mark> : <StateLabel kind="plain">{today.text}</StateLabel>}
      </p>
      <p>{verificationText(i.lastVerification)}</p>
      {c.version >= 2 && c.changeKind === 'updated' && (
        <p>
          <StateLabel kind="corrected">{`訂正あり（第${c.version}版）`}</StateLabel> {formatDateTime(c.recordedAt)} {staffName(c.recordedBy)}
          {c.reason !== null && `　理由：${c.reason}`}
        </p>
      )}
      <PendingRows insurance={i} canWrite={props.canWrite} onAck={props.onAck} />
      {props.children}
      {props.canWrite && (
        <div className={styles.actions}>
          <Button onClick={props.onVerify} disabled={props.busy}>
            資格確認を記録する
          </Button>
          <Button onClick={props.onEdit} disabled={props.busy}>
            直す
          </Button>
          <span className={styles.spacer} />
          <Button variant="heavy" onClick={props.onRetract} disabled={props.busy}>
            取り消す
          </Button>
        </div>
      )}
    </div>
  )
}

function RetractedItem({ insurance, canWrite, onAck }: { insurance: PatientInsurance; canWrite: boolean; onAck: (v: InsuranceVersion, before: InsuranceVersion | undefined) => void }) {
  const c = insurance.current
  // 取り消した件の名前は、取り消す前の中身（取消の版は前の版の内容を写している。5.4節）。
  return (
    <div className={`${styles.item} ${styles.retracted}`} data-insurance-id={insurance.insuranceId}>
      <p className={styles.name}>
        <StateLabel kind="voided" /> <KindLabel kind={insurance.kind} /> <span className={styles.numbers}>{numbersOf(insurance.kind, c)}</span>
      </p>
      <p>
        取消：{formatDateTime(c.recordedAt)} {staffName(c.recordedBy)}
        {c.reason !== null && `　理由：${c.reason}`}
      </p>
      <PendingRows insurance={insurance} canWrite={canWrite} onAck={onAck} />
    </div>
  )
}

// ---------- 入力の段 ----------

function NumberFields({ kind, form, errors, readOnly, set, others }: { kind: InsuranceKind; form: Form; errors: Errors; readOnly: boolean; set: (k: InsuranceFieldKey, v: string) => void; others?: Others }) {
  const other = (k: InsuranceFieldKey) => {
    const o = others?.[k]
    if (o === undefined) return null
    return (
      <p className={styles.other}>
        別の職員の訂正：{fieldValueText(k, o.theirs, '空')}（あなたの入力：{fieldValueText(k, o.yours, '空')}）
      </p>
    )
  }
  const text = (k: InsuranceFieldKey, label: string, hint: string | undefined, numeric = true) => (
    <div key={k}>
      <TextField label={label} hint={hint} error={errors[k] ?? null} value={form[k]} readOnly={readOnly} numeric={numeric} onChange={(e) => set(k, e.target.value)} />
      {other(k)}
    </div>
  )
  if (kind === 'public_expense') {
    return (
      <div className={styles.fields}>
        {text('payerNumber', '公費負担者番号（必須）', '8桁の数字')}
        {text('recipientNumber', '受給者番号', '7桁の数字（ないときは空）')}
        {text('validFrom', '開始日', '例：2026/12/01')}
        {text('validTo', '終了日', '例：2026/12/01')}
      </div>
    )
  }
  return (
    <div className={styles.fields}>
      {text('insurerNumber', '保険者番号（必須）', '6桁か8桁の数字')}
      {text('insuredSymbol', '記号', '証に記号がなければ空', false)}
      {text('insuredNumber', '番号（必須）', undefined, false)}
      {text('insuredBranch', '枝番', '2桁の数字（証になければ空）')}
      <div>
        <fieldset className={styles.radios} aria-invalid={errors.insuredRelationship !== undefined || undefined}>
          <legend>本人・家族（必須）</legend>
          {(['insured', 'dependent'] as const).map((v) => (
            <label key={v}>
              <input type="radio" name={`relationship-${kind}`} value={v} checked={form.insuredRelationship === v} disabled={readOnly} onChange={() => set('insuredRelationship', v)} />
              {v === 'insured' ? '本人' : '家族'}
            </label>
          ))}
          {errors.insuredRelationship !== undefined && <span className={styles.error}>{errors.insuredRelationship}</span>}
        </fieldset>
        {other('insuredRelationship')}
      </div>
      {text('validFrom', '開始日', '例：2026/12/01')}
      {text('validTo', '終了日', '例：2026/12/01')}
    </div>
  )
}

function MethodSelect({ value, error, readOnly, onChange }: { value: string; error: string | undefined; readOnly: boolean; onChange: (v: VerificationMethod | '') => void }) {
  return (
    <SelectField label="方法" error={error ?? null} value={value} disabled={readOnly} onChange={(e) => onChange((verificationMethods.find((m) => m === e.target.value) ?? '') as VerificationMethod | '')}>
      <option value="">選んでください</option>
      {verificationMethods.map((m) => (
        <option key={m} value={m}>
          {methodText(m)}
        </option>
      ))}
    </SelectField>
  )
}

function StageBanner({ banner }: { banner: Banner | null }) {
  if (banner === null) return null
  return <Notice kind={banner.kind}>{banner.text}</Notice>
}

/** 送り直さずに捨てるだけの状態（request-id-reused・patient-mismatch）、結果が分からない状態の操作の列。 */
function StuckActions({ phase, onResend, onDiscard }: { phase: Phase; onResend: () => void; onDiscard: () => void }) {
  if (phase === 'unknown') {
    return (
      <div className={styles.actions}>
        <Button variant="primary" onClick={onResend}>
          記録されたか確かめる
        </Button>
      </div>
    )
  }
  return (
    <div className={styles.actions}>
      <Button onClick={onDiscard}>入力を捨てる</Button>
    </div>
  )
}

/** Enter で［記録する］を押す（1行の欄。日本語の変換の Enter では送らない。UI-7-5・7-8）。 */
const enterSubmits = (run: () => void) => (e: KeyboardEvent) => {
  if (e.key !== 'Enter' || e.nativeEvent.isComposing || (e.target as HTMLElement).tagName !== 'INPUT' || (e.target as HTMLInputElement).type === 'checkbox') return
  e.preventDefault()
  run()
}

function RecordStageView({ stage, who, setStage, onSubmit, onDiscard }: { stage: RecordStage; who: InsuranceWho; setStage: (s: Stage) => void; onSubmit: (s: RecordStage, resend: boolean) => void; onDiscard: () => void }) {
  const label = insuranceKindLabels[stage.kind]
  const readOnly = stage.phase !== 'input'
  const set = (k: InsuranceFieldKey, v: string) => setStage({ ...stage, form: { ...stage.form, [k]: v }, touched: true })
  const noMethod = stage.withVerify && stage.method === ''
  return (
    <div className={styles.stage} onKeyDown={enterSubmits(() => !readOnly && !noMethod && onSubmit(stage, false))}>
      <h4>
        {label}を記録する：{whoText(who)}
      </h4>
      <StageBanner banner={stage.banner} />
      <NumberFields kind={stage.kind} form={stage.form} errors={stage.errors} readOnly={readOnly} set={set} />
      <div className={styles.verify}>
        <label>
          <input type="checkbox" checked={stage.withVerify} disabled={readOnly} onChange={(e) => setStage({ ...stage, withVerify: e.target.checked, touched: true })} />
          あわせて資格確認を記録する
        </label>
        {stage.withVerify && (
          <div className={styles.fields}>
            <TextField label="確かめた日" hint="例：2026/12/01" numeric error={stage.errors.verifiedOn ?? null} value={stage.verifiedOn} readOnly={readOnly} onChange={(e) => setStage({ ...stage, verifiedOn: e.target.value, touched: true })} />
            <MethodSelect value={stage.method} error={stage.errors.method} readOnly={readOnly} onChange={(m) => setStage({ ...stage, method: m, touched: true })} />
          </div>
        )}
      </div>
      {stage.phase === 'input' || stage.phase === 'sending' ? (
        <div className={styles.actions}>
          <Button onClick={onDiscard} disabled={stage.phase === 'sending'}>
            やめる
          </Button>
          <span className={styles.spacer} />
          <Button
            variant="primary"
            busy={stage.phase === 'sending'}
            busyText="記録しています…"
            disabled={noMethod}
            disabledReason={noMethod ? '方法を選ぶと［記録する］を押せます。' : undefined}
            onClick={() => onSubmit(stage, false)}
          >
            記録する
          </Button>
        </div>
      ) : (
        <StuckActions phase={stage.phase} onResend={() => onSubmit(stage, true)} onDiscard={onDiscard} />
      )}
    </div>
  )
}

function VerifyStageView({ stage, setStage, onSubmit, onDiscard }: { stage: VerifyStage; setStage: (s: Stage) => void; onSubmit: (s: VerifyStage, resend: boolean) => void; onDiscard: () => void }) {
  const readOnly = stage.phase !== 'input'
  const noMethod = stage.method === ''
  return (
    <div className={styles.stage} onKeyDown={enterSubmits(() => !readOnly && !noMethod && onSubmit(stage, false))}>
      <StageBanner banner={stage.banner} />
      <div className={styles.fields}>
        <TextField label="確かめた日" hint="例：2026/12/01" numeric error={stage.errors.verifiedOn ?? null} value={stage.verifiedOn} readOnly={readOnly} onChange={(e) => setStage({ ...stage, verifiedOn: e.target.value, touched: true })} />
        <MethodSelect value={stage.method} error={stage.errors.method} readOnly={readOnly} onChange={(m) => setStage({ ...stage, method: m, touched: true })} />
      </div>
      {stage.phase === 'input' || stage.phase === 'sending' ? (
        <div className={styles.actions}>
          <Button onClick={onDiscard} disabled={stage.phase === 'sending'}>
            やめる
          </Button>
          <span className={styles.spacer} />
          <Button
            variant="primary"
            busy={stage.phase === 'sending'}
            busyText="記録しています…"
            disabled={noMethod}
            disabledReason={noMethod ? '方法を選ぶと［記録する］を押せます。' : undefined}
            onClick={() => onSubmit(stage, false)}
          >
            記録する
          </Button>
        </div>
      ) : (
        <StuckActions phase={stage.phase} onResend={() => onSubmit(stage, true)} onDiscard={onDiscard} />
      )}
    </div>
  )
}

/** 入力が基にした版と比べて変わっているか（何も変えていないと［訂正を確かめる］を押せない。13.8節）。 */
function editChanged(s: EditStage): boolean {
  const body = fieldsOf(s.kind, s.form)
  return kindFields[s.kind].some((k) => body[k] !== s.base[k]) || Object.keys(validate(s.kind, s.form)).length > 0
}

function EditStageView({ stage, who, setStage, onConfirm, onResend, onDiscard }: { stage: EditStage; who: InsuranceWho; setStage: (s: Stage) => void; onConfirm: (s: EditStage) => void; onResend: (s: EditStage) => void; onDiscard: () => void }) {
  const label = insuranceKindLabels[stage.kind]
  const readOnly = stage.phase !== 'input'
  const set = (k: InsuranceFieldKey, v: string) => setStage({ ...stage, form: { ...stage.form, [k]: v }, touched: true })
  const changed = editChanged(stage)
  return (
    <div className={styles.stage}>
      <h4>
        {label}を直す：{whoText(who)}
      </h4>
      <StageBanner banner={stage.banner} />
      <p>種類：{label}。種類は変えられません。種類を誤ったときは取り消して、正しい種類で記録し直してください。</p>
      <NumberFields kind={stage.kind} form={stage.form} errors={stage.errors} readOnly={readOnly} set={set} others={stage.others} />
      <TextArea
        label="理由"
        hint="番号の打ち間違いを直すときは、理由を書いてください。資格を失ったときは、取り消さずに終了日を入れて直します。"
        value={stage.reason}
        readOnly={readOnly}
        rows={2}
        onChange={(e) => setStage({ ...stage, reason: e.target.value, touched: true })}
      />
      {stage.phase === 'input' || stage.phase === 'sending' ? (
        <div className={styles.actions}>
          <Button onClick={onDiscard} disabled={stage.phase === 'sending'}>
            やめる
          </Button>
          <span className={styles.spacer} />
          <Button variant="primary" disabled={!changed || stage.phase === 'sending'} disabledReason={!changed ? '変えた項目がありません。' : undefined} onClick={() => onConfirm(stage)}>
            訂正を確かめる
          </Button>
        </div>
      ) : (
        <StuckActions phase={stage.phase} onResend={() => onResend(stage)} onDiscard={onDiscard} />
      )}
    </div>
  )
}

// ---------- 確かめのダイアログ ----------

function Patient({ who }: { who: InsuranceWho }) {
  return <DialogPatient name={who.name} nameKana={who.nameKana} patientNumber={formatPatientNumber(who.patientNumber)} birth={formatBirth(who.birthDate, who.age)} sex={sexLabels[who.sex]} />
}

type CompareRow = { key: InsuranceFieldKey; label: string; before: string; after: string; changed: boolean }

function CorrectDialog({ who, dialog, onCancel, onConfirm }: { who: InsuranceWho; dialog: Extract<DialogState, { type: 'correct' }>; onCancel: () => void; onConfirm: () => void }) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  const label = insuranceKindLabels[dialog.kind]
  const rows: CompareRow[] = kindFields[dialog.kind].map((k) => ({
    key: k,
    label: insuranceFieldLabels[k],
    before: fieldValueText(k, dialog.base[k]),
    after: fieldValueText(k, dialog.body[k]),
    changed: dialog.base[k] !== dialog.body[k],
  }))
  return (
    <Dialog title={`${label}の訂正を確かめる`} onCancel={onCancel} initialFocus={cancelRef}>
      <Patient who={who} />
      <DialogBody label="訂正する内容">
        <p>次の内容で{label}を訂正します。前の内容は履歴に残ります。訂正すると、レセコンとの確かめ待ちに載ります。</p>
        <Table
          caption="前と後"
          columns={[
            { key: 'label', header: '項目', cell: (r: CompareRow) => r.label },
            { key: 'before', header: `前（第${dialog.base.version}版）`, cell: (r: CompareRow) => r.before },
            { key: 'after', header: '後', cell: (r: CompareRow) => (r.changed ? <strong>{r.after}</strong> : r.after) },
            { key: 'changed', header: '変更', cell: (r: CompareRow) => (r.changed ? '変更' : '') },
          ]}
          rows={rows}
          rowKey={(r) => r.key}
          rowLabel={(r) => `${r.label} 前 ${r.before} 後 ${r.after}${r.changed ? ' 変更' : ''}`}
          emptyText="項目はありません。"
        />
        <p>理由：{dialog.body.reason ?? '（書いていません）'}</p>
      </DialogBody>
      <DialogActions
        cancel={
          <Button ref={cancelRef} onClick={onCancel} disabled={dialog.sending}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" busy={dialog.sending} busyText="訂正しています…" onClick={onConfirm}>
            訂正する
          </Button>
        }
      />
    </Dialog>
  )
}

function RetractDialog({
  who,
  dialog,
  setReason,
  onCancel,
  onConfirm,
}: {
  who: InsuranceWho
  dialog: Extract<DialogState, { type: 'retract' }>
  setReason: (reason: string) => void
  onCancel: () => void
  onConfirm: (resend: boolean) => void
}) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  const i = dialog.insurance
  const c = i.current
  const empty = dialog.reason.trim() === ''
  const readOnly = dialog.phase !== 'input'
  return (
    <Dialog title={`${insuranceKindLabels[i.kind]}を取り消す`} onCancel={dialog.phase === 'sending' ? undefined : onCancel} initialFocus={cancelRef}>
      <Patient who={who} />
      <DialogBody label="取り消す保険">
        <p>次の保険を取り消します。取り消した保険は元に戻せません（履歴には残ります）。取り消すと、レセコンとの確かめ待ちに載ります。</p>
        <p className={styles.numbers}>{fullText(i.kind, c)}</p>
        <p>
          第{c.version}版　{formatDateTime(c.recordedAt)} {staffName(c.recordedBy)}
        </p>
        <p>{verificationText(i.lastVerification)}</p>
        <TextArea
          label="理由（必須）"
          hint="例：別の患者の保険を記録した／同じ保険を二重に記録した。資格を失ったときは［直す］で終了日を入れます。"
          value={dialog.reason}
          readOnly={readOnly}
          rows={2}
          onChange={(e) => setReason(e.target.value)}
        />
        {dialog.banner !== null && <Notice kind={dialog.banner.kind}>{dialog.banner.text}</Notice>}
      </DialogBody>
      {dialog.phase === 'input' && empty && <DialogCannot>理由を入れると［取り消す］を押せます。</DialogCannot>}
      <DialogActions
        cancel={
          <Button ref={cancelRef} onClick={onCancel} disabled={dialog.phase === 'sending'}>
            {dialog.phase === 'unknown' || dialog.phase === 'mismatch' ? '閉じる' : 'やめる'}
          </Button>
        }
        action={
          dialog.phase === 'unknown' ? (
            <Button variant="primary" onClick={() => onConfirm(true)}>
              記録されたか確かめる
            </Button>
          ) : dialog.phase === 'mismatch' ? null : (
            <Button variant="heavy" busy={dialog.phase === 'sending'} busyText="取り消しています…" disabled={empty} onClick={() => onConfirm(false)}>
              取り消す
            </Button>
          )
        }
      />
    </Dialog>
  )
}

function AckDialog({ who, dialog, onCancel, onConfirm }: { who: InsuranceWho; dialog: Extract<DialogState, { type: 'ack' }>; onCancel: () => void; onConfirm: () => void }) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  const { insurance: i, version: v, before } = dialog
  const label = insuranceKindLabels[i.kind]
  const current = i.current
  return (
    <Dialog title="食い違いを確かめたと記録する" onCancel={onCancel} initialFocus={cancelRef}>
      <Patient who={who} />
      <DialogBody label="確かめる版">
        <p>レセコンの保険が次の内容に合っていることを確かめた、と記録します。記録すると、確かめ待ちの一覧から消えます。</p>
        {v.changeKind === 'retracted' ? (
          <>
            <p>
              <strong>{label}の取消（第{v.version}版）</strong>　{formatDateTime(v.recordedAt)} {staffName(v.recordedBy)}
              {v.reason !== null && `　理由：${v.reason}`}
            </p>
            <p className={styles.numbers}>{fullText(i.kind, v)}</p>
          </>
        ) : (
          <>
            <p>
              <strong>{label}の訂正（第{v.version}版）</strong>　{formatDateTime(v.recordedAt)} {staffName(v.recordedBy)}
              {v.reason !== null && `　理由：${v.reason}`}
            </p>
            <p>変わった項目：{changesText(v, before) || '（なし）'}</p>
            <p className={styles.numbers}>第{v.version}版の内容：{fullText(i.kind, v)}</p>
          </>
        )}
        {current.versionId !== v.versionId && (
          <p>
            この版は今の版ではありません（今は第{current.version}版
            {current.changeKind === 'retracted' ? '・取消' : ''}）。レセコンの保険が、この版の内容から{current.changeKind === 'retracted' ? '取消' : `第${current.version}版`}まで直っているかを確かめてください。
          </p>
        )}
      </DialogBody>
      {dialog.error !== null && <Notice kind="error">{dialog.error}</Notice>}
      <DialogActions
        cancel={
          <Button ref={cancelRef} onClick={onCancel} disabled={dialog.sending}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" busy={dialog.sending} busyText="記録しています…" onClick={onConfirm}>
            記録する
          </Button>
        }
      />
    </Dialog>
  )
}

// ---------- 履歴（13.4節） ----------

function HistoryView({ list }: { list: readonly PatientInsurance[] }) {
  return (
    <section aria-label="保険の履歴" className={styles.history}>
      <h3>保険の履歴</h3>
      {list.length === 0 && <p>履歴はありません。</p>}
      {list.map((i) => {
        const versions = i.history?.versions ?? [i.current]
        const newer = (v: InsuranceVersion) => versions.find((x) => x.version === v.version + 1)
        return (
          <div key={i.insuranceId} className={styles.historyItem}>
            <h4>
              {i.current.status === 'retracted' && (
                <>
                  <StateLabel kind="voided" />{' '}
                </>
              )}
              <KindLabel kind={i.kind} /> <span className={styles.numbers}>{numbersOf(i.kind, i.current)}</span>
            </h4>
            <ol className={styles.versions}>
              {versions.map((v) => {
                const next = newer(v)
                return (
                  <li key={v.versionId}>
                    <p>
                      第{v.version}版　{changeKindText(v)}
                      {next !== undefined && next.changeKind === 'updated' && (
                        <>
                          　<StateLabel kind="superseded">{`訂正済み（第${next.version}版に置き換え）`}</StateLabel>
                        </>
                      )}
                      　{formatDateTime(v.recordedAt)} {staffName(v.recordedBy)}
                      {v.reason !== null && `　理由：${v.reason}`}
                    </p>
                    <p className={styles.numbers}>
                      {numbersOf(i.kind, v)}　{periodOf(v)}
                    </p>
                    {v.reviewAcknowledgement !== null && (
                      <p>
                        レセコンとの確かめ：{formatDateTime(v.reviewAcknowledgement.acknowledgedAt)} {staffName(v.reviewAcknowledgement.acknowledgedBy)}
                      </p>
                    )}
                  </li>
                )
              })}
            </ol>
            <p>資格確認の記録：{(i.history?.verifications.length ?? 0) === 0 && 'なし'}</p>
            {(i.history?.verifications.length ?? 0) > 0 && (
              <ul className={styles.versions}>
                {i.history?.verifications.map((v, n) => <li key={n}>{verificationHistoryText(v)}</li>)}
              </ul>
            )}
          </div>
        )
      })}
    </section>
  )
}

// ---------- 画面Cの知らせ（13.4節） ----------

/** 確かめ待ちの版が1つ以上あるとき、画面Cの見出しの行の直下に出す。読めていないとき・読めない職種には出さない（13.11）。 */
export function InsuranceNotice({ view, onMove, blocked = false }: { view: InsuranceView; onMove: () => void; /** 今は確かめを記録できない（登録の照らし合わせの間）。事実だけを出し、できない操作を頼まない。 */ blocked?: boolean }) {
  if (view.phase !== 'ok') return null
  const n = pendingCount(view.data.insurances)
  if (n === 0) return null
  return (
    <Notice kind="warning">
      {`保険の訂正・取消があります（${n}件）${blocked ? '。' : '：レセコンの保険との食い違いを確かめてください。'}`}
      <Button onClick={onMove}>保険・資格確認の節に移る</Button>
    </Notice>
  )
}
