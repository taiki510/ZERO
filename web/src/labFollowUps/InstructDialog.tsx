// 確認済みの報告に、後から対応を指示する窓（docs/specs/lab-result-followups.md 13.7 の3。医師だけ）。段の中身は、確認済みにする窓の続きと同じ（useInstructStep.tsx）。
import { useRef } from 'react'
import type { LabReportDetail } from '../labResults/api'
import type { PatientDetail } from '../patients/api'
import { Dialog, DialogBody, DialogContext, formatDate, ZeroLook } from '../ui'
import { useInstructStep, type InstructOutcome } from './useInstructStep'
import type { ExamVisit } from './visit'
import { WhoBox } from './WhoBox'

/** 報告ごと・開くたびに作り直す（前の報告の種類・メモを持ち越さない。HZ-570）。 */
export function InstructDialog({ patient, detail, visit, onFinish }: { patient: PatientDetail; detail: LabReportDetail; visit: ExamVisit | null; onFinish: (o: InstructOutcome) => void }) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  const reviewId = detail.liveLink?.reviews.at(-1)?.reviewId ?? null
  const step = useInstructStep({ patient, detail, reviewId, visit, active: true, leaveText: 'やめる', leaveRef: cancelRef, onFinish })
  return (
    <ZeroLook>
      <Dialog title="対応を指示する" onCancel={step.busy ? undefined : step.leave} initialFocus={cancelRef}>
        <WhoBox patient={patient} />
        <DialogContext>
          <p>
            検査：採取 {formatDate(detail.collectedOn)}　{detail.sourceName}　受付番号 {detail.accessionNo}
          </p>
        </DialogContext>
        <DialogBody label="指示する内容">{step.body}</DialogBody>
        {step.notice}
        {step.actions}
      </Dialog>
    </ZeroLook>
  )
}
