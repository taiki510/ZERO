// 画面B：新しい患者の登録（B1：入力、B2：重複の疑いの確かめ。docs/specs/patients-ui.md 4.2〜4.4節。REQ-201、REQ-202）。
// 器（#820 の画面の設計6節）：見出しの行と下の帯は動かさず、入力（B1）・候補の表（B2）の区画だけを送る。
// 状態（入力と requestId）は業務画面の枠が持つ。候補を開いて確かめる間（4.3節）も、入力と requestId を捨てないため。
import { useEffect, useLayoutEffect, useRef, type Dispatch, type FormEvent, type SetStateAction } from 'react'
import { UnauthorizedError } from '../auth/session'
import { fetchRegistrationAccepting, ForbiddenError, NetworkError, parseCandidates, parseRegistered, registerPatient, searchPatients, type Candidate, type Registered } from './api'
import { identityText, useFailureText } from './env'
import { formatBirth, normalizeKana, parseBirthDate, sameText, sexLabels, sexOrder } from './format'
import type { RegistrationResult, SentRegistration } from './lateRegistration'
import { fieldOrder, validateForm, type RegForm, type RegState } from './registration'
import { Button, Mark, Notice, PatientNumber, TextField, ZeroLook } from '../ui'
import { Choice, Choices } from './Choices'
import { takesPress } from './pressGuard'
import { RowIdentityMarks } from './RowIdentityMarks'
import frame from './PatientFrame.module.css'
import styles from './RegisterScreen.module.css'

type Props = {
  state: RegState
  setState: Dispatch<SetStateAction<RegState>>
  /** 登録した患者を開く。sent は、その登録の送信（開く前に離れたときに、結果を知らせるため）。 */
  onRegistered: (registered: Registered, afterUnknown: boolean, sent: SentRegistration) => void
  /** 既に登録されていた患者を開く（［患者ID … を開く］）。 */
  onOpenReused: (registered: Registered) => void
  /**
   * 送信の答えが届いた。画面に当てる（apply を呼ぶ）かどうかは、枠が決める：この登録から離れていれば当てずに知らせ、
   * 離れる前の確かめが出ている間は持っておく（この画面はもう消えていることがある。#1539）。
   */
  onAnswer: (sent: SentRegistration, answer: RegistrationResult | { readonly kind: 'unauthorized' }, apply: () => void) => void
  onOpenCandidate: (candidate: Candidate) => void
  /** 読み込んでいる候補を開くのをやめる（入力に戻った・別人として登録した後に届いても、候補を開かない。#1510） */
  onStopOpening?: () => void
}

