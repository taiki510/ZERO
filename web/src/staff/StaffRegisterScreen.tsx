// 職員を登録する（SM3。docs/specs/staff-administration.md 20.5・20.12。見本 design/mocks/sm-register.html）。入力の型。
// 登録に消す操作はないので、窓で同じ氏名の職員を見せ、応答がないときは同じ requestId・同じ中身だけを送り直す（同じ人を2人にしない）。
import { useContext, useRef, useState } from 'react'
import { useArrivalFocus } from '../labMatching/reader'
import { Button, formatTime, Notice, Panel, TextField } from '../ui'
import { postStaff, type Registration, type StaffList } from './api'
import { FlashLine, Notices, OperationDialog, Reason, ReasonField, SameName, type WindowMessage } from './parts'
import { RoleChoices } from './RolesDialog'
import { appliesNow, guardsRoles, hasUnseen, nameLength, nameMax, reasonMax, sentLength, userIdForm } from './rules'
import styles from './staff.module.css'
import { forbiddenText, rolesLine, whoSan } from './text'
import { BeforeSendContext, StaffEnvContext, useAttempt, useFlash, useHold, useStaffList, useBusy } from './use'

type Fields = { readonly name: string; readonly userId: string; readonly roles: readonly string[]; readonly reason: string }
type Errors = { readonly name?: string; readonly userId?: string; readonly roles?: string; readonly reason?: string }

const userIdError = '利用者ID は半角の英小文字・数字と . _ - で、3〜64文字で入れてください（例：dr-ichiro）。'
const sharedError = (userId: string) => `「${userId}」は、何人かで使う名前に見えるので登録できません。1人ずつ別の利用者ID を入れてください（例：yamada-h）。`
const unseenError = '氏名に、画面に見えない文字が入っています。消して、手で入れ直してください。'

function check(fields: Fields): Errors {
  const [length, reason] = [nameLength(fields.name), sentLength(fields.reason)]
  return {
    ...(length === 0 ? { name: '氏名を入れてください。' } : hasUnseen(fields.name) ? { name: unseenError } : length > nameMax ? { name: `氏名は ${nameMax}文字までで入れてください（今 ${length}文字）。` } : {}),
    ...(userIdForm.test(fields.userId.trim()) ? {} : { userId: userIdError }),
    ...(fields.roles.length === 0 ? { roles: '職種を1つ以上選んでください。' } : {}),
    ...(reason === 0 ? { reason: '理由を入れてください。' } : reason > reasonMax ? { reason: `理由は ${reasonMax}文字までで入れてください（今 ${reason}文字）。` } : {}),
  }
}
const same = (a: Omit<Registration, 'requestId'>, b: Omit<Registration, 'requestId'>) => a.userId === b.userId && a.displayName === b.displayName && a.reason === b.reason && a.roles.join() === b.roles.join()

