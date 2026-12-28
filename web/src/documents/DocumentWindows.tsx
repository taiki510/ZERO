// 文書の確定の窓と、下書きを破棄する窓（docs/specs/documents.md 20.7・20.14・26.4）。
// 確定の窓は、保存の後に読み直した1つの応答だけから作る。画面の欄の入力からは作らない（HZ-104）。
import { useEffect, useRef, useState } from 'react'
import type { PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, formatDateOf, Mark, Notice, PatientNumber, TextArea } from '../ui'
import { ContentTable } from './DocumentContentView'
import { lastHandover } from './counterText'
import styles from './documents.module.css'
import { noticeKey, type DraftSession, type FinalizeWindow, type SessionState } from './draftSession'
import { copiedAs, FINALIZE_UNKNOWN, isValueKind, noticeText, originOf, resultName, sourceAmount, sourceDate, visitText } from './text'

const CLOSABLE = '閉じても、記録は進んでいることがあります。閉じた後は、文書の一覧で確かめてください。'

export const PatientFrame = ({ patient }: { patient: PatientDetail }) => (
  <DialogPatient
    name={patient.name}
    nameKana={patient.nameKana}
    patientNumber={<PatientNumber value={patient.patientNumber} />}
    birth={formatBirth(patient.birthDate, patient.age)}
    sex={sexLabels[patient.sex]}
    marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
  />
)

/** 出所が変わった・未確認の値（窓では通せないもの）を、窓の上に並べる。 */
function StoppedValues({ w, onOpenResult }: { w: FinalizeWindow; onOpenResult: (reportId: string | null) => void }) {
  return (
    <>
      {w.unreviewed.map((stop) => {
        const f = w.draft.fields.find((x) => x.fieldKey === stop.fieldKey)
        const source = f === undefined ? undefined : [f.source, ...f.sources].find((s) => s?.sourceId === stop.sourceId)
        if (f === undefined) return null
        return (
          <div key={`${stop.fieldKey}:${stop.sourceId}`} className={styles.line}>
            <span>{source == null ? f.label : `${f.label}　${sourceAmount(source)}　${sourceDate(source)}`}</span>
            <Button onClick={() => onOpenResult(source?.reportId ?? null)}>
              閉じて結果を開く
            </Button>
          </div>
        )
      })}
    </>
  )
}

export function FinalizeDialog({ session, w, patient, onOpenResult }: { session: DraftSession; w: FinalizeWindow; patient: PatientDetail; onOpenResult: (reportId: string | null) => void }) {
  const alertRef = useRef<HTMLDivElement>(null)
  const { requestId } = w.body
  // 中身が替わった・結果が分からないなどの知らせは、押したボタンから見える窓の上に出し、フォーカスを移す（UI-4-7・UI-5-10）
  useEffect(() => {
    if (w.alert !== null) alertRef.current?.focus()
  }, [w.alert, requestId])
  const { draft, doc, phase } = w
  const label = (key: string) => draft.fields.find((f) => f.fieldKey === key)?.label ?? key
  const unchecked = [...new Set(draft.notices.filter((n) => !w.checks.has(noticeKey(n))).map((n) => label(n.fieldKey)))]
  const copied = draft.fields.filter((f) => copiedAs(f.copied) === 'unchanged')
  const copiedUnknown = draft.fields.filter((f) => copiedAs(f.copied) === 'unknown')
  const undated = draft.fields.filter((f) => isValueKind(f.kind) && ['edited', 'manual'].includes(originOf(f)) && f.valueDate === null)
  const sending = phase === 'sending'
  const correction = draft.kind === 'correction'
  const handed = doc.version === null ? null : lastHandover(doc.version)
  return (
    <Dialog title={correction ? `${doc.title}の訂正を確定する` : `${doc.title}を確定する`} onCancel={session.closeWindow} focusTitle>
      <PatientFrame patient={patient} />
      <DialogContext>
        <span>
          {visitText(doc.encounter)}
          {doc.encounter.departmentName === null ? '' : `　${doc.encounter.departmentName}`}
        </span>
        <span>
          {doc.title}　第{draft.versionNumber}版
        </span>
      </DialogContext>
      {w.alert !== null && (
        <div ref={alertRef} tabIndex={-1} className={styles.notice}>
          <Notice kind="warning">
            {w.alert}
            <StoppedValues w={w} onOpenResult={onOpenResult} />
          </Notice>
        </div>
      )}
      <DialogBody label="確定する内容">
        <div className={styles.dialogBody}>
          <p>次の内容を確定します。確定した後は、訂正でだけ直せます。</p>
          {correction && <p className={styles.contentText}>訂正の理由：{draft.correctionReason ?? '（空）'}</p>}
          {correction && doc.version !== null && handed !== null && (
            <Notice kind="warning">
              第{doc.version.versionNumber}版は {formatDateOf(handed.handedAt)} に渡しています。渡した紙は戻りません。第{draft.versionNumber}版は未交付になります。
            </Notice>
          )}
          {draft.notices.length > 0 && (
            <Notice kind="warning">
              {/* legend にすると、注意の見出しが1つ目のチェックの行とそろうので、文は外に置いて名前で結ぶ */}
              <b id="document-notices-title">次の知らせを確かめてください（{draft.notices.length}件）。</b>
              <fieldset className={styles.checks} disabled={phase !== 'confirm'} aria-labelledby="document-notices-title">
                {draft.notices.map((n) => {
                  const { fact, confirm } = noticeText(n)
                  return (
                    <label key={noticeKey(n)} className={styles.check}>
                      <input type="checkbox" checked={w.checks.has(noticeKey(n))} onChange={(e) => session.check(noticeKey(n), e.target.checked)} />
                      <span>
                        {label(n.fieldKey)}：{fact}
                        <b>{confirm}</b>
                      </span>
                    </label>
                  )
                })}
              </fieldset>
            </Notice>
          )}
          {copied.length > 0 && <p>前回から写したままの欄：{copied.map((f) => f.label).join('、')}</p>}
          {copiedUnknown.length > 0 && <p>前回から写した欄のうち、直したか確かめられない欄：{copiedUnknown.map((f) => f.label).join('、')}</p>}
          {undated.length > 0 && <p>日付なしの値：{undated.map((f) => f.label).join('、')}</p>}
          <ContentTable content={draft} />
        </div>
      </DialogBody>
      {phase === 'confirm' && unchecked.length > 0 && <DialogCannot>確定できない理由：{unchecked.join('、')} の知らせを確かめていません</DialogCannot>}
      {(sending || phase === 'unknown') && <p role="status">{CLOSABLE}</p>}
      <DialogActions
        cancel={<Button onClick={session.closeWindow}>{phase === 'confirm' ? 'やめる' : phase === 'stuck' ? '閉じて直す' : '閉じる'}</Button>}
        action={
          phase === 'stuck' ? null : phase === 'unknown' ? (
            <Button variant="heavy" onClick={() => void session.finalize()}>
              確定されたか確かめる
            </Button>
          ) : (
            <Button variant="heavy" busy={sending} busyText={w.rechecking ? '確かめています…' : '確定しています…'} disabled={unchecked.length > 0} onClick={() => void session.finalize()}>
              確定する
            </Button>
          )
        }
      />
    </Dialog>
  )
}

