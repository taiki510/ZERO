// 測定の項目の設定（画面MS。管理者。docs/specs/preinterview.md 15.8・15.9・17節。見本 design/mocks/pi-items*.html）。REQ-106 の1・3。
// 患者の情報は読まない・出さない。守ること：名前を変える欄を置かない（HZ-188）／同じ名前の項目を2つ使わせない（HZ-189）／範囲を失うこと・変えることを保存の前に見せる（HZ-132）／
// 開いている欄の revision は、欄と一緒にしか新しくしない（一覧の読み直しでは替えない）／応答が分からない・先に変えられたときは、読み直した今の内容だけで伝える（measurementItems.ts）。
import { useCallback, useContext, useEffect, useLayoutEffect, useRef, useState, type FormEvent, type MouseEvent, type ReactNode, type RefObject } from 'react'
import { staffName } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { hasInvisible } from '../questionnaires/itemSettings'
import { noPermission } from '../questionnaires/text'
import { Button, formatDateTime, formatTime, Notice, Panel, SelectField, StateLabel, TextField, ZeroLook, type NoticeKind } from '../ui'
import {
  addStandardItems, createItem, editErrors, effectsOf, findAdded, findEdit, hasStandardName, kindInUseText, missingStandards, nameError, nameMax, nextOrder, orderError, parseOrder, placesText, rangeText, readItemSettings, replaces, rowName, sameNameText, shownValue, standardCode,
  startEdit, touchedFields, turnOnError, updateItem, valuesOf, type Edit, type EditErrors, type EditField, type Effect, type ItemSetting, type NewItem, type Outcome, type Standard, type Values,
} from './measurementItems'
import styles from './measurementItems.module.css'
import { measurementUnits, unitLabels, type MeasurementUnit } from './preinterview'

type Message = { readonly kind: NoticeKind; readonly lines: readonly string[] }
/** 操作の結果でフォーカスを移す先（押したボタンは、結果で消えるか押せなくなる。UI-7-6）。 */
type FocusTo = { readonly to: 'message' | 'state' | 'addName' } | { readonly to: 'row'; readonly itemId: string }
type Addition = { readonly name: string; readonly unit: MeasurementUnit | ''; readonly places: string; /** null は、始めの値のまま（一覧から決める）。 */ readonly order: string | null; /** 項目の符号。足せたと分かるまで替えない（送り直しで2つにしない）。 */ readonly code: string }
/** 送った操作。結果が分からないときに、読み直した一覧と照らす。 */
type Work = { readonly kind: 'edit'; readonly itemId: string; readonly name: string; readonly sent: Values } | { readonly kind: 'add'; readonly body: NewItem } | { readonly kind: 'standard'; readonly standard: Standard } | { readonly kind: 'all' }

/**
 * 409 などの後に欄の中身を今の内容へ替えてから（その後に受けなかった押しがあれば、最後のその押しから）、マウス・指の押しを受けるまでの長さ（ミリ秒）。
 * 同じ場所の［保存する］がまた押せるようになるので、替わった内容を見る前に届いた2度押しの2回目を受けない（予診の訂正の窓と同じ。15.6）。
 */
const replacedGuardMs = 1000
const newCode = () => `item_${crypto.randomUUID().replaceAll('-', '')}`
const newAddition = (): Addition => ({ name: '', unit: '', places: '', order: null, code: newCode() })
const isTouched = (a: Addition) => a.name !== '' || a.unit !== '' || a.places !== '' || a.order !== null
const now = () => formatTime(Date.now())
const reloadText = '［もう一度読み込む］を押して確かめてください。'
const noRangeText = '入力の確かめの範囲は、まだありません。使うときは、［変える］で入れてください。'
const resendText = 'もう一度送って確かめる'
/** 断られた後に、一覧を読み直して照らす符号（ほかの管理者の変更、同じ名前・種類・符号の重なり）。404（項目がない）も読み直す。 */
const reread = ['measurement-item-revision-conflict', 'measurement-item-name-exists', 'measurement-item-standard-kind-exists', 'measurement-item-code-exists', 'measurement-item-immutable-field']

type Props = {
  readonly canUpdate: boolean
  /** 保存していない入力の文（「「脈拍」に、保存していない入力があります。」）。なければ null。 */
  readonly onDirtyChange: (dirty: string | null) => void
}

