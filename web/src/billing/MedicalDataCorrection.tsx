// 画面B の「3. 中途データ」の直し（BL-5：billing-link-m3.md 12.4・12.5）と、送った後に取消した病名の示し（diseases-ui.md 14.8）。
// 画面の設計は diseases-ui.md 14.16（状態ごとの出し分け・確かめの窓・結果が分からないとき・409・フォーカス）と billing-link-m3-ui.md 14.6・14.8。見本 design/mocks/dc-billing.html。
// 送る・送り直す操作（削除した後の新しい世代を含む）は、見た内容を送るために下見と同じ所（MedicalDataSection.tsx）に置く。ここは削除と［レセコンで直した］だけ。
// 「送った後に変わった」の印は受付で1つで、来院の状態（state）の側にだけ入る（12.3 の4）。中途データの状態の側では読まない（PR #934 の動作確認 M1）。
// ［中途データを削除する］［レセコンで直した］［削除を送り直す］の鍵は、確かめの窓を開くたびに作り、結果が分かるまで作り直さない（二重に送らない。HZ-107）。
// 会計済みの受付では［レセコンで直した］を主の操作にし、［中途データを削除する］は間を空けた別の組に、すすめないことを書いて置く（14.8。UI-2-6）。API は止めない。
// ［レセコンで直した］は、窓を開いた時点に画面が持っていた印（台帳の correctionContentsVersion）を覚えて送る。送る直前・確かめ直しで読み直した印に替えない。
// 見た後に変わっていれば 409 contents-changed で、自動で送り直さない（見ていない後の訂正まで「直した」にしない。#1327。HZ-111）。
// 取消した病名の数（cancelledDiseaseCount）は注意を出すかの判断にだけ使い、画面に数を出さない（14.9）。削除で病名が消える・消えないとは書かない（14.8）。
import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, staffName, type ApiResult, type PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import { clinicToday } from '../patients/insurance/text'
import type { ChangedAfterSubmission, EncounterDetail, MedicalDataView } from '../reception/api'
import { changedPartsText } from '../reception/format'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, Mark, Notice, PatientNumber, ZeroLook, formatDateOf, formatTime } from '../ui'
import { deleteMedicalData, recordFixedAtReceipt, resendDeletion } from './api'
import { mayFocus } from './focus'
import { deletionCaution, mayBeAtReceipt, type Blocker } from './medicalData'
import styles from './MedicalDataCorrection.module.css'

type Op = 'delete' | 'fixed' | 'redelete'

/** 確かめの窓（confirm・sending）と、結果が分からないまま窓を閉じた後（unknown・retrying）。鍵は窓を開いたときに作ったものを最後まで使う。 */
type Pending = { submissionId: string; key: string; phase: 'confirm' | 'sending' | 'unknown' | 'retrying' } & (
  | { op: 'delete' | 'redelete' }
  // 見た内容の印・表の時刻・変わったところは、窓を開いたときのものを最後まで使う（後ろで読み直しても替えない）
  | { op: 'fixed'; seen: SeenContents; changed: ChangedAfterSubmission | null }
)

/** ［レセコンで直した］の前に職員が見た内容：台帳の印と、画面に出ている表を読んだ時刻。 */
export type SeenContents = { readonly version: string; readonly at: string }

