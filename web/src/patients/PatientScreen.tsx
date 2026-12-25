// 画面C：患者の基本情報（docs/specs/patients-ui.md 4.5〜4.9節）。画面D（住所・電話番号の変更）、
// 画面E（氏名・カナ・生年月日・性別の訂正）、確かめ待ちの記録、変更・訂正の履歴、B2 から開いたときの「開いて確かめる段」を含む。
// 表示はいつも、業務画面の枠が1回で読んだ詳細（include=versions,identityLinkHistory）から描く。書き込みの後は読み直す。
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { Can } from '../auth/Can'
import type { PatientId } from './patientId'
import {
  acknowledgeReview,
  correctPatient,
  fieldLabels,
  NetworkError,
  searchPatients,
  staffName,
  type CorrectionBody,
  type Demographics,
  type IdentityLink,
  type PatientDetail,
  type Version,
} from './api'
import { digitsOnly, formatBirth, formatDate, formatDateTime, formatPatientNumber, normalizeKana, orNone, parseBirthDate, sameText, sexLabels, sexOrder, storedKana, storedName, type Sex } from './format'
import { AddLinkDialog, RemoveLinkDialog } from './LinkDialogs'
import { useFailureText } from './env'
import { Dialog, Notice, PatientNumber } from '../ui'
import { EnrollmentCard } from '../care/enrollment/EnrollmentCard'
import { AcceptPanel } from '../reception/AcceptPanel'
import { useHasPermission } from '../auth/permissions'
import { fetchPatientAppointments, type AppointmentRow } from '../appointments/api'
import type { GuideSource } from '../nextVisit/useGuideSource'
import { PatientAppointmentsSection, type PatientAppointmentsState } from '../appointments/PatientAppointments'

export type CompareRequest = {
  /** 登録しようとしている内容（B1 の入力）。 */
  input: Demographics
  onDifferent: () => void
  onSame: () => void
}

type Props = {
  detail: PatientDetail
  /** 開いたときに選んだ理由で、同じ include の詳細を読み直す。 */
  reload: () => Promise<void>
  /** 枠が残す知らせ（「登録しました。患者ID …」など）。 */
  notices: readonly ReactNode[]
  compare: CompareRequest | null
  onOpenOther: (patientId: PatientId, identity: string, name: string) => void
  onDirtyChange: (dirty: boolean) => void
  onReviewRecorded: () => void
  /**
   * 予約一覧の［患者を開いて受け付ける］から開いたときの、結び付ける予約と、そのときのサーバーの今日（appointments.md 13.6）。
   * この患者を開いた回だけに渡す（枠が開いた回の印で当て、別の患者・別の回には渡さない）。
   */
  acceptFrom?: { row: AppointmentRow; today: string } | null
  /** ［次の予約を取る］で開いた回の、もとの受付（next-visit-guide.md 14.5）。予約の節で、予約を作る段を開いた状態にする。 */
  guideSource?: GuideSource | null
  onGuideSourceClosed?: () => void
  /** ［受付一覧で見る］（受付一覧を開き、その受付を選ぶ）。 */
  onShowEncounter?: (encounterId: string | null) => void
  /** ［患者を探し直す］（F2 と同じ）。 */
  onSearch?: () => void
  /** ［過去の記録を見る］（画面H。権限のない職種には渡さない）。 */
  onOpenHistory?: () => void
  /** 節K1（アレルギー）・節K2（既往歴・他院の処方薬）。docs/specs/patient-background.md 13.4・13.5節。 */
  background?: ReactNode
  /** 節I（保険・資格確認。docs/specs/insurance.md 13.4節）。「C.保険・資格確認」の区画として基本情報の後に置く。 */
  insurance?: ReactNode
  /** 画面Cの保険の知らせ（13.4節）。見出しの行の直下に、あるときだけ出す。 */
  insuranceNotice?: ReactNode
}

type Mode = 'view' | 'contact' | 'identity'

type Message = { kind: 'done' | 'warning' | 'error'; text: string } | null

const PERM_REGISTER = 'patient.register'
const PERM_FLAG = 'patient.duplicate_flag'
const PERM_ACCEPT = 'appointment.manage'

function fieldValue(d: Demographics, field: string): string {
  switch (field) {
    case 'sex':
      return sexLabels[d.sex]
    case 'birthDate':
      return formatDate(d.birthDate)
    default:
      return orNone((d as Record<string, unknown>)[field] as string | null)
  }
}

const PERM_APPOINTMENT_VIEW = 'appointment.manage.view'
const PERM_APPOINTMENT_NUTRITION_VIEW = 'appointment.manage.nutrition.view'

