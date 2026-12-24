// 検査会社の設定（LA1。管理者。docs/specs/lab-results-import.md 13.10・7.8。見本 design/mocks/li-sources.html）。
// 符号と形式は登録した後に変えられないので、入れる前から欄の下に書く。名前と「使う／使わない」は行の中で直す（戻せるので、確かめの窓は出さない）。
import { useCallback, useContext, useEffect, useRef, useState, type FormEvent } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type ApiResult } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { Button, formatDateTime, Notice, Panel, SelectField, StateLabel, TextField, ZeroLook } from '../ui'
import { createSource, getSources, sourceFormat, updateSource, type LabSource } from './api'
import styles from './labMatching.module.css'
import { NoticeArea } from './parts'
import { useAlive } from './reader'

const formatName = (code: string) => (code === sourceFormat ? '架空の形式（第1版）' : `不明な形式（${code}）`)

type Editing = { readonly sourceId: string; readonly name: string; readonly active: boolean }

type Message = { readonly kind: 'done' | 'error'; readonly text: string }

const forbiddenText = 'この操作の権限がありません。必要なら管理者に頼んでください。'

export function LabSourcesScreen({ canUpdate }: { canUpdate: boolean }) {
  const env = useContext(PatientsEnvContext)
  const alive = useAlive()
  const [sources, setSources] = useState<readonly LabSource[] | null>(null)
  const [failed, setFailed] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const [editing, setEditing] = useState<Editing | null>(null)
  const [editError, setEditError] = useState<string | null>(null)
  const [code, setCode] = useState('')
  const [name, setName] = useState('')
  const [codeError, setCodeError] = useState<string | null>(null)
  const [nameError, setNameError] = useState<string | null>(null)
  const [sending, setSending] = useState<'create' | 'update' | null>(null)
  const inFlight = useRef(false)
  const messageRef = useRef<HTMLDivElement>(null)
  // 知らせが出たら、そこへフォーカスを移す（［保存］は行から消えるので、body に落とさない。UI-7-6）。
  useEffect(() => {
    if (message !== null) messageRef.current?.focus()
  }, [message])

  const load = useCallback(async () => {
    try {
      const r = await getSources()
      if (r.ok) setSources(r.value)
      setFailed(!r.ok)
    } catch (e) {
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) env.onForbidden()
      setFailed(true)
    }
  }, [env])
  useEffect(() => {
    void (async () => {
      await load()
    })()
  }, [load])

  /** 送る。応答がない・5xx は、記録されたか分からないので、読み直して確かめてもらう。 */
  const write = async (what: 'create' | 'update', request: () => Promise<ApiResult<null>>, done: string, refused: (type: string, errors: Readonly<Record<string, string>>) => void) => {
    if (inFlight.current) return
    inFlight.current = true
    setSending(what)
    setMessage(null)
    setCodeError(null)
    setNameError(null)
    setEditError(null)
    const unknown: Message = { kind: 'error', text: '保存できたか、確かめられませんでした。読み直した表で確かめてから、もう一度操作してください。' }
    try {
      const r = await request()
      if (!alive.current) return
      if (r.ok) {
        if (what === 'create') {
          setCode('')
          setName('')
        } else setEditing(null)
        await load()
        setMessage({ kind: 'done', text: done })
      } else if (r.problem.status >= 500) {
        await load()
        setMessage(unknown)
      } else refused(r.problem.type, r.problem.errors)
    } catch (e) {
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      else if (e instanceof ForbiddenError) {
        env.onForbidden()
        setMessage({ kind: 'error', text: forbiddenText })
      } else {
        await load()
        setMessage(unknown)
      }
    } finally {
      inFlight.current = false
      setSending(null)
    }
  }

  const create = (e: FormEvent) => {
    e.preventDefault()
    void write('create', () => createSource(code.trim(), name.trim()), `検査会社「${name.trim()}」（${code.trim()}）を登録しました。`, (type, errors) => {
      if (type === 'lab-result-source-code-taken') setCodeError('この符号は、もう使われています。')
      else if (errors.code === undefined && errors.name === undefined) setMessage({ kind: 'error', text: '登録していません。入力を確かめて、もう一度［登録する］を押してください。' })
      else {
        setCodeError(errors.code ?? null)
        setNameError(errors.name ?? null)
      }
    })
  }

  const save = (e: Editing, source: LabSource) =>
    void write('update', () => updateSource(e.sourceId, e.name.trim(), e.active), `検査会社「${e.name.trim()}」（${source.code}）を保存しました。`, (_, errors) =>
      setEditError(errors.name ?? '保存していません。入力を確かめて、もう一度［保存］を押してください。'),
    )

  return (
    <section aria-labelledby="lab-sources-title" className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id="lab-sources-title" className={styles.title}>
            検査会社
          </h1>
        </div>
        <div className={styles.scroll}>
          {message !== null && (
            <NoticeArea ref={messageRef}>
              <Notice kind={message.kind}>{message.text}</Notice>
            </NoticeArea>
          )}
          {failed && (
            <NoticeArea>
              <Notice kind="error">
                <span className={styles.line}>
                  <span>検査会社の登録を読み込めませんでした（登録がないのではありません）。{sources !== null && '下は、前に読んだ内容です。'}</span>
                  <Button onClick={() => void load()}>もう一度読み込む</Button>
                </span>
              </Notice>
            </NoticeArea>
          )}
          {sources === null && !failed && (
            <p role="status" className={styles.message}>
              検査会社の登録を読み込んでいます…
            </p>
          )}
          <div className={styles.panels}>
            {sources !== null && (
              <Panel title="登録した検査会社" variant="card">
                <div className={styles.gap}>
                  {sources.length === 0 ? (
                    <p>検査会社が登録されていません。登録するまで、検査結果のファイルを取り込めません。</p>
                  ) : (
                    <div className={styles.tableScroll}>
                      <table className={styles.table}>
                        <thead>
                          <tr>
                            <th scope="col">符号</th>
                            <th scope="col">名前</th>
                            <th scope="col">形式</th>
                            <th scope="col">状態</th>
                            <th scope="col">変えた日時</th>
                            {canUpdate && <th scope="col">操作</th>}
                          </tr>
                        </thead>
                        <tbody>
                          {sources.map((s) => {
                            const e = editing?.sourceId === s.sourceId ? editing : null
                            return (
                              <tr key={s.sourceId}>
                                <td className={styles.mono}>{s.code}</td>
                                <td>
                                  {e === null ? (
                                    s.name
                                  ) : (
                                    <TextField
                                      label={`${s.code} の名前`}
                                      labelHidden
                                      autoFocus
                                      value={e.name}
                                      readOnly={sending !== null}
                                      error={editError}
                                      onChange={(x) => setEditing({ ...e, name: x.target.value })}
                                    />
                                  )}
                                </td>
                                <td>{formatName(s.format)}</td>
                                <td>
                                  {e === null ? (
                                    <StateLabel kind={s.active ? 'plain' : 'voided'}>{s.active ? '使う' : '使わない'}</StateLabel>
                                  ) : (
                                    <span className={styles.cell}>
                                      <SelectField label={`${s.code} を使うか`} labelHidden value={e.active ? 'on' : 'off'} disabled={sending !== null} onChange={(x) => setEditing({ ...e, active: x.target.value === 'on' })}>
                                        <option value="on">使う</option>
                                        <option value="off">使わない</option>
                                      </SelectField>
                                      {!e.active && <span>この検査会社のファイルは、取り込めなくなります。取り込んだ結果は残ります。</span>}
                                    </span>
                                  )}
                                </td>
                                <td className={styles.nowrap}>{formatDateTime(s.updatedAt)}</td>
                                {canUpdate && (
                                  <td>
                                    {e === null ? (
                                      <Button
                                        disabled={editing !== null}
                                        onClick={() => {
                                          setMessage(null)
                                          setEditError(null)
                                          setEditing({ sourceId: s.sourceId, name: s.name, active: s.active })
                                        }}
                                      >
                                        変える
                                      </Button>
                                    ) : (
                                      <span className={styles.line}>
                                        <Button variant="primary" disabled={e.name.trim() === ''} busy={sending === 'update'} busyText="保存しています…" onClick={() => save(e, s)}>
                                          保存
                                        </Button>
                                        <Button
                                          disabled={sending !== null}
                                          onClick={() => {
                                            setEditing(null)
                                            setEditError(null)
                                          }}
                                        >
                                          やめる
                                        </Button>
                                      </span>
                                    )}
                                  </td>
                                )}
                              </tr>
                            )
                          })}
                        </tbody>
                      </table>
                    </div>
                  )}
                  {sources.length > 0 && <p className={styles.sub}>「使わない」にした検査会社のファイルは、取り込めません。取り込んだ結果は残ります。</p>}
                </div>
              </Panel>
            )}
            <Panel title="検査会社を登録する" variant="card">
              <div className={styles.gap}>
                {canUpdate && (
                  <form className={styles.form} onSubmit={create}>
                    <TextField label="符号" hint="英大文字と数字 2〜8文字。ファイルの1行目に書かれているもの" value={code} readOnly={sending !== null} error={codeError} onChange={(e) => {
                      setCode(e.target.value)
                      setCodeError(null)
                    }} />
                    <TextField label="名前" hint="60文字まで。取り込みと結果の画面に出ます" value={name} readOnly={sending !== null} error={nameError} onChange={(e) => {
                      setName(e.target.value)
                      setNameError(null)
                    }} />
                    <SelectField label="形式" hint="検査会社から届くファイルの形" value={sourceFormat} onChange={() => undefined}>
                      <option value={sourceFormat}>{formatName(sourceFormat)}</option>
                    </SelectField>
                    <Button type="submit" variant="primary" disabled={code.trim() === '' || name.trim() === ''} busy={sending === 'create'} busyText="登録しています…">
                      登録する
                    </Button>
                  </form>
                )}
                <p>
                  <strong>符号と形式は、登録した後は変えられません。</strong>
                </p>
                {!canUpdate && <p>登録と変更は、設定を変える権限のある管理者が行います。</p>}
              </div>
            </Panel>
          </div>
        </div>
      </ZeroLook>
    </section>
  )
}
