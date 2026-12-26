// 問診の重い操作の確かめの窓（questionnaire-intake.md 17.7、#546 の【画面の設計】コメント 3-C）。
// 並びは visual-design.md 5.9：見出し → 患者の枠 → すぐ下の行 → 何が起きるか → 内容（ここだけスクロール）→ 確かめの欄 → できない理由 → 操作の列。
// 送信と結果の扱いは画面（QuestionnaireScreen）が持つ。結果が分からない間は、中身を変えられなくし、同じ中身の確かめ直しか、閉じるかだけにする。
import { Fragment, useContext, useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { staffName, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, Notice, PatientNumber, StateLabel, TextField } from '../ui'
import { formatDateTime, formatTime } from '../ui/format'
import {
  misfiledImageUrl, readMisfiled, readWaiting, readWaitingDetail, waitingImageUrl, type MisfiledImage, type Outcome, type Questionnaire, type QuestionnaireImage, type RemovalReason, type WaitingDetail, type WaitingQuestionnaire,
} from './api'
import { differenceOf, type HistoryView } from './fields'
import { ImageFrame, ImageViewer, SizeToggle } from './ImageViewer'
import { ConfirmationLabel, EntryLines, Value } from './Parts'
import styles from './questionnaire.module.css'
import { changeWayText, imageCounts, imageKindText, imageName, linesOf, nthText, operations, ownChanges, removalText, unknownText, unseenText, versionOf, type ChangeWay } from './text'
import { useImage } from './useImage'

/** 画面が送っている操作（1つだけ）。closed は、結果が分からないまま窓を閉じた後。 */
export type Operation = { readonly name: keyof typeof operations | 'save'; readonly phase: 'sending' | 'unknown' | 'closed'; /** 結果が分からなかった操作の、確かめ直しの送信中。 */ readonly again?: boolean }

type FrameProps = {
  name: keyof typeof operations
  title: string
  patient: PatientDetail
  patientLabel?: string
  context: ReactNode
  action: string
  busyText: string
  /** 押せない理由。null なら押せる。 */
  cannot: string | null
  operation: Operation | null
  onRun: () => void
  onCheck: () => void
  onClose: () => void
  wide?: boolean
  children: ReactNode
}

/** 重い操作の窓の枠。最初のフォーカスは［やめる］。 */
function Frame({ name, title, patient, patientLabel, context, action, busyText, cannot, operation, onRun, onCheck, onClose, wide, children }: FrameProps) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  const unknownRef = useRef<HTMLDivElement>(null)
  const phase = operation?.name === name ? operation.phase : null
  const sending = phase === 'sending'
  const unknown = phase === 'unknown'
  /** 確かめ直しの送信中も、結果が分からないときと同じ形のままにする。 */
  const checking = unknown || (sending && operation?.again === true)
  useEffect(() => {
    if (unknown) unknownRef.current?.focus()
  }, [unknown])
  return (
    <Dialog title={title} onCancel={sending ? undefined : onClose} initialFocus={cancelRef} wide={wide}>
      <DialogPatient
        name={patient.name} nameKana={patient.nameKana} patientNumber={<PatientNumber value={patient.patientNumber} />} birth={formatBirth(patient.birthDate, patient.age)} sex={sexLabels[patient.sex]} label={patientLabel}
      />
      {context}
      {children}
      {checking && (
        <div ref={unknownRef} tabIndex={-1} className={styles.focusable}>
          <Notice kind="error">{unknownText(name)}</Notice>
        </div>
      )}
      {phase === null && cannot !== null && <DialogCannot>{cannot}</DialogCannot>}
      <DialogActions
        cancel={<Button ref={cancelRef} disabled={sending} onClick={onClose}>{checking ? '閉じる' : 'やめる'}</Button>}
        action={
          checking ? (
            <Button variant="heavy" busy={sending} busyText="確かめています…" onClick={onCheck}>{operations[name].check}</Button>
          ) : (
            <Button variant="heavy" busy={sending} busyText={busyText} disabled={cannot !== null} onClick={onRun}>{action}</Button>
          )
        }
      />
    </Dialog>
  )
}

