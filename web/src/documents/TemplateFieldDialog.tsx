// 様式の欄を足す・直す窓（docs/specs/documents.md 20.12・29節）。
// 守ること：検査の項目は、検査会社を選んでから名前・〔符号〕・単位で選ぶ。選んだ項目は、会社を替えても検査会社とともに見えて外せる（見えないまま残さない。HZ-586）／
// 項目を選ぶまで単位を出さず、単位の違う項目を一緒に選ばせない。
import { useRef, useState, type FormEvent } from 'react'
import { Button, Dialog, DialogActions, DialogBody, Notice, SelectField, TextArea, TextField } from '../ui'
import { useUnsavedInput } from '../shell/unsaved'
import type { Choice, ItemCatalog, TemplateField } from './settingsApi'
import {
  addableKinds, alwaysRequired, cannotPick, canRequire, commonUnits, copyableRoles, fieldFrom, fieldKindLabel, inputErrors, inputOf, labText, maxChoices, maxLabItems, nameMax, namesText, newInput, rolesOf, sameLab, togglePick, unitMax, unitText, withKind, withOrigin,
  type FieldInput,
} from './templateDraft'
import { isChoiceKind, isValueKind } from './text'
import styles from './documentSettings.module.css'

export function TemplateFieldDialog({ templateKind, fields, field, known, catalog, catalogFailed, reading, onReadCatalog, onCancel, onCommit }: {
  templateKind: string
  fields: readonly TemplateField[]
  /** 直す欄。足すときは null。 */
  field: TemplateField | null
  /** この欄に付いていたことのある選択肢（同じ言葉なら、前の符号を使う）。 */
  known: readonly Choice[]
  /** 検査の項目と予診の項目。読めていなければ null。 */
  catalog: ItemCatalog | null
  catalogFailed: boolean
  reading: boolean
  onReadCatalog: () => void
  onCancel: () => void
  onCommit: (field: TemplateField) => void
}) {
  const [first] = useState<FieldInput>(() => (field === null ? newInput : inputOf(field)))
  const [input, setInput] = useState(first)
  const [checked, setChecked] = useState(false)
  const [find, setFind] = useState('')
  const kindRef = useRef<HTMLSelectElement>(null)
  const labelRef = useRef<HTMLInputElement>(null)
  const formRef = useRef<HTMLFormElement>(null)
  useUnsavedInput(input !== first)

  const errors = checked ? inputErrors(input) : {}
  const change = (over: Partial<FieldInput>) => setInput((v) => ({ ...v, ...over }))
  const submit = (e: FormEvent) => {
    e.preventDefault()
    if (Object.keys(inputErrors(input)).length === 0) return onCommit(fieldFrom(input, field, known))
    setChecked(true)
    // 誤りのある最初の欄へ（誤りの文は、次の描画で付く）
    window.setTimeout(() => (formRef.current?.querySelector<HTMLElement>('[aria-invalid="true"]') ?? formRef.current?.querySelector<HTMLElement>('[data-pick]'))?.focus(), 0)
  }

  const roles = rolesOf(input.kind)
  const kinds = addableKinds(templateKind, fields)
  const verb = field === null ? '足す' : '直す'
  return (
    <Dialog title={field === null ? '欄を足す' : `欄を直す：${field.label}`} onCancel={onCancel} initialFocus={field === null ? kindRef : labelRef}>
      <DialogBody label="欄の内容">
        <form ref={formRef} id="template-field-form" noValidate className={styles.fieldForm} onSubmit={submit}>
          {field === null ? (
            <SelectField ref={kindRef} label="種類" hint="足した後は変えられません。" value={input.kind} error={errors.kind} onChange={(e) => setInput((v) => withKind(v, e.target.value))}>
              <option value="">選んでください</option>
              {kinds.map((k) => (
                <option key={k.kind} value={k.kind}>
                  {k.label}
                </option>
              ))}
            </SelectField>
          ) : (
            <p>{`種類：${fieldKindLabel(field.kind)}（変えられません。別の種類にするときは、この欄を外して足し直してください）`}</p>
          )}
          {input.kind !== '' && (
            <>
              <TextField ref={labelRef} label="欄の名前" hint={`紙に出る名前。${nameMax}文字まで。`} fill className={styles.wide} autoComplete="off" value={input.label} error={errors.label} onChange={(e) => change({ label: e.target.value })} />
              {alwaysRequired(input.kind) && <p>この欄は、入れないと文書を確定できません。</p>}
              {canRequire(input.kind) && (
                <label className={styles.check}>
                  <input type="checkbox" checked={input.required} onChange={(e) => change({ required: e.target.checked })} /> 必須（入れないと、文書を確定できない）
                </label>
              )}
              {roles.length > 0 && (
                <SelectField label="役割" value={input.role} error={errors.role} onChange={(e) => change({ role: e.target.value })}>
                  <option value="">選んでください</option>
                  {roles.map((r) => (
                    <option key={r.role} value={r.role}>
                      {templateKind === 'care_plan' && copyableRoles.includes(r.role) ? `${r.label}（前回の計画から写せる）` : r.label}
                    </option>
                  ))}
                </SelectField>
              )}
              {isChoiceKind(input.kind) && (
                <TextArea
                  label="選択肢" hint={`1行に1つ。${maxChoices}まで。言葉を変えた選択肢は、新しい選択肢になります（前の計画からは写りません）。`} fill rows={6} value={input.choices} error={errors.choices}
                  onChange={(e) => change({ choices: e.target.value })}
                />
              )}
              {isValueKind(input.kind) && (
                <SelectField label="何を載せるか" value={input.origin} error={errors.origin} onChange={(e) => setInput((v) => withOrigin(v, e.target.value))}>
                  <option value="">選んでください</option>
                  {input.kind === 'value' ? (
                    <>
                      <option value="preinterview">予診の項目</option>
                      <option value="lab">検査結果</option>
                    </>
                  ) : (
                    <option value="preinterview">予診の血圧</option>
                  )}
                  <option value="manual">医師が手で入れる</option>
                </SelectField>
              )}
              {input.kind === 'value' && input.origin === 'preinterview' && <MeasurementItem input={input} original={field} catalog={catalog} error={errors.measurementItemId} onChange={change} />}
              {input.origin === 'lab' && <LabItems input={input} catalog={catalog} errors={errors} find={find} onFind={setFind} onChange={setInput} />}
              {(input.origin === 'lab' || (input.kind === 'value' && input.origin === 'preinterview')) && catalog === null && (
                <Notice kind={catalogFailed ? 'error' : 'info'}>
                  <span className={styles.line}>
                    <span>{catalogFailed ? '検査の項目と予診の項目を読み込めませんでした（ないとは限りません）。' : '項目を読み込んでいます…'}</span>
                    {catalogFailed && (
                      <Button busy={reading} busyText="読み込んでいます…" onClick={onReadCatalog}>
                        読み直す
                      </Button>
                    )}
                  </span>
                </Notice>
              )}
              {isValueKind(input.kind) && input.origin === 'manual' && (
                <TextField
                  label="単位" hint={`${unitMax}文字まで。紙にこのまま出ます。単位がなければ空にします。`} autoComplete="off" value={input.unit === 'mm[Hg]' ? 'mmHg' : (input.unit ?? '')} error={errors.unit} onChange={(e) => change({ unit: e.target.value })}
                />
              )}
            </>
          )}
        </form>
      </DialogBody>
      <DialogActions
        cancel={<Button onClick={onCancel}>やめる</Button>}
        action={
          <Button type="submit" form="template-field-form" variant="primary" disabled={input.kind === ''} disabledReason="種類を選ぶと押せます。">
            {field === null ? `欄を${verb}` : `この内容で${verb}`}
          </Button>
        }
      />
    </Dialog>
  )
}

