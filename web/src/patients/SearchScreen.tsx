// 画面A：患者を探す（docs/specs/patients-ui.md 4.1節。REQ-203、NFR-027 の5・6）。
// 探すのは Enter か［探す］のときだけ。患者IDで1件だけ出ても自動では開かず、結果の行にフォーカスを移す（UI-3-11）。
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { searchPatients, type IdentityRow, type SearchQuery } from './api'
import { formatBirth, normalizeKana, normalizePatientNumberInput, parseBirthDate } from './format'
import { useFailureText } from './env'
import { Notice } from '../ui'
import { PatientRowsTable } from './ui'

type Props = {
  onOpen: (row: IdentityRow) => void
  /** F2 などで、患者IDの欄にフォーカスを置くたびに変わる値。 */
  focusKey: number
  /** 画面の上に残す知らせ（登録の結果が分からないまま離れたときなど。4.4節）。 */
  notice: string | null
  /**
   * 患者IDの欄に入れて、開いたときに1回だけ探す値（継続管理の［本体で患者を開く］。care-followup.md 12.2）。
   * 探すだけで、1件でも自動では開かない（職員が結果を見て選ぶ。UI-3-11）。
   */
  initialPatientNumber?: string | null
}

type Outcome =
  | { kind: 'idle' }
  | { kind: 'searching' }
  | { kind: 'done'; rows: readonly IdentityRow[]; truncated: boolean; condition: string }
  | { kind: 'failed'; message: string }

