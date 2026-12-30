// #1475 の実装者の試験（受入テストではない）：打って探して選ぶ欄（薬・病名）で、打った直後に、欄と Enter で選ばれる候補が見えている。
// 欄と候補の間に印を置いた版では、低い画面で候補が面の外へ出て、見ていない薬が Enter で入った（PR #1496 の画面の確認 M1）。
// 測る前に、試験の側から面を送らない（打つ人が見る、そのままの位置で測る）。
// 架空の患者と、開発用の架空のマスタだけを使う。スクロールバーは描かれない（ヘッドレスの Chromium）。
import type { Locator, Page } from '@playwright/test'
import { apiHeaders, loginByScreen } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

type Json = Record<string, unknown>
async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const r = await page.request.fetch(path, { method, headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' }, data: body === undefined ? undefined : JSON.stringify(body) })
  expect(r.status(), `${method} ${path}`).toBeLessThan(400)
  return (await r.json()) as Json
}

/** 架空の患者と、担当医 dev-doctor の受付を作り、dev-doctor で診察を始める。 */
async function startVisit(page: Page): Promise<void> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const letters = 'アイウエオカキクケコサシスセソタチツテト'
  const kana = `カクウ ${Array.from({ length: 6 }, () => letters[Math.floor(Math.random() * letters.length)]).join('')}`
  const patient = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name: '試験 太郎', nameKana: kana, birthDate: '1975-04-16', sex: 'male', postalCode: null, address: null, phone: null })
  await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: patient.patientId, departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId, visitKind: 'first', identityLinkAcknowledged: false,
  })
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await loginByScreen(page, 'dev-doctor')
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: String(patient.patientNumber).padStart(7, '0') })
  await row.click()
  await row.press('Enter')
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByText('診察中', { exact: true }).first()).toBeVisible()
}

/** 要素の上の端から下の端までのうち、送れる面のどれにも隠れずに見えている割合（縦だけ）。ほかの要素に覆われていれば 0。 */
const shownPart = (at: Locator) =>
  at.evaluate((el) => {
    const box = el.getBoundingClientRect()
    let [top, bottom] = [Math.max(box.top, 0), Math.min(box.bottom, window.innerHeight)]
    for (let p = el.parentElement; p !== null; p = p.parentElement) {
      if (getComputedStyle(p).overflowY === 'visible') continue
      const pane = p.getBoundingClientRect()
      top = Math.max(top, pane.top)
      bottom = Math.min(bottom, pane.bottom)
    }
    if (bottom <= top) return 0
    const hit = document.elementFromPoint(box.left + Math.min(20, box.width / 2), (top + bottom) / 2)
    return hit !== null && el.contains(hit) ? (bottom - top) / box.height : 0
  })
const expectShown = (at: Locator, what: string) => expect.poll(() => shownPart(at), what).toBeGreaterThan(0.98)

async function expectPickVisible(page: Page, scope: Locator, name: string, text: string, size: string): Promise<void> {
  const field = scope.getByRole('combobox', { name, exact: true })
  const chosen = scope.getByRole('listbox').locator('[role="option"][aria-selected="true"]')
  await field.click()
  await page.keyboard.type(text, { delay: 40 })
  await expect(chosen).toHaveCount(1)
  await expectShown(field, `${size}：打った直後の${name}の欄`)
  await expectShown(chosen, `${size}：打った直後に、Enter で選ばれる${name}の候補`)
  // ↓で移った先も見えている（一覧は中を送る）
  for (let i = 0; i < 3; i++) await page.keyboard.press('ArrowDown')
  await expect(chosen).toHaveCount(1)
  await expectShown(chosen, `${size}：↓で移った先の${name}の候補`)
  // Tab で離れると、戻すボタンに移り、見えている（送れる一覧で止まらない）
  await page.keyboard.press('Tab')
  const restore = scope.getByRole('button', { name: '打った文字を消す' })
  await expect(restore).toBeFocused()
  await expectShown(restore, `${size}：Tab で移った戻すボタン`)
}

for (const size of [{ width: 1366, height: 660 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }]) {
  const label = `${size.width}×${size.height}`
  test(`#1475：${label} で薬・病名を打った直後に、欄と Enter で選ばれる候補が見えている。↓で移った候補と、Tab で移った戻すボタンも見えている`, async ({ page }) => {
    test.setTimeout(180000)
    await page.setViewportSize(size)
    await startVisit(page)
    await page.getByRole('tab', { name: /^処方/ }).click()
    const pane = page.getByRole('region', { name: '今回の指示' })
    await pane.getByRole('button', { name: '新しい処方を書く' }).click()
    await expectPickVisible(page, pane, '薬', '架空', label)
    await pane.getByRole('button', { name: '打った文字を消す' }).click()

    await pane.getByRole('tab', { name: /^病名/ }).click()
    await pane.getByRole('button', { name: '病名を付ける' }).click()
    await expectPickVisible(page, pane, '病名', '糖尿', label)
  })
}
