// 会計連携の設定の、診療科・医師の対応づけ（#1641。画面の設計はチケットのコメント。形は診療科の設定と同じ）。患者の情報は読まない・出さない。
// 守ること：送るコードは画面で見ていた今のコードと一緒に送る（別の管理者の変更を黙って上書きしない）／結果が分からない・先に変えられたときは、
// 読み直した今の対応だけで伝える／読み直せないときは、前に読んだコードを今のコードとして出さず、保存を止める。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState, type FormEvent, type MouseEvent, type ReactNode } from 'react'
import { staffName } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import shared from '../records/measurementItems.module.css'
import { usePressGuard } from '../records/pressGuard'
import { usageText } from '../staff/text'
import { Button, formatDateTime, formatTime, Notice, Panel, StateLabel, TextField, type NoticeKind } from '../ui'
import styles from './BillingMappings.module.css'
import { focusLost, reveal } from './focus'
import { readMappings, saveLink, type Link, type LinkRequest, type MappingKind, type Mappings } from './mappingsApi'

const REASON_MAX = 200
const words = {
  department: { noun: '診療科', label: 'レセコンの診療科コード', max: 10, example: '01' },
  physician: { noun: '医師', label: 'レセコンの医師コード', max: 20, example: '10001' },
} as const

const shapeText = (kind: MappingKind) => `半角の英数字1〜${words[kind].max}文字で入れてください（例：${words[kind].example}）`
const validCode = (kind: MappingKind, code: string) => code.length <= words[kind].max && /^[0-9A-Za-z]+$/.test(code)
const currentText = (code: string | null) => (code === null ? '今は対応がありません。' : `今のコードは「${code}」です。`)

/** 対応づける相手の1件（診療科か医師）。name は、確かめの文と読み上げ名で相手を名指しする形。 */
type Target = { readonly kind: MappingKind; readonly id: string; readonly name: string; readonly link: Link | null }

const targetsOf = (m: Mappings): readonly Target[] => [
  ...m.departments.map((d): Target => ({ kind: 'department', id: d.departmentId, name: d.name, link: d.link })),
  ...m.physicians.map((p): Target => ({ kind: 'physician', id: p.staffId, name: `${p.displayName}（利用者ID ${p.userId}）`, link: p.link })),
]

type Edit = {
  readonly kind: MappingKind
  readonly id: string
  readonly name: string
  /** 画面で見ている今の対応（保存のときに、そのコードを一緒に送る）。読み直せたら替える。 */
  readonly link: Link | null
  readonly code: string
  readonly reason: string
  /** サーバーが欄の誤りとして返した文。欄を書き換えたら消す。 */
  readonly codeError: string | null
  readonly reasonError: string | null
}
type Message = { readonly kind: NoticeKind; readonly lines: readonly string[]; readonly on: MappingKind }

