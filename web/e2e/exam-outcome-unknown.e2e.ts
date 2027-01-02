// #1521（リスクA）の受入テスト（実装前。テスト担当）の通し試験：診察の記録の確定が、結果の分からない失敗で終わったときと、保存の衝突が続けて2回起きたとき。
// 画面の試験（web/src/records/examOutcomeUnknown.acceptance.test.tsx）で見られないものだけを見る：
//   本物のサーバーで、終わっていた確定を確かめ直しても確定した記録が1件のままであること、知らせの文とボタンが面の中に一緒に見えること、本物のブラウザのフォーカスの行き先。
// 結果の分からない失敗は、確定の要求を本物のサーバーに届けた後に、応答だけを 500 に替えて起こす。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e exam-outcome-unknown
import type { Browser, Page } from '@playwright/test'
import { choose, resumeOf } from './support/draftMerge.ts'
import { layoutSettled } from './support/layout.ts'
import { apiOk, button, field, openExam, own, prepareVisit, sameDay, staffPage, startExamination, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

type DraftRow = { recordId: string; versionNumber: number; attemptNumber: number; revision: number; clinicalAt: string; subjective: string; objective: string; assessment: string; plan: string }
const recordsOf = async (page: Page, v: Visit) => (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)) as unknown as { myDrafts: DraftRow[]; finalizedVersions: Json[] }
const pane = (page: Page) => page.getByRole('region', { name: '記録（SOAP）' })
const state = (page: Page) => page.locator('footer .save-state')
const saved = /^保存しました（\d\d:\d\d）$/
const draftUrl = '**/api/records/*/draft'
const finalizeUrl = '**/api/records/*/finalize'
/** 別の画面（同じ医師）が、下書きの評価を書き換えて保存する。 */
const otherScreen = async (page: Page, v: Visit, assessment: string) => {
  const d = (await recordsOf(page, v)).myDrafts[0]!
  await apiOk(page, 'PUT', `/api/records/${d.recordId}/draft`, {
    ...own(v), versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, expectedRevision: d.revision, clinicalAt: d.clinicalAt, subjective: d.subjective, objective: d.objective, assessment, plan: d.plan,
  })
}
/** 記録の面（と、それを包む送れる区画）を一番下まで送る。知らせは4欄の上に出るので、送らないと見えない所から始める。 */
const scrollToEnd = (page: Page) =>
  pane(page).evaluate((el) => {
    const scrolls = (e: Element) => /auto|scroll/.test(getComputedStyle(e).overflowY) && e.tagName !== 'TEXTAREA'
    for (const e of [el, ...el.querySelectorAll('*')]) if (scrolls(e)) e.scrollTop = e.scrollHeight
    for (let e = el.parentElement; e !== null; e = e.parentElement) if (scrolls(e)) e.scrollTop = e.scrollHeight
  })
const lines = (name: string) => Array.from({ length: 12 }, (_, i) => `架空の${name}の${i + 1}行目`).join('\n')

/** 架空の患者の診察を始め、4欄に長い文（面が送られる長さ）を書いて保存したところまで進める。 */
async function openWithLongDraft(browser: Browser, size: { width: number; height: number }) {
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 長名前冬左衛門尉子', '1958-03-14', uniqueKana(9))
  await clerk.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await startExamination(page, visit)
  await page.setViewportSize(size)
  await openExam(page, visit)
  const save = button(page, '下書きを保存する')
  for (const [letter, name] of [['S', '訴え'], ['O', '所見'], ['A', '評価'], ['P', '計画']] as const) await field(page, letter).fill(lines(name))
  // 欄を離れると保存する（ボタンを押すと、先に保存が済んで押せないことがある）
  await save.focus()
  await expect(async () => {
    expect((await recordsOf(page, visit)).myDrafts[0]).toMatchObject({ subjective: lines('訴え'), objective: lines('所見'), assessment: lines('評価'), plan: lines('計画') })
  }).toPass({ timeout: 15_000 })
  await expect(state(page)).toHaveText(saved)
  return { page, close, visit, save }
}

