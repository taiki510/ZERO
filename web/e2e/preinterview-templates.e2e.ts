// 予診の聞き取りのテンプレートの通し試験（#993、REQ-304。docs/specs/record-templates.md 14.12 の TV-6・TV-9(3)・TV-13・TV-14）。架空の患者と文だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e preinterview-templates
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
const pickLetters = (n: number) => Array.from({ length: n }, () => letters[Math.floor(Math.random() * letters.length)]).join('')
const suffix = () => String(Math.floor(Math.random() * 1_000_000)).padStart(6, '0')
// TV-13 の患者：氏名14字・カナ22字。
const longName = '架空長名　予診テンプレ試験者氏'
const longKana = 'カクウナガイ　ヨシンテンプレシケン'

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const wholly = (locator: Locator) => expect(locator).toBeInViewport({ ratio: 1 })

async function prepareVisit(page: Page): Promise<{ number: string }> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as unknown as {
    departments: { id: string; name: string }[]
    physicians: { staffId: string; displayName: string }[]
  }
  const patient = await apiOk(page, 'POST', '/api/patients', {
    requestId: crypto.randomUUID(),
    name: longName,
    nameKana: `${longKana}${pickLetters(4)}`,
    birthDate: `19${50 + Math.floor(Math.random() * 40)}-0${1 + Math.floor(Math.random() * 9)}-1${Math.floor(Math.random() * 9)}`,
    sex: 'male',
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
  return { number: String(patient.patientNumber).padStart(7, '0') }
}

test('REQ-304・#993 の TV-9(3)・TV-13・TV-14：予診で長い氏名と50項目のテンプレートを呼び出しても、患者とボタンが見え、数値の欄の Enter で予診は送られない', async ({ page }) => {
  test.setTimeout(240_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page)
  await logout(page)
  await loginByScreen(page, 'dev-nurse', { exact: true })
  const name = `予診の長い型（架空${suffix()}）`
  const items = [
    { section: 'interview', kind: 'choice', label: '足の状態', selection: 'multiple', choices: Array.from({ length: 20 }, (_, i) => `架空の選択肢${i + 1}`) },
    { section: 'interview', kind: 'text', body: 'あ'.repeat(2000) },
    { section: 'interview', kind: 'text', body: Array.from({ length: 12 }, (_, i) => `架空の聞き取り ${i + 1}`).join('\n') },
    ...Array.from({ length: 47 }, (_, i) => ({ section: 'interview', kind: 'number', label: `架空の項目${i + 1}`, unit: 'kg', decimalPlaces: 1 })),
  ]
  await apiOk(page, 'POST', '/api/record-templates', { requestId: crypto.randomUUID(), target: 'preinterview_interview', name, displayOrder: 1, active: true, items })

  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await page.getByRole('row').filter({ hasText: visit.number }).click()
  await page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '予診を開く' }).click()
  const interview = page.getByRole('textbox', { name: '聞き取り' })
  await expect(interview).toBeVisible()
  let posts = 0
  page.on('request', (r) => {
    if (r.method() === 'POST' && r.url().includes('/preinterviews')) posts++
  })

  const openDialog = async () => {
    await page.getByRole('button', { name: 'テンプレート', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: 'テンプレートを聞き取りに入れる' })
    const picker = dialog.getByRole('combobox', { name: 'テンプレートを選ぶ' })
    await picker.fill(name)
    await expect(dialog.getByRole('option', { name: new RegExp(name.replace(/[（）]/g, '.')) })).toBeVisible()
    await picker.press('Enter')
    await expect(dialog.getByRole('group', { name: /^答える/ })).toBeVisible()
    return dialog
  }

  for (const height of [660, 768]) {
    await page.setViewportSize({ width: 1366, height })
    await interview.fill('あ'.repeat(1990))
    const dialog = await openDialog()
    const answers = dialog.getByRole('group', { name: /^答える/ })
    const preview = dialog.getByRole('region', { name: '聞き取りに入る文' })
    const check = async () => {
      for (const l of [
        dialog.getByText('対象の患者：'),
        dialog.getByText(longName),
        dialog.getByText(visit.number),
        dialog.getByText(/（満\d+歳）/),
        dialog.getByText(/^入れる先：本日 .* の受付の予診の聞き取り$/),
        dialog.getByText(name),
        dialog.getByText('自分', { exact: true }),
        preview.getByRole('heading', { name: '聞き取りに入る文' }),
        dialog.getByRole('button', { name: 'やめる' }),
        dialog.getByRole('button', { name: '聞き取りに入れる' }),
      ])
        await wholly(l)
    }
    await check()
    await answers.evaluate((e) => e.scrollTo(0, e.scrollHeight))
    await check()
    await preview.evaluate((e) => e.scrollTo(0, e.scrollHeight))
    await check()
    await dialog.getByRole('checkbox', { name: 'この文を入れる' }).first().check()
    await dialog.getByRole('button', { name: '聞き取りに入れる' }).click()
    await expect(dialog.getByText(/聞き取りに入れませんでした。聞き取りが 2,000文字を超えます/)).toBeVisible()
    await check()
    await snap(page, `preinterview-template-over-${height}`)
    await dialog.getByRole('button', { name: 'やめる' }).click()
    await dialog.getByRole('button', { name: '答えを捨てて閉じる' }).click()
    await expect(dialog).toBeHidden()

    // TV-14：「＋12行」と2つのボタンが出ても、見出しの行は1行。
    await interview.fill('前から聞いていたこと（架空）')
    const again = await openDialog()
    await again.getByRole('checkbox', { name: 'この文を入れる' }).nth(1).check()
    await again.getByRole('button', { name: '聞き取りに入れる' }).click()
    await expect(again).toBeHidden()
    await expect(interview).toBeFocused()
    const middle = async (l: Locator) => {
      const box = (await l.boundingBox())!
      return box.y + box.height / 2
    }
    const line = await middle(page.getByText('聞き取り', { exact: true }))
    for (const l of [page.getByText('＋12行'), page.getByRole('button', { name: '入れる前に戻す' }), page.getByRole('button', { name: 'テンプレート', exact: true })]) {
      expect(Math.abs((await middle(l)) - line), `${height}`).toBeLessThan(4)
      await wholly(l)
    }
    // 足した最後の行が、欄の中で見える所まで送られている。
    expect(await interview.evaluate((e: HTMLTextAreaElement) => e.scrollHeight - e.scrollTop - e.clientHeight)).toBeLessThan(2)
    await snap(page, `preinterview-template-inserted-${height}`)
  }

  // TV-9(3)：数値の欄の Enter は聞き取りに入れるだけ。
  await interview.fill('')
  const dialog = await openDialog()
  await dialog.getByRole('textbox', { name: '架空の項目1', exact: true }).fill('61.5')
  await dialog.getByRole('textbox', { name: '架空の項目1', exact: true }).press('Enter')
  await expect(dialog).toBeHidden()
  await expect(interview).toHaveValue('架空の項目1：61.5 kg')
  expect(posts).toBe(0)

  // 記録した後も、1項目1行のまま出る（innerText は画面の折り返しを反映するので、改行がつぶれると落ちる）。
  const lines = '架空の項目1：61.5 kg\n架空の項目2：なし'
  await interview.fill(lines)
  await page.getByRole('button', { name: '予診を記録する' }).click()
  const recorded = page.getByRole('list', { name: 'この受付の予診（測った日時の順）' }).getByText('架空の項目1：')
  await expect(recorded).toBeVisible()
  expect(await recorded.innerText()).toBe(lines)
  await recorded.scrollIntoViewIfNeeded()
  await snap(page, 'preinterview-template-recorded')
})

