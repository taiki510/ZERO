// #550 の E2c（管理者の設定：文書の様式・渡し方・見直しの月数。リスクA。REQ-330・331 の11・332・333）の受入テストの共通の部品。実装より先に、実装者とは別に qa が書いた。
// 設計は docs/specs/documents.md 5.2・6.1・7.2・7.3・20.12・20.17（DOC-V22）、見本は design/mocks/do-template.html。画面の部品の名前は設計にないので、業務の枠（Workspace）を描き、左の列から入る。
// 偽のサーバーは、実装済みのサーバーの判定の順・符号・項目名を写した：TemplateEndpoints.cs（一覧・作成・版の追加・変更・検査の項目の一覧）、DocumentRules.cs の TemplateRules、HandoverMethodEndpoints.cs、
// PermissionSettingEndpoints.cs の PutModuleSettingAsync と DocumentsSettings.cs。架空の様式・検査会社・項目だけを使う。
//
// 設計メモと見本が決めていないので仮に決めた点（合わせ込みは、このファイルだけで済む）：
// T1 左の列の行き先と画面の見出しは「文書の設定」。中は region「文書の様式」「渡し方」「療養計画書の見直しの目安」の3つ。
// T2 様式を直す画面の見出しは、見本の「文書の様式を直す：（名前）」。作る画面は「新しい様式を作る」。どちらも［設定に戻る］で一覧へ戻る。
// T3 欄の窓は dialog「欄を足す」「欄を直す」。選ぶ欄は combobox でもラジオでもよい（choose）。実行のボタンは「足す」「直す」を含めばよい。
// T4 欄の種類の言葉（kindLabels）と役割の言葉（roleLabels）。20.12 と見本にある言葉は、そのまま。
// T5 一覧の「今の版と日付」の日付は、応答の versionCreatedAt（今の版を作った時刻。実装の PR #1420 で足した）。API の試験は Issue550TemplateSettingsApiTests の DOC22。
// T6 見直しの月数の保存は、理由が要る（今の API）。確かめの窓はあってもなくてもよい（saveMonths）。
// ファイルの名前が *.test.tsx なのは questionnaires/testkit.test.tsx と同じ理由（CI の判定）。末尾に偽のサーバー自身の試験を置く。
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { asAdmin, settle, squeeze } from '../questionnaires/itemsKit.test'
import { nav, problem, reply, serve, type Call, type Json, type Server } from '../questionnaires/testkit.test'
import { Workspace } from '../shell/Workspace'

export const heading = '文書の設定'
export const templatesPath = '/api/document-templates'
export const methodsPath = '/api/document-handover-methods'
export const reviewKey = 'documents.care_plan.review_highlight_after_months'
export const listGet = /^\/api\/document-templates$/
export const createPost = /^\/api\/document-templates$/
export const versionPost = /^\/api\/document-templates\/[^/]+\/versions$/
export const templatePatch = /^\/api\/document-templates\/[^/]+$/
export const labItemsGet = /^\/api\/document-templates\/lab-items$/
export const methodsGet = /^\/api\/document-handover-methods$/
export const methodPost = methodsGet
export const methodPatch = /^\/api\/document-handover-methods\/[^/]+$/
export const settingsGet = /^\/api\/settings$/
export const reviewPut = /^\/api\/settings\/documents\.care_plan\.review_highlight_after_months$/

// ---- 台帳の形 ----

export type LabItem = { sourceId: string; itemCode: string }
export type FieldRow = {
  fieldKey: string; kind: string; label: string; role: string | null; required: boolean; unitText: string | null; valueOrigin: string | null; measurementItemId: string | null
  choices: { choiceKey: string; label: string }[]; labItems: LabItem[]
}
export type TemplateRow = {
  readonly templateId: string; readonly kind: string; name: string; active: boolean; displayOrder: number; revision: number
  versionId: string; versionNumber: number; versionCreatedAt: string; title: string; fields: FieldRow[]
}
export type MethodRow = { readonly methodId: string; readonly code: string; label: string; active: boolean; displayOrder: number }
export type Review = { value: number | null; source: 'default' | 'stored' | 'failSafe'; revision: number }

