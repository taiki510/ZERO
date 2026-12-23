// 栄養指導の依頼の、画面をまたいで同じ形にする部品（14.7 の札、3つの欄の全文）。一覧・依頼・医師の面・過去の記録で使う。
import { Mark, StateLabel } from '../ui'
import type { RequestText } from './api'
import styles from './RequestParts.module.css'
import { hasVisibleText, notWritten, type RequestState } from './text'

/** 依頼の状態の札（ui-guidelines.md 4節の表）。赤系は使わない。1つの依頼に札は1つだけ。 */
export function RequestStateMark({ state }: { state: RequestState }) {
  switch (state.kind) {
    case 'waiting':
      return <StateLabel kind="unconfirmed">{state.text}</StateLabel>
    case 'awaitsAck':
      return <Mark kind="caution">{state.text}</Mark>
    case 'acknowledged':
    case 'voided':
      return <StateLabel kind="voided">{state.text}</StateLabel>
    case 'recorded':
      return <StateLabel kind="confirmed">{state.text}</StateLabel>
    default:
      return <StateLabel kind="plain">{state.text}</StateLabel>
  }
}

/** 書いた文、または「記載なし」（淡い文字）。改行は保つ。 */
export function WrittenText({ text }: { text: string }) {
  return hasVisibleText(text) ? <span className={styles.written}>{text}</span> : <span className={styles.none}>{notWritten}</span>
}

/** 3つの欄の全文（依頼・確定の窓・確定した依頼）。 */
export function RequestTextList({ text }: { text: RequestText }) {
  return (
    <dl className={styles.text}>
      <dt>依頼の目的</dt>
      <dd>
        <WrittenText text={text.purpose} />
      </dd>
      <dt>指導してほしいこと</dt>
      <dd>
        <WrittenText text={text.requestedGuidance} />
      </dd>
      <dt>注意点</dt>
      <dd>
        <WrittenText text={text.cautions} />
      </dd>
    </dl>
  )
}
