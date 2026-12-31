// 画面C：患者の基本情報（docs/specs/patients-ui.md 4.5〜4.9節）。画面D（住所・電話番号の変更）、
// 画面E（氏名・カナ・生年月日・性別の訂正）、確かめ待ちの記録、変更・訂正の履歴、B2 から開いたときの「開いて確かめる段」を含む。
// 器（#820 の画面の設計2・3節）：見出しの行だけを留め、「本日」の札と2列（広い画面は3列）の札を送る。操作の結果の知らせは、押した札の先頭に出す（UI-6-9）。
// 表示はいつも、業務画面の枠が1回で読んだ詳細（include=versions,identityLinkHistory）から描く。書き込みの後は読み直す。
import { useContext, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { flushSync } from 'react-dom'
import { Can } from '../auth/Can'
import type { PatientId } from './patientId'
import {
  acknowledgeReview,
  correctPatient,
  fieldLabels,
  ForbiddenError,
  NetworkError,
  searchPatients,
  staffName,
  type AccessReason,
  type CorrectionBody,
  type Demographics,
  type IdentityLink,
  type PatientDetail,
  type Version,
} from './api'
import { digitsOnly, formatBirth, formatDate, formatDateTime, formatPatientNumber, normalizeKana, orNone, parseBirthDate, sameText, sexLabels, sexOrder, storedKana, storedName } from './format'
import { carryInput, inputOf, isTouched, type CorrectionInput, type CorrectionKey } from './correctionInput'
import { AddLinkDialog, RemoveLinkDialog } from './LinkDialogs'
import { PatientsEnvContext, useFailureText } from './env'
import { takesPress } from './pressGuard'
import { Button, Dialog, DialogActions, DialogBody, DialogPatient, Mark, Notice, Panel, PatientNumber, Table, TextField, ZeroLook, type Column } from '../ui'
import { EnrollmentCard } from '../care/enrollment/EnrollmentCard'
import { useHasPermission } from '../auth/permissions'
import { UnauthorizedError } from '../auth/session'
import { dialogIsOpen, focusIsLost, useReveal, useWindowGate } from '../shell/leaving'
import type { AppointmentRow } from '../appointments/api'
import type { GuideSource } from '../nextVisit/useGuideSource'
import { PatientAppointmentsSection } from '../appointments/PatientAppointments'
import type { TodayEncounter } from '../reception/api'
import type { EncounterScreen } from '../reception/openActions'
import { Choice } from './Choices'
import { shownWithoutScroll } from '../records/shownWithoutScroll'
import { TodayCard } from './TodayCard'
import { usePatientToday } from './usePatientToday'
import { DECIDE_FIRST, RECORDING_BLOCKED } from './compareStep'
import frame from './PatientFrame.module.css'
import styles from './PatientScreen.module.css'

export type CompareRequest = {
  /** 登録しようとしている内容（B1 の入力）。 */
  input: Demographics
  onDifferent: () => void
  onSame: () => void
}

/**
 * 画面Cの読み直し。氏名・カナ・生年月日が変わっていたときの帯2の文を、呼ぶ側が必ず選ぶ（#1351）。
 * corrected：この画面の訂正が受け付けられた後だけ。others：それ以外（訂正が断られた後、印や確かめの記録の後）。変わっていれば、ほかの人の訂正である。
 * lead：読み直しも失敗して画面Cを閉じるときに、読めなかったことの前に出す文（断られたこと・保存できたことが、画面と一緒に消えないように）。
 */
export type ReloadPatient = (cause: 'corrected' | 'others', lead?: string) => Promise<void>

type Props = {
  detail: PatientDetail
  /** 開いたときに選んだ理由で、同じ include の詳細を読み直す。 */
  reload: ReloadPatient
  /** ログインしている職員の ID。先に変えたのが自分（別のタブ・二度押し）かを、表示名でなく ID で見分ける（UI-6-7）。 */
  myStaffId?: string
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
  /** 本日の受付の画面を開く（患者は開き直さない。patient-today-encounters.md 7.4）。 */
  onOpenEncounter?: (screen: EncounterScreen, encounter: TodayEncounter) => void
  /** 患者を開いたときに選んだ理由と、開く理由の窓（本日の受付の読みで、サーバーが理由を求めたとき。同 7.1）。 */
  accessReason?: AccessReason | null
  askReason?: () => Promise<AccessReason | null>
  /** ［患者を探す画面に戻る］と、予約を作る段の［患者を探し直す］（F2 と同じ）。 */
  onSearch?: () => void
  /** ［過去の記録を見る］（画面H。権限のない職種には渡さない）。 */
  onOpenHistory?: () => void
  /** 節K1（アレルギー）・節K2（既往歴・他院の処方薬）。docs/specs/patient-background.md 13.4・13.5節。 */
  background?: ReactNode
  /** 節K1・K2 の記録・訂正の段が開いているか（開いている間は、主な操作をその段の1つだけにする。VD-2-1）。 */
  backgroundFormOpen?: boolean
  /** 節I（保険・資格確認。docs/specs/insurance.md 13.4節）。「C.保険・資格確認」の区画として基本情報の後に置く。 */
  insurance?: ReactNode
  /** 画面Cの保険の知らせ（13.4節）。送る区画の先頭に、あるときだけ出す。 */
  insuranceNotice?: ReactNode
}

type Mode = 'view' | 'contact' | 'identity'

type Message = { kind: 'done' | 'warning' | 'error'; text: string } | null

/** 知らせを出す場所（操作した札）。食い違いの確かめは囲みが消えるので、囲みのあった場所に出す。 */
type Place = 'basic' | 'links' | 'review'

const PERM_REGISTER = 'patient.register'
const PERM_FLAG = 'patient.duplicate_flag'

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

export function PatientScreen({ detail, reload, myStaffId, notices, compare, onOpenOther, onDirtyChange, onReviewRecorded, acceptFrom = null, guideSource = null, onGuideSourceClosed, onShowEncounter, onOpenEncounter, accessReason = null, askReason, onSearch, onOpenHistory, background, backgroundFormOpen = false, insurance, insuranceNotice }: Props) {
  const canViewAll = useHasPermission(PERM_APPOINTMENT_VIEW)
  const canViewNutrition = useHasPermission(PERM_APPOINTMENT_NUTRITION_VIEW)
  const canViewAppointments = canViewAll || canViewNutrition
  /**
   * この患者の本日の受付と予約（画面AP2・「本日」の札）。画面Cは開いた回ごとに作り直される（枠の key に開いた回の印）ので、前の患者・前の回の応答は捨てられる（13.2）。
   * 受付の段（予約から・どの予約で受け付けるか）も、同じ読み出しの結果を使う（13.11 の6）。
   */
  const { today, appointments, rereadAppointments } = usePatientToday({ patientId: detail.patientId, enabled: canViewAll, canViewAppointments, accessReason, askReason })
  const [mode, setMode] = useState<Mode>('view')
  const [message, setMessage] = useState<{ place: Place; kind: 'done' | 'warning' | 'error'; text: string } | null>(null)
  const [dialog, setDialog] = useState<null | { kind: 'link' } | { kind: 'unlink'; link: IdentityLink } | { kind: 'ack'; version: Version; before: Version | undefined }>(null)
  const [showRemoved, setShowRemoved] = useState(false)
  /** 受付の段（「本日」の札の中。visit-flow.md 14.4節）に入力があるか。 */
  const [acceptDirty, setAcceptDirty] = useState(false)
  /** 予約を作る段（画面AP3）を開いているか、職員が入れた入力があるか（UI-3-8・appointments.md 13.2。別の患者を開く前に知らせる）。 */
  const [creatingAppointment, setCreatingAppointment] = useState(guideSource !== null)
  const [createAppointmentDirty, setCreateAppointmentDirty] = useState(false)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const contactRef = useRef<HTMLButtonElement>(null)
  const identityRef = useRef<HTMLButtonElement>(null)
  /** 操作の後に、body に落ちたフォーカスを知らせへ拾うか（保存した直後と、読み直してボタンがなくなった後の両方で見る。UI-7-6）。 */
  const rescue = useRef(false)
  const [settled, setSettled] = useState(0)

  useEffect(() => {
    headingRef.current?.focus()
  }, [detail.patientId])

  useEffect(() => {
    onDirtyChange(mode !== 'view' || acceptDirty || createAppointmentDirty)
  }, [mode, acceptDirty, createAppointmentDirty, onDirtyChange])
  useEffect(() => () => onDirtyChange(false), [onDirtyChange])

  // ほかの所へ移っていれば奪わない。窓の後片付け（開く前の場所へ戻す）の後に見るため、useEffect に置く。
  useEffect(() => {
    if (rescue.current && (document.activeElement === null || document.activeElement === document.body)) messageRef.current?.focus()
  }, [message, dialog, mode, detail, settled])
  useEffect(() => {
    rescue.current = false
  }, [settled])

  /** ［同じ人だった：登録をやめる］で段が消えたら、押したボタンも消えるので、フォーカスを画面の見出しへ拾う（UI-7-6。#1499）。 */
  const comparing = compare !== null
  const wasComparing = useRef(comparing)
  useLayoutEffect(() => {
    const ended = wasComparing.current && !comparing
    wasComparing.current = comparing
    if (ended && (document.activeElement === null || document.activeElement === document.body)) headingRef.current?.focus()
  }, [comparing])

  /** D・E1 の［やめる］で閉じた後に、開いたボタンへフォーカスを戻す。 */
  const cancelled = useRef<Mode>('view')
  useLayoutEffect(() => {
    if (mode !== 'view' || cancelled.current === 'view') return
    const target = cancelled.current === 'contact' ? contactRef.current : identityRef.current
    cancelled.current = 'view'
    target?.focus()
  }, [mode])

  const show = (place: Place, text: NonNullable<Message>) => {
    rescue.current = true
    setMessage({ place, ...text })
  }
  const afterWrite = async (place: Place, text: NonNullable<Message>) => {
    setDialog(null)
    show(place, text)
    // 訂正ではないので、変わっていればほかの人の訂正（#1351）
    await reload('others')
    setSettled((n) => n + 1)
  }
  const messageAt = (place: Place) =>
    message !== null &&
    message.place === place && (
      <div ref={messageRef} tabIndex={-1} className={styles.focusable}>
        <Notice kind={message.kind}>{message.text}</Notice>
      </div>
    )
  const edit = (next: Mode) => {
    setMessage(null)
    setMode(next)
  }

  const versionsOldFirst = [...detail.versions].sort((a, b) => a.version - b.version)
  const pending = versionsOldFirst.filter((v) => v.changeKind === 'identity_correction' && v.reviewAcknowledgement === null)
  const removed = detail.identityLinkHistory.filter((l) => l.removal !== null)

  return (
    <section aria-labelledby="patient-title" className={frame.screen}>
      <ZeroLook>
        <div className={frame.head}>
          <h1 id="patient-title" ref={headingRef} tabIndex={-1} className={frame.title}>
            基本情報：{detail.name}（患者ID <PatientNumber value={detail.patientNumber} />）
          </h1>
          <span className={frame.spacer} />
          <span className={frame.headActions}>
            {onOpenHistory !== undefined && <Button onClick={onOpenHistory}>過去の記録を見る</Button>}
            {onSearch !== undefined && <Button onClick={onSearch}>患者を探す画面に戻る</Button>}
          </span>
        </div>
        <div className={`${frame.area} ${styles.area}`}>
          <div className={styles.stack}>
            {insuranceNotice}
            {notices.map((n, i) => (
              <Notice key={i} kind="done">
                {n}
              </Notice>
            ))}
            {messageAt('review')}
            {pending.length > 0 && (
              <Panel title="基本情報の訂正あり：レセコンと、検査会社などに渡した情報との食い違いを確かめてください">
                {pending.map((v) => {
                  const before = versionsOldFirst.find((x) => x.version === v.version - 1)
                  return (
                    <div key={v.versionId}>
                      <p className={styles.text}>
                        {formatDateTime(v.recordedAt)} {staffName(v.recordedBy)}　理由：{v.reason ?? 'なし'}
                      </p>
                      <ul className={styles.list}>
                        {v.changedFields.map((f) => (
                          <li key={f}>
                            {fieldLabels[f] ?? f}：{before ? fieldValue(before, f) : '―'} → {fieldValue(v, f)}
                          </li>
                        ))}
                      </ul>
                      <Can permission={PERM_REGISTER}>
                        <Button onClick={() => setDialog({ kind: 'ack', version: v, before })}>食い違いを確かめたと記録する</Button>
                      </Can>
                    </div>
                  )
                })}
              </Panel>
            )}
            {/* この段の間は、開いた患者の記録・予約・台帳への書き込みを止める（4.3節。#1499）ので、失われる書きかけも残らない */}
            {compare !== null && <ComparePanel detail={detail} compare={compare} />}
            <TodayCard
              detail={detail}
              today={today}
              canViewAppointments={canViewAppointments}
              // 患者が違う予約は使わない（起きないはずの食い違い）
              acceptFrom={acceptFrom !== null && acceptFrom.row.patientId === detail.patientId ? acceptFrom : null}
              comparing={comparing}
              otherFormOpen={mode !== 'view' || creatingAppointment || backgroundFormOpen}
              onDirtyChange={setAcceptDirty}
              onShowEncounter={onShowEncounter}
              onOpenEncounter={onOpenEncounter}
              onOpenOther={onOpenOther}
            />
            <div className={styles.cards}>
              <Panel
                title="患者の情報"
                actions={
                  mode === 'view' ? (
                    <Can permission={PERM_REGISTER}>
                      <Button ref={contactRef} disabled={comparing} onClick={() => edit('contact')}>
                        住所・電話番号を変更する
                      </Button>
                    </Can>
                  ) : undefined
                }
              >
                {messageAt('basic')}
                {mode === 'view' ? (
                  <>
                    <dl className={styles.fields}>
                      <dt>氏名</dt>
                      <dd className={styles.strong}>{detail.name}</dd>
                      <dt>カナ</dt>
                      <dd>{detail.nameKana}</dd>
                      <dt>生年月日</dt>
                      <dd className={styles.strong}>{formatBirth(detail.birthDate, detail.age)}</dd>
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
                      <div className={styles.actions}>
                        <Button ref={identityRef} disabled={comparing} onClick={() => edit('identity')}>
                          氏名・生年月日・性別を訂正する
                        </Button>
                        {comparing && <span className={styles.hint}>{DECIDE_FIRST}</span>}
                      </div>
                    </Can>
                  </>
                ) : (
                  <EditForm
                    key={mode}
                    mode={mode}
                    detail={detail}
                    onCancel={() => {
                      cancelled.current = mode
                      setMode('view')
                    }}
                    reload={reload}
                    myStaffId={myStaffId}
                    onSaved={(text) => {
                      setMode('view')
                      show('basic', { kind: 'done', text })
                      setSettled((n) => n + 1)
                    }}
                  />
                )}
              </Panel>
              <div className={styles.cell}>{background}</div>
              <div className={styles.cell}>{insurance}</div>
              {canViewAppointments && (
                <PatientAppointmentsSection
                  detail={detail}
                  state={appointments}
                  reload={rereadAppointments}
                  onSearch={() => onSearch?.()}
                  onCreatingChange={setCreatingAppointment}
                  onCreateDirtyChange={setCreateAppointmentDirty}
                  guideSource={guideSource}
                  onGuideSourceClosed={onGuideSourceClosed}
                  blockedReason={comparing ? RECORDING_BLOCKED : undefined}
                />
              )}
              <Panel
                title="同一人物の疑い"
                headingId="links-title"
                actions={
                  <Can permission={PERM_FLAG}>
                    <Button onClick={() => setDialog({ kind: 'link' })}>同一人物の疑いの印を付ける</Button>
                  </Can>
                }
              >
                {messageAt('links')}
                {detail.identityLinks.length === 0 ? (
                  <p className={styles.text}>同一人物の疑いの印はありません。</p>
                ) : (
                  <ul className={styles.links}>
                    {detail.identityLinks.map((l) => (
                      <li key={l.linkId}>
                        <LinkLine link={l} onOpenOther={onOpenOther} />
                        <Can permission={PERM_FLAG}>
                          <Button onClick={() => setDialog({ kind: 'unlink', link: l })}>印を外す</Button>
                        </Can>
                      </li>
                    ))}
                  </ul>
                )}
                {removed.length > 0 && (
                  <>
                    <div className={styles.actions}>
                      <Button variant="quiet" aria-expanded={showRemoved} onClick={() => setShowRemoved((v) => !v)}>
                        {showRemoved ? '外した印を隠す' : `外した印を表示（${removed.length}件）`}
                      </Button>
                    </div>
                    {showRemoved && (
                      <ul className={styles.links}>
                        {removed.map((l) => (
                          <li key={l.linkId}>
                            <LinkLine link={l} onOpenOther={onOpenOther} removed />
                          </li>
                        ))}
                      </ul>
                    )}
                  </>
                )}
              </Panel>
              <div className={styles.cell}>
                <EnrollmentCard detail={detail} reloadPatient={() => reload('others')} blockedReason={comparing ? DECIDE_FIRST : undefined} />
              </div>
              <div className={styles.full}>
                <History detail={detail} />
              </div>
            </div>
          </div>
        </div>

        {dialog?.kind === 'link' && (
          <AddLinkDialog patient={detail} onClose={() => setDialog(null)} onDone={(text) => void afterWrite('links', { kind: 'done', text })} />
        )}
        {dialog?.kind === 'unlink' && (
          <RemoveLinkDialog patient={detail} link={dialog.link} onClose={() => setDialog(null)} onDone={(text) => void afterWrite('links', { kind: 'done', text })} />
        )}
        {dialog?.kind === 'ack' && (
          <AckDialog
            detail={detail}
            version={dialog.version}
            before={dialog.before}
            onClose={() => setDialog(null)}
            onDone={(text) => {
              onReviewRecorded()
              void afterWrite('review', { kind: 'done', text })
            }}
          />
        )}
      </ZeroLook>
    </section>
  )
}

/** 印の1件：相手の患者／付けた職員と理由（外した印は、外した職員と理由も）。 */
function LinkLine({ link, onOpenOther, removed = false }: { link: IdentityLink; onOpenOther: (patientId: PatientId, identity: string, name: string) => void; removed?: boolean }) {
  const o = link.otherPatient
  return (
    <div className={styles.link}>
      <span className={styles.line}>
        {removed && <Mark kind="caution">外した印</Mark>}
        相手：
        {o === null ? (
          '（表示できない患者）'
        ) : (
          <Button variant="quiet" onClick={() => onOpenOther(o.patientId, `患者ID ${formatPatientNumber(o.patientNumber)}  ${o.name}  ${o.nameKana}  ${formatDate(o.birthDate)}`, o.name)}>
            患者ID {formatPatientNumber(o.patientNumber)}
          </Button>
        )}
        {o !== null && ` ${o.name}  ${o.nameKana}  ${formatDate(o.birthDate)}  ${sexLabels[o.sex]}`}
      </span>
      <span className={styles.line}>
        付けた職員：{staffName(link.createdBy)}（{formatDateTime(link.createdAt)}）　理由：{link.reason}
      </span>
      {removed && link.removal !== null && (
        <span className={styles.line}>
          外した職員：{staffName(link.removal.removedBy)}（{formatDateTime(link.removal.removedAt)}）　外した理由：{link.removal.reason}
        </span>
      )}
    </div>
  )
}

/** B2 から候補を開いたときの「開いて確かめる段」（4.3節）。同じ人かを決めるまで、連絡先を変えさせず、開いた患者の記録・予約・台帳にも書かせない。 */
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
    <Panel variant="today" headingRef={headingRef} title={`登録の途中です：入力した内容と、開いた患者（患者ID ${formatPatientNumber(detail.patientNumber)}）を比べてください（まだ登録していません）`}>
      <table className={styles.table}>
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
              <td>{empty(r.mine) || empty(r.theirs) ? (empty(r.mine) && empty(r.theirs) ? '' : '比べられない') : r.same ? '' : <Mark kind="caution">違う</Mark>}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {incomparable && <p className={styles.text}>比べられない項目があります（片方だけに入っている項目）。</p>}
      <p className={styles.text}>
        {differs
          ? '住所・電話番号などが違います。同じ人かどうかを、診察券、以前に来院したことがあるか、資格確認書などで本人に確かめてください。'
          : '入力した内容と、開いた患者の内容は同じです。本人に確かめてから［同じ人だった：登録をやめる］を押してください。'}
      </p>
      <div className={styles.actions}>
        <Button onClick={compare.onDifferent}>別の人だった：登録に戻る</Button>
        <span className={styles.spacer} />
        <Button variant="heavy" onClick={compare.onSame}>
          同じ人だった：登録をやめる
        </Button>
      </div>
    </Panel>
  )
}

