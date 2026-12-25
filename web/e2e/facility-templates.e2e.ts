// 医療機関のテンプレートの通し試験（#992、REQ-304。docs/specs/record-templates.md 14.12 の TV-18・TV-25・TV-26）。架空の患者と文だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e facility-templates
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { snap } from './support/album.ts'

test.use({ viewport: { width: 1366, height: 768 } })

type Json = Record<string, unknown>

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  expect(response.status(), `${method} ${path} ${text}`).toBeLessThan(400)
  return (text === '' ? {} : JSON.parse(text)) as Json
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

const suffix = () => String(Math.floor(Math.random() * 1_000_000)).padStart(6, '0')
const pattern = (name: string) => new RegExp(name.replace(/[（）]/g, '.'))
const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const nameField = (page: Page) => page.getByRole('textbox', { name: '名前' })
const saveButton = (page: Page) => page.getByRole('button', { name: 'テンプレートを保存する' })
const wholly = (locator: Locator) => expect(locator).toBeInViewport({ ratio: 1 })

async function openFacility(page: Page): Promise<void> {
  await nav(page).getByRole('button', { name: '医療機関のテンプレート' }).click()
  await expect(page.getByRole('heading', { level: 1, name: '医療機関のテンプレート' })).toBeVisible()
}

