// 患者を開く理由を選ぶ段（docs/specs/patients-ui.md 2.2節）。
// 医療機関が「受付のない患者を開くときは理由を選ばせる」設定のとき、詳細の読み出しが 403 access-reason-required になる。
// 理由は符号だけを送る。「その他」にも書く欄を置かない（監査の記録の access_reason は符号の一覧。10節）。
import { useRef, useState } from 'react'
import type { AccessReason } from './api'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, ZeroLook } from '../ui'
import { Choice, Choices } from './Choices'

const reasons: readonly { code: AccessReason; label: string }[] = [
  { code: 'emergency_contact', label: '緊急の連絡' },
  { code: 'result_followup', label: '結果の確認と連絡' },
  { code: 'document_preparation', label: '文書の作成' },
  { code: 'visit_preparation', label: '来院の準備' },
  { code: 'other', label: 'その他' },
]

type Props = {
  /** 画面が既に持っている識別情報（検索の結果など）。なければ患者IDだけ。 */
  identity: string
  onChoose: (reason: AccessReason) => void
  onCancel: () => void
}

export function ReasonDialog({ identity, onChoose, onCancel }: Props) {
  const [reason, setReason] = useState<AccessReason | null>(null)
  const first = useRef<HTMLInputElement>(null)
  return (
    <ZeroLook>
      <Dialog title="この患者を開く理由を選んでください（本日の受付がありません）" onCancel={onCancel} initialFocus={first}>
        {/* 画面が持っている識別情報は、呼び出し元ごとに1つの文（患者IDだけのこともある）なので、患者の枠（DialogPatient）の項目に分けない */}
        <DialogContext>{identity}</DialogContext>
        <DialogBody label="開く理由">
          <Choices legend="開く理由" column>
            {reasons.map((r, i) => (
              <Choice key={r.code}>
                <input ref={i === 0 ? first : undefined} type="radio" name="access-reason" value={r.code} checked={reason === r.code} onChange={() => setReason(r.code)} />
                {r.label}
              </Choice>
            ))}
          </Choices>
        </DialogBody>
        {reason === null && <DialogCannot>理由を選ぶと［開く］を押せます。</DialogCannot>}
        <DialogActions
          cancel={<Button onClick={onCancel}>やめる</Button>}
          action={
            <Button variant="primary" disabled={reason === null} onClick={() => reason !== null && onChoose(reason)}>
              開く
            </Button>
          }
        />
      </Dialog>
    </ZeroLook>
  )
}
