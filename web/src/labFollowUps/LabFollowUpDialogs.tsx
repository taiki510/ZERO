// LF2 の確かめの窓（docs/specs/lab-result-followups.md 13.8。見本 design/mocks/lf-dialogs.html）：対応済みにする・訂正後の値を見たと記録する・取消の知らせを確かめたと記録する・誤記の印を付ける。
// 窓は開くたびに作り直す（前の入力・前の日時を持ち越さない）。日時の初期値は、窓を開いた時刻。
// 送り直しは同じ requestId・同じ中身（sending.ts）。窓を開いた後に内容が変わった 409 は、窓の中で知らせ、読み直した内容で確かめ直させる（13.8 の最後の項目・13.9）。
import { useRef, useState, type ReactNode } from 'react'
import type { ApiResult, PatientDetail } from '../patients/api'
import { Button, DateTimeField, Dialog, DialogActions, DialogBody, DialogContext, formatDate, formatDateTime, fromClinicInputValue, joinClinicInput, Notice, SelectField, splitClinicInput, TextArea } from '../ui'
import { ackCorrection, ackUnlink, recordCompletion, recordRetraction, type FollowUpAction, type FollowUpDetail, type UnlinkAckedBy } from './api'
import styles from './LabFollowUpDetail.module.css'
import { isStale, refusalText } from './refusal'
import { heldHint, unknownText, useSender } from './sending'
import { METHOD_TEXT, RESULT_TEXT } from './state'
import { WhoBox } from './WhoBox'

const who = (s: { displayName: string | null } | null) => s?.displayName ?? '（不明な職員）'

const reviewText: Record<string, string> = { reviewed: '確認済み', pending: '未確認', 'pending-corrected': '未確認（訂正あり）' }

/** 窓に渡す共通のもの。 */
export type DialogHost = {
  readonly patient: PatientDetail
  readonly followUp: FollowUpDetail
  /** 記録した。 */
  readonly onDone: (acked?: UnlinkAckedBy) => void
  /** 閉じる。unknown は、記録できたか分からないまま。 */
  readonly onClose: (unknown: boolean) => void
  /** 内容が変わって断られた：詳細を読み直し、窓に出す文を返す。null なら、窓はもう閉じた（文は画面に出した）。 */
  readonly onStale: (type: string, status: number) => Promise<string | null>
  /** ［最新の内容を読み直す］：まだ同じ操作ができれば true（窓に残る）。 */
  readonly onReload: (text: string) => Promise<boolean>
}

type FrameProps<I, T> = {
  host: DialogHost
  title: string
  /** 実行のボタンの名前。 */
  action: string
  busyText: string
  context?: ReactNode
  bodyLabel: string
  /** 内容。locked の間（送信中・記録できたか分からない間）は欄を変えられない形にする。 */
  body: (locked: boolean) => ReactNode
  /** 押せない理由（なければ null）。 */
  cannot: string | null
  /** 送る中身。null の間は送らない。 */
  input: I | null
  post: (requestId: string, input: I) => Promise<ApiResult<T>>
  onDone: (value: T) => void
}

function Frame<I, T>({ host, title, action, busyText, context, bodyLabel, body, cannot, input, post, onDone }: FrameProps<I, T>) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  const [problem, setProblem] = useState<{ text: string; stale: boolean } | null>(null)
  const { busy, unknown, send } = useSender<I, T>(post)
  const stale = problem?.stale === true

  const submit = async () => {
    if (input === null) return
    setProblem(null)
    const r = await send(input)
    if (r === null) return
    if (r.kind === 'ok') onDone(r.value)
    else if (r.kind === 'unknown') setProblem({ text: unknownText(action), stale: false })
    else if (r.status === 409 && isStale(r.type)) {
      const text = await host.onStale(r.type, r.status)
      if (text !== null) setProblem({ text, stale: true })
    } else setProblem({ text: refusalText(r.type, r.status), stale: false })
  }
  const close = () => host.onClose(unknown)

  return (
    <Dialog title={title} onCancel={busy ? undefined : close} initialFocus={cancelRef}>
      <WhoBox patient={host.patient} />
      {context !== undefined && <DialogContext>{context}</DialogContext>}
      <DialogBody label={bodyLabel}>
        <div className={styles.form}>
          {body(busy || unknown)}
          {unknown && <p className={styles.reason}>{heldHint}</p>}
        </div>
      </DialogBody>
      {/* 操作の列のすぐ上に置き、押したボタンから見える位置にする（lessons「画面」の PR #657 M6） */}
      {problem !== null && (
        <Notice kind={problem.stale ? 'warning' : 'error'}>
          <span className={styles.row}>
            <span>
              {problem.text}
              {problem.stale && '入力した内容は残っています。'}
            </span>
            {problem.stale && (
              <Button
                onClick={() => {
                  void host.onReload(problem.text).then((stays) => {
                    if (stays) setProblem(null)
                  })
                }}
              >
                最新の内容を読み直す
              </Button>
            )}
          </span>
        </Notice>
      )}
      <DialogActions
        cancel={
          <Button ref={cancelRef} onClick={close} disabled={busy}>
            やめる
          </Button>
        }
        action={
          <Button
            variant="heavy"
            busy={busy}
            busyText={busyText}
            disabled={input === null || cannot !== null || stale}
            disabledReason={stale ? '最新の内容を読み直してください。' : (cannot ?? undefined)}
            onClick={() => void submit()}
          >
            {action}
          </Button>
        }
      />
    </Dialog>
  )
}

