// レセコンの患者との照らしで止まった知らせの中身と、照会を待つ間の文（docs/specs/billing-link-m3-ui.md 15.2〜15.4。#1636）。文は patientCheck.ts が決める。
import { formatTime } from '../reception/format'
import type { InquiryWait } from '../reception/api'
import type { StopText } from './patientCheck'
import type { InquiryPhase } from './useInquiryWait'
import styles from './PatientCheck.module.css'

/** 止まった理由と、次にすること（番号つきの手順）。 */
export function StopBody({ text }: { text: StopText }) {
  return (
    <>
      <p className={styles.text}>
        {text.lead}
        {text.strong !== undefined && <strong>{text.strong}</strong>}
        {text.rest}
      </p>
      {text.steps !== undefined && (
        <ol className={styles.steps}>
          {text.steps.map((s) => (
            <li key={s}>{s}</li>
          ))}
        </ol>
      )}
    </>
  )
}

/** 止まった知らせのすぐ下に出す ZERO の住所（レセコンの画面と見比べるため）。 */
export function ZeroAddress({ address }: { address: string | null }) {
  return <p className={styles.address}>この患者の住所（ZERO）：{address === null || address.trim() === '' ? '（登録なし）' : address}</p>
}

/** 照会を待つ間の文（ボタンのすぐ下）。時刻になっても下の節が上がらないよう、高さを残す（UI-2-9）。 */
export function InquiryWaitNote({ id, wait, phase, narrow }: { id: string; wait: InquiryWait | null; phase: InquiryPhase; narrow: boolean }) {
  if (wait === null || phase === 'none') return null
  return (
    <p id={id} role="status" className={narrow ? `${styles.wait} ${styles.narrow}` : styles.wait}>
      {phase === 'waiting' ? `${formatTime(wait.at)} ごろから照会できます。レセコンが、まだ処理しているかもしれないためです。` : '照会できるようになりました。'}
    </p>
  )
}
