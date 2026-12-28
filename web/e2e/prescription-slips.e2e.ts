// 処方箋の画面の通し試験（#996。リスクA）。実装より先に qa が書いた（実装前の受入テスト。画面がまだないので落ちる）。
// 本物のブラウザと手元で起動したアプリで、次を確かめる（docs/specs/prescription-slips.md 12.2・17.16）。
//   PS-42・PS-V2・HZ-006・HZ-007・HZ-562：2つのタブで同じ読みの P1・P1' の処方箋の画面を開き、P1' のタブで刷っても P1 の発行は増えず、逆も同じ。
//     同じタブで P1 の発行の応答（201・503 の後の送り直しの 200・Esc で閉じた後の 201）を遅らせ、P1' を開いた後に届けても、P1 の写しが印刷用の要素に置かれない。
//   PS-48・PS-V8・HZ-561：始末の窓が紙の状態を文字で出し、今の紙のときだけ「有効な処方箋がなくなります」を記録の前に出す。
//   PS-V1（主な時点だけ）・PS-V7・PS-V9（1枚・行1つだけ）・PS-44（ページ数だけ）：窓の見え方、刷る中身、アプリの画面を印刷したとき。
//   PS-V3・PS-44（紙の枠）・PS-V1（最も長い行と、結果が分からない間）：最後の2本。実装者（開発担当）が PR #1082 のレビュー（臨床安全 S1・コード M1・M4）で足した。
//     開発用の架空のマスタに200文字の薬がないので、応答の中身を長い値に差し替えて刷る。差し替える中身は support/slipScenes.json で、
//     サーバーが同じ値から作る中身と同じことを tests/Zero.Api.Tests/Orders/Issue996SlipFrameTests.cs が確かめる（段の数え方と紙の高さを、別々に合わせない）。
// 残りの通し試験（#1086）は prescription-slips-remaining.e2e.ts。部品は support/prescriptionSlips.ts。
// 印刷の画面は開かず、window.print を差し替えて、開いた時点の印刷用の要素の中身を覚える。PDF は page.pdf() で作る。
// 架空の患者だけを使う（同じ読みのカナを2人に付け、ほかの試験と重ならないよう毎回ちがう値にする）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e（CI は ci.yml の e2e）。
import { readFileSync } from 'node:fs'
import type { Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { resizeAndSettle } from './support/layout.ts'
import {
  afterPrint, apiOk, correct, holdIssue, logout, measureSheets, openPrintDialog, openSlips, papers, prepareVisit, prescribe, printArea, printed, recordPrints, uniqueKana,
  type Json, type Visit,
} from './support/prescriptionSlips.ts'

test.use({ viewport: { width: 1366, height: 768 } })

/** しばらくの間（画面が応答を当て終わるまで）ずっと、visit の氏名が印刷用の要素に置かれず、印刷の画面も開かない。 */
async function staysUnprinted(page: Page, visit: Visit): Promise<void> {
  for (let i = 0; i < 6; i++) {
    expect(await printArea(page)).not.toContain(visit.name)
    expect(await printed(page)).toEqual([])
    await page.waitForTimeout(250)
  }
}

/** 準備：同じ読みの P1・P1' と、それぞれの受付の院外の処方。終わると医事職員でログインしている。 */
async function prepareTwo(page: Page): Promise<[Visit, Visit]> {
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, kana, '1975-04-05', '架空 太郎')
  const p1dash = await prepareVisit(page, kana, '1975-04-06', '架空 太朗', [p1.patientId])
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await prescribe(page, p1)
  await prescribe(page, p1dash)
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  return [p1, p1dash]
}