function FollowUpLine({ f }: { f: FollowUpDetail }) {
  return (
    <p>
      対応：{f.name}　指示：{who(f.instructedBy)} {formatDateTime(f.instructedAt)}
    </p>
  )
}

const memoLine = (f: FollowUpDetail) => <p className={styles.text}>指示のメモ：{f.memo ?? '（メモなし）'}</p>

export function CompleteDialog({ host }: { host: DialogHost }) {
  const f = host.followUp
  const [method, setMethod] = useState('')
  const [at, setAt] = useState(() => splitClinicInput(new Date()))
  const [note, setNote] = useState('')
  const occurredAt = fromClinicInputValue(joinClinicInput(at.date, at.time) ?? '')
  const needsNote = method === 'other' && note.trim() === ''
  return (
    <Frame
      host={host}
      title="対応済みにする"
      action="対応済みにする"
      busyText="対応済みにしています…"
      context={
        <>
          <FollowUpLine f={f} />
          <p>
            結果：{f.collectedOn !== null ? `採取 ${formatDate(f.collectedOn)}` : ''} {f.itemNames ?? ''}
            {f.reportReviewState !== null && `　${reviewText[f.reportReviewState] ?? f.reportReviewState}`}　連絡の試み：{f.attemptCount > 0 ? `${f.attemptCount}回` : 'なし'}
          </p>
        </>
      }
      bodyLabel="対応済みにする内容"
      body={(locked) => (
        <>
          <div className={styles.pairTop}>
            <SelectField label="伝えた方法" value={method} disabled={locked} onChange={(e) => setMethod(e.target.value)}>
              <option value="">選んでください</option>
              <option value="phone">電話</option>
              <option value="letter">手紙</option>
              <option value="in_person">来院時に直接</option>
              <option value="other">その他</option>
            </SelectField>
            <DateTimeField
              labelsAbove
              dateLabel="伝えた日"
              timeLabel="時刻"
              date={at.date}
              time={at.time}
              readOnly={locked}
              onDateChange={(date) => setAt((now) => ({ ...now, date }))}
              onTimeChange={(time) => setAt((now) => ({ ...now, time }))}
            />
          </div>
          <TextArea label="メモ" value={note} readOnly={locked} onChange={(e) => setNote(e.target.value)} hint={`任意。「その他」を選んだときは必須。500字まで（いま ${note.length}字）`} maxLength={500} rows={2} />
          <p className={styles.text}>対応済みにします。伝え終えた記録として残り、対応待ちの一覧から消えます。間違えて記録したときは、誤記の印で戻せます。</p>
          {memoLine(f)}
        </>
      )}
      cannot={method === '' ? '伝えた方法を選んでください。' : occurredAt === null ? '伝えた日と時刻を、欄の下の形で入れてください。' : needsNote ? '「その他」を選んだときは、メモを入れてください。' : null}
      input={occurredAt === null || method === '' ? null : { occurredAt, method, note }}
      post={(requestId, x) => recordCompletion(f.followUpId, host.patient.patientId, requestId, x.occurredAt, x.method, x.note)}
      onDone={() => host.onDone()}
    />
  )
}

