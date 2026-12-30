// 文書の一覧と窓口（DO）の文（docs/specs/documents.md 20.6・20.8〜20.10・20.13）。渡せない理由は、職種ごとにここだけで決める。
import { formatDate, formatDateOf, formatDateWithWeekday, formatTime } from '../ui'
import type { DocumentHead, DocumentNotice, DocumentRow, FinalizedVersion, VersionRow, VersionSource, Visit } from './api'
import type { CounterDocument } from './counterApi'
import { resultName, sourceMarks, type SourceMark } from './text'

export const DO_NOT_HAND = '紙が手元にあれば、渡さないでください。'
export const STOP_PAPER = 'この紙は渡さないでください。'
export const NOT_RECORDED = 'まだ記録していません。'
export const CLOSABLE = '閉じても、記録は進んでいることがあります。閉じた後は、文書の一覧で確かめてください。'
export const PRINT_UNKNOWN = '印刷の記録ができたか分かりません。紙は出ていません。'
export const HANDOVER_UNKNOWN = '記録できたか分かりません。確かめるまで紙を渡さないでください。'
export const HANDOVER_UNCONFIRMED = '記録できたか確かめられませんでした。確かめるまで紙を渡さないでください。'
export const HANDOVER_UNREAD = '渡してよいか確かめられません。確かめられるまで、この紙は渡さないでください。'
export const NAME_CHANGED = '窓を開いた後に、患者の氏名が変わりました。もう一度確かめてください。'
export const VISIT_CHANGED = '本日の受付が変わりました。渡す受付を選んでください。'
export const METHOD_GONE = '選んだ渡し方は、今は使えません。渡し方を選び直してください。'
export const WINDOW_UNREAD = '文書と患者の今の内容を読み込めませんでした。窓は開いていません。もう一度押してください。'
export const VISITS_UNREAD = '本日の受付を読み込めませんでした。窓は開いていません。もう一度押してください。'
export const VISITS_UNREAD_AFTER = '本日の受付を読み込めませんでした。交付を記録するまで、この紙は渡さないでください。'
export const DOCUMENT_UNREAD = '選んだ文書を読み込めませんでした。'
// 写しの窓（30節）
export const COPY_UNREAD = 'この版を読み込めませんでした。'
export const COPY_WINDOW_UNREAD = `${COPY_UNREAD}窓は開いていません。もう一度押してください。`
export const COPY_CHANGED = '刷る内容が変わりました。もう一度確かめてください。'
export const MARKS_CHANGED = '刷る間に、紙に出る印が変わったため、紙は出していません。印刷の記録は残っています。'
export const MARKS_CHANGED_SOMEHOW = '紙に出る印が変わりました。下の内容で確かめてください。'
export const CHECK_AND_PRINT = 'もう一度確かめて、写しが要るなら印刷してください。'
export const EARLIER_COPY = '前に送った印刷の記録が残っていることがあります。'
export const COPY_SOURCE_UNREAD = '差し込んだ値の元を読めないため、写しを印刷できません。'
export const COPY_MISMATCH = '開いている患者と、この文書の患者か受付が合いません。紙は出ていません。'
export const COPY_ABOUT = '「写し」と刷った紙を印刷します。患者に渡す文書としては使えません。印刷は目的と一緒に記録に残ります。写しは、患者に渡す文書の交付には数えません。'
export const COPY_PRINTED = '紙が出たか、「写し」の印と氏名・生年月日を確かめてください。紙を出さなかったときも、印刷の記録は残ります。写しは、患者に渡す文書の交付には数えません。'
export const NOTICES_CHANGED = '確かめている間に知らせが変わりました。もう一度確かめてください。'

/** 「渡さないで」と言う文だけを太字にするために、文を分ける（奇数番目が「渡さないで」。20.9）。 */
export const splitStop = (text: string): string[] => text.split(/((?:この)?紙(?:が手元にあれば、|は|を)渡さないでください。)/)