for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
  test(`#1521（${size.width}×${size.height}）：同じ欄での重なりが続けて2回起きた。面を下まで送っていても、2回とも知らせの文の全体が面の中に見え、フォーカスは body でなく知らせにある`, async ({ browser, page: timer }) => {
    await sameDay(timer, 180_000)
    const { page, close, visit, save } = await openWithLongDraft(browser, size)
    const text = /この下書きは、別の画面であなたが\d\d:\d\dに保存しています。この画面の入力は、まだ保存されていません。/ // 部品は空白を除いて比べる
    const A = 'A（評価）'
    const most = 4 // この画面の文は13行で、660 の高さの面に一度に入るのは5行：開いた時点で1行も見えていない2回目は、3回の押しで終わりまで送られ、4回目で選べる
    const seen = async (which: string) => {
      await expect(resumeOf(page)).toBeVisible({ timeout: 15_000 })
      await layoutSettled(page)
      expect(await unseen(pane(page), text), `${which}の知らせの文`).toBeNull()
      await expect(page.locator(':focus'), `${which}のフォーカス`).toContainText('この画面の入力は、まだ保存されていません')
    }
    await otherScreen(page, visit, '別の画面の評価')
    await field(page, 'A').fill(`${lines('評価')}\nこの画面の続き`)
    await save.focus()
    await seen('1回目')

    await otherScreen(page, visit, '別の画面の評価2')
    // 選んだ後の保存を止めておき、面を下まで送ってから、2回目の衝突の答えを届ける
    let release: () => void = () => undefined
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route(draftUrl, async (route) => {
      await held
      await route.continue()
    })
    const sent = page.waitForRequest((r) => r.method() === 'PUT' && r.url().endsWith('/draft'))
    await choose(page, A, 'mine', most)
    await resumeOf(page).click()
    await sent
    await scrollToEnd(page)
    release()
    await seen('2回目')
    await page.unroute(draftUrl)
    await page.waitForTimeout(1200) // 2回目の知らせが出た直後の、続けての押しを受けない間（1秒）を過ぎる
    await choose(page, A, 'mine', most)
    await resumeOf(page).click()
    await expect(state(page)).toHaveText(saved, { timeout: 15_000 })
    expect((await recordsOf(page, visit)).myDrafts[0]).toMatchObject({ assessment: `${lines('評価')}\nこの画面の続き`, plan: lines('計画') })
    await close()
  })

  test(`#1521 受入条件1・3（${size.width}×${size.height}）：確定がサーバーで終わり、応答だけ 500。窓は「確定できませんでした」と言わず、${size.height === 660 ? '［やめる］' : 'Esc'} で閉じた直後に、知らせの文の全体と［確定されたか確かめる］が一緒に見えてフォーカスはそのボタンにあり、確かめ直すと確定した記録は1件のまま`, async ({ browser, page: timer }) => {
    await sameDay(timer, 180_000)
    const { page, close, visit } = await openWithLongDraft(browser, size)
    const written = (await recordsOf(page, visit)).myDrafts[0]!
    const requests: unknown[] = []
    page.on('request', (r) => {
      if (r.method() === 'POST' && r.url().endsWith('/finalize')) requests.push(r.postDataJSON())
    })
    await page.route(
      finalizeUrl,
      async (route) => {
        await route.fetch()
        await route.fulfill({ status: 500, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:internal-error', title: 'x', status: 500 }) })
      },
      { times: 1 },
    )
    const check = '確定されたか確かめる'
    const dialog = page.getByRole('dialog', { name: '記録を確定する' })
    await scrollToEnd(page)
    await button(page, '内容を確かめて確定する').click()
    await dialog.getByRole('button', { name: '確定する', exact: true }).click()
    await expect(dialog.getByText(/確定できたかどうか確かめられませんでした。/)).toBeVisible()
    await expect(page.getByText(/確定できませんでした/)).toHaveCount(0)
    await layoutSettled(page)
    expect(await hiddenBecause(button(dialog, check)), `窓の［${check}］`).toBeNull()

    if (size.height === 660) await button(dialog, 'やめる').click()
    else await page.keyboard.press('Escape')
    await expect(page.getByRole('dialog')).toHaveCount(0)
    const text = '確定できたかどうか分かっていません。［確定されたか確かめる］を押してください。'
    await expect(pane(page).getByText(text)).toBeVisible()
    await layoutSettled(page)
    expect(await unseen(pane(page), text), '知らせの文').toBeNull()
    const again = button(pane(page), check)
    expect(await hiddenBecause(again), `知らせの［${check}］`).toBeNull()
    await expect(again).toBeFocused()
    await expect(page.getByText(/確定できませんでした/)).toHaveCount(0)
    expect((await recordsOf(page, visit)).finalizedVersions, 'サーバーでは確定し終わっている').toHaveLength(1)

    // 面のボタンは、そのまま送り直しても、窓を開いて窓のボタンで送り直してもよい
    await again.click()
    const done = page.getByText(/確定しました（\d\d:\d\d）/).first()
    await expect(done.or(button(dialog, check)).first()).toBeVisible()
    if (await dialog.isVisible()) await button(dialog, check).click()
    await expect(done).toBeVisible()
    await expect(page.getByText(text)).toHaveCount(0)

    const after = await recordsOf(page, visit)
    expect(after.myDrafts, '下書きは残らない').toHaveLength(0)
    expect(after.finalizedVersions, '確定した記録は1件のまま').toHaveLength(1)
    expect(after.finalizedVersions[0]).toMatchObject({ subjective: written.subjective, objective: written.objective, assessment: written.assessment, plan: written.plan })
    expect(requests, '最初の確定と、確かめ直し').toHaveLength(2)
    expect(requests[1], '同じ番号・同じ版で確かめ直す').toEqual(requests[0])
    await close()
  })
}
