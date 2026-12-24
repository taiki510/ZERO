import pathlib

R = pathlib.Path('web/src')


def sub(path, pairs):
    p = R / path
    s = p.read_text()
    for a, b in pairs:
        assert s.count(a) == 1, (path, s.count(a), a)
        s = s.replace(a, b)
    p.write_text(s)


sub('records/templateApi.ts', [
    ("""/** 使う場所（この画面で扱うもの。栄養指導の記録は、画面ができてから。#1126）。 */
export type TemplateTarget = 'physician_soap' | 'preinterview_interview'""",
     """/** 使う場所。医師の記録・栄養指導の記録（#1126）・予診の聞き取り（#993）。 */
export type TemplateTarget = 'physician_soap' | 'nutrition_guidance' | 'preinterview_interview'"""),
    ("""  physician_soap: ['subjective', 'objective', 'assessment', 'plan'],
""", """  physician_soap: ['subjective', 'objective', 'assessment', 'plan'],
  nutrition_guidance: ['subjective', 'objective', 'assessment', 'plan'],
"""),
])

sub('records/templateText.ts', [
    ("""import { fieldMaxLength, soapFields, type Soap, type SoapField } from './api'
import { templateUnitLabels, type TemplateItem, type TemplateSection } from './templateApi'
""", """import { fieldLabels as nutritionLabels } from '../nutritionRecords/draftEdit'
import { fieldMaxLength, soapFields, soapLabels, type Soap, type SoapField } from './api'
import { templateUnitLabels, type TemplateItem, type TemplateSection, type TemplateTarget } from './templateApi'
"""),
    ("""/** 数値の欄の誤りの文（なければ null。""", """/** 4欄の名前。栄養指導の記録は O の名前が違う（nutrition-records.md 15.5）。 */
export const soapLabelsOf = (target: TemplateTarget | ''): Readonly<Record<SoapField, string>> => (target === 'nutrition_guidance' ? nutritionLabels : soapLabels)

/** 数値の欄の誤りの文（なければ null。"""),
])

sub('records/TemplateDialog.tsx', [
    ("""// 予診の聞き取り（#993）も同じ窓を使い、言葉と入れる欄だけを変える（14.9）。
""", """// 予診の聞き取り（#993）と栄養指導の記録（#1126）も同じ窓を使い、言葉と入れる欄だけを変える（14.9）。
"""),
    ("import { fieldMaxLength, soapLabels, type Soap, type SoapField } from './api'", "import { fieldMaxLength, type Soap, type SoapField } from './api'"),
    ("numberError, planInsert, sectionLetters, type Answer", "numberError, planInsert, sectionLetters, soapLabelsOf, type Answer"),
    ("""type PhysicianProps = Common & {
  target?: 'physician_soap'
""", """/** 4欄の記録の下書き（医師の記録、栄養指導の記録）。 */
type SoapProps = Common & {
  target?: 'physician_soap' | 'nutrition_guidance'
"""),
    ("type Props = PhysicianProps | PreinterviewProps", "type Props = SoapProps | PreinterviewProps"),
    ("""const words = {
  physician_soap: {
    title: 'テンプレートを記録に入れる',
    kept: '記録の入力は残っています。',
    preview: '記録に入る文',
    action: '記録に入れる',
    answers: '答える（答えた項目だけが記録に入ります）',
    notYet: '記録には入っていません。',
  },
""", """const recordWords = {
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
"""),
    ("""  const sections = targetSections[target]
""", """  const sections = targetSections[target]
  const labels = soapLabelsOf(target)
"""),
    ("{field === 'interview' ? '聞き取り' : soapLabels[field]}", "{field === 'interview' ? '聞き取り' : labels[field]}"),
])