export function PatientScreen({ detail, reload, notices, compare, onOpenOther, onDirtyChange, onReviewRecorded, acceptFrom = null, guideSource = null, onGuideSourceClosed, onShowEncounter, onSearch, onOpenHistory, background, insurance, insuranceNotice }: Props) {
  const canViewAll = useHasPermission(PERM_APPOINTMENT_VIEW)
  const canViewNutrition = useHasPermission(PERM_APPOINTMENT_NUTRITION_VIEW)
  const canViewAppointments = canViewAll || canViewNutrition
  /**
   * この患者の予約（画面AP2）。画面Cは開いた回ごとに作り直される（枠の key に開いた回の印）ので、前の患者・前の回の応答は live で捨てる（13.2）。
   * 受付の段（予約から・どの予約で受け付けるか）も、同じ読み出しの結果を使う（13.11 の6）。
   */
  const [appointments, setAppointments] = useState<PatientAppointmentsState>({ kind: 'loading' })
  const [appointmentsRequest, setAppointmentsRequest] = useState(0)
  useEffect(() => {
    if (!canViewAppointments) return
    let live = true
    fetchPatientAppointments(detail.patientId)
      .then((r) => {
        if (!live) return
        setAppointments(r.ok ? { kind: 'ok', serverToday: r.value.serverToday, items: r.value.items } : { kind: 'failed' })
      })
      .catch(() => {
        if (live) setAppointments({ kind: 'failed' })
      })
    return () => {
      live = false
    }
  }, [detail.patientId, canViewAppointments, appointmentsRequest])
  /** 受付の段の結び付ける予約（予約一覧から、または画面Cの予約の節から）。患者が違う予約は使わない（起きないはずの食い違い）。 */
  const [acceptAppointment, setAcceptAppointment] = useState<{ row: AppointmentRow; today: string } | null>(
    acceptFrom !== null && acceptFrom.row.patientId === detail.patientId ? acceptFrom : null,
  )
  const [acceptAbort, setAcceptAbort] = useState<string | null>(null)
  const [mode, setMode] = useState<Mode>('view')
  const [message, setMessage] = useState<Message>(null)
  const [dialog, setDialog] = useState<null | { kind: 'link' } | { kind: 'unlink'; link: IdentityLink } | { kind: 'ack'; version: Version; before: Version | undefined }>(null)
  const [showRemoved, setShowRemoved] = useState(false)
  /** 受付を作る段（画面R2。visit-flow.md 14.4節）を開いているか、入力があるか、受け付けた後の残る知らせ。 */
  const [accepting, setAccepting] = useState(acceptFrom !== null && acceptFrom.row.patientId === detail.patientId)
  const [acceptDirty, setAcceptDirty] = useState(false)
  /** 予約を作る段（画面AP3）に、職員が入れた入力があるか（UI-3-8・appointments.md 13.2。別の患者を開く前に知らせる）。 */
  const [createAppointmentDirty, setCreateAppointmentDirty] = useState(false)
  const [accepted, setAccepted] = useState<string | null>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const acceptedRef = useRef<HTMLDivElement>(null)

  useEffect(() => {
    headingRef.current?.focus()
  }, [detail.patientId])

  useEffect(() => {
    onDirtyChange(mode !== 'view' || (accepting && acceptDirty) || createAppointmentDirty)
  }, [mode, accepting, acceptDirty, createAppointmentDirty, onDirtyChange])

  // 受け付けた後は、フォーカスを残る知らせに移す（14.4節）。
  useEffect(() => {
    if (accepted !== null) acceptedRef.current?.focus()
  }, [accepted])

  const afterWrite = async (text: Message) => {
    setDialog(null)
    setMessage(text)
    await reload()
  }

  const versionsOldFirst = [...detail.versions].sort((a, b) => a.version - b.version)
  const pending = versionsOldFirst.filter((v) => v.changeKind === 'identity_correction' && v.reviewAcknowledgement === null)
  const removed = detail.identityLinkHistory.filter((l) => l.removal !== null)

  return (
    <section aria-labelledby="patient-title">
      <h1 id="patient-title" ref={headingRef} tabIndex={-1}>
        基本情報：{detail.name}（患者ID <PatientNumber value={detail.patientNumber} />）
      </h1>
      {insuranceNotice}
      {onOpenHistory !== undefined && (
        <p>
          <button type="button" onClick={onOpenHistory}>
            過去の記録を見る
          </button>
        </p>
      )}
      {accepted !== null && (
        <div ref={acceptedRef} tabIndex={-1}>
          <Notice kind="done">{accepted}</Notice>
        </div>
      )}
      {acceptAbort !== null && <Notice kind="error">{acceptAbort}</Notice>}
      {compare === null && !accepting && (
        <Can permission={PERM_ACCEPT}>
          <div className="form-actions">
            <button
              type="button"
              onClick={() => {
                setAccepted(null)
                setAcceptAbort(null)
                setAcceptAppointment(null)
                setAccepting(true)
              }}
            >
              受付する
            </button>
          </div>
        </Can>
      )}
      {accepting && (
        <AcceptPanel
          key={acceptAppointment?.row.appointmentId ?? 'none'}
          target={{
            patientId: detail.patientId,
            patientNumber: detail.patientNumber,
            name: detail.name,
            nameKana: detail.nameKana,
            birthDate: detail.birthDate,
            age: detail.age,
            sex: detail.sex,
            hasSameKana: detail.hasSameKana,
            linkedPatients: detail.identityLinks.flatMap((l) =>
              l.otherPatient === null ? [] : [{ patientId: l.otherPatient.patientId, patientNumber: l.otherPatient.patientNumber, name: l.otherPatient.name }],
            ),
          }}
          fromAppointment={acceptAppointment?.row ?? null}
          todays={!canViewAppointments ? null : appointments.kind === 'ok' ? appointments.items : appointments.kind}
          today={acceptAppointment?.today ?? (appointments.kind === 'ok' ? appointments.serverToday : null)}
          onAbort={(text) => {
            setAccepting(false)
            setAcceptAppointment(null)
            setAcceptAbort(text)
          }}
          onShowEncounter={onShowEncounter}
          onCancel={() => {
            setAccepting(false)
            setAcceptAppointment(null)
          }}
          onAccepted={(text) => {
            setAccepting(false)
            setAcceptAppointment(null)
            setAccepted(text)
            setAppointmentsRequest((n) => n + 1)
          }}
          onOpenOther={(patientId, identity, name) => onOpenOther(patientId, identity, name ?? identity)}
          onDirtyChange={setAcceptDirty}
        />
      )}
      {notices.map((n, i) => (
        <Notice key={i} kind="done">
          {n}
        </Notice>
      ))}
      {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
      {compare !== null && <ComparePanel detail={detail} compare={compare} />}

      {pending.length > 0 && (
        <section aria-labelledby="pending-title" className="panel">
          <h2 id="pending-title">基本情報の訂正あり：レセコンと、検査会社などに渡した情報との食い違いを確かめてください</h2>
          {pending.map((v) => {
            const before = versionsOldFirst.find((x) => x.version === v.version - 1)
            return (
              <div key={v.versionId}>
                <p>
                  {formatDateTime(v.recordedAt)} {staffName(v.recordedBy)}　理由：{v.reason ?? 'なし'}
                </p>
                <ul>
                  {v.changedFields.map((f) => (
                    <li key={f}>
                      {fieldLabels[f] ?? f}：{before ? fieldValue(before, f) : '―'} → {fieldValue(v, f)}
                    </li>
                  ))}
                </ul>
                <Can permission={PERM_REGISTER}>
                  <button type="button" onClick={() => setDialog({ kind: 'ack', version: v, before })}>
                    食い違いを確かめたと記録する
                  </button>
                </Can>
              </div>
            )
          })}
        </section>
      )}

      {background}

      <section aria-labelledby="basic-title" className="panel">
        <h2 id="basic-title">基本情報</h2>
        {mode === 'view' ? (
          <>
            <dl className="basic-fields">
              <dt>氏名</dt>
              <dd>{detail.name}</dd>
              <dt>カナ</dt>
              <dd>{detail.nameKana}</dd>
              <dt>生年月日</dt>
              <dd>{formatBirth(detail.birthDate, detail.age)}</dd>
              <dt>性別</dt>
              <dd>{sexLabels[detail.sex]}</dd>
              <dt>郵便番号</dt>
              <dd>{orNone(detail.postalCode)}</dd>
              <dt>住所</dt>
              <dd>{orNone(detail.address)}</dd>
              <dt>電話番号</dt>
              <dd>{orNone(detail.phone)}</dd>
              <dt>登録</dt>
              <dd>
                {formatDateTime(detail.registeredAt)} {staffName(detail.registeredBy)}
              </dd>
            </dl>
            <Can permission={PERM_REGISTER}>
              <div className="form-actions">
                <button type="button" disabled={compare !== null} onClick={() => { setMessage(null); setMode('contact') }}>
                  住所・電話番号を変更する
                </button>
                <span className="spacer" />
                <button type="button" disabled={compare !== null} onClick={() => { setMessage(null); setMode('identity') }}>
                  氏名・生年月日・性別を訂正する
                </button>
              </div>
              {compare !== null && <p className="field-hint">先に、同じ人かどうかを決めてください。</p>}
            </Can>
          </>
        ) : (
          <EditForm
            key={mode}
            mode={mode}
            detail={detail}
            onCancel={() => setMode('view')}
            reload={reload}
            onSaved={(text) => {
              setMode('view')
              setMessage({ kind: 'done', text })
            }}
          />
        )}
      </section>

      {insurance}

      {canViewAppointments && (
        <PatientAppointmentsSection
          detail={detail}
          state={appointments}
          reload={() => setAppointmentsRequest((n) => n + 1)}
          onSearch={() => onSearch?.()}
          onCreateDirtyChange={setCreateAppointmentDirty}
          guideSource={guideSource}
          onGuideSourceClosed={onGuideSourceClosed}
          onAccept={(row) => {
            if (appointments.kind !== 'ok') return
            setAccepted(null)
            setAcceptAbort(null)
            setAcceptAppointment({ row, today: appointments.serverToday })
            setAccepting(true)
          }}
        />
      )}
      <section aria-labelledby="links-title" className="panel">
        <h2 id="links-title">同一人物の疑い</h2>
        {detail.identityLinks.length === 0 ? (
          <p>同一人物の疑いの印はありません。</p>
        ) : (
          <ul className="link-list">
            {detail.identityLinks.map((l) => (
              <li key={l.linkId}>
                <LinkLine link={l} onOpenOther={onOpenOther} />
                <Can permission={PERM_FLAG}>
                  <button type="button" onClick={() => setDialog({ kind: 'unlink', link: l })}>
                    印を外す
                  </button>
                </Can>
              </li>
            ))}
          </ul>
        )}
        <Can permission={PERM_FLAG}>
          <button type="button" onClick={() => setDialog({ kind: 'link' })}>
            同一人物の疑いの印を付ける
          </button>
        </Can>
        {removed.length > 0 && (
          <>
            <button type="button" aria-expanded={showRemoved} onClick={() => setShowRemoved((v) => !v)}>
              {showRemoved ? '外した印を隠す' : `外した印を表示（${removed.length}件）`}
            </button>
            {showRemoved && (
              <ul className="link-list">
                {removed.map((l) => (
                  <li key={l.linkId}>
                    <strong className="tag">外した印</strong>
                    <LinkLine link={l} onOpenOther={onOpenOther} />
                    <span>
                      外した職員：{staffName(l.removal!.removedBy)}（{formatDateTime(l.removal!.removedAt)}）　外した理由：{l.removal!.reason}
                    </span>
                  </li>
                ))}
              </ul>
            )}
          </>
        )}
      </section>

      <EnrollmentCard detail={detail} reloadPatient={reload} blockedReason={compare !== null ? '先に、同じ人かどうかを決めてください。' : undefined} />

      <History detail={detail} />

      {dialog?.kind === 'link' && (
        <AddLinkDialog patient={detail} onClose={() => setDialog(null)} onDone={(text) => void afterWrite({ kind: 'done', text })} />
      )}
      {dialog?.kind === 'unlink' && (
        <RemoveLinkDialog patient={detail} link={dialog.link} onClose={() => setDialog(null)} onDone={(text) => void afterWrite({ kind: 'done', text })} />
      )}
      {dialog?.kind === 'ack' && (
        <AckDialog
          detail={detail}
          version={dialog.version}
          before={dialog.before}
          onClose={() => setDialog(null)}
          onDone={(text) => {
            onReviewRecorded()
            void afterWrite({ kind: 'done', text })
          }}
        />
      )}
    </section>
  )
}

function LinkLine({ link, onOpenOther }: { link: IdentityLink; onOpenOther: (patientId: PatientId, identity: string, name: string) => void }) {
  const o = link.otherPatient
  return (
    <span>
      相手：
      {o === null ? (
        '（表示できない患者）'
      ) : (
        <button type="button" className="link-button" onClick={() => onOpenOther(o.patientId, `患者ID ${formatPatientNumber(o.patientNumber)}  ${o.name}  ${o.nameKana}  ${formatDate(o.birthDate)}`, o.name)}>
          患者ID {formatPatientNumber(o.patientNumber)}
        </button>
      )}
      {o !== null && ` ${o.name}  ${o.nameKana}  ${formatDate(o.birthDate)}  ${sexLabels[o.sex]}`}
      　付けた職員：{staffName(link.createdBy)}（{formatDateTime(link.createdAt)}）　理由：{link.reason}
    </span>
  )
}

/** B2 から候補を開いたときの「開いて確かめる段」（4.3節）。同じ人かを決めるまで、連絡先を変えさせない。 */
function ComparePanel({ detail, compare }: { detail: PatientDetail; compare: CompareRequest }) {
  const headingRef = useRef<HTMLHeadingElement>(null)
  useEffect(() => {
    headingRef.current?.focus()
  }, [])
  const { input } = compare
  const rows: { label: string; mine: string | null; theirs: string | null; same: boolean }[] = [
    { label: '氏名', mine: input.name, theirs: detail.name, same: sameText(input.name, detail.name) },
    { label: '性別', mine: sexLabels[input.sex], theirs: sexLabels[detail.sex], same: input.sex === detail.sex },
    { label: '郵便番号', mine: input.postalCode, theirs: detail.postalCode, same: digitsOnly(input.postalCode) === digitsOnly(detail.postalCode) },
    { label: '住所', mine: input.address, theirs: detail.address, same: sameText(input.address, detail.address) },
    { label: '電話番号', mine: input.phone, theirs: detail.phone, same: digitsOnly(input.phone) === digitsOnly(detail.phone) },
  ]
  const empty = (v: string | null) => v === null || v.trim() === ''
  const differs = rows.some((r) => !r.same && !empty(r.mine) && !empty(r.theirs))
  const incomparable = rows.some((r) => empty(r.mine) !== empty(r.theirs))
  return (
    <section aria-labelledby="compare-title" className="panel panel-attention">
      <h2 id="compare-title" ref={headingRef} tabIndex={-1}>
        登録の途中です：入力した内容と、開いた患者（患者ID {formatPatientNumber(detail.patientNumber)}）を比べてください（まだ登録していません）
      </h2>
      <table className="compare-table">
        <thead>
          <tr>
            <th scope="col">項目</th>
            <th scope="col">入力した内容</th>
            <th scope="col">開いた患者</th>
            <th scope="col">比べた結果</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.label}>
              <th scope="row">{r.label}</th>
              <td>{orNone(r.mine)}</td>
              <td>{orNone(r.theirs)}</td>
              <td>{empty(r.mine) || empty(r.theirs) ? (empty(r.mine) && empty(r.theirs) ? '' : '比べられない') : r.same ? '' : <strong className="tag">違う</strong>}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {incomparable && <p>比べられない項目があります（片方だけに入っている項目）。</p>}
      <p>
        {differs
          ? '住所・電話番号などが違います。同じ人かどうかを、診察券、以前に来院したことがあるか、資格確認書などで本人に確かめてください。'
          : '入力した内容と、開いた患者の内容は同じです。本人に確かめてから［同じ人だった：登録をやめる］を押してください。'}
      </p>
      <div className="form-actions">
        <button type="button" onClick={compare.onDifferent}>
          別の人だった：登録に戻る
        </button>
        <span className="spacer" />
        <button type="button" className="danger" onClick={compare.onSame}>
          同じ人だった：登録をやめる
        </button>
      </div>
    </section>
  )
}

