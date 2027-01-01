// #1351 の受入テスト（実装より先に書いた）：2人の職員が同じ患者を開き、後から送った基本情報の訂正が断られたとき（409 version-conflict）、
// 後の職員の画面に「訂正しました」と出さない。本物のサーバーの 409 で通す（ほかの場面は web/src/patients/correctionRefused.acceptance.test.tsx）。
// 架空の患者だけを使う（カナは毎回ちがう値にして、前の実行と混ざらないようにする）。
import type { Page } from '@playwright/test'
import { appUrl, loginByScreen, restrictToApp } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 6; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

const go = (page: Page, name: string) => page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name }).click()
const banner = (page: Page) => page.getByRole('region', { name: '開いている患者' })
const basic = (page: Page) => page.getByRole('region', { name: '患者の情報', exact: true })

async function openByNumber(page: Page, number: string): Promise<void> {
  await go(page, '患者を探す（F2）')
  await page.getByLabel('患者ID', { exact: true }).fill(number)
  await page.keyboard.press('Enter')
  await page.getByRole('row', { name: new RegExp(`患者ID ${number}`) }).press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`患者ID ${number}`) })).toBeVisible()
}

/** 確かめの窓の［訂正する］まで押す（欄は開いて、氏名と理由を入れてあること）。 */
async function send(page: Page): Promise<void> {
  await page.getByRole('button', { name: '訂正の内容を確かめる' }).click()
  await page.getByRole('dialog', { name: '訂正の内容を確かめてください' }).getByRole('button', { name: '訂正する' }).click()
}

test('REQ-208・UI-6-7（#1351）：2人が同じ患者の氏名を訂正する。後の人は断られ、「訂正しました」と出ず、先の人の訂正の後の内容が出る。入れ直せば訂正できる', async ({ page, browser }) => {
  const context = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(context)
  const first = await context.newPage()
  try {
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

    // 後の人（page）が訂正を書いている間に、先の人（first）が同じ患者の氏名を訂正する。
    await page.getByRole('button', { name: '氏名・生年月日・性別を訂正する' }).click()
    await page.getByLabel('氏名', { exact: true }).fill('架空 後')
    await page.getByLabel('訂正の理由*').fill('試験：後の人の訂正')
    await openByNumber(first, number)
    await first.getByRole('button', { name: '氏名・生年月日・性別を訂正する' }).click()
    await first.getByLabel('氏名', { exact: true }).fill('架空 先')
    await first.getByLabel('訂正の理由*').fill('試験：先の人の訂正')
    await send(first)
    // 受け付けられた人には、今までどおり知らせる。
    await expect(banner(first)).toContainText('基本情報を訂正しました：架空　先')
    await expect(first.getByText(/^訂正しました（氏名）。/)).toBeVisible()

    // 後の人は断られる。
    const answered = page.waitForResponse((r) => r.request().method() === 'POST' && r.url().endsWith('/demographics-versions'))
    await send(page)
    expect((await answered).status()).toBe(409)
    await expect(page.getByText(/が先に基本情報を変えました（.*いまの内容を確かめて、入れ直してください。/)).toBeVisible()
    await expect(banner(page)).toContainText(/基本情報が変わっていました：架空　先|基本情報を訂正しました/)
    await expect(page.locator('body')).not.toContainText('訂正しました')
    await expect(banner(page)).toContainText('基本情報が変わっていました：架空　先')
    await expect(basic(page).getByRole('row', { name: /^氏名/ }).getByRole('cell').first()).toHaveText('架空　先')
    await expect(page.getByLabel('氏名', { exact: true })).toHaveValue('架空 後')

    // 今の内容を見たうえで入れ直せば、受け付けられて「訂正しました」と出る。
    await send(page)
    await expect(banner(page)).toContainText('基本情報を訂正しました：架空　後')
    await expect(page.getByText(/^訂正しました（氏名）。/)).toBeVisible()
    // 履歴には、2人の訂正が1行ずつ残る。
    const history = page.getByRole('region', { name: '変更・訂正の履歴' })
    await expect(history.getByRole('row').filter({ hasText: '試験：先の人の訂正' })).toHaveCount(1)
    await expect(history.getByRole('row').filter({ hasText: '試験：後の人の訂正' })).toHaveCount(1)
  } finally {
    await context.close()
  }
})
