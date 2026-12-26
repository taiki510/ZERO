// 問診の書き写し・確認の状態・変更の表・履歴の部品（questionnaire-intake.md 17.5・17.6）。画面Q・診察画面の窓・確かめの窓で使う。
import type { KeyboardEvent, ReactNode, Ref } from 'react'
import { staffName, type StaffRef } from '../patients/api'
import { Button, Mark, Notice, StateLabel, TextArea, TextField } from '../ui'
import { formatDateTime, formatTime } from '../ui/format'
import type { Confirmation, Presence, Questionnaire, Unlinked } from './api'
import { differenceOf, emptyValue, fieldError, isAnswered, type Orphan, type Field, type FieldValue, type HistoryView } from './fields'
import styles from './questionnaire.module.css'
import {
  cannotSaveItemNote, changeLine, changeReason, changeWayText, confirmerText, imageKindText, lastChange, lastChangeText, linesOf, presenceText, removalText, sameStaff, stateText, unanswered, valueText, versionOf, type Difference, type Line,
} from './text'

/** 確認の状態のラベル。どこでも同じ言葉・同じ形（17.6）。 */
export function ConfirmationLabel({ q }: { q: Pick<Questionnaire, 'confirmation' | 'entry' | 'images'> }) {
  const s = stateText(q)
  return <StateLabel kind={s.kind}>{s.text}</StateLabel>
}

/** 前の確認・確認済みの職員と日時、「書き写しと同じ職員」の印。確認がなければ出さない。 */
export function ConfirmerLine({ confirmation }: { confirmation: Confirmation }) {
  const who = confirmerText(confirmation)
  if (who === null) return null
  return (
    <p className={styles.line}>
      <span>{who}</span>
      {sameStaff(confirmation) && <Mark kind="identity">書き写しと同じ職員</Mark>}
    </p>
  )
}

/** 診察を始めた後・記録を確定した後の変更（HZ-408）。確認済みにしても消えない。読み直しで現れたときに読み上げる。 */
export function TimingMark({ q }: { q: Questionnaire }) {
  return (
    <div role="status">
      {q.changeTiming !== 'none' && (
        <p className={styles.timing}>
          {q.changeTiming === 'after-examination-started' ? '診察を始めた後に' : '記録を確定した後に'}問診が変わりました：{lastChangeText(q)}（{formatTime(q.lastChangedAt)}）
        </p>
      )}
    </div>
  )
}

/** 申告の値。「未入力」は、患者の答えと紛れないよう、どこでも枠つきの印で出す（UI-4-2、HZ-610）。 */
export const Value = ({ text, long = false }: { text: string; long?: boolean }) => (text === unanswered ? <span className={styles.unanswered}>{long ? '未入力（まだ書き写していません）' : unanswered}</span> : text)

/** 書き写しの全文（読むだけ）。 */
export function EntryLines({ lines, names, long = false }: { lines: readonly Line[]; names?: (name: string) => string; long?: boolean }) {
  return (
    <dl className={styles.lines}>
      {lines.map((l) => (
        <div key={l.key} className={styles.lineRow}>
          <dt>{names === undefined ? l.name : names(l.name)}</dt>
          <dd><Value text={l.value} long={long} /></dd>
        </div>
      ))}
    </dl>
  )
}

// ---- 確認済みのあとの変更 ----

/**
 * 「確認済みのあとの変更」の囲み。変わった項目だけを、確認済みの時点と今で並べる。
 * 履歴が今より古いときは表を畳み、読めないときは読めなかったと書く（「変わっていない」と読ませない）。
 */