type EditProps = {
  mode: 'contact' | 'identity'
  detail: PatientDetail
  onCancel: () => void
  onSaved: (text: string) => void
  reload: () => Promise<void>
}

/** 画面D・E1（4.6節）。送る本文は、変えない側の項目を、読んだ詳細の値のまま入れる（部分の更新ではないため）。 */
function EditForm({ mode, detail, onCancel, onSaved, reload }: EditProps) {
  const [name, setName] = useState(detail.name)
  const [kana, setKana] = useState(detail.nameKana)
  const [birth, setBirth] = useState(formatDate(detail.birthDate))
  const [sex, setSex] = useState<Sex>(detail.sex)
  const [postal, setPostal] = useState(detail.postalCode ?? '')
  const [address, setAddress] = useState(detail.address ?? '')
  const [phone, setPhone] = useState(detail.phone ?? '')
  const [reason, setReason] = useState('')
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [notice, setNotice] = useState<Message>(null)
  const [sending, setSending] = useState(false)
  /** 結果が分からない要求（同じ内容で送り直す。6節）。 */
  const [unknown, setUnknown] = useState<CorrectionBody | null>(null)
  const [confirm, setConfirm] = useState<{ body: CorrectionBody; same: string | null } | null>(null)
  const failure = useFailureText()
  const firstRef = useRef<HTMLInputElement>(null)

  useEffect(() => {
    firstRef.current?.focus()
  }, [])

  const birthParsed = parseBirthDate(birth)
  const kanaParsed = normalizeKana(kana)

  const build = (): CorrectionBody | null => {
    const found: Record<string, string> = {}
    if (mode === 'contact') {
      if (postal.trim() !== '' && !/^\d{7}$/.test(digitsOnly(postal))) found.postalCode = '郵便番号は7桁の数字で入れてください'
      setErrors(found)
      if (Object.keys(found).length > 0) return null
      return {
        expectedVersionId: detail.currentVersionId,
        name: detail.name,
        nameKana: detail.nameKana,
        birthDate: detail.birthDate,
        sex: detail.sex,
        postalCode: postal.trim() === '' ? null : postal.trim(),
        address: address.trim() === '' ? null : address.trim(),
        phone: phone.trim() === '' ? null : phone.trim(),
        reason: reason.trim() === '' ? null : reason.trim(),
      }
    }
    if (name.trim() === '') found.name = '氏名を入れてください'
    if (kanaParsed.value === '') found.nameKana = 'カナを入れてください'
    else if (kanaParsed.invalid !== '') found.nameKana = `カナには全角カタカナと空白だけを入れてください（入っている文字：${kanaParsed.invalid}）`
    if (birthParsed.kind === 'empty') found.birthDate = '生年月日を入れてください'
    if (birthParsed.kind === 'error') found.birthDate = birthParsed.message
    setErrors(found)
    if (Object.keys(found).length > 0 || birthParsed.kind !== 'ok') return null
    return {
      expectedVersionId: detail.currentVersionId,
      // サーバーの保存の形で送る。変えていない項目は、読んだ詳細と同じ値になる。
      name: storedName(name),
      nameKana: storedKana(kana),
      birthDate: birthParsed.iso,
      sex,
      postalCode: detail.postalCode,
      address: detail.address,
      phone: detail.phone,
      reason: reason.trim(),
    }
  }

  // 変えたかどうかは、サーバーの保存の形にそろえて比べる（空白の種類・数の違いは変更にしない。4.6節）。
  // 「変更あり」の印、［訂正の内容を確かめる］を押せるか、E2 の前→後、完了の文は、どれもこの比べ方による。
  const nameChanged = storedName(name) !== detail.name
  const kanaChanged = storedKana(kana) !== detail.nameKana
  const birthChanged = (birthParsed.kind === 'ok' ? birthParsed.iso : birth) !== detail.birthDate
  const changedIdentity = nameChanged || kanaChanged || birthChanged || sex !== detail.sex

  const send = async (body: CorrectionBody) => {
    setSending(true)
    setNotice(null)
    try {
      const r = await correctPatient(detail.patientId, body)
      if (r.ok) {
        setUnknown(null)
        await reload()
        const same = r.value.sameKanaAndBirthDatePatientCount
        onSaved(
          mode === 'contact'
            ? '保存しました（住所・電話番号）。'
            : `訂正しました（${(['name', 'nameKana', 'birthDate', 'sex'] as const).filter((f) => body[f] !== detail[f]).map((f) => fieldLabels[f]).join('・') || '基本情報'}）。` +
                (same !== null && same > 0 ? `訂正後のカナ・生年月日と同じ患者が ${same} 人います。同じ人なら同一人物の疑いの印を付けてください。` : ''),
        )
        return
      }
      const p = r.problem
      if (p.status === 409 && p.type === 'version-conflict') {
        const by = (p.body.recordedBy as { displayName?: string } | undefined)?.displayName ?? '職員'
        const at = typeof p.body.recordedAt === 'string' ? formatDateTime(p.body.recordedAt) : ''
        setUnknown(null)
        await reload()
        setNotice({
          kind: 'warning',
          text: `${by}が先に基本情報を変えました（${at}。あなた自身なら、別のタブか二度押しの可能性があります）。いまの内容を確かめて、入れ直してください。入力は残っています。`,
        })
        return
      }
      if (p.status === 404) {
        setNotice({ kind: 'error', text: 'この患者の基本情報を保存できませんでした。患者を開き直してください。' })
        return
      }
      if (p.status >= 500) {
        setUnknown(body)
        return
      }
      if (p.status === 400) {
        if (mode === 'contact' && p.errors.reason) {
          setNotice({ kind: 'error', text: '保存できませんでした。画面を読み直してから、もう一度変更してください。' })
          return
        }
        setErrors(p.errors)
        setNotice({ kind: 'error', text: '保存できませんでした。入力は残っています。欄の近くの文を見て直してください。' })
        return
      }
      setNotice({ kind: 'error', text: '保存できませんでした。入力は残っています。時間をおいてもう一度試してください。' })
    } catch (e) {
      if (e instanceof NetworkError) setUnknown(body)
      else {
        const text = failure(e, '保存できませんでした。入力は残っています')
        if (text !== '') setNotice({ kind: 'error', text })
      }
    } finally {
      setSending(false)
    }
  }

  const toConfirm = async () => {
    const body = build()
    if (body === null) return
    let same: string | null = null
    if (body.nameKana !== detail.nameKana || body.birthDate !== detail.birthDate) {
      try {
        const r = await searchPatients({ nameKanaExact: body.nameKana, birthDate: body.birthDate })
        const others = r.ok ? r.value.results.filter((x) => x.patientId !== detail.patientId) : null
        same =
          others === null
            ? '同じ患者がいるかを確かめられませんでした。'
            : others.length > 0
              ? `訂正後のカナ・生年月日と同じ患者がいます（${others.map((o) => `患者ID ${formatPatientNumber(o.patientNumber)}、氏名 ${o.name}`).join('／')}）。同じ人なら、訂正の後に同一人物の疑いの印を付けてください。別の人なら、訂正の内容が正しいかをもう一度確かめてください。`
              : null
      } catch {
        same = '同じ患者がいるかを確かめられませんでした。'
      }
    }
    setConfirm({ body, same })
  }

  const locked = sending || unknown !== null
  const err = (f: string) => (errors[f] ? <span className="field-error">{errors[f]}</span> : null)
  const changed = (yes: boolean) => (yes ? <strong className="tag">変更あり</strong> : null)

  return (
    <form
      aria-label={mode === 'contact' ? '住所・電話番号の変更' : '氏名・生年月日・性別の訂正'}
      noValidate
      onSubmit={(e) => {
        e.preventDefault()
        if (locked) return
        if (mode === 'contact') {
          const body = build()
          if (body !== null) void send(body)
        }
      }}
    >
      <h3>{mode === 'contact' ? '住所・電話番号を変更する' : '氏名・生年月日・性別を訂正する'}</h3>
      {notice !== null && <Notice kind={notice.kind}>{notice.text}</Notice>}
      {unknown !== null && (
        <Notice kind="warning">保存できたかどうか確かめられませんでした。［保存されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には保存されません）。</Notice>
      )}
      <fieldset disabled={locked} className="plain">
        <table className="compare-table">
          <thead>
            <tr>
              <th scope="col">項目</th>
              <th scope="col">いまの内容</th>
              <th scope="col">{mode === 'contact' ? '変更後' : '訂正後'}</th>
            </tr>
          </thead>
          <tbody>
            {mode === 'contact' ? (
              <>
                <tr>
                  <th scope="row">
                    <label htmlFor="edit-postal">郵便番号</label>
                  </th>
                  <td>{orNone(detail.postalCode)}</td>
                  <td>
                    <input id="edit-postal" ref={firstRef} className="id-input" value={postal} onChange={(e) => setPostal(e.target.value)} />
                    {err('postalCode')}
                  </td>
                </tr>
                <tr>
                  <th scope="row">
                    <label htmlFor="edit-address">住所</label>
                  </th>
                  <td>{orNone(detail.address)}</td>
                  <td>
                    <input id="edit-address" className="wide" value={address} onChange={(e) => setAddress(e.target.value)} />
                    {err('address')}
                  </td>
                </tr>
                <tr>
                  <th scope="row">
                    <label htmlFor="edit-phone">電話番号</label>
                  </th>
                  <td>{orNone(detail.phone)}</td>
                  <td>
                    <input id="edit-phone" value={phone} onChange={(e) => setPhone(e.target.value)} />
                    {err('phone')}
                  </td>
                </tr>
                <tr>
                  <th scope="row">
                    <label htmlFor="edit-reason">理由（任意）</label>
                  </th>
                  <td />
                  <td>
                    <input id="edit-reason" className="wide" value={reason} onChange={(e) => setReason(e.target.value)} />
                  </td>
                </tr>
              </>
            ) : (
              <>
                <tr>
                  <th scope="row">
                    <label htmlFor="edit-name">氏名</label>
                  </th>
                  <td>{detail.name}</td>
                  <td>
                    <input id="edit-name" ref={firstRef} value={name} onChange={(e) => setName(e.target.value)} />
                    {changed(nameChanged)}
                    {err('name')}
                  </td>
                </tr>
                <tr>
                  <th scope="row">
                    <label htmlFor="edit-kana">カナ</label>
                  </th>
                  <td>{detail.nameKana}</td>
                  <td>
                    <input id="edit-kana" value={kana} onChange={(e) => setKana(e.target.value)} onBlur={() => setKana(storedKana(kana))} />
                    {changed(kanaChanged)}
                    {err('nameKana')}
                  </td>
                </tr>
                <tr>
                  <th scope="row">
                    <label htmlFor="edit-birth">生年月日</label>
                  </th>
                  <td>{formatBirth(detail.birthDate, detail.age)}</td>
                  <td>
                    <input id="edit-birth" value={birth} onChange={(e) => setBirth(e.target.value)} />
                    <span className="field-echo">{birthParsed.kind === 'ok' ? `→ ${formatBirth(birthParsed.iso, birthParsed.age)}` : ''}</span>
                    {changed(birthParsed.kind === 'ok' && birthChanged)}
                    {err('birthDate')}
                  </td>
                </tr>
                <tr>
                  <th scope="row">性別</th>
                  <td>{sexLabels[detail.sex]}</td>
                  <td role="radiogroup" aria-label="訂正後の性別">
                    {sexOrder.map((s) => (
                      <label key={s} className="choice">
                        <input type="radio" name="edit-sex" checked={sex === s} onChange={() => setSex(s)} />
                        {sexLabels[s]}
                      </label>
                    ))}
                    {changed(sex !== detail.sex)}
                  </td>
                </tr>
                <tr>
                  <th scope="row">
                    <label htmlFor="edit-reason">訂正の理由*</label>
                  </th>
                  <td />
                  <td>
                    <input id="edit-reason" className="wide" value={reason} onChange={(e) => setReason(e.target.value)} />
                    {err('reason')}
                  </td>
                </tr>
              </>
            )}
          </tbody>
        </table>
      </fieldset>
      <div className="form-actions">
        <button type="button" onClick={onCancel} disabled={sending}>
          やめる
        </button>
        <span className="spacer" />
        {unknown !== null ? (
          <button type="button" className="primary" disabled={sending} onClick={() => void send(unknown)}>
            保存されたか確かめる
          </button>
        ) : mode === 'contact' ? (
          <button type="submit" className="primary" disabled={sending}>
            {sending ? '保存しています…' : '保存する'}
          </button>
        ) : (
          <>
            {!changedIdentity && <span className="field-hint">変えた項目がありません。</span>}
            {changedIdentity && reason.trim() === '' && <span className="field-hint">訂正の理由を入れてください。</span>}
            <button type="button" className="primary" disabled={!changedIdentity || reason.trim() === '' || sending} onClick={() => void toConfirm()}>
              訂正の内容を確かめる
            </button>
          </>
        )}
      </div>
      {confirm !== null && (
        <CorrectionConfirm
          detail={detail}
          body={confirm.body}
          same={confirm.same}
          sending={sending}
          onCancel={() => setConfirm(null)}
          onConfirm={() => {
            const body = confirm.body
            setConfirm(null)
            void send(body)
          }}
        />
      )}
    </form>
  )
}

