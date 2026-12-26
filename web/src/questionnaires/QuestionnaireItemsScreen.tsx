// 問診の項目の設定（画面QS。管理者。docs/specs/questionnaire-intake.md 17.19。見本 design/mocks/qs-*.html）。REQ-102 の2。
// 患者の情報は読まない・出さない。項目の名前は、書き写した申告の「問い」なので、意味を変えずに直すことと、標準の4つの名前を変えないことを画面で守る（QS-a・QS-b）。
// 応答が分からない・先に変えられたときは、一覧を読み直し、今の内容だけで伝える（itemSettings.ts の findEdit）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState, type FormEvent, type ReactNode, type RefObject } from 'react'
import { PatientsEnvContext } from '../patients/env'
import { Button, Notice, Panel, SelectField, StateLabel, TextField, ZeroLook, type NoticeKind } from '../ui'
import { formatTime } from '../ui/format'
import { addStandardItems, createItem, readItemSettings, standardOrder, updateItem, type ItemContent, type ItemSetting, type NewItem, type Outcome, type StandardKind } from './api'
import {
  activeText, alwaysUsed, contentOf, findEdit, hasInvisible, hasStandardName, kindText, looksStandard, nameError, nameMax, nextOrder, nowText, orderError, parseOrder, standardCode, standardItems, startEdit, touchedFields, type Edit,
} from './itemSettings'
import styles from './questionnaireItems.module.css'
import { noPermission, standardNames } from './text'

type Message = { readonly kind: NoticeKind; readonly lines: readonly string[]; /** ［もう一度読み込む］を添える。 */ readonly reload?: boolean }
type Addition = { readonly name: string; readonly kind: 'text' | 'presence' | ''; /** null は、始めの値のまま（一覧から決める）。 */ readonly order: string | null; /** 項目の符号。足せたと分かるまで替えない（送り直しで二重に足さない）。 */ readonly code: string }
/** 送った操作。結果が分からないときに、読み直した一覧と照らす。 */
type Work =
  | { readonly kind: 'edit'; readonly itemId: string; readonly sent: ItemContent }
  | { readonly kind: 'row'; readonly itemId: string; readonly standard: StandardKind; readonly want: 'use' | 'rename' }
  | { readonly kind: 'add'; readonly body: NewItem }
  | { readonly kind: 'standard'; readonly standard: StandardKind }
  | { readonly kind: 'all' }

const isField = (e: Element | null) => e instanceof HTMLInputElement || e instanceof HTMLSelectElement
const isTouched = (a: Addition) => a.name !== '' || a.kind !== '' || a.order !== null
const newAddition = (): Addition => ({ name: '', kind: '', order: null, code: `item_${crypto.randomUUID().replaceAll('-', '')}` })
const now = () => formatTime(Date.now())
const keyOf = (w: Work) => (w.kind === 'edit' ? `edit:${w.itemId}` : w.kind === 'row' ? `row:${w.itemId}:${w.want}` : w.kind === 'standard' ? `standard:${w.standard}` : w.kind)
const conflictText = '同じ種類の項目が、先に足されたか、使うに戻されています。何も変えていません。'
const hintText = 'アレルギーと服用中の薬は、標準の項目に書き写します。'

