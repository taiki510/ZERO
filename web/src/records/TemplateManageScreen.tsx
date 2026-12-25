// 画面 TP「記録のテンプレート」（#547）と「医療機関のテンプレート」（#992）。docs/specs/record-templates.md 14.6・14.7・14.9節。見本 design/mocks/tp-manage.html。
// scope が own なら自分のテンプレート（医師は医師の記録（SOAP）と予診の聞き取り、看護師は予診の聞き取り（#993）、管理栄養士は栄養指導の記録（#1126））、tenant なら管理者が扱う医療機関のテンプレート。
// 患者に結び付かない画面で、患者の情報は読まない・持たない。範囲を替えるときは key を分けて作り直す（入力・版の番号・遅れた応答を持ち越さない）。
// 出し分けは表示の補助で、許可の判断はサーバーが行う（ADR-0005）。他の職員のテンプレートは、サーバーが返さない。
import { useCallback, useContext, useEffect, useLayoutEffect, useMemo, useRef, useState, type Ref } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { Button, Dialog, DialogActions, formatTime, Mark, Notice, SelectField, Table, TextArea, TextField, ZeroLook } from '../ui'
import { soapFields } from './api'
import {
  createTemplate,
  fetchFacilityTemplates,
  fetchTemplate,
  fetchTemplates,
  targetSections,
  templateUnitLabels,
  updateTemplate,
  type FacilityTemplateSummary,
  type TemplateDetail,
  type TemplateKind,
  type TemplateScope,
  type TemplateSection,
  type TemplateTarget,
} from './templateApi'
import { contentOf, emptyForm, formOf, hasErrors, newItem, noErrors, signature, validate, type EditForm, type EditItem, type FormErrors, type ItemField } from './templateForm'
import { soapLabelsOf } from './templateText'
import styles from './TemplateManageScreen.module.css'

type Load<T> = { kind: 'loading' } | { kind: 'failed' } | { kind: 'ok'; value: T }

/** 開いているもの。新しいテンプレートは、作成の要求の印を保存できるまで変えない（送り直しで二重に作らない）。 */
type Editing = { kind: 'new'; requestId: string } | { kind: 'existing'; templateId: string; target: TemplateTarget }

type SaveState =
  | { kind: 'idle' }
  | { kind: 'sending' }
  | { kind: 'saved'; at: string }
  | { kind: 'error'; message: string }
  | { kind: 'warning'; message: string }

/**
 * 別の画面が先に保存したときの知らせの枠。server は読んで見比べた後だけ入る。
 * done は、［この入力で保存する］［保存されている内容で直し始める］の後。2回目の押下が別の操作に当たらないよう、枠は同じ高さで残し、
 * ボタンを押せなくして文だけを替える。枠は、次に欄を変える・別の行を開くと消える。
 */
type Conflict = { readonly server: TemplateDetail | null; readonly done: null | 'saved' | 'adopted' }

/** save：［テンプレートを保存する］。view：［保存されている内容を見る］。server：読んだ内容の見出し。name：名前の欄。 */
type FocusTarget = 'save' | 'view' | 'server' | 'name'

/** 移る先（保存していない入力の確かめの文に使う）。 */
type Target = { kind: 'new' } | { kind: 'row'; row: Row }

type Row = FacilityTemplateSummary

/** 使う場所の並び（一覧の並びと、作るときの選択肢の順）。 */
const allTargets: readonly TemplateTarget[] = ['physician_soap', 'nutrition_guidance', 'preinterview_interview']

const targetColumnLabels: Record<TemplateTarget, string> = { physician_soap: '医師の記録', nutrition_guidance: '栄養指導の記録', preinterview_interview: '予診' }
const targetLabels: Record<TemplateTarget, string> = { physician_soap: '医師の記録（SOAP）', nutrition_guidance: '栄養指導の記録（SOAP）', preinterview_interview: '予診の聞き取り' }
/** 使う場所が1つの職員の、見出しの右の「使う場所：」。管理栄養士の画面では「栄養指導の記録」だけにする（14.9 の #1126）。 */
const ownPlaceLabels: Record<TemplateTarget, string> = { ...targetLabels, nutrition_guidance: '栄養指導の記録' }
const useLabels: Record<TemplateTarget, string> = { physician_soap: '診察画面で使う', nutrition_guidance: '栄養指導で使う', preinterview_interview: '予診で使う' }

const kindLabels: Record<TemplateKind, string> = { choice: '選択肢', number: '数値', text: '決まった文' }

