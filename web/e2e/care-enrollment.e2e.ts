// #557（M5-03 継続管理の台帳の登録。REQ-801、HZ-001・213・215）の画面の通し試験。設計は docs/specs/care-enrollment.md 11.9。
// 画面の試験（vitest。偽の API）では見つからない、配置と、画面とサーバーの組み合わせを、本物のブラウザとサーバーで確かめる：
//   - K-20：診察画面から、患者を探し直さず番号も打たずに登録できる
//   - V-38・V-39：登録・終える・主担当の3つの窓で、患者・注意・ボタンが、1366×768 と 1366×660 で項目ごとに見える
//   - CE-5：［確かめて台帳に登録する］の二度押しで、登録まで進まない
//   - CE-7：登録した後に生年月日を訂正すると、抽出を待たずに札に注意が出て、終えて登録し直せる
// 連携元は本体（appsettings.LocalCompose.json の kakuu-dev:Kind=zero）。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e care-enrollment
import type { Locator, Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { caseMeter, formatCounts } from './support/caseMeter.ts'
import { loginByScreen } from './support/devApp.ts'
import { K_TARGETS } from './support/kTargets.ts'
import { resizeAndSettle } from './support/layout.ts'
import { expect, test } from './support/test.ts'

test.use({ viewport: { width: 1366, height: 768 } })

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  return { status: response.status(), json: (text === '' ? {} : JSON.parse(text)) as Json }
}

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const r = await api(page, method, path, body)
  expect(r.status, `${method} ${path}`).toBeLessThan(400)
  return r.json
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 6; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}
const two = (n: number) => String(n).padStart(2, '0')
const randomBirth = () => `${1930 + Math.floor(Math.random() * 50)}-${two(1 + Math.floor(Math.random() * 12))}-${two(1 + Math.floor(Math.random() * 28))}`

type Person = { name: string; kana: string; birth: string; number: string; patientId: string }

async function register(page: Page, name: string, birth: string, kana: string): Promise<Person> {
  const body = { name, nameKana: kana, birthDate: birth, sex: 'female', postalCode: null, address: null, phone: null }
  let created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body })
  if (created.status === 409) {
    const candidatePatientIds = (created.json.candidates as { patientId: string }[]).map((c) => c.patientId)
    created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...body, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(created.status).toBe(201)
  return { name, kana, birth, number: String(created.json.patientNumber).padStart(7, '0'), patientId: String(created.json.patientId) }
}

/** 読みも生年月日も、ほかの患者と重ならない患者を登録する（生年月日は架空の患者がたまたま持つことがあるので、数えて確かめてからやり直す）。 */
async function registerAlone(page: Page, name: string): Promise<Person> {
  const system = String((await apiOk(page, 'GET', '/api/care/conditions')).patientIdentifierSystem)
  for (let i = 0; i < 6; i++) {
    const p = await register(page, name, randomBirth(), uniqueKana())
    const similar = (await apiOk(page, 'POST', '/api/care/source-patients/lookup', { patientKey: { system, value: String(Number(p.number)) } })).similar as Json
    if (similar.sameKana === 0 && similar.sameBirthDate === 0) return p
  }
  throw new Error('読みも生年月日も重ならない患者を作れませんでした')
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const card = (page: Page) => page.getByRole('region', { name: '継続管理', exact: true })
const enrollButton = (page: Page) => card(page).getByRole('button', { name: '確かめて台帳に登録する' })
const enrollWindow = (page: Page) => page.getByRole('dialog', { name: '継続管理の台帳に登録する' })

/** 患者を探して基本情報を開く。 */
async function openBasic(page: Page, p: Person): Promise<void> {
  await nav(page).getByRole('button', { name: '患者を探す（F2）' }).click()
  await page.getByLabel('患者ID', { exact: true }).fill(p.number)
  await page.keyboard.press('Enter')
  await page.getByRole('row', { name: new RegExp(`患者ID ${p.number}`) }).press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`患者ID ${p.number}`) })).toBeVisible()
  await expect(card(page).getByText('糖尿病の台帳：')).toBeVisible()
}

