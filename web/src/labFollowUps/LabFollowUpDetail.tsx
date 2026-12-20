// LF2 結果への対応の詳細（docs/specs/lab-result-followups.md 13.4・13.6・13.8・13.9。見本 design/mocks/lf-detail.html・lf-states.html・lf-dialogs.html）。
// 開いている患者の画面。応答の先頭の patientId を開いている患者と照らし、違う応答・患者を切り替える前に頼んだ遅れた応答は出さずに捨てる（FS-1・FS-2）。
// 記録・確かめの要求の patientId は、開いている患者（FS-3）。値を出すのは訂正の前後の値の表だけで、表は応答が値を持つときだけ作る（FS-8。職種から推し量らない）。
import { useCallback, useEffect, useRef, useState } from 'react'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { Button, Dialog, DialogActions, DialogBody, DialogPatient, Notice, Panel, SelectField, StateLabel, Table, TextArea, TextField, formatDateTime, formatPatientNumber, formatTime, fromClinicInputValue, toClinicInputValue } from '../ui'
import { ackBlocked, ackCorrection, ackUnlink, getFollowUpDetail, recordAttempt, recordCompletion, type FollowUpAction, type FollowUpDetail } from './api'
import styles from './LabFollowUpDetail.module.css'
import { followUpStateText } from './state'

const RESULT_TEXT: Record<string, string> = { reached: 'つながった', not_reached: 'つながらなかった', message_left: '留守電に残した', wrong_number: '番号が違った', other: 'その他' }
const METHOD_TEXT: Record<string, string> = { phone: '電話', letter: '手紙', in_person: '来院時に直接', other: 'その他', explained_at_visit: '受診時に説明' }

type Load = { kind: 'loading' } | { kind: 'failed'; forbidden: boolean } | { kind: 'ok'; detail: FollowUpDetail }

function nowInput(): string {
  return toClinicInputValue(new Date()) ?? ''
}

function newRequestId(): string {
  return crypto.randomUUID()
}

const who = (s: { displayName: string | null } | null) => s?.displayName ?? '（不明な職員）'

function problemText(type: string, status: number): string {
  switch (type) {
    case 'lab-result-context-mismatch':
      return '画面の患者と、この指示の患者が違います。記録していません。患者を開き直してください。'
    case 'lab-followup-stopped':
    case 'lab-report-not-linked':
    case 'lab-report-link-conflict':
    case 'lab-followup-link-unlinked':
      return 'この結果の結び付けが変わりました。記録していません。読み直してください。'
    case 'lab-followup-completed':
      return 'この指示は、すでに対応済みになっています。'
    case 'lab-followup-withdrawn':
      return 'この指示は、すでに取り下げになっています。'
    case 'lab-followup-correction-unacknowledged':
      return '先に［訂正後の値を見たと記録する］を押してください。'
    case 'lab-report-not-reviewed':
      return '医師が訂正後の値を確認し直すまで、対応済みにできません。'
    case 'lab-followup-identity-suspect':
      return '検体の取り違えの疑いが消えるまで、対応済みにできません。'
    case 'lab-followup-blocked-correction-unacknowledged':
      return '先に［見たと記録する］を押してください。'
    case 'cannot-read-values':
      return '訂正後の値を見たと記録できるのは、看護師か医師です。看護師か医師に頼んでください。'
    case 'lab-report-changed-since-view':
      return '表示した後に、この結果が変わりました。記録していません。読み直してください。'
    default:
      return status === 403 ? 'この操作の権限がありません。必要なら管理者に頼んでください。' : '記録できませんでした。入力は残っています。通信を確かめて、もう一度押してください。'
  }
}

type DialogKind = 'complete' | 'correction' | 'unlink' | null

