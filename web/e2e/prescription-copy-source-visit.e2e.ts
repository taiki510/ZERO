// ［前回の処方を写す］の一覧と、写した処方の確定の窓の通し試験（#1397。リスクA。REQ-403・REQ-404 の5）。開発担当が書いた。
// 設計の正本は docs/specs/prescriptions-ui.md 5・7節と、チケット #1397 の画面の設計の8節。画面の試験（jsdom）では測れない、見える・切れないことを本物のブラウザで見る：
//   写す元の一覧：同じ日の2つの受付の処方が、受診の日・受付の時刻・診療科で見分けられ、訂正した処方に「訂正あり（第2版）」、開いている受付の処方に「この受付」が付く。
//     列が面からはみ出さず、［この処方を写す］が切れない・1字ずつの縦書きにならない（1366×660・1366×768・1920×1080）。
//     3剤の処方が2件続いても、どの薬がどの受診のものか分かる：行の下に線があり、受診の日・最初の薬・［この処方を写す］が同じ高さから始まり、薬は1剤ごとに分かれ、量・用法・日数が数字の途中で折れない（同じ3つの大きさ）。
//   確定の窓（V-07 のうち、患者ID・ボタン・元の受診の日だけ）：訂正した処方の写し・最も長い氏名の患者と医師で、［やめる］［確定する］と元の受診の日が、1366×660 で、開いた直後・送信中・結果が分からない間に見え続ける。
//     V-07 の表のうち、氏名・生年月日と年齢・8行の処方・最後まで送った後・1366×768 は、ここでは確かめない。
// 前の日の受診は API から作れないので、一覧の並びと切り方は API の試験（Issue1397*）が確かめる。確定の窓の元の受診の日と医師の氏名は、処方の一覧の応答のその2つだけを差し替える。写す元の一覧は、列の幅を最も厳しくするため、医師の氏名・訂正中の印・この受付の処方の量だけを差し替える（受診の日・受付は本物のまま）。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e prescription-copy-source-visit
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { snap } from './support/album.ts'
import { loginByScreen } from './support/devApp.ts'
import { apiOk, hhmm, own, prepareLongPatient, sameDay, startExamination, type Json, type Visit } from './support/nutrition.ts'

const LONG_DOCTOR = '架空 長名前医師左衛門之助輔'
const OLD_VISIT = '2026-11-14'

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const rxPanel = (page: Page) => page.getByRole('tabpanel', { name: /^処方/ })
const slash = (iso: string) => iso.replaceAll('-', '/')

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

/** 準備（API。医事職員で）：同じ日の2つ目の受付（内科）。 */
async function secondVisit(page: Page, first: Visit): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: first.patientId,
    departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: options.physicians.find((p) => p.displayName === '架空 医師')!.staffId,
    visitKind: 'return', identityLinkAcknowledged: false, sameDayReason: '架空の2回目の受付',
  })
  return { ...first, encounterId: String(encounter.encounterId) }
}

type Finalized = { prescriptionId: string; versionId: string }

/** 準備（API。医師で）：院外の処方（薬 count 剤）を確定する。base を渡すと、その処方を訂正して第2版を確定する。 */
async function finalizeRx(page: Page, v: Visit, count: number, base?: Finalized): Promise<Finalized> {
  const drugs = ((await apiOk(page, 'GET', '/api/order-masters/drugs?q=ZX&limit=50')).items as { code: string; releaseId: string; units: { code: string }[] }[]).filter((d) => d.units.some((u) => u.code === 'tablet'))
  const usage = ((await apiOk(page, 'GET', '/api/order-masters/usages')).items as { code: string; releaseId: string; timesPerDay: number | null; durationKind: string }[]).find((u) => u.durationKind === 'days' && u.timesPerDay === 3)
  if (drugs.length < count || usage === undefined) throw new Error('架空のマスタに、錠の薬か、1日3回の用法が足りない')
  const lines = drugs.slice(0, count).map((d, i) => ({
    lineNo: i + 1, drugReleaseId: d.releaseId, drugCode: d.code, dose: { mode: 'uniform', amount: base === undefined ? '1' : '2', unit: 'tablet', per: 'once', substance: 'product' },
    usageReleaseId: usage.releaseId, usageCode: usage.code, duration: { kind: 'days', value: '28' }, note: '',
  }))
  const made: Json = base === undefined
    ? { versionNumber: 1, attemptNumber: 1, ...(await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: v.patientId })) }
    : await apiOk(page, 'POST', `/api/prescriptions/${base.prescriptionId}/corrections`, { ...own(v), requestId: crypto.randomUUID(), baseVersionId: base.versionId })
  const prescriptionId = base?.prescriptionId ?? String(made.prescriptionId)
  const numbers = { versionNumber: Number(made.versionNumber), attemptNumber: Number(made.attemptNumber) }
  const saved = await apiOk(page, 'PUT', `/api/prescriptions/${prescriptionId}/draft`, {
    ...own(v), ...numbers, expectedRevision: made.revision, dispensing: 'outside', lines, ...(base === undefined ? {} : { correctionReason: '架空の理由：1回量の入力の誤り' }),
  })
  const done = await apiOk(page, 'POST', `/api/prescriptions/${prescriptionId}/finalize`, { ...own(v), ...numbers, requestId: crypto.randomUUID(), expectedRevision: saved.revision, acknowledgedNoteLines: [] })
  return { prescriptionId, versionId: String(done.versionId) }
}