test("PS-42・HZ-006・HZ-562：2つのタブで同じ読みの P1・P1' の処方箋の画面を開き、P1' のタブで刷っても P1 の発行は増えず、P1 の印刷用の要素に P1' が出ない。逆も同じ", async ({ page }) => {
  test.setTimeout(240000)
  const [p1, p1dash] = await prepareTwo(page)
  const tab2 = await page.context().newPage()
  await recordPrints(tab2)
  await tab2.goto('/')
  await openSlips(page, p1)
  await openSlips(tab2, p1dash)

  const dialog2 = await openPrintDialog(tab2)
  await expect(dialog2).toContainText(p1dash.number)
  await expect(dialog2).not.toContainText(p1.number)
  await dialog2.getByRole('button', { name: '印刷する' }).click()
  await expect.poll(async () => (await printed(tab2)).length).toBe(1)
  expect((await printed(tab2))[0]).toContain(p1dash.name)
  expect((await printed(tab2))[0]).toContain(p1dash.number)
  expect((await printed(tab2))[0]).not.toContain(p1.name)
  expect(await papers(page, p1)).toHaveLength(0)
  expect(await papers(page, p1dash)).toHaveLength(1)
  expect(await printArea(page)).not.toContain(p1dash.name)

  const dialog1 = await openPrintDialog(page)
  await expect(dialog1).toContainText(p1.number)
  await dialog1.getByRole('button', { name: '印刷する' }).click()
  await expect.poll(async () => (await printed(page)).length).toBe(1)
  expect((await printed(page))[0]).toContain(p1.name)
  expect((await printed(page))[0]).not.toContain(p1dash.name)
  expect(await papers(page, p1)).toHaveLength(1)
  expect(await papers(page, p1dash)).toHaveLength(1)
})

for (const [id, unknown] of [['(a) 発行の応答（201）', false], ['(b) 503 の後の［発行されたか確かめる］の応答（200）', true]] as const) {
  test(`PS-42・PS-V2 ${id}・HZ-007：P1 の応答を、P1' を開いた後に届けても、P1 の写しを印刷用の要素に置かず、印刷の画面を開かず、発行は記録されていると知らせる。発行は1枚だけ残る`, async ({ page }) => {
    test.setTimeout(240000)
    const [p1, p1dash] = await prepareTwo(page)
    await openSlips(page, p1)
    const hold = await holdIssue(page, unknown)
    const dialog = await openPrintDialog(page)
    await dialog.getByRole('button', { name: '印刷する' }).click()
    if (unknown) await page.getByRole('button', { name: '発行されたか確かめる' }).click()
    await expect.poll(hold.held).toBe(1)

    // 窓が背後の操作を止めているので、Esc で閉じてから別の患者を開く
    await page.keyboard.press('Escape')
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await openSlips(page, p1dash)
    await hold.release()

    await expect(page.getByText(/別の患者を開いたため、発行の結果を画面に出しませんでした。発行は記録されています。/)).toBeVisible()
    await staysUnprinted(page, p1)
    await expect(page.getByRole('banner')).toContainText(p1dash.number)
    expect(await papers(page, p1)).toHaveLength(1)
    expect(await papers(page, p1dash)).toHaveLength(0)
  })
}

test('PS-42・PS-V2 (c)：窓を Esc で閉じた後に届いた写しも置かず、印刷の画面を開かない。紙の一覧には発行が出る', async ({ page }) => {
  test.setTimeout(240000)
  const [p1] = await prepareTwo(page)
  await openSlips(page, p1)
  const hold = await holdIssue(page)
  const dialog = await openPrintDialog(page)
  await dialog.getByRole('button', { name: '印刷する' }).click()
  await expect(dialog).toContainText('閉じた後は、処方箋の画面の紙の一覧で確かめてください。')
  await expect.poll(hold.held).toBe(1)
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await hold.release()
  await staysUnprinted(page, p1)
  const [paper] = await papers(page, p1)
  await expect(page.getByText(paper.slipLabel).first()).toBeVisible()
  await expect(page.getByRole('dialog')).toHaveCount(0)
})

