// 医療機関の届け出た情報の設定（管理者。docs/specs/prescription-slips.md 17.10。読み物の型。見本 design/mocks/ps-facility.html）。
// 処方箋に刷る名称・所在地・電話番号・都道府県番号・医療機関コード。保存は新しい版を足すだけで、刷った処方箋は変わらないので、確かめの窓は置かない。
import { useEffect, useRef, useState } from 'react'
import { useFailureText } from '../patients/env'
import { useReportUnsaved } from '../shell/unsaved'
import { Button, formatDateTime, formatTime, Mark, Notice, Panel, ScreenHead, TextField, ZeroLook } from '../ui'
import { facilityKeys, getFacilityProfile, saveFacilityProfile, type FacilityKey, type FacilityProfile, type FacilityValues } from './api'
import styles from './FacilityProfileScreen.module.css'

const fields: readonly { key: FacilityKey; label: string; hint: string; numeric?: boolean }[] = [
  { key: 'name', label: '名称', hint: '届け出た名称。100文字まで' },
  { key: 'address', label: '所在地', hint: '届け出た所在地。200文字まで' },
  { key: 'phone', label: '電話番号', hint: '任意。半角の数字とハイフン（例：03-1234-5678）', numeric: true },
  { key: 'prefectureCode', label: '都道府県番号', hint: '2桁の半角の数字（例：13）', numeric: true },
  { key: 'institutionCode', label: '医療機関コード', hint: '保険医療機関の7桁のコード。ログインの医療機関コードとは別', numeric: true },
]
const empty: FacilityValues = { name: '', address: '', phone: '', prefectureCode: '', institutionCode: '' }
const FAILED = '医療機関の情報を読み込めませんでした。［読み直す］を押してください。'
const UNKNOWN = '保存できたかどうか確かめられませんでした。入力は残っています。もう一度［医療機関の情報を保存する］を押してください（同じ内容で確かめるので、二重には保存しません）。'

type Message = { kind: 'done' | 'warning' | 'error'; text: string }