export const field = (fieldKey: string, kind: string, label: string, over: Partial<FieldRow> = {}): FieldRow => ({
  fieldKey, kind, label, role: kind === 'text' || kind.endsWith('_choice') ? 'general' : null, required: false, unitText: null, valueOrigin: null, measurementItemId: null, choices: [], labItems: [], ...over,
})
export const identity = () => field('patient', 'patient_identity', '患者の氏名・生年月日')
/** 検査会社2つ（同じ符号 HBA1C が、違うものを指す）と、使わない会社1つ。HbA1c は単位が2通り、LDL は名前が2通り届いている。 */
export const labCatalog = () => ({
  sources: [
    {
      sourceId: 'src-a', sourceName: '架空検査センター', active: true,
      items: [
        { itemCode: 'HBA1C', names: ['HbA1c（NGSP）'], units: ['%', 'mmol/mol'] }, { itemCode: 'HDL1', names: ['HDLコレステロール'], units: ['mg/dL'] },
        { itemCode: 'LDL1', names: ['LDLコレステロール', 'LDL-C'], units: ['mg/dL'] },
      ],
    },
    { sourceId: 'src-b', sourceName: '架空第二検査所', active: true, items: [{ itemCode: 'HBA1C', names: ['尿たんぱく'], units: ['mg/dL'] }, { itemCode: 'LDLX', names: ['LDLコレステロール'], units: ['mg/dL'] }] },
    { sourceId: 'src-c', sourceName: '架空検査会社（取引なし）', active: false, items: [{ itemCode: 'LDL9', names: ['LDLコレステロール'], units: ['mg/dL'] }] },
  ],
  measurementItems: [
    { measurementItemId: 'm-height', name: '身長', unitText: 'cm', active: true }, { measurementItemId: 'm-weight', name: '体重', unitText: 'kg', active: true },
    { measurementItemId: 'm-waist', name: '腹囲', unitText: 'cm', active: true }, { measurementItemId: 'm-neck', name: '首の太さ', unitText: 'cm', active: false },
  ],
})
export const lab = (fieldKey: string, label: string, unitText: string, ...labItems: LabItem[]) => field(fieldKey, 'value', label, { unitText, valueOrigin: 'lab', labItems })
export const ldlItem: LabItem = { sourceId: 'src-a', itemCode: 'LDL1' }
/** 療養計画書の様式の欄（5.2 の種類のほとんど）。符号は欄の名前から作れない形にして、画面が作り直したら分かるようにする。 */
export const careFields = (): FieldRow[] => [
  identity(), field('f_entry', 'entry_date', '記入日', { required: true }), field('f_round', 'plan_round', '回'),
  field('f_main', 'multi_choice', '主病', { role: 'primary_disease', required: true, choices: [{ choiceKey: 'k_dm', label: '糖尿病' }, { choiceKey: 'k_ht', label: '高血圧症' }, { choiceKey: 'k_dl', label: '脂質異常症' }] }),
  field('f_goal', 'text', '達成の目標', { role: 'goal', required: true }), field('f_weight', 'value', '体重', { unitText: 'kg', valueOrigin: 'preinterview', measurementItemId: 'm-weight' }),
  field('f_bp', 'blood_pressure', '血圧', { unitText: 'mm[Hg]', valueOrigin: 'preinterview' }), lab('f_ldl', 'LDL', 'mg/dL', ldlItem), field('f_bmi', 'value', 'BMI', { unitText: 'kg/m2', valueOrigin: 'manual' }),
  field('f_sign', 'patient_signature', '署名'), field('f_doctor', 'physician', '医師'),
]
const template = (templateId: string, kind: string, name: string, title: string, fields: FieldRow[], over: Partial<TemplateRow> = {}): TemplateRow => ({
  templateId, kind, name, title, fields, active: true, displayOrder: 10, revision: 1, versionId: `${templateId}-v1`, versionNumber: 1, versionCreatedAt: '2026-12-01T01:00:00Z', ...over,
})
export const careName = '架空の生活習慣の様式'
export const letterName = '架空の紹介の様式'
export const oldName = '架空の古い様式'
/** 今の版が第2版の療養計画書、第1版の紹介状、使わない療養計画書。様式の名前は、種類の言葉を含まない。 */
export const usual = (): TemplateRow[] => [
  template('t-care', 'care_plan', careName, '架空の計画の紙', careFields(), { versionId: 't-care-v2', versionNumber: 2, revision: 3, versionCreatedAt: '2026-12-08T15:30:00Z' }), // 日本時間では 12/09
  template('t-old', 'care_plan', oldName, '架空の古い紙', [identity(), field('f_old', 'text', '古い欄')], { active: false, displayOrder: 20, revision: 2 }),
  template('t-letter', 'referral', letterName, '架空の紹介の紙', [identity(), field('f_purpose', 'text', '紹介の目的', { required: true })]),
]
export const usualMethods = (): MethodRow[] => [
  { methodId: 'h-window', code: 'in_person', label: '窓口で手渡し', active: true, displayOrder: 10 }, { methodId: 'h-mail', code: 'mail', label: '郵送', active: true, displayOrder: 20 },
  { methodId: 'h-other', code: 'other', label: 'その他', active: true, displayOrder: 30 }, { methodId: 'h-visit', code: 'm_0001', label: '架空の訪問で手渡し', active: false, displayOrder: 40 },
]

// ---- 偽のサーバー ----

