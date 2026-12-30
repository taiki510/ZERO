// 窓 LC1：検査結果を患者に結び付ける確かめ（docs/specs/lab-results-import.md 13.2 の4・9、13.7。見本 design/mocks/li-link-confirm.html）。
// - 出すのも送るのも、窓を開いた時点の写し（snapshot）だけ。開いている間に後から届いた応答で差し替えない。
// - requestId は窓を開くたびに新しく作り、同じ窓の送り直しだけが同じ requestId・同じ本文を使う。
// - 送信中と、結果が分からない間は、中身を変えられない（この窓には直す欄がない。直すときは［やめる］で閉じる）。
import { useContext, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type StaffRef } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { Button, Dialog, DialogActions, DialogBody, DialogContext, DialogPatient, formatDate, Notice, PatientNumber } from '../ui'
import { postLink, type LinkBody, type LinkPreview, type PreviewOrder, type ReportDetail } from './api'
import styles from './labMatching.module.css'
import { differingRows, notCompared } from './linkCompare'
import { IdentityChanged, SameSpecimenUnlinked, UnlinkedBefore } from './parts'
import { useAlive } from './reader'
import { identityChanged, staffText } from './text'

/** 窓を開いた時点の写し。送る値はすべてここから作る。 */
export type LinkSnapshot = {
  readonly detail: ReportDetail
  readonly preview: LinkPreview
  /** 選んだ指示。null は「指示を選ばずに結び付ける」。 */
  readonly order: PreviewOrder | null
  /** 確認する医師（指示があれば指示した医師、なければ選んだ医師）。 */
  readonly reviewer: StaffRef | null
  readonly reason: string | null
  readonly expectedLinkNo: number
}

export type LinkOutcome =
  | { readonly kind: 'cancelled' | 'done' | 'left-unknown' | 'request-id-reused' | 'taken' | 'demographics-changed' | 'unlinks-changed' | 'order-not-current' | 'context-mismatch' | 'not-found' | 'refused' }
  | { readonly kind: 'done-after-resend'; readonly linkNo: number }
  | { readonly kind: 'resend-refused'; readonly why: 'forbidden' | 'not-found' }
  | { readonly kind: 'field'; readonly field: 'reason' | 'reviewer' | 'order'; readonly text: string }

/** 断られた応答を、画面の扱いにする（13.7 の表）。 */
function refusal(type: string, errors: Record<string, string>): LinkOutcome {
  switch (type) {
    case 'patient-demographics-changed':
      return { kind: 'demographics-changed' }
    case 'same-specimen-unlinks-changed':
      return { kind: 'unlinks-changed' }
    case 'lab-order-not-current':
      return { kind: 'order-not-current' }
    case 'lab-report-already-linked':
    case 'lab-report-link-conflict':
      return { kind: 'taken' }
    case 'lab-result-context-mismatch':
      return { kind: 'context-mismatch' }
    case 'request-id-reused':
      return { kind: 'request-id-reused' }
    case 'link-reason-required':
      return { kind: 'field', field: 'reason', text: '理由を入れてください。' }
    case 'reviewer-required':
      return { kind: 'field', field: 'reviewer', text: '確認する医師を選んでください。' }
    case 'reviewer-not-physician':
      return { kind: 'field', field: 'reviewer', text: 'この職員は、今は確認する医師に選べません（医師でないか、今はログインできません）。別の医師を選んでください。選べる医師がいなければ、管理者に伝えてください。' }
    case 'reviewer-not-allowed':
      return { kind: 'field', field: 'order', text: '指示を選んだときは、確認する医師は指示した医師になります。' }
    default:
      return errors.reason !== undefined ? { kind: 'field', field: 'reason', text: `${errors.reason}。改行・タブのほかの見えない文字は使えません。` } : { kind: 'refused' }
  }
}

type State = 'idle' | 'sending' | 'unknown' | 'forbidden'

