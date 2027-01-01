// #1391 の実装の通し試験：住所・電話番号の変更が断られた（409）直後の、続けての押し・Enter・知らせの位置・フォーカス。
// 本物のブラウザでしか分からない所だけを見る（ほかの場面は correction-resend.e2e.ts と web/src/patients/correctionResend.*.test.tsx）。
// 低い画面（1366×660）と長い氏名で確かめる。架空の患者だけを使う（カナは毎回ちがう値にする）。
import { appUrl, loginByScreen, restrictToApp } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

test('REQ-208・UI-5-6・UI-6-9・UI-7-9（#1391。1366×660）：住所の変更が断られた直後に続けて押しても・Enter を押しても、別の職員の住所を上書きしない。知らせは全文が見え、フォーカスは知らせにある', async ({ page, browser }) => {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const first = await context.newPage()
  try {
    await page.setViewportSize({ width: 1366, height: 660 })
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    await first.goto('/')
    await loginByScreen(first, 'dev-doctor')
    let given = ''
    for (let i = 0; i < 6; i++) given += letters[Math.floor(Math.random() * letters.length)]
    await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '新しい患者を登録する' }).click()
    await page.getByLabel('氏名（漢字またはアルファベット）*').fill('架空長名字長名字 試験太郎左衛門')
    await page.getByLabel('氏名（カナ）*').fill(`カクウナガミョウジ ${given}`)
    await page.getByLabel('生年月日*').fill('19800101')
    await page.getByRole('radio', { name: '女' }).check()
    await page.getByRole('button', { name: '登録する', exact: true }).click()
    const registered = page.getByText(/登録しました。患者ID/)
    await expect(registered).toBeVisible()
    const number = (await registered.locator('[data-part="registered-number"]').innerText()).trim()

    await page.getByRole('button', { name: '住所・電話番号を変更する' }).click()
    const address = page.getByLabel('住所', { exact: true })
    await address.fill('架空県架空市7-7')

    // 先の人が、同じ患者の住所を直す
    await first.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '患者を探す（F2）' }).click()
    await first.getByLabel('患者ID', { exact: true }).fill(number)
    await first.keyboard.press('Enter')
    await first.getByRole('row', { name: new RegExp(`患者ID ${number}`) }).press('Enter')
    const correctByFirst = async (value: string) => {
      await first.getByRole('button', { name: '住所・電話番号を変更する' }).click()
      await first.getByLabel('住所', { exact: true }).fill(value)
      await first.getByRole('button', { name: '保存する', exact: true }).click()
      await expect(first.getByText(/^保存しました（住所・電話番号）。/)).toBeVisible()
    }
    await correctByFirst('架空県架空市9-9')

    const sent: number[] = []
    page.on('response', (r) => {
      if (r.request().method() === 'POST' && r.url().endsWith('/demographics-versions')) sent.push(r.status())
    })
    const save = page.getByRole('button', { name: '保存する', exact: true })
    const notice = page.getByText(/が先に基本情報を変えました（.*触っていない欄は、いまの内容に替えました。$/)
    const nowAddress = page.getByRole('region', { name: '患者の情報', exact: true }).getByRole('row', { name: /^住所/ }).getByRole('cell').first()

    // マウス：断られた直後に、押した場所をもう一度押し、続けて［保存する］を押す
    await save.scrollIntoViewIfNeeded()
    const box = await save.boundingBox()
    if (box === null) throw new Error('ボタンが画面にない')
    const [x, y] = [box.x + box.width / 2, box.y + box.height / 2]
    await page.mouse.click(x, y)
    await expect(notice).toBeVisible()
    await page.mouse.click(x, y)
    await save.click()
    await expect(notice).toBeInViewport({ ratio: 1 })
    expect(await page.evaluate(() => document.activeElement?.textContent ?? '')).toContain('が先に基本情報を変えました')
    await expect(nowAddress).toHaveText('架空県架空市9-9')
    await expect(address).toHaveValue('架空県架空市7-7')
    expect(sent).toEqual([409])

    // キーボード：欄の Enter で送り、断られた後もそのまま Enter を押す
    await correctByFirst('架空県架空市8-8')
    await page.waitForTimeout(1_200)
    await address.press('Enter')
    await expect(nowAddress).toHaveText('架空県架空市8-8')
    await expect(notice).toBeVisible()
    await page.keyboard.press('Enter')
    await page.waitForTimeout(1_200)
    await page.keyboard.press('Enter')
    await expect(notice).toBeInViewport({ ratio: 1 })
    expect(await page.evaluate(() => document.activeElement?.textContent ?? '')).toContain('が先に基本情報を変えました')
    expect(sent).toEqual([409, 409])

    // 読んでから押せば送れる
    await save.click()
    await expect(page.getByText(/^保存しました（住所・電話番号）。/)).toBeVisible()
    expect(sent).toEqual([409, 409, 201])
  } finally {
    await context.close()
  }
})

