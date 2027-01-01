// 確定していない記録の一覧（記録の下書き）の通し試験（#1599、REQ-325。docs/specs/unfinalized-records.md 12.10）。本物のブラウザと手元で起動したアプリで確かめる。
//   RD-1・K-38：前の日の訂正を一覧から開いて確定し、戻ると行が消え、件数が減る。続けてもう1件も。
//   RD-2・HZ-104：同じ受付に2件。選んだ下書きが出て、ほかの画面・［状態を戻す］の後も替わらず、保存の宛先も同じ。
//   RD-12・HZ-104：確定・破棄の後の読み直しを待つ間に離れて戻っても、別の下書きに替わったことを知らせる。
//   RD-15：ほかにも下書きがあることの知らせの全文と、4欄に届くこと（1366×768 と 1366×660）。
//   V-63・V-64・K-39：一覧の見え方（最も長い値。1366×768 と 1366×660）。V-65：左の列の件数。
// 「前の日の受付」は、ブラウザの時計を翌日にして作る（サーバーの今日の受付が、画面にとって前の日の受付になる。prescription-corrections.e2e.ts と同じ）。
//   サーバーにとっては今日の受付なので、開く理由は求められない（本物の前の日の受付と理由は、API の試験 Issue1599* と、画面の試験 draftsOpening.impl の「開く理由を求める設定で…」が受け持つ）。
// 一覧は利用者ごとに1つで、ほかの試験の書きかけも並ぶ。件数は差で、行は自分の患者番号で照らす。V-63・V-64 の一覧の中身（10件・上限・止めた職員）は応答を差し替える
//   （項目名と符号は API の試験 UnfinalizedRecordsImplementationTests の応答から写した）。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e unfinalized-records
import type { Locator, Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { caseMeter } from './support/caseMeter.ts'
import { cellsOverflowing } from './support/cells.ts'
import { K_TARGETS } from './support/kTargets.ts'
import { resizeAndSettle } from './support/layout.ts'
import {
  api, apiOk, band, button, field, main, nav, own, physicianDraft, physicianRecord, prepareVisit, sameDay, soap, staffPage, uniqueKana, type Json, type Visit,
} from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { expectSeen, hiddenBecause, unseen } from './support/visible.ts'

const STANDARD = { width: 1366, height: 768 } as const
const SMALL = { width: 1366, height: 660 } as const
const tomorrow = () => new Date(Date.now() + 24 * 3600_000)

type Draft = { recordId: string; versionNumber: number; subjective: string }
const draftsOf = async (doctor: Page, v: Visit): Promise<Draft[]> => (await apiOk(doctor, 'GET', `/api/encounters/${v.encounterId}/records`)).myDrafts as Draft[]
/** 確定した記録に、訂正の下書き（第2版）を作って文を入れる。 */
async function correctionOf(doctor: Page, v: Visit, mark: string): Promise<string> {
  const finalized = (await apiOk(doctor, 'GET', `/api/encounters/${v.encounterId}/records`)).finalizedVersions as { recordId: string; versionId: string; clinicalAt: string }[]
  const base = finalized[0]!
  const made = await apiOk(doctor, 'POST', `/api/records/${base.recordId}/corrections`, { requestId: crypto.randomUUID(), ...own(v), baseVersionId: base.versionId })
  await apiOk(doctor, 'PUT', `/api/records/${base.recordId}/draft`, { ...own(v), versionNumber: 2, attemptNumber: 1, expectedRevision: made.revision, clinicalAt: base.clinicalAt, ...soap(mark), correctionReason: '架空の理由：聞き直した' })
  return base.recordId
}
const draftsNav = (page: Page) => button(nav(page), /^記録の下書き/)
const countNow = async (page: Page): Promise<number> => {
  await expect(draftsNav(page)).toHaveText(/^記録の下書き（\d+件）$/)
  return Number(/（(\d+)件）/.exec((await draftsNav(page).textContent())!)![1])
}
const listHeading = (page: Page) => page.getByRole('heading', { level: 1, name: '記録の下書き' })
async function openList(page: Page): Promise<void> {
  await draftsNav(page).click()
  await expect(listHeading(page)).toBeVisible()
  await expect(main(page).getByText(/時点の内容$/)).toBeVisible()
}
const rowsOf = (page: Page, v: Visit) => main(page).getByRole('row').filter({ hasText: v.number })
const correctionRow = (page: Page, v: Visit) => rowsOf(page, v).filter({ hasText: '訂正の下書き（第2版）' })
const firstRow = (page: Page, v: Visit) => rowsOf(page, v).filter({ hasNotText: '訂正の下書き' })
const openPicked = (page: Page) => button(band(page), '患者を開いて続きを書く')
const examHeading = (page: Page, v: Visit) => page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${v.number}`) })

test('RD-1・K-38（開く理由と文の入力を除く5手・2画面）・REQ-325：前の日の訂正の下書きを一覧から開いて確定し、［記録の下書きに戻る］で戻ると、その行が消え、件数が1減る。続けてもう1件も', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const kana = uniqueKana()
  const visits = [await prepareVisit(clerk.page, '架空 春子', '1958-03-14', kana), await prepareVisit(clerk.page, '架空 晴子', '1961-07-02', kana)] as const
  const doctor = await staffPage(browser, 'dev-doctor', tomorrow())
  for (const v of visits) {
    await physicianRecord(doctor.page, v, soap('第1版'))
    await correctionOf(doctor.page, v, '訂正')
  }
  const page = doctor.page
  await page.reload()
  const before = await countNow(page)
  const meter = caseMeter(page)
  for (const [i, v] of visits.entries()) {
    if (i === 0) {
      await meter.scene('K-38', '医師')
      await meter.click(draftsNav(page))
      await expect(listHeading(page)).toBeVisible()
    }
    const row = correctionRow(page, v)
    await expect(row).toHaveCount(1)
    await expect(row).toContainText('今の記録は第1版のまま')
    await expect(row).toContainText('同じ読みの患者あり')
    const click = (target: Locator) => (i === 0 ? meter.click(target) : target.click())
    await click(row)
    await expect(band(page)).toContainText(v.number)
    await expect(band(page)).toContainText('（本日ではありません）')
    await click(openPicked(page))
    await expect(examHeading(page, v)).toBeVisible()
    await expect(field(page, 'S')).toHaveValue('訂正の訴え')
    await click(button(main(page), '内容を確かめて訂正を確定する'))
    await click(button(page.getByRole('dialog'), '訂正を確定する'))
    await expect(main(page).getByText(/訂正を確定しました/).first()).toBeVisible()
    if (i === 0) {
      const [count] = await meter.finish()
      const target = K_TARGETS.find((k) => k.id === 'K-38')!
      expect([count!.operations, count!.screenChanges]).toEqual([target.operations, target.screenChanges])
    }
    await button(main(page), '記録の下書きに戻る').click()
    await expect(listHeading(page)).toBeVisible()
    await expect(main(page).getByText(/時点の内容$/)).toBeVisible()
    await expect(rowsOf(page, v)).toHaveCount(0)
    await expect(main(page).getByRole('row', { selected: true })).toHaveCount(0)
    expect(await countNow(page)).toBe(before - 1 - i)
    expect(await draftsOf(page, v)).toEqual([])
  }
  await clerk.close()
  await doctor.close()
})

test('RD-2・HZ-104・HZ-187：同じ受付の2件（新しい記録と訂正）のどちらを選んでも、その下書きが出て、［検査結果］・受付一覧から戻っても、［状態を戻す］の後も替わらず、書いた文は同じ記録に保存される', async ({ browser, page: clock }) => {
  await sameDay(clock, 300_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const page = doctor.page
  for (const which of ['先頭', '先頭でない'] as const) {
    const v = await prepareVisit(clerk.page, '架空 夏子', '1970-08-01', uniqueKana())
    await physicianRecord(page, v, soap('第1版'))
    await physicianDraft(page, v, soap('新しい記録'))
    await correctionOf(page, v, '訂正')
    const drafts = await draftsOf(page, v)
    expect(drafts).toHaveLength(2)
    const wanted = drafts[which === '先頭' ? 0 : 1]!
    const other = drafts[which === '先頭' ? 1 : 0]!
    const saves: string[] = []
    page.on('request', (r) => {
      if (r.method() === 'PUT' && r.url().endsWith('/draft')) saves.push(r.url().split('/').at(-2)!)
    })

    await openList(page)
    await (wanted.versionNumber > 1 ? correctionRow(page, v) : firstRow(page, v)).click()
    await openPicked(page).click()
    // (a) 開いた直後：選んだ下書きが出て、フォーカスは選んだ下書きの見出し（欄には置かない）
    await expect(field(page, 'S'), `${which}：開いた直後`).toHaveValue(wanted.subjective)
    await expect.poll(() => page.evaluate(() => document.activeElement?.textContent ?? '')).toContain(`記録：`)
    expect(await page.evaluate(() => document.activeElement?.tagName)).not.toBe('TEXTAREA')
    let text = wanted.subjective
    const writeMore = async (n: number) => {
      text = `${wanted.subjective}。書き足し${n}`
      await field(page, 'S').fill(text)
      await button(main(page), '下書きを保存する').click()
      await expect.poll(async () => (await draftsOf(page, v)).find((d) => d.recordId === wanted.recordId)?.subjective).toBe(text)
    }
    await writeMore(1)
    // (b)(c) 別の画面から戻る
    for (const [i, away] of [/^検査結果/, '受付一覧'].entries()) {
      await button(nav(page), away).first().click()
      await expect(field(page, 'S')).toHaveCount(0)
      await button(nav(page), '診察').click()
      await expect(field(page, 'S'), `${which}：${String(away)}から戻った`).toHaveValue(text)
      await writeMore(i + 2)
    }
    // (d)［状態を戻す］で画面が作り直された後
    await button(main(page), '状態を戻す').click()
    const revert = page.getByRole('dialog')
    await revert.getByRole('textbox').fill('架空の理由')
    await revert.getByRole('button', { name: /戻す$/ }).click()
    await expect(revert).toHaveCount(0)
    await expect(field(page, 'S'), `${which}：［状態を戻す］の後`).toHaveValue(text)
    await writeMore(4)
    expect(new Set(saves), `${which}：保存の宛先`).toEqual(new Set([wanted.recordId]))
    const after = await draftsOf(page, v)
    expect(after.find((d) => d.recordId === other.recordId)?.subjective, `${which}：もう1件の中身`).toBe(other.subjective)
    await expect(main(page)).not.toContainText('もう残っていません')
    page.removeAllListeners('request')
  }
  await clerk.close()
  await doctor.close()
})

test('RD-12・HZ-104・UI-6-12：同じ受付の2件のうち訂正を確定・破棄した後、読み直しの応答が届く前に受付一覧へ移り、届いてから［診察］で戻ると、別の下書きに替わったことを1回だけ知らせる', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const page = doctor.page
  const told = '今は別の下書きを開いています。内容を確かめてください。'
  for (const way of ['確定', '破棄'] as const) {
    const v = await prepareVisit(clerk.page, '架空 夏美', '1971-09-02', uniqueKana())
    await physicianRecord(page, v, soap('第1版'))
    await physicianDraft(page, v, soap('新しい記録'))
    await correctionOf(page, v, '訂正')
    await openList(page)
    await correctionRow(page, v).click()
    await openPicked(page).click()
    await expect(field(page, 'S')).toHaveValue('訂正の訴え')

    let release = () => {}
    const gate = new Promise<void>((resolve) => (release = resolve))
    const records = new RegExp(`/api/encounters/${v.encounterId}/records`)
    let asked = 0
    await page.route(records, async (route) => {
      asked += 1
      await gate
      await route.continue()
    })
    await button(main(page), way === '確定' ? '内容を確かめて訂正を確定する' : '下書きを破棄する').click()
    const dialog = page.getByRole('dialog')
    if (way === '破棄') await dialog.getByRole('textbox').fill('架空の理由')
    await dialog.getByRole('button', { name: way === '確定' ? '訂正を確定する' : /破棄する$/ }).click()
    await expect(main(page).getByText(way === '確定' ? /訂正を確定しました/ : /訂正の下書きを破棄しました/).first()).toBeVisible()
    await expect.poll(() => asked, { message: `${way}：読み直しが始まっている` }).toBeGreaterThan(0)
    await button(nav(page), '受付一覧').click()
    await expect(examHeading(page, v)).toHaveCount(0)
    const arrived = page.waitForResponse(records)
    release()
    await (await arrived).finished()
    await page.unroute(records)

    await button(nav(page), '診察').click()
    await expect(field(page, 'S'), way).toHaveValue('新しい記録の訴え')
    await expect(main(page).getByText(told), way).toBeVisible()
    await expect(main(page)).not.toContainText('もう残っていません')
    await button(nav(page), '受付一覧').click()
    await button(nav(page), '診察').click()
    await expect(field(page, 'S')).toHaveValue('新しい記録の訴え')
    await expect(main(page), `${way}：2回目は出さない`).not.toContainText(told)
  }
  await clerk.close()
  await doctor.close()
})

test('RD-2(a)（追記の下書き）：選んだ追記の下書きの見出しが見えるところまで送り、そこにフォーカスを置く（1366×660）', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 秋子', '1966-10-10', uniqueKana())
  const doctor = await staffPage(browser, 'dev-doctor')
  const page = doctor.page
  await physicianRecord(page, v, soap('元の記録'))
  const base = ((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)).finalizedVersions as { recordId: string; versionId: string }[])[0]!
  await apiOk(page, 'POST', `/api/records/${base.recordId}/addenda`, { requestId: crypto.randomUUID(), ...own(v), baseVersionId: base.versionId })
  await resizeAndSettle(page, SMALL)
  await openList(page)
  await expect(rowsOf(page, v)).toContainText('追記の書き始め')
  await rowsOf(page, v).click()
  await openPicked(page).click()
  await expect(examHeading(page, v)).toBeVisible()
  await expect.poll(() => page.evaluate(() => document.activeElement?.getAttribute('data-addendum-heading') ?? '')).not.toBe('')
  expect(await hiddenBecause(page.locator('[data-addendum-heading]:focus'))).toBeNull()
  await clerk.close()
  await doctor.close()
})

test('RD-15（知らせの全文と、4欄に届くこと）：同じ受付に下書きが2件あるとき、受付一覧から開いても、ほかにもあることの知らせが見え、面を送れば4欄のすべてに届く（1366×768 と 1366×660）', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 冬子', '1949-01-20', uniqueKana())
  const doctor = await staffPage(browser, 'dev-doctor')
  const page = doctor.page
  await physicianRecord(page, v, soap('第1版'))
  await physicianDraft(page, v, soap('新しい記録'))
  await correctionOf(page, v, '訂正')
  for (const size of [STANDARD, SMALL]) {
    await resizeAndSettle(page, size)
    await button(nav(page), '受付一覧').click()
    await rowsOf(page, v).click()
    await page.keyboard.press('Enter')
    await expect(field(page, 'S')).toBeVisible()
    await resizeAndSettle(page, size)
    const at = `${size.width}×${size.height}`
    const notice = main(page).locator('[data-kind="info"]').filter({ hasText: 'あなたの記録の下書きがほかに' })
    await expect(notice).toHaveCount(1)
    expect.soft(await unseen(notice, /この受付には、あなたの記録の下書きがほかに1件あります（.*）。開くときは、［記録の下書き］の一覧から選んでください。/), `${at}：知らせの全文`).toBeNull()
    if (size === STANDARD) await snap(page, 'exam-other-draft')
    for (const letter of ['S', 'O', 'A', 'P'] as const) {
      await field(page, letter).focus()
      await field(page, letter).scrollIntoViewIfNeeded()
      await expect.soft(field(page, letter), `${at}：${letter} の欄に届かない`).toBeInViewport()
    }
  }
  await clerk.close()
  await doctor.close()
})

// ───────── 一覧の見え方（応答を差し替える） ─────────

const LONG = { name: '試験　長い名前の太郎左衛門之助輔', nameKana: 'カクウタロウ　ナガイナマエノタロウザエモンノスケ', birthDate: '1948-12-31' }
const day = (at: Date) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(at)
const identity = (n: number, over: Json = {}): Json => ({
  patientId: crypto.randomUUID(), patientNumber: String(1234560 + n), name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1961-07-02', age: 65, sex: 'female', hasSameKana: false, hasActiveIdentityLink: false, ...over,
})
/** 10件：いちばん長い患者（印が2つ・訂正・日の食い違い）、同じ読みの2人、追記、訂正の追記。 */
function longList(): Json[] {
  const at = (d: number, time: string) => `${day(new Date(Date.now() - d * 24 * 3600_000))}T${time}:00+09:00`
  const row = (n: number, over: Json = {}): Json => ({
    recordId: crypto.randomUUID(), recordType: 'physician_soap', versionNumber: 1, clinicalAt: at(20 - n, '10:20'), lastDraftedAt: at(20 - n, '18:05'), encounter: { encounterId: crypto.randomUUID(), serviceDate: day(new Date(Date.now() - (20 - n) * 24 * 3600_000)) }, patient: identity(n), ...over,
  })
  return [
    row(0, { versionNumber: 2, clinicalAt: at(19, '10:20'), patient: identity(0, { ...LONG, age: 78, sex: 'male', hasSameKana: true, hasActiveIdentityLink: true }) }),
    row(1, { patient: identity(1, { hasSameKana: true }) }),
    row(2, { patient: identity(2, { hasSameKana: true, birthDate: '1958-03-14', age: 68 }) }),
    row(3, { recordType: 'physician_addendum', clinicalAt: at(15, '09:10') }),
    row(4, { recordType: 'physician_addendum', versionNumber: 2, clinicalAt: at(14, '09:10') }),
    ...[5, 6, 7, 8, 9].map((n) => row(n)),
  ]
}
/** 送らずに、上から続けて全部見えている行の数。 */
async function wholeRows(rows: Locator): Promise<number> {
  const clipped = await rows.evaluateAll((trs) => {
    return trs.map((tr) => {
      const r = tr.getBoundingClientRect()
      let bottom = window.innerHeight
      for (let n = tr.parentElement; n !== null; n = n.parentElement) if (getComputedStyle(n).overflowY !== 'visible') bottom = Math.min(bottom, n.getBoundingClientRect().bottom)
      return r.bottom <= bottom + 1
    })
  })
  const first = clipped.indexOf(false)
  return first === -1 ? clipped.length : first
}
const bodyRows = (page: Page) => main(page).locator('tbody tr')

test('V-63・HZ-001：記録の下書きの一覧で、件数・列の見出し・行（1366×768 で5行以上、1366×660 で4行以上）・「ここに出ないもの」・選んだ行の患者の識別とボタンが送らずに見え、どの列も隣に重ならない', async ({ browser }) => {
  const doctor = await staffPage(browser, 'dev-doctor')
  const page = doctor.page
  // 2行目は、今の職種では開けない訂正（状態のますが、いちばん高くなる形）
  const items = longList().map((r, i) => (i === 1 ? { ...r, recordType: 'nutrition_guidance', versionNumber: 2 } : r))
  await page.route('**/api/unfinalized-records', (route) => route.fulfill({ json: { items, total: items.length, truncated: false } }))
  for (const [size, least] of [[STANDARD, 5], [SMALL, 4]] as const) {
    await resizeAndSettle(page, size)
    await openList(page)
    await bodyRows(page).first().click()
    await resizeAndSettle(page, size)
    const at = `${size.width}×${size.height}`
    await test.step(at, async () => {
      await expectSeen([
        ['件数', main(page).getByText('10件（うち訂正の下書き 3件、うち今の職種では開けない 1件）')],
        ['開けない行の印', bodyRows(page).nth(1).locator('[data-mark="caution"]').filter({ hasText: '今の職種では開けない' })],
        ['ここに出ないもの', main(page).getByText('ここに出ないもの：まだ書き始めていない記録、保存できていない入力、処方・文書などの下書き。')],
        ['開くボタン', openPicked(page)],
      ])
      for (const h of await main(page).getByRole('columnheader').all()) expect.soft(await hiddenBecause(h), `${at}：列の見出し ${await h.textContent()}`).toBeNull()
      for (const part of ['1234560', LONG.name, LONG.nameKana, '1948/12/31（満78歳）']) expect.soft(await unseen(band(page), part), `${at}：帯の ${part}`).toBeNull()
      if (size === STANDARD) await snap(page, 'my-drafts')
      expect.soft(await wholeRows(bodyRows(page)), `${at}：入りきった行`).toBeGreaterThanOrEqual(least)
      expect.soft(await cellsOverflowing(bodyRows(page)), `${at}：列の重なり`).toEqual([])
      expect.soft(await main(page).evaluate((m) => [...m.querySelectorAll('*')].filter((e) => getComputedStyle(e).overflowX === 'auto' && e.scrollWidth > e.clientWidth + 1).length), `${at}：横に送る所`).toBe(0)
    })
  }
  await doctor.close()
})

for (const [who, userId, withNames] of [['管理者だけの職員（氏名なし）', 'dev-admin', false], ['医師を兼ねる職員（氏名あり）', 'dev-doctor', true]] as const) {
  test(`V-64・K-39（書いた人で選ぶまで2手・1画面）・HZ-810：全職員の記録の下書きで、知らせが2つとも最も長い形のとき、件数・知らせの全文・［書いた人］・行（1366×768 で3行以上、1366×660 で2行以上）が送らずに見え、列が重ならない（${who}）`, async ({ browser }) => {
    const staff = await staffPage(browser, userId)
    const page = staff.page
    if (withNames)
      // 開発用の利用者に、管理者と医師を兼ねる職員がいないので、セッションの権限だけを足す
      await page.route('**/api/auth/session', async (route) => {
        const response = await route.fetch()
        const body = (await response.json()) as Json
        await route.fulfill({ response, json: { ...body, permissions: [...(body.permissions as string[]), 'record.unfinalized.read_all'] } })
      })
    const people = [
      { author: { staffId: 's-1', displayName: '架空　長い名前の勘解由小路左衛門', userId: 'dr-long-name-suspended-01', usageStatus: 'suspended' }, authorCanFinalize: false },
      { author: { staffId: 's-2', displayName: '架空 次郎', userId: 'dr-jiro', usageStatus: 'active' }, authorCanFinalize: false },
      { author: { staffId: 's-3', displayName: '架空 医師', userId: 'dev-doctor', usageStatus: 'active' }, authorCanFinalize: true },
    ]
    const items = longList().map(({ encounter, patient, ...r }, i) => ({
      ...r, serviceDate: (encounter as Json).serviceDate, patientNumber: (patient as Json).patientNumber, patient: withNames ? patient : null, ...people[i % 3]!,
    }))
    await page.route('**/api/admin/unfinalized-records', (route) => route.fulfill({ json: { patientIdentityWithheld: !withNames, items, total: 235, truncated: true } }))
    await page.reload()
    await expect(button(nav(page), '全職員の記録の下書き')).toBeVisible()
    for (const [size, least] of [[STANDARD, 3], [SMALL, 2]] as const) {
      await resizeAndSettle(page, size)
      await button(nav(page), '全職員の記録の下書き').click()
      await expect(bodyRows(page)).toHaveCount(10)
      await resizeAndSettle(page, size)
      const at = `${size.width}×${size.height}`
      await test.step(at, async () => {
        const notice = main(page).locator('[data-kind="warning"]')
        expect.soft(await unseen(main(page), /235件/), `${at}：件数`).toBeNull()
        expect.soft(await unseen(notice.filter({ hasText: '今は確定できない' }), /書いた人が今は確定できない下書きが7件あります。.*そのまま残しておいてください。このうち2件は、.*診療をしている医師に伝えてください。/), `${at}：確定できない人の注意`).toBeNull()
        expect.soft(await unseen(notice.filter({ hasText: '全部で' }), /診療の日時の古い10件だけを出しています（全部で235件）。新しい225件は出ていません。書いた人ごとの件数も、この10件の中の数です。/), `${at}：一部だけの注意`).toBeNull()
        expect.soft(await hiddenBecause(main(page).getByRole('combobox', { name: '書いた人' })), `${at}：書いた人`).toBeNull()
        if (size === STANDARD) await snap(page, withNames ? 'all-drafts-names' : 'all-drafts')
        expect.soft(await wholeRows(bodyRows(page)), `${at}：入りきった行`).toBeGreaterThanOrEqual(least)
        expect.soft(await cellsOverflowing(bodyRows(page)), `${at}：列の重なり`).toEqual([])
      })
    }
    const meter = caseMeter(page)
    await nav(page).getByRole('button').filter({ hasNotText: '記録の下書き' }).first().click()
    await meter.scene('K-39', '管理者')
    await meter.click(button(nav(page), '全職員の記録の下書き'))
    await expect(bodyRows(page)).toHaveCount(10)
    await meter.select(main(page).getByRole('combobox', { name: '書いた人' }), '架空 次郎（dr-jiro）3件')
    await expect(bodyRows(page)).toHaveCount(3)
    const [count] = await meter.finish()
    const target = K_TARGETS.find((k) => k.id === 'K-39')!
    expect([count!.operations, count!.screenChanges]).toEqual([target.operations, target.screenChanges])
    await staff.close()
  })
}

test('V-65：左の列の［記録の下書き（N件）］が、患者を開いていない医師と管理栄養士で、列を送らずに件数の終わりまで見える（1366×660）', async ({ browser }) => {
  for (const userId of ['dev-doctor', 'dev-dietitian'] as const) {
    const staff = await staffPage(browser, userId)
    const page = staff.page
    // ほかの件数もあるとき（件数の文で折り返しうる）。上限に近い桁で測る
    await page.route('**/api/unfinalized-records/count', (route) => route.fulfill({ json: { count: 128 } }))
    await page.route('**/api/nutrition-records/unread/count', (route) => route.fulfill({ json: { count: 12 } }))
    await page.route('**/api/patients/correction-reviews/count', (route) => route.fulfill({ json: { count: 12 } }))
    await page.reload()
    await expect(draftsNav(page)).toHaveText('記録の下書き（128件）')
    await resizeAndSettle(page, SMALL)
    expect.soft(await hiddenBecause(draftsNav(page)), userId).toBeNull()
    await staff.close()
  }
})

test('REQ-325：看護師は一覧の口も件数の口も使えず（403）、左の列に項目が出ない', async ({ browser }) => {
  const nurse = await staffPage(browser, 'dev-nurse')
  await expect(button(nav(nurse.page), '受付一覧')).toBeVisible()
  await expect(nav(nurse.page).getByRole('button', { name: /記録の下書き/ })).toHaveCount(0)
  for (const path of ['/api/unfinalized-records', '/api/unfinalized-records/count', '/api/admin/unfinalized-records']) expect((await api(nurse.page, 'GET', path)).status, path).toBe(403)
  await nurse.close()
})
