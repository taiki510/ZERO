// 診療科の設定（管理者。#1635）。形は測定の項目の設定（records/MeasurementItemsScreen.tsx）と同じ。患者の情報は読まない・出さない。
// 守ること：名前を変える前に、過去の受付と予約も新しい名前で出ることを見せ、呼び方だけの直しかを確かめる／使う診療科を1つは残す／
// 直している欄の版は欄と一緒にしか新しくしない／応答が分からない・先に変えられたときは、読み直した今の内容だけで伝える。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState, type FormEvent, type MouseEvent, type ReactNode, type RefObject } from 'react'
import { staffName } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { hasInvisible } from '../questionnaires/itemSettings'
import { noPermission } from '../questionnaires/text'
import shared from '../records/measurementItems.module.css'
import { Button, formatDateTime, formatTime, Notice, Panel, SelectField, StateLabel, TextField, ZeroLook, type NoticeKind } from '../ui'
import {
  changeOf, createDepartment, isTouched, nameError, nextOrder, orderError, parseOrder, readDepartments, rebase, renamed, sameAs, sameNameText, startEdit, updateDepartment,
  type Department, type DepartmentChange, type Edit, type NewDepartment, type Outcome,
} from './departmentSettings'
import styles from './departmentSettings.module.css'

type Message = { readonly kind: NoticeKind; readonly lines: readonly string[] }
/** 操作の結果でフォーカスを移す先（押したボタンは、結果で消えるか押せなくなる。UI-7-6）。 */
type FocusTo = { readonly to: 'message' | 'addName' } | { readonly to: 'row'; readonly departmentId: string }
/** requestId は、足せたと分かるまで替えない（送り直しで2つにしない）。order の null は、始めの値のまま。 */
type Addition = { readonly name: string; readonly order: string | null; readonly requestId: string }
/** 送った操作。結果が分からないときに、読み直した一覧と照らす。 */
type Work = { readonly departmentId: string; readonly sent: DepartmentChange }

/** 先に変えられて欄の中身を替えた後、マウス・指の押しを受けるまでの長さ（ミリ秒。替わった内容を見る前の2度押しを受けない）。 */
const replacedGuardMs = 1000
const newAddition = (): Addition => ({ name: '', order: null, requestId: crypto.randomUUID() })
const now = () => formatTime(Date.now())
const resendText = 'もう一度送って確かめる'
const reloadText = '［もう一度読み込む］を押して確かめてください。'
const noActiveText = '使う診療科がありません。受付も予約も作れません。'
const lastActiveText = '使う診療科がなくなると、受付も予約も作れません。先に、ほかの診療科を足すか「使う」に戻してください。'
const linkText = '会計連携で送るには、レセコンの診療科コードの対応づけが要ります。'

type Props = {
  readonly canUpdate: boolean
  /** 保存していない入力の文。なければ null。 */
  readonly onDirtyChange: (dirty: string | null) => void
}

