// 画面F：同一人物の疑いの印を付ける／外す（docs/specs/patients-ui.md 4.8節。REQ-209 の1・6・7）。
// このダイアログが重い操作の確かめを兼ねる（両方の患者と理由を出す）。もう1枚は重ねない（UI-5-8）。
// 送って応答を待つ間は、理由を変えられず、閉じられない（待つ間に書いたものが、記録された後に知らせなしに消えないように。UI-5-10 の(3)、#1492）。
// 相手の患者IDは変えられる（次の相手を先に探せる。送ったものとの取り違えは lookup の番号で防ぐ。#1484）。
import { useEffect, useRef, useState } from 'react'
import { addIdentityLink, removeIdentityLink, searchPatients, staffName, type IdentityLink, type IdentityRow, type PatientDetail } from './api'
import { formatBirth, formatDateTime, formatPatientNumber, normalizePatientNumberInput, sexLabels } from './format'
import { rowMarks, useFailureText } from './env'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogPatient, Notice, PatientNumber, TextArea, TextField } from '../ui'
import styles from './PatientScreen.module.css'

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
  /** 相手の表示の求めの番号。欄を変えるか、もう一度［表示する］を押すと進む（前の番号の答えを、今の番号の答えとして出さない。#1484） */
  const lookup = useRef(0)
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

  /** 相手の患者IDを変える（打つ・候補のボタン）。前の番号の相手と答えを消し、これから届く前の番号の応答も捨てる（patients-ui.md 4.8）。 */
  const changeNumber = (value: string) => {
    lookup.current += 1
    setNumber(value)
    setOther(null)
    setFieldError(null)
  }

  const show = async () => {
    const mine = ++lookup.current
    setOther(null)
    setError(null)
    const n = normalizePatientNumberInput(number)
    if (n === null) {
      setFieldError('患者IDは数字で入れてください')
      return
    }
    try {
      const r = await searchPatients({ patientNumber: n })
      if (mine !== lookup.current) return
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
      const text = failure(e, '表示できませんでした')
      if (mine === lookup.current) setFieldError(text)
    }
  }

  const submit = async () => {
    if (other === null || reason.trim() === '') return
    const mine = lookup.current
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
          `この2人には既に同一人物の疑いの印が付いています（${link?.createdBy?.displayName ?? '職員'}が ${link?.createdAt ? formatDateTime(link.createdAt) : ''} に付けました）。いま送った理由は記録していません。`,
        )
        return
      }
      if (r.problem.errors.otherPatientId || r.problem.status === 404) {
        // 送る間に番号を打ち直していれば、欄の番号の答えと読まれない形で出す
        if (mine !== lookup.current) {
          setError(`患者ID ${formatPatientNumber(other.patientNumber)} の患者は見つかりません。印は付けていません。`)
          return
        }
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
    <Dialog title="同一人物の疑いの印を付ける" onCancel={sending ? undefined : onClose} initialFocus={inputRef}>
      <DialogPatient name={patient.name} nameKana={patient.nameKana} patientNumber={formatPatientNumber(patient.patientNumber)} birth={formatBirth(patient.birthDate, patient.age)} sex={sexLabels[patient.sex]} label="この患者" />
      <DialogBody label="相手の患者と理由">
        {suggestions.length > 0 && (
          <div>
            <p>同じカナ・生年月日の患者：</p>
            <div className={styles.actions}>
              {suggestions.map((s) => (
                <Button
                  key={s.patientId}
                  onClick={() => changeNumber(s.patientNumber)}
                >
                  患者ID {formatPatientNumber(s.patientNumber)}（{s.name}）を入れる
                </Button>
              ))}
            </div>
          </div>
        )}
        <div className={styles.lookup}>
          <TextField
            label="相手の患者ID"
            numeric
            size={10}
            ref={inputRef}
            value={number}
            error={fieldError}
            onChange={(e) => changeNumber(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === 'Enter' && !e.nativeEvent.isComposing) {
                e.preventDefault()
                void show()
              }
            }}
          />
          <span className={styles.lookupButton}>
            <Button onClick={() => void show()}>表示する</Button>
          </span>
        </div>
        {other !== null && (
          <table className={styles.table}>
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
        <TextArea label="理由*" fill value={reason} readOnly={sending} onChange={(e) => setReason(e.target.value)} />
        <p>印を付けても、記録・受付・アレルギーなどはどちらにも移りません。</p>
      </DialogBody>
      {error !== null && <Notice kind="error">{error}</Notice>}
      {blocked !== null && <DialogCannot>{blocked}</DialogCannot>}
      <DialogActions
        cancel={
          <Button disabled={sending} onClick={onClose}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" disabled={blocked !== null} busy={sending} busyText="印を付けています…" onClick={() => void submit()}>
            印を付ける
          </Button>
        }
      />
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
        onDone(`この印は、${removal?.removedBy?.displayName ?? '職員'}が先に外しています（${removal?.removedAt ? formatDateTime(removal.removedAt) : ''}）。いま送った理由は記録していません。`)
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
    <Dialog title="同一人物の疑いの印を外す" onCancel={sending ? undefined : onClose} initialFocus={cancelRef}>
      <DialogPatient name={patient.name} nameKana={patient.nameKana} patientNumber={formatPatientNumber(patient.patientNumber)} birth={formatBirth(patient.birthDate, patient.age)} sex={sexLabels[patient.sex]} label="この患者" />
      <DialogBody label="印の2人と理由">
        <table className={styles.table}>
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
        <TextArea label="外す理由*" fill value={reason} readOnly={sending} onChange={(e) => setReason(e.target.value)} />
      </DialogBody>
      {error !== null && <Notice kind="error">{error}</Notice>}
      {reason.trim() === '' && <DialogCannot>外す理由を入れてください。</DialogCannot>}
      <DialogActions
        cancel={
          <Button ref={cancelRef} disabled={sending} onClick={onClose}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" disabled={reason.trim() === ''} busy={sending} busyText="印を外しています…" onClick={() => void submit()}>
            印を外す
          </Button>
        }
      />
    </Dialog>
  )
}
