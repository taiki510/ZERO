// 文書の様式を作る・直す画面（管理者。docs/specs/documents.md 5.2・6.1・20.12・29節。見本 design/mocks/do-template.html）。REQ-330・331 の11。
// 守ること：氏名・生年月日の欄を外せない（HZ-590）／検査の欄は、どの検査会社のどの項目かを欄の名前と同じ行に書く（HZ-586）／残る欄の符号を変えない／
// ほかの職員の版を見ずに上書きしない（409 の後は、先に変わった所を見せてから、押し直しで送る）／応答が分からないときに「保存した」とも「保存していない」とも書かず、同じ requestId・同じ中身で送り直す。
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { takesPress } from '../patients/pressGuard'
import { noPermission } from '../questionnaires/text'
import { Button, Dialog, DialogActions, DialogBody, formatDateOf, Panel, SelectField, Table, TextField, type Column } from '../ui'
import { addVersion, changeTemplate, createTemplate, fetchItemCatalog, outcomeOf, type ItemCatalog, type NewTemplate, type NewVersion, type Template, type TemplateField } from './settingsApi'
import { useAlive, useDenied, useResultFocus } from './settingsHooks'
import { Messages, type Message } from './settingsParts'
import { TemplateFieldDialog } from './TemplateFieldDialog'
import {
  changesBetween, contentLines, contentOf, fieldKindLabel, identityField, identityKind, identityLabel, maxFields, nameError, nameMax, requiredText, sameContent, sameVersion, templateKindLabel, templateKinds, unitText, type Content,
} from './templateDraft'
import { isValueKind } from './text'
import styles from './documentSettings.module.css'

/** サーバーの今の様式（分かっている限り）。versionCreatedAt が null は、保存した直後で、まだ読み直していない。 */
type Current = Omit<Template, 'versionCreatedAt'> & { readonly versionCreatedAt: string | null }
/** 届いたか分からない要求。分かるまで欄を読むだけにし、これをそのまま送り直す（様式・版を二重に作らない）。 */
type Pending = { readonly step: 'create'; readonly body: NewTemplate } | { readonly step: 'version'; readonly body: NewVersion } | { readonly step: 'name' }

const sameName = '同じ種類に、同じ名前の様式があります（使っているもの）。別の名前にしてください。'
const resend = '［もう一度送って確かめる］を押してください。二重には保存しません。'