sub('records/TemplateManageScreen.tsx', [
    ("看護師は予診の聞き取り（#993）。患者に結び付かない", "看護師は予診の聞き取り（#993）、管理栄養士は栄養指導の記録（#1126）。患者に結び付かない"),
    ("import { soapFields, soapLabels } from './api'", "import { soapFields } from './api'"),
    ("""import styles from './TemplateManageScreen.module.css'
""", """import { soapLabelsOf } from './templateText'
import styles from './TemplateManageScreen.module.css'
"""),
    ("{ physician_soap: '医師の記録', preinterview", "{ physician_soap: '医師の記録', nutrition_guidance: '栄養指導', preinterview"),
    ("{ physician_soap: '医師の記録（SOAP）', preinterview", "{ physician_soap: '医師の記録（SOAP）', nutrition_guidance: '栄養指導の記録', preinterview"),
    ("""
const kindLabels: Record""", """/** 「使う」のチェックの言葉（使う場所を選ぶ前は「使う」）。 */
const activeLabels: Record<TemplateTarget | '', string> = { '': '使う', physician_soap: '診察画面で使う', nutrition_guidance: '栄養指導で使う', preinterview_interview: '予診で使う' }
/** 案内の3行目：測った値・検査の値をテンプレートに写させない（HZ-177）。 */
const valueGuides: Record<TemplateTarget, string> = {
  physician_soap: '予診の測定値と検査の値は、診察画面の［O欄に引用］で入れてください。',
  nutrition_guidance: '体重や検査の値は、テンプレートに入れないでください。値は、記録を書く画面の左に日付つきで出ます。',
  preinterview_interview: '血圧・体重などの測定値は、テンプレートに入れず、予診の測定値の欄に入れてください。',
}

const kindLabels: Record"""),
    ("""  preinterview: boolean
  onDirtyChange""", """  preinterview: boolean
  /** 栄養指導の記録のテンプレートを作れる（record.nutrition.write）。 */
  nutrition?: boolean
  onDirtyChange"""),
    ("({ physician, preinterview, onDirtyChange }: Props)", "({ physician, preinterview, nutrition = false, onDirtyChange }: Props)"),
    ("（並びは医師の記録、予診の順）", "（並びは医師の記録、栄養指導、予診の順）"),
    ("""    () => [...(physician ? (['physician_soap'] as const) : []), ...(preinterview ? (['preinterview_interview'] as const) : [])],
    [physician, preinterview],
""", """    () => [
      ...(physician ? (['physician_soap'] as const) : []),
      ...(nutrition ? (['nutrition_guidance'] as const) : []),
      ...(preinterview ? (['preinterview_interview'] as const) : []),
    ],
    [physician, nutrition, preinterview],
"""),
    ("""  const forInterview = form.target === 'preinterview_interview' || !physician
  const unchosen = form.target === ''
""", """  const forInterview = form.target === 'preinterview_interview'
  const unchosen = form.target === ''
  /** 言葉を決める使う場所（選ぶ前・1件もないときは、先頭の場所）。 */
  const shownTarget: TemplateTarget = form.target === '' ? targets[0] : form.target
  const labels = soapLabelsOf(shownTarget)
"""),
    ("""        <li>
          {forInterview
            ? '血圧・体重などの測定値は、テンプレートに入れず、予診の測定値の欄に入れてください。'
            : '予診の測定値と検査の値は、診察画面の［O欄に引用］で入れてください。'}
        </li>
""", """        <li>{valueGuides[shownTarget]}</li>
"""),
    ("{physician ? '' : '　使う場所：予診の聞き取り'}", "{physician || choosing ? '' : `　使う場所：${targetLabels[targets[0]]}`}"),
    ("{unchosen ? '使う' : forInterview ? '予診で使う' : '診察画面で使う'}", "{activeLabels[form.target]}"),
    ("                                {soapLabels[f]}\n", "                                {labels[f]}\n"),
    ("<ServerView server={save.server} headingRef={serverRef} />", "<ServerView server={save.server} labels={labels} headingRef={serverRef} />"),
    ("function ServerView({ server, headingRef }: { server: TemplateDetail; headingRef", "function ServerView({ server, labels, headingRef }: { server: TemplateDetail; labels: ReturnType<typeof soapLabelsOf>; headingRef"),
    ("`${soapLabels[i.section]}／`", "`${labels[i.section]}／`"),
])

