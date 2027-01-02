// 画面L2：レセコンの受付を照らし合わせる（docs/specs/billing-link-m3-ui.md 4節・5節）。
// 対象のレセコンの受付1件と、帯2の患者1人を同じ行に左右に並べて確かめ（並べる段）、確かめの欄を入れてから、作る（形A）か結び付ける（形B）。
// 確かめの段そのものを確かめの画面にし、ダイアログを重ねない（9節。UI-5-8）。欄の中の Enter では実行しない（UI-5-4）。
// 確かめの印・入力・requestId は、組（レセコンの受付の識別子と ZERO の患者ID）ごとに作り直す：呼ぶ側がこの部品を組を鍵にして描き直す（4.1）。
// 照らし合わせの結果はサーバーの値だけを出し、画面で比べ直さない。完了の知らせの患者は応答の値で出す（HZ-108）。
// 断られた直後の続けての押しは受けず、フォーカスを断りの理由へ移す（4.7。UI-5-6・UI-6-9。#1407）。
import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent, type MouseEvent, type ReactNode } from 'react'
import type { AppointmentRow } from '../appointments/api'
import { fetchPatientAppointments } from '../appointments/api'
import { kindLabels, timeRange } from '../appointments/format'
import type { PatientDetail } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatBirth, formatDate, formatPatientNumber, orNone, sexLabels } from '../patients/format'
import { Button, Mark, Notice, PatientNumber, SelectField, ZeroLook } from '../ui'
import { existingAcceptedAt, fetchOptions, type ReceptionOptions, type StatusLabels, type VisitKind } from '../reception/api'
import { ChosenUserId } from '../reception/ChosenUserId'
import { formatServiceDate, formatTime, visitKindLabels } from '../reception/format'
import { namesakeUserId, physicianLabel } from '../reception/physicianLabel'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { usePressGuard } from '../records/pressGuard'
import { focusLost, reveal } from './focus'
import { sexComparable } from './patientCheck'
import { linkCandidates, otherEncounters, preselectedAppointment, problemText, receiptDepartmentText, receiptPhysicianText } from './receiptFormat'
import styles from './ReceiptMatchScreen.module.css'
import { createFromReceiptVisit, linkReceiptVisit, type LinkAnswer, type ReceiptVisitRow, type ZeroEncounter } from './receiptVisitsApi'
import type { ApiResult, Problem } from '../patients/api'

type Props = {
  row: ReceiptVisitRow
  /** 一覧の日付（YYYY-MM-DD）。 */
  date: string
  /** 今日（YYYY-MM-DD）。 */
  today: string
  /** 帯2の患者（形C では null）。 */
  patient: PatientDetail | null
  /** ZERO の受付を作れる（appointment.manage。表示の補助で、最後はサーバーの 403）。 */
  canCreate: boolean
  /** ［レセコンの受付に戻る］。 */
  onBack: () => void
  /** 受付の会計連携（画面B）を開く。 */
  onOpenBilling: (encounterId: string) => void
  /** 形C：患者を探す画面へ。 */
  onSearchPatient: () => void
  /** 5.2：患者の画面（画面C）を開き、受付を作る。 */
  onOpenPatientScreen: () => void
}

type Phase = 'input' | 'sending' | 'unknown'
type Action = { kind: 'create' } | { kind: 'link'; encounterId: string }
type SameDay = { encounterId: string; acceptedAt: string | null; linked: boolean }

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function sameDayOf(p: Problem): SameDay | null {
  const e = p.body.existingEncounter
  if (!isRecord(e) || typeof e.encounterId !== 'string') return null
  return { encounterId: e.encounterId, acceptedAt: existingAcceptedAt(p.body), linked: p.body.existingEncounterLinked === true }
}


/** 受け付けられる本日の予約（予約済み・来院せず）。 */
function bookable(rows: readonly AppointmentRow[], today: string): AppointmentRow[] {
  return rows.filter((r) => r.serviceDate === today && (r.status === 'booked' || r.status === 'noshow') && !r.encounterMismatch)
}


function encounterLine(e: ZeroEncounter, statusLabels: StatusLabels): string {
  return `${formatTime(e.acceptedAt)} 受付　${e.departmentName}　担当 ${e.attendingPhysician.displayName ?? '（名前のない職員）'}　${visitKindLabels[e.visitKind]}　受付の状態：${statusLabels[e.status]}`
}