export type DocServer = Server & {
  readonly templates: TemplateRow[]
  readonly methods: MethodRow[]
  readonly review: Review
  readonly lab: ReturnType<typeof labCatalog>
  readonly find: (templateId: string) => TemplateRow
  /** 別の管理者が先に版を足す・名前や使うかを変える（サーバーの中だけが変わる）。 */
  readonly versionElsewhere: (templateId: string, change: (fields: FieldRow[]) => FieldRow[]) => void
  readonly changeElsewhere: (templateId: string, over: Partial<Pick<TemplateRow, 'name' | 'active'>>) => void
  /** ふつうの処理だけを済ませて、応答を返す（once で応答を失わせるときに使う）。 */
  readonly process: (call: Call) => Response
}
const uuid = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/
const isName = (v: unknown): v is string => typeof v === 'string' && [...v].length >= 1 && [...v].length <= 60 && v.trim() !== '' && !/[\p{Cc}\p{Cf}]/u.test(v)
const isKey = (v: string) => /^[a-z0-9_]{1,40}$/.test(v)
const isChoice = (kind: string) => kind === 'single_choice' || kind === 'multi_choice'
const allKinds = [
  'patient_identity', 'patient_sex', 'patient_age', 'patient_number', 'patient_address', 'entry_date', 'plan_round', 'single_choice', 'multi_choice', 'value', 'blood_pressure', 'text', 'disease_list', 'prescription_list', 'lab_list',
  'measurement_list', 'physician', 'facility', 'patient_signature', 'understood_check',
]
const invalid = (...fields: string[]) => reply({ type: 'https://tools.ietf.org/html/rfc9110#section-15.5.1', title: 'x', status: 400, errors: Object.fromEntries(fields.map((f) => [f, ['正しくありません']])) }, 400)
const unknownIn = (body: Json, ...allowed: string[]) => Object.keys(body).filter((k) => !allowed.includes(k))
/** 送った欄を、台帳の形に読む（ReadFields）。形が違えば null。 */
function readFields(sent: unknown): FieldRow[] | null {
  if (!Array.isArray(sent) || sent.length > 80) return null
  const rows = (sent as Json[]).map((f): FieldRow | null => {
    if (unknownIn(f, 'fieldKey', 'kind', 'label', 'role', 'required', 'unitText', 'valueOrigin', 'measurementItemId', 'labItems', 'choices').length > 0) return null
    const kind = String(f.kind ?? '')
    const choices = (f.choices ?? []) as Json[]
    const labItems = (f.labItems ?? []) as Json[]
    if (choices.some((c) => unknownIn(c, 'choiceKey', 'label').length > 0) || labItems.some((l) => unknownIn(l, 'sourceId', 'itemCode').length > 0)) return null
    return field(String(f.fieldKey ?? ''), kind, String(f.label ?? ''), {
      role: (f.role as string | null | undefined) ?? (isChoice(kind) || kind === 'text' ? 'general' : null), required: f.required === true, unitText: (f.unitText as string | null | undefined) ?? null,
      valueOrigin: (f.valueOrigin as string | null | undefined) ?? null, measurementItemId: (f.measurementItemId as string | null | undefined) ?? null,
      choices: choices.map((c) => ({ choiceKey: String(c.choiceKey ?? ''), label: String(c.label ?? '') })), labItems: labItems.map((l) => ({ sourceId: String(l.sourceId ?? ''), itemCode: String(l.itemCode ?? '') })),
    })
  })
  return rows.includes(null) ? null : (rows as FieldRow[])
}
/** 欄の決まり（TemplateRules.Check と、API だけの数の上限）。通れば null。 */
function check(kind: string, fields: FieldRow[], catalog: ReturnType<typeof labCatalog>): Response | null {
  if (fields.some((f) => f.choices.length > 30 || f.labItems.length > 20)) return invalid('fields')
  if (fields.filter((f) => f.kind === 'patient_identity').length !== 1) return problem(400, 'template-patient-identity-required')
  const bad = fields.some((f, i) => {
    const value = f.kind === 'value' || f.kind === 'blood_pressure'
    const roles: (string | null)[] = isChoice(f.kind) ? ['primary_disease', 'focus_area', 'general'] : f.kind === 'text' ? ['goal', 'behavior_goal', 'guidance', 'achievement', 'general'] : [null]
    const origins: (string | null)[] = f.kind === 'value' ? ['preinterview', 'lab', 'manual'] : f.kind === 'blood_pressure' ? ['preinterview', 'manual'] : [null]
    const item = catalog.measurementItems.find((m) => m.measurementItemId === f.measurementItemId)
    const once = f.kind === 'plan_round' || f.kind === 'entry_date'
    return (
      !isKey(f.fieldKey) || fields.findIndex((x) => x.fieldKey === f.fieldKey) !== i || !allKinds.includes(f.kind) || !isName(f.label) || (f.kind === 'plan_round' && kind !== 'care_plan') || (once && fields.findIndex((x) => x.kind === f.kind) !== i) ||
      !roles.includes(f.role) || !origins.includes(f.valueOrigin) || isChoice(f.kind) !== f.choices.length > 0 || f.choices.some((c) => !isKey(c.choiceKey) || !isName(c.label)) || new Set(f.choices.map((c) => c.choiceKey)).size !== f.choices.length ||
      value !== (f.unitText !== null) || (f.unitText ?? '').length > 20 || (f.kind === 'blood_pressure' && f.valueOrigin === 'preinterview' && f.unitText !== 'mm[Hg]') ||
      (f.kind === 'value' && f.valueOrigin === 'preinterview' ? item === undefined || item.unitText !== f.unitText : f.measurementItemId !== null) ||
      (f.kind === 'value' && f.valueOrigin === 'lab') !== f.labItems.length > 0 || f.labItems.some((l) => l.itemCode === '' || !catalog.sources.some((s) => s.sourceId === l.sourceId)) ||
      new Set(f.labItems.map((l) => `${l.sourceId}/${l.itemCode}`)).size !== f.labItems.length
    )
  })
  return bad ? problem(400, 'template-invalid', { faults: [] }) : null
}
const sorted = (items: LabItem[]) => [...items].sort((a, b) => (`${a.sourceId}/${a.itemCode}` < `${b.sourceId}/${b.itemCode}` ? -1 : 1))
const stored = (fields: FieldRow[]) => fields.map((f) => ({ ...f, labItems: sorted(f.labItems) }))
export const templatesBody = (rows: readonly TemplateRow[]): Json => ({
  templates: structuredClone([...rows].sort((a, b) => (a.kind < b.kind ? -1 : a.kind > b.kind ? 1 : a.displayOrder - b.displayOrder || (a.name < b.name ? -1 : 1)))),
})

