// 業務画面の枠（#93）。ログイン後のすべての業務画面は、この枠の中に描く。
// 枠の上部に、開いている患者を示す領域（REQ-204）を必ず置く。
// 権限の一覧は PermissionProvider で配り、画面の要素は Can で出し分ける。出し分けは表示の補助で、
// 許可の判断はサーバーが行う（ADR-0005。src/auth/Can.tsx の説明を参照）。
import { PermissionProvider } from '../auth/Can'
import type { Session } from '../auth/session'
import { PatientBanner, type OpenPatient } from './PatientBanner'
import { SystemStatusPanel } from './SystemStatusPanel'

type Props = {
  session: Session
  patient: OpenPatient | null
  onUnauthorized: () => void
}

export function Workspace({ session, patient, onUnauthorized }: Props) {
  return (
    <PermissionProvider permissions={session.permissions}>
      <header className="workspace-header">
        <p className="workspace-title">ZERO（試作・架空データ専用）</p>
        <p className="workspace-user">利用者：{session.displayName}</p>
        <PatientBanner patient={patient} />
      </header>
      <main>
        <SystemStatusPanel onUnauthorized={onUnauthorized} />
      </main>
    </PermissionProvider>
  )
}
