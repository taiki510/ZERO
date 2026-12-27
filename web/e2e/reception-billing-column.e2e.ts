// 実装前の受入テスト（通し試験）。リスクA。実装より先に、実装者とは別に qa が書いた（#1310：受付一覧の会計連携を、1366 の幅で横に送らずに読める場所へ移す）。
// 照らしたもの：#1310 の受入条件2・3と【画面の設計】のコメント（2026-12-27）の4節の表、列の置き方を直した「【画面の設計】相談への答え」（D 案）の1節・4節、
//   experience-design.md 7節の V-05、billing-link-m3-ui.md 6.3・14.7。
//   - 会計連携の文字が、横に送る前に全部読め、右の端に留めた状態の列に覆われない（1366×768・1366×660・1920×1080、縦のスクロールバーあり・なし）
//   - 同じ日・同じ位置で、患者ID・氏名・カナ・生年月日・年齢・性別・取り違えの印が覆われず省略されず、状態のラベルと印も右の端の内側で切れない（HZ-001・HZ-010・HZ-146・HZ-501）
//   - 状態の列が留まる幅が今より狭くならない。留めた状態の列が会計連携に掛かる形のときだけ、見出しに補足の文が出る
//   - 選んだ行の「選択中」が患者ID の下に出て、行の高さを変えず、横に送っても見える（D 案の4節の「足してほしい確かめ」）
// 行の数（V-05）は reception-frame.e2e.ts、内訳の数え方は web/src/reception/billingAttention.acceptance.test.tsx。
// 名前の頭の【回帰】は、今の版でも通る守りの試験。それ以外は、実装がないので今の版では落ちる。
// 一覧の中身は GET /api/encounters の応答だけを差し替える（reception-first-view.e2e.ts と同じ日・同じ測り方。患者は架空の値）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e reception-billing-column
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import {
  bodyRows,
  columnIndex,
  expectRowsSeen,
  identityColumns,
  listArea,
  longKanaDay,
  markedDay,
  notSubmitted,
  openReception,
  positionNames,
  scrollAcross,
  scrollRowToTop,
  seenInArea,
  serveList,
  statusFit,
  statusPinned,
  table,
  takeScrollbarSpace,
  type Json,
} from './support/receptionList.ts'

const changed = { parts: ['prescriptions', 'lab_orders'], lastChangedAt: '2026-12-27T02:00:00Z' }
const md = (status: string, over: Json = {}): Json => ({ status, previousAttemptNotDelivered: false, needsInquiry: false, warningCode: null, partialRegistered: [], awaitingBillingMark: 'not_tried', submissionId: 's-md-1310', deletion: null, resendRequired: null, ...over })

/**
 * 会計連携の文がいちばん長くなる行を足す（どれも今日の一覧に並びうる組。文は format.ts の billingCell）。
 * 氏名・カナと取り違えの印のいちばん長い行（11行目）にも長い文を置き、同じ行で両方が読めることを確かめる。
 */
function withLongBilling(rows: Json[]): Json[] {
  const settlement = { state: 'found', inquiredAt: '2026-12-27T03:00:00Z' }
  const accepted: Json = { ...notSubmitted, status: 'accepted', linked: true, changedAfterSubmission: changed, settlement }
  Object.assign(rows[0] as Json, { status: 'awaiting_billing', billing: { ...accepted, medicalData: md('partial', { partialRegistered: ['drugs'], deletion: 'still_present' }) } })
  Object.assign(rows[1] as Json, { status: 'awaiting_billing', billing: { ...accepted, medicalData: md('unknown', { needsInquiry: true }) } })
  Object.assign(rows[2] as Json, { status: 'awaiting_billing', billing: { ...accepted, status: 'accepted_with_warning', warningCode: 'K2', medicalData: md('accepted_with_warning', { warningCode: 'W01', awaitingBillingMark: 'failed' }) } })
  Object.assign(rows[9] as Json, { status: 'examination_finished', billing: { ...notSubmitted, sameDayVisitSubmittedElsewhere: true } })
  Object.assign(rows[10] as Json, { status: 'awaiting_billing', billing: { ...accepted, medicalData: md('conflict') } })
  return rows
}

const days = [
  { name: '短い氏名だけの日', items: () => withLongBilling(markedDay()) },
  { name: '長い日（氏名10字・カナ22字まで・取り違えの印が2つ）', items: () => withLongBilling(longKanaDay()) },
] as const

