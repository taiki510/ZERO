// 窓「テンプレートを記録に入れる」（#547。docs/specs/record-templates.md 14.3・14.4・14.7・14.8節。見本 design/mocks/tp-*.html）。
// 予診の聞き取り（#993）と栄養指導の記録（#1126）も同じ窓を使い、言葉と入れる欄だけを変える（14.9）。
// 選んだテンプレートと答えは、この部品の中にだけ持つ。診察画面は患者・受付を開くたびに作り直すので、前の患者の答えは残らない。
// 窓を閉じる・画面が消えた後に届いた応答は捨てる。入れる先の下書きが替わった（replaced）・書けなくなった（readOnly）ときは入れない。
import { useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, type PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { useUnsavedInput } from '../shell/unsaved'
import { Button, Candidates, Dialog, DialogActions, DialogBody, DialogCannot, DialogContext, DialogPatient, Mark, Notice, PatientNumber, ZeroLook } from '../ui'
import { fieldMaxLength, type Soap, type SoapField } from './api'
import { fetchTemplate, fetchTemplates, targetSections, templateUnitLabels, type TemplateDetail, type TemplateItem, type TemplateScope, type TemplateSummary } from './templateApi'
import { appendText, composedText, excludedItems, firstInvalid, hasAnswer, noAnswer, numberError, planInsert, sectionLetters, soapLabelsOf, type Answer, type Answers } from './templateText'
import styles from './TemplateDialog.module.css'

type Common = {
  patient: PatientDetail
  /** 入れる先の行（窓を開いたときのまま。下書きが替わっても変えない）。 */
  destination: ReactNode
  onCancel: () => void
}

/** 4欄の記録の下書き（医師の記録、栄養指導の記録）。 */
type SoapProps = Common & {
  target?: 'physician_soap' | 'nutrition_guidance'
  /** いまの4欄の文（入れるときに、この後ろに足す）。 */
  current: Soap
  readOnly: boolean
  /** 窓を開いた後に、入れる先の下書きが別のものに替わった。 */
  replaced: boolean
  onInsert: (next: Soap, addedLines: Partial<Record<SoapField, number>>) => void
}

/** 予診の聞き取り。下書きも自動の保存もないので、読むだけ・下書きが替わる状態（14.7 の G・H）はない。 */
type PreinterviewProps = Common & {
  target: 'preinterview_interview'
  /** いまの聞き取りの文。 */
  current: string
  onInsert: (next: string, addedLines: number) => void
}

type Props = SoapProps | PreinterviewProps

/** 聞き取りの欄の上限（preinterview.md）。 */
export const interviewMaxLength = 2000

const recordWords = {
  title: 'テンプレートを記録に入れる',
  kept: '記録の入力は残っています。',
  preview: '記録に入る文',
  action: '記録に入れる',
  answers: '答える（答えた項目だけが記録に入ります）',
  notYet: '記録には入っていません。',
} as const

const words = {
  physician_soap: recordWords,
  nutrition_guidance: recordWords,
  preinterview_interview: {
    title: 'テンプレートを聞き取りに入れる',
    kept: '予診の入力は残っています。',
    preview: '聞き取りに入る文',
    action: '聞き取りに入れる',
    answers: '答える（答えた項目だけが聞き取りに入ります）',
    notYet: '聞き取りには入っていません。',
  },
} as const

type Load<T> = { kind: 'loading' } | { kind: 'failed'; message: string } | { kind: 'ok'; value: T }

const forbiddenText = 'この操作の権限がありません。必要なら管理者に頼んでください。'

const scopeLabels: Record<TemplateScope, string> = { own: '自分', tenant: '医療機関' }

export function TemplateDialog(props: Props) {
  const { patient, destination, onCancel } = props
  const target = props.target ?? 'physician_soap'
  const word = words[target]
  const sections = targetSections[target]
  const labels = soapLabelsOf(target)
  const readOnly = props.target === 'preinterview_interview' ? false : props.readOnly
  const replaced = props.target === 'preinterview_interview' ? false : props.replaced
  const env = useContext(PatientsEnvContext)
  const [list, setList] = useState<Load<readonly TemplateSummary[]>>({ kind: 'loading' })
  const [query, setQuery] = useState('')
  /** 選んだテンプレート（null は候補を選ぶ段）。 */
  const [picked, setPicked] = useState<TemplateSummary | null>(null)
  const [detail, setDetail] = useState<Load<TemplateDetail>>({ kind: 'loading' })
  const [gone, setGone] = useState(false)
  const [answers, setAnswers] = useState<Answers>({})
  const [touched, setTouched] = useState<ReadonlySet<number>>(new Set())
  const [overflow, setOverflow] = useState<string | null>(null)
  /** 答えがあるまま閉じる・選び直すときの確かめ（14.7 の F）。 */
  const [discard, setDiscard] = useState<'close' | 'reselect' | null>(null)
  const pickRef = useRef<HTMLInputElement>(null)
  const answersRef = useRef<HTMLDivElement>(null)
  const backRef = useRef<HTMLButtonElement>(null)
  const returnFocus = useRef<HTMLElement | null>(null)
  /** 窓が消えた後と、後の読みを頼んだ後に届いた応答は使わない。 */
  const listSeq = useRef(0)
  const detailSeq = useRef(0)
  useEffect(
    () => () => {
      listSeq.current++
      detailSeq.current++
    },
    [],
  )

  const failureText = useCallback(
    (error: unknown, text: string): string => {
      if (error instanceof UnauthorizedError) env.onUnauthorized()
      if (error instanceof ForbiddenError) {
        env.onForbidden()
        return forbiddenText
      }
      return text
    },
    [env],
  )

  const loadList = useCallback(async () => {
    const mine = ++listSeq.current
    const failed = `テンプレートの一覧を読み込めませんでした。${word.kept}`
    setList({ kind: 'loading' })
    try {
      const r = await fetchTemplates(target)
      if (mine !== listSeq.current) return
      setList(r.ok ? { kind: 'ok', value: r.value } : { kind: 'failed', message: failed })
    } catch (error) {
      if (mine === listSeq.current) setList({ kind: 'failed', message: failureText(error, failed) })
    }
  }, [failureText, target, word])

  useEffect(() => {
    void (async () => {
      await loadList()
    })()
  }, [loadList])

  const loadDetail = async (row: TemplateSummary) => {
    const mine = ++detailSeq.current
    const failed = `テンプレートを読み込めませんでした。${word.kept}`
    setDetail({ kind: 'loading' })
    try {
      const r = await fetchTemplate(row.templateId)
      if (mine !== detailSeq.current) return
      if (r.ok) {
        // 使う場所にない欄の項目があれば、黙って落とさず、読めないものとする。
        if (r.value.items.some((i) => !sections.includes(i.section))) {
          setDetail({ kind: 'failed', message: failed })
          return
        }
        setDetail({ kind: 'ok', value: r.value })
      } else if (r.problem.status === 404) {
        setPicked(null)
        setGone(true)
        void loadList()
      } else {
        setDetail({ kind: 'failed', message: failed })
      }
    } catch (error) {
      if (mine === detailSeq.current) setDetail({ kind: 'failed', message: failureText(error, failed) })
    }
  }

  const pick = (row: TemplateSummary) => {
    setPicked(row)
    setGone(false)
    setAnswers({})
    setTouched(new Set())
    setOverflow(null)
    void loadDetail(row)
  }

  const reselect = () => {
    detailSeq.current++
    setPicked(null)
    setAnswers({})
    setTouched(new Set())
    setOverflow(null)
    setDiscard(null)
    window.setTimeout(() => pickRef.current?.focus(), 0)
  }

  const items: readonly TemplateItem[] = picked !== null && detail.kind === 'ok' ? detail.value.items : []
  const answered = hasAnswer(items, answers)
  useUnsavedInput(answered)
  const shownId = picked !== null && detail.kind === 'ok' ? detail.value.templateId : null

  // 答える段になったら、最初の項目にフォーカスを置く（14.4）。
  useEffect(() => {
    if (shownId !== null) answersRef.current?.querySelector<HTMLElement>('input')?.focus()
  }, [shownId])
  useEffect(() => {
    if (discard !== null) backRef.current?.focus()
  }, [discard])

  const ask = (kind: 'close' | 'reselect') => {
    if (!answered) {
      if (kind === 'close') onCancel()
      else reselect()
      return
    }
    returnFocus.current = document.activeElement instanceof HTMLElement ? document.activeElement : null
    setDiscard(kind)
  }
  const backToAnswers = () => {
    setDiscard(null)
    window.setTimeout(() => returnFocus.current?.focus(), 0)
  }

  const answer = (i: number, change: Partial<Answer>) => {
    setOverflow(null)
    setAnswers((now) => ({ ...now, [i]: { ...(now[i] ?? noAnswer), ...change } }))
  }

  const cannot = replaced
    ? '入れられない理由：入れる先の下書きは、別の画面で確定・破棄・取消されています。［やめる］を押して、記録の面の知らせを見てください。'
    : readOnly
      ? '入れられない理由：この記録は、いまこの画面から書けません。［やめる］を押して、記録の面の知らせを見てください。'
      : null

  const insert = () => {
    if (cannot !== null || !answered) return
    const invalid = firstInvalid(items, answers)
    if (invalid !== null) {
      setTouched(new Set(items.keys()))
      answersRef.current?.querySelector<HTMLElement>(`[data-item="${invalid}"] input`)?.focus()
      return
    }
    const over = (name: string, subject: string, length: number, max: number) =>
      setOverflow(
        `${name}に入れませんでした。${subject}が ${max.toLocaleString('ja-JP')}文字を超えます（いま入れると ${length.toLocaleString('ja-JP')}文字）。答えは残っています。答えを減らすか、［やめる］を押して（答えは消えます）${subject.trimEnd()}の文を短くしてください。`,
      )
    if (props.target === 'preinterview_interview') {
      const one = appendText(props.current, composedText(items, answers).interview ?? '', interviewMaxLength)
      if (!one.ok) over('聞き取り', '聞き取り', one.next.length, interviewMaxLength)
      else props.onInsert(one.next, one.addedLines)
      return
    }
    const plan = planInsert(props.current, composedText(items, answers))
    if (!plan.ok) over('記録', `${sectionLetters[plan.field]} `, plan.length, fieldMaxLength)
    else props.onInsert(plan.next, plan.addedLines)
  }

  const shownRows = list.kind === 'ok' ? list.value.filter((t) => t.name.includes(query)) : []
  const text = composedText(items, answers)
  const excluded = excludedItems(items, answers, sections)

  return (
    <ZeroLook>
      <Dialog title={word.title} onCancel={discard !== null ? backToAnswers : () => ask('close')} initialFocus={pickRef} fit>
        <DialogPatient
          label="対象の患者："
          name={patient.name}
          nameKana={patient.nameKana}
          patientNumber={<PatientNumber value={patient.patientNumber} />}
          birth={formatBirth(patient.birthDate, patient.age)}
          sex={sexLabels[patient.sex]}
          marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
        />
        <DialogContext>{destination}</DialogContext>

        {picked === null ? (
          <DialogBody label="テンプレートを選ぶ">
            {gone && <Notice kind="warning">このテンプレートは使えなくなりました。別のテンプレートを選んでください。</Notice>}
            {list.kind === 'loading' && <p role="status">テンプレートの一覧を読み込んでいます…</p>}
            {list.kind === 'failed' && (
              <>
                <Notice kind="error">{list.message}</Notice>
                <p>
                  <Button onClick={() => void loadList()}>一覧を読み直す</Button>
                </p>
              </>
            )}
            {list.kind === 'ok' && list.value.length === 0 && <p>使えるテンプレートはありません。自分のテンプレートは、左の列の［記録のテンプレート］で作れます。</p>}
            {!(list.kind === 'ok' && list.value.length === 0) && (
              <Candidates
                label="テンプレートを選ぶ"
                hint="名前の一部で絞り込めます。↑↓で移り、Enter で選びます。"
                inputRef={pickRef}
                keepOpen
                disabled={cannot !== null}
                value={query}
                onChange={setQuery}
                status={list.kind === 'ok' ? 'ready' : 'idle'}
                items={shownRows}
                itemKey={(t) => t.templateId}
                renderItem={(t) => (
                  <span className={styles.candidate}>
                    <span className={styles.scope}>{scopeLabels[t.scope]}</span>
                    <span>{t.name}</span>
                  </span>
                )}
                onPick={pick}
                emptyText={`「${query}」に合うテンプレートはありません。`}
                loadingText=""
                failedText=""
              />
            )}
          </DialogBody>
        ) : (
          <>
            <div className={styles.line}>
              <span>
                テンプレート：<b>{detail.kind === 'ok' ? detail.value.name : picked.name}</b>
              </span>
              <span className={styles.scope}>{scopeLabels[picked.scope]}</span>
              <span className={styles.spacer} />
              <Button variant="quiet" disabled={discard !== null} onClick={() => ask('reselect')}>
                別のテンプレートを選ぶ
              </Button>
            </div>
            {detail.kind === 'loading' && <p role="status">テンプレートを読み込んでいます…</p>}
            {detail.kind === 'failed' && (
              <>
                <Notice kind="error">{detail.message}</Notice>
                <p>
                  <Button onClick={() => void loadDetail(picked)}>もう一度読み込む</Button>
                </p>
              </>
            )}
            {detail.kind === 'ok' && (
              <div className={styles.fill}>
                <div className={styles.answers} ref={answersRef} role="group" aria-label={word.answers}>
                  {sections.map((field) => {
                    const inField = items.map((item, i) => ({ item, i })).filter(({ item }) => item.section === field)
                    if (inField.length === 0) return null
                    return (
                      <section key={field}>
                        <h3 className={styles.sectionTitle}>{field === 'interview' ? '聞き取り' : labels[field]}</h3>
                        {inField.map(({ item, i }) => (
                          <ItemField
                            key={i}
                            index={i}
                            item={item}
                            answer={answers[i] ?? noAnswer}
                            showError={touched.has(i)}
                            onChange={(change) => answer(i, change)}
                            onBlur={() => setTouched((now) => new Set(now).add(i))}
                            onEnter={insert}
                          />
                        ))}
                      </section>
                    )
                  })}
                </div>
                <div className={styles.preview} role="region" aria-label={word.preview} tabIndex={0}>
                  <h3 className={styles.sectionTitle}>{word.preview}</h3>
                  {sections.map((field) =>
                    text[field] === undefined ? null : (
                      <div key={field}>
                        <h4 className={styles.outTitle}>{field === 'interview' ? '今の文の後ろ' : `${sectionLetters[field]} の今の文の後ろ`}</h4>
                        <p className={styles.out}>{text[field]}</p>
                      </div>
                    ),
                  )}
                  <div className={styles.none}>
                    <b>{excluded.length === 0 ? '入らない項目：なし' : `入らない項目（${excluded.length}件）`}</b>
                    {excluded.length > 0 && (
                      <ul>
                        {excluded.map((e, i) => (
                          <li key={i}>{e}</li>
                        ))}
                      </ul>
                    )}
                  </div>
                </div>
              </div>
            )}
          </>
        )}

        {overflow !== null && <Notice kind="error">{overflow}</Notice>}
        {discard === null ? (
          <>
            {cannot !== null ? (
              <DialogCannot>{cannot}</DialogCannot>
            ) : (
              picked !== null && detail.kind === 'ok' && !answered && <DialogCannot>入れられない理由：答えた項目がありません。</DialogCannot>
            )}
            <DialogActions
              cancel={<Button onClick={() => ask('close')}>やめる</Button>}
              action={
                picked !== null &&
                detail.kind === 'ok' && (
                  <Button variant="primary" disabled={cannot !== null || !answered} onClick={insert}>
                    {word.action}
                  </Button>
                )
              }
            />
          </>
        ) : (
          <>
            <Notice kind="warning">{`答えた内容があります。${word.notYet}捨てて${discard === 'close' ? '閉じますか' : '選び直しますか'}`}</Notice>
            <DialogActions
              cancel={
                <Button ref={backRef} onClick={backToAnswers}>
                  答えに戻る
                </Button>
              }
              action={<Button onClick={discard === 'close' ? onCancel : reselect}>{discard === 'close' ? '答えを捨てて閉じる' : '答えを捨てて選び直す'}</Button>}
            />
          </>
        )}
      </Dialog>
    </ZeroLook>
  )
}

/** 答える項目1つ。どれも、何も選ばれていない・空の状態で始まる（前の患者・前回の答えを出さない）。 */
function ItemField({
  index,
  item,
  answer,
  showError,
  onChange,
  onBlur,
  onEnter,
}: {
  index: number
  item: TemplateItem
  answer: Answer
  showError: boolean
  onChange: (change: Partial<Answer>) => void
  onBlur: () => void
  onEnter: () => void
}) {
  const id = `template-item-${index}`
  if (item.kind === 'text') {
    return (
      <div className={styles.item} data-item={index}>
        <label className={styles.check}>
          <input type="checkbox" checked={answer.include} onChange={(e) => onChange({ include: e.target.checked })} />
          この文を入れる
        </label>
        <div className={styles.body}>{item.body}</div>
      </div>
    )
  }
  if (item.kind === 'choice') {
    const multiple = item.selection === 'multiple'
    return (
      <div className={styles.item} data-item={index} role="group" aria-labelledby={id}>
        <div className={styles.legend}>
          <span id={id}>
            {item.label}
            {multiple && '（いくつでも）'}
          </span>
          {!multiple && answer.choices.length > 0 && (
            <Button
              variant="quiet"
              aria-label={`答えを消す　${item.label}`}
              onClick={(e) => {
                // 押したボタンが消えるので、同じ項目の最初の選択肢へフォーカスを移す（UI-7-6）。
                const first = e.currentTarget.closest('[data-item]')?.querySelector<HTMLInputElement>('input')
                onChange({ choices: [] })
                first?.focus()
              }}
            >
              答えを消す
            </Button>
          )}
        </div>
        <div className={styles.options}>
          {item.choices.map((choice, c) => (
            <label key={c} className={styles.option}>
              <input
                type={multiple ? 'checkbox' : 'radio'}
                name={id}
                checked={answer.choices.includes(c)}
                onChange={(e) => onChange({ choices: !multiple ? [c] : e.target.checked ? [...answer.choices, c] : answer.choices.filter((x) => x !== c) })}
              />
              {choice}
            </label>
          ))}
        </div>
      </div>
    )
  }
  const error = showError ? numberError(item, answer.value) : null
  return (
    <div className={styles.item} data-item={index}>
      <label className={styles.legend} htmlFor={id}>
        {item.label}
      </label>
      <div className={styles.options}>
        <input
          id={id}
          type="text"
          inputMode="decimal"
          autoComplete="off"
          className={error === null ? styles.number : `${styles.number} ${styles.invalid}`}
          aria-invalid={error !== null || undefined}
          aria-describedby={`${id}-hint${error !== null ? ` ${id}-error` : ''}`}
          value={answer.value}
          onChange={(e) => onChange({ value: e.target.value })}
          onBlur={onBlur}
          onKeyDown={(e) => {
            if (e.key !== 'Enter' || e.nativeEvent.isComposing || e.keyCode === 229) return
            e.preventDefault()
            onEnter()
          }}
        />
        <span>{templateUnitLabels[item.unit ?? '']}</span>
      </div>
      <span id={`${id}-hint`} className={styles.hint}>
        半角の数字（{item.decimalPlaces === 0 ? '整数' : `小数${item.decimalPlaces}桁まで`}）
      </span>
      {error !== null && (
        <span id={`${id}-error`} className={styles.error}>
          {error}
        </span>
      )}
    </div>
  )
}