/** 画面E2：訂正の確かめ（4.6節。UI-5-1）。最初のフォーカスは［やめる］。 */
function CorrectionConfirm(props: { detail: PatientDetail; body: CorrectionBody; same: string | null; sending: boolean; onCancel: () => void; onConfirm: () => void }) {
  const { detail, body, same } = props
  const cancelRef = useRef<HTMLButtonElement>(null)
  const fields = (['name', 'nameKana', 'birthDate', 'sex'] as const).filter((f) => body[f] !== detail[f])
  return (
    <Dialog title="訂正の内容を確かめてください" onCancel={props.onCancel} initialFocus={cancelRef}>
      <p>
        対象の患者：{detail.name}（患者ID {formatPatientNumber(detail.patientNumber)}、生年月日 {formatBirth(detail.birthDate, detail.age)}）
      </p>
      <ul>
        {fields.map((f) => (
          <li key={f}>
            {fieldLabels[f]}：{fieldValue(detail, f)} → {fieldValue(body, f)}
          </li>
        ))}
      </ul>
      <p>訂正の理由：{body.reason}</p>
      <p>訂正すると、受付・会計の担当に、レセコンと検査会社などに渡した情報との食い違いを確かめる知らせが出ます。</p>
      {same !== null && <Notice kind="warning">{same}</Notice>}
      <div className="dialog-actions">
        <button type="button" ref={cancelRef} onClick={props.onCancel}>
          やめる
        </button>
        <span className="spacer" />
        <button type="button" className="danger" disabled={props.sending} onClick={props.onConfirm}>
          訂正する
        </button>
      </div>
    </Dialog>
  )
}