/** 案内の3行目：測った値・検査の値をテンプレートに写させない（HZ-177）。 */
const valueGuides: Record<TemplateTarget, string> = {
  physician_soap: '予診の測定値と検査の値は、診察画面の［O欄に引用］で入れてください。',
  nutrition_guidance: '体重や検査の値は、テンプレートに入れないでください。値は、記録を書く画面の左に日付つきで出ます。',
  preinterview_interview: '血圧・体重などの測定値は、テンプレートに入れず、予診の測定値の欄に入れてください。',
}
/** 医療機関のテンプレートの、栄養指導と使う場所を選ぶ前の3行目（どの場所でも誤りにならない文。14.9 の #992）。 */
const facilityValueGuide = '体重などの測定値と検査の値は、テンプレートに入れないでください。'

/** 範囲（自分のもの／医療機関のもの）で替わる言葉。 */
const words = {
  own: {
    title: '記録のテンプレート',
    table: '自分のテンプレート',
    empty: '自分のテンプレートはまだありません。',
    revisionConflict: 'このテンプレートは、別の画面で先に保存されています。入力は残っています。',
    nameInUse: '同じ名前のテンプレートがあります。別の名前を入れてください。',
    limit: '自分のテンプレートは 100件までです。使わないものを開いて、中身を書き換えてください。',
    footnote: '保存しても、これまでの記録は変わりません。',
  },
  tenant: {
    title: '医療機関のテンプレート',
    table: '医療機関のテンプレート',
    empty: '医療機関のテンプレートはまだありません。',
    revisionConflict: 'このテンプレートは、別の画面か、別の管理者が先に保存しました。入力は残っています。',
    nameInUse: '使う場所が同じで、使っているテンプレートに、同じ名前があります。別の名前を入れてください。',
    limit: '医療機関のテンプレートは 200件までです。同じ使う場所の使わないものを開いて、中身を書き換えてください。',
    footnote: '保存すると、次に開いた職員から新しい中身になります。これまでの記録は変わりません。',
  },
} as const

const inputError = '入力に誤りがあります。項目を確かめてください。'

type Props = { onDirtyChange: (dirty: boolean) => void } & (
  | {
      scope?: 'own'
      /** 医師の記録（SOAP）のテンプレートを作れる（record.physician.write）。 */
      physician: boolean
      /** 予診の聞き取りのテンプレートを作れる（preinterview.record）。 */
      preinterview: boolean
      /** 栄養指導の記録のテンプレートを作れる（record.nutrition.write）。 */
      nutrition?: boolean
    }
  | {
      scope: 'tenant'
      /** 作る・直すことができる（settings.update）。なければ読むだけ。 */
      canUpdate: boolean
    }
)

