// 業務画面の枠（帯1・システム状態）を、本物のブラウザと手元で起動したアプリで確かめる通し試験（#185、リスクA。qa が実装より先に書いた）。
// 根拠：docs/specs/ui-guidelines.md の UI-2-2・UI-2-3・UI-2-7・UI-7-1・10節、docs/specs/authentication.md 3.4・3.5節。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e。
import { expect, test } from './support/test.ts'
import { loginByScreen, unlockByScreen } from './support/devApp.ts'

const sizes = [
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
]

test('UI-2-3・NFR-012：「ロック」を押して再読み込みしても、別のタブで開いても、ロック画面に戻り、再認証で業務画面に戻る', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-nurse')
  const header = page.getByRole('banner')
  await expect(header.getByRole('button', { name: 'ロック' })).toBeVisible()

  await header.getByRole('button', { name: 'ロック' }).click()
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  await expect.poll(async () => ((await (await page.request.get('/api/auth/session')).json()) as { locked?: boolean }).locked).toBe(true)

  await page.reload()
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  await expect(page.getByRole('form', { name: 'ログイン' })).toHaveCount(0)

  const other = await page.context().newPage()
  await other.goto('/')
  await expect(other.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  await other.close()

  await unlockByScreen(page, 'dev-nurse')
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toHaveCount(0)
  await expect(page.getByRole('banner').getByRole('button', { name: 'ログアウト' })).toBeVisible()
})

test('UI-2-2：帯1に利用者の氏名と、サーバーが返す職種が出る', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-nurse')

  const header = page.getByRole('banner')
  await expect(header).toContainText('架空 看護師')
  // 氏名「架空 看護師」とは別に、職種の「看護師」が出ること（氏名だけで通らないよう、2回出ることを確かめる）
  expect(((await header.innerText()).match(/看護師/g) ?? []).length).toBeGreaterThanOrEqual(2)
  // 職種は氏名とは別の要素として出る。
  await expect(header.getByText('職種：看護師', { exact: true })).toBeVisible()
  await expect(header).not.toContainText('医師')
  const session = (await (await page.request.get('/api/auth/session')).json()) as { roles?: string[] }
  expect(session.roles).toEqual(['nurse'])
})

test('UI-2-3・UI-7-1：キーボードだけで「ログアウト」でき、サーバーのセッションが終わる（再読み込みしてもログイン画面）', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')

  const logout = page.getByRole('banner').getByRole('button', { name: 'ログアウト' })
  await logout.focus()
  await expect(logout).toBeFocused()
  await page.keyboard.press('Enter')

  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
  expect((await page.request.get('/api/auth/session')).status()).toBe(401)
  await page.reload()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
})

test('UI-7-1：Tab だけで帯1の「ロック」に届き、Space で押せる', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')

  const lock = page.getByRole('banner').getByRole('button', { name: 'ロック' })
  for (let i = 0; i < 30 && !(await lock.evaluate((el) => el === document.activeElement)); i++) await page.keyboard.press('Tab')
  await expect(lock).toBeFocused()
  await page.keyboard.press('Space')
  await expect(page.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
})

for (const size of sizes) {
  test(`UI-2-7：${size.width}×${size.height} で、本体が帯と左端をそろえ、画面の幅を使い、帯が上に留まる`, async ({ page }) => {
    await page.setViewportSize(size)
    await page.goto('/')
    await loginByScreen(page, 'dev-doctor')
    // ログインの直後の行き先は職種ごとの画面になった（医師は受付一覧。experience-design.md 3.5、#819）。
    // ここでは本体の区画が1つの画面（システムの状態）で確かめるので、帯1の［システムの状態］から開く。
    await page.getByRole('banner').getByRole('button', { name: 'システムの状態' }).click()
    await expect(page.getByRole('heading', { name: 'システム状態' })).toBeVisible()

    const header = page.getByRole('banner')
    const main = page.getByRole('main')
    await expect(main).toBeVisible()
    const h = (await header.boundingBox())!
    const m = (await main.boundingBox())!
    const nav = (await page.getByRole('navigation', { name: '業務の行き先' }).boundingBox())!

    // 帯と、左端の部品（行き先の一覧）の左端がそろう。本体は残りの幅の大半を使う（中央に細く寄らない）。
    expect(Math.abs(nav.x - h.x)).toBeLessThanOrEqual(24)
    expect(m.x + m.width).toBeGreaterThan(size.width * 0.9)
    expect(m.width).toBeGreaterThan((size.width - nav.width) * 0.8)

    // 帯1と帯2（header 全体）の高さは、1366×768 で画面の高さの4分の1以下。
    if (size.width === 1366) expect(h.height).toBeLessThanOrEqual(768 / 4)

    // 下までスクロールしても帯は上に留まる。ホーム画面は画面の高さに収まることがあり、そのままでは
    // スクロールが起きず何もしなくても通るので、本体の末尾に高い空の要素を足して、本体が実際に
    // スクロールできることを先に確かめる（PR #260 のレビューの推奨3）。
    // #666：器（experience-design.md 3.1）ではページ全体をスクロールさせず、本体の区画の中でスクロールする。
    // そのため、ページ（window）でなく本体の区画のスクロールで確かめ、ページはスクロールしないことも確かめる。
    await main.evaluate((el) => {
      const spacer = document.createElement('div')
      spacer.style.height = '3000px'
      el.appendChild(spacer)
    })
    expect(await main.evaluate((el) => el.scrollHeight > el.clientHeight)).toBe(true)
    await page.mouse.move(size.width / 2, size.height - 100)
    await page.mouse.wheel(0, 5000)
    await expect.poll(() => main.evaluate((el) => el.scrollTop)).toBeGreaterThan(0)
    const after = (await header.boundingBox())!
    expect(Math.abs(after.y)).toBeLessThanOrEqual(1)
    expect(await page.evaluate(() => window.scrollY)).toBe(0)
  })
}

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 5; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

