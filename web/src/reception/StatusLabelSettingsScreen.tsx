// 受付の状態の名前の設定（管理者。docs/specs/reception-list-remaining.md 14.9、REQ-105 の4、HZ-164。見本 design/mocks/rl-settings.html）。
// 読み物の型。7つの状態をいつも並べ、既定の名前・今の名前・新しい名前を同じ行で見比べる。近い名前（ほかの状態の名前と同じ・含む・含まれる）と
// 絞り込みの組の名前は画面でも止める（補助。同じ規則はサーバーの検証にもある。6.3 の 6・7）。保存は確かめの窓で前後を並べてから。
// 名前は画面に出すだけで、符号（状態の意味・会計連携に送る内容）は変わらない。
import { useEffect, useRef, useState } from 'react'
import { useFailureText } from '../patients/env'
import { useReportUnsaved } from '../shell/unsaved'
import { Button, Dialog, DialogActions, DialogBody, formatTime, Notice, ScreenHead, ScreenSub, TextArea, TextField } from '../ui'
import { encounterStatuses, fetchStatusLabelsSetting, putStatusLabels, type EncounterStatus, type StatusLabels, type StatusLabelsSetting } from './api'
import { statusLabels as defaultLabels } from './format'
import styles from './StatusLabelSettingsScreen.module.css'
import { normalizeStatusLabel as normalize, STATUS_LABEL_MAX as NAME_MAX, statusLabelError as nameError, type StatusLabelInputs as Names } from './statusLabelRules'
import { useReplaceStatusLabels } from './statusLabelsContext'

const REASON_MAX = 500

type Load = { kind: 'loading' } | { kind: 'failed'; text: string } | { kind: 'ok'; setting: StatusLabelsSetting }

type Message = { kind: 'done' | 'warning' | 'error'; text: string }