type Props = {
  encounterId: string
  patient: PatientDetail
  /** 画面B が照らし済みの受付（患者が帯2と同じことを確かめた後の値）。窓の「対象の受付」に出す。 */
  encounter: EncounterDetail
  md: MedicalDataView | null
  /** 受付の「送った後に変わった」の印（来院の状態の側。billing-link-m3.md 12.3 の4）。 */
  changedAfterSubmission: ChangedAfterSubmission | null
  /** 削除の送信の識別子（台帳の medicalDataDeletion）。［削除を送り直す］の対象。なければ null。 */
  deletionSubmissionId: string | null
  /** 今の下見の止まる理由（削除の窓の注意。14.8）。下見を読めていなければ null。 */
  blockers: readonly Blocker[] | null
  /** レセコンの受付の識別子（結び付け、なければ受理の結果の値）。読めなければ null。 */
  externalVisitRef: string | null
  canOperate: boolean
  /** 画面B が読み直し中・ほかの確かめの窓を開いている間は押させない。 */
  busy: boolean
  /** 来院の側に今する操作があるので、こちらを主の形にしない（主な操作は画面に1つ。14.6）。 */
  primaryElsewhere: boolean
  /** 401・403 の扱い（画面B と同じ）。 */
  onUnauthorized: () => void
  onForbidden: () => void
  /** 操作の後に、画面B の状態を読み直す。 */
  onReload: () => void
  /** 削除を送っている間・結果が分からない間（窓を閉じた後も）は真（呼ぶ側の「送らない検査」の枠の文を合わせる。billing-link-m3-ui.md 14.3）。 */
  onDeletionPending: (pending: boolean) => void
  /** 画面B が台帳を読み直せなかった間は、結果が分からない操作の知らせと確かめ直しだけを出す（billing-link-m3-ui.md 14.5。#1309）。 */
  unread: boolean
  /** 操作の後（受け付けられた・確かめ直しが断られた）の読み直しの間。読み直す前の状態から、レセコンを直す指示を出さない。 */
  rereading: boolean
  /** 台帳か表を読み直している間（rereading に加えて、台帳を読めて表を読んでいる間も真）。読み直した状態で決める文は、終わってから出す。 */
  settling: boolean
  /** 職員が見ている内容。表が出ていない・印を読めないときは null（［レセコンで直した］を押せない形にする）。 */
  seen: SeenContents | null
  /** 押せない理由：contents は表を読めていない（患者が合わない場合も）、version は台帳の印を読めない。読み込み中・押せるときは null。 */
  unseen: 'contents' | 'version' | null
  /** レセコンの受付が取消済みか、取消の結果待ち（レセコンの中途データを直す指示を出さない）。 */
  visitStopped: boolean
  /** ［レセコンで直した］が「見た後に変わった」で断られた（読み直しが終わるまで、前の表を出させない）。 */
  onContentsChanged: () => void
  /** 画面B が台帳を読むたびに増える（読めたら、受け付けられた操作の結果は台帳の状態が答える）。 */
  reloadToken: number
  /** 確かめの窓を開いた（前の送信の「受理しました」などの知らせを、今の操作の結果と並べない）。 */
  onStart: () => void
  /** 結果が分からないままの操作があるかを知らせる（台帳を読み直せなくても、呼ぶ側がこの節を残す）。 */
  onUnsure: (unsure: CorrectionUnsure) => void
}

/**
 * 結果が分からないままか：sending は答えを待つ間（台帳を読み直せなくなっても、窓ごと消さない。#1330）、unknown は確かめ直しを出している間、reread は確かめ直しが断られた後と、操作が受け付けられて台帳をまだ読み直せていない間
 * （200 は受け付けただけで、レセコンでの結果は台帳が答える）。なければ null。
 */
export type CorrectionUnsure = 'sending' | 'unknown' | 'reread' | null

/**
 * unreadText は、台帳を読み直せないときに代わりに出す文。結果を台帳が答える知らせ（受け付けられた・確かめ直しが断られた・見た後に変わった）だけが持つ。
 * follow があれば、読み直しが終わった後の状態で決めた文（次にすること）を後ろに足す（文を持たず、描くときの台帳から決める。#1327）。
 */
type Told = {
  readonly text: string
  readonly unreadText?: string
  /** 注意の形で出す（結果が分からない後の確かめ直しが断られた）。なければ誤り。 */
  readonly caution?: true
  readonly follow?: 'contents-changed' | 'recorded'
}

/** 削除できる中途データの状態（billing-link-m3.md 12.4。受理・警告つき受理・一部だけ登録）。 */
const deletable: readonly string[] = ['accepted', 'accepted_with_warning', 'partial']

const titles: Record<Op, string> = { delete: '中途データを削除する', fixed: 'レセコンで直したと記録する', redelete: '中途データの削除を送り直す' }

const bodies: Record<'delete' | 'redelete', (day: string) => string> = {
  delete: (day) => `レセコンにある、この受付（${day}）の中途データを削除します。削除の後に送り直すものがあれば、新しい内容で送り直します。`,
  redelete: (day) => `レセコンにある、この受付（${day}）の中途データの削除を、もう一度送ります。`,
}

/** ［レセコンで直した］の窓の文（diseases-ui.md 14.16）。「今の内容に直した」と書かない（見ていない内容まで直したと読める）。 */
const fixedAim = (day: string, at: string) => `レセコンの、この受付（${day}）の中途データを、画面の表の内容（${at} 時点）に直したと記録します。送った後に変わった印が消えます。`
/** レセコンを直した後に画面を読み直すと、表と印が両方新しくなり、照らしを通る。仕組みで止められないので文で確かめさせる。 */
const fixedCheck = 'レセコンを直した後に、表の内容が変わっていることがあります。見比べていなければ、［やめる］を押して、表とレセコンを見比べてください。'
/** 診察の記録は表に出ないので、変わったところに添える（表が同じに見える理由が分かるように）。 */
const fixedPartNames = { records: '診察の記録（表には出ません）' } as const

