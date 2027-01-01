// #1598（REQ-326、HZ-110。docs/specs/visit-flow.md 14.6.1・nutrition-records.md 15.11）の開発担当の通し試験：選ぶ欄が最も多いとき（診察の記録の訂正で6つ、栄養指導の訂正で7つ。形は2つの値しかなく、確定した版では必ず入っているので、元と両方の画面の3つが違うことはない）の
// 画面の収まり（CF-V4）と、選び終えた後・文を消した後のフォーカスと続けての押し（CF-V10）。受入の通し試験は draft-merge.e2e.ts。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e draft-merge-layout
import type { Page } from '@playwright/test'
import { choose, resumeOf } from './support/draftMerge.ts'
import { layoutSettled } from './support/layout.ts'
import { acceptedRequest, apiOk, button, correctionDraft, field, finalizedRecord, formRadio, minutesField, openByNav, openExam, own, physicianRecord, prepareLongPatient, sameDay, short, soap, staffPage, startExamination, timeField, type Json } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause } from './support/visible.ts'

const sizes = [{ width: 1366, height: 660 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }]
const draftUrl = /\/api\/(nutrition-)?records\/[^/]+\/draft$/
const minute = (at: string, by: number) => new Date(Date.parse(at) + by * 60_000)
const clock = (at: Date) => new Date(at.getTime() + 9 * 3_600_000).toISOString().slice(11, 16)
const letters = [['S', 'この画面の訴え'], ['O', 'この画面の所見'], ['A', 'この画面の評価'], ['P', 'この画面の計画']] as const

/** 保存を止めている間に書き、書き終えてから送る（途中の自動の保存で、重なりが分かれない）。 */
async function writeHeld(page: Page, write: () => Promise<void>): Promise<void> {
  let release: () => void = () => undefined
  const held = new Promise<void>((resolve) => (release = resolve))
  await page.route(draftUrl, async (route) => {
    await held
    await route.continue()
  })
  await write()
  release()
  await expect(resumeOf(page)).toBeVisible({ timeout: 15_000 })
  await page.unroute(draftUrl)
  await layoutSettled(page)
}
/** 見出しの行が1段で、ボタンと「選んでいない欄」の文の全体が見えている。 */
async function headFits(page: Page, words: string | null): Promise<void> {
  await layoutSettled(page)
  expect.soft(await hiddenBecause(resumeOf(page)), `［選んだ内容で書き続ける］（${words ?? '全部選んだ'}）`).toBeNull()
  if (words === null) return expect(page.getByText(/^選んでいない欄：/)).toHaveCount(0)
  const note = page.getByText(words, { exact: true })
  expect.soft(await hiddenBecause(note), words).toBeNull()
  const [a, b] = [(await note.boundingBox())!, (await resumeOf(page).boundingBox())!]
  expect.soft(Math.abs(a.y + a.height / 2 - (b.y + b.height / 2)), `${words}：ボタンと同じ段にある`).toBeLessThanOrEqual(4)
}
const shot = (page: Page, name: string) => page.screenshot({ path: test.info().outputPath(`${name}.png`) })
const focusNotBody = async (page: Page, when: string) => expect.poll(() => page.evaluate(() => document.activeElement === null || document.activeElement === document.body), { message: `${when}：フォーカスが body`, timeout: 2_000 }).toBe(false)