/** 会計連携の列の右の端が、状態の列の左の端より右にどれだけ入っているか（横に送る前。0以下なら掛かっていない）。 */
async function billingUnderStatus(page: Page): Promise<number> {
  return table(page).evaluate((t) => {
    const cells = Array.from((t as HTMLTableElement).tHead?.rows[0]?.cells ?? [])
    const at = (name: string) => cells.find((th) => th.textContent === name)?.getBoundingClientRect()
    return (at('会計連携')?.right ?? Number.NaN) - (at('状態')?.left ?? Number.NaN)
  })
}

/** 要素の文字が何段に分かれているか（文字の矩形の上の端を、4px 以上離れたら別の段と数える）。 */
async function textLines(l: Locator): Promise<number> {
  return l.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const tops = Array.from(range.getClientRects()).filter((q) => q.width > 0 && q.height > 0).map((q) => q.top).sort((a, b) => a - b)
    return tops.filter((y, i) => i === 0 || y - (tops[i - 1] as number) >= 4).length
  })
}

/** 一覧の区画を、横に px だけ送る。 */
async function scrollRight(page: Page, px: number): Promise<void> {
  await table(page).evaluate((t, x) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowX)) n = n.parentElement
    if (n !== null) n.scrollLeft = x
  }, px)
}

/**
 * すべての行について、会計連携の文字が区画の中に全部入り、状態の列に掛からず、何にも覆われていない。
 * acrossOnly：横の位置だけを見る（左に留めた列にも状態の列にも掛からない）。1093×614 では、いちばん長い文の行が区画の高さを超えるため。
 */
async function expectBillingRead(page: Page, label: string, acrossOnly = false): Promise<void> {
  const billing = await columnIndex(page, '会計連携')
  const status = await columnIndex(page, '状態')
  const count = await bodyRows(page).count()
  for (let i = 0; i < count; i++) {
    await scrollRowToTop(page, i)
    const area = await listArea(page)
    const cells = bodyRows(page).nth(i).locator('td')
    const text = (await cells.nth(billing).textContent()) ?? ''
    expect(text, `${label}：行 ${i + 1} の会計連携が空`).not.toBe('')
    const seen = await seenInArea(cells.nth(billing), area)
    const statusBox = await cells.nth(status).boundingBox()
    expect(seen.right, `${label}：行 ${i + 1} の会計連携「${text}」の右の端が、状態の列に掛かっている`).toBeLessThanOrEqual(Math.round((statusBox?.x ?? 0) - area.left))
    if (acrossOnly) {
      const nameBox = await cells.nth((await identityColumns(page)).at(-1)?.[1] ?? 0).boundingBox()
      expect(seen.x, `${label}：行 ${i + 1} の会計連携「${text}」の左の端が、左に留めた列に掛かっている`).toBeGreaterThanOrEqual(Math.round((nameBox?.x ?? 0) + (nameBox?.width ?? 0) - area.left))
      continue
    }
    expect(seen.inside && seen.onTop, `${label}：行 ${i + 1} の会計連携「${text}」が全部は見えない（${seen.x}〜${seen.right}px）`).toBe(true)
  }
}

/**
 * すべての行について、氏名・カナの字が落ちず（省略記号・はみ出しなし）、「生年月日・性別」のますに、その患者の生年月日（1段目）と年齢・性別（2段目）が
 * 段の中で折り返さずに出て、見える。取り違えの印は、その行の患者の分だけ出る。
 */
