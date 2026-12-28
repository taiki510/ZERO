// 台帳の登録の画面（docs/specs/care-enrollment.md 11節）の、言葉と判定。部品から分けて、表の行ごとに試験できるようにする。
import { roleLabel } from '../../auth/roles'
import type { PatientDetail, Problem } from '../../patients/api'
import { formatDate } from '../../ui'
import type { CareStaff, LedgerEntry, PatientKey, PrimaryStaff, SimilarCounts, SourceLookup, StaffCandidate } from '../api'
import { staffText } from '../text'

/** この間は拾わないこと。照らしに通らない登録は、受診の抽出も検査の抽出も飛ばすので、両方を書く。 */
const NOT_PICKED = 'この間は、受診の途切れも、検査の抜けも拾いません。'

export const NOT_CONFIRMED_TEXT = '登録したときと同じ患者かどうかを、いまは確かめられませんでした。'

export type Attention = {
  /** 印「台帳の要確認」を出すか。 */
  readonly mark: boolean
  /** 本人の照らしができなかった（［読み直す］を添える）。 */
  readonly notConfirmed: boolean
  /** 状態の注意の文。 */
  readonly text: string | null
}

const asOf = (since: string | null) => (since === null ? '（最後の抽出から）' : `（${formatDate(since)} の抽出から）`)

/**
 * 登録ありの札の注意（11.3）。サーバーがいまの連携元と照らした currentSourceState で決め、画面では生年月日を比べない。
 * 本人の確かめの記録がない登録は、次にすることを職種に合わせて添える（登録を終えられる職員か。#825）。
 * 例外は、最後の抽出が malformed のとき：患者だけを読む照らしでは、予約・受診・検査の記録の崩れが分からないため。
 */
export function attentionOf(e: LedgerEntry, canManage: boolean): Attention {
  const last = e.lastSourceState
  const lastText = `${e.lastSourceStateText ?? '連携元での状態が不明'}${asOf(e.sourceStateSince)}。${NOT_PICKED}`
  if (e.currentSourceState === null) {
    const odd = last !== null && last !== 'readable'
    return { mark: odd, notConfirmed: true, text: odd ? lastText : null }
  }
  if (e.currentSourceState === 'identity_mismatch')
    return {
      mark: true,
      notConfirmed: false,
      text: `登録のときに確かめた生年月日が、今の生年月日と違います。${NOT_PICKED}基本情報の「変更・訂正の履歴」に、登録した後の生年月日の訂正があれば、登録を終えてから登録し直してください。なければ、登録したのは別の患者だったおそれがあります。`,
    }
  if (e.currentSourceState === 'identity_unconfirmed') {
    const next = canManage ? '登録を終えてから、患者を確かめて登録し直してください。' : '医師か看護師に、登録し直すよう頼んでください。'
    return { mark: true, notConfirmed: false, text: `${e.currentSourceStateText ?? '連携元での状態が不明'}。${NOT_PICKED}${next}` }
  }
  if (e.currentSourceState !== 'readable') return { mark: true, notConfirmed: false, text: `${e.currentSourceStateText ?? '連携元での状態が不明'}。${NOT_PICKED}` }
  return last === 'malformed' ? { mark: true, notConfirmed: false, text: lastText } : { mark: false, notConfirmed: false, text: null }
}

/** 終えた登録だけがあるとき、いちばん新しい登録の生年月日がいまと違うなら、登録し直しを促す（他院へ移った・死亡では出さない）。 */
export const reenrollHint = (latest: LedgerEntry): boolean =>
  latest.currentSourceState === 'identity_mismatch' && latest.endReason !== 'transferred' && latest.endReason !== 'deceased'

const endReasonLabels: Readonly<Record<string, string>> = { transferred: '他院へ移った', deceased: '死亡', other: 'その他' }
export const endReasonLabel = (code: string | null): string =>
  code === null ? '不明' : Object.hasOwn(endReasonLabels, code) ? (endReasonLabels[code] as string) : `不明な理由（${code}）`