/** 全体が、画面の中（スクロールする区画の見えている所）にある。 */
const seen = async (when: string, items: readonly (readonly [string, Locator])[]) => {
  for (const [label, l] of items) await expect(l, `1366×660・${when}：${label}が見えない`).toBeInViewport({ ratio: 1 })
}

/** 写す元の1行の、薬の並びの形（1剤＝1つの項目）。折れてはいけない語（量・1日の回数・日数）は、その語が何段に分かれたかを数える。 */
const rowShape = (row: Locator) =>
  row.evaluate((tr) => {
    const textTop = (el: Element) => {
      const range = document.createRange()
      range.selectNodeContents(el)
      return range.getBoundingClientRect().top
    }
    const items = Array.from(tr.querySelectorAll('li'))
    const split: string[] = []
    let words = 0
    for (const li of items) {
      const text = li.firstChild as Text
      for (const m of text.data.matchAll(/1回量|[0-9.]+錠(?= )|[0-9]+日[0-9]+回|[0-9]+日分/g)) {
        words++
        const range = document.createRange()
        range.setStart(text, m.index)
        range.setEnd(text, m.index + m[0].length)
        if (new Set(Array.from(range.getClientRects(), (r) => Math.round(r.top))).size > 1) split.push(m[0])
      }
    }
    const cells = Array.from(tr.children)
    return {
      lines: cells.map((c) => getComputedStyle(c)).map((c) => `${c.borderBottomStyle} ${c.borderBottomWidth}`),
      dayTop: textTop(cells[0].firstElementChild!),
      firstDrugTop: textTop(items[0]),
      buttonTop: tr.querySelector('button')!.getBoundingClientRect().top,
      drugs: items.map((li) => ({ top: li.getBoundingClientRect().top, bottom: li.getBoundingClientRect().bottom })),
      drugWidth: cells[3].getBoundingClientRect().width,
      words,
      split,
    }
  })