export function serveSettings(templates: TemplateRow[] = usual(), methods: MethodRow[] = usualMethods(), review: Review = { value: null, source: 'default', revision: 0 }): DocServer {
  const server = serve() as DocServer
  const catalog = labCatalog()
  const done = new Map<string, { templateId: string; number: number; sent: string; body: Json }>()
  const added = new Map<string, MethodRow>()
  let made = 0
  const find = (templateId: string): TemplateRow => {
    const t = templates.find((x) => x.templateId === templateId)
    if (t === undefined) throw new Error(`様式がない：${templateId}`)
    return t
  }
  const taken = (self: string | null, kind: string, name: string) => templates.some((t) => t.templateId !== self && t.active && t.kind === kind && t.name === name)
  const newVersion = (t: TemplateRow, title: string, fields: FieldRow[]) => {
    Object.assign(t, { title, fields: stored(fields), versionNumber: t.versionNumber + 1, versionId: `${t.templateId}-v${t.versionNumber + 1}`, versionCreatedAt: '2026-12-12T01:20:00Z' })
  }
  /** 同じ requestId の送り直し。版の追加では、作る番号も照らす。作成（name あり）では、様式が作ったまま（revision が 1）なら名前も照らし、設定を変えた後は照らさない（作った時の名前が残っていないため。documents.md 29節の2）。 */
  const resent = (requestId: string, templateId: string | null, number: number, sent: string, name: string | null): Response | null => {
    const before = done.get(requestId)
    if (before === undefined) return null
    const t = find(before.templateId)
    const sameName = name === null || t.revision > 1 || t.name === name
    return (templateId === null || before.templateId === templateId) && before.number === number && sameName && before.sent === sent ? reply(before.body) : problem(409, 'request-id-reused')
  }
  const finish = (requestId: string, t: TemplateRow, sent: string) => {
    const body = { templateId: t.templateId, versionId: t.versionId, versionNumber: t.versionNumber }
    done.set(requestId, { templateId: t.templateId, number: t.versionNumber, sent, body })
    return reply(body, 201)
  }

  const respond = (c: Call): Response | undefined => {
    const { method, path, body } = c
    if (method === 'GET' && listGet.test(path)) return reply(templatesBody(templates))
    if (method === 'GET' && labItemsGet.test(path)) return reply(structuredClone(catalog))
    if (method === 'POST' && (createPost.test(path) || versionPost.test(path))) {
      const making = createPost.test(path)
      const fields = readFields(body.fields)
      const requestId = String(body.requestId)
      const wrong = [
        ...unknownIn(body, 'requestId', 'title', 'fields', ...(making ? ['kind', 'name'] : ['expectedVersion'])), ...(uuid.test(requestId) ? [] : ['requestId']), ...(isName(body.title) ? [] : ['title']), ...(fields === null ? ['fields'] : []),
        ...(making && !['care_plan', 'referral', 'other'].includes(String(body.kind)) ? ['kind'] : []), ...(making && !isName(body.name) ? ['name'] : []), ...(!making && !Number.isInteger(body.expectedVersion) ? ['expectedVersion'] : []),
      ]
      if (wrong.length > 0) return invalid(...wrong)
      const t = making ? null : templates.find((x) => x.templateId === path.split('/')[3])
      if (t === undefined) return problem(404, 'not-found')
      const kind = t?.kind ?? String(body.kind)
      const sent = JSON.stringify([kind, body.title, stored(fields!)])
      const again = resent(requestId, t?.templateId ?? null, making ? 1 : Number(body.expectedVersion) + 1, sent, making ? String(body.name) : null)
      if (again !== null) return again
      const refused = check(kind, fields!, catalog)
      if (refused !== null) return refused
      if (t === null) {
        if (taken(null, kind, String(body.name))) return problem(409, 'template-name-taken')
        const row = template(`t-made${++made}`, kind, String(body.name), String(body.title), stored(fields!), { displayOrder: 90 + made, versionCreatedAt: '2026-12-12T01:20:00Z' })
        templates.push(row)
        return finish(requestId, row, sent)
      }
      if (t.versionNumber !== body.expectedVersion) return problem(409, 'version-conflict')
      newVersion(t, String(body.title), fields!)
      return finish(requestId, t, sent)
    }
    if (method === 'PATCH' && templatePatch.test(path)) {
      const wrong = [
        ...unknownIn(body, 'expectedRevision', 'name', 'active', 'displayOrder'), ...(Number.isInteger(body.expectedRevision) ? [] : ['expectedRevision']), ...('name' in body && !isName(body.name) ? ['name'] : []),
        ...('active' in body && typeof body.active !== 'boolean' ? ['active'] : []), ...('displayOrder' in body && !Number.isInteger(body.displayOrder) ? ['displayOrder'] : []),
      ]
      if (wrong.length > 0) return invalid(...wrong)
      const t = templates.find((x) => x.templateId === path.split('/')[3])
      if (t === undefined) return problem(404, 'not-found')
      if (t.revision !== body.expectedRevision) return problem(409, 'version-conflict')
      const next = { name: (body.name as string | undefined) ?? t.name, active: (body.active as boolean | undefined) ?? t.active }
      if (next.active && taken(t.templateId, t.kind, next.name)) return problem(409, 'template-name-taken')
      Object.assign(t, next, { revision: t.revision + 1 })
      return reply({ templateId: t.templateId, revision: t.revision })
    }
    if (method === 'GET' && methodsGet.test(path)) return reply({ methods: structuredClone([...methods].sort((a, b) => a.displayOrder - b.displayOrder)) })
    if (method === 'POST' && methodPost.test(path)) {
      const order = Number(body.displayOrder)
      if (unknownIn(body, 'requestId', 'label', 'displayOrder').length > 0 || !uuid.test(String(body.requestId)) || !isName(body.label) || !Number.isInteger(body.displayOrder) || order < 0 || order > 9999) return invalid('label')
      const before = added.get(String(body.requestId))
      if (before !== undefined) return before.label === body.label && before.displayOrder === order ? reply({ ...before }) : problem(409, 'request-id-reused')
      const row: MethodRow = { methodId: `h-made${++made}`, code: `m_made${made}`, label: body.label, active: true, displayOrder: order }
      methods.push(row)
      added.set(String(body.requestId), row)
      return reply({ ...row }, 201)
    }
    if (method === 'PATCH' && methodPatch.test(path)) {
      if (unknownIn(body, 'label', 'active', 'displayOrder').length > 0 || ('active' in body && typeof body.active !== 'boolean') || ('label' in body && !isName(body.label))) return invalid('active')
      const m = methods.find((x) => x.methodId === path.split('/')[3])
      if (m === undefined) return problem(404, 'not-found')
      if (m.code === 'in_person' && body.active === false) return problem(409, 'handover-method-required')
      Object.assign(m, body)
      return reply({ ...m })
    }
    // ほかの設定の行も並ぶ（見直しの月数は、キーで選ぶ）
    if (method === 'GET' && settingsGet.test(path)) {
      const row = (key: string, max: number, unit: string, r: Review) => ({ key, category: 'clinicalRule', valueType: 'integer', min: 1, max, unit, defaultValue: null, ...r })
      return reply([row('care.extraction.lab_overdue_days', 180, 'day', { value: 21, source: 'stored', revision: 7 }), row(reviewKey, 24, 'month', review)])
    }
    if (method === 'PUT' && reviewPut.test(path)) {
      const hasValue = body.value !== null && body.value !== undefined
      const reason = typeof body.reason === 'string' ? body.reason.trim() : ''
      if (unknownIn(body, 'value', 'useDefault', 'expectedRevision', 'reason').length > 0 || (body.useDefault === true) === hasValue || !Number.isInteger(body.expectedRevision) || reason === '' || reason.length > 500) return invalid('value')
      if (hasValue && (!Number.isInteger(body.value) || Number(body.value) < 1 || Number(body.value) > 24)) return invalid('value')
      if (review.revision !== body.expectedRevision) return reply({ title: 'x', status: 409, revision: review.revision }, 409)
      Object.assign(review, { value: hasValue ? body.value : null, source: hasValue ? 'stored' : 'default', revision: review.revision + 1 })
      return reply({ key: reviewKey, value: review.value, revision: review.revision })
    }
    return undefined
  }
  server.first = respond
  return Object.assign(server, {
    templates, methods, review, lab: catalog, find, process: (c: Call) => respond(c)!, versionElsewhere: (id: string, change: (f: FieldRow[]) => FieldRow[]) => newVersion(find(id), find(id).title, change(structuredClone(find(id).fields))),
    changeElsewhere: (id: string, over: Partial<TemplateRow>) => void Object.assign(find(id), over, { revision: find(id).revision + 1 }),
  })
}