export const rolesOf = (roles: readonly string[]) => (roles.length === 0 ? '職種なし' : roles.map(roleLabel).join('・'))
export const primaryText = (p: PrimaryStaff | null): string => (p === null ? '決めていない' : p.valid ? `${staffText(p)}（${rolesOf(p.roles)}）` : staffText(p))
export const historyStaff = (s: CareStaff | null): string => (s === null ? '決めていない' : staffText(s))

/** 主担当の候補の文。本人には「自分」を添え、同じ氏名の職員は職員番号の末尾で見分ける（K3 と同じ手がかり）。 */
export function candidateText(c: StaffCandidate, all: readonly StaffCandidate[]): string {
  const same = all.filter((x) => x.displayName === c.displayName).length > 1
  return `${c.isCurrentUser ? `自分（${c.displayName}）` : c.displayName}（${rolesOf(c.roles)}）${same ? `・職員番号の末尾 ${c.staffId.slice(-4)}` : ''}`
}

// ---- 似た患者（11.4 の3。HZ-215） ----

export type SimilarView = 'none' | 'some' | 'unknown'

/** 3つとも0のときだけ「いない」。1つでも数えられなければ「分からない」が先（人数の行はどちらでも出す）。 */
export function similarView(s: SimilarCounts | null): SimilarView {
  const all = s === null ? [null] : [s.sameKana, s.sameBirthDate, s.sameKanaAndBirthDate]
  return all.includes(null) ? 'unknown' : all.every((n) => n === 0) ? 'none' : 'some'
}

export const countText = (n: number | null) => (n === null ? '確かめられませんでした' : `${n}人`)

// ---- 患者の照らし ----

export type Item = 'name' | 'kana' | 'birthDate' | 'gender'
type Shown = Readonly<Record<Item, string | null>>

/** 氏名・カナは、空白の入れ方の違いだけなら「変わった」としない（連携元と本体で空白の種類が違うことがあるため）。 */
const plain = (v: string | null) => (v === null ? null : v.normalize('NFKC').replace(/\s/g, ''))

export const shownOf = (l: SourceLookup): Shown => ({ name: l.patient?.name ?? null, kana: l.patient?.kana ?? null, birthDate: l.patient?.birthDate ?? null, gender: l.patient?.gender ?? null })
export const screenOf = (d: PatientDetail): Shown => ({ name: d.name, kana: d.nameKana, birthDate: d.birthDate, gender: d.sex })
export const changedItems = (now: Shown, before: Shown): Item[] => (['name', 'kana', 'birthDate', 'gender'] as const).filter((k) => plain(now[k]) !== plain(before[k]))

/** 患者の枠に出す値。 */
export type ShownPatient = {
  readonly name: string | null
  readonly kana: string | null
  readonly birthDate: string | null
  readonly age: number | null
  readonly gender: string | null
  readonly patientNumber: string
}
/** 開いている患者の値（終える窓・主担当の窓）。 */
export const identityOf = (d: PatientDetail): ShownPatient => ({ name: d.name, kana: d.nameKana, birthDate: d.birthDate, age: d.age, gender: d.sex, patientNumber: d.patientNumber })

/** 患者番号は0埋めを除いて比べる（6.3）。 */
export const bareNumber = (n: string) => n.replace(/^0+(?=\d)/, '')
export const samePatient = (key: PatientKey, expected: PatientKey) => key.system === expected.system && bareNumber(key.value) === bareNumber(expected.value)

/** 読めたが登録できない患者（11.5）。登録できるなら null。 */
export function cannotEnroll(l: SourceLookup): string | null {
  if (l.patient === null) return `この患者を確かめられないので、登録できません（${l.stateText ?? '連携元での状態が不明'}）。`
  if (l.alreadyEnrolled) return 'この患者は、すでに台帳に登録されています。登録するものはありません。'
  if (l.deceased) return '死亡の記録がある患者なので、登録できません。'
  if (!l.active) return '使われていない患者の記録なので、登録できません。'
  if (l.patient.birthDate === null) return '生年月日の記録がない患者なので、登録できません。'
  if (l.lookupId === null) return `この患者を確かめられないので、登録できません（${l.stateText ?? '連携元での状態が不明'}）。`
  return null
}