/** 見た後に変わった・記録した後にまた変わったときの、次にすること（読み直した状態で選ぶ）。 */
const nextTexts = {
  /** ［レセコンで直した］が出ている。 */
  again: '今の内容の表とレセコンを見比べ、違うところをレセコンで直してから、もう一度［レセコンで直した］を押してください（診察の記録の変更は、表には出ません）。',
  /** 変わった分が元に戻り、印もボタンも消えた。レセコンに足した分だけが残っている。 */
  takeBack:
    '今の内容の表とレセコンを見比べ、違うところをレセコンで直してください。レセコンを直したときに足した内容が今の表になければ、レセコンから消してください。「送った後に変わった」の印は消えたので、直した後の記録は要りません。',
  /** ほか（不明・送信中・削除の後など）。レセコンを直す指示を出さない（HZ-107）。 */
  state: '中途データの状態を確かめてください。',
} as const

/** 409 contents-changed の1文目と、台帳を読み直せないときの文。続きは follow（読み直した状態で決める）。 */
function contentsChanged(retry: boolean): Told {
  const text = retry ? 'ZERO の内容が変わったため、もう一度は記録しませんでした。' : '表を読んだ後に ZERO の内容が変わったため、記録していません。'
  return {
    text,
    unreadText: `${text}中途データの状態は、まだ読み直せていません。［状態を読み直す］を押してください。`,
    follow: 'contents-changed',
    ...(retry ? { caution: true } : {}),
  }
}

const unseenTexts = { contents: '中途データの内容を読めると、押せます。', version: '中途データの状態を一部読めないため、押せません。［状態を読み直す］を押してください。' } as const

const unknownTexts: Record<Op, string> = {
  delete: '削除できたかどうか確かめられませんでした。［削除されたか確かめる］を押してください（同じ削除としてもう一度送ります。二重には送りません）。',
  fixed: '記録できたかどうか確かめられませんでした。［記録されたか確かめる］を押してください（同じ記録としてもう一度送ります。二重には記録しません）。',
  redelete: '削除を送り直せたかどうか確かめられませんでした。［送り直されたか確かめる］を押してください（同じ送り直しとしてもう一度送ります。二重には送りません）。',
}

const retryLabels: Record<Op, string> = { delete: '削除されたか確かめる', fixed: '記録されたか確かめる', redelete: '送り直されたか確かめる' }

const doneTexts: Record<Op, (time: string) => string> = {
  delete: (t) => `中途データの削除を送りました（${t}）。結果は「中途データの削除」の文で確かめてください。`,
  fixed: (t) => `レセコンで直したと記録しました（${t}）。`,
  redelete: (t) => `中途データの削除を送り直しました（${t}）。結果は「中途データの削除」の文で確かめてください。`,
}

/**
 * 操作は受け付けられた（200）が、台帳を読み直せないときの文。200 の中身は「不明」のことがあり（同じ鍵には今の状態が返る）、受け付けたことしか分からないので、
 * 結果を読めるまで手で直させない（HZ-107）。
 */
const doneUnreadTexts: Record<Op, (time: string) => string> = {
  delete: (t) =>
    `中途データの削除を送りました（${t}）。中途データの状態をまだ読み直せていないため、レセコンで削除されたかは分かりません。［状態を読み直す］で確かめるまで、レセコンの中途データを手で直したり入れたりしないでください。`,
  fixed: (t) => `レセコンで直したと記録しました（${t}）。中途データの状態は、まだ読み直せていません。［状態を読み直す］を押してください。`,
  redelete: (t) =>
    `中途データの削除を送り直しました（${t}）。中途データの状態をまだ読み直せていないため、レセコンで削除されたかは分かりません。［状態を読み直す］で確かめるまで、レセコンの中途データを手で直したり入れたりしないでください。`,
}

const failTexts: Record<Op, string> = { delete: '中途データを削除できませんでした', fixed: '記録できませんでした', redelete: '中途データの削除を送り直せませんでした' }