export function RegisterScreen({ state, setState, onRegistered, onOpenReused, onAnswer, onOpenCandidate, onStopOpening }: Props) {
  const failure = useFailureText()
  const b2Ref = useRef<HTMLHeadingElement>(null)
  const { form, phase } = state
  const locked = phase === 'sending' || phase === 'unknown' || phase === 'reused'

  /** 送信の答えで B2 が出た（出し直された）時刻。帯のボタンの場所が動かないので、候補を見る前の続けての押しを受けない（6節）。 */
  const replacedAt = useRef<number | null>(null)
  const phaseBefore = useRef(phase)
  // B2 の見出しが出たのと同じ描画でフォーカスを移す（4.3節）。
  useLayoutEffect(() => {
    // 「別の人だった」で戻ってきたとき（この画面を開いた時点で B2）は、押したボタンが別の画面のものなので数えない
    if (phase === 'candidates' && phaseBefore.current === 'sending') replacedAt.current = performance.now()
    phaseBefore.current = phase
    if (phase === 'candidates') b2Ref.current?.focus()
  }, [phase, state.candidates])
  const pressInBand = (clicks: number, run: () => void) => {
    if (!takesPress(replacedAt, clicks)) return b2Ref.current?.focus()
    onStopOpening?.()
    run()
  }

  const fields = useRef<Record<string, HTMLInputElement | null>>({})
  const fieldRef = (name: string) => (el: HTMLInputElement | null) => {
    fields.current[name] = el
  }
  const focusField = (name: string) => fields.current[name]?.focus()

  // 画面を開いたときだけ、氏名の欄にフォーカスを置く（開いたときの段が入力のとき）。
  const openedPhase = useRef(phase)
  useEffect(() => {
    if (openedPhase.current === 'input') focusField('name')
  }, [])

  // 新しい患者の登録の止まりを、開いたときに1回だけ読む（書き終えてから止まると、患者を待たせて書き直しになる）。読めなければ何も出さず、［登録する］の答えに任せる。
  const apply = useRef(setState)
  useEffect(() => {
    apply.current = setState
  })
  useEffect(() => {
    let live = true
    fetchRegistrationAccepting()
      .then((r) => {
        // 送って断られた知らせは、先に届いていれば置き換えない
        if (live && r.ok) apply.current((s) => (s.stopped === 'sent' || s.phase !== 'input' ? s : { ...s, stopped: r.value ? null : 'opened' }))
      })
      .catch(() => {})
    return () => {
      live = false
    }
  }, [])

  /** 断られて入力に戻ったときに、フォーカスを置くところ。押したボタンは送っている間に消えるので、戻った描画で置く。 */
  const submitRef = useRef<HTMLButtonElement>(null)
  const returnTo = useRef<'submit' | 'name' | null>(null)
  useLayoutEffect(() => {
    const target = returnTo.current
    if (phase !== 'input' || target === null) return
    returnTo.current = null
    // 待つ間に窓や別の欄へ移っていれば動かさない
    if (document.activeElement !== null && document.activeElement !== document.body) return
    if (target === 'submit') submitRef.current?.focus()
    else focusField('name')
  })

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
      focusField(first ?? 'name')
      return
    }
    const fromUnknown = phase === 'unknown'
    const fromCandidates = phase === 'candidates'
    const sent: SentRegistration = { requestId: state.requestId, sentAt: new Date().toISOString(), nameKana: body.nameKana, birthDate: body.birthDate }
    /** 登録されなかった答え。前の送信の結果が分からないままなら、送り直しの判定より前に断られただけのことがあるので、「できなかった」と言い切らない。 */
    const refused = (kind: 'failed' | 'forbidden'): RegistrationResult => ({ kind: state.mayBeRegistered ? 'unclear' : kind })
    const unknown = () => onAnswer(sent, { kind: 'unclear' }, () => setState((s) => ({ ...s, phase: 'unknown', mayBeRegistered: true })))
    setState((s) => ({ ...s, form: { ...s.form, nameKana: body.nameKana }, errors: {}, formError: null, stopped: null, phase: 'sending', lastDecision: decision, sentAt: sent.sentAt }))
    try {
      const result = await registerPatient({
        ...body,
        requestId: state.requestId,
        ...(decision ? { duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds: state.candidates.map((c) => c.patientId) } } : {}),
      })
      if (result.ok) {
        onAnswer(sent, { kind: 'registered', patient: result.value }, () => onRegistered(result.value, fromUnknown, sent))
        return
      }
      const { problem } = result
      if (problem.status === 409 && problem.type === 'duplicate-candidates') {
        const parsed = parseCandidates(problem.body)
        onAnswer(sent, { kind: 'candidates' }, () => setState((s) => {
          const before = s.shownIds
          const added = before.length === 0 ? [] : parsed.candidates.map((c) => c.patientId).filter((id) => !before.includes(id))
          return {
            ...s,
            phase: 'candidates',
            candidates: parsed.candidates,
            truncated: parsed.truncated,
            shownIds: parsed.candidates.map((c) => c.patientId),
            addedIds: added,
            mayBeRegistered: false,
          }
        }))
        return
      }
      if (problem.status === 409 && problem.type === 'request-id-reused') {
        let registered: Registered | null = null
        try {
          registered = problem.body.registeredPatient ? parseRegistered(problem.body.registeredPatient) : null
        } catch {
          registered = null
        }
        onAnswer(sent, { kind: 'reused', patient: registered }, () => setState((s) => ({ ...s, phase: 'reused', reused: registered })))
        return
      }
      if (problem.status === 409 && problem.type === 'patient-number-not-confirmed') {
        // サーバーは同じ識別子の登録を先に探すので、前の送信の結果が分からなかったときも、登録していないと言い切れる（db-backup-restore.md 6.3）
        onAnswer(sent, { kind: 'stopped' }, () => {
          returnTo.current = fromCandidates ? 'name' : 'submit'
          setState((s) => ({ ...s, phase: 'input', stopped: 'sent', mayBeRegistered: false }))
        })
        return
      }
      if (problem.status >= 500) {
        // 登録できたかどうか分からない（503 commit-outcome-unknown・temporarily-unavailable など）。4.4節。
        unknown()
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
        onAnswer(sent, refused('failed'), () => {
          setState((s) => ({ ...s, phase: 'input', errors: errorsFromServer, formError }))
          if (first) focusField(first)
        })
        return
      }
      onAnswer(sent, refused('failed'), () =>
        setState((s) => ({ ...s, phase: fromUnknown ? 'unknown' : 'input', formError: '登録できませんでした。入力は残っています。時間をおいてもう一度試してください。' })),
      )
    } catch (error) {
      if (error instanceof NetworkError) {
        unknown()
        return
      }
      // ここに来るほかの失敗は、読めない形の 2xx など。離れた後の知らせでは「できなかった」と言い切らない
      const answer = error instanceof UnauthorizedError ? ({ kind: 'unauthorized' } as const) : error instanceof ForbiddenError ? refused('forbidden') : ({ kind: 'unclear' } as const)
      onAnswer(sent, answer, () => {
        const message = failure(error, '登録できませんでした。入力は残っています')
        setState((s) => ({ ...s, phase: fromUnknown ? 'unknown' : 'input', formError: message === '' ? null : message, mayBeRegistered: answer.kind === 'unclear' }))
      })
    }
  }

  const submit = (e: FormEvent) => {
    e.preventDefault()
    if (phase === 'input') void send(false)
  }

  const birth = parseBirthDate(form.birth)

  if (phase === 'candidates') {
    return (
      <section aria-labelledby="reg-b2-title" className={frame.screen}>
        <ZeroLook>
          <div className={frame.head}>
            <h1 id="reg-b2-title" ref={b2Ref} tabIndex={-1} className={frame.title}>
              登録の前に確かめてください：同じカナ・生年月日の患者が {state.candidates.length} 人います（まだ登録していません）
            </h1>
          </div>
          {state.addedIds.length > 0 && (
            <div className={frame.notices}>
              <Notice kind="warning">
                確かめている間に、同じカナ・生年月日の患者が増えました（患者ID{' '}
                {state.candidates
                  .filter((c) => state.addedIds.includes(c.patientId))
                  .map((c) => c.patientNumber.padStart(7, '0'))
                  .join('、')}
                ）。もう一度確かめてください。
              </Notice>
            </div>
          )}
          <div className={`${frame.area} ${styles.candidates}`}>
            <CandidatesTable state={state} onOpenCandidate={onOpenCandidate} />
          </div>
          <div className={frame.band}>
            <p className={styles.hint}>候補の住所・電話番号はこの表に出ません。開くと、入力した内容と並べて違いを示します。</p>
            {state.truncated && (
              <Notice kind="warning">
                同じカナ・生年月日の患者が50人を超えています。全員を確かめられないため、この画面では別人として登録できません。入力（特に生年月日・カナ）を確かめてください。
              </Notice>
            )}
            <div className={frame.bandActions}>
              <Button onClick={(e) => pressInBand(e.detail, () => setState((s) => ({ ...s, phase: 'input' })))}>入力に戻る</Button>
              <span className={frame.spacer} />
              {!state.truncated && (
                <Button variant="heavy" onClick={(e) => pressInBand(e.detail, () => void send(true))}>
                  別人として登録する
                </Button>
              )}
            </div>
          </div>
        </ZeroLook>
      </section>
    )
  }

  const input = (name: keyof RegForm) => ({
    ref: fieldRef(name === 'birth' ? 'birthDate' : name),
    value: form[name],
    error: state.errors[name === 'birth' ? 'birthDate' : name],
    onChange: (e: { target: { value: string } }) => set(name, e.target.value),
  })

  return (
    <section aria-labelledby="reg-title" className={frame.screen}>
      <ZeroLook>
        <div className={frame.head}>
          <h1 id="reg-title" className={frame.title}>
            新しい患者を登録する
          </h1>
          <span className={frame.muted}>* は必ず入れる欄</span>
        </div>
        <form className={frame.fill} onSubmit={submit} noValidate aria-label="新しい患者の登録">
          <div className={`${frame.area} ${frame.padded}`}>
            <fieldset disabled={locked} className={styles.fields}>
              <div className={styles.row}>
                <TextField label="氏名（漢字またはアルファベット）*" hint="例：架空 太郎、TARO KAKU" size={28} {...input('name')} />
                <TextField
                  label="氏名（カナ）*"
                  hint="全角カタカナ。姓と名の間に空白（ひらがな・半角は直します）"
                  size={36}
                  {...input('nameKana')}
                  onBlur={() => {
                    fixKana()
                    void checkEarly()
                  }}
                />
              </div>
              <div className={styles.row}>
                <TextField label="生年月日*" hint={birth.kind === 'ok' ? `→ ${formatBirth(birth.iso, birth.age)}` : '19800101 か 1980/01/01'} size={14} {...input('birth')} onBlur={() => void checkEarly()} />
                <Choices legend="性別*" error={state.errors.sex}>
                  {sexOrder.map((s, i) => (
                    <Choice key={s}>
                      <input ref={i === 0 ? fieldRef('sex') : undefined} type="radio" name="reg-sex" value={s} checked={form.sex === s} onChange={() => set('sex', s)} />
                      {sexLabels[s]}
                    </Choice>
                  ))}
                </Choices>
              </div>
              <div className={styles.row}>
                <TextField label="郵便番号" hint="7桁の数字（ハイフンは入れても入れなくてもよい）" numeric size={10} {...input('postalCode')} />
                <div className={styles.grow}>
                  <TextField label="住所" fill className={styles.long} {...input('address')} />
                </div>
              </div>
              <div className={styles.row}>
                <TextField label="電話番号" hint="数字とハイフン" size={18} {...input('phone')} />
              </div>
            </fieldset>
          </div>
          <div className={frame.notices}>
            {state.early !== null && (
              <p role="status" className={styles.early}>
                ▶ {state.early}
              </p>
            )}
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
            {state.stopped !== null && <StoppedNotice sent={state.stopped === 'sent'} />}
            {state.formError !== null && <Notice kind="error">{state.formError}</Notice>}
          </div>
          <div className={frame.band}>
            <div className={frame.bandActions}>
              {phase === 'sending' && <p role="status">登録しています…</p>}
              {phase === 'input' && (
                <Button ref={submitRef} type="submit" variant="primary">
                  登録する
                </Button>
              )}
              {phase === 'unknown' && (
                <Button variant="primary" onClick={() => void send(state.lastDecision)}>
                  登録されたか確かめる
                </Button>
              )}
              {phase === 'reused' && state.reused !== null && <ReusedOpen registered={state.reused} onOpen={onOpenReused} />}
            </div>
          </div>
        </form>
      </ZeroLook>
    </section>
  )
}

