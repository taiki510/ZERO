// 段L5：本日の検査（看護師の予診の画面の上の段。docs/specs/lab-orders-ui.md 9節、検査メモ 7.4）。
// 予診の画面が開いた受付の encounterId で読み、患者IDを画面が渡す経路を作らない（LU-7）。応答の先頭の encounterId・patientId を
// 開いた受付・患者と照らし、違えば表示に使わず「読み込めませんでした」にする（LU-3）。読むのは段を開いたときと［読み直す］のときだけ。
// 0件と読み込みの失敗を別の文で出す（失敗を「検査なし」と読み、採血を漏らすため。UI-6-10）。段は読むだけ。
import { useCallback, useEffect, useRef, useState } from 'react'
import { staffName, type PatientDetail } from '../patients/api'
import { useFailureText } from '../patients/env'
import { Button, Notice, PatientNumber, toClinicInputValue, ZeroLook } from '../ui'
import { formatTime } from '../reception/format'
import { fetchLabDue, type DueLab } from './api'
import { contentLineOf, groupBySpecimen, orderedOnText, progressText, sortDue } from './format'
import styles from './LabDueStage.module.css'

type View = { phase: 'loading' } | { phase: 'failed'; message: string } | { phase: 'ok'; items: readonly DueLab[]; at: string }

/** onRead：最初の読みが終わった（失敗も含む。段の高さが決まった）。予診の画面が、開いた直後のフォーカスを決めるのに使う（#1362）。 */
export function LabDueStage({ encounterId, patient, onRead }: { encounterId: string; patient: PatientDetail; onRead?: () => void }) {
  const failure = useFailureText()
  const [view, setView] = useState<View>({ phase: 'loading' })
  const seq = useRef(0)
  const alive = useRef(true)
  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

  const load = useCallback(async () => {
    const mine = ++seq.current
    try {
      const r = await fetchLabDue(encounterId)
      if (!alive.current || mine !== seq.current) return
      if (!r.ok || r.value.encounterId !== encounterId || r.value.patientId !== patient.patientId) {
        setView({ phase: 'failed', message: '' })
        return
      }
      setView({ phase: 'ok', items: sortDue(r.value.items), at: new Date().toISOString() })
    } catch (error) {
      if (!alive.current || mine !== seq.current) return
      setView({ phase: 'failed', message: failure(error, '本日の検査を読み込めませんでした') })
    }
  }, [encounterId, patient.patientId, failure])

  useEffect(() => {
    void (async () => {
      await load()
      if (alive.current) onRead?.()
    })()
  }, [load, onRead])

  // 「指示の日 本日（…）」の今日は、読んだ時刻の日（日本時間）。
  // 日本時間の「YYYY-MM-DD」。日時の書式は ui/format.ts に寄せる（#666。#724 の推奨4）。
  const today = view.phase === 'ok' ? (toClinicInputValue(view.at)?.slice(0, 10) ?? null) : null
  // 0件と読み込み中は1行に縮める（入力の欄を押し下げない。visual-design.md の VD-6-5。#1601）。読めないときは縮めない（UI-6-10）。
  const count = view.phase === 'ok' ? view.items.length : null
  const compact = view.phase === 'loading' || count === 0
  return (
    <ZeroLook>
      <section aria-labelledby="lab-due-stage-title" className={compact ? `${styles.stage} ${styles.compact}` : styles.stage}>
        <div className={styles.head}>
          <div className={styles.summary}>
            <h3 id="lab-due-stage-title" className={styles.title}>
              本日の検査{count !== null && count > 0 && `（この受付に当たる検査の指示 ${count}件）`}　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
              {view.phase === 'ok' && `　${formatTime(view.at)} 時点`}
            </h3>
            {view.phase === 'loading' && <p role="status">本日の検査を読み込んでいます…</p>}
            {count === 0 && <p>この受付に当たる検査の指示はありません</p>}
          </div>
          <Button
            className={styles.reread}
            onClick={() => {
              setView({ phase: 'loading' })
              void load()
            }}
          >
            読み直す
          </Button>
        </div>
        {view.phase === 'failed' && (
          <Notice kind="error">
            本日の検査を読み込めませんでした（検査がないという意味ではありません）。［読み直す］を押してください。{view.message !== '' && view.message}
          </Notice>
        )}
        {view.phase === 'ok' && view.items.length > 0 && (
          <ul className={styles.list}>
            {view.items.map((d) => (
              <li key={d.labOrderId} className={styles.card}>
                <p>
                  指示の日 {orderedOnText(d.orderedOn, today)}　{staffName(d.author)} 医師　{contentLineOf(d)}　{progressText(d.progress)}
                </p>
                <p className={styles.items}>{groupBySpecimen(d.items)}</p>
              </li>
            ))}
          </ul>
        )}
      </section>
    </ZeroLook>
  )
}
