// #1391 の受入テスト（実装より先に書いた）：2人の職員が同じ患者の基本情報を直し、後の人が断られた（409 version-conflict）後にそのまま送り直しても、
// 後の人が触っていない欄に入った先の人の直しを、前の値に戻さない。本物のサーバーの 409 と版で通す
// （ほかの項目・ほかの場面は web/src/patients/correctionResend.acceptance.test.tsx）。
// 架空の患者だけを使う（カナは毎回ちがう値にして、前の実行と混ざらないようにする）。
import type { Browser, Page } from '@playwright/test'
import { appUrl, loginByScreen, restrictToApp } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 6; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

const go = (page: Page, name: string) => page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name }).click()
const basic = (page: Page) => page.getByRole('region', { name: '患者の情報', exact: true })
/** 直す欄の「いまの内容」のます。 */
const nowCell = (page: Page, label: string) => basic(page).getByRole('row', { name: new RegExp(`^${label}`) }).getByRole('cell').first()
const refused = (page: Page) => page.getByText(/先に基本情報を変え/)

async function openByNumber(page: Page, number: string): Promise<void> {
  await go(page, '患者を探す（F2）')
  await page.getByLabel('患者ID', { exact: true }).fill(number)
  await page.keyboard.press('Enter')
  await page.getByRole('row', { name: new RegExp(`患者ID ${number}`) }).press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`患者ID ${number}`) })).toBeVisible()
}

/** 後の人（page）が患者を登録して開いたままにし、先の人（first）も同じ患者を開く。 */
async function twoStaff(page: Page, browser: Browser) {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const first = await context.newPage()
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  await first.goto('/')
  await loginByScreen(first, 'dev-doctor')
  await go(page, '新しい患者を登録する')
  await page.getByLabel('氏名（漢字またはアルファベット）*').fill('架空 試験')
  await page.getByLabel('氏名（カナ）*').fill(uniqueKana())
  await page.getByLabel('生年月日*').fill('19800101')
  await page.getByRole('radio', { name: '女' }).check()
  await page.getByRole('button', { name: '登録する', exact: true }).click()
  const registered = page.getByText(/登録しました。患者ID/)
  await expect(registered).toBeVisible()
  const number = (await registered.locator('[data-part="registered-number"]').innerText()).trim()
  return { context, first, number }
}

/** 押して、訂正の要求への答えの番号を待つ。 */
async function statusAfter(page: Page, press: () => Promise<void>): Promise<number> {
  const answered = page.waitForResponse((r) => r.request().method() === 'POST' && r.url().endsWith('/demographics-versions'))
  await press()
  return (await answered).status()
}
const save = (page: Page) => page.getByRole('button', { name: '保存する', exact: true }).click()
async function confirmAndCorrect(page: Page): Promise<void> {
  await page.getByRole('button', { name: '訂正の内容を確かめる' }).click()
  await page.getByRole('dialog', { name: '訂正の内容を確かめてください' }).getByRole('button', { name: '訂正する' }).click()
}

test('REQ-208・UI-6-7（#1391。住所と電話番号）：先の人が電話番号を直した後、後の人の住所の変更が断られる。そのまま送り直すと、住所だけが変わり、電話番号は先の人の直しのまま残る', async ({ page, browser }) => {
  const { context, first, number } = await twoStaff(page, browser)
  try {
    await page.getByRole('button', { name: '住所・電話番号を変更する' }).click()
    await page.getByLabel('住所', { exact: true }).fill('架空県架空市7-7')
    await openByNumber(first, number)
    await first.getByRole('button', { name: '住所・電話番号を変更する' }).click()
    await first.getByLabel('電話番号', { exact: true }).fill('00099999999')
    expect(await statusAfter(first, () => save(first))).toBe(201)

    expect(await statusAfter(page, () => save(page))).toBe(409)
    await expect(refused(page)).toBeVisible()
    await expect(nowCell(page, '電話番号')).toHaveText('00099999999')
    await expect(page.getByLabel('住所', { exact: true })).toHaveValue('架空県架空市7-7')

    // 職員が知らせを読んでから押す（続けての押しの守りを越える）
    await page.waitForTimeout(1_200)
    expect(await statusAfter(page, () => save(page))).toBe(201)
    await expect(page.getByText(/^保存しました（住所・電話番号）。/)).toBeVisible()
    await expect(basic(page)).toContainText('架空県架空市7-7')
    await expect(basic(page)).toContainText('00099999999')
    // 先の人が開き直しても、自分の直しが残っている
    await openByNumber(first, number)
    await expect(basic(first)).toContainText('00099999999')
    await expect(basic(first)).toContainText('架空県架空市7-7')
  } finally {
    await context.close()
  }
})

test('REQ-208・UI-6-7（#1391。氏名と生年月日）：先の人が生年月日を直した後、後の人の氏名の訂正が断られる。欄は先の人の直しになり、送り直すと、確かめの窓にも履歴にも氏名だけが出る', async ({ page, browser }) => {
  const { context, first, number } = await twoStaff(page, browser)
  try {
    await page.getByRole('button', { name: '氏名・生年月日・性別を訂正する' }).click()
    await page.getByLabel('氏名', { exact: true }).fill('架空 後')
    await page.getByLabel('訂正の理由*').fill('試験：後の人の訂正')
    await openByNumber(first, number)
    await first.getByRole('button', { name: '氏名・生年月日・性別を訂正する' }).click()
    await first.getByLabel('生年月日', { exact: true }).fill('19810203')
    await first.getByLabel('訂正の理由*').fill('試験：先の人の訂正')
    expect(await statusAfter(first, () => confirmAndCorrect(first))).toBe(201)

    expect(await statusAfter(page, () => confirmAndCorrect(page))).toBe(409)
    await expect(refused(page)).toBeVisible()
    await expect(nowCell(page, '生年月日')).toContainText('1981/02/03')
    await expect(page.getByLabel('氏名', { exact: true })).toHaveValue('架空 後')
    await expect(page.getByLabel('生年月日', { exact: true })).toHaveValue(/^1981\/?02\/?03$/)

    await page.waitForTimeout(1_200)
    await page.getByRole('button', { name: '訂正の内容を確かめる' }).click()
    const dialog = page.getByRole('dialog', { name: '訂正の内容を確かめてください' })
    await expect(dialog.getByRole('listitem')).toHaveText(['氏名：架空　試験 → 架空　後'])
    expect(await statusAfter(page, () => dialog.getByRole('button', { name: '訂正する' }).click())).toBe(201)
    await expect(page.getByText(/^訂正しました（氏名）。/)).toBeVisible()
    await expect(basic(page)).toContainText('1981/02/03')
    const history = page.getByRole('region', { name: '変更・訂正の履歴' })
    await expect(history.getByRole('row').filter({ hasText: '試験：先の人の訂正' })).toHaveCount(1)
    await expect(history.getByRole('row').filter({ hasText: '試験：後の人の訂正' })).toHaveCount(1)
  } finally {
    await context.close()
  }
})