/** 項目ごとに、全体が画面の中に入り、いちばん上に描かれていること（窓や操作の行に覆われていないこと）を確かめる。 */
async function expectSeen(page: Page, when: string, parts: readonly (readonly [string, Locator])[]): Promise<void> {
  for (const [what, part] of parts) {
    await expect(part, `${when}、${what}が全部見えない`).toBeInViewport({ ratio: 0.99 })
    const covered = await part.evaluate((el) => {
      const r = el.getBoundingClientRect()
      return [r.top + 2, r.bottom - 2].some((y) => {
        const hit = document.elementFromPoint(r.left + Math.min(8, r.width / 2), y)
        return hit === null || !(el.contains(hit) || hit.contains(el))
      })
    })
    expect(covered, `${when}、${what}がほかのものに覆われている`).toBe(false)
  }
  expect(await page.evaluate(() => document.activeElement === null || document.activeElement === document.body), `${when}、フォーカスが body に落ちている`).toBe(false)
}

/** 窓の患者の枠の項目：氏名・患者ID・生年月日と年齢（UI-5-1）。登録した値で探す。 */
const identityParts = (dialog: Locator, p: Person): (readonly [string, Locator])[] => [
  ['氏名', dialog.getByText(p.name.replace(' ', '　'))],
  ['患者ID', dialog.getByText(p.number, { exact: true })],
  ['生年月日と年齢', dialog.getByText(new RegExp(`${p.birth.replaceAll('-', '/')}（満\\d+歳）`))],
]

async function bothHeights(page: Page, when: string, dialog: Locator, parts: readonly (readonly [string, Locator])[]): Promise<void> {
  for (const height of [768, 660]) {
    await resizeAndSettle(page, { width: 1366, height })
    const over = await dialog.evaluate((d) => d.scrollHeight - d.clientHeight)
    await expectSeen(page, `1366×${height}、${when}`, parts)
    expect(over, `1366×${height}、${when}、窓の全体がスクロールする`).toBeLessThanOrEqual(1)
  }
  await page.setViewportSize({ width: 1366, height: 768 })
}

test('K-20・REQ-801：診察画面から、患者を探し直さず番号も打たずに、開いている患者を台帳に登録できる。手数は目標（3 ／ 1）以内', async ({ page }) => {
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(180_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  const p = await registerAlone(page, '架空 登子')
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: p.patientId, departmentId: options.departments.find((d) => d.name === '糖尿病内科')!.id,
    attendingPhysician: options.physicians.find((x) => x.displayName === '架空 医師')!.staffId, visitKind: 'return', identityLinkAcknowledged: false,
  })
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: p.number })
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('button', { name: '診察を始める' }).first()).toBeVisible()

  const meter = caseMeter(page)
  await meter.scene('台帳の登録', '医師')
  await meter.click(nav(page).getByRole('button', { name: '基本情報' }))
  await meter.ready(enrollButton(page))
  await meter.click(enrollButton(page))
  const dialog = enrollWindow(page)
  await expect(dialog.getByText('読みか生年月日が同じ患者：ほかにいません。')).toBeVisible()
  await expect(dialog.getByRole('checkbox')).toHaveCount(0)
  await snap(page, 'care-enroll')
  await meter.click(dialog.getByRole('button', { name: '台帳に登録する' }))
  await meter.ready(card(page).getByText(/さんを台帳に登録しました（\d\d:\d\d）。/))
  const [scene] = await meter.finish()
  console.log(formatCounts('K-20', [scene!]))
  const target = K_TARGETS.find((k) => k.id === 'K-20')!
  expect(scene!.operations - scene!.entries).toBeLessThanOrEqual(target.operations)
  expect(scene!.screenChanges).toBeLessThanOrEqual(target.screenChanges)
  // 開いている患者の札にだけ「登録あり」が出て、誤った注意は出ない（CE-3・EN-22）
  await expect(card(page).getByText('登録あり', { exact: true })).toBeVisible()
  await expect(card(page).getByText('台帳の要確認')).toHaveCount(0)
  await snap(page, 'care-enrolled')
})

