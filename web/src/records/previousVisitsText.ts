// 前回の記録・処方の文（#1364。docs/specs/record-history.md 6.2・6.6）。どの受診について、何がないと言うかをここだけで決める。
// 日付は、いつも受付の診療日で出す（確定の日時は「確定：」の後にだけ出す）。「前回」がどれかはサーバーの指定（previous）で決め、ここで探さない。
import { staffName } from '../patients/api'
import { formatDate, formatDateWithWeekday, formatTime } from '../ui'
import type { InProgress, PastVisit, PickedDay, PreviousVisits } from './api'

/** 記録か処方か。文はどちらも同じ形で、言葉だけを替える。 */
export type PastKind = 'records' | 'prescriptions'
export const pastWord: Record<PastKind, string> = { records: '記録', prescriptions: '処方' }

/** 1つの文。warning：取消か下書きがある（注意の形）。そうでなければ、ふつうの文（よくある受診に注意を出すと、読み飛ばされるため）。 */
export type PastSentence = { readonly text: string; readonly warning: boolean }

export const laterVisitsText = (serviceDateIsToday: boolean): string =>
  serviceDateIsToday
    ? '本日、この受付より後の受付があります（ここには出していません）。処方や記録が済んでいることがあります。左の列の［過去の記録］で見てください。'
    : 'この受付より後にも受診があります（ここには出していません）。左の列の［過去の記録］で見てください。'

export const loadingText = '前回の記録と処方を読み込んでいます…'
export const omittedText = '処方は、あなたの職種ではここに出ません（処方がないという意味ではありません）。'
export const noVisitText = 'この患者ID では、この受付より前の受診は ZERO にありません。'
/** 同じ日の先の受付だけがあるとき（「この受付より前の受診はない」と書くと、すぐ上の先の受付と食い違う）。 */
export const noVisitBeforeDayText = 'この患者ID では、この受付の日より前の受診は ZERO にありません。'
export const noMoreText = 'この患者ID では、これより前の受診は ZERO にありません。'
export const moreFailedText = 'これより前の受診を読み込めませんでした。まだ続きがあります。もう一度［これより前の受診を出す］を押してください。'
export const reasonText = 'この患者を開く理由を選ぶと、前回の記録と処方を読めます。'
export const versionsReasonText = 'この患者を開く理由を選ぶと、古い版を読めます。'
export const staleText = (readAt: string): string => `読み直せませんでした。下は ${formatTime(readAt)} 時点の内容で、その後の訂正・取消は出ていません。`
export const blockedText = {
  failed: '前回の記録と処方を読み込めませんでした。前回がないという意味ではありません。書いている記録はそのままです。［読み直す］を押してください。',
  denied: 'この操作の権限がありません。必要なら管理者に頼んでください。',
  mismatch: '開いている患者と違う記録が返ったため、表示しません。患者を開き直してください。',
} as const

/** 出している版と、版の読みの応答が違うとき（取消された・訂正された）。一覧も中身も出さない（6.5）。 */
export const versionChangedText = (kind: PastKind): string => `この${pastWord[kind]}は、読んだ後に取消か訂正がされています。［読み直す］を押してください。`

export const inProgressText = (c: InProgress): string => `訂正する前の内容です。（${staffName(c.author)}が第${c.versionNumber}版を下書き中）`

const countOf = (v: PastVisit, kind: PastKind): number => (kind === 'records' ? v.records.length : (v.prescriptions?.length ?? 0))

/** 出していないもの：「取消した処方 1件」「架空 次郎の処方の下書き・未確定」。中身は返らないので、件数と書き手だけ。 */
export function leftovers(v: PastVisit, kind: PastKind): string[] {
  const word = pastWord[kind]
  const cancelled = kind === 'records' ? v.voidedRecordCount : (v.cancelledPrescriptionCount ?? 0)
  const drafts = (kind === 'records' ? v.recordDrafts : v.prescriptionDrafts) ?? []
  return [...(cancelled > 0 ? [`取消した${word} ${cancelled}件`] : []), ...new Set(drafts.map((d) => `${d.mine ? 'あなた' : staffName(d.author)}の${word}の下書き・未確定`))]
}