type Common = { patient: PatientDetail; operation: Operation | null; onCheck: () => void; onClose: () => void }

const ackText = '画像の氏名・生年月日が、上の患者と合っていることを確かめた'
const notAcked = '画像の氏名・生年月日を確かめていません。'
/** 画像の集まり（ID の組）。変わったらチェックを外す。 */
const setKey = (images: readonly QuestionnaireImage[]) => images.map((i) => i.imageId).sort().join(' ')

function AckBox({ checked, disabled, onChange }: { checked: boolean; disabled: boolean; onChange: (checked: boolean) => void }) {
  return (
    <label className={styles.ack}>
      <input type="checkbox" checked={checked} disabled={disabled} onChange={(e) => onChange(e.target.checked)} />
      {ackText}
    </label>
  )
}

// ---- 確認済みにする ----

export function ConfirmDialog({ patient, operation, onCheck, onClose, q, history, seen, receptionText, me, notice, onConfirm }: Common & {
  /** 窓を開いたとき（409 の後は読み直したとき）の内容。60秒ごとの読み直しでは差し替えない。 */
  q: Questionnaire
  history: HistoryView
  seen: ReadonlySet<string>
  receptionText: string
  me: { readonly staffId?: string; readonly displayName: string }
  notice: string | null
  onConfirm: () => void
}) {
  const [acked, setAcked] = useState<string | null>(null)
  const noticeRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (notice !== null) noticeRef.current?.focus()
  }, [notice, q])
  const key = setKey(q.images)
  const unseen = unseenText(q.images, seen)
  const checked = acked === key && unseen === ''
  const d = differenceOf(q, history)
  const previous = q.confirmation.state !== 'unconfirmed'
  const at = q.confirmation.state === 'unconfirmed' ? '' : formatTime(q.confirmation.confirmedAt)
  const lines = linesOf(versionOf(q))
  // 確認済みの時点にだけあった項目（消えたもの）も、変わった行として出す
  const gone = (d?.lines ?? []).filter((l) => !lines.some((x) => x.key === l.key)).map((l) => ({ key: l.key, name: l.name, value: l.now }))
  const rows: { key: string; name: string; value: ReactNode; before: string | null; way: ChangeWay }[] = [...lines, ...gone].map((l) => {
    const changed = d?.lines.find((x) => x.key === l.key)
    return { key: l.key, name: l.name, value: <Value text={l.value} />, before: changed?.before ?? null, way: changed?.way ?? 'value' }
  })
  const imageRow = {
    key: 'images', name: '画像', way: 'value' as const, before: d?.images?.before ?? null,
    value: (
      <>
        {q.images.length}枚（{imageCounts(q.images)}）
        {q.images.map((i, n) => <Fragment key={i.imageId}>　{nthText(n + 1)}：{seen.has(i.imageId) ? '見た' : <span className={styles.unanswered}>まだ見ていない</span>}</Fragment>)}
      </>
    ),
  }
  const all = [...rows.filter((r) => r.before !== null), ...(imageRow.before !== null ? [imageRow] : []), ...rows.filter((r) => r.before === null), ...(imageRow.before === null ? [imageRow] : [])]
  // 変わった行のうち、アレルギーのすぐ次に画像を置く（別の患者の画像が入る差し替えを見落とさない。17.7）
  if (imageRow.before !== null && all[0]?.key === 'allergies') all.splice(1, 0, ...all.splice(all.indexOf(imageRow), 1))
  const mine = history.status === 'ok' && history.data.changeNumber === q.changeNumber ? ownChanges(q, history.data, me.staffId) : null
  const locked = operation !== null
  const cannot = unseen !== '' ? `確認済みにできない理由：まだ見ていない画像があります（${unseen}）。窓を閉じて、画像の枠で見てください。` : q.images.length > 0 && !checked ? `確認済みにできない理由：${notAcked}` : null
  return (
    <Frame
      name="confirm" title="問診を確認済みにする" patient={patient} action="確認済みにする" busyText="確認済みにしています…" cannot={cannot} operation={operation} onRun={onConfirm} onCheck={onCheck} onClose={onClose}
      context={
        <DialogContext>
          {receptionText !== '' && <span>{receptionText}</span>}
          <span>{q.entry === null ? '書き写し：なし' : `書き写し：${staffName(q.entry.enteredBy)} ${formatDateTime(q.entry.enteredAt)}（第${q.entry.versionNumber}版）`}</span>
          {q.entry !== null && me.staffId !== undefined && q.entry.enteredBy.staffId === me.staffId && <b>この書き写しは、あなた（{me.displayName}）が入力しました。</b>}
          {mine !== null && <b>{mine}は、あなた（{me.displayName}）が行いました。</b>}
        </DialogContext>
      }
    >
      {notice !== null && (
        <div ref={noticeRef} tabIndex={-1} className={styles.focusable}>
          <Notice kind="warning">{notice}</Notice>
        </div>
      )}
      <p>次の内容を確認済みにします。確認済みにした記録（あなたの名前と日時）は消せません。この後に問診が変わったときは、もう一度確認済みにします。</p>
      <DialogBody label="確認済みにする内容">
        <table className={styles.table}>
          <thead>
            <tr>
              <th scope="col">項目</th>
              <th scope="col">申告（今の内容）</th>
              {previous && <th scope="col">前の確認（{at}）からの変更</th>}
            </tr>
          </thead>
          <tbody>
            {all.map((r) => (
              <tr key={r.key}>
                <th scope="row">{r.name}</th>
                <td className={r.before !== null ? styles.strong : undefined}>{r.value}</td>
                {previous && <td>{r.before === null ? (d === null ? '―' : '同じ') : <><StateLabel kind="plain">{changeWayText[r.way]}</StateLabel>　前：<Value text={r.before} /></>}</td>}
              </tr>
            ))}
          </tbody>
        </table>
        {previous && q.confirmation.state === 'changed-after-confirmation' && d === null && <p>前の確認からの変更を読み込めませんでした。今の内容だけを出しています。</p>}
      </DialogBody>
      {q.images.length > 0 && <AckBox checked={checked} disabled={locked || unseen !== ''} onChange={(on) => setAcked(on ? key : null)} />}
    </Frame>
  )
}

