// #1183（HZ-104）：同じ医師が2つのタブで同じ受付の記録を開き、片方で確定して訂正を書きかけた後、もう片方（前の下書きを開いたまま）から保存・確定しても、
// 見ていない訂正の下書きに書かない・確定しない。前のタブで書いた文は画面に残り、画面を離れる前に知らせる。本物のサーバーで見る。
// サーバーの判定の全部は tests/Zero.Api.Tests/Records/Issue1183*.cs、画面の細かい分かれは web/src/records/draftNumbers.*.test.tsx が受け持つ。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep '#1183'
import type { Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { loginByScreen } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
const uniqueKana = () => `カクウ ${Array.from({ length: 5 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')}`

type Json = Record<string, unknown>
type Draft = { recordId: string; revision: number; versionNumber: number; attemptNumber: number; subjective: string; correctionReason: string | null }
type Visit = { number: string; encounterId: string }

async function api(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  return (await response.json()) as Json
}

const subjective = (page: Page) => page.getByLabel('S（患者の訴え）')
const kept = (page: Page) => page.getByRole('group', { name: '保存できなかった入力' })
const save = (page: Page) => page.getByRole('button', { name: '下書きを保存する' })
const saved = (page: Page) => expect(page.getByText(/^保存しました（/)).toBeVisible()
const recordsOf = async (page: Page, v: Visit) => {
  const r = await api(page, 'GET', `/api/encounters/${v.encounterId}/records`)
  return { drafts: r.myDrafts as Draft[], versions: (r.finalizedVersions as { versionNumber: number; subjective: string }[]).map((x) => [x.versionNumber, x.subjective]) }
}

async function openExam(page: Page, v: Visit): Promise<void> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: v.number })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${v.number}`) })).toBeVisible()
}

/** 医事職員として架空の患者と受付を作り、医師でログインし直して、タブA の診察画面で S に書いて保存する。 */
async function startOnTabA(page: Page, text: string): Promise<Visit> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const options = (await api(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: '試験 花子', nameKana: uniqueKana(), birthDate: '1968-07-08', sex: 'female', postalCode: null, address: null, phone: null })
  const encounter = await api(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: patient.patientId, departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'first', identityLinkAcknowledged: false,
  })
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
  await loginByScreen(page, 'dev-doctor', { exact: true })
  const v = { number: String(patient.patientNumber).padStart(7, '0'), encounterId: String(encounter.encounterId) }
  await openExam(page, v)
  await page.getByRole('button', { name: '診察を始める' }).click()
  await expect(subjective(page)).toBeEditable()
  await subjective(page).fill(text)
  await save(page).click()
  await saved(page)
  return v
}

/** タブB：同じ受付を開き、下書きを確定して、訂正を書きかける（revision はタブA の下書きと同じになる）。 */
async function finalizeAndCorrectOnTabB(tab: Page, v: Visit): Promise<Draft> {
  await openExam(tab, v)
  await tab.getByRole('button', { name: '内容を確かめて確定する' }).click()
  await tab.getByRole('dialog', { name: '記録を確定する' }).getByRole('button', { name: '確定する', exact: true }).click()
  await expect(tab.getByText(/確定しました（/)).toBeVisible()
  await tab.getByRole('button', { name: '訂正する' }).click()
  const reason = tab.getByRole('textbox', { name: /^訂正の理由/ })
  await expect(reason).toBeEditable()
  await reason.fill('架空の理由：タブB')
  await subjective(tab).fill('タブBの訂正の書きかけ')
  await save(tab).click()
  await expect.poll(async () => (await recordsOf(tab, v)).drafts.map((d) => [d.versionNumber, d.subjective, d.correctionReason])).toEqual([[2, 'タブBの訂正の書きかけ', '架空の理由：タブB']])
  await expect(tab.getByText(/保存していない変更があります/)).toHaveCount(0)
  return (await recordsOf(tab, v)).drafts[0]!
}

/** タブB：第2版の訂正を確定し、第3版の訂正を書きかける。 */
async function finalizeCorrectionAndCorrectAgain(tab: Page, v: Visit): Promise<Draft> {
  await tab.getByRole('button', { name: '内容を確かめて訂正を確定する' }).click()
  await tab.getByRole('dialog', { name: '訂正を確定する' }).getByRole('button', { name: '訂正を確定する', exact: true }).click()
  await expect(tab.getByText(/訂正を確定しました（/)).toBeVisible()
  await tab.getByRole('button', { name: '訂正する' }).click()
  const reason = tab.getByRole('textbox', { name: /^訂正の理由/ })
  await expect(reason).toBeEditable()
  await reason.fill('架空の理由：タブBの2回目')
  await save(tab).click()
  await expect.poll(async () => (await recordsOf(tab, v)).drafts.map((d) => [d.versionNumber, d.correctionReason])).toEqual([[3, '架空の理由：タブBの2回目']])
  await expect(tab.getByText(/保存していない変更があります/)).toHaveCount(0)
  return (await recordsOf(tab, v)).drafts[0]!
}

async function openTabB(page: Page): Promise<Page> {
  const tab = await page.context().newPage()
  await tab.setViewportSize({ width: 1366, height: 768 })
  await tab.goto('/')
  await expect(tab.getByRole('navigation', { name: '業務の行き先' })).toBeVisible()
  return tab
}

test('#1183・HZ-104：別のタブで確定して訂正を書きかけた後、前のタブで書いた文は、訂正の下書きに入らず、画面の中に見える位置に残る。離れる前にも知らせる', async ({ page }) => {
  test.setTimeout(180000)
  const v = await startOnTabA(page, 'タブAの最初の文')
  const before = (await recordsOf(page, v)).drafts[0]!
  const correction = await finalizeAndCorrectOnTabB(await openTabB(page), v)
  expect([correction.recordId, correction.revision], '前のタブの下書きと同じ記録・同じ revision').toEqual([before.recordId, before.revision])

  await subjective(page).click()
  await page.keyboard.press('End')
  await page.keyboard.type('に、タブAで書き足した文')
  await save(page).click()

  await expect(page.getByText(/別の画面で確定した可能性があります）。今は訂正の下書き（第2版）を開いています。/)).toBeInViewport({ ratio: 1 })
  await expect(kept(page)).toContainText('タブAの最初の文に、タブAで書き足した文')
  await expect(kept(page)).toBeInViewport({ ratio: 1 })
  await expect(kept(page).getByRole('button', { name: '保存できなかった入力を消す' })).toBeInViewport({ ratio: 1 })
  await expect(subjective(page)).toHaveValue('タブBの訂正の書きかけ')
  await snap(page, 'kept-input')
  await page.waitForTimeout(3500) // 自動の保存（3秒）も送らない
  expect(await recordsOf(page, v)).toEqual({ drafts: [correction], versions: [[1, 'タブAの最初の文']] })

  // 受付一覧へ移ろうとすると、失われることを知らせる
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  await expect(page.getByRole('dialog')).toContainText('保存できなかった入力が、記録の面に残っています。')
})

test('#1183・HZ-104：長い文を書いて次の欄へ移ったとき（自動の保存）に断られても、別の画面で確定された理由の文と残した入力が画面の中に見え、続けて打った文は訂正の下書きに入らない', async ({ page }) => {
  test.setTimeout(180000)
  const v = await startOnTabA(page, 'タブAの最初の文')
  const correction = await finalizeAndCorrectOnTabB(await openTabB(page), v)

  await subjective(page).fill(`タブAの長い文。${'\n架空の経過を続けて書いた。'.repeat(25)}`)
  await page.getByLabel('P（計画）').click() // 欄を離れると自動で保存する
  await expect(kept(page)).toBeFocused()
  await expect(page.getByText(/別の画面で確定した可能性があります）。今は訂正の下書き（第2版）を開いています。/)).toBeInViewport({ ratio: 1 })
  await expect(kept(page)).toBeInViewport({ ratio: 1 })
  await expect(kept(page)).toContainText('S（患者の訴え）：タブAの長い文。')
  // 日本語は文字の挿入（フォーカスでなく選択位置に入る）、英数字はキー入力。どちらも訂正の下書きの欄に入らない
  await page.keyboard.type('続けて打った文 abc')
  await expect(kept(page)).toBeFocused()
  await snap(page, 'kept-long-input')
  await page.waitForTimeout(3500)
  expect(await recordsOf(page, v)).toEqual({ drafts: [correction], versions: [[1, 'タブAの最初の文']] })

  // 消す窓：長い文でも、何を消すかの文とボタンが画面の中にあり、中身は最後の行まで読める
  await page.setViewportSize({ width: 1366, height: 660 })
  await kept(page).getByRole('button', { name: '保存できなかった入力を消す' }).click()
  const dialog = page.getByRole('dialog', { name: '保存できなかった入力を消す' })
  await expect(dialog.getByText(/^下書きに書いた S（患者の訴え） の入力を消します。/)).toBeInViewport({ ratio: 1 })
  for (const name of ['やめる', '入力を消す']) await expect(dialog.getByRole('button', { name })).toBeInViewport({ ratio: 1 })
  const content = dialog.getByRole('region', { name: '消す入力の内容' })
  await expect(content).toBeInViewport({ ratio: 1 })
  expect((await content.innerText()).match(/架空の経過を続けて書いた。/g)).toHaveLength(25)
  await snap(page, 'remove-long-input')
  await content.focus()
  await page.keyboard.press('End')
  await expect.poll(() => content.evaluate((el) => el.scrollHeight - el.clientHeight - el.scrollTop)).toBeLessThan(2)
})

test('#1183・HZ-104：確定の窓を開いたまま、別のタブで確定して訂正を書きかけた。前のタブの［確定する］は訂正の下書きを確定せず、「確定しました」と出さない', async ({ page }) => {
  test.setTimeout(180000)
  const v = await startOnTabA(page, 'タブAの窓に出ている文')
  await page.getByRole('button', { name: '内容を確かめて確定する' }).click()
  const dialog = page.getByRole('dialog', { name: '記録を確定する' })
  await expect(dialog).toContainText('タブAの窓に出ている文')
  const correction = await finalizeAndCorrectOnTabB(await openTabB(page), v)

  const answer = page.waitForResponse((r) => r.request().method() === 'POST' && r.url().endsWith('/finalize'))
  await dialog.getByRole('button', { name: '確定する', exact: true }).click()
  const response = await answer
  expect([response.status(), ((await response.json()) as Json).type]).toEqual([409, 'urn:zero:problem:draft-already-finalized'])
  await expect(page.getByText(/別の画面で確定した可能性があります）/)).toBeInViewport({ ratio: 1 })
  await expect(page.getByText(/確定しました（/)).toHaveCount(0)
  await expect(kept(page)).toHaveCount(0) // 保存していなかった文はない
  expect(await recordsOf(page, v)).toEqual({ drafts: [correction], versions: [[1, 'タブAの窓に出ている文']] })
})

// 画面の確認 U1（PR #1208）：訂正の理由の欄は記録の面の下のほうにあり、ここまで送ると知らせの場所は面の上に隠れる
for (const { button, size } of [
  { button: '下書きを保存する', size: { width: 1366, height: 660 } },
  { button: '内容を確かめて訂正を確定する', size: { width: 1366, height: 768 } },
])
  test(`#1183・HZ-104：訂正の理由まで面を送って［${button}］を押し、断られた（${size.width}×${size.height}）：知らせと残した入力が画面の中に見え、フォーカスは残した入力にある。消した後は S の欄に移る`, async ({ page }) => {
    test.setTimeout(180000)
    const v = await startOnTabA(page, '最初の文')
    const tab = await openTabB(page)
    await finalizeAndCorrectOnTabB(tab, v)
    // タブA も同じ第2版の訂正の下書きを開く。タブB が第2版を確定し、第3版の訂正を書きかける
    await openExam(page, v)
    await page.setViewportSize(size)
    const reason = page.getByRole('textbox', { name: /^訂正の理由/ })
    await expect(reason).toHaveValue('架空の理由：タブB')
    const correction = await finalizeCorrectionAndCorrectAgain(tab, v)

    await reason.click()
    await page.keyboard.press('End')
    await page.keyboard.type('。タブAで書き足した理由')
    await reason.evaluate((el) => el.scrollIntoView({ block: 'end' }))
    await page.getByRole('button', { name: button }).click()

    const why = page.getByText(/別の画面で確定した可能性があります）。今は訂正の下書き（第3版）を開いています。/)
    await expect(why).toBeInViewport({ ratio: 1 })
    await expect(kept(page)).toContainText('訂正の理由：架空の理由：タブB。タブAで書き足した理由')
    await expect(kept(page)).toBeInViewport({ ratio: 1 })
    await expect(kept(page)).toBeFocused()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    expect((await recordsOf(page, v)).drafts).toEqual([correction])
    await snap(page, `kept-from-bar-${size.height}`)

    await kept(page).getByRole('button', { name: '保存できなかった入力を消す' }).click()
    const dialog = page.getByRole('dialog', { name: '保存できなかった入力を消す' })
    await expect(dialog).toContainText('訂正の下書き（第2版）に書いた 訂正の理由 の入力を消します。')
    await expect(dialog.getByText('。タブAで書き足した理由')).toBeInViewport({ ratio: 1 })
    await expect(dialog.getByRole('button', { name: '入力を消す' })).toBeInViewport({ ratio: 1 })
    await snap(page, `remove-kept-${size.height}`)
    await dialog.getByRole('button', { name: '入力を消す' }).click()
    await expect(kept(page)).toHaveCount(0)
    await expect(subjective(page)).toBeFocused()
  })

