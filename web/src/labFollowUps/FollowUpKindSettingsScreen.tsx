// 検査結果への対応の設定（対応の種類。管理者。#1670）。形は診療科の設定（reception/DepartmentSettingsScreen.tsx）と同じ。患者の情報は読まない・出さない。
// 守ること：名前を変える前に、今までの指示と対応の記録も新しい名前で出ることを見せ、呼び方だけの直しかを確かめる／
// 直している欄の「変える前の値」は欄と一緒にしか新しくしない／応答が分からない・先に変えられたときは、読み直した今の内容だけで伝える。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState, type FormEvent, type MouseEvent, type ReactNode, type RefObject } from 'react'
import { PatientsEnvContext } from '../patients/env'
import { hasInvisible } from '../questionnaires/itemSettings'
import { noPermission } from '../questionnaires/text'
import shared from '../records/measurementItems.module.css'
import { Button, formatTime, Notice, Panel, SelectField, StateLabel, TextField, ZeroLook, type NoticeKind } from '../ui'
import {
  changeOf, createKind, howError, hows, howText, isTouched, nameError, newCode, nextOrder, orderError, orderTouched, parseOrder, readKinds, rebase, renamed, sameValues, startEdit, updateKind,
  type Edit, type Kind, type KindChange, type NewKind, type Outcome,
} from './kindSettings'
import styles from './kindSettings.module.css'

type Message = { readonly kind: NoticeKind; readonly lines: readonly string[] }
/** 操作の結果でフォーカスを移す先（押したボタンは、結果で消えるか押せなくなる。UI-7-6）。 */
type FocusTo = { readonly to: 'message' | 'addName' } | { readonly to: 'row'; readonly kindId: string }
/** code は、足せたと分かるまで替えない（送り直しで2つにしない）。order の null は、始めの値のまま。 */
type Addition = { readonly name: string; readonly how: string; readonly order: string | null; readonly code: string }
/** 送った操作。結果が分からないときに、読み直した一覧と照らす。 */
type Work = { readonly kindId: string; readonly sent: KindChange }
/** サーバーが断った欄の文と、そのとき送った値（書き換えたら出さない）。 */
type Refused = { readonly name?: { readonly value: string; readonly text: string }; readonly order?: { readonly value: number; readonly text: string } }

/** 先に変えられて欄の中身を替えた後、マウス・指の押しを受けるまでの長さ（ミリ秒。替わった内容を見る前の2度押しを受けない）。 */
const replacedGuardMs = 1000
const newAddition = (): Addition => ({ name: '', how: '', order: null, code: newCode() })
const now = () => formatTime(Date.now())
const addText = '対応の種類を足す'
const resendText = 'もう一度送って確かめる'
const reloadText = '［もう一度読み込む］を押して確かめてください。'
const noActiveText = '使う対応の種類がありません。医師は検査結果への対応を指示できません。'
const codeTaken = 'lab-followup-kind-code-taken'

const refusedOf = (errors: Record<string, string>, sent: { name: string; displayOrder: number }): Refused => ({
  ...(errors.name === undefined ? {} : { name: { value: sent.name, text: errors.name } }),
  ...(errors.displayOrder === undefined ? {} : { order: { value: sent.displayOrder, text: errors.displayOrder } }),
})

type Props = {
  readonly canUpdate: boolean
  /** 保存していない入力の文。なければ null。 */
  readonly onDirtyChange: (dirty: string | null) => void
}