// ---- 画像を取り除く ----

const removalReasons: readonly RemovalReason[] = ['wrong_patient', 'unreadable', 'duplicate', 'other']
const reasonTooLong = (reason: string) => (reason.trim().length > 200 ? `200文字までにしてください（今 ${reason.trim().length}文字）。` : null)

export function RemoveDialog({ patient, operation, onCheck, onClose, image, n, src, last, hasEntry, onRemove, onUnlink }: Common & {
  image: QuestionnaireImage
  n: number
  src: string | null
  /** 生きている画像の最後の1枚か。 */
  last: boolean
  /** 書き写しがあるか（画像を取り除いても残る）。 */
  hasEntry: boolean
  onRemove: (value: { reasonKind: RemovalReason; reason?: string; disposition?: 'awaiting_transfer' | 'set_aside' }) => void
  onUnlink: () => void
}) {
  const [reasonKind, setReasonKind] = useState<RemovalReason | null>(null)
  const [reason, setReason] = useState('')
  const [disposition, setDisposition] = useState<'awaiting_transfer' | 'set_aside'>('awaiting_transfer')
  const locked = operation !== null
  const wrong = reasonKind === 'wrong_patient'
  const cannot = reasonKind === null ? '取り除けない理由：理由の種類を選んでいません。' : reasonKind === 'other' && reason.trim() === '' ? '取り除けない理由：「その他」の理由を入れていません。' : reasonTooLong(reason) !== null ? '取り除けない理由：理由が200文字を超えています。' : null
  return (
    <Frame
      name="remove" title="画像を取り除く" patient={patient} context={null} action="画像を取り除く" busyText="画像を取り除いています…" cannot={cannot} operation={operation} onCheck={onCheck} onClose={onClose}
      onRun={() => reasonKind !== null && onRemove({ reasonKind, ...(reason.trim() === '' ? {} : { reason: reason.trim() }), ...(wrong ? { disposition } : {}) })}
    >
      <DialogBody label="取り除く画像と理由">
        {wrong && last && (
          <Notice kind="warning">
            この問診の画像はすべて取り除くことになります。問診票ごと別の患者のものなら、［結び付けを取り消す］で正しい受付に付け替えられます。
            <Button disabled={locked} onClick={onUnlink}>結び付けの取消に進む</Button>
          </Notice>
        )}
        <div className={styles.removal}>
          <div className={styles.thumb}>{src === null ? <span>画像を表示できていません</span> : <img src={src} alt="取り除く画像" />}</div>
          <div className={styles.stack}>
            <p>{imageName(image, n)}</p>
            <fieldset className={styles.reasons} disabled={locked}>
              <legend>理由の種類（必須）</legend>
              {removalReasons.map((r) => (
                <label key={r}>
                  <input type="radio" name="questionnaire-removal" checked={reasonKind === r} disabled={locked} onChange={() => setReasonKind(r)} />
                  {removalText[r]}
                </label>
              ))}
            </fieldset>
            {reasonKind !== null && (
              <p className={styles.result}>
                {wrong ? 'この患者の画面からは開けなくなり、移す先を待つ画像の一覧に移ります。正しい患者の受付の問診から移せます。' + (hasEntry ? '書き写した申告は残ります。別の患者の申告なら、取り除いた後に直してください。' : '') : 'この問診の履歴に、取り除いた理由つきで残ります。'}
              </p>
            )}
            {wrong && (
              <fieldset className={styles.reasons} disabled={locked}>
                <legend>取り除いた後</legend>
                <label><input type="radio" name="questionnaire-disposition" checked={disposition === 'awaiting_transfer'} disabled={locked} onChange={() => setDisposition('awaiting_transfer')} />移す先を待つ</label>
                <label><input type="radio" name="questionnaire-disposition" checked={disposition === 'set_aside'} disabled={locked} onChange={() => setDisposition('set_aside')} />置いておく</label>
              </fieldset>
            )}
            <TextField
              label={reasonKind === 'other' ? '理由の文（必須。200字まで）' : '理由の文（200字まで）'} value={reason} disabled={locked} error={reasonTooLong(reason)} fill className={styles.wideInput}
              hint="ほかの患者の氏名は書かないでください。この患者の画面に残ります。" onChange={(e) => setReason(e.target.value)}
            />
          </div>
        </div>
      </DialogBody>
    </Frame>
  )
}