test('REQ-403-1・REQ-404-5・V-07（患者ID・ボタン・元の受診の日だけ。氏名・生年月日・8行・最後まで送った後・1366×768 は見ない）：同じ日の2つの受付の処方を受診の日・受付の時刻・診療科で見分けて選べ、3剤ずつの処方の境と1剤ごとの切れ目が読め、訂正した処方（第2版）を写した確定の窓の［やめる］［確定する］と元の受診の日が、最も長い氏名でも 1366×660 で見え続ける', async ({ page }) => {
  await page.goto('/')
  await sameDay(page, 240000)
  await loginByScreen(page, 'dev-clerk')
  const first = await prepareLongPatient(page) // 糖尿病内科
  const second = await secondVisit(page, first) // 内科
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await startExamination(page, first)
  const corrected = await finalizeRx(page, first, 3, await finalizeRx(page, first, 3))
  await startExamination(page, second)
  const own2 = await finalizeRx(page, second, 3)
  const [visit1, visit2] = [await apiOk(page, 'GET', `/api/encounters/${first.encounterId}`), await apiOk(page, 'GET', `/api/encounters/${second.encounterId}`)]

  // 2つ目の受付を開く（訂正した処方は、同じ日の先の受付のもの）
  await page.setViewportSize({ width: 1366, height: 660 })
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: first.number }).filter({ hasNotText: '糖尿病内科' })
  await expect(row).toHaveCount(1)
  await row.click()
  await row.press('Enter')
  await page.getByRole('tablist', { name: '指示の面' }).getByRole('tab', { name: /^処方/ }).click()

  // ---- 写す元の一覧（薬の列が最も狭くなる値：確定した医師の氏名が長く、この受付の処方は訂正中で、量に小数がある） ----
  const sourcesUrl = `**/api/encounters/${second.encounterId}/prescription-sources`
  await page.route(sourcesUrl, async (route: Route) => {
    const response = await route.fetch()
    const json = (await response.json()) as { items: { encounterId: string; finalizedBy: Json; correctionInProgress: Json | null; lines: { dose: Json }[] }[] }
    for (const i of json.items) {
      i.finalizedBy = { ...i.finalizedBy, displayName: LONG_DOCTOR }
      if (i.encounterId !== second.encounterId) continue
      i.correctionInProgress = { author: i.finalizedBy, versionNumber: 2 }
      for (const l of i.lines) l.dose = { ...l.dose, amount: '1.5' }
    }
    await route.fulfill({ response, json })
  })
  await rxPanel(page).getByRole('button', { name: '前回の処方を写す' }).click()
  await expect(rxPanel(page).getByRole('heading', { name: /の処方（今の確定版。受診の新しい順）/ })).toBeVisible()
  const table = rxPanel(page).getByRole('table').filter({ hasText: '受診の日' })
  const rows = table.getByRole('row').filter({ hasText: '受付' }).filter({ has: page.getByRole('cell') })
  await expect(rows).toHaveCount(2)
  const [mine, source] = [rows.nth(0), rows.nth(1)] // 受付の時刻の遅い方が上
  await expect(mine).toContainText(slash(String(visit2.serviceDate)))
  await expect(mine).toContainText(`${hhmm(String(visit2.acceptedAt))} 受付 内科`)
  await expect(mine.getByText('この受付', { exact: true })).toBeVisible()
  await expect(mine).not.toContainText('訂正あり')
  await expect(mine.getByText('訂正中', { exact: true })).toBeVisible()
  await expect(mine).toContainText('1回量 1.5錠')
  await expect(source).toContainText(LONG_DOCTOR)
  await expect(source).toContainText(slash(String(visit1.serviceDate)))
  await expect(source).toContainText(`${hhmm(String(visit1.acceptedAt))} 受付 糖尿病内科`)
  await expect(source.getByText('この受付', { exact: true })).toHaveCount(0)
  await expect(source.getByText('訂正あり（第2版）', { exact: true })).toBeVisible()

  for (const size of [{ width: 1920, height: 1080 }, { width: 1366, height: 768 }, { width: 1366, height: 660 }]) {
    await page.setViewportSize(size)
    const at = `${size.width}×${size.height}`
    await expect(async () => {
      const panel = await rxPanel(page).evaluate((el) => ({ right: el.getBoundingClientRect().right, over: el.scrollWidth - el.clientWidth }))
      expect(panel.over, `${at}：写す元の一覧が面からはみ出した`).toBeLessThanOrEqual(0)
      for (const r of [mine, source]) {
        const box = await r.getByRole('button', { name: 'この処方を写す' }).boundingBox()
        expect(box!.x + box!.width, `${at}：［この処方を写す］が面の外に出た`).toBeLessThanOrEqual(panel.right)
        expect(box!.width, `${at}：［この処方を写す］が縦書きのように折れた`).toBeGreaterThan(box!.height)
        // どの薬がどの受診の処方のものか（HZ-113）
        const shape = await rowShape(r)
        expect(shape.lines, `${at}：処方の行の下に線がない`).toEqual(Array<string>(6).fill('solid 1px'))
        expect(Math.abs(shape.firstDrugTop - shape.dayTop), `${at}：受診の日が、その処方の最初の薬と離れた`).toBeLessThanOrEqual(8)
        expect(Math.abs(shape.firstDrugTop - shape.buttonTop), `${at}：［この処方を写す］が、その処方の最初の薬と離れた`).toBeLessThanOrEqual(8)
        expect(shape.drugs, `${at}：薬が1剤ごとに分かれていない`).toHaveLength(3)
        for (const i of [1, 2]) expect(shape.drugs[i].top, `${at}：薬の間に切れ目がない`).toBeGreaterThan(shape.drugs[i - 1].bottom)
        expect(shape.drugWidth, `${at}：薬の列が狭い（6.5字に足りない）`).toBeGreaterThanOrEqual(104)
        expect(shape.words, '量・1日の回数・日数の語が見つからない').toBe(12)
        expect(shape.split, `${at}：量・用法・日数が途中で折れた`).toEqual([])
      }
    }).toPass({ timeout: 10_000 })
    if (size.width === 1920) await snap(page, 'rx-sources')
  }

  // ---- 写して、確定の窓（最も長い氏名。元の受診は前の日） ----
  let finalizedAt = ''
  await page.route(`**/api/encounters/${second.encounterId}/prescriptions`, async (route: Route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const response = await route.fetch()
    const json = (await response.json()) as { myDrafts: { copiedFrom: null | { serviceDate: string; finalizedAt: string; finalizedBy: Json } }[] }
    for (const c of json.myDrafts.flatMap((d) => (d.copiedFrom === null ? [] : [d.copiedFrom]))) {
      c.serviceDate = OLD_VISIT
      c.finalizedBy = { ...c.finalizedBy, displayName: LONG_DOCTOR }
      finalizedAt = c.finalizedAt
    }
    await route.fulfill({ response, json })
  })
  await source.getByRole('button', { name: 'この処方を写す' }).click()
  await rxPanel(page).getByRole('button', { name: '内容を確かめて確定する' }).click()
  const d = page.getByRole('dialog', { name: '処方を確定する' })
  const finalizedDay = new Intl.DateTimeFormat('ja-JP', { timeZone: 'Asia/Tokyo', year: 'numeric', month: '2-digit', day: '2-digit' })
  const copied = d.getByText(/写し（元：/)
  await expect(copied).toContainText(`写し（元：${slash(OLD_VISIT)} の受診。確定：${LONG_DOCTOR} `)
  expect(finalizedAt, '一覧の応答に、写した元がない').not.toBe('')
  await expect(copied).toContainText(` ${finalizedDay.format(new Date(finalizedAt))}）`)
  const stop = ['［やめる］', d.getByRole('button', { name: 'やめる', exact: true })] as const
  const patient = ['患者ID', d.getByText(first.number).first()] as const
  await seen('開いた直後', [patient, ['写しの文', copied], stop, ['［確定する］', d.getByRole('button', { name: '確定する', exact: true })]])

  let lose: () => void = () => undefined
  const gate = new Promise<void>((r) => (lose = r))
  const url = '**/api/prescriptions/*/finalize'
  await page.route(url, async (route) => {
    await gate
    await route.abort('connectionreset')
  })
  await d.getByRole('button', { name: '確定する', exact: true }).click()
  await expect(d.getByText('確定しています…')).toBeInViewport({ ratio: 1 })
  await seen('送信中', [patient, ['写しの文', copied], stop])
  lose()
  const check = d.getByRole('button', { name: '確定されたか確かめる' })
  await expect(check).toBeVisible()
  await expect(d.getByText(/確定できたかどうか確かめられませんでした/)).toBeInViewport({ ratio: 1 })
  await seen('結果が分からない間', [patient, ['写しの文', copied], stop, ['［確定されたか確かめる］', check]])

  // 確かめると、第2版の写しが、この受付の処方として1件だけ確定する
  await page.unroute(url)
  await check.click()
  await expect(d).toBeHidden()
  // 窓が閉じた後も、画面は一覧を読み直している。unroute は差し替えの途中を待たずに要求を素通しするので、後から届く fulfill が「Route is already handled!」で落ちる。終わるのを待ってから外す。
  await page.unrouteAll({ behavior: 'wait' })
  const list = (await apiOk(page, 'GET', `/api/encounters/${second.encounterId}/prescriptions`)) as { finalized: { prescriptionId: string; copiedFrom: null | { versionId: string; serviceDate: string } }[] }
  expect(list.finalized).toHaveLength(2)
  const copy = list.finalized.find((f) => f.prescriptionId !== own2.prescriptionId)!
  expect(copy.copiedFrom).toMatchObject({ versionId: corrected.versionId, serviceDate: visit1.serviceDate })
})
