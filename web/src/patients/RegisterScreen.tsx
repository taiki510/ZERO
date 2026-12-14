// 画面B：新しい患者の登録（B1：入力、B2：重複の疑いの確かめ。docs/specs/patients-ui.md 4.2〜4.4節。REQ-201、REQ-202）。
// 状態（入力と requestId）は業務画面の枠が持つ。候補を開いて確かめる間（4.3節）も、入力と requestId を捨てないため。
import { useEffect, useLayoutEffect, useRef, type Dispatch, type FormEvent, type SetStateAction } from 'react'
import { NetworkError, parseCandidates, parseRegistered, registerPatient, searchPatients, type Candidate, type Registered } from './api'
import { useFailureText } from './env'
import { formatBirth, normalizeKana, parseBirthDate, sameText, sexLabels, sexOrder } from './format'
import { fieldOrder, validateForm, type RegForm, type RegState } from './registration'
import { Notice, PatientNumber } from '../ui'

type Props = {
  state: RegState
  setState: Dispatch<SetStateAction<RegState>>
  onRegistered: (registered: Registered, afterUnknown: boolean) => void
  onOpenCandidate: (candidate: Candidate) => void
}

export function RegisterScreen({ state, setState, onRegistered, onOpenCandidate }: Props) {
  const failure = useFailureText()
  const headingRef = useRef<HTMLHeadingElement>(null)
  const b2Ref = useRef<HTMLHeadingElement>(null)
  const { form, phase } = state
  const locked = phase === 'sending' || phase === 'unknown' || phase === 'reused'

  // B2 の見出しが出たのと同じ描画でフォーカスを移す（4.3節）。
  useLayoutEffect(() => {
    if (phase === 'candidates') b2Ref.current?.focus()
  }, [phase, state.candidates])

  // 画面を開いたときだけ、氏名の欄にフォーカスを置く（開いたときの段が入力のとき）。
  const openedPhase = useRef(phase)
  useEffect(() => {
    if (openedPhase.current === 'input') document.getElementById('reg-name')?.focus()
  }, [])

  const set = (field: keyof RegForm, value: string) => setState((s) => ({ ...s, form: { ...s.form, [field]: value } }))

  const fixKana = () => {
    const k = normalizeKana(form.nameKana)
    if (k.value !== form.nameKana) set('nameKana', k.value)
    return k.value
  }

  // 早めの知らせ（4.2節）：カナと生年月日の両方を入れて欄を離れたら、同じカナ・生年月日の患者を数える。同じ値では問い直さない。
  const checkEarly = async () => {
    const kana = normalizeKana(form.nameKana)
    const birth = parseBirthDate(form.birth)
    if (kana.value === '' || kana.invalid !== '' || birth.kind !== 'ok') return
    const key = `${kana.value}|${birth.iso}`
    if (key === state.earlyKey) return
    setState((s) => ({ ...s, earlyKey: key }))
    try {
      const result = await searchPatients({ nameKanaExact: kana.value, birthDate: birth.iso })
      const text = !result.ok
        ? null
        : result.value.truncated
          ? '同じカナ・生年月日の患者が50人以上います'
          : result.value.results.length > 0
            ? `同じカナ・生年月日の患者が ${result.value.results.length} 人います（登録の前に確かめます）`
            : null
      setState((s) => (s.earlyKey === key ? { ...s, early: text } : s))
    } catch {
      // 早めの知らせは補助。登録のときの確かめ（B2）は必ず行う。
    }
  }

  const send = async (decision: boolean) => {
    const { errors, body } = validateForm(form)
    if (body === null) {
      setState((s) => ({ ...s, errors, formError: null }))
      const first = fieldOrder.find((f) => errors[f] !== undefined)
      document.getElementById(`reg-${first ?? 'name'}`)?.focus()
      return
    }
    const fromUnknown = phase === 'unknown'
    setState((s) => ({ ...s, form: { ...s.form, nameKana: body.nameKana }, errors: {}, formError: null, phase: 'sending', lastDecision: decision }))
    try {
      const result = await registerPatient({
        ...body,
        requestId: state.requestId,
        ...(decision ? { duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds: state.candidates.map((c) => c.patientId) } } : {}),
      })
      if (result.ok) {
        onRegistered(result.value, fromUnknown)
        return
      }
      const { problem } = result
      if (problem.status === 409 && problem.type === 'duplicate-candidates') {
        const parsed = parseCandidates(problem.body)
        setState((s) => {
          const before = s.shownIds
          const added = before.length === 0 ? [] : parsed.candidates.map((c) => c.patientId).filter((id) => !before.includes(id))
          return {
            ...s,
            phase: 'candidates',
            candidates: parsed.candidates,
            truncated: parsed.truncated,
            shownIds: parsed.candidates.map((c) => c.patientId),
            addedIds: added,
          }
        })
        return
      }
      if (problem.status === 409 && problem.type === 'request-id-reused') {
        let registered: Registered | null = null
        try {
          registered = problem.body.registeredPatient ? parseRegistered(problem.body.registeredPatient) : null
        } catch {
          registered = null
        }
        setState((s) => ({ ...s, phase: 'reused', reused: registered }))
        return
      }
      if (problem.status >= 500) {
        // 登録できたかどうか分からない（503 commit-outcome-unknown・temporarily-unavailable など）。4.4節。
        setState((s) => ({ ...s, phase: 'unknown' }))
        return
      }
      if (problem.status === 400) {
        const errorsFromServer: Record<string, string> = {}
        let other: string | null = null
        for (const [key, message] of Object.entries(problem.errors)) {
          if ((fieldOrder as readonly string[]).includes(key)) errorsFromServer[key] = message
          else other = message
        }
        const first = fieldOrder.find((f) => errorsFromServer[f] !== undefined)
        // 欄の誤りも知らないキーの文もない 400（偽造リクエスト対策のトークンの誤りなど）でも、登録できなかったことを文字で残す（UI-6-2・6-3）。
        const formError =
          other !== null ? `登録できませんでした。入力は残っています。${other}` : first === undefined ? '登録できませんでした。入力は残っています。時間をおいてもう一度試してください。' : null
        setState((s) => ({ ...s, phase: 'input', errors: errorsFromServer, formError }))
        if (first) document.getElementById(`reg-${first}`)?.focus()
        return
      }
      setState((s) => ({ ...s, phase: fromUnknown ? 'unknown' : 'input', formError: '登録できませんでした。入力は残っています。時間をおいてもう一度試してください。' }))
    } catch (error) {
      if (error instanceof NetworkError) {
        setState((s) => ({ ...s, phase: 'unknown' }))
        return
      }
      const message = failure(error, '登録できませんでした。入力は残っています')
      setState((s) => ({ ...s, phase: fromUnknown ? 'unknown' : 'input', formError: message === '' ? null : message }))
    }
  }

  const submit = (e: FormEvent) => {
    e.preventDefault()
    if (phase === 'input') void send(false)
  }

  const err = (field: string) =>
    state.errors[field] ? (
      <span className="field-error" id={`reg-${field}-error`}>
        {state.errors[field]}
      </span>
    ) : null

  const birth = parseBirthDate(form.birth)
  const desc = (field: string) => (state.errors[field] ? `reg-${field}-error` : undefined)

  if (phase === 'candidates') {
    return (
      <section aria-labelledby="reg-b2-title">
        <h1 id="reg-b2-title" ref={b2Ref} tabIndex={-1}>
          登録の前に確かめてください：同じカナ・生年月日の患者が {state.candidates.length} 人います（まだ登録していません）
        </h1>
        {state.addedIds.length > 0 && (
          <Notice kind="warning">
            確かめている間に、同じカナ・生年月日の患者が増えました（患者ID{' '}
            {state.candidates
              .filter((c) => state.addedIds.includes(c.patientId))
              .map((c) => c.patientNumber.padStart(7, '0'))
              .join('、')}
            ）。もう一度確かめてください。
          </Notice>
        )}
        <CandidatesTable state={state} onOpenCandidate={onOpenCandidate} />
        <p className="field-hint">候補の住所・電話番号はこの表に出ません。開くと、入力した内容と並べて違いを示します。</p>
        <div className="form-actions b2-actions">
          <button type="button" onClick={() => setState((s) => ({ ...s, phase: 'input' }))}>
            入力に戻る
          </button>
          <span className="spacer" />
          {state.truncated ? (
            <Notice kind="warning">
              同じカナ・生年月日の患者が50人を超えています。全員を確かめられないため、この画面では別人として登録できません。入力（特に生年月日・カナ）を確かめてください。
            </Notice>
          ) : (
            <button type="button" className="danger" onClick={() => void send(true)}>
              別人として登録する
            </button>
          )}
        </div>
      </section>
    )
  }

  return (
    <section aria-labelledby="reg-title">
      <h1 id="reg-title" ref={headingRef}>
        新しい患者を登録する
      </h1>
      {phase === 'unknown' && (
        <Notice kind="warning">
          登録できたかどうか確かめられませんでした。入力した内容は残っています。［登録されたか確かめる］を押してください（同じ内容でもう一度送ります。既に登録されていれば、その患者が開きます。二重には登録されません）。
        </Notice>
      )}
      {phase === 'reused' && (
        <Notice kind="error">
          {state.reused === null
            ? 'この登録の画面から、既に患者が登録されています。患者を探して、登録された内容を確かめてください。'
            : `この登録の画面から、既に患者が登録されています（患者ID ${state.reused.patientNumber.padStart(7, '0')}）。入力した内容とは違う内容で登録されています。その患者を開いて、登録された内容を確かめ、違っていれば訂正してください。`}
        </Notice>
      )}
      {state.formError !== null && <Notice kind="error">{state.formError}</Notice>}
      <form className="reg-form" onSubmit={submit} noValidate aria-label="新しい患者の登録">
        <fieldset disabled={locked} className="plain">
          <div className="form-row">
            <label htmlFor="reg-name">氏名（漢字またはアルファベット）*</label>
            <input id="reg-name" value={form.name} onChange={(e) => set('name', e.target.value)} aria-invalid={Boolean(state.errors.name)} aria-describedby={desc('name')} />
            <span className="field-hint">例：架空 太郎、TARO KAKU</span>
            {err('name')}
          </div>
          <div className="form-row">
            <label htmlFor="reg-nameKana">氏名（カナ）*</label>
            <input
              id="reg-nameKana"
              value={form.nameKana}
              onChange={(e) => set('nameKana', e.target.value)}
              onBlur={() => {
                fixKana()
                void checkEarly()
              }}
              aria-invalid={Boolean(state.errors.nameKana)}
              aria-describedby={desc('nameKana')}
            />
            <span className="field-hint">全角カタカナ。姓と名の間に空白（ひらがな・半角は直します）</span>
            {err('nameKana')}
          </div>
          <div className="form-row">
            <label htmlFor="reg-birthDate">生年月日*</label>
            <input id="reg-birthDate" value={form.birth} onChange={(e) => set('birth', e.target.value)} onBlur={() => void checkEarly()} aria-invalid={Boolean(state.errors.birthDate)} aria-describedby={desc('birthDate')} />
            <span className="field-echo">{birth.kind === 'ok' ? `→ ${formatBirth(birth.iso, birth.age)}` : '19800101 か 1980/01/01'}</span>
            {err('birthDate')}
          </div>
          <div className="form-row" role="radiogroup" aria-labelledby="reg-sex-label" aria-describedby={desc('sex')}>
            <span id="reg-sex-label" className="label">
              性別*
            </span>
            <span>
              {sexOrder.map((s, i) => (
                <label key={s} className="choice">
                  <input id={i === 0 ? 'reg-sex' : undefined} type="radio" name="reg-sex" value={s} checked={form.sex === s} onChange={() => set('sex', s)} />
                  {sexLabels[s]}
                </label>
              ))}
            </span>
            {err('sex')}
          </div>
          <div className="form-row">
            <label htmlFor="reg-postalCode">郵便番号</label>
            <input id="reg-postalCode" className="id-input" value={form.postalCode} onChange={(e) => set('postalCode', e.target.value)} aria-invalid={Boolean(state.errors.postalCode)} aria-describedby={desc('postalCode')} />
            <span className="field-hint">7桁の数字（ハイフンは入れても入れなくてもよい）</span>
            {err('postalCode')}
          </div>
          <div className="form-row">
            <label htmlFor="reg-address">住所</label>
            <input id="reg-address" className="wide" value={form.address} onChange={(e) => set('address', e.target.value)} aria-describedby={desc('address')} />
            {err('address')}
          </div>
          <div className="form-row">
            <label htmlFor="reg-phone">電話番号</label>
            <input id="reg-phone" value={form.phone} onChange={(e) => set('phone', e.target.value)} aria-describedby={desc('phone')} />
            <span className="field-hint">数字とハイフン</span>
            {err('phone')}
          </div>
        </fieldset>
        {state.early !== null && (
          <p role="status" className="early-notice">
            ▶ {state.early}
          </p>
        )}
        <p className="field-hint">* は必ず入れる欄</p>
        <div className="form-actions">
          {phase === 'sending' && <p role="status">登録しています…</p>}
          {phase === 'input' && (
            <button type="submit" className="primary">
              登録する
            </button>
          )}
          {phase === 'unknown' && (
            <button type="button" className="primary" onClick={() => void send(state.lastDecision)}>
              登録されたか確かめる
            </button>
          )}
          {phase === 'reused' && state.reused !== null && <ReusedOpen registered={state.reused} onOpen={(r) => onRegistered(r, true)} />}
        </div>
      </form>
    </section>
  )
}

