// 診察画面（X）の問診：参照の面のまとまり、窓［問診票を見る］、処方の面の申告の行（questionnaire-intake.md 17.8・17.9）。読むだけ。
// 60秒ごとの読み直しの応答だけで、確認済みの時点の値と印まで出す。履歴・画像は、窓を開いたとき（人の操作）だけ読む（6.9）。
import { useEffect, useRef, useState } from 'react'
import { type PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, Notice, PatientNumber, StateLabel, ZeroLook } from '../ui'
import { formatDateOf, formatTime } from '../ui/format'
import { imageUrl, readHistory, type Presence, type Questionnaire, type Target } from './api'
import type { HistoryView } from './fields'
import { ImageViewer } from './ImageViewer'
import { ChangesBox, ConfirmationLabel, ConfirmerLine, EntryRead, StaleNotice, TimingMark } from './Parts'
import styles from './questionnaire.module.css'
import { blockedText, failedText, hasNoContent, mismatch, presenceText, previousValue, standardValue, unanswered } from './text'
import type { QuestionnaireReader } from './useQuestionnaireRead'

const rows = [
  ['allergies', 'アレルギー（申告）'],
  ['current_medications', '服用中の薬（申告）'],
  ['chief_complaint', '主訴（申告）'],
] as const

type Props = {
  reader: QuestionnaireReader
  target: Target
  patient: PatientDetail
  receptionText: string
  /** 画面Q へ移る（保存していない入力の確かめは、移る先の側が行う）。 */
  onOpenScreen?: () => void
}

/** 書いた日時。今日のものだけを「本日」と書く（前の日の受付も、処方の訂正の下書きの一覧から開ける）。 */
const dayTimeText = (iso: string) => `${formatDateOf(iso) === formatDateOf(new Date().toISOString()) ? '本日' : formatDateOf(iso)} ${formatTime(iso)}`

/** 参照の面の「本日」の組の先頭のまとまり。読み直し・失敗でも、同じ区画のまま中身だけを替える。 */
export function QuestionnaireSummary({ reader, target, patient, receptionText, onOpenScreen }: Props) {
  const { view, reread, block } = reader
  const [open, setOpen] = useState(false)
  const q = view.data?.questionnaire ?? null
  const empty = q !== null && hasNoContent(q)
  // 問診が外れた・開く理由が要るようになったら、窓も残さない
  if (open && (q === null || empty)) setOpen(false)
  const again = <Button variant="quiet" onClick={() => void reread()}>読み直す</Button>
  return (
    <section aria-label="問診（患者の申告）" className={styles.summary}>
      <div className={styles.summaryTitle}>
        <h4 className={styles.subTitle}>問診（患者の申告）</h4>
        {q !== null && !empty && (
          <>
            <span className={styles.sub}>{dayTimeText(q.entry?.enteredAt ?? q.lastChangedAt)}</span>
            <ConfirmationLabel q={q} />
          </>
        )}
      </div>
      {view.phase === 'loading' && <p>問診を読み込んでいます…</p>}
      {view.phase === 'blocked' && <Notice kind="error">{blockedText}</Notice>}
      {view.phase === 'forbidden' && <Notice kind="error">問診を読む権限がありません。必要なら管理者に頼んでください。</Notice>}
      {view.phase === 'failed' && (
        <>
          <Notice kind="error">{failedText}</Notice>
          {again}
        </>
      )}
      {view.staleAt !== null && (
        <>
          <StaleNotice staleAt={view.staleAt} readAt={view.readAt} />
          {again}
        </>
      )}
      {view.data !== null && q === null && <p>この受付に問診はありません。</p>}
      {q !== null && empty && (
        <>
          <TimingMark q={q} />
          <p>問診票（中身なし）。画像も書き写しもありません。</p>
          {onOpenScreen !== undefined && <div className={styles.summaryFoot}><Button variant="quiet" onClick={onOpenScreen}>問診の画面を開く</Button></div>}
        </>
      )}
      {q !== null && !empty && (
        <>
          <TimingMark q={q} />
          <dl className={styles.lines}>
            {rows.map(([kind, label]) => {
              const value = standardValue(kind, q.entry?.answers ?? [], q.unansweredStandardKinds) ?? mismatch
              const before = kind === 'chief_complaint' ? null : previousValue(q, kind)
              return (
                <div key={kind} className={styles.lineRow}>
                  <dt>{label}</dt>
                  <dd className={kind === 'chief_complaint' ? styles.oneLine : undefined}>
                    {value === unanswered ? <span className={styles.unanswered}>{unanswered}</span> : value}
                    {before !== null && <span className={styles.sub}>　<b>変わった</b>　確認済みの時点（{before.at}）は {before.text}</span>}
                  </dd>
                </div>
              )
            })}
          </dl>
          <div className={styles.summaryFoot}>
            <ConfirmerLine confirmation={q.confirmation} />
            <span className={styles.sub}>画像 {q.images.length}枚</span>
            <Button variant="quiet" onClick={() => setOpen(true)}>問診票を見る</Button>
          </div>
        </>
      )}
      {open && q !== null && !empty && <QuestionnaireDialog q={q} target={target} patient={patient} receptionText={receptionText} onClose={() => setOpen(false)} onOpenScreen={onOpenScreen} onReasonRequired={block} />}
    </section>
  )
}

