// 継続管理の日数の設定（管理者。#1057。docs/specs/missed-lab-follow-up.md 12.8 の4。置き場と文言は #1057 の画面の設計）。
// 読み物の型。API はキーごとの保存なので、入力・理由・保存・版はカードごとに持つ。片方の保存や読み直しで、もう片方の値と版を替えない
// （入力の途中で版だけ新しくなると、ほかの管理者の変更を 409 なしで上書きする）。患者は扱わない。
import { useEffect, useId, useRef, useState } from 'react'
import { useFailureText } from '../patients/env'
import { ForbiddenError } from '../patients/api'
import { UnauthorizedError } from '../auth/session'
import { Button, Dialog, DialogActions, DialogBody, formatTime, Notice, Panel, ScreenHead, TextArea, TextField } from '../ui'
import { careDayTitles, fetchCareDaySettings, labOverdueKey, nextVisitOverdueKey, putCareDaySetting, repickKey, type CareDayKey, type CareDaySetting, type CareDaySettings } from './settingsApi'
import styles from './CareSettingsScreen.module.css'

const REASON_MAX = 500
const LOAD_FAILED = '継続管理の設定を読み込めませんでした。［読み直す］を押してください。'
const UNKNOWN = '保存できたかどうか確かめられませんでした。入力は残っています。もう一度［保存する］を押してください。'

type CardText = {
  readonly title: string
  readonly description: readonly string[]
  /** 確かめの窓の「保存すると」の文。before が undefined なら、前の日数が分からない（保存した値が読めない）。 */
  readonly effect: (before: number | null | undefined, after: number | null) => string
}

const cards: Readonly<Record<CareDayKey, CardText>> = {
  [nextVisitOverdueKey]: {
    title: careDayTitles[nextVisitOverdueKey],
    description: [
      '医師が記録した次回の目安の日から、この日数以上たっても、目安の後の予約がない患者を拾います。日数は医師が決めてください。1〜365日。使わないときは「使わない」を選びます。',
      '継続管理の台帳の患者だけに効きます。本体の「次回の目安・予約なし」の一覧の印には効きません。',
    ],
    effect: (before, after) => {
      if (after === null) return '次の抽出から、次回の目安では患者を拾いません。開いている作業は消えません。'
      const picks = `次の抽出から、次回の目安の日から${after}日以上たっても、目安の後の予約がない患者を拾います。`
      return typeof before === 'number' && after > before ? `${picks}開いている作業は消えません。` : `${picks}すでにその日数を過ぎている患者も拾うので、作業が増えることがあります。`
    },
  },
  [labOverdueKey]: {
    title: careDayTitles[labOverdueKey],
    description: [
      '検査会社から結果が届くまでの日数より短くすると、結果を待っている指示も拾います。日数は医師が決めてください。1〜180日。使わないときは「使わない」を選びます。',
      '検査が済んでいても、結果が「照合できなかった結果」に残っている患者は拾います。患者に連絡する前に、その一覧を確かめる必要があります。',
    ],
    effect: (before, after) => {
      if (after === null) return '次の抽出から、検査の結果がない指示を拾いません。開いている作業は消えませんが、条件に当たるかを確かめ直しません。'
      const picks = `次の抽出から、検査の日から${after}日以上たっても結び付いた結果がない指示を拾います。`
      return typeof before === 'number' && after > before
        ? `${picks}開いている作業は消えませんが、結果がないまま条件から外れることがあります。`
        : `${picks}結果を待っている指示や、結果が「照合できなかった結果」に残っている指示も拾うことがあります。`
    },
  },
  [repickKey]: {
    title: careDayTitles[repickKey],
    description: [
      '対応済みで閉じた作業の患者が条件に当たり続けているとき、閉じてから何日たったら、もう一度拾うかを決めます。受診中断と検査の結果なしの両方に効きます。日数は医師が決めてください。1〜365日。',
      '「使わない」では、日数がたっただけでは拾い直しません。「閉じた後も残っている患者」に出ます。',
    ],
    effect: (_before, after) =>
      after === null
        ? '次の抽出から、日数がたっただけでは拾い直しません。「閉じた後も残っている患者」に出ます。'
        : `次の抽出から、対応済みで閉じて${after}日以上たち、条件に当たり続けている患者を、もう一度拾います。`,
  },
}

