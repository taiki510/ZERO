// 栄養指導の記録の確かめの窓：確定・訂正の確定・取消・破棄（docs/specs/nutrition-records.md 15.6・15.7・15.11）。
// 結果が分からないときは「していない」と言い切らず、同じ要求（同じ本文・同じ requestId）で確かめ直し、記録を読み直した状態で決める。
import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { ForbiddenError, type ApiResult, type PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import type { NutritionRequestDetail } from '../nutritionRequests/api'
import { WrittenText } from '../nutritionRequests/RequestParts'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, formatDateTime, formatTime, Mark, Notice, PatientNumber, TextArea, ZeroLook } from '../ui'
import { discardDraft, finalizeRecord, voidRecord, type EncounterView, type FinalizedRecord, type RequestLink } from './api'
import type { Outcome } from './conclusion'
import { fieldLabels, isDirty, isStartTime, letterNames, letters, type Editing } from './draftEdit'
import styles from './nutrition.module.css'
import { SoapList } from './RecordParts'
import { encounterText, formText, isUnclear, minutesText, requestText, staffName } from './text'
import type { Read } from './useReads'

export type RecordWindow =
  | { readonly kind: 'finalize'; readonly editing: Editing; readonly current: FinalizedRecord | null; /** 選ばなかった文が残っていることの注意（#1598）。 */ readonly cautions: readonly string[] }
  | { readonly kind: 'void'; readonly record: FinalizedRecord }
  | { readonly kind: 'discard'; readonly editing: Editing }

type Props = {
  window: RecordWindow
  patient: PatientDetail
  encounter: EncounterView
  request: Read<NutritionRequestDetail> | null
  now: string
  onCancel: () => void
  onOutcome: (o: Outcome) => void
  /** 結果が分からない後の確かめ：記録を読み直して状態で決める。読めなければ false（窓は開いたまま）。outcome は送り直しの結果（分からなければ null）。 */
  onCheck: (outcome: Outcome | null) => Promise<boolean>
  onFailure: (error: unknown) => void
}

const words = {
  finalize: { unclear: '確定できたか確かめられませんでした。', state: '「確定」になっているか', check: '確定されたか確かめる' },
  void: { unclear: '取消できたか確かめられませんでした。', state: '「取消」になっているか', check: '取消されたか確かめる' },
  discard: { unclear: '破棄できたか確かめられませんでした。', state: '下書きが残っているか', check: '破棄されたか確かめる' },
} as const

const titleOf = (w: RecordWindow): string => {
  if (w.kind === 'void') return '栄養指導の記録を取消にする'
  if (w.kind === 'finalize') return w.editing.versionNumber > 1 ? '栄養指導の記録の訂正を確定する' : '栄養指導の記録を確定する'
  return w.editing.versionNumber > 1 ? '訂正をやめる（下書きを破棄）' : '栄養指導の下書きを破棄する'
}
const actionOf = (w: RecordWindow): string => (w.kind === 'void' ? '取消にする' : w.kind === 'discard' ? '破棄する' : w.editing.versionNumber > 1 ? '訂正を確定する' : '確定する')

const busyOf = (w: RecordWindow): string => (w.kind === 'void' ? '取消にしています…' : w.kind === 'discard' ? '破棄しています…' : '確定しています…')