function QuestionnaireDialog({ q: current, target, patient, receptionText, onClose, onOpenScreen, onReasonRequired }: {
  q: Questionnaire; target: Target; patient: PatientDetail; receptionText: string; onClose: () => void; onOpenScreen?: () => void; onReasonRequired: () => void
}) {
  // 窓の内容は開いたときのまま（読んでいる途中で差し替えない。コメント 3-B）
  const [q] = useState(current)
  const [history, setHistory] = useState<HistoryView>({ status: 'loading' })
  const [selected, setSelected] = useState<string | null>(null)
  const closeRef = useRef<HTMLButtonElement>(null)
  const reasonRef = useRef(onReasonRequired)
  const { patientId, encounterId, accessReason } = target
  useEffect(() => {
    if (q.confirmation.state !== 'changed-after-confirmation') return
    let live = true
    void readHistory(q.questionnaireId, { patientId, encounterId, accessReason }).then((r) => {
      if (!live) return
      if (r.kind === 'problem' && r.code === 'access-reason-required') reasonRef.current()
      setHistory(r.kind === 'ok' ? { status: 'ok', data: r.value } : { status: 'failed' })
    })
    return () => {
      live = false
    }
  }, [q, patientId, encounterId, accessReason])
  return (
    <ZeroLook>
    <Dialog title="問診票を見る" onCancel={onClose} initialFocus={closeRef} wide>
      <DialogPatient name={patient.name} nameKana={patient.nameKana} patientNumber={<PatientNumber value={patient.patientNumber} />} birth={formatBirth(patient.birthDate, patient.age)} sex={sexLabels[patient.sex]} />
      <DialogContext>
        <span>{receptionText}</span>
        <ConfirmationLabel q={q} />
        <ConfirmerLine confirmation={q.confirmation} />
      </DialogContext>
      {(current.questionnaireId !== q.questionnaireId || current.changeNumber !== q.changeNumber) && <Notice kind="warning">この窓を開いた後に、問診が変わりました。閉じて開き直すと、最新の内容を出します。</Notice>}
      <DialogBody label="問診の内容">
        <div className={styles.viewing}>
          <div className={styles.stack}>
            {q.images.length === 0 ? <p>画像はありません。</p> : <ImageViewer images={q.images} urlOf={(id) => imageUrl(q.questionnaireId, id, target)} selected={selected} onSelect={setSelected} onReasonRequired={onReasonRequired} />}
          </div>
          <div className={styles.stack}>
            <TimingMark q={q} />
            <ChangesBox q={q} history={history} />
            <EntryRead q={q} />
          </div>
        </div>
      </DialogBody>
      <DialogActions cancel={<Button ref={closeRef} onClick={onClose}>閉じる</Button>} action={onOpenScreen === undefined ? null : <Button onClick={() => { onClose(); onOpenScreen() }}>問診の画面を開く</Button>} />
    </Dialog>
    </ZeroLook>
  )
}

/**
 * 処方の面の、患者の申告の行（17.9）。台帳のアレルギーの文とは別の枠・別の言葉で出す。
 * 「なし」は出さない（台帳の「なし（確認済み）」と読み違えるため）。確認済みの時点が「あり」「分からない」だったときだけ、前の値を添えて出す（HZ-614）。
 * 詳細のある「なし」は、選び違いで薬の名前が書かれていることがあるので、隠さず中身ごと出す（画面では保存できないが、画面を通らない答えもありうる）。
 */
export function DeclaredAllergy({ reader }: { reader: QuestionnaireReader }) {
  const { view } = reader
  if (view.phase === 'failed') return <p className={styles.declared}><b>患者の申告：</b>読み込めませんでした</p>
  const q = view.data?.questionnaire ?? null
  // 中身のない問診（17.8）は、紙があると読ませないよう、申告の行も出さない
  if (q === null || hasNoContent(q)) return null
  const answers = q.entry?.answers ?? []
  const value = standardValue('allergies', answers, q.unansweredStandardKinds)
  const before = previousValue(q, 'allergies')
  const bareNo = (a: { presence: Presence | null; text: string | null } | undefined) => a?.presence === 'no' && (a.text ?? '') === ''
  const worthy = before !== null && before.before.answered && !bareNo(before.before)
  const sameChoice = worthy && value !== unanswered && before.before.presence !== null && answers.find((a) => a.standardKind === 'allergies')?.presence === before.before.presence
  if (value !== unanswered && !worthy && bareNo(answers.find((a) => a.standardKind === 'allergies'))) return null
  return (
    <p className={styles.declared}>
      <span><b>患者の申告：</b>アレルギー　{value === unanswered ? <span className={styles.unanswered}>{unanswered}</span> : (value ?? mismatch)}</span>
      <span className={styles.declaredState}>
        <ConfirmationLabel q={q} />
        {/* 中身は左の面のまとまりに出す。ここは2段に収める（17.9。1366 の幅で、間の空きを入れると3段になる） */}
        {/* 選びが同じまま薬の名前などが変わったときに「確認済みの時点は あり」とだけ書くと、変わっていないと読む */}
        {worthy && <span className={styles.nowrap}>{sameChoice ? '確認の後に中身が変わった' : <>確認済みの時点は{before.before.presence === null || before.before.presence === 'no' ? before.text : presenceText[before.before.presence]}</>}</span>}
        {view.staleAt !== null && <StateLabel kind="plain">古い表示</StateLabel>}
      </span>
    </p>
  )
}