/** onDirtyChange：保存していない入力があるか（UI-3-8）。 */
export function BillingMappings({ onDirtyChange }: { onDirtyChange: (dirty: boolean) => void }) {
  const env = useContext(PatientsEnvContext)
  const [data, setData] = useState<Mappings | null>(null)
  const [readAt, setReadAt] = useState('')
  const [failed, setFailed] = useState<'forbidden' | 'other' | null>(null)
  const [loading, setLoading] = useState(false)
  const [edit, setEdit] = useState<Edit | null>(null)
  const [message, setMessage] = useState<Message | null>(null)
  const [sending, setSending] = useState(false)
  /** 開き直し・［やめる］の後に、フォーカスを戻す行。 */
  const [returnTo, setReturnTo] = useState<string | null>(null)
  const alive = useRef(false)
  const inFlight = useRef(false)
  const readNumber = useRef(0)
  /** 読み直しもできなかった保存（type は断りの種類。結果が分からないときは ''）。［もう一度読み込む］で読めたら、今の対応と照らす。 */
  const pending = useRef<{ sent: LinkRequest; type: string } | null>(null)
  /** 応答の後に見る、今の入力。 */
  const typed = useRef(edit)
  useLayoutEffect(() => {
    typed.current = edit
  })
  /** 送ったときにフォーカスがあった所。待つ間に職員がほかへ移っていたら、フォーカスを奪わない。 */
  const pressed = useRef<Element | null>(null)
  /** 応答を読ませる前に届いた2回目の押しを受けない（読んでいない別の管理者の変更を上書きしない）。 */
  const guard = usePressGuard()
  /** ［もう一度読み込む］で読めた回数。ボタンが消えてフォーカスがどこにもなければ、欄か見出しへ移す。 */
  const [reloaded, setReloaded] = useState(0)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const codeRef = useRef<HTMLInputElement>(null)
  const reasonRef = useRef<HTMLInputElement>(null)
  const openButtons = useRef(new Map<string, HTMLButtonElement>())

  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])

  /** 一覧を読む。読めなければ null（前に読めた一覧は残す）。後から始めた読みがあれば、応答を使わない。 */
  const load = useCallback(async (): Promise<Mappings | null> => {
    const mine = ++readNumber.current
    setLoading(true)
    const r = await readMappings()
    if (!alive.current || readNumber.current !== mine) return null
    setLoading(false)
    if (r.kind === 'ok') {
      setData(r.value)
      setReadAt(formatTime(Date.now()))
      setFailed(null)
      return r.value
    }
    if (r.kind === 'unauthorized') env.onUnauthorized()
    if (r.kind === 'forbidden') env.onForbidden()
    setFailed(r.kind === 'forbidden' ? 'forbidden' : 'other')
    return null
  }, [env])
  useEffect(() => {
    void (async () => {
      await load()
    })()
  }, [load])

  // 知らせは面が送られていても見える所まで送る。フォーカスがどこにもないか、送ったときの欄に残っていれば、知らせへ移す（続けての Enter で送らない）。
  useEffect(() => {
    if (message === null) return
    reveal(messageRef.current)
    if (focusLost() || document.activeElement === pressed.current) messageRef.current?.focus()
    pressed.current = null
  }, [message])
  useEffect(() => {
    if (reloaded > 0 && focusLost()) (codeRef.current ?? headingRef.current)?.focus()
  }, [reloaded])
  useEffect(() => {
    if (returnTo === null) return
    if (focusLost()) openButtons.current.get(returnTo)?.focus()
  }, [returnTo])
  const serverErrors = `${edit?.codeError ?? ''}|${edit?.reasonError ?? ''}`
  useEffect(() => {
    if (edit?.codeError) codeRef.current?.focus()
    else if (edit?.reasonError) reasonRef.current?.focus()
    // 欄の誤りが新しく出たときだけ移す（打つたびには移さない）
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [serverErrors])

  const dirty = edit !== null && (edit.code !== '' || edit.reason !== '')
  useLayoutEffect(() => onDirtyChange(dirty), [onDirtyChange, dirty])
  useLayoutEffect(() => () => onDirtyChange(false), [onDirtyChange])

  /** 保存が断られた・結果が分からないときに、読み直した今の対応と照らして伝える。 */
  const settle = (sent: LinkRequest, now: Mappings, type: string) => {
    const found = targetsOf(now).find((t) => t.kind === sent.kind && t.id === sent.id)
    const say = (kind: NoticeKind, ...lines: string[]) => setMessage({ kind, lines, on: sent.kind })
    if (found === undefined) {
      setEdit(null)
      return say('error', `この${words[sent.kind].noun}は、一覧にありません。直していた欄を閉じました。`)
    }
    const code = found.link?.code ?? null
    setEdit((e) => (e === null ? e : { ...e, link: found.link }))
    if (type === '') {
      // 今の欄の入力が送った後に直されていたら、閉じずに残す
      const input = typed.current
      const untouched = input !== null && input.code.trim() === sent.code && (sent.reason === null || input.reason.trim() === sent.reason)
      if (code !== sent.code || !untouched) return say('warning', '保存できたかどうか確かめられませんでした。', currentText(code))
      setEdit(null)
      return say('done', '保存できたかどうか確かめられませんでした。', `「${found.name}」の${currentText(code)}入力した内容になっています。`)
    }
    if (type.endsWith('-link-changed')) return say('error', 'ほかの変更が先に保存されています。保存していません。', currentText(code))
    if (type.endsWith('-code-in-use')) {
      const other = targetsOf(now).find((t) => t.kind === sent.kind && t.id !== sent.id && t.link?.code === sent.code)
      const noun = words[sent.kind].noun
      return say(
        'error',
        other === undefined
          ? `コード「${sent.code}」はほかの${noun}に対応づいているので、保存していません。コードを確かめてください。`
          : `コード「${sent.code}」は「${other.name}」に対応づいているので、保存していません。コードを確かめてください。「${other.name}」のほうが誤りなら、先に「${other.name}」を正しいコードに変えてください。`,
      )
    }
    if (type.endsWith('-unchanged')) return say('warning', '今のコードと同じです。変えていません。')
    return say('error', '保存していません。入力は残っています。入力を確かめて、もう一度［保存する］を押してください。')
  }

  /** 読み直して照らす。読めなければ、分かるまで言い切らない。 */
  const check = async (sent: LinkRequest, type: string) => {
    const now = await load()
    if (!alive.current) return
    if (now !== null) return settle(sent, now, type)
    pending.current = { sent, type }
    setMessage({
      kind: 'warning',
      on: sent.kind,
      lines: [type === '' ? '保存できたかどうか確かめられませんでした。' : '保存していません。', '入力は残っています。［もう一度読み込む］を押して確かめてください。'],
    })
  }

  const run = async (sent: LinkRequest, name: string) => {
    if (inFlight.current) return
    inFlight.current = true
    pending.current = null
    pressed.current = document.activeElement
    setMessage(null)
    setSending(true)
    const r = await saveLink(sent)
    if (!alive.current) return
    if (r.kind === 'unauthorized') env.onUnauthorized()
    else if (r.kind === 'forbidden') {
      env.onForbidden()
      setMessage({ kind: 'error', on: sent.kind, lines: ['この操作をする権限がありません。必要なら管理者に頼んでください。', '保存していません。'] })
    } else if (r.kind === 'ok') {
      await load()
      if (!alive.current) return
      setEdit(null)
      setMessage({ kind: 'done', on: sent.kind, lines: [`「${name}」を${words[sent.kind].label}「${sent.code}」に対応づけました。`] })
    } else if (r.kind === 'unknown') await check(sent, '')
    else if (r.status === 400) {
      const codeError = r.errors[sent.kind === 'department' ? 'receiptDepartmentCode' : 'receiptPhysicianCode'] ?? null
      const reasonError = r.errors.reason ?? null
      if (codeError !== null || reasonError !== null) setEdit((e) => (e === null ? e : { ...e, codeError, reasonError }))
      else await check(sent, 'invalid')
    } else await check(sent, r.type)
    if (!alive.current) return
    inFlight.current = false
    if (r.kind !== 'ok') guard.arm()
    setSending(false)
  }

  const reload = async () => {
    if (inFlight.current) return
    const now = await load()
    if (!alive.current || now === null) return
    const held = pending.current
    pending.current = null
    setReloaded((n) => n + 1)
    if (held !== null) {
      guard.arm()
      return settle(held.sent, now, held.type)
    }
    // 直している欄があれば、今の対応に替える
    setEdit((e) => (e === null ? e : { ...e, link: targetsOf(now).find((t) => t.kind === e.kind && t.id === e.id)?.link ?? null }))
    setMessage(null)
  }

  /** ［保存する］の押しを受けてよいか。clicks は click の detail。 */
  const guardPress = (e: MouseEvent) => {
    if (!guard.takes(e.detail)) e.preventDefault()
  }

  if (data === null) {
    return failed === null ? (
      <p role="status" className={styles.text}>
        診療科と医師の対応を読み込んでいます…
      </p>
    ) : (
      <Notice kind="error">
        <span className={shared.line}>
          <span>{failed === 'forbidden' ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。' : '診療科と医師の対応を読み込めませんでした（対応がないのではありません）。'}</span>
          <Button busy={loading} busyText="読み込んでいます…" onClick={() => void reload()}>
            もう一度読み込む
          </Button>
        </span>
      </Notice>
    )
  }

  // 件数は、使う診療科と、有効な医師で数える（止めた診療科・職員の分は、残りの受付を送るときに対応づける）
  const missingDepartments = data.departments.filter((d) => d.active && d.link === null).length
  const missingPhysicians = data.physicians.filter((p) => p.isPhysician && p.usageStatus === 'active' && p.link === null).length
  const missing = [missingDepartments > 0 ? `診療科が${missingDepartments}件` : '', missingPhysicians > 0 ? `医師が${missingPhysicians}件` : ''].filter(Boolean)

  const locked = sending || loading || edit !== null || failed !== null

  const start = (target: Target) => {
    pending.current = null
    setMessage(null)
    setReturnTo(null)
    setEdit({ kind: target.kind, id: target.id, name: target.name, link: target.link, code: '', reason: '', codeError: null, reasonError: null })
  }
  const cancel = () => {
    if (edit === null) return
    pending.current = null
    setReturnTo(`${edit.kind}:${edit.id}`)
    setEdit(null)
    setMessage(null)
  }

  const notice = (on: MappingKind) =>
    message !== null &&
    message.on === on && (
      <div ref={messageRef} tabIndex={-1} className={styles.message}>
        <Notice kind={message.kind}>
          {message.lines.map((line) => (
            <span key={line} className={shared.block}>
              {line}
            </span>
          ))}
        </Notice>
      </div>
    )

  const codeCell = (target: Target, emphasized: boolean) =>
    target.link === null ? <StateLabel kind={emphasized ? 'unconfirmed' : 'plain'}>対応なし</StateLabel> : target.link.code

  const button = (target: Target) =>
    !(edit?.kind === target.kind && edit.id === target.id) && (
      <Button
        ref={(el) => {
          const key = `${target.kind}:${target.id}`
          if (el === null) openButtons.current.delete(key)
          else openButtons.current.set(key, el)
        }}
        disabled={locked}
        aria-label={`「${target.name}」を${target.link === null ? '対応づける' : '変える'}`}
        onClick={() => start(target)}
      >
        {target.link === null ? '対応づける' : '変える'}
      </Button>
    )

  const editRow = (target: Target) =>
    edit !== null &&
    edit.kind === target.kind &&
    edit.id === target.id && (
      <tr key={`${target.id}-edit`}>
        <td colSpan={4}>
          <EditForm
            edit={edit}
            stale={failed !== null}
            sending={sending}
            loading={loading}
            notice={notice(edit.kind)}
            codeRef={codeRef}
            reasonRef={reasonRef}
            onChange={setEdit}
            onSavePress={guardPress}
            onSubmit={(request) => void run(request, edit.name)}
            onCancel={cancel}
            onReload={() => void reload()}
          />
        </td>
      </tr>
    )

  const table = (kind: MappingKind, head: readonly [string, string], rows: readonly { target: Target; name: ReactNode; state: ReactNode; emphasized: boolean; editable: boolean }[]) => (
    <table className={shared.table}>
      <thead>
        <tr>
          <th scope="col" className={styles.nameColumn}>
            {head[0]}
          </th>
          <th scope="col" className={styles.stateColumn}>
            {head[1]}
          </th>
          <th scope="col">{words[kind].label}</th>
          <th scope="col" className={styles.actionColumn}>
            操作
          </th>
        </tr>
      </thead>
      <tbody>
        {rows.map((row) => [
          <tr key={row.target.id}>
            <th scope="row">{row.name}</th>
            <td>{row.state}</td>
            <td>{codeCell(row.target, row.emphasized)}</td>
            <td>{row.editable && button(row.target)}</td>
          </tr>,
          editRow(row.target),
        ])}
      </tbody>
    </table>
  )

  const targets = targetsOf(data)
  const targetOf = (kind: MappingKind, id: string) => targets.find((t) => t.kind === kind && t.id === id)!

  return (
    <>
      {failed !== null ? (
        <Notice kind="error">
          <span className={shared.line}>
            <span>
              {failed === 'forbidden' ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。' : '診療科と医師の対応を読み込めませんでした（対応がないのではありません）。'}
              {`下は、古い表示です（${readAt} 時点）。読み直せるまで、対応づけや保存はできません。`}
            </span>
            <Button busy={loading} busyText="読み込んでいます…" onClick={() => void reload()}>
              もう一度読み込む
            </Button>
          </span>
        </Notice>
      ) : (
        missing.length > 0 && <Notice kind="warning">{`対応のない${missing.join('、')}あります。対応づけるまで、その受付は会計連携で送れません。`}</Notice>
      )}
      <Panel title="診療科の対応" headingRef={headingRef} variant="card" actions={<span className={shared.sub}>受付の診療科を、レセコンのどの診療科コードで送るか</span>}>
        <div className={shared.gap}>
          {edit?.kind !== 'department' && notice('department')}
          {table(
            'department',
            ['診療科', '状態'],
            data.departments.map((d) => ({
              target: targetOf('department', d.departmentId),
              name: d.name,
              state: <StateLabel kind={d.active ? 'plain' : 'voided'}>{d.active ? '使う' : '使わない'}</StateLabel>,
              emphasized: d.active,
              editable: true,
            })),
          )}
        </div>
      </Panel>
      <Panel title="医師の対応" variant="card" actions={<span className={shared.sub}>担当医を、レセコンのどの医師コードで送るか</span>}>
        <div className={shared.gap}>
          {edit?.kind !== 'physician' && notice('physician')}
          {data.physicians.length === 0 ? (
            <p>医師の職種を持つ職員がいません。「職員の管理」で職員を確かめてください。</p>
          ) : (
            table(
              'physician',
              ['医師', '利用'],
              data.physicians.map((p) => ({
                target: targetOf('physician', p.staffId),
                name: `${p.displayName}（利用者ID ${p.userId}）`,
                state: (
                  <>
                    {usageText(p.usageStatus)}
                    {!p.isPhysician && <span className={shared.block}>医師の職種なし</span>}
                  </>
                ),
                emphasized: p.isPhysician && p.usageStatus === 'active',
                editable: p.isPhysician,
              })),
            )
          )}
        </div>
      </Panel>
    </>
  )
}

/** 行の下に開く欄。保存すると何が起きるかを、欄の下に出す。 */
function EditForm({ edit, stale, sending, loading, notice, codeRef, reasonRef, onChange, onSavePress, onSubmit, onCancel, onReload }: {
  edit: Edit
  /** 今の対応を読み直せていない。前に読んだコードを今のコードとして出さず、保存を止める（UI-6-11）。 */
  stale: boolean
  sending: boolean
  loading: boolean
  notice: ReactNode
  codeRef: React.RefObject<HTMLInputElement | null>
  reasonRef: React.RefObject<HTMLInputElement | null>
  onChange: (edit: Edit) => void
  onSavePress: (e: MouseEvent) => void
  onSubmit: (request: LinkRequest) => void
  onCancel: () => void
  onReload: () => void
}) {
  const { kind, link, name } = edit
  const word = words[kind]
  const groupRef = useRef<HTMLDivElement>(null)
  const actionsRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    codeRef.current?.focus()
  }, [codeRef])
  const code = edit.code.trim()
  const reason = edit.reason.trim()
  const codeError = edit.codeError ?? (code !== '' && !validCode(kind, code) ? shapeText(kind) : null)
  const reasonError = edit.reasonError ?? (reason.length > REASON_MAX ? `${REASON_MAX}文字までで入れてください（今は${reason.length}文字）。` : null)
  const cannot = stale
    ? '今のコードを読み込めるまで保存できません。'
    : code === ''
      ? 'コードを入れると押せます。'
      : link !== null && reason === ''
        ? '変える理由を入れると押せます。'
        : codeError !== null || reasonError !== null
          ? '欄の誤りを直すと押せます。'
          : null
  const warn = !stale && code !== '' && codeError === null && code !== link?.code
  // 欄・注意・［保存する］が一緒に見えるように送る
  useLayoutEffect(() => {
    groupRef.current?.scrollIntoView?.({ block: 'nearest' })
    actionsRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [warn, link])
  const submit = (e: FormEvent) => {
    e.preventDefault()
    if (cannot !== null || sending || loading) return
    onSubmit({ kind, id: edit.id, code, reason: link === null ? null : reason, expectedReceiptCode: link?.code ?? null })
  }
  return (
    <div ref={groupRef} role="group" aria-label={`「${name}」の対応`} className={shared.edit}>
      <form noValidate onSubmit={submit}>
        {stale ? <p>今のコード：読み込めていません</p> : link !== null && <p>{`今のコード：${link.code}`}</p>}
        <div className={styles.fields}>
          <TextField
            ref={codeRef} label={word.label} autoComplete="off" fill value={edit.code} readOnly={sending} error={codeError}
            hint={`半角の英数字1〜${word.max}文字。レセコンに登録してあるコードを、先頭の0も含めてそのまま入れます`}
            onChange={(e) => onChange({ ...edit, code: e.target.value, codeError: null })}
          />
          {link !== null && (
            <TextField
              ref={reasonRef} className={styles.reason} label={`変える理由*（${REASON_MAX}文字まで）`} autoComplete="off" fill value={edit.reason} readOnly={sending} error={reasonError}
              onChange={(e) => onChange({ ...edit, reason: e.target.value, reasonError: null })}
            />
          )}
        </div>
        {warn && (
          <Notice kind="warning">
            {link === null
              ? `「${name}」の受付を、${word.label}「${code}」で送ります。レセコンで、このコードが同じ${word.noun}であることを確かめてください。`
              : `これから送る受付は、新しいコード「${code}」で送ります（前は「${link.code}」）。もう送った受付の内容は変わりません。送り直しには、前のコードで送るものがあります。`}
          </Notice>
        )}
        {notice}
        <div ref={actionsRef} className={shared.line}>
          <Button type="submit" variant="primary" disabled={cannot !== null || sending || loading} busy={sending} busyText="保存しています…" onClick={onSavePress}>
            保存する
          </Button>
          <Button disabled={sending} onClick={onCancel}>
            やめる
          </Button>
          {stale && (
            <Button busy={loading} busyText="読み込んでいます…" onClick={onReload}>
              もう一度読み込む
            </Button>
          )}
          {cannot !== null && <span className={shared.sub}>{cannot}</span>}
          {!stale && link !== null && <span className={shared.sub}>{`最後の変更：${formatDateTime(link.linkedAt)}　${staffName(link.linkedBy)}`}</span>}
        </div>
      </form>
    </div>
  )
}