// 17.16 の PS-V8 の「再発行1回の後に訂正」だけでは、紙は2枚とも古い版になり、今の紙と置き換わった紙が並ばない。訂正の後に2枚刷って3つの状態を並べる。
test('PS-48・PS-V8・HZ-561：古い版の紙・再発行で置き換わった紙・今の紙の始末の窓が、対象の患者・発行の番号・紙の状態を文字で出し、今の紙のときだけ有効な処方箋がなくなる注意を記録の前に出す。窓を開くだけでは記録されない', async ({ page }) => {
  test.setTimeout(300000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const p1 = await prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎')
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const first = await prescribe(page, p1)

  /** 医師の画面で刷る（医師も刷れる。9.1）。 */
  const issue = async (button: string, title: string | RegExp, action: string, reason?: RegExp) => {
    const before = (await papers(page, p1)).length
    await openSlips(page, p1)
    const dialog = await openPrintDialog(page, button, title)
    if (reason !== undefined) await dialog.getByRole('radio', { name: reason }).check()
    await dialog.getByRole('button', { name: action }).click()
    await expect.poll(async () => (await papers(page, p1)).length).toBe(before + 1)
    await expect.poll(async () => (await printed(page)).length).toBeGreaterThan(0)
    await afterPrint(page)
    await page.getByRole('dialog', { name: '処方箋を印刷しました' }).getByRole('button', { name: /後で渡す/ }).click()
    await expect.poll(() => printArea(page)).toBe('')
  }
  await issue('内容を確かめて印刷する', '処方箋を印刷する', '印刷する')
  await correct(page, p1, first)
  await issue('内容を確かめて印刷する', '処方箋を印刷する（訂正の後の版）', '印刷する')
  await issue('再発行する', '処方箋を再発行する', '再発行する', /紙が出なかった/)
  await openSlips(page, p1)
  const all = await papers(page, p1)
  expect(all.map((p) => [p.issueNumber, p.status]).sort((a, b) => Number(a[0]) - Number(b[0]))).toEqual([[1, 'outdated'], [2, 'replaced'], [3, 'current']])

  const cases = [
    { n: 1, title: '古い処方箋の始末を記録する', state: /紙の状態：\s*古い版の紙/, warns: false },
    { n: 2, title: '前の紙の始末を記録する', state: /この紙は再発行で置き換わった紙です。/, warns: false },
    { n: 3, title: '今の紙の始末を記録する', state: /この紙は今の紙です。/, warns: true },
  ]
  for (const c of cases) {
    const label = all.find((p) => p.issueNumber === c.n)?.slipLabel ?? ''
    // 紙の行：［始末を記録する］を1つだけ含み、発行の番号が出ている、いちばん内側のまとまり
    const button = page.getByRole('region', { name: /この受付の院外処方/ }).locator('*').filter({ hasText: label }).filter({ has: page.getByRole('button', { name: '始末を記録する' }) }).last().getByRole('button', { name: '始末を記録する' })
    await button.click()
    const dialog = page.getByRole('dialog', { name: c.title })
    await expect(dialog).toContainText(p1.number)
    await expect(dialog).toContainText(p1.name)
    await expect(dialog).toContainText(label)
    await expect(dialog.getByText(c.state).first()).toBeVisible()
    const warning = dialog.getByText(/この処方の有効な処方箋がなくなります/)
    const record = dialog.getByRole('button', { name: '始末を記録する' })
    if (c.warns) {
      await expect(warning).toBeInViewport({ ratio: 1 })
      const [above, below] = [await warning.boundingBox(), await record.boundingBox()]
      expect(above!.y + above!.height).toBeLessThanOrEqual(below!.y)
    } else await expect(warning).toHaveCount(0)
    await expect(record).toBeDisabled()
    await page.keyboard.press('Escape')
    await expect(page.getByRole('dialog')).toHaveCount(0)
  }
  expect((await papers(page, p1)).filter((p) => p.status === 'settled')).toHaveLength(0)
})

test('PS-V1（8行の処方。開いた直後・最後までスクロールした後・発行の応答を待つ間だけ）・PS-V9（患者・薬・枚数だけ）・PS-44（ページ数だけ）・PS-V7（見本だけ。控えは見ていない）', async ({ page }) => {
  test.setTimeout(240000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const p1 = await prepareVisit(page, uniqueKana(), '1975-04-05', '架空 長太郎左衛門尉')
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await prescribe(page, p1, 8)
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await openSlips(page, p1)

  // PS-V7：刷るものがない PS を印刷すると、処方箋の見本でなく「この画面は、渡すための紙ではありません」だけになる
  await page.emulateMedia({ media: 'print' })
  await expect(page.getByText(/^この画面は、渡すための紙ではありません。/)).toBeVisible()
  await expect(page.locator('#root')).toBeHidden()
  await page.emulateMedia({ media: null })

  for (const height of [660, 768]) {
    await page.setViewportSize({ width: 1366, height })
    const dialog = await openPrintDialog(page)
    const visible = async () => {
      for (const text of [p1.name, p1.number, /1975\/04\/05（満\d+歳）/]) await expect(dialog.getByText(text).first()).toBeInViewport({ ratio: 1 })
      await expect(dialog.getByRole('button', { name: 'やめる' })).toBeInViewport({ ratio: 1 })
      await expect(dialog.getByRole('button', { name: '印刷する' })).toBeInViewport({ ratio: 1 })
    }
    await visible()
    await dialog.getByText(/ヘッダーとフッター/).scrollIntoViewIfNeeded()
    await visible()
    expect(await page.evaluate(() => document.documentElement.scrollHeight <= document.documentElement.clientHeight)).toBe(true)
    if (height === 660) {
      await dialog.getByRole('button', { name: 'やめる' }).click()
      await expect(page.getByRole('dialog')).toHaveCount(0)
    }
  }

  const preview = ((await apiOk(page, 'GET', `/api/encounters/${p1.encounterId}/prescription-slips`)).prescriptions as { preview: { pages: { pageCount: number; lines: { drugName: string; quantityText: string; directionsText: string }[] }[] } }[])[0].preview
  const dialog = page.getByRole('dialog', { name: '処方箋を印刷する' })
  await expect(dialog).toContainText(preview.pages[0].pageCount === 1 ? 'A5 で1枚' : new RegExp(`A5 で\\s*${preview.pages[0].pageCount}枚`))
  const hold = await holdIssue(page)
  await dialog.getByRole('button', { name: '印刷する' }).click()
  await expect.poll(hold.held).toBe(1)
  await expect(dialog.getByText(p1.name).first()).toBeInViewport({ ratio: 1 })
  await expect(dialog.getByText('発行しています…')).toBeInViewport({ ratio: 1 })
  await hold.release()
  await expect.poll(async () => (await printed(page)).length).toBe(1)

  // PS-V9・PS-44：刷る形で見えるのは印刷用の要素だけで、窓で見た行がすべてあり、PDF のページ数が枚数と同じ
  await page.emulateMedia({ media: 'print' })
  const paper = page.locator('#slip-print')
  await expect(paper).toBeVisible()
  await expect(page.locator('#root')).toBeHidden()
  await expect(paper).toContainText(p1.name)
  await expect(paper).toContainText(p1.number)
  for (const line of preview.pages.flatMap((p) => p.lines)) for (const text of [line.drugName, line.quantityText, line.directionsText]) await expect(paper).toContainText(text)
  const pdf = (await page.pdf({ format: 'A5', preferCSSPageSize: true })).toString('latin1')
  expect(pdf.match(/\/Type\s*\/Page[^s]/g)).toHaveLength(preview.pages[0].pageCount)
  await page.emulateMedia({ media: null })
  await afterPrint(page)
  await expect.poll(() => printArea(page)).toBe('')
  await expect(page.getByRole('dialog', { name: '処方箋を印刷しました' })).toBeVisible()
})

// ---- ここから下は実装者（開発担当）が足した試験（PR #1082 のレビューの直し） ----

type SceneLine = { lineNo: number; drugName: string; quantityLabel: string; quantityText: string; directionsText: string; noteText: string | null }
type Scene = { id: string; title: string; document: { reissue: { headline: string; remark: string } | null; remarks: string[]; slipLabel: string; pages: { pageNumber: number; pageCount: number; lines: SceneLine[] }[] } }
const scenes = JSON.parse(readFileSync(new URL('./support/slipScenes.json', import.meta.url), 'utf8')) as Scene[]

test('PS-44・PS-V3・HZ-561・HZ-562・HZ-563：どの場面の紙も、処方の各行・続きの印・以下余白・備考・第2公費・患者番号・発行の番号・枚数が、ページごとに A5 の枠の中にある（要素ごとに測る。中身は発行の応答を差し替えた最も長い値）', async ({ page }) => {
  test.setTimeout(300000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const p1 = await prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎')
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await prescribe(page, p1)
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await openSlips(page, p1)

  for (const [i, scene] of scenes.entries()) {
    const handler = async (route: Route) => {
      if (route.request().method() !== 'POST') return route.fallback()
      const response = await route.fetch()
      expect(response.status(), await response.text()).toBe(201)
      return route.fulfill({ response, json: { ...((await response.json()) as Json), document: scene.document } })
    }
    await page.route(/\/api\/prescriptions\/[^/]+\/slips$/, handler)
    const dialog = i === 0 ? await openPrintDialog(page) : await openPrintDialog(page, '再発行する', '処方箋を再発行する')
    if (i > 0) await dialog.getByRole('radio', { name: /紙が出なかった/ }).check()
    await dialog.getByRole('button', { name: i === 0 ? '印刷する' : '再発行する' }).click()
    await expect.poll(async () => (await printed(page)).length).toBe(i + 1)
    await page.emulateMedia({ media: 'print' })
    await expect(page.locator('#slip-print')).toBeVisible()

    const sheets = await measureSheets(page)
    const { pages, reissue, remarks, slipLabel } = scene.document
    expect(sheets, scene.title).toHaveLength(pages.length)
    for (const [n, sheet] of sheets.entries()) {
      const at = `${scene.title}（${pages.length}枚中${n + 1}枚目）`
      const { lines } = pages[n]
      const last = n === pages.length - 1
      // 刷るものが1つも欠けていない
      expect(sheet.parts.map((p) => p.name), at).toEqual([
        ...(n > 0 ? ['前の紙からの続き'] : []), ...lines.map((l) => `処方の行${l.lineNo}`), last ? '以下余白' : '次の紙に続く', 'リフィル可', '備考', '調剤済年月日', '第2公費', '患者番号', '発行の番号', '枚数',
      ])
      const text = (name: string) => sheet.parts.find((p) => p.name === name)?.text
      expect(text('発行の番号'), at).toContain(slipLabel)
      expect(text('枚数'), at).toBe(`${pages.length}枚中${n + 1}枚目`)
      expect(text('備考'), at).toBe([...(reissue === null ? [] : [reissue.remark]), ...remarks].join(''))
      // 要素ごとに、枠の中にある（0.1mm は描画の丸め）
      for (const part of sheet.parts) {
        expect(part.belowSheet, `${at}：「${part.name}」が紙の余白の内側から下にはみ出す長さ（mm）`).toBeLessThanOrEqual(0.1)
        if (part.inArea) expect(part.belowArea, `${at}：「${part.name}」が処方の欄の枠から下にはみ出す長さ（mm）`).toBeLessThanOrEqual(0.1)
      }
      expect(sheet.areaOverflow, `${at}：処方の欄の中身のあふれ（mm）`).toBeLessThanOrEqual(0.1)
      expect(sheet.sheetOverflow, `${at}：紙の中身のあふれ（mm）`).toBeLessThanOrEqual(0.1)
      expect(sheet.wideTexts, `${at}：欄の右か左にはみ出した文字`).toEqual([])
      const blank = sheet.parts.find((p) => p.name === '以下余白')
      if (last) expect(blank?.height, `${at}：「以下余白」に残る高さ（mm）`).toBeGreaterThanOrEqual(4.5)
      console.log(`計測 PS-44 ${at}：処方の欄 ${sheet.areaHeight.toFixed(1)}mm、以下余白 ${blank === undefined ? '―' : `${blank.height.toFixed(1)}mm`}`)
    }
    const pdf = (await page.pdf({ format: 'A5', preferCSSPageSize: true })).toString('latin1')
    expect(pdf.match(/\/Type\s*\/Page[^s]/g), scene.title).toHaveLength(pages.length)

    await page.emulateMedia({ media: null })
    await page.unroute(/\/api\/prescriptions\/[^/]+\/slips$/, handler)
    await afterPrint(page)
    await page.getByRole('dialog', { name: '処方箋を印刷しました' }).getByRole('button', { name: /後で渡す/ }).click()
    await expect.poll(() => printArea(page)).toBe('')
  }
})

test('PS-V1：同じ読みの患者がいて氏名とカナが長い患者の、8行（1行は薬名200字と長い補足）の窓で、開いた直後・発行の結果が分からない間・確かめ直している間も、対象の患者と操作のボタンが 1366×660 と 1366×768 でスクロールせずに見える', async ({ page }) => {
  test.setTimeout(240000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = `${uniqueKana()}${'ナガイナマエ'.repeat(3)}`
  const p1 = await prepareVisit(page, kana, '1975-04-05', `架空 ${'長太郎左衛門尉'.repeat(3)}`)
  await prepareVisit(page, kana, '1975-04-06', '架空 太朗', [p1.patientId])
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await prescribe(page, p1, 8)
  await logout(page)
  await loginByScreen(page, 'dev-clerk')

  // 窓に出す行だけを、最も長い値に差し替える（要約値・ID はサーバーのまま）
  const linesOf = (id: string) => scenes.find((s) => s.id === id)?.document.pages.flatMap((p) => p.lines) ?? []
  const longest = linesOf('longest-line-second-sheet').find((l) => l.noteText !== null)
  if (longest === undefined) throw new Error('場面のファイルに、補足のある最も長い行がない')
  await page.route(/\/api\/encounters\/[^/]+\/prescription-slips/, async (route: Route) => {
    const response = await route.fetch()
    const json = (await response.json()) as { prescriptions: { preview: { pages: unknown[] } }[] }
    json.prescriptions[0].preview.pages = [{ pageNumber: 1, pageCount: 2, lines: linesOf('reissue-two-sheets').slice(0, 7) }, { pageNumber: 2, pageCount: 2, lines: [{ ...longest, lineNo: 8 }] }]
    return route.fulfill({ response, json })
  })

  await openSlips(page, p1)
  const hold = await holdIssue(page, true)
  const dialog = await openPrintDialog(page)
  const seen = async (when: string, buttons: string[], notice?: RegExp) => {
    for (const height of [660, 768]) {
      await resizeAndSettle(page, { width: 1366, height })
      const at = `${when}（1366×${height}）`
      for (const text of [p1.name, p1.number, /1975\/04\/05（満\d+歳）/]) await expect(dialog.getByText(text).first(), at).toBeInViewport({ ratio: 1 })
      for (const name of buttons) await expect(dialog.getByRole('button', { name }), `${at}：［${name}］`).toBeInViewport({ ratio: 1 })
      if (notice !== undefined) await expect(dialog.getByText(notice).first(), at).toBeInViewport({ ratio: 1 })
      // 刷る内容の区画は、つぶれずに読める高さ（表の見出しと2行分）が残る
      const body = await dialog.getByRole('region', { name: '刷る内容' }).boundingBox()
      console.log(`計測 PS-V1 ${at}：刷る内容の区画 ${Math.round(body?.height ?? 0)}px`)
      expect(body?.height, `${at}：刷る内容の区画の高さ`).toBeGreaterThanOrEqual(72)
      expect(await page.evaluate(() => document.documentElement.scrollHeight <= document.documentElement.clientHeight), at).toBe(true)
    }
  }
  await seen('開いた直後', ['やめる', '印刷する'])
  await dialog.getByRole('button', { name: '印刷する' }).click()
  await expect(dialog.getByRole('button', { name: '発行されたか確かめる' })).toBeVisible()
  await seen('結果が分からない間', ['閉じる', '発行されたか確かめる'], /発行できたかどうか確かめられませんでした。/)
  await dialog.getByRole('button', { name: '発行されたか確かめる' }).click()
  await expect.poll(hold.held).toBe(1)
  await seen('確かめ直している間', ['閉じる'], /発行しています…/)
  await hold.release()
  await expect.poll(async () => (await printed(page)).length).toBe(1)
  expect(await papers(page, p1)).toHaveLength(1)
})