// ---- 結び付けを取り消す ----

export function UnlinkDialog({ patient, operation, onCheck, onClose, q, receptionText, unsaved, onUnlink }: Common & {
  q: Questionnaire
  receptionText: string
  unsaved: boolean
  onUnlink: (value: { reason: string; disposition: 'awaiting_relink' | 'set_aside' }) => void
}) {
  const [reason, setReason] = useState('')
  const [disposition, setDisposition] = useState<'awaiting_relink' | 'set_aside'>('awaiting_relink')
  const locked = operation !== null
  const cannot = reason.trim() === '' ? '取り消せない理由：理由を入れていません。' : reasonTooLong(reason) !== null ? '取り消せない理由：理由が200文字を超えています。' : null
  return (
    <Frame
      name="unlink" title="問診の結び付けを取り消す" patient={patient} context={receptionText === '' ? null : <DialogContext><span>{receptionText}</span></DialogContext>} action="結び付けを取り消す" busyText="結び付けを取り消しています…"
      cannot={cannot} operation={operation} onCheck={onCheck} onClose={onClose} onRun={() => onUnlink({ reason: reason.trim(), disposition })}
    >
      <p>この受付から問診を外します。画像と書き写しは消えず、正しい患者の受付で結び付け直せます。この患者の画面には、取り消した事実と理由だけが残ります。</p>
      {unsaved && <Notice kind="warning">保存していない書き写しの入力は、残りません。</Notice>}
      <DialogBody label="取り消す問診と理由">
        <dl className={styles.lines}>
          <div className={styles.lineRow}><dt>画像</dt><dd>{imageCounts(q.images)}</dd></div>
          <div className={styles.lineRow}><dt>書き写し</dt><dd>{q.entry === null ? 'なし' : `あり（第${q.entry.versionNumber}版、${staffName(q.entry.enteredBy)} ${formatTime(q.entry.enteredAt)}）`}</dd></div>
          <div className={styles.lineRow}><dt>確認の状態</dt><dd><ConfirmationLabel q={q} /></dd></div>
        </dl>
        <TextField
          label="理由（必須。200字まで）" value={reason} disabled={locked} error={reasonTooLong(reason)} fill className={styles.wideInput} hint="ほかの患者の氏名は書かないでください。この患者の画面に残ります。"
          onChange={(e) => setReason(e.target.value)}
        />
        <fieldset className={styles.reasons} disabled={locked}>
          <legend>取り消した後</legend>
          <label><input type="radio" name="questionnaire-unlink" checked={disposition === 'awaiting_relink'} disabled={locked} onChange={() => setDisposition('awaiting_relink')} />結び付け直しを待つ</label>
          <label><input type="radio" name="questionnaire-unlink" checked={disposition === 'set_aside'} disabled={locked} onChange={() => setDisposition('set_aside')} />置いておく</label>
        </fieldset>
      </DialogBody>
    </Frame>
  )
}