sub('shell/Workspace.tsx', [
    ("""{/* 自分のテンプレート（画面 TP。record-templates.md 14.6）：医師にだけ。「業務」の組の最後 */}
                {navItem('recordTemplates', '記録のテンプレート', can(PERM.recordWrite) ? PERM.recordWrite : PERM.preinterviewInterview)}""",
     """{/* 自分のテンプレート（画面 TP。record-templates.md 14.6）：呼び出す画面のある職種（医師・看護師・管理栄養士）に。「業務」の組の最後 */}
                {navItem('recordTemplates', '記録のテンプレート', templatePermission)}"""),
    ("""              (can(PERM.recordWrite) || can(PERM.preinterviewInterview) ? (
                // 使う場所は職員の権限で決まる（医師は2つ、看護師は予診だけ。#993）。
                <TemplateManageScreen physician={can(PERM.recordWrite)} preinterview={can(PERM.preinterviewInterview)} onDirtyChange""",
     """              (can(templatePermission) ? (
                // 使う場所は職員の権限で決まる（医師は2つ、看護師は予診だけ。#993。管理栄養士は栄養指導の記録だけ。#1126）。
                <TemplateManageScreen physician={can(PERM.recordWrite)} preinterview={can(PERM.preinterviewInterview)} nutrition={can(PERM.nutrition)} onDirtyChange"""),
    ("""  const can = useCallback((p: string) => session.permissions.includes(p), [session.permissions])
""", """  const can = useCallback((p: string) => session.permissions.includes(p), [session.permissions])
  /** 画面 TP を出す権限：使う場所（医師の記録・予診の聞き取り・栄養指導の記録）のどれかを書けること。 */
  const templatePermission = [PERM.recordWrite, PERM.preinterviewInterview].find(can) ?? PERM.nutrition
"""),
])

sub('ui/TextField.tsx', [
    ("""type TextAreaProps = FrameProps & Omit<""", """type TextAreaProps = FrameProps & {
  /** ラベルの後ろの補足（テンプレートで足した行数「＋1行」など）。 */
  labelNote?: string
} & Omit<"""),
    ("export function TextArea({ label, hint,", "export function TextArea({ label, labelNote, hint,"),
    ("""  const props = { label, hint, error, unit, labelHidden, fill }
""", """  const props = { label, labelNote, hint, error, unit, labelHidden, fill }
"""),
    ("props: FrameProps; /**", "props: FrameProps & { labelNote?: string }; /**"),
    ("""        {props.label}
""", """        {props.label}
        {props.labelNote !== undefined && <span className={styles.note}>{props.labelNote}</span>}
"""),
])
sub('ui/TextField.module.css', [
    (""".control {
  display: inline-flex;""", """.note {
  margin-left: var(--zero-space-1);
  color: var(--zero-color-text-muted);
  font-size: var(--zero-font-size-sub);
  font-weight: var(--zero-font-weight-regular);
}

.control {
  display: inline-flex;"""),
])

