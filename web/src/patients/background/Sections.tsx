// 画面Cの節K1（アレルギー）・節K2（既往歴・他院の処方薬）と、確かめのダイアログK3（docs/specs/patient-background.md 13.4〜13.9節）。
// 状態は文字のラベルで出し、「未確認」には「（記録がありません）」を添える。見える範囲の外の分類は「この職種では表示しない」とだけ出す。
// 読み込み中・読み込めなかった・3分を超えて読み直せていないときは、分類の行・件・「なし」・操作を出さない（13.9）。
// 操作の出し分けは表示の補助で、許可はサーバーが決める。書き込みの応答（2xx・409）の後は R3 で読み直す。409 のときは入力を残す（13.7）。
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { useHasPermission } from '../../auth/permissions'
import { UnauthorizedError } from '../../auth/session'
import { ForbiddenError, NetworkError, type ApiResult, type PatientId } from '../api'
import { formatDate, formatPatientNumber } from '../format'
import { Dialog, Notice } from '../../ui'
import {
  allergySources,
  categoryLabels,
  categoryOrder,
  confirmNone,
  correctEntry,
  createAllergy,
  createMedical,
  discontinueEntry,
  medicalSources,
  readBackground,
  reconfirmEntry,
  reconfirmNone,
  retractEntry,
  sourceLabels,
  parseAllergies,
  parseMedical,
  type AllergyEntry,
  type Allergies,
  type Category,
  type HistoryItem,
  type MedicalBackground,
  type MedicalEntry,
  type MedicalSection,
  type MedicalSectionState,
  type NoneConfirmation,
  type WriteMeta,
} from './api'
import { medicalStatusLine, tokyoDateTime } from './text'
import { hhmm, type ReadView } from './useBackgroundRead'

type Who = { readonly patientId: PatientId; readonly name: string; readonly patientNumber: string; readonly accessReason: string | null }

const staffName = (s: { displayName: string | null }) => s.displayName ?? '（職員）'


const newRequestId = () => crypto.randomUUID()

/** 書き込みの結果を職員に見せる文にする（13.7節）。null は成功。 */
function conflictText(type: string, status: number): string {
  switch (type) {
    case 'version-conflict':
      return 'ほかの職員か別の画面で、先に記録が変わりました。最新の内容を読み直しました。入力は残してあります。確かめてからもう一度操作してください。'
    case 'background-entries-exist':
      return 'この分類には記録があるので「なし（確認済み）」にできません。'
    case 'background-entry-retracted':
      return 'この記録は既に取り消されています。最新の内容を読み直しました。'
    case 'background-entry-discontinued':
      return 'この薬は既に服用終了になっています。最新の内容を読み直しました。'
    case 'none-confirmation-not-effective':
      return '「なし（確認済み）」は効力を失っています（後に記録があります）。最新の内容を読み直しました。'
    case 'background-section-immutable':
      return '分類は変えられません。取り消して、正しい分類で記録し直してください。'
    case 'request-id-reused':
      return 'この記録は既に別の内容で受け付けています。最新の内容を確かめてから、もう一度入力してください。'
    case 'patient-mismatch':
      return '開いている患者と違う患者への記録として拒まれました。何も記録していません。患者を確かめてください。'
    case 'commit-outcome-unknown':
      return '記録できたかどうか分かりません。もう一度同じ操作をすると、二重には記録されません。'
    default:
      return status === 400 ? '入力を確かめてください。' : '記録できませんでした。時間をおいてもう一度操作してください。'
  }
}

type Outcome = { ok: true } | { ok: false; message: string; errors: Record<string, string>; conflict: boolean }

/** 確かめのダイアログの入力（取り消しの理由・服用終了の時期・「なし」の出どころ）。409 でダイアログを閉じても残す（13.7節）。 */
export type DialogInputs = { readonly reason: string; readonly ended: string; readonly source: string }
const noInputs: DialogInputs = { reason: '', ended: '', source: '' }

/** 409 で閉じたダイアログの入力を、同じ操作の対象（件・分類）のダイアログを開き直したときに戻すための鍵。 */
type Kept = { readonly key: string; readonly inputs: DialogInputs }

/** 知らせを出したら、知らせにフォーカスを置く（13.7節。ダイアログを閉じて元の要素が無くなったとき。UI-7-6）。 */
function useFocusOnNotice(message: { kind: 'done' | 'error'; text: string; focus?: boolean } | null) {
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (message?.focus === true) ref.current?.focus()
  }, [message])
  return ref
}

/** 書き込みを送り、結果を Outcome にする。401 は onUnauthorized、通信の失敗は「分からない」として扱う。 */
async function send(run: () => Promise<ApiResult<WriteMeta>>, onUnauthorized: () => void): Promise<Outcome> {
  try {
    const r = await run()
    if (r.ok) return { ok: true }
    return { ok: false, message: conflictText(r.problem.type, r.problem.status), errors: r.problem.errors, conflict: r.problem.status === 409 }
  } catch (e) {
    if (e instanceof UnauthorizedError) {
      onUnauthorized()
      return { ok: false, message: '', errors: {}, conflict: false }
    }
    if (e instanceof ForbiddenError) return { ok: false, message: 'この操作をする権限がありません。', errors: {}, conflict: false }
    if (e instanceof NetworkError) return { ok: false, message: '記録できたかどうか分かりません。通信を確かめて、もう一度同じ操作をしてください（二重には記録されません）。', errors: {}, conflict: false }
    return { ok: false, message: '記録できませんでした。時間をおいてもう一度操作してください。', errors: {}, conflict: false }
  }
}

