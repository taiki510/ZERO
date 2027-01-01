// 取消の前の確かめの窓D5（docs/specs/diseases-ui.md 14.3・14.10。REQ-406 の19。重い操作）。見本 design/mocks/dc-confirm*.html。
// 状態（取消の前の読みの応答・入力・送信の段）は面D1（DiseasePanel）が持ち、この部品は出すだけにする（送り直し・閉じた後の扱いを面D1 が受け持つため）。
// 窓の内容は取消の前の読みの値だけで書き、一覧の行の値で書き換えない（DU-9）。患者の枠は帯2と同じ値（DU-5）。
import { ReopenText } from '../records/ReopenText'
import { useId, type ReactNode } from 'react'
import type { PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import type { StatusLabels } from '../reception/api'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, Mark, Notice, PatientNumber, Table, TextArea, ZeroLook, formatTime } from '../ui'
import type { CancelBody, CancelCause, CancellationPreview } from './api'
import {
  cancelBlockers,
  noAddableAckText,
  noAddableNotice,
  olderAckText,
  olderDiseaseNotice,
  otherEncounterTag,
  requiredAcks,
  sentNotice,
  thisEncounterTag,
} from './cancelText'
import { changeKindLabels, formatAt, formatDay, outcomeLabels, uncodedMark } from './format'
import styles from './CancelDialog.module.css'

/** 取消の前の読みの見え方。failed は窓に出す文と、［読み直す］を置くか。 */
export type CancelPreviewView = { phase: 'loading' } | { phase: 'failed'; text: string; canReread: boolean } | { phase: 'ok'; data: CancellationPreview }

/** 窓D5 の状態（面D1 が持つ）。requestId は窓を開くたびに作り、結果が分からない間の送り直しでは同じものを使う。 */
export type CancelState = {
  /** 押した行（DU-3 で照らした一覧の行）。窓を開いている間は差し替えない。 */
  readonly diseaseId: string
  readonly requestId: string
  readonly preview: CancelPreviewView
  readonly cause: CancelCause | null
  readonly reason: string
  readonly acks: { readonly older: boolean; readonly noAddable: boolean }
  readonly phase: 'input' | 'sending' | 'unknown'
  /** 409 disease-version-conflict の後（今の版の番号）。 */
  readonly conflict: { readonly currentVersionNumber: number | null } | null
  readonly reasonError: string | null
  readonly causeError: string | null
  /** 結果が分からない取消の本文（同じ本文で送り直す）。 */
  readonly sentBody: CancelBody | null
}

type Props = {
  state: CancelState
  patient: PatientDetail
  /** 画面X の受付の見出しの診療科・担当医（応答の先頭の encounterId を照らした後に使う。DU-9）。 */
  department: string
  physician: string
  statusLabels: StatusLabels
  /** 医療機関の地域（Asia/Tokyo）の今日（YYYY-MM-DD）。 */
  today: string
  onChange: (patch: Partial<Pick<CancelState, 'cause' | 'reason' | 'acks'>>) => void
  onCancel: () => void
  onSend: () => void
  onReread: () => void
}

export const cancelUnknownText = '取消にできたかどうか確かめられませんでした。［取消にできたか確かめる］を押してください（同じ内容でもう一度送ります。二重には取消になりません）。'