export function LabFollowUpDetail({
  patient,
  session,
  followUpId,
  accessReason = null,
  onChanged,
}: {
  patient: PatientDetail
  session: Session
  followUpId: string
  accessReason?: string | null
  /** 記録した後（指示の並びの状態を読み直すため）。 */
  onChanged?: () => void
}) {
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const round = useRef(0)
  // 知らせは、出した患者と指示に結び付けて持つ（別の患者・指示に切り替えたら出さない。lessons「画面」の #259）
  const target = `${patient.patientId}:${followUpId}`
  const [messageFor, setMessageFor] = useState<{ target: string; kind: 'done' | 'error'; text: string } | null>(null)
  const message = messageFor !== null && messageFor.target === target ? messageFor : null
  const setMessage = (m: { kind: 'done' | 'error'; text: string } | null) => setMessageFor(m === null ? null : { ...m, target })
  const [busy, setBusy] = useState(false)
  // 連絡の試みの書式（13.4 の4）。結果には既定を置かない
  const [occurredAt, setOccurredAt] = useState(nowInput)
  const [method, setMethod] = useState('phone')
  const [result, setResult] = useState('')
  const [note, setNote] = useState('')
  const [formError, setFormError] = useState<string | null>(null)
  const [dialog, setDialog] = useState<DialogKind>(null)
  const [completeMethod, setCompleteMethod] = useState('')
  const [completeAt, setCompleteAt] = useState(nowInput)
  const [dialogNote, setDialogNote] = useState('')
  const cancelRef = useRef<HTMLButtonElement>(null)
  const canRespond = session.permissions.includes('lab_result.respond')

  const read = useCallback(async () => {
    // 開いた回の印：患者・指示を切り替えた後に届いた前の応答は捨てる（FS-2）
    const mine = ++round.current
    setLoad({ kind: 'loading' })
    const r = await getFollowUpDetail(patient.patientId, followUpId, accessReason).catch(() => null)
    if (mine !== round.current) return
    if (r === null || !r.ok) {
      setLoad({ kind: 'failed', forbidden: r !== null && !r.ok && r.problem.status === 403 })
      return
    }
    // 応答の患者が開いている患者でなければ出さない（FS-1）
    if (r.value.patientId !== patient.patientId || r.value.followUpId !== followUpId) {
      setLoad({ kind: 'failed', forbidden: false })
      return
    }
    setLoad({ kind: 'ok', detail: r.value })
  }, [patient.patientId, followUpId, accessReason])

  useEffect(() => {
    const gen = round
    void (async () => {
      await read()
    })()
    return () => {
      gen.current++
    }
  }, [read])

  if (load.kind === 'loading') return <p role="status">結果への対応を読み込んでいます…</p>
  if (load.kind === 'failed')
    return (
      <Notice kind="error">
        {load.forbidden ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。' : '結果への対応を読み込めませんでした。通信を確かめて、読み直してください。'}
      </Notice>
    )

  const f = load.detail
  const open = f.state === 'pending' || f.state === 'unreached'
  const unlinked = f.linkUnlinked !== null
  const reviewPending = f.reportReviewState !== null && f.reportReviewState !== 'reviewed'
  const blocked = f.blockedCorrection
  const showValues = !f.correctionValuesWithheld && f.correctionValues.length > 0
  const closedText = f.completion ? `この結果は${f.completion.occurredAt ? formatDateTime(f.completion.occurredAt) : ''}に${METHOD_TEXT[f.completion.method ?? ''] ?? 'その他'}で伝えて対応済みにしています。伝え直しが要るかを、医師に確かめてください。` : null

  // 押せない理由（13.6。当てはまるものすべて）
  const reasons: string[] = []
  if (blocked?.identitySuspect) reasons.push('検体の取り違えの疑いが消えるまで、対応済みにできません。')
  if (reviewPending) reasons.push('医師が訂正後の値を確認し直すまで、対応済みにできません。')
  if (f.correctionMark) reasons.push(f.correctionValuesWithheld ? '看護師か医師が訂正後の値を見たと記録するまで、対応済みにできません。' : '先に［訂正後の値を見たと記録する］を押してください。')
  if (blocked && !blocked.identitySuspect && !blocked.acknowledged) reasons.push('先に［見たと記録する］を押してください。')

  const send = async (run: (requestId: string) => Promise<{ ok: boolean; problem?: { type: string; status: number } }>, done: string) => {
    if (busy) return
    setBusy(true)
    setMessage(null)
    const r = await run(newRequestId()).catch(() => null)
    setBusy(false)
    if (r === null || !r.ok) {
      setMessage({ kind: 'error', text: r?.problem ? problemText(r.problem.type, r.problem.status) : problemText('', 0) })
      return false
    }
    setDialog(null)
    setMessage({ kind: 'done', text: `${done}（${formatTime(new Date())}）。` })
    onChanged?.()
    await read()
    return true
  }

  const submitAttempt = async () => {
    if (result === '') {
      setFormError('結果を選んでください。')
      return
    }
    const at = fromClinicInputValue(occurredAt)
    if (at === null) {
      setFormError('連絡した日時の形が正しくありません。')
      return
    }
    if ((method === 'other' || result === 'other') && note.trim() === '') {
      setFormError('「その他」を選んだときは、メモを入れてください。')
      return
    }
    setFormError(null)
    const ok = await send((q) => recordAttempt(f.followUpId, patient.patientId, q, { occurredAt: at, method, result, note }), '記録しました')
    if (ok) {
      setResult('')
      setNote('')
      setOccurredAt(nowInput())
    }
  }

  const patientBox = (
    <DialogPatient name={patient.name} patientNumber={formatPatientNumber(patient.patientNumber)} birth={String((patient as { birthDate?: string }).birthDate ?? '')} sex="" />
  )

  return (
    <section className={styles.screen}>
      <div className={styles.head}>
        <h2 className={styles.title}>
          結果への対応　対象：患者ID {formatPatientNumber(patient.patientNumber)}　{patient.name}
        </h2>
        <span>{f.name}</span>
        <StateLabel kind={f.state === 'completed' ? 'confirmed' : f.state === 'withdrawn' || f.state === 'stopped_by_unlink' ? 'voided' : 'plain'}>{followUpStateText(f.state, f.linkUnlinked !== null)}</StateLabel>
      </div>
      {message && <Notice kind={message.kind}>{message.text}</Notice>}
      <div className={styles.columns}>
        <div className={styles.column}>
          <div className={styles.notices}>
            {unlinked && (
              <>
                <Notice kind="warning">この結果は、この患者のものではありませんでした。対応は続けません。</Notice>
                {f.contactedPatient === true && <Notice kind="error">この患者に、別の患者の結果を伝えた可能性があります。訂正の連絡が要るかを判断してください。</Notice>}
              </>
            )}
            {blocked?.identitySuspect && <Notice kind="error">検体の取り違えの疑いがあります。この結果を伝えないでください。医師に確かめてください。</Notice>}
            {blocked && !blocked.identitySuspect && (
              <Notice kind="warning">
                {closedText ? '伝えた後に、取り込めていない訂正が分かりました。' : '検査会社の訂正が届きましたが、取り込めていません。'}
                {f.correctionValuesWithheld ? '医師のメモのほかに、値を伝えないでください。' : '表の値は訂正の前の値です。'}
                {blocked.acknowledged && '（見たと記録済み）'}
              </Notice>
            )}
            {f.correctionMark && (
              <Notice kind="warning">
                {closedText && open === false ? '伝えた後に、結果が訂正されました。' : ''}
                結果が訂正されました（{formatDateTime(f.correctionMark.importedAt)}。変わった項目：{f.correctionMark.changedItemNames.join('・')}）。
                {f.correctionValuesWithheld
                  ? '訂正後の値は、医事職員の画面には出ません。看護師か医師に、訂正後の値を見たと記録するよう頼んでください。'
                  : '訂正の前の値を伝えていないか確かめてください。'}
                {closedText && !open && closedText}
              </Notice>
            )}
            {f.correctionMark && f.correctionValuesWithheld && <p>医師が指示を取り下げて、指示し直すこともあります。</p>}
            {reviewPending && <Notice kind="warning">医師が訂正後の値をまだ確認していません。確認し直すまで、対応済みにできません。連絡の試みは記録できます。</Notice>}
          </div>
          <Panel title="指示">
            <dl className={styles.facts}>
              <dt>種類</dt>
              <dd>{f.name}</dd>
              <dt>メモ</dt>
              <dd>{f.memo ?? '（メモなし）'}</dd>
              <dt>指示</dt>
              <dd>
                {who(f.instructedBy)} {formatDateTime(f.instructedAt)}
              </dd>
              <dt>結果</dt>
              <dd>
                {f.collectedOn ? `採取日 ${f.collectedOn}` : ''} {f.sourceName ?? ''} {f.itemNames ?? ''}
              </dd>
              {f.withdrawal && (
                <>
                  <dt>取り下げ</dt>
                  <dd>理由：{f.withdrawal.reason ?? ''}</dd>
                </>
              )}
              {f.linkUnlinked && (
                <>
                  <dt>結び付けの取消</dt>
                  <dd>
                    {f.linkUnlinked.unlinkedAt ? formatDateTime(f.linkUnlinked.unlinkedAt) : ''} {who(f.linkUnlinked.unlinkedBy)} 理由：{f.linkUnlinked.reason ?? ''}
                  </dd>
                </>
              )}
            </dl>
          </Panel>
          {showValues && (
            <Panel title="訂正の前後の値">
              <Table
                caption="訂正の前後の値"
                captionHidden
                rowKey={(v) => v.resultId}
                rowLabel={(v) => v.itemName}
                emptyText="訂正で変わった値はありません。"
                rows={[...f.correctionValues]}
                columns={[
                  { key: 'item', header: '項目', cell: (v) => v.itemName },
                  { key: 'before', header: '指示のときの値', cell: (v) => v.beforeValue ?? '―', numeric: true },
                  { key: 'after', header: '今の値', cell: (v) => <span className={styles.changed}>{v.afterValue}</span>, numeric: true },
                  { key: 'unit', header: '単位', cell: (v) => v.unit },
                ]}
              />
            </Panel>
          )}
          <Panel title="対応の記録">
            {f.actions.length === 0 ? <p>対応の記録はありません。</p> : <Records actions={f.actions} />}
          </Panel>
        </div>
        <div className={[styles.column, styles.side].join(' ')}>
          {open && canRespond && (
            <Panel title="連絡の試みを記録する">
              <div className={styles.form}>
                <TextField label="連絡した日時" type="datetime-local" value={occurredAt} onChange={(e) => setOccurredAt(e.target.value)} hint="例：2026-12-17 13:15" />
                <SelectField label="方法" value={method} onChange={(e) => setMethod(e.target.value)}>
                  <option value="phone">電話</option>
                  <option value="letter">手紙</option>
                  <option value="in_person">来院時に直接</option>
                  <option value="other">その他</option>
                </SelectField>
                <SelectField label="結果" value={result} onChange={(e) => setResult(e.target.value)} error={formError}>
                  <option value="">選んでください</option>
                  {Object.entries(RESULT_TEXT).map(([value, text]) => (
                    <option key={value} value={value}>
                      {text}
                    </option>
                  ))}
                </SelectField>
                <TextArea label="メモ" value={note} onChange={(e) => setNote(e.target.value)} hint="任意。「その他」を選んだときは必須" maxLength={500} />
                <div>
                  <Button onClick={() => void submitAttempt()} busy={busy} busyText="記録しています…">
                    連絡の試みを記録する
                  </Button>
                </div>
              </div>
            </Panel>
          )}
          {open && canRespond && (
            <Panel title="伝え終えたとき">
              <div className={styles.form}>
                <div>
                  <Button variant="heavy" disabled={reasons.length > 0} onClick={() => setDialog('complete')}>
                    対応済みにする
                  </Button>
                </div>
                {reasons.length > 0 && (
                  <ul className={styles.reasons}>
                    {reasons.map((text) => (
                      <li key={text}>{text}</li>
                    ))}
                  </ul>
                )}
              </div>
            </Panel>
          )}
          {!unlinked && canRespond && (f.correctionMark || (blocked && !blocked.acknowledged)) && (
            <Panel title="確かめ">
              <div className={styles.row}>
                {f.correctionMark && !f.correctionValuesWithheld && <Button onClick={() => setDialog('correction')}>訂正後の値を見たと記録する</Button>}
                {blocked && !blocked.acknowledged && blocked.rejectionId && (
                  <Button onClick={() => void send((q) => ackBlocked(f.followUpId, patient.patientId, q, blocked.rejectionId!), '見たと記録しました')}>見たと記録する</Button>
                )}
              </div>
            </Panel>
          )}
          {unlinked && canRespond && !f.unlinkAcked && (
            <Panel title="取消の知らせ">
              <Button onClick={() => setDialog('unlink')}>確かめたと記録する</Button>
            </Panel>
          )}
        </div>
      </div>

      {dialog === 'complete' && (
        <Dialog title="対応済みにする" onCancel={() => setDialog(null)} initialFocus={cancelRef}>
          {patientBox}
          <DialogBody label="対応済みにする内容">
            <p>
              {f.name}　{f.memo ?? '（メモなし）'}　指示 {who(f.instructedBy)}　連絡の試み {f.attemptCount}回
            </p>
            <SelectField label="伝えた方法" value={completeMethod} onChange={(e) => setCompleteMethod(e.target.value)}>
              <option value="">選んでください</option>
              <option value="phone">電話</option>
              <option value="letter">手紙</option>
              <option value="in_person">来院時に直接</option>
              <option value="other">その他</option>
            </SelectField>
            <TextField label="伝えた日時" type="datetime-local" value={completeAt} onChange={(e) => setCompleteAt(e.target.value)} />
            <TextArea label="メモ" value={dialogNote} onChange={(e) => setDialogNote(e.target.value)} maxLength={500} />
            <p>対応済みにします。伝え終えた記録として残り、対応待ちの一覧から消えます。間違えて記録したときは、誤記の印で戻せます。</p>
          </DialogBody>
          <DialogActions
            cancel={
              <Button ref={cancelRef} onClick={() => setDialog(null)}>
                やめる
              </Button>
            }
            action={
              <Button
                variant="heavy"
                busy={busy}
                busyText="対応済みにしています…"
                disabled={completeMethod === ''}
                disabledReason="伝えた方法を選んでください。"
                onClick={() =>
                  void send((q) => recordCompletion(f.followUpId, patient.patientId, q, fromClinicInputValue(completeAt) ?? new Date().toISOString(), completeMethod, dialogNote), '対応済みにしました')
                }
              >
                対応済みにする
              </Button>
            }
          />
        </Dialog>
      )}
      {dialog === 'correction' && f.correctionMark && (
        <Dialog title="訂正後の値を見たと記録する" onCancel={() => setDialog(null)} initialFocus={cancelRef}>
          {patientBox}
          <DialogBody label="訂正の前後の値">
            <ul>
              {f.correctionValues.map((v) => (
                <li key={v.resultId}>
                  {v.itemName}：{v.beforeValue ?? '―'} → {v.afterValue} {v.unit}
                </li>
              ))}
            </ul>
            <p>記録すると、『結果が訂正された』の印が消えます。元に戻せません。</p>
          </DialogBody>
          <DialogActions
            cancel={
              <Button ref={cancelRef} onClick={() => setDialog(null)}>
                やめる
              </Button>
            }
            action={
              <Button
                variant="heavy"
                busy={busy}
                busyText="記録しています…"
                onClick={() =>
                  void send((q) => ackCorrection(f.followUpId, patient.patientId, q, f.correctionMark!.correctionId, f.correctionValues.map((v) => v.resultId)), '記録しました')
                }
              >
                訂正後の値を見たと記録する
              </Button>
            }
          />
        </Dialog>
      )}
      {dialog === 'unlink' && (
        <Dialog title="取消の知らせを確かめたと記録する" onCancel={() => setDialog(null)} initialFocus={cancelRef}>
          {patientBox}
          <DialogBody label="取消の知らせ">
            <p>訂正の連絡が要るかを判断してから記録してください。</p>
            <TextArea label="メモ" value={dialogNote} onChange={(e) => setDialogNote(e.target.value)} maxLength={500} />
          </DialogBody>
          <DialogActions
            cancel={
              <Button ref={cancelRef} onClick={() => setDialog(null)}>
                やめる
              </Button>
            }
            action={
              <Button variant="heavy" busy={busy} busyText="記録しています…" onClick={() => void send((q) => ackUnlink(f.followUpId, patient.patientId, q, dialogNote), '記録しました')}>
                確かめたと記録する
              </Button>
            }
          />
        </Dialog>
      )}
    </section>
  )
}

function Records({ actions }: { actions: readonly FollowUpAction[] }) {
  return (
    <ul className={styles.records}>
      {actions.map((a) => (
        <li key={a.actionId}>
          <span className={a.retraction ? styles.retracted : undefined}>
            {a.occurredAt ? formatDateTime(a.occurredAt) : ''} {METHOD_TEXT[a.method ?? ''] ?? ''} {a.entryKind === 'completion' ? '対応済み' : (RESULT_TEXT[a.result ?? ''] ?? '')} {who(a.recordedBy)}
            {a.note ? `　${a.note}` : ''}
          </span>
          {a.retraction && (
            <span>
              　誤記の印：{a.retraction.note ?? ''}（{who(a.retraction.recordedBy)} {a.retraction.recordedAt ? formatDateTime(a.retraction.recordedAt) : ''}）
            </span>
          )}
        </li>
      ))}
    </ul>
  )
}
