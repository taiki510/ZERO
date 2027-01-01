// 患者の登録・重複の疑い・変更・同一人物の疑いの印を、本物のブラウザと手元で起動したアプリで通す（#87。docs/specs/patients-ui.md 12節）。
// 患者の取り違え・二重登録に関わる流れ（12節の 4・4'・5・6・6'・8（D・E）・9'・10）を残す。架空の患者だけを使う（カナは毎回ちがう値にして、前の実行と混ざらないようにする）。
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

async function fillRegistration(page: Page, kana: string, address: string): Promise<void> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '新しい患者を登録する' }).click()
  await page.getByLabel('氏名（漢字またはアルファベット）*').fill('架空 試験')
  await page.getByLabel('氏名（カナ）*').fill(kana)
  await page.getByLabel('生年月日*').fill('19800101')
  await page.getByRole('radio', { name: '女' }).check()
  await page.getByLabel('郵便番号').fill('1000001')
  await page.getByLabel('住所', { exact: true }).fill(address)
  await page.getByLabel('電話番号').fill('000-0000-0000')
}

/** 患者を探す画面でカナ（先頭から）で探し、見つかった人数を返す（画面の操作として）。 */
async function countByKana(page: Page, kana: string): Promise<number> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '患者を探す（F2）' }).click()
  await page.getByLabel('カナ（先頭から）').fill(kana)
  await page.getByRole('button', { name: '探す', exact: true }).click()
  const status = page.getByRole('status').filter({ hasText: /人見つかりました|条件に合う患者はいません/ })
  await expect(status).toBeVisible()
  const text = await status.innerText()
  const m = /(\d+)人見つかりました/.exec(text)
  return m === null ? 0 : Number(m[1])
}

/** 患者IDで探して開く（画面の操作として）。 */
async function openByNumber(page: Page, number: string): Promise<void> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '患者を探す（F2）' }).click()
  await page.getByLabel('患者ID', { exact: true }).fill(number)
  await page.keyboard.press('Enter')
  await page.getByRole('row', { name: new RegExp(`患者ID ${number}`) }).press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`患者ID ${number}`) })).toBeVisible()
}

/** 次の1回だけ、要求はサーバーに届けて処理させ、応答は画面に届けない（通信が途中で切れたときのまね）。 */
async function dropNextResponse(page: Page, url: string): Promise<void> {
  let dropped = false
  await page.route(url, async (route) => {
    if (route.request().method() !== 'POST' || dropped) return route.fallback()
    dropped = true
    await route.fetch()
    await route.abort('failed')
  })
}

