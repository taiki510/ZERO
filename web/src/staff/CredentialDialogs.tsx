// ログインに使うもの（P6）の窓（docs/specs/staff-administration.md 20.8）：出す前の確かめと、出した値を1度だけ見せる窓。
// 値（仮のパスワード・認証アプリの鍵）は、この窓を開いている部品の状態だけに持つ。閉じる・離れる・ロックで部品ごと消え、枠・保存領域・URL・題名のどこにも渡さない。
import { Fragment, useContext, useMemo, useRef, useState } from 'react'
import { Button, Dialog, DialogActions, DialogBody, formatDateTime, Notice, TextField } from '../ui'
import { postPasswordReset, putSecondFactor, type StaffList, type StaffRow } from './api'
import { CheckLine, LoggedInWarning, OperationDialog, SameName, TargetBox, type WindowMessage } from './parts'
import { qrModules } from './qr'
import { identityMax, sentLength } from './rules'
import styles from './staff.module.css'
import { forbiddenText, needsAnother, whoSan, credentialLabel, type CredentialKind } from './text'
import { StaffEnvContext, useAttempt, useHold, useBusy } from './use'

export type IssuedValue = { readonly kind: 'password'; readonly code: string; readonly expiresAt: string } | { readonly kind: 'authenticator'; readonly secret: string; readonly otpauthUri: string }

/** 出す前の窓：対象、起きること、本人確認の方法。 */
export function IssueDialog({ kind, opened, list, reload, onIssued, onGone, onCancel }: {
  kind: CredentialKind
  opened: StaffRow
  list: StaffList
  reload: () => Promise<StaffList | null>
  onIssued: (value: IssuedValue) => void
  /** 対象の職員が見つからなくなった。 */
  onGone: () => void
  onCancel: () => void
}) {
  const env = useContext(StaffEnvContext)
  const attempt = useAttempt()
  const row = list.staff.find((s) => s.staffId === opened.staffId) ?? opened
  // 窓の名前は、開いたときのまま（読み直しで「登録する」が「登録し直す」に替わると、読み上げと押すボタンが途中で変わる）。
  const label = credentialLabel(kind, opened)
  const again = kind === 'authenticator' && opened.credentials.hasSecondFactor
  const [method, setMethod] = useState('')
  const [message, setMessage] = useState<WindowMessage>(null)
  const { busy, once } = useBusy()
  useHold(method.trim() !== '')

  async function run() {
    setMessage(null)
    const send = async (): Promise<Awaited<ReturnType<typeof postPasswordReset>> | Awaited<ReturnType<typeof putSecondFactor>>> => (kind === 'password' ? postPasswordReset(opened.userId, method.trim()) : putSecondFactor(opened.userId, method.trim()))
    const got = await attempt<{ code: string; expiresAt: string } | { secret: string; otpauthUri: string }>(send)
    if (got.kind === 'gone') return
    if (got.kind === 'ok') {
      env.onChanged()
      return onIssued('code' in got.value ? { kind: 'password', ...got.value } : { kind: 'authenticator', ...got.value })
    }
    if (got.kind === 'forbidden') return setMessage({ body: forbiddenText })
    if (got.kind === 'unknown') {
      void reload()
      return setMessage({
        body:
          kind === 'password'
            ? `仮のパスワードを出せたか、確かめられませんでした。前のパスワードは、もう使えないかもしれません。もう一度［${label}］を押すと、新しいものが出ます。`
            : `認証アプリを登録できたか、確かめられませんでした。${again ? '前の認証アプリは、もう使えないかもしれません。' : ''}もう一度［${label}］を押すと、新しい QR コードが出ます。`,
      })
    }
    const { status, type, errors } = got.problem
    if (status === 404) return onGone()
    const fresh = await reload()
    const current = fresh ?? list
    if (type === 'needs-another-admin') return setMessage({ body: needsAnother(kind, row, current) })
    if (type === 'self-target') return setMessage({ body: '自分のものは、ここでは変えられません。' })
    if (type === 'user-disabled' || type === 'staff-disabled') return setMessage({ body: '無効の職員です。' })
    setMessage({ body: `${kind === 'password' ? '仮のパスワードを出せませんでした。' : '認証アプリを登録できませんでした。'}${Object.values(errors)[0] ?? 'もう一度押しても続くときは、別の管理者に伝えてください。'}` })
  }

  const length = sentLength(method)
  const cannot = length === 0 ? `本人確認の方法を入れると［${label}］を押せます。` : length > identityMax ? `本人確認の方法は ${identityMax}文字までで入れてください（今 ${length}文字）。` : null
  return (
    <OperationDialog
      title={label}
      target={
        <>
          <TargetBox row={row} asOf={list.asOf} />
          <SameName staff={list.staff} name={row.displayName} exceptId={row.staffId} />
        </>
      }
      happens={
        kind === 'password'
          ? '今のパスワードはすぐに使えなくなり、開いている画面も使えなくなります。仮のパスワードは24時間使えます。'
          : again
            ? '今の認証アプリはすぐに使えなくなり、開いている画面も使えなくなります。本人のスマートフォンが、ここにあるときに押してください。'
            : '本人のスマートフォンの認証アプリに読み込む QR コードを出します。本人のスマートフォンが、ここにあるときに押してください。'
      }
      bodyLabel="確かめることと本人確認の方法"
      message={message}
      cannot={cannot}
      runLabel={label}
      busyText={kind === 'password' ? '出しています…' : '登録しています…'}
      busy={busy}
      onRun={() => void once(run)}
      onCancel={onCancel}
    >
      <LoggedInWarning row={row} />
      {row.ownPendingRequests > 0 && <Notice kind="warning">この人が出した承認待ちの申請（{row.ownPendingRequests}件）は、承認できなくなります。</Notice>}
      <TextField label="本人確認の方法（必須）" fill value={method} onChange={(e) => setMethod(e.target.value)} hint="例：本人が目の前にいて、顔を知っている。身分証の番号は書かないでください。" />
    </OperationDialog>
  )
}