/** 409 の種類ごとの文（diseases-ui.md 14.16 の表。どれも、何も送っていない・書いていないことを先に書く）。 */
function conflictText(op: Op, type: string | undefined): string {
  switch (type) {
    case 'already-deleting':
    case 'already-completed':
    case 'already-submitted':
      return 'この操作は、別の画面ですでに行われています（ここからは送っていません）。状態を読み直しました。中途データの状態を確かめてください。'
    case 'inquiry-required':
    case 'submission-in-progress':
      return '中途データの送信の結果が、まだ分かっていません（ここからは送っていません）。状態を読み直しました。結果が分かってから、もう一度確かめてください。'
    case 'no-prescriptions-to-resend':
      return 'この受付には、ZERO から送り直せる処方・病名・検査・栄養指導がありません。削除していません（削除すると、レセコンの中途データだけが消えます）。レセコンで直接直してから、［レセコンで直した］を押してください。'
    case 'resend-required':
      return '削除した中途データは、新しい内容で送り直してください。記録していません。'
    case 'encounter-cancelled':
      return 'この受付は取り消されています。何も送っていません。受付一覧を読み直してください。'
    case 'record-context-mismatch':
      return 'この画面は、開いている患者・受付と合いません。何も送っていません。受付一覧から開き直してください。'
    default:
      return `${failTexts[op]}（何も変えていません）。状態を読み直しました。中途データの状態を確かめてから、もう一度操作してください。`
  }
}

/** 結果が分からない間に台帳も読み直せないときに足す文（画面のほかの所に、手で直すのを止める文がない。HZ-107）。 */
const unknownUnreadTexts: Record<Op, string> = {
  delete: '中途データの状態も読み直せていません。結果が分かるまで、レセコンの中途データを手で直したり入れたりしないでください。',
  fixed: '中途データの状態も読み直せていません。',
  redelete: '中途データの状態も読み直せていません。結果が分かるまで、レセコンの中途データを手で直したり入れたりしないでください。',
}

/**
 * 結果が分からない操作を確かめ直して、断られたときの文（diseases-ui.md 14.16）。最初の操作はサーバーで済んでいるかもしれないので、「何も変えていません」
 * 「送っていません」「記録していません」と書かない（信じてレセコンに手で入れ直すと二重になる。HZ-107）。済んだかは、読み直した台帳の状態が答える。
 */
function recheckFailure(op: Op, status: number, type: string): Told {
  const again = op === 'fixed' ? 'もう一度は記録しませんでした。' : 'もう一度は送りませんでした。'
  const what = { delete: '削除されたか', fixed: '記録されたか', redelete: '削除を送り直せたか' }[op]
  const reason = (): string => {
    if (status === 403) return `この操作の権限がないため、${what}どうかを確かめられませんでした。必要なら管理者に頼んでください。`
    if (status !== 409) return `${what}どうかを確かめられませんでした。`
    switch (type) {
      case 'no-prescriptions-to-resend':
        return `この受付には、ZERO から送り直せる処方・病名・検査・栄養指導がないため、${again}`
      case 'encounter-cancelled':
        return `この受付は取り消されているため、${again}`
      case 'record-context-mismatch':
        return `この画面は、開いている患者・受付と合わないため、${again}受付一覧から開き直してください。`
      default:
        return '確かめ直しは受け付けられませんでした。'
    }
  }
  if (op === 'fixed')
    return {
      caution: true,
      text: `${reason()}最初の記録が残ったかは、読み直した「送った後に変わった」の印で確かめてください（記録が残っていれば、印は消えます）。`,
      unreadText: `${reason()}中途データの状態も読み直せなかったため、最初の記録が残ったかは、まだ分かりません。［状態を読み直す］を押して確かめてください。`,
    }
  const first = op === 'delete' ? '最初の削除' : '最初の送り直し'
  return {
    caution: true,
    text: `${reason()}${first}がレセコンに届いたかは、読み直した中途データの状態で確かめてください。確かめるまで、レセコンの中途データを手で直したり入れたりしないでください。`,
    unreadText: `${reason()}中途データの状態も読み直せなかったため、${first}がレセコンに届いたかは、まだ分かりません。［状態を読み直す］で確かめるまで、レセコンの中途データを手で直したり入れたりしないでください。`,
  }
}

const deletionTexts: Record<string, string> = {
  deleting: '中途データの削除：削除を送っています。',
  deleted: '中途データの削除：削除しました。',
  rejected: '要対応：中途データの削除をレセコンが受け付けませんでした。レセコンで直したら［レセコンで直した］を押してください。',
  unknown: '要対応：中途データを削除できたかどうか分かりません。照会で確かめるまで、レセコンで中途データを手で直さないでください。',
  still_present: '要対応：レセコンに中途データが残っています。',
  not_delivered: '要対応：中途データの削除が届きませんでした。',
  auth_failure: '要対応：中途データの削除を送れませんでした（レセコンへの接続の設定（認証）の問題）。管理者に知らせてください。直ったら、削除を送り直せます。',
  other_terminal_in_use: '要対応：中途データの削除を送れませんでした（レセコンでこの患者を別の端末が開いています）。閉じてもらってから、削除を送り直してください。',
}

