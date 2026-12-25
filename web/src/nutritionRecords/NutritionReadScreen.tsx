// 栄養指導の記録を読む画面（NV。docs/specs/nutrition-records.md 15.9。見本 design/mocks/ng-read.html）。依頼した医師が［読んだ］を付ける。
// 記録を書く・訂正する・取消す入口は出さない（前書きの8）。
import { useEffect, useRef } from 'react'
import { recordStateOf } from '../nutritionRequests/api'
import { RequestStateMark, RequestTextList } from '../nutritionRequests/RequestParts'
import { requestState } from '../nutritionRequests/text'
import type { PatientDetail } from '../patients/api'
import { Button, formatDateTime, Notice, PatientNumber, StateLabel, ZeroLook } from '../ui'
import { useRereadFocus } from './focusAfter'
import styles from './nutrition.module.css'
import { ReaderActions, ReaderCard } from './ReaderCard'
import { dateTimeNear, staffName } from './text'
import { failureTextOf, useRequestReads } from './useReads'
import { useRecordReader, type RecordReader } from './useRecordReader'

type Props = { patient: PatientDetail; recordId: string; accessReason: string | null; onBack: () => void; onChanged: () => void }

export function NutritionReadScreen({ patient, recordId, accessReason, onBack, onChanged }: Props) {
  const reader = useRecordReader(patient.patientId, recordId, accessReason, onChanged)
  const record = reader.versions.kind === 'ok' ? reader.versions.value : null
  const requestId = record?.nutritionRequest?.nutritionRequestId ?? null
  const reads = useRequestReads(requestId === null ? [] : [requestId], patient.patientId, accessReason)
  const headingRef = useRef<HTMLHeadingElement>(null)
  useEffect(() => headingRef.current?.focus(), [])
  const [requestRef, afterReread] = useRereadFocus()
  const request = requestId === null ? null : reads.of(requestId)
  const mine = record?.readState !== null
  return (
    <ZeroLook>
      <section className={styles.screen} aria-labelledby="nutrition-reading-title">
        <div className={styles.head}>
          <h1 id="nutrition-reading-title" ref={headingRef} tabIndex={-1} className={styles.title}>
            栄養指導の記録　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
          </h1>
          <span className={styles.spacer} />
          <Button onClick={onBack}>未読の一覧に戻る</Button>
        </div>
        <div className={styles.grid}>
          <section className={styles.ref} aria-label="依頼と版">
            <h2 ref={requestRef} tabIndex={-1}>
              {mine && requestId !== null ? 'あなたの依頼' : '依頼'}
              {request?.kind === 'ok' && (
                <>
                  {' '}
                  <RequestStateMark
                    state={requestState({ cancelled: request.value.cancelled, accepted: request.value.acceptance !== null, acknowledged: request.value.acknowledgement !== null, ...recordStateOf(request.value.records) })}
                  />
                  <span className={styles.sub}>
                    {staffName(request.value.requestedBy)}　{dateTimeNear(request.value.finalizedAt, request.value.serverNow)} 確定
                  </span>
                </>
              )}
            </h2>
            {record !== null && request === null && <p>依頼なし</p>}
            {request?.kind === 'loading' && <p role="status">依頼を読み込んでいます…</p>}
            {request?.kind === 'ok' && <RequestTextList text={request.value} />}
            {request !== null && request.kind !== 'ok' && request.kind !== 'loading' && (
              <Notice kind="error">
                {failureTextOf(request, '依頼を読み込めませんでした')} {request.kind !== 'wrong' && requestId !== null && <Button onClick={() => afterReread(reads.reload(requestId))}>依頼を読み直す</Button>}
              </Notice>
            )}
            {record !== null && (
              <>
                <h2>版</h2>
                <VersionRows reader={reader} />
              </>
            )}
          </section>
          <div className={styles.pad} role="region" aria-label="記録">
            <ReaderCard reader={reader} />
          </div>
        </div>
        <div className={styles.foot}>
          <span className={styles.spacer} />
          <ReaderActions reader={reader} primary />
        </div>
      </section>
    </ZeroLook>
  )
}

/** 版の並び（新しい順）。「読んだ」か「未読」は、依頼した医師にだけ出す。取消した記録では、読むよう促さないので「未読」を出さない。 */
function VersionRows({ reader }: { reader: RecordReader }) {
  if (reader.versions.kind !== 'ok') return null
  const record = reader.versions.value
  const rows = [...record.versions].sort((a, b) => b.versionNumber - a.versionNumber)
  return (
    <ul className={styles.rows}>
      {rows.map((v) => {
        const showing = reader.shown?.versionId === v.versionId
        return (
          <li key={v.versionId}>
            <span className={styles.line}>
              <b>第{v.versionNumber}版</b>
              <span>{formatDateTime(v.finalizedAt)} 確定</span>
              {record.readState !== null && record.readState !== 'voided' && (record.readVersionIds.includes(v.versionId) ? <StateLabel kind="acknowledged">読んだ</StateLabel> : record.voiding === null && <span>未読</span>)}
              {v.correctionReason !== null && <span>訂正の理由：{v.correctionReason}</span>}
            </span>
            {showing ? <span className={styles.showing}>表示中</span> : record.voiding === null && <Button onClick={() => reader.show(v.versionId)}>第{v.versionNumber}版を見る</Button>}
          </li>
        )
      })}
    </ul>
  )
}