async function expectIdentityComplete(page: Page, items: readonly Json[], label: string): Promise<void> {
  const columns = await identityColumns(page)
  const birth = await columnIndex(page, '生年月日・性別')
  for (const [i, item] of items.entries()) {
    await scrollRowToTop(page, i)
    const r = bodyRows(page).nth(i)
    const cells = columns.slice(1).map(([, c]) => r.locator('td').nth(c))
    let text = ''
    for (const c of cells) {
      text += (await c.textContent()) ?? ''
      const cut = await c.evaluate((td) => [td, ...Array.from(td.querySelectorAll('*'))].some((el) => {
        const s = getComputedStyle(el)
        return s.textOverflow === 'ellipsis' || (s.display !== 'inline' && el.scrollWidth > el.clientWidth + 1)
      }))
      expect(cut, `${label}：行 ${i + 1} の氏名・カナが切れている`).toBe(false)
    }
    expect(text, `${label}：行 ${i + 1} の氏名`).toContain(String(item.name))
    expect(text, `${label}：行 ${i + 1} のカナ`).toContain(String(item.nameKana))
    const marks = [item.hasSameKana === true ? '同じ読みの患者あり' : null, item.hasActiveIdentityLink === true ? '同一人物の疑い' : null].filter((m) => m !== null)
    expect(await r.locator('[data-mark="identity"]').allTextContents(), `${label}：行 ${i + 1} の取り違えの印`).toEqual(marks)
    const birthCell = r.locator('td').nth(birth)
    expect(await birthCell.textContent(), `${label}：行 ${i + 1} の生年月日・性別`).toBe(`${String(item.birthDate).replaceAll('-', '/')}満${String(item.age)}歳・${item.sex === 'female' ? '女' : '男'}`)
    expect(await textLines(birthCell), `${label}：行 ${i + 1} の生年月日・性別の段の数`).toBe(2)
    const seen = await seenInArea(birthCell, await listArea(page))
    expect(seen.inside && seen.onTop, `${label}：行 ${i + 1} の生年月日・性別が見えない、または覆われている（${seen.x}〜${seen.right}px）`).toBe(true)
  }
}

const pinNote = (page: Page) => page.getByText('状態の列は右にあります（横に送ると見えます）')
const coverNote = (page: Page) => page.getByText('会計連携の列の一部が状態の列に隠れています（横に送ると見えます）')

const wide = [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
  { width: 1920, height: 1080 },
] as const

for (const day of days) {
  for (const size of wide) {
    for (const scrollbar of [false, true]) {
      const label = `${size.width}×${size.height}${scrollbar ? '・縦のスクロールバー 17px' : ''}`
      test(`#1310 受入条件2・3・HZ-107・HZ-010：${day.name}、${label}：横に送る前に、全行の会計連携が全部読めて状態の列に覆われず、患者を見分ける項目（氏名・カナは省略なし）と状態のラベル・印も見える`, async ({ page }) => {
        await page.setViewportSize(size)
        const items = day.items()
        await serveList(page, items)
        await openReception(page)
        if (scrollbar) await takeScrollbarSpace(page)
        const area = await listArea(page)
        expect(area.scrollLeft, '一覧の区画が、開いたときに横に送られている').toBe(0)
        expect(await statusPinned(page), `${label}：状態の列が右の端に留まっていない`).toBe(true)
        test.info().annotations.push({ type: '列の置き方', description: `${day.name}・${label}：区画 ${area.clientWidth}px・表 ${area.scrollWidth}px・状態の列の形 ${await statusFit(page)}・会計連携の列が状態の列に入る幅 ${Math.round(await billingUnderStatus(page))}px` })

        await expectBillingRead(page, label)
        await expectIdentityComplete(page, items, label)
        await expectRowsSeen(page, `${label}（${positionNames.start}）`, { birth: true, status: true })
        await expect(pinNote(page)).toHaveCount(0)
        await expect(coverNote(page)).toHaveCount(0)
      })
    }
  }
}

// 受入条件3：1366 より狭い幅（1280×720、1366×768 を 110%・125% に拡大した 1242×698・1093×614）。
// pinnedNow は、直す前の版（4106ecda4）で状態の列が留まっていた組（2026-12-27 に同じ日・同じ大きさで測った）。直した後も留まること。
const narrow = [
  { width: 1280, height: 720, scrollbar: false, day: days[0], pinnedNow: true },
  { width: 1280, height: 720, scrollbar: true, day: days[0], pinnedNow: true },
  { width: 1242, height: 698, scrollbar: false, day: days[0], pinnedNow: true },
  { width: 1242, height: 698, scrollbar: true, day: days[0], pinnedNow: false },
  { width: 1093, height: 614, scrollbar: false, day: days[0], pinnedNow: false },
  { width: 1093, height: 614, scrollbar: true, day: days[0], pinnedNow: false },
  { width: 1280, height: 720, scrollbar: false, day: days[1], pinnedNow: false },
  { width: 1280, height: 720, scrollbar: true, day: days[1], pinnedNow: false },
  { width: 1242, height: 698, scrollbar: true, day: days[1], pinnedNow: false },
  { width: 1093, height: 614, scrollbar: true, day: days[1], pinnedNow: false },
] as const