function SourceSelect({ id, value, onChange, sources }: { id: string; value: string; onChange: (v: string) => void; sources: readonly string[] }) {
  return (
    <select id={id} value={value} onChange={(e) => onChange(e.target.value)}>
      <option value="">選んでください</option>
      {sources.map((s) => (
        <option key={s} value={s}>
          {sourceLabels[s]}
        </option>
      ))}
    </select>
  )
}

function NoneLine({ none, withLastChecked }: { none: NoneConfirmation; withLastChecked: boolean }) {
  return (
    <span>
      確認日 {formatDate(none.confirmedOn)}　出どころ：{sourceLabels[none.source] ?? none.source}　確認：{staffName(none.confirmedBy)}
      {withLastChecked && none.lastCheckedOn !== null && `　最終確認 ${formatDate(none.lastCheckedOn)}`}
    </span>
  )
}

/** 読めない・読み直せていないときに節の中身の代わりに出す（13.9）。 */
/** 節の見出しの隣に出す対象の患者（UI-3-7）。見出し（h2）には入れず、節の名前（aria-labelledby）には含める。
 * 患者画面の見出し（h1）と同じ「患者ID」の見出しを増やさないため。 */
function SectionWho({ id, who }: { id: string; who: Who }) {
  return (
    <span id={id} className="background-who">
      ：{who.name}（患者ID {formatPatientNumber(who.patientNumber)}）
    </span>
  )
}

function Unreadable({ title, view, onReread }: { title: string; view: ReadView<unknown>; onReread: () => void }) {
  if (view.phase === 'loading') return <p role="status">{title}を読み込んでいます…</p>
  const text = view.phase === 'stale' ? `読み直せていません（最後に読めたのは ${hhmm(view.lastReadAt)}）` : '読み込めなかった（記録がないのではない）'
  return (
    <div className="notice notice-error" role="alert">
      <strong className="notice-label">エラー：</strong>
      {title}：{text}
      <button type="button" onClick={onReread}>
        読み直す
      </button>
    </div>
  )
}

function HistoryList({ items, groupLabel }: { items: readonly HistoryItem[]; groupLabel: (g: string) => string }) {
  const kindText = (h: HistoryItem) => {
    if (h.kind === 'state_event') {
      switch (h.eventKind) {
        case 'none_confirmed':
          return `なし（確認済み）を記録　出どころ：${sourceLabels[h.source ?? ''] ?? h.source ?? ''}`
        case 'none_reconfirmed':
          return 'なし（確認済み）：変わりないと記録'
        case 'entry_created':
          return '記録を追加（「なし」はこの時点で効力を失う）'
        case 'entry_retracted':
          return '記録を取り消し'
        case 'entry_discontinued':
          return '服用終了'
        default:
          return '服用終了の記録を取り消し'
      }
    }
    const change: Record<string, string> = { created: '記録', corrected: '訂正', reconfirmed: '変わりない', discontinued: '服用終了', retracted: '取消' }
    return `${change[h.changeKind ?? ''] ?? h.changeKind ?? ''}（第${h.version ?? ''}版）　${h.text}${h.retractionReason !== null ? `　理由：${h.retractionReason}` : ''}`
  }
  if (items.length === 0) return <p>履歴はありません。</p>
  return (
    <ul className="background-history">
      {items.map((h, i) => (
        <li key={i}>
          {tokyoDateTime(h.recordedAt)}　{staffName(h.recordedBy)}　［{groupLabel(h.group)}］{kindText(h)}
        </li>
      ))}
    </ul>
  )
}

// ---------- 節K1：アレルギー ----------

type AllergyDialog =
  | { kind: 'correct'; category: Category; entry: AllergyEntry; cause: string; symptom: string }
  | { kind: 'retract'; category: Category; entry: AllergyEntry }
  | { kind: 'none'; category: Category; stateEventId: string | null }

const allergyDialogKey = (d: AllergyDialog) => (d.kind === 'none' ? `none:${d.category}` : `${d.kind}:${d.entry.entryId}`)

