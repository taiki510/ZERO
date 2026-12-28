// 主担当を変える窓（docs/specs/care-enrollment.md 11.6）。変えるのは、この後の抽出でできる作業の割り当て先だけで、いま開いている作業の担当は変わらない。
import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { ForbiddenError, type PatientDetail } from '../../patients/api'
import { useFailureText } from '../../patients/env'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, Notice, SelectField, ZeroLook } from '../../ui'
import { changePrimaryStaff, type LedgerEntry, type PatientKey } from '../api'
import type { EndResult } from './EndEnrollmentDialog'
import styles from './Enrollment.module.css'
import { candidateText, identityOf, primaryText } from './enrollmentText'
import { limited } from './limited'
import { PatientIdentity } from './PatientIdentity'
import { useStaffCandidates } from './useStaffCandidates'

/** 「決めない」を選んだ値。職員の ID と混ざらない形にする。 */
const NONE = 'none'

export function PrimaryStaffDialog({
  detail,
  patientKey,
  entry,
  onCancel,
  onDone,
}: {
  detail: PatientDetail
  patientKey: PatientKey
  entry: LedgerEntry
  onCancel: (unsure: boolean) => void
  onDone: (result: 'changed' | Exclude<EndResult, 'ended'>) => void
}) {
  const failureText = useFailureText()
  const { candidates, reload: reloadCandidates } = useStaffCandidates()
  const [to, setTo] = useState('')
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [fieldError, setFieldError] = useState<string | null>(null)
  const [unsure, setUnsure] = useState(false)
  const live = useRef(false)
  const inFlight = useRef(false)

  useEffect(() => {
    live.current = true
    return () => {
      live.current = false
    }
  }, [])

  const choices = Array.isArray(candidates) ? candidates.filter((c) => c.staffId !== entry.primaryStaff?.staffId) : []
  const ready = to !== '' && !sending && !unsure

  const submit = async () => {
    if (!ready || inFlight.current) return
    inFlight.current = true
    setSending(true)
    setError(null)
    const unknown = () => {
      setUnsure(true)
      setError('変えられたか分かりません。［やめる］を押して、今の内容を確かめてください。')
    }
    try {
      const r = await limited(changePrimaryStaff(entry.enrollmentId, { patientKey, expectedVersion: entry.version, staffId: to === NONE ? null : to }))
      if (!live.current) return
      const type = r.ok ? '' : r.problem.type
      if (r.ok) onDone('changed')
      else if (type === 'version-conflict' || type === 'enrollment-ended' || type === 'patient-mismatch') onDone(type)
      else if (type === 'invalid-assignee') {
        setTo('')
        setFieldError('この職員は、いまは作業を扱えません。別の職員を選んでください。')
        reloadCandidates()
      } else if (r.problem.status >= 500) unknown()
      else setError(`変えられませんでした（理由：${typeof r.problem.body.title === 'string' ? r.problem.body.title : '不明'}）。何も変えていません。`)
    } catch (e) {
      if (!live.current) return
      const text = failureText(e, '')
      if (e instanceof ForbiddenError) setError(text)
      else if (text !== '') unknown()
    } finally {
      inFlight.current = false
      if (live.current) setSending(false)
    }
  }

  const cancel = () => onCancel(unsure)
  return createPortal(
    <ZeroLook>
      <Dialog title="主担当を変える" onCancel={sending ? undefined : cancel} focusTitle>
        <PatientIdentity value={identityOf(detail)} />
        <DialogBody label="主担当の内容">
          <div className={styles.body}>
            <p>今の主担当：{primaryText(entry.primaryStaff)}</p>
            <div className={styles.select}>
              <SelectField
                label="新しい主担当"
                value={to}
                disabled={sending || unsure}
                error={fieldError}
                hint={candidates === 'failed' ? '主担当の候補を読み込めませんでした。「決めない」にはできます。' : undefined}
                onChange={(e) => {
                  setTo(e.target.value)
                  setFieldError(null)
                }}
              >
                <option value="">選んでください</option>
                {entry.primaryStaff !== null && <option value={NONE}>決めない</option>}
                {choices.map((c) => (
                  <option key={c.staffId} value={c.staffId}>
                    {candidateText(c, choices)}
                  </option>
                ))}
              </SelectField>
            </div>
            <p>
              {to === NONE ? 'この後の抽出でできる作業は、担当なしになります。' : 'この後の抽出でできる作業は、新しい主担当に割り当てます。'}
              いま開いている作業の担当は変わりません。
            </p>
          </div>
        </DialogBody>
        {to === '' && !sending && !unsure && <DialogCannot>変えられない理由：新しい主担当を選んでください。</DialogCannot>}
        {error !== null && <Notice kind="error">{error}</Notice>}
        <DialogActions
          cancel={
            <Button onClick={cancel} disabled={sending}>
              やめる
            </Button>
          }
          action={
            <Button variant="heavy" disabled={!ready} busy={sending} busyText="送っています…" onClick={() => void submit()}>
              主担当を変える
            </Button>
          }
        />
      </Dialog>
    </ZeroLook>,
    document.body,
  )
}
