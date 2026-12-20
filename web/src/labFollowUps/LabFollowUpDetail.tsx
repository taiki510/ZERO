// LF2 結果への対応の詳細（docs/specs/lab-result-followups.md 13.4・13.6・13.8・13.9。見本 design/mocks/lf-detail.html・lf-states.html・lf-dialogs.html）。
// 開いている患者の画面。応答の先頭の patientId を開いている患者と照らし、違う応答・患者を切り替える前に頼んだ遅れた応答は出さずに捨てる（FS-1・FS-2）。
// 記録・確かめの要求の patientId は、開いている患者（FS-3）。値を出すのは訂正の前後の値の表だけで、表は応答が値を持つときだけ作る（FS-8。職種から推し量らない）。
// 確かめの窓を開いた後に内容が変わった（別の職員が先に閉じた・訂正が届いた・結び付けが取り消された）ときの 409 は、窓の中で知らせ、
// 詳細を読み直して、読み直した内容で確かめ直させる（13.8 の最後の項目・13.9 の「同時に別の人が変えた」。UI-5-2。PR #940 の動作確認の必須1）。
import { useCallback, useEffect, useRef, useState } from 'react'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContext,
  DialogPatient,
  Mark,
  Notice,
  Panel,
  SelectField,
  StateLabel,
  Table,
  TextArea,
  TextField,
  formatDateTime,
  formatPatientNumber,
  formatTime,
  fromClinicInputValue,
  toClinicInputValue,
} from '../ui'
import { ackBlocked, ackCorrection, ackUnlink, getFollowUpDetail, recordAttempt, recordCompletion, recordRetraction, type FollowUpAction, type FollowUpDetail } from './api'
import styles from './LabFollowUpDetail.module.css'
import { followUpStateText } from './state'

const RESULT_TEXT: Record<string, string> = { reached: 'つながった', not_reached: 'つながらなかった', message_left: '留守電に残した', wrong_number: '番号が違った', other: 'その他' }
const METHOD_TEXT: Record<string, string> = { phone: '電話', letter: '手紙', in_person: '来院時に直接', other: 'その他', explained_at_visit: '受診時に説明' }
const REVIEW_TEXT: Record<string, string> = { reviewed: '確認済み', pending: '未確認', 'pending-corrected': '未確認（訂正あり）' }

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
      return 'この指示は、すでに対応済みになっています。記録していません。'
    case 'lab-followup-withdrawn':
      return 'この指示は、すでに取り下げになっています。記録していません。'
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
      return '表示した後に、この結果が変わりました。記録していません。最新の内容で確かめ直してください。'
    case 'already-retracted':
      return 'この記録には、すでに誤記の印があります。記録していません。'
    default:
      return status === 403 ? 'この操作の権限がありません。必要なら管理者に頼んでください。' : '記録できませんでした。入力は残っています。通信を確かめて、もう一度押してください。'
  }
}

/** 打ち消されていない完了（読み直した詳細から「誰が先に閉じたか」を出す。13.9）。 */
const liveCompletion = (d: FollowUpDetail) => d.actions.find((a) => a.entryKind === 'completion' && a.retraction === null) ?? null

/** 窓を開いた後に別の職員が先に変えた 409 の文（13.9）。読み直した詳細から、誰が・いつを出す。 */
function staleText(type: string, status: number, fresh: FollowUpDetail | null): string {
  if (type === 'lab-followup-completed' && fresh !== null) {
    const done = liveCompletion(fresh)
    if (done !== null) return `${who(done.recordedBy)}が先に対応済みにしました（${done.recordedAt ? formatTime(new Date(done.recordedAt)) : '時刻不明'}）。記録はしていません。`
  }
  return problemText(type, status)
}

type DialogKind = { kind: 'complete' } | { kind: 'correction' } | { kind: 'unlink' } | { kind: 'retract'; actionId: string }

