// #1415 の PR A の、実装者の通し試験（画面の設計6節の確かめの表で、実装者が足すとした分）。受入テストは lab-frame.e2e.ts。
// - V-14 のうち検査結果の画面（LR）：管理栄養士が値を読む。結果がある患者と、ない患者（experience-design.md 7節）
// - 報告の区画の端いっぱいの知らせで、フォーカスの印が切れない（UI-7-3。PR #1574 の画面の確認 U3）
// - 区画の中で送っても、Shift+Tab で戻った先が、留めた列・留めた見出しの下に隠れない（UI-7-3）
// V-14 は「予約一覧（栄養指導）から患者を開く」だが、ここでは F2（患者を探す）で開く。開いた後の画面は同じ。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-frame-panes
import type { Locator, Page } from '@playwright/test'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import {
  addAllergy, apiOk, button, daysAgo, importLab, main, nav, openPatient, prepareLongPatient, sameDay, staffPage, type Visit,
} from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { expectSeen, hiddenBecause } from './support/visible.ts'

const birthDate = '1958-03-14'
const slash = (at: Date) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(at).replaceAll('-', '/')
const heading = (page: Page, v: Visit) => main(page).getByRole('heading', { level: 1, name: new RegExp(`^検査結果\\s*対象：患者ID ${v.number}\\s*${v.name}$`) })
const table = (page: Page) => main(page).getByRole('table', { name: '検査結果の時系列' })
const report = (page: Page, at: Date) => main(page).getByRole('article', { name: `検査結果 採取 ${slash(at)}` })
const openResults = (page: Page) => button(nav(page), '検査結果').click()

/** 帯2の、患者を見分ける項目（V-14：患者ID・氏名・生年月日と年齢・アレルギーの印。カナと同じ読みの印も）。 */
const identity = (page: Page, v: Visit): [string, Locator][] => {
  const band = page.getByRole('region', { name: '開いている患者' })
  return [
    ['帯2の患者ID', band.getByText(v.number, { exact: true })],
    ['帯2の氏名', band.getByText(v.name, { exact: true })],
    ['帯2のカナ', band.getByText(v.kana, { exact: true })],
    ['帯2の生年月日と年齢', band.getByText(/^1958\/03\/14（満\d+歳）$/)],
    ['帯2の同じ読みの印', band.getByText('同じ読みの患者あり', { exact: true })],
    ['帯2の薬のアレルギー', band.getByText(/^アレルギー[：:]/).first()],
  ]
}

test('#1415・V-14（検査結果の画面だけ。患者は F2 で開く）・UI-2-4・UI-6-10：管理栄養士・1366×660 と 1366×768・氏名とカナが長くアレルギーのある患者で、検査結果を開いた直後に、帯2の患者の項目・見出しの行・最新の報告の見出し（採取日・未確認）・先頭の項目の値（単位つき）が、送らずに全部見える。確認の操作は出ない。結果のない患者では、空の文と見出しの行が見える', async ({ page, browser }) => {
  await sameDay(page, 300_000)
  const [admin, clerk, doctor, dietitian] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor'), await staffPage(browser, 'dev-dietitian')]
  const filled = await prepareLongPatient(clerk.page)
  const empty = await prepareLongPatient(clerk.page)
  for (const v of [filled, empty]) await addAllergy(doctor.page, v)
  const [older, newest] = [daysAgo(35), daysAgo(3)]
  for (const at of [older, newest]) await importLab(admin.page, clerk.page, filled, birthDate, at)

  const d = dietitian.page
  for (const height of [660, 768]) {
    const at = `1366×${height}`
    await test.step(`${at}：結果のある患者`, async () => {
      await resizeAndSettle(d, { width: 1366, height })
      await openPatient(d, filled)
      await openResults(d)
      const shown = report(d, newest)
      await expect(shown).toBeVisible()
      await layoutSettled(d)
      const first = shown.getByRole('listitem').first()
      await expectSeen([
        ...identity(d, filled),
        [`${at}：見出し`, heading(d, filled)],
        [`${at}：未確認の件数`, main(d).getByText('未確認 2件', { exact: true })],
        [`${at}：［読み直す］`, button(main(d), '読み直す')],
        [`${at}：報告の見出し（採取日）`, shown.getByText(`検査結果（採取 ${slash(newest)}）`, { exact: true })],
        [`${at}：報告の確認の状態`, shown.getByRole('heading').getByText('未確認', { exact: true })],
        [`${at}：先頭の項目の名前`, first.getByText('HbA1c', { exact: true })],
        [`${at}：先頭の項目の値（単位つき）`, first.getByText('7.40 %', { exact: true })],
        [`${at}：表の最新の採取日`, table(d).getByRole('button', { name: slash(newest) })],
        [`${at}：表の先頭の項目`, table(d).getByRole('rowheader', { name: /^HbA1c/ }).first()], // 検査会社が違うと、同じ項目でも別の行になる
      ])
      await expect(button(main(d), '確認済みにする'), '管理栄養士に確認の操作が出た').toHaveCount(0)
    })
    await test.step(`${at}：結果のない患者`, async () => {
      await openPatient(d, empty)
      await openResults(d)
      const text = main(d).getByText('この患者の検査結果はありません。', { exact: true })
      await expect(text).toBeVisible()
      await layoutSettled(d)
      await expectSeen([...identity(d, empty), [`${at}：見出し`, heading(d, empty)], [`${at}：空の文`, text], [`${at}：［読み直す］`, button(main(d), '読み直す')]])
    })
  }
  for (const s of [admin, clerk, doctor, dietitian]) await s.close()
})

