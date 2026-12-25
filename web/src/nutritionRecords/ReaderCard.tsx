// 医師が読む栄養指導の記録の札と操作（docs/specs/nutrition-records.md 15.9・15.10）。画面 NV と、診察画面の参照のタブで同じ形にする。
import { useEffect, useRef } from 'react'
import { Button, formatDateTime, Notice, StateLabel } from '../ui'
import type { NutritionVersions } from './api'
import { focusLost } from './focusAfter'
import styles from './nutrition.module.css'
import { ReadStateLabel, RecordFacts, SoapList } from './RecordParts'
import { staffName } from './text'
import { failureTextOf } from './useReads'
import { latestVersion, type RecordReader } from './useRecordReader'

/** 記録の状態の札：依頼した医師には読みの状態、ほかの職員には記録の状態だけ。versionNumber は、前の版を出しているときのその版。 */
function RecordState({ record, readAt, versionNumber }: { record: NutritionVersions; readAt: string | null; versionNumber: number | null }) {
  const latest = latestVersion(record)
  // 前の版を出している間は、今の版の状態（訂正あり（未読）など）を付けない。訂正された後の内容と読ませない（UI-4-2）
  if (versionNumber !== null) return <StateLabel kind="superseded">{`訂正済み（第${versionNumber + 1}版に置き換え）`}</StateLabel>
  if (record.readState !== null) {
    return (
      <>
        <ReadStateLabel state={record.readState} />
        {record.readState === 'read' && readAt !== null && <span className={styles.sub}>（{formatDateTime(readAt).slice(5)}）</span>}
      </>
    )
  }
  if (record.voiding !== null) return <StateLabel kind="voided" />
  if (latest !== undefined && latest.versionNumber >= 2) return <StateLabel kind="corrected">{`訂正あり（第${latest.versionNumber}版）`}</StateLabel>
  return <StateLabel kind="confirmed" />
}

