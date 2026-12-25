// #1057 継続管理の日数の設定の画面（docs/specs/missed-lab-follow-up.md 12.8 の4、#1057 の画面の設計の7節）。本物の API で確かめる。
//  (1) 管理者が 1366×768 と 1920×1080 で開いた直後に、説明の文が全部見える。
//  (2) 2つのタブで開き、片方で保存した後にもう片方で保存すると 409 で置き換えず、入力と理由が残り、今の値が替わる。
//  (3) 1366×660・理由500文字・結果が分からない状態で、窓のボタンが見え、閉じた後のフォーカスが body でない。
//  (4) 画面で保存した日数（検査の結果なし・次回の目安。#561）が、看護師の継続管理の一覧の条件の文に出る。
// 終わりに3つの設定を既定（使わない）へ戻す（ほかの通し試験の抽出に影響しないように）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e care-settings
import type { Locator, Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { loginByScreen } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

const labTitle = '検査の結果がない指示を拾う日数'
const guideTitle = '次回の目安を過ぎた患者を拾う日数'
const repickTitle = '対応済みにした後の拾い直しの日数'
const texts = [
  '医師が記録した次回の目安の日から、この日数以上たっても、目安の後の予約がない患者を拾います。日数は医師が決めてください。1〜365日。使わないときは「使わない」を選びます。',
  '継続管理の台帳の患者だけに効きます。本体の「次回の目安・予約なし」の一覧の印には効きません。',
  '日数の設定は、次の抽出から効きます。使わない設定では、その条件で患者を拾いません。',
  '検査会社から結果が届くまでの日数より短くすると、結果を待っている指示も拾います。日数は医師が決めてください。1〜180日。使わないときは「使わない」を選びます。',
  '検査が済んでいても、結果が「照合できなかった結果」に残っている患者は拾います。患者に連絡する前に、その一覧を確かめる必要があります。',
  '対応済みで閉じた作業の患者が条件に当たり続けているとき、閉じてから何日たったら、もう一度拾うかを決めます。受診中断と検査の結果なしの両方に効きます。日数は医師が決めてください。1〜365日。',
  '「使わない」では、日数がたっただけでは拾い直しません。「閉じた後も残っている患者」に出ます。',
]

const card = (page: Page, title: string): Locator => page.getByRole('region', { name: title })

async function openSettings(page: Page): Promise<void> {
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '継続管理の設定' }).click()
  await expect(card(page, labTitle)).toBeVisible()
}

async function fill(page: Page, title: string, days: string, reason: string): Promise<void> {
  const target = card(page, title)
  await target.getByRole('radio', { name: '使う', exact: true }).check()
  await target.getByRole('textbox', { name: `${title}（日数）` }).fill(days)
  await target.getByRole('textbox', { name: /変える理由/ }).fill(reason)
}

async function openConfirm(page: Page, title: string): Promise<Locator> {
  await card(page, title).getByRole('button', { name: '内容を確かめて保存する' }).click()
  const dialog = page.getByRole('dialog', { name: `${title}を保存する` })
  await expect(dialog).toBeVisible()
  return dialog
}

/** 3つの設定を既定（使わない）へ戻す。 */
async function restore(page: Page): Promise<void> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const rows = (await (await page.request.get('/api/settings')).json()) as { key: string; revision: number }[]
  for (const key of ['care.extraction.next_visit_overdue_days', 'care.extraction.lab_overdue_days', 'care.extraction.repick_after_close_days']) {
    const revision = rows.find((r) => r.key === key)?.revision ?? 0
    const response = await page.request.put(`/api/settings/${key}`, {
      headers: { 'X-XSRF-TOKEN': token },
      data: { useDefault: true, expectedRevision: revision, reason: '架空の通し試験（#1057）の後始末' },
    })
    expect(response.status()).toBe(200)
  }
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