export function TemplateEditor({ template, load, onLeave, onDirtyChange }: {
  /** 直す様式。新しく作るときは null。 */
  template: Template | null
  /** 様式の一覧を読み直す（読めなければ null）。 */
  load: () => Promise<readonly Template[] | null>
  onLeave: (templateId: string | null) => void
  onDirtyChange: (dirty: boolean) => void
}) {
  const [current, setCurrent] = useState<Current | null>(template)
  /** 直し始めたときの中身（保存したら、保存した中身）。先に変わった所は、ここから今の版までを出す。 */
  const [opened, setOpened] = useState<Content>(() => (template === null ? { name: '', title: '', fields: [] } : contentOf(template)))
  const [kind, setKind] = useState(template?.kind ?? '')
  const [draft, setDraft] = useState<Content>(opened)
  const [checked, setChecked] = useState(false)
  const [refusedName, setRefusedName] = useState<string | null>(null)
  const [pending, setPending] = useState<Pending | null>(null)
  /** 先に変わった所（409 の後）。null は、断られていない。 */
  const [changes, setChanges] = useState<readonly string[] | null>(null)
  /** 先に変えられたと分かったのに、今の版を読めていない。前に読んだ版を「今の版」と出さず、保存させない。 */
  const [stale, setStale] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const [sending, setSending] = useState(false)
  const [reading, setReading] = useState(false)
  const [editing, setEditing] = useState<TemplateField | 'new' | null>(null)
  const [leaving, setLeaving] = useState(false)
  const [catalog, setCatalog] = useState<ItemCatalog | null>(null)
  const [catalogFailed, setCatalogFailed] = useState(false)
  const [catalogReading, setCatalogReading] = useState(true)
  const alive = useAlive()
  const focus = useResultFocus()
  const denied = useDenied()
  const inFlight = useRef(false)
  /** 知らせや行が替わった時刻。替わった直後の、続けての押しを受けない（409 の後に見ていない版を上書きする・次の欄まで外す）。 */
  const replacedAt = useRef<number | null>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const scrollRef = useRef<HTMLDivElement>(null)
  const titleRef = useRef<HTMLHeadingElement>(null)
  const kindRef = useRef<HTMLSelectElement>(null)
  const nameRef = useRef<HTMLInputElement>(null)
  const paperRef = useRef<HTMLInputElement>(null)
  const rowButtons = useRef(new Map<string, HTMLButtonElement>())

  const readCatalog = useCallback(async () => {
    setCatalogReading(true)
    const r = await outcomeOf(fetchItemCatalog())
    if (!alive.current) return
    setCatalogReading(false)
    setCatalogFailed(r.kind !== 'ok')
    if (r.kind === 'ok') setCatalog(r.value)
    else denied(r)
  }, [alive, denied])
  useEffect(() => {
    titleRef.current?.focus()
    void (async () => {
      await readCatalog()
    })()
  }, [readCatalog])

  const copies = kind === 'care_plan'
  const nextNumber = (current?.versionNumber ?? 0) + 1
  const changed = current === null ? kind !== '' || draft.name !== '' || draft.title !== '' : !sameContent(draft, current)
  const dirty = changed || pending !== null
  useLayoutEffect(() => onDirtyChange(dirty), [onDirtyChange, dirty])

  const say = (messageKind: Message['kind'], lines: readonly string[], get: () => HTMLElement | null | undefined = () => messageRef.current) => {
    replacedAt.current = performance.now()
    setMessage({ kind: messageKind, lines })
    focus.move(get)
  }

  // ---- 保存 ----

  /** 別の職員が先に変えていた：入力を残し、先に変わった所と今の版を出す。自動では送り直さない。 */
  // 「先に変わった所」は面の先頭に出る。下まで送って保存したときも、知らせの案内どおりに見えるように先頭へ送る
  useLayoutEffect(() => {
    if (changes !== null && scrollRef.current !== null) scrollRef.current.scrollTop = 0
  }, [changes])
  const conflict = (found: Template, lead: readonly string[] = []) => {
    // 今の名前が自分の入れた名前と同じなら（自分の変更が済んでいる）、先に変わった所には数えない
    const before = found.name === draft.name.trim() ? { ...opened, name: found.name } : opened
    setPending(null)
    setStale(false)
    setCurrent(found)
    setRefusedName(null)
    // 名前に触っていなければ、今の名前に合わせる（次の保存で、前の名前に戻さない）
    const untouched = draft.name.trim() === before.name.trim()
    if (untouched) setDraft((d) => ({ ...d, name: found.name }))
    if (sameContent(untouched ? { ...draft, name: found.name } : draft, contentOf(found))) {
      setChanges(null)
      setOpened(contentOf(found))
      return say('info', [...lead, `この様式は、先に変えられていました。今の内容（第${found.versionNumber}版）は、あなたの入力と同じです。もう一度保存しなくてかまいません。`])
    }
    setChanges([...changesBetween(before, contentOf(found), catalog, copies), ...(current !== null && current.active !== found.active ? [found.active ? '「使っている」に変わりました' : '「使わない」に変わりました'] : [])])
    say('warning', [...lead, `この様式は、開いた後に、先に変えられていました（今は第${found.versionNumber}版）。あなたの入力は残っていて、まだ版になっていません。下の「先に変わった所」を見て、残す所は欄の表に入れてから、［第${found.versionNumber + 1}版として保存する］を押してください。`])
  }
  const missing = () => say('error', ['この様式は、一覧にありません。設定に戻って、一覧を確かめてください。'])
  const unreadable = (lead: readonly string[]) => {
    setStale(true)
    setPending(null)
    say('error', [...lead, 'この様式は、先に変えられていました。あなたの入力は残っていて、まだ版になっていません。今の版を読み込めませんでした。［今の版を読み直す］を押してください。'])
  }
  /** 断られた・権限がない。前に送った分が届いているかもしれない送り直しなら、結果は分からないままにする。 */
  const refused = (r: { readonly kind: string }, again: boolean, lead: readonly string[], unsaid: string) => {
    const permission = r.kind === 'forbidden' ? [noPermission] : []
    if (again) return say('warning', [...permission, ...lead, `前に送った分が保存されたか、まだ確かめられていません。${resend}`])
    setPending(null)
    say('error', [...permission, ...lead, unsaid])
  }

  const create = async (again: boolean, body: NewTemplate) => {
    const r = await outcomeOf(createTemplate(body))
    if (!alive.current) return
    if (r.kind === 'ok') {
      const saved = { name: body.name, title: body.title, fields: body.fields }
      setPending(null)
      setCurrent({ ...saved, templateId: r.value.templateId, kind: body.kind, active: true, revision: 1, versionNumber: r.value.versionNumber, versionCreatedAt: null })
      setOpened(saved)
      setDraft(saved)
      say('done', [`第${r.value.versionNumber}版を保存しました。医師は、新しい文書でこの様式を選べます。`])
      return void refresh(r.value.templateId, r.value.versionNumber, body.name)
    }
    if (r.kind === 'unknown') {
      setPending({ step: 'create', body })
      return say('warning', [`保存できたか、確かめられませんでした。入力は残っています。${resend}`])
    }
    if (denied(r) && r.kind === 'unauthorized') return
    if (r.kind === 'refused' && r.type === 'template-name-taken') {
      setPending(null)
      setRefusedName(body.name)
      return say('error', [`まだ様式になっていません。${sameName}`], () => nameRef.current)
    }
    refused(r, again, [], '様式は増えていません。入力は残っています。名前・紙の題・欄を確かめて、もう一度押してください。')
  }
  /** 保存した後に、版を作った時刻などを読み直す。間に別の職員が変えていたら使わない（次の保存の 409 で伝える）。 */
  const refresh = async (templateId: string, versionNumber: number, name: string) => {
    const found = (await load())?.find((t) => t.templateId === templateId)
    if (!alive.current || inFlight.current || found === undefined || found.versionNumber !== versionNumber || found.name !== name) return
    setCurrent((c) => (c === null || c.versionNumber !== versionNumber ? c : { ...c, revision: found.revision, active: found.active, versionCreatedAt: found.versionCreatedAt }))
  }

  /** 名前を変える（版の外）。済んだら今の様式を返し、止めたら null。 */
  const rename = async (cur: Current, name: string): Promise<{ readonly cur: Current; readonly line: string } | null> => {
    const r = await outcomeOf(changeTemplate(cur.templateId, { expectedRevision: cur.revision, name }))
    if (!alive.current) return null
    if (r.kind === 'ok') return { cur: { ...cur, name, revision: r.value.revision }, line: `様式の名前を「${name}」に変えました。` }
    if (r.kind === 'refused' && r.type === 'template-name-taken') {
      setPending(null)
      setRefusedName(name)
      say('error', [`何も変えていません。入力は残っています。${sameName}`], () => nameRef.current)
      return null
    }
    const moved = r.kind === 'refused' && (r.type === 'version-conflict' || r.status === 404)
    if (r.kind !== 'unknown' && !moved) {
      if (denied(r) && r.kind === 'unauthorized') return null
      refused(r, pending !== null, [], '何も変えていません。入力は残っています。')
      return null
    }
    // 応答が届かない・先に変えられた：今の名前を読んで決める（自分の前の変更が済んでいたら、同じ名前になっている）
    const list = await load()
    if (!alive.current) return null
    if (list === null) {
      if (moved && pending === null) unreadable([])
      else {
        setPending({ step: 'name' })
        say('warning', [`様式の名前を変えられたか、確かめられませんでした。入力は残っています。${resend}`])
      }
      return null
    }
    const found = list.find((t) => t.templateId === cur.templateId)
    if (found === undefined) {
      setPending(null)
      missing()
      return null
    }
    if (found.name === name) {
      const line = `様式の名前は「${name}」になっています。`
      if (found.versionNumber === cur.versionNumber) return { cur: found, line }
      conflict(found, [line])
      return null
    }
    if (moved || found.revision !== cur.revision) {
      conflict(found)
      return null
    }
    setPending(null)
    say('warning', [`様式の名前を変えられたか、確かめられませんでした。読み直したところ、今の名前は「${found.name}」のままです。入力は残っています。もう一度［第${nextNumber}版として保存する］を押してください。`])
    return null
  }

  const change = async (start: Current) => {
    const name = draft.name.trim()
    let cur = start
    let lead: readonly string[] = []
    if (pending?.step !== 'version' && name !== cur.name) {
      const done = await rename(cur, name)
      if (done === null) return
      cur = done.cur
      lead = [done.line]
      setCurrent(cur)
      setOpened((o) => ({ ...o, name }))
      setPending(null)
    }
    const again = pending?.step === 'version'
    if (!again && sameVersion(draft, cur)) {
      setDraft((d) => ({ ...d, name }))
      setChanges(null)
      return say('done', [...(lead.length === 0 ? [`様式の名前は「${name}」になっています。`] : lead), `紙の題と欄は変えていないので、版は第${cur.versionNumber}版のままです。`])
    }
    const body = again ? pending.body : { requestId: crypto.randomUUID(), expectedVersion: cur.versionNumber, title: draft.title.trim(), fields: draft.fields }
    const r = await outcomeOf(addVersion(cur.templateId, body))
    if (!alive.current) return
    if (r.kind === 'ok') {
      const saved = { name: cur.name, title: body.title, fields: body.fields }
      setPending(null)
      setCurrent({ ...cur, ...saved, versionNumber: r.value.versionNumber, versionCreatedAt: null })
      setOpened(saved)
      setDraft(saved)
      setChanges(null)
      say('done', [...lead, `第${r.value.versionNumber}版を保存しました。新しい文書は、この版で始まります。`])
      return void refresh(cur.templateId, r.value.versionNumber, cur.name)
    }
    if (r.kind === 'unknown') {
      setPending({ step: 'version', body })
      return say('warning', [...lead, `第${body.expectedVersion + 1}版を保存できたか、確かめられませんでした。入力は残っています。${resend}`])
    }
    // 送り直しの照らしは版の番号より先なので、version-conflict なら、前に送った分も入っていない
    if (r.kind === 'refused' && (r.type === 'version-conflict' || r.status === 404)) {
      const list = await load()
      if (!alive.current) return
      if (list === null) return unreadable(lead)
      const found = list.find((t) => t.templateId === cur.templateId)
      return found === undefined ? missing() : conflict(found, lead)
    }
    if (denied(r) && r.kind === 'unauthorized') return
    refused(r, again, lead, '紙の題と欄は、まだ版になっていません。入力は残っています。欄を確かめて、もう一度押してください。')
  }

  const nameWrong = nameError(draft.name, '様式の名前') ?? (refusedName !== null && refusedName === draft.name.trim() ? sameName : null)
  const titleWrong = nameError(draft.title, '紙の題')
  const kindWrong = current === null && kind === '' ? '種類を選んでください。' : null
  const fieldsWrong = kind !== 'care_plan' && draft.fields.some((f) => f.kind === 'plan_round') ? '「初回・継続」の欄は、療養計画書だけで使えます。この欄を外してください。' : null

  const save = async () => {
    if (inFlight.current) return
    if (pending === null) {
      if (stale || (current !== null && !changed)) return
      setChecked(true)
      if (kindWrong !== null) return kindRef.current?.focus()
      if (nameWrong !== null) return nameRef.current?.focus()
      if (titleWrong !== null) return paperRef.current?.focus()
      if (fieldsWrong !== null) {
        // 直す欄は表の中で、面を上へ送っていると見えない。いつも見える知らせに出す（UI-6-9）
        focus.mark()
        return say('error', [`まだ保存していません。${fieldsWrong}`])
      }
    }
    inFlight.current = true
    focus.mark()
    setMessage(null)
    setSending(true)
    if (current !== null) await change(current)
    else if (pending?.step === 'create') await create(true, pending.body)
    else await create(false, { requestId: crypto.randomUUID(), kind, name: draft.name.trim(), title: draft.title.trim(), fields: draft.fields })
    if (!alive.current) return
    inFlight.current = false
    setSending(false)
  }
  /** 今の版を読み直す（409 の後に読めなかったとき）。 */
  const readCurrent = async () => {
    if (inFlight.current || current === null) return
    inFlight.current = true
    focus.mark()
    setReading(true)
    const list = await load()
    if (!alive.current) return
    inFlight.current = false
    setReading(false)
    if (list === null) return unreadable([])
    const found = list.find((t) => t.templateId === current.templateId)
    if (found === undefined) return missing()
    conflict(found)
  }

  // ---- 欄 ----

  const locked = sending || pending !== null
  const moveRow = (index: number, by: -1 | 1) => {
    const key = draft.fields[index]!.fieldKey
    const to = index + by
    setDraft((d) => {
      const fields = [...d.fields]
      ;[fields[index], fields[to]] = [fields[to]!, fields[index]!]
      return { ...d, fields }
    })
    // 動いた行のボタンに留める。端に着いて押せなくなったら、逆向きのボタンへ
    focus.mark()
    const atEnd = to === 0 || to === draft.fields.length - 1
    focus.move(() => rowButtons.current.get(`${key}/${(by === -1) !== atEnd ? 'up' : 'down'}`))
  }
  const removeRow = (f: TemplateField) => {
    setDraft((d) => ({ ...d, fields: d.fields.filter((x) => x.fieldKey !== f.fieldKey) }))
    focus.mark()
    say('info', [`「${f.label}」の欄を外しました。保存するまで、様式は変わりません。`])
  }
  const commit = (f: TemplateField) => {
    setDraft((d) => ({ ...d, fields: editing === 'new' ? [...d.fields, f] : d.fields.map((x) => (x.fieldKey === f.fieldKey ? f : x)) }))
    setEditing(null)
  }
  const buttonRef = (key: string) => (el: HTMLButtonElement | null) => {
    if (el === null) rowButtons.current.delete(key)
    else rowButtons.current.set(key, el)
  }
  const at = (f: TemplateField) => draft.fields.findIndex((x) => x.fieldKey === f.fieldKey)
  const columns: readonly Column<TemplateField>[] = [
    // 1行ずつの文は、同じ文が並びうる（項目の名前を読めない間の、同じ符号の2つの会社）。文を key にすると、読めた後に古い行が残る。
    { key: 'no', header: '順', numeric: true, cell: (f) => at(f) + 1 },
    { key: 'label', header: '欄の名前', cell: (f) => <span className={styles.block}>{f.label}</span> },
    { key: 'kind', header: '種類', cell: (f) => fieldKindLabel(f.kind) },
    { key: 'unit', header: '単位', cell: (f) => (isValueKind(f.kind) ? unitText(f.unitText) : '―') },
    {
      key: 'content', header: '何を載せるか',
      cell: (f) => contentLines(f, catalog, copies).map((line, i) => (
        <span key={i} className={styles.block}>
          {line}
        </span>
      )),
    },
    { key: 'required', header: '必須', noWrap: true, cell: requiredText },
    {
      key: 'order', header: '並び', noWrap: true,
      cell: (f) => (
        <span className={styles.acts}>
          <Button ref={buttonRef(`${f.fieldKey}/up`)} variant="quiet" disabled={locked || at(f) === 0} onClick={() => moveRow(at(f), -1)}>
            上へ
          </Button>
          <Button ref={buttonRef(`${f.fieldKey}/down`)} variant="quiet" disabled={locked || at(f) === draft.fields.length - 1} onClick={() => moveRow(at(f), 1)}>
            下へ
          </Button>
        </span>
      ),
    },
    {
      key: 'act', header: '操作', noWrap: true,
      cell: (f) =>
        f.kind === identityKind ? (
          <span className={styles.sub}>
            外せません
            <wbr />
            （すべての紙に載せます）
          </span>
        ) : (
          <span className={styles.acts}>
            <Button variant="quiet" disabled={locked} onClick={() => setEditing(f)}>
              直す
            </Button>
            <Button
              variant="quiet" className={styles.apart} disabled={locked}
              onClick={(e) => {
                if (takesPress(replacedAt, e.detail)) removeRow(f)
              }}
            >
              外す
            </Button>
          </span>
        ),
    },
  ]

  const known = editing === null || editing === 'new' ? [] : [...editing.choices, ...(opened.fields.find((f) => f.fieldKey === editing.fieldKey)?.choices ?? [])]
  const leave = () => onLeave(current?.templateId ?? null)
  const unchangedText = current === null ? '' : `書いている途中の文書と確定した文書は、第${current.versionNumber}版のまま変わりません。`
  return (
    <section aria-labelledby="template-editor-title" className={styles.screen}>
      <div className={styles.head}>
        <h1 ref={titleRef} tabIndex={-1} id="template-editor-title" className={styles.title}>
          {current === null ? '新しい様式を作る' : `文書の様式を直す：${current.name}`}
        </h1>
        {current !== null && <span>{stale ? '今の版：読み込めていません' : `今の版：第${current.versionNumber}版${current.versionCreatedAt === null ? '' : `（${formatDateOf(current.versionCreatedAt)}）`}`}</span>}
        <span className={styles.spacer} />
        <Button className={styles.back} disabled={sending} onClick={() => (dirty ? setLeaving(true) : leave())}>
          設定に戻る
        </Button>
      </div>
      {(message !== null || stale) && (
        <div className={styles.message}>
          <Messages ref={messageRef} message={message} failure={null} what="様式" reading={reading} onRead={() => undefined} />
        </div>
      )}
      <div ref={scrollRef} className={styles.scroll}>
        <div className={styles.panels}>
          {changes !== null && changes.length > 0 && (
            <Panel title="先に変わった所" variant="card">
              <div className={styles.gap}>
                <p>今の版で、あなたが開いたときと違う所です。このまま保存すると、下の表の内容に置き換わります。</p>
                <ul className={styles.changes}>
                  {changes.map((line, i) => (
                    <li key={i}>{line}</li>
                  ))}
                </ul>
              </div>
            </Panel>
          )}
          <Panel title="様式" variant="card">
            <div className={styles.names}>
              <TextField
                ref={nameRef} label="様式の名前" hint={`医師が選ぶときの名前。${nameMax}文字まで。`} fill className={styles.wide} autoComplete="off" value={draft.name} readOnly={locked} error={checked || refusedName !== null ? nameWrong : null}
                onChange={(e) => setDraft((d) => ({ ...d, name: e.target.value }))}
              />
              <TextField ref={paperRef} label="紙の題" hint={`紙の一番上に出る題。${nameMax}文字まで。`} fill className={styles.wide} autoComplete="off" value={draft.title} readOnly={locked} error={checked ? titleWrong : null} onChange={(e) => setDraft((d) => ({ ...d, title: e.target.value }))} />
              {current === null ? (
                <SelectField
                  ref={kindRef} label="種類" hint="保存した後は変えられません。" value={kind} disabled={locked} error={checked ? kindWrong : null}
                  onChange={(e) => {
                    setKind(e.target.value)
                    if (fieldsWrong !== null) setMessage(null) // 種類を戻して直したときに、「外してください」を残さない
                    if (draft.fields.length === 0) setDraft((d) => ({ ...d, fields: [identityField()] }))
                  }}
                >
                  <option value="">選んでください</option>
                  {templateKinds.map((k) => (
                    <option key={k.kind} value={k.kind}>
                      {k.label}
                    </option>
                  ))}
                </SelectField>
              ) : (
                <p>{`${templateKindLabel(kind)}の様式（種類は変えられません）`}</p>
              )}
            </div>
          </Panel>
          <Panel title="紙に載せる欄" variant="card">
            <div className={styles.gap}>
              {kind === '' ? (
                <p>{`種類を選ぶと、「${identityLabel}」の欄から始まり、ほかの欄を足せます。`}</p>
              ) : (
                <>
                  {catalogFailed && (
                    <div className={styles.line}>
                      <span>検査の項目と予診の項目を読み込めませんでした。ほかの所は直して保存できます（検査の欄の中身は、前のまま残ります）。</span>
                      <Button busy={catalogReading} busyText="読み込んでいます…" onClick={() => void readCatalog()}>
                        項目を読み直す
                      </Button>
                    </div>
                  )}
                  <Table caption="紙に載せる欄" captionHidden columns={columns} rows={draft.fields} rowKey={(f) => f.fieldKey} rowLabel={(f) => f.label} emptyText="欄がありません。" />
                  {checked && fieldsWrong !== null && <p className={styles.error}>{fieldsWrong}</p>}
                  <div className={styles.line}>
                    <Button disabled={locked || draft.fields.length >= maxFields} disabledReason={draft.fields.length >= maxFields ? `欄は${maxFields}までです。` : undefined} onClick={() => setEditing('new')}>
                      欄を足す
                    </Button>
                    {draft.fields.some((f) => f.valueOrigin === 'lab') && <span>検査結果の欄は、欄の名前と検査の項目の名前が同じものを指すかを、保存の前に見比べてください。</span>}
                  </div>
                </>
              )}
            </div>
          </Panel>
        </div>
      </div>
      <div className={styles.foot}>
        <div className={styles.note}>
          {pending !== null ? (
            <p>保存できたか分かるまで、内容は変えられません。</p>
          ) : stale ? (
            <p>今の版を読み直すまで、保存できません。</p>
          ) : current === null ? (
            <p>保存すると第1版になり、医師が新しい文書で選べます。</p>
          ) : (
            <p>
              {unchangedText}
              {changed && sameVersion(draft, current) ? '様式の名前だけを変えたときは、版は増えません。' : ''}
            </p>
          )}
        </div>
        {stale ? (
          <Button variant="primary" busy={reading} busyText="読み込んでいます…" onClick={() => void readCurrent()}>
            今の版を読み直す
          </Button>
        ) : (
          <Button
            variant="primary" busy={sending} busyText={pending === null ? '保存しています…' : '確かめています…'} disabled={pending === null && current !== null && !changed} disabledReason="変えた所がありません。"
            onClick={(e) => {
              if (takesPress(replacedAt, e.detail)) void save()
              else messageRef.current?.focus() // 押しでボタンに移ったフォーカスを、読むべき知らせへ戻す（続けての Enter で、読まずに上書きしない）
            }}
          >
            {pending === null ? `第${nextNumber}版として保存する` : 'もう一度送って確かめる'}
          </Button>
        )}
      </div>
      {editing !== null && (
        <TemplateFieldDialog
          templateKind={kind} fields={draft.fields} field={editing === 'new' ? null : editing} known={known} catalog={catalog} catalogFailed={catalogFailed} reading={catalogReading} onReadCatalog={() => void readCatalog()} onCancel={() => setEditing(null)}
          onCommit={commit}
        />
      )}
      {leaving && (
        <Dialog title="保存していない入力" onCancel={() => setLeaving(false)}>
          <DialogBody label="確かめる内容">
            <p>{pending === null ? '保存していない入力があります。入力を捨てて、一覧に戻りますか。' : 'この様式を保存できたか、まだ確かめられていません。戻ると、一覧で今の版を確かめられます。ここの入力は捨てます。'}</p>
          </DialogBody>
          <DialogActions cancel={<Button onClick={() => setLeaving(false)}>やめる</Button>} action={<Button variant="heavy" onClick={leave}>入力を捨てて戻る</Button>} />
        </Dialog>
      )}
    </section>
  )
}
