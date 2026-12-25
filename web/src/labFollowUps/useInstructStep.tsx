// 対応を指示する段（docs/specs/lab-result-followups.md 13.7 の1・2。見本 design/mocks/lf-confirm.html）。確認済みにする窓の続きの段と、後から指示する窓（InstructDialog.tsx）で同じものを使う。
// - 種類はサーバーの並びのまま出し、既定を置かない。値や印で並びを変えない（6.2 の注）。
// - 「この受付で、いま説明した」は、診察画面の今日の受付から開いたとき、受診時に説明を選んだ場合だけ。種類を変えたらチェックを外す。
// - 送る患者は開いている患者（FS-3）、報告・結び付けの番号・確認・値の ID は、窓に出した報告のもの。
import { useCallback, useEffect, useRef, useState, type ReactNode, type RefObject } from 'react'
import type { LabReportDetail } from '../labResults/api'
import type { PatientDetail } from '../patients/api'
import { Button, DialogActions, formatTime, Notice, SelectField, TextArea } from '../ui'
import { getFollowUpKinds, instructFollowUp, type FollowUpKind, type InstructInput } from './api'
import { refusalText } from './refusal'
import { heldHint, unknownText, useSender } from './sending'
import styles from './steps.module.css'
import { explainableVisit, visitOf, type ExamVisit } from './visit'

/**
 * 段の終わり方。instructed：指示した（explained は、同時に説明したと記録した）。left：指示せずに閉じた（unknown は、記録できたか分からないまま）。
 * reread：断られたので、読み直して確かめ直す。existing：同じ種類の、すでにある指示を開く。
 */
export type InstructOutcome =
  | { kind: 'instructed'; explained: boolean }
  | { kind: 'left'; unknown: boolean }
  | { kind: 'reread'; text: string }
  | { kind: 'existing'; code: string }

type Args = {
  patient: PatientDetail
  detail: LabReportDetail
  /** どの確認に対する指示か（いま済んだ確認。後からなら、報告の最後の確認）。null なら指示できない。 */
  reviewId: string | null
  /** 診察画面の受付（検査結果の画面から開いたときは null）。 */
  visit: ExamVisit | null
  /** 段を出しているか（種類を読む）。 */
  active: boolean
  leaveText: string
  leaveRef?: RefObject<HTMLButtonElement | null>
  onFinish: (o: InstructOutcome) => void
}

type Step = { body: ReactNode; notice: ReactNode; actions: ReactNode; busy: boolean; leave: () => void }