test('#993 の TV-17（TV-6）：医師の画面で使う場所の欄が増えても、1366×660 で案内と［テンプレートを保存する］が見える', async ({ page }) => {
  test.setTimeout(120_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  await page.setViewportSize({ width: 1366, height: 660 })
  const name = `予診の50項目（架空${suffix()}）`
  const items = Array.from({ length: 50 }, (_, i) => ({ section: 'interview', kind: 'number', label: `架空の項目${i + 1}`, unit: 'kg', decimalPlaces: 1 }))
  await apiOk(page, 'POST', '/api/record-templates', { requestId: crypto.randomUUID(), target: 'preinterview_interview', name, displayOrder: 1, active: true, items })
  await nav(page).getByRole('button', { name: '記録のテンプレート' }).click()
  const save = page.getByRole('button', { name: 'テンプレートを保存する' })

  await page.getByRole('row', { name: new RegExp(name.replace(/[（）]/g, '.')) }).click()
  await expect(page.getByRole('textbox', { name: '名前' })).toHaveValue(name)
  await wholly(save)
  await wholly(page.getByText(/血圧・体重などの測定値は、テンプレートに入れず/))
  await snap(page, 'preinterview-template-manage')

  await page.getByRole('button', { name: '新しいテンプレートを作る' }).click()
  await expect(page.getByRole('combobox', { name: '使う場所' })).toBeFocused()
  await wholly(save)
  await wholly(page.getByText(/予診の測定値と検査の値は/))
  await snap(page, 'preinterview-template-manage-new')
})
