// 文書の一覧と窓口（DO）の通し試験の部品（documents-counter.e2e.ts から中身を変えずに移した。写しの窓の documents-copy.e2e.ts と共用。#550）。架空の患者・値だけを使う。
import type { Browser, Locator, Page } from '@playwright/test'
import { addTemplate, finalizedPlan, isoToday, sourceIds, type Template } from './documents.ts'
import { apiOk, button, nav, openPatient, own, startExamination, staffPage, suffix, type Json, type Visit } from './nutrition.ts'
import { expect } from './test.ts'
import { hiddenBecause } from './visibleInWindow.ts'

export const SIZES = [{ width: 1366, height: 768 }, { width: 1366, height: 660 }] as const
export const squeeze = (t: string | null) => (t ?? '').replace(/\s/g, '')
/** 項目ごとに、全部が送らずに見えること。 */
export async function expectSeen(at: string, items: [string, Locator][]): Promise<void> {
  for (const [name, target] of items) {
    await expect(target.first(), `${at}${name} がない`).toBeVisible()
    expect.soft(await hiddenBecause(target.first()), `${at}${name} の全部が見えない`).toBeNull()
  }
}

export const place = (page: Page) => button(nav(page), /^文書/)
export const list = (page: Page) => page.getByRole('region', { name: 'この患者の文書' })
export const detail = (page: Page) => page.getByRole('region', { name: '選んだ文書' })

export const countPrints = (page: Page) =>
  page.addInitScript(() => {
    const w = window as unknown as { zeroPrints: number }
    w.zeroPrints = 0
    window.print = () => {
      w.zeroPrints += 1
    }
  })
export const prints = (page: Page) => page.evaluate(() => (window as unknown as { zeroPrints: number }).zeroPrints)
export const closePrint = (page: Page) => page.evaluate(() => window.dispatchEvent(new Event('afterprint')))
/** 今の表示（画面・印刷）で見えている文字。 */
export const seen = async (page: Page) => squeeze(await page.evaluate(() => document.body.innerText))

/** 様式を1つ足し、医師が受付の診察を始め、療養計画書を1つ確定したところまで。 */
export async function finalized(browser: Browser, make: (clerk: Page) => Promise<Visit>, goal: string, behavior = '架空の行動の目標'): Promise<{ v: Visit; doctor: Awaited<ReturnType<typeof staffPage>>; template: Template; documentId: string; versionId: string }> {
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  const code = `C${suffix()}`
  await apiOk(admin.page, 'POST', '/api/admin/lab-result-sources', { code, name: `架空検査センター ${code}`, format: 'zero-fictional-v1', active: true })
  const template = await addTemplate(admin.page, (await sourceIds(admin.page))[0]!)
  const v = await make(clerk.page)
  await admin.close()
  await clerk.close()
  await startExamination(doctor.page, v)
  return { v, doctor, template, ...(await finalizedPlan(doctor.page, v, template, goal, behavior)) }
}
export async function openCounter(page: Page, v: Visit): Promise<void> {
  await openPatient(page, v)
  await place(page).click()
  await expect(list(page)).toBeVisible()
}
/** 医師が訂正の第2版を確定したところまで（API）。weight なら、予診の体重を候補から差し込む。 */
export async function secondVersion(doctor: Page, v: Visit, documentId: string, baseVersionId: string, goal = '架空の直した目標', weight = false): Promise<string> {
  const started = await apiOk(doctor, 'POST', `/api/documents/${documentId}/corrections`, { ...own(v), requestId: crypto.randomUUID(), baseVersionId })
  const numbers = { ...own(v), versionNumber: started.versionNumber, attemptNumber: started.attemptNumber }
  const empty = (fieldKey: string) => ({ fieldKey, value: null, valueDate: null, source: null })
  const source = async () => {
    const { fields } = (await apiOk(doctor, 'GET', `/api/documents/${documentId}/source-candidates?patientId=${v.patientId}&encounterId=${v.encounterId}`)) as { fields: { fieldKey: string; candidates: Json[] }[] }
    const { sourceKind, sourceId, source2Id } = fields.find((f) => f.fieldKey === 'weight')!.candidates[0]!
    return { sourceKind, sourceId, source2Id }
  }
  const saved = await apiOk(doctor, 'PUT', `/api/documents/${documentId}/draft`, {
    ...numbers, expectedRevision: started.revision, entryDate: isoToday(), planRound: { kind: 'initial', number: null }, correctionReason: '架空の書き誤り',
    fields: [{ fieldKey: 'main_disease', selected: [] }, { ...empty('weight'), source: weight ? await source() : null }, empty('hba1c'), { fieldKey: 'goal', text: goal }, { fieldKey: 'behavior_goal', text: '' }, { fieldKey: 'achievement', text: '架空の最後の欄' }],
  })
  return String((await apiOk(doctor, 'POST', `/api/documents/${documentId}/finalize`, { ...numbers, requestId: crypto.randomUUID(), expectedRevision: saved.revision, acknowledged: [] })).versionId)
}
/** 窓の患者の枠の項目（V-47。氏名・患者ID・生年月日と年齢）。紙の中身にも同じ値が出るので、枠の中だけを見る。birth は「1958/03/14」の形。 */
export const patientOf = (dialog: Locator, name: string, number: string, birth: string): [string, Locator][] => {
  const frame = dialog.locator('[data-part="dialog-patient"]')
  return [['患者の氏名', frame.getByText(name)], ['患者番号', frame.getByText(number)], ['生年月日と年齢', frame.getByText(new RegExp(`^${birth}（満\\d+歳）$`))]]
}
/** prepareLongPatient の患者の生年月日。 */
export const LONG_BIRTH = '1958/03/14'
export const buttonsOf = (dialog: Locator, cancel: RegExp, action: string): [string, Locator][] => [['やめる側のボタン', dialog.getByRole('button', { name: cancel })], [`［${action}］`, button(dialog, action)]]