/** onDirtyChange：保存していない入力があるか（UI-3-8。#1386）。 */
export function FacilityProfileScreen({ canUpdate, onDirtyChange }: { canUpdate: boolean; onDirtyChange?: (dirty: boolean) => void }) {
  const failureText = useFailureText()
  /** profile が null なら、まだ登録されていない。 */
  const [load, setLoad] = useState<{ kind: 'loading' } | { kind: 'failed' } | { kind: 'ok'; profile: FacilityProfile | null }>({ kind: 'loading' })
  const [readRequest, setReadRequest] = useState(0)
  /** 欄の値。読み直しても、入れている途中の値は消さない（409 の後に見比べるため。UI-6-7）。 */
  const [values, setValues] = useState<FacilityValues | null>(null)
  const [errors, setErrors] = useState<Readonly<Record<string, string>>>({})
  const [saving, setSaving] = useState(false)
  const inFlight = useRef(false)
  const [message, setMessage] = useState<Message | null>(null)
  /** 結果が分からない間は、同じ内容を同じ要求の ID で送り直す。 */
  const pending = useRef<{ body: string; requestId: string } | null>(null)

  useEffect(() => {
    let live = true
    getFacilityProfile()
      .then((r) => {
        if (!live) return
        if (!r.ok && r.problem.status !== 404) return setLoad({ kind: 'failed' })
        const profile = r.ok ? r.value : null
        setLoad({ kind: 'ok', profile })
        setValues((current) => current ?? profile?.values ?? empty)
      })
      .catch((e: unknown) => {
        if (live && failureText(e, FAILED) !== '') setLoad({ kind: 'failed' })
      })
    return () => {
      live = false
    }
  }, [readRequest, failureText])

  const reread = () => setReadRequest((n) => n + 1)

  const profile = load.kind === 'ok' ? load.profile : null
  const saved = profile?.values ?? empty
  const changed = (key: FacilityKey) => values !== null && values[key] !== saved[key]
  // 欄に値があるのに今の内容を読めていないのは、409 の後の読み直しの間・失敗だけ。入力は残っている
  useReportUnsaved(onDirtyChange, values !== null && (load.kind !== 'ok' || facilityKeys.some(changed)), false)
  const next = (profile?.version ?? 0) + 1
  const missing = values === null ? [] : fields.filter((f) => f.key !== 'phone' && values[f.key].trim() === '')
  const cannot =
    missing.length > 0 ? `${missing.map((f) => f.label).join('・')}を入れてください` : facilityKeys.some(changed) ? null : '変えた欄がありません'

  const save = async () => {
    if (values === null || cannot !== null || inFlight.current) return
    inFlight.current = true
    setSaving(true)
    setMessage(null)
    setErrors({})
    const content = { expectedVersion: profile?.version ?? 0, ...values, phone: values.phone.trim() === '' ? null : values.phone }
    const key = JSON.stringify(content)
    const requestId = pending.current?.body === key ? pending.current.requestId : crypto.randomUUID()
    pending.current = { body: key, requestId }
    try {
      const r = await saveFacilityProfile({ requestId, ...content })
      if (r.ok) {
        pending.current = null
        setLoad({ kind: 'ok', profile: r.value })
        setValues(r.value.values)
        setMessage({ kind: 'done', text: `医療機関の情報を保存しました（第${r.value.version}版、${formatTime(r.value.recordedAt)}）。これから刷る処方箋に使います。刷った処方箋は変わりません。` })
      } else if (r.problem.status >= 500) {
        setMessage({ kind: 'error', text: UNKNOWN })
      } else {
        pending.current = null
        if (r.problem.type === 'facility-profile-version-conflict') {
          setMessage({ kind: 'warning', text: '別の職員が先に変更しました。あなたの入力は残っています。今の内容と見比べてから、もう一度保存してください。' })
          reread()
        } else if (r.problem.status === 400) {
          setErrors(r.problem.errors)
          setMessage({ kind: 'error', text: '保存していません。欄の下の誤りを直してください。' })
        } else if (r.problem.status === 403) {
          setMessage({ kind: 'error', text: 'この操作の権限がありません。必要なら管理者に頼んでください。' })
        } else {
          setMessage({ kind: 'error', text: `保存していません。画面を読み直してから、もう一度保存してください。（${r.problem.type === '' ? '符号なし' : r.problem.type}）` })
        }
      }
    } catch (e) {
      if (failureText(e, UNKNOWN) !== '') setMessage({ kind: 'error', text: UNKNOWN })
    } finally {
      inFlight.current = false
      setSaving(false)
    }
  }

  return (
    <section aria-labelledby="facility-profile-title" className={styles.screen}>
      <ZeroLook>
        <ScreenHead id="facility-profile-title" title="医療機関の情報の設定" />
        <div className={styles.scroll}>
          <div className={styles.column}>
            {load.kind === 'loading' && <p role="status">医療機関の情報を読み込んでいます…</p>}
            {load.kind === 'failed' && (
              <Notice kind="error">
                {FAILED}{' '}
                <Button
                  onClick={() => {
                    setLoad({ kind: 'loading' })
                    reread()
                  }}
                >
                  読み直す
                </Button>
              </Notice>
            )}
            {load.kind === 'ok' && values !== null && (
              <Panel title="医療機関の届け出た情報（処方箋・文書に刷る）">
                <div className={styles.body}>
                  {profile === null ? (
                    <Notice kind="warning">まだ登録されていません。登録するまで処方箋を印刷できません。</Notice>
                  ) : (
                    <p className={styles.sub}>
                      第{profile.version}版　記録 {formatDateTime(profile.recordedAt)} {profile.recordedBy ?? '不明な職員'}
                    </p>
                  )}
                  {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
                  {fields.map((f) => (
                    <div key={f.key} className={styles.field}>
                      <TextField
                        label={f.label}
                        hint={f.hint}
                        numeric={f.numeric}
                        size={f.numeric ? undefined : 56}
                        value={values[f.key]}
                        readOnly={!canUpdate}
                        disabled={saving}
                        error={errors[f.key]}
                        onChange={(e) => {
                          const { value } = e.target
                          setValues((v) => (v === null ? v : { ...v, [f.key]: value }))
                        }}
                      />
                      {changed(f.key) && (
                        <span className={styles.changed}>
                          <Mark kind="neutral">変更あり</Mark>
                          {profile !== null && <span className={styles.sub}>今の内容：{saved[f.key] === '' ? '（なし）' : saved[f.key]}</span>}
                        </span>
                      )}
                    </div>
                  ))}
                  <p className={styles.fixed}>点数表番号：1（医科）</p>
                  {canUpdate ? (
                    <div className={styles.actions}>
                      <Button variant="primary" busy={saving} busyText="保存しています…" disabled={cannot !== null} disabledReason={cannot === null ? undefined : `保存できない理由：${cannot}`} onClick={() => void save()}>
                        医療機関の情報を保存する
                      </Button>
                      <span className={styles.sub}>保存すると第{next}版になります。刷った処方箋は変わりません。</span>
                    </div>
                  ) : (
                    <p className={styles.sub}>見るだけの権限です。変えるときは、設定を変える権限を持つ管理者に頼んでください。</p>
                  )}
                </div>
              </Panel>
            )}
          </div>
        </div>
      </ZeroLook>
    </section>
  )
}