export function LinkDialog({ snapshot: s, onDone, onLate }: { snapshot: LinkSnapshot; onDone: (o: LinkOutcome) => void; onLate: () => void }) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const cancelRef = useRef<HTMLButtonElement>(null)
  const [state, setState] = useState<State>('idle')
  const sending = useRef(false)
  // 窓を開いたときに1回だけ作る（送り直しでも同じ本文）。
  const [body] = useState<LinkBody>(() => ({
    requestId: crypto.randomUUID(),
    patientId: s.preview.patientId,
    expectedDemographicsVersionId: s.preview.demographicsVersionId,
    labOrderId: s.order?.labOrderId ?? null,
    // 指示があるときは送らない（確認する医師は指示した医師。送ると断られる）。
    reviewerStaffId: s.order !== null ? null : (s.reviewer?.staffId ?? null),
    expectedLinkNo: s.expectedLinkNo,
    reason: s.reason,
    // この窓に出している取消だけを「知らせた」として送る。
    sameSpecimenUnlinkIds: s.preview.sameSpecimenUnlinks.map((u) => u.linkId),
  }))

  const send = async () => {
    if (sending.current) return
    sending.current = true
    const resend = state === 'unknown'
    setState('sending')
    let outcome: LinkOutcome | 'unknown' | 'forbidden' | 'signed-out'
    try {
      const r = await postLink(s.detail.reportId, body)
      if (r.ok) outcome = resend ? { kind: 'done-after-resend', linkNo: r.value.linkNo } : { kind: 'done' }
      else if (r.problem.status >= 500) outcome = 'unknown'
      else if (r.problem.status === 404) outcome = resend ? { kind: 'resend-refused', why: 'not-found' } : { kind: 'not-found' }
      else outcome = refusal(r.problem.type, r.problem.errors)
    } catch (e) {
      if (e instanceof UnauthorizedError) outcome = 'signed-out'
      else if (e instanceof ForbiddenError) outcome = resend ? { kind: 'resend-refused', why: 'forbidden' } : 'forbidden'
      else outcome = 'unknown'
      if (e instanceof ForbiddenError) env.onForbidden()
    }
    if (outcome === 'signed-out') {
      env.onUnauthorized()
      return
    }
    // 画面が変わった後（ロック・画面の移り変わり）に届いた応答は、今の画面に当てない。件数だけを読み直す（13.2 の2）。
    if (!alive.current) {
      onLate()
      return
    }
    if (outcome === 'unknown' || outcome === 'forbidden') {
      sending.current = false
      setState(outcome)
      return
    }
    onDone(outcome)
  }

  const cancel = () => onDone({ kind: state === 'unknown' ? 'left-unknown' : 'cancelled' })
  const busy = state === 'sending'
  const p = s.preview.patient
  const reviewer = staffText(s.reviewer)
  const rows = differingRows(s.preview, s.order ?? 'none')
  const uncompared = notCompared(s.preview)
  return (
    <Dialog
      title="検査結果を患者に結び付ける"
      onCancel={busy ? undefined : cancel}
      initialFocus={cancelRef}
    >
      <DialogPatient
        name={p.name}
        nameKana={p.nameKana}
        patientNumber={<PatientNumber value={p.patientNumber} />}
        birth={formatBirth(p.birthDate, p.age)}
        sex={sexLabels[p.sex]}
        marks={<RowIdentityMarks row={p} />}
      />
      <DialogContext>
        <span>この患者の検査結果にします。確認する医師（{reviewer}）の「未確認の結果」に出ます。誤ったときは、理由を付けて取り消せます。</span>
      </DialogContext>
      <DialogBody label="結び付ける内容">
        <div className={styles.gap}>
          <UnlinkedBefore links={s.detail.links} patientId={s.preview.patientId} />
          <SameSpecimenUnlinked undone={s.preview.sameSpecimenUnlinks} />
          {identityChanged(s.detail.blockedReasons) && <IdentityChanged />}
          <dl className={styles.kv}>
            <dt>検査</dt>
            <dd>
              採取 {formatDate(s.detail.collectedOn)}　届いた日 {formatDate(s.detail.reportedOn)}　{s.detail.sourceName}　受付番号 {s.detail.accessionNo}
              <span className={styles.block}>届いた項目：{s.detail.itemNames.join('、')}</span>
            </dd>
            <dt>検査の指示</dt>
            <dd>
              {s.order !== null ? (
                <>
                  {formatDate(s.order.serviceDate)} の指示（{staffText(s.order.author)}）　{s.order.testNames.join('、')}
                  <span className={styles.block}>この指示は「結果あり」になり、受付一覧の「本日の検査あり」に出なくなります。</span>
                </>
              ) : (
                <>指示を選ばずに結び付ける　確認する医師：{reviewer}</>
              )}
            </dd>
          </dl>
          {rows.length > 0 || (s.order?.collectedBeforeOrder ?? false) ? (
            <table className={styles.table} aria-label="違う欄">
              <thead>
                <tr>
                  <th scope="col">違う欄</th>
                  <th scope="col">結果の側（ファイル）</th>
                  <th scope="col">選んだ患者・指示（ZERO）</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.label} className={styles.differs}>
                    <th scope="row">{r.label}</th>
                    <td className={styles.breakAll}>{r.file}</td>
                    <td className={styles.breakAll}>{r.zero}</td>
                  </tr>
                ))}
                {s.order !== null && s.order.collectedBeforeOrder && (
                  <tr className={styles.differs}>
                    <th scope="row">採取日</th>
                    <td>{formatDate(s.detail.collectedOn)}</td>
                    <td>{formatDate(s.order.serviceDate)} の指示（採取日がこの指示より前）</td>
                  </tr>
                )}
              </tbody>
            </table>
          ) : (
            <p>比べた欄に違いはありません。</p>
          )}
          {uncompared.length > 0 && <p>比べていない欄：{uncompared.join('、')}（ファイルに書かれていない）</p>}
          {s.reason !== null && (
            <dl className={styles.kv}>
              <dt>理由</dt>
              <dd>{s.reason}</dd>
            </dl>
          )}
        </div>
      </DialogBody>
      {state === 'unknown' && <Notice kind="error">結び付けられたか、確かめられませんでした。もう一度［結び付ける］を押してください。同じ操作として送るので、二重には記録されません。</Notice>}
      {state === 'forbidden' && <Notice kind="error">この操作の権限がありません。必要なら管理者に頼んでください。</Notice>}
      <DialogActions
        cancel={
          <Button ref={cancelRef} disabled={busy} onClick={cancel}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" busy={busy} busyText="結び付けています…" onClick={() => void send()}>
            結び付ける
          </Button>
        }
      />
    </Dialog>
  )
}
