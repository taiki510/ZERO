// 画面A：患者を探す（docs/specs/patients-ui.md 4.1節。REQ-203、NFR-027 の5・6）。
// 器（#820 の画面の設計5節）：見出しの行 → 検索の行 → 件数と条件 → 結果の表（ここだけを送る）→ 選んだ行の帯。
// 開くボタンは行ごとに置かず、選んだ患者の識別を大きく出した帯の［患者を開く］だけにする（隣の行を押す誤りを、押す前に読める形で減らす。HZ-001）。
// 探すのは Enter か［探す］のときだけ。患者IDで1件だけ出ても自動では開かず、結果の行にフォーカスを移す（UI-3-11）。
// 結果が2件以上のときは、画面の側から行を選ばない（#1409、HZ-015・HZ-001。同じ読みの先頭の患者を、続けての Enter で開かせない）。
// 応答を待つ間に条件を打ち直していたら、前の条件の結果は出すだけで、1件でも行を選ばず、フォーカスも移さない（#1476、HZ-015・HZ-001）。
import { useEffect, useLayoutEffect, useRef, useState, type FormEvent } from 'react'
import { searchPatients, type IdentityRow, type SearchQuery } from './api'
import { formatBirth, normalizeKana, normalizePatientNumberInput, parseBirthDate, sexLabels } from './format'
import { identityText, useFailureText } from './env'
import { Button, ListArea, Notice, PatientNumber, Table, TextField, ZeroLook, type Column } from '../ui'
import { RowIdentityMarks } from './RowIdentityMarks'
import { BandIdentity, BandNotChosen } from './BandIdentity'
import frame from './PatientFrame.module.css'
import styles from './SearchScreen.module.css'

