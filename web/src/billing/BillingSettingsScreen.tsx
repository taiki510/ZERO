// 会計連携の設定の画面：レセコンの受付の持ち主（billing_link.receipt_visit_owner。ADR-0035 決定1、ADR-0014 の安全設定、
// billing-link-m3.md 4.3）。#429 の受入条件1 の「設定の画面に、zero のときは ORCA の受付画面で受付を作らない運用にすることを出す」。
// 設定のモジュール（ADR-0014）の画面ができるまでの仮の置き場所。変えるのは管理者（settings.update）で、理由を残す。
import { useEffect, useState } from 'react'
import { useFailureText } from '../patients/env'
import { Notice } from '../ui'
import { ownerGuidance, ownerLabels } from './receiptFormat'
import { fetchBillingSettings, putReceiptVisitOwner, type BillingSettings, type ReceiptVisitOwner } from './receiptVisitsApi'

const REASON_MAX = 500



export function BillingSettingsScreen({ canUpdate }: { canUpdate: boolean }) {
  const failureText = useFailureText()
  const [settings, setSettings] = useState<BillingSettings | 'loading' | { error: string }>('loading')
  const [n, setN] = useState(0)
  const [choice, setChoice] = useState<ReceiptVisitOwner | null>(null)
  const [reason, setReason] = useState('')
  const [sending, setSending] = useState(false)
  const [message, setMessage] = useState<{ kind: 'done' | 'error'; text: string } | null>(null)

  useEffect(() => {
    let live = true
    fetchBillingSettings()
      .then((r) => {
        if (!live) return
        setSettings(r.ok ? r.value : { error: '会計連携の設定を読み込めませんでした。時間をおいて開き直してください。' })
      })
      .catch((e: unknown) => {
        if (!live) return
        const text = failureText(e, '会計連携の設定を読み込めませんでした')
        if (text !== '') setSettings({ error: text })
      })
    return () => {
      live = false
    }
  }, [n, failureText])

  // 読み込み中・読み込めなかったときも画面の見出しは出す（何の画面かを見失わない。experience-design.md 7節の V-01。
  // 管理者のログインの直後の行き先になったので（3.5。#819）、読めなかったときもこの画面にいることが分かるようにする）。
  if (settings === 'loading' || 'error' in settings) {
    return (
      <section aria-labelledby="billing-settings-title">
        <h1 id="billing-settings-title">会計連携の設定</h1>
        {settings === 'loading' ? <p role="status">会計連携の設定を読み込んでいます…</p> : <Notice kind="error">{settings.error}</Notice>}
      </section>
    )
  }

  const trimmed = reason.trim()
  const target = choice ?? settings.receiptVisitOwner
  const changing = target !== settings.receiptVisitOwner

  const save = async () => {
    if (sending || !changing || trimmed === '' || trimmed.length > REASON_MAX) return
    setSending(true)
    setMessage(null)
    try {
      const r = await putReceiptVisitOwner(target, settings.revision, trimmed)
      if (r.ok) {
        setMessage({ kind: 'done', text: `レセコンの受付の持ち主を変えました：${ownerLabels[target]}` })
        setChoice(null)
        setReason('')
        setN((x) => x + 1)
      } else if (r.problem.status === 409) {
        setMessage({ kind: 'error', text: '設定は別の人が先に変えました。読み直した内容を確かめてから、もう一度変えてください。' })
        setN((x) => x + 1)
      } else {
        setMessage({ kind: 'error', text: '設定を変えられませんでした。入力を確かめて、もう一度試してください。' })
      }
    } catch (e) {
      const text = failureText(e, '設定を変えられたかどうか確かめられませんでした')
      if (text !== '') setMessage({ kind: 'error', text })
    } finally {
      setSending(false)
    }
  }

  return (
    <section aria-labelledby="billing-settings-title">
      <h1 id="billing-settings-title">会計連携の設定</h1>
      <h2>レセコンの受付の持ち主</h2>
      <p>
        今の設定：<strong>{ownerLabels[settings.receiptVisitOwner]}</strong>
      </p>
      <Notice kind="info">{ownerGuidance[settings.receiptVisitOwner]}</Notice>
      <p className="field-hint">
        設定を変えても、既に送信か結び付けのある受付は、その時の形のまま進みます（ADR-0035 決定7）。変える日は、その日の受付をどちらで作ったかを医事職員と確かめてください。
      </p>
      {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
      {canUpdate && (
        <fieldset>
          <legend>持ち主を変える（管理者）</legend>
          {(['zero', 'receipt_system'] as const).map((o) => (
            <div className="form-row" key={o}>
              <input type="radio" id={`owner-${o}`} name="billing-owner" checked={target === o} disabled={sending} onChange={() => setChoice(o)} />
              <label htmlFor={`owner-${o}`}>{ownerLabels[o]}</label>
            </div>
          ))}
          {changing && <Notice kind="warning">{ownerGuidance[target]}</Notice>}
          <div className="form-row">
            <label htmlFor="billing-owner-reason">変える理由*（{REASON_MAX}文字まで）</label>
            <textarea id="billing-owner-reason" rows={2} cols={40} value={reason} disabled={sending} onChange={(e) => setReason(e.target.value)} />
          </div>
          <div className="form-actions">
            <span className="spacer" />
            <button type="button" disabled={sending || !changing || trimmed === '' || trimmed.length > REASON_MAX} onClick={() => void save()}>
              {sending ? '変えています…' : '設定を変える'}
            </button>
          </div>
        </fieldset>
      )}
    </section>
  )
}
