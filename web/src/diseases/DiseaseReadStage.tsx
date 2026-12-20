// 段D6：看護師・管理栄養士の病名の読み（docs/specs/diseases-ui.md 14.6・14.7。REQ-407 の6〜8）。見本 design/mocks/dc-read.html・dc-read-states.html。
// 読むだけの段で、付ける・変える・取消す・訂正する・履歴・マスタ検索の操作は、押せない形でも置かない（REQ-407 の6）。
// 読みは開いた受付の encounterId だけで呼び（GET /api/encounters/{id}/diseases/current）、患者IDを画面から渡さない。
// 応答の先頭の encounterId・patientId を開いた受付・患者と照らし、合わなければ出さずに「読み込めませんでした」にする（DU-11）。
import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { Button, Mark, Notice, PatientNumber, Table, ZeroLook, formatTime, type Column } from '../ui'
import { fetchCurrentDiseases, type CurrentDisease } from './api'
import { rereadFailedText, staleText, useRereadWhenVisible, useStale, withReadTimeout } from './fresh'
import { formatDay, outcomeLabels, uncodedMark } from './format'
import styles from './DiseaseReadStage.module.css'

type Props = {
  encounterId: string
  /** 開いている患者（見出しに書く。要求には入れない）。 */
  patient: Pick<PatientDetail, 'patientId' | 'patientNumber' | 'name'>
  /** 患者を開いたときの理由（前の日の受付など、サーバーが理由を求めるとき。予診の画面と同じ値を渡す。PR #934 のセキュリティ R1・臨床安全 R3）。 */
  accessReason: string | null
}

type View = { phase: 'loading' } | { phase: 'failed' } | { phase: 'ok'; rows: readonly CurrentDisease[] }

/** 受付・患者が替わったら作り直す（前の患者の病名・読み込み中の応答を残さない。DU-11）。 */
export function DiseaseReadStage(props: Props) {
  return <Stage key={`${props.encounterId}:${props.patient.patientId}`} {...props} />
}