export function useInstructStep({ patient, detail, reviewId, visit, active, leaveText, leaveRef, onFinish }: Args): Step {
  const [kinds, setKinds] = useState<readonly FollowUpKind[] | 'failed' | null>(null)
  const [kindId, setKindId] = useState('')
  const [memo, setMemo] = useState('')
  const [explained, setExplained] = useState(false)
  const [problem, setProblem] = useState<{ text: string; type: string } | null>(null)
  const { busy, unknown, send } = useSender<InstructInput, null>((requestId, input) => instructFollowUp(detail.reportId, patient.patientId, requestId, input))

  const round = useRef(0)
  const readKinds = useCallback(async () => {
    const mine = ++round.current
    const r = await getFollowUpKinds().catch(() => null)
    if (mine === round.current) setKinds(r !== null && r.ok ? r.value : 'failed')
  }, [])
  useEffect(() => {
    if (!active) return
    const gen = round
    void (async () => {
      await readKinds()
    })()
    return () => {
      gen.current++
    }
  }, [active, readKinds])

  const list = Array.isArray(kinds) ? (kinds as readonly FollowUpKind[]) : []
  const kind = list.find((k) => k.kindId === kindId) ?? null
  const now = explainableVisit(visit, patient.patientId)
  const canExplain = kind !== null && kind.handling === 'explain_at_visit' && now !== null && detail.patientId === patient.patientId
  const completes = canExplain && explained
  const button = completes ? '説明したと記録する' : '指示する'
  const linkNo = detail.liveLink?.linkNo ?? null
  const cannot = reviewId === null || linkNo === null
  const locked = busy || unknown

  const submit = async () => {
    if (kind === null || reviewId === null || linkNo === null) return
    setProblem(null)
    const r = await send({
      linkNo,
      reviewId,
      resultIds: detail.items.map((v) => v.resultId),
      kindId: kind.kindId,
      memo: memo.trim() === '' ? null : memo,
      encounterId: completes ? now.encounterId : (visitOf(visit, patient.patientId)?.encounterId ?? null),
      completeAtVisit: completes,
      // 「いま説明した」の日時はサーバーの時刻に任せる（6.2 の本文：null なら DB の now()）。端末の時刻を送ると、時計が少し進んだ端末で「今より後」と
      // 断られ、この段に日時の欄がないので直せない（PR #1090 のコード M1）
      occurredAt: null,
    })
    if (r === null) return
    if (r.kind === 'ok') {
      onFinish({ kind: 'instructed', explained: completes })
      return
    }
    if (r.kind === 'unknown') {
      setProblem({ type: 'unknown', text: unknownText(button) })
      return
    }
    setProblem({ type: r.type, text: refusalText(r.type, r.status, 'instruct') })
    if (r.type === 'followup-kind-invalid') {
      // 選んだ種類が外れた：種類を読み直し、選び直させる
      setKindId('')
      setExplained(false)
      void readKinds()
    }
  }
  const leave = () => onFinish(unknown ? { kind: 'left', unknown: true } : { kind: 'left', unknown: false })

  const rereads = problem !== null && ['lab-report-changed-since-view', 'lab-report-not-reviewed', 'lab-report-not-linked', 'lab-report-link-conflict', 'request-id-reused'].includes(problem.type)
  const body = (
    <div className={styles.form}>
      {kinds === null && <p role="status">対応の種類を読み込んでいます…</p>}
      {kinds === 'failed' && (
        <Notice kind="error">
          <span className={styles.problem}>
            対応の種類を読み込めませんでした。
            <Button onClick={() => void readKinds()}>種類を読み直す</Button>
          </span>
        </Notice>
      )}
      {Array.isArray(kinds) && list.length === 0 && <Notice kind="warning">対応の種類が登録されていないため、対応を指示できません。管理者に登録を頼んでください。</Notice>}
      {cannot && <Notice kind="warning">この報告の確認の記録を読み込めていないため、対応を指示できません。閉じて、報告を読み直してください。</Notice>}
      <SelectField
        label="対応の種類"
        value={kindId}
        disabled={locked || list.length === 0}
        onChange={(e) => {
          setKindId(e.target.value)
          setExplained(false)
          // 「いま説明した」が断られた文は、その種類の指示についてのもの。種類を変えたら出さない（チェックを外しただけなら、次にすることとして残す）
          if (problem?.type === 'lab-followup-specimen-doubt') setProblem(null)
        }}
      >
        <option value="">選んでください</option>
        {list.map((k) => (
          <option key={k.kindId} value={k.kindId}>
            {k.name}
          </option>
        ))}
      </SelectField>
      {canExplain && (
        <>
          <label className={styles.check}>
            <input type="checkbox" checked={explained} disabled={locked} onChange={(e) => setExplained(e.target.checked)} />
            この受付（本日 {formatTime(now.acceptedAt)}）で、いま説明した
          </label>
          {explained && (
            <p className={styles.text}>
              「{kind.name}」を指示し、本日 {formatTime(now.acceptedAt)} の受付（{now.departmentName}）で説明したと記録して、対応済みにします。診察の記録（SOAP）への書き込みは、別に行います。
            </p>
          )}
        </>
      )}
      <TextArea
        label="対応する職員へのメモ"
        value={memo}
        onChange={(e) => setMemo(e.target.value)}
        readOnly={locked}
        hint={unknown ? heldHint : `任意。500字まで（いま ${memo.length}字）`}
        maxLength={500}
        rows={3}
      />
    </div>
  )
  const notice =
    problem === null ? null : (
      <Notice kind="error">
        <span className={styles.problem}>
          {problem.text}
          {rereads && <Button onClick={() => onFinish({ kind: 'reread', text: problem.text })}>読み直す</Button>}
          {problem.type === 'lab-followup-already-open' && kind !== null && <Button onClick={() => onFinish({ kind: 'existing', code: kind.code })}>その指示を開く</Button>}
        </span>
      </Notice>
    )
  const actions = (
    <DialogActions
      cancel={
        <Button ref={leaveRef} onClick={leave} disabled={busy}>
          {leaveText}
        </Button>
      }
      action={
        <Button
          variant={completes ? 'heavy' : 'primary'}
          busy={busy}
          busyText={completes ? '記録しています…' : '指示しています…'}
          disabled={kind === null || cannot || rereads}
          disabledReason={cannot || rereads || list.length === 0 ? undefined : '対応の種類を選んでください。'}
          onClick={() => void submit()}
        >
          {button}
        </Button>
      }
    />
  )
  return { body, notice, actions, busy, leave }
}
