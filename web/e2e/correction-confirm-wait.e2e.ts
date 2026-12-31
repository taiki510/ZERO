// #1486：基本情報の訂正で、確かめの準備（同じ患者を探す検索）の応答を待つ間。本物のブラウザでしか分からない、
// ボタンの位置・2度押し・フォーカス・打った文字と、ほかの窓との重なりを見る（ほかの場面は web/src/patients/correctionConfirmWait.*.test.tsx）。
// 検索は本物のサーバーに送り、応答だけを遅らせる。架空の患者だけを使う（カナは毎回ちがう値にする）。
import { loginByScreen } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
const CONFIRM = '訂正の内容を確かめてください'
const LINK = '同一人物の疑いの印を付ける'

for (const size of [{ width: 1366, height: 768 }, { width: 1920, height: 1080 }]) {
  test(`REQ-208・HZ-191・UI-5-11（#1486。${size.width}×${size.height}）：待つ間は2度押ししてもボタンが動かず、欄に打てない。印の窓を開けば確かめの窓は重ならず、もう一度押すと欄の中身で訂正できる`, async ({ page }) => {
    await page.setViewportSize(size)
    let given = ''
    for (let i = 0; i < 6; i++) given += letters[Math.floor(Math.random() * letters.length)]
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '新しい患者を登録する' }).click()
    await page.getByLabel('氏名（漢字またはアルファベット）*').fill('架空長名字長名字 試験太郎左衛門')
    await page.getByLabel('氏名（カナ）*').fill(`カクウナガミョウジ ${given}`)
    await page.getByLabel('生年月日*').fill('19800101')
    await page.getByRole('radio', { name: '女' }).check()
    await page.getByRole('button', { name: '登録する', exact: true }).click()
    await expect(page.getByText(/登録しました。患者ID/)).toBeVisible()

    await page.getByRole('button', { name: '氏名・生年月日・性別を訂正する' }).click()
    const kana = page.getByLabel('カナ', { exact: true })
    await kana.fill(`カクウナガミョウジ ${given}ン`)
    await page.getByLabel('訂正の理由*').fill('試験：登録時の誤り')

    // 訂正後のカナでの検索だけを、release まで止める（印の窓が開いたときの、今のカナでの検索は止めない）
    const held: (() => void)[] = []
    await page.route('**/api/patients/search', async (route) => {
      if ((route.request().postData() ?? '').includes(`${given}ン`)) await new Promise<void>((resolve) => held.push(resolve))
      await route.continue()
    })
    const release = async () => {
      const answered = page.waitForResponse((r) => r.url().endsWith('/api/patients/search') && (r.request().postData() ?? '').includes(`${given}ン`))
      for (const go of held.splice(0)) go()
      await answered
    }

    const go = page.getByRole('button', { name: '訂正の内容を確かめる' })
    await go.scrollIntoViewIfNeeded()
    const before = await go.boundingBox()
    await go.dblclick()
    await expect(page.getByText('終わるまで書き換えられません。')).toBeVisible()
    await expect(go).toBeFocused()
    const after = await go.boundingBox()
    if (before === null || after === null) throw new Error('ボタンが画面にない')
    expect(Math.abs(after.x - before.x)).toBeLessThan(1)
    expect(Math.abs(after.y - before.y)).toBeLessThan(before.height / 2)
    await expect.poll(() => held.length).toBe(1) // 要求が止める所に届くのは、待つ文が出るより後のことがある
    await kana.click()
    await page.keyboard.type('アアア')
    await expect(kana).toHaveValue(new RegExp(`${given}ン$`))

    await page.getByRole('button', { name: LINK }).click()
    await expect(page.getByRole('dialog', { name: LINK })).toBeVisible()
    await release()
    const notice = page.getByText(/^訂正の確かめへ進んでいません。/)
    await expect(notice).toBeAttached()
    await expect(page.getByRole('dialog')).toHaveCount(1)
    await expect(page.getByLabel('相手の患者ID')).toBeFocused()
    await page.keyboard.press('Escape')
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(notice).toBeInViewport({ ratio: 1 })
    await expect(go).toBeInViewport({ ratio: 1 })

    await go.click()
    await expect.poll(() => held.length).toBe(1)
    await release()
    const dialog = page.getByRole('dialog', { name: CONFIRM })
    await expect(dialog.getByRole('listitem')).toHaveText([new RegExp(`→ カクウナガミョウジ　${given}ン$`)])
    await expect(notice).toHaveCount(0)
    await page.keyboard.press('Escape')
    await expect(go).toBeFocused()
    await go.click()
    await expect.poll(() => held.length).toBe(1)
    await release()
    await dialog.getByRole('button', { name: '訂正する' }).click()
    await expect(page.getByText(/^訂正しました（カナ）。/)).toBeVisible()
    await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(`${given}ン`)
  })
}