type EditProps = {
  mode: 'contact' | 'identity'
  detail: PatientDetail
  onCancel: () => void
  onSaved: (text: string) => void
  reload: ReloadPatient
  myStaffId?: string
}

/** 基本情報を先に変えた人と時刻。 */
type ChangedBy = { readonly staffId?: string; readonly name: string; readonly at: string }

/** 先に変えたのが自分なら「別の人」と読ませない（UI-6-7。4.6節）。自分かを ID で決められないときは、自分のこともあると添える。 */
function changedByText({ staffId, name, at }: ChangedBy, myStaffId: string | undefined): { by: string; mine: boolean; when: string } {
  if (myStaffId === undefined || staffId === undefined) return { by: name, mine: false, when: `（${at}。あなた自身なら、別のタブか二度押しの可能性があります）` }
  return staffId === myStaffId ? { by: 'あなた', mine: true, when: `（${at}。別のタブか、二度押しの可能性があります）` } : { by: name, mine: false, when: `（${at}）` }
}

const REPLACED = '触っていない欄は、いまの内容に替えました。'

/** 画面D・E1（4.6節）。送る本文は、変えない項目を、読んだ詳細の値のまま入れる（部分の更新ではないため）。 */
function EditForm({ mode, detail, onCancel, onSaved, reload, myStaffId }: EditProps) {
  const [input, setInput] = useState<CorrectionInput>(() => inputOf(detail))
  /** 欄のもとになっている、読んだ内容。 */
  const [read, setRead] = useState(detail)
  /** 欄を開いている間の読み直し（断られた後・印を付けた後など）で、版が替わったこと。次に送るまで知らせる。 */
  const [moved, setMoved] = useState<(ChangedBy & { readonly versionId: string }) | null>(null)
  /** 断られた（409）ことを知らせた版。その版に替わったことは、断りの文が言っているので、重ねて出さない。 */
  const [refusedBy, setRefusedBy] = useState<unknown>(null)
  if (read !== detail) {
    setRead(detail)
    if (read.currentVersionId !== detail.currentVersionId) {
      // 描く前に替える：読み直しを待つ間に打った分も含めて触った欄は残し、触っていない欄を前の値のまま見せない・送らない（#1391）
      setInput(carryInput(input, read, detail))
      const v = detail.versions.find((x) => x.versionId === detail.currentVersionId)
      setMoved({ versionId: detail.currentVersionId, staffId: v?.recordedBy.staffId, name: v?.recordedBy.displayName ?? '職員', at: v === undefined ? '' : formatDateTime(v.recordedAt) })
    }
  }
  const { name, nameKana: kana, birthDate: birth, sex, postalCode: postal, address, phone } = input
  const put = (key: Exclude<CorrectionKey, 'sex'>) => (v: string) => setInput((cur) => ({ ...cur, [key]: v }))
  const touched = (key: CorrectionKey) => isTouched(input, detail, key)
  const [reason, setReason] = useState('')
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [notice, setNotice] = useState<Message>(null)
  const [sending, setSending] = useState(false)
  /** 結果が分からない要求（同じ内容で送り直す。6節）。 */
  const [unknown, setUnknown] = useState<CorrectionBody | null>(null)
  /** 確かめの窓に出すもの。before は「前 → 後」の前（窓を開いた後に読み直しても、見せた中身を替えない。送れば 409 になる）。 */
  const [confirm, setConfirm] = useState<{ body: CorrectionBody; same: string | null; before: PatientDetail } | null>(null)
  /** 確かめの準備（同じ患者を探す検索）を待っているか。 */
  const [preparing, setPreparing] = useState(false)
  /**
   * 続けて、確かめの窓を開かずに終わった回数（ほかの窓が出ている・離れようとした・今の版が替わった。UI-5-11）。
   * 知らせは窓が開くまで残す（押したときに消すと、下のボタンが動いて、2度押しの2回目がほかの所に当たる）。
   */
  const [notOpened, setNotOpened] = useState(0)
  const besideRef = useRef<HTMLDivElement>(null)
  useReveal(besideRef, notOpened > 0 ? notOpened : null)
  const windowGate = useWindowGate()
  const versionNow = useRef(detail.currentVersionId)
  useLayoutEffect(() => {
    versionNow.current = detail.currentVersionId
  }, [detail.currentVersionId])

  /** 送った結果の知らせを出した回数。増えるたびに、知らせへフォーカスを移す。 */
  const [told, setTold] = useState(0)
  const tell = (m: NonNullable<Message>) => {
    setNotice(m)
    setTold((n) => n + 1)
  }
  const formRef = useRef<HTMLFormElement>(null)
  const noticeRef = useRef<HTMLDivElement>(null)
  const unknownRef = useRef<HTMLDivElement>(null)
  /** 面を送って見せた知らせ。 */
  const brought = useRef(new Set<HTMLElement>())
  /** 知らせへフォーカスを移す（面の外にあれば、見えるところまで送られる）。 */
  const bring = (el: HTMLElement | null) => {
    if (el === null) return
    el.focus()
    brought.current.add(el)
  }
  // 送っている間は欄もボタンも押せないので、フォーカスは body に落ちる（UI-7-6・UI-7-9）。知らせへ移すと、知らせが面の中へ送られ（UI-6-9）、
  // 続けての Enter でも送られない。待つ間に職員がほかの所へ移っていたら奪わない。
  useEffect(() => {
    if (told === 0 || dialogIsOpen()) return
    if (focusIsLost() || formRef.current?.contains(document.activeElement) === true) bring(unknownRef.current ?? noticeRef.current)
  }, [told])
  const toldAt = useRef<number | null>(null)
  useLayoutEffect(() => {
    brought.current.clear()
    if (notice !== null || moved !== null) toldAt.current = performance.now()
  }, [notice, moved])
  /**
   * 住所・電話番号には確かめの窓がないので、知らせを読む前の押しで、ほかの職員の値を上書きしない。知らせが出てから1秒までの押し（欄の Enter も。UI-5-6）と、
   * 知らせが面の外に隠れている間の押し（印を付けて下へ送られている、など。UI-6-9）は受けず、知らせを見せる。
   */
  const readsNotices = (): boolean => {
    const shown = [noticeRef.current, besideRef.current].filter((n) => n !== null)
    const hidden = shown.find((n) => !brought.current.has(n) && !shownWithoutScroll(n))
    if (takesPress(toldAt, 1) && hidden === undefined) return true
    toldAt.current = performance.now()
    bring(hidden ?? shown[0] ?? null)
    return false
  }
  const env = useContext(PatientsEnvContext)
  const failure = useFailureText()
  const firstRef = useRef<HTMLInputElement>(null)

  useEffect(() => {
    firstRef.current?.focus()
  }, [])

  const birthParsed = parseBirthDate(birth)
  const kanaParsed = normalizeKana(kana)

  const build = (): CorrectionBody | null => {
    const found: Record<string, string> = {}
    const typed = (key: 'postalCode' | 'address' | 'phone') => (!touched(key) ? detail[key] : input[key].trim() === '' ? null : input[key].trim())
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
        postalCode: typed('postalCode'),
        address: typed('address'),
        phone: typed('phone'),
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

  // 変えたかどうかは、サーバーの保存の形にそろえて比べる（空白の種類・数の違いは変更にしない。4.6節。correctionInput.ts）。
  // 「変更あり」の印、［訂正の内容を確かめる］を押せるか、E2 の前→後、完了の文、読み直した後に残す入力は、どれもこの比べ方による。
  const nameChanged = touched('name')
  const kanaChanged = touched('nameKana')
  const birthChanged = touched('birthDate')
  const sexChanged = touched('sex')
  const changedIdentity = nameChanged || kanaChanged || birthChanged || sexChanged

  const send = async (body: CorrectionBody) => {
    setSending(true)
    setNotice(null)
    setMoved(null)
    try {
      const r = await correctPatient(detail.patientId, body)
      if (r.ok) {
        setUnknown(null)
        const same = r.value.sameKanaAndBirthDatePatientCount
        const done =
          mode === 'contact'
            ? '保存しました（住所・電話番号）。'
            : `訂正しました（${(['name', 'nameKana', 'birthDate', 'sex'] as const).filter((f) => body[f] !== detail[f]).map((f) => fieldLabels[f]).join('・') || '基本情報'}）。` +
              (same !== null && same > 0 ? `訂正後のカナ・生年月日と同じ患者が ${same} 人います。同じ人なら同一人物の疑いの印を付けてください。` : '')
        await reload('corrected', done)
        onSaved(done)
        return
      }
      const p = r.problem
      if (p.status === 409 && p.type === 'version-conflict') {
        const who = p.body.recordedBy as { staffId?: string; displayName?: string } | undefined
        const { by, mine, when } = changedByText({ staffId: who?.staffId, name: who?.displayName ?? '職員', at: typeof p.body.recordedAt === 'string' ? formatDateTime(p.body.recordedAt) : '' }, myStaffId)
        setUnknown(null)
        // 結果が分からない後の確かめ直しでは、最初の送信が届いていて、その後に変えられたこともある。「保存していません」と言い切らない（UI-6-2）
        await reload(
          'others',
          unknown === null ? `${by}が先に基本情報を変えたため${when}、入力した内容は保存していません。` : `${by}が基本情報を変えています${when}。入力した内容が保存されたかどうかは、確かめられませんでした。`,
        )
        setRefusedBy(p.body.versionId)
        tell({
          kind: 'warning',
          text:
            (mine ? `あなたが先に基本情報を変えています${when}。` : `${by}が先に基本情報を変えました${when}。`) +
            (unknown === null ? '' : 'その前に、さきほど送った内容が保存されていることもあります。') +
            `いまの内容を確かめて${mine ? '' : '、入れ直して'}ください。入力は残っています。${REPLACED}`,
        })
        return
      }
      if (p.status === 404) {
        tell({ kind: 'error', text: 'この患者の基本情報を保存できませんでした。患者を開き直してください。' })
        return
      }
      if (p.status >= 500) {
        setUnknown(body)
        setTold((n) => n + 1)
        return
      }
      if (p.status === 400) {
        if (mode === 'contact' && p.errors.reason) {
          tell({ kind: 'error', text: '保存できませんでした。画面を読み直してから、もう一度変更してください。' })
          return
        }
        setErrors(p.errors)
        tell({ kind: 'error', text: '保存できませんでした。入力は残っています。欄の近くの文を見て直してください。' })
        return
      }
      tell({ kind: 'error', text: '保存できませんでした。入力は残っています。時間をおいてもう一度試してください。' })
    } catch (e) {
      if (e instanceof NetworkError) {
        setUnknown(body)
        setTold((n) => n + 1)
      } else {
        const text = failure(e, '保存できませんでした。入力は残っています')
        if (text !== '') tell({ kind: 'error', text })
      }
    } finally {
      setSending(false)
    }
  }

  const toConfirm = async () => {
    if (preparing) return
    const mayOpen = windowGate()
    const body = build()
    if (body === null) return
    let same: string | null = null
    if (body.nameKana !== detail.nameKana || body.birthDate !== detail.birthDate) {
      setPreparing(true)
      try {
        const r = await searchPatients({ nameKanaExact: body.nameKana, birthDate: body.birthDate })
        const others = r.ok ? r.value.results.filter((x) => x.patientId !== detail.patientId) : null
        same =
          others === null
            ? '同じ患者がいるかを確かめられませんでした。'
            : others.length > 0
              ? `訂正後のカナ・生年月日と同じ患者がいます（${others.map((o) => `患者ID ${formatPatientNumber(o.patientNumber)}、氏名 ${o.name}`).join('／')}）。同じ人なら、訂正の後に同一人物の疑いの印を付けてください。別の人なら、訂正の内容が正しいかをもう一度確かめてください。`
              : null
      } catch (e) {
        if (e instanceof UnauthorizedError) {
          setPreparing(false)
          env.onUnauthorized()
          return
        }
        // ロック中かもしれないので、セッションを問い直す（UI-6-6）。ロック中でなければ、訂正は止めない（4.6節）
        if (e instanceof ForbiddenError) env.onForbidden()
        same = '同じ患者がいるかを確かめられませんでした。'
      }
    }
    const open = mayOpen() && versionNow.current === body.expectedVersionId
    flushSync(() => {
      setPreparing(false)
      setNotOpened((n) => (open ? 0 : n + 1))
      if (open) setConfirm({ body, same, before: detail })
    })
  }

  const locked = sending || unknown !== null
  /** 確かめの準備を待つ間と窓が出ている間は、欄を読むだけにする（書いた変更が、窓にも送る中身にも入らずに消えるため。UI-5-10 の(3)。#1486）。 */
  const readOnly = preparing || confirm !== null
  const changed = (yes: boolean) => (yes ? <Mark kind="caution">変更あり</Mark> : null)
  /** 1行：項目／いまの内容／入れる欄。欄の名前は、行の見出しと同じ（読み上げに付ける）。 */
  const line = (label: string, now: ReactNode, field: ReactNode, mark?: ReactNode) => (
    <tr>
      <th scope="row">{label}</th>
      <td>{now}</td>
      <td>
        {field}
        {mark}
      </td>
    </tr>
  )
  /** 読み直しで版が替わったことは、押すボタンのすぐ上に出す。送っている間と、結果が分からない間は出さない（自分の訂正が入った版のこともある）。 */
  const movedText = moved === null || moved.versionId === refusedBy || locked ? null : changedByText(moved, myStaffId)
  const text = (label: string, value: string, onChange: (v: string) => void, error: string | undefined) => ({
    label,
    labelHidden: true,
    fill: true,
    className: styles.input,
    value,
    error,
    readOnly,
    onChange: (e: { target: { value: string } }) => onChange(e.target.value),
  })

  return (
    <form
      ref={formRef}
      aria-label={mode === 'contact' ? '住所・電話番号の変更' : '氏名・生年月日・性別の訂正'}
      noValidate
      onSubmit={(e) => {
        e.preventDefault()
        if (locked) return
        if (mode === 'contact') {
          if (!readsNotices()) return
          const body = build()
          if (body !== null) void send(body)
        }
      }}
    >
      <h3 className={styles.subtitle}>{mode === 'contact' ? '住所・電話番号を変更する' : '氏名・生年月日・性別を訂正する'}</h3>
      {notice !== null && (
        <div ref={noticeRef} tabIndex={-1} className={styles.focusable}>
          <Notice kind={notice.kind}>{notice.text}</Notice>
        </div>
      )}
      <fieldset disabled={locked} className={styles.plain}>
        <table className={styles.table}>
          <thead>
            <tr>
              <th scope="col">項目</th>
              <th scope="col">いまの内容</th>
              <th scope="col" className={styles.inputColumn}>
                {mode === 'contact' ? '変更後' : '訂正後'}
              </th>
            </tr>
          </thead>
          <tbody>
            {mode === 'contact' ? (
              <>
                {line('郵便番号', orNone(detail.postalCode), <TextField ref={firstRef} {...text('郵便番号', postal, put('postalCode'), errors.postalCode)} />)}
                {line('住所', orNone(detail.address), <TextField {...text('住所', address, put('address'), errors.address)} />)}
                {line('電話番号', orNone(detail.phone), <TextField {...text('電話番号', phone, put('phone'), errors.phone)} />)}
                {line('理由（任意）', '', <TextField {...text('理由（任意）', reason, setReason, undefined)} />)}
              </>
            ) : (
              <>
                {line('氏名', detail.name, <TextField ref={firstRef} {...text('氏名', name, put('name'), errors.name)} />, changed(nameChanged))}
                {line('カナ', detail.nameKana, <TextField {...text('カナ', kana, put('nameKana'), errors.nameKana)} onBlur={() => put('nameKana')(storedKana(kana))} />, changed(kanaChanged))}
                {line(
                  '生年月日',
                  formatBirth(detail.birthDate, detail.age),
                  <TextField {...text('生年月日', birth, put('birthDate'), errors.birthDate)} hint={birthParsed.kind === 'ok' ? `→ ${formatBirth(birthParsed.iso, birthParsed.age)}` : undefined} />,
                  changed(birthParsed.kind === 'ok' && birthChanged),
                )}
                {line(
                  '性別',
                  sexLabels[detail.sex],
                  <div role="radiogroup" aria-label="訂正後の性別" className={styles.sexes}>
                    {sexOrder.map((s) => (
                      <Choice key={s}>
                        <input type="radio" name="edit-sex" checked={sex === s} disabled={readOnly} onChange={() => setInput((cur) => ({ ...cur, sex: s }))} />
                        {sexLabels[s]}
                      </Choice>
                    ))}
                  </div>,
                  changed(sexChanged),
                )}
                {line('訂正の理由*', '', <TextField {...text('訂正の理由*', reason, setReason, errors.reason)} />)}
              </>
            )}
          </tbody>
        </table>
      </fieldset>
      {/* 押すボタンの名前を挙げる知らせは、そのボタンのすぐ上に出す（UI-6-2） */}
      {unknown !== null && (
        <div ref={unknownRef} tabIndex={-1} className={styles.focusable}>
          <Notice kind="warning">保存できたかどうか確かめられませんでした。［保存されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には保存されません）。</Notice>
        </div>
      )}
      {(movedText !== null || notOpened > 0) && (
        <div ref={besideRef} tabIndex={-1} className={styles.focusable}>
          {movedText !== null && (
            <Notice kind="warning">{`${movedText.by}が基本情報を変えました${movedText.when}。いまの内容を確かめてください。入力は残っています。${REPLACED}`}</Notice>
          )}
          {notOpened > 0 && <Notice kind="warning">訂正の確かめへ進んでいません。訂正するときは、もう一度［訂正の内容を確かめる］を押してください。</Notice>}
        </div>
      )}
      <div className={styles.actions}>
        <Button onClick={onCancel} disabled={sending}>
          やめる
        </Button>
        {/* 待つ間の文は、ボタンの間の空きに収める（段を足すとボタンが動き、2度押しの2回目が外れてフォーカスが失われる） */}
        <span role="status" className={preparing ? styles.waiting : styles.spacer}>
          {preparing && (
            <>
              <span className={styles.line}>同じ患者を探しています。</span>
              <span className={styles.line}>終わるまで書き換えられません。</span>
            </>
          )}
        </span>
        {unknown !== null ? (
          <Button variant="primary" disabled={sending} onClick={() => void send(unknown)}>
            保存されたか確かめる
          </Button>
        ) : mode === 'contact' ? (
          <Button type="submit" variant="primary" busy={sending} busyText="保存しています…">
            保存する
          </Button>
        ) : (
          <>
            {!changedIdentity && <span className={styles.hint}>変えた項目がありません。</span>}
            {changedIdentity && reason.trim() === '' && <span className={styles.hint}>訂正の理由を入れてください。</span>}
            {/* 待つ間は disabled にせず、フォーカスを残す（UI-7-9 の(1)）。押しても toConfirm が何もしない */}
            <Button variant="primary" disabled={!changedIdentity || reason.trim() === '' || sending} aria-disabled={preparing || undefined} onClick={() => void toConfirm()}>
              訂正の内容を確かめる
            </Button>
          </>
        )}
      </div>
      {confirm !== null && (
        <CorrectionConfirm
          detail={confirm.before}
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
      <DialogPatient name={detail.name} nameKana={detail.nameKana} patientNumber={formatPatientNumber(detail.patientNumber)} birth={formatBirth(detail.birthDate, detail.age)} sex={sexLabels[detail.sex]} />
      <DialogBody label="訂正の内容">
        <ul className={styles.list}>
          {fields.map((f) => (
            <li key={f}>
              {fieldLabels[f]}：{fieldValue(detail, f)} → {fieldValue(body, f)}
            </li>
          ))}
        </ul>
        <p>訂正の理由：{body.reason}</p>
        <p>訂正すると、受付・会計の担当に、レセコンと検査会社などに渡した情報との食い違いを確かめる知らせが出ます。</p>
        {same !== null && <Notice kind="warning">{same}</Notice>}
      </DialogBody>
      <DialogActions
        cancel={
          <Button ref={cancelRef} onClick={props.onCancel}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" disabled={props.sending} onClick={props.onConfirm}>
            訂正する
          </Button>
        }
      />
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
      <DialogPatient name={detail.name} nameKana={detail.nameKana} patientNumber={formatPatientNumber(detail.patientNumber)} birth={formatBirth(detail.birthDate, detail.age)} sex={sexLabels[detail.sex]} />
      <DialogBody label="確かめた訂正の内容">
        <p>
          {formatDateTime(version.recordedAt)} の訂正（{staffName(version.recordedBy)}）
        </p>
        <ul className={styles.list}>
          {version.changedFields.map((f) => (
            <li key={f}>
              {fieldLabels[f] ?? f}：{before ? fieldValue(before, f) : '―'} → {fieldValue(version, f)}
            </li>
          ))}
        </ul>
      </DialogBody>
      {error !== null && <Notice kind="error">{error}</Notice>}
      <DialogActions
        cancel={
          <Button ref={cancelRef} onClick={props.onClose}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" disabled={sending} onClick={() => void submit()}>
            記録する
          </Button>
        }
      />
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

const historyColumns: Column<HistoryRow & { id: string }>[] = [
  { key: 'at', header: '日時', noWrap: true, cell: (r) => formatDateTime(r.at) },
  { key: 'op', header: '操作', cell: (r) => r.op },
  { key: 'staff', header: '職員', cell: (r) => r.staff },
  { key: 'field', header: '項目', noWrap: true, cell: (r) => r.field },
  { key: 'before', header: '前', cell: (r) => r.before },
  { key: 'after', header: '後', cell: (r) => r.after },
  { key: 'reason', header: '理由', cell: (r) => r.reason },
]

function History({ detail }: { detail: PatientDetail }) {
  const [all, setAll] = useState(false)
  const rows = historyRows(detail).map((r, i) => ({ ...r, id: String(i) }))
  const shown = all ? rows : rows.slice(0, 10)
  return (
    <Panel title="変更・訂正の履歴">
      <Table
        caption="変更・訂正の履歴（新しい順）"
        captionHidden
        columns={historyColumns}
        rows={shown}
        rowKey={(r) => r.id}
        rowLabel={(r) => `${formatDateTime(r.at)}  ${r.op}  ${r.field}`}
        emptyText="変更・訂正の履歴はありません。"
      />
      {!all && rows.length > 10 && (
        <div className={styles.actions}>
          <Button variant="quiet" onClick={() => setAll(true)}>
            すべて表示（{rows.length}件）
          </Button>
        </div>
      )}
    </Panel>
  )
}
