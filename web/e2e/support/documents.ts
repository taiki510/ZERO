// 文書（療養計画書）の通し試験の準備（document-write.e2e.ts・documents-counter.e2e.ts。#550）。架空の患者・値だけを使う。
import type { Page } from '@playwright/test'
import { apiOk, own, suffix, type Json, type Visit } from './nutrition.ts'

export const isoToday = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())

// ---- 準備（API） ----

export type Template = { templateId: string; name: string }
export const sourceIds = async (admin: Page): Promise<string[]> => ((await apiOk(admin, 'GET', '/api/admin/lab-result-sources')).items as { sourceId: string }[]).map((s) => s.sourceId)
/** 様式に足す「重点を置く領域」（前回から写せる選択の欄）。 */
export const FOCUS: Json = { fieldKey: 'focus', kind: 'multi_choice', label: '重点を置く領域', role: 'focus_area', required: false, choices: [{ choiceKey: 'diet', label: '食事' }, { choiceKey: 'exercise', label: '運動' }] }
/** 体重（予診）と HbA1c（渡した検査会社の検査結果）を差し込める療養計画書の様式。 */
export async function addTemplate(admin: Page, labSourceId: string, extra: Json[] = []): Promise<Template> {
  const items = (await apiOk(admin, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null }[]
  const name = `療養計画書（架空の差し込み ${suffix()}）`
  const f = (fieldKey: string, kind: string, label: string, over: Json = {}): Json => ({ fieldKey, kind, label, role: null, required: false, ...over })
  const made = await apiOk(admin, 'POST', '/api/document-templates', {
    requestId: crypto.randomUUID(), kind: 'care_plan', name, title: '療養計画書',
    fields: [
      f('patient', 'patient_identity', '患者'),
      f('entry_date', 'entry_date', '記入日'),
      f('round', 'plan_round', '回'),
      f('main_disease', 'single_choice', '主病', { role: 'primary_disease', choices: [{ choiceKey: 'diabetes', label: '糖尿病' }, { choiceKey: 'hypertension', label: '高血圧症' }] }),
      f('weight', 'value', '体重', { unitText: 'kg', valueOrigin: 'preinterview', measurementItemId: items.find((i) => i.standardKind === 'body_weight')!.itemId }),
      f('hba1c', 'value', 'HbA1c', { unitText: '%', valueOrigin: 'lab', labItems: [{ sourceId: labSourceId, itemCode: 'HBA1C' }] }),
      f('goal', 'text', '達成の目標', { role: 'goal', required: true }),
      f('behavior_goal', 'text', '行動の目標', { role: 'behavior_goal' }),
      f('achievement', 'text', '達成の状況', { role: 'achievement' }),
      ...extra,
      f('physician', 'physician', '医師'),
    ],
  })
  return { templateId: String(made.templateId), name }
}
/** 前回の計画（確定した第1版）。版の ID も返す。 */
export async function finalizedPlan(doctor: Page, v: Visit, t: Template, goal: string, behavior: string, extra: Json[] = []): Promise<{ documentId: string; versionId: string }> {
  const { documentId, revision } = (await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/documents`, { requestId: crypto.randomUUID(), patientId: v.patientId, templateId: t.templateId })) as { documentId: string; revision: number }
  const numbers = { ...own(v), versionNumber: 1, attemptNumber: 1 }
  const text = (fieldKey: string, words: string) => ({ fieldKey, text: words })
  const empty = (fieldKey: string) => ({ fieldKey, value: null, valueDate: null, source: null })
  const saved = await apiOk(doctor, 'PUT', `/api/documents/${documentId}/draft`, {
    ...numbers, expectedRevision: revision, entryDate: isoToday(), planRound: { kind: 'initial', number: null }, correctionReason: null,
    fields: [{ fieldKey: 'main_disease', selected: [] }, empty('weight'), empty('hba1c'), text('goal', goal), text('behavior_goal', behavior), text('achievement', ''), ...extra],
  })
  const done = await apiOk(doctor, 'POST', `/api/documents/${documentId}/finalize`, { ...numbers, requestId: crypto.randomUUID(), expectedRevision: saved.revision, acknowledged: [] })
  return { documentId, versionId: String(done.versionId) }
}