/** 窓の中の知らせ（13.8 の最後の項目）。stale は「内容が変わったので読み直して確かめ直す」形。 */
type DialogProblem = { text: string; stale: boolean }

/** 409 のうち、窓を開いた後に指示・結果が変わったことを表すもの（読み直して確かめ直させる）。 */
const STALE_TYPES = new Set([
  'lab-followup-completed',
  'lab-followup-withdrawn',
  'lab-followup-stopped',
  'lab-followup-link-unlinked',
  'lab-report-not-linked',
  'lab-report-link-conflict',
  'lab-report-changed-since-view',
  'lab-followup-correction-unacknowledged',
  'lab-report-not-reviewed',
  'lab-followup-identity-suspect',
  'lab-followup-blocked-correction-unacknowledged',
  'already-retracted',
])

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
  const [messageFor, setMessageFor] = useState<{ target: string; kind: 'done' | 'error' | 'warning'; text: string } | null>(null)
  const message = messageFor !== null && messageFor.target === target ? messageFor : null
  const setMessage = (m: { kind: 'done' | 'error' | 'warning'; text: string } | null) => setMessageFor(m === null ? null : { ...m, target })
  const [busy, setBusy] = useState(false)
  // 連絡の試みの書式（13.4 の4）。結果には既定を置かない
  const [occurredAt, setOccurredAt] = useState(nowInput)
  const [method, setMethod] = useState('phone')
  const [result, setResult] = useState('')
  const [note, setNote] = useState('')
  const [formError, setFormError] = useState<string | null>(null)
  const [dialog, setDialogState] = useState<DialogKind | null>(null)
  const [dialogProblem, setDialogProblem] = useState<DialogProblem | null>(null)
  const [completeMethod, setCompleteMethod] = useState('')
  const [completeAt, setCompleteAt] = useState(nowInput)
  const [dialogNote, setDialogNote] = useState('')
  const [retractReason, setRetractReason] = useState('')
  const cancelRef = useRef<HTMLButtonElement>(null)
  const canRespond = session.permissions.includes('lab_result.respond')
  const canConfirm = session.permissions.includes('lab_result.confirm')

  const openDialog = (d: DialogKind | null) => {
    setDialogProblem(null)
    setDialogState(d)
  }

  /** 詳細を読む。応答の患者・指示が開いているものと違えば null（FS-1）。後から頼んだ読みがあれば、前の応答は捨てる（FS-2）。 */
  const fetchDetail = useCallback(async (): Promise<{ mine: boolean; detail: FollowUpDetail | null; forbidden: boolean }> => {
    const mine = ++round.current
    const r = await getFollowUpDetail(patient.patientId, followUpId, accessReason).catch(() => null)
    if (mine !== round.current) return { mine: false, detail: null, forbidden: false }
    if (r === null || !r.ok) return { mine: true, detail: null, forbidden: r !== null && !r.ok && r.problem.status === 403 }
    if (r.value.patientId !== patient.patientId || r.value.followUpId !== followUpId) return { mine: true, detail: null, forbidden: false }
    return { mine: true, detail: r.value, forbidden: false }
  }, [patient.patientId, followUpId, accessReason])

  const read = useCallback(async () => {
    setLoad({ kind: 'loading' })
    const got = await fetchDetail()
    if (!got.mine) return
    setLoad(got.detail === null ? { kind: 'failed', forbidden: got.forbidden } : { kind: 'ok', detail: got.detail })
  }, [fetchDetail])

  /** 窓を開いたまま読み直す（読み込み中に切り替えず、窓の内容を読み直した内容にする）。読めなければ今の内容を残す。 */
  const refresh = useCallback(async (): Promise<FollowUpDetail | null> => {
    const got = await fetchDetail()
    if (got.mine && got.detail !== null) setLoad({ kind: 'ok', detail: got.detail })
    return got.detail
  }, [fetchDetail])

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

  /** 誤記の印を付けられる記録か（6.5。受診時に説明の完了の印は医師だけ）。 */
  const canRetract = (a: FollowUpAction) => canRespond && a.retraction === null && (a.method !== 'explained_at_visit' || canConfirm)
  const retractTarget = dialog?.kind === 'retract' ? (f.actions.find((a) => a.actionId === dialog.actionId) ?? null) : null

  /** 開いている窓の操作が、読み直した内容でもまだできるか（できなければ窓を閉じる）。 */
  const stillApplies = (d: DialogKind, x: FollowUpDetail): boolean => {
    switch (d.kind) {
      case 'complete':
        return (x.state === 'pending' || x.state === 'unreached') && x.correctionMark === null && (x.reportReviewState === null || x.reportReviewState === 'reviewed') && (x.blockedCorrection === null || (!x.blockedCorrection.identitySuspect && x.blockedCorrection.acknowledged))
      case 'correction':
        return x.correctionMark !== null && !x.correctionValuesWithheld
      case 'unlink':
        return x.linkUnlinked !== null && !x.unlinkAcked
      case 'retract':
        return x.actions.some((a) => a.actionId === d.actionId && a.retraction === null)
    }
  }

  const send = async (run: (requestId: string) => Promise<{ ok: boolean; problem?: { type: string; status: number } }>, done: string) => {
    if (busy) return false
    const inDialog = dialog !== null
    setBusy(true)
    setMessage(null)
    setDialogProblem(null)
    const r = await run(newRequestId()).catch(() => null)
    setBusy(false)
    if (r === null || !r.ok) {
      const type = r?.problem?.type ?? ''
      const status = r?.problem?.status ?? 0
      if (status === 409 && STALE_TYPES.has(type)) {
        // 窓を開いた後に内容が変わった：実行せずに知らせ、詳細と指示の並びを読み直す（窓の後ろの画面も今の状態にする）
        const fresh = await refresh()
        onChanged?.()
        const text = staleText(type, status, fresh)
        if (inDialog) setDialogProblem({ text, stale: true })
        else setMessage({ kind: 'warning', text })
        return false
      }
      const text = problemText(type, status)
      if (inDialog) setDialogProblem({ text, stale: false })
      else setMessage({ kind: 'error', text })
      return false
    }
    openDialog(null)
    setMessage({ kind: 'done', text: `${done}（${formatTime(new Date())}）。` })
    onChanged?.()
    await read()
    return true
  }

  /** ［最新の内容を読み直す］：読み直した内容でまだ同じ操作ができれば窓に残して確かめ直させ、できなければ窓を閉じて知らせを画面に残す。 */
  const reloadInDialog = async () => {
    if (dialog === null) return
    const problem = dialogProblem
    const fresh = await refresh()
    onChanged?.()
    if (fresh !== null && stillApplies(dialog, fresh)) {
      setDialogProblem(null)
      return
    }
    openDialog(null)
    if (problem !== null) setMessage({ kind: 'warning', text: problem.text })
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

  // 窓の対象の患者の枠（UI-5-1）。帯2と同じ識別（氏名・カナ・患者ID・生年月日と年齢・性別・同じ読みの印）を出す（PR #940 のコード M3）。
  const patientBox = (
    <DialogPatient
      name={patient.name}
      nameKana={patient.nameKana}
      patientNumber={formatPatientNumber(patient.patientNumber)}
      birth={formatBirth(patient.birthDate, patient.age)}
      sex={sexLabels[patient.sex]}
      marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
    />
  )
  const followUpLine = (
    <p>
      対応：{f.name}　メモ：{f.memo ?? '（メモなし）'}　指示：{who(f.instructedBy)} {formatDateTime(f.instructedAt)}
    </p>
  )
  const resultLine = (
    <p>
      結果：{f.collectedOn ? `採取 ${f.collectedOn}` : ''} {f.itemNames ?? ''}
      {f.reportReviewState !== null && `　${REVIEW_TEXT[f.reportReviewState] ?? f.reportReviewState}`}　連絡の試み：{f.attemptCount > 0 ? `${f.attemptCount}回` : 'なし'}
    </p>
  )
  // 窓の中の知らせ（13.8 の最後の項目・13.9）。操作の列のすぐ上に置き、押したボタンから見える位置にする（lessons「画面」の PR #657 M6）
  const problemBox =
    dialogProblem === null ? null : (
      <div className={styles.dialogProblem}>
        <Notice kind={dialogProblem.stale ? 'warning' : 'error'}>
          {dialogProblem.text}
          {dialogProblem.stale && '入力した内容は残っています。'}
        </Notice>
        {dialogProblem.stale && (
          <div>
            <Button onClick={() => void reloadInDialog()}>最新の内容を読み直す</Button>
          </div>
        )}
      </div>
    )
  const staleBlocked = dialogProblem?.stale === true
  const completeAtValue = fromClinicInputValue(completeAt)
  const cancelButton = (
    <Button ref={cancelRef} onClick={() => openDialog(null)}>
      やめる
    </Button>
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
            {f.actions.length === 0 ? <p>対応の記録はありません。</p> : <Records actions={f.actions} canRetract={canRetract} onRetract={(a) => { setRetractReason(''); openDialog({ kind: 'retract', actionId: a.actionId }) }} />}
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
                  <Button variant="heavy" disabled={reasons.length > 0} onClick={() => openDialog({ kind: 'complete' })}>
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
                {f.correctionMark && !f.correctionValuesWithheld && <Button onClick={() => openDialog({ kind: 'correction' })}>訂正後の値を見たと記録する</Button>}
                {blocked && !blocked.acknowledged && blocked.rejectionId && (
                  <Button onClick={() => void send((q) => ackBlocked(f.followUpId, patient.patientId, q, blocked.rejectionId!), '見たと記録しました')}>見たと記録する</Button>
                )}
              </div>
            </Panel>
          )}
          {unlinked && canRespond && !f.unlinkAcked && (
            <Panel title="取消の知らせ">
              <Button onClick={() => openDialog({ kind: 'unlink' })}>確かめたと記録する</Button>
            </Panel>
          )}
        </div>
      </div>

      {dialog?.kind === 'complete' && (
        <Dialog title="対応済みにする" onCancel={() => openDialog(null)} initialFocus={cancelRef}>
          {patientBox}
          <DialogContext>
            {followUpLine}
            {resultLine}
          </DialogContext>
          <DialogBody label="対応済みにする内容">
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
          {problemBox}
          <DialogActions
            cancel={cancelButton}
            action={
              <Button
                variant="heavy"
                busy={busy}
                busyText="対応済みにしています…"
                disabled={completeMethod === '' || completeAtValue === null || staleBlocked}
                disabledReason={staleBlocked ? '最新の内容を読み直してください。' : completeMethod === '' ? '伝えた方法を選んでください。' : '伝えた日時を入れてください。'}
                onClick={() => {
                  if (completeAtValue === null) return
                  void send((q) => recordCompletion(f.followUpId, patient.patientId, q, completeAtValue, completeMethod, dialogNote), '対応済みにしました')
                }}
              >
                対応済みにする
              </Button>
            }
          />
        </Dialog>
      )}
      {dialog?.kind === 'correction' && f.correctionMark && (
        <Dialog title="訂正後の値を見たと記録する" onCancel={() => openDialog(null)} initialFocus={cancelRef}>
          {patientBox}
          <DialogContext>{followUpLine}</DialogContext>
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
          {problemBox}
          <DialogActions
            cancel={cancelButton}
            action={
              <Button
                variant="heavy"
                busy={busy}
                busyText="記録しています…"
                disabled={staleBlocked || f.currentResultIds.length === 0}
                disabledReason={staleBlocked ? '最新の内容を読み直してください。' : '値を読み込めていません。最新の内容を読み直してください。'}
                // 送る ID は、詳細が返した今の値の ID の全部（変わった項目の並べからは作らない。PR #940 のコード M1・臨床安全 S1）
                onClick={() => void send((q) => ackCorrection(f.followUpId, patient.patientId, q, f.correctionMark!.correctionId, f.currentResultIds), '記録しました')}
              >
                訂正後の値を見たと記録する
              </Button>
            }
          />
        </Dialog>
      )}
      {dialog?.kind === 'unlink' && (
        <Dialog title="取消の知らせを確かめたと記録する" onCancel={() => openDialog(null)} initialFocus={cancelRef}>
          {patientBox}
          <DialogBody label="取消の知らせ">
            <p>訂正の連絡が要るかを判断してから記録してください。</p>
            <TextArea label="メモ" value={dialogNote} onChange={(e) => setDialogNote(e.target.value)} maxLength={500} />
          </DialogBody>
          {problemBox}
          <DialogActions
            cancel={cancelButton}
            action={
              <Button
                variant="heavy"
                busy={busy}
                busyText="記録しています…"
                disabled={staleBlocked}
                disabledReason="最新の内容を読み直してください。"
                onClick={() => void send((q) => ackUnlink(f.followUpId, patient.patientId, q, dialogNote), '記録しました')}
              >
                確かめたと記録する
              </Button>
            }
          />
        </Dialog>
      )}
      {dialog?.kind === 'retract' && (
        <Dialog title="誤記の印を付ける" onCancel={() => openDialog(null)} initialFocus={cancelRef}>
          {patientBox}
          <DialogContext>
            {followUpLine}
            {retractTarget !== null && (
              <p>
                打ち消す記録：{retractTarget.occurredAt ? formatDateTime(retractTarget.occurredAt) : ''} {METHOD_TEXT[retractTarget.method ?? ''] ?? ''}{' '}
                {retractTarget.entryKind === 'completion' ? '対応済み' : (RESULT_TEXT[retractTarget.result ?? ''] ?? '')}　記録 {who(retractTarget.recordedBy)}
              </p>
            )}
          </DialogContext>
          <DialogBody label="誤記の印を付ける内容">
            <TextArea label="誤記の理由（必須）" value={retractReason} onChange={(e) => setRetractReason(e.target.value)} maxLength={500} />
            <p>
              {retractTarget?.entryKind === 'completion'
                ? '誤記の印を付けます。この対応済みの記録は打ち消され、指示は開いた状態（対応待ち）に戻ります。印は元に戻せません。正しい内容は、あらためて記録します。'
                : '誤記の印を付けます。この連絡の試みの記録は打ち消され、試みの回数から外れます。印は元に戻せません。正しい内容は、あらためて記録します。'}
            </p>
          </DialogBody>
          {problemBox}
          <DialogActions
            cancel={cancelButton}
            action={
              <Button
                variant="heavy"
                busy={busy}
                busyText="記録しています…"
                disabled={retractReason.trim() === '' || retractTarget === null || staleBlocked}
                disabledReason={staleBlocked ? '最新の内容を読み直してください。' : '理由を入れてください。'}
                onClick={() => {
                  if (retractTarget === null) return
                  void send((q) => recordRetraction(f.followUpId, patient.patientId, q, retractTarget.actionId, retractReason.trim()), '誤記の印を付けました')
                }}
              >
                誤記の印を付ける
              </Button>
            }
          />
        </Dialog>
      )}
    </section>
  )
}

function Records({ actions, canRetract, onRetract }: { actions: readonly FollowUpAction[]; canRetract: (a: FollowUpAction) => boolean; onRetract: (a: FollowUpAction) => void }) {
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
          {canRetract(a) && (
            <>
              {' '}
              <Button variant="quiet" onClick={() => onRetract(a)}>
                誤記の印を付ける
              </Button>
            </>
          )}
        </li>
      ))}
    </ul>
  )
}