// ---- 選んで結び付ける・移す ----

type Loaded<T> = { readonly status: 'loading' | 'failed'; readonly value: null } | { readonly status: 'ok'; readonly value: T }
const loadingState = { status: 'loading', value: null } as const

/** key が変わるたびに読む。前の key の応答は捨てる。key が null なら読まない。 */
function useLoaded<T>(key: string | null, load: () => Promise<Outcome<T>>): Loaded<T> {
  const env = useContext(PatientsEnvContext)
  const [state, setState] = useState<{ key: string; loaded: Loaded<T> } | null>(null)
  const callbacks = useRef({ env, load })
  useLayoutEffect(() => {
    callbacks.current = { env, load }
  })
  useEffect(() => {
    if (key === null) return
    let live = true
    void callbacks.current.load().then((r) => {
      if (!live) return
      if (r.kind === 'unauthorized') callbacks.current.env.onUnauthorized()
      if (r.kind === 'problem' && r.status === 403) callbacks.current.env.onForbidden()
      setState({ key, loaded: r.kind === 'ok' ? { status: 'ok', value: r.value } : { status: 'failed', value: null } })
    })
    return () => {
      live = false
    }
  }, [key])
  return state !== null && state.key === key ? state.loaded : loadingState
}

/** 選ぶ一覧。↑↓ で移り、Space・Enter で選ぶ。 */
function PickList<T>({ label, items, keyOf, selected, disabled, onSelect, render }: { label: string; items: readonly T[]; keyOf: (item: T) => string; selected: string | null; disabled: boolean; onSelect: (key: string) => void; render: (item: T) => ReactNode }) {
  const ref = useRef<HTMLDivElement>(null)
  const keys = (e: KeyboardEvent, at: number) => {
    const step = e.key === 'ArrowDown' ? 1 : e.key === 'ArrowUp' ? -1 : 0
    if (step !== 0) {
      e.preventDefault()
      ref.current?.querySelectorAll<HTMLElement>('[role="option"]')[at + step]?.focus()
    } else if ((e.key === ' ' || e.key === 'Enter') && !disabled) {
      e.preventDefault()
      onSelect(keyOf(items[at]!))
    }
  }
  const focusable = Math.max(0, items.findIndex((i) => keyOf(i) === selected))
  return (
    <div ref={ref} role="listbox" aria-label={label} className={styles.pickList}>
      {items.map((item, at) => {
        const key = keyOf(item)
        return (
          <div key={key} role="option" aria-selected={key === selected} aria-disabled={disabled || undefined} tabIndex={at === focusable ? 0 : -1} className={styles.option} onClick={() => !disabled && onSelect(key)} onKeyDown={(e) => keys(e, at)}>
            {key === selected && <b>選択中</b>}
            {render(item)}
          </div>
        )
      })}
    </div>
  )
}

