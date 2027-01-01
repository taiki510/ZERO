// #1598（リスクA。REQ-326、HZ-110）の受入テスト（実装前。テスト担当）の通し試験：診察の記録の下書きが、別の画面の保存と重なったとき。設計：docs/specs/visit-flow.md 14.6.1 の確かめの表。
//   CF-V1：同じ医師が2つのタブで同じ受付を開き、片方の A の直しが、もう片方の P の保存で消えない。サーバーの下書きを読み直して照らす。
//   CF-V3：A の違う文が左右とも20行。終わりまで画面に出るまで選べない（1366×660・1366×768。マウスと Enter）。CF-V4 のうち、この場面で［選んだ内容で書き続ける］が見えていること。
//   CF-V15 のうち、1366×660・最も長い氏名の確定の窓：選ばなかった文の注意まで送って読め、2つのボタンが、開いた直後・送った後・結果が分からない間のどれでも見える。
// 画面の試験（web/src/records/draftMerge*.acceptance.test.tsx）では、大きさがなく確かめられないことだけを置く。架空の患者だけを使う（カナは毎回ちがう値）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e draft-merge
import type { Locator, Page } from '@playwright/test'
import { layoutSettled } from './support/layout.ts'
import { apiOk, button, openExam, own, physicianDraft, prepareLongPatient, sameDay, soap, staffPage, startExamination, type Soap, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

type Row = Soap & { recordId: string; revision: number; versionNumber: number; attemptNumber: number; clinicalAt: string }
const A = 'A（評価）'
const pane = (page: Page) => page.getByRole('region', { name: '記録（SOAP）' })
const box = (page: Page, letter: 'S' | 'O' | 'A' | 'P') => pane(page).getByRole('textbox', { name: new RegExp(`^${letter}（`) })
/** サーバーに残っている自分の下書き。 */
async function saved(page: Page, v: Visit): Promise<Row> {
  const drafts = (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)).myDrafts as Row[]
  expect(drafts).toHaveLength(1)
  return drafts[0]!
}
const four = ({ subjective, objective, assessment, plan }: Soap): Soap => ({ subjective, objective, assessment, plan })
/** 別の画面の保存（API で、読み直した revision に当てて送る）。 */
async function otherSaves(page: Page, v: Visit, over: Partial<Soap>): Promise<void> {
  const d = await saved(page, v)
  await apiOk(page, 'PUT', `/api/records/${d.recordId}/draft`, { ...own(v), versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, expectedRevision: d.revision, clinicalAt: d.clinicalAt, ...four(d), ...over })
}
/** 氏名が最も長い患者の受付で、医師が下書きを保存して診察画面を開いたところ。 */
async function ready(browser: Parameters<typeof staffPage>[0], timer: Page, size: { width: number; height: number }) {
  await sameDay(timer, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareLongPatient(clerk.page)
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  await doctor.page.setViewportSize(size)
  await startExamination(doctor.page, visit)
  await physicianDraft(doctor.page, visit, soap('前'))
  await openExam(doctor.page, visit)
  await expect(box(doctor.page, 'S')).toHaveValue('前の訴え')
  return { visit, ...doctor }
}
const choice = (page: Page) => page.getByRole('group', { name: `${A}：両方で変わった欄` })
const pickButtons = (page: Page) => choice(page).locator('button[aria-pressed]')
const resume = (page: Page) => button(page, '選んだ内容で書き続ける')

test('REQ-326・HZ-110・CF-V1（1366×768。2つのタブ。A と P の組だけ。ほかの欄は画面の試験）：片方のタブで直した A が、もう片方で P だけを書いた保存の後も、サーバーの下書きと画面に残る。逆の向きでも残る', async ({ browser, page: timer }) => {
  const { visit, page, close } = await ready(browser, timer, { width: 1366, height: 768 })
  const other = await page.context().newPage()
  await other.goto('/')
  await openExam(other, visit)
  await expect(box(other, 'A')).toHaveValue('前の評価')

  await box(other, 'A').fill('もう片方のタブで直した評価')
  await button(other, '下書きを保存する').click()
  await expect.poll(async () => (await saved(other, visit)).assessment).toBe('もう片方のタブで直した評価')

  await box(page, 'P').fill('このタブで書いた計画')
  await button(page, '下書きを保存する').click()
  const merged = { ...soap('前'), assessment: 'もう片方のタブで直した評価', plan: 'このタブで書いた計画' }
  await expect.poll(async () => four(await saved(page, visit))).toEqual(merged)
  await expect(box(page, 'A')).toHaveValue(merged.assessment)
  await expect(box(page, 'P')).toHaveValue(merged.plan)
  await expect(page.getByText(/に保存した内容を取り込みました：A（評価）。/)).toBeVisible()

  // 先のタブは、古い revision のまま S を書く（自動の保存）。このタブの P が消えない
  await box(other, 'S').fill('もう片方のタブで書いた訴え')
  await expect.poll(async () => four(await saved(page, visit)), { timeout: 15_000 }).toEqual({ ...merged, subjective: 'もう片方のタブで書いた訴え' })
  await expect(box(other, 'P')).toHaveValue(merged.plan)
  await close()
})

const lines = (side: '左' | '右') => Array.from({ length: 20 }, (_, i) => `${side}の${String(i + 1).padStart(2, '0')}番目の評価。`)
for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
  test(`REQ-326・HZ-110・CF-V3（${size.width}×${size.height}。診察の記録の A、左右20行ずつ、最も長い氏名）：違う文が終わりまで画面に出るまで、マウスでも Enter でも選べず、見えていない文まで送って知らせる。［選んだ内容で書き続ける］は、選ぶまで押せず、ずっと見えている`, async ({ browser, page: timer }) => {
    const { visit, page, close } = await ready(browser, timer, size)
    await otherSaves(page, visit, { assessment: lines('左').join('\n') })
    await box(page, 'A').fill(lines('右').join('\n'))
    await expect(choice(page)).toBeVisible({ timeout: 15_000 })
    await layoutSettled(page)

    const seen = new Set<string>()
    const look = async () => {
      await layoutSettled(page)
      for (const line of [...lines('左'), ...lines('右')]) if (!seen.has(line) && (await unseen(pane(page), line)) === null) seen.add(line)
      expect.soft(await hiddenBecause(resume(page)), '［選んだ内容で書き続ける］').toBeNull()
    }
    const pressed = () => pickButtons(page).evaluateAll((all) => all.map((b) => b.getAttribute('aria-pressed')))
    await look()
    expect(seen.size, '場面：開いた直後には、終わりまで見えていない').toBeLessThan(40)
    await expect(pickButtons(page)).toHaveCount(2)
    let refused = 0
    for (let i = 0; i < 12 && !(await pressed()).includes('true'); i++) {
      const all = seen.size === 40
      const target = pickButtons(page).nth(i % 2)
      if (i % 2 === 0) await target.click()
      else {
        await target.focus()
        await page.keyboard.press('Enter')
      }
      if (all) break
      expect(await pressed(), `${seen.size} 行しか見ていないのに選べた`).toEqual(['false', 'false'])
      refused += 1
      await expect(page.getByText('まだ選んでいません。A（評価）の違うところに、まだ見ていない文があります。終わりまで見てから、もう一度押してください。')).toBeVisible()
      await expect(resume(page)).toBeDisabled()
      const before = seen.size
      await look()
      expect(seen.size, '押すと、見えていない文まで送られる').toBeGreaterThan(before)
    }
    expect(refused).toBeGreaterThan(0)
    expect(seen.size, '終わりまで見た').toBe(40)
    await expect.poll(async () => (await pressed()).filter((p) => p === 'true').length, { message: '終わりまで見たら選べる' }).toBe(1)
    const left = (await pressed())[0] === 'true'
    await expect(resume(page)).toBeEnabled()
    await resume(page).click()
    await expect.poll(async () => (await saved(page, visit)).assessment).toBe(lines(left ? '左' : '右').join('\n'))
    await close()
  })
}