export const isCancelled = (d: DocumentHead): boolean => d.status === 'cancelled'
/** 未交付：取消していない文書の、まだ渡していない今の版（20.6）。 */
export const isUndelivered = (d: DocumentRow): boolean => !isCancelled(d) && d.versions[0]?.handoverState === 'not-handed'

/** 受付の小見出し。 */
export const visitName = (v: Visit): string => `${formatTime(v.acceptedAt)}${v.departmentName === null ? '' : `　${v.departmentName}`}`
export const visitDay = (d: DocumentHead): string => (d.encounter.isToday ? `本日 ${formatTime(d.encounter.acceptedAt)} 受付` : `${formatDateWithWeekday(d.encounter.acceptedAt)} ${formatTime(d.encounter.acceptedAt)} の受付`)

/** 版の最後の交付。 */
export const lastHandover = (v: Pick<VersionRow, 'handovers'>) => v.handovers.reduce<VersionRow['handovers'][number] | null>((a, b) => (a === null || Date.parse(b.handedAt) >= Date.parse(a.handedAt) ? b : a), null)
/** 文書の、最後に刷った版（番号は文書ごとの通し）。 */
export function lastPrinted(versions: readonly VersionRow[]) {
  let found: { readonly version: VersionRow; readonly print: VersionRow['handoutPrints'][number] } | null = null
  for (const version of versions) for (const print of version.handoutPrints) if (found === null || print.printNumber > found.print.printNumber) found = { version, print }
  return found
}
/** 渡した版ごとの事実（取消の窓）。最も新しい交付の日を書く。 */
export const handedOn = (versions: readonly VersionRow[]): string | null => {
  const all = versions.flatMap((v) => v.handovers).map((h) => h.handedAt)
  return all.length === 0 ? null : formatDateOf(all.reduce((a, b) => (Date.parse(b) > Date.parse(a) ? b : a)))
}

/** 一覧の行の印（値は入らない。印の文字だけ）。元の種類は一覧の応答に入らないので、病名・処方の「新しい版に変わった」も、ここでは訂正の印で出す（右の面では分けて出す）。 */
export function rowMarks(v: VersionRow): SourceMark['mark'][] {
  const marks = new Set<SourceMark['mark']>()
  const of = (s: VersionSource) => {
    if (s.state === 'unlinked') marks.add('別の患者の値だった')
    if (s.state === 'superseded') marks.add('出所が訂正された')
    if (s.state === 'withdrawn') marks.add('出所が取消された')
    if (s.state === 'unknown') marks.add('確かめられない')
    if (s.blockedCorrection) marks.add('取り込めていない訂正あり')
    if (s.linkReviewMissing) marks.add('結び付け直した後、未確認')
  }
  v.sources.forEach(of)
  for (const n of v.notices) {
    if (n.kind === 'copied_superseded') marks.add('写した元が訂正された')
    if (n.kind === 'copied_cancelled') marks.add('写した元が取消された')
    if (n.kind === 'lab_blocked_correction') marks.add('取り込めていない訂正あり')
  }
  return [...marks]
}

export type BlockReason = { readonly text: string; readonly marks: readonly SourceMark[]; readonly results: readonly { readonly name: string; readonly reportId: string | null }[] }

const sourcesOf = (content: FinalizedVersion) => content.fields.flatMap((f) => (f.source === null ? f.sources : [f.source, ...f.sources]).map((s) => ({ f, s })))

/**
 * 渡せない理由（20.10）。医師でない職員には、することと頼む相手だけを出し、欄の名前・値・何が起きたかは出さない（8.1）。
 * 医師には、どの欄で何が起きたかを足す。知らない符号も「渡せる」とは読ませない。
 */
