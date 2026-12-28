// 文書の設定（管理者。#550 の E2c。docs/specs/documents.md 7.2・7.3・12節・20.12・29節）。REQ-330・332・333。
// 文書の様式の一覧・渡し方・見直しの月数の3つの区画。様式を直す画面（TemplateEditor）は、この画面の中で入れ替えて出す（一覧は隠すだけで、ほかの区画の書きかけを残す）。
// 患者の情報は読まない・出さない。403 は、読みでも書き込みでもセッションを問い直す。
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { takesPress } from '../patients/pressGuard'
import { noPermission } from '../questionnaires/text'
import { Button, Dialog, DialogActions, DialogBody, formatDateOf, Panel, StateLabel, Table, ZeroLook, type Column } from '../ui'
import { HandoverMethodsPanel } from './HandoverMethodsPanel'
import { ReviewMonthsPanel } from './ReviewMonthsPanel'
import { TemplateEditor } from './TemplateEditor'
import { changeTemplate, fetchTemplates, outcomeOf, type Template } from './settingsApi'
import { useAlive, useDenied, useResultFocus } from './settingsHooks'
import { Messages, type Message, type ReadFailure } from './settingsParts'
import { templateKindLabel } from './templateDraft'
import styles from './documentSettings.module.css'

export function DocumentSettingsScreen({ canUpdate, onDirtyChange }: { canUpdate: boolean; onDirtyChange: (dirty: boolean) => void }) {
  const [templates, setTemplates] = useState<readonly Template[] | null>(null)
  const [failure, setFailure] = useState<ReadFailure | null>(null)
  const [reading, setReading] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  /** 直している様式（作るときは null を持つ）。 */
  const [editing, setEditing] = useState<{ readonly template: Template | null } | null>(null)
  /** 使わない様式にする前の確かめ。 */
  const [asking, setAsking] = useState<Template | null>(null)
  const [sending, setSending] = useState<string | null>(null)
  const [editorDirty, setEditorDirty] = useState(false)
  const [methodsDirty, setMethodsDirty] = useState(false)
  const [monthsDirty, setMonthsDirty] = useState(false)
  const alive = useAlive()
  const focus = useResultFocus()
  const denied = useDenied()
  const inFlight = useRef(false)
  const readNumber = useRef(0)
  const replacedAt = useRef<number | null>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const titleRef = useRef<HTMLHeadingElement>(null)
  const cancelRef = useRef<HTMLButtonElement>(null)
  const activeButtons = useRef(new Map<string, HTMLButtonElement>())
  const editButtons = useRef(new Map<string, HTMLButtonElement>())

  /** 一覧を読む。読めなければ null（前に読めた一覧は、変えられない形で残す）。後から始めた読みがあれば、応答を使わない。 */
  const load = useCallback(async (): Promise<readonly Template[] | null> => {
    const mine = ++readNumber.current
    setReading(true)
    const r = await outcomeOf(fetchTemplates())
    if (!alive.current || readNumber.current !== mine) return null
    setReading(false)
    if (r.kind === 'ok') {
      setTemplates(r.value)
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

  const dirty = (editing !== null && editorDirty) || methodsDirty || monthsDirty
  useLayoutEffect(() => onDirtyChange(dirty), [onDirtyChange, dirty])
  useLayoutEffect(() => () => onDirtyChange(false), [onDirtyChange])

  const say = (kind: Message['kind'], lines: readonly string[], get: () => HTMLElement | null | undefined) => {
    replacedAt.current = performance.now()
    setMessage({ kind, lines })
    focus.move(get)
  }

  const change = async (t: Template, active: boolean) => {
    if (inFlight.current) return
    inFlight.current = true
    focus.mark()
    setMessage(null)
    setSending(t.templateId)
    const r = await outcomeOf(changeTemplate(t.templateId, { expectedRevision: t.revision, active }))
    if (!alive.current) return
    setAsking(null)
    const list = r.kind === 'unauthorized' ? null : await load()
    if (!alive.current) return
    const now = list?.find((x) => x.templateId === t.templateId)
    const top = () => messageRef.current
    const row = () => activeButtons.current.get(t.templateId) ?? messageRef.current
    const state = (on: boolean) => (on ? '使っている' : '使わない')
    if (r.kind === 'ok') say('done', [active ? `「${t.name}」を、また使えるようにしました。` : `「${t.name}」を、使わない様式にしました。`], row)
    else if (r.kind === 'forbidden') {
      denied(r)
      say('error', [noPermission, `「${t.name}」は変えていません。`], top)
    } else if (denied(r)) setMessage(null)
    else if (r.kind === 'unknown') {
      if (now?.active === active) say('info', [`「${now.name}」は、今「${state(active)}」になっています。`], row)
      else say('warning', [`「${t.name}」を変えられたか、確かめられませんでした。`, now === undefined ? '［読み直す］を押して、今の状態を確かめてください。' : `読み直したところ、まだ「${state(now.active)}」です。変えるときは、もう一度押してください。`], top)
    } else if (r.kind === 'refused' && r.type === 'template-name-taken') say('error', [`「${t.name}」は、使わないままです。同じ種類に、同じ名前の様式を使っています。どちらかの名前を直してから、もう一度［また使う］を押してください。`], top)
    else if (now !== undefined && now.active === active) say('info', [`「${now.name}」は、先に変えられていて、今「${state(active)}」です。もう一度押さなくてかまいません。`], row)
    else say('warning', [`「${t.name}」は、先に変えられていました。あなたの操作では変えていません。`, now === undefined ? '今の一覧を確かめてください。' : `今は、名前「${now.name}」・第${now.versionNumber}版・「${state(now.active)}」です。確かめてから、もう一度押してください。`], top)
    inFlight.current = false
    setSending(null)
  }

  const open = (template: Template | null) => {
    setMessage(null)
    setEditing({ template })
  }
  const closeEditor = (templateId: string | null) => {
    setEditing(null)
    setEditorDirty(false)
    void load()
    focus.mark()
    focus.move(() => (templateId === null ? null : editButtons.current.get(templateId)) ?? titleRef.current)
  }
  const keep = (map: typeof editButtons, id: string) => (el: HTMLButtonElement | null) => {
    if (el === null) map.current.delete(id)
    else map.current.set(id, el)
  }

  const usable = canUpdate && failure === null
  const columns: readonly Column<Template>[] = [
    { key: 'name', header: '様式の名前', cell: (t) => <span className={styles.block}>{t.name}</span> },
    { key: 'kind', header: '種類', noWrap: true, cell: (t) => templateKindLabel(t.kind) },
    { key: 'version', header: '今の版', noWrap: true, cell: (t) => `第${t.versionNumber}版（${formatDateOf(t.versionCreatedAt)}）` },
    { key: 'state', header: '状態', noWrap: true, cell: (t) => <StateLabel kind={t.active ? 'plain' : 'voided'}>{t.active ? '使っている' : '使わない'}</StateLabel> },
    ...(usable
      ? [{
          key: 'act', header: '操作', noWrap: true,
          cell: (t: Template) => (
            <span className={styles.acts}>
              <Button
                ref={keep(editButtons, t.templateId)} variant="quiet" disabled={sending !== null}
                onClick={(e) => {
                  if (takesPress(replacedAt, e.detail)) open(t)
                }}
              >
                直す
              </Button>
              <Button
                ref={keep(activeButtons, t.templateId)} variant="quiet" className={styles.apart} disabled={sending !== null || reading} busy={sending === t.templateId} busyText="変えています…"
                onClick={(e) => {
                  if (!takesPress(replacedAt, e.detail)) return
                  if (t.active) setAsking(t)
                  else void change(t, true)
                }}
              >
                {t.active ? '使わない様式にする' : 'また使う'}
              </Button>
            </span>
          ),
        }]
      : []),
  ]
  return (
    <ZeroLook>
      <section aria-labelledby="document-settings-title" className={styles.screen} hidden={editing !== null}>
        <div className={styles.head}>
          <h1 ref={titleRef} tabIndex={-1} id="document-settings-title" className={styles.title}>
            文書の設定
          </h1>
        </div>
        <div className={styles.scroll}>
          <div className={styles.panels}>
            <Panel title="文書の様式" variant="card" headingRef={headingRef}>
              <div className={styles.gap}>
                <Messages
                  ref={messageRef} message={message} failure={failure} what="文書の様式" reading={reading}
                  onRead={() => {
                    focus.mark()
                    setMessage(null)
                    void load().then(() => alive.current && focus.move(() => messageRef.current ?? headingRef.current))
                  }}
                />
                {templates === null && failure === null && <p role="status">文書の様式を読み込んでいます…</p>}
                {templates !== null && failure === null && templates.length === 0 && <p>文書の様式がありません。作るまで、医師は文書を書けません。</p>}
                {templates !== null && templates.length > 0 && <Table caption="文書の様式の一覧" captionHidden columns={columns} rows={templates} rowKey={(t) => t.templateId} rowLabel={(t) => t.name} emptyText="" />}
                {usable && templates !== null && (
                  <div>
                    <Button
                      disabled={sending !== null}
                      onClick={(e) => {
                        if (takesPress(replacedAt, e.detail)) open(null)
                      }}
                    >
                      新しい様式を作る
                    </Button>
                  </div>
                )}
              </div>
            </Panel>
            <HandoverMethodsPanel canUpdate={canUpdate} onDirtyChange={setMethodsDirty} />
            <ReviewMonthsPanel canUpdate={canUpdate} onDirtyChange={setMonthsDirty} />
            {!canUpdate && <p>変えられるのは、設定を変える権限のある管理者です。</p>}
          </div>
        </div>
      </section>
      {editing !== null && <TemplateEditor template={editing.template} load={load} onLeave={closeEditor} onDirtyChange={setEditorDirty} />}
      {asking !== null && (
        <Dialog title="使わない様式にする" onCancel={sending === null ? () => setAsking(null) : undefined} initialFocus={cancelRef}>
          <DialogBody label="確かめる内容">
            <div className={styles.gap}>
              <p>{`様式：${asking.name}（${templateKindLabel(asking.kind)}）`}</p>
              <p>新しい文書に選べなくなります。書いている途中の文書と確定した文書は変わりません。</p>
            </div>
          </DialogBody>
          <DialogActions
            cancel={
              <Button ref={cancelRef} disabled={sending !== null} onClick={() => setAsking(null)}>
                やめる
              </Button>
            }
            action={
              <Button variant="heavy" busy={sending !== null} busyText="変えています…" onClick={() => void change(asking, false)}>
                使わない様式にする
              </Button>
            }
          />
        </Dialog>
      )}
    </ZeroLook>
  )
}