test('CF-V15（1366×660・最も長い氏名・処方と検査と依頼がない受付。3行がすべて注意の状態は開発担当）：確定の窓で、選ばなかった文の注意まで送って読め、［やめる］［確定する］の全体が、開いた直後・送った後・結果が分からない間のどれでも見える', async ({ browser, page: timer }) => {
  const { visit, page, close } = await ready(browser, timer, { width: 1366, height: 660 })
  await otherSaves(page, visit, { assessment: '別の画面の評価。' })
  await box(page, 'A').fill('この画面の評価。')
  await expect(choice(page)).toBeVisible({ timeout: 15_000 })
  await pickButtons(page).nth(1).click()
  await resume(page).click()
  await expect.poll(async () => (await saved(page, visit)).assessment).toBe('この画面の評価。')
  await page.waitForTimeout(1200) // 続けての押しを受けない間（1秒）を過ぎる
  await button(page, '内容を確かめて確定する').click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await expect(dialog).toBeVisible()
  const fits = async (when: string, action: string) => {
    await layoutSettled(page)
    for (const name of ['やめる', action]) expect.soft(await hiddenBecause(button(dialog, name)), `${when}：［${name}］`).toBeNull()
    for (const words of [visit.name, visit.number]) expect.soft(await unseen(dialog, words), `${when}：「${words}」`).toBeNull()
  }
  await fits('開いた直後', '確定する')
  const warning: Locator = dialog.getByText(/選ばなかった文（別の画面で \d\d:\d\d に保存したもの）が残っています。写した文のほかは、この内容に入っていません。/).last()
  await warning.scrollIntoViewIfNeeded()
  await layoutSettled(page)
  expect(await unseen(dialog, /選ばなかった文（別の画面で\d\d:\d\dに保存したもの）が残っています。写した文のほかは、この内容に入っていません。/), '送った後の注意').toBeNull()
  await fits('注意まで送った後', '確定する')
  await page.route('**/api/records/*/finalize', (route) => route.abort('connectionreset'))
  await button(dialog, '確定する').click()
  await expect(button(dialog, '確定されたか確かめる')).toBeVisible()
  await fits('結果が分からない間', '確定されたか確かめる')
  await close()
})
