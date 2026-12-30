// 文書の中身を読むだけで見せる部品（保存されている内容・確定した内容・確定の窓で共通）と、出所の印の枠（docs/specs/documents.md 20.7・20.10）。
import type { ReactNode } from 'react'
import { formatDate } from '../ui'
import type { DocumentContent, DocumentField } from './api'
import styles from './documents.module.css'
import { contentText, copiedAs, copiedMarks, copiedTag, isListKind, isValueKind, listItemText, originOf, originText, sourceMarks, type SourceMark } from './text'

/** 出所の印。値を読む所のすべてに出す（文字が主。色と枠は補助）。 */
export function SourceMarks({ marks, children }: { marks: readonly SourceMark[]; children?: ReactNode }) {
  if (marks.length === 0) return null
  return (
    <>
      {marks.map((m) => (
        <div key={`${m.mark}:${m.text}`} className={m.strong ? `${styles.warn} ${styles.strong}` : styles.warn}>
          <b>{m.mark}</b>：{m.text}
        </div>
      ))}
      {children}
    </>
  )
}

/** 値の欄の、値に添える日付と出所。 */
function ValueOriginLines({ f }: { f: DocumentField }) {
  const origin = originOf(f)
  if (origin === 'empty') return null
  return (
    <>
      {origin !== 'inserted' && <div>{f.valueDate === null ? '日付なし' : `値の日付 ${formatDate(f.valueDate)}`}</div>}
      <div className={styles.origin}>{originText(origin, f.source)}</div>
      {f.source !== null && <SourceMarks marks={sourceMarks(f.label, f.source)} />}
    </>
  )
}

/** 1つの欄の中身。 */
export function FieldContent({ content, f }: { content: DocumentContent; f: DocumentField }) {
  const as = copiedAs(f.copied)
  return (
    <>
      <div className={styles.contentText}>{contentText(content, f)}</div>
      {isValueKind(f.kind) && <ValueOriginLines f={f} />}
      {isListKind(f.kind) &&
        f.sources.map((s) => (
          <div key={s.sourceId}>
            {listItemText(s)}
            <SourceMarks marks={sourceMarks(f.label, s)} />
          </div>
        ))}
      {as !== null && as !== 'edited' && <span className={styles.tag}>{copiedTag[as]}</span>}
      {f.copied !== null && <SourceMarks marks={copiedMarks(f.copied)} />}
    </>
  )
}

/** 中身の全部を、様式の順に並べる。 */
export function ContentTable({ content }: { content: DocumentContent }) {
  return (
    <table className={styles.content}>
      <tbody>
        {content.fields.map((f) => (
          <tr key={f.fieldKey}>
            <th scope="row">{f.label}</th>
            <td>
              <FieldContent content={content} f={f} />
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}