/** 記録の札。取消した記録の中身は、［取消した内容を見る］で開くまで作らない。 */
export function ReaderCard({ reader }: { reader: RecordReader }) {
  const { versions, shown, landing } = reader
  const headingRef = useRef<HTMLHeadingElement>(null)
  const failedRef = useRef<HTMLDivElement>(null)
  // ［第N版を見る］［今の版に戻る］［内容を読み直す］［記録を読み直す］は、押すと消える。札の見出し（なければ失敗の知らせ）へ移す（15.12。UI-7-6）
  useEffect(() => {
    if (landing > 0 && focusLost()) (headingRef.current ?? failedRef.current)?.focus()
  }, [landing])
  if (versions.kind === 'loading') return <p role="status">栄養指導の記録を読み込んでいます…</p>
  if (versions.kind !== 'ok')
    return (
      <div ref={failedRef} tabIndex={-1}>
        <Notice kind="error">
          {failureTextOf(versions, '栄養指導の記録を読み込めませんでした')} {versions.kind !== 'wrong' && <Button onClick={reader.reload}>記録を読み直す</Button>}
        </Notice>
      </div>
    )
  const record = versions.value
  const latest = latestVersion(record)
  const now = versions.at
  const content = shown?.read.kind === 'ok' ? shown.read.value : null
  const voiding = record.voiding
  /** 出している版の番号。中身を待つ間も見出しに出し、フォーカスが移ったときに、どの版に替わったかが読み上げで分かるようにする。 */
  const shownNumber = shown === null ? undefined : record.versions.find((v) => v.versionId === shown.versionId)?.versionNumber
  /** 出している前の版（今の版・取消した記録では undefined）。中身が届く前から、前の版として見せる。 */
  const old = voiding === null && shown !== null && !reader.showsLatest ? record.versions.find((v) => v.versionId === shown.versionId) : undefined
  return (
    <article className={voiding !== null ? `${styles.card} ${styles.voided}` : old !== undefined ? `${styles.card} ${styles.superseded}` : styles.card} aria-label="栄養指導の記録" data-record-id={record.recordId}>
      <div className={styles.cardHead}>
        <h2 ref={headingRef} tabIndex={-1}>
          <RecordState record={record} readAt={reader.readAt} versionNumber={old?.versionNumber ?? null} />
          {shownNumber !== undefined && (
            <span>
              第{shownNumber}版{old !== undefined && '（前の版。今の版ではありません）'}
            </span>
          )}
        </h2>
        {content !== null && <span className={styles.sub}>{formatDateTime(content.finalizedAt)} 確定</span>}
        {voiding === null && !reader.showsLatest && latest !== undefined && shown !== null && <Button onClick={() => reader.show(latest.versionId)}>今の版に戻る</Button>}
      </div>
      {voiding !== null && (
        <>
          {record.readState === 'voided_unacknowledged' && <Notice kind="warning">前に読んだ記録が取消されました。前に読んだ内容で判断していないか確かめてください。</Notice>}
          <p className={styles.line}>
            <span>
              <span className={styles.key}>取消</span>
              {staffName(voiding.voidedBy)}　{formatDateTime(voiding.voidedAt)}
            </span>
            <span>
              <span className={styles.key}>理由</span>
              {voiding.reason}
            </span>
          </p>
          <div>
            <Button aria-expanded={shown !== null} onClick={() => (shown !== null ? reader.hide() : latest !== undefined && reader.show(latest.versionId))}>
              {shown !== null ? '取消した内容を閉じる' : '取消した内容を見る'}
            </Button>
          </div>
        </>
      )}
      {shown !== null && shown.read.kind === 'loading' && <p role="status">記録の内容を読み込んでいます…</p>}
      {shown !== null && shown.read.kind !== 'loading' && shown.read.kind !== 'ok' && (
        <Notice kind="error">
          {failureTextOf(shown.read, '記録の内容を読み込めませんでした')} {shown.read.kind !== 'wrong' && <Button onClick={() => reader.show(shown.versionId)}>内容を読み直す</Button>}
        </Notice>
      )}
      {content !== null && (
        <>
          {content.correctionReason !== null && <p>訂正の理由：{content.correctionReason}</p>}
          <RecordFacts record={{ ...content, author: record.author }} request={record.nutritionRequest} now={now} />
          <SoapList soap={content} />
        </>
      )}
    </article>
  )
}

/** ［読んだ］・取消の確かめと、その結果の知らせ。primary は、画面 NV の帯で使うとき（診察画面の primary は［下書きを保存する］）。 */
export function ReaderActions({ reader, primary }: { reader: RecordReader; primary: boolean }) {
  const messageRef = useRef<HTMLDivElement>(null)
  const n = reader.message?.n ?? 0
  // 押したボタンは結果で消える。フォーカスを知らせに移す（UI-7-6）
  useEffect(() => {
    if (n > 0) messageRef.current?.focus()
  }, [n])
  const record = reader.versions.kind === 'ok' ? reader.versions.value : null
  const latest = record === null ? undefined : latestVersion(record)
  const notMine = record !== null && record.voiding === null && record.readState === null
  return (
    <>
      {reader.message !== null && (
        <div ref={messageRef} tabIndex={-1}>
          <Notice kind={reader.message.kind}>{reader.message.text}</Notice>
        </div>
      )}
      {notMine && (
        <span>{record.nutritionRequest === null ? '依頼なしの記録のため、［読んだ］はありません。' : `［読んだ］は、依頼した医師（${staffName(record.nutritionRequest.requestedBy)}）だけが付けられます。`}</span>
      )}
      {reader.canRead && latest !== undefined && (
        <>
          <span>［読んだ］は、いま表示している第{latest.versionNumber}版に付きます。</span>
          <Button variant={primary ? 'primary' : 'normal'} busy={reader.sending} onClick={reader.markRead}>
            読んだ
          </Button>
        </>
      )}
      {reader.canAcknowledge && (
        <Button variant={primary ? 'primary' : 'normal'} busy={reader.sending} onClick={reader.acknowledge}>
          取消を確かめたと記録する
        </Button>
      )}
    </>
  )
}