test('#1415・UI-7-3：1366×660 の医師で、8報告の表を右の端まで送ってから Shift+Tab で前の列へ戻っても、列の見出しのボタンが留めた項目の列に隠れない。報告を最後まで送ってから Shift+Tab で上の［対応を指示する］へ戻っても、留めた報告の見出しに隠れない', async ({ page, browser }) => {
  await sameDay(page, 300_000)
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  const v = await prepareLongPatient(clerk.page)
  const days = Array.from({ length: 8 }, (_, i) => daysAgo(3 + 7 * i))
  for (const at of days) await importLab(admin.page, clerk.page, v, birthDate, at)

  const p = doctor.page
  await resizeAndSettle(p, { width: 1366, height: 660 })
  await openPatient(p, v)
  await openResults(p)
  const newest = days[0]!
  await expect(report(p, newest)).toBeVisible()

  await test.step('表の列', async () => {
    const columns = days.toReversed().map((at) => table(p).getByRole('button', { name: slash(at) }))
    const item = table(p).getByRole('columnheader', { name: '項目', exact: true })
    // いちばん新しい列にフォーカスを置くと、表は右の端へ送られ、古い列は項目の列の下に入る
    await columns.at(-1)!.focus()
    expect(await hiddenBecause(columns[0]!), '場面：表が右へ送られず、古い列が隠れていない').not.toBeNull()
    for (const column of columns.slice(0, -1).toReversed()) {
      await p.keyboard.press('Shift+Tab')
      await expect(column).toBeFocused()
      await layoutSettled(p)
      expect.soft(await hiddenBecause(column), '戻った列の見出しが隠れた').toBeNull()
      const [c, fixed] = [(await column.boundingBox())!, (await item.boundingBox())!]
      expect.soft(c.x, '戻った列の見出しが、留めた項目の列に重なった').toBeGreaterThanOrEqual(fixed.x + fixed.width - 1)
    }
  })

  await test.step('報告の区画', async () => {
    // 確認済みの報告には、上に［対応を指示する］、下に［結び付けを確かめる］が出る
    const shown = report(p, newest)
    await button(shown, '確認済みにする').click()
    const dialog = p.getByRole('dialog')
    await button(dialog, '確認済みにする').click()
    await button(dialog, '対応を指示せずに閉じる').click()
    await expect(dialog).toHaveCount(0)
    const [upper, lower] = [button(shown, '対応を指示する'), button(shown, '結び付けを確かめる')]
    await expect(upper).toBeVisible()
    const head = shown.locator('header')
    await lower.focus()
    await lower.evaluate((el) => {
      let n = el.parentElement
      while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowY)) n = n.parentElement
      if (n !== null) n.scrollTop = n.scrollHeight
    })
    await layoutSettled(p)
    expect(await hiddenBecause(upper), '場面：報告が送られず、［対応を指示する］が隠れていない').not.toBeNull()
    await p.keyboard.press('Shift+Tab')
    await expect(upper).toBeFocused()
    await layoutSettled(p)
    expect.soft(await hiddenBecause(upper), '戻った［対応を指示する］が隠れた').toBeNull()
    const [b, h] = [(await upper.boundingBox())!, (await head.boundingBox())!]
    expect.soft(b.y, '戻った［対応を指示する］が、留めた報告の見出しに重なった').toBeGreaterThanOrEqual(h.y + h.height - 1)
  })
  for (const s of [admin, clerk, doctor]) await s.close()
})