export function MeasurementItemsScreen({ canUpdate, onDirtyChange }: Props) {
  const env = useContext(PatientsEnvContext)
  const [items, setItems] = useState<readonly ItemSetting[] | null>(null)
  /** 今出している一覧を読んだ時刻（読み直しに失敗したとき、「古い表示」に添える。UI-6-11）。 */
  const [readAt, setReadAt] = useState('')
  const [failed, setFailed] = useState<'forbidden' | 'other' | null>(null)
  const [loading, setLoading] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const [focusOn, setFocusOn] = useState<FocusTo | null>(null)
  const [edit, setEdit] = useState<Edit | null>(null)
  const [editChecked, setEditChecked] = useState(false)
  /** 前の保存が届いたか分からないまま、同じ内容を送り直せる（ボタンを［もう一度保存する］にする）。 */
  const [retry, setRetry] = useState(false)
  const [addition, setAddition] = useState<Addition>(newAddition)
  const [additionChecked, setAdditionChecked] = useState(false)
  /** サーバーが「同じ名前がある」と断った名前（名前を書き換えたら出さない）。 */
  const [refusedName, setRefusedName] = useState<string | null>(null)
  /** 足せたか分からない要求の本文。分かるまで欄を読むだけにし、これをそのまま送り直す。 */
  const [unknownAdd, setUnknownAdd] = useState<NewItem | null>(null)
  const [sending, setSending] = useState<Work | null>(null)
  /** 送った内容はもう保存されている（読み直しを待っている間）。離れても失われないので、保存していない入力に数えない。 */
  const [settled, setSettled] = useState<Work['kind'] | null>(null)
  const alive = useRef(false)
  const inFlight = useRef(false)
  const readNumber = useRef(0)
  /** 読み直しもできなかった操作。［もう一度読み込む］で読めたら、今の内容と照らす。 */
  const pending = useRef<{ readonly work: Work; readonly unknown: boolean } | null>(null)
  /** 応答を待った後に見る、今の入力（読み直せない間も欄は書ける）。 */
  const typed = useRef(edit)
  useLayoutEffect(() => {
    typed.current = edit
  })
  /** 続けての押しを数え始める時（替えていなければ null）。 */
  const replacedAt = useRef<number | null>(null)
  /** 押したときにフォーカスがあった所。待つ間に職員がほかへ移っていたら、フォーカスを奪わない。 */
  const pressed = useRef<Element | null>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const titleRef = useRef<HTMLHeadingElement>(null)
  const changeButtons = useRef(new Map<string, HTMLButtonElement>())
  const lowRef = useRef<HTMLInputElement>(null)
  const highRef = useRef<HTMLInputElement>(null)
  const orderRef = useRef<HTMLInputElement>(null)
  const stateRef = useRef<HTMLSelectElement>(null)
  const addNameRef = useRef<HTMLInputElement>(null)
  const addUnitRef = useRef<HTMLSelectElement>(null)
  const addPlacesRef = useRef<HTMLSelectElement>(null)
  const addOrderRef = useRef<HTMLInputElement>(null)
  const addAreaRef = useRef<HTMLDivElement>(null)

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
    ;(focusOn.to === 'row' ? changeButtons.current.get(focusOn.itemId) : focusOn.to === 'state' ? stateRef.current : focusOn.to === 'addName' ? addNameRef.current : null)?.focus()
    if (free() || document.activeElement === pressed.current) (messageRef.current ?? titleRef.current)?.focus() // 知らせごと消えた（読み直せた）ときは、見出しへ（UI-7-6）
  }, [focusOn])

  /** 一覧を読む。読めなければ null（前に読めた一覧は残す）。後から始めた読みがあれば、応答を使わない。開いている欄（edit）には触らない。 */
  const load = useCallback(async (): Promise<readonly ItemSetting[] | null> => {
    const mine = ++readNumber.current
    setLoading(true)
    const r = await readItemSettings()
    if (!alive.current || readNumber.current !== mine) return null
    setLoading(false)
    if (r.kind === 'ok') {
      setItems(r.value)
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
  const closeEdit = () => {
    setEdit(null)
    setEditChecked(false)
    setRetry(false)
  }
  const clearAddition = () => {
    setAddition(newAddition())
    setAdditionChecked(false)
    setRefusedName(null)
    setUnknownAdd(null)
  }

  // ---- 読み直した一覧と照らして伝える（15.9） ----

  const sayAdded = (made: ItemSetting, list: readonly ItemSetting[]) => {
    const again = replaces(made, list) ? [`前の「${made.name}」の範囲は引き継がれません。前の項目を使っている文書の様式は、欄の結び直しが要ります。`] : []
    say('done', [`「${made.name}」を足しました（${now()}）。${noRangeText}`, ...again], { to: 'row', itemId: made.itemId })
  }
  /** unknown：送った要求が届いたか分からない（送り直しを含む）。type：断られた理由の符号。 */
  const settleAdd = (body: NewItem, list: readonly ItemSetting[], unknown: boolean, type: string) => {
    const found = findAdded(body, list)
    if (found.kind === 'none') {
      setUnknownAdd(null)
      if (type === 'measurement-item-name-exists') {
        setRefusedName(body.name)
        setAdditionChecked(true)
        return setFocusOn({ to: 'addName' })
      }
      return say(unknown ? 'warning' : 'error', [`「${body.name}」は、${unknown ? 'まだ足されていません' : '足していません'}。入力は残っています。もう一度［項目を足す］を押してください。`])
    }
    const { item } = found
    if (found.kind === 'other') {
      // 符号がほかの項目とぶつかった：次は別の符号で送る
      setUnknownAdd(null)
      setAddition((a) => ({ ...a, code: newCode() }))
      return say('error', [`送った内容と単位か桁が違う項目「${item.name}」が、同じ符号で、すでにあります。今の入力は足していません。上の表を確かめてください。`])
    }
    clearAddition()
    if (!item.active) return say('info', [`「${item.name}」は足されていますが、今は「使わない」になっています。`], { to: 'row', itemId: item.itemId })
    sayAdded(item, list)
  }
  const settleStandard = (work: Extract<Work, { kind: 'standard' | 'all' }>, list: readonly ItemSetting[], conflict: boolean) => {
    if (work.kind === 'all') {
      if (missingStandards(list).length === 0) return say('info', [`標準の項目は、今、足されています。もう一度押さなくてかまいません。${noRangeText}`])
      return say('warning', ['標準の項目は、まだ足されていません。もう一度［標準の7つの項目を足す］を押してください。'])
    }
    const there = list.find((i) => i.active && i.standardKind === work.standard.kind)
    if (there !== undefined) return say('info', [conflict ? kindInUseText : `「${work.standard.name}」は、今「使う」です。もう一度押さなくてかまいません。`], { to: 'row', itemId: there.itemId })
    say('warning', [`「${work.standard.name}」は、まだ足されていません。もう一度［足す］を押してください。`])
  }
  const settleEdit = (work: Extract<Work, { kind: 'edit' }>, list: readonly ItemSetting[], unknown: boolean, type: string) => {
    const current = typed.current
    if (current === null) return setMessage(null)
    const item = list.find((i) => i.itemId === work.itemId)
    if (item === undefined) {
      closeEdit()
      return say('error', [`「${rowName(current.base)}」は、一覧にありません。直していた欄を閉じました。`])
    }
    const name = rowName(item)
    const found = findEdit(current, work.sent, item, unknown)
    if (found.kind === 'saved' || found.kind === 'already') {
      closeEdit()
      const text = found.kind === 'saved' ? `「${name}」は、入力した内容になっています（${now()}）。` : `「${name}」は、開いた後に変更されていました。今の内容は、あなたの入力と同じです。もう一度保存しなくてかまいません。`
      return say(found.kind === 'saved' ? 'done' : 'info', [text], { to: 'row', itemId: item.itemId })
    }
    // ここから先は、欄を開いたまま、同じ場所のボタンがまた押せるようになる
    replacedAt.current = performance.now()
    setRetry(unknown && found.kind !== 'sentOnly')
    const button = unknown && found.kind !== 'sentOnly' ? '［もう一度保存する］' : '［保存する］'
    if (found.kind === 'unchanged') {
      if (type === 'measurement-item-name-exists' || type === 'measurement-item-standard-kind-exists') {
        // 理由は、読み直した一覧から状態の欄の下に出る
        if (current.active && turnOnError(current.base, list) !== null) return setFocusOn({ to: 'state' })
        return say('error', ['保存していません。同じに見える名前か、同じ種類の項目を使っているので、「使う」に戻せません。'])
      }
      // 元の内容に戻してあれば押せないので、頼まない
      const next = touchedFields(current).length === 0 ? '' : `入力は残っています。もう一度保存するときは、${button}を押してください。`
      return say('warning', [`${unknown ? '保存できたか、確かめられませんでした。項目を読み直したところ、まだ変わっていません。' : '保存していません。'}${next}`])
    }
    setEdit(found.edit)
    if (found.kind === 'sentOnly') return say('warning', [`「${name}」は、前に押したときの内容になっています。今の入力は保存していません。今の内容と見比べて、保存するときは、もう一度［保存する］を押してください。`])
    if (unknown) return say('warning', [`保存できたか、確かめられませんでした。「${name}」は、開いた後に変更されていて、今の内容はあなたの入力と違います。入力は残っています。今の内容と見比べて、直すときは、${button}を押してください。`])
    say('warning', ['この項目は、開いた後に変更されていました。まだ保存していません。あなたの入力は残っています。今の内容と見比べて、もう一度［保存する］を押してください。'])
  }
  const settle = (work: Work, list: readonly ItemSetting[], unknown: boolean, type = '') => {
    if (work.kind === 'edit') settleEdit(work, list, unknown, type)
    else if (work.kind === 'add') settleAdd(work.body, list, unknown, type)
    else settleStandard(work, list, type !== '' && !unknown)
  }

  // ---- 送る ----

  const unknownText = (work: Work) => (work.kind === 'edit' ? '保存できたか、確かめられませんでした。入力は残っています。' : `${work.kind === 'add' ? `「${work.body.name}」を` : work.kind === 'standard' ? `「${work.standard.name}」を` : '標準の項目を'}足せたか、確かめられませんでした。`)
  /** 送る。1度に1つだけ。again は、前に送った結果が分からない操作の送り直し（断られても、前の要求が済んでいることがある）。通ったら読み直してから、完了を知らせる。 */
  const run = async (work: Work, request: () => Promise<Outcome<undefined>>, again = false) => {
    if (inFlight.current) return
    inFlight.current = true
    pending.current = null
    pressed.current = document.activeElement
    setMessage(null)
    setSending(work)
    const r = await request()
    if (!alive.current) return
    /** 読み直して照らす。読めなければ、分かるまで言い切らない。 */
    const check = async (unknown: boolean, type = '', first: readonly string[] = []) => {
      const list = await load()
      if (!alive.current) return
      if (list !== null) return settle(work, list, unknown, type)
      pending.current = { work, unknown }
      say(first.length > 0 ? 'error' : 'warning', [...first, `${unknownText(work)}${reloadText}`])
    }
    if (r.kind === 'ok') {
      setSettled(work.kind)
      const list = await load()
      if (!alive.current) return
      if (work.kind === 'edit') {
        closeEdit()
        say('done', [`「${work.name}」を保存しました（${now()}）。`], { to: 'row', itemId: work.itemId })
      } else {
        if (work.kind === 'add') clearAddition()
        const made = work.kind === 'add' ? list?.find((i) => i.code === work.body.code) : work.kind === 'standard' ? list?.find((i) => i.active && i.standardKind === work.standard.kind) : undefined
        if (made !== undefined && list !== null) sayAdded(made, list)
        else say('done', [`${work.kind === 'add' ? `「${work.body.name}」` : work.kind === 'standard' ? `「${work.standard.name}」` : '標準の項目'}を足しました（${now()}）。${noRangeText}`])
      }
      setSettled(null)
    } else if (r.kind === 'unauthorized') env.onUnauthorized()
    else if (r.kind === 'unknown') {
      if (work.kind === 'add') {
        setUnknownAdd(work.body)
        say('warning', [`${unknownText(work)}［${resendText}］を押してください。二重には足しません。`])
      } else await check(true)
    } else if (r.kind === 'forbidden') {
      env.onForbidden()
      if (again) await check(true, '', [noPermission])
      else say('error', [noPermission, work.kind === 'edit' ? '保存していません。' : '足していません。'])
    } else if (again || r.status === 404 || reread.includes(r.type)) await check(again, r.type)
    else say('error', [work.kind === 'edit' ? '保存していません。入力は残っています。入力を確かめて、もう一度［保存する］を押してください。' : work.kind === 'add' ? '足していません。入力は残っています。入力を確かめて、もう一度［項目を足す］を押してください。' : '足していません。もう一度押しても足せないときは、画面を開き直してください。'])
    if (!alive.current) return
    inFlight.current = false
    setSending(null)
  }
  const reloadList = async () => {
    if (inFlight.current) return
    pressed.current = document.activeElement
    const list = await load()
    if (!alive.current) return
    if (list === null) return setFocusOn({ to: 'message' }) // 押したボタンは待つ間に押せなくなる
    const p = pending.current
    pending.current = null
    if (p !== null) return settle(p.work, list, p.unknown)
    setMessage(null)
    setFocusOn({ to: 'message' })
  }

  // ---- 操作 ----

  const all = items ?? []
  const start = (item: ItemSetting) => {
    pending.current = null
    replacedAt.current = null
    setMessage(null)
    setEditChecked(false)
    setRetry(false)
    setEdit(startEdit(item))
  }
  const cancel = (itemId: string) => {
    pending.current = null
    pressed.current = document.activeElement
    closeEdit()
    setMessage(null)
    setFocusOn({ to: 'row', itemId })
  }
  const touched = edit === null ? [] : touchedFields(edit)
  const errors: EditErrors = edit !== null && editChecked ? editErrors(edit) : { low: null, high: null, order: null }
  const stateError = edit !== null && edit.active ? turnOnError(edit.base, all) : null
  const canSave = edit !== null && touched.length > 0 && stateError === null && sending === null && failed === null && !loading
  const save = (e: FormEvent) => {
    e.preventDefault()
    if (edit === null || !canSave) return
    setEditChecked(true)
    const wrong = editErrors(edit)
    if (wrong.low !== null) return lowRef.current?.focus()
    if (wrong.high !== null) return highRef.current?.focus()
    if (wrong.order !== null) return orderRef.current?.focus()
    const sent = valuesOf(edit)
    void run({ kind: 'edit', itemId: edit.base.itemId, name: rowName(edit.base), sent }, () => updateItem(edit.base, sent), retry)
  }
  /** ［保存する］の押しを受けてよいか。clicks は click の detail（キーボードは0）。受けなかった押しからも数え直す。 */
  const guardPress = (e: MouseEvent) => {
    if (e.detail === 0 || replacedAt.current === null) return
    const at = performance.now()
    if (e.detail === 1 && at - replacedAt.current >= replacedGuardMs) return
    replacedAt.current = at
    e.preventDefault()
  }

  const addStandard = (standard: Standard) => {
    const { kind, name, unit, decimalPlaces, displayOrder } = standard
    const body: NewItem = { requestId: crypto.randomUUID(), code: standardCode(kind, all), name, standardKind: kind, unit, decimalPlaces, displayOrder }
    void run({ kind: 'standard', standard }, () => createItem(body))
  }
  const additionTouched = isTouched(addition)
  const additionOrder = addition.order ?? String(nextOrder(all))
  const additionNameError = nameError(addition.name, all) ?? (refusedName !== null && refusedName === addition.name.trim() ? sameNameText : null)
  /** 足す欄で、入力の誤りで止めた回数（誤りの文までが見えるように送る）。 */
  const [stops, setStops] = useState(0)
  useLayoutEffect(() => {
    if (additionTouched && edit === null) addAreaRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [additionTouched, stops, message, unknownAdd, edit])
  const add = (e: FormEvent) => {
    e.preventDefault()
    if (edit !== null || sending !== null || failed !== null || loading) return
    if (unknownAdd !== null) return void run({ kind: 'add', body: unknownAdd }, () => createItem(unknownAdd), true)
    if (!additionTouched) return
    setAdditionChecked(true)
    const displayOrder = parseOrder(additionOrder)
    if (additionNameError !== null || addition.unit === '' || addition.places === '' || displayOrder === null) {
      const wrong = additionNameError !== null ? addNameRef : addition.unit === '' ? addUnitRef : addition.places === '' ? addPlacesRef : addOrderRef
      wrong.current?.focus()
      return setStops((n) => n + 1)
    }
    const body: NewItem = { requestId: crypto.randomUUID(), code: addition.code, name: addition.name.trim(), unit: addition.unit, decimalPlaces: Number(addition.places), displayOrder }
    void run({ kind: 'add', body }, () => createItem(body))
  }

  const written = [...(edit !== null && touched.length > 0 && settled !== 'edit' ? [rowName(edit.base)] : []), ...(additionTouched && settled !== 'add' ? [addition.name.trim() || '足す項目'] : [])]
  const dirty = written.length === 0 ? null : `${unknownAdd === null ? '' : `「${unknownAdd.name}」を足せたか、まだ分かっていません（［${resendText}］を押すと分かります）。`}「${written.join('」と「')}」に、保存していない入力があります。`
  // 本体の表示と、離れる前の確かめが食い違う間を作らないよう、描画と同じ確定の中で知らせる
  useLayoutEffect(() => onDirtyChange(dirty), [onDirtyChange, dirty])
  useLayoutEffect(() => () => onDirtyChange(null), [onDirtyChange])

  // ---- 表示 ----

  const locked = sending !== null || edit !== null || failed !== null || loading || unknownAdd !== null
  const noStandard = !all.some((i) => i.standardKind !== null)
  const itemRow = (item: ItemSetting): ReactNode => {
    const editing = edit !== null && edit.base.itemId === item.itemId
    return [
      <tr key={item.itemId}>
        <td className={styles.orderCell}>{item.displayOrder}</td>
        <th scope="row">
          {rowName(item)}
          {item.standardKind !== null && <span className={styles.standard}>標準</span>}
          {!hasStandardName(item) && <span className={`${styles.block} ${styles.sub}`}>{`予診の画面での名前：${item.name}`}</span>}
        </th>
        <td>{unitLabels[item.unit]}</td>
        <td>{placesText(item.decimalPlaces)}</td>
        <td>{item.rangeLow !== null && item.rangeHigh !== null ? rangeText(item.rangeLow, item.rangeHigh, item.unit) : <span className={styles.sub}>使っていない</span>}</td>
        <td>
          <StateLabel kind={item.active ? 'plain' : 'voided'}>{item.active ? '使う' : '使わない'}</StateLabel>
        </td>
        {canUpdate && (
          <td>
            {!editing && (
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
            )}
          </td>
        )}
      </tr>,
      editing && (
        <tr key={`${item.itemId}-edit`}>
          <td colSpan={7}>
            <EditForm
              edit={edit} errors={errors} stateError={stateError} effects={failed === null ? effectsOf(edit) : []} stale={failed !== null} message={message} busy={sending !== null} canSave={canSave} saveName={retry ? 'もう一度保存する' : '保存する'}
              refs={{ low: lowRef, high: highRef, order: orderRef, active: stateRef }} onChange={setEdit} onSubmit={save} onSavePress={guardPress} onCancel={() => cancel(item.itemId)}
            />
          </td>
        </tr>
      ),
    ]
  }
  const missingRow = (s: Standard): ReactNode => (
    <tr key={s.kind}>
      <td className={styles.orderCell} />
      <th scope="row">
        {s.name}
        <span className={styles.standard}>標準</span>
      </th>
      <td>{unitLabels[s.unit]}</td>
      <td>{placesText(s.decimalPlaces)}</td>
      <td />
      <td>まだ足していない</td>
      {canUpdate && (
        <td>
          <Button disabled={locked} busy={sending?.kind === 'standard' && sending.standard.kind === s.kind} busyText="足しています…" onClick={() => addStandard(s)}>
            足す
          </Button>
        </td>
      )}
    </tr>
  )
  /** 予診の画面に出る順（サーバーの順）。まだない標準の種類は、足したときの並び順の所に出す。 */
  const rows = (): ReactNode[] => {
    const missing = noStandard ? [] : [...missingStandards(all)]
    const shown: ReactNode[] = []
    for (const item of all) {
      while (missing[0] !== undefined && missing[0].displayOrder < item.displayOrder) shown.push(missingRow(missing.shift()!))
      shown.push(itemRow(item))
    }
    return [...shown, ...missing.map(missingRow)]
  }

  const noticeArea = (message !== null || failed !== null) && (
    <div ref={messageRef} tabIndex={-1} className={styles.notices}>
      {message !== null && (
        <Notice kind={message.kind}>
          {message.lines.map((line) => (
            <span key={line} className={styles.block}>
              {line}
            </span>
          ))}
        </Notice>
      )}
      {failed !== null && (
        <Notice kind="error">
          <span className={styles.line}>
            <span>
              {failed === 'forbidden' ? 'この画面を使う権限がありません。必要なら管理者に頼んでください。' : '測定の項目を読み込めませんでした（項目がないのではありません）。'}
              {items !== null && `下は、古い表示です（${readAt} 時点）。読み直せるまで、変える・足す・保存する操作はできません。`}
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
      <section aria-labelledby="measurement-items-title" className={styles.screen}>
        <div className={styles.head}>
          <h1 ref={titleRef} tabIndex={-1} id="measurement-items-title" className={styles.title}>
            測定の項目の設定
          </h1>
        </div>
        {noticeArea}
        <div className={styles.scroll}>
          {items === null && failed === null && (
            <p role="status" className={styles.message}>
              測定の項目を読み込んでいます…
            </p>
          )}
          {items !== null && (
            <div className={styles.panels}>
              <Panel title="測定の項目" variant="card" actions={<span className={styles.sub}>予診の画面に、この順で出ます。</span>}>
                <div className={styles.gap}>
                  {noStandard && (
                    <>
                      <p>{`標準の項目がありません。${items.length === 0 ? '足すまで、予診には測定値を入れられず、聞き取りだけを記録できます。' : '足すまで、予診には血圧・体重などの欄が出ません。'}`}</p>
                      {canUpdate && (
                        <div>
                          <Button variant="primary" disabled={locked} busy={sending?.kind === 'all'} busyText="足しています…" onClick={() => void run({ kind: 'all' }, addStandardItems)}>
                            標準の7つの項目を足す
                          </Button>
                        </div>
                      )}
                    </>
                  )}
                  {items.length > 0 && (
                    <>
                      <table className={styles.table}>
                        <thead>
                          <tr>
                            <th scope="col" className={styles.orderCell}>
                              並び順
                            </th>
                            <th scope="col" className={styles.nameColumn}>
                              名前
                            </th>
                            <th scope="col" className={styles.unitColumn}>
                              単位
                            </th>
                            <th scope="col" className={styles.placesColumn}>
                              小数の桁
                            </th>
                            <th scope="col" className={styles.rangeColumn}>
                              入力の確かめの範囲
                            </th>
                            <th scope="col" className={styles.stateColumn}>
                              状態
                            </th>
                            {canUpdate && <th scope="col">操作</th>}
                          </tr>
                        </thead>
                        <tbody>{rows()}</tbody>
                      </table>
                      <p className={styles.sub}>範囲を入れた項目は、範囲の外の値を入れた職員に、値の確かめを求めます。保存は止めません。異常の判定や治療の目標ではありません。</p>
                    </>
                  )}
                </div>
              </Panel>
              {canUpdate && items.length > 0 && (
                <Panel title="項目を足す" variant="card">
                  <div ref={addAreaRef} className={styles.gap}>
                    <AddForm
                      addition={addition} order={additionOrder} locked={sending !== null || unknownAdd !== null}
                      errors={{
                        name: additionChecked || hasInvisible(addition.name) ? additionNameError : null,
                        unit: additionChecked && addition.unit === '' ? '単位を選んでください。' : null,
                        places: additionChecked && addition.places === '' ? '小数の桁を選んでください。' : null,
                        order: additionChecked && parseOrder(additionOrder) === null ? orderError : null,
                      }}
                      refs={{ name: addNameRef, unit: addUnitRef, places: addPlacesRef, order: addOrderRef }}
                      onChange={setAddition} onSubmit={add}
                      button={
                        <Button
                          type="submit" variant="primary" busy={sending?.kind === 'add'} busyText={unknownAdd === null ? '足しています…' : '確かめています…'}
                          disabled={!additionTouched || edit !== null || sending !== null || failed !== null || loading}
                          disabledReason={edit !== null && additionTouched ? '直している項目を保存するか、やめると押せます。' : undefined}
                        >
                          {unknownAdd === null ? '項目を足す' : resendText}
                        </Button>
                      }
                    />
                    <p className={styles.sub}>足した項目は、管理栄養士の画面に出ません（管理栄養士が記録し、読めるのは、標準の身長と体重だけです）。</p>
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

/** 行の下に開く、直す欄。名前の欄は置かない（HZ-188）。保存すると何が起きるかを、欄の下に出す。 */
function EditForm({ edit, errors, stateError, effects, stale, message, busy, canSave, saveName, refs, onChange, onSubmit, onSavePress, onCancel }: {
  edit: Edit
  errors: EditErrors
  /** 「使う」に戻せない理由（HZ-189）。 */
  stateError: string | null
  effects: readonly Effect[]
  /** 今の内容を読み直せていない。前に読んだ値を、今の値として出さない（UI-6-11）。 */
  stale: boolean
  /** 出ている知らせ（替わったら、［保存する］が見えるように送り直す。知らせの分だけ面が低くなる）。 */
  message: Message | null
  busy: boolean
  canSave: boolean
  saveName: string
  refs: { readonly low: RefObject<HTMLInputElement | null>; readonly high: RefObject<HTMLInputElement | null>; readonly order: RefObject<HTMLInputElement | null>; readonly active: RefObject<HTMLSelectElement | null> }
  onChange: (edit: Edit) => void
  onSubmit: (e: FormEvent) => void
  onSavePress: (e: MouseEvent) => void
  onCancel: () => void
}) {
  const { base } = edit
  const groupRef = useRef<HTMLDivElement>(null)
  const actionsRef = useRef<HTMLDivElement>(null)
  const { low: lowRef } = refs
  useEffect(() => {
    lowRef.current?.focus()
  }, [lowRef])
  // 欄・知らせ・［保存する］が一緒に見えるように送る。入りきらないときは［保存する］までを見せる（V-MS-2）
  const shown = [...effects.flatMap((x) => [x.head, ...x.notes]), errors.low, errors.high, errors.order, stateError, saveName, String(stale)].join('|')
  useLayoutEffect(() => {
    groupRef.current?.scrollIntoView?.({ block: 'nearest' })
    actionsRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [shown, base, message])
  const touched = touchedFields(edit)
  const kept = (field: EditField, text: string) => (stale || edit.compare.includes(field)) && touched.includes(field) && <p className={styles.saved}>{`今保存されている内容：${stale ? '読み込めていません' : text}`}</p>
  const saved = (value: string | null) => (value === null ? '空（範囲を使っていない）' : shownValue(value))
  const unit = unitLabels[base.unit]
  const inputMode = base.decimalPlaces === 0 ? 'numeric' : 'decimal'
  return (
    <div ref={groupRef} role="group" aria-label={`「${rowName(base)}」を変える`} className={styles.edit}>
      <form noValidate onSubmit={onSubmit}>
        <div className={styles.fields}>
          <div>
            <span className={`${styles.block} ${styles.fieldName}`}>名前</span>
            <span className={styles.block}>{base.name}</span>
            <span className={`${styles.block} ${styles.sub}`}>{base.standardKind === null ? '名前は変えられません。直すときは、この項目を「使わない」にして、新しい名前の項目を足してください' : '標準の項目の名前は変えられません'}</span>
          </div>
          <div>
            <TextField ref={refs.low} label="範囲の下限" unit={unit} inputMode={inputMode} autoComplete="off" numeric fill className={styles.wide} value={edit.low} readOnly={busy} error={errors.low} onChange={(e) => onChange({ ...edit, low: e.target.value })} />
            {kept('low', saved(base.rangeLow))}
          </div>
          <div>
            <TextField ref={refs.high} label="範囲の上限" unit={unit} inputMode={inputMode} autoComplete="off" numeric fill className={styles.wide} value={edit.high} readOnly={busy} error={errors.high} onChange={(e) => onChange({ ...edit, high: e.target.value })} />
            {kept('high', saved(base.rangeHigh))}
          </div>
          <div>
            <TextField ref={refs.order} label="並び順" inputMode="numeric" autoComplete="off" fill className={styles.wide} value={edit.order} readOnly={busy} error={errors.order} onChange={(e) => onChange({ ...edit, order: e.target.value })} />
            {kept('order', String(base.displayOrder))}
          </div>
          <div>
            <SelectField ref={refs.active} label="状態" value={edit.active ? 'on' : 'off'} disabled={busy} error={stateError} onChange={(e) => onChange({ ...edit, active: e.target.value === 'on' })}>
              <option value="on">使う</option>
              <option value="off">使わない</option>
            </SelectField>
            {kept('active', base.active ? '使う' : '使わない')}
          </div>
          <span className={`${styles.row} ${styles.sub}`}>{`範囲は下限と上限の両方を入れます（${base.decimalPlaces === 0 ? '整数' : `${placesText(base.decimalPlaces)}まで`}）。使わないときは、両方を空にします。`}</span>
        </div>
        {effects.length > 0 && (
          <Notice kind="warning">
            {effects.map((x) => (
              <div key={x.head}>
                <span className={styles.block}>{x.head}</span>
                <ul className={styles.notes}>
                  {x.notes.map((note) => (
                    <li key={note}>{note}</li>
                  ))}
                </ul>
              </div>
            ))}
          </Notice>
        )}
        <div ref={actionsRef} className={styles.line}>
          <Button type="submit" variant="primary" disabled={!canSave} busy={busy} busyText="保存しています…" onClick={onSavePress}>
            {saveName}
          </Button>
          <Button disabled={busy} onClick={onCancel}>
            やめる
          </Button>
          {!stale && base.lastChange !== null && <span className={styles.sub}>{`最後の変更：${formatDateTime(base.lastChange.changedAt)}　${staffName(base.lastChange.changedBy)}`}</span>}
        </div>
      </form>
    </div>
  )
}

/** 足す欄。範囲の欄は置かない（足した後に［変える］で入れる）。足した後に変えられないものを、先に書く。 */
function AddForm({ addition, order, locked, errors, refs, button, onChange, onSubmit }: {
  addition: Addition
  order: string
  locked: boolean
  errors: { readonly name: string | null; readonly unit: string | null; readonly places: string | null; readonly order: string | null }
  refs: { readonly name: RefObject<HTMLInputElement | null>; readonly unit: RefObject<HTMLSelectElement | null>; readonly places: RefObject<HTMLSelectElement | null>; readonly order: RefObject<HTMLInputElement | null> }
  button: ReactNode
  onChange: (addition: Addition) => void
  onSubmit: (e: FormEvent) => void
}) {
  const fixed = <strong>足した後は変えられません</strong>
  return (
    <form className={styles.addFields} noValidate onSubmit={onSubmit}>
      <TextField
        ref={refs.name} label="名前" fill className={styles.wide} value={addition.name} readOnly={locked} error={errors.name} onChange={(e) => onChange({ ...addition, name: e.target.value })}
        hint={
          <>
            {`${nameMax}文字まで。例：腹囲　`}
            {fixed}
          </>
        }
      />
      <SelectField
        ref={refs.unit} label="単位" hint={fixed} value={addition.unit} disabled={locked} error={errors.unit}
        onChange={(e) => onChange({ ...addition, unit: measurementUnits.find((u) => u === e.target.value) ?? '' })}
      >
        <option value="">選んでください</option>
        {measurementUnits.map((u) => (
          <option key={u} value={u}>
            {unitLabels[u]}
          </option>
        ))}
      </SelectField>
      <SelectField ref={refs.places} label="小数の桁" hint={fixed} value={addition.places} disabled={locked} error={errors.places} onChange={(e) => onChange({ ...addition, places: e.target.value })}>
        <option value="">選んでください</option>
        {[0, 1, 2].map((n) => (
          <option key={n} value={String(n)}>
            {placesText(n)}
          </option>
        ))}
      </SelectField>
      <TextField ref={refs.order} label="並び順" hint="小さい数が先" inputMode="numeric" autoComplete="off" fill className={styles.wide} value={order} readOnly={locked} error={errors.order} onChange={(e) => onChange({ ...addition, order: e.target.value })} />
      <div className={styles.addButton}>{button}</div>
    </form>
  )
}