function Stage({ encounterId, patient, accessReason }: Props) {
  const env = useContext(PatientsEnvContext)
  const [view, setView] = useState<View>({ phase: 'loading' })
  const [lastReadAt, setLastReadAt] = useState<number | null>(null)
  const [failedAt, setFailedAt] = useState<number | null>(null)
  const [showClosed, setShowClosed] = useState(false)
  const stale = useStale(lastReadAt)
  const seq = useRef(0)
  const alive = useRef(true)
  const viewRef = useRef(view)
  useEffect(() => {
    viewRef.current = view
  }, [view])
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

  const load = useCallback(async () => {
    const mine = ++seq.current
    const had = viewRef.current.phase === 'ok'
    const fail = () => {
      // 前に読めた表があれば消さずに古い表示にする（14.7）。なければ「読み込めませんでした」（病名がないのと見分ける。UI-6-10）
      if (had) setFailedAt(Date.now())
      else setView({ phase: 'failed' })
    }
    try {
      const r = await withReadTimeout(fetchCurrentDiseases(encounterId, accessReason))
      if (!alive.current || mine !== seq.current) return
      if (!r.ok) {
        fail()
        return
      }
      if (r.value.encounterId !== encounterId || r.value.patientId !== patient.patientId) {
        setView({ phase: 'failed' })
        return
      }
      setView({ phase: 'ok', rows: r.value.current })
      setLastReadAt(Date.now())
      setFailedAt(null)
    } catch (error) {
      if (!alive.current || mine !== seq.current) return
      if (error instanceof UnauthorizedError) env.onUnauthorized()
      else if (error instanceof ForbiddenError) env.onForbidden()
      fail()
    }
  }, [encounterId, patient.patientId, accessReason, env])

  useEffect(() => {
    void (async () => {
      await load()
    })()
  }, [load])

  const reread = useCallback(() => void load(), [load])
  useRereadWhenVisible(lastReadAt, reread)

  const old = view.phase === 'ok' && (stale || failedAt !== null)
  const readAt = lastReadAt === null ? '' : formatTime(lastReadAt)
  const rows = view.phase === 'ok' ? view.rows : []
  const open = rows.filter((r) => r.outcome === 'none')
  const closed = rows.filter((r) => r.outcome !== 'none')

  const columns = (withOutcome: boolean): Column<CurrentDisease>[] => [
    {
      key: 'marks',
      header: '印',
      cell: (r) => (
        <span className={styles.marks}>
          {r.primary && <Mark kind="neutral">主病</Mark>}
          {r.suspected && <Mark kind="neutral">疑い</Mark>}
          {!r.coded && <Mark kind="neutral">{uncodedMark}</Mark>}
        </span>
      ),
    },
    { key: 'name', header: '病名', cell: (r) => <span className={r.coded ? undefined : styles.uncoded}>{r.displayName}</span> },
    { key: 'started', header: '開始日', cell: (r) => formatDay(r.startedOn), noWrap: true },
    ...(withOutcome
      ? [{ key: 'outcome', header: '転帰', cell: (r: CurrentDisease) => (r.outcome === 'none' ? '' : `${outcomeLabels[r.outcome]} ${formatDay(r.outcomeOn)}`), noWrap: true }]
      : []),
  ]

  const titleId = `disease-read-${encounterId}`
  return (
    <ZeroLook>
      <section aria-labelledby={titleId} className={old ? `${styles.stage} ${styles.stale}` : styles.stage}>
        <div className={styles.head}>
          <h3 id={titleId} className={styles.title}>
            病名（今の病名）　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
          </h3>
          {view.phase === 'ok' && lastReadAt !== null && (
            <span className={styles.fresh}>
              <span>{readAt} 時点</span>
              {old && <Mark kind="caution">古い表示</Mark>}
              <Button variant={old ? 'primary' : 'normal'} onClick={reread}>
                読み直す
              </Button>
            </span>
          )}
        </div>
        {view.phase === 'ok' && failedAt !== null && <Notice kind="error">{rereadFailedText(formatTime(failedAt), readAt)}</Notice>}
        {view.phase === 'ok' && failedAt === null && stale && <Notice kind="warning">{staleText(readAt)}</Notice>}
        {view.phase === 'loading' && <p role="status">病名を読み込んでいます…</p>}
        {view.phase === 'failed' && (
          <Notice kind="error">
            病名を読み込めませんでした。病名がないのではありません。通信を確かめて、［読み直す］を押してください。{' '}
            <Button onClick={reread}>読み直す</Button>
          </Notice>
        )}
        {view.phase === 'ok' && rows.length === 0 && <p>この患者の病名は、まだ付いていません。医師が確定した病名だけを出します。</p>}
        {view.phase === 'ok' && rows.length > 0 && (
          <>
            <p className={styles.caption}>
              <strong>継続中（{open.length}件）</strong>
              <span>医師が確定した今の病名です。</span>
            </p>
            {open.length > 0 && (
              <Table
                caption={`継続中（${open.length}件）`}
                captionHidden
                columns={columns(false)}
                rows={open}
                rowKey={(r) => r.diseaseId}
                rowLabel={(r) => r.displayName}
                emptyText="継続中の病名はありません。"
              />
            )}
            <p className={styles.caption}>
              <span>転帰済み（{closed.length}件）</span>
              {closed.length > 0 && (
                <Button variant="quiet" aria-expanded={showClosed} onClick={() => setShowClosed((s) => !s)}>
                  {showClosed ? '隠す' : '表示する'}
                </Button>
              )}
            </p>
            {showClosed && closed.length > 0 && (
              <Table
                caption={`転帰済み（${closed.length}件）`}
                captionHidden
                columns={columns(true)}
                rows={closed}
                rowKey={(r) => r.diseaseId}
                rowLabel={(r) => r.displayName}
                emptyText="転帰済みの病名はありません。"
              />
            )}
          </>
        )}
      </section>
    </ZeroLook>
  )
}