export function ChangesBox({ q, history, titleRef }: { q: Questionnaire; history: HistoryView; /** 画面Q は、開いたときにここへフォーカスを置く（17.12）。 */ titleRef?: Ref<HTMLHeadingElement> }) {
  if (q.confirmation.state !== 'changed-after-confirmation') return null
  const d = differenceOf(q, history)
  const body = (): ReactNode => {
    if (history.status === 'loading') return <p>変更の表を読み込んでいます…</p>
    if (history.status === 'failed') return <p>変更の表を読み込めませんでした。［読み直す］を押してください。</p>
    if (d === null) return <p>問診が変わりました（{lastChange(q)}）。［読み直す］を押すと、変更の表を読み直します。</p>
    return <ChangesTable d={d} />
  }
  return (
    <section aria-label="確認済みのあとの変更" className={styles.changed}>
      <h3 ref={titleRef} tabIndex={titleRef === undefined ? undefined : -1} className={`${styles.boxTitle} ${styles.focusable}`}>確認済みのあとの変更{d === null ? '' : `（${d.changes.length}件）`}</h3>
      {body()}
    </section>
  )
}

const versionText = (n: number | null) => (n === null ? '書き写しなし' : `第${n}版`)
function ChangesTable({ d }: { d: Difference }) {
  const lines = [...d.lines, ...(d.images === null ? [] : [d.images])]
  return (
    <>
      <table className={styles.table}>
        <thead>
          <tr>
            <th scope="col">項目</th>
            <th scope="col">確認済みの時点（{versionText(d.beforeVersion)}）</th>
            <th scope="col">今（{versionText(d.nowVersion)}）</th>
            <th scope="col" className={styles.nowrap}>変わったか</th>
          </tr>
        </thead>
        <tbody>
          {lines.map((l) => (
            <tr key={l.key}>
              <th scope="row">{l.name}</th>
              <td><Value text={l.before} /></td>
              <td className={styles.strong}><Value text={l.now} /></td>
              <td className={styles.nowrap}><StateLabel kind="plain">{changeWayText[l.way]}</StateLabel></td>
            </tr>
          ))}
        </tbody>
      </table>
      <ul className={styles.list}>
        {d.changes.map((c) => (
          <li key={c.key}>
            {formatTime(c.at)}　{c.text}　{staffName(c.by)}
            {c.reason !== null && `　理由：${c.reason}`}
          </li>
        ))}
      </ul>
      <p className={styles.note}>ほか {d.unchanged}項目は変わっていません。</p>
    </>
  )
}

// ---- 履歴 ----

