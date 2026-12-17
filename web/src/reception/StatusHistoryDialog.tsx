// 受付の状態の履歴の窓（docs/specs/reception-list-remaining.md 14.10。読むだけ）。選んだ行の帯の下の行の［状態の履歴を見る］から開く。
// 応答の受付ID・患者IDが窓の対象と合うときだけ出す（取り違えの後に、別の受付の履歴を出さない。14.7 と同じ考え）。
import { useContext, useEffect, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, Notice, PatientNumber } from '../ui'
import { fetchStatusHistory, type EncounterRow, type StatusLabels, type StatusTransition } from './api'
import { formatTime, visitKindLabels } from './format'
import styles from './RevertDialog.module.css'

const causeNames: Record<string, string> = {
  accepted: '受付',
  preinterview_recorded: '予診の記録',
  examination_started: '診察の開始',
  record_finalized: '記録の確定',
  billing_submitted: '会計連携への送信',
  settlement_confirmed: '会計済みにした',
  cancelled: '取消',
  manual_revert: '状態を戻した', // 14.10 の言葉
}

type Load = { kind: 'loading' } | { kind: 'ok'; transitions: readonly StatusTransition[]; labels: StatusLabels | null } | { kind: 'failed'; text: string }

type Props = { row: EncounterRow; labels: StatusLabels; onClose: () => void }

export function StatusHistoryDialog({ row, labels, onClose }: Props) {
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const env = useContext(PatientsEnvContext)

  useEffect(() => {
    let live = true
    fetchStatusHistory(row.encounterId)
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setLoad({ kind: 'failed', text: '状態の履歴を読み込めませんでした。時間をおいて、開き直してください。' })
          return
        }
        if (r.value.encounterId !== row.encounterId || r.value.patientId !== row.patientId) {
          setLoad({ kind: 'failed', text: 'この受付の内容を正しく読めませんでした。一覧を読み直してから、もう一度選んでください。' })
          return
        }
        setLoad({ kind: 'ok', transitions: r.value.transitions, labels: r.value.statusLabels })
      })
      .catch((e: unknown) => {
        if (!live) return
        if (e instanceof UnauthorizedError) {
          env.onUnauthorized()
          return
        }
        setLoad({ kind: 'failed', text: '状態の履歴を読み込めませんでした。通信を確かめて、開き直してください。' })
      })
    return () => {
      live = false
    }
    // 読むのは開いたときの1回だけ（閲覧の記録が残る口。自動の反映で一覧の表示名が新しくなっても読み直さない）
  }, [row.encounterId, row.patientId, env])
  const shown = load.kind === 'ok' ? (load.labels ?? labels) : labels

  return (
    <Dialog title="受付の状態の履歴" onCancel={onClose} focusTitle>
      <DialogPatient
        label="対象の患者："
        name={row.name}
        nameKana={row.nameKana}
        patientNumber={<PatientNumber value={row.patientNumber} />}
        birth={formatBirth(row.birthDate, row.age)}
        sex={sexLabels[row.sex]}
      />
      <DialogContext>
        本日 {formatTime(row.acceptedAt)} 受付　{row.department.name}　担当 {row.attendingPhysician.displayName ?? '（名前のない職員）'}　{visitKindLabels[row.visitKind]}
      </DialogContext>
      <DialogBody label="状態の履歴">
        {load.kind === 'loading' && <p role="status">状態の履歴を読み込んでいます…</p>}
        {load.kind === 'failed' && <Notice kind="error">{load.text}</Notice>}
        {load.kind === 'ok' && (
          <table className={styles.table}>
            <thead>
              <tr>
                <th scope="col">時刻</th>
                <th scope="col">変わる前 → 変わった後</th>
                <th scope="col">きっかけ</th>
                <th scope="col">職員</th>
                <th scope="col">理由</th>
              </tr>
            </thead>
            <tbody>
              {load.transitions.map((t) => (
                <tr key={t.sequence}>
                  <td>{formatTime(t.changedAt)}</td>
                  <td>{t.fromStatus === null ? `（なし）→ ${shown[t.toStatus]}` : `${shown[t.fromStatus]} → ${shown[t.toStatus]}`}</td>
                  <td>{causeNames[t.cause] ?? `その他（${t.cause}）`}</td>
                  <td>{t.changedBy === null ? '自動' : (t.changedBy.displayName ?? '（名前のない職員）')}</td>
                  <td>{t.reason ?? ''}</td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </DialogBody>
      <DialogActions cancel={null} action={<Button onClick={onClose}>閉じる</Button>} />
    </Dialog>
  )
}
