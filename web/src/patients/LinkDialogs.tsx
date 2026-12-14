// 画面F：同一人物の疑いの印を付ける／外す（docs/specs/patients-ui.md 4.8節。REQ-209 の1・6・7）。
// このダイアログが重い操作の確かめを兼ねる（両方の患者と理由を出す）。もう1枚は重ねない（UI-5-8）。
import { useEffect, useRef, useState } from 'react'
import { addIdentityLink, removeIdentityLink, searchPatients, staffName, type IdentityLink, type IdentityRow, type PatientDetail } from './api'
import { formatBirth, formatDateTime, formatPatientNumber, normalizePatientNumberInput, sexLabels } from './format'
import { rowMarks, useFailureText } from './env'
import { Dialog, Notice, PatientNumber } from '../ui'

type AddProps = {
  patient: PatientDetail
  onClose: () => void
  /** 付けた・既に付いていた：ダイアログを閉じ、画面Cを読み直して知らせを残す。 */
  onDone: (message: string) => void
}

export function AddLinkDialog({ patient, onClose, onDone }: AddProps) {
  const [number, setNumber] = useState('')
  const [other, setOther] = useState<IdentityRow | null>(null)
  const [fieldError, setFieldError] = useState<string | null>(null)
  const [reason, setReason] = useState('')
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [suggestions, setSuggestions] = useState<readonly IdentityRow[]>([])
  const inputRef = useRef<HTMLInputElement>(null)
  const failure = useFailureText()

  // 相手を探す手助け：この患者と同じカナ・生年月日の患者（この患者でない行）。
  useEffect(() => {
    let live = true
    searchPatients({ nameKanaExact: patient.nameKana, birthDate: patient.birthDate })
      .then((r) => {
        if (live && r.ok) setSuggestions(r.value.results.filter((x) => x.patientId !== patient.patientId))
      })
      .catch(() => undefined)
    return () => {
      live = false
    }
  }, [patient.patientId, patient.nameKana, patient.birthDate])

  const show = async () => {
    setOther(null)
    setError(null)
    const n = normalizePatientNumberInput(number)
    if (n === null) {
      setFieldError('患者IDは数字で入れてください')
      return
    }
    try {
      const r = await searchPatients({ patientNumber: n })
      if (!r.ok) {
        setFieldError(r.problem.errors.patientNumber ?? 'この患者IDの患者は見つかりません。番号を確かめてください。')
        return
      }
      const row = r.value.results[0]
      if (row === undefined) setFieldError('この患者IDの患者は見つかりません。番号を確かめてください。')
      else if (row.patientId === patient.patientId) setFieldError('開いている患者と同じ患者IDです。')
      else {
        setFieldError(null)
        setOther(row)
      }
    } catch (e) {
      setFieldError(failure(e, '表示できませんでした'))
    }
  }

  const submit = async () => {
    if (other === null || reason.trim() === '') return
    setSending(true)
    setError(null)
    try {
      const r = await addIdentityLink(patient.patientId, other.patientId, reason)
      if (r.ok) {
        onDone(`同一人物の疑いの印を付けました（相手：患者ID ${formatPatientNumber(other.patientNumber)}）。`)
        return
      }
      if (r.problem.status === 409 && r.problem.type === 'already-linked') {
        const link = r.problem.body.link as { createdBy?: { displayName?: string }; createdAt?: string } | undefined
        onDone(
          `この2人には既に同一人物の疑いの印が付いています（${link?.createdBy?.displayName ?? '職員'}が ${link?.createdAt ? formatDateTime(link.createdAt) : ''} に付けました）。`,
        )
        return
      }
      if (r.problem.errors.otherPatientId || r.problem.status === 404) {
        setOther(null)
        setFieldError('この患者IDの患者は見つかりません。番号を確かめてください。')
      } else setError(r.problem.errors.reason ?? '印を付けられませんでした。時間をおいてもう一度試してください。')
    } catch (e) {
      setError(failure(e, '印を付けられませんでした（付いたかどうか分からないときは、画面を読み直して確かめてください）'))
    } finally {
      setSending(false)
    }
  }

  const blocked = other === null ? '相手の患者IDを入れて［表示する］を押すと、印を付けられます。' : reason.trim() === '' ? '理由を入れてください。' : null

  return (
    <Dialog title="同一人物の疑いの印を付ける" onCancel={onClose} initialFocus={inputRef}>
      {suggestions.length > 0 && (
        <div>
          <p>同じカナ・生年月日の患者：</p>
          {suggestions.map((s) => (
            <button
              key={s.patientId}
              type="button"
              onClick={() => {
                setNumber(s.patientNumber)
                setOther(null)
              }}
            >
              患者ID {formatPatientNumber(s.patientNumber)}（{s.name}）を入れる
            </button>
          ))}
        </div>
      )}
      <div className="form-row">
        <label htmlFor="link-number">相手の患者ID</label>
        <input
          id="link-number"
          ref={inputRef}
          className="id-input"
          value={number}
          onChange={(e) => {
            setNumber(e.target.value)
            setOther(null)
          }}
          onKeyDown={(e) => {
            if (e.key === 'Enter' && !e.nativeEvent.isComposing) {
              e.preventDefault()
              void show()
            }
          }}
        />
        <button type="button" onClick={() => void show()}>
          表示する
        </button>
        {fieldError !== null && <span className="field-error">{fieldError}</span>}
      </div>
      {other !== null && (
        <table className="compare-table">
          <thead>
            <tr>
              <th scope="col" />
              <th scope="col">この患者</th>
              <th scope="col">相手</th>
            </tr>
          </thead>
          <tbody>
            <tr>
              <th scope="row">患者ID</th>
              <td>
                <PatientNumber value={patient.patientNumber} />
              </td>
              <td>
                <PatientNumber value={other.patientNumber} />
              </td>
            </tr>
            <tr>
              <th scope="row">氏名</th>
              <td>{patient.name}</td>
              <td>{other.name}</td>
            </tr>
            <tr>
              <th scope="row">カナ</th>
              <td>{patient.nameKana}</td>
              <td>{other.nameKana}</td>
            </tr>
            <tr>
              <th scope="row">生年月日</th>
              <td>{formatBirth(patient.birthDate, patient.age)}</td>
              <td>{formatBirth(other.birthDate, other.age)}</td>
            </tr>
            <tr>
              <th scope="row">性別</th>
              <td>{sexLabels[patient.sex]}</td>
              <td>{sexLabels[other.sex]}</td>
            </tr>
            <tr>
              <th scope="row">印</th>
              <td>{rowMarks({ hasSameKana: patient.hasSameKana, hasActiveIdentityLink: patient.identityLinks.length > 0 })}</td>
              <td>{rowMarks(other)}</td>
            </tr>
          </tbody>
        </table>
      )}
      <div className="form-row">
        <label htmlFor="link-reason">理由*</label>
        <textarea id="link-reason" value={reason} onChange={(e) => setReason(e.target.value)} />
      </div>
      <p>印を付けても、記録・受付・アレルギーなどはどちらにも移りません。</p>
      {blocked !== null && <p className="field-hint">{blocked}</p>}
      {error !== null && <Notice kind="error">{error}</Notice>}
      <div className="dialog-actions">
        <button type="button" onClick={onClose}>
          やめる
        </button>
        <span className="spacer" />
        <button type="button" className="danger" disabled={blocked !== null || sending} onClick={() => void submit()}>
          {sending ? '印を付けています…' : '印を付ける'}
        </button>
      </div>
    </Dialog>
  )
}