function ReusedOpen({ registered, onOpen }: { registered: Registered; onOpen: (r: Registered) => void }) {
  return (
    <button type="button" className="primary" onClick={() => onOpen(registered)}>
      患者ID {registered.patientNumber.padStart(7, '0')} を開く
    </button>
  )
}

function CandidatesTable({ state, onOpenCandidate }: { state: RegState; onOpenCandidate: (c: Candidate) => void }) {
  const { body } = validateForm(state.form)
  return (
    <div className="table-scroll b2-table">
      <table className="patient-table">
        <caption>同じカナ・生年月日の患者</caption>
        <thead>
          <tr>
            <th scope="col">患者ID</th>
            <th scope="col">氏名</th>
            <th scope="col">カナ</th>
            <th scope="col">生年月日（年齢）</th>
            <th scope="col">性別</th>
            <th scope="col">最終来院日</th>
            <th scope="col">印</th>
            <th scope="col">操作</th>
          </tr>
        </thead>
        <tbody>
          <tr className="row-group">
            <th colSpan={8} scope="rowgroup">
              登録しようとしている内容
            </th>
          </tr>
          {body !== null && (
            <>
              <tr>
                <td>（未登録）</td>
                <td>{body.name}</td>
                <td>{body.nameKana}</td>
                <td>{formatBirth(body.birthDate, (parseBirthDate(state.form.birth) as { age?: number }).age)}</td>
                <td>{sexLabels[body.sex]}</td>
                <td>―</td>
                <td>―</td>
                <td />
              </tr>
              <tr>
                <td />
                <td colSpan={7}>
                  郵便番号 {body.postalCode ?? 'なし'} ／ 住所 {body.address ?? 'なし'} ／ 電話番号 {body.phone ?? 'なし'}
                </td>
              </tr>
            </>
          )}
          <tr className="row-group">
            <th colSpan={8} scope="rowgroup">
              既に登録されている患者
            </th>
          </tr>
          {state.candidates.map((c) => (
            <tr key={c.patientId}>
              <td>
                <PatientNumber value={c.patientNumber} />
                {state.addedIds.includes(c.patientId) && <strong className="tag">増えた</strong>}
                {state.checkedDifferent.includes(c.patientId) && <strong className="tag">開いて確かめた：別の人</strong>}
              </td>
              <td>
                {c.name}
                {body !== null && !sameText(c.name, body.name) && <strong className="tag">違う</strong>}
              </td>
              <td>{c.nameKana}</td>
              <td>{formatBirth(c.birthDate, c.age)}</td>
              <td>
                {sexLabels[c.sex]}
                {body !== null && c.sex !== body.sex && <strong className="tag">違う</strong>}
              </td>
              <td>{c.lastVisitDate === null ? '受付の記録なし' : c.lastVisitDate.replaceAll('-', '/')}</td>
              <td>{c.hasActiveIdentityLink ? '同一人物の疑い' : '―'}</td>
              <td>
                <button type="button" onClick={() => onOpenCandidate(c)}>
                  患者ID {c.patientNumber.padStart(7, '0')} を開いて確かめる（まだ登録しません）
                </button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
