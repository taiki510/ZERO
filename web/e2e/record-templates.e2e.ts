// 記録のテンプレートの通し試験（#547、REQ-304。docs/specs/record-templates.md 14節と 14.12 の TV-1・TV-3・TV-6）。架空の患者と文だけを使う。
// 医師が自分のテンプレートを画面で作る → 診察画面で呼び出して入れる → 確定する → 確定した記録に文が残る → テンプレートを書き換えても記録は変わらない。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e record-templates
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

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホ'
const pick = (n: number) => Array.from({ length: n }, () => letters[Math.floor(Math.random() * letters.length)]).join('')
const suffix = () => String(Math.floor(Math.random() * 1_000_000)).padStart(6, '0')

type Visit = { number: string; encounterId: string; patientId: string; birthDate: string }
// TV-1 の患者：氏名14字・カナ22字（カナの終わりの4字は実行ごとに変える）。
const longName = '架空長名　試験用テンプレ者氏'
const longKana = 'カクウナガイ　テンプレートシケンヨウ'

async function prepareVisit(page: Page): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as unknown as {
    departments: { id: string; name: string }[]
    physicians: { staffId: string; displayName: string }[]
  }
  const birthDate = `19${50 + Math.floor(Math.random() * 40)}-0${1 + Math.floor(Math.random() * 9)}-1${Math.floor(Math.random() * 9)}`
  const patient = await apiOk(page, 'POST', '/api/patients', {
    requestId: crypto.randomUUID(),
    name: longName,
    nameKana: `${longKana}${pick(4)}`,
    birthDate,
    sex: 'male',
    postalCode: null,
    address: null,
    phone: null,
  })
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(),
    patientId: patient.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'first',
    identityLinkAcknowledged: false,
  })
  return { birthDate, number: String(patient.patientNumber).padStart(7, '0'), encounterId: String(encounter.encounterId), patientId: String(patient.patientId) }
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const field = (page: Page, letter: 'S' | 'O' | 'A' | 'P') => page.getByRole('textbox', { name: new RegExp(`^${letter}（`) })