test('REQ-208・UI-6-7・UI-6-9（#1391。1366×768）：印を付けた後の読み直しで住所が替わり、知らせが面の外にある間に［保存する］を押しても送らず、知らせを見せる。もう一度押すと送れる', async ({ page, context }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const register = async () => {
    let given = ''
    for (let i = 0; i < 6; i++) given += letters[Math.floor(Math.random() * letters.length)]
    await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '新しい患者を登録する' }).click()
    await page.getByLabel('氏名（漢字またはアルファベット）*').fill('架空長名字長名字 試験太郎左衛門')
    await page.getByLabel('氏名（カナ）*').fill(`カクウナガミョウジ ${given}`)
    await page.getByLabel('生年月日*').fill('19800101')
    await page.getByRole('radio', { name: '女' }).check()
    await page.getByRole('button', { name: '登録する', exact: true }).click()
    const registered = page.getByText(/登録しました。患者ID/)
    await expect(registered).toBeVisible()
    return (await registered.locator('[data-part="registered-number"]').innerText()).trim()
  }
  const otherNumber = await register()
  const number = await register()
  expect(number).not.toBe(otherNumber)
  const tab = await context.newPage()
  await tab.goto('/')
  await tab.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '患者を探す（F2）' }).click()
  await tab.getByLabel('患者ID', { exact: true }).fill(number)
  await tab.keyboard.press('Enter')
  await tab.getByRole('row', { name: new RegExp(`患者ID ${number}`) }).press('Enter')

  await page.getByRole('button', { name: '住所・電話番号を変更する' }).click()
  await page.getByLabel('住所', { exact: true }).fill('架空県架空市7-7')
  await tab.getByRole('button', { name: '住所・電話番号を変更する' }).click()
  await tab.getByLabel('住所', { exact: true }).fill('架空県架空市9-9')
  await tab.getByRole('button', { name: '保存する', exact: true }).click()
  await expect(tab.getByText(/^保存しました（住所・電話番号）。/)).toBeVisible()

  let sent = 0
  page.on('request', (r) => {
    if (r.method() === 'POST' && r.url().endsWith('/demographics-versions')) sent += 1
  })
  await page.getByRole('button', { name: '同一人物の疑いの印を付ける' }).click()
  const dialog = page.getByRole('dialog', { name: '同一人物の疑いの印を付ける' })
  await dialog.getByLabel('相手の患者ID').fill(otherNumber)
  await dialog.getByLabel('相手の患者ID').press('Enter')
  await dialog.getByRole('table').waitFor()
  await dialog.getByLabel('理由*').fill('試験：似ている')
  await dialog.getByRole('button', { name: '印を付ける' }).click()
  const notice = page.getByText(/^あなたが基本情報を変えました（/)
  await expect(notice).toBeAttached()
  const save = page.getByRole('button', { name: '保存する', exact: true })
  await save.evaluate((el) => {
    // ボタンだけが面の上の端に見えるところまで送る
    let pane = el.parentElement
    while (pane !== null && getComputedStyle(pane).overflowY !== 'auto' && getComputedStyle(pane).overflowY !== 'scroll') pane = pane.parentElement
    if (pane !== null) pane.scrollTop += el.getBoundingClientRect().top - pane.getBoundingClientRect().top - 4
  })
  await expect(save).toBeInViewport({ ratio: 1 })
  await expect(notice).not.toBeInViewport({ ratio: 1 })
  await page.waitForTimeout(1_200)
  await save.click()
  await expect(notice).toBeInViewport({ ratio: 1 })
  await expect(save).toBeInViewport({ ratio: 1 })
  expect(sent).toBe(0)
  await page.waitForTimeout(1_200)
  await save.click()
  await expect(page.getByText(/^保存しました（住所・電話番号）。/)).toBeVisible()
  expect(sent).toBe(1)
})