async function openNarrow(page: Page, c: (typeof narrow)[number]): Promise<Json[]> {
  await page.setViewportSize({ width: c.width, height: c.height })
  const items = c.day.items()
  await serveList(page, items)
  await openReception(page)
  if (c.scrollbar) await takeScrollbarSpace(page)
  return items
}

for (const c of narrow) {
  const label = `${c.width}×${c.height}${c.scrollbar ? '・縦のスクロールバー 17px' : ''}`
  test(`【回帰】#1310 受入条件3・HZ-010・HZ-146・HZ-501：${c.day.name}、${label}：${c.pinnedNow ? '状態の列は今と同じく右の端に留まり、' : ''}患者を見分ける項目がどの位置でも覆われず省略されず、状態のラベルと印が、留まっていれば横に送る前に、留まっていなければ送って見える`, async ({ page }) => {
    const items = await openNarrow(page, c)
    const pinned = await statusPinned(page)
    test.info().annotations.push({ type: '状態の列', description: `${c.day.name}・${label}：${pinned ? `留めた（${await statusFit(page)}）` : '留めない'}` })
    if (c.pinnedNow) expect(pinned, `${label}：今の版では留まる状態の列が留まらない`).toBe(true)
    await expectIdentityComplete(page, items, label)
    await expectRowsSeen(page, `${label}（${positionNames.start}）`, { birth: true, status: pinned })
    await scrollAcross(page, 'birth')
    await expectRowsSeen(page, `${label}（${positionNames.birth}）`, { birth: true, status: pinned })
    await scrollAcross(page, 'status')
    await expectRowsSeen(page, `${label}（${positionNames.status}）`, { birth: false, status: true })
    // 留まっていないときだけ、状態の列が右にあることを知らせる（#965）
    await expect(pinNote(page)).toHaveCount(pinned ? 0 : 1)
  })
}

for (const c of narrow) {
  const label = `${c.width}×${c.height}${c.scrollbar ? '・縦のスクロールバー 17px' : ''}`
  test(`#1310 画面の設計1節・HZ-107：${c.day.name}、${label}：会計連携は「生年月日・性別」の列のすぐ右にあり、留めた状態の列に掛かるときだけ見出しに「会計連携の列の一部が…」が出て、掛からないときは横に送らずに全部読める。見出しの件数はどちらでも出る`, async ({ page }) => {
    await openNarrow(page, c)
    // 列の位置（移していない版では、会計連携がいつも右の外にあり、下の確かめが別の意味になる）
    expect(await columnIndex(page, '会計連携'), '会計連携の列が「生年月日・性別」のすぐ右にない').toBe((await columnIndex(page, '生年月日・性別')) + 1)
    const pinned = await statusPinned(page)
    const under = await billingUnderStatus(page)
    const covered = pinned && under > 0
    test.info().annotations.push({ type: '会計連携の列', description: `${c.day.name}・${label}：状態の列を${pinned ? `留めた（${await statusFit(page)}）` : '留めない'}。会計連携の列が状態の列に入る幅 ${Math.round(under)}px` })
    await expect(coverNote(page)).toHaveCount(covered ? 1 : 0)
    if (covered) await expect(coverNote(page)).toBeInViewport({ ratio: 1 })
    if (pinned && !covered) await expectBillingRead(page, label)
    await expect(page.getByText(/^会計連携の要対応：\d+件（.+）$/)).toBeInViewport({ ratio: 1 })
    // 掛かっているときも、横に送れば全部読める（補足の文のとおり）
    if (covered) {
      await scrollRight(page, Math.ceil(under) + 2)
      await expectBillingRead(page, `${label}（会計連携の列の右の端が状態の列の左に来るまで送った位置）`, true)
    }
  })
}

// 「選択中」の置き場（D 案の1節・4節の「足してほしい確かめ」）。先頭の列（受付・待ち）に置くと3段になり、選んだ行だけ伸びて一覧の行が動く。
// 患者ID は左に留める列なので、横に送っても「選択中」が見える。

/** i 行目を、列の見出しのすぐ下まで送ってから、患者ID のますを押して選ぶ。 */
async function selectRow(page: Page, i: number): Promise<Locator> {
  await scrollRowToTop(page, i)
  const r = bodyRows(page).nth(i)
  await r.locator('td').nth(await columnIndex(page, '患者ID')).click()
  await expect(r).toHaveAttribute('aria-selected', 'true')
  return r
}