async function openExam(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: visit.number })
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${visit.number}`) })).toBeVisible()
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
  // ［状態を戻す］は、始めた後の受付の読み直しが終わってから見出しの行に出て、行が少し高くなる（欄は約1px 低くなる）。
  // 出る前に欄の高さを測ると、テンプレートを入れて縮んだように見えるので、出るのを待つ（#714。exam-frame.e2e.ts と同じ）。
  await expect(page.getByRole('button', { name: '状態を戻す' })).toBeVisible()
}

/** 画面の配置が決まるまで待つ。記録の面と指示の面の割り当ては ResizeObserver で決まるので、画面の大きさを変えた直後は前の大きさの割り当てが残る。 */
const settled = (page: Page) => page.evaluate(() => new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))))

/** 欄の高さ（配置が決まってから測る）。 */
async function fieldHeights(page: Page, letters: readonly ('S' | 'O' | 'A' | 'P')[]): Promise<number[]> {
  await settled(page)
  return Promise.all(letters.map(async (l) => (await field(page, l).boundingBox())!.height))
}

/** 窓で名前を打って絞り込み、候補が出てから Enter で選ぶ（キーボードだけ）。 */
async function choose(dialog: Locator, name: string): Promise<void> {
  const picker = dialog.getByRole('combobox', { name: 'テンプレートを選ぶ' })
  await picker.fill(name)
  await expect(dialog.getByRole('option', { name: new RegExp(name.replace(/[（）]/g, '.')) })).toBeVisible()
  await picker.press('Enter')
}

/** 画面に出る生年月日と年齢（日本時間の今日で数える）。 */
function birthText(birthDate: string): string {
  const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Tokyo' }).format(new Date())
  const age = Number(today.slice(0, 4)) - Number(birthDate.slice(0, 4)) - (today.slice(5) < birthDate.slice(5) ? 1 : 0)
  return `${birthDate.replaceAll('-', '/')}（満${age}歳）`
}

/** 要素が、画面の中に全部見えている。 */
const wholly = (locator: Locator) => expect(locator).toBeInViewport({ ratio: 1 })

test('REQ-304・#547：自分のテンプレートを作り、診察で入れて確定する。テンプレートを書き換えても記録は変わらない', async ({ page }) => {
  test.setTimeout(240_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const name = `定期受診（架空${suffix()}）`

  // 画面で作る。
  await nav(page).getByRole('button', { name: '記録のテンプレート' }).click()
  await page.getByRole('button', { name: '新しいテンプレートを作る' }).click()
  // 医師は使う場所が2つあるので、作るときに選ぶ（#993）。
  await page.getByRole('combobox', { name: '使う場所' }).selectOption('physician_soap')
  await page.getByRole('textbox', { name: '名前' }).fill(name)
  const item = (n: number) => page.getByRole('group', { name: `項目 ${n}` })
  await page.getByRole('button', { name: '選択肢の項目を足す' }).click()
  await item(1).getByRole('textbox', { name: '見出し' }).fill('喫煙')
  await item(1).getByRole('textbox', { name: '選択肢（1行に1つ）' }).fill('なし\nあり')
  await page.getByRole('button', { name: '数値の項目を足す' }).click()
  await item(2).getByRole('textbox', { name: '見出し' }).fill('歩数')
  await item(2).getByRole('combobox', { name: '単位' }).selectOption('{steps}/d')
  await page.getByRole('button', { name: '決まった文を足す' }).click()
  await item(3).getByRole('combobox', { name: '入れる欄' }).selectOption('objective')
  await item(3).getByRole('textbox', { name: '文' }).fill('胸部：ラ音なし（架空）')
  await page.getByRole('button', { name: 'テンプレートを保存する' }).click()
  await expect(page.getByText(/^保存しました（/)).toBeVisible()

  // 診察で入れる。
  await openExam(page, visit)
  await field(page, 'S').fill('前から書いていた訴え（架空）')
  const heights = () => fieldHeights(page, ['S', 'O', 'A', 'P'])
  const before = await heights()
  await page.getByRole('button', { name: 'テンプレート', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: 'テンプレートを記録に入れる' })
  await choose(dialog, name)
  await expect(dialog.getByRole('button', { name: '記録に入れる' })).toBeDisabled()
  await dialog.getByRole('radio', { name: 'なし' }).check()
  await dialog.getByRole('textbox', { name: '歩数' }).fill('6000')
  await dialog.getByRole('checkbox', { name: 'この文を入れる' }).check()
  await dialog.getByRole('button', { name: '記録に入れる' }).click()
  await expect(dialog).toBeHidden()
  await expect(field(page, 'S')).toHaveValue(/前から書いていた訴え（架空）\n喫煙：なし\n歩数：6000 歩\/日/)
  await expect(field(page, 'O')).toHaveValue('胸部：ラ音なし（架空）')
  await expect(field(page, 'S')).toBeFocused()

  // TV-3 のうち S・O だけに足した場合（4欄と引用4件の状態は、下の TV-3 の試験）：入れた後も4欄の高さは縮まず、記録の面の見出しの行は、2つのボタンまで1行に収まる（診療の日時の［直す］と同じ行）。
  for (const height of [768, 660]) {
    await page.setViewportSize({ width: 1366, height })
    const middle = async (name: string) => {
      const box = (await page.getByRole('button', { name, exact: true }).boundingBox())!
      return box.y + box.height / 2
    }
    const line = await middle('直す')
    for (const button of ['入れる前に戻す', 'テンプレート']) {
      expect(Math.abs((await middle(button)) - line), `${height}：${button}`).toBeLessThan(4)
      await wholly(page.getByRole('button', { name: button, exact: true }))
    }
  }
  await page.setViewportSize({ width: 1366, height: 768 })
  const after = await heights()
  after.forEach((h, i) => expect(h, `欄 ${i} の高さ`).toBeGreaterThanOrEqual(before[i] - 1))

  // 確定する。
  await page.getByRole('button', { name: '内容を確かめて確定する' }).click()
  await page.getByRole('dialog', { name: '記録を確定する' }).getByRole('button', { name: '確定する' }).click()
  await expect(page.getByText(/確定しました（/).first()).toBeVisible()
  const finalized = async () => (await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)).finalizedVersions as Json[]
  const stored = await finalized()
  expect(stored).toHaveLength(1)
  expect(stored[0].subjective).toContain('喫煙：なし\n歩数：6000 歩/日')
  expect(stored[0].objective).toBe('胸部：ラ音なし（架空）')

  // テンプレートを書き換える。記録は変わらない。
  await nav(page).getByRole('button', { name: '記録のテンプレート' }).click()
  await page.getByRole('row', { name: new RegExp(name.replace(/[（）]/g, '.')) }).click()
  await item(3).getByRole('textbox', { name: '文' }).fill('書き換えた文（架空）')
  await page.getByRole('button', { name: 'テンプレートを保存する' }).click()
  await expect(page.getByText(/^保存しました（/)).toBeVisible()
  expect(await finalized()).toEqual(stored)
})

test('#547 の TV-1・TV-6：長い氏名と50項目でも、患者・入れる先・名前・ボタンが見える（HZ-175・HZ-101）', async ({ page }) => {
  test.setTimeout(240_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const name = `長い型（架空${suffix()}）`
  const items = [
    { section: 'subjective', kind: 'choice', label: '足の状態', selection: 'multiple', choices: Array.from({ length: 20 }, (_, i) => `架空の選択肢${i + 1}`) },
    { section: 'plan', kind: 'text', body: 'あ'.repeat(2000) },
    ...Array.from({ length: 48 }, (_, i) => ({ section: 'subjective', kind: 'number', label: `架空の項目${i + 1}`, unit: 'kg', decimalPlaces: 1 })),
  ]
  await apiOk(page, 'POST', '/api/record-templates', { requestId: crypto.randomUUID(), target: 'physician_soap', name, displayOrder: 1, active: true, items })

  // TV-6：管理の画面を開いた直後に、案内の3行と［テンプレートを保存する］が見える。
  await page.setViewportSize({ width: 1366, height: 660 })
  await nav(page).getByRole('button', { name: '記録のテンプレート' }).click()
  await page.getByRole('row', { name: new RegExp(name.replace(/[（）]/g, '.')) }).click()
  await expect(page.getByRole('textbox', { name: '名前' })).toHaveValue(name)
  await wholly(page.getByRole('button', { name: 'テンプレートを保存する' }))
  await wholly(page.getByText(/予診の測定値と検査の値は/))
  await page.setViewportSize({ width: 1366, height: 768 })

  await openExam(page, visit)
  await field(page, 'P').fill('あ'.repeat(19_000))
  for (const height of [660, 768]) {
    await page.setViewportSize({ width: 1366, height })
    await page.getByRole('button', { name: 'テンプレート', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: 'テンプレートを記録に入れる' })
    await choose(dialog, name)
    const answers = dialog.getByRole('group', { name: /^答える/ })
    const preview = dialog.getByRole('region', { name: '記録に入る文' })
    await expect(answers).toBeVisible()
    const check = async () => {
      for (const l of [
        dialog.getByText('対象の患者：'),
        dialog.getByText(longName),
        dialog.getByText(visit.number),
        dialog.getByText(birthText(visit.birthDate)),
        dialog.getByText(/入れる先：本日/),
        dialog.getByText(name),
        dialog.getByText('自分', { exact: true }),
        preview.getByRole('heading', { name: '記録に入る文' }),
        dialog.getByRole('button', { name: 'やめる' }),
        dialog.getByRole('button', { name: '記録に入れる' }),
      ])
        await wholly(l)
    }
    await check()
    await answers.evaluate((e) => e.scrollTo(0, e.scrollHeight))
    await check()
    await preview.evaluate((e) => e.scrollTo(0, e.scrollHeight))
    await check()
    await dialog.getByRole('checkbox', { name: 'この文を入れる' }).check()
    await dialog.getByRole('button', { name: '記録に入れる' }).click()
    await expect(dialog.getByText(/記録に入れませんでした。P が 20,000文字を超えます/)).toBeVisible()
    await check()
    await dialog.getByRole('button', { name: 'やめる' }).click()
    await dialog.getByRole('button', { name: '答えを捨てて閉じる' }).click()
    await expect(dialog).toBeHidden()
  }
})

test('#547：数値の欄から Tab やマウスで次の欄へ移っても、フォーカスを奪われず、キーボードだけで入れられる', async ({ page }) => {
  test.setTimeout(240_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const name = `数値の型（架空${suffix()}）`
  const number = (label: string) => ({ section: 'subjective', kind: 'number', label, unit: 'kg', decimalPlaces: 1 })
  const items = [number('架空の値1'), number('架空の値2'), { section: 'objective', kind: 'text', body: '胸部：ラ音なし（架空）' }]
  await apiOk(page, 'POST', '/api/record-templates', { requestId: crypto.randomUUID(), target: 'physician_soap', name, displayOrder: 1, active: true, items })

  await openExam(page, visit)
  await page.getByRole('button', { name: 'テンプレート', exact: true }).click()
  const dialog = page.getByRole('dialog', { name: 'テンプレートを記録に入れる' })
  await choose(dialog, name)
  const first = dialog.getByRole('textbox', { name: '架空の値1' })
  const second = dialog.getByRole('textbox', { name: '架空の値2' })
  await expect(first).toBeFocused()

  // 空のまま Tab、Shift+Tab。打った後の Tab。
  await page.keyboard.press('Tab')
  await expect(second).toBeFocused()
  await page.keyboard.press('Shift+Tab')
  await expect(first).toBeFocused()
  await page.keyboard.type('61.5')
  await page.keyboard.press('Tab')
  await expect(second).toBeFocused()
  await page.keyboard.type('62')
  // マウスで前の欄へ移って打つ。
  await first.click()
  await expect(first).toBeFocused()
  await page.keyboard.press('End')
  await page.keyboard.press('Backspace')
  await page.keyboard.type('4')
  await expect(first).toHaveValue('61.4')
  await second.click()
  await expect(second).toBeFocused()

  // Tab と Space だけで最後まで進んで入れる。
  await page.keyboard.press('Tab')
  await expect(dialog.getByRole('checkbox', { name: 'この文を入れる' })).toBeFocused()
  await page.keyboard.press('Space')
  await page.keyboard.press('Tab')
  await expect(dialog.getByRole('region', { name: '記録に入る文' })).toBeFocused()
  await page.keyboard.press('Tab')
  await expect(dialog.getByRole('button', { name: 'やめる' })).toBeFocused()
  await page.keyboard.press('Tab')
  await expect(dialog.getByRole('button', { name: '記録に入れる' })).toBeFocused()
  await page.keyboard.press('Space')
  await expect(dialog).toBeHidden()
  await expect(field(page, 'S')).toHaveValue('架空の値1：61.4 kg\n架空の値2：62 kg')
  await expect(field(page, 'O')).toHaveValue('胸部：ラ音なし（架空）')
})

test('#547 の TV-3：引用4件の O と4欄に文を足した状態でも、O の見出しは1行で、4欄の高さは縮まない', async ({ page }) => {
  test.setTimeout(240_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page)
  await logout(page)
  await loginByScreen(page, 'dev-nurse', { exact: true })
  const kinds = { systolic_bp: 128, diastolic_bp: 78, pulse_rate: 72, body_height: 170, body_weight: 64.2 }
  const master = (await apiOk(page, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null; unit: string }[]
  await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/preinterviews`, {
    requestId: crypto.randomUUID(),
    patientId: visit.patientId,
    measuredAt: new Date().toISOString(),
    measurements: Object.entries(kinds).map(([kind, value]) => {
      const found = master.find((i) => i.standardKind === kind)!
      return { itemId: found.itemId, unit: found.unit, value, confirmOutOfRange: false }
    }),
  })
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const name = `4欄の型（架空${suffix()}）`
  const items = ['subjective', 'objective', 'assessment', 'plan'].map((section) => ({ section, kind: 'text', body: `${section} の文（架空）` }))
  await apiOk(page, 'POST', '/api/record-templates', { requestId: crypto.randomUUID(), target: 'physician_soap', name, displayOrder: 1, active: true, items })

  await openExam(page, visit)
  for (const l of ['S', 'O', 'A', 'P'] as const) await field(page, l).fill(`前から書いていた文 ${l}（架空）`)
  for (let n = 1; n <= 4; n++) {
    await page.getByRole('tabpanel', { name: /本日と前回/ }).getByRole('button', { name: /O欄に引用/ }).first().click()
    await expect(page.getByText(`引用 ${n}件`, { exact: true })).toBeVisible()
  }

  const label = page.locator('label[for="soap-objective"]')
  const oneLine = async () => {
    // 見出しの行（欄の名前・件数・足した行数）の高さが、欄の名前の1行ぶんのまま。
    const head = (await label.locator('..').boundingBox())!.height
    const line = (await label.boundingBox())!.height
    expect(head).toBeLessThanOrEqual(line + 2)
  }
  const heights = () => fieldHeights(page, ['S', 'A', 'P'])
  for (const height of [768, 660]) {
    await page.setViewportSize({ width: 1366, height })
    await oneLine()
    const before = await heights()
    await page.getByRole('button', { name: 'テンプレート', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: 'テンプレートを記録に入れる' })
    await choose(dialog, name)
    const boxes = dialog.getByRole('checkbox', { name: 'この文を入れる' })
    await expect(boxes).toHaveCount(4)
    for (const box of await boxes.all()) await box.check()
    await dialog.getByRole('button', { name: '記録に入れる' }).click()
    await expect(dialog).toBeHidden()
    await expect(page.getByRole('button', { name: '入れる前に戻す' })).toBeVisible()
    await expect(page.getByText('引用 4件', { exact: true })).toBeVisible()
    await oneLine()
    const after = await heights()
    after.forEach((h, i) => expect(h, `${height}：欄 ${i}`).toBeGreaterThanOrEqual(before[i] - 1))
    await snap(page, `template-inserted-with-quotes-${height}`)
    await page.getByRole('button', { name: '入れる前に戻す' }).click()
  }
})