type RemoveProps = {
  patient: PatientDetail
  link: IdentityLink
  onClose: () => void
  onDone: (message: string) => void
}

export function RemoveLinkDialog({ patient, link, onClose, onDone }: RemoveProps) {
  const [reason, setReason] = useState('')
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const cancelRef = useRef<HTMLButtonElement>(null)
  const failure = useFailureText()
  const o = link.otherPatient

  const submit = async () => {
    if (reason.trim() === '') return
    setSending(true)
    setError(null)
    try {
      const r = await removeIdentityLink(patient.patientId, link.linkId, reason)
      if (r.ok) {
        onDone(`同一人物の疑いの印を外しました（相手：患者ID ${o ? formatPatientNumber(o.patientNumber) : ''}）。`)
        return
      }
      if (r.problem.status === 409 && r.problem.type === 'already-removed') {
        const removal = r.problem.body.removal as { removedBy?: { displayName?: string }; removedAt?: string } | undefined
        onDone(`この印は、${removal?.removedBy?.displayName ?? '職員'}が先に外しています（${removal?.removedAt ? formatDateTime(removal.removedAt) : ''}）。`)
        return
      }
      setError(r.problem.errors.reason ?? '印を外せませんでした。画面を読み直してから、もう一度試してください。')
    } catch (e) {
      setError(failure(e, '印を外せませんでした（外れたかどうか分からないときは、画面を読み直して確かめてください）'))
    } finally {
      setSending(false)
    }
  }

  // 相手の otherPatient には年齢と印がないので、両方とも年齢と「印」の行を出さない（4.8節）。
  return (
    <Dialog title="同一人物の疑いの印を外す" onCancel={onClose} initialFocus={cancelRef}>
      <table className="compare-table">
        <thead>
          <tr>
            <th scope="col" />
            <th scope="col">この患者</th>
            <th scope="col">相手</th>
          </tr>
        </thead>
        <tbody>
          <tr>
            <th scope="row">患者ID</th>
            <td>
              <PatientNumber value={patient.patientNumber} />
            </td>
            <td>{o ? <PatientNumber value={o.patientNumber} /> : '―'}</td>
          </tr>
          <tr>
            <th scope="row">氏名</th>
            <td>{patient.name}</td>
            <td>{o?.name ?? '―'}</td>
          </tr>
          <tr>
            <th scope="row">カナ</th>
            <td>{patient.nameKana}</td>
            <td>{o?.nameKana ?? '―'}</td>
          </tr>
          <tr>
            <th scope="row">生年月日</th>
            <td>{formatBirth(patient.birthDate)}</td>
            <td>{o ? formatBirth(o.birthDate) : '―'}</td>
          </tr>
          <tr>
            <th scope="row">性別</th>
            <td>{sexLabels[patient.sex]}</td>
            <td>{o ? sexLabels[o.sex] : '―'}</td>
          </tr>
        </tbody>
      </table>
      <p>
        付けた職員：{staffName(link.createdBy)}（{formatDateTime(link.createdAt)}）　付けた理由：{link.reason}
      </p>
      <div className="form-row">
        <label htmlFor="unlink-reason">外す理由*</label>
        <textarea id="unlink-reason" value={reason} onChange={(e) => setReason(e.target.value)} />
      </div>
      {reason.trim() === '' && <p className="field-hint">外す理由を入れてください。</p>}
      {error !== null && <Notice kind="error">{error}</Notice>}
      <div className="dialog-actions">
        <button type="button" ref={cancelRef} onClick={onClose}>
          やめる
        </button>
        <span className="spacer" />
        <button type="button" className="danger" disabled={reason.trim() === '' || sending} onClick={() => void submit()}>
          {sending ? '印を外しています…' : '印を外す'}
        </button>
      </div>
    </Dialog>
  )
}