export function LinkDialog({ patient, operation, onCheck, onClose, receptionText, reload, notice, onLink }: Common & {
  receptionText: string
  /** 409 の後に増える。一覧と、選んだ問診を読み直す。 */
  reload: number
  notice: string | null
  onLink: (value: { questionnaireId: string; expectedChangeNumber: number }) => void
}) {
  const list = useLoaded<WaitingQuestionnaire[]>(`list:${reload}`, readWaiting)
  const [selected, setSelected] = useState<string | null>(null)
  const detail = useLoaded<WaitingDetail>(selected === null ? null : `${selected}:${reload}`, () => readWaitingDetail(selected!))
  const [picked, setPicked] = useState<string | null>(null)
  const [seen, setSeen] = useState<ReadonlySet<string>>(new Set())
  const [acked, setAcked] = useState<string | null>(null)
  const locked = operation !== null
  const d = detail.value
  const images = d?.images ?? []
  const key = `${selected ?? ''}|${setKey(images)}`
  const unseen = unseenText(images, seen)
  const checked = acked === key && unseen === ''
  const reasonText = selected === null ? '問診を選んでいません。' : d === null ? '選んだ問診の中身を表示できていません。' : unseen !== '' ? `まだ見ていない画像があります（${unseen}）。` : images.length > 0 && !checked ? notAcked : null
  // 選び直したら、見た覚えもチェックも持ち越さない（別の問診の画像を見たことにしない。HZ-006）
  const choose = (id: string) => {
    if (id === selected) return
    setSelected(id)
    setPicked(null)
    setSeen(new Set())
    setAcked(null)
  }
  return (
    <Frame
      name="link" wide title="問診を結び付ける" patient={patient} patientLabel="対象の患者（結び付け先）" context={receptionText === '' ? null : <DialogContext><span>{receptionText}</span></DialogContext>}
      action="問診を結び付ける" busyText="問診を結び付けています…" cannot={reasonText === null ? null : `結び付けられない理由：${reasonText}`} operation={operation} onCheck={onCheck} onClose={onClose}
      onRun={() => d !== null && onLink({ questionnaireId: d.questionnaireId, expectedChangeNumber: d.changeNumber })}
    >
      {notice !== null && <Notice kind="warning">{notice}</Notice>}
      <p>選んだ問診を、この受付に結び付けます。確認は引き継がれず、「未確認」から始まります。</p>
      <DialogBody label="結び付けを待つ問診">
        <div className={styles.compare}>
          <div>
            {list.status === 'loading' && <p>一覧を読み込んでいます…</p>}
            {list.status === 'failed' && <p>一覧を読み込めませんでした。窓を閉じて、もう一度開いてください。</p>}
            {list.status === 'ok' && list.value.length === 0 && <p>結び付けを待つ問診はありません。</p>}
            {list.status === 'ok' && (
              <PickList
                label="結び付けを待つ問診" items={list.value} keyOf={(w) => w.questionnaireId} selected={selected} disabled={locked} onSelect={choose}
                render={(w) => (
                  <>
                    <span>{formatDateTime(w.unlinkedAt)} 取り消し　{staffName(w.unlinkedBy)}</span>
                    <span>画像 {w.imageCount}枚・書き写し {w.hasEntry ? 'あり' : 'なし'}</span>
                    <span>理由：{w.reason}</span>
                  </>
                )}
              />
            )}
          </div>
          <div className={styles.stack}>
            {selected === null && <p>左の一覧から問診を選ぶと、画像と書き写しを出します。</p>}
            {selected !== null && detail.status === 'loading' && <p>問診を読み込んでいます…</p>}
            {selected !== null && detail.status === 'failed' && <p>選んだ問診を読み込めませんでした。別の受付へ結び付けられたかもしれません。窓を閉じて、もう一度開いてください。</p>}
            {d !== null && (
              <>
                <ImageViewer key={d.questionnaireId} images={images} urlOf={(id) => waitingImageUrl(d.questionnaireId, id)} selected={picked} onSelect={setPicked} seen={seen} onSeen={(id) => setSeen((s) => new Set(s).add(id))} />
                {images.length === 0 && <p>画像はありません。</p>}
                <EntryLines lines={linesOf(versionOf(d))} names={(name) => `${name}（申告）`} />
              </>
            )}
          </div>
        </div>
      </DialogBody>
      {(d === null || images.length > 0) && <AckBox checked={checked} disabled={locked || d === null || unseen !== ''} onChange={(on) => setAcked(on ? key : null)} />}
    </Frame>
  )
}

