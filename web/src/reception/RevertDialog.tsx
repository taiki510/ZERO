// 状態を戻す窓（docs/specs/reception-list-remaining.md 14.7。見本 design/mocks/rl-revert.html）。重い操作の確かめ（UI-5-1〜5-7）。
// 窓の対象（受付ID・患者ID・戻す前と後の状態・遷移の番号）は、押したときの行の値で固定し、自動の反映で差し替えない（3.6）。
// 開くと1件の受付の口を読み、この受付に残るもの（openWork）を出す。読んだ応答は、頼んだときの「開いた回」の印・受付ID・患者IDが
// 今の窓と合うときだけ当てる（HZ-158・HZ-162。lessons「画面」の「非同期の応答を正しい患者に当てるか」）。
import { useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { NetworkError } from '../patients/api'
import { PatientsEnvContext, useFailureText } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, Notice, PatientNumber } from '../ui'
import { fetchEncounter, revertEncounterStatus, type EncounterRow, type EncounterStatus, type OpenWorkItem, type StatusLabels } from './api'
import { formatTime, visitKindLabels } from './format'
import styles from './RevertDialog.module.css'
import { openWorkCleanup as cleanupText, openWorkKindName, openWorkStateNames as stateNames } from './revertText'

const REASON_MAX = 200

/**
 * 窓の対象（受付一覧の行か、診察画面の受付と帯2の患者から作る。14.6・14.8）。患者の識別と受付の行、戻す先と遷移の番号。
 */
export type RevertTarget = Pick<
  EncounterRow,
  'encounterId' | 'patientId' | 'status' | 'statusSequence' | 'revert' | 'name' | 'nameKana' | 'patientNumber' | 'birthDate' | 'age' | 'sex' | 'acceptedAt' | 'department' | 'attendingPhysician' | 'visitKind'
>

type Props = {
  /** 押したときの行（窓の対象。開いている間は差し替えない）。 */
  row: RevertTarget
  labels: StatusLabels
  /** やめた・閉じた。reloadList が true なら一覧を読み直す。 */
  onClose: (reloadList: boolean) => void
  /** 戻した。 */
  onDone: (result: { revertedAt: string; from: EncounterStatus; to: EncounterStatus; openWork: readonly OpenWorkItem[] }) => void
}

type Work = { kind: 'loading' } | { kind: 'ok'; items: readonly OpenWorkItem[] } | { kind: 'failed' }

