// #1508（リスクA）の画面の通し試験（開発担当）：保存・確定・検査の取消が断られた・結果が分からないときの知らせと、記録の衝突の見比べ。
// 画面の試験（web/src/records/examFailures.acceptance.test.tsx・web/src/labOrders/labOutcomeUnknown.acceptance.test.tsx）で見られないものだけを見る：
//   本物のブラウザの Enter の2回押しで欄に改行が入らないこと、サーバーに残った値、知らせが面の中に見えること（1366×660・1366×768）。
// 失敗は、要求を本物のサーバーに届けた後に、応答だけを 500 などに替えて起こす。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e exam-failure-notices
import type { Page, Route } from '@playwright/test'
import { snap } from './support/album.ts'
import { choiceOf, choose, resumeOf, sideOf } from './support/draftMerge.ts'
import { layoutSettled } from './support/layout.ts'
import { apiOk, button, field, main, openExam, orders, own, prepareVisit, recordBody, sameDay, staffPage, startExamination, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

type DraftRow = { recordId: string; versionNumber: number; attemptNumber: number; revision: number; clinicalAt: string; subjective: string; objective: string; assessment: string; plan: string; quotations: { itemName: string; value: string }[] }
const recordsOf = async (page: Page, v: Visit) => (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)) as unknown as { myDrafts: DraftRow[]; finalizedVersions: Json[] }
const draftOf = async (page: Page, v: Visit) => (await recordsOf(page, v)).myDrafts[0]!
const pane = (page: Page) => page.getByRole('region', { name: '記録（SOAP）' })
const state = (page: Page) => page.locator('footer .save-state')
const saved = /^保存しました（\d\d:\d\d）$/
const draftUrl = '**/api/records/*/draft'
/** 別の画面（同じ医師）の保存。 */
const otherScreen = async (page: Page, v: Visit, over: Partial<DraftRow>) => {
  const d = { ...(await draftOf(page, v)), ...over }
  const quotations = over.quotations === undefined ? {} : { quotations: over.quotations }
  await apiOk(page, 'PUT', `/api/records/${d.recordId}/draft`, {
    ...own(v), versionNumber: d.versionNumber, attemptNumber: d.attemptNumber, expectedRevision: d.revision, clinicalAt: d.clinicalAt, subjective: d.subjective, objective: d.objective, assessment: d.assessment, plan: d.plan, ...quotations,
  })
}
const problem = (status: number, type: string) => ({ status, contentType: 'application/problem+json', body: JSON.stringify({ type: `urn:zero:problem:${type}`, title: 'x', status }) })
/** サーバーでは終わらせてから、応答だけを 500 に替える。 */
const doneThen500 = async (route: Route) => {
  await route.fetch()
  await route.fulfill(problem(500, 'internal-error'))
}