export function TransferDialog({ patient, operation, onCheck, onClose, receptionText, q, onTransfer }: Common & { receptionText: string; /** 移す先の問診（なければ、移すと新しくできる）。 */ q: Questionnaire | null; onTransfer: (sourceImageId: string) => void }) {
  const list = useLoaded<MisfiledImage[]>('list', readMisfiled)
  const [selected, setSelected] = useState<string | null>(null)
  const [seen, setSeen] = useState<string | null>(null)
  const [acked, setAcked] = useState<string | null>(null)
  const [actual, setActual] = useState(false)
  const locked = operation !== null
  const image = list.value?.find((i) => i.imageId === selected) ?? null
  const loaded = useImage(image === null ? null : misfiledImageUrl(image.imageId))
  const isSeen = image !== null && seen === image.imageId && loaded.status === 'ok'
  const checked = isSeen && acked === image.imageId
  const reasonText = image === null ? '画像を選んでいません。' : !isSeen ? '選んだ画像がまだ出ていません。' : !checked ? notAcked : null
  return (
    <Frame
      name="transfer" wide title="取り除いた画像を、この問診に移す" patient={patient} patientLabel="対象の患者（移す先）" context={receptionText === '' ? null : <DialogContext><span>{receptionText}</span></DialogContext>}
      action="この問診へ移す" busyText="画像を移しています…" cannot={reasonText === null ? null : `移せない理由：${reasonText}`} operation={operation} onCheck={onCheck} onClose={onClose} onRun={() => image !== null && onTransfer(image.imageId)}
    >
      <p>
        {q === null
          ? 'この受付に、まだ問診はありません。選んだ画像を移すと、この患者の問診が新しくでき、「未確認」から始まります。'
          : `選んだ画像を、この患者の問診に移します。${q.confirmation.state === 'unconfirmed' ? '確認は「未確認」のままです。' : '移すと、この問診の確認は「未確認（変更あり）」になります。'}`}
      </p>
      <DialogBody label="移す先を待つ画像">
        <div className={styles.compare}>
          <div>
            {list.status === 'loading' && <p>一覧を読み込んでいます…</p>}
            {list.status === 'failed' && <p>一覧を読み込めませんでした。窓を閉じて、もう一度開いてください。</p>}
            {list.status === 'ok' && list.value.length === 0 && <p>移す先を待つ画像はありません。</p>}
            {list.status === 'ok' && (
              <PickList
                label="移す先を待つ画像" items={list.value} keyOf={(i) => i.imageId} selected={selected} disabled={locked}
                onSelect={(id) => {
                  if (id === selected) return
                  setSelected(id)
                  setSeen(null)
                  setAcked(null)
                }}
                render={(i) => (
                  <>
                    <span>{imageKindText[i.kind]}　{i.width}×{i.height} 画素</span>
                    <span>{formatDateTime(i.removedAt)} 取り除き　{staffName(i.removedBy)}</span>
                    <span>理由：別の患者のもの{i.reason === null ? '' : `：${i.reason}`}</span>
                  </>
                )}
              />
            )}
          </div>
          <div className={styles.stack}>
            {image === null ? (
              <p>左の一覧から画像を選ぶと、ここに出します。</p>
            ) : (
              <>
                <SizeToggle actual={actual} onChange={setActual} />
                <ImageFrame loaded={loaded} alt={`移す画像（${imageKindText[image.kind]}、${formatTime(image.removedAt)} 取り除き）`} actual={actual} onSeen={() => setSeen(image.imageId)} />
              </>
            )}
          </div>
        </div>
      </DialogBody>
      <AckBox checked={checked} disabled={locked || !isSeen} onChange={(on) => setAcked(on && image !== null ? image.imageId : null)} />
    </Frame>
  )
}