type Load = { kind: 'loading' } | { kind: 'failed' } | { kind: 'ok'; settings: CareDaySettings }

export function CareSettingsScreen({ canUpdate }: { canUpdate: boolean }) {
  const failureText = useFailureText()
  const [load, setLoad] = useState<Load>({ kind: 'loading' })
  const [readRequest, setReadRequest] = useState(0)
  const titleRef = useRef<HTMLHeadingElement>(null)

  useEffect(() => {
    let live = true
    fetchCareDaySettings()
      .then((r) => {
        if (live) setLoad(r.ok ? { kind: 'ok', settings: r.value } : { kind: 'failed' })
      })
      .catch((e: unknown) => {
        if (!live) return
        if (failureText(e, LOAD_FAILED) !== '') setLoad({ kind: 'failed' })
      })
    return () => {
      live = false
    }
  }, [readRequest, failureText])

  return (
    <section aria-labelledby="care-settings-title" className={styles.screen}>
      <ScreenHead id="care-settings-title" titleRef={titleRef} title="継続管理の設定" />
      <div className={styles.body}>
        <div className={styles.column}>
          {load.kind === 'loading' && <p role="status">継続管理の設定を読み込んでいます…</p>}
          {load.kind === 'failed' && (
            <div className={styles.failed}>
              <Notice kind="error">{LOAD_FAILED}</Notice>
              <Button
                onClick={() => {
                  // 押した［読み直す］は消えるので、画面の見出しへ（UI-7-6）。
                  titleRef.current?.focus()
                  setLoad({ kind: 'loading' })
                  setReadRequest((n) => n + 1)
                }}
              >
                読み直す
              </Button>
            </div>
          )}
          {load.kind === 'ok' && (
            <>
              <p className={styles.lead}>日数の設定は、次の抽出から効きます。使わない設定では、その条件で患者を拾いません。</p>
              <div className={styles.cards}>
                <DayCard settingKey={nextVisitOverdueKey} initial={load.settings[nextVisitOverdueKey]} canUpdate={canUpdate} />
                <DayCard settingKey={labOverdueKey} initial={load.settings[labOverdueKey]} canUpdate={canUpdate} />
                <DayCard settingKey={repickKey} initial={load.settings[repickKey]} canUpdate={canUpdate} />
              </div>
              <p className={styles.lead}>受診中断を拾うほかの日数（予定の超過、最終受診からの期間）は、この画面ではまだ変えられません。</p>
            </>
          )}
        </div>
      </div>
    </section>
  )
}

type Choice = 'off' | 'use' | null

type Message = { kind: 'done' | 'warning' | 'error'; text: string }

/** 今の値を読めていない理由（409 の後、結果が分からない後の読み直しに失敗した）。読めるまで保存できない。 */
type Stale = 'conflict' | 'unknown' | null

function valueText(setting: CareDaySetting): string {
  if (setting.source === 'failSafe') return '読めません（いまは使っていません）'
  return setting.days === null ? '使わない' : `${setting.days}日`
}

