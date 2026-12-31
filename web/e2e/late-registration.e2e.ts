// #1539（登録の送信中に画面を移った後の、遅れた応答。HZ-003・HZ-007）の、実装者の通し試験。画面の試験（web/src/patients/lateResponse.*.test.tsx）は偽のサーバーで配置を計算しないので、
// 本物のサーバーの登録の応答が、次の人の登録を入れている間に届いても当たらないこと、読み込み中に別の患者を押して残ったときに、本物のサーバーの患者の応答で替わらないことと、
// 過去の記録の上に留めた知らせが、Tab で戻った先を隠さないことだけを見る。
// 重複の候補の応答（409）は、同じ形の応答に差し替えて作る。架空の患者だけを使う。
import type { Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { apiOk, nav, openPatient, physicianRecord, prepareVisit, sameDay, soap, startExamination, uniqueKana } from './support/nutrition.ts'
import { hiddenBecause } from './support/visible.ts'

const register = async (page: Page, name: string, birth: string) => {
  await nav(page).getByRole('button', { name: '新しい患者を登録する' }).click()
  const leave = page.getByRole('dialog').getByRole('button', { name: '入力を捨てて移る' })
  await expect(leave.or(page.getByLabel('氏名（漢字またはアルファベット）*')).first()).toBeVisible()
  if (await leave.isVisible()) await leave.click()
  await page.getByLabel('氏名（漢字またはアルファベット）*').fill(name)
  await page.getByLabel('氏名（カナ）*').fill(uniqueKana(9))
  await page.getByLabel('生年月日*').fill(birth)
  await page.getByRole('radio', { name: '女' }).check()
}
const submit = (page: Page) => page.getByRole('button', { name: '登録する', exact: true })

/** 登録の送信を止めておく。放すときに、本物のサーバーへ送るか、応答を差し替えるかを決める。 */
async function holdRegistrations(page: Page): Promise<{ count: () => number; release: (how: (route: Route) => Promise<void>) => Promise<void> }> {
  const held: Route[] = []
  await page.route((url) => url.pathname === '/api/patients', async (route) => {
    if (route.request().method() === 'POST') held.push(route)
    else await route.fallback()
  })
  return { count: () => held.length, release: (how) => how(held.shift()!) }
}
const duplicate = (route: Route) =>
  route.fulfill({
    status: 409, contentType: 'application/problem+json',
    body: JSON.stringify({ type: 'urn:zero:problem:duplicate-candidates', title: '架空', status: 409, candidates: [], truncated: false, visitInfoAvailable: false }),
  })

test('#1539 受入条件1(a)・2（HZ-003・HZ-007）：登録を送って［入力を捨てて移る］で次の人の登録を入れている間に、本物のサーバーの登録の応答が届く。画面も書きかけも替わらず、前の登録ができたことが患者IDで分かる', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  await register(page, '試験 花子', '19900202')
  const held = await holdRegistrations(page)
  await submit(page).click()
  await expect.poll(held.count).toBe(1)
  await register(page, '試験 直美', '19660606')
  await expect(page.getByText(/に送った前の登録の結果を待っています/)).toBeVisible()
  const answered = page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/patients')
  await held.release((route) => route.continue())
  expect((await answered).status()).toBe(201)
  await expect(page.getByText(/に送った前の登録は、登録できました。患者ID \d{7}。/)).toBeVisible()
  await expect(page.getByText(/結果を待っています/)).toHaveCount(0)
  await expect(page.getByLabel('氏名（漢字またはアルファベット）*')).toHaveValue('試験 直美')
  await expect(page.getByLabel('生年月日*')).toHaveValue('19660606')
  await expect(submit(page)).toBeEnabled()
  await expect(page.getByRole('main')).not.toContainText('花子')
})