export const writes = (server: Server) => server.calls.filter((c) => c.method !== 'GET' && (/document-(templates|handover-methods)/.test(c.path) || reviewPut.test(c.path)))
export const offline = () => Promise.reject(new TypeError('offline'))
/** サーバーでは済んだが、応答が届かない。 */
export const processedOnly = (server: DocServer) => (call: Call) => {
  server.process(call)
  return offline()
}
/** 送った欄を台帳の形にそろえる（送らない項目と null は、サーバーにとって同じ）。 */
export const sentFields = (c: Call | undefined): FieldRow[] => stored(readFields(c?.body.fields) ?? [])
export const kindsOf = (c: Call | undefined) => sentFields(c).map((f) => f.kind)

// ---- 画面の操作 ----

export { asAdmin, settle, squeeze }
export const readOnlyAdmin: Session = { ...asAdmin, permissions: ['settings.read'] }
export function showSettings(who: Session = asAdmin, asked: { onUnauthorized?: () => void; onForbidden?: () => void } = {}) {
  return render(<Workspace session={who} patient={null} onUnauthorized={asked.onUnauthorized ?? (() => undefined)} onForbidden={asked.onForbidden} onLock={() => undefined} onLogout={async () => undefined} />)
}
export async function goTo(): Promise<void> {
  fireEvent.click(await nav().findByRole('button', { name: heading }))
  await screen.findByRole('heading', { name: heading, level: 1 })
  await settle()
}
export async function open(server: DocServer = serveSettings(), who: Session = asAdmin, asked: Parameters<typeof showSettings>[1] = {}): Promise<DocServer> {
  showSettings(who, asked)
  await goTo()
  return server
}
export const main = () => screen.getByRole('main')
export const mainText = () => squeeze(main().textContent)
export const seen = (text: string) => waitFor(() => expect(mainText()).toContain(squeeze(text)))
export const unsaid = (text: string) => expect(squeeze(document.body.textContent)).not.toContain(squeeze(text))
export const says = (where: HTMLElement | (() => HTMLElement), text: string) => waitFor(() => expect(squeeze((typeof where === 'function' ? where() : where).textContent)).toContain(squeeze(text)))
/** フォーカスが、消えた要素の後の body に落ちていない（UI-7-6）。 */
export const focusKept = () => waitFor(() => expect(document.activeElement).not.toBe(document.body))
/** ブラウザと同じく、押したボタンにフォーカスを置いてから押す。 */
export function press(where: HTMLElement, name: string | RegExp): void {
  const button = within(where).getByRole<HTMLButtonElement>('button', { name })
  expect(button.disabled, `［${String(name)}］を押せない`).toBe(false)
  button.focus()
  fireEvent.click(button)
}
/** 押せるなら押す（押せない・押しても送らない、のどちらでもよいときに使う）。 */
export async function tryPress(where: HTMLElement, name: string | RegExp): Promise<void> {
  const button = within(where).queryByRole<HTMLButtonElement>('button', { name })
  if (button !== null && !button.disabled) fireEvent.click(button)
  await settle()
}
export const has = (where: HTMLElement, name: string | RegExp) => within(where).queryAllByRole('button', { name }).length > 0
/** 今の内容を見てから押す（断られた後の2度押しを受けない守りがあるので、1秒より長く間を置く）。 */
export async function pressAfterLooking(where: () => HTMLElement, name: string | RegExp): Promise<void> {
  await settle(1200)
  press(where(), name)
}
export const box = (where: HTMLElement, name: string) => within(where).getByRole<HTMLInputElement>('textbox', { name: new RegExp(`^${name}`) })
export const type = (where: HTMLElement, name: string, value: string) => {
  fireEvent.change(box(where, name), { target: { value } })
  fireEvent.blur(box(where, name))
}
/** 選ぶ欄（combobox かラジオの組）の選択肢の言葉。選んでいないときの見出し（値が空のもの）は除く。 */
export function options(where: HTMLElement, name: string): string[] {
  const list = within(where).queryByRole<HTMLSelectElement>('combobox', { name: new RegExp(`^${name}`) })
  if (list !== null) return [...list.options].filter((o) => o.value !== '').map((o) => squeeze(o.textContent))
  return within(radios(where, name)).getAllByRole<HTMLInputElement>('radio').map((r) => squeeze(r.labels?.[0]?.textContent ?? r.getAttribute('aria-label')))
}
const radios = (where: HTMLElement, name: string) => within(where).queryByRole('radiogroup', { name: new RegExp(`^${name}`) }) ?? within(where).getByRole('group', { name: new RegExp(`^${name}`) })
/** 選んでいるもの。選んでいなければ null。 */
export function chosen(where: HTMLElement, name: string): string | null {
  const list = within(where).queryByRole<HTMLSelectElement>('combobox', { name: new RegExp(`^${name}`) })
  if (list !== null) return list.value === '' ? null : squeeze(list.selectedOptions[0]?.textContent)
  const on = within(radios(where, name)).getAllByRole<HTMLInputElement>('radio').find((r) => r.checked)
  return on === undefined ? null : squeeze(on.labels?.[0]?.textContent ?? on.getAttribute('aria-label'))
}
export function choose(where: HTMLElement, name: string, option: string): void {
  const list = within(where).queryByRole<HTMLSelectElement>('combobox', { name: new RegExp(`^${name}`) })
  const starts = (t: string | null | undefined) => squeeze(t).startsWith(squeeze(option))
  if (list !== null) {
    const found = [...list.options].find((o) => starts(o.textContent))
    if (found === undefined) throw new Error(`「${name}」に「${option}」がない：${options(where, name).join('、')}`)
    fireEvent.change(list, { target: { value: found.value } })
    return
  }
  const radio = within(radios(where, name)).getAllByRole<HTMLInputElement>('radio').find((r) => starts(r.labels?.[0]?.textContent ?? r.getAttribute('aria-label')))
  if (radio === undefined) throw new Error(`「${name}」に「${option}」がない`)
  fireEvent.click(radio)
}

