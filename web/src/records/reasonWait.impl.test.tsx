// #1492 受入条件3の実装の試験（書き手は開発担当）：記録・追記の取消と下書きの破棄の窓で、送って応答を待つ間に書いた理由が、知らせなしに消えない（HZ-110・UI-5-10）。
// 架空の患者だけを使う。
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { ReasonDialogFrame } from './CorrectionParts'

afterEach(cleanup)

const patient = {
  patientId: 'p-0', patientNumber: '2468', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false, identityLinks: [],
} as unknown as PatientDetail

it('#1492：記録の取消・下書きの破棄の窓は、応答を待つ間は理由を変えられず、Esc でも閉じない。断られたら理由が残り、また書ける', () => {
  const onCancel = vi.fn()
  const frame = (sending: boolean, error: string | null) => (
    <ReasonDialogFrame title="記録を取消にする" patient={patient} lines={[]} reasonLabel="取消の理由*" actionLabel="取消にする" sendingLabel="取消しています…" sending={sending} error={error} onCancel={onCancel} onSubmit={() => undefined} />
  )
  const { rerender } = render(frame(false, null))
  const reason = screen.getByLabelText<HTMLTextAreaElement>(/^取消の理由/)
  fireEvent.change(reason, { target: { value: '架空の取り違え' } })
  rerender(frame(true, null))
  expect(reason.readOnly).toBe(true)
  fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' })
  expect(onCancel).not.toHaveBeenCalled()
  rerender(frame(false, '取消にできませんでした。'))
  expect(reason).toMatchObject({ readOnly: false, value: '架空の取り違え' })
})