/** 食い違いを確かめたと記録する（4.9節）。 */
function AckDialog(props: { detail: PatientDetail; version: Version; before: Version | undefined; onClose: () => void; onDone: (text: string) => void }) {
  const { detail, version, before } = props
  const cancelRef = useRef<HTMLButtonElement>(null)
  const [error, setError] = useState<string | null>(null)
  const [sending, setSending] = useState(false)
  const failure = useFailureText()
  const submit = async () => {
    setSending(true)
    try {
      const r = await acknowledgeReview(detail.patientId, version.versionId)
      if (r.ok) {
        props.onDone(
          r.status === 201
            ? '確かめを記録しました。'
            : `この訂正は、${staffName(r.value.acknowledgedBy)}が先に確かめを記録しています（${formatDateTime(r.value.acknowledgedAt)}）。`,
        )
        return
      }
      setError('記録できませんでした。画面を読み直してから、もう一度試してください。')
    } catch (e) {
      setError(failure(e, '記録できませんでした'))
    } finally {
      setSending(false)
    }
  }
  return (
    <Dialog title="食い違いを確かめたと記録する" onCancel={props.onClose} initialFocus={cancelRef}>
      <p>
        対象の患者：{detail.name}（患者ID {formatPatientNumber(detail.patientNumber)}、生年月日 {formatBirth(detail.birthDate, detail.age)}）
      </p>
      <p>
        {formatDateTime(version.recordedAt)} の訂正（{staffName(version.recordedBy)}）
      </p>
      <ul>
        {version.changedFields.map((f) => (
          <li key={f}>
            {fieldLabels[f] ?? f}：{before ? fieldValue(before, f) : '―'} → {fieldValue(version, f)}
          </li>
        ))}
      </ul>
      {error !== null && <Notice kind="error">{error}</Notice>}
      <div className="dialog-actions">
        <button type="button" ref={cancelRef} onClick={props.onClose}>
          やめる
        </button>
        <span className="spacer" />
        <button type="button" className="danger" disabled={sending} onClick={() => void submit()}>
          記録する
        </button>
      </div>
    </Dialog>
  )
}