/** 問診の履歴（人の操作で読む）。別の患者のものとして取り除いた画像は、事実だけを出し、開く操作を置かない（HZ-606）。 */
export function HistoryPanel({ history }: { history: HistoryView }) {
  if (history.status !== 'ok') return <p>{history.status === 'failed' ? '履歴を読み込めませんでした。［読み直す］を押してください。' : '履歴を読み込んでいます…'}</p>
  const h = history.data
  const removed = h.images.filter((i) => i.removal !== null)
  return (
    <div className={styles.history}>
      <h4 className={styles.subTitle}>変更</h4>
      <ul className={styles.list}>
        {h.changes.map((c) => {
          const reason = changeReason(h, c)
          return (
            <li key={c.changeNumber}>
              {formatDateTime(c.at)}　{changeLine(h, c)}　{staffName(c.by)}
              {reason !== null && `　理由：${reason}`}
            </li>
          )
        })}
      </ul>
      {h.confirmations.length > 0 && (
        <>
          <h4 className={styles.subTitle}>確認</h4>
          <ul className={styles.list}>
            {h.confirmations.map((c) => (
              <li key={`${c.confirmedThroughChangeNumber}:${c.confirmedAt}`}>
                {formatDateTime(c.confirmedAt)}　確認済みにした　{staffName(c.confirmedBy)}
              </li>
            ))}
          </ul>
        </>
      )}
      {h.links.length > 1 && (
        <>
          <h4 className={styles.subTitle}>結び付け</h4>
          <ul className={styles.list}>
            {h.links.map((l) => (
              <li key={l.linkNumber}>
                {formatDateTime(l.linkedAt)}　結び付けた　{staffName(l.linkedBy)}
                {l.unlinkedAt !== null && `　→ ${formatDateTime(l.unlinkedAt)} 結び付けを取り消した　${l.unlinkedBy === null ? '' : staffName(l.unlinkedBy)}　理由：${l.reason ?? '―'}`}
              </li>
            ))}
          </ul>
        </>
      )}
      {removed.length > 0 && (
        <>
          <h4 className={styles.subTitle}>取り除いた画像</h4>
          <ul className={styles.list}>
            {removed.map((i) => (
              <li key={i.imageId}>
                {i.removal!.reasonKind === 'wrong_patient'
                  ? `別の患者のものとして取り除いた画像です（${nameOf(i.removal!.removedBy)}、${formatTime(i.removal!.removedAt)}）。この患者の画面では開けません。`
                  : `${formatDateTime(i.removal!.removedAt)}　${imageKindText[i.kind]}の画像を取り除いた　${nameOf(i.removal!.removedBy)}　理由：${removalText[i.removal!.reasonKind]}`}
                {i.removal!.reason !== null && `　${i.removal!.reason}`}
              </li>
            ))}
          </ul>
        </>
      )}
      <h4 className={styles.subTitle}>書き写しの版</h4>
      {h.entries.length === 0 && <p>書き写しはありません。</p>}
      {[...h.entries].reverse().map((e) => (
        <section key={e.versionNumber} aria-label={`第${e.versionNumber}版`} className={styles.version}>
          <p>
            第{e.versionNumber}版　{formatDateTime(e.enteredAt)}　{staffName(e.enteredBy)}
            {e.correctionReason !== null && `　直した理由：${e.correctionReason}`}
          </p>
          <EntryLines lines={linesOf(e)} />
        </section>
      ))}
    </div>
  )
}
const nameOf = (s: StaffRef | null) => (s === null ? '職員不明' : staffName(s))

/** この受付から取り消した問診。事実だけで、中身は出さない（17.7、HZ-605）。 */
export function UnlinkedList({ unlinked }: { unlinked: readonly Unlinked[] }) {
  if (unlinked.length === 0) return null
  return (
    <section aria-labelledby="questionnaire-unlinked" className={styles.card}>
      <h3 id="questionnaire-unlinked" className={styles.boxTitle}>この受付から取り消した問診</h3>
      <ul className={styles.list}>
        {unlinked.map((u) => (
          <li key={`${u.questionnaireId}:${u.unlinkedAt}`}>
            {formatDateTime(u.unlinkedAt)}　{staffName(u.unlinkedBy)}　理由：{u.reason}
          </li>
        ))}
      </ul>
    </section>
  )
}

// ---- 書き写しの欄 ----

