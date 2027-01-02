// 画面B の「3. 中途データ」（docs/specs/billing-link-m3-ui.md 14節）の、下見の応答の形と、止まる理由・終わりの文の決め方。画面から切り離して試験できるようにする。
// 下見は billing-medical-data.md 6.1 の GET medical-data-preview。応答は使う項目だけを確かめて型にし、形が違えば UnexpectedResponseError にする（読めない内容を「送るものがない」と読ませない）。
// 栄養指導の記録の中身・記録の ID、請求用コードの値は持たない（14.3。REQ-701・HZ-169）。
import { UnexpectedResponseError } from '../auth/session'
import type { MedicalDataView, receiptVisitStop } from '../reception/api'
import { isHold, medicalHoldEnding, medicalReasonText, type PatientStop } from './patientCheck'

// ---- 下見の形 ----

export type PreviewDrug = {
  readonly key: string
  readonly name: string
  readonly mode: 'uniform' | 'per_timing'
  readonly amount: string | null
  readonly unit: string
  /** once（1回量）・daily（1日量）。知らない値もそのまま持ち、画面で「分かりません」と出す。 */
  readonly per: string
  readonly timings: readonly { readonly timing: string; readonly amount: string }[]
  readonly usageName: string | null
  readonly timesPerDay: number | null
  readonly durationKind: string
  readonly durationValue: number
  readonly conversions: readonly string[]
}

export type PreviewDisease = {
  readonly key: string
  /** 修飾語をつないだ病名。 */
  readonly name: string
  readonly coded: boolean
  readonly corrected: boolean
  readonly primary: boolean
  readonly suspected: boolean
  readonly startedOn: string | null
  readonly outcome: string
  readonly outcomeOn: string | null
}

export type PreviewLab = { readonly key: string; readonly name: string; readonly destination: string }

export type PreviewNutrition = {
  readonly key: string
  readonly guidedAt: string
  readonly minutes: number
  readonly form: string
  readonly requested: boolean
  readonly recordedByName: string | null
  readonly versionNumber: number
}

export type NotSentLabs = { readonly key: string; readonly orderedOn: string; readonly orderedByName: string | null; readonly testNames: readonly string[] }

export type Blocker = {
  readonly code: string
  /** 処方・検査の行（薬・検査の名前だけ）。 */
  readonly names: readonly string[]
  /** 当たった行の数（names は同じ名前をまとめない）。 */
  readonly count: number
  /** 書きかけの栄養指導の記録の書き手（表示名。読めなければ null）。 */
  readonly authors: readonly (string | null)[]
}

