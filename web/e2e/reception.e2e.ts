// 受付を作る・受付一覧・受付を取り消す（#244。docs/specs/visit-flow.md 14.3〜14.5節）を、本物のブラウザと手元で起動したアプリで通す。
// 画面とAPIの形の食い違い（項目名・状態の符号）と、受付の取り違え（HZ-108）・二重の受付（REQ-103 の4）を、本物のサーバーで確かめる。
// 架空の患者だけを使う（カナは毎回ちがう値にして、前の実行の受付と混ざらないようにする。受付一覧は今日の受付をすべて出す）。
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

async function register(page: Page, kana: string): Promise<string> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '新しい患者を登録する' }).click()
  await page.getByLabel('氏名（漢字またはアルファベット）*').fill('架空 受付')
  await page.getByLabel('氏名（カナ）*').fill(kana)
  await page.getByLabel('生年月日*').fill('19800101')
  await page.getByRole('radio', { name: '女' }).check()
  await page.getByRole('button', { name: '登録する', exact: true }).click()
  const notice = page.getByText(/登録しました。患者ID/)
  await expect(notice).toBeVisible()
  return (await notice.locator('[data-part="registered-number"]').innerText()).trim()
}

/** 段の中の「本日の受付が…あります」の知らせが出た直後の1秒は、送信の押しも Enter も受けない（#1302。patient-today-encounters.md 9.5）。人が読む間に当たる分を待つ。 */
async function readTodaysNotice(page: Page, count: number): Promise<void> {
  await expect(page.getByRole('region', { name: /受付を作る/ }).getByText(`この患者には、本日の受付が${count}件あります。`)).toBeVisible()
  await page.waitForTimeout(1_200)
}

/** existing は、この患者に既にある本日の受付の数（札のボタンの名前が変わる。#1302）。 */
async function accept(page: Page, department: string, existing: number): Promise<void> {
  await page.getByRole('button', { name: existing === 0 ? '受付する' : '受付をもう1つ作る', exact: true }).click()
  const panel = page.getByRole('region', { name: /受付を作る/ })
  await panel.getByRole('radio', { name: department, exact: true }).check()
  await panel.getByLabel('担当医*').selectOption({ index: 1 })
  await panel.getByRole('radio', { name: '再診' }).check()
  if (existing > 0) await readTodaysNotice(page, existing)
  // この患者の本日の予約と受付を読み終えるまで、段は Enter を受け付けない（［受付する］も押せない。AcceptPanel の todaysLoading・checking）。押せるようになってから Enter を押す（#714）
  await expect(panel.getByRole('button', { name: '受付する', exact: true })).toBeEnabled()
  await panel.getByRole('radio', { name: '再診' }).press('Enter')
}

test('REQ-103・REQ-105-1：受付を作り、同じ日・同じ診療科の二つ目は理由を付けて作り、受付一覧で選んだ行を取り消す', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const number = await register(page, kana)

  // 受付を作る（REQ-103 の2・3）。作った後は、患者と受付の中身が残る知らせに出る。
  await accept(page, '内科', 0)
  await expect(page.getByText(new RegExp(`受付しました：患者ID ${number} 架空　受付　内科　担当 .+　再診　\\d\\d:\\d\\d`))).toBeVisible()

  // 札に、いま作った受付が出る（#1302）
  const card = page.getByRole('region', { name: /^本日 / })
  await expect(card.getByText('本日の受付が1件あります。')).toBeVisible()
  await expect(card.getByRole('table', { name: '本日の受付（受付時刻の順）' }).getByRole('row').filter({ hasText: '内科' })).toContainText('受付済み')

  // 同じ日・同じ診療科の二つ目は、理由がなければ作らない（REQ-103 の4）。
  await accept(page, '内科', 1)
  const panel = page.getByRole('region', { name: /受付を作る/ })
  await expect(panel.getByText(/本日すでに同じ診療科（内科）の受付があります/)).toBeVisible()
  await expect(panel.getByRole('button', { name: '理由を付けて受付する' })).toBeDisabled()
  await panel.getByLabel(/二つ目の受付を作るときは/).fill('試験：別の症状で再来院')
  await readTodaysNotice(page, 1) // 409 の後に読み直した知らせ
  await panel.getByRole('button', { name: '理由を付けて受付する' }).click()
  await expect(page.getByText(/受付しました/)).toBeVisible()
  await expect(card.getByText('本日の受付が2件あります。')).toBeVisible()

  // 受付一覧に、この患者の受付が2行、受付済みで出る（REQ-105 の1）。
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  await expect(page.getByText(/時点の内容/)).toBeVisible()
  const rows = page.getByRole('row').filter({ hasText: kana })
  await expect(rows).toHaveCount(2)
  await expect(rows.nth(0)).toContainText(number)
  // 生年月日と、年齢・性別は1つのますの2段（#1310）
  await expect(rows.nth(0).getByText('1980/01/01', { exact: true })).toBeVisible()
  await expect(rows.nth(0).getByText(/^満\d+歳・(男|女|その他|不明)$/)).toBeVisible()
  await expect(rows.nth(0)).toContainText('受付済み')
  await expect(rows.nth(0)).toContainText('―（診察の後）')

  // 2行目を選び、操作の帯に出た患者を取り消す（REQ-103 の5）。理由の欄の Enter では取り消さない。
  await rows.nth(1).click()
  const band = page.getByRole('region', { name: '選んだ行の操作' })
  await expect(band).toContainText(`患者ID ${number}`)
  await band.getByRole('button', { name: '受付を取り消す' }).click()
  const dialog = page.getByRole('dialog', { name: '受付を取り消す' })
  await expect(dialog.getByLabel(/取り消す理由/)).toBeFocused()
  await page.keyboard.type('試験：二つ目は誤り')
  await page.keyboard.press('Enter')
  await expect(dialog).toBeVisible()
  await dialog.getByRole('button', { name: '取消にする' }).click()
  await expect(page.getByText(new RegExp(`受付を取り消しました：患者ID ${number}`))).toBeVisible()
  await expect(rows.nth(1)).toContainText('取消')
  await expect(rows.nth(0)).toContainText('受付済み')
})