export const area = (name: '文書の様式' | '渡し方' | '療養計画書の見直しの目安') => screen.getByRole('region', { name })
/** 一覧（表でも箇条書きでも）の、その言葉を含む1行。 */
export function lineIn(where: HTMLElement, text: string): HTMLElement {
  const found = [...where.querySelectorAll<HTMLElement>('tr, li, [role="row"], [role="listitem"]')].filter((r) => squeeze(r.textContent).includes(squeeze(text)))
  if (found.length !== 1) throw new Error(`「${text}」の行が ${found.length} 個：${squeeze(where.textContent)}`)
  return found[0]!
}
export const templateLine = (name: string) => waitFor(() => lineIn(area('文書の様式'), name))
export const methodLine = (label: string) => waitFor(() => lineIn(area('渡し方'), label))

// ---- 様式を直す・作る画面 ----

export const kindLabels: Record<string, string> = {
  text: '文', value: '値', blood_pressure: '血圧（上と下）', single_choice: '選択肢（1つ）', multi_choice: '選択肢（複数）', entry_date: '記入日', plan_round: '初回・継続', lab_list: '引用の一覧（検査結果）', disease_list: '引用の一覧（病名）',
}
export const roleLabels = { goal: '達成の目標', behavior_goal: '行動の目標', guidance: '指導の内容', achievement: '達成の状況', general: 'その他' }
export const saveName = /^第\d+版として保存する$/
export const retryName = /^もう一度/
export const editorTitle = () => screen.findByRole('heading', { name: /^(文書の様式を直す|新しい様式を作る)/, level: 1 })
export async function openEditor(name: string = careName): Promise<void> {
  press(await templateLine(name), '直す')
  await editorTitle()
  await waitFor(() => fieldLines())
}
/** 新しい様式を作る画面を開き、種類・名前・紙の題を入れる。 */
export async function openNew(kind = '療養計画書', name = '架空の新しい様式', title = '架空の新しい紙'): Promise<void> {
  press(area('文書の様式'), '新しい様式を作る')
  await editorTitle()
  choose(main(), '種類', kind)
  type(main(), '様式の名前', name)
  type(main(), '紙の題', title)
  await waitFor(() => fieldLines())
}
/** 欄の表の行（見出しを除く）。 */
export function fieldLines(): HTMLElement[] {
  const rows = within(within(main()).getByRole('table')).getAllByRole('row').filter((r) => r.querySelector('td') !== null)
  if (rows.length === 0) throw new Error('欄の表に行がない')
  return rows
}
/** その名前の欄の行。欄の名前だけの升で見分ける（何を載せるかの升にも同じ言葉が出るため）。 */
export function fieldLine(label: string): HTMLElement {
  const found = fieldLines().filter((r) => [...r.querySelectorAll('th, td')].some((c) => squeeze(c.textContent) === squeeze(label)))
  if (found.length !== 1) throw new Error(`欄「${label}」の行が ${found.length} 個`)
  return found[0]!
}
/** 表の並び（欄の名前の升）。 */
export const order = (labels: readonly string[]) => fieldLines().map((r) => labels.find((l) => [...r.querySelectorAll('th, td')].some((c) => squeeze(c.textContent) === squeeze(l))) ?? '？')
export const fieldDialog = () => screen.findByRole('dialog', { name: /^欄を(足す|直す)/ })
export const commit = async (): Promise<void> => {
  press(await fieldDialog(), /^(この)?(欄を|内容で)?(足す|直す)$/)
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
}
/** 欄を足す窓を開き、種類と名前を入れる。 */
export async function startField(kind: string, label: string): Promise<HTMLElement> {
  press(main(), '欄を足す')
  const dialog = await fieldDialog()
  choose(dialog, '種類', kindLabels[kind]!)
  type(await fieldDialog(), '欄の名前', label)
  return fieldDialog()
}
export async function editField(label: string): Promise<HTMLElement> {
  press(fieldLine(label), '直す')
  return fieldDialog()
}
/** 検査の項目のチェック（名前・〔符号〕・単位の文字を、その行に含むもの）。 */
export function labCheck(dialog: HTMLElement, ...texts: string[]): HTMLInputElement | null {
  const found = within(dialog).queryAllByRole<HTMLInputElement>('checkbox').filter((b) => {
    const line = squeeze(b.closest('tr, li')?.textContent ?? b.labels?.[0]?.textContent ?? b.getAttribute('aria-label'))
    return texts.every((t) => line.includes(squeeze(t)))
  })
  if (found.length > 1) throw new Error(`検査の項目「${texts.join(' ')}」が ${found.length} 個`)
  return found[0] ?? null
}
export const pickLab = (dialog: HTMLElement, ...texts: string[]) => {
  const check = labCheck(dialog, ...texts)
  if (check === null) throw new Error(`検査の項目「${texts.join(' ')}」がない：${squeeze(dialog.textContent)}`)
  expect(check.disabled, texts.join(' ')).toBe(false)
  fireEvent.click(check)
}
/** 窓の中で、選ばれていると分かる検査の項目（印の付いたチェックか、［外す］のある行）。名前・〔符号〕と検査会社が見えることも確かめ、外す操作を返す。選ばれていると分からなければ null。 */
export function pickedLab(dialog: HTMLElement, name: string, code: string, source: string): (() => void) | null {
  const check = labCheck(dialog, name, code)
  const off = [...dialog.querySelectorAll<HTMLElement>('tr, li')].filter((l) => [name, code].every((t) => squeeze(l.textContent).includes(squeeze(t)))).flatMap((l) => within(l).queryAllByRole('button', { name: /外す$/ }))[0]
  const control = check?.checked === true ? check : off
  if (control === undefined) return null
  // 検査会社は、その行か、選んでいる検査会社の欄に出ていればよい
  if (!squeeze(control.closest('tr, li')?.textContent).includes(squeeze(source))) expect(chosen(dialog, '検査会社'), `選ばれている ${code} の検査会社`).toBe(squeeze(source))
  return () => void fireEvent.click(control)
}
export const save = () => press(main(), saveName)
export const saved = (number: number) => seen(`第${number}版を保存しました`)
/** 一覧へ戻る（保存の後に自分で一覧へ戻る作りなら、何もしない）。 */
export async function backToList(): Promise<void> {
  if (screen.queryByRole('heading', { name: heading, level: 1 }) === null) press(main(), '設定に戻る')
  await screen.findByRole('heading', { name: heading, level: 1 })
  await settle()
}