export function RecordWindowDialog({ window: w, patient, encounter, request, now, onCancel, onOutcome, onCheck, onFailure }: Props) {
  const [reason, setReason] = useState('')
  const [phase, setPhase] = useState<'ask' | 'unclear'>('ask')
  const [checkFailed, setCheckFailed] = useState(false)
  const [sending, setSending] = useState(false)
  const inFlight = useRef(false)
  const alive = useRef(true)
  const [requestId] = useState(() => crypto.randomUUID())
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  const word = words[w.kind]
  const needsReason = w.kind !== 'finalize'

  const send = async (): Promise<ApiResult<{ readonly at: string }>> => {
    const target = { patientId: patient.patientId, encounterId: encounter.encounterId }
    if (w.kind === 'finalize') return finalizeRecord(w.editing.recordId, { ...target, requestId, versionNumber: w.editing.versionNumber, attemptNumber: w.editing.attemptNumber, expectedRevision: w.editing.revision })
    if (w.kind === 'void') return voidRecord(w.record.recordId, { ...target, requestId, versionId: w.record.versionId, reason })
    return discardDraft(w.editing.recordId, { ...target, versionNumber: w.editing.versionNumber, attemptNumber: w.editing.attemptNumber, expectedRevision: w.editing.revision, reason })
  }

  const run = async () => {
    if (inFlight.current) return
    inFlight.current = true
    setSending(true)
    setCheckFailed(false)
    let outcome: Outcome | null = null
    try {
      const r = await send()
      if (r.ok) outcome = { kind: 'done', at: r.value.at }
      else if (!isUnclear(r.problem)) outcome = { kind: 'refused', problem: r.problem }
    } catch (e) {
      if (!alive.current) return
      onFailure(e)
      if (e instanceof ForbiddenError) outcome = { kind: 'denied' }
    }
    if (!alive.current) return
    // 一度でも結果が分からなくなった後は、断り（400・403・404・409）でも「していない」と決めず、断りの符号と、記録を読み直した状態で決める
    if (phase === 'unclear') {
      const settled = await onCheck(outcome)
      if (!alive.current) return
      if (!settled) setCheckFailed(true)
    } else if (outcome !== null) onOutcome(outcome)
    else setPhase('unclear')
    inFlight.current = false
    setSending(false)
  }

  // 窓は画面の外（body）に置く：スクロールする面の中に置くと、その面で切れる（EnrollDialog と同じ）
  return createPortal(
    <ZeroLook>
      <Dialog title={titleOf(w)} onCancel={sending || phase === 'unclear' ? undefined : onCancel} focusTitle>
        <DialogPatient name={patient.name} nameKana={patient.nameKana} patientNumber={<PatientNumber value={patient.patientNumber} />} birth={formatBirth(patient.birthDate, patient.age)} sex={sexLabels[patient.sex]} />
        <DialogContext>{encounterText(encounter, now)}</DialogContext>
        {w.kind === 'finalize' && <FinalizeBody window={w} request={request} now={now} />}
        {w.kind === 'void' && <VoidBody record={w.record} now={now} />}
        {w.kind === 'discard' && <DiscardBody editing={w.editing} request={request} now={now} />}
        {needsReason && (
          <TextArea
            label={w.kind === 'void' ? '取消の理由（必須。500文字まで）' : '破棄の理由（必須。500文字まで）'}
            rows={2}
            maxLength={500}
            fill
            readOnly={sending || phase === 'unclear'}
            value={reason}
            hint={w.kind === 'void' && phase === 'ask' ? '取り違えた相手の患者の氏名・患者IDを書かないでください（理由は、この患者の記録を読める職員に見えます）。' : undefined}
            onChange={(e) => setReason(e.target.value)}
          />
        )}
        {phase === 'unclear' && (
          <Notice kind="warning">
            {word.unclear}［{word.check}］を押して、{word.state}を確かめてください。{checkFailed && 'まだ確かめられません。通信を確かめて、もう一度押してください。'}
          </Notice>
        )}
        <DialogActions
          cancel={
            <Button disabled={sending} onClick={phase === 'unclear' ? () => onCheckLater() : onCancel}>
              やめる
            </Button>
          }
          action={
            <Button variant="heavy" busy={sending} busyText={phase === 'unclear' ? '確かめています…' : busyOf(w)} disabled={needsReason && reason.trim() === ''} onClick={() => void run()}>
              {phase === 'unclear' ? word.check : actionOf(w)}
            </Button>
          }
        />
      </Dialog>
    </ZeroLook>,
    document.body,
  )

  /** 送り直さずに閉じる：閉じた後も、結果が分からないままの記録に操作させないよう、読み直した状態を出す。 */
  function onCheckLater() {
    void (async () => {
      setSending(true)
      const settled = await onCheck(null)
      if (!alive.current) return
      if (!settled) setCheckFailed(true)
      setSending(false)
    })()
  }
}

/** 指導を始めた時刻・時間・形の枠（内容の区画の外。スクロールで隠れない）。 */
function When({ at, minutes, form, caution }: { at: string; minutes: number | null; form: string | null; caution: boolean }) {
  return (
    <div className={styles.when}>
      <span>
        指導を始めた時刻 <b>{formatDateTime(at)}</b>
      </span>
      <span>
        時間 <b>{minutesText(minutes)}</b>
      </span>
      <span>
        形 <b>{formText(form)}</b>
      </span>
      {caution && <Mark kind="caution">書き始めた時刻のままです。違うときは［やめる］で戻って直してください</Mark>}
    </div>
  )
}

function RequestPurpose({ link, request, now }: { link: RequestLink | null; request: Read<NutritionRequestDetail> | null; now: string }) {
  if (link === null) return <p>依頼なし</p>
  return (
    <>
      <p>依頼：{requestText(link, now)}</p>
      <p>
        <span className={styles.key}>依頼の目的</span>
        {request?.kind === 'ok' ? <WrittenText text={request.value.purpose} /> : request?.kind === 'loading' ? '読み込んでいます…' : '読み込めませんでした。左の「依頼」で確かめてください。'}
      </p>
    </>
  )
}