test('#1539 受入条件1(b)・2（HZ-007）：患者Aの読み込み中に別の患者Bを押し、［この画面に残る］を選ぶ。Aの応答が、窓が出ている間に届いても、残った後に届いても、元の患者と書きかけのまま（1366×768）', async ({ page }) => {
  await sameDay(page, 120_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const [taro, a, b] = [await prepareVisit(page, '試験 太郎', '1980-01-01', uniqueKana(9)), await prepareVisit(page, '試験 太朗', '1975-05-05', uniqueKana(9)), await prepareVisit(page, '試験 直美', '1966-06-06', uniqueKana(9))]
  for (const other of [a, b]) await apiOk(page, 'POST', `/api/patients/${taro.patientId}/identity-links`, { otherPatientId: other.patientId, reason: '架空の理由' })
  const band = page.getByRole('region', { name: '開いている患者' })
  const dialog = page.getByRole('dialog', { name: '画面を移る前に確かめてください' })
  const held: Route[] = []
  await page.route((url) => url.pathname === `/api/patients/${a.patientId}`, (route) => void held.push(route))

  await openPatient(page, taro)
  await page.getByRole('button', { name: '住所・電話番号を変更する' }).click()
  await page.getByLabel('住所', { exact: true }).fill('架空県架空市書きかけ1-2-3')
  const expectTaro = async () => {
    await expect(band).toContainText(taro.number)
    await expect(band).toContainText('試験 太郎')
    await expect(page.getByRole('heading', { level: 1, name: /^基本情報：/ })).toContainText(taro.number)
    await expect(page.getByLabel('住所', { exact: true })).toHaveValue('架空県架空市書きかけ1-2-3')
  }
  const deliver = async () => {
    const answered = page.waitForResponse((r) => new URL(r.url()).pathname === `/api/patients/${a.patientId}`)
    await held.shift()!.continue()
    const response = await answered
    expect(response.status()).toBe(200)
    await response.finished()
    // 届いた応答が当たるなら、もう画面に出ている頃まで待つ（替わらないことを見るため）
    await page.waitForTimeout(500)
    await expectTaro()
  }
  for (const when of ['窓が出ている間', '残った後']) {
    await band.getByRole('button', { name: new RegExp(a.number) }).click()
    await dialog.getByRole('button', { name: '入力を捨てて移る' }).click()
    await expect.poll(() => held.length).toBe(1)
    await band.getByRole('button', { name: new RegExp(b.number) }).click()
    await expect(dialog).toContainText('試験 太郎さんの画面を閉じて試験 直美さんを開きますか。')
    if (when === '窓が出ている間') await deliver()
    await dialog.getByRole('button', { name: 'この画面に残る' }).click()
    await expect(dialog).toHaveCount(0)
    if (when === '残った後') await deliver()
    await expectTaro()
  }
  // 残った後に、もう一度押せば開く
  await band.getByRole('button', { name: new RegExp(b.number) }).click()
  await dialog.getByRole('button', { name: '入力を捨てて移る' }).click()
  await expect(page.getByRole('heading', { level: 1, name: /^基本情報：/ })).toContainText(b.number)
})

test('#1539 画面の設計 (3)：過去の記録で前の登録の知らせが1件・2件・3件並んでも、面の下から Shift+Tab で戻った先が、上に留めた知らせに隠れない（1366×660）', async ({ page }) => {
  await sameDay(page, 120_000)
  await page.setViewportSize({ width: 1366, height: 660 })
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  const visit = await prepareVisit(page, '架空 記録花子', '1960-04-05', uniqueKana(9))
  await startExamination(page, visit)
  const long = Array.from({ length: 40 }, (_, i) => `計画の${i + 1}行目`).join('\n')
  await physicianRecord(page, visit, { ...soap('医師'), plan: long })
  const held = await holdRegistrations(page)
  for (const count of [1, 2, 3]) {
    await register(page, `試験 次子${'春夏秋'[count - 1]}`, '19900202')
    await submit(page).click()
    await expect.poll(held.count).toBe(1)
    await nav(page).getByRole('button', { name: /^患者を探す/ }).click()
    await page.getByRole('dialog').getByRole('button', { name: '入力を捨てて移る' }).click()
    await held.release(duplicate)
    const notices = page.getByText(/に送った前の登録は、まだ登録していません/)
    await expect(notices).toHaveCount(count)
    await openPatient(page, visit)
    await nav(page).getByRole('button', { name: /^過去の記録/ }).click()
    const card = page.locator('article[data-record-id]').first()
    await card.getByRole('button', { name: /版/ }).first().click()
    await page.getByRole('button', { name: 'この版を開く' }).first().click()
    await expect(page.getByRole('button', { name: 'この版を印刷する' })).toBeVisible()
    // 送るのは、最後のボタンを含むいちばん近い区画（#1415 で、本体（main）から、知らせの下の「絞り込みの欄と記録の一覧」の区画に移った）
    const seen = await page.evaluate(() => {
      const last = [...document.querySelectorAll<HTMLElement>('main button')].at(-1)!
      let pane = last.parentElement!
      while (pane.tagName !== 'MAIN' && !/(auto|scroll)/.test(getComputedStyle(pane).overflowY)) pane = pane.parentElement!
      pane.scrollTop = pane.scrollHeight
      last.focus()
      return pane.scrollTop
    })
    expect(seen, '面が送れる長さになっていない').toBeGreaterThan(200)
    for (const [i, notice] of (await notices.all()).entries()) expect(await hiddenBecause(notice), `${count}件：下まで送った所で、知らせの${i + 1}件目の全部が見えない`).toBeNull()
    let checked = 0
    for (let i = 0; i < 20; i++) {
      await page.keyboard.press('Shift+Tab')
      const at = await page.evaluate(() => {
        const e = document.activeElement as HTMLElement
        const pinned = [...document.querySelectorAll<HTMLElement>('main > div')].find((d) => d.textContent.includes('に送った前の登録'))!
        if (!document.querySelector('main')!.contains(e) || pinned.contains(e)) return null
        // 送る区画そのものにも Tab で止まる。中身が区画より長いので、全部が見えるかは照らさない
        const pane = e.getAttribute('role') === 'region'
        return { name: pane ? '送る区画' : e.textContent, pane, top: e.getBoundingClientRect().top, bottom: pinned.getBoundingClientRect().bottom }
      })
      if (at === null) break
      expect(at.top, `${count}件：［${at.name}］が、留めた知らせに隠れた`).toBeGreaterThanOrEqual(at.bottom - 1)
      if (at.pane) continue
      checked++
      // 知らせと重ならなくても、送る区画の端（知らせ・見出し・条件の行の下）で切れれば読めない
      expect(await hiddenBecause(page.locator(':focus')), `${count}件：［${at.name}］の全部が見えない`).toBeNull()
    }
    expect(checked, '戻った先を1つも確かめていない').toBeGreaterThan(3)
  }
})