/** 窓を閉じた後に、確定の結果を待つ・確かめ直す道を画面に残す（26.4）。 */
export function PendingFinalize({ session, w }: { session: DraftSession; w: FinalizeWindow }) {
  if (w.phase === 'sending') return <Notice kind="info">確定の結果を待っています。結果が分かるまで、欄は書けません。</Notice>
  return (
    <Notice kind="warning">
      {w.alert ?? FINALIZE_UNKNOWN}
      欄は、分かるまで書けません。 <Button onClick={() => void session.finalize()}>確定されたか確かめる</Button>
    </Notice>
  )
}

export function DiscardDialog({ session, s, patient }: { session: DraftSession; s: SessionState; patient: PatientDetail }) {
  const [reason, setReason] = useState('')
  const [asked, setAsked] = useState(false)
  const field = useRef<HTMLTextAreaElement>(null)
  const d = s.discard
  if (d === null || s.doc === null || s.draft === null) return null
  const text = reason.trim()
  const error = !asked ? null : text === '' ? '破棄の理由を入れてください' : text.length > 200 ? `200文字までで入れてください（今 ${text.length}文字）` : null
  const run = () => {
    setAsked(true)
    if (text === '' || text.length > 200) return field.current?.focus()
    void session.discard(text)
  }
  return (
    <Dialog title={`${s.doc.title}の下書きを破棄する`} onCancel={session.closeDiscard} initialFocus={field}>
      <PatientFrame patient={patient} />
      <DialogContext>
        <span>{visitText(s.doc.encounter)}</span>
        <span>
          {s.doc.title}　第{s.draft.versionNumber}版の下書き
        </span>
      </DialogContext>
      {d.alert !== null && <Notice kind="warning">{d.alert}</Notice>}
      <p>書いた内容は、破棄した後は画面から開けません。破棄したこと・理由は記録に残ります。</p>
      <TextArea label="破棄の理由（必須。200文字まで）" rows={2} value={reason} readOnly={d.phase !== 'confirm'} error={error} fill ref={field} onChange={(e) => setReason(e.target.value)} />
      {d.phase !== 'confirm' && <p role="status">{CLOSABLE}</p>}
      <DialogActions
        cancel={<Button onClick={session.closeDiscard}>{d.phase === 'confirm' ? 'やめる' : '閉じる'}</Button>}
        action={
          <Button variant="heavy" busy={d.phase === 'sending'} busyText="破棄しています…" onClick={run}>
            {d.phase === 'unknown' ? 'もう一度、下書きを破棄する' : '下書きを破棄する'}
          </Button>
        }
      />
    </Dialog>
  )
}

/** ［…の結果を開く］。書きかけを保存してから検査結果の画面へ移る（移れなければ残る）。 */
export function OpenResultButton({ label, collectedOn, onOpen }: { label: string; collectedOn: string | null; onOpen: () => void }) {
  return <Button onClick={onOpen}>{resultName(label, { collectedOn })}の結果を開く</Button>
}
