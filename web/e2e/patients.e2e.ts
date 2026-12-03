// 患者の登録・重複の疑い・変更・同一人物の疑いの印を、本物のブラウザと手元で起動したアプリで通す（#87。docs/specs/patients-ui.md 12節）。
// 患者の取り違え・二重登録に関わる流れ（12節の 4・4'・8・10）を残す。架空の患者だけを使う（カナは毎回ちがう値にして、前の実行と混ざらないようにする）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

async function register(page: Page, kana: string, address: string): Promise<void> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '新しい患者を登録する' }).click()
  await page.getByLabel('氏名（漢字またはアルファベット）*').fill('架空 試験')
  await page.getByLabel('氏名（カナ）*').fill(kana)
  await page.getByLabel('生年月日*').fill('19800101')
  await page.getByRole('radio', { name: '女' }).check()
  await page.getByLabel('郵便番号').fill('1000001')
  await page.getByLabel('住所', { exact: true }).fill(address)
  await page.getByLabel('電話番号').fill('000-0000-0000')
  await page.getByRole('button', { name: '登録する', exact: true }).click()
}

async function registeredNumber(page: Page): Promise<string> {
  const notice = page.getByText(/登録しました。患者ID/)
  await expect(notice).toBeVisible()
  return (await notice.locator('.patient-number').innerText()).trim()
}

test('REQ-201・202・208・209：登録・重複の疑いの確かめ・連絡先の変更・同一人物の疑いの印', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()

  // 1人目を登録すると、帯2と画面Cがその患者になる。
  await register(page, kana, '架空県架空市1-2-3')
  const first = await registeredNumber(page)
  await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(first)

  // 同じカナ・生年月日で、住所の違う人を登録しようとすると、まだ登録していない確かめの段が出る（REQ-202 の1・4）。
  await register(page, kana, '架空県架空市5-6')
  const heading = page.getByRole('heading', { name: /まだ登録していません/ })
  await expect(heading).toBeFocused()
  await page.keyboard.press('Enter')
  await expect(heading).toBeVisible()

  // 候補を開いて確かめる段：違う項目を文字で示し、決めるまで連絡先を変えさせない（4.3節）。
  await page.getByRole('button', { name: `患者ID ${first} を開いて確かめる（まだ登録しません）` }).click()
  const compare = page.getByRole('region', { name: /登録の途中です/ })
  await expect(compare).toBeVisible()
  await expect(compare.getByText('違う')).toHaveCount(1)
  await expect(page.getByRole('button', { name: '住所・電話番号を変更する' })).toBeDisabled()
  await compare.getByRole('button', { name: '別の人だった：登録に戻る' }).click()
  await expect(page.getByText('開いて確かめた：別の人')).toBeVisible()

  // 別人として登録する（REQ-202 の2）。
  await page.getByRole('button', { name: '別人として登録する' }).click()
  const second = await registeredNumber(page)
  expect(second).not.toBe(first)
  await expect(page.getByText(new RegExp(`別人として登録（確かめた候補：患者ID ${first}）`))).toBeVisible()

  // 連絡先の変更は、識別の項目を消さない（REQ-208 の1）。
  await page.getByRole('button', { name: '住所・電話番号を変更する' }).click()
  await page.getByLabel('住所', { exact: true }).fill('架空県架空市7-7')
  await page.getByRole('button', { name: '保存する' }).click()
  await expect(page.getByText('保存しました（住所・電話番号）。')).toBeVisible()
  const basic = page.getByRole('region', { name: '基本情報', exact: true })
  await expect(basic).toContainText('架空 試験')
  await expect(basic).toContainText(kana)
  await expect(basic).toContainText('架空県架空市7-7')

  // 同一人物の疑いの印を付けると、帯2に相手の患者IDが出る（相手の氏名は出さない。REQ-209 の1・2）。
  await page.getByRole('button', { name: '同一人物の疑いの印を付ける' }).click()
  const dialog = page.getByRole('dialog', { name: '同一人物の疑いの印を付ける' })
  await expect(dialog.getByRole('button', { name: '印を付ける' })).toBeDisabled()
  await dialog.getByLabel('相手の患者ID').fill(first)
  await dialog.getByLabel('相手の患者ID').press('Enter')
  await dialog.getByLabel('理由*').fill('試験：同じ人の疑い')
  await dialog.getByRole('button', { name: '印を付ける' }).click()
  await expect(page.getByText(`同一人物の疑いの印を付けました（相手：患者ID ${first}）。`)).toBeVisible()
  const banner = page.getByRole('region', { name: '開いている患者' })
  await expect(banner.getByRole('button', { name: `患者ID ${first}` })).toBeVisible()

  // 帯2から相手を開ける。
  await banner.getByRole('button', { name: `患者ID ${first}` }).click()
  await expect(page.getByRole('heading', { name: new RegExp(`患者ID ${first}`) })).toBeVisible()
  await expect(banner.getByRole('button', { name: `患者ID ${second}` })).toBeVisible()
})

test('REQ-203：患者IDで探すと自動では開かず、行の Enter で開く。F2 で探す画面に移る', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  await register(page, uniqueKana(), '架空県架空市1-1')
  const number = await registeredNumber(page)

  await page.keyboard.press('F2')
  await expect(page.getByLabel('患者ID', { exact: true })).toBeFocused()
  await page.getByLabel('患者ID', { exact: true }).fill(number)
  await page.keyboard.press('Enter')
  const row = page.getByRole('row', { name: new RegExp(`患者ID ${number}`) })
  await expect(row).toBeFocused()
  await expect(page.getByRole('heading', { name: /基本情報/ })).toHaveCount(0)
  await page.keyboard.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`患者ID ${number}`) })).toBeVisible()
})