/** 4文字ずつ間を空けて見せる。間は見た目だけで、選んで写しても空白が入らない。 */
function Grouped({ value }: { value: string }) {
  const groups = value.match(/.{1,4}/gu) ?? []
  return (
    <span className={styles.secret}>
      {groups.map((g, i) => (
        <Fragment key={i}>
          <span className={styles.secretGroup}>{g}</span>
          <wbr />
        </Fragment>
      ))}
    </span>
  )
}

function QrCode({ text }: { text: string }) {
  const grid = useMemo(() => qrModules(text), [text])
  if (grid === null) return <Notice kind="warning">QR コードを描けませんでした。下の鍵を、認証アプリに手で入れてください。</Notice>
  // まわりに4升の余白を取る（規格の決まり。ないと読み取れない端末がある）。
  const size = grid.length + 8
  const path = grid.flatMap((row, y) => row.flatMap((dark, x) => (dark ? [`M${x + 4} ${y + 4}h1v1h-1z`] : []))).join('')
  return (
    <svg className={styles.qr} viewBox={`0 0 ${size} ${size}`} role="img" aria-label="認証アプリで読み込む QR コード" shapeRendering="crispEdges">
      <rect className={styles.qrLight} width={size} height={size} />
      <path className={styles.qrDark} d={path} />
    </svg>
  )
}

/** 出した値を1度だけ見せる窓。閉じると、この部品ごと値が消える。 */
export function ValueDialog({ value, row, asOf, onClose }: { value: IssuedValue; row: StaffRow; asOf: string; onClose: () => void }) {
  const [told, setTold] = useState(false)
  const [asking, setAsking] = useState(false)
  const back = useRef<HTMLButtonElement>(null)
  const close = () => (told ? onClose() : setAsking(true))
  const password = value.kind === 'password'
  return (
    <>
      <Dialog title={password ? '仮のパスワードを出しました' : '認証アプリに読み込んでください'} onCancel={close} focusTitle>
        <TargetBox row={row} asOf={asOf} />
        <p>
          <strong>この画面を閉じると、もう表示できません。</strong>
          {password ? '本人だけに伝えてください。' : '本人の認証アプリで、QR コードを読み込んでください。'}
        </p>
        <DialogBody label={password ? '仮のパスワード' : '認証アプリの鍵'}>
          {value.kind === 'password' ? (
            <div className={styles.gap}>
              <Grouped value={value.code} />
              <p>期限：{formatDateTime(value.expiresAt)} まで。本人は、このパスワードでログインした後に、自分のパスワードに変えます。</p>
            </div>
          ) : (
            <div className={styles.authenticator}>
              <QrCode text={value.otpauthUri} />
              <div className={styles.gap}>
                <p>読み込めないときは、この鍵を認証アプリに入れてください（空白は要りません）。</p>
                <Grouped value={value.secret} />
              </div>
            </div>
          )}
        </DialogBody>
        <CheckLine checked={told} onChange={setTold}>
          {password ? '本人に伝えた' : '本人の認証アプリに、6桁の数字が出た'}
        </CheckLine>
        <DialogActions cancel={<Button onClick={close}>閉じる</Button>} action={null} />
      </Dialog>
      {asking && (
        <Dialog title={`${whoSan(row)}の${password ? '仮のパスワード' : '認証アプリの鍵'}を閉じますか`} onCancel={() => setAsking(false)} initialFocus={back}>
          <p>閉じると、もう表示できません。本人に伝えていなければ、出し直しになります。</p>
          <DialogActions
            cancel={
              <Button ref={back} onClick={() => setAsking(false)}>
                閉じずに戻る
              </Button>
            }
            action={
              <Button variant="heavy" onClick={onClose}>
                閉じる
              </Button>
            }
          />
        </Dialog>
      )}
    </>
  )
}