export function StaffRegisterScreen({ onRegistered, onCancel }: { onRegistered: (staffId: string, text: string) => void; onCancel: () => void }) {
  const env = useContext(StaffEnvContext)
  const staff = useStaffList()
  const attempt = useAttempt()
  const flash = useFlash()
  const heading = useRef<HTMLHeadingElement>(null)
  useArrivalFocus(heading)
  const nameRef = useRef<HTMLInputElement>(null)
  const userIdRef = useRef<HTMLInputElement>(null)
  const rolesRef = useRef<HTMLDivElement>(null)
  const reasonRef = useRef<HTMLTextAreaElement>(null)

  const [fields, setFields] = useState<Fields>({ name: '', userId: '', roles: [], reason: '' })
  const [errors, setErrors] = useState<Errors>({})
  // 送ったが、登録できたかが分からない中身。同じ中身を同じ番号で送り直して確かめる。
  const [unsure, setUnsure] = useState<Registration | null>(null)
  const requestId = useRef<string | null>(null)
  const [open, setOpen] = useState<{ body: Registration; list: StaffList } | null>(null)
  const [message, setMessage] = useState<WindowMessage>(null)
  const { busy, once } = useBusy()
  useHold(fields.name.trim() !== '' || fields.userId.trim() !== '' || fields.roles.length > 0 || fields.reason.trim() !== '')

  const content = { userId: fields.userId.trim(), displayName: fields.name.trim(), roles: fields.roles, reason: fields.reason.trim() }
  const set = (part: Partial<Fields>) => {
    setFields((f) => ({ ...f, ...part }))
    // 直し始めた欄の誤りだけを消す（ほかの欄の誤りは残す）。
    setErrors((e) => Object.fromEntries(Object.entries(e).filter(([key]) => !(key in part))))
  }
  const showErrors = (found: Errors) => {
    setErrors(found)
    const first = found.name !== undefined ? nameRef.current : found.userId !== undefined ? userIdRef.current : found.roles !== undefined ? rolesRef.current?.querySelector('input') : reasonRef.current
    // 窓を閉じた後にフォーカスが開いたボタンへ戻るので、その後で欄に移す。
    window.setTimeout(() => first?.focus(), 0)
  }

  /** 欄を確かめ、一覧を読み直して（同じ氏名・前の送信の結果を見る）から、確かめの窓を開く。 */
  async function confirm() {
    flash.clear()
    const found = check(fields)
    if (Object.keys(found).length > 0) return showErrors(found)
    setErrors({})
    const list = await staff.reload()
    if (list === null) {
      flash.show({ kind: 'error', body: '職員の一覧を読み込めませんでした。同じ氏名の人がいるかを確かめてから登録します。もう一度［内容を確かめて登録する］を押してください。', fromDialog: false, from: document.activeElement })
      return
    }
    if (unsure !== null && !same(unsure, content)) {
      const already = list.staff.find((s) => s.userId === unsure.userId)
      if (already !== undefined) {
        flash.show({ kind: 'warning', body: <FlashLine actions={<Button onClick={() => env.openStaff(already.staffId)}>職員を開く</Button>}>{whoSan(already)}は、登録されています。</FlashLine>, from: document.activeElement })
        return
      }
      // 前の送信は登録になっていない。中身が違うので、新しい番号にする（同じ番号で違う中身を送らない）。
      setUnsure(null)
      requestId.current = null
    }
    requestId.current ??= crypto.randomUUID()
    setMessage(null)
    setOpen({ body: { ...content, requestId: requestId.current }, list })
  }

  async function send(body: Registration) {
    setMessage(null)
    const got = await attempt(() => postStaff(body))
    if (got.kind === 'gone') return
    if (got.kind === 'ok') {
      env.onChanged()
      return onRegistered(got.value.staffId, `${whoSan(body)}を登録しました（${formatTime(new Date())}）。下の「最初のログインまで」を進めてください。`)
    }
    const uncertain = '登録できたか、確かめられませんでした。入力は残っています。［登録できたか確かめる］を押してください。同じ人を2人登録することはありません。'
    if (got.kind === 'unknown') {
      setUnsure(body)
      return setMessage({ kind: 'warning', body: uncertain })
    }
    if (got.kind === 'forbidden') return setMessage({ kind: 'error', body: forbiddenText })
    const { type, errors: sent } = got.problem
    setOpen(null)
    if (type === 'login-id-taken') {
      setUnsure(null)
      requestId.current = null
      return showErrors({ userId: 'この利用者ID は、すでに使われています（無効の人を含む）。別の利用者ID を入れてください。' })
    }
    if (type === 'request-id-reused') {
      setUnsure(null)
      requestId.current = null
      return flash.show({ kind: 'warning', body: '登録できませんでした。もう一度［内容を確かめて登録する］を押してください。', fromDialog: true })
    }
    // 形は画面で確かめてから送っている。利用者ID の誤りが返るのは、共用に見える名前のとき（表はサーバーが持つ）。
    const found: Errors = {
      ...(sent.displayName !== undefined ? { name: unseenError } : {}),
      ...(sent.userId !== undefined ? { userId: sharedError(body.userId) } : {}),
      ...(sent.roles !== undefined ? { roles: sent.roles } : {}),
      ...(sent.reason !== undefined ? { reason: sent.reason } : {}),
    }
    if (Object.keys(found).length > 0) return showErrors(found)
    flash.show({ kind: 'error', body: '登録できませんでした。もう一度押しても続くときは、別の管理者に伝えてください。', fromDialog: true })
  }

  const list = open?.list ?? staff.list
  const immediate = list !== null && appliesNow(list, guardsRoles({ isMe: false, roles: [] }, open?.body.roles ?? fields.roles))
  const resend = unsure !== null && open !== null && same(unsure, open.body)
  const label = resend ? '登録できたか確かめる' : '登録する'
  return (
    <BeforeSendContext value={flash.clear}>
      <div className={styles.screen}>
        <div className={styles.head}>
          <h1 className={styles.title} ref={heading} tabIndex={-1}>
            職員を登録する
          </h1>
        </div>
        <Notices flash={flash} selfApproval={staff.list?.selfApproval === true}>
          {unsure !== null && open === null && flash.shown === null && (
            <Notice kind="warning">
              {same(unsure, content) ? (
                <FlashLine
                  actions={
                    <Button busy={busy} busyText="確かめています…" onClick={() => void once(() => send(unsure))}>
                      登録できたか確かめる
                    </Button>
                  }
                >
                  {whoSan(unsure)}を登録できたか、まだ確かめられていません。
                </FlashLine>
              ) : (
                <>
                  直す前の内容（{whoSan(unsure)}）を登録できたか、まだ確かめられていません。［内容を確かめて登録する］を押すと、先に一覧で確かめます。
                </>
              )}
            </Notice>
          )}
        </Notices>
        <div className={styles.scroll}>
          <div className={styles.panels}>
            <Panel title="登録する職員" variant="card">
              <div className={styles.form}>
                <TextField
                  ref={nameRef}
                  label="氏名（必須）"
                  value={fields.name}
                  error={errors.name}
                  hint={
                    <>
                      {nameMax}文字まで。<strong>登録した後は変えられません。</strong>
                    </>
                  }
                  onChange={(e) => set({ name: e.target.value })}
                />
                <TextField
                  ref={userIdRef}
                  label="利用者ID（必須）"
                  numeric
                  autoCapitalize="none"
                  spellCheck={false}
                  value={fields.userId}
                  error={errors.userId}
                  hint={
                    <>
                      ログインのときに入れる名前。半角の英小文字・数字と . _ - で、3〜64文字（例：dr-ichiro）。1人ずつ別にします。<strong>登録した後は変えられません。</strong>
                    </>
                  }
                  onChange={(e) => set({ userId: e.target.value })}
                  onBlur={() => setFields((f) => ({ ...f, userId: f.userId.trim().toLowerCase() }))}
                />
                <div ref={rolesRef}>
                  <RoleChoices legend="職種（1つ以上）" value={fields.roles} error={errors.roles} onChange={(roles) => set({ roles })} />
                </div>
                <ReasonField ref={reasonRef} value={fields.reason} error={errors.reason} submits onChange={(reason) => set({ reason })} />
              </div>
            </Panel>
          </div>
        </div>
        <div className={styles.band}>
          <Button onClick={onCancel}>やめる</Button>
          <span className={styles.spacer} />
          <Button variant="primary" busy={busy && open === null} busyText="確かめています…" onClick={() => void once(confirm)}>
            内容を確かめて登録する
          </Button>
        </div>
      </div>
      {open !== null && (
        <OperationDialog
          title="職員を登録する"
          target={
            <>
              <section className={styles.target} aria-label="登録する職員">
                <span className={styles.targetName}>{open.body.displayName}</span>
                <span className={`${styles.mono} ${styles.breakAll}`}>{open.body.userId}</span>
                <span>{rolesLine(open.body.roles)}</span>
              </section>
              <SameName staff={open.list.staff} name={open.body.displayName} exceptId={null} extra={(s) => s.usageStatus === 'disabled' && <> また働く人なら、登録せずに、無効から戻す申請を出してください。</>} />
            </>
          }
          happens={immediate ? 'この職員を登録します。登録と同時に、職種が付きます。氏名と利用者ID は、後から変えられません。' : 'この職員を登録し、職種の申請を出します。氏名と利用者ID は、後から変えられません。'}
          bodyLabel="登録する内容"
          message={message}
          cannot={null}
          primary
          runLabel={label}
          busyText={resend ? '確かめています…' : '登録しています…'}
          busy={busy}
          onRun={() => void once(() => send(open.body))}
          onCancel={() => setOpen(null)}
        >
          <dl className={styles.kv}>
            <dt>氏名</dt>
            <dd>{open.body.displayName}</dd>
            <dt>利用者ID</dt>
            <dd className={styles.mono}>{open.body.userId}</dd>
            <dt>職種</dt>
            <dd>{rolesLine(open.body.roles)}</dd>
            <dt>理由</dt>
            <dd>
              <Reason text={open.body.reason} />
            </dd>
          </dl>
        </OperationDialog>
      )}
    </BeforeSendContext>
  )
}