/** 訂正後の値を見たと記録する。mark は詳細の訂正の印（なければ、呼ぶ側が窓を出さない）。 */
export function CorrectionDialog({ host, correctionId }: { host: DialogHost; correctionId: string }) {
  const f = host.followUp
  return (
    <Frame
      host={host}
      title="訂正後の値を見たと記録する"
      action="訂正後の値を見たと記録する"
      busyText="記録しています…"
      context={<FollowUpLine f={f} />}
      bodyLabel="訂正の前後の値"
      body={() => (
        <>
          <ul className={styles.values}>
            {f.correctionValues.map((v) => (
              <li key={v.resultId}>
                {v.itemName}：{v.beforeValue ?? '―'} → <span className={styles.changed}>{v.afterValue}</span> {v.unit}
              </li>
            ))}
          </ul>
          <p className={styles.text}>記録すると、『結果が訂正された』の印が消えます。元に戻せません。</p>
        </>
      )}
      cannot={f.currentResultIds.length === 0 ? '値を読み込めていません。最新の内容を読み直してください。' : null}
      // 送る ID は、詳細が返した今の値の ID の全部（変わった項目の並べからは作らない。PR #940 のコード M1・臨床安全 S1）
      input={f.currentResultIds.length === 0 ? null : { correctionId, resultIds: f.currentResultIds }}
      post={(requestId, x) => ackCorrection(f.followUpId, host.patient.patientId, requestId, x.correctionId, x.resultIds)}
      onDone={() => host.onDone()}
    />
  )
}

export function UnlinkNoticeDialog({ host }: { host: DialogHost }) {
  const f = host.followUp
  const [note, setNote] = useState('')
  return (
    <Frame
      host={host}
      title="取消の知らせを確かめたと記録する"
      action="確かめたと記録する"
      busyText="記録しています…"
      context={<FollowUpLine f={f} />}
      bodyLabel="取消の知らせ"
      body={(locked) => (
        <>
          <p className={styles.text}>訂正の連絡が要るかを判断してから記録してください。</p>
          <TextArea label="メモ" value={note} readOnly={locked} onChange={(e) => setNote(e.target.value)} hint={`任意。500字まで（いま ${note.length}字）`} maxLength={500} rows={2} />
        </>
      )}
      cannot={null}
      input={note}
      post={(requestId, x) => ackUnlink(f.followUpId, host.patient.patientId, requestId, x)}
      onDone={(by) => host.onDone(by)}
    />
  )
}

/** 打ち消した後に指示がどうなるか（HZ-571）。結び付けが取り消された指示の完了は、打ち消しても開いた状態に戻らない（N1）。 */
function retractText(f: FollowUpDetail, target: FollowUpAction | null): string {
  const tail = '印は元に戻せません。正しい内容は、あらためて記録します。'
  if (target?.entryKind !== 'completion') return `誤記の印を付けます。この連絡の試みの記録は打ち消され、試みの回数から外れます。${tail}`
  if (f.linkUnlinked !== null) return '誤記の印を付けます。この対応済みの記録は打ち消されます。結果の結び付けが取り消されているため、対応は続けません。印は元に戻せません。'
  return `誤記の印を付けます。この対応済みの記録は打ち消され、指示は開いた状態（対応待ち）に戻ります。${tail}`
}

export function RetractDialog({ host, actionId }: { host: DialogHost; actionId: string }) {
  const f = host.followUp
  const [reason, setReason] = useState('')
  const target = f.actions.find((a) => a.actionId === actionId) ?? null
  return (
    <Frame
      host={host}
      title="誤記の印を付ける"
      action="誤記の印を付ける"
      busyText="記録しています…"
      context={
        <>
          <FollowUpLine f={f} />
          {target !== null && (
            <p>
              打ち消す記録：{target.occurredAt !== null ? formatDateTime(target.occurredAt) : ''} {METHOD_TEXT[target.method ?? ''] ?? ''}{' '}
              {target.entryKind === 'completion' ? '対応済み' : (RESULT_TEXT[target.result ?? ''] ?? '')}　記録 {who(target.recordedBy)}
            </p>
          )}
        </>
      }
      bodyLabel="誤記の印を付ける内容"
      body={(locked) => (
        <>
          <TextArea label="誤記の理由（必須）" value={reason} readOnly={locked} onChange={(e) => setReason(e.target.value)} hint={`500字まで（いま ${reason.length}字）`} maxLength={500} rows={2} />
          <p className={styles.text}>{retractText(f, target)}</p>
        </>
      )}
      cannot={reason.trim() === '' ? '理由を入れてください。' : null}
      input={target === null ? null : { actionId: target.actionId, reason: reason.trim() }}
      post={(requestId, x) => recordRetraction(f.followUpId, host.patient.patientId, requestId, x.actionId, x.reason)}
      onDone={() => host.onDone()}
    />
  )
}