test('#1057：管理者が継続管理の日数の設定を見て変えられ、先に変わっていれば置き換えず、保存した日数が一覧の条件に出る', async ({ page, context }) => {
  test.setTimeout(240_000)
  await page.setViewportSize({ width: 1366, height: 768 })
  await page.goto('/')
  await loginByScreen(page, 'dev-admin', { exact: true })
  try {
    await openSettings(page)
    for (const size of [{ width: 1920, height: 1080 }, { width: 1366, height: 768 }]) {
      await page.setViewportSize(size)
      for (const text of texts) await expect(page.getByText(text, { exact: true })).toBeInViewport({ ratio: 1 })
      await snap(page, `care-settings-${size.width}`)
    }

    // 2つのタブ（同じセッション）で開く。
    const other = await context.newPage()
    await other.setViewportSize({ width: 1366, height: 768 })
    await other.goto('/')
    await openSettings(other)
    await fill(other, labTitle, '21', '架空の医師が決めた日数（別のタブ）')

    await fill(page, labTitle, '14', '架空の医師が決めた日数')
    let dialog = await openConfirm(page, labTitle)
    await expect(dialog.getByRole('button', { name: 'やめる' })).toBeFocused()
    await snap(page, 'care-settings-confirm')
    await dialog.getByRole('button', { name: '保存する' }).click()
    await expect(card(page, labTitle).getByText(/保存しました（\d\d:\d\d）。次の抽出から効きます。$/)).toBeVisible()
    await expect(card(page, labTitle).getByRole('heading', { name: labTitle })).toBeFocused()
    await snap(page, 'care-settings-saved')

    // 次回の目安の日数（#561。next-visit-follow-up.md 12.5）も、同じ画面で保存できる。
    await fill(page, guideTitle, '14', '架空の医師が決めた日数')
    dialog = await openConfirm(page, guideTitle)
    await expect(dialog.getByText('次の抽出から、次回の目安の日から14日以上たっても、目安の後の予約がない患者を拾います。', { exact: false })).toBeVisible()
    await dialog.getByRole('button', { name: '保存する' }).click()
    await expect(card(page, guideTitle).getByText(/保存しました（\d\d:\d\d）。次の抽出から効きます。$/)).toBeVisible()
    await expect(card(page, guideTitle).getByText(/今の値：/)).toContainText('14日')

    dialog = await openConfirm(other, labTitle)
    await dialog.getByRole('button', { name: '保存する' }).click()
    await expect(card(other, labTitle).getByText(/この設定は、先に変更されています/)).toBeVisible()
    await expect(card(other, labTitle).getByText(/今の値：/)).toContainText('14日')
    await expect(card(other, labTitle).getByRole('textbox', { name: `${labTitle}（日数）` })).toHaveValue('21')
    await expect(card(other, labTitle).getByRole('textbox', { name: /変える理由/ })).toHaveValue('架空の医師が決めた日数（別のタブ）')
    await expect(card(other, labTitle).getByRole('heading', { name: labTitle })).toBeFocused()
    await snap(other, 'care-settings-conflict')
    await other.close()

    // 低い画面・理由500文字・結果が分からない（応答だけを落とす）。
    await page.setViewportSize({ width: 1366, height: 660 })
    await page.route('**/api/settings/care.extraction.repick_after_close_days', (route) => route.fulfill({ status: 500, body: '' }))
    await fill(page, repickTitle, '60', '架空の理由'.repeat(100))
    dialog = await openConfirm(page, repickTitle)
    await dialog.getByRole('button', { name: '保存する' }).click()
    await expect(dialog.getByText(/保存できたかどうか確かめられませんでした/)).toBeInViewport({ ratio: 1 })
    await expect(dialog.getByRole('button', { name: '保存する' })).toBeInViewport({ ratio: 1 })
    await expect(dialog.getByRole('button', { name: 'やめる' })).toBeInViewport({ ratio: 1 })
    await snap(page, 'care-settings-unknown-660')
    await dialog.getByRole('button', { name: 'やめる' }).click()
    await expect(card(page, repickTitle).getByText(/前の保存ができたかどうかは、確かめられていません/)).toBeVisible()
    await expect(card(page, repickTitle).getByRole('heading', { name: repickTitle })).toBeFocused()
    await page.unroute('**/api/settings/care.extraction.repick_after_close_days')

    // 保存した日数が、看護師の一覧の条件に出る。
    await page.setViewportSize({ width: 1366, height: 768 })
    await logout(page)
    await loginByScreen(page, 'dev-nurse', { exact: true })
    await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '継続管理（対応候補）' }).click()
    await expect(page.getByText(/検査の日から14日以上たっても/).first()).toBeVisible()
    await expect(page.getByText(/次回の目安の日から14日以上たっても、目安の後の予約がない/).first()).toBeVisible()
    await logout(page)
    await loginByScreen(page, 'dev-admin', { exact: true })
  } finally {
    await restore(page)
  }
})