// 画面の確認 U4（PR #1208）：1回目の応答が返る前と返った後の、どちらで2回目を押しても同じにする。押す・離すを分けて送り、応答との前後を決めて押す（待つ時間に頼らない）
for (const when of ['1回目の応答が返る前', '1回目の応答が返った後', '欄から直接押し、押している間に欄の自動の保存の応答が返った（押したのは1回）'] as const)
  test(`#1183・HZ-104：確定のボタンの2度押し（${when}）：替わった下書きの確定の窓を開かず、理由の知らせも消さない。読んでから押し直すと、残した入力が入っていないことを窓に書く`, async ({ page }) => {
    test.setTimeout(180000)
    const v = await startOnTabA(page, '最初の文')
    const tab = await openTabB(page)
    await finalizeAndCorrectOnTabB(tab, v)
    await openExam(page, v)
    await expect(page.getByRole('textbox', { name: /^訂正の理由/ })).toHaveValue('架空の理由：タブB')
    const correction = await finalizeCorrectionAndCorrectAgain(tab, v)

    const once = when.startsWith('欄から')
    if (once) {
      await subjective(page).click()
      await page.keyboard.press('End')
      await page.keyboard.type('に、タブAで書き足した文')
    } else await page.getByRole('textbox', { name: /^訂正の理由/ }).fill('タブAで書き直した理由')

    // 保存の要求を、放すまで止める
    let release = () => {}
    const held = new Promise<void>((resolve) => (release = resolve))
    await page.route('**/api/records/*/draft', async (route) => {
      await held
      await route.continue()
    })
    const finalize = page.getByRole('button', { name: '内容を確かめて訂正を確定する' })
    // ボタンに届いた押下の回数（何度目か）と、そのとき残した入力が出ていたか＝1回目の応答が返っていたか
    await finalize.evaluate((el) => {
      const seen: [number, boolean][] = []
      Object.assign(window, { pressesSeen: seen })
      el.addEventListener('click', (e) => seen.push([(e as MouseEvent).detail, document.querySelector('[aria-label="保存できなかった入力"]') !== null]), true)
    })
    const box = (await finalize.boundingBox())!
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2)
    await page.mouse.down()
    if (once) {
      release()
      await expect(kept(page)).toBeVisible()
      await page.mouse.up()
    } else {
      await page.mouse.up()
      if (when === '1回目の応答が返った後') {
        release()
        await expect(kept(page)).toBeVisible()
      }
      await page.mouse.down({ clickCount: 2 })
      await page.mouse.up({ clickCount: 2 })
      release()
    }
    const why = page.getByText(/別の画面で確定した可能性があります）。今は訂正の下書き（第3版）を開いています。/)
    await expect(kept(page)).toBeFocused()
    await page.waitForTimeout(500) // 遅れて窓が開かないことも見る
    expect(await page.evaluate(() => (window as unknown as { pressesSeen: unknown }).pressesSeen)).toEqual(once ? [[1, true]] : [[1, false], [2, when === '1回目の応答が返った後']])
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(why).toBeInViewport({ ratio: 1 })
    await expect(kept(page)).toBeInViewport({ ratio: 1 })
    await expect(kept(page)).toBeFocused()
    expect((await recordsOf(page, v)).drafts).toEqual([correction])

    // 知らせを読んでから改めて押すと、今の下書き（第3版）の窓が開く。低い画面でも、注意とボタンが見える
    await page.setViewportSize({ width: 1366, height: 660 })
    await finalize.click()
    const dialog = page.getByRole('dialog', { name: '訂正を確定する' })
    await expect(dialog).toContainText('架空の理由：タブBの2回目')
    await expect(dialog.getByText('保存できなかった入力（訂正の下書き（第2版）に書いたもの）が残っています。写した文のほかは、この内容に入っていません。')).toBeInViewport({ ratio: 1 })
    for (const name of ['やめる', '訂正を確定する']) await expect(dialog.getByRole('button', { name, exact: true })).toBeInViewport({ ratio: 1 })
    await snap(page, `finalize-with-kept-${once ? 'press' : when === '1回目の応答が返った後' ? 'after' : 'before'}`)
    await dialog.getByRole('button', { name: 'やめる' }).click()
    await expect(kept(page)).toContainText('タブAで書き')
  })