// 帯2がいちばん高くなるのは患者を開いたとき（氏名・かな・生年月日など）なので、その状態でも高さを確かめる（PR #260 のレビューの推奨2）。
// 架空の患者を登録すると、その患者が開いた状態になる。
test('UI-2-7・UI-2-1：1366×768 で患者を開いた状態でも、帯1と帯2は画面の高さの4分の1以下で、スクロールしても上に留まる', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')

  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '新しい患者を登録する' }).click()
  await page.getByLabel('氏名（漢字またはアルファベット）*').fill('架空 試験')
  await page.getByLabel('氏名（カナ）*').fill(uniqueKana())
  await page.getByLabel('生年月日*').fill('19800101')
  await page.getByRole('radio', { name: '女' }).check()
  await page.getByLabel('郵便番号').fill('1000001')
  await page.getByLabel('住所', { exact: true }).fill('架空県架空市1-2-3')
  await page.getByLabel('電話番号').fill('000-0000-0000')
  await page.getByRole('button', { name: '登録する', exact: true }).click()
  await expect(page.getByText(/登録しました。患者ID/)).toBeVisible()
  const patientBanner = page.getByRole('region', { name: '開いている患者' })
  await expect(patientBanner).toContainText('架空 試験')

  const header = page.getByRole('banner')
  const before = (await header.boundingBox())!
  expect(before.height).toBeLessThanOrEqual(768 / 4)

  // 本体が実際にスクロールできることを先に確かめる（できないと、何もしなくても帯は上に留まって見える）。
  // #666：器（experience-design.md 3.1）ではページ全体をスクロールさせず、本体の区画の中でスクロールするので、本体の区画で確かめる。
  // #820：患者の画面は、本体の中で見出しの行を留め、その下の中身の区画だけを送る（UI-3-7）。本体（main）そのものは送られないので、
  // 「患者の情報」の札を実際に送る区画（いちばん近い、縦に送れる祖先）で確かめる。
  const main = page.getByRole('main')
  const area = await main.getByRole('region', { name: '患者の情報' }).evaluateHandle((el) => {
    let n = el.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowY)) n = n.parentElement
    if (n === null || n.closest('main') === null) throw new Error('札を送る区画が、本体の中にない')
    return n
  })
  expect(await area.evaluate((el) => el.scrollHeight > el.clientHeight)).toBe(true)
  await page.mouse.move(683, 600)
  await page.mouse.wheel(0, 5000)
  await expect.poll(() => area.evaluate((el) => el.scrollTop)).toBeGreaterThan(0)
  const after = (await header.boundingBox())!
  expect(Math.abs(after.y)).toBeLessThanOrEqual(1)
  expect(after.height).toBe(before.height)
  expect(await page.evaluate(() => window.scrollY)).toBe(0)
  await expect(patientBanner).toBeInViewport({ ratio: 1 })
  // 患者の画面の見出しの行も、中身を送っても留まる
  await expect(main.getByRole('heading', { level: 1 })).toBeInViewport({ ratio: 1 })
})

test('UI-6-2：システム状態の「状態」は日本語で出る', async ({ page }) => {
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  // システムの状態は、ログインの直後の画面から帯1の［システムの状態］に移した（experience-design.md 3.5、#819）
  await page.getByRole('banner').getByRole('button', { name: 'システムの状態' }).click()
  const panel = page.getByRole('region', { name: 'システム状態' })
  await expect(panel).toContainText('正常')
  await expect(panel).not.toContainText(/\bok\b/)
})