test('#547：別の画面で先に保存されていたとき、内容を見る操作を2回押しても入力は消えず、読んだ内容が見える', async ({ page }) => {
  test.setTimeout(240_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  const name = `衝突の型（架空${suffix()}）`
  const items = Array.from({ length: 5 }, (_, i) => ({ section: 'subjective', kind: 'text', body: `架空の文${i + 1}` }))
  const created = await apiOk(page, 'POST', '/api/record-templates', { requestId: crypto.randomUUID(), target: 'physician_soap', name, displayOrder: 1, active: true, items })
  await nav(page).getByRole('button', { name: '記録のテンプレート' }).click()
  await page.getByRole('row', { name: new RegExp(name.replace(/[（）]/g, '.')) }).click()
  const nameField = page.getByRole('textbox', { name: '名前' })
  await expect(nameField).toHaveValue(name)

  // 決まった文の欄は、項目の中身の幅いっぱい。
  const text = page.getByRole('group', { name: '項目 1' }).getByRole('textbox', { name: '文' })
  expect((await text.boundingBox())!.width).toBeGreaterThan(280)

  await apiOk(page, 'PUT', `/api/record-templates/${created.templateId}`, { name, displayOrder: 2, active: true, expectedRevision: 1, items })
  await text.fill('この画面で書いた文（架空）')
  const save = page.getByRole('button', { name: 'テンプレートを保存する' })
  await save.focus()
  await page.keyboard.press('Enter')
  const view = page.getByRole('button', { name: '保存されている内容を見る' })
  await expect(view).toBeFocused()
  // 同じ点を2回押す。読んだ後にボタンが増えても［見る］は動かず、2回目が別の操作に当たらない。中央では見つからないので左寄りを押す。
  await page.setViewportSize({ width: 1366, height: 768 })
  const before = (await view.boundingBox())!
  const point = { x: before.x + before.width * 0.2, y: before.y + before.height / 2 }
  await page.mouse.click(point.x, point.y)
  const heading = page.getByRole('heading', { name: '保存されている内容' })
  await expect(heading).toBeFocused()
  await expect(page.getByRole('button', { name: 'この入力で保存する' })).toBeVisible()
  const after = (await view.boundingBox())!
  expect({ x: after.x, y: after.y }).toEqual({ x: before.x, y: before.y })
  await page.mouse.click(point.x, point.y)
  await expect(heading).toBeInViewport({ ratio: 1 })
  await expect(heading).toBeFocused()
  await expect(page.getByText(/^保存しました（/)).toBeHidden()
  await expect(text).toHaveValue('この画面で書いた文（架空）')
  await snap(page, 'template-conflict-server')
  await page.getByRole('button', { name: 'この入力で保存する' }).click()
  await expect(page.getByText(/^保存しました（/)).toBeVisible()
  await expect(save).toBeFocused()
})
