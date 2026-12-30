// 文書の一覧と窓口（DO）の窓に共通の部品：対象の行・窓の先頭の知らせ・紙の中身（docs/specs/documents.md 20.8〜20.10・30節）。
import { useEffect, useRef, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { RecordPaper } from '../records/RecordPaper'
import { DialogContext, formatDateTime, Notice } from '../ui'
import type { VersionRow } from './api'
import type { CounterDocument, DocumentPaperPage } from './counterApi'
import { splitStop } from './counterText'
import styles from './documents.module.css'
import type { Printing } from './printOnce'
import { visitText } from './text'

/** 渡す紙の中身（サーバーが割った行のまま）。画面では、紙の余白と高さだけを外す。 */
export const PaperView = ({ pages }: { pages: readonly DocumentPaperPage[] }) => (
  <div className={styles.paper}>
    <RecordPaper pages={pages.map((p) => ({ ...p, referenceText: '', issuedText: '' }))} />
  </div>
)

/** 知らせの文。「渡さないで」と言う所だけを太字にする（20.9）。 */
export const StopText = ({ text }: { text: string }) => splitStop(text).map((t, i) => (i % 2 === 1 ? <b key={i}>{t}</b> : t))

export const Target = ({ doc, version }: { doc: Pick<CounterDocument, 'title' | 'encounter'>; version: VersionRow }) => (
  <DialogContext>
    <span>
      {visitText(doc.encounter)}
      {doc.encounter.departmentName === null ? '' : `　${doc.encounter.departmentName}`}
    </span>
    <span>
      {doc.title}　第{version.versionNumber}版
    </span>
    <span>
      確定 {version.finalizedByName ?? '（氏名を読めません）'}　{formatDateTime(version.finalizedAt)}
    </span>
  </DialogContext>
)

/** 窓の先頭の知らせ。出たとき・替わったときにフォーカスを移す（押したボタンから見える位置。UI-4-7・UI-5-10）。 */
export function Alert({ text, kind = 'warning', children }: { text: string | null; kind?: 'warning' | 'error'; children?: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (text !== null) ref.current?.focus()
  }, [text])
  return text === null ? null : (
    <div ref={ref} tabIndex={-1} className={styles.notice}>
      <Notice kind={kind}>
        <StopText text={text} />
        {children}
      </Notice>
    </div>
  )
}

/** 印刷用の紙。処方箋・記録の写しの印刷用の要素は、窓が1つしか開かないので空になっている（index.html。20.8）。 */
export function PrintSheet({ w }: { w: Printing }) {
  const root = document.getElementById('document-print')
  if (w.phase !== 'printing' || w.issued === null || root === null) return null
  return createPortal(<RecordPaper pages={w.issued.pages.map((p) => ({ ...p, referenceText: p.referenceText ?? '', issuedText: p.issuedText ?? '' }))} />, root)
}