/** 予診の項目を選ぶ。使わない項目は新しく選ばせず、今指しているときだけ、そうと分かる形で出す（HZ-190）。 */
function MeasurementItem({ input, original, catalog, error, onChange }: { input: FieldInput; original: TemplateField | null; catalog: ItemCatalog | null; error: string | undefined; onChange: (over: Partial<FieldInput>) => void }) {
  if (catalog === null) return null
  const items = catalog.measurementItems.filter((m) => m.active || m.measurementItemId === original?.measurementItemId)
  const missing = input.measurementItemId !== '' && !items.some((m) => m.measurementItemId === input.measurementItemId)
  return (
    <>
      <SelectField
        label="予診の項目" value={input.measurementItemId} error={error}
        onChange={(e) => onChange({ measurementItemId: e.target.value, unit: items.find((m) => m.measurementItemId === e.target.value)?.unitText ?? null })}
      >
        <option value="">選んでください</option>
        {missing && <option value={input.measurementItemId}>一覧にない項目</option>}
        {items.map((m) => (
          <option key={m.measurementItemId} value={m.measurementItemId}>
            {`${m.name}（${unitText(m.unitText)}）${m.active ? '' : '（使わない項目）'}`}
          </option>
        ))}
      </SelectField>
      {input.unit !== null && <p>{`この欄の単位：${unitText(input.unit)}`}</p>}
    </>
  )
}