export type MedicalDataPreview = {
  readonly patientId: string
  readonly encounterId: string
  readonly externalPatientNumber: string | null
  /** 窓で見た内容の印。送信の本文にそのまま入れる。止まる理由があれば null。中身を読まず、画面・ログに出さない。 */
  readonly contentsVersion: string | null
  readonly drugs: readonly PreviewDrug[]
  readonly diseases: readonly PreviewDisease[]
  readonly labs: readonly PreviewLab[]
  readonly nutrition: readonly PreviewNutrition[]
  readonly labsNotSent: readonly NotSentLabs[]
  readonly nutritionRequestsAwaitingRecord: number
  readonly blockers: readonly Blocker[]
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function rec(value: unknown): Record<string, unknown> {
  if (!isRecord(value)) throw new UnexpectedResponseError('中途データの下見の形が違います')
  return value
}

function str(value: unknown, what: string): string {
  if (typeof value !== 'string') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

function num(value: unknown, what: string): number {
  if (typeof value !== 'number') throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

const optStr = (value: unknown): string | null => (typeof value === 'string' ? value : null)

function list(value: unknown, what: string): unknown[] {
  if (!Array.isArray(value)) throw new UnexpectedResponseError(`${what} の形が違います`)
  return value
}

const strings = (value: unknown): string[] => (Array.isArray(value) ? value.filter((v): v is string => typeof v === 'string') : [])

function parseDrug(value: unknown, i: number): PreviewDrug {
  const r = rec(value)
  const mode = r.mode
  if (mode !== 'uniform' && mode !== 'per_timing') throw new UnexpectedResponseError('量の書き方の形が違います')
  return {
    key: `${optStr(r.versionId) ?? ''}-${String(r.lineNo ?? '')}-${i}`,
    name: str(r.drugName, '薬の名前'),
    mode,
    amount: mode === 'uniform' ? str(r.amount, '量') : null,
    // 単位は表示名。古い応答では符号だけ（符号は画面に出さない決まりだが、単位のない量を出すより安全な側に倒す）。
    unit: optStr(r.unitLabel) ?? str(r.unit, '量の単位'),
    per: str(r.per, '1回量・1日量の別'),
    timings: mode === 'uniform' ? [] : list(r.timings, '時点ごとの量').map((t) => ({ timing: str(rec(t).timing, '時点'), amount: str(rec(t).amount, '時点ごとの量') })),
    usageName: optStr(r.usageName),
    timesPerDay: typeof r.timesPerDay === 'number' ? r.timesPerDay : null,
    durationKind: str(r.durationKind, '日数の種類'),
    durationValue: num(r.durationValue, '日数'),
    conversions: strings(r.conversions),
  }
}

function parseDisease(value: unknown, i: number): PreviewDisease {
  const r = rec(value)
  const modifiers = Array.isArray(r.modifiers) ? r.modifiers.map(rec) : []
  const joined = (position: string) => modifiers.filter((m) => m.position === position).map((m) => optStr(m.name) ?? '（名前を読めない修飾語）').join('')
  return {
    key: `${optStr(r.versionId) ?? ''}-${i}`,
    name: `${joined('prefix')}${optStr(r.name) ?? '（名前を読めない病名）'}${joined('suffix')}`,
    coded: r.coded !== false,
    corrected: r.changeKind === 'corrected',
    primary: r.primary === true,
    suspected: r.suspected === true,
    startedOn: optStr(r.startedOn),
    outcome: optStr(r.outcome) ?? 'none',
    outcomeOn: optStr(r.outcomeOn),
  }
}

function parseBlocker(value: unknown): Blocker {
  const r = rec(value)
  const code = str(r.code, '送れない理由')
  if (Array.isArray(r.lines)) {
    const names = r.lines.map((l) => {
      const line = rec(l)
      return optStr(line.testName) ?? optStr(line.drugName) ?? '名前を読めません'
    })
    return { code, names, count: names.length, authors: [] }
  }
  if (isRecord(r.lines)) {
    const authors = Array.isArray(r.lines.authors) ? r.lines.authors.map((a) => optStr(rec(a).displayName)) : []
    return { code, names: [], count: typeof r.lines.count === 'number' ? r.lines.count : authors.length, authors }
  }
  return { code, names: [], count: 0, authors: [] }
}

export function parsePreview(value: unknown): MedicalDataPreview {
  const r = rec(value)
  const blockers = list(r.blockers, '送れない理由').map(parseBlocker)
  const contentsVersion = optStr(r.contentsVersion)
  // 止まる理由がないのに印がない応答では、見た内容の印を送れない（送信は必ず 400 になる）。読めない応答として扱う。
  if (blockers.length === 0 && contentsVersion === null) throw new UnexpectedResponseError('確かめた内容の印がありません')
  return {
    patientId: str(r.patientId, '患者ID'),
    encounterId: str(r.encounterId, '受付の識別子'),
    externalPatientNumber: optStr(r.externalPatientNumber),
    contentsVersion,
    drugs: list(r.drugs, '処方').map(parseDrug),
    diseases: list(r.diseases, '病名').map(parseDisease),
    labs: list(r.labs, '検査').map((v, i) => {
      const x = rec(v)
      return { key: `${optStr(x.versionId) ?? ''}-${i}`, name: str(x.testName, '検査の名前'), destination: optStr(x.destination) ?? '' }
    }),
    nutrition: list(r.nutrition, '栄養指導').map((v, i) => {
      const x = rec(v)
      return {
        key: `${i}`,
        guidedAt: str(x.guidedAt, '指導の日時'),
        minutes: num(x.guidanceMinutes, '指導の時間'),
        form: str(x.guidanceForm, '個別・集団の別'),
        requested: x.requested === true,
        recordedByName: optStr(x.recordedByName),
        versionNumber: num(x.versionNumber, '版'),
      }
    }),
    labsNotSent: list(r.labsNotSent, '送らない検査').map((v, i) => {
      const x = rec(v)
      return { key: `${optStr(x.labOrderId) ?? ''}-${i}`, orderedOn: str(x.orderedOn, '指示の日'), orderedByName: optStr(x.orderedByName), testNames: strings(x.testNames) }
    }),
    nutritionRequestsAwaitingRecord: num(r.nutritionRequestsAwaitingRecord, '記録のない依頼の数'),
    blockers,
  }
}

// ---- 送る操作の形（14.6） ----

/**
 * この状態で送る操作：first（最初の送信）・retry（同じ世代の送り直し）・replace（削除の後の新しい世代）。送る番でなければ null
 * （送信中・不明・受理など、削除の途中、送り直すものがない削除の後）。取消の受付・レセコンの受付の取消は呼ぶ側で除く。
 */
export type SendTurn = 'first' | 'retry' | 'replace'

export function sendTurnOf(md: MedicalDataView): SendTurn | null {
  if (md.deletion !== null) return md.deletion === 'deleted' && md.resendRequired === true && md.submissionId !== null ? 'replace' : null
  switch (md.status) {
    case 'not_submitted':
      return md.submissionId === null ? 'first' : 'retry'
    case 'rejected':
    case 'conflict':
      return md.submissionId === null ? null : 'retry'
    default:
      return null
  }
}

/** 中途データがレセコンにある・ありうる状態か（「1つも送っていません」と書けない。HZ-107）。 */
export function mayBeAtReceipt(md: MedicalDataView): boolean {
  if (md.deletion === 'deleted') return false
  return md.status !== 'not_submitted' && md.status !== 'rejected'
}

/**
 * 送信・削除の結果がまだ分からない状態か（送信中・不明、削除の送信中・不明。状態を読めないときも）。この間は、ZERO から送らない検査もレセコンに手で入れさせない
 * （届いていない送信の後に手で入れると、照会がそれを ZERO の送信と読み、処方・病名が漏れたまま「受理」になりうる。14.3。HZ-107・HZ-171）。
 */
export function resultPending(md: MedicalDataView | null): boolean {
  return md === null || md.status === 'sending' || md.status === 'unknown' || md.deletion === 'deleting' || md.deletion === 'unknown'
}

/** 台帳を読み直せない間に、手で入れるのを止める文（14.5。送信の知らせと同じ文を使う）。 */
export const notEnterText = '［状態を読み直す］で確かめるまで、レセコンに手で入れないでください（二重になります）。'
const notFixText = '［状態を読み直す］で確かめるまで、レセコンの中途データを手で直したり入れたりしないでください。'

/** 結果が分かった削除の状態（deletion の値）。ここにない値は「分からない」とする（知らない値を黙って通さない）。 */
const settledDeletions: readonly string[] = ['deleted', 'rejected', 'still_present', 'not_delivered', 'auth_failure', 'other_terminal_in_use']

/**
 * 台帳を読み直せない間に節 3 に残す注意（14.5。#1326。HZ-107）。md は、最後に読めた台帳の中途データの状態（台帳を1度も読めていなければ呼ばない）。
 * 残すのは、送った中途データがどうなったかが片付いていない状態だけ：送信・削除の不明と送信中、相違（送ったものと違う中途データがレセコンにある）、
 * 状態の値を読めないとき。ほかの状態（受理・拒否など）では null（読み込みの失敗だけを出す）。
 */
export function unreadCaution(md: MedicalDataView | null): { readonly about: 'send' | 'deletion'; readonly text: string } | null {
  const lead = '中途データの状態を読み直せていません。'
  const send = (last: string) => ({ about: 'send', text: `${lead}${last}${notEnterText}` }) as const
  const deletion = (last: string) => ({ about: 'deletion', text: `${lead}${last}レセコンに残っているかどうかは分かりません。${notFixText}` }) as const
  if (md === null) return send('前に読んだときも状態が分からず、レセコンに入っているかもしれません。')
  if (md.deletion !== null) {
    if (md.deletion === 'unknown') return deletion('最後に読めたときは、削除の結果が「不明」でした。')
    if (md.deletion === 'deleting') return deletion('最後に読めたときは、削除を送信中でした。')
    return settledDeletions.includes(md.deletion) ? null : deletion('最後に読めたときも、削除の状態が分かりませんでした。')
  }
  switch (md.status) {
    case 'unknown':
      return send('最後に読めたときは「不明」で、レセコンに入ったかどうかは分かりません。')
    case 'sending':
      return send('最後に読めたときは「送信中」で、レセコンに入ったかどうかは分かりません。')
    case 'conflict':
      return send('最後に読めたときは「相違」で、レセコンに内容の違う中途データがありました。')
    default:
      return null
  }
}

const visitUnsettledEnding = '［状態を読み直す］で確かめるまで、レセコンに手で入れないでください（取り消す受付に入るおそれがあります）。'
const mixupEnding = 'レセコンにも入れないで、管理者に知らせてください。患者番号が、別の患者のものになっているおそれがあります。'

/** visit は取り消す受付に、mixup は別の患者の会計に入れてしまうおそれ、wait は後で確定した分の漏れ（送信・削除の結果が分からないこととは、起きる害が違う）。 */
export type UnreadCaution = { readonly about: 'send' | 'deletion' | 'visit' | 'mixup' | 'wait'; readonly text: string }

/**
 * 台帳を読み直せない間に節 3 に残す注意の全体（14.5。#1330）：unreadCaution に、最後に読めたときに出していた「レセコンに入れないで」の3つ
 * （レセコンの受付の取消が結果待ち、患者番号の対応が変わった、手で入れる前に片付くのを待つ理由がある。3つ目は #822）を足す。読めている間に知らせを出していなかった受付では残さない（HZ-106・HZ-107）。
 */
export function heldCaution(
  md: MedicalDataView | null,
  seen: {
    readonly visitStop: ReturnType<typeof receiptVisitStop>
    /** 最後に読めた下見に patient-link-changed があった。 */
    readonly linkChanged: boolean
    /** 最後に読めた下見で、片付くのを待つ理由と、手で入れるしかない理由が重なっていた（waitsBeforeEntering）。 */
    readonly waiting?: boolean
  },
): UnreadCaution | null {
  const pending = unreadCaution(md)
  // 知らせ（14.4）は送る番の受付でだけ出す。取消の結果待ちと重なったら、取消の文だけにする（読めている間と同じ）
  const linkChanged = seen.linkChanged && seen.visitStop === null && md !== null && sendTurnOf(md) !== null
  if (pending !== null)
    return linkChanged
      ? { about: 'mixup', text: `${pending.text}レセコンの患者番号の対応も変わっていました。管理者に知らせてください。患者番号が、別の患者のものになっているおそれがあります。` }
      : pending
  if (seen.visitStop === 'unsettled')
    return { about: 'visit', text: `中途データの状態を読み直せていません。最後に読めたときは、レセコンの受付の取消の結果がまだ分かっていませんでした。${visitUnsettledEnding}` }
  if (linkChanged) return { about: 'mixup', text: `中途データの状態を読み直せていません。最後に読めたときは、結び付けの後に、レセコンの患者番号の対応が変わっていました。${mixupEnding}` }
  // 手で入れるしかない理由は、待つ理由が片付くまで入れさせない（後で確定した分が漏れる。HZ-168・HZ-170）
  if (seen.waiting === true && seen.visitStop === null && md !== null && sendTurnOf(md) !== null)
    return { about: 'wait', text: '中途データの状態を読み直せていません。最後に読めたときは、先に片付ける理由が残っていて、中途データを送れませんでした。［状態を読み直す］で片付いたことを確かめるまで、まだレセコンに入れないでください。' }
  return null
}

/**
 * 送信が 409 で断られ、台帳も読み直せない間に残す文（14.5。#1330）。サーバーの答えは、最後に読めた台帳より新しい。「入れないで」に当たらない符号では null。
 * どれも「1つも送っていません」と書かない（続けて読めない間に、ほかの職員が送ることがある。HZ-107）。
 */
export function refusedUnreadText(type: string, replacing: boolean): string | null {
  const unread = '中途データの状態も読み直せていません。'
  switch (type) {
    case 'visit-cancellation-unsettled':
      return `レセコンの受付の取消の結果がまだ分かっていないため、中途データを送れませんでした（ここからは送っていません）。${unread}${visitUnsettledEnding}`
    case 'patient-link-changed':
      // 「確かめるまで」と書かない（読み直しても片付かず、管理者の確かめが要る。HZ-106）
      return `結び付けの後に、レセコンの患者番号の対応が変わったため、中途データを送れませんでした（ここからは送っていません）。${unread}${mixupEnding}`
    case 'already-submitted':
    case 'submission-in-progress':
    case 'already-accepted':
    case 'inquiry-required':
    case 'not-latest-generation':
    case 'partial-needs-manual-fix':
      return `中途データは既に送られているため、この操作は受け付けられませんでした（ここからは送っていません）。${unread}${notEnterText}`
    case 'replace-not-allowed':
      return `この操作は受け付けられませんでした（ここからは送っていません）。レセコンに、前に送った中途データが残っているかもしれません。${unread}${notEnterText}`
    case 'receipt-medical-data-exists': {
      const lead = replacing
        ? 'レセコンに、削除したはずの中途データが残っています。送り直していません。'
        : 'レセコンに、この患者・この日・この診療科の中途データが既にあります（ZERO から送ったものではありません）。二重にしないよう、ここからは送っていません。'
      // 台帳を読み直せても「未送信」としか分からないので、確かめる先はレセコン
      return `${lead}${unread}レセコンで中身を確かめるまで、レセコンに手で入れないでください（二重になります）。`
    }
    default:
      return null
  }
}

// ---- 止まる理由（14.4） ----

/** 止：レセコンにも入れない。待：片付くのを待つ。手：レセコンで手で入れるしかない。空：送るものがない。 */
type Kind = 'stop' | 'wait' | 'manual' | 'empty'

/** 理由を並べる順（先に片付けるものが上。サーバーの順でない）。知らない符号は「待」の最後に入れる。 */
const order: readonly (readonly [string, Kind])[] = [
  ['patient-link-changed', 'stop'],
  // 患者の照らしで止まった理由のうち「止」に当たるもの（画面が覚えた理由にだけ使う。サーバーの下見の符号ではない）
  ['patient-held', 'stop'],
  ['encounter-not-finished', 'wait'],
  ['no-finalized-record', 'wait'],
  ['open-prescription-correction', 'wait'],
  ['open-order-drafts', 'wait'],
  ['open-nutrition-record-drafts', 'wait'],
  ['physician-link-missing', 'wait'],
  ['department-link-missing', 'wait'],
  ['same-day-medical-data-submitted', 'manual'],
  ['receipt-patient-number-not-canonical', 'manual'],
  ['lab-claim-code-missing', 'manual'],
  ['drug-claim-code-missing', 'manual'],
  ['dose-not-convertible', 'manual'],
  ['medical-data-too-large', 'manual'],
  ['medical-data-empty', 'empty'],
]
const unknownRank = order.findIndex(([code]) => code === 'same-day-medical-data-submitted') - 0.5

const kindOf = (code: string): Kind => order.find(([c]) => c === code)?.[1] ?? 'wait'

/** 名前を省かずに並べる（同じ名前は1回）。 */
const namesOf = (b: Blocker) => [...new Set(b.names)].join('、')

function reasonText(b: Blocker, onlyDose: boolean): string {
  switch (b.code) {
    case 'patient-link-changed':
      return '結び付けの後に、レセコンの患者番号の対応が変わりました。'
    case 'encounter-not-finished':
      return '診察がまだ終わっていません。医師の記録の確定の後に送れます。'
    case 'no-finalized-record':
      return '確定した医師の記録がありません。医師に記録の確定を頼んでください。'
    case 'open-prescription-correction':
      return '処方の訂正が確定していません。医師に、訂正の確定か破棄を頼んでください。'
    case 'open-order-drafts':
      return '確定していない処方・検査の指示・栄養指導の依頼があります。医師に、確定か破棄を頼んでください。'
    case 'open-nutrition-record-drafts': {
      const authors = b.authors.length === 0 ? [null] : b.authors
      return `確定していない栄養指導の記録が${b.count}件あります（書いている職員：${[...new Set(authors.map((a) => a ?? '名前を読めません'))].join('、')}）。管理栄養士に、確定か破棄を頼んでください。`
    }
    case 'physician-link-missing':
      return '担当医にレセコンの医師コードが対応づけられていないため、送れません。管理者に医師の対応づけを頼んでください。'
    case 'department-link-missing':
      return '受付の診療科にレセコンの診療科コードが対応づけられていないため、送れません。管理者に診療科の対応づけを頼んでください。'
    case 'same-day-medical-data-submitted':
      // その受付の送信の結果はここからは分からないので、レセコンに入っているとは言い切らない（PR #1020 の臨床安全の R3）
      return '同じ日・同じ診療科の別の受付で、中途データを送っています。送信の結果は、その受付の会計連携で確かめてください。'
    case 'lab-claim-code-missing':
      return `請求用コードのない検査が${b.count}件あります（${namesOf(b)}）。このため、ほかの処方・病名・栄養指導も ZERO から送れません。`
    case 'drug-claim-code-missing':
      return `請求用コードのない薬が${b.count}件あります（${namesOf(b)}）。このため、ほかの処方・病名・検査・栄養指導も ZERO から送れません。`
    case 'dose-not-convertible':
      return `レセコンへ送る量に直せない処方が${b.count}件あります（${namesOf(b)}）。${onlyDose ? '医師に処方の書き方の訂正を頼むと、訂正の確定の後に送れます。' : ''}`
    case 'medical-data-too-large':
      return '内容が多すぎて、ZERO から送れません。'
    case 'medical-data-empty':
      return '送る処方・病名・検査・栄養指導がありません。'
    default:
      return `送れない理由があります（${b.code}）。状態を読み直しても残るときは、管理者に知らせてください。`
  }
}

export type Ending = { readonly lead: string; readonly strong: string; readonly rest: string }

export type Stop = {
  /** 「この受付の中途データは、1つも送っていません…」。送るものがないだけ・相違のときは null。 */
  readonly lead: string | null
  readonly reasons: readonly string[]
  /** 次にすること（1つだけ）。なければ null。 */
  readonly ending: Ending | null
  /** 押せない操作の横の文（UI-5-7）。 */
  readonly beside: string
  /** すべてをレセコンで入れる案内を出しているか（依頼の知らせの文を合わせる）。 */
  readonly enterAll: boolean
  /** 終わりの文が「レセコンに入れないで」か（「ZERO から送らない検査」の枠の文を合わせる。14.3）。 */
  readonly hold: boolean
  /** 送るものがないだけ（漏れではないので、お知らせの形にする）。 */
  readonly onlyEmpty: boolean
}

/** 「下の表『この受付の内容』」と名指しする（すぐ下の「送らない検査」まで入れさせない。HZ-167）。 */
const enterAllText = { before: '下の表「この受付の内容」を', strong: 'すべて', after: '、レセコンで入れてください。' } as const

/** 「すべてをレセコンで入れる」の終わりの文（14.4 の順4。医師コードの拒否の案内（14.6）でも同じ文にする）。 */
function enterAllEnding(o: { settled: boolean; requests: number }, condition: string): Ending {
  // 会計済みの受付では、もうレセコンに入っていることが多い。二重に入れさせない（PR #1020 の臨床安全の R1。HZ-107）
  const check = o.settled
    ? 'レセコンで会計に入っているかを確かめてください。入っていないときだけ、'
    : 'レセコンに、この受付の分がまだ入っていないことを確かめてから、'
  return {
    lead: `${o.requests > 0 ? '今日の栄養指導がこれからなら、その記録の確定を待ってください。' : ''}${condition}${check}${enterAllText.before}`,
    strong: enterAllText.strong,
    rest: enterAllText.after,
  }
}

/**
 * 止まる理由の知らせ（14.4）。先頭の文 → 理由 → 終わりの文1つ。手で入れる案内は、手で入れるしかない理由だけのときに限る
 * （ほかの理由が片付く前に入れると、別の患者の会計に入る（HZ-106）か、後で確定した分が漏れる（HZ-168・HZ-170））。
 */
export function stopOf(
  blockers: readonly Blocker[],
  o: {
    turn: SendTurn
    conflict: boolean
    settled: boolean
    requests: number
    /** 前に送って、患者の照らしで止まった理由（下見には出ないので、画面が覚えている。15.3。#1636）。unsure は、その後に送った結果が分からない間。 */
    patient?: { readonly stop: PatientStop; readonly unsure: boolean } | null
  },
): Stop {
  const rank = (code: string) => {
    const i = order.findIndex(([c]) => c === code)
    return i === -1 ? unknownRank : i
  }
  const patient = o.patient ?? null
  const remembered = patient === null ? null : { code: isHold(patient.stop) ? 'patient-held' : 'receipt-patient-number-not-canonical', names: [], count: 0, authors: [] }
  const sorted = [...blockers, ...(remembered === null ? [] : [remembered])].sort((a, b) => rank(a.code) - rank(b.code))
  const kinds = new Set(sorted.map((b) => kindOf(b.code)))
  const linkChanged = blockers.some((b) => b.code === 'patient-link-changed')
  const onlyDose = sorted.every((b) => kindOf(b.code) !== 'manual' || b.code === 'dose-not-convertible')
  const onlyEmpty = sorted.length > 0 && sorted.every((b) => b.code === 'medical-data-empty')

  let ending: Ending | null = null
  let enterAll = false
  let hold = false
  if (kinds.has('stop')) {
    hold = true
    // 番号の対応の変更もあるときは、管理者に知らせる文を先に出す（15.3）
    ending =
      patient !== null && isHold(patient.stop) && !linkChanged
        ? medicalHoldEnding(patient.stop)
        : { lead: '', strong: 'レセコンにも入れないで、管理者に知らせてください。', rest: '患者番号が、別の患者のものになっているおそれがあります。' }
  } else if (o.conflict || kinds.has('empty') || !kinds.has('manual')) {
    ending = null // 相違ではレセコンに中途データがあるので、レセコンで入れる案内を出さない（MD-V15）
  } else if (kinds.has('wait')) {
    hold = true
    ending = { lead: '', strong: 'まだレセコンに入れないでください。', rest: 'ほかの理由が片付いてから［状態を読み直す］を押すと、レセコンで入れる案内が出ます。' }
  } else {
    enterAll = true
    ending = enterAllEnding(o, onlyDose ? '処方を訂正しないときは、' : '')
  }

  let lead: string | null = null
  if (!onlyEmpty && !o.conflict) {
    lead =
      o.turn === 'replace'
        ? '削除の後、新しい中途データは1つも送っていません（処方・病名・検査・栄養指導のどれも）。レセコンからは削除したままです。'
        : 'この受付の中途データは、1つも送っていません（処方・病名・検査・栄養指導のどれも）。'
  }

  let beside = '上の理由が片付くと送れます。'
  if (sorted.length > 0 && sorted.every((b) => b.code === 'dose-not-convertible')) beside = '処方の訂正が確定すると送れます。'
  else if (kinds.has('stop') || kinds.has('manual')) beside = 'ZERO からは送れません（上の理由）。'
  else if (onlyEmpty) beside = '送るものがありません（上の理由）。'

  return { lead, reasons: sorted.map((b) => (b === remembered && patient !== null ? medicalReasonText(patient.stop, patient.unsure) : reasonText(b, onlyDose))), ending, beside, enterAll, hold, onlyEmpty }
}

/** 手で入れるしかない理由と、片付くのを待つ理由が重なっているか（「まだレセコンに入れないでください」と出す受付。stopOf の hold のうち、患者番号の対応の変更でないもの）。 */
export function waitsBeforeEntering(blockers: readonly Blocker[]): boolean {
  const kinds = new Set(blockers.map((b) => kindOf(b.code)))
  return !kinds.has('stop') && !kinds.has('empty') && kinds.has('manual') && kinds.has('wait')
}

// ---- 送る順番（14.3。#822） ----

/** レセコンが、知らない診療科を断ったときの符号。新しい世代も結び付けた受付の診療科コードを送るので、内容が変わっていても同じ拒否になる。 */
const unknownDepartmentCode = '13'

/**
 * 送れば受理の見込みがある状態か（未送信・届かなかった・削除の後と、拒否の原因が次の送信で変わりうるとき）。
 * 送らない検査の枠に「中途データが受理された後に」と書いてよいかの1つ目の条件（14.3）。見込みがないのに書くと、来ない受理を待って入れ忘れる（HZ-168）。
 * renew は、送った後に内容が変わっていて、次が新しい世代になるか（physicianGuideOf と同じ判定）。
 */
export function mayBeAccepted(md: MedicalDataView, renew: boolean): boolean {
  const turn = sendTurnOf(md)
  if (turn === null) return false
  if (turn !== 'retry' || md.status === 'not_submitted') return true
  if (md.status !== 'rejected') return false
  switch (md.lastAttempt?.outcome) {
    case 'auth_failure':
    case 'other_terminal_in_use':
      return true
    case 'rejected':
      return renew && md.lastAttempt.errorCode !== unknownDepartmentCode
    default:
      return false
  }
}

// ---- 医師コードの拒否（14.6。#1309） ----

/** レセコンが、知らない医師コードを断ったときの符号（billing-link.md の模擬の約束。ORCA のエラーに倣う）。 */
const unknownPhysicianCode = '14'

export type PhysicianGuide = {
  readonly text: string
  /** すべてをレセコンで入れる案内。送り直しで直るとき・ほかに止まる理由があるときは null。 */
  readonly ending: Ending | null
}

/**
 * 医師コードの誤り（符号14）で拒否された後の、次の手。ほかの拒否では null。
 * 同じ世代の送り直しは、前に送った時の医師コードのまま送る（対応表を読み直さない。billing-medical-data.md 6.2）ので、対応づけを直しても同じ拒否になる。
 * 新しい世代（renew）は対応表を読み直す。ほかに止まる理由があるときは、その知らせの終わりの文に任せ、手で入れる案内を重ねない（HZ-106・HZ-168）。
 */
export function physicianGuideOf(md: MedicalDataView, o: { renew: boolean; stopped: boolean; settled: boolean; requests: number }): PhysicianGuide | null {
  if (md.status !== 'rejected' || md.deletion !== null || md.lastAttempt?.outcome !== 'rejected' || md.lastAttempt.errorCode !== unknownPhysicianCode) return null
  const head = 'レセコンが医師コードを受け付けませんでした（符号 14）。管理者に、担当医の医師コードの対応づけを確かめてもらってください。'
  if (o.stopped) return { text: head, ending: null }
  if (o.renew) return { text: `${head}対応づけが直ってから送り直してください（直した後の医師コードで送ります）。`, ending: null }
  return { text: `${head}対応づけを直しても、この中途データの送り直しは前と同じ医師コードで送るため、また拒否されます。`, ending: enterAllEnding(o, '') }
}

/** 来院が受理も結び付けもされていない（下見の中身が空で返る。表も0件も出さない。14.2）。 */
export const visitMissing = (p: MedicalDataPreview) => p.blockers.some((b) => b.code === 'visit-link-missing')

/** 削除の窓に足す注意（14.8）。止まる理由がない・送った内容がすべて取消された受付（正しい削除をためらわせない。HZ-138）では null。 */
export function deletionCaution(blockers: readonly Blocker[]): string | null {
  if (blockers.length === 0 || blockers.some((b) => b.code === 'medical-data-empty')) return null
  const reasons = stopOf(blockers, { turn: 'replace', conflict: false, settled: false, requests: 0 }).reasons.map((r) => r.replace(/。$/, '')).join('。')
  const mixup = blockers.some((b) => b.code === 'patient-link-changed')
    ? 'この中途データは、別の患者の会計に入っているおそれがあります。管理者に知らせてください。'
    : ''
  return `今は、削除の後に送り直せません（${reasons}）。${mixup}削除すると、レセコンにこの受付の中途データがなくなります。`
}

/** 記録がまだない栄養指導の依頼の知らせ（14.3）。0件なら null。「待つ」だけを書かない（別の日に指導する依頼では、待つと会計が止まる）。 */
export function requestsText(count: number, form: 'sendable' | 'enter-all' | 'blocked' | 'sent'): string | null {
  if (count <= 0) return null
  const head = `栄養指導の依頼が${count}件あり、記録がまだ確定していません。`
  switch (form) {
    case 'sendable':
      return `${head}今日の指導なら、記録の確定を待ってから送ってください。別の日の指導なら、このまま送れます。`
    case 'enter-all':
      return `${head}今日の指導なら、記録の確定を待ってから、レセコンで入れてください。別の日の指導なら、待たずに入れられます。`
    case 'blocked':
      return `${head}今日の指導なら、記録の確定も待ってください。`
    case 'sent':
      return `${head}記録が確定すると「送った後に変わった」の印が付きます。`
  }
}