export function EntryField({ field, value, saved, notes, disabled, onChange, onSave }: {
  field: Field
  value: FieldValue
  /** 今保存されている内容（触った欄と違うときだけ）。 */
  saved: string | null
  /** 項目の設定が変わったことの注記（17.19 の6の1・2・6）。 */
  notes: readonly string[]
  disabled: boolean
  onChange: (value: FieldValue) => void
  onSave: () => void
}) {
  const error = fieldError(field, value)
  // 1行の欄の Enter で保存する。日本語の変換を決める Enter では保存しない（17.12）
  const enter = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key !== 'Enter' || e.nativeEvent.isComposing || e.keyCode === 229) return
    e.preventDefault()
    onSave()
  }
  const under = (
    <>
      {saved !== null && <p className={styles.saved}>今保存されている内容：{saved}</p>}
      {notes.map((n) => <p key={n} className={styles.itemNote}>{n}</p>)}
    </>
  )
  if (field.kind !== 'presence') {
    const common = { label: field.name, labelHidden: true, fill: true, value: value.text, disabled, error }
    return (
      <div className={styles.field} data-field={field.key}>
        <span className={styles.fieldName} aria-hidden="true">{field.name}</span>
        <div className={styles.fieldControl}>
          {field.kind === 'free' ? (
            <TextArea {...common} rows={2} onChange={(e) => onChange({ presence: null, text: e.target.value })} />
          ) : (
            <TextField {...common} onChange={(e) => onChange({ presence: null, text: e.target.value })} onKeyDown={enter} className={styles.wideInput} />
          )}
          {under}
        </div>
      </div>
    )
  }
  const choose = (presence: Presence) => {
    // ［なし］に詳細が残ると「なし」と「ペニシリン」が並ぶ形になるので外す。選び直したら戻す。［なし］の後に書いた詳細は fieldError が止める
    if (presence === 'no') onChange({ presence, text: '', kept: value.text === '' ? value.kept : value.text })
    else onChange({ presence, text: value.presence === 'no' && value.text === '' ? (value.kept ?? '') : value.text })
  }
  return (
    <div className={styles.field} data-field={field.key} role="group" aria-label={field.name}>
      <span className={styles.fieldName} aria-hidden="true">{field.name}</span>
      <div className={styles.fieldControl}>
        <div className={styles.radios}>
          {(['yes', 'no', 'unknown'] as const).map((p) => (
            <label key={p}>
              <input type="radio" name={`questionnaire-${field.key}`} checked={value.presence === p} disabled={disabled} onChange={() => choose(p)} />
              {presenceText[p]}
            </label>
          ))}
          {isAnswered(field, value) ? (
            <Button variant="quiet" disabled={disabled} onClick={() => onChange(emptyValue)}>未入力に戻す</Button>
          ) : (
            <span className={styles.unanswered}>未入力（まだ書き写していません）</span>
          )}
        </div>
        <TextField label={`${field.name}の詳細`} labelHidden value={value.text} disabled={disabled} error={error} onChange={(e) => onChange({ ...value, text: e.target.value })} onKeyDown={enter} fill className={styles.wideInput} />
        {under}
      </div>
    </div>
  )
}

/** 書いている間に使わない項目になった入力。読める形で残し、捨てるまで保存を止める（17.19 の6の4）。 */
export function OrphanField({ orphan, disabled, onDiscard }: { orphan: Orphan; disabled: boolean; onDiscard: () => void }) {
  const { name, value } = orphan
  return (
    <div className={styles.field} role="group" aria-label={name}>
      <span className={styles.fieldName} aria-hidden="true">{name}</span>
      <div className={styles.fieldControl}>
        <p className={styles.orphanValue}>{valueText(value.presence, value.text)}</p>
        <p className={styles.itemNote}>{cannotSaveItemNote}</p>
        <div><Button data-discard="" disabled={disabled} onClick={onDiscard}>この入力を捨てる</Button></div>
      </div>
    </div>
  )
}

/** 項目の設定にない標準の項目（医療機関が外したもの）。未入力であることだけを出す。 */
export function MissingField({ name }: { name: string }) {
  return (
    <div className={styles.field}>
      <span className={styles.fieldName}>{name}</span>
      <div className={styles.fieldControl}>
        <span><span className={styles.unanswered}>{unanswered}</span>　この医療機関の問診の項目にありません。</span>
      </div>
    </div>
  )
}

/** 今の問診の内容（読むだけ）。 */
export const EntryRead = ({ q, long }: { q: Questionnaire; long?: boolean }) => <EntryLines lines={linesOf(versionOf(q))} long={long} />

/** 読み直せていないこと（コメント 3-A'）。中身は残し、いつの内容かを書く。 */
export function StaleNotice({ staleAt, readAt }: { staleAt: number; readAt: number | null }) {
  return (
    <Notice kind="warning">
      <StateLabel kind="plain">古い表示</StateLabel>　問診を読み直せませんでした（{formatTime(staleAt)}）。表示は {readAt === null ? '―' : formatTime(readAt)} の内容です。［読み直す］を押してください。
    </Notice>
  )
}