/** 「選択中」は一覧に1つだけで、選んだ行の患者ID のますの、患者ID の文字の下にある。 */
async function expectSelectedUnderNumber(page: Page, r: Locator, item: Json, label: string): Promise<Locator> {
  await expect(table(page).getByText('選択中', { exact: true }), `${label}：「選択中」の数`).toHaveCount(1)
  const cell = r.locator('td').nth(await columnIndex(page, '患者ID'))
  const mark = cell.getByText('選択中', { exact: true })
  await expect(mark, `${label}：「選択中」が患者ID のますにない`).toHaveCount(1)
  const number = await cell.getByText(String(item.patientNumber).padStart(7, '0'), { exact: true }).boundingBox()
  const box = await mark.boundingBox()
  expect(box?.y ?? 0, `${label}：「選択中」が患者ID の下の段にない`).toBeGreaterThanOrEqual((number?.y ?? Number.NaN) + (number?.height ?? Number.NaN) - 4)
  return mark
}

test('#1310 D 案・V-05：短い氏名だけの日、1366×660：印が1段の行と2段の行を順に選ぶと、「選択中」が選んだ行の患者ID の下にだけ出て、行の高さは変わらない（選んだ行の太い罫線の分の 2px まで）', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 660 })
  const items = markedDay()
  await serveList(page, items)
  await openReception(page)
  const status = await columnIndex(page, '状態')
  const heightOf = async (i: number) => (await bodyRows(page).nth(i).boundingBox())?.height ?? Number.NaN
  // 状態の列の印（[data-mark]）が何段に並んでいるか
  const markLines = (i: number) =>
    bodyRows(page).nth(i).locator('td').nth(status).evaluate((td) => new Set(Array.from(td.querySelectorAll('[data-mark]')).map((m) => Math.round(m.getBoundingClientRect().top))).size)

  // 開いたときは先頭の行が選ばれているので、先頭の行は、ほかの行を選んだ後で確かめる
  const order = [...items.keys()].slice(1).concat(0)
  const checked = new Set<number>()
  for (const [n, i] of order.entries()) {
    if (n === order.length - 1) await expect(bodyRows(page).nth(0)).toHaveAttribute('aria-selected', 'false')
    const label = `行 ${i + 1}`
    const before = await heightOf(i)
    const lines = await markLines(i)
    const r = await selectRow(page, i)
    await expectSelectedUnderNumber(page, r, items[i] as Json, label)
    expect(Math.abs((await heightOf(i)) - before), `${label}（印 ${lines}段。選ぶ前 ${before}px・選んだ後 ${await heightOf(i)}px）の高さが、選ぶと変わる`).toBeLessThanOrEqual(2)
    checked.add(lines)
  }
  // 名乗った場面（印が1段の行と2段の行）を、どちらも選んでいる
  expect([...checked]).toEqual(expect.arrayContaining([1, 2]))
})

for (const day of days) {
  test(`#1310 D 案・HZ-010：${day.name}、1366×768：横に送っても（右の端まで）、選んだ行の患者ID・氏名・カナと「選択中」が覆われずに見える`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height: 768 })
    const items = day.items()
    await serveList(page, items)
    await openReception(page)
    // 先頭の行、同じ読みの行、氏名・カナと印のいちばん長い行
    for (const i of [0, 1, 10]) {
      await scrollAcross(page, 'start')
      const r = await selectRow(page, i)
      for (const to of ['start', 'end'] as const) {
        await scrollAcross(page, to)
        await scrollRowToTop(page, i)
        const label = `行 ${i + 1}（${positionNames[to]}）`
        const area = await listArea(page)
        // 横に送っていない画面を測って通ったことにしない
        if (to === 'end') expect(area.scrollLeft, `${label}：一覧が横に送れていない（表 ${area.scrollWidth}px・区画 ${area.clientWidth}px）`).toBeGreaterThan(0)
        const mark = await seenInArea(await expectSelectedUnderNumber(page, r, items[i] as Json, label), area)
        expect(mark.inside && mark.onTop, `${label}：「選択中」が見えない、または覆われている（${mark.x}〜${mark.right}px）`).toBe(true)
        for (const [name, c] of await identityColumns(page)) {
          const seen = await seenInArea(r.locator('td').nth(c), area)
          expect(seen.inside && seen.onTop, `${label}：「${name}」が見えない、または覆われている（${seen.x}〜${seen.right}px）`).toBe(true)
        }
      }
    }
  })
}