export function CancelDialog({ state, patient, department, physician, statusLabels, today, onChange, onCancel, onSend, onReread }: Props) {
  const name = useId()
  const sending = state.phase === 'sending'
  const unknown = state.phase === 'unknown'
  const preview = state.preview
  const data = preview.phase === 'ok' ? preview.data : null
  const need = data === null ? { older: false, noAddable: false } : requiredAcks(data, today)
  const missingAcks = (need.older && !state.acks.older ? 1 : 0) + (need.noAddable && !state.acks.noAddable ? 1 : 0)
  const blockers = data === null || state.phase !== 'input' ? null : cancelBlockers({ cause: state.cause, reason: state.reason, missingAcks })
  const locked = state.phase !== 'input'

  let action: ReactNode = null
  if (unknown) {
    action = (
      <Button variant="heavy" onClick={onSend}>
        取消にできたか確かめる
      </Button>
    )
  } else if (data !== null) {
    action = (
      <Button variant="heavy" busy={sending} busyText="取消にしています…" disabled={blockers !== null} onClick={onSend}>
        取消にする
      </Button>
    )
  }

  return (
    <ZeroLook>
      <Dialog title="病名を取消にする" onCancel={sending ? undefined : onCancel} focusTitle fit>
        <DialogPatient
          label="対象の患者："
          name={patient.name}
          nameKana={patient.nameKana}
          patientNumber={<PatientNumber value={patient.patientNumber} />}
          birth={formatBirth(patient.birthDate, patient.age)}
          sex={sexLabels[patient.sex]}
          marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
        />
        {data !== null && (
          <DialogContext>
            <p className={styles.line}>
              {`操作している受付：${formatDay(data.encounter.serviceDate)} ${formatTime(data.encounter.acceptedAt)} 受付${data.encounter.serviceDate === today ? '（本日）' : ''}　${department}　${physician}　${statusLabels[data.encounter.status]}`}
            </p>
          </DialogContext>
        )}
        <p className={styles.line}>次の病名を取消にします。取消にした病名は元に戻せません。</p>
        <DialogBody label="取消にする病名と確かめ">
            {state.conflict !== null && (
              <Notice kind="warning">この病名は、別の画面で変えられています（今は第{state.conflict.currentVersionNumber ?? '?'}版）。取消にはしていません。</Notice>
            )}
            {preview.phase === 'loading' && <p role="status">取消の前の確認を読み込んでいます…</p>}
            {preview.phase === 'failed' && (
              <>
                <Notice kind="error"><ReopenText>{preview.text}</ReopenText></Notice>
                {preview.canReread && (
                  <p>
                    <Button onClick={onReread}>読み直す</Button>
                  </p>
                )}
              </>
            )}
            {data !== null && (
              <Content
                data={data}
                today={today}
                statusLabels={statusLabels}
                state={state}
                need={need}
                locked={locked}
                radioName={name}
                onChange={onChange}
              />
            )}
        </DialogBody>
        {unknown && <Notice kind="warning">{cancelUnknownText}</Notice>}
        {blockers !== null && <DialogCannot>{blockers}</DialogCannot>}
        <DialogActions
          cancel={
            <Button disabled={sending} onClick={onCancel}>
              やめる
            </Button>
          }
          action={action}
        />
      </Dialog>
    </ZeroLook>
  )
}

type VersionRow = CancellationPreview['versions'][number]

