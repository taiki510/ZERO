// #821(2)（リスクA）の受入テスト（実装前。テスト担当）：病名の表の置き方を、本物のブラウザで測る（【画面の設計】2026-12-30 の3節・8節）。
//   面が横にはみ出さない・病名の列が最も広い・見出しが上に留まる・留まった見出しに、キーボードで戻った行と確定した後の行が隠れない・［取消にする］と隣のボタンの間。
// 確かめる状態：上限（200文字）の病名に、主病・疑い・マスタにない病名の印が全部付いた行と、短い名前の行、転帰済みの長い行。
// 行と窓・送った先の病名の一致、ボタンの重さ、読めなかったときの表示は、画面の試験（web/src/diseases/diseasePanelLayout.acceptance.test.tsx）が見る。
// 処方・検査の面の横のはみ出しと操作の列は prescription-panel-layout（#821(1)）が見るので、ここでは重ねない。架空の患者・架空の病名だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e disease-table-layout
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { layoutSettled } from './support/layout.ts'
import { apiOk, openExam, prepareVisit, sameDay, startExamination, uniqueKana, type Visit } from './support/nutrition.ts'
import { logout } from './support/prescriptionSlips.ts'
import { expectSeen, hiddenBecause, unseen } from './support/visible.ts'

const sizes = [
  { width: 1366, height: 660 },
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
]
/** 病名の文字数の上限（200文字）。 */
const longName = (head: string) => `${head}${'架空の長い病名の'.repeat(30)}`.slice(0, 200)
const LONG = longName('長い病名の継続中')
const LONG_CLOSED = longName('長い病名の転帰済み')
const shorts = ['ア', 'イ', 'ウ', 'エ', 'オ', 'カ', 'キ', 'ク'].map((x) => `架空の短い病名${x}`)

type Option = { primary?: boolean; suspected?: boolean; cured?: boolean }
const addDisease = (page: Page, v: Visit, text: string, o: Option = {}) =>
  apiOk(page, 'POST', `/api/encounters/${v.encounterId}/diseases`, {
    requestId: crypto.randomUUID(),
    patientId: v.patientId,
    disease: {
      name: { coded: false, text }, modifiers: [], startedOn: '2026-01-01', suspected: o.suspected ?? false, primary: o.primary ?? false,
      outcome: o.cured === true ? { kind: 'cured', on: '2026-02-01' } : { kind: 'none' },
    },
  })

/** 病名の入った受付を医師が開き、病名の面（転帰済みも表示）を出す。 */
async function openDiseases(page: Page, size: { width: number; height: number }): Promise<Locator> {
  await page.setViewportSize(size)
  await page.goto('/')
  await sameDay(page, 240000)
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareVisit(page, '試験 梅子', '1961-05-05', uniqueKana(6))
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await startExamination(page, v)
  await addDisease(page, v, LONG, { primary: true, suspected: true })
  for (const name of shorts) await addDisease(page, v, name)
  await addDisease(page, v, LONG_CLOSED, { cured: true })
  await openExam(page, v)
  const tab = page.getByRole('tablist', { name: '指示の面' }).getByRole('tab', { name: /^病名/ })
  await tab.click()
  const pane = page.getByRole('tabpanel', { name: /^病名/ })
  await expect(pane.getByRole('row').filter({ hasText: LONG })).toHaveCount(1)
  await pane.getByRole('button', { name: '表示する' }).click()
  await expect(pane.getByRole('row').filter({ hasText: LONG_CLOSED })).toHaveCount(1)
  await layoutSettled(page)
  return pane
}
const row = (pane: Locator, name: string) => pane.getByRole('row').filter({ hasText: name })
const openTable = (pane: Locator) => pane.getByRole('table').filter({ hasText: LONG })
const closedTable = (pane: Locator) => pane.getByRole('table').filter({ hasText: LONG_CLOSED })

/** 面の右の端より外へ出ているもの（面と、面の中の区画の中身の幅も見る）。 */
const wider = (pane: Locator) =>
  pane.evaluate((root) => {
    const right = root.getBoundingClientRect().left + root.clientWidth
    const out: string[] = []
    for (const el of [root, ...root.querySelectorAll<HTMLElement>('*')]) {
      const overflow = getComputedStyle(el).overflowX
      if ((el === root || overflow === 'auto' || overflow === 'scroll') && el.scrollWidth > el.clientWidth + 1) out.push(`${el.tagName} の中身 ${el.scrollWidth}px > 幅 ${el.clientWidth}px`)
      const r = el.getBoundingClientRect()
      if (/^(TABLE|TD|TH|BUTTON|SPAN|STRONG|P)$/.test(el.tagName) && r.width > 0 && r.right > right + 1) out.push(`${el.tagName}「${(el.textContent ?? '').trim().slice(0, 12)}」の右端 ${Math.round(r.right)} > ${Math.round(right)}`)
    }
    return out
  })