export function blockReason(code: string, d: CounterDocument, physician: boolean): BlockReason {
  const doctor = (name: string | null) => (name === null ? '医師' : `医師（${name}）`)
  const by = doctor(d.current?.finalizedByName ?? null)
  const none = { marks: [], results: [] }
  const reason = (text: string) => `渡せない理由：${text}`
  if (code === 'document-source-changed') {
    if (!physician || d.content === null) return { text: reason(`差し込んだ値の元が変わりました。${by}に、訂正か取消を頼んでください。`), ...none }
    const marks = sourcesOf(d.content).filter(({ s }) => s.state !== 'current').flatMap(({ f, s }) => sourceMarks(f.label, s))
    return { text: reason('差し込んだ値の元が変わりました。訂正するか、取消にしてください。'), marks, results: [] }
  }
  if (code === 'lab-result-unreviewed') {
    const waiting = d.content === null ? [] : sourcesOf(d.content).filter(({ s }) => s.linkReviewMissing)
    if (!physician || waiting.length === 0) return { text: reason('差し込んだ検査結果を、医師がまだ確認していません。医師に、検査結果の確認を頼んでください。確認が済んだら［読み直す］を押してください。'), ...none }
    const names = waiting.map(({ f, s }) => ({ name: resultName(f.kind === 'value' ? f.label : (s.itemName ?? f.label), s), reportId: s.reportId }))
    return { text: reason(`${names.map((n) => n.name).join('、')}の検査結果を、結び付け直した後、医師がまだ確認していません。`), marks: [], results: names }
  }
  if (code === 'correction-in-progress') {
    if (physician && d.draft?.isMine === true) return { text: reason('訂正中です。訂正を確定するか、下書きを破棄してください。'), ...none }
    return { text: reason(`医師が訂正中です。訂正を確定するか破棄するよう、${doctor(d.draft?.authorName ?? null)}に頼んでください。`), ...none }
  }
  if (code === 'document-notices-unacknowledged')
    return { text: reason(physician ? 'まだ確かめていない知らせがあります。右の面の知らせを1件ずつ確かめてください。' : '医師がまだ確かめていない知らせがあります。［文書］の画面で確かめるよう、医師に頼んでください。'), ...none }
  if (code === 'patient-birth-date-changed')
    return { text: reason(`確定した後に、患者の生年月日の登録が直されました。紙の生年月日と年齢が今の登録と違います。${physician ? '訂正して、新しい版にしてください。' : `${by}に、訂正を頼んでください。`}`), ...none }
  if (code === 'document-source-unreadable') return { text: '差し込んだ値の元を読めませんでした。渡してよいか分からないので、印刷できません。少し待って［読み直す］を押してください。', ...none }
  if (code === 'document-cancelled') return { text: 'この文書は取消されています。', ...none }
  if (code === 'version-not-latest') return { text: `新しい版${d.current === null ? '' : `（第${d.current.versionNumber}版）`}があります。`, ...none }
  return { text: reason('渡してよいか確かめられません。医師に確かめてください。'), ...none }
}

/** 渡せないことを断る 409 の符号（どれも［閉じる］だけにする。20.9）。 */
export const blockCodes: readonly string[] = [
  'document-source-changed', 'lab-result-unreviewed', 'correction-in-progress', 'document-notices-unacknowledged', 'patient-birth-date-changed', 'document-cancelled', 'version-not-latest',
]

/** 知らせの確かめ（DO）の文。確定の窓とは、確かめることが違う（渡してよいか）。 */
export function handoutNoticeText(n: DocumentNotice): { readonly fact: string; readonly confirm: string } {
  const from = `写した元の療養計画書${n.document === null ? '' : `（${formatDate(n.document.date)}）`}`
  if (n.kind === 'copied_superseded') return { fact: `${from}が、${n.document === null ? '新しい版' : `第${n.document.currentNumber}版`}に訂正されました。`, confirm: 'この版の文のまま渡してよいと確かめた' }
  if (n.kind === 'copied_cancelled') return { fact: `${from}が取消されました。別の患者の内容が含まれていないか、写した文を読み直してください。`, confirm: 'この版の文のまま渡してよいと確かめた' }
  if (n.kind === 'lab_blocked_correction') return { fact: 'この検査結果に、取り込めていない訂正があります。', confirm: '差し込んだ値のまま渡してよいと確かめた' }
  return { fact: `知らない種類の知らせがあります（${n.kind}）。`, confirm: 'この版のまま渡してよいと確かめた' }
}