export function AllergySection({
  who,
  view,
  onWritten,
  onReread,
  onUnauthorized,
  headingRef,
}: {
  who: Who
  view: ReadView<Allergies>
  onWritten: () => void
  onReread: () => void
  onUnauthorized: () => void
  headingRef?: React.RefObject<HTMLHeadingElement | null>
}) {
  const canRecord = useHasPermission('allergy.record')
  const canFood = useHasPermission('allergy.record.food')
  const canWrite = (c: Category) => (c === 'food' ? canFood : canRecord)
  const [adding, setAdding] = useState<{ category: Category; cause: string; symptom: string; requestId: string } | null>(null)
  const [editing, setEditing] = useState<{ category: Category; entry: AllergyEntry; cause: string; symptom: string } | null>(null)
  const [dialog, setDialog] = useState<AllergyDialog | null>(null)
  const [kept, setKept] = useState<Kept | null>(null)
  const [message, setMessage] = useState<{ kind: 'done' | 'error'; text: string; focus?: boolean } | null>(null)
  const noticeRef = useFocusOnNotice(message)
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [busy, setBusy] = useState(false)
  const [history, setHistory] = useState<readonly HistoryItem[] | 'loading' | 'failed' | null>(null)

  /** fromDialog：確かめのダイアログから送ったときの、ダイアログの鍵と入力。409 ならダイアログを閉じて入力を残す（13.7節）。 */
  const run = async (op: () => Promise<ApiResult<WriteMeta>>, done: string, after: () => void, fromDialog?: Kept) => {
    if (busy) return
    setBusy(true)
    setMessage(null)
    const r = await send(op, onUnauthorized)
    setBusy(false)
    onWritten()
    if (r.ok) {
      setErrors({})
      setKept(null)
      setMessage({ kind: 'done', text: done })
      after()
      if (history !== null) void showHistory()
    } else if (r.message !== '') {
      setErrors(r.errors)
      if (r.conflict && fromDialog !== undefined) {
        // ダイアログは開いたときの版を持つので、開いたままにすると同じ古い版で送り直して必ず 409 になり、知らせもダイアログの裏に隠れる。
        // 閉じて、読み直した最新の内容の上に知らせを出し、入力は開き直したときに戻す。訂正の入力（編集の段）は閉じずに残す。
        setDialog(null)
        setKept(fromDialog)
        setMessage({ kind: 'error', text: r.message, focus: true })
      } else {
        setMessage({ kind: 'error', text: r.message })
      }
    }
  }

  const openDialog = (d: AllergyDialog) => setDialog(d)
  const initialOf = (d: AllergyDialog): DialogInputs => (kept !== null && kept.key === allergyDialogKey(d) ? kept.inputs : noInputs)

  const showHistory = async () => {
    setHistory('loading')
    try {
      const r = await readBackground('allergies', who.patientId, who.accessReason, { history: true }, parseAllergies)
      setHistory(r.ok && r.value.patientId === who.patientId ? (r.value.history ?? []) : 'failed')
    } catch (e) {
      if (e instanceof UnauthorizedError) onUnauthorized()
      setHistory('failed')
    }
  }

  return (
    <section aria-labelledby="allergy-title allergy-who" className="panel background-section">
      <div className="background-heading">
        <h2 id="allergy-title" ref={headingRef} tabIndex={-1}>
          アレルギー
        </h2>
        <SectionWho id="allergy-who" who={who} />
        {view.phase === 'ok' && <span className="background-time">（{hhmm(view.readAt)} 時点）</span>}
      </div>
      {message !== null && (
        <div ref={noticeRef} tabIndex={-1}>
          <Notice kind={message.kind}>{message.text}</Notice>
        </div>
      )}
      {view.phase !== 'ok' ? (
        view.phase === 'off' ? null : <Unreadable title="アレルギー" view={view} onReread={onReread} />
      ) : (
        <>
          <table className="background-table">
            <thead>
              <tr>
                <th scope="col">分類</th>
                <th scope="col">状態</th>
                <th scope="col">内容</th>
                <th scope="col">操作</th>
              </tr>
            </thead>
            <tbody>
              {categoryOrder.map((category) => {
                const c = view.data.categories.find((x) => x.category === category)
                if (c === undefined) {
                  return (
                    <tr key={category}>
                      <th scope="row">{categoryLabels[category]}</th>
                      <td colSpan={3} className="background-hidden">
                        この職種では表示しない
                      </td>
                    </tr>
                  )
                }
                const writable = canWrite(category)
                return (
                  <tr key={category}>
                    <th scope="row">{categoryLabels[category]}</th>
                    <td>
                      {c.status === 'present' ? <strong className="background-present">あり</strong> : c.status === 'none_confirmed' ? 'なし（確認済み）' : '未確認（記録がありません）'}
                    </td>
                    <td>
                      {c.entries.map((e) =>
                        editing !== null && editing.entry.entryId === e.entryId ? (
                          <div key={e.entryId} className="background-form">
                            <p>分類（{categoryLabels[category]}）は変えられません。分類を誤ったときは取り消して、正しい分類で記録し直してください。</p>
                            <label>
                              原因（必須）
                              <input value={editing.cause} onChange={(ev) => setEditing({ ...editing, cause: ev.target.value })} />
                            </label>
                            <label>
                              症状
                              <input value={editing.symptom} onChange={(ev) => setEditing({ ...editing, symptom: ev.target.value })} />
                            </label>
                            <button type="button" disabled={editing.cause.trim() === ''} onClick={() => openDialog({ kind: 'correct', category: editing.category, entry: e, cause: editing.cause, symptom: editing.symptom })}>
                              訂正を確かめる
                            </button>
                            <button type="button" onClick={() => setEditing(null)}>
                              やめる
                            </button>
                          </div>
                        ) : (
                          <div key={e.entryId} className="background-entry">
                            <span>
                              {e.cause}　症状：{e.symptom ?? '記録なし'}　記録：{staffName(e.recordedBy)} {tokyoDateTime(e.recordedAt)}
                              {e.version > 1 && `　訂正あり（第${e.version}版）`}
                            </span>
                            {writable && (
                              <span className="background-actions">
                                <button type="button" onClick={() => setEditing({ category, entry: e, cause: e.cause, symptom: e.symptom ?? '' })}>
                                  直す
                                </button>
                                <button type="button" onClick={() => openDialog({ kind: 'retract', category, entry: e })}>
                                  取り消す
                                </button>
                              </span>
                            )}
                          </div>
                        ),
                      )}
                      {c.noneConfirmation !== null && <NoneLine none={c.noneConfirmation} withLastChecked={false} />}
                      {adding !== null && adding.category === category && (
                        <div className="background-form">
                          <h3>
                            {categoryLabels[category]}のアレルギーを記録する：{who.name}（患者ID {formatPatientNumber(who.patientNumber)}）
                          </h3>
                          <label>
                            原因（必須）
                            <input value={adding.cause} onChange={(ev) => setAdding({ ...adding, cause: ev.target.value })} />
                          </label>
                          {errors.cause !== undefined && <p className="field-error">{errors.cause}</p>}
                          <label>
                            症状
                            <input value={adding.symptom} onChange={(ev) => setAdding({ ...adding, symptom: ev.target.value })} />
                          </label>
                          {adding.cause.trim() === '' && <p className="field-hint">原因を入れると記録できます。</p>}
                          <button
                            type="button"
                            className="primary"
                            disabled={busy || adding.cause.trim() === ''}
                            onClick={() =>
                              void run(
                                () => createAllergy(who.patientId, adding.requestId, { category, cause: adding.cause, symptom: adding.symptom.trim() === '' ? null : adding.symptom }),
                                `${categoryLabels[category]}のアレルギーを記録しました。`,
                                () => setAdding(null),
                              )
                            }
                          >
                            記録する
                          </button>
                          <button type="button" onClick={() => setAdding(null)}>
                            やめる
                          </button>
                        </div>
                      )}
                    </td>
                    <td>
                      {writable && (
                        <span className="background-actions">
                          <button type="button" onClick={() => setAdding({ category, cause: '', symptom: '', requestId: newRequestId() })}>
                            ＋{categoryLabels[category]}のアレルギーを記録する
                          </button>
                          {c.entries.length === 0 && (
                            <>
                              <span className="spacer" />
                              <button type="button" onClick={() => openDialog({ kind: 'none', category, stateEventId: c.stateEventId })}>
                                {c.noneConfirmation !== null ? 'なし（確認済み）を記録し直す' : 'なし（確認済み）を記録する'}
                              </button>
                            </>
                          )}
                        </span>
                      )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
          <button type="button" onClick={() => (history === null ? void showHistory() : setHistory(null))}>
            {history === null ? '履歴を表示' : '履歴を閉じる'}
          </button>
          {history === 'loading' && <p role="status">履歴を読み込んでいます…</p>}
          {history === 'failed' && <Notice kind="error">履歴を読み込めませんでした（記録がないのではありません）。</Notice>}
          {Array.isArray(history) && <HistoryList items={history} groupLabel={(g) => categoryLabels[g as Category] ?? g} />}
        </>
      )}
      {dialog !== null && (
        <AllergyDialogView
          key={allergyDialogKey(dialog)}
          who={who}
          dialog={dialog}
          initial={initialOf(dialog)}
          busy={busy}
          onCancel={() => setDialog(null)}
          onRun={(op, done, inputs) =>
            void run(
              op,
              done,
              () => {
                setDialog(null)
                setEditing(null)
              },
              { key: allergyDialogKey(dialog), inputs },
            )
          }
        />
      )}
    </section>
  )
}

function AllergyDialogView({
  who,
  dialog,
  initial,
  busy,
  onCancel,
  onRun: runWith,
}: {
  who: Who
  dialog: AllergyDialog
  initial: DialogInputs
  busy: boolean
  onCancel: () => void
  onRun: (op: () => Promise<ApiResult<WriteMeta>>, done: string, inputs: DialogInputs) => void
}) {
  const [reason, setReason] = useState(initial.reason)
  const [source, setSource] = useState(initial.source)
  const onRun = (op: () => Promise<ApiResult<WriteMeta>>, done: string) => runWith(op, done, { reason, ended: '', source })
  const first = useRef<HTMLButtonElement>(null)
  const target = `${who.name}（患者ID ${formatPatientNumber(who.patientNumber)}）`
  const label = categoryLabels[dialog.category]
  if (dialog.kind === 'correct') {
    return (
      <Dialog title={`${label}のアレルギーを訂正する：${target}`} onCancel={onCancel}>
        <p>
          前：{dialog.entry.cause}　症状：{dialog.entry.symptom ?? '記録なし'}
        </p>
        <p>
          後：{dialog.cause}　症状：{dialog.symptom.trim() === '' ? '記録なし' : dialog.symptom}
        </p>
        <div className="dialog-actions">
          <button type="button" onClick={onCancel}>
            やめる
          </button>
          <span className="spacer" />
          <button
            type="button"
            className="primary"
            disabled={busy}
            onClick={() =>
              onRun(
                () => correctEntry(who.patientId, true, dialog.entry.entryId, dialog.entry.versionId, { category: dialog.category, cause: dialog.cause, symptom: dialog.symptom.trim() === '' ? null : dialog.symptom }),
                '訂正しました。',
              )
            }
          >
            訂正する
          </button>
        </div>
      </Dialog>
    )
  }
  if (dialog.kind === 'retract') {
    return (
      <Dialog title={`${label}のアレルギーの記録を取り消す：${target}`} onCancel={onCancel}>
        <p>
          {dialog.entry.cause}　症状：{dialog.entry.symptom ?? '記録なし'}
        </p>
        <label>
          取り消す理由（必須）
          <textarea value={reason} onChange={(e) => setReason(e.target.value)} />
        </label>
        <div className="dialog-actions">
          <button type="button" onClick={onCancel}>
            やめる
          </button>
          <span className="spacer" />
          <button type="button" className="danger" disabled={busy || reason.trim() === ''} onClick={() => onRun(() => retractEntry(who.patientId, true, dialog.entry.entryId, dialog.entry.versionId, reason), '取り消しました。')}>
            取り消す
          </button>
        </div>
      </Dialog>
    )
  }
  return (
    <Dialog title={`${label}のアレルギー「なし（確認済み）」を記録する：${target}`} onCancel={onCancel} initialFocus={first}>
      <p>{label}のアレルギーがないことを確かめたときだけ記録してください。</p>
      <label htmlFor="none-source">出どころ（必須）</label>
      <SourceSelect id="none-source" value={source} onChange={setSource} sources={allergySources} />
      <div className="dialog-actions">
        <button type="button" ref={first} onClick={onCancel}>
          やめる
        </button>
        <span className="spacer" />
        <button type="button" className="primary" disabled={busy || source === ''} onClick={() => onRun(() => confirmNone(who.patientId, { category: dialog.category }, dialog.stateEventId, source), `${label}のアレルギー「なし（確認済み）」を記録しました。`)}>
          なし（確認済み）を記録する
        </button>
      </div>
    </Dialog>
  )
}

// ---------- 節K2：既往歴・他院の処方薬 ----------

type MedForm = { conditionName: string; period: string; note: string; drugName: string; dosage: string; prescriberKind: '' | 'institution' | 'otc_supplement'; prescriberName: string; source: string }

const emptyForm: MedForm = { conditionName: '', period: '', note: '', drugName: '', dosage: '', prescriberKind: '', prescriberName: '', source: '' }

function formOf(e: MedicalEntry): MedForm {
  return {
    conditionName: e.conditionName ?? '',
    period: e.period ?? '',
    note: e.note ?? '',
    drugName: e.drugName ?? '',
    dosage: e.dosage ?? '',
    prescriberKind: e.prescriber?.kind ?? '',
    prescriberName: e.prescriber?.name ?? '',
    source: e.source,
  }
}

const opt = (v: string) => (v.trim() === '' ? null : v)

function bodyOf(section: MedicalSection, f: MedForm): Record<string, unknown> {
  return section === 'medical_history'
    ? { conditionName: f.conditionName, period: opt(f.period), note: opt(f.note), source: f.source }
    : {
        drugName: f.drugName,
        dosage: opt(f.dosage),
        prescriber: f.prescriberKind === 'institution' ? { kind: 'institution', name: f.prescriberName } : { kind: 'otc_supplement' },
        source: f.source,
      }
}

function formReady(section: MedicalSection, f: MedForm): boolean {
  if (f.source === '') return false
  if (section === 'medical_history') return f.conditionName.trim() !== ''
  return f.drugName.trim() !== '' && f.prescriberKind !== '' && (f.prescriberKind !== 'institution' || f.prescriberName.trim() !== '')
}

function MedFormFields({ section, form, setForm }: { section: MedicalSection; form: MedForm; setForm: (f: MedForm) => void }) {
  const set = (k: keyof MedForm) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value })
  return section === 'medical_history' ? (
    <>
      <label>
        病名（必須）
        <input value={form.conditionName} onChange={set('conditionName')} />
      </label>
      <label>
        時期
        <input value={form.period} onChange={set('period')} />
      </label>
      <label>
        補足
        <input value={form.note} onChange={set('note')} />
      </label>
      <label>
        出どころ（必須）
        <SourceSelect id="med-source" value={form.source} onChange={(v) => setForm({ ...form, source: v })} sources={medicalSources} />
      </label>
    </>
  ) : (
    <>
      <label>
        薬の名前（必須）
        <input value={form.drugName} onChange={set('drugName')} />
      </label>
      <label>
        用法・用量
        <input value={form.dosage} onChange={set('dosage')} />
      </label>
      <fieldset>
        <legend>処方元（必須）</legend>
        <label>
          <input type="radio" name="prescriber" checked={form.prescriberKind === 'institution'} onChange={() => setForm({ ...form, prescriberKind: 'institution' })} />
          医療機関
        </label>
        <label>
          <input type="radio" name="prescriber" checked={form.prescriberKind === 'otc_supplement'} onChange={() => setForm({ ...form, prescriberKind: 'otc_supplement', prescriberName: '' })} />
          市販薬・サプリメント
        </label>
        {form.prescriberKind === 'institution' && (
          <label>
            医療機関の名前（必須）
            <input value={form.prescriberName} onChange={set('prescriberName')} />
          </label>
        )}
      </fieldset>
      <label>
        出どころ（必須）
        <SourceSelect id="out-source" value={form.source} onChange={(v) => setForm({ ...form, source: v })} sources={medicalSources} />
      </label>
    </>
  )
}

function entryText(section: MedicalSection, e: MedicalEntry): string {
  if (section === 'medical_history') return [e.conditionName, e.period, e.note === null ? null : `補足：${e.note}`].filter((x) => x !== null).join('　')
  const prescriber = e.prescriber?.kind === 'institution' ? `処方元：${e.prescriber.name ?? ''}` : '処方元：市販薬・サプリメント'
  return [e.drugName, e.dosage, prescriber].filter((x) => x !== null).join('　')
}

type MedDialog =
  | { kind: 'correct'; section: MedicalSection; entry: MedicalEntry; form: MedForm }
  | { kind: 'retract'; section: MedicalSection; entry: MedicalEntry }
  | { kind: 'discontinue'; entry: MedicalEntry }
  | { kind: 'none'; section: MedicalSection; stateEventId: string | null }

const medDialogKey = (d: MedDialog) => (d.kind === 'none' ? `none:${d.section}` : `${d.kind}:${d.entry.entryId}`)

const sectionLabels: Record<MedicalSection, string> = { medical_history: '既往歴', outside_medication: '他院の処方薬' }


export function MedicalSectionView({
  who,
  view,
  hidden,
  onWritten,
  onReread,
  onUnauthorized,
  collapsible = false,
}: {
  who: Who
  view: ReadView<MedicalBackground>
  /** 管理栄養士など、既往歴・他院の処方薬を見られない職種（読む口を呼ばない）。 */
  hidden: boolean
  onWritten: () => void
  onReread: () => void
  onUnauthorized: () => void
  collapsible?: boolean
}) {
  const writable = useHasPermission('allergy.record')
  const [collapsed, setCollapsed] = useState(false)
  const [adding, setAdding] = useState<{ section: MedicalSection; form: MedForm; requestId: string } | null>(null)
  const [editing, setEditing] = useState<{ section: MedicalSection; entry: MedicalEntry; form: MedForm } | null>(null)
  const [dialog, setDialog] = useState<MedDialog | null>(null)
  const [kept, setKept] = useState<Kept | null>(null)
  const [message, setMessage] = useState<{ kind: 'done' | 'error'; text: string; focus?: boolean } | null>(null)
  const noticeRef = useFocusOnNotice(message)
  const [busy, setBusy] = useState(false)
  const [history, setHistory] = useState<readonly HistoryItem[] | 'loading' | 'failed' | null>(null)

  const showHistory = async () => {
    setHistory('loading')
    try {
      const r = await readBackground('medical-background', who.patientId, who.accessReason, { history: true }, parseMedical)
      setHistory(r.ok && r.value.patientId === who.patientId ? (r.value.history ?? []) : 'failed')
    } catch (e) {
      if (e instanceof UnauthorizedError) onUnauthorized()
      setHistory('failed')
    }
  }

  /** fromDialog：確かめのダイアログから送ったときの、ダイアログの鍵と入力。409 ならダイアログを閉じて入力を残す（13.7節。節K1 と同じ）。 */
  const run = async (op: () => Promise<ApiResult<WriteMeta>>, done: string, after: () => void, fromDialog?: Kept) => {
    if (busy) return
    setBusy(true)
    setMessage(null)
    const r = await send(op, onUnauthorized)
    setBusy(false)
    onWritten()
    if (r.ok) {
      setKept(null)
      setMessage({ kind: 'done', text: done })
      after()
      if (history !== null) void showHistory()
    } else if (r.message !== '') {
      if (r.conflict && fromDialog !== undefined) {
        setDialog(null)
        setKept(fromDialog)
        setMessage({ kind: 'error', text: r.message, focus: true })
      } else {
        setMessage({ kind: 'error', text: r.message })
      }
    }
  }

  if (hidden) {
    return (
      <section aria-labelledby="medical-title" className="panel background-section">
        <h2 id="medical-title">既往歴・他院の処方薬：この職種では表示しない</h2>
      </section>
    )
  }

  const sectionBlock = (section: MedicalSection, s: MedicalSectionState): ReactNode => {
    const outside = section === 'outside_medication'
    const statusText =
      s.status === 'present' || s.status === 'active_present'
        ? `${outside ? '服用中あり' : 'あり'}（${s.entries.length}件）`
        : s.status === 'none_confirmed'
          ? 'なし（確認済み）'
          : outside && s.discontinuedEntries.length > 0
            ? '未確認（服用中の薬の記録はありません。服用終了の薬だけがあります）'
            : '未確認（記録がありません）'
    const entryRow = (e: MedicalEntry, discontinued: boolean) =>
      editing !== null && editing.entry.entryId === e.entryId ? (
        <li key={e.entryId} className="background-form">
          <MedFormFields section={section} form={editing.form} setForm={(f) => setEditing({ ...editing, form: f })} />
          <button type="button" disabled={!formReady(section, editing.form)} onClick={() => setDialog({ kind: 'correct', section, entry: e, form: editing.form })}>
            訂正を確かめる
          </button>
          <button type="button" onClick={() => setEditing(null)}>
            やめる
          </button>
        </li>
      ) : (
        <li key={e.entryId} className="background-entry">
          <span>
            {discontinued && <strong>服用終了　</strong>}
            {entryText(section, e)}　出どころ：{sourceLabels[e.source] ?? e.source}
            {discontinued
              ? `　終了の時期：${e.endedPeriod ?? '記録なし'}（記録 ${e.discontinuedOn === null ? '' : formatDate(e.discontinuedOn)} ${e.discontinuedBy === null ? '' : staffName(e.discontinuedBy)}）`
              : e.lastCheckedOn !== null && `　最終確認 ${formatDate(e.lastCheckedOn)}`}
          </span>
          {writable && (
            <span className="background-actions">
              {!discontinued && (
                <button type="button" disabled={busy} onClick={() => void run(() => reconfirmEntry(who.patientId, e.entryId, e.versionId), '「変わりない」を記録しました。', () => undefined)}>
                  変わりない
                </button>
              )}
              <button type="button" onClick={() => setEditing({ section, entry: e, form: formOf(e) })}>
                直す
              </button>
              {outside && !discontinued && (
                <button type="button" onClick={() => setDialog({ kind: 'discontinue', entry: e })}>
                  服用終了にする
                </button>
              )}
              <button type="button" onClick={() => setDialog({ kind: 'retract', section, entry: e })}>
                取り消す
              </button>
            </span>
          )}
        </li>
      )
    return (
      <div className="background-block">
        <h3>
          {sectionLabels[section]}　状態：{statusText}
        </h3>
        {s.noneConfirmation !== null && (
          <p>
            <NoneLine none={s.noneConfirmation} withLastChecked />
            {writable && (
              <button type="button" disabled={busy} onClick={() => void run(() => reconfirmNone(who.patientId, section, s.stateEventId), '「なし（確認済み）」を変わりないと記録しました。', () => undefined)}>
                変わりない
              </button>
            )}
          </p>
        )}
        {s.entries.length > 0 && (
          <>
            {outside && <h4>服用中</h4>}
            <ul>{s.entries.map((e) => entryRow(e, false))}</ul>
          </>
        )}
        {outside && s.discontinuedEntries.length > 0 && (
          <>
            <h4>服用終了（{s.discontinuedEntries.length}件）</h4>
            <ul>{s.discontinuedEntries.map((e) => entryRow(e, true))}</ul>
          </>
        )}
        {adding !== null && adding.section === section && (
          <div className="background-form">
            <h4>
              {outside ? '他院の薬を記録する' : '既往を記録する'}：{who.name}（患者ID {formatPatientNumber(who.patientNumber)}）
            </h4>
            <MedFormFields section={section} form={adding.form} setForm={(f) => setAdding({ ...adding, form: f })} />
            <button
              type="button"
              className="primary"
              disabled={busy || !formReady(section, adding.form)}
              onClick={() =>
                void run(
                  () => createMedical(who.patientId, section, adding.requestId, bodyOf(section, adding.form) as never),
                  `${sectionLabels[section]}を記録しました。`,
                  () => setAdding(null),
                )
              }
            >
              記録する
            </button>
            <button type="button" onClick={() => setAdding(null)}>
              やめる
            </button>
          </div>
        )}
        {writable && (
          <p className="background-actions">
            <button type="button" onClick={() => setAdding({ section, form: emptyForm, requestId: newRequestId() })}>
              {outside ? '＋他院の薬を記録する' : '＋既往を記録する'}
            </button>
            {s.entries.length === 0 && (
              <>
                <span className="spacer" />
                <button type="button" onClick={() => setDialog({ kind: 'none', section, stateEventId: s.stateEventId })}>
                  {s.noneConfirmation !== null ? 'なし（確認済み）を記録し直す' : 'なし（確認済み）を記録する'}
                </button>
              </>
            )}
          </p>
        )}
      </div>
    )
  }

  return (
    <section aria-labelledby="medical-title medical-who" className="panel background-section">
      <div className="background-heading">
        <h2 id="medical-title">既往歴・他院の処方薬</h2>
        <SectionWho id="medical-who" who={who} />
        {view.phase === 'ok' && <span className="background-time">（{hhmm(view.readAt)} 時点）</span>}
      </div>
      {message !== null && (
        <div ref={noticeRef} tabIndex={-1}>
          <Notice kind={message.kind}>{message.text}</Notice>
        </div>
      )}
      {view.phase !== 'ok' ? (
        view.phase === 'off' ? null : <Unreadable title="既往歴・他院の処方薬" view={view} onReread={onReread} />
      ) : collapsible && collapsed ? (
        <p>
          {medicalStatusLine(view.data)}　（{hhmm(view.readAt)} 時点）
          <button type="button" onClick={() => setCollapsed(false)}>
            開く
          </button>
        </p>
      ) : (
        <>
          {collapsible && (
            <button type="button" onClick={() => setCollapsed(true)}>
              畳む
            </button>
          )}
          {sectionBlock('medical_history', view.data.medicalHistory)}
          {sectionBlock('outside_medication', view.data.outsideMedications)}
          <button type="button" onClick={() => (history === null ? void showHistory() : setHistory(null))}>
            {history === null ? '履歴を表示' : '履歴を閉じる'}
          </button>
          {history === 'loading' && <p role="status">履歴を読み込んでいます…</p>}
          {history === 'failed' && <Notice kind="error">履歴を読み込めませんでした（記録がないのではありません）。</Notice>}
          {Array.isArray(history) && <HistoryList items={history} groupLabel={(g) => sectionLabels[g as MedicalSection] ?? g} />}
        </>
      )}
      {dialog !== null && (
        <MedDialogView
          key={medDialogKey(dialog)}
          who={who}
          dialog={dialog}
          initial={kept !== null && kept.key === medDialogKey(dialog) ? kept.inputs : noInputs}
          busy={busy}
          onCancel={() => setDialog(null)}
          onRun={(op, done, inputs) =>
            void run(
              op,
              done,
              () => {
                setDialog(null)
                setEditing(null)
              },
              { key: medDialogKey(dialog), inputs },
            )
          }
        />
      )}
    </section>
  )
}

function MedDialogView({
  who,
  dialog,
  initial,
  busy,
  onCancel,
  onRun: runWith,
}: {
  who: Who
  dialog: MedDialog
  initial: DialogInputs
  busy: boolean
  onCancel: () => void
  onRun: (op: () => Promise<ApiResult<WriteMeta>>, done: string, inputs: DialogInputs) => void
}) {
  const [reason, setReason] = useState(initial.reason)
  const [ended, setEnded] = useState(initial.ended)
  const [source, setSource] = useState(initial.source)
  const onRun = (op: () => Promise<ApiResult<WriteMeta>>, done: string) => runWith(op, done, { reason, ended, source })
  const target = `${who.name}（患者ID ${formatPatientNumber(who.patientNumber)}）`
  const actions = (label: string, disabled: boolean, op: () => Promise<ApiResult<WriteMeta>>, done: string, danger = false) => (
    <div className="dialog-actions">
      <button type="button" onClick={onCancel}>
        やめる
      </button>
      <span className="spacer" />
      <button type="button" className={danger ? 'danger' : 'primary'} disabled={busy || disabled} onClick={() => onRun(op, done)}>
        {label}
      </button>
    </div>
  )
  switch (dialog.kind) {
    case 'correct':
      return (
        <Dialog title={`${sectionLabels[dialog.section]}を訂正する：${target}`} onCancel={onCancel}>
          <p>前：{entryText(dialog.section, dialog.entry)}　出どころ：{sourceLabels[dialog.entry.source]}</p>
          <p>後：{bodyText(dialog.section, dialog.form)}　出どころ：{sourceLabels[dialog.form.source]}</p>
          {actions('訂正する', false, () => correctEntry(who.patientId, false, dialog.entry.entryId, dialog.entry.versionId, { section: dialog.section, ...bodyOf(dialog.section, dialog.form) }), '訂正しました。')}
        </Dialog>
      )
    case 'retract':
      return (
        <Dialog title={`${sectionLabels[dialog.section]}の記録を取り消す：${target}`} onCancel={onCancel}>
          <p>{entryText(dialog.section, dialog.entry)}</p>
          <label>
            取り消す理由（必須）
            <textarea value={reason} onChange={(e) => setReason(e.target.value)} />
          </label>
          {actions('取り消す', reason.trim() === '', () => retractEntry(who.patientId, false, dialog.entry.entryId, dialog.entry.versionId, reason), '取り消しました。', true)}
        </Dialog>
      )
    case 'discontinue':
      return (
        <Dialog title={`他院の薬を服用終了にする：${target}`} onCancel={onCancel}>
          <p>{entryText('outside_medication', dialog.entry)}</p>
          <p>服用終了にすると、服用中に戻せません。誤ったときは取り消して、服用中の薬として記録し直してください。</p>
          <label>
            服用終了の時期（任意。例：2026年11月）
            <input value={ended} onChange={(e) => setEnded(e.target.value)} />
          </label>
          {actions('服用終了にする', false, () => discontinueEntry(who.patientId, dialog.entry.entryId, dialog.entry.versionId, opt(ended)), '服用終了にしました。')}
        </Dialog>
      )
    case 'none':
      return (
        <Dialog title={`${sectionLabels[dialog.section]}「なし（確認済み）」を記録する：${target}`} onCancel={onCancel}>
          <p>{dialog.section === 'medical_history' ? '既往歴がないこと' : '他院で処方された薬・市販薬を服用していないこと'}を確かめたときだけ記録してください。</p>
          <label htmlFor="med-none-source">出どころ（必須）</label>
          <SourceSelect id="med-none-source" value={source} onChange={setSource} sources={medicalSources} />
          {actions('なし（確認済み）を記録する', source === '', () => confirmNone(who.patientId, { section: dialog.section }, dialog.stateEventId, source), '「なし（確認済み）」を記録しました。')}
        </Dialog>
      )
  }
}

function bodyText(section: MedicalSection, f: MedForm): string {
  if (section === 'medical_history') return [f.conditionName, opt(f.period), opt(f.note) === null ? null : `補足：${f.note}`].filter((x) => x !== null).join('　')
  return [f.drugName, opt(f.dosage), f.prescriberKind === 'institution' ? `処方元：${f.prescriberName}` : '処方元：市販薬・サプリメント'].filter((x) => x !== null).join('　')
}