for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]) {
  test(`#1508 受入条件2・3・7・8・9（${size.width}×${size.height}）：保存の失敗、日時と引用の違う衝突の見比べ、Enter の2回押しでの切り替え、確定の 403 の知らせが見え、サーバーに見せたとおりの値が残る`, async ({ browser, page: timer }) => {
    await sameDay(timer, 240_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareVisit(clerk.page, '架空 長名前春子左衛門尉子', '1958-03-14', uniqueKana(9))
    await clerk.close()
    const nurse = await staffPage(browser, 'dev-nurse')
    await recordBody(nurse.page, visit, { body_height: '158.2', body_weight: '64.2' })
    await nurse.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    await startExamination(page, visit)
    await page.setViewportSize(size)
    await openExam(page, visit)
    const save = button(page, '下書きを保存する')

    await test.step('保存が 500：保存できたか確かめられないこと・入力が残ること・押すボタンが、面の中に全部見える', async () => {
      await field(page, 'S').fill('架空の訴え')
      await save.click()
      await expect(state(page)).toHaveText(saved)
      await page.route(draftUrl, (route) => route.fulfill(problem(500, 'internal-error')))
      await field(page, 'A').fill('架空の評価')
      await save.click()
      const text = '保存できたか確かめられませんでした。入力は残っています。もう一度［下書きを保存する］を押してください。'
      await expect(pane(page).getByText(text)).toBeVisible()
      await layoutSettled(page)
      expect(await unseen(pane(page), text)).toBeNull()
      if (size.height === 768) await snap(page, 'save-500')
      await page.unroute(draftUrl)
      await save.click()
      await expect(state(page)).toHaveText(saved)
      await expect(pane(page).getByText(text)).toHaveCount(0)
    })

    await test.step('体重を引用し、O に文を書かない：確定の窓の O は「（文はありません。引用した値だけです）」', async () => {
      await main(page).getByRole('button', { name: /^O欄に引用\s体重/ }).click()
      await expect(pane(page).getByRole('group', { name: 'O欄に引用した値' }).getByRole('listitem')).toHaveCount(1)
      await button(page, '内容を確かめて確定する').click()
      const dialog = page.getByRole('dialog', { name: '記録を確定する' })
      await expect(dialog.getByText('（文はありません。引用した値だけです）')).toBeVisible()
      if (size.height === 768) await snap(page, 'confirm-only-quotes')
      await dialog.getByRole('button', { name: 'やめる' }).click()
    })

    const before = await draftOf(page, visit)
    const earlier = new Date(Date.parse(before.clinicalAt) - 60_000).toISOString()

    await test.step('別の画面が日時と S を直していた：S は残す文を選び、触っていない日時は取り込む。別の画面の文を選んで［選んだ内容で書き続ける］を Enter で続けて押しても、S に空の行が入らず、別の画面の内容が残る', async () => {
      await otherScreen(page, visit, { clinicalAt: earlier, subjective: '別の画面の訴え' })
      await field(page, 'S').fill('この画面の訴え')
      await save.click()
      await expect(resumeOf(page)).toBeVisible()
      await expect(pane(page).getByText('診療の日時は、別の画面の内容を取り込みます。')).toBeVisible()
      await layoutSettled(page)
      expect(await unseen(pane(page), 'この下書きは、別の画面であなたが')).toBeNull()
      if (size.height === 768) await snap(page, 'conflict')
      await choose(page, 'S（患者の訴え）', 'other')
      await resumeOf(page).focus()
      await page.keyboard.press('Enter')
      await expect(field(page, 'S')).toBeFocused()
      await page.keyboard.press('Enter')
      await page.keyboard.press('Enter')
      expect(await field(page, 'S').inputValue()).toBe('別の画面の訴え')
      // 書き始めたら、Enter は普通に改行になる
      await page.keyboard.press('End')
      await page.keyboard.type('と続き')
      await page.keyboard.press('Enter')
      await page.keyboard.type('次の行')
      expect(await field(page, 'S').inputValue()).toBe('別の画面の訴えと続き\n次の行')
      await save.click()
      await expect(state(page)).toHaveText(saved)
      expect(await draftOf(page, visit)).toMatchObject({ subjective: '別の画面の訴えと続き\n次の行', quotations: [{ itemName: '体重' }] })
      expect(Date.parse((await draftOf(page, visit)).clinicalAt)).toBe(Date.parse(earlier))
    })

    await test.step('もう一度重なったが、変わったのは別の画面が日時と A、この画面が P：選ばせずに両方を残す（#1598。前の［この画面の入力で保存する］は A を消していた）', async () => {
      await otherScreen(page, visit, { clinicalAt: before.clinicalAt, assessment: '別の画面の評価' })
      await field(page, 'P').fill('この画面の計画')
      await save.click()
      await expect(state(page)).toHaveText(saved)
      await expect(resumeOf(page)).toHaveCount(0)
      const after = await draftOf(page, visit)
      expect(after).toMatchObject({ assessment: '別の画面の評価', plan: 'この画面の計画', quotations: [{ itemName: '体重' }] })
      expect(Date.parse(after.clinicalAt)).toBe(Date.parse(before.clinicalAt))
    })

    await test.step('この画面で診療の時刻を書き換え、別の画面が引用を外して時刻も直していた：時刻だけを選び、引用は外れたまま（消えた引用を戻さない。HZ-182）。続けてもう一度重なっても、選んだ時刻と別の画面の A が残る', async () => {
      const typed = new Date(Date.parse(earlier) - 60_000)
      const time = new Date(typed.getTime() + 9 * 3_600_000).toISOString().slice(11, 16)
      await otherScreen(page, visit, { clinicalAt: new Date(typed.getTime() - 60_000).toISOString(), assessment: '別の画面の評価2', quotations: [] })
      await pane(page).getByRole('button', { name: '直す', exact: true }).click()
      await pane(page).getByLabel('時刻', { exact: true }).fill(time)
      await field(page, 'P').click() // 日時の欄を離れると保存する
      await expect(sideOf(page, '診療の日時', 'mine')).toBeVisible()
      await expect(choiceOf(page, '診療の日時')).toContainText(time)
      await expect(pane(page).getByText(/O の引用（外した 体重 64\.2/)).toBeVisible()
      await otherScreen(page, visit, { assessment: '別の画面の評価3' })
      await choose(page, '診療の日時', 'mine')
      await resumeOf(page).click()
      // 選んだ後の保存がもう一度重なるが、両方で変わった欄はないので、取り込んで保存し直す
      await expect(async () => {
        const after = await draftOf(page, visit)
        expect(after).toMatchObject({ assessment: '別の画面の評価3', quotations: [] })
        expect(Math.floor(Date.parse(after.clinicalAt) / 60_000)).toBe(Math.floor(typed.getTime() / 60_000))
      }).toPass({ timeout: 15_000 })
      await expect(state(page)).toHaveText(saved, { timeout: 15_000 })
      await expect(pane(page).getByText(/引用できませんでした/)).toHaveCount(0)
    })

    await test.step('確定が 403：確定していないことと権限がないことが、面の中に全部見え、入力はまた書ける', async () => {
      await page.waitForTimeout(1200) // 取り込みの知らせが出た直後の、続けての押しを受けない間（1秒）を過ぎる
      await page.route('**/api/records/*/finalize', (route) => route.fulfill(problem(403, 'forbidden')))
      await button(page, '内容を確かめて確定する').click()
      await page.getByRole('dialog', { name: '記録を確定する' }).getByRole('button', { name: '確定する', exact: true }).click()
      const text = '記録は確定していません。この操作をする権限がありません。'
      await expect(pane(page).getByText(text)).toBeVisible()
      await layoutSettled(page)
      expect(await unseen(pane(page), text)).toBeNull()
      await expect(page.locator(':focus')).toHaveCount(1)
      await expect(field(page, 'S')).toBeEditable()
      if (size.height === 768) await snap(page, 'finalize-403')
      expect((await recordsOf(page, visit)).finalizedVersions).toHaveLength(0)
    })
    await close()
  })
}

/** 名前の短い検査1つの指示と、名前の長い検査4つの指示（long のとき）を確定し、それぞれの先頭の検査の名前を返す。 */
async function finalizedLabs(page: Page, visit: Visit, long: boolean): Promise<string[]> {
  const all = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { code: string; releaseId: string; name: string }[]
  const tests = [...all].sort((x, y) => x.name.length - y.name.length)
  const sets = long ? [tests.slice(0, 1), tests.slice(-4)] : [tests.slice(0, 1)]
  for (const set of sets) {
    const lab = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: visit.patientId })
    const id = String(lab.labOrderId)
    const items = set.map((t, i) => ({ itemNo: i + 1, testReleaseId: t.releaseId, testCode: t.code }))
    const drafted = await apiOk(page, 'PUT', `/api/lab-orders/${id}/draft`, { ...own(visit), expectedRevision: lab.revision, timing: 'same_day', destination: 'outside', items })
    await apiOk(page, 'POST', `/api/lab-orders/${id}/finalize`, { requestId: crypto.randomUUID(), ...own(visit), expectedRevision: drafted.revision })
  }
  return sets.map((set) => set[0]!.name)
}

