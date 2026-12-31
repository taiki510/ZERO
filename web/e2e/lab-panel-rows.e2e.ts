// #821 の (2)（リスクA）：検査の面を、本物のブラウザで確かめる（画面の設計 2026-12-30 の3節・8節）。開発担当が書いた。
//   ［行を消す］の2度押し・続けての Enter で次の行まで消えない（HZ-104）／留まった見出しに、キーボードで戻った行が隠れない（UI-7-6）／
//   前の受付の指示が並ぶ低い画面でも、取消の窓の患者と操作（V-07）と、知らせが頼むボタンの下の端（PR #1528 の画面の確認 R2）が見える。
//   取消の窓で「取り違え」を選ぶと、低い画面でも、出し直しの文の全部が押す前に見える（PR #1587 の動作確認の推奨1）。
//   「取り違え」で取消した後、看護師に伝える文の全部が、面を手で送らなくても見える（PR #1587 の臨床安全の必須 M1。HZ-508）。
// 札・窓・ボタンの部品は web/src/labOrders/labPanelLayout.acceptance.test.tsx、面の幅と操作の列は prescription-panel-layout が見る。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-panel-rows
import type { Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { loginByScreen } from './support/devApp.ts'
import { layoutSettled } from './support/layout.ts'
import { apiOk, button, openExam, orders, own, prepareLongPatient, prepareVisit, sameDay, startExamination, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { logout } from './support/prescriptionSlips.ts'
import { expect, test } from './support/test.ts'
import { expectSeen, hiddenBecause, unseen } from './support/visible.ts'

type Size = { width: number; height: number }
const sizes: Size[] = [{ width: 1366, height: 660 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }]
const pane = (page: Page) => orders(page).getByRole('tabpanel')
const removes = (page: Page) => pane(page).getByRole('button', { name: '行を消す', exact: true })

/** 医師が診察を始めた受付に、検査が count 件の指示（当日・外注）を作る。finalize なら確定まで進める。long なら氏名が最も長い患者にする。 */
async function visitWithLab(page: Page, size: Size, count: number, finalize = false, long = false): Promise<Visit> {
  await page.setViewportSize(size)
  await page.goto('/')
  await sameDay(page, 240000)
  await loginByScreen(page, 'dev-clerk')
  const v = long ? await prepareLongPatient(page) : await prepareVisit(page, '試験 藤子', '1957-07-07', uniqueKana(6))
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await startExamination(page, v)
  const tests = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { code: string; releaseId: string }[]
  expect(tests.length, '架空の検査マスタの件数').toBeGreaterThanOrEqual(count)
  const made = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  const path = `/api/lab-orders/${String(made.labOrderId)}`
  const drafted = await apiOk(page, 'PUT', `${path}/draft`, { ...own(v), expectedRevision: made.revision, timing: 'same_day', destination: 'outside', items: tests.slice(0, count).map((t, i) => ({ itemNo: i + 1, testReleaseId: t.releaseId, testCode: t.code })) })
  if (finalize) await apiOk(page, 'POST', `${path}/finalize`, { requestId: crypto.randomUUID(), ...own(v), expectedRevision: drafted.revision })
  return v
}
async function openLab(page: Page, v: Visit): Promise<void> {
  await openExam(page, v)
  await orders(page).getByRole('tab', { name: /^検査（/ }).click()
  await expect(button(pane(page), '新しい検査の指示を書く')).toBeVisible()
  await layoutSettled(page)
}

test('#821(2)・HZ-104（1366×768）：検査の［行を消す］の2度押し（間は150ms）と、続けての Enter・空白キーで消えるのは1行だけ。フォーカスは次の行の［行を消す］にあり、間をあければ次の行も消せる', async ({ page }) => {
  await openLab(page, await visitWithLab(page, sizes[1]!, 5))
  await expect(removes(page)).toHaveCount(5)
  await removes(page).first().scrollIntoViewIfNeeded()
  await layoutSettled(page)
  const box = (await removes(page).first().boundingBox())!
  const [x, y] = [box.x + box.width / 2, box.y + box.height / 2]
  await page.mouse.click(x, y)
  await expect(removes(page)).toHaveCount(4)
  await page.waitForTimeout(150)
  // 次の行の［行を消す］が同じ所に上がってきている（2回目が空振りで通ったのではない）
  expect(await page.evaluate(([px, py]) => document.elementFromPoint(px!, py!)?.closest('button')?.textContent?.trim(), [x, y])).toBe('行を消す')
  await page.mouse.click(x, y, { clickCount: 2 })
  await layoutSettled(page)
  await expect(removes(page)).toHaveCount(4)
  await expect(removes(page).first()).toBeFocused()
  await page.waitForTimeout(1200)
  await page.mouse.click(x, y)
  await expect(removes(page)).toHaveCount(3)

  await page.waitForTimeout(1200)
  await removes(page).first().focus()
  await page.keyboard.press('Enter')
  await expect(removes(page)).toHaveCount(2)
  await page.waitForTimeout(150)
  await page.keyboard.press('Enter')
  await page.keyboard.press('Space')
  await layoutSettled(page)
  await expect(removes(page)).toHaveCount(2)
  await expect(removes(page).first()).toBeFocused()
})

for (const size of sizes)
  test(`#821(2)・UI-7-6（${size.width}×${size.height}）：検査が12件ある下書きで、見出しは表の上に留まり、Shift+Tab で上の行へ戻った［行を消す］が見出しに隠れない。面は横にはみ出さない`, async ({ page }) => {
    await openLab(page, await visitWithLab(page, size, 12))
    if (size.height === 768) await snap(page, 'lab-draft')
    await removes(page).last().focus()
    await layoutSettled(page)
    await expectSeen([['検査の表の見出し「検査」', pane(page).getByRole('columnheader', { name: '検査', exact: true })]])
    const hidden: string[] = []
    for (let i = 11; i >= 0; i--) {
      await expect(removes(page).nth(i)).toBeFocused()
      const why = await hiddenBecause(page.locator(':focus'))
      if (why !== null) hidden.push(`行${i + 1}：${why}`)
      if (i > 0) await page.keyboard.press('Shift+Tab')
    }
    expect(hidden).toEqual([])
    expect(await pane(page).evaluate((el) => el.scrollWidth - el.clientWidth), '横のはみ出し').toBeLessThanOrEqual(1)
  })

test('#821(2)・UI-6-2（1366×660）：前の受付の指示が2件並ぶ受付で取消が 500 のとき、取消の窓の患者と操作が窓の中に見え続け、閉じた後は、知らせの文の全部と、頼むボタンの下の端までが、面の中に見える', async ({ page }) => {
  const v = await visitWithLab(page, sizes[0]!, 4, true)
  // 前の受付の指示は別の日の受付から来るので、一覧の応答に足して作る（形は本物の確定した指示の写し）
  await page.route(`**/api/encounters/${v.encounterId}/lab-orders`, async (route) => {
    if (route.request().method() !== 'GET') return route.continue()
    const response = await route.fetch()
    const body = (await response.json()) as Json & { finalized: Json[] }
    const due = [1, 2].map((n) => ({ ...body.finalized[0], labOrderId: crypto.randomUUID(), versionId: crypto.randomUUID(), orderEncounterId: crypto.randomUUID(), orderedOn: `2026-11-0${n}`, timing: 'next_visit' }))
    await route.fulfill({ response, json: { ...body, due } })
  })
  await openLab(page, v)
  await expect(pane(page).getByText(/^指示の日 /)).toHaveCount(2)
  await page.route('**/api/lab-orders/*/cancel*', (route) => route.fulfill({ status: 500, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:internal-error', title: 'x', status: 500 }) }))
  await button(pane(page).getByRole('article', { name: /^確定した検査の指示/ }), '取消にする').click()
  const dialog = page.getByRole('dialog')
  // 窓の文が最も多い形（取り違え）で、開いた直後・選んだ後・結果が分からない間のどれでも、患者と操作が窓の中に見える（V-07）
  const inWindow = async (when: string, action: string) => {
    await layoutSettled(page)
    for (const [what, target] of [['患者', dialog.getByText(v.number)], ['［やめる］', button(dialog, 'やめる')], [`［${action}］`, button(dialog, action)]] as const)
      expect.soft(await hiddenBecause(target), `取消の窓（${when}）の${what}`).toBeNull()
  }
  await inWindow('開いた直後', '取消にする')
  await dialog.getByRole('radio', { name: /^取り違え/ }).check()
  await dialog.getByLabel(/取消の理由/).fill('架空の理由')
  await inWindow('取り違えを選んだ後', '取消にする')
  await button(dialog, '取消にする').click()
  await expect(dialog.getByText(/取消できたか確かめられませんでした。/)).toBeVisible()
  await inWindow('結果が分からない間', '取消されたか確かめる')
  await button(dialog, 'やめる').click()
  const text = /取消できたか確かめられませんでした。読み直したところ、まだ取消されていません。取消すときは、もう一度［取消にする］を押してください。/
  await expect(pane(page).getByText(text)).toBeVisible()
  await layoutSettled(page)
  expect(await unseen(pane(page), text), '知らせの文').toBeNull()
  const cancel = pane(page).getByText(text).getByRole('button', { name: '取消にする', exact: true })
  expect(await hiddenBecause(cancel), '［取消にする］').toBeNull()
  const over = await cancel.evaluate((el) => {
    const panel = el.closest('[role="tabpanel"]')!.getBoundingClientRect()
    return Math.round(el.getBoundingClientRect().bottom - panel.bottom)
  })
  expect(over, 'ボタンの下の端が面の下の端より下に出た長さ').toBeLessThanOrEqual(0)
})

for (const count of [2, 12])
  test(`#821(2)・HZ-503（1366×660）：検査が${count}件の指示の取消の窓で「取り違え」を選ぶと、出し直しの文の全部・選んだ区分・患者・操作が、送らなくても見える。理由を先に書いてから選んでも同じ。理由の欄を書く間は、氏名・患者IDを書かない注意が見える`, async ({ page }) => {
    const v = await visitWithLab(page, sizes[0]!, count, true)
    await openLab(page, v)
    const open = async () => {
      await button(pane(page).getByRole('article', { name: /^確定した検査の指示/ }), '取消にする').click()
      await layoutSettled(page)
    }
    const dialog = page.getByRole('dialog')
    const mixup = dialog.getByRole('radio', { name: /^取り違え/ })
    const reason = dialog.getByRole('textbox', { name: /^取消の理由/ })
    const expectReissue = async (when: string) => {
      await layoutSettled(page)
      for (const text of [/取消は、正しい患者への指示ではありません。正しい患者への検査の指示は、まだ出ていません。/, /正しい患者に今日の受付があり、.*?新しく出してください。/, /今日の受付がない、または記録を確定した後なら、.*?次の受診のときに出してください。/])
        expect.soft(await unseen(dialog, text), `${when}：${text.source}`).toBeNull()
      for (const [what, target] of [['選んだ区分', dialog.getByText(/^取り違え（/)], ['患者', dialog.getByText(v.number)], ['［やめる］', button(dialog, 'やめる')], ['［取消にする］', button(dialog, '取消にする')]] as const)
        expect.soft(await hiddenBecause(target), `${when}：${what}`).toBeNull()
    }
    await open()
    await mixup.check()
    await expectReissue('先に区分を選んだとき')
    if (count === 12) await snap(page, 'lab-cancel-mixup')
    await reason.click()
    await layoutSettled(page)
    expect.soft(await unseen(dialog, '取り違えた相手の患者の氏名・患者IDを書かないでください'), '理由の欄を書く間の注意').toBeNull()
    expect.soft(await hiddenBecause(reason), '理由の欄').toBeNull()
    await button(dialog, 'やめる').click()

    await open()
    await reason.fill('架空の理由')
    await mixup.check()
    await expect(button(dialog, '取消にする')).toBeEnabled()
    await expectReissue('理由を先に書いたとき')
  })

/** 取消の後の知らせの、看護師に伝える文（「古い表示の文」。lab-orders-ui.md 6節）。 */
const tellNurse = '看護師の画面（本日の検査）と受付一覧は、読み直すまで前の内容のままです。採血の用意が始まっていれば、看護師に伝えてください。'

for (const size of sizes.slice(0, 2))
  for (const count of [2, 12])
    for (const kind of ['この受付', '前の受付'] as const)
      test(`#821(2)・HZ-508（${size.width}×${size.height}）：${kind}の検査${count}件の指示${count === 12 ? '（氏名が最も長い患者）' : ''}を「取り違え」で取消すと、「取消しました」と、看護師に伝える文の全部が、面を手で送らなくても見える。フォーカスは知らせにある`, async ({ page }) => {
        const v = await visitWithLab(page, size, count, true, count === 12)
        // 前の受付の指示は別の日の受付から来るので、この受付の本物の指示を、一覧の応答の中で前の受付の側へ移して作る（取消は本物のサーバーに届く）
        if (kind === '前の受付')
          await page.route(`**/api/encounters/${v.encounterId}/lab-orders`, async (route) => {
            if (route.request().method() !== 'GET') return route.continue()
            const response = await route.fetch()
            const body = (await response.json()) as Json & { finalized: Json[] }
            const due = body.finalized.map((f) => ({ ...f, orderEncounterId: v.encounterId, orderedOn: '2026-11-01', timing: 'next_visit' }))
            await route.fulfill({ response, json: { ...body, finalized: [], due } })
          })
        await openLab(page, v)
        await button(pane(page), '取消にする').click()
        const dialog = page.getByRole('dialog')
        await dialog.getByRole('radio', { name: /^取り違え/ }).check()
        const reason = dialog.getByRole('textbox', { name: /^取消の理由/ })
        await reason.click()
        await reason.fill('架空の理由')
        await button(dialog, '取消にする').click()
        await expect(dialog).toHaveCount(0)
        await expect(button(pane(page), '取消にする')).toHaveCount(0) // 一覧の読み直しまで済んだ
        await expect(pane(page).locator(':focus')).toContainText(tellNurse)
        await layoutSettled(page)
        for (const text of [/検査の指示を取消しました（[^）]*）。/, tellNurse]) expect.soft(await unseen(pane(page), text), String(text)).toBeNull()
        // snap は画面の大きさを変えるので、測った後に撮る
        if (size.height === 660 && count === 12) await snap(page, kind === 'この受付' ? 'lab-cancelled-mixup' : 'lab-cancelled-mixup-due')
      })

test('#821(2)・HZ-508（1366×660）：取消はできたが一覧の読み直しに失敗したとき、［読み直す］で戻ると、看護師に伝える文の全部が見え、フォーカスは知らせにある', async ({ page }) => {
  const v = await visitWithLab(page, sizes[0]!, 12, true)
  await openLab(page, v)
  await button(pane(page), '取消にする').click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('radio', { name: /^取り違え/ }).check()
  await dialog.getByRole('textbox', { name: /^取消の理由/ }).fill('架空の理由')
  const list = `**/api/encounters/${v.encounterId}/lab-orders`
  await page.route(list, (route) => route.fulfill({ status: 500, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:internal-error', title: 'x', status: 500 }) }))
  await button(dialog, '取消にする').click()
  await expect(pane(page).getByText(/検査の指示を読み込めませんでした。/)).toBeVisible()
  await page.unroute(list)
  await button(pane(page), '読み直す').click()
  await expect(pane(page).locator(':focus')).toContainText(tellNurse)
  await layoutSettled(page)
  expect(await unseen(pane(page), tellNurse)).toBeNull()
})