function DayCard({ settingKey, initial, canUpdate }: { settingKey: CareDayKey; initial: CareDaySetting; canUpdate: boolean }) {
  const text = cards[settingKey]
  const failureText = useFailureText()
  const radioName = useId()
  const [setting, setSetting] = useState(initial)
  // 読めない値のときは、どちらも選んでいない状態から始める。使わないとき、日数の欄は空（例や勧める日数を出さない。ADR-0014）。
  const [choice, setChoice] = useState<Choice>(initial.source === 'failSafe' ? null : initial.days === null ? 'off' : 'use')
  const [input, setInput] = useState(initial.days === null ? '' : String(initial.days))
  const [reason, setReason] = useState('')
  const [confirming, setConfirming] = useState(false)
  const [sending, setSending] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  /** 確かめの窓の中に出す、結果が分からないときの文。 */
  const [unknown, setUnknown] = useState<string | null>(null)
  const [stale, setStale] = useState<Stale>(null)
  /** このカードを読み直している間。版が替わる途中で、確かめの窓を開かせない。 */
  const [reading, setReading] = useState(false)
  const [focusRequest, setFocusRequest] = useState(0)
  const [rereadDone, setRereadDone] = useState(0)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const cancelRef = useRef<HTMLButtonElement>(null)

  // 窓が閉じるときのフォーカスの戻し（Dialog の後始末）より後に、見出しへ移す。元のボタンは押せなくなるため（UI-7-6）。
  useEffect(() => {
    if (focusRequest > 0) headingRef.current?.focus()
  }, [focusRequest])

  // 読み直しは後から終わる。その間に別の欄や窓へ移った人のフォーカスは奪わない（UI-7-6）。
  // 移すのは、押した［読み直す］が消えるなどして、フォーカスが失われているときだけ。
  useEffect(() => {
    if (rereadDone === 0) return
    const lost = document.activeElement === null || document.activeElement === document.body
    if (lost && document.querySelector('[role="dialog"]') === null) headingRef.current?.focus()
  }, [rereadDone])

  const normalized = input.normalize('NFKC').trim()
  const parsed = /^[0-9]+$/.test(normalized) && Number(normalized) >= setting.min && Number(normalized) <= setting.max ? Number(normalized) : null
  const inputError = choice === 'use' && normalized !== '' && parsed === null ? `${setting.min}〜${setting.max}の整数で入れてください。` : null
  const next = choice === 'use' ? parsed : null
  const changed = setting.source === 'failSafe' || next !== setting.days
  const trimmedReason = reason.trim()
  const cannot =
    stale !== null
      ? '今の値を読み込むと保存できます'
      : choice === null
        ? '「使わない」か「使う」を選ぶと保存できます'
        : choice === 'use' && normalized === ''
          ? '日数を入れると保存できます'
          : inputError !== null
            ? '日数に誤りがあります'
            : !changed
              ? '今の値から変えると保存できます'
              : trimmedReason === ''
                ? '変える理由を入れると保存できます'
                : trimmedReason.length > REASON_MAX
                  ? `理由は${REASON_MAX}文字以内で入れてください（いま ${trimmedReason.length}文字）`
                  : null

  const close = (shown: Message | null) => {
    setConfirming(false)
    setUnknown(null)
    setMessage(shown)
    setFocusRequest((n) => n + 1)
  }

  /** このカードの値と版だけを読み直す。入力と理由は残す。 */
  const reread = async (why: Exclude<Stale, null>) => {
    setReading(true)
    try {
      const r = await fetchCareDaySettings()
      if (r.ok) {
        setSetting(r.value[settingKey])
        setStale(null)
        setMessage({
          kind: 'warning',
          text:
            why === 'conflict'
              ? 'この設定は、先に変更されています（ほかの管理者か、あなたの前の保存）。あなたの入力は、まだ保存していません。今の値と見比べてください。'
              : '前の保存ができたかどうかは、確かめられていません。今の値を読み直しました。今の値を確かめてください。',
        })
        return
      }
    } catch (e) {
      if (failureText(e, LOAD_FAILED) === '') return
    } finally {
      setReading(false)
      setRereadDone((n) => n + 1)
    }
    setStale(why)
    setMessage({
      kind: 'warning',
      text:
        why === 'conflict'
          ? 'この設定は、先に変更されています。今の値を読み込めませんでした。入力は残っています。'
          : '前の保存ができたかどうかは、確かめられていません。今の値を読み込めませんでした。入力は残っています。',
    })
  }

  // 結果が分からないまま窓を閉じたら、前の保存が届いているかもしれないので、今の値を読み直す。
  const cancel = () => {
    if (sending) return
    setConfirming(false)
    if (unknown !== null) {
      setUnknown(null)
      // 元のボタンは読み直しの間は押せないので、見出しへ（UI-7-6）。
      setFocusRequest((n) => n + 1)
      void reread('unknown')
    }
  }

  const save = async () => {
    if (cannot !== null || sending) return
    // 前の送信の結果が分からないままの送り直しでは、断られても「保存できていない」とは言い切らない。
    const retrying = unknown !== null
    setSending(true)
    setMessage(null)
    const refused = async (shown: Message) => {
      close(shown)
      if (retrying) await reread('unknown')
    }
    try {
      const r = await putCareDaySetting(settingKey, next, setting.revision, trimmedReason)
      if (r.ok) {
        setSetting({ ...setting, days: next, source: 'stored', revision: r.value.revision })
        setInput(next === null ? input : String(next))
        setReason('')
        close({ kind: 'done', text: `保存しました（${formatTime(new Date())}）。次の抽出から効きます。` })
      } else if (r.problem.status === 409) {
        close(null)
        await reread('conflict')
      } else if (r.problem.status === 400) {
        await refused({ kind: 'error', text: '保存できませんでした。日数と理由を確かめてください。' })
      } else {
        setUnknown(UNKNOWN)
      }
    } catch (e) {
      if (e instanceof UnauthorizedError) failureText(e, UNKNOWN)
      else if (e instanceof ForbiddenError) await refused({ kind: 'error', text: failureText(e, UNKNOWN) })
      else setUnknown(UNKNOWN)
    } finally {
      setSending(false)
    }
  }

  const version = setting.revision === 0 ? 'まだ変更していません' : `第${setting.revision}版`

  return (
    <Panel title={text.title} variant="card" headingRef={headingRef}>
      <div className={styles.card}>
        {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
        {stale !== null && (
          <div>
            <Button onClick={() => void reread(stale)}>読み直す</Button>
          </div>
        )}
        {!reading && stale === null && setting.source === 'failSafe' && <Notice kind="warning">保存した日数を読めないため、いまは使っていません。日数を確かめて、保存し直してください。</Notice>}
        {/* 読み直している間と読めなかった後は、手元の古い値と版を「今の値」として出さない（409 の後は、違うと分かっている）。 */}
        {reading ? (
          <p role="status" className={styles.current}>
            今の値を読み込んでいます…
          </p>
        ) : stale !== null ? (
          <p className={styles.current}>今の値：読み込めていません</p>
        ) : (
          <p className={styles.current}>
            今の値：<strong>{valueText(setting)}</strong>
            {setting.source !== 'failSafe' && `（${version}）`}
          </p>
        )}
        {canUpdate && (
          <fieldset className={styles.choices} disabled={sending}>
            <legend className="visually-hidden">{text.title}を使うか</legend>
            <label className={styles.choice}>
              <input type="radio" name={radioName} checked={choice === 'off'} onChange={() => setChoice('off')} />
              使わない
            </label>
            <div className={styles.choice}>
              <label className={styles.choice}>
                <input type="radio" name={radioName} checked={choice === 'use'} onChange={() => setChoice('use')} />
                使う
              </label>
              <TextField
                label={`${text.title}（日数）`}
                labelHidden
                numeric
                inputMode="numeric"
                size={5}
                unit="日"
                value={input}
                disabled={choice === 'off'}
                error={inputError}
                onChange={(e) => setInput(e.target.value)}
              />
            </div>
          </fieldset>
        )}
        {text.description.map((p) => (
          <p key={p} className={styles.description}>
            {p}
          </p>
        ))}
        {canUpdate ? (
          <>
            <TextArea
              label={`変える理由*（${REASON_MAX}文字まで）`}
              hint="日数を決めた医師が分かるように書いてください。患者の名前など、患者の情報は書かないでください。"
              fill
              rows={2}
              value={reason}
              disabled={sending}
              onChange={(e) => setReason(e.target.value)}
            />
            <div>
              <Button
                variant="heavy"
                disabled={cannot !== null || reading}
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
        ) : (
          <p className={styles.current}>設定を変える権限が要ります</p>
        )}
      </div>
      {confirming && (
        <Dialog title={`${text.title}を保存する`} onCancel={cancel} initialFocus={cancelRef}>
          <DialogBody label="保存する内容">
            <p>
              今の値：{valueText(setting)} → 新しい値：<strong>{next === null ? '使わない' : `${next}日`}</strong>
            </p>
            <p>
              変える理由：<span className={styles.reasonText}>{trimmedReason}</span>
            </p>
            <p>保存すると：{text.effect(setting.source === 'failSafe' ? undefined : setting.days, next)}</p>
          </DialogBody>
          {unknown !== null && <Notice kind="error">{unknown}</Notice>}
          <DialogActions
            cancel={
              <Button ref={cancelRef} disabled={sending} onClick={cancel}>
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
    </Panel>
  )
}