async function prepareVisit(page: Page): Promise<string> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as unknown as {
    departments: { id: string; name: string }[]
    physicians: { staffId: string; displayName: string }[]
  }
  const letters = 'アイウエオカキクケコサシスセソ'
  const kana = Array.from({ length: 6 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')
  const patient = await apiOk(page, 'POST', '/api/patients', {
    requestId: crypto.randomUUID(),
    name: '架空　医療機関テンプレ',
    nameKana: `カクウ　${kana}`,
    birthDate: '1970-04-01',
    sex: 'female',
    postalCode: null,
    address: null,
    phone: null,
  })
  await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: patient.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  return String(patient.patientNumber).padStart(7, '0')
}

/** 診察画面の［テンプレート］の窓を開き、名前で絞った候補を返す。 */
async function candidates(page: Page, number: string, name: string): Promise<{ dialog: Locator; option: Locator }> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: number })
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${number}`) })).toBeVisible()
  const start = page.getByRole('button', { name: '診察を始める' }).first()
  if (await start.isVisible()) await start.click()
  await page.getByRole('button', { name: 'テンプレート', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: 'テンプレートを記録に入れる' })
  await expect(dialog.getByRole('combobox', { name: 'テンプレートを選ぶ' })).toBeVisible()
  await dialog.getByRole('combobox', { name: 'テンプレートを選ぶ' }).fill(name)
  return { dialog, option: dialog.getByRole('option', { name: pattern(name) }) }
}

test('#992 の TV-18：管理者が作る・名前を変える・使わないにすると、医師の窓に反映される', async ({ page }) => {
  test.setTimeout(240_000)
  const name = `院内の型（架空${suffix()}）`
  const renamed = `改名した型（架空${suffix()}）`
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const number = await prepareVisit(page)
  await logout(page)

  await loginByScreen(page, 'dev-admin', { exact: true })
  await openFacility(page)
  await page.getByRole('button', { name: '新しいテンプレートを作る' }).click()
  await page.getByRole('combobox', { name: '使う場所' }).selectOption('physician_soap')
  await nameField(page).fill(name)
  await page.getByRole('button', { name: '決まった文を足す' }).click()
  await page.getByRole('textbox', { name: '文' }).fill('院内で決めた説明をした（架空）')
  await saveButton(page).click()
  await expect(page.getByText(/^保存しました（/)).toBeVisible()
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  let found = await candidates(page, number, name)
  await expect(found.option).toBeVisible()
  await expect(found.option.getByText('医療機関', { exact: true })).toBeVisible()
  await page.keyboard.press('Escape')
  await logout(page)

  await loginByScreen(page, 'dev-admin', { exact: true })
  await openFacility(page)
  await page.getByRole('row', { name: pattern(name) }).click()
  await expect(nameField(page)).toHaveValue(name)
  await nameField(page).fill(renamed)
  await saveButton(page).click()
  await expect(page.getByText(/^保存しました（/)).toBeVisible()
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  found = await candidates(page, number, renamed)
  await expect(found.option).toBeVisible()
  await page.keyboard.press('Escape')
  await logout(page)

  await loginByScreen(page, 'dev-admin', { exact: true })
  await openFacility(page)
  await page.getByRole('row', { name: pattern(renamed) }).click()
  await expect(nameField(page)).toHaveValue(renamed)
  await page.getByRole('checkbox', { name: '診察画面で使う' }).uncheck()
  await saveButton(page).click()
  await expect(page.getByText(/^保存しました（/)).toBeVisible()
  await expect(page.getByRole('row', { name: pattern(renamed) })).toContainText('使わない')
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  found = await candidates(page, number, renamed)
  await expect(found.dialog.getByText(/に合うテンプレートはありません/)).toBeVisible()
  await expect(found.option).toBeHidden()
})

test('#992 の TV-25：衝突の後の2つのボタンを2回押しても、2回目が別の操作に当たらない', async ({ page }) => {
  test.setTimeout(240_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-admin', { exact: true })
  const name = `二度押しの型（架空${suffix()}）`
  const items = Array.from({ length: 8 }, (_, i) => ({ section: 'subjective', kind: 'text', body: `架空の文${i + 1}` }))
  const created = await apiOk(page, 'POST', '/api/admin/record-templates', { requestId: crypto.randomUUID(), target: 'physician_soap', name, displayOrder: 1, active: true, items })
  let puts = 0
  let delay = 0
  await page.route('**/api/admin/record-templates/*', async (route) => {
    if (route.request().method() !== 'PUT') return route.fallback()
    puts++
    await new Promise((resolve) => setTimeout(resolve, delay))
    await route.fallback()
  })
  await openFacility(page)
  await page.getByRole('row', { name: pattern(name) }).click()
  await expect(nameField(page)).toHaveValue(name)

  let revision = 1
  let n = 0
  for (const label of ['この入力で保存する', '保存されている内容で直し始める']) {
    for (const slow of [0, 1500]) {
      for (const at of [0.5, 0.06, 0.94]) {
        const where = `${label}・遅れ${slow}・${at}`
        delay = 0
        await apiOk(page, 'PUT', `/api/admin/record-templates/${String(created.templateId)}`, { name, displayOrder: 1, active: true, expectedRevision: revision++, items })
        await page.getByRole('textbox', { name: '並び順' }).fill(String(++n + 1))
        await saveButton(page).click()
        await page.getByRole('button', { name: '保存されている内容を見る' }).click()
        const button = page.getByRole('button', { name: label })
        await expect(button).toBeEnabled()
        delay = slow
        const before = puts
        const box = (await button.boundingBox())!
        const point = { x: box.x + box.width * at, y: box.y + box.height / 2 }
        await page.mouse.click(point.x, point.y)
        await page.waitForTimeout(150)
        await page.mouse.click(point.x, point.y)
        const done = label === 'この入力で保存する' ? 'この入力で保存しました。' : '保存されている内容を入れました。直してから保存してください。'
        await expect(page.getByText(done)).toBeVisible()
        await page.waitForTimeout(200)
        expect(puts - before, where).toBe(label === 'この入力で保存する' ? 1 : 0)
        if (label === 'この入力で保存する') revision++
        await expect(page.getByRole('group', { name: /^項目 / }), where).toHaveCount(8)
        // 同じ高さの枠が残っている：ボタンは同じ場所にある。
        const after = (await button.boundingBox())!
        expect({ x: after.x, y: after.y }, where).toEqual({ x: box.x, y: box.y })
      }
    }
  }
})

test('#992 の TV-26：案内・保存・帯の文が見え、名前などの行が1段に収まる', async ({ page }) => {
  test.setTimeout(240_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-admin', { exact: true })
  const long = `長い名前の型${'あ'.repeat(50)}`.slice(0, 44) + suffix()
  const many = `50項目の型（架空${suffix()}）`
  const items = Array.from({ length: 50 }, (_, i) => ({ section: 'subjective', kind: 'number', label: `架空の項目${i + 1}`, unit: 'kg', decimalPlaces: 1 }))
  const text = [{ section: 'subjective', kind: 'text', body: '架空の文' }]
  await apiOk(page, 'POST', '/api/admin/record-templates', { requestId: crypto.randomUUID(), target: 'physician_soap', name: long, displayOrder: 0, active: false, items: text })
  const created = await apiOk(page, 'POST', '/api/admin/record-templates', { requestId: crypto.randomUUID(), target: 'physician_soap', name: many, displayOrder: 0, active: true, items })
  await openFacility(page)

  const footnote = page.getByText('保存すると、次に開いた職員から新しい中身になります。これまでの記録は変わりません。')
  const guides = () => page.getByRole('list').filter({ hasText: '患者の氏名・患者ID や' }).getByRole('listitem')
  const seen = async (where: string) => {
    for (const line of await guides().all()) await expect(line, where).toBeInViewport({ ratio: 1 })
    await expect(guides(), where).toHaveCount(3)
    await wholly(saveButton(page))
    await wholly(footnote)
  }
  let revision = 1
  for (const size of [
    { width: 1366, height: 660 },
    { width: 1366, height: 768 },
    { width: 1920, height: 1080 },
  ]) {
    await page.setViewportSize(size)
    const where = `${size.width}x${size.height}`
    // 使う場所を選んで項目を1つ足した新しいもの：名前などの行は1段。
    for (const target of ['physician_soap', 'nutrition_guidance', 'preinterview_interview']) {
      await page.getByRole('button', { name: '新しいテンプレートを作る' }).click()
      await page.getByRole('combobox', { name: '使う場所' }).selectOption(target)
      await page.getByRole('button', { name: '決まった文を足す' }).click()
      await page.getByRole('textbox', { name: '文' }).fill('架空の文')
      await page.getByRole('textbox', { name: '文' }).evaluate((e) => e.blur())
      await page.getByRole('region', { name: 'テンプレートの入力' }).evaluate((e) => e.scrollTo(0, 0))
      const tops = await Promise.all(
        [page.getByRole('combobox', { name: '使う場所' }), nameField(page), page.getByRole('textbox', { name: '並び順' })].map(async (l) => (await l.boundingBox())!.y),
      )
      expect(Math.max(...tops) - Math.min(...tops), `${where} ${target} の1段`).toBeLessThan(4)
      // チェックは、画面 TP と同じく欄の見出しの高さにそろう。見出しの上から欄の下までの1段の中にある。
      const check = (await page.getByRole('checkbox', { name: /で使う$/ }).boundingBox())!
      const input = (await nameField(page).boundingBox())!
      expect(check.y, `${where} ${target} のチェックが次の段に折れていない`).toBeLessThan(input.y + input.height)
      await seen(`${where} 新しい ${target}`)
      await snap(page, `facility-template-new-${target.split('_')[0]}-${size.height}`)
      await page.getByRole('row', { name: pattern(many) }).click()
      await page.getByRole('button', { name: '入力を捨てて開く' }).click()
      await expect(nameField(page)).toHaveValue(many)
    }
    // 50項目の既にあるもの。
    await seen(`${where} 50項目`)
    await snap(page, `facility-template-50-${size.height}`)
    // 衝突の知らせが出ている間。
    await apiOk(page, 'PUT', `/api/admin/record-templates/${String(created.templateId)}`, { name: many, displayOrder: 0, active: true, expectedRevision: revision++, items })
    await page.getByRole('textbox', { name: '並び順' }).fill('1')
    await saveButton(page).click()
    await page.getByRole('button', { name: '保存されている内容を見る' }).click()
    await expect(page.getByRole('button', { name: 'この入力で保存する' })).toBeVisible()
    await wholly(page.getByRole('button', { name: 'この入力で保存する' }))
    await wholly(saveButton(page))
    await wholly(footnote)
    await snap(page, `facility-template-conflict-${size.height}`)
    await page.getByRole('button', { name: '保存されている内容で直し始める' }).click()
    await page.getByRole('textbox', { name: '並び順' }).fill('0')
    await saveButton(page).click()
    await expect(page.getByText(/^保存しました（/)).toBeVisible()
    revision++
  }
})