sub('nutritionRecords/DraftPane.tsx', [
    ("import type { ReactNode } from 'react'\n", ""),
    ("""import { formLabels, parseTime, requestText } from './text'
""", """import { formLabels, parseTime, requestText } from './text'
import { useDraftTemplate } from './useDraftTemplate'
"""),
    ("import { Button, formatDate", "import type { PatientDetail } from '../patients/api'\nimport { fieldMaxLength } from '../records/api'\nimport { Button, formatDate"),
    ("""  /** 見出しの行の右の操作（［テンプレート］など）。 */
  actions?: ReactNode
""", """  patient: PatientDetail
  /** 確かめの窓を開いている間・受付が取消のとき：テンプレートを入れない。 */
  paused: boolean
  /** ［下書きを保存する］を押した回数。変わったら［入れる前に戻す］を消す（15.5）。 */
  saves: number
"""),
    ("export function DraftPane({ editor, editing: e, now, actions, onDrop }: Props) {", """/** 書きかけが替わったら作り直す（key に記録・版・回）。テンプレートの答えと［入れる前に戻す］を、別の書きかけに持ち越さない（HZ-175）。 */
export function DraftPane({ editor, editing: e, now, patient, paused, saves, onDrop }: Props) {"""),
    ("""  return (
    <div className={styles.write}>
""", """  const template = useDraftTemplate({ editor, editing: e, now, patient, off: paused || locked || e.conflict !== null, saves })
  return (
    <div className={styles.write} ref={template.rootRef}>
"""),
    ("        {actions}\n", """        <span className={styles.templateActs}>
          {template.canUndo && (
            <Button variant="quiet" disabled={template.off} onClick={template.undo}>
              入れる前に戻す
            </Button>
          )}
          <Button variant="quiet" data-template="" disabled={template.off} onClick={template.open}>
            テンプレート
          </Button>
        </span>
"""),
    ("""      <div className={styles.notices}>
""", """      <div className={styles.notices}>
        <p role="status" className="visually-hidden">
          {template.status}
        </p>
"""),
    ("<Conflict editor={editor} editing={e} now={now} />", "<Conflict editor={editor} editing={e} now={now} onSettle={template.clear} />"),
    ("""<TextArea key={k} label={fieldLabels[k]} value={v[k]} readOnly={locked} fill data-focus={k === 'subjective' ? 'S' : undefined} onChange={(x) => editor.change({ [k]: x.target.value })} />
        ))}
      </div>
""", """<TextArea
            key={k}
            label={fieldLabels[k]}
            labelNote={template.lines[k] === undefined ? undefined : `＋${template.lines[k]}行`}
            value={v[k]}
            readOnly={locked}
            maxLength={fieldMaxLength}
            fill
            data-field={k}
            data-focus={k === 'subjective' ? 'S' : undefined}
            onChange={(x) => {
              template.clear()
              editor.change({ [k]: x.target.value })
            }}
          />
        ))}
      </div>
      {template.dialog}
"""),
    ("function Conflict({ editor, editing: e, now }: { editor: DraftEditor; editing: Editing; now: string }) {", "function Conflict({ editor, editing: e, now, onSettle }: { editor: DraftEditor; editing: Editing; now: string; onSettle: () => void }) {"),
    ("""            <Button onClick={() => editor.takeLatest()}>""", """            <Button
              onClick={() => {
                onSettle()
                editor.takeLatest()
              }}
            >
              """),
    ("""            <Button onClick={() => void editor.keepMine()}>""", """            <Button
              onClick={() => {
                onSettle()
                void editor.keepMine()
              }}
            >
              """),
])

sub('nutritionRecords/nutrition.module.css', [
    (""".notices {
  display: grid;""", """/* ［入れる前に戻す］と［テンプレート］は1組で動かす。［入れる前に戻す］は左に出入りし、［テンプレート］の位置を変えない（15.2） */
.templateActs {
  display: flex;
  flex: none;
  gap: var(--zero-space-2);
}

.notices {
  display: grid;"""),
])

sub('nutritionRecords/NutritionRecordScreen.tsx', [
    ("""  const [showsVoided, setShowsVoided] = useState(false)
""", """  const [showsVoided, setShowsVoided] = useState(false)
  /** ［下書きを保存する］を押した回数（［入れる前に戻す］を消す合図。15.5）。 */
  const [saves, setSaves] = useState(0)
"""),
    ("""  const manualSave = async () => {
    setMessage(null)
""", """  const manualSave = async () => {
    setMessage(null)
    setSaves((n) => n + 1)
"""),
    ("""      <DraftPane
        editor={editor}
        editing={here}
        now={now}
""", """      <DraftPane
        key={`${here.recordId}:${here.versionNumber}:${here.attemptNumber}`}
        editor={editor}
        editing={here}
        now={now}
        patient={patient}
        paused={win !== null || busy || !writable}
        saves={saves}
"""),
])