const inParens = (parts: readonly string[]): string => (parts.length === 0 ? '' : `（${parts.join('、')}）`)

/** 記録も処方も、確定したものが1件もない受診（処方を読めないときは、記録だけで見る）。 */
export const isEmptyVisit = (v: PastVisit): boolean => countOf(v, 'records') === 0 && countOf(v, 'prescriptions') === 0

/** 「確定した…はありません」の「…」。両方ないときは「医師の」と書く（栄養指導だけの受診で「何もなかった」と読ませない）。処方を読めないなら、処方のことは言わない。 */
const nothingWord = (v: PastVisit): string => (v.prescriptions === null ? '医師の記録' : '医師の記録・処方')
const allLeftovers = (v: PastVisit): string[] => [...leftovers(v, 'records'), ...leftovers(v, 'prescriptions')]

/** 記録も処方もない受診の1行（「前回まで」の行）。 */
export const emptyVisitText = (v: PastVisit): string => `確定した${nothingWord(v)}はありません${inParens(allLeftovers(v))}`

/** 受診の1件についての文（「前回まで」の開いた受診・「本日 先の受付」）。subject は「この受診」「本日 先の受付（09:10 内科）」。 */
export function visitSentence(v: PastVisit, kind: PastKind, subject: string): PastSentence | null {
  const rest = leftovers(v, kind)
  if (countOf(v, kind) === 0) return { text: `${subject}に、確定した${pastWord[kind]}はありません${inParens(rest)}。`, warning: rest.length > 0 }
  return rest.length === 0 ? null : { text: `${subject}には、ここに出した${pastWord[kind]}のほかに、${rest.join('、')}があります。`, warning: true }
}
export function emptyVisitSentence(v: PastVisit, subject: string): PastSentence {
  return { text: `${subject}に、${emptyVisitText(v)}。`, warning: allLeftovers(v).length > 0 }
}

// ---- 見出し ----

const receptionOf = (v: PastVisit): string => `${v.departmentName}（${formatTime(v.acceptedAt)} 受付）`
export const earlySubject = (v: PastVisit, isToday: boolean): string => `${isToday ? '本日 先の受付' : '同じ日の先の受付'}（${formatTime(v.acceptedAt)} ${v.departmentName}）`

/** 同じ日に受付が2つ以上あれば、時刻と診療科を添えて見分ける。 */
const dayLabel = (v: PastVisit, all: readonly PastVisit[]): string =>
  all.filter((x) => x.serviceDate === v.serviceDate).length > 1 ? `${formatDate(v.serviceDate)} ${formatTime(v.acceptedAt)} ${v.departmentName}` : formatDate(v.serviceDate)
const lastOr = (v: PastVisit, last: string | null): string => (v.serviceDate === last ? '前回' : '前回より前')
export const countLabel = (index: number, count: number): string => (count > 1 ? `（${count}件のうち ${index + 1}件目）` : '')

/** 「前回まで」の受診の行の見出し。 */
export function visitTitle(v: PastVisit, data: PreviousVisits): string {
  const day = formatDateWithWeekday(`${v.serviceDate}T12:00:00+09:00`)
  if (v.serviceDate === data.serviceDate) return `${data.serviceDateIsToday ? '本日 先の受付' : '同じ日の先の受付'}（${day}）　${v.departmentName}`
  return v.serviceDate === data.previous?.visit.serviceDate ? `前回（${day}）　${v.departmentName}` : `${day}　${v.departmentName}`
}
/** ボタンだけで対象が分かる名前（「2026/10/17 糖尿病内科の受診」。前に「開く」「閉じる」を付ける）。 */
export const visitButtonName = (v: PastVisit, all: readonly PastVisit[]): string =>
  `${formatDate(v.serviceDate)} ${sharesDay(v, all) ? `${formatTime(v.acceptedAt)} ` : ''}${v.departmentName}の受診`
export const sharesDay = (v: PastVisit, all: readonly PastVisit[]): boolean => all.filter((x) => x.serviceDate === v.serviceDate).length > 1

// ---- 「前回から」の組 ----

