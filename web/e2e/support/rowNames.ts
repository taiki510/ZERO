// 上に留まる列の見出しのある表で、↑ で戻ったときに、選んだ行の氏名が見出しの下に隠れないかを測る（K1 と K10 で使う。PR #1349 の画面の確認の U1）。
import { expect, type Locator, type Page } from '@playwright/test'
import { layoutSettled } from './layout.ts'

/**
 * 表の先頭の行から ↓ で最後の行まで送り、↑ で先頭の行まで1行ずつ戻る。戻る間に、選んだ行の上の端（氏名の行）が
 * 列の見出しに掛かった行を返す。最後の行まで送ったとき先頭の行が隠れたこと（表が送られたこと）も確かめる。
 */
export async function namesHiddenGoingUp(page: Page, table: Locator): Promise<string[]> {
  const rows = table.locator('tbody tr')
  const count = await rows.count()
  const overlap = (row: Locator) =>
    row.evaluate((tr) => {
      const head = tr.closest('table')?.tHead?.rows[0]?.cells[0]?.getBoundingClientRect().bottom ?? 0
      const name = tr.querySelector('button')?.getBoundingClientRect().top ?? Number.NEGATIVE_INFINITY
      return Math.round(head - name)
    })
  await rows.first().focus()
  for (let i = 1; i < count; i++) await page.keyboard.press('ArrowDown')
  await expect(rows.last()).toBeFocused()
  await layoutSettled(page)
  expect(await overlap(rows.first()), '場面：最後の行まで送っても、先頭の行が隠れていない').toBeGreaterThan(0)

  const hidden: string[] = []
  for (let i = count - 2; i >= 0; i--) {
    await page.keyboard.press('ArrowUp')
    const row = rows.nth(i)
    await expect(row).toBeFocused()
    await expect(row).toHaveAttribute('aria-selected', 'true')
    await layoutSettled(page)
    const over = await overlap(row)
    if (over > 0) hidden.push(`${i + 1}行目「${await row.getByRole('button').first().innerText()}」の氏名に、列の見出しが ${over}px 掛かる`)
  }
  return hidden
}