for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }]) {
  test(`#1508 受入条件1（${size.width}×${size.height}）：2件続けての取消・読み直し・作成が 500 のとき、今の操作の答えと、知らせが頼むボタンが、面の中に一緒に見える（UI-6-2・UI-6-9）`, async ({ browser, page: timer }) => {
    await sameDay(timer, 180_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareVisit(clerk.page, '架空 長名前秋左衛門尉子', '1961-10-04', uniqueKana(9))
    await clerk.close()
    const { page, close } = await staffPage(browser, 'dev-doctor')
    await startExamination(page, visit)
    const [first, second] = await finalizedLabs(page, visit, true)
    await page.setViewportSize(size)
    await openExam(page, visit)
    await orders(page).getByRole('tab', { name: /^検査（/ }).click()
    const panel = orders(page).getByRole('tabpanel')
    const cancelUrl = '**/api/lab-orders/*/cancel*'
    const listUrl = '**/api/encounters/*/lab-orders*'
    const fail = (route: Route) => route.fulfill(problem(500, 'internal-error'))
    const row = (name: string) => panel.getByRole('article', { name: /^確定した検査の指示/ }).filter({ hasText: name })
    /** 開いている取消の窓で送り、500 の後に［やめる］で閉じる。 */
    const sendAndLeave = async () => {
      const dialog = page.getByRole('dialog')
      await dialog.getByRole('radio').nth(1).check()
      await dialog.getByLabel(/取消の理由/).fill('架空の理由')
      await button(dialog, '取消にする').click()
      await expect(dialog.getByText(/取消できたか確かめられませんでした。/)).toBeVisible()
      await button(dialog, 'やめる').click()
    }
    /** 知らせの文の全部と、頼むボタンが、同時に面の中に見える。フォーカスは知らせの置き場。 */
    const seen = async (text: RegExp, name: string) => {
      const note = panel.locator('.notice, [data-kind]').filter({ hasText: text })
      await expect(note).toHaveCount(1)
      await layoutSettled(page)
      expect.soft(await unseen(panel, text), '知らせの文').toBeNull()
      expect.soft(await hiddenBecause(button(note, name)), `［${name}］`).toBeNull()
      await expect(page.locator(':focus').locator('.notice, [data-kind]').first()).toHaveText(text)
      return button(note, name)
    }

    await test.step('1件目は取消が終わっていて、2件目は終わっていない：見えるのは2件目の答えと［取消にする］。1件目の「取消されていました」は残らない', async () => {
      await page.route(cancelUrl, doneThen500)
      await button(row(first!), '取消にする').click()
      await sendAndLeave()
      await expect(panel.getByText(/は取消されていました/)).toBeVisible()
      await page.unroute(cancelUrl)
      await page.route(cancelUrl, fail)
      await button(row(second!), '取消にする').click()
      await sendAndLeave()
      await seen(/取消できたか確かめられませんでした。読み直したところ、まだ取消されていません。取消すときは、もう一度［取消にする］を押してください。/, '取消にする')
      await expect(panel.locator('.notice, [data-kind]').filter({ hasText: 'まだ取消されていません' })).toContainText(second!)
      await expect(panel.getByText(/は取消されていました/)).toHaveCount(0)
      if (size.height === 768) await snap(page, 'lab-cancel-second')
    })

    await test.step('読み直しも失敗：［読み直す］が見える。押すと、フォーカスは body に落ちず、読み直した答えの知らせへ', async () => {
      await button(panel.locator('.notice, [data-kind]').filter({ hasText: 'まだ取消されていません' }), '取消にする').click()
      await page.route(listUrl, fail)
      await sendAndLeave()
      const again = await seen(/取消できたか確かめられませんでした。［読み直す］を押してください。/, '読み直す')
      if (size.height === 768) await snap(page, 'lab-reload')
      await page.unroute(listUrl)
      await again.click()
      await seen(/まだ取消されていません。取消すときは、もう一度［取消にする］を押してください。/, '取消にする')
    })

    await test.step('取消の知らせが残っている間に、作成も分からない：作成の答えと［もう一度作る］が見える。押すと下書きが1件できる', async () => {
      await page.route(listUrl, (route) => (route.request().method() === 'POST' ? fail(route) : route.continue()))
      await button(panel, '新しい検査の指示を書く').click()
      const again = await seen(/作れたか確かめられませんでした。読み直した一覧に、新しい下書きはありません。作るときは［もう一度作る］を押してください（二重には作りません）。/, 'もう一度作る')
      if (size.height === 768) await snap(page, 'lab-create')
      await page.unroute(listUrl)
      await again.click()
      await expect(panel.getByRole('article', { name: /^検査の指示1\s下書き/ })).toHaveCount(1)
      await expect(panel.getByText(/作れたか確かめられませんでした/)).toHaveCount(0)
    })

    await test.step('知らせの［取消にする］から取消せる。フォーカスは完了の知らせへ', async () => {
      await page.unroute(cancelUrl)
      await button(panel.locator('.notice, [data-kind]').filter({ hasText: 'まだ取消されていません' }), '取消にする').click()
      const dialog = page.getByRole('dialog')
      await expect(dialog).toContainText(second!)
      await dialog.getByRole('radio').nth(1).check()
      await dialog.getByLabel(/取消の理由/).fill('架空の理由')
      await button(dialog, '取消にする').click()
      await expect(page.locator(':focus')).toContainText(/検査の指示を取消しました（\d\d:\d\d）/)
      await expect(row(second!)).toHaveCount(0)
    })
    await close()
  })
}

test('#1508 受入条件1（1366×768）：検査の指示の取消が、サーバーでは終わったのに 500 で返った。［やめる］で閉じると、取消されていたことを読み直して知らせ、知らせが面の中に見える', async ({ browser, page: timer }) => {
  await sameDay(timer, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const visit = await prepareVisit(clerk.page, '架空 秋子', '1961-10-04', uniqueKana(9))
  await clerk.close()
  const { page, close } = await staffPage(browser, 'dev-doctor')
  await startExamination(page, visit)
  await finalizedLabs(page, visit, false)

  await openExam(page, visit)
  await orders(page).getByRole('tab', { name: /^検査（/ }).click()
  const panel = orders(page).getByRole('tabpanel')
  await button(panel, '取消にする').click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('radio').nth(1).check()
  await dialog.getByLabel(/取消の理由/).fill('架空の理由')
  await page.route('**/api/lab-orders/*/cancel*', doneThen500)
  await button(dialog, '取消にする').click()
  await expect(dialog.getByText(/取消できたか確かめられませんでした。/)).toBeVisible()
  await snap(page, 'lab-cancel-unknown')
  await button(dialog, 'やめる').click()
  await expect(panel.getByText(/検査の指示（.+）は取消されていました（\d\d:\d\d）。/)).toBeVisible()
  await layoutSettled(page)
  expect(await unseen(panel, /検査の指示（.+）は取消されていました（\d+:\d+）。/)).toBeNull()
  await expect(page.locator(':focus').getByText(/検査の指示（.+）は取消されていました/)).toHaveCount(1)
  await expect(button(panel, '取消にする')).toHaveCount(0)
  await snap(page, 'lab-cancel-found')
  await close()
})