/** どの操作を出すか（diseases-ui.md 14.16 の表。サーバーの受ける条件 billing-link-m3.md 12.4・12.5・prescriptions.md 15.8 の5 の内側）。 */
function availableOps(md: MedicalDataView, changed: boolean, deletionSubmissionId: string | null): { canDelete: boolean; canFix: boolean; canRedelete: boolean } {
  const hasSubmission = md.submissionId !== null
  return {
    canDelete: hasSubmission && md.deletion === null && deletable.includes(md.status) && (changed || md.status === 'partial'),
    canFix:
      hasSubmission &&
      // 不明・送信中の間はレセコンで手で直させない（HZ-107。照会で確かめるまで待つ）。レセコンに中身がない状態（拒否など）にも出さない
      ((changed && md.deletion === null && deletable.includes(md.status)) || md.deletion === 'rejected' || (changed && md.deletion === 'deleted' && md.resendRequired === false)),
    canRedelete: deletionSubmissionId !== null && md.deletion !== null && redeletable.includes(md.deletion),
  }
}

/** 削除を送り直せる削除の状態（billing-link-m3-ui.md 14.6）。不明は照会だけ。 */
const redeletable: readonly string[] = ['still_present', 'not_delivered', 'auth_failure', 'other_terminal_in_use', 'rejected']