export function SearchScreen({ onOpen, focusKey, notice, initialPatientNumber = null }: Props) {
  const [number, setNumber] = useState(initialPatientNumber ?? '')
  const [kana, setKana] = useState('')
  const [birth, setBirth] = useState('')
  const [phone, setPhone] = useState('')
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [outcome, setOutcome] = useState<Outcome>({ kind: 'idle' })
  const numberRef = useRef<HTMLInputElement>(null)
  const kanaRef = useRef<HTMLInputElement>(null)
  const birthRef = useRef<HTMLInputElement>(null)
  const failure = useFailureText()

  useEffect(() => {
    numberRef.current?.focus()
  }, [focusKey])

  const formRef = useRef<HTMLFormElement>(null)
  const prefilled = useRef(initialPatientNumber !== null && initialPatientNumber !== '')
  useEffect(() => {
    if (!prefilled.current) return
    prefilled.current = false
    formRef.current?.requestSubmit()
  }, [])

  const birthParsed = parseBirthDate(birth)

  const fixKana = () => {
    const k = normalizeKana(kana)
    if (k.value !== kana) setKana(k.value)
    return k
  }

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    const found: Record<string, string> = {}
    const query: SearchQuery = {}
    const condition: string[] = []
    if (number.trim() !== '') {
      const n = normalizePatientNumberInput(number)
      if (n === null) found.patientNumber = '患者IDは数字で入れてください'
      else {
        query.patientNumber = n
        condition.push(`患者ID ${n}`)
      }
    }
    if (kana.trim() !== '') {
      const k = fixKana()
      if (k.invalid !== '') found.kana = 'カナはカタカナかひらがなで入れてください'
      else {
        query.nameKanaPrefix = k.value
        condition.push(`カナ「${k.value}」`)
      }
    }
    if (birthParsed.kind === 'error') found.birthDate = '生年月日は 19800101 か 1980/01/01 の形で入れてください'
    if (birthParsed.kind === 'ok') {
      query.birthDate = birthParsed.iso
      condition.push(`生年月日 ${formatBirth(birthParsed.iso)}`)
    }
    if (phone.trim() !== '') {
      query.phone = phone
      condition.push(`電話番号 ${phone}`)
    }
    if (Object.keys(found).length === 0 && condition.length === 0) found.search = '条件を1つ以上入れてください'
    setErrors(found)
    if (Object.keys(found).length > 0) {
      setOutcome({ kind: 'idle' })
      ;(found.patientNumber ? numberRef : found.kana ? kanaRef : found.birthDate ? birthRef : numberRef).current?.focus()
      return
    }
    setOutcome({ kind: 'searching' })
    try {
      const result = await searchPatients(query)
      if (!result.ok) {
        if (result.problem.status === 400 && Object.keys(result.problem.errors).length > 0) {
          const server = result.problem.errors
          setErrors({ patientNumber: server.patientNumber ?? '', kana: server.nameKanaPrefix ?? '', birthDate: server.birthDate ?? '', phone: server.phone ?? '', search: server.search ?? '' })
          setOutcome({ kind: 'idle' })
          return
        }
        setOutcome({ kind: 'failed', message: '探せませんでした。時間をおいて、もう一度［探す］を押してください。' })
        return
      }
      setOutcome({ kind: 'done', rows: result.value.results, truncated: result.value.truncated, condition: condition.join('、') })
    } catch (error) {
      setOutcome({ kind: 'failed', message: failure(error, '探せませんでした').replace('もう一度試してください', 'もう一度［探す］を押してください') })
    }
  }

  return (
    <section aria-labelledby="search-title">
      <h1 id="search-title">患者を探す</h1>
      {notice !== null && <Notice kind="warning">{notice}</Notice>}
      <form ref={formRef} className="search-form" onSubmit={(e) => void submit(e)} noValidate>
        <div className="search-fields">
          <label>
            患者ID
            <input ref={numberRef} className="id-input" value={number} inputMode="numeric" onChange={(e) => setNumber(e.target.value)} aria-invalid={Boolean(errors.patientNumber)} />
          </label>
          <label>
            カナ（先頭から）
            <input ref={kanaRef} value={kana} onChange={(e) => setKana(e.target.value)} onBlur={fixKana} aria-invalid={Boolean(errors.kana)} />
          </label>
          <label>
            生年月日
            <input ref={birthRef} value={birth} onChange={(e) => setBirth(e.target.value)} aria-invalid={Boolean(errors.birthDate)} />
            <span className="field-echo">{birthParsed.kind === 'ok' ? `→ ${formatBirth(birthParsed.iso, birthParsed.age)}` : ''}</span>
          </label>
          <label>
            電話番号
            <input value={phone} inputMode="tel" onChange={(e) => setPhone(e.target.value)} aria-invalid={Boolean(errors.phone)} />
          </label>
          <button type="submit" className="primary">
            探す
          </button>
        </div>
        <p className="field-hint">
          条件は1つ以上。複数入れると、すべてに合う患者を出します。カナはひらがな・半角で入れるとカタカナに直します。生年月日は 19800101 か 1980/01/01 の形で入れます。
        </p>
        {Object.entries(errors)
          .filter(([, message]) => message !== '')
          .map(([key, message]) => (
            <p key={key} className="field-error" role="alert">
              {message}
            </p>
          ))}
      </form>
      <div className="search-results">
        {outcome.kind === 'idle' && <p>条件を入れて［探す］を押してください。</p>}
        {outcome.kind === 'searching' && <p role="status">探しています…</p>}
        {outcome.kind === 'failed' && <Notice kind="error">{outcome.message}</Notice>}
        {outcome.kind === 'done' && outcome.rows.length === 0 && <p role="status">条件に合う患者はいません（条件：{outcome.condition}）。</p>}
        {outcome.kind === 'done' && outcome.rows.length > 0 && (
          <>
            <p role="status">
              {outcome.rows.length}人見つかりました（{outcome.condition}）。行を選んで Enter で開きます。
            </p>
            {outcome.truncated && (
              <Notice kind="warning">51件以上あります。先頭の50件だけを出しています。条件を足して絞り込んでください。</Notice>
            )}
            <PatientRowsTable caption="検索の結果" rows={outcome.rows} onOpen={onOpen} focusFirst />
          </>
        )}
      </div>
    </section>
  )
}