test('V-38・UI-5-1・HZ-215：氏名とカナが長く、読みが同じ別の患者がいる患者の登録の窓で、1366×768 でも 1366×660 でも、開いた直後・「登録しています…」の間・「登録できたか分かりません」の間に、氏名・患者ID・生年月日と年齢、似た患者の注意、［やめる］と実行のボタンが見える', async ({ page }) => {
  test.setTimeout(180_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  const kana = `${uniqueKana()}ハセガワハラタロウザエモン`
  const p = await register(page, '架空 長谷川原太郎左衛門', '1955-05-15', kana)
  await register(page, '架空 長谷川原次郎左衛門', '1961-06-16', kana)
  await openBasic(page, p)

  await enrollButton(page).click()
  const dialog = enrollWindow(page)
  const attention = dialog.getByText('ほかに、似た患者がいます。')
  await expect(attention).toBeVisible()
  const cancel = ['［やめる］', dialog.getByRole('button', { name: 'やめる' })] as const
  await bothHeights(page, '開いた直後', dialog, [...identityParts(dialog, p), ['注意の1行目', attention], cancel, ['［台帳に登録する］', dialog.getByRole('button', { name: '台帳に登録する' })]])
  await expect(dialog.getByRole('button', { name: '台帳に登録する' })).toBeDisabled()
  await snap(page, 'care-enroll-similar')
  await cancel[1].click()
  await expect(enrollButton(page)).toBeFocused()

  // 生年月日の数だけを読めなくし、登録の応答を止める（窓がいちばん長くなる）
  await page.route('**/api/care/source-patients/lookup', async (route) => {
    const response = await route.fetch()
    const body = (await response.json()) as { similar: Json }
    await route.fulfill({ response, json: { ...body, similar: { ...body.similar, sameBirthDate: null, sameKanaAndBirthDate: null } } })
  })
  let release: () => void = () => undefined
  const held = new Promise<void>((r) => (release = r))
  await page.route('**/api/care/enrollments', async (route) => {
    await held
    await route.abort('connectionreset')
  })
  await enrollButton(page).click()
  const unread = dialog.getByText('確かめられなかった項目があります。似た患者がいないとは限りません。')
  await expect(unread).toBeVisible()
  await dialog.getByRole('checkbox').check()
  await dialog.getByRole('button', { name: '台帳に登録する' }).click()
  const sending = dialog.getByText('登録しています…')
  await expect(sending).toBeVisible()
  await bothHeights(page, '「登録しています…」の間', dialog, [...identityParts(dialog, p), ['注意の1行目', unread], cancel, ['「登録しています…」', sending]])
  release()
  const unknown = dialog.getByText(/登録できたか分かりません（通信が切れました）。/)
  await expect(unknown).toBeVisible()
  await bothHeights(page, '「登録できたか分かりません」の間', dialog, [
    ...identityParts(dialog, p), ['注意の1行目', unread], ['知らせ', unknown], cancel, ['［もう一度登録する］', dialog.getByRole('button', { name: 'もう一度登録する' })],
  ])
  await snap(page, 'care-enroll-unknown')

  // 止めを外して送り直すと、同じ登録として1件だけ残る
  await page.unroute('**/api/care/enrollments')
  await dialog.getByRole('button', { name: 'もう一度登録する' }).click()
  await expect(card(page).getByText('登録あり', { exact: true })).toBeVisible()
})

test('V-39・UI-5-1：氏名とカナが長い患者で、開いた作業が2種類ある登録を終える窓と、主担当を変える窓で、1366×768 でも 1366×660 でも、開いた直後と「分かりません」の間に、氏名・患者ID・生年月日と年齢、［やめる］と実行のボタンが見える', async ({ page }) => {
  test.setTimeout(180_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  const p = await register(page, '架空 長谷川原花左衛門尉', '1955-05-15', `${uniqueKana()}ハセガワハラハナザエモンノジョウ`)
  await openBasic(page, p)
  await enrollButton(page).click()
  const dialog = enrollWindow(page)
  const submit = dialog.getByRole('button', { name: '台帳に登録する' })
  await expect(dialog.getByText('「糖尿病」の台帳に登録します。', { exact: false })).toBeVisible()
  if ((await dialog.getByRole('checkbox').count()) > 0) await dialog.getByRole('checkbox').check()
  await submit.click()
  await expect(card(page).getByText('登録あり', { exact: true })).toBeVisible()

  // 開いた作業は抽出でできるもので、ここでは作れない。サーバーの応答に2種類を足した形で見る
  await page.route('**/api/care/enrollments/search', async (route) => {
    const response = await route.fetch()
    const body = (await response.json()) as { items: Json[] }
    const openTasks = ['missed_visit_follow_up', 'missed_lab_follow_up'].map((kind) => ({ taskId: crypto.randomUUID(), kind }))
    await route.fulfill({ response, json: { ...body, items: body.items.map((e) => ({ ...e, openTasks })) } })
  })
  await openBasic(page, p)

  for (const [open, title, action, path, choose, unknownText, shot] of [
    ['登録を終える', '台帳の登録を終える', '登録を終える', '**/api/care/enrollments/*/end', async (d: Locator) => d.getByRole('radio').first().check(), /終えられたか分かりません。/, 'care-end'],
    ['主担当を変える', '主担当を変える', '主担当を変える', '**/api/care/enrollments/*/primary-staff', async (d: Locator) => void (await d.getByLabel('新しい主担当').selectOption({ index: 1 })), /変えられたか分かりません。/, 'care-primary'],
  ] as const) {
    await card(page).getByRole('button', { name: open, exact: true }).click()
    const window = page.getByRole('dialog', { name: title })
    const parts = (more: readonly (readonly [string, Locator])[] = []) => [
      ...identityParts(window, p), ...more, ['［やめる］', window.getByRole('button', { name: 'やめる' })] as const, [`［${action}］`, window.getByRole('button', { name: action, exact: true })] as const,
    ]
    await expect(window).toBeVisible()
    if (open === '登録を終える') await expect(window.getByText('受診中断・検査の結果なし（2件）')).toBeAttached()
    await bothHeights(page, `「${title}」を開いた直後`, window, parts())
    await snap(page, shot)
    await page.route(path, (route) => route.abort('connectionreset'))
    await choose(window)
    await window.getByRole('button', { name: action, exact: true }).click()
    const unknown = window.getByText(unknownText)
    await expect(unknown).toBeVisible()
    await bothHeights(page, `「${title}」の「分かりません」の間`, window, parts([['知らせ', unknown]]))
    await expect(window.getByRole('button', { name: action, exact: true })).toBeDisabled()
    await window.getByRole('button', { name: 'やめる' }).click()
    await expect(card(page).getByRole('button', { name: open, exact: true })).toBeFocused()
  }
})

test('CE-5・UI-5-4：似た患者がいない患者で［確かめて台帳に登録する］を二度押ししても（100・200ms の間隔、ボタンの中央と両端、1366×768・1920×1080）、登録まで進まず、窓が開いたままになる', async ({ page }) => {
  test.setTimeout(180_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  const p = await registerAlone(page, '架空 二子')
  await openBasic(page, p)
  let sent = 0
  page.on('request', (r) => {
    if (r.method() === 'POST' && new URL(r.url()).pathname === '/api/care/enrollments') sent++
  })
  for (const [width, height] of [[1366, 768], [1920, 1080]] as const) {
    await resizeAndSettle(page, { width, height })
    for (const gap of [100, 200]) {
      for (const at of ['中央', '左の端', '右の端'] as const) {
        const button = enrollButton(page)
        await button.scrollIntoViewIfNeeded()
        const box = (await button.boundingBox())!
        const x = { 中央: box.x + box.width / 2, 左の端: box.x + 3, 右の端: box.x + box.width - 3 }[at]
        const y = box.y + box.height / 2
        await page.mouse.click(x, y)
        await page.waitForTimeout(gap)
        await page.mouse.click(x, y)
        const when = `${width}×${height}、${gap}ms、${at}`
        await expect(enrollWindow(page).getByText('読みか生年月日が同じ患者：ほかにいません。'), when).toBeVisible()
        await expect(enrollWindow(page).getByRole('button', { name: '台帳に登録する' }), when).toBeEnabled()
        expect(sent, `${when}、登録が送られた`).toBe(0)
        await enrollWindow(page).getByRole('button', { name: 'やめる' }).click()
        await expect(button).toBeFocused()
      }
    }
  }
  await expect(card(page).getByText('登録なし', { exact: true })).toBeVisible()
})

test('CE-7・HZ-213：登録した後に生年月日を訂正すると、抽出をしなくても、次に基本情報を開いたときに「台帳の要確認」と登録し直しの案内が出る。終えると「対象ではありません」と案内が残り、登録し直すと消える', async ({ page }) => {
  test.setTimeout(180_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-doctor')
  const p = await registerAlone(page, '架空 訂子')
  await openBasic(page, p)
  await enrollButton(page).click()
  await enrollWindow(page).getByRole('button', { name: '台帳に登録する' }).click()
  await expect(card(page).getByText('登録あり', { exact: true })).toBeVisible()

  // 訂正する（API）。札はまだ前の読みのまま
  const detail = await apiOk(page, 'GET', `/api/patients/${p.patientId}`)
  const corrected = p.birth === '1948-04-18' ? '1948-04-19' : '1948-04-18'
  await apiOk(page, 'POST', `/api/patients/${p.patientId}/demographics-versions`, {
    expectedVersionId: (detail.demographicsVersion as Json).versionId, name: p.name, nameKana: p.kana, birthDate: corrected, sex: 'female', postalCode: null, address: null, phone: null, reason: '架空の理由：保険証で確かめた',
  })
  await openBasic(page, p)
  await expect(card(page).getByText('台帳の要確認')).toBeVisible()
  const attention = card(page).getByText(/登録のときに確かめた生年月日が、今の生年月日と違います。/)
  await expect(attention).toBeVisible()
  // 札に、登録のときの生年月日も今の生年月日も出さない（EN-22、HZ-313）
  for (const d of [p.birth, corrected]) await expect(card(page)).not.toContainText(d.replaceAll('-', '/'))
  await snap(page, 'care-needs-check')

  await card(page).getByRole('button', { name: '登録を終える' }).click()
  const end = page.getByRole('dialog', { name: '台帳の登録を終える' })
  await end.getByRole('radio', { name: /^その他/ }).check()
  await end.getByLabel(/^メモ/).fill('架空のメモ：生年月日を訂正したので登録し直す')
  await end.getByRole('button', { name: '登録を終える', exact: true }).click()
  await expect(card(page).getByText(/台帳の登録を終えました/)).toBeVisible()
  await expect(card(page).getByText('今は継続管理の対象ではありません。')).toBeVisible()
  const hint = card(page).getByText(/終えた登録のときの生年月日は、今の生年月日と違います。/)
  await expect(hint).toBeVisible()

  await enrollButton(page).click()
  const again = enrollWindow(page)
  await expect(again.getByText(new RegExp(`${corrected.replaceAll('-', '/')}（満\\d+歳）`))).toBeVisible()
  await expect(again.getByText('「糖尿病」の台帳に登録します。', { exact: false })).toBeVisible()
  if ((await again.getByRole('checkbox').count()) > 0) await again.getByRole('checkbox').check()
  await again.getByRole('button', { name: '台帳に登録する' }).click()
  await expect(card(page).getByText('登録あり', { exact: true })).toBeVisible()
  await expect(card(page).getByText('台帳の要確認')).toHaveCount(0)
  await expect(hint).toHaveCount(0)
})
