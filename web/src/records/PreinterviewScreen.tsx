// 予診の画面（画面P。docs/specs/preinterview.md 15.2・15.14、experience-design.md 4節の「作業の型」。#1362）。
// 見出しの行（患者と戻るボタン）は区画の外に留める。本日の検査・予診の面・今の病名は、1つの区画の中でスクロールする。記録の操作の帯（知らせとボタン）は、区画の外（本体の下）に留める
// （「本日の検査」や予診の札が多くても、ボタンと知らせを画面の外へ出さない。欄にも重ねない。UI-6-2）。
import { useCallback, useRef, useState } from 'react'
import { DiseaseReadStage } from '../diseases/DiseaseReadStage'
import { LabDueStage } from '../labOrders/LabDueStage'
import type { AccessReason, PatientDetail } from '../patients/api'
import { Button, PatientNumber, ScreenHead } from '../ui'
import { PreinterviewPanel } from './PreinterviewPanel'
import styles from './PreinterviewScreen.module.css'

type Props = {
  readonly encounterId: string
  /** 開いている患者。 */
  readonly patient: PatientDetail
  readonly accessReason: string | null
  /** ログイン中の職員（分からなければ、訂正・取消を出さない）。 */
  readonly myStaffId?: string
  readonly askReason: () => Promise<AccessReason | null>
  /** 本日の検査（段L5）を出すか。 */
  readonly showsLab: boolean
  /** 今の病名（段D6）を出すか。 */
  readonly showsDiseases: boolean
  /** テンプレートの窓の「入れる先」の行。呼び出せない職員は null。 */
  readonly templateDestination: string | null
  readonly back: { readonly label: string; readonly onPress: () => void }
  readonly onDirtyChange: (dirty: boolean) => void
  readonly onUnclearChange: (unclear: boolean) => void
}

export function PreinterviewScreen({ encounterId, patient, accessReason, myStaffId, askReason, showsLab, showsDiseases, templateDestination, back, onDirtyChange, onUnclearChange }: Props) {
  const title = useRef<HTMLHeadingElement>(null)
  /** 本日の検査は入力の欄の上にあり、読めた後に欄を押し下げる。読み終えるまで、欄が見えているかを決めない。 */
  const [labRead, setLabRead] = useState(!showsLab)
  const onLabRead = useCallback(() => setLabRead(true), [])
  return (
    <PreinterviewPanel
      encounterId={encounterId}
      patientId={patient.patientId}
      accessReason={accessReason}
      canRecord
      onDirtyChange={onDirtyChange}
      onUnclearChange={onUnclearChange}
      operations={{ patient, myStaffId, editable: true, askReason }}
      template={templateDestination === null ? undefined : { patient, destination: templateDestination }}
      opening={{ heading: title, ready: labRead }}
      frame={({ panel, bar }) => (
        <section aria-labelledby="preinterview-title" className={styles.screen}>
          {/* 見出しの行はスクロールする区画の外に置き、下へ送っても患者と戻るボタンを残す（visual-design.md の VD-6-3。#1601） */}
          <ScreenHead
            id="preinterview-title"
            titleRef={title}
            title={
              <>
                予診　対象：患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
              </>
            }
            actions={<Button onClick={back.onPress}>{back.label}</Button>}
          />
          <div className={styles.scroll}>
            {/* 段L5：本日の検査（lab-orders-ui.md 9節） */}
            {showsLab && <LabDueStage encounterId={encounterId} patient={patient} onRead={onLabRead} />}
            {/* 段D6（今の病名。diseases-ui.md 14.6）は、予診の入力の右の面に置く。入力の上に積むと、継続中6件で 1366×660 の入力が画面の外へ押される（DC-V6 の実測） */}
            <div className={showsDiseases ? styles.columns : undefined}>
              <div className={styles.column}>{panel}</div>
              {showsDiseases && (
                <aside className={styles.column} aria-label="右の面（今の病名）">
                  <DiseaseReadStage encounterId={encounterId} patient={patient} accessReason={accessReason} />
                </aside>
              )}
            </div>
          </div>
          {bar}
        </section>
      )}
    />
  )
}