export function RevertDialog({ row, labels, onClose, onDone }: Props) {
  // 窓の対象は押したときの値で固定する（3.6）
  const [target] = useState(() => {
    if (row.revert === null || row.statusSequence === null) throw new Error('戻せない行で窓を開きました')
    return { encounterId: row.encounterId, patientId: row.patientId, from: row.status, to: row.revert.to, sequence: row.statusSequence }
  })
  const [requestId] = useState(() => crypto.randomUUID())
  const [work, setWork] = useState<Work>({ kind: 'loading' })
  const [reason, setReason] = useState('')
  const [sending, setSending] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [fieldError, setFieldError] = useState<string | null>(null)
  /** 戻せないと決まった（別の職員が先に変えた、など）。［閉じる］だけを出す。 */
  const [final, setFinal] = useState<{ text: string; kind: 'warning' | 'error' } | null>(null)
  /** 読む求めの番号（［読み直す］で進める）。開いた回の印は、効果ごとの live の旗（閉じた・読み直した回の応答は当てない）。 */
  const [readRequest, setReadRequest] = useState(0)
  const reasonRef = useRef<HTMLTextAreaElement>(null)
  const env = useContext(PatientsEnvContext)
  const failureText = useFailureText()
  const trimmed = reason.trim()
  const tooLong = trimmed.length > REASON_MAX
  const label = (s: EncounterStatus) => labels[s]
  /** 効果の中で読む値（表示名・知らせの口）。自動の反映で表示名が新しくなっても、読み直しをやり直さない。 */
  const latest = useRef({ labels, env })
  useEffect(() => {
    latest.current = { labels, env }
  }, [labels, env])

  useEffect(() => {
    // この回の印。窓を閉じた（部品が消えた）・［読み直す］を押した後は偽になり、この回の応答は成功でも失敗でも当てない（14.7 の1）
    let live = true
    fetchEncounter(target.encounterId)
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setWork({ kind: 'failed' })
          return
        }
        const d = r.value
        if (d.encounterId !== target.encounterId) return // 別の受付への応答は捨てる
        if (d.patientId !== target.patientId) {
          // 同じ受付なのに患者が違う：取り違えの後なので、黙って読み直さない（14.7）
          setFinal({ text: 'この受付の内容を正しく読めませんでした。戻していません。一覧を読み直してから、もう一度選んでください。', kind: 'error' })
          return
        }
        if (d.statusSequence !== target.sequence || d.revert?.to !== target.to) {
          setFinal({ text: `別の職員が先にこの受付の状態を変えました（今は「${latest.current.labels[d.status]}」）。戻していません。`, kind: 'warning' })
          return
        }
        if (d.openWork === null) {
          setWork({ kind: 'failed' })
          return
        }
        setWork({ kind: 'ok', items: d.openWork })
      })
      .catch((e: unknown) => {
        if (!live) return
        if (e instanceof UnauthorizedError) {
          latest.current.env.onUnauthorized()
          return
        }
        setWork({ kind: 'failed' })
      })
    return () => {
      live = false
    }
  }, [readRequest, target])

  const ready = work.kind === 'ok'
  const canSend = ready && !sending && trimmed !== '' && !tooLong && final === null

  const submit = async () => {
    if (!canSend) return
    setSending(true)
    setError(null)
    setFieldError(null)
    try {
      const r = await revertEncounterStatus(target.encounterId, {
        requestId,
        patientId: target.patientId,
        fromStatus: target.from,
        toStatus: target.to,
        expectedSequence: target.sequence,
        reason: trimmed,
      })
      if (r.ok) {
        onDone({ revertedAt: r.value.revertedAt, from: target.from, to: target.to, openWork: r.value.openWork })
        return
      }
      const p = r.problem
      const now = typeof p.body.status === 'string' && p.body.status in labels ? labels[p.body.status as EncounterStatus] : null
      if (p.status === 409 && (p.type === 'encounter-status-changed' || p.type === 'revert-target-changed')) {
        setFinal({ text: `別の職員が先にこの受付の状態を変えました（今は「${now ?? '別の状態'}」）。戻していません。`, kind: 'warning' })
      } else if (p.status === 409 && p.type === 'revert-not-allowed') {
        setFinal({ text: `この受付は一度「${label('examination_finished')}」になったため、「${label('in_examination')}」より前には戻せません。`, kind: 'error' })
      } else if (p.status === 409 && p.type === 'revert-blocked-by-billing') {
        setFinal({ text: '会計連携で送信などが始まったため、戻せません。直すときは、記録・処方の訂正と、会計連携の訂正の送信で行います。', kind: 'error' })
      } else if (p.status === 409 && p.type === 'revert-not-today') {
        setFinal({ text: '前の日の受付は戻せません（戻せるのは今日の受付だけです）。', kind: 'error' })
      } else if (p.status === 409 && p.type === 'record-context-mismatch') {
        setFinal({ text: '一覧の内容が古くなっています。戻していません。一覧を読み直してから、もう一度選んでください。', kind: 'error' })
      } else if (p.status === 404) {
        setFinal({ text: 'この受付が見つかりませんでした。一覧を読み直してください。', kind: 'error' })
      } else if (p.status === 403) {
        setError(`この操作の権限がありません。「${label('examination_finished')}」から戻すのは医師だけです。`)
      } else if (p.status === 400) {
        setFieldError(p.errors.reason ?? '理由を確かめてください。')
      } else {
        setError(retryText)
      }
    } catch (e) {
      const text = failureText(e, '戻せたかどうか確かめられませんでした')
      if (text !== '') setError(e instanceof NetworkError ? retryText : text)
    } finally {
      setSending(false)
    }
  }

  const cannot = final !== null ? null : work.kind !== 'ok' ? 'この受付に残るものを読み込めていないため、まだ戻せません' : trimmed === '' ? '理由を入れると［状態を戻す］を押せます' : null

  return (
    <Dialog title="受付の状態を戻す" onCancel={() => onClose(final !== null)} initialFocus={reasonRef}>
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
      <DialogBody label="戻す内容">
        <p className={styles.change}>
          受付の状態を「<strong>{label(target.from)}</strong>」から「<strong>{label(target.to)}</strong>」に戻します。
        </p>
        <p>戻したことは、戻した職員・時刻・理由とともに残ります。</p>
        <h3 className={styles.heading}>この受付に残るもの（戻しても消えません）</h3>
        {work.kind === 'loading' && final === null && <p role="status">この受付に残るものを読み込んでいます…</p>}
        {work.kind === 'failed' && final === null && (
          <div className={styles.failed}>
            <Notice kind="error">この受付に残るものを読み込めませんでした（残っていないのではありません）。［読み直す］を押してください。</Notice>
            <Button
              onClick={() => {
                setWork({ kind: 'loading' })
                setReadRequest((n) => n + 1)
              }}
            >
              読み直す
            </Button>
          </div>
        )}
        {work.kind === 'ok' && final === null && work.items.length === 0 && <p>この受付に残る記録・指示・予診はありません。</p>}
        {work.kind === 'ok' && final === null && work.items.length > 0 && (
          <>
            <table className={styles.table}>
              <thead>
                <tr>
                  <th scope="col">種類</th>
                  <th scope="col">状態</th>
                  <th scope="col">件数</th>
                  <th scope="col">片付けるときの画面</th>
                </tr>
              </thead>
              <tbody>
                {work.items.map((i) => (
                  <tr key={`${i.kind}|${i.state}`}>
                    <td>{openWorkKindName(i.kind)}</td>
                    <td>{stateNames[i.state]}</td>
                    <td>{i.count}</td>
                    <td>{cleanupText(i)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <p>別の患者のものなら、状態を戻した後に、それぞれの画面で取消・破棄してください。</p>
          </>
        )}
        {target.from === 'examination_finished' && (
          <Notice kind="info">
            戻すと、処方・検査の指示を足せます。もう一度「{label('examination_finished')}」にするのは、記録の確定（訂正か新しい記録）だけです。処方の確定だけでは「{label('in_examination')}」のままで、会計連携に送れません。
          </Notice>
        )}
        {final === null && (
          <div className={styles.reason}>
            <label htmlFor="revert-reason">戻す理由*（{REASON_MAX}文字まで）</label>
            <textarea
              id="revert-reason"
              ref={reasonRef}
              rows={2}
              value={reason}
              disabled={sending}
              aria-describedby="revert-reason-hint"
              onChange={(e) => setReason(e.target.value)}
              onKeyDown={(e) => {
                // 理由の欄の Enter では送らない（UI-5-4。日本語入力の確定の Enter も。UI-7-8）
                if (e.key === 'Enter') e.preventDefault()
              }}
            />
            <p id="revert-reason-hint" className={styles.hint}>
              {trimmed === '' ? '例：別の患者の受付で［診察を始める］を押した' : tooLong ? `理由は${REASON_MAX}文字以内で入れてください（いま ${trimmed.length}文字）` : `${trimmed.length}／${REASON_MAX}文字`}
            </p>
            {fieldError !== null && <p className={styles.fieldError}>{fieldError}</p>}
          </div>
        )}
        {final !== null && <Notice kind={final.kind}>{final.text}</Notice>}
        {error !== null && <Notice kind="error">{error}</Notice>}
      </DialogBody>
      {cannot !== null && <DialogCannot>{cannot}</DialogCannot>}
      {final !== null ? (
        <DialogActions cancel={null} action={<Button onClick={() => onClose(true)}>閉じる</Button>} />
      ) : (
        <DialogActions
          cancel={
            <Button onClick={() => onClose(false)} disabled={sending}>
              やめる
            </Button>
          }
          action={
            <Button variant="heavy" disabled={!canSend} onClick={() => void submit()}>
              {sending ? '戻しています…' : '状態を戻す'}
            </Button>
          }
        />
      )}
    </Dialog>
  )
}

const retryText = '戻せたかどうか確かめられませんでした。理由は残っています。通信を確かめて、もう一度［状態を戻す］を押してください（同じ内容で送り直しても、二重にはなりません）。'
