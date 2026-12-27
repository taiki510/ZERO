// 記録の版の紙（A4 縦。docs/specs/documents.md 20.11。見本 design/mocks/do-paper.html の（5））。
// サーバーが割った行を、そのまま上から並べるだけにする。行は文字としてだけ描く（HTML として解釈しない）。すべてのページに頭と足を刷る。
import type { PaperPage } from './recordPrintApi'
import styles from './RecordPaper.module.css'

export function RecordPaper({ pages }: { pages: readonly PaperPage[] }) {
  return pages.map((p, i) => <Sheet key={i} page={p} />)
}

function Sheet({ page: p }: { page: PaperPage }) {
  const names = p.patientNameLines
  return (
    <section className={styles.sheet} data-record-sheet="">
      <div className={styles.head}>
        <div className={styles.titleRow}>
          <span />
          <span>{p.title}</span>
          <span className={styles.version}>{p.versionText}</span>
        </div>
        {names.map((line, i) => (
          <p key={i} className={styles.name}>
            {line}
            {i === names.length - 1 && <span className={styles.birth}> 様　生年月日 {p.birthDateText}</span>}
          </p>
        ))}
        {p.copyText !== null && <p className={styles.copy}>{p.copyText}</p>}
        {p.registrationChangeText !== null && <p className={styles.note}>{p.registrationChangeText}</p>}
        {p.correctionText !== null && <p className={styles.note}>{p.correctionText}</p>}
      </div>
      <div className={styles.body}>
        {p.lines.map((l, i) => (
          <div key={i} className={l.label !== '' && i > 0 ? `${styles.line} ${styles.field}` : styles.line}>
            <span className={styles.label}>{l.label}</span>
            <span className={l.isState ? styles.state : undefined}>{l.text}</span>
          </div>
        ))}
      </div>
      <div className={styles.foot}>
        <span>{p.referenceText}</span>
        <span>
          {p.versionText}　{p.issuedText}
        </span>
        <span>{p.pageText}</span>
      </div>
    </section>
  )
}