/** onDirtyChange：保存していない入力（新しい名前・変える理由）があるか（UI-3-8。#1386）。 */
export function StatusLabelSettingsScreen({ canUpdate, onDirtyChange }: { canUpdate: boolean; onDirtyChange?: (dirty: boolean) => void }) {
  const failureText = useFailureText()
  const replaceShared = useReplaceStatusLabels()
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const [readRequest, setReadRequest] = useState(0)
  /** 新しい名前の欄。読み直しても、入れている途中の名前は消さない（409 の後に見比べるため。UI-6-7）。 */
  const [names, setNames] = useState<Names | null>(null)
  /** 最後に読めた・保存した名前。欄の名前がこれと違えば、保存していない入力がある（読み直しに失敗して欄が見えない間も、読めれば戻る）。 */
  const [savedNames, setSavedNames] = useState<StatusLabels>(defaultLabels)
  const [reason, setReason] = useState('')
  const [confirming, setConfirming] = useState(false)
  const [sending, setSending] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  const cancelRef = useRef<HTMLButtonElement>(null)

  useEffect(() => {
    let live = true
    fetchStatusLabelsSetting()
      .then((r) => {
        if (!live) return
        if (!r.ok) {
          setLoad({ kind: 'failed', text: '受付の状態の名前を読み込めませんでした。［読み直す］を押してください。' })
          return
        }
        setLoad({ kind: 'ok', setting: r.value })
        setSavedNames(r.value.labels ?? defaultLabels)
        setNames((current) => current ?? { ...(r.value.labels ?? defaultLabels) })
      })
      .catch((e: unknown) => {
        if (!live) return
        const text = failureText(e, '受付の状態の名前を読み込めませんでした')
        if (text !== '') setLoad({ kind: 'failed', text: '受付の状態の名前を読み込めませんでした。［読み直す］を押してください。' })
      })
    return () => {
      live = false
    }
  }, [readRequest, failureText])

  useReportUnsaved(onDirtyChange, names !== null && (reason !== '' || encounterStatuses.some((s) => normalize(names[s]) !== savedNames[s])), false)

  const head = (sub: string | null) => (
    <ScreenHead id="status-label-settings-title" title="受付の状態の名前の設定">
      {sub !== null && <ScreenSub>{sub}</ScreenSub>}
    </ScreenHead>
  )

  if (load.kind !== 'ok' || names === null) {
    return (
      <section aria-labelledby="status-label-settings-title" className={styles.screen}>
        {head(null)}
        {load.kind === 'failed' ? (
          <div className={styles.failed}>
            <Notice kind="error">{load.text}</Notice>
            <Button
              onClick={() => {
                setLoad({ kind: 'loading' })
                setReadRequest((n) => n + 1)
              }}
            >
              読み直す
            </Button>
          </div>
        ) : (
          <p role="status">受付の状態の名前を読み込んでいます…</p>
        )}
      </section>
    )
  }

  const setting = load.setting
  const current: StatusLabels = setting.labels ?? defaultLabels
  const changed = (s: EncounterStatus) => normalize(names[s]) !== current[s]
  // 誤りは変えた行にだけ出す（変えていない行は、変えた行の名前とぶつかっても、直すのは変えた行。ぶつかりは変えた行の側でも必ず見つかる）
  const errors = Object.fromEntries(encounterStatuses.map((s) => [s, changed(s) ? nameError(s, names) : null])) as Record<EncounterStatus, string | null>
  const anyChanged = encounterStatuses.some(changed)
  const firstError = encounterStatuses.find((s) => errors[s] !== null)
  const trimmedReason = reason.trim()
  const cannot = !canUpdate
    ? '名前を変えるには、設定を変える権限が要ります'
    : firstError !== undefined
      ? `「${defaultLabels[firstError]}」の新しい名前に誤りがあります`
      : !anyChanged
        ? '名前を1つ以上変えると保存できます'
        : trimmedReason === ''
          ? '変える理由を入れると保存できます'
          : trimmedReason.length > REASON_MAX
            ? `理由は${REASON_MAX}文字以内で入れてください（いま ${trimmedReason.length}文字）`
            : null

  const save = async () => {
    if (cannot !== null || sending) return
    setSending(true)
    setMessage(null)
    const effective = Object.fromEntries(encounterStatuses.map((s) => [s, normalize(names[s])])) as Names
    const overrides: Partial<Names> = {}
    for (const s of encounterStatuses) {
      if (effective[s] !== defaultLabels[s]) overrides[s] = effective[s]
    }
    try {
      const r = await putStatusLabels(overrides, setting.revision, trimmedReason)
      if (r.ok) {
        setConfirming(false)
        setReason('')
        setNames(effective)
        setSavedNames(effective)
        replaceShared(effective)
        setMessage({ kind: 'done', text: `受付の状態の名前を保存しました（${formatTime(new Date())}）。` })
        setReadRequest((n) => n + 1)
      } else if (r.problem.status === 409) {
        setConfirming(false)
        setMessage({ kind: 'warning', text: '別の職員が先に変更しました。あなたの入力は残っています。今の名前と見比べてから、もう一度保存してください。' })
        setReadRequest((n) => n + 1)
      } else if (r.problem.status === 403) {
        setConfirming(false)
        setMessage({ kind: 'error', text: 'この操作の権限がありません。必要なら管理者に頼んでください。' })
      } else if (r.problem.status === 400) {
        setConfirming(false)
        setMessage({ kind: 'error', text: r.problem.errors.value ?? r.problem.errors.reason ?? '名前と理由を確かめてください。' })
      } else {
        setMessage({ kind: 'error', text: '保存できたかどうか確かめられませんでした。入力は残っています。時間をおいて、もう一度［保存する］を押してください。' })
      }
    } catch (e) {
      const text = failureText(e, '保存できたかどうか確かめられませんでした')
      if (text !== '') setMessage({ kind: 'error', text })
    } finally {
      setSending(false)
    }
  }

  const sub = setting.revision === 0 ? '今の値：既定の名前（まだ変更していません）' : `今の値：第${setting.revision}版`

  return (
    <section aria-labelledby="status-label-settings-title" className={styles.screen}>
      {head(sub)}
      <div className={styles.body}>
        <div className={styles.column}>
          {setting.source === 'failSafe' && <Notice kind="warning">保存した名前を読めなかったため、既定の名前で表示しています。名前を確かめて、保存し直してください。</Notice>}
          {message !== null && !confirming && <Notice kind={message.kind}>{message.text}</Notice>}
          <p className={styles.lead}>画面に出す名前だけを変えます。状態の意味と、会計連携に送る内容は変わりません。</p>
          <p className={styles.hint}>新しい名前は1〜{NAME_MAX}文字。ほかの状態の名前と同じ・含む・含まれる名前は使えません。</p>
          <table className={styles.names}>
            <caption className="visually-hidden">受付の状態の名前</caption>
            <thead>
              <tr>
                <th scope="col">既定の名前</th>
                <th scope="col">今の名前</th>
                <th scope="col">新しい名前</th>
                <th scope="col">
                  <span className="visually-hidden">変更</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {encounterStatuses.map((s) => (
                <tr key={s}>
                  <th scope="row">{defaultLabels[s]}</th>
                  <td>{current[s]}</td>
                  <td className={changed(s) ? styles.changed : undefined}>
                    <TextField
                      label={`${defaultLabels[s]}の新しい名前`}
                      labelHidden
                      value={names[s]}
                      disabled={sending || !canUpdate}
                      error={errors[s]}
                      onChange={(e) => {
                        const value = e.target.value
                        setNames((n) => (n === null ? n : { ...n, [s]: value }))
                      }}
                    />
                  </td>
                  <td>{changed(s) && errors[s] === null ? '変更する' : ''}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {canUpdate && (
            <>
              <div className={styles.reason}>
                <TextArea label={`変える理由*（${REASON_MAX}文字まで）`} rows={2} cols={60} value={reason} disabled={sending} onChange={(e) => setReason(e.target.value)} />
              </div>
              <div className={styles.actions}>
                <Button disabled={sending} onClick={() => setNames({ ...defaultLabels })}>
                  既定の名前に戻す
                </Button>
                <span className={styles.spacer} />
                <Button
                  variant="heavy"
                  disabled={cannot !== null}
                  disabledReason={cannot === null ? undefined : `保存できない理由：${cannot}`}
                  onClick={() => {
                    setMessage(null)
                    setConfirming(true)
                  }}
                >
                  内容を確かめて保存する
                </Button>
              </div>
            </>
          )}
        </div>
      </div>
      {confirming && (
        <Dialog title="受付の状態の名前を保存する" onCancel={() => !sending && setConfirming(false)} initialFocus={cancelRef}>
          <DialogBody label="保存する内容">
            <table className={styles.compare}>
              <thead>
                <tr>
                  <th scope="col">既定の名前</th>
                  <th scope="col">今の名前</th>
                  <th scope="col">新しい名前</th>
                  <th scope="col">
                    <span className="visually-hidden">変更</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {encounterStatuses.map((s) => (
                  <tr key={s} className={changed(s) ? styles.changed : undefined}>
                    <th scope="row">{defaultLabels[s]}</th>
                    <td>{current[s]}</td>
                    <td>{normalize(names[s])}</td>
                    <td>{changed(s) ? '変更する' : ''}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <p>
              変える理由：<span className={styles.reasonText}>{trimmedReason}</span>
            </p>
            <p>保存すると、すべての職員の画面の名前が変わります（開いている受付一覧は15秒ほどで変わります）。</p>
          </DialogBody>
          {/* 失敗の知らせは送る区画の外に留める（理由が長いと区画の末尾は見えない。UI-6-9・VD-5-17。#1596） */}
          {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
          <DialogActions
            cancel={
              <Button ref={cancelRef} disabled={sending} onClick={() => setConfirming(false)}>
                やめる
              </Button>
            }
            action={
              <Button variant="heavy" busy={sending} busyText="保存しています…" onClick={() => void save()}>
                保存する
              </Button>
            }
          />
        </Dialog>
      )}
    </section>
  )
}
