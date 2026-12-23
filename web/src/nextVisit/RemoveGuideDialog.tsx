// 「次回の目安を取り除く」の確かめの窓（docs/specs/next-visit-guide.md 14.2。重さ「中」。見本 design/mocks/next-visit-states.html の C）。
// 理由の種類は既定なしで選ばせ、一覧への効き方を前の目安の日付つきで見せ、実行のボタンの名前を種類で変える（withdrawn の選び誤りを防ぐ。15節の4）。
// 状態は面（NextVisitGuidePanel）が持ち、この部品は出すだけにする。
import { useId } from 'react'
import { staffName, type PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, formatDateTime, Mark, Notice, PatientNumber, TextField, ZeroLook } from '../ui'
import type { GuideVersion, PriorGuide, RemovalCause, RemoveGuideBody } from './api'
import { guideText, reasonMaxLength, removalEffectText } from './format'
import styles from './NextVisitGuidePanel.module.css'

export type RemoveState = {
  readonly cause: RemovalCause | null
  readonly reason: string
  readonly phase: 'input' | 'sending' | 'unknown'
  readonly error: string | null
  /** 結果が分からない取り除きの本文（同じ本文で送り直す）。 */
  readonly sentBody: RemoveGuideBody | null
}

type Props = {
  state: RemoveState
  patient: PatientDetail
  encounterLine: string
  guide: Extract<GuideVersion, { kind: 'set' }>
  prior: PriorGuide
  baseDate: string
  onChange: (patch: Partial<Pick<RemoveState, 'cause' | 'reason'>>) => void
  onCancel: () => void
  onSend: () => void
}

const causeLabels: Record<RemovalCause, string> = {
  mixup: '別の患者・別の受付に入れた（取り違え）',
  withdrawn: 'この受診では次回の目安を出さない',
}
const actionLabels: Record<RemovalCause, string> = { mixup: '取り違えとして取り除く', withdrawn: '次回の目安を出さない' }

export function RemoveGuideDialog({ state, patient, encounterLine, guide, prior, baseDate, onChange, onCancel, onSend }: Props) {
  const name = useId()
  const locked = state.phase !== 'input'
  return (
    <ZeroLook>
      <Dialog title="次回の目安を取り除く" onCancel={state.phase === 'sending' ? undefined : onCancel} focusTitle fit>
        <DialogPatient
          label="対象の患者："
          name={patient.name}
          nameKana={patient.nameKana}
          patientNumber={<PatientNumber value={patient.patientNumber} />}
          birth={formatBirth(patient.birthDate, patient.age)}
          sex={sexLabels[patient.sex]}
          marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
        />
        <DialogContext>
          <p className={styles.line}>{encounterLine}</p>
          <p className={styles.line}>
            この受付の目安：{guideText(guide)}　メモ{guide.memo === null ? 'なし' : 'あり'}　記録：{staffName(guide.recordedBy)} {formatDateTime(guide.recordedAt)}
          </p>
        </DialogContext>
        <DialogBody label="取り除く理由">
          <div className={styles.dialogBody}>
            {state.error !== null && <Notice kind="error">{state.error}</Notice>}
            <fieldset className={styles.causes} disabled={locked}>
              <legend>取り除く理由*</legend>
              {(['mixup', 'withdrawn'] as const).map((c) => (
                <label key={c} className={styles.choice}>
                  <input type="radio" name={name} checked={state.cause === c} onChange={() => onChange({ cause: c })} /> {causeLabels[c]}
                </label>
              ))}
            </fieldset>
            {state.cause !== null && <Notice kind="warning">{removalEffectText(state.cause, prior, baseDate)}</Notice>}
            <TextField label="理由の文（任意）" hint={`${reasonMaxLength}文字まで`} size={48} maxLength={reasonMaxLength} autoComplete="off" value={state.reason} disabled={locked} onChange={(e) => onChange({ reason: e.target.value })} />
          </div>
        </DialogBody>
        {state.phase === 'unknown' && <Notice kind="warning">取り除けたかどうか確かめられませんでした。［取り除けたか確かめる］を押してください（同じ内容でもう一度送ります。二重には取り除かれません）。</Notice>}
        {state.cause === null && <DialogCannot>取り除く理由を選んでください</DialogCannot>}
        <DialogActions
          cancel={
            <Button disabled={state.phase === 'sending'} onClick={onCancel}>
              やめる
            </Button>
          }
          action={
            <Button variant="heavy" busy={state.phase === 'sending'} busyText="取り除いています…" disabled={state.cause === null} onClick={onSend}>
              {state.phase === 'unknown' ? '取り除けたか確かめる' : state.cause === null ? '取り除く' : actionLabels[state.cause]}
            </Button>
          }
        />
      </Dialog>
    </ZeroLook>
  )
}