export function TemplateManageScreen(props: Props) {
  const { onDirtyChange } = props
  const scope: TemplateScope = props.scope ?? 'own'
  const facility = props.scope === 'tenant'
  const physician = props.scope !== 'tenant' && props.physician
  const preinterview = props.scope !== 'tenant' && props.preinterview
  const nutrition = props.scope !== 'tenant' && props.nutrition === true
  const canUpdate = props.scope !== 'tenant' || props.canUpdate
  const text = words[scope]
  const env = useContext(PatientsEnvContext)
  /** 使う場所（並びは allTargets の順）。 */
  const targets = useMemo<readonly TemplateTarget[]>(() => {
    const writable: Record<TemplateTarget, boolean> = { physician_soap: physician, nutrition_guidance: nutrition, preinterview_interview: preinterview }
    return facility ? allTargets : allTargets.filter((t) => writable[t])
  }, [facility, physician, nutrition, preinterview])
  const choosing = targets.length > 1
  const [list, setList] = useState<Load<readonly Row[]>>({ kind: 'loading' })
  const [editing, setEditing] = useState<Editing | null>(null)
  const [detail, setDetail] = useState<Load<null>>({ kind: 'ok', value: null })
  const [form, setForm] = useState<EditForm>(emptyForm)
  const [base, setBase] = useState<string>(signature(emptyForm))
  const [revision, setRevision] = useState(0)
  const [save, setSave] = useState<SaveState>({ kind: 'idle' })
  const [errors, setErrors] = useState<FormErrors>(noErrors)
  const [conflict, setConflict] = useState<Conflict | null>(null)
  /** 保存されている内容を読んでいる開いた回（同じ回で二重に読まない。遅れた応答が後の状態を上書きしないように）。 */
  const readingFor = useRef<number | null>(null)
  const [ask, setAsk] = useState<Target | null>(null)
  /** 操作の結果が出た後のフォーカスの行き先（押したボタンが押せなくなる・消えるため。UI-7-6）。 */
  const [focusTo, setFocusTo] = useState<{ readonly to: FocusTarget } | null>(null)
  const saveRef = useRef<HTMLButtonElement>(null)
  const viewRef = useRef<HTMLButtonElement>(null)
  const serverRef = useRef<HTMLHeadingElement>(null)
  const stayRef = useRef<HTMLButtonElement>(null)
  const nameRef = useRef<HTMLInputElement>(null)
  const targetRef = useRef<HTMLSelectElement>(null)
  const screenRef = useRef<HTMLElement>(null)
  /** 開き直したら進める。前に開いたものの応答は当てない。 */
  const seq = useRef(0)
  const listSeq = useRef(0)

  const dirty = editing !== null && detail.kind === 'ok' && signature(form) !== base
  // 表示と同じ確定の中で知らせる（保存できた直後に離れても、前の印で確かめが出ないように）。
  useLayoutEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])
  useEffect(() => () => onDirtyChange(false), [onDirtyChange])

  useEffect(() => {
    if (focusTo === null) return
    if (focusTo.to === 'server') {
      // 読んだ内容は入力の一番下に出るので、見出しまで送ってから移る（押して何も変わらないように見せない）。
      serverRef.current?.scrollIntoView?.({ block: 'start' })
      serverRef.current?.focus({ preventScroll: true })
    } else if (focusTo.to === 'name') {
      nameRef.current?.focus()
    } else {
      // 送っている間にほかの操作へ移っていたら、動かさない。
      const active = document.activeElement
      const lost = active === null || active === document.body || active === saveRef.current || (active as HTMLButtonElement).disabled === true
      if (lost) (focusTo.to === 'view' ? viewRef : saveRef).current?.focus()
    }
  }, [focusTo])

  const handle = useCallback(
    (error: unknown) => {
      if (error instanceof UnauthorizedError) env.onUnauthorized()
      else if (error instanceof ForbiddenError) env.onForbidden()
    },
    [env],
  )

  const loadList = useCallback(async (): Promise<readonly Row[] | null> => {
    const mine = ++listSeq.current
    const fail = () => {
      if (mine === listSeq.current) setList({ kind: 'failed' })
      return null
    }
    try {
      let found: readonly Row[]
      if (facility) {
        const r = await fetchFacilityTemplates()
        if (mine !== listSeq.current) return null
        if (!r.ok) return fail()
        // 使う場所の順にまとめ、その中は API の順のまま。
        found = allTargets.flatMap((target) => r.value.filter((t) => t.target === target))
      } else {
        // 使う場所ごとに読む。片方だけ読めないときも失敗にする（読めた分だけ出すと「ない」と読める。UI-6-10）。
        const results = await Promise.all(targets.map(async (target) => ({ target, r: await fetchTemplates(target, true) })))
        if (mine !== listSeq.current) return null
        const own: Row[] = []
        for (const { target, r } of results) {
          if (!r.ok) return fail()
          own.push(...r.value.filter((t) => t.scope === 'own').map((t) => ({ ...t, target })))
        }
        found = own
      }
      setList({ kind: 'ok', value: found })
      return found
    } catch (error) {
      handle(error)
      return fail()
    }
  }, [facility, handle, targets])

  const open = useCallback(
    async (templateId: string, target: TemplateTarget) => {
      const mine = ++seq.current
      setEditing({ kind: 'existing', templateId, target })
      setDetail({ kind: 'loading' })
      setSave({ kind: 'idle' })
      setConflict(null)
      setErrors(noErrors)
      try {
        const r = await fetchTemplate(templateId, scope)
        if (mine !== seq.current) return
        if (!r.ok || r.value.items.some((i) => !targetSections[target].includes(i.section))) {
          setDetail({ kind: 'failed' })
          return
        }
        const next = formOf(r.value, target)
        setForm(next)
        setBase(signature(next))
        setRevision(r.value.revision)
        setDetail({ kind: 'ok', value: null })
      } catch (error) {
        handle(error)
        if (mine === seq.current) setDetail({ kind: 'failed' })
      }
    },
    [handle, scope],
  )

  // 開いたら一覧を読み、先頭を開く。
  useEffect(() => {
    void (async () => {
      const found = await loadList()
      if (found !== null && found.length > 0 && seq.current === 0) await open(found[0].templateId, found[0].target)
    })()
  }, [loadList, open])

  const startNew = () => {
    seq.current++
    setEditing({ kind: 'new', requestId: crypto.randomUUID() })
    setDetail({ kind: 'ok', value: null })
    // 使う場所が2つある職員には、既定を置かずに選ばせる（作った後は変えられないため）。
    const next: EditForm = { ...emptyForm, target: choosing ? '' : targets[0] }
    setForm(next)
    setBase(signature(next))
    setSave({ kind: 'idle' })
    setConflict(null)
    setErrors(noErrors)
    window.setTimeout(() => (choosing ? targetRef : nameRef).current?.focus(), 0)
  }

  const go = (target: Target) => (target.kind === 'new' ? startNew() : void open(target.row.templateId, target.row.target))
  const request = (target: Target) => {
    if (dirty) setAsk(target)
    else go(target)
  }

  const change = (f: (now: EditForm) => EditForm) => {
    setForm(f)
    setSave((s) => (s.kind === 'saved' ? { kind: 'idle' } : s))
    // 保存・直し始めた後の枠は、次に欄を変えたら消す（衝突を解く前の枠は残す）。
    setConflict((c) => (c !== null && c.done !== null ? null : c))
  }
  /** 欄を変えたら、その欄の誤りだけを消す（UI-6-4）。 */
  const clearError = (field: 'target' | 'name' | 'order' | 'items') => setErrors((e) => ({ ...e, [field]: undefined }))
  const changeItem = (key: number, patch: Partial<EditItem>) => {
    change((f) => ({ ...f, items: f.items.map((i) => (i.key === key ? { ...i, ...patch } : i)) }))
    setErrors((e) => {
      const rest: Partial<Record<ItemField, string>> = { ...e.byKey[key] }
      for (const field of Object.keys(patch) as ItemField[]) delete rest[field]
      const byKey = { ...e.byKey, [key]: rest }
      if (Object.keys(rest).length === 0) delete byKey[key]
      // 決まった文の合計の誤りは、文を変えたら消す。
      return { ...e, byKey, items: patch.body === undefined ? e.items : undefined }
    })
  }

  const addItem = (kind: TemplateKind) => {
    if (form.target === '') return
    const item = newItem(kind, form.target)
    change((f) => ({ ...f, items: [...f.items, item] }))
    clearError('items')
    window.setTimeout(() => screenRef.current?.querySelector<HTMLElement>(`[data-key="${item.key}"] input, [data-key="${item.key}"] textarea`)?.focus(), 0)
  }
  const move = (index: number, by: -1 | 1) => {
    const key = form.items[index].key
    change((f) => {
      const items = [...f.items]
      const [item] = items.splice(index, 1)
      items.splice(index + by, 0, item)
      return { ...f, items }
    })
    // 押したボタンは行と一緒に動く。端に着いて押せなくなったら、反対向きのボタンへ移す（UI-7-6）。
    window.setTimeout(() => {
      const row = screenRef.current?.querySelector<HTMLElement>(`[data-key="${key}"]`)
      const button = row?.querySelector<HTMLButtonElement>(`button[data-move="${by}"]`)
      ;(button?.disabled === true ? row?.querySelector<HTMLButtonElement>(`button[data-move="${-by}"]`) : button)?.focus()
    }, 0)
  }
  const removeItem = (index: number) => {
    change((f) => ({ ...f, items: f.items.filter((_, i) => i !== index) }))
    clearError('items')
    window.setTimeout(() => {
      const rows = screenRef.current?.querySelectorAll<HTMLElement>('[data-key]')
      const next = rows?.[Math.min(index, (rows?.length ?? 1) - 1)]
      ;(next?.querySelector<HTMLElement>('button[data-remove]') ?? screenRef.current?.querySelector<HTMLElement>('button[data-add]'))?.focus()
    }, 0)
  }

  /** withRevision：衝突を見比べた後の［この入力で保存する］は、読み直した版を使う。 */
  const submit = async (withRevision?: number) => {
    if (editing === null || detail.kind !== 'ok' || save.kind === 'sending' || !canUpdate) return
    // 見比べた後の保存は、枠を残したまま送る。それ以外の保存では、枠を片付ける。
    const fromConflict = withRevision !== undefined
    if (!fromConflict) setConflict(null)
    const found = validate(form)
    setErrors(found)
    if (hasErrors(found)) {
      setConflict(null)
      setSave({ kind: 'error', message: inputError })
      window.setTimeout(() => screenRef.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus(), 0)
      return
    }
    const mine = seq.current
    const target = form.target as TemplateTarget // validate を通った入力は、使う場所が決まっている。
    const content = contentOf(form)
    const sent = signature(form)
    setSave({ kind: 'sending' })
    try {
      const r =
        editing.kind === 'new'
          ? await createTemplate(editing.requestId, target, content, scope)
          : await updateTemplate(editing.templateId, withRevision ?? revision, content, scope)
      if (mine !== seq.current) return
      if (r.ok) {
        // 保存はできた。この後の読み直しに失敗しても「保存できたか分からない」にはしない。
        setBase(sent)
        setEditing({ kind: 'existing', templateId: r.value.templateId, target })
        setRevision(r.value.revision)
        await loadList() // 読めなければ、左の一覧が失敗を出す。
        // 次の版の番号を得るために中身を読み直す。
        const again = await fetchTemplate(r.value.templateId, scope).catch((error: unknown) => {
          handle(error)
          return null
        })
        if (mine !== seq.current) return
        if (again !== null && again.ok) {
          const next = formOf(again.value, target)
          setForm(next)
          setBase(signature(next))
          setRevision(again.value.revision)
        }
        setConflict((c) => (fromConflict && c !== null ? { ...c, done: 'saved' } : null))
        setSave({ kind: 'saved', at: new Date().toISOString() })
        setFocusTo({ to: 'save' })
        return
      }
      if (r.problem.type === 'record-template-revision-conflict') {
        setConflict({ server: null, done: null })
        setSave({ kind: 'idle' })
        setFocusTo({ to: 'view' })
        return
      }
      setConflict(null)
      switch (r.problem.type) {
        case 'record-template-name-in-use':
          setErrors({ byKey: {}, name: text.nameInUse })
          // 見比べた後の保存は、枠の代わりに知らせを置く（枠が消えて本体が伸び、2回目の押下が別の操作に当たらないように）。
          setSave(fromConflict ? { kind: 'error', message: inputError } : { kind: 'idle' })
          setFocusTo({ to: 'name' })
          return
        case 'request-id-reused':
          await loadList()
          setSave({ kind: 'warning', message: 'このテンプレートは先に保存されています。一覧から開いて確かめてください。' })
          break
        case 'record-template-limit-reached':
          setSave({ kind: 'error', message: text.limit })
          break
        default:
          if (r.problem.status === 400) {
            setErrors({ byKey: {}, name: r.problem.errors.name, order: r.problem.errors.displayOrder, items: r.problem.errors.items })
            setSave({ kind: 'error', message: inputError })
          } else {
            setSave({ kind: 'error', message: '保存できませんでした。入力は残っています。時間をおいてもう一度試してください。' })
          }
      }
      setFocusTo({ to: 'save' })
    } catch (error) {
      handle(error)
      if (mine !== seq.current) return
      setConflict(null)
      setSave({
        kind: 'error',
        message:
          error instanceof NetworkError
            ? '保存できたかどうか確かめられませんでした。入力は残っています。もう一度［テンプレートを保存する］を押してください。'
            : error instanceof ForbiddenError
              ? 'この操作の権限がありません。必要なら管理者に頼んでください。'
              : '保存できたかどうか確かめられませんでした。入力は残っています。',
      })
      setFocusTo({ to: 'save' })
    }
  }

  const readServer = async () => {
    if (editing?.kind !== 'existing') return
    const mine = seq.current
    if (readingFor.current === mine) return
    readingFor.current = mine
    const r = await fetchTemplate(editing.templateId, scope).catch((error: unknown) => {
      handle(error)
      return null
    })
    if (mine !== seq.current) return
    readingFor.current = null
    if (r !== null && r.ok) {
      setConflict({ server: r.value, done: null })
      setFocusTo({ to: 'server' })
    } else {
      setConflict(null)
      setSave({ kind: 'error', message: '保存されている内容を読み込めませんでした。入力は残っています。' })
      setFocusTo({ to: 'save' })
    }
  }
  const adoptServer = (server: TemplateDetail) => {
    if (editing?.kind !== 'existing') return
    const next = formOf(server, editing.target)
    setForm(next)
    setBase(signature(next))
    setRevision(server.revision)
    setErrors(noErrors)
    setConflict({ server, done: 'adopted' })
    setSave({ kind: 'idle' })
    setFocusTo({ to: 'name' })
  }

  const rows = list.kind === 'ok' ? list.value : []
  const sending = save.kind === 'sending'
  const showForm = editing !== null && detail.kind === 'ok'
  const selectedId = editing?.kind === 'existing' ? editing.templateId : null
  const openedName = rows.find((r) => r.templateId === selectedId)?.name ?? form.name

  /** 開いているものの使う場所。使う場所が1つの職員は、それ。'' は選ぶ前。 */
  const place: TemplateTarget | '' = choosing ? form.target : targets[0]
  const unchosen = form.target === ''
  /** 予診のテンプレートか（入れる欄がなく、案内が違う）。 */
  const forInterview = place === 'preinterview_interview'
  /** 入れる欄の名前。栄養指導の記録では O の欄の名前が違う（#1126）。 */
  const labels = soapLabelsOf(place)
  /** 案内の3行目。自分のテンプレートは、選ぶ前は先頭の場所の文。 */
  const valueGuide = facility && (place === '' || place === 'nutrition_guidance') ? facilityValueGuide : valueGuides[place === '' ? targets[0] : place]
  const conflictOpen = conflict !== null && conflict.done === null

  const guide = (
    <Notice kind="warning">
      <ul className={styles.guide}>
        <li>患者の氏名・患者ID や、実際の記録の文を書かないでください。ほかの患者の記録に入ります。</li>
        <li>診て・聞いて決まること（「足の傷なし」など）は、決まった文でなく、選択肢の項目にしてください。</li>
        <li>{valueGuide}</li>
      </ul>
    </Notice>
  )

  return (
    <ZeroLook>
      <section ref={screenRef} className={styles.screen} aria-labelledby="templates-title">
        <header className={styles.head}>
          <h1 id="templates-title">{text.title}</h1>
          <span className={styles.sub}>{facility ? '書ける職種の全員に見えます' : `自分のテンプレート（ほかの職員には見えません）${physician || choosing ? '' : `　使う場所：${ownPlaceLabels[targets[0]]}`}`}</span>
          <span className={styles.spacer} />
          {canUpdate && (
            <Button disabled={sending} onClick={() => request({ kind: 'new' })}>
              新しいテンプレートを作る
            </Button>
          )}
        </header>
        <div className={styles.panes}>
          <section className={styles.pane} aria-label={`${text.table}の一覧`}>
            <h2 className={styles.paneTitle}>一覧{list.kind === 'ok' ? `　${rows.length}件` : ''}</h2>
            {list.kind === 'loading' && <p role="status">テンプレートの一覧を読み込んでいます…</p>}
            {list.kind === 'failed' && (
              <>
                <Notice kind="error">テンプレートの一覧を読み込めませんでした。</Notice>
                <p>
                  <Button onClick={() => void loadList()}>一覧を読み直す</Button>
                </p>
              </>
            )}
            {list.kind === 'ok' && (
              <Table<Row>
                caption={text.table}
                columns={[
                  { key: 'name', header: '名前', cell: (t) => t.name },
                  ...(choosing ? [{ key: 'target', header: '使う場所', cell: (t: Row) => targetColumnLabels[t.target], noWrap: true }] : []),
                  { key: 'active', header: '状態', cell: (t) => (t.active ? '使う' : <Mark kind="neutral">使わない</Mark>), noWrap: true },
                ]}
                rows={rows}
                rowKey={(t) => t.templateId}
                rowLabel={(t) => t.name}
                selectedKey={selectedId ?? undefined}
                onSelect={(row) => {
                  if (!sending && row.templateId !== selectedId) request({ kind: 'row', row })
                }}
                emptyText={text.empty}
              />
            )}
          </section>
          <section className={styles.pane} aria-label="テンプレートの入力">
            {editing === null && list.kind === 'ok' && rows.length === 0 && guide}
            {editing !== null && detail.kind === 'loading' && <p role="status">テンプレートを読み込んでいます…</p>}
            {editing?.kind === 'existing' && detail.kind === 'failed' && (
              <>
                <Notice kind="error">テンプレートを読み込めませんでした。</Notice>
                <p>
                  <Button onClick={() => void open(editing.templateId, editing.target)}>もう一度読み込む</Button>
                </p>
              </>
            )}
            {showForm && (
              <>
                <h2 className={styles.paneTitle}>
                  {editing.kind === 'new' ? '新しいテンプレート' : `${openedName} を直す`}
                  {choosing && editing.kind === 'existing' && <span className={styles.sub}>　使う場所：{targetLabels[editing.target]}</span>}
                  {!choosing && physician && <span className={styles.sub}>　使う場所：{targetLabels[targets[0]]}</span>}
                </h2>
                {guide}
                <fieldset className={styles.fields} disabled={sending || !canUpdate}>
                  <div className={styles.meta}>
                    {choosing && editing.kind === 'new' && (
                      <div className={styles.place}>
                      <SelectField
                        ref={targetRef}
                        label="使う場所"
                        value={form.target}
                        error={errors.target}
                        disabled={form.items.length > 0}
                        hint={form.items.length > 0 ? '使う場所を変えるときは、項目をすべて外してください。' : undefined}
                        onChange={(e) => {
                          change((f) => ({ ...f, target: e.target.value as TemplateTarget | '' }))
                          clearError('target')
                        }}
                      >
                        <option value="">選んでください</option>
                        {targets.map((t) => (
                          <option key={t} value={t}>
                            {targetColumnLabels[t]}
                          </option>
                        ))}
                      </SelectField>
                      </div>
                    )}
                    <TextField ref={nameRef} label="名前" hint="50文字まで" size={26} value={form.name} error={errors.name} onChange={(e) => { change((f) => ({ ...f, name: e.target.value })); clearError('name') }} />
                    <TextField label="並び順" hint="小さい数が上" numeric inputMode="numeric" value={form.order} error={errors.order} onChange={(e) => { change((f) => ({ ...f, order: e.target.value })); clearError('order') }} />
                    <label className={styles.check}>
                      <input type="checkbox" checked={form.active} onChange={(e) => change((f) => ({ ...f, active: e.target.checked }))} />
                      {place === '' ? '使う' : useLabels[place]}
                    </label>
                  </div>
                  <h3 className={styles.itemsTitle}>項目（{form.items.length}件）</h3>
                  {form.items.map((item, i) => (
                    <div key={item.key} className={styles.row} role="group" aria-label={`項目 ${i + 1}`} data-key={item.key}>
                      <span className={styles.number}>{i + 1}</span>
                      <div>
                        <div className={styles.kind}>{item.kind === 'choice' ? `${kindLabels.choice}（${item.multiple ? 'いくつでも' : '1つ選ぶ'}）` : kindLabels[item.kind]}</div>
                        {!forInterview && (
                          <SelectField label="入れる欄" value={item.section} onChange={(e) => changeItem(item.key, { section: e.target.value as TemplateSection })}>
                            {soapFields.map((f) => (
                              <option key={f} value={f}>
                                {labels[f]}
                              </option>
                            ))}
                          </SelectField>
                        )}
                      </div>
                      <div className={styles.itemFields}>
                        {item.kind !== 'text' && (
                          <TextField label="見出し" value={item.label} error={errors.byKey[item.key]?.label} onChange={(e) => changeItem(item.key, { label: e.target.value })} />
                        )}
                        {item.kind === 'choice' && (
                          <>
                            <TextArea label="選択肢（1行に1つ）" rows={3} value={item.choices} error={errors.byKey[item.key]?.choices} onChange={(e) => changeItem(item.key, { choices: e.target.value })} />
                            <div>
                              <label className={styles.check}>
                                <input type="checkbox" checked={item.multiple} onChange={(e) => changeItem(item.key, { multiple: e.target.checked })} />
                                いくつでも選べる
                              </label>
                              {item.multiple && <p className={styles.sub}>「なし」を選択肢に入れるときは、1つだけ選ぶ形にしてください。</p>}
                            </div>
                          </>
                        )}
                        {item.kind === 'number' && (
                          <>
                            <SelectField label="単位" value={item.unit} error={errors.byKey[item.key]?.unit} onChange={(e) => changeItem(item.key, { unit: e.target.value })}>
                              <option value="">選んでください</option>
                              {Object.entries(templateUnitLabels).map(([code, name]) => (
                                <option key={code} value={code}>
                                  {name}
                                </option>
                              ))}
                            </SelectField>
                            <SelectField label="小数" value={String(item.decimals)} onChange={(e) => changeItem(item.key, { decimals: Number(e.target.value) })}>
                              <option value="0">整数</option>
                              <option value="1">小数1桁</option>
                              <option value="2">小数2桁</option>
                            </SelectField>
                          </>
                        )}
                        {item.kind === 'text' && (
                          <div className={styles.wide}>
                            <TextArea label="文" fill rows={3} hint="記録に入れるときは、文ごとに選びます。" value={item.body} error={errors.byKey[item.key]?.body} onChange={(e) => changeItem(item.key, { body: e.target.value })} />
                          </div>
                        )}
                      </div>
                      {canUpdate && <div className={styles.ops}>
                        <Button variant="quiet" data-move="-1" aria-label={`上へ　項目 ${i + 1}`} disabled={i === 0} onClick={() => move(i, -1)}>
                          上へ
                        </Button>
                        <Button variant="quiet" data-move="1" aria-label={`下へ　項目 ${i + 1}`} disabled={i === form.items.length - 1} onClick={() => move(i, 1)}>
                          下へ
                        </Button>
                        <Button variant="quiet" data-remove="" aria-label={`項目を外す　項目 ${i + 1}`} onClick={() => removeItem(i)}>
                          項目を外す
                        </Button>
                      </div>}
                    </div>
                  ))}
                  {errors.items !== undefined && <Notice kind="error">{errors.items}</Notice>}
                  {unchosen && <p className={styles.sub}>使う場所を選ぶと、項目を足せます。</p>}
                  {canUpdate && <div className={styles.add}>
                    <Button data-add="" disabled={unchosen || form.items.length >= 50} onClick={() => addItem('choice')}>
                      選択肢の項目を足す
                    </Button>
                    <Button disabled={unchosen || form.items.length >= 50} onClick={() => addItem('number')}>
                      数値の項目を足す
                    </Button>
                    <Button disabled={unchosen || form.items.length >= 50} onClick={() => addItem('text')}>
                      決まった文を足す
                    </Button>
                  </div>}
                </fieldset>
                {conflictOpen && conflict.server !== null && <ServerView server={conflict.server} labels={labels} headingRef={serverRef} />}
              </>
            )}
          </section>
        </div>
        {canUpdate && (
          <footer className={styles.bar}>
            {save.kind === 'error' && <Notice kind="error">{save.message}</Notice>}
            {save.kind === 'warning' && <Notice kind="warning">{save.message}</Notice>}
            {conflict !== null && (
              <Notice kind="warning">
                {conflict.done === 'saved' ? 'この入力で保存しました。' : conflict.done === 'adopted' ? '保存されている内容を入れました。直してから保存してください。' : text.revisionConflict}
                <span className={styles.conflictActions}>
                  {/* ［見る］は読んだ後も同じ場所に残す。続けて2回押しても、入力を捨てる操作・上書きする操作に当たらないようにするため。 */}
                  <Button ref={viewRef} disabled={sending || conflict.done !== null} onClick={() => (conflict.server === null ? void readServer() : setFocusTo({ to: 'server' }))}>
                    保存されている内容を見る
                  </Button>
                  {conflict.server !== null && (
                    <>
                      <Button disabled={sending || conflict.done !== null} onClick={() => adoptServer(conflict.server as TemplateDetail)}>
                        保存されている内容で直し始める
                      </Button>
                      <Button disabled={sending || conflict.done !== null} onClick={() => void submit(conflict.server?.revision)}>
                        この入力で保存する
                      </Button>
                    </>
                  )}
                </span>
              </Notice>
            )}
            <div className={styles.barRow}>
              <Button ref={saveRef} variant="primary" busy={sending} busyText="保存しています…" disabled={!showForm || conflictOpen} onClick={() => void submit()}>
                テンプレートを保存する
              </Button>
              <span role="status">{save.kind === 'saved' && !dirty ? `保存しました（${formatTime(save.at)}）` : dirty ? '保存していない変更があります' : ''}</span>
              <span className={styles.spacer} />
              <span className={styles.sub}>{text.footnote}</span>
            </div>
          </footer>
        )}
        {ask !== null && (
          <Dialog title="保存していない入力があります" onCancel={() => setAsk(null)} initialFocus={stayRef}>
            <p>保存していない入力があります。入力を捨てて{ask.kind === 'new' ? '新しいテンプレート' : `「${ask.row.name}」`}を開きますか。</p>
            <DialogActions
              cancel={
                <Button ref={stayRef} onClick={() => setAsk(null)}>
                  この画面に残る
                </Button>
              }
              action={
                <Button
                  onClick={() => {
                    const target = ask
                    setAsk(null)
                    go(target)
                  }}
                >
                  入力を捨てて開く
                </Button>
              }
            />
          </Dialog>
        )}
      </section>
    </ZeroLook>
  )
}

/** 保存されている内容（読むだけ）。入力と見比べるために下に並べる。 */
function ServerView({ server, labels, headingRef }: { server: TemplateDetail; labels: ReturnType<typeof soapLabelsOf>; headingRef: Ref<HTMLHeadingElement> }) {
  return (
    <section className={styles.server} aria-label="保存されている内容">
      <h3 className={styles.itemsTitle} ref={headingRef} tabIndex={-1}>
        保存されている内容
      </h3>
      <p>
        名前：{server.name}　並び順：{server.displayOrder}　{server.active ? '使う' : '使わない'}
      </p>
      <ol>
        {server.items.map((i, n) => (
          <li key={n} className={styles.serverItem}>
            {i.section === 'interview' ? '' : `${labels[i.section]}／`}
            {kindLabels[i.kind]}：
            {i.kind === 'text' ? i.body : i.kind === 'choice' ? `${i.label}（${i.choices.join('、')}）${i.selection === 'multiple' ? 'いくつでも' : ''}` : `${i.label}（${templateUnitLabels[i.unit ?? '']}、小数${i.decimalPlaces}桁）`}
          </li>
        ))}
      </ol>
    </section>
  )
}