function Content({
  data,
  today,
  statusLabels,
  state,
  need,
  locked,
  radioName,
  onChange,
}: {
  data: CancellationPreview
  today: string
  statusLabels: StatusLabels
  state: CancelState
  need: { older: boolean; noAddable: boolean }
  locked: boolean
  radioName: string
  onChange: Props['onChange']
}) {
  const d = data.disease
  const created = data.createdEncounter.createdInThisEncounter
    ? thisEncounterTag(data.createdEncounter.serviceDate, today)
    : otherEncounterTag(data.createdEncounter.serviceDate, today, ['操作している受付と別'])
  const addable = data.addableEncounters.map((a) =>
    a.encounterId === data.encounterId ? thisEncounterTag(a.serviceDate, today, [statusLabels[a.status]]) : otherEncounterTag(a.serviceDate, today, [statusLabels[a.status]]),
  )
  const older = olderDiseaseNotice(data, today)
  const sent = sentNotice(data)
  const versions = [...data.versions].sort((a, b) => b.versionNumber - a.versionNumber)
  return (
    <div className={styles.content}>
      <table className={styles.kv}>
        <tbody>
          <tr>
            <th scope="row">取消にする病名</th>
            <td>
              <span className={d.coded ? styles.disease : `${styles.disease} ${styles.uncoded}`}>{d.displayName}</span>
              {!d.coded && (
                <>
                  {' '}
                  <Mark kind="neutral">{uncodedMark}</Mark>
                </>
              )}
              <br />
              {`疑い：${d.suspected ? 'あり' : 'なし'}　主病：${d.primary ? 'はい' : 'いいえ'}　開始日 ${formatDay(d.startedOn)}　転帰：${d.outcome === 'none' ? '継続' : `${outcomeLabels[d.outcome]} ${formatDay(d.outcomeOn)}`}`}
            </td>
          </tr>
          <tr>
            <th scope="row">付いた受付・版</th>
            <td>{`${created}　第${d.versionNumber}版（版は${data.versions.length}つ）`}</td>
          </tr>
          {addable.length > 0 && (
            <tr>
              <th scope="row">付け直せる受付</th>
              <td>{addable.join('、')}</td>
            </tr>
          )}
        </tbody>
      </table>
      {older !== null && <Notice kind="warning">{older}</Notice>}
      {need.noAddable && <Notice kind="warning">{noAddableNotice}</Notice>}
      {sent !== null && <Notice kind="warning">{sent}</Notice>}
      <fieldset className={styles.radios}>
        <legend className={styles.title}>区分</legend>
        <label>
          <input type="radio" name={radioName} checked={state.cause === 'mixup'} disabled={locked} onChange={() => onChange({ cause: 'mixup' })} /> 取り違え（別の患者・別の受付に付けた）
        </label>
        <label>
          <input type="radio" name={radioName} checked={state.cause === 'other'} disabled={locked} onChange={() => onChange({ cause: 'other' })} /> その他（二重に付けたなど）
        </label>
        {state.causeError !== null && <p className={styles.error}>{state.causeError}</p>}
      </fieldset>
      <TextAreaRow value={state.reason} error={state.reasonError} disabled={locked} onChange={(reason) => onChange({ reason })} />
      {need.older && (
        <label className={styles.ack}>
          <input type="checkbox" checked={state.acks.older} disabled={locked} onChange={(e) => onChange({ acks: { ...state.acks, older: e.target.checked } })} /> {olderAckText}
        </label>
      )}
      {need.noAddable && (
        <label className={styles.ack}>
          <input type="checkbox" checked={state.acks.noAddable} disabled={locked} onChange={(e) => onChange({ acks: { ...state.acks, noAddable: e.target.checked } })} /> {noAddableAckText}
        </label>
      )}
      {versions.length >= 2 && (
        <Table<VersionRow>
          caption="版の履歴（新しい順）"
          columns={[
            { key: 'v', header: '版', cell: (v) => `第${v.versionNumber}版${v.versionNumber === d.versionNumber ? '（今の版）' : ''}`, noWrap: true },
            { key: 'k', header: '変わり方', cell: (v) => changeKindLabels[v.changeKind] },
            { key: 'd', header: '確定した受付の日', cell: (v) => formatDay(v.serviceDate), noWrap: true },
            { key: 'f', header: '確定', cell: (v) => formatAt(v.finalizedAt), noWrap: true },
          ]}
          rows={versions}
          rowKey={(v) => String(v.versionNumber)}
          rowLabel={(v) => `第${v.versionNumber}版`}
          emptyText="版はありません"
        />
      )}
    </div>
  )
}

/** 理由の欄（複数行。Enter は改行）。入れる前から決まりを欄の名前に書く（UI-6-4）。 */
function TextAreaRow({ value, error, disabled, onChange }: { value: string; error: string | null; disabled: boolean; onChange: (v: string) => void }) {
  return (
    <TextArea label="理由（1〜500文字。空白だけは入れられません）" rows={3} value={value} error={error} disabled={disabled} onChange={(e) => onChange(e.target.value)} />
  )
}