export function FollowUpKindSettingsScreen({ canUpdate, onDirtyChange }: Props) {
  const env = useContext(PatientsEnvContext)
  const [kinds, setKinds] = useState<readonly Kind[] | null>(null)
  const [readAt, setReadAt] = useState('')
  const [failed, setFailed] = useState<'forbidden' | 'other' | null>(null)
  const [loading, setLoading] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const [focusOn, setFocusOn] = useState<FocusTo | null>(null)
  const [edit, setEdit] = useState<Edit | null>(null)
  const [editRefused, setEditRefused] = useState<Refused>({})
  const [addition, setAddition] = useState<Addition>(newAddition)
  const [additionChecked, setAdditionChecked] = useState(false)
  const [additionRefused, setAdditionRefused] = useState<Refused>({})
  /** 足せたか分からない要求の本文。分かるまで欄を読むだけにし、これをそのまま送り直す。 */
  const [unknownAdd, setUnknownAdd] = useState<NewKind | null>(null)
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
    ;(focusOn.to === 'row' ? changeButtons.current.get(focusOn.kindId) : focusOn.to === 'addName' ? addNameRef.current : null)?.focus()
    if (free() || document.activeElement === pressed.current) (messageRef.current ?? titleRef.current)?.focus()
  }, [focusOn])

  /** 一覧を読む。読めなければ null（前に読めた一覧は残す）。後から始めた読みがあれば、応答を使わない。直している欄には触らない。 */
  const load = useCallback(async (): Promise<readonly Kind[] | null> => {
    const mine = ++readNumber.current
    setLoading(true)
    const r = await readKinds()
    if (!alive.current || readNumber.current !== mine) return null
    setLoading(false)
    if (r.kind === 'ok') {
      setKinds(r.value)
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
    setAdditionRefused({})
    setUnknownAdd(null)
  }

  // ---- 保存 ----

  /** 保存が断られた・結果が分からないときに、読み直した今の内容と照らして伝える。 */
  const settleEdit = (work: Work, list: readonly Kind[], unknown: boolean) => {
    const current = typed.current
    if (current === null) return setMessage(null)
    const found = list.find((k) => k.kindId === work.kindId)
    if (found === undefined) {
      setEdit(null)
      return say('error', [`「${current.base.name}」は、一覧にありません。直していた欄を閉じました。`])
    }
    const row: FocusTo = { to: 'row', kindId: found.kindId }
    const sameAsInput = `「${found.name}」は、開いた後に変更されていました。今の内容は、あなたの入力と同じです。もう一度保存しなくてかまいません。`
    if (sameValues(found, current.base)) {
      return say('warning', [`${unknown ? '保存できたか、確かめられませんでした。対応の種類を読み直したところ、まだ変わっていません。' : '保存していません。'}入力は残っています。もう一度保存するときは、［保存する］を押してください。`])
    }
    if (sameValues(found, work.sent) && sameValues(found, changeOf(current))) {
      setEdit(null)
      return unknown ? say('done', [`「${found.name}」は、入力した内容になっています（${now()}）。`], row) : say('info', [sameAsInput], row)
    }
    const next = rebase(current, found)
    if (!isTouched(next)) {
      setEdit(null)
      return say('info', [sameAsInput], row)
    }
    replacedAt.current = performance.now()
    setEdit(next)
    say('warning', [
      unknown
        ? `保存できたか、確かめられませんでした。「${found.name}」は、開いた後に変更されていて、今の内容はあなたの入力と違います。入力は残っています。今の内容と見比べて、直すときは、［保存する］を押してください。`
        : 'この種類は、開いた後に変更されていました。まだ保存していません。あなたの入力は残っています。今の内容と見比べて、もう一度［保存する］を押してください。',
    ])
  }

  /** 読み直して照らす。読めなければ、分かるまで言い切らない。 */
  const checkEdit = async (work: Work, unknown: boolean) => {
    const list = await load()
    if (!alive.current) return
    if (list !== null) return settleEdit(work, list, unknown)
    pending.current = work
    say('warning', [`保存できたか、確かめられませんでした。入力は残っています。${reloadText}`])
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
    setEditRefused({})
    const r = await updateKind(work.kindId, work.sent)
    if (!alive.current) return
    refusedByServer(r)
    if (r.kind === 'ok') {
      setSettled('edit')
      await load()
      if (!alive.current) return
      setEdit(null)
      say('done', [`「${work.sent.name}」を保存しました（${now()}）。`], { to: 'row', kindId: work.kindId })
    } else if (r.kind === 'unknown') await checkEdit(work, true)
    else if (r.kind === 'forbidden') say('error', [noPermission, '保存していません。'])
    else if (r.kind === 'refused') {
      if (r.status === 404 || r.status === 409) await checkEdit(work, false)
      else {
        const refused = refusedOf(r.errors, work.sent)
        setEditRefused(refused)
        say('error', [refused.name === undefined && refused.order === undefined ? '保存していません。入力は残っています。入力を確かめて、もう一度［保存する］を押してください。' : '保存していません。入力は残っています。'])
      }
    }
    end()
  }

  /** 足せた（と分かった）ときの後始末。 */
  const added = (body: NewKind, kindId: string) => {
    clearAddition()
    say('done', [`「${body.name}」（${howText(body.handling, body.assigneeRole)}）を足しました（${now()}）。医師が対応を指示するときに選べます。`], { to: 'row', kindId })
  }
  const stillUnknown = (body: NewKind, first: readonly string[] = []) => {
    // 前に送った要求が届いたかもしれないので、分かるまで同じ本文で送り直す
    setUnknownAdd(body)
    say('warning', [...first, `「${body.name}」を足せたか、確かめられませんでした。［${resendText}］を押してください。二重には足しません。`])
  }

  const runAdd = async (body: NewKind, again: boolean) => {
    if (inFlight.current) return
    begin('add')
    setAdditionRefused({})
    const r = await createKind(body)
    if (!alive.current) return
    refusedByServer(r)
    if (r.kind === 'ok') {
      setSettled('add')
      await load()
      if (!alive.current) return
      added(body, r.value)
    } else if (r.kind === 'refused' && r.status === 409 && r.type === codeTaken) {
      if (!again) {
        setAddition((a) => ({ ...a, code: newCode() }))
        say('error', [`足していません。入力は残っています。もう一度［${addText}］を押してください。`])
      } else {
        // 前の送信が届いていた。読み直して、その符号の行を照らす
        const list = await load()
        if (!alive.current) return
        const found = list?.find((k) => k.code === body.code)
        if (found === undefined) stillUnknown(body)
        else if (sameValues(found, body) && found.handling === body.handling && found.assigneeRole === body.assigneeRole) added(body, found.kindId)
        else {
          setUnknownAdd(null)
          setAddition((a) => ({ ...a, code: newCode() }))
          say('warning', ['前に送った種類は足されていて、その後に変わっています。上の表を確かめてください。'])
        }
      }
    } else if (r.kind === 'unknown' || (again && r.kind !== 'unauthorized')) stillUnknown(body, r.kind === 'forbidden' ? [noPermission] : [])
    else if (r.kind === 'forbidden') say('error', [noPermission, '足していません。'])
    else if (r.kind === 'refused') {
      const refused = refusedOf(r.errors, body)
      setAdditionRefused(refused)
      say('error', [refused.name === undefined && refused.order === undefined ? `足していません。入力は残っています。入力を確かめて、もう一度［${addText}］を押してください。` : '足していません。入力は残っています。'])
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
    if (p !== null) return settleEdit(p, list, true)
    setMessage(null)
    setFocusOn({ to: 'message' })
  }

  // ---- 操作 ----

  const all = kinds ?? []
  const start = (kind: Kind) => {
    pending.current = null
    replacedAt.current = null
    setMessage(null)
    setEditRefused({})
    setEdit(startEdit(kind))
  }
  const cancel = (kindId: string) => {
    pending.current = null
    pressed.current = document.activeElement
    setEdit(null)
    setMessage(null)
    setFocusOn({ to: 'row', kindId })
  }
  const editRenamed = edit !== null && renamed(edit)
  // 2人が同時に足して同じ名前が2つあっても、名前を触らない変更（「使わない」にする など）は止めない
  const editNameError = edit === null || !editRenamed ? null : (nameError(edit.name, all, edit.base.kindId) ?? (editRefused.name?.value === edit.name.trim() ? editRefused.name.text : null))
  const editOrderError =
    edit === null ? null : orderTouched(edit) && parseOrder(edit.order) === null ? orderError : editRefused.order !== undefined && editRefused.order.value === changeOf(edit).displayOrder ? editRefused.order.text : null
  const canSave = edit !== null && isTouched(edit) && editNameError === null && editOrderError === null && (!editRenamed || edit.agreed) && sending === null && failed === null && !loading
  const save = (e: FormEvent) => {
    e.preventDefault()
    if (edit === null || !canSave) return
    void runEdit({ kindId: edit.base.kindId, sent: changeOf(edit) })
  }
  /** ［保存する］の押しを受けてよいか。clicks は click の detail（キーボードは0）。受けなかった押しからも数え直す。 */
  const guardPress = (e: MouseEvent) => {
    if (e.detail === 0 || replacedAt.current === null) return
    const at = performance.now()
    if (e.detail === 1 && at - replacedAt.current >= replacedGuardMs) return
    replacedAt.current = at
    e.preventDefault()
  }

  const additionTouched = addition.name !== '' || addition.how !== '' || addition.order !== null
  const additionOrder = addition.order ?? String(nextOrder(all))
  const additionNameError = nameError(addition.name, all, null) ?? (additionRefused.name?.value === addition.name.trim() ? additionRefused.name.text : null)
  const additionOrderError =
    parseOrder(additionOrder) === null ? orderError : additionRefused.order?.value === parseOrder(additionOrder) ? additionRefused.order.text : null
  const chosen = hows.find((h) => h.value === addition.how)
  const add = (e: FormEvent) => {
    e.preventDefault()
    if (edit !== null || sending !== null || failed !== null || loading) return
    if (unknownAdd !== null) return void runAdd(unknownAdd, true)
    if (!additionTouched) return
    setAdditionChecked(true)
    const displayOrder = parseOrder(additionOrder)
    if (nameError(addition.name, all, null) !== null || chosen === undefined || displayOrder === null) return addNameRef.current?.focus()
    const { handling, assigneeRole } = chosen
    void runAdd({ requestId: crypto.randomUUID(), code: addition.code, name: addition.name.trim(), handling, assigneeRole, active: true, displayOrder }, false)
  }

  const written = [...(edit !== null && isTouched(edit) && settled !== 'edit' ? [edit.base.name] : []), ...(additionTouched && settled !== 'add' ? [addition.name.trim() || '足す対応の種類'] : [])]
  const dirty = written.length === 0 ? null : `${unknownAdd === null ? '' : `「${unknownAdd.name}」を足せたか、まだ分かっていません（［${resendText}］を押すと分かります）。`}「${written.join('」と「')}」に、保存していない入力があります。`
  useLayoutEffect(() => onDirtyChange(dirty), [onDirtyChange, dirty])
  useLayoutEffect(() => () => onDirtyChange(null), [onDirtyChange])

  // ---- 表示 ----

  const locked = sending !== null || edit !== null || failed !== null || loading || unknownAdd !== null
  const row = (kind: Kind): ReactNode => {
    const editing = edit !== null && edit.base.kindId === kind.kindId
    return [
      <tr key={kind.kindId}>
        <td className={shared.orderCell}>{kind.displayOrder}</td>
        <th scope="row">{kind.name}</th>
        <td>{howText(kind.handling, kind.assigneeRole)}</td>
        <td>
          <StateLabel kind={kind.active ? 'plain' : 'voided'}>{kind.active ? '使う' : '使わない'}</StateLabel>
        </td>
        {canUpdate && (
          <td>
            {!editing && (
              <Button
                ref={(el) => {
                  if (el === null) changeButtons.current.delete(kind.kindId)
                  else changeButtons.current.set(kind.kindId, el)
                }}
                disabled={locked}
                onClick={() => start(kind)}
              >
                変える
              </Button>
            )}
          </td>
        )}
      </tr>,
      editing && (
        <tr key={`${kind.kindId}-edit`}>
          <td colSpan={5}>
            <EditForm
              edit={edit} lastActive={!all.some((k) => k.active && k.kindId !== kind.kindId)} nameError={editNameError} orderError={editOrderError} stale={failed !== null} message={message} busy={sending !== null} canSave={canSave}
              onChange={setEdit} onSubmit={save} onSavePress={guardPress} onCancel={() => cancel(kind.kindId)}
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
              {failed === 'forbidden' ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。' : '対応の種類を読み込めませんでした（登録がないのではありません）。'}
              {kinds !== null && `下は、古い表示です（${readAt} 時点）。読み直せるまで、変える・足す・保存する操作はできません。`}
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
      <section aria-labelledby="followup-kind-settings-title" className={shared.screen}>
        <div className={shared.head}>
          <h1 ref={titleRef} tabIndex={-1} id="followup-kind-settings-title" className={shared.title}>
            検査結果への対応の設定
          </h1>
        </div>
        {noticeArea}
        <div className={shared.scroll}>
          {kinds === null && failed === null && (
            <p role="status" className={shared.message}>
              対応の種類を読み込んでいます…
            </p>
          )}
          {kinds !== null && (
            <div className={shared.panels}>
              <Panel title="対応の種類" variant="card" actions={<span className={shared.sub}>医師が対応を指示するとき、この順で出ます。</span>}>
                <div className={shared.gap}>
                  {kinds.length === 0 ? (
                    <p>対応の種類が登録されていません。登録するまで、医師は検査結果への対応を指示できません。</p>
                  ) : (
                    <>
                      {!kinds.some((k) => k.active) && <Notice kind="warning">{noActiveText}</Notice>}
                      <table className={shared.table}>
                        <thead>
                          <tr>
                            <th scope="col" className={shared.orderCell}>
                              並び順
                            </th>
                            <th scope="col" className={styles.nameColumn}>
                              名前
                            </th>
                            <th scope="col" className={styles.howColumn}>
                              対応のしかた
                            </th>
                            <th scope="col" className={styles.stateColumn}>
                              状態
                            </th>
                            {canUpdate && <th scope="col">操作</th>}
                          </tr>
                        </thead>
                        <tbody>{kinds.map(row)}</tbody>
                      </table>
                      <p className={shared.sub}>対応の種類は消せません。使わなくなったら「使わない」にします。</p>
                    </>
                  )}
                </div>
              </Panel>
              {canUpdate && (
                <Panel title={addText} variant="card">
                  <div className={shared.gap}>
                    <form className={styles.addFields} noValidate onSubmit={add}>
                      <TextField
                        ref={addNameRef} label="名前" hint="30文字まで。例：受診時に説明" autoComplete="off" fill className={shared.wide} value={addition.name} readOnly={sending !== null || unknownAdd !== null}
                        error={additionChecked || hasInvisible(addition.name) || additionRefused.name !== undefined ? additionNameError : null}
                        onChange={(e) => setAddition({ ...addition, name: e.target.value })}
                      />
                      <SelectField
                        label="対応のしかた" value={addition.how} disabled={sending !== null || unknownAdd !== null}
                        error={additionChecked && chosen === undefined ? howError : null}
                        onChange={(e) => setAddition({ ...addition, how: e.target.value })}
                      >
                        <option value="">選んでください</option>
                        {hows.map((h) => (
                          <option key={h.value} value={h.value}>
                            {h.label}
                          </option>
                        ))}
                      </SelectField>
                      <TextField
                        label="並び順" hint="1〜9999。小さい数が上" inputMode="numeric" autoComplete="off" fill className={shared.wide} value={additionOrder} readOnly={sending !== null || unknownAdd !== null}
                        error={additionChecked || additionRefused.order !== undefined ? additionOrderError : null}
                        onChange={(e) => setAddition({ ...addition, order: e.target.value })}
                      />
                      <div className={shared.addButton}>
                        <Button
                          type="submit" variant="primary" busy={sending === 'add'} busyText={unknownAdd === null ? '足しています…' : '確かめています…'}
                          disabled={!additionTouched || edit !== null || sending !== null || failed !== null || loading}
                          disabledReason={edit !== null && additionTouched ? '直している種類を保存するか、やめると押せます。' : undefined}
                        >
                          {unknownAdd === null ? addText : resendText}
                        </Button>
                      </div>
                    </form>
                    <p className={shared.sub}>
                      <strong>対応のしかたは、足した後は変えられません。</strong>違っていたら、その種類を「使わない」にして、足し直してください。
                    </p>
                  </div>
                </Panel>
              )}
              {!canUpdate && <p>登録と変更は、設定を変える権限のある管理者が行います。</p>}
            </div>
          )}
        </div>
      </section>
    </ZeroLook>
  )
}

/** 行の下に開く、直す欄。保存すると何が起きるかを、欄の下に出す。 */
function EditForm({ edit, lastActive, nameError, orderError, stale, message, busy, canSave, onChange, onSubmit, onSavePress, onCancel }: {
  edit: Edit
  /** この種類のほかに、使う種類がない。 */
  lastActive: boolean
  nameError: string | null
  orderError: string | null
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
  const stopsUsing = base.active && !edit.active
  // 欄・知らせ・［保存する］が一緒に見えるように送る。入りきらないときは［保存する］までを見せる
  const shown = [showRename, stopsUsing, nameError, orderError, String(stale)].join('|')
  useLayoutEffect(() => {
    groupRef.current?.scrollIntoView?.({ block: 'nearest' })
    actionsRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [shown, base, message])
  const kept = (text: string) => (stale || edit.compare) && <p className={shared.saved}>{`今保存されている内容：${stale ? '読み込めていません' : text}`}</p>
  return (
    <div ref={groupRef} role="group" aria-label={`「${base.name}」を変える`} className={shared.edit}>
      <form noValidate onSubmit={onSubmit}>
        <p>{`対応のしかた：${howText(base.handling, base.assigneeRole)}（変えられません）`}</p>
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
            <SelectField label="状態" value={edit.active ? 'on' : 'off'} disabled={busy} onChange={(e) => onChange({ ...edit, active: e.target.value === 'on' })}>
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
                  <strong>今までの指示と対応の記録も、新しい名前で出ます。</strong>対応のしかたは変わりません。
                </span>
                <span className={shared.block}>別の対応にするときは、名前を変えずに、この種類を「使わない」にして、新しい種類を足してください。</span>
                <label className={styles.check}>
                  <input type="checkbox" checked={edit.agreed} disabled={busy} onChange={(e) => onChange({ ...edit, agreed: e.target.checked })} />
                  同じ対応で、呼び方だけを直す
                </label>
              </>
            )}
            {stopsUsing && (
              <>
                <span className={shared.block}>{`これから出す指示で、「${base.name}」を選べなくなります。`}</span>
                <span className={shared.block}>今までの指示は消えません。対応待ちの指示は、そのまま対応を記録できます。「使う」に戻せます。</span>
                {lastActive && (
                  <span className={shared.block}>
                    <strong>使う種類がなくなり、医師は検査結果への対応を指示できなくなります。</strong>
                  </span>
                )}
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
        </div>
      </form>
    </div>
  )
}