for (const size of sizes) {
  test(`CF-V4・CF-V10（診察の記録の訂正。6つ。${size.width}×${size.height}・最も長い氏名）：1つずつ選ぶ間も見出しの行が1段に収まり、［選んだ内容で書き続ける］を Enter で続けて押しても S に空の行が入らない。選ばなかった文を消した後もフォーカスが残る`, async ({ browser, page: timer }) => {
    await sameDay(timer, 180_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareLongPatient(clerk.page)
    await clerk.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    await page.setViewportSize(size)
    await startExamination(page, visit)
    await physicianRecord(page, visit, soap('前'))
    const records = () => apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)
    const first = ((await records()).finalizedVersions as Json[])[0]!
    await apiOk(page, 'POST', `/api/records/${String(first.recordId)}/corrections`, { requestId: crypto.randomUUID(), ...own(visit), baseVersionId: first.versionId })
    await openExam(page, visit)
    await expect(field(page, 'S')).toHaveValue('前の訴え')
    const now = ((await records()).myDrafts as Json[])[0]!
    await apiOk(page, 'PUT', `/api/records/${String(now.recordId)}/draft`, {
      ...own(visit), versionNumber: now.versionNumber, attemptNumber: now.attemptNumber, expectedRevision: now.revision, clinicalAt: minute(String(now.clinicalAt), -1).toISOString(), ...soap('別の画面'), correctionReason: '別の画面の理由',
    })
    const pane = page.getByRole('region', { name: '記録（SOAP）' })
    await writeHeld(page, async () => {
      await pane.getByRole('button', { name: '直す', exact: true }).click()
      await pane.getByLabel('時刻', { exact: true }).fill(clock(minute(String(now.clinicalAt), -2)))
      for (const [letter, text] of letters) await field(page, letter).fill(text)
      await page.getByLabel(/^訂正の理由/).fill('この画面の理由')
    })
    await headFits(page, '選んでいない欄：6つ')
    await shot(page, `exam-choose-${size.height}`)
    const labels = ['S（患者の訴え）', 'O（診察・検査で分かったこと）', 'A（評価）', 'P（計画）', '診療の日時', '訂正の理由']
    const left = ['選んでいない欄：5つ', '選んでいない欄：4つ', '選んでいない欄：P・日時・理由', '選んでいない欄：日時・理由', '選んでいない欄：訂正の理由', null]
    for (const [i, label] of labels.entries()) {
      await choose(page, label, i % 2 === 0 ? 'mine' : 'other')
      await headFits(page, left[i]!)
    }
    await shot(page, `exam-chosen-${size.height}`)
    await resumeOf(page).focus()
    await page.keyboard.press('Enter')
    await expect(field(page, 'S')).toBeFocused()
    await page.keyboard.press('Enter')
    await page.keyboard.press('Enter')
    expect(await field(page, 'S').inputValue()).toBe('この画面の訴え')
    await expect(async () => {
      expect(((await records()).myDrafts as Json[])[0]).toMatchObject({ subjective: 'この画面の訴え', objective: '別の画面の所見', assessment: 'この画面の評価', plan: '別の画面の計画', correctionReason: '別の画面の理由' })
    }).toPass({ timeout: 15_000 })
    await layoutSettled(page)
    await shot(page, `exam-kept-${size.height}`)
    for (let rest = await button(page, '選ばなかった文を消す').count(); rest > 0; rest--) {
      await button(page, '選ばなかった文を消す').first().click()
      await page.getByRole('dialog').getByRole('button', { name: '文を消す' }).click()
      await expect(button(page, '選ばなかった文を消す')).toHaveCount(rest - 1)
      await focusNotBody(page, '選ばなかった文を消した後')
    }
    await close()
  })

  test(`CF-V4・CF-V10（栄養指導の記録の訂正。7つ。${size.width}×${size.height}・最も長い氏名）：1つずつ選ぶ間も見出しの行が1段に収まり、［選んだ内容で書き続ける］を続けて2回押しても［テンプレート］に当たらない。選ばなかった文を消した後もフォーカスが残る`, async ({ browser, page: timer }) => {
    await sameDay(timer, 180_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareLongPatient(clerk.page)
    await clerk.close()
    const doctor = await staffPage(browser, 'dev-doctor')
    const { page, close } = await staffPage(browser, 'dev-dietitian')
    await page.setViewportSize(size)
    await startExamination(doctor.page, visit)
    const request = await acceptedRequest(doctor.page, page, visit, short('架空'))
    await doctor.close()
    const base = await finalizedRecord(page, visit, request.id, soap('前'))
    const d = await correctionDraft(page, visit, base, soap('前'), '前の理由')
    await openByNav(page, visit)
    await expect(field(page, 'S')).toHaveValue('前の訴え')
    const draft = async () => ((await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/nutrition-records`)).myDrafts as Json[])[0]!
    const now = await draft()
    await apiOk(page, 'PUT', `/api/nutrition-records/${d.recordId}/draft`, {
      ...own(visit), versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, expectedRevision: d.revision, ...soap('別の画面'), clinicalAt: minute(String(now.clinicalAt), -1).toISOString(), guidanceMinutes: 45, guidanceForm: 'group', correctionReason: '別の画面の理由',
    })
    await writeHeld(page, async () => {
      await timeField(page).fill(clock(minute(String(now.clinicalAt), -2)))
      await minutesField(page).fill('20')
      for (const [letter, text] of letters) await field(page, letter).fill(text)
      await page.getByLabel(/^訂正の理由/).fill('この画面の理由')
      await formRadio(page, '集団').check()
      await formRadio(page, '個別').check()
    })
    await headFits(page, '選んでいない欄：7つ')
    await shot(page, `nutrition-choose-${size.height}`)
    const labels = ['S（患者の訴え）', 'O（食事・体重・検査で分かったこと）', 'A（評価）', 'P（計画）', '指導を始めた時刻', '時間', '訂正の理由']
    for (const [i, label] of labels.entries()) {
      await choose(page, label, i % 2 === 0 ? 'mine' : 'other')
      await headFits(page, [6, 5, 4].includes(6 - i) ? `選んでいない欄：${6 - i}つ` : i === 6 ? null : (await page.getByText(/^選んでいない欄：/).textContent())!)
    }
    const at = (await resumeOf(page).boundingBox())!
    const point = [at.x + at.width / 2, at.y + at.height / 2] as const
    await page.mouse.click(...point)
    await page.waitForTimeout(150)
    await page.mouse.click(...point)
    await expect(async () => {
      expect(await draft()).toMatchObject({ subjective: 'この画面の訴え', objective: '別の画面の所見', plan: '別の画面の計画', guidanceForm: 'group' })
    }).toPass({ timeout: 15_000 })
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await focusNotBody(page, '選んだ後')
    await layoutSettled(page)
    await shot(page, `nutrition-kept-${size.height}`)
    for (let rest = await button(page, '選ばなかった文を消す').count(); rest > 0; rest--) {
      await button(page, '選ばなかった文を消す').first().click()
      await page.getByRole('dialog').getByRole('button', { name: '文を消す' }).click()
      await expect(button(page, '選ばなかった文を消す')).toHaveCount(rest - 1)
      await focusNotBody(page, '選ばなかった文を消した後')
    }
    await close()
  })
}