(R / 'nutritionRecords/useDraftTemplate.tsx').write_text('''// 栄養指導の下書きにテンプレートを入れる（docs/specs/nutrition-records.md 15.5、record-templates.md 14節）。
// - 入れるのは4欄の今の文の後ろだけ。保存・確定は送らない（入れた文は、手で打った文と同じに自動の保存で送られる）。時刻・時間・形には触れない。
// - 答えは窓の中にだけ、［入れる前に戻す］の控えはこの部品の中にだけ持つ。書きかけが替わると部品ごと作り直す（DraftPane の key）。
// - 書けない間（off）は、窓からも［入れる前に戻す］からも4欄を変えない（HZ-104）。
import { useRef, useState, type ReactNode, type Ref } from 'react'
import { createPortal } from 'react-dom'
import type { PatientDetail } from '../patients/api'
import { TemplateDialog } from '../records/TemplateDialog'
import { StateLabel } from '../ui'
import type { Four } from './api'
import { letterNames, letters, type Editing, type Letter } from './draftEdit'
import { encounterText } from './text'
import type { DraftEditor } from './useDraftEditor'

type Lines = Partial<Record<Letter, number>>

type Args = {
  editor: DraftEditor
  editing: Editing
  now: string
  patient: PatientDetail
  /** 4欄を書けない間（保存の衝突、もう保存できない下書き、確かめの窓を開いている間など）。 */
  off: boolean
  /** ［下書きを保存する］を押した回数。 */
  saves: number
}

export type DraftTemplate = {
  readonly rootRef: Ref<HTMLDivElement>
  readonly off: boolean
  readonly canUndo: boolean
  /** 足した行数（［入れる前に戻す］を出している間だけ）。 */
  readonly lines: Lines
  /** 読み上げの文。 */
  readonly status: string
  readonly open: () => void
  readonly undo: () => void
  /** ［入れる前に戻す］を消す（4欄を手で直した・保存の衝突を解いた）。書き足した文まで戻さないため。 */
  readonly clear: () => void
  readonly dialog: ReactNode
}

const fourOf = (v: Four): Four => ({ subjective: v.subjective, objective: v.objective, assessment: v.assessment, plan: v.plan })

export function useDraftTemplate({ editor, editing: e, now, patient, off, saves }: Args): DraftTemplate {
  const rootRef = useRef<HTMLDivElement>(null)
  const [opened, setOpened] = useState(false)
  const [kept, setKept] = useState<{ readonly before: Four; readonly lines: Lines; readonly saves: number } | null>(null)
  const [status, setStatus] = useState('')
  // 自動の保存では消さない（3秒で消えると戻せない）。［下書きを保存する］を押したら消す。
  const undoable = kept !== null && kept.saves === saves ? kept : null

  const insert = (next: Four, lines: Lines) => {
    setOpened(false)
    if (off) return
    const added = letters.filter((k) => lines[k] !== undefined)
    setKept({ before: fourOf(e.values), lines, saves })
    editor.change(fourOf(next))
    setStatus(`テンプレートの文を ${added.map((k) => letterNames[k]).join('・')} に足しました。まだ確定していません。`)
    // 足した文の最後の行が見えるまで各欄を送り、足した最初の欄の文の終わりにフォーカスを置く（record-templates.md 14.5）。
    window.setTimeout(() => {
      for (const k of [...added].reverse()) {
        const el = rootRef.current?.querySelector<HTMLTextAreaElement>(`textarea[data-field="${k}"]`)
        if (el === null || el === undefined) continue
        el.scrollTop = el.scrollHeight
        if (k !== added[0]) continue
        el.focus()
        el.setSelectionRange(el.value.length, el.value.length)
      }
    }, 0)
  }

  const undo = () => {
    if (off || undoable === null) return
    editor.change(undoable.before)
    setKept(null)
    setStatus('入れる前に戻しました。')
    // 押したボタンが消えるので、隣の［テンプレート］へ移す（15.12）。
    window.setTimeout(() => rootRef.current?.querySelector<HTMLElement>('button[data-template]')?.focus(), 0)
  }

  // 窓は画面の外（body）に置く：スクロールする面の中に置くと、その面で切れる（RecordWindows と同じ）
  const dialog = !opened
    ? null
    : createPortal(
        <TemplateDialog
          target="nutrition_guidance"
          patient={patient}
          destination={
            <>
              <span>
                入れる先：{encounterText(e.encounter, now)}の栄養指導の記録
                {e.versionNumber > 1 && `（訂正の下書き 第${e.versionNumber}版）`}
              </span>
              <StateLabel kind="draft" />
            </>
          }
          current={fourOf(e.values)}
          readOnly={off}
          replaced={false}
          onCancel={() => setOpened(false)}
          onInsert={insert}
        />,
        document.body,
      )

  return {
    rootRef,
    off,
    canUndo: undoable !== null,
    lines: undoable?.lines ?? {},
    status,
    open: () => setOpened(true),
    undo,
    clear: () => setKept(null),
    dialog,
  }
}
''')
