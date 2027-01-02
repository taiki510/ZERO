// 会計連携の設定の画面：レセコンの受付の持ち主（billing_link.receipt_visit_owner。ADR-0035 決定1、ADR-0014 の安全設定、
// billing-link-m3.md 4.3）。#429 の受入条件1 の「設定の画面に、zero のときは ORCA の受付画面で受付を作らない運用にすることを出す」。
// 設定のモジュール（ADR-0014）の画面ができるまでの仮の置き場所。変えるのは管理者（settings.update）で、理由を残す。
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { useFailureText } from '../patients/env'
import { useReportUnsaved } from '../shell/unsaved'
import { Button, Notice, Panel, TextArea, ZeroLook } from '../ui'
import { BillingMappings } from './BillingMappings'
import styles from './BillingSettingsScreen.module.css'
import { focusLost } from './focus'
import { ownerGuidance, ownerLabels } from './receiptFormat'
import { fetchBillingSettings, putReceiptVisitOwner, type BillingSettings, type ReceiptVisitOwner } from './receiptVisitsApi'

const REASON_MAX = 500

/** 画面の枠：見出しは留め、中身だけをスクロールする。読み込み中・読めなかったときも見出しを出す（何の画面かを見失わない。experience-design.md 7節の V-01、3.5。#819）。 */
function Frame({ children }: { children: ReactNode }) {
  return (
    <section aria-labelledby="billing-settings-title" className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id="billing-settings-title">会計連携の設定</h1>
        </div>
        <div className={styles.body}>
          <div className={styles.column}>{children}</div>
        </div>
      </ZeroLook>
    </section>
  )
}

/**
 * onDirtyChange：保存していない入力（対応づけの欄・持ち主の変える先と理由）があるか（UI-3-8。#1386）。
 * canMap：診療科・医師の対応づけ（billing.mapping.manage。#1641）を出すか。ないときは API も呼ばない。
 */
export function BillingSettingsScreen({ canUpdate, canMap = false, onDirtyChange }: { canUpdate: boolean; canMap?: boolean; onDirtyChange?: (dirty: boolean) => void }) {
  const [mappingDirty, setMappingDirty] = useState(false)
  const failureText = useFailureText()
  const [settings, setSettings] = useState<BillingSettings | 'loading' | { error: string }>('loading')
  const [n, setN] = useState(0)
  const [choice, setChoice] = useState<ReceiptVisitOwner | null>(null)
  const [reason, setReason] = useState('')
  const [sending, setSending] = useState(false)
  const [message, setMessage] = useState<{ kind: 'done' | 'error'; text: string } | null>(null)
  const messageRef = useRef<HTMLDivElement>(null)
  // 変えた後は［設定を変える］が押せなくなる。フォーカスがどこにもなければ、結果の知らせへ移す（UI-7-6）。
  useEffect(() => {
    if (message !== null && focusLost()) messageRef.current?.focus()
  }, [message])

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

  const shown = typeof settings === 'object' && !('error' in settings) ? settings : null
  useReportUnsaved(onDirtyChange, mappingDirty || (shown !== null && ((choice !== null && choice !== shown.receiptVisitOwner) || reason !== '')), false)

  // 対応づけと持ち主は別々に読み、片方の失敗でもう片方を消さない
  const mappings = canMap && <BillingMappings onDirtyChange={setMappingDirty} />
  if (settings === 'loading') {
    return (
      <Frame>
        {mappings}
        <p role="status" className={styles.text}>
          会計連携の設定を読み込んでいます…
        </p>
      </Frame>
    )
  }
  if ('error' in settings) {
    return (
      <Frame>
        {mappings}
        <Notice kind="error">{settings.error}</Notice>
      </Frame>
    )
  }

  const trimmed = reason.trim()
  const target = choice ?? settings.receiptVisitOwner
  const changing = target !== settings.receiptVisitOwner
  const tooLong = trimmed.length > REASON_MAX
  const cannot = !changing || trimmed === '' ? '変える先を選び、理由を入れると押せます。' : tooLong ? `理由を${REASON_MAX}文字までに短くすると押せます。` : null

  const save = async () => {
    if (sending || cannot !== null) return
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
    <Frame>
      {mappings}
      <Panel title="レセコンの受付の持ち主" variant="card">
        <div className={styles.card}>
          <p className={styles.text}>
            今の設定：<strong>{ownerLabels[settings.receiptVisitOwner]}</strong>
          </p>
          <p className={styles.text}>{ownerGuidance[settings.receiptVisitOwner]}</p>
          <p className={styles.text}>
            設定を変えても、既に送信か結び付けのある受付は、その時の形のまま進みます。変える日は、その日の受付をどちらで作ったかを医事職員と確かめてください。
          </p>
          {canUpdate && (
            <>
              <fieldset className={styles.choices} disabled={sending}>
                <legend>持ち主を変える（管理者）</legend>
                {(['zero', 'receipt_system'] as const).map((o) => (
                  <label className={styles.choice} key={o}>
                    <input type="radio" name="billing-owner" checked={target === o} onChange={() => setChoice(o)} />
                    {ownerLabels[o]}
                  </label>
                ))}
              </fieldset>
              {changing && <Notice kind="warning">{ownerGuidance[target]}</Notice>}
              <TextArea label={`変える理由*（${REASON_MAX}文字まで）`} fill rows={2} value={reason} disabled={sending} error={tooLong ? `${REASON_MAX}文字までで入れてください（今は${trimmed.length}文字）。` : null} onChange={(e) => setReason(e.target.value)} />
            </>
          )}
          {/* 知らせはボタンのすぐ上（#822 の画面の設計6節。UI-6-9） */}
          {message !== null && (
            <div ref={messageRef} tabIndex={-1} className={styles.message}>
              <Notice kind={message.kind}>{message.text}</Notice>
            </div>
          )}
          {canUpdate && (
            <div>
              <Button variant="primary" busy={sending} busyText="変えています…" disabled={cannot !== null} disabledReason={cannot ?? undefined} onClick={() => void save()}>
                設定を変える
              </Button>
            </div>
          )}
        </div>
      </Panel>
    </Frame>
  )
}