test('#1415・UI-7-3（検査結果。医師・1366×660）：開いた報告が、もうこの患者の結果にないときの知らせにキーボードで着くと、フォーカスの印の左右と下が、報告の区画の中に見える（ほかの報告が1つある患者）', async ({ page, browser }) => {
  await sameDay(page, 300_000)
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  const v = await prepareLongPatient(clerk.page)
  for (const at of [daysAgo(3), daysAgo(10)]) await importLab(admin.page, clerk.page, v, birthDate, at)
  const p = doctor.page
  type Report = { reportId: string; collectedOn: string }
  const reports = (await apiOk(p, 'GET', `/api/patients/${v.patientId}/lab-results`)).reports as Report[]
  const gone = reports.toSorted((a, b) => b.collectedOn.localeCompare(a.collectedOn))[0]!.reportId
  // 新しい報告に指示を出し、結果への対応から［この報告の結果を開く］で開く
  const resultIds = ((await apiOk(p, 'GET', `/api/lab-reports/${gone}`)).items as { resultId: string }[]).map((x) => x.resultId)
  const common = { patientId: v.patientId, linkNo: 1, resultIds }
  const { reviewId } = await apiOk(p, 'POST', `/api/lab-reports/${gone}/reviews`, { requestId: crypto.randomUUID(), ...common })
  const { kindId } = ((await apiOk(p, 'GET', '/api/lab-followup-kinds')).items as { kindId: string; code: string }[]).find((k) => k.code === 'phone')!
  await apiOk(p, 'POST', `/api/lab-reports/${gone}/follow-ups`, { requestId: crypto.randomUUID(), ...common, reviewId, kindId, memo: null, encounterId: null, completeAtVisit: false, occurredAt: null, note: null })

  await resizeAndSettle(p, { width: 1366, height: 660 })
  await openPatient(p, v)
  await button(nav(p), '結果への対応').click()
  const open = button(main(p), 'この報告の結果を開く')
  await expect(open).toBeVisible()
  // 開くまでの間に、その報告の結び付けが取り消された（結果の表の応答から、その報告だけを除く）
  await p.route(new RegExp(`/api/patients/${v.patientId}/lab-results(\\?.*)?$`), async (route) => {
    const response = await route.fetch()
    const body = (await response.json()) as { reports: Report[] }
    await route.fulfill({ response, json: { ...body, reports: body.reports.filter((r) => r.reportId !== gone) } })
  })
  await open.focus()
  await p.keyboard.press('Enter')
  const notice = p.locator('*:focus')
  await expect(notice).toContainText('選んだ結果は、もうこの患者の結果ではありません')
  await layoutSettled(p)
  const cut = await notice.evaluate((el) => {
    const style = getComputedStyle(el)
    if (style.outlineStyle === 'none' || parseFloat(style.outlineWidth) < 3) return ['印がない']
    const out = parseFloat(style.outlineOffset) + parseFloat(style.outlineWidth)
    let pane = el.parentElement!
    while (!/(auto|scroll)/.test(getComputedStyle(pane).overflowY)) pane = pane.parentElement!
    const [a, r] = [pane.getBoundingClientRect(), el.getBoundingClientRect()]
    const left = a.left + pane.clientLeft
    const beyond = { 左: left - (r.left - out), 右: r.right + out - (left + pane.clientWidth), 下: r.bottom + out - (a.top + pane.clientTop + pane.clientHeight) }
    return Object.entries(beyond).filter(([, px]) => px > 1).map(([side]) => side)
  })
  expect(cut, 'フォーカスの印で、報告の区画の端で切れた辺').toEqual([])
  for (const s of [admin, clerk, doctor]) await s.close()
})
