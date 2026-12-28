// 文書の渡し方の設定（管理者。docs/specs/documents.md 7.3・20.12・29節）。REQ-332。
// 守ること：窓口で手渡しに［使わない］を出さない（渡し方がなくなると交付を記録できない。HZ-592）／名前を変える欄を出さない（過去の交付の記録の意味が変わる）／
// 応答が分からないときに、足した・変えたと言い切らない。
import { useCallback, useEffect, useLayoutEffect, useRef, useState, type FormEvent } from 'react'
import { takesPress } from '../patients/pressGuard'
import { noPermission } from '../questionnaires/text'
import { Button, Panel, StateLabel, Table, TextField, type Column } from '../ui'
import { addMethod, changeMethod, fetchSettingMethods, outcomeOf, type NewMethod, type SettingMethod } from './settingsApi'
import { useAlive, useDenied, useResultFocus } from './settingsHooks'
import { Messages, type Message, type ReadFailure } from './settingsParts'
import { nameError } from './templateDraft'
import styles from './documentSettings.module.css'

const inPerson = 'in_person'
const comparable = (label: string) => label.normalize('NFKC').trim()

export function HandoverMethodsPanel({ canUpdate, onDirtyChange }: { canUpdate: boolean; onDirtyChange: (dirty: boolean) => void }) {
  const [methods, setMethods] = useState<readonly SettingMethod[] | null>(null)
  const [failure, setFailure] = useState<ReadFailure | null>(null)
  const [reading, setReading] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const [name, setName] = useState('')
  const [checked, setChecked] = useState(false)
  /** 送っている操作（渡し方の ID か、足す）。 */
  const [sending, setSending] = useState<string | null>(null)
  /** 足せたか分からない要求。分かるまで欄を読むだけにし、これをそのまま送り直す（二重に足さない）。 */
  const [unknown, setUnknown] = useState<NewMethod | null>(null)
  const alive = useAlive()
  const focus = useResultFocus()
  const denied = useDenied()
  const inFlight = useRef(false)
  const readNumber = useRef(0)
  const replacedAt = useRef<number | null>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const nameRef = useRef<HTMLInputElement>(null)
  const buttons = useRef(new Map<string, HTMLButtonElement>())

  const load = useCallback(async (): Promise<readonly SettingMethod[] | null> => {
    const mine = ++readNumber.current
    setReading(true)
    const r = await outcomeOf(fetchSettingMethods())
    if (!alive.current || readNumber.current !== mine) return null
    setReading(false)
    if (r.kind === 'ok') {
      setMethods(r.value)
      setFailure(null)
      return r.value
    }
    denied(r)
    setFailure(r.kind === 'forbidden' ? 'forbidden' : 'other')
    return null
  }, [alive, denied])
  useEffect(() => {
    void (async () => {
      await load()
    })()
  }, [load])

  const say = (kind: Message['kind'], lines: readonly string[], get: () => HTMLElement | null | undefined = () => messageRef.current) => {
    replacedAt.current = performance.now()
    setMessage({ kind, lines })
    focus.move(get)
  }
  const start = (what: string) => {
    if (inFlight.current) return false
    inFlight.current = true
    focus.mark()
    setMessage(null)
    setSending(what)
    return true
  }
  const finish = () => {
    inFlight.current = false
    setSending(null)
  }

  const change = async (m: SettingMethod, active: boolean) => {
    if (!start(m.methodId)) return
    const r = await outcomeOf(changeMethod(m.methodId, active))
    if (!alive.current) return
    const list = r.kind === 'unauthorized' ? null : await load()
    if (!alive.current) return
    const now = list?.find((x) => x.methodId === m.methodId)
    const button = () => buttons.current.get(m.methodId) ?? messageRef.current
    const state = active ? '使っている' : '使わない'
    if (r.kind === 'ok') say('done', [active ? `「${m.label}」を、また使えるようにしました。` : `「${m.label}」を、使わないようにしました。前の交付の記録は変わりません。`], button)
    else if (r.kind === 'forbidden') {
      denied(r)
      say('error', [noPermission])
    } else if (denied(r)) setMessage(null)
    else if (now?.active === active) say('info', [`「${m.label}」は、今「${state}」になっています。`], button)
    else if (r.kind === 'unknown') say('warning', [`「${m.label}」を変えられたか、確かめられませんでした。`, now === undefined ? '［読み直す］を押して、今の状態を確かめてください。' : `読み直したところ、まだ「${now.active ? '使っている' : '使わない'}」です。変えるときは、もう一度押してください。`], button)
    else say('error', [`「${m.label}」は変えていません。一覧を読み直しました。今の状態を確かめてください。`], button)
    finish()
  }

  const all = methods ?? []
  const error = nameError(name, '渡し方の名前') ?? (all.some((m) => comparable(m.label) === comparable(name)) ? '同じ名前の渡し方があります。使わないものは［また使う］で戻せます。別の名前にするか、足さないでください。' : null)
  const add = async (e: FormEvent) => {
    e.preventDefault()
    if (inFlight.current || failure !== null) return
    if (unknown === null && error !== null) {
      setChecked(true)
      nameRef.current?.focus()
      return
    }
    const body = unknown ?? { requestId: crypto.randomUUID(), label: name.trim(), displayOrder: Math.min(9999, Math.max(0, ...all.map((m) => m.displayOrder)) + 10) }
    if (!start('add')) return
    const r = await outcomeOf(addMethod(body))
    if (!alive.current) return
    if (r.kind === 'ok') {
      setUnknown(null)
      setName('')
      setChecked(false)
      await load()
      if (!alive.current) return
      say('done', [`「${body.label}」を足しました。交付を記録する窓で、すぐに選べます。`])
    } else if (r.kind === 'unknown' || (unknown !== null && r.kind === 'refused')) {
      // 送り直しが手前で断られても、前の送信は届いているかもしれない
      setUnknown(body)
      say('warning', [`「${body.label}」を足せたか、確かめられませんでした。［もう一度送って確かめる］を押してください。二重には足しません。`])
    } else if (r.kind === 'forbidden') {
      denied(r)
      say('error', [noPermission, ...(unknown === null ? ['渡し方は増えていません。入力は残っています。'] : ['前に送った分が足されたかは、まだ分かりません。'])])
    } else if (!denied(r)) say('error', ['渡し方は増えていません。入力は残っています。名前を確かめて、もう一度押してください。'])
    finish()
  }

  const dirty = name.trim() !== '' || unknown !== null
  useLayoutEffect(() => onDirtyChange(dirty), [onDirtyChange, dirty])

  const usable = canUpdate && failure === null
  const columns: readonly Column<SettingMethod>[] = [
    { key: 'label', header: '渡し方', cell: (m) => <span className={styles.block}>{m.label}</span> },
    { key: 'state', header: '状態', noWrap: true, cell: (m) => <StateLabel kind={m.active ? 'plain' : 'voided'}>{m.active ? '使っている' : '使わない'}</StateLabel> },
    ...(usable
      ? [{
          key: 'act', header: '操作', noWrap: true,
          cell: (m: SettingMethod) =>
            m.active && m.code === inPerson ? (
              <span className={styles.sub}>いつも使います（渡し方がなくならないように）</span>
            ) : (
              <Button
                ref={(el) => {
                  if (el === null) buttons.current.delete(m.methodId)
                  else buttons.current.set(m.methodId, el)
                }}
                variant="quiet" disabled={sending !== null || reading} busy={sending === m.methodId} busyText="変えています…"
                onClick={(e) => {
                  if (takesPress(replacedAt, e.detail)) void change(m, !m.active)
                }}
              >
                {m.active ? '使わない' : 'また使う'}
              </Button>
            ),
        }]
      : []),
  ]
  return (
    <Panel title="渡し方" variant="card" headingRef={headingRef}>
      <div className={styles.gap}>
        <Messages
          ref={messageRef} message={message} failure={failure} what="渡し方" reading={reading}
          onRead={() => {
            focus.mark()
            setMessage(null)
            void load().then(() => alive.current && focus.move(() => messageRef.current ?? headingRef.current))
          }}
        />
        {methods === null && failure === null && <p role="status">渡し方を読み込んでいます…</p>}
        {methods !== null && <Table caption="渡し方の一覧" captionHidden columns={columns} rows={methods} rowKey={(m) => m.methodId} rowLabel={(m) => m.label} emptyText="渡し方がありません。" />}
        {usable && methods !== null && (
          <form noValidate className={styles.addLine} onSubmit={(e) => void add(e)}>
            <TextField
              ref={nameRef} label="渡し方の名前" fill className={styles.wide} hint="60文字まで。足した後は、名前を変えられません（前の交付の記録に、この名前で出るため）。" value={name} readOnly={sending !== null || unknown !== null}
              error={checked ? error : null} onChange={(e) => setName(e.target.value)}
            />
            <div className={styles.addButton}>
              <Button
                type="submit" disabled={sending !== null || reading} busy={sending === 'add'} busyText={unknown === null ? '足しています…' : '確かめています…'}
                onClick={(e) => {
                  if (!takesPress(replacedAt, e.detail)) e.preventDefault()
                }}
              >
                {unknown === null ? '渡し方を足す' : 'もう一度送って確かめる'}
              </Button>
            </div>
          </form>
        )}
      </div>
    </Panel>
  )
}