type HistoryRow = { at: string; op: string; staff: string; field: string; before: string; after: string; reason: string }

/** 変更・訂正の履歴（4.7節）。versions と identityLinkHistory を合わせ、新しい順に並べる。 */
function historyRows(detail: PatientDetail): HistoryRow[] {
  const rows: HistoryRow[] = []
  const byVersion = new Map(detail.versions.map((v) => [v.version, v]))
  for (const v of detail.versions) {
    const staff = staffName(v.recordedBy)
    if (v.changeKind === 'registration') {
      const dismissed = v.duplicateCheck?.dismissedCandidates ?? []
      const op =
        v.duplicateCheck?.result === 'registered_as_distinct'
          ? `別人として登録（確かめた候補：${dismissed.map((d) => `患者ID ${formatPatientNumber(d.patientNumber)}`).join('、')}）`
          : '登録'
      rows.push({ at: v.recordedAt, op, staff, field: '―', before: '―', after: '―', reason: v.reason ?? '―' })
    } else {
      const before = byVersion.get(v.version - 1)
      for (const f of v.changedFields) {
        rows.push({
          at: v.recordedAt,
          op: v.changeKind === 'contact_update' ? '変更' : '訂正',
          staff,
          field: fieldLabels[f] ?? f,
          before: before ? fieldValue(before, f) : '―',
          after: fieldValue(v, f),
          reason: v.reason ?? '―',
        })
      }
    }
    if (v.reviewAcknowledgement !== null) {
      rows.push({
        at: v.reviewAcknowledgement.acknowledgedAt,
        op: `訂正の食い違いを確かめた（${formatDateTime(v.recordedAt).slice(0, 10)} の訂正：${v.changedFields.map((f) => fieldLabels[f] ?? f).join('・')}）`,
        staff: staffName(v.reviewAcknowledgement.acknowledgedBy),
        field: '―',
        before: '―',
        after: '―',
        reason: '―',
      })
    }
  }
  for (const l of detail.identityLinkHistory) {
    const other = l.otherPatient ? `患者ID ${formatPatientNumber(l.otherPatient.patientNumber)}` : '（表示できない患者）'
    rows.push({ at: l.createdAt, op: `同一人物の疑いの印を付けた（相手：${other}）`, staff: staffName(l.createdBy), field: '―', before: '―', after: '―', reason: l.reason })
    if (l.removal !== null) {
      rows.push({ at: l.removal.removedAt, op: `印を外した（相手：${other}）`, staff: staffName(l.removal.removedBy), field: '―', before: '―', after: '―', reason: l.removal.reason })
    }
  }
  return rows.sort((a, b) => (a.at < b.at ? 1 : a.at > b.at ? -1 : 0))
}

function History({ detail }: { detail: PatientDetail }) {
  const [all, setAll] = useState(false)
  const rows = historyRows(detail)
  const shown = all ? rows : rows.slice(0, 10)
  return (
    <section aria-labelledby="history-title" className="panel">
      <h2 id="history-title">変更・訂正の履歴</h2>
      <table className="patient-table">
        <thead>
          <tr>
            <th scope="col">日時</th>
            <th scope="col">操作</th>
            <th scope="col">職員</th>
            <th scope="col">項目</th>
            <th scope="col">前</th>
            <th scope="col">後</th>
            <th scope="col">理由</th>
          </tr>
        </thead>
        <tbody>
          {shown.map((r, i) => (
            <tr key={i}>
              <td>{formatDateTime(r.at)}</td>
              <td>{r.op}</td>
              <td>{r.staff}</td>
              <td>{r.field}</td>
              <td>{r.before}</td>
              <td>{r.after}</td>
              <td>{r.reason}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {!all && rows.length > 10 && (
        <button type="button" onClick={() => setAll(true)}>
          すべて表示（{rows.length}件）
        </button>
      )}
    </section>
  )
}
