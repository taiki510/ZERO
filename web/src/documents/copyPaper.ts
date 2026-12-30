// 写しの窓が見せた紙と、印刷の応答で届いた紙の照らし（docs/specs/documents.md 20.8・20.10・20.13 の4・30節）。
// 刷ってよいかは comparePaper だけで決める。markChanges は、断った後に「何が変わったか」を医師へ言うための文で、判断には使わない。
import type { DocumentContent } from './api'
import { referenceOf, type DocumentPaper, type DocumentPaperPage, type IssuedCopy } from './counterApi'
import { isListKind } from './text'

const json = (value: unknown): string => JSON.stringify(value)
/** 全ページに同じものが載る頭（版の状態と登録の変化は、後の順で見る）。 */
const headOf = (p: DocumentPaperPage): string => json([p.title, p.versionText, p.patientNameLines, p.birthDateText, p.correctionText])
/** 印でない段の文。印が増えるとページの割れ目が動くので、ページをまたいで順につなぐ。 */
const wordsOf = (paper: DocumentPaper): string => json(paper.pages.flatMap((p) => p.lines).filter((l) => !l.isState && l.text !== '').map((l) => l.text))
/** 版の状態・文書の番号・出力日時を除いた、紙の全体。 */
const wholeOf = (paper: DocumentPaper): string =>
  json([paper.layoutVersion, paper.pages.map((p) => [headOf(p), p.registrationChangeText, p.lines.map((l) => [l.label, l.text, l.isState]), p.pageText])])

/**
 * other：この窓の患者・文書・版の紙ではない。marks：紙に出る印（か、説明のつかない所）が、窓で見せたものと違う。どちらも刷らない。
 * same：版の状態のほかは、全部のページがちょうど同じ。
 */
export function comparePaper(seen: DocumentPaper, issued: IssuedCopy, documentId: string): 'same' | 'marks' | 'other' {
  const head = headOf(seen.pages[0]!)
  const reference = referenceOf(documentId, issued.printNumber)
  if (issued.pages.some((p) => headOf(p) !== head || p.copyText === null || p.referenceText !== reference) || wordsOf(seen) !== wordsOf(issued)) return 'other'
  return wholeOf(seen) === wholeOf(issued) ? 'same' : 'marks'
}

/** 版の状態（紙の写しの枠の文から、「写し」を除いたもの）。 */
export const paperState = (paper: DocumentPaper): string => (paper.pages[0]!.copyText ?? '').replace(/^写し[　 ]*/, '')

type PaperMark = { readonly name: string; readonly text: string }

function marksOf(paper: DocumentPaper, listLabels: ReadonlySet<string>): PaperMark[] {
  const marks: PaperMark[] = []
  const registration = paper.pages[0]!.registrationChangeText
  if (registration !== null) marks.push({ name: '紙の頭', text: registration })
  let label = ''
  let above = ''
  let open = false // 直前の段が印（長い印は次の段へ折り返す）
  for (const line of paper.pages.flatMap((p) => p.lines)) {
    const name = line.label.replace(/（続き）$/, '')
    if (name !== '' && name !== label) {
      label = name
      above = ''
      open = false
    }
    if (!line.isState) {
      if (line.text !== '') above = line.text
      open = false
    } else if (open && !line.text.startsWith('※')) {
      const last = marks.pop()!
      marks.push({ ...last, text: last.text + line.text })
    } else {
      // 値が並ぶ欄では、どの値の印かを、すぐ上の行の文で言う
      marks.push({ name: listLabels.has(label) && above !== '' ? above : label, text: line.text })
      open = true
    }
  }
  return marks
}

/** left にあって right にない印（同じ印が2つあれば、1つずつ当てる）。 */
function without(left: readonly PaperMark[], right: readonly PaperMark[]): PaperMark[] {
  const rest = right.map(json)
  return left.filter((m) => {
    const i = rest.indexOf(json(m))
    if (i < 0) return true
    rest.splice(i, 1)
    return false
  })
}

/** 変わった印の文。3件からは先頭の2件と件数（知らせが伸びて、ボタンが窓の外に出ないように）。言い当てられなければ null。 */
export function markChanges(seen: DocumentPaper, issued: DocumentPaper, content: DocumentContent): string | null {
  const lists = new Set(content.fields.filter((f) => isListKind(f.kind)).map((f) => f.label))
  const [before, after] = [marksOf(seen, lists), marksOf(issued, lists)]
  const texts = [...without(after, before).map((m) => `${m.name}に「${m.text}」が付きました。`), ...without(before, after).map((m) => `${m.name}の「${m.text}」がなくなりました。`)]
  if (texts.length === 0) return null
  return texts.slice(0, 2).join('') + (texts.length > 2 ? `ほか ${texts.length - 2}件。` : '')
}