type Props = {
  onOpen: (row: IdentityRow) => void
  /** 探し始めた（［探す］・欄の Enter）。前に開こうとした患者の読み込みを、枠がやめる（#1539）。 */
  onSearchStart?: () => void
  /** F2 などで、患者IDの欄にフォーカスを置くたびに変わる値。 */
  focusKey: number
  /** 画面の上に残す知らせ（照らし合わせていた患者を閉じたときなど。4.3節）。 */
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

const columns: Column<IdentityRow>[] = [
  { key: 'patientNumber', header: '患者ID', noWrap: true, cell: (row) => <PatientNumber value={row.patientNumber} /> },
  { key: 'name', header: '氏名', cell: (row) => row.name },
  { key: 'kana', header: 'カナ', cell: (row) => row.nameKana },
  { key: 'birth', header: '生年月日（年齢）', noWrap: true, cell: (row) => formatBirth(row.birthDate, row.age) },
  { key: 'sex', header: '性別', noWrap: true, cell: (row) => sexLabels[row.sex] },
  { key: 'marks', header: '印', cell: (row) => (row.hasSameKana || row.hasActiveIdentityLink ? <RowIdentityMarks row={row} /> : '―') },
]

export function SearchScreen({ onOpen, onSearchStart, focusKey, notice, initialPatientNumber = null }: Props) {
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
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [focusTarget, setFocusTarget] = useState<{ key: string; n: number } | null>(null)
  /** 結果が2件以上のときに、一覧の区画へフォーカスを移す求めの数（区画では Enter を押しても何も開かない）。 */
  const [areaFocus, setAreaFocus] = useState(0)
  /** 探した回。先に頼んだ検索の応答が後から届いたら捨てる（帯と開く患者を、後に頼んだ検索のままにする。UI-6-12・HZ-001）。 */
  const asked = useRef(0)
  /** 今の欄の内容。応答が届いたときに、頼んだときの内容と比べる（打ち直したら、前の条件の結果へ進めない）。カナは画面が自分で直すので、直した形で比べる。 */
  const typed = JSON.stringify([number, normalizeKana(kana).value, birth, phone])
  const typedNow = useRef(typed)
  useLayoutEffect(() => {
    typedNow.current = typed
  }, [typed])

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
    onSearchStart?.()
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
    const round = ++asked.current
    if (Object.keys(found).length > 0) {
      setOutcome({ kind: 'idle' })
      ;(found.patientNumber ? numberRef : found.kana ? kanaRef : found.birthDate ? birthRef : numberRef).current?.focus()
      return
    }
    // 待つ間に職員が別の欄へ移していたら、フォーカスを奪わない（UI-7-6）
    const from = document.activeElement
    setOutcome({ kind: 'searching' })
    try {
      const result = await searchPatients(query)
      if (asked.current !== round) return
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
      const rows = result.value.results
      setOutcome({ kind: 'done', rows, truncated: result.value.truncated, condition: condition.join('、') })
      // 1件だけなら、条件に合うただ1人なので、その行を選ぶ（自動では開かない。UI-3-11）。2件以上なら、職員が選ぶまで、どの行も選ばない（前の検索の選びも残さない）。
      // 待つ間に打ち直していたら「今の条件に合うただ1人」ではないので、1件でも選ばず、フォーカスも移さない（続けての Enter で、前の条件の患者を開かせない。#1476）
      const retyped = typedNow.current !== typed
      const only = rows.length === 1 && !retyped ? rows[0] : undefined
      setSelectedId(only?.patientId ?? null)
      const active = document.activeElement
      const free = !retyped && (active === null || active === document.body || active === from)
      setFocusTarget(free && only !== undefined ? { key: only.patientId, n: round } : null)
      if (free && rows.length > 1) setAreaFocus((n) => n + 1)
    } catch (error) {
      if (asked.current !== round) return
      setOutcome({ kind: 'failed', message: failure(error, '探せませんでした').replace('もう一度試してください', 'もう一度［探す］を押してください') })
    }
  }

  const rows = outcome.kind === 'done' ? outcome.rows : []
  const selected = rows.find((row) => row.patientId === selectedId) ?? null

  return (
    <section aria-labelledby="search-title" className={frame.screen}>
      <ZeroLook>
        <div className={frame.head}>
          <h1 id="search-title" className={frame.title}>
            患者を探す
          </h1>
        </div>
        <form ref={formRef} className={frame.fixed} onSubmit={(e) => void submit(e)} noValidate aria-label="患者を探す条件">
          {notice !== null && <Notice kind="warning">{notice}</Notice>}
          <div className={styles.fields}>
            <TextField label="患者ID" numeric ref={numberRef} value={number} inputMode="numeric" size={9} error={errors.patientNumber} onChange={(e) => setNumber(e.target.value)} />
            <TextField label="カナ（先頭から）" ref={kanaRef} value={kana} size={24} error={errors.kana} onChange={(e) => setKana(e.target.value)} onBlur={fixKana} />
            <TextField
              label="生年月日"
              ref={birthRef}
              value={birth}
              size={14}
              error={errors.birthDate}
              hint={birthParsed.kind === 'ok' ? `→ ${formatBirth(birthParsed.iso, birthParsed.age)}` : undefined}
              onChange={(e) => setBirth(e.target.value)}
            />
            <TextField label="電話番号" value={phone} inputMode="tel" size={16} error={errors.phone} onChange={(e) => setPhone(e.target.value)} />
            <span className={styles.submit}>
              <Button type="submit" variant="primary">
                探す
              </Button>
            </span>
          </div>
          {errors.search && (
            <p className={styles.error} role="alert">
              {errors.search}
            </p>
          )}
          <p className={styles.hint}>
            条件は1つ以上。複数入れると、すべてに合う患者を出します。カナはひらがな・半角で入れるとカタカナに直します。生年月日は 19800101 か 1980/01/01 の形で入れます。
          </p>
        </form>
        {rows.length > 0 && outcome.kind === 'done' && (
          <div className={`${frame.fixed} ${styles.count}`}>
            <p role="status">
              {rows.length}人見つかりました（{outcome.condition}）。行を選んで Enter で開きます。
            </p>
            {outcome.truncated && <Notice kind="warning">51件以上あります。先頭の50件だけを出しています。条件を足して絞り込んでください。</Notice>}
          </div>
        )}
        <ListArea className={`${frame.area} ${frame.list}`} focusRequest={areaFocus}>
          {outcome.kind === 'idle' && <p className={frame.message}>条件を入れて［探す］を押してください。</p>}
          {outcome.kind === 'searching' && (
            <p role="status" className={frame.message}>
              探しています…
            </p>
          )}
          {outcome.kind === 'failed' && (
            <div className={frame.padded}>
              <Notice kind="error">{outcome.message}</Notice>
            </div>
          )}
          {outcome.kind === 'done' && rows.length === 0 && (
            <p role="status" className={frame.message}>
              条件に合う患者はいません（条件：{outcome.condition}）。
            </p>
          )}
          {rows.length > 0 && (
            <Table
              caption="検索の結果。↑↓ で行を選び、Enter で患者を開きます"
              captionHidden
              columns={columns}
              rows={rows}
              rowKey={(row) => row.patientId}
              rowLabel={identityText}
              emptyText=""
              selectedKey={selectedId}
              onSelect={(row) => setSelectedId(row.patientId)}
              onRowFocus={(row) => setSelectedId(row.patientId)}
              onOpen={onOpen}
              focusRequest={focusTarget}
              onFocusRequestHandled={() => setFocusTarget(null)}
            />
          )}
        </ListArea>
        {selected === null && rows.length > 0 && <BandNotChosen text="患者を選んでいません。一覧の行を選んでください。" />}
        {selected !== null && (
          <section aria-label="選んだ行の操作" className={frame.band}>
            <BandIdentity row={selected} />
            <div className={frame.bandActions}>
              <Button variant="primary" onClick={() => onOpen(selected)}>
                患者を開く
              </Button>
            </div>
          </section>
        )}
      </ZeroLook>
    </section>
  )
}