async function registeredNumber(page: Page): Promise<string> {
  const notice = page.getByText(/登録しました。患者ID/)
  await expect(notice).toBeVisible()
  return (await notice.locator('[data-part="registered-number"]').innerText()).trim()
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
  // 保険と予約の札も読むだけにする（#1499・HZ-005。職種と札ごとの確かめは compareReadOnly.acceptance.test.tsx）。
  await expect(page.getByText('今はここで記録・変更できません。先に、同じ人かどうかを決めてください。')).toHaveCount(2)
  await expect(page.getByRole('button', { name: '主保険を記録する' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: '予約を作る' })).toHaveCount(0)
  await compare.getByRole('button', { name: '別の人だった：登録に戻る' }).click()
  await expect(page.getByText('開いて確かめた：別の人')).toBeVisible()
  // 別人と決めた候補の氏名・切り替えの知らせを、帯2に残さない（画面のレビューの必須2。UI-3-7）。
  const registeringBanner = page.getByRole('region', { name: '開いている患者' })
  await expect(registeringBanner).toContainText('新しい患者を登録しています')
  await expect(registeringBanner).not.toContainText('患者を切り替えました')

  // 別人として登録する（REQ-202 の2）。候補の画面が出た直後1秒の押しは受けない（#820 の画面の設計6節）ので、読む間を置いてから押す。
  await page.waitForTimeout(1200)
  await page.getByRole('button', { name: '別人として登録する' }).click()
  const second = await registeredNumber(page)
  expect(second).not.toBe(first)
  await expect(page.getByText(new RegExp(`別人として登録（確かめた候補：患者ID ${first}）`))).toBeVisible()
  // 段を終えて開いた患者には、記録の操作が出る（上の「出ない」が、名前の違いや権限で通っていないことも確かめる）。
  await expect(page.getByRole('button', { name: '主保険を記録する' })).toBeVisible()
  await expect(page.getByRole('button', { name: '予約を作る' })).toBeVisible()

  // 連絡先の変更は、識別の項目を消さない（REQ-208 の1）。
  await page.getByRole('button', { name: '住所・電話番号を変更する' }).click()
  await page.getByLabel('住所', { exact: true }).fill('架空県架空市7-7')
  await page.getByRole('button', { name: '保存する' }).click()
  await expect(page.getByText('保存しました（住所・電話番号）。')).toBeVisible()
  const basic = page.getByRole('region', { name: '患者の情報', exact: true })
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

test("12節の6'・6・8：応答が届かなくても同じ内容で送り直して1人・1版だけ。二度押しでも1人だけ。訂正は住所・電話番号を消さない", async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')

  // 6'：登録の応答を落とす。入力は変えられず、［登録されたか確かめる］で同じ内容を送り直すと、患者は1人だけ。
  const kana = uniqueKana()
  await dropNextResponse(page, '**/api/patients')
  await register(page, kana, '架空県架空市2-2')
  await expect(page.getByText(/登録できたかどうか確かめられませんでした/)).toBeVisible()
  await expect(page.getByLabel('氏名（カナ）*')).toBeDisabled()
  await page.getByRole('button', { name: '登録されたか確かめる' }).click()
  const number = await registeredNumber(page)

  // 6'：連絡先の変更の応答を落とす。［保存されたか確かめる］で送り直しても、版は1つだけ増える。
  await dropNextResponse(page, '**/api/patients/*/demographics-versions')
  await page.getByRole('button', { name: '住所・電話番号を変更する' }).click()
  await page.getByLabel('住所', { exact: true }).fill('架空県架空市8-8')
  await page.getByRole('button', { name: '保存する' }).click()
  await expect(page.getByText(/保存できたかどうか確かめられませんでした/)).toBeVisible()
  await page.getByRole('button', { name: '保存されたか確かめる' }).click()
  await expect(page.getByText('保存しました（住所・電話番号）。')).toBeVisible()
  const history = page.getByRole('region', { name: '変更・訂正の履歴' })
  await expect(history.getByRole('row').filter({ hasText: '架空県架空市8-8' })).toHaveCount(1)

  // 8 の E：氏名を訂正しても、住所・電話番号は消えない。
  await page.getByRole('button', { name: '氏名・生年月日・性別を訂正する' }).click()
  await page.getByLabel('氏名', { exact: true }).fill('架空 訂正')
  await page.getByLabel('訂正の理由*').fill('試験：登録時の漢字の誤り')
  await page.getByRole('button', { name: '訂正の内容を確かめる' }).click()
  const confirm = page.getByRole('dialog', { name: '訂正の内容を確かめてください' })
  // カナ・生年月日・性別は変えていないので、E2 には氏名だけが出る（画面のレビューの必須1）。
  await expect(confirm.getByRole('listitem')).toHaveCount(1)
  await confirm.getByRole('button', { name: '訂正する' }).click()
  await expect(page.getByText(/訂正しました（氏名）。/)).toBeVisible()
  const basic = page.getByRole('region', { name: '患者の情報', exact: true })
  await expect(basic).toContainText('架空　訂正')
  await expect(basic).toContainText('架空県架空市8-8')
  await expect(basic).toContainText('00000000000')

  expect(await countByKana(page, kana)).toBe(1)
  await expect(page.getByRole('row', { name: new RegExp(`患者ID ${number}`) })).toBeVisible()

  // 6：［登録する］を二度押ししても、患者は1人だけ。
  const twice = uniqueKana()
  await fillRegistration(page, twice, '架空県架空市3-3')
  await page.getByRole('button', { name: '登録する', exact: true }).dblclick()
  await registeredNumber(page)
  expect(await countByKana(page, twice)).toBe(1)
})