export type PastPart<T> = { readonly visit: PastVisit; readonly heading: string; readonly row: T }
export type PastSection = {
  readonly kind: PastKind
  /** 確定したものが1件もないときの見出し（「処方」だけ）。 */
  readonly emptyHeading: string
  readonly sentences: readonly PastSentence[]
  /** 中身を出す受診。 */
  readonly visits: readonly { readonly visit: PastVisit; readonly heading: string }[]
}
export type PreviousGroup = {
  /** 前回の受診に、記録も処方も1件も確定していないときの、1つにまとめた文（見出しの前に出す）。 */
  readonly both: readonly PastSentence[]
  readonly sections: readonly PastSection[]
}

/** 前回の受診の日・そこからの並びから、「前回から」の組に出すものを決める（6.2 の表の a〜d）。前の受診がなければ null。 */
export function previousGroup(data: PreviousVisits): PreviousGroup | null {
  const previous = data.previous
  if (previous === null || previous.visit.serviceDate === null) return null
  const all = [...data.visits, ...data.referencedVisits]
  const pick = (ids: readonly string[]): PastVisit[] => all.filter((v) => ids.includes(v.encounterId))
  const lastDay = previous.visit.serviceDate
  const last = pick(previous.visit.encounterIds)
  const kinds: { kind: PastKind; day: PickedDay }[] = [...(previous.prescriptions === null ? [] : [{ kind: 'prescriptions' as const, day: previous.prescriptions }]), { kind: 'records', day: previous.records }]

  const names = last.map((v) => (last.filter((x) => x.departmentName === v.departmentName).length > 1 ? receptionOf(v) : v.departmentName))
  const subject = `前回の受診（${formatDate(lastDay)} ${names.join('・')}）`
  const inside = (of: (v: PastVisit) => string[]): string[] => (last.length === 1 ? of(last[0]) : last.flatMap((v, i) => (of(v).length === 0 ? [] : [`${names[i]}：${of(v).join('・')}`])))
  const nothing = (word: string, rest: readonly string[], beyond: boolean): PastSentence => ({
    text: `${subject}に、確定した${word}はありません${inParens(rest)}。${beyond ? 'それより前の受診にもありません。' : ''}`,
    warning: rest.length > 0,
  })

  const empty = last.length > 0 && last.every(isEmptyVisit)
  const nowhere = kinds.every(({ day }) => day.serviceDate === null)
  const both = empty ? [nothing(nothingWord(last[0]), inside(allLeftovers), nowhere)] : []

  const sections = kinds.map(({ kind, day }): PastSection => {
    const word = pastWord[kind]
    const picked = pick(day.encounterIds)
    const sentences: PastSentence[] = []
    if (day.serviceDate !== lastDay) {
      if (!empty) sentences.push(nothing(word, inside((v) => leftovers(v, kind)), day.serviceDate === null))
      else if (day.serviceDate === null && !nowhere) sentences.push({ text: `前回の受診にも、それより前の受診にも、${word}の確定はありません。`, warning: false })
      if (day.skippedEncounterCount > 0) sentences.push({ text: `この間の受診にも、取消した${word}か${word}の下書きがあります（受付 ${day.skippedEncounterCount}件）。［前回まで］で見てください。`, warning: true })
    } else {
      for (const v of last) {
        const rest = leftovers(v, kind)
        if (rest.length === 0) continue
        sentences.push(visitSentence(v, kind, `前回の受診のうち、${receptionOf(v)}`)!)
      }
    }
    // 「前回より前」の受付にも、出したもののほかに取消・下書きがあれば知らせる（c だけが当たる）
    if (day.serviceDate !== null && day.serviceDate !== lastDay) {
      for (const v of picked) if (leftovers(v, kind).length > 0) sentences.push(visitSentence(v, kind, `${formatDate(v.serviceDate)} ${receptionOf(v)}`)!)
    }
    return {
      kind,
      emptyHeading: word,
      sentences,
      visits: picked.map((visit) => ({ visit, heading: `${word}　${lastOr(visit, lastDay)}（${dayLabel(visit, all)}）` })),
    }
  })
  return { both, sections: empty && nowhere ? sections.filter((s) => s.sentences.length > 0) : sections }
}