export function DepartmentSettingsScreen({ canUpdate, onDirtyChange }: Props) {
  const env = useContext(PatientsEnvContext)
  const [departments, setDepartments] = useState<readonly Department[] | null>(null)
  const [readAt, setReadAt] = useState('')
  const [failed, setFailed] = useState<'forbidden' | 'other' | null>(null)
  const [loading, setLoading] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const [focusOn, setFocusOn] = useState<FocusTo | null>(null)
  const [edit, setEdit] = useState<Edit | null>(null)
  const [addition, setAddition] = useState<Addition>(newAddition)
  const [additionChecked, setAdditionChecked] = useState(false)
  /** サーバーが「同じ名前がある」と断った名前（名前を書き換えたら出さない）。 */
  const [refusedName, setRefusedName] = useState<string | null>(null)
  /** 足せたか分からない要求の本文。分かるまで欄を読むだけにし、これをそのまま送り直す。 */
  const [unknownAdd, setUnknownAdd] = useState<NewDepartment | null>(null)
  const [sending, setSending] = useState<'edit' | 'add' | null>(null)
  /** 送った内容はもう保存されている（読み直しを待っている間）。保存していない入力に数えない。 */
  const [settled, setSettled] = useState<'edit' | 'add' | null>(null)
  const alive = useRef(false)
  const inFlight = useRef(false)
  const readNumber = useRef(0)
  /** 読み直しもできなかった保存。［もう一度読み込む］で読めたら、今の内容と照らす。 */
  const pending = useRef<Work | null>(null)
  /** 応答を待った後に見る、今の入力。 */
  const typed = useRef(edit)
  useLayoutEffect(() => {
    typed.current = edit
  })
  const replacedAt = useRef<number | null>(null)
  /** 押したときにフォーカスがあった所。待つ間に職員がほかへ移っていたら、フォーカスを奪わない。 */
  const pressed = useRef<Element | null>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const titleRef = useRef<HTMLHeadingElement>(null)
  const changeButtons = useRef(new Map<string, HTMLButtonElement>())
  const addNameRef = useRef<HTMLInputElement>(null)

  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  useEffect(() => {
    if (focusOn === null) return
    const free = () => document.activeElement === null || document.activeElement === document.body
    if (!free() && document.activeElement !== pressed.current) return
    ;(focusOn.to === 'row' ? changeButtons.current.get(focusOn.departmentId) : focusOn.to === 'addName' ? addNameRef.current : null)?.focus()
    if (free() || document.activeElement === pressed.current) (messageRef.current ?? titleRef.current)?.focus()
  }, [focusOn])

  /** 一覧を読む。読めなければ null（前に読めた一覧は残す）。後から始めた読みがあれば、応答を使わない。直している欄には触らない。 */
  const load = useCallback(async (): Promise<readonly Department[] | null> => {
    const mine = ++readNumber.current
    setLoading(true)
    const r = await readDepartments()
    if (!alive.current || readNumber.current !== mine) return null
    setLoading(false)
    if (r.kind === 'ok') {
      setDepartments(r.value)
      setReadAt(now())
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

  const say = (kind: NoticeKind, lines: readonly string[], focus: FocusTo = { to: 'message' }) => {
    setMessage({ kind, lines })
    setFocusOn(focus)
  }
  const clearAddition = () => {
    setAddition(newAddition())
    setAdditionChecked(false)
    setRefusedName(null)
    setUnknownAdd(null)
  }

  // ---- 保存 ----

  /** 保存が断られた・結果が分からないときに、読み直した今の内容と照らして伝える。 */
  const settleEdit = (work: Work, list: readonly Department[], unknown: boolean, type: string) => {
    const current = typed.current
    if (current === null) return setMessage(null)
    const found = list.find((d) => d.departmentId === work.departmentId)
    if (found === undefined) {
      setEdit(null)
      return say('error', [`「${current.base.name}」は、一覧にありません。直していた欄を閉じました。`])
    }
    const row: FocusTo = { to: 'row', departmentId: found.departmentId }
    if (found.revision === current.base.revision) {
      if (type === 'department-name-exists') return say('error', ['保存していません。同じ名前の診療科があります。'])
      if (type === 'department-last-active') return say('error', ['保存していません。', lastActiveText])
      return say('warning', [`${unknown ? '保存できたか、確かめられませんでした。診療科を読み直したところ、まだ変わっていません。' : '保存していません。'}入力は残っています。もう一度保存するときは、［保存する］を押してください。`])
    }
    if (sameAs(found, work.sent) && sameAs(found, changeOf(current))) {
      setEdit(null)
      return unknown
        ? say('done', [`「${found.name}」は、入力した内容になっています（${now()}）。`], row)
        : say('info', [`「${found.name}」は、開いた後に変更されていました。今の内容は、あなたの入力と同じです。もう一度保存しなくてかまいません。`], row)
    }
    const next = rebase(current, found)
    if (!isTouched(next)) {
      setEdit(null)
      return say('info', [`「${found.name}」は、開いた後に変更されていました。今の内容は、あなたの入力と同じです。もう一度保存しなくてかまいません。`], row)
    }
    replacedAt.current = performance.now()
    setEdit(next)
    say('warning', [
      unknown
        ? `保存できたか、確かめられませんでした。「${found.name}」は、開いた後に変更されていて、今の内容はあなたの入力と違います。入力は残っています。今の内容と見比べて、直すときは、［保存する］を押してください。`
        : 'この診療科は、開いた後に変更されていました。まだ保存していません。あなたの入力は残っています。今の内容と見比べて、もう一度［保存する］を押してください。',
    ])
  }

  /** 読み直して照らす。読めなければ、分かるまで言い切らない。 */
  const checkEdit = async (work: Work, unknown: boolean, type: string, first: readonly string[] = []) => {
    const list = await load()
    if (!alive.current) return
    if (list !== null) return settleEdit(work, list, unknown, type)
    pending.current = work
    say(first.length > 0 ? 'error' : 'warning', [...first, `保存できたか、確かめられませんでした。入力は残っています。${reloadText}`])
  }

  /** 送る前の共通の準備。1度に1つだけ。 */
  const begin = (kind: 'edit' | 'add') => {
    inFlight.current = true
    pending.current = null
    pressed.current = document.activeElement
    setMessage(null)
    setSending(kind)
  }
  const end = () => {
    if (!alive.current) return
    inFlight.current = false
    setSending(null)
    setSettled(null)
  }
  const refusedByServer = (r: Outcome<unknown>) => {
    if (r.kind === 'unauthorized') env.onUnauthorized()
    if (r.kind === 'forbidden') env.onForbidden()
  }

  const runEdit = async (work: Work) => {
    if (inFlight.current) return
    begin('edit')
    const r = await updateDepartment(work.departmentId, work.sent)
    if (!alive.current) return
    refusedByServer(r)
    if (r.kind === 'ok') {
      setSettled('edit')
      await load()
      if (!alive.current) return
      setEdit(null)
      say('done', [`「${work.sent.name}」を保存しました（${now()}）。`], { to: 'row', departmentId: work.departmentId })
    } else if (r.kind === 'unknown') await checkEdit(work, true, '')
    else if (r.kind === 'forbidden') say('error', [noPermission, '保存していません。'])
    else if (r.kind === 'refused') {
      if (r.status === 404 || r.status === 409) await checkEdit(work, false, r.type)
      else say('error', ['保存していません。入力は残っています。入力を確かめて、もう一度［保存する］を押してください。'])
    }
    end()
  }

  const runAdd = async (body: NewDepartment, again: boolean) => {
    if (inFlight.current) return
    begin('add')
    const r = await createDepartment(body)
    if (!alive.current) return
    refusedByServer(r)
    if (r.kind === 'ok') {
      setSettled('add')
      await load()
      if (!alive.current) return
      clearAddition()
      say('done', [`「${body.name}」を足しました（${now()}）。受付と予約で選べます。${linkText}`], { to: 'row', departmentId: r.value })
    } else if (r.kind === 'unknown' || (again && r.kind !== 'unauthorized' && !(r.kind === 'refused' && r.status === 409))) {
      // 前に送った要求が届いたかもしれないので、分かるまで同じ本文で送り直す
      setUnknownAdd(body)
      say('warning', [...(r.kind === 'forbidden' ? [noPermission] : []), `「${body.name}」を足せたか、確かめられませんでした。［${resendText}］を押してください。二重には足しません。`])
    } else if (r.kind === 'forbidden') say('error', [noPermission, '足していません。'])
    else if (r.kind === 'refused') {
      setUnknownAdd(null)
      if (r.type === 'department-name-exists') {
        setRefusedName(body.name)
        setAdditionChecked(true)
        await load()
        if (alive.current) setFocusOn({ to: 'addName' })
      } else if (r.type === 'department-request-conflict') {
        setAddition((a) => ({ ...a, requestId: crypto.randomUUID() }))
        await load()
        if (alive.current) say('warning', ['前に送った診療科は足されていて、その後に変わっています。上の表を確かめてください。'])
      } else say('error', ['足していません。入力は残っています。入力を確かめて、もう一度［診療科を足す］を押してください。'])
    }
    end()
  }

  const reloadList = async () => {
    if (inFlight.current) return
    pressed.current = document.activeElement
    const list = await load()
    if (!alive.current) return
    if (list === null) return setFocusOn({ to: 'message' })
    const p = pending.current
    pending.current = null
    if (p !== null) return settleEdit(p, list, true, '')
    setMessage(null)
    setFocusOn({ to: 'message' })
  }

  // ---- 操作 ----

  const all = departments ?? []
  const start = (department: Department) => {
    pending.current = null
    replacedAt.current = null
    setMessage(null)
    setEdit(startEdit(department))
  }
  const cancel = (departmentId: string) => {
    pending.current = null
    pressed.current = document.activeElement
    setEdit(null)
    setMessage(null)
    setFocusOn({ to: 'row', departmentId })
  }
  const editRenamed = edit !== null && renamed(edit)
  const editNameError = edit !== null && editRenamed ? nameError(edit.name, all, edit.base.departmentId) : null
  const editOrderError = edit !== null && parseOrder(edit.order) === null ? orderError : null
  const stateError = edit !== null && edit.base.active && !edit.active && !all.some((d) => d.active && d.departmentId !== edit.base.departmentId) ? lastActiveText : null
  const canSave = edit !== null && isTouched(edit) && editNameError === null && editOrderError === null && stateError === null && (!editRenamed || edit.agreed) && sending === null && failed === null && !loading
  const save = (e: FormEvent) => {
    e.preventDefault()
    if (edit === null || !canSave) return
    void runEdit({ departmentId: edit.base.departmentId, sent: changeOf(edit) })
  }
  /** ［保存する］の押しを受けてよいか。clicks は click の detail（キーボードは0）。受けなかった押しからも数え直す。 */
  const guardPress = (e: MouseEvent) => {
    if (e.detail === 0 || replacedAt.current === null) return
    const at = performance.now()
    if (e.detail === 1 && at - replacedAt.current >= replacedGuardMs) return
    replacedAt.current = at
    e.preventDefault()
  }

  const additionTouched = addition.name !== '' || addition.order !== null
  const additionOrder = addition.order ?? String(nextOrder(all))
  const additionNameError = nameError(addition.name, all, null) ?? (refusedName !== null && refusedName === addition.name.trim() ? sameNameText : null)
  const add = (e: FormEvent) => {
    e.preventDefault()
    if (edit !== null || sending !== null || failed !== null || loading) return
    if (unknownAdd !== null) return void runAdd(unknownAdd, true)
    if (!additionTouched) return
    setAdditionChecked(true)
    const displayOrder = parseOrder(additionOrder)
    if (additionNameError !== null || displayOrder === null) return addNameRef.current?.focus()
    void runAdd({ requestId: addition.requestId, name: addition.name.trim(), displayOrder }, false)
  }

  const written = [...(edit !== null && isTouched(edit) && settled !== 'edit' ? [edit.base.name] : []), ...(additionTouched && settled !== 'add' ? [addition.name.trim() || '足す診療科'] : [])]
  const dirty = written.length === 0 ? null : `${unknownAdd === null ? '' : `「${unknownAdd.name}」を足せたか、まだ分かっていません（［${resendText}］を押すと分かります）。`}「${written.join('」と「')}」に、保存していない入力があります。`
  useLayoutEffect(() => onDirtyChange(dirty), [onDirtyChange, dirty])
  useLayoutEffect(() => () => onDirtyChange(null), [onDirtyChange])

  // ---- 表示 ----

  const locked = sending !== null || edit !== null || failed !== null || loading || unknownAdd !== null
  const row = (department: Department): ReactNode => {
    const editing = edit !== null && edit.base.departmentId === department.departmentId
    return [
      <tr key={department.departmentId}>
        <td className={shared.orderCell}>{department.displayOrder}</td>
        <th scope="row">{department.name}</th>
        <td>
          <StateLabel kind={department.active ? 'plain' : 'voided'}>{department.active ? '使う' : '使わない'}</StateLabel>
        </td>
        {canUpdate && (
          <td>
            {!editing && (
              <Button
                ref={(el) => {
                  if (el === null) changeButtons.current.delete(department.departmentId)
                  else changeButtons.current.set(department.departmentId, el)
                }}
                disabled={locked}
                onClick={() => start(department)}
              >
                変える
              </Button>
            )}
          </td>
        )}
      </tr>,
      editing && (
        <tr key={`${department.departmentId}-edit`}>
          <td colSpan={4}>
            <EditForm
              edit={edit} nameError={editNameError} orderError={editOrderError} stateError={stateError} stale={failed !== null} message={message} busy={sending !== null} canSave={canSave}
              onChange={setEdit} onSubmit={save} onSavePress={guardPress} onCancel={() => cancel(department.departmentId)}
            />
          </td>
        </tr>
      ),
    ]
  }

  const noticeArea = (message !== null || failed !== null) && (
    <div ref={messageRef} tabIndex={-1} className={shared.notices}>
      {message !== null && (
        <Notice kind={message.kind}>
          {message.lines.map((line) => (
            <span key={line} className={shared.block}>
              {line}
            </span>
          ))}
        </Notice>
      )}
      {failed !== null && (
        <Notice kind="error">
          <span className={shared.line}>
            <span>
              {failed === 'forbidden' ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。' : '診療科を読み込めませんでした（診療科がないのではありません）。'}
              {departments !== null && `下は、古い表示です（${readAt} 時点）。読み直せるまで、変える・足す・保存する操作はできません。`}
            </span>
            <Button busy={loading} busyText="読み込んでいます…" onClick={() => void reloadList()}>
              もう一度読み込む
            </Button>
          </span>
        </Notice>
      )}
    </div>
  )
  return (
    <ZeroLook>
      <section aria-labelledby="department-settings-title" className={shared.screen}>
        <div className={shared.head}>
          <h1 ref={titleRef} tabIndex={-1} id="department-settings-title" className={shared.title}>
            診療科の設定
          </h1>
        </div>
        {noticeArea}
        <div className={shared.scroll}>
          {departments === null && failed === null && (
            <p role="status" className={shared.message}>
              診療科を読み込んでいます…
            </p>
          )}
          {departments !== null && (
            <div className={shared.panels}>
              <Panel title="診療科" variant="card" actions={<span className={shared.sub}>受付と予約の画面に、この順で出ます。</span>}>
                <div className={shared.gap}>
                  {departments.length === 0 ? (
                    <p>診療科がありません。足すまで、受付も予約も作れません。</p>
                  ) : (
                    <>
                      {!departments.some((d) => d.active) && <Notice kind="warning">{noActiveText}</Notice>}
                      <table className={shared.table}>
                        <thead>
                          <tr>
                            <th scope="col" className={shared.orderCell}>
                              並び順
                            </th>
                            <th scope="col" className={styles.nameColumn}>
                              名前
                            </th>
                            <th scope="col" className={styles.stateColumn}>
                              状態
                            </th>
                            {canUpdate && <th scope="col">操作</th>}
                          </tr>
                        </thead>
                        <tbody>{departments.map(row)}</tbody>
                      </table>
                      <p className={shared.sub}>診療科は消せません。使わなくなったら「使わない」にします。</p>
                    </>
                  )}
                </div>
              </Panel>
              {canUpdate && (
                <Panel title="診療科を足す" variant="card">
                  <div className={shared.gap}>
                    <form className={styles.addFields} noValidate onSubmit={add}>
                      <TextField
                        ref={addNameRef} label="名前" hint={`40文字まで。例：内科`} fill className={shared.wide} value={addition.name} readOnly={sending !== null || unknownAdd !== null}
                        error={additionChecked || hasInvisible(addition.name) || refusedName !== null ? additionNameError : null}
                        onChange={(e) => setAddition({ ...addition, name: e.target.value })}
                      />
                      <TextField
                        label="並び順" hint="0〜9999。小さい数が上" inputMode="numeric" autoComplete="off" fill className={shared.wide} value={additionOrder} readOnly={sending !== null || unknownAdd !== null}
                        error={additionChecked && parseOrder(additionOrder) === null ? orderError : null}
                        onChange={(e) => setAddition({ ...addition, order: e.target.value })}
                      />
                      <div className={shared.addButton}>
                        <Button
                          type="submit" variant="primary" busy={sending === 'add'} busyText={unknownAdd === null ? '足しています…' : '確かめています…'}
                          disabled={!additionTouched || edit !== null || sending !== null || failed !== null || loading}
                          disabledReason={edit !== null && additionTouched ? '直している診療科を保存するか、やめると押せます。' : undefined}
                        >
                          {unknownAdd === null ? '診療科を足す' : resendText}
                        </Button>
                      </div>
                    </form>
                    <p className={shared.sub}>足した診療科の受付は、レセコンの診療科コードを対応づけるまで、会計連携で送れません。対応づけは「会計連携の設定」でします。</p>
                  </div>
                </Panel>
              )}
              {!canUpdate && <p>変えられるのは、設定を変える権限のある管理者です。</p>}
            </div>
          )}
        </div>
      </section>
    </ZeroLook>
  )
}

/** 行の下に開く、直す欄。保存すると何が起きるかを、欄の下に出す。 */
function EditForm({ edit, nameError, orderError, stateError, stale, message, busy, canSave, onChange, onSubmit, onSavePress, onCancel }: {
  edit: Edit
  nameError: string | null
  orderError: string | null
  stateError: string | null
  /** 今の内容を読み直せていない。前に読んだ値を、今の値として出さない（UI-6-11）。 */
  stale: boolean
  /** 出ている知らせ（替わったら、［保存する］が見えるように送り直す）。 */
  message: Message | null
  busy: boolean
  canSave: boolean
  onChange: (edit: Edit) => void
  onSubmit: (e: FormEvent) => void
  onSavePress: (e: MouseEvent) => void
  onCancel: () => void
}) {
  const { base } = edit
  const groupRef = useRef<HTMLDivElement>(null)
  const actionsRef: RefObject<HTMLDivElement | null> = useRef<HTMLDivElement>(null)
  const nameRef = useRef<HTMLInputElement>(null)
  useEffect(() => {
    nameRef.current?.focus()
  }, [])
  const showRename = renamed(edit) && nameError === null
  const stopsUsing = base.active && !edit.active && stateError === null
  // 欄・知らせ・［保存する］が一緒に見えるように送る。入りきらないときは［保存する］までを見せる
  const shown = [showRename, stopsUsing, nameError, orderError, stateError, String(stale)].join('|')
  useLayoutEffect(() => {
    groupRef.current?.scrollIntoView?.({ block: 'nearest' })
    actionsRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [shown, base, message])
  const kept = (text: string) => (stale || edit.compare) && <p className={shared.saved}>{`今保存されている内容：${stale ? '読み込めていません' : text}`}</p>
  const last = base.lastChange
  return (
    <div ref={groupRef} role="group" aria-label={`「${base.name}」を変える`} className={shared.edit}>
      <form noValidate onSubmit={onSubmit}>
        <div className={styles.fields}>
          <div>
            <TextField ref={nameRef} label="名前" autoComplete="off" fill className={shared.wide} value={edit.name} readOnly={busy} error={nameError} onChange={(e) => onChange({ ...edit, name: e.target.value, agreed: false })} />
            {kept(base.name)}
          </div>
          <div>
            <TextField label="並び順" inputMode="numeric" autoComplete="off" fill className={shared.wide} value={edit.order} readOnly={busy} error={orderError} onChange={(e) => onChange({ ...edit, order: e.target.value })} />
            {kept(String(base.displayOrder))}
          </div>
          <div>
            <SelectField label="状態" value={edit.active ? 'on' : 'off'} disabled={busy} error={stateError} onChange={(e) => onChange({ ...edit, active: e.target.value === 'on' })}>
              <option value="on">使う</option>
              <option value="off">使わない</option>
            </SelectField>
            {kept(base.active ? '使う' : '使わない')}
          </div>
        </div>
        {(showRename || stopsUsing) && (
          <Notice kind="warning">
            {showRename && (
              <>
                <span className={shared.block}>{`名前を「${base.name}」から「${edit.name.trim()}」に変えます。`}</span>
                <span className={shared.block}>
                  <strong>今までの受付と予約も、新しい名前で出ます。</strong>レセコンへ送る診療科コードは変わりません。
                </span>
                <span className={shared.block}>別の診療科にするときは、名前を変えずに、この診療科を「使わない」にして、新しい診療科を足してください。</span>
                <label className={styles.check}>
                  <input type="checkbox" checked={edit.agreed} disabled={busy} onChange={(e) => onChange({ ...edit, agreed: e.target.checked })} />
                  同じ診療科で、呼び方だけを直す
                </label>
              </>
            )}
            {stopsUsing && (
              <>
                <span className={shared.block}>{`これから作る受付と予約で、「${base.name}」を選べなくなります（レセコンの受付から受け付けるときも同じです）。`}</span>
                <span className={shared.block}>今までの受付と予約は消えません。取ってある予約を受け付けるときは、ほかの診療科を選びます。「使う」に戻せます。</span>
              </>
            )}
          </Notice>
        )}
        <div ref={actionsRef} className={shared.line}>
          <Button type="submit" variant="primary" disabled={!canSave} busy={busy} busyText="保存しています…" onClick={onSavePress}>
            保存する
          </Button>
          <Button disabled={busy} onClick={onCancel}>
            やめる
          </Button>
          {showRename && !edit.agreed && <span className={shared.sub}>上の欄にチェックを入れると［保存する］を押せます。</span>}
          {!stale && last !== null && (
            <span className={shared.sub}>{`最後の変更：${formatDateTime(last.changedAt)}　${staffName(last.changedBy)}${last.previousName === null ? '' : `　前の名前：${last.previousName}`}`}</span>
          )}
        </div>
      </form>
    </div>
  )
}