/** 検査の項目を選ぶ。選んだ項目（どの検査会社のものか）を、項目の一覧より先に、いつも出す。 */
function LabItems({ input, catalog, errors, find, onFind, onChange }: { input: FieldInput; catalog: ItemCatalog | null; errors: { readonly labItems?: string; readonly unit?: string }; find: string; onFind: (text: string) => void; onChange: (input: FieldInput) => void }) {
  const source = catalog?.sources.find((s) => s.sourceId === input.sourceId)
  const units = commonUnits(input.labItems, catalog) ?? []
  const choosing = input.labItems.length > 0 && (units.length > 1 || (units.length === 1 && input.unit !== units[0]))
  /** 項目を選ぶには、先に検査会社を選ぶ。誤りの形とフォーカスも、その欄に付ける。 */
  const noCompany = errors.labItems !== undefined && input.labItems.length === 0 && catalog !== null && source === undefined
  const word = find.normalize('NFKC').trim().toLowerCase()
  const items = (source?.items ?? []).filter((i) => word === '' || [i.itemCode, ...i.names].some((t) => t.normalize('NFKC').toLowerCase().includes(word)))
  return (
    <>
      <Notice kind="warning">欄の名前と検査の項目が合っているか確かめてください。単位が同じ別の検査は、選び間違えても止まりません。</Notice>
      {input.labItems.length > 0 && (
        <div className={styles.gap}>
          <strong>選んだ検査の項目</strong>
          <ul className={styles.picked}>
            {input.labItems.map((l) => (
              <li key={`${l.sourceId}/${l.itemCode}`}>
                <span className={styles.block}>{labText(l, catalog)}</span>
                <Button variant="quiet" aria-label={`${labText(l, catalog)}を外す`} onClick={() => onChange(togglePick(input, l, catalog))}>
                  外す
                </Button>
              </li>
            ))}
          </ul>
        </div>
      )}
      {choosing ? (
        <SelectField label="単位" hint="この単位で届いた値だけを差し込めます。" value={input.unit !== null && units.includes(input.unit) ? input.unit : ''} error={errors.unit} onChange={(e) => onChange({ ...input, unit: e.target.value === '' ? null : e.target.value })}>
          <option value="">選んでください</option>
          {units.map((u) => (
            <option key={u} value={u}>
              {unitText(u)}
            </option>
          ))}
        </SelectField>
      ) : (
        input.labItems.length > 0 && input.unit !== null && <p>{`この欄の単位：${unitText(input.unit)}`}</p>
      )}
      {catalog !== null && catalog.sources.length === 0 && <p>検査会社がまだありません。左の「検査会社」で足し、検査結果を取り込むと、ここで選べます。</p>}
      {catalog !== null && (
        <SelectField label="検査会社" value={input.sourceId} error={noCompany ? `検査会社を選んでから、${errors.labItems}` : null} onChange={(e) => onChange({ ...input, sourceId: e.target.value })}>
          <option value="">選んでください</option>
          {catalog.sources.filter((s) => s.active || input.labItems.some((l) => l.sourceId === s.sourceId) || s.sourceId === input.sourceId).map((s) => (
            <option key={s.sourceId} value={s.sourceId}>
              {s.active ? s.sourceName : `${s.sourceName}（使わない検査会社）`}
            </option>
          ))}
        </SelectField>
      )}
      {errors.labItems !== undefined && !noCompany && (
        <p role="alert" className={styles.error}>
          {errors.labItems}
        </p>
      )}
      {catalog !== null && source !== undefined && (
        <div className={styles.gap}>
          <strong>{`${source.sourceName}から届いたことのある項目（${maxLabItems}まで選べます）`}</strong>
          {source.items.length === 0 ? (
            <p>この検査会社から届いた項目がまだありません。検査結果を取り込むと、ここに出ます。</p>
          ) : (
            <TextField label="項目を名前か符号で絞る" autoComplete="off" value={find} onChange={(e) => onFind(e.target.value)} onKeyDown={(e) => e.key === 'Enter' && e.preventDefault()} />
          )}
          {source.items.length > 0 && items.length === 0 && <p>絞り込みに合う項目がありません。</p>}
          <ul className={styles.items}>
            {items.map((i) => {
              const ref = { sourceId: source.sourceId, itemCode: i.itemCode }
              const picked = input.labItems.some((l) => sameLab(l, ref))
              const reason = picked ? null : cannotPick(i, input, catalog)
              return (
                <li key={i.itemCode}>
                  <label className={styles.check}>
                    <input type="checkbox" data-pick checked={picked} disabled={reason !== null} onChange={() => onChange(togglePick(input, ref, catalog))} />
                    <span className={styles.block}>
                      {`${namesText(i)}　〔${i.itemCode}〕　${i.units.map(unitText).join('・')}`}
                      {reason !== null && <span className={styles.sub}>{`　${reason}`}</span>}
                    </span>
                  </label>
                </li>
              )
            })}
          </ul>
        </div>
      )}
    </>
  )
}