export function ReceiptMatchScreen({ row, date, today, patient, canCreate, onBack, onOpenBilling, onSearchPatient, onOpenPatientScreen }: Props) {
  const statusLabels = useStatusLabels()
  const failureText = useFailureText()
  const headingRef = useRef<HTMLHeadingElement>(null)
  const [requestId] = useState(() => crypto.randomUUID())
  const [confirmed, setConfirmed] = useState(false)
  const candidates = linkCandidates(row)
  const others = otherEncounters(row)
  const [chosen, setChosen] = useState<string | null>(candidates.length === 1 ? candidates[0]!.encounterId : null)
  const [options, setOptions] = useState<ReceptionOptions | 'loading' | 'failed'>('loading')
  const [physician, setPhysician] = useState<string>('')
  const [visitKind, setVisitKind] = useState<VisitKind | null>(null)
  const [appointments, setAppointments] = useState<AppointmentRow[] | 'loading' | 'failed'>('loading')
  /** 予約の選択：予約ID、'none'（予約なし）、null（まだ選んでいない）。 */
  const [appointment, setAppointment] = useState<string | null>(null)
  const [acknowledged, setAcknowledged] = useState(false)
  const [phase, setPhase] = useState<Phase>('input')
  const [lastAction, setLastAction] = useState<Action | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [identityStop, setIdentityStop] = useState(false)
  const [sameDay, setSameDay] = useState<SameDay | null>(null)
  const [done, setDone] = useState<{ text: string; notes: string[]; encounterId: string } | null>(null)
  const [missing, setMissing] = useState<string | null>(null)
  const doneRef = useRef<HTMLDivElement>(null)
  /** 成功以外の答えを出した回数（同じ答えが続いても、出すたびにフォーカスと守りをやり直す）。 */
  const [refusals, setRefusals] = useState(0)
  /** 断りの理由の知らせ（今出ているもの1つ）と、その下の操作の列。 */
  const reasonRef = useRef<HTMLDivElement>(null)
  const actionsRef = useRef<HTMLDivElement>(null)
  /** 送ったときに押したボタン。 */
  const pressed = useRef<Element | null>(null)
  const presses = usePressGuard()

  /** 担当医の候補（読めていなければ空）。レセコンの受付・予約の担当医も、候補に同じ氏名の人がいれば利用者ID で見分ける（#1451）。 */
  const physicians = options === 'loading' || options === 'failed' ? [] : options.physicians
  const receiptPhysicianLabel = receiptPhysicianText(row, physicians)

  const zp = row.zeroPatient
  const samePatient = zp !== null && patient !== null && patient.patientId === zp.patientId
  const form: 'A' | 'B' | 'past' | null = candidates.length > 0 ? 'B' : date === today ? 'A' : 'past'
  const needsCreateInputs = samePatient && row.identityMatch === 'match' && form === 'A' && canCreate

  useEffect(() => {
    headingRef.current?.focus()
  }, [])

  useEffect(() => {
    if (done !== null) doneRef.current?.focus()
  }, [done])

  /** 断りの理由へフォーカスを移し、理由の全文と操作の列が同時に見える所まで送る（入りきらなければ理由を優先する）。 */
  const showReason = () => {
    reasonRef.current?.focus({ preventScroll: true })
    reveal(actionsRef.current)
    reveal(reasonRef.current)
  }

  // 断りを描いた時に、続けての押しを数え始める（描く前に数え始めると、描き終わるまでの間に押した分だけ短くなる）。
  useLayoutEffect(() => {
    if (refusals === 0) return
    presses.arm()
    // 待つ間に職員が移した所（［レセコンの受付に戻る］など）からは奪わない（UI-7-9）
    if (focusLost() || document.activeElement === pressed.current) showReason()
  }, [refusals, presses])

  /** 段の中の操作：断られた直後の続けての押しなら何もせず、フォーカスを理由へ戻す（UI-5-6。見出しの［レセコンの受付に戻る］には当てない）。 */
  const guarded = (run: () => void) => (e: MouseEvent<HTMLButtonElement>) => {
    if (!presses.takes(e.detail)) {
      showReason()
      return
    }
    pressed.current = e.currentTarget
    run()
  }

  useEffect(() => {
    if (!needsCreateInputs) return
    let live = true
    fetchOptions()
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setOptions('failed')
          return
        }
        setOptions(r.value)
        // 担当医の初めの値は、レセコンの受付の医師コードを対応から引いた医師（4.2。選べる医師のときだけ）。
        const initial = row.receiptPhysician?.staffId ?? null
        if (initial !== null && r.value.physicians.some((p) => p.staffId === initial)) setPhysician(initial)
      })
      .catch(() => live && setOptions('failed'))
    fetchPatientAppointments(zp.patientId)
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setAppointments('failed')
          return
        }
        const rows = bookable(r.value.items, today)
        setAppointments(rows)
        const pre = preselectedAppointment(rows, row.receiptDepartment.departmentId)
        setAppointment(rows.length === 0 ? 'none' : pre)
      })
      .catch(() => live && setAppointments('failed'))
    return () => {
      live = false
    }
    // 組が変われば呼ぶ側が描き直すので、最初の1回だけ読む。
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  const blockEnter = (e: KeyboardEvent) => {
    if (e.key === 'Enter') e.preventDefault()
  }

  const finish = (answer: LinkAnswer, action: Action) => {
    const who = `患者ID ${formatPatientNumber(answer.patient.patientNumber)} ${answer.patient.name}`
    const receiptTime = row.visitTime ?? '時刻なし'
    const notes: string[] = []
    if (answer.physicianDiffers === true) {
      notes.push(`担当医が、レセコンの受付（${receiptPhysicianLabel}）と ZERO の受付で違います。どちらが正しいか確かめ、誤っている側を直してください。`)
    } else if (answer.physicianDiffers === null) {
      notes.push('担当医の照らし合わせは、この確かめではしていません。')
    }
    if (action.kind === 'create') {
      const chosenPhysician = physicians.find((p) => p.staffId === physician)
      const physicianText = chosenPhysician === undefined ? '' : physicianLabel(physicians, chosenPhysician)
      const kind = visitKind === null ? '' : `　${visitKindLabels[visitKind]}`
      const appt = Array.isArray(appointments) ? appointments.find((a) => a.appointmentId === answer.appointmentId) : undefined
      setDone({
        text: `ZERO の受付を作り、レセコンの受付（${receiptTime}）に結び付けました：${who}　${receiptDepartmentText(row)}　担当 ${physicianText}${kind}${appt === undefined ? '' : `　予約 ${appt.startTime} から`}`,
        notes,
        encounterId: answer.encounterId,
      })
    } else {
      const linked = row.zeroEncounters.find((e) => e.encounterId === answer.encounterId)
      const at = linked === undefined ? (sameDay?.acceptedAt ?? null) : linked.acceptedAt
      setDone({
        text: `ZERO の受付${at === null ? '' : `（${formatTime(at)}）`}を、レセコンの受付（${receiptTime}）に結び付けました：${who}`,
        notes,
        encounterId: answer.encounterId,
      })
    }
  }

  const send = async (action: Action) => {
    if (phase === 'sending' || !confirmed || zp === null) return
    setPhase('sending')
    setLastAction(action)
    setError(null)
    setMissing(null)
    try {
      let r: ApiResult<LinkAnswer>
      if (action.kind === 'link') {
        r = await linkReceiptVisit(action.encounterId, zp.patientId, row.serviceDate, row.externalVisitRef)
      } else {
        const chosenAppointment = appointment !== null && appointment !== 'none' && Array.isArray(appointments) ? appointments.find((a) => a.appointmentId === appointment) : undefined
        r = await createFromReceiptVisit({
          requestId,
          serviceDate: row.serviceDate,
          externalVisitRef: row.externalVisitRef,
          patientId: zp.patientId,
          attendingPhysician: physician,
          visitKind: visitKind!,
          identityConfirmed: true,
          ...(chosenAppointment === undefined ? {} : { appointmentId: chosenAppointment.appointmentId, ...(chosenAppointment.status === 'noshow' ? { revertNoShow: true } : {}) }),
          ...(zp.hasActiveIdentityLink ? { identityLinkAcknowledged: acknowledged } : {}),
        })
      }
      if (r.ok) {
        setPhase('input')
        finish(r.value, action)
        return
      }
      const p = r.problem
      if (p.status === 409 && p.type === 'receipt-patient-identity-mismatch') {
        setIdentityStop(true)
        setPhase('input')
        setRefusals((n) => n + 1)
        return
      }
      if (p.status === 409 && p.type === 'same-day-encounter-exists') {
        setSameDay(sameDayOf(p))
        setPhase('input')
        setRefusals((n) => n + 1)
        return
      }
      const text = problemText(p, action.kind)
      // 応答の分からない失敗（500 系・503 の commit-outcome-unknown）は、入力を変えられないまま同じ内容で送り直す（4.2）。
      const unknown = p.status >= 500 && p.type !== 'receipt-visit-list-unavailable'
      setPhase(unknown ? 'unknown' : 'input')
      setError(text)
      setRefusals((n) => n + 1)
    } catch (e) {
      const text = failureText(e, action.kind === 'create' ? 'ZERO の受付ができたかどうか確かめられませんでした' : '結び付けられたかどうか確かめられませんでした')
      setPhase('unknown')
      if (text !== '') setError(`${text}（同じ内容でもう一度送ります。二重には作りません）`)
      setRefusals((n) => n + 1)
    }
  }

  /** 画面の枠：見出しの行（何の画面か・どの受付か・戻る）は留め、中身だけをスクロールする。どの形でも同じ見出しを出す（#822 の画面の設計6節。V-01）。 */
  const frame = (children: ReactNode) => (
    <section aria-labelledby="receipt-match-title" className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id="receipt-match-title" ref={headingRef} tabIndex={-1}>
            レセコンの受付を照らし合わせる
          </h1>
          <span>
            {formatServiceDate(row.serviceDate)} {row.visitTime ?? ''} のレセコンの受付
          </span>
          <Button onClick={onBack}>レセコンの受付に戻る</Button>
        </div>
        <div className={styles.body}>
          <div className={styles.column}>{children}</div>
        </div>
      </ZeroLook>
    </section>
  )

  if (done !== null) {
    return frame(
      <>
        <div ref={doneRef} tabIndex={-1}>
          <Notice kind="done">{done.text}</Notice>
          {done.notes.map((n) => (
            <Notice key={n} kind="warning">
              {n}
            </Notice>
          ))}
        </div>
        <div className={styles.row}>
          <Button onClick={onBack}>
            レセコンの受付に戻る
          </Button>
          <Button variant="primary" onClick={() => onOpenBilling(done.encounterId)}>
            この受付の会計連携を開く
          </Button>
        </div>
      </>,
    )
  }

  // 形C：患者番号の対応がない（4.4）。帯2には患者を開いていない。
  if (zp === null) {
    return frame(
      <>
        <p>レセコンの患者番号 <span className={styles.number}>{row.externalPatientNumber}</span> は、ZERO の患者に対応づけられていません。</p>
        <p>
          レセコンの患者：{row.receiptIdentity.nameKana ?? '（カナなし）'} {row.receiptIdentity.birthDate === null ? '（生年月日なし）' : formatDate(row.receiptIdentity.birthDate)}
        </p>
        <ol>
          <li>［ZERO の患者を探す］で、上のカナ・生年月日の患者を探して開きます（いない患者なら、先に患者を登録します）。</li>
          <li>開いた患者の会計連携の画面で、レセコンの患者番号 {row.externalPatientNumber} を対応づけます（重い操作で、付け替えは管理者）。</li>
          <li>レセコンの受付に戻り、一覧を読み直して、この行から照らし合わせ直します。</li>
        </ol>
        <div className={styles.row}>
          <Button variant="primary" onClick={onSearchPatient}>
            ZERO の患者を探す
          </Button>
        </div>
      </>,
    )
  }

  // 帯2の患者が、行の ZERO の患者と違うときは並べる段を出さない（4.1 の最後。record-context-mismatch と同じ文）。
  if (!samePatient) {
    return frame(
      <>
        <Notice kind="error">開いている患者と、レセコンの患者番号から決まる患者が違います。レセコンの受付の一覧から開き直してください。</Notice>
      </>,
    )
  }

  const compareRow = (label: string, left: ReactNode, right: ReactNode) => (
    <tr>
      <th scope="row">{label}</th>
      <td>{left}</td>
      <td>{right}</td>
    </tr>
  )
  const notReturned = '―（レセコンの受付は返さない）'
  const mismatch = identityStop || row.identityMatch !== 'match'
  const busy = phase === 'sending'
  const locked = busy || phase === 'unknown'
  const chosenUserId = namesakeUserId(physicians, physician)
  const selectedPhysicianDiffers = physician !== '' && row.receiptPhysician?.staffId !== null && row.receiptPhysician?.staffId !== physician
  const unlinkedCode = row.receiptPhysician !== null && row.receiptPhysician.staffId === null ? row.receiptPhysician.code : null
  const createReady = confirmed && physician !== '' && visitKind !== null && appointment !== null && (!zp.hasActiveIdentityLink || acknowledged)
  const chosenAppt = Array.isArray(appointments) && appointment !== null && appointment !== 'none' ? appointments.find((a) => a.appointmentId === appointment) : undefined

  return frame(
    <>
      <table className={styles.compare}>
        <caption className="visually-hidden">レセコンの受付の患者と、開いている ZERO の患者を並べた表</caption>
        <thead>
          <tr>
            <th scope="col" />
            <th scope="col">レセコンの受付</th>
            <th scope="col">ZERO の患者（開いている患者）</th>
          </tr>
        </thead>
        <tbody>
          {compareRow(
            '患者番号／患者ID',
            <span className={styles.number}>{row.externalPatientNumber}</span>,
            <>
              <PatientNumber value={patient.patientNumber} />（レセコンの患者番号 {row.externalPatientNumber} に対応づけ済み）
            </>,
          )}
          {compareRow('氏名', '―（レセコンは氏名カナだけ）', patient.name)}
          {compareRow('氏名カナ', row.receiptIdentity.nameKana ?? '（なし）', patient.nameKana)}
          {compareRow('生年月日', row.receiptIdentity.birthDate === null ? '（なし）' : formatDate(row.receiptIdentity.birthDate), formatBirth(patient.birthDate, patient.age))}
          {compareRow('性別', row.receiptIdentity.sex === null ? '―（レセコンが返していない）' : sexLabels[row.receiptIdentity.sex], sexLabels[patient.sex])}
          {compareRow('住所', notReturned, patient.address === null || patient.address === '' ? '（登録なし）' : orNone(patient.address))}
          {compareRow(
            '照らし合わせ',
            // くい違いは注意の印にする（HZ-108）。結果はサーバーの値だけを出し、項目ごとの違いは画面で比べ直さない
            mismatch ? (
              <Mark kind="caution">{identityStop ? '合わない（直前にサーバーが比べ直した結果）' : row.identityMatch === 'mismatch' ? '合わない' : '比べられない'}</Mark>
            ) : (
              // 性別を比べたと書くのは、両方が男か女のときだけ（ZERO が「その他」「不明」・レセコンに性別がない受付では比べていない。billing-link-m3-ui.md 15.6）
              row.receiptIdentity.sex !== null && sexComparable(patient.sex) ? '合う（生年月日・読み・性別が同じ）' : '合う（生年月日と読みが同じ）'
            ),
            '',
          )}
          {compareRow('診療科', `${row.receiptDepartment.code} → ${receiptDepartmentText(row)}`, '')}
          {compareRow('担当医', row.receiptPhysician === null ? '（なし）' : `${row.receiptPhysician.code} → ${receiptPhysicianLabel}`, '')}
          {compareRow('受付時刻', row.visitTime ?? '（なし）', '')}
        </tbody>
      </table>

      {mismatch ? (
        // 形D（4.5）：確かめの欄も実行のボタンも出さない。職員の確かめでは越えられない。
        <div ref={reasonRef} tabIndex={-1} className={styles.reason}>
          <Notice kind="warning">
            <p>
              要対応：レセコンの受付の患者と、ZERO の患者の識別情報が{row.identityMatch === 'not_comparable' && !identityStop ? '比べられません（カナか生年月日が欠けているか、読みの形が違います）' : '合いません（生年月日・読み・性別のどれかが違います）'}。
            </p>
            <p>ZERO の受付を作ることも、結び付けることもできません。レセコンの患者番号 {row.externalPatientNumber} の対応づけが誤っているかもしれません。</p>
            <ol>
              <li>レセコンの画面で、{row.externalPatientNumber} の患者の氏名・生年月日・性別を確かめてください</li>
              <li>
                {row.identityMatch === 'not_comparable' && !identityStop
                  ? '欠けている側（レセコンの患者情報か、ZERO の患者の情報）に、カナと生年月日を入れてください'
                  : '対応づけが誤っていれば、管理者に付け替えを頼んでください。ZERO の患者の登録が誤っていれば、患者の情報を訂正してください'}
              </li>
              <li>直した後、［レセコンの受付に戻る］から一覧を読み直し、照らし合わせ直してください</li>
            </ol>
          </Notice>
        </div>
      ) : (
        <>
          <div className={styles.confirm}>
            <input
              id="receipt-match-confirm"
              type="checkbox"
              checked={confirmed}
              disabled={locked}
              onChange={(e) => setConfirmed(e.target.checked)}
              onKeyDown={blockEnter}
            />
            <label htmlFor="receipt-match-confirm">
              レセコンの受付の患者と、開いている患者（{patient.name} {formatPatientNumber(patient.patientNumber)}）が同じ人であることを、上の表で確かめました*
            </label>
          </div>
          {!confirmed && <p className={styles.hint}>確かめの欄を入れると、下のボタンを押せます</p>}

          {sameDay !== null ? (
            sameDay.linked ? (
              // 5.2：既にある受付に結び付けがある（同じ日・同じ診療科の本当の2回目の来院）。理由の欄はここに出さない。
              <section aria-label="同じ日・同じ診療科の受付">
                <div ref={reasonRef} tabIndex={-1} className={styles.reason}>
                  <Notice kind="warning">
                    <p>注意：この患者には、本日すでに同じ診療科の ZERO の受付{sameDay.acceptedAt === null ? '' : `（${formatTime(sameDay.acceptedAt)} 受付）`}があり、レセコンの別の受付に結び付いています。</p>
                    <p>このレセコンの受付が同じ日の2回目の来院なら、次の2つの操作で受け付けてください：</p>
                    <ol>
                      <li>患者の画面の［受付をもう1つ作る］で、理由を付けて2つ目の ZERO の受付を作る</li>
                      <li>この一覧に戻り、このレセコンの受付を、作った受付に結び付ける</li>
                    </ol>
                    <p>レセコンで同じ来院を二重に受け付けていたなら、レセコンの側の受付を取り消してください。</p>
                  </Notice>
                </div>
                <div ref={actionsRef} className={`${styles.row} ${styles.actions}`}>
                  <Button onClick={guarded(onBack)}>
                    やめる
                  </Button>
                  <span className={styles.spacer} />
                  <Button variant="primary" onClick={guarded(onOpenPatientScreen)}>
                    患者の画面で受付を作る
                  </Button>
                </div>
              </section>
            ) : (
              // 5.1：既にある受付に結び付けがない。新しく作らず、その受付に結び付ける（確かめ直させない）。
              <section aria-label="同じ日・同じ診療科の受付">
                <div ref={error === null ? reasonRef : undefined} tabIndex={-1} className={styles.reason}>
                  <Notice kind="warning">
                    <p>
                      注意：この患者には、本日すでに同じ診療科の ZERO の受付があります{sameDay.acceptedAt === null ? '' : `（${formatTime(sameDay.acceptedAt)} 受付、結び付けなし）`}。
                    </p>
                    <p>同じ来院なら、新しく作らずに、その受付をこのレセコンの受付に結び付けてください。結び付けは、後から外せません。</p>
                    <p>
                      違う来院（同じ日の2回目）なら、結び付けないでください。［やめる］を押し、患者の画面の［受付をもう1つ作る］で2つ目の ZERO の受付を作ってから、レセコンの受付の一覧でこの受付を開き直し、作った受付に結び付けてください。
                    </p>
                  </Notice>
                </div>
                {error !== null && (
                  <div ref={reasonRef} tabIndex={-1} className={styles.reason}>
                    <Notice kind="error">{error}</Notice>
                  </div>
                )}
                <div ref={actionsRef} className={`${styles.row} ${styles.actions}`}>
                  <Button onClick={guarded(onBack)} disabled={busy}>
                    やめる
                  </Button>
                  <span className={styles.spacer} />
                  <Button variant="primary" disabled={busy || !confirmed} onClick={guarded(() => void send({ kind: 'link', encounterId: sameDay.encounterId }))}>
                    {busy
                      ? '結び付けています…'
                      : phase === 'unknown'
                        ? '結び付けられたか確かめる'
                        : sameDay.acceptedAt === null
                          ? '既にある受付に結び付ける'
                          : `${formatTime(sameDay.acceptedAt)} の受付に結び付ける`}
                  </Button>
                </div>
              </section>
            )
          ) : form === 'B' ? (
            // 形B（4.3）：結び付けの候補がある。
            <fieldset className={styles.group}>
              <legend>この患者には、{date === today ? '本日' : formatServiceDate(date)}このレセコンの受付と同じ診療科の ZERO の受付があります。その受付に結び付けてください</legend>
              {candidates.map((c) => (
                <div className={styles.formRow} key={c.encounterId}>
                  <input
                    type="radio"
                    id={`candidate-${c.encounterId}`}
                    name="receipt-match-candidate"
                    checked={chosen === c.encounterId}
                    disabled={locked}
                    onChange={() => setChosen(c.encounterId)}
                    onKeyDown={blockEnter}
                  />
                  <label htmlFor={`candidate-${c.encounterId}`}>
                    {encounterLine(c, statusLabels)}（結び付けなし）
                    {row.receiptPhysician?.staffId !== null && row.receiptPhysician !== null && c.attendingPhysician.staffId !== row.receiptPhysician.staffId && (
                      <Mark kind="caution">{`担当医がレセコンの受付（${receiptPhysicianLabel}）と違います`}</Mark>
                    )}
                  </label>
                </div>
              ))}
              {others.length > 0 && (
                <p>
                  この患者のこの日のほかの受付：
                  {others.map((o) => `${formatTime(o.acceptedAt)} ${o.departmentName}（${o.linked ? '結び付け済み' : o.submitted ? 'ZERO から送信済み' : '別の診療科'}）`).join('、')}
                </p>
              )}
              {error !== null && (
                <div ref={reasonRef} tabIndex={-1} className={styles.reason}>
                  <Notice kind="error">{error}</Notice>
                </div>
              )}
              <div ref={actionsRef} className={`${styles.row} ${styles.actions}`}>
                <Button onClick={guarded(onBack)} disabled={busy}>
                  やめる
                </Button>
                <span className={styles.spacer} />
                <Button
                  variant="primary"
                  disabled={busy || !confirmed || chosen === null}
                  onClick={guarded(() => {
                    if (phase === 'unknown' && lastAction !== null) void send(lastAction)
                    else if (chosen !== null) void send({ kind: 'link', encounterId: chosen })
                  })}
                >
                  {busy ? '結び付けています…' : phase === 'unknown' ? '結び付けられたか確かめる' : 'この受付に結び付ける'}
                </Button>
              </div>
            </fieldset>
          ) : form === 'past' ? (
            // 5.3：過去の日で、ZERO の受付がない。
            <Notice kind="info">
              この日の ZERO の受付はありません。過去の日の ZERO の受付は作れないため、結び付けはできません。この来院の記録が ZERO にあるはずなら、受付一覧で日付と患者を確かめてください。
            </Notice>
          ) : !canCreate ? (
            <Notice kind="info">ZERO の受付を作る権限がありません。既にある ZERO の受付への結び付けだけができます。必要なら管理者に頼んでください。</Notice>
          ) : (
            // 形A（4.2）：ZERO の受付を作る。
            <fieldset className={styles.group}>
              <legend>ZERO の受付を作る（作ると同時に、このレセコンの受付に結び付けます）</legend>
              {appointments === 'loading' && <p role="status">本日の予約を読み込んでいます…</p>}
              {appointments === 'failed' && <Notice kind="error">本日の予約を読み込めませんでした。［レセコンの受付に戻る］から開き直してください。</Notice>}
              {Array.isArray(appointments) && appointments.length > 0 && (
                <div role="radiogroup" aria-label="どの予約で受け付けるか">
                  <p>この患者には本日の予約があります。どれで受け付けますか*</p>
                  {appointments.map((a) => (
                    <div className={styles.formRow} key={a.appointmentId}>
                      <input
                        type="radio"
                        id={`appt-${a.appointmentId}`}
                        name="receipt-match-appointment"
                        checked={appointment === a.appointmentId}
                        disabled={locked}
                        onChange={() => setAppointment(a.appointmentId)}
                        onKeyDown={blockEnter}
                      />
                      <label htmlFor={`appt-${a.appointmentId}`}>
                        {timeRange(a)} {a.department.name} {a.attendingPhysician === null ? '' : `担当 ${a.attendingPhysician.displayName ?? ''}`} {kindLabels[a.kind]} の予約で受け付ける
                        {a.status === 'noshow' && '（来院せず）'}
                        {a.department.id === row.receiptDepartment.departmentId && '（レセコンの受付と同じ診療科）'}
                      </label>
                    </div>
                  ))}
                  <div className={styles.formRow}>
                    <input
                      type="radio"
                      id="appt-none"
                      name="receipt-match-appointment"
                      checked={appointment === 'none'}
                      disabled={locked}
                      onChange={() => setAppointment('none')}
                      onKeyDown={blockEnter}
                    />
                    <label htmlFor="appt-none">予約なしで受け付ける</label>
                  </div>
                </div>
              )}
              <p>診療科　{receiptDepartmentText(row)}（レセコンの受付の診療科から決まります。ここでは変えられません）</p>
              <div className={styles.physician}>
                <SelectField
                  label="担当医*"
                  className={styles.physicianSelect}
                  hint={
                    unlinkedCode !== null || chosenUserId !== null ? (
                      <>
                        {unlinkedCode !== null && `レセコンの担当医（${unlinkedCode}）は ZERO の医師に対応づけられていません`}
                        {chosenUserId !== null && <ChosenUserId userId={chosenUserId} />}
                      </>
                    ) : undefined
                  }
                  value={physician}
                  disabled={locked || options === 'loading'}
                  onChange={(e) => setPhysician(e.target.value)}
                  onKeyDown={blockEnter}
                >
                  <option value="">選んでください</option>
                  {physicians.map((p) => (
                    <option key={p.staffId} value={p.staffId}>
                      {physicianLabel(physicians, p)}
                      {p.staffId === row.receiptPhysician?.staffId ? '（レセコンの受付の値）' : ''}
                    </option>
                  ))}
                </SelectField>
                {selectedPhysicianDiffers && row.receiptPhysician !== null && row.receiptPhysician.staffId !== null && (
                  <Mark kind="caution">{`レセコンの受付の担当医（${receiptPhysicianLabel}）と違います`}</Mark>
                )}
                {chosenAppt?.attendingPhysician != null && physician !== '' && chosenAppt.attendingPhysician.staffId !== physician && (
                  <Mark kind="caution">{`予約の担当医（${physicianLabel(physicians, chosenAppt.attendingPhysician)}）と違います`}</Mark>
                )}
              </div>
              {options === 'failed' && <Notice kind="error">担当医の一覧を読み込めませんでした。［レセコンの受付に戻る］から開き直してください。</Notice>}
              <div role="radiogroup" aria-label="来院の種類" className={styles.formRow}>
                <span>来院の種類*</span>
                {(['first', 'return'] as const).map((k) => (
                  <label key={k}>
                    <input type="radio" name="receipt-match-visit-kind" checked={visitKind === k} disabled={locked} onChange={() => setVisitKind(k)} onKeyDown={blockEnter} />
                    {visitKindLabels[k]}
                  </label>
                ))}
              </div>
              {zp.hasActiveIdentityLink && (
                <div className={styles.formRow}>
                  <input id="receipt-match-ack" type="checkbox" checked={acknowledged} disabled={locked} onChange={(e) => setAcknowledged(e.target.checked)} onKeyDown={blockEnter} />
                  <label htmlFor="receipt-match-ack">
                    この患者には同一人物の疑いの印があります。この患者（患者ID {formatPatientNumber(patient.patientNumber)}）で受け付けます*
                  </label>
                </div>
              )}
              {missing !== null && <span className={styles.fieldError}>{missing}</span>}
              {error !== null && (
                <div ref={reasonRef} tabIndex={-1} className={styles.reason}>
                  <Notice kind={phase === 'unknown' ? 'warning' : 'error'}>{error}</Notice>
                </div>
              )}
              <div ref={actionsRef} className={`${styles.row} ${styles.actions}`}>
                <Button onClick={guarded(onBack)} disabled={busy}>
                  やめる
                </Button>
                <span className={styles.spacer} />
                <Button
                  variant="primary"
                  disabled={busy || !confirmed}
                  onClick={guarded(() => {
                    if (phase === 'unknown') {
                      void send({ kind: 'create' })
                      return
                    }
                    if (!createReady) {
                      setMissing(physician === '' ? '担当医を選んでください' : visitKind === null ? '来院の種類を選んでください' : appointment === null ? 'どの予約で受け付けるかを選んでください' : '同一人物の疑いの印の確かめを選んでください')
                      return
                    }
                    void send({ kind: 'create' })
                  })}
                >
                  {busy ? '作っています…' : phase === 'unknown' ? '作られたか確かめる' : chosenAppt?.status === 'noshow' ? '来院せずを戻して ZERO の受付を作る' : 'ZERO の受付を作る'}
                </Button>
              </div>
            </fieldset>
          )}
        </>
      )}
    </>,
  )
}