function FinalizeBody({ window: w, request, now }: { window: RecordWindow & { kind: 'finalize' }; request: Read<NutritionRequestDetail> | null; now: string }) {
  const e = w.editing
  // 出すのは保存できた内容（サーバーにある、確定される内容）。画面の入力ではない（#1129 の取り違え）
  const s = e.saved
  return (
    <>
      <p>{e.versionNumber > 1 ? `次のとおり訂正します。第${e.versionNumber - 1}版は「訂正済み」として残ります。` : '次の内容を確定します。確定した後に直すときは、理由を書いて訂正します。'}</p>
      <When at={s.clinicalAt} minutes={s.guidanceMinutes} form={s.guidanceForm} caution={isStartTime(e, formatTime(s.clinicalAt))} />
      <DialogBody label="確定する内容">
        {w.cautions.map((text) => (
          <Notice key={text} kind="warning">
            {text}
          </Notice>
        ))}
        <RequestPurpose link={e.nutritionRequest} request={request} now={now} />
        {e.versionNumber > 1 && <p>訂正の理由：{s.reason}</p>}
        {w.current === null ? <SoapList soap={s} /> : <Differences before={w.current} after={e} />}
      </DialogBody>
    </>
  )
}

/** 今の版と訂正の後の違い（record-corrections.md 16.4）。変わらない欄も全文を出す（確定するのは4欄の全部）。 */
function Differences({ before, after }: { before: FinalizedRecord; after: Editing }) {
  const s = after.saved
  const rows: { name: string; from: string; to: string }[] = [
    { name: '指導を始めた時刻', from: formatDateTime(before.clinicalAt), to: formatDateTime(s.clinicalAt) },
    { name: '時間', from: minutesText(before.guidanceMinutes), to: minutesText(s.guidanceMinutes) },
    { name: '形', from: formText(before.guidanceForm), to: formText(s.guidanceForm) },
    ...letters.map((k) => ({ name: fieldLabels[k], from: before[k], to: s[k] })),
  ]
  const changed = rows.filter((r) => r.from !== r.to)
  const same = rows.filter((r) => r.from === r.to)
  return (
    <>
      {changed.length === 0 && <Notice kind="warning">第{before.versionNumber}版から変わったところはありません。</Notice>}
      {changed.length > 0 && (
        <table className={styles.diff}>
          <thead>
            <tr>
              <th scope="col">変えたところ</th>
              <th scope="col">今の版（第{before.versionNumber}版）</th>
              <th scope="col">訂正の後（第{after.versionNumber}版）</th>
            </tr>
          </thead>
          <tbody>
            {changed.map((r) => (
              <tr key={r.name}>
                <th scope="row">{r.name}</th>
                <td>
                  <WrittenText text={r.from} />
                </td>
                <td>
                  <WrittenText text={r.to} />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      <p>変わらないところ：{same.map((r) => r.name).join('、') || 'なし'}</p>
      {letters
        .filter((k) => before[k] === s[k])
        .map((k) => (
          <p key={k}>
            <span className={styles.key}>{letterNames[k]}</span>
            <WrittenText text={s[k]} />
          </p>
        ))}
    </>
  )
}

function VoidBody({ record: r, now }: { record: FinalizedRecord; now: string }) {
  return (
    <>
      <p>
        次の記録を取消にします。取消は元に戻せません。記録は「取消」の印を付けて残ります。
        {r.nutritionRequest !== null && '依頼した医師がこの記録を読んでいたときは、医師の画面に「取消」と出ます。'}
        別の患者に書いていたときは、取消の後、正しい患者を開いて新しく書いてください。
      </p>
      <When at={r.clinicalAt} minutes={r.guidanceMinutes} form={r.guidanceForm} caution={false} />
      <DialogBody label="取消にする記録">
        <p>書いた人：{staffName(r.author)}</p>
        <p>依頼：{requestText(r.nutritionRequest, now)}</p>
        <SoapList soap={r} />
      </DialogBody>
    </>
  )
}

function DiscardBody({ editing: e, request, now }: { editing: Editing; request: Read<NutritionRequestDetail> | null; now: string }) {
  const correction = e.versionNumber > 1
  const s = e.saved
  // 「記録なし」に戻ると書くのは、この依頼に、この下書きのほかの記録がないと読めたときだけ
  const returns = !correction && e.nutritionRequest !== null && request?.kind === 'ok' && request.value.records.finalizedCount === 0 && request.value.records.openDraftCount <= 1
  return (
    <>
      <p>
        {correction ? `訂正をやめて、この下書きを破棄します。今の記録は第${e.versionNumber - 1}版のままです。` : '次の下書きを破棄します。破棄した下書きは元に戻せません。'}
        {returns && '依頼は「引き受け済み（記録なし）」に戻ります。'}
        {isDirty(e) && '保存していない入力も失われます。'}
      </p>
      <When at={s.clinicalAt} minutes={s.guidanceMinutes} form={s.guidanceForm} caution={false} />
      <DialogBody label="破棄する下書き">
        <p>依頼：{requestText(e.nutritionRequest, now)}</p>
        <SoapList soap={s} />
      </DialogBody>
    </>
  )
}