// ---- 登録の失敗（11.5） ----

export const UNKNOWN_RESULT = '登録できたか分かりません。'

export type EnrollFailure =
  /** 窓を閉じて、札に知らせを出す。reread は基本情報も読み直すか。 */
  | { readonly kind: 'close'; readonly notice: 'warning' | 'error'; readonly text: string }
  /** ［もう一度確かめる］を出す。 */
  | { readonly kind: 'recheck'; readonly text: string; readonly patientChanged: boolean }
  /** 同じ確かめのまま、もう一度押せる。 */
  | { readonly kind: 'retry'; readonly text: string }
  /** 主担当の欄の誤り。 */
  | { readonly kind: 'assignee'; readonly text: string }
  /** ［やめる］しかできない。 */
  | { readonly kind: 'stop'; readonly text: string }
  /** 登録できたか分からない。同じ本文で送り直せる。 */
  | { readonly kind: 'unknown'; readonly answered: boolean }

const ALREADY: EnrollFailure = { kind: 'close', notice: 'warning', text: 'この患者は、先に台帳に登録されていました。今回は登録していません。' }

/** 最初の送信の答え。「登録していません」と書くのは、保存していないと分かる符号だけ。知らない符号は「分からない」に入れる。 */
export function firstFailure(p: Problem): EnrollFailure {
  switch (`${p.status} ${p.type}`) {
    case '409 patient-confirmation-mismatch':
      return { kind: 'recheck', text: '登録していません。確かめた後に、この患者の情報が変わりました。', patientChanged: true }
    case '409 confirmation-expired':
      return { kind: 'recheck', text: '登録していません。確かめてから時間がたっています。', patientChanged: false }
    case '409 confirmation-required':
    case '409 confirmation-already-used':
      return { kind: 'recheck', text: '登録していません。患者をもう一度確かめてください。', patientChanged: false }
    case '422 similar-not-acknowledged':
      return { kind: 'recheck', text: '登録していません。似た患者を確かめ直してください。', patientChanged: false }
    case '409 already-enrolled':
      return ALREADY
    case '409 patient-mismatch':
      return { kind: 'close', notice: 'error', text: '画面の患者と確かめた患者が一致しないため、登録していません。' }
    case '409 care-source-not-configured':
      return { kind: 'stop', text: '登録していません。継続管理の連携元が設定されていません。管理者に確かめてください。' }
    case '422 invalid-assignee':
      return { kind: 'assignee', text: 'この職員は、いまは作業を扱えません。別の職員を選んでください。' }
    case '503 care-source-unavailable':
      return { kind: 'retry', text: '登録していません。連携元を読めませんでした。時間をおいて、もう一度押してください。' }
  }
  return p.status === 400 ? { kind: 'stop', text: '登録していません。［やめる］を押して、最初からやり直してください。' } : { kind: 'unknown', answered: true }
}

/** 結果が分からない後の拒みの文（400・403・409・422）。先の要求がまだ動いていることがあるので「登録していません」と書かない。 */
export const RESEND_REFUSED = '登録できたか分かりません。［やめる］を押して、登録があるかを「継続管理」で確かめてください。'

const resendRefusals = new Set([
  '409 patient-confirmation-mismatch',
  '409 confirmation-expired',
  '409 confirmation-required',
  '409 confirmation-already-used',
  '409 patient-mismatch',
  '409 care-source-not-configured',
  '422 similar-not-acknowledged',
  '422 invalid-assignee',
])

/** 送り直しの答え（11.5 の「送り直しの答えの読み方」）。 */
export function resendFailure(p: Problem): EnrollFailure {
  const code = `${p.status} ${p.type}`
  if (code === '409 already-enrolled') return ALREADY
  return p.status === 400 || resendRefusals.has(code) ? { kind: 'stop', text: RESEND_REFUSED } : { kind: 'unknown', answered: true }
}
