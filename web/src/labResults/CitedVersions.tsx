// 結び付けの取消の知らせ・確かめの窓に出す、その結果を載せた文書・記録の版の並び（documents.md 23節。#550 の画面の設計 2節）。
import { Fragment } from 'react'
import { Notice, StateLabel } from '../ui'
import { citedLines, hasPrintedVoided, type CitedLine, type CitedVersions } from './citedVersions'
import styles from './CitedVersions.module.css'

function Line({ line }: { line: CitedLine }) {
  return (
    <li>
      {line.name} {line.version}
      {line.voided && (
        <>
          {' '}
          <StateLabel kind="voided" />
        </>
      )}
      {line.state}
      {line.by}
      {line.facts.map((f, i) => (
        <Fragment key={f.text}>
          {i === 0 ? '　' : '。'}
          {f.strong ? <strong>{f.text}</strong> : f.text}
        </Fragment>
      ))}
    </li>
  )
}

/** withdrawn は、取り消した報告の版の並び（畳む行の名前で、取り消した後の印刷を数えていないことを言う。23節）。 */
export function CitedVersionList({ versions, withdrawn = false }: { versions: CitedVersions; withdrawn?: boolean }) {
  const lines = citedLines(versions)
  const shown = lines.filter((x) => x.group !== 4)
  const folded = lines.filter((x) => x.group === 4)
  const unread = versions.documentVersions === null || versions.recordVersions === null
  if (lines.length === 0 && !unread) return null
  return (
    <div className={styles.box}>
      {lines.length > 0 && (
        <>
          <strong>この結果を載せた文書・記録（{lines.length}件）</strong>
          {shown.length > 0 && (
            <ul className={styles.lines}>
              {shown.map((x) => (
                <Line key={x.key} line={x} />
              ))}
            </ul>
          )}
          {folded.length > 0 && (
            <details>
              <summary>{withdrawn ? `取り消した結び付けでの印刷の記録がない版 ${folded.length}件（取り消した後の印刷は数えていません）` : `印刷の記録がない版 ${folded.length}件`}</summary>
              <ul className={styles.lines}>
                {folded.map((x) => (
                  <Line key={x.key} line={x} />
                ))}
              </ul>
            </details>
          )}
          {hasPrintedVoided(versions) && <span>取消の前に刷った紙には、「取消」と出ていません。</span>}
        </>
      )}
      {unread && <Notice kind="error">この結果を載せた文書・記録を読み込めませんでした。ないとは限りません。</Notice>}
    </div>
  )
}