export function MedicalDataCorrection({
  encounterId,
  patient,
  encounter,
  md,
  deletionSubmissionId,
  changedAfterSubmission,
  blockers,
  externalVisitRef,
  canOperate,
  busy,
  primaryElsewhere,
  onUnauthorized,
  onForbidden,
  onReload,
  onDeletionPending,
  unread,
  rereading,
  settling,
  seen,
  unseen,
  visitStopped,
  onContentsChanged,
  reloadToken,
  onStart,
  onUnsure,
}: Props) {
  const [pending, setPending] = useState<Pending | null>(null)
  const [error, setError] = useState<Told | null>(null)
  const [done, setDone] = useState<Told | null>(null)
  // 台帳を読めたら、受け付けられた操作の結果は台帳の状態が答える。台帳でも不明・送信中なら、次に読めないときの注意は台帳の状態から出す（呼ぶ側の unreadCaution。HZ-107）
  const [seenToken, setSeenToken] = useState(reloadToken)
  if (seenToken !== reloadToken) {
    setSeenToken(reloadToken)
    if (done?.unreadText !== undefined) setDone({ text: done.text, follow: done.follow })
  }
  // 台帳を読み直せなくなったら、まだ送っていない確かめの窓は捨てる（送る窓と同じ。billing-link-m3-ui.md 14.5）
  if (unread && pending?.phase === 'confirm') setPending(null)
  const statusLabels = useStatusLabels()
  const sending = useRef(false)
  /** この部品がまだ画面にあるか（応答を待つ間に別の患者を開いた・ロックされた後に、読み直しや知らせを続けない。#1342）。 */
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const uid = useId()
  const ids = { done: `${uid}-done`, unseen: `${uid}-unseen`, error: `${uid}-error`, retry: `${uid}-retry`, op: (op: Op) => `${uid}-op-${op}` }
  // 操作の後のフォーカス（描いた後に置く。置き終えたら空にする。UI-7-6：body に落とさない）
  const focusTarget = useRef<string | null>(null)
  const [, setFocusTick] = useState(0)
  useEffect(() => {
    const id = focusTarget.current
    if (id === null) return
    const el = document.getElementById(id)
    if (el === null) return
    if (mayFocus(el)) el.focus()
    focusTarget.current = null
  })
  const focusOn = (id: string) => {
    focusTarget.current = id
    setFocusTick((n) => n + 1)
  }
  // ［レセコンで直した］は、もう手で直した後の記録なので数えない
  const deletionPending = pending !== null && pending.phase !== 'confirm' && pending.op !== 'fixed'
  useEffect(() => onDeletionPending(deletionPending), [deletionPending, onDeletionPending])
  /** 断られた知らせのうち、次にすることを読み直した台帳が答えるもの。 */
  const errorAwaitsLedger = error?.unreadText !== undefined
  const awaitsLedger: CorrectionUnsure = errorAwaitsLedger || done?.unreadText !== undefined ? 'reread' : null
  const unsure: CorrectionUnsure = pending === null || pending.phase === 'confirm' ? awaitsLedger : pending.phase === 'sending' ? 'sending' : 'unknown'
  // 描く前に知らせる（読み直す前の「受理」などを一瞬でも出さない）
  useLayoutEffect(() => onUnsure(unsure), [unsure, onUnsure])
  if (md === null) return null

  const settled = encounter.status === 'settled'
  // 削除した後は、比べて直す相手がレセコンにない。削除の途中・不明の間は「手で直さないで」と食い違う（14.8）
  // 台帳にまだ出ていなくても、この画面から削除を送って結果が分からない間は同じ（台帳で削除が不明のときと同じにする。PR #1067 の動作確認 R7）。
  // 操作の後の読み直しの間・台帳を読み直せない間も、古い状態から指示を出さない。拒否・届かなかったで、レセコンに中途データがないときも、比べる相手がない（14.8）
  const noInstruction = deletionPending || rereading || unread
  const cancelledDiseases = !noInstruction && mayBeAtReceipt(md) && md.cancelledDiseaseCount !== null && md.cancelledDiseaseCount > 0 && md.deletion !== 'deleting' && md.deletion !== 'unknown'
  const { canDelete, canFix, canRedelete } = availableOps(md, changedAfterSubmission !== null, deletionSubmissionId)
  const ops = canOperate && encounter.status !== 'cancelled'
  const day = formatDateOf(`${encounter.serviceDate}T00:00:00+09:00`)
  const inFlight = pending !== null && pending.phase !== 'confirm'

  const open = (op: Op) => {
    const target = op === 'redelete' ? deletionSubmissionId : md.submissionId
    if (target === null || (op === 'fixed' && seen === null)) return
    setError(null)
    setDone(null)
    onStart()
    // 窓を開くたびに新しい鍵（前の操作の鍵を使い回さない。HZ-111）
    const base = { submissionId: target, key: crypto.randomUUID(), phase: 'confirm' } as const
    if (op !== 'fixed') setPending({ ...base, op })
    else if (seen !== null) setPending({ ...base, op, seen, changed: changedAfterSubmission })
  }

  const cancelConfirm = () => {
    if (pending === null || pending.phase !== 'confirm') return
    const op = pending.op
    setPending(null)
    focusOn(ids.op(op))
  }

  const send = async (p: Pending) => {
    if (sending.current) return
    sending.current = true
    const retry = p.phase === 'unknown'
    setPending({ ...p, phase: retry ? 'retrying' : 'sending' })
    const unknown = () => {
      setPending({ ...p, phase: 'unknown' })
      focusOn(ids.retry)
    }
    try {
      let r: ApiResult<null>
      if (p.op === 'delete') r = await deleteMedicalData(p.submissionId, patient.patientId, encounterId, p.key)
      else if (p.op === 'fixed') r = await recordFixedAtReceipt(encounterId, patient.patientId, p.submissionId, p.key, p.seen.version)
      else r = await resendDeletion(p.submissionId, patient.patientId, encounterId, p.key)
      if (!alive.current) return
      if (r.ok) {
        setPending(null)
        const at = formatTime(new Date())
        setDone({ text: doneTexts[p.op](at), unreadText: doneUnreadTexts[p.op](at), ...(p.op === 'fixed' ? { follow: 'recorded' as const } : {}) })
        focusOn(ids.done)
        // 読み直しがすぐ失敗しても節を外させないよう、描いた後（上の useLayoutEffect）を待たずに知らせる
        onUnsure('reread')
        onReload()
        return
      }
      // 500 系は中継機の時間切れなども含み、サーバーで済んだかが分からない（送信と同じ。同じ鍵・同じ本文で確かめ直す。HZ-107）
      if (r.problem.status >= 500) {
        unknown()
        return
      }
      setPending(null)
      if (p.op === 'fixed' && r.problem.status === 409 && r.problem.type === 'contents-changed') {
        // 何も書かれていない。読み直した印で自動で送り直さない（職員が今の表とレセコンを見比べてから、もう一度押す）
        setError(contentsChanged(retry))
        focusOn(ids.error)
        onContentsChanged()
        onUnsure('reread')
        onReload()
        return
      }
      setError(retry ? recheckFailure(p.op, r.problem.status, r.problem.type) : { text: conflictText(p.op, r.problem.type) })
      focusOn(ids.error)
      onReload()
    } catch (e) {
      if (!alive.current) return
      if (e instanceof UnauthorizedError) {
        setPending(null)
        onUnauthorized()
      } else if (e instanceof ForbiddenError) {
        setPending(null)
        onForbidden()
        setError(retry ? recheckFailure(p.op, 403, '') : { text: 'この操作の権限がありません。必要なら管理者に頼んでください。' })
        focusOn(ids.error)
        // 確かめ直しなら、最初の操作が済んだかは読み直した台帳の状態が答える。最初の操作でも、待つ間に台帳を読めなくなっていれば節ごと消えるので、読み直す
        onReload()
      } else unknown() // 応答が届かない・形が読めない：結果が分からない
    } finally {
      sending.current = false
    }
  }

  const off = busy || pending !== null
  const fixButton = (primary: boolean) =>
    canFix && (
      <>
        <Button
          id={ids.op('fixed')}
          variant={primary ? 'primary' : 'normal'}
          data-main={primary ? '' : undefined}
          disabled={off || seen === null}
          aria-describedby={unseen === null ? undefined : ids.unseen}
          onClick={() => open('fixed')}
        >
          レセコンで直した
        </Button>
        {unseen !== null && (
          <span id={ids.unseen} className={styles.note}>
            {unseenTexts[unseen]}
          </span>
        )}
      </>
    )
  /**
   * 次にすること（#1327）：［レセコンで直した］が出ていれば見比べてもう一度。出ていなければ、中途データがレセコンにあり、変わった分が元に戻ったときだけ、
   * 足した分を消すよう書く。ほかは状態を確かめるだけにする（不明・送信中などに、手で直す指示を出さない。HZ-107）。
   */
  const next =
    ops && canFix
      ? nextTexts.again
      : error?.follow === 'contents-changed' && ops && md.deletion === null && deletable.includes(md.status) && changedAfterSubmission === null && !visitStopped
        ? nextTexts.takeBack
        : nextTexts.state
  /** 記録した後に、内容がまた変わっている（最初の記録の後の訂正を、済んだと読ませない）。 */
  const changedAgain = done?.follow === 'recorded' && !unread && !settling && changedAfterSubmission !== null
  const redeleteButton = canRedelete && (
    <Button id={ids.op('redelete')} variant={md.deletion !== 'rejected' && !settled && !primaryElsewhere ? 'primary' : 'normal'} disabled={off} onClick={() => open('redelete')}>
      削除を送り直す
    </Button>
  )
  const deleteButton = (primary: boolean) =>
    canDelete && (
      <Button id={ids.op('delete')} variant={primary ? 'primary' : 'normal'} data-main={primary ? '' : undefined} disabled={off} onClick={() => open('delete')}>
        中途データを削除する
      </Button>
    )

  // 削除の後に送り直せないことを、削除の前に知らせる（削除は止めない。14.8）
  const caution =
    pending === null || pending.op === 'fixed'
      ? null
      : blockers === null
        ? '中途データの内容を読めていないため、削除の後に送り直せるかどうか分かりません。削除すると、レセコンにこの受付の中途データがなくなります。'
        : deletionCaution(blockers)

  const today = encounter.serviceDate === clinicToday()
  const encounterText = `対象の受付：${day} ${formatTime(encounter.acceptedAt)} 受付${today ? '（本日）' : ''}　${encounter.department.name}　担当 ${staffName(encounter.attendingPhysician)}　${statusLabels[encounter.status]}`

  return (
    <>
      {cancelledDiseases && (
        <Notice kind="warning">
          {settled
            ? '会計済みの受付です。送った後に、病名が取消されました。下の表の病名（今の ZERO の病名。取消した病名は入りません）と、レセコンの病名を比べて、レセコンで直してください。請求の済んだ月の訂正・返戻の扱いは、ZERO の外で行います。'
            : '送った後に、病名が取消されました。下の表の病名（今の ZERO の病名。取消した病名は入りません）と、レセコンの病名を比べて、レセコンを ZERO の内容に直してください。'}
          {/* 比べる範囲を、この受付で送った病名に絞る（#928 の臨床安全 R6） */}
          {`比べるのは、レセコンのこの受付（${day}）の病名です。`}
        </Notice>
      )}
      {!noInstruction &&
        md.deletion !== null &&
        deletionTexts[md.deletion] !== undefined &&
        (md.deletion === 'deleting' || md.deletion === 'deleted' ? (
          <p>
            {deletionTexts[md.deletion]}
            {md.deletion === 'deleted' && md.resendRequired === false && '送り直すものはありません（送った内容がすべて取消されています）。'}
          </p>
        ) : (
          <Notice kind="warning">{deletionTexts[md.deletion]}</Notice>
        ))}
      <ZeroLook>
        {done !== null && (!unread || done.unreadText !== undefined) && (
          <Notice kind={unread || changedAgain ? 'warning' : 'done'}>
            <span id={ids.done} tabIndex={-1} data-hold="">
              {unread ? done.unreadText : `${done.text}${changedAgain ? `その後に、ZERO の内容がまた変わっています。${next}` : ''}`}
            </span>
          </Notice>
        )}
        {error !== null && (!unread || errorAwaitsLedger) && (
          <Notice kind={unread || error.caution === true ? 'warning' : 'error'}>
            <span id={ids.error} tabIndex={-1} data-hold="">
              {unread ? error.unreadText : `${error.text}${error.follow !== undefined && !settling ? next : ''}`}
            </span>
          </Notice>
        )}
        {pending !== null && (pending.phase === 'unknown' || pending.phase === 'retrying') && (
          <Notice kind="warning">
            {unknownTexts[pending.op]}
            {unread && unknownUnreadTexts[pending.op]}{' '}
            <Button id={ids.retry} data-hold="" variant={primaryElsewhere ? 'normal' : 'primary'} busy={pending.phase === 'retrying'} busyText="確かめています…" onClick={() => void send(pending)}>
              {retryLabels[pending.op]}
            </Button>
          </Notice>
        )}
        {/* 結果が分からない間は、ほかの操作を出さない（確かめ直しだけにする） */}
        {!unread && ops && (canDelete || canFix || canRedelete) && !inFlight && (
          <>
            {settled ? (
              <div className={styles.ops}>
                <div className={styles.acts}>{fixButton(!primaryElsewhere)}</div>
                {(canDelete || canRedelete) && (
                  <>
                    <hr className={styles.divider} />
                    <div className={styles.apart}>
                      <span className={styles.note}>会計済みの受付では、中途データの削除・送り直しをすすめません（締めた会計と食い違うことがあります）。</span>
                      {deleteButton(false)}
                      {redeleteButton}
                    </div>
                  </>
                )}
              </div>
            ) : (
              <div className={styles.acts}>
                {/* 一部だけ登録では、レセコンで残りを入れるのが先で、削除をすすめない。内容の表を出せていないときも、見ずに消させない（#822・#1342）。塗らず、最初のフォーカスも置かない */}
                {deleteButton(!primaryElsewhere && md.status !== 'partial' && unseen !== 'contents')}
                {fixButton(md.deletion === 'rejected' && !primaryElsewhere)}
                {/* 拒否では、送り直しは間を空けて後ろに置く（14.6。UI-2-6） */}
                {md.deletion === 'rejected' && redeleteButton !== false ? <span className={styles.gap}>{redeleteButton}</span> : redeleteButton}
                {canDelete && <span className={styles.note}>削除の後に送り直すものがあれば、新しい内容で送り直します（取消した病名は送りません）。</span>}
              </div>
            )}
          </>
        )}
        {pending !== null && (pending.phase === 'confirm' || pending.phase === 'sending') && (
          <Dialog title={titles[pending.op]} onCancel={pending.phase === 'sending' ? undefined : cancelConfirm} focusTitle>
            <DialogPatient
              label="対象の患者："
              name={patient.name}
              nameKana={patient.nameKana}
              patientNumber={<PatientNumber value={patient.patientNumber} />}
              birth={formatBirth(patient.birthDate, patient.age)}
              sex={sexLabels[patient.sex]}
              marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
            />
            {/* どの受付の中途データか（billing-link-m3.md 12.12 の約束。窓D5 の「操作している受付」と同じ形。受付を指す札には日付を入れる） */}
            <DialogContext>
              <p className={styles.line}>{encounterText}</p>
              {externalVisitRef !== null && <p className={styles.line}>{`レセコンの受付：${externalVisitRef}`}</p>}
            </DialogContext>
            <DialogBody label="操作の内容">
              {caution !== null && (
                <p>
                  <strong>{caution}</strong>
                </p>
              )}
              {pending.op === 'fixed' ? (
                <div className={styles.stack}>
                  {pending.changed !== null && <p>{`送った後に変わったところ：${changedPartsText(pending.changed, fixedPartNames)}`}</p>}
                  <p>{fixedAim(day, pending.seen.at)}</p>
                  <p>{fixedCheck}</p>
                </div>
              ) : (
                <p>{bodies[pending.op](day)}</p>
              )}
              {pending.op !== 'fixed' && settled && <p>会計済みの受付です。中途データの削除・送り直しをすすめません（締めた会計と食い違うことがあります）。</p>}
            </DialogBody>
            <DialogActions
              cancel={
                <Button disabled={pending.phase === 'sending'} onClick={cancelConfirm}>
                  やめる
                </Button>
              }
              action={
                <Button variant={pending.op === 'fixed' ? 'primary' : 'heavy'} busy={pending.phase === 'sending'} busyText="送っています…" onClick={() => void send(pending)}>
                  {titles[pending.op]}
                </Button>
              }
            />
          </Dialog>
        )}
      </ZeroLook>
    </>
  )
}