test("12節の5・9'：別のタブで同じ人が先に登録されたら「増えた」を出す。2つのタブで別の患者を開き、片方の保存がもう片方に書かれない", async ({ page, context }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  await register(page, kana, '架空県架空市1-1')
  const first = await registeredNumber(page)

  // 5：タブ1で同じ人を登録しようとして B2 にいる間に、タブ2で同じカナ・生年月日の人を別人として登録する。
  await register(page, kana, '架空県架空市1-2')
  await expect(page.getByRole('heading', { name: /まだ登録していません/ })).toBeVisible()

  const other = await context.newPage()
  await other.goto('/')
  await register(other, kana, '架空県架空市1-3')
  await expect(other.getByRole('heading', { name: /まだ登録していません/ })).toBeVisible()
  await other.waitForTimeout(1200) // 候補の画面が出た直後1秒の押しは受けない（#820 の画面の設計6節）
  await other.getByRole('button', { name: '別人として登録する' }).click()
  const second = await registeredNumber(other)

  // タブ1で別人として登録しようとすると、まだ登録せず、増えた候補に印を付けて確かめ直させる。
  await page.getByRole('button', { name: '別人として登録する' }).click()
  await expect(page.getByText(new RegExp(`確かめている間に、同じカナ・生年月日の患者が増えました（患者ID ${second}）`))).toBeVisible()
  await expect(page.getByRole('row', { name: new RegExp(`患者ID ${second}`) }).getByText('増えた')).toBeVisible()
  await expect(page.getByRole('row', { name: new RegExp(`患者ID ${first}`) }).getByText('増えた')).toHaveCount(0)
  expect(await countByKanaAfterLeaving(page, kana)).toBe(2)

  // 9'：タブ1で1人目、タブ2で2人目を開き、それぞれ住所を変える。互いの患者には書かれない。
  await openByNumber(page, first)
  await expect(other.getByRole('heading', { name: new RegExp(`患者ID ${second}`) })).toBeVisible()
  await page.getByRole('button', { name: '住所・電話番号を変更する' }).click()
  await page.getByLabel('住所', { exact: true }).fill('架空県架空市タブ1')
  await page.getByRole('button', { name: '保存する' }).click()
  await expect(page.getByText('保存しました（住所・電話番号）。')).toBeVisible()
  await other.getByRole('button', { name: '住所・電話番号を変更する' }).click()
  await other.getByLabel('住所', { exact: true }).fill('架空県架空市タブ2')
  await other.getByRole('button', { name: '保存する' }).click()
  await expect(other.getByText('保存しました（住所・電話番号）。')).toBeVisible()

  await openByNumber(page, first)
  const basic = page.getByRole('region', { name: '患者の情報', exact: true })
  await expect(basic).toContainText('架空県架空市タブ1')
  await expect(page.getByRole('region', { name: '変更・訂正の履歴' })).not.toContainText('架空県架空市タブ2')
  await openByNumber(page, second)
  await expect(basic).toContainText('架空県架空市タブ2')
  await expect(page.getByRole('region', { name: '変更・訂正の履歴' })).not.toContainText('架空県架空市タブ1')
  await other.close()
})

/** 登録の途中（B2）から患者を探す画面へ移り（入力を捨てる確かめを通す）、カナで探した人数を返す。 */
async function countByKanaAfterLeaving(page: Page, kana: string): Promise<number> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '患者を探す（F2）' }).click()
  await page.getByRole('dialog', { name: '画面を移る前に確かめてください' }).getByRole('button', { name: '入力を捨てて移る' }).click()
  return countByKana(page, kana)
}