export function QuestionnaireItemsScreen({ canUpdate, onDirtyChange }: { canUpdate: boolean; onDirtyChange: (dirty: boolean) => void }) {
  const env = useContext(PatientsEnvContext)
  const [items, setItems] = useState<readonly ItemSetting[] | null>(null)
  const [failed, setFailed] = useState<'forbidden' | 'other' | null>(null)
  const [loading, setLoading] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const [edit, setEdit] = useState<Edit | null>(null)
  const [editChecked, setEditChecked] = useState(false)
  const [addition, setAddition] = useState<Addition>(newAddition)
  const [additionChecked, setAdditionChecked] = useState(false)
  const [sending, setSending] = useState<string | null>(null)
  /** 送った内容はもう保存されている（読み直しを待っている間）。離れても失われないので、保存していない入力に数えない。 */
  const [settled, setSettled] = useState<Work['kind'] | null>(null)
  const alive = useRef(false)
  const inFlight = useRef(false)
  const readNumber = useRef(0)
  /** 前に送った結果が分からない操作（keyOf）。送り直しが断られても、前の要求が済んでいることがあるので「していない」と言い切らない。 */
  const uncertain = useRef<string | null>(null)
  /** 読み直しもできなかった操作。［もう一度読み込む］で読めたら、今の内容と照らす。 */
  const pending = useRef<{ work: Work; unknown: boolean } | null>(null)
  /** 応答を待った後に見る、今の入力。読み直せない間も欄は書けるので、押したときの入力で完了を決めたり、書いた文字を戻したりしない。 */
  const typed = useRef({ edit, addition })
  useLayoutEffect(() => {
    typed.current = { edit, addition }
  })
  const screenRef = useRef<HTMLElement>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  /** ［もう一度読み込む］を待つ間に、職員が欄へ移っていた。打っている途中なので、知らせへフォーカスを移さない。 */
  const keepWriting = useRef(false)
  const nameRef = useRef<HTMLInputElement>(null)
  const orderRef = useRef<HTMLInputElement>(null)
  const kindRef = useRef<HTMLSelectElement>(null)

  useEffect(() => {
    alive.current = true
    return () => {
      alive.current = false
    }
  }, [])
  // 知らせへフォーカスを移す（押したボタンは、結果で消えるか押せなくなる。UI-7-6）。待つ間に画面の外（帯1・左の列）へ移っていたら奪わない
  useEffect(() => {
    // 印は、知らせがないときも下ろす（残すと、次の操作の知らせへフォーカスが移らない）
    const active = document.activeElement
    const writing = keepWriting.current && isField(active)
    keepWriting.current = false
    if (message === null) return
    if (writing) return
    if (active === null || active === document.body || screenRef.current?.contains(active) === true) messageRef.current?.focus()
  }, [message])

  /** 一覧を読む。読めなければ null（前に読めた一覧は残す）。後から始めた読みがあれば、応答を使わない。 */
  const load = useCallback(async (): Promise<readonly ItemSetting[] | null> => {
    const mine = ++readNumber.current
    setLoading(true)
    const r = await readItemSettings()
    if (!alive.current || readNumber.current !== mine) return null
    setLoading(false)
    if (r.kind === 'ok') {
      setItems(r.value)
      setFailed(null)
      return r.value
    }
    if (r.kind === 'unauthorized') env.onUnauthorized()
    const forbidden = r.kind === 'problem' && r.status === 403
    if (forbidden) env.onForbidden()
    setFailed(forbidden ? 'forbidden' : 'other')
    return null
  }, [env])
  useEffect(() => {
    void (async () => {
      await load()
    })()
  }, [load])

  const say = (kind: NoticeKind, ...lines: string[]) => setMessage({ kind, lines })
  const closeEdit = () => {
    setEdit(null)
    setEditChecked(false)
  }
  const clearAddition = () => {
    setAddition(newAddition())
    setAdditionChecked(false)
  }

  /**
   * 断られた・結果が分からない操作を、読み直した今の一覧と照らして伝える。
   * unknown：送った要求が届いたか分からない（送り直しを含む）。conflict：409 questionnaire-item-conflict。
   */
  const settle = (work: Work, list: readonly ItemSetting[], unknown: boolean, conflict = false) => {
    const { edit, addition } = typed.current
    if (work.kind === 'add') {
      const made = list.find((i) => i.code === work.body.code)
      if (made === undefined) {
        // 符号だけがぶつかった：次は別の符号で送る
        if (conflict) setAddition((a) => ({ ...a, code: newAddition().code }))
        return unknown && !conflict ? say('warning', 'まだ足されていません。入力は残っています。もう一度［項目を足す］を押してください。') : say('error', '足していません。入力は残っています。もう一度［項目を足す］を押してください。')
      }
      uncertain.current = null
      const { body } = work
      // 送った後に、足す欄を直していないか（全部消したのは、直したうちに数えない）
      const asSent = !isTouched(addition) || (addition.name.trim() === body.name && addition.kind === body.kind && (addition.order === null || parseOrder(addition.order) === body.displayOrder))
      if (asSent && made.name === body.name && made.kind === body.kind && made.displayOrder === body.displayOrder) {
        clearAddition()
        return say('done', `「${made.name}」を足しました（${now()}）。`)
      }
      // 結果が分からない間に入力を直していた：足されているのは、前に押したときの内容
      setAddition((a) => ({ ...a, code: newAddition().code }))
      return say('warning', `「${made.name}」は、前に押したときの内容で足されています。今の入力は足していません。直すときは、その行の［変える］を押してください。別の項目として足すときだけ、もう一度［項目を足す］を押してください。`)
    }
    if (work.kind === 'all' || work.kind === 'standard') {
      const there = work.kind === 'all' ? list.length > 0 : list.some((i) => i.active && i.standardKind === work.standard)
      if (there) uncertain.current = null
      if (conflict && !unknown) return say('warning', conflictText)
      if (there) return say('info', work.kind === 'all' ? '標準の項目は、今、足されています。もう一度押さなくてかまいません。' : `「${standardNames[work.standard]}」は、今「使う」です。もう一度押さなくてかまいません。`)
      const button = work.kind === 'all' ? '標準の4つの項目を足す' : '足す'
      return say('warning', `まだ足されていません。もう一度［${button}］を押してください。`)
    }
    const item = list.find((i) => i.itemId === work.itemId)
    if (work.kind === 'row') {
      const name = standardNames[work.standard]
      if (item !== undefined && hasStandardName(item) && (work.want === 'rename' || item.active)) {
        uncertain.current = null
        return say('info', work.want === 'use' ? `「${name}」は、今「使う」です。もう一度押さなくてかまいません。` : `「${name}」は、今、標準の名前です。もう一度押さなくてかまいません。`)
      }
      if (conflict) return say('warning', conflictText)
      return say('warning', `${unknown ? `「${name}」を変えられたか、確かめられませんでした。` : `「${name}」は、開いた後に変更されていました。`}今の行を見て、操作を選び直してください。`)
    }
    if (edit === null) {
      keepWriting.current = false
      return setMessage(null)
    }
    if (item === undefined) {
      closeEdit()
      return say('error', `「${edit.base.name}」は、一覧にありません。直していた欄を閉じました。`)
    }
    const found = findEdit(edit, work.sent, item, unknown)
    if (found.kind === 'unchanged') {
      // 元の内容に戻してあれば［保存する］は押せないので、頼まない
      const next = touchedFields(edit).length === 0 ? '' : '入力は残っています。もう一度［保存する］を押してください。'
      return say('warning', `${unknown ? '保存できたか、確かめられませんでした。項目を読み直したところ、まだ変わっていません。' : '保存していません。'}${next}`)
    }
    // revision が進んだので、前の要求が遅れて届いても 409 になり、二重に変わらない
    uncertain.current = null
    if (found.kind === 'changed' || found.kind === 'sentOnly') {
      setEdit(found.edit)
      if (found.kind === 'sentOnly') return say('warning', `「${item.name}」は、前に押したときの内容で保存されています。今の入力は保存していません。今の内容と見比べて、保存するときは、もう一度［保存する］を押してください。`)
      return say('warning', 'この項目は、開いた後に変更されていました。まだ保存していません。あなたの入力は残っています。今の内容と見比べて、もう一度［保存する］を押してください。')
    }
    closeEdit()
    if (found.kind === 'saved') return say('done', `「${item.name}」は、入力した内容になっています。`)
    if (found.kind === 'renamed' && item.standardKind !== null) return say('warning', `「${standardNames[item.standardKind]}」は、開いた後に名前が変更されていました。今の状態は「${activeText(item.active)}」です。先に［標準の名前に戻す］を押してください。`)
    say('info', `「${item.name}」は、開いた後に変更されていました。今の内容は、あなたの入力と同じです。もう一度保存しなくてかまいません。`, nowText(item))
  }

  /** 送る。1度に1つだけ。通ったら読み直してから、完了を知らせる。 */
  const run = async <T,>(work: Work, request: () => Promise<Outcome<T>>, done: (value: T) => Message) => {
    if (inFlight.current) return
    inFlight.current = true
    const again = uncertain.current === keyOf(work)
    pending.current = null
    setMessage(null)
    setSending(keyOf(work))
    const r = await request()
    if (!alive.current) return
    const reload = async (unknown: boolean, conflict = false) => {
      const list = await load()
      if (!alive.current) return
      if (list !== null) return settle(work, list, unknown, conflict)
      pending.current = { work, unknown }
      const what = work.kind === 'edit' ? '保存できたか、確かめられませんでした。入力は残っています。' : work.kind === 'row' ? `「${standardNames[work.standard]}」を変えられたか、確かめられませんでした。` : `足せたか、確かめられませんでした。${work.kind === 'add' ? '入力は残っています。' : ''}`
      say('warning', `${what}［もう一度読み込む］を押して確かめてください。`)
    }
    if (r.kind === 'ok') {
      uncertain.current = null
      setSettled(work.kind)
      await load()
      if (!alive.current) return
      if (work.kind === 'edit') closeEdit()
      if (work.kind === 'add') clearAddition()
      setMessage(done(r.value))
      setSettled(null)
    } else if (r.kind === 'unauthorized') env.onUnauthorized()
    else if (r.kind === 'offline') {
      uncertain.current = keyOf(work)
      await reload(true)
    } else if (r.status === 403) {
      env.onForbidden()
      if (again) await load()
      if (!alive.current) return
      say('error', noPermission, ...(again ? ['前の操作ができたかは、下の一覧で確かめてください。'] : []))
    } else if (r.code === 'questionnaire-item-changed' || r.code === 'questionnaire-item-conflict' || again) await reload(again, r.code === 'questionnaire-item-conflict')
    else {
      const not = work.kind === 'edit' ? '保存していません。入力は残っています。' : work.kind === 'add' ? '足していません。入力は残っています。' : work.kind === 'row' ? '変えていません。' : '足していません。'
      if (r.status === 404) setMessage({ kind: 'error', lines: [`${not}この項目が見つかりません。［もう一度読み込む］を押してください。`], reload: true })
      else say('error', work.kind === 'edit' || work.kind === 'add' ? `${not}入力を確かめて、もう一度［${work.kind === 'edit' ? '保存する' : '項目を足す'}］を押してください。` : `${not}今の行を見て、操作を選び直してください。`)
      pending.current = { work, unknown: false }
    }
    if (!alive.current) return
    inFlight.current = false
    setSending(null)
  }
  const reloadList = async () => {
    if (inFlight.current) return
    const list = await load()
    if (!alive.current) return
    if (list === null) {
      // 押したボタンは待つ間に押せなくなる。読めないままなら、フォーカスを知らせに置き直す（UI-7-6）
      if (document.activeElement === null || document.activeElement === document.body) messageRef.current?.focus()
      return
    }
    const p = pending.current
    pending.current = null
    if (p === null) return setMessage(null)
    keepWriting.current = isField(document.activeElement)
    settle(p.work, list, p.unknown)
  }

  // ---- 操作 ----
  const put = (item: ItemSetting, content: ItemContent) => () => updateItem(item.itemId, { ...content, expectedRevision: item.revision })
  const savedMessage = (name: string): Message => ({ kind: 'done', lines: [`「${name}」を保存しました（${now()}）。`] })
  const restore = (item: ItemSetting, standard: StandardKind, want: 'use' | 'rename') => {
    const content: ItemContent = { name: standardNames[standard], displayOrder: item.displayOrder, active: want === 'use' ? true : item.active }
    void run({ kind: 'row', itemId: item.itemId, standard, want }, put(item, content), () => savedMessage(standardNames[standard]))
  }
  const addStandard = (standard: StandardKind) => {
    const name = standardNames[standard]
    const body: NewItem = { code: standardCode(standard, items ?? []), name, standardKind: standard, ...standardItems[standard] }
    void run({ kind: 'standard', standard }, () => createItem(body), () => ({ kind: 'done', lines: [`「${name}」を足しました（${now()}）。`] }))
  }
  const addAll = () =>
    void run({ kind: 'all' }, addStandardItems, (r) =>
      r.added > 0 ? { kind: 'done', lines: [`標準の項目を足しました（${now()}）。`] } : { kind: 'info', lines: ['標準の項目は、今、足されています。もう一度押さなくてかまいません。'] },
    )
  const start = (item: ItemSetting) => {
    pending.current = null
    setMessage(null)
    setEditChecked(false)
    setEdit(startEdit(item))
  }

  const all = items ?? []
  const touched = edit === null ? [] : touchedFields(edit)
  // 名前に触っていなければ確かめない：前から見えない文字のある項目でも、並び順の変更と「使わない」を止めない
  const editNameError = edit === null || !touched.includes('name') || (!editChecked && !hasInvisible(edit.name)) ? null : nameError(edit.name, all, edit.base.itemId)
  const editOrderError = edit !== null && editChecked && touched.includes('order') && parseOrder(edit.order) === null ? orderError : null
  const askRename = edit !== null && touched.includes('name') && edit.name.trim() !== '' && !hasInvisible(edit.name)
  const stopUsing = edit !== null && edit.base.active && !edit.active
  const canSave = edit !== null && touched.length > 0 && (!askRename || edit.agreed) && sending === null && failed === null && !loading
  const save = (e: FormEvent) => {
    e.preventDefault()
    if (edit === null || !canSave) return
    setEditChecked(true)
    if (touched.includes('name') && nameError(edit.name, all, edit.base.itemId) !== null) return nameRef.current?.focus()
    if (touched.includes('order') && parseOrder(edit.order) === null) return orderRef.current?.focus()
    const content = contentOf(edit)
    void run({ kind: 'edit', itemId: edit.base.itemId, sent: content }, put(edit.base, content), () => savedMessage(content.name))
  }

  const additionOrder = addition.order ?? String(nextOrder(all))
  const additionTouched = isTouched(addition)
  const additionNameError = additionChecked || hasInvisible(addition.name) ? nameError(addition.name, all, null) : null
  /** 足す欄で、入力の誤りで止めた回数。 */
  const [additionStops, setAdditionStops] = useState(0)
  /** 足す欄と、標準の項目へ導く文（HZ-628）の全体。欄に入れたとき・誤りで止めたとき・キーボードで移ったときに、下の文までが見えるように送る（V-QS-14）。 */
  const addAreaRef = useRef<HTMLDivElement>(null)
  const showAddArea = () => addAreaRef.current?.scrollIntoView?.({ block: 'nearest' })
  useLayoutEffect(() => {
    if (additionTouched) showAddArea()
  }, [additionTouched, addition.name, addition.kind, addition.order, additionStops])
  // 知らせが［項目を足す］を頼むときは、そのボタンまでが見えるように送る（知らせの分だけ面が低くなる）
  const editing = edit !== null
  useLayoutEffect(() => {
    if (message !== null && additionTouched && !editing) showAddArea()
  }, [message, additionTouched, editing])
  /** マウスを押している間は送らない（欄やボタンが指の下から動くと、文字を選んでしまう・押せない）。入れ始めたときに送る。 */
  const pressing = useRef(false)
  const addNameRef = useRef<HTMLInputElement>(null)
  const addOrderRef = useRef<HTMLInputElement>(null)
  const add = (e: FormEvent) => {
    e.preventDefault()
    if (!additionTouched || edit !== null || sending !== null || failed !== null) return
    setAdditionChecked(true)
    const displayOrder = parseOrder(additionOrder)
    const wrongName = nameError(addition.name, all, null) !== null
    if (wrongName || addition.kind === '' || displayOrder === null) {
      ;(wrongName ? addNameRef : addition.kind === '' ? kindRef : addOrderRef).current?.focus()
      return setAdditionStops((n) => n + 1)
    }
    const body: NewItem = { code: addition.code, name: addition.name.trim(), kind: addition.kind, standardKind: null, displayOrder }
    void run({ kind: 'add', body }, () => createItem(body), () => ({ kind: 'done', lines: [`「${body.name}」を足しました（${now()}）。`] }))
  }

  const dirty = (touched.length > 0 && settled !== 'edit') || (additionTouched && settled !== 'add')
  // 本体の表示と、離れる前の確かめが食い違う間を作らないよう、描画と同じ確定の中で知らせる
  useLayoutEffect(() => onDirtyChange(dirty), [onDirtyChange, dirty])
  useLayoutEffect(() => () => onDirtyChange(false), [onDirtyChange])

  // ［やめる］の後は、その行の［変える］へ戻す（UI-7-6）
  const [returnTo, setReturnTo] = useState<{ itemId: string } | null>(null)
  const changeButtons = useRef(new Map<string, HTMLButtonElement>())
  useEffect(() => {
    if (returnTo !== null) changeButtons.current.get(returnTo.itemId)?.focus()
  }, [returnTo])

  // ---- 表示 ----
  const locked = sending !== null || edit !== null || failed !== null || loading
  const editor = (item: ItemSetting, columns: number): ReactNode =>
    edit !== null &&
    edit.base.itemId === item.itemId && (
      <tr>
        <td colSpan={columns}>
          <EditForm
            edit={edit} asksName={askRename} stopsUsing={stopUsing} nameError={editNameError} orderError={editOrderError} busy={sending !== null} canSave={canSave} nameRef={nameRef} orderRef={orderRef} message={message}
            onChange={setEdit} onSubmit={save}
            onCancel={() => {
              pending.current = null
              closeEdit()
              setMessage(null)
              setReturnTo({ itemId: item.itemId })
            }}
          />
        </td>
      </tr>
    )
  const changeButton = (item: ItemSetting) =>
    edit?.base.itemId !== item.itemId && (
      <Button
        ref={(el) => {
          if (el === null) changeButtons.current.delete(item.itemId)
          else changeButtons.current.set(item.itemId, el)
        }}
        disabled={locked}
        onClick={() => start(item)}
      >
        変える
      </Button>
    )
  /** 標準の項目の操作。1つの行に、次に進む操作を1つだけ置く（違う名前のまま、使うに戻す道を作らない）。 */
  const standardAction = (kind: StandardKind, item: ItemSetting) => {
    const row = (want: 'use' | 'rename', text: string) => (
      <Button disabled={locked} busy={sending === `row:${item.itemId}:${want}`} busyText="保存しています…" onClick={() => restore(item, kind, want)}>
        {text}
      </Button>
    )
    if (!hasStandardName(item)) return row('rename', '標準の名前に戻す')
    if (!item.active) return row('use', '使うに戻す')
    return alwaysUsed(kind) ? <span className={styles.sub}>いつも使います</span> : changeButton(item)
  }
  const standardRows = (kind: StandardKind): ReactNode => {
    const name = standardNames[kind]
    const same = all.filter((i) => i.standardKind === kind)
    const used = same.filter((i) => i.active)
    if (same.length === 0)
      return (
        <tr key={kind}>
          <th scope="row">{name}</th>
          <td>{kindText[standardItems[kind].kind]}</td>
          <td>まだ足していない</td>
          {canUpdate && (
            <td>
              <Button disabled={locked} busy={sending === `standard:${kind}`} busyText="足しています…" onClick={() => addStandard(kind)}>足す</Button>
            </td>
          )}
        </tr>
      )
    return [...used, ...same.filter((i) => !i.active)].flatMap((item) => {
      const other = !hasStandardName(item)
      // 使うものがほかにあれば、使わないものは戻せない（戻すと 409）。事実だけを出す
      const spare = !item.active && used.length > 0
      return [
        <tr key={item.itemId}>
          <th scope="row">
            {name}
            {other && <span className={`${styles.block} ${styles.sub}`}>書き写しの画面での名前：{item.name}</span>}
            {other && !spare && <span className={`${styles.block} ${styles.sub}`}>この名前の間に書き写した答えは、戻した後も「{name}」の答えとして残ります。</span>}
          </th>
          <td>{kindText[item.kind]}</td>
          <td>
            <ActiveLabel active={item.active} />
            {!item.active && !spare && (!other || alwaysUsed(kind)) && <span className={`${styles.block} ${styles.sub}`}>{unusedText[kind]}</span>}
            {!item.active && !spare && other && <span className={`${styles.block} ${styles.sub}`}>標準の名前に戻すと、使うに戻せます。</span>}
          </td>
          {canUpdate && <td>{!spare && standardAction(kind, item)}</td>}
        </tr>,
        <EditRow key={`${item.itemId}-edit`}>{editor(item, 4)}</EditRow>,
      ]
    })
  }
  const facility = all.filter((i) => i.standardKind === null)

  const noticeArea = (message !== null || failed !== null) && (
    <div ref={messageRef} tabIndex={-1} className={styles.notices}>
      {message !== null && (
        <Notice kind={message.kind}>
          {message.lines.map((line) => <span key={line} className={styles.block}>{line}</span>)}
          {message.reload === true && failed === null && <Button disabled={loading} onClick={() => void reloadList()}>もう一度読み込む</Button>}
        </Notice>
      )}
      {failed !== null && (
        <Notice kind="error">
          <span className={styles.line}>
            <span>
              {failed === 'forbidden' ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。' : '問診の項目を読み込めませんでした（項目がないのではありません）。'}
              {items !== null && '下は、前に読んだ内容です。'}
            </span>
            <Button busy={loading} busyText="読み込んでいます…" onClick={() => void reloadList()}>もう一度読み込む</Button>
          </span>
        </Notice>
      )}
    </div>
  )
  return (
    <ZeroLook>
      <section ref={screenRef} aria-labelledby="questionnaire-items-title" className={styles.screen}>
        <div className={styles.head}>
          <h1 id="questionnaire-items-title" className={styles.title}>問診の項目の設定</h1>
        </div>
        {noticeArea}
        <div className={styles.scroll}>
          {items === null && failed === null && <p role="status" className={styles.message}>問診の項目を読み込んでいます…</p>}
          {items !== null && (
            <div className={styles.panels}>
              {items.length === 0 ? (
                <Panel title="問診の項目" variant="card">
                  <div className={styles.gap}>
                    <p>問診の項目がありません。足すまで、問診の画像と自由記述だけを残せます。診察画面のアレルギー・服用中の薬・主訴（申告）は「未入力」と出ます。</p>
                    {canUpdate && (
                      <div>
                        <Button variant="primary" disabled={locked} busy={sending === 'all'} busyText="足しています…" onClick={addAll}>標準の4つの項目を足す</Button>
                      </div>
                    )}
                  </div>
                </Panel>
              ) : (
                <>
                  <Panel title="標準の項目" variant="card">
                    <div className={styles.gap}>
                      <table className={styles.table}>
                        <thead>
                          <tr>
                            <th scope="col" className={styles.nameColumn}>名前</th>
                            <th scope="col" className={styles.standardKindColumn}>答えの形</th>
                            <th scope="col" className={styles.stateColumn}>状態</th>
                            {canUpdate && <th scope="col">操作</th>}
                          </tr>
                        </thead>
                        <tbody>{standardOrder.map(standardRows)}</tbody>
                      </table>
                      <p className={styles.sub}>書き写しの画面で、いつもこの順で先に出ます。名前は変えられません。</p>
                    </div>
                  </Panel>
                  <Panel title="医療機関の項目" variant="card">
                    <div className={styles.gap}>
                      {facility.length === 0 ? (
                        <p>医療機関の項目はありません。</p>
                      ) : (
                        <table className={styles.table}>
                          <thead>
                            <tr>
                              <th scope="col" className={styles.nameColumn}>名前</th>
                              <th scope="col" className={styles.kindColumn}>答えの形</th>
                              <th scope="col" className={styles.orderCell}>並び順</th>
                              <th scope="col" className={styles.stateColumn}>状態</th>
                              {canUpdate && <th scope="col">操作</th>}
                            </tr>
                          </thead>
                          <tbody>
                            {facility.flatMap((item) => [
                              <tr key={item.itemId}>
                                <th scope="row">{item.name}</th>
                                <td>{kindText[item.kind]}</td>
                                <td className={styles.orderCell}>{item.displayOrder}</td>
                                <td><ActiveLabel active={item.active} /></td>
                                {canUpdate && <td>{changeButton(item)}</td>}
                              </tr>,
                              <EditRow key={`${item.itemId}-edit`}>{editor(item, 5)}</EditRow>,
                            ])}
                          </tbody>
                        </table>
                      )}
                      <p className={styles.sub}>「使わない」にした項目で書き写した答えは、消えません。</p>
                    </div>
                  </Panel>
                  {canUpdate && (
                    <Panel title="項目を足す" variant="card">
                      <div
                        ref={addAreaRef} className={styles.gap} onPointerDown={() => (pressing.current = true)} onPointerUp={() => (pressing.current = false)} onPointerCancel={() => (pressing.current = false)}
                        onFocus={() => {
                          if (!pressing.current) showAddArea()
                        }}
                      >
                        <form className={styles.addFields} noValidate onSubmit={add}>
                          <div>
                            <TextField
                              ref={addNameRef} label="名前" hint={`${nameMax}文字まで。例：家族の病気`} fill className={styles.wide} value={addition.name} readOnly={sending !== null} error={additionNameError}
                              onChange={(e) => setAddition({ ...addition, name: e.target.value })}
                            />
                            {looksStandard(addition.name) && <span className={`${styles.block} ${styles.sub}`}>{hintText}</span>}
                          </div>
                          <SelectField
                            ref={kindRef} label="答えの形" hint="足した後は変えられません" value={addition.kind} disabled={sending !== null} error={additionChecked && addition.kind === '' ? '答えの形を選んでください。' : null}
                            onChange={(e) => setAddition({ ...addition, kind: e.target.value === 'text' || e.target.value === 'presence' ? e.target.value : '' })}
                          >
                            <option value="">選んでください</option>
                            <option value="presence">{kindText.presence}</option>
                            <option value="text">{kindText.text}</option>
                          </SelectField>
                          <TextField
                            ref={addOrderRef} label="並び順" hint="0〜9999。小さい数が上" inputMode="numeric" fill className={styles.wide} value={additionOrder} readOnly={sending !== null}
                            error={additionChecked && parseOrder(additionOrder) === null ? orderError : null} onChange={(e) => setAddition({ ...addition, order: e.target.value })}
                          />
                          <div className={styles.addButton}>
                            <Button type="submit" variant="primary" disabled={!additionTouched || locked} disabledReason={edit !== null && additionTouched ? '直している項目を保存するか、やめると押せます。' : undefined} busy={sending === 'add'} busyText="足しています…">
                              項目を足す
                            </Button>
                          </div>
                        </form>
                        <p>
                          <strong>アレルギーと服用中の薬は、標準の項目に書き写します。</strong>足した項目の答えは、処方の画面に出ません。医師は、診察画面の［問診票を見る］で読めます。
                        </p>
                      </div>
                    </Panel>
                  )}
                </>
              )}
              {!canUpdate && <p>変えられるのは、設定を変える権限のある管理者です。</p>}
            </div>
          )}
        </div>
      </section>
    </ZeroLook>
  )
}

/** 使わない標準の項目で、何が起きているか（17.19 の5）。 */
const unusedText: Record<StandardKind, string> = {
  allergies: '書き写せません。診察画面と処方の画面は「未入力」と出ます。',
  current_medications: '書き写せません。診察画面は「未入力」と出ます。',
  chief_complaint: 'これから書き写す問診に、欄が出ません。診察画面の「主訴（申告）」は、書き写していない問診では「未入力」と出ます。',
  onset: 'これから書き写す問診に、欄が出ません。',
}
const ActiveLabel = ({ active }: { active: boolean }) => <StateLabel kind={active ? 'plain' : 'voided'}>{activeText(active)}</StateLabel>
const EditRow = ({ children }: { children: ReactNode }) => children

/** 行の下に開く、直す欄。標準の項目は状態だけで、名前の欄を出さない（QS-b）。 */
function EditForm({ edit, asksName, stopsUsing, nameError: nameProblem, orderError: orderProblem, busy, canSave, nameRef, orderRef, message, onChange, onSubmit, onCancel }: {
  edit: Edit
  /** 名前を変えるので、何が起きるかと、聞くことが同じかの確かめを出す（QS-a）。 */
  asksName: boolean
  stopsUsing: boolean
  nameError: string | null
  orderError: string | null
  busy: boolean
  canSave: boolean
  nameRef: RefObject<HTMLInputElement | null>
  orderRef: RefObject<HTMLInputElement | null>
  /** 出ている知らせ（替わったら、［保存する］が見えるように送り直す。知らせの分だけ面が低くなる）。 */
  message: Message | null
  onChange: (edit: Edit) => void
  onSubmit: (e: FormEvent) => void
  onCancel: () => void
}) {
  const { base } = edit
  const standard = base.standardKind !== null
  const stateRef = useRef<HTMLSelectElement>(null)
  const actionsRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    ;(standard ? stateRef : nameRef).current?.focus()
  }, [standard, nameRef])
  // 注意や、409 の後の「今保存されている内容」が出て下が隠れたら、［保存する］までが見えるように送る（V-QS-2）
  useLayoutEffect(() => {
    actionsRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [asksName, stopsUsing, base, message])
  const kept = (field: 'name' | 'order' | 'active', text: string) => edit.compare.includes(field) && touchedFields(edit).includes(field) && <p className={styles.saved}>今保存されている内容：{text}</p>
  return (
    <div role="group" aria-label={`「${base.name}」を変える`} className={styles.edit}>
      <form noValidate onSubmit={onSubmit}>
        <div className={styles.fields}>
          {!standard && (
            <div>
              <TextField ref={nameRef} label="名前" hint={`${nameMax}文字まで`} fill className={styles.wide} value={edit.name} readOnly={busy} error={nameProblem} onChange={(e) => onChange({ ...edit, name: e.target.value, agreed: false })} />
              {looksStandard(edit.name) && <span className={`${styles.block} ${styles.sub}`}>{hintText}</span>}
              {kept('name', base.name)}
            </div>
          )}
          {!standard && (
            <div>
              <TextField ref={orderRef} label="並び順" hint="0〜9999。小さい数が上" inputMode="numeric" fill className={styles.wide} value={edit.order} readOnly={busy} error={orderProblem} onChange={(e) => onChange({ ...edit, order: e.target.value })} />
              {kept('order', String(base.displayOrder))}
            </div>
          )}
          <div>
            <SelectField ref={stateRef} label="状態" value={edit.active ? 'on' : 'off'} disabled={busy} onChange={(e) => onChange({ ...edit, active: e.target.value === 'on' })}>
              <option value="on">使う</option>
              <option value="off">使わない</option>
            </SelectField>
            {kept('active', activeText(base.active))}
          </div>
        </div>
        {(asksName || stopsUsing) && (
          <Notice kind="warning">
            {asksName && (
              <>
                <span className={styles.block}>名前を「{base.name}」から「{edit.name.trim()}」に変えます。</span>
                <ul className={styles.notes}>
                  <li>今までに書き写した答えも、書き写しの欄では新しい名前で出ます。その問診を次に保存すると、新しい名前で残ります。</li>
                  <li>違うことを聞くときは、名前を変えずに、この項目を「使わない」にして、新しい項目を足してください。</li>
                </ul>
                <label className={styles.check}>
                  <input type="checkbox" checked={edit.agreed} disabled={busy} onChange={(e) => onChange({ ...edit, agreed: e.target.checked })} />
                  聞くことは同じで、言い方だけを直す
                </label>
              </>
            )}
            {stopsUsing && (
              <ul className={styles.notes}>
                <li>これから書き写す問診に、「{base.name}」の欄が出なくなります。</li>
                {base.standardKind === 'chief_complaint' && <li>診察画面の「主訴（申告）」は、書き写していない問診では「未入力」と出続けます。</li>}
                <li>書き写した答えは消えません。「使う」に戻せます。</li>
              </ul>
            )}
          </Notice>
        )}
        <div ref={actionsRef} className={styles.line}>
          <Button type="submit" variant="primary" disabled={!canSave} busy={busy} busyText="保存しています…">保存する</Button>
          <Button disabled={busy} onClick={onCancel}>やめる</Button>
          {asksName && !edit.agreed && <span className={styles.sub}>上の欄にチェックを入れると［保存する］を押せます。</span>}
        </div>
      </form>
    </div>
  )
}