/** 新しい患者の登録の止まり（患者番号の門。#1643 の画面の設計 5節）。門はいつでも開くので、欄も［登録する］も止めない。 */
function StoppedNotice({ sent }: { sent: boolean }) {
  return (
    <Notice kind="warning">
      <div className={styles.stopped}>
        <p>{`${sent ? '登録していません。いまは' : 'いまは、'}新しい患者を登録できません。これまでに渡した患者番号の確かめが終わっていないためです。`}</p>
        <p>{`${sent ? 'この' : '新しい'}患者は紙で受け付け、管理者に知らせてください。登録済みの患者の受付と診療は続けられます。`}</p>
        {sent && <p>入力は残っていますが、画面がロックされると消えます。紙に控えてください。登録できるようになったら、［登録する］を押してください。</p>}
      </div>
    </Notice>
  )
}

function ReusedOpen({ registered, onOpen }: { registered: Registered; onOpen: (r: Registered) => void }) {
  return (
    <Button variant="primary" onClick={() => onOpen(registered)}>
      患者ID {registered.patientNumber.padStart(7, '0')} を開く
    </Button>
  )
}

const COLUMNS = 7

/** 候補の表。候補ごとに、行の下の段に［開いて確かめる］を置く（1人の行とボタンの間に、ほかの人を挟まない。4.3節）。 */
function CandidatesTable({ state, onOpenCandidate }: { state: RegState; onOpenCandidate: (c: Candidate) => void }) {
  const { body } = validateForm(state.form)
  return (
    <table className={styles.table}>
      <caption className="visually-hidden">同じカナ・生年月日の患者</caption>
      <thead>
        <tr>
          <th scope="col">患者ID</th>
          <th scope="col">氏名</th>
          <th scope="col">カナ</th>
          <th scope="col">生年月日（年齢）</th>
          <th scope="col">性別</th>
          <th scope="col">最終来院日</th>
          <th scope="col">印</th>
        </tr>
      </thead>
      <tbody>
        <tr className={styles.group}>
          <th colSpan={COLUMNS} scope="rowgroup">
            登録しようとしている内容
          </th>
        </tr>
        {body !== null && (
          <>
            <tr className={styles.first}>
              <td className={styles.nowrap}>（未登録）</td>
              <td>{body.name}</td>
              <td>{body.nameKana}</td>
              <td className={styles.nowrap}>{formatBirth(body.birthDate, (parseBirthDate(state.form.birth) as { age?: number }).age)}</td>
              <td>{sexLabels[body.sex]}</td>
              <td>―</td>
              <td>―</td>
            </tr>
            <tr>
              <td />
              <td colSpan={COLUMNS - 1}>
                郵便番号 {body.postalCode ?? 'なし'} ／ 住所 {body.address ?? 'なし'} ／ 電話番号 {body.phone ?? 'なし'}
              </td>
            </tr>
          </>
        )}
        <tr className={styles.group}>
          <th colSpan={COLUMNS} scope="rowgroup">
            既に登録されている患者
          </th>
        </tr>
      </tbody>
      {state.candidates.map((c) => (
        <tbody key={c.patientId} data-candidate>
          <tr className={styles.first} aria-label={identityText(c)}>
            <td>
              <PatientNumber value={c.patientNumber} />
              {state.addedIds.includes(c.patientId) && <Mark kind="caution">増えた</Mark>}
              {state.checkedDifferent.includes(c.patientId) && <span className={styles.checked}>開いて確かめた：別の人</span>}
            </td>
            <td>
              {c.name} {body !== null && !sameText(c.name, body.name) && <Mark kind="caution">違う</Mark>}
            </td>
            <td>{c.nameKana}</td>
            <td className={styles.nowrap}>{formatBirth(c.birthDate, c.age)}</td>
            <td className={styles.nowrap}>
              {sexLabels[c.sex]} {body !== null && c.sex !== body.sex && <Mark kind="caution">違う</Mark>}
            </td>
            <td className={styles.nowrap}>{c.lastVisitDate === null ? '受付の記録なし' : c.lastVisitDate.replaceAll('-', '/')}</td>
            <td>{c.hasActiveIdentityLink ? <RowIdentityMarks row={{ hasSameKana: false, hasActiveIdentityLink: true }} /> : '―'}</td>
          </tr>
          <tr>
            <td />
            <td colSpan={COLUMNS - 1}>
              <Button onClick={() => onOpenCandidate(c)}>患者ID {c.patientNumber.padStart(7, '0')} を開いて確かめる（まだ登録しません）</Button>
            </td>
          </tr>
        </tbody>
      ))}
    </table>
  )
}