for (const size of sizes) {
  const at = `${size.width}×${size.height}`

  test(`#821(2)：${at} で、200文字の病名と3つの印がある病名の表は横にはみ出さず、病名の列が最も広い。印と病名の文字は列の幅で切れず、［取消にする］は同じ段の隣のボタンからも、折れたときの上の段のボタンからも24px以上離れている`, async ({ page }) => {
    const pane = await openDiseases(page, size)
    expect.soft(await wider(pane), '横のはみ出し').toEqual([])
    for (const [name, table] of [['継続中', openTable(pane)], ['転帰済み', closedTable(pane)]] as const) {
      const widths = await table.getByRole('columnheader').evaluateAll((ths) => ths.map((th) => [(th.textContent ?? '').trim(), Math.round(th.getBoundingClientRect().width)] as const))
      const own = widths.find(([head]) => head === '病名')
      expect(own, `${name}の表に「病名」の列がない`).toBeDefined()
      const rest = widths.filter(([head]) => head !== '病名')
      expect.soft(own![1], `${name}の表の列の幅：${JSON.stringify(widths)}`).toBeGreaterThan(Math.max(...rest.map(([, w]) => w)))
    }
    const long = row(pane, LONG)
    for (const mark of ['主病', '疑い', 'マスタにない病名']) await expect.soft(long, mark).toContainText(mark)
    // マスタにない病名は、病名の文字にも破線の下線を引く（HZ-128）
    const underline = await long.getByText(LONG, { exact: true }).evaluate((el) => {
      const style = getComputedStyle(el)
      return `${style.textDecorationLine} ${style.textDecorationStyle}`
    })
    expect.soft(underline, 'マスタにない病名の下線').toBe('underline dashed')
    // 印と病名の文字が、列の幅で切れていない（省略・隠れがない）
    const cut = await long.evaluate((tr) => [...tr.querySelectorAll<HTMLElement>('td, td *')].filter((el) => el.scrollWidth > el.clientWidth + 1 && getComputedStyle(el).overflowX !== 'visible').map((el) => (el.textContent ?? '').slice(0, 12)))
    expect.soft(cut, '列の幅で切れている文字').toEqual([])

    for (const name of [LONG, shorts[0]!, LONG_CLOSED]) {
      const near = await row(pane, name).evaluate((tr) => {
        const buttons = [...tr.querySelectorAll('button')]
        const cancel = buttons.find((b) => b.textContent?.trim() === '取消にする')!
        const c = cancel.getBoundingClientRect()
        return buttons
          .filter((b) => b !== cancel)
          .map((b) => ({ name: b.textContent?.trim(), r: b.getBoundingClientRect() }))
          .filter(({ r }) => r.top < c.bottom && r.bottom > c.top)
          .map(({ name, r }) => ({ name, gap: Math.round(Math.max(c.left - r.right, r.left - c.right)) }))
          .filter(({ gap }) => gap < 24)
      })
      expect.soft(near, `「${name.slice(0, 12)}」の行で［取消にする］に近すぎるボタン`).toEqual([])
      // 1920 の細い器では、継続中の行の操作が2段に折れる（転帰済みの行は操作が少なく、折れない）。上の段のボタン（［訂正する］など）との間（HZ-152）
      const above = await row(pane, name).evaluate((tr) => {
        const buttons = [...tr.querySelectorAll('button')]
        const c = buttons.find((b) => b.textContent?.trim() === '取消にする')!.getBoundingClientRect()
        return buttons.map((b) => ({ name: b.textContent?.trim(), gap: Math.round(c.top - b.getBoundingClientRect().bottom) })).filter(({ gap }) => gap > -1)
      })
      if (size.width === 1920 && name !== LONG_CLOSED) expect.soft(above.length, `場面：「${name.slice(0, 12)}」の行の操作が2段に折れている`).toBeGreaterThan(0)
      expect.soft(above.filter(({ gap }) => gap < 24), `「${name.slice(0, 12)}」の行で［取消にする］の上の段の近すぎるボタン`).toEqual([])
    }
  })

  test(`#821(2)・UI-7-6：${at} で、表を下へ送っても見出しが見え、Shift+Tab で上の行へ戻ったボタンも、確定した後にフォーカスの移った行も、留まった見出しに隠れない`, async ({ page }) => {
    const pane = await openDiseases(page, size)
    const last = row(pane, shorts.at(-1)!).getByRole('button', { name: '取消にする' })
    await last.focus()
    await last.scrollIntoViewIfNeeded()
    await layoutSettled(page)
    await expectSeen([['継続中の表の見出し「病名」', openTable(pane).getByRole('columnheader', { name: '病名', exact: true })]])

    // 最後の行から、継続中の表の先頭の行まで、1つずつ戻る
    const hidden: string[] = []
    const visited = new Set<string>()
    const total = await openTable(pane).locator('tbody').getByRole('button').count()
    for (let i = 1; i < total; i++) {
      await page.keyboard.press('Shift+Tab')
      const focused = page.locator(':focus')
      const place = await focused.evaluate((el) => `${(el.closest('tr')?.querySelector('td, th')?.parentElement?.textContent ?? '').slice(0, 18)}［${el.textContent?.trim()}］`)
      visited.add(place)
      const why = await hiddenBecause(focused)
      if (why !== null) hidden.push(`${place}：${why}`)
    }
    expect(visited.size, '戻ったボタンの数').toBeGreaterThan(shorts.length * 3)
    expect.soft(hidden, '見出しなどに隠れたボタン').toEqual([])

    // 送った位置で変えて確定する。並びが変わっても、確定した行の病名と知らせが見える
    const name = shorts[3]!
    await row(pane, name).getByRole('button', { name: '主病・疑いを変える' }).click()
    const form = pane.locator('section').filter({ has: page.getByRole('button', { name: '内容を確かめて確定する' }) }).last()
    await form.getByRole('checkbox', { name: '疑い' }).check()
    await form.getByRole('button', { name: '内容を確かめて確定する' }).click()
    await page.getByRole('dialog').getByRole('button', { name: '確定する' }).click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    const done = row(pane, name)
    await expect(done).toContainText('確定しました')
    await expect.poll(() => done.evaluate((tr) => tr.contains(document.activeElement)), { message: '確定した行にフォーカスがない' }).toBe(true)
    await layoutSettled(page)
    for (const text of [name, '確定しました']) expect.soft(await unseen(done, text), `確定した行の「${text}」`).toBeNull()
  })
}