// ---- 偽のサーバー自身の試験（このファイルを直接流すときだけ） ----

if (expect.getState().testPath?.endsWith('documentSettingsKit.test.tsx') === true)
  describe('試験の部品：文書の設定の偽のサーバーが、本物と同じ決まりで答える（TemplateEndpoints.cs・HandoverMethodEndpoints.cs・DocumentsSettings.cs）', () => {
    const call = async (method: string, path: string, body?: Json) => {
      const r = await fetch(path, { method, body: body === undefined ? undefined : JSON.stringify(body) })
      const json = (await r.json()) as Json
      return { status: r.status, type: String(json.type).replace('urn:zero:problem:', ''), json }
    }
    const id = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`

    it('様式：氏名の欄がない・2つ、単位の違う項目、知らない項目を断って何も変えない。同じ requestId は同じ答え、違う中身は 409、古い版の番号は 409', async () => {
      const server = serveSettings()
      const path = `${templatesPath}/t-care/versions`
      const body = (n: number, fields: unknown[], over: Json = {}) => ({ requestId: id(n), expectedVersion: 2, title: '架空の計画の紙', fields, ...over })
      const identityRequired = { status: 400, type: 'template-patient-identity-required' }
      expect(await call('POST', path, body(1, careFields().slice(1)))).toMatchObject(identityRequired)
      expect(await call('POST', path, body(1, [...careFields(), field('p2', 'patient_identity', '患者2')]))).toMatchObject(identityRequired)
      expect(await call('POST', path, body(1, careFields().map((f) => (f.fieldKey === 'f_weight' ? { ...f, unitText: 'cm' } : f))))).toMatchObject({ status: 400, type: 'template-invalid' })
      expect((await call('POST', path, body(1, careFields().map((f) => ({ ...f, targetValue: '7.0' }))))).status).toBe(400)
      expect((await call('POST', path, body(1, careFields(), { name: '名前' }))).status).toBe(400)
      expect(server.find('t-care')).toEqual(usual()[0])
      expect(await call('POST', path, body(2, careFields().slice(0, 3)))).toMatchObject({ status: 201, json: { versionNumber: 3 } })
      expect(await call('POST', path, body(2, careFields().slice(0, 3)))).toMatchObject({ status: 200, json: { versionNumber: 3 } })
      expect(await call('POST', path, body(2, careFields().slice(0, 2)))).toMatchObject({ status: 409, type: 'request-id-reused' })
      expect(await call('POST', path, body(3, careFields()))).toMatchObject({ status: 409, type: 'version-conflict' })
      const made = { requestId: id(4), kind: 'care_plan', title: '紙', fields: [identity()] }
      expect(await call('POST', templatesPath, { ...made, name: careName })).toMatchObject({ status: 409, type: 'template-name-taken' })
      expect(await call('POST', templatesPath, { ...made, name: oldName })).toMatchObject({ status: 201, json: { versionNumber: 1 } }) // 使わない様式の名前は使える
      expect(await call('PATCH', `${templatesPath}/t-old`, { expectedRevision: 2, active: true })).toMatchObject({ status: 409, type: 'template-name-taken' })
      expect(await call('PATCH', `${templatesPath}/t-care`, { expectedRevision: 1, active: false })).toMatchObject({ status: 409, type: 'version-conflict' })
      expect(await call('PATCH', `${templatesPath}/t-care`, { expectedRevision: 3, active: false })).toMatchObject({ status: 200, json: { revision: 4 } })
    })

    it('様式を作る送り直し：同じ中身は 200。名前だけ違えば 409 で前の名前のまま。様式の名前を変えた後は名前を照らさず、元の中身に 200（API の DOC23 の2件と同じ）', async () => {
      const server = serveSettings([])
      const made = { requestId: id(1), kind: 'care_plan', name: '架空の様式', title: '紙', fields: [identity()] }
      const first = await call('POST', templatesPath, made)
      expect(first).toMatchObject({ status: 201, json: { versionNumber: 1 } })
      expect(await call('POST', templatesPath, made)).toMatchObject({ status: 200, json: first.json })
      expect(await call('POST', templatesPath, { ...made, name: '架空の直した名前' })).toMatchObject({ status: 409, type: 'request-id-reused' })
      expect(server.templates.map((t) => t.name)).toEqual(['架空の様式'])
      expect((await call('PATCH', `${templatesPath}/${String(first.json.templateId)}`, { expectedRevision: 1, name: '架空の新しい名前' })).status).toBe(200)
      expect(await call('POST', templatesPath, made)).toMatchObject({ status: 200, json: first.json })
      expect(await call('POST', templatesPath, { ...made, title: '別の紙' })).toMatchObject({ status: 409, type: 'request-id-reused' })
      expect(server.templates.map((t) => t.name)).toEqual(['架空の新しい名前'])
    })

    it('渡し方は窓口で手渡しを使わないにできない。見直しの月数は1〜24の整数か、既定に戻す（値なし）だけで、理由と今の版が要る', async () => {
      const server = serveSettings()
      expect(await call('PATCH', `${methodsPath}/h-window`, { active: false })).toMatchObject({ status: 409, type: 'handover-method-required' })
      expect(await call('PATCH', `${methodsPath}/h-mail`, { active: false })).toMatchObject({ status: 200, json: { active: false, label: '郵送' } })
      expect((await call('POST', methodsPath, { requestId: id(5), label: '架空の方法', displayOrder: 50 })).status).toBe(201)
      expect((await call('POST', methodsPath, { requestId: id(5), label: '架空の方法', displayOrder: 50 })).status).toBe(200)
      expect(server.methods.filter((m) => m.label === '架空の方法')).toHaveLength(1)
      const path = `/api/settings/${reviewKey}`
      const put = (over: Json) => call('PUT', path, { expectedRevision: 0, reason: '架空の理由', ...over })
      for (const bad of [{ value: 0 }, { value: 25 }, { value: 1.5 }, { value: '4' }, { value: null }, { value: 4, useDefault: true }, { value: 4, reason: ' ' }]) expect((await put(bad)).status, JSON.stringify(bad)).toBe(400)
      expect(await put({ value: 4 })).toMatchObject({ status: 200, json: { value: 4, revision: 1 } })
      expect(await put({ value: 5 })).toMatchObject({ status: 409, json: { revision: 1 } })
      expect((await put({ useDefault: true, expectedRevision: 1 })).status).toBe(200)
      expect(server.review).toEqual({ value: null, source: 'default', revision: 2 })
    })
  })
